using System;
using System.Collections.Generic;
using System.Linq;

namespace Clio.Command;

/// <summary>
/// Resolves the "update on install" marks a caller sets with <c>force-update-columns</c> on
/// <c>create-data-binding-db</c> and <c>create-data-binding</c>. The list is the complete set of marks: it replaces
/// the stored marks and keeps the stored key columns.
/// </summary>
internal static class DataBindingForceUpdateMarks {

	/// <summary>The option name, as the CLI (with <c>--</c>) and the MCP tools spell it.</summary>
	internal const string OptionName = "force-update-columns";

	/// <summary>
	/// Reads the option value. The CLI parser gives an empty sequence when the option is omitted and one empty entry
	/// for <c>""</c>; the MCP tools pass <see langword="null"/> when omitted and one empty entry for an empty array.
	/// </summary>
	/// <param name="values">The raw option value.</param>
	/// <returns><see langword="null"/> when the option was not given, so the stored marks are kept; an empty list
	/// when every mark is cleared; otherwise the distinct, trimmed column names.</returns>
	internal static IReadOnlyList<string>? Normalize(IEnumerable<string>? values) {
		if (values is null) {
			return null;
		}
		List<string> raw = values.ToList();
		if (raw.Count == 0) {
			return null;
		}
		return raw
			.Select(value => value?.Trim())
			.Where(value => !string.IsNullOrEmpty(value))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	/// <summary>
	/// Checks the requested marks against the columns the binding delivers and returns them spelled as the binding
	/// spells them.
	/// </summary>
	/// <param name="bindingName">The binding the marks are for; named in the errors.</param>
	/// <param name="requested">The requested marks, from <see cref="Normalize"/>.</param>
	/// <param name="boundColumns">The columns the binding delivers.</param>
	/// <param name="keyColumns">The binding's key columns.</param>
	/// <exception cref="InvalidOperationException">A requested column is a key column, or the binding does not
	/// deliver it.</exception>
	internal static IReadOnlyList<string> Resolve(string bindingName, IReadOnlyList<string> requested,
		IEnumerable<string> boundColumns, IEnumerable<string> keyColumns) {
		HashSet<string> keys = new(keyColumns, StringComparer.OrdinalIgnoreCase);
		List<string> bound = boundColumns.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		List<string> keyListed = requested.Where(keys.Contains).ToList();
		if (keyListed.Count > 0) {
			throw new InvalidOperationException(
				$"Column(s) {Quote(keyListed)} of binding '{bindingName}' are key columns: an install matches the target "
				+ $"row on them, so they cannot also be updated on install. Remove them from {OptionName}.");
		}
		List<string> notBound = requested
			.Where(column => !bound.Contains(column, StringComparer.OrdinalIgnoreCase))
			.ToList();
		if (notBound.Count > 0) {
			throw new InvalidOperationException(
				$"Column(s) {Quote(notBound)} named in {OptionName} are not bound by '{bindingName}'. A mark applies only "
				+ $"to a column the binding delivers: {Quote(bound)}.");
		}
		return requested
			.Select(column => bound.First(name => string.Equals(name, column, StringComparison.OrdinalIgnoreCase)))
			.ToList();
	}

	/// <summary>Returns the stored marks the requested set does not keep.</summary>
	/// <param name="storedMarks">The marks the binding stores for the columns it delivers.</param>
	/// <param name="requested">The marks the call sets.</param>
	internal static IReadOnlyList<string> Cleared(IEnumerable<string> storedMarks, IReadOnlyList<string> requested) =>
		storedMarks
			.Where(column => !requested.Contains(column, StringComparer.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

	/// <summary>Builds the warning that names the marks a call cleared.</summary>
	/// <param name="bindingName">The binding whose marks were cleared.</param>
	/// <param name="cleared">The cleared marks; not empty.</param>
	/// <param name="resolveOnly">The call only answers what it would do, so no mark was cleared.</param>
	internal static string BuildClearedWarning(string bindingName, IReadOnlyList<string> cleared, bool resolveOnly = false) =>
		resolveOnly
			? $"Binding '{bindingName}' updates column(s) {Quote(cleared)} on install: the real call would clear their "
				+ $"'update on install' mark ({OptionName}), so an install would keep the target's value of them."
			: $"Binding '{bindingName}' no longer updates column(s) {Quote(cleared)} on install: {OptionName} cleared their "
				+ "'update on install' mark, so an install keeps the target's value of them.";

	private static string Quote(IEnumerable<string> columns) =>
		string.Join(", ", columns.Select(column => $"'{column}'"));
}
