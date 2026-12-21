using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Command.Filters;

internal sealed record EsqFilterRead(EsqFilterGroupNode? Group, IReadOnlyList<EsqFilterShapeError> ShapeErrors);

// A node the runtime cannot build is named in ShapeErrors: a group item or subFilters that is not an object, a group
// item with no filterType or with a whole-number filterType that is no filter kind, a leaf that lacks what its kind
// needs (EsqFilterKinds). Disabled nodes, and subFilters outside an exists filter or a sub-query, are skipped: the
// runtime ignores them.
internal static class EsqFilterReader {

	private static readonly string[] SingleRightExpressionMembers = [
		EsqFilterMembers.RightExpression, EsqFilterMembers.RightLessExpression, EsqFilterMembers.RightGreaterExpression
	];

	internal static EsqFilterRead Read(JsonElement group, string path) {
		List<EsqFilterShapeError> errors = [];
		EsqFilterGroupNode? node = ReadGroup(group, path, errors);
		return new EsqFilterRead(node, errors);
	}

	private static EsqFilterGroupNode? ReadGroup(JsonElement element, string path, List<EsqFilterShapeError> errors) {
		if (element.ValueKind != JsonValueKind.Object || IsDisabled(element)) {
			return null;
		}
		JsonElement items = ReadMember(element, EsqFilterMembers.Items);
		if (items.ValueKind != JsonValueKind.Object) {
			errors.Add(new EsqFilterShapeError(path,
				$"a filter group needs 'items' as a map of named filters, got {JsonKindDescription.Of(items)}"));
			return null;
		}
		List<EsqFilterNode> nodes = [];
		foreach (JsonProperty item in items.EnumerateObject()) {
			EsqFilterNode? node = ReadNode(item.Value, $"{path}.items.{item.Name}", errors);
			if (node is not null) {
				nodes.Add(node);
			}
		}
		return new EsqFilterGroupNode(path, ReadString(element, "rootSchemaName"), nodes);
	}

	private static EsqFilterNode? ReadNode(JsonElement element, string path, List<EsqFilterShapeError> errors) {
		if (element.ValueKind != JsonValueKind.Object) {
			errors.Add(new EsqFilterShapeError(path, $"a filter needs to be an object, got {JsonKindDescription.Of(element)}"));
			return null;
		}
		if (IsDisabled(element)) {
			return null;
		}
		JsonElement filterTypeValue = ReadMember(element, EsqFilterMembers.FilterType);
		if (filterTypeValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) {
			errors.Add(new EsqFilterShapeError(path, $"a filter needs a 'filterType', got {JsonKindDescription.Of(filterTypeValue)}"));
			return null;
		}
		int? filterType = ReadInt(element, EsqFilterMembers.FilterType);
		if (filterType is null) {
			// "4" or 4.0 is left alone: System.Text.Json reads no Int32 from it, but the JavaScript runtime may read a kind.
			return null;
		}
		if (filterType is not (>= EsqFilterCodes.CompareFilter and <= EsqFilterCodes.SegmentFilter)) {
			errors.Add(new EsqFilterShapeError(path, $"a filter needs 'filterType' as a filter kind from 1 to 7, got {filterType}"));
			return null;
		}
		return filterType == EsqFilterCodes.FilterGroup
			? ReadGroup(element, path, errors)
			: ReadLeaf(element, path, filterType.Value, errors);
	}

	private static EsqFilterLeafNode ReadLeaf(JsonElement element, string path, int filterType, List<EsqFilterShapeError> errors) {
		EsqFilterKind? kind = EsqFilterKinds.Leaves.GetValueOrDefault(filterType);
		EsqExpressionNode? left = ReadExpressionMember(element, EsqFilterMembers.LeftExpression, path, kind, errors);
		List<EsqExpressionNode> right = [];
		foreach (string member in SingleRightExpressionMembers) {
			EsqExpressionNode? node = ReadExpressionMember(element, member, path, kind, errors);
			if (node is not null) {
				right.Add(node);
			}
		}
		right.AddRange(ReadRightExpressions(element, path, kind, errors));
		return new EsqFilterLeafNode(
			path,
			filterType,
			ReadInt(element, "comparisonType"),
			left,
			right,
			filterType == EsqFilterCodes.ExistsFilter ? ReadSubFilters(element, path, errors) : null);
	}

