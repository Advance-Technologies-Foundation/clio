using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Conformance corpus for the page lint rules the CAADT migration gate mirrors (ENG-108577, AC-6). Each folder of
/// <c>Fixtures/lint-conformance</c> is one rule: a synthetic <c>page.js</c> and/or <c>module.js</c>, and an
/// <c>expected.json</c> with every finding <c>lint-page</c> must print for them, no more and no less. A rule changed on
/// one side shows up here as a changed finding list, not as a silent disagreement with the toolkit. A C# rule's folder
/// (ENG-108584) holds one <c>&lt;Schema&gt;.cs</c>, linted as <c>--schema</c> with the <c>prefix</c> of its expected.json.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageLintConformanceTests {

	private static readonly string CorpusRoot = Path.Combine(TestContext.CurrentContext.TestDirectory,
		"Command", "McpServer", "Fixtures", "lint-conformance");

	private static readonly string[] MirroredRules = [
		PageBodyAstLinter.RuleFunctionTooLong, PageBodyAstLinter.RuleHandlerTooManyNestedFunctions,
		PageBodyAstLinter.RuleDuplicateFunctionInPage, PageBodyAstLinter.RuleCatchLogOnly,
		PageBodyAstLinter.RuleCatchDiscardsError, PageBodyAstLinter.RuleDesignerReadonlyBinding,
		PageBodyAstLinter.RuleRightsReadNotBatched, PageBodyAstLinter.RuleNumericComparisonType,
		PageBodyAstLinter.RuleSequentialIndependentAwaits, PageBodyAstLinter.RuleGuidLiteralDataReference,
		PageBodyAstLinter.RuleHandlerWithoutNext, PageBodyAstLinter.RuleClassicApiInFreedomCode,
		PageBodyAstLinter.RuleFixedWaitBeforeRead, PageBodyAstLinter.RuleUndocumentedPlatformApi,
		PageBodyAstLinter.RuleUncheckedWriteResult, PageBodyAstLinter.RulePagedReadLoop,
		PageBodyAstLinter.RuleWidgetFilterPinnedRecord, PageBodyAstLinter.RuleGeneratedIdNotUnique,
		PageBodyAstLinter.RuleRequestWithoutSender, PageBodyAstLinter.RuleFieldChangeSavesRecord,
		PageBodyAstLinter.RuleRepeatedBlockInModule, CSharpSchemaLinter.RuleNetFrameworkApi,
		CSharpSchemaLinter.RuleSchemaPrefix, CSharpSchemaLinter.RuleInProcessCounter
	];

	// One finding as the corpus compares it; Data is the finding's `data` as sorted compact JSON, so a changed fact the
	// toolkit decides severity from shows up as a changed finding.
	private sealed record ExpectedFinding(string Rule, string File, int Line, string Section, string Data);

	private sealed record CorpusFinding(string Rule, string File, int Line, string Section, JsonElement? Data);

	// Prefix: the --prefix a C# fixture is linted with (ENG-108584).
	private sealed record CorpusCase(List<string> DocumentedRequests, List<CorpusFinding> Findings, string Prefix);

	private static string Canonical(JsonElement? data) =>
		data is {ValueKind: JsonValueKind.Object} value
			? JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(
				value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value), StringComparer.Ordinal))
			: null;

	private static JsonElement? Property(JsonElement finding, string name) =>
		finding.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value : null;

	private static readonly JsonSerializerOptions ReadOptions = new() {PropertyNameCaseInsensitive = true};

	private static IEnumerable<string> Cases() => MirroredRules;

	[Test]
	[Description("The corpus holds one fixture folder for every mirrored rule, and no folder for a rule that is not mirrored")]
	public void Corpus_ShouldCoverEveryMirroredRule() {
		// Arrange
		string[] folders = Directory.GetDirectories(CorpusRoot).Select(Path.GetFileName).ToArray();

		// Act
		string[] missing = MirroredRules.Except(folders).ToArray();
		string[] extra = folders.Except(MirroredRules).ToArray();

		// Assert
		missing.Should().BeEmpty(because: "every rule the toolkit gate mirrors needs a fixture that pins its findings");
		extra.Should().BeEmpty(because: "a fixture folder is named after the rule it pins");
	}

	[Test]
	[Description("lint-page lints a large page (hundreds of handlers, thousands of lines) uncapped in bounded time")]
	public void LintPage_ShouldLintLargePage_InBoundedTime() {
		// Arrange
		const int handlerCount = 400;
		System.Text.StringBuilder handlers = new();
		for (int i = 0; i < handlerCount; i++) {
			handlers.Append($"{{ request: \"usr.Request{i}\", handler: async (request, next) => {{\n")
				.Append("  await new Promise((resolve) => setTimeout(resolve, 100));\n")
				.Append($"  request.$context.Value{i} = {{ value: \"4f41bcc3-29ed-4bb8-b1a5-{i:D12}\" }};\n")
				.Append("  try { await request.$context.loadData(); } catch (error) { console.error(error); }\n")
				.Append("  return next?.handle(request);\n}},\n");
		}
		string body = "define(\"UsrLarge_FormPage\", [], function() { return {\n"
			+ "viewConfigDiff: [{ operation: \"insert\", name: \"Run\", values: { type: \"crt.Button\", clicked: { request: \"usr.Request0\" } } }],\n"
			+ "viewModelConfigDiff: [], modelConfigDiff: [],\nhandlers: [\n" + handlers + "],\nconverters: {}, validators: {} }; });";
		MockFileSystem fileSystem = new();
		fileSystem.AddFile("page.js", new MockFileData(body));
		ILogger logger = Substitute.For<ILogger>();
		string printed = null;
		logger.When(l => l.WriteLine(Arg.Any<string>())).Do(call => printed = call.Arg<string>());
		LintPageCommand command = new(new FileSystem(fileSystem), TestDocumentedRequests.Of("crt.HandleViewModelInitRequest"), logger);
		System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

		// Act
		int exitCode = command.Execute(new LintPageOptions {Page = "page.js"});
		watch.Stop();

		// Assert
		exitCode.Should().Be(0, because: "the large page is valid JavaScript");
		watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20),
			because: "the walks are bounded, so a page of this size lints in seconds, not minutes");
		using JsonDocument report = JsonDocument.Parse(printed);
		report.RootElement.GetProperty("findings").EnumerateArray()
			.Count(f => f.GetProperty("rule").GetString() == PageBodyAstLinter.RuleCatchLogOnly)
			.Should().Be(handlerCount, because: "lint-page is uncapped, so every handler's finding is printed");
	}

	[TestCaseSource(nameof(Cases))]
	[Description("lint-page prints exactly the findings the corpus pins for the rule's fixture, including the rule itself")]
	public void LintPage_ShouldPrintExactlyTheExpectedFindings(string rule) {
		// Arrange
		string folder = Path.Combine(CorpusRoot, rule);
		CorpusCase expected = JsonSerializer.Deserialize<CorpusCase>(
			File.ReadAllText(Path.Combine(folder, "expected.json")), ReadOptions);
		MockFileSystem fileSystem = new();
		LintPageOptions options = new() {Prefix = expected.Prefix};
		string[] schemas = Directory.GetFiles(folder, "*.cs").Select(Path.GetFileName).ToArray();
		foreach (string schema in schemas) {
			fileSystem.AddFile(schema, new MockFileData(File.ReadAllText(Path.Combine(folder, schema))));
		}
		options.Schemas = schemas;
		foreach (string file in new[] {"page.js", "module.js"}.Where(f => File.Exists(Path.Combine(folder, f)))) {
			fileSystem.AddFile(file, new MockFileData(File.ReadAllText(Path.Combine(folder, file))));
			if (file == "page.js") {
				options.Page = file;
			} else {
				options.Modules = [file];
			}
		}
		IDocumentedRequestCatalog catalog = expected.DocumentedRequests is null
			? TestDocumentedRequests.Unavailable()
			: TestDocumentedRequests.Of(expected.DocumentedRequests.ToArray());
		ILogger logger = Substitute.For<ILogger>();
		string printed = null;
		logger.When(l => l.WriteLine(Arg.Any<string>())).Do(call => printed = call.Arg<string>());
		LintPageCommand command = new(new FileSystem(fileSystem), catalog, logger);

		// Act
		int exitCode = command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the fixtures are valid JavaScript and C#");
		using JsonDocument report = JsonDocument.Parse(printed);
		ExpectedFinding[] actual = report.RootElement.GetProperty("findings").EnumerateArray()
			.Select(f => new ExpectedFinding(f.GetProperty("rule").GetString(), f.GetProperty("file").GetString(),
				f.GetProperty("line").GetInt32(), Property(f, "section")?.GetString(), Canonical(Property(f, "data"))))
			.ToArray();
		ExpectedFinding[] pinned = expected.Findings
			.Select(f => new ExpectedFinding(f.Rule, f.File, f.Line, f.Section, Canonical(f.Data)))
			.ToArray();
		actual.Should().BeEquivalentTo(pinned,
			because: $"the {rule} fixture pins every finding the toolkit gate also reports for it; "
				+ $"printed: {string.Join("; ", actual.Select(f => $"{f.Rule}@{f.File}:{f.Line} [{f.Section}] {f.Data}"))}");
		actual.Should().Contain(f => f.Rule == rule, because: "the fixture exists to make its own rule fire");
	}
}
