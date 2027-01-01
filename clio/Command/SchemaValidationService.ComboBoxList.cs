using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Command;

/// <summary>
/// ENG-94586: rejects a combobox whose list or preselected value stops the page from opening.
/// </summary>
public static partial class SchemaValidationService {

	private const string ComboBoxComponentType = "crt.ComboBox";
	private const string ComboBoxItemsPropertyName = "items";
	private const string ComboBoxListSuffix = "_List";

	/// <summary>
	/// Adds an error for every inserted combobox the platform cannot prepare.
	/// </summary>
	/// <remarks>
	/// The platform keeps the list of a combobox in <c>&lt;control attribute&gt;_List</c>. It creates that attribute only
	/// when <c>items</c> of one of the comboboxes on this control is not bound to another attribute, and then reads it
	/// without a check for a control attribute with a data source. It also looks for the data source of a control
	/// attribute that has a <c>value</c>, again without a check. Both stop the page at its loading mask with "Cannot read
	/// properties of undefined". A list attribute the body does not declare is accepted: it may come from the parent
	/// page. The same holds for <c>&lt;control attribute&gt;_List</c>, but the validator does not see the parent; a page
	/// that inherits it passes once the body declares it too. A combobox bound through <c>value</c> instead of
	/// <c>control</c> is left alone, by the platform and here: shipped pages show their own lists that way.
	/// </remarks>
	private static void AppendComboBoxErrors(
		JsonElement viewConfigDiff,
		string jsBody,
		IReadOnlySet<string> declaredAttributes,
		IReadOnlyDictionary<string, string> modelPaths,
		SchemaValidationResult result) {
		List<InsertedFieldDescriptor> comboBoxes = [];
		foreach (JsonElement entry in viewConfigDiff.EnumerateArray()) {
			if (TryGetInsertedFieldDescriptor(entry, out InsertedFieldDescriptor descriptor)
				&& IsComboBoxWithControl(descriptor.Values, descriptor.ComponentType)) {
				comboBoxes.Add(descriptor);
			}
		}
		if (comboBoxes.Count == 0) {
			return;
		}
		HashSet<string> preselected = CollectAttributesWithValueOnly(jsBody, modelPaths);
		var withPlatformList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		CollectControlsWithPlatformList(viewConfigDiff, declaredAttributes, withPlatformList);
		foreach (InsertedFieldDescriptor comboBox in comboBoxes) {
			string attribute = comboBox.BindingAttribute;
			if (preselected.Contains(attribute)) {
				result.Errors.Add(BuildPreselectedComboBoxError(comboBox));
			} else if (modelPaths.ContainsKey(attribute)
				&& !declaredAttributes.Contains(attribute + ComboBoxListSuffix)
				&& !withPlatformList.Contains(attribute)) {
				result.Errors.Add(BuildOwnComboBoxListError(comboBox));
			}
		}
	}

	private static string BuildOwnComboBoxListError(InsertedFieldDescriptor comboBox) {
		TryGetStringProperty(comboBox.Values, ComboBoxItemsPropertyName, out string items);
		string platformList = Sanitize(comboBox.BindingAttribute + ComboBoxListSuffix);
		return $"inserted field controls: field '{Sanitize(comboBox.DisplayName)}' (type '{ComboBoxComponentType}') binds "
			+ $"items to its own list '{Sanitize(items)}', and the page does not open: the platform keeps the list of "
			+ $"'${Sanitize(comboBox.BindingAttribute)}' in '{platformList}'. Remove items and the list's data source. To filter "
			+ $"or sort the list, declare only {{\"{platformList}\":{{\"isCollection\":true,\"modelConfig\":"
			+ "{\"filterAttributes\":[{\"name\":\"<FilterAttribute>\",\"loadOnChange\":true}]}}} in viewModelConfigDiff.";
	}

	private static string BuildPreselectedComboBoxError(InsertedFieldDescriptor comboBox) {
		string attribute = Sanitize(comboBox.BindingAttribute);
		return $"inserted field controls: field '{Sanitize(comboBox.DisplayName)}' (type '{ComboBoxComponentType}') is bound to "
			+ $"'${attribute}', which has a value and no data source, and the page does not open: the platform looks for the "
			+ $"data source of a combobox with a value. Declare '{attribute}' as {{}} and set the preselected value in a "
			+ "crt.HandleViewModelInitRequest handler, or bind the attribute to a data source or a page parameter.";
	}

	/// <summary>The attributes of the body that have a <c>value</c> the platform counts as set, and no data source.</summary>
	private static HashSet<string> CollectAttributesWithValueOnly(string jsBody, IReadOnlyDictionary<string, string> modelPaths) {
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		void Collect(JsonElement attributes) {
			foreach (JsonProperty attribute in attributes.EnumerateObject()) {
				if (attribute.Value.ValueKind == JsonValueKind.Object
					&& attribute.Value.TryGetProperty("value", out JsonElement value) && IsTruthy(value)
					&& !attribute.Value.TryGetProperty(ModelConfigPropertyName, out _)
					&& !modelPaths.ContainsKey(attribute.Name)) {
					names.Add(attribute.Name);
				}
			}
		}
		ForEachMarkerAttributesContainer(jsBody, SchemaViewModelConfig, false, Collect);
		ForEachMarkerAttributesContainer(jsBody, SchemaViewModelConfigDiff, true, Collect);
		return names;
	}

	private static bool IsTruthy(JsonElement value) => value.ValueKind switch {
		JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.True => true,
		JsonValueKind.String => value.GetString() != string.Empty,
		JsonValueKind.Number => value.GetDouble() != 0,
		_ => false
	};

	/// <summary>
	/// The control attributes with a combobox, at any depth, for which the platform creates the list attribute itself.
	/// </summary>
	private static void CollectControlsWithPlatformList(JsonElement element, IReadOnlySet<string> declaredAttributes,
		HashSet<string> controls) {
		if (element.ValueKind == JsonValueKind.Array) {
			foreach (JsonElement item in element.EnumerateArray()) {
				CollectControlsWithPlatformList(item, declaredAttributes, controls);
			}
			return;
		}
		if (element.ValueKind != JsonValueKind.Object) {
			return;
		}
		if (TryGetFieldType(element, out string type) && IsComboBoxWithControl(element, type)
			&& TryGetBindingAttribute(element, out _, out _, out string attribute)
			&& !HasOwnList(element, declaredAttributes)) {
			controls.Add(attribute);
		}
		foreach (JsonElement child in element.EnumerateObject().Select(property => property.Value)) {
			CollectControlsWithPlatformList(child, declaredAttributes, controls);
		}
	}

	private static bool IsComboBoxWithControl(JsonElement values, string componentType) =>
		string.Equals(componentType, ComboBoxComponentType, StringComparison.Ordinal)
		&& TryGetStringProperty(values, "control", out _);

	private static bool HasOwnList(JsonElement comboBox, IReadOnlySet<string> declaredAttributes) =>
		TryGetStringProperty(comboBox, ComboBoxItemsPropertyName, out string items)
		&& items.StartsWith('$') && declaredAttributes.Contains(items[1..]);
}
