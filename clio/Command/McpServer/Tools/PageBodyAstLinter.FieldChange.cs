using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// <c>field-change-saves-record</c>: a <c>crt.HandleViewModelAttributeChangeRequest</c> handler that sends
/// <c>crt.SaveRecordRequest</c> (itself, through a function of the page, or through a function of a module it imports),
/// and a plain <c>$context.Attr = …</c> write that starts the change handler of <c>Attr</c> when that handler saves.
/// One pick of the user then saves the record without a click. Ported from the Classic-to-Freedom migration toolkit
/// (<c>runtime-rules.mjs</c>) with the same rule id (ENG-108577).
/// </summary>
internal static partial class PageBodyAstLinter {

	internal const string RuleFieldChangeSavesRecord = "field-change-saves-record";

	private const string AttributeChangeRequest = "crt.HandleViewModelAttributeChangeRequest";
	private const string SaveRecordRequest = "crt.SaveRecordRequest";

	/// <summary>
	/// The change-handler reader both attribute-change rules share: true when the handler entry answers
	/// <c>crt.HandleViewModelAttributeChangeRequest</c> with a function (an init property or a shorthand method).
	/// </summary>
	private static bool TryReadAttributeChangeHandler(ObjectExpression entry, out Property requestProp,
		out IFunction handler) {
		(requestProp, string requestName, handler) = ReadHandlerEntry(entry);
		return requestName == AttributeChangeRequest && handler is not null;
	}

	// A handler entry's `request` property, the request it names when that is a string literal, and its handler
	// function (an init property or a shorthand method); each null when absent. A repeated key keeps the last one, as
	// in JavaScript.
	private static (Property Request, string RequestName, IFunction Handler) ReadHandlerEntry(ObjectExpression entry) {
		Property request = null;
		IFunction handler = null;
		foreach (Node element in entry.Properties) {
			if (!TryGetEntryProperty(element, out Property prop, out string key)) {
				continue;
			}
			if (key == "request") {
				request = prop;
			} else if (key == "handler") {
				handler = prop.Value as IFunction;
			}
		}
		return (request, (request?.Value as Literal)?.Value as string, handler);
	}

	// The entries of the `handlers` arrays among a factory's returned properties.
	private static IEnumerable<ObjectExpression> HandlerEntries(IEnumerable<Property> returned) =>
		returned.Where(p => TryGetStaticPropertyName(p) == "handlers" && p.Value is ArrayExpression)
			.SelectMany(p => ((ArrayExpression)p.Value).Elements.OfType<ObjectExpression>());

	// The facts a rule decides severity from, as the finding's data.
	private static Func<IReadOnlyDictionary<string, object>> Data(params (string Key, object Value)[] facts) =>
		() => facts.ToDictionary(fact => fact.Key, fact => fact.Value, StringComparer.Ordinal);

	// What one function body does itself: sends the save request, calls functions by bare name and module functions
	// (`alias.fn(...)`), and writes page attributes with a plain assignment.
	private sealed record BodyFacts(bool Saves, HashSet<string> Calls, List<(string Alias, string Name)> ModuleCalls,
		Dictionary<string, Node> Writes);

	// A page or a module read for the rule: its functions by name, its exports (export name -> function name) and the
	// module each `define` parameter names.
	private sealed record CodeUnit(string Name, Dictionary<string, Node> Functions, Dictionary<string, string> Exports,
		Dictionary<string, string> Aliases) {
		public Dictionary<Node, BodyFacts> Facts { get; } = new(NodeReferenceComparer.Instance);
	}

	// Key identifies the function for the walk; Label is the name a finding shows (`UsrMod.save`).
	private sealed record CallNode(string Key, string Label, CodeUnit Unit, BodyFacts Facts);

	// A plain attribute write a handler reaches: the function that writes it, and the assignment when that function is
	// in the page itself (null when it is in a module, whose lines are not the page's).
	private sealed record ReachedWrite(string Via, Node At);

	private sealed record ChangeHandler(bool AnswersAttributeChange, Node Handler, HashSet<string> Attributes, string SavesVia,
		Dictionary<string, ReachedWrite> Writes);

