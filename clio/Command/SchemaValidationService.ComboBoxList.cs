using System;
using System.Collections.Generic;

namespace Clio.Command;

/// <summary>
/// ENG-94586: rejects a combobox whose own list attribute stops the page from opening.
/// </summary>
public static partial class SchemaValidationService {

	private const string ComboBoxComponentType = "crt.ComboBox";
	private const string ComboBoxItemsPropertyName = "items";
	private const string ComboBoxListSuffix = "_List";

	/// <summary>
	/// Adds an error when an inserted combobox binds <c>control</c> to a data-bound attribute and <c>items</c> to a
	/// list attribute of the body with another name than <c>&lt;control attribute&gt;_List</c>.
	/// </summary>
	/// <remarks>
	/// The platform prepares the list of a data-bound combobox in <c>&lt;control attribute&gt;_List</c>. It creates
	/// that attribute only when <c>items</c> is not bound to another one, and then reads it without a check, so the
	/// page stops at its loading mask with "Cannot read properties of undefined (reading 'embeddedModel')".
	/// A body that also declares <c>&lt;control attribute&gt;_List</c> is accepted, and so is a list attribute the
	/// body does not declare: neither fails this way for certain.
	/// </remarks>
	private static void AppendOwnComboBoxListError(
		InsertedFieldDescriptor descriptor,
		IReadOnlySet<string> declaredAttributes,
		IReadOnlyDictionary<string, string> modelPaths,
		SchemaValidationResult result) {
		string attribute = descriptor.BindingAttribute;
		string platformList = attribute + ComboBoxListSuffix;
		if (!string.Equals(descriptor.ComponentType, ComboBoxComponentType, StringComparison.Ordinal)
			|| !modelPaths.ContainsKey(attribute)
			|| declaredAttributes.Contains(platformList)
			|| !TryGetStringProperty(descriptor.Values, ComboBoxItemsPropertyName, out string items)
			|| !items.StartsWith('$')
			|| !declaredAttributes.Contains(items[1..])) {
			return;
		}
		result.Errors.Add(
			$"inserted field controls: field '{Sanitize(descriptor.DisplayName)}' (type '{ComboBoxComponentType}') binds "
			+ $"items to its own list '{Sanitize(items)}', and the page does not open: the platform keeps the list of "
			+ $"'${Sanitize(attribute)}' in '{Sanitize(platformList)}'. Remove items and the list's data source. To filter "
			+ $"or sort the list, declare only {{\"{Sanitize(platformList)}\":{{\"isCollection\":true,\"modelConfig\":"
			+ "{\"filterAttributes\":[{\"name\":\"<FilterAttribute>\",\"loadOnChange\":true}]}}} in viewModelConfigDiff.");
	}
}
