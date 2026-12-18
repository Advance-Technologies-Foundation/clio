using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>A navigation workplace (<c>SysWorkplace</c>) as read from the environment.</summary>
/// <param name="Id">Workplace identifier.</param>
/// <param name="Name">Workplace name in the current user's culture.</param>
/// <param name="Position">Order in the workplace switcher.</param>
/// <param name="ClientTypeId">The <c>SysApplicationClientType</c> the workplace belongs to.</param>
/// <param name="TypeId">The <c>SysWorkplaceType</c> lookup value; <see cref="Guid.Empty"/> when not set.</param>
/// <param name="LoaderId">The loader schema identifier; <see cref="Guid.Empty"/> when not set.</param>
public sealed record WorkplaceRecord(Guid Id, string Name, int Position, Guid ClientTypeId, Guid TypeId,
	Guid LoaderId);

/// <summary>A workplace type (<c>SysWorkplaceType</c>).</summary>
/// <param name="Id">Type identifier.</param>
/// <param name="Name">Type name in the current user's culture.</param>
/// <param name="Code">The culture-independent type code (0 General, 1 Portal, 3 Self-service).</param>
public sealed record WorkplaceTypeRecord(Guid Id, string Name, int? Code);

/// <summary>A section registration (<c>SysModule</c>).</summary>
/// <param name="Id">Section identifier.</param>
/// <param name="Code">Section code.</param>
public sealed record SectionModuleRecord(Guid Id, string Code);

/// <summary>
/// A row of a workplace junction table: <c>SysModuleInWorkplace</c> (<paramref name="TargetId"/> is the
/// <c>SysModule</c>) or <c>SysAdminUnitInWorkplace</c> (<paramref name="TargetId"/> is the <c>SysAdminUnit</c>).
/// </summary>
/// <param name="Id">Row identifier.</param>
/// <param name="WorkplaceId">The workplace the row belongs to.</param>
/// <param name="TargetId">The section or role the row links to the workplace.</param>
/// <param name="WorkplaceName">The workplace's name, read in the same query; null when not read.</param>
public sealed record WorkplaceJunctionRecord(Guid Id, Guid WorkplaceId, Guid TargetId, string WorkplaceName = null);

/// <summary>A role or user (<c>SysAdminUnit</c>).</summary>
/// <param name="Id">Identifier.</param>
/// <param name="Name">Name.</param>
public sealed record AdminUnitRecord(Guid Id, string Name);

/// <summary>A data binding (<c>SysPackageSchemaData</c>) and the package that ships it.</summary>
/// <param name="PackageName">Package name.</param>
/// <param name="BindingName">Binding name.</param>
/// <param name="Unverified">
/// The bound data could not be parsed, so whether the binding ships the row is unknown; read the binding to decide.
/// </param>
/// <summary>The data bindings a package ships for one entity schema, as a strict read.</summary>
/// <param name="Names">The names read, distinct.</param>
/// <param name="Incomplete">Why the list may miss a binding; null when it is complete.</param>
public sealed record BindingNameList(IReadOnlyList<string> Names, string Incomplete);

public sealed record PackageBindingRecord(string PackageName, string BindingName, bool Unverified = false);

/// <summary>
/// Read-only access to the navigation workplace tables (<c>SysWorkplace</c>, <c>SysModuleInWorkplace</c>,
/// <c>SysAdminUnitInWorkplace</c>) and the lookups they reference, for one environment.
/// </summary>
public interface IWorkplaceRepository {

	/// <summary>Finds the <c>SysApplicationClientType</c> whose name is <paramref name="name"/> (e.g. Web, Mobile).</summary>
	/// <returns>The client type id, or <see langword="null"/> when none matches.</returns>
	Guid? FindClientTypeId(string name);

	/// <summary>Reads every <c>SysWorkplaceType</c> row.</summary>
	IReadOnlyList<WorkplaceTypeRecord> FindWorkplaceTypes();

	/// <summary>Finds every <c>SysModule</c> with the given code. Codes are not unique.</summary>
	IReadOnlyList<SectionModuleRecord> FindSectionsByCode(string code);

	/// <summary>Finds every workplace with the given name and client type, oldest first. Names are not unique.</summary>
	IReadOnlyList<WorkplaceRecord> FindWorkplaces(string name, Guid clientTypeId);

