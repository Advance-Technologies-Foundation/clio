using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;

namespace Clio.Command.RelatedPages;

/// <summary>Resolves the roles of related-page entries against the <c>SysAdminUnit</c> rows of the environment.</summary>
internal interface IRelatedPageRoleResolver {
	/// <summary>
	/// Resolves the role of every entry to a UId and checks that the environment opens pages by role. Entries without a
	/// role and the two standard roles are resolved without any remote call.
	/// </summary>
	/// <param name="pages">The entries of the request, already validated for shape.</param>
	/// <returns>The same entries in the same order, and what the caller still has to check.</returns>
	/// <exception cref="ArgumentException">A role does not exist, several roles have the name, the UId is not a role, the
	/// role and the role name differ, or the environment does not support pages by role.</exception>
	/// <exception cref="InvalidOperationException">The roles or the support could not be read.</exception>
	RelatedPageRoleResolution Resolve(IReadOnlyList<RelatedPageSpec> pages);

	/// <summary>
	/// Reads the names of roles. A standard role needs no remote call; the others are read in one request.
	/// </summary>
	/// <param name="roleUIds">Role UIds as stored in the add-on; blank and malformed values are ignored.</param>
	/// <returns>Name by canonical UId; a role that does not exist is absent.</returns>
	/// <exception cref="InvalidOperationException">The roles could not be read.</exception>
	IReadOnlyDictionary<string, string> FindNames(IEnumerable<string> roleUIds);
}

/// <summary>Outcome of <see cref="IRelatedPageRoleResolver.Resolve"/>.</summary>
/// <param name="Pages">The entries with <see cref="RelatedPageSpec.Role"/> set to the canonical role UId, or
/// <c>null</c> for an entry without a role.</param>
/// <param name="MissingRoleIds">Role UIds that no <c>SysAdminUnit</c> row has. Only an entry that is already stored may
/// keep such a role.</param>
/// <param name="ExternalRoleIds">UIds of the custom roles of external users.</param>
internal sealed record RelatedPageRoleResolution(
	IReadOnlyList<RelatedPageSpec> Pages,
	IReadOnlyCollection<string> MissingRoleIds,
	IReadOnlyCollection<string> ExternalRoleIds);

