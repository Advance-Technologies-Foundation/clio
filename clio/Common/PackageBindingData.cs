using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Common;

/// <summary>One cell of a bound row.</summary>
/// <param name="ColumnUId">The <c>SchemaColumnUId</c> as stored.</param>
/// <param name="Value">The value as text; <see langword="null"/> when the cell holds none.</param>
internal readonly record struct BindingCell(string ColumnUId, string Value);

/// <summary>
/// Reads the bound data of a package data binding (<c>SysPackageSchemaData.Data</c>:
/// <c>{"PackageData":[{"Row":[{"SchemaColumnUId":…,"Value":…},…]}]}</c>), as DataService returns it.
/// </summary>
internal static class PackageBindingData {

	/// <summary>The <c>BaseEntity.Id</c> column UId, which every bound row carries its key under.</summary>
	internal const string IdColumnUId = "ae0e45ca-c495-4fe7-a39d-3ab7278e1617";

	/// <summary>
	/// Whether the bound data has a row whose cells satisfy <paramref name="rowMatches"/>.
	/// </summary>
	/// <param name="data">The binding's <c>Data</c> column: JSON text, or base64 of it.</param>
	/// <param name="rowMatches">The test for one row's cells.</param>
	/// <returns>Whether a row matches; <see langword="null"/> when the data is missing or cannot be parsed, so a
	/// caller can list the binding as unverified instead of dropping it.</returns>
	internal static bool? AnyRow(string data, Func<IReadOnlyList<JsonElement>, bool> rowMatches) {
		string json = Decode(data);
		if (json is null) {
			return null;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(json);
			if (!document.RootElement.TryGetProperty("PackageData", out JsonElement packageData)
				|| packageData.ValueKind != JsonValueKind.Array) {
				return null;
			}
			return packageData.EnumerateArray()
				.Where(item => item.ValueKind == JsonValueKind.Object
					&& item.TryGetProperty("Row", out JsonElement cells) && cells.ValueKind == JsonValueKind.Array)
				.Any(item => rowMatches(item.GetProperty("Row").EnumerateArray().ToArray()));
		}
		//JsonDocument.Parse(string) throws ArgumentException, not JsonException, on a lone UTF-16 surrogate.
		catch (Exception ex) when (ex is JsonException or ArgumentException) {
			return null;
		}
	}

	/// <summary>
	/// Whether <paramref name="cell"/> belongs to the column <paramref name="columnUId"/> and its value satisfies
	/// <paramref name="valueMatches"/>.
	/// </summary>
	/// <param name="cell">One cell of a bound row.</param>
	/// <param name="columnUId">The column UId, compared case-insensitively.</param>
	/// <param name="valueMatches">The test for the cell's value as text.</param>
	internal static bool IsCell(JsonElement cell, string columnUId, Func<string, bool> valueMatches) =>
		cell.ValueKind == JsonValueKind.Object
		&& cell.TryGetProperty("SchemaColumnUId", out JsonElement column)
		&& string.Equals(column.ToString(), columnUId, StringComparison.OrdinalIgnoreCase)
		&& cell.TryGetProperty("Value", out JsonElement value)
		&& valueMatches(value.ToString());

	/// <summary>
	/// Reads every row of the bound data as column UId and value text pairs.
	/// </summary>
	/// <param name="data">The binding's <c>Data</c> column: JSON text, or base64 of it.</param>
	/// <param name="rows">The rows, in stored order; empty when the data could not be read.</param>
	/// <returns><see langword="false"/> when the data is missing or cannot be parsed, so a caller can treat the binding
	/// as unverified instead of empty.</returns>
	internal static bool TryReadRows(string data, out IReadOnlyList<IReadOnlyList<BindingCell>> rows) {
		rows = [];
		string json = Decode(data);
		if (json is null) {
			return false;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(json);
			if (!document.RootElement.TryGetProperty("PackageData", out JsonElement packageData)
				|| packageData.ValueKind != JsonValueKind.Array) {
				return false;
			}
			rows = packageData.EnumerateArray()
				.Where(item => item.ValueKind == JsonValueKind.Object
					&& item.TryGetProperty("Row", out JsonElement cells) && cells.ValueKind == JsonValueKind.Array)
				.Select(item => (IReadOnlyList<BindingCell>)item.GetProperty("Row").EnumerateArray()
					.Where(cell => cell.ValueKind == JsonValueKind.Object
						&& cell.TryGetProperty("SchemaColumnUId", out _))
					.Select(cell => new BindingCell(cell.GetProperty("SchemaColumnUId").ToString(),
						cell.TryGetProperty("Value", out JsonElement value) && value.ValueKind != JsonValueKind.Null
							? value.ToString()
							: null))
					.ToArray())
				.ToArray();
			return true;
		}
		//JsonDocument.Parse(string) throws ArgumentException, not JsonException, on a lone UTF-16 surrogate.
		catch (Exception ex) when (ex is JsonException or ArgumentException) {
			return false;
		}
	}

	/// <summary>Whether <paramref name="cell"/> is the <c>Id</c> cell holding <paramref name="rowId"/>.</summary>
	internal static bool IsIdCell(JsonElement cell, Guid rowId) =>
		IsCell(cell, IdColumnUId, value => Guid.TryParse(value, out Guid id) && id == rowId);

	private static string Decode(string data) {
		if (string.IsNullOrWhiteSpace(data)) {
			return null;
		}
		string trimmed = data.Trim().TrimStart('\uFEFF').TrimStart();
		if (trimmed.StartsWith('{')) {
			return trimmed;
		}
		try {
			return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(trimmed)).TrimStart('\uFEFF');
		}
		catch (FormatException) {
			return null;
		}
	}
}
