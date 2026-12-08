using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Lints the body of a C# source-code schema for the rules the CAADT migration toolkit holds server code to
/// (<c>engine/csharp.mjs</c>), with the toolkit's rule ids: <see cref="RuleNetFrameworkApi"/>,
/// <see cref="RuleSchemaPrefix"/> and <see cref="RuleInProcessCounter"/>. Every finding is a warning: clio detects, the
/// caller decides severity from the finding's data.
/// </summary>
/// <remarks>
/// A token pass, not a parser, so the shipped tool takes no Roslyn dependency: comments and string literals are blanked
/// out of the code the rules read, keeping every offset and line break, so a finding's line and column are the source's.
/// The rules that need the run's other schemas (<c>csharp-guid-literal</c>, <c>csharp-duplicate-listener</c>) stay in
/// the toolkit.
/// </remarks>
internal static class CSharpSchemaLinter {

	/// <summary>.NET Framework-only API, which does not compile on .NET 8.</summary>
	public const string RuleNetFrameworkApi = "csharp-netframework-api";

	/// <summary>The schema, or a type it declares at namespace level, without the project prefix.</summary>
	public const string RuleSchemaPrefix = "csharp-schema-prefix";

	/// <summary>A counter kept unique by an in-process guard, which is one per server on a web farm.</summary>
	public const string RuleInProcessCounter = "csharp-in-process-counter";

	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);

	private const RegexOptions Options = RegexOptions.CultureInvariant;

	private static Regex Re(string pattern) => new(pattern, Options, RegexTimeout);

	/// <summary>Lints one schema.</summary>
	/// <param name="schemaName">The schema's name; the prefix rule checks it too.</param>
	/// <param name="source">The schema's C# body; null or empty lints the name only.</param>
	/// <param name="prefix">The project's schema-name prefix; null or empty skips <see cref="RuleSchemaPrefix"/>.</param>
	/// <returns>The findings, all warnings, ordered by rule and then by position. The schema-name finding has line and
	/// column 0: it is about the name, not about a place in the body.</returns>
	public static IReadOnlyList<PageBodyLintFinding> Lint(string schemaName, string source, string prefix) {
		CSharpTokens tokens = CSharpTokens.Of(source);
		List<PageBodyLintFinding> findings = [];
		findings.AddRange(PrefixFindings(schemaName, tokens, prefix));
		findings.AddRange(FrameworkFindings(tokens));
		findings.AddRange(CounterFindings(tokens));
		return findings;
	}

	#region Tokens

	/// <summary>
	/// The source with comments and char literals blanked to spaces and every string literal to <c>""</c> plus spaces,
	/// line breaks kept: the same length as the source, so an offset into <see cref="Code"/> is an offset into it.
	/// </summary>
	internal sealed class CSharpTokens {

		private readonly int[] _lineStarts;

		private CSharpTokens(string code) {
			Code = code;
			List<int> starts = [0];
			for (int i = code.IndexOf('\n'); i != -1; i = code.IndexOf('\n', i + 1)) {
				starts.Add(i + 1);
			}
			_lineStarts = starts.ToArray();
		}

		/// <summary>The code the rules read.</summary>
		public string Code { get; }

		/// <summary>The 1-based line and column of <paramref name="index"/>.</summary>
		public (int Line, int Column) PositionOf(int index) {
			int line = Array.BinarySearch(_lineStarts, index);
			line = line >= 0 ? line : ~line - 1;
			return (line + 1, index - _lineStarts[line] + 1);
		}

		/// <summary>Splits <paramref name="source"/>: <c>//</c> and <c>/* */</c> comments, char literals, and regular,
		/// verbatim (<c>@"…"</c>), interpolated (<c>$"…"</c>, read as one string) and raw (<c>"""…"""</c>) strings.</summary>
		public static CSharpTokens Of(string source) {
			string s = source ?? string.Empty;
			StringBuilder code = new(s.Length);
			int i = 0;
			while (i < s.Length) {
				int blanked = BlankedEnd(s, i);
				int literalEnd = blanked == -1 ? StringLiteralEnd(s, i) : -1;
				if (blanked != -1) {
					Blank(code, s, i, blanked);
					i = blanked;
				} else if (literalEnd != -1) {
					code.Append("\"\"");
					Blank(code, s, i + 2, literalEnd);
					i = literalEnd;
				} else {
					code.Append(s[i]);
					i++;
				}
			}
			return new CSharpTokens(code.ToString());
		}

		private static void Blank(StringBuilder code, string s, int from, int to) {
			for (int k = from; k < to; k++) {
				code.Append(s[k] == '\n' ? '\n' : ' ');
			}
		}

		// The end of a comment or a char literal starting at `i`, or -1.
		private static int BlankedEnd(string s, int i) {
			if (string.CompareOrdinal(s, i, "//", 0, 2) == 0) {
				int end = s.IndexOf('\n', i);
				return end == -1 ? s.Length : end;
			}
			if (string.CompareOrdinal(s, i, "/*", 0, 2) == 0) {
				int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
				return end == -1 ? s.Length : end + 2;
			}
			if (s[i] == '\'') {
				int j = i + 1;
				while (j < s.Length && s[j] != '\'' && s[j] != '\n') {
					j += s[j] == '\\' ? 2 : 1;
				}
				return Math.Min(s.Length, j + 1);
			}
			return -1;
		}

		// The index past a string literal starting at `i` (at its `$`/`@` prefix or its quote), or -1.
		private static int StringLiteralEnd(string s, int i) {
			int quote = i;
			bool verbatim = false;
			while (quote - i < 2 && quote < s.Length && (s[quote] == '$' || s[quote] == '@')) {
				verbatim |= s[quote] == '@';
				quote++;
			}
			if (quote >= s.Length || s[quote] != '"') {
				return -1;
			}
			// `@"…"` right after a word character is not a literal's start.
			if (quote > i && s[i] == '@' && i > 0 && IsWordChar(s[i - 1])) {
				return -1;
			}
			// A raw string takes no `@`: `@""""` is a verbatim string holding one quote.
			if (!verbatim && string.CompareOrdinal(s, quote, "\"\"\"", 0, 3) == 0) {
				int end = s.IndexOf("\"\"\"", quote + 3, StringComparison.Ordinal);
				return end == -1 ? s.Length : end + 3;
			}
			return verbatim ? VerbatimEnd(s, quote + 1) : RegularEnd(s, quote + 1);
		}

		// A verbatim body: `""` is one quote, a backslash is text, a line break is part of the string.
		private static int VerbatimEnd(string s, int k) {
			while (k < s.Length) {
				if (s[k] == '"' && (k + 1 >= s.Length || s[k + 1] != '"')) {
					return k + 1;
				}
				k += s[k] == '"' ? 2 : 1;
			}
			return s.Length;
		}

		// A regular body: a backslash escapes the next character, and the line ends an unterminated string.
		private static int RegularEnd(string s, int k) {
			while (k < s.Length && s[k] != '"' && s[k] != '\n') {
				k += s[k] == '\\' ? 2 : 1;
			}
			return k < s.Length && s[k] == '"' ? k + 1 : Math.Min(k, s.Length);
		}

		private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
	}

	#endregion

	#region csharp-schema-prefix

	// A type declared outside another type: inside no braces but block-scoped namespaces' (nested ones too).
	private static readonly Regex TypeDeclaration =
		Re(@"\b(record\s+(?:struct|class)|class|interface|struct|enum|record)\s+([A-Za-z_]\w*)");

	private static readonly Regex NamespaceBlock = Re(@"\bnamespace\s+[\w.]+\s*\{");

	private static readonly Regex NonPublicLead = Re(@"\b(private|protected)\b");

	// A `class` or `struct` right after `:` or `,` is a generic constraint (`where T : class`).
	private static readonly Regex ConstraintLead = Re(@"[:,]\s*$");

	private static readonly Regex Whitespace = Re(@"\s+");

	private static IEnumerable<PageBodyLintFinding> PrefixFindings(string schemaName, CSharpTokens tokens, string prefix) {
		if (string.IsNullOrWhiteSpace(prefix)) {
			yield break;
		}
		prefix = prefix.Trim();
		if (!HasPrefix(schemaName, prefix)) {
			yield return new PageBodyLintFinding(RuleSchemaPrefix, LintSeverity.Warning, 0, 0,
				$"schema `{schemaName}` has no `{prefix}` prefix — an unprefixed schema collides with a product or "
				+ "customer schema of the same name, and Creatio refuses it on an environment with this prefix",
				new Dictionary<string, object> {["kind"] = "schema", ["name"] = schemaName, ["prefix"] = prefix});
		}
		foreach ((string kind, string name, int at) in DeclaredTypes(tokens.Code)) {
			if (HasPrefix(name, prefix) || (kind == "interface" && name.Length > 1 && name[0] == 'I'
					&& char.IsUpper(name[1]) && HasPrefix(name[1..], prefix))) {
				continue;
			}
			(int line, int column) = tokens.PositionOf(at);
			yield return new PageBodyLintFinding(RuleSchemaPrefix, LintSeverity.Warning, line, column,
				$"{kind} `{name}` has no `{prefix}` prefix — an unprefixed type in `Terrasoft.Configuration` collides with "
				+ "a product or customer type of the same name and breaks the compilation of the whole configuration",
				new Dictionary<string, object> {["kind"] = kind, ["name"] = name, ["prefix"] = prefix});
		}
	}

	/// <summary>
	/// True when <paramref name="name"/> starts with <paramref name="prefix"/> (case-insensitively) and goes on with a
	/// capital, a digit or <c>_</c>: <c>DwOrder</c> carries <c>dw</c>, <c>Dwelling</c> does not.
	/// </summary>
	internal static bool HasPrefix(string name, string prefix) {
		if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(name) || name.Length <= prefix.Length) {
			return false;
		}
		char next = name[prefix.Length];
		return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
			&& ((next >= 'A' && next <= 'Z') || char.IsDigit(next) || next == '_');
	}

	// The types declared at namespace level, public or internal, as (kind, name, offset).
	private static IEnumerable<(string Kind, string Name, int At)> DeclaredTypes(string code) {
		BraceDepth braces = new(code, NamespaceBlock.Matches(code).Select(m => m.Index + m.Length - 1).ToHashSet());
		foreach (Match m in TypeDeclaration.Matches(code)) {
			braces.AdvanceTo(m.Index);
			if (braces.InsideType || !IsPublicDeclaration(code, m.Index)) {
				continue;
			}
			yield return (Whitespace.Replace(m.Groups[1].Value, " "), m.Groups[2].Value, m.Index);
		}
	}

	// Whether the declaration at `at` is public: no non-public modifier of its own and not a generic constraint.
	private static bool IsPublicDeclaration(string code, int at) {
		// The modifiers of this declaration only: the text after the last statement or block boundary on its line, so a
		// `private` member earlier on a one-line body does not hide a public type after it.
		int lineStart = code.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
		int boundary = code.LastIndexOfAny([';', '{', '}'], Math.Max(0, at - 1), at - lineStart);
		string lead = code[Math.Max(lineStart, boundary + 1)..at];
		string before = code[Math.Max(0, at - 40)..at];
		return !NonPublicLead.IsMatch(lead) && !ConstraintLead.IsMatch(before);
	}

	// Walks the code forward and tracks the brace depth and how many of the open blocks are namespaces, so a declaration
	// nested in a type (depth above the namespace count) is told apart from one at namespace level.
	private sealed class BraceDepth(string code, HashSet<int> namespaceBraces) {
		private readonly Stack<int> _namespaces = new();
		private int _depth;
		private int _at;

		public bool InsideType => _depth > _namespaces.Count;

		public void AdvanceTo(int index) {
			for (; _at < index; _at++) {
				if (code[_at] == '{') {
					Open();
				} else if (code[_at] == '}') {
					Close();
				}
			}
		}

		private void Open() {
			_depth++;
			if (namespaceBraces.Contains(_at)) {
				_namespaces.Push(_depth);
			}
		}

		private void Close() {
			_depth--;
			if (_namespaces.Count > 0 && _namespaces.Peek() > _depth) {
				_namespaces.Pop();
			}
		}
	}

	#endregion

	#region csharp-netframework-api

	private static readonly (Regex Pattern, string Api)[] FrameworkOnly = [
		(Re(@"\busing\s+(?:static\s+)?(?:\w+\s*=\s*)?System\.Web(?!\.Http\.Abstractions\b)(?:\.[\w.]+)?\s*;"), "System.Web"),
		(Re(@"\bSystem\.Web\.(?!Http\.Abstractions\b)\w+"), "System.Web"),
		(Re(@"\bHttpContext\.Current\b"), "HttpContext.Current"),
		(Re(@"\bHttpRuntime\.\w+"), "HttpRuntime"),
		(Re(@"\bSystem\.Runtime\.Remoting\b"), "System.Runtime.Remoting"),
		(Re(@"\bSystem\.EnterpriseServices\b"), "System.EnterpriseServices"),
		(Re(@"\bAppDomain\.CreateDomain\b"), "AppDomain.CreateDomain")
	];

	// One finding per line: `using System.Web.Mvc;` matches both System.Web patterns.
	private static IEnumerable<PageBodyLintFinding> FrameworkFindings(CSharpTokens tokens) {
		SortedDictionary<int, (int Column, string Api)> byLine = new();
		foreach ((Regex pattern, string api) in FrameworkOnly) {
			foreach (Match m in pattern.Matches(tokens.Code)) {
				(int line, int column) = tokens.PositionOf(m.Index);
				if (!byLine.TryGetValue(line, out (int Column, string Api) found) || column < found.Column) {
					byLine[line] = (column, api);
				}
			}
		}
		return byLine.Select(entry => new PageBodyLintFinding(RuleNetFrameworkApi, LintSeverity.Warning, entry.Key,
			entry.Value.Column,
			$"`{entry.Value.Api}` compiles on .NET Framework only, and Creatio also runs on .NET 8 — use "
			+ "`Terrasoft.Web.Http.Abstractions` (`HttpContextAccessor.GetInstance()`) or the `UserConnection`",
			new Dictionary<string, object> {["api"] = entry.Value.Api}));
	}

	#endregion

	#region csharp-in-process-counter

	// `SysSettings.SetValue`, also through an alias such as `CoreSysSettings`.
	private static readonly Regex SettingWrite = Re(@"SysSettings\.(?:SetValue|SetDefValue)\b");

	private static readonly Regex StaticNumber = Re(@"\bstatic\s+(?:volatile\s+)?(?:int|long|uint|ulong)\s+([A-Za-z_]\w*)");

	// A name incremented in place: `x++`, `x += …`, `++x`, or `Interlocked.Increment/Decrement/Add(ref x …)`. Only those
	// Interlocked calls count: a flag set with `Interlocked.Exchange(ref x, 1)` or read with `Volatile.Read(ref x)` is not a
	// counter. The toolkit's csharp.mjs takes any `ref x` (a false positive there, ENG-108584 review).
	private static readonly Regex Incremented = Re(
		@"\b([A-Za-z_]\w*)(?:\+\+|\s*\+=)|\+\+\s*([A-Za-z_]\w*)|\bInterlocked\.(?:Increment|Decrement|Add)\s*\(\s*ref\s+([A-Za-z_]\w*)");

	private static readonly Regex CounterStep = Re(@"\+\+|\+=|\+\s*\d|Interlocked\.(?:Increment|Add)\b");

	private static readonly Regex ForHeader = Re(@"\bfor\s*\([^)]*\)");

	private static readonly Regex LockStatement = Re(@"\block\s*\(");

	private static readonly Regex MonitorEnter = Re(@"\bMonitor\.(?:Enter|TryEnter)\b");

	private static readonly Regex Synchronized = Re(@"MethodImplOptions\.Synchronized");

	// The guards whose code is the `{ … }` block after them.
	private static readonly (Regex Pattern, string How)[] BlockGuards =
		[(LockStatement, "lock"), (Synchronized, "MethodImplOptions.Synchronized")];

	private static readonly Regex MethodHeader = Re(@"\b([A-Za-z_]\w*)\s*\([^;{}()]*(?:\([^;{}()]*\)[^;{}()]*)*\)\s*\{");

	private static readonly Regex Call = Re(@"\b([A-Za-z_]\w*)\s*\(");

	private static readonly HashSet<string> NotMethods = new(StringComparer.Ordinal) {
		"if", "for", "foreach", "while", "switch", "catch", "using", "lock", "fixed", "return", "new", "when", "nameof",
		"typeof"
	};

	private const string SafeForm = "on a web farm each server has its own, so two nodes can hand out the same number; "
		+ "use a database sequence (`SequenceMap`) or an atomic database update, or record a decision";

	private sealed record Guard(int Start, int End, string How);

	private sealed record CodeRange(int Start, int End);

	// At most one finding per schema, the strongest: a guarded setting write that steps a number, a static numeric field
	// incremented, then the two advisory shapes (a guarded write of no number; a guard and a write that never meet).
	private static IEnumerable<PageBodyLintFinding> CounterFindings(CSharpTokens tokens) {
		string code = tokens.Code;
		int[] writes = SettingWrite.Matches(code).Select(m => m.Index).ToArray();
		IReadOnlyList<Guard> guards = GuardedRanges(code);
		// The method bodies are only needed to follow a guard to a setting write; most schemas have neither.
		List<(Guard Guard, List<CodeRange> Ranges)> writing = [];
		if (guards.Count > 0 && writes.Length > 0) {
			Dictionary<string, CodeRange> methods = MethodBodies(code);
			writing = guards
				.Select(g => (Guard: g, Ranges: CoveredRanges(code, g, methods)))
				.Where(g => g.Ranges.Any(r => writes.Any(at => at > r.Start && at < r.End)))
				.ToList();
		}
		(Guard Guard, List<CodeRange> Ranges) stepping = writing.FirstOrDefault(g => StepsNumber(code, g.Ranges));
		if (stepping.Guard is not null) {
			return [CounterFinding(tokens, stepping.Guard.Start,
				$"keeps the counter in a system setting unique with `{stepping.Guard.How}` inside one process — {SafeForm}",
				advisory: false, stepping.Guard.How, field: null)];
		}
		Match field = StaticCounter(code);
		if (field is not null) {
			return [CounterFinding(tokens, field.Index,
				$"keeps the static field `{field.Groups[1].Value}` as a counter inside one process — {SafeForm}",
				advisory: false, "static field", field.Groups[1].Value)];
		}
		if (writing.Count > 0) {
			Guard guard = writing[0].Guard;
			return [CounterFinding(tokens, guard.Start,
				$"`{guard.How}` guards a system-setting write, but no number is stepped there — check the setting is not a "
				+ "counter kept unique by it", advisory: true, guard.How, field: null)];
		}
		if (guards.Count > 0 && writes.Length > 0) {
			return [CounterFinding(tokens, guards[0].Start,
				$"`{guards[0].How}` and a system-setting write are in this schema but the write is outside the guarded "
				+ "code — check the setting is not a counter kept unique by it", advisory: true, guards[0].How, field: null)];
		}
		return [];
	}

	private static PageBodyLintFinding CounterFinding(CSharpTokens tokens, int at, string message, bool advisory,
		string guard, string field) {
		(int line, int column) = tokens.PositionOf(at);
		Dictionary<string, object> data = new() {["advisory"] = advisory, ["guard"] = guard};
		if (field is not null) {
			data["field"] = field;
		}
		return new PageBodyLintFinding(RuleInProcessCounter, LintSeverity.Warning, line, column, message, data);
	}

	// The first static numeric field that is incremented somewhere in the schema.
	private static Match StaticCounter(string code) {
		MatchCollection fields = StaticNumber.Matches(code);
		if (fields.Count == 0) {
			return null;
		}
		HashSet<string> incremented = Incremented.Matches(code)
			.Select(IncrementedName)
			.ToHashSet(StringComparer.Ordinal);
		return fields.FirstOrDefault(m => incremented.Contains(m.Groups[1].Value));
	}

	// The name an `Incremented` match steps: whichever of its three alternatives matched.
	private static string IncrementedName(Match m) =>
		new[] {m.Groups[1], m.Groups[2], m.Groups[3]}.First(g => g.Success).Value;

	// A step outside a `for (…)` header, which steps a loop variable, not a counter.
	private static bool StepsNumber(string code, IEnumerable<CodeRange> ranges) =>
		ranges.Any(r => {
			List<Match> forHeaders = MatchesIn(ForHeader, code, r).ToList();
			return MatchesIn(CounterStep, code, r)
				.Any(step => !forHeaders.Any(h => step.Index >= h.Index && step.Index < h.Index + h.Length));
		});

	// The matches of `pattern` inside `range`, without copying it out of `code`.
	private static IEnumerable<Match> MatchesIn(Regex pattern, string code, CodeRange range) {
		for (Match m = pattern.Match(code, range.Start, range.End - range.Start); m.Success; m = m.NextMatch()) {
			yield return m;
		}
	}

	// The code each in-process guard covers: a `lock (…) { … }` block, `Monitor.Enter` up to `Monitor.Exit`, a method
	// marked `MethodImplOptions.Synchronized`.
	private static IReadOnlyList<Guard> GuardedRanges(string code) {
		List<Guard> guards = [];
		foreach ((Regex pattern, string how) in BlockGuards) {
			IEnumerable<(int Start, int Open)> blocks = pattern.Matches(code)
				.Select(m => (m.Index, code.IndexOf('{', m.Index)))
				.Where(block => block.Item2 != -1);
			foreach ((int start, int open) in blocks) {
				guards.Add(new Guard(start, BlockEnd(code, open), how));
			}
		}
		foreach (int start in MonitorEnter.Matches(code).Select(m => m.Index)) {
			int exit = code.IndexOf("Monitor.Exit", start, StringComparison.Ordinal);
			guards.Add(new Guard(start, exit == -1 ? code.Length : exit, "Monitor.Enter"));
		}
		return guards.OrderBy(g => g.Start).ToList();
	}

	// The schema's own method bodies by name: `Name(…) {` that is not a statement keyword (`if (…) {`).
	private static Dictionary<string, CodeRange> MethodBodies(string code) {
		Dictionary<string, CodeRange> bodies = new(StringComparer.Ordinal);
		foreach (Match m in MethodHeader.Matches(code)) {
			string name = m.Groups[1].Value;
			if (NotMethods.Contains(name) || bodies.ContainsKey(name)) {
				continue;
			}
			int open = m.Index + m.Length - 1;
			bodies[name] = new CodeRange(open, BlockEnd(code, open));
		}
		return bodies;
	}

	// A guard's own range and, transitively, the bodies of the schema's methods called inside it.
	private static List<CodeRange> CoveredRanges(string code, Guard guard, Dictionary<string, CodeRange> methods) {
		List<CodeRange> ranges = [new CodeRange(guard.Start, guard.End)];
		HashSet<string> seen = new(StringComparer.Ordinal);
		for (int i = 0; i < ranges.Count; i++) {
			foreach (string called in MatchesIn(Call, code, ranges[i]).Select(m => m.Groups[1].Value)) {
				if (methods.TryGetValue(called, out CodeRange body) && seen.Add(called)) {
					ranges.Add(body);
				}
			}
		}
		return ranges;
	}

	// The index of the `}` that closes the block opened at `open`, or the end of the code.
	private static int BlockEnd(string code, int open) {
		int depth = 0;
		for (int i = open; i < code.Length; i++) {
			depth += code[i] switch {
				'{' => 1,
				'}' => -1,
				_ => 0
			};
			if (depth == 0) {
				return i;
			}
		}
		return code.Length;
	}

	#endregion
}
