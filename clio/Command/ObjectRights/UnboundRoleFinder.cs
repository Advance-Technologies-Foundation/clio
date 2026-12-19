using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Common.ObjectRights;
using Clio.Package;

namespace Clio.Command.ObjectRights;

/// <summary>What a <c>SysAdminUnit</c> row is, as far as shipping it in a package goes.</summary>
public enum AdminUnitKind {
	/// <summary>A functional role (type 6): a package can carry it.</summary>
	Functional,
	/// <summary>An organization, division, team or manager role (types 0 to 3).</summary>
	Organizational,
	/// <summary>A user (types 4, 5 and 7), which is never shipped.</summary>
	User
}

/// <summary>A role or user that rights rows name and that no package of the site carries.</summary>
/// <param name="Id">The <c>SysAdminUnit</c> id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its <c>SysAdminUnitTypeValue</c>.</param>
/// <param name="ParentId">Its parent role; empty when it has none.</param>
/// <param name="ConnectionType">0 for internal users, 1 for external ones.</param>
/// <param name="Active">Whether it is active.</param>
/// <param name="ParentOnly">No rights row names it: it is the parent of a role that one names.</param>
public sealed record UnboundRole(Guid Id, string Name, int Type, Guid ParentId, int ConnectionType, bool Active,
	bool ParentOnly = false) {

	/// <summary>What the row is, by its type.</summary>
	public AdminUnitKind Kind => Type switch {
		6 => AdminUnitKind.Functional,
		0 or 1 or 2 or 3 => AdminUnitKind.Organizational,
		_ => AdminUnitKind.User
	};
}

/// <summary>The outcome of looking for roles that no package carries.</summary>
/// <param name="Roles">The roles no package carries, a parent before its children; empty when there is none. With an
/// <paramref name="Error"/>, the ones established before it.</param>
/// <param name="Error">Why the check did not finish; <see langword="null"/> when <paramref name="Roles"/> is the whole
/// answer.</param>
public sealed record UnboundRolesResult(IReadOnlyList<UnboundRole> Roles, string Error = null);

/// <summary>
/// Finds which of the roles that rights rows name are in no package of the site. Creatio refuses to save a binding
/// whose row refers to a record that no package carries ("Data is not bound for connected object"), so such a role
/// keeps the rights out of the package until it is bound itself.
/// </summary>
public interface IUnboundRoleFinder {

	/// <summary>
	/// Reads the <c>SysAdminUnit</c> bindings of every package and answers the units among <paramref name="unitIds"/>
	/// that none of them holds, and the functional parents of those in the same position. Reads only; never throws for
	/// a service failure.
	/// </summary>
	/// <param name="unitIds">The <c>SysAdminUnit</c> ids the rights rows name.</param>
	/// <param name="requestOptions">Timeout and deadline of the reads; <see langword="null"/> for no limit.</param>
	/// <returns>The unbound roles, or why they could not be read.</returns>
	UnboundRolesResult Find(IEnumerable<Guid> unitIds, CreatioRequestOptions requestOptions);
}

/// <inheritdoc />
internal sealed class UnboundRoleFinder(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPackageDataBindingWriter bindingWriter) : IUnboundRoleFinder {

	internal const string AdminUnitSchema = "SysAdminUnit";

	/// <summary>
	/// The limit of a check made before a write that has no call budget of its own: one attempt, 20 s in all. The
	/// check reads the role bindings one by one, and a call that runs past an MCP client's wait is retried by it.
	/// </summary>
	/// <returns>New options each time, so the deadline starts with the check.</returns>
	internal static CreatioRequestOptions BeforeWriteCheckOptions() => new() {
		MaxAttempts = 1, Deadline = new RequestDeadline(TimeSpan.FromSeconds(20))
	};

	// The roles every site has and the base package carries: asking about them would cost reads for nothing.
	private static readonly HashSet<Guid> SeededRoles = [
		SysAdminUnitIds.AllEmployees, SysAdminUnitIds.AllPortalUsers, SysAdminUnitIds.SystemAdministrators
	];