	/// <summary>Reads one workplace by id.</summary>
	/// <returns>The workplace, or <see langword="null"/> when it does not exist.</returns>
	WorkplaceRecord GetWorkplace(Guid id);

	/// <summary>Reads every <c>SysModuleInWorkplace</c> row that places the section, in any workplace.</summary>
	IReadOnlyList<WorkplaceJunctionRecord> FindSectionPlacements(Guid sectionId);

	/// <summary>Reads every <c>SysAdminUnitInWorkplace</c> row of the workplace.</summary>
	IReadOnlyList<WorkplaceJunctionRecord> FindRoleGrants(Guid workplaceId);

	/// <summary>Finds every <c>SysAdminUnit</c> with the given name. Names are not unique.</summary>
	IReadOnlyList<AdminUnitRecord> FindAdminUnitsByName(string name);

	/// <summary>Reads one <c>SysAdminUnit</c> by id.</summary>
	/// <returns>The role or user, or <see langword="null"/> when it does not exist.</returns>
	AdminUnitRecord GetAdminUnit(Guid id);

	/// <summary>
	/// Lists the names of the data bindings (<c>SysPackageSchemaData</c>) the package ships for an entity schema.
	/// </summary>
	IReadOnlyList<string> FindBindingNames(Guid packageUId, string entitySchemaName);

	/// <summary>
	/// Lists the package's data bindings for an entity schema like <see cref="FindBindingNames"/>, but never drops
	/// a row: a row without a name, or a read that fills the row limit, makes the list incomplete
	/// (<see cref="BindingNameList.Incomplete"/>), for a caller that may only act on a complete list.
	/// </summary>
	BindingNameList ListBindingNames(Guid packageUId, string entitySchemaName);

	/// <summary>Lists the names of the packages that ship a data binding with the given name.</summary>
	IReadOnlyList<string> FindPackagesShippingBinding(string bindingName);

	/// <summary>
	/// Lists every data binding, in any package, that ships the row <paramref name="rowId"/> of an entity schema.
	/// One query reads the bound data of every binding of the schema, so the cost does not grow with the number of
	/// packages. A binding whose bound data cannot be parsed is listed with
	/// <see cref="PackageBindingRecord.Unverified"/> set, never dropped.
	/// </summary>
	IReadOnlyList<PackageBindingRecord> FindBindingsShippingRow(string entitySchemaName, Guid rowId);

	/// <summary>
	/// Like <see cref="FindBindingsShippingRow"/> for several rows at once, with the same single query: row id -> the
	/// bindings that ship it. A row no binding ships has no entry.
	/// </summary>
	/// <exception cref="InvalidOperationException">
	/// The read may have missed a binding: it filled its row limit, or a row came back without a package or binding
	/// name. A caller that refuses on a missing binding must not read such an answer as complete.
	/// </exception>
	IReadOnlyDictionary<Guid, IReadOnlyList<PackageBindingRecord>> FindBindingsShippingRows(string entitySchemaName,
		IReadOnlyCollection<Guid> rowIds);

	/// <summary>Reads every direct package dependency of the environment, as (package, package it depends on).</summary>
	/// <exception cref="InvalidOperationException">The read failed.</exception>
	IReadOnlyList<(string packageName, string dependsOnPackageName)> FindPackageDependencies();
}

