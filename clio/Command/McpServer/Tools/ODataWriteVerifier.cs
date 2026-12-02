using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using Clio.Common.EntitySchema;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Reads written OData records back and reports every sent field Creatio stored with a different value.
/// </summary>
/// <remarks>
/// An entity rule can replace a value during the save: Creatio accepts the write, answers it as a success and
/// stores something else (ENG-107611 / clio#1995: <c>ForecastSheet.ForecastEntityId</c> follows the sheet's
/// hierarchy). The write answer cannot show it - a PATCH is answered with 204 and no body - so the stored values
/// are read with a GET right after the write. The read runs once, immediately: a value changed later by an
/// asynchronous business process is not seen. A failed read never fails the write; it is reported as
/// <see cref="ODataWriteVerification.Verified"/> <see langword="false"/> with the reason.
/// </remarks>
public interface IODataWriteVerifier {

	/// <summary>Reads one record by key and compares the fields of <paramref name="sent"/> with the stored values.</summary>
	/// <param name="client">The environment-scoped client the write used.</param>
	/// <param name="urlBuilder">The URL builder of the same environment snapshot.</param>
	/// <param name="entity">The OData entity set name.</param>
	/// <param name="id">The record GUID.</param>
	/// <param name="sent">The JSON object of field/value pairs that was written.</param>
	/// <param name="propertyTypes">The entity's property name to Edm type map, or <see langword="null"/> when unknown.</param>
	/// <returns>The outcome of the read-back.</returns>
	ODataWriteVerification VerifyRecord(IApplicationClient client, IServiceUrlBuilder urlBuilder, string entity,
		string id, JsonElement sent, IReadOnlyDictionary<string, string>? propertyTypes);

	/// <summary>
	/// Reads several records of one entity by their Ids, in chunks of at most 16 Ids that fit the URL and the
	/// remaining time budget, and compares each record's sent fields with the stored values. A chunk Creatio refuses
	/// over its OData node count limit is split in two and read again; once even one Id is refused, no further
	/// chunk is read.
	/// </summary>
	/// <param name="client">The environment-scoped client the writes used.</param>
	/// <param name="urlBuilder">The URL builder of the same environment snapshot.</param>
	/// <param name="entity">The OData entity set name.</param>
	/// <param name="records">The written records: each Id with the JSON object that was sent for it.</param>
	/// <param name="propertyTypes">The entity's property name to Edm type map, or <see langword="null"/> when unknown.</param>
	/// <param name="remainingBudgetMs">
	/// Milliseconds left for the whole call. A chunk is not read below one second, and a chunk's read - a session
	/// recovery included - is abandoned when it outlasts the budget; no chunk is read after that.
	/// </param>
	/// <param name="cancellationToken">Caller token; once cancelled, no further chunk is read.</param>
	/// <param name="loadPropertyTypes">
	/// Loads the entity's type map when <paramref name="propertyTypes"/> is <see langword="null"/>, or returns
	/// <see langword="null"/> when it cannot. Called at most once, and only when a stored value matches the sent
	/// one in a form only the column type can confirm (a GUID in another letter case, the same instant written
	/// another way); without it such a field is not reported as compared.
	/// </param>
	/// <returns>One outcome per record, keyed by its trimmed Id (case-insensitive).</returns>
	IReadOnlyDictionary<string, ODataWriteVerification> VerifyRecords(IApplicationClient client,
		IServiceUrlBuilder urlBuilder, string entity, IReadOnlyList<ODataSentRecord> records,
		IReadOnlyDictionary<string, string>? propertyTypes, Func<int> remainingBudgetMs,
		CancellationToken cancellationToken = default,
		Func<IReadOnlyDictionary<string, string>?>? loadPropertyTypes = null);
}

/// <summary>A written record: its Id and the JSON object that was sent for it.</summary>
/// <param name="Id">The record GUID.</param>
/// <param name="Sent">The JSON object of field/value pairs that was written.</param>
public sealed record ODataSentRecord(string Id, JsonElement Sent);

/// <summary>One sent field whose stored value differs from the sent one.</summary>
/// <param name="Field">The field name as sent.</param>
/// <param name="Sent">The value that was sent.</param>
/// <param name="Stored">The value Creatio returned for it after the write.</param>
public sealed record ODataFieldDivergence(
	[property: JsonPropertyName("field")]
	[property: Description("The field name as sent.")]
	string Field,
	[property: JsonPropertyName("sent")]
	[property: Description("The value that was sent.")]
	JsonElement Sent,
	[property: JsonPropertyName("stored")]
	[property: Description("The value Creatio stored, read back right after the write.")]
	JsonElement Stored);

