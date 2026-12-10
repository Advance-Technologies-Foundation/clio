using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>A package as <c>bind-printable</c> reads it.</summary>
/// <param name="UId">The package UId.</param>
/// <param name="Name">The package name.</param>
/// <param name="Maintainer">The package maintainer.</param>
/// <param name="InstallType">The package install type.</param>
internal sealed record PrintablePackageInfo(Guid UId, string Name, string? Maintainer, int InstallType);

/// <summary>One package data binding registration (<c>SysPackageSchemaData</c>).</summary>
/// <param name="UId">The binding UId.</param>
/// <param name="Name">The binding name.</param>
/// <param name="SchemaName">The entity schema the binding delivers.</param>
/// <param name="Package">The package that owns the binding.</param>
internal sealed record PrintableSchemaBinding(Guid UId, string Name, string SchemaName, PrintablePackageInfo Package);

/// <summary>What a binding's stored snapshot holds for the printable post-check.</summary>
/// <param name="ModifiedOnUtc">The binding's <c>ModifiedOnUtc</c>, as the package export writes it.</param>
/// <param name="RowIds">The ids of the rows the snapshot holds.</param>
/// <param name="FileHashes">Per row id, the lower-case hex SHA-256 of the stored <c>File</c> value; a row with no
/// stored value is absent.</param>
internal sealed record PrintableBindingSnapshot(
	string? ModifiedOnUtc,
	IReadOnlyCollection<Guid> RowIds,
	IReadOnlyDictionary<Guid, string> FileHashes);

/// <summary>The environment reads of <c>bind-printable</c>; none of them writes.</summary>
internal interface IPrintableBindingReader {

	/// <summary>Reads the printables with the given ids, of any type.</summary>
	/// <param name="ids">Printable ids.</param>
	/// <returns>The printables found; a missing id is absent.</returns>
	IReadOnlyList<PrintableRow> ReadPrintables(IReadOnlyCollection<Guid> ids);

	/// <summary>Reads every MS Word printable of the environment; the caller filters by entity.</summary>
	/// <returns>The MS Word printables.</returns>
	IReadOnlyList<PrintableRow> ReadMsWordPrintables();

	/// <summary>Reads the table parts of the given printables.</summary>
	/// <param name="printableIds">Printable ids.</param>
	/// <returns>Their table parts.</returns>
	IReadOnlyList<PrintableTablePartRow> ReadTableParts(IReadOnlyCollection<Guid> printableIds);

	/// <summary>Downloads the live template of a printable into memory.</summary>
	/// <param name="printableId">The printable id.</param>
	/// <returns>The template bytes; empty when the printable has no template.</returns>
	byte[] ReadTemplate(Guid printableId);

	/// <summary>Reads a package by name.</summary>
	/// <param name="packageName">The package name.</param>
	/// <returns>The package, or <see langword="null"/> when the environment has none by that name.</returns>
	PrintablePackageInfo? ReadPackage(string packageName);

	/// <summary>Reads the package and every package it depends on, transitively.</summary>
	/// <param name="package">The package.</param>
	/// <returns>The dependency closure, the package itself included.</returns>
	IReadOnlyList<PrintablePackageInfo> ReadDependencyClosure(PrintablePackageInfo package);

	/// <summary>Reads the names of the packages a package depends on directly.</summary>
	/// <param name="packageUId">The package UId.</param>
	/// <returns>The dependency names, sorted.</returns>
	IReadOnlyList<string> ReadDirectDependencyNames(Guid packageUId);

	/// <summary>Reads every binding of an entity schema, in every package.</summary>
	/// <param name="schemaName">The entity schema name.</param>
	/// <returns>The bindings.</returns>
	IReadOnlyList<PrintableSchemaBinding> ReadBindings(string schemaName);

	/// <summary>Reads the ids of the rows a binding holds.</summary>
	/// <param name="binding">The binding.</param>
	/// <returns>The bound row ids.</returns>
	IReadOnlyCollection<Guid> ReadBoundIds(PrintableSchemaBinding binding);

