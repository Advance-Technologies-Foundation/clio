using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

// NonParallelizable: MarkSessionContainerAvailable_Should_Release_SessionContainer_Only_NotLockProvider
// swaps substitutes into McpToolExecutionLock's PROCESS-GLOBAL static facade via Configure() and restores
// the real ones in its finally. Under [assembly: Parallelizable(ParallelScope.Fixtures)] that swap window
// is visible to every MCP tool test running on the other two workers, and it leaks BOTH ways:
//   * outward — BaseTool.ExecuteLocked does `lock (McpToolExecutionLock.GetLock(key))`, and an unstubbed
//     substitute returns null for the object-typed GetLock (NSubstitute does not auto-substitute `object`),
//     so an unrelated tool test dies with ArgumentNullException at Monitor.ReliableEnter. Which test is hit
//     is incidental — it is whichever one reaches GetLock inside the window. Observed on
//     RestoreDbByCredentials_Should_Map_Explicit_Credentials_Arguments in 2 of 4 runs of
//     --filter "Category=Unit&(Module=McpServer|Module=Command|Module=Common)";
//   * inward — a concurrent tool call routes its MarkAvailable into this test's substitute, which would
//     break the DidNotReceive assertion here with no bug present.
// Same hazard class the CompileCreatioToolTests / InstallProcessBuilderToolTests headers describe for
// ResetConfigurationBuildReservationsForTests. BaseToolTests, whose Configure pattern this test copied, is
// already NonParallelizable — but for an unrelated reason (it reads back the ConsoleLogger singleton), so
// the isolation the pattern silently depended on did not travel with it.
[NonParallelizable]
[TestFixture]
[Property("Module", "McpServer")]
public sealed class RestartToolTests {

	[Test]
	[Category("Unit")]
	[Description("With waitReady=false, restart-by-environment-name resolves the command synchronously and never touches the readiness wait.")]
	public async Task RestartInstanceByName_Should_Resolve_Command_Synchronously_WhenWaitReadyFalse() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		FakeRestartCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox", waitReady: false);

