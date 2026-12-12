using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Unit coverage for the <c>get-target-package</c> probe tool: its read-only safety flags, the argument
/// mapping onto the environment-scoped command, and the failure classification an agent acts on — a
/// definitive "there is no usable target" must reach the client as such, and a failed read must not, or the
/// agent asks the user to pick another package over a network blip.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public class GetTargetPackageToolTests {

	private const string EnvironmentName = "docker_fix2";
	private const string PackageName = "UsrBrandingPkg";

	[Test]
	[Category("Unit")]
	[Description("Declares read-only, non-destructive safety flags on the get-target-package tool method so resolving the target package never prompts the host as a write would.")]
	public void GetTargetPackageTool_ShouldDeclareReadOnlySafetyFlags_WhenInspectingMcpServerToolAttribute() {
		// Arrange & Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(GetTargetPackageTool)
			.GetMethod(nameof(GetTargetPackageTool.GetTargetPackage))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		attribute.Name.Should().Be(GetTargetPackageTool.ToolName,
			because: "the tool must be published under its canonical kebab-case name");
		attribute.ReadOnly.Should().BeTrue(because: "resolving the target package only reads the environment");
		attribute.Destructive.Should().BeFalse(
			because: "a read that precedes a write must not be gated like the write itself, or the agent stops asking for it");
		attribute.Idempotent.Should().BeTrue(because: "resolving twice returns the same package");
		attribute.OpenWorld.Should().BeFalse(because: "the tool only touches the addressed Creatio environment");
	}

	[Test]
	[Category("Unit")]
	[Description("Marks the single args wrapper as required at the MCP schema level, so a call that omits args fails with a structured error instead of an opaque binding failure.")]
	public void GetTargetPackageTool_ShouldRequireArgsWrapper_WhenInspectingMethodSignature() {
		// Arrange & Act
		object[] requiredAttributes = typeof(GetTargetPackageTool)
			.GetMethod(nameof(GetTargetPackageTool.GetTargetPackage))!
			.GetParameters()[0]
			.GetCustomAttributes(typeof(RequiredAttribute), false);

		// Assert
		requiredAttributes.Should().NotBeEmpty(
			because: "the args wrapper must be schema-required so an omitted args object fails with a structured error, not an opaque MCP binding failure");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves the environment-scoped command, forwards the package the caller named, and returns the resolved package name.")]
	public void GetTargetPackage_ShouldForwardThePackageAndReturnTheResolvedName() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(
			new GetTargetPackageArgs(EnvironmentName: EnvironmentName, Package: PackageName));

		// Assert
		response.Success.Should().BeTrue(because: "the command resolved a usable target package");
		response.PackageName.Should().Be(PackageName,
			because: "the agent states this name to the user and passes it to every command of the same run");
		resolvedCommand.CapturedOptions.PackageName.Should().Be(PackageName,
			because: "a package the user named must be checked, not replaced by the environment's current package");
		resolvedCommand.CapturedOptions.Environment.Should().Be(EnvironmentName,
			because: "the probe reads the environment the caller addressed");
	}

	[Test]
	[Category("Unit")]
	[Description("Forwards an omitted package as blank so the command resolves the environment's current package instead of the tool inventing a name.")]
	public void GetTargetPackage_ShouldForwardABlankPackage_WhenTheCallerNamesNone() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		tool.GetTargetPackage(new GetTargetPackageArgs(EnvironmentName: EnvironmentName));

		// Assert
		resolvedCommand.CapturedOptions.PackageName.Should().BeNull(
			because: "the current-package convention lives in the resolver, so the tool passes the absence through untouched");
	}

	[Test]
	[Category("Unit")]
	[Description("Relays a definitive resolution failure as resolutionFailed so the agent asks the user for another package instead of retrying.")]
	public void GetTargetPackage_ShouldRelayADefinitiveFailure() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(new GetTargetPackageResponse {
			Success = false,
			ResolutionFailed = true,
			Error = "Package 'UsrBrandingPkg' is locked, so it cannot receive design-time writes."
		});
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(
			new GetTargetPackageArgs(EnvironmentName: EnvironmentName, Package: PackageName));

		// Assert
		response.Success.Should().BeFalse(because: "no usable target package was resolved");
		response.ResolutionFailed.Should().BeTrue(
			because: "the environment answered, so the agent must ask the user for another package rather than retry");
		response.Error.Should().Contain("locked", because: "the reason is what the agent relays to the user");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps a failed read non-definitive and redacts the host detail it carries, so the agent retries instead of reporting that no target package exists.")]
	public void GetTargetPackage_ShouldKeepAFailedReadNonDefinitive_AndRedactIt() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(new GetTargetPackageResponse {
			Success = false,
			ResolutionFailed = false,
			Error = "The environment could not be asked which package to deliver the data into: " +
				"connection to http://creatio.local:8080/0/DataService refused"
		});
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(
			new GetTargetPackageArgs(EnvironmentName: EnvironmentName));

		// Assert
		response.ResolutionFailed.Should().BeFalse(
			because: "the environment was never asked, so the agent must not tell the user there is no target package");
		response.Error.Should().NotContain("creatio.local",
			because: "the raw read failure can carry the target host, which must not cross the MCP boundary");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails with a structured error when environment-name is missing, before any environment is addressed.")]
	public void GetTargetPackage_ShouldFail_WhenEnvironmentNameIsMissing() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }));

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(new GetTargetPackageArgs(Package: PackageName));

		// Assert
		response.Success.Should().BeFalse(because: "there is no environment to read");
		response.Error.Should().Contain("environment-name",
			because: "the message must name the argument the caller has to add");
		response.ResolutionFailed.Should().BeNull(
			because: "a missing argument is not a failed read of the environment, so the agent must not retry the same call");
	}

	[TestCase("package-name")]
	[TestCase("packageName")]
	[TestCase("package_name")]
	[TestCase("PackageName")]
	[Category("Unit")]
	[Description("Accepts a spelling of package-name, the key the tool returns itself, as package and reports the canonical name in a warning instead of refusing the call.")]
	public void GetTargetPackage_ShouldAcceptPackageNameAsPackage_WithAWarning(string synonym) {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName) {
			ExtensionData = new() { [synonym] = JsonDocument.Parse($"\"{PackageName}\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "package-name is the key this tool returns and create-business-process takes, so it has one meaning");
		resolvedCommand.CapturedOptions.PackageName.Should().Be(PackageName,
			because: "the synonym must name the package that is checked, not fall back to the environment's current package");
		response.PackageName.Should().Be(PackageName, because: "the resolved package is still returned as package-name");
		response.Warnings.Should().ContainSingle(
			because: "the agent must learn the canonical argument name without the call failing").Which.Should()
			.Be($"Argument '{synonym}' was accepted as 'package'; use 'package' in future calls.",
				because: "the warning follows the wording describe-business-process uses for an accepted synonym");
	}

	[Test]
	[Category("Unit")]
	[Description("Omits the warnings field on an ordinary call, so a canonical call answers exactly as before.")]
	public void GetTargetPackage_ShouldOmitWarnings_WhenTheCallUsesCanonicalArguments() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }));

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(
			new GetTargetPackageArgs(EnvironmentName: EnvironmentName, Package: PackageName));

		// Assert
		response.Warnings.Should().BeNull(because: "there is nothing to note about a canonical call");
		JsonSerializer.Serialize(response).Should().NotContain("warnings",
			because: "the wire shape of a canonical call must not change");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses package and package-name sent together without classifying the refusal as a failed read of the environment.")]
	public void GetTargetPackage_ShouldRefusePackageAndPackageNameTogether_AsAnArgumentError() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName, Package: PackageName) {
			ExtensionData = new() { ["package-name"] = JsonDocument.Parse("\"OtherPkg\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeFalse(because: "two values for one argument have no single reading");
		response.ResolutionFailed.Should().BeNull(
			because: "the environment was never asked, and resolutionFailed=false would tell the agent to retry the same call");
		response.Error.Should().Contain("send only 'package'", because: "the refusal must say how to fix the call");
		resolvedCommand.CapturedOptions.Should().BeNull(because: "nothing is resolved for a contradictory call");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses two spellings of package-name sent together, since neither can be preferred without guessing.")]
	public void GetTargetPackage_ShouldRefuseTwoPackageNameSpellings_AsAnArgumentError() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName) {
			ExtensionData = new() {
				["packageName"] = JsonDocument.Parse($"\"{PackageName}\"").RootElement,
				["package_name"] = JsonDocument.Parse("\"OtherPkg\"").RootElement
			}
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeFalse(because: "two values for one argument have no single reading");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		response.Error.Should().Contain("send it once", because: "the refusal must say how to fix the call");
		resolvedCommand.CapturedOptions.Should().BeNull(because: "nothing is resolved for a contradictory call");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a blank package-name instead of accepting it, because a blank package resolves the environment's current package, not the one the caller meant to name.")]
	public void GetTargetPackage_ShouldRefuseABlankPackageName_AsAnArgumentError() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName) {
			ExtensionData = new() { ["package-name"] = JsonDocument.Parse("\"  \"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "accepting a blank synonym would report a checked package while resolving the current one");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		response.Error.Should().Contain("is blank", because: "the refusal must say what is wrong with the value");
		resolvedCommand.CapturedOptions.Should().BeNull(because: "nothing is resolved for a refused call");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the accepted-synonym warning on a definitive resolution failure, so the agent still learns the canonical name.")]
	public void GetTargetPackage_ShouldKeepThePackageNameWarning_OnAResolutionFailure() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(new GetTargetPackageResponse {
			Success = false,
			ResolutionFailed = true,
			Error = "Package 'UsrBrandingPkg' is locked, so it cannot receive design-time writes."
		}));
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName) {
			ExtensionData = new() { ["package-name"] = JsonDocument.Parse($"\"{PackageName}\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.ResolutionFailed.Should().BeTrue(because: "the environment answered that the package cannot be used");
		response.Warnings.Should().ContainSingle(because: "the synonym was accepted even though the package is unusable")
			.Which.Should().Contain("was accepted as 'package'", because: "the warning names the canonical argument");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the accepted-synonym warning when a later argument check refuses the call, so the agent fixes both in one retry.")]
	public void GetTargetPackage_ShouldKeepThePackageNameWarning_WhenEnvironmentNameIsMissing() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }));
		GetTargetPackageArgs args = new() {
			ExtensionData = new() { ["package-name"] = JsonDocument.Parse($"\"{PackageName}\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Error.Should().Contain("environment-name", because: "the missing argument is what refused the call");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		response.Warnings.Should().ContainSingle(because: "the accepted synonym is still worth reporting")
			.Which.Should().Contain("was accepted as 'package'", because: "the warning names the canonical argument");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a package-name that is not text without classifying the refusal as a failed read of the environment.")]
	public void GetTargetPackage_ShouldRefuseANonTextPackageName_AsAnArgumentError() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }));
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName) {
			ExtensionData = new() { ["package-name"] = JsonDocument.Parse("42").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeFalse(because: "a package is named by text");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		response.Error.Should().Contain("as text", because: "the refusal must say what the value has to be");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses an unknown argument without classifying the refusal as a failed read of the environment, and names the valid arguments.")]
	public void GetTargetPackage_ShouldRefuseAnUnknownArgument_AsAnArgumentError() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }));
		GetTargetPackageArgs args = new(EnvironmentName: EnvironmentName) {
			ExtensionData = new() { ["pkg"] = JsonDocument.Parse($"\"{PackageName}\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "silently ignoring the unknown argument would resolve a different package than the caller asked about");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		response.Error.Should().Contain("Valid: environment-name, package.", because: "the refusal must name the valid arguments");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps an environment-name rename hint an argument error rather than a failed read of the environment.")]
	public void GetTargetPackage_ShouldRefuseAnEnvironmentNameAlias_AsAnArgumentError() {
		// Arrange
		GetTargetPackageTool tool = CreateTool(new FakeGetTargetPackageCommand(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }));
		GetTargetPackageArgs args = new() {
			ExtensionData = new() { ["environmentName"] = JsonDocument.Parse($"\"{EnvironmentName}\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Error.Should().Contain("'environmentName' -> 'environment-name'",
			because: "environment-name spellings stay rename hints, as on every other tool");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
	}

	[TestCase("")]
	[TestCase("   ")]
	[Category("Unit")]
	[Description("Refuses a blank package instead of resolving the environment's current package, because only an omitted package means the current package and a blank one is the same mistake as a blank package-name.")]
	public void GetTargetPackage_ShouldRefuseABlankPackage_AsAnArgumentError(string blank) {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(
			new GetTargetPackageArgs(EnvironmentName: EnvironmentName, Package: blank));

		// Assert
		response.Success.Should().BeFalse(
			because: "resolving the current package for a blank name would report a package the caller did not name");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		response.Error.Should().Contain("'package' is blank", because: "the refusal must say what is wrong with the value");
		response.Error.Should().Contain("omit 'package'", because: "the refusal must say how to ask for the current package");
		resolvedCommand.CapturedOptions.Should().BeNull(because: "nothing is resolved for a refused call");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a call without the args wrapper as an argument error instead of throwing.")]
	public void GetTargetPackage_ShouldRefuseAMissingArgsWrapper_AsAnArgumentError() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName });
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(null!);

		// Assert
		response.Success.Should().BeFalse(because: "there is nothing to resolve without arguments");
		response.Error.Should().Contain("args is required", because: "the refusal must name what is missing");
		response.ResolutionFailed.Should().BeNull(because: "an argument refusal is not a failed read of the environment");
		resolvedCommand.CapturedOptions.Should().BeNull(because: "nothing is resolved for a refused call");
	}

	[Test]
	[Category("Unit")]
	[Description("Omits resolutionFailed when environment-name names no registered environment, because the same call fails the same way on every retry, and keeps the accepted-synonym warning.")]
	public void GetTargetPackage_ShouldRefuseAnUnregisteredEnvironment_AsAnArgumentError() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetTargetPackageCommand>(Arg.Any<GetTargetPackageOptions>())
			.Returns(_ => throw new EnvironmentResolutionException("Environment with key 'nowhere' not found."));
		GetTargetPackageTool tool = CreateTool(commandResolver);
		GetTargetPackageArgs args = new(EnvironmentName: "nowhere") {
			ExtensionData = new() { ["package-name"] = JsonDocument.Parse($"\"{PackageName}\"").RootElement }
		};

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(args);

		// Assert
		response.Success.Should().BeFalse(because: "an unregistered environment cannot be read");
		response.ResolutionFailed.Should().BeNull(
			because: "resolutionFailed=false would tell the agent to retry a call that fails the same way every time");
		response.Error.Should().Contain("'nowhere' not found", because: "the resolver's message says how to fix the call");
		response.Warnings.Should().ContainSingle(because: "the accepted synonym is still worth reporting")
			.Which.Should().Contain("was accepted as 'package'", because: "the warning names the canonical argument");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps a failure other than an unresolvable environment non-definitive, so the agent retries instead of fixing arguments that are correct.")]
	public void GetTargetPackage_ShouldKeepAnUnexpectedFailureNonDefinitive() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetTargetPackageCommand>(Arg.Any<GetTargetPackageOptions>())
			.Returns(_ => throw new InvalidOperationException("The session container is being rebuilt."));
		GetTargetPackageTool tool = CreateTool(commandResolver);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(new GetTargetPackageArgs(EnvironmentName: EnvironmentName));

		// Assert
		response.Success.Should().BeFalse(because: "the command could not run");
		response.ResolutionFailed.Should().BeFalse(
			because: "the environment was never asked, so the agent must not report that no target package exists");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps an EnvironmentResolutionException thrown from inside the executor non-definitive instead of reporting it as an argument refusal, because the call's own environment-name did resolve; only the resolution step is split off.")]
	public void GetTargetPackage_ShouldNotTreatAnExecutorEnvironmentResolutionFailure_AsAnArgumentRefusal() {
		// Arrange
		FakeGetTargetPackageCommand resolvedCommand = new(
			new GetTargetPackageResponse { Success = true, PackageName = PackageName }) {
			ThrowOnRun = new EnvironmentResolutionException("Environment with key 'second' not found.")
		};
		GetTargetPackageTool tool = CreateTool(resolvedCommand);

		// Act
		GetTargetPackageResponse response = tool.GetTargetPackage(new GetTargetPackageArgs(EnvironmentName: EnvironmentName));

		// Assert
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the call's own environment resolved, so the executor ran and threw");
		response.Success.Should().BeFalse(because: "the executor failed");
		response.ResolutionFailed.Should().BeFalse(
			because: "a failure inside the executor goes to onFailure, not to the argument-refusal callback");
		response.Error.Should().Contain("'second' not found", because: "the executor's redacted message is relayed");
	}

	private static GetTargetPackageTool CreateTool(FakeGetTargetPackageCommand resolvedCommand) {
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetTargetPackageCommand>(Arg.Any<GetTargetPackageOptions>())
			.Returns(resolvedCommand);
		return CreateTool(commandResolver);
	}

	private static GetTargetPackageTool CreateTool(IToolCommandResolver commandResolver) {
		return new GetTargetPackageTool(
			new FakeGetTargetPackageCommand(new GetTargetPackageResponse { Success = true, PackageName = PackageName }),
			ConsoleLogger.Instance,
			commandResolver);
	}

	private sealed class FakeGetTargetPackageCommand : GetTargetPackageCommand {

		private readonly GetTargetPackageResponse _response;

		public FakeGetTargetPackageCommand(GetTargetPackageResponse response)
			: base(Substitute.For<IPackageTargetResolver>(), Substitute.For<ILogger>()) {
			_response = response;
		}

		public GetTargetPackageOptions CapturedOptions { get; private set; }

		// Thrown from inside the executor, after the call's own environment resolved.
		public Exception ThrowOnRun { get; init; }

		public override bool TryGetTargetPackage(
			GetTargetPackageOptions options, out GetTargetPackageResponse response) {
			CapturedOptions = options;
			if (ThrowOnRun is not null) {
				throw ThrowOnRun;
			}
			response = _response;
			return _response.Success;
		}
	}
}
