using System;
using System.Collections.Generic;
using System.Linq;

namespace Clio.Command;

/// <summary>
/// One requested user task parameter or composite-list item: its settings by key (<c>code</c>, <c>title</c>,
/// <c>type</c>, <c>direction</c>, ...).
/// </summary>
/// <remarks>
/// The CLI gives the settings as one <c>key=value;key=value</c> text; the MCP tools give them as typed
/// arguments, so a title that contains <c>;</c> or <c>=</c> is never parsed.
/// </remarks>
/// <param name="Label">How a message names the definition.</param>
/// <param name="Values">The settings; keys are compared without case.</param>
public sealed record UserTaskParameterDefinition(string Label, IReadOnlyDictionary<string, string> Values) {

	/// <summary>Builds a definition from typed settings, leaving out the ones without a value.</summary>
	/// <param name="settings">Setting keys and values.</param>
	/// <returns>The definition.</returns>
	public static UserTaskParameterDefinition FromSettings(params (string Key, string Value)[] settings) {
		Dictionary<string, string> values = settings
			.Where(setting => !string.IsNullOrWhiteSpace(setting.Value))
			.ToDictionary(setting => setting.Key, setting => setting.Value, StringComparer.OrdinalIgnoreCase);
		return new UserTaskParameterDefinition(values.GetValueOrDefault("code", "(no code)"), values);
	}

	/// <summary>Parses the CLI text form.</summary>
	/// <param name="text">A definition as <c>key=value</c> pairs separated by <c>;</c>.</param>
	/// <returns>The definition.</returns>
	/// <exception cref="InvalidOperationException">The text is not in that form.</exception>
	public static UserTaskParameterDefinition Parse(string text) {
		if (string.IsNullOrWhiteSpace(text)) {
			throw new InvalidOperationException("Parameter definition cannot be empty.");
		}

		var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			int separatorIndex = part.IndexOf('=');
			if (separatorIndex < 0) {
				separatorIndex = part.IndexOf(':');
			}

			if (separatorIndex <= 0) {
				throw new InvalidOperationException(
					$"Parameter definition '{text}' must use '<key>=<value>' pairs separated by ';'.");
			}

			string key = part[..separatorIndex].Trim();
			if (string.IsNullOrWhiteSpace(key)) {
				throw new InvalidOperationException($"Parameter definition '{text}' contains an empty key.");
			}

			values[key] = part[(separatorIndex + 1)..].Trim();
		}

		return new UserTaskParameterDefinition(text, values);
	}
}
