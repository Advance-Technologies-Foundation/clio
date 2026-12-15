using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// The column UIds a <c>SysSettings</c> or <c>SysSettingsValue</c> binding row carries its key cells under.
/// </summary>
/// <param name="CodeColumnUIds"><c>SysSettings.Code</c>.</param>
/// <param name="IdColumnUIds"><c>Id</c> of either schema.</param>
/// <param name="SettingColumnUIds"><c>SysSettingsValue.SysSettings</c>.</param>
internal sealed record SysSettingBindingColumns(
	IReadOnlySet<Guid> CodeColumnUIds,
	IReadOnlySet<Guid> IdColumnUIds,
	IReadOnlySet<Guid> SettingColumnUIds) {

	/// <summary>
	/// The UIds seen in bindings on measured stands and declared in Creatio Core. The runtime schema's own UIds are
	/// added to these, never used instead of them, so a binding made on an environment that reports other UIds is
	/// still recognised.
	/// </summary>
	internal static SysSettingBindingColumns Known { get; } = new(
		new HashSet<Guid> {
			new("13aad544-ec30-4e76-a373-f0cff3202e24"),
			new("1D97DA59-626D-4908-94B3-473B3EA1E3C6")
		},
		new HashSet<Guid> { new(PackageBindingData.IdColumnUId) },
		new HashSet<Guid> { new("0fde6f1e-22c5-48c7-9c89-6f0031e270de") });

	/// <summary>Adds UIds read from the runtime schemas.</summary>
	internal SysSettingBindingColumns With(IEnumerable<Guid> code, IEnumerable<Guid> id, IEnumerable<Guid> setting) =>
		new(CodeColumnUIds.Concat(code).ToHashSet(), IdColumnUIds.Concat(id).ToHashSet(),
			SettingColumnUIds.Concat(setting).ToHashSet());
}

/// <summary>A binding and its decoded rows.</summary>
/// <param name="Binding">The binding as read from <c>SysPackageSchemaData</c>.</param>
/// <param name="Rows">Its rows as cells.</param>
internal sealed record DecodedPackageBinding(PackageBindingRow Binding, IReadOnlyList<IReadOnlyList<BindingCell>> Rows);

/// <summary>A binding that ships the setting.</summary>
/// <param name="Binding">The binding.</param>
/// <param name="Schema"><c>SysSettings</c> or <c>SysSettingsValue</c>.</param>
/// <param name="MatchedBy">One of <see cref="SysSettingDeleteMatchKinds"/>.</param>
/// <param name="RowsInBinding">How many rows the binding holds.</param>
/// <param name="MatchedRowIds">The Id cells of the matched rows.</param>
internal sealed record SysSettingBindingMatch(PackageBindingRow Binding, string Schema, string MatchedBy,
	int RowsInBinding, IReadOnlyList<string> MatchedRowIds);

/// <summary>
/// Finds the package data bindings that ship a system setting, by the rules install applies.
/// </summary>
/// <remarks>
/// Install matches a <c>SysSettings</c> row by its code and remaps a value row's <c>SysSettings</c> Id through the
/// Id-to-code map of the definition rows it installs, so a definition row with this code ships the setting whatever
/// Id it carries, and a value row pointing at that Id lands on this setting. A value row is never matched by its
/// display value: install writes its raw Id, which cannot create a value of this setting.
/// </remarks>
internal static class SysSettingBindingMatcher {

	internal const string DefinitionSchema = "SysSettings";
	internal const string ValueSchema = "SysSettingsValue";