/// <summary>Outcome of reading a written record back.</summary>
/// <param name="Verified">Whether the stored values were read and at least one sent field was compared.</param>
/// <param name="Diverged">The sent fields stored with a different value; empty when every compared field matched.</param>
/// <param name="Note">Why the record was not verified, or which sent fields were not compared; otherwise <see langword="null"/>.</param>
public sealed record ODataWriteVerification(bool Verified, IReadOnlyList<ODataFieldDivergence> Diverged, string? Note) {

	/// <summary>An unverified outcome with its reason.</summary>
	/// <param name="reason">Why the stored values were not compared.</param>
	public static ODataWriteVerification Unverified(string reason) => new(false, [], reason);

	/// <summary>A verified outcome for a write that sent no field at all, so nothing could diverge.</summary>
	public static ODataWriteVerification NothingToCompare { get; } = new(true, [], null);

	/// <summary>An unverified outcome for a read-back that threw; the exception text is redacted.</summary>
	/// <param name="exception">What the read-back threw.</param>
	public static ODataWriteVerification ReadBackFailed(Exception exception) =>
		Unverified("the read-back after the write failed (" + SensitiveErrorTextRedactor.Redact(exception.Message)
			+ "), so the stored values were not compared.");

	/// <summary>The divergences for a response member: <see langword="null"/> when there are none, so the member is omitted.</summary>
	public IReadOnlyList<ODataFieldDivergence>? DivergedOrNull => Diverged.Count == 0 ? null : Diverged;

	/// <summary>The warning for a write whose read-back found divergences, or <see langword="null"/> when there are none.</summary>
	public string? DivergenceWarning => Diverged.Count == 0
		? null
		: "Creatio accepted the write but stored a different value for "
			+ string.Join(", ", Diverged.Select(divergence => $"'{divergence.Field}'"))
			+ " (see 'diverged'): an entity rule most likely replaced it during the save. Re-sending the same write "
			+ "will not change it; decide whether the stored value is acceptable or what else the rule depends on.";

	/// <summary>The warning for a batch in which <paramref name="rows"/> created rows diverged.</summary>
	/// <param name="rows">The number of created rows with at least one divergence.</param>
	public static string BatchDivergenceWarning(int rows) =>
		$"{rows} created row(s) were stored with a different value than sent for at least one field (see each row's "
		+ "'diverged'): an entity rule most likely replaced it during the save. Re-sending such a row does not change "
		+ "the stored value and creates a duplicate.";

	/// <summary>The warning for a batch in which <paramref name="rows"/> created rows were not checked.</summary>
	/// <param name="rows">The number of created rows whose read-back compared nothing.</param>
	public static string BatchUncheckedWarning(int rows) =>
		$"{rows} created row(s) were not checked against the stored values (see 'unchecked' and each row's "
		+ "'verification-note'): 'diverged' covers only the checked rows. The rows are created; read them with "
		+ "odata-read to check them, do not re-send them.";
}

/// <inheritdoc />
public sealed class ODataWriteVerifier : IODataWriteVerifier {

	/// <summary>Timeout of one read-back GET. The write already happened, so a slow read only costs the check.</summary>
	internal const int ReadBackTimeoutMs = 10_000;

	/// <summary>Smallest remaining budget a chunk is still read with.</summary>
	internal const int MinReadBudgetMs = 1_000;

	/// <summary>
	/// Longest query string a chunk builds. IIS refuses a query string over 2048 characters by default
	/// (<c>maxQueryString</c>), so chunks stay under it with room for the path. The node count limit binds first
	/// (see <see cref="MaxIdsPerChunk"/>); this bound stays for a larger cap.
	/// </summary>
	internal const int MaxQueryLength = 1_800;

	/// <summary>
	/// Most Ids one chunk filters on. Creatio's OData refuses a <c>$filter</c> whose expression tree passes its node
	/// count limit (100 by default) with HTTP 400; 17 <c>Id eq …</c> terms joined with <c>or</c> already pass it, so
	/// a chunk is capped below that whatever the query length allows. 16 Ids with the widest <c>$select</c> a chunk
	/// keeps (<see cref="MaxSelectLength"/>) still fit <see cref="MaxQueryLength"/>; the length check stays for a
	/// larger cap.
	/// </summary>
	internal const int MaxIdsPerChunk = 16;

