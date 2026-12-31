using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that executes a raw EntitySchemaQuery (ESQ) SelectQuery against a Creatio environment
/// through the DataService <c>SelectQuery</c> endpoint, so AI callers can read Creatio data with a raw
/// ESQ query and also confirm that an ESQ filter is valid before saving it into a page.
/// </summary>
[McpServerToolType]
public sealed class ExecuteEsqTool(IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) {

	internal const string ToolName = "execute-esq";

	private const int DefaultTimeoutMs = 30_000;
	private const int MinTimeoutMs = 1_000;
	private const int MaxTimeoutMs = 120_000;
	internal const int MaxResponseSizeBytes = 200_000;
	internal const string ResultTooLargeErrorClass = "result-too-large";
	private const string QueryShapeExample =
		" Supply the SelectQuery in the 'query' argument; schema-name, columns and row-count are not top-level arguments. " +
		"Minimal clio-run call (replace <environment-name>):\n" +
		"{\"command\":\"execute-esq\",\"args\":{\"environment-name\":\"<environment-name>\",\n" +
		"\"query\":{\"rootSchemaName\":\"Contact\",\"operationType\":0,\"allColumns\":false,\"rowCount\":1," +
		"\"columns\":{\"items\":{\"Id\":{\"expression\":{\"expressionType\":0,\"columnPath\":\"Id\"}}}}}}}";

