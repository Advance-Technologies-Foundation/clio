using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Common.ObjectRights;

namespace Clio.Command.ObjectRights;

/// <summary>The words about roles that no package carries: which they are and what to do about each kind.</summary>
internal static class UnboundRoleText {

	private static readonly JsonSerializerOptions RowOptions = new() {
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>Names the roles and the next step for them.</summary>
	/// <param name="roles">The roles, a parent before its children; at least one.</param>
	/// <param name="packageName">The package the rights go to.</param>
	/// <param name="afterwards">The sentence that says what to run once the roles are bound.</param>
	/// <returns>The text, without a line break.</returns>
	internal static string Describe(IReadOnlyList<UnboundRole> roles, string packageName, string afterwards) {
		List<string> sentences = [
			"Creatio binds a row only when a package carries the role it names, and no package carries: "
				+ string.Join("; ", roles.Select(Label)) + "."
		];
		UnboundRole[] functional = Of(roles, AdminUnitKind.Functional);
		if (functional.Length > 0) {
			sentences.Add($"Bind the functional role(s) first: create-data-binding-db with package-name={packageName}, "
				+ $"schema-name={UnboundRoleFinder.AdminUnitSchema} and rows={Rows(functional)}. Name every one of these "
				+ "columns: only named columns ship, and without type and parent the role arrives wrong. A row is matched by "
				+ "Name before Id and users are in the same table, so run it with resolve-only first and go on only when "
				+ "each row answers bind-existing with the id sent.");
		}
		UnboundRole[] organizational = Of(roles, AdminUnitKind.Organizational);
		if (organizational.Length > 0) {
			sentences.Add($"Do not rely on a package for the organizational role(s) {Names(organizational)}: an install adds "
				+ "a role before it sets its parent, and the target's database can refuse an organizational role without "
				+ "one. For rights that must travel, give them to a functional role and remove this row; otherwise set this "
				+ "object's rights on the other site by hand.");
		}
		UnboundRole[] users = Of(roles, AdminUnitKind.User);
		if (users.Length > 0) {
			sentences.Add($"Never bind the user(s) {Names(users)}: give the rights to a functional role instead and remove "
				+ "this row.");
		}
		sentences.Add(functional.Length == roles.Count
			? afterwards
			: "Until no such row is left, repeating the call does not bind the rows.");
		return string.Join(" ", sentences);
	}

	private static UnboundRole[] Of(IReadOnlyList<UnboundRole> roles, AdminUnitKind kind) =>
		roles.Where(role => role.Kind == kind).ToArray();

	private static string Label(UnboundRole role) =>
		$"'{ObjectRightsSupport.Display(role.Name)}' ({role.Id}, {KindName(role)}, type {role.Type})";

	private static string KindName(UnboundRole role) => role.Kind switch {
		AdminUnitKind.Functional => "functional role",
		AdminUnitKind.Organizational => "organizational role",
		_ => "user"
	};

	private static string Names(IEnumerable<UnboundRole> roles) =>
		string.Join(", ", roles.Select(role => $"'{ObjectRightsSupport.Display(role.Name)}'"));

	private static string Rows(IEnumerable<UnboundRole> roles) => new JsonArray(roles.Select(role => (JsonNode)new JsonObject {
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
