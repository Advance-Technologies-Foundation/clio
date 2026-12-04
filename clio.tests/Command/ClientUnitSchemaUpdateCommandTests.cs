namespace Clio.Tests.Command;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

/// <summary>
/// Command-level tests for <see cref="ClientUnitSchemaUpdateCommand"/> exercising the real
/// resolve -> load -> set-body -> save orchestration (not a Fake that overrides TryUpdateSchema). The point is
/// the deterministic top-layer write fix: a multi-layer client-unit schema must resolve to, load, and SAVE the
/// TOP (most-derived) layer's UId — a regression to a DB-order-dependent single-row pick would corrupt a base
/// layer with top-layer content and pass every Fake-based test.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
internal class ClientUnitSchemaUpdateCommandTests : BaseCommandTests<ClientUnitSchemaUpdateOptions> {

	private const string TestBase = "http://test";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = TestBase + "/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = TestBase + "/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";

	private const string BaseUId = "aa000000-0000-0000-0000-0000000000ba";
	private const string TopUId = "aa000000-0000-0000-0000-0000000000t0";

	// A two-layer schema: base (HierarchyLevel 0) and top (HierarchyLevel 2). Ordered base->top, the LAST wins.
	private static string TwoLayerRowsJson =>
		"{\"success\": true, \"rows\": [" +
		"{\"UId\": \"" + BaseUId + "\", \"Name\": \"UsrHelper\", \"PackageName\": \"Base\", \"HierarchyLevel\": 0}," +
		"{\"UId\": \"" + TopUId + "\", \"Name\": \"UsrHelper\", \"PackageName\": \"Custom\", \"HierarchyLevel\": 2}" +
		"]}";

	private static string GetSchemaJson(string uId) =>
		"{\"success\": true, \"schema\": {\"uId\": \"" + uId +
		"\", \"name\": \"UsrHelper\", \"body\": \"define('old');\", \"package\": {\"name\": \"Custom\"}}}";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ILogger _logger;
	private IPlatformVersionResolverFactory _resolverFactory;
	private IDocumentedRequestCatalog _documentedRequests;
	private ClientUnitSchemaUpdateCommand _command;
	private string _getSchemaRequestBody;
	private string _saveRequestBody;
	private string _saveResponseJson;

	public override void Setup() {
		base.Setup();
		_getSchemaRequestBody = null;
		_saveRequestBody = null;
		_saveResponseJson = """{"success": true}""";
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		_applicationClient.ExecutePostRequest(default, default).ReturnsForAnyArgs(ci => Route(
			ci.ArgAt<string>(0), ci.ArgAt<string>(1)));
		_command = Container.GetRequiredService<ClientUnitSchemaUpdateCommand>();
	}