	/// <summary>Executes a raw ESQ SelectQuery and returns the resulting rows.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Run a raw EntitySchemaQuery (ESQ) SelectQuery against a Creatio environment and return the rows — to read " +
		"Creatio data, or to validate a widget/page filter before saving it. ESQ is a proprietary format that is " +
		"easy to mis-guess: call get-guidance for 'esq' and 'esq-filters' before composing a query. " +
		"A requested column whose columnPath does not resolve fails the call (success:false) instead of being " +
		"silently dropped from the rows. A query whose columns, filters or rowCount have the wrong shape (for example " +
		"columns as an array) or that carries non-SelectQuery parts (where, orderBy, ...) is refused, never run without " +
		"them; where the mapping is safe the equivalent query is returned in suggested-query. A filter tree Creatio cannot " +
		"build (a filter without filterType, an unknown filterType, a filter group (filterType 6) without 'items', for " +
		"example a comparison placed straight at the filters root, or a filter missing a member its kind needs) is " +
		"refused naming the offending path; a comparison goes inside a group's 'items'. A comparison sent next to a " +
		"group's 'items' is ignored by Creatio, so that query runs with a warning naming the path. A member clio does " +
		"not know runs, with a warning. Read-only: write SQL " +
		"(UPDATE, DELETE, ...) is refused. DataService responses larger than the fixed MCP-safe budget fail with " +
		"error-class=result-too-large; select explicit columns, lower rowCount, or page the query.")]
	public ExecuteEsqResponse Execute(
		[Description("Parameters: query, environment-name (required); timeout (optional).")]
		[Required]
		ExecuteEsqArgs args) =>
		Run(commandResolver, passthroughGuard, args, MaxResponseSizeBytes, suggestFileTwin: true);

	/// <summary>
	/// Validates the query, runs it and parses the rows. Shared with <see cref="ExecuteEsqToFileTool"/>, so the
	/// inline and the file path refuse the same queries and return the same rows.
	/// </summary>
	/// <param name="commandResolver">Resolves the environment-scoped client.</param>
	/// <param name="passthroughGuard">Tells whether the call needs an environment name.</param>
	/// <param name="args">The bound tool arguments.</param>
	/// <param name="maxResponseBytes">Largest UTF-8 DataService response accepted before result-too-large.</param>
	/// <param name="suggestFileTwin">Whether a result-too-large failure points at <see cref="ExecuteEsqToFileTool"/>.</param>
	/// <returns>The rows on success, or the failure.</returns>
	internal static ExecuteEsqResponse Run(
		IToolCommandResolver commandResolver, ICredentialPassthroughToolGuard passthroughGuard, ExecuteEsqArgs args,
		long maxResponseBytes, bool suggestFileTwin) {
		// Warnings found before a later step fails travel with that failure, so the agent fixes everything in one retry.
		List<string> warnings = [];
		try {
			// ENG-103025: SQL text, or the schema/columns/filters spread over the top level, is answered with the
			// exact shape and - where the mapping is trivially safe - the equivalent query, never executed.
			if (ExecuteEsqQueryHints.TryBuild(args.Query, args.ExtensionData) is { } hint) {
				return FromHint(hint);
			}
			if (!TryNormalizeQuery(args.Query, out JsonElement query, out string queryError)) {
				return ExecuteEsqResponse.Failure(queryError + QueryShapeExample);
			}
			if (!query.TryGetProperty("rootSchemaName", out JsonElement rootSchema)
				|| rootSchema.ValueKind != JsonValueKind.String
				|| string.IsNullOrWhiteSpace(rootSchema.GetString())) {
				return ExecuteEsqResponse.Failure(
					"query must be a SelectQuery object with a non-empty 'rootSchemaName'." + QueryShapeExample);
			}
			// QA ENG-103025: a SelectQuery whose columns are an array (or any part Creatio would silently ignore) ran and
			// returned Id-only rows. Refuse it, with the equivalent query where that is safe, instead of losing parts.
			ExecuteEsqQueryHints.Hint? shapeHint = ExecuteEsqQueryHints.CheckSelectQueryShape(query, args.ExtensionData,
				out IReadOnlyList<string> shapeWarnings);
			warnings.AddRange(shapeWarnings);
			if (shapeHint is not null) {
				return WithWarnings(FromHint(shapeHint), warnings);
			}
			// A filter tree the DataService cannot build (a comparison at the root of a group, a filter without
			// filterType, ...) is answered there with an opaque NullReferenceException or NotSupportedException.
			// Name the offending path and the working shape instead, before anything is sent. A buildable tree that
			// still loses a condition (a comparison next to a group's items) runs, with a warning.
			string? filterProblem = ExecuteEsqFilterValidator.Validate(query, out IReadOnlyList<string> filterWarnings);
			warnings.AddRange(filterWarnings);
			if (filterProblem is not null) {
				return WithWarnings(ExecuteEsqResponse.Failure(filterProblem), warnings);
			}
			if (passthroughGuard.IsTargetSiteMissing(args.EnvironmentName)) {
				return WithWarnings(ExecuteEsqResponse.Failure("environment-name is required."), warnings);
			}

			int timeout = args.Timeout is { } requested
				? Math.Clamp(requested, MinTimeoutMs, MaxTimeoutMs)
				: DefaultTimeoutMs;

			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			IApplicationClient client = commandResolver.Resolve<IApplicationClient>(options);
			IServiceUrlBuilder urlBuilder = commandResolver.Resolve<IServiceUrlBuilder>(options);

			string url = urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select);
			string responseJson = client.ExecutePostRequest(url, query.GetRawText(), timeout);
			bool responseIsTooLarge = responseJson.Length > maxResponseBytes
				|| Encoding.UTF8.GetByteCount(responseJson) > maxResponseBytes;
			if (responseIsTooLarge) {
				return WithWarnings(ExecuteEsqResponse.ResultTooLarge(maxResponseBytes, suggestFileTwin), warnings);
			}

			IReadOnlyList<string> requestedColumns = ExtractRequestedColumnAliases(query);
			string rootSchemaName = rootSchema.GetString() ?? string.Empty;
			return WithWarnings(ParseSelectQueryResponse(responseJson, requestedColumns, rootSchemaName), warnings);
		} catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) {
			// A timeout/cancellation is not a malformed-query problem, so it must not carry the
			// "you probably guessed the ESQ format wrong" recovery hint.
			return WithWarnings(ExecuteEsqResponse.FailureWithoutGuidance(
				$"SelectQuery request timed out or was canceled (timeout window {MinTimeoutMs}-{MaxTimeoutMs} ms). Increase 'timeout' or narrow the query, then retry."),
				warnings);
		} catch (Exception ex) {
			return WithWarnings(ExecuteEsqResponse.Failure(SensitiveErrorTextRedactor.Redact(ex.Message)), warnings);
		}
	}

	// A canonical query answers byte-for-byte as before: the field is set only when there is something to say.
	private static ExecuteEsqResponse WithWarnings(ExecuteEsqResponse response, List<string> warnings) =>
		warnings.Count == 0 ? response : response with { Warnings = warnings.ToList() };

	private static ExecuteEsqResponse FromHint(ExecuteEsqQueryHints.Hint hint) =>
		ExecuteEsqResponse.Failure(hint.Message + QueryShapeExample) with { SuggestedQuery = hint.SuggestedQuery };

	private static bool TryNormalizeQuery(JsonElement query, out JsonElement normalized, out string error) {
		error = string.Empty;
		switch (query.ValueKind) {
			case JsonValueKind.Object:
				normalized = query;
				return true;
			case JsonValueKind.String:
				// Tolerate a query passed as a JSON-encoded string.
				string raw = query.GetString() ?? string.Empty;
				try {
					using JsonDocument parsed = JsonDocument.Parse(raw);
					if (parsed.RootElement.ValueKind != JsonValueKind.Object) {
						normalized = default;
						error = "query string must contain a JSON SelectQuery object.";
						return false;
					}
					normalized = parsed.RootElement.Clone();
					return true;
				} catch (JsonException jsonEx) {
					normalized = default;
					error = SensitiveErrorTextRedactor.Redact($"query is not valid JSON: {jsonEx.Message}");
					return false;
				}
			default:
				normalized = default;
				error = "query must be a JSON SelectQuery object.";
				return false;
		}
	}

	private static ExecuteEsqResponse ParseSelectQueryResponse(
		string json, IReadOnlyList<string> requestedColumns, string rootSchemaName) {
		if (string.IsNullOrWhiteSpace(json)) {
			return ExecuteEsqResponse.Failure("SelectQuery returned an empty response.");
		}
		try {
			using JsonDocument doc = JsonDocument.Parse(json);
			JsonElement root = doc.RootElement;

			bool hasSuccess = root.TryGetProperty("success", out JsonElement successEl);
			bool successIsTrue = hasSuccess && successEl.ValueKind == JsonValueKind.True;
			bool hasRowsArray = root.TryGetProperty("rows", out JsonElement rowsEl)
				&& rowsEl.ValueKind == JsonValueKind.Array;

			if (TryDataServiceFailure(root, hasSuccess, successIsTrue, hasRowsArray, json) is { } failure) {
				return failure;
			}

			if (hasRowsArray) {
				// A column path that does not resolve is NOT always rejected by the server: a
				// success:true response can simply omit the unresolved alias from every row, which
				// would silently hand a caller rows that are missing a column it explicitly asked
				// for. Detect that here and fail loudly instead, mirroring odata-read's bad-$select
				// behavior so the caller can tell a requested column was invalid.
				string? unknownColumnError = DetectUnknownColumns(rowsEl, requestedColumns, rootSchemaName);
				if (unknownColumnError is not null) {
					return ExecuteEsqResponse.Failure(unknownColumnError);
				}
				return new ExecuteEsqResponse(true, null, rowsEl.GetArrayLength(), rowsEl.Clone());
			}

			// Succeeded but no rows array (e.g. a non-standard projection): return the whole body.
			return new ExecuteEsqResponse(true, null, null, root.Clone());
		} catch (Exception ex) {
			return ExecuteEsqResponse.Failure($"Failed to parse SelectQuery response: {SensitiveErrorTextRedactor.Redact(ex.Message)} | Response: {TruncateRedacted(json)}");
		}
	}

	/// <summary>
	/// Classifies a parsed SelectQuery body as a DataService failure envelope — either an explicit
	/// 'success' present-but-not-true value, or an error body that was NOT explicitly marked
	/// successful and carries no rows array (DataService <c>responseStatus</c>/<c>errorInfo</c>, or
	/// an ASP.NET error body). A response that explicitly reported <c>success:true</c> is never
	/// reclassified as an error here, even if it also carries a top-level responseStatus/Message
	/// (e.g. a non-row projection envelope). Returns <see langword="null"/> when neither shape
	/// applies.
	/// </summary>
	/// <remarks>
	/// REDACTED, like the parse-failure path in <see cref="ParseSelectQueryResponse"/>. Both returns
	/// here hand the caller a DataService error body — which routinely carries the request URI and
	/// host, and can carry a connection string — and that method already redacts the same
	/// <paramref name="json"/> in its own catch block. The asymmetry was not a decision: found
	/// by story 21's R-7 requirement, which asks whether any other untrusted text reaches a
	/// caller past the redactor.
	/// </remarks>
	private static ExecuteEsqResponse? TryDataServiceFailure(
		JsonElement root, bool hasSuccess, bool successIsTrue, bool hasRowsArray, string json) {
		bool explicitFailure = hasSuccess && !successIsTrue;
		bool unmarkedErrorBody = !successIsTrue && !hasRowsArray
			&& (root.TryGetProperty("responseStatus", out _)
				|| root.TryGetProperty("errorInfo", out _)
				|| root.TryGetProperty("ExceptionMessage", out _)
				|| root.TryGetProperty("Message", out _));
		if (!explicitFailure && !unmarkedErrorBody) {
			return null;
		}
		return ExecuteEsqResponse.Failure(ExtractErrorMessage(root) is { } errorMessage
			? SensitiveErrorTextRedactor.Redact(errorMessage)
			: TruncateRedacted(json));
	}

	/// <summary>
	/// Reads the result aliases requested in <c>query.columns.items</c>. Each key of the
	/// <c>items</c> map is the alias the SelectQuery projects each requested column under, so the
	/// same keys are expected to appear on every returned row.
	/// </summary>
	private static IReadOnlyList<string> ExtractRequestedColumnAliases(JsonElement query) {
		if (query.ValueKind != JsonValueKind.Object
			|| !query.TryGetProperty("columns", out JsonElement columns)
			|| columns.ValueKind != JsonValueKind.Object
			|| !columns.TryGetProperty("items", out JsonElement items)
			|| items.ValueKind != JsonValueKind.Object) {
			return [];
		}
		return items.EnumerateObject().Select(property => property.Name).ToList();
	}

	/// <summary>
	/// Returns a descriptive error when one or more explicitly requested column aliases are absent
	/// from the returned rows (the SelectQuery silently dropped an unresolved column path), or
	/// <c>null</c> when every requested alias is present (or detection is not possible).
	/// </summary>
	private static string? DetectUnknownColumns(
		JsonElement rowsEl, IReadOnlyList<string> requestedColumns, string rootSchemaName) {
		if (requestedColumns.Count == 0 || rowsEl.GetArrayLength() == 0) {
			// With no requested aliases to verify, or no row to inspect, a dropped column cannot be
			// distinguished from a legitimately empty result, so do not raise a false positive.
			return null;
		}

		HashSet<string> presentColumns = [];
		foreach (JsonElement row in rowsEl.EnumerateArray()) {
			if (row.ValueKind != JsonValueKind.Object) {
				// A non-object row (e.g. a scalar projection) cannot be inspected by alias.
				return null;
			}
			foreach (JsonProperty property in row.EnumerateObject()) {
				presentColumns.Add(property.Name);
			}
		}

		List<string> missingColumns = requestedColumns
			.Where(alias => !presentColumns.Contains(alias))
			.ToList();
		if (missingColumns.Count == 0) {
			return null;
		}

		string columnList = string.Join(", ", missingColumns.Select(alias => $"'{alias}'"));
		string schemaSuffix = string.IsNullOrWhiteSpace(rootSchemaName)
			? string.Empty
			: $" on schema '{rootSchemaName}'";
		string columnWord = missingColumns.Count == 1 ? "column" : "columns";
		return $"unknown {columnWord} {columnList}{schemaSuffix}: the requested column was not returned by the "
			+ "SelectQuery, which means its columnPath did not resolve. Verify the column path against the schema "
			+ "(get-entity-schema-properties / find-entity-schema) and read the 'esq' guidance for the columns shape.";
	}

	private static string? ExtractErrorMessage(JsonElement root) {
		// DataService SelectQuery failure shape: { "responseStatus": { "ErrorCode", "Message" }, "success": false }.
		if (root.TryGetProperty("responseStatus", out JsonElement responseStatus)
			&& responseStatus.ValueKind == JsonValueKind.Object
			&& responseStatus.TryGetProperty("Message", out JsonElement responseStatusMessage)
			&& responseStatusMessage.ValueKind == JsonValueKind.String) {
			string message = responseStatusMessage.GetString() ?? string.Empty;
			if (responseStatus.TryGetProperty("ErrorCode", out JsonElement errorCode)
				&& errorCode.ValueKind == JsonValueKind.String
				&& !string.IsNullOrWhiteSpace(errorCode.GetString())) {
				return $"{errorCode.GetString()}: {message}";
			}
			return message;
		}
		// DataService write/contract failure shape: { "errorInfo": { "message" } }.
		if (root.TryGetProperty("errorInfo", out JsonElement errorInfo)
			&& errorInfo.ValueKind == JsonValueKind.Object
			&& errorInfo.TryGetProperty("message", out JsonElement message2)
			&& message2.ValueKind == JsonValueKind.String) {
			return message2.GetString();
		}
		// ASP.NET error body.
		if (root.TryGetProperty("ExceptionMessage", out JsonElement exceptionMessage)
			&& exceptionMessage.ValueKind == JsonValueKind.String) {
			return exceptionMessage.GetString();
		}
		if (root.TryGetProperty("Message", out JsonElement plainMessage)
			&& plainMessage.ValueKind == JsonValueKind.String) {
			return plainMessage.GetString();
		}
		return null;
	}

	// REDACT FIRST, then truncate — the rule story 21 produced, applied where it is free to apply. Cutting
	// first can strip the context a pattern needs: a head cut inside a JWT leaves fewer than three segments
	// so JwtRegex stops matching, and a cut short of an authority slips past UriRegex, leaving the surviving
	// prefix verbatim. Unlike the worker stderr drain there is no liveness reason to bound before redacting
	// here — the body is already fully in memory — so the order is simply inverted and the class is closed
	// rather than made positionally safe.
	private static string TruncateRedacted(string value) => Truncate(SensitiveErrorTextRedactor.Redact(value));

	private static string Truncate(string value) =>
		value.Length > 500 ? value[..500] + "..." : value;
}