	private static EsqExpressionNode? ReadExpressionMember(JsonElement leaf, string member, string path,
		EsqFilterKind? kind, List<EsqFilterShapeError> errors) {
		JsonElement value = ReadMember(leaf, member);
		EsqExpressionNode? node = ReadExpression(value, $"{path}.{member}", errors);
		if (node is null && kind is not null && kind.RequiredExpressions.Contains(member)) {
			errors.Add(new EsqFilterShapeError(path,
				$"{kind.Label} needs '{member}' as an expression object, got {DescribeExpression(value)}"));
		}
		return node;
	}

	private static List<EsqExpressionNode> ReadRightExpressions(JsonElement leaf, string path, EsqFilterKind? kind,
		List<EsqFilterShapeError> errors) {
		JsonElement values = ReadMember(leaf, EsqFilterMembers.RightExpressions);
		List<EsqExpressionNode> nodes = [];
		if (values.ValueKind == JsonValueKind.Array) {
			int index = 0;
			foreach (JsonElement value in values.EnumerateArray()) {
				EsqExpressionNode? node = ReadExpression(value, $"{path}.rightExpressions[{index}]", errors);
				if (node is not null) {
					nodes.Add(node);
				}
				index++;
			}
		}
		if (kind is { TakesRightExpressions: true } && DescribeBrokenRightExpressions(values, nodes.Count) is { } got) {
			errors.Add(new EsqFilterShapeError(path,
				$"{kind.Label} needs 'rightExpressions' as a non-empty array of expressions, got {got}"));
		}
		return nodes;
	}

	private static EsqExpressionNode? ReadExpression(JsonElement element, string path, List<EsqFilterShapeError> errors) {
		if (element.ValueKind != JsonValueKind.Object) {
			return null;
		}
		int? expressionType = ReadInt(element, "expressionType");
		if (expressionType is null) {
			return null;
		}
		JsonElement parameter = ReadMember(element, "parameter");
		return new EsqExpressionNode(
			path,
			expressionType.Value,
			ReadString(element, "columnPath"),
			ReadInt(element, "functionType"),
			ReadInt(element, "macrosType"),
			ReadExpression(ReadMember(element, "functionArgument"), $"{path}.functionArgument", errors),
			parameter.ValueKind == JsonValueKind.Object ? ReadParameter(parameter) : null,
			expressionType == EsqFilterCodes.SubQueryExpression ? ReadSubFilters(element, path, errors) : null);
	}

	private static EsqParameterNode ReadParameter(JsonElement parameter) {
		JsonElement value = ReadMember(parameter, "value");
		return new EsqParameterNode(value.ValueKind == JsonValueKind.Undefined ? null : value.Clone());
	}

	private static EsqFilterGroupNode? ReadSubFilters(JsonElement owner, string path, List<EsqFilterShapeError> errors) {
		JsonElement subFilters = ReadMember(owner, EsqFilterMembers.SubFilters);
		if (subFilters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) {
			errors.Add(new EsqFilterShapeError(path, $"'subFilters' needs to be a filter group, got {JsonKindDescription.Of(subFilters)}"));
			return null;
		}
		return ReadGroup(subFilters, $"{path}.subFilters", errors);
	}

	private static string? DescribeBrokenRightExpressions(JsonElement values, int expressionCount) {
		if (!EsqFilterKinds.IsNonEmptyArray(values)) {
			return JsonKindDescription.Of(values);
		}
		return values.GetArrayLength() == expressionCount
			? null
			: "an array holding a value that is not an expression object";
	}

	private static string DescribeExpression(JsonElement value) =>
		value.ValueKind == JsonValueKind.Object
			? "an object without a numeric 'expressionType'"
			: JsonKindDescription.Of(value);

	private static bool IsDisabled(JsonElement element) =>
		ReadMember(element, EsqFilterMembers.IsEnabled).ValueKind == JsonValueKind.False;

	private static JsonElement ReadMember(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) ? value : default;

	private static int? ReadInt(JsonElement element, string property) =>
		ReadMember(element, property) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int number)
			? number
			: null;

	private static string? ReadString(JsonElement element, string property) =>
		ReadMember(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
