using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using CommandLine;

namespace Clio.Command;

/// <summary>Options for a single bounded DataService batch.</summary>
[Verb("execute-dataservice-batch", HelpText = "Write explicit records through native DataService batches")]
public sealed class DataServiceBatchOptions : RemoteCommandOptions {
	/// <summary>JSON file containing an array of explicit operations.</summary>
	[Option("input", Required = true, HelpText = "JSON operations file (1–100 operations, at most 200000 UTF-8 bytes)")]
	public string Input { get; set; }
}

/// <summary>A typed DataService scalar value.</summary>
[RefusesUnknownKeys]
public sealed record DataServiceBatchValue(
	[property: JsonPropertyName("data-value-type")] int DataValueType,
	[property: JsonPropertyName("value")] JsonElement Value) {
	/// <summary>The keys of the input a typed value does not take, such as a column put inside another column's value.</summary>
	[JsonExtensionData]
	public IDictionary<string, JsonElement> UnknownKeys { get; init; }
}

/// <summary>One insert, update or delete targeting an explicit record UUID.</summary>
[RefusesUnknownKeys]
public sealed record DataServiceBatchOperation(
	[property: JsonPropertyName("operation")] string Operation,
	[property: JsonPropertyName("schema-name")] string SchemaName,
	[property: JsonPropertyName("record-id")] Guid RecordId,
	[property: JsonPropertyName("values")] Dictionary<string, DataServiceBatchValue> Values = null) {
	/// <summary>
	/// The keys of the input an operation does not take, such as a column put next to <c>values</c>. The serializer drops
	/// them without a word when nothing collects them; a batch that has any is refused whole, before any request.
	/// </summary>
	[JsonExtensionData]
	public IDictionary<string, JsonElement> UnknownKeys { get; init; }
}

/// <summary>Native outcome correlated to a zero-based input index.</summary>
public sealed record DataServiceBatchItemResult(
	[property: JsonPropertyName("index")] int Index,
	[property: JsonPropertyName("record-id")] Guid RecordId,
	[property: JsonPropertyName("state")] string State,
	[property: JsonPropertyName("rows-affected")] int? RowsAffected,
	[property: JsonPropertyName("error")] string Error) {
	/// <summary>Safe per-item write context and side-effect uncertainty.</summary>
	[JsonPropertyName("diagnostic"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DataWriteDiagnostic Diagnostic { get; init; }
}

/// <summary>Batch outcomes without an atomicity or independent-readback claim.</summary>
public sealed record DataServiceBatchResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("completed-count")] int CompletedCount,
	[property: JsonPropertyName("failed-count")] int FailedCount,
	[property: JsonPropertyName("unknown-count")] int UnknownCount,
	[property: JsonPropertyName("items")] IReadOnlyList<DataServiceBatchItemResult> Items,
	[property: JsonPropertyName("next-step")] string NextStep);

/// <summary>Validates and submits native batches without replay.</summary>
public interface IDataServiceBatchService {
	/// <summary>Submits 1–100 explicit operations once and correlates native outcomes.</summary>
	/// <param name="operations">The operations, in the order they are sent.</param>
	/// <param name="partFinished">Called after each part with a short line saying how far the call got.</param>
	/// <param name="spentBeforeStart">Time the call has already used before this method, such as waiting for the
	/// tenant lock; it comes off the budget.</param>
	/// <param name="cancellationToken">Checked before each part; once cancelled, no further part is sent.</param>
	DataServiceBatchResult Execute(IReadOnlyList<DataServiceBatchOperation> operations,
		Action<string> partFinished = null, TimeSpan spentBeforeStart = default,
		CancellationToken cancellationToken = default);
}

