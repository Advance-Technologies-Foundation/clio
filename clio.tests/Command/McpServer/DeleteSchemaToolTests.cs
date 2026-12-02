using System.Collections.Generic;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class DeleteSchemaToolTests {

	[Test]
	[Category("Unit")]
	public void DeleteSchema_Should_Resolve_Command_For_Requested_Environment() {
		ConsoleLogger.Instance.ClearMessages();
		FakeDeleteSchemaCommand defaultCommand = new();
		FakeDeleteSchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DeleteSchemaCommand>(Arg.Any<DeleteSchemaOptions>())
			.Returns(resolvedCommand);
		DeleteSchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		CommandExecutionResult result = tool.DeleteSchema(new DeleteSchemaArgs(
			"UsrMyTask",
			"docker_fix2",
			@"C:\Projects\clio-with-core-and-ui\workspace",
			null));

		result.ExitCode.Should().Be(0);
		commandResolver.Received(1).Resolve<DeleteSchemaCommand>(Arg.Is<DeleteSchemaOptions>(options =>
			options.SchemaName == "UsrMyTask"
			&& options.Environment == "docker_fix2"
			&& options.WorkspacePath == @"C:\Projects\clio-with-core-and-ui\workspace"
			&& options.Remote == false));
		defaultCommand.CapturedOptions.Should().BeNull();
		resolvedCommand.CapturedOptions.Should().NotBeNull();
		resolvedCommand.CapturedOptions.Environment.Should().Be("docker_fix2");
		resolvedCommand.CapturedOptions.WorkspacePath.Should()
			.Be(@"C:\Projects\clio-with-core-and-ui\workspace");
		resolvedCommand.CapturedOptions.Remote.Should().BeFalse();
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	public void DeleteSchema_Should_Forward_Remote_Flag_To_Options() {
		ConsoleLogger.Instance.ClearMessages();
		FakeDeleteSchemaCommand defaultCommand = new();
		FakeDeleteSchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DeleteSchemaCommand>(Arg.Any<DeleteSchemaOptions>())
			.Returns(resolvedCommand);
		DeleteSchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		CommandExecutionResult result = tool.DeleteSchema(new DeleteSchemaArgs(
			"UsrLegacyHelper",
			"docker_fix2",
			null,
			true));

		result.ExitCode.Should().Be(0);
		resolvedCommand.CapturedOptions.Should().NotBeNull();
		resolvedCommand.CapturedOptions.SchemaName.Should().Be("UsrLegacyHelper");
		resolvedCommand.CapturedOptions.Environment.Should().Be("docker_fix2");
		resolvedCommand.CapturedOptions.Remote.Should().BeTrue();
		resolvedCommand.CapturedOptions.WorkspacePath.Should().BeNull();
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("The guarded-delete arguments schema-uid, package-name and checksum reach the command options unchanged.")]
	public void DeleteSchema_Should_Forward_Guard_Arguments_To_Options() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeDeleteSchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DeleteSchemaCommand>(Arg.Any<DeleteSchemaOptions>())
			.Returns(resolvedCommand);
		DeleteSchemaTool tool = new(new FakeDeleteSchemaCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.DeleteSchema(new DeleteSchemaArgs(
			"UsrPageModule", "docker_fix2", null, true,
			SchemaUId: "22222222-2222-2222-2222-222222222222", PackageName: "Custom", Checksum: "abc"));

		// Assert
		result.ExitCode.Should().Be(0, because: "the fake command succeeds");
		resolvedCommand.CapturedOptions.SchemaUId.Should().Be("22222222-2222-2222-2222-222222222222",
			because: "schema-uid must reach the identity precondition");
		resolvedCommand.CapturedOptions.PackageName.Should().Be("Custom",
			because: "package-name must reach the package precondition");
		resolvedCommand.CapturedOptions.Checksum.Should().Be("abc",
			because: "checksum must reach the checksum precondition");
		resolvedCommand.CapturedOptions.HasDeleteGuard.Should().BeTrue(
			because: "any of the three arguments turns the guarded path on");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("A misspelled guard argument is refused before any command runs, instead of being dropped and leaving the delete unguarded.")]
	public void DeleteSchema_ShouldRefuse_WhenGuardArgumentIsMisspelled() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		DeleteSchemaTool tool = new(new FakeDeleteSchemaCommand(), ConsoleLogger.Instance, commandResolver);
		DeleteSchemaArgs args = new("UsrPageModule", "docker_fix2", null, true) {
			ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
				["expected-checksum"] = System.Text.Json.JsonSerializer.SerializeToElement("abc")
			}
		};

		// Act
		CommandExecutionResult result = tool.DeleteSchema(args);

		// Assert
		result.ExitCode.Should().NotBe(0, because: "an unknown argument must fail the call");
		result.Output.Should().Contain(message => message.Value.ToString().Contains("'expected-checksum' -> 'checksum'"),
			because: "the error must name the correct argument");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<DeleteSchemaCommand>(default);
		ConsoleLogger.Instance.ClearMessages();
	}

	private sealed class FakeDeleteSchemaCommand : DeleteSchemaCommand {
		public DeleteSchemaOptions CapturedOptions { get; private set; }

		public FakeDeleteSchemaCommand()
			: base(
				Substitute.For<IApplicationClient>(),
				new EnvironmentSettings(),
				Substitute.For<IServiceUrlBuilder>(),
				Substitute.For<IWorkspacePathBuilder>(),
				Substitute.For<IJsonConverter>(),
				Substitute.For<IFileSystem>(),
				Substitute.For<IDeletedItemFileCleaner>()) {
		}

		public override int Execute(DeleteSchemaOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}
}
