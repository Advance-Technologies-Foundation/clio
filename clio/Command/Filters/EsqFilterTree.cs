using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Common;

namespace Clio.Command.Filters;

// Encoding-neutral model of a stored ESQ filter tree: the devkit classToPlain form (pages) and the backend
// serializable form with className (business rules) both read into it. Unmodelled JSON is ignored, not rejected.
internal abstract record EsqFilterNode(string Path);

internal sealed record EsqFilterGroupNode(
	string Path,
	string? RootSchemaName,
	IReadOnlyList<EsqFilterNode> Items) : EsqFilterNode(Path);

internal sealed record EsqFilterLeafNode(
	string Path,
	int FilterType,
	int? ComparisonType,
	EsqExpressionNode? Left,
	IReadOnlyList<EsqExpressionNode> Right,
	EsqFilterGroupNode? SubFilters) : EsqFilterNode(Path);

internal sealed record EsqExpressionNode(
	string Path,
	int ExpressionType,
	string? ColumnPath,
	int? FunctionType,
	int? MacrosType,
	EsqExpressionNode? FunctionArgument,
	EsqParameterNode? Parameter,
	EsqFilterGroupNode? SubFilters);

internal sealed record EsqParameterNode(JsonElement? Value);

/// <summary>Wire codes shared by both stored encodings (devkit <c>ɵFilterType</c>/<c>ɵExpressionType</c>/<c>ɵFunctionType</c>).</summary>
internal static class EsqFilterCodes {
	internal const int CompareFilter = 1;
	internal const int IsNullFilter = 2;
	internal const int BetweenFilter = 3;
	internal const int InFilter = 4;
	internal const int ExistsFilter = 5;
	internal const int FilterGroup = 6;
	internal const int SegmentFilter = 7;

	internal const int SchemaColumnExpression = 0;
	internal const int FunctionExpression = 1;
	internal const int ParameterExpression = 2;
	internal const int SubQueryExpression = 3;

	internal const int MacrosFunction = 1;
	internal const int DatePartFunction = 3;
}

internal static class EsqFilterMembers {
	internal const string FilterType = "filterType";
	internal const string Items = "items";
	internal const string LogicalOperation = "logicalOperation";
	internal const string IsEnabled = "isEnabled";
	internal const string SubFilters = "subFilters";
	internal const string LeftExpression = "leftExpression";
	internal const string RightExpression = "rightExpression";
	internal const string RightLessExpression = "rightLessExpression";
	internal const string RightGreaterExpression = "rightGreaterExpression";
	internal const string RightExpressions = "rightExpressions";

	// Read as a lenient DataService binder may: a member in any case, the last one when sent twice; isEnabled as false,
	// "false" or 0.
	internal static bool TryGet(JsonElement element, string name, out JsonElement value) {
		bool found = false;
		value = default;
		foreach (JsonProperty property in element.EnumerateObject()
					.Where(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))) {
			value = property.Value;
			found = true;
		}
		return found;
	}

	internal static bool IsDisabled(JsonElement filter) =>
		TryGet(filter, IsEnabled, out JsonElement enabled) && enabled.ValueKind switch {
			JsonValueKind.False => true,
			JsonValueKind.String => bool.TryParse(enabled.GetString(), out bool flag) && !flag,
			JsonValueKind.Number => enabled.TryGetInt32(out int number) && number == 0,
			_ => false
		};
}

internal sealed record EsqFilterKind(int FilterType, string Name, IReadOnlyList<string> RequiredExpressions,
	bool TakesRightExpressions = false) {
	internal string Label => $"{Name} (filterType {FilterType})";

	internal IReadOnlyList<string> RequiredMembers =>
		TakesRightExpressions ? [.. RequiredExpressions, EsqFilterMembers.RightExpressions] : RequiredExpressions;
}

internal static class EsqFilterKinds {
	// What each leaf kind must carry, as the server's QueryExtension.Create*Filter methods check it.
	internal static readonly IReadOnlyDictionary<int, EsqFilterKind> Leaves = new[] {
		new EsqFilterKind(EsqFilterCodes.CompareFilter, "a compare filter",
			[EsqFilterMembers.LeftExpression, EsqFilterMembers.RightExpression]),
		new EsqFilterKind(EsqFilterCodes.IsNullFilter, "an is-null filter", [EsqFilterMembers.LeftExpression]),
		new EsqFilterKind(EsqFilterCodes.BetweenFilter, "a between filter",
			[EsqFilterMembers.LeftExpression, EsqFilterMembers.RightLessExpression, EsqFilterMembers.RightGreaterExpression]),
		new EsqFilterKind(EsqFilterCodes.InFilter, "an in filter", [EsqFilterMembers.LeftExpression],
			TakesRightExpressions: true),
		new EsqFilterKind(EsqFilterCodes.ExistsFilter, "an exists filter", [EsqFilterMembers.LeftExpression])
	}.ToDictionary(kind => kind.FilterType);

	// rightExpressions must be a non-empty array: an empty list passes the server's null check
	// (QueryExtension.CreateInEsqFilter) but builds "column =" with no right side, which the database refuses
	// (EntitySchemaQueryFilter.CreateQueryCondition, DBEngine.BuildCompareConditionSqlText).
	internal static bool IsNonEmptyArray(JsonElement rightExpressions) =>
		rightExpressions.ValueKind == JsonValueKind.Array && rightExpressions.GetArrayLength() > 0;
}

internal sealed record EsqFilterShapeError(string Path, string Problem, bool IsMissingMember = false) {
	private const int MaxListed = 10;
	private const int MaxEchoedPathLength = 300;

	internal static IReadOnlyList<string> ToCappedMessages(IEnumerable<EsqFilterShapeError> errors) {
		List<string> listed = [];
		int unlisted = 0;
		foreach (EsqFilterShapeError error in errors) {
			if (listed.Count < MaxListed) {
				listed.Add($"{TextUtilities.SanitizeForDisplay(error.Path, MaxEchoedPathLength)}: {error.Problem}");
			} else {
				unlisted++;
			}
		}
		if (unlisted > 0) {
			listed.Add($"{unlisted} more stored filters with a broken shape are not listed.");
		}
		return listed;
	}
}
