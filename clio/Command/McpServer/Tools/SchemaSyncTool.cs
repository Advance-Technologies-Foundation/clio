using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.Common.DataForge;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that batches multiple schema operations (create lookups, create entities,
/// seed data, update entities) into a single call, reducing MCP round-trips,
/// lock acquisitions, and sleep overhead.
/// </summary>
[McpServerToolType]
public sealed class SchemaSyncTool(
	IToolCommandResolver commandResolver,
	ILogger logger,
	IOptionSuggestionService suggestionService,
	ISchemaConvergenceService convergenceService,
	ISchemaEnrichmentService? enrichmentService = null,
	IRetryDelay? retryDelay = null,
	TimeSpan? maxCumulativeRetryDelay = null,
	ISchemaSyncBatchJournal? batchJournal = null) {

	internal const string ToolName = "sync-schemas";

	/// <summary>
	/// The <c>operation-index</c> a result carries when it describes the CALL and not an operation: the whole-call
	/// argument rejection, which happens before the <c>operations</c> array is materialized. A real index is
	/// zero-based, so <c>-1</c> cannot collide with one.
	/// </summary>
	internal const int NoOperationIndex = -1;
	private const string CreateLookupOperationName = "create-lookup";
	private const string CreateEntityOperationName = "create-entity";
	private const string UpdateEntityOperationName = "update-entity";
	private const string SeedDataOperationName = "seed-data";
	private const string AddAction = "add";
	private const string ModifyAction = "modify";
	private const string RemoveAction = "remove";
	private const string CreatedOutcome = "created";
	private const string ReconciledOutcome = "reconciled";
	private const string AlreadySatisfiedOutcome = "already-satisfied";
	private const string CollisionOutcome = "collision";
	private const string FailedStatus = "failed";
	private const string SeedRowsFieldName = "seed-rows";

	/// <summary>
	/// Total number of attempts (including the first) for an operation whose failure is classified as a
	/// transient network fault (ENG-93374).
	/// </summary>
	internal const int MaxAttempts = 3;

	/// <summary>
	/// Sentinel exit code an attempt returns when its read observes a durable collision (on the first read or
	/// any retry re-classify) — either a schema-level collision from the classifier, or an <c>update-entity</c>
	/// per-column type collision. It is distinct from any command exit code so the post-loop code can rebuild
	/// the structured collision result from the captured plan/collisions via a single helper. A
	/// collision is not a transient fault (the sentinel carries no error message, so the classifier reports
	/// it non-transient), so RunAttempts fails fast on it instead of spinning the retry loop.
	/// </summary>
	private const int CollisionExitCode = int.MinValue;

	/// <summary>
	/// Backoff applied before each retry of a transient failure. Index 0 is the wait after the first
	/// attempt, index 1 after the second — worst-case ~3s of added latency per retried step. A
	/// create-lookup has two retryable steps (create + registration), so its worst case is ~6s, and the
	/// added latency accumulates across the operations in a batch. Kept small so even a fully-flapping
	/// batch stays well under the MCP client per-call ceiling while it holds the per-tenant lock.
	/// </summary>
	private static readonly TimeSpan[] RetryBackoffs = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

	/// <summary>
	/// Cap on the TOTAL retry backoff a single sync-schemas call may spend across all of its operations.
	/// Per-op backoff is small, but a large batch under sustained flapping would otherwise accumulate
	/// synchronous in-lock sleep toward the MCP client per-call ceiling; once this budget is spent the
	/// remaining operations degrade to fail-fast (no further retry) and surface a resume-plan instead.
	/// </summary>
	private static readonly TimeSpan DefaultMaxCumulativeRetryDelay = TimeSpan.FromSeconds(30);

	private readonly IRetryDelay _retryDelay = retryDelay ?? ThreadSleepRetryDelay.Shared;
	private readonly TimeSpan _maxCumulativeRetryDelay = maxCumulativeRetryDelay ?? DefaultMaxCumulativeRetryDelay;

	/// <summary>
	/// Test seam for the response deadline; <see langword="null"/> in production, where
	/// <see cref="McpProgressHeartbeat.DefaultResponseDeadline"/> applies.
	/// </summary>
	internal TimeSpan? ResponseDeadlineOverride { get; set; }

	/// <summary>
	/// Rough time one schema operation holds the call: its publish takes 25-45 s, and the OData build gate in front of
	/// it can add more. Used only to tell an IN PROGRESS caller how long to wait.
	/// </summary>
	private static readonly TimeSpan EstimatedOperationDuration = TimeSpan.FromSeconds(45);

	/// <summary>
	/// Executes a batch of schema operations in a single MCP call.
	/// </summary>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillExtended,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true,
		Idempotent = false, OpenWorld = false)]
	[Description("Executes a batch of schema operations in a single call: " +
		"create lookups, create entities, seed data, update entities. " +
		"Date and Time column types are write-time aliases of DateTime; readback reports DateTime. " +
		"For date-only Freedom UI fields, explicitly set crt.DateTimePicker pickerType to date. " +
		"For create-entity, is-db-view maps to a separately provisioned SQL view without generating a table; it cannot include seed-rows. Existing mismatched kinds are collisions. " +
		"For create-entity, set is-virtual to true only when the schema must not have a physical database table; it defaults to false. " +
		"Before setting is-virtual to true, call get-guidance with name virtual-entities and follow its schema-before-executor, bounded-provider, authorization, and version-gated write rules. " +
		"Reduces MCP round-trips and lock overhead compared to individual tool calls. " +
		"Stops on first failure because subsequent operations may depend on earlier ones. " +
		"create-lookup, create-entity, and update-entity are convergent (create-if-absent + reconcile only the missing delta), so after a failure, fix the cause and re-submit the whole batch verbatim — already-applied schema operations replay as already-satisfied/reconciled with no duplicate mutation; do NOT hand-compose a batch of only the remaining operations. An unchanged batch sent again within 24 h answers its stored result instead (see below), so after a cause fixed outside the batch send it with run-again: true. " +
		"A create, or an update-entity 'add', never changes the type of an existing column: one that names another type changes nothing and answers outcome=collision with both types; to change the type, send update-entity with an explicit 'modify'. So a batch that creates a column and then modifies its type collides on replay: send the column with its new type. " +
		"Whole-batch verbatim replay is safe for the convergent SCHEMA operations only; when the batch contains seed-data (or the response carried a 'resume-plan'), prefer resume-plan.operations, because seed-data is NOT replay-safe: a row whose 'Name' or 'Id' is already there is bound to that record, but a row with neither a 'Name' nor an 'Id' gets a new Id and is inserted again. " +
		"Transient network failures (DNS resolution, connection reset/refused, timeouts, gateway errors) are retried per operation " +
		"(up to 3 attempts with short backoff) before the operation is failed. " +
		"On a mid-batch abort the response carries a 'resume-plan' with per-operation status (completed/failed/not-run) and a ready-to-resubmit 'operations' array; " +
		"resubmitting resume-plan.operations is the efficient recovery path (it excludes completed ops and converts a post-create seed failure to a standalone seed-data op, since seed-data is NOT replay-safe). " +
		"A fully-successful batch also carries a 'resume-plan' (with no 'failed-operation') when a create converged to already-satisfied and its INLINE seed-rows were therefore skipped to stay replay-safe: resubmit those standalone seed-data operations only if the rows are not yet on the server. " +
		"For update-entity, column field names match the get-app-info read shape (read-shape aliases " +
		"name/data-value-type/reference-schema/is-required/caption are accepted), so a column read from " +
		"get-app-info can be sent back without field translation — add an 'action' verb for modify/remove, " +
		"or drop read/create-shape columns into a 'columns' array for an implicit add-batch. " +
		"A column read with a default carries default-value-config — send it back as-is to re-apply the default, " +
		"or set source: None to remove it; create-entity/create-lookup columns and update-operations also accept " +
		"default-value-config (Const value = the stable lookup record GUID) or the legacy default-value-source + default-value shorthand. " +
		"Long-running: streams notifications/progress (a per-operation stage marker before each op); do not retry on a perceived timeout. " +
		"Past the MCP response deadline (45 s by default) it answers success=false, empty results and an 'in-progress' note while the batch goes on in clio: wait the time the note names, then submit the same batch once more, unchanged. " +
		"The same batch sent again within 24 h is not applied again: it answers the stored result ('earlier-run' says when it ran), or 'outcome-unknown' if that run stopped without one; run-again: true applies it again on purpose. " +
		"It then checks that OData serves what the batch names (a new schema, an added or renamed column): up to 90 s after a change; the same batch answered from its stored result reads OData once more only for what that result left not confirmed or unreachable. 'odata-model' reports the check, and a top-level 'warnings' entry names each entity whose OData model is not confirmed or could not be checked (the schema change itself succeeded; OData reads of its new columns may fail until the model is rebuilt).")]
	public async Task<SchemaSyncResponse> SchemaSync(
		[Description("Parameters: environment-name, package-name (required); operations array (required); run-again (optional)")]
		[Required] SchemaSyncArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		// Heartbeat AND response deadline, like compile-creatio, create-app-section and set-object-rights. Each
		// publish takes 25-45 s and the batch ends with the OData model check (up to 90 s, APD-20112), while Claude
		// Code desktop drops a call after 60 s and restarts the server on its next call, which would kill the work.
		// So past the deadline the call answers IN PROGRESS and the batch goes on in clio under the per-tenant lock;
		// the documented recovery is the same batch sent again. The batch journal (GH-2118) answers it with the first
		// run's result instead of applying the batch again, so rows without a key are inserted once; when that result
		// left the OData model not confirmed, the call reads OData once more for what it left open (APD-20112).
		// Without the journal the re-submit replays as already-satisfied and checks the OData model from the batch's
		// own operations, in one read.
		TaskCompletionSource<SchemaSyncBatchOutcome> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		SchemaSyncBatchTurn? turn = null;
		if (batchJournal is not null && args?.Operations is not null) {
			try {
				string target = commandResolver.GetTenantKey(new EnvironmentOptions { Environment = args.EnvironmentName });
				turn = batchJournal.Begin(args, target, () => ended.Task);
			}
			catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
				// The journal is a safeguard for a re-submit, not a condition of the batch: without it the batch runs
				// as before, and the note says that a re-submit may apply it again.
				logger.WriteWarning(
					$"sync-schemas could not record the batch, so sending it again may apply it again: {SensitiveErrorTextRedactor.Redact(exception.Message)}");
			}
		}
		if (turn is null) {
			try {
				return await RunWithDeadline(args, server, requestContext,
					(reportStage, workToken) => ExecuteBatch(args, reportStage, workToken, journaled: false), cancellationToken)
					.ConfigureAwait(false);
			} catch (McpResponseDeadlineExceededException) {
				return InProgressResponse(args, journaled: false);
			}
		}
		return turn.Kind switch {
			SchemaSyncBatchTurnKind.Run => await RunJournaled(args, turn, ended, server, requestContext,
				cancellationToken).ConfigureAwait(false),
			SchemaSyncBatchTurnKind.JoinRun => await JoinRun(args, turn, cancellationToken).ConfigureAwait(false),
			SchemaSyncBatchTurnKind.WaitForOtherProcess => await WaitForOtherProcess(args, turn, cancellationToken)
				.ConfigureAwait(false),
			SchemaSyncBatchTurnKind.Result when turn.Response is { } storedResult => await AnswerStoredResult(args, turn,
				storedResult, server, requestContext, cancellationToken).ConfigureAwait(false),
			_ => Answer(args, turn)
		};
	}

	// The same batch sent again after its run ended: the stored result is answered and nothing is applied again. When
	// that result's OData model was not confirmed, the OData check runs once more for what it left open (APD-20112):
	// one read, and one more rebuild request while the model is still stale. That is the recovery its warning names,
	// so a stored result must not answer the same stale warning to every repeat.
	private async Task<SchemaSyncResponse> AnswerStoredResult(SchemaSyncArgs args, SchemaSyncBatchTurn turn,
		SchemaSyncResponse storedResult, global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext, CancellationToken cancellationToken) {
		SchemaSyncResponse stored = WithEarlierRun(storedResult, turn.StartedUtc, turn.FinishedUtc);
		IReadOnlyList<ODataModelExpectation> recheck = SchemaSyncODataExpectations.ToRecheck(storedResult.ODataModel);
		if (recheck.Count == 0) {
			return stored;
		}
		try {
			return await RunWithDeadline(args, server, requestContext,
				(reportStage, workToken) => RecheckStoredODataModel(args.EnvironmentName, turn, storedResult.ODataModel,
					recheck, reportStage, workToken) ?? stored, cancellationToken).ConfigureAwait(false);
		}
		catch (McpResponseDeadlineExceededException) {
			// The site answered slowly: the stored answer still says truthfully that the model is not confirmed, and the
			// next repeat reads again. The read goes on in the background until its own 20 s budget ends; its answer is
			// dropped.
			return stored;
		}
		catch (Exception exception) when (exception is not OperationCanceledException
			&& !McpExceptionPolicy.IsUnrecoverable(exception)) {
			// The read is an extra on top of a result that exists; a fault in it must not turn that result into an error.
			logger.WriteWarning(
				$"The OData model was not read again: {SensitiveErrorTextRedactor.Redact(exception.Message)}");
			return stored;
		}
	}

	/// <summary>
	/// How long a stored result's OData read waits for the environment's tenant lock before it gives up and answers
	/// the stored result. Bounded, so that repeats sent while a long call (a compile, another batch) holds the lock do
	/// not queue up checks that run one after another once it is free.
	/// </summary>
	internal TimeSpan StoredResultLockWait { get; set; } = TimeSpan.FromSeconds(10);

	// Reads OData once more, under the tenant lock like the batch's own check, for a stored result's open entities, and
	// answers the stored result with odata-model and warnings from that read. Null when the read gave nothing to
	// answer: the lock stayed taken for StoredResultLockWait, no check is registered, or the check faulted.
	private SchemaSyncResponse? RecheckStoredODataModel(string environmentName, SchemaSyncBatchTurn turn,
		SchemaSyncODataModel storedModel, IReadOnlyList<ODataModelExpectation> recheck, Action<string> reportStage,
		CancellationToken cancellationToken) {
		string tenantKey = commandResolver.GetTenantKey(new EnvironmentOptions { Environment = environmentName });
		object tenantLock = McpToolExecutionLock.GetLock(tenantKey);
		McpToolExecutionLock.MarkInUse(tenantKey);
		bool entered = false;
		ODataModelFreshness? freshness;
		try {
			Monitor.TryEnter(tenantLock, StoredResultLockWait, ref entered);
			if (!entered) {
				logger.WriteWarning("The OData model was not read again: another call to this environment held it.");
				return null;
			}
			freshness = RunODataModelCheck(environmentName, recheck, ODataModelCheckMode.SingleRound, reportStage,
				cancellationToken, reportFault: false);
		}
		finally {
			if (entered) {
				Monitor.Exit(tenantLock);
			}
			McpToolExecutionLock.MarkAvailable(tenantKey);
		}
		if (freshness is null) {
			return null;
		}
		(SchemaSyncODataModel? model, IReadOnlyList<string>? warnings) = DescribeODataCheck(recheck, freshness,
			storedModel.Unverified ?? [], storedModel.Checked, journaled: true);
		return WithEarlierRun(turn.Response, turn.StartedUtc, turn.FinishedUtc, (model, warnings));
	}



	/// <summary>Whether this instance keeps batches in the journal; false only where a test builds it without one.</summary>
	internal bool KeepsBatchJournal => batchJournal is not null;

	private TimeSpan ResponseDeadline => ResponseDeadlineOverride ?? McpProgressHeartbeat.DefaultResponseDeadline;

	// The work goes on after the call answered IN PROGRESS, and the MCP SDK disposes the source of the request's token
	// as soon as the call answers: a wait on that token then throws ObjectDisposedException (APD-20112). So the work
	// gets a token of its own source, still cancelled with the request, that lives until the work ends.
	private Task<SchemaSyncResponse> RunWithDeadline(SchemaSyncArgs args,
		global::ModelContextProtocol.Server.McpServer server, RequestContext<CallToolRequestParams> requestContext,
		Func<Action<string>, CancellationToken, SchemaSyncResponse> work, CancellationToken cancellationToken) {
		CancellationTokenSource workSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		return McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(
			server,
			requestContext?.Params?.ProgressToken,
			ToolName,
			(Action<string> reportStage) => {
				using (workSource) {
					return work(reportStage, workSource.Token);
				}
			},
			deadline: ResponseDeadlineOverride,
			cancellationToken: cancellationToken);
	}

	private SchemaSyncResponse InProgressResponse(SchemaSyncArgs args, bool journaled = true) =>
		new() { Success = false, InProgress = BuildInProgressNote(args, ResponseDeadline, journaled) };

	// This call runs the batch. Its result is received here when the batch ends before the deadline; otherwise the
	// journal keeps it for the same batch sent again.
	private async Task<SchemaSyncResponse> RunJournaled(SchemaSyncArgs args, SchemaSyncBatchTurn turn,
		TaskCompletionSource<SchemaSyncBatchOutcome> ended, global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext, CancellationToken cancellationToken) {
		SchemaSyncResponse response;
		try {
			response = await RunWithDeadline(args, server, requestContext, (reportStage, workToken) => {
				try {
					SchemaSyncResponse result = ExecuteBatch(args, reportStage, workToken, journaled: true);
					ended.TrySetResult(new SchemaSyncBatchOutcome(result, null));
					return result;
				}
				catch (Exception exception) {
					ended.TrySetResult(new SchemaSyncBatchOutcome(null, exception));
					throw;
				}
			}, cancellationToken).ConfigureAwait(false);
		}
		catch (McpResponseDeadlineExceededException) {
			return InProgressResponse(args);
		}
		catch (Exception) when (ended.Task.IsCompleted) {
			// The batch threw: this caller gets the error, and the record says the outcome is unknown.
			await turn.Run!.ConfigureAwait(false);
			throw;
		}
		// The record keeps the result, so a retry after a lost answer gets it instead of applying the batch again.
		await turn.Run!.ConfigureAwait(false);
		return response;
	}

	// This clio process runs the same batch: wait for that run up to the deadline.
	private async Task<SchemaSyncResponse> JoinRun(SchemaSyncArgs args, SchemaSyncBatchTurn turn,
		CancellationToken cancellationToken) {
		Task<SchemaSyncBatchOutcome> run = turn.Run!;
		using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		Task ended = await Task.WhenAny(run, Task.Delay(ResponseDeadline, wait.Token)).ConfigureAwait(false);
		if (ended != run) {
			cancellationToken.ThrowIfCancellationRequested();
			return InProgressResponse(args);
		}
		await wait.CancelAsync().ConfigureAwait(false);
		SchemaSyncBatchOutcome outcome = await run.ConfigureAwait(false);
		// Every call that joined while the run went on answers its result: all of them were sent before it ended.
		return outcome.Response is not null
			? WithEarlierRun(outcome.Response, startedUtc: null, finishedUtc: null)
			: OutcomeUnknownResponse(args, null, outcome.Failure);
	}

	// Another clio process runs the same batch: read its record until it ends, the process stops or the deadline.
	private async Task<SchemaSyncResponse> WaitForOtherProcess(SchemaSyncArgs args, SchemaSyncBatchTurn turn,
		CancellationToken cancellationToken) {
		System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
		while (waited.Elapsed < ResponseDeadline) {
			await Task.Delay(OtherProcessPollInterval, cancellationToken).ConfigureAwait(false);
			SchemaSyncBatchTurn now;
			try {
				now = batchJournal!.Poll(turn.Key);
			}
			catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
				logger.WriteWarning(
					$"sync-schemas could not read the batch's record: {SensitiveErrorTextRedactor.Redact(exception.Message)}");
				break;
			}
			if (now.Kind != SchemaSyncBatchTurnKind.WaitForOtherProcess) {
				return Answer(args, now);
			}
		}
		return InProgressResponse(args);
	}

	/// <summary>How often a call reads the record of a batch another clio process runs.</summary>
	internal TimeSpan OtherProcessPollInterval { get; set; } = TimeSpan.FromSeconds(1);

	private static SchemaSyncResponse Answer(SchemaSyncArgs args, SchemaSyncBatchTurn turn) =>
		turn.Kind switch {
			SchemaSyncBatchTurnKind.Result when turn.Response is not null =>
				WithEarlierRun(turn.Response, turn.StartedUtc, turn.FinishedUtc),
			_ => OutcomeUnknownResponse(args, turn.StartedUtc, null)
		};

	// The stored result of the same batch, marked as such. oDataReread carries a fresh OData check that replaces the
	// stored odata-model and warnings (APD-20112); every other field is the stored one.
	private static SchemaSyncResponse WithEarlierRun(SchemaSyncResponse response, DateTime? startedUtc,
		DateTime? finishedUtc, (SchemaSyncODataModel? Model, IReadOnlyList<string>? Warnings)? oDataReread = null) {
		string when = (startedUtc, finishedUtc) switch {
			({ } started, { } finished) => $" (started {started:yyyy-MM-dd HH:mm:ss} UTC, finished {finished:yyyy-MM-dd HH:mm:ss} UTC)",
			({ } started, null) => $" (started {started:yyyy-MM-dd HH:mm:ss} UTC)",
			_ => " (this call waited for it)"
		};
		return new SchemaSyncResponse {
			Success = response.Success,
			Results = response.Results,
			ResumePlan = response.ResumePlan,
			DataForge = response.DataForge,
			ODataModel = oDataReread is { } reread ? reread.Model : response.ODataModel,
			Warnings = oDataReread is { } rereadWarnings ? rereadWarnings.Warnings : response.Warnings,
			EarlierRun = $"ALREADY RAN — this same batch already ran{when}; this is its stored result, and this call "
				+ "applied nothing."
				+ (oDataReread is null
					? string.Empty
					: " Its OData model was not confirmed, so this call read OData once more: odata-model and warnings "
						+ "are from that read.")
				+ " To apply the same batch again on purpose, send it with run-again: true."
		};
	}

	/// <summary>The answer of a batch whose earlier run stopped without a result: nothing is applied.</summary>
	/// <param name="args">The call's arguments.</param>
	/// <param name="startedUtc">When the earlier run started, when known.</param>
	/// <param name="failure">What stopped the earlier run, when this process saw it.</param>
	internal static SchemaSyncResponse OutcomeUnknownResponse(SchemaSyncArgs args, DateTime? startedUtc,
		Exception? failure) {
		string started = startedUtc is { } at ? $" at {at:yyyy-MM-dd HH:mm:ss} UTC" : string.Empty;
		string cause = failure is null
			? "it stopped before it recorded a result (the clio process that ran it ended, for example when the MCP server was restarted, or the run failed)"
			: $"it stopped with an error before it reported a result: {SensitiveErrorTextRedactor.Redact(failure.Message)}";
		return new SchemaSyncResponse {
			Success = false,
			OutcomeUnknown = $"OUTCOME UNKNOWN — the same sync-schemas batch on '{args.EnvironmentName}' started{started}, "
				+ $"and {cause}. Some of its operations may be applied, including seed-data rows. This call applied "
				+ "nothing. Read what the batch names before sending it again (get-entity-schema-properties for the "
				+ "schemas, a data read for seed-data rows). Sending the same batch again answers this note; to run it "
				+ "again, leave out what is already there or send it with run-again: true, which inserts again the "
				+ "seed-data rows that have neither a Name nor an Id."
		};
	}

	/// <summary>The answer of a batch still running when the response deadline passes.</summary>
	/// <param name="args">The call's arguments.</param>
	/// <param name="deadline">The response deadline that passed.</param>
	/// <param name="journaled">Whether the batch journal keeps this run, so that the same batch is not applied again.</param>
	internal static string BuildInProgressNote(SchemaSyncArgs args, TimeSpan deadline, bool journaled = true) {
		int operationCount = args.Operations?.Count() ?? 0;
		int waitSeconds = (int)Math.Ceiling(
			(EstimatedOperationDuration * Math.Max(1, operationCount) + ODataModelFreshnessCheck.Budget).TotalSeconds);
		return $"IN PROGRESS — sync-schemas on '{args.EnvironmentName}' is still running: it applies {operationCount} "
			+ "schema operation(s) (each publish takes 25-45 s) and then checks, for up to "
			+ $"{ODataModelFreshnessCheck.Budget.TotalSeconds:0} s, that the OData model serves the changed columns. "
			+ $"This call answered at its response deadline of {deadline.TotalSeconds:0} s so the client does not drop "
			+ "it; nothing is confirmed yet, and the work goes on in clio. Until it finishes, every clio call to this "
			+ $"environment waits. Wait about {waitSeconds} s, then submit the same batch once more"
			+ (journaled
				? ", unchanged: it is not applied again; the call waits for this run and answers its result, with every "
					+ "operation's result, odata-model and any OData warning. A changed batch is a new run; do not set "
					+ "run-again for this re-submit."
				: ": the schema operations already applied replay as already-satisfied, it reads OData once without "
					+ "waiting, and the reply carries every operation's result, odata-model and any OData warning. Leave "
					+ "out seed-data rows that have neither a Name nor an Id: they would be inserted again.");
	}

	/// <summary>
	/// Runs the batch synchronously, pushing a stage marker through <paramref name="reportStage"/> before
	/// each operation (and its seed step) so a long publish sequence shows per-operation progress.
	/// </summary>
	/// <param name="args">The batch.</param>
	/// <param name="reportStage">Receives the stage markers.</param>
	/// <param name="cancellationToken">Ends the batch early.</param>
	/// <param name="journaled">Whether the batch journal keeps this run, so that the same batch sent again is not
	/// applied again; the OData warning's recovery step is worded by it. False by default: the unjournaled wording
	/// warns about rows that a replay would insert again, which is the safe reading when it is not known.</param>
	internal SchemaSyncResponse ExecuteBatch(SchemaSyncArgs args, Action<string> reportStage,
		CancellationToken cancellationToken = default, bool journaled = false) {
		// Materialize the operations once so the enrichment collectors and the execution loop share a single
		// enumeration pass (args.Operations may be a lazy IEnumerable).
		// The top-level field-shape check runs BEFORE the operations array is materialized. Order matters: a
		// mis-keyed `operations` (or an omitted one) leaves the non-nullable positional property null, and
		// `Enumerable.ToList(null)` would throw ArgumentNullException — surfacing as "Value cannot be null.
		// (Parameter 'source')", which is exactly the unactionable answer this validation exists to remove.
		string? argsError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData,
			ArgsFieldAliases,
			".",
			ArgsFieldHint);
		if (argsError is not null) {
			return BuildTopLevelRejection($"sync-schemas arguments are invalid: {argsError} Nothing was applied.");
		}
		// An omitted `operations` leaves ExtensionData empty, so the alias check above cannot catch it.
		if (args.Operations is null) {
			return BuildTopLevelRejection(
				$"sync-schemas arguments are invalid: 'operations' is required and must be a non-empty array of schema operations. {ArgsFieldHint} Nothing was applied.");
		}
		IReadOnlyList<SchemaSyncOperation> operations =
			args.Operations as IReadOnlyList<SchemaSyncOperation> ?? args.Operations.ToList();
		if (operations.Count == 0) {
			return BuildTopLevelRejection(
				$"sync-schemas arguments are invalid: 'operations' is empty, so there is nothing to apply. Send at least one operation. {ArgsFieldHint} Nothing was applied.");
		}
		// Data Forge enrichment is DIAGNOSTIC ONLY — it never gates the schema operations below. The
		// builder already degrades gracefully (an unhealthy dataforge subsystem, e.g. 'baseUri: Value
		// cannot be null', is caught and surfaced as a warning rather than thrown). This outer guard is
		// belt-and-suspenders: a throwing enrichment service must NEVER fail an otherwise-valid column
		// op — degrade by attaching the warning and proceeding (field-test defect #2).
		ApplicationDataForgeResult? dataForge = null;
		if (enrichmentService is not null) {
			try {
				dataForge = enrichmentService.Enrich(
					args.EnvironmentName,
					CollectCandidateTerms(operations),
					CollectLookupHints(operations),
					cancellationToken);
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				// Rethrow only when the CALLER's own token requested the cancellation — it must propagate
				// rather than be degraded into a warning and let the batch continue. TaskCanceledException
				// (which derives from OperationCanceledException) can also surface from an alternate
				// enrichment implementation's own independent timeout; that is an operational failure like
				// any other and must still degrade to a warning (review #1143 follow-up).
				throw;
			} catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
				// Degrade ONLY operational enrichment failures (dataforge/HTTP/data-layer) into a warning —
				// a fatal condition or programming defect (OOM/NRE/…) must propagate, not be hidden here
				// (project rule: no blanket catch). The recoverable set is open-ended, so we exclude the
				// unrecoverable set rather than enumerate every operational type the builder may surface.
				dataForge = new ApplicationDataForgeResult(
					Used: true,
					Health: null,
					Status: null,
					Coverage: new DataForgeCoverage(false, false, false, false, false),
					// Redact before surfacing: a dataforge/HTTP/data-layer failure routinely carries
					// absolute paths, target URIs, and connection-string hosts (e.g. the 'baseUri: …'
					// case named above), and this warning is copied verbatim into the MCP client/
					// transcript — the same information-disclosure class the throw paths already redact.
					Warnings: [$"dataforge:{SensitiveErrorTextRedactor.Redact(ex.Message)}"],
					ContextSummary: new ApplicationDataForgeContextSummary([], [], [], []));
			}
		}
		int total = operations.Count;
		var state = new BatchExecutionState();
		(SchemaSyncODataModel? Model, IReadOnlyList<string>? Warnings) oDataCheck = (null, null);
		// FR-05: serialize on the per-tenant lock keyed by the environment the batch's schema commands
		// resolve under, so different tenants run concurrently instead of behind one global lock.
		string tenantKey = commandResolver.GetTenantKey(new EnvironmentOptions { Environment = args.EnvironmentName });
		lock (McpToolExecutionLock.GetLock(tenantKey)) {
			McpToolExecutionLock.MarkInUse(tenantKey);
			bool previousPreserveMessages = logger.PreserveMessages;
			logger.PreserveMessages = true;
			// Batch-level cap on total retry backoff so a large flapping batch cannot accumulate
			// synchronous in-lock sleep toward the MCP client per-call ceiling (see DefaultMaxCumulativeRetryDelay).
			var retryBudget = new RetryBudget(_maxCumulativeRetryDelay);
			BatchContext batchContext = new(args, tenantKey, retryBudget, reportStage, total, state);
			try {
				for (int index = 0; index < total; index++) {
					cancellationToken.ThrowIfCancellationRequested();
					if (!ExecuteBatchOperation(operations[index], index, batchContext)) {
						break;
					}
				}
				// Still inside the tenant lock: no other call can publish and re-queue a build mid-check. Runs after
				// a mid-batch abort too, for the operations that succeeded; a rejected payload touches nothing.
				oDataCheck = CheckODataModel(args.EnvironmentName, state.OData, reportStage, cancellationToken,
					journaled);
			} finally {
				logger.ClearMessages();
				logger.PreserveMessages = previousPreserveMessages;
				McpToolExecutionLock.MarkAvailable(tenantKey);
			}
		}
		return new SchemaSyncResponse {
			Success = state.Results.Count > 0 && state.Results.All(r => r.Success),
			Results = state.Results,
			ResumePlan = BuildResumePlan(operations, state),
			DataForge = dataForge,
			ODataModel = oDataCheck.Model,
			Warnings = oDataCheck.Warnings
		};
	}

	/// <summary>
	/// Confirms that OData serves what the batch's successful operations name, and words what it could not confirm
	/// as top-level warnings (APD-20112). Only a call whose own operations changed the OData model polls (up to the
	/// budget); a call that changed nothing OData sees - a re-submit - reads OData once and answers at once. The
	/// schema operations' own success is not touched: they are saved and published, and failing them would send the
	/// caller into a replay that cannot rebuild OData any faster.
	/// </summary>
	private (SchemaSyncODataModel? Model, IReadOnlyList<string>? Warnings) CheckODataModel(
		string environmentName, SchemaSyncODataBatch batch, Action<string> reportStage,
		CancellationToken cancellationToken, bool journaled) {
		IReadOnlyList<ODataModelExpectation> expectations = batch.BuildExpectations();
		IReadOnlyList<SchemaSyncODataEntity> unverified = batch.BuildUnverified();
		ODataModelFreshness nothingProbed = new(true, [], [], null, false, TimeSpan.Zero, false,
			ODataModelCheckMode.SingleRound);
		if (expectations.Count == 0) {
			return unverified.Count == 0
				? (null, null)
				: (SchemaSyncODataExpectations.ToModel(expectations, nothingProbed, unverified), null);
		}
		ODataModelCheckMode mode = batch.ChangedModel ? ODataModelCheckMode.Poll : ODataModelCheckMode.SingleRound;
		ODataModelFreshness? freshness = RunODataModelCheck(environmentName, expectations, mode, reportStage,
			cancellationToken, reportFault: true);
		return freshness is null
			? (null, null)
			: DescribeODataCheck(expectations, freshness, unverified, checkedEntities: null, journaled);
	}

	// Runs the OData model check; null when no check is registered. A fault never fails the schema operations, which
	// are already saved and published: after a batch the entities count as not confirmed and the warning names the
	// fault (reportFault), because the site's own refusals are absorbed inside the check and a fault that gets here is
	// on clio's side, not an answer from the site; on a stored result's re-read it gives null, so the stored answer is kept.
	private ODataModelFreshness? RunODataModelCheck(string environmentName,
		IReadOnlyList<ODataModelExpectation> expectations, ODataModelCheckMode mode, Action<string> reportStage,
		CancellationToken cancellationToken, bool reportFault) {
		try {
			IODataModelFreshnessCheck check = commandResolver.Resolve<IODataModelFreshnessCheck>(
				new EnvironmentOptions { Environment = environmentName });
			return check?.WaitUntilFresh(expectations, mode, reportStage, cancellationToken);
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw;
		} catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			string fault = $"{ex.GetType().Name}: {SensitiveErrorTextRedactor.Redact(ex.Message)}";
			logger.WriteWarning($"The OData model check could not run: {fault}");
			return reportFault
				? new ODataModelFreshness(false, expectations, [], null, false, TimeSpan.Zero, false, mode, fault)
				: null;
		}
	}

	// The odata-model member and the top-level warnings of a finished check.
	private static (SchemaSyncODataModel? Model, IReadOnlyList<string>? Warnings) DescribeODataCheck(
		IReadOnlyList<ODataModelExpectation> expectations, ODataModelFreshness freshness,
		IReadOnlyList<SchemaSyncODataEntity> unverified, IReadOnlyList<string>? checkedEntities, bool journaled) {
		List<string> warnings = [
			.. freshness.NotConfirmed.Select(e =>
				SchemaSyncODataExpectations.BuildNotConfirmedWarning(e, freshness, journaled)),
			.. freshness.Unreachable.Select(SchemaSyncODataExpectations.BuildUnreachableWarning)
		];
		return (SchemaSyncODataExpectations.ToModel(expectations, freshness, unverified, checkedEntities),
			warnings.Count == 0 ? null : warnings);
	}

	/// <summary>
	/// The OData change of a create-lookup/create-entity that converged: Id and every requested column must be
	/// served, and the inherited lookups a reconcile redirected cannot be confirmed by a read. A virtual or DB-view
	/// entity is not probed (its read goes to a provider or a separately provisioned view, so a failed read would
	/// not mean a stale model).
	/// </summary>
	/// <param name="op">The operation.</param>
	/// <param name="operationName">create-lookup or create-entity.</param>
	/// <param name="changingPlan">The first plan of this call that created or reconciled the schema; null when every
	/// attempt found it already satisfied.</param>
	private static SchemaSyncODataChange? BuildCreateODataChange(SchemaSyncOperation op, string operationName,
		SchemaConvergencePlan? changingPlan) {
		if (string.Equals(operationName, CreateEntityOperationName, StringComparison.Ordinal)
			&& (op.IsVirtual || op.IsDBView == true)) {
			return null;
		}
		IEnumerable<string> redirected = changingPlan?.Outcome == SchemaConvergenceOutcome.Reconcile
			? changingPlan.ColumnsToModify
				.Where(m => string.IsNullOrWhiteSpace(m.NewName) && SchemaSyncODataExpectations.ChangesContract(m))
				.Select(m => m.ResolveColumnName()?.Trim()).OfType<string>()
			: [];
		return SchemaSyncODataExpectations.ForCreate(op.SchemaName, changingPlan is not null,
			(op.Columns ?? []).Select(c => (c.ResolveName(), c.ResolveType())), redirected);
	}

	/// <summary>
	/// Runs one batch operation (validation → schema step → inline seed step), recording its results and any
	/// abort/deferred-seed bookkeeping on <paramref name="state"/>. Returns <see langword="false"/> when the
	/// batch must stop (stop-on-first-failure), <see langword="true"/> to continue with the next operation.
	/// </summary>
	private bool ExecuteBatchOperation(SchemaSyncOperation op, int index, BatchContext ctx) {
		logger.ClearMessages();
		// Field-shape and schema-name checks run before the seed-row checks and before any server call: an
		// operation whose keys did not bind must never reach the convergence read, or the caller gets a
		// success envelope for work that silently did nothing.
		// NOTE: the || short-circuit is load-bearing — every Try* method opens by setting the out parameter to
		// null, so a later call must not run once an earlier one has produced the failure.
		bool shapeRejected =
			TryValidateOperationFields(op, index, out SchemaSyncOperationResult? fieldValidationFailure)
			|| TryValidateColumnPayloadFields(op, index, out fieldValidationFailure)
			|| TryValidateSchemaName(op, index, out fieldValidationFailure)
			|| TryValidateStorageKind(op, index, out fieldValidationFailure);
		if (shapeRejected || TryValidateSeedRows(op, index, out fieldValidationFailure)) {
			ctx.State.Results.Add(Classify(fieldValidationFailure, index));
			// A validation failure applied nothing on the server. A seed-row failure is still resubmittable
			// as-is once the rows are corrected, but a SHAPE rejection must not be echoed back under a
			// "resubmit verbatim" instruction — the caller has to fix the field names first.
			ctx.State.Abort(index, op, resubmittableVerbatim: !shapeRejected);
			return false;
		}
		ctx.ReportStage($"{index + 1}/{ctx.Total}: {GetReportedOperationType(op)} {op.SchemaName}");
		SchemaSyncOperationResult result =
			Classify(ExecuteOperation(op, ctx.Args, index, ctx.TenantKey, ctx.RetryBudget), index);
		ctx.State.Results.Add(result);
		if (result.Success && result.ODataChange is not null) {
			ctx.State.OData.Add(result.ODataChange);
		}
		if (!result.Success) {
			// An operation whose `type` never bound to a dispatch arm (legacy `operation` key, missing or
			// invalid `type`) fails HERE rather than in the Try* chain above, but it is the same class of
			// failure: no edit to the rows or the environment can make that payload succeed. Echoing it back
			// under "resubmit ONLY the operations in resume-plan.operations" would send an agent into an
			// endless replay of a call that can never bind (PR #1354 review), so it is excluded from the plan
			// exactly like the field-shape rejections.
			ctx.State.Abort(index, op, resubmittableVerbatim: !IsUnbindableOperationType(op));
			return false;
		}
		if (op.SeedRows?.Any() != true || IsSeedDataOperation(op)) {
			return true;
		}
		return ExecuteInlineSeedStep(op, index, ctx, result);
	}

	/// <summary>
	/// Invariant context for one <c>sync-schemas</c> batch: everything the per-operation steps need besides the
	/// operation and its index. Bundled into one record so the step methods stay within the parameter budget
	/// (Sonar S107) and a new batch-wide concern is threaded by adding a field here rather than a parameter to
	/// every step.
	/// </summary>
	private sealed record BatchContext(
		SchemaSyncArgs Args,
		string TenantKey,
		RetryBudget RetryBudget,
		Action<string> ReportStage,
		int Total,
		BatchExecutionState State);

	/// <summary>
	/// Runs (or deliberately skips) the inline seed step attached to a succeeded create operation. Returns
	/// <see langword="false"/> when the seed failed and the batch must abort.
	/// </summary>
	private bool ExecuteInlineSeedStep(
		SchemaSyncOperation op, int index, BatchContext ctx, SchemaSyncOperationResult createResult) {
		if (string.Equals(createResult.Outcome, AlreadySatisfiedOutcome, StringComparison.Ordinal)) {
			// AC-2 replay-safety: an `already-satisfied` create is the verbatim-replay signal — the schema
			// already fully existed, so nothing was applied on this call. Inline seed-rows are NOT replay-safe
			// for rows without a stable key: EnsureRowId mints a fresh Guid for every row that has neither a
			// Name nor an explicit Id, so RowExistsInTable is always false and a verbatim replay of a
			// `create + inline seed-rows` batch would double-insert. Skip the inline seed on this signal and
			// surface both an explicit note AND a resume-plan entry carrying the equivalent standalone
			// seed-data op: the outcome may also come from a landed-but-lost-response create earlier in THIS
			// call (attempt 1 committed, attempt 2 re-classified to `already-satisfied`), where the rows were
			// genuinely never seeded — a success-keyed consumer must still get a recovery affordance instead
			// of silently losing the writes. Resubmitting that standalone op reconciles rows by key.
			// `reconciled` is deliberately NOT skipped: a delta was genuinely applied this call (first
			// application), so the inline seed must run; the next verbatim replay then classifies as
			// `already-satisfied` and is skipped here.
			ctx.State.Results.Add(Classify(BuildSkippedInlineSeedResult(op), index));
			ctx.State.DeferredSeedOperations.Add((index, BuildSeedResumeOperation(op)));
			return true;
		}
		ctx.ReportStage($"{index + 1}/{ctx.Total}: seed-data {op.SchemaName}");
		logger.ClearMessages();
		SchemaSyncOperationResult seedResult =
			Classify(ExecuteSeedData(op, ctx.Args, ctx.TenantKey, ctx.RetryBudget), index);
		ctx.State.Results.Add(seedResult);
		if (seedResult.Success) {
			return true;
		}
		// The create step already applied server-side, so resuming must NOT recreate the schema — resubmit
		// only the seeding as a first-class seed-data operation.
		ctx.State.Abort(index, BuildSeedResumeOperation(op));
		return false;
	}

	private static IReadOnlyList<string> CollectCandidateTerms(IReadOnlyList<SchemaSyncOperation> operations) {
		return operations
			.Where(op => !string.IsNullOrWhiteSpace(op.SchemaName))
			.Select(op => op.SchemaName.Trim())
			.Concat(operations
				.SelectMany(op => (IEnumerable<string>?)op.TitleLocalizations?.Values ?? [])
				.Where(title => !string.IsNullOrWhiteSpace(title))
				.Select(title => title.Trim()))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	private static IReadOnlyList<string> CollectLookupHints(IReadOnlyList<SchemaSyncOperation> operations) {
		return operations
			.Where(op => string.Equals(op.Type, "create-lookup", StringComparison.Ordinal)
				&& !string.IsNullOrWhiteSpace(op.SchemaName))
			.Select(op => op.SchemaName.Trim())
			.Concat(operations
				.Where(op => string.Equals(op.Type, "create-lookup", StringComparison.Ordinal))
				.SelectMany(op => (IEnumerable<string>?)op.TitleLocalizations?.Values ?? [])
				.Where(title => !string.IsNullOrWhiteSpace(title))
				.Select(title => title.Trim()))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	// Stamps the machine-readable status and the input operation index onto a result so callers can
	// separate completed from failed operations without positional guessing.
	private static SchemaSyncOperationResult Classify(SchemaSyncOperationResult result, int operationIndex) {
		result.OperationIndex = operationIndex;
		// Preserve a status already set by FinalizeResult (the create/update/seed success paths — including
		// already-satisfied — route through it). Only default it for results that never reach FinalizeResult
		// and set no status themselves: validation failures, the unknown-op result, the collision result, the
		// missing-update-operations error, and the deterministic catch-path failures.
		result.Status ??= result.Success ? "completed" : FailedStatus;
		return result;
	}

	private static bool IsSeedDataOperation(SchemaSyncOperation op) =>
		string.Equals(op.Type, SeedDataOperationName, StringComparison.Ordinal);

	/// <summary>
	/// Whether this operation's <c>type</c> binds to a dispatch arm of <see cref="ExecuteOperation"/>. The
	/// complement of the <c>_ =&gt;</c> default branch, kept beside it so the two cannot drift: a false here
	/// means the operation reports <see cref="BuildUnknownOperationError"/> and is NOT resubmittable verbatim.
	/// </summary>
	private static bool IsUnbindableOperationType(SchemaSyncOperation op) =>
		op.Type is not (CreateLookupOperationName or CreateEntityOperationName
			or UpdateEntityOperationName or SeedDataOperationName);

	private SchemaSyncOperationResult ExecuteOperation(SchemaSyncOperation op, SchemaSyncArgs args, int operationIndex, string tenantKey, RetryBudget retryBudget) {
		return op.Type switch {
			CreateLookupOperationName => ExecuteCreateSchema(op, args, "BaseLookup", false, CreateLookupOperationName, tenantKey, retryBudget),
			CreateEntityOperationName => ExecuteCreateSchema(op, args, op.ParentSchemaName, op.ExtendParent, CreateEntityOperationName, tenantKey, retryBudget),
			UpdateEntityOperationName => ExecuteUpdateEntity(op, args, tenantKey, retryBudget),
			SeedDataOperationName => ExecuteSeedData(op, args, tenantKey, retryBudget),
			_ => new SchemaSyncOperationResult {
				Type = GetReportedOperationType(op),
				SchemaName = op.SchemaName,
				Success = false,
				Error = BuildUnknownOperationError(op, operationIndex)
			}
		};
	}

	/// <summary>
	/// Mis-spellings of the top-level <see cref="SchemaSyncArgs"/> fields, mapped to their canonical
	/// kebab-case names.
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> ArgsFieldAliases =
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["packageName"] = "package-name",
			["package_name"] = "package-name",
			["package"] = "package-name",
			["ops"] = "operations",
			["operation-list"] = "operations",
			["Operations"] = "operations"
		}.Concat(McpToolArgumentSupport.EnvironmentNameAliases)
		.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

	/// <summary>The valid top-level field names, listed in every top-level rejection.</summary>
	private const string ArgsFieldHint = "Valid fields: environment-name, package-name, operations, run-again.";

	/// <summary>
	/// Builds the whole-call rejection envelope used when the arguments fail before any operation runs, so the
	/// response literal is not duplicated per failure branch.
	/// </summary>
	private static SchemaSyncResponse BuildTopLevelRejection(string error) {
		return new SchemaSyncResponse {
			Success = false,
			Results = [
				new SchemaSyncOperationResult {
					Type = ToolName,
					Success = false,
					Status = FailedStatus,
					// NO operation ran, and none was even examined - the arguments were rejected before the
					// `operations` array was materialized. Leaving the default 0 here serialized
					// `operation-index: 0`, telling a caller that operations[0] is the culprit; an agent keying
					// recovery off that field would resubmit from index 1 and skip a schema operation that was
					// never applied (PR #1354 review). NoOperationIndex is the sentinel for "this result is
					// about the call, not about an operation".
					OperationIndex = NoOperationIndex,
					Error = error
				}
			]
		};
	}

	/// <summary>
	/// The mis-spellings of a <see cref="SchemaSyncOperation"/> field an LLM tends to emit, each mapped to the
	/// canonical kebab-case name. Without this table an unbound field lands in
	/// <see cref="SchemaSyncOperation.ExtensionData"/> and is dropped by System.Text.Json without a word, so a
	/// <c>create-lookup</c> carrying rows under the wrong key reports <c>outcome: created</c> and seeds nothing
	/// (issue #1303 A1).
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> OperationFieldAliases =
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["seed-data"] = SeedRowsFieldName,
			["seedData"] = SeedRowsFieldName,
			["seed_data"] = SeedRowsFieldName,
			["seedRows"] = SeedRowsFieldName,
			["seed_rows"] = SeedRowsFieldName,
			["rows"] = SeedRowsFieldName,
			["values"] = SeedRowsFieldName,
			["name"] = "schema-name",
			["schemaName"] = "schema-name",
			["schema_name"] = "schema-name",
			["titleLocalizations"] = "title-localizations",
			["title_localizations"] = "title-localizations",
			["parentSchemaName"] = "parent-schema-name",
			["parent_schema_name"] = "parent-schema-name",
			["extendParent"] = "extend-parent",
			["extend_parent"] = "extend-parent",
			["updateOperations"] = "update-operations",
			["update_operations"] = "update-operations",
			["isVirtual"] = "is-virtual",
			["is_virtual"] = "is-virtual",
			["isDBView"] = "is-db-view",
			["is_db_view"] = "is-db-view"
		};

	/// <summary>
	/// Field names in <see cref="SchemaSyncOperation.ExtensionData"/> that the tool itself consumes, so they
	/// must not be reported as unknown. <c>operation</c> is the legacy spelling of <c>type</c> read back in
	/// <c>GetReportedOperationType</c>/<c>BuildUnknownOperationError</c>.
	/// </summary>
	private static readonly IReadOnlySet<string> ConsumedOperationExtensionFields =
		new HashSet<string>(StringComparer.Ordinal) { "operation" };

	/// <summary>
	/// The valid <see cref="SchemaSyncOperation"/> field names, listed in the unknown-field error so the caller
	/// can correct the call without re-reading the whole contract.
	/// </summary>
	private const string OperationFieldHint =
		"Valid operation fields: type, schema-name, title-localizations, parent-schema-name, extend-parent, " +
		"columns, update-operations, seed-rows, is-virtual, is-db-view (legacy: title).";

	/// <summary>
	/// Rejects an operation whose JSON carried fields the tool cannot bind. This runs BEFORE any server call so
	/// a mis-keyed payload fails loudly instead of being partially applied: previously every unbound field was
	/// swallowed silently, which is why rows sent under <c>seed-data</c> disappeared while the operation still
	/// reported success.
	/// </summary>
	private static bool TryValidateOperationFields(
		SchemaSyncOperation op,
		int operationIndex,
		[NotNullWhen(true)] out SchemaSyncOperationResult? validationFailure) {
		validationFailure = null;
		Dictionary<string, JsonElement> unbound = (op.ExtensionData ?? [])
			.Where(pair => !ConsumedOperationExtensionFields.Contains(pair.Key))
			.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			unbound,
			OperationFieldAliases,
			".",
			OperationFieldHint);
		if (aliasError is null) {
			return false;
		}
		// 'seed-data' is a legitimate VALUE of the 'type' field, so an unqualified "rename seed-data" hint
		// reads as "the seed-data operation type is gone". Say which one the caller got wrong.
		string note = BuildRenameShapeNote(unbound);
		validationFailure = new SchemaSyncOperationResult {
			Type = GetReportedOperationType(op),
			SchemaName = op.SchemaName,
			Success = false,
			Error = $"sync-schemas operations[{operationIndex}] is invalid: {aliasError}{note} " +
				"Nothing was applied for this operation."
		};
		return true;
	}

	/// <summary>
	/// Adds the shape reminder a bare rename hint cannot carry. Renaming <c>seed-data</c>/<c>values</c>/
	/// <c>rows</c> to <c>seed-rows</c> is not enough on its own: <c>seed-rows</c> is an ARRAY whose items each
	/// wrap their columns in a <c>values</c> map, so a caller who follows the rename literally would just fail
	/// a second time — this time in the SDK binder, outside the structured envelope.
	/// </summary>
	private static string BuildRenameShapeNote(IReadOnlyDictionary<string, JsonElement> unbound) {
		if (unbound.ContainsKey("seed-data")) {
			return " Note: 'seed-data' is an operation TYPE (\"type\": \"seed-data\"), not a field; rows always go in "
				+ "'seed-rows', which is an array of row objects: \"seed-rows\": [{\"values\": {\"Name\": \"Positive\"}}].";
		}
		if (unbound.ContainsKey("values") || unbound.ContainsKey("rows")) {
			return " Note: 'seed-rows' is an ARRAY of row objects, each wrapping its columns in a 'values' map: "
				+ "\"seed-rows\": [{\"values\": {\"Name\": \"Positive\"}}].";
		}
		return string.Empty;
	}

	/// <summary>
	/// Rejects an operation whose <c>columns</c> or <c>update-operations</c> entries carry a field the column
	/// records cannot bind. It runs before the convergence read, because reconciliation can drop an
	/// already-satisfied entry, and the unknown field would then vanish unreported.
	/// </summary>
	private bool TryValidateColumnPayloadFields(
		SchemaSyncOperation op,
		int operationIndex,
		[NotNullWhen(true)] out SchemaSyncOperationResult? validationFailure) {
		validationFailure = null;
		string? error = ColumnPayloadFieldContract.FindUnknownFieldError(
				op.Columns, column => column.ExtensionData, index => $"columns[{index}]", suggestionService)
			?? ColumnPayloadFieldContract.FindUnknownFieldError(
				op.UpdateOperations, operation => operation.ExtensionData, index => $"update-operations[{index}]",
				suggestionService);
		if (error is null) {
			return false;
		}
		validationFailure = new SchemaSyncOperationResult {
			Type = GetReportedOperationType(op),
			SchemaName = op.SchemaName,
			Success = false,
			Error = $"sync-schemas operations[{operationIndex}] is invalid: {error} Nothing was applied for this operation."
		};
		return true;
	}

	/// <summary>
	/// Rejects an operation with no <c>schema-name</c> up front. Without this check a blank name reaches
	/// <c>FindEntitySchemaCommand.Validate</c>, whose message talks about the <c>--schema-name</c>/
	/// <c>--search-pattern</c>/<c>--uid</c> CLI switches that an MCP caller never used (issue #1303 C2).
	/// </summary>
	private static bool TryValidateSchemaName(
		SchemaSyncOperation op,
		int operationIndex,
		[NotNullWhen(true)] out SchemaSyncOperationResult? validationFailure) {
		validationFailure = null;
		if (!string.IsNullOrWhiteSpace(op.SchemaName)) {
			return false;
		}
		validationFailure = new SchemaSyncOperationResult {
			Type = GetReportedOperationType(op),
			SchemaName = op.SchemaName,
			Success = false,
			Error = $"sync-schemas operations[{operationIndex}] is invalid: 'schema-name' is required and cannot be empty. " +
				"Nothing was applied for this operation."
		};
		return true;
	}

	/// <summary>
	/// Rejects a virtual <c>create-entity</c> that also carries <c>seed-rows</c>. Classified with the SHAPE
	/// rejections rather than the seed-row ones on purpose: no edit to the rows can make this operation valid —
	/// the caller must drop either <c>seed-rows</c> or <c>is-virtual</c> — so echoing it back under a "resubmit
	/// these operations" instruction would advertise a recovery path that rejects forever.
	/// </summary>
	private static bool TryValidateStorageKind(
		SchemaSyncOperation op,
		int operationIndex,
		[NotNullWhen(true)] out SchemaSyncOperationResult? validationFailure) {
		validationFailure = null;
		if (op.IsDBView.HasValue && !string.Equals(op.Type, CreateEntityOperationName, StringComparison.Ordinal)) {
			validationFailure = new SchemaSyncOperationResult {
				Type = op.Type, SchemaName = op.SchemaName, Success = false,
				Error = "is-db-view is supported only for create-entity. Nothing was applied for this operation."
			};
			return true;
		}
		if (op.IsDBView == true && op.SeedRows?.Any() == true) {
			validationFailure = new SchemaSyncOperationResult {
				Type = op.Type, SchemaName = op.SchemaName, Success = false,
				Error = "DB-view create-entity operations cannot include seed-rows. Provision the SQL view separately. Nothing was applied for this operation."
			};
			return true;
		}
		if (op.SeedRows?.Any() != true
			|| !string.Equals(op.Type, CreateEntityOperationName, StringComparison.Ordinal)
			|| !op.IsVirtual) {
			return false;
		}
		validationFailure = new SchemaSyncOperationResult {
			Type = CreateEntityOperationName,
			SchemaName = op.SchemaName,
			Success = false,
			Error = $"sync-schemas operations[{operationIndex}] is invalid: virtual create-entity operations cannot "
				+ "include seed-rows because virtual entities have no physical database table. Drop 'seed-rows', or "
				+ "set 'is-virtual' to false. Nothing was applied for this operation."
		};
		return true;
	}

	private static bool TryValidateSeedRows(
		SchemaSyncOperation op,
		int operationIndex,
		[NotNullWhen(true)] out SchemaSyncOperationResult? validationFailure) {
		validationFailure = null;
		if (IsSeedDataOperation(op) && op.SeedRows?.Any() != true) {
			validationFailure = new SchemaSyncOperationResult {
				Type = SeedDataOperationName,
				SchemaName = op.SchemaName,
				Success = false,
				Error = $"sync-schemas operations[{operationIndex}] is invalid: a seed-data operation requires a non-empty 'seed-rows' array."
			};
			return true;
		}
		if (op.SeedRows?.Any() != true) {
			return false;
		}

		if (op.SeedRows.Any(row => row is null || row.Values is null)) {
			validationFailure = new SchemaSyncOperationResult {
				Type = SeedDataOperationName,
				SchemaName = op.SchemaName,
				Success = false,
				Error = $"sync-schemas operations[{operationIndex}] seed-rows validation failed: each row must contain a non-null 'values' object."
			};
			return true;
		}

		return false;
	}

	private SchemaSyncOperationResult ExecuteCreateSchema(
		SchemaSyncOperation op, SchemaSyncArgs args,
		string parentSchemaName, bool extendParent, string operationName, string tenantKey, RetryBudget retryBudget) {
		try {
			string context = $"{operationName} operation for schema '{op.SchemaName}'";
			bool isLookup = string.Equals(operationName, CreateLookupOperationName, StringComparison.Ordinal);
			IReadOnlyDictionary<string, string> titleLocalizations =
				ValidateCreateRequest(op, parentSchemaName, extendParent, isLookup, context);

			// Run the FULL convergent operation (classify → apply) inside the transient-network-retry wrapper
			// (ENG-93374/ENG-93807). Every attempt — including the FIRST — starts by reading the current server
			// state and classifying (create-if-absent / reconcile-delta / already-satisfied / durable collision)
			// BEFORE any mutation, replacing the old create-unconditionally-then-probe path. All reads are
			// server-side within this batch call. Keeping the first classify inside the loop means a transient
			// network fault on that initial read is retried like any other transient step (rather than aborting
			// the operation), honouring the advertised "transient network failures are retried per operation"
			// contract; the happy path still issues a single read (attempt 1). On a retry the re-classify lets a
			// transient/lost-response flap on the mutation converge IN-CALL (a `created` first attempt becomes
			// `already-satisfied`/`reconciled`) instead of failing on a spurious "already exists". Classifying is
			// side-effect-free, so it cannot duplicate a mutation, and a Collision observed on any read fails fast
			// (it is not a transient fault, so the loop never spins on it).
			SchemaConvergenceTarget target = BuildConvergenceTarget(op, args, parentSchemaName, extendParent, isLookup)
				with { RequestedTitleLocalizations = titleLocalizations };
			SchemaConvergencePlan? currentPlan = null;
			// Kept across attempts: a retry that re-classifies an applied create as already-satisfied still changed
			// the OData model on the earlier attempt.
			SchemaConvergencePlan? changingPlan = null;
			OperationExecution execution = RunAttempts(() => {
				currentPlan = convergenceService.Classify(target);
				changingPlan = FirstChangingPlan(changingPlan, currentPlan);
				if (currentPlan.Outcome == SchemaConvergenceOutcome.Collision) {
					// Durable collision (cross-package, incompatible parent/kind, or an existing column of another
					// type), whether surfaced on the first read or a retry re-classify: return the distinct message-less CollisionExitCode so RunAttempts
					// fails fast without retrying (a collision is not a transient fault). The structured collision
					// result (success:false + outcome:collision + collision-info) is built after the loop from the
					// captured currentPlan by BuildCollisionResult, keeping one contract shape for every collision.
					return CollisionExitCode;
				}
				if (currentPlan.Warning is not null) {
					logger.WriteWarning(currentPlan.Warning);
				}
				return ApplyConvergencePlan(currentPlan, op, args, parentSchemaName, extendParent, operationName, titleLocalizations);
			}, retryBudget);

			if (IsCollision(execution)) {
				return BuildCollisionResult(operationName, op.SchemaName, currentPlan, tenantKey);
			}
			bool converged = execution.ExitCode == 0 && execution.CaughtException is null;

			// FR-02: ensure the Lookups registration on EVERY successful create-lookup path (created,
			// reconciled, already-satisfied) — the registration service is idempotent by name, so this is
			// safe to run on an already-existing schema whose registration might still be missing. Retried on
			// its OWN scope so a registration flap never re-runs the (already applied) create/reconcile.
			if (converged && isLookup) {
				execution = execution.Append(
					EnsureLookupRegistration(op, args, titleLocalizations, context, retryBudget));
			}

			bool succeeded = execution.ExitCode == 0 && execution.CaughtException is null;
			SchemaSyncOperationResult result = FinalizeResult(operationName, op.SchemaName, execution, tenantKey,
				outcome: succeeded ? MapOutcome(currentPlan.Outcome) : null);
			if (converged) {
				result.ODataChange = BuildCreateODataChange(op, operationName, changingPlan);
			}
			return result;
		} catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			// Deterministic option-building failures (localization/guardrail validation) are not network
			// faults and are never retried — surface them exactly as before.
			return BuildDeterministicFailureResult(operationName, op.SchemaName, ex, tenantKey);
		}
	}

	/// <summary>The convergence target of a create-lookup/create-entity: a lookup always extends BaseLookup.</summary>
	private static SchemaConvergenceTarget BuildConvergenceTarget(SchemaSyncOperation op, SchemaSyncArgs args,
		string parentSchemaName, bool extendParent, bool isLookup) {
		IReadOnlyList<CreateEntitySchemaColumnArgs> requestedColumns =
			op.Columns as IReadOnlyList<CreateEntitySchemaColumnArgs> ?? op.Columns?.ToList() ?? [];
		return isLookup
			? new SchemaConvergenceTarget(args.EnvironmentName, args.PackageName, op.SchemaName, "BaseLookup", true,
				extendParent, requestedColumns, null)
			: new SchemaConvergenceTarget(args.EnvironmentName, args.PackageName, op.SchemaName, parentSchemaName,
				false, extendParent, requestedColumns, op.IsDBView);
	}

	/// <summary>The first plan of this call that creates or reconciles the schema; kept once found.</summary>
	private static SchemaConvergencePlan? FirstChangingPlan(SchemaConvergencePlan? found, SchemaConvergencePlan plan) =>
		found ?? (plan.Outcome is SchemaConvergenceOutcome.Create or SchemaConvergenceOutcome.Reconcile ? plan : null);

	/// <summary>Whether an attempt loop ended on a durable collision rather than a fault.</summary>
	private static bool IsCollision(OperationExecution execution) =>
		execution.ExitCode == CollisionExitCode && execution.CaughtException is null;

	/// <summary>
	/// The deterministic checks of a create-lookup/create-entity before any server call: a replacement must keep the
	/// parent's name, the title localizations must be valid, and a lookup's columns must not shadow BaseLookup's.
	/// Throws on a violation; returns the validated title localizations.
	/// </summary>
	private static IReadOnlyDictionary<string, string> ValidateCreateRequest(SchemaSyncOperation op,
		string parentSchemaName, bool extendParent, bool isLookup, string context) {
		if (extendParent && !string.IsNullOrWhiteSpace(parentSchemaName)
			&& !string.Equals(op.SchemaName, parentSchemaName, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(CreateEntitySchemaOptions.ReplacementNameMismatchMessage);
		}
		IReadOnlyDictionary<string, string> titleLocalizations = EntitySchemaLocalizationContract.RequireTitleLocalizations(
			op.TitleLocalizations,
			op.LegacyTitle,
			context);
		if (isLookup) {
			ModelingGuardrails.EnsureLookupColumnsDoNotShadowInheritedBaseLookupColumns(op.Columns);
		}
		return titleLocalizations;
	}

	/// <summary>The Lookups registration step of a create-lookup, retried on its own scope.</summary>
	private OperationExecution EnsureLookupRegistration(SchemaSyncOperation op, SchemaSyncArgs args,
		IReadOnlyDictionary<string, string> titleLocalizations, string context, RetryBudget retryBudget) =>
		RunAttempts(() => {
			ILookupRegistrationService registrationService =
				commandResolver.Resolve<ILookupRegistrationService>(new EnvironmentOptions { Environment = args.EnvironmentName });
			registrationService.EnsureLookupRegistration(
				args.PackageName,
				op.SchemaName,
				EntitySchemaLocalizationContract.GetDefaultTitle(titleLocalizations, context));
			return 0;
		}, retryBudget);

	/// <summary>
	/// Builds the failure result for a deterministic (non-transient, never-retried) exception on an operation
	/// path. Single home for the security-sensitive surfacing contract shared by every such catch block: the
	/// message goes through <see cref="SensitiveErrorTextRedactor"/> and the preserved log messages are flushed
	/// through <see cref="McpPassthroughRedaction"/>, so the two cannot drift apart per call site.
	/// </summary>
	private SchemaSyncOperationResult BuildDeterministicFailureResult(
		string operationName, string schemaName, Exception ex, string tenantKey) =>
		new() {
			Type = operationName,
			SchemaName = schemaName,
			Success = false,
			Error = SensitiveErrorTextRedactor.Redact(ex.Message),
			Messages = [.. McpPassthroughRedaction.SanitizeAndRedact([.. logger.FlushAndSnapshotMessages(clearMessages: true)], tenantKey)]
		};

	// Builds the structured collision result shared by the pre-emptive collision gate and the retry
	// re-classify path: success:false, outcome:collision, the user-friendly error, and collision-info naming
	// the owning package (none when only columns collide). Keeps both paths on one contract shape.
	private SchemaSyncOperationResult BuildCollisionResult(
		string operationName, string schemaName, SchemaConvergencePlan plan, string tenantKey) {
		// Defense in depth: the classifier composes plan.Error from schema/package identifiers only, so there is
		// nothing sensitive to strip today — but every other error surfaced from this tool goes through the
		// redactor, and keeping this path on the same contract means a future classifier message that starts
		// interpolating a URI/path/connection detail cannot leak by omission.
		string? error = plan.Error is null ? null : SensitiveErrorTextRedactor.Redact(plan.Error);
		return new SchemaSyncOperationResult {
			Type = operationName,
			SchemaName = schemaName,
			Success = false,
			Outcome = CollisionOutcome,
			Error = error,
			Messages = [.. McpPassthroughRedaction.SanitizeAndRedact([.. logger.FlushAndSnapshotMessages(clearMessages: true)], tenantKey)],
			CollisionInfo = plan.CollisionPackageName is null
				? null
				: new SchemaSyncCollisionInfo(plan.CollisionPackageName, error ?? string.Empty)
		};
	}

	/// <summary>
	/// Applies the mutation implied by a non-collision convergence plan: create the absent schema (columns
	/// applied inline), add only the missing columns to an existing schema via <see cref="UpdateEntitySchemaCommand"/>'s
	/// add-column operation (never recreating — <see cref="CreateEntitySchemaCommand"/> is create-only), or
	/// perform no mutation when the schema is already satisfied. Returns the underlying command exit code.
	/// </summary>
	private int ApplyConvergencePlan(
		SchemaConvergencePlan plan, SchemaSyncOperation op, SchemaSyncArgs args,
		string parentSchemaName, bool extendParent, string operationName,
		IReadOnlyDictionary<string, string> titleLocalizations) {
		switch (plan.Outcome) {
			case SchemaConvergenceOutcome.Create:
				CreateEntitySchemaOptions createOptions = CreateEntitySchemaTool.CreateOptions(
					new CreateLookupArgs(
						args.PackageName, op.SchemaName,
						new Dictionary<string, string>(titleLocalizations, StringComparer.OrdinalIgnoreCase), args.EnvironmentName,
						op.Columns),
					parentSchemaName, extendParent,
					isVirtual: string.Equals(operationName, CreateEntityOperationName, StringComparison.Ordinal)
						&& op.IsVirtual,
					isDBView: string.Equals(operationName, CreateEntityOperationName, StringComparison.Ordinal)
						? op.IsDBView : null);
				CreateEntitySchemaCommand createCommand = commandResolver.Resolve<CreateEntitySchemaCommand>(createOptions);
				return createCommand.Execute(createOptions);
			case SchemaConvergenceOutcome.Reconcile:
				// Apply the full reconcile delta in a single UpdateEntitySchemaCommand batch: the missing
				// columns as additive add operations plus the redirects of inherited lookups the request overrides.
				// CreateEntitySchemaCommand is never invoked here — it is create-only.
				List<UpdateEntitySchemaOperationArgs> reconcileOperations = [
					.. plan.ColumnsToAdd.Select(CoerceColumnToAddOperation),
					.. plan.ColumnsToModify
				];
				if (reconcileOperations.Count == 0) {
					return 0;
				}
				UpdateEntitySchemaOptions updateOptions = new() {
					Environment = args.EnvironmentName,
					Package = args.PackageName,
					SchemaName = op.SchemaName,
					Operations = UpdateEntitySchemaTool.SerializeOperations(reconcileOperations, op.SchemaName)
				};
				UpdateEntitySchemaCommand updateCommand = commandResolver.Resolve<UpdateEntitySchemaCommand>(updateOptions);
				return updateCommand.Execute(updateOptions);
			default:
				// AlreadySatisfied: the requested shape is already present, so no mutation is issued.
				return 0;
		}
	}

	private static string MapOutcome(SchemaConvergenceOutcome outcome) {
		return outcome switch {
			SchemaConvergenceOutcome.Create => CreatedOutcome,
			SchemaConvergenceOutcome.Reconcile => ReconciledOutcome,
			SchemaConvergenceOutcome.AlreadySatisfied => AlreadySatisfiedOutcome,
			_ => CollisionOutcome
		};
	}

	private SchemaSyncOperationResult ExecuteUpdateEntity(SchemaSyncOperation op, SchemaSyncArgs args, string tenantKey, RetryBudget retryBudget) {
		try {
			IReadOnlyList<UpdateEntitySchemaOperationArgs> requestedOperations = ResolveUpdateOperations(op);
			if (requestedOperations.Count == 0) {
				return new SchemaSyncOperationResult {
					Type = UpdateEntityOperationName,
					SchemaName = op.SchemaName,
					Success = false,
					Error = BuildMissingUpdateOperationsError()
				};
			}

			// Run the FULL convergent operation (read-columns → reconcile → apply-delta) inside the
			// transient-network-retry wrapper (ENG-93374). On a retry the columns are RE-READ: a
			// transient/lost-response flap on the add/modify may have applied server-side, so the re-read
			// recomputes an empty delta and the op converges IN-CALL to already-satisfied instead of failing on
			// a spurious duplicate-add. The happy path issues a single column read (attempt 1),
			// and a second one of the package only to tell File from Binary; re-reading is side-effect-free.
			// FR-04/FR-05/FR-06: add-if-absent, modify-if-different, remove→ensure-absent, and drop an
			// already-satisfied add. Columns not named in the request are never touched (no delete-unlisted full
			// reconcile — AC-07/OQ-02). Emit only the resulting delta.
			string? updateOutcome = null;
			List<ColumnTypeCollision> collisions = [];
			bool changedODataModel = false;
			IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo>? columnsBeforeChange = null;
			OperationExecution execution = RunAttempts(() => {
				IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> existingColumns =
					convergenceService.ReadColumns(args.EnvironmentName, op.SchemaName);
				columnsBeforeChange ??= existingColumns;
				collisions.Clear();
				IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> comparableColumns =
					FileColumnTypes.WithStoredTypes(existingColumns,
						requestedOperations.Where(operation => IsAddAction(operation.Action))
							.Select(operation => (operation.ResolveColumnName(), operation.ResolveType())),
						() => convergenceService.ReadPackageColumns(args.EnvironmentName, args.PackageName, op.SchemaName));
				IReadOnlyList<UpdateEntitySchemaOperationArgs> delta =
					ReconcileUpdateOperations(requestedOperations, comparableColumns, collisions);
				if (collisions.Count > 0) {
					// A durable per-column collision: an add names a present column of a different type
					// (ENG-93807 review). Like the schema-level collision, this is not a transient fault, so
					// return the message-less sentinel to fail fast without burning the retry budget; the
					// structured result is rebuilt after the loop from the captured collisions. The list is
					// cleared per attempt so a retry re-read that no longer collides is not judged by a stale
					// classification.
					return CollisionExitCode;
				}
				if (delta.Count == 0) {
					// Every requested operation is already satisfied (columns present and identical, or a remove of
					// an already-absent column). On replay this is a success, not a failure, and issues no
					// duplicate mutation (residual hole b) — no update command is executed.
					updateOutcome = AlreadySatisfiedOutcome;
					return 0;
				}
				updateOutcome = ReconciledOutcome;
				// Kept across attempts like the create path: a retry that finds the delta applied still changed OData.
				changedODataModel |= delta.Any(SchemaSyncODataExpectations.ChangesContract);
				UpdateEntitySchemaOptions options = new() {
					Environment = args.EnvironmentName,
					Package = args.PackageName,
					SchemaName = op.SchemaName,
					Operations = UpdateEntitySchemaTool.SerializeOperations(delta, op.SchemaName)
				};
				return commandResolver.Resolve<UpdateEntitySchemaCommand>(options).Execute(options);
			}, retryBudget);
			if (execution.ExitCode == CollisionExitCode && execution.CaughtException is null) {
				return BuildColumnCollisionResult(op.SchemaName, collisions, tenantKey);
			}
			bool converged = execution.ExitCode == 0 && execution.CaughtException is null;
			SchemaSyncOperationResult result = FinalizeResult(UpdateEntityOperationName, op.SchemaName, execution,
				tenantKey, outcome: converged ? updateOutcome : null);
			if (converged) {
				result.ODataChange = BuildUpdateODataChange(op.SchemaName, requestedOperations, changedODataModel,
					columnsBeforeChange);
			}
			return result;
		} catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			return BuildDeterministicFailureResult(UpdateEntityOperationName, op.SchemaName, ex, tenantKey);
		}
	}

	/// <summary>
	/// The OData change of an update-entity that converged, derived from the REQUESTED operations so that a replay
	/// whose delta is empty still checks the same columns. A column's own type comes from the server's columns as
	/// read before the change (a renamed lookup keeps its <c>&lt;Name&gt;Id</c> form).
	/// </summary>
	private static SchemaSyncODataChange BuildUpdateODataChange(string schemaName,
		IReadOnlyList<UpdateEntitySchemaOperationArgs> requestedOperations, bool changedModel,
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo>? columnsBeforeChange) {
		string? ExistingType(UpdateEntitySchemaOperationArgs operation) {
			if (columnsBeforeChange is null) {
				return null;
			}
			foreach (string? name in new[] { operation.ResolveColumnName(), operation.NewName }) {
				if (!string.IsNullOrWhiteSpace(name)
					&& columnsBeforeChange.TryGetValue(name.Trim(), out EntitySchemaPropertyColumnInfo? existing)) {
					return existing.Type;
				}
			}
			return null;
		}
		return new SchemaSyncODataChange(schemaName, changedModel, [
			.. requestedOperations
				.Select(operation => SchemaSyncODataExpectations.ToColumnStep(operation, ExistingType(operation)))
				.OfType<SchemaSyncODataColumnStep>()
		]);
	}

	/// <summary>
	/// Builds the structured result for one or more per-column type collisions: <c>success:false</c>,
	/// <c>outcome:collision</c>, and an error naming every colliding column with its existing and requested
	/// type plus the explicit-<c>modify</c> remedy. No <c>collision-info</c> is emitted — that block names the
	/// owning package of a colliding SCHEMA and does not apply to a column collision.
	/// </summary>
	private SchemaSyncOperationResult BuildColumnCollisionResult(
		string schemaName, IReadOnlyList<ColumnTypeCollision> collisions, string tenantKey) {
		string error = SensitiveErrorTextRedactor.Redact(
			$"Column collision on schema '{schemaName}': {ColumnTypeCollision.Describe(collisions)}. "
			+ "An 'add' never changes an existing column's type — send an explicit 'modify' action to converge "
			+ "the type, or use a different column name.");
		return new SchemaSyncOperationResult {
			Type = UpdateEntityOperationName,
			SchemaName = schemaName,
			Success = false,
			Outcome = CollisionOutcome,
			Error = error,
			Messages = [.. McpPassthroughRedaction.SanitizeAndRedact([.. logger.FlushAndSnapshotMessages(clearMessages: true)], tenantKey)]
		};
	}

	/// <summary>
	/// Computes the per-column delta for an <c>update-entity</c> operation against the current server column
	/// state (<paramref name="existingColumns"/>). A <c>remove</c> is issued only when the target column is
	/// present (an already-absent remove is a satisfied "ensure absent" no-op); an <c>add</c>/<c>modify</c> of
	/// an absent column is kept so the column is materialized or forwarded; an <c>add</c> of a present column
	/// is dropped when its type already matches (idempotent replay) and reported as a COLUMN COLLISION (via
	/// <paramref name="collisions"/>) when the type differs — an add is never rewritten into a type-changing
	/// <c>modify</c>, so a different pre-existing column that happens to own the name is surfaced instead of
	/// being silently mutated (ENG-93807 review). Changing a present column's type therefore requires an
	/// explicit <c>modify</c> action, including in the <c>columns</c> add-batch round-trip (FR-04). A
	/// <c>create-entity</c> or <c>create-lookup</c> follows the same rule
	/// (<see cref="SchemaConvergenceOutcome.Collision"/>). The add/columns shape reconciles by
	/// TYPE only: a present column with a matching type is
	/// treated as satisfied, so any non-type attribute change (required, reference-schema, flags, caption)
	/// must be sent as an explicit <c>modify</c> op, which is forwarded unconditionally (the column read does
	/// not expose every attribute — e.g. indexed/cloneable/caption localizations — so a modify cannot be
	/// proven a no-op; a re-run to the same value is a backend no-op, never a failure). Type equivalence is
	/// resolved by <see cref="EntitySchemaDesignerSupport.AreColumnTypesEquivalent"/> (ordinal-normalized), so
	/// a divergent read-back vocabulary does not force a spurious mutation on replay. Columns not named in
	/// <paramref name="requestedOperations"/> are never touched — there is no delete-unlisted reconcile (AC-07).
	/// Operations are reconciled in order against a column view that ADVANCES with each classified operation,
	/// not against the pre-batch snapshot, so an ordered <c>remove X</c> + <c>add X</c> pair recreates the
	/// column (the re-add sees it absent) instead of having the re-add dropped as already-satisfied — and a
	/// remove-then-re-add at a different type is a legitimate recreate, not a collision.
	/// </summary>
	private static IReadOnlyList<UpdateEntitySchemaOperationArgs> ReconcileUpdateOperations(
		IReadOnlyList<UpdateEntitySchemaOperationArgs> requestedOperations,
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> existingColumns,
		List<ColumnTypeCollision> collisions) {
		// Project the server read into a mutable per-column view and advance it as each operation is
		// classified, so an operation is reconciled against the state its predecessors in the SAME batch
		// leave behind rather than against the pre-batch snapshot. Without this, an ordered
		// `remove X` + `add X` pair (the sanctioned way to change a column's shape in one call) classifies
		// the re-add against the still-present snapshot column and DROPS it as already-satisfied, so the
		// column is removed and never restored. It also makes `remove X` + `add X` with a different type a
		// legitimate recreate instead of a collision.
		Dictionary<string, string?> columnTypes = new(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, EntitySchemaPropertyColumnInfo> column in existingColumns) {
			columnTypes[column.Key] = column.Value.Type;
		}
		List<UpdateEntitySchemaOperationArgs> delta = [];
		foreach (UpdateEntitySchemaOperationArgs operation in requestedOperations) {
			UpdateEntitySchemaOperationArgs? reconciled = ReconcileUpdateOperation(operation, columnTypes, collisions);
			if (reconciled is not null) {
				delta.Add(reconciled);
			}
		}
		return delta;
	}

	/// <summary>
	/// Reconciles a single requested column operation against the current server column state, returning the
	/// operation to issue or <see langword="null"/> when it is already satisfied (and must be dropped) or when
	/// it collided — a collision is appended to <paramref name="collisions"/> and aborts the whole operation
	/// after every requested column has been classified, so one response names every colliding column rather
	/// than only the first. Extracted from <see cref="ReconcileUpdateOperations"/> so the per-column decision
	/// tree reads as one unit.
	/// </summary>
	private static UpdateEntitySchemaOperationArgs? ReconcileUpdateOperation(
		UpdateEntitySchemaOperationArgs operation,
		Dictionary<string, string?> columnTypes,
		List<ColumnTypeCollision> collisions) {
		string? columnName = operation.ResolveColumnName()?.Trim();
		if (string.IsNullOrWhiteSpace(columnName)) {
			// Forward unchanged so the downstream serializer surfaces the missing-column-name error as before.
			return operation;
		}
		bool isModify = IsModifyAction(operation.Action);
		if (!IsAddAction(operation.Action) && !isModify && !IsRemoveAction(operation.Action)) {
			// Unsupported action verb (e.g. 'rename', a typo, or a missing action) — never converge or
			// rewrite it. Forward it unchanged so UpdateEntitySchemaCommand's own validator rejects it with
			// "Action must be one of: add, modify, remove.", instead of silently dropping it (present, same
			// type) or coercing it to a modify (present, different type) and bypassing that validation. The
			// tracked column state is left untouched: what such an operation does is for the validator to
			// decide, so no successor may be reconciled against a guess about its effect.
			return operation;
		}
		bool present = columnTypes.TryGetValue(columnName, out string? existingType);
		if (IsRemoveAction(operation.Action)) {
			// Present → issue the remove; absent → "ensure absent" is already satisfied, issue nothing.
			if (!present) {
				return null;
			}
			columnTypes.Remove(columnName);
			return operation;
		}
		if (!present) {
			// Absent column: materialize it (add) or forward the requested modify unchanged.
			columnTypes[columnName] = operation.ResolveType();
			return operation;
		}
		if (!EntitySchemaDesignerSupport.AreColumnTypesEquivalent(operation.ResolveType(), existingType)) {
			// Present but different type: an explicit modify is forwarded as-is (the caller asked to converge
			// the type). An add — explicit, or the implicit add-batch coerced from a `columns` payload — is a
			// COLUMN COLLISION and is reported as such, never auto-rewritten to a type-changing modify: a
			// genuine replay of the caller's own add carries the SAME type and is dropped below as satisfied,
			// so this branch fires only when a DIFFERENT, pre-existing column already owns the name. Silently
			// mutating that column's type would reinterpret "add a new column" as "change the existing one" —
			// the per-column analogue of the masked schema collision this feature exists to close. An
			// incompatible modify is still surfaced by the backend command as a modify-conflict error
			// (success:false), NOT a collision.
			if (!isModify) {
				collisions.Add(new ColumnTypeCollision(columnName, existingType, operation.ResolveType()));
				return null;
			}
			columnTypes[columnName] = operation.ResolveType();
			return operation;
		}
		if (isModify && !string.IsNullOrWhiteSpace(operation.ResolveType())) {
			// An equivalent type can still be written as another one: Date on a real Date column is saved as DateTime.
			columnTypes[columnName] = operation.ResolveType();
		}
		// Present, matching type: the add/columns shape reconciles by TYPE only, so a caller changing a
		// non-type attribute (required/reference/flags/caption) must use an explicit modify — forward that
		// unconditionally (a re-run to the same value is a backend no-op, never a failure). A present add entry
		// with a matching type has its type-only contract satisfied, so it is dropped (idempotent replay).
		return isModify ? operation : null;
	}

	private static bool IsAddAction(string? action) =>
		string.Equals(action, AddAction, StringComparison.OrdinalIgnoreCase);

	private static bool IsRemoveAction(string? action) =>
		string.Equals(action, RemoveAction, StringComparison.OrdinalIgnoreCase);

	private static bool IsModifyAction(string? action) =>
		string.Equals(action, ModifyAction, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Resolves the column mutation operations for an <c>update-entity</c> operation. Prefers the explicit
	/// <c>update-operations</c> array; when it is absent, coerces a read/create-shape <c>columns</c> payload
	/// (no <c>action</c> verbs) into an implicit add-batch so the natural read-modify-write workflow round-trips
	/// without manual field translation (ENG-90313, Option A).
	/// </summary>
	private static IReadOnlyList<UpdateEntitySchemaOperationArgs> ResolveUpdateOperations(SchemaSyncOperation op) {
		if (op.UpdateOperations?.Any() == true) {
			return op.UpdateOperations.ToList();
		}
		if (op.Columns?.Any() == true) {
			return op.Columns.Select(CoerceColumnToAddOperation).ToList();
		}
		return [];
	}

	/// <summary>
	/// Maps a read/create-shape column onto an <c>add</c> column-mutation operation. Read-shape aliases
	/// (<c>data-value-type</c>, <c>reference-schema</c>, <c>is-required</c>) are resolved to their canonical
	/// names, and the read-shape scalar <c>caption</c> is promoted to <c>title-localizations</c> so a column
	/// read verbatim from <c>get-app-info</c> (which reports its caption as a scalar) round-trips into an add
	/// without manual field translation (ENG-90313).
	/// </summary>
	private static UpdateEntitySchemaOperationArgs CoerceColumnToAddOperation(CreateEntitySchemaColumnArgs column) {
		return new UpdateEntitySchemaOperationArgs(
			Action: "add",
			ColumnName: column.ResolveName() ?? string.Empty,
			Type: column.ResolveType(),
			TitleLocalizations: ResolveAddBatchTitleLocalizations(column),
			ReferenceSchemaName: column.ResolveReferenceSchemaName(),
			IsRequired: column.ResolveRequired(),
			DefaultValue: column.DefaultValue,
			DefaultValueSource: column.DefaultValueSource,
			Cloneable: column.Cloneable,
			Masked: column.Masked) {
			LegacyTitle = column.LegacyTitle,
			LegacyCaption = column.LegacyCaption,
			DefaultValueConfig = column.DefaultValueConfig
		};
	}

	/// <summary>
	/// Resolves the title localizations for a coerced add operation. Prefers the explicit
	/// <c>title-localizations</c> map; when it is absent but the read-shape scalar <c>caption</c> is present,
	/// promotes that caption to an <c>en-US</c> localization so the <c>get-app-info</c> read shape round-trips
	/// without manual translation (ENG-90313).
	/// </summary>
	private static Dictionary<string, string>? ResolveAddBatchTitleLocalizations(CreateEntitySchemaColumnArgs column) {
		if (column.TitleLocalizations?.Count > 0) {
			return column.TitleLocalizations;
		}
		if (!string.IsNullOrWhiteSpace(column.LegacyCaption)) {
			return new Dictionary<string, string> { ["en-US"] = column.LegacyCaption.Trim() };
		}
		return column.TitleLocalizations;
	}

	private static string BuildMissingUpdateOperationsError() {
		return "sync-schemas update-entity requires either an 'update-operations' array "
			+ "(each item: 'action' = add|modify|remove, 'column-name' [alias 'name'], 'type' [alias 'data-value-type'], "
			+ "'reference-schema-name' [alias 'reference-schema'], 'required' [alias 'is-required'], plus optional flags) "
			+ "or a 'columns' array (read/create shape: 'name', 'type' [alias 'data-value-type'], "
			+ "'title-localizations' [the read-shape scalar 'caption' is also accepted], "
			+ "'required' [alias 'is-required'], 'reference-schema-name' [alias 'reference-schema']) "
			+ "which is treated as an implicit add-batch. "
			+ "A column read from get-app-info ('name', 'type'/'data-value-type', "
			+ "'reference-schema-name'/'reference-schema', 'caption', 'required') can be sent back directly — "
			+ "add an 'action' for modify/remove.";
	}

	private SchemaSyncOperationResult ExecuteSeedData(SchemaSyncOperation op, SchemaSyncArgs args, string tenantKey, RetryBudget retryBudget) {
		try {
			string rowsJson = JsonSerializer.Serialize(op.SeedRows);
			CreateDataBindingDbOptions options = new() {
				Environment = args.EnvironmentName,
				PackageName = args.PackageName,
				SchemaName = op.SchemaName,
				RowsJson = rowsJson
			};
			// Seeding is a non-idempotent write: do NOT auto-retry it. A committed-but-lost response
			// would otherwise be re-inserted silently. A transient seed failure fails fast into the
			// resume-plan (a standalone seed-data op) for a deliberate operator/agent resubmit.
			CreateDataBindingDbCommand? command = null;
			OperationExecution execution = RunAttempts(() => {
				command = commandResolver.Resolve<CreateDataBindingDbCommand>(options);
				return command.Execute(options);
			}, retryBudget, retryable: false);
			SchemaSyncOperationResult result = FinalizeResult(SeedDataOperationName, op.SchemaName, execution, tenantKey);
			result.Rows = SchemaSyncSeededRow.From(command?.Outcome, op.SeedRows?.Count() ?? 0);
			return result;
		} catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			SchemaSyncOperationResult result =
				BuildDeterministicFailureResult(SeedDataOperationName, op.SchemaName, ex, tenantKey);
			result.Rows = SchemaSyncSeededRow.From(null, op.SeedRows?.Count() ?? 0);
			return result;
		}
	}

	// Runs a single command attempt, retrying up to MaxAttempts when the failure is a transient network
	// fault AND the operation is safe to re-run. Because the executor commands swallow their own exceptions
	// into an exit code + a logged error message, classification checks BOTH the caught exception (when one
	// still surfaces) and the last error message (pre-redaction). Only the final attempt's messages are
	// kept — earlier attempts contribute an info-level retry note instead of duplicating their error output.
	// retryable is false for non-idempotent writes (seed-data): re-running a committed-but-lost insert would
	// silently double-apply rows, so those fail fast into the resume-plan for a deliberate resubmit instead.
	private OperationExecution RunAttempts(Func<int> attempt, RetryBudget retryBudget, bool retryable = true) {
		var retryNotes = new List<LogMessage>();
		int attempts = 0;
		while (true) {
			attempts++;
			logger.ClearMessages();
			int exitCode = 1;
			Exception? caught = null;
			// A capture of this attempt's own, so the result reports what the site answered to this operation
			// and never to an earlier one in the batch.
			SiteResponse? siteResponse;
			using (SiteResponseCapture.Scope attemptSiteResponse = SiteResponseCapture.Begin()) {
				try {
					exitCode = attempt();
				} catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
					caught = ex;
				}
				siteResponse = attemptSiteResponse.Last;
			}
			IReadOnlyList<LogMessage> rawMessages = logger.FlushAndSnapshotMessages(clearMessages: true);
			bool failed = caught is not null || exitCode != 0;
			if (!failed) {
				siteResponse = null;
			}
			bool transient = retryable && failed && (caught is not null
				? TransientNetworkFailureClassifier.IsTransient(caught)
				: TransientNetworkFailureClassifier.IsTransientErrorMessage(TryGetLastErrorMessage(rawMessages)));
			if (transient && attempts < MaxAttempts) {
				// Clamp defensively so raising MaxAttempts without extending RetryBackoffs reuses the last
				// backoff rather than throwing IndexOutOfRangeException inside the per-tenant lock.
				TimeSpan backoff = RetryBackoffs[Math.Min(attempts - 1, RetryBackoffs.Length - 1)];
				// Stop retrying once the batch-level backoff budget is spent so cumulative in-lock sleep
				// stays bounded regardless of batch size / flap intensity.
				if (!retryBudget.TryConsume(backoff)) {
					retryNotes.Add(new InfoMessage(
						$"sync-schemas: transient network failure on attempt {attempts}/{MaxAttempts}; batch retry budget exhausted, failing fast."));
					var exhausted = new List<LogMessage>(retryNotes);
					exhausted.AddRange(rawMessages);
					return new OperationExecution(exitCode, caught, exhausted, attempts, siteResponse);
				}
				retryNotes.Add(new InfoMessage(
					$"sync-schemas: transient network failure on attempt {attempts}/{MaxAttempts}; retrying in {backoff.TotalSeconds:0.#}s."));
				_retryDelay.Wait(backoff);
				continue;
			}
			var combined = new List<LogMessage>(retryNotes);
			combined.AddRange(rawMessages);
			return new OperationExecution(exitCode, caught, combined, attempts, siteResponse);
		}
	}

	// Builds the final operation result from a (possibly retried) execution (success, transient-exhausted, or
	// a non-transient failure). Convergence surfaces durable collisions pre-emptively (before any mutation),
	// so this path never re-probes for a collision. The additive convergence <paramref name="outcome"/>
	// (created/reconciled/…) is stamped only on a genuinely successful, post-registration execution.
	private SchemaSyncOperationResult FinalizeResult(
		string operationName, string schemaName, OperationExecution execution, string tenantKey,
		string? outcome = null) {
		IReadOnlyList<LogMessage> messages = [.. McpPassthroughRedaction.SanitizeAndRedact([.. execution.Messages], tenantKey)];
		int? attempts = execution.Attempts > 1 ? execution.Attempts : null;
		if (execution.CaughtException is not null) {
			return new SchemaSyncOperationResult {
				Type = operationName,
				SchemaName = schemaName,
				Success = false,
				Status = FailedStatus,
				Error = SensitiveErrorTextRedactor.Redact(execution.CaughtException.Message),
				SiteResponse = execution.SiteResponse,
				Diagnostic = UnprovenSiteRefusal(execution.SiteResponse),
				Messages = messages,
				Attempts = attempts
			};
		}
		bool success = execution.ExitCode == 0;
		return new SchemaSyncOperationResult {
			Type = operationName,
			SchemaName = schemaName,
			Success = success,
			Status = success ? "completed" : FailedStatus,
			Outcome = success ? outcome : null,
			Messages = messages,
			Error = BuildOperationError(operationName, execution.ExitCode, messages),
			SiteResponse = success ? null : execution.SiteResponse,
			Diagnostic = success ? null : UnprovenSiteRefusal(execution.SiteResponse),
			Attempts = attempts
		};
	}

	// An operation sends several writes (create, save, DDL, publish, registration, seed rows) and may be retried,
	// so a refusal never proves it applied nothing: the diagnostic beside its site response says unknown.
	private static DataWriteDiagnostic? UnprovenSiteRefusal(SiteResponse? siteResponse) =>
		siteResponse is null ? null : DataWriteDiagnostic.ForSiteRefusal(null, false);

	private static string? TryGetLastErrorMessage(IReadOnlyList<LogMessage> messages) =>
		messages
			.LastOrDefault(message => message.LogDecoratorType == LogDecoratorType.Error)
			?.Value
			?.ToString()
			?.Trim();

	// Builds the observable result row for an inline seed skipped because its create converged to
	// `already-satisfied` (the verbatim-replay signal). Success (nothing failed), but carries an explicit note
	// so a genuine "seed a pre-existing schema" intent is routed to a standalone seed-data op rather than being
	// silently dropped. See the skip rationale at the seed step in ExecuteBatch.
	private static SchemaSyncOperationResult BuildSkippedInlineSeedResult(SchemaSyncOperation op) =>
		new() {
			Type = SeedDataOperationName,
			SchemaName = op.SchemaName,
			Success = true,
			// Status is defaulted to "completed" by Classify (Success:true); left unset here to avoid a
			// duplicated string literal.
			Outcome = AlreadySatisfiedOutcome,
			Messages = [new InfoMessage(
				"sync-schemas: schema already existed (already-satisfied); inline seed-rows were SKIPPED to stay "
				+ "replay-safe (rows with neither a Name nor an Id are inserted again). To seed an existing schema, submit a "
				+ "standalone seed-data operation, which reconciles rows by key — the response's resume-plan "
				+ "already carries it, ready to resubmit if the rows are not yet on the server.")]
		};

	// Synthesizes the seed-only resume operation for the case where a create succeeded but its inline
	// seeding failed — resubmitting the original create op would collide with the schema just created.
	private static SchemaSyncOperation BuildSeedResumeOperation(SchemaSyncOperation op) =>
		new(SeedDataOperationName, op.SchemaName, SeedRows: op.SeedRows);

	// Assembles the resume plan for a mid-batch abort: the failed operation followed by every operation
	// that never ran, all echoed in re-submittable input shape. A fully-successful batch still gets a plan
	// when it deliberately skipped an inline seed (see BuildDeferredSeedResumePlan); otherwise null.
	private static SchemaSyncResumePlan? BuildResumePlan(
		IReadOnlyList<SchemaSyncOperation> operations, BatchExecutionState state) {
		if (state.AbortedAtIndex < 0 || state.FailedResumeOperation is null) {
			return BuildDeferredSeedResumePlan(state);
		}
		SchemaSyncOperationResult? failedResult = state.Results.LastOrDefault(r => !r.Success);
		var notRunIndexes = new List<int>();
		var resumeOperations = new List<SchemaSyncOperation>();
		if (state.FailedOperationIsResubmittableVerbatim) {
			resumeOperations.Add(state.FailedResumeOperation);
		}
		for (int index = state.AbortedAtIndex + 1; index < operations.Count; index++) {
			notRunIndexes.Add(index);
			resumeOperations.Add(operations[index]);
		}
		// Earlier operations in this batch may have skipped their inline seed (already-satisfied create) —
		// carry those standalone seed-data ops along so an abort does not drop the deferred seeding.
		resumeOperations.AddRange(state.DeferredSeedOperations.Select(deferred => deferred.Operation));
		// An empty `operations` is a legitimate plan and is still EMITTED (PR #1354 review). This happens on a
		// shape rejection of the last (or only) operation with no deferred seeds - the common single-operation
		// LLM call. Suppressing the whole plan there made `resume-plan` absent on an abort, which contradicts
		// the served contract and drops the structured `failed-operation` summary (operation-index / type /
		// schema-name / error) consumers key off. The shape-rejection instruction below already tells the
		// caller to correct the field names and resubmit the operation itself, so an empty `operations` array
		// advertises no recovery path that does not exist - it says "nothing here is resubmittable AS SENT".
		return new SchemaSyncResumePlan {
			Instruction = state.FailedOperationIsResubmittableVerbatim
				? "Batch aborted before completing. Resubmit ONLY the operations in resume-plan.operations "
					+ "(the failed operation, the not-run operations, and any deferred seed-data operations) as a new "
					+ "sync-schemas call; do NOT resubmit the operations already marked completed."
				: "Batch aborted before completing. The failed operation was rejected for its FIELD SHAPE and is "
					+ "deliberately NOT included in resume-plan.operations — correct the field names reported in its "
					+ "error, then resubmit it together with the operations listed here (the not-run operations and any "
					+ "deferred seed-data operations); do NOT resubmit the operations already marked completed.",
			FailedOperation = new SchemaSyncResumeFailure(
				state.AbortedAtIndex,
				failedResult?.Type ?? state.FailedResumeOperation.Type,
				state.FailedResumeOperation.SchemaName,
				failedResult?.Error),
			NotRunOperationIndexes = notRunIndexes,
			Operations = resumeOperations
		};
	}

	/// <summary>
	/// Builds the success-path resume plan for inline seed steps that were deliberately skipped because their
	/// create converged to <c>already-satisfied</c>. Nothing failed, so <c>failed-operation</c> stays null —
	/// the plan is a pure recovery affordance: the `already-satisfied` outcome cannot distinguish "the schema
	/// and its rows already existed" from "attempt 1 of THIS call created it but lost its response", and in the
	/// latter case the rows were never seeded. Offering the equivalent standalone seed-data op (which
	/// reconciles by key) keeps a success-keyed consumer from silently losing those writes, without changing
	/// the replay-safe skip semantics. Returns null when no seed step was skipped.
	/// </summary>
	private static SchemaSyncResumePlan? BuildDeferredSeedResumePlan(BatchExecutionState state) {
		if (state.DeferredSeedOperations.Count == 0) {
			return null;
		}
		return new SchemaSyncResumePlan {
			Instruction = "Batch completed, but the inline seed-rows of the operations listed in "
				+ "resume-plan.not-run-operation-indexes were SKIPPED to stay replay-safe (their create converged to "
				+ "'already-satisfied'). If those rows are not yet present on the server — e.g. the create landed on an "
				+ "earlier retry attempt of this same call and lost its response — resubmit resume-plan.operations "
				+ "(standalone seed-data operations, which reconcile rows by key) as a new sync-schemas call. "
				+ "Do NOT resubmit the create operations; they are already satisfied.",
			NotRunOperationIndexes = [.. state.DeferredSeedOperations.Select(deferred => deferred.Index)],
			Operations = [.. state.DeferredSeedOperations.Select(deferred => deferred.Operation)]
		};
	}

	/// <summary>
	/// Mutable bookkeeping for a single <c>sync-schemas</c> batch run: the per-operation results, the
	/// stop-on-first-failure abort point with its re-submittable operation, and the inline seed steps that were
	/// deliberately skipped and therefore surfaced as deferred seed-data operations in the resume plan.
	/// Not thread-safe by design — one instance per call, used only while the call holds the per-tenant lock.
	/// </summary>
	private sealed class BatchExecutionState {

		public List<SchemaSyncOperationResult> Results { get; } = [];

		public int AbortedAtIndex { get; private set; } = -1;

		public SchemaSyncOperation? FailedResumeOperation { get; private set; }

		/// <summary>
		/// Whether the failed operation may be resubmitted BYTE-FOR-BYTE. False when it was rejected for its
		/// field shape (an unbindable key, or a missing schema-name): echoing such an operation back under a
		/// "resubmit these" instruction would tell the caller to replay the very payload just rejected.
		/// </summary>
		public bool FailedOperationIsResubmittableVerbatim { get; private set; } = true;

		public List<(int Index, SchemaSyncOperation Operation)> DeferredSeedOperations { get; } = [];

		/// <summary>What the successful operations name for the OData check, in batch order.</summary>
		public SchemaSyncODataBatch OData { get; } = new();

		/// <summary>
		/// Records the stop-on-first-failure abort point and the operation shape to resubmit for it.
		/// </summary>
		public void Abort(int index, SchemaSyncOperation resumeOperation, bool resubmittableVerbatim = true) {
			AbortedAtIndex = index;
			FailedResumeOperation = resumeOperation;
			FailedOperationIsResubmittableVerbatim = resubmittableVerbatim;
		}
	}

	private static string GetReportedOperationType(SchemaSyncOperation op) {
		if (!string.IsNullOrWhiteSpace(op.Type)) {
			return op.Type;
		}
		if (op.ExtensionData?.TryGetValue("operation", out JsonElement legacyOperation) == true &&
			legacyOperation.ValueKind == JsonValueKind.String) {
			return legacyOperation.GetString() ?? string.Empty;
		}
		return string.Empty;
	}

	private static string BuildUnknownOperationError(SchemaSyncOperation op, int operationIndex) {
		if (string.IsNullOrWhiteSpace(op.Type)) {
			if (op.ExtensionData?.TryGetValue("operation", out JsonElement legacyOperation) == true &&
				legacyOperation.ValueKind == JsonValueKind.String) {
				string legacyOperationName = legacyOperation.GetString() ?? string.Empty;
				return $"sync-schemas operations[{operationIndex}] uses unsupported request field 'operation'. Send 'type': '{legacyOperationName}' instead.";
			}
			return $"sync-schemas operations[{operationIndex}] is missing required field 'type'.";
		}

		string supportedTypes = string.Join(", ", CreateLookupOperationName, CreateEntityOperationName, UpdateEntityOperationName, SeedDataOperationName);
		return $"sync-schemas operations[{operationIndex}].type '{op.Type}' is invalid. Supported values: {supportedTypes}.";
	}

	private static string? BuildOperationError(string operationName, int exitCode, IReadOnlyList<LogMessage> messages) {
		if (exitCode == 0) {
			return null;
		}

		string fallback = $"{operationName} failed with exit code {exitCode}";
		string? detailedError = TryGetLastErrorMessage(messages);

		if (string.IsNullOrWhiteSpace(detailedError)) {
			return fallback;
		}

		return $"{fallback}: {detailedError}";
	}

	/// <summary>
	/// Mutable per-call budget bounding the TOTAL retry backoff a single sync-schemas call may spend
	/// across all of its operations. Not thread-safe by design — one instance is created per call and
	/// used only while the call holds the per-tenant lock.
	/// </summary>
	private sealed class RetryBudget(TimeSpan total) {
		private TimeSpan _remaining = total;

		/// <summary>
		/// Attempts to consume the given backoff from the remaining budget. Returns <see langword="true"/>
		/// and decrements when it fits; returns <see langword="false"/> (leaving the budget unchanged) when
		/// it would overspend, signalling the caller to stop retrying.
		/// </summary>
		public bool TryConsume(TimeSpan amount) {
			if (amount > _remaining) {
				return false;
			}
			_remaining -= amount;
			return true;
		}
	}

	/// <summary>
	/// Outcome of a (possibly retried) single command execution: the resolved exit code, the caught
	/// recoverable exception (if the command threw rather than returning a code), the messages to surface
	/// (final attempt's output plus any retry notes), and the number of attempts made.
	/// </summary>
	private readonly record struct OperationExecution(
		int ExitCode,
		Exception? CaughtException,
		IReadOnlyList<LogMessage> Messages,
		int Attempts,
		SiteResponse? SiteResponse = null) {

		/// <summary>
		/// Combines a follow-up execution (e.g. lookup registration after a successful create) into this
		/// one: the follow-up's outcome wins, messages concatenate, and the attempt count is the larger of
		/// the two so the surfaced count reflects the worst retry burst.
		/// </summary>
		public OperationExecution Append(OperationExecution next) {
			var messages = new List<LogMessage>(Messages);
			messages.AddRange(next.Messages);
			return new OperationExecution(next.ExitCode, next.CaughtException, messages, Math.Max(Attempts, next.Attempts),
				next.SiteResponse);
		}
	}
}

