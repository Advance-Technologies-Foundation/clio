namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.ProcessModel;
using Clio.Command.RuntimeVerification;
using Clio.Command.StartProcess;
using Clio.Common;
using ErrorOr;
using Newtonsoft.Json;
using StjSerializer = System.Text.Json.JsonSerializer;
using StjJsonException = System.Text.Json.JsonException;

// Deliberately NOT [RequiresPackage]: the endpoint is built into every Creatio, so a gate would only
// break consumers on stands without the package.
public sealed class RunProcessOptions : EnvironmentOptions {

	// A display caption is rejected: captions are not unique.
	public string ProcessName { get; set; } = string.Empty;

	public IReadOnlyDictionary<string, JsonElement> Parameters { get; set; }

	public IReadOnlyList<string> ResultParameters { get; set; }

	public int TimeoutSeconds { get; set; }

	// ENG-103024: a run the platform answers `running` (parked on a user task, a timer, a signal wait or a background
	// element) is polled until it ends or WaitTimeoutSeconds pass. False keeps the launch-only answer.
	public bool Wait { get; set; } = true;

	public int WaitTimeoutSeconds { get; set; } = RunProcessCommand.DefaultWaitTimeoutSeconds;

	// Entities diffed before and after the run; what appeared in them is reported in `created`.
	public IReadOnlyList<string> Watch { get; set; }

	// Deletes what `created` lists after reporting it, cancelling a still-running run first.
	public bool Cleanup { get; set; }

	// When the MCP response deadline falls, set by the tool: past it the tool answers still-running or not-started, so the read of
	// a failed run's log gets only what is left. Null on a path with no such deadline.
	internal DateTimeOffset? ResponseDeadline { get; set; }

	// Set by the MCP tool: decides, with the tool's deadline answer, whether the launch request is sent at all. Null
	// on a path with no response deadline, which always sends.
	internal RunProcessLaunchGate LaunchGate { get; set; }

	// Set by the command when it sends the launch: the version read running alongside it, so the tool's
	// still-running answer can name the version too. Null until then.
	internal Task<ProcessVersionFacts> VersionFacts { get; set; }

	// Set by the MCP tool: cancelled together with the call. The work runs detached from the request, so a caller that
	// cancelled the call (notifications/cancelled, or the server shutting down) is never told what happens next; no
	// cancel or delete may start after that.
	internal CancellationToken CallerCancellation { get; set; }

	// Whether the caller has stopped waiting for this answer.
	internal bool IsCallerGone => CallerCancellation.IsCancellationRequested;
}

/// <summary>
/// Decides, once, between sending a run-process launch request and answering that nothing was launched.
/// </summary>
/// <remarks>
/// <para>
/// The MCP tool answers at its response deadline while the launch carries on detached in the server process. Before
/// ENG-102333 the answer was "launched and still running" whatever the launch had reached, so it was held back to
/// 150 s - long enough that a client giving up at 60 s restarted the MCP server instead. Resolving the model
/// and logging in come first and can take most of a minute on a busy or reloading environment, so "the request was
/// sent" is the one fact the answer can rest on, and this gate makes it exact: whichever side claims the gate first
/// wins, so a request is never sent after the answer said it was not.
/// </para>
/// <para>
/// A sent request still does not prove a launch: a request the environment had only queued can be dropped with its
/// connection when the MCP server restarts. The answer says so. A caller that cancels its call withdraws the gate
/// too, so a launch nobody is waiting for never starts afterwards.
/// </para>
/// </remarks>
internal sealed class RunProcessLaunchGate {

	private const int Open = 0;
	private const int Sent = 1;
	private const int Withdrawn = 2;

	private int _state = Open;
	private long _sentUtcTicks;

	/// <summary>Gets when the launch request was sent, or <see langword="null"/> when it was not.</summary>
	internal DateTime? SentUtc => Volatile.Read(ref _state) == Sent
		? new DateTime(Interlocked.Read(ref _sentUtcTicks), DateTimeKind.Utc)
		: null;

	/// <summary>Claims the gate for sending the launch request.</summary>
	/// <param name="nowUtc">The time the request is sent.</param>
	/// <returns><see langword="true"/> to send it; <see langword="false"/> when the answer already said nothing was launched.</returns>
	internal bool TryMarkSent(DateTime nowUtc) {
		// Written before the exchange, which is a full fence, so a reader that sees Sent sees the time too.
		Interlocked.Exchange(ref _sentUtcTicks, nowUtc.Ticks);
		return Interlocked.CompareExchange(ref _state, Sent, Open) == Open;
	}

	/// <summary>Claims the gate for an answer that says nothing was launched.</summary>
	/// <returns><see langword="true"/> when the request had not been sent, and now never will be.</returns>
	internal bool TryWithdraw() => Interlocked.CompareExchange(ref _state, Withdrawn, Open) == Open;
}

public sealed class RunProcessResponse {

	// A platform status lowercased, or not-started / queued-background / still-running. Null when the call
	// was rejected before launch.
	[JsonProperty("status")]
	[System.Text.Json.Serialization.JsonPropertyName("status")]
	public string Status { get; set; }

	// Also the primary key of the run's SysProcessLog row.
	[JsonProperty("processId")]
	[System.Text.Json.Serialization.JsonPropertyName("processId")]
	public string ProcessId { get; set; }

	// The code the call named and the launch request carried - the version a synchronous run executes (a queued one
	// is re-resolved by the platform; see the warnings). Null when the call was rejected before a request was sent.
	[JsonProperty("versionName")]
	[System.Text.Json.Serialization.JsonPropertyName("versionName")]
	public string VersionName { get; set; }

	// Whether the process library reports that version as the family's active one. Null when it could not be
	// established - never read as "active".
	[JsonProperty("isActiveVersion")]
	[System.Text.Json.Serialization.JsonPropertyName("isActiveVersion")]
	public bool? IsActiveVersion { get; set; }

	// The code of the version the platform's own triggers start, when it could be established.
	[JsonProperty("activeVersionName")]
	[System.Text.Json.Serialization.JsonPropertyName("activeVersionName")]
	public string ActiveVersionName { get; set; }

	[JsonProperty("resultParameterValues")]
	[System.Text.Json.Serialization.JsonPropertyName("resultParameterValues")]
	public Dictionary<string, object> ResultParameterValues { get; set; }

