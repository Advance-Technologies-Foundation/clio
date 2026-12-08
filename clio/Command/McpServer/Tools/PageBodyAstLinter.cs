using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Deterministic AST lint pass applied to a Freedom UI page body AFTER
/// <see cref="PageBodySyntaxValidator"/> succeeds and BEFORE the body reaches
/// Creatio.
///
/// Background: the syntactic floor catches grammar errors
/// but not the semantic anti-patterns described in the guidance resources
/// The matching authoring rules are delivered by external page-schema knowledge articles.
/// Each rule below maps to one or more "DO NOT" entries in those guides.
///
/// Severity model:
/// <list type="bullet">
///   <item><see cref="LintSeverity.Error"/> findings block the write (the body is
///   NOT sent to Creatio). Reserved for structural violations the deployed
///   platform rejects or silently mishandles.</item>
///   <item><see cref="LintSeverity.Warning"/> findings are reported but do NOT
///   block the write — symmetric with the existing regex-based
///   <c>ValidateContextAccessAwait</c>. Reserved for soft anti-patterns where
///   the page may still render.</item>
/// </list>
///
/// Existing regex-based validators in <c>SchemaValidationService</c> are
/// intentionally NOT migrated by this class — they ship side-by-side. The
/// linter complements them with AST-precise checks for anti-patterns regexes
/// cannot reliably express.
///
/// The code-quality rules (function length, nested and duplicated helpers, log-only catch blocks,
/// numeric comparison types, sequential independent awaits, GUID literals) live in
/// <c>PageBodyAstLinter.Quality.cs</c>.
/// </summary>
internal static partial class PageBodyAstLinter {

	#region Rule identifiers

	// The lint pass only ships rules that have NO regex counterpart in
	// SchemaValidationService / SchemaHandlerValidationService. Anything the
	// regex layer already detects with established wording is intentionally
	// NOT duplicated here — duplicate detection would never reach the canonical
	// path (regex runs first and wins on overlap) and would only widen the
	// false-positive surface through any rule-scoping bug. Reviewer audit on
	// 2026-06-11 removed six previously-shipped duplicate rules
	// (`handlers-must-be-array`, `validators-must-be-object`,
	// `converters-must-be-object`, `validator-params-empty`,
	// `handler-uses-deprecated-context-api`, `handler-uses-nonexistent-request-api`)
	// covered respectively by `SchemaHandlerValidationService.cs:60`,
	// `ValidateJavaScriptObjectMarkers`, `ValidateCustomValidatorParamCompleteness`,
	// and `ForbiddenHandlerApiRules` (which catches all five forbidden
	// patterns including `$get` / `$set` as Errors).
	//
	// NOTE: the `request-type-missing-Request-suffix` rule is intentionally NOT
	// shipped either. The naive form misfires on Freedom UI component types in
	// `viewConfigDiff` entries (`"type": "crt.ComboBox"`, `"crt.Input"`,
	// `"crt.MaxLength"` — UI element types, not request dispatch payloads). A
	// correct form would bound the rule to the argument ObjectExpression of
	// `sdk.HandlerChainService.instance.process(...)` — deferred to a follow-up
	// ticket.
	internal const string RuleValidatorBadReturnLiteral = "validator-bad-return-literal";
	internal const string RuleConverterCrtPrefixReserved = "converter-crt-prefix-reserved";
	internal const string RuleBodyTooDeeplyNested = "body-too-deeply-nested";
	internal const string RuleHandlerUsesContextExecuteRequest = "handler-uses-context-execute-request";
	internal const string RuleHandlerProcessWithoutScopes = "handler-process-without-scopes";
	internal const string RuleConverterFetchCall = "converter-fetch-call";
	internal const string RuleEntityDataSourceStaticFilters = "entity-data-source-static-filters";
	internal const string RuleHandlerAttributeChangeUnscopedWrite = "handler-attribute-change-unscoped-write";
	internal const string RuleUndefinedSectionCall = "undefined-section-call";
	internal const string RuleDesignerUnsafeFactoryStatement = "designer-unsafe-factory-statement";
	internal const string RuleDesignerUnsafeSectionCall = "designer-unsafe-section-call";
	internal const string DesignerSafetySummary =
		"Web page lint warns about extra factory-body statements and rejects direct section calls "
		+ "to factory declarations removed by Designer saves. Keep helpers in client modules "
		+ "declared in SCHEMA_DEPS/SCHEMA_ARGS; see get-guidance shared-client-logic. ";
	private const string DesignerSafeHelperAdvice =
		"Move the helper to a client module listed in SCHEMA_DEPS, bind its argument in SCHEMA_ARGS, "
		+ "and call it from the preserved section (MCP guide: shared-client-logic).";

	#endregion

	#region Public API

	/// <summary>
	/// Walks the AST once and accumulates findings for every rule that triggers.
	/// </summary>
	public static IReadOnlyList<PageBodyLintFinding> Lint(Script ast) => Lint(ast, PageLintOptions.Default);

	/// <summary>
	/// <see cref="Lint(Script)"/> with the inputs only some callers have: the documented request names, the page's
	/// object, the client modules the page imports, and whether the report is capped.
	/// </summary>
	public static IReadOnlyList<PageBodyLintFinding> Lint(Script ast, PageLintOptions options) {
		if (ast is null) {
			return Array.Empty<PageBodyLintFinding>();
		}
		options ??= PageLintOptions.Default;
		LintFindingBudget budget = new(options.Uncapped);
		Visit(ast, default, depth: 0, budget);
		HashSet<Node> factories = new(NodeReferenceComparer.Instance);
		CollectFactoryFunctions(ast, factories, depth: 0);
		HashSet<Node> sections = new(NodeReferenceComparer.Instance);
		CollectSectionProperties(ast, factories, sections, depth: 0);
		CheckUndefinedSectionCalls(ast, factories, sections, budget);
		CheckCodeQuality(sections, options, budget);
		CheckDesignerReadonlyBindings(factories, budget);
		CheckPageConfig(ast, factories, options, budget);
		CheckFieldChangeSaves(ast, factories, options, budget);
		budget.AppendSummaries();
		return budget.Findings;
	}

	/// <summary>
	/// Renders a list of <see cref="LintSeverity.Error"/> findings into the canonical
	/// agent-facing error string. Mirrors <see cref="PageBodySyntaxValidator.FormatError"/>'s
	/// wire format so consumers see a consistent shape across the syntax / lint stages.
	/// </summary>
	public static string FormatErrors(IReadOnlyList<PageBodyLintFinding> errors) {
		if (errors is null || errors.Count == 0) {
			throw new ArgumentException(
				"FormatErrors is only meaningful when at least one error finding is present.",
				nameof(errors));
		}
		string lines = string.Join("; ", errors.Select(FormatFinding));
		return $"Page body lint failed: {lines}. The body was NOT sent to Creatio.";
	}

	/// <summary>
	/// Canonical operator-facing rendering of a single lint finding —
	/// <c>line {Line}, column {Column}: {Rule} — {Message}</c>. Centralised so the
	/// wire format stays stable across every call site (the linter's own
	/// FormatErrors, the per-warning lists rendered by PageUpdateTool / PageSyncTool /
	/// PageValidateTool) — drift between sites would silently change what tests
	/// and operators key on.
	/// </summary>
	public static string FormatFinding(PageBodyLintFinding finding) =>
		$"line {finding.Line}, column {finding.Column}: {finding.Rule} — {finding.Message}";

	#endregion

	#region AST traversal

	// AST traversal depth cap: prevents StackOverflowException on adversarial
	// or LLM-truncated bodies with extreme bracket nesting that Acornima's
	// stack-guarded parser accepts (it reports a clean AST) but a naive
	// recursive visitor would crash on. A .NET StackOverflowException cannot
	// be caught, so the MCP server process would die mid-call. The cap maps
	// the overflow into a blocking lint finding instead.
	internal const int MaxAstDepth = 1000;

	// Per-recursion context propagated to children to bound rule scopes.
	// The flags are orthogonal — each addresses one rule's scoping problem.
	// `EnclosingPropertyKey` is DIFFERENT from the other three: it is NOT
	// propagated through the subtree, only set for the exact node that is a
	// property's `Value` (recomputed to null on every other edge — see
	// ComputeChildContext) — it answers "which property, if any, owns ME
	// directly", not "am I anywhere under property X".
	private readonly record struct VisitContext(
		bool InsideValidators,
		bool InsideConverters,
		bool EnclosingFunctionIsValidatorInstance,
		string EnclosingPropertyKey);

	private static void Visit(Node node, VisitContext ctx, int depth, LintFindingBudget budget) {
		if (depth > MaxAstDepth) {
			//Every sibling at the cap would otherwise repeat this same finding, so it goes through
			//the budget like every other rule.
			budget.TryAdd(RuleBodyTooDeeplyNested, LintSeverity.Error,
				node.Location.Start.Line, node.Location.Start.Column + 1,
				() => $"Page body AST exceeds the safe traversal depth ({MaxAstDepth}). The lint pass refuses to walk further to avoid a StackOverflowException that would kill the MCP server process.");
			return;
		}
		switch (node) {
			case ObjectExpression obj:
				CheckSchemaSectionShapes(obj, budget);
				CheckEntityDataSourceStaticFilters(obj, ctx, budget);
				CheckUnscopedAttributeChangeHandler(obj, depth, budget);
				break;
			case Property prop:
				CheckProperty(prop, ctx, budget);
				break;
			case CallExpression call:
				CheckCallExpression(call, ctx, budget);
				break;
			case ReturnStatement ret:
				CheckReturnStatement(ret, ctx, budget);
				break;
		}
		foreach (Node child in node.ChildNodes) {
			VisitContext childCtx = ComputeChildContext(node, child, ctx);
			Visit(child, childCtx, depth + 1, budget);
		}
	}

