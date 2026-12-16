using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using IFileSystem = System.IO.Abstractions.IFileSystem;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>What a <c>sync-schemas</c> call does with its batch, decided by <see cref="ISchemaSyncBatchJournal"/>.</summary>
public enum SchemaSyncBatchTurnKind {
	/// <summary>No record of this batch, or <c>run-again</c> asked for a new run: this call runs it.</summary>
	Run,

	/// <summary>This clio process is running the batch: the call waits for that run.</summary>
	JoinRun,

	/// <summary>Another clio process that is still alive is running the batch: the call waits for its record.</summary>
	WaitForOtherProcess,

	/// <summary>The batch already ran: the call answers its stored result.</summary>
	Result,

	/// <summary>The run stopped before it recorded a result (its process ended, or it failed): its outcome is unknown.</summary>
	OutcomeUnknown
}

/// <summary>The journal's answer to one call: what to do, and what with.</summary>
/// <param name="Kind">What the call does.</param>
/// <param name="Key">The batch key.</param>
/// <param name="StartedUtc">When the run this turn refers to started; <see langword="null"/> for a new run.</param>
/// <param name="FinishedUtc">When that run ended, when it did.</param>
/// <param name="Run">The run of this process, for <see cref="SchemaSyncBatchTurnKind.Run"/> and
/// <see cref="SchemaSyncBatchTurnKind.JoinRun"/>.</param>
/// <param name="Response">The stored result, for <see cref="SchemaSyncBatchTurnKind.Result"/>.</param>
public sealed record SchemaSyncBatchTurn(
	SchemaSyncBatchTurnKind Kind,
	string Key,
	DateTime? StartedUtc,
	DateTime? FinishedUtc = null,
	Task<SchemaSyncBatchOutcome>? Run = null,
	SchemaSyncResponse? Response = null);

/// <summary>How a run ended: its response, or the exception that stopped it.</summary>
/// <param name="Response">The batch's response, or <see langword="null"/> when the run threw.</param>
/// <param name="Failure">What stopped the run, or <see langword="null"/>.</param>
public sealed record SchemaSyncBatchOutcome(SchemaSyncResponse? Response, Exception? Failure);

/// <summary>
/// Remembers each <c>sync-schemas</c> batch and its result for <see cref="SchemaSyncBatchJournal.RecordLifetime"/>, so
/// the same batch sent again (after an <c>in-progress</c> answer, or after an answer that was lost) gets the stored
/// result instead of applying the batch a second time (GH-2118).
/// </summary>
/// <remarks>
/// <para>
/// A batch is the resolved target (site and user), the environment, the package and the operations, as clio read
/// them. A record lives in an owner-only file, so a clio process started after the one that ran the batch still
/// finds it: it answers the stored result, or, when the run stopped without recording one, that the outcome is
/// unknown.
/// </para>
/// <para>
/// clio cannot tell an answer the caller received from one that was lost, so a stored result is answered to every
/// repeat. A caller that means to apply the same batch again sends it with <c>run-again: true</c>.
/// </para>
/// </remarks>
public interface ISchemaSyncBatchJournal {

	/// <summary>Decides what a call with <paramref name="args"/> does, and records a new run.</summary>
	/// <param name="args">The call's arguments, as clio read them.</param>
	/// <param name="target">Who the call acts as and where: the resolved site and credential identity, so an
	/// environment name registered again to another site or user is another batch.</param>
	/// <param name="run">Starts the batch; called only for a new run.</param>
	/// <returns>What the call does.</returns>
	SchemaSyncBatchTurn Begin(SchemaSyncArgs args, string target, Func<Task<SchemaSyncBatchOutcome>> run);

	/// <summary>Reads what became of a batch another process runs.</summary>
	/// <param name="key">The batch key.</param>
	/// <returns><see cref="SchemaSyncBatchTurnKind.WaitForOtherProcess"/> while it runs, otherwise the turn
	/// that answers it.</returns>
	SchemaSyncBatchTurn Poll(string key);
}

/// <inheritdoc />
public sealed class SchemaSyncBatchJournal : ISchemaSyncBatchJournal {

	/// <summary>
	/// How long a record is kept: well past the wait an <c>in-progress</c> answer names (minutes) plus the time a
	/// person may take to approve the repeated call.
	/// </summary>
	internal static readonly TimeSpan RecordLifetime = TimeSpan.FromHours(24);