	private static void CheckFieldChangeSaves(Script ast, HashSet<Node> factories, PageLintOptions options,
		LintFindingBudget budget) {
		if (!TryReadDefine(ast, out string pageName, out IReadOnlyList<string> deps, out IFunction pageFactory)
			|| !factories.Contains((Node)pageFactory)) {
			return;
		}
		CodeUnit page = new(pageName ?? "page", NamedFunctionsIn((Node)pageFactory.Body),
			new Dictionary<string, string>(StringComparer.Ordinal), AliasesOf(pageFactory, deps));
		Dictionary<string, CodeUnit> units = new(StringComparer.Ordinal);
		CodeUnit UnitOf(string name) {
			if (!units.TryGetValue(name, out CodeUnit unit)) {
				unit = options.Modules is not null && options.Modules.TryGetValue(name, out Script module)
					? ModuleUnit(name, module) : null;
				units[name] = unit;
			}
			return unit;
		}
		List<ChangeHandler> handlers = new();
		foreach (ObjectExpression entry in HandlerEntries(ReturnedObjectLiterals(pageFactory)
			.SelectMany(returned => returned.Properties.OfType<Property>()))) {
			(Property _, string requestName, IFunction handler) = ReadHandlerEntry(entry);
			if (handler is null) {
				continue;
			}
			CallNode start = new("handler", "handler", page, FactsOf(page, (Node)handler));
			(string savesVia, Dictionary<string, ReachedWrite> writes) = Reach(start, UnitOf);
			handlers.Add(new ChangeHandler(requestName == AttributeChangeRequest, (Node)handler,
				AttributesTested((Node)handler), savesVia, writes));
		}
		List<ChangeHandler> savers = handlers.Where(h => h.AnswersAttributeChange && h.SavesVia is not null)
			.ToList();
		foreach (ChangeHandler saver in savers) {
			string[] tested = saver.Attributes?.Order(StringComparer.Ordinal).ToArray();
			string attributes = tested is null ? string.Empty : " for " + string.Join(", ", tested.Select(a => $"`{a}`"));
			string through = saver.SavesVia == "handler" ? string.Empty : $" through `{saver.SavesVia}`";
			budget.TryAdd(RuleFieldChangeSavesRecord, saver.Handler,
				() => $"The `{AttributeChangeRequest}` handler{attributes} sends `{SaveRecordRequest}`{through}: a field "
					+ "change saves a record the user did not save. Save on the user's own action instead.",
				Data(("attributes", tested), ("via", saver.SavesVia)));
		}
		HashSet<string> reported = new(StringComparer.Ordinal);
		foreach (ChangeHandler handler in handlers) {
			foreach ((string attribute, ReachedWrite write) in handler.Writes) {
				// A saving handler that tests no attribute reacts to every attribute, so every plain write starts it.
				if (!savers.Any(s => s.Attributes is null || s.Attributes.Contains(attribute)) || !reported.Add(attribute)) {
					continue;
				}
				// Anchored at the write when it is in the page; a write in a module is reported at the handler that reaches
				// it, with the module function in `via`.
				budget.TryAdd(RuleFieldChangeSavesRecord, write.At ?? handler.Handler,
					() => $"The plain write `$context.{attribute} = …` in `{write.Via}` starts the change handler of "
						+ $"`{attribute}`, which saves the record. Write it with "
						+ "`$context.set(..., { preventAttributeChangeRequest: true })` instead.",
					Data(("attribute", attribute), ("via", write.Via)));
			}
		}
	}

	// The closure of a start node over the call graph: the first function that saves, and each attribute written
	// plainly with the function that writes it.
	private static (string SavesVia, Dictionary<string, ReachedWrite> Writes) Reach(CallNode start, Func<string, CodeUnit> unitOf) {
		HashSet<string> seen = new(StringComparer.Ordinal);
		Stack<CallNode> pending = new();
		pending.Push(start);
		string savesVia = null;
		Dictionary<string, ReachedWrite> writes = new(StringComparer.Ordinal);
		while (pending.Count > 0) {
			CallNode node = pending.Pop();
			if (!seen.Add(node.Key)) {
				continue;
			}
			savesVia ??= node.Facts.Saves ? node.Label : null;
			foreach ((string attribute, Node at) in node.Facts.Writes) {
				writes.TryAdd(attribute, new ReachedWrite(node.Label, ReferenceEquals(node.Unit, start.Unit) ? at : null));
			}
			foreach (CallNode next in NextNodes(node, unitOf)) {
				pending.Push(next);
			}
		}
		return (savesVia, writes);
	}

	private static IEnumerable<CallNode> NextNodes(CallNode node, Func<string, CodeUnit> unitOf) {
		foreach (string called in node.Facts.Calls) {
			if (NodeOf(node.Unit, called) is { } local) {
				yield return local;
			}
		}
		foreach ((string alias, string name) in node.Facts.ModuleCalls) {
			if (node.Unit.Aliases.TryGetValue(alias, out string moduleName) && unitOf(moduleName) is { } module
				&& module.Exports.TryGetValue(name, out string exported) && NodeOf(module, exported) is { } remote) {
				yield return remote;
			}
		}
	}

