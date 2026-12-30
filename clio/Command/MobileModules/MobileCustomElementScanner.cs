#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Clio.Command.MobileModules;

/// <summary>A custom view element in the body of a mobile page.</summary>
/// <param name="Type">The component type, for example <c>usr.DealSummary</c>.</param>
/// <param name="Path">Where the element is in the body, for example <c>viewConfigDiff[2].values.items[0]</c>.</param>
internal sealed record MobileCustomElement(string Type, string Path);

/// <summary>Finds the custom (<c>usr.*</c>) view elements of a mobile page body.</summary>
internal static class MobileCustomElementScanner {

	internal const string CustomTypePrefix = "usr.";

	// A `type` outside these sections names something else: a data source, an attribute, a validator.
	private static readonly string[] ViewSections = [SchemaValidationService.ViewConfigDiffPropertyName, "viewConfig"];

	/// <summary>Whether a component type names a custom element.</summary>
	/// <param name="type">The component type.</param>
	internal static bool IsCustomType(string? type) =>
		type is not null && type.StartsWith(CustomTypePrefix, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Finds the custom elements at any depth: in the items and slots of a container and in the view config of a modal.
	/// </summary>
	/// <param name="body">The page body; a body that is not a JSON object has no custom elements.</param>
	/// <returns>The elements in the order of the body, each with its path.</returns>
	internal static IReadOnlyList<MobileCustomElement> Find(string? body) {
		List<MobileCustomElement> found = [];
		if (string.IsNullOrWhiteSpace(body)) {
			return found;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			if (document.RootElement.ValueKind == JsonValueKind.Object) {
				foreach (string section in ViewSections) {
					if (document.RootElement.TryGetProperty(section, out JsonElement value)) {
						Collect(value, section, found);
					}
				}
			}
		} catch (JsonException) {
			return found;
		}
		return found;
	}

	private static void Collect(JsonElement element, string path, List<MobileCustomElement> found) {
		if (element.ValueKind == JsonValueKind.Array) {
			int index = 0;
			foreach (JsonElement item in element.EnumerateArray()) {
				Collect(item, string.Create(CultureInfo.InvariantCulture, $"{path}[{index++}]"), found);
			}
			return;
		}
		if (element.ValueKind != JsonValueKind.Object) {
			return;
		}
		foreach (JsonProperty property in element.EnumerateObject()) {
			if (property.NameEquals("type") && property.Value.ValueKind == JsonValueKind.String
				&& IsCustomType(property.Value.GetString())) {
				found.Add(new MobileCustomElement(property.Value.GetString()!, path));
			} else if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) {
				Collect(property.Value, $"{path}.{property.Name}", found);
			}
		}
	}
}
