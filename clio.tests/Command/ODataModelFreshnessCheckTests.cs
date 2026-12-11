using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ODataModelFreshnessCheckTests {
	private const string Site = "https://stand.example.local/0/";
	private const string Stale400 =
		"""{"error":{"code":"","message":"The query specified in the URI is not valid. Could not find a property named 'UsrRating' on type 'Terrasoft.Configuration.OData.UsrVehicle'."}}""";
	private const string Fresh200 = """{"@odata.context":"https://stand.example.local/0/odata/$metadata#UsrVehicle(Id,UsrRating)","value":[]}""";
	private const string StatusUrl = Site + "ServiceModel/WorkspaceExplorerService.svc/IsODataBuildRunning";
	private const string RunBuildUrl = Site + "ServiceModel/WorkspaceExplorerService.svc/RunODataBuild";
	private const string ProbeUrl = Site + "odata/UsrVehicle?$select=Id,UsrRating,UsrOwnerId&$top=0";

	private IApplicationClient _client = null!;
	private IRetryDelay _retryDelay = null!;
	private ODataModelFreshnessCheck _check = null!;
	private static readonly ODataModelExpectation Vehicle = new("UsrVehicle", ["UsrRating", "UsrOwnerId"]);

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		_retryDelay = Substitute.For<IRetryDelay>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns(call => Site + call.Arg<string>());
		_check = new ODataModelFreshnessCheck(_client, urlBuilder, new JsonConverter(), _retryDelay,
			Substitute.For<ILogger>());
		// 8.3.4 has no status method: the default here is "unsupported" (an HTML 404 page).
		StatusAnswers("<html><title>404 - Not Found</title></html>");
	}

	[Test]
	[Description("APD-20112: the probe is GET odata/<Entity>?$select=Id,<new columns>&$top=0 - Id first, the added columns as OData names, no rows.")]
	public void BuildProbePath_ShouldSelectIdAndTheExpectedColumns_WithTopZero() {
		// Act
		string path = ODataModelFreshnessCheck.BuildProbePath(Vehicle);

		// Assert
		path.Should().Be("odata/UsrVehicle?$select=Id,UsrRating,UsrOwnerId&$top=0",
			because: "the cheapest OData request that fails exactly while the model lacks one of these columns");
	}

	[Test]
	[Description("APD-20112: a model that is stale at first and fresh later is confirmed, and the check polls in between.")]
	public void WaitUntilFresh_ShouldConfirm_WhenTheProbeTurnsFresh() {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(Stale400, Stale400, Fresh200);

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], _ => { });

		// Assert
		result.Confirmed.Should().BeTrue(because: "the third probe answered a collection");
		result.NotConfirmed.Should().BeEmpty();
		result.RebuildReRequested.Should().BeFalse(because: "the model turned fresh before the re-request round");
		_client.Received(3).ExecuteGetRequest(ProbeUrl, ODataModelFreshnessCheck.ProbeTimeoutMs, 1, 0);
		_retryDelay.Received(2).Wait(ODataModelFreshnessCheck.PollInterval);
	}

	[Test]
	[Description("APD-20112: when the model stays stale, one more RunODataBuild is requested once, the wait stays bounded, and the entity and its columns come back as not confirmed.")]
	public void WaitUntilFresh_ShouldReRequestOnce_AndGiveUpWithinTheBudget_WhenTheModelStaysStale() {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Stale400);

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], _ => { });

		// Assert
		result.Confirmed.Should().BeFalse();
		result.NotConfirmed.Should().ContainSingle().Which.Should().Be(Vehicle);
		result.RebuildReRequested.Should().BeTrue();
		_client.Received(1).ExecutePostRequest(RunBuildUrl, "{}", Arg.Any<int>(), 1, 0);
		_retryDelay.Received(ODataModelFreshnessCheck.PollAttemptCount).Wait(ODataModelFreshnessCheck.PollInterval);
		_client.Received(ODataModelFreshnessCheck.PollAttemptCount + 1)
			.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("APD-20112: a platform without IsODataBuildRunning (8.3.4 answers 404) still gets an honest answer from the probe, and reports the status as unreadable.")]
	public void WaitUntilFresh_ShouldDecideByTheProbe_WhenTheStatusMethodIsMissing() {
		// Arrange
		_client.ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Throws(new InvalidOperationException("404 Not Found"));
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Stale400, Fresh200);

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], _ => { });

		// Assert
		result.Confirmed.Should().BeTrue();
		result.BuildStatusReadable.Should().BeFalse(because: "the status method never answered");
		_client.Received(1).ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("APD-20112: where the status method exists, the probe is skipped while a build runs, and no extra build is requested on top of a running one.")]
	public void WaitUntilFresh_ShouldNotProbeOrReRequest_WhileTheStatusSaysABuildRuns() {
		// Arrange
		StatusAnswers("""{"value":true,"success":true}""");

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], _ => { });

		// Assert
		result.Confirmed.Should().BeFalse();
		result.BuildStatusReadable.Should().BeTrue();
		result.RebuildReRequested.Should().BeFalse(because: "a build is running, so another request could only stack builds");
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(default!, default, default, default);
		_client.DidNotReceive().ExecutePostRequest(RunBuildUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("APD-20112: once the status says the build finished, the probe runs and confirms the model.")]
	public void WaitUntilFresh_ShouldProbe_OnceTheStatusSaysIdle() {
		// Arrange
		StatusAnswers("""{"value":true,"success":true}""", """{"value":false,"success":true}""");
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Fresh200);

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], _ => { });

		// Assert
		result.Confirmed.Should().BeTrue();
		_client.Received(1).ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("APD-20112: a 500 or a transport fault during the rebuild counts as stale, never as an exception out of the check.")]
	public void WaitUntilFresh_ShouldTreatAFaultingProbeAsStale() {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => throw new System.Net.Http.HttpRequestException("500"), _ => Fresh200);

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], _ => { });

		// Assert
		result.Confirmed.Should().BeTrue();
	}

	private void StatusAnswers(string first, params string[] rest) =>
		_client.ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(first, rest);
}