	// Compute the VisitContext for `child` when descending from `parent`.
	// Three rules currently depend on context:
	//   1) `validator-bad-return-literal` (CheckReturnStatement) fires only
	//      when `EnclosingFunctionIsValidatorInstance` is true — i.e. the
	//      nearest enclosing function IS the validator-instance function
	//      (the function returned by `validator: function(...) { return fn; }`).
	//      Returns inside nested helpers or `.filter(...)` callbacks must not
	//      be flagged because they belong to the helper/callback, not the
	//      validator contract.
	//   2) `converter-fetch-call` (CheckCallExpression) fires on `fetch(...)`
	//      anywhere under `converters` — `InsideConverters` is sufficient
	//      because the anti-pattern is render-time HTTP regardless of
	//      function nesting depth.
	//   3) `handler-uses-context-execute-request` and
	//      `handler-process-without-scopes` (CheckCallExpression) have no
	//      schema-section gate — handler dispatch is the same in any deployed
	//      page-body location.
	// `params-empty` and `crt-prefix-reserved` are now driven directly off
	// the validators/converters ObjectExpression in CheckSchemaSectionShape
	// (direct-child walk), not through this context — see the comments on
	// CheckValidatorParamsEmptyOnDirectEntries / CheckConvertersDirectKeys.
	private static VisitContext ComputeChildContext(Node parent, Node child, VisitContext currentCtx) {
		if (parent is Property prop && ReferenceEquals(child, prop.Value)) {
			string key = TryGetStaticPropertyName(prop);
			if (key == "validators") {
				return currentCtx with { InsideValidators = true, EnclosingFunctionIsValidatorInstance = false, EnclosingPropertyKey = key };
			}
			if (key == "converters") {
				return currentCtx with { InsideConverters = true, EnclosingPropertyKey = key };
			}
			return currentCtx with { EnclosingPropertyKey = key };
		}
		// Identify the validator-instance function: the IFunction that is the
		// `Argument` of a `return` statement (so the enclosing factory's body
		// `return function(value) { ... }` shape is matched). Whenever we
		// descend INTO any IFunction node inside the validators subtree we
		// recompute the flag from scratch — `true` only if the parent
		// transition is a ReturnStatement.Argument transition, otherwise
		// `false`. This handles:
		//   - The factory itself (descended via Property -> IFunction): false.
		//   - The validator-instance (descended via ReturnStatement -> IFunction): true.
		//   - A nested helper declared in the factory body (e.g.
		//     `function isEmpty(v) { ... }` or `[].filter(function(i){...})`):
		//     false, because its parent is a BlockStatement / CallExpression,
		//     not a ReturnStatement.Argument.
		// Non-IFunction children keep the parent's flag — recursion into the
		// body, params, etc. inherits whichever scope we're currently in.
		if (currentCtx.InsideValidators && child is IFunction) {
			bool isValidatorInstance = parent is ReturnStatement ret
				&& ReferenceEquals(child, ret.Argument);
			return currentCtx with { EnclosingFunctionIsValidatorInstance = isValidatorInstance, EnclosingPropertyKey = null };
		}
		return currentCtx with { EnclosingPropertyKey = null };
	}

	#endregion

	#region Undefined section calls

	private const string FetchGlobalName = "fetch";

	// The blocking `undefined-section-call` rule may only reject a bare call when the callee is
	// genuinely absent, so the catalog of names the runtime supplies has to be explicit and
	// complete rather than a short sample. It is split by the runtime that provides each name, so
	// a future addition lands in the right group and stays reviewable. A name missing from here
	// turns a working page into a rejected write, which is why the groups err on the wide side.

	// ECMAScript: the global object's own properties per the language specification.
	private static readonly string[] EcmaScriptGlobals = [
		"AggregateError", "Array", "ArrayBuffer", "Atomics", "BigInt", "BigInt64Array", "BigUint64Array",
		"Boolean", "DataView", "Date", "decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent",
		"Error", "escape", "eval", "EvalError", "FinalizationRegistry", "Float32Array", "Float64Array",
		"Function", "globalThis", "Infinity", "Int16Array", "Int32Array", "Int8Array", "Intl", "isFinite",
		"isNaN", "JSON", "Map", "Math", "NaN", "Number", "Object", "parseFloat", "parseInt", "Promise",
		"Proxy", "RangeError", "ReferenceError", "Reflect", "RegExp", "Set", "SharedArrayBuffer", "String",
		"Symbol", "SyntaxError", "TypeError", "Uint16Array", "Uint32Array", "Uint8Array", "Uint8ClampedArray",
		"undefined", "unescape", "URIError", "WeakMap", "WeakRef", "WeakSet"
	];

	// Browser: names a Freedom UI page runs against in the host document. Kept to what page code
	// realistically calls or reads; the probe that rejected `alert`, `btoa` and `queueMicrotask`
	// was pointing at exactly this gap.
	private static readonly string[] BrowserGlobals = [
		"AbortController", "AbortSignal", "alert", "atob", "Audio", "Blob", "btoa", "cancelAnimationFrame",
		"cancelIdleCallback", "clearInterval", "clearTimeout", "confirm", "console", "crypto", "CSS",
		"CustomEvent", "document", "DOMParser", "Element", "Event", "EventSource", "EventTarget", "File",
		"FileReader", "FormData", "getComputedStyle", FetchGlobalName, "Headers", "history", "HTMLElement",
		"Image", "IntersectionObserver", "localStorage", "location", "matchMedia", "MutationObserver",
		"navigator", "Node", "Notification", "parent", "performance", "prompt", "queueMicrotask",
		"requestAnimationFrame", "requestIdleCallback", "Request", "ResizeObserver", "Response", "screen",
		"self", "sessionStorage", "setInterval", "setTimeout", "structuredClone", "TextDecoder",
		"TextEncoder", "top", "URL", "URLSearchParams", "WebSocket", "window", "Worker", "XMLHttpRequest",
		"createImageBitmap", "setImmediate", "reportError",
		// The Window object's own methods and properties, callable bare because Window IS the global object.
		// A page calling `open()`, `close()`, `postMessage()` or `addEventListener()` was rejected outright
		// before these were listed - the same gap `alert`/`btoa`/`queueMicrotask` came from, one level up:
		// the earlier groups listed constructors and free functions but not the Window instance members.
		"addEventListener", "removeEventListener", "dispatchEvent", "open", "close", "closed", "postMessage",
		"focus", "blur", "print", "stop", "scroll", "scrollTo", "scrollBy", "moveBy", "moveTo", "resizeBy",
		"resizeTo", "getSelection", "innerWidth", "innerHeight", "outerWidth", "outerHeight", "scrollX",
		"scrollY", "pageXOffset", "pageYOffset", "screenX", "screenY", "screenLeft", "screenTop",
		"devicePixelRatio", "frameElement", "frames", "length", "name", "origin", "opener", "isSecureContext",
		"customElements", "indexedDB", "caches", "visualViewport", "reportError"
	];

	// AMD: a Freedom UI page body is an AMD module, so the loader's own names are always in scope.
	private static readonly string[] AmdGlobals = ["define", "require", "requirejs"];

	// Creatio: the platform namespaces a page body may reach without declaring them.
	private static readonly string[] CreatioGlobals = ["BPMSoft", "crt", "Ext", "sdk", "Terrasoft"];

	internal static readonly IReadOnlyCollection<string> KnownRuntimeGlobals =
		new HashSet<string>(
			EcmaScriptGlobals.Concat(BrowserGlobals).Concat(AmdGlobals).Concat(CreatioGlobals),
			StringComparer.Ordinal);

	// The names above answer "does the runtime supply this?", which is NOT the question a bare call
	// asks. `innerWidth` and `caches` exist and are not functions, and `Map` and `Promise` are functions
	// that throw when called without `new`; treating the whole catalog as callable let `innerWidth()`
	// and `Map()` through lint and fail at runtime with a TypeError. These are the catalog entries that
	// a bare `name()` must never satisfy - value properties, namespace objects, and constructors the
	// language requires `new` for.
	private static readonly string[] NonCallableGlobalNames = [
		// ECMAScript value properties and namespace objects.
		"Atomics", "globalThis", "Infinity", "Intl", "JSON", "Math", "NaN", "Reflect", "undefined",
		// ECMAScript constructors that throw without `new`.
		"AggregateError", "ArrayBuffer", "BigInt64Array", "BigUint64Array", "DataView",
		"FinalizationRegistry", "Float32Array", "Float64Array", "Int16Array", "Int32Array", "Int8Array",
		"Map", "Promise", "Proxy", "Set", "SharedArrayBuffer", "Uint16Array", "Uint32Array", "Uint8Array",
		"Uint8ClampedArray", "WeakMap", "WeakRef", "WeakSet",
		// Browser host objects and Window value properties.
		"caches", "console", "crypto", "CSS", "customElements", "devicePixelRatio", "document", "closed",
		"frameElement", "frames", "history", "indexedDB", "innerHeight", "innerWidth", "isSecureContext",
		"length", "localStorage", "location", "name", "navigator", "opener", "origin", "outerHeight",
		"outerWidth", "pageXOffset", "pageYOffset", "parent", "performance", "screen", "screenLeft",
		"screenTop", "screenX", "screenY", "scrollX", "scrollY", "self", "sessionStorage", "top",
		"visualViewport", "window",
		// Browser constructors that throw without `new`, plus the DOM interface objects a page reads
		// off but never calls.
		"AbortController", "AbortSignal", "Audio", "Blob", "CustomEvent", "DOMParser", "Element", "Event",
		"EventSource", "EventTarget", "File", "FileReader", "FormData", "Headers", "HTMLElement", "Image",
		"IntersectionObserver", "MutationObserver", "Node", "Notification", "Request", "ResizeObserver",
		"Response", "URL", "URLSearchParams", "WebSocket", "Worker", "XMLHttpRequest",
		// Creatio and AMD namespace objects. `define`, `require` and `requirejs` stay callable.
		"BPMSoft", "crt", "Ext", "sdk", "Terrasoft"
	];

	// What a bare `name()` is allowed to resolve to: the catalog minus everything the runtime supplies
	// as a value rather than as a callable.
	internal static readonly IReadOnlyCollection<string> CallableRuntimeGlobals =
		new HashSet<string>(
			KnownRuntimeGlobals.Except(NonCallableGlobalNames, StringComparer.Ordinal),
			StringComparer.Ordinal);

	// Known, but not callable: reported with its own message, because "you did not declare this" is
	// simply false for `innerWidth()` and would send the author looking for a missing helper.
	internal static readonly IReadOnlyCollection<string> NonCallableRuntimeGlobals =
		new HashSet<string>(
			KnownRuntimeGlobals.Intersect(NonCallableGlobalNames, StringComparer.Ordinal),
			StringComparer.Ordinal);

	// One finding per distinct callee name, and at most this many names. An LLM-truncated body can
	// repeat the same broken call thousands of times; without a bound, FormatErrors concatenated
	// every occurrence into a multi-megabyte string that no MCP client can use. Names past the cap
	// are replaced by a single summary finding that states how many were left out, so the response
	// stays bounded without pretending the rest do not exist.
	//
	// Must stay BELOW MaxFindingsPerRule. This cap is what makes the rule's own count of listed names
	// agree with what the report shows: a name cleared here is always given a slot by the shared
	// budget, so the summary's "N distinct name(s) are listed above" cannot overstate. Raising it past
	// the per-rule cap would silently break that agreement.
	internal const int MaxUndefinedSectionCallNames = 20;

