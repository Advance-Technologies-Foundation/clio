using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using Clio;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>Unit tests for <see cref="LintPageCommand"/> (ENG-108577, AC-1 and AC-3).</summary>
[TestFixture]
[Property("Module", "Command")]
public sealed class LintPageCommandTests : BaseCommandTests<LintPageOptions> {

	private const string PageBody =
		"define(\"UsrDemo_FormPage\", [\"UsrDemoModule\"], function(UsrDemoModule) {\n"
		+ "  return {\n"
		+ "    viewConfigDiff: [],\n"
		+ "    handlers: [\n"
		+ "      { request: \"crt.HandleViewModelAttributeChangeRequest\", handler: async (request, next) => {\n"
		+ "        await UsrDemoModule.persist(request);\n"
		+ "        return next?.handle(request);\n"
		+ "      } }\n"
		+ "    ]\n"
		+ "  };\n"
		+ "});";

	private const string ModuleBody =
		"define(\"UsrDemoModule\", [\"@creatio-devkit/common\"], function(sdk) {\n"
		+ "  async function persist(request) {\n"
		+ "    await new Promise((resolve) => setTimeout(resolve, 1500));\n"
		+ "    await request.$context.loadData();\n"
		+ "    await request.$context.executeRequest({ type: \"crt.SaveRecordRequest\" });\n"
		+ "  }\n"
		+ "  return { persist };\n"
		+ "});";