	/// <summary>A <c>$select</c> longer than this is dropped from a batched read, so that ids still fit the query.</summary>
	private const int MaxSelectLength = MaxQueryLength / 2;

	private const string UnreadableAnswer =
		"the read-back after the write returned no usable answer, so the stored values were not compared.";

	private const string ServerError =
		"Creatio answered the read-back query after the write with an error, so the stored values were not compared.";

	private const string QueryTooComplex =
		"Creatio refused the read-back query after the write as too complex (its OData node count limit), so the "
		+ "stored values were not compared.";

	/// <summary>The text Creatio's OData puts in the error it answers a query over its node count limit with.</summary>
	private const string NodeCountLimitMarker = "node count limit";

	private const string NotReturned =
		"the read-back after the write did not return this record (for example it is hidden by access rights), "
		+ "so the stored values were not compared.";

	private const string BudgetSpent =
		"the batch time budget was spent before this record could be read back, so the stored values were not compared.";

	private const string Cancelled =
		"the call was cancelled before this record could be read back, so the stored values were not compared.";

	private const string NoRecordId =
		"Creatio did not return a GUID Id for the created record, so it could not be read back.";

	private const string ReadOutlastedBudget =
		"the read-back did not answer within the batch time budget, so the stored values were not compared.";

	private const string StoppedAfterSlowRead =
		"an earlier read-back of this batch did not answer within the time budget, so this record was not read "
		+ "back and the stored values were not compared.";

	/// <inheritdoc />
	public ODataWriteVerification VerifyRecord(IApplicationClient client, IServiceUrlBuilder urlBuilder,
		string entity, string id, JsonElement sent, IReadOnlyDictionary<string, string>? propertyTypes) {
		try {
			FieldPlan plan = PlanFields(sent, propertyTypes);
			if (plan.Compared.Count == 0) {
				return plan.WithoutComparableFields();
			}
			string url = urlBuilder.Build(ODataKeyFormatter.KeyPath(entity, id))
				+ "?$select=" + Uri.EscapeDataString(string.Join(",", plan.Compared));
			return TryRead(client, url, ReadBackTimeoutMs, out JsonElement root, out string failure)
				? Compare(sent, root, plan, new TypeSource(propertyTypes, null,
					() => ReadDataValueTypes(client, urlBuilder, entity, ReadBackTimeoutMs, CancellationToken.None)))
				: ODataWriteVerification.Unverified(failure);
		} catch (Exception ex) {
			// The write already happened: nothing on the read-back path may surface as a failed write.
			return ODataWriteVerification.ReadBackFailed(ex);
		}
	}

	/// <inheritdoc />
	public IReadOnlyDictionary<string, ODataWriteVerification> VerifyRecords(IApplicationClient client,
		IServiceUrlBuilder urlBuilder, string entity, IReadOnlyList<ODataSentRecord> records,
		IReadOnlyDictionary<string, string>? propertyTypes, Func<int> remainingBudgetMs,
		CancellationToken cancellationToken = default,
		Func<IReadOnlyDictionary<string, string>?>? loadPropertyTypes = null) {
		Dictionary<string, ODataWriteVerification> outcomes = new(StringComparer.OrdinalIgnoreCase);
		try {
			TypeSource types = new(propertyTypes, loadPropertyTypes, () => {
				int remaining = remainingBudgetMs();
				return remaining < MinReadBudgetMs || cancellationToken.IsCancellationRequested
					? SchemaRead.NotRead
					: ReadDataValueTypes(client, urlBuilder, entity, Math.Min(ReadBackTimeoutMs, remaining),
						cancellationToken);
			});
			VerifyRecordsCore(client, urlBuilder, entity, records, types, remainingBudgetMs, cancellationToken, outcomes);
		} catch (Exception ex) {
			ODataWriteVerification failed = ODataWriteVerification.ReadBackFailed(ex);
			foreach (ODataSentRecord record in records.Where(record => record.Id is not null)) {
				outcomes.TryAdd(record.Id.Trim(), failed);
			}
		}
		return outcomes;
	}

	/// <summary>The sent fields a read-back compares, and the sent fields it cannot compare.</summary>
	private sealed record FieldPlan(IReadOnlyList<string> Compared, IReadOnlyList<string> Skipped) {

