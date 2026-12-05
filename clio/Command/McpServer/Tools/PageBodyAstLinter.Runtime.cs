using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Runtime rules of page and module code: patterns that work on a quiet stand and fail on a real one, and calls into a
/// request nobody documented. Ported from the Classic-to-Freedom migration toolkit (<c>runtime-rules.mjs</c>,
/// <c>quality.mjs</c>) with the same rule ids, so its gate can read them from clio (ENG-108577).
/// </summary>
internal static partial class PageBodyAstLinter {

	#region Rule identifiers

	internal const string RuleFixedWaitBeforeRead = "fixed-wait-before-read";
	internal const string RuleUndocumentedPlatformApi = "undocumented-platform-api";
	internal const string RuleUncheckedWriteResult = "unchecked-write-result";
	internal const string RulePagedReadLoop = "paged-read-loop";

	#endregion

	// The rules every code source gets - a page section (handlers, converters, validators) or a module's factory body.
	private static void CheckRuntimeCode(Node source, Dictionary<string, NumericBinding> numericNames,
		PageLintOptions options, LintFindingBudget budget) {
		CheckFixedWaits(source, numericNames, budget);
		CheckUndocumentedRequests(source, options.DocumentedRequests, budget);
		CheckUncheckedWrites(source, budget);
		CheckPagedReads(source, budget);
	}

	private static IReadOnlyDictionary<string, object> RecordIdData(string recordId, int count) =>
		new Dictionary<string, object>(StringComparer.Ordinal) {["recordId"] = recordId, ["count"] = count};

	#region fixed-wait-before-read

