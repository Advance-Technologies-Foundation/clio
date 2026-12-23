using System.Text.Json;

namespace Clio.Command.Filters;

internal static class JsonKindDescription {
	internal static string Of(JsonElement value) => value.ValueKind switch {
		JsonValueKind.Undefined => "none",
		JsonValueKind.Null => "null",
		JsonValueKind.Object => "an object",
		JsonValueKind.Array when value.GetArrayLength() == 0 => "an empty array",
		JsonValueKind.Array => "an array",
		JsonValueKind.String => "a string",
		JsonValueKind.Number => "a number",
		_ => "a boolean"
	};
}
