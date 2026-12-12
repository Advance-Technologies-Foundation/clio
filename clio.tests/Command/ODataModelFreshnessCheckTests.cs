using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
	private FakeDelay _retryDelay = null!;
	private FakeClock _clock = null!;
	private ODataModelFreshnessCheck _check = null!;
	private static readonly ODataModelExpectation Vehicle = new("UsrVehicle", ["UsrRating", "UsrOwnerId"]);

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		_clock = new FakeClock();
		_retryDelay = new FakeDelay(_clock);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns(call => Site + call.Arg<string>());
		_check = new ODataModelFreshnessCheck(_client, urlBuilder, new JsonConverter(), _retryDelay,
			Substitute.For<ILogger>(), _clock);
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
