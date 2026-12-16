using System.Collections.Generic;
using System.Linq;
using System.Text;
using Acornima.Ast;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
internal class PageBodyAstLinterQualityTests {

	#region Helpers

	private static IReadOnlyList<PageBodyLintFinding> LintBody(string body) {
		PageBodySyntaxValidationResult result = PageBodySyntaxValidator.ValidateAndParse(body, out Script ast);
		result.IsValid.Should().BeTrue(because: "lint fixtures must be syntactically valid JavaScript");
		return PageBodyAstLinter.Lint(ast);
	}

	private static List<PageBodyLintFinding> Findings(string body, string rule) =>
		LintBody(body).Where(f => f.Rule == rule).ToList();

	// A page whose sections are the given JavaScript fragments.
	private static string Page(string handlers = "[]", string converters = "{}", string validators = "{}",
		string viewConfigDiff = "[]") =>
		"define(\"UsrTest_FormPage\", [], function() { return { "
		+ "viewConfigDiff: " + viewConfigDiff + ", viewModelConfigDiff: [], modelConfigDiff: [], "
		+ "handlers: " + handlers + ", converters: " + converters + ", validators: " + validators + " }; });";

	private static string Handler(string request, string body) =>
		"{ request: \"" + request + "\", handler: async (request, next) => {\n" + body + "\nreturn next?.handle(request);\n} }";

	private static string Lines(int count) {
		StringBuilder builder = new();
		for (int i = 0; i < count; i++) {
			builder.Append("const v").Append(i).Append(" = ").Append(i).Append(";\n");
		}
		return builder.ToString();
	}

	#endregion

	#region function-too-long

	[Test]
	[Description("A handler longer than the function-length limit raises a function-too-long warning that states its length and the limit")]
	public void Lint_ShouldWarnFunctionTooLong_WhenHandlerExceedsLimit() {
		// Arrange
		string body = Page("[" + Handler("usr.LongRequest", Lines(PageBodyAstLinter.MaxFunctionLines)) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFunctionTooLong);

		// Assert
		findings.Should().ContainSingle(because: "exactly one function in the page is over the limit");
		findings[0].Severity.Should().Be(LintSeverity.Warning, because: "a long function works and must not block the save");
		findings[0].Message.Should().Contain($"is {PageBodyAstLinter.MaxFunctionLines + 4} lines long (limit {PageBodyAstLinter.MaxFunctionLines})",
			because: "the reader needs the measured length beside the threshold to know how far to cut");
	}

	[Test]
	[Description("A handler within the function-length limit raises no function-too-long warning")]
	public void Lint_ShouldNotWarnFunctionTooLong_WhenHandlerWithinLimit() {
		// Arrange
		string body = Page("[" + Handler("usr.ShortRequest", Lines(10)) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFunctionTooLong);

		// Assert
		findings.Should().BeEmpty(because: "a 13-line handler is well under the limit");
	}

	#endregion

	#region handler-too-many-nested-functions

	[Test]
	[Description("A handler declaring more named functions than the limit raises a warning naming them")]
	public void Lint_ShouldWarnNestedFunctions_WhenHandlerDeclaresTooMany() {
		// Arrange
		string helpers = "const a = () => 1; const b = () => 2; function c() { return 3; } const d = function() { return 4; };";
		string body = Page("[" + Handler("usr.NestedRequest", helpers) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleHandlerTooManyNestedFunctions);

		// Assert
		findings.Should().ContainSingle(because: "four named functions exceed the limit of three");
		findings[0].Message.Should().Contain("declares 4 functions inside its body (limit 3): a, b, c, d",
			because: "the warning must state the count beside the limit and name the helpers to move");
	}

