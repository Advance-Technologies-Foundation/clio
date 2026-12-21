using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;

namespace Clio.Common.EntitySchema;

/// <summary>
/// The titles and descriptions a schema stores, by culture name; blank values are left out.
/// </summary>
/// <param name="Caption">Titles by culture name, matched case-insensitively.</param>
/// <param name="Description">Descriptions by culture name, matched case-insensitively.</param>
public sealed record RuntimeEntitySchemaTitles(
	IReadOnlyDictionary<string, string> Caption,
	IReadOnlyDictionary<string, string> Description);

/// <summary>
/// Tells a schema's own title in a culture from one the site copied from its parent schema.
/// </summary>
/// <remarks>
/// A new object created with a title in one language only can store, under the other languages, its parent's
/// titles (for example "Base object" of <c>BaseEntity</c>). Read in such a language, the object would show its
/// parent's name. A title in a culture is taken as copied when it equals the parent's title in that culture while
/// the object's <c>en-US</c> title differs from the parent's: the object was renamed, the translation was not.
/// </remarks>
internal static class InheritedSchemaTitle
{
	/// <summary>
	/// Builds a case-insensitive culture map from <paramref name="values"/>, skipping blank values; the first
	/// value of a culture wins.
	/// </summary>
	internal static IReadOnlyDictionary<string, string> ToCultureMap(IEnumerable<KeyValuePair<string, string>> values) {
		Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
		foreach ((string culture, string value) in values ?? []) {
			if (!string.IsNullOrWhiteSpace(culture) && !string.IsNullOrWhiteSpace(value)) {
				map.TryAdd(culture, value);
			}
		}
		return map;
	}

	/// <summary>
	/// Whether the title in <paramref name="cultureName"/> could be a parent's copy, so the parent must be read to
	/// tell: the culture is not <c>en-US</c> and the object stores a title in it that differs from its English one.
	/// </summary>
	internal static bool NeedsParent(IReadOnlyDictionary<string, string> own, string cultureName) {
		if (string.IsNullOrWhiteSpace(cultureName) || IsEnglish(cultureName)) {
			return false;
		}
		string inCulture = Find(own, cultureName);
		return inCulture is not null
			&& !string.Equals(inCulture, Find(own, EntitySchemaDesignerSupport.DefaultCultureName), StringComparison.Ordinal);
	}

	/// <summary>
	/// Whether the object's title in <paramref name="cultureName"/> is the one it got from
	/// <paramref name="parent"/>. A missing parent proves nothing, so the title counts as the object's own.
	/// </summary>
	internal static bool IsCopiedFromParent(IReadOnlyDictionary<string, string> own,
		IReadOnlyDictionary<string, string> parent, string cultureName) {
		if (parent is null || !NeedsParent(own, cultureName)) {
			return false;
		}
		string english = EntitySchemaDesignerSupport.DefaultCultureName;
		return string.Equals(Find(own, cultureName), Find(parent, cultureName), StringComparison.Ordinal)
			&& !string.Equals(Find(own, english), Find(parent, english), StringComparison.Ordinal);
	}

	/// <summary>
	/// The culture to read the object's title in: <paramref name="cultureName"/>, or <c>en-US</c> when the title
	/// in <paramref name="cultureName"/> is the parent's copy.
	/// </summary>
	internal static string ResolveCulture(IReadOnlyDictionary<string, string> own,
		IReadOnlyDictionary<string, string> parent, string cultureName) =>
		IsCopiedFromParent(own, parent, cultureName) ? EntitySchemaDesignerSupport.DefaultCultureName : cultureName;

	private static bool IsEnglish(string cultureName) =>
		string.Equals(cultureName, EntitySchemaDesignerSupport.DefaultCultureName, StringComparison.OrdinalIgnoreCase);

	private static string Find(IReadOnlyDictionary<string, string> map, string cultureName) =>
		map.FirstOrDefault(entry => string.Equals(entry.Key, cultureName, StringComparison.OrdinalIgnoreCase)).Value;
}