	// The result parameters whose values were replaced by RunProcessCommand.WithheldMarker: the process calls a
	// web service or reads a SecureText setting, and the value's type could carry a credential. Null when none was.
	[JsonProperty("withheldResultParameters", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("withheldResultParameters")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public List<string> WithheldResultParameters { get; set; }

	// The elements a run that is still running is parked on, after the wait.
	[JsonProperty("waitingOn")]
	[System.Text.Json.Serialization.JsonPropertyName("waitingOn")]
	public List<WaitingElement> WaitingOn { get; set; }

	// Records that appeared in the watched entities during the run. Null when nothing was watched.
	[JsonProperty("created")]
	[System.Text.Json.Serialization.JsonPropertyName("created")]
	public List<CreatedRecord> Created { get; set; }

	// What cleanup deleted and what it could not. Null when cleanup was not asked for or nothing ran.
	[JsonProperty("cleanup")]
	[System.Text.Json.Serialization.JsonPropertyName("cleanup")]
	public CleanupReport Cleanup { get; set; }

	[JsonProperty("warnings")]
	[System.Text.Json.Serialization.JsonPropertyName("warnings")]
	public List<string> Warnings { get; set; } = [];

	// The failure signal of this response.
	[JsonProperty("error")]
	[System.Text.Json.Serialization.JsonPropertyName("error")]
	public string Error { get; set; }
}

public class RunProcessCommand(
	IProcessModelGenerator generator,
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IProcessRunLogReader processRunLogReader,
	IProcessVersionLibReader versionLibReader,
	ILogger logger,
	IRunVerificationServices verification,
	EnvironmentSettings environmentSettings,
	IProcessCredentialSourceDetector credentialSources)
	: Command<RunProcessOptions> {

	private readonly IProcessRunMonitor runMonitor = verification.Monitor;
	private readonly ICreatedRecordWatcher recordWatcher = verification.Watcher;
	private readonly ICreatedRecordCleaner recordCleaner = verification.Cleaner;
	private readonly IRunRecordProvenance recordProvenance = verification.Provenance;

	internal const int DefaultWaitTimeoutSeconds = 20;
	internal const int MaxWaitTimeoutSeconds = 300;
	internal const int MaxWatchedEntities = 5;

	// Each verification request is bounded by this, and by what is left of the response deadline.
	private const int VerificationRequestMs = 10_000;
	private const int PollIntervalMs = 1_000;
	private const int MaxConsecutiveFailedReads = 3;
	private const int CancelWaitMs = 10_000;
	private const int MinimumDestructiveRequestMs = 1_000;
	private const int CaptureBudgetMs = 12_000;

	// Reserved out of the response deadline for what follows the wait, so the answer carries it.
	private const int WaitReserveMs = 3_000;
	private const int CollectReserveMs = 6_000;
	private const int CleanupReserveMs = 15_000;
	// Reserved for the message-wait read after the wait, when the process has message waits. The last poll may run
	// WaitReserveMs past the wait's end, into this reserve, so it is that plus the read's own 3 s.
	private const int MessageWaitReserveMs = WaitReserveMs + 3_000;

	// Test seam: how the wait sleeps between polls.
	internal Action<int> Sleep { get; set; } = Thread.Sleep;

	// Test seam: the clock the wait and the message-wait read after it keep time by.
	internal Func<DateTimeOffset> UtcNow { get; set; } = () => DateTimeOffset.UtcNow;

	// Code 2 is `Done` in Terrasoft.Core.Process.ProcessStatus but `Completed` in the SysProcessStatus
	// lookup a polled SysProcessLog points at, so a caller comparing the two matches on the lookup name.
	private static readonly Dictionary<int, string> StatusNames = new() {
		[0] = "inactive",
		[1] = "running",
		[2] = "completed",
		[3] = "error",
		[4] = "cancelled",
		[5] = "cancelling"
	};

	private const string QueuedBackgroundStatus = "queued-background";
	internal const string NotStartedStatus = "not-started";
	// Answered by the tool at its response deadline: the launch was sent, and there is no verdict.
	internal const string StillRunningStatus = "still-running";

	private const int InactiveStatus = 0;
	private const int RunningStatus = 1;
	private const int ErrorStatus = 3;
	private const int CancelledStatus = 4;

	private const string ManualStartRefusedCode = "ProcessCannotBeManuallyStartedException";

	// ProcessModel.GetScriptTaskMethod looks the element's <name>Execute up in the methods wrapper of the LOADED
	// assembly, so a script task saved since the last compile is missing there and the run throws this when it
	// reaches the element - after the elements before it ran. An exception the script itself throws is swallowed
	// by the element and arrives with NO errorCode, so this code does not come from user C#; another platform
	// lookup can still raise it, hence "most often".
	private const string MissingCompiledMethodCode = "KeyNotFoundException";

	// The platform puts the exception's type name in errorCode (ResponseUtils.CreateErrorInfo, measured as the short
	// name); a full name is accepted too, so the hint does not depend on which of the two a platform version sends.
	private static bool IsMissingCompiledMethod(string errorCode) =>
		string.Equals(errorCode, MissingCompiledMethodCode, StringComparison.Ordinal)
		|| (errorCode?.EndsWith("." + MissingCompiledMethodCode, StringComparison.Ordinal) ?? false);

	// The class of a custom user task lives in this namespace, and the runtime names the class it cannot find. The type
	// name of the exception is not enough: any code of a process can fail to load another type.
	private const string UserTaskNamespace = "Terrasoft.Core.Process.Configuration.";

	private static bool IsMissingUserTaskType(string errorCode, string message) =>
		(message?.Contains(UserTaskNamespace, StringComparison.Ordinal) ?? false)
		&& ((errorCode?.EndsWith("TypeLoadException", StringComparison.Ordinal) ?? false)
			|| message.Contains("Could not load type", StringComparison.Ordinal));

	// A package compile ends with the rebuild of the client content, and only then does a .NET Framework site reload
	// (measured: 12 minutes after the build, under a minute with changed-only). The compile has already answered by
	// then, so an agent restarts the site for nothing unless the failed run itself says to wait.
	internal static string BuildMissingUserTaskTypeHint(bool isNetCore) {
		const string cause = " The running code does not have this class: it is most often a custom user task whose "
			+ "package is not compiled yet, or whose new code is not loaded yet. The run stops when it reaches that "
			+ "element, and the elements before it may already have run: check what they changed before you run again.";
		const string neverCompiled = " If it was never compiled, ask the user, then run compile-creatio with package-name "
			+ "set to the package of the task and changed-only=true; " + UserTaskCompilation.OlderCoreAdvice + ".";
		return isNetCore
			? cause + " If the package compiled successfully and no restart followed, do not compile again: ask the user, "
				+ "then run restart-by-environment-name. If a restart followed too, stop and tell the user."
				+ neverCompiled
			: cause + " If the package compiled successfully less than 30 minutes ago, wait and run again, do not compile "
				+ "or restart: the site reloads by itself, within a few minutes after a compile with changed-only, "
				+ "after another one only when all client content is rebuilt. If it is longer "
				+ "ago, ask the user before a restart." + neverCompiled;
	}

	// The read of a failed run's log gets what is left of the MCP response deadline, less this margin for building
	// and sending the answer, and is skipped when less than the minimum would be left.
	private const int LogReadMarginMs = 3_000;
	private const int MinimumLogReadMs = 1_000;

	// The host comes from the environment's registration, not from the agent's memory of an earlier compile answer:
	// only a .NET Framework host reloads after a compile, so only there can a short wait help, and a .NET (Core) host
	// runs a compile's code only after the application restarts (ENG-105744).
	internal static string BuildMissingCompiledMethodHint(string processCode, bool isNetCore) {
		string cause = $" This is most often a script task saved since '{processCode}' was last compiled, so the "
			+ "compiled code does not have it yet: the run stops when it reaches that element, and the elements before "
			+ "it may already have run.";
		if (!isNetCore) {
			// The marker sentences stay on this branch: an environment registered without IsNetCore can still be a
			// .NET (Core) host, and then only the compile's own warning tells - a real .NET Framework host never
			// prints it, so they are safe there. The stop comes FIRST, as on the other branch.
			return cause + " If that compile said the process "
				+ $"{CompileBusinessProcessCommand.RestartRequiredMarker}, the application already restarted after it "
				+ "and the process has not changed since, do not compile or restart again: tell the user that the "
				+ "restart did not make the compiled code run. If that compile said so and no restart followed it, the "
				+ "host is .NET (Core) whatever its registration says: do not compile again - ask the user, then run "
				+ "restart-by-environment-name. If a process-name compile of it succeeded only minutes ago, the runtime "
				+ "may still be reloading: run again in about two minutes before compiling again. Otherwise ask the "
				+ $"user, then run compile-creatio with process-name set to '{processCode}'.";
		}
		// The FIRST sentence is the stop: a restart is necessary on this host but was not proven sufficient (two
		// stands kept failing after one), and an agent that acts on the first case that matches must meet the stop
		// before the compile, or it compiles once more on the way.
		return cause + " This .NET (Core) host runs the configuration assembly it loaded at startup, so a compile "
			+ "takes effect only after the application restarts. If the application already restarted after a "
			+ "successful process-name compile of it and the process has not changed since, do not compile or "
			+ "restart again: tell the user that the restart did not make the compiled code run. If a process-name "
			+ "compile of it succeeded and no restart followed it (that compile said the process "
			+ $"{CompileBusinessProcessCommand.RestartRequiredMarker}), do not compile again: ask the user, then run "
			+ "restart-by-environment-name (it reloads the application for every user). If the process changed after "
			+ "that compile, or it was never compiled, ask the user, then run compile-creatio with process-name set to "
			+ $"'{processCode}', and restart after it.";
	}

	// ENG-101880: run-process launches exactly the version it is given, so a version that is not the active one
	// runs as asked - and a caller who meant "the process" must hear that the environment itself runs another.
	internal static string BuildNotActiveVersionNote(string processCode, string activeVersionName,
		bool verdictPending = false) =>
		$"'{processCode}' {RanOrLaunched(verdictPending)}, but it is NOT the active version of its process: the platform's own "
		+ "triggers, schedules and sub-process calls start "
		+ (string.IsNullOrWhiteSpace(activeVersionName) ? "the active version" : DescribeSchemaName(activeVersionName))
		+ ". Such a run verifies a version without activating it; activating it is a separate step "
		+ "(set-active-business-process-version), taken only when the user asks for it.";

	internal static string BuildQueuedBackgroundNote(string processCode) =>
		$"'{processCode}' starts in background mode, so the platform queued it and returned no process id, "
		+ "no status and no result parameters. This is not an error — for a fire-and-forget process the "
		+ "launch IS the outcome. clio cannot report whether the run succeeded; judge it by the process's "
		+ "own effects. Requesting result-parameters forces the same process to run synchronously instead, "
		+ "which is the only way to get a verdict for it.";

	internal static string BuildRefusalMessage(string processCode, string errorCode, string message) {
		// Fenced: the platform's wording reaches an agent through the MCP result, and it can quote stored text.
		string detail = UntrustedText.Fenced(message) ?? "the platform returned no details";
		if (string.Equals(errorCode, ManualStartRefusedCode, StringComparison.Ordinal)) {
			return $"'{processCode}' cannot be launched: {detail}. Nothing was started. A process whose only "
				+ "start events are automatic runs when its own trigger fires (a record signal, a timer, a "
				+ "schedule) and has no manual entry point, so no run-process call can ever start it — cause "
				+ "the trigger instead, or add a manual start event to the process. A message start has no trigger "
				+ "of its own to cause: its message comes only from a message throw in the same run, so a process "
				+ "with nothing but message starts needs a simple, signal or timer start as well.";
		}
		return $"'{processCode}' was not started: {detail}."
			+ DescribeErrorCode(errorCode);
	}

	// True only for an accepted launch with no failure verdict.
	public virtual bool TryRun(RunProcessOptions options, out RunProcessResponse response) {
		if (string.IsNullOrWhiteSpace(options.ProcessName)) {
			response = Failure("process-name is required");
			return false;
		}
		string verificationError = ValidateVerificationOptions(options);
		if (verificationError is not null) {
			response = Failure(verificationError);
			return false;
		}

		ErrorOr<ProcessModel.ProcessModel> resolved = generator.Generate(new GenerateProcessModelCommandOptions {
			Code = options.ProcessName,
			Culture = "en-US"
		});
		if (resolved.IsError) {
			response = Failure(string.Join("; ", resolved.Errors.Select(e => $"{e.Code} - {e.Description}")));
			return false;
		}

		ProcessModel.ProcessModel model = resolved.Value;
		if (!string.Equals(model.Code, options.ProcessName, StringComparison.Ordinal)) {
			response = Failure(BuildCaptionRejectedMessage(options.ProcessName, model.Code));
			return false;
		}

		List<ProcessParameter> signature = model.Parameters ?? [];

		if (!TryBuildParameterValues(options.Parameters, signature, out ProcessStartArgs.ParameterValues[] values,
				out string parameterError)) {
			response = Failure(parameterError);
			return false;
		}

		if (!TryValidateResultParameters(options.ResultParameters, signature, out string resultError)) {
			response = Failure(resultError);
			return false;
		}

		IReadOnlyDictionary<string, string> withheld = FindWithheld(model, options, out string credentialSource);
		IReadOnlyList<MessageWait> messageWaits = FindMessageWaits(model.FlowElements);

		WatchBaseline baseline = null;
		if (options.Watch is { Count: > 0 }) {
			// Bounded so the baseline cannot spend the response time the launch itself needs.
			baseline = recordWatcher.Capture(options.Watch, RequestBudget(options.ResponseDeadline),
				DateTimeOffset.UtcNow.AddMilliseconds(CaptureBudgetMs));
		}

		Launch(options, model, values, out response);
		Verify(options, response, baseline, messageWaits);
		Withhold(response, withheld, options.ResultParameters);
		WithholdTitles(response, credentialSource);
		MaskCredentialShapes(response);
		return response.Error is null;
	}

	/// <summary>The value run-process returns in place of one that may hold a credential.</summary>
	internal const string WithheldMarker = "[withheld]";

	// The check reads the processes sub-process elements call and the types of the settings the process reads, before
	// the launch: it gets at most this, and never the part of the response deadline the launch and its verdict need.
	// What it could not read in time counts as a source.
	private const int CredentialCheckBudgetMs = 8_000;
	private const int CredentialCheckReserveMs = 20_000;

	// The result types (as DataValueTypeMap resolves them) that cannot carry a credential: a flag, a number, a date or a
	// time. Everything else - text, a Guid or lookup, a collection, an unknown type - may.
	private static readonly HashSet<Type> ValueTypesThatCannotCarryACredential = [
		typeof(bool), typeof(int), typeof(float), typeof(decimal), typeof(DateTime), typeof(DateOnly), typeof(TimeOnly)
	];

	// ENG-105475: a process can hand a credential back as a result value in two ways - a Call web service element's
	// response may echo the request it was sent (the Authorization header, a key filled in from a system setting), and
	// the platform decrypts a SecureText setting a parameter or a formula reads. clio cannot recognise such a key by
	// value, so in such a process only results whose type cannot carry one are returned; a failed check withholds the
	// same way. Hygiene for the agent's context, not a security boundary: whoever can run a process can read the
	// settings through the platform. The check is skipped when no requested result could carry a credential anyway.
	private IReadOnlyDictionary<string, string> FindWithheld(ProcessModel.ProcessModel model, RunProcessOptions options,
		out string source) {
		source = null;
		Dictionary<string, string> withheld = new(StringComparer.Ordinal);
		List<string> candidates = (options.ResultParameters ?? [])
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Where(name => FindParameter(model.Parameters ?? [], name)?.DataValueTypeResolved is not { } type
				|| !ValueTypesThatCannotCarryACredential.Contains(type))
			.Distinct(StringComparer.Ordinal)
			.ToList();
		bool watched = options.Watch is { Count: > 0 };
		if (candidates.Count == 0 && !watched) {
			return withheld;
		}
		DateTimeOffset stopAt = DateTimeOffset.UtcNow.AddMilliseconds(CredentialCheckBudgetMs);
		if (options.ResponseDeadline is { } deadline && deadline.AddMilliseconds(-CredentialCheckReserveMs) < stopAt) {
			stopAt = deadline.AddMilliseconds(-CredentialCheckReserveMs);
		}
		try {
			source = credentialSources.FindCredentialSource(model, stopAt);
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			source = $"could not be checked for a credential source ({exception.GetType().Name})";
		}
		if (source is null) {
			return withheld;
		}
		foreach (string name in candidates) {
			withheld[name] = source;
		}
		return withheld;
	}

	/// <summary>
	/// Replaces the withheld values with <see cref="WithheldMarker"/>, lists them and explains why. A value the platform
	/// returned for a name that was not requested is withheld too, whatever its type: only a requested name was checked.
	/// </summary>
	/// <param name="response">The answer whose values are replaced.</param>
	/// <param name="withheld">The requested names to withhold, each with why the process may return a credential.</param>
	/// <param name="requested">The names the run was asked to return.</param>
	internal static void Withhold(RunProcessResponse response, IReadOnlyDictionary<string, string> withheld,
		IReadOnlyList<string> requested) {
		if (response.ResultParameterValues is not { Count: > 0 } values) {
			return;
		}
		// Matched ignoring case so that a spelling difference cannot let a value through.
		Dictionary<string, string> byName = new(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, string> entry in withheld ?? new Dictionary<string, string>()) {
			byName.TryAdd(entry.Key, entry.Value);
		}
		HashSet<string> asked = new(requested ?? [], StringComparer.OrdinalIgnoreCase);
		List<string> sourced = [];
		List<string> unrequested = [];
		string reason = null;
		foreach (string name in values.Keys.ToList()) {
			if (byName.TryGetValue(name, out string why)) {
				reason ??= why;
				sourced.Add($"'{name}'");
			}
			else if (!asked.Contains(name)) {
				unrequested.Add($"'{name}'");
			}
			else {
				continue;
			}
			values[name] = WithheldMarker;
			(response.WithheldResultParameters ??= []).Add(name);
		}
		if (sourced.Count > 0) {
			(response.Warnings ??= []).Add(BuildWithheldNote(sourced, reason, response.ProcessId));
		}
		if (unrequested.Count > 0) {
			(response.Warnings ??= []).Add($"resultParameterValues {string.Join(", ", unrequested)} are withheld as "
				+ $"{WithheldMarker}: the platform returned them although they were not requested, so they were not "
				+ "checked for a credential. Request them by code to read them.");
		}
	}

	private static string BuildWithheldNote(IReadOnlyList<string> names, string reason, string processId) =>
		$"resultParameterValues {string.Join(", ", names)} are withheld as {WithheldMarker}: the process {reason}, so a "
		+ "text, Guid or collection result may hold a credential - an API can echo the credentials it was sent, and the "
		+ "platform decrypts a SecureText setting a process reads - and clio never returns one. Flags, numbers and dates "
		+ "(Success, StatusCode) are returned. The run itself is not affected: judge it by status, those values and its "
		+ "effects; the user can see the values in Creatio, in the process log"
		+ (string.IsNullOrEmpty(processId) ? string.Empty : $" of run {processId}")
		+ " with tracing on for the process. Do not try to read them another way, and do not change the process to "
		+ "expose them.";

	// The title of a record the run created or cleanup touched can be any column it wrote - an echoed key included - so
	// in a process with a credential source it is withheld; the entity and id stay.
	internal static void WithholdTitles(RunProcessResponse response, string source) {
		if (source is null) {
			return;
		}
		response.Created = WithholdTitles(response.Created);
		if (response.Cleanup is { } cleanup) {
			cleanup.Deleted = WithholdTitles(cleanup.Deleted);
			cleanup.Skipped = WithholdTitles(cleanup.Skipped);
		}
	}

	private static List<CreatedRecord> WithholdTitles(List<CreatedRecord> records) =>
		records?.Select(record => record is null || string.IsNullOrEmpty(record.Title)
				? record
				: record with { Title = WithheldMarker })
			.ToList();

	/// <summary>
	/// Hides credentials recognisable by their shape in text the server wrote - the run's error, a result value, the
	/// title of a record it created - which the per-process rule does not reach (a Script task whose code reads a
	/// setting or calls an API itself). clio's own warnings are left alone.
	/// </summary>
	/// <param name="response">The answer to mask in place.</param>
	internal static void MaskCredentialShapes(RunProcessResponse response) {
		response.Error = CredentialShapeMasker.Mask(response.Error);
		response.Created = MaskTitles(response.Created);
		if (response.Cleanup is { } cleanup) {
			cleanup.Deleted = MaskTitles(cleanup.Deleted);
			cleanup.Skipped = MaskTitles(cleanup.Skipped);
		}
		if (response.ResultParameterValues is not { Count: > 0 } values) {
			return;
		}
		List<string> masked = [];
		foreach (string name in values.Keys.ToList()) {
			object original = values[name];
			object result = MaskValue(original);
			if (!ReferenceEquals(result, original) && StjSerializer.Serialize(result) != StjSerializer.Serialize(original)) {
				masked.Add($"'{name}'");
			}
			values[name] = result;
		}
		// A business text can look like a credential ("Password: reset sent"); the caller learns the value was changed
		// rather than reading the replacement as data.
		if (masked.Count > 0) {
			(response.Warnings ??= []).Add($"resultParameterValues {string.Join(", ", masked)} had text that looks "
				+ "like a credential (an Authorization or Bearer value, a secret-named field or pair) replaced by "
				+ "[redacted]; the rest of each value is as the run returned it. The user can see the original in "
				+ "Creatio's process log.");
		}
	}

	private static List<CreatedRecord> MaskTitles(List<CreatedRecord> records) =>
		records?.Select(record => record is null ? null : record with { Title = CredentialShapeMasker.Mask(record.Title) })
			.ToList();

	// A collection is masked string by string, never as raw JSON text: a rule meeting an escape could break the
	// document, and an escaped character could split a token so that no rule matched it.
	private static object MaskValue(object value) {
		switch (value) {
			case string text:
				return CredentialShapeMasker.Mask(text);
			case JsonElement { ValueKind: JsonValueKind.String } element: {
				string original = element.GetString();
				string masked = CredentialShapeMasker.Mask(original);
				return masked == original ? value : masked;
			}
			case JsonElement { ValueKind: JsonValueKind.Object or JsonValueKind.Array } element: {
				System.Text.Json.Nodes.JsonNode node = System.Text.Json.Nodes.JsonNode.Parse(element.GetRawText());
				return node is null ? value : StjSerializer.SerializeToElement(MaskNode(node));
			}
			default:
				return value;
		}
	}

	private static System.Text.Json.Nodes.JsonNode MaskNode(System.Text.Json.Nodes.JsonNode node) {
		switch (node) {
			case System.Text.Json.Nodes.JsonObject json:
				return MaskObject(json);
			case System.Text.Json.Nodes.JsonArray array:
				return MaskArray(array);
			case System.Text.Json.Nodes.JsonValue leaf when leaf.TryGetValue(out string text):
				string masked = CredentialShapeMasker.Mask(text);
				return masked == text ? leaf : System.Text.Json.Nodes.JsonValue.Create(masked);
			default:
				return node;
		}
	}

	private static System.Text.Json.Nodes.JsonObject MaskObject(System.Text.Json.Nodes.JsonObject json) {
		foreach (string key in json.Select(pair => pair.Key).ToList()) {
			if (json[key] is { } child) {
				json[key] = MaskProperty(key, child);
			}
		}
		return json;
	}

	// A string under a secret name (a Password or ApiKey column) goes whole: the leaf alone does not say what it is.
	private static System.Text.Json.Nodes.JsonNode MaskProperty(string key, System.Text.Json.Nodes.JsonNode child) =>
		child is System.Text.Json.Nodes.JsonValue leaf && leaf.TryGetValue(out string _) && CredentialShapeMasker.IsSecretName(key)
			? System.Text.Json.Nodes.JsonValue.Create("[redacted]")
			: MaskNode(child.DeepClone());

	private static System.Text.Json.Nodes.JsonArray MaskArray(System.Text.Json.Nodes.JsonArray array) {
		for (int i = 0; i < array.Count; i++) {
			if (array[i] is { } child) {
				array[i] = MaskNode(child.DeepClone());
			}
		}
		return array;
	}

	// Rejected before anything is read or launched.
	internal static string ValidateVerificationOptions(RunProcessOptions options) {
		if (options.WaitTimeoutSeconds is < 0 or > MaxWaitTimeoutSeconds) {
			return $"wait-timeout must be between 0 and {MaxWaitTimeoutSeconds} seconds.";
		}
		IReadOnlyList<string> watch = options.Watch ?? [];
		if (watch.Count > MaxWatchedEntities) {
			return $"watch takes at most {MaxWatchedEntities} entities.";
		}
		string invalid = watch.FirstOrDefault(name => !CreatedRecordWatcher.IsValidEntityName(name));
		if (watch.Count > 0 && (invalid is not null || watch.Any(string.IsNullOrWhiteSpace))) {
			return $"watch must list entity schema names (letters, digits, underscore); '{invalid}' is not one.";
		}
		if (options.Cleanup && watch.Count == 0) {
			return "cleanup deletes only what the run created in the watched entities, so it needs watch: list the "
				+ "entities the process creates records in (for example [\"Activity\"]).";
		}
		return null;
	}

	// ENG-103024: waits for a parked run, reports what it created in the watched entities, and cleans up.
	private void Verify(RunProcessOptions options, RunProcessResponse response, WatchBaseline baseline,
		IReadOnlyList<MessageWait> messageWaits) {
		bool launched = response.Status is not null && response.Status != NotStartedStatus;
		if (!launched) {
			return;
		}
		Guid.TryParse(response.ProcessId, out Guid processId);
		if (options.Wait && processId != Guid.Empty && response.Status == StatusNames[RunningStatus]) {
			WaitForRun(options, response, processId, messageWaits);
		}
		if (baseline is null) {
			return;
		}
		if (response.Status == QueuedBackgroundStatus) {
			// A queued run has not executed yet, so a diff now would read as "the run created nothing", and a cleanup
			// could never catch what it creates later.
			(response.Warnings ??= []).Add("`created` is not reported and nothing was cleaned up: the platform queued "
				+ "the run, so it had not executed yet when clio could look. Read the watched entities later, or launch "
				+ "with result-parameters, which makes the run synchronous.");
			return;
		}
		if (options.IsCallerGone) {
			// Nobody reads this answer any more; nothing is cancelled or deleted on the caller's behalf.
			return;
		}
		// Bounded like every later step, so the records are read before the tool answers rather than after.
		WatchOutcome outcome = recordWatcher.Collect(baseline, RequestBudget(options.ResponseDeadline),
			options.ResponseDeadline?.AddMilliseconds(-WaitReserveMs));
		response.Created = outcome.Created;
		(response.Warnings ??= []).AddRange(outcome.Warnings);
		if (options.Cleanup) {
			CleanUp(options, response, processId, baseline);
		}
	}

	private void WaitForRun(RunProcessOptions options, RunProcessResponse response, Guid processId,
		IReadOnlyList<MessageWait> messageWaits) {
		int reserveMs = WaitReserveMs
			+ (options.Watch is { Count: > 0 } ? CollectReserveMs : 0)
			+ (options.Cleanup ? CleanupReserveMs : 0)
			+ (messageWaits.Count > 0 ? MessageWaitReserveMs : 0);
		DateTimeOffset started = UtcNow();
		DateTimeOffset until = started.AddSeconds(options.WaitTimeoutSeconds);
		bool cutByDeadline = false;
		if (options.ResponseDeadline is { } deadline && deadline.AddMilliseconds(-reserveMs) < until) {
			until = deadline.AddMilliseconds(-reserveMs);
			cutByDeadline = true;
		}
		ProcessRunState state = PollUntilEnd(options, processId, until, out string readError);
		if (options.IsCallerGone) {
			// The caller cancelled the call: nobody reads this answer, and nothing more is done for it.
			return;
		}
		if (state is null && readError is not null) {
			(response.Warnings ??= []).Add("The run is still running and its state could not be read while waiting: "
				+ readError + $". Read SysProcessLog row {processId} for the outcome.");
			return;
		}
		if (readError is not null) {
			(response.Warnings ??= []).Add("The last read of the run's state failed (" + readError + "); the state "
				+ "reported is the one read before it.");
		}
		int waitedSeconds = (int)Math.Round((UtcNow() - started).TotalSeconds);
		state = AddParkedMessageWaits(options, processId, state, messageWaits);
		ApplyRunState(response, state, waitedSeconds, cutByDeadline ? options.WaitTimeoutSeconds : null,
			environmentSettings.IsNetCore);
	}

	// The platform logs no row for a message wait (nor for a message throw or a start event), so the running elements
	// the monitor reads never name one; a run parked only on one read as waiting on nothing. Read once, after the
	// wait: it changes no verdict.
	private ProcessRunState AddParkedMessageWaits(RunProcessOptions options, Guid processId, ProcessRunState state,
		IReadOnlyList<MessageWait> messageWaits) {
		if (messageWaits.Count == 0 || state is not { Found: true, StatusValue: RunningStatus }) {
			return state;
		}
		int budgetMs = MessageWaitReadBudget(options, UtcNow());
		if (budgetMs <= 0) {
			return WithNote(state, "The message waits the run may be parked on were not read: too little of the "
				+ "response time was left after the wait.");
		}
		MessageWaitReading reading;
		try {
			reading = runMonitor.ReadMessageWaits(processId, messageWaits, budgetMs) ?? MessageWaitReading.None;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			return WithNote(state, "The message waits the run may be parked on were not read: "
				+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name) + ".");
		}
		ProcessRunState read = reading.Parked is { Count: > 0 }
			? state with { WaitingOn = [.. state.WaitingOn, .. reading.Parked] }
			: state;
		return reading.Unconfirmed is { Count: > 0 }
			? WithNote(read, "The run may also be parked on the message wait(s) "
				+ string.Join(", ", reading.Unconfirmed.Select(caption => UntrustedText.Fenced(caption)))
				+ ": the log cannot show whether the run went past them - what follows them is also reached another "
				+ "way, or is a gateway while no gateway of this run has a log row (gateways are logged from platform "
				+ "8.3.4, where a feature can turn it off).")
			: read;
	}

	private static ProcessRunState WithNote(ProcessRunState state, string note) =>
		state with { Note = string.IsNullOrEmpty(state.Note) ? note : state.Note + " " + note };

	// The message-wait read gets what the response deadline leaves after what still follows it (the watched-entity read
	// and the cleanup) and the answer's own WaitReserveMs: the wait keeps MessageWaitReserveMs for it, so a deadline that
	// cuts the wait leaves it at least 3 s. The wait ends WaitReserveMs + C + MessageWaitReserveMs before the deadline
	// (C = the collect and cleanup reserves), its last poll may run WaitReserveMs past that, so the read starts with
	// WaitReserveMs + C + 3 s left and gets the 3 s. With less than MinimumMessageWaitReadMs left it is skipped, with a
	// note.
	private const int MinimumMessageWaitReadMs = 1_000;

	internal static int MessageWaitReadBudget(RunProcessOptions options, DateTimeOffset now) {
		if (options.ResponseDeadline is not { } deadline) {
			return VerificationRequestMs;
		}
		double left = (deadline - now).TotalMilliseconds - WaitReserveMs
			- (options.Watch is { Count: > 0 } ? CollectReserveMs : 0)
			- (options.Cleanup ? CleanupReserveMs : 0);
		return left < MinimumMessageWaitReadMs ? 0 : (int)Math.Min(left, VerificationRequestMs);
	}

	// How many unlogged or always-passed elements (parallel splits, message throws) a chain into or out of a message wait
	// walks through; a deeper nesting only loses the wait from waitingOn.
	private const int MaxStepsAroundAMessageWait = 4;

	// The message waits of the process, each with the elements whose rows show that a run reached it and went past it.
	// The platform logs no row for a message wait, a message throw or a start event, so both are read from the
	// elements around the wait. A way in is the source of each flow into it, then back through parallel splits and
	// message throws (each passes its one way in to every way out). A flow that only a choice takes proves nothing - a
	// conditional or default flow, one out of an exclusive gateway that is no merge, or one out of an inclusive or
	// event-based gateway: the run may have taken another branch - so it is left out, and a wait reached only that way
	// is never named. The one flow out of an exclusive merge is no choice: the merge passes each arrival on. A way in
	// that ends at the start event counts one arrival, as every run passes it once. A way out is the target of each
	// flow out of it, then on through message throws; a way out to an element another flow also reaches is kept apart,
	// as its rows may come from the other flow: a plain element or an exclusive or inclusive merge, which logs each
	// time any flow passes it. A way out to a parallel join is kept apart too, with the join's other ways in: the join writes no row
	// until every branch into it has arrived (measured on core 10.1.38, CrtProcessBuilder 1.6.6.280), so its row
	// shows the wait's branch went past, but a missing row may mean it waits on another branch. A join way in that
	// shows no arrival - one a choice takes, or one from the wait itself whose walk back finds nothing logged - cannot
	// show the other branch is in, so that join leaves the wait reported as possible unless another way out of the
	// wait proves it. Gateways log only from platform 8.3.4 (#RND-64267) and while a feature keeps it on, so every
	// gateway of the process is listed and the monitor trusts a gateway's missing row only once a gateway of the process
	// has a row in this run; until then a join or merge on a way in is read through its own ways in. Two message waits
	// in a row with nothing logged between them cannot be told apart: the first is named, as nothing shows the run went
	// past it.
	internal static IReadOnlyList<MessageWait> FindMessageWaits(IReadOnlyList<ProcessModel.FlowElement> elements) {
		if (elements is not { Count: > 0 }) {
			return [];
		}
		// Only the flows a run travels: an association or a message flow also has a source and a target.
		List<ProcessModel.FlowElement> flows = elements
			.Where(element => element is not null && element.SourceRefUId is not null && element.TargetRefUId is not null
				&& element.EventType is not (ProcessModel.ManagerMap.EventType.DataAssociation
					or ProcessModel.ManagerMap.EventType.MessageFlow
					or ProcessModel.ManagerMap.EventType.Association))
			.GroupBy(element => element.UId)
			.Select(group => group.First())
			.ToList();
		Dictionary<Guid, ProcessModel.FlowElement> nodes = elements
			.Where(element => element is not null && element.SourceRefUId is null && element.TargetRefUId is null)
			.GroupBy(element => element.UId)
			.ToDictionary(group => group.Key, group => group.First());
		List<Guid> gateways = nodes.Keys.Where(uId => IsGateway(uId, nodes)).ToList();
		List<MessageWait> waits = [];
		foreach (ProcessModel.FlowElement wait in nodes.Values.Where(node =>
				node.EventType is ProcessModel.ManagerMap.EventType.IntermediateCatchMessageEvent)) {
			List<IReadOnlyList<Guid>> incoming = flows
				.Where(flow => flow.TargetRefUId == wait.UId && IsTakenWithoutAChoice(flow, nodes, flows))
				.Select(flow => (IReadOnlyList<Guid>)WalkBack(flow.SourceRefUId.Value, nodes, flows))
				.ToList();
			List<List<Guid>> waysOut = flows
				.Where(flow => flow.SourceRefUId == wait.UId)
				.Select(flow => WalkForward(flow.TargetRefUId.Value, nodes, flows))
				.ToList();
			// An element another flow also reaches has rows the wait did not cause, so they prove no departure.
			List<IReadOnlyList<Guid>> outgoing = waysOut
				.Where(chain => !IsShared(chain, nodes, flows) && !IsJoin(chain[^1], nodes, flows))
				.Select(chain => (IReadOnlyList<Guid>)chain)
				.ToList();
			List<IReadOnlyList<Guid>> sharedOutgoing = waysOut
				.Where(chain => IsShared(chain, nodes, flows))
				.Select(chain => (IReadOnlyList<Guid>)chain)
				.ToList();
			List<JoinWayOut> joinOutgoing = waysOut
				.Where(chain => !IsShared(chain, nodes, flows) && IsJoin(chain[^1], nodes, flows))
				.Select(chain => BuildJoinWayOut(chain, chain.Count > 1 ? chain[^2] : wait.UId, nodes, flows))
				.ToList();
			Guid? runStart = incoming.Select(chain => chain[^1])
				.Where(uId => nodes.TryGetValue(uId, out ProcessModel.FlowElement node)
					&& node.EventType is ProcessModel.ManagerMap.EventType.StartEvent)
				.Select(uId => (Guid?)uId)
				.FirstOrDefault();
			List<GatewayWaysIn> incomingGateways = incoming
				.Select(chain => chain[^1])
				.Distinct()
				.Where(uId => IsJoin(uId, nodes, flows)
					|| (nodes.TryGetValue(uId, out ProcessModel.FlowElement node)
						&& node.EventType is ProcessModel.ManagerMap.EventType.ExclusiveGateway && IsMerge(uId, flows)))
				.Select(uId => BuildGatewayWaysIn(uId, IsJoin(uId, nodes, flows), nodes, flows))
				.ToList();
			waits.Add(new MessageWait(wait.UId, CaptionOf(wait), incoming) {
				Outgoing = outgoing, SharedOutgoing = sharedOutgoing, JoinOutgoing = joinOutgoing, RunStart = runStart,
				Gateways = gateways, IncomingGateways = incomingGateways
			});
		}
		return waits;
	}

	// A plain flow is taken without a choice unless it leaves a gateway that chooses. An exclusive merge - more than one
	// flow into it and this one flow out - chooses nothing: FlowConditionalGateway takes the flow on each arrival. An
	// inclusive gateway with several ways in synchronizes them, which no measurement covers, so it stays a choice. A
	// default flow is a choice too, except as the one flow out of an exclusive merge: FlowConditionalGateway.Accept puts
	// every flow that is not conditional into its result, so with no conditional flow beside it the default is always
	// taken.
	private static bool IsTakenWithoutAChoice(ProcessModel.FlowElement flow,
		IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes, IReadOnlyList<ProcessModel.FlowElement> flows) {
		bool isDefault = flow.EventType is ProcessModel.ManagerMap.EventType.DefFlow;
		if (flow.EventType is ProcessModel.ManagerMap.EventType.ConditionalFlow
			|| (!isDefault && flow.FlowType is not ProcessModel.FlowTypeSequence.Sequence)
			|| HasCondition(flow.ConditionExpression)) {
			return false;
		}
		if (isDefault) {
			return nodes.TryGetValue(flow.SourceRefUId.Value, out ProcessModel.FlowElement merge)
				&& merge.EventType is ProcessModel.ManagerMap.EventType.ExclusiveGateway
				&& IsMerge(merge.UId, flows);
		}
		if (!nodes.TryGetValue(flow.SourceRefUId.Value, out ProcessModel.FlowElement source)) {
			return true;
		}
		return source.EventType switch {
			ProcessModel.ManagerMap.EventType.ExclusiveGateway => IsMerge(source.UId, flows),
			ProcessModel.ManagerMap.EventType.InclusiveGateway
				or ProcessModel.ManagerMap.EventType.EventBasedGateway
				or ProcessModel.ManagerMap.EventType.ExclusiveEventBasedGateway
				or ProcessModel.ManagerMap.EventType.ParallelEventBasedGateway => false,
			_ => true
		};
	}

	// Whether the element has more than one flow into it and exactly one flow out.
	private static bool IsMerge(Guid uId, IReadOnlyList<ProcessModel.FlowElement> flows) =>
		flows.Count(flow => flow.SourceRefUId == uId) == 1 && flows.Count(flow => flow.TargetRefUId == uId) > 1;

	// The gateway types: each logs a row per pass only where gateways are logged (8.3.4, #RND-64267, a feature).
	private static bool IsGateway(Guid uId, IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes) =>
		nodes.TryGetValue(uId, out ProcessModel.FlowElement node)
		&& node.EventType is ProcessModel.ManagerMap.EventType.ExclusiveGateway
			or ProcessModel.ManagerMap.EventType.InclusiveGateway
			or ProcessModel.ManagerMap.EventType.ParallelGateway
			or ProcessModel.ManagerMap.EventType.EventBasedGateway
			or ProcessModel.ManagerMap.EventType.ExclusiveEventBasedGateway
			or ProcessModel.ManagerMap.EventType.ParallelEventBasedGateway;

	// The schema stores a plain flow's condition as the text "null", not as an empty value.
	private static bool HasCondition(string conditionExpression) =>
		!string.IsNullOrWhiteSpace(conditionExpression)
		&& !string.Equals(conditionExpression.Trim(), "null", StringComparison.Ordinal);

	// Back from the source of a flow into a wait, through parallel splits and message throws while one plain flow leads
	// into each.
	private static List<Guid> WalkBack(Guid source, IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes,
		IReadOnlyList<ProcessModel.FlowElement> flows) {
		List<Guid> chain = [source];
		Guid current = source;
		while (chain.Count <= MaxStepsAroundAMessageWait
			&& nodes.TryGetValue(current, out ProcessModel.FlowElement node)
			&& node.EventType is ProcessModel.ManagerMap.EventType.ParallelGateway
				or ProcessModel.ManagerMap.EventType.IntermediateThrowMessageEvent) {
			List<ProcessModel.FlowElement> into = flows.Where(flow => flow.TargetRefUId == current).ToList();
			if (into.Count != 1 || !IsTakenWithoutAChoice(into[0], nodes, flows)
				|| chain.Contains(into[0].SourceRefUId.Value)) {
				break;
			}
			current = into[0].SourceRefUId.Value;
			chain.Add(current);
		}
		return chain;
	}

	// Whether an element of a way out has more than one flow into it and logs when any of them passes. A parallel join
	// does not: it logs only once every branch into it, the wait's included, has arrived.
	private static bool IsShared(IReadOnlyList<Guid> chain, IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes,
		IReadOnlyList<ProcessModel.FlowElement> flows) =>
		chain.Any(uId => flows.Count(flow => flow.TargetRefUId == uId) > 1 && !IsJoin(uId, nodes, flows));

	// Whether the element is a parallel gateway with more than one flow into it.
	private static bool IsJoin(Guid uId, IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes,
		IReadOnlyList<ProcessModel.FlowElement> flows) =>
		nodes.TryGetValue(uId, out ProcessModel.FlowElement node)
		&& node.EventType is ProcessModel.ManagerMap.EventType.ParallelGateway
		&& flows.Count(flow => flow.TargetRefUId == uId) > 1;

	// A way out that ends at a join, with the join's ways in other than the one from the wait's side.
	private static JoinWayOut BuildJoinWayOut(List<Guid> chain, Guid waitSide,
		IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes, IReadOnlyList<ProcessModel.FlowElement> flows) {
		List<IReadOnlyList<Guid>> others = flows
			.Where(flow => flow.TargetRefUId == chain[^1] && flow.SourceRefUId != waitSide)
			.Select(flow => IsTakenWithoutAChoice(flow, nodes, flows)
				? (IReadOnlyList<Guid>)WalkBack(flow.SourceRefUId.Value, nodes, flows)
				: [])
			.ToList();
		Guid? runStart = others.Where(way => way.Count > 0).Select(way => way[^1])
			.Where(uId => nodes.TryGetValue(uId, out ProcessModel.FlowElement node)
				&& node.EventType is ProcessModel.ManagerMap.EventType.StartEvent)
			.Select(uId => (Guid?)uId)
			.FirstOrDefault();
		return new JoinWayOut(chain, others, runStart);
	}

	// A join or an exclusive merge on a wait's way in, with every flow into it walked back as a way in is.
	private static GatewayWaysIn BuildGatewayWaysIn(Guid gateway, bool isJoin,
		IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes, IReadOnlyList<ProcessModel.FlowElement> flows) {
		List<IReadOnlyList<Guid>> waysIn = flows
			.Where(flow => flow.TargetRefUId == gateway)
			.Select(flow => IsTakenWithoutAChoice(flow, nodes, flows)
				? (IReadOnlyList<Guid>)WalkBack(flow.SourceRefUId.Value, nodes, flows)
				: [])
			.ToList();
		Guid? runStart = waysIn.Where(way => way.Count > 0).Select(way => way[^1])
			.Where(uId => nodes.TryGetValue(uId, out ProcessModel.FlowElement node)
				&& node.EventType is ProcessModel.ManagerMap.EventType.StartEvent)
			.Select(uId => (Guid?)uId)
			.FirstOrDefault();
		return new GatewayWaysIn(gateway, isJoin, waysIn, runStart);
	}

	// On from the target of a flow out of a wait, through message throws while one flow leaves each.
	private static List<Guid> WalkForward(Guid target, IReadOnlyDictionary<Guid, ProcessModel.FlowElement> nodes,
		IReadOnlyList<ProcessModel.FlowElement> flows) {
		List<Guid> chain = [target];
		Guid current = target;
		while (chain.Count <= MaxStepsAroundAMessageWait
			&& nodes.TryGetValue(current, out ProcessModel.FlowElement node)
			&& node.EventType is ProcessModel.ManagerMap.EventType.IntermediateThrowMessageEvent) {
			List<ProcessModel.FlowElement> outOf = flows.Where(flow => flow.SourceRefUId == current).ToList();
			if (outOf.Count != 1 || chain.Contains(outOf[0].TargetRefUId.Value)) {
				break;
			}
			current = outOf[0].TargetRefUId.Value;
			chain.Add(current);
		}
		return chain;
	}

	private static string CaptionOf(ProcessModel.FlowElement element) {
		if (element.Captions?.TryGetValue("en-US", out string english) == true && !string.IsNullOrWhiteSpace(english)) {
			return english;
		}
		return element.Captions?.Values.FirstOrDefault(caption => !string.IsNullOrWhiteSpace(caption)) ?? element.Name;
	}

	// Reads the run until it ends, `until` passes, the caller goes or reads keep failing. The last state read in full is
	// kept: a read that fails later (a slow stand, one timed-out request) does not discard it, and the wait goes on.
	private ProcessRunState PollUntilEnd(RunProcessOptions options, Guid processId, DateTimeOffset until,
		out string readError) {
		ProcessRunState state = null;
		readError = null;
		int failedReads = 0;
		// Read, then sleep only while time is left, so the state reported is the last one read.
		while (!options.IsCallerGone) {
			// Bounded by the wait's own end plus its reserve, so a slow read cannot eat the time reserved after it.
			int readMs = (int)Math.Clamp((until - UtcNow()).TotalMilliseconds + WaitReserveMs,
				1_000, VerificationRequestMs);
			try {
				state = runMonitor.Read(processId, readMs);
				readError = null;
				failedReads = 0;
			}
			catch (Exception exception) when (exception is not OutOfMemoryException) {
				readError = UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name;
				failedReads++;
			}
			int leftMs = (int)(until - UtcNow()).TotalMilliseconds;
			// A read that keeps failing (no rights on SysProcessLog, a login lost) will not recover by waiting longer.
			if ((readError is null && state is { IsTerminal: true }) || leftMs <= 0 || failedReads >= MaxConsecutiveFailedReads) {
				break;
			}
			Sleep(Math.Min(PollIntervalMs, leftMs));
		}
		return state;
	}

	// Called only for a run the launch answered `running`, so its result-parameter values are the ones it had then.
	// waitedSeconds is how long the wait really lasted; requestedSeconds is set when the response deadline cut the
	// requested wait short, so the answer never claims a wait that did not happen.
	internal static void ApplyRunState(RunProcessResponse response, ProcessRunState state, int waitedSeconds,
		int? requestedSeconds, bool isNetCore) {
		if (state is null || !state.Found || state.StatusValue is null) {
			(response.Warnings ??= []).Add($"The run answered `running`, but its SysProcessLog row "
				+ $"{response.ProcessId} could not be read while waiting, so no later status is known. Read that row "
				+ "later instead of re-running the process.");
			return;
		}
		if (!string.IsNullOrEmpty(state.Note)) {
			(response.Warnings ??= []).Add(state.Note);
		}
		response.Status = ResolveStatusName(state.StatusValue.Value);
		DropStaleResultValues(response, state.IsTerminal);
		if (state.StatusValue == ErrorStatus) {
			// No errorCode, so no missing-compiled-method hint; a user task class that is not loaded shows in the text.
			response.Error = DescribeFailure(null, state.ErrorSummary, response.VersionName, isNetCore);
			return;
		}
		if (state.StatusValue == CancelledStatus) {
			// Cancelled by someone else while clio waited (cleanup's own cancel comes later and is reported there): the
			// run did not finish, so it is not a success.
			response.Error = "The run was cancelled while clio waited for it - by a user or by another process - so it "
				+ "did not finish. What it did before the cancel stays in place.";
			return;
		}
		if (state.IsTerminal) {
			return;
		}
		response.WaitingOn = state.WaitingOn.Count > 0 ? [.. state.WaitingOn] : null;
		string elements = state.WaitingOn.Count == 0
			? "no element is logged as running yet"
			: "it is parked on " + string.Join(", ", state.WaitingOn.Select(DescribeWaitingElement));
		string waited = requestedSeconds is { } requested
			? $"{waitedSeconds} s (the response deadline cut the requested {requested} s wait short)"
			: $"{waitedSeconds} s";
		(response.Warnings ??= []).Add($"The run is still running after clio waited {waited}: {elements}. "
			+ "This is NOT a failure. A user task (for example a Perform task that created an activity) waits for a "
			+ "person to complete it and never ends on its own, so judge the run by `created` and `waitingOn` rather "
			+ "than by waiting longer. A timer or background element ends by itself: read SysProcessLog row "
			+ $"{response.ProcessId} later instead of re-running the process."
			+ (state.WaitingOn.Any(element => element.Type == ProcessRunMonitor.MessageWaitType)
				? " A message wait never ends by itself: only a message throw of the same name in this same run "
					+ "releases it, so unless a branch still running throws it or a terminate end ends the run, a run "
					+ "parked on one stays parked until it is cancelled."
				: string.Empty));
	}

	// The launch answered `running`, so its result-parameter values are the ones the run had while parked. Paired with a
	// final status they would read as the run's results, so they are dropped; with a still-running one they are kept and
	// said to be the launch's.
	private const string ParkedValuesNote = "resultParameterValues are the values the run had at the launch, while it was ";

	private static void DropStaleResultValues(RunProcessResponse response, bool ended) {
		if (response.ResultParameterValues is not { Count: > 0 }) {
			return;
		}
		if (ended) {
			response.ResultParameterValues = null;
			(response.Warnings ??= []).Add("resultParameterValues are not reported: the platform returned them at the "
				+ "launch, while the run was still running, so they are not what it ended with. Judge the run by its "
				+ "effects and `created` instead of re-running it.");
			return;
		}
		(response.Warnings ??= []).Add(ParkedValuesNote + "parked; it is still running, so they are not its results.");
	}

	private static string DescribeWaitingElement(WaitingElement element) {
		string caption = UntrustedText.Fenced(element.Caption) ?? "an unnamed element";
		return element.Type is null ? caption : $"{caption} ({element.Type})";
	}

	internal const string TimeWindowNote = "`created` is a before/after diff of the watched entities, so it also lists "
		+ "records another session - another user's, or the same login's - created in the same window. cleanup deletes "
		+ "only records tied to this run: one whose ProcessElementId names an element of the run (or of its "
		+ "sub-processes), or one whose lookup points at such a record. Everything else, the run's own records with no "
		+ "such tie included (for example one an Add data element wrote), is listed in cleanup.skipped and left in "
		+ "place; check each before deleting it with odata-delete.";

	private void CleanUp(RunProcessOptions options, RunProcessResponse response, Guid processId, WatchBaseline baseline) {
		List<CreatedRecord> created = response.Created ?? [];
		string me = baseline.CurrentUserContactId;
		List<CreatedRecord> mine = me is null
			? []
			: created.Where(record => string.Equals(record.CreatedById, me, StringComparison.OrdinalIgnoreCase)).ToList();
		// Past the response deadline the tool has already answered still-running, and a caller that cancelled the call
		// is not reading at all: a cancel or a delete made now would happen without the caller ever being told.
		// Nothing is done instead.
		DateTimeOffset? stopAt = options.ResponseDeadline?.AddMilliseconds(-WaitReserveMs);
		if (options.IsCallerGone) {
			return;
		}
		(response.Warnings ??= []).Add(TimeWindowNote);
		if (stopAt is not null && DateTimeOffset.UtcNow >= stopAt) {
			// Nothing was checked against the run, so nothing is offered for deletion as the run's.
			response.Cleanup = new CleanupReport { Skipped = [.. created] };
			if (created.Count > 0) {
				response.Warnings.Add("cleanup did nothing: too little of the response time was left to tie the records "
					+ "to the run, cancel it and delete safely. cleanup.skipped lists every record in `created`.");
			}
			return;
		}
		// Read while the run is still parked: its element data rows, which tie a record to it, go when it stops.
		HashSet<string> tied = TieToRun(mine, processId, stopAt, response);
		List<CreatedRecord> ours = mine.Where(record => tied.Contains(record.Id)).ToList();
		// A record a parked run still uses ("being used in a process" - the activity of a Perform task) cannot be
		// deleted, so a running run is cancelled first - but only when there is something of the run's to delete.
		if (ours.Count > 0 && processId != Guid.Empty && response.Status == StatusNames[RunningStatus]) {
			CancelRun(options, response, processId, stopAt);
		}
		// Keyed case-insensitively: a watch name the caller typed in another case is the same schema.
		Dictionary<string, IReadOnlyCollection<string>> references = baseline.Entities
			.Where(watch => watch.Error is null)
			.ToDictionary(watch => watch.Entity, watch => watch.References, StringComparer.OrdinalIgnoreCase);
		response.Cleanup = recordCleaner.Delete(ours, references, RequestBudget(options.ResponseDeadline), stopAt,
				options.CallerCancellation)
			?? new CleanupReport();
		response.Cleanup.Skipped = created.Except(ours).ToList();
		if (response.Cleanup.Skipped.Count > 0) {
			response.Warnings.Add(me is null
				? "cleanup deleted nothing: the calling user's contact could not be read, so no record could be shown "
					+ "to be the caller's own. cleanup.skipped lists them."
				: $"cleanup left {response.Cleanup.Skipped.Count} record(s) it cannot tie to this run; cleanup.skipped "
					+ "lists them.");
		}
		if (response.Cleanup.Failed.Count > 0) {
			response.Warnings.Add($"cleanup left {response.Cleanup.Failed.Count} record(s) in place; "
				+ "cleanup.failed names each with the reason.");
		}
	}

	// The ids of the caller's records the run provably holds, or that point at such a record.
	private HashSet<string> TieToRun(List<CreatedRecord> mine, Guid processId, DateTimeOffset? stopAt,
		RunProcessResponse response) {
		if (mine.Count == 0 || processId == Guid.Empty) {
			return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}
		try {
			RecordProvenance provenance = recordProvenance.Resolve(mine, [], [processId.ToString("D")],
				Math.Max(1, BudgetUntil(stopAt)), stopAt);
			response.Warnings.AddRange(provenance.Warnings);
			return provenance.Tied;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			response.Warnings.Add("cleanup could not tie the records to the run, so it deleted none: "
				+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name) + ".");
			return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}
	}

