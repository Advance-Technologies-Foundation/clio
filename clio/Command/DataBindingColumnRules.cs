using System;
using System.Collections.Generic;
using System.Linq;

namespace Clio.Command;

/// <summary>
/// The column rules every DB-first binding save shares: matching a stored column to the runtime schema, refusing a hash
/// or a secret, typing a binary column, and checking what a save stored. <c>DataBindingDbService</c> and
/// <c>PrintableBinder</c> both build their projections from these, so the secret-column guard lives in one place.
/// </summary>
internal static class DataBindingColumnRules {

	/// <summary>The runtime data-value type of a binary column; File and Binary report the same code.</summary>
	internal const int BinaryRuntimeDataValueType = 13;

	/// <summary>The runtime data-value type of a HashText column.</summary>
	internal const int HashTextRuntimeValueType = 23;

	/// <summary>The runtime data-value type of a SecureText column.</summary>
	internal const int SecureTextRuntimeValueType = 24;

	/// <summary>Finds the runtime column a stored binding column names: by UId first, then by name.</summary>
	/// <param name="runtimeColumns">The runtime schema's columns.</param>
	/// <param name="stored">The stored binding column.</param>
	/// <returns>The runtime column, or <see langword="null"/> when the schema no longer has it.</returns>
	internal static DataBindingSchemaColumn? FindRuntimeColumn(IReadOnlyList<DataBindingSchemaColumn> runtimeColumns,
		StoredBindingColumn stored) =>
		(stored.UId == Guid.Empty ? null : runtimeColumns.FirstOrDefault(column => column.UId == stored.UId))
		?? (string.IsNullOrWhiteSpace(stored.Name)
			? null
			: runtimeColumns.FirstOrDefault(column =>
				string.Equals(column.Name, stored.Name, StringComparison.OrdinalIgnoreCase)));

	/// <summary>
	/// Refuses a hash or a secret column: a save makes the platform snapshot the column's live value into the package.
	/// </summary>
	/// <param name="column">The runtime column the save would carry.</param>
	/// <param name="bindingName">The binding name for the message; <see langword="null"/> says "the binding".</param>
	/// <exception cref="InvalidOperationException">The column is HashText or SecureText.</exception>
	internal static void ThrowIfSecret(DataBindingSchemaColumn column, string? bindingName = null) {
		if (column.DataValueType is not (HashTextRuntimeValueType or SecureTextRuntimeValueType)) {
			return;
		}
		string binding = bindingName is null ? "The binding" : $"Binding '{bindingName}'";
		throw new InvalidOperationException(
			$"{binding} stores column '{column.Name}' of runtime type "
			+ $"{(column.DataValueType == HashTextRuntimeValueType ? "HashText" : "SecureText")}, and clio never "
			+ "re-saves such a column: the save would store its live value in the package. Remove the column from "
			+ "the binding in the Configuration section, then run the command again.");
	}

	/// <summary>
	/// Gives a binary column without a decided type the File or the Binary data-value type UId, read from the designer
	/// schema: the runtime reports both as the same code.
	/// </summary>
	/// <param name="resolver">The designer-backed type resolver.</param>
	/// <param name="schemaName">The bound schema.</param>
	/// <param name="package">The package the binding belongs to.</param>
	/// <param name="column">The runtime column.</param>
	/// <param name="warn">Receives the warning when the designer could not tell.</param>
	/// <param name="resolveOnly">The call only answers what it would do, so the column is not bound.</param>
	/// <returns>The column, typed when it is binary.</returns>
	internal static DataBindingSchemaColumn WithBinaryColumnType(IBindingBinaryColumnTypeResolver resolver,
		string schemaName, PackageRef package, DataBindingSchemaColumn column, Action<string> warn,
		bool resolveOnly = false) {
		if (column.DataValueType != BinaryRuntimeDataValueType || column.TemplateDataTypeValueUId is not null) {
			return column;
		}
		(Guid typeUId, bool fromDesigner) = resolver.Resolve(schemaName, column.Name, package.UId);
		if (!fromDesigner) {
			warn($"Could not read whether binary column '{column.Name}' of schema '{schemaName}' is a File or a Binary "
				+ (resolveOnly
					? "column from the designer schema; the real call would bind it as Binary."
					: "column from the designer schema; it is bound as Binary."));
		}
		return column with { TemplateDataTypeValueUId = typeUId };
	}

	/// <summary>Lists the projected columns a save did not store.</summary>
	/// <param name="saved">The binding as it was read back after the save.</param>
	/// <param name="schema">The projection the save sent.</param>
	/// <returns>The names of the missing columns; empty when every column is stored.</returns>
	internal static List<string> MissingStoredColumns(StoredBindingShape saved, DataBindingDbSchema schema) =>
		schema.SchemaColumns
			.Where(column => !saved.Columns.Any(stored =>
				(stored.UId != Guid.Empty && stored.UId == column.UId)
				|| string.Equals(stored.Name, column.Name, StringComparison.OrdinalIgnoreCase)))
			.Select(column => column.Name)
			.ToList();
}