/// <summary>CLI and MCP command entry point for native batch writes.</summary>
public sealed class DataServiceBatchCommand(IDataServiceBatchService service, IFileSystem files, ILogger logger)
	: Command<DataServiceBatchOptions> {
	/// <summary>Executes an already decoded operation list.</summary>
	public DataServiceBatchResult ExecuteBatch(IReadOnlyList<DataServiceBatchOperation> operations,
		Action<string> partFinished = null, TimeSpan spentBeforeStart = default,
		CancellationToken cancellationToken = default) =>
		service.Execute(operations, partFinished, spentBeforeStart, cancellationToken);
	/// <inheritdoc />
	public override int Execute(DataServiceBatchOptions options) {
		try {
			if (files.GetFileSize(options.Input) > DataServiceBatchService.MaximumBytes) {
				throw new ArgumentException("Input exceeds the 200000-byte limit.");
			}
			string input = files.ReadAllText(options.Input);
			if (Encoding.UTF8.GetByteCount(input) > DataServiceBatchService.MaximumBytes) {
				throw new ArgumentException("Input exceeds the 200000-byte limit.");
			}
			DataServiceBatchResult result = ExecuteBatch(JsonSerializer.Deserialize<DataServiceBatchOperation[]>(input));
			logger.WriteInfo(JsonSerializer.Serialize(result));
			return result.Success ? 0 : 1;
		} catch (Exception exception) {
			logger.WriteError(SensitiveErrorTextRedactor.RedactUntrustedOrNull(exception.Message));
			return 1;
		}
	}
}