	// Every request is bounded by stopAt, and none starts with less than a second left, or after the caller cancelled
	// the call: a cancel that lands after the tool answered would stop the caller's run without the caller ever being
	// told.
	private void CancelRun(RunProcessOptions options, RunProcessResponse response, Guid processId, DateTimeOffset? stopAt) {
		try {
			int cancelMs = BudgetUntil(stopAt);
			if (cancelMs < MinimumDestructiveRequestMs) {
				(response.Warnings ??= []).Add("The still-running run was not cancelled before cleanup: too little of "
					+ "the response time was left.");
				return;
			}
			if (options.IsCallerGone) {
				return;
			}
			string error = runMonitor.Cancel(processId, cancelMs);
			if (!string.IsNullOrEmpty(error)) {
				(response.Warnings ??= []).Add($"The still-running run was not cancelled before cleanup: {error}.");
				return;
			}
			DateTimeOffset until = DateTimeOffset.UtcNow.AddMilliseconds(CancelWaitMs);
			if (stopAt is not null && stopAt < until) {
				until = stopAt.Value;
			}
			while (DateTimeOffset.UtcNow < until && !options.IsCallerGone) {
				// The cancel was accepted; one slow read of its effect is retried, not reported as a failed cancel.
				ProcessRunState state = TryRead(processId,
					(int)Math.Max(1, Math.Min(VerificationRequestMs, (until - DateTimeOffset.UtcNow).TotalMilliseconds)));
				if (state is { IsTerminal: true }) {
					response.Status = ResolveStatusName(state.StatusValue ?? ErrorStatus);
					response.WaitingOn = null;
					(response.Warnings ??= []).RemoveAll(warning => warning.StartsWith(ParkedValuesNote, StringComparison.Ordinal));
					DropStaleResultValues(response, ended: true);
					(response.Warnings ??= []).Add("cleanup cancelled the still-running run before deleting what it created.");
					return;
				}
				int leftMs = (int)(until - DateTimeOffset.UtcNow).TotalMilliseconds;
				if (leftMs <= 0) {
					break;
				}
				Sleep(Math.Min(PollIntervalMs, leftMs));
			}
			(response.Warnings ??= []).Add("cleanup asked the platform to cancel the still-running run, but it had not "
				+ "stopped in the time left; records it still uses may refuse deletion.");
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			(response.Warnings ??= []).Add("The still-running run could not be cancelled before cleanup: "
				+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name) + ".");
		}
	}

	private ProcessRunState TryRead(Guid processId, int timeoutMs) {
		try {
			return runMonitor.Read(processId, timeoutMs);
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			return null;
		}
	}

	// The time left before stopAt, at most VerificationRequestMs; may be zero or negative.
	private static int BudgetUntil(DateTimeOffset? stopAt) => stopAt is null
		? VerificationRequestMs
		: (int)Math.Min(VerificationRequestMs, (stopAt.Value - DateTimeOffset.UtcNow).TotalMilliseconds);

	// Each verification request may spend VerificationRequestMs, but never past the response deadline.
	private static int RequestBudget(DateTimeOffset? responseDeadline) {
		if (responseDeadline is null) {
			return VerificationRequestMs;
		}
		double left = (responseDeadline.Value - DateTimeOffset.UtcNow).TotalMilliseconds;
		return (int)Math.Clamp(left, 1_000, VerificationRequestMs);
	}

	private void Launch(RunProcessOptions options, ProcessModel.ProcessModel model,
		ProcessStartArgs.ParameterValues[] values, out RunProcessResponse response) {
		ProcessStartArgs args = new() {
			SchemaName = model.Code,
			Values = values,
			Result = options.ResultParameters?.ToArray()
		};

		// RunSpecifiedProcessVersion, not RunProcess: RunProcess resolves the code to the family's ACTIVE version, so
		// a run "of" a new version silently executed the previous one (ENG-101880). For the active version's own
		// code the two run the same schema. See docs/knowledge/platform/runprocess-runs-the-active-version.md
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RunSpecifiedProcessVersion);
		if (options.LaunchGate is not null && !options.LaunchGate.TryMarkSent(DateTime.UtcNow)) {
			// The MCP answer already told the caller nothing was launched; sending now would make that false.
			response = new RunProcessResponse {
				Status = NotStartedStatus,
				Error = $"'{model.Code}' was not launched: the MCP call was answered or cancelled before the launch request was sent."
			};
			return;
		}
		// Read alongside the launch, never ahead of it: before the gate it would spend the response deadline that
		// decides whether anything is launched at all. The tool reads the same task for a still-running answer.
		Task<ProcessVersionFacts> versionFacts = StartVersionRead(model.Id);
		options.VersionFacts = versionFacts;
		// maxAttempts stays 1: idempotency belongs to the specific process, not to this transport, so a
		// retry can duplicate work.
		string rawResponse = applicationClient.ExecutePostRequest(url, StjSerializer.Serialize(args),
			ResolveRequestTimeout(options.TimeoutSeconds), maxAttempts: 1);

		if (string.IsNullOrWhiteSpace(rawResponse)) {
			// The request was sent, so the answer still names the version it carried.
			response = Failure("The launch returned an empty response");
			response.VersionName = model.Code;
			return;
		}

		ProcessStartResponse platformResponse;
		try {
			platformResponse = StjSerializer.Deserialize<ProcessStartResponse>(rawResponse);
		}
		catch (StjJsonException e) {
			response = Failure($"The launch returned a response clio could not read: {e.Message}");
			response.VersionName = model.Code;
			return;
		}

		response = BuildResponse(platformResponse, model.Code, environmentSettings.IsNetCore);
		// The failure-cause log read first: it is worth more than the version facts, and both are paid for out of
		// the same remaining response deadline. The version read has been in flight since the POST.
		AddLoggedError(platformResponse, response, options.ResponseDeadline);
		AddVersion(response, model.Code, AwaitVersionFacts(versionFacts, options.ResponseDeadline));
	}

	// The version read is a courtesy on top of the launch: a failure of any kind - the reader's own guard does not
	// cover an authentication or ATF expression exception - leaves the facts unestablished, never the launch undone.
	private Task<ProcessVersionFacts> StartVersionRead(Guid schemaUId) =>
		Task.Run(() => {
			try {
				return versionLibReader.Read(schemaUId.ToString("D"));
			}
			catch (Exception exception) when (exception is not OutOfMemoryException) {
				return new ProcessVersionFacts { Warning = $"the version read failed ({exception.GetType().Name})" };
			}
		});

	// Waits for the version read within what is left of the response deadline, as the log read does; null when the
	// read has not answered by then.
	internal static ProcessVersionFacts AwaitVersionFacts(Task<ProcessVersionFacts> read, DateTimeOffset? deadline) {
		// A read that has already answered costs nothing to use, however little of the deadline is left.
		if (read.IsCompletedSuccessfully) {
			return read.Result;
		}
		int? waitMs = ResolveLogReadTimeout(deadline, DateTimeOffset.UtcNow);
		return waitMs is not null && read.Wait(Math.Min(waitMs.Value, VersionReadWaitMs)) ? read.Result : null;
	}

	// The reader's own budget is 10 s; waiting past it gains nothing.
	private const int VersionReadWaitMs = 11_000;

	// Names the version the call launched, and whether the process library reports it as the active one. A refusal
	// gets the facts but no note, since nothing ran. An unestablished flag is said too: the base name runs the family
	// root, so "which version ran" is not something a caller can assume.
	internal static void AddVersion(RunProcessResponse response, string processCode, ProcessVersionFacts facts) {
		response.VersionName = processCode;
		// "Active" counts only when the library names the family's one active member: two members flagged active
		// leave ActiveVersionName null, and the runtime then picks between them by a key the view does not expose.
		bool? standing = facts?.IsActiveVersion == true && string.IsNullOrWhiteSpace(facts.ActiveVersionName)
			? null
			: facts?.IsActiveVersion;
		response.IsActiveVersion = standing;
		response.ActiveVersionName = facts?.ActiveVersionName;
		if (response.Status == NotStartedStatus) {
			return;
		}
		// A still-running answer has no verdict, so its notes say the version was launched, not that it ran.
		bool verdictPending = response.Status == StillRunningStatus;
		string note = (standing, response.Status == QueuedBackgroundStatus) switch {
			(true, _) => null,
			(false, true) => BuildQueuedNotActiveVersionNote(processCode),
			(false, false) => BuildNotActiveVersionNote(processCode, response.ActiveVersionName, verdictPending),
			(null, true) => BuildQueuedUnknownVersionNote(processCode) + DescribeReadWarning(facts),
			(null, false) => BuildUnknownVersionNote(processCode, verdictPending) + DescribeReadWarning(facts)
		};
		if (note is not null) {
			(response.Warnings ??= []).Add(note);
		}
	}

	// A schema name is stored text the server returns, so one that is not a plain code is fenced before it reaches an
	// agent - the same rule CompileBusinessProcessCommand applies to the names it echoes.
	private static string DescribeSchemaName(string name) =>
		SchemaCode.IsMatch(name) ? $"'{name}'" : UntrustedText.Fenced(name);

	private static readonly System.Text.RegularExpressions.Regex SchemaCode = new(@"\A[A-Za-z_][A-Za-z0-9_]{0,127}\z",
		System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

	// Why the standing is unknown, as the reader put it; fenced, since it can quote server text.
	private static string DescribeReadWarning(ProcessVersionFacts facts) {
		string fenced = UntrustedText.Fenced(facts?.Warning);
		return fenced is null ? string.Empty : $" The version read reported: {fenced}.";
	}

	private static string RanOrLaunched(bool verdictPending) => verdictPending ? "was launched" : "ran as asked";

	internal static string BuildUnknownVersionNote(string processCode, bool verdictPending = false) =>
		$"'{processCode}' {RanOrLaunched(verdictPending)}, but whether it is the active version of its process could not be "
		+ "established, so this answer cannot say whether the platform's own triggers run the same version; "
		+ "describe-business-process reports isActiveVersion and activeVersionName.";

	internal static string BuildQueuedUnknownVersionNote(string processCode) =>
		$"The platform queued this run, and whether '{processCode}' is the active version of its process could not "
		+ "be established: its background queue starts the ACTIVE version, so if this one is not active, the launch "
		+ "ran another version. Check with describe-business-process; to run this version for certain, launch it "
		+ "with result-parameters, which makes the run synchronous.";

	// The platform's background queue re-resolves a queued run to the ACTIVE version (StartProcessCommandConsumer
	// reads GetActiveVersionItemByUId), so a queued run is not evidence that this version ran. Traced in source, not
	// measured: no stand has answered queued-background to this route yet.
	internal static string BuildQueuedNotActiveVersionNote(string processCode) =>
		$"'{processCode}' is NOT the active version of its process, and the platform queued this run: its background "
		+ "queue starts the ACTIVE version, so this launch may not have run the version you named. To run this "
		+ "version, launch it again with result-parameters, which makes the run synchronous.";

	// A run that failed inside an element - a script that threw, a formula that could not be computed - comes back
	// with only "check the process log" and no errorCode: the platform swallows the element's exception before
	// RunProcess builds its answer. It logged it, though, on the run's SysProcessLog row before returning, so the
	// failure names it. Best effort: when the log cannot be read the generic message stays, and a warning says
	// where to look. The read runs inside the MCP response deadline, so it gets only what is left of it: past the
	// deadline the tool answers still-running, and the failure - with what the log said - would be lost.
	private void AddLoggedError(ProcessStartResponse platformResponse, RunProcessResponse response,
		DateTimeOffset? responseDeadline) {
		if (response.Error is null || platformResponse is null || platformResponse.ProcessId == Guid.Empty) {
			return;
		}
		(string errorCode, _) = ReadErrorInfo(platformResponse.ErrorInfo);
		if (!string.IsNullOrWhiteSpace(errorCode)) {
			return;
		}
		int? readTimeoutMs = ResolveLogReadTimeout(responseDeadline, DateTimeOffset.UtcNow);
		if (readTimeoutMs is null) {
			(response.Warnings ??= []).Add("The error this run logged was not read, because too little of the "
				+ $"response time was left; it is in the process log of run {platformResponse.ProcessId}.");
			return;
		}
		string logged;
		try {
			logged = processRunLogReader.ReadErrorSummary(platformResponse.ProcessId, readTimeoutMs.Value);
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			// Reading the log is a courtesy on top of a failure already reported; no failure of it may replace
			// that report. Its text goes to the console line only, rendered for a terminal (the MCP tool clears the
			// captured log), never into the response.
			logger.WriteWarning($"Could not read the process log of run {platformResponse.ProcessId}: "
				+ (UntrustedText.ForConsole(exception.GetReadableMessageException()) ?? "no detail reported"));
			(response.Warnings ??= []).Add(
				$"The error this run logged could not be read; it is in the process log of run {platformResponse.ProcessId}.");
			return;
		}
		string fenced = UntrustedText.Fenced(logged);
		if (fenced is not null) {
			response.Error += $" The process log of this run reports: {fenced}"
				+ (IsMissingUserTaskType(null, logged)
					? $".{BuildMissingUserTaskTypeHint(environmentSettings.IsNetCore)}"
					: string.Empty);
		}
	}

	// What the log read may spend: everything when no response deadline applies, otherwise what is left of it less
	// the margin, or null when that is under the minimum.
	internal static int? ResolveLogReadTimeout(DateTimeOffset? responseDeadline, DateTimeOffset now) {
		if (responseDeadline is null) {
			return int.MaxValue;
		}
		double left = (responseDeadline.Value - now).TotalMilliseconds - LogReadMarginMs;
		return left < MinimumLogReadMs ? null : (int)Math.Min(left, int.MaxValue);
	}

	// A refusal, a background queueing and an inactive descriptor arrive with the SAME empty id and
	// Inactive status; success and errorInfo are the only discriminators. See
	// docs/knowledge/platform/runprocess-success-flag-is-not-the-run-verdict.md
	internal static RunProcessResponse BuildResponse(ProcessStartResponse platformResponse, string processCode,
			bool isNetCore) {
		if (platformResponse is null) {
			return new RunProcessResponse { Error = "The launch returned an empty response" };
		}

		(string errorCode, string rawErrorMessage) = ReadErrorInfo(platformResponse.ErrorInfo);
		// Masked before it is fenced: the fence clamps the text, and a credential cut at the clamp is no longer
		// recognisable by its shape (ENG-105475).
		string errorMessage = CredentialShapeMasker.Mask(rawErrorMessage);
		bool noHandle = platformResponse.ProcessId == Guid.Empty
			&& platformResponse.ProcessStatus == InactiveStatus;

		// With UseOldStartupExceptionHandling on, the platform rethrows a run's exception and returns no id, which
		// reads as a refusal - but the missing compiled method and the missing class of a user task are thrown when the
		// flow REACHES that element, so the elements before it ran. Reported as a failed run, so a caller does not
		// re-run them as not-started.
		if (noHandle && !platformResponse.Success
				&& (IsMissingCompiledMethod(errorCode) || IsMissingUserTaskType(errorCode, errorMessage))) {
			return new RunProcessResponse {
				Status = StatusNames[ErrorStatus],
				Error = DescribeFailure(errorCode, errorMessage, processCode, isNetCore)
			};
		}

		if (noHandle && !platformResponse.Success) {
			return new RunProcessResponse {
				Status = NotStartedStatus,
				Error = BuildRefusalMessage(processCode, errorCode, errorMessage)
			};
		}

		if (noHandle) {
			return new RunProcessResponse {
				Status = QueuedBackgroundStatus,
				Warnings = [BuildQueuedBackgroundNote(processCode)]
			};
		}

		RunProcessResponse response = new() {
			Status = ResolveStatusName(platformResponse.ProcessStatus),
			ProcessId = platformResponse.ProcessId.ToString(),
			ResultParameterValues = platformResponse.ResultParameterValues
		};
		// A failed run can arrive with success=true: the platform only clears that flag while
		// Feature-SetErrorInfoIfProcessHasFailedExecution is on. Both signals are read.
		if (!platformResponse.Success || platformResponse.ProcessStatus == ErrorStatus) {
			response.Error = DescribeFailure(errorCode, errorMessage, processCode, isNetCore);
		}
		return response;
	}

	// Read member by member: the field is object and holds a JsonElement, which re-serializes to
	// {"ValueKind":1} and drops the message.
	internal static (string ErrorCode, string Message) ReadErrorInfo(object errorInfo) {
		if (errorInfo is not JsonElement element || element.ValueKind != JsonValueKind.Object) {
			return (null, null);
		}
		return (ReadStringMember(element, "errorCode"), ReadStringMember(element, "message"));
	}

	private static string ReadStringMember(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement member) && member.ValueKind == JsonValueKind.String
			? member.GetString()
			: null;

	private static string DescribeFailure(string errorCode, string message, string processCode,
			bool isNetCore) {
		// Fenced: the platform's wording reaches an agent through the MCP result, and it can quote stored text.
		string detail = UntrustedText.Fenced(message) ?? "the platform returned no error details";
		return $"The process run failed: {detail}."
			+ DescribeErrorCode(errorCode)
			+ BuildFailureHint(errorCode, message, processCode, isNetCore);
	}

	private static string BuildFailureHint(string errorCode, string message, string processCode, bool isNetCore) {
		if (IsMissingCompiledMethod(errorCode)) {
			return BuildMissingCompiledMethodHint(processCode, isNetCore);
		}
		return IsMissingUserTaskType(errorCode, message) ? BuildMissingUserTaskTypeHint(isNetCore) : string.Empty;
	}

	// The platform fills errorCode with the exception's type name (ResponseUtils.CreateErrorInfo), so an identifier
	// is shown as it is; anything else is the server's text like the message, and is fenced.
	private static string DescribeErrorCode(string errorCode) {
		if (string.IsNullOrWhiteSpace(errorCode)) {
			return string.Empty;
		}
		return ErrorCodeShape.IsMatch(errorCode) ? $" [{errorCode}]" : $" [{UntrustedText.Fenced(errorCode)}]";
	}

	private static readonly System.Text.RegularExpressions.Regex ErrorCodeShape = new(@"\A[A-Za-z_][A-Za-z0-9_.]{0,127}\z",
		System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

	private static string ResolveStatusName(int status) =>
		StatusNames.TryGetValue(status, out string name) ? name : $"unknown-status-{status}";

	// Clamped because int.MaxValue / 1000 is only ~24 days of seconds: past that the multiplication wraps
	// NEGATIVE, turning an absurdly large bound into a near-instant one.
	private static int ResolveRequestTimeout(int timeoutSeconds) =>
		timeoutSeconds <= 0
			? System.Threading.Timeout.Infinite
			: (int)Math.Min((long)timeoutSeconds * 1000L, int.MaxValue);

	private static bool TryBuildParameterValues(IReadOnlyDictionary<string, JsonElement> supplied,
		List<ProcessParameter> signature, out ProcessStartArgs.ParameterValues[] values, out string error) {
		values = [];
		error = null;
		if (supplied is null || supplied.Count == 0) {
			return true;
		}

		List<ProcessStartArgs.ParameterValues> built = [];
		foreach ((string code, JsonElement value) in supplied) {
			ProcessParameter parameter = FindParameter(signature, code);
			if (parameter is null) {
				error = BuildUnknownCodeError(code, signature, ProcessParameterDirection.Output, "parameters");
				return false;
			}
			if (parameter.Direction == ProcessParameterDirection.Output) {
				error = $"'{code}' is an Output parameter and cannot be assigned through 'parameters'. "
					+ "Read it back by listing it in 'result-parameters' instead.";
				return false;
			}
			// The platform expresses "unset" by the value being ABSENT. An empty string would instead assign
			// a real value: Guid.Empty for a lookup, "" for text.
			if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) {
				continue;
			}
			if (!TryCoerce(parameter, value, out string serialized, out error)) {
				return false;
			}
			built.Add(new ProcessStartArgs.ParameterValues { Name = parameter.Name, Value = serialized });
		}

		values = [.. built];
		return true;
	}

	private static bool TryValidateResultParameters(IReadOnlyList<string> requested,
		List<ProcessParameter> signature, out string error) {
		error = null;
		if (requested is null || requested.Count == 0) {
			return true;
		}

		foreach (string code in requested) {
			ProcessParameter parameter = FindParameter(signature, code);
			if (parameter is null) {
				// The platform verifies result names before the process starts and throws
				// ItemNotFoundException, so catching it first turns an opaque abort into a list of codes.
				error = BuildUnknownCodeError(code, signature, ProcessParameterDirection.Input,
					"result-parameters");
				return false;
			}
			if (parameter.Direction == ProcessParameterDirection.Input) {
				error = $"'{code}' is an Input parameter and carries no run result, so it cannot be read "
					+ "through 'result-parameters'. Pass it in 'parameters' instead.";
				return false;
			}
		}

		return true;
	}

	// The platform matches names with StringComparison.Ordinal, so a case-only difference is a miss.
	private static ProcessParameter FindParameter(List<ProcessParameter> signature, string code) =>
		signature.FirstOrDefault(p => string.Equals(p.Name, code, StringComparison.Ordinal));

	private static string BuildUnknownCodeError(string code, List<ProcessParameter> signature,
		ProcessParameterDirection excluded, string argumentName) {
		ProcessParameter caseInsensitiveMatch = signature
			.FirstOrDefault(p => string.Equals(p.Name, code, StringComparison.OrdinalIgnoreCase));
		if (caseInsensitiveMatch is not null) {
			return $"'{code}' does not match any parameter of the process. Parameter codes are "
				+ $"case-sensitive — did you mean '{caseInsensitiveMatch.Name}'?";
		}

		string[] accepted = [.. signature
			.Where(p => p.Direction != excluded)
			.Select(p => p.Name)
			.OrderBy(name => name, StringComparer.Ordinal)];
		string acceptedList = accepted.Length == 0
			? "the process declares none"
			: string.Join(", ", accepted);
		return $"'{code}' is not a parameter of the process. Codes accepted by '{argumentName}': "
			+ $"{acceptedList}. Use the parameter CODE from get-process-signature, not its caption — the "
			+ "platform silently drops a value keyed by a caption.";
	}

	// A string parameter is passed through VERBATIM: re-encoding a serialized ESQ filter produces an empty
	// selection instead of an error.
	internal static bool TryCoerce(ProcessParameter parameter, JsonElement value, out string serialized,
		out string error) {
		serialized = null;
		error = null;
		Type clrType = parameter.DataValueTypeResolved;
		bool isLookup = parameter.ReferenceSchemaUId.HasValue
			&& parameter.ReferenceSchemaUId.Value != Guid.Empty;

		if (clrType == typeof(string) && !isLookup) {
			serialized = value.ValueKind == JsonValueKind.String
				? value.GetString()
				: value.GetRawText();
			return true;
		}

		if (clrType == typeof(Guid) || isLookup) {
			return TryCoerceGuid(parameter, value, out serialized, out error);
		}

		if (clrType == typeof(bool)) {
			return TryCoerceBoolean(parameter, value, out serialized, out error);
		}

		if (clrType == typeof(DateTime)) {
			return TryCoerceDateTime(parameter, value, out serialized, out error);
		}

		serialized = value.ValueKind == JsonValueKind.String
			? value.GetString()
			: value.GetRawText();
		return true;
	}

	private static bool TryCoerceGuid(ProcessParameter parameter, JsonElement value, out string serialized,
		out string error) {
		serialized = null;
		error = null;
		string raw = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
		if (Guid.TryParse(raw, out Guid parsed)) {
			serialized = parsed.ToString("D", CultureInfo.InvariantCulture);
			return true;
		}
		error = $"'{parameter.Name}' expects a record id (Guid) but received '{raw}'. A lookup parameter "
			+ "takes the record's Id, never its display name — resolve the id first (for example with "
			+ "odata-read on the referenced object).";
		return false;
	}

	private static bool TryCoerceBoolean(ProcessParameter parameter, JsonElement value, out string serialized,
		out string error) {
		serialized = null;
		error = null;
		if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) {
			serialized = value.GetBoolean() ? "true" : "false";
			return true;
		}
		if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out bool parsed)) {
			serialized = parsed ? "true" : "false";
			return true;
		}
		error = $"'{parameter.Name}' expects a boolean but received {value.ValueKind}.";
		return false;
	}

	private static bool TryCoerceDateTime(ProcessParameter parameter, JsonElement value, out string serialized,
		out string error) {
		serialized = null;
		error = null;
		string raw = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
		if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
				out DateTime parsed)) {
			serialized = parsed.ToString("o", CultureInfo.InvariantCulture);
			return true;
		}
		error = $"'{parameter.Name}' expects a date/time but received '{raw}'. Pass it in an invariant "
			+ "format such as 2026-08-26T13:45:00Z.";
		return false;
	}

	private static RunProcessResponse Failure(string error) => new() { Error = error };

	internal static string BuildCaptionRejectedMessage(string supplied, string resolvedCode) =>
		$"'{supplied}' is not a process CODE. It resolved to '{resolvedCode}', so it was a display caption "
		+ "or the wrong casing. Pass the code: a caption is not unique and is not what the platform "
		+ "launches by, and this tool starts a process rather than reading one, so an ambiguous key could "
		+ $"start the wrong one. Use '{resolvedCode}', or get-process-signature to confirm the code.";

	/// <inheritdoc />
	public override int Execute(RunProcessOptions options) {
		bool launched = TryRun(options, out RunProcessResponse response);
		logger.WriteInfo(JsonConvert.SerializeObject(response));
		return launched ? 0 : 1;
	}
}
