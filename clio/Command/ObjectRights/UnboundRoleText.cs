using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Common.ObjectRights;

namespace Clio.Command.ObjectRights;

/// <summary>What the rows that name a role give it, which decides the advice for a role that cannot be bound.</summary>
internal enum UnboundRoleSubject {
	/// <summary>Operation permission rows of an object (<c>set-object-rights</c>).</summary>
	ObjectRights,
	/// <summary>Role grants of a workplace (<c>place-section-in-workplace</c>).</summary>
	Workplace
}

/// <summary>The words about roles that no package carries: which they are and what to do about each kind.</summary>
internal static class UnboundRoleText {

	private static readonly JsonSerializerOptions RowOptions = new() {
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>
	/// The <c>SysAdminUnit</c> columns a role's row ships with. Only named columns ship, and without its type and parent
	/// the role arrives wrong.
	/// </summary>
	internal static readonly IReadOnlyList<string> BoundColumns =
		["Id", "Name", "SysAdminUnitTypeValue", "ParentRole", "ConnectionType", "Active"];

	/// <summary>Names the roles and the next step for them.</summary>
	/// <param name="roles">The roles, a parent before its children; at least one.</param>
	/// <param name="packageName">The package the rights go to.</param>
	/// <param name="afterwards">The sentence that says what to run once the roles are bound.</param>
	/// <param name="subject">What the rows give the roles.</param>
	/// <returns>The text, without a line break.</returns>
	internal static string Describe(IReadOnlyList<UnboundRole> roles, string packageName, string afterwards,
		UnboundRoleSubject subject = UnboundRoleSubject.ObjectRights) {
		List<string> sentences = [
			"Creatio binds a row only when a package carries the role it names, and no package carries: "
				+ string.Join("; ", roles.Select(Label)) + "."
		];
		UnboundRole[] blocked = roles.Where(role => role.Kind != AdminUnitKind.User && !role.ParentOnly
			&& ReachesOrganizational(role, roles)).ToArray();
		UnboundRole[] functional = roles.Where(role => role.Kind == AdminUnitKind.Functional
			&& !ReachesOrganizational(role, roles)).ToArray();
		if (functional.Length > 0) {
			sentences.Add($"Bind the functional role(s) first: create-data-binding-db with package-name={packageName}, "
				+ $"schema-name={UnboundRoleFinder.AdminUnitSchema} and rows={Rows(functional)} (on the command line "
				+ "--package, --schema and --rows). Name every one of these "
				+ "columns: only named columns ship, and without type and parent the role arrives wrong. A row is matched by "
				+ "Name before Id and users are in the same table, so run it with resolve-only first (an argument of the MCP "
				+ "tool) and go on only when each row answers bind-existing with the id sent and names no other "
				+ "candidate; on any other answer stop and ask the user.");
		}
		if (blocked.Length > 0) {
			sentences.Add($"Do not rely on a package for the role(s) {Names(blocked)}: each is an organizational role or is "
				+ "under one. An install adds a role before it sets its parent, and the target's database can refuse an "
				+ "organizational role without one. " + (subject == UnboundRoleSubject.Workplace
					? "For access that must travel, grant the workplace to a functional role instead; otherwise grant it "
						+ "on the other site by hand."
					: "For rights that must travel, give them to a functional role and remove this row; otherwise set "
						+ "this object's rights on the other site by hand."));
		}
		UnboundRole[] users = roles.Where(role => role.Kind == AdminUnitKind.User).ToArray();
		if (users.Length > 0) {
			sentences.Add($"Never bind the user(s) {Names(users)}: " + (subject == UnboundRoleSubject.Workplace
				? "grant the workplace to a functional role instead."
				: "give the rights to a functional role instead and remove this row."));
		}
		string untilUnbound = subject == UnboundRoleSubject.Workplace
			? "Until no such role is passed, the call is refused."
			: "Until no such row is left, repeating the call does not bind the rows.";
		sentences.Add(blocked.Length == 0 && users.Length == 0 ? afterwards : untilUnbound);
		return string.Join(" ", sentences);
	}

	// Whether the role, or one above it that no package carries, is organizational. The list bounds the walk.
	private static bool ReachesOrganizational(UnboundRole role, IReadOnlyList<UnboundRole> roles) {
		for (int step = 0; role is not null && step < roles.Count; step++) {
			if (role.Kind == AdminUnitKind.Organizational) {
				return true;
			}
			role = roles.FirstOrDefault(other => other.Id == role.ParentId);
		}
		return false;
	}

	private static string Label(UnboundRole role) =>
		$"'{ObjectRightsSupport.Display(role.Name)}' ({role.Id}, {KindName(role)}, type {role.Type})";

	private static string KindName(UnboundRole role) => role.Kind switch {
		AdminUnitKind.Functional => "functional role",
		AdminUnitKind.Organizational => "organizational role",
		_ => "user"
	};

	private static string Names(IEnumerable<UnboundRole> roles) =>
		string.Join(", ", roles.Select(role => $"'{ObjectRightsSupport.Display(role.Name)}'"));

	/// <summary>The <c>rows</c> argument of <c>create-data-binding-db</c> that binds these roles, every one of
	/// <see cref="BoundColumns"/> named.</summary>
	/// <param name="roles">The roles to bind.</param>
	/// <returns>A JSON array of <c>{"values": {...}}</c> rows.</returns>
	internal static string Rows(IEnumerable<UnboundRole> roles) => new JsonArray(roles.Select(role => (JsonNode)new JsonObject {
		["values"] = new JsonObject {
			["Id"] = role.Id.ToString(),
			["Name"] = role.Name,
			["SysAdminUnitTypeValue"] = role.Type,
			["ParentRole"] = role.ParentId == Guid.Empty ? null : role.ParentId.ToString(),
			["ConnectionType"] = role.ConnectionType,
			["Active"] = role.Active
		}
	}).ToArray()).ToJsonString(RowOptions);
}
