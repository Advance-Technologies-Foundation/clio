using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class ClientUnitSchemaUpdateToolTests {

	[Test]
	[Category("Unit")]
	[Description("UpdateSchema redacts a sensitive URI/host in the command's inner error before returning it to the MCP caller (parity with the get-* schema tools).")]
	public void UpdateSchema_Should_Redact_Sensitive_Inner_Error() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeClientUnitSchemaUpdateCommand defaultCommand = new();
		FakeClientUnitSchemaUpdateCommand resolvedCommand = new() {
			ResponseToReturn = new ClientUnitSchemaUpdateResponse {
				Success = false, Error = "POST https://secret-host.example.com/0/DataService failed"
			}
		};
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ClientUnitSchemaUpdateCommand>(Arg.Any<ClientUnitSchemaUpdateOptions>())
			.Returns(resolvedCommand);
		ClientUnitSchemaUpdateTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		ClientUnitSchemaUpdateResponse response = tool.UpdateSchema(
			new ClientUnitSchemaUpdateArgs("NetworkUtilities", "var x = 1;", null, false) { EnvironmentName = "dev" });

		// Assert
		response.Success.Should().BeFalse(because: "the resolved command reported a failure");
		response.Error.Should().NotContain("secret-host.example.com",
			because: "a URI/host in the inner error must be redacted before reaching the MCP transcript");
		response.Error.Should().Contain("[redacted-uri]",
			because: "the sensitive URI is replaced with the stable redaction placeholder");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the env-sensitive tool must run the resolved command, never the startup-time injected one");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("UpdateSchema redacts a sensitive URI/host in a command-resolution exception before returning it to the MCP caller.")]
	public void UpdateSchema_Should_Redact_Sensitive_Error_When_Command_Resolution_Fails() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeClientUnitSchemaUpdateCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ClientUnitSchemaUpdateCommand>(Arg.Any<ClientUnitSchemaUpdateOptions>())
			.Returns(_ => throw new System.InvalidOperationException(
				"connect to https://secret-host.example.com/0 failed"));
		ClientUnitSchemaUpdateTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		ClientUnitSchemaUpdateResponse response = tool.UpdateSchema(
			new ClientUnitSchemaUpdateArgs("NetworkUtilities", "var x = 1;", null, false) { EnvironmentName = "dev" });

		// Assert
		response.Success.Should().BeFalse(because: "a resolution failure must surface as a failed response, not an exception");
		response.Error.Should().NotContain("secret-host.example.com",
			because: "a URI/host in the resolution exception must be redacted before reaching the MCP transcript");
		response.Error.Should().Contain("[redacted-uri]",
			because: "the sensitive URI is replaced with the stable redaction placeholder");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("UpdateSchema maps checksum, target-schema-uid, target-package-uid and require-checksum onto the command options, and leaves them unset when omitted (AC4).")]
	public void UpdateSchema_Should_Map_Guard_Arguments_To_Options() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeClientUnitSchemaUpdateCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ClientUnitSchemaUpdateCommand>(Arg.Any<ClientUnitSchemaUpdateOptions>())
			.Returns(resolvedCommand);
		ClientUnitSchemaUpdateTool tool = new(new FakeClientUnitSchemaUpdateCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		tool.UpdateSchema(new ClientUnitSchemaUpdateArgs("UsrHelper", "var x = 1;", Checksum: "c1",
			TargetSchemaUId: "aa000000-0000-0000-0000-000000000001",
			TargetPackageUId: "bb000000-0000-0000-0000-000000000001", RequireChecksum: true) { EnvironmentName = "dev" });
		ClientUnitSchemaUpdateOptions guarded = resolvedCommand.CapturedOptions;
		tool.UpdateSchema(new ClientUnitSchemaUpdateArgs("UsrHelper", "var x = 1;") { EnvironmentName = "dev" });
		ClientUnitSchemaUpdateOptions plain = resolvedCommand.CapturedOptions;

		// Assert
		guarded.ExpectedChecksum.Should().Be("c1", because: "the MCP `checksum` argument is the expected checksum");
		guarded.TargetSchemaUId.Should().Be("aa000000-0000-0000-0000-000000000001", because: "target-schema-uid is passed through");
		guarded.TargetPackageUId.Should().Be("bb000000-0000-0000-0000-000000000001", because: "target-package-uid is passed through");
		guarded.RequireChecksum.Should().BeTrue(because: "require-checksum is passed through");
		plain.ExpectedChecksum.Should().BeNull(because: "an omitted checksum leaves the write unguarded as before");
		plain.TargetSchemaUId.Should().BeNull(because: "an omitted target keeps top-layer resolution");
		plain.RequireChecksum.Should().BeFalse(because: "require-checksum is opt-in");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("UpdateSchema refuses the CLI spelling expected-checksum with a rename hint instead of dropping it and writing unguarded.")]
	public void UpdateSchema_Should_Refuse_ExpectedChecksum_Alias() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeClientUnitSchemaUpdateCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ClientUnitSchemaUpdateCommand>(Arg.Any<ClientUnitSchemaUpdateOptions>())
			.Returns(resolvedCommand);
		ClientUnitSchemaUpdateTool tool = new(new FakeClientUnitSchemaUpdateCommand(), ConsoleLogger.Instance, commandResolver);
		ClientUnitSchemaUpdateArgs args = new("UsrHelper", "var x = 1;") {
			EnvironmentName = "dev",
			ExtensionData = new System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement> {
				["expected-checksum"] = System.Text.Json.JsonDocument.Parse("\"c1\"").RootElement.Clone()
			}
		};

		// Act
		ClientUnitSchemaUpdateResponse response = tool.UpdateSchema(args);

		// Assert
		response.Success.Should().BeFalse(because: "a dropped checksum would turn a guarded write into an unguarded one");
		response.Error.Should().Contain("checksum", because: "the refusal names the MCP argument to use instead");
		resolvedCommand.CapturedOptions.Should().BeNull(because: "the refusal happens before any read or write");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("UpdateSchema refuses an unknown argument even on an unguarded call (documented in the tool description) and never resolves the command.")]
	public void UpdateSchema_Should_Refuse_UnknownArgument_OnUnguardedCall() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeClientUnitSchemaUpdateCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ClientUnitSchemaUpdateCommand>(Arg.Any<ClientUnitSchemaUpdateOptions>())
			.Returns(resolvedCommand);
		ClientUnitSchemaUpdateTool tool = new(new FakeClientUnitSchemaUpdateCommand(), ConsoleLogger.Instance, commandResolver);
		ClientUnitSchemaUpdateArgs args = new("UsrHelper", "var x = 1;") {
			EnvironmentName = "dev",
			ExtensionData = new System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement> {
				["foo"] = System.Text.Json.JsonDocument.Parse("\"bar\"").RootElement.Clone()
			}
		};

		// Act
		ClientUnitSchemaUpdateResponse response = tool.UpdateSchema(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an unknown argument may be a misspelled guard argument, so the call is refused rather than run unguarded");
		response.Error.Should().Contain("foo", because: "the refusal names the unknown argument");
		response.Error.Should().Contain(ClientUnitSchemaUpdateTool.ValidArguments,
			because: "the refusal lists the valid argument names");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<ClientUnitSchemaUpdateCommand>(default);
		resolvedCommand.CapturedOptions.Should().BeNull(because: "the refusal happens before any read or write");
		ConsoleLogger.Instance.ClearMessages();
	}

	private sealed class FakeClientUnitSchemaUpdateCommand : ClientUnitSchemaUpdateCommand {
		public ClientUnitSchemaUpdateOptions CapturedOptions { get; private set; }
		public ClientUnitSchemaUpdateResponse ResponseToReturn { get; init; }

		public FakeClientUnitSchemaUpdateCommand()
			: base(Substitute.For<IApplicationClient>(), Substitute.For<IServiceUrlBuilder>(), ConsoleLogger.Instance) {
		}

		public override bool TryUpdateSchema(
			ClientUnitSchemaUpdateOptions options, out ClientUnitSchemaUpdateResponse response) {
			CapturedOptions = options;
			response = ResponseToReturn ?? new ClientUnitSchemaUpdateResponse { Success = true };
			return response.Success;
		}
	}
}