	// How many DISTINCT omitted names the summary keeps before its count saturates. The names are never
	// printed, only counted, so retaining every one of them buys nothing and costs megabytes on a generated
	// page.
	internal const int MaxTrackedOmittedNames = 200;

	// Ceiling on findings of one rule. A page with thousands of offending entries produced a report measured
	// in hundreds of kilobytes - unreadable, and the caller only ever fixes the first few before re-running.
	internal const int MaxFindingsPerRule = 50;

	// Ceiling on the WARNING part of the report, across rules. AST depth bounds how deep the walk goes,
	// not how WIDE the body is: a generated page can trip several rules thousands of times each, and
	// per-rule caps alone still let the response grow with the number of rules that happen to fire.
	// Errors are deliberately exempt: an Error blocks the write, so dropping one to keep the report small
	// turns a page the platform rejects into a page that saves clean. Errors stay bounded by the per-rule
	// cap instead.
	internal const int MaxFindingsTotal = 150;

	/// <summary>
	/// The single sink every rule writes through. A rule RESERVES a slot before its message is built, so a
	/// wide body cannot allocate the long interpolated strings it will never show; what does not fit is
	/// counted and collapses into one summary finding per rule.
	/// </summary>
	private sealed class LintFindingBudget(bool uncapped = false) {

		/// <summary>True for <c>lint-page</c>, which hands every finding to its caller.</summary>
		public bool Uncapped => uncapped;

		private readonly List<PageBodyLintFinding> _findings = new();
		private readonly Dictionary<string, int> _reported = new(StringComparer.Ordinal);
		private readonly Dictionary<string, SuppressedRuleCount> _suppressed = new(StringComparer.Ordinal);
		private readonly List<string> _suppressedOrder = new();

		public IReadOnlyList<PageBodyLintFinding> Findings => _findings;

		/// <summary>
		/// Claims a slot for one finding of <paramref name="rule"/>, or counts it as suppressed.
		/// A <see cref="LintSeverity.Error"/> only has to fit under its own rule's cap: the overall
		/// ceiling exists to keep an advisory report readable, and applying it to an Error would let a
		/// wide body full of warnings hide the finding that blocks the write.
		/// </summary>
		private bool TryReserve(string rule, LintSeverity severity, int line, int column){
			_reported.TryGetValue(rule, out int reported);
			if (uncapped) {
				_reported[rule] = reported + 1;
				return true;
			}
			bool fitsOverall = severity == LintSeverity.Error || _findings.Count < MaxFindingsTotal;
			if (!fitsOverall || reported >= MaxFindingsPerRule) {
				RecordSuppressed(rule, severity, line, column);
				return false;
			}
			_reported[rule] = reported + 1;
			return true;
		}

		/// <summary>Adds a finding whose slot was already claimed with <see cref="TryReserve"/>.</summary>
		private void AddReserved(string rule, LintSeverity severity, int line, int column, string message,
			IReadOnlyDictionary<string, object> data = null) =>
			_findings.Add(new PageBodyLintFinding(rule, severity, line, column, message, data));

		/// <summary>
		/// Reserves and adds in one step. <paramref name="message"/> is a factory on purpose: it runs only
		/// when the finding is actually kept.
		/// </summary>
		public void TryAdd(string rule, LintSeverity severity, int line, int column,
			Func<string> message){
			if (TryReserve(rule, severity, line, column)) {
				AddReserved(rule, severity, line, column, message());
			}
		}

		/// <summary>
		/// <see cref="TryAdd(string, LintSeverity, int, int, Func{string})"/> for a finding that carries
		/// <see cref="PageBodyLintFinding.Data"/>; both factories run only when the finding is kept.
		/// </summary>
		public void TryAdd(string rule, LintSeverity severity, int line, int column,
			Func<string> message, Func<IReadOnlyDictionary<string, object>> data){
			if (TryReserve(rule, severity, line, column)) {
				AddReserved(rule, severity, line, column, message(), data());
			}
		}

		/// <summary>Adds a finding at a node's start.</summary>
		public void TryAdd(string rule, Node at, Func<string> message,
			Func<IReadOnlyDictionary<string, object>> data = null) =>
			TryAdd(rule, LintSeverity.Warning, at.Location.Start.Line, at.Location.Start.Column + 1, message,
				data ?? (() => null));

		/// <summary>Counts one finding that will not be shown, and remembers where it sat.</summary>
		private void RecordSuppressed(string rule, LintSeverity severity, int line, int column){
			if (_suppressed.TryGetValue(rule, out SuppressedRuleCount existing)) {
				_suppressed[rule] = existing with {Count = existing.Count + 1, Line = line, Column = column};
				return;
			}
			_suppressedOrder.Add(rule);
			_suppressed[rule] = new SuppressedRuleCount(severity, 1, line, column);
		}

		/// <summary>
		/// Appends one counted summary per rule that had findings suppressed. Rules that render their own
		/// summary - `undefined-section-call` counts DISTINCT names, not occurrences - are skipped here so
		/// the report never carries two summaries for the same rule.
		/// </summary>
		public void AppendSummaries(){
			foreach (string rule in _suppressedOrder) {
				if (SelfSummarisingRules.Contains(rule)) {
					continue;
				}
				SuppressedRuleCount suppressed = _suppressed[rule];
				_reported.TryGetValue(rule, out int reported);
				//A rule that first fired after the report was already full has nothing "listed above",
				//so saying "past the first 0" would send the reader looking for entries that are not there.
				string message = reported > 0
					? $"{suppressed.Count} further `{rule}` finding(s) past the first {reported} were "
						+ "omitted from this report; fix the listed ones and re-run validate-page to see "
						+ "the rest."
					: $"{suppressed.Count} `{rule}` finding(s) were omitted from this report, which had "
						+ "already reached its overall size limit; fix the listed findings and re-run "
						+ "validate-page to see these.";
				_findings.Add(new PageBodyLintFinding(
					Rule: rule,
					Severity: suppressed.Severity,
					Line: suppressed.Line,
					Column: suppressed.Column,
					Message: message));
			}
		}

	}

	/// <summary>How many findings of one rule were dropped, and where the last of them sat.</summary>
	private readonly record struct SuppressedRuleCount(
		LintSeverity Severity,
		int Count,
		int Line,
		int Column);

	// Rules that render their own summary line, so the shared budget must not add a second one.
	private static readonly IReadOnlyCollection<string> SelfSummarisingRules =
		new HashSet<string>([RuleUndefinedSectionCall], StringComparer.Ordinal);

	/// <summary>
	/// How a bare callee name resolved against the scope chain.
	/// </summary>
	private enum BindingResolution {

		/// <summary>Bound to a value that is there by the time the call runs.</summary>
		Usable,

		/// <summary>
		/// The binding exists, but nothing guarantees a value was stored in it before the section that
		/// calls it runs - a conditional declaration, a declaration without an initializer, or a binding
		/// assigned only after the factory returned. The call throws a TypeError at runtime.
		/// </summary>
		DeclaredButNotInitialized,

		/// <summary>The binding exists now, but a Page Designer save removes its declaration.</summary>
		RemovedByDesigner,

		/// <summary>No binding of that name in any enclosing scope.</summary>
		Undeclared

	}

	/// <summary>
	/// A lexical scope and its chain of enclosing scopes. Resolution walks outwards, so a name
	/// declared in a sibling or nested function is invisible here - which is the whole point: a
	/// single flat name set made the rule accept `missingHelper()` as soon as ANY unrelated
	/// function in the body happened to declare that name.
	///
	/// Each binding also carries whether it is DEFINITELY INITIALIZED: `if (false) { function h(){} }`
	/// and `let h;` both put the name in scope while leaving it `undefined`, so a handler calling `h()`
	/// throws a TypeError. Definite initialization is demanded only once resolution leaves the function
	/// that contains the call: inside one function body the statements really do run in order before
	/// the call (`if (true) { var later = fn; } later();`), whereas a handler returned by the factory
	/// runs long after the factory body finished, so whatever the factory left uninitialized stays so.
	/// </summary>
	private sealed class LexicalScope {

		//Name -> definitely initialized before the enclosing function finished.
		private readonly Dictionary<string, bool> _names = new(StringComparer.Ordinal);
		private readonly LexicalScope _parent;
		private HashSet<string> _nestedFunctionAssignments;

		public LexicalScope(LexicalScope parent, bool isFunctionBoundary = false,
			bool designerRemovesDeclarations = false){
			_parent = parent;
			IsFunctionBoundary = isFunctionBoundary;
			DesignerRemovesDeclarations = designerRemovesDeclarations;
		}

		/// <summary>True for declarations outside the page's preserved sections.</summary>
		public bool DesignerRemovesDeclarations { get; }

		/// <summary>True when this scope belongs to a function, so leaving it crosses a call boundary.</summary>
		public bool IsFunctionBoundary { get; }

		/// <summary>
		/// The names this function's body assigns from inside a nested function of its own. They are
		/// collected up front, because whether such an assignment has run by the time a section calls the
		/// name does not follow from where the assignment sits in the source.
		/// </summary>
		public IReadOnlyCollection<string> NestedFunctionAssignments => _nestedFunctionAssignments;

		public void RecordNestedFunctionAssignments(HashSet<string> names){
			_nestedFunctionAssignments = names;
		}

		/// <summary>Whether a bare var declaration reuses a preserved AMD parameter.</summary>
		public bool IsPreservedParameter(string name) => DesignerRemovesDeclarations
			&& IsFunctionBoundary && _parent is not null && _parent._names.ContainsKey(name);

		public void Declare(string name, bool definitelyInitialized){
			if (string.IsNullOrEmpty(name)) {
				return;
			}
			//A name declared twice (`var h; var h = fn;`) is usable as soon as ANY of its declarations
			//initializes it, so the flags merge with OR rather than the last one winning.
			_names[name] = definitelyInitialized
				|| (_names.TryGetValue(name, out bool existing) && existing);
		}

		/// <summary>
		/// Records that an assignment stored a value into an already-declared binding, wherever in the
		/// chain it was declared (`let h; h = () =&gt; 1;` in a factory body).
		/// </summary>
		public void MarkInitialized(string name){
			for (LexicalScope scope = this; scope is not null; scope = scope._parent) {
				if (scope._names.ContainsKey(name)) {
					scope._names[name] = true;
					return;
				}
			}
		}

