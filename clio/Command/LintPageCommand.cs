using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Acornima.Ast;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>
/// Options for the <c>lint-page</c> command.
/// </summary>
[Verb("lint-page",
	HelpText = "Lint a Freedom UI page body, its client modules and C# source-code schemas offline and print every finding as JSON")]
public sealed class LintPageOptions {

	/// <summary>Gets or sets the path of the page body file (the <c>body.js</c> get-page writes).</summary>
	[Option("page", Required = false, HelpText = "Path of the page body file, for example the body.js get-page writes")]
	public string Page { get; set; }

	/// <summary>
	/// Gets or sets the paths of client module files: <c>--module a.js --module b.js</c>, or <c>--module a.js b.js</c>.
	/// </summary>
	[Option("module", Required = false,
		HelpText = "Path of a client module file (define(\"Name\", [deps], function (...) { ... })); repeat it for several: --module a.js --module b.js")]
	public IEnumerable<string> Modules { get; set; }

	/// <summary>
	/// Gets or sets the platform version whose request registry lists the documented requests; latest when omitted.
	/// </summary>
	[Option("platform-version", Required = false,
		HelpText = "Platform version (for example 8.3.1) whose request registry lists the documented requests; latest when omitted")]
	public string PlatformVersion { get; set; }

	/// <summary>Gets or sets the entity the page opens records of, when the page body does not name it.</summary>
	[Option("entity", Required = false,
		HelpText = "Entity the page opens records of; read from the page's primary data source when omitted")]
	public string Entity { get; set; }

	/// <summary>Gets or sets whether the page is a list page, which opens no record.</summary>
	[Option("list-page", Required = false, Default = false,
		HelpText = "The page is a list page: it opens no record, so a widget filtered to a record of its object is no pin")]
	public bool ListPage { get; set; }

	/// <summary>
	/// Gets or sets the paths of C# source-code schema files: <c>--schema A.cs --schema B.cs</c>, or
	/// <c>--schema A.cs B.cs</c>. The schema name is the file name without its extension.
	/// </summary>
	[Option("schema", Required = false,
		HelpText = "Path of a C# source-code schema file, named after the schema (UsrOrderService.cs); repeat it for several: --schema A.cs --schema B.cs")]
	public IEnumerable<string> Schemas { get; set; }

	/// <summary>Gets or sets the project's schema-name prefix the C# schemas must carry; the prefix rule is skipped when omitted.</summary>
	[Option("prefix", Required = false,
		HelpText = "Schema-name prefix (the environment's SchemaNamePrefix, for example Usr) the C# schemas and their types must carry; csharp-schema-prefix is skipped when omitted")]
	public string Prefix { get; set; }
}

/// <summary>One finding of <c>lint-page</c>.</summary>
/// <param name="File">The file the finding is in, as it was passed.</param>
/// <param name="Rule">The stable rule id.</param>
/// <param name="Severity"><c>warning</c> or <c>error</c>.</param>
/// <param name="Section">The page section the line is in (<c>handlers</c>, <c>viewConfigDiff</c>, ...), <c>module</c> for a
/// module file, <c>schema</c> for a C# schema file, or null when the line is outside every section.</param>
/// <param name="Line">1-based line.</param>
/// <param name="Column">1-based column.</param>
/// <param name="Message">What is wrong and what to do.</param>
/// <param name="Data">The facts a caller decides severity from; null when the rule records none.</param>
public sealed record LintPageFinding(
	[property: JsonPropertyName("file")] string File,
	[property: JsonPropertyName("rule")] string Rule,
	[property: JsonPropertyName("severity")] string Severity,
	[property: JsonPropertyName("section")] string Section,
	[property: JsonPropertyName("line")] int Line,
	[property: JsonPropertyName("column")] int Column,
	[property: JsonPropertyName("message")] string Message,
	[property: JsonPropertyName("data")] IReadOnlyDictionary<string, object> Data);

/// <summary>A rule <c>lint-page</c> could not run, and why.</summary>
/// <param name="Rule">The rule id.</param>
/// <param name="Reason">Why it did not run.</param>
public sealed record LintPageSkippedRule(
	[property: JsonPropertyName("rule")] string Rule,
	[property: JsonPropertyName("reason")] string Reason);