		/// <summary>The note naming the skipped fields, or <see langword="null"/> when every sent field is compared.</summary>
		public string? SkippedNote => Skipped.Count == 0
			? null
			: string.Join(", ", Skipped.Select(field => $"'{field}'"))
				+ (Skipped.Count == 1 ? " was" : " were")
				+ " not compared: a lookup binding (@odata.bind), a navigation path or a binary column cannot be read back.";

		/// <summary>The outcome when no sent field can be compared: unverified with the reason, unless nothing was sent.</summary>
		public ODataWriteVerification WithoutComparableFields() =>
			Skipped.Count == 0 ? ODataWriteVerification.NothingToCompare : ODataWriteVerification.Unverified(SkippedNote!);
	}

	/// <summary>A record to read back, with its fields worked out once.</summary>
	private sealed record PendingRecord(string Id, JsonElement Sent, FieldPlan Plan);

	/// <summary>
	/// The entity's field types: the map known up front, and a loader tried once - only when a comparison needs a
	/// type the map does not hold.
	/// </summary>
	/// <summary>
	/// The field types a comparison may need: the <c>$metadata</c> Edm types (given, or loaded once on demand), and
	/// the Creatio data value types of the entity schema, read once and only when a date match needs them.
	/// </summary>
	private sealed class TypeSource(IReadOnlyDictionary<string, string>? known,
		Func<IReadOnlyDictionary<string, string>?>? loader,
		Func<SchemaRead>? dataValueTypesLoader) {

		private IReadOnlyDictionary<string, string>? _types = known;
		private bool _loadTried = known is not null || loader is null;
		private IReadOnlyDictionary<string, int>? _dataValueTypes;
		private bool _dataValueTypesTried = dataValueTypesLoader is null;

		/// <summary>
		/// The schema read outlasted its deadline or the call was cancelled, and was left running on the client: no
		/// further request of the batch may share the client with it.
		/// </summary>
		public bool SchemaReadAbandoned { get; private set; }

		/// <summary>The Creatio kind of a date column; unknown when the schema could not be read.</summary>
		public ODataDateColumnKind DateKindOf(string field) {
			if (!_dataValueTypesTried) {
				_dataValueTypesTried = true;
				SchemaRead read = dataValueTypesLoader!();
				_dataValueTypes = read.Types;
				SchemaReadAbandoned = read.Abandoned;
			}
			if (_dataValueTypes is null || !_dataValueTypes.TryGetValue(field, out int dataValueType)) {
				return ODataDateColumnKind.Unknown;
			}
			return dataValueType switch {
				DateTimeDataValueType => ODataDateColumnKind.DateTime,
				DateDataValueType => ODataDateColumnKind.Date,
				_ => ODataDateColumnKind.Unknown
			};
		}

		/// <summary>The map as known now, without loading it.</summary>
		public IReadOnlyDictionary<string, string>? Known => _types;

		/// <summary>The field's Edm type as known now, or <see langword="null"/>.</summary>
		public string? TypeOf(string field) => ODataWriteVerifier.TypeOf(field, _types);

		/// <summary>Loads the map once; whether a map is available afterwards.</summary>
		public bool TryLoad() {
			if (!_loadTried) {
				_loadTried = true;
				_types = loader!();
			}
			return _types is not null;
		}
	}

