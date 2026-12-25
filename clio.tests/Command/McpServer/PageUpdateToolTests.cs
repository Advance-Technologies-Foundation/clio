using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NSubstitute.Core;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Story 11 (ENG-93347) header-aware platform-version probe for the <c>update-page</c> MCP tool.
/// <see cref="PageUpdateTool"/>'s write path (<c>UpdatePage</c> body, already resolving
/// <see cref="PageUpdateCommand"/> through <see cref="IToolCommandResolver"/>) and its
/// <c>ResolvePlatformVersionAsync</c> probe must now route through the SAME resolver, so a header-only
/// passthrough call scopes chart-widget validation to the header tenant's platform version instead of
/// silently falling back to the active/registered environment (ADR "Matrix tools", <c>update-page</c> row).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageUpdateToolTests {

	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string SchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string SchemaName = "Test_FormPage";

	private const string MixedInputRejectionMessage =
		"Explicit credential or environment arguments (uri/login/password/client-id/client-secret/environment) "
		+ "are not accepted when credential passthrough is enabled over HTTP. Supply the target environment "
		+ "and credentials via the X-Integration-Credentials header, not tool arguments.";

	private const string ValidBody =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private IComponentInfoCatalog _webComponentCatalog;
	private IToolCommandResolver _commandResolver;
	private IPlatformVersionResolverFactory _resolverFactory;
	private PageUpdateTool _tool;
	private PageUpdateCommand _command;
	private IApplicationClient _applicationClient;

	[SetUp]
	public void SetUp() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient = applicationClient;
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema").Returns(GetSchemaUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema").Returns(SaveSchemaUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{SchemaUId}}"}]}""");
		applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "schema": {"body": "old body", "name": "{{SchemaName}}" } }""");
		applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		_command = command;
		_commandResolver = Substitute.For<IToolCommandResolver>();
		_commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		_webComponentCatalog = Substitute.For<IComponentInfoCatalog>();
		// Retained only as ResolvePlatformVersionAsync's dependency-presence gate (Story 11, ENG-93347) —
		// the actual settings lookup now goes exclusively through IToolCommandResolver.
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		_resolverFactory = Substitute.For<IPlatformVersionResolverFactory>();
		_tool = new PageUpdateTool(
			command, logger, _commandResolver,
			Substitute.For<IMobileComponentInfoCatalog>(),
			_webComponentCatalog,
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			_resolverFactory, settingsRepository);
	}

	[TestCase("// explanation\n")]
	[TestCase("/* explanation */")]
	[Description("Validated page updates preserve ordinary comments and every marker in the saved body.")]
	public async Task UpdatePage_ShouldPreserveCommentedBody(string comment) {
		// Arrange
		string body = ValidBody.Replace("[]/**SCHEMA_VIEW_CONFIG_DIFF*/", "[" + comment + "]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		PageUpdateArgs args = new(SchemaName, body, Validate: true);
		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);
		// Assert
		response.Success.Should().BeTrue(because: "ordinary comments must pass validated updates");
		string payload = (string)_applicationClient.ReceivedCalls()
			.Single(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest)
				&& Equals(call.GetArguments()[0], SaveSchemaUrl)).GetArguments()[1];
		Newtonsoft.Json.Linq.JObject.Parse(payload)["body"].ToString().Should().Be(body,
			because: "saving must preserve comments and both boundaries of every marker");
	}

	[Test]
	[Description("A code-quality finding (a catch block that only logs) reaches the update-page response as a warning and the body is still saved")]
	public async Task UpdatePage_ShouldSaveAndWarn_WhenBodyBreaksACodeQualityRule() {
		// Arrange
		string body = ValidBody.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{request:'usr.SaveRequest',handler:async (request, next)=>{ "
			+ "try { await request.$context.save(); } catch (e) { console.error(e); } return next?.handle(request); }}]/**SCHEMA_HANDLERS*/");
		PageUpdateArgs args = new(SchemaName, body, Validate: true);
		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);
		// Assert
		response.Success.Should().BeTrue(because: $"code-quality rules are warnings and never reject a save: {response.Error}");
		response.Warnings.Should().Contain(warning => warning.Contains(PageBodyAstLinter.RuleCatchLogOnly),
			because: "the save-time lint must tell the agent the catch block swallows the error");
		_applicationClient.Received().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("Update-page refuses missing marker boundaries and never reaches SaveSchema.")]
	public async Task UpdatePage_ShouldRejectMissingBoundaryBeforeSaving(bool removeClosing) {
		// Arrange
		const string marker = "/**SCHEMA_VIEW_CONFIG_DIFF*/";
		int index = removeClosing ? ValidBody.LastIndexOf(marker, System.StringComparison.Ordinal)
			: ValidBody.IndexOf(marker, System.StringComparison.Ordinal);
		PageUpdateArgs args = new(SchemaName, ValidBody.Remove(index, marker.Length), Validate: true);
		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);
		// Assert
		response.Success.Should().BeFalse(because: "both marker boundaries are mandatory even with comment support");
		response.Error.Should().Contain("SCHEMA_VIEW_CONFIG_DIFF", because: "the missing marker must be actionable");
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	private const string VerifiedPageBody =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
		"{\"operation\":\"insert\",\"name\":\"Field1\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{\"type\":\"crt.Input\"}}," +
		"{\"operation\":\"merge\",\"name\":\"Main\",\"values\":{\"visible\":true}}" +
		"]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	// Wires the read-back that verify=true performs, over a page whose own body carries operations.
	private void ArrangeVerifyReadBack() {
		const string readBackQueryUrl = "http://verify/DataService/json/SyncReply/SelectQuery";
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(readBackQueryUrl);
		_applicationClient.ExecutePostRequest(
				readBackQueryUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"Name": "{{SchemaName}}", "UId": "{{SchemaUId}}", "PackageName": "TestPkg", "PackageUId": "test-pkg-uid", "ParentSchemaName": "BasePage"}]}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(Arg.Any<string>()).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(Arg.Any<string>(), Arg.Any<string>()).Returns([
			new PageDesignerHierarchySchema {
				UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid", PackageName = "TestPkg",
				SchemaVersion = 1, Body = VerifiedPageBody
			}
		]);
		IPageFileWriter passthroughWriter = Substitute.For<IPageFileWriter>();
		passthroughWriter.WritePageFiles(
				Arg.Any<PageGetResponse>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
			.Returns(callInfo => callInfo.Arg<PageGetResponse>());
		PageGetCommand getCommand = new(
			_applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), hierarchyClient,
			new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			passthroughWriter, Substitute.For<IPageLayerInspector>());
		_commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(getCommand);
	}

	[Test]
	[Description("The default update-page response with verify=true serializes its read-back page to the pinned wire JSON; include-operations must not change it when omitted.")]
	public async Task UpdatePage_VerifiedResponse_ShouldMatchPinnedWireJson() {
		// Arrange
		ArrangeVerifyReadBack();
		PageUpdateArgs args = new(SchemaName, ValidBody, Verify: true) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(because: "the fixture save succeeds");
		McpResponseBaseline.Serialize(response.Page).Should().Be(PinnedVerifiedPageWireJson,
			because: "the verified page block is the default and stays byte-for-byte unchanged");
	}

	[Test]
	[Description("update-page with verify=true and include-operations=false returns the read-back page with operation counts instead of the operation list.")]
	public async Task UpdatePage_VerifiedWithoutOperations_ShouldReturnOperationCounts() {
		// Arrange
		ArrangeVerifyReadBack();
		PageUpdateArgs args = new(SchemaName, ValidBody, Verify: true, IncludeOperations: false) {
			EnvironmentName = "sandbox"
		};

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Page.OwnBodySummary.ViewConfigDiffOps.Should().BeNull(
			because: "include-operations=false drops the operation list from the read-back");
		McpResponseBaseline.Serialize(response.Page).Should().Be(PinnedVerifiedPageWireJson.Replace(
				"\"viewConfigDiffOps\":[{\"operation\":\"insert\",\"name\":\"Field1\",\"type\":\"crt.Input\",\"parentName\":\"Main\"},{\"operation\":\"merge\",\"name\":\"Main\"}]",
				"\"viewConfigDiffOpCounts\":{\"insert\":1,\"merge\":1}"),
			because: "only the operation list is replaced; every other page field stays as in the default response");
	}

	[Test]
	[Description("update-page without verify ignores include-operations: no read-back happens, so there is no page to trim.")]
	public async Task UpdatePage_WithoutVerify_ShouldIgnoreIncludeOperations() {
		// Arrange
		ArrangeVerifyReadBack();
		PageUpdateArgs args = new(SchemaName, ValidBody, IncludeOperations: false) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(because: "the fixture save succeeds");
		response.Page.Should().BeNull(because: "the page block is filled only by the verify read-back");
	}

	[Test]
	[Description("ENG-103023: a successful real save carries a digest of the components it wrote and the validation verdict, so confirming the write needs no get-page; a dry run carries none.")]
	public async Task UpdatePage_ShouldReturnAWriteDigest_OnASuccessfulSave() {
		// Arrange
		string body = ValidBody.Replace(
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"Field1\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{\"type\":\"crt.Input\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		PageUpdateArgs args = new(SchemaName, body) { EnvironmentName = "sandbox" };
		PageUpdateArgs dryRun = new(SchemaName, body, DryRun: true) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);
		PageUpdateResponse dryResponse = await _tool.UpdatePage(dryRun);

		// Assert
		response.Success.Should().BeTrue(because: $"the fixture save succeeds: {response.Error}");
		response.Digest.Should().NotBeNull(because: "every successful save reports what it wrote");
		response.Digest.Validation.Should().Be("passed", because: "the content validation chain ran and accepted the body");
		response.Digest.Components.Should().Equal(["insert Field1 (crt.Input) in Main"],
			because: "the digest names each component the body wrote");
		dryResponse.Digest.Should().BeNull(because: "a dry run wrote nothing to confirm");
	}

	private const string PinnedVerifiedPageWireJson = """{"schemaName":"Test_FormPage","schemaUId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","packageName":"TestPkg","currentLeafPackageName":"TestPkg","packageUId":"test-pkg-uid","parentSchemaName":"BasePage","ownBodySummary":{"viewConfigDiffOperations":2,"viewModelConfigDiffOperations":0,"modelConfigDiffOperations":0,"handlerEntries":0,"bodyLength":714,"viewConfigDiffOps":[{"operation":"insert","name":"Field1","type":"crt.Input","parentName":"Main"},{"operation":"merge","name":"Main"}],"handlerRequests":[]},"designPackageUId":"test-pkg-uid","designPackageName":"Test_FormPage","willCreateReplacingInDesignPackage":false,"rootSchemaUId":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","schema-type":"unknown"}""";

	private static PageUpdateArgs CreateArgs(string environmentName) =>
		new(SchemaName, ValidBody) { EnvironmentName = environmentName };

	private string ReceivedChartValidationVersion() =>
		(string)_webComponentCatalog.ReceivedCalls()
			.Single(c => c.GetMethodInfo().Name == nameof(IComponentInfoCatalog.LoadAsync))
			.GetArguments()[0];

	[Test]
	[Description("AC-01/AC-02: a header-only passthrough call (no environment-name) reaches commandResolver.Resolve<EnvironmentSettings> inside ResolvePlatformVersionAsync and scopes chart-widget validation to the header tenant's resolved platform version, instead of silently falling back to an active/registered environment.")]
	public async Task UpdatePage_ShouldResolveVersionAgainstHeaderTenant_WhenHeaderOnly() {
		// Arrange
		EnvironmentSettings headerTenantSettings = new() { Uri = "https://tenant.example.com" };
		_commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => string.IsNullOrWhiteSpace(options.Environment)))
			.Returns(headerTenantSettings);
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new PlatformVersionResolution("9.9.9", VersionResolutionSource.Environment));
		_resolverFactory.Create(headerTenantSettings).Returns(resolver);
		PageUpdateArgs args = CreateArgs(environmentName: null);

		// Act
		await _tool.UpdatePage(args);

		// Assert
		_commandResolver.Received(1).Resolve<EnvironmentSettings>(
			Arg.Is<EnvironmentOptions>(options => string.IsNullOrWhiteSpace(options.Environment)));
		ReceivedChartValidationVersion().Should().Be("9.9.9",
			because: "the version probe must resolve against the header tenant's settings, not a silent active-environment fallback");
	}

	[Test]
	[Description("ENG-101924: update-page validates a mobile body against the mobile registry of the version resolved from the target environment, not latest.")]
	public async Task UpdatePage_ShouldScopeMobileCatalogToResolvedVersion_WhenEnvironmentResolvesVersion() {
		// Arrange
		EnvironmentSettings registeredSettings = new() { Uri = "https://registered.example.com" };
		_commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(registeredSettings);
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new PlatformVersionResolution("8.3.4.1234", VersionResolutionSource.Environment));
		_resolverFactory.Create(registeredSettings).Returns(resolver);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		mobileCatalog.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns(MobileFieldBindingDeclaredInputsTests.LiveCatalog());
		PageUpdateTool tool = new(
			_command, Substitute.For<ILogger>(), _commandResolver, mobileCatalog, _webComponentCatalog,
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			_resolverFactory, Substitute.For<ISettingsRepository>());
		string mobileBody = MobileFieldBindingDeclaredInputsTests.Body(
			"""{"operation":"insert","name":"Field","values":{"type":"crt.Input","control":"$UsrName"}}""");
		PageUpdateArgs args = new(SchemaName, mobileBody, null, true) { EnvironmentName = "sandbox" };

		// Act
		await tool.UpdatePage(args);

		// Assert
		await mobileCatalog.Received().LoadAsync("8.3.4", Arg.Any<CancellationToken>());
		await mobileCatalog.DidNotReceive().LoadAsync(ComponentRegistryClient.LatestVersion, Arg.Any<CancellationToken>());
	}

	[TestCase(true, "8.3.4.1234", VersionResolutionSource.Environment, true,
		TestName = "update-page: version resolved and its list cached, the undocumented request is reported")]
	[TestCase(false, "8.3.4.1234", VersionResolutionSource.Environment, false,
		TestName = "update-page with validate false: no version is resolved, so the rule is skipped")]
	[TestCase(true, "latest", VersionResolutionSource.LatestFallback, false,
		TestName = "update-page: version not resolved, another version's list is not used")]
	[Description("AC-5: update-page warns on a crt request the target version does not document, when the version its "
		+ "validation resolved has a cached request list, as validate-page does; it never probes the version for the lint")]
	public async Task UpdatePage_ShouldWarnOnUndocumentedRequest_WhenTheTargetVersionListIsCached(
		bool validate, string resolvedVersion, VersionResolutionSource source, bool expectWarning) {
		// Arrange
		EnvironmentSettings registeredSettings = new() { Uri = "https://registered.example.com" };
		_commandResolver.Resolve<EnvironmentSettings>(Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(registeredSettings);
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(new PlatformVersionResolution(resolvedVersion, source));
		_resolverFactory.Create(registeredSettings).Returns(resolver);
		IDocumentedRequestCatalog documented = TestDocumentedRequests.Of("crt.OpenPageRequest");
		PageUpdateTool tool = new(
			_command, Substitute.For<ILogger>(), _commandResolver, Substitute.For<IMobileComponentInfoCatalog>(),
			_webComponentCatalog, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), _resolverFactory,
			Substitute.For<ISettingsRepository>(), documented);
		string body = ValidBody.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{request:'usr.Run',handler:async (request, next)=>{ "
			+ "await request.$context.executeRequest({ type: 'crt.SecretRequest' }); return next?.handle(request); }}]"
			+ "/**SCHEMA_HANDLERS*/");
		PageUpdateArgs args = new(SchemaName, body, Validate: validate) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(because: $"the rule is advisory and never rejects a save: {response.Error}");
		string[] undocumented = (response.Warnings ?? []).Where(w => w.Contains(PageBodyAstLinter.RuleUndocumentedPlatformApi)).ToArray();
		if (expectWarning) {
			undocumented.Should().ContainSingle(because: "the target version's cached list does not document crt.SecretRequest");
			await documented.Received(1).LoadCachedAsync(resolvedVersion, Arg.Any<CancellationToken>());
		} else {
			undocumented.Should().BeEmpty(because: "without the target version's list nothing can be called undocumented");
			await documented.DidNotReceive().LoadCachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
		}
		_resolverFactory.Received(validate ? 1 : 0).Create(Arg.Any<EnvironmentSettings>());
	}

	[Test]
	[Description("A version endpoint that never answers cannot hold up an update-page save with validation off: the "
		+ "save-time lint does not probe the version, it skips undocumented-platform-api")]
	public async Task UpdatePage_ShouldNotWaitForTheVersionProbe_WhenValidationIsOff() {
		// Arrange
		IOwnedPlatformVersionResolver stalled = Substitute.For<IOwnedPlatformVersionResolver>();
		stalled.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new TaskCompletionSource<PlatformVersionResolution>().Task);
		_resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(stalled);
		_commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(new EnvironmentSettings { Uri = "https://stalled.example.com" });
		IDocumentedRequestCatalog documented = TestDocumentedRequests.Of("crt.OpenPageRequest");
		PageUpdateTool tool = new(
			_command, Substitute.For<ILogger>(), _commandResolver, Substitute.For<IMobileComponentInfoCatalog>(),
			_webComponentCatalog, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), _resolverFactory,
			Substitute.For<ISettingsRepository>(), documented);
		PageUpdateArgs args = new(SchemaName, ValidBody, Validate: false) { EnvironmentName = "sandbox" };

		// Act
		Task<PageUpdateResponse> save = tool.UpdatePage(args);
		Task finished = await Task.WhenAny(save, Task.Delay(System.TimeSpan.FromSeconds(30)));

		// Assert
		finished.Should().BeSameAs(save, because: "the save must not wait on a version endpoint that never answers");
		(await save).Success.Should().BeTrue(because: $"the body is saved: {(await save).Error}");
		_resolverFactory.DidNotReceive().Create(Arg.Any<EnvironmentSettings>());
	}

	[Test]
	[Description("AC-03: mixed header + explicit environment-name input is rejected by the resolver's HasExplicitCredentialArgs guard before any named-tenant lookup — the version probe never calls the resolver factory with a named registered environment's stored credentials, and fails soft to 'latest' instead of blocking the write.")]
	public async Task UpdatePage_ShouldRejectProbeBeforeNamedTenantLookup_WhenMixedHeaderAndEnvironmentName() {
		// Arrange
		_commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "other-registered-env"))
			.Returns(_ => throw new EnvironmentResolutionException(MixedInputRejectionMessage));
		PageUpdateArgs args = CreateArgs(environmentName: "other-registered-env");

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the version probe is fail-soft and must never block the write when the resolver rejects mixed input");
		_resolverFactory.DidNotReceiveWithAnyArgs().Create(default);
		ReceivedChartValidationVersion().Should().Be(ComponentRegistryClient.LatestVersion,
			because: "a rejected probe must degrade to the 'latest' superset instead of ever reaching a named-tenant lookup with stored credentials");
	}

	[Test]
	[Description("AC-04: on stdio/registered-environment input, the version probe resolves through commandResolver.Resolve<EnvironmentSettings> against the SAME registered environment as the already-compliant write path (:64), matching the pre-change baseline exactly.")]
	public async Task UpdatePage_ShouldResolveVersionAgainstRegisteredEnvironment_WhenEnvironmentNameSupplied() {
		// Arrange
		EnvironmentSettings registeredSettings = new() { Uri = "https://registered.example.com" };
		_commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(registeredSettings);
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(new PlatformVersionResolution("8.3.4", VersionResolutionSource.Environment));
		_resolverFactory.Create(registeredSettings).Returns(resolver);
		PageUpdateArgs args = CreateArgs(environmentName: "sandbox");

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a registered-environment call must save successfully exactly as the pre-change baseline");
		_commandResolver.Received(1).Resolve<PageUpdateCommand>(
			Arg.Is<PageUpdateOptions>(options => options.Environment == "sandbox"));
		_commandResolver.Received(1).Resolve<EnvironmentSettings>(
			Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"));
		ReceivedChartValidationVersion().Should().Be("8.3.4",
			because: "the write path and the version probe must resolve the SAME registered environment identically to the pre-change baseline");
	}

	[Test]
	[Description("The update-page tool [Description] surfaces the single-sourced custom-CSS policy and routes it to the page-modification-components sub-guide (ENG-92541 RC-3/RB-A5/RB-A7).")]
	public void UpdatePage_Description_Should_Carry_CustomCssPolicy_RoutedToComponentsSubGuide() {
		// Arrange
		System.ComponentModel.DescriptionAttribute descriptionAttribute =
			typeof(PageUpdateTool).GetMethod(nameof(PageUpdateTool.UpdatePage))!
				.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
				.Cast<System.ComponentModel.DescriptionAttribute>()
				.Single();

		// Act
		string description = descriptionAttribute.Description;

		// Assert — pin the actual policy CONTENT, not `Contains(const)` (which is tautological because
		// the description is composed from that const); a future edit that guts the const's wording
		// must fail this test (ENG-92541, N-2).
		description.Should().Contain("CUSTOM CSS IS A LAST RESORT",
			because: "AC1: the description must state that custom CSS is a last resort, not a default");
		description.Should().Contain("NATIVE inputs first",
			because: "AC1: native-first must be stated in the surface the agent actually reads when calling update-page");
		description.Should().Contain("already-inserted component",
			because: "RC-3: the policy must explicitly cover the style-an-existing-component path, the real failure the PR targets");
		description.Should().Contain("extraStyles",
			because: "AC1/AC8: extraStyles is custom CSS too and must be named so the agent does not treat it as native");
		description.Should().Contain("platform-upgrade compatibility",
			because: "AC4: the upgrade-compatibility risk must be stated before the agent applies CSS");
		description.Should().Contain("explicit confirmation",
			because: "AC5: the description must require explicit user confirmation before applying custom CSS");
		description.Should().Contain("page-modification-components",
			because: "the CSS trigger must route to the sub-guide that carries the STOP block — the entry page-modification guide's GATE table has no general visual-styling row, so pointing there would leave the policy unreachable on the style-an-existing-component path (RC-3)");
	}

	[Test]
	[Description("update-page threads options.Mode all the way into the get-page ExcludeOwnBody option: replace (and its null default) => ExcludeOwnBody true (base excludes the own body); append => false (base includes it). This pins the PageUpdateTool -> PageMergedConfigContext.Mode -> resolver wiring the resolver's own unit tests don't exercise.")]
	public async Task UpdatePage_ThreadsMode_IntoGetPageExcludeOwnBody() {
		// A mobile body whose viewModelConfigDiff needs an external base, so the oracle resolves it (invokes get-page).
		const string mobileBody =
			"{ \"viewConfigDiff\": [], " +
			"\"viewModelConfigDiff\": [ { \"operation\": \"insert\", \"path\": [\"attributes\",\"Items\",\"modelConfig\",\"filterAttributes\"], \"values\": { \"name\": \"x\" } } ], " +
			"\"modelConfigDiff\": [] }";

		async Task<bool> CaptureExcludeOwnBodyForModeAsync(string mode) {
			EnvironmentOptions captured = null;
			IApplicationClient getClient = Substitute.For<IApplicationClient>();
			getClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
				.Returns("""{"success":true,"rows":[]}""");
			PageGetCommand getCommand = new(getClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
				Substitute.For<IPageDesignerHierarchyClient>(), new PageSchemaBodyParser(),
				new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
				Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
			_commandResolver.Resolve<PageGetCommand>(Arg.Do<EnvironmentOptions>(o => captured = o)).Returns(getCommand);

			PageUpdateArgs args = new(SchemaName, mobileBody, null, true, Mode: mode) { EnvironmentName = "dev" };
			await _tool.UpdatePage(args);

			captured.Should().BeOfType<PageGetOptions>(
				because: "update-page must resolve the mobile base via get-page for a body that needs one");
			return ((PageGetOptions)captured).ExcludeOwnBody;
		}

		// Act / Assert
		(await CaptureExcludeOwnBodyForModeAsync("replace")).Should().BeTrue(
			because: "replace mode overwrites the own body, so the base must exclude it");
		(await CaptureExcludeOwnBodyForModeAsync(null)).Should().BeTrue(
			because: "a null mode defaults to replace, so the base must still exclude the own body");
		(await CaptureExcludeOwnBodyForModeAsync("append")).Should().BeFalse(
			because: "append mode keeps the current own body, so the base must NOT exclude it");
	}

	[Test]
	[Description("APD-21135: a save that landed names the owners whose saved list settings for the page could break; here the site refuses ObjectData, so they come back unchecked with the site's reason. The settings are read once, before the save, so the report can compare the page before and after it.")]
	public async Task UpdatePage_ShouldNameOwnersWithSavedListSettings_AfterASave() {
		// Arrange
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		reader.Read(SchemaName).Returns(new SavedPageSettingsRead(
			[new SavedPageSettingsRow("Supervisor", false, null)], "SelectQuery failed: NotSupportedException"));
		_commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		PageUpdateArgs args = new(SchemaName, ValidBody) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(because: $"the fixture save succeeds: {response.Error}");
		response.SavedListSettings.Should().NotBeNull(
			because: "the agent has to tell the author who may see 'Column not found' after a list change");
		response.SavedListSettings.UncheckedOwners.Should().Equal(["Supervisor"],
			because: "the site refused ObjectData, so the owner is named as unchecked");
		reader.Received(1).Read(SchemaName);
		Received.InOrder(() => {
			reader.Read(SchemaName);
			_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
				Arg.Any<int>());
		});
	}

	[TestCase(true, new[] { "UsrGone", "PDS_UsrOld" })]
	[TestCase(false, new[] { "UsrGone" })]
	[Description("APD-21135, review of f2512b159: update-page compares the page get-page reads before the save with the one it reads after it, and judges a saved column with its own path by the object's columns; when those cannot be read, that column is not judged and the rest still is.")]
	public async Task UpdatePage_ShouldReportBrokenAndReplaced_FromThePageBeforeAndAfterTheSave(
		bool objectColumnsReadable, string[] broken) {
		// Arrange
		ArrangeListPageThatTheSaveChanges();
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		reader.Read(SchemaName).Returns(new SavedPageSettingsRead(
			[new SavedPageSettingsRow("Supervisor", false, SavedLayout)], null));
		_commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		IRuntimeEntitySchemaReader schemaReader = Substitute.For<IRuntimeEntitySchemaReader>();
		if (objectColumnsReadable) {
			schemaReader.GetByName("UsrOrder").Returns(new RuntimeEntitySchemaResult(Guid.Empty, "UsrOrder",
				Guid.Empty, null, null, [ObjectColumn("UsrName"), ObjectColumn("UsrAmount")]));
		} else {
			schemaReader.GetByName("UsrOrder").Throws(new InvalidOperationException("schema is not available"));
		}
		_commandResolver.Resolve<IRuntimeEntitySchemaReader>(Arg.Any<EnvironmentOptions>()).Returns(schemaReader);
		PageUpdateArgs args = new(SchemaName, ValidBody) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(because: $"the fixture save succeeds: {response.Error}");
		(response.Warnings ?? []).Should().NotContain(
			warning => warning.StartsWith(SavedListSettingsProbe.WarningPrefix, StringComparison.Ordinal),
			because: "both page reads worked");
		response.SavedListSettings.Should().NotBeNull(because: "Supervisor's layout names columns the save took off the list");
		response.SavedListSettings.Broken.Should().ContainSingle(because: "one owner, one list")
			.Which.Should().BeEquivalentTo(new SavedListSettingsOwner("Supervisor", "user", "DataTable", broken),
				because: "UsrGone has no row attribute, and UsrOld is no column of the object when its columns are known");
		response.SavedListSettings.Replaced.Should().ContainSingle(because: "one owner, one list")
			.Which.Should().BeEquivalentTo(new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrAmount"]),
				because: "the list showed PDS_UsrAmount before the save and does not after it");
	}

	// The saved layout of a list that showed the name and the bid: one column with no row attribute, one built from an
	// object column that no longer exists, and the two the page had.
	private const string SavedLayout = """
		{"schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"_designOptions":{"designSettings":{"columns":[
			{"viewMetadata":{"code":"PDS_UsrName"},"modelMetadata":{"path":"UsrName"}},
			{"viewMetadata":{"code":"PDS_UsrAmount"},"modelMetadata":{"path":"UsrAmount"}},
			{"viewMetadata":{"code":"UsrGone"}},
			{"viewMetadata":{"code":"PDS_UsrOld"},"modelMetadata":{"path":"UsrOld"}}]}}}}]}}
		""";

	private static RuntimeEntitySchemaColumnResult ObjectColumn(string name) =>
		new(Guid.Empty, name, null, null, 1, false, false, null);

	private static string ListPageBody(string columns) =>
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { "
		+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"DataTable\",\"values\":"
		+ "{\"type\":\"crt.DataGrid\",\"items\":\"$Items\",\"columns\":[" + columns + "]}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
		+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"attributes\":"
		+ "{\"Items\":{\"isCollection\":true,\"modelConfig\":{\"path\":\"PDS\"},\"viewModelConfig\":{\"attributes\":{"
		+ "\"PDS_UsrName\":{\"modelConfig\":{\"path\":\"PDS.UsrName\"}},\"PDS_UsrAmount\":{\"modelConfig\":{\"path\":\"PDS.UsrAmount\"}}"
		+ "}}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
		+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"dataSources\":"
		+ "{\"PDS\":{\"type\":\"crt.EntityDataSource\",\"config\":{\"entitySchemaName\":\"UsrOrder\"}}}}}]/**SCHEMA_MODEL_CONFIG_DIFF*/, "
		+ "handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
		+ "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
		+ "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	// get-page reads a list with the name and the bid until the save lands, and with the name only after it.
	private void ArrangeListPageThatTheSaveChanges() {
		const string nameColumn = "{\"id\":\"1\",\"code\":\"PDS_UsrName\"}";
		const string amountColumn = "{\"id\":\"2\",\"code\":\"PDS_UsrAmount\"}";
		bool saved = false;
		_applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				saved = true;
				return """{"success": true}""";
			});
		IApplicationClient pageClient = Substitute.For<IApplicationClient>();
		pageClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"Name": "{{SchemaName}}", "UId": "{{SchemaUId}}", "PackageName": "TestPkg", "PackageUId": "test-pkg-uid", "ParentSchemaName": "BasePage"}]}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(Arg.Any<string>()).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(Arg.Any<string>(), Arg.Any<string>()).Returns(_ => [
			new PageDesignerHierarchySchema {
				UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid", PackageName = "TestPkg",
				SchemaVersion = 1, Body = ListPageBody(saved ? nameColumn : nameColumn + "," + amountColumn)
			}
		]);
		PageGetCommand getCommand = new(pageClient, Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>(),
			hierarchyClient, new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		_commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(getCommand);
	}

	[Test]
	[Description("APD-21135, review of 71c6919: a saved-settings read that times out never fails the save: the save lands, the answer has no saved-list-settings, and its warnings say the check could not run and why.")]
	public async Task UpdatePage_ShouldStillSave_WhenTheSavedSettingsReadTimesOut() {
		// Arrange
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		reader.Read(SchemaName).Throws(new TaskCanceledException(
			"The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));
		_commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		PageUpdateArgs args = new(SchemaName, ValidBody) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(because: $"a read for the report must not stop the save: {response.Error}");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());
		response.SavedListSettings.Should().BeNull(because: "a check that could not run names nobody");
		response.Warnings.Should().ContainSingle(
				warning => warning.StartsWith(SavedListSettingsProbe.FailureWarningPrefix),
				because: "the answer's warnings say the saved settings could not be checked")
			.Which.Should().Contain("HttpClient.Timeout", because: "the warning says why");
	}

	[Test]
	[Description("APD-21135: a save the site refused changed no list, so the answer carries no saved-list-settings, even when somebody saved settings for the page.")]
	public async Task UpdatePage_ShouldNotReportSavedListSettings_WhenTheSaveFails() {
		// Arrange
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		reader.Read(SchemaName).Returns(new SavedPageSettingsRead(
			[new SavedPageSettingsRow("Supervisor", false, null)], "SelectQuery failed: NotSupportedException"));
		_commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		_applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": false, "errorInfo": {"message": "Save refused"}}""");
		PageUpdateArgs args = new(SchemaName, ValidBody) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(because: "the site refused the save");
		response.SavedListSettings.Should().BeNull(because: "a page nobody saved has no list whose columns changed");
	}

	[Test]
	[Description("APD-21135: a dry run saved nothing, so it looks nobody up.")]
	public async Task UpdatePage_ShouldNotLookUpSavedListSettings_OnADryRun() {
		// Arrange
		ISavedPageSettingsReader reader = Substitute.For<ISavedPageSettingsReader>();
		_commandResolver.Resolve<ISavedPageSettingsReader>(Arg.Any<EnvironmentOptions>()).Returns(reader);
		PageUpdateArgs args = new(SchemaName, ValidBody, DryRun: true) { EnvironmentName = "sandbox" };

		// Act
		PageUpdateResponse response = await _tool.UpdatePage(args);

		// Assert
		response.SavedListSettings.Should().BeNull(because: "a dry run saved nothing");
		reader.DidNotReceiveWithAnyArgs().Read(default);
	}

}
