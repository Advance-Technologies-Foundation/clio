using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;

namespace Clio.Command.RelatedPages;

/// <summary>
/// Classifies the audience of a related-page entry without any remote call. The two STANDARD audiences are the general
/// one (no role, or the "All employees" role) and the portal one ("All external users"): their ids are the same on
/// every Creatio install. Every other role is a custom role, resolved by <see cref="IRelatedPageRoleResolver"/>.
/// An explicit role UId wins over the role name.
/// </summary>
internal static class RelatedPageAudience {
	// The names come from RelatedPageSpecBuilder (the CLI emitter of these role names), so the two cannot drift.
	private static readonly IReadOnlyDictionary<string, string> StandardRoleIds =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
			[RelatedPageSpecBuilder.EmployeesRoleName] = SysAdminUnitIds.AllEmployees.ToString("D"),
			[RelatedPageSpecBuilder.PortalRoleName] = SysAdminUnitIds.AllPortalUsers.ToString("D")
		};

	private static readonly IReadOnlyDictionary<string, string> StandardRoleNames =
		StandardRoleIds.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

	/// <summary>The name of a standard role by its UId in any GUID format; <c>null</c> for any other value.</summary>
	internal static string FindStandardRoleName(string roleUId) =>
		StandardRoleNames.GetValueOrDefault(NormalizeGuid(roleUId) ?? string.Empty);

	/// <summary>The UId of a standard role by its name; <c>null</c> for any other name.</summary>
	internal static string FindStandardRoleId(string roleName) =>
		StandardRoleIds.GetValueOrDefault(roleName?.Trim() ?? string.Empty);

	/// <summary>
	/// The role UId known without a lookup: the explicit one in canonical form, or the id of a standard role name.
	/// <c>null</c> when the entry has no role or names a custom one.
	/// </summary>
	internal static string FindRoleId(RelatedPageSpec page) =>
		string.IsNullOrWhiteSpace(page.Role) ? FindStandardRoleId(page.RoleName) : NormalizeGuid(page.Role);

	/// <summary>True when the entry has neither a role UId nor a role name.</summary>
	internal static bool IsRoleLess(RelatedPageSpec page) =>
		string.IsNullOrWhiteSpace(page.Role) && string.IsNullOrWhiteSpace(page.RoleName);

	/// <summary>True for an entry without a role or with the "All employees" role: the base set of an object.</summary>
	internal static bool IsGeneral(RelatedPageSpec page) =>
		IsRoleLess(page) || FindStandardRoleName(FindRoleId(page)) == RelatedPageSpecBuilder.EmployeesRoleName;

	/// <summary>True for an entry with the "All external users" role.</summary>
	internal static bool IsPortal(RelatedPageSpec page) =>
		FindStandardRoleName(FindRoleId(page)) == RelatedPageSpecBuilder.PortalRoleName;

	/// <summary>True for an entry with any role other than the two standard ones.</summary>
	internal static bool IsCustom(RelatedPageSpec page) => !IsGeneral(page) && !IsPortal(page);

	/// <summary>
	/// The bucket an entry belongs to. Role-less and "All employees" entries share one: both match every employee. A
	/// custom role is its UId, or its name in lower case until the name is resolved.
	/// </summary>
	internal static string Key(RelatedPageSpec page) {
		if (IsGeneral(page)) {
			return RelatedPageSpecBuilder.EmployeesRoleName;
		}
		return IsPortal(page)
			? RelatedPageSpecBuilder.PortalRoleName
			: FindRoleId(page) ?? page.RoleName.Trim().ToLowerInvariant();
	}

	/// <summary>
	/// Canonical "D" form of a GUID in any format, so stored values match what the Interface Designer writes; any other
	/// value is returned trimmed (callers validate where a GUID is required).
	/// </summary>
	internal static string NormalizeGuid(string value) =>
		Guid.TryParse(value?.Trim(), out Guid parsed) ? parsed.ToString("D") : value?.Trim();
}