			// Assert
			result.ExitCode.Should().Be(0, because: "the resolved fake command reports success");
			commandResolver.Received(1).Resolve<RestartCommand>(Arg.Is<RestartOptions>(options =>
				options.Environment == "sandbox" &&
				options.WaitReady == false &&
				options.TimeOut == 30_000));
			resolvedCommand.CapturedOptions.Should().NotBeNull(
				because: "the resolved command should receive the forwarded options");
			resolvedCommand.CapturedReadinessOptions.Should().BeNull(
				because: "with waitReady=false the readiness wait must never run");
		} finally {
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("waitReady defaults to true and waitTimeoutSeconds defaults to 600 when the caller omits both; the wait-enabled options drive a SEPARATE readiness call.")]
	public async Task RestartInstanceByName_Should_Default_WaitReady_True_And_Timeout_600() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		FakeRestartCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox");

			// Assert
			result.ExitCode.Should().Be(0,
				because: "the resolved fake command reports success and readiness within the response deadline");
			// The readiness wait resolves the command with the ORIGINAL wait-enabled options (WaitReady=true);
			// the Phase-1 request-only resolve carries WaitReady=false, so only ONE resolve matches this predicate.
			commandResolver.Received(1).Resolve<RestartCommand>(Arg.Is<RestartOptions>(options =>
				options.WaitReady == true &&
				options.ReadyTimeout == 600));
			resolvedCommand.CapturedReadinessOptions.Should().NotBeNull(
				because: "readiness must be polled as a separate step after the restart request");
		} finally {
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Finding 2: the restart request runs under the per-tenant lock but the readiness wait does NOT — Phase 1 resolves request-only (WaitReady=false), Phase 2 polls readiness separately (WaitReady=true).")]
	public async Task RestartInstanceByName_Should_Split_Request_UnderLock_From_LockFree_ReadinessWait() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		FakeRestartCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox");

			// Assert
			result.ExitCode.Should().Be(0, because: "the request succeeded and the instance became ready");
			resolvedCommand.CapturedOptions!.WaitReady.Should().BeFalse(
				because: "the restart REQUEST executed under the lock must NOT carry the wait — the wait is kept out of the locked path");
			resolvedCommand.CapturedReadinessOptions!.WaitReady.Should().BeTrue(
				because: "the readiness wait is a separate, lock-free step driven by the original wait-enabled options");
			commandResolver.Received(2).Resolve<RestartCommand>(Arg.Any<RestartOptions>());
		} finally {
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Finding 2: while a restart's readiness wait is in flight, another same-tenant call is NOT serialized behind it — proving the per-tenant execution lock is released before the wait.")]
	public async Task ReadinessWait_Should_Not_Hold_TenantLock_Blocking_Concurrent_SameTenant_Calls() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		using ManualResetEventSlim readinessEntered = new(false);
		using ManualResetEventSlim releaseReadiness = new(false);
		FakeRestartCommand resolvedCommand = new() {
			ReadinessEntered = readinessEntered,
			ReadinessGate = releaseReadiness
		};
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(new FakeRestartCommand(), ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Call A: waits in the (lock-free) readiness poll until released.
			Task<CommandExecutionResult> callA = tool.RestartInstanceByName("sandbox");
			readinessEntered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue(
				because: "call A must reach the readiness wait so the concurrency window is open");

			// Call B: a same-tenant restart request while A's readiness wait is still blocked. If the wait held
			// the per-tenant lock, this would deadlock until the timeout; it must complete promptly instead.
			Task<CommandExecutionResult> callB = tool.RestartInstanceByName("sandbox", waitReady: false);
			bool bCompleted = callB.Wait(TimeSpan.FromSeconds(5));

			// Assert
			bCompleted.Should().BeTrue(
				because: "the readiness wait released the tenant lock, so a concurrent same-tenant call is not serialized behind the warm-up");
			(await callB).ExitCode.Should().Be(0, because: "the concurrent restart request itself succeeded");

			// Release A and let it finish cleanly.
			releaseReadiness.Set();
			(await callA).ExitCode.Should().Be(0, because: "call A's instance became ready once released");
		} finally {
			releaseReadiness.Set();
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("An empty environment-name is rejected before any command resolution is attempted.")]
	public async Task RestartInstanceByName_Should_ReturnValidationError_WhenEnvironmentNameEmpty() {
		// Arrange
		FakeRestartCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		// Act
		CommandExecutionResult result = await tool.RestartInstanceByName("  ");

		// Assert
		result.ExitCode.Should().Be(1, because: "environment-name is required and cannot be empty");
		commandResolver.DidNotReceive().Resolve<RestartCommand>(Arg.Any<RestartOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("When command resolution throws (e.g. an unregistered environment), the tool returns a caller-actionable exit code instead of propagating the exception or hanging on the readiness wait.")]
	public async Task RestartInstanceByName_Should_ReturnFailure_WhenResolutionThrows() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>())
			.Returns(_ => throw new EnvironmentResolutionException("Environment 'sandbox' not found."));
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox");

			// Assert
			result.ExitCode.Should().Be(1,
				because: "an environment-resolution failure is an expected, caller-actionable error, not an unhandled exception");
		} finally {
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Credential validation rejects an empty password before any command resolution is attempted.")]
	public async Task RestartInstanceByCredentials_Should_ReturnValidationError_WhenPasswordEmpty() {
		// Arrange
		FakeRestartCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		// Act
		CommandExecutionResult result = await tool.RestartInstanceByCredentials("http://localhost:5000", "Supervisor", "");

		// Assert
		result.ExitCode.Should().Be(1, because: "password is required and cannot be empty");
		commandResolver.DidNotReceive().Resolve<RestartCommand>(Arg.Any<RestartOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("restart-by-credentials forwards waitReady/waitTimeoutSeconds and the isNetCore default alongside the credentials payload.")]
	public async Task RestartInstanceByCredentials_Should_Forward_Credentials_And_Defaults() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		FakeRestartCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByCredentials(
				"http://localhost:5000", "Supervisor", "Supervisor");

			// Assert
			result.ExitCode.Should().Be(0, because: "the resolved fake command reports success");
			// Only the wait-enabled Phase-2 resolve matches (WaitReady=true); the Phase-1 request-only resolve
			// carries WaitReady=false.
			commandResolver.Received(1).Resolve<RestartCommand>(Arg.Is<RestartOptions>(options =>
				options.Uri == "http://localhost:5000" &&
				options.Login == "Supervisor" &&
				options.Password == "Supervisor" &&
				options.IsNetCore == false &&
				options.WaitReady == true &&
				options.ReadyTimeout == 600));
		} finally {
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Both restart tools advertise stable, destructive MCP metadata for host confirmation prompts.")]
	public void RestartTools_Should_Expose_Expected_Mcp_Metadata() {
		// Act
		McpServerToolAttribute byNameAttribute = (McpServerToolAttribute)typeof(RestartTool)
			.GetMethod(nameof(RestartTool.RestartInstanceByName))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();
		McpServerToolAttribute byCredentialsAttribute = (McpServerToolAttribute)typeof(RestartTool)
			.GetMethod(nameof(RestartTool.RestartInstanceByCredentials))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		byNameAttribute.Name.Should().Be(RestartTool.RestartByEnvironmentNameToolName,
			because: "the metadata should reuse the production tool-name constant");
		byNameAttribute.Destructive.Should().BeTrue(because: "restarting interrupts the active session");
		byCredentialsAttribute.Name.Should().Be(RestartTool.RestartByCredentialsToolName,
			because: "the metadata should reuse the production tool-name constant");
		byCredentialsAttribute.Destructive.Should().BeTrue(because: "restarting interrupts the active session");
	}

	[Test]
	[Category("Unit")]
	[Description("Drift guard (ENG-94417): on BOTH restart tools the waitReady parameter description agrees with the method-level description about what readiness means — an authenticated application-layer round-trip. The parameter text is reflected verbatim into the MCP schema, so a stale one hands the agent a contract that contradicts the tool it describes.")]
	public void RestartTools_WaitReadyDescription_Should_Agree_With_MethodDescription() {
		// Arrange
		string[] methodNames = [
			nameof(RestartTool.RestartInstanceByName), nameof(RestartTool.RestartInstanceByCredentials)
		];

		foreach (string methodName in methodNames) {
			MethodInfo method = typeof(RestartTool).GetMethod(methodName)!;

			// Act
			string methodDescription = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
			string waitReadyDescription = method.GetParameters()
				.Single(parameter => parameter.Name == "waitReady")
				.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

			// Assert
			methodDescription.Should().Contain("authenticated",
				because: $"{methodName} must state that waitReady waits for an authenticated round-trip, not a liveness ping");
			waitReadyDescription.Should().Contain("authenticated",
				because: $"the waitReady parameter description on {methodName} is reflected into the MCP schema and must "
					+ "not promise a bare health-check wait the tool no longer performs");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The in-progress notice names the target, the restart-status poll target with the operation-id, and tells the agent not to retry.")]
	public void BuildInProgressMessage_Should_Reference_Target_PollTarget_And_NoRetry() {
		// Act
		string message = RestartTool.BuildInProgressMessage(
			"environment 'sandbox'", RestartTool.RestartByEnvironmentNameToolName, 600, "op-1234", "sandbox");

		// Assert
		message.Should().Contain("sandbox", because: "the agent must know which target is still warming up");
		message.Should().Contain("restart-status", because: "the notice must point the agent at the restart-status MCP poll tool");
		message.Should().Contain("op-1234", because: "the notice must carry the operation-id the agent can poll by");
		message.Should().Contain("600", because: "the notice should reflect the actual readiness budget");
		message.Should().Contain("do NOT retry", because: "retrying restart while the instance is warming up is unnecessary and disruptive");
	}

	[Test]
	[Category("Unit")]
	[Description("On the credentials path the in-progress notice must NOT advertise an operation-id to poll: restart-status keys off a required environment name, and ToolCommandResolver.BuildCacheKey derives that key from Environment ?? Uri, so a credentials-started operation lives in a disjoint key space and can never be found.")]
	public void BuildInProgressMessage_Should_Not_Promise_PollTarget_On_CredentialsPath() {
		// Act
		string message = RestartTool.BuildInProgressMessage(
			"'http://sandbox.local'", RestartTool.RestartByCredentialsToolName, 600, "op-9999",
			environmentName: null);

		// Assert
		message.Should().NotContain("op-9999",
			because: "advertising an operation-id the agent cannot poll by would drive a guaranteed not-found loop");
		message.Should().NotContain("Poll restart-status",
			because: "restart-status requires an environment name, which the credentials path does not have");
		message.Should().Contain("healthcheck",
			because: "the agent still needs an actionable way to confirm the instance finished warming up");
		message.Should().Contain("do NOT retry",
			because: "the no-retry instruction applies on both paths — the restart request itself already succeeded");
	}

	[Test]
	[Category("Unit")]
	[Description("When the readiness wait exceeds the MCP response deadline, restart-by-environment-name returns exit-code 0 with an in-progress notice pointing at the restart-status poll tool instead of blocking or hard-failing the client.")]
	public async Task RestartInstanceByName_Should_Return_InProgressNotice_When_ResponseDeadlineExceeded() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		// The resolved readiness wait blocks on the gate until the test releases it, so Task.Delay(deadline)
		// deterministically wins the WhenAny race (no timing dependence). The gate is released in finally so
		// the detached work completes promptly.
		ManualResetEventSlim readinessGate = new(false);
		FakeRestartCommand resolvedCommand = new() { ReadinessGate = readinessGate };
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry()) {
			ResponseDeadlineOverride = TimeSpan.FromMilliseconds(50)
		};

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox");

			// Assert
			result.ExitCode.Should().Be(0,
				because: "an over-deadline readiness wait returns a non-error in-progress envelope so a hard-ceiling client does not fail the call");
			result.Output.Should().Contain(
				message => message.Value != null && message.Value.ToString()!.Contains("restart-status"),
				because: "the in-progress notice must point the agent at the restart-status poll tool while the restart warms up server-side");
		} finally {
			readinessGate.Set(); // release the detached readiness wait so it completes
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Finding 3: waitTimeoutSeconds above the ceiling is clamped to MaxReadyTimeoutSeconds before it reaches the readiness options, so a caller cannot pin the session container for an arbitrarily long, caller-chosen duration.")]
	public async Task RestartInstanceByName_Should_Clamp_WaitTimeout_To_Ceiling() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeRestartCommand defaultCommand = new();
		FakeRestartCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new RestartOperationRegistry());

		try {
			// Act — request a wildly larger-than-ceiling readiness budget.
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox", waitTimeoutSeconds: 999_999);

			// Assert
			result.ExitCode.Should().Be(0, because: "the request succeeded and the instance became ready");
			resolvedCommand.CapturedReadinessOptions!.ReadyTimeout.Should().Be(RestartOptions.MaxReadyTimeoutSeconds,
				because: "an over-ceiling waitTimeoutSeconds must be clamped so the detached, session-pinning readiness wait stays bounded");
		} finally {
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("Finding 2: the lock-free readiness wait's release touches ONLY the session-container marker, never the lock-provider in-use count that only GetLock increments — so it cannot stray-decrement a concurrent GetLock holder and reopen the eviction window.")]
	public void MarkSessionContainerAvailable_Should_Release_SessionContainer_Only_NotLockProvider() {
		// Arrange — wire substitutes into the static facade, restoring the real ones in finally (BaseToolTests pattern).
		string tenantKey = "tenant-finding2-" + Guid.NewGuid();
		ITenantExecutionLockProvider lockProvider = Substitute.For<ITenantExecutionLockProvider>();
		// GetLock is object-typed, so an unstubbed substitute hands back null and anything that reaches the
		// facade while it is swapped in ends up at `lock (null)`. The real provider never returns null, so
		// keep the double faithful: one stable object for every key, mirroring same-key-same-lock. The
		// [NonParallelizable] on this fixture is what actually closes the window; this only keeps the failure
		// mode sane if that guard is ever lost.
		object substituteLock = new();
		lockProvider.GetLock(Arg.Any<string>()).Returns(substituteLock);
		ISessionContainerCache sessionCache = Substitute.For<ISessionContainerCache>();
		McpToolExecutionLock.Configure(lockProvider, sessionCache);
		try {
			// Act
			McpToolExecutionLock.MarkSessionContainerAvailable(tenantKey);

			// Assert
			sessionCache.Received(1).MarkAvailable(tenantKey);
			lockProvider.DidNotReceive().MarkAvailable(Arg.Any<string>());
		} finally {
			McpToolExecutionLock.Configure(
				TenantExecutionLockProvider.Shared,
				new SessionContainerCache(SessionContainerCacheDefaults.IdleTtl, SessionContainerCacheDefaults.MaxSessions));
		}
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333: the restart request runs inside the response-deadline race, so a request that has not returned when the deadline passes - a fresh worker's login, an application reloading after a compile - answers in-progress at once, saying the request is not yet confirmed and pointing at restart-status, instead of answering after a 60 s client has given up.")]
	public async Task RestartInstanceByName_Should_SayTheRequestIsPending_WhenTheDeadlinePassesBeforeTheRequestReturns() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		ManualResetEventSlim requestGate = new(false);
		FakeRestartCommand resolvedCommand = new() { RequestGate = requestGate };
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		RestartTool tool = new(new FakeRestartCommand(), ConsoleLogger.Instance, commandResolver,
			new RestartOperationRegistry()) {
			ResponseDeadlineOverride = TimeSpan.FromMilliseconds(50)
		};

		try {
			// Act
			CommandExecutionResult result = await tool.RestartInstanceByName("sandbox");

			// Assert
			string notice = string.Join(" ", result.Output.Select(message => message.Value?.ToString()));
			result.ExitCode.Should().Be(0, because: "an unanswered request is not a failure yet");
			notice.Should().Contain("has not been answered yet",
				because: "the notice must not claim the restart was accepted before the request returned");
			notice.Should().NotContain("already succeeded",
				because: "nothing about the request's outcome is known at the deadline");
			notice.Should().Contain("restart-status",
				because: "the operation is begun before the request, so restart-status can report what the request did");
		} finally {
			requestGate.Set();
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333: a restart request that fails is recorded as requestfailed, so restart-status can report it to an agent that already got an in-progress answer - not as timedout, which would claim a restart happened and only the warm-up failed.")]
	public async Task RestartInstanceByName_Should_RecordRequestFailed_WhenTheRestartRequestFails() {
		// Arrange
		FakeRestartCommand resolvedCommand = new() { ExitCodeToReturn = 1 };
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(resolvedCommand);
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-a");
		RestartOperationRegistry registry = new();
		RestartTool tool = new(new FakeRestartCommand(), ConsoleLogger.Instance, commandResolver, registry);

		// Act
		CommandExecutionResult result = await tool.RestartInstanceByName("sandbox");

		// Assert
		result.ExitCode.Should().NotBe(0, because: "the restart request failed and that is the call's answer");
		registry.GetLatest("tenant-a").Status.Should().Be(RestartOperationStatus.RequestFailed,
			because: "the operation begun before the request must end with what actually failed");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333: on the credentials path restart-status cannot report the restart, so a notice that comes before the request returned must say the outcome is unknown and that an answering instance proves nothing - after a failed request it answers because it never went down, and the new code is not loaded.")]
	public void BuildRequestPendingMessage_Should_SayTheOutcomeIsUnknown_OnTheCredentialsPath() {
		// Arrange
		const string target = "https://sandbox.example.com";

		// Act
		string notice = RestartTool.BuildRequestPendingMessage(target, RestartTool.RestartByCredentialsToolName,
			"0f8fad5bd9cb469fa16570867728950e", environmentName: null);

		// Assert
		notice.Should().Contain("has not been answered yet", because: "the request had not returned when the notice was built");
		notice.Should().Contain("do not assume new code is loaded",
			because: "after a failed request the instance never restarted, so the new code is not loaded");
		notice.Should().Contain("Ask the user before restarting again",
			because: "a restart reloads the application for every user and needs the user's decision when its predecessor's fate is unknown");
		notice.Should().NotContain("requestfailed",
			because: "restart-status cannot report a credentials-started restart, so pointing at its status would mislead");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333: by environment name, a notice that comes before the request returned points at restart-status and says what requestfailed means.")]
	public void BuildRequestPendingMessage_Should_ExplainRequestFailed_ByEnvironmentName() {
		// Arrange
		const string target = "environment 'sandbox'";

		// Act
		string notice = RestartTool.BuildRequestPendingMessage(target, RestartTool.RestartByEnvironmentNameToolName,
			"0f8fad5bd9cb469fa16570867728950e", "sandbox");

		// Assert
		notice.Should().Contain("restart-status", because: "the operation is tracked under the environment name");
		notice.Should().Contain("requestfailed: no restart is known to have happened, so ask the user, then retry once",
			because: "an agent must know what to do when restart-status says the request itself failed");
	}

	[Test]
	[Category("Unit")]
	[Description("The credentials a request brought end with its response, so a readiness wait that starts after the deadline answered goes on with the command that signed in for the restart, and restart-status reports its outcome.")]
	public async Task RestartInstanceByName_Should_FinishTheWait_WhenTheCredentialsOfTheRequestEndedAtTheDeadline() {
		// Arrange
		const string site = "https://request.example.test";
		ManualResetEventSlim requestGate = new(false);
		ManualResetEventSlim readinessEntered = new(false);
		ManualResetEventSlim readinessGate = new(false);
		FakeRestartCommand signedIn = new() {
			RequestGate = requestGate, ReadinessEntered = readinessEntered, ReadinessGate = readinessGate
		};
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-a");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns(site);
		commandResolver.Resolve<RestartCommand>(Arg.Any<RestartOptions>()).Returns(_ => signedIn,
			_ => throw new EnvironmentResolutionException("the request is over"));
		ICredentialPassthroughToolGuard guard = Substitute.For<ICredentialPassthroughToolGuard>();
		guard.IsPassthroughActive.Returns(true);
		RestartOperationRegistry registry = new();
		RestartTool tool = new(new FakeRestartCommand(), ConsoleLogger.Instance, commandResolver, registry, guard) {
			ResponseDeadlineOverride = TimeSpan.FromMilliseconds(50)
		};

		// Act
		CommandExecutionResult result = await tool.RestartInstanceByName();
		requestGate.Set();
		bool waited = readinessEntered.Wait(TimeSpan.FromSeconds(10));
		readinessGate.Set();

		// Assert
		string notice = string.Join(" ", result.Output.Select(message => message.Value?.ToString()));
		notice.Should().Contain(site, because: "the request named no environment, so its address says which site restarts");
		notice.Should().Contain("the same credentials", because: "that is how the next request finds this restart again");
		waited.Should().BeTrue(because: "the restart was accepted, so its readiness has to be watched");
		SpinWait.SpinUntil(() => registry.GetLatest("tenant-a").Status != RestartOperationStatus.Running,
			TimeSpan.FromSeconds(10));
		registry.GetLatest("tenant-a").Status.Should().Be(RestartOperationStatus.Ready,
			because: "the site came back, and a caller that polls has to learn it");
	}

	private sealed class FakeRestartCommand : RestartCommand {
		public RestartOptions? CapturedOptions { get; private set; }
		public RestartOptions? CapturedReadinessOptions { get; private set; }

		public int ExitCodeToReturn { get; init; } = 0;
		public bool ReadyToReturn { get; init; } = true;

		/// <summary>Signaled the moment <see cref="WaitForReadiness"/> is entered, so a test can open a concurrency window.</summary>
		public ManualResetEventSlim? ReadinessEntered { get; init; }

		/// <summary>When set, <see cref="WaitForReadiness"/> blocks on this gate so a test can force the response-deadline
		/// branch or hold the lock-free wait open while it probes a concurrent call.</summary>
		public ManualResetEventSlim? ReadinessGate { get; init; }

		/// <summary>When set, <see cref="Execute"/> blocks on this gate so a test can hold the restart request past the
		/// response deadline.</summary>
		public ManualResetEventSlim? RequestGate { get; init; }

		public FakeRestartCommand()
			: base(
				Substitute.For<IApplicationClient>(),
				new EnvironmentSettings(),
				Substitute.For<IServerReadinessWaiter>()) {
		}

		public override int Execute(RestartOptions options) {
			CapturedOptions = options;
			RequestGate?.Wait();
			return ExitCodeToReturn;
		}

		public override bool WaitForReadiness(RestartOptions options) {
			CapturedReadinessOptions = options;
			ReadinessEntered?.Set();
			ReadinessGate?.Wait();
			return ReadyToReturn;
		}
	}
}
