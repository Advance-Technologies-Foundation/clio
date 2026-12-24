using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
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

	/// <summary>
	/// The page a .NET Framework site (10.2.1212) answered during a real rebuild with HTTP 404 for the entity set the
	/// model did not have yet, and with HTTP 401 for a read without a session.
	/// </summary>
	private const string NetFrameworkErrorPage = """
		<!DOCTYPE html>
		<html>
		<head>
		    <title>Creatio</title>
		    <meta name="viewport" content="width=device-width" />
		    <style>
		        body {font-family:"Verdana";font-weight:normal;font-size: .7em;color:black;}
		        p {font-family:"Verdana";font-weight:normal;color:black;margin-top: -5px}
		        b {font-family:"Verdana";font-weight:bold;color:black;margin-top: -5px}
		        H1 { font-family:"Verdana";font-weight:normal;font-size:18pt;color:red }
		        H2 { font-family:"Verdana";font-weight:normal;font-size:14pt;color:maroon }
		    </style>
		</head>
		<body bgcolor="white">
		    <H1>An error occurred</H1>
		    <H3>The server encountered an  error and could not complete your request.<hr width=100% size=1 color=black></H3>
		</body>
		</html>
		""";

	/// <summary>
	/// The other HTTP 404 the same .NET Framework site answered later in that rebuild, the one that made clio report an
	/// access problem (only the host and the names are changed).
	/// </summary>
	private const string NetFrameworkRoutingMiss =
		"""{"Message":"No HTTP resource was found that matches the request URI 'https://stand.example.local/0/odata/UsrVehicle?$select=Id,UsrRating,UsrOwnerId&$top=0'.","MessageDetail":"No type was found that matches the controller named 'UsrVehicle'."}""";

	/// <summary>The HTTP 500 the same site answered while it loaded the rebuilt model (the stack trace is cut).</summary>
	private const string NetFrameworkModelLoadFault =
		"""{"Message":"An error has occurred.","ExceptionMessage":"Collection was modified; enumeration operation may not execute.","ExceptionType":"System.InvalidOperationException","StackTrace":""}""";

	private IApplicationClient _client = null!;
	private FakeDelay _retryDelay = null!;
	private FakeClock _clock = null!;
	private ODataModelFreshnessCheck _check = null!;
	private static readonly ODataModelExpectation Vehicle = new("UsrVehicle", ["UsrRating", "UsrOwnerId"]);

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		_clock = new FakeClock();
		_retryDelay = new FakeDelay(_clock);
		CreateCheck();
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
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeTrue(because: "the third probe answered a collection");
		result.NotConfirmed.Should().BeEmpty();
		result.Unreachable.Should().BeEmpty();
		result.Probed.Should().BeTrue();
		result.RebuildReRequested.Should().BeFalse(because: "the model turned fresh before half the budget passed");
		_client.Received(3).ExecuteGetRequest(ProbeUrl, ODataModelFreshnessCheck.ProbeTimeoutMs, 1, 0);
		_retryDelay.Waits.Should().Equal(ODataModelFreshnessCheck.PollInterval, ODataModelFreshnessCheck.PollInterval);
	}

	[Test]
	[Description("APD-20112: when the model stays stale, one more RunODataBuild is requested once half the budget has passed, the wait stays within the budget, and the entity and its columns come back as not confirmed.")]
	public void WaitUntilFresh_ShouldReRequestOnceAtHalfTheBudget_AndGiveUpWithinIt_WhenTheModelStaysStale() {
		// Arrange
		TimeSpan? reRequestedAt = null;
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Stale400);
		_client.ExecutePostRequest(RunBuildUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				reRequestedAt = _clock.Now;
				return "{}";
			});

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeFalse();
		result.NotConfirmed.Should().ContainSingle().Which.Should().Be(Vehicle);
		result.RebuildReRequested.Should().BeTrue();
		_client.Received(1).ExecutePostRequest(RunBuildUrl, "{}", Arg.Any<int>(), 1, 0);
		reRequestedAt.Should().Be(ODataModelFreshnessCheck.ReRequestAfter,
			because: "the re-request is time-based: the first round at or after half the budget");
		_clock.Now.Should().BeLessThanOrEqualTo(ODataModelFreshnessCheck.Budget);
	}

	[Test]
	[Description("APD-20112 review #4: slow probes cannot stretch the check past its budget - every request gets at most the time left, and the check stops when it is spent.")]
	public void WaitUntilFresh_ShouldKeepEveryRequestWithinTheBudget_WhenProbesAreSlow() {
		// Arrange: three entities whose probes each take their whole timeout.
		ODataModelExpectation[] slow = [
			new("UsrA", ["UsrX"]), new("UsrB", ["UsrX"]), new("UsrC", ["UsrX"])
		];
		List<int> timeouts = [];
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				int timeout = call.ArgAt<int>(1);
				timeouts.Add(timeout);
				_clock.Advance(TimeSpan.FromMilliseconds(timeout));
				return Stale400;
			});

		// Act
		ODataModelFreshness result = Poll(slow);

		// Assert
		_clock.Now.Should().BeLessThanOrEqualTo(ODataModelFreshnessCheck.Budget,
			because: "the budget bounds the whole check, requests included");
		timeouts.Should().OnlyContain(timeout => timeout <= ODataModelFreshnessCheck.ProbeTimeoutMs);
		timeouts.Should().Contain(timeout => timeout < ODataModelFreshnessCheck.ProbeTimeoutMs,
			because: "the last request gets only the time left");
		result.NotConfirmed.Should().HaveCount(3);
		result.Unreachable.Should().BeEmpty(because: "a request cut short by the budget is stale, not an access problem");
	}

	[Test]
	[Description("APD-20112 review #4: the re-request fires at half the budget even when the status says a build is running at that moment.")]
	public void WaitUntilFresh_ShouldReRequestAtHalfTheBudget_WhateverTheStatusSays() {
		// Arrange
		StatusAnswers("""{"value":true,"success":true}""");

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.RebuildReRequested.Should().BeTrue();
		_client.Received(1).ExecutePostRequest(RunBuildUrl, "{}", Arg.Any<int>(), 1, 0);
	}

	[Test]
	[Description("APD-20112: a platform without IsODataBuildRunning (8.3.4 answers 404) still gets an honest answer from the probe, and reports the status as unreadable.")]
	public void WaitUntilFresh_ShouldDecideByTheProbe_WhenTheStatusMethodIsMissing() {
		// Arrange
		_client.ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Throws(new InvalidOperationException("404 Not Found"));
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Stale400, Fresh200);

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeTrue();
		result.BuildStatusReadable.Should().BeFalse(because: "the status method never answered");
		_client.Received(1).ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("APD-20112: where the status method exists, the probe is skipped while a build runs, and the result says no read ran.")]
	public void WaitUntilFresh_ShouldNotProbe_WhileTheStatusSaysABuildRuns() {
		// Arrange
		StatusAnswers("""{"value":true,"success":true}""");

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeFalse();
		result.BuildStatusReadable.Should().BeTrue();
		result.Probed.Should().BeFalse(because: "the warning must not claim a read that never ran");
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(default!, default, default, default);
	}

	[Test]
	[Description("APD-20112: once the status says the build finished, the probe runs and confirms the model.")]
	public void WaitUntilFresh_ShouldProbe_OnceTheStatusSaysIdle() {
		// Arrange
		StatusAnswers("""{"value":true,"success":true}""", """{"value":false,"success":true}""");
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Fresh200);

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeTrue();
		_client.Received(1).ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase("<html><head><title>500 - Internal server error.</title></head></html>")]
	[TestCase("<html><head><title>404 - File or directory not found.</title></head></html>")]
	[Description("APD-20112: a 500 page during the rebuild, or a 404 for an entity set the model does not have yet, is stale and waited for.")]
	public void WaitUntilFresh_ShouldWaitForAnErrorPageThatMeansAStaleModel(string page) {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(page, Fresh200);

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeTrue();
	}

	[TestCase("<html><head><title>401 - Unauthorized: Access is denied.</title></head></html>")]
	[TestCase("<html><head><title>403 - Forbidden: Access is denied.</title></head></html>")]
	[TestCase("")]
	[TestCase("<html><body>Sign in</body></html>")]
	[Description("APD-20112 review #8: a refused read (401/403), no answer at all or a page that is not OData is an access problem: reported as unreachable at once, never waited for.")]
	public void WaitUntilFresh_ShouldReportAnAccessProblemAtOnce_WithoutWaiting(string answer) {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(answer);

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeFalse();
		result.Unreachable.Should().ContainSingle().Which.Should().Be(Vehicle);
		result.NotConfirmed.Should().BeEmpty();
		_retryDelay.Waits.Should().BeEmpty();
		_client.Received(1).ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase(404, NetFrameworkErrorPage, TestName = "New entity - .NET Framework answers 404 with an error page")]
	[TestCase(404, NetFrameworkRoutingMiss, TestName = "New entity - .NET Framework answers 404 with a JSON routing miss")]
	[TestCase(404, "", TestName = "New entity - .NET answers 404 with no body")]
	[TestCase(500, NetFrameworkModelLoadFault, TestName = "Model being loaded - .NET Framework answers 500 without an OData error")]
	[TestCase(503, "", TestName = "Site restarting - 503 with no body")]
	[TestCase(200, NetFrameworkRoutingMiss, TestName = "Routing miss behind a success status")]
	[TestCase(200, "<html><head><title>404 - File or directory not found.</title></head></html>", TestName = "Error page behind a success status")]
	[Description("APD-20112 QA: while the model is rebuilt it does not have the new entity set, and the site answers 404 with no OData body; that is a stale model, waited for until it answers.")]
	public void WaitUntilFresh_ShouldWait_WhenTheHttpStatusMeansAStaleModel(int status, string body) {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus())
			.Returns(new SiteHttpResponse(status, body), new SiteHttpResponse(200, Fresh200));

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeTrue(because: "the second probe answered a collection");
		result.Unreachable.Should().BeEmpty(because: "a missing entity set is not a refused read");
		_retryDelay.Waits.Should().Equal([ODataModelFreshnessCheck.PollInterval],
			because: "one stale answer is followed by one pause and one more read");
	}

	[TestCase(NetFrameworkErrorPage, TestName = "Entity stays missing - .NET Framework page")]
	[TestCase(NetFrameworkRoutingMiss, TestName = "Entity stays missing - .NET Framework routing miss")]
	[TestCase("", TestName = "Entity stays missing - .NET empty body")]
	[Description("APD-20112 QA: when the new entity set stays missing (404) for the whole budget, the entity is not confirmed and one more rebuild is requested; it is never reported as an access problem.")]
	public void WaitUntilFresh_ShouldNotConfirm_WhenTheNewEntityStaysMissing(string body) {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus()).Returns(new SiteHttpResponse(404, body));

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.NotConfirmed.Should().ContainSingle(because: "the model never got the entity set")
			.Which.Should().Be(Vehicle);
		result.Unreachable.Should().BeEmpty(because: "the site answered; its model lacks the entity");
		result.RebuildReRequested.Should().BeTrue(because: "a model that stays stale gets one more rebuild request");
	}

	[TestCase(401, NetFrameworkErrorPage, TestName = "Refused - .NET Framework answers 401 with the page it uses for 404")]
	[TestCase(401, "", TestName = "Refused - .NET answers 401 with no body")]
	[TestCase(403, "", TestName = "Refused - 403 with no body")]
	[TestCase(403, """{"error":{"code":"","message":"Access is denied."}}""", TestName = "Refused - 403 with an OData error")]
	[Description("APD-20112 QA: a refused read stays an access problem reported at once, even where its body is the same as the one of a missing entity set.")]
	public void WaitUntilFresh_ShouldReportUnreachableAtOnce_WhenTheHttpStatusIsARefusal(int status, string body) {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus()).Returns(new SiteHttpResponse(status, body));

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Unreachable.Should().ContainSingle(because: "the site refused the read").Which.Should().Be(Vehicle);
		result.NotConfirmed.Should().BeEmpty(because: "waiting cannot fix a read the site does not allow");
		_retryDelay.Waits.Should().BeEmpty(because: "a refused read is reported at once");
	}

	[TestCase("<html><body>Sign in</body></html>", TestName = "Success status with a sign-in page")]
	[TestCase("", TestName = "Success status with no body")]
	[Description("APD-20112: a 200 that carries no OData says nothing about the model, so it is reported as an access problem at once.")]
	public void WaitUntilFresh_ShouldReportUnreachableAtOnce_WhenASuccessStatusCarriesNoOData(string body) {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus()).Returns(new SiteHttpResponse(200, body));

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Unreachable.Should().ContainSingle(because: "OData did not answer the read")
			.Which.Should().Be(Vehicle);
		_retryDelay.Waits.Should().BeEmpty(because: "nothing says that the model is being rebuilt");
	}

	[Test]
	[Description("APD-20112: a routing miss says in its body that the entity set has no controller yet, so it is a stale model even for a client that does not report the HTTP status.")]
	public void WaitUntilFresh_ShouldWait_WhenARoutingMissComesWithoutAStatus() {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(NetFrameworkRoutingMiss, Fresh200);

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Confirmed.Should().BeTrue(because: "the second probe answered a collection");
		result.Unreachable.Should().BeEmpty(because: "the body names a missing entity set, not a refused read");
	}

	[Test]
	[Description("APD-20112: the client that keeps the status throws on a timeout instead of answering an empty body; a probe that used its whole timeout is still a slow site during the build.")]
	public void WaitUntilFresh_ShouldNotConfirm_WhenTheProbeThrowsATimeout() {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus()).Returns(call => {
			_clock.Advance(TimeSpan.FromMilliseconds(call.ArgAt<int>(3)));
			throw new AggregateException(new TaskCanceledException("A task was canceled."));
		});

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.NotConfirmed.Should().ContainSingle(because: "a slow site during the build is a stale model")
			.Which.Should().Be(Vehicle);
		result.Unreachable.Should().BeEmpty(because: "a timeout says nothing about access");
	}

	[Test]
	[Description("APD-20112: a rejected sign-in is an access problem even when the slow site took the whole timeout to refuse it, so the rejected credentials are not sent again.")]
	public void WaitUntilFresh_ShouldReportUnreachableAtOnce_WhenASlowSiteRejectsTheSignIn() {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus()).Returns(call => {
			_clock.Advance(TimeSpan.FromMilliseconds(call.ArgAt<int>(3)));
			throw new AggregateException(new UnauthorizedAccessException("The user name or password is not correct."));
		});

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Unreachable.Should().ContainSingle(because: "the site refused the credentials")
			.Which.Should().Be(Vehicle);
		_retryDelay.Waits.Should().BeEmpty(because: "another probe would only repeat the rejected sign-in");
	}

	[Test]
	[Description("APD-20112: a connection fault the client throws at once is an access problem, not waited for.")]
	public void WaitUntilFresh_ShouldReportUnreachableAtOnce_WhenTheConnectionFails() {
		// Arrange
		ReadProbe(UseClientThatKeepsTheStatus())
			.Throws(new AggregateException(new HttpRequestException("Connection refused")));

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Unreachable.Should().ContainSingle(because: "the site did not answer the read")
			.Which.Should().Be(Vehicle);
		_retryDelay.Waits.Should().BeEmpty(because: "a connection fault is not a rebuild to wait for");
	}

	[Test]
	[Description("APD-20112 review #1: a single round probes once, requests one more rebuild when stale, and answers at once without asking the status.")]
	public void WaitUntilFresh_SingleRound_ShouldProbeOnceAndReRequest_WithoutWaiting() {
		// Arrange
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Stale400);

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh([Vehicle], ODataModelCheckMode.SingleRound, _ => { },
			CancellationToken.None);

		// Assert
		result.Confirmed.Should().BeFalse();
		result.NotConfirmed.Should().ContainSingle();
		result.RebuildReRequested.Should().BeTrue();
		result.BuildStatusReadable.Should().BeNull(because: "a single round does not ask the status");
		result.Mode.Should().Be(ODataModelCheckMode.SingleRound);
		_retryDelay.Waits.Should().BeEmpty();
		_client.Received(1).ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_client.DidNotReceive().ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("APD-20112 review #6: a cancelled call stops the check at the next round instead of holding the tenant lock for the whole budget.")]
	public void WaitUntilFresh_ShouldStop_WhenTheCallIsCancelled() {
		// Arrange
		using CancellationTokenSource cancellation = new();
		int probes = 0;
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				if (++probes == 2) {
					cancellation.Cancel();
				}
				return Stale400;
			});

		// Act
		Action act = () => _check.WaitUntilFresh([Vehicle], ODataModelCheckMode.Poll, _ => { }, cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>();
		probes.Should().Be(2);
	}

	[Test]
	[Description("APD-20112 review #7: an entity name that is not a schema identifier never goes into the probe URL.")]
	public void WaitUntilFresh_ShouldNotSendAnInvalidEntityName() {
		// Act
		ODataModelFreshness result = Poll(new ODataModelExpectation("UsrVehicle?$expand=x", ["UsrRating"]));

		// Assert
		result.Unreachable.Should().ContainSingle();
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(default!, default, default, default);
	}

	[Test]
	[Description("APD-20112 review L1: a re-submit's single read has its own short budget, so slow probes cannot push its reply past the response deadline.")]
	public void WaitUntilFresh_SingleRound_ShouldStayWithinItsShortBudget_WhenProbesAreSlow() {
		// Arrange: three stale entities whose probes take 15 s each.
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				_clock.Advance(TimeSpan.FromSeconds(15));
				return Stale400;
			});

		// Act
		ODataModelFreshness result = _check.WaitUntilFresh(
			[new("UsrA", ["UsrX"]), new("UsrB", ["UsrX"]), new("UsrC", ["UsrX"])],
			ODataModelCheckMode.SingleRound, _ => { }, CancellationToken.None);

		// Assert
		_clock.Now.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(20),
			because: "a re-submit must answer well inside the 45 s response deadline");
		result.RebuildReRequested.Should().BeTrue(because: "time is kept for the one rebuild request");
		_client.Received(1).ExecutePostRequest(RunBuildUrl, "{}", Arg.Any<int>(), 1, 0);
	}

	[Test]
	[Description("APD-20112 review L2: the halfway re-request also fires between probes of one long round, not only at the start of a round.")]
	public void WaitUntilFresh_ShouldReRequestBetweenProbes_WhenOneRoundOutlastsHalfTheBudget() {
		// Arrange: five stale entities at 18 s each fill the whole budget in the first round.
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				_clock.Advance(TimeSpan.FromSeconds(18));
				return Stale400;
			});

		// Act
		ODataModelFreshness result = Poll(
			new("UsrA", ["UsrX"]), new("UsrB", ["UsrX"]), new("UsrC", ["UsrX"]), new("UsrD", ["UsrX"]),
			new("UsrE", ["UsrX"]));

		// Assert
		result.RebuildReRequested.Should().BeTrue();
		_client.Received(1).ExecutePostRequest(RunBuildUrl, "{}", Arg.Any<int>(), 1, 0);
	}

	[Test]
	[Description("APD-20112 review L3: an empty answer that came back at once is a connection fault - unreachable - even near the end of the budget.")]
	public void WaitUntilFresh_ShouldReportAnInstantEmptyAnswerAsUnreachable_NearTheEndOfTheBudget() {
		// Arrange: stale until 75 s, then an instant empty answer.
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => _clock.Now < TimeSpan.FromSeconds(75) ? Stale400 : string.Empty);

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Unreachable.Should().ContainSingle().Which.Should().Be(Vehicle);
		result.NotConfirmed.Should().BeEmpty();
	}

	[Test]
	[Description("APD-20112 review L3: an empty answer after the whole probe timeout is a slow site during the build - stale, not an access problem.")]
	public void WaitUntilFresh_ShouldTreatAProbeThatTimedOutAsStale() {
		// Arrange: every probe uses its whole timeout and comes back empty.
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				_clock.Advance(TimeSpan.FromMilliseconds(call.ArgAt<int>(1)));
				return string.Empty;
			});

		// Act
		ODataModelFreshness result = Poll(Vehicle);

		// Assert
		result.Unreachable.Should().BeEmpty(because: "a timeout says nothing about access");
		result.NotConfirmed.Should().ContainSingle().Which.Should().Be(Vehicle);
	}

	[Test]
	[Description("APD-20112 review: the pause between rounds waits on the call's token, so a cancel ends it.")]
	public void WaitUntilFresh_ShouldPassTheCallsTokenToThePause() {
		// Arrange
		using CancellationTokenSource cancellation = new();
		_client.ExecuteGetRequest(ProbeUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(Stale400, Fresh200);

		// Act
		_check.WaitUntilFresh([Vehicle], ODataModelCheckMode.Poll, _ => { }, cancellation.Token);

		// Assert
		_retryDelay.Tokens.Should().Equal(cancellation.Token);
	}

	[Test]
	[Description("APD-20112 review: the default pause ends as soon as the token is cancelled instead of sleeping on.")]
	public void ThreadSleepRetryDelay_ShouldEndThePause_WhenTheTokenIsCancelled() {
		// Arrange
		using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(100));
		System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();

		// Act
		Action act = () => ((IRetryDelay)ThreadSleepRetryDelay.Shared).Wait(TimeSpan.FromSeconds(5), cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>();
		stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
	}

	// The production client reports the HTTP status; the plain substitute of SetUp is one that does not.
	private IStatusPreservingApplicationClient UseClientThatKeepsTheStatus() {
		_client = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		CreateCheck();
		return (IStatusPreservingApplicationClient)_client;
	}

	private void CreateCheck() {
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns(call => Site + call.Arg<string>());
		_check = new ODataModelFreshnessCheck(_client, urlBuilder, new JsonConverter(), _retryDelay,
			Substitute.For<ILogger>(), _clock);
		// 8.3.4 has no status method: the default here is "unsupported" (an HTML 404 page).
		StatusAnswers("<html><title>404 - Not Found</title></html>");
	}

	private static SiteHttpResponse ReadProbe(IStatusPreservingApplicationClient client) =>
		client.SendKeepingStatus(SiteRequestVerb.Get, ProbeUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<bool>());

	private ODataModelFreshness Poll(params ODataModelExpectation[] expectations) =>
		_check.WaitUntilFresh(expectations, ODataModelCheckMode.Poll, _ => { }, CancellationToken.None);

	private void StatusAnswers(string first, params string[] rest) =>
		_client.ExecutePostRequest(StatusUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(first, rest);

	/// <summary>A pause that moves the fake clock and records what it was asked.</summary>
	private sealed class FakeDelay(FakeClock clock) : IRetryDelay {
		public List<TimeSpan> Waits { get; } = [];

		public List<CancellationToken> Tokens { get; } = [];

		public void Wait(TimeSpan delay) {
			Waits.Add(delay);
			clock.Advance(delay);
		}

		public void Wait(TimeSpan delay, CancellationToken cancellationToken) {
			Tokens.Add(cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();
			Wait(delay);
		}
	}

	/// <summary>A clock that moves only when the test moves it.</summary>
	private sealed class FakeClock : TimeProvider {
		private long _ticks;

		public TimeSpan Now => TimeSpan.FromTicks(_ticks);

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		public override long GetTimestamp() => _ticks;

		public void Advance(TimeSpan by) => _ticks += by.Ticks;
	}
}
