using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command.Filters;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Walks the <c>filters</c> tree of an <c>execute-esq</c> SelectQuery and refuses the shapes Creatio's DataService
/// cannot build, naming the offending path and the shape that works, before anything is sent.
/// </summary>
/// <remarks>
/// <para>
/// The DataService answers these shapes with an opaque exception, and an agent cannot recover from it: a group
/// (<c>filterType</c> 6) with no <c>items</c> - typically a comparison written straight at the root - fails with
/// <c>NullReferenceException</c>; a filter with no <c>filterType</c> fails with <c>NotSupportedException: None</c>.
/// SOURCE: <c>Terrasoft.Nui.ServiceModel.Extensions.QueryExtension</c> (<c>CreateFilter</c>,
/// <c>CreateFilterGroupFilter</c>, <c>CreateCompareFilter</c>, ...) and the <c>FilterType</c> enum in
/// <c>Terrasoft.Core.Entities</c>.
/// </para>
/// <para>
/// The checks mirror only what the server itself requires, so a query the server runs is never refused here: the
/// root may be any filter kind, not only a group (the server adds a root comparison as is); a filter whose
/// <c>isEnabled</c> reads as false is skipped by the server, so it is not inspected. Where the server's binder may be
/// looser than JSON - a member name in another case, a <c>filterType</c> or <c>isEnabled</c> written as text, a member
/// sent twice - the reading that refuses less is taken (the last of duplicate members, as a last-wins reader keeps).
/// That leniency is deliberate and NOT a claim about the server: a shape accepted here that the server cannot bind
/// still comes back with the server's own error, as before. Expression contents and subqueries inside expressions are
/// not inspected.
/// </para>
/// </remarks>
internal static class ExecuteEsqFilterValidator {

	private const int FilterGroup = EsqFilterCodes.FilterGroup;
	private const int SegmentFilter = EsqFilterCodes.SegmentFilter;

	private const string FilterTypeMember = "filterType";
	private const string ItemsMember = "items";
	private const string IsEnabledMember = "isEnabled";
	private const string LeftExpressionMember = "leftExpression";
	private const string RightExpressionMember = "rightExpression";
	private const string RightExpressionsMember = "rightExpressions";
	private const string SubFiltersMember = "subFilters";

	// Deep enough for any real filter tree; a deeper one is refused instead of risking the stack.
	private const int MaxDepth = 64;

	/// <summary>A filter group holding one comparison, the shape every refusal points at.</summary>
	internal const string GroupExample =
		"{\"filterType\":6,\"items\":{\"byName\":{\"filterType\":1,\"comparisonType\":3,"
		+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"Name\"},"
		+ "\"rightExpression\":{\"expressionType\":2,\"parameter\":{\"dataValueType\":1,\"value\":\"Acme\"}}}}}";

	private const string ValidKinds =
		"1 (compare), 2 (is null), 3 (between), 4 (in), 5 (exists), 6 (group), 7 (segment)";

	// Members each filter kind must carry, as the server's Create*Filter methods check them.
	private static readonly Dictionary<int, string[]> RequiredMembers = new() {
		[EsqFilterCodes.CompareFilter] = [LeftExpressionMember, RightExpressionMember],
		[EsqFilterCodes.IsNullFilter] = [LeftExpressionMember],
		[EsqFilterCodes.BetweenFilter] = [LeftExpressionMember, "rightLessExpression", "rightGreaterExpression"],
		[EsqFilterCodes.InFilter] = [LeftExpressionMember, RightExpressionsMember],
		[EsqFilterCodes.ExistsFilter] = [LeftExpressionMember],
		[SegmentFilter] = ["segmentFilterOptions"]
	};

	private static readonly Dictionary<string, int> KindNames = new(StringComparer.OrdinalIgnoreCase) {
		["CompareFilter"] = EsqFilterCodes.CompareFilter,
		["IsNullFilter"] = EsqFilterCodes.IsNullFilter,
		["Between"] = EsqFilterCodes.BetweenFilter,
		["InFilter"] = EsqFilterCodes.InFilter,
		["Exists"] = EsqFilterCodes.ExistsFilter,
		["FilterGroup"] = FilterGroup,
		["Segment"] = SegmentFilter
	};

	/// <summary>
	/// Returns why the query's <c>filters</c> cannot be built by the DataService, or <see langword="null"/> when
	/// there are none or every enabled filter has a buildable shape.
	/// </summary>
	/// <param name="query">The SelectQuery object.</param>
	internal static string? Validate(JsonElement query) {
		if (query.ValueKind != JsonValueKind.Object
			|| !TryGetMember(query, "filters", out JsonElement filters)
			|| filters.ValueKind == JsonValueKind.Null) {
			return null;
		}
		string? problem = CheckFilter(filters, "query.filters", 0);
		return problem is null
			? null
			: $"{problem} Nothing was executed. A filter group looks like {GroupExample}; groups nest the same way "
				+ "(get-guidance name=esq-filters).";
	}

