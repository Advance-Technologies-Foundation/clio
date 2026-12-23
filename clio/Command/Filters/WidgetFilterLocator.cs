using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Command.Filters;

/// <summary>
/// A stored filter group found in a page body, with the schema the runtime runs it against; null when the body does
/// not name one, so only the group's shape can be checked. A partial group holds only what a merge changes in the
/// filter the page inherits.
/// </summary>
internal sealed record PageWidgetFilter(string Path, string? RootSchemaName, JsonElement Group, string? GroupRootSchemaName) {
	internal bool IsPartial { get; init; }
}

/// <summary>
/// Finds stored filter groups in any diff of a page body, or in its whole view-model or model config: a data-providing
/// block (<c>schemaName</c> + <c>filters.filter</c>, as in chart series and indicators), an entity block whose
/// <c>filters</c> is the group itself (funnel), an <c>aggregationConfig.filter</c> (data-source and page attributes,
/// data-grid columns), and any other object of the platform's <c>IFilterGroup</c> type - <c>filterType</c> 6, an
/// <c>items</c> map and a <c>logicalOperation</c> - such as a list's <c>_PredefinedFilter</c> value. Inserts and
/// merges are both scanned, since a merge that edits a filter is the common way an agent changes one.
/// </summary>
internal static class WidgetFilterLocator {

	private const string ViewConfigDiffMarker = "SCHEMA_VIEW_CONFIG_DIFF";
	// Older page bodies carry the same diff under the pre-Freedom-UI marker name.
	private const string LegacyDiffMarker = "SCHEMA_DIFF";

	private static readonly (string Marker, string Label)[] ModelConfigDiffs = [
		("SCHEMA_VIEW_MODEL_CONFIG_DIFF", "viewModelConfigDiff"),
		("SCHEMA_MODEL_CONFIG_DIFF", "modelConfigDiff")
	];

	// A page that is not a replacement stores its view model and model as one object instead of a diff.
	private static readonly (string Marker, string Label)[] WholeModelConfigs = [
		("SCHEMA_VIEW_MODEL_CONFIG", "viewModelConfig"),
		("SCHEMA_MODEL_CONFIG", "modelConfig")
	];

	private static readonly JsonDocumentOptions DiffOptions = new() {
		AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256
	};

	// Null when the view-config diff is present but is not readable JSON. A model-config section that is not readable
	// JSON is skipped: only its own filters go unchecked, and the widget ones are still checked.
	internal static IReadOnlyList<PageWidgetFilter>? Locate(string body) {
		List<PageWidgetFilter> found = [];
		if (string.IsNullOrEmpty(body)) {
			return found;
		}
		if (PageSchemaSectionReader.TryRead(body, out string viewConfig, ViewConfigDiffMarker, LegacyDiffMarker)
			&& !TryWalkDiff(viewConfig, (operation, _) => OperationName(operation), mergesDeep: false, found)) {
			return null;
		}
		foreach ((string marker, string label) in ModelConfigDiffs) {
			if (PageSchemaSectionReader.TryRead(body, out string modelConfig, marker)) {
				_ = TryWalkDiff(modelConfig, (_, index) => $"{label}[{index}]", mergesDeep: true, found);
			}
		}
		foreach ((string marker, string label) in WholeModelConfigs) {
			if (PageSchemaSectionReader.TryRead(body, out string modelConfig, marker)) {
				WalkWholeConfig(modelConfig, label, found);
			}
		}
		return found;
	}

	private static void WalkWholeConfig(string content, string label, List<PageWidgetFilter> found) {
		JsonDocument document;
		try {
			document = JsonDocument.Parse(content, DiffOptions);
		} catch (JsonException) {
			return;
		}
		using (document) {
			Walk(document.RootElement, label, found);
		}
	}

	// False when the diff is not readable JSON. A merge replaces whole values in the view-config diff and merges them
	// deep in the model-config ones (JsonDiffApplier.Merge, JsonPathDiffApplier.Merge).
	private static bool TryWalkDiff(string content, Func<JsonElement, int, string> operationLabel, bool mergesDeep,
		List<PageWidgetFilter> found) {
		JsonDocument document;
		try {
			document = JsonDocument.Parse(content, DiffOptions);
		} catch (JsonException) {
			return false;
		}
		using (document) {
			if (document.RootElement.ValueKind != JsonValueKind.Array) {
				return true;
			}
			int index = 0;
			foreach (JsonElement operation in document.RootElement.EnumerateArray()) {
				if (operation.ValueKind == JsonValueKind.Object && operation.TryGetProperty("values", out JsonElement values)) {
					List<PageWidgetFilter> filters = [];
					Walk(values, $"{operationLabel(operation, index)}.values", filters);
					bool isPartial = mergesDeep && IsMerge(operation);
					found.AddRange(filters.Select(filter => filter with { IsPartial = isPartial }));
				}
				index++;
			}
		}
		return true;
	}