	private static void VerifyRecordsCore(IApplicationClient client, IServiceUrlBuilder urlBuilder, string entity,
		IReadOnlyList<ODataSentRecord> records, TypeSource types,
		Func<int> remainingBudgetMs, CancellationToken cancellationToken,
		Dictionary<string, ODataWriteVerification> outcomes) {
		List<PendingRecord> pending = [];
		foreach (ODataSentRecord record in records) {
			string id = record.Id?.Trim() ?? string.Empty;
			FieldPlan plan = PlanFields(record.Sent, types.Known);
			// The Id goes into $filter verbatim, so only a GUID is read back; anything else cannot address a record.
			if (!ODataKeyFormatter.IsGuid(id)) {
				outcomes[id] = ODataWriteVerification.Unverified(NoRecordId);
			} else if (plan.Compared.Count == 0) {
				outcomes[id] = plan.WithoutComparableFields();
			} else {
				pending.Add(new PendingRecord(id, record.Sent, plan));
			}
		}
		string collectionUrl = urlBuilder.Build(ODataKeyFormatter.CollectionPath(entity));
		bool stopped = false;
		// Set once a single Id is refused as too complex: every later query would be refused too.
		bool refusedAtOne = false;
		// A chunk Creatio refuses as too complex is split in two and both halves go back to the front of the queue,
		// so a server with a lower node count limit than the default still has every row read back. The halved size
		// becomes a cap for every chunk read after it, so later chunks are not sent at a size already refused.
		int idCap = MaxIdsPerChunk;
		LinkedList<List<PendingRecord>> chunks = new(Chunk(pending));
		while (chunks.First is { } next) {
			chunks.RemoveFirst();
			List<PendingRecord> chunk = next.Value;
			int remaining = remainingBudgetMs();
			if (refusedAtOne || stopped || cancellationToken.IsCancellationRequested || remaining < MinReadBudgetMs) {
				string reason = SkipReason(refusedAtOne, stopped, cancellationToken.IsCancellationRequested);
				chunk.ForEach(record => outcomes[record.Id] = ODataWriteVerification.Unverified(reason));
				continue;
			}
			if (chunk.Count > idCap) {
				PushFrontInPieces(chunks, chunk, idCap);
				continue;
			}
			string url = collectionUrl + "?" + BuildChunkQuery(chunk);
			ChunkRead read = ReadWithin(client, url, Math.Min(ReadBackTimeoutMs, remaining), cancellationToken,
				out JsonElement root, out string failure);
			if (read == ChunkRead.TooComplex && chunk.Count > 1) {
				idCap = chunk.Count - chunk.Count / 2;
				PushFrontInPieces(chunks, chunk, idCap);
				continue;
			}
			if (read != ChunkRead.Answered) {
				// An abandoned read may still be running: no further chunk shares the client with it.
				stopped = read == ChunkRead.Abandoned;
				refusedAtOne = read == ChunkRead.TooComplex;
				chunk.ForEach(record => outcomes[record.Id] = ODataWriteVerification.Unverified(failure));
				continue;
			}
			Dictionary<Guid, JsonElement> stored = StoredById(root);
			foreach (PendingRecord record in chunk) {
				outcomes[record.Id] = stored.TryGetValue(Guid.Parse(record.Id), out JsonElement row)
					? Compare(record.Sent, row, record.Plan, types)
					: ODataWriteVerification.Unverified(NotReturned);
			}
			// A schema read left running past its deadline still holds the client, like an abandoned chunk read.
			stopped = stopped || types.SchemaReadAbandoned;
		}
	}

	private static string SkipReason(bool refusedAtOne, bool stopped, bool cancelled) {
		if (refusedAtOne) {
			return QueryTooComplex;
		}
		if (stopped) {
			return StoppedAfterSlowRead;
		}
		return cancelled ? Cancelled : BudgetSpent;
	}

	/// <summary>Puts the chunk back at the front of the queue as pieces of at most <paramref name="size"/> records, in order.</summary>
	private static void PushFrontInPieces(LinkedList<List<PendingRecord>> chunks, List<PendingRecord> chunk, int size) {
		for (int start = (chunk.Count - 1) / size * size; start >= 0; start -= size) {
			chunks.AddFirst(chunk.GetRange(start, Math.Min(size, chunk.Count - start)));
		}
	}

	/// <summary>Creatio's DateTime data value type.</summary>
	private const int DateTimeDataValueType = 7;

	/// <summary>Creatio's Date data value type.</summary>
	private const int DateDataValueType = 8;

	/// <summary>The outcome of the entity schema read: the column types, or none, and whether it was abandoned.</summary>
	private sealed record SchemaRead(IReadOnlyDictionary<string, int>? Types, bool Abandoned) {

		public static SchemaRead NotRead { get; } = new(null, false);
	}

	/// <summary>
	/// The Creatio data value type of every column of the entity, by column name; none when the schema cannot be
	/// read. The entity set name is the schema name. The synchronous POST re-authenticates and replays itself with
	/// the timeout it was given, so the whole call is waited for within <paramref name="deadlineMs"/> and
	/// <paramref name="cancellationToken"/>, and abandoned past them, as a chunk read is. A failure never fails the
	/// write: the date match it would have decided stays unconfirmed.
	/// </summary>
	private static SchemaRead ReadDataValueTypes(IApplicationClient client, IServiceUrlBuilder urlBuilder, string entity,
		int deadlineMs, CancellationToken cancellationToken) {
		Task<RuntimeEntitySchemaResult> read = Task.Run(
			() => RuntimeEntitySchemaReader.Read(client, urlBuilder, entity, deadlineMs), CancellationToken.None);
		if (!WaitWithin(read, deadlineMs, cancellationToken)) {
			return new SchemaRead(null, true);
		}
		if (read.IsFaulted) {
			return SchemaRead.NotRead;
		}
		Dictionary<string, int> types = new(StringComparer.OrdinalIgnoreCase);
		foreach (RuntimeEntitySchemaColumnResult column in read.Result.Columns) {
			types.TryAdd(column.Name, column.DataValueType);
		}
		return new SchemaRead(types, false);
	}

