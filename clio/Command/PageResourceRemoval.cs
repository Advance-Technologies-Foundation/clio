namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// The outcome of removing named resource registrations from a page schema's own <c>localizableStrings</c>.
/// </summary>
/// <param name="LocalizableStrings">The entries left after the removal.</param>
/// <param name="Removed">The keys whose entries were removed.</param>
/// <param name="NotFound">The requested keys the schema's own <c>localizableStrings</c> does not hold.</param>
internal sealed record PageResourceRemovalResult(
	JArray LocalizableStrings,
	IReadOnlyList<string> Removed,
	IReadOnlyList<string> NotFound);

/// <summary>
/// Parses and applies the <c>remove-resources</c> argument of <c>update-page</c>: removes whole resource
/// registrations (every culture of an entry) from the editable schema's own <c>localizableStrings</c>, so an agent
/// can undo resource strings it added. A body-only restore cannot do that, because the save carries every stored
/// entry forward (<see cref="ResourceStringHelper.CleanAndMerge"/>).
/// </summary>
internal static class PageResourceRemoval {

	/// <summary>The canonical error for a malformed <c>remove-resources</c> payload.</summary>
	internal const string InvalidPayloadError =
		"remove-resources must be a JSON array of non-empty resource key strings, for example [\"UsrMyButton_caption\"]";

	/// <summary>The refusal of a removal that the page checksum does not guard.</summary>
	/// <remarks>
	/// The checksum must be passed explicitly (MCP <c>checksum</c>, CLI <c>--expected-checksum</c>); the
	/// <c>.clio-pages</c> baseline the previous get-page recorded does not replace it. It is compared before the save.
	/// </remarks>
	internal const string ChecksumRequiredError =
		"remove-resources requires the page checksum: pass the `editable.checksum` of the get-page this change is "
		+ "based on (MCP `checksum`, CLI `--expected-checksum`), and do not combine it with force. Nothing was saved.";

	/// <summary>The refusal of a removal whose conflict check did not compare the page with a baseline.</summary>
	internal const string ChecksumNotVerifiedError =
		"remove-resources was refused because the page checksum could not be verified (the server returned no "
		+ "checksum for the editable schema, or the schema does not exist yet), so the removal would not be "
		+ "guarded. Nothing was saved.";

	/// <summary>
	/// Parses the <c>remove-resources</c> argument.
	/// </summary>
	/// <param name="payload">A JSON array of key strings, or <c>null</c>/blank for no removal.</param>
	/// <param name="keys">The distinct keys in request order; empty when nothing is to be removed.</param>
	/// <returns><c>true</c> when the payload is absent or well-formed.</returns>
	internal static bool TryParse(string payload, out IReadOnlyList<string> keys) {
		keys = [];
		if (string.IsNullOrWhiteSpace(payload)) {
			return true;
		}
		JToken token;
		try {
			token = JToken.Parse(payload);
		} catch (JsonException) {
			return false;
		}
		if (token is not JArray array) {
			return false;
		}
		var result = new List<string>();
		foreach (JToken item in array) {
			string key = item.Type == JTokenType.String ? item.ToString().Trim() : null;
			if (string.IsNullOrEmpty(key)) {
				return false;
			}
			if (!result.Contains(key, StringComparer.Ordinal)) {
				result.Add(key);
			}
		}
		keys = result;
		return true;
	}

	/// <summary>
	/// Finds the keys to remove that would come back or render raw after the save: a key the written body still
	/// references, or a key the same call also passes in <c>resources</c>.
	/// </summary>
	/// <param name="keys">The keys to remove.</param>
	/// <param name="bodyKeys">The resource keys the written body references.</param>
	/// <param name="explicitResources">The <c>resources</c> argument of the call, or <c>null</c>.</param>
	/// <returns>An error describing the conflicting keys, or <c>null</c> when there are none.</returns>
	internal static string FindConflicts(IReadOnlyCollection<string> keys, IReadOnlySet<string> bodyKeys,
		IReadOnlyDictionary<string, string> explicitResources) {
		List<string> referenced = keys.Where(bodyKeys.Contains).ToList();
		List<string> supplied = keys.Where(key => explicitResources?.ContainsKey(key) == true).ToList();
		var problems = new List<string>();
		if (referenced.Count > 0) {
			problems.Add($"the body still references {string.Join(", ", referenced)}; remove those references from "
				+ "the body in the same call, or keep the resources");
		}
		if (supplied.Count > 0) {
			problems.Add($"{string.Join(", ", supplied)} are also passed in resources");
		}
		return problems.Count == 0
			? null
			: $"remove-resources cannot remove these keys: {string.Join("; ", problems)}. Nothing was saved.";
	}

	/// <summary>
	/// Removes the entries named by <paramref name="keys"/> from <paramref name="localizableStrings"/>. Keys are
	/// matched exactly (ordinal), the way the platform stores them. Inherited keys are not entries of the editable
	/// schema and are reported as not found.
	/// </summary>
	/// <param name="localizableStrings">The editable schema's own entries, or <c>null</c>.</param>
	/// <param name="keys">The keys to remove.</param>
	/// <returns>The remaining entries and what was and was not removed.</returns>
	internal static PageResourceRemovalResult Apply(JArray localizableStrings, IReadOnlyCollection<string> keys) {
		var remaining = new JArray();
		var removed = new List<string>();
		foreach (JToken entry in localizableStrings ?? new JArray()) {
			string name = (entry as JObject)?["name"]?.ToString();
			if (name != null && keys.Contains(name, StringComparer.Ordinal)) {
				if (!removed.Contains(name, StringComparer.Ordinal)) {
					removed.Add(name);
				}
				continue;
			}
			remaining.Add(entry.DeepClone());
		}
		List<string> notFound = keys.Where(key => !removed.Contains(key, StringComparer.Ordinal)).ToList();
		return new PageResourceRemovalResult(remaining, removed, notFound);
	}

	/// <summary>
	/// Builds the warning for requested keys the schema's own <c>localizableStrings</c> does not hold.
	/// </summary>
	/// <param name="notFound">The keys that were not found.</param>
	/// <returns>The warning, or <c>null</c> when every key was found.</returns>
	internal static string DescribeNotFound(IReadOnlyCollection<string> notFound) =>
		notFound.Count == 0
			? null
			: $"remove-resources: {string.Join(", ", notFound)} not registered on the editable schema itself, so "
				+ "nothing was removed for them (already removed, never added, or inherited from a parent schema, "
				+ "which this call cannot change).";
}
