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
/// <para>
/// One valid shape still loses part of the query: a group that carries comparison members next to its
/// <c>items</c>. The server builds the group from <c>items</c> only and ignores the comparison, so the query runs
/// without that condition. It is not refused - the server does build it - but it is reported as a warning, at most
/// <see cref="MaxFilterWarnings"/> of them plus one line counting the rest, so the response does not grow with the
/// number of offending groups.
/// </para>
/// <para>
/// The walk recurses once per filter level and has no depth guard of its own: every caller hands it a
/// <see cref="JsonElement"/> read by System.Text.Json with its default maximum depth
/// (<see cref="Clio.Common.JsonReaderLimits.MaxParseDepth"/>), and each filter level costs at least one JSON level,
/// so the recursion is never deeper than the parser already allowed. A reader configured with a larger
/// <c>MaxDepth</c> that feeds this walk would need a guard here.
/// </para>
/// </remarks>
internal static class ExecuteEsqFilterValidator {

	private const int FilterGroup = EsqFilterCodes.FilterGroup;
	private const int SegmentFilter = EsqFilterCodes.SegmentFilter;

	private const string FilterTypeMember = "filterType";
	private const string ItemsMember = "items";
	private const string IsEnabledMember = "isEnabled";
	private const string LeftExpressionMember = EsqFilterKinds.LeftExpression;
	private const string RightExpressionMember = EsqFilterKinds.RightExpression;
	private const string RightExpressionsMember = EsqFilterKinds.RightExpressions;
	private const string SubFiltersMember = "subFilters";
	private const string RightLessExpressionMember = EsqFilterKinds.RightLessExpression;
	private const string RightGreaterExpressionMember = EsqFilterKinds.RightGreaterExpression;

	/// <summary>
	/// The most ignored-comparison warnings one query returns; the rest are counted in one closing line. Each
	/// warning names its path twice, so without a cap the response grows with the number of offending groups.
	/// </summary>
	internal const int MaxFilterWarnings = 5;

	// Comparison members a filter group does not read: sent next to 'items', they are ignored by the server.
	private static readonly string[] ComparisonMembers = [
		LeftExpressionMember, RightExpressionMember, RightExpressionsMember, RightLessExpressionMember,
		RightGreaterExpressionMember
	];

	/// <summary>A filter group holding one comparison, the shape every refusal points at.</summary>
	internal const string GroupExample =
		"{\"filterType\":6,\"items\":{\"byName\":{\"filterType\":1,\"comparisonType\":3,"
		+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"Name\"},"
		+ "\"rightExpression\":{\"expressionType\":2,\"parameter\":{\"dataValueType\":1,\"value\":\"Acme\"}}}}}";

	private const string ValidKinds =
		"1 (compare), 2 (is null), 3 (between), 4 (in), 5 (exists), 6 (group), 7 (segment)";