	/// <summary>
	/// Waits for <paramref name="call"/> within <paramref name="deadlineMs"/> and <paramref name="cancellationToken"/>.
	/// <see langword="false"/> when it did not finish: it is then left running, and its later failure is observed so
	/// it is not an unobserved task exception. A faulted call counts as finished.
	/// </summary>
	private static bool WaitWithin(Task call, int deadlineMs, CancellationToken cancellationToken) {
		bool finished;
		try {
			finished = call.Wait(deadlineMs, cancellationToken);
		} catch (OperationCanceledException) {
			finished = false;
		} catch (AggregateException) {
			finished = true;
		}
		if (!finished) {
			_ = call.ContinueWith(task => _ = task.Exception, CancellationToken.None,
				TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
		}
		return finished;
	}

	/// <summary>How a chunk's read-back ended.</summary>
	private enum ChunkRead {

		/// <summary>The read-back answered with a usable JSON object.</summary>
		Answered,

		/// <summary>The read-back answered or threw, but the answer is not usable.</summary>
		Failed,

		/// <summary>Creatio refused the query as over its OData node count limit; fewer Ids may pass.</summary>
		TooComplex,

		/// <summary>The read-back outlasted its deadline or the call was cancelled, and was left running.</summary>
		Abandoned
	}

	/// <summary>
	/// Reads one chunk within <paramref name="deadlineMs"/>. The synchronous GET re-authenticates and replays
	/// itself when the session expired, with the timeout it was given, so the GET timeout alone does not bound the
	/// read: the whole call is waited for with the deadline and abandoned past it. It is a read, so the abandoned
	/// call changes nothing.
	/// </summary>
	private static ChunkRead ReadWithin(IApplicationClient client, string url, int deadlineMs,
		CancellationToken cancellationToken, out JsonElement root, out string failure) {
		root = default;
		Task<string> read = Task.Run(() => client.ExecuteGetRequest(url, deadlineMs, 1), CancellationToken.None);
		if (!WaitWithin(read, deadlineMs, cancellationToken)) {
			failure = cancellationToken.IsCancellationRequested ? Cancelled : ReadOutlastedBudget;
			return ChunkRead.Abandoned;
		}
		if (read.IsFaulted) {
			failure = ODataWriteVerification.ReadBackFailed(read.Exception!.GetBaseException()).Note!;
			return ChunkRead.Failed;
		}
		if (TryParse(read.Result, out root, out failure, out bool tooComplex)) {
			return ChunkRead.Answered;
		}
		return tooComplex ? ChunkRead.TooComplex : ChunkRead.Failed;
	}

	/// <summary>
	/// Splits the sent fields, in sent order, into those a read-back can compare - plain property names that are
	/// not binary - and the rest: an <c>@odata.bind</c> annotation, a navigation path or a binary column.
	/// </summary>
	private static FieldPlan PlanFields(JsonElement sent, IReadOnlyDictionary<string, string>? propertyTypes) {
		if (sent.ValueKind != JsonValueKind.Object) {
			return new FieldPlan([], []);
		}
		List<string> compared = [];
		List<string> skipped = [];
		foreach (string name in sent.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal)) {
			(ODataKeyFormatter.IsSimpleIdentifier(name) && ODataStoredValueComparer.IsComparable(TypeOf(name, propertyTypes))
				? compared
				: skipped).Add(name);
		}
		return new FieldPlan(compared, skipped);
	}

	private static string? TypeOf(string field, IReadOnlyDictionary<string, string>? propertyTypes) =>
		propertyTypes is not null && propertyTypes.TryGetValue(field, out string? type) ? type : null;

	private const string FilterPrefix = "$filter=";
	private const string SelectPrefix = "&$select=";
	private const string IdTerm = "Id eq ";
	private const string OrSeparator = " or ";
	private const string SelectSeparator = ",";