/// <summary>
/// Arguments for <see cref="ExecuteEsqTool"/>.
/// </summary>
public record ExecuteEsqArgs {
	/// <summary>The raw ESQ SelectQuery object to execute.</summary>
	[JsonPropertyName("query")]
	[Description(
		"Raw ESQ SelectQuery object (the same shape stored in page bodies and accepted by the DataService). " +
		"Must include 'rootSchemaName' and usually 'columns' (with an 'items' map) and/or 'filters'. " +
		"For a quick filter check, select a single COUNT(Id) aggregation column. See the 'esq' guidance for the envelope.")]
	[Required]
	public JsonElement Query { get; init; }

	/// <summary>Registered clio environment name; absent when the request brings its own credentials.</summary>
	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; }

	/// <summary>Request timeout in milliseconds (1000-120000, default 30000).</summary>
	[JsonPropertyName("timeout")]
	[Description("Request timeout in milliseconds. Range: 1000-120000. Default: 30000.")]
	public int? Timeout { get; init; }

	/// <summary>
	/// Top-level keys that bind to no declared argument - most often <c>sql</c>, <c>schema-name</c> or
	/// <c>columns</c>. Read only to answer a call that has no usable <c>query</c> (ENG-103025); a call that does
	/// carry one still ignores them, exactly as before.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Response returned by <see cref="ExecuteEsqTool"/>.
