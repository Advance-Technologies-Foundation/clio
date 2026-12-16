using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Code-quality rules of the page-body lint pass. They read the page-schema sections (<c>handlers</c>,
/// <c>converters</c>, <c>validators</c>) of the object the page factory returns, and - through
/// <see cref="TryLintClientModule"/> - a client module's body, where a page's logic lives (validate-page lints one module
/// body per call; the toolkit gate follows a page's imports to every module). Every one of them is a
/// <see cref="LintSeverity.Warning"/>: the page works, it is just hard to maintain.
///
/// The rule ids and thresholds are shared with the Classic-to-Freedom migration engine of the CAADT toolkit,
/// which applies the same rules as a blocking gate on the pages it builds. A rule changed here is changed
/// there too, or the save-time warning and the migration gate start to disagree.
/// </summary>
internal static partial class PageBodyAstLinter {

	#region Rule identifiers and thresholds

	internal const string RuleFunctionTooLong = "function-too-long";
	internal const string RuleHandlerTooManyNestedFunctions = "handler-too-many-nested-functions";
	internal const string RuleDuplicateFunctionInPage = "duplicate-function-in-page";
	internal const string RuleCatchLogOnly = "catch-log-only";
	internal const string RuleCatchDiscardsError = "catch-discards-error";
	internal const string RuleDesignerReadonlyBinding = "designer-readonly-binding";
	internal const string RuleRightsReadNotBatched = "rights-read-not-batched";
	internal const string RuleNumericComparisonType = "numeric-comparison-type";
	internal const string RuleSequentialIndependentAwaits = "sequential-independent-awaits";
	internal const string RuleGuidLiteralDataReference = "guid-literal-data-reference";
	internal const string RuleHandlerWithoutNext = "handler-without-next";
	internal const string RuleClassicApiInFreedomCode = "classic-api-in-freedom-code";

	/// <summary>A function in a section longer than this many lines is reported.</summary>
	internal const int MaxFunctionLines = 60;

	/// <summary>A handler declaring more named functions than this inside its body is reported.</summary>
	internal const int MaxNestedFunctionsPerHandler = 3;

	/// <summary>
	/// A block running more awaited model loads than this one after another, none using another's result, is
	/// reported.
	/// </summary>
	internal const int MaxSequentialIndependentAwaits = 2;

	// A named helper smaller than this many AST nodes (`v => v`) is not worth moving to a module, so two copies
	// of it are not reported.
	private const int MinDuplicateFunctionNodes = 8;

	private const string ModuleHelperAdvice =
		"Move shared helpers to a client module declared in SCHEMA_DEPS (MCP guide: shared-client-logic).";

	#endregion

	#region Entry point

	private static void CheckCodeQuality(HashSet<Node> sections, PageLintOptions options, LintFindingBudget budget) {
		Dictionary<string, List<NamedFunction>> helpersByShape = new(StringComparer.Ordinal);
		foreach (Property section in sections.OfType<Property>()) {
			Dictionary<string, NumericBinding> numericNames = NumericBindings(section.Value);
			CheckSectionNode(section.Value, new QualityScope(IsElementId: false, InModule: false, InConstantData: false,
				NumericNames: numericNames), depth: 0, budget);
			CheckRightsReads(section.Value, budget);
			CheckRuntimeCode(section.Value, numericNames, options, budget);
			if (TryGetStaticPropertyName(section) == "handlers" && section.Value is ArrayExpression handlers) {
				foreach (Node entry in handlers.Elements) {
					if (entry is ObjectExpression handlerEntry && TryGetHandlerFunction(handlerEntry, out IFunction handler)) {
						CheckHandler(handler, helpersByShape, budget);
						CheckHandlerCallsNext(handler, RequestOf(handlerEntry), budget);
					}
				}
			}
		}
		ReportDuplicateHelpers(helpersByShape, budget);
	}

	/// <summary>
	/// Lints a client module (<c>define("Name", [deps], function(...) { ... })</c>) with the code-quality rules that
	/// apply outside a page section: function length, log-only catch blocks, bare numeric comparison types and
	/// sequential independent loads, and record ids. A record id held by a `const` whose value is data (a literal, an
	/// object or array literal, or <c>Object.freeze(...)</c> of one) is not reported: that is the named constant the
	/// rule asks for. Returns false, with no findings, when the script is not a client module, so the caller can lint it
	/// as a page instead.
	/// </summary>
	public static bool TryLintClientModule(Script ast, out IReadOnlyList<PageBodyLintFinding> findings) =>
		TryLintClientModule(ast, PageLintOptions.Default, out findings);

	/// <summary><see cref="TryLintClientModule(Script, out IReadOnlyList{PageBodyLintFinding})"/> with options.</summary>
	public static bool TryLintClientModule(Script ast, PageLintOptions options,
		out IReadOnlyList<PageBodyLintFinding> findings) {
		if (ast is null || FindModuleFactory(ast) is not { } factory) {
			findings = [];
			return false;
		}
		findings = LintModuleFactory(factory, options ?? PageLintOptions.Default);
		return true;
	}

	/// <summary>
	/// <see cref="TryLintClientModule"/> for a body as text. False, with no findings, when the body carries page-schema
	/// markers (a page), has no <c>define</c>, does not parse, or is not a client module. validate-page and
	/// update-client-unit-schema both decide through it, so they agree on what a client module is.
	/// </summary>
	public static bool TryLintClientModuleBody(string body, out IReadOnlyList<PageBodyLintFinding> findings) =>
		TryLintClientModuleBody(body, PageLintOptions.Default, out findings);

	/// <summary>
	/// <see cref="TryLintClientModuleBody(string, out IReadOnlyList{PageBodyLintFinding})"/> with options.
	/// </summary>
	public static bool TryLintClientModuleBody(string body, PageLintOptions options,
		out IReadOnlyList<PageBodyLintFinding> findings) {
		findings = [];
		return IsClientModuleBody(body)
			&& PageBodySyntaxValidator.ValidateAndParse(body, out Script ast).IsValid
			&& TryLintClientModule(ast, options, out findings);
	}

	/// <summary>
	/// True when the text reads as a client module rather than a page: it calls <c>define</c> and carries no
	/// page-schema markers. A page that lost its markers is still told apart after parsing (<see cref="FindModuleFactory"/>).
	/// </summary>
	private static bool IsClientModuleBody(string body) =>
		!string.IsNullOrEmpty(body)
		&& !body.Contains("/**SCHEMA_", StringComparison.Ordinal)
		&& body.Contains(DefineGlobalName, StringComparison.Ordinal);

	private static IReadOnlyList<PageBodyLintFinding> LintModuleFactory(IFunction factory, PageLintOptions options) {
		LintFindingBudget budget = new(options.Uncapped);
		Dictionary<string, NumericBinding> numericNames = NumericBindings(factory.Body);
		CheckSectionNode(factory.Body, new QualityScope(IsElementId: false, InModule: true, InConstantData: false,
			NumericNames: numericNames), depth: 0, budget);
		CheckSequentialAwaits(factory.Body, depth: 0, budget);
		CheckRightsReads((Node)factory.Body, budget);
		CheckRuntimeCode(factory.Body, numericNames, options, budget);
		CheckRepeatedBlocks(factory.Body, budget);
		budget.AppendSummaries();
		return budget.Findings;
	}

	// The config sections only a page factory returns. `handlers`, `converters` and `validators` (SectionPropertyNames)
	// are also names a shared module may export, so one of them alone does not make a page.
	private static readonly HashSet<string> PageConfigKeys = new(StringComparer.Ordinal) {
		"viewConfigDiff", "viewConfig", "viewModelConfigDiff", "viewModelConfig", "modelConfigDiff", "modelConfig"
	};

	// The factory of the script's top-level `define(...)` call; null when the script has none, or when the factory
	// returns page sections (a page body is not a client module).
	private static IFunction FindModuleFactory(Script ast) {
		foreach (Statement statement in ast.Body) {
			if (statement is ExpressionStatement {
					Expression: CallExpression {Callee: Identifier {Name: DefineGlobalName}} call
				}) {
				IFunction factory = call.Arguments.OfType<IFunction>().FirstOrDefault();
				return factory is null || ReturnsPageSections(factory) ? null : factory;
			}
		}
		return null;
	}

	// A `define` whose factory returns page sections is a page, even with its `/**SCHEMA_*/` markers lost, and must be
	// validated as one: the returned object (found the way the page rules find it) has a page config section, or two
	// or more of handlers / converters / validators. A module exporting only `{ handlers: [...] }` stays a module.
	private static bool ReturnsPageSections(IFunction factory) =>
		ReturnedObjectLiterals(factory).Any(returned => {
			List<string> keys = returned.Properties.OfType<Property>()
				.Select(TryGetStaticPropertyName).Where(key => key is not null).ToList();
			return keys.Any(PageConfigKeys.Contains) || keys.Count(key => Array.IndexOf(SectionPropertyNames, key) >= 0) >= 2;
		});

	private static bool TryGetHandlerFunction(ObjectExpression entry, out IFunction handler) {
		handler = null;
		foreach (Node element in entry.Properties) {
			if (TryGetEntryProperty(element, out Property prop, out string key) && key == "handler"
				&& prop.Value is IFunction function) {
				handler = function;
				return true;
			}
		}
		return false;
	}

	// The request a handler entry answers, or null when it is not a string literal.
	private static string RequestOf(ObjectExpression entry) {
		foreach (Node element in entry.Properties) {
			if (TryGetEntryProperty(element, out Property prop, out string key) && key == "request"
				&& prop.Value is Literal {Value: string request}) {
				return request;
			}
		}
		return null;
	}

	#endregion

	#region Section-wide rules

	// The keys that make an object a page element (a list column, a field) rather than data: its `id` is a
	// generated local id, which only has to be unique on the page, not a record id.
	private static readonly HashSet<string> ElementKeys = new(StringComparer.Ordinal) {
		"code", "path", "caption", "title", "width"
	};

	// Where a node sits for the single-node rules: `IsElementId` marks the value of an element-shaped object's `id`;
	// `InConstantData` marks the value of a client module's `const` data declaration, where a named record id belongs.
	// `NumericNames` holds the names the source binds to a number or to a table of numbers (see NumericBindings).
	private readonly record struct QualityScope(bool IsElementId, bool InModule, bool InConstantData,
		IReadOnlyDictionary<string, NumericBinding> NumericNames);

	// A name bound to a number (`const EQUAL = 3`) holds `Value`; one bound to a table of numbers
	// (`const WIRE = { Equal: 3 }`, also through `Object.freeze(...)`) holds `Table`, whose entries are numbers or
	// tables of numbers themselves.
	private sealed record NumericBinding(double? Value, IReadOnlyDictionary<string, NumericBinding> Table);

	// The number a comparison code stands for when the source binds it to one: a name, or `table.member` /
	// `table["member"]` of a local table, nested to any depth. `Text` is how the code reads it.
	private readonly record struct HeldNumber(string Text, double Value, bool FromTable);

	// The names a source binds to a number or to a table holding numbers, collected by one walk. Scope is not
	// tracked, so only a name with ONE binding in the source counts: a `const`, `let` or `var` declared once and never
	// written. A name bound anywhere else too (a second declaration, a parameter, a function name, a destructured
	// name), assigned or incremented (also a table's member, `WIRE.Equal = …`, `WIRE.Equal++`) is not read as a number.
	private static Dictionary<string, NumericBinding> NumericBindings(Node root) {
		NumericBindingScan scan = new();
		CollectNumericBindings(root, scan, depth: 0);
		return scan.Names
			.Where(pair => scan.Declared[pair.Key] == 1 && !scan.Reassigned.Contains(pair.Key))
			.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
	}

	private sealed class NumericBindingScan {
		public Dictionary<string, NumericBinding> Names { get; } = new(StringComparer.Ordinal);
		public Dictionary<string, int> Declared { get; } = new(StringComparer.Ordinal);
		public HashSet<string> Reassigned { get; } = new(StringComparer.Ordinal);
	}

	// Every binding counts toward `Declared`: a declarator (also destructured), a function's name and parameters, and a
	// catch parameter. An assignment, `++`/`--` or a for-in/for-of head without a declaration marks its target names as
	// reassigned (see MarkWritten).
	private static void CollectNumericBindings(Node node, NumericBindingScan scan, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case AssignmentExpression assignment:
				MarkWritten(assignment.Left, scan);
				break;
			case UpdateExpression update:
				MarkWritten(update.Argument, scan);
				break;
			case ForInStatement {Left: not VariableDeclaration} forIn:
				MarkWritten(forIn.Left, scan);
				break;
			case ForOfStatement {Left: not VariableDeclaration} forOf:
				MarkWritten(forOf.Left, scan);
				break;
			case CatchClause {Param: not null} catchClause:
				CountBindings(catchClause.Param, scan);
				break;
			case VariableDeclaration declaration:
				CountDeclaration(declaration, scan);
				break;
		}
		if (node is IFunction function) {
			if (function.Id is not null) {
				CountBindings(function.Id, scan);
			}
			foreach (Node param in function.Params) {
				CountBindings(param, scan);
			}
		}
		foreach (Node child in node.ChildNodes) {
			CollectNumericBindings(child, scan, depth + 1);
		}
	}

	// The names a write target changes: a name, and for a member write (`WIRE.Equal`, `WIRE[key]`, `WIRE.A.B`) the name
	// at the root of the chain, also where it sits inside a destructuring target (`[WIRE.Equal] = …`).
	private static void MarkWritten(Node target, NumericBindingScan scan, int depth = 0) {
		if (target is null || depth > MaxAstDepth) {
			return;
		}
		switch (target) {
			case Identifier {Name: var name}:
				scan.Reassigned.Add(name);
				break;
			case MemberExpression member:
				Node root = member;
				while (root is MemberExpression chain) {
					root = chain.Object;
				}
				if (root is Identifier {Name: var rootName}) {
					scan.Reassigned.Add(rootName);
				}
				break;
			case ObjectPattern objectPattern:
				foreach (Node property in objectPattern.Properties) {
					MarkWritten(property is Property {Value: not null} keyed ? keyed.Value : property, scan, depth + 1);
				}
				break;
			case ArrayPattern arrayPattern:
				foreach (Node element in arrayPattern.Elements) {
					MarkWritten(element, scan, depth + 1);
				}
				break;
			case AssignmentPattern assignmentPattern:
				MarkWritten(assignmentPattern.Left, scan, depth + 1);
				break;
			case RestElement restElement:
				MarkWritten(restElement.Argument, scan, depth + 1);
				break;
		}
	}

	private static void CountBindings(Node pattern, NumericBindingScan scan) =>
		VisitBindingNames(pattern, name => scan.Declared[name] = scan.Declared.GetValueOrDefault(name) + 1, depth: 0);

	private static void CountDeclaration(VariableDeclaration declaration, NumericBindingScan scan) {
		foreach (VariableDeclarator declarator in declaration.Declarations) {
			CountBindings(declarator.Id, scan);
			if (declarator.Id is Identifier {Name: var name}
				&& declarator.Init is { } init && NumericBindingOf(init, depth: 0) is { } binding) {
				scan.Names[name] = binding;
			}
		}
	}

	private static NumericBinding NumericBindingOf(Node value, int depth) =>
		FrozenArgument(value) switch {
			Literal {Value: double number} => new NumericBinding(number, null),
			ObjectExpression table when depth <= MaxAstDepth && NumericTable(table, depth) is { Count: > 0 } codes =>
				new NumericBinding(null, codes),
			_ => null
		};

	// The argument of `Object.freeze(x)`, or the node itself.
	private static Node FrozenArgument(Node init) =>
		init is CallExpression {
			Callee: MemberExpression {Computed: false, Object: Identifier {Name: "Object"}, Property: Identifier {Name: "freeze"}},
			Arguments: [var frozen]
		} ? frozen : init;

	// The entries are read in source order, as JavaScript builds the object: a later entry replaces an earlier one of the
	// same key, and a spread or a computed key can replace any entry before it.
	private static Dictionary<string, NumericBinding> NumericTable(ObjectExpression table, int depth) {
		Dictionary<string, NumericBinding> codes = new(StringComparer.Ordinal);
		foreach (Node entry in table.Properties) {
			if (entry is not Property property || TableKeyOf(property) is not { } key) {
				codes.Clear();
			} else if (NumericBindingOf(property.Value, depth + 1) is { } code) {
				codes[key] = code;
			} else {
				codes.Remove(key);
			}
		}
		return codes;
	}

	// A table entry's key as `MemberKey` reads it: a static name, or a number key (`{ 0: 3 }`) as invariant text.
	private static string TableKeyOf(Property property) =>
		TryGetStaticPropertyName(property)
		?? (property is {Computed: false, Key: Literal {Value: double number}}
			? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
			: null);

	private static HeldNumber? HeldNumberOf(Node value, IReadOnlyDictionary<string, NumericBinding> names) {
		if (names is null) {
			return null;
		}
		Stack<string> keys = new();
		Node root = value;
		while (root is MemberExpression member) {
			if (MemberKey(member) is not { } key) {
				return null;
			}
			keys.Push(key);
			root = member.Object;
		}
		if (root is not Identifier {Name: var name} || !names.TryGetValue(name, out NumericBinding binding)) {
			return null;
		}
		foreach (string key in keys) {
			if (binding.Table is null || !binding.Table.TryGetValue(key, out binding)) {
				return null;
			}
		}
		return binding.Value is { } number
			? new HeldNumber(string.Join('.', keys.Prepend(name)), number, FromTable: keys.Count > 0)
			: null;
	}

	// `a.b` -> `b`, `a["b"]` -> `b`; null for a computed key that is not a string or number literal.
	private static string MemberKey(MemberExpression member) =>
		member switch {
			{Computed: false, Property: Identifier {Name: var name}} => name,
			{Computed: true, Property: Literal {Value: string text}} => text,
			{Computed: true, Property: Literal {Value: double number}} => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
			_ => null
		};

	// The global objects a Classic `Terrasoft` is read through (`globalThis.Terrasoft`, `window.Terrasoft`).
	private static readonly HashSet<string> GlobalObjectNames = new(StringComparer.Ordinal) {
		"globalThis", "window", "self"
	};

	// How a member reads the Classic `Terrasoft` global, or null: `Terrasoft.<member>`, or `<global>.Terrasoft`.
	private static string ClassicGlobalOf(MemberExpression member) =>
		member.Object switch {
			Identifier {Name: "Terrasoft"} => "Terrasoft." + (MemberKey(member) ?? "…"),
			Identifier {Name: var global} when GlobalObjectNames.Contains(global) && MemberKey(member) == "Terrasoft" =>
				global + ".Terrasoft",
			_ => null
		};

	// True when the text holds a DataService path: `DataService/` at its start or right after a `/`.
	internal static bool HasDataServicePath(string text) {
		const string marker = "DataService/";
		for (int at = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase); at >= 0;
			at = text.IndexOf(marker, at + 1, StringComparison.OrdinalIgnoreCase)) {
			if (at == 0 || text[at - 1] == '/') {
				return true;
			}
		}
		return false;
	}

	private static string TemplateText(TemplateLiteral template) =>
		string.Concat(template.Quasis.Select(quasi => quasi.Value.Cooked ?? quasi.Value.Raw));

	private static void ReportDataServiceUrl(Node node, string text, LintFindingBudget budget) {
		string shown = text.Length > 60 ? text[..57] + "…" : text;
		budget.TryAdd(RuleClassicApiInFreedomCode, LintSeverity.Warning,
			node.Location.Start.Line, node.Location.Start.Column + 1,
			() => $"Raw DataService URL `{shown}`: query through `sdk.Model` or send a platform request, which the "
				+ "platform signs and handles (MCP guide: page-schema-handlers).");
	}

	// One walk over a section for the rules that look at single nodes. An element-shaped object's `id` is told apart
	// from a record id used as data; an `id` beside `displayValue` or `type` is data and is reported.
	private static void CheckSectionNode(Node node, QualityScope scope, int depth, LintFindingBudget budget) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case Property {Value: Literal} elementIdProperty when scope.IsElementId:
				// The flag belongs to this property's value: walk only that, so no other key inherits it.
				CheckSectionNode(elementIdProperty.Value, scope, depth + 1, budget);
				return;
			case IFunction function:
				CheckFunctionLength(node, function, budget);
				break;
			case CatchClause catchClause:
				CheckCatch(catchClause, budget);
				break;
			case Property prop when TryGetStaticPropertyName(prop) == "comparisonType":
				CheckComparisonType(prop, scope, budget);
				break;
			case MemberExpression or TemplateLiteral or Literal {Value: string} when CheckClassicApi(node, budget):
				break;
			case Literal {Value: string text} when !scope.InConstantData && !scope.IsElementId && ODataKeyFormatter.IsGuid(text):
				budget.TryAdd(RuleGuidLiteralDataReference, LintSeverity.Warning,
					node.Location.Start.Line, node.Location.Start.Column + 1,
					() => $"Record id `{text}` is hard-coded in page code; read it from the project's constants "
						+ "module (declared in SCHEMA_DEPS) or a system setting, so the reference has a name and one "
						+ "place to change.",
					() => RecordIdData(text, count: 1));
				break;
		}
		bool elementObject = node is ObjectExpression obj && IsElementObject(obj);
		// Code inside constant data (a function stored in it) is code again, and its record ids are reported.
		bool constantData = scope.InConstantData && node is not IFunction;
		bool constantDeclaration = scope.InModule && node is VariableDeclaration {Kind: VariableDeclarationKind.Const};
		foreach (Node child in node.ChildNodes) {
			bool childIsElementId = elementObject && child is Property {Value: Literal} idProperty
				&& TryGetStaticPropertyName(idProperty) == "id";
			bool childIsConstantData = constantData
				|| (constantDeclaration && child is VariableDeclarator {Init: var init} && IsConstantData(init));
			CheckSectionNode(child, scope with {IsElementId = childIsElementId, InConstantData = childIsConstantData},
				depth + 1, budget);
		}
	}

	// A comparison code that is a bare number: a number literal, or a name or table member the source binds to one.
	private static void CheckComparisonType(Property prop, QualityScope scope, LintFindingBudget budget) {
		if (prop.Value is Literal {Value: double}) {
			budget.TryAdd(RuleNumericComparisonType, LintSeverity.Warning,
				prop.Location.Start.Line, prop.Location.Start.Column + 1,
				() => "`comparisonType` is a bare number; use the named `sdk.ComparisonType.<Name>` value so the "
					+ "operator can be read and checked (MCP guide: page-schema-handlers).");
		} else if (HeldNumberOf(prop.Value, scope.NumericNames) is { } held) {
			budget.TryAdd(RuleNumericComparisonType, LintSeverity.Warning,
				prop.Location.Start.Line, prop.Location.Start.Column + 1,
				() => $"`comparisonType: {held.Text}` is the bare number `{held.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}` "
					+ $"from a local {(held.FromTable ? "table" : "constant")}; use the named `sdk.ComparisonType.<Name>` value "
					+ "so the operator can be read and checked (MCP guide: page-schema-handlers).");
		}
	}

	// Classic API in Freedom code: a read of the `Terrasoft` global, or a DataService path in a string or template.
	// True when the node was reported, so a string holding a DataService path is not also checked as a record id.
	private static bool CheckClassicApi(Node node, LintFindingBudget budget) {
		switch (node) {
			case MemberExpression member when ClassicGlobalOf(member) is { } classicGlobal:
				budget.TryAdd(RuleClassicApiInFreedomCode, LintSeverity.Warning,
					node.Location.Start.Line, node.Location.Start.Column + 1,
					() => $"Classic global `{classicGlobal}` exists only in the Classic shell; use `@creatio-devkit/common` "
						+ "(`sdk`) instead (MCP guide: page-schema-handlers).");
				return true;
			case Literal {Value: string url} when HasDataServicePath(url):
				ReportDataServiceUrl(node, url, budget);
				return true;
			case TemplateLiteral template when TemplateText(template) is var templateText && HasDataServicePath(templateText):
				ReportDataServiceUrl(node, templateText, budget);
				return true;
			default:
				return false;
		}
	}

	// A declaration's value that is data, not code: a literal, an object or array literal, or `Object.freeze(...)` of
	// one.
	private static bool IsConstantData(Node init) =>
		init is Literal || FrozenArgument(init) is ObjectExpression or ArrayExpression;

	private static bool IsElementObject(ObjectExpression obj) =>
		obj.Properties.OfType<Property>().Any(p => TryGetStaticPropertyName(p) is { } key && ElementKeys.Contains(key));

	private static void CheckFunctionLength(Node node, IFunction function, LintFindingBudget budget) {
		int lines = node.Location.End.Line - node.Location.Start.Line + 1;
		if (lines <= MaxFunctionLines) {
			return;
		}
		string name = function.Id?.Name;
		budget.TryAdd(RuleFunctionTooLong, LintSeverity.Warning,
			node.Location.Start.Line, node.Location.Start.Column + 1,
			() => $"Function{(name is null ? string.Empty : $" `{name}`")} is {lines} lines long (limit "
				+ $"{MaxFunctionLines}); split it into named requests or module functions, one behavior each.");
	}

	// A catch block that is empty or only writes to the console swallows the error: the caller carries on as if
	// the operation had worked.
	// A catch that only logs is one finding; one that drops the error is another: the error is not rethrown, logged,
	// shown to the user or passed on (its name never read). A fallback value alone (`catch (e) { return { success:
	// false }; }`) leaves the user and the log with nothing to tell why.
	private static void CheckCatch(CatchClause catchClause, LintFindingBudget budget) {
		if (catchClause.Body.Body.All(IsConsoleCall)) {
			budget.TryAdd(RuleCatchLogOnly, LintSeverity.Warning,
				catchClause.Location.Start.Line, catchClause.Location.Start.Column + 1,
				() => "This catch block only logs (or ignores) the error, so the page carries on as if the operation "
					+ "had worked. Show the user a message, stop the action, or let the error reach the platform.");
			return;
		}
		if (!DropsError(catchClause)) {
			return;
		}
		budget.TryAdd(RuleCatchDiscardsError, LintSeverity.Warning,
			catchClause.Location.Start.Line, catchClause.Location.Start.Column + 1,
			() => "This catch block drops the error: it is not rethrown, logged, shown to the user or passed on, so "
				+ "nobody can tell why the operation failed. Log it with the fallback value, show it, or rethrow it.");
	}

	// What reports a failure: `console.*`, a function or method named for showing, logging or notifying (`showMessage`,
	// `logError`; not `logout`), or a dialog or notification request (`{ type: "crt.ShowDialogRequest" }`). The toolkit's
	// `reportsFailure` holds the same list.
	private static readonly string[] IterationMethods = ["map", "forEach", "flatMap", "filter", "reduce", "some", "every", "find"];

	private static readonly System.Text.RegularExpressions.Regex ReportingCall = new(
		"^(show|notify|report|log|warn|error|alert|toast)($|[A-Z_])", System.Text.RegularExpressions.RegexOptions.CultureInvariant,
		TimeSpan.FromMilliseconds(100));

	private static readonly System.Text.RegularExpressions.Regex ReportingRequest = new(
		@"^crt\.(Show\w*|\w*Notification\w*)Request$", System.Text.RegularExpressions.RegexOptions.CultureInvariant,
		TimeSpan.FromMilliseconds(100));

	private static bool DropsError(CatchClause catchClause) {
		HashSet<string> names = new(StringComparer.Ordinal);
		if (catchClause.Param is not null) {
			CollectBindingNames(catchClause.Param, names);
		}
		bool reported = AnyNode(catchClause.Body, node => node is ThrowStatement
			|| (node is CallExpression {Callee: var callee} && ReportsFailure(callee))
			|| (node is Literal {Value: string text} && ReportingRequest.IsMatch(text)), depth: 0);
		return !reported && !ReadsAny(catchClause.Body, names, depth: 0);
	}

	// `console.*`, a call named for showing or logging, or a dialog service's `open` (`new sdk.DialogService().open(...)`).
	private static bool ReportsFailure(Node callee) {
		if (callee is MemberExpression {Computed: false, Object: Identifier {Name: "console"}}) {
			return true;
		}
		if (callee is MemberExpression {Computed: false, Property: Identifier {Name: "open"}, Object: var target}) {
			string owner = target is NewExpression {Callee: var created} ? CalleeName(created) : CalleeName(target);
			if (owner is not null && owner.Contains("dialog", StringComparison.OrdinalIgnoreCase)) {
				return true;
			}
		}
		return CalleeName(callee) is { } name && ReportingCall.IsMatch(name);
	}

	// True when the code reads one of the names: a property key or a member's property named like it is not a read, and
	// a nested function that binds the same name reads its own variable.
	private static bool ReadsAny(Node node, HashSet<string> names, int depth) {
		if (node is null || names.Count == 0 || depth > MaxAstDepth) {
			return false;
		}
		switch (node) {
			case Identifier {Name: var name}:
				return names.Contains(name);
			case IFunction function when function.Params.Any(p => BindsAny(p, names)):
				return false;
			case MemberExpression {Computed: false} member:
				return ReadsAny(member.Object, names, depth + 1);
			case Property {Computed: false} property:
				return ReadsAny(property.Value, names, depth + 1);
			default:
				return node.ChildNodes.Any(child => ReadsAny(child, names, depth + 1));
		}
	}

	private static bool BindsAny(Node pattern, HashSet<string> names) {
		HashSet<string> bound = new(StringComparer.Ordinal);
		CollectBindingNames(pattern, bound);
		return bound.Overlaps(names);
	}

	// `name` of `name(...)` or `x.name(...)`; null for any other callee.
	private static string CalleeName(Node callee) =>
		callee switch {
			Identifier {Name: var name} => name,
			MemberExpression {Computed: false, Property: Identifier {Name: var member}} => member,
			_ => null
		};

	// True as soon as one node of the subtree (nested functions included) matches.
	private static bool AnyNode(Node node, Func<Node, bool> match, int depth) =>
		node is not null && depth <= MaxAstDepth
		&& (match(node) || node.ChildNodes.Any(child => AnyNode(child, match, depth + 1)));

	// The calls that read operation rights. `getCanExecuteOperations` and `getOperationsAndFeaturesStateRequest` take a
	// list; reading the codes a page needs in more than one of them, or in a helper called from more than one place,
	// asks the server once per call. The toolkit's RIGHTS_READS holds the same names.
	private static readonly HashSet<string> RightsReads = new(StringComparer.Ordinal) {
		"getCanExecuteOperation", "getCanExecuteOperations", "getOperationsAndFeaturesStateRequest", "canExecuteOperation"
	};

	// One finding per source (a page section or a module) whose code asks the server for rights more than once. It counts
	// server requests, not call sites: a direct rights call is one; a call of a wrapper (a named function of the source,
	// called by its bare name, that reads rights itself or through another wrapper) is as many as the wrapper makes; a
	// request inside a loop or an iteration callback (`codes.map(read)`) is made once per item, so it counts twice.
	// Recursion inside a wrapper is not counted again. The toolkit's `checkRightsReads` counts the same way.
	private static void CheckRightsReads(Node source, LintFindingBudget budget) {
		RightsFacts facts = new(source);
		List<(Node Node, int Requests)> top = facts.SitesOf(null);
		int total = top.Sum(s => s.Requests);
		if (total < 2) {
			return;
		}
		List<int> lines = top.Select(s => s.Node.Location.Start.Line).Distinct().Order().ToList();
		Node first = top.MinBy(s => s.Node.Start).Node;
		budget.TryAdd(RuleRightsReadNotBatched, LintSeverity.Warning,
			first.Location.Start.Line, first.Location.Start.Column + 1,
			() => $"Operation rights are read in {total} separate server calls (lines {string.Join(", ", lines)}). Read "
				+ "every code the page needs in one batched call (`getCanExecuteOperations`) and reuse the answer.");
	}

	private sealed class RightsFacts {
		private readonly List<CallExpression> _calls = new();
		private readonly List<Identifier> _references = new();
		private readonly Dictionary<string, Node> _functions = new(StringComparer.Ordinal);
		private readonly List<Node> _repeated = new();
		private readonly HashSet<string> _wrappers = new(StringComparer.Ordinal);
		private readonly Dictionary<string, int> _requests = new(StringComparer.Ordinal);

		internal RightsFacts(Node source) {
			List<Node> nodes = new();
			CollectOwnNodes(source, nodes, depth: 0, intoFunctions: true);
			foreach (Node node in nodes) {
				Collect(node);
			}
			HashSet<string> used = _calls.Select(BareName).Concat(_references.Select(r => r.Name))
				.Where(n => n is not null).ToHashSet(StringComparer.Ordinal);
			for (bool grew = true; grew;) {
				grew = false;
				foreach ((string name, Node fn) in _functions) {
					if (!_wrappers.Contains(name) && used.Contains(name) && _calls.Any(c => Within(c, fn)
						&& (IsRights(c) || (BareName(c) is { } callee && callee != name && _wrappers.Contains(callee))))) {
						_wrappers.Add(name);
						grew = true;
					}
				}
			}
		}

		private void Collect(Node node) {
			if (NamedFunctionOf(node) is ({ } name, { } fn)) {
				_functions[name] = fn;
			}
			if (LoopBodyOf(node) is { } body) {
				_repeated.Add(body);
			}
			if (node is not CallExpression call) {
				return;
			}
			_calls.Add(call);
			if (call.Callee is not MemberExpression || Array.IndexOf(IterationMethods, CalleeName(call.Callee)) < 0) {
				return;
			}
			foreach (Node argument in call.Arguments) {
				if (argument is IFunction) {
					_repeated.Add(argument);
				} else if (argument is Identifier reference) {
					_references.Add(reference);
				}
			}
		}

		// The requests one scope (a wrapper, or null for the source's own code) makes itself.
		internal List<(Node Node, int Requests)> SitesOf(string scope) {
			List<(Node, int)> sites = new();
			foreach (CallExpression call in _calls.Where(c => OwnerOf(c) == scope)) {
				if (IsRights(call)) {
					sites.Add((call, Times(call)));
				} else if (BareName(call) is { } name && name != scope && _wrappers.Contains(name)) {
					sites.Add((call, RequestsOf(name) * Times(call)));
				}
			}
			foreach (Identifier reference in _references.Where(r => OwnerOf(r) == scope
				&& r.Name != scope && _wrappers.Contains(r.Name))) {
				sites.Add((reference, RequestsOf(reference.Name) * 2));
			}
			return sites;
		}

		private int RequestsOf(string name) {
			if (!_requests.TryGetValue(name, out int requests)) {
				_requests[name] = 0;
				requests = SitesOf(name).Sum(s => s.Requests);
				_requests[name] = requests;
			}
			return requests;
		}

		// The innermost wrapper a node sits in, or null.
		private string OwnerOf(Node node) =>
			_wrappers.Select(name => (Name: name, Fn: _functions[name])).Where(w => Within(node, w.Fn))
				.OrderBy(w => w.Fn.End - w.Fn.Start).Select(w => w.Name).FirstOrDefault();

		private int Times(Node node) => _repeated.Any(range => Within(node, range)) ? 2 : 1;

		private static bool IsRights(CallExpression call) => CalleeName(call.Callee) is { } name && RightsReads.Contains(name);

		private static string BareName(CallExpression call) => call.Callee is Identifier {Name: var name} ? name : null;

		private static Node LoopBodyOf(Node node) =>
			node switch {
				ForStatement f => f.Body,
				ForInStatement f => f.Body,
				ForOfStatement f => f.Body,
				WhileStatement w => w.Body,
				DoWhileStatement d => d.Body,
				_ => null
			};
	}

	private static bool Within(Node inner, Node outer) => inner.Start >= outer.Start && inner.End <= outer.End;

	private static (string Name, Node Fn) NamedFunctionOf(Node node) =>
		node switch {
			FunctionDeclaration {Id: { } id} declaration => (id.Name, declaration),
			VariableDeclarator {Id: Identifier name, Init: IFunction init} => (name.Name, (Node)init),
			_ => (null, null)
		};

	// Every `readonly` bound to an attribute (`"$CanEdit | crt.InvertBooleanValue"`) in the view config a page factory
	// returns. An edit of an element's Read-only setting in the Freedom Designer writes a literal over every binding to
	// the same attribute, so the read-only rule is lost without a warning (MCP guide: page-modification-overview).
	private static void CheckDesignerReadonlyBindings(HashSet<Node> factories, LintFindingBudget budget) {
		IEnumerable<Property> viewConfigs = factories.OfType<IFunction>().SelectMany(ReturnedObjectLiterals)
			.SelectMany(returned => returned.Properties.OfType<Property>())
			.Where(section => TryGetStaticPropertyName(section) is "viewConfigDiff" or "viewConfig");
		foreach (Property section in viewConfigs) {
			CheckReadonlyBindings(section.Value, elementName: null, depth: 0, budget);
		}
	}

	private static void CheckReadonlyBindings(Node node, string elementName, int depth, LintFindingBudget budget) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		string name = node is ObjectExpression element ? NameOf(element) ?? elementName : elementName;
		if (node is Property {Value: Literal {Value: string binding}} property && TryGetStaticPropertyName(property) == "readonly"
			&& binding.TrimStart().StartsWith('$')) {
			string field = name ?? "an element";
			budget.TryAdd(RuleDesignerReadonlyBinding, LintSeverity.Warning,
				property.Location.Start.Line, property.Location.Start.Column + 1,
				() => $"`{field}` is read-only through a binding (`readonly: \"{binding.Trim()}\"`). Editing an element's "
					+ "Read-only setting in the Freedom Designer writes a fixed value over every binding to the same attribute "
					+ "(MCP guide: page-modification-overview, \"What survives an Interface Designer save\"). Keep read-only "
					+ "that page logic decides out of such a binding (MCP guide: business-rules, \"Conditions a page rule "
					+ "cannot express\"), or check the field after any Designer edit.",
				Data(("element", name), ("binding", binding.Trim())));
		}
		foreach (Node child in node.ChildNodes) {
			CheckReadonlyBindings(child, node is ArrayExpression ? null : name, depth + 1, budget);
		}
	}

	private static string NameOf(ObjectExpression element) =>
		element.Properties.OfType<Property>().Where(p => TryGetStaticPropertyName(p) == "name")
			.Select(p => (p.Value as Literal)?.Value as string).FirstOrDefault(name => name is not null);

	private static bool IsConsoleCall(Statement statement) =>
		statement is ExpressionStatement {
			Expression: CallExpression {Callee: MemberExpression {Object: Identifier {Name: "console"}}}
		};

	#endregion

	#region Handler rules

	private static void CheckHandler(IFunction handler, Dictionary<string, List<NamedFunction>> helpersByShape,
		LintFindingBudget budget) {
		List<NamedFunction> helpers = new();
		CollectNamedFunctions(handler.Body, helpers, insideHelper: false, depth: 0);
		// The handler's own variables: its parameters and what its body declares outside the functions in it. A
		// sibling helper is not one of them - a helper calling another moves to the module with it.
		HashSet<string> handlerNames = new(StringComparer.Ordinal);
		foreach (Node param in handler.Params) {
			CollectBindingNames(param, handlerNames);
		}
		CollectDeclaredNames(handler.Body, handlerNames, intoFunctions: false, depth: 0);
		handlerNames.ExceptWith(helpers.Select(h => h.Name));
		foreach (NamedFunction helper in helpers) {
			// A helper that reads a variable of its own handler (`$context`, `scopes`, a local) is a binding of that
			// handler: it cannot be declared once in a module without changing its signature, so its copies are
			// not reported as copies.
			// A helper nested in another helper is part of that helper: it moves (or is copied) with it.
			if (helper.Nested || helper.NodeCount < MinDuplicateFunctionNodes || helper.FreeNames.Overlaps(handlerNames)) {
				continue;
			}
			if (!helpersByShape.TryGetValue(helper.Shape, out List<NamedFunction> sameShape)) {
				sameShape = new List<NamedFunction>();
				helpersByShape[helper.Shape] = sameShape;
			}
			sameShape.Add(helper);
		}
		Node handlerNode = (Node)handler;
		if (helpers.Count > MaxNestedFunctionsPerHandler) {
			budget.TryAdd(RuleHandlerTooManyNestedFunctions, LintSeverity.Warning,
				handlerNode.Location.Start.Line, handlerNode.Location.Start.Column + 1,
				() => $"This handler declares {helpers.Count} functions inside its body (limit "
					+ $"{MaxNestedFunctionsPerHandler}): {string.Join(", ", helpers.Select(h => h.Name))}. Keep the "
					+ $"handler thin and move each behavior to its own named request or module function. "
					+ ModuleHelperAdvice);
		}
		CheckSequentialAwaits(handler.Body, depth: 0, budget);
	}

	// Page handlers run as a chain: a handler that does not call `next.handle(request)` stops every later handler of
	// the request, and the platform's own handling of a `crt.*` request, without an error; one that calls it and drops
	// the result loses what the rest of the chain returned. The toolkit's migration gate holds the same rule.
	private static void CheckHandlerCallsNext(IFunction handler, string request, LintFindingBudget budget) {
		string problem = NextProblem(handler);
		if (problem is null) {
			return;
		}
		Node handlerNode = (Node)handler;
		string requestName = request is null ? "its request" : $"`{request}`";
		budget.TryAdd(RuleHandlerWithoutNext, LintSeverity.Warning,
			handlerNode.Location.Start.Line, handlerNode.Location.Start.Column + 1,
			() => $"This handler {problem}, so the rest of the chain for {requestName} (and the platform's own handling "
				+ "of a `crt.*` request) is skipped or its result lost, without an error. Take `next` as the second "
				+ "parameter and return `next?.handle(request)` (or a variable assigned from it), unless stopping the "
				+ "chain is the point.");
	}

	private const string NoReturnOfNext = "calls `next.handle(request)` but no `return` gives its result";
	private const string ReturnAfterNext =
		"calls `next.handle(request)` but a `return` reached after that call does not give its result";
	private const string EndWithoutReturn =
		"can reach its end without a `return`, which ends the chain on that path without handing the request on";
	private const string EndAfterNext =
		"calls `next.handle(request)` but can reach its end after that call without a `return`, which drops the result";

	// Null when the handler hands the request on: it takes `next` (a defaulted parameter counts), its own body (not a
	// callback inside it) calls `next.handle(...)`, and the result reaches the caller - an arrow's expression body
	// gives it, or a block body returns it (directly or through a variable assigned from it), never runs off its end,
	// and on every path where the call may already have run every `return` gives it. A `return` (or `throw`) reached
	// before the call runs is a deliberate stop, such as a record that opens its own child page before the request is
	// handed on; running off the end is not.
	private static string NextProblem(IFunction handler) {
		string next = NextParameterName(handler);
		if (next is null) {
			return "takes no `next`";
		}
		List<Node> own = new();
		CollectOwnNodes((Node)handler.Body, own, depth: 0);
		if (!own.Any(node => IsNextHandleCall(node, next))) {
			return "never calls `next.handle(request)`";
		}
		HashSet<string> fromNext = NamesFromNext(own, next);
		if (handler.Body is not BlockStatement block) {
			return GivesNextResult((Node)handler.Body, next, fromNext, depth: 0) ? null : NoReturnOfNext;
		}
		if (!own.OfType<ReturnStatement>().Any(r => r.Argument is not null && GivesNextResult(r.Argument, next, fromNext, depth: 0))) {
			return NoReturnOfNext;
		}
		NextPathWalk walk = new(next, fromNext);
		PathState end = walk.Walk(block, called: false, depth: 0);
		if (walk.Problem is not null || !end.Normal) {
			return walk.Problem;
		}
		return end.Called ? EndAfterNext : EndWithoutReturn;
	}

	// The name of a handler's `next` parameter (`next` or `next = null`), or null when it takes none.
	private static string NextParameterName(IFunction handler) {
		if (handler.Params.Count < 2) {
			return null;
		}
		return handler.Params[1] switch {
			Identifier identifier => identifier.Name,
			AssignmentPattern {Left: Identifier defaulted} => defaulted.Name,
			_ => null
		};
	}

	// The variables a body assigns the chain's result to.
	private static HashSet<string> NamesFromNext(List<Node> own, string next) {
		HashSet<string> fromNext = new(StringComparer.Ordinal);
		foreach (Node node in own) {
			switch (node) {
				case VariableDeclarator {Id: Identifier name, Init: not null} declarator when GivesNextResult(declarator.Init, next, fromNext, depth: 0):
					fromNext.Add(name.Name);
					break;
				case AssignmentExpression {Left: Identifier target} assignment when GivesNextResult(assignment.Right, next, fromNext, depth: 0):
					fromNext.Add(target.Name);
					break;
			}
		}
		return fromNext;
	}

	// Where a walk stands after a statement. `Normal`: some path completes it and goes on to the next statement, and
	// `Called` says whether `next.handle(...)` may have run on such a path. `Break`: the state of the paths that leave
	// it through `break` / `continue` (null when none does), which the enclosing switch or loop takes over. A path that
	// ends in a `return` or a `throw` is in neither.
	internal readonly record struct PathState(bool Normal, bool Called, bool? Break);

	// Follows a handler body path by path, so a `return` is judged by whether the call may have run before it on its own
	// path, not by where it is written. A switch case starts from the switch's entry and from the case that falls into
	// it; a loop body counts as run after itself. A statement past MaxAstDepth is reported.
	private sealed class NextPathWalk(string next, HashSet<string> fromNext) {

		internal string Problem { get; private set; }

		internal PathState Walk(Statement statement, bool called, int depth) {
			if (Problem is not null) {
				return new PathState(false, called, null);
			}
			if (statement is null) {
				return new PathState(true, called, null);
			}
			if (depth > MaxAstDepth) {
				Problem = EndAfterNext;
				return new PathState(false, called, null);
			}
			switch (statement) {
				case ReturnStatement exit:
					return WalkReturn(exit, called);
				case ThrowStatement:
					return new PathState(false, called, null);
				case BreakStatement or ContinueStatement:
					return new PathState(false, called, called);
				case BlockStatement block:
					return WalkAll(block.Body, called, depth + 1);
				case LabeledStatement labeled:
					return WalkLabeled(labeled, called, depth);
				case IfStatement branch:
					bool afterTest = called || CallsNext(branch.Test);
					return Join(Walk(branch.Consequent, afterTest, depth + 1), Walk(branch.Alternate, afterTest, depth + 1));
				case TryStatement attempt:
					return WalkTry(attempt, called, depth);
				case SwitchStatement choice:
					return WalkSwitch(choice, called, depth);
				case ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement:
					return WalkLoop(statement, called, depth);
				default:
					return new PathState(true, called || CallsNext(statement), null);
			}
		}

		// A `return` reached after the call may have run must give its result; one reached before it is a stop.
		private PathState WalkReturn(ReturnStatement exit, bool called) {
			if (!Gives(exit.Argument) && (called || CallsNext(exit.Argument))) {
				Problem = ReturnAfterNext;
			}
			return new PathState(false, called, null);
		}

		// A `break label` out of a labeled statement goes on after it.
		private PathState WalkLabeled(LabeledStatement labeled, bool called, int depth) {
			PathState inner = Walk(labeled.Body, called, depth + 1);
			if (inner.Break is not { } broke) {
				return inner;
			}
			return Join(inner with {Break = null}, new PathState(true, broke, null));
		}

		// The body is walked from the loop's entry, and once more from "the call has run" when a pass through it can
		// call next and go round again, so a `return` a later pass reaches after the call is judged as such. The loop
		// goes on past itself when its test can fail (an endless `while (true)` / `for (;;)` only through `break`; a
		// `do` loop only after a pass that completes), with the call run on any path that completed a pass.
		private PathState WalkLoop(Statement loop, bool called, int depth) {
			bool entry = called || HeadCallsNext(loop);
			PathState pass = Walk(LoopBody(loop), entry, depth + 1);
			bool calledInPass = (pass.Normal && pass.Called) || pass.Break == true;
			if (calledInPass && !entry) {
				pass = Walk(LoopBody(loop), called: true, depth + 1);
			}
			bool passCompletes = pass.Normal || pass.Break is not null;
			bool calledOnward = (pass.Normal && pass.Called) || pass.Break == true;
			if (IsEndless(loop)) {
				return pass.Break is { } broke ? new PathState(true, broke, null) : new PathState(false, entry, null);
			}
			if (loop is DoWhileStatement) {
				return passCompletes ? new PathState(true, calledOnward, null) : new PathState(false, entry, null);
			}
			return new PathState(true, entry || calledOnward, null);
		}

		private static bool IsEndless(Statement loop) =>
			loop switch {
				WhileStatement w => w.Test is Literal {Value: true},
				DoWhileStatement d => d.Test is Literal {Value: true},
				ForStatement f => f.Test is null or Literal {Value: true},
				_ => false
			};

		// What a loop runs before its first pass calls next: a `for` initializer or test, a `for-in/of` source, a
		// `while` test.
		private bool HeadCallsNext(Statement loop) =>
			loop switch {
				ForStatement f => CallsNext(f.Init) || CallsNext(f.Test),
				ForInStatement f => CallsNext(f.Right),
				ForOfStatement f => CallsNext(f.Right),
				WhileStatement w => CallsNext(w.Test),
				_ => false
			};

		private PathState WalkAll(IEnumerable<Statement> statements, bool called, int depth) {
			bool? leaving = null;
			foreach (Statement statement in statements) {
				PathState state = Walk(statement, called, depth);
				leaving = Or(leaving, state.Break);
				if (!state.Normal) {
					return new PathState(false, called, leaving);
				}
				called = state.Called;
			}
			return new PathState(true, called, leaving);
		}

		private PathState WalkTry(TryStatement attempt, bool called, int depth) {
			PathState body = Walk(attempt.Block, called, depth + 1);
			bool mayHaveRun = called || CallsNext(attempt.Block);
			PathState handled = attempt.Handler is null ? body : Join(body, Walk(attempt.Handler.Body, mayHaveRun, depth + 1));
			if (attempt.Finalizer is null) {
				return handled;
			}
			PathState final = Walk(attempt.Finalizer, mayHaveRun || CallsNext(attempt.Handler?.Body), depth + 1);
			return final.Normal
				? new PathState(handled.Normal, handled.Called || final.Called, Or(handled.Break, final.Break))
				: final;
		}

		// Cases in order: each starts from the switch's entry, or from the case before it when that one falls through.
		// A `break`, the last case running off its end and, without a `default`, a value no case matches all leave
		// the switch.
		private PathState WalkSwitch(SwitchStatement choice, bool called, int depth) {
			bool entry = called || CallsNext(choice.Discriminant);
			bool? leaving = choice.Cases.Any(c => c.Test is null) ? null : entry;
			bool? fallsThrough = null;
			foreach (SwitchCase option in choice.Cases) {
				PathState state = WalkAll(option.Consequent, entry || fallsThrough == true, depth + 1);
				leaving = Or(leaving, state.Break);
				fallsThrough = state.Normal ? state.Called : null;
			}
			leaving = Or(leaving, fallsThrough);
			return leaving is { } onward ? new PathState(true, onward, null) : new PathState(false, entry, null);
		}

		private static PathState Join(PathState a, PathState b) =>
			new(a.Normal || b.Normal, (a.Normal && a.Called) || (b.Normal && b.Called), Or(a.Break, b.Break));

		private static bool? Or(bool? a, bool? b) {
			if (a is null) {
				return b;
			}
			if (b is null) {
				return a;
			}
			return a.Value || b.Value;
		}

		private static Statement LoopBody(Statement loop) =>
			loop switch {
				ForStatement f => f.Body,
				ForInStatement f => f.Body,
				ForOfStatement f => f.Body,
				WhileStatement w => w.Body,
				DoWhileStatement d => d.Body,
				_ => null
			};

		private bool Gives(Node argument) => argument is not null && GivesNextResult(argument, next, fromNext, depth: 0);

		private bool CallsNext(Node node) {
			if (node is null) {
				return false;
			}
			List<Node> nodes = new();
			CollectOwnNodes(node, nodes, depth: 0);
			return nodes.Any(n => IsNextHandleCall(n, next));
		}
	}

	// The nodes of a function body that run as part of it: a nested function is a callback with its own flow.
	private static void CollectOwnNodes(Node node, List<Node> into, int depth, bool intoFunctions = false) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		into.Add(node);
		foreach (Node child in node.ChildNodes.Where(child => intoFunctions || child is not IFunction)) {
			CollectOwnNodes(child, into, depth + 1, intoFunctions);
		}
	}

	// `next.handle(...)` or `next?.handle(...)`.
	private static bool IsNextHandleCall(Node node, string next) =>
		Unwrap(node, depth: 0) is CallExpression {
			Callee: MemberExpression {Computed: false, Object: Identifier {Name: var target}, Property: Identifier {Name: "handle"}}
		} && target == next;

	// The expression gives the chain's result: the call itself (awaited or not), a call chained on it
	// (`next.handle(request).then(...)`), or a variable assigned from either. A chain deeper than MaxAstDepth counts
	// as not giving it (the handler is then reported), never as a stack overflow.
	private static bool GivesNextResult(Node expression, string next, HashSet<string> fromNext, int depth) {
		if (depth > MaxAstDepth) {
			return false;
		}
		Node value = Unwrap(expression, depth);
		return IsNextHandleCall(value, next)
			|| (value is Identifier {Name: var name} && fromNext.Contains(name))
			|| (value is CallExpression {Callee: MemberExpression {Computed: false} chained}
				&& GivesNextResult(chained.Object, next, fromNext, depth + 1));
	}

	// The expression under `await` and `?.` wrappers; past MaxAstDepth the node is returned as it is.
	private static Node Unwrap(Node node, int depth) =>
		depth > MaxAstDepth ? node : node switch {
			AwaitExpression awaited => Unwrap(awaited.Argument, depth + 1),
			ChainExpression chain => Unwrap(chain.Expression, depth + 1),
			_ => node
		};

	/// <summary>A function a handler declares by name, and its shape for the duplicate check.</summary>
	private sealed record NamedFunction(string Name, int Line, int Column, string Shape, int NodeCount,
		HashSet<string> FreeNames, bool Nested);

	// Named functions only: `function name() {}` and `const name = () => {}`. An inline callback such as
	// `.map(x => x.id)` is not a helper and is not counted.
	private static void CollectNamedFunctions(Node node, List<NamedFunction> found, bool insideHelper, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case FunctionDeclaration {Id: not null} declaration:
				found.Add(DescribeNamedFunction(declaration.Id.Name, node, declaration, insideHelper));
				break;
			case VariableDeclarator {Id: Identifier name, Init: IFunction init}:
				found.Add(DescribeNamedFunction(name.Name, node, init, insideHelper));
				break;
		}
		// A function's own children are inside it; the function itself is at the level it was found on.
		bool inner = insideHelper || node is IFunction;
		foreach (Node child in node.ChildNodes) {
			CollectNamedFunctions(child, found, inner, depth + 1);
		}
	}

	private static NamedFunction DescribeNamedFunction(string name, Node anchor, IFunction function, bool nested) {
		StringBuilder shape = new();
		int nodeCount = 0;
		foreach (Node param in function.Params) {
			AppendShape(param, shape, ref nodeCount, depth: 0);
		}
		AppendShape(function.Body, shape, ref nodeCount, depth: 0);
		HashSet<string> own = new(StringComparer.Ordinal) {name};
		foreach (Node param in function.Params) {
			CollectBindingNames(param, own);
		}
		CollectDeclaredNames(function.Body, own, intoFunctions: true, depth: 0);
		HashSet<string> free = new(StringComparer.Ordinal);
		CollectReferencedNames(function.Body, free, depth: 0);
		free.ExceptWith(own);
		return new NamedFunction(name, anchor.Location.Start.Line, anchor.Location.Start.Column + 1,
			shape.ToString(), nodeCount, free, nested);
	}

	private static void CollectBindingNames(Node pattern, HashSet<string> names) =>
		VisitBindingNames(pattern, name => names.Add(name), depth: 0);

	// The names a function body declares: variables, functions and catch parameters, and - with `intoFunctions` -
	// the declarations and parameters of the functions inside it too.
	private static void CollectDeclaredNames(Node node, HashSet<string> names, bool intoFunctions, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case VariableDeclarator declarator:
				CollectBindingNames(declarator.Id, names);
				break;
			case FunctionDeclaration {Id: not null} declaration:
				names.Add(declaration.Id.Name);
				break;
			case CatchClause {Param: not null} catchClause:
				CollectBindingNames(catchClause.Param, names);
				break;
		}
		foreach (Node child in node.ChildNodes) {
			if (child is IFunction function) {
				if (!intoFunctions) {
					continue;
				}
				foreach (Node param in function.Params) {
					CollectBindingNames(param, names);
				}
			}
			CollectDeclaredNames(child, names, intoFunctions, depth + 1);
		}
	}

	// The variable names an expression reads: identifiers, except a property name (`a.name`, `{ name: v }`).
	private static void CollectReferencedNames(Node node, HashSet<string> names, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case Identifier identifier:
				names.Add(identifier.Name);
				return;
			case MemberExpression member:
				CollectReferencedNames(member.Object, names, depth + 1);
				if (member.Computed) {
					CollectReferencedNames(member.Property, names, depth + 1);
				}
				return;
			case Property property:
				if (property.Computed) {
					CollectReferencedNames(property.Key, names, depth + 1);
				}
				CollectReferencedNames(property.Value, names, depth + 1);
				return;
			case AssignmentExpression {Left: Identifier} assignment:
				// The target is written, not read: `data = await other.load()` does not depend on the old `data`.
				CollectReferencedNames(assignment.Right, names, depth + 1);
				return;
		}
		foreach (Node child in node.ChildNodes) {
			CollectReferencedNames(child, names, depth + 1);
		}
	}

	// The structure of a function without its own name: node types, identifier names, literal values, operators,
	// declaration kinds and template text. Two copies of one helper give the same shape wherever they sit and
	// whatever they are called; `===` and `!==` are properties, not child nodes, so they are appended here.
	private static void AppendShape(Node node, StringBuilder shape, ref int nodeCount, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		nodeCount++;
		shape.Append('(').Append(node.Type);
		string token = ShapeToken(node);
		if (token is not null) {
			shape.Append(' ').Append(token);
		}
		foreach (Node child in node.ChildNodes) {
			AppendShape(child, shape, ref nodeCount, depth + 1);
		}
		shape.Append(')');
	}

	// The part of a node its shape keeps besides its type; null when the type alone describes it.
	private static string ShapeToken(Node node) =>
		node switch {
			Identifier identifier => identifier.Name,
			Literal literal => literal.Raw,
			UpdateExpression update => (update.Prefix ? "prefix " : "postfix ") + update.Operator,
			UnaryExpression unary => unary.Operator.ToString(),
			LogicalExpression logical => logical.Operator.ToString(),
			BinaryExpression binary => binary.Operator.ToString(),
			AssignmentExpression assignment => assignment.Operator.ToString(),
			VariableDeclaration declaration => declaration.Kind.ToString(),
			TemplateElement element => element.Value.Raw,
			_ => null
		};

	private static void ReportDuplicateHelpers(Dictionary<string, List<NamedFunction>> helpersByShape,
		LintFindingBudget budget) {
		foreach (List<NamedFunction> copies in helpersByShape.Values.Where(list => list.Count > 1)) {
			NamedFunction first = copies[0];
			foreach (NamedFunction copy in copies.Skip(1)) {
				budget.TryAdd(RuleDuplicateFunctionInPage, LintSeverity.Warning, copy.Line, copy.Column,
					() => $"`{copy.Name}` repeats the body of `{first.Name}` (line {first.Line}); the page declares "
						+ $"this function {copies.Count} times. Declare it once. " + ModuleHelperAdvice);
			}
		}
	}

	#endregion

	#region Sequential awaits

	// Within each block, counts the awaited model loads (`await x.load(...)`, `await sdk.Model.create(...)`) that
	// do not use the result of an earlier one. A result is followed through the variables assigned from it, so
	// `const id = rows[0].id; await other.load(id)` still depends on the load that produced `rows`.
	private static void CheckSequentialAwaits(Node node, int depth, LintFindingBudget budget) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		if (node is BlockStatement block) {
			CheckBlockAwaits(block, budget);
		}
		foreach (Node child in node.ChildNodes) {
			// A nested function is its own sequence: its awaits do not run in this block's order, so its body is
			// checked on its own (each block keeps its own count).
			CheckSequentialAwaits(child is IFunction function ? function.Body : child, depth + 1, budget);
		}
	}

	private static void CheckBlockAwaits(BlockStatement block, LintFindingBudget budget) {
		HashSet<string> fromLoads = new(StringComparer.Ordinal);
		int independent = 0;
		Statement firstLoad = null;
		HashSet<string> referenced = new(StringComparer.Ordinal);
		foreach (Statement statement in block.Body) {
			// Nothing can depend on a load before the first one, so the statement is only read once there is one.
			referenced.Clear();
			if (fromLoads.Count > 0) {
				CollectReferencedNames(statement, referenced, depth: 0);
			}
			bool usesLoadResult = referenced.Overlaps(fromLoads);
			bool isLoad = IsAwaitedLoad(statement);
			if (isLoad && !usesLoadResult) {
				independent++;
				firstLoad ??= statement;
			}
			if (isLoad || usesLoadResult) {
				CollectStatementBindings(statement, fromLoads);
			}
		}
		// The first independent load is where the warning points; it is set whenever the count is above zero.
		if (independent <= MaxSequentialIndependentAwaits || firstLoad is not { } first) {
			return;
		}
		budget.TryAdd(RuleSequentialIndependentAwaits, LintSeverity.Warning,
			first.Location.Start.Line, first.Location.Start.Column + 1,
			() => $"{independent} awaited model loads run one after another although none uses another's result "
				+ $"(limit {MaxSequentialIndependentAwaits}); start them together with `Promise.all`, or read the "
				+ "data through the page's data sources.");
	}

	private static bool IsAwaitedLoad(Statement statement) {
		Node expression = statement switch {
			ExpressionStatement {Expression: AssignmentExpression assignment} => assignment.Right,
			ExpressionStatement expressionStatement => expressionStatement.Expression,
			VariableDeclaration {Declarations.Count: 1} declaration => declaration.Declarations[0].Init,
			_ => null
		};
		return ((expression as AwaitExpression)?.Argument as CallExpression)?.Callee is MemberExpression {Computed: false, Property: Identifier property} member
			&& (property.Name == "load" || (property.Name == "create" && IsModelReference(member.Object)));
	}

	private static bool IsModelReference(Node node) =>
		node switch {
			Identifier {Name: "Model"} => true,
			MemberExpression {Computed: false, Property: Identifier {Name: "Model"}} => true,
			_ => false
		};

	// The names a statement binds: the declared variables of a declaration, or the assigned identifier of an
	// assignment.
	private static void CollectStatementBindings(Statement statement, HashSet<string> names) {
		switch (statement) {
			case VariableDeclaration declaration:
				foreach (VariableDeclarator declarator in declaration.Declarations) {
					CollectBindingNames(declarator.Id, names);
				}
				break;
			case ExpressionStatement {Expression: AssignmentExpression {Left: Identifier target}}:
				names.Add(target.Name);
				break;
		}
	}

	#endregion

}
