using System;
using System.Collections.Generic;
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
	/// The cultures to read a schema's own title and description in: <paramref name="cultureName"/>, or <c>en-US</c>
	/// for a value the site copied from the parent. The parent is read only when a value could be such a copy: the
	/// schema does not replace its parent, and stores a value in <paramref name="cultureName"/> and a different
	/// English one. Without an English value of its own there is nothing better to fall back to.
	/// </summary>
	/// <param name="tryReadParent">Reads the parent's titles by UId; <c>null</c> when they cannot be read.</param>
	internal static (string CaptionCulture, string DescriptionCulture) ResolveCultures(
		IReadOnlyDictionary<string, string> ownCaption, IReadOnlyDictionary<string, string> ownDescription,
		bool extendParent, Guid parentUId, string cultureName,
		Func<Guid, RuntimeEntitySchemaTitles> tryReadParent) {
		bool captionNeedsParent = NeedsParent(ownCaption, cultureName);
		bool descriptionNeedsParent = NeedsParent(ownDescription, cultureName);
		RuntimeEntitySchemaTitles parent = !extendParent && parentUId != Guid.Empty
			&& (captionNeedsParent || descriptionNeedsParent)
				? tryReadParent(parentUId)
				: null;
		if (parent is null) {
			return (cultureName, cultureName);
		}
		return (
			captionNeedsParent && IsCopiedFromParent(ownCaption, parent.Caption, cultureName) ? English : cultureName,
			descriptionNeedsParent && IsCopiedFromParent(ownDescription, parent.Description, cultureName)
				? English
				: cultureName);
	}

	private const string English = EntitySchemaDesignerSupport.DefaultCultureName;

	private static bool NeedsParent(IReadOnlyDictionary<string, string> own, string cultureName) {
		if (string.IsNullOrWhiteSpace(cultureName) || IsEnglish(cultureName)) {
			return false;
		}
		string inCulture = Find(own, cultureName);
		string english = Find(own, English);
		return inCulture is not null && english is not null && !string.Equals(inCulture, english, StringComparison.Ordinal);
	}

	private static bool IsCopiedFromParent(IReadOnlyDictionary<string, string> own,
		IReadOnlyDictionary<string, string> parent, string cultureName) =>
		string.Equals(Find(own, cultureName), Find(parent, cultureName), StringComparison.Ordinal)
		&& !string.Equals(Find(own, English), Find(parent, English), StringComparison.Ordinal);

	private static bool IsEnglish(string cultureName) =>
		string.Equals(cultureName, English, StringComparison.OrdinalIgnoreCase);

	private static string Find(IReadOnlyDictionary<string, string> map, string cultureName) =>
		map.GetValueOrDefault(cultureName);
}
