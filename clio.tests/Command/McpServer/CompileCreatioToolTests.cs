using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

// NonParallelizable: this fixture and InstallProcessBuilderToolTests both call
// McpToolExecutionLock.ResetConfigurationBuildReservationsForTests(), which does an UNKEYED Clear() on a
// process-global dictionary, and both hold a reservation across an await in the middle of a test. Under
// [assembly: Parallelizable(ParallelScope.Fixtures)] one fixture's TearDown can therefore clear the
// reservation the other is asserting on, with no bug present. The keys differ today (sandbox-tenant vs
// busy-tenant) so it cannot flake yet — it is one shared key away. It would flake FIRST under the
// mandated pre-commit filter, where the smaller fixture pool makes the two likelier to be co-scheduled,
// and a flaky red on the gate is how a gate stops being trusted.
[NonParallelizable]
[TestFixture]
[Property("Module", "McpServer")]
public sealed class CompileCreatioToolTests
{
	[TearDown]
	public void TearDown()
	{
		// A deadline-branch test detaches its compile; its compile reservation is released on that detached
		// continuation, which can outlive the test method. Clear the process-global reservations so a leaked
		// one cannot fast-fail the next test's compile for the shared "sandbox-tenant" key.
		McpToolExecutionLock.ResetConfigurationBuildReservationsForTests();
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises a stable MCP tool name for Creatio compilation.")]
	public void CompileCreatio_Should_Advertise_Stable_Tool_Name()
	{
		// Arrange

		// Act
		string toolName = CompileCreatioTool.CompileCreatioToolName;

		// Assert
		toolName.Should().Be("compile-creatio",
			because: "clients and tests should share one stable tool name for full and package-only compilation");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves CompileConfigurationCommand with All=true when package-name is omitted.")]
	public async Task CompileCreatio_Should_Use_Full_Compilation_When_Package_Name_Is_Omitted()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		FakeCompileConfigurationCommand resolvedCommand = new();
		commandResolver.Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));

