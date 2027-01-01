using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool for creating one or more Creatio records via OData v4 (HTTP POST) in a single call.
/// </summary>
[McpServerToolType]
public sealed class ODataCreateTool(
	IToolCommandResolver commandResolver,
	IOperationCorrelationIdProvider correlationIds,
	IODataFileContract fileContract,
	IODataWriteVerifier writeVerifier,
	IODataKeyTypeCache? keyTypes = null,
	TimeProvider? time = null) {

	//File I/O is behaviour, so it arrives through DI rather than being reached statically: that is what lets
	//a failure-path test substitute a file-contract fake instead of driving the production write plumbing.
	private readonly IODataFileContract _fileContract =
		fileContract ?? throw new ArgumentNullException(nameof(fileContract));

	private readonly IODataWriteVerifier _writeVerifier =
		writeVerifier ?? throw new ArgumentNullException(nameof(writeVerifier));

	//The process-wide key-type cache: one shared instance, registered in BindingsModule, so a batch reads $metadata
	//for the key type only on an entity's first batch in the process. A tool built without one reads it for every batch.
	private readonly IODataKeyTypeCache? _keyTypes = keyTypes;

	/// <summary>The key-type cache this tool was given, so a DI test can check it is the shared one.</summary>
	internal IODataKeyTypeCache? KeyTypes => _keyTypes;

	//The batch clock. A test passes its own to run a batch out of time without waiting five minutes.
	private readonly TimeProvider _time = time ?? TimeProvider.System;

	internal const string ToolName = "odata-create";

	/// <summary>
	/// Largest number of rows one call may carry. The byte limit on a file-backed payload bounds size, not
	/// cardinality: a 10 MB array of tiny objects is still over a million sequential POSTs from a single MCP
	/// call. A caller with more rows than this is told to chunk them.
	/// </summary>
	internal const int MaxRowCount = 1000;

	/// <summary>
	/// <see cref="MaxRowCount"/> as text. A const interpolated string cannot take an int hole, so the two are
	/// pinned to each other by a test rather than by the compiler.
	/// </summary>
	internal const string MaxRowCountText = "1000";

	/// <summary>
	/// The single wording of the row ceiling. Every agent-facing surface - the tool description, the argument
	/// descriptions and the curated contract - is built from THIS constant, so a caller cannot read the limit
	/// off one surface and be rejected by another.
	/// </summary>
	internal const string RowCountLimitDescription =
		"At most " + MaxRowCountText + " rows per call: a larger array is rejected before the environment is "
		+ "resolved and before any POST, so split the input into batches of at most " + MaxRowCountText + " rows.";

	/// <summary>Per-row request timeout, and the ceiling for the remaining-budget cap.</summary>
	internal const int RowRequestTimeoutMs = 30_000;

	/// <summary>
	/// Wall-clock ceiling for one batch. Rows are POSTed SEQUENTIALLY, so the row limit alone bounds nothing
	/// in time: with the default stop-on-error=false, 1000 rows that each hit the per-row timeout would keep
	/// one call running for more than eight hours - long after the MCP caller has disconnected. Once the
	/// budget is spent the remaining rows are reported as not attempted instead of being sent.
	/// </summary>
	internal const int MaxBatchDurationMs = 5 * 60 * 1000;

	/// <summary>
	/// Smallest remaining budget a row is still sent with. Below it the row is reported as NOT ATTEMPTED
	/// (known not inserted, safe to re-send) rather than posted with a near-zero timeout: a row sent with,
	/// say, a 1 ms timeout times out on the wire and lands in the "side effect unknown, do not retry blindly"
	/// bucket purely because the clock ran out, which costs the caller a manual reconciliation for nothing.
	/// </summary>
	internal const int MinRowBudgetMs = 1000;

	private const string CancelledMessage =
		"row was not attempted: the batch was cancelled.";

	private const string DeadlineMessage =
		"row was not attempted: the batch exceeded its "
		+ "wall-clock budget. Re-send the remaining rows as a smaller batch.";

	private const string ValidArgumentsHint =
		"Valid: entity, environment-name, rows, rows-file, stop-on-error, verify.";

	/// <summary>
	/// The camelCase / snake_case spellings an LLM emits for this tool's kebab-case fields. Without this map
	/// (and the overflow bag it reads) a request carrying inline <c>rows</c> plus <c>rows_file</c> bound only
	/// the inline rows, slipped past the mutual-exclusion check, and POSTed an ambiguous request.
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> ArgumentAliases =
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["environmentName"] = "environment-name",
			["environment_name"] = "environment-name",
			["rowsFile"] = "rows-file",
			["rows_file"] = "rows-file",
			["stopOnError"] = "stop-on-error",
			["stop_on_error"] = "stop-on-error"
		};

	/// <summary>
	/// Next step offered when a row's side effect cannot be verified. Kept in one place so every unknown path
	/// gives identical advice.
	/// </summary>
	private const string UnknownSideEffectGuidance =
		"Side effect UNKNOWN: Creatio may have written the record before failing (a post-insert entity event "
		+ "handler that throws is reported as a failed request). Do NOT retry blindly - it may duplicate the row. "
		+ "Read the entity back (odata-read, filtering on the values you sent) and re-send only if it is absent.";

	/// <summary>
	/// Next step offered when Creatio refused the row while binding the request body. The refusal happens
	/// before the controller runs, so the row is known NOT to be inserted.
	/// </summary>
	private const string RejectedBeforeWriteGuidance =
		"Not inserted: Creatio rejected the row before writing anything. Correct the row and re-send it.";

	/// <summary>
	/// The key column clio fills in for a row that has none, and the only EDM type it fills it for. Creatio sends a
	/// request again after a 401, a sign-in redirect or a 403 while the sign-in changed, without telling clio
	/// (creatio.client's session recovery). A row sent with its own key should not be created twice by such a second
	/// send: the site is expected to refuse it as a duplicate key (not yet measured on a stand). Almost every entity
	/// keys on a GUID <c>Id</c>, but some key on a number
	/// or a text, so the key is generated only when <c>$metadata</c> declares <c>Id</c> as <c>Edm.Guid</c>.
	/// </summary>
	internal const string KeyColumn = "Id";

	private const string GuidEdmType = "Edm.Guid";

	/// <summary>Timeout of the read that settles a row whose answer is unknown, by the Id clio sent with it.</summary>
	internal const int ReadBackTimeoutMs = 10_000;

	private const string KeyNotKeptWarning =
		"Creatio answered a created row with another Id than the one clio sent, so it does not keep a sent Id for this "
		+ "entity: the later rows of this batch were sent without one, a repeated send of a row is not refused, and "
		+ "no row of this batch carries sent-id.";

	/// <summary>Next step for a row the read-back found: it is created although its request was reported as failed.</summary>
	/// <param name="answer">What the request got: the site's status and message, or the transport failure.</param>
	private static string CreatedOnReadBackGuidance(string? answer) =>
		"Created: clio read the record back by the Id it sent for this row and found it, so do NOT re-send this row. "
		+ "The request itself did not succeed" + (string.IsNullOrWhiteSpace(answer) ? "" : $" (what it got: {answer})")
		+ ". A repeated send of the same request refused as a duplicate key, work after the insert that failed (such "
		+ "as an entity event handler), or a connection that failed after the insert ends this way.";

	/// <summary>
	/// What a failed request got, for the guidance of a row the read-back found: the site's status and own message
	/// when it answered, the transport failure when it did not. clio's own advice text is never quoted.
	/// </summary>
	private static string? DescribeFailedAnswer(ODataRowResult unknown) {
		if (unknown.SiteResponse is not { } site) {
			// No site answer clio kept: quote the transport failure, or nothing when an answer came but was not kept.
			return unknown.ResponseReceived ? null : unknown.Error;
		}
		string status = $"HTTP {site.Status}";
		return string.IsNullOrWhiteSpace(site.Message) ? status : $"{status}, \"{site.Message}\"";
	}

	/// <summary>Next step for a row whose answer is unknown and whose record clio did not get back by its sent Id.</summary>
	private static string UnknownWithSentIdGuidance(string sentId, bool readBack) =>
		"Side effect UNKNOWN: Creatio may have written the record before failing. clio sent this row with Id "
		+ sentId + " (sent-id) and "
		+ (readBack
			? "did not get the record back by that Id: it may not exist, the read may have failed, or a write still "
				+ "in progress may land later. "
			: "had no time left in the batch to read it back. ")
		+ "Read it back by that Id (odata-read) and also by the values you sent: whether Creatio keeps a sent Id is "
		+ "not yet measured on a stand. Re-send it only if neither read finds it, and only with \"Id\": \""
		+ sentId + "\" added, never without it. A re-send refused as a duplicate key means the record exists: do "
		+ "not re-send it again.";

	private const string RefusedWithoutProcessingGuidance =
		"Not inserted: Creatio refused the request without processing it. Fix what it refused - the request's "
		+ "method, size, URL length or media type - before re-sending the row.";

	/// <summary>
	/// <c>error.message</c> values Creatio answers when the OData body fails model binding: an unknown
	/// property, a malformed GUID, or any value for a binary (Edm.Stream) column. ASP.NET Web API on .NET
	/// Framework says "The request is invalid."; ASP.NET Core says "The input was not valid.". Both are
	/// produced before the controller action runs, so nothing is written
	/// (docs/knowledge/McpServer/odata-create-model-validation-rejection-is-a-confirmed-no-write.md).
	/// </summary>
	private static readonly HashSet<string> ModelValidationMessages = new(StringComparer.Ordinal) {
		"The request is invalid.",
		"The input was not valid."
	};

	/// <summary>
	/// EDM types of a binary column, used to name the column after a model-binding rejection. Creatio publishes
	/// file and image <c>Data</c> as Edm.Stream.
	/// </summary>
	private static readonly HashSet<string> BinaryEdmTypes = new(StringComparer.Ordinal) {
		"Edm.Stream",
		"Edm.Binary"
	};

	/// <summary>
	/// EDM types refused locally before the POST. Only Edm.Stream with a value is measured as a rejection;
	/// other cases are left to the server, whose rejection is a confirmed no-write.
	/// </summary>
	private static readonly HashSet<string> RefusedEdmTypes = new(StringComparer.Ordinal) {
		"Edm.Stream"
	};

	/// <summary>Failure text for a row that sets a binary column. Built from validated column names only.</summary>
	private static string DescribeBinaryColumns(IReadOnlyList<string> columns) =>
		(columns.Count == 1 ? $"Column '{columns[0]}' is" : $"Columns {string.Join(", ", columns.Select(column => $"'{column}'"))} are")
		+ " binary (file or image data). "
		+ "OData cannot write a binary column, so Creatio rejects the row and creates nothing. "
		+ "Create the row without these columns, or upload a file record with upload-file "
		+ "(and an image with upload-image).";

	/// <summary>Creates one or more Creatio records using OData v4.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Create one or more Creatio records via OData v4 (POST) in a single call. " +
		"Provide the entity set name and a 'rows' array of field/value objects; pass all rows for the same " +
		"entity in one call rather than one call per row. " + RowCountLimitDescription + " Each row is inserted " +
		"sequentially and reported independently — a failed row does not abort the rest unless 'stop-on-error' is set. " +
		"The batch stops when it exceeds its wall-clock budget; the first row that was not attempted is then " +
		"reported with record-created=false and the reason. " +
		"Returns a created/failed summary and a per-row result array with each created record's Id. " +
		"By default (verify=true) the created rows are then read back by Id (a few batched GETs within the same time budget) " +
		"and compared with what was sent: a row's 'diverged' lists each field Creatio stored with a different value " +
		"(field, sent, stored) - typically an entity rule that replaced it during the save; the row stays created and the " +
		"summary's 'diverged' counts such rows. A failed read-back never fails a row: verified=false with verification-note, " +
		"and the summary's 'unchecked' counts the created rows the read-back did not check - read it beside 'diverged', " +
		"which covers only the checked rows. " +
		"A value an asynchronous business process changes later is not seen. verify=false skips it and sends the rows as " +
		"written: no Id is added and no record is read back. " +
		"With verify, a row without an Id is sent with an Id clio generates when $metadata declares the entity's Id a GUID: " +
		"creatio.client sends a request again after a 401, a sign-in redirect or a 403 while the sign-in changed, " +
		"without telling clio, and such a " +
		"second send is then expected to be refused as a duplicate key (not yet measured on a stand) instead of " +
		"creating a second record. " +
		"Common synonyms of rows - payload, values, body or data (a single object is wrapped into one row) - are accepted and reported in warnings; sending one together with rows or rows-file is rejected as ambiguous. " +
		"A date-time value without a UTC designator or offset (e.g. '2024-01-01T04:00:00') fails its row before any " +
		"request - send '...Z' or '...+02:00' instead. " +
		"Binary columns (file or image Data) cannot be written through OData: Creatio rejects such a row and creates " +
		"nothing - use upload-file for a file attached to a record, or upload-image for an image. " +
		"CRITICAL for failed rows — read 'record-created' before reacting: true inserted, false definitely not " +
		"inserted (rejected locally or by Creatio before writing, safe to fix and re-send), null UNKNOWN. Null means Creatio failed the call " +
		"but may already have written the record, which happens when a post-insert entity event handler throws; " +
		"re-sending such a row DUPLICATES it. On null, read the entity back and re-send only if absent — the " +
		"row's 'retry-guidance' says so too, and the batch's 'unverified' count is how many rows are in that " +
		"state. A row sent with clio's Id whose result is unknown is read back by it: found makes it a created row " +
		"(success and record-created true; the failed answer is in site-response when the site answered, and in " +
		"retry-guidance); " +
		"otherwise it stays null and adds 'sent-id' - read it back by that Id and by the values sent, and re-send it " +
		"only if neither read finds it, only with that Id, never without. " +
		"A response this tool returns - success or failure - carries a correlation-id, which matches this call to clio's own log lines; " +
		"an exception that escapes the batch is answered by the MCP error envelope instead and carries none. " +
		"Call get-tool-contract for odata-create to see usage examples and discovery workflow hints.")]
	public ODataCreateBatchResponse Create(
		[Description("Parameters: entity, rows or rows-file, environment-name (required); stop-on-error (optional).")]
		[Required]
		ODataCreateArgs args,
		CancellationToken cancellationToken = default) {
		//Minted once and stamped on the single exit, so every response carries the correlation-id
		//core-rules promises - request-level refusals included.
		string correlationId = correlationIds.New();
		//A synonym of rows (payload, values, body, data) is folded into rows BEFORE anything else looks at the
		//arguments; an ambiguous combination is refused here, ahead of any file read or request.
		ODataWriteArgumentAliases.Resolution payloadAlias = ODataWriteArgumentAliases.Resolve(
			args.ExtensionData, "rows", ODataWriteArgumentAliases.CreateRowsAliases,
			args.Rows is not null, !string.IsNullOrWhiteSpace(args.RowsFile));
		if (payloadAlias.Warning is not null) {
			args = args with {
				Rows = WrapSingleObject(payloadAlias.Value.GetValueOrDefault()),
				ExtensionData = payloadAlias.Remaining
			};
		}
		ODataCreateBatchResponse result = payloadAlias.Error is not null
			? ODataCreateBatchResponse.RequestError(payloadAlias.Error)
			: CreateCore(args, cancellationToken);
		return result with {
			Warnings = payloadAlias.MergeWarnings(result.Error is not null, result.Warnings),
			CorrelationId = correlationId,
			Diagnostic = result.Error is null ? null : DataWriteDiagnostic.Create("insert", args.Entity, null, false, false, false, result.Error),
			Results = result.Results.Select(row => row with {
				Diagnostic = CreateRowDiagnostic(args.Entity, row)
			}).ToArray()
		};
	}

	/// <summary>
	/// Builds the diagnostic of one row. A row with <c>RecordCreated == false</c> is known not inserted, so an
	/// answered rejection reports side-effect <c>none</c>.
	/// </summary>
	private static DataWriteDiagnostic CreateRowDiagnostic(string entity, ODataRowResult row) {
		DataWriteDiagnostic diagnostic = DataWriteDiagnostic.Create("insert", entity, row.Index,
			row.ResponseReceived || row.RecordCreated != false, row.ResponseReceived, row.Success || row.RecordCreated == true,
			row.Error);
		if (row.RecordCreated != false) {
			return diagnostic;
		}
		return row.SiteResponse is { RefusedWithoutProcessing: true }
			? diagnostic.AsRefusedWithoutProcessing()
			: diagnostic.AsKnownNotApplied();
	}

	/// <summary>A single row object becomes a one-element array; anything else is left for the usual validation.</summary>
	private static JsonElement WrapSingleObject(JsonElement value) =>
		value.ValueKind == JsonValueKind.Object
			? JsonSerializer.SerializeToElement(new[] { value })
			: value;

	private ODataCreateBatchResponse CreateCore(ODataCreateArgs args, CancellationToken cancellationToken) {
		//Runs before the payload is resolved, before the environment is resolved and before any POST: an
		//unbound file-source key such as rows_file would otherwise be dropped silently and the inline rows
		//sent instead, which is the ambiguous request this rejects.
		string? argumentError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData,
			ArgumentAliases,
			".",
			ValidArgumentsHint);
		if (argumentError is not null) {
			return ODataCreateBatchResponse.RequestError(argumentError);
		}
		if (string.IsNullOrWhiteSpace(args.Entity)) {
			return ODataCreateBatchResponse.RequestError("entity is required.");
		}
		if (!ODataKeyFormatter.IsValidEntityName(args.Entity)) {
			return ODataCreateBatchResponse.RequestError(
				"entity must be a valid OData entity set name (letters, digits, underscore).");
		}
		ODataCreateBatchResponse payloadError = ResolveRequestedRows(args, out JsonElement rows);
		if (payloadError is not null) {
			return payloadError;
		}

		IApplicationClient client;
		IServiceUrlBuilder urlBuilder;
		try {
			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			// ONE resolution for both, for the reason ODataKeyedWrite.ResolveTarget states: every
			// resolution re-reads the settings, so an environment repointed between two of them would pair
			// this client's authenticated session with the other environment's url - and odata-create uses
			// the pair for a metadata read AND the POSTs that follow it.
			(client, urlBuilder) = commandResolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(options);
		} catch (Exception ex) {
			return ODataCreateBatchResponse.RequestError(SensitiveErrorTextRedactor.Redact(ex.Message));
		}

		// The metadata read is at most ONE per batch: the service-root CSDL is a multi-megabyte document.
		// It is read up front when a row carries a date-time-shaped literal, for the value guard, or when, with verify,
		// some row has no Id and the entity's key type is not remembered yet (nor did a read of it fail a few minutes ago); otherwise only after the first row Creatio
		// rejects in model binding, to name a binary column. It never validates field NAMES, so an unresolved metadata
		// endpoint must never fail the insert: no Id is then generated, the guard falls back to the literal's shape
		// alone, and a rejected row keeps the generic explanation. The batch clock starts after the up-front read, so
		// the read does not shorten the budget of the POSTs and the read-back after them.
		string entity = args.Entity.Trim();
		string collectionUrl = urlBuilder.Build(ODataKeyFormatter.CollectionPath(entity));
		bool entityAbsent = false;
		Lazy<IReadOnlyDictionary<string, string>> propertyTypes =
			new(() => ODataFieldValidation.TryGetPropertyTypes(client, urlBuilder, entity, out entityAbsent));
		if (rows.EnumerateArray().Any(ODataDateTimeGuard.HasZoneLessCandidate)) {
			_ = propertyTypes.Value;
		}
		// clio's own Id, and the reads that settle a row by it, come with verify: verify=false sends every row as written
		// and reads no record back, as odata-create did before it sent its own Id.
		bool verify = args.Verify != false;
		bool generateKeys = verify && rows.EnumerateArray().Any(NeedsKey)
			&& KeyIsGuid(collectionUrl, propertyTypes, () => entityAbsent);
		RowBatch batch = new(client, collectionUrl, id => urlBuilder.Build(ODataKeyFormatter.KeyPath(entity, id)),
			propertyTypes, _time) { GenerateKeys = generateKeys };
		List<ODataRowResult> results = PostRows(batch, rows, args.StopOnError, cancellationToken);
		return Summarize(batch, urlBuilder, entity, rows, results, verify, cancellationToken);
	}

	/// <summary>
	/// The batch's result from its rows' outcomes. The rows lose sent-id when the site does not keep a sent Id, and
	/// with <paramref name="verify"/> the created rows are read back and compared. The key note comes first in the
	/// warnings, the read-back's own after it.
	/// </summary>
	private ODataCreateBatchResponse Summarize(RowBatch batch, IServiceUrlBuilder urlBuilder, string entity,
		JsonElement rows, List<ODataRowResult> posted, bool verify, CancellationToken cancellationToken) {
		List<ODataRowResult> results = posted;
		List<string> warnings = [];
		if (batch.Warning is not null) {
			// The site does not keep a sent Id, so a re-send with an earlier row's sent-id would not be refused either.
			results = results.Select(row => row.SentId is null
				? row
				: row with { SentId = null, RetryGuidance = UnknownSideEffectGuidance }).ToList();
			warnings.Add(batch.Warning);
		}
		if (!verify) {
			return ODataCreateBatchResponse.From(results) with { Warnings = warnings.Count == 0 ? null : warnings };
		}
		//One budget for the POSTs and the read-back after them: the read-back must not stretch the batch past it.
		results = VerifyCreatedRows(batch.Client, urlBuilder, entity, rows, results, batch.PropertyTypes,
			batch.RemainingMs, cancellationToken);
		int divergedRows = results.Count(result => result.Diverged is not null);
		int uncheckedRows = results.Count(result => result.Verified == false);
		if (divergedRows > 0) {
			warnings.Add(ODataWriteVerification.BatchDivergenceWarning(divergedRows));
		}
		if (uncheckedRows > 0) {
			warnings.Add(ODataWriteVerification.BatchUncheckedWarning(uncheckedRows));
		}
		return ODataCreateBatchResponse.From(results) with {
			Diverged = divergedRows,
			Unchecked = uncheckedRows,
			Warnings = warnings.Count == 0 ? null : warnings
		};
	}

	/// <summary>
	/// Whether a row without a key may get clio's own: only when $metadata declares the entity's key a GUID, because a
	/// generated GUID for a number or a text key would make the row fail. The answer is remembered for the entity's
	/// collection in the process-wide cache, so only the first batch of an entity reads the CSDL for it. An unreadable
	/// $metadata leaves the key type unknown: nothing is generated, and the failure is remembered for a few minutes only
	/// (<see cref="ODataKeyTypeCache.UnreadableRetryAfter"/>), so a slow or refused $metadata does not hold every batch.
	/// A CSDL that was read but has no type for the entity is not remembered: publishing the schema adds it. A type map
	/// the date guard already loaded is used and remembered.
	/// </summary>
	/// <param name="collectionUrl">The entity's collection URL, the cache key.</param>
	/// <param name="propertyTypes">The batch's type map, read at most once.</param>
	/// <param name="entityAbsent">Whether the read found a CSDL without the entity; asked after the read.</param>
	private bool KeyIsGuid(string collectionUrl, Lazy<IReadOnlyDictionary<string, string>> propertyTypes,
		Func<bool> entityAbsent) {
		if (propertyTypes.IsValueCreated && propertyTypes.Value is { } loaded) {
			return RememberKeyType(collectionUrl, loaded);
		}
		if (_keyTypes?.IsGuidKey(collectionUrl) is bool remembered) {
			return remembered;
		}
		if (propertyTypes.Value is { } types) {
			return RememberKeyType(collectionUrl, types);
		}
		if (!entityAbsent()) {
			_keyTypes?.RememberUnreadable(collectionUrl);
		}
		return false;
	}

	/// <summary>Whether the type map declares the key a GUID, remembered for the entity's collection.</summary>
	private bool RememberKeyType(string collectionUrl, IReadOnlyDictionary<string, string> types) {
		bool isGuid = types.TryGetValue(KeyColumn, out string? keyType) && keyType == GuidEdmType;
		_keyTypes?.Remember(collectionUrl, isGuid);
		return isGuid;
	}

	/// <summary>What every row of one batch is sent with, and the batch's wall-clock budget.</summary>
	private sealed class RowBatch(IApplicationClient client, string url, Func<string, string> recordUrl,
		Lazy<IReadOnlyDictionary<string, string>> propertyTypes, TimeProvider time) {
		private readonly long _started = time.GetTimestamp();

		/// <summary>Environment-scoped client used for the POSTs and the read-backs.</summary>
		internal IApplicationClient Client { get; } = client;

		/// <summary>Collection endpoint every row is posted to.</summary>
		internal string Url { get; } = url;

		/// <summary>Builds the endpoint of one record from its key.</summary>
		internal Func<string, string> RecordUrl { get; } = recordUrl;

		/// <summary>Entity property types, read on first use; the value is null when the metadata is unavailable.</summary>
		internal Lazy<IReadOnlyDictionary<string, string>> PropertyTypes { get; } = propertyTypes;

		/// <summary>Whether a row without <see cref="KeyColumn"/> is sent with a new GUID key.</summary>
		internal bool GenerateKeys { get; set; }

		/// <summary>A note for the batch result, set when the site did not keep a key clio sent.</summary>
		internal string? Warning { get; set; }

		/// <summary>Milliseconds left of <see cref="MaxBatchDurationMs"/>.</summary>
		internal int RemainingMs() =>
			MaxBatchDurationMs - (int)Math.Min(time.GetElapsedTime(_started).TotalMilliseconds, MaxBatchDurationMs);
	}

	/// <summary>
	/// Reads the created rows back and adds each row's outcome. The rows are already created, so nothing here may
	/// turn a created row into a failed one.
	/// </summary>
	/// <param name="client">Environment-scoped client the POSTs used.</param>
	/// <param name="urlBuilder">URL builder of the same environment snapshot.</param>
	/// <param name="entity">The OData entity set name.</param>
	/// <param name="rows">The sent rows, indexed like the results.</param>
	/// <param name="results">Per-row outcomes of the POSTs.</param>
	/// <param name="propertyTypes">
	/// The batch's entity type map. Used as is when the batch already loaded it; otherwise loaded only when a stored
	/// value matches the sent one in a form only its type can confirm, and only while the budget still covers the
	/// metadata read.
	/// </param>
	/// <param name="remainingBudgetMs">Milliseconds left of the batch budget.</param>
	/// <param name="cancellationToken">Caller token; once cancelled, no further chunk is read back.</param>
	private List<ODataRowResult> VerifyCreatedRows(IApplicationClient client, IServiceUrlBuilder urlBuilder,
		string entity, JsonElement rows, List<ODataRowResult> results,
		Lazy<IReadOnlyDictionary<string, string>> propertyTypes, Func<int> remainingBudgetMs,
		CancellationToken cancellationToken) {
		JsonElement[] sentRows = rows.EnumerateArray().ToArray();
		List<ODataSentRecord> created = results
			.Where(result => result.Success && !string.IsNullOrWhiteSpace(result.Id))
			.Select(result => new ODataSentRecord(result.Id.Trim(), sentRows[result.Index]))
			.ToList();
		// The verifier never throws: a failed read-back comes back as an unverified outcome per row.
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = created.Count == 0
			? new Dictionary<string, ODataWriteVerification>()
			: _writeVerifier.VerifyRecords(client, urlBuilder, entity, created,
				propertyTypes.IsValueCreated ? propertyTypes.Value : null, remainingBudgetMs, cancellationToken,
				() => remainingBudgetMs() >= ODataFieldValidation.OptionalMetadataTimeoutMs + ODataWriteVerifier.MinReadBudgetMs
					? propertyTypes.Value
					: null);
		return results.Select(result => {
			if (!result.Success) {
				return result;
			}
			ODataWriteVerification verification =
				!string.IsNullOrWhiteSpace(result.Id) && outcomes.TryGetValue(result.Id.Trim(), out ODataWriteVerification found)
					? found
					: ODataWriteVerification.Unverified(
						"Creatio did not return the created record's Id, so the row could not be read back.");
			return result with {
				Verified = verification.Verified,
				Diverged = verification.DivergedOrNull,
				VerificationNote = verification.Note
			};
		}).ToList();
	}

	/// <summary>
	/// POSTs each row in turn and returns the per-row outcomes, stopping early on cancellation, on the batch
	/// deadline, or on the first failure when <paramref name="stopOnError"/> is set.
	/// </summary>
	/// <param name="batch">What the rows are sent with, and the batch clock.</param>
	/// <param name="rows">Validated non-empty JSON array of row objects.</param>
	/// <param name="stopOnError">Whether the first failed row aborts the rest.</param>
	/// <param name="cancellationToken">Caller token; the MCP host cancels it when it disconnects.</param>
	/// <returns>Outcomes for every ATTEMPTED row, plus the first unattempted row when the batch stopped early.</returns>
	private static List<ODataRowResult> PostRows(
		RowBatch batch,
		JsonElement rows,
		bool stopOnError,
		CancellationToken cancellationToken) {
		List<ODataRowResult> results = [];
		int index = 0;
		//The bound the batch actually PROMISES is the wall-clock budget: it is deterministic and depends on
		//nothing outside this process. The cancellation token is honoured too, but is deliberately NOT
		//advertised as a guarantee - measured end to end, a cancelled MCP call does not reach the running
		//tool (see docs/knowledge/McpServer/mcp-cancellation-does-not-reach-tools.md), so promising that
		//later rows stop on cancellation would be promising something a caller cannot rely on.
		//Both are checked BETWEEN rows, so a row that is already in flight completes and is reported -
		//abandoning it mid-POST would leave its side effect unknown for no gain.
		foreach (JsonElement row in rows.EnumerateArray()) {
			int remainingMs = batch.RemainingMs();
			string abortReason = DescribeAbort(cancellationToken, remainingMs);
			if (abortReason is not null) {
				// Not attempted, so not-inserted is KNOWN - the same shape as a locally rejected row.
				results.Add(new ODataRowResult {
					Index = index,
					Success = false,
					RecordCreated = false,
					Error = abortReason
				});
				break;
			}
			// Cap the per-row timeout to what is left of the batch budget, so the LAST row cannot overshoot
			// the deadline by a further full timeout.
			ODataRowResult result = CreateRow(batch, row, index, Math.Min(RowRequestTimeoutMs, remainingMs));
			results.Add(result);
			if (!result.Success && stopOnError) {
				break;
			}
			index++;
		}
		return results;
	}

	/// <summary>
	/// Reason to stop before the next row, or <see langword="null"/> to keep going. The budget check uses
	/// <see cref="MinRowBudgetMs"/> as its floor, not zero, so the last row is never issued with a timeout it
	/// cannot possibly meet.
	/// </summary>
	/// <param name="cancellationToken">Caller token.</param>
	/// <param name="remainingMs">Milliseconds left of the batch budget.</param>
	private static string DescribeAbort(CancellationToken cancellationToken, int remainingMs) {
		if (cancellationToken.IsCancellationRequested) {
			return CancelledMessage;
		}
		return remainingMs < MinRowBudgetMs ? DeadlineMessage : null;
	}

	/// <summary>
	/// Resolves the batch payload from the mutually exclusive <c>rows</c> / <c>rows-file</c> pair. Returns
	/// <see langword="null"/> when <paramref name="rows"/> holds a valid non-empty array, otherwise the
	/// request-level failure to hand straight back to the caller.
	/// </summary>
	private ODataCreateBatchResponse ResolveRequestedRows(ODataCreateArgs args, out JsonElement rows) {
		rows = default;
		bool hasRowsFile = !string.IsNullOrWhiteSpace(args.RowsFile);
		if (args.Rows is not null && hasRowsFile) {
			return ODataCreateBatchResponse.RequestError("Provide either rows or rows-file, not both.");
		}
		JsonElement? fileRows = null;
		if (args.Rows is null && hasRowsFile) {
			if (!_fileContract.TryReadJson(args.RowsFile, "rows-file", out string rowsJson, out string fileError)) {
				return ODataCreateBatchResponse.RequestError(fileError);
			}
			try {
				// JsonDocument rents from ArrayPool<byte>; without disposing, the buffers are only returned on a
				// finalizer cycle. Clone() detaches the element from the document, so disposing here is correct.
				using JsonDocument document = JsonDocument.Parse(rowsJson);
				fileRows = document.RootElement.Clone();
			} catch (JsonException ex) {
				return ODataCreateBatchResponse.RequestError($"rows-file must contain valid JSON: {ex.Message}");
			}
		}
		JsonElement? requestedRows = args.Rows ?? fileRows;
		if (requestedRows is not { ValueKind: JsonValueKind.Array } parsedRows || parsedRows.GetArrayLength() == 0) {
			return ODataCreateBatchResponse.RequestError(
				"rows is required and must be a non-empty array of field/value objects.");
		}
		// The byte limit bounds SIZE, not CARDINALITY: a 10 MB array still holds well over a million tiny
		// objects, and every one of them becomes its own sequential POST plus a retained result. Inline rows
		// are bounded in practice by the MCP context; rows-file is exactly the path that is not, so the count
		// is rejected HERE - before the environment is resolved and before any request leaves clio.
		int rowCount = parsedRows.GetArrayLength();
		if (rowCount > MaxRowCount) {
			return ODataCreateBatchResponse.RequestError(
				$"rows contains {rowCount} entries, which exceeds the {MaxRowCount}-row limit for one call. "
				+ "Split the input into chunks of at most " + MaxRowCount + " rows and submit them separately.");
		}
		rows = parsedRows;
		return null;
	}

	/// <summary>
	/// Sends one row and settles an unknown answer by the key clio sent with it: a record with that key can only come
	/// from this row's sends, so finding it proves the row was created.
	/// </summary>
	private static ODataRowResult CreateRow(RowBatch batch, JsonElement row, int index, int requestTimeoutMs) {
		string? sentId = batch.GenerateKeys && NeedsKey(row) ? Guid.NewGuid().ToString("D") : null;
		ODataRowResult result = SendRow(batch, row, sentId, index, requestTimeoutMs, out bool posted);
		if (sentId is null || !posted) {
			return result;
		}
		if (result.Success) {
			StopKeysUnlessKept(batch, result.Id, sentId);
			// An empty answer to a created row names no Id. The one clio sent is reported only when the record read
			// back by it exists, because a site that does not keep a sent Id would make it the wrong one.
			return result.Id is null && batch.RemainingMs() >= MinRowBudgetMs
				&& RecordExists(batch, sentId, Math.Min(ReadBackTimeoutMs, batch.RemainingMs()))
				? result with { Id = sentId }
				: result;
		}
		return result.RecordCreated is null ? SettleBySentId(batch, result, sentId) : result;
	}

	/// <summary>
	/// A created row echoes its record. When that record's Id is another GUID than the one clio sent, the site does not
	/// keep a sent Id for this entity, so it cannot refuse a repeated send either: the later rows go without one.
	/// </summary>
	private static void StopKeysUnlessKept(RowBatch batch, string? echoedId, string sentId) {
		if (Guid.TryParse(echoedId, out Guid echoed) && echoed != Guid.Parse(sentId)) {
			batch.GenerateKeys = false;
			batch.Warning = KeyNotKeptWarning;
		}
	}

	/// <summary>
	/// Reads the record with <paramref name="sentId"/> back. Found: the row is created, whatever the answer said.
	/// Otherwise the row stays unknown and carries the Id, so a re-send with it should not create the record twice. An Id
	/// the caller chose is never read back: it may have existed before this call.
	/// </summary>
	private static ODataRowResult SettleBySentId(RowBatch batch, ODataRowResult unknown, string sentId) {
		int remainingMs = batch.RemainingMs();
		bool readBack = remainingMs >= MinRowBudgetMs;
		if (readBack && RecordExists(batch, sentId, Math.Min(ReadBackTimeoutMs, remainingMs))) {
			// Inserted, so success: the site's answer stays in site-response, and the guidance says why it failed.
			return unknown with {
				Success = true,
				RecordCreated = true,
				Id = sentId,
				Error = null,
				RetryGuidance = CreatedOnReadBackGuidance(DescribeFailedAnswer(unknown))
			};
		}
		return unknown with { SentId = sentId, RetryGuidance = UnknownWithSentIdGuidance(sentId, readBack) };
	}

	/// <summary>
	/// Whether the record with <paramref name="id"/> was read back. Only an answer that is that record counts; any
	/// other answer or failure means it was not read, which never proves the row was not created.
	/// </summary>
	private static bool RecordExists(RowBatch batch, string id, int timeoutMs) {
		try {
			string body = batch.Client.ExecuteGetRequest($"{batch.RecordUrl(id)}?$select={KeyColumn}", timeoutMs, 1, 0);
			if (string.IsNullOrWhiteSpace(body)) {
				return false;
			}
			using JsonDocument document = JsonDocument.Parse(body);
			return document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty(KeyColumn, out JsonElement key)
				&& key.ValueKind == JsonValueKind.String
				&& Guid.TryParse(key.GetString(), out Guid found)
				&& found == Guid.Parse(id);
		} catch (Exception) {
			// A failed read settles nothing: the row keeps its unknown result and its sent Id.
			return false;
		}
	}

	/// <summary>
	/// Whether clio may add a key to the row: a non-empty object that does not name its key, in any case, even as
	/// null. Any other row is sent as the caller wrote it.
	/// </summary>
	private static bool NeedsKey(JsonElement row) =>
		row.ValueKind == JsonValueKind.Object
		&& row.EnumerateObject().Any()
		&& !row.EnumerateObject().Any(property => string.Equals(property.Name, KeyColumn, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// The row's JSON with <paramref name="key"/> as its last member, so a leading <c>@odata.type</c> stays first.
	/// The row is a non-empty object, whose raw text ends with its closing brace.
	/// </summary>
	private static string WithKey(JsonElement row, string key) =>
		row.GetRawText()[..^1] + ",\"" + KeyColumn + "\":\"" + key + "\"}";

	private static ODataRowResult SendRow(RowBatch batch, JsonElement row, string? sentId, int index, int requestTimeoutMs,
		out bool posted) {
		Lazy<IReadOnlyDictionary<string, string>> propertyTypes = batch.PropertyTypes;
		bool received = false;
		posted = false;
		try {
			if (row.ValueKind != JsonValueKind.Object || !row.EnumerateObject().MoveNext()) {
				return new ODataRowResult {
					Index = index,
					Success = false,
					// Rejected locally: no request left clio, so not-inserted is KNOWN, not assumed.
					RecordCreated = false,
					Error = "row must be a non-empty object of field/value pairs."
				};
			}
			// Only a type map that is already loaded is used before the POST: loading it here, for a batch that did
			// not need it up front, would put the multi-megabyte metadata read in front of every such batch.
			IReadOnlyDictionary<string, string> loadedTypes = propertyTypes.IsValueCreated ? propertyTypes.Value : null;
			string zoneLessDateTime = ODataDateTimeGuard.FindZoneLessDateTime(row, loadedTypes);
			if (zoneLessDateTime is not null) {
				return new ODataRowResult {
					Index = index,
					Success = false,
					// Rejected locally before any POST, so not-inserted is KNOWN for this row.
					RecordCreated = false,
					Error = zoneLessDateTime
				};
			}
			IReadOnlyList<string> binaryColumns = FindBinaryColumns(row, loadedTypes, RefusedEdmTypes);
			if (binaryColumns.Count > 0) {
				return new ODataRowResult {
					Index = index,
					Success = false,
					// Rejected locally before any POST, so not-inserted is KNOWN for this row.
					RecordCreated = false,
					Error = DescribeBinaryColumns(binaryColumns)
				};
			}
			// Declared a write: automatic re-authentication must never re-issue this POST, or a
			// false-positive expired-session classification of the OData echo creates the record
			// twice (GitHub #1313).
			string body = sentId is null ? row.GetRawText() : WithKey(row, sentId);
			// From here the request may leave clio, even when the call then throws.
			posted = true;
			SiteHttpResponse answer = SiteCall.NonReplayablePost(batch.Client, batch.Url, body, requestTimeoutMs);
			received = true;
			ODataRowResult result = WithSiteAnswer(ParseCreated(answer.Body, index) with { ResponseReceived = true },
				answer);
			// Model binding names no column, so the type map is the only way to tell a binary column from an
			// unknown property or a malformed value. The read is skipped when it does not fit in the batch
			// budget: the row keeps the generic explanation instead of overshooting the deadline.
			// A refusal without processing is about the request's method, size, URL or media type, never a column, so
			// it gets no column hint.
			if (result.RecordCreated == false && !answer.IsRefusedWithoutProcessing
				&& (propertyTypes.IsValueCreated || batch.RemainingMs() >= ODataFieldValidation.OptionalMetadataTimeoutMs)) {
				binaryColumns = FindBinaryColumns(row, propertyTypes.Value, BinaryEdmTypes);
				if (binaryColumns.Count > 0) {
					result = result with { Error = DescribeBinaryColumns(binaryColumns) };
				}
			}
			return result;
		} catch (Exception ex) {
			// The request may have reached Creatio and been applied before the failure surfaced here, so the
			// side effect is unknown - never report not-inserted from a transport-level failure.
			return new ODataRowResult {
				Index = index,
				Success = false,
				ResponseReceived = received,
				RecordCreated = null,
				RetryGuidance = UnknownSideEffectGuidance,
				Error = SensitiveErrorTextRedactor.Redact(ex.Message)
			};
		}
	}

	/// <summary>
	/// Whether the error body is Creatio's model-binding rejection, which is answered before any write.
	/// </summary>
	private static bool IsModelValidationRejection(JsonElement root) =>
		root.ValueKind == JsonValueKind.Object
		&& root.TryGetProperty("error", out JsonElement error)
		&& error.ValueKind == JsonValueKind.Object
		&& error.TryGetProperty("message", out JsonElement message)
		&& message.ValueKind == JsonValueKind.String
		&& ModelValidationMessages.Contains(message.GetString());

	/// <summary>
	/// Columns of <paramref name="row"/> with a non-null value that the type map declares as one of
	/// <paramref name="edmTypes"/>, in row order. Empty when the type map is unavailable.
	/// </summary>
	private static IReadOnlyList<string> FindBinaryColumns(JsonElement row, IReadOnlyDictionary<string, string> types,
		HashSet<string> edmTypes) {
		if (types is null || row.ValueKind != JsonValueKind.Object) {
			return [];
		}
		return row.EnumerateObject()
			.Where(property => property.Value.ValueKind != JsonValueKind.Null
				&& types.TryGetValue(property.Name, out string type) && edmTypes.Contains(type))
			.Select(property => property.Name)
			.ToList();
	}

	/// <summary>
	/// Applies the site's answer to a parsed row: an empty body reads as a created record, but with a failure
	/// status the site said the create failed, and whether a row was written before it is not known. A failed
	/// row then carries the answer as its site response.
	/// </summary>
	/// <remarks>
	/// A row's POST is the only write for that row: it is sent once, never replayed, and nothing else is written
	/// for the row. So when the answer shows the site refused it without processing it
	/// (<see cref="SiteHttpResponse.IsRefusedWithoutProcessing"/>: a refusal status with a body that is no answer of
	/// the application), the row is known not created.
	/// </remarks>
	private static ODataRowResult WithSiteAnswer(ODataRowResult parsed, SiteHttpResponse answer) {
		if (answer.IsRefusedWithoutProcessing) {
			return new ODataRowResult {
				Index = parsed.Index,
				Success = false,
				ResponseReceived = true,
				RecordCreated = false,
				RetryGuidance = RefusedWithoutProcessingGuidance,
				// Such a body - empty, a page, plain text - says nothing about the row; the site's own words, if any,
				// are in the site response.
				Error = $"Creatio refused the create with HTTP {answer.StatusCode} without processing it, so this row "
					+ "was not created.",
				SiteResponse = SiteResponse.FromRefusal(answer)
			};
		}
		ODataRowResult result = parsed.Success && answer.IsKnownFailureStatus
			? new ODataRowResult {
				Index = parsed.Index,
				Success = false,
				ResponseReceived = true,
				RecordCreated = null,
				RetryGuidance = UnknownSideEffectGuidance,
				Error = $"Creatio answered the create with HTTP {answer.StatusCode} and no recognized body, so it "
					+ "was not confirmed. Read the records before re-sending this row."
			}
			: parsed;
		return result.Success ? result : result with { SiteResponse = SiteResponse.FromRefusal(answer) };
	}

	private static ODataRowResult ParseCreated(string json, int index) {
		if (string.IsNullOrWhiteSpace(json)) {
			return new ODataRowResult { Index = index, Success = true, RecordCreated = true };
		}
		try {
			using JsonDocument doc = JsonDocument.Parse(json);
			JsonElement root = doc.RootElement;
			if (CreatioResponseError.TryDetect(root, CreatioResponseContext.ODataPayload, out string serverError)) {
				if (IsModelValidationRejection(root)) {
					return new ODataRowResult {
						Index = index,
						Success = false,
						RecordCreated = false,
						RetryGuidance = RejectedBeforeWriteGuidance,
						Error = "Creatio rejected the row while reading the request body and wrote nothing. "
							+ "Typical causes: a column that does not exist on the entity, a value of the wrong type "
							+ "(for example a malformed GUID), or a value for a binary column (file or image Data). "
							+ "OData cannot write a binary column: use upload-file (or upload-image for an image)."
					};
				}
				// Redact like the sibling error paths: a routing Message can embed the absolute request
				// URI (host/port/app path), which must not leak into the MCP transcript or logs. The FK hint
				// (GH-1699) adds the cause only: record-created stays unknown, because the violation can come
				// from a post-insert handler writing another row after this one persisted.
				return new ODataRowResult {
					Index = index,
					Success = false,
					RecordCreated = null,
					RetryGuidance = UnknownSideEffectGuidance,
					Error = CreatioResponseError.AppendStructuredODataWriteError(
						SensitiveErrorTextRedactor.Redact(serverError), root)
				};
			}
			// The primary key is normally a GUID string, but some entities key on a numeric column;
			// accept either representation so a created record is never misreported as a failure.
			string? id = root.TryGetProperty("Id", out JsonElement idEl)
				? idEl.ValueKind switch {
					JsonValueKind.String => idEl.GetString(),
					JsonValueKind.Number => idEl.GetRawText(),
					_ => null
				}
				: null;
			if (string.IsNullOrEmpty(id)) {
				// A successful OData create always echoes the new record with its Id; its absence
				// means the body is not a created record (an unrecognized error or empty payload).
				// Do not echo an unrecognized response payload into the tool result.
				return new ODataRowResult {
					Index = index,
					Success = false,
					RecordCreated = null,
					RetryGuidance = UnknownSideEffectGuidance,
					Error = "OData create did not return a record Id. The response was not a recognized creation acknowledgement; verify the target before retrying."
				};
			}
			return new ODataRowResult { Index = index, Success = true, RecordCreated = true, Id = id };
		} catch (JsonException) {
			// A non-JSON body never comes from Creatio's OData pipeline by itself - even a server
			// error is one of the JSON shapes CreatioResponseError.TryDetect recognizes. This shape means
			// the request did not reach Creatio intact (a proxy/IIS/routing error, or a session
			// redirect), so the row's side effect is UNKNOWN, not a confirmed create - never report
			// record-created here.
			return new ODataRowResult {
				Index = index,
				Success = false,
				RecordCreated = null,
				RetryGuidance = UnknownSideEffectGuidance,
				Error = SensitiveErrorTextRedactor.Redact(CreatioResponseError.DescribeNonJsonResponse(json))
			};
		}
	}
}

/// <summary>Arguments for <see cref="ODataCreateTool"/>.</summary>
public sealed record ODataCreateArgs {
	/// <summary>Creatio OData entity set name (e.g., Contact, Account).</summary>
	[JsonPropertyName("entity")]
	[Description("Creatio OData entity set name (e.g., Contact, Account, Activity). Call dataforge-find-tables to discover names.")]
	[Required]
	public required string Entity { get; init; }

	/// <summary>Array of row objects (field/value pairs) for the new records.</summary>
	[JsonPropertyName("rows")]
	[Description(
		"Array of row objects to insert; each row is an object of field/value pairs for one new record. " +
		"Pass all rows for the same entity here rather than calling the tool once per row. " +
		ODataCreateTool.RowCountLimitDescription + " " +
		"Use dataforge-get-table-columns to discover field names. " +
		"Set lookup fields via their <Field>Id column with a GUID (e.g. AccountId), not the display name. " +
		"Date-time values MUST carry a UTC designator or offset ('2024-01-01T04:00:00Z' or '2024-01-01T04:00:00+02:00'); " +
		"a zone-less literal fails that row before any request, because the platform may silently store 0001-01-01. " +
		"Do not set binary columns (file or image Data): Creatio rejects the row - use upload-file or upload-image. " +
		"Example: [ { \"Name\": \"Acme\", \"TypeId\": \"8ecab4a1-0ca3-4515-9399-efe0a19390bd\" }, { \"Name\": \"Globex\" } ] " +
		"Exactly one of rows or rows-file is required; supplying both is rejected.")]
	public JsonElement? Rows { get; init; }

	/// <summary>Whether to stop after the first failed row.</summary>
	[JsonPropertyName("stop-on-error")]
	[Description("Stop inserting after the first failed row. Default false: continue and report every row independently. " +
		"When true and a row fails, the rows after it are NOT attempted and do NOT appear in 'results', so 'results' may be shorter than the input 'rows'.")]
	public bool StopOnError { get; init; }

	/// <summary>Whether to read the created rows back and report divergences; <see langword="null"/> means true.</summary>
	[JsonPropertyName("verify")]
	[Description("Read the created rows back by Id after the batch (a few batched GETs within the batch time budget) and " +
		"report each field Creatio stored with a different value in the row's 'diverged'. Default: true. false skips it and " +
		"sends the rows as written: no Id is added to a row without one, and no record is read back.")]
	public bool? Verify { get; init; }

	/// <summary>Optional path to a JSON array of row objects, used instead of <see cref="Rows"/>.</summary>
	[JsonPropertyName("rows-file")]
	[Description("Optional path to a JSON array of field/value objects. Use this instead of rows for large payloads; the file must be readable JSON. " +
		ODataCreateTool.RowCountLimitDescription + " A 10 MB byte bound applies to the file contents.")]
	public string? RowsFile { get; init; }

	/// <summary>Registered clio environment name; absent when the request brings its own credentials.</summary>
	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; }

	/// <summary>Unbound JSON members, rejected before any file access or Creatio request.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
