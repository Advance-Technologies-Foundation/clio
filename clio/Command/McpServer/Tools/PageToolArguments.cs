#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The unknown-argument refusal of <c>update-page</c>, <c>sync-pages</c> and <c>validate-page</c>. MCP binding drops a
/// field that matches no argument, so a misspelled or misplaced one would look like a call that honoured it.
/// </summary>
internal static class PageToolArguments {

	/// <summary>Describes the fields that <typeparamref name="TArgs"/> could not bind.</summary>
	/// <typeparam name="TArgs">The args record; its JSON names are the valid arguments.</typeparam>
	/// <param name="extensionData">The overflow bag of the record.</param>
	/// <param name="otherLevel">
	/// The record of the other level of a nested call; its arguments are right, only their place is wrong.
	/// </param>
	/// <param name="moveHint">Where an argument of <paramref name="otherLevel"/> belongs.</param>
	/// <returns>The refusal, or <see langword="null"/> when every field was bound.</returns>
	internal static string? DescribeUnknown<TArgs>(IReadOnlyDictionary<string, JsonElement>? extensionData,
		Type? otherLevel = null, string? moveHint = null) {
		if (extensionData is null || extensionData.Count == 0) {
			return null;
		}
		IReadOnlyList<string> known = ColumnPayloadFieldContract.GetKnownFields(typeof(TArgs));
		IReadOnlyList<string> otherLevelFields = otherLevel is null ? [] : ColumnPayloadFieldContract.GetKnownFields(otherLevel);
		ILookup<bool, string> keys = extensionData.Keys
			.ToLookup(key => otherLevelFields.Contains(key, StringComparer.OrdinalIgnoreCase));
		string? unknown = McpToolArgumentSupport.BuildLegacyAliasError(
			keys[false].ToDictionary(key => key, key => extensionData[key]),
			BuildAliases(known), ".", $"Valid: {string.Join(", ", known)}.");
		string? misplaced = keys[true].Any()
			? $"Move {moveHint}: {McpToolArgumentSupport.JoinCallerKeys([.. keys[true].Select(key => $"'{McpToolArgumentSupport.DescribeCallerKey(key)}'")])}."
			: null;
		return string.Join(" ", new[] { misplaced, unknown }.OfType<string>());
	}

	private static Dictionary<string, string> BuildAliases(IReadOnlyList<string> known) {
		Dictionary<string, string> aliases = new(StringComparer.OrdinalIgnoreCase);
		foreach (string name in known.Where(name => name.Contains('-'))) {
			aliases[name.Replace("-", string.Empty)] = name;
			aliases[name.Replace('-', '_')] = name;
		}
		if (known.Contains("environment-name")) {
			aliases["environment"] = "environment-name";
		}
		return aliases;
	}
}