	[Test]
	[Description("Inline callbacks do not count as nested helpers, so a handler with three helpers and callbacks raises no warning")]
	public void Lint_ShouldNotWarnNestedFunctions_WhenOnlyCallbacksExceedLimit() {
		// Arrange
		string code = "const a = () => 1; const b = () => 2; const c = () => 3; "
			+ "const ids = [1, 2].map(x => x).filter(x => x).map(function(x) { return x; });";
		string body = Page("[" + Handler("usr.CallbackRequest", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleHandlerTooManyNestedFunctions);

		// Assert
		findings.Should().BeEmpty(because: "three named helpers are at the limit and inline callbacks are not helpers");
	}

	#endregion

	#region duplicate-function-in-page

	[Test]
	[Description("The same helper body declared in two handlers raises a duplicate warning even when the copies have different names")]
	public void Lint_ShouldWarnDuplicateFunction_WhenTwoHandlersDeclareSameHelper() {
		// Arrange
		string first = Handler("usr.First", "const idOf = (v) => v && v.value ? v.value : v; idOf(1);");
		string second = Handler("usr.Second", "const lookupId = (v) => v && v.value ? v.value : v; lookupId(2);");
		string body = Page("[" + first + "," + second + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDuplicateFunctionInPage);

		// Assert
		findings.Should().ContainSingle(because: "one helper is copied once");
		findings[0].Message.Should().Contain("`lookupId` repeats the body of `idOf`",
			because: "the warning must point from the copy to the original");
	}

	[Test]
	[Description("A helper that reads its own handler's variables is a binding of that handler, so its copies in other handlers raise no duplicate warning")]
	public void Lint_ShouldNotWarnDuplicateFunction_WhenHelperUsesHandlerVariables() {
		// Arrange
		string wrapper = "const { $context, scopes } = request; "
			+ "const process = (config) => sdk.HandlerChainService.instance.process({ ...config, $context, scopes: [...scopes] }); "
			+ "await process({ type: \"usr.Other\" });";
		string body = Page("[" + Handler("usr.First", wrapper) + "," + Handler("usr.Second", wrapper) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDuplicateFunctionInPage);

		// Assert
		findings.Should().BeEmpty(
			because: "the wrapper closes over the handler's $context and scopes and cannot move to a module unchanged");
	}

	[Test]
	[Description("Two `function name() {}` helpers with one body, declared directly in two handlers, raise a duplicate warning")]
	public void Lint_ShouldWarnDuplicateFunction_WhenTwoHandlersDeclareSameFunctionDeclaration() {
		// Arrange
		string first = Handler("usr.First", "function fmt(v) { return v && v.value ? v.value : v; } fmt(1);");
		string second = Handler("usr.Second", "function fmt2(v) { return v && v.value ? v.value : v; } fmt2(2);");
		string body = Page("[" + first + "," + second + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDuplicateFunctionInPage);

		// Assert
		findings.Should().ContainSingle(because: "a function declaration in a handler body is a helper of that handler, not a nested one");
	}

	[Test]
	[Description("Helpers with different bodies, and copies of a trivial helper, raise no duplicate warning")]
	public void Lint_ShouldNotWarnDuplicateFunction_WhenBodiesDifferOrAreTrivial() {
		// Arrange
		string first = Handler("usr.First", "const idOf = (v) => v && v.value ? v.value : v; const same = (v) => v;");
		string second = Handler("usr.Second", "const nameOf = (v) => v && v.displayValue ? v.displayValue : v; const same = (v) => v;");
		string body = Page("[" + first + "," + second + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDuplicateFunctionInPage);

		// Assert
		findings.Should().BeEmpty(because: "different bodies are different helpers, and `v => v` is too small to move");
	}

	[TestCase("v && v.status && v.status.value === \"a\"", "v && v.status && v.status.value !== \"a\"")]
	[TestCase("v && v.status && v.status.value", "v || v.status || v.status.value")]
	[TestCase("v.count + v.extra + v.base", "v.count - v.extra - v.base")]
	[TestCase("{ let n = v.count; n += v.extra; return n; }", "{ let n = v.count; n -= v.extra; return n; }")]
	[TestCase("{ const n = v.count; return n + v.extra; }", "{ let n = v.count; return n + v.extra; }")]
	[TestCase("!v.status && !v.status.value && v.x", "-v.status && -v.status.value && v.x")]
	[TestCase("{ let n = v.count; n++; return n; }", "{ let n = v.count; n--; return n; }")]
	[TestCase("`${v.status.value} open ${v.x}`", "`${v.status.value} closed ${v.x}`")]
	[Description("Two helpers that differ only in an operator, a declaration kind or template text have different logic and raise no duplicate warning")]
	public void Lint_ShouldNotWarnDuplicateFunction_WhenHelpersDifferOnlyInOperator(string firstBody, string secondBody) {
		// Arrange
		string first = Handler("usr.First", "const isOpen = (v) => " + firstBody + "; isOpen(1);");
		string second = Handler("usr.Second", "const isClosed = (v) => " + secondBody + "; isClosed(2);");
		string body = Page("[" + first + "," + second + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDuplicateFunctionInPage);

		// Assert
		findings.Should().BeEmpty(
			because: "merging helpers with opposite operators would silently change what the page does");
	}

	[Test]
	[Description("Two helpers with one body, operators included, still raise a duplicate warning")]
	public void Lint_ShouldWarnDuplicateFunction_WhenHelpersShareOperators() {
		// Arrange
		string first = Handler("usr.First", "const isOpen = (v) => v && v.status && v.status.value !== \"a\"; isOpen(1);");
		string second = Handler("usr.Second", "const notA = (v) => v && v.status && v.status.value !== \"a\"; notA(2);");
		string body = Page("[" + first + "," + second + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDuplicateFunctionInPage);

		// Assert
		findings.Should().ContainSingle(because: "keeping operators in the shape must not hide real copies");
	}

	#endregion

	#region catch-log-only

	[TestCase("catch (e) { console.error(e); }")]
	[TestCase("catch (e) { }")]
	[TestCase("catch { console.warn(\"failed\"); console.log(\"x\"); }")]
	[Description("A catch block that is empty or only writes to the console raises a catch-log-only warning")]
	public void Lint_ShouldWarnCatchLogOnly_WhenCatchOnlyLogs(string catchClause) {
		// Arrange
		string body = Page("[" + Handler("usr.Save", "try { await request.$context.save(); } " + catchClause) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleCatchLogOnly);

		// Assert
		findings.Should().ContainSingle(because: "the error is swallowed and the page carries on");
	}

	[Test]
	[Description("A catch block that reports the error to the user raises no catch-log-only warning")]
	public void Lint_ShouldNotWarnCatchLogOnly_WhenCatchHandlesError() {
		// Arrange
		string code = "try { await request.$context.save(); } catch (e) { console.error(e); "
			+ "await request.$context.executeRequest({ type: \"crt.ShowDialogRequest\" }); return; }";
		string body = Page("[" + Handler("usr.Save", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleCatchLogOnly);

		// Assert
		findings.Should().BeEmpty(because: "the catch block does more than log: it shows a dialog and stops");
	}

	#endregion

	#region catch-discards-error

	[TestCase("catch (e) { return { success: false }; }")]
	[TestCase("catch (e) { return null; }")]
	[TestCase("catch { return false; }")]
	[TestCase("catch (e) { state = { success: false }; }")]
	[TestCase("catch (e) { await retry(); }")]
	[TestCase("catch (e) { await session.logout(); }")]
	[TestCase("catch (e) { return { e: false }; }")]
	[TestCase("catch (e) { return cfg.e; }")]
	[TestCase("catch (e) { items.forEach((e) => use(e)); return null; }")]
	[Description("A catch block that drops the error - not rethrown, logged, shown or passed on - raises a catch-discards-error warning")]
	public void Lint_ShouldWarnCatchDiscardsError_WhenTheErrorIsDropped(string catchClause) {
		// Arrange
		string body = Page("[" + Handler("usr.Load", "let state; try { await load(); } " + catchClause) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleCatchDiscardsError);

		// Assert
		findings.Should().ContainSingle(because: "nobody can tell why the operation failed");
		findings[0].Severity.Should().Be(LintSeverity.Warning, because: "code-quality rules never block a save");
	}

	[TestCase("catch (e) { console.error(e); return null; }")]
	[TestCase("catch (e) { throw e; }")]
	[TestCase("catch (e) { return { success: false, error: e }; }")]
	[TestCase("catch (e) { showMessage(request, \"Load failed\"); }")]
	[TestCase("catch (e) { helper.showInformationDialog({ message: \"x\" }); }")]
	[TestCase("catch (e) { logger.warn(\"load failed\"); return null; }")]
	[TestCase("catch (e) { throw new Error(\"load failed\"); }")]
	[TestCase("catch (e) { console.error(e); }")]
	[TestCase("catch { await request.$context.executeRequest({ type: \"crt.ShowDialogRequest\", $context: request.$context }); }")]
	[TestCase("catch ({ message }) { return { success: false, error: message }; }")]
	[TestCase("catch (e) { await new sdk.DialogService().open({ message: \"Load failed\", actions: [] }); }")]
	[Description("A catch block that logs, rethrows, shows a message or passes the error on raises no catch-discards-error warning; a log-only one stays catch-log-only")]
	public void Lint_ShouldNotWarnCatchDiscardsError_WhenTheErrorIsKept(string catchClause) {
		// Arrange
		string body = Page("[" + Handler("usr.Load", "try { await load(); } " + catchClause) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleCatchDiscardsError);

		// Assert
		findings.Should().BeEmpty(because: "the error reaches the log, the user or the caller");
	}

	#endregion

	#region rights-read-not-batched

	private const string RightsWrapper = "async function readRights(codes) { return new sdk.RightsService().getCanExecuteOperations(codes); } ";

	[TestCase(RightsWrapper + "async function a() { return readRights([\"A\"]); } async function b() { return readRights([\"B\"]); }")]
	[TestCase("const s = new sdk.RightsService(); async function a() { return s.getCanExecuteOperation(\"A\"); } "
		+ "async function b() { return s.getCanExecuteOperation(\"B\"); }")]
	[Description("Rights read at two places of a module - a wrapper called twice, or two direct calls - raise one rights-read-not-batched warning")]
	public void LintClientModule_ShouldWarnRightsReadNotBatched_WhenRightsAreReadTwice(string code) {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Module(code));

		// Assert
		findings.Should().ContainSingle(f => f.Rule == PageBodyAstLinter.RuleRightsReadNotBatched,
			because: "each read is a server request; one batched call answers them all")
			.Which.Message.Should().Contain("2 separate server calls");
	}

	[TestCase(RightsWrapper + "async function a() { return readRights([\"A\", \"B\"]); }")]
	[TestCase("async function applyRights() { const read = () => new sdk.RightsService().getCanExecuteOperations([\"A\", \"B\"]); return read(); } async function init() { return applyRights(); }")]
	[TestCase("const s = new sdk.RightsService(); async function readRights(codes, n) { try { return await s.getCanExecuteOperations(codes); } catch (e) { if (n < 2) { return readRights(codes, n + 1); } throw e; } } async function init() { return readRights([\"A\"], 0); }")]
	[TestCase("const s = new sdk.RightsService(); async function load() { return s.getCanExecuteOperations([\"A\", \"B\"]); } async function a() { await model.load(); await model.load(); return load(); }")]
	[TestCase("const s = new sdk.RightsService(); async function read(c) { return s.getCanExecuteOperations(c); } async function readAll() { return read([\"A\", \"B\"]); } async function a() { return readAll(); }")]
	[TestCase("async function a() { return new sdk.RightsService().getCanExecuteOperations([\"A\", \"B\"]); }")]
	[Description("One server request for rights - direct, through a wrapper called once, a nested helper, a recursive retry, a helper sharing a member's name or a chain of helpers - raises no warning")]
	public void LintClientModule_ShouldNotWarnRightsReadNotBatched_WhenReadOnce(string code) {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Module(code));

		// Assert
		findings.Should().NotContain(f => f.Rule == PageBodyAstLinter.RuleRightsReadNotBatched,
			because: "the page asks the server once");
	}