		public BindingResolution Resolve(string name){
			bool crossedFunctionBoundary = false;
			for (LexicalScope scope = this; scope is not null; scope = scope._parent) {
				if (scope._names.TryGetValue(name, out bool definitelyInitialized)) {
					if (crossedFunctionBoundary && !definitelyInitialized) {
						return BindingResolution.DeclaredButNotInitialized;
					}
					return scope.DesignerRemovesDeclarations
						? BindingResolution.RemovedByDesigner : BindingResolution.Usable;
				}
				if (scope.IsFunctionBoundary) {
					crossedFunctionBoundary = true;
				}
			}
			return BindingResolution.Undeclared;
		}

	}

	// The directive that switches a script or a function body into strict mode.
	private const string UseStrictDirective = "use strict";

	/// <summary>
	/// Where an omitted occurrence sat. The summary finding reports only a position, so an omitted
	/// call must not cost a whole finding with its interpolated message.
	/// </summary>
	private readonly record struct OmittedCallLocation(int Line, int Column);

	/// <summary>
	/// Accumulates the rule's findings so the dedupe and the cap apply across the whole walk. Uncapped
	/// (<c>lint-page</c>) reports every distinct name; the cap applies to validate-page and the save paths only.
	/// </summary>
	private sealed class UndefinedCallBudget(bool uncapped = false) {

		private readonly HashSet<string> _omitted = new(StringComparer.Ordinal);
		private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

		public int OmittedNameCount => _omitted.Count;

		/// <summary>True when distinct omitted names stopped being tracked, so the count is a floor.</summary>
		public bool OmittedNameCountIsFloor { get; private set; }

		public int OmittedOccurrenceCount { get; private set; }

		public int ReportedNameCount => _reported.Count;

		/// <summary>Where the last omitted occurrence sat; the summary finding reports that position.</summary>
		public OmittedCallLocation? LastOmitted { get; private set; }

		/// <summary>Keeps the position of an omitted occurrence, and nothing else.</summary>
		public void RecordOmitted(int line, int column){
			LastOmitted = new OmittedCallLocation(line, column);
		}

		/// <summary>Returns true when this occurrence must become a finding of its own.</summary>
		public bool ShouldReport(string name){
			if (_reported.Contains(name)) {
				OmittedOccurrenceCount++;
				return false;
			}
			if (!uncapped && _reported.Count >= MaxUndefinedSectionCallNames) {
				// Bounded on purpose. This set exists only to count DISTINCT omitted names for the one summary
				// line, and a generated page can carry tens of thousands of them: 50,000 distinct names retained
				// about 2.94 MB and 100,000 about 6.07 MB while the response still returned 21 findings. Past the
				// sample the count saturates and the summary says so, instead of the report's memory growing with
				// input it never prints.
				if (_omitted.Count < MaxTrackedOmittedNames || _omitted.Contains(name)) {
					_omitted.Add(name);
				} else {
					OmittedNameCountIsFloor = true;
				}
				OmittedOccurrenceCount++;
				return false;
			}
			_reported.Add(name);
			return true;
		}

	}

	/// <summary>
	/// Reference identity for AST nodes, so an anchor set holds the exact nodes the walk produced.
	/// </summary>
	private sealed class NodeReferenceComparer : IEqualityComparer<Node> {

		public static readonly NodeReferenceComparer Instance = new();

		public bool Equals(Node x, Node y) => ReferenceEquals(x, y);

		public int GetHashCode(Node obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);

	}

	/// <summary>
	/// Everything one undefined-call scan needs besides the current scope: the runtime-global root the
	/// AMD factory inherits INSTEAD of the script scope, the factory functions themselves, the section
	/// properties of the object each factory returns, and the output sinks.
	/// </summary>
	private sealed record SectionScanState(
		LexicalScope GlobalScope,
		HashSet<Node> FactoryFunctions,
		HashSet<Node> SectionProperties,
		LintFindingBudget FindingBudget,
		UndefinedCallBudget DistinctNameBudget);

	private const string DefineGlobalName = "define";

	// The page-schema sections the rule guards. A property of one of these names is a section ONLY
	// when it is a direct property of the object the factory returns - see CollectSectionProperties.
	private static readonly string[] SectionPropertyNames = ["handlers", "converters", "validators"];

	private static void CheckUndefinedSectionCalls(Script ast, HashSet<Node> factories, HashSet<Node> sections,
		LintFindingBudget budget) {
		//Two roots, not one. Seeding script-level user declarations into the single root the AMD
		//factory inherits let a helper declared OUTSIDE `define(...)` satisfy a handler call - the
		//exact shape this rule exists to catch, because Page Designer can keep the handler entry and
		//drop the outer declaration. The factory chains to the runtime globals only.
		LexicalScope globalScope = new(null);
		foreach (string global in CallableRuntimeGlobals) {
			globalScope.Declare(global, definitelyInitialized: true);
		}
		LexicalScope scriptScope = new(globalScope);
		bool strict = HasUseStrictDirective(ast.Body);
		DeclareHoistedNames(ast, scriptScope, depth: 0, strict, atStatementLevel: true,
			unconditional: true);
		DeclareBlockNames(ast.Body, scriptScope, depth: 0, assignmentsAlwaysRun: true);
		CheckDesignerUnsafeFactoryStatements(factories, budget);
		SectionScanState state = new(globalScope, factories, sections, budget, new UndefinedCallBudget(budget.Uncapped));
		ScanForUndefinedSectionCalls(ast, scriptScope, insideSection: false, depth: 0, strict,
			unconditional: true, state);
		if (state.DistinctNameBudget.OmittedOccurrenceCount > 0
			&& state.DistinctNameBudget.LastOmitted.HasValue) {
			OmittedCallLocation lastOmitted = state.DistinctNameBudget.LastOmitted.Value;
			//Through the shared budget like every other finding, so the report's own accounting stays
			//consistent. The summary is an Error, which the overall ceiling does not apply to.
			budget.TryAdd(RuleUndefinedSectionCall, LintSeverity.Error, lastOmitted.Line,
				lastOmitted.Column, () => BuildOmittedSummaryMessage(state.DistinctNameBudget));
		}
	}

	private static void CheckDesignerUnsafeFactoryStatements(HashSet<Node> factories,
		LintFindingBudget budget) {
		foreach (Node factory in factories) {
			if (factory is not IFunction {Body: BlockStatement body}) {
				continue;
			}
			foreach (Statement statement in body.Body) {
				if (statement is ReturnStatement {Argument: ObjectExpression}) {
					continue;
				}
				budget.TryAdd(RuleDesignerUnsafeFactoryStatement, LintSeverity.Warning,
					statement.Location.Start.Line, statement.Location.Start.Column + 1,
					() => "Page Designer regenerates the page factory and removes statements outside "
						+ "its SCHEMA_* regions. Keep only return { ... } in the factory body. "
						+ DesignerSafeHelperAdvice);
			}
		}
	}

	/// <summary>
	/// Collects the function arguments of every `define(...)` call - the AMD factories whose scope must
	/// NOT inherit script-level user declarations.
	/// </summary>
	private static void CollectFactoryFunctions(Node node, HashSet<Node> factories, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		if (node is CallExpression {Callee: Identifier {Name: DefineGlobalName}} call) {
			foreach (Node argument in call.Arguments) {
				if (argument is IFunction) {
					factories.Add(argument);
				}
			}
		}
		foreach (Node child in node.ChildNodes) {
			CollectFactoryFunctions(child, factories, depth + 1);
		}
	}

	/// <summary>
	/// Collects the page-schema section properties: the `handlers` / `converters` / `validators`
	/// properties of the object literal a factory RETURNS. Matching the names anywhere in the tree
	/// instead turned ordinary nested metadata such as `{ handlers: { run: () =&gt; cb() } }` into a
	/// section and blocked pages that run correctly.
	///
	/// When the body carries no `define(...)` factory at all - nothing upstream of the linter requires
	/// one - the same return-anchored rule is applied to every function in the body, so the rule keeps
	/// working on a bare module without falling back to the name-anywhere match. The fallback is decided
	/// for the WHOLE body: one `define(...)` anywhere is enough to scope discovery to factories only.
	///
	/// Only a `return` that is a direct statement of the function body is an anchor. A page schema
	/// returned from inside an `if` or a `try` is therefore not discovered, the same silent gap as a
	/// factory that returns a variable rather than an object literal.
	/// </summary>
	private static void CollectSectionProperties(Node node, HashSet<Node> factories,
		HashSet<Node> sections, int depth) {
		if (node is null || depth > MaxAstDepth) {
			//Past the traversal cap the rule simply finds no sections there, so it reports nothing
			//rather than reporting wrongly; the same body already gets a blocking
			//`body-too-deeply-nested` finding from the main walk.
			return;
		}
		if (node is IFunction function && (factories.Count == 0 || factories.Contains(node))) {
			CollectReturnedSectionProperties(function, sections);
		}
		foreach (Node child in node.ChildNodes) {
			CollectSectionProperties(child, factories, sections, depth + 1);
		}
	}

	private static void CollectReturnedSectionProperties(IFunction function, HashSet<Node> sections) {
		foreach (ObjectExpression returned in ReturnedObjectLiterals(function)) {
			AddSectionProperties(returned, sections);
		}
	}

	/// <summary>
	/// The object literals a factory returns from its own top-level block: `return { ... }`, `return schema` after
	/// `const schema = { ... }`, or an arrow's expression body `() => ({ ... })` (a shape Page Designer emits).
	/// </summary>
	internal static IEnumerable<ObjectExpression> ReturnedObjectLiterals(IFunction function) {
		if (function.Body is ObjectExpression conciseBody) {
			yield return conciseBody;
			yield break;
		}
		if (function.Body is not BlockStatement body) {
			yield break;
		}
		foreach (Statement statement in body.Body) {
			if (statement is not ReturnStatement {Argument: not null} returnStatement) {
				continue;
			}
			ObjectExpression returned = returnStatement.Argument as ObjectExpression
				?? (returnStatement.Argument is Identifier returnedName
					? FindObjectLiteralDeclaration(body, returnedName.Name)
					: null);
			if (returned is not null) {
				yield return returned;
			}
		}
	}

	/// <summary>
	/// The object literal a direct `const`/`let`/`var` statement of this block assigned to
	/// <paramref name="name"/> - the `const schema = { handlers: [...] }; return schema;` shape. A
	/// declaration that gets its value any other way (a call result, a spread of another variable, an
	/// assignment written separately from the declaration) is not followed: the rule then finds no
	/// sections and stays silent, which is the same documented gap as a nested `return`.
	/// </summary>
	private static ObjectExpression FindObjectLiteralDeclaration(BlockStatement body, string name) {
		foreach (Statement statement in body.Body) {
			if (statement is not VariableDeclaration declaration) {
				continue;
			}
			foreach (VariableDeclarator declarator in declaration.Declarations) {
				if (declarator is {Id: Identifier {Name: var declared}, Init: ObjectExpression initializer}
					&& string.Equals(declared, name, StringComparison.Ordinal)) {
					return initializer;
				}
			}
		}
		return null;
	}

