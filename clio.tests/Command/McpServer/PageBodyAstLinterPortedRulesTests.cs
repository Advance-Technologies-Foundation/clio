using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The rules ported from the Classic-to-Freedom migration toolkit (ENG-108577) and the two aligned rules: each with a
/// case that reports and one that stays silent, and the <see cref="PageBodyLintFinding.Data"/> the toolkit reads.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
internal class PageBodyAstLinterPortedRulesTests {

	private const string RecordId = "4f41bcc3-29ed-4bb8-b1a5-0c1b2c3d4e5f";

	#region Helpers

	private static Script Parse(string body) {
		PageBodySyntaxValidationResult result = PageBodySyntaxValidator.ValidateAndParse(body, out Script ast);
		result.IsValid.Should().BeTrue(because: "lint fixtures must be syntactically valid JavaScript");
		return ast;
	}

	private static List<PageBodyLintFinding> Findings(string body, string rule, PageLintOptions options = null) =>
		PageBodyAstLinter.Lint(Parse(body), options ?? PageLintOptions.Default).Where(f => f.Rule == rule).ToList();

	private static List<PageBodyLintFinding> ModuleFindings(string body, string rule, PageLintOptions options = null) {
		PageBodyAstLinter.TryLintClientModule(Parse(body), options ?? PageLintOptions.Default,
			out IReadOnlyList<PageBodyLintFinding> findings).Should().BeTrue(because: "the fixture is a client module");
		return findings.Where(f => f.Rule == rule).ToList();
	}

	private static string Page(string handlers = "[]", string viewConfigDiff = "[]", string modelConfigDiff = "[]",
		string deps = "[]", string parameters = "", string factoryCode = "") =>
		"define(\"UsrTest_FormPage\", " + deps + ", function(" + parameters + ") {\n" + factoryCode + "\nreturn { "
		+ "viewConfigDiff: " + viewConfigDiff + ", viewModelConfigDiff: [], modelConfigDiff: " + modelConfigDiff + ", "
		+ "handlers: " + handlers + ", converters: {}, validators: {} }; });";

	private static string Handler(string request, string body) =>
		"{ request: \"" + request + "\", handler: async (request, next) => {\n" + body + "\nreturn next?.handle(request);\n} }";

	private static string Module(string code, string name = "UsrTestModule") =>
		"define(\"" + name + "\", [\"@creatio-devkit/common\"], function(sdk) {\n" + code + "\n});";

	#endregion

	#region fixed-wait-before-read

	[Test]
	[Description("An awaited fixed sleep through a local delay helper, followed by a load, is reported with its delay")]
	public void Lint_ShouldReportFixedWait_WhenSleepIsFollowedByRead() {
		// Arrange
		string body = Page("[" + Handler("crt.HandleViewModelInitRequest",
			"const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));\n"
			+ "await delay(1000);\nawait request.$context.loadData();") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFixedWaitBeforeRead);

		// Assert
		findings.Should().ContainSingle(because: "one constant sleep precedes a read");
		findings[0].Data["delayMs"].Should().Be(1000d, because: "the toolkit decides severity from the delay");
		findings[0].Severity.Should().Be(LintSeverity.Warning, because: "clio detects; the caller decides severity");
	}