	private static string? CheckFilter(JsonElement filter, string path, int depth) {
		if (depth > MaxDepth) {
			return $"'{path}' nests filters deeper than {MaxDepth} levels.";
		}
		if (filter.ValueKind != JsonValueKind.Object) {
			return $"'{path}' must be a filter object, not {Describe(filter)}.";
		}
		if (TryGetMember(filter, IsEnabledMember, out JsonElement enabled) && IsFalse(enabled)) {
			// The server skips a disabled filter entirely, so its shape cannot break the query.
			return null;
		}
		bool hasItems = TryGetMember(filter, ItemsMember, out JsonElement items) && items.ValueKind != JsonValueKind.Null;
		bool looksLikeComparison = TryGetMember(filter, LeftExpressionMember, out _);
		if (!TryGetMember(filter, FilterTypeMember, out JsonElement kindElement) || kindElement.ValueKind == JsonValueKind.Null) {
			return $"'{path}' has no 'filterType'; {MissingKindAdvice(hasItems, looksLikeComparison)}";
		}
		if (!TryReadKind(kindElement, out int kind)) {
			return $"'{path}.filterType' is {Render(kindElement)}, which is not a filter kind. Use {ValidKinds}.";
		}
		return kind == FilterGroup
			? CheckGroup(items, hasItems, looksLikeComparison, path, depth)
			: CheckLeaf(filter, kind, path, depth);
	}

	private static string MissingKindAdvice(bool hasItems, bool looksLikeComparison) {
		if (hasItems) {
			return "a filter group needs \"filterType\":6 next to its 'items'.";
		}
		return looksLikeComparison
			? "a comparison needs \"filterType\":1 (or 2 is null, 3 between, 4 in), and it goes inside the 'items' of a "
				+ "filter group."
			: $"set it to one of {ValidKinds}.";
	}

	private static string? CheckGroup(JsonElement items, bool hasItems, bool looksLikeComparison, string path, int depth) {
		if (!hasItems) {
			return looksLikeComparison
				? $"'{path}' is a filter group (filterType 6) but carries a comparison (leftExpression/rightExpression) "
					+ "and no 'items'. A filter group needs 'items'; a comparison goes inside 'items' as its own filter "
					+ "with \"filterType\":1."
				: $"'{path}' is a filter group (filterType 6) with no 'items'. A filter group needs 'items', a map of "
					+ "named filters (an empty map {} for no condition).";
		}
		if (items.ValueKind != JsonValueKind.Object) {
			return $"'{path}.items' must be a map of named filters {{\"<key>\":{{...}}}}, not {Describe(items)}.";
		}
		foreach (JsonProperty item in items.EnumerateObject()) {
			string itemPath = $"{path}.items.{McpToolArgumentSupport.DescribeCallerKey(item.Name)}";
			if (CheckFilter(item.Value, itemPath, depth + 1) is { } problem) {
				return problem;
			}
		}
		return null;
	}

	private static string? CheckLeaf(JsonElement filter, int kind, string path, int depth) {
		List<string> missing = RequiredMembers[kind]
			.Where(member => !TryGetMember(filter, member, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
			.Select(member => $"'{member}'")
			.ToList();
		if (missing.Count > 0) {
			return $"'{path}' is a filter of kind {kind} but has no {string.Join(", ", missing)}.";
		}
		if (kind == EsqFilterCodes.InFilter && TryGetMember(filter, RightExpressionsMember, out JsonElement right)
			&& right.ValueKind != JsonValueKind.Array) {
			return $"'{path}.rightExpressions' must be an array of expressions, not {Describe(right)}.";
		}
		if ((kind is EsqFilterCodes.ExistsFilter or SegmentFilter) && TryGetMember(filter, SubFiltersMember, out JsonElement subFilters)
			&& subFilters.ValueKind != JsonValueKind.Null) {
			return CheckFilter(subFilters, $"{path}.{SubFiltersMember}", depth + 1);
		}
		return null;
	}

	private static bool TryReadKind(JsonElement value, out int kind) {
		kind = 0;
		switch (value.ValueKind) {
			case JsonValueKind.Number:
				return value.TryGetInt32(out kind) && IsKnownKind(kind);
			case JsonValueKind.String:
				string text = value.GetString() ?? string.Empty;
				if (int.TryParse(text, out kind)) {
					return IsKnownKind(kind);
				}
				return KindNames.TryGetValue(text, out kind);
			default:
				return false;
		}
	}

	private static bool IsKnownKind(int kind) => kind == FilterGroup || RequiredMembers.ContainsKey(kind);

	// A disabled filter is skipped by the server; text and 0 are read as false too, so the check never refuses a
	// filter a lenient binder would skip.
	private static bool IsFalse(JsonElement value) => value.ValueKind switch {
		JsonValueKind.False => true,
		JsonValueKind.String => bool.TryParse(value.GetString(), out bool flag) && !flag,
		JsonValueKind.Number => value.TryGetInt32(out int number) && number == 0,
		_ => false
	};

	// Case-insensitive, and the LAST match wins, as a last-wins reader keeps a member sent twice.
	private static bool TryGetMember(JsonElement element, string name, out JsonElement value) {
		bool found = false;
		value = default;
		foreach (JsonProperty property in element.EnumerateObject()) {
			if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) {
				value = property.Value;
				found = true;
			}
		}
		return found;
	}

	private static string Render(JsonElement value) => value.ValueKind switch {
		// Capped like a key: a JSON number cannot forge a line, but its length is the caller's.
		JsonValueKind.Number => Clio.Common.TextUtilities.SanitizeForDisplay(value.GetRawText(),
			McpToolArgumentSupport.MaxEchoedKeyLength),
		JsonValueKind.String => $"\"{McpToolArgumentSupport.DescribeCallerKey(value.GetString() ?? string.Empty)}\"",
		_ => Describe(value)
	};

	private static string Describe(JsonElement value) => value.ValueKind switch {
		JsonValueKind.Array => "an array",
		JsonValueKind.String => "a string",
		JsonValueKind.Number => "a number",
		JsonValueKind.Object => "an object",
		JsonValueKind.True or JsonValueKind.False => "a boolean",
		_ => "null"
	};
}