	private const string RunningState = "running";
	private const string FinishedState = "finished";
	private const string UnknownState = "unknown";

	// A result carries its messages as LogMessage, an abstract type: the record reads them back through its own
	// converter, or no stored result with a message could be answered again.
	private static readonly JsonSerializerOptions RecordJson = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Converters = { new RecordedLogMessageConverter() }
	};

	private readonly IFileSystem _fileSystem;
	private readonly IFileSecurityHardening _hardening;
	private readonly IInterprocessFileGate _gate;
	private readonly IProcessLivenessProbe _liveness;
	private readonly TimeProvider _time;
	private readonly string _directory;
	private readonly string _lockFile;
	private readonly int _processId;
	private readonly DateTime _processStartUtc;
	private readonly object _sync = new();
	private readonly Dictionary<string, Task<SchemaSyncBatchOutcome>> _runs = new(StringComparer.Ordinal);

	public SchemaSyncBatchJournal(IFileSystem fileSystem, IFileSecurityHardening hardening, IInterprocessFileGate gate,
		IProcessLivenessProbe liveness, TimeProvider time)
		: this(fileSystem, hardening, gate, liveness, time, Path.Combine(ClioRuntimePaths.Home, "mcp"),
			System.Environment.ProcessId, CurrentProcessStartUtc()) {
	}

	internal SchemaSyncBatchJournal(IFileSystem fileSystem, IFileSecurityHardening hardening,
		IInterprocessFileGate gate, IProcessLivenessProbe liveness, TimeProvider time, string root, int processId,
		DateTime processStartUtc) {
		_fileSystem = fileSystem;
		_hardening = hardening;
		_gate = gate;
		_liveness = liveness;
		_time = time;
		_directory = Path.Combine(root, "sync-schemas-batches");
		_lockFile = Path.Combine(root, "sync-schemas-batches.lock");
		_processId = processId;
		_processStartUtc = processStartUtc;
	}

	/// <summary>
	/// The key of a batch: a hash of the target (the resolved site and credential identity), the environment, the
	/// package and the operations as clio read them; <c>run-again</c> is not part of it. Only the hash is stored, never
	/// the target itself.
	/// </summary>
	/// <param name="args">The call's arguments.</param>
	/// <param name="target">The resolved target identity.</param>
	internal static string KeyOf(SchemaSyncArgs args, string target) {
		string batch = JsonSerializer.Serialize(args with { RunAgain = null });
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target + "\n" + batch))).ToLowerInvariant();
	}

	/// <inheritdoc />
	public SchemaSyncBatchTurn Begin(SchemaSyncArgs args, string target, Func<Task<SchemaSyncBatchOutcome>> run) {
		string key = KeyOf(args, target);
		bool runAgain = args.RunAgain == true;
		lock (_sync) {
			// A run still going is joined even with run-again: two runs of one batch at once would race each other.
			if (_runs.TryGetValue(key, out Task<SchemaSyncBatchOutcome>? running)) {
				return new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.JoinRun, key, null, Run: running);
			}
			SchemaSyncBatchTurn turn = _gate.Enter(_lockFile, () => {
				Sweep();
				BatchRecord? record = Read(key);
				if (record is not null) {
					SchemaSyncBatchTurn settled = Settle(key, record);
					if (!runAgain || settled.Kind == SchemaSyncBatchTurnKind.WaitForOtherProcess) {
						return settled;
					}
				}
				Write(key, new BatchRecord {
					State = RunningState,
					ProcessId = _processId,
					ProcessStartUtc = _processStartUtc,
					StartedUtc = Now()
				});
				return new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.Run, key, null);
			});
			if (turn.Kind != SchemaSyncBatchTurnKind.Run) {
				return turn;
			}
			Task<SchemaSyncBatchOutcome> started = StartRecorded(key, run);
			_runs[key] = started;
			return turn with { Run = started };
		}
	}

	/// <inheritdoc />
	public SchemaSyncBatchTurn Poll(string key) =>
		_gate.Enter(_lockFile, () => {
			BatchRecord? record = Read(key);
			return record is null
				? new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.OutcomeUnknown, key, null)
				: Settle(key, record);
		});

	// A record found by a call that did not start the run: a finished run answers its stored result, a running one is
	// waited for while its process lives, and a running one whose process is gone has an unknown outcome, which is
	// recorded so every repeat answers the same until run-again.
	private SchemaSyncBatchTurn Settle(string key, BatchRecord record) {
		if (record.State == FinishedState && record.Response is not null) {
			return new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.Result, key, record.StartedUtc, record.FinishedUtc,
				Response: record.Response);
		}
		// A running record of this very process that this process does not run is left by an earlier process that had
		// the same id (a container restarts clio as the same pid): that run is gone.
		if (record.State == RunningState && record.ProcessId != _processId
			&& _liveness.IsAlive(record.ProcessId,
				new DateTimeOffset(DateTime.SpecifyKind(record.ProcessStartUtc, DateTimeKind.Utc)))) {
			return new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.WaitForOtherProcess, key, record.StartedUtc);
		}
		if (record.State != UnknownState && record.StartedUtc != default) {
			record.State = UnknownState;
			record.ProcessId = 0;
			record.FinishedUtc = Now();
			Write(key, record);
		}
		return new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.OutcomeUnknown, key,
			record.StartedUtc == default ? null : record.StartedUtc);
	}

	private async Task<SchemaSyncBatchOutcome> StartRecorded(string key, Func<Task<SchemaSyncBatchOutcome>> run) {
		SchemaSyncBatchOutcome outcome;
		try {
			outcome = await run().ConfigureAwait(false);
		}
		catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			outcome = new SchemaSyncBatchOutcome(null, exception);
		}
		// From here the run lives in its record: a later call in this process reads it like any other.
		try {
			_gate.Enter(_lockFile, () => {
				BatchRecord? record = Read(key);
				// Replaced meanwhile (swept, or another process ran it again): not this run's record any more.
				if (record is null || record.ProcessId != _processId || record.State != RunningState) {
					return;
				}
				if (outcome.Response is null) {
					// A run that threw recorded no result: a later call says the outcome is unknown.
					record.State = UnknownState;
					record.ProcessId = 0;
				}
				else {
					record.State = FinishedState;
					record.Response = outcome.Response;
				}
				record.FinishedUtc = Now();
				Write(key, record);
			});
		}
		catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			// The journal is a safeguard: the result still reaches every caller waiting on this run.
		}
		finally {
			lock (_sync) {
				_runs.Remove(key);
			}
		}
		return outcome;
	}

	private void Sweep() {
		if (!_fileSystem.Directory.Exists(_directory)) {
			return;
		}
		DateTime oldest = Now() - RecordLifetime;
		foreach (string file in _fileSystem.Directory.GetFiles(_directory, "*.json")) {
			if (LastTouched(file) < oldest) {
				_fileSystem.File.Delete(file);
			}
		}
		// A temporary file a stopped process left behind.
		foreach (string file in _fileSystem.Directory.GetFiles(_directory, "*.tmp")) {
			if (_fileSystem.File.GetLastWriteTimeUtc(file) < oldest) {
				_fileSystem.File.Delete(file);
			}
		}
	}

	// The record's own times, on the journal's clock; the file's write time only for a record clio cannot read.
	private DateTime LastTouched(string file) {
		try {
			BatchRecord? record = JsonSerializer.Deserialize<BatchRecord>(_fileSystem.File.ReadAllText(file), RecordJson);
			if (record is not null && record.StartedUtc != default) {
				return record.FinishedUtc ?? record.StartedUtc;
			}
		}
		catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			// Fall through to the file's write time.
		}
		return _fileSystem.File.GetLastWriteTimeUtc(file);
	}

	private BatchRecord? Read(string key) {
		string path = PathOf(key);
		if (!_fileSystem.File.Exists(path)) {
			return null;
		}
		try {
			return JsonSerializer.Deserialize<BatchRecord>(_fileSystem.File.ReadAllText(path), RecordJson);
		}
		catch (Exception exception) when (exception is JsonException or NotSupportedException or ArgumentException) {
			// A record clio cannot read says only that a run started: its outcome is unknown.
			return new BatchRecord { State = RunningState, ProcessId = 0 };
		}
	}

	// Owner-only: the folder before anything is in it, the file before its content is written.
	private void Write(string key, BatchRecord record) {
		if (!_fileSystem.Directory.Exists(_directory)) {
			_fileSystem.Directory.CreateDirectory(_directory);
		}
		_hardening.HardenDirectory(_directory);
		string path = PathOf(key);
		string temporary = path + ".tmp";
		_fileSystem.File.WriteAllText(temporary, string.Empty);
		_hardening.HardenFile(temporary);
		_fileSystem.File.WriteAllText(temporary, JsonSerializer.Serialize(record, RecordJson), Encoding.UTF8);
		_fileSystem.File.Move(temporary, path, overwrite: true);
	}

	private string PathOf(string key) => Path.Combine(_directory, key + ".json");

	private DateTime Now() => _time.GetUtcNow().UtcDateTime;

	// CLIO004 asks for IProcessExecutor, which launches processes; this reads clio's own start time.