	[Test]
	[Description("A 0 ms wait, a wait with no read after it, and a promise that resolves on a message are not reported")]
	public void Lint_ShouldNotReportFixedWait_ForZeroDelayOrNoReadOrMessagePromise() {
		// Arrange
		string body = Page("["
			+ Handler("crt.HandleViewModelInitRequest",
				"await new Promise((resolve) => setTimeout(resolve, 0));\nawait request.$context.loadData();") + ","
			+ Handler("crt.HandleViewModelResumeRequest",
				"await new Promise((resolve) => setTimeout(resolve, 500));\nconsole.log('done');") + ","
			+ Handler("crt.HandleViewModelDestroyRequest",
				"await new Promise((resolve) => { channel.subscribe(resolve); setTimeout(resolve, 5000); });\n"
				+ "await request.$context.loadData();")
			+ "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFixedWaitBeforeRead);

		// Assert
		findings.Should().BeEmpty(because: "a 0 ms yield, a wait before no read and a message-driven wait are not fixed waits before a read");
	}

	[TestCase("setTimeout(() => request.$context.loadData(), 1e309);", TestName = "setTimeout with an infinite delay")]
	[TestCase("setTimeout(() => request.$context.loadData(), 2147483648);", TestName = "setTimeout with a delay over the timer maximum")]
	[TestCase("const WAIT = 1e309;\nsetTimeout(() => request.$context.loadData(), WAIT);", TestName = "setTimeout with a name bound to an infinite delay")]
	[TestCase("await new Promise((resolve) => setTimeout(resolve, 1e309));\nawait request.$context.loadData();", TestName = "awaited sleep with an infinite delay")]
	[Description("A delay that is not finite or is over the timer maximum (2147483647 ms) fires at once in a browser, like 0 ms, "
		+ "so it is no fixed wait; reporting it would also put a non-finite number into the finding's data")]
	public void Lint_ShouldNotReportFixedWait_WhenTheDelayFiresAtOnce(string handlerBody) {
		// Arrange
		string body = Page("[" + Handler("crt.HandleViewModelInitRequest", handlerBody) + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFixedWaitBeforeRead);

		// Assert
		findings.Should().BeEmpty(because: "a timer with such a delay runs at once, so nothing waits a fixed time");
	}

	[Test]
	[Description("A setTimeout callback that reads after a constant delay is reported")]
	public void Lint_ShouldReportFixedWait_WhenSetTimeoutCallbackReads() {
		// Arrange
		string body = Page("[" + Handler("crt.HandleViewModelInitRequest",
			"const WAIT = 2000;\nsetTimeout(() => request.$context.reloadGrid(), WAIT);") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFixedWaitBeforeRead);

		// Assert
		findings.Should().ContainSingle(because: "the callback reads after a delay bound to a constant");
		findings[0].Message.Should().Contain("`WAIT`", because: "the finding names how the delay is written");
	}

	[TestCase("var WAIT = 2000;", 1)]
	[TestCase("let WAIT = 2000;", 1)]
	[TestCase("let WAIT = 2000; WAIT++;", 0)]
	[Description("A delay held in a var or let declared once and never written counts as a constant delay; one that is written does not")]
	public void Lint_ShouldReadVarOrLetDelay_OnlyWhenNeverWritten(string declaration, int expected) {
		// Arrange
		string body = Page("[" + Handler("crt.HandleViewModelInitRequest",
			declaration + "\nsetTimeout(() => request.$context.reloadGrid(), WAIT);") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFixedWaitBeforeRead);

		// Assert
		findings.Should().HaveCount(expected, because: "the delay binding is read the way numeric-comparison-type reads its codes");
	}

	#endregion

	#region undocumented-platform-api

	[Test]
	[Description("A crt request outside the documented list is reported once per request; a documented one is not")]
	public void Lint_ShouldReportUndocumentedRequest_OncePerRequest() {
		// Arrange
		string body = Page("[" + Handler("usr.Run",
			"await request.$context.executeRequest({ type: \"crt.SecretRequest\" });\n"
			+ "await request.$context.executeRequest({ type: \"crt.SecretRequest\" });\n"
			+ "await request.$context.executeRequest({ type: \"crt.OpenPageRequest\" });") + "]");
		PageLintOptions options = new() {DocumentedRequests = new HashSet<string> {"crt.OpenPageRequest"}};

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleUndocumentedPlatformApi, options);

		// Assert
		findings.Should().ContainSingle(because: "the undocumented request is reported once, the documented one never");
		findings[0].Data["request"].Should().Be("crt.SecretRequest", because: "the finding names the request");
	}

	[Test]
	[Description("Without a documented-request list the rule reports nothing")]
	public void Lint_ShouldNotReportUndocumentedRequest_WhenListIsUnavailable() {
		// Arrange
		string body = Page("[" + Handler("usr.Run", "await request.$context.executeRequest({ type: \"crt.SecretRequest\" });") + "]");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleUndocumentedPlatformApi);

