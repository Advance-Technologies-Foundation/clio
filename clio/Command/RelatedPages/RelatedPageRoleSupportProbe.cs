using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;

namespace Clio.Command.RelatedPages;

/// <summary>Finds out whether an environment chooses the page of a record by any role of the user.</summary>
internal interface IRelatedPageRoleSupportProbe {
	/// <summary>
	/// Reads the environment and explains why pages by role do not work there. A toggle that is on only for one user or
	/// one role does not count: it has to be on for the whole audience of the role, and not turned off for the role itself.
	/// </summary>
	/// <param name="employeeRoles">Names of the requested custom roles of employees, by UId.</param>
	/// <param name="externalRoles">Names of the requested custom roles of external users, by UId.</param>
	/// <returns>The reason, or <c>null</c> when the environment supports pages by role.</returns>
	/// <exception cref="InvalidOperationException">The environment could not be read.</exception>
	string FindUnsupportedReason(IReadOnlyDictionary<Guid, string> employeeRoles, IReadOnlyDictionary<Guid, string> externalRoles);
}

/// <inheritdoc cref="IRelatedPageRoleSupportProbe" />
internal sealed class RelatedPageRoleSupportProbe(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder)
	: IRelatedPageRoleSupportProbe {

	internal const string FeatureCode = "RelatedPagesByUserRole";

	// The server class that reads the roles of the user. The feature row proves nothing about the version: set-feature
	// creates a row for any code, also on a version that never reads it.
	internal const string RuntimeSchemaName = "RelatedPagesUserRoles";

	private const string SourceCodeManager = "SourceCodeSchemaManager";
	private const string DatabaseSource = "DbFeatureProvider";

	/// <inheritdoc />
	public string FindUnsupportedReason(
		IReadOnlyDictionary<Guid, string> employeeRoles, IReadOnlyDictionary<Guid, string> externalRoles) {
		try {
			if (!HasRuntime()) {
				return "this Creatio version does not choose pages by user role";
			}
			string[] disabledFor = FindDisabledRoles(employeeRoles, externalRoles).ToArray();
			return disabledFor.Length == 0
				? null
				: $"the feature '{FeatureCode}' is off for {string.Join(" and ", disabledFor.Select(name => $"'{RelatedPageAddonMessages.Echo(name)}'"))}; "
					+ "it has to be on for the whole audience, not only for one user or role, and not off for the role itself";
		} catch (Exception exception) {
			throw new InvalidOperationException(
				$"Could not check whether the environment supports pages by user role, so nothing was written: {exception.Message}",
				exception);
		}
	}

	private bool HasRuntime() =>
		Read<SchemaRow>("SysSchema", ["Name"], ("Name", RuntimeSchemaName), ("ManagerName", SourceCodeManager)).Count > 0;

	private IEnumerable<string> FindDisabledRoles(
		IReadOnlyDictionary<Guid, string> employeeRoles, IReadOnlyDictionary<Guid, string> externalRoles) {
		FeatureRow feature = Read<FeatureRow>("AppFeature", ["Source", "State", "StateForCurrentUser"], ("Code", FeatureCode))
			.FirstOrDefault();
		// A state from the site configuration has no rows per role: it is the same for everybody, so there the state for
		// the current user is the state for all.
		bool isStoredPerRole = feature is null || feature.Source == DatabaseSource;
		List<StateRow> states = isStoredPerRole
			? Read<StateRow>("AdminUnitFeatureState", ["FeatureState", "SysAdminUnit.Id"], ("Feature.Code", FeatureCode))
			: [];
		bool defaultState = isStoredPerRole
			? feature?.State == true
			: feature.State || feature.StateForCurrentUser;
		if (employeeRoles.Count > 0 && !IsOn(states, SysAdminUnitIds.AllEmployees, defaultState)) {
			yield return SysAdminUnitIds.AllEmployeesName;
		}
		if (externalRoles.Count > 0 && !IsOn(states, SysAdminUnitIds.AllPortalUsers, defaultState)) {
			yield return SysAdminUnitIds.AllPortalUsersName;
		}
		// A state of the role itself wins over the default, and in the top-down mode of the platform over the audience too.
		foreach ((Guid roleId, string name) in employeeRoles.Concat(externalRoles)) {
			if (!IsOn(states, roleId, true)) {
				yield return name;
			}
		}
	}

	private static bool IsOn(List<StateRow> states, Guid roleId, bool defaultState) {
		StateRow[] own = states.Where(state => state.AdminUnitId == roleId).ToArray();
		return own.Length == 0 ? defaultState : own.Any(state => state.State > 0);
	}

	private List<TRow> Read<TRow>(string schemaName, string[] columns, params (string Column, string Value)[] filters) =>
		SelectQueryHelper.ExecuteSelectQuery<RowsResponse<TRow>>(applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(schemaName,
				columns.Select(column => new SelectQueryHelper.SelectQueryColumnDefinition(
					column, column.Replace(".", string.Empty, StringComparison.Ordinal))).ToArray(),
				filters.Select(filter => new SelectQueryHelper.SelectQueryFilterDefinition(
					filter.Column, filter.Value, SelectQueryHelper.TextDataValueType)).ToArray())).Rows ?? [];

	private sealed class RowsResponse<TRow> : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<TRow> Rows { get; init; }
	}

	private sealed class SchemaRow {
		[JsonPropertyName("Name")]
		public string Name { get; init; }
	}

	private sealed class FeatureRow {
		[JsonPropertyName("Source")]
		public string Source { get; init; }

		[JsonPropertyName("State")]
		public bool State { get; init; }

		[JsonPropertyName("StateForCurrentUser")]
		public bool StateForCurrentUser { get; init; }
	}

	private sealed class StateRow {
		[JsonPropertyName("FeatureState")]
		public int State { get; init; }

		[JsonPropertyName("SysAdminUnitId")]
		public Guid AdminUnitId { get; init; }
	}
}
