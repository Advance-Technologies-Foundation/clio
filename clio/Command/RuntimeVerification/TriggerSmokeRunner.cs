using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Common.EntitySchema;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clio.Command.RuntimeVerification;

/// <summary>
/// Creates a record, waits for the processes it starts (signal starts), reports what they created in the watched
/// entities and how they ended, then cleans up.
/// </summary>
public interface ITriggerSmokeRunner {

	/// <summary>Runs one smoke check; never throws for a server-side refusal, which is reported instead.</summary>
	/// <param name="request">What to create, what to watch, how long to wait and whether to clean up.</param>
	/// <returns>The outcome.</returns>
	TriggerSmokeResult Run(TriggerSmokeRequest request);
}

/// <summary>Input of <see cref="ITriggerSmokeRunner.Run"/>.</summary>
/// <param name="Entity">Entity of the triggering record.</param>
/// <param name="Values">Column values of the triggering record, as OData property names (lookups as <c>AccountId</c>).</param>
/// <param name="Watch">Entities the started processes are expected to write.</param>
/// <param name="TimeoutSeconds">How long to wait for processes to start and settle.</param>
/// <param name="Cleanup">Whether to cancel what is still running and delete what was created, the trigger included.</param>
/// <param name="Process">
/// The process under test, by code or caption; only its runs (and their sub-processes) decide the verdict, and only when
/// the root run did not start before the trigger record was created. Null binds the verdict to every run the caller's
/// login started in the window.
/// </param>
public sealed record TriggerSmokeRequest(
	string Entity,
	IReadOnlyDictionary<string, JsonElement> Values,
	IReadOnlyList<string> Watch,
	int TimeoutSeconds,
	bool Cleanup,
	string Process = null);

/// <summary>The state a run had when cleanup cancelled it.</summary>
public sealed record SmokeRunState(
	[property: JsonProperty("status")]
	[property: System.Text.Json.Serialization.JsonPropertyName("status")]
	string Status,
	[property: JsonProperty("waitingOn")]
	[property: System.Text.Json.Serialization.JsonPropertyName("waitingOn")]
	IReadOnlyList<WaitingElement> WaitingOn);

/// <summary>A run that started in the window but cannot be tied to this call; it never affects the verdict.</summary>
public sealed record UnrelatedRun(
	[property: JsonProperty("processId")]
	[property: System.Text.Json.Serialization.JsonPropertyName("processId")]
	string ProcessId,
	[property: JsonProperty("name")]
	[property: System.Text.Json.Serialization.JsonPropertyName("name")]
	string Name,
	[property: JsonProperty("reason")]
	[property: System.Text.Json.Serialization.JsonPropertyName("reason")]
	string Reason);

