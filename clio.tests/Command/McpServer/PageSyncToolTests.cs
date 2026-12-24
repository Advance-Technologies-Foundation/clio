using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NSubstitute.Core;
using NSubstitute.ExceptionExtensions;
using Clio.UserEnvironment;
using McpServerLib = ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class PageSyncToolTests {

	[Test]
	[Category("Unit")]
	[Description("Advertises a stable MCP tool name for sync-pages")]
	public void PageSyncTool_Should_Advertise_Stable_Tool_Name() {
		// Arrange

		// Act
		string toolName = PageSyncTool.ToolName;

		// Assert
		toolName.Should().Be("sync-pages",
			because: "the sync-pages MCP tool identifier must remain stable for callers");
	}

	[Test]
	[Category("Unit")]
	[Description("Marks sync-pages as destructive and not read-only")]
	public void PageSyncTool_Should_Advertise_Safety_Metadata() {
		// Arrange
		var method = typeof(PageSyncTool).GetMethod(nameof(PageSyncTool.SyncPages))!;
		var attribute = method
			.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false)
			.Cast<ModelContextProtocol.Server.McpServerToolAttribute>()
			.Single();

		// Act
		bool readOnly = attribute.ReadOnly;
		bool destructive = attribute.Destructive;

		// Assert
		readOnly.Should().BeFalse(
			because: "sync-pages mutates remote page schemas and should not be marked read-only");
		destructive.Should().BeTrue(
			because: "sync-pages modifies remote page schemas and should warn clients");
	}

	[Test]
	[Category("Unit")]
	[Description("Each page reports only the site's answer to its own save: a refused page and a saved page in one batch")]
	public async Task SyncPages_ShouldNotCarryOnePagesSiteResponseOntoAnother() {
		// Arrange - the first save is refused, the second succeeds.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		PageUpdateCommand updateCommand = ConfigureSuccessfulPageUpdateCommand(applicationClient, schemaType: 9);
		Queue<SiteHttpResponse> saves = new([
			new SiteHttpResponse(403, "{\"success\":false,\"errorInfo\":{\"message\":\"No rights to save\"}}"),
			new SiteHttpResponse(200, "{\"success\":true}")
		]);
		((IStatusPreservingApplicationClient)applicationClient)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(callInfo => callInfo.ArgAt<string>(1).Contains("SaveSchema", StringComparison.Ordinal)
				? saves.Dequeue()
				: new SiteHttpResponse(200, new JObject {
					["success"] = true,
					["schema"] = new JObject { ["body"] = "original" }
				}.ToString()));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new("dev", [
			new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers),
			new PageSyncPageInput("UsrMobile_ListPage", MobileBodyWithHandlers)
		], Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].SiteResponse.Should().BeEquivalentTo(new SiteResponse(403, "No rights to save", null,
			SiteResponse.JsonBody));
		response.Pages[1].Success.Should().BeTrue();
		response.Pages[1].SiteResponse.Should().BeNull(because: "the first page's refusal must not reach the second");
		response.Pages[0].Diagnostic!.SideEffect.Should().Be("unknown",
			because: "the 403 carries the designer's own envelope, so the application answered and may have worked");
		response.Pages[1].Diagnostic.Should().BeNull(because: "the diagnostic goes only beside a site response");
	}

	[TestCase(414, "", "none", TestName = "SyncPages_ShouldReportSideEffectNone_WhenThePageSaveIsRefusedWithAnEmpty414")]
	[TestCase(431, "", "unknown", TestName = "SyncPages_ShouldReportSideEffectUnknown_WhenThePageSaveIsAnsweredWithAnEmpty431")]
	[TestCase(401, "", "unknown", TestName = "SyncPages_ShouldReportSideEffectUnknown_WhenThePageSaveIsAnsweredWithAnEmpty401")]
	[TestCase(403, "", "unknown", TestName = "SyncPages_ShouldReportSideEffectUnknown_WhenThePageSaveIsAnsweredWithAnEmpty403")]
	[TestCase(403, "{\"success\":false,\"errorInfo\":{\"message\":\"No rights\"}}", "unknown",
		TestName = "SyncPages_ShouldReportSideEffectUnknown_WhenA403CarriesTheDesignersEnvelope")]
	[TestCase(413, "<html>Request Entity Too Large</html>", "none",
		TestName = "SyncPages_ShouldReportSideEffectNone_WhenThePageSaveIsTooLarge")]
	[TestCase(200, "{\"success\":false,\"errorInfo\":{\"message\":\"Schema is locked\"}}", "unknown",
		TestName = "SyncPages_ShouldReportSideEffectUnknown_WhenTheSaveRefusesInA200Body")]
	[TestCase(502, "", "unknown", TestName = "SyncPages_ShouldReportSideEffectUnknown_WhenAGatewayAnswersTheSave")]
	[Category("Unit")]
	[Description("Through the real update-page save: a page's save is its one write, so only a refusal without processing proves the page applied nothing")]
	public async Task SyncPages_ShouldReportThePagesProvenSideEffect(int status, string body, string sideEffect) {
		// Arrange
		PageUpdateCommand updateCommand = CreatePageUpdateCommandWithSaveAnswer(new SiteHttpResponse(status, body));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new("dev", [new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse();
		response.Pages[0].SiteResponse!.Status.Should().Be(status);
		response.Pages[0].Diagnostic!.SideEffect.Should().Be(sideEffect);
		System.Text.Json.JsonSerializer.Serialize(response.Pages[0]).Should().Contain("\"diagnostic\":{");
	}

	[TestCase(200, "{\"success\":false,\"errorInfo\":{\"message\":\"Schema is locked by another user\"}}",
		"Schema is locked by another user", "json", TestName = "SyncPages_ShouldCarryTheSiteResponse_WhenTheSaveIsRefused")]
	[TestCase(500, "<html><title>500 - Internal server error.</title></html>", null, "html",
		TestName = "SyncPages_ShouldCarryTheSiteResponse_WhenTheSaveIsAnsweredWithAnHtmlPage")]
	[TestCase(502, "", null, "empty", TestName = "SyncPages_ShouldCarryTheSiteResponse_WhenTheSaveIsAnsweredWithAnEmptyBody")]
	[Category("Unit")]
	[Description("A page whose save the site refuses carries the site's answer on its own result")]
	public async Task SyncPages_ShouldCarryTheSiteResponse_OnTheFailedPage(int status, string body, string message,
		string kind) {
		// Arrange
		PageUpdateCommand updateCommand = CreatePageUpdateCommandWithSaveAnswer(new SiteHttpResponse(status, body));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new("dev", [new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse();
		response.Pages[0].SiteResponse.Should().BeEquivalentTo(new SiteResponse(status, message, null, kind),
			because: "the failed page reports what the site answered to its save");
	}

	[Test]
	[Category("Unit")]
	[Description("sync-pages validate=false propagates onto PageUpdateOptions: the command-level mobile CONTENT chain is skipped, so a mobile body carrying a 'handlers' section still saves.")]
	public async Task SyncPages_ShouldPropagateValidateFalse_ToPageUpdateOptions() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(
			out IApplicationClient applicationClient, schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(
			because: "validate=false must reach PageUpdateOptions, otherwise the command-level mobile content chain "
				+ "would still reject the 'handlers' section that the tool-level chain already skipped");
		applicationClient.Received().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-103023: a saved page carries a write digest naming the validation verdict and the components its body wrote, so confirming the batch needs no get-page.")]
	public async Task SyncPages_ShouldReturnAWriteDigest_ForASavedPage() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(
			out IApplicationClient _, schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: $"the fixture save succeeds: {response.Pages[0].Error}");
		response.Pages[0].Digest.Should().NotBeNull(because: "every saved page reports what it wrote");
		response.Pages[0].Digest.Validation.Should().Be("skipped", because: "validate=false skipped the content chain");
		response.Pages[0].Digest.Basis.Should().Be("body", because: "sync-pages always writes the whole own body");
	}

	[Test]
	[Category("Unit")]
	[Description("sync-pages validate=true keeps the mobile content chain: the same body is rejected, which is what makes the validate=false test above a real propagation proof.")]
	public async Task SyncPages_ShouldRejectMobileHandlers_WhenValidateIsTrue() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand(schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(
			because: "mobile pages do not support a 'handlers' section when validation is on");
		response.Pages[0].Error.Should().Contain("handlers",
			because: "the caller needs to know which disallowed section was rejected");
	}

	[Test]
	[Category("Unit")]
	[Description("sync-pages validate=false does NOT drop the structural floor: a markerless web replace body is still rejected, so the tool cannot write a page it can no longer read back.")]
	public async Task SyncPages_ShouldKeepMarkerIntegrityFloor_WhenValidateIsFalse() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(
			out IApplicationClient applicationClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", MarkerlessWebBody)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(
			because: "a markerless body is valid JavaScript, so only the marker floor stands between it and a page "
				+ "PageSchemaSectionReader can no longer parse");
		response.Pages[0].Error.Should().Contain("marker",
			because: "the reported failure must be the marker floor, not a generic save error");
		applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("sync-pages accepts a per-page force=true alongside validate=false - the flags are orthogonal, and master's per-page force contract must keep working with the escape hatch on.")]
	public async Task SyncPages_ShouldAcceptForcedPage_WhenValidateIsFalse() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(
			out IApplicationClient applicationClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrForced_FormPage", ValidPageBody, Force: true),
				new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)
			],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Single(page => page.SchemaName == "UsrForced_FormPage").Success.Should().BeTrue(
			because: "content validation and the baseline guard are independent concerns - forbidding the pair would "
				+ "dead-end the caller who must overwrite an external change on a page with a pre-existing defect");
		response.Pages.Single(page => page.SchemaName == "UsrTodo_FormPage").Success.Should().BeTrue(
			because: "the sibling page without force must be unaffected either way");
		PageSyncValidationResult forcedValidation =
			response.Pages.Single(page => page.SchemaName == "UsrForced_FormPage").Validation;
		forcedValidation.Should().NotBeNull(
			because: "the advisory has to travel somewhere, and Validation is the per-page warning envelope");
		forcedValidation.Warnings.Should().Contain(warning => warning.Contains("baseline/conflict guard"),
			because: "the validate contract promises a warning when both guards are relaxed, and sync-pages "
				+ "calls TryUpdatePage directly so it never passes through update-page's advisory");
		IReadOnlyList<string> siblingWarnings =
			response.Pages.Single(page => page.SchemaName == "UsrTodo_FormPage").Validation?.Warnings
			?? [];
		siblingWarnings.Should().NotContain(warning => warning.Contains("baseline/conflict guard"),
			because: "the page that did not ask for force still has its baseline guard armed");
	}

	[Test]
	[Category("Unit")]
	[Description("sync-pages warns per page that external-modification detection did not run when a page has no baseline and no checksum, and stays quiet about it for a forced page.")]
	public async Task SyncPages_ShouldWarnThatDetectionDidNotRun_WhenAPageHasNoBaseline() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out _);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrForced_FormPage", ValidPageBody, Force: true),
				new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)
			]);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		PageSyncPageResult uncheckedPage = response.Pages.Single(page => page.SchemaName == "UsrTodo_FormPage");
		uncheckedPage.Success.Should().BeTrue(because: "the warning never refuses the save");
		(uncheckedPage.Validation?.Warnings ?? []).Should().Contain(
			warning => warning.Contains("External-modification detection did not run"),
			because: "sync-pages reports an unchecked save the same way update-page does");
		(response.Pages.Single(page => page.SchemaName == "UsrForced_FormPage").Validation?.Warnings ?? [])
			.Should().NotContain(warning => warning.Contains("did not run"),
				because: "force skips the check by request");
	}

	[Test]
	[Category("Unit")]
	[Description("Successfully updates a single page when Creatio responds with success")]
	public async Task SyncPages_Should_Succeed_For_Valid_Page() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the page update should succeed when Creatio returns success");
		response.Pages.Should().HaveCount(1,
			because: "one page was requested");
		response.Pages[0].SchemaName.Should().Be("UsrTodo_FormPage",
			because: "the result should reference the requested page");
		response.Pages[0].BodyLength.Should().BeGreaterThan(0,
			because: "the saved page should report a non-zero body length");
	}

	[Test]
	[Category("Unit")]
	[Description("Scopes the registry-driven chart-widget batch validation to the platform version resolved from the target environment")]
	public async Task SyncPages_ShouldScopeChartCatalogToResolvedVersion_WhenEnvironmentResolvesVersion() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		// The target environment resolves to platform version 8.2.1 through the SAME
		// IToolCommandResolver the tool uses for command resolution (Pattern-A) — no
		// direct ISettingsRepository dependency anymore.
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(new EnvironmentSettings());
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new PlatformVersionResolution("8.2.1", VersionResolutionSource.Environment));
		IPlatformVersionResolverFactory resolverFactory = Substitute.For<IPlatformVersionResolverFactory>();
		resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(resolver);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			resolverFactory);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert — the merged chart type definitions are resolved once per batch on the async entry,
		// so the catalog must be loaded against the version resolved from the environment, not 'latest'.
		string requestedVersion = (string)webCatalog.ReceivedCalls()
			.Single(c => c.GetMethodInfo().Name == nameof(IComponentInfoCatalog.LoadAsync))
			.GetArguments()[0];
		requestedVersion.Should().Be("8.2.1",
			because: "sync-pages must scope its chart-widget batch validation to the version resolved from the target environment");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-101924 on the sync-pages save path: a mobile binding in a property the registry does not declare does not block the save.")]
	public async Task SyncPages_WhenMobileBindingIsInUndeclaredProperty_SavesThePage() {
		// Arrange
		PageSyncTool tool = BuildMobileBindingSyncTool(out _);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileFieldBindingDeclaredInputsTests.Body(
				"""{"operation":"insert","name":"LeadList","values":{"type":"crt.List","selectionState":"$LeadList_SelectionState"}}"""))],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		(response.Pages[0].Error ?? string.Empty).Should().NotContain("LeadList_SelectionState",
			because: "the save path must narrow the binding check the same way validate-page does");
		response.Pages[0].Success.Should().BeTrue(
			because: "selectionState is not a crt.List input, so the Designer-written binding cannot break the page");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-101924 on the sync-pages save path: a declared input bound to an undeclared attribute still rejects the page.")]
	public async Task SyncPages_WhenMobileDeclaredInputBindsUndeclaredAttribute_RejectsThePage() {
		// Arrange
		PageSyncTool tool = BuildMobileBindingSyncTool(out _);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileFieldBindingDeclaredInputsTests.Body(
				"""{"operation":"insert","name":"LeadList","values":{"type":"crt.List","visible":"$UsrMissing"}}"""))],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(
			because: "visible is an inherited input the runtime reads, so its binding is checked");
		response.Pages[0].Error.Should().Contain("UsrMissing",
			because: "the failure must name the undeclared attribute");
	}

	[Test]
	[Category("Unit")]
	[Description("sync-pages validates mobile bodies against the registry of the version resolved from the target environment.")]
	public async Task SyncPages_ShouldScopeMobileCatalogToResolvedVersion_WhenEnvironmentResolvesVersion() {
		// Arrange
		PageSyncTool tool = BuildMobileBindingSyncTool(out IMobileComponentInfoCatalog mobileCatalog);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileFieldBindingDeclaredInputsTests.Body(
				"""{"operation":"insert","name":"Field","values":{"type":"crt.Input","control":"$UsrName"}}"""))],
			Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert
		await mobileCatalog.Received().LoadAsync("8.2.1", Arg.Any<CancellationToken>());
		await mobileCatalog.DidNotReceive().LoadAsync("latest", Arg.Any<CancellationToken>());
	}

	[Test]
	[Category("Unit")]
	[Description("When the stand's version has no published mobile registry, sync-pages resolves the fallback once off the lock and validates every page against it, instead of repeating the miss per page.")]
	public async Task SyncPages_WhenStandVersionHasNoMobileRegistry_ValidatesAgainstTheResolvedFallback() {
		// Arrange
		PageSyncTool tool = BuildMobileBindingSyncTool(out IMobileComponentInfoCatalog mobileCatalog);
		mobileCatalog.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns(MobileFieldBindingDeclaredInputsTests.LiveCatalog() with { ResolvedVersion = ComponentRegistryClient.LatestVersion });
		string body = MobileFieldBindingDeclaredInputsTests.Body(
			"""{"operation":"insert","name":"Field","values":{"type":"crt.Input","control":"$UsrName"}}""");
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrFirst_MobileFormPage", body), new PageSyncPageInput("UsrSecond_MobileFormPage", body)],
			Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert
		await mobileCatalog.Received(1).LoadAsync("8.2.1", Arg.Any<CancellationToken>());
		await mobileCatalog.Received(2).LoadAsync(ComponentRegistryClient.LatestVersion, Arg.Any<CancellationToken>());
	}

	private static PageSyncTool BuildMobileBindingSyncTool(out IMobileComponentInfoCatalog mobileCatalog) {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand(schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(new EnvironmentSettings());
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new PlatformVersionResolution("8.2.1", VersionResolutionSource.Environment));
		IPlatformVersionResolverFactory resolverFactory = Substitute.For<IPlatformVersionResolverFactory>();
		resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(resolver);
		mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		mobileCatalog.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns(call => MobileFieldBindingDeclaredInputsTests.LiveCatalog() with { ResolvedVersion = call.Arg<string>() });
		return new PageSyncTool(commandResolver, new MockFileSystem(), mobileCatalog, Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), resolverFactory);
	}

	[Test]
	[Category("Unit")]
	[Description("Updates multiple pages in a single call")]
	public async Task SyncPages_Should_Process_Multiple_Pages() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody),
				new PageSyncPageInput("UsrTodo_ListPage", ValidPageBody)
			],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "both pages should be updated successfully");
		response.Pages.Should().HaveCount(2,
			because: "two pages were requested");
		response.Pages[0].SchemaName.Should().Be("UsrTodo_FormPage",
			because: "pages should be processed in order");
		response.Pages[1].SchemaName.Should().Be("UsrTodo_ListPage",
			because: "the second page should also be processed");
	}

	[Test]
	[Category("Unit")]
	[Description("A sync-pages page whose save fails keeps its unreadable-baseline warning and carries no did-not-run warning; a saved page without a baseline keeps it.")]
	public async Task SyncPages_ShouldNotWarnThatDetectionDidNotRun_WhenAPageSaveFails() {
		// Arrange
		PageUpdateCommand updateCommand = CreatePageUpdateCommandWithFailureForSchema("UsrBroken_FormPage");
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		MockFileSystem baselineFileSystem = new();
		baselineFileSystem.AddFile("/ws/.clio-pages/UsrBroken_FormPage/meta.json", new MockFileData("{ this is not json"));
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(baselineFileSystem), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrBroken_FormPage", ValidPageBody),
				new PageSyncPageInput("UsrWorking_ListPage", ValidPageBody)
			],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		PageSyncPageResult failedPage = response.Pages.Single(page => page.SchemaName == "UsrBroken_FormPage");
		failedPage.Success.Should().BeFalse(because: "the page save failed");
		failedPage.Validation.Warnings.Should().Contain(warning => warning.Contains("could not be read"),
			because: "the other guard warnings stay on a failed save");
		failedPage.Validation.Warnings.Should().NotContain(
			warning => warning.Contains("External-modification detection did not run"),
			because: "no write proceeded");
		(response.Pages.Single(page => page.SchemaName == "UsrWorking_ListPage").Validation?.Warnings ?? [])
			.Should().Contain(warning => warning.Contains("External-modification detection did not run"),
				because: "the saved page was unchecked");
	}

	[Test]
	[Category("Unit")]
	[Description("Continues processing remaining pages when one page fails")]
	public async Task SyncPages_Should_Continue_On_Failure() {
		// Arrange
		PageUpdateCommand updateCommand = CreatePageUpdateCommandWithFailureForSchema("UsrBroken_FormPage");
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrBroken_FormPage", ValidPageBody),
				new PageSyncPageInput("UsrWorking_ListPage", ValidPageBody)
			],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "one page failed so overall success should be false");
		response.Pages.Should().HaveCount(2,
			because: "both pages should be processed even when the first fails");
		response.Pages[0].Success.Should().BeFalse(
			because: "the first page should report failure");
		response.Pages[1].Success.Should().BeTrue(
			because: "the second page should succeed independently");
	}

	[Test]
	[Category("Unit")]
	[Description("Client-side validation rejects a page body whose schema markers are missing — the syntax check passes (the body parses as JS) so the test exercises the markers validator on its own, not the upstream Acornima gate")]
	public async Task SyncPages_Should_Reject_Invalid_Page_Body_When_Validation_Enabled() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		// Body parses as valid JavaScript so the upstream PageBodySyntaxValidator
		// gate (ENG-89796) passes; the markers validator then catches the missing
		// SCHEMA_* envelope and reports the failure.
		string bodyWithMissingMarkers = "define('BadPage', [], function() { return {}; });";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrBad_FormPage", bodyWithMissingMarkers)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "client-side validation should reject a body with missing markers");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation results should be included when validation is enabled");
		response.Pages[0].Validation!.MarkersOk.Should().BeFalse(
			because: "the body is missing required schema markers");
		response.Pages[0].Error.Should().Contain("validation failed",
			because: "the error should describe the validation failure");
	}

	[Test]
	[Category("Unit")]
	[Description("A body with a JavaScript syntax error fails fast BEFORE the marker chain AND no remote save call is made — proves the deterministic gate short-circuits before TryUpdatePage by asserting ReceivedCalls on the IApplicationClient substitute is empty")]
	public async Task SyncPages_Should_FailFast_WhenBodyHasJavaScriptSyntaxError() {
		// Arrange — wire a real PageUpdateCommand so the IApplicationClient
		// substitute behind it can confirm no remote save call was made.
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out IApplicationClient applicationClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		// `define('BadPage', {})}` has a stray closing brace at the end → SyntaxError.
		// The PageBodySyntaxValidator must surface this before the markers validator
		// runs and no SaveSchema request should ever leave the process.
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrBad_FormPage", "define('BadPage', {})}")],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a syntactically broken body must NEVER be persisted — this is the deterministic floor of the syntax gate");
		response.Pages[0].Success.Should().BeFalse(
			because: "the per-page result must mirror the overall failure");
		response.Pages[0].Error.Should().Contain("JavaScript syntax error",
			because: "the failure message must name the actual class of problem so the operator does not chase a phantom marker issue");
		response.Pages[0].Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the broken body did not reach the server (and therefore did not corrupt a saved page) without having to read the code");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "the syntax-gate short-circuit must run BEFORE PageUpdateCommand.TryUpdatePage — no SaveSchema (or any other) request must have been issued for this batch");
	}

	[Test]
	[Category("Unit")]
	[Description("Batch with two pages sharing the same schema-name: a broken first body must not corrupt the second body's pre-pass results — the gates are keyed by input index, not by SchemaName, so last-write-wins on a Dictionary cannot blow away the AST/findings of the first page.")]
	public async Task SyncPages_Should_Not_CrossContaminate_When_Batch_Contains_Duplicate_SchemaName() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out IApplicationClient applicationClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrPage_FormPage", "define('Dup', {})}"),
				new PageSyncPageInput("UsrPage_FormPage", ValidPageBody)
			],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Should().HaveCount(2,
			because: "both inputs must produce an independent per-page result, even when they share a schema-name");
		response.Pages[0].Success.Should().BeFalse(
			because: "the first entry's body is syntactically broken and must surface its own deterministic failure regardless of what the duplicate-named sibling looks like");
		response.Pages[0].Error.Should().Contain("JavaScript syntax error",
			because: "index-keyed pre-pass guarantees the first entry's diagnosis is not overwritten by the second entry's AST or vice versa");
		response.Pages[1].Success.Should().BeTrue(
			because: "the second entry's valid body must still proceed to save, independent of the first entry's failure");
		int saveSchemaCalls = applicationClient.ReceivedCalls()
			.Count(c => c.GetArguments().FirstOrDefault() is string url && url.Contains("SaveSchema"));
		saveSchemaCalls.Should().Be(1,
			because: "exactly one SaveSchema round-trip must happen — for the valid second entry only");
	}

	[Test]
	[Category("Unit")]
	[Description("Mixed batch: a syntactically broken page is rejected and a valid page is saved in the same call — exactly one save round-trip happens for the valid page, not one per page or none at all. Pins per-page fail-fast semantics that no other test currently covers.")]
	public async Task SyncPages_Should_Save_Only_Valid_Page_When_Batch_Contains_One_Broken_And_One_Valid() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out IApplicationClient applicationClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput("UsrBad_FormPage", "define('BadPage', {})}"),
				new PageSyncPageInput("UsrGood_FormPage", ValidPageBody)
			],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Should().HaveCount(2,
			because: "both inputs must produce a per-page result, with order preserved");
		response.Pages[0].Success.Should().BeFalse(
			because: "the broken page must fail fast on the syntax gate");
		response.Pages[0].Error.Should().Contain("JavaScript syntax error",
			because: "the broken page's failure must name the deterministic problem class");
		response.Pages[1].Success.Should().BeTrue(
			because: "fail-fast is per-page; one broken sibling must not block the valid one from being saved");
		int saveSchemaCalls = applicationClient.ReceivedCalls()
			.Count(c => c.GetArguments().FirstOrDefault() is string url && url.Contains("SaveSchema"));
		saveSchemaCalls.Should().Be(1,
			because: "exactly one SaveSchema round-trip must happen — for the valid page only; the broken page must not be sent");
	}

	[Test]
	[Category("Unit")]
	[Description("Skips client-side validation when validate is false")]
	public async Task SyncPages_Should_Skip_Validation_When_Disabled() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrPage", ValidPageBody)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "validation is disabled so the page should be updated directly");
		(response.Pages[0].Validation?.Errors ?? []).Should().BeEmpty(
			because: "no validation errors should be present when validation is skipped");
		(response.Pages[0].Validation?.Warnings ?? []).Should().OnlyContain(
			warning => warning.Contains("External-modification detection did not run"),
			because: "the only warning left is the baseline guard's, since the page has no baseline");
	}

	[Test]
	[Category("Unit")]
	[Description("Allows JavaScript handlers when validation is enabled")]
	public async Task SyncPages_Should_Accept_JavaScript_Handler_Content_When_Validation_Is_Enabled() {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithHandler = ValidPageBody.Replace(
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => { await next?.handle(request); } }]/**SCHEMA_HANDLERS*/");
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithHandler)],
			Validate: true);

		PageSyncResponse response = await tool.SyncPages(args);

		response.Success.Should().BeTrue(
			because: "handler markers may contain JavaScript and should not fail content validation");
		response.Pages[0].Success.Should().BeTrue(
			because: "the page body remains valid when handlers contain executable JavaScript");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should still be returned when validation is enabled");
		response.Pages[0].Validation!.ContentOk.Should().BeTrue(
			because: "content validation should ignore handler JavaScript blocks");
	}

	[Test]
	[Category("Unit")]
	[Description("Allows JavaScript converters and validators when validation is enabled")]
	public void SyncPages_Should_Accept_JavaScript_Converters_And_Validators_When_Validation_Is_Enabled() {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithConverterAndValidator = ValidPageBody
			.Replace(
				"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
				"/**SCHEMA_CONVERTERS*/{ \"usr.ToUpperCase\": function(value) { return value?.toUpperCase() ?? \"\"; } }/**SCHEMA_CONVERTERS*/")
			.Replace(
				"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
				"/**SCHEMA_VALIDATORS*/{ \"usr.ValidateFieldValue\": { \"validator\": function(config) { return function(control) { return control.value !== config.invalidName ? null : { \"usr.ValidateFieldValue\": { message: config.message } }; }; }, \"params\": [{ \"name\": \"invalidName\" }, { \"name\": \"message\" }], \"async\": false } }/**SCHEMA_VALIDATORS*/");
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithConverterAndValidator)],
			Validate: true);

		PageSyncResponse response = tool.SyncPages(args).Result;

		response.Success.Should().BeTrue(
			because: "sync-pages should not reject function-based converter and validator sections as JSON errors");
		response.Pages[0].Success.Should().BeTrue(
			because: "the page body remains valid when converter and validator markers contain JavaScript functions");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should still be present when validation is enabled");
		response.Pages[0].Validation!.ContentOk.Should().BeTrue(
			because: "content validation should treat converters and validators as JavaScript object sections");
	}

	[Test]
	[Category("Unit")]
	[Description("Client-side validation rejects a field insert whose binding attribute is not declared in viewModelConfigDiff and whose label resource is neither registered in 'resources' nor auto-provided by a DS-bound attribute. Without rejection, the saved control would have no data source and a blank caption.")]
	public async Task SyncPages_Should_Reject_InsertedFields_Without_Matching_ViewModelOrResource() {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithUndeclaredBindings = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.PDS_UsrStatus\",\"control\":\"$PDS_UsrStatus\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithUndeclaredBindings)],
			Validate: true);

		PageSyncResponse response = await tool.SyncPages(args);

		response.Success.Should().BeFalse(
			because: "sync-pages must surface insert operations that would render fields with no data source and a blank caption");
	}

	[Test]
	[Category("Unit")]
	[Description("Client-side validation accepts a merge operation that targets a parent-provided field control without local viewModelConfigDiff declarations — the inserted-field contract applies only to operation:\"insert\", not to operation:\"merge\".")]
	public async Task SyncPages_Should_Accept_MergeAgainstParentProvidedControl() {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithParentMerge = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.PDS_UsrStatus\",\"control\":\"$PDS_UsrStatus\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithParentMerge)],
			Validate: true);

		PageSyncResponse response = await tool.SyncPages(args);

		response.Success.Should().BeTrue(
			because: "merge operations target existing parent-provided controls whose binding attribute and resource may legitimately live in the parent schema, so the inserted-field contract does NOT apply");
	}

	[Test]
	[Category("Unit")]
	[Description("Client-side validation surfaces warnings for explicit custom field caption resources when the field uses a declared view-model attribute")]
	public async Task SyncPages_Should_Surface_FieldCaptionWarnings_When_ExplicitResources_Are_Provided() {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithExplicitFieldCaption = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"#ResourceString(UsrStatus_caption)#\",\"control\":\"$UsrStatus\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"attributes\":{\"UsrStatus\":{\"modelConfig\":{\"path\":\"PDS.UsrStatus\"}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithExplicitFieldCaption, "{\"UsrStatus_caption\":\"Status\"}")],
			Validate: true);

		PageSyncResponse response = await tool.SyncPages(args);

		response.Success.Should().BeTrue(
			because: "explicit resources keep the custom field caption pattern non-blocking");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should still be returned on successful guarded saves");
		response.Pages[0].Validation!.Warnings.Should().ContainSingle(warning => warning.Contains("UsrStatus_caption"),
			because: "sync-pages should surface the softer caption guidance as a warning");
	}

	[Test]
	[Category("Unit")]
	[Description("A code-quality finding (a catch block that only logs) reaches the sync-pages result as a warning and does not stop the save")]
	public async Task SyncPages_Should_Save_And_Warn_When_Body_Breaks_A_Code_Quality_Rule() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[{request:'usr.SaveRequest',handler:async (request, next)=>{ " +
			"try { await request.$context.save(); } catch (e) { console.error(e); } return next?.handle(request); }}]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageSyncArgs args = new("dev", [new PageSyncPageInput("UsrTodo_FormPage", body, null)], Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(because: "code-quality rules are warnings and never reject a save");
		response.Pages[0].Validation!.Warnings.Should().Contain(warning => warning.Contains(PageBodyAstLinter.RuleCatchLogOnly),
			because: "the save-time lint must tell the agent the catch block swallows the error");
	}

	[Test]
	[Category("Unit")]
	[Description("Passes page resources through sync-pages and returns the registered resource count from update-page.")]
	public async Task SyncPages_Should_Surface_Registered_Resources() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray { new JObject { ["UId"] = "resource-page-uid" } }
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = "original",
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		PageUpdateCommand updateCommand = new(applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("resource-page-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithResource = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{ values: { caption: \"#ResourceString(UsrTitle)#\" } }]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithResource, "{\"UsrTitle\":\"Title\"}")],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "sync-pages should forward resources into update-page and keep the successful response");
		response.Pages[0].ResourcesRegistered.Should().Be(1,
			because: "the sync-pages response should preserve the number of resources registered by update-page");
	}

	[TestCase(false, TestName = "SyncPages_Should_Surface_Updated_Resources_On_Plain_Save")]
	[TestCase(true, TestName = "SyncPages_Should_Surface_Updated_Resources_On_Verified_Save")]
	[Category("Unit")]
	[Description("GitHub #1850: sync-pages copies the updated-resource count from the update-page response on the plain save path and on the verify read-back path.")]
	public async Task SyncPages_Should_Surface_Updated_Resources(bool verify) {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray { new JObject { ["UId"] = "resource-page-uid" } }
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = "original",
					["localizableStrings"] = JArray.Parse("""
						[{"uId":"title-uid","name":"UsrTitle","values":[{"cultureName":"en-US","value":"Old title"}]}]
						""")
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		PageUpdateCommand updateCommand = new(applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("resource-page-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageGetCommand getCommand = CreateSuccessfulPageGetCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>())
			.Returns(getCommand);
		MockFileSystem mockFs = new();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, mockFs, mobileCatalog, webCatalog, new PageBaselineGuard(mockFs), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithResource = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{ values: { caption: \"#ResourceString(UsrTitle)#\" } }]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", bodyWithResource, "{\"UsrTitle\":\"New title\"}")],
			Validate: false,
			Verify: verify);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(
			because: $"the save changes only the value of an existing resource (verify={verify}). Error: {response.Pages[0].Error}");
		response.Pages[0].ResourcesRegistered.Should().Be(0,
			because: "the key was already stored on the schema, so no new key was registered");
		response.Pages[0].ResourcesUpdated.Should().Be(1,
			because: $"sync-pages must copy the updated-resource count from the update-page response (verify={verify})");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes sync-pages request and response resource fields using the documented MCP names.")]
	public void PageSync_Should_Serialize_Resource_Fields() {
		// Arrange
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody, "{\"UsrTitle\":\"Title\"}")],
			Validate: true,
			Verify: false);
		PageSyncResponse response = new() {
			Success = true,
			Pages = [
				new PageSyncPageResult {
					SchemaName = "UsrTodo_FormPage",
					Success = true,
					ResourcesRegistered = 1,
					ResourcesUpdated = 2,
					Page = new PageMetadataInfo {
						SchemaName = "UsrTodo_FormPage",
						SchemaUId = "test-uid",
						PackageName = "UsrPkg",
						PackageUId = "test-package-uid",
						ParentSchemaName = "BaseModulePage"
					},
					VerifiedBodyFile = "/workspace/.clio-pages/UsrTodo_FormPage/body.js"
				}
			]
		};

		// Act
		string serializedArgs = System.Text.Json.JsonSerializer.Serialize(args);
		string serializedResponse = System.Text.Json.JsonSerializer.Serialize(response);

		// Assert
		serializedArgs.Should().Contain("\"resources\":\"{\\u0022UsrTitle\\u0022:\\u0022Title\\u0022}\"",
			because: "sync-pages should include the optional page resources payload when it is provided");
		serializedResponse.Should().Contain("\"resources-registered\":1",
			because: "sync-pages should serialize the registered-resource count using the documented MCP field name");
		serializedResponse.Should().Contain("\"resources-updated\":2",
			because: "sync-pages should serialize the updated-resource count using the documented MCP field name (GitHub #1850)");
		serializedResponse.Should().Contain("\"page\":{",
			because: "sync-pages should serialize read-back page metadata when it is present");
		serializedResponse.Should().Contain("\"verified-body-file\":",
			because: "sync-pages should serialize the verified body file path using the documented MCP field name");
	}

	[Test]
	[Category("Unit")]
	[Description("Verifies page content after save when verify is true")]
	public async Task SyncPages_Should_Verify_After_Save_When_Enabled() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		PageGetCommand getCommand = CreateSuccessfulPageGetCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>())
			.Returns(getCommand);
		MockFileSystem mockFs = new();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, mockFs, mobileCatalog, webCatalog, new PageBaselineGuard(mockFs), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: false,
			Verify: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "both save and verification should succeed");
		response.Pages[0].Success.Should().BeTrue(
			because: "the page was saved and verified successfully");
		response.Pages[0].Page.Should().NotBeNull(
			because: "verify=true should surface page metadata from the read-back response");
		response.Pages[0].Page!.SchemaName.Should().Be("UsrTodo_FormPage",
			because: "the verified page metadata should identify the saved schema");
		response.Pages[0].Page.SchemaUId.Should().Be("test-uid",
			because: "the read-back page metadata should preserve schema identity");
		response.Pages[0].Page.PackageName.Should().Be("UsrPkg",
			because: "the read-back page metadata should preserve package ownership");
		response.Pages[0].Page.ParentSchemaName.Should().Be("BaseModulePage",
			because: "the read-back page metadata should preserve the parent schema");
		response.Pages[0].VerifiedBodyFile.Should().NotBeNullOrWhiteSpace(
			because: "verify=true should write verified body to disk and return the file path");
		response.Pages[0].VerifiedBodyFile.Should().EndWith("body.js",
			because: "the verified body file must be named body.js");
		mockFs.File.ReadAllText(response.Pages[0].VerifiedBodyFile).Should().Be(ValidPageBody,
			because: "the file written to disk must contain the verified body from the read-back get-page");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports error when verification fails after successful save")]
	public async Task SyncPages_Should_Report_Error_When_Verification_Fails() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		PageGetCommand getCommand = CreateFailingPageGetCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>())
			.Returns(getCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: false,
			Verify: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "verification failure should result in overall failure");
		response.Pages[0].Error.Should().Contain("verification failed",
			because: "the error should indicate that verification failed after save");
	}

	[Test]
	[Category("Unit")]
	[Description("Propagates the command's insert->merge downgrade warning onto the per-page sync result (locks AppendCommandWarnings).")]
	public async Task SyncPages_Should_Surface_InsertDowngradeWarning_PerPage() {
		// Arrange — the stored schema inserts UsrName; the incoming body downgrades it to a merge.
		PageUpdateCommand updateCommand = CreatePageUpdateCommandWithInsertPriorBody();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrTodo_FormPage", MergeUsrNameBody)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(
			because: "the downgrade is advisory and must not fail the per-page save");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "AppendCommandWarnings must attach the command warning even when client-side validation is skipped");
		response.Pages[0].Validation!.Warnings.Should().ContainSingle(w => w.Contains("UsrName") && w.Contains("merge"),
			because: "the per-page result must propagate the command's insert->merge downgrade warning");
	}

	// ENG-89796: every page-body fixture must be syntactically valid JavaScript.
	// Earlier fixtures dropped the object-literal property keys (`viewConfigDiff:`,
	// `handlers:`, …) before each SCHEMA_* marker pair because the brace-counter
	// "syntax" check let them through. Acornima parses these fixtures for real
	// now, so the keys are required.
	private const string InsertUsrNamePriorBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrName\",\"values\":{\"type\":\"crt.Input\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private const string MergeUsrNameBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"UsrName\",\"values\":{\"label\":\"X\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private static PageUpdateCommand CreatePageUpdateCommandWithInsertPriorBody() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray { new JObject { ["UId"] = "test-uid", ["SchemaType"] = 9 } }
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject { ["body"] = InsertUsrNamePriorBody }
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		return new PageUpdateCommand(applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("test-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	// Mobile body (plain JSON) carrying a section mobile pages do not support. The offending section is
	// caught by the CONTENT half of the validation chain, which is exactly the half validate=false skips.
	private const string MobileBodyWithHandlers = """{"viewConfigDiff":[],"handlers":[]}""";

	// Syntactically valid JavaScript with NO marker pairs - it parses, so only the structural marker floor
	// stops it from being saved as a page the tool could never read back.
	private const string MarkerlessWebBody = "define('TestPage', [], function() { return { viewConfigDiff: [] }; });";

	private const string ValidPageBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private static IPageDesignerHierarchyClient CreateHierarchyClientFor(string schemaUId, string packageUId = "test-pkg-uid") {
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(schemaUId).Returns(packageUId);
		hierarchyClient.GetParentSchemas(schemaUId, packageUId).Returns([
			new PageDesignerHierarchySchema { UId = schemaUId, PackageUId = packageUId }
		]);
		return hierarchyClient;
	}

	[Test]
	[Category("Unit")]
	[Description("Pre-resolves the mobile apply-oracle base OFF the per-tenant lock: a mobile page whose path diff needs a base triggers a get-page read requested with ExcludeOwnBody (replace semantics) for that schema, so the locked save loop does no network I/O.")]
	public async Task SyncPages_PreResolvesMobileBase_OffLock_WithReplaceSemantics() {
		// Arrange — a mobile body whose viewModelConfigDiff inserts into a template-owned array with no inline base,
		// so it needs an externally-resolved base (MobileDiffApplyValidator.NeedsResolvedBase).
		const string mobileBody =
			"{ \"viewConfigDiff\": [], " +
			"\"viewModelConfigDiff\": [ { \"operation\": \"insert\", \"path\": [\"attributes\",\"Items\",\"modelConfig\",\"filterAttributes\"], \"values\": { \"name\": \"x\" } } ], " +
			"\"modelConfigDiff\": [] }";
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		// Empty rows → the base read fails fast and the resolver degrades to (null, null); we only assert HOW the
		// pre-resolution get-page was requested, which happens before that.
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		Clio.EnvironmentOptions capturedGetOptions = null;
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Do<Clio.EnvironmentOptions>(o => capturedGetOptions = o)).Returns(getCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrLeads_MobileFormPage", mobileBody)],
			Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert
		capturedGetOptions.Should().BeOfType<PageGetOptions>(
			because: "sync-pages pre-resolves the mobile base via a get-page read off the lock");
		PageGetOptions getOptions = (PageGetOptions)capturedGetOptions;
		getOptions.SchemaName.Should().Be("UsrLeads_MobileFormPage",
			because: "the base is resolved for the mobile page being synced");
		getOptions.ExcludeOwnBody.Should().BeTrue(
			because: "sync-pages writes the body verbatim (replace semantics), so the base excludes the page's own body");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102161: a mobile body whose only PDS reference is a viewConfigDiff dataSourceName, with empty path diffs, still pre-resolves the replace base, so the data-source check runs.")]
	public async Task SyncPages_PreResolvesMobileBase_ForUndeclaredDataSourceReference() {
		// Arrange
		const string mobileBody =
			"{ \"viewConfigDiff\": [ { \"operation\": \"merge\", \"name\": \"Feed\", \"values\": { \"dataSourceName\": \"PDS\" } } ], " +
			"\"viewModelConfigDiff\": [], " +
			"\"modelConfigDiff\": [] }";
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		Clio.EnvironmentOptions capturedGetOptions = null;
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Do<Clio.EnvironmentOptions>(o => capturedGetOptions = o)).Returns(getCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrCarRent_MobileFormPage", mobileBody)],
			Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert
		capturedGetOptions.Should().BeOfType<PageGetOptions>(
			because: "with both path diffs empty the apply oracle needs no base, so only the data-source check can request it")
			.Which.ExcludeOwnBody.Should().BeTrue(because: "the replace write discards the own body that held PDS");
	}

	[Test]
	[Category("Unit")]
	[Description("When a mobile base pre-resolution FAILS on the sync-pages batch path, the injected logger records a warning (parity with update-page) so the degraded validation is not silent.")]
	public async Task SyncPages_PreResolveMobileBaseFailure_LogsWarning() {
		// Arrange — same mobile body needing a base, but the get-page read fails (empty rows), so the resolver
		// degrades to (null, null). With a logger injected into PageSyncTool it must leave a diagnostic trail.
		const string mobileBody =
			"{ \"viewConfigDiff\": [], " +
			"\"viewModelConfigDiff\": [ { \"operation\": \"insert\", \"path\": [\"attributes\",\"Items\",\"modelConfig\",\"filterAttributes\"], \"values\": { \"name\": \"x\" } } ], " +
			"\"modelConfigDiff\": [] }";
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<Clio.EnvironmentOptions>()).Returns(getCommand);
		ILogger logger = Substitute.For<ILogger>();
		string capturedWarning = null;
		logger.When(l => l.WriteWarning(Arg.Any<string>())).Do(ci => capturedWarning = ci.Arg<string>());
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			logger: logger);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrLeads_MobileFormPage", mobileBody)],
			Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert
		capturedWarning.Should().NotBeNull(
			because: "a failed base pre-resolution on the sync batch path must leave a diagnostic trail")
			.And.Contain("UsrLeads_MobileFormPage",
			because: "the warning names the schema whose base could not be resolved");
	}

	[Test]
	[Category("Unit")]
	[Description("A failed mobile base pre-resolution surfaces in the PER-PAGE result (a Validation warning), not just a log line — so a body validated against the permissive seeded stub is not reported as a clean pass.")]
	public async Task SyncPages_PreResolveMobileBaseFailure_SurfacesWarningInPageResult() {
		// Arrange — mobile body needs a base, but the get-page read fails (empty rows) so resolution degrades.
		const string mobileBody =
			"{ \"viewConfigDiff\": [], " +
			"\"viewModelConfigDiff\": [ { \"operation\": \"insert\", \"path\": [\"attributes\",\"Items\",\"modelConfig\",\"filterAttributes\"], \"values\": { \"name\": \"x\" } } ], " +
			"\"modelConfigDiff\": [] }";
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<Clio.EnvironmentOptions>()).Returns(getCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrLeads_MobileFormPage", mobileBody)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Should().ContainSingle(
			because: "the batch had one page")
			.Which.Validation.Warnings.Should().Contain(w => w.Contains("could not be resolved") && w.Contains("seeded base"),
			because: "a degraded validation must be visible in the per-page result, not only in a log line");
	}

	[Test]
	[Category("Unit")]
	[Description("When the only reason to read the base is an undeclared data-source binding and the read fails, the page result warns that such a binding may not have been caught.")]
	public async Task SyncPages_DataSourceBaseUnresolved_WarnsAboutUncheckedBinding() {
		// Arrange
		const string mobileBody =
			"{ \"viewConfigDiff\": [ { \"operation\": \"merge\", \"name\": \"Feed\", \"values\": { \"dataSourceName\": \"PDS\" } } ], " +
			"\"viewModelConfigDiff\": [], \"modelConfigDiff\": [] }";
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<Clio.EnvironmentOptions>()).Returns(getCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrCarRent_MobileFormPage", mobileBody)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Should().ContainSingle(because: "the batch had one page")
			.Which.Validation.Warnings.Should().Contain(w => w.Contains("PDS") && w.Contains("could not be read"),
				because: "the data-source check fails open without a base, and the agent must learn that it did not run")
			.And.NotContain(w => w.Contains("update-page and sync-pages check them"),
				because: "sync-pages tried to read the base, so it must not promise a check it just skipped");
	}

	private const string WebBodyBindingPds = "define('UsrPdsRepro_FormPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{ \"attributes\": { \"UsrName\": { \"modelConfig\": { \"path\": \"PDS.UsrName\" } } } }/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private PageSyncTool CreateToolWithFailingGetPage(out Func<Clio.EnvironmentOptions> capturedGetOptions) {
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		Clio.EnvironmentOptions captured = null;
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Do<Clio.EnvironmentOptions>(o => captured = o)).Returns(getCommand);
		capturedGetOptions = () => captured;
		return new PageSyncTool(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
	}

	[Test]
	[Category("Unit")]
	[Description("W5: a web page that binds to PDS without declaring it pre-resolves the replace base off the lock, like a mobile page.")]
	public async Task SyncPages_WebBodyWithUndeclaredDataSource_PreResolvesBase() {
		// Arrange
		PageSyncTool tool = CreateToolWithFailingGetPage(out Func<Clio.EnvironmentOptions> capturedGetOptions);
		PageSyncArgs args = new("dev", [new PageSyncPageInput("UsrPdsRepro_FormPage", WebBodyBindingPds)], Validate: true);

		// Act
		await tool.SyncPages(args);

		// Assert
		capturedGetOptions().Should().BeOfType<PageGetOptions>(
			because: "the data-source check needs the base for web pages too, and sync-pages reads it before taking the lock")
			.Which.ExcludeOwnBody.Should().BeTrue(because: "the replace write discards the own body that held PDS");
	}

	[Test]
	[Category("Unit")]
	[Description("W5 degraded twin: when the web page's base cannot be read, the page result warns that the data-source check did not run.")]
	public async Task SyncPages_WebBodyBaseUnresolved_WarnsAboutUncheckedBinding() {
		// Arrange
		PageSyncTool tool = CreateToolWithFailingGetPage(out _);
		PageSyncArgs args = new("dev", [new PageSyncPageInput("UsrPdsRepro_FormPage", WebBodyBindingPds)], Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Should().ContainSingle(because: "the batch had one page")
			.Which.Validation.Warnings.Should().Contain(w => w.Contains("PDS") && w.Contains("could not be read"),
				because: "a fail-open pass on a web page must be visible, as it is on a mobile one")
			.And.NotContain(w => w.Contains("update-page and sync-pages check them"),
				because: "sync-pages tried to read the base, so it must not promise a check it just skipped");
	}

	[Test]
	[Category("Unit")]
	[Description("W5: with the replace base pre-resolved off the lock, sync-pages rejects a web body that drops the PDS its own body declared, without saving.")]
	public async Task SyncPages_WebBodyDroppingOwnPds_IsRejectedWithResolvedBase() {
		// Arrange
		const string templateBody = "define('PageWithTabsFreedomTemplate', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"modelConfig: /**SCHEMA_MODEL_CONFIG*/{ \"dataSources\": { \"AttachmentListDS\": {} } }/**SCHEMA_MODEL_CONFIG*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		IApplicationClient getAppClient = Substitute.For<IApplicationClient>();
		getAppClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[{"Name":"UsrPdsRepro_FormPage","UId":"uid-1","PackageName":"UsrPkg","PackageUId":"pkg-1","ParentSchemaName":"PageWithTabsFreedomTemplate"}]}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas(Arg.Any<string>(), Arg.Any<string>()).Returns([
			new PageDesignerHierarchySchema { UId = "uid-1", Name = "UsrPdsRepro_FormPage", PackageUId = "pkg-1", PackageName = "UsrPkg", SchemaVersion = 1, Body = ValidPageBody },
			new PageDesignerHierarchySchema { UId = "uid-2", Name = "PageWithTabsFreedomTemplate", PackageUId = "pkg-2", PackageName = "CrtUIPlatform", SchemaVersion = 1, Body = templateBody }
		]);
		PageGetCommand getCommand = new(getAppClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(), hierarchyClient,
			new PageSchemaBodyParser(), new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out IApplicationClient updateAppClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		commandResolver.Resolve<PageGetCommand>(Arg.Any<Clio.EnvironmentOptions>()).Returns(getCommand);
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new("dev", [new PageSyncPageInput("UsrPdsRepro_FormPage", WebBodyBindingPds)], Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		PageSyncPageResult page = response.Pages.Should().ContainSingle(because: "the batch had one page").Subject;
		page.Success.Should().BeFalse(because: "the template declares only AttachmentListDS, so PDS.UsrName binds to nothing");
		page.Error.Should().Contain("Data source 'PDS'", because: "the in-lock pass reports the dropped data source")
			.And.Contain("SCHEMA_MODEL_CONFIG", because: "a web page gets the web remedy");
		updateAppClient.DidNotReceive().ExecutePostRequest(Arg.Is<string>(url => !url.Contains("SelectQuery")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	private static PageUpdateCommand CreateSuccessfulPageUpdateCommand(int schemaType = 9) =>
		CreateSuccessfulPageUpdateCommandWithClient(out _, schemaType);

	private static PageUpdateCommand CreateSuccessfulPageUpdateCommandWithClient(out IApplicationClient applicationClient, int schemaType = 9) {
		applicationClient = Substitute.For<IApplicationClient>();
		return ConfigureSuccessfulPageUpdateCommand(applicationClient, schemaType);
	}

	private static PageUpdateCommand ConfigureSuccessfulPageUpdateCommand(IApplicationClient applicationClient, int schemaType) {
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray {
					new JObject {
						["UId"] = "test-uid",
						["SchemaType"] = schemaType
					}
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject { ["body"] = "original" }
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		return new PageUpdateCommand(applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("test-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	// A page update whose designer client keeps the status: GetSchema loads, SaveSchema is answered with saveAnswer.
	private static PageUpdateCommand CreatePageUpdateCommandWithSaveAnswer(SiteHttpResponse saveAnswer) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		PageUpdateCommand command = ConfigureSuccessfulPageUpdateCommand(applicationClient, schemaType: 9);
		((IStatusPreservingApplicationClient)applicationClient)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(callInfo => callInfo.ArgAt<string>(1).Contains("SaveSchema", StringComparison.Ordinal)
				? saveAnswer
				: new SiteHttpResponse(200, new JObject {
					["success"] = true,
					["schema"] = new JObject { ["body"] = "original" }
				}.ToString()));
		return command;
	}

	private static PageUpdateCommand CreatePageUpdateCommandWithFailureForSchema(string failSchemaName) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(callInfo => {
				string body = callInfo.ArgAt<string>(1);
				bool isFailing = body.Contains(failSchemaName);
				return new JObject {
					["success"] = !isFailing,
					["rows"] = isFailing
						? new JArray()
						: new JArray { new JObject { ["UId"] = "test-uid" } }
				}.ToString();
			});
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject { ["body"] = "original" }
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		return new PageUpdateCommand(applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("test-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	private static PageGetCommand CreateSuccessfulPageGetCommand() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray {
					new JObject {
						["Name"] = "UsrTodo_FormPage",
						["UId"] = "test-uid",
						["PackageUId"] = "test-package-uid",
						["PackageName"] = "UsrPkg",
						["ParentSchemaName"] = "BaseModulePage",
						["SchemaType"] = 9
					}
				}
			}.ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("test-uid").Returns("test-package-uid");
		hierarchyClient.GetParentSchemas("test-uid", "test-package-uid")
			.Returns([
				new PageDesignerHierarchySchema {
					UId = "test-uid",
					Name = "UsrTodo_FormPage",
					PackageUId = "test-package-uid",
					PackageName = "UsrPkg",
					SchemaVersion = 1,
					Body = ValidPageBody
				}
			]);
		return new PageGetCommand(
			applicationClient,
			serviceUrlBuilder,
			Substitute.For<ILogger>(),
			hierarchyClient,
			new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			CreatePassthroughPageFileWriter(), Substitute.For<IPageLayerInspector>());
	}

	private static PageGetCommand CreateFailingPageGetCommand() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = false }.ToString());
		return new PageGetCommand(
			applicationClient,
			serviceUrlBuilder,
			Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(),
			new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			CreatePassthroughPageFileWriter(), Substitute.For<IPageLayerInspector>());
	}

	private static IPageFileWriter CreatePassthroughPageFileWriter() {
		IPageFileWriter writer = Substitute.For<IPageFileWriter>();
		writer.WritePageFiles(
				Arg.Any<PageGetResponse>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
			.Returns(callInfo => callInfo.Arg<PageGetResponse>());
		return writer;
	}

	[Test]
	[Category("Unit")]
	[Description("SyncPages succeeds for a mobile page body (plain JSON), skips AMD marker validation, and DOES issue a real SaveSchema round-trip — proves the mobile bypass reaches the persist step instead of silently passing because of weak NOT-CONTAIN assertions.")]
	public async Task SyncPages_Should_Succeed_For_Valid_Mobile_Json_Body() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out IApplicationClient applicationClient, schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string mobileBody = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", mobileBody)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the mobile body is a valid JSON page; the sync must end in a success state, not just avoid producing certain error strings");
		response.Pages[0].Success.Should().BeTrue(
			because: "the per-page result must mirror the overall success — a NOT-contain assertion alone leaves room for the page to fail for unrelated reasons");
		response.Pages[0].Error.Should().BeNull(
			because: "a fully-successful mobile sync should not surface any per-page error message");
		int saveSchemaCalls = applicationClient.ReceivedCalls()
			.Count(c => c.GetArguments().FirstOrDefault() is string url && url.Contains("SaveSchema"));
		saveSchemaCalls.Should().Be(1,
			because: "the mobile bypass must reach PageUpdateCommand.TryUpdatePage and issue exactly one SaveSchema round-trip — this is the structural proof that the mobile path is not silently short-circuited");
	}

	[Test]
	[Category("Unit")]
	[Description("SyncPages with validate:true rejects a mobile body that contains 'converters' section.")]
	public async Task SyncPages_Should_Reject_Mobile_Body_With_Converters_When_Validate_Is_True() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string mobileBodyWithConverters = """
			{
			  "viewConfigDiff": [],
			  "converters": {}
			}
			""";
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", mobileBodyWithConverters)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(
			because: "a mobile body containing 'converters' must be rejected during validation");
		response.Pages[0].Error.Should().Contain("converters",
			because: "the error should describe the disallowed key that caused validation to fail");
	}

	// --- ENG-93347 Story 12: sync-pages passthrough-tool-parity tests ---
	//
	// These four tests pin the specific regression this story fixes: ResolvePlatformVersionAsync used to
	// short-circuit to `null` on a blank environment-name BEFORE ever calling the resolver, so the version
	// probe silently degraded to 'latest' without ever consulting the credential context. The fix routes the
	// probe's settings lookup through IToolCommandResolver.Resolve<EnvironmentSettings> (Pattern-A) instead
	// of a direct ISettingsRepository.GetEnvironment call, which is also what fixes the AC-04 ordering bug
	// (the resolver's passthrough/mixed-input rejection now runs BEFORE any named-tenant settings lookup,
	// because that rejection lives inside the same Resolve<T> call the probe now uses).

	[Test]
	[Category("Unit")]
	[Description("AC-01/AC-02 regression guard: a header-only passthrough call (blank/null environment-name) must REACH the platform-version resolver through IToolCommandResolver.Resolve<EnvironmentSettings> and resolve against the header tenant — not merely return a version. Before this fix, ResolvePlatformVersionAsync returned null on a blank name without ever invoking the resolver; asserting only 'a version came back' would not catch that regression, so this test asserts the resolver call was actually received.")]
	public async Task SyncPages_ShouldReachVersionProbeThroughResolver_WhenEnvironmentNameIsBlank() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		// Simulates ToolCommandResolver.Resolve<T>'s passthrough branch: with no explicit
		// environment-name and an authorized HTTP credential-passthrough header active, the
		// resolver resolves ephemeral settings from the header's credential context.
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>())
			.Returns(new EnvironmentSettings());
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new PlatformVersionResolution("8.2.1", VersionResolutionSource.Environment));
		IPlatformVersionResolverFactory resolverFactory = Substitute.For<IPlatformVersionResolverFactory>();
		resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(resolver);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog,
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), resolverFactory);
		PageSyncArgs args = new(
			null,
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert — the resolver call is the discriminator: the old blank-name guard returned null
		// WITHOUT ever calling Resolve<EnvironmentSettings>, so this Received() assertion fails against
		// the pre-fix code even though a "version" (null -> latest) would still come back.
		commandResolver.Received(1).Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>());
		response.Success.Should().BeTrue(
			because: "the header-selected tenant resolves settings successfully so the batch save must proceed normally");
		string requestedVersion = (string)webCatalog.ReceivedCalls()
			.Single(c => c.GetMethodInfo().Name == nameof(IComponentInfoCatalog.LoadAsync))
			.GetArguments()[0];
		requestedVersion.Should().Be("8.2.1",
			because: "the probe must resolve against the header tenant's platform version, not silently fall back to latest without ever consulting the credential context");
	}

	[Test]
	[Category("Unit")]
	[Description("AC-04 mixed input (header AND an explicit environment-name naming a different registered environment): the version probe's settings lookup is rejected by the resolver's passthrough guard BEFORE any named-tenant lookup can run, and fails SOFT to 'latest' without ever touching the named environment's stored credentials — proved structurally by asserting the resolver-factory's Create(settings) (which would start an authenticated probe against a resolved environment) was never reached.")]
	public async Task SyncPages_ShouldFailSoftWithoutBypassingResolver_WhenVersionProbeResolverRejectsMixedInput() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(updateCommand);
		// Simulates ToolCommandResolver.Resolve<T> under authorized HTTP credential passthrough: an
		// explicit environment-name alongside a passthrough header is rejected via HasExplicitCredentialArgs
		// BEFORE ResolveSettingsAndKey ever attempts a named-tenant lookup (ToolCommandResolver.cs:111-118).
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new EnvironmentResolutionException(
				"Explicit credential or environment arguments (uri/login/password/client-id/client-secret/environment) "
				+ "are not accepted when credential passthrough is enabled over HTTP. Supply the target environment "
				+ "and credentials via the X-Integration-Credentials header, not tool arguments."));
		IPlatformVersionResolverFactory resolverFactory = Substitute.For<IPlatformVersionResolverFactory>();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog,
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), resolverFactory);
		PageSyncArgs args = new(
			"dev-named-registered-env",
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: true);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the resolver's mixed-input rejection during the version probe must fail SOFT to 'latest' and never block or crash the page save itself");
		commandResolver.Received(1).Resolve<EnvironmentSettings>(
			Arg.Is<EnvironmentOptions>(o => o.Environment == "dev-named-registered-env"));
		resolverFactory.DidNotReceive().Create(Arg.Any<EnvironmentSettings>());
	}

	[Test]
	[Category("Unit")]
	[Description("AC-03/FR-05a: environment-name must be schema-optional so an authorized passthrough call is not rejected at pre-tool MCP schema binding — asserts the property carries no [Required] attribute while its documented kebab-case JSON contract name is unchanged.")]
	public void PageSyncArgs_EnvironmentName_ShouldBeSchemaOptional_ToSupportPassthrough() {
		// Arrange
		System.Reflection.PropertyInfo? property = typeof(PageSyncArgs).GetProperty(nameof(PageSyncArgs.EnvironmentName));

		// Act
		bool hasRequiredAttribute = property!
			.GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.RequiredAttribute), inherit: false)
			.Length > 0;
		string? jsonName = property
			.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), inherit: false)
			.Cast<System.Text.Json.Serialization.JsonPropertyNameAttribute>()
			.SingleOrDefault()?.Name;

		// Assert
		hasRequiredAttribute.Should().BeFalse(
			because: "environment-name must be schema-optional so an authorized HTTP passthrough call is not rejected at pre-tool MCP binding before the tool (and the resolver's own conditional requiredness) ever runs");
		jsonName.Should().Be("environment-name",
			because: "relaxing requiredness must not rename the kebab-case MCP argument contract");
	}

	[Test]
	[Category("Unit")]
	[Description("AC-05 non-passthrough regression guard: when the target environment is unresolvable on the stdio/registered-environment path (no active credential-passthrough context), IToolCommandResolver.Resolve<PageUpdateCommand> still throws EnvironmentResolutionException exactly as before this story — sync-pages surfaces the (redacted) message as a per-page error rather than crashing or silently succeeding. Pins that relaxing [Required] on environment-name removed only pre-tool schema rejection, not the resolver's runtime requiredness enforcement.")]
	public async Task SyncPages_WhenEnvironmentIsUnresolvable_SurfacesEnvironmentResolutionExceptionPerPage() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>())
			.Returns(_ => throw new EnvironmentResolutionException(
				"Either a configured environment name or an explicit URI is required for MCP command execution. "
				+ "Prefer a registered environment name; use explicit URI credentials only as a bootstrap or emergency fallback."));
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, new MockFileSystem(), mobileCatalog, webCatalog,
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			null,
			[new PageSyncPageInput("UsrTodo_FormPage", ValidPageBody)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an unresolvable environment on the non-passthrough path must fail the batch, matching the pre-change baseline");
		response.Pages[0].Error.Should().Contain("environment name or an explicit URI is required",
			because: "the resolver's existing EnvironmentResolutionException throw is the mechanism that still enforces requiredness on stdio/registered-environment paths — AC-05 must not regress this");
	}

	[Test]
	[Description("The sync-pages tool [Description] surfaces the single-sourced custom-CSS policy and routes it to the page-modification-components sub-guide (ENG-92541 RC-3/RB-A5/RB-A7).")]
	public void SyncPages_Description_Should_Carry_CustomCssPolicy_RoutedToComponentsSubGuide() {
		// Arrange
		System.ComponentModel.DescriptionAttribute descriptionAttribute =
			typeof(PageSyncTool).GetMethod(nameof(PageSyncTool.SyncPages))!
				.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
				.Cast<System.ComponentModel.DescriptionAttribute>()
				.Single();

		// Act
		string description = descriptionAttribute.Description;

		// Assert — pin the actual policy CONTENT, not `Contains(const)` (which is tautological because
		// the description is composed from that const); a future edit that guts the const's wording
		// must fail this test (ENG-92541, N-2). Asserting the same phrase set as update-page also keeps
		// the two descriptions from drifting apart (RB-A5).
		description.Should().Contain("CUSTOM CSS IS A LAST RESORT",
			because: "AC1: sync-pages must state that custom CSS is a last resort, not a default");
		description.Should().Contain("NATIVE inputs first",
			because: "AC1: native-first must be stated in the surface the agent reads when calling sync-pages");
		description.Should().Contain("already-inserted component",
			because: "RC-3: the policy must explicitly cover the style-an-existing-component path");
		description.Should().Contain("extraStyles",
			because: "AC1/AC8: extraStyles is custom CSS too and must be named so the agent does not treat it as native");
		description.Should().Contain("platform-upgrade compatibility",
			because: "AC4: the upgrade-compatibility risk must be stated before the agent applies CSS");
		description.Should().Contain("explicit confirmation",
			because: "AC5: the description must require explicit user confirmation before applying custom CSS");
		description.Should().Contain("page-modification-components",
			because: "the CSS trigger must route to the sub-guide that carries the STOP block rather than the entry guide whose GATE table has no general visual-styling row (ENG-92541, RC-3)");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21135: a page sync-pages saved names the owners whose saved list settings for it could break. The settings are read once, before the batch's saves.")]
	public async Task SyncPages_ShouldNameOwnersWithSavedListSettings_ForASavedPage() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(
			out IApplicationClient applicationClient, schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		ISavedPageSettingsReader reader = UncheckedOwnersReader(commandResolver, "UsrMobile_FormPage");
		PageSyncTool tool = CreateSavedListSettingsSyncTool(commandResolver);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: $"the fixture save succeeds: {response.Pages[0].Error}");
		response.Pages[0].SavedListSettings.Should().NotBeNull(
			because: "the agent has to tell the author whose saved list settings may be off after this save");
		response.Pages[0].SavedListSettings.UncheckedOwners.Should().Equal(["All employees (role)"],
			because: "the site refused ObjectData, so the owner is named as unchecked");
		reader.Received(1).Read("UsrMobile_FormPage");
		Received.InOrder(() => {
			reader.Read("UsrMobile_FormPage");
			applicationClient.ExecutePostRequest(Arg.Is<string>(url => url.Contains("SaveSchema")), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		});
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21135, review of 71c6919: a saved-settings read that times out before the batch never stops the batch: the page saves, has no saved-list-settings, and its validation warnings say the check could not run.")]
	public async Task SyncPages_ShouldStillSave_WhenTheSavedSettingsReadTimesOut() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(
			out IApplicationClient applicationClient, schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		reader.Read("UsrMobile_FormPage").Throws(new TaskCanceledException(
			"The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));
		commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		PageSyncTool tool = CreateSavedListSettingsSyncTool(commandResolver);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers)],
			Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: $"a read for the report must not stop the save: {response.Pages[0].Error}");
		applicationClient.Received(1).ExecutePostRequest(Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		response.Pages[0].SavedListSettings.Should().BeNull(because: "a check that could not run names nobody");
		response.Pages[0].Validation.Warnings.Should().ContainSingle(
				warning => warning.StartsWith(SavedListSettingsProbe.FailureWarningPrefix),
				because: "the page's warnings say the saved settings could not be checked")
			.Which.Should().Contain("HttpClient.Timeout", because: "the warning says why");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21135, review of 71c6919: in one batch, a page whose save the site refused gets no saved-list-settings, and a page saved after it still does.")]
	public async Task SyncPages_ShouldNotReportSavedListSettings_ForAPageWhoseSaveWasRefused() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		PageUpdateCommand updateCommand = ConfigureSuccessfulPageUpdateCommand(applicationClient, schemaType: 9);
		Queue<SiteHttpResponse> saves = new([
			new SiteHttpResponse(403, "{\"success\":false,\"errorInfo\":{\"message\":\"No rights to save\"}}"),
			new SiteHttpResponse(200, "{\"success\":true}")
		]);
		((IStatusPreservingApplicationClient)applicationClient)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(callInfo => callInfo.ArgAt<string>(1).Contains("SaveSchema", StringComparison.Ordinal)
				? saves.Dequeue()
				: new SiteHttpResponse(200, new JObject {
					["success"] = true,
					["schema"] = new JObject { ["body"] = "original" }
				}.ToString()));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		ISavedPageSettingsReader reader = UncheckedOwnersReader(commandResolver, "UsrMobile_FormPage", "UsrMobile_ListPage");
		PageSyncTool tool = CreateSavedListSettingsSyncTool(commandResolver);
		PageSyncArgs args = new("dev", [
			new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers),
			new PageSyncPageInput("UsrMobile_ListPage", MobileBodyWithHandlers)
		], Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(because: "the site refused the first save");
		response.Pages[0].SavedListSettings.Should().BeNull(because: "a page the site did not save changed no list");
		response.Pages[1].Success.Should().BeTrue(because: $"the second save succeeds: {response.Pages[1].Error}");
		response.Pages[1].SavedListSettings.UncheckedOwners.Should().Equal(["All employees (role)"],
			because: "the saved page still gets its report after a refused one");
		reader.Received(1).Read("UsrMobile_FormPage");
		reader.Received(1).Read("UsrMobile_ListPage");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21135, review of 71c6919: a page listed twice in one batch, with different casing, is read once before the batch, and both of its saved results get the report.")]
	public async Task SyncPages_ShouldReadAPageListedTwiceOnce_AndReportOnBothResults() {
		// Arrange
		PageUpdateCommand updateCommand = CreateSuccessfulPageUpdateCommandWithClient(out _, schemaType: 10);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		ISavedPageSettingsReader reader = UncheckedOwnersReader(commandResolver, "UsrMobile_FormPage");
		PageSyncTool tool = CreateSavedListSettingsSyncTool(commandResolver);
		PageSyncArgs args = new("dev", [
			new PageSyncPageInput("UsrMobile_FormPage", MobileBodyWithHandlers),
			new PageSyncPageInput("usrmobile_formpage", MobileBodyWithHandlers)
		], Validate: false);

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages.Should().HaveCount(2, because: "both entries are saved");
		response.Pages.Should().OnlyContain(page => page.Success,
			because: $"both saves succeed: {string.Join("; ", response.Pages.Select(page => page.Error))}");
		reader.ReceivedWithAnyArgs(1).Read(default);
		response.Pages.Select(page => page.SavedListSettings?.UncheckedOwners).Should().AllSatisfy(owners =>
			owners.Should().Equal(["All employees (role)"], because: "each saved result of the page carries its report"));
	}

	// A reader whose site refuses ObjectData, so each page's owner comes back unchecked without any page read.
	private static ISavedPageSettingsReader UncheckedOwnersReader(IToolCommandResolver commandResolver,
		params string[] pages) {
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		foreach (string page in pages) {
			reader.Read(Arg.Is<string>(name => string.Equals(name, page, StringComparison.OrdinalIgnoreCase)))
				.Returns(new SavedPageSettingsRead([new SavedPageSettingsRow("All employees", true, null)],
					"SelectQuery failed: NotSupportedException"));
		}
		commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		return reader;
	}

	private static PageSyncTool CreateSavedListSettingsSyncTool(IToolCommandResolver commandResolver) =>
		new(commandResolver, new MockFileSystem(), Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));

}

