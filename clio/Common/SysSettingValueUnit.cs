using System;

namespace Clio.Common;

/// <summary>
/// The kinds of administration unit a system setting value can belong to. Stable strings: they appear in tool output
/// and an agent branches on them.
/// </summary>
public static class SysSettingAdminUnitKind {

	/// <summary>A user (<c>SysAdminUnitTypeValue</c> 4 or 7).</summary>
	public const string User = "user";

	/// <summary>A portal user (<c>SysAdminUnitTypeValue</c> 5).</summary>
	public const string PortalUser = "portal-user";

	/// <summary>An organisational or functional role (<c>SysAdminUnitTypeValue</c> 0, 1, 2, 3 or 6).</summary>
	public const string Role = "role";

	/// <summary>The All employees role, whose value is the setting's default.</summary>
	public const string AllEmployees = "all-employees";

	/// <summary>The All external users role.</summary>
	public const string AllExternalUsers = "all-external-users";
}

/// <summary>
/// One stored value of a system setting and the administration unit it belongs to.
/// </summary>
/// <param name="ValueRowId">The <c>SysSettingsValue.Id</c>.</param>
/// <param name="AdminUnitId">The <c>SysAdminUnit.Id</c> the value belongs to.</param>
/// <param name="AdminUnitName">The unit's name as the environment returns it.</param>
/// <param name="Kind">One of <see cref="SysSettingAdminUnitKind"/>.</param>
public sealed record SysSettingValueUnit(Guid ValueRowId, Guid AdminUnitId, string AdminUnitName, string Kind) {

	/// <summary>
	/// Classifies an administration unit for the value counts of the system setting tools.
	/// </summary>
	/// <remarks>
	/// The two built-in roles are recognised by id before the type rule, because the All employees row is the
	/// setting's default and must never be counted as a role value, and <c>IsDef</c> is not a reliable marker of it.
	/// </remarks>
	/// <param name="adminUnitId">The unit's id.</param>
	/// <param name="typeValue">The unit's <c>SysAdminUnitTypeValue</c>; <see langword="null"/> when it was not read.</param>
	/// <returns>One of <see cref="SysSettingAdminUnitKind"/>.</returns>
	public static string KindOf(Guid adminUnitId, int? typeValue) {
		if (adminUnitId == SysAdminUnitIds.AllEmployees) {
			return SysSettingAdminUnitKind.AllEmployees;
		}
		if (adminUnitId == SysAdminUnitIds.AllPortalUsers) {
			return SysSettingAdminUnitKind.AllExternalUsers;
		}
		return typeValue switch {
			4 or 7 => SysSettingAdminUnitKind.User,
			5 => SysSettingAdminUnitKind.PortalUser,
			_ => SysSettingAdminUnitKind.Role
		};
	}
}
