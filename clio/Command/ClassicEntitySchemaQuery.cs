namespace Clio.Command;

using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Clio.Package;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Shared DataService/ESQ building blocks for the Classic-&gt;Freedom flow's entity resolution, single-sourced so
/// <see cref="ListEntityClientSchemasCommand"/> and <see cref="ClassicSectionSchemaResolver"/> cannot drift on the
/// base-row selection rule or a filter's <c>dataValueType</c> and end up resolving a different entity UId.
/// Column-set-specific selects (sections, edit pages, per-UId name lookups) stay local to each caller; only the
/// generic DSL, the entity select, the row-based <c>ResolveEntityUId</c>, and <c>Select</c> live here.
/// </summary>
internal static class ClassicEntitySchemaQuery {

	/// <summary>Row cap for the entity-name lookup; reaching it signals an ambiguous/over-broad result.</summary>
	internal const int EntityRowCount = 50;

	/// <summary>The all-zero GUID sentinel returned by DataService for an unset UId reference.</summary>
	internal const string EmptyGuid = "00000000-0000-0000-0000-000000000000";

	/// <summary>Row cap for the section (SysModuleEntity) lookup; reaching it signals a truncated result.</summary>
	internal const int SectionRowCount = 100;

	/// <summary>
	/// Maximum values in a single <see cref="InFilter"/> list. Every value costs one query parameter, and MSSql caps a
	/// statement at 2100 of them — so a value set that is page-driven rather than capped (ENG-94402) must be chunked or
	/// the whole query throws. Kept well under the ceiling to leave room for the surrounding filters.
	/// </summary>
	internal const int InFilterChunkSize = 400;

	// ESQ payload key, single-sourced so the DSL below cannot drift on the key name.
	private const string ExpressionTypeKey = "expressionType";

