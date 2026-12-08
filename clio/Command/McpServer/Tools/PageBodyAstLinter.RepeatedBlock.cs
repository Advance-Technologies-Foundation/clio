using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// <c>repeated-block-in-module</c>: two or more functions of one client module that each write out the same block with
/// other values, where one helper taking those values would do. Code is compared by its STEPS - what it does in order:
/// each call by its method name, each <c>new</c>, each API object key and each branch, return or loop - with values,
/// variable names and the objects a call is made on left out. Ported from the Classic-to-Freedom migration toolkit
/// (<c>nearcopy.mjs</c>) with the same rule id and thresholds (ENG-108577).
/// </summary>
internal static partial class PageBodyAstLinter {

	internal const string RuleRepeatedBlockInModule = "repeated-block-in-module";

	// A block is worth one helper from this many distinct steps on, of which this many say what it does (a call, a
	// `new` or an API key that is not common vocabulary). Two functions sharing only a try/catch, a log line, array
	// helpers and a return share no block.
	private const int MinBlockSteps = 9;
	private const int MinBlockOwnSteps = 5;

	// Every member makes the block's calls and branches in this share, in the block's order.
	private const double MinBlockOrder = 0.8;

	// A function more than this many times the size of the other does more than the same block.
	private const double MaxBlockSizeRatio = 2.5;

	// Bounds on the in-order comparison (a longest common subsequence, steps x steps per pair), so the rule stays fast on
	// interactive validation and module saves. A function of more steps than this is not compared: a block that long is
	// no helper candidate. Past the per-module budget of compared step pairs, the remaining functions are not compared.
	// The uncapped run (`lint-page`) applies neither bound: it must find every repeat the toolkit finds.
	internal const int MaxComparedBlockSteps = 2_000;
	internal const long MaxComparedStepPairs = 20_000_000;

	private static readonly HashSet<string> GenericSteps = new(StringComparer.Ordinal) {
		"TryStatement", "CatchClause", "IfStatement", "ReturnStatement", "ThrowStatement", "ForStatement",
		"ForOfStatement", "ForInStatement", "WhileStatement", "DoWhileStatement", "ConditionalExpression",
		"call error", "call log", "call warn", "call info", "call debug", "call push", "call pop", "call shift",
		"call unshift", "call includes", "call indexOf", "call map", "call filter", "call forEach", "call find",
		"call findIndex", "call some", "call every", "call reduce", "call join", "call split", "call slice",
		"call concat", "call keys", "call values", "call entries", "call assign", "call isArray", "call Number",
		"call String", "call Boolean", "call parseInt", "call parseFloat", "call toString", "call trim",
		"call stringify", "call parse", "call then", "call resolve", "call all", "call handle",
		"new Date", "new Map", "new Set", "new Error", "new Promise", "key $context", "key scopes"
	};

	// One function of the module with its steps: all of them, as a set, and the ones without object keys.
	private sealed record StepFacts(string Name, Node Anchor, Node Function, HashSet<string> Set, List<string> Plain);

	private static void CheckRepeatedBlocks(Node moduleBody, LintFindingBudget budget) {
		foreach (List<StepFacts> group in RepeatedBlocks(moduleBody, budget.Uncapped)) {
			string members = string.Join(", ", group.Select(f => $"`{f.Name}` (line {f.Anchor.Location.Start.Line})"));
			budget.TryAdd(RuleRepeatedBlockInModule, group[0].Anchor,
				() => $"{members} each write out the same block with other values. Extract one helper that takes those "
					+ "values as parameters and call it from each.",
				Data(("functions", group.Select(f => f.Name).ToArray()),
					("lines", group.Select(f => f.Anchor.Location.Start.Line).ToArray())));
		}
	}

	// Groups of two or more functions that each hold the same block, built around their smallest function: every
	// other member holds every distinct step of it and its steps in their order (MinBlockOrder). A function nested in
	// another, or one that calls the other, is not a repeat of it.
	private static List<List<StepFacts>> RepeatedBlocks(Node moduleBody, bool uncapped) {
		int maxSteps = uncapped ? int.MaxValue : MaxComparedBlockSteps;
		List<StepFacts> items = DescendantsAndSelf(moduleBody)
			.Select(node => (Anchor: node, Named: NamedFunctionOf(node)))
			.Where(x => x.Named.Name is not null)
			.Select(x => StepFactsOf(x.Named.Name, x.Anchor, x.Named.Fn))
			.Where(f => f.Set.Count >= MinBlockSteps && f.Plain.Count <= maxSteps
				&& f.Set.Count(step => !GenericSteps.Contains(step)) >= MinBlockOwnSteps)
			.OrderBy(f => f.Set.Count).ThenBy(f => f.Anchor.Start).ToList();
		List<List<StepFacts>> groups = new();
		long pairsLeft = uncapped ? long.MaxValue : MaxComparedStepPairs;
		foreach (StepFacts item in items) {
			List<List<StepFacts>> joined = groups.Where(group => SameBlock(group[0], item, ref pairsLeft)).ToList();
			foreach (List<StepFacts> group in joined) {
				group.Add(item);
			}
			if (joined.Count == 0) {
				groups.Add([item]);
			}
		}
		return groups.Where(group => group.Count > 1)
			.Select(group => group.OrderBy(f => f.Anchor.Start).ToList())
			.OrderBy(group => group[0].Anchor.Start).ToList();
	}

