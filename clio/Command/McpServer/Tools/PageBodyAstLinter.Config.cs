using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Rules over the configuration sections a page factory returns (<c>viewConfig*</c>, <c>viewModelConfig*</c>,
/// <c>modelConfig*</c>) and over the requests its handlers declare. Ported from the Classic-to-Freedom migration
/// toolkit (<c>quality.mjs</c>, <c>codemap.mjs</c>) with the same rule ids (ENG-108577).
/// </summary>
internal static partial class PageBodyAstLinter {

	#region Rule identifiers

	internal const string RuleWidgetFilterPinnedRecord = "widget-filter-pinned-record";
	internal const string RuleGeneratedIdNotUnique = "generated-id-not-unique";
	internal const string RuleRequestWithoutSender = "request-without-sender";

	#endregion

	// The keys whose GUID value is a generated element id (unique on the page), not a record id.
	private static readonly HashSet<string> LocalIdKeys = new(StringComparer.Ordinal) {"id", "uId"};

	// Ids that share all but their last characters were typed in sequence; this many of them make a run.
	private const int SequencePrefixLength = 32;
	private const int MinSequenceLength = 3;

	private const string DefaultPrimaryDataSource = "PDS";
	private const string PlatformRequestPrefix = "crt.";

	// One GUID value of a section: how it was written, how often, and where it first appeared.
	private sealed class GuidOccurrence(string value, Node first) {
		public string Value { get; } = value;
		public Node First { get; } = first;
		public int Count { get; set; } = 1;
	}

	// Where a config node sits: the nearest element's name, the attribute paths the nearest `dependencies` binds to
	// the page, and whether it or a group around it is switched off (`isEnabled: false`).
	private readonly record struct ConfigScope(string Element, IReadOnlyList<string> Dependencies, bool Disabled);

	// What one config walk collects. `LocalIds` is null outside the view sections: an `id` there is not reported.
	private sealed record ConfigWalk(string Entity, bool ListPage, Dictionary<string, GuidOccurrence> RecordIds,
		Dictionary<string, GuidOccurrence> LocalIds, HashSet<string> Pinned, LintFindingBudget Budget);

	private static void CheckPageConfig(Script ast, HashSet<Node> factories, PageLintOptions options,
		LintFindingBudget budget) {
		List<Property> returned = factories.OfType<IFunction>().SelectMany(ReturnedObjectLiterals)
			.SelectMany(literal => literal.Properties.OfType<Property>()).ToList();
		List<Property> configSections = returned.Where(p => TryGetStaticPropertyName(p) is { } key && PageConfigKeys.Contains(key))
			.ToList();
		string entity = string.IsNullOrWhiteSpace(options.PageEntity) ? PageEntityOf(configSections) : options.PageEntity;
		Dictionary<string, GuidOccurrence> localIds = new(StringComparer.Ordinal);
		foreach (Property section in configSections) {
			bool view = IsViewSection(section);
			ConfigWalk walk = new(entity, options.ListPage, new Dictionary<string, GuidOccurrence>(StringComparer.Ordinal),
				view ? localIds : null, new HashSet<string>(StringComparer.Ordinal), budget);
			WalkConfig(section.Value, new ConfigScope(null, [], false), walk, depth: 0, key: string.Empty);
			foreach (GuidOccurrence id in walk.RecordIds.Values) {
				string times = id.Count > 1 ? $" ({id.Count} times)" : string.Empty;
				budget.TryAdd(RuleGuidLiteralDataReference, id.First,
					() => $"Record id `{id.Value}`{times} is written into `{TryGetStaticPropertyName(section)}`. A lookup "
						+ "value the Designer wrote is fine; a record the page logic depends on belongs in the project's "
						+ "constants module (declared in SCHEMA_DEPS) or a system setting.",
					() => RecordIdData(id.Value, id.Count));
			}
		}
		ReportLocalIds(localIds, budget);
		// Only where the page's modules are known (lint-page): without them a request that an imported module sends
		// would be reported as having no sender on every save.
		if (options.Modules is not null && configSections.Any(IsViewSection)) {
			CheckRequestsWithoutSender(ast, returned, options, budget);
		}
	}

	private static bool IsViewSection(Property section) =>
		TryGetStaticPropertyName(section) is "viewConfig" or "viewConfigDiff";

	private static void WalkConfig(Node node, ConfigScope scope, ConfigWalk walk, int depth, string key) {
		if (node is null || depth > MaxAstDepth) {
			return;
		}
		switch (node) {
			case ObjectExpression obj: {
				ConfigScope inner = InnerScope(obj, scope);
				if (IsFilterNode(obj) && !inner.Disabled) {
					CheckPinnedFilter(obj, inner, walk);
				}
				foreach (Property property in obj.Properties.OfType<Property>()) {
					string childKey = TryGetStaticPropertyName(property) ?? string.Empty;
					if (property.Value is Literal {Value: string text}) {
						NoteGuid(childKey, text, property.Value, walk);
					} else {
						WalkConfig(property.Value, inner, walk, depth + 1, childKey);
					}
				}
				break;
			}
			case ArrayExpression list:
				// A value held in a list is read as the value of the property that holds the list.
				foreach (Node element in list.Elements) {
					if (element is Literal {Value: string text}) {
						NoteGuid(key, text, element, walk);
					} else {
						WalkConfig(element, scope, walk, depth + 1, key);
					}
				}
				break;
		}
	}

	private static ConfigScope InnerScope(ObjectExpression node, ConfigScope scope) {
		bool isElement = StringValueOf(node, "name") is not null
			&& (StringValueOf(node, "type") is not null || ValueOf(node, "values") is not null);
		IReadOnlyList<string> dependencies = ValueOf(node, "dependencies") is ArrayExpression bound
			? bound.Elements.OfType<ObjectExpression>().Select(d => StringValueOf(d, "attributePath"))
				.Where(path => path is not null).ToList()
			: scope.Dependencies;
		bool disabled = scope.Disabled || ValueOf(node, "isEnabled") is Literal {Value: false};
		return new ConfigScope(isElement ? StringValueOf(node, "name") : scope.Element, dependencies, disabled);
	}

	private static void NoteGuid(string key, string value, Node at, ConfigWalk walk) {
		if (!ODataKeyFormatter.IsGuid(value)) {
			return;
		}
		Dictionary<string, GuidOccurrence> into = LocalIdKeys.Contains(key) ? walk.LocalIds : walk.RecordIds;
		if (into is null) {
			return;
		}
		string normalized = value.ToLowerInvariant();
		if (into.TryGetValue(normalized, out GuidOccurrence seen)) {
			seen.Count++;
		} else {
			into[normalized] = new GuidOccurrence(value, at);
		}
	}

	#region widget-filter-pinned-record

	private static bool IsFilterNode(ObjectExpression node) =>
		ValueOf(node, "leftExpression") is not null
		&& (ValueOf(node, "rightExpressions") is ArrayExpression || ValueOf(node, "rightExpression") is not null);

	// A widget filter that compares a column to one record of the page's own object - by the filter's
	// `referenceSchemaName`, or by a column the widget's `dependencies` already bind to the page - shows that one
	// record's data on every record the page opens. A list page opens no record, so only the bound column counts there.
	private static void CheckPinnedFilter(ObjectExpression filter, ConfigScope scope, ConfigWalk walk) {
		string column = ValueOf(filter, "leftExpression") is ObjectExpression left
			? StringValueOf(left, "columnPath") ?? string.Empty : string.Empty;
		bool ofPageObject = !walk.ListPage && walk.Entity is not null
			&& StringValueOf(filter, "referenceSchemaName") == walk.Entity;
		if (!ofPageObject && !(column.Length > 0 && scope.Dependencies.Contains(column))) {
			return;
		}
		foreach ((string recordId, string caption) in LiteralRecords(filter)) {
			if (!walk.Pinned.Add($"{scope.Element}|{column}|{recordId.ToLowerInvariant()}")) {
				continue;
			}
			string shown = caption.Length > 0 ? $"`{caption}` (`{recordId}`)" : $"`{recordId}`";
			string element = scope.Element is null ? "A widget" : $"`{scope.Element}`";
			walk.Budget.TryAdd(RuleWidgetFilterPinnedRecord, filter,
				() => $"{element} filters `{(column.Length > 0 ? column : "?")}` to the one record {shown}, so every "
					+ "record the page opens shows that record's data. Filter by the page's record (the widget's "
					+ "`dependencies`), or confirm the fixed record with the user.",
				Data(("element", scope.Element), ("column", column), ("recordId", recordId)));
		}
	}

	// The record ids a filter's right side names literally, each with its caption. A parameter value is an id, a
	// lookup value (`{ value, Id, displayValue }`) or a list of either (an "in list" comparison).
	private static IEnumerable<(string RecordId, string Caption)> LiteralRecords(ObjectExpression filter) {
		IEnumerable<Node> rights = ValueOf(filter, "rightExpressions") is ArrayExpression many
			? many.Elements : [ValueOf(filter, "rightExpression")];
		foreach (Node right in rights) {
			Node value = right is ObjectExpression expression && ValueOf(expression, "parameter") is ObjectExpression parameter
				? ValueOf(parameter, "value") : null;
			IEnumerable<Node> values = value is ArrayExpression list ? list.Elements : [value];
			foreach (Node one in values) {
				if (LiteralRecord(one) is { } record) {
					yield return record;
				}
			}
		}
	}

	private static (string RecordId, string Caption)? LiteralRecord(Node value) {
		IEnumerable<string> ids = value switch {
			Literal {Value: string text} => [text],
			ObjectExpression lookup => new[] {StringValueOf(lookup, "value"), StringValueOf(lookup, "Id")}
				.Where(id => id is not null),
			_ => []
		};
		string recordId = ids.FirstOrDefault(ODataKeyFormatter.IsGuid);
		if (recordId is null) {
			return null;
		}
		string caption = value is ObjectExpression shown ? StringValueOf(shown, "displayValue") ?? string.Empty : string.Empty;
		return (recordId, caption);
	}

	// The page's own object: the `entitySchemaName` of its primary data source (`primaryDataSourceName`, default PDS).
	// The data source is found in every shape a model config writes it: as a property named after it (`modelConfig`,
	// or a merge at `["dataSources"]`), as an insert at `["dataSources"]` with `propertyName` naming it, as a merge at
	// `["dataSources", "<name>"]` (the definition is the operation's `values`), or as a merge at
	// `["dataSources", "<name>", "config"]` (the operation's `values` is the config itself). The diff applies in source
	// order, so a later definition overrides an earlier one: the last `primaryDataSourceName` and the last
	// `entitySchemaName` given to that source win.
	private static string PageEntityOf(IReadOnlyList<Property> configSections) {
		List<Node> modelNodes = configSections
			.Where(p => TryGetStaticPropertyName(p) is "modelConfig" or "modelConfigDiff")
			.SelectMany(p => DescendantsAndSelf(p.Value)).ToList();
		string primary = modelNodes.OfType<Property>()
			.Where(p => TryGetStaticPropertyName(p) == "primaryDataSourceName")
			.Select(p => (p.Value as Literal)?.Value as string).LastOrDefault(name => name is not null)
			?? DefaultPrimaryDataSource;
		return modelNodes.Select(node => PrimarySourceConfig(node, primary))
			.Select(config => config is null ? null : StringValueOf(config, "entitySchemaName"))
			.LastOrDefault(name => !string.IsNullOrWhiteSpace(name));
	}

	// The config a model-config node gives the primary data source: the `config` of a property named after it, the
	// `config` of an operation's `values` defining it, or the `values` of an operation at its `config`; else null.
	private static ObjectExpression PrimarySourceConfig(Node node, string primary) {
		if (node is Property property && TryGetStaticPropertyName(property) == primary
			&& property.Value is ObjectExpression source) {
			return ValueOf(source, "config") as ObjectExpression;
		}
		if (node is not ObjectExpression operation || ValueOf(operation, "values") is not ObjectExpression values) {
			return null;
		}
		(string name, bool isConfig) = DataSourceOperationTarget(operation);
		if (name != primary) {
			return null;
		}
		return isConfig ? values : ValueOf(values, "config") as ObjectExpression;
	}

	// The data source a model-config diff operation defines: `propertyName` of an operation at `["dataSources"]`, or
	// the second step of an operation at `["dataSources", "<name>"]`; `IsConfig` when the path goes on to `"config"`,
	// so the operation's values are the data source's config. A null name for any other operation.
	private static (string Name, bool IsConfig) DataSourceOperationTarget(ObjectExpression operation) {
		if (ValueOf(operation, "path") is not ArrayExpression path
			|| path.Elements.FirstOrDefault() is not Literal {Value: "dataSources"}) {
			return (null, false);
		}
		return path.Elements.Count switch {
			1 => (StringValueOf(operation, "propertyName"), false),
			2 => ((path.Elements[1] as Literal)?.Value as string, false),
			3 when path.Elements[2] is Literal {Value: "config"} => ((path.Elements[1] as Literal)?.Value as string, true),
			_ => (null, false)
		};
	}

	#endregion

	#region generated-id-not-unique

	// A generated element id (`id`, `uId` in the view config) given to two elements; and ids typed in sequence, which
	// are unique and work but were not generated.
	private static void ReportLocalIds(Dictionary<string, GuidOccurrence> localIds, LintFindingBudget budget) {
		foreach (GuidOccurrence id in localIds.Values.Where(id => id.Count > 1)) {
			budget.TryAdd(RuleGeneratedIdNotUnique, id.First,
				() => $"`{id.Value}` is the id of {id.Count} elements. Generate each id once (`crypto.randomUUID()`) "
					+ "and keep it on every later save.",
				Data(("id", id.Value), ("count", id.Count)));
		}
		IEnumerable<List<GuidOccurrence>> runs = localIds.Values
			.GroupBy(id => id.Value.ToLowerInvariant()[..SequencePrefixLength], StringComparer.Ordinal)
			.Select(group => group.ToList()).Where(group => group.Count >= MinSequenceLength);
		foreach (List<GuidOccurrence> run in runs) {
			List<string> sorted = run.Select(id => id.Value).Order(StringComparer.Ordinal).ToList();
			Node first = run.MinBy(id => id.First.Start).First;
			budget.TryAdd(RuleGeneratedIdNotUnique, first,
				() => $"{run.Count} ids differ only in their last characters (`{sorted[0]}` … `{sorted[^1]}`): typed in "
					+ "sequence, not generated. Generate each id (`crypto.randomUUID()`).",
				Data(("typedInSequence", true), ("count", run.Count)));
		}
	}

	#endregion

	#region request-without-sender

	// A request the page declares a handler for (`{ request: "usr.X", handler }`) that nothing on the page sends: no
	// other code of the body names it, no view element binds it, and no module passed with the page does. A handler
	// naming its own request (`request.type === "usr.X"`, a log line) does not send it. Platform requests (`crt.*`)
	// are sent by the platform. Checked only when the body has a view config: without it nobody knows what the
	// buttons send.
	private static void CheckRequestsWithoutSender(Script ast, IReadOnlyList<Property> returned, PageLintOptions options,
		LintFindingBudget budget) {
		List<(Property Request, string Name, Node Handler)> declared = HandlerEntries(returned)
			.Select(ReadHandlerEntry).Where(entry => entry.RequestName is not null)
			.Select(entry => (entry.Request, entry.RequestName, (Node)entry.Handler)).ToList();
		if (declared.Count == 0) {
			return;
		}
		HashSet<string> names = new(declared.Select(entry => entry.Name), StringComparer.Ordinal);
		HashSet<Node> declarations = new(declared.Select(entry => (Node)entry.Request.Value), NodeReferenceComparer.Instance);
		HashSet<string> sent = new(StringComparer.Ordinal);
		// Only a literal naming a declared request can send one, so every other literal is skipped before the range checks.
		foreach (Node node in DescendantsAndSelf(ast)) {
			if (node is Literal {Value: string text} && names.Contains(text) && !declarations.Contains(node)
				&& !declared.Any(entry => entry.Name == text && entry.Handler is not null && Within(node, entry.Handler))) {
				sent.Add(text);
			}
		}
		foreach (Script module in options.Modules?.Values ?? []) {
			sent.UnionWith(DescendantsAndSelf(module).OfType<Literal>().Select(l => l.Value).OfType<string>()
				.Where(names.Contains));
		}
		HashSet<string> reported = new(StringComparer.Ordinal);
		foreach ((Property request, string name, Node _) in declared) {
			if (name.StartsWith(PlatformRequestPrefix, StringComparison.Ordinal) || sent.Contains(name)
				|| !reported.Add(name)) {
				continue;
			}
			budget.TryAdd(RuleRequestWithoutSender, request,
				() => $"`{name}` has a handler, but nothing on this page sends it: no view element binds it and no code "
					+ "of the page names it. Remove the handler, or bind the request where the user starts it. A page "
					+ "that another page sends it from can ignore this.",
				Data(("request", name)));
		}
	}

	#endregion

	/// <summary>
	/// The sections a page's <c>define</c> factory returns (<c>handlers</c>, <c>viewConfigDiff</c>, ...), each with the
	/// positions it spans (1-based line and column, as findings carry them), so a finding can name the section it is
	/// in. Positions, not lines: a page written on one line has every section on that line. Empty when the script has
	/// no page factory.
	/// </summary>
	internal static IReadOnlyList<(string Section, (int Line, int Column) Start, (int Line, int Column) End)>
		SectionRanges(Script ast) {
		if (!TryReadDefine(ast, out _, out _, out IFunction factory)) {
			return [];
		}
		return ReturnedObjectLiterals(factory).SelectMany(returned => returned.Properties.OfType<Property>())
			.Where(p => TryGetStaticPropertyName(p) is not null)
			.Select(p => (TryGetStaticPropertyName(p), (p.Location.Start.Line, p.Location.Start.Column + 1),
				(p.Location.End.Line, p.Location.End.Column + 1))).ToList();
	}

	// The value of an object literal's property, by its static key; null when there is none.
	private static Node ValueOf(ObjectExpression node, string key) =>
		node.Properties.OfType<Property>().FirstOrDefault(p => TryGetStaticPropertyName(p) == key)?.Value;

	private static string StringValueOf(ObjectExpression node, string key) =>
		(ValueOf(node, key) as Literal)?.Value as string;
}