/// <inheritdoc />
internal sealed class WorkplaceRepository(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: IWorkplaceRepository {

	private const string IdColumn = "Id";
	private const string PackageNameAlias = "PackageName";

	/// <summary>
	/// Platform-seeded client type ids, used when the name does not match because the profile culture translates
	/// <c>SysApplicationClientType.Name</c>.
	/// </summary>
	private static readonly Dictionary<string, Guid> WellKnownClientTypeIds = new(StringComparer.OrdinalIgnoreCase) {
		["Web"] = new Guid("195785B4-F55A-4E72-ACE3-6480B54C8FA5"),
		["Mobile"] = new Guid("BE8AB9EE-344E-4A56-8C97-41C84F22BD88")
	};

	/// <inheritdoc />
	public Guid? FindClientTypeId(string name) {
		List<Dictionary<string, JsonElement>> rows = Select("SysApplicationClientType", [Column(IdColumn), Column("Name")], []);
		Guid? byName = rows
			.Where(row => string.Equals(ReadString(row, "Name"), name, StringComparison.OrdinalIgnoreCase))
			.Select(row => (Guid?)ReadGuid(row, IdColumn))
			.FirstOrDefault();
		if (byName is not null || !WellKnownClientTypeIds.TryGetValue(name ?? string.Empty, out Guid wellKnown)) {
			return byName;
		}
		return rows.Any(row => ReadGuid(row, IdColumn) == wellKnown) ? wellKnown : null;
	}

	/// <inheritdoc />
	public IReadOnlyList<WorkplaceTypeRecord> FindWorkplaceTypes() {
		return Select("SysWorkplaceType", [Column(IdColumn), Column("Name"), Column("Code")], [])
			.Select(row => new WorkplaceTypeRecord(ReadGuid(row, IdColumn), ReadString(row, "Name"), ReadNullableInt(row, "Code")))
			.ToArray();
	}

	/// <inheritdoc />
	public IReadOnlyList<SectionModuleRecord> FindSectionsByCode(string code) {
		return Select("SysModule", [Column(IdColumn), Column("Code")],
				[TextFilter("Code", code)])
			.Select(row => new SectionModuleRecord(ReadGuid(row, IdColumn), ReadString(row, "Code")))
			.ToArray();
	}

	/// <inheritdoc />
	public IReadOnlyList<WorkplaceRecord> FindWorkplaces(string name, Guid clientTypeId) {
		return Select("SysWorkplace", WorkplaceColumns(),
				[TextFilter("Name", name), GuidFilter("SysApplicationClientType.Id", clientTypeId)])
			.Select(ToWorkplace)
			.ToArray();
	}

	/// <inheritdoc />
	public WorkplaceRecord GetWorkplace(Guid id) {
		return Select("SysWorkplace", WorkplaceColumns(), [GuidFilter(IdColumn, id)])
			.Select(ToWorkplace)
			.FirstOrDefault();
	}

	/// <inheritdoc />
	public IReadOnlyList<WorkplaceJunctionRecord> FindSectionPlacements(Guid sectionId) {
		return SelectJunction("SysModuleInWorkplace", "SysModule", GuidFilter("SysModule.Id", sectionId));
	}

	/// <inheritdoc />
	public IReadOnlyList<WorkplaceJunctionRecord> FindRoleGrants(Guid workplaceId) {
		return SelectJunction("SysAdminUnitInWorkplace", "SysAdminUnit", GuidFilter("SysWorkplace.Id", workplaceId));
	}

	/// <inheritdoc />
	public IReadOnlyList<AdminUnitRecord> FindAdminUnitsByName(string name) {
		return Select("SysAdminUnit", [Column(IdColumn), Column("Name")], [TextFilter("Name", name)])
			.Select(row => new AdminUnitRecord(ReadGuid(row, IdColumn), ReadString(row, "Name")))
			.ToArray();
	}

	/// <inheritdoc />
	public AdminUnitRecord GetAdminUnit(Guid id) {
		return Select("SysAdminUnit", [Column(IdColumn), Column("Name")], [GuidFilter(IdColumn, id)])
			.Select(row => new AdminUnitRecord(ReadGuid(row, IdColumn), ReadString(row, "Name")))
			.FirstOrDefault();
	}

	/// <summary>The row limit of <see cref="ListBindingNames"/>; a read that returns this many rows may have more.</summary>
	internal const int BindingNameReadLimit = 10000;

	private const string PackageSchemaDataSchema = "SysPackageSchemaData";

	/// <inheritdoc />
	public BindingNameList ListBindingNames(Guid packageUId, string entitySchemaName) {
		List<Dictionary<string, JsonElement>> rows = Select(PackageSchemaDataSchema, [Column("Name")],
			[GuidFilter("SysPackage.UId", packageUId), TextFilter("SysSchema.Name", entitySchemaName)],
			BindingNameReadLimit);
		List<string> names = rows.Select(row => ReadString(row, "Name")).ToList();
		int nameless = names.Count(string.IsNullOrWhiteSpace);
		string incomplete = null;
		if (rows.Count >= BindingNameReadLimit) {
			incomplete = $"the read of the package's {entitySchemaName} bindings returned {rows.Count} rows, its limit, " +
				"so it may have missed some";
		} else if (nameless > 0) {
			incomplete = $"{nameless} of the package's {entitySchemaName} bindings came back without a name";
		}
		return new BindingNameList(
			names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
			incomplete);
	}

	public IReadOnlyList<string> FindBindingNames(Guid packageUId, string entitySchemaName) {
		return Select(PackageSchemaDataSchema, [Column("Name")],
				[GuidFilter("SysPackage.UId", packageUId), TextFilter("SysSchema.Name", entitySchemaName)])
			.Select(row => ReadString(row, "Name"))
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();
	}

	/// <inheritdoc />
	public IReadOnlyList<string> FindPackagesShippingBinding(string bindingName) {
		return Select(PackageSchemaDataSchema,
				[new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", PackageNameAlias)],
				[TextFilter("Name", bindingName)])
			.Select(row => ReadString(row, PackageNameAlias))
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();
	}

	/// <inheritdoc />
	public IReadOnlyList<PackageBindingRecord> FindBindingsShippingRow(string entitySchemaName, Guid rowId) =>
		MatchRows(ReadSchemaBindings(entitySchemaName, strict: false), [rowId]).GetValueOrDefault(rowId) ?? [];

	/// <inheritdoc />
	public IReadOnlyDictionary<Guid, IReadOnlyList<PackageBindingRecord>> FindBindingsShippingRows(
		string entitySchemaName, IReadOnlyCollection<Guid> rowIds) =>
		MatchRows(ReadSchemaBindings(entitySchemaName, strict: true), rowIds);

	private List<(string PackageName, string BindingName, string Data)> ReadSchemaBindings(string entitySchemaName,
		bool strict) {
		List<Dictionary<string, JsonElement>> rows = Select(PackageSchemaDataSchema,
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", PackageNameAlias),
				Column("Name"),
				Column("Data")
			],
			[TextFilter("SysSchema.Name", entitySchemaName)]);
		List<(string PackageName, string BindingName, string Data)> bindings = rows
			.Select(row => (ReadString(row, PackageNameAlias), ReadString(row, "Name"), ReadString(row, "Data")))
			.ToList();
		int nameless = bindings.Count(binding =>
			string.IsNullOrWhiteSpace(binding.PackageName) || string.IsNullOrWhiteSpace(binding.BindingName));
		if (strict && rows.Count >= BindingNameReadLimit) {
			throw new InvalidOperationException(
				$"The read of the {entitySchemaName} bindings returned {rows.Count} rows, its limit, so it may have missed some.");
		}
		if (strict && nameless > 0) {
			throw new InvalidOperationException(
				$"{nameless} of the {entitySchemaName} bindings came back without a package or binding name.");
		}
		return bindings.Where(binding =>
				!string.IsNullOrWhiteSpace(binding.PackageName) && !string.IsNullOrWhiteSpace(binding.BindingName))
			.ToList();
	}

	private static Dictionary<Guid, IReadOnlyList<PackageBindingRecord>> MatchRows(
		List<(string PackageName, string BindingName, string Data)> bindings, IReadOnlyCollection<Guid> rowIds) {
		Dictionary<Guid, IReadOnlyList<PackageBindingRecord>> shipping = [];
		foreach (Guid rowId in rowIds.Distinct()) {
			PackageBindingRecord[] matches = bindings
				.Select(binding => (Binding: binding, Ships: BindingDataShipsRow(binding.Data, rowId)))
				.Where(match => match.Ships != false)
				.Select(match => new PackageBindingRecord(match.Binding.PackageName, match.Binding.BindingName,
					match.Ships is null))
				.Distinct()
				.ToArray();
			if (matches.Length > 0) {
				shipping[rowId] = matches;
			}
		}
		return shipping;
	}

	/// <inheritdoc />
	public IReadOnlyList<(string packageName, string dependsOnPackageName)> FindPackageDependencies() {
		(IReadOnlyList<(string packageName, string dependsOnPackageName)> dependencies, string error) =
			PageSchemaMetadataHelper.QueryPackageDependencies(applicationClient, serviceUrlBuilder);
		return error is null ? dependencies : throw new InvalidOperationException(error);
	}

	/// <summary>
	/// Whether the bound data of a binding (<c>SysPackageSchemaData.Data</c>: <c>{"PackageData":[{"Row":[...]}]}</c>)
	/// has a row whose <c>Id</c> column is <paramref name="rowId"/>. DataService returns the binary column as its
	/// JSON text; base64 text is decoded first.
	/// </summary>
	/// <returns>Whether the row is shipped; null when the data is missing or cannot be parsed.</returns>
	internal static bool? BindingDataShipsRow(string data, Guid rowId) =>
		PackageBindingData.AnyRow(data, cells => cells.Any(cell => PackageBindingData.IsIdCell(cell, rowId)));

	private IReadOnlyList<WorkplaceJunctionRecord> SelectJunction(string schemaName, string targetColumn,
		SelectQueryHelper.SelectQueryFilterDefinition filter) {
		return Select(schemaName,
				[
					Column(IdColumn),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysWorkplace.Id", "WorkplaceId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysWorkplace.Name", "WorkplaceName"),
					new SelectQueryHelper.SelectQueryColumnDefinition($"{targetColumn}.Id", "TargetId")
				],
				[filter])
			.Select(row => new WorkplaceJunctionRecord(
				ReadGuid(row, IdColumn), ReadGuid(row, "WorkplaceId"), ReadGuid(row, "TargetId"),
				ReadString(row, "WorkplaceName")))
			.ToArray();
	}

	private static SelectQueryHelper.SelectQueryColumnDefinition[] WorkplaceColumns() => [
		// Oldest first, so "reuse the first same-named workplace" is stable across runs.
		new(IdColumn, IdColumn),
		new("Name", "Name"),
		new("Position", "Position"),
		new("SysApplicationClientType.Id", "ClientTypeId"),
		new("Type.Id", "TypeId"),
		new("LoaderId", "LoaderId"),
		new("CreatedOn", "CreatedOn", OrderDirection: 1, OrderPosition: 0)
	];

	private static WorkplaceRecord ToWorkplace(Dictionary<string, JsonElement> row) =>
		new(ReadGuid(row, IdColumn), ReadString(row, "Name"), ReadInt(row, "Position"),
			ReadGuid(row, "ClientTypeId"), ReadGuid(row, "TypeId"), ReadGuid(row, "LoaderId"));

	private List<Dictionary<string, JsonElement>> Select(string schemaName,
		IReadOnlyList<SelectQueryHelper.SelectQueryColumnDefinition> columns,
		IReadOnlyList<SelectQueryHelper.SelectQueryFilterDefinition> filters, int rowCount = BindingNameReadLimit) {
		RowsResponse response = SelectQueryHelper.ExecuteSelectQuery<RowsResponse>(applicationClient,
			serviceUrlBuilder, SelectQueryHelper.BuildSelectQuery(schemaName, columns, filters, rowCount));
		// A confirmed answer without 'rows' says nothing about the rows: read as none, it would let a caller drop a
		// binding the package still needs (APD-20804).
		return response.Rows ?? throw new InvalidOperationException(
			$"Reading {schemaName} returned success without a 'rows' list, so its rows are unknown.");
	}

	private static SelectQueryHelper.SelectQueryColumnDefinition Column(string name) => new(name, name);

	private static SelectQueryHelper.SelectQueryFilterDefinition TextFilter(string path, string value) =>
		new(path, value, SelectQueryHelper.TextDataValueType);

	private static SelectQueryHelper.SelectQueryFilterDefinition GuidFilter(string path, Guid value) =>
		new(path, value.ToString(), SelectQueryHelper.GuidDataValueType);

	private static string ReadString(Dictionary<string, JsonElement> row, string key) {
		if (!row.TryGetValue(key, out JsonElement value) || value.ValueKind == JsonValueKind.Null) {
			return null;
		}
		if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("value", out JsonElement inner)) {
			return inner.ValueKind == JsonValueKind.Null ? null : inner.ToString();
		}
		return value.ToString();
	}

	private static Guid ReadGuid(Dictionary<string, JsonElement> row, string key) =>
		Guid.TryParse(ReadString(row, key), out Guid id) ? id : Guid.Empty;

	private static int ReadInt(Dictionary<string, JsonElement> row, string key) =>
		ReadNullableInt(row, key) ?? 0;

	private static int? ReadNullableInt(Dictionary<string, JsonElement> row, string key) =>
		int.TryParse(ReadString(row, key), out int value) ? value : null;


	private sealed class RowsResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		// No default: a confirmed answer without "rows" must stay distinguishable from one with no rows.
		[JsonPropertyName("rows")]
		public List<Dictionary<string, JsonElement>> Rows { get; init; }
	}
}
