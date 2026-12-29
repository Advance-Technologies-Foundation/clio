using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Issue #2061: a lookup column whose reference schema lives outside the package dependencies fails with an error that
/// names the missing dependency, when a schema is created and when a column is added.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(CreateEntitySchemaTool.CreateEntitySchemaToolName)]
[NonParallelizable]
public sealed class MissingReferenceSchemaE2ETests {
	private const string TargetPackageName = "UsrStubTarget";
	private const string ForeignSchemaName = "Order";
	private const string AbsentSchemaName = "UsrNoSuchSchema";

	[TestCase(CreateEntitySchemaTool.CreateEntitySchemaToolName)]
	[TestCase(UpdateEntitySchemaTool.UpdateEntitySchemaToolName)]
	[AllureTag(CreateEntitySchemaTool.CreateEntitySchemaToolName)]
	[AllureTag(UpdateEntitySchemaTool.UpdateEntitySchemaToolName)]
	[AllureName("a missing reference schema error names the missing package dependency")]
	[AllureDescription("Requests a lookup to a schema that only packages outside the dependencies hold, then verifies that the error names those packages and the command that adds a dependency.")]
	[Description("The error for a lookup to a schema outside the dependencies names the packages that hold it and the command that adds one.")]
	public async Task LookupColumn_Should_Name_Missing_Dependency_When_Schema_Exists_Elsewhere(string toolName) {
		// Arrange
		await RunAgainstStubAsync(async (session, environmentName, cancellationToken) => {
			// Act
			CommandExecutionEnvelope execution = await CallToolAsync(session, toolName, environmentName,
				ForeignSchemaName, cancellationToken);

			// Assert
			AssertFailed(execution);
			AssertErrorContains(execution, $"Reference schema '{ForeignSchemaName}' was not found",
				"the error must still say which schema the column could not reference");
			AssertErrorContains(execution, "StubOwnerApp, StubCoreOwner",
				"the agent chooses the dependency from the packages that hold the schema");
			AssertErrorContains(execution, $"add-package-dependency --package-name {TargetPackageName}",
				"the fix must be in the error itself");
		});
	}

	[TestCase(CreateEntitySchemaTool.CreateEntitySchemaToolName)]
	[TestCase(UpdateEntitySchemaTool.UpdateEntitySchemaToolName)]
	[AllureTag(CreateEntitySchemaTool.CreateEntitySchemaToolName)]
	[AllureTag(UpdateEntitySchemaTool.UpdateEntitySchemaToolName)]
	[AllureName("an absent reference schema error gives no dependency advice")]
	[AllureDescription("Requests a lookup to a schema that no package holds, then verifies that the error names the schema and does not advise a dependency.")]
	[Description("The error for a lookup to an absent schema names the schema and gives no dependency advice.")]
	public async Task LookupColumn_Should_Give_No_Dependency_Advice_When_Schema_Does_Not_Exist(string toolName) {
		// Arrange
		await RunAgainstStubAsync(async (session, environmentName, cancellationToken) => {
			// Act
			CommandExecutionEnvelope execution = await CallToolAsync(session, toolName, environmentName,
				AbsentSchemaName, cancellationToken);

			// Assert
			AssertFailed(execution);
			AssertErrorContains(execution, $"Reference schema '{AbsentSchemaName}' was not found",
				"an absent schema is reported by name");
			AssertNoDependencyAdvice(execution);
		});
	}

	private static Task RunAgainstStubAsync(Func<McpServerSession, string, CancellationToken, Task> act) {
		RuntimeDetectionStubServerConfiguration configuration = new(
			NetCoreHealthEnabled: true,
			NetFrameworkHealthEnabled: true,
			NetCoreServiceEnabled: false,
			NetFrameworkServiceEnabled: true,
			NetFrameworkUiMarkerEnabled: true,
			DesignerPackageName: TargetPackageName,
			DesignerSchemaName: ForeignSchemaName,
			DesignerWithoutReferenceSchemas: true);
		return StubEnvironmentStand.RunAsync("clio-missing-reference", configuration,
			(session, environmentName, _, cancellationToken) => act(session, environmentName, cancellationToken));
	}

	private static Task<CommandExecutionEnvelope> CallToolAsync(McpServerSession session, string toolName,
		string environmentName, string referenceSchemaName, CancellationToken cancellationToken) =>
		AllureApi.Step($"Call {toolName} with a lookup to '{referenceSchemaName}'", async () => {
			CallToolResult result = await session.CallToolAsync(toolName,
				BuildArguments(toolName, environmentName, referenceSchemaName), cancellationToken);
			return McpCommandExecutionParser.Extract(result);
		});

	[AllureStep("Assert the call failed")]
	private static void AssertFailed(CommandExecutionEnvelope execution) =>
		execution.ExitCode.Should().NotBe(0, because: "the column cannot reference a schema that the package does not see");

	[AllureStep("Assert the Error log message contains '{expected}'")]
	private static void AssertErrorContains(CommandExecutionEnvelope execution, string expected, string reason) =>
		execution.Output.Should().Contain(
			message => message.MessageType == LogDecoratorType.Error && message.Value!.Contains(expected),
			because: reason);

	[AllureStep("Assert no log message advises a dependency")]
	private static void AssertNoDependencyAdvice(CommandExecutionEnvelope execution) =>
		execution.Output.Should().NotContain(message => message.Value!.Contains("add-package-dependency"),
			because: "no dependency can supply a schema that no package holds");

	private static Dictionary<string, object?> BuildArguments(string toolName, string environmentName,
		string referenceSchemaName) {
		Dictionary<string, string> title = new() { ["en-US"] = "Order" };
		Dictionary<string, object?> arguments = new() {
			["environment-name"] = environmentName,
			["package-name"] = TargetPackageName,
			["schema-name"] = "UsrStubVehicle"
		};
		if (toolName == CreateEntitySchemaTool.CreateEntitySchemaToolName) {
			arguments["title-localizations"] = new Dictionary<string, string> { ["en-US"] = "Vehicle" };
			arguments["columns"] = new object[] {
				new Dictionary<string, object?> {
					["name"] = "UsrOrder", ["type"] = "Lookup", ["title-localizations"] = title,
					["reference-schema-name"] = referenceSchemaName
				}
			};
		} else {
			arguments["operations"] = new object[] {
				new Dictionary<string, object?> {
					["action"] = "add", ["column-name"] = "UsrOrder", ["type"] = "Lookup",
					["title-localizations"] = title, ["reference-schema-name"] = referenceSchemaName
				}
			};
		}
		return new Dictionary<string, object?> { ["args"] = arguments };
	}
}
