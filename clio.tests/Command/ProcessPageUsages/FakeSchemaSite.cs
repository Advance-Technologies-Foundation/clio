using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Common;

namespace Clio.Tests.Command.ProcessPageUsages;

/// <summary>An in-memory site behind <see cref="IDataServiceRowReader"/>: pages, orders and filters as DataService does.</summary>
internal sealed class FakeSchemaSite : IDataServiceRowReader {

	internal const string Processes = "ProcessSchemaManager";
	internal const string Cases = "DcmSchemaManager";
	internal const string Pages = "ClientUnitSchemaManager";
	internal const string Objects = "EntitySchemaManager";

	private readonly List<Dictionary<string, string>> _schemas = [];
	private readonly List<Dictionary<string, string>> _properties = [];
	private int _nextId = 1;
	private readonly Dictionary<string, List<Dictionary<string, string>>> _versions = new() {
		["VwProcessLib"] = [], ["VwSysDcmLib"] = []
	};

	/// <summary>Entities whose reads fail.</summary>
	internal HashSet<string> Refused { get; } = [];

	/// <summary>Called before each page of metadata, with its offset.</summary>
	internal Action<int> OnMetadataPage { get; set; } = _ => { };

	/// <summary>Called before each read of the schema list.</summary>
	internal Action OnListing { get; set; } = () => { };

	/// <summary>The deadline each read got.</summary>
	internal List<(string Entity, RequestDeadline Deadline)> Deadlines { get; } = [];

	/// <summary>Names of the schemas whose metadata was read, in order.</summary>
	internal List<string> MetadataRead { get; } = [];

	/// <summary>Schemas the listing has and the scan does not return.</summary>
	internal HashSet<string> HiddenFromScan { get; } = [];

	/// <summary>Adds a schema; ids grow in the order of the calls, so that is the scan order.</summary>
	internal Guid Add(string manager, string name, string metadata = "{}", string package = "Custom",
		string maintainer = "Customer", bool? active = true, int version = 0, Guid? uId = null, string pageType = null,
		bool enabled = true) {
		Guid schemaUId = uId ?? Guid.NewGuid();
		_schemas.Add(new Dictionary<string, string> {
			["Id"] = IdOf(_nextId++).ToString(), ["UId"] = schemaUId.ToString(), ["Name"] = name,
			["Caption"] = $"{name} caption", ["SysPackage.Name"] = package, ["SysPackage.Maintainer"] = maintainer,
			["SysPackage.InstallType"] = "0", ["ManagerName"] = manager, ["MetaData"] = metadata
		});
		string view = manager == Processes ? "VwProcessLib" : manager == Cases ? "VwSysDcmLib" : null;
		if (view is not null && active is not null) {
			_versions[view].Add(new Dictionary<string, string> {
				["UId"] = schemaUId.ToString(), ["Version"] = version.ToString(),
				["IsActiveVersion"] = active.Value ? "true" : "false",
				[manager == Processes ? "Enabled" : "IsActive"] = enabled ? "true" : "false"
			});
		}
		if (pageType is not null) {
			_properties.Add(new Dictionary<string, string> {
				["SysSchema.UId"] = schemaUId.ToString(), ["Name"] = "SchemaType", ["Value"] = pageType
			});
		}
		return schemaUId;
	}

	internal void Remove(string name) => _schemas.RemoveAll(schema => schema["Name"] == name);

	/// <summary>Adds a process that sorts before every other schema.</summary>
	internal void AddFirst(string name, string metadata) {
		Add(Processes, name, metadata);
		_schemas[^1]["Id"] = "00000000-0000-0000-0000-000000000000";
	}

	internal void HideInstallType() => _schemas.ForEach(schema => schema["SysPackage.InstallType"] = null);

	internal static Guid IdOf(int index) => Guid.Parse($"00000000-0000-0000-0000-{index:x12}");

	public IReadOnlyList<JsonObject> Select(string rootSchemaName, IReadOnlyList<string> columns,
		IReadOnlyDictionary<string, string> equalFilters, int rowCount = -1, int rowsOffset = 0, string orderColumn = null,
		RowReadOptions options = null) {
		Refuse(rootSchemaName);
		bool isScan = columns.Contains("MetaData");
		Deadlines.Add((isScan ? "MetaData" : rootSchemaName, options?.Deadline));
		if (isScan) {
			OnMetadataPage(rowsOffset);
		} else {
			OnListing();
		}
		List<Dictionary<string, string>> rows = [.. Table(rootSchemaName)
			.Where(row => equalFilters.All(filter => row[filter.Key] == filter.Value))
			.Where(row => !isScan || !HiddenFromScan.Contains(row["Name"]))
			.OrderBy(row => row.GetValueOrDefault(orderColumn ?? string.Empty), StringComparer.Ordinal)
			.Skip(rowsOffset).Take(rowCount < 0 ? int.MaxValue : rowCount)];
		if (isScan) {
			MetadataRead.AddRange(rows.Select(row => row["Name"]));
		}
		return Project(rows, columns);
	}

	public IReadOnlyList<JsonObject> Query(JsonObject query, string rootSchemaName, RequestDeadline deadline = null) {
		bool isScan = query["columns"]!["items"]!.AsObject().ContainsKey(DataServiceRow.ColumnAlias("MetaData"));
		Deadlines.Add((isScan ? "MetaData" : rootSchemaName, deadline));
		Refuse(rootSchemaName);
		if (isScan) {
			OnMetadataPage(0);
		}
		JsonObject filters = query["filters"]!["items"]!.AsObject();
		IEnumerable<Dictionary<string, string>> rows = Table(rootSchemaName);
		foreach ((_, JsonNode filter) in filters) {
			string column = filter!["leftExpression"]!["columnPath"]!.ToString();
			HashSet<string> values = new((filter["rightExpressions"] as JsonArray ?? [filter["rightExpression"]!.DeepClone()])
				.Select(expression => expression!["parameter"]!["value"]!.ToString()), StringComparer.OrdinalIgnoreCase);
			rows = rows.Where(row => values.Contains(row[column]));
		}
		List<string> columns = [.. query["columns"]!["items"]!.AsObject()
			.Select(item => item.Value!["expression"]!["columnPath"]!.ToString())];
		List<Dictionary<string, string>> found = [.. rows.Where(row => !isScan || !HiddenFromScan.Contains(row["Name"]))];
		if (isScan) {
			MetadataRead.AddRange(found.Select(row => row["Name"]));
		}
		return Project(found, columns);
	}

	private void Refuse(string entity) {
		if (Refused.Contains(entity)) {
			throw new InvalidOperationException($"The platform refused to read {entity}.");
		}
	}

	private List<Dictionary<string, string>> Table(string entity) => entity switch {
		"SysSchema" => _schemas,
		"SysSchemaProperty" => _properties,
		_ => _versions[entity]
	};

	private static List<JsonObject> Project(List<Dictionary<string, string>> rows, IReadOnlyList<string> columns) => [
		.. rows.Select(row => new JsonObject(columns.Select(column =>
			KeyValuePair.Create(DataServiceRow.ColumnAlias(column), (JsonNode)row[column]))))
	];
}
