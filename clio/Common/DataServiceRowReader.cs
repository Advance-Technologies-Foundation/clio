using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Clio.Common;

/// <summary>How the filters of <see cref="IDataServiceRowReader.Select"/> compare a column with its value.</summary>
public enum RowFilterComparison {
	/// <summary>The column equals the value.</summary>
	Equal = 3,

	/// <summary>The column contains the value (a <c>LIKE '%value%'</c>).</summary>
	Contains = 11
}

/// <summary>How <see cref="IDataServiceRowReader.Select"/> reads the rows.</summary>
/// <param name="Comparison">How every filter compares; equality unless a caller needs a substring match.</param>
/// <param name="Deadline">
/// The time the caller's whole call may take; the request is cut to what is left of it. <see langword="null"/> for no limit.
/// </param>
public sealed record RowReadOptions(RowFilterComparison Comparison = RowFilterComparison.Equal,
	RequestDeadline Deadline = null);

/// <summary>
/// Reads rows through DataService <c>SelectQuery</c>, the raw rows as JSON objects keyed by
/// <see cref="DataServiceRow.ColumnAlias"/>. The one reader of the web service and Sub-agent tools, so the paged
/// process scan, the transient-failure retry and the redaction of a refusal exist once.
/// </summary>
public interface IDataServiceRowReader {
	/// <summary>Reads rows through DataService with comparison filters.</summary>
	/// <param name="rootSchemaName">The entity to read.</param>
	/// <param name="columns">Column paths to return.</param>
	/// <param name="equalFilters">
	/// Column path to value; all must match. <c>Id</c>, <c>UId</c> and paths ending in <c>.Id</c> or <c>.UId</c> are
	/// compared as unique identifiers, every other path as text.
	/// </param>
	/// <param name="rowCount">The page size, or -1 for all rows.</param>
	/// <param name="rowsOffset">Rows to skip.</param>
	/// <param name="orderColumn">The column to sort by, needed for stable paging.</param>
	/// <param name="options">How the rows are read; <see langword="null"/> for the defaults.</param>
	/// <returns>One JSON object per row.</returns>
	/// <exception cref="InvalidOperationException">The platform refused the read; the message is redacted.</exception>
	IReadOnlyList<JsonObject> Select(string rootSchemaName, IReadOnlyList<string> columns,
		IReadOnlyDictionary<string, string> equalFilters, int rowCount = -1, int rowsOffset = 0,
		string orderColumn = null, RowReadOptions options = null);

	/// <summary>
	/// Sends a whole <c>SelectQuery</c> body, for a filter <see cref="Select"/> cannot express, and re-sends it while
	/// the server answers with a transient failure; a read has no side effect to repeat.
	/// </summary>
	/// <param name="query">The whole <c>SelectQuery</c> body.</param>
	/// <param name="rootSchemaName">The entity read, for the refusal message.</param>
	/// <param name="deadline">The time the caller's whole call may take; the request is cut to what is left of it.</param>
	/// <returns>One JSON object per row.</returns>
	/// <exception cref="InvalidOperationException">The platform refused the read; the message is redacted.</exception>
	IReadOnlyList<JsonObject> Query(JsonObject query, string rootSchemaName, RequestDeadline deadline = null);
}

/// <summary>Reads the values of a row <see cref="IDataServiceRowReader"/> returned.</summary>
public static class DataServiceRow {
	/// <summary>The row key a selected column comes back under: a column path without its dots.</summary>
	/// <param name="columnPath">The column path as selected.</param>
	/// <returns>The key.</returns>
	public static string ColumnAlias(string columnPath) => columnPath.Replace(".", string.Empty);

	/// <summary>A selected column as text: a lookup's display value, any other value as written.</summary>
	/// <param name="row">The row.</param>
	/// <param name="columnPath">The column path as selected.</param>
	/// <returns>The text, or <see langword="null"/> when the column is absent or null.</returns>
	public static string Text(JsonObject row, string columnPath) =>
		row[ColumnAlias(columnPath)] switch {
			null => null,
			JsonValue value => value.ToString(),
			JsonObject lookup => lookup["displayValue"]?.ToString(),
			var other => other.ToJsonString()
		};

	/// <summary>A unique identifier column, or a lookup's value.</summary>
	/// <param name="row">The row.</param>
	/// <param name="columnPath">The column path as selected.</param>
	/// <returns>The identifier, or <see cref="Guid.Empty"/> when the column is absent or not one.</returns>
	public static Guid Id(JsonObject row, string columnPath) {
		JsonNode node = row[ColumnAlias(columnPath)];
		string text = node is JsonObject lookup ? lookup["value"]?.ToString() : node?.ToString();
		return Guid.TryParse(text, out Guid id) ? id : Guid.Empty;
	}

	/// <summary>An integer column.</summary>
	/// <param name="row">The row.</param>
	/// <param name="columnPath">The column path as selected.</param>
	/// <returns>The value, or <see langword="null"/> when the column is absent or not an integer.</returns>
	public static int? Int(JsonObject row, string columnPath) =>
		int.TryParse(Text(row, columnPath), out int value) ? value : null;

	/// <summary>A boolean column.</summary>
	/// <param name="row">The row.</param>
	/// <param name="columnPath">The column path as selected.</param>
	/// <returns>The value, or <see langword="null"/> when the column is absent or not a boolean.</returns>
	public static bool? Bool(JsonObject row, string columnPath) =>
		bool.TryParse(Text(row, columnPath), out bool value) ? value : null;
}

