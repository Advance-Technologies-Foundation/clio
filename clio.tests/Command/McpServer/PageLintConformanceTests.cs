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
/// one side shows up here as a changed finding list, not as a silent disagreement with the toolkit.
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
		PageBodyAstLinter.RuleRepeatedBlockInModule
	];

	private sealed record ExpectedFinding(string Rule, string File, int Line);

	private sealed record CorpusCase(List<string> DocumentedRequests, List<ExpectedFinding> Findings);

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

	[TestCaseSource(nameof(Cases))]
	[Description("lint-page prints exactly the findings the corpus pins for the rule's fixture, including the rule itself")]
	public void LintPage_ShouldPrintExactlyTheExpectedFindings(string rule) {
		// Arrange
		string folder = Path.Combine(CorpusRoot, rule);
		CorpusCase expected = JsonSerializer.Deserialize<CorpusCase>(
			File.ReadAllText(Path.Combine(folder, "expected.json")), ReadOptions);
		MockFileSystem fileSystem = new();
		LintPageOptions options = new();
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
		exitCode.Should().Be(0, because: "the fixtures are valid JavaScript");
		using JsonDocument report = JsonDocument.Parse(printed);
		ExpectedFinding[] actual = report.RootElement.GetProperty("findings").EnumerateArray()
			.Select(f => new ExpectedFinding(f.GetProperty("rule").GetString(), f.GetProperty("file").GetString(),
				f.GetProperty("line").GetInt32()))
			.ToArray();
		actual.Should().BeEquivalentTo(expected.Findings,
			because: $"the {rule} fixture pins every finding the toolkit gate also reports for it; "
				+ $"printed: {string.Join("; ", actual.Select(f => $"{f.Rule}@{f.File}:{f.Line}"))}");
		actual.Should().Contain(f => f.Rule == rule, because: "the fixture exists to make its own rule fire");
	}
}