/// </summary>
public sealed record ExecuteEsqResponse(
	[property: JsonPropertyName("success")]
	[property: Description("Whether the SelectQuery executed successfully.")]
	bool Success,

	[property: JsonPropertyName("error")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Error message when success is false.")]
	string? Error,

	[property: JsonPropertyName("count")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Number of rows returned.")]
	int? Count,

	[property: JsonPropertyName("rows")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Rows returned by the SelectQuery.")]
	JsonElement? Rows,

	[property: JsonPropertyName("hint")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Recovery hint returned on failure, pointing to the ESQ guidance.")]
	string? Hint = null,

	[property: JsonPropertyName("error-class")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Stable failure classification. result-too-large means the DataService response exceeded the MCP-safe byte budget.")]
	string? ErrorClass = null,

	[property: JsonPropertyName("output-file")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Absolute path of the file the rows were written to. Present only on an execute-esq-to-file success.")]
	string? OutputFile = null,

	[property: JsonPropertyName("suggested-query")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Failure only: the SelectQuery equivalent of the SQL text or top-level columns the call carried, ready to resend as 'query'. It was NOT executed.")]
	JsonElement? SuggestedQuery = null,

	[property: JsonPropertyName("warnings")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Notes about the query as sent, e.g. a member clio does not know as a SelectQuery member (sent as is; Creatio may have ignored it), or a comparison sent next to a filter group's 'items', which Creatio ignores (capped, with a count of the rest). Also returned with a refusal or a failure. Omitted when there is nothing to say.")]
	IReadOnlyList<string>? Warnings = null) {

	/// <summary>
	/// Recovery hint attached to every failure so a caller that guessed the ESQ format is pointed at the guidance.
	/// </summary>
	internal const string GuidanceHint =
		"ESQ is a Creatio-specific JSON format that is easy to get wrong from general API knowledge. " +
		"If you have not already, call get-guidance for 'esq' and 'esq-filters' and follow their shapes before " +
		"composing or retrying this query (common mistakes: wrong expressionType/comparisonType enum values, " +
		"invented filter properties, and plain ISO date strings instead of JSON-encoded date values).";

	/// <summary>Creates a failure response carrying the ESQ guidance recovery hint.</summary>
	public static ExecuteEsqResponse Failure(string message) =>
		new(false, message, null, null, GuidanceHint);

	/// <summary>
	/// Creates a failure response without the ESQ-format guidance hint, for failures that are not
	/// about a mis-composed query (for example a timeout or cancellation).
	/// </summary>
	public static ExecuteEsqResponse FailureWithoutGuidance(string message) =>
		new(false, message, null, null, null);

	/// <summary>Creates a structured failure for a DataService response that exceeds the MCP-safe byte budget.</summary>
	/// <param name="maximumSizeBytes">Largest UTF-8 response the tool may return.</param>
	/// <param name="suggestFileTwin">Whether to name execute-esq-to-file as the way to keep every row.</param>
	public static ExecuteEsqResponse ResultTooLarge(long maximumSizeBytes, bool suggestFileTwin = false) =>
		new(
			false,
			$"SelectQuery result exceeds the {maximumSizeBytes} UTF-8 byte limit. "
			+ "Select explicit columns instead of allColumns, lower rowCount, or page with rowsOffset, then retry."
			+ (suggestFileTwin
				? $" When every row is needed, run the same query with {ExecuteEsqToFileTool.ToolName}, which writes the rows to a local file."
				: string.Empty),
			null,
			null,
			null,
			ExecuteEsqTool.ResultTooLargeErrorClass);
}
