using System.Text.Json;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Creatio;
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
	[Description("The error for a lookup to a schema outside the dependencies names the packages that hold it and the command that adds one; the error for an absent schema gives no dependency advice.")]
	[AllureName("a missing reference schema error names the missing package dependency")]
	public async Task LookupColumn_Should_Name_Missing_Dependency_Only_When_Schema_Exists_Elsewhere(string toolName) {
		// Arrange
		RuntimeDetectionStubServerConfiguration configuration = new(
			NetCoreHealthEnabled: true,
			NetFrameworkHealthEnabled: true,
			NetCoreServiceEnabled: false,
			NetFrameworkServiceEnabled: true,
			NetFrameworkUiMarkerEnabled: true,
			DesignerPackageName: TargetPackageName,
			DesignerSchemaName: ForeignSchemaName,
			DesignerWithoutReferenceSchemas: true);
		await StubEnvironmentStand.RunAsync("clio-missing-reference", configuration,
			async (session, environmentName, _, cancellationToken) => {
				// Act
				CallToolResult foreign = await session.CallToolAsync(toolName,
					BuildArguments(toolName, environmentName, ForeignSchemaName), cancellationToken);
				CallToolResult absent = await session.CallToolAsync(toolName,
					BuildArguments(toolName, environmentName, AbsentSchemaName), cancellationToken);

				// Assert
				string foreignText = GetText(foreign);
				foreignText.Should().Contain($"Reference schema '{ForeignSchemaName}' was not found",
					because: "the error must still say which schema the column could not reference");
				foreignText.Should().Contain("StubOwnerApp, StubCoreOwner",
					because: "the agent chooses the dependency from the packages that hold the schema");
				foreignText.Should().Contain($"add-package-dependency --package-name {TargetPackageName}",
					because: "the fix must be in the error itself");
				string absentText = GetText(absent);
				absentText.Should().Contain($"Reference schema '{AbsentSchemaName}' was not found",
					because: "an absent schema is reported by name");
				absentText.Should().NotContain("add-package-dependency",
					because: "no dependency can supply a schema that no package holds");
			});
	}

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

	private static string GetText(CallToolResult result) {
		// Relaxed escaping keeps the quotes of the message readable for the assertions.
		JsonSerializerOptions options = new() {
			Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
		};
		string text = string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
		return System.Text.RegularExpressions.Regex.Unescape(
			text + JsonSerializer.Serialize(result.StructuredContent, options));
	}
}
