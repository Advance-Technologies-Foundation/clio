using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.MobileModules;
using Clio.Common;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>Custom mobile components at the MCP boundary: the page tools and get-component-info.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class CustomMobileComponentToolTests {

	private const string DealSummary = CustomComponentPageHarness.DealSummary;

	private static MockFileSystem Workspace() => TestMobileModules.Workspace(TestMobileModules.DealSummaryManifest);

	private static ComponentCatalogState EmptyCatalog() =>
		new([], new Dictionary<string, ComponentRegistryEntry>(), "latest", ComponentRegistrySource.Local);

	private static IMobileComponentInfoCatalog EmptyMobileCatalog() {
		IMobileComponentInfoCatalog catalog = Substitute.For<IMobileComponentInfoCatalog>();
		catalog.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(EmptyCatalog());
		return catalog;
	}

	private static Task<PageValidateResponse> Validate(string body, string workspacePath) =>
		new PageValidateTool(EmptyMobileCatalog(), Substitute.For<IComponentInfoCatalog>(), new MockFileSystem(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), TestDocumentedRequests.Unavailable(),
			TestMobileModules.Checker(Workspace())).ValidatePage(new PageValidateArgs(Body: body, WorkspacePath: workspacePath));

	private static Task<ComponentInfoResponse> GetInfo(ComponentInfoArgs args, MockFileSystem fileSystem) {
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		webCatalog.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(EmptyCatalog());
		return new ComponentInfoTool(webCatalog, EmptyMobileCatalog(), Substitute.For<IComponentRegistryDocsClient>(),
			Substitute.For<IPlatformVersionResolverFactory>(), Substitute.For<IToolCommandResolver>(),
			TestMobileModules.Reader(fileSystem)).GetComponentInfo(args);
	}

	[Test]
	[Description("validate-page accepts a declared custom component without a warning and warns about the place of an undeclared one.")]
	public async Task ValidatePage_ShouldWarnOnlyAboutUndeclaredComponent_WhenManifestExists() {
		// Act
		PageValidateResponse declared = await Validate(TestMobileModules.Body(DealSummary), TestMobileModules.WorkspaceRoot);
		PageValidateResponse undeclared = await Validate(TestMobileModules.Body("usr.Typo"), TestMobileModules.WorkspaceRoot);

		// Assert
		declared.Valid.Should().BeTrue(because: "the page is valid");
		(declared.Validation.Warnings ?? []).Should().NotContain(w => w.Contains(DealSummary), because: "a manifest declares the type");
		undeclared.Valid.Should().BeTrue(because: "validate-page does not know whether the type is new");
		undeclared.Validation.Warnings.Should().ContainSingle(w => w.Contains("usr.Typo"), because: "the type is reported once")
			.Which.Should().Contain("viewConfigDiff[0].values", because: "the agent has to find the element");
	}

	[Test]
	[Description("validate-page reports a wrong workspace path as an error of a mobile page.")]
	public async Task ValidatePage_ShouldBeInvalid_WhenWorkspacePathIsWrong() {
		// Act
		PageValidateResponse response = await Validate(TestMobileModules.Body(), "missing");

		// Assert
		response.Valid.Should().BeFalse(because: "the caller named a folder that is no workspace");
		response.Validation.Errors.Should().Contain(e => e.Contains("missing"), because: "the error names the wrong path");
	}

	[Test]
	[Description("sync-pages passes the workspace and the confirmed types of each page to the save and reports what it saved.")]
	public async Task SyncPages_ShouldCheckEachPage_WhenPagesHaveCustomComponents() {
		// Arrange
		PageUpdateCommand command = new CustomComponentPageHarness().CreateCommand();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		MockFileSystem fileSystem = new();
		PageSyncTool tool = new(resolver, fileSystem, EmptyMobileCatalog(), Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = TestMobileModules.Body(DealSummary);

		// Act
		PageSyncResponse response = await tool.SyncPages(new PageSyncArgs("dev", [
			new PageSyncPageInput(CustomComponentPageHarness.SchemaName, body),
			new PageSyncPageInput(CustomComponentPageHarness.SchemaName, body, ConfirmCustomComponents: [DealSummary])
		], Validate: false, WorkspacePath: TestMobileModules.WorkspaceRoot));

		// Assert
		response.Pages[0].Success.Should().BeFalse(because: "the user has not agreed to the component of this page");
		response.Pages[0].Error.Should().Contain("custom-component-confirmation-required", because: "the agent has to ask the user");
		response.Pages[1].Success.Should().BeTrue(because: $"the component is confirmed for this page: {response.Pages[1].Error}");
		response.Pages[1].ConfirmedCustomComponents.Should().Equal([DealSummary], because: "the summary for the user names it");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("sync-pages with verification names the confirmed types, also when the page cannot be read back.")]
	public async Task SyncPages_ShouldReportConfirmedTypes_WhenSavedPageIsVerified(bool canReadBack) {
		// Arrange
		PageUpdateCommand updateCommand = new CustomComponentPageHarness().CreateCommand();
		PageGetCommand getCommand = canReadBack
			? PageSyncToolBaselineTests.CreateGetCommandWithChecksum("verified")
			: PageSyncToolBaselineTests.CreateFailingGetCommand();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		resolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(getCommand);
		MockFileSystem fileSystem = new();
		PageSyncTool tool = new(resolver, fileSystem, EmptyMobileCatalog(), Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));

		// Act
		PageSyncResponse response = await tool.SyncPages(new PageSyncArgs("dev", [
			new PageSyncPageInput(CustomComponentPageHarness.SchemaName, TestMobileModules.Body(DealSummary),
				ConfirmCustomComponents: [DealSummary])
		], Validate: false, Verify: true, WorkspacePath: TestMobileModules.WorkspaceRoot));

		// Assert
		PageSyncPageResult page = response.Pages[0];
		page.Success.Should().Be(canReadBack, because: $"the page fails only when it cannot be read back: {page.Error}");
		page.ConfirmedCustomComponents.Should().Equal([DealSummary], because: "the component is saved in both cases");
	}

	[Test]
	[Description("update-page binds the kebab-case arguments and hands them to the command.")]
	public void BuildOptions_ShouldCarryCustomComponentArguments_WhenTheyArePassed() {
		// Arrange
		PageUpdateArgs args = JsonSerializer.Deserialize<PageUpdateArgs>(
			"""{"schema-name":"UsrPage","workspace-path":"C:/ws","confirm-custom-components":["usr.A","usr.B"]}""");

		// Act
		PageUpdateOptions options = PageUpdateTool.BuildOptions(args);

		// Assert
		options.WorkspacePath.Should().Be("C:/ws", because: "the command reads the manifests from there");
		options.ConfirmCustomComponents.Should().Equal(["usr.A", "usr.B"], because: "the command checks the user's agreement");
	}

	[Test]
	[Description("The mobile list has the custom components with their inputs and outputs; the web list has none.")]
	public async Task GetComponentInfo_ShouldListCustomComponents_WhenSchemaTypeIsMobile() {
		// Act
		ComponentInfoResponse mobile = await GetInfo(
			new ComponentInfoArgs(SchemaType: "mobile", WorkspacePath: TestMobileModules.WorkspaceRoot), Workspace());
		ComponentInfoResponse filtered = await GetInfo(
			new ComponentInfoArgs(SchemaType: "mobile", Search: "chart", WorkspacePath: TestMobileModules.WorkspaceRoot), Workspace());
		ComponentInfoResponse web = await GetInfo(new ComponentInfoArgs(WorkspacePath: "missing"), Workspace());

		// Assert
		CustomComponentInfo component = mobile.CustomComponents.Should().ContainSingle(because: "a manifest declares it").Subject;
		component.ComponentType.Should().Be(DealSummary, because: "that is the declared type");
		component.Inputs.Should().Equal(["title", "progress"], because: "the agent binds them");
		component.Outputs.Should().Equal(["openRecord"], because: "the agent handles it");
		filtered.CustomComponents.Should().BeNull(because: "the search does not match the type");
		web.Success.Should().BeTrue(because: "the web catalog does not use the workspace path");
		web.CustomComponents.Should().BeNull(because: "the manifests are for mobile modules");
	}

	[Test]
	[Description("A declared custom type gives a detail answer; absent inputs are omitted, not shown as an empty list.")]
	public async Task GetComponentInfo_ShouldReturnDetail_WhenTypeIsDeclared() {
		// Arrange
		MockFileSystem workspace = TestMobileModules.Workspace(
			"""{"manifestVersion":1,"viewElements":[{"type":"usr.A","outputs":[]}]}""");

		// Act
		ComponentInfoResponse response = await GetInfo(new ComponentInfoArgs(
			ComponentType: "usr.A", SchemaType: "mobile", WorkspacePath: TestMobileModules.WorkspaceRoot), workspace);

		// Assert
		response.Success.Should().BeTrue(because: "a manifest declares the type");
		response.Mode.Should().Be("detail", because: "one type was asked for");
		string json = JsonSerializer.Serialize(response);
		json.Should().Contain("\"outputs\":[]", because: "the element has no outputs")
			.And.NotContain("\"inputs\"", because: "the manifest does not say which inputs it has");
	}

	[Test]
	[Description("A refused argument stays an error, also for a type that a manifest declares.")]
	public async Task GetComponentInfo_ShouldKeepArgumentError_WhenTypeIsDeclared() {
		// Act
		ComponentInfoResponse response = await GetInfo(new ComponentInfoArgs(ComponentType: DealSummary, SchemaType: "mobile",
			Version: "not a version", WorkspacePath: TestMobileModules.WorkspaceRoot), Workspace());

		// Assert
		response.Success.Should().BeFalse(because: "the caller has to correct the argument");
		response.Error.Should().Contain("not a version", because: "the error names it");
	}

	[Test]
	[Description("An unknown type stays not found, and a missing workspace is said so.")]
	public async Task GetComponentInfo_ShouldExplain_WhenComponentsAreNotKnown() {
		// Act
		ComponentInfoResponse unknown = await GetInfo(new ComponentInfoArgs(
			ComponentType: "usr.Typo", SchemaType: "mobile", WorkspacePath: TestMobileModules.WorkspaceRoot), Workspace());
		ComponentInfoResponse noWorkspace = await GetInfo(new ComponentInfoArgs(SchemaType: "mobile"), new MockFileSystem());
		ComponentInfoResponse wrongPath = await GetInfo(
			new ComponentInfoArgs(SchemaType: "mobile", WorkspacePath: "missing"), Workspace());

		// Assert
		unknown.Success.Should().BeFalse(because: "neither the catalog nor a manifest has the type");
		noWorkspace.Success.Should().BeTrue(because: "the catalog is still listed");
		noWorkspace.CustomComponentsWarnings.Should().ContainSingle(w => w.Contains("workspace-path"), because: "the argument solves it");
		wrongPath.Success.Should().BeFalse(because: "the caller named a folder that is no workspace");
		wrongPath.Error.Should().Contain("missing", because: "the error names the wrong path");
	}

	[Test]
	[Description("The CLI command prints the same custom components, also in the human-readable form.")]
	public async Task ComponentInfoCommand_ShouldPrintCustomComponents_WhenPretty() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ComponentInfoCommand command = new(Substitute.For<IComponentInfoCatalog>(), EmptyMobileCatalog(),
			Substitute.For<IComponentRegistryDocsClient>(), Substitute.For<IPlatformVersionResolverFactory>(),
			Substitute.For<ISettingsRepository>(), logger, TestMobileModules.Reader(Workspace()));

		// Act
		int exitCode = await command.ExecuteAsync(new ComponentInfoCommandOptions {
			SchemaType = "mobile", WorkspacePath = TestMobileModules.WorkspaceRoot, Pretty = true
		}, CancellationToken.None);

		// Assert
		exitCode.Should().Be(0, because: "the list was built");
		logger.Received(1).WriteLine(Arg.Is<string>(text =>
			text.Contains("usr.DealSummary  inputs=[title, progress]  outputs=[openRecord]")));
	}
}