/// <summary>One process run started while the smoke check waited.</summary>
public sealed record SmokeProcessRun(
	[property: JsonProperty("processId")]
	[property: System.Text.Json.Serialization.JsonPropertyName("processId")]
	string ProcessId,
	[property: JsonProperty("name")]
	[property: System.Text.Json.Serialization.JsonPropertyName("name")]
	string Name,
	[property: JsonProperty("status")]
	[property: System.Text.Json.Serialization.JsonPropertyName("status")]
	string Status,
	[property: JsonProperty("error")]
	[property: System.Text.Json.Serialization.JsonPropertyName("error")]
	string Error,
	[property: JsonProperty("waitingOn")]
	[property: System.Text.Json.Serialization.JsonPropertyName("waitingOn")]
	IReadOnlyList<WaitingElement> WaitingOn) {

	/// <summary>
	/// Schema code of the process that ran: it tells apart the versions of one process, which share the caption. Null
	/// when it could not be read.
	/// </summary>
	[JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("code")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string Code { get; init; }

	/// <summary>The state the run had when cleanup cancelled it; null when cleanup did not cancel it.</summary>
	[JsonProperty("stateBeforeCancel", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("stateBeforeCancel")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public SmokeRunState StateBeforeCancel { get; init; }
}

/// <summary>Outcome of <see cref="ITriggerSmokeRunner.Run"/>.</summary>
public sealed class TriggerSmokeResult {

	/// <summary>
	/// False when the trigger could not be created, no attributable run started, an attributable run ended in error, or
	/// the state of one could not be read. Only attributable runs count; <see cref="Unrelated"/> never does.
	/// </summary>
	[JsonProperty("success")]
	[System.Text.Json.Serialization.JsonPropertyName("success")]
	public bool Success { get; set; }

	/// <summary>Why the check failed.</summary>
	[JsonProperty("error")]
	[System.Text.Json.Serialization.JsonPropertyName("error")]
	public string Error { get; set; }

	/// <summary>The triggering record.</summary>
	[JsonProperty("trigger")]
	[System.Text.Json.Serialization.JsonPropertyName("trigger")]
	public CreatedRecord Trigger { get; set; }

	/// <summary>Attributable process runs that started while the check waited: they decide the verdict.</summary>
	[JsonProperty("processes")]
	[System.Text.Json.Serialization.JsonPropertyName("processes")]
	public List<SmokeProcessRun> Processes { get; set; } = [];

	/// <summary>Runs that started in the window but cannot be tied to this call (another user's, another process, or older than the trigger).</summary>
	[JsonProperty("unrelated")]
	[System.Text.Json.Serialization.JsonPropertyName("unrelated")]
	public List<UnrelatedRun> Unrelated { get; set; } = [];

	/// <summary>
	/// Records that appeared in the watched entities, the trigger excluded. The window is shared with every other session,
	/// so this can include records this call did not cause; cleanup deletes only those it can tie to the trigger.
	/// </summary>
	[JsonProperty("created")]
	[System.Text.Json.Serialization.JsonPropertyName("created")]
	public List<CreatedRecord> Created { get; set; } = [];

	/// <summary>What cleanup did; null when cleanup was off.</summary>
	[JsonProperty("cleanup")]
	[System.Text.Json.Serialization.JsonPropertyName("cleanup")]
	public CleanupReport Cleanup { get; set; }

	/// <summary>Runs cleanup cancelled before deleting; the sub-processes that stopped with them are not listed.</summary>
	[JsonProperty("cancelled")]
	[System.Text.Json.Serialization.JsonPropertyName("cancelled")]
	public List<string> Cancelled { get; set; }

	/// <summary>Caveats.</summary>
	[JsonProperty("warnings")]
	[System.Text.Json.Serialization.JsonPropertyName("warnings")]
	public List<string> Warnings { get; set; } = [];
}

internal sealed class TriggerSmokeRunner(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IRunVerificationServices verification)
	: ITriggerSmokeRunner {

	internal const int DefaultTimeoutSeconds = 15;
	internal const int MaxTimeoutSeconds = 30;
	internal const int MaxWatchedEntities = 5;

	// Processes are considered settled when nothing new started and no state changed for this long.
	private const int QuietMs = 3_000;
	private const int PollIntervalMs = 1_000;
	private const int RequestMs = 10_000;
	private const int CancelWaitMs = 10_000;
	// Below the worker's 120 s per-call budget, with room for the answer.
	private const int TotalBudgetMs = 90_000;
	// The baselines are read before the create; they never take more than this of the budget.
	private const int CaptureBudgetMs = 15_000;
	private const int MinimumRequestMs = 1_000;
	private const string UnknownStatus = "unknown";
	// A background-mode signal run starts a few seconds after the insert; the wait never settles before this.
	private const int MinimumWaitMs = 6_000;
	private const string ProcessLogEntity = "SysProcessLog";
	private const string RunningStatus = "running";
	private const string ErrorStatus = "error";
	private const string CancelledStatus = "cancelled";

	// Test seams: how the wait sleeps between polls, and the clock it measures the wait with.
	internal Action<int> Sleep { get; set; } = Thread.Sleep;

	internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

	/// <inheritdoc />
	public TriggerSmokeResult Run(TriggerSmokeRequest request) {
		TriggerSmokeResult result = new();
		// Everything - the wait, cancels and deletes - stops starting requests here, so the worker answers before its
		// parent's per-call budget kills it.
		DateTimeOffset stopAt = Clock().AddMilliseconds(TotalBudgetMs);
		DateTimeOffset captureStop = Clock().AddMilliseconds(CaptureBudgetMs);
		// The run baseline first: without it no run can be seen, so the trigger is not even created.
		WatchBaseline processes = verification.Watcher.Capture([ProcessLogEntity], RequestMs, captureStop);
		string processLogError = processes.Entities.FirstOrDefault(entity => entity.Error is not null)?.Error;
		if (processLogError is not null) {
			result.Error = "SysProcessLog could not be read before the trigger was created, so the runs it starts could "
				+ $"not be seen: {processLogError}. Nothing was created; check the user's read access to the process log.";
			return result;
		}
		List<string> watch = [.. request.Watch.Where(name => !string.Equals(name, request.Entity, StringComparison.OrdinalIgnoreCase))];
		// The trigger's own entity is watched too, so cleanup knows what references it.
		WatchBaseline records = verification.Watcher.Capture([request.Entity, .. watch], RequestMs, captureStop);
		string me = records.CurrentUserContactId ?? processes.CurrentUserContactId;

		string triggerId = CreateTrigger(request, Budget(stopAt, RequestMs * 3), out string createError);
		if (triggerId is not null) {
			// Created by this call, so the caller's own record whatever the after-read finds.
			result.Trigger = new CreatedRecord(request.Entity, triggerId, null) { CreatedById = me };
		}
		// A refused create can still have saved the row - a post-insert handler or a synchronous signal run that
		// threw - so what appeared is read and reported even then; it is just not waited for.
		RunAttribution attribution = new(request, me);
		List<CreatedRecord> runs = WaitForProcesses(processes, attribution, triggerId is null ? 0 : request.TimeoutSeconds,
			stopAt, result);
		ReadCreated(request, records, triggerId, stopAt, result);
		result.Success = Judge(request, triggerId, createError, result);
		if (request.Process is null && result.Processes.Count > 0) {
			result.Warnings.Add("processes lists every run the calling login started in the window, so a scheduled or "
				+ "parallel run of the same login counts too; pass `process` to bind the verdict to the process under test.");
		}
		if (request.Cleanup) {
			CleanUp(request, records, runs, attribution, triggerId, stopAt, result);
		}
		return result;
	}

	// Which runs of the window are this call's: the caller's own, and - when a process is named - only its runs and
	// their sub-processes, when the root run did not start before the trigger record was created. The facts of a run are
	// read once, or again while its root run has no row in the log.
	private sealed class RunAttribution(TriggerSmokeRequest request, string me) {
		public string Process { get; } = request.Process;
		public string Me { get; } = me;
		// A CreatedOn the caller chose is not the time the record was created.
		public bool TriggerTimeIsChosen { get; } = request.Values?.ContainsKey(CreatedRecordWatcher.CreatedOnColumn) == true;
		public DateTime? TriggerCreatedOn { get; set; }
		// Why TriggerCreatedOn is not known; null while it was not asked for.
		public string TriggerTimeError { get; set; }
		public Dictionary<string, RunFacts> Facts { get; } = new(StringComparer.OrdinalIgnoreCase);
		public bool FactsUnreadable { get; set; }
		public bool RootsUnknown { get; set; }

		// The run itself when nothing called it, or when its root could not be read.
		public string RootOf(string runId) => Facts.GetValueOrDefault(runId)?.RootId ?? runId;

		public bool NeedsFacts(string runId) => !Facts.TryGetValue(runId, out RunFacts facts)
			|| (facts.RootId is not null && !Facts.ContainsKey(facts.RootId));

		public IEnumerable<string> MissingRoots() => Facts.Values.Select(facts => facts.RootId)
			.Where(id => id is not null && !Facts.ContainsKey(id)).Distinct();

		// Null when one of the two times is not known.
		public bool? StartedBeforeTrigger(string runId) =>
			Facts.GetValueOrDefault(runId)?.StartedOn is { } started && TriggerCreatedOn is { } created
				? started < created
				: null;
	}

	// What decides whether a run belongs to the named process: its own code, the code of its version family's root
	// (SysSchema.Parent of a version made by "Save new version"; empty for a root), the run it is a sub-process of,
	// with that run's caption, and when it started.
	private sealed record RunFacts(string Code, string FamilyCode, string RootId, string RootCaption, DateTime? StartedOn) {
		public bool IsOf(string process) =>
			string.Equals(Code, process, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(FamilyCode, process, StringComparison.OrdinalIgnoreCase);
	}

	private static string ReasonUnrelated(CreatedRecord run, RunAttribution attribution, HashSet<string> window) {
		if (attribution.Me is null) {
			return "the calling user's contact could not be read, so no run can be shown to be the caller's";
		}
		if (!string.Equals(run.CreatedById, attribution.Me, StringComparison.OrdinalIgnoreCase)) {
			return "started by another user";
		}
		if (attribution.Process is null) {
			return null;
		}
		return MatchesProcess(run, attribution)
			? ReasonNotStartedByTrigger(run, attribution, window)
			: $"not a run of '{attribution.Process}'";
	}

	// The root run's start decides: the trigger cannot have started a run that is older than the trigger record, nor what
	// that run calls later. When the times cannot be compared, a sub-process counts only with a root that is itself new.
	private static string ReasonNotStartedByTrigger(CreatedRecord run, RunAttribution attribution,
		HashSet<string> window) {
		string root = attribution.RootOf(run.Id);
		bool isSubProcess = !string.Equals(root, run.Id, StringComparison.OrdinalIgnoreCase);
		return attribution.StartedBeforeTrigger(root) switch {
			true => (isSubProcess ? $"its root run {root}" : "it") + " started before the trigger record was created",
			null when isSubProcess && !window.Contains(root) =>
				$"its root run {root} could not be shown to have started after the trigger record was created",
			_ => null
		};
	}

	private static bool MatchesProcess(CreatedRecord run, RunAttribution attribution) {
		if (string.Equals(run.Title, attribution.Process, StringComparison.OrdinalIgnoreCase)) {
			return true;
		}
		if (!attribution.Facts.TryGetValue(run.Id, out RunFacts facts)) {
			return false;
		}
		// A run of any version counts when the family root's code is named: once a newer version is active, the
		// signal starts that version, whose own code is the root's plus a package suffix and a number.
		if (facts.IsOf(attribution.Process)) {
			return true;
		}
		// A sub-process counts when its root is a run of the named process.
		return facts.RootId is not null && !string.Equals(facts.RootId, run.Id, StringComparison.OrdinalIgnoreCase)
			&& (string.Equals(facts.RootCaption, attribution.Process, StringComparison.OrdinalIgnoreCase)
				|| (attribution.Facts.TryGetValue(facts.RootId, out RunFacts root) && root.IsOf(attribution.Process)));
	}

	// The code (SysSchema.Name), the family root's code (SysSchema.Parent.Name), the root run and the start of the runs
	// not read yet, and of their roots.
	private void ReadRunFacts(IEnumerable<CreatedRecord> runs, RunAttribution attribution, DateTimeOffset stopAt,
		TriggerSmokeResult result) {
		if (attribution.FactsUnreadable) {
			return;
		}
		List<string> unread = runs.Select(run => run.Id).Where(id => id is not null && attribution.NeedsFacts(id)).ToList();
		// A root that had no row yet is asked for together with its sub-process, whose caption of the root it completes.
		unread = unread.Concat(attribution.MissingRoots()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		HashSet<string> asked = new(StringComparer.OrdinalIgnoreCase);
		try {
			for (int round = 0; round < 2 && unread.Count > 0; round++) {
				asked.UnionWith(unread);
				foreach (JToken row in SelectByIds(ProcessLogEntity, [("Code", "SysSchema.Name"),
						("FamilyCode", "SysSchema.Parent.Name"), ("Root", ProcessRunMonitor.ProcessLogRootColumn), ("StartedOn", "StartDate")],
						unread, stopAt, "Root")) {
					if (attribution.Process is not null && !attribution.RootsUnknown && ProcessRunMonitor.LacksRoot(row)) {
						attribution.RootsUnknown = true;
						result.Warnings.Add("This platform version does not name the root run of a sub-process, so the "
							+ "sub-processes of `process` stay in `unrelated` and do not count.");
					}
					JToken root = row["Root"];
					attribution.Facts[row["Id"]?.ToString() ?? string.Empty] = new RunFacts(row["Code"]?.ToString(),
						row["FamilyCode"]?.ToString(), RunRecordProvenance.LookupValue(root),
						(root as JObject)?["displayValue"]?.ToString(), DateOf(row["StartedOn"]));
				}
				unread = attribution.MissingRoots().Where(id => !asked.Contains(id)).ToList();
			}
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			attribution.FactsUnreadable = true;
			result.Warnings.Add("The process code of the runs could not be read, so processes[].code is missing"
				+ (attribution.Process is null
					? ": "
					: " and `process` is matched against the run's caption only, so its sub-processes stay in `unrelated`: ")
				+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name));
		}
	}

	// CreatedOn of the trigger record, through DataService like the start of a run: OData can answer in another time zone.
	private void ReadTriggerTime(CreatedRecord trigger, RunAttribution attribution, DateTimeOffset stopAt) {
		if (trigger is null || attribution.TriggerCreatedOn is not null || attribution.TriggerTimeError is not null) {
			return;
		}
		if (attribution.TriggerTimeIsChosen) {
			attribution.TriggerTimeError = "`values` sets CreatedOn, so the record does not tell when it was created.";
			return;
		}
		const string createdOn = CreatedRecordWatcher.CreatedOnColumn;
		try {
			attribution.TriggerCreatedOn = DateOf(SelectByIds(trigger.Entity, [(createdOn, createdOn)], [trigger.Id],
				stopAt).FirstOrDefault()?[createdOn]);
			attribution.TriggerTimeError = attribution.TriggerCreatedOn is null ? "the record came back without CreatedOn." : null;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			attribution.TriggerTimeError = UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name;
		}
	}

	private static DateTime? DateOf(JToken value) => value is JValue { Value: DateTime date } ? date : null;

	// Reads the watched entities and splits the trigger off from what else appeared.
	private void ReadCreated(TriggerSmokeRequest request, WatchBaseline records, string triggerId, DateTimeOffset stopAt,
		TriggerSmokeResult result) {
		WatchOutcome outcome = verification.Watcher.Collect(records, RequestMs, stopAt);
		result.Warnings.AddRange(outcome.Warnings.Except(result.Warnings));
		CreatedRecord trigger = triggerId is null ? null : outcome.Created.FirstOrDefault(record =>
			string.Equals(record.Entity, request.Entity, StringComparison.OrdinalIgnoreCase)
			&& string.Equals(record.Id, triggerId, StringComparison.OrdinalIgnoreCase));
		if (trigger is not null) {
			result.Trigger = trigger;
		}
		// Other new rows of the trigger's own entity are reported only when the caller watched that entity, or when the
		// create was refused and one of them may be the trigger.
		bool reportTriggerEntity = triggerId is null || request.Watch.Contains(request.Entity, StringComparer.OrdinalIgnoreCase);
		result.Created = outcome.Created.Where(record => !ReferenceEquals(record, trigger)
			&& (reportTriggerEntity || !string.Equals(record.Entity, request.Entity, StringComparison.OrdinalIgnoreCase)))
			.ToList();
	}

	// The time left before stopAt, at most maxMs and at least 1 ms.
	private int Budget(DateTimeOffset stopAt, int maxMs) =>
		(int)Math.Clamp((stopAt - Clock()).TotalMilliseconds, 1, maxMs);

	private static bool Judge(TriggerSmokeRequest request, string triggerId, string createError, TriggerSmokeResult result) {
		if (triggerId is null) {
			result.Error = createError;
			return false;
		}
		if (result.Processes.Count == 0) {
			result.Error = $"No run of this call started within {request.TimeoutSeconds} s of creating the record. Check "
				+ "that the process is active, that its signal is 'record added' on this entity, and that its filter matches "
				+ "the values; a process that runs in the background may also start later than the wait."
				+ (result.Unrelated.Count > 0
					? $" {result.Unrelated.Count} other run(s) started in the window; `unrelated` lists them, and they do not count."
					: string.Empty);
			return false;
		}
		List<SmokeProcessRun> failed = result.Processes.Where(run => run.Status == ErrorStatus).ToList();
		if (failed.Count > 0) {
			result.Error = $"{failed.Count} started process run(s) ended in error; processes[].error names each.";
			return false;
		}
		List<SmokeProcessRun> unknown = result.Processes.Where(IsUnknown).ToList();
		if (unknown.Count > 0) {
			result.Error = $"Not verified: the state of {unknown.Count} run(s) could not be read before the wait ended, so "
				+ "they may have failed; processes[].error says why. Read SysProcessLog for them, or run again with a longer "
				+ "timeout.";
			return false;
		}
		return true;
	}

	private static bool IsUnknown(SmokeProcessRun run) =>
		run.Status is null || run.Status.StartsWith(UnknownStatus, StringComparison.Ordinal);

	private string CreateTrigger(TriggerSmokeRequest request, int timeoutMs, out string error) {
		error = null;
		try {
			string url = serviceUrlBuilder.Build(ODataKeyFormatter.CollectionPath(request.Entity));
			string body = System.Text.Json.JsonSerializer.Serialize(request.Values ?? new Dictionary<string, JsonElement>());
			string response = applicationClient.ExecuteNonReplayablePostRequest(url, body, timeoutMs);
			using JsonDocument document = JsonDocument.Parse(string.IsNullOrWhiteSpace(response) ? "{}" : response);
			if (CreatioResponseError.TryDetect(document.RootElement, CreatioResponseContext.ODataPayload, out string serverError)) {
				string inner = RecordDeletionService.ReadInnerMessage(response);
				error = $"The triggering {request.Entity} record was not created: "
					+ CreatioResponseError.AppendStructuredODataWriteError(SensitiveErrorTextRedactor.Redact(serverError),
						document.RootElement)
					+ (inner is null ? string.Empty : $" The server's own reason: {inner}.");
				return null;
			}
			if (document.RootElement.ValueKind == JsonValueKind.Object
					&& document.RootElement.TryGetProperty("Id", out JsonElement id) && id.ValueKind == JsonValueKind.String) {
				return id.GetString();
			}
			error = $"The triggering {request.Entity} record was not confirmed: the create answered without an Id. "
				+ "Check with odata-read before creating it again.";
			return null;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			error = $"The triggering {request.Entity} record could not be created: "
				+ SensitiveErrorTextRedactor.Redact(exception.Message)
				+ ". The request may still have reached the server; check with odata-read before creating it again.";
			return null;
		}
	}

	// Polls SysProcessLog for runs that appeared since the baseline, and the states of those attributable to this call,
	// until every such run has finished or parked, nothing changed for QuietMs and at least MinimumWaitMs passed - or
	// the timeout passes. A run already in a final state is not read again; an unrelated run is never read.
	private List<CreatedRecord> WaitForProcesses(WatchBaseline baseline, RunAttribution attribution, int timeoutSeconds,
		DateTimeOffset stopAt, TriggerSmokeResult result) {
		DateTimeOffset started = Clock();
		DateTimeOffset until = started.AddSeconds(timeoutSeconds);
		if (until > stopAt) {
			until = stopAt;
		}
		DateTimeOffset quietSince = started;
		string lastSignature = null;
		Dictionary<string, SmokeProcessRun> final = new(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, SmokeProcessRun> last = new(StringComparer.OrdinalIgnoreCase);
		while (true) {
			WatchOutcome outcome = verification.Watcher.Collect(baseline, RequestMs, stopAt);
			if (attribution.Process is not null && outcome.Created.Count > 0) {
				ReadTriggerTime(result.Trigger, attribution, stopAt);
				ReadRunFacts(outcome.Created, attribution, stopAt, result);
			}
			List<CreatedRecord> runs = Attribute(outcome.Created, attribution, result);
			// A run is read only while the wait lasts; one not reached keeps its last state, so a busy window cannot
			// stretch a single poll past the wait.
			result.Processes = runs.Select(run => CurrentState(run, final, last, until, stopAt)).ToList();
			Remember(result.Processes, final, last);
			string signature = string.Join("|", result.Processes.Select(run => run.ProcessId + ":" + run.Status + ":"
				+ IsParked(run)));
			if (signature != lastSignature) {
				lastSignature = signature;
				quietSince = Clock();
			}
			DateTimeOffset now = Clock();
			bool settled = IsSettled(result.Processes, now - quietSince, now - started, timeoutSeconds);
			int leftMs = (int)(until - now).TotalMilliseconds;
			if (settled || leftMs <= 0) {
				// Without `process` nothing in the wait needs the facts, so they do not take time from it.
				ReadRunFacts(runs, attribution, stopAt, result);
				result.Processes = result.Processes
					.Select(run => run with { Code = attribution.Facts.GetValueOrDefault(run.ProcessId)?.Code }).ToList();
				result.Warnings.AddRange(outcome.Warnings);
				WarnOfUncheckedStart(outcome.Created, runs, attribution, result);
				return runs;
			}
			Sleep(Math.Min(PollIntervalMs, leftMs));
		}
	}

	private static void WarnOfUncheckedStart(IReadOnlyCollection<CreatedRecord> created, List<CreatedRecord> runs,
		RunAttribution attribution, TriggerSmokeResult result) {
		if (attribution.Process is null || result.Trigger is null || created.Count == 0) {
			return;
		}
		string reason = attribution.TriggerTimeError
			?? (runs.Exists(run => attribution.StartedBeforeTrigger(attribution.RootOf(run.Id)) is null)
				? "the start of a run could not be read."
				: null);
		if (reason is not null) {
			result.Warnings.Add("The runs were not checked for having started before the trigger record was created, so "
				+ "one that did may be in `processes`: " + reason);
		}
	}

	// The attributable runs; every other run of the window goes to result.Unrelated with its reason.
	private static List<CreatedRecord> Attribute(IReadOnlyCollection<CreatedRecord> created, RunAttribution attribution,
		TriggerSmokeResult result) {
		HashSet<string> window = created.Select(run => run.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
		List<CreatedRecord> runs = [];
		result.Unrelated = [];
		foreach (CreatedRecord run in created) {
			string reason = ReasonUnrelated(run, attribution, window);
			if (reason is null) {
				runs.Add(run);
			}
			else {
				result.Unrelated.Add(new UnrelatedRun(run.Id, run.Title, reason));
			}
		}
		return runs;
	}

	private static void Remember(IEnumerable<SmokeProcessRun> runs, Dictionary<string, SmokeProcessRun> final,
		Dictionary<string, SmokeProcessRun> last) {
		foreach (SmokeProcessRun run in runs) {
			last[run.ProcessId] = run;
			if (IsFinal(run)) {
				final[run.ProcessId] = run;
			}
		}
	}

	// A final run is not read again; others are read while the wait lasts, and keep their last state after it.
	private SmokeProcessRun CurrentState(CreatedRecord run, Dictionary<string, SmokeProcessRun> final,
		Dictionary<string, SmokeProcessRun> last, DateTimeOffset until, DateTimeOffset stopAt) {
		if (final.TryGetValue(run.Id, out SmokeProcessRun done)) {
			return done;
		}
		if (Clock() < until) {
			return ReadRun(run, Budget(stopAt, RequestMs));
		}
		return last.TryGetValue(run.Id, out SmokeProcessRun seen)
			? seen
			: new SmokeProcessRun(run.Id, run.Title, UnknownStatus, "not read: the wait ended first", []);
	}

	internal static bool IsSettled(IReadOnlyList<SmokeProcessRun> processes, TimeSpan quiet, TimeSpan waited,
		int timeoutSeconds) =>
		processes.Count > 0
		&& processes.All(run => run.Status != RunningStatus || IsParked(run))
		&& quiet >= TimeSpan.FromMilliseconds(QuietMs)
		&& waited >= TimeSpan.FromMilliseconds(Math.Min(MinimumWaitMs, timeoutSeconds * 1000));

	// Parked only on an element that waits for something outside the run - a user task, a timer, a catch event. A
	// running element-log row of another type is an element still executing (a long script task), not a parked run.
	internal static bool IsParked(SmokeProcessRun run) =>
		run.Status == RunningStatus && (run.WaitingOn ?? []).Any(element => IsWaitingType(element.Type));

	private static bool IsWaitingType(string type) =>
		type is not null && (type.EndsWith("UserTask", StringComparison.Ordinal)
			|| type.Contains("IntermediateCatch", StringComparison.Ordinal)
			|| type.Contains("EventBasedGateway", StringComparison.Ordinal)
			|| type.Contains("ReceiveTask", StringComparison.Ordinal));

	private static bool IsFinal(SmokeProcessRun run) => run.Status is "completed" or ErrorStatus or CancelledStatus;

	private SmokeProcessRun ReadRun(CreatedRecord run, int timeoutMs) {
		try {
			ProcessRunState state = verification.Monitor.Read(Guid.Parse(run.Id), timeoutMs);
			string status = state.StatusValue switch {
				0 => "inactive", 1 => RunningStatus, 2 => "completed", 3 => ErrorStatus, 4 => CancelledStatus, 5 => "cancelling",
				null => UnknownStatus,
				_ => $"{UnknownStatus}-status-{state.StatusValue}"
			};
			return new SmokeProcessRun(run.Id, run.Title, status,
				state.StatusValue == 3 ? UntrustedText.Fenced(state.ErrorSummary) ?? "no error text was logged" : null,
				state.WaitingOn);
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			return new SmokeProcessRun(run.Id, run.Title, UnknownStatus,
				"its state could not be read: " + (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name), []);
		}
	}

	// Time links nothing to the trigger: anything another session - the same login included - created or started in
	// the window looks the same. So cleanup acts only on what it can tie to this call: the trigger it created, the
	// caller's new records whose lookup points at the trigger or at another such record, and a run only when it is
	// attributable and holds one of those records, itself or in a sub-process. Everything else is reported in
	// cleanup.skipped and left alone.
	private void CleanUp(TriggerSmokeRequest request, WatchBaseline records, List<CreatedRecord> runs,
		RunAttribution attribution, string triggerId, DateTimeOffset stopAt, TriggerSmokeResult result) {
		result.Cancelled = [];
		if (triggerId is null) {
			result.Cleanup = new CleanupReport { Skipped = [.. result.Created] };
			if (result.Created.Count > 0) {
				result.Warnings.Add("cleanup did nothing: the trigger was not confirmed, so nothing in the window can be "
					+ "shown to come from this call. cleanup.skipped lists the records; delete them with odata-delete "
					+ "after checking each.");
			}
			return;
		}
		string me = records.CurrentUserContactId;
		RecordProvenance provenance = Tie(triggerId, me, stopAt, result);
		if (CancelHoldingRuns(provenance, runs, attribution, me, stopAt, result)) {
			// A run cancelled mid-way can write before it stops; read again so nothing it wrote is missed.
			ReadCreated(request, records, triggerId, stopAt, result);
			provenance = Tie(triggerId, me, stopAt, result);
		}
		List<CreatedRecord> all = [.. result.Created, result.Trigger];
		List<CreatedRecord> mine = all.Where(record => provenance.Tied.Contains(record.Id)).ToList();
		Dictionary<string, IReadOnlyCollection<string>> references = records.Entities
			.Where(watch => watch.Error is null)
			.ToDictionary(watch => watch.Entity, watch => watch.References, StringComparer.OrdinalIgnoreCase);
		result.Cleanup = verification.Cleaner.Delete(mine, references, RequestMs, stopAt) ?? new CleanupReport();
		result.Cleanup.Skipped = all.Except(mine).ToList();
		if (result.Cleanup.Skipped.Count > 0) {
			result.Warnings.Add(me is null
				? "cleanup deleted only the trigger: the calling user's contact could not be read. cleanup.skipped lists the "
					+ "other records."
				: $"cleanup left {result.Cleanup.Skipped.Count} record(s) it cannot tie to the trigger - created by another "
					+ "user, or by the same login with no lookup to the trigger; cleanup.skipped lists them. Delete them "
					+ "with odata-delete only after checking each is a test record.");
		}
		if (result.Cleanup.Failed.Count > 0) {
			result.Warnings.Add($"cleanup left {result.Cleanup.Failed.Count} record(s) in place; cleanup.failed names "
				+ "each with the reason. Delete them with odata-delete, which explains the refusal.");
		}
	}

	// The trigger, then every new record of the caller whose lookup points at a record already tied; and, for every
	// record read, the run whose live element holds it.
	private RecordProvenance Tie(string triggerId, string me, DateTimeOffset stopAt, TriggerSmokeResult result) {
		List<CreatedRecord> candidates = me is null ? [] : result.Created
			.Where(record => record.Id is not null && string.Equals(record.CreatedById, me, StringComparison.OrdinalIgnoreCase))
			.ToList();
		RecordProvenance provenance = verification.Provenance.Resolve([.. candidates, result.Trigger], [triggerId], [],
			RequestMs, stopAt);
		result.Warnings.AddRange(provenance.Warnings.Except(result.Warnings));
		return provenance;
	}

	// Only a running attributable run that holds one of our records through ProcessElementId, itself or in a sub-process,
	// is cancelled; a run merely started in the window is not. Cancelling it stops its sub-processes too.
	private bool CancelHoldingRuns(RecordProvenance provenance, List<CreatedRecord> runs, RunAttribution attribution,
		string me, DateTimeOffset stopAt, TriggerSmokeResult result) {
		List<SmokeProcessRun> running = result.Processes.Where(run => run.Status == RunningStatus
			&& me is not null && string.Equals(runs.FirstOrDefault(record => record.Id == run.ProcessId)?.CreatedById, me,
				StringComparison.OrdinalIgnoreCase)).ToList();
		// Per root run, the runs of its call chain that hold a record cleanup deletes.
		ILookup<string, string> holders = provenance.Tied.Where(provenance.HoldingRun.ContainsKey)
			.ToLookup(id => provenance.HoldingRoot[id], id => provenance.HoldingRun[id], StringComparer.OrdinalIgnoreCase);
		bool BelongsTo(string runId, string root) => holders[root].Contains(runId, StringComparer.OrdinalIgnoreCase)
			|| string.Equals(attribution.RootOf(runId), root, StringComparison.OrdinalIgnoreCase);
		HashSet<string> cancellable = running.Select(run => run.ProcessId).ToHashSet(StringComparer.OrdinalIgnoreCase);
		bool cancelledAny = false;
		foreach (string root in holders.Select(holder => holder.Key)) {
			if (!cancellable.Contains(root)) {
				result.Warnings.Add(NotAttributedHolderWarning(root, holders[root]));
				continue;
			}
			if (Budget(stopAt, RequestMs) < MinimumRequestMs) {
				result.Warnings.Add($"Run {root} was not cancelled: the call's time budget ran out.");
				continue;
			}
			if (CancelAndWait(Guid.Parse(root), stopAt, result)) {
				cancelledAny = true;
				result.Cancelled.Add(root);
				// QA D4: the answer keeps what the run was doing when cleanup stopped it.
				result.Processes = result.Processes
					.Select(run => run.Status == RunningStatus && BelongsTo(run.ProcessId, root)
						? run with {
							Status = CancelledStatus, WaitingOn = [],
							StateBeforeCancel = new SmokeRunState(run.Status, run.WaitingOn)
						}
						: run)
					.ToList();
			}
		}
		if (running.Any(run => !holders.Any(holder => BelongsTo(run.ProcessId, holder.Key)))) {
			result.Warnings.Add("Runs still running that hold none of the records cleanup deletes were left running: "
				+ "nothing ties them to the trigger.");
		}
		return cancelledAny;
	}

	private static string NotAttributedHolderWarning(string root, IEnumerable<string> holdingRuns) {
		string subProcesses = string.Join(", ", holdingRuns.Distinct(StringComparer.OrdinalIgnoreCase)
			.Where(run => !string.Equals(run, root, StringComparison.OrdinalIgnoreCase)));
		return $"Run {root} holds records cleanup deletes"
			+ (subProcesses.Length == 0 ? string.Empty : $" through its sub-process {subProcesses}")
			+ " and was not cancelled: it is not a running run attributed to this call. Check what it is before "
			+ "cancelling it in the process log; until it stops, the records cannot be deleted.";
	}

	private JArray SelectByIds(string entity, IEnumerable<(string Alias, string Path)> columns, IReadOnlyCollection<string> ids,
		DateTimeOffset stopAt, params string[] optionalColumns) {
		string json = applicationClient.ExecutePostRequest(serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select),
			ClassicEntitySchemaQuery.QueryByIds(entity, columns, ids).ToString(Formatting.None), Budget(stopAt, RequestMs),
			maxAttempts: 1);
		return DataServiceSelectResponse.ReadRows(json, optionalColumns);
	}

	private bool CancelAndWait(Guid processId, DateTimeOffset stopAt, TriggerSmokeResult result) {
		try {
			string error = verification.Monitor.Cancel(processId, Budget(stopAt, RequestMs));
			if (!string.IsNullOrEmpty(error)) {
				result.Warnings.Add($"Run {processId} was not cancelled: {error}.");
				return false;
			}
			DateTimeOffset until = Clock().AddMilliseconds(CancelWaitMs);
			if (until > stopAt) {
				until = stopAt;
			}
			while (Clock() < until) {
				if (verification.Monitor.Read(processId, Budget(until, RequestMs)).IsTerminal) {
					return true;
				}
				Sleep((int)Math.Max(1, Math.Min(PollIntervalMs, (until - Clock()).TotalMilliseconds)));
			}
			result.Warnings.Add($"Run {processId} had not stopped after the cancel in the time left; records it uses may "
				+ "refuse deletion.");
			return false;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			result.Warnings.Add($"Run {processId} could not be cancelled: "
				+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name) + ".");
			return false;
		}
	}
}