/// <inheritdoc cref="IDataServiceRowReader"/>
public sealed class DataServiceRowReader(IApplicationClient applicationClient, IServiceUrlBuilder urlBuilder)
	: CreatioServiceClient(applicationClient, urlBuilder), IDataServiceRowReader {

	/// <summary>The column of schema metadata, the one read that can be large.</summary>
	internal const string MetaDataColumn = "MetaData";

	/// <summary>A page of process metadata can take far longer than a lookup on a loaded stand.</summary>
	internal static readonly CreatioRequestOptions MetaDataRequestOptions = new() { TimeOut = 300_000, MaxAttempts = 1 };

	/// <summary>
	/// Any other read: the client's default timeout, so a hung stand fails a lookup in time. One attempt, since
	/// <see cref="Query"/> retries a transient failure itself.
	/// </summary>
	internal static readonly CreatioRequestOptions LookupRequestOptions = new() { MaxAttempts = 1 };

	/// <summary>The options for a query: the long timeout only when it selects schema metadata.</summary>
	internal static CreatioRequestOptions OptionsFor(JsonObject query) =>
		query?["columns"]?["items"] is JsonObject items && items.ContainsKey(MetaDataColumn)
			? MetaDataRequestOptions
			: LookupRequestOptions;

	/// <summary>Whether an equality filter on the column compares unique identifiers rather than text.</summary>
	internal static bool IsGuidColumn(string columnPath) =>
		columnPath is "Id" or "UId"
		|| columnPath.EndsWith(".Id", StringComparison.Ordinal)
		|| columnPath.EndsWith(".UId", StringComparison.Ordinal);

	/// <inheritdoc />
	public IReadOnlyList<JsonObject> Select(string rootSchemaName, IReadOnlyList<string> columns,
		IReadOnlyDictionary<string, string> equalFilters, int rowCount = -1, int rowsOffset = 0,
		string orderColumn = null, RowReadOptions options = null) {
		options ??= new RowReadOptions();
		var items = new JsonObject();
		foreach (string column in columns) {
			var item = new JsonObject {
				["expression"] = new JsonObject { ["expressionType"] = 0, ["columnPath"] = column }
			};
			if (column == orderColumn) {
				item["orderDirection"] = 1;
				item["orderPosition"] = 0;
			}
			items[DataServiceRow.ColumnAlias(column)] = item;
		}
		var filters = new JsonObject();
		foreach ((string column, string value) in equalFilters ?? new Dictionary<string, string>()) {
			// A unique identifier is DataValueType 0; every other filter here is on text (1).
			int dataValueType = IsGuidColumn(column) ? 0 : 1;
			filters[column] = new JsonObject {
				["filterType"] = 1, ["comparisonType"] = (int)options.Comparison, ["isEnabled"] = true, ["dataValueType"] = dataValueType,
				["leftExpression"] = new JsonObject { ["expressionType"] = 0, ["columnPath"] = column },
				["rightExpression"] = new JsonObject {
					["expressionType"] = 2,
					["parameter"] = new JsonObject { ["dataValueType"] = dataValueType, ["value"] = value }
				}
			};
		}
		var query = new JsonObject {
			["rootSchemaName"] = rootSchemaName,
			["operationType"] = 0,
			["allColumns"] = false,
			["rowCount"] = rowCount,
			["rowsOffset"] = rowsOffset,
			["isPageable"] = rowsOffset > 0 || rowCount > 0,
			["columns"] = new JsonObject { ["items"] = items },
			["filters"] = new JsonObject {
				["rootSchemaName"] = rootSchemaName, ["filterType"] = 6, ["logicalOperation"] = 0,
				["isEnabled"] = true, ["items"] = filters
			}
		};
		return Query(query, rootSchemaName, options.Deadline);
	}

	/// <inheritdoc />
	public IReadOnlyList<JsonObject> Query(JsonObject query, string rootSchemaName, RequestDeadline deadline = null) {
		SelectResponse response = Clio.Package.SelectQueryHelper.SendWithTransientRetry(
			() => PostAndDeserialize<SelectResponse>(ServiceUrlBuilder.KnownRoute.Select, query,
				OptionsFor(query) with { Deadline = deadline }),
			answer => answer is { Success: false }
				&& Clio.Package.SelectQueryHelper.IsTransientServerFailure(answer.ErrorInfo?.Message, string.Empty));
		if (response is not { Success: true }) {
			// The platform's errorInfo carries a stack trace and can echo request values.
			string message = response?.ErrorInfo?.Message;
			throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
				? $"The platform refused to read {rootSchemaName}."
				: $"The platform refused to read {rootSchemaName}: {SensitiveErrorTextRedactor.Redact(message)}");
		}
		return response.Rows?.OfType<JsonObject>().ToList() ?? [];
	}

	private sealed class SelectResponse {
		[JsonPropertyName("success")] public bool Success { get; init; }
		[JsonPropertyName("errorInfo")] public SelectErrorInfo ErrorInfo { get; init; }
		[JsonPropertyName("rows")] public JsonArray Rows { get; init; }
	}

	private sealed class SelectErrorInfo {
		[JsonPropertyName("message")] public string Message { get; init; }
	}
}