	private static bool IsMerge(JsonElement operation) =>
		operation.TryGetProperty("operation", out JsonElement kind) && kind.ValueKind == JsonValueKind.String
			&& kind.ValueEquals("merge");

	private static string OperationName(JsonElement operation) =>
		operation.TryGetProperty("name", out JsonElement nameElement) && nameElement.ValueKind == JsonValueKind.String
			? nameElement.GetString()
			: "?";

	private static void Walk(JsonElement node, string path, List<PageWidgetFilter> found) {
		switch (node.ValueKind) {
			case JsonValueKind.Object:
				WalkObject(node, path, found);
				break;
			case JsonValueKind.Array:
				int index = 0;
				foreach (JsonElement item in node.EnumerateArray()) {
					Walk(item, $"{path}[{index}]", found);
					index++;
				}
				break;
		}
	}

	private static void WalkObject(JsonElement node, string path, List<PageWidgetFilter> found) {
		if (IsFilterGroup(node)) {
			string? root = ReadRoot(node, "rootSchemaName");
			found.Add(new PageWidgetFilter(path, root, node.Clone(), root));
			return;
		}
		bool hasSlotFilter = TryGetFilter(node, path, out PageWidgetFilter? filter);
		if (hasSlotFilter) {
			found.Add(filter);
		}
		bool hasAggregationFilter = TryGetAggregationFilter(node, path, out PageWidgetFilter? aggregationFilter);
		if (hasAggregationFilter) {
			found.Add(aggregationFilter);
		}
		foreach (JsonProperty property in node.EnumerateObject()) {
			if ((hasSlotFilter && property.NameEquals("filters"))
				|| (hasAggregationFilter && property.NameEquals("aggregationConfig"))) {
				continue;
			}
			Walk(property.Value, $"{path}.{property.Name}", found);
		}
	}

	// The required members of the platform's IFilterGroup type. A group nested in it is the reader's to walk.
	private static bool IsFilterGroup(JsonElement node) =>
		EsqFilterMembers.TryGet(node, EsqFilterMembers.FilterType, out JsonElement filterType)
		&& filterType.ValueKind == JsonValueKind.Number
		&& filterType.TryGetInt32(out int kind) && kind == EsqFilterCodes.FilterGroup
		&& EsqFilterMembers.TryGet(node, EsqFilterMembers.Items, out JsonElement items)
		&& items.ValueKind == JsonValueKind.Object
		&& EsqFilterMembers.TryGet(node, EsqFilterMembers.LogicalOperation, out _);

	private static bool TryGetFilter(JsonElement node, string path, out PageWidgetFilter? filter) {
		filter = null;
		if (!node.TryGetProperty("filters", out JsonElement filters) || filters.ValueKind != JsonValueKind.Object) {
			return false;
		}
		bool isProviding = filters.TryGetProperty("filter", out JsonElement providingGroup)
			&& providingGroup.ValueKind == JsonValueKind.Object;
		JsonElement group = isProviding ? providingGroup : filters;
		if (!group.TryGetProperty("items", out _)) {
			return false;
		}
		string? groupRoot = ReadRoot(group, "rootSchemaName");
		string? root = ReadRoot(node, "schemaName") ?? groupRoot;
		filter = new PageWidgetFilter(isProviding ? $"{path}.filters.filter" : $"{path}.filters", root, group.Clone(), groupRoot);
		return true;
	}

	// The runtime runs it as a sub-query on the aggregated schema, which only the group's rootSchemaName names; the
	// attribute's data source is the wrong root, so a group without one has only its shape checked.
	private static bool TryGetAggregationFilter(JsonElement node, string path, out PageWidgetFilter? filter) {
		filter = null;
		if (!node.TryGetProperty("aggregationConfig", out JsonElement aggregation) || aggregation.ValueKind != JsonValueKind.Object
			|| !aggregation.TryGetProperty("filter", out JsonElement group) || group.ValueKind != JsonValueKind.Object
			|| !group.TryGetProperty("items", out _)) {
			return false;
		}
		string? root = ReadRoot(group, "rootSchemaName");
		filter = new PageWidgetFilter($"{path}.aggregationConfig.filter", root, group.Clone(), root);
		return true;
	}

	private static string? ReadRoot(JsonElement element, string property) =>
		element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
			&& !string.IsNullOrWhiteSpace(value.GetString())
			? value.GetString()
			: null;
}