/// <inheritdoc cref="IRelatedPageRoleResolver" />
internal sealed class RelatedPageRoleResolver(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IRelatedPageRoleSupportProbe supportProbe)
	: IRelatedPageRoleResolver {

	private const string AdminUnitSchema = "SysAdminUnit";
	private const int ExternalConnectionType = 1;

	// SysAdminUnitTypeValue of the roles: organization, division, manager, team and functional role. 4, 5 and 7 are users.
	private static readonly HashSet<int> RoleTypes = [0, 1, 2, 3, 6];

	/// <inheritdoc />
	public RelatedPageRoleResolution Resolve(IReadOnlyList<RelatedPageSpec> pages) {
		RelatedPageSpec[] custom = pages.Where(RelatedPageAudience.IsCustom).ToArray();
		if (custom.Length == 0) {
			return new RelatedPageRoleResolution(
				pages.Select(page => page with { Role = RelatedPageAudience.FindRoleId(page) }).ToList(), [], []);
		}
		IReadOnlyList<RoleRow> units = ReadUnits(
			custom.Where(page => !string.IsNullOrWhiteSpace(page.Role)).Select(page => RelatedPageAudience.FindRoleId(page)),
			custom.Where(page => string.IsNullOrWhiteSpace(page.Role)).Select(page => page.RoleName.Trim()));
		HashSet<string> missing = [];
		Dictionary<Guid, string> external = [];
		Dictionary<Guid, string> employee = [];
		List<RelatedPageSpec> resolved = [];
		foreach (RelatedPageSpec page in pages) {
			if (!RelatedPageAudience.IsCustom(page)) {
				resolved.Add(page with { Role = RelatedPageAudience.FindRoleId(page) });
				continue;
			}
			RoleRow role = string.IsNullOrWhiteSpace(page.Role) ? FindByName(units, page.RoleName.Trim()) : FindById(units, page);
			string roleId = role?.Id.ToString("D") ?? RelatedPageAudience.FindRoleId(page);
			resolved.Add(page with { Role = roleId });
			if (role is null) {
				// Nobody has a deleted role, so it needs no toggle: the caller accepts it only as a row already stored.
				missing.Add(roleId);
			} else if (role.ConnectionType == ExternalConnectionType) {
				external[role.Id] = role.Name;
			} else {
				employee[role.Id] = role.Name;
			}
		}
		if (employee.Count + external.Count > 0) {
			EnsureSupported(employee, external);
		}
		return new RelatedPageRoleResolution(resolved, missing, external.Keys.Select(id => id.ToString("D")).ToHashSet());
	}

	/// <inheritdoc />
	public IReadOnlyDictionary<string, string> FindNames(IEnumerable<string> roleUIds) {
		Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> unknown = new(StringComparer.OrdinalIgnoreCase);
		foreach (string roleUId in roleUIds.Where(value => Guid.TryParse(value, out _))) {
			string id = RelatedPageAudience.NormalizeGuid(roleUId);
			if (RelatedPageAudience.FindStandardRoleName(id) is { } standardName) {
				names[id] = standardName;
			} else {
				unknown.Add(id);
			}
		}
		if (unknown.Count > 0) {
			foreach (RoleRow unit in ReadUnits(unknown, [])) {
				names[unit.Id.ToString("D")] = unit.Name;
			}
		}
		return names;
	}

	private void EnsureSupported(
		IReadOnlyDictionary<Guid, string> employeeRoles, IReadOnlyDictionary<Guid, string> externalRoles) {
		string reason = supportProbe.FindUnsupportedReason(employeeRoles, externalRoles);
		if (reason is not null) {
			throw new ArgumentException(RelatedPageAddonMessages.UnsupportedAudience(reason));
		}
	}

	private static RoleRow FindByName(IReadOnlyList<RoleRow> units, string name) {
		RoleRow[] roles = units.Where(unit => IsRole(unit) && HasName(unit, name)).DistinctBy(unit => unit.Id).ToArray();
		return roles.Length switch {
			0 => throw new ArgumentException(RelatedPageAddonMessages.RoleNameNotFound(name)),
			1 => roles[0],
			_ => throw new ArgumentException(
				RelatedPageAddonMessages.RoleNameAmbiguous(name, roles.Select(role => role.Id.ToString("D"))))
		};
	}

	// Null when no unit has the UId. The caller decides: a stored row may still point at a deleted role. With a name the
	// entry means an existing role, so there the UId is a mistake.
	private static RoleRow FindById(IReadOnlyList<RoleRow> units, RelatedPageSpec page) {
		string roleId = RelatedPageAudience.FindRoleId(page);
		RoleRow unit = units.FirstOrDefault(row => row.Id.ToString("D") == roleId);
		if (unit is null) {
			return string.IsNullOrWhiteSpace(page.RoleName)
				? null
				: throw new ArgumentException(RelatedPageAddonMessages.RoleIdNotFound(roleId));
		}
		if (!IsRole(unit)) {
			throw new ArgumentException(RelatedPageAddonMessages.NotARole(roleId));
		}
		if (!string.IsNullOrWhiteSpace(page.RoleName) && !HasName(unit, page.RoleName.Trim())) {
			throw new ArgumentException(RelatedPageAddonMessages.RoleConflict(page.Role.Trim(), page.RoleName.Trim()));
		}
		return unit;
	}

	private static bool IsRole(RoleRow unit) => RoleTypes.Contains(unit.Type);

	private static bool HasName(RoleRow unit, string name) =>
		string.Equals(unit.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);

	private IReadOnlyList<RoleRow> ReadUnits(IEnumerable<string> ids, IEnumerable<string> names) {
		List<SelectQueryHelper.SelectQueryFilterDefinition> filters = [
			.. ids.Distinct(StringComparer.OrdinalIgnoreCase).Select(id =>
				new SelectQueryHelper.SelectQueryFilterDefinition("Id", id, SelectQueryHelper.GuidDataValueType)),
			.. names.Distinct(StringComparer.Ordinal).Select(name =>
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", name, SelectQueryHelper.TextDataValueType))
		];
		RoleResponse response = SelectQueryHelper.ExecuteSelectQuery<RoleResponse>(applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQueryMatchingAny(AdminUnitSchema,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysAdminUnitTypeValue", "Type"),
					new SelectQueryHelper.SelectQueryColumnDefinition("ConnectionType", "ConnectionType")
				], filters));
		return response.Rows ?? [];
	}

	private sealed class RoleResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<RoleRow> Rows { get; init; }
	}

	private sealed class RoleRow {
		[JsonPropertyName("Id")]
		public Guid Id { get; init; }

		[JsonPropertyName("Name")]
		public string Name { get; init; }

		[JsonPropertyName("Type")]
		public int Type { get; init; }

		[JsonPropertyName("ConnectionType")]
		public int? ConnectionType { get; init; }
	}
}