	private static CallNode NodeOf(CodeUnit unit, string function) =>
		unit.Functions.TryGetValue(function, out Node body)
			? new CallNode($"{unit.Name}.{function}", $"{unit.Name}.{ExportSuffixFree(function)}", unit, FactsOf(unit, body))
			: null;

	private static BodyFacts FactsOf(CodeUnit unit, Node function) {
		if (!unit.Facts.TryGetValue(function, out BodyFacts facts)) {
			facts = BodyFactsOf(function);
			unit.Facts[function] = facts;
		}
		return facts;
	}

	private static BodyFacts BodyFactsOf(Node function) {
		bool saves = false;
		HashSet<string> calls = new(StringComparer.Ordinal);
		List<(string, string)> moduleCalls = new();
		Dictionary<string, Node> writes = new(StringComparer.Ordinal);
		foreach (Node node in DescendantsAndSelf(function)) {
			switch (node) {
				case Literal {Value: SaveRecordRequest}:
					saves = true;
					break;
				case CallExpression {Callee: Identifier {Name: var called}}:
					calls.Add(called);
					break;
				case CallExpression {
					Callee: MemberExpression {Computed: false, Object: Identifier {Name: var alias}, Property: Identifier {Name: var name}}
				}:
					moduleCalls.Add((alias, name));
					break;
				// `UsrMod["persist"](request)`: a static string key is the same call as `UsrMod.persist(request)`.
				case CallExpression {
					Callee: MemberExpression {Computed: true, Object: Identifier {Name: var alias}, Property: Literal {Value: string name}}
				}:
					moduleCalls.Add((alias, name));
					break;
				case AssignmentExpression {
					Operator: Operator.Assignment,
					Left: MemberExpression {Computed: false, Property: Identifier {Name: var attribute}, Object: var target}
				} assignment when IsContextReference(target):
					writes.TryAdd(attribute, assignment);
					break;
			}
		}
		return new BodyFacts(saves, calls, moduleCalls, writes);
	}

	private static bool IsContextReference(Node node) =>
		node is Identifier {Name: "$context"}
			or MemberExpression {Computed: false, Property: Identifier {Name: "$context"}};

	// The attributes a change handler reacts to: string literals it tests `request.attributeName` against with `===`
	// (`==`), with an early exit on `!==` (`!=`: `if (request.attributeName !== "X") return …;`), or as `case` labels of
	// a `switch (request.attributeName)`. Null when it tests none, so it reacts to every attribute.
	private static HashSet<string> AttributesTested(Node handler) {
		HashSet<string> attributes = new(StringComparer.Ordinal);
		foreach (Node node in DescendantsAndSelf(handler)) {
			switch (node) {
				case BinaryExpression {Operator: Operator.StrictEquality or Operator.Equality} equal:
					AddComparedAttribute(equal, attributes);
					break;
				case IfStatement {Test: BinaryExpression {Operator: Operator.StrictInequality or Operator.Inequality} notEqual} guard
					when Exits(guard.Consequent):
					AddComparedAttribute(notEqual, attributes);
					break;
				case SwitchStatement {Discriminant: var discriminant} choice when IsAttributeName(discriminant):
					attributes.UnionWith(choice.Cases.Select(c => (c.Test as Literal)?.Value).OfType<string>());
					break;
			}
		}
		return attributes.Count > 0 ? attributes : null;
	}

	private static void AddComparedAttribute(BinaryExpression test, HashSet<string> attributes) {
		foreach ((Node a, Node b) in new[] {(test.Left, test.Right), (test.Right, test.Left)}) {
			if (IsAttributeName(a) && b is Literal {Value: string attribute}) {
				attributes.Add(attribute);
			}
		}
	}

	private static bool IsAttributeName(Node node) =>
		node is MemberExpression {Computed: false, Property: Identifier {Name: "attributeName"}};

	// True when the statement always leaves the handler: a return or a throw, or a block that ends in one.
	private static bool Exits(Statement statement) =>
		statement switch {
			ReturnStatement or ThrowStatement => true,
			BlockStatement {Body.Count: > 0} block => Exits(block.Body[^1]),
			_ => false
		};