	/// <summary>Runs a SelectQuery and returns its rows, keyed off the shared failure detector.</summary>
	internal static JArray Select(IApplicationClient client, IServiceUrlBuilder urlBuilder, JObject query) {
		string url = urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select);
		string json = client.ExecutePostRequest(url, query.ToString(Formatting.None));
		return DataServiceSelectResponse.ReadRows(json);
	}

	/// <summary>Selects the entity's <c>SysSchema</c> rows (UId + ExtendParent) by name and manager.</summary>
	internal static JObject BuildSelectEntity(string entityName) => Query("SysSchema",
		new JObject { ["UId"] = Column("UId"), [ExtendParentColumn] = Column(ExtendParentColumn) },
		Group(("byName", Eq("Name", entityName, 1)), ("byManager", Eq("ManagerName", "EntitySchemaManager", 1))),
		EntityRowCount);

	/// <summary>
	/// Selects <c>UId</c> -&gt; <c>Name</c> for the given schema UIds. Shared by every caller that resolves a UId
	/// reference (a section module, a detail's edit card) back to a schema name, so the column set and the
	/// <c>In</c>-filter <c>dataValueType</c> cannot drift between them.
	/// </summary>
	internal static JObject BuildSelectSchemaNamesByUId(IReadOnlyCollection<string> uIds) => Query("SysSchema",
		new JObject { ["UId"] = Column("UId"), ["Name"] = Column("Name") },
		Group(("byUId", InFilter("UId", uIds, 0))),
		uIds.Count);

	/// <summary>The <c>SysSchema</c> column that is <c>false</c> on a schema's base row and <c>true</c> on a replacing one.</summary>
	internal const string ExtendParentColumn = "ExtendParent";

	/// <summary>
	/// The one rule for the base row among a schema name's <c>SysSchema</c> rows: the row whose
	/// <see cref="ExtendParentColumn"/> is <c>false</c>. A missing or null value never counts as the base.
	/// </summary>
	/// <param name="rows">The rows, each selecting <see cref="ExtendParentColumn"/>.</param>
	/// <returns>The base row, or <c>null</c> when no row is marked as the base.</returns>
	internal static JToken FindBaseRow(IEnumerable<JToken> rows) =>
		rows.FirstOrDefault(row => row[ExtendParentColumn]?.Value<bool?>() == false);

	/// <summary>
	/// Picks the base row (<c>ExtendParent == false</c>) UId from entity SysSchema rows. The base row — not a
	/// replacing layer — is the stable migration unit; refusing to guess when it is absent avoids resolving the
	/// wrong physical schema.
	/// </summary>
	internal static (string uId, string error) ResolveEntityUId(string entityName, JArray rows) {
		if (rows.Count == 0) {
			return (null, $"Entity '{entityName}' not found (ManagerName='EntitySchemaManager')");
		}
		JToken baseRow = FindBaseRow(rows);
		if (baseRow is null) {
			return (null,
				$"Entity '{entityName}' metadata did not include a base row (ExtendParent=false); " +
				"cannot safely resolve the entity's schema.");
		}
		string uId = baseRow["UId"]?.ToString();
		return string.IsNullOrWhiteSpace(uId)
			? (null, $"Entity '{entityName}' base schema metadata is missing UId")
			: (uId, null);
	}

	/// <summary>Resolves the entity UId in one call: runs <see cref="BuildSelectEntity"/> then the row pick.</summary>
	internal static (string uId, string error) ResolveEntityUId(
		IApplicationClient client, IServiceUrlBuilder urlBuilder, string entityName) =>
		ResolveEntityUId(entityName, Select(client, urlBuilder, BuildSelectEntity(entityName)));

	// ---- ESQ DSL ----
	internal static JObject Column(string path) =>
		new() { ["expression"] = new JObject { [ExpressionTypeKey] = 0, ["columnPath"] = path } };

	/// <summary>
	/// A selected column that also ORDERS the result ascending by itself. Needed whenever a row cap can cut
	/// off the row the caller actually wants: a <c>SelectQuery</c> applies <c>rowCount</c> to an unordered
	/// result, so the wanted row is kept only by luck of the DB's ordering. Sorting a boolean ascending puts
	/// <see langword="false"/> first, which is how the base <c>SysSchema</c> row (<c>ExtendParent = false</c>)
	/// is made to survive any cap — verified against a stand where 4 of 6 common objects have 8 schema layers
	/// and lost their base row to a 4-row window.
	/// </summary>
	/// <param name="path">The column path to select and order by.</param>
	internal static JObject ColumnOrderedAsc(string path) =>
		new() {
			["expression"] = new JObject { [ExpressionTypeKey] = 0, ["columnPath"] = path },
			["orderDirection"] = 1, ["orderPosition"] = 0
		};

	internal static JObject Eq(string columnPath, string value, int dataValueType) => new() {
		["filterType"] = 1, ["comparisonType"] = 3, ["isEnabled"] = true,
		["leftExpression"] = new JObject { [ExpressionTypeKey] = 0, ["columnPath"] = columnPath },
		["rightExpression"] = new JObject {
			[ExpressionTypeKey] = 2,
			["parameter"] = new JObject { ["dataValueType"] = dataValueType, ["value"] = value }
		}
	};

	internal static JObject Group(params (string key, JObject filter)[] items) {
		var jitems = new JObject();
		foreach ((string key, JObject filter) in items) {
			jitems[key] = filter;
		}
		return new JObject {
			["filterType"] = 6, ["logicalOperation"] = 0, ["isEnabled"] = true, ["items"] = jitems
		};
	}

	internal static JObject Query(string root, JObject columns, JObject filters, int rowCount) => new() {
		["rootSchemaName"] = root, ["operationType"] = 0,
		["columns"] = new JObject { ["items"] = columns }, ["filters"] = filters, ["rowCount"] = rowCount
	};

	/// <summary>Selects <c>Id</c> and the given columns of the records with the given ids.</summary>
	/// <param name="root">The entity to select from.</param>
	/// <param name="columns">The alias and the path of each further column.</param>
	/// <param name="ids">The record ids.</param>
	internal static JObject QueryByIds(string root, IEnumerable<(string Alias, string Path)> columns,
		IReadOnlyCollection<string> ids) {
		JObject selected = new() { ["Id"] = Column("Id") };
		foreach ((string alias, string path) in columns) {
			selected[alias] = Column(path);
		}
		return Query(root, selected, Group(("ids", InFilter("Id", ids, SelectQueryHelper.GuidDataValueType))), ids.Count);
	}

	/// <summary>An <c>In</c> filter (filterType 4) over <paramref name="columnPath"/> against many values.</summary>
	internal static JObject InFilter(string columnPath, IEnumerable<string> values, int dataValueType) {
		var expressions = new JArray();
		foreach (string value in values) {
			expressions.Add(new JObject {
				[ExpressionTypeKey] = 2,
				["parameter"] = new JObject { ["dataValueType"] = dataValueType, ["value"] = value }
			});
		}
		return new JObject {
			["filterType"] = 4,
			["comparisonType"] = 3,
			["isEnabled"] = true,
			["leftExpression"] = new JObject { [ExpressionTypeKey] = 0, ["columnPath"] = columnPath },
			["rightExpressions"] = expressions
		};
	}
}
