using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Command.Filters;

internal sealed record EsqFilterRead(EsqFilterGroupNode? Group, IReadOnlyList<EsqFilterShapeError> ShapeErrors);

// A leaf that lacks what its kind needs (EsqFilterKinds) is named in ShapeErrors: the runtime cannot build it.
// Only what the runtime reads is read: subFilters of an exists filter or a sub-query, enabled nodes.
internal static class EsqFilterReader {

	private static readonly string[] RightExpressionMembers = [
		EsqFilterKinds.RightExpression, EsqFilterKinds.RightLessExpression, EsqFilterKinds.RightGreaterExpression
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
		JsonElement items = Member(element, "items");
		if (items.ValueKind != JsonValueKind.Object) {
			errors.Add(new EsqFilterShapeError(path, $"a filter group needs 'items' as a map of named filters, got {Describe(items)}"));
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
		if (element.ValueKind != JsonValueKind.Object || IsDisabled(element)) {
			return null;
		}
		int? filterType = ReadInt(element, "filterType");
		if (filterType is null) {
			return null;
		}
		return filterType == EsqFilterCodes.FilterGroup
			? ReadGroup(element, path, errors)
			: ReadLeaf(element, path, filterType.Value, errors);
	}

	private static EsqFilterLeafNode ReadLeaf(JsonElement element, string path, int filterType, List<EsqFilterShapeError> errors) {
		EsqFilterKind? kind = EsqFilterKinds.Leaves.GetValueOrDefault(filterType);
		EsqExpressionNode? left = ReadExpressionMember(element, EsqFilterKinds.LeftExpression, path, kind, errors);
		List<EsqExpressionNode> right = [];
		foreach (string member in RightExpressionMembers) {
			EsqExpressionNode? node = ReadExpressionMember(element, member, path, kind, errors);
			if (node is not null) {
				right.Add(node);
			}
		}
		right.AddRange(ReadValueList(element, path, kind, errors));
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
		JsonElement value = Member(leaf, member);
		EsqExpressionNode? node = ReadExpression(value, $"{path}.{member}", errors);
		if (node is null && kind is not null && kind.RequiredExpressions.Contains(member)) {
			errors.Add(new EsqFilterShapeError(path,
				$"{kind.Label} needs '{member}' as an expression object, got {DescribeExpression(value)}"));
		}
		return node;
	}

	private static List<EsqExpressionNode> ReadValueList(JsonElement leaf, string path, EsqFilterKind? kind, List<EsqFilterShapeError> errors) {
		JsonElement values = Member(leaf, EsqFilterKinds.RightExpressions);
		List<EsqExpressionNode> nodes = [];
		if (values.ValueKind == JsonValueKind.Array) {
			int index = 0;
			foreach (JsonElement value in values.EnumerateArray()) {
				EsqExpressionNode? node = ReadExpression(value, $"{path}.{EsqFilterKinds.RightExpressions}[{index}]", errors);
				if (node is not null) {
					nodes.Add(node);
				}
				index++;
			}
		}
		if (kind is { TakesValueList: true } && DescribeBrokenValueList(values, nodes.Count) is { } got) {
			errors.Add(new EsqFilterShapeError(path,
				$"{kind.Label} needs '{EsqFilterKinds.RightExpressions}' as a non-empty array of expressions, got {got}"));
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
		EsqParameterNode? parameter = null;
		if (element.TryGetProperty("parameter", out JsonElement parameterElement)
			&& parameterElement.ValueKind == JsonValueKind.Object) {
			parameter = new EsqParameterNode(
				parameterElement.TryGetProperty("value", out JsonElement value) ? value.Clone() : null);
		}
		return new EsqExpressionNode(
			path,
			expressionType.Value,
			ReadString(element, "columnPath"),
			ReadInt(element, "functionType"),
			ReadInt(element, "macrosType"),
			ReadExpression(Member(element, "functionArgument"), $"{path}.functionArgument", errors),
			parameter,
			expressionType == EsqFilterCodes.SubQueryExpression ? ReadSubFilters(element, path, errors) : null);
	}

	private static EsqFilterGroupNode? ReadSubFilters(JsonElement owner, string path, List<EsqFilterShapeError> errors) =>
		ReadGroup(Member(owner, "subFilters"), $"{path}.subFilters", errors);

	private static string? DescribeBrokenValueList(JsonElement values, int expressionCount) => values.ValueKind switch {
		JsonValueKind.Array when values.GetArrayLength() == 0 => "an empty array",
		JsonValueKind.Array when values.GetArrayLength() == expressionCount => null,
		JsonValueKind.Array => "an array holding a value that is not an expression object",
		_ => Describe(values)
	};

	private static string DescribeExpression(JsonElement value) =>
		value.ValueKind == JsonValueKind.Object ? "an object without a numeric 'expressionType'" : Describe(value);

	private static string Describe(JsonElement value) => value.ValueKind switch {
		JsonValueKind.Undefined => "none",
		JsonValueKind.Null => "null",
		JsonValueKind.Object => "an object",
		JsonValueKind.Array when value.GetArrayLength() == 0 => "an empty array",
		JsonValueKind.Array => "an array",
		JsonValueKind.String => "a string",
		JsonValueKind.Number => "a number",
		_ => "a boolean"
	};

	private static bool IsDisabled(JsonElement element) => Member(element, "isEnabled").ValueKind == JsonValueKind.False;

	private static JsonElement Member(JsonElement element, string name) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) ? value : default;

	private static int? ReadInt(JsonElement element, string property) =>
		Member(element, property) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int number)
			? number
			: null;

	private static string? ReadString(JsonElement element, string property) =>
		Member(element, property) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
