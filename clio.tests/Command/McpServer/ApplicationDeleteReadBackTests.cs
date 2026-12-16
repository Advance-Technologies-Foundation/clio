using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using ATF.Repository.Providers;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.PackageCommand;
using Clio.Common;
using Clio.Package;
using Clio.UserEnvironment;
using Clio.WebApplication;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Covers the read-back phases of <c>delete-app</c> and of <c>uninstall-app-remote</c>: a row still present after
/// a confirmed uninstall fails the call; tables, folders and unreadable reads are warnings.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class ApplicationDeleteReadBackTests {

	[TearDown]
	public void TearDown() => ConsoleLogger.Instance.ClearMessages();

	private const string AppId = "4c3f3a3c-1d2e-4f50-8a6b-7c8d9e0f1a2b";

	private static readonly ApplicationDeletionSnapshot Snapshot = new(AppId, "HR documents", "UsrHrDocument",
		["UsrHrDocument"], [new ApplicationDeletionSchema("11111111-2222-3333-4444-555555555555", "UsrHrDocumentType",
			"EntitySchemaManager", true)], []);

	private static UninstallAppCommand BuildCommand(string answer, IApplicationDeletionVerifier? verifier = null,
		ILogger? logger = null) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(answer);
		UninstallAppCommand built = new(client, new EnvironmentSettings { Uri = "http://sandbox" },
			Substitute.For<IDataProvider>(),
			new ApplicationManager(Substitute.For<IWorkingDirectoriesProvider>(), Substitute.For<IDataProvider>(),
				Substitute.For<ISettingsRepository>(), Substitute.For<IApplicationClientFactory>(),
				Substitute.For<IApplicationInstaller>()), verifier) {
			Logger = logger ?? Substitute.For<ILogger>()
		};
		Clients.AddOrUpdate(built, client);
		return built;
	}

	private static (ApplicationDeleteTool Tool, UninstallAppCommand Command) BuildTool(
		IApplicationDeletionVerifier verifier, string uninstallAnswer = """{"success":true}""") {
		UninstallAppCommand command = BuildCommand(uninstallAnswer, verifier);
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<UninstallAppCommand>(Arg.Any<EnvironmentOptions>()).Returns(command);
		resolver.Resolve<IApplicationDeletionVerifier>(Arg.Any<EnvironmentOptions>()).Returns(verifier);
		// The real logger: the tool flushes its captured messages after the command runs.
		return (new ApplicationDeleteTool(command, ConsoleLogger.Instance, resolver), command);
	}

	private static ApplicationDeleteArgs Args() => new(AppId, EnvironmentName: "sandbox");

	private static IApplicationDeletionVerifier Verifier(ApplicationDeletionReadBack readBack) {
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Returns(Snapshot);
		verifier.ReadBack(Snapshot).Returns(readBack);
		verifier.ResetConfigurationCache(Arg.Any<ApplicationDeletionReadBack>())
			.Returns(call => call.Arg<ApplicationDeletionReadBack>());
		return verifier;
	}

	[Test]
	[Description("delete-app fails when the read-back still finds a SysPackage row, naming it in error and leftovers.")]
	public void DeleteApplication_Should_Fail_When_A_SysPackage_Row_Survives() {
		// Arrange
		IApplicationDeletionVerifier verifier = Verifier(new ApplicationDeletionReadBack(
			[new ApplicationDeletionLeftover("SysPackage", "UsrHrDocument")], [], true));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeFalse(because: "a SysPackage row left behind breaks the next create-app of that name");
		response.Error.Should().Contain("SysPackage 'UsrHrDocument'");
		response.Leftovers.Should().ContainSingle().Which.Name.Should().Be("UsrHrDocument");
		string json = JsonSerializer.Serialize(response);
		json.Should().Contain("\"leftovers\":[{\"kind\":\"SysPackage\",\"name\":\"UsrHrDocument\"}]");
	}

	[Test]
	[Description("delete-app succeeds on a clean read-back and omits leftovers and warnings from the JSON.")]
	public void DeleteApplication_Should_Succeed_When_The_Read_Back_Is_Clean() {
		// Arrange
		IApplicationDeletionVerifier verifier = Verifier(new ApplicationDeletionReadBack([], [], true));
		(ApplicationDeleteTool tool, UninstallAppCommand command) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue();
		response.Error.Should().BeNull();
		string json = JsonSerializer.Serialize(response);
		json.Should().Be("{\"success\":true,\"cache-reset\":true}");
		command.VerifyRemoval.Should().BeFalse(because: "the tool runs the read-back itself, not twice");
		verifier.Received(1).ReadBack(Snapshot);
	}

	[Test]
	[Description("delete-app keeps success true and passes table and folder warnings through.")]
	public void DeleteApplication_Should_Pass_Warnings_Through_On_Success() {
		// Arrange
		IApplicationDeletionVerifier verifier = Verifier(new ApplicationDeletionReadBack([],
			["Table UsrHrDocumentType survived the uninstall with 3 row(s)"], true));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue(because: "tables the platform keeps are warnings, not failures");
		response.Warnings.Should().ContainSingle().Which.Should().Contain("UsrHrDocumentType");
	}

	[Test]
	[Description("A read-back that throws is a 'could not verify' warning, not a failure of a confirmed uninstall.")]
	public void DeleteApplication_Should_Warn_When_The_Read_Back_Throws() {
		// Arrange
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Returns(Snapshot);
		verifier.ReadBack(Snapshot).Throws(new InvalidOperationException("site unreachable"));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue();
		response.Warnings.Should().ContainSingle().Which.Should().Contain("Could not verify");
	}

	[Test]
	[Description("A refused uninstall stays a failure and skips the read-back.")]
	public void DeleteApplication_Should_Skip_The_Read_Back_When_The_Uninstall_Is_Refused() {
		// Arrange
		IApplicationDeletionVerifier verifier = Verifier(new ApplicationDeletionReadBack([], [], true));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier,
			"""{"success":false,"errorInfo":{"message":"Application is used by another application"}}""");

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeFalse();
		verifier.DidNotReceiveWithAnyArgs().ReadBack(default!);
	}

	[Test]
	[Description("uninstall-app-remote exits 1 and logs an error per leftover row, and logs warnings as warnings.")]
	public void UninstallCommand_Should_Log_Leftovers_As_Errors_And_Warnings_As_Warnings() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		IApplicationDeletionVerifier verifier = Verifier(new ApplicationDeletionReadBack(
			[new ApplicationDeletionLeftover("SysPackage", "UsrHrDocument")], ["Table UsrHrDocumentType may survive"],
			true));
		UninstallAppCommand command = BuildCommand("""{"success":true}""", verifier, logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(1);
		logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("SysPackage row 'UsrHrDocument'")));
		logger.Received(1).WriteWarning("Table UsrHrDocumentType may survive");
	}

	[Test]
	[Description("uninstall-app-remote exits 0 on a clean read-back.")]
	public void UninstallCommand_Should_Succeed_On_A_Clean_Read_Back() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		UninstallAppCommand command = BuildCommand("""{"success":true}""",
			Verifier(new ApplicationDeletionReadBack([], [], true)), logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(0);
		logger.DidNotReceive().WriteError(Arg.Any<string>());
	}

	[Test]
	[Description("delete-app runs the configuration cache reset as its own phase after the read-back and reports its outcome.")]
	public void DeleteApplication_Should_Reset_The_Cache_After_The_Read_Back() {
		// Arrange
		ApplicationDeletionReadBack read = new([], [], false, PackageRowsGone: true);
		IApplicationDeletionVerifier verifier = Verifier(read);
		verifier.ResetConfigurationCache(read).Returns(read with {
			CacheReset = false,
			Warnings = ["The server configuration cache is stale: ..."]
		});
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		Received.InOrder(() => {
			verifier.ReadBack(Snapshot);
			verifier.ResetConfigurationCache(read);
		});
		response.Success.Should().BeTrue();
		response.Warnings.Should().ContainSingle().Which.Should().Contain("cache is stale");
	}

	[Test]
	[Description("An ambiguous app name refuses the snapshot: the uninstall still runs, success stays true, and a warning says the removal is not verified.")]
	public void DeleteApplication_Should_Warn_And_Not_Fail_When_The_Snapshot_Refuses() {
		// Arrange
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Throws(new InvalidOperationException("The name is ambiguous: it matches 2 applications"));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue(because: "the snapshot only reads; it never blocks a delete");
		response.Warnings.Should().ContainSingle().Which.Should().Contain("ambiguous");
		verifier.DidNotReceiveWithAnyArgs().ReadBack(default!);
	}

	[Test]
	[Description("The tool description and the curated contract state that an unreadable snapshot or read-back gives success true with a warning.")]
	public void DeleteApplication_Contract_Should_State_Unreadable_Reads_Are_Warnings() {
		// Arrange
		string description = typeof(ApplicationDeleteTool).GetMethod(nameof(ApplicationDeleteTool.DeleteApplication))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
		string contract = ToolContractCatalog.GetContracts([ApplicationDeleteTool.ToolName], null,
			ToolContractShortForm.FullDetail).Tools!.Single().Description;

		// Assert
		foreach (string text in new[] { description, contract }) {
			text.Should().Contain("cannot read the site gives success true with a warning");
		}
	}

	[Test]
	[Description("A cache reset that throws after a clean read-back keeps success true and warns that the configuration cache was not reset.")]
	public void DeleteApplication_Should_Keep_Success_When_The_Cache_Reset_Throws() {
		// Arrange
		ApplicationDeletionReadBack read = new([], [], false, PackageRowsGone: true);
		IApplicationDeletionVerifier verifier = Verifier(read);
		verifier.ResetConfigurationCache(read).Throws(new InvalidOperationException("reset blew up"));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue(because: "the uninstall was confirmed and the read-back is clean");
		response.Warnings.Should().ContainSingle().Which.Should().Contain("configuration cache not reset")
			.And.Contain("reset blew up");
	}

	[Test]
	[Description("uninstall-app-remote runs the cache reset after the read-back and logs what the reset reports.")]
	public void UninstallCommand_Should_Run_The_Cache_Reset_After_The_Read_Back() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationDeletionReadBack read = new([], [], false, PackageRowsGone: true);
		IApplicationDeletionVerifier verifier = Verifier(read);
		verifier.ResetConfigurationCache(read).Returns(read with { Warnings = ["cache is stale here"] });
		UninstallAppCommand command = BuildCommand("""{"success":true}""", verifier, logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(0);
		Received.InOrder(() => {
			verifier.ReadBack(Snapshot);
			verifier.ResetConfigurationCache(read);
		});
		logger.Received(1).WriteWarning("cache is stale here");
	}

	[Test]
	[Description("uninstall-app-remote keeps exit 0 when the cache reset throws, and warns the cache was not reset.")]
	public void UninstallCommand_Should_Warn_When_The_Cache_Reset_Throws() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationDeletionReadBack read = new([], [], false, PackageRowsGone: true);
		IApplicationDeletionVerifier verifier = Verifier(read);
		verifier.ResetConfigurationCache(read).Throws(new InvalidOperationException("reset blew up"));
		UninstallAppCommand command = BuildCommand("""{"success":true}""", verifier, logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(0);
		logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("configuration cache not reset")));
	}

	private const string SecretMessage = "Request to http://user:secret@host/x failed";

	[Test]
	[Description("A snapshot that throws: the uninstall still runs, the read-back is skipped, success stays true, and the warning carries the redacted reason.")]
	public void DeleteApplication_Should_Uninstall_And_Warn_Redacted_When_The_Snapshot_Throws() {
		// Arrange
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Throws(new InvalidOperationException(SecretMessage));
		(ApplicationDeleteTool tool, UninstallAppCommand command) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue();
		response.Warnings.Should().ContainSingle().Which.Should().Contain("not verified").And.NotContain("secret");
		verifier.DidNotReceiveWithAnyArgs().ReadBack(default!);
		UninstallPosts(command).Should().Be(1, because: "a snapshot only reads; it never blocks the uninstall");
	}

	[Test]
	[Description("A read-back that throws in the tool carries the redacted reason in its warning.")]
	public void DeleteApplication_Should_Redact_The_Read_Back_Failure() {
		// Arrange
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Returns(Snapshot);
		verifier.ReadBack(Snapshot).Throws(new InvalidOperationException(SecretMessage));
		(ApplicationDeleteTool tool, _) = BuildTool(verifier);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(Args());

		// Assert
		response.Success.Should().BeTrue();
		response.Warnings.Should().ContainSingle().Which.Should().Contain("Could not verify").And.NotContain("secret");
	}

	[Test]
	[Description("uninstall-app-remote: a snapshot that throws still uninstalls, exits 0, skips the read-back, and logs the redacted reason.")]
	public void UninstallCommand_Should_Uninstall_And_Warn_Redacted_When_The_Snapshot_Throws() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Throws(new InvalidOperationException(SecretMessage));
		UninstallAppCommand command = BuildCommand("""{"success":true}""", verifier, logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(0);
		UninstallPosts(command).Should().Be(1);
		verifier.DidNotReceiveWithAnyArgs().ReadBack(default!);
		logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("not verified")
			&& !text.Contains("secret")));
	}

	[Test]
	[Description("uninstall-app-remote without a verifier uninstalls and exits 0 with no warning.")]
	public void UninstallCommand_Should_Uninstall_Without_A_Verifier() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		UninstallAppCommand command = BuildCommand("""{"success":true}""", verifier: null, logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(0);
		UninstallPosts(command).Should().Be(1);
		logger.DidNotReceiveWithAnyArgs().WriteWarning(default!);
	}

	[Test]
	[Description("uninstall-app-remote: a read-back that throws keeps exit 0 and logs a redacted 'could not verify' warning.")]
	public void UninstallCommand_Should_Warn_When_The_Read_Back_Throws() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		IApplicationDeletionVerifier verifier = Substitute.For<IApplicationDeletionVerifier>();
		verifier.Snapshot(AppId).Returns(Snapshot);
		verifier.ReadBack(Snapshot).Throws(new InvalidOperationException(SecretMessage));
		UninstallAppCommand command = BuildCommand("""{"success":true}""", verifier, logger);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = AppId });

		// Assert
		exitCode.Should().Be(0, because: "the uninstall was confirmed; only its verification failed");
		logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("Could not verify")
			&& !text.Contains("secret")));
		logger.DidNotReceiveWithAnyArgs().WriteError(default!);
	}

	private static int UninstallPosts(UninstallAppCommand command) => ClientOf(command).ReceivedCalls()
		.Count(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest)
			&& ((string)call.GetArguments()[0]!).Contains("UninstallApp", StringComparison.Ordinal));

	private static IApplicationClient ClientOf(UninstallAppCommand command) =>
		Clients.TryGetValue(command, out IApplicationClient? client) ? client : throw new InvalidOperationException("unknown command");

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UninstallAppCommand, IApplicationClient>
		Clients = new();
}