	[TestCase("const s = new sdk.RightsService(); async function read(c) { return s.getCanExecuteOperations(c); } async function readAll() { return read([\"A\"]); } async function a() { await readAll(); return readAll(); }")]
	[TestCase("const s = new sdk.RightsService(); async function readBoth() { await s.getCanExecuteOperation(\"A\"); return s.getCanExecuteOperation(\"B\"); } async function a() { return readBoth(); }")]
	[TestCase("const s = new sdk.RightsService(); async function a(codes) { for (const code of codes) { await s.getCanExecuteOperation(code); } }")]
	[TestCase("const s = new sdk.RightsService(); async function readRight(code) { return s.getCanExecuteOperation(code); } async function a(codes) { return Promise.all(codes.map(readRight)); }")]
	[Description("rights-read-not-batched counts server requests: a chain called twice, two reads in one helper, a read per item in a loop or through map")]
	public void LintClientModule_ShouldCountRightsServerRequests(string code) {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Module(code));

		// Assert
		findings.Should().ContainSingle(f => f.Rule == PageBodyAstLinter.RuleRightsReadNotBatched,
			because: "the module asks the server twice").Which.Message.Should().Contain("2 separate server calls");
	}

	[Test]
	[Description("Rights read in two handlers of a page section raise one rights-read-not-batched warning")]
	public void Lint_ShouldWarnRightsReadNotBatched_InAPageSection() {
		// Arrange
		string body = Page("[" + Handler("usr.A", "await new sdk.RightsService().getCanExecuteOperation(\"A\");") + ","
			+ Handler("usr.B", "await new sdk.RightsService().getCanExecuteOperation(\"B\");") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleRightsReadNotBatched);

		// Assert
		findings.Should().ContainSingle(because: "the two handlers ask the server twice");
	}

	#endregion

	#region designer-readonly-binding

	[Test]
	[Description("A readonly bound to an attribute is reported once per element, naming it; a literal readonly is not")]
	public void Lint_ShouldWarnDesignerReadonlyBinding_ForEachBoundReadonly() {
		// Act
		List<PageBodyLintFinding> findings = Findings(Fixture("UsrDemoLine_FormPage.js", "PageLintPoRetest"),
			PageBodyAstLinter.RuleDesignerReadonlyBinding);

		// Assert
		findings.Should().HaveCount(3, because: "UsrAmount, UsrStatus and UsrComment bind readonly to an attribute");
		findings.Select(f => f.Message).Should().SatisfyRespectively(
			m => m.Should().Contain("`UsrAmount`").And.Contain("$CanEditAmount | crt.InvertBooleanValue"),
			m => m.Should().Contain("`UsrStatus`"),
			m => m.Should().Contain("`UsrComment`"));
		findings.Should().OnlyContain(f => f.Severity == LintSeverity.Warning, because: "it is a check after a Designer save, not a defect");
	}

	[Test]
	[Description("A readonly bound to an attribute in a page's diff raises a warning; one in a handler's data does not")]
	public void Lint_ShouldWarnDesignerReadonlyBinding_OnlyInTheViewConfig() {
		// Arrange
		string body = Page(handlers: "[" + Handler("usr.Load", "const x = { readonly: \"$Flag\" };") + "]",
			viewConfigDiff: "[{ \"operation\": \"insert\", \"name\": \"UsrField\", \"values\": { \"readonly\": \"$IsLocked\" } }]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleDesignerReadonlyBinding);

		// Assert
		findings.Should().ContainSingle(because: "only the view config is saved by the Designer").Which.Message.Should().Contain("`UsrField`");
	}

	#endregion

	#region numeric-comparison-type

	[Test]
	[Description("A bare numeric comparisonType in a handler raises a warning; the named sdk.ComparisonType value does not")]
	public void Lint_ShouldWarnNumericComparisonType_OnlyForBareNumbers() {
		// Arrange
		string code = "const a = { comparisonType: 3 }; const b = { comparisonType: sdk.ComparisonType.Equal };";
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().ContainSingle(because: "only the bare number hides the operator");
	}

	[Test]
	[Description("A numeric comparisonType outside the code sections (a static filter in view-model config) raises no warning")]
	public void Lint_ShouldNotWarnNumericComparisonType_OutsideSections() {
		// Arrange
		string body = Page(viewConfigDiff: "[{ \"values\": { \"filter\": { \"comparisonType\": 3 } } }]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().BeEmpty(because: "serialized filter JSON in config sections uses numbers by design");
	}

	[Test]
	[Description("A comparison code read from a local table of numbers, also frozen or by a string key, raises numeric-comparison-type naming the table and the number")]
	public void Lint_ShouldWarnNumericComparisonType_WhenReadFromLocalTable() {
		// Arrange
		string code = "const WIRE = { Equal: 3, Exists: 15 }; const FROZEN = Object.freeze({ Equal: 3 });\n"
			+ "const a = { comparisonType: WIRE.Equal }; const b = { comparisonType: FROZEN[\"Equal\"] };";
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().HaveCount(2, because: "a table member that holds a number hides the operator as a literal does");
		findings[0].Message.Should().Contain("`comparisonType: WIRE.Equal` is the bare number `3` from a local table",
			because: "the finding names the table member and the number it stands for");
		findings[1].Message.Should().Contain("`comparisonType: FROZEN.Equal` is the bare number `3` from a local table",
			because: "a string-key read of a frozen table is named the same way as a dotted one");
	}

	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: ESQ.comparison.equal };", "ESQ.comparison.equal")]
	[TestCase("const ESQ = Object.freeze({ comparison: Object.freeze({ equal: 3 }) }); const f = { comparisonType: ESQ.comparison.equal };", "ESQ.comparison.equal")]
	[TestCase("const ESQ = Object.freeze({ comparison: { equal: 3 }, logical: { and: 0 } }); const f = { comparisonType: ESQ[\"comparison\"][\"equal\"] };", "ESQ.comparison.equal")]
	[TestCase("var A = { b: { c: { equal: 3 } } }; const f = { comparisonType: A.b.c.equal };", "A.b.c.equal")]
	[TestCase("const ESQ = { comparison: { ...defaults, [key]: 1, equal: sdk.ComparisonType.Equal, equal: 3 } }; const f = { comparisonType: ESQ.comparison.equal };", "ESQ.comparison.equal")]
	[Description("A comparison code read from a table nested in a local table, at any depth and also frozen, raises numeric-comparison-type naming the whole path")]
	public void Lint_ShouldWarnNumericComparisonType_WhenReadFromNestedTable(string code, string path) {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().ContainSingle(because: "a number hides the operator however deep the local table holds it")
			.Which.Message.Should().Contain($"`comparisonType: {path}` is the bare number `3` from a local table",
				because: "the finding names the path the code reads and the number it stands for");
	}

	[TestCase("const ESQ = { comparison: { equal: sdk.ComparisonType.Equal } }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: ESQ.comparison };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: ESQ.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: ESQ.comparison.less };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: ESQ.comparison[kind] };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: ESQ.comparison.equal.value };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; ESQ.comparison.equal = sdk.ComparisonType.Equal; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; ESQ.comparison = { equal: sdk.ComparisonType.Equal }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; ESQ.comparison.equal++; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 } }; const f = { comparisonType: other.ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3, ...{ equal: sdk.ComparisonType.Equal } } }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3, equal: sdk.ComparisonType.Equal } }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3, [key]: sdk.ComparisonType.Equal } }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 }, comparison: sdk.ComparisonType }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const ESQ = { comparison: { equal: 3 }, ...overrides }; const f = { comparisonType: ESQ.comparison.equal };")]
	[TestCase("const WIRE = { Equal: 3, ...overrides }; const f = { comparisonType: WIRE.Equal };")]
	[Description("A nested table read that resolves to no number, or a table that is written to or whose entry a later one can replace, raises no numeric-comparison-type")]
	public void Lint_ShouldNotWarnNumericComparisonType_WhenNestedReadHoldsNoNumber(string code) {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().BeEmpty(because: "only a path the source binds to a number, and never writes, is read as a bare number");
	}

	[Test]
	[Description("A numeric key of a local table is read as its invariant text, so CODES[0] resolves to the number the table holds")]
	public void Lint_ShouldWarnNumericComparisonType_ForNumericTableKey() {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", "const CODES = { 0: 3 }; const f = { comparisonType: CODES[0] };") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().ContainSingle(because: "the numeric key reads the same table entry as a string key would")
			.Which.Message.Should().Contain("`comparisonType: CODES.0` is the bare number `3`", because: "the key is rendered as invariant text");
	}

	[TestCase("const EQUAL = 3; function f(EQUAL) { return { comparisonType: EQUAL }; }")]
	[TestCase("const EQUAL = 3; try { x(); } catch (EQUAL) { y({ comparisonType: EQUAL }); }")]
	[TestCase("const EQUAL = 3; function g() { const { EQUAL } = sdk.ComparisonType; return { comparisonType: EQUAL }; }")]
	[TestCase("const WIRE = { Equal: 3 }; WIRE.Equal = sdk.ComparisonType.Equal; const f = { comparisonType: WIRE.Equal };")]
	[Description("A parameter, a catch, a destructured name or a member write that rebinds the constant leaves numeric-comparison-type quiet")]
	public void Lint_ShouldNotWarnNumericComparisonType_WhenNameIsRebound(string code) {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().BeEmpty(because: "a name bound more than once may hold the named sdk value where the comparison reads it");
	}

	[Test]
	[Description("A table member holding no number, an unknown member and the sdk.ComparisonType value raise no numeric-comparison-type")]
	public void Lint_ShouldNotWarnNumericComparisonType_ForNamedValuesThroughTables() {
		// Arrange
		string code = "const NAMED = { Equal: sdk.ComparisonType.Equal }; const OTHER = { Less: 6 };\n"
			+ "const a = { comparisonType: NAMED.Equal }; const b = { comparisonType: OTHER.Equal };\n"
			+ "const c = { comparisonType: sdk.ComparisonType.Equal };";
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().BeEmpty(because: "none of these reads a number the source bound locally");
	}

	[TestCase("const")]
	[TestCase("var")]
	[TestCase("let")]
	[Description("A comparison code held in a local numeric constant declared once and never written raises numeric-comparison-type, whatever the keyword")]
	public void Lint_ShouldWarnNumericComparisonType_WhenHeldInLocalConstant(string keyword) {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", keyword + " IS_NULL = 1; const f = { comparisonType: IS_NULL };") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().ContainSingle(because: "a name declared once and never written holds its number whatever the keyword")
			.Which.Message.Should().Contain("`comparisonType: IS_NULL` is the bare number `1` from a local constant",
				because: "the finding names the constant and the number it stands for");
	}

	[TestCase("var")]
	[TestCase("let")]
	[Description("A comparison code read from a var or let table of numbers raises numeric-comparison-type, as a const table does")]
	public void Lint_ShouldWarnNumericComparisonType_WhenReadFromVarOrLetTable(string keyword) {
		// Arrange
		string code = keyword + " WIRE = { IsNull: 1 };\nconst a = { comparisonType: WIRE.IsNull }; const b = { comparisonType: WIRE[\"IsNull\"] };";
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().HaveCount(2, because: "a table member that holds a number hides the operator whatever the table's keyword");
		findings.Should().OnlyContain(f => f.Message.Contains("`comparisonType: WIRE.IsNull` is the bare number `1` from a local table"),
			because: "both reads name the table member and the number");
	}

	[TestCase("var CODE = sdk.ComparisonType.IsNull; const f = { comparisonType: CODE };")]
	[TestCase("let CODE = sdk.ComparisonType.IsNull; const f = { comparisonType: CODE };")]
	[TestCase("var WIRE = { IsNull: sdk.ComparisonType.IsNull }; const f = { comparisonType: WIRE.IsNull };")]
	[Description("A var or let that holds the named sdk.ComparisonType value raises no numeric-comparison-type")]
	public void Lint_ShouldNotWarnNumericComparisonType_WhenVarOrLetHoldsNamedValue(string code) {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().BeEmpty(because: "the named sdk value is what the rule asks for");
	}

	[TestCase("function a() { const CODE = 3; return CODE; }\nfunction b() { const CODE = sdk.ComparisonType.Equal; return { comparisonType: CODE }; }")]
	[TestCase("var CODE = 3; var CODE = sdk.ComparisonType.Equal; const f = { comparisonType: CODE };")]
	[TestCase("let OTHER = 3; OTHER = sdk.ComparisonType.Equal; const f = { comparisonType: OTHER };")]
	[TestCase("var OTHER = 3; OTHER += 1; const f = { comparisonType: OTHER };")]
	[TestCase("let OTHER = 3; OTHER++; const f = { comparisonType: OTHER };")]
	[TestCase("var OTHER = 3; --OTHER; const f = { comparisonType: OTHER };")]
	[TestCase("var WIRE = { Equal: 3 }; WIRE.Equal++; const f = { comparisonType: WIRE.Equal };")]
	[TestCase("var WIRE = { Equal: 3 }; WIRE[key] = sdk.ComparisonType.Equal; const f = { comparisonType: WIRE.Equal };")]
	[TestCase("const WIRE = { Equal: 3 }; WIRE.Nested.Equal = 1; const f = { comparisonType: WIRE.Equal };")]
	[TestCase("var WIRE = { Equal: 3 }; WIRE = { Equal: sdk.ComparisonType.Equal }; const f = { comparisonType: WIRE.Equal };")]
	[TestCase("var OTHER; OTHER = 3; const f = { comparisonType: OTHER };")]
	[TestCase("var OTHER = 3; for (OTHER of codes) { use(OTHER); } const f = { comparisonType: OTHER };")]
	[TestCase("let OTHER = 3; for (OTHER in codes) { use(OTHER); } const f = { comparisonType: OTHER };")]
	[TestCase("var OTHER = 3; for (var OTHER of codes) { use(OTHER); } const f = { comparisonType: OTHER };")]
	[TestCase("var OTHER = 3; for (var OTHER in codes) { use(OTHER); } const f = { comparisonType: OTHER };")]
	[TestCase("var WIRE = { Equal: 3 }; [WIRE.Equal] = [sdk.ComparisonType.Equal]; const f = { comparisonType: WIRE.Equal };")]
	[TestCase("var WIRE = { Equal: 3 }; ({ code: WIRE.Equal } = next); const f = { comparisonType: WIRE.Equal };")]
	[TestCase("var WIRE = { Equal: 3 }; [first, ...WIRE.Rest] = list; const f = { comparisonType: WIRE.Equal };")]
	[TestCase("var OTHER = 3; [OTHER = 1] = list; const f = { comparisonType: OTHER };")]
	[Description("A name bound twice, assigned, or incremented raises no numeric-comparison-type: only a name declared once and never written counts")]
	public void Lint_ShouldNotWarnNumericComparisonType_ForRebindableNames(string code) {
		// Arrange
		string body = Page("[" + Handler("usr.Filter", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleNumericComparisonType);

		// Assert
		findings.Should().BeEmpty(because: "scope is not tracked, so a name that can hold another value is never read as a number");
	}

	[Test]
	[Description("A client module's comparison code held in a var constant is reported in the module")]
	public void LintClientModule_ShouldWarnNumericComparisonType_WhenHeldInVarConstant() {
		// Arrange
		string body = Module("var IS_NULL_COMPARISON = 1;\nfunction filterOf() { return { comparisonType: IS_NULL_COMPARISON }; }");

		// Act
		List<PageBodyLintFinding> findings = LintModule(body)
			.Where(f => f.Rule == PageBodyAstLinter.RuleNumericComparisonType).ToList();

		// Assert
		findings.Should().ContainSingle(because: "a module's var constant hides the operator as a literal does")
			.Which.Line.Should().Be(4, because: "the finding points at the comparisonType property");
	}

	[Test]
	[Description("A client module's comparison code read from its local table is reported in the module too")]
	public void LintClientModule_ShouldWarnNumericComparisonType_WhenReadFromLocalTable() {
		// Arrange
		string body = Module("const WIRE = { Equal: 3 };\nfunction filterOf(id) { return { comparisonType: WIRE.Equal, value: id }; }");

		// Act
		List<PageBodyLintFinding> findings = LintModule(body)
			.Where(f => f.Rule == PageBodyAstLinter.RuleNumericComparisonType).ToList();

		// Assert
		findings.Should().ContainSingle(because: "a module holds the same rule as a page section")
			.Which.Line.Should().Be(4, because: "the finding points at the comparisonType property");
	}

	[Test]
	[Description("A client module's comparison code read from a table nested in its local table is reported with the whole path")]
	public void LintClientModule_ShouldWarnNumericComparisonType_WhenReadFromNestedTable() {
		// Arrange
		string body = Module("const ESQ = Object.freeze({ comparison: Object.freeze({ isNull: 1, equal: 3 }) });\nfunction filterOf(id) { return { comparisonType: ESQ.comparison.equal, value: id }; }");

		// Act
		List<PageBodyLintFinding> findings = LintModule(body)
			.Where(f => f.Rule == PageBodyAstLinter.RuleNumericComparisonType).ToList();

		// Assert
		findings.Should().ContainSingle(because: "a module holds the same rule as a page section")
			.Which.Message.Should().Contain("`comparisonType: ESQ.comparison.equal` is the bare number `3` from a local table",
				because: "the finding names the path the module reads");
	}

	[Test]
	[Description("A client module's nested table entry that a later spread replaces raises nothing")]
	public void LintClientModule_ShouldNotWarnNumericComparisonType_WhenNestedEntryIsOverridden() {
		// Arrange
		string body = Module("const ESQ = { comparison: { equal: 3, ...{ equal: sdk.ComparisonType.Equal } } };\nfunction filterOf(id) { return { comparisonType: ESQ.comparison.equal, value: id }; }");

		// Act
		List<PageBodyLintFinding> findings = LintModule(body)
			.Where(f => f.Rule == PageBodyAstLinter.RuleNumericComparisonType).ToList();

		// Assert
		findings.Should().BeEmpty(because: "the value the module reads is the named SDK member, not the number before it");
	}

	#endregion

	#region classic-api-in-freedom-code

	[Test]
	[Description("A raw DataService URL and the Classic global it is posted through each raise classic-api-in-freedom-code in a client module")]
	public void LintClientModule_ShouldWarnClassicApi_ForRawDataServicePost() {
		// Arrange
		string body = Module("const PATH = \"/DataService/json/SyncReply/SelectQuery\";\n"
			+ "async function post(query) {\nconst base = globalThis.Terrasoft?.workspaceBaseUrl;\n"
			+ "return new sdk.HttpClientService().post(base + PATH, query);\n}");

		// Act
		List<PageBodyLintFinding> findings = LintModule(body)
			.Where(f => f.Rule == PageBodyAstLinter.RuleClassicApiInFreedomCode).ToList();

		// Assert
		findings.Select(f => f.Line).Should().Equal([3, 5],
			because: "the DataService path and the Classic global are each reported at their own line");
		findings[0].Message.Should().Contain("Raw DataService URL", because: "the first finding is the URL");
		findings[1].Message.Should().Contain("`globalThis.Terrasoft`", because: "the second names the Classic global read");
		findings.Should().OnlyContain(f => f.Severity == LintSeverity.Warning, because: "the rule warns and never blocks a save");
	}

	[Test]
	[Description("A bare Terrasoft member and a DataService path in a template literal raise classic-api-in-freedom-code in a page handler")]
	public void Lint_ShouldWarnClassicApi_ForTerrasoftMemberAndTemplateUrl() {
		// Arrange
		string code = "const user = Terrasoft.SysValue.CURRENT_USER;\nconst url = `${base}/0/DataService/json/SyncReply/InsertQuery`;";
		string body = Page("[" + Handler("usr.Load", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleClassicApiInFreedomCode);

		// Assert
		findings.Should().HaveCount(2, because: "the Classic global and the templated DataService path are each Classic API");
		findings[0].Message.Should().Contain("`Terrasoft.SysValue`", because: "the finding names the member read off the global");
	}

	[TestCase("const u = window.Terrasoft.SysValue;", "`window.Terrasoft`")]
	[TestCase("const u = self.Terrasoft.SysValue;", "`self.Terrasoft`")]
	[TestCase("const u = window[\"Terrasoft\"].SysValue;", "`window.Terrasoft`")]
	[Description("The Classic global read through window, self or a computed key raises one classic-api-in-freedom-code naming the global")]
	public void Lint_ShouldWarnClassicApi_ForEveryGlobalObjectForm(string code, string named) {
		// Arrange
		string body = Page("[" + Handler("usr.Load", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleClassicApiInFreedomCode);

		// Assert
		findings.Should().ContainSingle(because: "each form reads the same Classic global once")
			.Which.Message.Should().Contain(named, because: "the finding names the global the code reads");
	}

	[TestCase("const u = foo.Terrasoft;")]
	[TestCase("const u = window.TerrasoftHelper;")]
	[TestCase("const u = sdk.Terrasoft;")]
	[Description("A Terrasoft member of an object that is not a global, or a global member merely starting with Terrasoft, raises no classic-api-in-freedom-code")]
	public void Lint_ShouldNotWarnClassicApi_ForLookalikeMembers(string code) {
		// Arrange
		string body = Page("[" + Handler("usr.Load", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleClassicApiInFreedomCode);

		// Assert
		findings.Should().BeEmpty(because: "only the Classic global itself is Classic API");
	}

	[Test]
	[Description("The SDK form, a custom REST service path and a name merely containing DataService raise no classic-api-in-freedom-code")]
	public void Lint_ShouldNotWarnClassicApi_ForSdkForms() {
		// Arrange
		string code = "const model = await sdk.Model.create(\"UsrOrder\");\n"
			+ "const service = \"/rest/UsrOrderService/Recalculate\"; const helper = \"DataServiceHelper\";";
		string body = Page("[" + Handler("usr.Load", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleClassicApiInFreedomCode);

		// Assert
		findings.Should().BeEmpty(because: "only a DataService path and the Terrasoft global are Classic API");
	}

	#endregion

	#region sequential-independent-awaits

	[Test]
	[Description("Three awaited model loads that do not use each other's result raise a sequential-independent-awaits warning")]
	public void Lint_ShouldWarnSequentialAwaits_WhenLoadsAreIndependent() {
		// Arrange
		string code = "const a = await accounts.load(); const b = await contacts.load(); const c = await orders.load();";
		string body = Page("[" + Handler("usr.Init", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleSequentialIndependentAwaits);

		// Assert
		findings.Should().ContainSingle(because: "three independent loads are over the limit of two");
		findings[0].Message.Should().Contain("3 awaited model loads", because: "the count tells the reader what to merge");
		findings[0].Message.Should().Contain("(limit 2)", because: "the threshold is stated beside the count");
	}

	[Test]
	[Description("Loads inside a helper declared in a handler are checked as their own sequence")]
	public void Lint_ShouldWarnSequentialAwaits_WhenLoadsSitInAHelperDeclaredInTheHandler() {
		// Arrange
		string code = "const loadAll = async () => { const a = await m1.load(); const b = await m2.load(); const c = await m3.load(); return [a, b, c]; }; "
			+ "await loadAll();";
		string body = Page("[" + Handler("usr.Init", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleSequentialIndependentAwaits);

		// Assert
		findings.Should().ContainSingle(because: "the helper runs three independent loads one after another");
	}

	[Test]
	[Description("Assigning a new load result to an earlier load's variable writes it, it does not read it, so the loads stay independent")]
	public void Lint_ShouldWarnSequentialAwaits_WhenAVariableIsReassigned() {
		// Arrange
		string code = "let data = await a.load(); data = await b.load(); const c1 = await c.load();";
		string body = Page("[" + Handler("usr.Init", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleSequentialIndependentAwaits);

		// Assert
		findings.Should().ContainSingle(because: "`data = await b.load()` does not use the value `data` held before");
	}

	[Test]
	[Description("An object key that happens to share a load result's name is not a read of that result, so the loads stay independent")]
	public void Lint_ShouldWarnSequentialAwaits_WhenOnlyAPropertyKeySharesTheResultName() {
		// Arrange
		string code = "const data = await a.load(); const b1 = await b.load({ data: 1 }); const c1 = await c.load();";
		string body = Page("[" + Handler("usr.Init", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleSequentialIndependentAwaits);

		// Assert
		findings.Should().ContainSingle(because: "`{ data: 1 }` names a property, it does not read the variable `data`");
	}

	[Test]
	[Description("Loads that use an earlier load's result, also through an intermediate variable, are not independent")]
	public void Lint_ShouldNotWarnSequentialAwaits_WhenLoadsDependOnEachOther() {
		// Arrange
		string code = "const model = await sdk.Model.create(\"Account\"); const rows = await model.load(); "
			+ "const id = rows[0].id; const details = await other.load({ id }); const c = await contacts.load();";
		string body = Page("[" + Handler("usr.Init", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleSequentialIndependentAwaits);

		// Assert
		findings.Should().BeEmpty(because: "only two loads (create and contacts) are independent of the others");
	}

	#endregion

	#region guid-literal-data-reference

	[Test]
	[Description("A GUID literal used as data in a handler raises a guid-literal-data-reference warning")]
	public void Lint_ShouldWarnGuidLiteral_WhenUsedAsData() {
		// Arrange
		string code = "if (status.value === \"8dc41780-1234-4000-8000-000000000001\") { return; }";
		string body = Page("[" + Handler("usr.Check", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleGuidLiteralDataReference);

		// Assert
		findings.Should().ContainSingle(because: "the record id is compared as data");
		findings[0].Severity.Should().Be(LintSeverity.Warning, because: "a hard-coded id works and must not block the save");
	}

	[TestCase("await request.$context.executeRequest({ type: \"usr.Open\", id: \"8dc41780-1234-4000-8000-000000000001\" });")]
	[TestCase("const owner = { id: \"8dc41780-1234-4000-8000-000000000001\", displayValue: \"Supervisor\" };")]
	[TestCase("const filter = { recordId: \"8dc41780-1234-4000-8000-000000000001\" };")]
	[Description("A record id passed as data - a request id, a lookup value, a recordId - raises a GUID warning, whatever its key")]
	public void Lint_ShouldWarnGuidLiteral_WhenIdIsData(string code) {
		// Arrange
		string body = Page("[" + Handler("usr.Data", code) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleGuidLiteralDataReference);

		// Assert
		findings.Should().ContainSingle(because: "an object that is not a page element carries a record id, not a local id");
	}

	[Test]
	[Description("Local element ids (columns[].id of a list widget, or the id of an element-shaped object in a handler) raise no GUID warning")]
	public void Lint_ShouldNotWarnGuidLiteral_ForLocalElementIds() {
		// Arrange
		string columns = "[{ \"operation\": \"insert\", \"name\": \"List\", \"values\": { \"type\": \"crt.ListWidget\", "
			+ "\"columns\": [{ \"id\": \"8dc41780-0000-4000-8000-000000000001\", \"code\": \"Name\" }] } }]";
		string code = "const column = { id: \"8dc41780-0000-4000-8000-000000000002\", code: \"Name\" };";
		string body = Page("[" + Handler("usr.Columns", code) + "]", viewConfigDiff: columns);

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleGuidLiteralDataReference);

		// Assert
		findings.Should().BeEmpty(because: "generated element ids must be unique on the page, not named in a constants module");
	}

	#endregion

	#region Severity

	[Test]
	[Description("A page that breaks every quality rule still has no Error finding, so the save is never rejected for code quality")]
	public void Lint_ShouldNeverEmitError_ForQualityRules() {
		// Arrange
		string code = Lines(PageBodyAstLinter.MaxFunctionLines)
			+ "const a = () => 1; const b = () => 2; const c = () => 3; const d = () => 4;\n"
			+ "try { await request.$context.save(); } catch (e) { console.error(e); }\n"
			+ "const f = { comparisonType: 3, value: \"8dc41780-1234-4000-8000-000000000001\" };\n"
			+ "const x = await m1.load(); const y = await m2.load(); const z = await m3.load();";
		string copy = Handler("usr.Copy", "const idOf = (v) => v && v.value ? v.value : v; idOf(1);");
		string original = Handler("usr.Original", "const idOf = (v) => v && v.value ? v.value : v; idOf(2);");
		string body = Page("[" + Handler("usr.Everything", code) + "," + copy + "," + original + "]");
		string[] qualityRules = [
			PageBodyAstLinter.RuleFunctionTooLong, PageBodyAstLinter.RuleHandlerTooManyNestedFunctions,
			PageBodyAstLinter.RuleDuplicateFunctionInPage,
			PageBodyAstLinter.RuleCatchLogOnly, PageBodyAstLinter.RuleNumericComparisonType,
			PageBodyAstLinter.RuleSequentialIndependentAwaits, PageBodyAstLinter.RuleGuidLiteralDataReference
		];

		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintBody(body);

		// Assert
		findings.Select(f => f.Rule).Should().Contain(qualityRules, because: "the body breaks each of these rules once");
		findings.Should().NotContain(f => f.Severity == LintSeverity.Error,
			because: "code-quality findings are advice and must not block update-page or sync-pages");
	}

	#endregion

	#region handler-without-next

	[TestCase("async (request) => { await request.$context.set(\"A\", 1); }", "takes no `next`")]
	[TestCase("function (request) { return true; }", "takes no `next`")]
	[TestCase("async (request, next) => { await request.$context.set(\"A\", 1); }", "never calls `next.handle(request)`")]
	[TestCase("async (request, next) => { return helper(request, next); }", "never calls `next.handle(request)`")]
	[TestCase("async (request, next) => { [1].forEach(() => next.handle(request)); return true; }", "never calls `next.handle(request)`")]
	[TestCase("async (request, next) => { await next?.handle(request); }", "no `return` gives its result")]
	[TestCase("async (request, next) => { const result = await next?.handle(request); return true; }", "no `return` gives its result")]
	[TestCase("async (request, next) => { next.handle(request); if (request.value) { return true; } return false; }", "no `return` gives its result")]
	[TestCase("async (request, next) => next.handle(request) && true", "no `return` gives its result")]
	[TestCase("async (request, next) => { const r = await next.handle(request); if (r) { return r; } }", "can reach its end after that call without a `return`")]
	[TestCase("async (request, next) => { await next.handle(request); switch (request.mode) { case \"a\": return true; default: return next.handle(request); } }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { const r = await next.handle(request); if (r) { return; } return r; }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { if (request.value) { return next?.handle(request); } }", "can reach its end without a `return`, which ends the chain")]
	[TestCase("async (request, next) => { switch (request.mode) { case \"a\": return next.handle(request); } }", "can reach its end without a `return`, which ends the chain")]
	[TestCase("async (request, next) => { try { return next.handle(request); } catch (e) { return false; } }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { let r; do { r = await next.handle(request); } while (request.again); if (request.skip) { return true; } return r; }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { while (request.retry) { await next.handle(request); if (request.done) { return false; } } return next.handle(request); }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { for (const item of request.items) { await next.handle(request); } if (request.skip) { return false; } return next.handle(request); }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { let r; while (true) { r = await next.handle(request); if (r) { break; } } if (request.skip) { return true; } return r; }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { await next.handle(request); outer: for (const x of request.items) { if (x) { return false; } } return next.handle(request); }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { switch (request.kind) { case 1: await next.handle(request); case 2: return true; default: return next.handle(request); } return next.handle(request); }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { switch (request.kind) { case 1: await next.handle(request); case 2: return true; default: return next.handle(request); } }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { const r = await next.handle(request); if (!r) { return false; } return r; }", "a `return` reached after that call does not give its result")]
	[TestCase("async (request, next) => { for (const x of request.items) { if (x) { return false; } await next.handle(request); } return next.handle(request); }", "a `return` reached after that call does not give its result")]
	[Description("A handler that takes no `next`, never calls `next.handle` in its own body, or drops that call's result raises a warning that says which")]
	public void Lint_ShouldWarnHandlerWithoutNext_WhenNextIsNeverUsed(string handler, string problem) {
		// Arrange
		string body = Page("[{ request: \"usr.PostButtonClicked\", handler: " + handler + " }]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleHandlerWithoutNext);

		// Assert
		findings.Should().ContainSingle(because: "the handler skips every later handler of its request");
		findings[0].Severity.Should().Be(LintSeverity.Warning, because: "code-quality rules never block a save");
		findings[0].Message.Should().Contain("`usr.PostButtonClicked`", because: "the warning names the request whose chain stops");
		findings[0].Message.Should().Contain(problem, because: "the warning says what the handler does wrong with the chain");
	}

	[TestCase("async (request, next) => { await request.$context.set(\"A\", 1); return next?.handle(request); }")]
	[TestCase("async (request, next) => { const result = await next?.handle(request); return result; }")]
	[TestCase("async (request, next) => next.handle(request)")]
	[TestCase("async (request, next = null) => { return next?.handle(request); }")]
	[TestCase("async (request, next) => { if (!request.value) { return next?.handle(request); } const r = await next?.handle(request); return r; }")]
	[TestCase("async (request, next) => { try { return await next?.handle(request); } catch (e) { throw e; } }")]
	[TestCase("async (request, next) => { try { await request.$context.save(); } finally { return next?.handle(request); } }")]
	[TestCase("async (request, next) => { switch (request.mode) { case \"a\": await request.$context.save(); return next.handle(request); case \"b\": default: return next.handle(request); } }")]
	[TestCase("async (request, next) => { return next.handle(request).then((result) => result); }")]
	[TestCase("async (request, chain) => { return chain?.handle(request); }")]
	[TestCase("async (request, next) => { let result; result = await next.handle(request); return result; }")]
	[TestCase("async (request, next) => { if (!request.value) { return; } return next?.handle(request); }")]
	[TestCase("async (request, next) => { if (request.value) { return true; } return next?.handle(request); }")]
	[TestCase("async (request, next) => { const child = page.childOf(request); if (child) { return page.openChild(request, child); } return next?.handle(request); }")]
	[TestCase("async (request, next) => { if (request.value) { return page.open(request); } else { return next?.handle(request); } }")]
	[TestCase("async (request, next) => { if (!request.value) { return next?.handle(request); } else { return page.open(request); } }")]
	[TestCase("async (request, next) => { const r = await next.handle(request); switch (request.kind) { case 1: log(); case 2: return r; default: return r; } }")]
	[TestCase("async (request, next) => { for (const item of request.items) { if (item.matches) { return next.handle(request); } } return false; }")]
	[TestCase("async (request, next) => { while (true) { return next.handle(request); } }")]
	[TestCase("async (request, next) => { do { return next.handle(request); } while (false); }")]
	[TestCase("async (request, next) => { for (;;) { if (request.ready) { return next.handle(request); } await wait(); } }")]
	[TestCase("async (request, next) => { try { const r = await next.handle(request); return r; } finally { cleanup(); } }")]
	[TestCase("async (request, next) => { try { await load(); } catch (e) { return false; } return next?.handle(request); }")]
	[TestCase("async (request, next) => { switch (request.mode) { case \"a\": case \"b\": return next.handle(request); default: return page.open(request); } }")]
	[TestCase("async (request, next) => { outer: for (const x of request.items) { if (x) { break outer; } } return next.handle(request); }")]
	[TestCase("async (request, next) => { let result; switch (request.kind) { case 1: if (request.value) { result = await next.handle(request); break; } return true; default: result = await next.handle(request); } return result; }")]
	[Description("A handler that returns `next.handle(request)`, directly or through a variable assigned from it, keeps the chain and raises no warning; another return on an early path is a deliberate stop")]
	public void Lint_ShouldNotWarnHandlerWithoutNext_WhenNextIsUsed(string handler) {
		// Arrange
		string body = Page("[{ request: \"crt.HandleViewModelAttributeChangeRequest\", handler: " + handler + " }]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleHandlerWithoutNext);

		// Assert
		findings.Should().BeEmpty(because: "the handler hands the request on through its second parameter");
	}

	[Test]
	[Description("A returned call chain far deeper than MaxAstDepth is reported as not giving the chain's result, without overflowing the stack")]
	public void Lint_ShouldReportHandlerWithoutNext_WhenReturnedChainIsDeeperThanMaxAstDepth() {
		// Arrange
		string chain = "x" + string.Concat(Enumerable.Repeat(".a()", 50_000));
		string body = Page("[{ request: \"usr.PostButtonClicked\", handler: (request, next) => { next.handle(request); return "
			+ chain + "; } }]");
		PageBodySyntaxValidator.ValidateAndParse(body, out Script ast);

		// Act
		IReadOnlyList<PageBodyLintFinding> findings = PageBodyAstLinter.Lint(ast);

		// Assert
		ast.Should().NotBeNull(because: "the parser reads a left-leaning call chain without recursing");
		findings.Should().Contain(f => f.Rule == PageBodyAstLinter.RuleHandlerWithoutNext,
			because: "the walk stops at MaxAstDepth and reports the handler instead of crashing the server process");
	}

	#endregion

	#region client modules

	private static bool TryLintModule(string body, out IReadOnlyList<PageBodyLintFinding> findings) {
		PageBodySyntaxValidationResult result = PageBodySyntaxValidator.ValidateAndParse(body, out Script ast);
		result.IsValid.Should().BeTrue(because: "module fixtures must be syntactically valid JavaScript");
		return PageBodyAstLinter.TryLintClientModule(ast, out findings);
	}

	private static IReadOnlyList<PageBodyLintFinding> LintModule(string body) {
		TryLintModule(body, out IReadOnlyList<PageBodyLintFinding> findings).Should().BeTrue(
			because: "the fixture is a client module");
		return findings;
	}

	private static string Module(string code) =>
		"define(\"UsrTestModule\", [\"@creatio-devkit/common\"], function(sdk) {\n\"use strict\";\n" + code + "\nreturn {};\n});";

	[Test]
	[Description("A client module is linted with the code-quality rules that apply outside a page section")]
	public void LintClientModule_ShouldReportQualityFindings_InModuleFunctions() {
		// Arrange
		string body = Module(
			"async function save($context) { try { await $context.save(); } catch (e) { console.error(e); } }\n"
			+ "const filter = { comparisonType: 3 };\n"
			+ "async function loadAll() { const a = await m1.load(); const b = await m2.load(); const c = await m3.load(); return [a, b, c]; }\n"
			+ "function longOne() {\n" + Lines(PageBodyAstLinter.MaxFunctionLines) + "}");

		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(body);

		// Assert
		findings.Select(f => f.Rule).Should().BeEquivalentTo(new[] {
			PageBodyAstLinter.RuleCatchLogOnly, PageBodyAstLinter.RuleNumericComparisonType,
			PageBodyAstLinter.RuleSequentialIndependentAwaits, PageBodyAstLinter.RuleFunctionTooLong
		}, because: "each of these breaks a rule that holds for module code as it does for page code");
		findings.Should().OnlyContain(f => f.Severity == LintSeverity.Warning, because: "code-quality rules never block a save");
	}

	[Test]
	[Description("A record id declared in a client module is not reported, and the module's factory is not measured as one long function")]
	public void LintClientModule_ShouldNotReportRecordIdsOrTheFactory() {
		// Arrange
		string body = Module("const STATUS = Object.freeze({ Closed: \"8dc41780-1234-4000-8000-000000000001\" });\n"
			+ Lines(PageBodyAstLinter.MaxFunctionLines * 2));

		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(body);

		// Assert
		findings.Should().BeEmpty(
			because: "a module is where a page's named record ids are declared, and the factory is the module itself");
	}

	[TestCase("function() { return { viewConfigDiff: [], handlers: [] }; }")]
	[TestCase("() => ({ handlers: [], converters: {} })")]
	[TestCase("function() { const schema = { viewConfigDiff: [], handlers: [], converters: {}, validators: {} }; return schema; }")]
	[TestCase("function() { const schema = { modelConfigDiff: [] }; return schema; }")]
	[Description("A define whose factory returns page sections is a page that lost its markers, not a client module")]
	public void TryLintClientModule_ShouldReturnFalse_WhenFactoryReturnsPageSections(string factory) {
		// Act
		bool isModule = TryLintModule("define(\"UsrX_FormPage\", [], " + factory + ");",
			out IReadOnlyList<PageBodyLintFinding> findings);

		// Assert
		isModule.Should().BeFalse(because: "a page body must be validated as a page, so its missing markers are reported");
		findings.Should().NotBeNull().And.BeEmpty(because: "a body that is not a module gets an empty list, never null");
	}

	[TestCase("function(sdk) { return { handlers: [] }; }")]
	[TestCase("function(sdk) { const shared = { converters: {} }; return shared; }")]
	[TestCase("() => ({ validators: {}, format: () => 1 })")]
	[Description("A module that exports one of handlers / converters / validators and no page config section is a shared client module, not a page")]
	public void TryLintClientModule_ShouldLintModule_WhenFactoryExportsOneSharedSection(string factory) {
		// Act
		bool isModule = TryLintModule("define(\"UsrShared_Handlers\", [], " + factory + ");",
			out IReadOnlyList<PageBodyLintFinding> findings);

		// Assert
		isModule.Should().BeTrue(because: "sharing handler entries, converters or validators through a module is a valid module");
		findings.Should().BeEmpty(because: "the module breaks no code-quality rule");
	}

	[TestCase("async function load(model) { return model.load({ filters: { StatusId: \"8dc41780-1234-4000-8000-000000000001\" } }); }")]
	[TestCase("let status = \"8dc41780-1234-4000-8000-000000000001\";")]
	[TestCase("const ACTIONS = { close: (model) => model.set(\"StatusId\", \"8dc41780-1234-4000-8000-000000000001\") };")]
	[TestCase("const load = (model) => model.load(\"8dc41780-1234-4000-8000-000000000001\");")]
	[Description("A record id used in a module's code - not as the value of a const data declaration - is reported")]
	public void LintClientModule_ShouldReportRecordId_WhenUsedOutsideConstantData(string code) {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Module(code));

		// Assert
		findings.Should().ContainSingle(f => f.Rule == PageBodyAstLinter.RuleGuidLiteralDataReference,
			because: "moving page logic into a module must not hide a hard-coded record id");
	}

	[TestCase("const CLOSED = \"8dc41780-1234-4000-8000-000000000001\";")]
	[TestCase("const STATUS = { Closed: \"8dc41780-1234-4000-8000-000000000001\", Open: [\"8dc41780-1234-4000-8000-000000000002\"] };")]
	[TestCase("const IDS = [\"8dc41780-1234-4000-8000-000000000001\"];")]
	[Description("A record id held by a const data declaration is the named constant the rule asks for and is not reported")]
	public void LintClientModule_ShouldNotReportRecordId_WhenDeclaredAsConstantData(string code) {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Module(code));

		// Assert
		findings.Should().NotContain(f => f.Rule == PageBodyAstLinter.RuleGuidLiteralDataReference,
			because: "a named constant is where a record id belongs");
	}

	[Test]
	[Description("A script without a top-level define() is not a client module")]
	public void TryLintClientModule_ShouldReturnFalse_WhenScriptIsNotAModule() {
		// Act
		bool isModule = TryLintModule("const a = 1;", out IReadOnlyList<PageBodyLintFinding> findings);

		// Assert
		isModule.Should().BeFalse(because: "the caller lints such a script as a page body instead");
		findings.Should().NotBeNull().And.BeEmpty(because: "a body that is not a module gets an empty list, never null");
	}

	#endregion

	#region benchmark regression

	internal static string Fixture(string name, string set = "PageLintV2") =>
		System.IO.File.ReadAllText(System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "Examples", set, name));

	[Test]
	[Description("The code-standard fixture module: 3 catch blocks that drop the error, none that only logs")]
	public void LintClientModule_ShouldReportCodeStandardFixtureFindings() {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Fixture("UsrDemoLine_FormPageModule.js", "PageLintPoRetest"));

		// Assert
		findings.Count(f => f.Rule == PageBodyAstLinter.RuleCatchDiscardsError).Should().Be(3,
			because: "readOperationRights, readFeatureState and loadLine return a fallback and drop the error");
		findings.Should().NotContain(f => f.Rule == PageBodyAstLinter.RuleCatchLogOnly,
			because: "the logging catch also returns its fallback, and the last one shows a message");
		findings.Should().ContainSingle(f => f.Rule == PageBodyAstLinter.RuleRightsReadNotBatched,
			because: "readOperationRights is called from three places").Which.Message.Should().Contain("3 separate server calls");
	}

	[TestCase("UsrDemoV2App_FormPageModule.js", 3, 1)]
	[TestCase("UsrDemoV2App_ListPageModule.js", 1, 0)]
	[TestCase("UsrDemoV2DocumentTotals.js", 1, 0)]
	[Description("The client modules of the benchmark run that passed the page-only gate carry the findings the module lint reports")]
	public void LintClientModule_ShouldReportBenchmarkModuleFindings(string fixture, int logOnlyCatches, int numericComparisons) {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Fixture(fixture));

		// Assert
		findings.Count(f => f.Rule == PageBodyAstLinter.RuleCatchLogOnly).Should().Be(logOnlyCatches,
			because: "each catch that only logs or ignores the error is reported; a catch that keeps a fallback value is not");
		findings.Count(f => f.Rule == PageBodyAstLinter.RuleNumericComparisonType).Should().Be(numericComparisons,
			because: "a filter built with a bare `comparisonType` number is reported");
	}

	[Test]
	[Description("The benchmark page's Post handler that never calls next is reported; its attribute-change handler is not")]
	public void Lint_ShouldReportBenchmarkPostHandlerWithoutNext() {
		// Act
		List<PageBodyLintFinding> findings = Findings(Fixture("UsrDemoV2App_DeliveryNoteFormPage.js"),
			PageBodyAstLinter.RuleHandlerWithoutNext);

		// Assert
		findings.Should().ContainSingle(because: "only the Post button handler drops the chain");
		findings[0].Message.Should().Contain("`usr.DemoPostButtonClicked`", because: "the warning names the request");
	}

	[TestCase("UsrDemoV3App_FormPage.js")]
	[TestCase("UsrDemoV3App_ListPage.js")]
	[Description("The v3 benchmark pages' UpdateRecordRequest handlers, which stop the chain on purpose on one path and return next.handle(request) on every other, are not reported")]
	public void Lint_ShouldNotReportBenchmarkV3EarlyReturnHandlers(string fixture) {
		// Act
		List<PageBodyLintFinding> findings = Findings(Fixture(fixture, "PageLintV3"), PageBodyAstLinter.RuleHandlerWithoutNext);

		// Assert
		findings.Should().BeEmpty(because: "an early return that opens the record's own page is a deliberate stop, not a lost result");
	}

	[Test]
	[Description("The v3 benchmark module saved with a bare numeric comparisonType carries the finding the module lint reports")]
	public void LintClientModule_ShouldReportBenchmarkV3ModuleFindings() {
		// Act
		IReadOnlyList<PageBodyLintFinding> findings = LintModule(Fixture("UsrDemoV3App_ReturnNoteFormPageModule.js", "PageLintV3"));

		// Assert
		findings.Should().ContainSingle(f => f.Rule == PageBodyAstLinter.RuleNumericComparisonType,
			because: "the filter in markPosted uses a bare `comparisonType: 3`");
		findings.Should().NotContain(f => f.Rule == PageBodyAstLinter.RuleCatchLogOnly,
			because: "both catches return a fallback value");
	}

	#endregion

}