	/// <summary>Matches both schemas' bindings and lists value bindings first.</summary>
	/// <param name="code">The setting's code.</param>
	/// <param name="settingId">The setting's Id on this environment.</param>
	/// <param name="valueRowIds">The Ids of the setting's value rows on this environment.</param>
	/// <param name="definitionBindings">The decoded <c>SysSettings</c> bindings.</param>
	/// <param name="valueBindings">The decoded <c>SysSettingsValue</c> bindings.</param>
	/// <param name="columns">The key column UIds.</param>
	/// <returns>The bindings that ship the setting: value bindings first, because a value binding needs its
	/// definition bound, so a user removing them must start with the value bindings.</returns>
	internal static IReadOnlyList<SysSettingBindingMatch> Match(string code, Guid settingId,
		IReadOnlyCollection<Guid> valueRowIds, IReadOnlyList<DecodedPackageBinding> definitionBindings,
		IReadOnlyList<DecodedPackageBinding> valueBindings, SysSettingBindingColumns columns) {
		HashSet<Guid> settingIds = [settingId];
		List<SysSettingBindingMatch> definitionMatches = [];
		foreach (DecodedPackageBinding decoded in definitionBindings) {
			List<string> matchedIds = [];
			string matchedBy = null;
			foreach (IReadOnlyList<BindingCell> row in decoded.Rows) {
				string rowId = FirstValue(row, columns.IdColumnUIds);
				string rowCode = FirstValue(row, columns.CodeColumnUIds);
				bool hasCodeCell = row.Any(cell => IsColumn(cell, columns.CodeColumnUIds));
				string rowMatch = hasCodeCell
					? string.Equals(rowCode, code, StringComparison.OrdinalIgnoreCase) ? SysSettingDeleteMatchKinds.Code : null
					: ParseGuid(rowId) == settingId ? SysSettingDeleteMatchKinds.Id : null;
				if (rowMatch is null) {
					continue;
				}
				matchedBy ??= rowMatch;
				matchedIds.Add(rowId);
				if (ParseGuid(rowId) is Guid alias) {
					settingIds.Add(alias);
				}
			}
			if (matchedBy is not null) {
				definitionMatches.Add(new SysSettingBindingMatch(decoded.Binding, DefinitionSchema, matchedBy,
					decoded.Rows.Count, Distinct(matchedIds)));
			}
		}
		HashSet<Guid> valueIds = valueRowIds.ToHashSet();
		List<SysSettingBindingMatch> valueMatches = [];
		foreach (DecodedPackageBinding decoded in valueBindings) {
			List<string> matchedIds = [];
			string matchedBy = null;
			foreach (IReadOnlyList<BindingCell> row in decoded.Rows) {
				string rowId = FirstValue(row, columns.IdColumnUIds);
				string rowMatch = ParseGuid(FirstValue(row, columns.SettingColumnUIds)) is Guid setting
					&& settingIds.Contains(setting)
						? SysSettingDeleteMatchKinds.SettingId
						: ParseGuid(rowId) is Guid id && valueIds.Contains(id)
							? SysSettingDeleteMatchKinds.ValueRowId
							: null;
				if (rowMatch is null) {
					continue;
				}
				matchedBy ??= rowMatch;
				matchedIds.Add(rowId);
			}
			if (matchedBy is not null) {
				valueMatches.Add(new SysSettingBindingMatch(decoded.Binding, ValueSchema, matchedBy,
					decoded.Rows.Count, Distinct(matchedIds)));
			}
		}
		return valueMatches.OrderBy(match => match.Binding.PackageName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(match => match.Binding.Name, StringComparer.OrdinalIgnoreCase)
			.Concat(definitionMatches.OrderBy(match => match.Binding.PackageName, StringComparer.OrdinalIgnoreCase)
				.ThenBy(match => match.Binding.Name, StringComparer.OrdinalIgnoreCase))
			.ToArray();
	}

	/// <summary>
	/// Whether a binding is named as the designer and <c>create-data-binding-db</c> name a binding of this one
	/// setting, so its data must be readable before the setting may be deleted.
	/// </summary>
	internal static bool IsNamedFor(PackageBindingRow binding, string code) =>
		string.Equals(binding.Name, $"{DefinitionSchema}_{code}", StringComparison.OrdinalIgnoreCase)
		|| string.Equals(binding.Name, $"{ValueSchema}_{code}", StringComparison.OrdinalIgnoreCase);

	private static bool IsColumn(BindingCell cell, IReadOnlySet<Guid> columnUIds) =>
		Guid.TryParse(cell.ColumnUId, out Guid uId) && columnUIds.Contains(uId);

	private static string FirstValue(IReadOnlyList<BindingCell> row, IReadOnlySet<Guid> columnUIds) =>
		row.Where(cell => IsColumn(cell, columnUIds)).Select(cell => cell.Value).FirstOrDefault();

	private static Guid? ParseGuid(string value) => Guid.TryParse(value, out Guid id) ? id : null;

	private static IReadOnlyList<string> Distinct(IEnumerable<string> ids) =>
		ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
