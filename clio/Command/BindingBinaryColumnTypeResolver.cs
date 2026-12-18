using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>
/// Tells a File column from a Binary one for a data binding. The runtime schema reports both as Blob (runtime 13), so
/// only the entity designer schema, which keeps the declared type, can tell them apart.
/// </summary>
internal interface IBindingBinaryColumnTypeResolver {

	/// <summary>
	/// Resolves the data-value-type identifier a binding stores for the binary column <paramref name="columnName"/> of
	/// <paramref name="schemaName"/>: File when the designer declares the column as File, otherwise Binary.
	/// </summary>
	/// <param name="schemaName">Name of the entity schema.</param>
	/// <param name="columnName">Name of a column the runtime reports as Blob.</param>
	/// <param name="packageUId">The package the designer reads the schema in, or <see cref="Guid.Empty"/> when there is
	/// none; then the schema is read in a package that holds one of its layers. The read always composes the full
	/// package hierarchy.</param>
	/// <returns>The type identifier, and whether the designer answered; <see langword="false"/> means the identifier is
	/// the Binary default because the designer schema or the column could not be read.</returns>
	(Guid TypeUId, bool FromDesigner) Resolve(string schemaName, string columnName, Guid packageUId);
}

/// <inheritdoc />
internal sealed class BindingBinaryColumnTypeResolver(
	IRemoteEntitySchemaDesignerClient designerClient,
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder)
	: IBindingBinaryColumnTypeResolver {

	/// <summary>The designer's <c>type</c> of a File column (<c>DataValueType.File</c>).</summary>
	private const int DesignerFileDataValueType = 25;

	private const string EntitySchemaManagerName = "EntitySchemaManager";

	// One designer read per schema and package for the lifetime of the resolver; it is transient, so per call.
	private readonly Dictionary<(string Schema, Guid Package), EntityDesignSchemaDto?> _schemas = new();

	/// <inheritdoc />
	public (Guid TypeUId, bool FromDesigner) Resolve(string schemaName, string columnName, Guid packageUId) {
		EntityDesignSchemaDto? designSchema = ReadDesignSchema(schemaName, packageUId);
		EntitySchemaColumnDto? column = designSchema is null
			? null
			: EntitySchemaDesignerSupport.FindOwnColumn(designSchema, columnName)
				?? EntitySchemaDesignerSupport.FindInheritedColumn(designSchema, columnName);
		if (column?.DataValueType is null) {
			return (DataValueTypeMap.BinaryDataValueTypeUIdValue, false);
		}
		return column.DataValueType == DesignerFileDataValueType
			? (DataValueTypeMap.FileDataValueTypeUIdValue, true)
			: (DataValueTypeMap.BinaryDataValueTypeUIdValue, true);
	}

	private EntityDesignSchemaDto? ReadDesignSchema(string schemaName, Guid packageUId) {
		(string, Guid) key = (schemaName.ToUpperInvariant(), packageUId);
		if (_schemas.TryGetValue(key, out EntityDesignSchemaDto? cached)) {
			return cached;
		}
		EntityDesignSchemaDto? schema = null;
		try {
			Guid contextPackageUId = packageUId != Guid.Empty ? packageUId : ReadSchemaPackageUId(schemaName);
			if (contextPackageUId != Guid.Empty) {
				schema = designerClient.TryGetSchemaDesignItem(
						new GetSchemaDesignItemRequestDto {
							Name = schemaName,
							PackageUId = contextPackageUId,
							UseFullHierarchy = true,
							Cultures = [EntitySchemaDesignerSupport.DefaultCultureName]
						},
						new RemoteCommandOptions())
					?.Schema;
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException) {
			// The designer read only refines File against Binary; a failed read falls back to Binary, and the
			// caller warns that it did.
			schema = null;
		}
		_schemas[key] = schema;
		return schema;
	}

	// The designer refuses an empty package UId (HTTP 400 on .NET Framework), and a local binding has no package on
	// the environment to read in. Any package that holds a layer of the schema will do: in any package context the
	// designer returns every layer's columns, as own or inherited ones
	// (docs/knowledge/Command/designer-read-in-a-package-context-is-not-a-closure-view.md).
	private Guid ReadSchemaPackageUId(string schemaName) {
		SchemaPackageResponse? response = SelectQueryHelper.ExecuteSelectQuery<SchemaPackageResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery("SysSchema",
				[new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.UId", "PackageUId")],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("Name", schemaName,
						SelectQueryHelper.TextDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", EntitySchemaManagerName,
						SelectQueryHelper.TextDataValueType)
				],
				rowCount: 1));
		return (response?.Rows ?? []).Select(row => row.PackageUId).FirstOrDefault(uId => uId != Guid.Empty);
	}

	private sealed class SchemaPackageResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<SchemaPackageRow> Rows { get; init; } = [];
	}

	private sealed class SchemaPackageRow {
		[JsonPropertyName("PackageUId")]
		public Guid PackageUId { get; init; }
	}
}