			// Assert
			result.ExitCode.Should().Be(0,
				because: "omitting package-name should invoke the full compilation path");
			commandResolver.Received(1).Resolve<CompileConfigurationCommand>(Arg.Is<CompileConfigurationOptions>(options =>
				options.Environment == "sandbox" &&
				options.All));
			commandResolver.DidNotReceive().Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>());
			resolvedCommand.CapturedOptions.Should().NotBeNull(
				because: "the resolved full compile command should receive the forwarded options");
			resolvedCommand.CapturedOptions!.All.Should().BeTrue(
				because: "the MCP tool should set All=true for the full compilation path");
			CompileOperationRecord tracked = registry.GetLatest("sandbox-tenant");
			tracked.Should().NotBeNull(because: "compile-creatio must record the operation so compile-status can find it");
			tracked!.Status.Should().Be(CompileOperationStatus.Succeeded,
				because: "a zero exit code finalizes the tracked operation as succeeded");
			tracked.PackageName.Should().BeNull(because: "a full compilation tracks no single package name");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves CompilePackageCommand with the exact package-name when package-only compilation is requested.")]
	public async Task CompileCreatio_Should_Use_Package_Compilation_When_Package_Name_Is_Provided()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		FakeCompilePackageCommand resolvedCommand = new();
		commandResolver.Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", "MyPackage"));

			// Assert
			result.ExitCode.Should().Be(0,
				because: "providing package-name should invoke the package-only compilation path");
			commandResolver.Received(1).Resolve<CompilePackageCommand>(Arg.Is<CompilePackageOptions>(options =>
				options.Environment == "sandbox" &&
				options.PackageName == "MyPackage"));
			commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
			resolvedCommand.CapturedOptions.Should().NotBeNull(
				because: "the resolved package compile command should receive the forwarded options");
			resolvedCommand.CapturedOptions!.PackageName.Should().Be("MyPackage",
				because: "the MCP tool should preserve the exact requested package name");
			registry.GetLatest("sandbox-tenant")!.PackageName.Should().Be("MyPackage",
				because: "the tracked operation should record which package was compiled");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("process-name compiles through the CrtProcessBuilder package: the package requirement is checked first, the process compile command runs, and the tracked operation names the process so compile-status does not report it as a full compilation.")]
	public async Task CompileCreatio_Should_Use_Process_Compilation_When_Process_Name_Is_Provided()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		IRequiredPackageChecker checker = Substitute.For<IRequiredPackageChecker>();
		commandResolver.Resolve<IRequiredPackageChecker>(Arg.Any<CompileBusinessProcessOptions>()).Returns(checker);
		FakeCompileBusinessProcessCommand resolvedCommand = new();
		commandResolver.Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(
				new CompileCreatioArgs("sandbox", ProcessName: " UsrProc "));

			// Assert
			result.ExitCode.Should().Be(0, because: "process-name should invoke the process compile path");
			checker.Received(1).EnsureRequirements(Arg.Is<CompileBusinessProcessOptions>(options =>
				options.ProcessName == "UsrProc"));
			resolvedCommand.CapturedOptions!.ProcessName.Should().Be("UsrProc",
				because: "the trimmed process name is forwarded to the command");
			commandResolver.DidNotReceive().Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>());
			commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
			CompileOperationRecord tracked = registry.GetLatest("sandbox-tenant");
			tracked!.ProcessName.Should().Be("UsrProc",
				because: "a null package-name alone would read as a full compilation in compile-status");
			tracked.PackageName.Should().BeNull(because: "the package is only known once the server answers");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("A package compile through MCP runs with --wait, so the agent gets the finished build's verdict (and its CSxxxx diagnostics) instead of a success taken when compilation activity first paused (issues #1632, #1633).")]
	public async Task CompileCreatio_Should_Wait_For_Finished_Build_When_Package_Name_Is_Provided()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target-wait");
		FakeCompilePackageCommand resolvedCommand = new();
		commandResolver.Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>())
			.Returns(resolvedCommand);
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		try
		{
			// Act
			await tool.CompileCreatio(new CompileCreatioArgs("sandbox", "MyPackage"));

			// Assert
			resolvedCommand.CapturedOptions!.Wait.Should().BeTrue(
				because: "an agent treats the package compile result as proof the C# compiled, so it must be the finished build's verdict");
			resolvedCommand.CapturedOptions.WaitTimeout.Should().Be(CompilePackageOptions.DefaultWaitTimeoutSeconds,
				because: "options built directly, not by the parser, must still carry the default wait bound");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("An older CrtProcessBuilder refuses process-name before anything is sent: the requirement failure is the result and the compile command is never run.")]
	public async Task CompileCreatio_Should_Fail_Process_Compilation_When_The_Package_Is_Behind()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		IRequiredPackageChecker checker = Substitute.For<IRequiredPackageChecker>();
		checker.When(c => c.EnsureRequirements(Arg.Any<object>()))
			.Do(_ => throw new InvalidOperationException("CrtProcessBuilder 1.6.6.33 or newer is required."));
		commandResolver.Resolve<IRequiredPackageChecker>(Arg.Any<CompileBusinessProcessOptions>()).Returns(checker);
		FakeCompileBusinessProcessCommand resolvedCommand = new();
		commandResolver.Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(
				new CompileCreatioArgs("sandbox", ProcessName: "UsrProc"));

			// Assert
			result.ExitCode.Should().NotBe(0, because: "the package cannot serve the operation");
			result.Output.Should().Contain(message => message.Value.ToString()!.Contains("1.6.6.33"),
				because: "the refusal names the version the operation needs");
			resolvedCommand.CapturedOptions.Should().BeNull(because: "nothing is sent to a package that is behind");
			registry.GetLatest("sandbox-tenant")!.Status.Should().Be(CompileOperationStatus.Failed,
				because: "the tracked operation must not stay Running after a refusal");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Every way a process-name compile can fail after the reservation was taken - the package requirement refuses, the compile fails, the command throws - releases the reservation and finishes the tracked operation, so the next compile is not refused as one already running.")]
	[TestCase("requirement")]
	[TestCase("exit")]
	[TestCase("throw")]
	public async Task CompileCreatio_Should_Release_The_Reservation_When_A_Process_Compile_Fails(string failure)
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		string target = $"sandbox-target-release-{failure}";
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns(target);
		IRequiredPackageChecker checker = Substitute.For<IRequiredPackageChecker>();
		if (failure == "requirement")
		{
			checker.When(c => c.EnsureRequirements(Arg.Any<object>()))
				.Do(_ => throw new PackageRequirementException("CrtProcessBuilder 1.6.6.33 or newer is required."));
		}
		commandResolver.Resolve<IRequiredPackageChecker>(Arg.Any<CompileBusinessProcessOptions>()).Returns(checker);
		commandResolver.Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>())
			.Returns(failure switch
			{
				"exit" => new FakeCompileBusinessProcessCommand(exitCode: 1),
				"throw" => new FakeCompileBusinessProcessCommand(fault: new InvalidOperationException("boom")),
				_ => new FakeCompileBusinessProcessCommand()
			});
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(
				new CompileCreatioArgs("sandbox", ProcessName: "UsrProc"));

			// Assert
			result.ExitCode.Should().NotBe(0, because: "the compile did not succeed");
			registry.GetLatest("sandbox-tenant")!.Status.Should().Be(CompileOperationStatus.Failed,
				because: "the tracked operation must not stay Running after a failure");
			McpToolExecutionLock.TryReserveConfigurationBuild(target,
				out McpToolExecutionLock.BuildReservation reservation).Should().BeTrue(
				because: "a failed compile must not leave the environment reserved for the next one");
			McpToolExecutionLock.ReleaseConfigurationBuild(target, reservation);
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("A process compile whose request got no usable reply finishes its tracked operation as unconfirmed, whether the command reports it through exit 1 and LastOutcomeUnconfirmed or the unconfirmed exception reaches the tool; an ordinary failure finishes it as a plain failure.")]
	[TestCase("exit-unconfirmed", true)]
	[TestCase("throw-unconfirmed", true)]
	[TestCase("exit-ordinary", false)]
	[TestCase("throw-ordinary", false)]
	public async Task CompileCreatio_Should_Pass_The_Unconfirmed_Outcome_To_The_Registry_When_A_Process_Compile_Fails(
		string failure, bool expectedUnconfirmed)
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns($"sandbox-target-unconfirmed-{failure}");
		commandResolver.Resolve<IRequiredPackageChecker>(Arg.Any<CompileBusinessProcessOptions>())
			.Returns(Substitute.For<IRequiredPackageChecker>());
		// Built before Returns: configuring the service substitute inside Returns(...) breaks NSubstitute's
		// last-call tracking.
		CompileBusinessProcessCommand command = failure switch
		{
			"exit-unconfirmed" => CreateProcessCommandWhoseServiceThrows(
				new CompileRequestUnconfirmedException("CompileProcess did not answer.")),
			"throw-unconfirmed" => new FakeCompileBusinessProcessCommand(
				fault: new CompileRequestUnconfirmedException("CompileProcess did not answer.")),
			"exit-ordinary" => CreateProcessCommandWhoseServiceThrows(new InvalidOperationException("boom")),
			_ => new FakeCompileBusinessProcessCommand(fault: new InvalidOperationException("boom"))
		};
		commandResolver.Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>())
			.Returns(command);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(
				new CompileCreatioArgs("sandbox", ProcessName: "UsrProc"));

			// Assert
			result.ExitCode.Should().Be(1, because: "the compile request failed");
			CompileOperationRecord tracked = registry.GetLatest("sandbox-tenant")!;
			tracked.Status.Should().Be(CompileOperationStatus.Failed,
				because: "the tracked operation must not stay Running after a failure");
			tracked.OutcomeUnconfirmed.Should().Be(expectedUnconfirmed,
				because: "registry.Finish must receive whether the request ended without a compile verdict");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("A package that is behind surfaces as exit 1 - the recoverable code BaseTool gives the same refusal - not -1, which tells an agent not to retry and breaks the install-then-retry path.")]
	public async Task CompileCreatio_Should_Return_ExitOne_When_ThePackageRequirementFails()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		IRequiredPackageChecker checker = Substitute.For<IRequiredPackageChecker>();
		checker.When(c => c.EnsureRequirements(Arg.Any<object>()))
			.Do(_ => throw new PackageRequirementException("CrtProcessBuilder 1.6.6.33 or newer is required."));
		commandResolver.Resolve<IRequiredPackageChecker>(Arg.Any<CompileBusinessProcessOptions>()).Returns(checker);
		commandResolver.Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>())
			.Returns(new FakeCompileBusinessProcessCommand());
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(
				new CompileCreatioArgs("sandbox", ProcessName: "UsrProc"));

			// Assert
			result.ExitCode.Should().Be(1, because: "a package that is behind is fixed by installing it and retrying");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("A scope argument sent as an explicit JSON null is refused like a blank one: it binds to the same C# null an omitted argument does, and omitted means a FULL compile.")]
	[TestCase("process-name")]
	[TestCase("package-name")]
	[TestCase("Process-Name")]
	public async Task CompileCreatio_Should_Reject_An_Explicit_Null_Scope(string argumentName)
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());
		using JsonDocument raw = JsonDocument.Parse($"{{\"environment-name\":\"sandbox\",\"{argumentName}\":null}}");
		var arguments = new Dictionary<string, JsonElement> { ["args"] = raw.RootElement.Clone() };
		RequestContext<CallToolRequestParams> context =
			McpRequestContextTestFactory.CreateCallToolContext(CompileCreatioTool.CompileCreatioToolName, arguments);

		// Act
		CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox"), null, context);

		// Assert
		result.ExitCode.Should().Be(1, because: "a scope sent as null is not a request for a full compile");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("is null"),
			because: "the refusal names what was wrong with the call");
		commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("A null beside a real scope - what a client that serializes every optional field sends - is not refused: only a null that leaves no scope would become a full compile.")]
	public async Task CompileCreatio_Should_Not_Reject_A_Null_Beside_A_Real_Scope()
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());
		using JsonDocument raw = JsonDocument.Parse("{\"environment-name\":\"sandbox\",\"package-name\":null,\"process-name\":\"UsrProc\"}");
		var arguments = new Dictionary<string, JsonElement> { ["args"] = raw.RootElement.Clone() };
		RequestContext<CallToolRequestParams> context =
			McpRequestContextTestFactory.CreateCallToolContext(CompileCreatioTool.CompileCreatioToolName, arguments);

		// Act
		CommandExecutionResult result =
			await tool.CompileCreatio(new CompileCreatioArgs("sandbox", ProcessName: "UsrProc"), null, context);

		// Assert
		result.Output.Should().NotContain(message => message.Value.ToString()!.Contains("is null"),
			because: "the process-name scope stands, so the null package-name cannot turn the call into a full compile");
		commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("An absent scope argument, and one with a value, are not mistaken for an explicit null.")]
	[TestCase("{\"environment-name\":\"sandbox\"}")]
	[TestCase("{\"environment-name\":\"sandbox\",\"process-name\":\"UsrProc\"}")]
	public void ExplicitNullScope_Should_Not_Fire_For_An_Absent_Or_Valued_Scope(string json)
	{
		// Arrange
		using JsonDocument raw = JsonDocument.Parse(json);
		var arguments = new Dictionary<string, JsonElement> { ["args"] = raw.RootElement.Clone() };

		// Act
		string? found = CompileCreatioTool.ExplicitNullScope(arguments);

		// Assert
		found.Should().BeNull(because: "only a scope argument sent as null reads as one");
	}

	[Test]
	[Category("Unit")]
	[Description("A blank process-name is refused rather than read as 'no process-name', which would run a FULL compile the user never agreed to.")]
	public async Task CompileCreatio_Should_Reject_A_Blank_Process_Name()
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		// Act
		CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", ProcessName: "  "));

		// Assert
		result.ExitCode.Should().Be(1, because: "an empty scoped request is not a request for a full compile");
		commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
	}

	[TestCase("", null)]
	[TestCase("   ", null)]
	[TestCase(null, " ")]
	[Category("Unit")]
	[Description("The compile prompt treats a blank package-name or process-name the way the tool does: not as omitted, so it never hands out the full-compilation guidance for an empty scoped request.")]
	public void CompileCreatioPrompt_Should_NotOfferAFullCompile_ForABlankScope(string? packageName, string? processName)
	{
		// Arrange

		// Act
		string prompt = FsmAndCompilePrompt.CompileCreatio("sandbox", packageName, processName);

		// Assert
		prompt.Should().Contain("is not a request for a full compilation",
			because: "the tool refuses a blank scope, and the prompt must not contradict it");
		prompt.Should().NotContain("--all`",
			because: "the full-compilation guidance belongs to an omitted scope, not an empty one");
	}

	[TestCase(null, null)]
	[TestCase("MyPackage", null)]
	[TestCase(null, "UsrProc")]
	[Category("Unit")]
	[Description("ENG-102333 round 3: every compile prompt says an in-progress answer means the compile has not finished, never that it is still running server-side - a request lost with a restarted MCP server never runs.")]
	public void CompileCreatioPrompt_Should_NotPromiseTheCompileIsRunning(string? packageName, string? processName)
	{
		// Arrange

		// Act
		string prompt = FsmAndCompilePrompt.CompileCreatio("sandbox", packageName, processName);

		// Assert
		prompt.Should().Contain("the compile has not finished",
			because: "the in-progress answer does not show the environment has begun the build");
		prompt.Should().NotContain("still running server-side",
			because: "that is the claim QA showed can be false after a server restart");
	}

	[TestCase("")]
	[TestCase("   ")]
	[Category("Unit")]
	[Description("A blank package-name is refused rather than read as 'no package-name', which would run a FULL compile the user never agreed to.")]
	public async Task CompileCreatio_Should_Reject_A_Blank_Package_Name(string packageName)
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		// Act
		CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", PackageName: packageName));

		// Assert
		result.ExitCode.Should().Be(1, because: "an empty scoped request is not a request for a full compile");
		commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("package-name and process-name together are refused: process-name already names the package it compiles.")]
	public async Task CompileCreatio_Should_Reject_Package_And_Process_Name_Together()
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		// Act
		CommandExecutionResult result = await tool.CompileCreatio(
			new CompileCreatioArgs("sandbox", "Custom", "UsrProc"));

		// Assert
		result.ExitCode.Should().Be(1, because: "the two modes are exclusive");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("process-name"),
			because: "the refusal names the argument to keep");
		commandResolver.DidNotReceive().Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>());
	}

	[TestCase(null)]
	[TestCase("UsrProc")]
	[Category("Unit")]
	[Description("changed-only without package-name is refused, so a call that asked for a small build never becomes a FULL compile.")]
	public async Task CompileCreatio_Should_Refuse_Changed_Only_Without_A_Package(string processName)
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		// Act
		CommandExecutionResult result = await tool.CompileCreatio(
			new CompileCreatioArgs("sandbox", ProcessName: processName, ChangedOnly: true));

		// Assert
		result.ExitCode.Should().Be(1, because: "the argument has no meaning for this scope");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("`changed-only` works only with `package-name`"),
			because: "the refusal names the missing argument");
		commandResolver.ReceivedCalls().Should().BeEmpty(because: "nothing may be compiled or reserved");
	}

	[TestCase(true, true)]
	[TestCase(false, false)]
	[TestCase(null, false)]
	[Category("Unit")]
	[Description("changed-only reaches the package compile, and a call without it keeps the rebuild.")]
	public async Task CompileCreatio_Should_Pass_Changed_Only_To_The_Package_Compile(bool? changedOnly, bool expected)
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target-changed-only");
		FakeCompilePackageCommand resolvedCommand = new();
		commandResolver.Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>()).Returns(resolvedCommand);
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		try
		{
			// Act
			await tool.CompileCreatio(new CompileCreatioArgs("sandbox", "MyPackage", ChangedOnly: changedOnly));

			// Assert
			resolvedCommand.CapturedOptions!.ChangedOnly.Should().Be(expected,
				because: "only the caller decides that unchanged client content may stay as it is");
			resolvedCommand.CapturedOptions.Wait.Should().BeTrue(because: "the answer must be the verdict of the finished build");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[TestCase("processName", "'processName' -> 'process-name'")]
	[TestCase("ProcessName", "'ProcessName' -> 'process-name'")]
	[TestCase("package_name", "'package_name' -> 'package-name'")]
	[TestCase("changedOnly", "'changedOnly' -> 'changed-only'")]
	[TestCase("environment", "'environment' -> 'environment-name'")]
	[TestCase("timeout", "Unknown args: 'timeout'")]
	[Category("Unit")]
	[Description("A key that binds to no parameter is refused, not dropped: every scope argument is optional, so dropping a misspelled process-name or package-name would leave a request for a FULL compile, and nothing may start or be tracked.")]
	public async Task CompileCreatio_Should_Refuse_An_Unbound_Argument_Instead_Of_Compiling(string key, string expectedHint)
	{
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);
		CompileCreatioArgs args = new("sandbox") {
			ExtensionData = new Dictionary<string, JsonElement> { [key] = JsonSerializer.SerializeToElement("UsrProc") }
		};

		// Act
		CommandExecutionResult result = await tool.CompileCreatio(args);

		// Assert
		result.ExitCode.Should().Be(1, because: "an argument the tool cannot bind makes the request ambiguous");
		string message = string.Join(" ", result.Output.Select(output => output.Value?.ToString()));
		message.Should().Contain(expectedHint, because: "the refusal names the key and, when it knows one, the rename");
		message.Should().Contain("Nothing was compiled", because: "the caller must know no compile started");
		commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
		commandResolver.DidNotReceive().Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>());
		commandResolver.DidNotReceive().Resolve<CompileBusinessProcessCommand>(Arg.Any<CompileBusinessProcessOptions>());
		registry.GetLatest("sandbox-tenant").Should().BeNull(
			because: "a refused call must not leave an operation for compile-status to report");
		McpToolExecutionLock.TryReserveConfigurationBuild("sandbox-target",
			out McpToolExecutionLock.BuildReservation reservation).Should().BeTrue(
			because: "the refusal comes before the build reservation, so none may be left held");
		McpToolExecutionLock.ReleaseConfigurationBuild("sandbox-target", reservation);
	}

	[Test]
	[Category("Unit")]
	[Description("Binds compile-creatio arguments with the real MCP serializer options: kebab-case scope keys bind, and a camelCase process-name lands in the overflow bag instead of vanishing - the binding the MCP host performs, which a direct method call bypasses.")]
	public void CompileCreatioArgs_Should_RouteAMisspelledScopeToExtensionData_WhenDeserializedFromRawJson()
	{
		// Arrange
		JsonSerializerOptions options = BindingsModule.CreateMcpSerializerOptions();

		// Act
		CompileCreatioArgs kebab = JsonSerializer.Deserialize<CompileCreatioArgs>(
			"""{"environment-name":"sandbox","process-name":"UsrProc"}""", options)!;
		CompileCreatioArgs camel = JsonSerializer.Deserialize<CompileCreatioArgs>(
			"""{"environment-name":"sandbox","processName":"UsrProc"}""", options)!;
		CompileCreatioArgs changedOnly = JsonSerializer.Deserialize<CompileCreatioArgs>(
			"""{"environment-name":"sandbox","package-name":"UsrPkg","changed-only":true}""", options)!;

		// Assert
		kebab.ProcessName.Should().Be("UsrProc", because: "the advertised process-name field must bind");
		(kebab.ExtensionData is null || kebab.ExtensionData.Count == 0).Should().BeTrue(
			because: "every advertised key binds to a parameter, so nothing overflows");
		changedOnly.ChangedOnly.Should().BeTrue(because: "the advertised changed-only field must bind");
		camel.ProcessName.Should().BeNull(because: "the camelCase spelling misses the hyphen and binds to nothing");
		camel.ExtensionData.Should().ContainKey("processName",
			because: "the unbound key must be kept where the tool can refuse it");
	}

	[Test]
	[Category("Unit")]
	[Description("Records a failed tracked operation when the resolved compile command reports a non-zero exit code.")]
	public async Task CompileCreatio_Should_Record_Failed_Operation_When_Compile_Exits_NonZero()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		FakeCompileConfigurationCommand resolvedCommand = new() { ExitCodeToReturn = 1 };
		commandResolver.Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));

			// Assert
			result.ExitCode.Should().Be(1, because: "the tool must surface the command's real exit code");
			CompileOperationRecord tracked = registry.GetLatest("sandbox-tenant");
			tracked.Should().NotBeNull(because: "compile-creatio must record the operation even when it fails");
			tracked!.Status.Should().Be(CompileOperationStatus.Failed,
				because: "a non-zero exit code finalizes the tracked operation as failed");
			tracked.ExitCode.Should().Be(1, because: "the tracked operation must preserve the command's real exit code");
			tracked.FinishedUtc.Should().NotBeNull(because: "a finished operation must carry a finish timestamp");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Records a failed tracked operation and returns a caller-actionable exit code when command resolution itself throws (e.g. an unregistered environment) — resolution runs outside the resolved command's own try/catch, so this must be handled explicitly.")]
	public async Task CompileCreatio_Should_Record_Failed_Operation_When_Resolution_Throws()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		commandResolver.Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>())
			.Returns(_ => throw new EnvironmentResolutionException("Environment 'sandbox' not found."));
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));

			// Assert
			result.ExitCode.Should().Be(1,
				because: "an environment-resolution failure is an expected, caller-actionable error, not an unhandled exception");
			CompileOperationRecord tracked = registry.GetLatest("sandbox-tenant");
			tracked.Should().NotBeNull(
				because: "even a resolution failure must finalize the tracked operation, or compile-status would report it as running forever");
			tracked!.Status.Should().Be(CompileOperationStatus.Failed,
				because: "an environment-resolution failure finalizes the tracked operation as failed");
			tracked.FinishedUtc.Should().NotBeNull(
				because: "even a resolution failure must stamp a finish time so compile-status stops reporting it as running");
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects comma-separated package lists so the MCP contract remains limited to one package.")]
	public async Task CompileCreatio_Should_Reject_Comma_Separated_Package_Names()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, new CompileOperationRegistry());

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", "PkgA,PkgB"));

			// Assert
			result.ExitCode.Should().Be(1,
				because: "the MCP contract allows only one package name");
			result.Output.Should().Contain(message =>
				message.GetType() == typeof(ErrorMessage) &&
				Equals(message.Value, "`package-name` must contain exactly one package name. Comma-separated package lists are not supported by `compile-creatio`."),
				because: "the failure should explain why comma-separated package names are rejected");
			commandResolver.DidNotReceive().Resolve<CompilePackageCommand>(Arg.Any<CompilePackageOptions>());
			commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The in-progress notice names the environment, the operation-id, and the compile-status poll target so an agent can act on it without retrying.")]
	public void BuildInProgressMessage_Should_Reference_Environment_OperationId_And_PollTarget()
	{
		// Arrange

		// Act
		string message = CompileCreatioTool.BuildInProgressMessage("sandbox", "op-123", StartedUtc);

		// Assert
		message.Should().Contain("sandbox", because: "the agent must know which environment is still compiling");
		message.Should().Contain("op-123", because: "the agent needs the operation-id to poll the right operation");
		message.Should().Contain(CompileStatusTool.CompileStatusToolName,
			because: "the notice must point the agent at compile-status rather than retrying compile-creatio");
		message.Should().Contain("do NOT retry",
			because: "retrying compile-creatio while the tracked operation is still running would start a duplicate compile");
	}

	[Test]
	[Category("Unit")]
	[Description("When compilation exceeds the MCP response deadline, the tool returns exit-code 0 with an in-progress notice pointing at compile-status — the AC-#3 deadline -> FromInfo branch — instead of blocking or hard-failing the client.")]
	public async Task CompileCreatio_Should_Return_InProgressNotice_When_ResponseDeadlineExceeded()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		// The resolved compile blocks on the gate until the test releases it, so Task.Delay(deadline)
		// deterministically wins the WhenAny race (no timing dependence). The gate is released in finally so
		// the detached work completes promptly and does not hold the tenant lock past the test.
		ManualResetEventSlim executeGate = new(false);
		FakeCompileConfigurationCommand resolvedCommand = new() { ExecuteGate = executeGate };
		commandResolver.Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry)
		{
			ResponseDeadlineOverride = TimeSpan.FromMilliseconds(50)
		};

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));

			// Assert
			result.ExitCode.Should().Be(0,
				because: "an over-deadline compile returns a non-error in-progress envelope so a hard-ceiling client does not fail the call");
			result.Output.Should().Contain(
				message => message.Value != null && message.Value.ToString()!.Contains(CompileStatusTool.CompileStatusToolName),
				because: "the in-progress notice must point the agent at compile-status to poll the compile that is still running server-side");
			CompileOperationRecord tracked = registry.GetLatest("sandbox-tenant");
			tracked.Should().NotBeNull(
				because: "the operation must be tracked before the deadline fires so compile-status can report it");
			tracked!.Status.Should().Be(CompileOperationStatus.Running,
				because: "the detached compile has not finished when the response deadline returns the in-progress notice");
		}
		finally
		{
			executeGate.Set(); // release the detached work so it finalizes and frees the tenant lock
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333: when the caller stops waiting for compile-creatio (an MCP client's own request timeout cancels the call), the compile already started keeps running: the record stays 'running', a second compile for the target is refused, and the compile still finishes, records its verdict and releases the configuration-build reservation. This is the worker half the parent relies on when it keeps such a worker.")]
	public async Task CompileCreatio_Should_KeepTheOperationRunningAndFinishIt_WhenTheCallerCancelsTheCall()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		using ManualResetEventSlim executeGate = new(false);
		FakeCompileConfigurationCommand resolvedCommand = new() { ExecuteGate = executeGate };
		commandResolver.Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);
		using CancellationTokenSource caller = new();

		try
		{
			// Act
			Task<CommandExecutionResult> abandoned = tool.CompileCreatio(new CompileCreatioArgs("sandbox", null),
				cancellationToken: caller.Token);
			await caller.CancelAsync();
			Func<Task> awaitingTheCall = async () => await abandoned;
			await awaitingTheCall.Should().ThrowAsync<OperationCanceledException>(
				because: "a cancelled call is reported as cancelled; the client that cancelled is no longer waiting for a result");
			CompileOperationStatus statusAfterCancel = registry.GetLatest("sandbox-tenant")!.Status;
			CommandExecutionResult second = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));
			executeGate.Set();
			bool finished = SpinWait.SpinUntil(
				() => registry.GetLatest("sandbox-tenant")?.Status != CompileOperationStatus.Running,
				TimeSpan.FromSeconds(10));
			bool reservationReleased = SpinWait.SpinUntil(() => {
				if (!McpToolExecutionLock.TryReserveConfigurationBuild("sandbox-target",
						out McpToolExecutionLock.BuildReservation probe))
				{
					return false;
				}
				McpToolExecutionLock.ReleaseConfigurationBuild("sandbox-target", probe);
				return true;
			}, TimeSpan.FromSeconds(10));

			// Assert
			statusAfterCancel.Should().Be(CompileOperationStatus.Running,
				because: "the compile was handed to the detached heartbeat before the caller gave up, so it is still running and compile-status must say so");
			second.ExitCode.Should().Be(1,
				because: "the first compile still owns the target, so a second one must be refused rather than started beside it");
			second.Output.Should().Contain(message => message.Value != null
					&& message.Value.ToString()!.Contains(CompileStatusTool.CompileStatusToolName),
				because: "the refusal must send the caller to compile-status for the compile that is still running");
			finished.Should().BeTrue(
				because: "the compile runs to its end whatever happened to the call that started it");
			registry.GetLatest("sandbox-tenant")!.Status.Should().Be(CompileOperationStatus.Succeeded,
				because: "the verdict of the finished compile is recorded for compile-status to report");
			reservationReleased.Should().BeTrue(
				because: "the configuration-build reservation is released where the compile really ends, not when its caller stopped waiting");
		}
		finally
		{
			executeGate.Set();
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333: compile-creatio's description and its curated contract both say what to do when the agent's own MCP client stops waiting first - poll compile-status, never compile again to check, and that a compile-status with no record lists the environment's compilation history with finish times.")]
	public void CompileCreatio_Description_And_Contract_Should_Cover_A_Client_Side_Timeout()
	{
		// Arrange
		System.Reflection.MethodInfo method = typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!;
		ToolContractGetTool contractTool = new();

		// Act
		string description = ((System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;
		ToolAntiPattern recompile = contractTool
			.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]))
			.Tools!.Single().AntiPatterns!
			.Single(pattern => pattern.Pattern
				== $"{CompileCreatioTool.CompileCreatioToolName} → {CompileCreatioTool.CompileCreatioToolName}");

		// Assert
		foreach (string text in new[] { description, recompile.Why })
		{
			text.Should().Contain("Request timed out",
				because: "an agent whose client gave up must recognise the case: the compile may still be running on the stand");
			text.Should().Contain(CompileStatusTool.CompileStatusToolName,
				because: "the record of the running compile is reached through compile-status");
			text.Should().Contain("compilation-history rows",
				because: "when compile-status holds no record, it lists the environment's own compilation history rather than leaving the agent to compile again");
			text.Should().Contain("finished after your call",
				because: "the finish time is what ties a history row to this compile");
			text.Should().Contain("over seven minutes old",
				because: "one row is not a finished compile: rows arrive as each project ends");
			text.Should().Contain(CompileStatusTool.HistoryRuleSummary,
				because: "every surface that summarizes the history rule uses the one short form, with both of its exits - the user before a restart on rows alone, and a stop with the user when no row ever comes");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("compile-creatio's description, the process-name field of its contract and its process-name prompt all say that on a .NET (Core) host a successful process compile leaves the process unable to run until the application restarts, and name restart-by-environment-name as the step.")]
	public void CompileCreatio_ProcessNameSurfaces_Should_Name_The_Restart_A_NetCore_Host_Needs()
	{
		// Arrange
		System.Reflection.MethodInfo method = typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!;
		ToolContractGetTool contractTool = new();

		// Act
		string description = ((System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;
		string field = contractTool
			.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]))
			.Tools!.Single().InputSchema!.Properties!.Single(property => property.Name == CompileCreatioTool.ProcessNameArgument)
			.Description!;
		string prompt = FsmAndCompilePrompt.CompileCreatio("sandbox", null, "UsrProc");

		// Assert
		foreach (string text in new[] { description, field, prompt })
		{
			text.Should().Contain(".NET (Core) host",
				because: "only that host keeps the assembly it loaded at startup after a compile");
			text.Should().Contain(RestartTool.RestartByEnvironmentNameToolName,
				because: "the agent must be told the step that makes the compiled code run");
			text.Should().Contain("ask the user",
				because: "a restart reloads the application for every user, so it needs consent like the compile");
			text.Should().NotContain("drops every user",
				because: "whether a restart ends the users' sessions was not measured, so the text does not claim it");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Exposes destructive MCP metadata for compilation so hosts can prompt for confirmation before the long-running runtime reload.")]
	public void CompileCreatio_Should_Expose_Expected_Mcp_Metadata()
	{
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act

		// Assert
		attribute.Name.Should().Be(CompileCreatioTool.CompileCreatioToolName,
			because: "the metadata should reuse the production tool-name constant");
		attribute.ReadOnly.Should().BeFalse(
			because: "compilation changes target environment build state");
		attribute.Destructive.Should().BeTrue(
			because: "compilation forces a runtime reload that interrupts the active session, so hosts must treat it as destructive");
	}

	[Test]
	[Category("Unit")]
	[Description("Prompt guidance for compile-creatio references the exact tool name for both full and package-only compilation.")]
	public void CompileCreatioPrompt_Should_Reference_Exact_Tool_Name()
	{
		// Arrange

		// Act
		string fullPrompt = FsmAndCompilePrompt.CompileCreatio("sandbox");
		string packagePrompt = FsmAndCompilePrompt.CompileCreatio("sandbox", "MyPackage");

		// Assert
		fullPrompt.Should().Contain(CompileCreatioTool.CompileCreatioToolName,
			because: "the prompt should reference the exact MCP tool name for full compilation");
		fullPrompt.Should().Contain("--all",
			because: "the full compilation prompt should explain the corresponding CLI behavior");
		packagePrompt.Should().Contain("MyPackage",
			because: "the package compilation prompt should preserve the requested package name");
	}

	[Test]
	[Category("Unit")]
	[Description("The compile-creatio tool description carries the ENG-93157 pre-compilation confirmation trigger AND the tool-surface metadata (Destructive/Idempotent/OpenWorld) is unchanged — this PR's own regression claim (RC-20).")]
	public void CompileCreatio_Description_Should_Carry_Confirmation_Trigger()
	{
		// Arrange
		System.Reflection.MethodInfo method = typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!;

		// Act
		McpServerToolAttribute toolAttribute = (McpServerToolAttribute)method
			.GetCustomAttributes(typeof(McpServerToolAttribute), false).Single();
		System.ComponentModel.DescriptionAttribute description = (System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single();

		// Assert
		description.Description.Should().Contain("compile now or postpone",
			because: "the description must instruct the agent to offer a proceed-or-postpone choice before compiling");
		description.Description.Should().Contain("ONLY after the user confirms",
			because: "the description must gate the call on explicit user confirmation");
		description.Description.Should().Contain("standing consent",
			because: "the description must close the repeat-in-session loophole so the agent re-asks even on an identical repeated request (ENG-93157 AC-5)");
		toolAttribute.Destructive.Should().BeTrue(
			because: "compile-creatio forces a runtime reload; this PR must not change its destructive classification (RC-20)");
		toolAttribute.Idempotent.Should().BeFalse(
			because: "compilation is not idempotent; this PR must not change that classification (RC-20)");
		toolAttribute.OpenWorld.Should().BeFalse(
			because: "compile-creatio is not an open-world tool; this PR must not change that classification (RC-20)");
	}

	[Test]
	[Category("Unit")]
	[Description("The business-process trigger - a save or activation that warns the process cannot run 'until the configuration is compiled' - is named in both channels an agent reads compile-creatio through: the resident [Description] and the curated contract, which wins over the attribute in get-tool-contract.")]
	public void CompileCreatio_ProcessTrigger_Should_Appear_In_The_Description_And_The_Contract()
	{
		// Arrange
		string marker = CommandExecutionResult.CompileRequiredWarningMarker;
		string description = ((System.ComponentModel.DescriptionAttribute)typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Single()).Description;

		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]))
			.Tools!.Single();
		string preconditions = string.Join(" ", contract.Preconditions!);

		// Assert
		description.Should().Contain(marker, because: "tools/list carries the attribute, and the trigger is the server's phrase");
		preconditions.Should().Contain(marker, because: "get-tool-contract serves the curated contract, not the attribute");
		preconditions.Should().Contain("speak for that call only",
			because: "a compile an earlier save owed is not cancelled by a later call that owes none");
	}

	[Test]
	[Category("Unit")]
	[Description("A warning about the class of a user task carries the same marker as one about the C# of the process, but asks for the package of the task. The tool description, the process-name argument, the flow, the preconditions and the anti-pattern name that exception and no wider one, because the after-save script of a user task is C# of the process. The description says that a changed task and an untouched element give no warning.")]
	public void CompileCreatio_ShouldSendOnlyTheNotLoadedClassToPackageName_WhereverItNamesTheTrigger()
	{
		// Arrange
		string description = ((System.ComponentModel.DescriptionAttribute)typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Single()).Description;

		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]))
			.Tools!.Single();
		string[] triggers = [.. contract.Preconditions!
			.Append(contract.PreferredFlow!.Notes)
			.Where(text => text.Contains(CommandExecutionResult.CompileRequiredWarningMarker, StringComparison.Ordinal))];

		// Assert
		description.Should().Contain("except that a warning that the CLASS of a user task is not loaded asks for `package-name` with the package it names",
			because: "process-name compiles the package of the process and leaves the task as it was");
		description.Should().Contain("the after-save script of a user task is C# of the process: `process-name`",
			because: "that warning names a user task too, and a compile of the task's package does not build the script");
		description.Should().Contain("an element it did not touch does not (check `classLoaded` with `get-user-task-signature`)",
			because: "the package judges only what the request added or changed");
		description.Should().Contain("a process on a CHANGED task runs its previous code without a warning",
			because: "the class of a changed task is still loaded, so a missing warning does not mean that nothing is owed");
		typeof(CompileCreatioArgs).GetConstructors().SelectMany(constructor => constructor.GetParameters())
			.Single(parameter => parameter.Name == nameof(CompileCreatioArgs.ProcessName))
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description
			.Should().Contain("Not for a warning that the class of a user task is not loaded",
				because: "an agent that fills the argument reads its own description");
		contract.AntiPatterns!.Should().Contain(
			pattern => pattern.Why.Contains("for a user task whose class is not loaded", StringComparison.Ordinal)
				&& pattern.Why.Contains("an element that the call did not add or change", StringComparison.Ordinal),
			because: "the anti-pattern lists when a process owes a compile, and a list without this case forbids it");
		triggers.Should().HaveCount(3, because: "anti-vacuity: the flow and two preconditions name the trigger");
		triggers.Should().OnlyContain(
			text => text.Contains("the class of a user task is not loaded", StringComparison.OrdinalIgnoreCase)
				&& text.Contains("`package-name` it names", StringComparison.Ordinal),
			because: "an agent may read any one of them");
	}

	[Test]
	[Category("Unit")]
	[Description("An edit of a process the runtime does not interpret owes a compile although it changes no C#. Every text an agent reads names that case: the modify-business-process description, which lists when no compile is needed, the compile-creatio contract, which lists when the warning comes, and the compile-creatio description and prompt, which say what a process-name compile is for.")]
	public void CompileTrigger_Should_Name_An_Edit_Of_A_Process_The_Runtime_Does_Not_Interpret()
	{
		// Arrange
		string modifyDescription = ((System.ComponentModel.DescriptionAttribute)
			typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool)
				.GetMethod(nameof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool.ModifyBusinessProcess))!
				.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
				.Single()).Description;

		// Act
		ToolContractDefinition compileContract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]))
			.Tools!.Single();
		string preconditions = string.Join(" ", compileContract.Preconditions!);
		string createAntiPattern = compileContract.AntiPatterns!
			.Single(pattern => pattern.Pattern.StartsWith("create-business-process", StringComparison.Ordinal)).Why;
		string compileDescription = ((System.ComponentModel.DescriptionAttribute)
			typeof(CompileCreatioTool)
				.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!
				.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
				.Single()).Description;
		string compilePrompt = FsmAndCompilePrompt.CompileCreatio("sandbox", null, "UsrProc");

		// Assert
		modifyDescription.Should().Contain("or edits a process the runtime does not interpret",
			because: "the sentence promises the compile-not-required note for every other edit, and this one gets the demand");
		preconditions.Should().Contain("any edit of a process the runtime does not interpret",
			because: "an agent that reads the contract must not take the warning for a mistake when it authored no C#");
		foreach (string surface in new[] { compileDescription, compilePrompt }) {
			surface.Should().Contain("process the runtime does not interpret",
				because: "a text that names what a process-name compile is for must not leave this case out");
			surface.Should().Contain("any edit of a",
				because: "the case is any edit, not only one that changes C#");
		}
		compileDescription.Should().Contain("and for any edit of a process the runtime does not interpret - and it speaks for its own call only; everything else in an interpreted process (",
			because: "the closing rule says which edits run with no compile, and a formula edit of such a process is not one of them");
		createAntiPattern.Should().Contain("or for any edit of a process the runtime does not interpret",
			because: "it closes with 'everything else runs with no compile', so it has to name every case that does not");
	}

	[Test]
	[Category("Unit")]
	[Description("Every process-designer write that can answer with the compile warning says the signal speaks for that call only, so an agent does not read a later 'not required' as cancelling a compile an earlier save owed.")]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool), nameof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool.CreateBusinessProcess))]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool), nameof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool.ModifyBusinessProcess))]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyProcessAsNewVersionTool), nameof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersion))]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.SetActiveProcessVersionTool), nameof(Clio.Command.McpServer.Tools.ProcessDesigner.SetActiveProcessVersionTool.SetActiveProcessVersion))]
	public void ProcessWrite_Description_Should_Say_The_Compile_Signal_Is_Per_Call(Type toolType, string methodName)
	{
		// Arrange
		System.Reflection.MethodInfo method = toolType.GetMethod(methodName)!;

		// Act
		string description = ((System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Single()).Description;

		// Assert
		description.Should().Contain("THIS call only",
			because: "the compile signal is per call, and an agent must not let a later note cancel an owed compile");
	}

	[Test]
	[Category("Unit")]
	[Description("Cross-channel drift guard (RC-8): the 'standing consent' pre-compile invariant must appear in the clio-owned guaranteed MCP channels — the compile-creatio [Description], both compile prompt branches, and the get-tool-contract precondition — so an edit that drops it from any one channel fails the build. (The core-rules guide moved to clio-knowledge under #927; its copy of the invariant is guarded there, not in clio.)")]
	public void CompileConsentInvariant_Should_Appear_In_All_Clio_Channels()
	{
		// Arrange
		const string invariant = "standing consent";
		string description = ((System.ComponentModel.DescriptionAttribute)typeof(CompileCreatioTool)
			.GetMethod(nameof(CompileCreatioTool.CompileCreatio))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Single()).Description;
		string fullPrompt = FsmAndCompilePrompt.CompileCreatio("sandbox");
		string packagePrompt = FsmAndCompilePrompt.CompileCreatio("sandbox", "MyPackage");
		string precondition = string.Join(" ", new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]))
			.Tools!.Single().Preconditions!);

		// Assert
		description.Should().Contain(invariant,
			because: "the compile-creatio [Description] must carry the anti-loophole invariant");
		fullPrompt.Should().Contain(invariant,
			because: "the full-compilation prompt branch must carry the anti-loophole invariant");
		packagePrompt.Should().Contain(invariant,
			because: "the package-compilation prompt branch must carry the anti-loophole invariant");
		precondition.Should().Contain(invariant,
			because: "the get-tool-contract precondition must carry the anti-loophole invariant");
	}

	[Test]
	[Category("Unit")]
	[Description("All three compile-creatio prompt branches (full, package-only and process) carry the ENG-93157 heavy-operation warning and postpone option so the agent confirms before compiling.")]
	public void CompileCreatioPrompt_Should_Warn_And_Offer_Postpone()
	{
		// Act
		string fullPrompt = FsmAndCompilePrompt.CompileCreatio("sandbox");
		string packagePrompt = FsmAndCompilePrompt.CompileCreatio("sandbox", "MyPackage");
		string processPrompt = FsmAndCompilePrompt.CompileCreatio("sandbox", processName: "UsrProc");

		// Assert
		fullPrompt.Should().Contain("postpone",
			because: "the full-compilation prompt must offer the postpone option");
		fullPrompt.Should().Contain("HEAVY operation",
			because: "the full-compilation prompt must warn that compilation is heavy");
		packagePrompt.Should().Contain("postpone",
			because: "the package-compilation prompt must offer the postpone option");
		packagePrompt.Should().Contain("HEAVY operation",
			because: "the package-compilation prompt must warn that compilation is heavy");
		processPrompt.Should().Contain("postpone",
			because: "the process-compilation prompt must offer the postpone option");
		processPrompt.Should().Contain("HEAVY operation",
			because: "the process-compilation prompt must warn that compilation is heavy");
		processPrompt.Should().Contain("`process-name`",
			because: "the process branch must tell the agent which argument to pass");
	}

	[Test]
	[Category("Unit")]
	[Description("A same-tenant compile requested while one is already in flight fails fast with a poll-and-wait notice — mirroring the Creatio core's reject-on-concurrent-compile — instead of resolving/starting a second compile or tracking a duplicate operation.")]
	public async Task CompileCreatio_Should_FailFast_When_Compile_Already_In_Flight_For_Same_Tenant()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		// Simulate a compile already running for this tenant by holding its reservation.
		McpToolExecutionLock.TryReserveConfigurationBuild("sandbox-target", out McpToolExecutionLock.BuildReservation heldReservation).Should().BeTrue(
			because: "the first reservation for a tenant must succeed");

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));

			// Assert
			result.ExitCode.Should().Be(1,
				because: "a second concurrent same-tenant compile must not start — the core would reject it");
			result.Output.Should().Contain(
				message => message.Value != null && message.Value.ToString()!.Contains(CompileStatusTool.CompileStatusToolName),
				because: "the fast-fail must point the caller at compile-status to poll the running compile");
			commandResolver.DidNotReceive().Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
			registry.GetLatest("sandbox-tenant").Should().BeNull(
				because: "a rejected duplicate compile must not create a tracked operation record");
		}
		finally
		{
			McpToolExecutionLock.ReleaseConfigurationBuild("sandbox-target", heldReservation);
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("After a compile reservation is released, a fresh same-tenant compile proceeds normally — the reservation does not leak.")]
	public async Task CompileCreatio_Should_Proceed_After_Reservation_Released()
	{
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-tenant");
		// The configuration-build reservation is keyed by TARGET, not tenant: it guards a server-wide
		// rebuild, so it must exclude across principals and must match the key the worker-routed path uses.
		commandResolver.GetTargetKey(Arg.Any<EnvironmentOptions>()).Returns("sandbox-target");
		FakeCompileConfigurationCommand resolvedCommand = new();
		commandResolver.Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>())
			.Returns(resolvedCommand);
		ICompileOperationRegistry registry = new CompileOperationRegistry();
		CompileCreatioTool tool = new(ConsoleLogger.Instance, commandResolver, registry);

		McpToolExecutionLock.TryReserveConfigurationBuild("sandbox-target", out McpToolExecutionLock.BuildReservation heldReservation).Should().BeTrue();
		McpToolExecutionLock.ReleaseConfigurationBuild("sandbox-target", heldReservation);

		try
		{
			// Act
			CommandExecutionResult result = await tool.CompileCreatio(new CompileCreatioArgs("sandbox", null));

			// Assert
			result.ExitCode.Should().Be(0,
				because: "once the prior reservation is released the tenant is free to compile again");
			commandResolver.Received(1).Resolve<CompileConfigurationCommand>(Arg.Any<CompileConfigurationOptions>());
		}
		finally
		{
			ConsoleLogger.Instance.ClearMessages();
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The already-in-progress notice states the compile was NOT started, points at compile-status, and describes the guard's real SCOPE: it belongs to this clio process, and the platform is what serializes builds across processes (issue #1422 - the earlier wording claimed server-wide authority the guard does not have).")]
	public void CompileAlreadyInProgressMessage_Should_Explain_Reject_And_PollTarget()
	{
		// Act
		string message = CompileCreatioTool.CompileAlreadyInProgressMessage("sandbox");

		// Assert
		message.Should().Contain("sandbox", because: "the caller must know which environment is already compiling");
		message.Should().Contain("THIS clio process",
			because: "the guard is a static in one process, so the notice must not read as server-wide state");
		message.Should().Contain("not started",
			because: "the caller must know this duplicate request did not launch a compile");
		message.Should().Contain("platform",
			because: "the caller must know what actually serializes builds across processes");
		message.Should().Contain(CompileStatusTool.CompileStatusToolName,
			because: "the notice must point the caller at compile-status rather than retrying");
	}

	[Test]
	[Category("Unit")]
	[Description("The in-progress (deadline) notice reflects the core reject-not-queue semantics and warns against other environment-bound calls during compilation.")]
	public void BuildInProgressMessage_Should_Reflect_Reject_Semantics_And_Warn_Against_Concurrent_Ops()
	{
		// Act
		string message = CompileCreatioTool.BuildInProgressMessage("sandbox", "op-123", StartedUtc);

		// Assert
		message.Should().Contain("rejected, not queued",
			because: "the core serializes compilation and rejects a concurrent compile — the notice must not promise queueing");
		message.Should().Contain("restart-by-environment-name",
			because: "the notice must warn against restarting the environment mid-compile");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102333 (QA): the in-progress notice does not claim the compile was accepted - at the deadline the build request may not have reached the environment, and a server restart then loses it - and it carries the started-utc the agent compares compilation-history rows with.")]
	public void BuildInProgressMessage_Should_CarryTheStartTime_AndNotClaimTheCompileWasAccepted()
	{
		// Arrange

		// Act
		string message = CompileCreatioTool.BuildInProgressMessage("sandbox", "op-123", StartedUtc);

		// Assert
		message.Should().NotContain("accepted",
			because: "at the deadline clio may still be logging in or its request may be queued, and a request lost with a restarted server never runs");
		message.Should().Contain("started-utc 2026-10-09T08:15:30Z",
			because: "the agent ties compilation-history rows to its own compile by comparing them with this time");
		message.Should().Contain("does not say whether the environment has begun the build",
			because: "only a compilation-history row proves the build ran");
		message.Should().Contain("compilation-history rows that finished after started-utc",
			because: "after a lost record the rows are the only evidence, and only those after the call can be this compile's");
	}

	private static readonly DateTime StartedUtc = new(2026, 10, 9, 8, 15, 30, DateTimeKind.Utc);

	private sealed class FakeCompileConfigurationCommand : CompileConfigurationCommand
	{
		public CompileConfigurationOptions? CapturedOptions { get; private set; }

		public int ExitCodeToReturn { get; init; } = 0;

		/// <summary>When set, <see cref="Execute"/> blocks on this gate so a test can force the response-deadline
		/// branch deterministically, then release the detached work in its finally.</summary>
		public ManualResetEventSlim? ExecuteGate { get; init; }

		public FakeCompileConfigurationCommand()
			: base(
				Substitute.For<IApplicationClient>(),
				new EnvironmentSettings(),
				Substitute.For<IServiceUrlBuilder>(),
				Substitute.For<ICompilationHistoryPoller>(),
				Substitute.For<ILogger>(),
				Substitute.For<IInteractiveConsole>(),
				Substitute.For<IApplicationClientFactory>(),
				Substitute.For<ICompilationActivityWatcher>(),
				Substitute.For<IEnvironmentReloadWatcher>(),
				Substitute.For<ICompilationCompletionDecider>(),
				Substitute.For<ICompilationResultReader>())
		{
		}

		public override int Execute(CompileConfigurationOptions options)
		{
			CapturedOptions = options;
			ExecuteGate?.Wait();
			return ExitCodeToReturn;
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The three process save tools route a compile-required warning to the compile-creatio call the warning names, asked for first. A warning about the C# of the process names process-name and one that the class of a user task is not loaded names package-name, so a description that fixed either argument would send the agent to the wrong package for the other.")]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool), "CreateBusinessProcess")]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool), "ModifyBusinessProcess")]
	[TestCase(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyProcessAsNewVersionTool), "ModifyProcessAsNewVersion")]
	public void ProcessSaveTools_Should_RouteTheCompileToTheCallTheWarningNames(Type toolType, string methodName)
	{
		// Arrange
		System.Reflection.MethodInfo method = toolType.GetMethod(methodName)!;

		// Act
		string description = ((System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;

		// Assert
		description.Should().MatchRegex("the compile-creatio call (it|the warning) names",
			because: "only the warning knows whether the process or a user task has to be compiled");
		description.Should().Contain("user task whose class is not loaded",
			because: "the text lists the saves that owe a compile, and a process without C# owes one for such a task");
		if (toolType != typeof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool)) {
			description.Should().Contain("an untouched one gives no warning: check classLoaded with get-user-task-signature",
				because: "an edit is judged by the elements it adds or changes, so a missing warning does not clear the others");
		}
		description.Should().NotContain("compile-creatio with process-name",
			because: "that compiles the package of the process, which leaves a user task of another package as it was");
		description.Should().MatchRegex(@"\bask(ing)? the user\b",
			because: "a compile reloads the runtime for every user, so it is asked for");
		description.Should().NotMatchRegex(@"(?i)\bfull compile-creatio\b|--all",
			because: "the server compiles a not-interpretable process through process-name too, so no branch of the "
				+ "route may send the agent to a full compile of about 20 minutes");
	}

	private static CompileBusinessProcessCommand CreateProcessCommandWhoseServiceThrows(Exception fault)
	{
		ICompileBusinessProcessService service = Substitute.For<ICompileBusinessProcessService>();
		service.Compile(Arg.Any<string>(), Arg.Any<CompileBusinessProcessRequest>()).Throws(fault);
		return new CompileBusinessProcessCommand(service, Substitute.For<ILogger>());
	}

	private sealed class FakeCompileBusinessProcessCommand : CompileBusinessProcessCommand
	{
		private readonly int _exitCode;
		private readonly Exception? _fault;

		public CompileBusinessProcessOptions? CapturedOptions { get; private set; }

		public FakeCompileBusinessProcessCommand(int exitCode = 0, Exception? fault = null)
			: base(Substitute.For<ICompileBusinessProcessService>(), Substitute.For<ILogger>())
		{
			_exitCode = exitCode;
			_fault = fault;
		}

		public override int Execute(CompileBusinessProcessOptions options)
		{
			CapturedOptions = options;
			return _fault is null ? _exitCode : throw _fault;
		}
	}

	private sealed class FakeCompilePackageCommand : CompilePackageCommand
	{
		public CompilePackageOptions? CapturedOptions { get; private set; }

		public FakeCompilePackageCommand()
			: base(Substitute.For<Clio.Package.IPackageBuilder>(), Substitute.For<ILogger>(),
				Substitute.For<IInteractiveConsole>())
		{
		}

		public override int Execute(CompilePackageOptions options)
		{
			CapturedOptions = options;
			return 0;
		}
	}
}