/// <summary>
/// Top-level arguments for the <c>sync-schemas</c> MCP tool.
/// </summary>
public sealed record SchemaSyncArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the Creatio environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("operations")]
	[property: Description("Ordered list of schema operations to execute")]
	[property: Required]
	IEnumerable<SchemaSyncOperation> Operations
) {
	/// <summary>
	/// Overflow bag for top-level fields that did not bind. Without it a camelCase
	/// <c>environmentName</c>/<c>packageName</c> is dropped by System.Text.Json and the batch runs against a
	/// null environment instead of telling the caller to rename the field.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }

	/// <summary>
	/// Runs the batch again on purpose although the same batch already ran in the last 24 hours. Without it, the same
	/// batch answers the stored result of that run and applies nothing (GH-2118).
	/// </summary>
	[JsonPropertyName("run-again")]
	[Description("true to apply the same batch again on purpose; by default a batch that already ran in the last 24 hours answers its stored result ('earlier-run') and applies nothing")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? RunAgain { get; init; }
}

/// <summary>
/// A single schema operation within a <c>sync-schemas</c> batch.
/// </summary>
public sealed record SchemaSyncOperation(
	[property: JsonPropertyName("type")]
	[property: Description("Operation type: create-lookup, create-entity, update-entity, or seed-data")]
	[property: Required]
	string Type,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Target entity schema name. " +
		"For create-entity and create-lookup operations, must use the active SchemaNamePrefix as prefix " +
		"(e.g. 'UsrAlpha' when prefix is 'Usr', 'MyPrefixAlpha' when prefix is 'MyPrefix'). " +
		"When `schema-name-prefix` is empty, use plain PascalCase with no prefix. " +
		"Read the prefix from the `schema-name-prefix` field returned by `get-app-info`, " +
		"or call `get-schema-name-prefix` if you have not called `get-app-info` yet.")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("title-localizations")]
	[property: Description("Schema title/caption localizations for create operations. Must include en-US. Each culture must exist in the environment's Languages section; an absent culture fails before saving.")]
	Dictionary<string, string>? TitleLocalizations = null,

	[property: JsonPropertyName("parent-schema-name")]
	[property: Description("Parent schema name for create-entity. Defaults to schema-name when extend-parent is true, or BaseEntity otherwise. An explicit replacement parent must match schema-name.")]
	string? ParentSchemaName = null,

	[property: JsonPropertyName("extend-parent")]
	[property: Description("Create or reconcile a same-name replacement in the target package (for create-entity). The parent defaults to schema-name.")]
	bool ExtendParent = false,

	[property: JsonPropertyName("columns")]
	[property: Description("Initial columns for create-lookup or create-entity operations. " +
		"Column codes must also use the active SchemaNamePrefix (e.g. 'UsrEmail' when prefix is 'Usr'). " +
		"When `schema-name-prefix` is empty, use plain column names with no prefix. " +
		"Use the same prefix value from `schema-name-prefix`.")]
	IEnumerable<CreateEntitySchemaColumnArgs>? Columns = null,

	[property: JsonPropertyName("update-operations")]
	[property: Description("Column mutation operations for update-entity")]
	IEnumerable<UpdateEntitySchemaOperationArgs>? UpdateOperations = null,

	[property: JsonPropertyName("seed-rows")]
	[property: Description("Rows to seed after creating the schema (create-lookup/create-entity), or the rows to insert for a standalone seed-data operation. Each object must have a 'values' key.")]
	IEnumerable<SchemaSyncSeedRow>? SeedRows = null
) {
	/// <summary>
	/// Gets whether a <c>create-entity</c> operation creates a virtual schema without a physical database table.
	/// </summary>
	[property: JsonPropertyName("is-virtual")]
	[property: Description("For create-entity only: create a virtual schema without a physical database table. Defaults to false. Virtual entities cannot include seed-rows.")]
	public bool IsVirtual { get; init; }

	/// <summary>Gets the optional DB-view kind for create-entity; an existing different kind is a collision.</summary>
	[JsonPropertyName("is-db-view")]
	[Description("For create-entity: map to a separately provisioned SQL view without generating a table. Omit to preserve metadata. Existing mismatched kinds are rejected; use set-entity-schema-properties to change them.")]
	public bool? IsDBView { get; init; }

	[property: JsonPropertyName("title")]
	[property: Description("Legacy scalar title, read as the en-US title when title-localizations has no en-US value. Prefer title-localizations.")]
	[property: McpArgumentAlias("title-localizations", McpArgumentAliasAttribute.Accepted,
		"Read as the en-US title when title-localizations has no en-US value; title-localizations wins.")]
	public string? LegacyTitle { get; init; }

	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// A seed row for the <c>sync-schemas</c> tool.
/// </summary>
public sealed record SchemaSyncSeedRow(
	[property: JsonPropertyName("values")]
	[property: Description("Column name-value pairs for the seed row")]
	[property: Required]
	Dictionary<string, JsonElement> Values,

	[property: JsonPropertyName("localizations")]
	[property: Description("Optional translations of the row's localizable columns, keyed by culture, then column, with "
		+ "text values, e.g. {\"uk-UA\":{\"Name\":\"Нове\"}}. Only active cultures and localizable columns are accepted.")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	Dictionary<string, Dictionary<string, string>>? Localizations = null
);

/// <summary>
/// Response from the <c>sync-schemas</c> MCP tool.
/// </summary>
public sealed class SchemaSyncResponse {

	[JsonPropertyName("success")]
	public bool Success { get; init; }

	[JsonPropertyName("results")]
	public IReadOnlyList<SchemaSyncOperationResult> Results { get; init; } = [];

	/// <summary>
	/// Recovery affordance emitted when the batch aborted before completing (enumerating the failed and
	/// not-run operations) and also on a fully-successful batch that deliberately skipped an inline seed step
	/// because its create converged to <c>already-satisfied</c> — in that case <c>failed-operation</c> is null
	/// and <c>operations</c> carries the equivalent standalone seed-data ops. Either way it provides a
	/// ready-to-resubmit <c>operations</c> array (ENG-93374/ENG-93807).
	/// </summary>
	[JsonPropertyName("resume-plan")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SchemaSyncResumePlan? ResumePlan { get; init; }

	[JsonPropertyName("dataforge")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ApplicationDataForgeResult? DataForge { get; init; }

	/// <summary>
	/// Whether OData already serves the entities and columns the batch changed (APD-20112). Absent when the batch
	/// changed nothing OData exposes and no earlier change is still unconfirmed.
	/// </summary>
	[JsonPropertyName("odata-model")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SchemaSyncODataModel? ODataModel { get; init; }

	/// <summary>
	/// Top-level warnings: one per entity whose OData model is not confirmed. <c>success</c> still describes the
	/// schema operations, which are saved and published.
	/// </summary>
	[JsonPropertyName("warnings")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? Warnings { get; init; }

	/// <summary>
	/// Set when the call answered at its response deadline while the batch goes on in clio: what is running and
	/// what to do. <c>success</c> is false and <c>results</c> is empty, because nothing is confirmed yet.
	/// </summary>
	[JsonPropertyName("in-progress")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? InProgress { get; init; }

	/// <summary>
	/// Set when this answer is the result of the same batch sent earlier, which no caller had received: the call did
	/// not apply the batch again (GH-2118). When the stored result left the OData model not confirmed, the call read
	/// OData once more and <c>odata-model</c> and <c>warnings</c> come from that read (APD-20112).
	/// </summary>
	[JsonPropertyName("earlier-run")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? EarlierRun { get; init; }

	/// <summary>
	/// Set when the same batch was started earlier and its run stopped without a result: which operations it applied is
	/// unknown, and this call applied nothing (GH-2118). <c>success</c> is false and <c>results</c> is empty.
	/// </summary>
	[JsonPropertyName("outcome-unknown")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? OutcomeUnknown { get; init; }
}

/// <summary>
/// Resume plan describing which operations completed, which failed, and which never ran when a
/// <c>sync-schemas</c> batch aborts mid-way, plus the operations to resubmit (ENG-93374).
/// </summary>
public sealed class SchemaSyncResumePlan {

	[JsonPropertyName("instruction")]
	public string Instruction { get; init; } = string.Empty;

	[JsonPropertyName("failed-operation")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SchemaSyncResumeFailure? FailedOperation { get; init; }

	[JsonPropertyName("not-run-operation-indexes")]
	public IReadOnlyList<int> NotRunOperationIndexes { get; init; } = [];

	[JsonPropertyName("operations")]
	public IReadOnlyList<SchemaSyncOperation> Operations { get; init; } = [];
}

/// <summary>
/// Summary of the operation that aborted a <c>sync-schemas</c> batch.
/// </summary>
public sealed record SchemaSyncResumeFailure(
	[property: JsonPropertyName("operation-index")] int OperationIndex,
	[property: JsonPropertyName("type")] string Type,
	[property: JsonPropertyName("schema-name")] string SchemaName,
	[property: JsonPropertyName("error")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string? Error
);

/// <summary>
/// Result of a single operation within a <c>sync-schemas</c> batch.
/// </summary>
public sealed class SchemaSyncOperationResult {

	/// <summary>What this operation names for the OData model check; never serialized.</summary>
	[JsonIgnore]
	internal SchemaSyncODataChange? ODataChange { get; set; }

	[JsonPropertyName("type")]
	public string Type { get; init; }

	[JsonPropertyName("schema-name")]
	public string SchemaName { get; init; }

	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>
	/// Convergence discriminator for the operation: <c>created</c>, <c>reconciled</c>,
	/// <c>already-satisfied</c>, or <c>collision</c>. Additive and omitted when null so the existing
	/// wire shape is preserved for callers that predate the convergent semantics.
	/// </summary>
	[JsonPropertyName("outcome")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Outcome { get; init; }

	/// <summary>
	/// Machine-readable status: <c>completed</c> or <c>failed</c>. Operations that never ran are not
	/// present in <c>results</c> — they are enumerated in <see cref="SchemaSyncResponse.ResumePlan"/> (ENG-93374).
	/// </summary>
	[JsonPropertyName("status")]
	public string Status { get; set; }

	/// <summary>
	/// Zero-based index of the originating operation in the request <c>operations</c> array (ENG-93374), or
	/// <c>-1</c> when the result is about the CALL rather than about an operation (a whole-call argument
	/// rejection, where no operation ran or was examined).
	/// </summary>
	[JsonPropertyName("operation-index")]
	public int OperationIndex { get; set; }

	/// <summary>
	/// Number of attempts made when the operation was retried for a transient network fault. Omitted when
	/// the operation succeeded on the first attempt (ENG-93374).
	/// </summary>
	[JsonPropertyName("attempts")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Attempts { get; init; }

	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Error { get; init; }

	/// <summary>What the site itself answered to this failed operation; see <see cref="Clio.Common.SiteResponse"/>.</summary>
	[JsonPropertyName("site-response")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[System.ComponentModel.Description("What the Creatio site itself answered to this failed operation: status, and its own message and code when the body carries them. Absent on success and when no HTTP response exists.")]
	public SiteResponse? SiteResponse { get; init; }

	/// <summary>Beside <see cref="SiteResponse"/>: the operation's side effect, always unknown.</summary>
	[JsonPropertyName("diagnostic")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[System.ComponentModel.Description("Present beside site-response. side-effect is always unknown here: an operation sends several writes and may be retried, so a refusal does not prove nothing was applied. Read back before re-running it.")]
	public DataWriteDiagnostic? Diagnostic { get; init; }

	[JsonPropertyName("messages")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<LogMessage>? Messages { get; init; }

	[JsonPropertyName("collision-info")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SchemaSyncCollisionInfo? CollisionInfo { get; init; }

	/// <summary>
	/// For a <c>seed-data</c> result whose seed ran: one entry per requested seed row, in request order, so a caller
	/// joins each row to its record id without parsing the <c>Created row:</c> messages, which stay as they were
	/// (APD-20579). Absent on every other operation, on a refused one, and on an inline seed that was skipped
	/// because its schema already existed (that seed did not run; see the resume plan).
	/// </summary>
	[JsonPropertyName("rows")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[System.ComponentModel.Description("Seed-data that ran: per seed row, in order: index, id (null if failed), outcome: created, skipped-existing (bound to the record with that Name or Id) or failed (not reported; may be on the site, read before resubmitting).")]
	public IReadOnlyList<SchemaSyncSeededRow>? Rows { get; set; }
}

/// <summary>
/// One requested seed row of a <c>seed-data</c> operation and what happened to it.
/// </summary>
/// <param name="Index">The row's zero-based position in the operation's <c>seed-rows</c>.</param>
/// <param name="Id">The id of the record the row created or was bound to; <see langword="null"/> when it failed.</param>
/// <param name="Outcome"><see cref="Created"/>, <see cref="SkippedExisting"/> or <see cref="Failed"/>.</param>
public sealed record SchemaSyncSeededRow(
	[property: JsonPropertyName("index")] int Index,
	// Always written, null included: the MCP serializer leaves out null values, and a caller joins by these keys.
	[property: JsonPropertyName("id"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Id,
	[property: JsonPropertyName("outcome")] string Outcome) {

	/// <summary>The row was inserted as a new record.</summary>
	public const string Created = "created";

	/// <summary>The row's Name or Id matched an existing record, which the row was bound to without writing it.</summary>
	public const string SkippedExisting = "skipped-existing";

	/// <summary>The operation failed and did not report this row: it may or may not be on the site.</summary>
	public const string Failed = "failed";

	/// <summary>
	/// The rows of a seed operation, from what the seed command reported. A requested row the command did not
	/// report is <see cref="Failed"/>, so every requested row has exactly one entry.
	/// </summary>
	/// <param name="outcome">What the seed command did; <see langword="null"/> when it never ran.</param>
	/// <param name="requestedRowCount">The number of rows the operation sent.</param>
	/// <returns>One entry per requested row, by index; <see langword="null"/> when the operation sent no rows.</returns>
	internal static IReadOnlyList<SchemaSyncSeededRow>? From(DataBindingDbOutcome? outcome, int requestedRowCount) {
		if (requestedRowCount <= 0) {
			return null;
		}
		SchemaSyncSeededRow?[] rows = new SchemaSyncSeededRow?[requestedRowCount];
		Place(rows, outcome?.RowsCreated, Created);
		Place(rows, outcome?.RowsSkipped, SkippedExisting);
		return [.. rows.Select((row, index) => row ?? new SchemaSyncSeededRow(index, null, Failed))];
	}

	private static void Place(SchemaSyncSeededRow?[] rows, IReadOnlyList<DataBindingCreatedRow>? reported,
		string outcome) {
		foreach (DataBindingCreatedRow row in reported ?? []) {
			if (row.Index is int index && index >= 0 && index < rows.Length) {
				rows[index] = new SchemaSyncSeededRow(index, row.Id, outcome);
			}
		}
	}
}

/// <summary>
/// Schema collision details included in a failed create operation when the schema already exists on the server.
/// </summary>
public sealed record SchemaSyncCollisionInfo(
	[property: JsonPropertyName("existing-package-name")] string ExistingPackageName,
	[property: JsonPropertyName("hint")] string Hint
);
