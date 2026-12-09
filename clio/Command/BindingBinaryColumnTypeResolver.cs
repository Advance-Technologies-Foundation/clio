using System;
using System.Collections.Generic;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.ProcessModel;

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
	/// none; the read always composes the full package hierarchy.</param>
	/// <returns>The type identifier, and whether the designer answered; <see langword="false"/> means the identifier is
	/// the Binary default because the designer schema or the column could not be read.</returns>
	(Guid TypeUId, bool FromDesigner) Resolve(string schemaName, string columnName, Guid packageUId);
}

/// <inheritdoc />
internal sealed class BindingBinaryColumnTypeResolver(IRemoteEntitySchemaDesignerClient designerClient)
	: IBindingBinaryColumnTypeResolver {

	/// <summary>The designer's <c>type</c> of a File column (<c>DataValueType.File</c>).</summary>
	private const int DesignerFileDataValueType = 25;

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
		EntityDesignSchemaDto? schema;
		try {
			schema = designerClient.TryGetSchemaDesignItem(
					new GetSchemaDesignItemRequestDto {
						Name = schemaName,
						PackageUId = packageUId,
						UseFullHierarchy = true,
						Cultures = [EntitySchemaDesignerSupport.DefaultCultureName]
					},
					new RemoteCommandOptions())
				?.Schema;
		}
		catch (Exception exception) when (exception is not OperationCanceledException) {
			// The designer read only refines File against Binary; a failed read falls back to Binary, and the
			// caller warns that it did.
			schema = null;
		}
		_schemas[key] = schema;
		return schema;
	}
}