#pragma warning disable CLIO004
	private static DateTime CurrentProcessStartUtc() {
		using Process current = Process.GetCurrentProcess();
		return current.StartTime.ToUniversalTime();
	}
#pragma warning restore CLIO004

	/// <summary>The record of one batch, as stored on disk.</summary>
	internal sealed class BatchRecord {

		[JsonPropertyName("state")]
		public string State { get; set; } = RunningState;

		[JsonPropertyName("process-id")]
		public int ProcessId { get; set; }

		[JsonPropertyName("process-start-utc")]
		public DateTime ProcessStartUtc { get; set; }

		[JsonPropertyName("started-utc")]
		public DateTime StartedUtc { get; set; }

		[JsonPropertyName("finished-utc")]
		public DateTime? FinishedUtc { get; set; }

		[JsonPropertyName("response")]
		public SchemaSyncResponse? Response { get; set; }
	}
}

/// <summary>
/// Writes a <see cref="LogMessage"/> as its type and value, and reads it back as the concrete message of that type,
/// so a stored <c>sync-schemas</c> result keeps its messages.
/// </summary>
internal sealed class RecordedLogMessageConverter : JsonConverter<LogMessage> {

	private const string TypeProperty = "message-type";
	private const string ValueProperty = "value";

	/// <inheritdoc />
	public override LogMessage Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
		using JsonDocument document = JsonDocument.ParseValue(ref reader);
		JsonElement root = document.RootElement;
		// A message this converter did not write (for example one with the type under another name) stays unreadable,
		// so its record answers an unknown outcome rather than a result with its messages blanked.
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(TypeProperty, out JsonElement typeElement)
			|| !root.TryGetProperty(ValueProperty, out _)) {
			throw new JsonException($"A stored message has no '{TypeProperty}' and '{ValueProperty}'.");
		}
		LogDecoratorType type = typeElement.ValueKind switch {
			JsonValueKind.String when Enum.TryParse(typeElement.GetString(), true, out LogDecoratorType named)
				&& Enum.IsDefined(named) => named,
			_ => throw new JsonException($"A stored message has an unknown '{TypeProperty}'.")
		};
		JsonElement valueElement = root.GetProperty(ValueProperty);
		// A structured value (a table) comes back as its JSON, which serializes the same as the original.
		object value = valueElement.ValueKind == JsonValueKind.String ? valueElement.GetString()! : valueElement.Clone();
		string text = value as string ?? value.ToString() ?? string.Empty;
		LogMessage message = type switch {
			LogDecoratorType.Info => new InfoMessage(text),
			LogDecoratorType.Error => new ErrorMessage(text),
			LogDecoratorType.Warning => new WarningMessage(text),
			LogDecoratorType.Debug => new DebugMessage(text),
			_ => new UndecoratedMessage(text)
		};
		// A table or other structured value keeps its JSON shape.
		message.Value = value;
		return message;
	}

	/// <inheritdoc />
	public override void Write(Utf8JsonWriter writer, LogMessage value, JsonSerializerOptions options) {
		writer.WriteStartObject();
		writer.WriteString(TypeProperty, value.LogDecoratorType.ToString());
		writer.WritePropertyName(ValueProperty);
		JsonSerializer.Serialize(writer, value.Value, value.Value?.GetType() ?? typeof(object), options);
		writer.WriteEndObject();
	}
}
