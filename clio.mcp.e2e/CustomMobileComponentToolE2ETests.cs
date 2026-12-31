using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Creatio;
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

	[Test]
	[Description("get-component-info-to-file passes the workspace on, so its response has the custom component too.")]
	[AllureTag(ComponentInfoToFileTool.ToolName)]
	[AllureName("get-component-info-to-file returns a custom mobile component")]
	public async Task ComponentInfoToFileTool_Should_Return_Custom_Component() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string outputFile = Path.Combine(_workspace, "component.md");

		// Act
		ComponentInfoResponse response = await CallAsync<ComponentInfoResponse>(context, ComponentInfoToFileTool.ToolName, new() {
			["component-type"] = DeclaredType,
			["schema-type"] = "mobile",
			["workspace-path"] = _workspace,
			["output-file"] = outputFile
		});

		// Assert
		response.Success.Should().BeTrue(because: $"a manifest of the workspace declares the type: {response.Error}");
		response.CustomComponents.Should().ContainSingle(because: "one type was asked for").Which.ComponentType.Should().Be(DeclaredType,
			because: "that is the declared type");
		File.Exists(outputFile).Should().BeFalse(because: "a manifest has no documentation to write");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("update-page and sync-pages save a new custom component of a mobile page only when the user agreed to it.")]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("update-page and sync-pages refuse an unconfirmed custom component")]
	public async Task PageSaveTools_Should_Save_New_Component_Only_When_Confirmed(bool confirmed) {
		const string schemaName = "UsrDeal_MobileFormPage";
		const string body = """{"viewConfigDiff":[{"operation":"insert","name":"Summary","values":{"type":"usr.DealSummary"}}],"viewModelConfigDiff":[],"modelConfigDiff":[]}""";
		await StubEnvironmentStand.RunAsync("clio-custom-components", new RuntimeDetectionStubServerConfiguration(
			NetCoreHealthEnabled: true, NetFrameworkHealthEnabled: false, NetCoreServiceEnabled: true,
			NetFrameworkServiceEnabled: false, NetCoreUiMarkerEnabled: true, MobilePageSchemaName: schemaName),
			async (session, environmentName, stub, cancellationToken) => {
				// Arrange
				Dictionary<string, object?> page = new() { ["schema-name"] = schemaName, ["body"] = body };
				if (confirmed) {
					page["confirm-custom-components"] = new[] { DeclaredType };
				}

				// Act
				PageUpdateResponse updated = await CallAsync<PageUpdateResponse>(session, PageUpdateTool.ToolName,
					new(page) { ["environment-name"] = environmentName, ["workspace-path"] = _workspace }, cancellationToken);
				PageSyncResponse synced = await CallAsync<PageSyncResponse>(session, PageSyncTool.ToolName, new() {
					["environment-name"] = environmentName, ["workspace-path"] = _workspace, ["pages"] = new[] { page }
				}, cancellationToken);

				// Assert
				updated.Success.Should().Be(confirmed, because: $"the user has to agree to the component: {updated.Error}");
				PageSyncPageResult syncedPage = synced.Pages.Should().ContainSingle(because: "one page was sent").Subject;
				syncedPage.Success.Should().Be(confirmed, because: $"the user has to agree to the component: {syncedPage.Error}");
				if (confirmed) {
					updated.ConfirmedCustomComponents.Should().Equal([DeclaredType], because: "the summary for the user names it");
					syncedPage.ConfirmedCustomComponents.Should().Equal([DeclaredType], because: "the summary for the user names it");
				} else {
					updated.Error.Should().Contain("custom-component-confirmation-required", because: "skills look for this marker");
					syncedPage.Error.Should().Contain("custom-component-confirmation-required", because: "skills look for this marker");
				}
				IReadOnlyList<RecordedStubRequest> requests = await stub.GetRecordedRequestsAsync(cancellationToken);
				requests.Count(request => request.Url.EndsWith("/SaveSchema", StringComparison.Ordinal)).Should().Be(
					confirmed ? 2 : 0, because: "a refused save writes nothing");
			});
	}

	[Test]
	[Description("update-page, sync-pages and validate-page name an argument they cannot bind; a dropped one would turn the custom component check off unnoticed.")]
	[AllureTag(PageSyncTool.ToolName)]
	[AllureName("The page tools refuse misspelled and misplaced arguments")]
	public async Task PageTools_Should_Refuse_Arguments_They_Cannot_Bind() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		const string body = """{"viewConfigDiff":[],"viewModelConfigDiff":[],"modelConfigDiff":[]}""";

		// Act
		PageUpdateResponse updated = await CallAsync<PageUpdateResponse>(context, PageUpdateTool.ToolName, new() {
			["schema-name"] = "UsrDeal_MobileFormPage", ["body"] = body, ["workspacePath"] = _workspace
		});
		PageSyncResponse misplacedInPage = await CallAsync<PageSyncResponse>(context, PageSyncTool.ToolName, new() {
			["pages"] = new[] { new Dictionary<string, object?> {
				["schema-name"] = "UsrDeal_MobileFormPage", ["body"] = body, ["workspace-path"] = _workspace
			} }
		});
		PageSyncResponse misplacedInCall = await CallAsync<PageSyncResponse>(context, PageSyncTool.ToolName, new() {
			["confirm-custom-components"] = new[] { DeclaredType },
			["pages"] = new[] { new Dictionary<string, object?> { ["schema-name"] = "UsrDeal_MobileFormPage", ["body"] = body } }
		});
		PageValidateResponse validated = await CallAsync<PageValidateResponse>(context, PageValidateTool.ToolName, new() {
			["body"] = body, ["workspacePath"] = _workspace
		});

		// Assert
		updated.Success.Should().BeFalse(because: "the argument was not used");
		updated.Error.Should().Contain("'workspacePath' -> 'workspace-path'", because: "the caller has to rename it");
		misplacedInPage.Pages.Should().ContainSingle(because: "one page was sent")
			.Which.Error.Should().Contain("Move next to pages: 'workspace-path'", because: "the argument belongs to the call");
		misplacedInCall.Pages.Should().ContainSingle(because: "one page was sent")
			.Which.Error.Should().Contain("Move into the page: 'confirm-custom-components'", because: "the user agrees per page");
		validated.Valid.Should().BeFalse(because: "the page was not checked against the workspace");
		validated.Validation.Errors.Should().Contain(error => error.Contains("'workspace-path'"), because: "the caller has to rename it");
	}

	private static Task<TResponse> CallAsync<TResponse>(
		ArrangeContext context, string toolName, Dictionary<string, object?> args) =>
		CallAsync<TResponse>(context.Session, toolName, args, context.CancellationTokenSource.Token);

	private static async Task<TResponse> CallAsync<TResponse>(
		McpServerSession session, string toolName, Dictionary<string, object?> args, CancellationToken cancellationToken) {
		CallToolResult result = await session.CallToolAsync(
			toolName, new Dictionary<string, object?> { ["args"] = args }, cancellationToken);
		result.IsError.Should().NotBeTrue(because: "the tool returns a structured result");
		return EntitySchemaStructuredResultParser.Extract<TResponse>(result);
	}
}