		// Assert
		findings.Should().BeEmpty(because: "nothing can be called undocumented without the list");
	}

	#endregion

	#region unchecked-write-result

	private const string Writer =
		"async function recalculate(id) {\n"
		+ "  const model = await sdk.Model.create(\"Contact\");\n"
		+ "  try { await model.update({ Id: id }); } catch (e) { return false; }\n"
		+ "  return true;\n"
		+ "}\n";

	[Test]
	[Description("A bare call of a function that writes and returns a failure value is reported")]
	public void LintModule_ShouldReportUncheckedWrite_WhenResultIsDropped() {
		// Arrange
		string body = Module(Writer + "async function run() { await recalculate(1); }\nreturn { run };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RuleUncheckedWriteResult);

		// Assert
		findings.Should().ContainSingle(because: "the failure value of the write is ignored");
		findings[0].Data["function"].Should().Be("recalculate", because: "the finding names the writing function");
	}

	[Test]
	[Description("A checked call, and a failure return before the first write, are not reported")]
	public void LintModule_ShouldNotReportUncheckedWrite_WhenResultIsCheckedOrGuardPrecedesWrite() {
		// Arrange
		string body = Module(Writer
			+ "async function guard(id) { if (!id) { return false; } const m = await sdk.Model.create(\"Contact\"); await m.insert({}); }\n"
			+ "async function run() { const ok = await recalculate(1); await guard(1); return ok; }\nreturn { run };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RuleUncheckedWriteResult);

		// Assert
		findings.Should().BeEmpty(because: "the result is read, and a guard before any write is no failed write");
	}

	#endregion

	#region paged-read-loop

	[Test]
	[Description("A computed rowsOffset inside a loop, or in a function a loop calls, is reported")]
	public void LintModule_ShouldReportPagedRead_WhenOffsetIsComputedInLoop() {
		// Arrange
		string body = Module(
			"async function page(offset) { return await model.load({ rowsOffset: offset, rowCount: 100 }); }\n"
			+ "async function total() { let sum = 0; for (let i = 0; i < 10; i++) { sum += (await page(i * 100)).length; }\n"
			+ "  while (true) { const rows = await model.load({ rowsOffset: sum }); if (!rows.length) break; } return sum; }\n"
			+ "return { total };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RulePagedReadLoop);

		// Assert
		findings.Should().HaveCount(2, because: "one offset sits in a function a loop calls, one inside a loop");
	}

	[Test]
	[Description("A computed rowsOffset outside any loop, and a literal offset in a loop, are not reported")]
	public void LintModule_ShouldNotReportPagedRead_WhenOffsetReadsOnePage() {
		// Arrange
		string body = Module(
			"async function page(n) { return await model.load({ rowsOffset: n * 20 }); }\n"
			+ "async function first() { for (const x of [1]) { await model.load({ rowsOffset: 0 }); } return page(2); }\n"
			+ "return { first };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RulePagedReadLoop);

		// Assert
		findings.Should().BeEmpty(because: "one page is read, not page after page");
	}

	#endregion

	#region generated-id-not-unique

	[Test]
	[Description("A generated element id used twice in the view config is reported with its count")]
	public void Lint_ShouldReportGeneratedId_WhenTwoElementsShareIt() {
		// Arrange
		string column = "{ id: \"" + RecordId + "\", code: \"PDS_Name\", caption: \"Name\" }";
		string view = "[{ operation: \"insert\", name: \"Grid\", values: { type: \"crt.DataGrid\", columns: [" + column + ", " + column + "] } }]";

		// Act
		List<PageBodyLintFinding> findings = Findings(Page(viewConfigDiff: view), PageBodyAstLinter.RuleGeneratedIdNotUnique);

		// Assert
		findings.Should().ContainSingle(because: "one id is given to two elements");
		findings[0].Data["count"].Should().Be(2, because: "the finding counts the elements sharing the id");
	}

	[Test]
	[Description("Three ids typed in sequence are noted; distinct generated ids are not reported")]
	public void Lint_ShouldNoteIdsTypedInSequence_AndIgnoreDistinctIds() {
		// Arrange
		string Column(string id) => "{ id: \"" + id + "\", code: \"PDS_Name\" }";
		string view = "[{ operation: \"insert\", name: \"Grid\", values: { type: \"crt.DataGrid\", columns: ["
			+ Column("00000000-0000-0000-0000-000000000001") + ", " + Column("00000000-0000-0000-0000-000000000002") + ", "
			+ Column("00000000-0000-0000-0000-000000000003") + ", " + Column(RecordId) + "] } }]";

		// Act
		List<PageBodyLintFinding> findings = Findings(Page(viewConfigDiff: view), PageBodyAstLinter.RuleGeneratedIdNotUnique);

		// Assert
		findings.Should().ContainSingle(because: "only the three sequential ids form a run; none is duplicated");
		findings[0].Data["typedInSequence"].Should().Be(true, because: "the toolkit treats a typed run as advisory");
		findings[0].Data["count"].Should().Be(3, because: "the run has three ids");
	}

	#endregion

	#region widget-filter-pinned-record

	private static string Widget(string filter, string dependencies = "") =>
		"[{ operation: \"insert\", name: \"Chart\", values: { type: \"crt.ChartWidget\", config: { " + dependencies
		+ "filter: " + filter + " } } }]";

	private static string Filter(string column, string referenceSchema = "Account") =>
		"{ filterType: 1, comparisonType: 3, leftExpression: { expressionType: 0, columnPath: \"" + column + "\" }, "
		+ "rightExpression: { expressionType: 2, parameter: { dataValueType: 10, value: { value: \"" + RecordId
		+ "\", displayValue: \"Acme\" } } }, referenceSchemaName: \"" + referenceSchema + "\" }";

	private const string AccountModel =
		"[{ operation: \"merge\", path: [], values: { dataSources: { PDS: { type: \"crt.EntityDataSource\", "
		+ "config: { entitySchemaName: \"Account\" } } } } }]";

	[Test]
	[Description("A widget filtered to one record of the page's own object (read from the PDS) is reported")]
	public void Lint_ShouldReportPinnedFilter_WhenFilterNamesARecordOfThePageObject() {
		// Arrange
		string body = Page(viewConfigDiff: Widget(Filter("Account")), modelConfigDiff: AccountModel);

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleWidgetFilterPinnedRecord);

		// Assert
		findings.Should().ContainSingle(because: "the filter pins one Account on an Account page");
		findings[0].Data["recordId"].Should().Be(RecordId, because: "the finding names the pinned record");
		findings[0].Data["element"].Should().Be("Chart", because: "the finding names the widget");
	}

	[TestCase("[{ \"operation\": \"insert\", \"path\": [\"dataSources\"], \"propertyName\": \"PDS\", "
		+ "\"values\": { \"type\": \"crt.EntityDataSource\", \"config\": { \"entitySchemaName\": \"Account\" } } }]",
		TestName = "insert at dataSources with propertyName")]
	[TestCase("[{ \"operation\": \"merge\", \"path\": [\"dataSources\", \"PDS\"], "
		+ "\"values\": { \"config\": { \"entitySchemaName\": \"Account\" } } }]",
		TestName = "merge at dataSources.PDS")]
	[TestCase("[{ \"operation\": \"merge\", \"path\": [], \"values\": { \"primaryDataSourceName\": \"MainDS\" } }, "
		+ "{ \"operation\": \"insert\", \"path\": [\"dataSources\"], \"propertyName\": \"MainDS\", "
		+ "\"values\": { \"type\": \"crt.EntityDataSource\", \"config\": { \"entitySchemaName\": \"Account\" } } }]",
		TestName = "insert of a renamed primary data source")]
	[TestCase("[{ \"operation\": \"merge\", \"path\": [\"dataSources\", \"PDS\", \"config\"], "
		+ "\"values\": { \"entitySchemaName\": \"Account\" } }]",
		TestName = "merge into the primary data source's config")]
	[TestCase("[{ \"operation\": \"merge\", \"path\": [\"dataSources\"], \"values\": { \"PDS\": { "
		+ "\"type\": \"crt.EntityDataSource\", \"config\": { \"entitySchemaName\": \"Contact\" } } } }, "
		+ "{ \"operation\": \"merge\", \"path\": [\"dataSources\", \"PDS\", \"config\"], "
		+ "\"values\": { \"entitySchemaName\": \"Account\" } }]",
		TestName = "a later merge into the config overrides an earlier Contact definition")]
	[Description("The page's object is read from every model-config diff shape that defines the primary data source")]
	public void Lint_ShouldReadPageObject_FromDataSourceDiffOperations(string modelConfigDiff) {
		// Arrange
		string body = Page(viewConfigDiff: Widget(Filter("Account")), modelConfigDiff: modelConfigDiff);

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleWidgetFilterPinnedRecord);

		// Assert
		findings.Should().ContainSingle(because: "the diff makes Account the page's object, and the filter pins one Account");
		findings[0].Data["recordId"].Should().Be(RecordId, because: "the finding names the pinned record");
	}

	[Test]
	[Description("The model diff applies in order: an Account definition overridden by a later merge into the config "
		+ "that sets Contact leaves Contact as the page's object, so an Account record is no pin")]
	public void Lint_ShouldUseTheLastPageObject_WhenALaterDiffOverridesIt() {
		// Arrange
		const string modelConfigDiff = "[{ \"operation\": \"merge\", \"path\": [\"dataSources\", \"PDS\"], "
			+ "\"values\": { \"config\": { \"entitySchemaName\": \"Account\" } } }, "
			+ "{ \"operation\": \"merge\", \"path\": [\"dataSources\", \"PDS\", \"config\"], "
			+ "\"values\": { \"entitySchemaName\": \"Contact\" } }]";
		string body = Page(viewConfigDiff: Widget(Filter("Account")), modelConfigDiff: modelConfigDiff);

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleWidgetFilterPinnedRecord);

		// Assert
		findings.Should().BeEmpty(because: "the later merge makes Contact the page's object, so an Account record is a fixed filter");
	}

	[Test]
	[Description("On a list page, or for another object, the page-object case is off; a column bound by dependencies is still checked")]
	public void Lint_ShouldApplyListPageAndDependencies_ToPinnedFilter() {
		// Arrange
		string page = Page(viewConfigDiff: Widget(Filter("Account")), modelConfigDiff: AccountModel);
		string otherObject = Page(viewConfigDiff: Widget(Filter("Owner", "Contact")), modelConfigDiff: AccountModel);
		string bound = Page(viewConfigDiff: Widget(Filter("Owner", "Contact"),
			"dependencies: [{ attributePath: \"Owner\", relationPath: \"PDS.Owner\" }], "));

		// Act
		List<PageBodyLintFinding> onListPage = Findings(page, PageBodyAstLinter.RuleWidgetFilterPinnedRecord,
			new PageLintOptions {ListPage = true});
		List<PageBodyLintFinding> ofOtherObject = Findings(otherObject, PageBodyAstLinter.RuleWidgetFilterPinnedRecord);
		List<PageBodyLintFinding> boundColumn = Findings(bound, PageBodyAstLinter.RuleWidgetFilterPinnedRecord);

		// Assert
		onListPage.Should().BeEmpty(because: "a list page opens no record, so a record of its object is no pin");
		ofOtherObject.Should().BeEmpty(because: "a filter on another object's record is a fixed filter, not a pin");
		boundColumn.Should().ContainSingle(because: "a column the widget binds to the page must follow the page's record");
	}

	[Test]
	[Description("The --entity option names the page's object when the body has no PDS")]
	public void Lint_ShouldUsePageEntityOption_ForPinnedFilter() {
		// Arrange
		string body = Page(viewConfigDiff: Widget(Filter("Account")));

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleWidgetFilterPinnedRecord,
			new PageLintOptions {PageEntity = "Account"});

		// Assert
		findings.Should().ContainSingle(because: "the option supplies the object the body does not declare");
	}

	#endregion

	#region request-without-sender

	[Test]
	[Description("A custom request with a handler that nothing on the page sends is reported; a sent one is not")]
	public void Lint_ShouldReportRequestWithoutSender_WhenNothingSendsIt() {
		// Arrange
		string view = "[{ operation: \"insert\", name: \"Button\", values: { type: \"crt.Button\", clicked: { request: \"usr.Sent\" } } }]";
		string handlers = "[" + Handler("usr.Sent", "") + "," + Handler("usr.Orphan", "if (request.type === \"usr.Orphan\") {}")
			+ "," + Handler("crt.HandleViewModelInitRequest", "") + "]";

		PageLintOptions noModules = new() {Modules = new Dictionary<string, Script>()};

		// Act
		List<PageBodyLintFinding> findings = Findings(Page(handlers, view), PageBodyAstLinter.RuleRequestWithoutSender, noModules);
		List<PageBodyLintFinding> modulesUnknown = Findings(Page(handlers, view), PageBodyAstLinter.RuleRequestWithoutSender);

		// Assert
		findings.Should().ContainSingle(because: "only usr.Orphan is declared and never sent; naming itself is not sending");
		findings[0].Data["request"].Should().Be("usr.Orphan", because: "the finding names the request");
		modulesUnknown.Should().BeEmpty(
			because: "validate-page and the save paths do not know the page's modules, which may send the request");
	}

	[Test]
	[Description("A request another handler or a passed module sends is not reported, and a page without view config is not checked")]
	public void Lint_ShouldNotReportRequestWithoutSender_WhenSentByCodeOrModuleOrNoViewConfig() {
		// Arrange
		string handlers = "[" + Handler("usr.A", "await request.$context.executeRequest({ type: \"usr.B\" });") + ","
			+ Handler("usr.B", "") + "," + Handler("usr.C", "") + "]";
		string withView = Page(handlers, "[{ operation: \"insert\", name: \"B\", values: { type: \"crt.Button\", clicked: { request: \"usr.A\" } } }]");
		string noView = "define(\"P\", [], function() { return { handlers: [" + Handler("usr.X", "") + "] }; });";
		PageLintOptions options = new() {
			Modules = new Dictionary<string, Script> {["UsrMod"] = Parse(Module("return { go: () => ({ type: \"usr.C\" }) };", "UsrMod"))}
		};

		// Act
		List<PageBodyLintFinding> findings = Findings(withView, PageBodyAstLinter.RuleRequestWithoutSender, options);
		List<PageBodyLintFinding> notChecked = Findings(noView, PageBodyAstLinter.RuleRequestWithoutSender);

		// Assert
		findings.Should().BeEmpty(because: "usr.A is bound, usr.B is sent by a handler and usr.C by the module");
		notChecked.Should().BeEmpty(because: "without a view config nobody knows what the buttons send");
	}

	#endregion

	#region field-change-saves-record

	[Test]
	[Description("A change handler that saves through a page function is reported, and so is a plain write that starts it")]
	public void Lint_ShouldReportFieldChangeSave_AndThePlainWriteThatStartsIt() {
		// Arrange
		string handlers = "["
			+ Handler("crt.HandleViewModelAttributeChangeRequest",
				"if (request.attributeName === \"Status\") { await saveIt(request); }") + ","
			+ Handler("usr.Pick", "request.$context.Status = 1;")
			+ "]";
		string body = Page(handlers,
			factoryCode: "async function saveIt(r) { await r.$context.executeRequest({ type: \"crt.SaveRecordRequest\" }); }");

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFieldChangeSavesRecord);

		// Assert
		findings.Should().HaveCount(2, because: "the saving change handler and the write that starts it are both reported");
		findings[0].Data["via"].Should().Be("UsrTest_FormPage.saveIt", because: "the save is reached through a page function");
		findings[1].Data["attribute"].Should().Be("Status", because: "the plain write names the attribute it starts");
	}

	[Test]
	[Description("A save through a module is followed only when the module is passed; a change handler that does not save is silent")]
	public void Lint_ShouldFollowModuleSave_OnlyWhenModuleIsPassed() {
		// Arrange
		string handlers = "[" + Handler("crt.HandleViewModelAttributeChangeRequest", "await UsrMod.persist(request);") + ","
			+ Handler("crt.HandleViewModelAttributeChangeRequest", "request.$context.Total = 2;") + "]";
		string body = Page(handlers, deps: "[\"UsrMod\"]", parameters: "UsrMod");
		Script module = Parse(Module(
			"async function persist(r) { await r.$context.executeRequest({ type: \"crt.SaveRecordRequest\" }); }\n"
			+ "return { persist };", "UsrMod"));

		// Act
		List<PageBodyLintFinding> withoutModule = Findings(body, PageBodyAstLinter.RuleFieldChangeSavesRecord);
		List<PageBodyLintFinding> withModule = Findings(body, PageBodyAstLinter.RuleFieldChangeSavesRecord,
			new PageLintOptions {Modules = new Dictionary<string, Script> {["UsrMod"] = module}});

		// Assert
		withoutModule.Should().BeEmpty(because: "a module that was not passed cannot be followed");
		withModule.Should().HaveCount(2, because: "the module saves, and the saver tests no attribute, so the plain write starts it");
		withModule[0].Data["via"].Should().Be("UsrMod.persist", because: "the finding names the module function that saves");
	}

	[TestCase("define(\"UsrMod\", [], () => ({\n  persist: async (r) => { await r.$context.executeRequest({ type: \"crt.SaveRecordRequest\" }); }\n}));",
		TestName = "concise arrow factory, inline export")]
	[TestCase("define(\"UsrMod\", [], () => {\n  async function persist(r) { await r.$context.executeRequest({ type: \"crt.SaveRecordRequest\" }); }\n"
		+ "  return { persist };\n});", TestName = "arrow factory with a block body")]
	[Description("A save is followed into a module whose AMD factory is an arrow function, concise or with a block body")]
	public void Lint_ShouldFollowModuleSave_WhenFactoryIsAnArrowFunction(string moduleBody) {
		// Arrange
		string handlers = "[" + Handler("crt.HandleViewModelAttributeChangeRequest", "await UsrMod.persist(request);") + "]";
		string body = Page(handlers, deps: "[\"UsrMod\"]", parameters: "UsrMod");
		PageLintOptions options = new() {Modules = new Dictionary<string, Script> {["UsrMod"] = Parse(moduleBody)}};

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFieldChangeSavesRecord, options);

		// Assert
		findings.Should().ContainSingle(because: "the change handler saves through the module's exported persist");
		findings[0].Data["via"].Should().Be("UsrMod.persist", because: "the finding names the module function that saves");
	}

	[TestCase("await UsrMod[\"persist\"](request);", TestName = "bracket call, double quotes")]
	[TestCase("await UsrMod['persist'](request);", TestName = "bracket call, single quotes")]
	[Description("A module function called with a static string key is followed like a dot call")]
	public void Lint_ShouldFollowModuleSave_WhenTheModuleFunctionIsCalledWithABracketKey(string call) {
		// Arrange
		string handlers = "[" + Handler("crt.HandleViewModelAttributeChangeRequest", call) + "]";
		string body = Page(handlers, deps: "[\"UsrMod\"]", parameters: "UsrMod");
		Script module = Parse("define(\"UsrMod\", [], function () {\n"
			+ "  return { persist: async (r) => { await r.$context.executeRequest({ type: \"crt.SaveRecordRequest\" }); } };\n});");
		PageLintOptions options = new() {Modules = new Dictionary<string, Script> {["UsrMod"] = module}};

		// Act
		List<PageBodyLintFinding> findings = Findings(body, PageBodyAstLinter.RuleFieldChangeSavesRecord, options);

		// Assert
		findings.Should().ContainSingle(because: "UsrMod[\"persist\"] is the module's exported persist, which saves");
		findings[0].Data["via"].Should().Be("UsrMod.persist", because: "the finding names the module function that saves");
	}

	[TestCase("if (request.attributeName !== \"Status\") { return next?.handle(request); }\nawait saveIt(request);")]
	[TestCase("if (request.attributeName != \"Status\") return next?.handle(request);\nawait saveIt(request);")]
	[TestCase("switch (request.attributeName) { case \"Status\": await saveIt(request); break; default: break; }")]
	[Description("A change handler guarded by an early exit on !== or by a switch reacts only to the attributes it names")]
	public void Lint_ShouldReadGuardAndSwitch_AsTheAttributesTheChangeHandlerReactsTo(string changeHandler) {
		// Arrange
		string handlers = "["
			+ Handler("crt.HandleViewModelAttributeChangeRequest", changeHandler) + ","
			+ Handler("usr.Pick", "request.$context.Status = 1;\nrequest.$context.Other = 2;")
			+ "]";
		string body = Page(handlers,
			factoryCode: "async function saveIt(r) { await r.$context.executeRequest({ type: \"crt.SaveRecordRequest\" }); }");

		// Act
		List<PageBodyLintFinding> writes = Findings(body, PageBodyAstLinter.RuleFieldChangeSavesRecord)
			.Where(f => f.Data.ContainsKey("attribute")).ToList();

		// Assert
		writes.Should().ContainSingle(because: "only Status reaches the saving handler; Other is filtered out by the guard");
		writes[0].Data["attribute"].Should().Be("Status", because: "the guard names Status");
	}

	[Test]
	[Description("A plain write in the page is reported at the write; one in a module at the handler that reaches it")]
	public void Lint_ShouldAnchorPlainWrite_AtTheWriteInThePage_AndAtTheHandlerForAModule() {
		// Arrange
		string saver = Handler("crt.HandleViewModelAttributeChangeRequest",
			"await request.$context.executeRequest({ type: \"crt.SaveRecordRequest\" });");
		string pageBody = Page("[" + saver + "," + Handler("usr.Pick", "const x = 1;\n\nrequest.$context.Status = x;") + "]");
		string moduleBody = Page("[" + saver + "," + Handler("usr.Pick", "UsrMod.touch(request);") + "]",
			deps: "[\"UsrMod\"]", parameters: "UsrMod");
		Script module = Parse(Module("function touch(r) { r.$context.Total = 2; }\nreturn { touch };", "UsrMod"));
		PageLintOptions withModule = new() {Modules = new Dictionary<string, Script> {["UsrMod"] = module}};
		int writeLine = pageBody.Split('\n').ToList().FindIndex(l => l.Contains("request.$context.Status = x")) + 1;
		int handlerLine = moduleBody.Split('\n').ToList().FindIndex(l => l.Contains("usr.Pick")) + 1;

		// Act
		PageBodyLintFinding inPage = Findings(pageBody, PageBodyAstLinter.RuleFieldChangeSavesRecord)
			.Single(f => f.Data.ContainsKey("attribute"));
		PageBodyLintFinding inModule = Findings(moduleBody, PageBodyAstLinter.RuleFieldChangeSavesRecord, withModule)
			.Single(f => f.Data.ContainsKey("attribute"));

		// Assert
		inPage.Line.Should().Be(writeLine, because: "a write in the page is reported where it is written");
		inModule.Line.Should().Be(handlerLine, because: "a module's lines are not the page's, so the handler that calls into the module is the anchor");
		inModule.Data["via"].Should().Be("UsrMod.touch", because: "the finding names the module function that writes");
	}

	#endregion

	#region repeated-block-in-module

	private static string Block(string name, string entity, string column) =>
		"async function " + name + "(id) {\n"
		+ "  const model = await sdk.Model.create(\"" + entity + "\");\n"
		+ "  const filter = new sdk.FilterGroup();\n"
		+ "  await filter.addSchemaColumnFilterWithParameter(sdk.ComparisonType.Equal, \"" + column + "\", id);\n"
		+ "  const rows = await model.load({ attributes: [\"" + column + "\"], parameters: [{ type: sdk.ModelParameterType.Filter, value: filter }] });\n"
		+ "  if (!rows.length) { throw new Error(\"none\"); }\n"
		+ "  const message = sdk.HandlerChainService.instance;\n"
		+ "  await message.process({ type: \"crt.ShowDialogRequest\", $context: null, dialogConfig: { data: { message: rows[0].Name } } });\n"
		+ "  return rows.map((r) => r.Id);\n"
		+ "}\n";

	[Test]
	[Description("Two functions of one module that write out the same block with other values are one finding on the first")]
	public void LintModule_ShouldReportRepeatedBlock_WhenTwoFunctionsRepeatIt() {
		// Arrange
		string body = Module(Block("readContacts", "Contact", "Account") + Block("readOrders", "Order", "Owner")
			+ "return { readContacts, readOrders };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RuleRepeatedBlockInModule);

		// Assert
		findings.Should().ContainSingle(because: "the two functions form one group");
		((string[])findings[0].Data["functions"]).Should().Equal(["readContacts", "readOrders"],
			because: "the group names its members in line order");
	}

	// A module function of `steps` distinct API calls, the same calls in every function, so every pair passes the cheap
	// checks and reaches the in-order comparison.
	private static string LongFunction(string name, int steps) {
		System.Text.StringBuilder body = new($"function {name}(api) {{\n");
		for (int i = 0; i < steps; i++) {
			body.Append($"  api.step{i}({i});\n");
		}
		return body.Append("}\n").ToString();
	}

	[Test]
	[Description("A large client module (functions of thousands of steps, many of them alike) is checked for repeated blocks within the bounds, and a real repeat in it is still found")]
	public void LintModule_ShouldBoundRepeatedBlockComparison_WhenTheModuleIsLarge() {
		// Arrange
		System.Text.StringBuilder module = new();
		module.Append(Block("readContacts", "Contact", "Account")).Append(Block("readOrders", "Order", "Owner"));
		module.Append(LongFunction("huge1", 5_000)).Append(LongFunction("huge2", 5_000));
		for (int i = 0; i < 40; i++) {
			module.Append(LongFunction($"big{i}", 1_500));
		}
		string body = Module(module + "return { readContacts, readOrders };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RuleRepeatedBlockInModule);

		// Assert
		findings.Should().Contain(f => ((string[])f.Data["functions"]).SequenceEqual(new[] {"readContacts", "readOrders"}),
			because: "the small functions are compared first, within the budget, so the real repeat is still reported");
		findings.Should().NotContain(f => ((string[])f.Data["functions"]).Contains("huge1"),
			because: "a function of more than " + PageBodyAstLinter.MaxComparedBlockSteps + " steps is not compared");
	}

	[TestCase(true, true, TestName = "lint-page (uncapped): complete, the long repeat is reported")]
	[TestCase(false, false, TestName = "validation and saves (capped): bounded, the long repeat is not compared")]
	[Description("Two functions with the same 2,001 calls in order are a repeat; the uncapped lint-page path compares them, the bounded interactive path does not")]
	public void LintModule_ShouldCompareFunctionsOverTheStepBound_OnlyWhenUncapped(bool uncapped, bool reported) {
		// Arrange
		int steps = PageBodyAstLinter.MaxComparedBlockSteps + 1;
		string body = Module(LongFunction("first", steps) + LongFunction("second", steps) + "return { first, second };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RuleRepeatedBlockInModule,
			new PageLintOptions {Uncapped = uncapped});

		// Assert
		findings.Any(f => ((string[])f.Data["functions"]).SequenceEqual(new[] {"first", "second"})).Should().Be(reported,
			because: "lint-page must find every repeat the toolkit finds; only the interactive paths are bounded");
	}

	[Test]
	[Description("A function that calls the other, and a single function, are not repeated blocks")]
	public void LintModule_ShouldNotReportRepeatedBlock_WhenOneCallsTheOther() {
		// Arrange
		string body = Module(Block("readContacts", "Contact", "Account")
			+ "async function run() { return readContacts(1); }\nreturn { run };");

		// Act
		List<PageBodyLintFinding> findings = ModuleFindings(body, PageBodyAstLinter.RuleRepeatedBlockInModule);

		// Assert
		findings.Should().BeEmpty(because: "a single block written once is no repeat");
	}

	#endregion

	#region aligned rules and options

	[Test]
	[Description("A record id in a config section is reported once per section with its count; an element id is not")]
	public void Lint_ShouldReportConfigRecordIds_WithRecordIdAndCount() {
		// Arrange
		string model = "[{ operation: \"merge\", path: [], values: { attributes: { Owner: { value: \"" + RecordId
			+ "\" }, Manager: { value: \"" + RecordId + "\" } } } }]";
		string view = "[{ operation: \"insert\", name: \"G\", values: { type: \"crt.DataGrid\", columns: [{ id: \"" + RecordId + "\", code: \"A\" }] } }]";

		// Act
		List<PageBodyLintFinding> findings = Findings(Page(viewConfigDiff: view, modelConfigDiff: model),
			PageBodyAstLinter.RuleGuidLiteralDataReference);

		// Assert
		findings.Should().ContainSingle(because: "the model config names the record twice; the view id is an element id");
		findings[0].Data["recordId"].Should().Be(RecordId, because: "the toolkit maps severity from the record id");
		findings[0].Data["count"].Should().Be(2, because: "the occurrences of one section are counted in one finding");
	}

	[Test]
	[Description("A designer-readonly-binding finding carries the element and the binding")]
	public void Lint_ShouldCarryElementAndBinding_OnDesignerReadonlyBinding() {
		// Arrange
		string view = "[{ operation: \"insert\", name: \"Amount\", values: { type: \"crt.NumberInput\", readonly: \"$IsLocked\" } }]";

		// Act
		List<PageBodyLintFinding> findings = Findings(Page(viewConfigDiff: view), PageBodyAstLinter.RuleDesignerReadonlyBinding);

		// Assert
		findings.Should().ContainSingle(because: "one element is read-only through a binding");
		findings[0].Data["element"].Should().Be("Amount", because: "the toolkit names the element");
		findings[0].Data["binding"].Should().Be("$IsLocked", because: "the toolkit names the binding");
	}

	[Test]
	[Description("An uncapped lint keeps every finding where the default report stops at the per-rule cap")]
	public void Lint_ShouldKeepEveryFinding_WhenUncapped() {
		// Arrange
		string literals = string.Join(";\n", Enumerable.Range(0, PageBodyAstLinter.MaxFindingsPerRule + 5)
			.Select(i => $"const v{i} = \"{System.Guid.NewGuid()}\""));
		string body = Page("[" + Handler("usr.Ids", literals) + "]");

		// Act
		List<PageBodyLintFinding> capped = Findings(body, PageBodyAstLinter.RuleGuidLiteralDataReference);
		List<PageBodyLintFinding> uncapped = Findings(body, PageBodyAstLinter.RuleGuidLiteralDataReference,
			new PageLintOptions {Uncapped = true});

		// Assert
		capped.Should().HaveCount(PageBodyAstLinter.MaxFindingsPerRule + 1, because: "the capped report lists the cap and one summary");
		uncapped.Should().HaveCount(PageBodyAstLinter.MaxFindingsPerRule + 5, because: "lint-page hands every finding to its caller");
	}

	#endregion

	#region save paths

	[Test]
	[Description("The save-path entry points (update-page, sync-pages, update-client-unit-schema) report the new warnings, "
		+ "skip undocumented-platform-api when they have no documented list and do not run request-without-sender")]
	public void SavePathLint_ShouldReportNewWarnings_WithoutTheListOrModuleDependentRules() {
		// Arrange
		const string send = "await sdk.HandlerChainService.instance.process({ type: \"crt.SecretInternalRequest\", $context: request.$context });";
		const string wait = "await new Promise((resolve) => setTimeout(resolve, 1500));\nawait request.$context.loadData();";
		string handlers = "[" + Handler("usr.Orphan", wait + "\n" + send) + "]";
		string view = "[{ operation: \"insert\", name: \"Run\", values: { type: \"crt.Button\", clicked: { request: \"usr.Other\" } } }]";
		string page = Page(handlers, view, deps: "[\"@creatio-devkit/common\"]", parameters: "sdk");
		string module = Module("async function run(request) {\n" + wait + "\n" + send + "\n}\nreturn { run };");

		// Act
		string[] pageRules = PageBodyAstLinter.Lint(Parse(page)).Select(f => f.Rule).ToArray();
		bool isModule = PageBodyAstLinter.TryLintClientModuleBody(module, out IReadOnlyList<PageBodyLintFinding> moduleFindings);
		string[] moduleRules = moduleFindings.Select(f => f.Rule).ToArray();

		// Assert
		pageRules.Should().Contain(PageBodyAstLinter.RuleFixedWaitBeforeRead, because: "the ported rules run on every save");
		pageRules.Should().NotContain(PageBodyAstLinter.RuleUndocumentedPlatformApi,
			because: "without a documented list (the default options) the rule is skipped");
		pageRules.Should().NotContain(PageBodyAstLinter.RuleRequestWithoutSender,
			because: "the save paths do not know the page's modules, which may send the request");
		isModule.Should().BeTrue(because: "the module body is a client module");
		moduleRules.Should().Contain(PageBodyAstLinter.RuleFixedWaitBeforeRead, because: "modules get the ported rules too");
		moduleRules.Should().NotContain(PageBodyAstLinter.RuleUndocumentedPlatformApi,
			because: "without a documented list the module rule is skipped too");
	}

	#endregion
}
