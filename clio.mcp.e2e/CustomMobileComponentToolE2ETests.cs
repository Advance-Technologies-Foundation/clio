using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests of the tools that read the module manifests of custom mobile components from a local workspace.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("custom-mobile-components")]
[NonParallelizable]
public sealed class CustomMobileComponentToolE2ETests : McpContractFixtureBase {

	private const string DeclaredType = "usr.DealSummary";

	private string _workspace = string.Empty;

	[SetUp]
	public void CreateWorkspace() {
		_workspace = ScratchDirectory.CreateUnderPhysicalTemp("clio-mobile-components");
		Directory.CreateDirectory(Path.Combine(_workspace, ".clio"));
		File.WriteAllText(Path.Combine(_workspace, ".clio", "workspaceSettings.json"), "{}");
		string module = Path.Combine(_workspace, "packages", "UsrDeals", "Files", "src", "mobile", "UsrDealModule");
		Directory.CreateDirectory(module);
		File.WriteAllText(Path.Combine(module, "module-manifest.json"), """
			{"manifestVersion":1,"module":"UsrDeals.UsrDealModule","viewElements":[
				{"type":"usr.DealSummary","inputs":["title","progress"],"outputs":["openRecord"]}]}
			""");
	}

	[TearDown]
	public void DeleteWorkspace() => ScratchDirectory.TryDelete(_workspace);

	[TestCase(DeclaredType, false)]
	[TestCase("usr.Unknown", true)]
	[Description("validate-page checks the custom components of a mobile page against the manifests of the given workspace.")]
	[AllureTag(PageValidateTool.ToolName)]
	[AllureName("validate-page warns about an undeclared custom component only")]
	public async Task PageValidateTool_Should_Warn_Only_About_Undeclared_Component(string type, bool expectWarning) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync<PageValidateResponse>(context, PageValidateTool.ToolName, new() {
			["body"] = $$"""{"viewConfigDiff":[{"operation":"insert","name":"Summary","parentName":"Main","propertyName":"items","index":0,"values":{"type":"{{type}}" } }],"viewModelConfigDiff":[],"modelConfigDiff":[]}""",
			["workspace-path"] = _workspace
		});

		// Assert
		bool hasWarning = (response.Validation.Warnings ?? []).Any(warning =>
			warning.Contains(type) && warning.Contains("viewConfigDiff[0].values"));
		hasWarning.Should().Be(expectWarning, because: "only a type that no manifest declares is a finding");
	}

	[Test]
	[Description("validate-page reports a workspace path that is no clio workspace.")]
	[AllureTag(PageValidateTool.ToolName)]
	[AllureName("validate-page rejects a wrong workspace path")]
	public async Task PageValidateTool_Should_Reject_Wrong_Workspace_Path() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync<PageValidateResponse>(context, PageValidateTool.ToolName, new() {
			["body"] = """{"viewConfigDiff":[],"viewModelConfigDiff":[],"modelConfigDiff":[]}""",
			["workspace-path"] = Path.Combine(_workspace, "missing")
		});

		// Assert
		response.Valid.Should().BeFalse(because: "a wrong path must not look like a workspace without modules");
		response.Validation.Errors.Should().Contain(error => error.Contains("not a clio workspace"),
			because: "the error says what is wrong with the path");
	}

	[Test]
	[Description("get-component-info lists the custom components of the given workspace beside the mobile catalog.")]
	[AllureTag(ComponentInfoTool.ToolName)]
	[AllureName("get-component-info lists custom mobile components")]
	public async Task ComponentInfoTool_Should_List_Custom_Components() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ComponentInfoResponse response = await CallAsync<ComponentInfoResponse>(context, ComponentInfoTool.ToolName, new() {
			["schema-type"] = "mobile",
			["workspace-path"] = _workspace
		});

		// Assert
		CustomComponentInfo component = response.CustomComponents.Should().ContainSingle(
			because: "the workspace has one module with one component").Subject;
		component.ComponentType.Should().Be(DeclaredType, because: "that is the declared type");
		component.Inputs.Should().Equal(["title", "progress"], because: "the agent binds them");
		response.Items.Should().NotBeNullOrEmpty(because: "the built-in components are still listed");
	}

	private static async Task<TResponse> CallAsync<TResponse>(
		ArrangeContext context, string toolName, Dictionary<string, object?> args) {
		CallToolResult result = await context.Session.CallToolAsync(
			toolName, new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(because: "the tool returns a structured result");
		return EntitySchemaStructuredResultParser.Extract<TResponse>(result);
	}
}
