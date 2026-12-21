using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Common;

namespace Clio.Command.Filters;

internal static class EsqFilterShapeValidator {

	private const int MaxListedErrors = 10;
	private const int MaxEchoedPathLength = 300;
	private const string RightExpressions = "rightExpressions";
	private const string SubFilters = "subFilters";

	private static readonly Dictionary<int, (string Name, string[] Expressions)> LeafKinds = new() {
		[EsqFilterCodes.CompareFilter] = ("a compare filter", ["leftExpression", "rightExpression"]),
		[EsqFilterCodes.IsNullFilter] = ("an is-null filter", ["leftExpression"]),
		[EsqFilterCodes.BetweenFilter] = ("a between filter", ["leftExpression", "rightLessExpression", "rightGreaterExpression"]),
		[EsqFilterCodes.InFilter] = ("an in filter", ["leftExpression"]),
		[EsqFilterCodes.ExistsFilter] = ("an exists filter", ["leftExpression"])
	};

	internal static IReadOnlyList<string> Validate(JsonElement group, string path) {
		ShapeErrors errors = new();
		ValidateGroup(group, path, errors);
		return errors.ToList();
	}

	internal static SchemaValidationResult ValidatePageBody(string body) {
		ShapeErrors errors = new();
		foreach (PageWidgetFilter filter in WidgetFilterLocator.Locate(body) ?? []) {
			ValidateGroup(filter.Group, filter.Path, errors);
		}
		List<string> listed = errors.ToList();
		return new SchemaValidationResult { IsValid = listed.Count == 0, Errors = listed };
	}

	private static void ValidateGroup(JsonElement group, string path, ShapeErrors errors) {
		if (IsDisabled(group)) {
			return;
		}
		JsonElement items = Member(group, "items");
		if (items.ValueKind != JsonValueKind.Object) {
			errors.Add(path, $"a filter group needs 'items' as a map of named filters, got {Describe(items)}");
			return;
		}
		foreach (JsonProperty item in items.EnumerateObject()) {
			ValidateNode(item.Value, $"{path}.items.{item.Name}", errors);
		}
	}

	private static void ValidateNode(JsonElement node, string path, ShapeErrors errors) {
		if (node.ValueKind != JsonValueKind.Object || IsDisabled(node) || !TryReadFilterType(node, out int filterType)) {
			return;
		}
		if (filterType == EsqFilterCodes.FilterGroup) {
			ValidateGroup(node, path, errors);
		} else if (LeafKinds.TryGetValue(filterType, out (string Name, string[] Expressions) kind)) {
			ValidateLeaf(node, path, filterType, kind, errors);
		}
	}

	private static void ValidateLeaf(JsonElement leaf, string path, int filterType,
		(string Name, string[] Expressions) kind, ShapeErrors errors) {
		string leafKind = $"{kind.Name} (filterType {filterType})";
		foreach (string expression in kind.Expressions) {
			JsonElement value = Member(leaf, expression);
			if (!TryReadExpressionType(value, out int expressionType)) {
				errors.Add(path, $"{leafKind} needs '{expression}' as an expression object, got {DescribeExpression(value)}");
			} else if (expressionType == EsqFilterCodes.SubQueryExpression
				&& Member(value, SubFilters) is { ValueKind: JsonValueKind.Object } subQueryFilters) {
				ValidateGroup(subQueryFilters, $"{path}.{expression}.{SubFilters}", errors);
			}
		}
		if (filterType == EsqFilterCodes.InFilter && DescribeBrokenExpressionList(Member(leaf, RightExpressions)) is { } got) {
			errors.Add(path, $"{leafKind} needs '{RightExpressions}' as a non-empty array of expressions, got {got}");
		}
		if (filterType == EsqFilterCodes.ExistsFilter && Member(leaf, SubFilters) is { ValueKind: JsonValueKind.Object } existsFilters) {
			ValidateGroup(existsFilters, $"{path}.{SubFilters}", errors);
		}
	}

	private static string? DescribeBrokenExpressionList(JsonElement values) => values.ValueKind switch {
		JsonValueKind.Array when values.GetArrayLength() == 0 => "an empty array",
		JsonValueKind.Array when values.EnumerateArray().All(value => TryReadExpressionType(value, out _)) => null,
		JsonValueKind.Array => "an array holding a value that is not an expression object",
		_ => Describe(values)
	};

	private static bool TryReadExpressionType(JsonElement expression, out int expressionType) {
		expressionType = 0;
		return expression.ValueKind == JsonValueKind.Object && TryReadInt(expression, "expressionType", out expressionType);
	}

	private static bool TryReadFilterType(JsonElement node, out int filterType) =>
		TryReadInt(node, "filterType", out filterType);

	private static bool TryReadInt(JsonElement element, string name, out int number) {
		number = 0;
		JsonElement value = Member(element, name);
		return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
	}

	private static bool IsDisabled(JsonElement element) => Member(element, "isEnabled").ValueKind == JsonValueKind.False;

	private static JsonElement Member(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) ? value : default;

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

	private sealed class ShapeErrors {
		private readonly List<string> _listed = [];
		private int _unlisted;

		internal void Add(string path, string problem) {
			if (_listed.Count < MaxListedErrors) {
				_listed.Add($"{TextUtilities.SanitizeForDisplay(path, MaxEchoedPathLength)}: {problem}");
			} else {
				_unlisted++;
			}
		}

		internal List<string> ToList() =>
			_unlisted == 0
				? _listed
				: [.. _listed, $"{_unlisted} more stored filter leaves with a broken shape are not listed."];
	}
}
