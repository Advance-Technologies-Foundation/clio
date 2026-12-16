using System;
using System.Collections.Generic;
using Clio.Command.EntitySchemaDesigner;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Tells File from Binary before column types are compared. The merged read reports both as Binary
/// (docs/knowledge/Command/runtime-type-13-does-not-tell-file-from-binary.md), so a File column would look like one
/// of another type each time the request that created it is sent again.
/// </summary>
internal static class FileColumnTypes {

	/// <summary>
	/// Returns <paramref name="columns"/> with the stored type of each File or Binary column that
	/// <paramref name="requested"/> names with a type. A column the package's own read doesn't show gets no type, which compares
	/// as equal: the merged read is no proof of another type.
	/// </summary>
	/// <param name="columns">The columns of the merged read.</param>
	/// <param name="requested">The columns about to be compared, as (name, type).</param>
	/// <param name="readPackageColumns">Reads the columns of the package's own schema; called at most once, and only
	/// when a File or Binary column exists and is named with a type.</param>
	internal static IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> WithStoredTypes(
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> columns,
		IEnumerable<(string? Name, string? Type)> requested,
		Func<IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo>> readPackageColumns) {
		List<EntitySchemaPropertyColumnInfo> ambiguous = [];
		foreach ((string? name, string? type) in requested) {
			if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(type)
				&& columns.TryGetValue(name.Trim(), out EntitySchemaPropertyColumnInfo? column)
				&& EntitySchemaDesignerSupport.IsFileOrBinaryTypeName(column.Type)) {
				ambiguous.Add(column);
			}
		}
		if (ambiguous.Count == 0) {
			return columns;
		}
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> packageColumns = readPackageColumns();
		Dictionary<string, EntitySchemaPropertyColumnInfo> refined = new(columns, StringComparer.OrdinalIgnoreCase);
		foreach (EntitySchemaPropertyColumnInfo column in ambiguous) {
			packageColumns.TryGetValue(column.Name, out EntitySchemaPropertyColumnInfo? stored);
			refined[column.Name] = column with { Type = stored?.Type };
		}
		return refined;
	}
}