	private static void AddSectionProperties(ObjectExpression returned, HashSet<Node> sections) {
		foreach (Node element in returned.Properties) {
			if (TryGetEntryProperty(element, out Property property, out string key)
				&& Array.IndexOf(SectionPropertyNames, key) >= 0) {
				sections.Add(property);
			}
		}
	}

	/// <summary>
	/// True when a statement list opens with a "use strict" directive prologue.
	/// </summary>
	private static bool HasUseStrictDirective(in NodeList<Statement> statements) {
		foreach (Statement statement in statements) {
			if (statement is not ExpressionStatement {Expression: StringLiteral literal}) {
				//The prologue ends at the first statement that is not a string literal expression.
				return false;
			}
			if (literal.Value == UseStrictDirective) {
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// True when this function runs in strict mode: its enclosing code already did, or its own body
	/// opens with the directive.
	/// </summary>
	private static bool IsStrictFunction(Node node, bool enclosingStrict) =>
		enclosingStrict
		|| (node is IFunction {Body: BlockStatement body} && HasUseStrictDirective(body.Body));

	private static string BuildOmittedSummaryMessage(UndefinedCallBudget budget) {
		string floorPrefix = budget.OmittedNameCountIsFloor ? "at least " : string.Empty;
		string namesPart = budget.OmittedNameCount > 0
			? $"{floorPrefix}{budget.OmittedNameCount} "
				+ $"further undeclared name(s) past the first {MaxUndefinedSectionCallNames}, and "
			: string.Empty;
		return $"{namesPart}{budget.OmittedOccurrenceCount} further call site(s) of undeclared "
			+ $"identifiers were omitted from this report; {budget.ReportedNameCount} distinct name(s) "
			+ "are listed above. Fix the listed ones and re-run validate-page to see the rest.";
	}

	/// <summary>
	/// Declares everything hoisted into one function-level scope: `var` names and function
	/// declarations, found through nested blocks but NOT through nested functions, whose own
	/// declarations belong to their own scope.
	/// </summary>
	private static void DeclareHoistedNames(Node node, LexicalScope scope, int depth, bool strict,
		bool atStatementLevel, bool unconditional) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		//Only a statement list can put code after a return; in an if/else the branches are siblings.
		bool tracksUnreachable = node is Acornima.Ast.Program or BlockStatement or SwitchCase;
		bool afterReturn = false;
		foreach (Node child in node.ChildNodes) {
			if (afterReturn && child is not FunctionDeclaration) {
				//Past a return the binding still hoists, but its initializer never runs, so calling
				//it throws ReferenceError or TypeError. Only a function declaration stays callable.
				continue;
			}
			if (tracksUnreachable && child is ReturnStatement) {
				afterReturn = true;
				continue;
			}
			bool childUnconditional = IsUnconditionalChild(node, child, unconditional);
			if (DeclareHoistedChildName(child, scope, depth, strict, atStatementLevel,
				childUnconditional)) {
				continue;
			}
			DeclareHoistedNames(child, scope, depth + 1, strict, atStatementLevel: false,
				childUnconditional);
		}
	}

	/// <summary>
	/// True when <paramref name="child"/> is reached every time its parent is, so a declaration it
	/// carries really does run. Statements of a block run in order; an `if` whose test is the literal
	/// `true` or `false` takes the one branch the language folds it to. Nothing else is folded - a
	/// loop, a `try`, a `switch` case or an `if` on any other expression leaves its declarations
	/// conditional, which is what makes `if (false) { function helper(){} }` fail closed.
	/// </summary>
	private static bool IsUnconditionalChild(Node parent, Node child, bool parentUnconditional) {
		if (parent is IFunction function && ReferenceEquals(child, function.Body)) {
			//A function body opens its own sequence: it runs from the top whenever the function is
			//called, wherever the function itself was written.
			return true;
		}
		if (!parentUnconditional) {
			return false;
		}
		if (parent is IfStatement ifStatement) {
			bool? test = TryFoldBooleanLiteral(ifStatement.Test);
			if (ReferenceEquals(child, ifStatement.Consequent)) {
				return test == true;
			}
			return ReferenceEquals(child, ifStatement.Alternate) && test == false;
		}
		return parent is Acornima.Ast.Program or BlockStatement;
	}

	private static bool? TryFoldBooleanLiteral(Node test) =>
		test switch {
			Literal {Value: true} => true,
			Literal {Value: false} => false,
			_ => null
		};

	/// <summary>
	/// Declares the hoisted name one child contributes to <paramref name="scope"/>, if any.
	/// Returns true when the child opens a scope of its own, so nothing inside it hoists here and
	/// the caller must not walk into it.
	/// </summary>
	private static bool DeclareHoistedChildName(Node child, LexicalScope scope, int depth, bool strict,
		bool atStatementLevel, bool unconditional) {
		switch (child) {
			case VariableDeclaration {Kind: VariableDeclarationKind.Var} varDeclaration:
				foreach (VariableDeclarator declarator in varDeclaration.Declarations) {
					// A bare var redeclaration does not overwrite an AMD dependency argument.
					if (declarator.Init is null && declarator.Id is Identifier parameter
						&& scope.IsPreservedParameter(parameter.Name)) {
						continue;
					}
					//`var helper;` and a `var helper = fn;` the branch never reaches both leave the
					//binding `undefined`, so only an initializer on a path that always runs counts.
					DeclareBindings(declarator.Id, scope, depth + 1,
						definitelyInitialized: unconditional && declarator.Init is not null);
				}
				return false;
			case FunctionDeclaration {Id: not null} functionDeclaration:
				//In strict code a function declared inside a block belongs to that block, so
				//hoisting it out of one would accept a call that throws ReferenceError at
				//runtime. DeclareBlockNames declares it in its own block scope instead.
				if (!strict || atStatementLevel) {
					//Annex B hoists the NAME out of the block, but only the block actually running
					//stores the function in it - `if (false) { function helper(){} }` leaves
					//`helper` undefined and a handler calling it throws a TypeError.
					scope.Declare(functionDeclaration.Id.Name, definitelyInitialized: unconditional);
				}
				//A function declaration opens its own scope; nothing inside it hoists to here.
				return true;
			case IFunction:
				//Same for a function expression or an arrow: its bindings stay inside it.
				return true;
			default:
				return false;
		}
	}

	/// <summary>
	/// Declares the block-scoped names of one statement list: `let`, `const`, classes, and the
	/// function declarations that are direct statements of this block.
	/// </summary>
	private static void DeclareBlockNames(in NodeList<Statement> statements, LexicalScope scope,
		int depth, bool assignmentsAlwaysRun) {
		bool afterReturn = false;
		foreach (Statement statement in statements) {
			if (afterReturn && statement is not FunctionDeclaration) {
				//Unreachable: the name exists but its initializer never runs, so a handler calling
				//it fails at runtime. A function declaration is the only usable case.
				continue;
			}
			if (statement is ReturnStatement) {
				afterReturn = true;
				continue;
			}
			switch (statement) {
				case VariableDeclaration {
						Kind: VariableDeclarationKind.Let or VariableDeclarationKind.Const
							or VariableDeclarationKind.Using or VariableDeclarationKind.AwaitUsing
					} blockDeclaration:
					foreach (VariableDeclarator declarator in blockDeclaration.Declarations) {
						DeclareBindings(declarator.Id, scope, depth + 1,
							definitelyInitialized: declarator.Init is not null);
					}
					break;
				case FunctionDeclaration {Id: not null} functionDeclaration:
					scope.Declare(functionDeclaration.Id.Name, definitelyInitialized: true);
					break;
				case ClassDeclaration {Id: not null} classDeclaration:
					scope.Declare(classDeclaration.Id.Name, definitelyInitialized: true);
					break;
				case ExpressionStatement {
						Expression: AssignmentExpression {
							Operator: Acornima.Operator.Assignment, Left: Identifier assigned
						}
					}:
					//`let helper; helper = () => 1;` before the return DOES leave a callable binding,
					//so the assignment - not the declaration - is what makes it usable. The same
					//assignment inside a branch that may not run proves nothing about the binding.
					if (assignmentsAlwaysRun) {
						scope.MarkInitialized(assigned.Name);
					}
					break;
			}
		}
	}

	/// <summary>
	/// Declares the names a binding target introduces - and only those. A destructuring key names
	/// the property being read, never a new binding, so `const {alpha: beta} = source` declares
	/// `beta` alone; counting `alpha` as declared is what let a later `alpha()` through unchecked.
	/// </summary>
	private static void DeclareBindings(Node node, LexicalScope scope, int depth,
		bool definitelyInitialized) =>
		VisitBindingNames(node, name => scope.Declare(name, definitelyInitialized), depth);

	/// <summary>
	/// Every name a binding pattern binds - `a`, `{ a, b: c }` (binds `a` and `c`, never the key `b`),
	/// `[a, ...b]`, `a = 1` - handed to <paramref name="bind"/> one by one.
	/// </summary>
	private static void VisitBindingNames(Node node, Action<string> bind, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case Identifier identifier:
				bind(identifier.Name);
				break;
			case ObjectPattern objectPattern:
				foreach (Node property in objectPattern.Properties) {
					//Property.Value is the binding target; a RestElement carries its own.
					VisitBindingNames(property is Property {Value: not null} keyed ? keyed.Value : property,
						bind, depth + 1);
				}
				break;
			case ArrayPattern arrayPattern:
				foreach (Node element in arrayPattern.Elements) {
					VisitBindingNames(element, bind, depth + 1);
				}
				break;
			case AssignmentPattern assignmentPattern:
				VisitBindingNames(assignmentPattern.Left, bind, depth + 1);
				break;
			case RestElement restElement:
				VisitBindingNames(restElement.Argument, bind, depth + 1);
				break;
		}
	}

	/// <summary>Creates function bindings, separating preserved AMD parameters from discarded locals.</summary>
	private static LexicalScope OpenFunctionScope(IFunction function, LexicalScope scope,
		int depth, bool strict, SectionScanState state) {
		//The AMD factory chains to the runtime globals, NOT to the script scope: a helper
		//declared outside `define(...)` is not something the factory's handlers can rely on.
		bool isFactory = state.FactoryFunctions.Contains((Node)function);
		LexicalScope parent = isFactory ? state.GlobalScope : scope;
		// AMD arguments survive in SCHEMA_ARGS; factory declarations do not. Keep those
		// bindings in separate scopes so a discarded local also shadows a safe parameter.
		LexicalScope parameterScope = isFactory ? new(parent) : null;
		LexicalScope functionScope = new(parameterScope ?? parent, isFunctionBoundary: true,
			designerRemovesDeclarations: isFactory);
		//A named function expression can call itself by that name from inside its body.
		if (function.Id is not null) {
			functionScope.Declare(function.Id.Name, definitelyInitialized: true);
		}
		foreach (Node parameter in function.Params) {
			DeclareBindings(parameter, parameterScope ?? functionScope, depth + 1,
				definitelyInitialized: true);
		}
		DeclareHoistedNames(function.Body, functionScope, depth + 1, strict,
			atStatementLevel: true, unconditional: true);
		HashSet<string> nestedAssignments = new(StringComparer.Ordinal);
		CollectNestedFunctionAssignments(function.Body, nestedAssignments, depth + 1,
			insideNestedFunction: false);
		functionScope.RecordNestedFunctionAssignments(nestedAssignments);
		return functionScope;
	}

	/// <summary>
	/// Opens the scope a node introduces, if any, and returns the scope its children see.
	/// </summary>
	private static LexicalScope OpenScope(Node node, LexicalScope scope, int depth, bool strict,
		bool unconditional, SectionScanState state) {
		switch (node) {
			case IFunction function:
				return OpenFunctionScope(function, scope, depth, strict, state);
			case BlockStatement block: {
				LexicalScope blockScope = new(scope,
					designerRemovesDeclarations: scope.DesignerRemovesDeclarations);
				//Reaching a block's scope at all means the block runs, so what it DECLARES is bound
				//either way; whether its assignments to OUTER bindings run is the part that depends
				//on how this block was reached.
				DeclareBlockNames(block.Body, blockScope, depth + 1, unconditional);
				if (scope.IsFunctionBoundary && scope.NestedFunctionAssignments is not null) {
					//This is the body block of the function that owns `scope`, so its `let`/`const`
					//bindings are now in place and the assignments the function's nested functions make
					//can be applied - all of them, before anything inside the body is resolved. Doing it
					//at scan time instead made the verdict depend on where the nested function sits
					//relative to the `return`.
					foreach (string assigned in scope.NestedFunctionAssignments) {
						blockScope.MarkInitialized(assigned);
					}
				}
				return blockScope;
			}
			case SwitchStatement switchStatement: {
				//Every case shares one block scope, so a `let` in case A is visible in case B.
				LexicalScope switchScope = new(scope);
				foreach (SwitchCase switchCase in switchStatement.Cases) {
					//Which case runs is a runtime decision, so an assignment in one proves nothing.
					DeclareBlockNames(switchCase.Consequent, switchScope, depth + 1,
						assignmentsAlwaysRun: false);
				}
				return switchScope;
			}
			case CatchClause catchClause: {
				LexicalScope catchScope = new(scope);
				DeclareBindings(catchClause.Param, catchScope, depth + 1, definitelyInitialized: true);
				return catchScope;
			}
			case ForStatement {Init: VariableDeclaration forInit}:
				return OpenLoopScope(forInit, scope, depth);
			case ForInStatement {Left: VariableDeclaration forInLeft}:
				return OpenLoopScope(forInLeft, scope, depth);
			case ForOfStatement {Left: VariableDeclaration forOfLeft}:
				return OpenLoopScope(forOfLeft, scope, depth);
			case ClassExpression {Id: not null} classExpression: {
				LexicalScope classScope = new(scope);
				classScope.Declare(classExpression.Id.Name, definitelyInitialized: true);
				return classScope;
			}
			default:
				return scope;
		}
	}

	/// <summary>
	/// Collects the names a function body assigns from inside a NESTED function of its own -
	/// `function init(){ helper = () =&gt; 1; }` in a factory that declares `let helper;`.
	///
	/// Such an assignment counts as initialization, with no attempt to decide whether the nested
	/// function is ever called: a factory that assigns its helpers from an `init()` it calls before the
	/// `return` is ordinary page code, and rejecting it would block a page that runs. The rule stays
	/// fail-closed only where the language itself guarantees nothing ran - unreachable code and
	/// branches that may not be taken - which is what the issue asks for.
	///
	/// Two consequences worth stating: a nested function that only assigns the name in a branch still
	/// counts, and a nested function that SHADOWS the name (declaring its own `helper` before assigning
	/// it) marks the outer binding too, because the walk records names rather than resolving them.
	/// Both leave the rule silent on a page that may fail at runtime, which is the safe direction for a
	/// finding that blocks the write.
	/// </summary>
	private static void CollectNestedFunctionAssignments(Node node, HashSet<string> names, int depth,
		bool insideNestedFunction) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		if (insideNestedFunction
			&& node is AssignmentExpression {
				Operator: Acornima.Operator.Assignment, Left: Identifier assigned
			}) {
			names.Add(assigned.Name);
		}
		foreach (Node child in node.ChildNodes) {
			CollectNestedFunctionAssignments(child, names, depth + 1,
				insideNestedFunction || child is IFunction);
		}
	}

