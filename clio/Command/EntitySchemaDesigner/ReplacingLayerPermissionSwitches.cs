using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Clio.Common.EntitySchema;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>
/// Gives a new replacing layer of an object the permission switches ("Use operation permissions", "Use column
/// permissions", "Use record permissions") the object has at run time.
/// </summary>
/// <remarks>
/// The designer fills the switches of a new layer from the merged metadata of the layers its package depends on, while
/// the running site applies the values of the object's topmost layer, and the two can differ. The new layer can become
/// the topmost one, so saving the designer's values could turn the object's permissions on or off.
/// </remarks>
internal interface IReplacingLayerPermissionSwitches {
	/// <summary>
	/// Sets the switches of <paramref name="schema"/> when it is a replacing layer the package does not hold yet. A
	/// layer the package already holds, and a schema that does not replace its parent, stay as they are.
	/// </summary>
	/// <param name="schema">The design schema about to be saved.</param>
	/// <param name="packageName">The package the schema is saved into.</param>
	/// <param name="options">Remote environment options; their timeout bounds the runtime read.</param>
	/// <exception cref="EntitySchemaDesignerException">A read failed for a reason other than a rejected sign-in; the
	/// schema is not changed.</exception>
	void ApplyWhenNew(EntityDesignSchemaDto schema, string packageName, RemoteCommandOptions options);

	/// <summary>
	/// Sets the switches of <paramref name="schema"/>, a replacing layer the caller knows to be new.
	/// </summary>
	/// <param name="schema">The design schema about to be saved.</param>
	/// <param name="options">Remote environment options; their timeout bounds each attempt to read.</param>
	/// <exception cref="EntitySchemaDesignerException">The read failed for a reason other than a rejected sign-in, or its
	/// answer lacks a switch; the schema is not changed.</exception>
	void Apply(EntityDesignSchemaDto schema, RemoteCommandOptions options);
}

/// <inheritdoc />
internal sealed class ReplacingLayerPermissionSwitches(FindEntitySchemaCommand findEntitySchemaCommand,
	IRuntimeEntitySchemaReader runtimeEntitySchemaReader, IRetryDelay retryDelay) : IReplacingLayerPermissionSwitches {

	private const int RuntimeReadAttemptCount = 5;
	private static readonly TimeSpan RuntimeReadRetryInterval = TimeSpan.FromSeconds(3);

	/// <inheritdoc />
	public void ApplyWhenNew(EntityDesignSchemaDto schema, string packageName, RemoteCommandOptions options) {
		if (schema.ExtendParent && !Read($"the packages that hold object '{schema.Name}'",
			() => PackageHoldsLayer(schema.Name, packageName))) {
			Apply(schema, options);
		}
	}

	/// <inheritdoc />
	public void Apply(EntityDesignSchemaDto schema, RemoteCommandOptions options) {
		(schema.AdministratedByOperations, schema.AdministratedByColumns, schema.AdministratedByRecords) = Read(
			$"the current permission switches of object '{schema.Name}'",
			() => SwitchesOf(ReadRuntimeSchema(schema.Name, options)));
	}

	private bool PackageHoldsLayer(string schemaName, string packageName) {
		IReadOnlyList<EntitySchemaSearchResult> layers =
			findEntitySchemaCommand.FindSchemas(new FindEntitySchemaOptions { SchemaName = schemaName });
		return layers.Count > 0
			? layers.Any(layer => string.Equals(layer.PackageName, packageName, StringComparison.OrdinalIgnoreCase))
			: throw new InvalidOperationException("The site listed no package that holds it.");
	}

	// An object published moments ago reads as missing until the schema manager finishes refreshing it. Transport and
	// markup failures are InvalidOperationException subclasses or other types: they are not an answer and propagate.
	private RuntimeEntitySchemaResult ReadRuntimeSchema(string schemaName, RemoteCommandOptions options) {
		for (int attempt = 1; ; attempt++) {
			try {
				return runtimeEntitySchemaReader.GetByName(schemaName, options.TimeOut);
			} catch (InvalidOperationException exception) when (attempt < RuntimeReadAttemptCount
				&& exception.GetType() == typeof(InvalidOperationException)) {
				retryDelay.Wait(RuntimeReadRetryInterval);
			}
		}
	}

	private static (bool Operations, bool Columns, bool Records) SwitchesOf(RuntimeEntitySchemaResult runtime) =>
		runtime is {
			AdministratedByOperations: { } operations,
			AdministratedByColumns: { } columns,
			AdministratedByRecords: { } records
		}
			? (operations, columns, records)
			: throw new InvalidOperationException("The site's answer does not contain all three switches.");

	private static T Read<T>(string target, Func<T> read) {
		try {
			return read();
		} catch (Exception exception) when (exception is not UnauthorizedAccessException) {
			throw new EntitySchemaDesignerException(
				$"Nothing was saved: {target} could not be read. A new replacing schema saved without the object's "
				+ "current permission switches could turn its operation, column or record permissions on or off. "
				+ $"Cause: {SensitiveErrorTextRedactor.Redact(SurfacedExceptionMessage.Resolve(exception))}",
				exception);
		}
	}
}
