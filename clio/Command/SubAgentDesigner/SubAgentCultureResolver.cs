using System;
using System.Collections.Generic;
using System.Linq;

using Clio.Command.Localization;

namespace Clio.Command.SubAgentDesigner;

/// <summary>The environment's active cultures, its default one first, and the default culture.</summary>
/// <param name="Active">The active cultures, the default one first, so a caption clash is named in the culture most
/// users see.</param>
/// <param name="Default">The default culture: a user of a culture without a caption sees the caption in this one.</param>
public sealed record SubAgentCultures(IReadOnlyList<string> Active, string Default);

/// <summary>Resolves the cultures a Sub-agent's captions are written and checked in.</summary>
public interface ISubAgentCultureResolver {
	/// <summary>
	/// The environment's active cultures with its default culture first, and the culture the request writes captions
	/// in. A designer save keeps a caption in a culture the environment does not have, or has inactive, where no user
	/// sees it, so such a culture is refused.
	/// </summary>
	/// <param name="requested">The culture the request names; en-US when it names none.</param>
	/// <returns>The cultures and the culture of the captions, or why the requested culture is refused.</returns>
	(SubAgentCultures Cultures, string Culture, string Error) Resolve(string requested);
}

/// <inheritdoc cref="ISubAgentCultureResolver"/>
public sealed class SubAgentCultureResolver(
	ICreatioCultureCatalog cultureCatalog,
	IPrimaryCultureReader primaryCultureReader) : ISubAgentCultureResolver {

	internal const string DefaultCulture = "en-US";

	/// <inheritdoc />
	public (SubAgentCultures Cultures, string Culture, string Error) Resolve(string requested) {
		IReadOnlyList<CreatioCulture> all = cultureCatalog.GetCultures();
		List<string> active = all.Where(item => item.Active).Select(item => item.Name).ToList();
		string name = string.IsNullOrWhiteSpace(requested) ? DefaultCulture : requested.Trim();
		CreatioCulture match = all.FirstOrDefault(item =>
			string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
		if (match is not { Active: true }) {
			return (null, null, $"The culture '{name}' is not an active culture of this environment, so no user would "
				+ $"see a caption in it. Active cultures: {string.Join(", ", active)}.");
		}
		// An unreadable default culture falls back to the platform's own fallback; it only decides which caption a user
		// of a culture without one sees.
		string primary = primaryCultureReader.Read().Culture ?? PrimaryCultureReader.PlatformFallbackCulture;
		primary = all.FirstOrDefault(item => string.Equals(item.Name, primary, StringComparison.OrdinalIgnoreCase))
			?.Name ?? primary;
		if (active.RemoveAll(item => string.Equals(item, primary, StringComparison.OrdinalIgnoreCase)) > 0) {
			active.Insert(0, primary);
		}
		return (new SubAgentCultures(active, primary), match.Name, null);
	}
}