	/// <summary>
	/// Splits the records into chunks of at most <see cref="MaxIdsPerChunk"/> Ids whose query (see
	/// <see cref="BuildChunkQuery"/>) fits <see cref="MaxQueryLength"/>, tracking the escaped length as records are added instead of rebuilding it.
	/// </summary>
	private static IEnumerable<List<PendingRecord>> Chunk(IReadOnlyList<PendingRecord> records) {
		List<PendingRecord> current = [];
		HashSet<string> selected = new(StringComparer.Ordinal) { "Id" };
		int filterLength = 0;
		int selectLength = EscapedLength("Id");
		foreach (PendingRecord record in records) {
			int idLength = EscapedLength(IdTerm + record.Id) + (current.Count == 0 ? 0 : EscapedLength(OrSeparator));
			int addedSelect = SelectLengthOf(record.Plan.Compared.Where(field => !selected.Contains(field)));
			if (current.Count == MaxIdsPerChunk || (current.Count > 0
				&& QueryLength(filterLength + idLength, selectLength + addedSelect) > MaxQueryLength)) {
				yield return current;
				current = [];
				selected = new HashSet<string>(StringComparer.Ordinal) { "Id" };
				filterLength = 0;
				selectLength = EscapedLength("Id");
				idLength = EscapedLength(IdTerm + record.Id);
				// Measured against the reset set, which already holds Id: BuildChunkQuery writes each field once,
				// so a sent Id counted again here would size a $select longer than the one it serializes.
				addedSelect = SelectLengthOf(record.Plan.Compared.Where(field => !selected.Contains(field)));
			}
			current.Add(record);
			selected.UnionWith(record.Plan.Compared);
			filterLength += idLength;
			selectLength += addedSelect;
		}
		if (current.Count > 0) {
			yield return current;
		}
	}

	private static int EscapedLength(string text) => Uri.EscapeDataString(text).Length;

	private static int SelectLengthOf(IEnumerable<string> fields) =>
		fields.Distinct(StringComparer.Ordinal).Sum(field => EscapedLength(SelectSeparator) + EscapedLength(field));

	private static int QueryLength(int filterLength, int selectLength) =>
		FilterPrefix.Length + filterLength + (selectLength <= MaxSelectLength ? SelectPrefix.Length + selectLength : 0);

	/// <summary>
	/// <c>$filter</c> on the chunk's Ids plus a <c>$select</c> of the union of their fields and <c>Id</c>; the
	/// <c>$select</c> is left out when it alone would crowd the Ids out of the query, so every column is read.
	/// </summary>
	private static string BuildChunkQuery(IReadOnlyList<PendingRecord> chunk) {
		string filter = string.Join(OrSeparator, chunk.Select(record => IdTerm + record.Id));
		StringBuilder query = new StringBuilder(FilterPrefix).Append(Uri.EscapeDataString(filter));
		string select = Uri.EscapeDataString(string.Join(SelectSeparator,
			new[] { "Id" }.Concat(chunk.SelectMany(record => record.Plan.Compared)).Distinct(StringComparer.Ordinal)));
		if (select.Length <= MaxSelectLength) {
			query.Append(SelectPrefix).Append(select);
		}
		return query.ToString();
	}

	/// <summary>Sends one read-back GET and returns its JSON root, or the reason it is unusable.</summary>
	private static bool TryRead(IApplicationClient client, string url, int timeoutMs, out JsonElement root,
		out string failure) {
		root = default;
		string body;
		try {
			body = client.ExecuteGetRequest(url, timeoutMs, 1);
		} catch (Exception ex) {
			failure = ODataWriteVerification.ReadBackFailed(ex).Note!;
			return false;
		}
		return TryParse(body, out root, out failure, out _);
	}