	// The cheap checks run first; the in-order comparison runs last and only while the module's budget lasts.
	private static bool SameBlock(StepFacts a, StepFacts b, ref long pairsLeft) {
		(StepFacts small, StepFacts large) = a.Set.Count <= b.Set.Count ? (a, b) : (b, a);
		if (large.Set.Count > MaxBlockSizeRatio * small.Set.Count
			|| !small.Set.IsSubsetOf(large.Set)
			|| Within(small.Function, large.Function) || Within(large.Function, small.Function)
			|| large.Set.Contains("call " + small.Name) || small.Set.Contains("call " + large.Name)) {
			return false;
		}
		long pairs = (long)small.Plain.Count * large.Plain.Count;
		if (pairs > pairsLeft) {
			return false;
		}
		pairsLeft -= pairs;
		return StepsInOrder(small.Plain, large.Plain) >= MinBlockOrder * small.Plain.Count;
	}

	private static StepFacts StepFactsOf(string name, Node anchor, Node function) {
		List<string> steps = new();
		CollectSteps((Node)((IFunction)function).Body, steps, depth: 0);
		List<string> plain = new();
		foreach (string step in steps.Where(step => !step.StartsWith("key ", StringComparison.Ordinal))) {
			if (plain.Count == 0 || plain[^1] != step) {
				plain.Add(step);
			}
		}
		return new StepFacts(name, anchor, function, new HashSet<string>(steps, StringComparer.Ordinal), plain);
	}

	// The steps of a subtree in order; a step that repeats the one before it is counted once.
	private static void CollectSteps(Node node, List<string> steps, int depth) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		string step = node switch {
			CallExpression call => "call " + StepCalleeName(call.Callee),
			NewExpression created => "new " + StepCalleeName(created.Callee),
			Property property => KeyToken(property) is { Length: > 0 } key && key != "K" ? "key " + key : null,
			TryStatement or CatchClause or IfStatement or ReturnStatement or ThrowStatement or ForStatement
				or ForOfStatement or ForInStatement or WhileStatement or DoWhileStatement
				or ConditionalExpression => node.Type.ToString(),
			_ => null
		};
		if (step is not null && (steps.Count == 0 || steps[^1] != step)) {
			steps.Add(step);
		}
		foreach (Node child in node.ChildNodes) {
			CollectSteps(child, steps, depth + 1);
		}
	}

	// The method a call makes, without the object it is made on: `a.b.c(...)` is `c`, `f(...)` is `f`.
	private static string StepCalleeName(Node callee) {
		Node node = callee is ChainExpression chain ? chain.Expression : callee;
		return CalleeName(node) ?? (node is ThisExpression ? "this" : "?");
	}

	// The token of an object key: a column or attribute name (PascalCase) is a value (`K`); an API key is kept, and a
	// `type` key keeps the request it names.
	private static string KeyToken(Property property) {
		string name = TryGetStaticPropertyName(property);
		if (string.IsNullOrEmpty(name)) {
			return string.Empty;
		}
		if (char.IsUpper(name[0])) {
			return "K";
		}
		return name == "type" && property.Value is Literal literal ? $"type={literal.Value}" : name;
	}

	// How many steps of the pattern appear in the steps in the same order (the longest common subsequence).
	private static int StepsInOrder(IReadOnlyList<string> pattern, IReadOnlyList<string> steps) {
		int[] previous = new int[steps.Count + 1];
		int[] current = new int[steps.Count + 1];
		for (int i = 1; i <= pattern.Count; i++) {
			for (int j = 1; j <= steps.Count; j++) {
				current[j] = pattern[i - 1] == steps[j - 1] ? previous[j - 1] + 1 : Math.Max(previous[j], current[j - 1]);
			}
			(previous, current) = (current, previous);
		}
		return previous[steps.Count];
	}
}