	// A module read for the rule: its functions, its exports and its define aliases. An export is a local function
	// the returned object names (`return { save }`), or a function written as its value; when the module returns a
	// local object, that object's properties and the members assigned to it (`api.save = function () {}`) count too.
	private static CodeUnit ModuleUnit(string name, Script module) {
		if (!TryReadDefine(module, out _, out IReadOnlyList<string> deps, out IFunction factory)) {
			return null;
		}
		Dictionary<string, Node> functions = NamedFunctionsIn((Node)factory.Body);
		Dictionary<string, string> exports = new(StringComparer.Ordinal);
		foreach ((string key, Node value) in ExportedProperties(factory)) {
			if (key is null) {
				continue;
			}
			if (value is Identifier {Name: var local} && functions.ContainsKey(local)) {
				exports[key] = local;
			} else if (value is IFunction) {
				string local2 = functions.ContainsKey(key) ? key + ExportSuffix : key;
				functions[local2] = value;
				exports[key] = local2;
			}
		}
		return new CodeUnit(name, functions, exports, AliasesOf(factory, deps));
	}

	// Marks an inline export whose key a local function already uses; internal to the walk, never shown.
	private const string ExportSuffix = "#export";

	private static string ExportSuffixFree(string function) =>
		function.EndsWith(ExportSuffix, StringComparison.Ordinal) ? function[..^ExportSuffix.Length] : function;

	// The properties of the object the factory returns: a concise arrow body (`() => ({ save })`), or each `return`
	// of a block body, directly or through a local variable.
	private static IEnumerable<(string Key, Node Value)> ExportedProperties(IFunction factory) {
		if (factory.Body is ObjectExpression concise) {
			foreach (Property property in concise.Properties.OfType<Property>()) {
				yield return (TryGetStaticPropertyName(property), property.Value);
			}
			yield break;
		}
		if (factory.Body is not FunctionBody body) {
			yield break;
		}
		foreach (ReturnStatement exit in body.Body.OfType<ReturnStatement>()) {
			switch (exit.Argument) {
				case ObjectExpression literal:
					foreach (Property property in literal.Properties.OfType<Property>()) {
						yield return (TryGetStaticPropertyName(property), property.Value);
					}
					break;
				case Identifier {Name: var returned}:
					foreach (Node node in DescendantsAndSelf(body)) {
						if (node is VariableDeclarator {Id: Identifier {Name: var declared}, Init: ObjectExpression init}
							&& declared == returned) {
							foreach (Property property in init.Properties.OfType<Property>()) {
								yield return (TryGetStaticPropertyName(property), property.Value);
							}
						} else if (node is AssignmentExpression {
								Operator: Operator.Assignment,
								Left: MemberExpression {Computed: false, Object: Identifier {Name: var target}, Property: Identifier {Name: var member}}
							} assignment && target == returned) {
							yield return (member, assignment.Right);
						}
					}
					break;
			}
		}
	}

	// `function f() {}` and `const f = () => {}` anywhere in the subtree, by name (the first of a name wins).
	private static Dictionary<string, Node> NamedFunctionsIn(Node root) {
		Dictionary<string, Node> functions = new(StringComparer.Ordinal);
		foreach (Node node in DescendantsAndSelf(root)) {
			if (NamedFunctionOf(node) is ({ } name, { } function)) {
				functions.TryAdd(name, function);
			}
		}
		return functions;
	}

	// Each `define` parameter with the module the dependency list names at its position.
	private static Dictionary<string, string> AliasesOf(IFunction factory, IReadOnlyList<string> deps) {
		Dictionary<string, string> aliases = new(StringComparer.Ordinal);
		for (int i = 0; i < factory.Params.Count && i < deps.Count; i++) {
			if (factory.Params[i] is Identifier {Name: var alias} && deps[i] is not null) {
				aliases[alias] = deps[i];
			}
		}
		return aliases;
	}

	/// <summary>
	/// Reads the script's top-level <c>define([name,] [deps], factory)</c>: its name (null when it has none), its
	/// dependency list (null entries for non-literal elements) and its factory. False when the script has no such call.
	/// </summary>
	internal static bool TryReadDefine(Script ast, out string name, out IReadOnlyList<string> deps, out IFunction factory) {
		name = null;
		deps = [];
		factory = null;
		CallExpression define = ast?.Body.OfType<ExpressionStatement>().Select(s => s.Expression)
			.OfType<CallExpression>().FirstOrDefault(call => call.Callee is Identifier {Name: DefineGlobalName});
		if (define is null || define.Arguments.OfType<IFunction>().FirstOrDefault() is not { } found) {
			return false;
		}
		factory = found;
		name = (define.Arguments.FirstOrDefault() as Literal)?.Value as string;
		deps = define.Arguments.OfType<ArrayExpression>().FirstOrDefault()?.Elements
			.Select(element => (element as Literal)?.Value as string).ToList() ?? [];
		return true;
	}
}