	private static LexicalScope OpenLoopScope(VariableDeclaration head, LexicalScope scope, int depth) {
		LexicalScope loopScope = new(scope);
		foreach (VariableDeclarator declarator in head.Declarations) {
			//The loop head binds its variable on every iteration that runs, and code inside the loop
			//body is the only code that sees it.
			DeclareBindings(declarator.Id, loopScope, depth + 1, definitelyInitialized: true);
		}
		return loopScope;
	}

	private static void ScanForUndefinedSectionCalls(
		Node node,
		LexicalScope scope,
		bool insideSection,
		int depth,
		bool strict,
		bool unconditional,
		SectionScanState state) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		bool childStrict = IsStrictFunction(node, strict);
		LexicalScope childScope = OpenScope(node, scope, depth, childStrict, unconditional, state);
		bool childInsideSection = insideSection
			|| (node is Property property && state.SectionProperties.Contains(property));
		if (insideSection && node is CallExpression {Callee: Identifier identifier}) {
			ReportUnusableSectionCall(childScope.Resolve(identifier.Name), identifier, state);
		}
		foreach (Node child in node.ChildNodes) {
			ScanForUndefinedSectionCalls(child, childScope, childInsideSection, depth + 1, childStrict,
				IsUnconditionalChild(node, child, unconditional), state);
		}
	}

	private static void ReportUnusableSectionCall(BindingResolution resolution, Identifier identifier,
		SectionScanState state) {
		if (resolution == BindingResolution.Usable) {
			return;
		}
		if (resolution == BindingResolution.RemovedByDesigner) {
			state.FindingBudget.TryAdd(RuleDesignerUnsafeSectionCall, LintSeverity.Error,
				identifier.Location.Start.Line, identifier.Location.Start.Column + 1,
				() => $"Call to `{identifier.Name}()` depends on a page factory declaration that "
					+ "Page Designer removes on save. " + DesignerSafeHelperAdvice);
			return;
		}
		int line = identifier.Location.Start.Line;
		int column = identifier.Location.Start.Column + 1;
		//The budget decides FIRST: a truncated body can repeat one broken call tens of thousands
		//of times, and building the long interpolated message for every occurrence only to drop
		//it allocated tens of megabytes. An omitted occurrence keeps its location and nothing
		//else, which is all the summary finding reads.
		if (!state.DistinctNameBudget.ShouldReport(identifier.Name)) {
			state.DistinctNameBudget.RecordOmitted(line, column);
			return;
		}
		state.FindingBudget.TryAdd(RuleUndefinedSectionCall, LintSeverity.Error, line, column,
			() => BuildUnusableSectionCallMessage(resolution, identifier.Name));
	}

	private static string BuildUnusableSectionCallMessage(BindingResolution resolution, string name) {
		if (resolution == BindingResolution.DeclaredButNotInitialized) {
			//"Not declared" would be plainly false here - the author can see the declaration - and
			//would send them looking for a helper that is already in the body.
			return $"Call to `{name}()` in a handlers/converters/validators section resolves to a "
				+ "binding that is declared but not guaranteed to hold a value when the section runs "
				+ "(declared without an initializer, initialized only inside a branch that may not "
				+ "run, or assigned only after the factory's `return`). The call throws a TypeError at "
				+ "runtime. " + DesignerSafeHelperAdvice;
		}
		return NonCallableRuntimeGlobals.Contains(name)
			? $"Call to `{name}()` in a handlers/converters/validators section: the runtime does supply `{name}`, but as a value rather than as a function callable without `new`, so this call throws a TypeError. Read it as a property, or construct it with `new`."
			: $"Call to `{name}()` in a handlers/converters/validators section references an identifier that is not declared in the enclosing scopes of this page body and is not a known JavaScript, browser, AMD or Creatio global. A helper may have been deleted by a Page Designer save. " + DesignerSafeHelperAdvice;
	}

	#endregion

	#region Rule implementations

	// Walks every ObjectExpression looking for the `converters: {...}` map.
	// The crt-prefix rule applies to direct entries of that map only — a
	// `"crt.X"` key inside a nested lookup table in a converter's closure
	// is opaque to the rule.
	private static void CheckSchemaSectionShapes(ObjectExpression obj, LintFindingBudget budget) {
		foreach (Node element in obj.Properties) {
			if (!TryGetInitProperty(element, out Property prop, out string key)) {
				continue;
			}
			if (key == "converters" && prop.Value is ObjectExpression convertersObj) {
				CheckConvertersDirectKeys(convertersObj, budget);
			}
		}
	}

	// Match plain init properties carrying a static key. Skips shorthand
	// methods (`handlers() { ... }`), accessors (`get handlers() { ... }`),
	// spread elements, and computed-key properties.
	private static bool TryGetInitProperty(Node node, out Property prop, out string key) {
		prop = null;
		key = null;
		if (node is not Property candidate || candidate.Method || candidate.Kind != PropertyKind.Init) {
			return false;
		}
		string staticKey = TryGetStaticPropertyName(candidate);
		if (staticKey is null) {
			return false;
		}
		prop = candidate;
		key = staticKey;
		return true;
	}

	// Custom converter names declared with the reserved `crt.*` namespace.
	// The rule applies only to keys that ARE direct entries of the
	// converters object; a lookup-table inside a converter's closure such
	// as `{ "crt.X": "label" }` is unrelated and must not be flagged.
	// No regex counterpart in SchemaValidationService — `crt.*` is treated
	// as a valid vendor prefix by `ValidatePrefixedDeclarations` and the
	// converter shape validators explicitly skip `crt.*` keys.
	// Every offending key carries the same fix, and a generated converters map can hold thousands of them:
	// 5,000 keys formatted an ~871 KB error nobody reads. The shared budget collapses everything past the
	// cap into one counted line at the last offending position.
	private static void CheckConvertersDirectKeys(ObjectExpression convertersObj, LintFindingBudget budget) {
		foreach (Node element in convertersObj.Properties) {
			if (!TryGetInitProperty(element, out Property entry, out string entryKey)) {
				continue;
			}
			if (!entryKey.StartsWith("crt.", StringComparison.Ordinal)) {
				continue;
			}
			budget.TryAdd(RuleConverterCrtPrefixReserved, LintSeverity.Error,
				entry.Location.Start.Line, entry.Location.Start.Column + 1,
				() => $"Custom converter `{entryKey}` uses the reserved `crt.*` namespace; only Creatio built-in converters may use this prefix");
		}
	}

	// Rule 11: a `crt.EntityDataSource` config that carries a `filters` block. `filters` is not a
	// recognized `crt.EntityDataSource` config key (unlike entitySchemaName / attributes /
	// loadParameters / useRecordDeactivation …), so it is never applied at runtime — update-page
	// persists it and returns success while the list silently shows UNFILTERED data (ENG-93867).
	//
	// Keyed off the config SIGNATURE — an object holding BOTH a `filters` key and an `entitySchemaName`
	// key — rather than the enclosing `type: "crt.EntityDataSource"` descriptor. This matches the config
	// object whether it is emitted inline inside the full descriptor (`{ type, scope, config: { … } }`)
	// OR carried by a separate/narrower diff `merge` op that splits the descriptor from its config (the
	// config merge still carries `entitySchemaName` alongside the ignored `filters`). `entitySchemaName`
	// is unique to an EntityDataSource config, so this does NOT fire on a `crt.IndicatorWidget`'s
	// `config.data.providing.filters` — that object exposes `schemaName`, never `entitySchemaName`.
	//
	// Known residual gap: a `filters`-ONLY narrow merge into a `[…, "config"]` path, with no co-located
	// `entitySchemaName`, is not flagged — catching that needs diff-path semantics, out of scope for this
	// AST-shape Warning (the common inline + split-with-schema shapes ARE covered). No regex counterpart
	// in SchemaValidationService — the invalid shape is JSON-structural. Warning severity: an invisible
	// no-op, not a structural break, so it must not fail the write.
	//
	// False-positive carve-out (GH-1125): a Freedom UI Dashboard container's generated
	// `_designOptions` block also carries `entitySchemaName` alongside a `filters` array
	// (`{ "entitySchemaName": ..., "dependencies": [], "filters": [] }`) — the SAME
	// co-located-key signature this rule keys off, even though it is designer-owned
	// dashboard metadata, not a `crt.EntityDataSource` config, so the "filters is an
	// ignored EntityDataSource config key" claim this rule warns about does not apply to
	// it. `_designOptions` is never a legitimate `crt.EntityDataSource` config location,
	// so the object that is DIRECTLY the value of a property literally named
	// `_designOptions` is excluded outright.
	private static void CheckEntityDataSourceStaticFilters(ObjectExpression obj, VisitContext ctx, LintFindingBudget budget) {
		if (ctx.EnclosingPropertyKey == "_designOptions") {
			return;
		}
		Property filtersProp = null;
		bool hasEntitySchemaName = false;
		foreach (Node element in obj.Properties) {
			if (!TryGetInitProperty(element, out Property prop, out string key)) {
				continue;
			}
			if (key == "filters") {
				filtersProp = prop;
			} else if (key == "entitySchemaName") {
				hasEntitySchemaName = true;
			}
		}
		if (filtersProp is null || !hasEntitySchemaName) {
			return;
		}
		budget.TryAdd(RuleEntityDataSourceStaticFilters, LintSeverity.Warning,
			filtersProp.Location.Start.Line, filtersProp.Location.Start.Column + 1,
			() => "`config.filters` on a `crt.EntityDataSource` is never applied — `filters` is not a recognized data-source config key. update-page persists it and returns success, but the list shows UNFILTERED data. Put a static filter in a `<CollectionAttr>_PredefinedFilter` view-model attribute referenced from the collection attribute's `modelConfig.filterAttributes` (per related-list guidance).");
	}

	// Rule 12: a `crt.HandleViewModelAttributeChangeRequest` handler entry that is NOT scoped to the
	// triggering attribute but writes a view-model attribute through a `$context` set call. This request
	// fires on EVERY attribute change, so an unscoped handler that writes an attribute re-enters on its
	// OWN write — with a value that is no longer the one it expected — and typically clears the field it
	// just set (or loops). The canonical scope is an early attributeName guard that returns through next
	// when the changed attribute is not the target (page-schema-handlers-context guidance). requestArgumentPropertyName
	// does NOT scope this handler — it is silently ignored, which is exactly the trap this rule surfaces. No
	// regex counterpart in SchemaValidationService / SchemaHandlerValidationService — the self-retrigger
	// footgun is a data-flow shape, not a token match. Warning severity — the page still saves and renders,
	// and the field is just wiped at runtime.
	//
	// Keyed off the handler entry ObjectExpression: the request key equals the target literal, a handler
	// function (arrow OR shorthand method), and — inside that function's subtree — a `$context` set-call write
	// with NO attributeName reference. Referencing attributeName anywhere in the body (member access such as
	// request dot attributeName, destructuring, a comparison, or a COMPUTED bracket access on the
	// attributeName key) is treated as "author is scope-aware" and suppresses the warning. The bracket form is
	// matched as a computed member access on the attributeName property literal, NOT as a bare attributeName
	// string anywhere — an incidental literal must not suppress the warning.
	//
	// Heuristic limits (all acceptable for a non-blocking Warning; NOT "zero false positives"):
	//   - False negative: the attributeName reference is a scope-awareness PROXY, not proof the write is
	//     guarded — a handler reading attributeName for an unrelated purpose while writing UNCONDITIONALLY is
	//     missed (pinned by Lint_ShouldNotWarn_WhenAttributeNameReferencedButWriteUnconditional). A write via a
	//     local $context alias is also missed (see IsContextSetCall).
	//   - False positive: a guard hidden behind a helper call — an early return driven by a helper predicate on
	//     request — is not seen, since detecting it needs inter-procedural data-flow analysis, so such a scoped
	//     handler is still warned. The proxy trades these residuals for catching the common shapes.
	private static void CheckUnscopedAttributeChangeHandler(ObjectExpression obj, int depth, LintFindingBudget budget) {
		// Accepts BOTH init properties (`handler: (r, n) => {}`) AND shorthand methods (`async handler(r, n) {}`): a
		// method-form `handler` is legitimate, and missing it would miss the genuine bug.
		if (!TryReadAttributeChangeHandler(obj, out Property requestProp, out IFunction handlerFn)) {
			return;
		}
		bool referencesAttributeName = false;
		bool writesContextAttribute = false;
		ScanHandlerBody((Node)handlerFn, depth, ref referencesAttributeName, ref writesContextAttribute);
		if (referencesAttributeName || !writesContextAttribute) {
			return;
		}
		budget.TryAdd(RuleHandlerAttributeChangeUnscopedWrite, LintSeverity.Warning,
			requestProp.Location.Start.Line, requestProp.Location.Start.Column + 1,
			() => "A `crt.HandleViewModelAttributeChangeRequest` handler that writes a view-model attribute via `$context.set(...)` is not scoped to the triggering attribute, so it re-fires on its own write and can clear the value or loop. Scope it with an early guard: `if (request.attributeName !== \"<Attr>\") return next?.handle(request);` (per page-schema-handlers-context guidance). If the write is an intentional cross-field recompute, still guard it so it does not re-enter on its own write — skip when `request.attributeName` is the attribute you are writing. Note: `requestArgumentPropertyName` does NOT scope this handler — it is silently ignored.");
	}

	// Like TryGetInitProperty but ALSO accepts shorthand-method properties (`handler(r, n) {}`), whose
	// `Value` is the method's function. Used for the handler-entry keys (`request`, `handler`) where a
	// method-form `handler` is legitimate; the converters / data-source rules keep using TryGetInitProperty,
	// which rejects methods.
	private static bool TryGetEntryProperty(Node node, out Property prop, out string key) {
		prop = null;
		key = null;
		if (node is not Property candidate || candidate.Computed || candidate.Kind != PropertyKind.Init) {
			return false;
		}
		string staticKey = TryGetStaticPropertyName(candidate);
		if (staticKey is null) {
			return false;
		}
		prop = candidate;
		key = staticKey;
		return true;
	}

	// Walk the handler function subtree once, collecting the two orthogonal signals the rule needs:
	//   - an `attributeName` reference — either an Identifier (member access `request.attributeName`,
	//     destructuring `const { attributeName } = request`, or a comparison) OR a COMPUTED member access
	//     whose property literal is `"attributeName"` (bracket access `request["attributeName"]`) → author is
	//     scope-aware, suppress. The bracket arm is deliberately anchored to a computed MemberExpression, not
	//     a bare `"attributeName"` string literal anywhere in the body — an incidental literal (e.g.
	//     `$context.set("attributeName", x)` or a log string) must NOT suppress the warning.
	//   - a `$context.set(...)` call (`request.$context.set` or a destructured `$context.set`) → the
	//     handler writes an attribute, which is what makes an unscoped handler self-retrigger.
	// Bounded by MaxAstDepth for the same StackOverflow reason the main traversal is; short-circuits
	// as soon as both signals are known.
	private static void ScanHandlerBody(Node node, int depth, ref bool referencesAttributeName, ref bool writesContextAttribute) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		if (node is Identifier { Name: "attributeName" }
			or MemberExpression { Computed: true, Property: Literal { Value: "attributeName" } }) {
			referencesAttributeName = true;
		} else if (node is CallExpression call && IsContextSetCall(call.Callee)) {
			writesContextAttribute = true;
		}
		if (referencesAttributeName && writesContextAttribute) {
			return;
		}
		foreach (Node child in node.ChildNodes) {
			ScanHandlerBody(child, depth + 1, ref referencesAttributeName, ref writesContextAttribute);
			if (referencesAttributeName && writesContextAttribute) {
				return;
			}
		}
	}

	// Matches a set call on the live ViewModel context: the callee is a set member either on the
	// destructured $context identifier or on a member access whose inner property is $context (typically
	// request.$context).
	//
	// Accepted false negative (deliberate, second of two): a write through a LOCAL ALIAS that drops the
	// $context member — assigning request.$context to a local variable and calling set on that variable —
	// is NOT detected, so an unscoped handler writing that way is not flagged. Following aliases needs
	// data-flow analysis, mirroring the same alias limitation on IsContextExecuteRequest and consistent with
	// the rule's documented heuristic limits (a non-blocking Warning that tolerates residual misses; see the
	// CheckUnscopedAttributeChangeHandler doc). Pinned by Lint_ShouldNotWarn_WhenAttributeChangeHandlerWritesViaAliasedContext.
	private static bool IsContextSetCall(Node callee) =>
		callee is MemberExpression { Property: Identifier { Name: "set" }, Computed: false, Object: var target }
		&& target switch {
			Identifier { Name: "$context" } => true,
			MemberExpression { Property: Identifier { Name: "$context" }, Computed: false } => true,
			_ => false
		};

	// CheckProperty intentionally has no rules left: `params-empty` and
	// `converter-crt-prefix-reserved` now run inside CheckSchemaSectionShape
	// against the validators/converters ObjectExpression's direct property
	// children (see CheckValidatorParamsEmptyOnDirectEntries and
	// CheckConvertersDirectKeys). That removes the false-positive surface
	// of the previous "fires anywhere under the validators/converters
	// subtree" gates (e.g. `executeRequest({type, params:[]})` inside a
	// factory body or a `"crt.X"` lookup-table key inside a converter's
	// closure no longer wrongly trigger an Error).
	private static void CheckProperty(Property prop, VisitContext ctx, LintFindingBudget budget) {
		// kept as an extension point for future Property-level rules
	}

	private static void CheckCallExpression(CallExpression call, VisitContext ctx, LintFindingBudget budget) {
		// Rule 9: request.$context.executeRequest(...) works — it dispatches through the
		// same handler chain and fills in the view model's scopes when the request has
		// none — but it is not declared in the typed @creatio-devkit/common surface, and
		// Creatio Academy SCHEMA_HANDLERS examples use sdk.HandlerChainService.instance.process(...).
		// The message says the call works so an agent does not rewrite working code as broken.
		if (IsContextExecuteRequest(call.Callee)) {
			budget.TryAdd(RuleHandlerUsesContextExecuteRequest, LintSeverity.Warning,
				call.Location.Start.Line, call.Location.Start.Column + 1,
				() => "`request.$context.executeRequest(...)` works (it fills in the page scopes itself) but is not part of the typed @creatio-devkit/common API; write new dispatch code as `sdk.HandlerChainService.instance.process({ type, $context: request.$context, scopes: [...request.scopes] })`. When converting an existing call, keep `scopes`: without it the call silently skips the page's own handlers");
		}
		// Rule 9a: HandlerChainService.instance.process({ ... }) without `scopes`. A handler
		// registered with scopes runs only for requests whose scopes contain one of them, and
		// every SCHEMA_HANDLERS entry is registered with its page's scope (as are card-level
		// platform handlers), so such a call reaches only unscoped handlers: a page-handled
		// request resolves to undefined without error. Only an object literal argument is
		// read; a spread may carry scopes, so it is not flagged.
		if (IsHandlerChainServiceProcess(call.Callee) && IsRequestLiteralWithoutScopes(call)) {
			budget.TryAdd(RuleHandlerProcessWithoutScopes, LintSeverity.Warning,
				call.Location.Start.Line, call.Location.Start.Column + 1,
				() => "`HandlerChainService.instance.process({ ... })` without `scopes` reaches only handlers registered without scopes: the page's own SCHEMA_HANDLERS and scoped platform handlers (for example card-level save/open-page) may be skipped silently: a request handled by the page itself never reaches its handler, and a platform request may run only part of its chain. Pass `scopes: [...request.scopes]` unless the target request intentionally changes scope");
		}
		// Rule 10: direct `fetch(...)` / `globalThis.fetch(...)` / `window.fetch(...)`
		// inside the converters schema subtree. Bounded via VisitContext.InsideConverters
		// so the warning targets the actual anti-pattern (non-cached HTTP fired on
		// every control render) and does not noise the agent with informational
		// flags on legitimate `fetch` usage elsewhere in the body.
		if (ctx.InsideConverters && IsFetchCall(call.Callee)) {
			budget.TryAdd(RuleConverterFetchCall, LintSeverity.Warning,
				call.Location.Start.Line, call.Location.Start.Column + 1,
				() => "Direct `fetch(...)` inside a converter fires on every render of the bound control; replace with a cached SDK service such as `SysSettingsService` (per page-schema-converters guidance)");
		}
	}

	private static bool IsFetchCall(Node callee) =>
		callee switch {
			Identifier { Name: FetchGlobalName } => true,
			MemberExpression { Property: Identifier { Name: FetchGlobalName }, Computed: false, Object: Identifier { Name: "globalThis" } } => true,
			MemberExpression { Property: Identifier { Name: FetchGlobalName }, Computed: false, Object: Identifier { Name: "window" } } => true,
			_ => false
		};

	private static void CheckReturnStatement(ReturnStatement ret, VisitContext ctx, LintFindingBudget budget) {
		// Rule 6: validator declaration must not return a literal. Bounded
		// to returns whose nearest enclosing function is THE validator-
		// instance function (the function returned by the factory). Other
		// returns in the validators subtree — inside the factory before its
		// own `return function(...)`, inside a `function isEmpty(v)` helper
		// declared in the factory body, inside a `.filter(function(i){...})`
		// predicate inside the instance body — must not be flagged because
		// their returns are not part of the validator contract. The
		// `EnclosingFunctionIsValidatorInstance` flag is set exactly once on
		// descent into the validator-instance function (parent is a
		// ReturnStatement whose Argument IS the IFunction). Nested IFunction
		// descents inside that subtree reset the flag to false.
		if (!ctx.EnclosingFunctionIsValidatorInstance) {
			return;
		}
		if (!IsBadValidatorReturnLiteral(ret.Argument)) {
			return;
		}
		budget.TryAdd(RuleValidatorBadReturnLiteral, LintSeverity.Error,
			ret.Location.Start.Line, ret.Location.Start.Column + 1,
			() => "validator return must be `{ \"<ValidatorType>\": { message: config.message } }`; literal `true` / `false` / `{}` / hardcoded-string returns are rejected — see page-schema-validators guidance. `null` and `undefined` returns are allowed (they signal \"no error\")");
	}

	#endregion

	#region Helpers

	private static string TryGetStaticPropertyName(Property prop) {
		if (prop.Computed) {
			return null;
		}
		return prop.Key switch {
			Identifier id => id.Name,
			Literal { Value: string str } => str,
			_ => null
		};
	}

	private static bool IsNullOrUndefined(Node node) =>
		node switch {
			Literal { Value: null } => true,
			Identifier { Name: "undefined" } => true,
			_ => false
		};

	// Validator factory returns that are bad shapes per guidance:
	//   - boolean literal (true / false): swallows the message contract
	//   - string literal: never the expected `{ "<Type>": { message } }` shape
	//   - empty ObjectExpression `{}`: no error key, no message
	// Allowed shapes (NOT flagged):
	//   - `null` literal and `undefined` identifier — signal "no error"
	//   - numeric literals (not idiomatic but not the bad pattern guidance targets)
	//   - any non-literal expression (variable reference, call result, object with properties)
	private static bool IsBadValidatorReturnLiteral(Node node) {
		if (node is null) {
			return false;
		}
		if (node is Literal literal) {
			return literal.Value switch {
				true => true,
				false => true,
				string => true,
				_ => false
			};
		}
		if (node is ObjectExpression obj && obj.Properties.Count == 0) {
			return true;
		}
		return false;
	}

	private static bool IsContextExecuteRequest(Node callee) =>
		// matches `<obj>.$context.executeRequest` — typically `request.$context.executeRequest`,
		// but also catches handler-local aliases like `const ctx = request.$context; ctx.executeRequest(...)`
		// indirectly only when the inner property is `$context`; aliased ctx call sites that drop the
		// `$context` member walk are intentionally out of scope (would need data-flow analysis).
		callee is MemberExpression { Property: Identifier { Name: "executeRequest" }, Object: MemberExpression contextMember }
		&& contextMember.Property is Identifier { Name: "$context" };

	private static bool IsHandlerChainServiceProcess(Node callee) =>
		// matches `<x>.HandlerChainService.instance.process` and `HandlerChainService.instance.process`;
		// an aliased instance (`const chain = sdk.HandlerChainService.instance; chain.process(...)`)
		// is out of scope, like the executeRequest alias limitation above.
		callee is MemberExpression { Property: Identifier { Name: "process" }, Computed: false, Object: MemberExpression instanceMember }
		&& instanceMember is { Property: Identifier { Name: "instance" }, Computed: false }
		&& instanceMember.Object switch {
			Identifier { Name: "HandlerChainService" } => true,
			MemberExpression { Property: Identifier { Name: "HandlerChainService" }, Computed: false } => true,
			_ => false
		};

	private static bool IsRequestLiteralWithoutScopes(CallExpression call) {
		if (call.Arguments.Count == 0 || call.Arguments[0] is not ObjectExpression request) {
			return false;
		}
		foreach (Node property in request.Properties) {
			if (property is SpreadElement) {
				return false;
			}
			if (property is Property prop && (prop.Computed || TryGetStaticPropertyName(prop) == "scopes")) {
				return false;
			}
		}
		return true;
	}

	#endregion
}

/// <summary>
/// Severity of a single <see cref="PageBodyLintFinding"/>.
/// <see cref="Error"/> findings block the write (fail-fast, body not sent to Creatio).
/// <see cref="Warning"/> findings are reported but do not block.
/// </summary>
internal enum LintSeverity {
	Error,
	Warning
}

/// <summary>
/// One finding emitted by <see cref="PageBodyAstLinter"/>. Line and column are
/// 1-based, consistent with <see cref="PageBodySyntaxValidationResult"/>.
/// </summary>
/// <remarks>
/// <see cref="Data"/> carries the facts a caller decides severity from (the toolkit's migration gate maps a rule's
/// severity from them): for example the record id and its count of a <c>guid-literal-data-reference</c>. Null when the
/// rule records none. The text surfaces (validate-page, the save warnings) render only the message.
/// </remarks>
internal readonly record struct PageBodyLintFinding(
	string Rule,
	LintSeverity Severity,
	int Line,
	int Column,
	string Message,
	IReadOnlyDictionary<string, object> Data = null);