	/// <inheritdoc />
	public UnboundRolesResult Find(IEnumerable<Guid> unitIds, CreatioRequestOptions requestOptions) {
		HashSet<Guid> asked = [.. SeededRoles, Guid.Empty];
		Guid[] pending = unitIds.Where(asked.Add).ToArray();
		if (pending.Length == 0) {
			return new UnboundRolesResult([]);
		}
		List<UnboundRole> unbound = [];
		string unread = null;
		try {
			Queue<RoleBindingRow> bindings = new(ReadBindings(requestOptions));
			HashSet<Guid> carried = [];
			bool parents = false;
			while (pending.Length > 0) {
				Guid[] missing = FindMissing(pending, carried, bindings, requestOptions);
				if (missing.Length == 0) {
					break;
				}
				IReadOnlyList<UnboundRole> units = ReadUnits(missing, requestOptions);
				// A unit the site does not return is reported next to the ones it does.
				if (missing.Except(units.Select(unit => unit.Id)).ToArray() is { Length: > 0 } absent) {
					unread = Join(unread, $"not read from {AdminUnitSchema}: {string.Join(", ", absent)}");
				}
				unbound.AddRange(parents ? units.Select(unit => unit with { ParentOnly = true }) : units);
				parents = true;
				pending = units.Where(unit => unit.Kind == AdminUnitKind.Functional)
					.Select(unit => unit.ParentId).Where(asked.Add).ToArray();
			}
			return new UnboundRolesResult(ParentsFirst(unbound), unread);
		} catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			return new UnboundRolesResult(ParentsFirst(unbound), Join(unread, ObjectRightsSupport.DisplayFailure(ex)));
		}
	}

	private static string Join(string earlier, string later) => earlier is null ? later : $"{earlier}; {later}";

	// Binding a role needs its parent in a package too, so a parent goes before the roles below it. Ancestors are
	// counted among the unbound roles only; a cycle in the data ends at the count of the list.
	private static IReadOnlyList<UnboundRole> ParentsFirst(IReadOnlyList<UnboundRole> roles) {
		Dictionary<Guid, UnboundRole> byId = roles.ToDictionary(role => role.Id);
		int Depth(UnboundRole role) {
			int depth = 0;
			while (depth < roles.Count && byId.TryGetValue(role.ParentId, out role)) {
				depth++;
			}
			return depth;
		}
		return roles.OrderBy(Depth).ToArray();
	}

	// Reads the bindings one by one until every id is found: each costs a request.
	private Guid[] FindMissing(Guid[] ids, HashSet<Guid> carried, Queue<RoleBindingRow> bindings,
		CreatioRequestOptions requestOptions) {
		while (ids.Any(id => !carried.Contains(id)) && bindings.TryDequeue(out RoleBindingRow binding)) {
			carried.UnionWith(ObjectRightsPackageBinder
				.ReadBoundRows(bindingWriter, binding.UId, binding.Name, binding.PackageName, requestOptions)
				.Select(row => ObjectRightsPackageBinder.ReadGuid(row, "Id")));
		}
		return ids.Where(id => !carried.Contains(id)).ToArray();
	}

	// Editable packages first: a role made on this site is most likely there.
	private IEnumerable<RoleBindingRow> ReadBindings(CreatioRequestOptions requestOptions) {
		RoleBindingResponse response = SelectQueryHelper.ExecuteSelectQuery<RoleBindingResponse>(applicationClient,
			serviceUrlBuilder, SelectQueryHelper.BuildSelectQuery("SysPackageSchemaData",
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", "PackageName"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.InstallType", "PackageInstallType",
						OrderDirection: 1, OrderPosition: 0)
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("SysSchema.Name", AdminUnitSchema,
						SelectQueryHelper.TextDataValueType)
				]), requestOptions);
		return (response.Rows ?? []).Where(row => row.UId != Guid.Empty);
	}

	private IReadOnlyList<UnboundRole> ReadUnits(Guid[] ids, CreatioRequestOptions requestOptions) {
		AdminUnitResponse response = SelectQueryHelper.ExecuteSelectQuery<AdminUnitResponse>(applicationClient,
			serviceUrlBuilder, SelectQueryHelper.BuildSelectQueryWithInFilter(AdminUnitSchema,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysAdminUnitTypeValue", "Type"),
					new SelectQueryHelper.SelectQueryColumnDefinition("ParentRole.Id", "ParentId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("ConnectionType", "ConnectionType"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Active", "Active")
				],
				"Id", ids.Select(id => id.ToString()).ToArray(), SelectQueryHelper.GuidDataValueType), requestOptions);
		return (response.Rows ?? [])
			.Select(row => new UnboundRole(row.Id, row.Name, row.Type,
				Guid.TryParse(row.ParentId, out Guid parent) ? parent : Guid.Empty, row.ConnectionType ?? 0,
				row.Active ?? true))
			.ToArray();
	}

	private sealed class RoleBindingResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<RoleBindingRow> Rows { get; init; }
	}

	private sealed class RoleBindingRow {
		[JsonPropertyName("UId")]
		public Guid UId { get; init; }

		[JsonPropertyName("Name")]
		public string Name { get; init; }

		[JsonPropertyName("PackageName")]
		public string PackageName { get; init; }
	}

	private sealed class AdminUnitResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<AdminUnitRow> Rows { get; init; }
	}

	private sealed class AdminUnitRow {
		[JsonPropertyName("Id")]
		public Guid Id { get; init; }

		[JsonPropertyName("Name")]
		public string Name { get; init; }

		[JsonPropertyName("Type")]
		public int Type { get; init; }

		[JsonPropertyName("ParentId")]
		public string ParentId { get; init; }

		[JsonPropertyName("ConnectionType")]
		public int? ConnectionType { get; init; }

		[JsonPropertyName("Active")]
		public bool? Active { get; init; }
	}
}