/// <summary>The JSON document <c>lint-page</c> prints.</summary>
/// <param name="Findings">Every finding, uncapped, page first and then the modules in the order given.</param>
/// <param name="Skipped">The rules that did not run.</param>
public sealed record LintPageReport(
	[property: JsonPropertyName("findings")] IReadOnlyList<LintPageFinding> Findings,
	[property: JsonPropertyName("skipped")] IReadOnlyList<LintPageSkippedRule> Skipped);

/// <summary>
/// Lints a page body and its client modules with the same linter as <c>validate-page</c> and the save warnings, and C#
/// source-code schemas with the same linter as <c>create-schema</c> / <c>update-schema</c>, with no Creatio environment and
/// no finding caps, and prints the findings as JSON with their stable rule ids.
/// </summary>
public sealed class LintPageCommand(IFileSystem fileSystem, IDocumentedRequestCatalog documentedRequests, ILogger logger)
	: Command<LintPageOptions> {

	/// <summary>The rule id of a file that is not valid JavaScript: one error finding at the parser's location.</summary>
	public const string RuleSyntaxError = "syntax-error";

	// Named float literals let a non-finite number in a finding's data print as "Infinity" instead of throwing and
	// losing the whole report; no rule puts one there today.
	private static readonly JsonSerializerOptions JsonOptions = new() {
		NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <inheritdoc />
	public override int Execute(LintPageOptions options) {
		List<string> modulePaths = Paths(options.Modules);
		List<string> schemaPaths = Paths(options.Schemas);
		bool hasPage = !string.IsNullOrWhiteSpace(options.Page);
		if (!hasPage && modulePaths.Count == 0 && schemaPaths.Count == 0) {
			logger.WriteError("lint-page needs a file: pass --page <body.js>, --module <module.js>, --schema <Schema.cs>, or several.");
			return 1;
		}
		List<LintPageFinding> findings = new();
		List<LintPageSkippedRule> skipped = new();
		if (hasPage || modulePaths.Count > 0) {
			if (!LintJavaScript(options, modulePaths, findings, skipped)) {
				return 1;
			}
		}
		if (schemaPaths.Count > 0 && !LintSchemas(schemaPaths, options.Prefix, findings, skipped)) {
			return 1;
		}
		// Undecorated, so stdout is the JSON document and nothing else.
		logger.WriteLine(JsonSerializer.Serialize(new LintPageReport(findings, skipped), JsonOptions));
		return 0;
	}

	private static List<string> Paths(IEnumerable<string> paths) =>
		paths?.Where(path => !string.IsNullOrWhiteSpace(path)).ToList() ?? [];

	// The C# schemas, each named after its file; false when one cannot be read. No prefix skips the prefix rule, and the
	// report says so, because a report without it would read as "every name carries the prefix".
	private bool LintSchemas(List<string> paths, string prefix, List<LintPageFinding> findings,
		List<LintPageSkippedRule> skipped) {
		string trimmedPrefix = prefix?.Trim();
		foreach (string path in paths) {
			if (!TryReadText(path, out string source)) {
				return false;
			}
			string schemaName = System.IO.Path.GetFileNameWithoutExtension(path);
			findings.AddRange(CSharpSchemaLinter.Lint(schemaName, source, trimmedPrefix)
				.Select(f => ToFinding(path, "schema", f)));
		}
		if (string.IsNullOrEmpty(trimmedPrefix)) {
			skipped.Add(new LintPageSkippedRule(CSharpSchemaLinter.RuleSchemaPrefix,
				"no --prefix given: pass the environment's SchemaNamePrefix to check the schema and type names"));
		}
		return true;
	}

	// The page and its modules; false when a file cannot be read.
	private bool LintJavaScript(LintPageOptions options, List<string> modulePaths, List<LintPageFinding> findings,
		List<LintPageSkippedRule> skipped) {
		// A file that is not valid JavaScript is a finding of its own; the other files are still linted.
		List<(string Path, Script Ast)> modules = new();
		foreach (string path in modulePaths) {
			if (!TryRead(path, findings, out Script module)) {
				return false;
			}
			if (module is not null) {
				modules.Add((path, module));
			}
		}
		Script page = null;
		if (!string.IsNullOrWhiteSpace(options.Page) && !TryRead(options.Page, findings, out page)) {
			return false;
		}
		DocumentedRequestList documented = documentedRequests.LoadCachedAsync(options.PlatformVersion).GetAwaiter().GetResult();
		PageLintOptions lintOptions = new() {
			Uncapped = true,
			DocumentedRequests = documented.Names,
			PageEntity = options.Entity,
			ListPage = options.ListPage,
			Modules = ModulesByName(modules)
		};
		if (page is not null) {
			findings.AddRange(LintAsPage(options.Page, page, lintOptions));
		}
		foreach ((string path, Script module) in modules) {
			// A file passed as a module whose factory returns page sections is a page, and is linted as one.
			findings.AddRange(PageBodyAstLinter.TryLintClientModule(module, lintOptions, out IReadOnlyList<PageBodyLintFinding> found)
				? found.Select(f => ToFinding(path, "module", f))
				: LintAsPage(path, module, lintOptions));
		}
		if (documented.Names is null) {
			skipped.Add(new LintPageSkippedRule(PageBodyAstLinter.RuleUndocumentedPlatformApi, documented.SkipReason));
		}
		return true;
	}

	// False when the file is missing or cannot be read: the run fails, because a report without it would miss its
	// findings silently. A file that is read but does not parse gives a `syntax-error` finding and a null AST.
	private bool TryRead(string path, List<LintPageFinding> findings, out Script ast) {
		ast = null;
		if (!TryReadText(path, out string body)) {
			return false;
		}
		PageBodySyntaxValidationResult parsed = PageBodySyntaxValidator.ValidateAndParse(body, out ast);
		if (!parsed.IsValid) {
			ast = null;
			findings.Add(new LintPageFinding(path, RuleSyntaxError, "error", null, parsed.Line, parsed.Column,
				$"Not valid JavaScript: {parsed.Message}. No other rule ran on this file; fix the syntax and lint it again.",
				new Dictionary<string, object> {["parserMessage"] = parsed.Message}));
		}
		return true;
	}

	// False, with the reason logged, when the file is missing or cannot be read.
	private bool TryReadText(string path, out string body) {
		body = null;
		try {
			if (!fileSystem.ExistsFile(path)) {
				logger.WriteError($"lint-page: file not found: {path}");
				return false;
			}
			body = fileSystem.ReadAllText(path);
		} catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
				or ArgumentException or NotSupportedException) {
			logger.WriteError($"lint-page: cannot read {path}: {exception.Message}");
			return false;
		}
		return true;
	}

	// The modules by their define name, for field-change-saves-record to follow a page's calls into them.
	private static Dictionary<string, Script> ModulesByName(IEnumerable<(string Path, Script Ast)> modules) {
		Dictionary<string, Script> byName = new(StringComparer.Ordinal);
		foreach ((string _, Script module) in modules) {
			if (PageBodyAstLinter.TryReadDefine(module, out string name, out _, out _) && !string.IsNullOrEmpty(name)) {
				byName.TryAdd(name, module);
			}
		}
		return byName;
	}

	private static IEnumerable<LintPageFinding> LintAsPage(string path, Script page, PageLintOptions lintOptions) {
		IReadOnlyList<(string Section, (int Line, int Column) Start, (int Line, int Column) End)> sections =
			PageBodyAstLinter.SectionRanges(page);
		return PageBodyAstLinter.Lint(page, lintOptions)
			.Select(f => ToFinding(path, SectionOf(sections, (f.Line, f.Column)), f));
	}

	private static string SectionOf(IReadOnlyList<(string Section, (int Line, int Column) Start, (int Line, int Column) End)> sections,
		(int Line, int Column) at) =>
		sections.FirstOrDefault(s => Compare(s.Start, at) <= 0 && Compare(at, s.End) <= 0).Section;

	private static int Compare((int Line, int Column) a, (int Line, int Column) b) =>
		a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

	private static LintPageFinding ToFinding(string file, string section, PageBodyLintFinding finding) =>
		new(file, finding.Rule, finding.Severity == LintSeverity.Error ? "error" : "warning", section, finding.Line,
			finding.Column, finding.Message, finding.Data);
}