	/// <summary>
	/// Parses a read-back answer into its JSON root, or names why it is unusable; <paramref name="tooComplex"/> tells
	/// a query refused over the node count limit from other errors.
	/// </summary>
	private static bool TryParse(string body, out JsonElement root, out string failure, out bool tooComplex) {
		root = default;
		failure = null!;
		tooComplex = false;
		if (string.IsNullOrWhiteSpace(body)) {
			failure = UnreadableAnswer;
			return false;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			// The server's error text is not echoed: it is server-authored prose, and the record identity is enough
			// for the caller to read the record itself.
			if (document.RootElement.ValueKind != JsonValueKind.Object) {
				failure = ServerError;
				return false;
			}
			if (CreatioResponseError.TryDetect(document.RootElement, CreatioResponseContext.ODataPayload,
				out string message)) {
				tooComplex = message.Contains(NodeCountLimitMarker, StringComparison.OrdinalIgnoreCase);
				failure = tooComplex ? QueryTooComplex : ServerError;
				return false;
			}
			root = document.RootElement.Clone();
			return true;
		} catch (JsonException) {
			failure = UnreadableAnswer;
			return false;
		}
	}

	/// <summary>The rows of a collection answer, keyed by their Id.</summary>
	private static Dictionary<Guid, JsonElement> StoredById(JsonElement root) {
		Dictionary<Guid, JsonElement> rows = [];
		if (!root.TryGetProperty("value", out JsonElement value) || value.ValueKind != JsonValueKind.Array) {
			return rows;
		}
		foreach (JsonElement row in value.EnumerateArray()) {
			if (row.ValueKind == JsonValueKind.Object && TryGetProperty(row, "Id", out JsonElement id)
				&& id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out Guid key)) {
				rows[key] = row;
			}
		}
		return rows;
	}

	/// <summary>
	/// Compares each sent field with its stored value. The record counts as verified only when at least one field
	/// was compared: a read-back that returned none of them, or only values it could not confirm, checked nothing.
	/// </summary>
	private static ODataWriteVerification Compare(JsonElement sent, JsonElement stored, FieldPlan plan,
		TypeSource types) {
		List<ODataFieldDivergence> diverged = [];
		List<string> notReturned = [];
		List<string> unconfirmed = [];
		int compared = 0;
		foreach (string field in plan.Compared) {
			JsonElement sentValue = sent.GetProperty(field);
			if (!TryGetProperty(stored, field, out JsonElement storedValue)) {
				notReturned.Add(field);
				continue;
			}
			ODataValueMatch match = ODataStoredValueComparer.Match(sentValue, storedValue, types.TypeOf(field));
			if (match == ODataValueMatch.Unconfirmed && types.TypeOf(field) is null && types.TryLoad()
				&& types.TypeOf(field) is { } loadedType) {
				match = ODataStoredValueComparer.Match(sentValue, storedValue, loadedType);
			}
			// $metadata types a Date and a DateTime column alike; the entity schema tells a stored UTC midnight of
			// the sent date apart: the calendar date of a Date column, or another instant on a DateTime column.
			if (match == ODataValueMatch.Unconfirmed
				&& ODataStoredValueComparer.NeedsDateColumnKind(sentValue, storedValue, types.TypeOf(field))
				&& types.DateKindOf(field) is var dateKind and not ODataDateColumnKind.Unknown) {
				match = ODataStoredValueComparer.Match(sentValue, storedValue, types.TypeOf(field), dateKind);
			}
			switch (match) {
				case ODataValueMatch.Unconfirmed:
					unconfirmed.Add(field);
					continue;
				case ODataValueMatch.Different:
					diverged.Add(new ODataFieldDivergence(field, sentValue.Clone(), storedValue.Clone()));
					break;
			}
			compared++;
		}
		string?[] notes = [
			NotComparedNote(notReturned, "The read-back did not return "),
			NotComparedNote(unconfirmed, "The read-back returned ", " in another form that only the column type or "
				+ "the server time zone could confirm as the sent value"),
			plan.SkippedNote
		];
		string? note = notes.Any(part => part is not null) ? string.Join(" ", notes.Where(part => part is not null)) : null;
		return new ODataWriteVerification(compared > 0, diverged, note);
	}

	private static string? NotComparedNote(IReadOnlyList<string> fields, string prefix, string suffix = "") =>
		fields.Count == 0
			? null
			: prefix + string.Join(", ", fields.Select(field => $"'{field}'")) + suffix
				+ ", so " + (fields.Count == 1 ? "it was" : "they were") + " not compared.";

	/// <summary>Reads a property by its exact name, then by a case-insensitive match.</summary>
	private static bool TryGetProperty(JsonElement element, string name, out JsonElement value) {
		if (element.TryGetProperty(name, out value)) {
			return true;
		}
		foreach (JsonProperty property in element.EnumerateObject()) {
			if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) {
				value = property.Value;
				return true;
			}
		}
		value = default;
		return false;
	}
}
