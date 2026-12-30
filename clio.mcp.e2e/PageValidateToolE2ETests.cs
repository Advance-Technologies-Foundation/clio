using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the validate-page MCP tool.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(PageValidateTool.ToolName)]
[NonParallelizable]
public sealed class PageValidateToolE2ETests : McpContractFixtureBase {

	private const string ToolName = PageValidateTool.ToolName;

	private const string ValidPageBody =
		"define(\"TestPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	[TestCase(false)]
	[TestCase(true)]
	[Description("The real MCP transport warns about factory declarations and rejects section calls to helpers Designer removes")]
	[AllureTag(ToolName)]
	[AllureName("validate-page detects Designer-discarded factory code")]
	[AllureDescription("Unused factory helpers produce a warning; calling one from a preserved handler produces a blocking error with client-module repair advice.")]
	public async Task PageValidateTool_ShouldReportDesignerLoss_WhenFactoryContainsHelper(bool callHelper) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = ValidPageBody.Replace("{ return {", "{ function helper() { return 1; } return {");
		if (callHelper) {
			body = body.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
				"/**SCHEMA_HANDLERS*/[{request:'usr.ProbeRequest',handler:()=>helper()}]/**SCHEMA_HANDLERS*/");
		}
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate factory helper through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify validity reflects whether a section depends on discarded code", () =>
			response.Valid.Should().Be(!callHelper, because: "unused statements warn, while unsafe section calls block"));
		AllureApi.Step("Verify the factory statement warning reaches the client", () =>
			response.Validation.Warnings.Should().Contain(w => w.Contains("designer-unsafe-factory-statement"),
				because: "factory declarations must no longer pass silently"));
		if (callHelper) {
			AllureApi.Step("Verify the actionable section-call error", () =>
				response.Validation.Errors.Should().Contain(e => e.Contains("designer-unsafe-section-call")
					&& e.Contains("SCHEMA_DEPS") && e.Contains("shared-client-logic"),
					because: "the repair must direct callers to code that survives Designer saves"));
		}
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("ENG-107305: the real MCP transport warns, without blocking, about a grid that binds selectionState without _selectionOptions, and stays silent when the write-back is there")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns about a grid selection that is never written back")]
	[AllureDescription("An inserted DataGrid with selectionState and no _selectionOptions carries the grid-selection-without-write-back warning and still validates; the same grid with _selectionOptions.attribute carries none.")]
	public async Task PageValidateTool_ShouldWarnOnGridSelectionWithoutWriteBack(bool hasWriteBack) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string writeBack = hasWriteBack ? ",\"_selectionOptions\":{\"attribute\":\"UsrProbeList_SelectionState\"}" : string.Empty;
		string body = ValidPageBody.Replace("/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrProbeList\",\"parentName\":\"MainContainer\","
			+ "\"propertyName\":\"items\",\"index\":0,\"values\":{\"type\":\"crt.DataGrid\","
			+ $"\"selectionState\":\"$UsrProbeList_SelectionState\"{writeBack}}}}}]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a grid selection through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the warning appears only when the write-back is missing", () => {
			bool warned = (response.Validation.Warnings ?? [])
				.Any(w => w.Contains("grid-selection-without-write-back") && w.Contains("UsrProbeList"));
			warned.Should().Be(!hasWriteBack,
				because: "a grid without _selectionOptions never writes the selection back, while one with it does");
		});
		AllureApi.Step("Verify no grid-selection error blocks validation", () =>
			(response.Validation.Errors ?? []).Should().NotContain(e => e.Contains("grid-selection"),
				because: "the rule is a warning and never rejects the body"));
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("ENG-110748: the real MCP transport rejects a metric whose in filter carries rightExpressions as a keyed map, and accepts the array shape")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects an in filter without an array of values")]
	[AllureDescription("An inserted crt.IndicatorWidget whose in filter has rightExpressions as an object fails with an error naming the leaf; the same filter with an array passes the check.")]
	public async Task PageValidateTool_ShouldRejectInFilter_WhenRightExpressionsIsNotAnArray(bool isArray) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		const string critical = "{\"expressionType\":2,\"parameter\":{\"dataValueType\":10,\"value\":\"ae6c95b8-0000-0000-0000-000000000001\"}}";
		string rightExpressions = isArray ? $"[{critical}]" : $"{{\"c1\":{critical}}}";
		string body = ValidPageBody.Replace("/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"OpenCritical\",\"values\":{\"type\":\"crt.IndicatorWidget\","
			+ "\"config\":{\"data\":{\"providing\":{\"schemaName\":\"Case\",\"filters\":{\"filter\":{\"filterType\":6,"
			+ "\"logicalOperation\":0,\"rootSchemaName\":\"Case\",\"items\":{\"PriorityIsCritical\":{\"filterType\":4,"
			+ "\"comparisonType\":3,\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"Priority\"},"
			+ $"\"rightExpressions\":{rightExpressions}}}}}}}}}}}}}}}}}}}]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate an indicator in filter through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify only the keyed map is rejected, at the leaf's path", () =>
			(response.Validation.Errors ?? []).Any(e => e.Contains(
				"filters.filter.items.PriorityIsCritical: an in filter (filterType 4) needs 'rightExpressions' as a non-empty array"))
				.Should().Be(!isArray, because: "a keyed map makes the metric show 0, while an array is the shape the server builds"));
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("ENG-110748: the real MCP transport checks a list's predefined filter like a widget filter: a keyed rightExpressions is rejected, an array passes")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a list predefined in filter without an array of values")]
	[AllureDescription("A viewModelConfigDiff merge that sets Grid_PredefinedFilter to a filter group whose in filter has rightExpressions as an object fails with an error naming the leaf; the array shape passes the check.")]
	public async Task PageValidateTool_ShouldRejectInFilter_InAListPredefinedFilter(bool isArray) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		const string critical = "{\"expressionType\":2,\"parameter\":{\"dataValueType\":10,\"value\":\"ae6c95b8-0000-0000-0000-000000000001\"}}";
		string rightExpressions = isArray ? $"[{critical}]" : $"{{\"c1\":{critical}}}";
		string body = ValidPageBody.Replace("/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{"
			+ "\"Grid_PredefinedFilter\":{\"value\":{\"filterType\":6,\"logicalOperation\":0,\"rootSchemaName\":\"Case\","
			+ "\"items\":{\"PriorityIsCritical\":{\"filterType\":4,\"comparisonType\":3,"
			+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"Priority\"},"
			+ $"\"rightExpressions\":{rightExpressions}}}}}}}}}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a list predefined filter through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify only the keyed map is rejected, at the leaf's path", () =>
			(response.Validation.Errors ?? []).Any(e => e.Contains(
				"Grid_PredefinedFilter.value.items.PriorityIsCritical: an in filter (filterType 4) needs 'rightExpressions' as a non-empty array"))
				.Should().Be(!isArray, because: "the list sends the filter to the server as is, and the server cannot build a keyed map"));
	}

	[Test]
	[Description("ENG-110748: a model-diff merge that changes one value of an inherited filter passes over the real MCP transport")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts a merge that changes part of an inherited filter")]
	[AllureDescription("A viewModelConfigDiff merge whose aggregationConfig.filter names only a leaf's new rightExpression passes, because the page merges it deep over the filter it inherits.")]
	public async Task PageValidateTool_ShouldAcceptAMerge_ThatChangesPartOfAnInheritedFilter() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = ValidPageBody.Replace("/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{"
			+ "\"OpenCases\":{\"modelConfig\":{\"aggregationConfig\":{\"filter\":{\"items\":{\"PriorityIsCritical\":{"
			+ "\"rightExpression\":{\"expressionType\":2,\"parameter\":{\"dataValueType\":10,\"value\":\"ae6c95b8-0000-0000-0000-000000000001\"}}"
			+ "}}}}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a partial filter merge through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the partial filter is accepted", () => {
			body.Should().Contain("PriorityIsCritical", because: "the filter must really be in the validated body");
			(response.Validation.Errors ?? []).Should().NotContain(error => error.Contains("PriorityIsCritical"),
				because: "refusing a partial merge would block a page that works");
		});
	}

	[Test]
	[Description("A page that calls an imported client module from its handler remains valid through real MCP")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts Designer-safe module helpers")]
	[AllureDescription("AMD dependency and argument markers preserve the module while the handler calls its exported helper.")]
	public async Task PageValidateTool_ShouldAcceptModuleHelper_WhenDeclaredAsDependency() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = ValidPageBody.Replace("/**SCHEMA_DEPS*/[]", "/**SCHEMA_DEPS*/[\"UsrLogic\"]")
			.Replace("/**SCHEMA_ARGS*/()", "/**SCHEMA_ARGS*/(Logic)")
			.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
				"/**SCHEMA_HANDLERS*/[{request:'usr.ProbeRequest',handler:()=>Logic.helper()}]/**SCHEMA_HANDLERS*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate imported helper through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the module pattern is accepted", () =>
			response.Valid.Should().BeTrue(because: "dependency arguments survive Designer saves; errors: "
				+ string.Join("; ", response.Validation.Errors ?? [])));
		AllureApi.Step("Verify no Designer-loss warning is emitted", () =>
			(response.Validation.Warnings ?? []).Should().NotContain(w => w.Contains("designer-unsafe"),
				because: "the factory contains only the returned schema"));
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("The real MCP transport warns when a handler dispatches through HandlerChainService.instance.process without scopes, and stays silent when scopes are passed")]
	[AllureTag(ToolName)]
	[AllureName("validate-page flags HandlerChainService.instance.process without scopes")]
	[AllureDescription("A handler forwards a page request through sdk.HandlerChainService.instance.process with and without scopes; only the scope-less call carries the handler-process-without-scopes warning, and neither blocks validation.")]
	public async Task PageValidateTool_ShouldWarnOnProcessWithoutScopes_OnlyWhenScopesAreMissing(bool passScopes) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string scopes = passScopes ? ", scopes: [...request.scopes]" : string.Empty;
		string body = ValidPageBody.Replace("/**SCHEMA_DEPS*/[]", "/**SCHEMA_DEPS*/[\"@creatio-devkit/common\"]")
			.Replace("/**SCHEMA_ARGS*/()", "/**SCHEMA_ARGS*/(sdk)")
			.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
				"/**SCHEMA_HANDLERS*/[{request:'usr.ProbeRequest',handler:async (request, next)=>{ "
				+ $"await sdk.HandlerChainService.instance.process({{ type: 'usr.TargetRequest', $context: request.$context{scopes} }}); "
				+ "return next?.handle(request); }}]/**SCHEMA_HANDLERS*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate process dispatch through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the warning does not block validation", () =>
			response.Valid.Should().BeTrue(because: "the scope rule is a warning; errors: "
				+ string.Join("; ", response.Validation.Errors ?? [])));
		AllureApi.Step("Verify the scope warning appears only without scopes", () => {
			bool warned = (response.Validation.Warnings ?? []).Any(w => w.Contains("handler-process-without-scopes"));
			warned.Should().Be(!passScopes,
				because: "a process call without scopes skips the page's own handlers silently, while one with scopes reaches them");
		});
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("The real MCP transport carries code-quality warnings (a log-only catch block) without blocking validation, and stays silent when the catch block handles the error")]
	[AllureTag(ToolName)]
	[AllureName("validate-page reports code-quality warnings without blocking")]
	[AllureDescription("A handler whose catch block only calls console.error carries the catch-log-only warning and still validates; the same handler that stops after logging carries none.")]
	public async Task PageValidateTool_ShouldWarnOnLogOnlyCatch_WithoutBlocking(bool handlesError) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string handling = handlesError ? " return;" : string.Empty;
		string body = ValidPageBody.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{request:'usr.ProbeRequest',handler:async (request, next)=>{ "
			+ $"try {{ await request.$context.save(); }} catch (e) {{ console.error(e);{handling} }} "
			+ "return next?.handle(request); }}]/**SCHEMA_HANDLERS*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a log-only catch block through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the warning does not block validation", () =>
			response.Valid.Should().BeTrue(because: "code-quality rules are warnings; errors: "
				+ string.Join("; ", response.Validation.Errors ?? [])));
		AllureApi.Step("Verify the catch-log-only warning appears only when the catch block just logs", () => {
			bool warned = (response.Validation.Warnings ?? []).Any(w => w.Contains(PageBodyAstLinter.RuleCatchLogOnly));
			warned.Should().Be(!handlesError,
				because: "a catch block that only logs swallows the error, while one that stops the action handles it");
		});
	}

	[TestCase(1500)]
	[TestCase(0)]
	[Description("ENG-108577: the real MCP transport warns, without blocking, about a fixed wait before a data read, and stays silent for a zero-delay yield")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns about a fixed wait before a read")]
	[AllureDescription("A handler that sleeps a constant delay and then loads data carries the fixed-wait-before-read warning and still validates; the same handler with a 0 ms yield carries none.")]
	public async Task PageValidateTool_ShouldWarnOnFixedWaitBeforeRead_WithoutBlocking(int delayMs) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = ValidPageBody.Replace("/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{request:'crt.HandleViewModelInitRequest',handler:async (request, next)=>{ "
			+ $"await new Promise((resolve) => setTimeout(resolve, {delayMs})); await request.$context.loadData(); "
			+ "return next?.handle(request); }}]/**SCHEMA_HANDLERS*/");
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a fixed wait before a read through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the warning does not block validation", () =>
			response.Valid.Should().BeTrue(because: "the ported runtime rules are warnings; errors: "
				+ string.Join("; ", response.Validation.Errors ?? [])));
		AllureApi.Step("Verify the fixed-wait-before-read warning appears only for a real delay", () => {
			bool warned = (response.Validation.Warnings ?? []).Any(w => w.Contains(PageBodyAstLinter.RuleFixedWaitBeforeRead));
			warned.Should().Be(delayMs > 0,
				because: "a constant sleep before a read guesses how long the data takes, while a 0 ms timeout only yields");
		});
		AllureApi.Step("Verify a rule that could not run is named with its reason", () =>
			(response.Skipped ?? []).Should().OnlyContain(
				s => s.Rule == PageBodyAstLinter.RuleUndocumentedPlatformApi && !string.IsNullOrWhiteSpace(s.Reason),
				because: "only the documented-request rule depends on the local request cache, and a skip always says why"));
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("The real MCP transport validates a client-module body (define() without page markers) with the code-quality lint only, and says so in the first warning")]
	[AllureTag(ToolName)]
	[AllureName("validate-page lints a client module body")]
	[AllureDescription("A module whose function has a log-only catch block validates with the client-module note and the catch-log-only warning; the same module that handles the error carries only the note.")]
	public async Task PageValidateTool_ShouldLintClientModule_WhenBodyIsAModule(bool logOnlyCatch) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string handling = logOnlyCatch ? "console.error(e);" : "throw e;";
		string body = "define(\"UsrProbeModule\", [\"@creatio-devkit/common\"], function(sdk) { "
			+ $"async function save($context) {{ try {{ await $context.save(); }} catch (e) {{ {handling} }} }} "
			+ "return { save: save }; });";
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a client module body through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the module validates and is reported as a module", () => {
			response.Valid.Should().BeTrue(because: "code-quality findings are warnings and a module needs no page markers; errors: "
				+ string.Join("; ", response.Validation.Errors ?? []));
			response.Validation.Warnings.Should().NotBeNullOrEmpty(because: "a module result always carries the client-module note");
			response.Validation.Warnings[0].Should().Be(PageValidateTool.ClientModuleNote,
				because: "the caller must be able to tell a module result from a page result");
		});
		AllureApi.Step("Verify the catch-log-only warning appears only for the log-only catch", () =>
			response.Validation.Warnings.Any(w => w.Contains(PageBodyAstLinter.RuleCatchLogOnly)).Should().Be(logOnlyCatch,
				because: "the module lint reports a catch block that only logs and stays silent on one that rethrows"));
	}

	[Test]
	[Description("A page body that lost its page-schema markers is not taken for a client module over the real MCP transport: it fails on the markers")]
	[AllureTag(ToolName)]
	[AllureName("validate-page reports a page that lost its markers")]
	[AllureDescription("A define whose factory returns page sections but carries no SCHEMA_ markers is validated as a page and rejected.")]
	public async Task PageValidateTool_ShouldRejectPageWithoutMarkers_InsteadOfLintingItAsAModule() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = "define(\"TestPage\", [], function() { return { viewConfigDiff: [], viewModelConfigDiff: [], "
			+ "modelConfigDiff: [], handlers: [], converters: {}, validators: {} }; });";
		// Act
		PageValidateResponse response = await AllureApi.Step("Validate a marker-less page body through stdio MCP",
			async () => await CallAsync(context.Session, context.CancellationTokenSource.Token, body));
		// Assert
		AllureApi.Step("Verify the missing markers are reported", () => {
			response.Valid.Should().BeFalse(because: "a page body without its SCHEMA_ markers cannot be saved");
			response.Validation.MarkersOk.Should().BeFalse(because: "the page path reports the lost markers");
		});
	}

	[Test]
	[Description("Advertises validate-page MCP tool in the server tool list so callers can discover and invoke it.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page tool is advertised by the MCP server")]
	[AllureDescription("Verifies that validate-page appears in the MCP server tool manifest.")]
	public async Task PageValidateTool_Should_Be_Listed_By_MCP_Server() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IList<McpClientTool> tools = await context.Session.ListToolsAsync(context.CancellationTokenSource.Token);

		// Assert
		tools.Select(t => t.Name).Should().Contain(ToolName,
			because: "validate-page must be advertised so MCP clients can discover the client-side validation tool");
	}

	private static string WebBodyWithModel(string modelConfig) =>
		"define(\"UsrPdsRepro_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{ \"attributes\": { \"UsrName\": { \"modelConfig\": { \"path\": \"PDS.UsrName\" } } } }/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
		"modelConfig: /**SCHEMA_MODEL_CONFIG*/" + modelConfig + "/**SCHEMA_MODEL_CONFIG*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	[Test]
	[Description("ENG-102161: validate-page has no environment, so a binding the body leaves undeclared passes with a warning that the data-source check did not run; a body that declares its sources gets no such warning.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns instead of rejecting an undeclared data-source binding")]
	[AllureDescription("Sends two web bodies binding PDS.UsrName through the real MCP server: one whose own SCHEMA_MODEL_CONFIG declares PDS (no warning) and one that does not (valid, with a 'were not checked' warning naming PDS).")]
	public async Task PageValidateTool_Should_Warn_When_DataSource_Binding_Cannot_Be_Checked() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string declaring = WebBodyWithModel("""{ "dataSources": { "PDS": { "type": "crt.EntityDataSource" } }, "primaryDataSourceName": "PDS" }""");
		string notDeclaring = WebBodyWithModel("""{ "dataSources": { "OtherDS": { "type": "crt.EntityDataSource" } } }""");

		// Act
		PageValidateResponse declaringResponse = await CallAsync(context.Session, context.CancellationTokenSource.Token, declaring);
		PageValidateResponse notDeclaringResponse = await CallAsync(context.Session, context.CancellationTokenSource.Token, notDeclaring);

		// Assert
		declaringResponse.Valid.Should().BeTrue(because: "the body declares the data source it binds");
		(declaringResponse.Validation?.Warnings ?? []).Should().NotContain(w => w.Contains("were not checked"),
			because: "nothing needed the inherited config, so the check ran completely");
		notDeclaringResponse.Valid.Should().BeTrue(because: "validate-page cannot read the inherited config, so it must not reject");
		notDeclaringResponse.Validation!.Warnings.Should().Contain(
			w => w.Contains("PDS") && w.Contains("were not checked") && w.Contains("no inherited modelConfig is available"),
			because: "a green validate-page must not be read as proof that PDS is declared");
	}

	[Test]
	[Description("Returns valid: true when the page body is structurally correct.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts a well-formed page body")]
	[AllureDescription("Sends a valid Freedom UI page body through the real MCP server and verifies that validation passes.")]
	public async Task PageValidateTool_Should_Accept_Valid_Page_Body() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			ValidPageBody);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a well-formed page body with all required markers should pass client-side validation");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.MarkersOk.Should().BeTrue(
			because: "all required schema markers are present in the valid body");
		response.Validation.ContentOk.Should().BeTrue(
			because: "all marker sections contain valid structured content");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "a valid body should produce no validation errors");
	}

	[Test]
	[Description("Reads and validates a well-formed page body from body-file through the real MCP server.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts body-file")]
	[AllureDescription("Writes a valid page body to a temporary file, calls validate-page with body-file only, and verifies the file-based handoff succeeds over stdio MCP.")]
	public async Task PageValidateTool_ShouldAcceptBodyFile_WhenFileContainsValidBody() {
		// Arrange
		string bodyFile = AllureApi.Step(
			"Create an absolute local body-file path",
			() => Path.Combine(CreateFixtureDirectory("validate-page-body-file"), "body.js"));
		await AllureApi.Step("Write a valid page body", async () =>
			await File.WriteAllTextAsync(bodyFile, ValidPageBody));
		await using var context = await AllureApi.Step(
			"Start a real stdio MCP session",
			() => Task.FromResult(Arrange(TimeSpan.FromMinutes(3))));

		// Act
		CallToolResult callResult = await AllureApi.Step(
			"Call validate-page with body-file only",
			async () => await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> { ["body-file"] = bodyFile }
				},
				context.CancellationTokenSource.Token));
		PageValidateResponse response = EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(callResult);

		// Assert
		AllureApi.Step("Assert the call returned a normal result", () => callResult.IsError.Should().NotBeTrue(
			because: "a readable body-file should return a structured validation result, not a protocol error"));
		AllureApi.Step("Assert the file body is valid", () => response.Valid.Should().BeTrue(
			because: "the same well-formed body must validate whether supplied inline or by file path"));
		AllureApi.Step("Assert validation has no errors", () => response.Validation.Errors.Should().BeNullOrEmpty(
			because: "the file-based input contains a valid page body"));
	}

	[Test]
	[Description("Returns an actionable structured failure when body-file does not exist.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page reports a missing body-file")]
	[AllureDescription("Dispatches validate-page through clio-run with a nonexistent body-file and verifies the MCP response classifies the failure while all validation flags remain false.")]
	public async Task PageValidateTool_ShouldReportMissingFile_WhenBodyFileDoesNotExist() {
		// Arrange
		string bodyFile = AllureApi.Step(
			"Create an absolute missing body-file path",
			() => Path.Combine(CreateFixtureDirectory("validate-page-missing-file"), "missing-body.js"));
		await using var context = await AllureApi.Step(
			"Start a real stdio MCP session",
			() => Task.FromResult(Arrange(TimeSpan.FromMinutes(3))));

		// Act
		CallToolResult callResult = await AllureApi.Step(
			"Call validate-page through clio-run with a missing body-file",
			async () => await context.Session.CallToolAsync(
				ClioRunTool.ToolName,
				new Dictionary<string, object?> {
					["command"] = ToolName,
					["args"] = new Dictionary<string, object?> { ["body-file"] = bodyFile }
				},
				context.CancellationTokenSource.Token));
		PageValidateResponse response = EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(callResult);

		// Assert
		AllureApi.Step("Assert the input failure stayed structured", () => callResult.IsError.Should().NotBeTrue(
			because: "an input failure should remain a structured validation result"));
		AllureApi.Step("Assert the missing file is invalid", () => response.Valid.Should().BeFalse(
			because: "a missing file cannot provide a page body"));
		AllureApi.Step("Assert markers were not checked", () => response.Validation.MarkersOk.Should().BeFalse(
			because: "markers were not checked without file content"));
		AllureApi.Step("Assert syntax was not checked", () => response.Validation.JsSyntaxOk.Should().BeFalse(
			because: "missing content must not be reported as syntactically valid"));
		AllureApi.Step("Assert content was not checked", () => response.Validation.ContentOk.Should().BeFalse(
			because: "missing content must not be reported as valid content"));
		AllureApi.Step("Assert the missing-file classification", () => response.Validation.Errors.Should().ContainSingle(error => error.Contains("not found"),
			because: "the response must classify the missing input without exposing the host path"));
		AllureApi.Step("Assert the path is not disclosed", () => response.Validation.Errors.Should().NotContain(error => error.Contains(bodyFile),
			because: "structured MCP failures must not disclose host filesystem paths"));
	}

	[Test]
	[Description("Accepts an explicit version argument and still validates a well-formed body — proves the version arg flows end-to-end through the real MCP transport into the registry-driven chart-widget validation path.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts an explicit version argument")]
	[AllureDescription("Sends a valid Freedom UI page body with an explicit version through the real MCP server and verifies the call is accepted (not a protocol error) and validation still passes.")]
	public async Task PageValidateTool_Should_Accept_Explicit_Version_Argument() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["body"] = ValidPageBody,
					["version"] = "8.3.3"
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an explicit version must be accepted and bound by the tool, not rejected as a protocol-level error");
		PageValidateResponse response = EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(callResult);
		response.Valid.Should().BeTrue(
			because: "a well-formed body validates whether the chart-widget catalog is scoped to the version or falls back to latest");
	}

	[Test]
	[Description("Returns valid: false with a VendorPrefix error when a converter key in SCHEMA_CONVERTERS is missing the required dot.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects converter key without dot")]
	[AllureDescription("Sends a page body with a SCHEMA_CONVERTERS entry whose key has no dot separator through the real MCP server and verifies that validation fails with an actionable error.")]
	public async Task PageValidateTool_Should_Reject_Converter_Key_Without_Dot() {
		// Arrange
		string bodyWithBadConverter = ValidPageBody.Replace(
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			"/**SCHEMA_CONVERTERS*/{ \"UsrBadConverter\": function(value) { return value; } }/**SCHEMA_CONVERTERS*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithBadConverter);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a converter key without a dot causes a Creatio runtime error and must be rejected");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "converter key format failure is a content-level error");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list the specific error to give the agent actionable feedback");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("UsrBadConverter") && e.Contains("VendorPrefix"),
			because: "the error must name the offending key and reference the VendorPrefix.Name format requirement");
	}

	[Test]
	[Description("Returns valid: false with a VendorPrefix error when a SCHEMA_HANDLERS entry's request value is missing the required dot.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects handler request value without dot")]
	[AllureDescription("Sends a page body with a SCHEMA_HANDLERS array entry whose request value has no dot separator through the real MCP server and verifies that validation fails with an actionable error.")]
	public async Task PageValidateTool_Should_Reject_Handler_Request_Without_Dot() {
		// Arrange
		string bodyWithBadHandler = ValidPageBody.Replace(
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{ request: \"BadHandlerRequest\", " +
			"handler: async (request, next) => { await next?.handle(request); } }]/**SCHEMA_HANDLERS*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithBadHandler);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a handler request value without a dot causes a Creatio runtime error and must be rejected");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "handler request format failure is a content-level error");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list the specific error to give the agent actionable feedback");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("BadHandlerRequest") && e.Contains("VendorPrefix") && e.Contains("page-schema-handlers"),
			because: "the error must name the offending request value and direct the agent at the handler guidance");
	}

	[Test]
	[Description("Returns valid: false with a VendorPrefix error when a validator key in SCHEMA_VALIDATORS is missing the required dot.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects validator key without dot")]
	[AllureDescription("Sends a page body with a SCHEMA_VALIDATORS entry whose key has no dot separator through the real MCP server and verifies that validation fails with an actionable error.")]
	public async Task PageValidateTool_Should_Reject_Validator_Key_Without_Dot() {
		// Arrange
		string bodyWithBadValidator = ValidPageBody.Replace(
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
			"/**SCHEMA_VALIDATORS*/{ \"BadValidator\": { params: [] } }/**SCHEMA_VALIDATORS*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithBadValidator);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a validator key without a dot causes a Creatio runtime error and must be rejected");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "validator key format failure is a content-level error");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list the specific error to give the agent actionable feedback");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("BadValidator") && e.Contains("VendorPrefix") && e.Contains("page-schema-validators"),
			because: "the error must name the offending key and direct the agent at the validator guidance");
	}

	[Test]
	[Description("Returns valid: false when a custom validator uses 'validate' key instead of the runtime-recognised 'validator' factory key.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects custom validator with 'validate' key alias")]
	[AllureDescription("Sends a page body where SCHEMA_VALIDATORS uses the misleading 'validate' key alias instead of the canonical 'validator' factory key, and verifies that validate-page reports the validator never executes.")]
	public async Task PageValidateTool_Should_Reject_Validator_With_Validate_Key_Alias() {
		// Arrange
		string bodyWithValidateAlias = ValidPageBody.Replace(
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
			"/**SCHEMA_VALIDATORS*/{ \"usr.PhoneFormatValidator\": { params: [{ \"name\": \"message\" }], async: false, " +
			"validate: function(value, config) { return null; } } }/**SCHEMA_VALIDATORS*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithValidateAlias);

		// Assert
		response.Valid.Should().BeFalse(
			because: "the runtime ignores any key other than 'validator', so a 'validate' alias means the validator never executes");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "validator factory shape failure is a content-level error");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list the specific factory-shape error");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("usr.PhoneFormatValidator") && e.Contains("'validate'") && e.Contains("'validator'") &&
			     e.Contains("page-schema-validators"),
			because: "the error must name the offending validator and the wrong key, and direct the agent at the validator guidance");
	}

	[Test]
	[Description("Returns valid: false when a custom converter is declared as an object literal instead of a callable function expression.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects converter declared as object literal")]
	[AllureDescription("Sends a page body where SCHEMA_CONVERTERS contains an object literal in place of a function value and verifies that validate-page reports the converter is not callable.")]
	public async Task PageValidateTool_Should_Reject_Converter_With_Object_Literal_Value() {
		// Arrange
		string bodyWithObjectConverter = ValidPageBody.Replace(
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			"/**SCHEMA_CONVERTERS*/{ \"usr.WrongShape\": { transform: \"upper\" } }/**SCHEMA_CONVERTERS*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithObjectConverter);

		// Assert
		response.Valid.Should().BeFalse(
			because: "converters must be callable function expressions; an object literal silently fails to apply at the binding site");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "converter function shape failure is a content-level error");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list the specific function-shape error");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("usr.WrongShape") && e.Contains("not callable") && e.Contains("page-schema-converters"),
			because: "the error must name the offending converter and direct the agent at the converter guidance");
	}

	[Test]
	[Description("Returns valid: false when viewConfigDiff inserts a standard field control whose binding attribute is not declared in viewModelConfigDiff and whose label resource is neither registered nor auto-provided.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects inserted field without binding or resource")]
	[AllureDescription("Sends a page body that inserts a crt.Checkbox bound to an undeclared PDS_<column> attribute with no resources payload, and verifies that validate-page surfaces an actionable error naming the offending field and the missing section.")]
	public async Task PageValidateTool_Should_Reject_Inserted_Field_Without_Binding_Or_Resource() {
		// Arrange
		string bodyWithBareInsert = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"insert\",\"name\":\"UsrCompleted\",\"values\":{\"type\":\"crt.Checkbox\"," +
				"\"label\":\"$Resources.Strings.PDS_UsrCompleted\",\"control\":\"$PDS_UsrCompleted\"}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithBareInsert);

		// Assert
		response.Valid.Should().BeFalse(
			because: "an inserted field without a matching viewModelConfigDiff attribute or a resolvable label resource would render with no data source and a blank caption");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "the inserted-field self-consistency check is a content-level validator");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list at least one error for the broken insert");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("UsrCompleted") && e.Contains("PDS_UsrCompleted") && e.Contains("viewModelConfigDiff"),
			because: "the missing-binding diagnostic must name the field, the binding attribute, and the section that needs the declaration");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("UsrCompleted") && e.Contains("PDS_UsrCompleted") && e.Contains("render blank"),
			because: "the unregistered-label diagnostic must name the field, the resource key, and what will go wrong at runtime");
	}

	[Test]
	[Description("Returns valid: true when viewConfigDiff inserts a standard field whose binding attribute is declared in viewModelConfigDiff with a DS-bound modelConfig.path and whose label key equals that binding attribute — auto-provided by the platform under the attribute name, even when it differs from the entity column code.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts inserted field with declared binding and attribute-name label")]
	[AllureDescription("Sends a page body that inserts a crt.Checkbox bound to a declared DS attribute (PDS_UsrCompleted, whose name differs from the entity column code UsrCompleted) with the label set to $Resources.Strings.PDS_UsrCompleted, and verifies that validate-page accepts the payload without resources because the platform auto-provides the caption under the attribute name.")]
	public async Task PageValidateTool_Should_Accept_Inserted_Field_With_AutoProvided_Label() {
		// Arrange
		string bodyWithFullPayload = ValidPageBody
			.Replace(
				"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
				"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
					"{\"operation\":\"insert\",\"name\":\"UsrCompleted\",\"values\":{\"type\":\"crt.Checkbox\"," +
					"\"label\":\"$Resources.Strings.PDS_UsrCompleted\",\"control\":\"$PDS_UsrCompleted\"}}" +
					"]/**SCHEMA_VIEW_CONFIG_DIFF*/")
			.Replace(
				"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
				"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[" +
					"{\"operation\":\"merge\",\"path\":[],\"values\":{\"attributes\":{\"PDS_UsrCompleted\":{\"modelConfig\":{\"path\":\"PDS.UsrCompleted\"}}}}}" +
					"]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithFullPayload);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a self-consistent insert with the matching viewModelConfigDiff entry and a label keyed by the DS-bound binding attribute (auto-provided) is the canonical happy path");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "every content-level validator should accept the self-consistent payload");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "no error should be reported for the canonical happy path");
	}

	[Test]
	[Description("Returns valid: true when an inserted crt.ImageInput carries an inline literal tooltip — the ImageInput control renders the raw tooltip and never reads a localizable resource, so the localizable-text rule must NOT reject it (ENG-92940). Proves the component-scoped exemption reaches through the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts inline tooltip literal on crt.ImageInput")]
	[AllureDescription("Sends a page body whose inserted crt.ImageInput (bound to a declared DS attribute) sets tooltip to a plain string literal, and verifies validate-page accepts it — the control shows the raw tooltip and a $Resources.Strings binding would render empty, so the literal is the only working form.")]
	public async Task PageValidateTool_Should_Accept_Inline_Tooltip_Literal_On_ImageInput() {
		// Arrange
		string bodyWithImageInputTooltip = ValidPageBody
			.Replace(
				"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
				"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
					"{\"operation\":\"insert\",\"name\":\"UsrPhoto\",\"values\":{\"type\":\"crt.ImageInput\"," +
					"\"value\":\"$UsrPhoto\",\"size\":\"large\",\"tooltip\":\"Upload a photo of the task owner\"}}" +
					"]/**SCHEMA_VIEW_CONFIG_DIFF*/")
			.Replace(
				"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
				"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[" +
					"{\"operation\":\"merge\",\"path\":[],\"values\":{\"attributes\":{\"UsrPhoto\":{\"modelConfig\":{\"path\":\"PDS.UsrPhoto\"}}}}}" +
					"]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithImageInputTooltip);

		// Assert
		response.Valid.Should().BeTrue(
			because: "crt.ImageInput.tooltip is literal-only — a localizable binding renders empty, so the literal must be accepted (ENG-92940)");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "no content-level validator, including the localizable-text rule, should reject the ImageInput tooltip literal");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "the ImageInput tooltip literal is a valid, working authoring form and must not produce an error");
	}

	[TestCase("crt.Gallery", "itemConfig")]
	[TestCase("crt.Playbook", "_designOptions")]
	[Description("Accepts attribute-name caption mappings on Gallery and Playbook through the real MCP validator.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts Gallery and Playbook attribute mappings")]
	[AllureDescription("Checks issue #1194 and related #1224 without converting record attribute identifiers to resource bindings.")]
	public async Task PageValidateTool_ShouldAcceptMapping_WhenCaptionNamesRecordAttribute(string componentType, string configProperty) {
		// Arrange
		string diff = """[{"operation":"insert","name":"MappingProbe","values":{"type":"COMPONENT","CONFIG":{"templateValuesMapping":{"caption":"GalleryDS_Name"}}}}]"""
			.Replace("COMPONENT", componentType).Replace("CONFIG", configProperty);
		string body = ValidPageBody.Replace("/**SCHEMA_VIEW_CONFIG_DIFF*/[]", "/**SCHEMA_VIEW_CONFIG_DIFF*/" + diff);
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await AllureApi.Step("Validate the mapping through stdio MCP", async () =>
			await CallAsync(context.Session, context.CancellationTokenSource.Token, body));

		// Assert
		AllureApi.Step("Verify the mapping is valid", () => response.Valid.Should().BeTrue(
			because: "template slots name attributes rather than user-visible text"));
		AllureApi.Step("Verify no content errors were reported", () => response.Validation!.Errors.Should().BeNullOrEmpty(
			because: "valid mapping identifiers must not require resource registration"));
	}

	[Test]
	[Description("Returns valid: true when an inserted crt.EmailComposer carries the platform-authored data.caption literal — a component's data descriptor is component metadata, not page-authored user-visible text, so the localizable-text rule must NOT reject it (issue #1298). Proves the descriptor exemption reaches through the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts platform-authored data.caption on a Timeline composer")]
	[AllureDescription("Sends a page body whose inserted crt.EmailComposer carries the descriptor the Freedom UI designer writes (uId, schemaType, typeName, caption: \"Email\") and verifies validate-page accepts it — otherwise every page containing a Timeline composer would be unsaveable through clio.")]
	public async Task PageValidateTool_Should_Accept_Platform_Authored_Composer_Data_Caption() {
		// Arrange
		string bodyWithComposerDescriptor = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"insert\",\"name\":\"EmailComposer\",\"parentName\":\"MessageComposer\"," +
				"\"propertyName\":\"items\",\"values\":{\"type\":\"crt.EmailComposer\"," +
				"\"classes\":[\"view-element\"],\"data\":{\"uId\":\"f80b7f5b-ad11-09ed-189a-6190abb76340\"," +
				"\"schemaType\":\"Email\",\"typeName\":\"crt.EmailComposer\",\"caption\":\"Email\"}," +
				"\"recordId\":\"$Id\",\"visible\":true}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithComposerDescriptor);

		// Assert
		response.Valid.Should().BeTrue(
			because: "values.data is the composer's own descriptor, written and round-tripped unchanged by the platform (issue #1298)");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "no content-level validator, including the localizable-text rule, should reject a platform-authored component descriptor");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "a page carrying a Timeline composer must stay saveable through clio");
	}

	[Test]
	[Description("Returns valid: false when viewConfigDiff sets a user-visible text property (placeholder) to an inline string literal instead of a localizable-string binding — proves the localizable-text hard reject fires through the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects inline placeholder literal")]
	[AllureDescription("Sends a page body whose inserted crt.Input carries a hardcoded placeholder string and verifies that validate-page surfaces an actionable error naming the node and the placeholder property and pointing to the page-schema-resources guide.")]
	public async Task PageValidateTool_Should_Reject_Inline_Placeholder_Literal() {
		// Arrange
		string bodyWithInlinePlaceholder = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"insert\",\"name\":\"EmailField\",\"values\":{\"type\":\"crt.Input\"," +
				"\"control\":\"$Email\",\"placeholder\":\"name@firm.com\"}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithInlinePlaceholder);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a hardcoded placeholder string is not localizable and must be rejected by the localizable-text check");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeFalse(
			because: "the localizable-text rule is a content-level validator");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the validation result must list at least one error for the inline placeholder literal");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("EmailField") && e.Contains("placeholder") && e.Contains("page-schema-resources"),
			because: "the diagnostic must name the node, the offending property, and point to the localization guide");
	}

	[Test]
	[Description("Returns a WARNING (not a hard content failure) when an inserted crt.IndicatorWidget title binds a #ResourceString key that is not passed in resources and is not Usr-derivable — validate-page has no schema context to confirm a prior registration, so it advises rather than blocks (ENG-93098). The authoritative hard reject runs on the save path.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns about inserted metric widget title with unregistered resource key")]
	[AllureDescription("Sends a page body whose inserted crt.IndicatorWidget sets config.title to #ResourceString(IndicatorWidget_CriticalRequests_title)# with no resources payload, and verifies validate-page surfaces an advisory WARNING naming the widget and the unresolved key while keeping valid=true.")]
	public async Task PageValidateTool_Should_Warn_On_Metric_Widget_Title_Without_Resource() {
		// Arrange
		string bodyWithUnregisteredMetricTitle = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"insert\",\"name\":\"IndicatorWidget_CriticalRequests\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{" +
				"\"type\":\"crt.IndicatorWidget\",\"config\":{" +
				"\"title\":\"#ResourceString(IndicatorWidget_CriticalRequests_title)#\"," +
				"\"text\":{\"template\":\"{0}\",\"metricMacros\":\"{0}\"}}}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithUnregisteredMetricTitle);

		// Assert
		response.Valid.Should().BeTrue(
			because: "the body-only widget-caption check is advisory on validate-page (no schema context to confirm a prior registration), so it warns rather than failing content validation");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "a widget-caption warning must not demote content-ok — the authoritative hard reject is on the save path");
		response.Validation.Warnings.Should().NotBeNullOrEmpty(
			because: "validate-page must still flag the unregistered widget title as an advisory warning");
		response.Validation.Warnings!.Should().Contain(
			e => e.Contains("IndicatorWidget_CriticalRequests") && e.Contains("IndicatorWidget_CriticalRequests_title") && e.Contains("render raw"),
			because: "the advisory must name the widget, the unresolved key, and the raw-render failure");
	}

	[Test]
	[Description("Reports every unregistered inserted-widget caption binding of a body in ONE advisory warning that states the rule once and lists each binding as node, property and key, so a page with many unregistered captions does not repeat the rule per caption.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page groups unregistered inserted-widget captions into one warning")]
	[AllureDescription("Sends a page body with three inserted widgets whose title/caption bind unregistered localizable keys and verifies validate-page returns exactly one caption warning with the plural count, the rule text once, and one line per node, property and key, while keeping valid=true.")]
	public async Task PageValidateTool_Should_Group_Unregistered_Inserted_Captions_Into_One_Warning() {
		// Arrange - keys without the Usr prefix on non-field widgets, so none of them is auto-provided or derived.
		string bodyWithUnregisteredCaptions = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"insert\",\"name\":\"IndicatorWidget_OpenCases\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{" +
				"\"type\":\"crt.IndicatorWidget\",\"config\":{" +
				"\"title\":\"#ResourceString(IndicatorWidget_OpenCases_title)#\"," +
				"\"text\":{\"template\":\"{0}\",\"metricMacros\":\"{0}\"}}}}," +
				"{\"operation\":\"insert\",\"name\":\"SummaryLabel\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{" +
				"\"type\":\"crt.Label\",\"caption\":\"#ResourceString(SummaryLabel_caption)#\"}}," +
				"{\"operation\":\"insert\",\"name\":\"RefreshButton\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{" +
				"\"type\":\"crt.Button\",\"caption\":\"$Resources.Strings.RefreshButton_caption\"}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		string[] expectedBindingLines = [
			"\n- 'IndicatorWidget_OpenCases', 'title', 'IndicatorWidget_OpenCases_title'",
			"\n- 'SummaryLabel', 'caption', 'SummaryLabel_caption'",
			"\n- 'RefreshButton', 'caption', 'RefreshButton_caption'"
		];
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await AllureApi.Step(
			"Act by validating a body with three unregistered inserted captions",
			async () => await CallAsync(
				context.Session,
				context.CancellationTokenSource.Token,
				bodyWithUnregisteredCaptions));

		// Assert
		AllureApi.Step("Assert the body stays valid", () =>
			response.Valid.Should().BeTrue(
				because: "the body-only caption check is advisory on validate-page, so it warns rather than failing validation"));
		AllureApi.Step("Assert validation details are present", () =>
			response.Validation.Should().NotBeNull(
				because: "validation details are always included in the response"));
		string warning = AllureApi.Step("Assert exactly one caption warning", () =>
			response.Validation!.Warnings.Should().ContainSingle(
				item => item.Contains("view-node binding"),
				because: "every unregistered caption binding of the body is reported in one warning").Which);
		AllureApi.Step("Assert the plural count opens the warning", () =>
			warning.Should().StartWith(
				"3 view-node bindings of user-visible text properties use localizable keys that will not be registered, so each binding will render raw",
				because: "the warning must say how many bindings will render raw"));
		string rule = Clio.Command.SchemaValidationService.InsertedWidgetCaptionClause;
		AllureApi.Step("Assert the rule is stated", () =>
			warning.Should().Contain(rule,
				because: "the warning must state the rule the bindings break"));
		AllureApi.Step("Assert the rule is stated once", () =>
			warning.IndexOf(rule, StringComparison.Ordinal).Should().Be(
				warning.LastIndexOf(rule, StringComparison.Ordinal),
				because: "the rule text is stated once for all bindings, not once per binding"));
		foreach (string bindingLine in expectedBindingLines) {
			AllureApi.Step($"Assert the warning lists {bindingLine.Trim()}", () =>
				warning.Should().Contain(bindingLine,
					because: "each unresolved binding is listed as node, property and key on its own line"));
		}
	}

	[Test]
	[Description("Returns valid: true when the same inserted crt.IndicatorWidget title key IS supplied through the resources parameter — proves the resources payload flows end-to-end and satisfies the widget-title resolvability check.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts inserted metric widget title when the resource key is registered")]
	[AllureDescription("Sends the same crt.IndicatorWidget insert but with resources supplying IndicatorWidget_CriticalRequests_title, and verifies validate-page accepts the payload.")]
	public async Task PageValidateTool_Should_Accept_Metric_Widget_Title_With_Resource() {
		// Arrange
		string bodyWithMetricTitle = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"insert\",\"name\":\"IndicatorWidget_CriticalRequests\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{" +
				"\"type\":\"crt.IndicatorWidget\",\"config\":{" +
				"\"title\":\"#ResourceString(IndicatorWidget_CriticalRequests_title)#\"," +
				"\"text\":{\"template\":\"{0}\",\"metricMacros\":\"{0}\"}}}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithMetricTitle,
			"{\"IndicatorWidget_CriticalRequests_title\": \"Critical Requests\"}");

		// Assert
		response.Valid.Should().BeTrue(
			because: "registering the title key through the resources parameter makes the binding resolve, which is the fixed happy path for ENG-93098");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "every content-level validator should accept the metric title once its resource is registered");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "no error should be reported once the widget title key is registered");
	}

	[Test]
	[Description("validate-page rejects a body whose JavaScript syntax is invalid (the production incident shape `await X = Y`) — proves the new Acornima syntax pre-flight gate fires through the real MCP transport, not just the regex brace-counter that previously passed this body as syntax-OK.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects body with await-as-assignment-target syntax error")]
	[AllureDescription("Sends the canonical incident body (`await request.$context.X = \"value\"`) through validate-page and verifies that the response carries valid=false with a `JavaScript syntax error at line N, column M` message — proving the pre-flight tool now matches the write-path tools' Acornima-based gate.")]
	public async Task PageValidateTool_Should_Reject_Body_With_JavaScript_Syntax_Error() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string incidentBody =
			"define(\"Bad_FormPage\", [], function() {\n" +
			"    return {\n" +
			"        handlers: [{\n" +
			"            request: 'crt.HandleViewModelInitRequest',\n" +
			"            handler: async function(request, next) {\n" +
			"                await request.$context.FieldX = \"value\";\n" +
			"                return next?.handle(request);\n" +
			"            }\n" +
			"        }]\n" +
			"    };\n" +
			"});";

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			incidentBody);

		// Assert
		response.Valid.Should().BeFalse(
			because: "the body's `await X = Y` shape is a JavaScript syntax error; the pre-flight tool must reject it before any write tool sees it");
		response.Validation.JsSyntaxOk.Should().BeFalse(
			because: "the syntax gate must surface its dedicated JsSyntaxOk=false signal so callers can route to the right fix");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "an actionable failure response per the AC requires the error list to carry the syntax diagnostic");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("JavaScript syntax error", System.StringComparison.OrdinalIgnoreCase),
			because: "the canonical syntax-gate prefix is what existing tooling and operator habits key on");
	}

	[Test]
	[Description("validate-page rejects a syntactically valid handler that calls an undeclared module-scope helper, reproducing the Page Designer loss that leaves a page unopenable at runtime.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects an undefined module-scope helper call")]
	[AllureDescription("Sends an AMD body whose init handler calls missingModuleHelper without declaring it in the factory and verifies that the AST validation error reaches the real MCP transport.")]
	public async Task PageValidateTool_Should_Reject_Undeclared_Handler_Helper() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = ValidPageBody.Replace(
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"handlers: /**SCHEMA_HANDLERS*/[{ request: 'crt.HandleViewModelInitRequest', handler: async (request, next) => { await missingModuleHelper(request); return next?.handle(request); } }]/**SCHEMA_HANDLERS*/");

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			body);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a missing helper produces a runtime ReferenceError even when the page body passes JavaScript syntax parsing");
		response.Validation.Errors.Should().Contain(
			e => e.Contains("undefined-section-call", StringComparison.OrdinalIgnoreCase) && e.Contains("missingModuleHelper", StringComparison.Ordinal),
			because: "the real MCP response must expose the stable lint rule and the missing helper name before a write is attempted");
	}

	[Test]
	[Description("validate-page rejects a body whose custom converter uses the reserved `crt.*` namespace — proves the new AST lint pass surfaces through the pre-flight tool end-to-end. The regex layer treats `crt.*` as a valid vendor prefix, so this body is the canonical proof that the lint pass adds detection beyond regex under default validation.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects converter using reserved crt.* prefix")]
	[AllureDescription("Sends a body whose `converters` section registers a custom converter under the reserved `crt.*` namespace. The regex validators accept the body (their checks explicitly skip `crt.*` keys); verifying the response carries `converter-crt-prefix-reserved` proves the AST lint pass surfaces through the validate-page MCP wire.")]
	public async Task PageValidateTool_Should_Reject_Custom_Converter_With_Crt_Prefix() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string crtPrefixConverterBody = ValidPageBody.Replace(
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			"converters: /**SCHEMA_CONVERTERS*/{ \"crt.MyConverter\": function(v) { return v; } }/**SCHEMA_CONVERTERS*/");

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			crtPrefixConverterBody);

		// Assert
		response.Valid.Should().BeFalse(
			because: "the reserved `crt.*` namespace is for Creatio built-in converters; the AST lint pass must catch the custom-name usage end-to-end via the pre-flight tool");
		response.Validation.Errors.Should().NotBeNullOrEmpty(
			because: "the lint failure must contribute to the validation error list");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("converter-crt-prefix-reserved", System.StringComparison.OrdinalIgnoreCase),
			because: "the rule id must be visible in the wire response so the agent can map the failure back to the guidance");
	}

	[Test]
	[Description("validate-page returns a WARNING (not a hard failure) when a crt.EntityDataSource carries a config.filters block — the key is a silent runtime no-op, so the agent is advised to move the static filter to a _PredefinedFilter attribute while the body stays valid (ENG-93867). Proves the entity-data-source-static-filters lint rule surfaces through the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns about config.filters on a crt.EntityDataSource")]
	[AllureDescription("Sends a body whose modelConfigDiff registers a crt.EntityDataSource with a config.filters block and verifies validate-page surfaces an advisory WARNING carrying entity-data-source-static-filters while keeping valid=true — the block is an invisible no-op, not a structural break.")]
	public async Task PageValidateTool_Should_Warn_On_EntityDataSource_Config_Filters() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithDataSourceFilters = ValidPageBody.Replace(
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/",
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[" +
				"{\"operation\":\"merge\",\"path\":[\"dataSources\"],\"values\":{" +
				"\"EmailDS\":{\"type\":\"crt.EntityDataSource\",\"scope\":\"viewElement\",\"config\":{" +
				"\"entitySchemaName\":\"Activity\",\"attributes\":{\"Title\":{\"path\":\"Title\"}}," +
				"\"filters\":{\"items\":{},\"logicalOperation\":0,\"isEnabled\":true,\"filterType\":6,\"rootSchemaName\":\"Activity\"}}}}}" +
				"]/**SCHEMA_MODEL_CONFIG_DIFF*/");

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithDataSourceFilters);

		// Assert
		response.Valid.Should().BeTrue(
			because: "config.filters on a crt.EntityDataSource is a silent no-op, not a structural break — validate-page must advise rather than block so the page still saves");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "a Warning-severity lint finding must not demote content-ok — only Error findings block");
		response.Validation.Warnings.Should().NotBeNullOrEmpty(
			because: "validate-page must flag the ignored config.filters block as an advisory warning");
		response.Validation.Warnings!.Should().Contain(
			e => e.Contains("entity-data-source-static-filters", System.StringComparison.OrdinalIgnoreCase),
			because: "the rule id must be visible in the wire response so the agent can map the warning to the related-list static-filter guidance");
	}

	[Test]
	[Description("validate-page does NOT warn about entity-data-source-static-filters when a generated Dashboard's `_designOptions` block carries both entitySchemaName and a filters array — `_designOptions` is designer-owned dashboard metadata, not a crt.EntityDataSource config, even though it shares the same co-located-key signature (GH-1125). Proves the false-positive carve-out reaches the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page does not warn about a Dashboard's _designOptions.filters")]
	[AllureDescription("Sends a body whose viewConfigDiff registers a Dashboards entry with a _designOptions block carrying entitySchemaName + filters and verifies validate-page returns valid=true with no entity-data-source-static-filters warning — the block is designer-generated dashboard metadata, not a crt.EntityDataSource config.")]
	public async Task PageValidateTool_Should_Not_Warn_On_Dashboard_DesignOptions_Filters() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithDashboardDesignOptions = ValidPageBody.Replace(
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
				"{\"operation\":\"merge\",\"name\":\"Dashboards\",\"values\":{" +
				"\"_designOptions\":{\"entitySchemaName\":\"UsrExample\",\"dependencies\":[],\"filters\":[]}}}" +
				"]/**SCHEMA_VIEW_CONFIG_DIFF*/");

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithDashboardDesignOptions);

		// Assert
		response.Valid.Should().BeTrue(
			because: "the Dashboard's generated _designOptions block is a legitimate shape, not a lint violation of any kind");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Warnings.Should().BeNullOrEmpty(
			because: "the _designOptions.filters array is designer-generated dashboard metadata, not a crt.EntityDataSource config key — warning about it as an ignored EntityDataSource filter would misdirect the agent toward a non-existent fix");
	}

	[Test]
	[Description("validate-page returns a WARNING (not a hard failure) when a crt.HandleViewModelAttributeChangeRequest handler is not scoped to an attribute but writes a view-model attribute via $context.set(...) — the unscoped handler re-fires on its own write and clears the field at runtime (ENG-95557). Proves the handler-attribute-change-unscoped-write lint rule surfaces through the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns about an unscoped attribute-change handler that writes an attribute")]
	[AllureDescription("Sends a body whose SCHEMA_HANDLERS array holds an unscoped crt.HandleViewModelAttributeChangeRequest handler that calls $context.set(...) and verifies validate-page surfaces an advisory WARNING carrying handler-attribute-change-unscoped-write while keeping valid=true — the self-retrigger footgun is a runtime clear, not a structural break.")]
	public async Task PageValidateTool_Should_Warn_On_Unscoped_AttributeChange_Handler_Write() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithUnscopedHandler = ValidPageBody.Replace(
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"handlers: /**SCHEMA_HANDLERS*/[{ request: \"crt.HandleViewModelAttributeChangeRequest\", " +
				"handler: async (request, next) => { await request.$context.set(\"UsrCountryCode\", request.value); " +
				"return next?.handle(request); } }]/**SCHEMA_HANDLERS*/");

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			bodyWithUnscopedHandler);

		// Assert
		response.Valid.Should().BeTrue(
			because: "an unscoped attribute-change handler that writes an attribute is a runtime self-retrigger footgun, not a structural break — validate-page must advise rather than block so the page still saves");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "a Warning-severity lint finding must not demote content-ok — only Error findings block");
		response.Validation.Warnings.Should().NotBeNullOrEmpty(
			because: "validate-page must flag the unscoped attribute-change write as an advisory warning");
		response.Validation.Warnings!.Should().Contain(
			e => e.Contains("handler-attribute-change-unscoped-write", System.StringComparison.OrdinalIgnoreCase),
			because: "the rule id must be visible in the wire response so the agent can map the warning to the page-schema-handlers scoping guidance");
	}

	[Test]
	[Description("Validates the contents of the file named by body-file when body is omitted, so a large body never has to be inlined (issue #1297).")]
	[AllureTag(ToolName)]
	[AllureName("validate-page reads the body from body-file")]
	[AllureDescription("Writes a valid page body to a temporary file, calls validate-page with body-file only through the real MCP transport, and verifies the file content was validated instead of being reported as an empty body.")]
	public async Task PageValidateTool_Should_Validate_Body_From_BodyFile() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string bodyFilePath = Path.Combine(Path.GetTempPath(), $"clio-e2e-validate-page-{Guid.NewGuid():N}.js");
		await File.WriteAllTextAsync(bodyFilePath, ValidPageBody, context.CancellationTokenSource.Token);

		try {
			// Act
			CallToolResult callResult = await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["body-file"] = bodyFilePath
					}
				},
				context.CancellationTokenSource.Token);

			// Assert
			callResult.IsError.Should().NotBeTrue(
				because: "body-file must be accepted and bound by the tool, not rejected as a protocol-level error");
			PageValidateResponse response = EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(callResult);
			response.Valid.Should().BeTrue(
				because: "the file holds a well-formed page body, so validation must run over the file content");
			response.Validation!.Errors.Should().BeNullOrEmpty(
				because: "a valid body read from body-file must not report 'JS body is null or empty.'");
		} finally {
			File.Delete(bodyFilePath);
		}
	}

	[Test]
	[Description("Rejects a call that supplies neither body nor body-file, naming both accepted parameters.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page names both body parameters when neither is supplied")]
	[AllureDescription("Calls validate-page with no body source through the real MCP transport and verifies the error names both 'body' and 'body-file'.")]
	public async Task PageValidateTool_Should_Name_Both_Body_Parameters_When_None_Supplied() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?>()
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a missing body is a request-shape rejection reported in the validation envelope, not a protocol error");
		PageValidateResponse response = EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(callResult);
		response.Valid.Should().BeFalse(
			because: "there is nothing to validate without a body");
		response.Validation!.Errors.Should().ContainSingle(error =>
				error.Contains("'body'") && error.Contains("'body-file'"),
			because: "the caller must be told both parameters that can carry the body");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("ENG-92174: the registry-driven chart-widget check reaches each series' data block from registry metadata alone — the spawned clio reads a local registry fixture shaped like the regenerated one (runtime SeriesConfig, WidgetDataConfig typeParameters, typeParameter-marked fields) and rejects a chart whose aggregation lacks its column while accepting a complete one.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page checks a chart's data block through registry type-parameter metadata")]
	[AllureDescription("Starts the real clio MCP server with CLIO_COMPONENT_REGISTRY_LOCAL_FILE pointing at a chart-path registry fixture, validates a crt.ChartWidget insert with and without aggregation.column, and verifies only the broken one is rejected.")]
	public async Task PageValidateTool_ShouldCheckChartDataBlock_ThroughRegistryTypeParameters(bool missingColumn) {
		// Arrange
		string fixturePath = Path.Combine(Path.GetTempPath(), $"clio-e2e-chart-registry-{Guid.NewGuid():N}.json");
		await File.WriteAllTextAsync(fixturePath, ChartRegistryFixtureJson);
		string aggregation = missingColumn
			? "{\"expression\":{}}"
			: "{\"column\":{\"expression\":{\"expressionType\":1,\"aggregationType\":1}}}";
		string viewConfigDiff =
			"[{\"operation\":\"insert\",\"name\":\"TestChart\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"index\":0," +
			"\"values\":{\"type\":\"crt.ChartWidget\",\"config\":{\"title\":\"#ResourceString(TestChart_title)#\",\"color\":\"dark-blue\"," +
			"\"series\":[{\"type\":\"doughnut\",\"label\":\"#ResourceString(TestChart_series_label)#\",\"legend\":{\"enabled\":false}," +
			"\"data\":{\"providing\":{\"attribute\":\"TestChart_SeriesData_e2e\",\"schemaName\":\"Account\",\"aggregation\":" +
			aggregation + "}}}]}}}]";
		string body = ValidPageBody.Replace(
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/" + viewConfigDiff + "/**SCHEMA_VIEW_CONFIG_DIFF*/");
		const string resources = "{\"TestChart_title\":\"Accounts\",\"TestChart_series_label\":\"Accounts\"}";
		try {
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			settings.ProcessEnvironmentVariables["CLIO_COMPONENT_REGISTRY_LOCAL_FILE"] = fixturePath;
			using CancellationTokenSource chartCts = new(TimeSpan.FromMinutes(3));
			await using McpServerSession chartSession = await McpServerSession.StartAsync(settings, chartCts.Token);

			// Act
			PageValidateResponse response = await AllureApi.Step("Validate a chart insert through stdio MCP",
				async () => await CallAsync(chartSession, chartCts.Token, body, resources));

			// Assert
			AllureApi.Step("Verify validity follows the data block", () =>
				response.Valid.Should().Be(!missingColumn,
					because: "only the chart whose aggregation lacks its required column is broken"));
			if (missingColumn) {
				AllureApi.Step("Verify the actionable chart error", () =>
					response.Validation.Errors.Should().Contain(e => e.Contains("aggregation.column") && e.Contains("TestChart"),
						because: "the error must name the chart and the missing aggregation.column"));
			}
		}
		finally {
			try {
				File.Delete(fixturePath);
			}
			catch (IOException) {
			}
		}
	}

	private const string ChartRegistryFixtureJson = """
		{
		  "components": [
		    { "componentType": "crt.ChartWidget", "description": "Chart widget.",
		      "inputs": { "config": { "type": "ChartWidgetConfig" } },
		      "references": { "typeDefinitions": {
		        "ChartWidgetConfig": { "fields": {
		          "title": { "type": "string", "required": true },
		          "series": { "type": "array", "items": { "type": "SeriesConfig" }, "required": true }
		        }}
		      }}
		    }
		  ],
		  "references": { "typeDefinitions": {
		    "SeriesConfig": { "fields": {
		      "type": { "type": "string", "required": true },
		      "color": { "type": "string", "required": true },
		      "data": { "type": "WidgetDataConfig<SeriesDataProvidingConfig<SeriesValueDataGroupingConfig>>", "required": true }
		    }},
		    "WidgetDataConfig": { "typeParameters": ["TProvidingConfig", "TFormat"], "fields": {
		      "providing": { "type": "object", "required": true, "typeParameter": "TProvidingConfig", "shape": {
		        "schemaName": { "type": "string", "required": true }
		      }},
		      "formatting": { "type": "object", "required": true, "typeParameter": "TFormat" }
		    }},
		    "SeriesDataProvidingConfig": { "typeParameters": ["TGroupingConfig"], "fields": {
		      "attribute": { "type": "string", "required": true },
		      "schemaName": { "type": "string", "required": true },
		      "aggregation": { "type": "object", "required": true, "shape": {
		        "column": { "type": "AggregationFunctionColumn", "required": true }
		      }},
		      "rowCount": { "type": "number", "required": true },
		      "grouping": { "type": "object", "required": true, "typeParameter": "TGroupingConfig" }
		    }},
		    "WidgetDataProvidingConfig": { "fields": {
		      "attribute": { "type": "string", "required": true },
		      "schemaName": { "type": "string", "required": true },
		      "aggregation": { "type": "object", "required": true, "shape": {
		        "column": { "type": "AggregationFunctionColumn", "required": true }
		      }}
		    }}
		  }}
		}
		""";

	private static async Task<PageValidateResponse> CallAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string body,
		string? resources = null) {
		var args = new Dictionary<string, object?> {
			["body"] = body
		};
		if (resources != null) {
			args["resources"] = resources;
		}
		CallToolResult callResult = await session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = args
			},
			cancellationToken);
		callResult.IsError.Should().NotBeTrue(
			because: "validate-page should return a structured tool result, not a protocol-level error");
		return EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(callResult);
	}

	[Test]
	[Description("Returns valid=true for a well-formed mobile JSON body with allowed sections only.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts a valid mobile JSON body")]
	[AllureDescription("Verifies that validate-page returns valid=true for a plain-JSON mobile body with no disallowed keys.")]
	public async Task PageValidateTool_Should_Return_Valid_For_Well_Formed_Mobile_Body() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBody = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBody);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a well-formed mobile JSON body with no disallowed keys should pass validation");
		response.Validation.ContentOk.Should().BeTrue(
			because: "mobile body with allowed sections only should pass content validation");
	}

	[Test]
	[Description("ENG-95827: returns valid=false for a mobile JSON body that authors a second crt.Scaffold. Every mobile template already provides the Scaffold root, and a page-authored one shadows the native element so the navigation bar and page body come from the wrong place. The invariant previously travelled only as prose (the conversion guide's constraints and the crt.Scaffold registry description) with nothing enforcing it.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a mobile body that authors a second Scaffold")]
	[AllureDescription("Sends a mobile JSON body whose viewConfigDiff inserts an element of type crt.Scaffold and verifies validate-page returns valid=false with an error naming the type, proving the single-Scaffold rule is enforced end-to-end instead of being stated as advisory guidance.")]
	public async Task PageValidateTool_Should_Reject_Mobile_Body_Authoring_A_Second_Scaffold() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithSecondScaffold = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "MyScaffold", "parentName": "", "propertyName": "items",
			      "values": { "type": "crt.Scaffold" } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session, context.CancellationTokenSource.Token, mobileBodyWithSecondScaffold);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a second Scaffold shadows the template-provided root, so the write must be refused rather than merely discouraged in guidance");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().Contain(e => e.Contains("crt.Scaffold"),
			because: "the caller has to be told which element is the offending one to be able to fix the body");
	}

	[Test]
	[Description("ENG-95827: a component type absent from BOTH the mobile and the web registry is reported as a warning and does not block the write. It must not block, because a custom mobile component registered in the caller's own package is legitimately absent from the registry; it must not stay silent either, because a misspelled or invented type produces the same shape and used to reach the save with no diagnostic at all.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns without blocking for a type in neither registry")]
	[AllureDescription("Sends a mobile body inserting a component type present in neither registry and verifies validate-page still returns valid=true while surfacing a warning that names the type, so a typo is visible without refusing a legitimate custom component.")]
	public async Task PageValidateTool_Should_Warn_Without_Blocking_For_Type_In_Neither_Registry() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithUnknownType = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "UsrProbeWidget", "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "abc.NotARealComponentType" } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session, context.CancellationTokenSource.Token, mobileBodyWithUnknownType);

		// Assert
		response.Valid.Should().BeTrue(
			because: "an unrecognised type may be a package-registered custom component, so it is advisory and must never refuse the write");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Warnings.Should().Contain(w => w.Contains("abc.NotARealComponentType") && w.Contains("NEITHER"),
			because: "the previously silent case has to name the type so a typo is distinguishable from a deliberate custom component");
	}

	[Test]
	[Description("validate-page blocks a mobile metric whose aggregation column has no expression.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a mobile metric whose providing cannot produce a value")]
	[AllureDescription("Sends a mobile body with the old document's metric shape and verifies validate-page blocks it and names the missing path.")]
	public async Task PageValidateTool_Should_Reject_Mobile_Indicator_Widget_Without_Executable_Providing() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithDeadMetric = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "TotalIndicator", "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.IndicatorWidget",
			                  "config": { "title": "Total",
			                              "layout": { "color": "green" },
			                              "text": { "template": "{0}", "metricMacros": "{0}" },
			                              "data": { "providing": { "schemaName": "Contact",
			                                                       "aggregation": { "column": { "columnPath": "Id" } } } } } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(
			context.Session, context.CancellationTokenSource.Token, mobileBodyWithDeadMetric);

		// Assert
		response.Valid.Should().BeFalse(
			because: "this shape cannot render a value");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().Contain(
			e => e.Contains("config.data.providing.aggregation.column.expression") && !e.Contains("config.layout"),
			because: "the missing path is named");
	}

	[Test]
	[Description("Returns valid=false for a mobile JSON body whose viewConfigDiff trips the Creatio differ: a child insert targets a parent slot (itemLayout) the in-diff parent does not declare, so the differ raises the not-a-container error via MobileDiffApplyValidator.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a mobile body that trips the differ (not a container)")]
	[AllureDescription("Sends a mobile JSON body whose viewConfigDiff inserts a crt.ListItem into an itemLayout slot the parent crt.List never declares, and verifies validate-page surfaces the server-faithful 'is not a container for other items' differ error end-to-end.")]
	public async Task PageValidateTool_Should_Reject_Mobile_Body_That_Trips_The_Differ() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithBadDiff = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "ProductsList", "parentName": "ProductsListContainer", "propertyName": "items",
			      "values": { "type": "crt.List", "items": "$ProductsList" } },
			    { "operation": "insert", "name": "ProductsList_ListItem", "parentName": "ProductsList", "propertyName": "itemLayout",
			      "values": { "type": "crt.ListItem", "title": "$PDS_Name" } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithBadDiff);

		// Assert
		response.Valid.Should().BeFalse(
			because: "the parent crt.List does not declare an 'itemLayout' slot, so the Creatio differ rejects the child insert");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().NotBeNullOrEmpty(
			because: "the differ failure must be surfaced as an actionable validation error");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("ProductsList") && e.Contains("is not a container for other items"),
			because: "validate-page must surface the server-faithful differ exception so the agent fixes the diff before writing");
	}

	[Test]
	[Description("ENG-95429: returns valid=false for a mobile JSON body whose viewConfigDiff insert declares its component type on the operation object instead of inside 'values'. The Creatio differ builds the element from 'values' only, so the type is dropped and the page would persist a button that never renders while the write reports success.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a mobile insert whose type sits outside values")]
	[AllureDescription("Sends the ENG-95429 shape — a run-process button whose 'type' is a sibling of 'values' rather than a member of it — and verifies validate-page blocks it end-to-end instead of accepting an unrenderable element.")]
	public async Task PageValidateTool_Should_Reject_Mobile_Insert_With_Type_Outside_Values() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithMisplacedType = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "RunProcessButton", "type": "crt.Button",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "clicked": { "request": "crt.RunBusinessProcessRequest",
			                               "params": { "processName": "UsrSomeProcess", "processRunType": "RegardlessOfThePage" } } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithMisplacedType);

		// Assert
		response.Valid.Should().BeFalse(
			because: "the differ discards an operation-level type, so the write would persist a button the mobile runtime cannot render");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().NotBeNullOrEmpty(
			because: "the misplaced type must be surfaced as an actionable validation error");
		response.Validation.Errors!.Should().Contain(
			e => e.Contains("RunProcessButton") && e.Contains("values"),
			because: "validate-page must name the element and point at 'values' so the agent fixes the insert before writing");
	}

	[Test]
	[Description("ENG-95822: validate-page (the pre-flight the agent runs before update-page) rejects a ForTheSelectedPage run-process button that omits recordIdProcessParameterName — the record is never handed to the process. Proves the offline structural gate now reaches validate-page too, so a green pre-flight cannot misread as 'the button is wired'.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a ForTheSelectedPage run-process button without recordIdProcessParameterName")]
	[AllureDescription("Sends a mobile body with a crt.RunBusinessProcessRequest button that sets processName + processRunType=ForTheSelectedPage but omits recordIdProcessParameterName, and verifies validate-page returns valid=false with an error naming the button and the missing key.")]
	public async Task PageValidateTool_Should_Reject_ForTheSelectedPage_RunProcess_Button_Without_RecordId() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBody = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "RunProcessButton",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.Button",
			                  "clicked": { "request": "crt.RunBusinessProcessRequest",
			                               "params": { "processName": "UsrCarRentalOrder_StartProcess", "processRunType": "ForTheSelectedPage" } } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBody);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a ForTheSelectedPage button that hands no record to the process must fail the pre-flight (ENG-95822)");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().Contain(
			e => e.Contains("RunProcessButton") && e.Contains("recordIdProcessParameterName"),
			because: "validate-page must name the button and the missing record-binding key so the agent fixes it before writing");
	}

	[Test]
	[Description("A mobile body whose insert declares no component type anywhere passes validation but comes back with the advisory. One of the end-to-end proofs that a warning raised by ValidateMobilePage reaches Validation.Warnings on a MOBILE body; the Scaffold/actions case below covers the same wire.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page surfaces a mobile warning without blocking")]
	[AllureDescription("Sends a mobile body with an insert that carries element properties but no type, and verifies validate-page returns valid=true with the typeless-element warning present.")]
	public async Task PageValidateTool_Should_Surface_Mobile_Warning_Without_Blocking() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithTypelessInsert = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "MysteryElement",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "visible": true } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithTypelessInsert);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a missing type is advisory — it is not provably a misplacement, so it must not block the write");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Warnings.Should().Contain(w => w.Contains("MysteryElement"),
			because: "the mobile warning wire must be proven end to end, not only in unit scope");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "nothing in this body is a blocking defect");
	}

	[Test]
	[Description("ENG-95429: a well-formed crt.Button insert into Scaffold/actions passes validation (valid=true) but comes back with the placement warning. This is the body a coding agent actually produced; the type-placement rule correctly stays silent on it, so the slot advisory is the only thing that can steer the author to a placement the mobile designer canvas can show.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page warns about a mobile button in the Scaffold actions slot")]
	[AllureDescription("Sends the stand-verified ENG-95429 body — type inside values, correct operation case, inserted into Scaffold/actions — and verifies validate-page accepts it but returns the non-blocking placement warning pointing at a page container's items with a layoutConfig.")]
	public async Task PageValidateTool_Should_Warn_About_Mobile_Button_In_Scaffold_Actions() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithButtonInActions = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "RunProcessButton",
			      "parentName": "Scaffold", "propertyName": "actions",
			      "values": { "type": "crt.Button",
			                  "clicked": { "request": "crt.RunBusinessProcessRequest",
			                               "params": { "processName": "UsrSomeProcess",
			                                           "processRunType": "RegardlessOfThePage" } } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithButtonInActions);

		// Assert
		response.Valid.Should().BeTrue(
			because: "the placement is undiscoverable in the designer, not invalid — the rule steers rather than refuses");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Warnings.Should().NotBeNullOrEmpty(
			because: "the whole point of the rule is that this body is otherwise clean and would pass unremarked");
		response.Validation.Warnings!.Should().Contain(
			w => w.Contains("RunProcessButton") && w.Contains("layoutConfig"),
			because: "the agent must reach the working placement from the warning alone, without another round-trip");
	}

	[Test]
	[Description("ENG-95429: a merge that authors a button inside values.actions is REJECTED end to end. Verified on a stand before the rule existed - the write succeeded, the operation persisted in the page body, and the button appeared zero times in the server-merged viewConfig, because the differ strips a slot the target already populates. The slot-placement rule cannot see this shape: it matches insert only.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects a mobile merge that authors children in a Scaffold slot")]
	[AllureDescription("Sends the stand-verified merge shape - a crt.Button nested in values.actions of a merge on Scaffold - and verifies validate-page refuses it with an error naming the slot and the child that would go missing.")]
	public async Task PageValidateTool_Should_Reject_Mobile_Merge_Authoring_Children_In_Slot() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithMergeAuthoredButton = """
			{
			  "viewConfigDiff": [
			    { "operation": "merge", "name": "Scaffold",
			      "values": { "actions": [ { "type": "crt.Button", "name": "UsrMergeProbeButton",
			                                 "clicked": { "request": "crt.SaveRecordRequest" } } ] } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithMergeAuthoredButton);

		// Assert
		response.Valid.Should().BeFalse(
			because: "the elements are provably never created, so accepting the body would let the silent failure through again");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().Contain(
			e => e.Contains("UsrMergeProbeButton") && e.Contains("actions"),
			because: "the author must see which child goes missing and from which slot, not just that the merge is wrong");
	}

	[Test]
	[Description("Companion to the merge-slot rejection: a merge that sets only scalar properties stays valid end to end. This is the shape the mobile designer emits throughout a real page, so a false positive here would refuse almost every mobile write.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts a mobile merge that sets scalar properties")]
	[AllureDescription("Sends a layoutConfig-only merge taken from a real mobile page body and verifies validate-page accepts it, proving the merge-slot rule is scoped to authored child elements.")]
	public async Task PageValidateTool_Should_Accept_Mobile_Merge_Of_Scalar_Properties() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithScalarMerge = """
			{
			  "viewConfigDiff": [
			    { "operation": "merge", "name": "AreaProfileContainer",
			      "values": { "layoutConfig": { "column": 1, "colSpan": 1, "row": 1, "rowSpan": 1 } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithScalarMerge);

		// Assert
		response.Valid.Should().BeTrue(
			because: "an ordinary property merge must stay writable - the rule targets authored child elements only");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().BeNullOrEmpty(
			because: "the everyday designer-emitted merge must reach the save path with nothing to fix");
		response.Validation.Warnings.Should().BeNullOrEmpty(
			because: "a warning on the everyday designer-emitted merge would still push the agent to rewrite correct code");
	}

	[Test]
	[Description("ENG-95347: returns valid=true for a mobile list body whose item-scope attributes are declared ONLY inside the collection attribute's nested viewModelConfig.attributes map and bound from the list's itemLayout. Before this fix the binding validator collected only top-level attribute names, rejected this body as undeclared, and pushed authors to re-declare the attributes at page root — creating the duplicate declarations that break mobile-runtime saves.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts itemLayout bindings to nested item-scope attributes")]
	[AllureDescription("Sends a mobile list body where the itemLayout binds to an attribute declared only in the collection attribute's viewModelConfig.attributes, and verifies validate-page returns valid=true end-to-end with no undeclared-binding error.")]
	public async Task PageValidateTool_Should_Accept_ItemLayout_Binding_To_Nested_Collection_Attribute() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithNestedItemScopeAttributes = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "SimilarLeadList",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.List", "items": "$SimilarLeadList",
			                  "itemLayout": { "type": "crt.ListItem", "title": "$SimilarLeadListDS_LeadName" } } }
			  ],
			  "viewModelConfigDiff": [
			    { "operation": "merge", "path": ["attributes"],
			      "values": {
			        "SimilarLeadList": {
			          "type": "crt.CollectionDataSource",
			          "viewModelConfig": {
			            "attributes": {
			              "SimilarLeadListDS_LeadName": { "modelConfig": { "path": "LeadName" } }
			            }
			          }
			        }
			      } }
			  ],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithNestedItemScopeAttributes);

		// Assert
		response.Valid.Should().BeTrue(
			because: "SimilarLeadListDS_LeadName is declared in the collection attribute's nested viewModelConfig.attributes — the item scope the itemLayout binding resolves against at mobile runtime — so no root-level duplicate declaration is required");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().BeNullOrEmpty(
			because: "a correctly-nested item-scope declaration must not be reported as an undeclared binding");
	}

	[Test]
	[Description("ENG-95347 counterpart guard: returns valid=false when the itemLayout binds to a name absent from BOTH the root attributes map and the collection attribute's nested viewModelConfig.attributes — accepting nested declarations must not turn the undeclared-binding check off.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page still rejects an itemLayout binding to an undeclared attribute")]
	[AllureDescription("Sends the same nested-declaration mobile list body but binds the itemLayout title to a name declared nowhere, and verifies validate-page returns valid=false with the undeclared-binding error naming it.")]
	public async Task PageValidateTool_Should_Reject_ItemLayout_Binding_To_Undeclared_Nested_Attribute() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithUndeclaredNestedBinding = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "SimilarLeadList",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.List", "items": "$SimilarLeadList",
			                  "itemLayout": { "type": "crt.ListItem", "title": "$SimilarLeadListDS_NotDeclared" } } }
			  ],
			  "viewModelConfigDiff": [
			    { "operation": "merge", "path": ["attributes"],
			      "values": {
			        "SimilarLeadList": {
			          "type": "crt.CollectionDataSource",
			          "viewModelConfig": {
			            "attributes": {
			              "SimilarLeadListDS_LeadName": { "modelConfig": { "path": "LeadName" } }
			            }
			          }
			        }
			      } }
			  ],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithUndeclaredNestedBinding);

		// Assert
		response.Valid.Should().BeFalse(
			because: "SimilarLeadListDS_NotDeclared is declared neither at the root attributes map nor in the nested item-scope attributes, so the binding cannot resolve at mobile runtime");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().Contain(
			e => e.Contains("SimilarLeadListDS_NotDeclared"),
			because: "the undeclared-binding error must name the attribute so the agent can fix the declaration before writing");
	}

	[Test]
	[Description("ENG-101924: a binding in a property the mobile registry does not declare for the type is not reported as undeclared. The property name is made up so that no registry release can declare it (crt.List.selectionState, used before, is declared since the multi-select release, ENG-107609).")]
	[AllureTag(ToolName)]
	[AllureName("validate-page skips a binding in a property the mobile registry does not declare")]
	[AllureDescription("Sends a mobile body whose crt.List binds a property the registry does not declare to an undeclared attribute, and verifies validate-page does not report that binding.")]
	public async Task PageValidateTool_Should_Skip_Binding_In_Property_The_Registry_Does_Not_Declare() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "LeadList", "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.List", "usrNotARuntimeInput": "$LeadList_NotARuntimeInput" } }
			  ],
			  "viewModelConfigDiff": [
			    { "operation": "merge", "path": ["attributes"], "values": { "UsrName": {} } }
			  ],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, body);

		// Assert
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		(response.Validation!.Errors ?? []).Should().NotContain(
			e => e.Contains("LeadList_NotARuntimeInput"),
			because: "the mobile runtime never reads a property its registry does not declare, so a binding there cannot break the page");
	}

	[Test]
	[Description("ENG-101924 counterpart guard: an input the registry declares for the type (crt.List.visible, inherited from baseInputs) bound to an undeclared attribute is still reported, so narrowing the check does not turn it off.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page still rejects a declared input bound to an undeclared attribute")]
	[AllureDescription("Sends a mobile body whose crt.List binds visible to an attribute declared nowhere, and verifies validate-page returns valid=false naming it.")]
	public async Task PageValidateTool_Should_Reject_Declared_Input_Bound_To_Undeclared_Attribute() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string body = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "UsrList", "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.List", "visible": "$UsrMissing" } }
			  ],
			  "viewModelConfigDiff": [
			    { "operation": "merge", "path": ["attributes"], "values": { "UsrName": {} } }
			  ],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, body);

		// Assert
		response.Valid.Should().BeFalse(
			because: "visible is an input the mobile runtime reads, so a binding to a missing attribute is an error");
		response.Validation!.Errors.Should().Contain(
			e => e.Contains("UsrMissing"),
			because: "the undeclared-binding error must name the attribute so the agent can declare it");
	}

	[Test]
	[Description("ENG-95429 regression guard: returns valid=true for the CORRECTED mobile insert — byte-for-byte the rejected body above except that 'type' sits inside 'values' — so the new type-placement rule cannot false-positive on the canonical shape agents are told to emit. Keeping the pair a pure A/B means only the type placement can explain the differing verdicts.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts a mobile insert whose type sits inside values")]
	[AllureDescription("Sends the corrected ENG-95429 shape (type inside 'values', everything else identical to the rejected body) and verifies validate-page accepts it end-to-end with no errors.")]
	public async Task PageValidateTool_Should_Accept_Mobile_Insert_With_Type_Inside_Values() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithCorrectType = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "RunProcessButton",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "type": "crt.Button",
			                  "clicked": { "request": "crt.RunBusinessProcessRequest",
			                               "params": { "processName": "UsrSomeProcess", "processRunType": "RegardlessOfThePage" } } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithCorrectType);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a type inside 'values' is exactly what the differ applies, so the canonical shape must keep passing");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.Errors.Should().BeNullOrEmpty(
			because: "the type-placement rule must not fire on a correctly authored insert");
		response.Validation.Warnings.Should().BeNullOrEmpty(
			because: "the canonical shape must come back completely clean — a warning here would still push the agent to 'fix' correct code");
	}

	[Test]
	[Description("Returns valid=true for a mobile JSON body whose viewModelConfigDiff is the ENG-94101 insert-delta shape: an 'insert' appends a new entry into a template-owned array (Items.modelConfig.filterAttributes) rather than a root merge replacing it. Proves the new merge+insert diff contract validates through the real MCP wire — the apply-oracle seeds a container at the insert path so a template-owned-array append does not false-positive as not-a-container.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page accepts the ENG-94101 template-array insert-delta shape")]
	[AllureDescription("Sends a mobile JSON body whose viewModelConfigDiff appends a filter entry via an insert at the array's own path (no own base section) and verifies validate-page accepts it end-to-end — the observable output shape the converter now emits.")]
	public async Task PageValidateTool_Should_Accept_Mobile_Body_With_TemplateArray_InsertDelta() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithInsertDelta = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [
			    { "operation": "insert", "path": ["attributes","Items","modelConfig","filterAttributes"],
			      "values": { "name": "QuickFilter_x_Items", "loadOnChange": true } }
			  ],
			  "modelConfigDiff": []
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithInsertDelta);

		// Assert
		response.Valid.Should().BeTrue(
			because: "an insert appending to a template-owned array is the ENG-94101 contract; the oracle seeds the container path so it resolves instead of false-positiving as not-a-container");
		response.Validation.Should().NotBeNull(
			because: "validation details are always included in the response");
		response.Validation!.ContentOk.Should().BeTrue(
			because: "the insert-delta shape is a valid mobile data-section diff and must pass content validation");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "no error should be reported for the canonical template-array insert-delta the converter now emits");
	}

	[Test]
	[Description("Returns valid=false for a mobile JSON body that contains a 'validators' section.")]
	[AllureTag(ToolName)]
	[AllureName("validate-page rejects mobile body with 'validators' key")]
	[AllureDescription("Verifies that validate-page rejects a mobile body that contains the 'validators' key.")]
	public async Task PageValidateTool_Should_Reject_Mobile_Body_With_Validators() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithValidators = """
			{
			  "viewConfigDiff": [],
			  "validators": {}
			}
			""";

		// Act
		PageValidateResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token, mobileBodyWithValidators);

		// Assert
		response.Valid.Should().BeFalse(
			because: "mobile pages do not support the 'validators' key");
		response.Validation.ContentOk.Should().BeFalse(
			because: "the 'validators' key is disallowed in mobile page bodies");
	}

}