	// A call whose name says it reads data, and the request that reloads it.
	private static readonly Regex ReadCallName = new("^(load|read|fetch|select|query|reload|refresh)",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	private const string LoadDataRequest = "crt.LoadDataRequest";

	// The delay a sleep helper uses: the parameter it passes on (by index, with its default), or the expression
	// written in the helper itself.
	private sealed record SleepHelper(int ParameterIndex, Node Fallback, Node Delay);

	// A fixed wait (`await delay(1000)`, an awaited `setTimeout` promise, a `setTimeout` callback) with a constant
	// delay, followed by a read of data another operation should have produced. On a slow site the data is not there
	// yet. A 0 ms wait only yields to the event loop and is not reported.
	private static void CheckFixedWaits(Node source, Dictionary<string, NumericBinding> numericNames,
		LintFindingBudget budget) {
		Dictionary<string, SleepHelper> sleepHelpers = SleepHelpersIn(source);
		foreach (Node node in DescendantsAndSelf(source)) {
			if (node is BlockStatement block) {
				CheckWaitsInBlock(block.Body, sleepHelpers, numericNames, budget);
			}
			if (node is CallExpression timer && IsSetTimeoutCall(timer) && timer.Arguments.Count > 1
				&& timer.Arguments[0] is IFunction callback && ReadsData((Node)callback)
				&& ConstantDelay(timer.Arguments[1], numericNames) is { } delay) {
				ReportWait(timer, $"`setTimeout(…, {delay.Text})`", delay, budget);
			}
		}
	}

	private static void CheckWaitsInBlock(in NodeList<Statement> statements, Dictionary<string, SleepHelper> sleepHelpers,
		Dictionary<string, NumericBinding> numericNames, LintFindingBudget budget) {
		for (int i = 0; i < statements.Count; i++) {
			if (statements[i] is not ExpressionStatement {Expression: AwaitExpression awaited}
				|| SleepDelay(awaited.Argument, sleepHelpers, numericNames) is not { } delay) {
				continue;
			}
			if (statements.Skip(i + 1).Any(ReadsData)) {
				ReportWait(statements[i], "The wait", delay, budget);
			}
		}
	}

	// The largest delay a browser timer keeps; a larger one, or one that is not a finite number, fires at once.
	private const double MaxTimerDelayMs = int.MaxValue;

	private static void ReportWait(Node at, string what, (double Ms, string Text) delay, LintFindingBudget budget) {
		// A timer runs a delay of 0, below 0, over the maximum or not finite at once: that is a yield, not a fixed wait.
		// Skipping it also keeps a non-finite number out of the finding's data, which JSON cannot carry.
		if (!double.IsFinite(delay.Ms) || delay.Ms <= 0 || delay.Ms > MaxTimerDelayMs) {
			return;
		}
		budget.TryAdd(RuleFixedWaitBeforeRead, at,
			() => $"{what} sleeps a fixed {delay.Ms} ms (`{delay.Text}`) and then reads data another operation should "
				+ "have produced; on a slow site it is not there yet. Wait for the operation's own result or message.",
			Data(("delayMs", delay.Ms)));
	}

	private static bool IsSetTimeoutCall(Node node) =>
		node is CallExpression call && CalleeName(call.Callee) == "setTimeout";

	private static bool ReadsData(Node node) =>
		AnyNode(node, n => (n is CallExpression call && CalleeName(call.Callee) is { } name && ReadCallName.IsMatch(name))
			|| n is Literal {Value: LoadDataRequest}, depth: 0);

	// The constant a delay argument holds: a number literal, or a name the source binds to one.
	private static (double Ms, string Text)? ConstantDelay(Node argument, Dictionary<string, NumericBinding> numericNames) =>
		argument switch {
			Literal {Value: double ms} literal => (ms, literal.Raw),
			Identifier {Name: var name} when numericNames.TryGetValue(name, out NumericBinding bound)
				&& bound.Value is { } ms => (ms, name),
			_ => null
		};

	// The constant delay an awaited expression sleeps for: a call of a local sleep helper, or a timer-only promise
	// written in place.
	private static (double Ms, string Text)? SleepDelay(Node expression, Dictionary<string, SleepHelper> sleepHelpers,
		Dictionary<string, NumericBinding> numericNames) {
		Node call = Unwrap(expression, depth: 0);
		if (call is CallExpression {Callee: Identifier {Name: var helperName}} helperCall
			&& sleepHelpers.TryGetValue(helperName, out SleepHelper helper)) {
			Node delay = helper.ParameterIndex < 0 ? helper.Delay
				: helper.ParameterIndex < helperCall.Arguments.Count ? helperCall.Arguments[helper.ParameterIndex]
				: helper.Fallback;
			return delay is null ? null : ConstantDelay(delay, numericNames);
		}
		return TimerOnlyPromise(call) is { Arguments.Count: > 1 } timer ? ConstantDelay(timer.Arguments[1], numericNames) : null;
	}

	// The sleep helpers of a source by name: named functions whose body builds a timer-only promise.
	private static Dictionary<string, SleepHelper> SleepHelpersIn(Node source) {
		Dictionary<string, SleepHelper> helpers = new(StringComparer.Ordinal);
		foreach (Node node in DescendantsAndSelf(source)) {
			if (NamedFunctionOf(node) is not ({ } name, IFunction function)) {
				continue;
			}
			CallExpression timer = DescendantsAndSelf((Node)function.Body).Select(TimerOnlyPromise)
				.FirstOrDefault(found => found is not null);
			if (timer is null || timer.Arguments.Count < 2) {
				continue;
			}
			Node delay = timer.Arguments[1];
			int index = delay is Identifier {Name: var delayName}
				? IndexOfParameter(function, delayName) : -1;
			Node fallback = index >= 0 && function.Params[index] is AssignmentPattern {Right: var defaultValue}
				? defaultValue : null;
			helpers[name] = new SleepHelper(index, fallback, delay);
		}
		return helpers;
	}

	private static int IndexOfParameter(IFunction function, string name) {
		for (int i = 0; i < function.Params.Count; i++) {
			Node param = function.Params[i] is AssignmentPattern {Left: var left} ? left : function.Params[i];
			if (param is Identifier {Name: var paramName} && paramName == name) {
				return i;
			}
		}
		return -1;
	}

	// The `setTimeout` call of `new Promise((resolve) => …)` when the timer is the promise's only way to resolve. A
	// promise that also resolves on a message (`channel.subscribe(resolve)`) waits for the operation, with the timer
	// as a guard, so it is no fixed sleep.
	private static CallExpression TimerOnlyPromise(Node node) {
		if (node is not NewExpression {Callee: Identifier {Name: "Promise"}} promise || promise.Arguments.Count == 0
			|| promise.Arguments[0] is not IFunction executor
			|| executor.Params.Count == 0 || executor.Params[0] is not Identifier {Name: var resolve}) {
			return null;
		}
		List<CallExpression> timers = new();
		bool otherUse = false;
		foreach (Node n in DescendantsAndSelf((Node)executor.Body)) {
			if (n is not CallExpression call) {
				continue;
			}
			if (IsSetTimeoutCall(call)) {
				timers.Add(call);
				continue;
			}
			otherUse |= call.Arguments.Any(argument => argument is Identifier {Name: var name} && name == resolve)
				|| (call.Callee is Identifier {Name: var callee} && callee == resolve
					&& !timers.Any(t => Within(call, t)));
		}
		return otherUse ? null : timers.FirstOrDefault();
	}

	#endregion

	#region undocumented-platform-api

	private static readonly Regex CrtRequestName = new(@"^crt\.\w+Request$",
		RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	// A `crt.*Request` the platform does not document for the target version: neither in the request registry nor in
	// the request guide. Once per request and source. Without the list (`documented` null) nothing is reported.
	private static void CheckUndocumentedRequests(Node source, IReadOnlySet<string> documented, LintFindingBudget budget) {
		if (documented is null) {
			return;
		}
		HashSet<string> reported = new(StringComparer.Ordinal);
		foreach (Node node in DescendantsAndSelf(source)) {
			if (node is Literal {Value: string request} && CrtRequestName.IsMatch(request)
				&& !documented.Contains(request) && reported.Add(request)) {
				budget.TryAdd(RuleUndocumentedPlatformApi, node,
					() => $"Request `{request}` is not a documented platform request (get-request-info, MCP guide: "
						+ "page-schema-handlers-requests). Confirm it with the platform owner, or use a documented request.",
					Data(("request", request)));
			}
		}
	}

	#endregion

	#region unchecked-write-result

	private static readonly HashSet<string> WriteMethods = new(StringComparer.Ordinal) {"insert", "update", "delete"};

	// A named function that writes data and gives back a failure value after its first write has a result its caller
	// must check. A call to it as a bare statement (`await recalculate(…);`) drops that result. One source at a time.
	private static void CheckUncheckedWrites(Node source, LintFindingBudget budget) {
		HashSet<string> writerNames = DataWriterNames(source);
		if (writerNames.Count == 0) {
			return;
		}
		HashSet<string> writers = new(StringComparer.Ordinal);
		List<(Node Statement, string Name)> bareCalls = new();
		foreach (Node node in DescendantsAndSelf(source)) {
			if (NamedFunctionOf(node) is ({ } name, IFunction function) && FailsAfterWrite(function, writerNames)) {
				writers.Add(name);
			}
			if (node is ExpressionStatement {Expression: var expression}
				&& Unwrap(expression, depth: 0) is CallExpression {Callee: Identifier {Name: var called}}) {
				bareCalls.Add((node, called));
			}
		}
		foreach ((Node statement, string name) in bareCalls.Where(call => writers.Contains(call.Name))) {
			budget.TryAdd(RuleUncheckedWriteResult, statement,
				() => $"`{name}(…)` writes data and returns a failure value, but this call ignores it; check the result "
					+ "and tell the user when the write failed.",
				Data(("function", name)));
		}
	}

	// The variables bound to a data model (`await sdk.Model.create(…)`) or the system settings service
	// (`new sdk.SysSettingsService()`): only their insert / update / delete write data, not a Set's `.delete`.
	private static HashSet<string> DataWriterNames(Node source) {
		HashSet<string> names = new(StringComparer.Ordinal);
		foreach (Node node in DescendantsAndSelf(source)) {
			if (node is VariableDeclarator {Id: Identifier {Name: var name}, Init: { } init}
				&& Unwrap(init, depth: 0) is var value
				&& (value is CallExpression {
						Callee: MemberExpression {Computed: false, Property: Identifier {Name: "create"}, Object: var model}
					} && IsModelReference(model)
					|| value is NewExpression {Callee: var created} && CalleeName(created) == "SysSettingsService")) {
				names.Add(name);
			}
		}
		return names;
	}

	private static bool FailsAfterWrite(IFunction function, HashSet<string> writerNames) {
		List<Node> own = new();
		CollectOwnNodes((Node)function.Body, own, depth: 0);
		int firstWrite = own.Where(n => n is CallExpression {
					Callee: MemberExpression {Computed: false, Property: Identifier {Name: var method}, Object: Identifier {Name: var target}}
				} && WriteMethods.Contains(method) && writerNames.Contains(target))
			.Select(n => n.Start).DefaultIfEmpty(-1).Min();
		return firstWrite >= 0 && own.Any(n => n.Start > firstWrite && IsFailureReturn(n));
	}

	// `return null;`, `return false;`, `return undefined;`.
	private static bool IsFailureReturn(Node node) =>
		node is ReturnStatement {Argument: Literal {Value: null or false} or Identifier {Name: "undefined"}};

	#endregion

	#region paged-read-loop

	// A computed `rowsOffset` inside a loop - or in a named function a loop calls - reads page after page of rows: the
	// way a client adds up a total it should ask the server for. A computed offset outside a loop reads one page.
	private static void CheckPagedReads(Node source, LintFindingBudget budget) {
		List<(Property Offset, string Function, bool InLoop)> offsets = new();
		HashSet<string> calledInLoop = new(StringComparer.Ordinal);
		CollectPaging(source, functionName: null, inLoop: false, offsets, calledInLoop, depth: 0);
		foreach ((Property offset, string function, bool inLoop) in offsets) {
			if (inLoop || (function is not null && calledInLoop.Contains(function))) {
				budget.TryAdd(RulePagedReadLoop, offset,
					() => "A loop reads page after page of rows (`rowsOffset` computed in it); ask for the total with one "
						+ "aggregate query.",
					Data(("function", function), ("inLoop", inLoop)));
			}
		}
	}

	private static void CollectPaging(Node node, string functionName, bool inLoop,
		List<(Property, string, bool)> offsets, HashSet<string> calledInLoop, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		if (node is Property {Value: not Literal} offset && TryGetStaticPropertyName(offset) == "rowsOffset") {
			offsets.Add((offset, functionName, inLoop));
		}
		if (inLoop && node is CallExpression {Callee: Identifier {Name: var called}}) {
			calledInLoop.Add(called);
		}
		// A named function starts outside any loop; an inline callback belongs to the code around it.
		if (NamedFunctionOf(node) is ({ } name, IFunction function)) {
			CollectPaging((Node)function.Body, name, inLoop: false, offsets, calledInLoop, depth + 1);
			return;
		}
		bool loop = inLoop || node is ForStatement or ForInStatement or ForOfStatement or WhileStatement
			or DoWhileStatement;
		foreach (Node child in node.ChildNodes) {
			// A function declaration is named (handled above); only an inline function is entered as its body.
			CollectPaging(child is IFunction inline and not FunctionDeclaration ? (Node)inline.Body : child, functionName,
				loop, offsets,
				calledInLoop, depth + 1);
		}
	}

	#endregion

	// Every node of a subtree, nested functions included, bounded by MaxAstDepth.
	private static IEnumerable<Node> DescendantsAndSelf(Node root) {
		if (root is null) {
			yield break;
		}
		Stack<(Node Node, int Depth)> pending = new();
		List<Node> children = new();
		pending.Push((root, 0));
		while (pending.Count > 0) {
			(Node node, int depth) = pending.Pop();
			yield return node;
			if (depth >= MaxAstDepth) {
				continue;
			}
			// Pushed in reverse so the walk visits children in source order; one reused buffer, not a copy per node.
			children.Clear();
			children.AddRange(node.ChildNodes);
			for (int i = children.Count - 1; i >= 0; i--) {
				pending.Push((children[i], depth + 1));
			}
		}
	}
}
