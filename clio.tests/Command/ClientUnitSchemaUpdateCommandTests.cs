namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using System.IO;
using Clio.Command;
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
	private const string TopUId = "aa000000-0000-0000-0000-0000000000f0";

	// A two-layer schema: base (HierarchyLevel 0) and top (HierarchyLevel 2). Ordered base->top, the LAST wins.
	private static string TwoLayerRowsJson =>
		"{\"success\": true, \"rows\": [" +
		"{\"UId\": \"" + BaseUId + "\", \"Name\": \"UsrHelper\", \"PackageName\": \"Base\", \"HierarchyLevel\": 0}," +
		"{\"UId\": \"" + TopUId + "\", \"Name\": \"UsrHelper\", \"PackageName\": \"Custom\", \"HierarchyLevel\": 2}" +
		"]}";

	// The designer DTO names the package of the loaded layer: the base layer lives in Base, the top layer in Custom.
	private static string GetSchemaJson(string uId, string packageUId = null) {
		string package = packageUId ?? (uId == BaseUId ? BasePackageUId : CustomPackageUId);
		string packageName = package == BasePackageUId ? "Base" : "Custom";
		return "{\"success\": true, \"schema\": {\"uId\": \"" + uId +
			"\", \"name\": \"UsrHelper\", \"body\": \"define('old');\", \"package\": {\"uId\": \"" + package +
			"\", \"name\": \"" + packageName + "\"}}}";
	}

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ILogger _logger;
	private Clio.Command.McpServer.Tools.IPlatformVersionResolverFactory _resolverFactory;
	private ClientUnitSchemaUpdateCommand _command;
	private string _getSchemaRequestBody;
	private string _saveRequestBody;
	private string _saveResponseJson;
	private Queue<string> _byUIdRows;
	private List<string> _byUIdRequestBodies;

	private const string BasePackageUId = "bb000000-0000-0000-0000-0000000000ba";
	private const string CustomPackageUId = "bb000000-0000-0000-0000-0000000000c0";

	private static string PackageRowsJson =>
		"{\"success\": true, \"rows\": [" +
		"{\"UId\": \"" + BaseUId + "\", \"PackageUId\": \"" + BasePackageUId + "\", \"PackageName\": \"Base\"}," +
		"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + CustomPackageUId + "\", \"PackageName\": \"Custom\"}" +
		"]}";

	private static string LayerRowJson(string name = "UsrHelper", string checksum = "c1", string packageUId = CustomPackageUId) =>
		"{\"success\": true, \"rows\": [" + LayerRow(name, checksum, packageUId) + "]}";

	private static string LayerRow(string name, string checksum, string packageUId) =>
		"{\"Name\": \"" + name + "\", \"Checksum\": " + (checksum is null ? "null" : "\"" + checksum + "\"") +
		", \"ModifiedOn\": \"2026-12-01T10:00:00\", \"PackageUId\": \"" + packageUId + "\"}";

	// One schema UId stored in two packages, each row with its own checksum.
	private static string SharedUIdRowsJson(string baseChecksum, string customChecksum) =>
		"{\"success\": true, \"rows\": [" + LayerRow("UsrHelper", baseChecksum, BasePackageUId) + "," +
		LayerRow("UsrHelper", customChecksum, CustomPackageUId) + "]}";

	public override void Setup() {
		base.Setup();
		_getSchemaRequestBody = null;
		_saveRequestBody = null;
		_saveResponseJson = """{"success": true}""";
		_byUIdRows = new Queue<string>([LayerRowJson()]);
		_byUIdRequestBodies = [];
		_getSchemaUIdOverride = null;
		_getSchemaPackageOverride = null;
		_packageRowsJsonOverride = null;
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
		// Registered only so a test can prove the save never reaches for a version probe.
		_resolverFactory = Substitute.For<Clio.Command.McpServer.Tools.IPlatformVersionResolverFactory>();
		containerBuilder.AddSingleton(_resolverFactory);
		containerBuilder.AddSingleton(_applicationClient);
		containerBuilder.AddSingleton(_serviceUrlBuilder);
		containerBuilder.AddSingleton(_logger);
	}

	// Name-aware fake Creatio: routes each POST by URL, capturing the GetSchema/SaveSchema request payloads. A
	// SelectQuery is told apart by its filter: a by-UId row read (layer name / checksum / package) answers from
	// _byUIdRows in order, a by-name read that asks for the owning package answers the package rows, and any other
	// by-name read is the layer enumeration.
	private string _getSchemaUIdOverride;
	private string _getSchemaPackageOverride;
	private string _packageRowsJsonOverride;

	private string Route(string url, string body) {
		if (url == SelectQueryUrl) {
			if (body.Contains("\"byUId\"")) {
				_byUIdRequestBodies.Add(body);
				return _byUIdRows.Count > 1 ? _byUIdRows.Dequeue() : _byUIdRows.Peek();
			}
			if (body.Contains("SysPackage.UId")) {
				return _packageRowsJsonOverride ?? PackageRowsJson;
			}
			return TwoLayerRowsJson;
		}
		if (url == GetSchemaUrl) {
			_getSchemaRequestBody = body;
			return GetSchemaJson(_getSchemaUIdOverride ?? (body.Contains(BaseUId) ? BaseUId : TopUId), _getSchemaPackageOverride);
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

	[Test]
	[Description("update-client-unit-schema knows no platform version during the save, so it never probes one (a "
		+ "stalled version endpoint cannot hold up the confirmation) and skips undocumented-platform-api")]
	public void TryUpdateSchema_ShouldNotProbeTheVersion_AndSkipUndocumentedRequests() {
		// Arrange
		Clio.Command.McpServer.Tools.IOwnedPlatformVersionResolver stalled =
			Substitute.For<Clio.Command.McpServer.Tools.IOwnedPlatformVersionResolver>();
		stalled.ResolveAsync(Arg.Any<System.Threading.CancellationToken>())
			.Returns(new System.Threading.Tasks.TaskCompletionSource<Clio.Command.McpServer.Tools.PlatformVersionResolution>().Task);
		_resolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(stalled);
		const string body = "define(\"UsrHelper\", [\"@creatio-devkit/common\"], function(sdk) {\n"
			+ "async function run(request) {\n"
			+ "  await request.$context.executeRequest({ type: \"crt.SecretRequest\" });\n}\n"
			+ "return { run };\n});";
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = body };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the save completes without a version");
		(response.Warnings ?? []).Should().NotContain(w => w.Contains("undocumented-platform-api"),
			because: "without a known version nothing can be called undocumented");
		_resolverFactory.DidNotReceive().Create(Arg.Any<EnvironmentSettings>());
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

	[Test]
	[Description("AC1: a write whose checksum no longer matches the server is refused with an update-page-shaped conflict and nothing is saved.")]
	public void TryUpdateSchema_ShouldReturnConflict_AndNotSave_WhenChecksumIsStale() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: "server-new")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "agent-old"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a stale checksum means the layer changed after the agent read it");
		response.Conflict.Should().BeTrue(because: "the refusal is a conflict, not a plain error");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the reason code is the one update-page uses for the same situation");
		response.ConflictDetails.ExpectedChecksum.Should().Be("agent-old", because: "the caller's baseline is echoed");
		response.ConflictDetails.ActualChecksum.Should().Be("server-new", because: "the server value is reported");
		response.ConflictDetails.ActualSchemaUId.Should().Be(TopUId, because: "the conflict names the layer it checked");
		_saveRequestBody.Should().BeNull(because: "a conflict must never reach SaveSchema");
	}

	[Test]
	[Description("AC1: a dry-run with a stale checksum reports the same conflict and saves nothing.")]
	public void TryUpdateSchema_ShouldReturnConflict_WhenDryRunChecksumIsStale() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: "server-new")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "agent-old", DryRun = true
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a dry-run must preview the conflict the real write would hit");
		response.Conflict.Should().BeTrue(because: "the dry-run reports the conflict");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the dry-run reports the same reason the real write would");
		response.DryRun.Should().BeTrue(because: "the refusal still says it came from a dry run");
		_saveRequestBody.Should().BeNull(because: "a dry-run never saves");
	}

	[Test]
	[Description("AC3: a checksum that matches the server lets the write through and returns the layer identity and the post-save checksum, which is informational only (the next guarded write re-reads the layer).")]
	public void TryUpdateSchema_ShouldSaveAndReturnNewChecksum_WhenChecksumMatches() {
		// Arrange — first by-UId read is the pre-save check, the second the post-save refresh
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: "c1"), LayerRowJson(checksum: "c2")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "  c1  "
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the trimmed checksum matches the server value");
		_saveRequestBody.Should().NotBeNull(because: "a matching checksum lets the save through");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the checksum was actually compared");
		response.SchemaUId.Should().Be(TopUId, because: "the response names the layer that was written");
		response.NewChecksum.Should().Be("c2", because: "the response reports the checksum read after the save; it is informational, not the baseline for the next write");
		response.ConflictGuarantee.Should().Be(ClientUnitSchemaUpdateResponse.RecheckBeforeSave,
			because: "the response states the checksum was re-read right before the save");
		response.PackageUId.Should().Be(CustomPackageUId, because: "the response names the package that owns the layer");
	}

	[Test]
	[Description("A guarded dry run with a matching checksum loads the layer to learn its package, compares the checksum (conflictCheck=applied), gives no save guarantee and saves nothing.")]
	public void TryUpdateSchema_ShouldApplyCheckWithoutGuarantee_WhenDryRunChecksumMatches() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: "c1")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "c1", DryRun = true
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the checksum matches the server value");
		response.DryRun.Should().BeTrue(because: "the call asked for a dry run");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the dry run compared the checksum");
		response.ConflictGuarantee.Should().BeNull(because: "a dry run guarantees nothing about a later save");
		response.SchemaUId.Should().Be(TopUId, because: "the dry run names the layer it would write");
		_getSchemaRequestBody.Should().NotBeNull(
			because: "a guarded dry run loads the layer, since only the designer DTO names the package the save would write");
		_saveRequestBody.Should().BeNull(because: "a dry run never saves");
	}

	[Test]
	[Description("require-checksum with a checksum that matches the server lets the write through.")]
	public void TryUpdateSchema_ShouldSave_WhenRequireChecksumAndChecksumMatches() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: "c1"), LayerRowJson(checksum: "c2")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "c1", RequireChecksum = true
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a present, matching checksum satisfies require-checksum. Error: {response.Error}");
		response.Conflict.Should().BeFalse(because: "nothing changed on the server");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the checksum was compared");
		response.ConflictGuarantee.Should().Be(ClientUnitSchemaUpdateResponse.RecheckBeforeSave,
			because: "the checksum was re-read right before the save");
		_saveRequestBody.Should().NotBeNull(because: "the guarded write reaches SaveSchema");
	}

	[Test]
	[Description("A target-package-uid whose layer query fails is refused with an error and nothing is loaded or saved.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTargetPackageQueryFails() {
		// Arrange
		_packageRowsJsonOverride = """{"success": false}""";
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetPackageUId = BasePackageUId
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "without the layer list the target layer cannot be resolved");
		response.Success.Should().BeFalse(because: "the refusal is reported as a failure");
		response.Error.Should().NotBeNullOrWhiteSpace(because: "the caller learns why nothing was written");
		_getSchemaRequestBody.Should().BeNull(because: "the refusal happens before the layer is loaded");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("AC2: an explicit target-schema-uid writes that layer even when the name resolves to a different top layer.")]
	public void TryUpdateSchema_ShouldWriteTheTargetLayer_WhenTargetSchemaUIdIsGiven() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetSchemaUId = BaseUId
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the target is a layer of the named schema");
		JObject saved = JObject.Parse(_saveRequestBody);
		saved["uId"]!.ToString().Should().Be(BaseUId,
			because: "the explicit target wins over the top-layer resolution");
		response.SchemaUId.Should().Be(BaseUId, because: "the response names the layer that was written");
	}

	[Test]
	[Description("A target-schema-uid that belongs to another schema is refused before anything is loaded or saved.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTargetSchemaUIdIsAnotherSchema() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(name: "UsrOtherModule")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetSchemaUId = BaseUId
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "writing this body into an unrelated schema would corrupt it");
		response.Error.Should().Contain("UsrOtherModule", because: "the refusal names the schema the UId belongs to");
		_getSchemaRequestBody.Should().BeNull(because: "the refusal happens before the layer is loaded");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("AC2: target-package-uid writes the existing layer of the schema in that package.")]
	public void TryUpdateSchema_ShouldWriteThePackageLayer_WhenTargetPackageUIdIsGiven() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetPackageUId = BasePackageUId.ToUpperInvariant()
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the package holds a layer of the schema");
		JObject.Parse(_saveRequestBody)["uId"]!.ToString().Should().Be(BaseUId,
			because: "the layer owned by the target package is written, matched by GUID value");
	}

	[Test]
	[Description("A target-package-uid that holds no layer of the schema is refused; the write never creates a layer.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTargetPackageHoldsNoLayer() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetPackageUId = "cc000000-0000-0000-0000-000000000001"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the package has no layer to write");
		response.Error.Should().Contain("Custom", because: "the refusal lists the packages that do hold a layer");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[TestCase("not-a-guid", null)]
	[TestCase(null, "not-a-guid")]
	[TestCase("aa000000-0000-0000-0000-0000000000ba", "bb000000-0000-0000-0000-0000000000ba")]
	[Description("Malformed or combined targets are rejected before any request is sent.")]
	public void TryUpdateSchema_ShouldRejectInvalidTargets(string targetSchemaUId, string targetPackageUId) {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');",
			TargetSchemaUId = targetSchemaUId, TargetPackageUId = targetPackageUId
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "an ambiguous or malformed target cannot be written");
		response.Conflict.Should().BeFalse(because: "a bad argument is a caller error, not a conflict");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[Test]
	[Description("require-checksum without a checksum is refused with a checksum-missing conflict before any request is sent.")]
	public void TryUpdateSchema_ShouldReturnChecksumMissingConflict_WhenRequireChecksumHasNoChecksum() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", RequireChecksum = true
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "require-checksum refuses a write it cannot check");
		response.Conflict.Should().BeTrue(because: "the refusal uses the conflict shape");
		response.ConflictDetails.Reason.Should().Be(ClientUnitSchemaConflictReasons.ChecksumMissing,
			because: "the caller passed no checksum");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[Test]
	[Description("require-checksum with a blank server checksum is refused with a checksum-unavailable conflict.")]
	public void TryUpdateSchema_ShouldReturnChecksumUnavailableConflict_WhenServerChecksumIsBlankAndRequired() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: null)]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "c1", RequireChecksum = true
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a blank server checksum cannot prove the layer is unchanged");
		response.ConflictDetails.Reason.Should().Be(ClientUnitSchemaConflictReasons.ChecksumUnavailable,
			because: "the server has no checksum for the layer");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("Without require-checksum a blank server checksum fails open like update-page and reports conflictCheck not-applied.")]
	public void TryUpdateSchema_ShouldSaveWithNotApplied_WhenServerChecksumIsBlank() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: null)]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "c1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a blank checksum is 'unavailable', not proof of an external edit");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
			because: "the caller must learn that the write was not compared");
		_saveRequestBody.Should().NotBeNull(because: "the save went through");
	}

	[Test]
	[Description("AC4: a call without the new arguments sends no by-UId reads and returns none of the new fields.")]
	public void TryUpdateSchema_ShouldBehaveAsBefore_WhenNoGuardArgumentsArePassed() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions { SchemaName = "UsrHelper", Body = "define('new');" };

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the unguarded write works as before");
		_byUIdRequestBodies.Should().BeEmpty(because: "an unguarded write must not pay for checksum reads");
		string json = Newtonsoft.Json.JsonConvert.SerializeObject(response)
			+ System.Text.Json.JsonSerializer.Serialize(response);
		json.Should().NotContain("conflict", because: "no conflict fields appear on an unguarded write")
			.And.NotContain("newChecksum", because: "no checksum is read on an unguarded write")
			.And.NotContain("schemaUId", because: "the response shape stays as before");
	}

	[Test]
	[Description("A braced, upper-case target-schema-uid is normalized to the canonical form before it is used and returned.")]
	public void TryUpdateSchema_ShouldNormalizeTargetSchemaUId() {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetSchemaUId = "{" + BaseUId.ToUpperInvariant() + "}"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a braced GUID names the same layer");
		response.SchemaUId.Should().Be(BaseUId, because: "the returned schemaUId uses the spelling get-client-unit-schema returns");
		_byUIdRequestBodies[0].Should().Contain(BaseUId, because: "the verification filter uses the canonical form");
	}

	[Test]
	[Description("A guarded write is refused when the designer service hands back a different layer than the one resolved and checked.")]
	public void TryUpdateSchema_ShouldRefuse_WhenLoadedLayerDiffersFromTheCheckedOne() {
		// Arrange
		_getSchemaUIdOverride = TopUId;
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetSchemaUId = BaseUId, ExpectedChecksum = "c1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the save would write a layer the check did not guard");
		response.Error.Should().Contain(TopUId, because: "the refusal names the layer the service returned");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("A guarded write whose pre-save checksum read fails is refused as an error, never sent unchecked.")]
	public void TryUpdateSchema_ShouldRefuse_WhenChecksumReadFails() {
		// Arrange
		_byUIdRows = new Queue<string>(["""{"success": false}"""]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "c1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a write the caller asked to guard is never sent unchecked");
		response.Conflict.Should().BeFalse(because: "a failed read says nothing about an external edit");
		response.Error.Should().Contain("Nothing was written", because: "the caller learns the body was not saved");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("A target-schema-uid with no client unit row is refused before anything is loaded or saved.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTargetSchemaUIdIsNotFound() {
		// Arrange
		_byUIdRows = new Queue<string>(["""{"success": true, "rows": []}"""]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetSchemaUId = BaseUId
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a UId with no client unit row cannot be written");
		response.Error.Should().Contain(BaseUId, because: "the refusal names the UId it could not verify");
		_getSchemaRequestBody.Should().BeNull(because: "the refusal happens before the layer is loaded");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("A failed post-save read leaves newChecksum out but keeps the save successful.")]
	public void TryUpdateSchema_ShouldSucceedWithoutNewChecksum_WhenPostSaveReadFails() {
		// Arrange
		_byUIdRows = new Queue<string>([LayerRowJson(checksum: "c1"), """{"success": false}"""]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "c1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the save already succeeded; the refresh is best-effort");
		response.NewChecksum.Should().BeNull(because: "a missing newChecksum tells the caller to re-read before the next write");
		_saveRequestBody.Should().NotBeNull(because: "the save went through");
	}
	[Test]
	[Description("AC2: one schema UId stored in two packages — a write targeting package Base compares the checksum of the Base row, not the Custom row, and saves the Base layer.")]
	public void TryUpdateSchema_ShouldCompareTheTargetPackagesChecksum_WhenTheUIdIsSharedByTwoPackages() {
		// Arrange
		_packageRowsJsonOverride = "{\"success\": true, \"rows\": [" +
			"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + BasePackageUId + "\", \"PackageName\": \"Base\"}," +
			"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + CustomPackageUId + "\", \"PackageName\": \"Custom\"}]}";
		_getSchemaPackageOverride = BasePackageUId;
		_byUIdRows = new Queue<string>([SharedUIdRowsJson(baseChecksum: "base-1", customChecksum: "custom-1")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetPackageUId = BasePackageUId, ExpectedChecksum = "base-1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the Base row's checksum matches the expected one. Error: {response.Error}");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the checksum of the target package's row was compared");
		response.NewChecksum.Should().Be("base-1", because: "the post-save checksum is read from the saved package's row");
		response.PackageUId.Should().Be(BasePackageUId, because: "the response names the package that was written");
		_saveRequestBody.Should().NotBeNull(because: "the guarded write reaches SaveSchema");
	}

	[Test]
	[Description("AC1: one schema UId stored in two packages — a checksum taken from package Custom does not pass the guard of a write to package Base.")]
	public void TryUpdateSchema_ShouldReturnConflict_WhenTheChecksumBelongsToAnotherPackageOfTheSameUId() {
		// Arrange
		_packageRowsJsonOverride = "{\"success\": true, \"rows\": [" +
			"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + BasePackageUId + "\", \"PackageName\": \"Base\"}," +
			"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + CustomPackageUId + "\", \"PackageName\": \"Custom\"}]}";
		_getSchemaPackageOverride = BasePackageUId;
		_byUIdRows = new Queue<string>([SharedUIdRowsJson(baseChecksum: "base-1", customChecksum: "custom-1")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetPackageUId = BasePackageUId, ExpectedChecksum = "custom-1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the Custom row's checksum says nothing about the Base layer");
		response.Conflict.Should().BeTrue(because: "the Base layer's checksum differs from the expected one");
		response.ConflictDetails.ActualChecksum.Should().Be("base-1", because: "the Base row is the one compared");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("AC2: when the designer service loads another package's layer of a shared UId than target-package-uid asks for, the write is refused before the checksum read and the save.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTheDesignerLoadsAnotherPackageThanTheTarget() {
		// Arrange
		_packageRowsJsonOverride = "{\"success\": true, \"rows\": [" +
			"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + BasePackageUId + "\", \"PackageName\": \"Base\"}," +
			"{\"UId\": \"" + TopUId + "\", \"PackageUId\": \"" + CustomPackageUId + "\", \"PackageName\": \"Custom\"}]}";
		_getSchemaPackageOverride = CustomPackageUId;
		_byUIdRows = new Queue<string>([SharedUIdRowsJson(baseChecksum: "base-1", customChecksum: "custom-1")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetPackageUId = BasePackageUId, ExpectedChecksum = "base-1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "saving the loaded DTO would write package Custom instead of Base");
		response.Conflict.Should().BeFalse(because: "this is a targeting failure, not an external edit");
		response.Error.Should().Contain(BasePackageUId, because: "the refusal names the requested package");
		_byUIdRequestBodies.Should().BeEmpty(because: "the refusal happens before the checksum read");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[Test]
	[Description("A checksum-guarded write of a UId stored in two packages, whose loaded layer names no package, is refused: its checksum cannot be matched to the layer being written.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTheSharedUIdsPackageIsUnknown() {
		// Arrange
		_getSchemaPackageOverride = string.Empty;
		_byUIdRows = new Queue<string>([SharedUIdRowsJson(baseChecksum: "base-1", customChecksum: "custom-1")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", ExpectedChecksum = "custom-1"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "either row's checksum could belong to another layer than the one saved");
		response.Error.Should().Contain("more than one package", because: "the refusal says why the check cannot run");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[TestCase(null)]
	[TestCase("custom-1")]
	[Description("AC2: a target-schema-uid stored in two packages does not name one layer, so the write is refused before the designer load and the save, with or without a checksum.")]
	public void TryUpdateSchema_ShouldRefuse_WhenTheTargetSchemaUIdIsSharedByTwoPackages(string checksum) {
		// Arrange
		_byUIdRows = new Queue<string>([SharedUIdRowsJson(baseChecksum: "base-1", customChecksum: "custom-1")]);
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');", TargetSchemaUId = TopUId, ExpectedChecksum = checksum
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the designer would save whichever package's layer it loads");
		response.Conflict.Should().BeFalse(because: "an ambiguous target is a caller error, not an external edit");
		response.Error.Should().Contain("more than one package", because: "the refusal says why the target is ambiguous");
		response.Error.Should().Contain("target-package-uid", because: "the refusal names the selector to use instead");
		_getSchemaRequestBody.Should().BeNull(because: "the refusal happens before the layer is loaded");
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}

	[TestCase("", null, null)]
	[TestCase("   ", null, null)]
	[TestCase(null, "", null)]
	[TestCase(null, " ", null)]
	[TestCase(null, null, "")]
	[TestCase(null, null, "\t")]
	[Description("An explicitly supplied blank checksum or target is refused before any request: it is not treated as omitted, so it can neither disable the check nor send the write to the default layer.")]
	public void TryUpdateSchema_ShouldRefuseBlankGuardArguments(string checksum, string targetSchemaUId, string targetPackageUId) {
		// Arrange
		var options = new ClientUnitSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "define('new');",
			ExpectedChecksum = checksum, TargetSchemaUId = targetSchemaUId, TargetPackageUId = targetPackageUId
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a blank guard argument is a caller error");
		response.Error.Should().Contain("blank", because: "the refusal says the argument was passed blank");
		response.Conflict.Should().BeFalse(because: "a bad argument is a caller error, not a conflict");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
		_saveRequestBody.Should().BeNull(because: "nothing is written");
	}
}