/// <summary>Uses native continuation and query IDs to preserve per-record outcomes.</summary>
/// <remarks>
/// <para>
/// The operations go in parts of <see cref="PartSize"/>, one native BatchQuery each, in input order, inside one call
/// budget. Each part keeps the native per-item behaviour (continueIfError: an item that fails does not stop the rest of
/// its part, and the next part is still sent). Only a part with no usable answer stops the call: its rows are unknown,
/// and the rows after it are not sent, because they may refer to rows of the unknown part.
/// </para>
/// <para>
/// A site keeps working on a request after the client stops waiting, so one slow request (records that start
/// business processes) used to make every row unknown while the site went on saving them. A part bounds what one
/// timeout leaves unknown.
/// </para>
/// <para>
/// The call answers within the client's wait, which clio's response deadline names
/// (<c>CLIO_MCP_RESPONSE_DEADLINE_SECONDS</c>, 45 s by default, so a client that gives up at 60 s still gets the
/// per-row report): the budget is that deadline less <see cref="DeadlineMargin"/>, at most <see cref="MaximumBudget"/>
/// and at least <see cref="MinimumBudget"/>. The tool runs in a per-call worker, which gets no deadline override
/// (<c>McpWorkerEnvironment.ComposeChildEnvironment</c>), so there the budget is the default 40 s, well inside the
/// 120 s after which the parent kills the worker; a raised deadline applies where the tool runs in the host. The
/// budget is counted from the tool's entry, so the wait for the tenant lock comes off it. A part starts only while
/// max(<see cref="PartStartFloor"/>, <see cref="PartStartShare"/> of the budget) is left; for part 1 that is capped at
/// the budget less 1 s, so a short budget still writes. A part waits at most <see cref="PartTimeoutCap"/> or what is
/// left less <see cref="PartReserve"/>, and the read-back waits at most <see cref="ReadBackCap"/> or what is left. A
/// re-login runs outside these waits; the reserve absorbs it. A cancelled call sends no further part.
/// </para>
/// </remarks>
/// <param name="client">The client the batches and the read-back go through.</param>
/// <param name="urls">Builds the service URLs.</param>
/// <param name="time">The clock the budget is measured on; the system clock when <see langword="null"/>.</param>
/// <param name="responseDeadline">The client's wait; clio's response deadline when <see langword="null"/>.</param>
public sealed class DataServiceBatchService(IApplicationClient client, IServiceUrlBuilder urls, TimeProvider time = null,
	TimeSpan? responseDeadline = null)
	: IDataServiceBatchService {
	internal const int MaximumBytes = 200_000;
	internal const int PartSize = 20;
	internal static readonly TimeSpan MaximumBudget = TimeSpan.FromSeconds(100);
	internal static readonly TimeSpan MinimumBudget = TimeSpan.FromSeconds(15);
	internal static readonly TimeSpan DeadlineMargin = TimeSpan.FromSeconds(5);
	internal static readonly TimeSpan PartTimeoutCap = TimeSpan.FromSeconds(60);
	internal static readonly TimeSpan PartReserve = TimeSpan.FromSeconds(10);
	internal static readonly TimeSpan PartStartFloor = TimeSpan.FromSeconds(20);
	internal const double PartStartShare = 0.3;
	internal static readonly TimeSpan ReadBackCap = TimeSpan.FromSeconds(10);
	private const string Completed = "completed";
	private const string Failed = "failed";
	private const string Unknown = "unknown";
	private const string InsertOperation = "insert";
	private const string Advice = "Rows go in parts of 20, each part at most once, without retry; rows marked not sent were not submitted. Continuation is enabled; atomicity is not guaranteed. Results are native acknowledgements, not independent readback. Verify affected records before resubmitting unknown items. Use native sequence enrollment for lifecycle changes.";
	private const string NotSentAdvice = "Nothing was sent for this row. Send it again, with the same record-id.";
	private const string NotSentAfterUnknownAdvice =
		"Nothing was sent for this row. Send it again, with the same record-id, once the unknown rows are settled.";
	private readonly TimeProvider _time = time ?? TimeProvider.System;
	private readonly TimeSpan _budget =
		ResolveBudget(responseDeadline ?? Clio.Command.McpServer.Tools.McpProgressHeartbeat.DefaultResponseDeadline);

	/// <summary>The call budget for a client that waits <paramref name="responseDeadline"/>.</summary>
	internal static TimeSpan ResolveBudget(TimeSpan responseDeadline) {
		long budgetTicks = (responseDeadline - DeadlineMargin).Ticks;
		return TimeSpan.FromTicks(Math.Clamp(budgetTicks, MinimumBudget.Ticks, MaximumBudget.Ticks));
	}

	// A part needs room for a useful wait and the reserve: 20 s at least, more with a longer budget (30 s at 100 s).
	private TimeSpan PartStartMinimum => Max(PartStartFloor, _budget * PartStartShare);

	/// <inheritdoc />
	public DataServiceBatchResult Execute(IReadOnlyList<DataServiceBatchOperation> operations,
		Action<string> partFinished = null, TimeSpan spentBeforeStart = default,
		CancellationToken cancellationToken = default) {
		if (operations is null || operations.Count is < 1 or > 100) {
			throw new ArgumentException("Provide 1–100 explicit operations.");
		}
		EnsureKnownKeys(operations);
		foreach (DataServiceBatchOperation operation in operations) {
			Validate(operation);
		}
		Guid[] queryIds = operations.Select(_ => Guid.NewGuid()).ToArray();
		JsonNode[] queries = operations.Select((operation, index) => BuildQuery(operation, queryIds[index])).ToArray();
		// The whole batch is checked once, before anything is sent, as the single request was: a part is smaller.
		if (Encoding.UTF8.GetByteCount(BuildBody(queries, 0, queries.Length)) > MaximumBytes) {
			throw new ArgumentException("Encoded batch exceeds the 200000-byte limit.");
		}
		long started = _time.GetTimestamp();
		TimeSpan Left() => _budget - spentBeforeStart - _time.GetElapsedTime(started);
		var run = new BatchRun(operations, queries, queryIds);
		int partCount = (operations.Count + PartSize - 1) / PartSize;
		string notSentReason = null;
		(int First, int Count)? unknownPart = null;
		for (int part = 0; part < partCount; part++) {
			int first = part * PartSize;
			int count = Math.Min(PartSize, operations.Count - first);
			notSentReason ??= ReasonNotToStart(part, Left(), spentBeforeStart, cancellationToken);
			if (notSentReason is not null) {
				MarkNotSent(run, first, count, notSentReason,
					unknownPart is null ? NotSentAdvice : NotSentAfterUnknownAdvice);
				continue;
			}
			TimeSpan timeout = Min(PartTimeoutCap, Left() - PartReserve);
			Array.Fill(run.Sent, true, first, count);
			string unsettled = SendPart(run, first, count, timeout, part + 1);
			if (unsettled is null) {
				partFinished?.Invoke($"part {part + 1} of {partCount} answered (rows {first + 1}-{first + count})");
				continue;
			}
			unknownPart = (first, count);
			notSentReason = $"not sent: part {part + 1} {unsettled} before it; "
				+ "send it again after the unknown rows are settled";
			partFinished?.Invoke($"part {part + 1} of {partCount} left rows unknown; the rows after it are not sent");
		}
		// A cancelled caller no longer waits for the answer, so the read-back is skipped and its rows stay unknown.
		if (unknownPart is (int unknownFirst, int unknownCount) && !cancellationToken.IsCancellationRequested) {
			ReadBackInserts(run, unknownFirst, unknownCount, Left);
		}
		DataServiceBatchItemResult[] results = WithDiagnostics(run);
		int completed = results.Count(item => item.State == Completed);
		int failed = results.Count(item => item.State == Failed);
		return new(completed == operations.Count, completed, failed, results.Length - completed - failed, results, Advice);
	}

	// Why part number part (0-based) is not sent, or null when it may start. It is asked only while no earlier part
	// left rows unknown, so its reasons send the row again without waiting for anything.
	private string ReasonNotToStart(int part, TimeSpan left, TimeSpan spentBeforeStart,
		CancellationToken cancellationToken) {
		if (cancellationToken.IsCancellationRequested) {
			return $"not sent: the call was cancelled before part {part + 1}; send it again";
		}
		// Part 1 needs the same room as any part, capped at the budget less 1 s: a short budget still writes and never
		// answers "not sent" for every row, and a part never starts with a wait too short for rows that start
		// processes.
		TimeSpan startMinimum = part == 0 ? Min(PartStartMinimum, _budget - TimeSpan.FromSeconds(1)) : PartStartMinimum;
		if (left >= startMinimum) {
			return null;
		}
		return part == 0 && spentBeforeStart > TimeSpan.Zero
			? $"not sent: waiting {spentBeforeStart.TotalSeconds:0} s for another call on this environment left too "
				+ $"little of the call's {_budget.TotalSeconds:0} s budget for part 1; send it again"
			: $"not sent: the call's {_budget.TotalSeconds:0} s budget ran out before part {part + 1}; send it again";
	}

	private static void MarkNotSent(BatchRun run, int first, int count, string reason, string advice) {
		for (int index = first; index < first + count; index++) {
			run.Results[index] = new(index, run.Operations[index].RecordId, Failed, null, reason);
			run.RowAdvice[index] = advice;
		}
	}

	private static DataServiceBatchItemResult[] WithDiagnostics(BatchRun run) =>
		run.Results.Select(item => {
			DataServiceBatchOperation operation = run.Operations[item.Index];
			DataWriteDiagnostic diagnostic = DataWriteDiagnostic.Create(operation.Operation, operation.SchemaName,
				item.Index, run.Sent[item.Index], run.Answered[item.Index], item.State == Completed, item.Error);
			return item with {
				Diagnostic = run.RowAdvice[item.Index] is { } text ? diagnostic with { RetryAdvice = text } : diagnostic
			};
		}).ToArray();

	// One call's operations, their encoded queries and what is known about each row so far.
	private sealed class BatchRun(IReadOnlyList<DataServiceBatchOperation> operations, JsonNode[] queries,
		Guid[] queryIds) {
		public IReadOnlyList<DataServiceBatchOperation> Operations { get; } = operations;
		public JsonNode[] Queries { get; } = queries;
		public Guid[] QueryIds { get; } = queryIds;
		public DataServiceBatchItemResult[] Results { get; } = new DataServiceBatchItemResult[operations.Count];
		public bool[] Sent { get; } = new bool[operations.Count];
		public bool[] Answered { get; } = new bool[operations.Count];
		public string[] RowAdvice { get; } = new string[operations.Count];
	}

	// Sends one part and records its rows. Answers null when every row of the part is settled, otherwise what left rows
	// unknown ("timed out", "got no usable answer", "was answered without N of its rows"); the call then sends no
	// further part.
	private string SendPart(BatchRun run, int first, int count, TimeSpan timeout, int partNumber) {
		IReadOnlyList<DataServiceBatchOperation> partOperations = run.Operations.Skip(first).Take(count).ToArray();
		Guid[] partIds = run.QueryIds.Skip(first).Take(count).ToArray();
		bool responseReceived = false;
		try {
			string response = client.ExecuteNonReplayablePostRequest(urls.Build(ServiceUrlBuilder.KnownRoute.BatchQuery),
				BuildBody(run.Queries, first, count), (int)timeout.TotalMilliseconds, 1, 1);
			responseReceived = true;
			if (Encoding.UTF8.GetByteCount(response) > MaximumBytes) {
				throw new InvalidOperationException("Batch response exceeded the 200000-byte limit.");
			}
			using JsonDocument document = JsonDocument.Parse(response);
			DataServiceBatchItemResult[] partResults = ReadResults(document.RootElement, partOperations, partIds);
			foreach (DataServiceBatchItemResult item in partResults) {
				run.Results[first + item.Index] = item with { Index = first + item.Index };
				run.Answered[first + item.Index] = true;
			}
			int missing = partResults.Count(item => item.State == Unknown);
			return missing == 0 ? null : $"was answered without {missing} of its rows";
		} catch (Exception exception) {
			bool timedOut = !responseReceived && IsTimeout(exception);
			string error = timedOut
				? $"No answer from the site within {timeout.TotalSeconds:0} s for part {partNumber} (rows {first + 1}-{first + count}). "
					+ "The site may still be writing these rows."
				: SensitiveErrorTextRedactor.RedactUntrustedOrNull(exception.Message) ?? "Batch response unavailable.";
			for (int index = first; index < first + count; index++) {
				run.Results[index] = new(index, run.Operations[index].RecordId, Unknown, null, error);
				run.Answered[index] = responseReceived;
				if (timedOut) {
					run.RowAdvice[index] = "The site may still be writing this row. Wait until it stops, then read the rows back "
						+ "before resubmitting; resend only what is missing, with the same record-id. No automatic retry was made.";
				}
			}
			return timedOut ? "timed out" : "got no usable answer";
		}
	}

	// After a part that left rows unknown (no answer, or an answer without them): one select per object, Id in the part's insert ids. A row found is on the
	// site; that does not prove this call wrote it (a resend of an already-saved row fails as a duplicate and is then
	// found too), and the text says so. A row not found stays unknown: the site may still be writing it. A select that
	// fails or times out leaves its rows unknown.
	private void ReadBackInserts(BatchRun run, int first, int count, Func<TimeSpan> left) {
		IReadOnlyList<DataServiceBatchOperation> operations = run.Operations;
		DataServiceBatchItemResult[] results = run.Results;
		string[] advice = run.RowAdvice;
		IEnumerable<IGrouping<string, int>> bySchema = Enumerable.Range(first, count)
			.Where(index => operations[index].Operation == InsertOperation && results[index].State == Unknown)
			.GroupBy(index => operations[index].SchemaName, StringComparer.Ordinal);
		foreach (IGrouping<string, int> group in bySchema) {
			TimeSpan timeout = Min(ReadBackCap, left());
			if (timeout <= TimeSpan.Zero) {
				return;
			}
			HashSet<Guid> found;
			try {
				string[] ids = group.Select(index => operations[index].RecordId.ToString()).ToArray();
				object query = SelectQueryHelper.BuildSelectQueryWithInFilter(group.Key,
					[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")], "Id", ids, 0, ids.Length);
				// Non-replayable: a re-login replay would wait a second time, past the read-back's share of the budget.
				string response = client.ExecuteNonReplayablePostRequest(urls.Build(ServiceUrlBuilder.KnownRoute.Select),
					JsonSerializer.Serialize(query), (int)timeout.TotalMilliseconds, 1, 1);
				found = ReadIds(response);
			} catch (Exception) {
				continue;
			}
			foreach (int index in group.Where(index => found.Contains(operations[index].RecordId))) {
				results[index] = results[index] with {
					State = Completed,
					Error = "The site's answer did not settle this row, but a read-back found this record on the site. "
						+ "That shows the row exists, not that this call wrote it."
				};
				advice[index] = "Found by a read-back; do not resend this row.";
			}
		}
	}

	private static HashSet<Guid> ReadIds(string response) {
		using JsonDocument document = JsonDocument.Parse(response);
		JsonElement root = document.RootElement;
		if (!root.TryGetProperty("success", out JsonElement success) || success.ValueKind != JsonValueKind.True
			|| !root.TryGetProperty("rows", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array) {
			// An answer that is not a successful select finds nothing: its rows stay unknown.
			return [];
		}
		HashSet<Guid> ids = [];
		foreach (JsonElement row in rows.EnumerateArray()) {
			if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("Id", out JsonElement id)
				&& id.ValueKind == JsonValueKind.String && id.TryGetGuid(out Guid parsed)) {
				ids.Add(parsed);
			}
		}
		return ids;
	}

	private static string BuildBody(JsonNode[] queries, int first, int count) {
		JsonArray items = [];
		foreach (JsonNode query in queries.Skip(first).Take(count)) {
			items.Add(query.DeepClone());
		}
		return new JsonObject { ["items"] = items, ["continueIfError"] = true }.ToJsonString();
	}

	// An HttpClient timeout surfaces as a TaskCanceledException, often wrapped ("One or more errors occurred. (A task
	// was canceled.)").
	// The request is not tied to the caller's token: a cancel takes effect between parts and never aborts a part in
	// flight, whose rows would be left unknown either way. A cancellation the client throws is therefore its own
	// timeout.
	private static bool IsTimeout(Exception exception) {
		for (Exception current = exception; current is not null; current = current.InnerException) {
			if (current is OperationCanceledException or TimeoutException) {
				return true;
			}
			if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsTimeout)) {
				return true;
			}
		}
		return false;
	}

	private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;

	private static TimeSpan Max(TimeSpan left, TimeSpan right) => left > right ? left : right;

	/// <summary>
	/// Refuses a batch in which any operation, or a typed value in its <c>values</c>, has a key it does not take. The
	/// message names the place by the operation's zero-based index, the same one the results use, and the keys; never a value.
	/// </summary>
	/// <param name="operations">The decoded operations.</param>
	/// <exception cref="ArgumentException">An operation has an unknown key.</exception>
	internal static void EnsureKnownKeys(IReadOnlyList<DataServiceBatchOperation> operations) {
		// Every place is counted, but at most MaxEchoedKeys keys are rendered in all: the MCP input is not bounded here,
		// and a caller told of only some of the keys would fix those, send again and be refused again.
		(string Place, string Key)[] keys = operations
			.SelectMany((operation, index) => UnknownKeysOf(operation)
				.SelectMany(item => item.Keys.Keys.Select(key => ($"operations[{index}]{item.Place}", key))))
			.ToArray();
		if (keys.Length == 0) {
			return;
		}
		string shown = string.Join("; ", keys.Take(McpToolArgumentSupport.MaxEchoedKeys)
			.GroupBy(item => item.Place, StringComparer.Ordinal)
			.Select(place => $"{place.Key} has " + string.Join(", ",
				place.Select(item => $"'{McpToolArgumentSupport.DescribeCallerKey(item.Key)}'"))));
		int hidden = keys.Length - McpToolArgumentSupport.MaxEchoedKeys;
		// The advice comes first: the CLI cuts a long message at its end.
		throw new ArgumentException("Nothing was sent: an operation takes only operation, schema-name, record-id and "
			+ "values, and a value only data-value-type and value; put column values inside values. Unknown keys: " + shown
			+ (hidden > 0 ? $"; and {hidden} more." : "."));
	}

	private static IEnumerable<(string Place, IDictionary<string, JsonElement> Keys)> UnknownKeysOf(DataServiceBatchOperation operation) {
		if (operation?.UnknownKeys is { Count: > 0 } keys) {
			yield return (string.Empty, keys);
		}
		foreach ((string column, DataServiceBatchValue value) in operation?.Values ?? []) {
			if (value?.UnknownKeys is { Count: > 0 } valueKeys) {
				yield return ($".values.{McpToolArgumentSupport.DescribeCallerKey(column)}", valueKeys);
			}
		}
	}


	private static void Validate(DataServiceBatchOperation operation) {
		if (operation is null || operation.RecordId == Guid.Empty || !IsIdentifier(operation.SchemaName)
			|| operation.Operation is not (InsertOperation or "update" or "delete")) {
			throw new ArgumentException("Each operation needs insert/update/delete, a schema-name and a non-empty record-id.");
		}
		int count = operation.Values?.Count ?? 0;
		if (operation.Operation == "delete" ? count != 0 : count is < 1 or > 50) {
			throw new ArgumentException("Insert/update require 1–50 values; delete accepts no values.");
		}
		if ((operation.Values ?? []).Any(pair => !IsIdentifier(pair.Key) || pair.Key.Equals("Id", StringComparison.OrdinalIgnoreCase)
			|| pair.Value is null)) {
			throw new ArgumentException(InvalidValueMessage);
		}
		foreach (var pair in operation.Values ?? []) {
			if (IsDateOrTime(pair.Value.DataValueType) && !IsDateOrTimeValue(pair.Value.Value)) {
				//Refused here, before the request: DataService would answer a number or an object under a date type with a parse error.
				string typeName = pair.Value.DataValueType switch { 8 => "Date", 9 => "Time", _ => "DateTime" };
				throw new ArgumentException(
					$"Column '{pair.Key}' value of JSON kind {pair.Value.Value.ValueKind} is not valid for data type '{typeName}' "
					+ $"(data-value-type {pair.Value.DataValueType}). Pass it as a non-empty string, for example \"2026-01-31T09:00:00.000\", or null.");
			}
			if (!IsScalar(pair.Value)) {
				throw new ArgumentException(InvalidValueMessage);
			}
		}
	}

	private const string InvalidValueMessage = "Values require column identifiers other than Id and compatible scalar DataService types (0–12).";

	private static bool IsDateOrTime(int dataValueType) => dataValueType is 7 or 8 or 9;

	private static bool IsDateOrTimeValue(JsonElement element) {
		if (element.ValueKind == JsonValueKind.Null) { return true; }
		if (element.ValueKind != JsonValueKind.String || !TryGetText(element, out string text)) { return false; }
		return ReadJsonStringLiteral(text, out _, out string inner) ? !string.IsNullOrWhiteSpace(inner) : !string.IsNullOrWhiteSpace(text);
	}

	/// <summary>
	/// Reads the text of a JSON string element; <c>false</c> when it cannot be decoded (an escaped lone surrogate
	/// such as <c>\uD800</c> makes <see cref="JsonElement.GetString"/> throw).
	/// </summary>
	private static bool TryGetText(JsonElement element, out string text) {
		try {
			text = element.GetString();
			return true;
		} catch (InvalidOperationException) {
			text = null;
			return false;
		}
	}

	/// <summary>
	/// Tells whether <paramref name="text"/>, without the whitespace around it, is itself a JSON string literal:
	/// it starts and ends with a double quote and parses as one JSON string.
	/// </summary>
	/// <param name="text">The caller's value.</param>
	/// <param name="literal">The trimmed literal, the form that is forwarded to DataService.</param>
	/// <param name="inner">
	/// The text inside the literal; <c>null</c> when the literal cannot be decoded (an escaped lone surrogate), which
	/// validation refuses like an empty value.
	/// </param>
	private static bool ReadJsonStringLiteral(string text, out string literal, out string inner) {
		literal = text?.Trim();
		inner = null;
		if (literal is null || literal.Length < 2 || literal[0] != '"' || literal[^1] != '"') { return false; }
		try {
			using JsonDocument document = JsonDocument.Parse(literal);
			if (document.RootElement.ValueKind != JsonValueKind.String) { return false; }
			TryGetText(document.RootElement, out inner);
			return true;
		} catch (JsonException) {
			return false;
		}
	}

	/// <summary>
	/// Shapes a value for an Insert/Update query parameter, applying the date and time rule at the DataService boundary.
	/// </summary>
	/// <remarks>
	/// A DateTime (7), Date (8) or Time (9) parameter is read by DataService as JSON, so the text has to arrive as a
	/// quoted JSON string. Bare text is refused there: <c>2026-01-01</c> as "Input string '2026-01-01' is not a valid
	/// number" and <c>2026-01-01T00:00:00</c> as "Value cannot be null". A caller that already passed the JSON string
	/// literal is forwarded as that literal, without the whitespace around it, so the value is never quoted twice.
	/// Null and every other type pass through.
	/// </remarks>
	private static object BuildParameterValue(DataServiceBatchValue value) {
		if (!IsDateOrTime(value.DataValueType) || value.Value.ValueKind != JsonValueKind.String) { return value.Value; }
		string text = value.Value.GetString();
		return ReadJsonStringLiteral(text, out string literal, out _) ? literal : JsonSerializer.Serialize(text);
	}

	private static bool IsIdentifier(string value) => value is not null && Regex.IsMatch(value, "^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
	private static bool IsScalar(DataServiceBatchValue value) {
		if (value.DataValueType is < 0 or > 12) { return false; }
		JsonElement element = value.Value;
		if (element.ValueKind == JsonValueKind.Null) { return true; }
		return value.DataValueType switch {
			0 or 10 => element.ValueKind == JsonValueKind.String && element.TryGetGuid(out _),
			1 or 2 or 3 or 7 or 8 or 9 => element.ValueKind == JsonValueKind.String,
			4 or 11 => element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out _),
			5 or 6 => element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out _),
			12 => element.ValueKind is JsonValueKind.True or JsonValueKind.False,
			_ => false
		};
	}

	private static JsonNode BuildQuery(DataServiceBatchOperation operation, Guid queryId) {
		string type = operation.Operation switch { InsertOperation => "InsertQuery", "update" => "UpdateQuery", _ => "DeleteQuery" };
		JsonObject query = new() {
			["__type"] = "Terrasoft.Nui.ServiceModel.DataContract." + type,
			["queryId"] = queryId, ["rootSchemaName"] = operation.SchemaName,
			["operationType"] = operation.Operation switch { InsertOperation => 1, "update" => 2, _ => 3 }
		};
		if (operation.Operation != InsertOperation) {
			object select = SelectQueryHelper.BuildSelectQuery(operation.SchemaName, [], [new("Id", operation.RecordId, 0)]);
			query["filters"] = JsonSerializer.SerializeToNode(select)["filters"].DeepClone();
		}
		if (operation.Operation != "delete") {
			JsonObject values = [];
			foreach (var pair in operation.Values) {
				values[pair.Key] = JsonSerializer.SerializeToNode(new { expressionType = 2, parameter = new { dataValueType = pair.Value.DataValueType, value = BuildParameterValue(pair.Value) } });
			}
			if (operation.Operation == InsertOperation) {
				values["Id"] = JsonSerializer.SerializeToNode(new { expressionType = 2, parameter = new { dataValueType = 0, value = operation.RecordId } });
			}
			query["columnValues"] = new JsonObject { ["items"] = values };
		}
		return query;
	}

	private static DataServiceBatchItemResult[] ReadResults(JsonElement root, IReadOnlyList<DataServiceBatchOperation> operations, Guid[] ids) {
		if (!root.TryGetProperty("queryResults", out JsonElement nativeResults) || nativeResults.ValueKind != JsonValueKind.Array) {
			throw new InvalidOperationException(ReadError(root) ?? "Batch response omitted per-item outcomes; verify affected records before retrying.");
		}
		JsonElement[] rows = nativeResults.EnumerateArray().ToArray();
		if (rows.Any(row => !row.TryGetProperty("queryId", out JsonElement id) || !id.TryGetGuid(out Guid parsed) || !ids.Contains(parsed))) {
			throw new InvalidOperationException("Batch response contained an uncorrelated query result.");
		}
		return operations.Select((operation, index) => {
			JsonElement[] matches = rows.Where(row => row.GetProperty("queryId").GetGuid() == ids[index]).ToArray();
			if (matches.Length != 1 || !matches[0].TryGetProperty("success", out JsonElement success)
				|| success.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) {
				return new DataServiceBatchItemResult(index, operation.RecordId, Unknown, null, "Missing, duplicate or malformed native result; verify the record before resubmission.");
			}
			JsonElement match = matches[0];
			int? affected = match.TryGetProperty("rowsAffected", out JsonElement count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int number) && number >= 0 ? number : null;
			string error = ReadError(match) ?? (success.GetBoolean() ? null : ServerReportedFailureText.NoServerTextCause);
			return new DataServiceBatchItemResult(index, operation.RecordId, success.GetBoolean() ? Completed : Failed, affected, error);
		}).ToArray();
	}

	private static string ReadError(JsonElement match) {
		string error = null;
		if (match.TryGetProperty("responseStatus", out JsonElement status) && status.ValueKind == JsonValueKind.Object
			&& (status.TryGetProperty("Message", out JsonElement message) || status.TryGetProperty("message", out message))
			&& message.ValueKind == JsonValueKind.String) {
			error = SensitiveErrorTextRedactor.RedactUntrustedOrNull(message.GetString());
		}
		if (error is null && match.TryGetProperty("errorInfo", out JsonElement info) && info.ValueKind == JsonValueKind.Object
			&& info.TryGetProperty("message", out JsonElement detail) && detail.ValueKind == JsonValueKind.String) {
			error = SensitiveErrorTextRedactor.RedactUntrustedOrNull(detail.GetString());
		}
		return error;
	}
}