	/// <summary>Reads the ids of the rows that the bindings of <paramref name="schemaName"/> in the given packages hold,
	/// from their stored snapshots, in one read.</summary>
	/// <param name="schemaName">The entity schema name.</param>
	/// <param name="primaryColumnUId">The UId of the schema's primary column.</param>
	/// <param name="packageUIds">The packages whose bindings count.</param>
	/// <returns>The bound row ids.</returns>
	IReadOnlyCollection<Guid> ReadSnapshotRowIds(string schemaName, Guid primaryColumnUId,
		IReadOnlyCollection<Guid> packageUIds);

	/// <summary>Reads the name of an entity schema by its UId.</summary>
	/// <param name="schemaUId">The schema UId.</param>
	/// <returns>The name, or <see langword="null"/> when no entity schema has that UId.</returns>
	string? ReadSchemaName(Guid schemaUId);

	/// <summary>Reads the packages that hold a layer of an entity schema.</summary>
	/// <param name="schemaName">The entity schema name.</param>
	/// <returns>The packages, the one that defines the schema first when the environment says which.</returns>
	IReadOnlyList<PrintablePackageInfo> ReadSchemaLayers(string schemaName);

	/// <summary>Reads what a binding's stored snapshot holds for the post-check.</summary>
	/// <param name="packageName">The package that owns the binding.</param>
	/// <param name="bindingName">The binding name.</param>
	/// <param name="idColumnUId">The UId of the bound schema's <c>Id</c> column.</param>
	/// <param name="fileColumnUId">The UId of the bound schema's <c>File</c> column; <see cref="Guid.Empty"/> when the
	/// binding has none.</param>
	/// <returns>The row ids, the template hashes and the <c>ModifiedOnUtc</c>.</returns>
	PrintableBindingSnapshot ReadSnapshot(string packageName, string bindingName, Guid idColumnUId, Guid fileColumnUId);
}