	// Members each filter kind must carry, as the server's Create*Filter methods check them.
	private static readonly Dictionary<int, IReadOnlyList<string>> RequiredMembers =
		new(EsqFilterKinds.Leaves.Select(kind => KeyValuePair.Create(kind.Key, kind.Value.RequiredMembers))) {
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
	/// <param name="warnings">
	/// Buildable shapes that still lose part of the query (a group carrying a comparison next to its
	/// <c>items</c>), found before the walk stopped; empty when there are none. At most
	/// <see cref="MaxFilterWarnings"/> are listed, followed by one line counting the rest. Set on a refusal too, so
	/// the caller can report them together.
	/// </param>
	internal static string? Validate(JsonElement query, out IReadOnlyList<string> warnings) {
		warnings = [];
		if (query.ValueKind != JsonValueKind.Object
			|| !TryGetMember(query, "filters", out JsonElement filters)
			|| filters.ValueKind == JsonValueKind.Null) {
			return null;
		}
		List<string> found = [];
		string? problem = CheckFilter(filters, "query.filters", found);
		warnings = CapWarnings(found);
		return problem is null
			? null
			: $"{problem} Nothing was executed. A filter group looks like {GroupExample}; groups nest the same way "
				+ "(get-guidance name=esq-filters).";
	}

	private static string? CheckFilter(JsonElement filter, string path, List<string> warnings) {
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
			? CheckGroup(filter, items, hasItems, looksLikeComparison, path, warnings)
			: CheckLeaf(filter, kind, path, warnings);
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

	private static string? CheckGroup(JsonElement group, JsonElement items, bool hasItems, bool looksLikeComparison,
		string path, List<string> warnings) {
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
		if (IgnoredComparisonWarning(group, path) is { } ignored) {
			warnings.Add(ignored);
		}
		foreach (JsonProperty item in items.EnumerateObject()) {
			string itemPath = $"{path}.items.{McpToolArgumentSupport.DescribeCallerKey(item.Name)}";
			if (CheckFilter(item.Value, itemPath, warnings) is { } problem) {
				return problem;
			}
		}
		return null;
	}

	// The warnings are capped like the refusal text: the first MaxFilterWarnings verbatim, then one line counting
	// the rest, so a query with many offending groups does not buy a proportionally larger response.
	private static IReadOnlyList<string> CapWarnings(List<string> found) {
		if (found.Count <= MaxFilterWarnings) {
			return found;
		}
		int hidden = found.Count - MaxFilterWarnings;
		List<string> shown = found.Take(MaxFilterWarnings).ToList();
		shown.Add($"... and {hidden} more filter group(s) carry a comparison next to 'items' that the DataService "
			+ "ignores; move each into its group's 'items'.");
		return shown;
	}

	// A group is built from its items only (CreateFilterGroupFilter), so comparison members next to them are dropped.
	private static string? IgnoredComparisonWarning(JsonElement group, string path) {
		List<string> carried = ComparisonMembers
			.Where(member => TryGetMember(group, member, out JsonElement value) && CarriesComparison(value))
			.ToList();
		if (carried.Count == 0) {
			return null;
		}
		return $"'{path}' is a filter group (filterType 6): the DataService builds it from 'items' only and ignores its "
			+ $"{string.Join(", ", carried.Select(member => $"'{member}'"))}, so the query runs without that comparison. "
			+ $"Move the comparison into '{path}.items' as its own filter with {AdvisedKind(carried)}.";
	}

	// The filter kind whose Create*Filter reads the stray members (QueryExtension.CreateInEsqFilter reads
	// RightExpressions, CreateBetweenEsqFilter RightLess/RightGreaterExpression, CreateCompareFilter
	// RightExpression), so following the advice yields a filter the server builds instead of a new refusal.
	private static string AdvisedKind(List<string> carried) {
		if (carried.Contains(RightExpressionsMember)) {
			return "\"filterType\":4 (in)";
		}
		if (carried.Contains(RightLessExpressionMember) || carried.Contains(RightGreaterExpressionMember)) {
			return "\"filterType\":3 (between)";
		}
		return "\"filterType\":1 (compare)";
	}

	// null, an empty array and an empty object carry no comparison, so the server loses nothing by ignoring them.
	private static bool CarriesComparison(JsonElement value) => value.ValueKind switch {
		JsonValueKind.Null or JsonValueKind.Undefined => false,
		JsonValueKind.Array => value.GetArrayLength() > 0,
		JsonValueKind.Object => value.EnumerateObject().Any(),
		_ => true
	};

	private static string? CheckLeaf(JsonElement filter, int kind, string path, List<string> warnings) {
		List<string> missing = RequiredMembers[kind]
			.Where(member => !TryGetMember(filter, member, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
			.Select(member => $"'{member}'")
			.ToList();
		if (missing.Count > 0) {
			return $"'{path}' is a filter of kind {kind} but has no {string.Join(", ", missing)}.";
		}
		if (EsqFilterKinds.Leaves.GetValueOrDefault(kind) is { TakesValueList: true }
			&& TryGetMember(filter, RightExpressionsMember, out JsonElement right)
			&& (right.ValueKind != JsonValueKind.Array || right.GetArrayLength() == 0)) {
			// An empty list passes the server's null check but builds "column =" with no right side, which the
			// database refuses (EntitySchemaQueryFilter.CreateQueryCondition, DBEngine.BuildCompareConditionSqlText).
			return $"'{path}.{RightExpressionsMember}' must be a non-empty array of expressions, not {Describe(right)}.";
		}
		if ((kind is EsqFilterCodes.ExistsFilter or SegmentFilter) && TryGetMember(filter, SubFiltersMember, out JsonElement subFilters)
			&& subFilters.ValueKind != JsonValueKind.Null) {
			return CheckFilter(subFilters, $"{path}.{SubFiltersMember}", warnings);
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
		foreach (JsonProperty property in element.EnumerateObject()
					.Where(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))) {
			value = property.Value;
			found = true;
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
		JsonValueKind.Array when value.GetArrayLength() == 0 => "an empty array",
		JsonValueKind.Array => "an array",
		JsonValueKind.String => "a string",
		JsonValueKind.Number => "a number",
		JsonValueKind.Object => "an object",
		JsonValueKind.True or JsonValueKind.False => "a boolean",
		_ => "null"
	};
}