	private ILogger _logger;
	private IDocumentedRequestCatalog _documented;
	private string _pagePath;
	private string _modulePath;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_logger = Substitute.For<ILogger>();
		_documented = Substitute.For<IDocumentedRequestCatalog>();
		containerBuilder.AddTransient(_ => _logger);
		containerBuilder.AddTransient(_ => _documented);
	}

	public override void Setup() {
		base.Setup();
		string root = FileSystem.Directory.GetCurrentDirectory();
		_pagePath = FileSystem.Path.Combine(root, "body.js");
		_modulePath = FileSystem.Path.Combine(root, "module.js");
		FileSystem.AddFile(_pagePath, new MockFileData(PageBody));
		FileSystem.AddFile(_modulePath, new MockFileData(ModuleBody));
		_documented.LoadCachedAsync(Arg.Any<string>(), Arg.Any<System.Threading.CancellationToken>())
			.Returns(new DocumentedRequestList(null, "not loaded in this test"));
	}

	public override void TearDown() {
		_logger.ClearReceivedCalls();
		_documented.ClearReceivedCalls();
		base.TearDown();
	}

	private JsonElement PrintedReport() {
		string json = _logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteLine))
			.Select(call => call.GetArguments().FirstOrDefault() as string).Single(text => text is not null);
		return JsonDocument.Parse(json).RootElement;
	}

	[Test]
	[Description("lint-page lints a page and the module it imports without an environment and prints JSON findings with stable rule ids")]
	public void Execute_ShouldPrintFindingsOfPageAndModule_AsJson() {
		// Arrange
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = _pagePath, Modules = [_modulePath]});

		// Assert
		exitCode.Should().Be(0, because: "findings are the result, not a failure");
		JsonElement report = PrintedReport();
		JsonElement[] findings = report.GetProperty("findings").EnumerateArray().ToArray();
		findings.Should().Contain(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFieldChangeSavesRecord
				&& f.GetProperty("section").GetString() == "handlers"
				&& f.GetProperty("data").GetProperty("via").GetString() == "UsrDemoModule.persist",
			because: "the page's change handler saves through the module passed with --module");
		findings.Should().Contain(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFixedWaitBeforeRead
				&& f.GetProperty("section").GetString() == "module" && f.GetProperty("file").GetString() == _modulePath,
			because: "the module sleeps a fixed time before it reads");
		report.GetProperty("skipped").EnumerateArray().Should().Contain(
			s => s.GetProperty("rule").GetString() == PageBodyAstLinter.RuleUndocumentedPlatformApi,
			because: "without the request registry the rule is listed as skipped, not run");
	}

	[Test]
	[Description("lint-page runs undocumented-platform-api when the documented list is available")]
	public void Execute_ShouldReportUndocumentedRequest_WhenListIsAvailable() {
		// Arrange
		_documented.LoadCachedAsync(Arg.Any<string>(), Arg.Any<System.Threading.CancellationToken>())
			.Returns(new DocumentedRequestList(new System.Collections.Generic.HashSet<string> {"crt.HandleViewModelAttributeChangeRequest"}, null));
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = _pagePath, Modules = [_modulePath], PlatformVersion = "8.3.1"});

		// Assert
		exitCode.Should().Be(0, because: "findings are the result, not a failure");
		JsonElement report = PrintedReport();
		report.GetProperty("skipped").GetArrayLength().Should().Be(0, because: "every rule ran");
		report.GetProperty("findings").EnumerateArray().Should().Contain(
			f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleUndocumentedPlatformApi
				&& f.GetProperty("data").GetProperty("request").GetString() == "crt.SaveRecordRequest",
			because: "the module sends a request the list does not hold");
		_documented.Received(1).LoadCachedAsync("8.3.1", Arg.Any<System.Threading.CancellationToken>());
	}

	[Test]
	[Description("lint-page names the section a finding is in by its position, so a page written on one line is not labelled with its first section")]
	public void Execute_ShouldNameSectionByPosition_WhenPageIsOneLine() {
		// Arrange
		string oneLine = FileSystem.Path.Combine(FileSystem.Directory.GetCurrentDirectory(), "one-line.js");
		FileSystem.AddFile(oneLine, new MockFileData(
			"define(\"UsrOne_FormPage\", [], function() { return { viewConfigDiff: [], viewModelConfigDiff: [], "
			+ "modelConfigDiff: [], handlers: [{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => { "
			+ "await new Promise((resolve) => setTimeout(resolve, 1500)); await request.$context.loadData(); "
			+ "return next?.handle(request); } }], converters: {}, validators: {} }; });"));
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = oneLine});

		// Assert
		exitCode.Should().Be(0, because: "findings are the result, not a failure");
		JsonElement wait = PrintedReport().GetProperty("findings").EnumerateArray()
			.Single(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFixedWaitBeforeRead);
		wait.GetProperty("section").GetString().Should().Be("handlers",
			because: "the wait is inside a handler, although every section of the page starts on line 1");
	}

	[Test]
	[Description("lint-page exits non-zero with an error for a missing file or no file at all")]
	public void Execute_ShouldFail_WhenInputIsMissing() {
		// Arrange
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int missing = command.Execute(new LintPageOptions {Page = "missing.js"});
		int none = command.Execute(new LintPageOptions());

		// Assert
		missing.Should().Be(1, because: "a missing file cannot be linted");
		none.Should().Be(1, because: "there is nothing to lint");
		_logger.Received(2).WriteError(Arg.Any<string>());
		_logger.DidNotReceive().WriteLine(Arg.Any<string>());
	}

	[Test]
	[Description("A readable file that is not valid JavaScript is one syntax-error finding at the parser's location, and the other files are still linted")]
	public void Execute_ShouldReportSyntaxError_AndLintTheOtherFiles_WhenAFileDoesNotParse() {
		// Arrange
		string broken = FileSystem.Path.Combine(FileSystem.Directory.GetCurrentDirectory(), "broken.js");
		FileSystem.AddFile(broken, new MockFileData("define(\"X\", [], function() {\n  return { ; });"));
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = broken, Modules = [_modulePath]});

		// Assert
		exitCode.Should().Be(0, because: "the run produced a report; the syntax error is a finding in it");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
		JsonElement[] findings = PrintedReport().GetProperty("findings").EnumerateArray().ToArray();
		JsonElement syntax = findings.Single(f => f.GetProperty("rule").GetString() == LintPageCommand.RuleSyntaxError);
		syntax.GetProperty("file").GetString().Should().Be(broken, because: "the finding names the file that does not parse");
		syntax.GetProperty("severity").GetString().Should().Be("error", because: "a file that does not parse cannot run");
		syntax.GetProperty("line").GetInt32().Should().Be(2, because: "the finding carries the parser's line");
		syntax.GetProperty("column").GetInt32().Should().BePositive(because: "the finding carries the parser's column");
		findings.Should().Contain(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFixedWaitBeforeRead
				&& f.GetProperty("file").GetString() == _modulePath,
			because: "the module that does parse is still linted");
	}

	[Test]
	[Description("A module whose timer delay is not a finite number (1e309) still prints a report that parses as JSON, "
		+ "with the findings of the other files in it")]
	public void Execute_ShouldPrintParseableReport_WhenADelayIsNotFinite() {
		// Arrange
		string infinite = FileSystem.Path.Combine(FileSystem.Directory.GetCurrentDirectory(), "infinite.js");
		FileSystem.AddFile(infinite, new MockFileData("define(\"UsrInfinite\", [], function() {\n"
			+ "  function run(request) { setTimeout(() => request.$context.loadData(), 1e309); }\n"
			+ "  return { run };\n});"));
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Modules = [infinite, _modulePath]});

		// Assert
		exitCode.Should().Be(0, because: "the run produced a report");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
		JsonElement[] findings = PrintedReport().GetProperty("findings").EnumerateArray().ToArray();
		findings.Should().NotContain(f => f.GetProperty("file").GetString() == infinite
				&& f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFixedWaitBeforeRead,
			because: "an infinite delay fires at once, so it is no fixed wait");
		findings.Should().Contain(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFixedWaitBeforeRead
				&& f.GetProperty("file").GetString() == _modulePath,
			because: "the findings of the other module are not lost");
	}

	[Test]
	[Description("A page passed with --module is linted as a page, so its findings carry page sections, not `module`")]
	public void Execute_ShouldLintPagePassedAsModule_AsAPage() {
		// Arrange
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Modules = [_pagePath, _modulePath]});

		// Assert
		exitCode.Should().Be(0, because: "findings are the result, not a failure");
		JsonElement[] findings = PrintedReport().GetProperty("findings").EnumerateArray().ToArray();
		findings.Should().Contain(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleFieldChangeSavesRecord
				&& f.GetProperty("file").GetString() == _pagePath && f.GetProperty("section").GetString() == "handlers",
			because: "a file whose factory returns page sections is a page wherever it is passed");
		findings.Where(f => f.GetProperty("file").GetString() == _pagePath)
			.Should().NotContain(f => f.GetProperty("section").GetString() == "module",
				because: "page findings are labelled with the page section they are in");
	}

	[Test]
	[Description("A file that exists but cannot be read (locked) fails the run with one error and prints no report")]
	public void Execute_ShouldFail_WhenFileCannotBeRead() {
		// Arrange
		string locked = FileSystem.Path.Combine(FileSystem.Directory.GetCurrentDirectory(), "locked.js");
		FileSystem.AddFile(locked, new MockFileData(PageBody) {AllowedFileShare = System.IO.FileShare.None});
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = locked});

		// Assert
		exitCode.Should().Be(1, because: "an unreadable file cannot be linted");
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("cannot read")));
		_logger.DidNotReceive().WriteLine(Arg.Any<string>());
	}

	[TestCase("lint-page --page body.js --module a.js --module b.js", TestName = "repeated --module")]
	[TestCase("lint-page --module a.js --page body.js --module=b.js", TestName = "repeated --module, inline form")]
	[TestCase("lint-page --page body.js --module a.js b.js", TestName = "one --module with several paths")]
	[Description("The CLI accepts --module repeated once per module, as well as several paths after one --module")]
	public void Parse_ShouldCollectEveryModule_WhenModuleIsRepeated(string commandLine) {
		// Arrange
		string[] args = commandLine.Split(' ');
		LintPageOptions options = null;

		// Act
		ParserResult<LintPageOptions> result = Parser.Default.ParseArguments<LintPageOptions>(
			Program.NormalizeCommandLineArgs(args).Skip(1));
		result.WithParsed(parsed => options = parsed);

		// Assert
		result.Tag.Should().Be(ParserResultType.Parsed, because: "the toolkit passes one --module per module file");
		options.Modules.Should().Equal(["a.js", "b.js"], because: "every module path reaches the command, in order");
		options.Page.Should().Be("body.js", because: "the other options are left as they were");
	}

	[Test]
	[Description("A missing --module file fails the run with one error and prints no report")]
	public void Execute_ShouldFail_WhenModuleFileIsMissing() {
		// Arrange
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = _pagePath, Modules = [_modulePath, "missing-module.js"]});

		// Assert
		exitCode.Should().Be(1, because: "a report without a module the caller passed would miss its findings silently");
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("missing-module.js")));
		_logger.DidNotReceive().WriteLine(Arg.Any<string>());
	}

	private const string SchemaBody =
		"using System.Web;\n"
		+ "namespace Terrasoft.Configuration\n"
		+ "{\n"
		+ "\tpublic class OrderHelper { }\n"
		+ "}\n";

	[Test]
	[Description("lint-page lints a C# schema without an environment and prints its findings in the page findings' JSON (ENG-108584 AC-3)")]
	public void Execute_ShouldPrintSchemaFindings_AsJson() {
		// Arrange
		string schemaPath = FileSystem.Path.Combine(FileSystem.Directory.GetCurrentDirectory(), "OrderHelper.cs");
		FileSystem.AddFile(schemaPath, new MockFileData(SchemaBody));
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Schemas = [schemaPath], Prefix = "Usr"});

		// Assert
		exitCode.Should().Be(0, because: "findings are the result, not a failure");
		JsonElement report = PrintedReport();
		JsonElement[] findings = report.GetProperty("findings").EnumerateArray().ToArray();
		findings.Select(f => (f.GetProperty("rule").GetString(), f.GetProperty("line").GetInt32())).Should().Equal(
			[(CSharpSchemaLinter.RuleSchemaPrefix, 0), (CSharpSchemaLinter.RuleSchemaPrefix, 4),
				(CSharpSchemaLinter.RuleNetFrameworkApi, 1)],
			because: "the schema named after its file and its class lack the prefix, and the using is framework-only");
		findings.Should().OnlyContain(f => f.GetProperty("file").GetString() == schemaPath
				&& f.GetProperty("section").GetString() == "schema" && f.GetProperty("severity").GetString() == "warning",
			because: "C# findings carry the file as passed, the `schema` section and the warning severity");
		findings[0].GetProperty("data").GetProperty("name").GetString().Should().Be("OrderHelper",
			because: "the schema name is the file name without its extension");
		report.GetProperty("skipped").GetArrayLength().Should().Be(0,
			because: "a schema-only run skips nothing: the request list is a page rule's input and a prefix was given");
		_documented.DidNotReceive().LoadCachedAsync(Arg.Any<string>(), Arg.Any<System.Threading.CancellationToken>());
	}

	[Test]
	[Description("Without --prefix the prefix rule is skipped and listed under skipped with its reason (ENG-108584 AC-6)")]
	public void Execute_ShouldSkipPrefixRule_WhenNoPrefix() {
		// Arrange
		string schemaPath = FileSystem.Path.Combine(FileSystem.Directory.GetCurrentDirectory(), "OrderHelper.cs");
		FileSystem.AddFile(schemaPath, new MockFileData(SchemaBody));
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Schemas = [schemaPath]});

		// Assert
		exitCode.Should().Be(0, because: "a skipped rule is reported, not a failure");
		JsonElement report = PrintedReport();
		report.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("rule").GetString())
			.Should().Equal([CSharpSchemaLinter.RuleNetFrameworkApi], because: "the other rules still run");
		JsonElement skipped = report.GetProperty("skipped").EnumerateArray().Single();
		skipped.GetProperty("rule").GetString().Should().Be(CSharpSchemaLinter.RuleSchemaPrefix,
			because: "a report without the rule must not read as every name carrying the prefix");
		skipped.GetProperty("reason").GetString().Should().Contain("--prefix", because: "the reason names the way out");
	}

	[Test]
	[Description("A missing --schema file fails the run with one error and prints no report (ENG-108584 AC-7)")]
	public void Execute_ShouldFail_WhenSchemaFileIsMissing() {
		// Arrange
		LintPageCommand command = Container.GetRequiredService<LintPageCommand>();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = _pagePath, Schemas = ["UsrMissing.cs"], Prefix = "Usr"});

		// Assert
		exitCode.Should().Be(1, because: "a report without a schema the caller passed would miss its findings silently");
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("UsrMissing.cs")));
		_logger.DidNotReceive().WriteLine(Arg.Any<string>());
	}

	[TestCase("lint-page --schema A.cs --prefix Usr --schema B.cs", TestName = "repeated --schema")]
	[TestCase("lint-page --schema A.cs B.cs --prefix Usr", TestName = "one --schema with several paths")]
	[Description("The CLI accepts --schema repeated once per schema, as well as several paths after one --schema")]
	public void Parse_ShouldCollectEverySchema_WhenSchemaIsRepeated(string commandLine) {
		// Arrange
		string[] args = commandLine.Split(' ');
		LintPageOptions options = null;

		// Act
		ParserResult<LintPageOptions> result = Parser.Default.ParseArguments<LintPageOptions>(
			Program.NormalizeCommandLineArgs(args).Skip(1));
		result.WithParsed(parsed => options = parsed);

		// Assert
		result.Tag.Should().Be(ParserResultType.Parsed, because: "a caller passes one --schema per schema file");
		options.Schemas.Should().Equal(["A.cs", "B.cs"], because: "every schema path reaches the command, in order");
		options.Prefix.Should().Be("Usr", because: "the other options are left as they were");
	}
}