/// <inheritdoc />
internal sealed class PrintableBindingReader(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPackageDataBindingWriter bindingWriter,
	IDataBindingSnapshotReader snapshotReader) : IPrintableBindingReader {

	private const string EntitySchemaManagerName = "EntitySchemaManager";
	private const string PackageUIdPath = "SysPackage.UId";
	private const string PackageUIdAlias = "PackageUId";
	private const int TemplateReadTimeout = 100_000;

	/// <summary>The most dependency levels the closure read follows. The visited set already stops cycles; a deeper
	/// graph is refused rather than cut, because a cut closure would refuse with a false "does not depend on".</summary>
	private const int MaxClosureDepth = 256;

	private static readonly IReadOnlyList<SelectQueryHelper.SelectQueryColumnDefinition> PrintableColumns = [
		Column("Id"), Column("Caption"),
		new("Type.Id", "TypeId"),
		new("SysEntitySchema.Name", "EntitySchemaName"),
		new("SysModule.Id", "ModuleId"),
		new("SysModule.SysModuleEntity.[SysSchema:UId:SysEntitySchemaUId].Name", "ModuleEntitySchemaName"),
		new("SysModule.SysModuleEntity.SysEntitySchemaUId", "ModuleEntitySchemaUId"),
		Column("MacrosSettings"), Column("MacrosList")
	];

	/// <inheritdoc />
	public IReadOnlyList<PrintableRow> ReadPrintables(IReadOnlyCollection<Guid> ids) {
		if (ids.Count == 0) {
			return [];
		}
		return Select<PrintableDto>(SelectQueryHelper.BuildSelectQueryWithInFilter("SysModuleReport", PrintableColumns,
				"Id", ids.Select(id => id.ToString()).ToList(), SelectQueryHelper.GuidDataValueType))
			.Select(ToPrintable)
			.ToList();
	}

	/// <inheritdoc />
	public IReadOnlyList<PrintableRow> ReadMsWordPrintables() =>
		Select<PrintableDto>(SelectQueryHelper.BuildSelectQuery("SysModuleReport", PrintableColumns,
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("Type.Id", ListPrintablesCommand.MsWordPrintableTypeId,
						SelectQueryHelper.GuidDataValueType)
				]))
			.Select(ToPrintable)
			.ToList();

	/// <inheritdoc />
	public IReadOnlyList<PrintableTablePartRow> ReadTableParts(IReadOnlyCollection<Guid> printableIds) {
		if (printableIds.Count == 0) {
			return [];
		}
		return Select<TablePartDto>(SelectQueryHelper.BuildSelectQueryWithInFilter("SysModuleReportTable",
				[
					Column("Id"), new("SysModuleReport.Id", "PrintableId"), Column("Name"), Column("ObjectId"),
					Column("ReferenceColumn"), Column("ObjectColumnPath"), Column("MacrosSettings"), Column("MacrosList"),
					Column("Filter"), Column("FilterSettings")
				],
				"SysModuleReport.Id", printableIds.Select(id => id.ToString()).ToList(),
				SelectQueryHelper.GuidDataValueType))
			.Select(row => new PrintableTablePartRow(row.Id, row.PrintableId, row.Name ?? string.Empty, row.ObjectId,
				row.ReferenceColumn, row.ObjectColumnPath, row.MacrosSettings, row.MacrosList,
				!string.IsNullOrEmpty(row.Filter), row.FilterSettings))
			.ToList();
	}

	/// <inheritdoc />
	public byte[] ReadTemplate(Guid printableId) =>
		PrintableDocumentReader.Read(applicationClient,
			PrintableServiceRoutes.BuildDownloadTemplateUrl(serviceUrlBuilder, printableId.ToString()),
			TemplateReadTimeout);

	/// <inheritdoc />
	public PrintablePackageInfo? ReadPackage(string packageName) {
		List<PackageDto> rows = Select<PackageDto>(SelectQueryHelper.BuildSelectQuery("SysPackage",
			[Column("UId"), Column("Name"), Column("Maintainer"), Column("InstallType")],
			[new SelectQueryHelper.SelectQueryFilterDefinition("Name", packageName, SelectQueryHelper.TextDataValueType)]));
		PackageDto? row = rows.FirstOrDefault(candidate =>
			string.Equals(candidate.Name, packageName, StringComparison.OrdinalIgnoreCase));
		return row is null ? null : new PrintablePackageInfo(row.UId, row.Name ?? packageName, row.Maintainer,
			row.InstallType ?? PackageEditabilityCheck.UnknownInstallType);
	}

	/// <inheritdoc />
	public IReadOnlyList<PrintablePackageInfo> ReadDependencyClosure(PrintablePackageInfo package) {
		Dictionary<Guid, PrintablePackageInfo> closure = new() { [package.UId] = package };
		List<Guid> frontier = [package.UId];
		for (int depth = 0; frontier.Count > 0 && depth <= MaxClosureDepth; depth++) {
			List<DependencyDto> rows = Select<DependencyDto>(SelectQueryHelper.BuildSelectQueryWithInFilter(
				"SysPackageDependency",
				[
					new("DependOnPackage.UId", "UId"), new("DependOnPackage.Name", "Name"),
					new("DependOnPackage.Maintainer", "Maintainer"), new("DependOnPackage.InstallType", "InstallType")
				],
				PackageUIdPath, frontier.Select(uid => uid.ToString()).ToList(), SelectQueryHelper.GuidDataValueType));
			frontier = [];
			foreach (DependencyDto row in rows.Where(row => row.UId != Guid.Empty && !closure.ContainsKey(row.UId))) {
				closure[row.UId] = new PrintablePackageInfo(row.UId, row.Name ?? string.Empty, row.Maintainer,
					row.InstallType ?? PackageEditabilityCheck.UnknownInstallType);
				frontier.Add(row.UId);
			}
		}
		if (frontier.Count > 0) {
			throw new InvalidOperationException(
				$"The dependencies of package '{package.Name}' are more than {MaxClosureDepth} levels deep, so the closure was "
				+ "not read to its end.");
		}
		return closure.Values.ToList();
	}

	/// <inheritdoc />
	public IReadOnlyList<string> ReadDirectDependencyNames(Guid packageUId) =>
		Select<DependencyDto>(SelectQueryHelper.BuildSelectQuery("SysPackageDependency",
				[new("DependOnPackage.UId", "UId"), new("DependOnPackage.Name", "Name")],
				[new SelectQueryHelper.SelectQueryFilterDefinition(PackageUIdPath, packageUId.ToString(),
					SelectQueryHelper.GuidDataValueType)]))
			.Select(row => row.Name ?? row.UId.ToString())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
			.ToList();

	/// <inheritdoc />
	public IReadOnlyList<PrintableSchemaBinding> ReadBindings(string schemaName) =>
		Select<BindingDto>(SelectQueryHelper.BuildSelectQuery("SysPackageSchemaData",
				[
					Column("UId"), Column("Name"), new("SysSchema.Name", "SchemaName"),
					new(PackageUIdPath, PackageUIdAlias), new("SysPackage.Name", "PackageName"),
					new("SysPackage.Maintainer", "PackageMaintainer"), new("SysPackage.InstallType", "PackageInstallType")
				],
				[new SelectQueryHelper.SelectQueryFilterDefinition("SysSchema.Name", schemaName, SelectQueryHelper.TextDataValueType)]))
			.Select(row => new PrintableSchemaBinding(row.UId, row.Name ?? string.Empty, row.SchemaName ?? schemaName,
				new PrintablePackageInfo(row.PackageUId, row.PackageName ?? string.Empty, row.PackageMaintainer,
					row.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType)))
			.ToList();

	/// <inheritdoc />
	public IReadOnlyCollection<Guid> ReadBoundIds(PrintableSchemaBinding binding) =>
		bindingWriter.FetchBoundRows(binding.UId)
			.Select(row => row.TryGetValue("Id", out JsonNode? id) ? id?.ToString() : null)
			.Select(id => Guid.TryParse(id, out Guid parsed) ? parsed : Guid.Empty)
			.Where(id => id != Guid.Empty)
			.ToHashSet();

	/// <inheritdoc />
	public IReadOnlyCollection<Guid> ReadSnapshotRowIds(string schemaName, Guid primaryColumnUId,
		IReadOnlyCollection<Guid> packageUIds) {
		HashSet<Guid> packages = [.. packageUIds];
		HashSet<Guid> ids = [];
		// The registrations first, without their data, so only the closure's bindings are downloaded.
		List<string> bindingUIds = Select<SnapshotDto>(SelectQueryHelper.BuildSelectQuery("SysPackageSchemaData",
				[Column("UId"), new(PackageUIdPath, PackageUIdAlias)],
				[new SelectQueryHelper.SelectQueryFilterDefinition("SysSchema.Name", schemaName,
					SelectQueryHelper.TextDataValueType)]))
			.Where(row => packages.Contains(row.PackageUId))
			.Select(row => row.UId.ToString())
			.ToList();
		if (bindingUIds.Count == 0) {
			return ids;
		}
		foreach (SnapshotDto row in Select<SnapshotDto>(SelectQueryHelper.BuildSelectQueryWithInFilter(
					"SysPackageSchemaData", [new(PackageUIdPath, PackageUIdAlias), Column("Data")], "UId", bindingUIds,
					SelectQueryHelper.GuidDataValueType))
				.Where(row => packages.Contains(row.PackageUId))) {
			try {
				foreach ((Guid id, _) in ReadSnapshotRows(row.Data, primaryColumnUId, Guid.Empty)) {
					ids.Add(id);
				}
			} catch (InvalidOperationException) {
				// An unreadable snapshot binds nothing the check can see: the lookup check then warns, and the module
				// check refuses.
			}
		}
		return ids;
	}

	/// <inheritdoc />
	public string? ReadSchemaName(Guid schemaUId) =>
		Select<SchemaDto>(SelectQueryHelper.BuildSelectQuery("SysSchema",
				[Column("Name")],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("UId", schemaUId.ToString(),
						SelectQueryHelper.GuidDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", EntitySchemaManagerName,
						SelectQueryHelper.TextDataValueType)
				], rowCount: 1))
			.Select(row => row.Name)
			.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));

	/// <inheritdoc />
	public IReadOnlyList<PrintablePackageInfo> ReadSchemaLayers(string schemaName) =>
		Select<SchemaLayerDto>(SelectQueryHelper.BuildSelectQuery("SysSchema",
				[
					Column("ExtendParent"), new(PackageUIdPath, PackageUIdAlias), new("SysPackage.Name", "PackageName"),
					new("SysPackage.Maintainer", "PackageMaintainer"), new("SysPackage.InstallType", "PackageInstallType")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("Name", schemaName, SelectQueryHelper.TextDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", EntitySchemaManagerName,
						SelectQueryHelper.TextDataValueType)
				]))
			.OrderBy(row => row.ExtendParent)
			.Select(row => new PrintablePackageInfo(row.PackageUId, row.PackageName ?? string.Empty, row.PackageMaintainer,
				row.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType))
			.ToList();

	/// <inheritdoc />
	public PrintableBindingSnapshot ReadSnapshot(string packageName, string bindingName, Guid idColumnUId,
		Guid fileColumnUId) {
		DataBindingSnapshot snapshot = snapshotReader.Read(packageName, bindingName);
		List<(Guid Id, string? File)> rows = ReadSnapshotRows(snapshot.Data, idColumnUId, fileColumnUId);
		Dictionary<Guid, string> hashes = [];
		foreach ((Guid id, string? file) in rows.Where(row => !string.IsNullOrEmpty(row.File))) {
			hashes[id] = PrintableDocumentFormat.Sha256(Convert.FromBase64String(file));
		}
		return new PrintableBindingSnapshot(snapshot.Descriptor?.Descriptor?.ModifiedOnUtc,
			rows.Select(row => row.Id).ToHashSet(), hashes);
	}

	/// <summary>Reads the rows of a stored snapshot (<c>data.json</c>): each row's primary key and, when asked, the
	/// base64 value of one more column.</summary>
	internal static List<(Guid Id, string? Value)> ReadSnapshotRows(string? data, Guid idColumnUId, Guid valueColumnUId) {
		string? json = data?.TrimStart(DataBindingSnapshotReader.SnapshotLeadingMarks);
		if (string.IsNullOrWhiteSpace(json)) {
			return [];
		}
		List<(Guid, string?)> rows = [];
		JsonNode? root;
		try {
			root = JsonNode.Parse(json);
		} catch (JsonException exception) {
			throw new InvalidOperationException($"The binding snapshot is not valid JSON: {exception.Message}", exception);
		}
		if (root?["PackageData"] is not JsonArray packageData) {
			return rows;
		}
		foreach (JsonArray row in packageData.Select(item => item?["Row"]).OfType<JsonArray>()) {
			(Guid id, string? value) = ReadSnapshotRow(row, idColumnUId, valueColumnUId);
			if (id != Guid.Empty) {
				rows.Add((id, value));
			}
		}
		return rows;
	}

	/// <summary>Reads one stored row: its primary key, <see cref="Guid.Empty"/> when it has none, and the value of
	/// <paramref name="valueColumnUId"/>.</summary>
	private static (Guid Id, string? Value) ReadSnapshotRow(JsonArray row, Guid idColumnUId, Guid valueColumnUId) {
		Guid id = Guid.Empty;
		string? value = null;
		foreach (JsonObject cell in row.OfType<JsonObject>()) {
			if (!Guid.TryParse(cell["SchemaColumnUId"]?.ToString(), out Guid columnUId)) {
				continue;
			}
			if (columnUId == idColumnUId && Guid.TryParse(cell["Value"]?.ToString(), out Guid parsed)) {
				id = parsed;
			} else if (valueColumnUId != Guid.Empty && columnUId == valueColumnUId) {
				value = ReadText(cell["Value"]);
			}
		}
		return (id, value);
	}

	private static string? ReadText(JsonNode? node) =>
		node is JsonValue scalar && scalar.TryGetValue(out string? text) ? text : null;

	private static PrintableRow ToPrintable(PrintableDto row) =>
		new(row.Id, row.Caption ?? string.Empty, row.TypeId,
			string.IsNullOrWhiteSpace(row.EntitySchemaName) ? null : row.EntitySchemaName,
			row.ModuleId == Guid.Empty ? null : row.ModuleId,
			string.IsNullOrWhiteSpace(row.ModuleEntitySchemaName) ? null : row.ModuleEntitySchemaName,
			row.ModuleEntitySchemaUId == Guid.Empty ? null : row.ModuleEntitySchemaUId,
			row.MacrosSettings, row.MacrosList);

	private List<TRow> Select<TRow>(object query) =>
		SelectQueryHelper.ExecuteSelectQuery<SelectResponse<TRow>>(applicationClient, serviceUrlBuilder, query).Rows;

	private static SelectQueryHelper.SelectQueryColumnDefinition Column(string path) => new(path, path);

	private sealed class SelectResponse<TRow> : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<TRow> Rows { get; init; } = [];
	}

	private sealed class PrintableDto {
		public Guid Id { get; init; }
		public string? Caption { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid TypeId { get; init; }
		public string? EntitySchemaName { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid ModuleId { get; init; }
		public string? ModuleEntitySchemaName { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid ModuleEntitySchemaUId { get; init; }
		public string? MacrosSettings { get; init; }
		public string? MacrosList { get; init; }
	}

	private sealed class TablePartDto {
		public Guid Id { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid PrintableId { get; init; }
		public string? Name { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid ObjectId { get; init; }
		public string? ReferenceColumn { get; init; }
		public string? ObjectColumnPath { get; init; }
		public string? MacrosSettings { get; init; }
		public string? MacrosList { get; init; }
		public string? Filter { get; init; }
		public string? FilterSettings { get; init; }
	}

	private sealed class PackageDto {
		public Guid UId { get; init; }
		public string? Name { get; init; }
		public string? Maintainer { get; init; }
		public int? InstallType { get; init; }
	}

	private sealed class DependencyDto {
		[JsonConverter(typeof(LenientGuidConverter))] public Guid UId { get; init; }
		public string? Name { get; init; }
		public string? Maintainer { get; init; }
		public int? InstallType { get; init; }
	}

	private sealed class BindingDto {
		public Guid UId { get; init; }
		public string? Name { get; init; }
		public string? SchemaName { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid PackageUId { get; init; }
		public string? PackageName { get; init; }
		public string? PackageMaintainer { get; init; }
		public int? PackageInstallType { get; init; }
	}

	private sealed class SnapshotDto {
		[JsonConverter(typeof(LenientGuidConverter))] public Guid UId { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid PackageUId { get; init; }
		public string? Data { get; init; }
	}

	private sealed class SchemaDto {
		public string? Name { get; init; }
	}

	private sealed class SchemaLayerDto {
		public bool ExtendParent { get; init; }
		[JsonConverter(typeof(LenientGuidConverter))] public Guid PackageUId { get; init; }
		public string? PackageName { get; init; }
		public string? PackageMaintainer { get; init; }
		public int? PackageInstallType { get; init; }
	}

	/// <summary>Reads a GUID column that DataService sends as an empty string when the lookup is empty.</summary>
	private sealed class LenientGuidConverter : JsonConverter<Guid> {
		public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
			reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out Guid value)
				? value
				: Guid.Empty;

		public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
			writer.WriteStringValue(value);
	}
}