	public override void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_serviceUrlBuilder.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_logger = Substitute.For<ILogger>();
		// No reachable environment by default: the version falls back to latest and undocumented-platform-api is skipped.
		_resolverFactory = Substitute.For<IPlatformVersionResolverFactory>();
		_documentedRequests = Substitute.For<IDocumentedRequestCatalog>();
		containerBuilder.AddSingleton(_applicationClient);
		containerBuilder.AddSingleton(_serviceUrlBuilder);
		containerBuilder.AddSingleton(_logger);
		containerBuilder.AddSingleton(_resolverFactory);
		containerBuilder.AddSingleton(_documentedRequests);
	}

	// Name-aware fake Creatio: routes each POST by URL, capturing the GetSchema/SaveSchema request payloads.
	private string Route(string url, string body) {
		if (url == SelectQueryUrl) {
			return TwoLayerRowsJson;
		}
		if (url == GetSchemaUrl) {
			_getSchemaRequestBody = body;
			return GetSchemaJson(TopUId);
		}
		if (url == SaveSchemaUrl) {
			_saveRequestBody = body;
			return _saveResponseJson;
		}
		return """{"success": false}""";
	}

	[Test]
	[Description("TryUpdateSchema resolves a multi-layer schema to the top layer and loads + saves that same top-layer UId, so a base layer is never overwritten with top-layer content.")]
	public void TryUpdateSchema_ShouldResolveLoadAndSave_TheTopLayerUId_ForMultiLayerSchema() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = "define('new');" };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert — the load targeted the resolved TOP layer, not the base
		result.Should().BeTrue(because: "a resolvable multi-layer schema updates successfully");
		_getSchemaRequestBody.Should().Contain(TopUId,
			because: "the load must target the deterministic top layer");
		_getSchemaRequestBody.Should().NotContain(BaseUId,
			because: "loading the base layer is exactly the corruption this resolution prevents");

		// Assert — the save wrote the new body back to that same top layer
		_saveRequestBody.Should().NotBeNull(because: "a non-dry-run update must call SaveSchema");
		JObject saved = JObject.Parse(_saveRequestBody);
		saved["uId"]!.ToString().Should().Be(TopUId,
			because: "the save target is the same top-layer UId that was resolved and loaded");
		saved["body"]!.ToString().Should().Be("define('new');",
			because: "the new body is written onto the loaded top-layer schema");
	}

	[Test]
	[Description("TryUpdateSchema in dry-run resolves the schema but never calls SaveSchema.")]
	public void TryUpdateSchema_ShouldNotSave_WhenDryRun() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = "define('new');", DryRun = true };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a dry-run resolves and validates without saving");
		response.DryRun.Should().BeTrue(because: "the response records the dry-run mode");
		_saveRequestBody.Should().BeNull(because: "dry-run must not reach SaveSchema");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A client-module body is linted on save, and its code-quality findings come back as warnings that do not block the save.")]
	public void TryUpdateSchema_ShouldReturnModuleLintWarnings_WhenBodyIsAClientModule(bool dryRun) {
		// Arrange
		string body = McpServer.PageBodyAstLinterQualityTests.Fixture("UsrDemoV3App_ReturnNoteFormPageModule.js", "PageLintV3");
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = body, DryRun = dryRun };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a code-quality finding is a warning and never blocks the save");
		response.Warnings.Should().ContainSingle(w => w.Contains("numeric-comparison-type"),
			because: "the module's bare `comparisonType: 3` is reported the way validate-page reports it");
		(_saveRequestBody is not null).Should().Be(!dryRun, because: "the lint changes nothing about whether the body is saved");
	}

	[TestCase("8.3.4", VersionResolutionSource.Environment, true, true,
		TestName = "version resolved and its list cached: the undocumented request is reported")]
	[TestCase("8.3.4", VersionResolutionSource.Environment, false, false,
		TestName = "version resolved, list not cached: the rule is skipped")]
	[TestCase("latest", VersionResolutionSource.LatestFallback, true, false,
		TestName = "version not resolved: another version's list is not used")]
	[Description("AC-5: a module save warns on a crt request the target version does not document, when that version's "
		+ "request list is in the local cache, as validate-page does")]
	public void TryUpdateSchema_ShouldWarnOnUndocumentedRequest_WhenTheTargetVersionListIsCached(
		string resolvedVersion, VersionResolutionSource source, bool cached, bool expectWarning) {
		// Arrange
		IOwnedPlatformVersionResolver resolver = Substitute.For<IOwnedPlatformVersionResolver>();
		resolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(new PlatformVersionResolution(resolvedVersion, source));
		_resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(resolver);
		_documentedRequests.LoadCachedAsync("8.3.4", Arg.Any<CancellationToken>()).Returns(cached
			? new DocumentedRequestList(new System.Collections.Generic.HashSet<string> {"crt.OpenPageRequest"}, null)
			: new DocumentedRequestList(null, "not cached in this test"));
		_documentedRequests.LoadCachedAsync(ComponentRegistryClient.LatestVersion, Arg.Any<CancellationToken>())
			.Returns(new DocumentedRequestList(new System.Collections.Generic.HashSet<string> {"crt.OpenPageRequest"}, null));
		const string body = "define(\"UsrHelper\", [\"@creatio-devkit/common\"], function(sdk) {\n"
			+ "async function run(request) {\n"
			+ "  await request.$context.executeRequest({ type: \"crt.SecretRequest\" });\n"
			+ "  await request.$context.executeRequest({ type: \"crt.OpenPageRequest\" });\n}\n"
			+ "return { run };\n});";
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = body };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "an advisory finding never blocks the save");
		string[] undocumented = (response.Warnings ?? []).Where(w => w.Contains(PageBodyAstLinter.RuleUndocumentedPlatformApi)).ToArray();
		if (expectWarning) {
			undocumented.Should().ContainSingle(because: "the target version's cached list does not document crt.SecretRequest")
				.Which.Should().Contain("crt.SecretRequest", because: "the warning names the undocumented request");
		} else {
			undocumented.Should().BeEmpty(because: "without the target version's list nothing can be called undocumented");
		}
		_documentedRequests.DidNotReceive().LoadCachedAsync(ComponentRegistryClient.LatestVersion, Arg.Any<CancellationToken>());
	}

	[Test]
	[Description("A version probe that throws leaves undocumented-platform-api skipped and does not fail the save")]
	public void TryUpdateSchema_ShouldSave_WhenTheVersionProbeFails() {
		// Arrange
		_resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_ => throw new InvalidOperationException("unreachable"));
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = "define('new');" };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the lint is advisory, so a failed probe never fails the save");
		response.Error.Should().BeNull(because: "the probe failure is not an error of the save");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("The MCP response (System.Text.Json) carries `warnings` only when there are findings.")]
	public void ClientUnitSchemaUpdateResponse_ShouldSerializeWarnings_OnlyWhenPresent(bool withWarnings) {
		// Arrange
		var response = new ClientUnitSchemaUpdateResponse {
			Success = true, SchemaName = "UsrHelper", Warnings = withWarnings ? ["numeric-comparison-type: line 20"] : null
		};

		// Act
		string json = System.Text.Json.JsonSerializer.Serialize(response);

		// Assert
		json.Contains("\"warnings\"").Should().Be(withWarnings, because: "the key is omitted when there is nothing to report");
	}

	[TestCase("define('new');")]
	[TestCase("define(\"UsrHelper\", [], function() { return { save: function() { return 1; } }; });")]
	[TestCase("Terrasoft.configuration.Structures.UsrHelper = {};")]
	[TestCase("define(\"UsrX_FormPage\", [], function() { return { viewConfigDiff: [], handlers: [], converters: {}, validators: {} }; });")]
	[Description("A body that is not a client module, or a module that breaks no rule, gets no warnings.")]
	public void TryUpdateSchema_ShouldReturnNoWarnings_WhenBodyHasNoModuleFindings(string body) {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = body };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema resolves and the body is saved");
		response.Warnings.Should().BeNull(because: "the warnings key is omitted when there is nothing to report");
	}

	[Test]
	[Description("TryUpdateSchema reads the body from --body-file, which takes precedence over --body.")]
	public void TryUpdateSchema_ShouldPreferBodyFile_OverInlineBody() {
		// Arrange — a real temp file (the command reads it via System.IO.File)
		string bodyFile = Path.Combine(Path.GetTempPath(), $"cus-update-{Guid.NewGuid():N}.js");
		File.WriteAllText(bodyFile, "define('from-file');");
		try {
			var options = new ClientUnitSchemaUpdateOptions {
				SchemaName = "UsrHelper", Body = "define('inline');", BodyFile = bodyFile
			};

			// Act
			bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

			// Assert
			result.Should().BeTrue(because: "the schema resolves and the file body is saved");
			JObject saved = JObject.Parse(_saveRequestBody);
			saved["body"]!.ToString().Should().Be("define('from-file');",
				because: "body-file content takes precedence over the inline --body");
		}
		finally {
			File.Delete(bodyFile);
		}
	}

	[Test]
	[Description("TryUpdateSchema propagates a resolution failure and never loads or saves when the schema does not exist.")]
	public void TryUpdateSchema_ShouldFail_WhenSchemaNotFound() {
		// Arrange — SelectQuery returns no rows
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrMissing", Body = "define('new');" };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "an unresolvable schema cannot be updated");
		response.Error.Should().Contain("UsrMissing", because: "the failure names the schema that could not be resolved");
		_saveRequestBody.Should().BeNull(because: "a resolution failure must short-circuit before any save");
	}

	[Test]
	[Description("TryUpdateSchema surfaces a SaveSchema failure reason instead of reporting success.")]
	public void TryUpdateSchema_ShouldFail_WhenSaveReportsError() {
		// Arrange — SaveSchema reports a failure with a reason
		_saveResponseJson = """{"success": false, "errorInfo": {"message": "package is locked"}}""";
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = "define('new');" };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a save failure must not be reported as success");
		response.Error.Should().Contain("package is locked",
			because: "the designer service's own save-failure reason is carried to the caller");
	}
}
