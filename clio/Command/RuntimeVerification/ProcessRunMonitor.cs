using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clio.Command.RuntimeVerification;

/// <summary>
/// Reads and cancels one process run by its process id (which is also the primary key of its SysProcessLog row).
/// </summary>
public interface IProcessRunMonitor {

	/// <summary>
	/// Reads the run's status, the first line of its error (or of a failed sub-process's error), and the elements it
	/// is parked on.
	/// </summary>
	/// <param name="processId">The run's process id, as the launch returned it.</param>
	/// <param name="timeoutMs">Bound of the whole read (all its requests together), in milliseconds.</param>
	/// <returns>The state; <see cref="ProcessRunState.Found"/> is false when the log row does not exist yet.</returns>
	/// <exception cref="InvalidOperationException">A SelectQuery failed.</exception>
	ProcessRunState Read(Guid processId, int timeoutMs);

	/// <summary>
	/// Names the message waits a running run is parked on. The platform writes no SysProcessElementLog row for a
	/// message wait, a message throw or a start event, so <see cref="Read"/> never lists one. A wait counts as parked
	/// when the runs that arrived at it outnumber the runs that went past it: an arrival is a completed row of the
	/// nearest logged element of a way in (or the run itself, for a way in from the start event), and a departure is
	/// a row of the nearest logged element of a way out that no other flow reaches (or a parallel join, which logs only once
	/// every branch into it has arrived). A wait whose way in left no row and
	/// does not start at the start event (an element with logging off) is not named. When every way out leads to an
	/// element another flow also reaches and that logs whenever any flow passes it (a plain element, an exclusive or
	/// inclusive merge), that element's rows bound the departures from above: fewer rows than arrivals
	/// still name the wait, as many or more return it as unconfirmed. A parallel join with no row for an arrival names
	/// the wait only when every other branch into it has already arrived; otherwise the join may be waiting on one of
	/// them, and the wait is returned as unconfirmed. Gateways log only from platform 8.3.4 (#RND-64267, a source
	/// trace) and while the UseProcessGatewayLogging feature is on: until some gateway of the process shows a row in
	/// this run, a gateway's missing row proves nothing. Then a wait whose deciding way out is a gateway is returned as
	/// unconfirmed, and a join or exclusive merge on a way in is read through its own ways in; when one of those is a
	/// choice or another unlogged gateway, a wait it may have reached is returned as unconfirmed. The other gateways of
	/// the process are asked for one row apart from the capped read. A multi-instance element counts one pass per
	/// iterator row, not one per iteration.
	/// </summary>
	/// <param name="processId">The run's process id.</param>
	/// <param name="waits">The message waits of the process the run executes.</param>
	/// <param name="timeoutMs">Bound of the read, in milliseconds.</param>
	/// <returns>The parked and the unconfirmed waits; <see cref="MessageWaitReading.None"/> when none is shown.</returns>
	/// <exception cref="InvalidOperationException">
	/// The SelectQuery failed, or the run has so many rows that a count from them would be a guess.
	/// </exception>
	MessageWaitReading ReadMessageWaits(Guid processId, IReadOnlyList<MessageWait> waits, int timeoutMs);

	/// <summary>
	/// Asks the platform to cancel the run. The cancellation is asynchronous: poll <see cref="Read"/> until the status
	/// is terminal.
	/// </summary>
	/// <param name="processId">The run's process id.</param>
	/// <param name="timeoutMs">Bound of the request, in milliseconds.</param>
	/// <returns>An error message, or <see langword="null"/> when the request was accepted.</returns>
	string Cancel(Guid processId, int timeoutMs);
}

internal sealed class ProcessRunMonitor(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: IProcessRunMonitor {

	// The SysProcessLog lookup naming the top run of a sub-process's call chain; a run nothing called names itself. Its
	// database column is RootId, but DataService knows only the lookup: a filter by RootId fails, and a selected RootId is
	// dropped from the rows with success: true.
	internal const string ProcessLogRootColumn = "Root";

	// True for a row selected with the alias Root on a platform older than that lookup: DataService leaves the
	// column out, which must not read as a run nothing called.
	internal static bool LacksRoot(JToken row) => row is JObject columns && !columns.ContainsKey("Root");

	private const string ErrorDescriptionColumn = "ErrorDescription";
	private const string StatusAlias = "StatusValue";
	private const string StatusValuePath = "Status.Value";
	private const string SchemaElementUIdColumn = "SchemaElementUId";
	private const int GuidDataValueType = 0;
	private const int IntegerDataValueType = 4;
	private const int RunningStatusValue = 1;
	private const int ErrorStatusValue = 3;
	private const int CompletedStatusValue = 2;
	// Enough rows for every pass of a looping process through its message waits and the elements before them; a read
	// that fills it may have lost rows, and a count from it would be a guess.
	private const int MessageWaitRowCap = 500;
	internal const string MessageWaitType = "ProcessSchemaIntermediateCatchMessageEvent";
	// A secondary read started with less than this left would only time out.
	private const int MinimumSecondaryReadMs = 500;

	/// <inheritdoc />
	public ProcessRunState Read(Guid processId, int timeoutMs) {
		string id = processId.ToString("D");
		DateTimeOffset readUntil = DateTimeOffset.UtcNow.AddMilliseconds(Math.Max(1, timeoutMs));
		int Left() => (int)Math.Max(1, (readUntil - DateTimeOffset.UtcNow).TotalMilliseconds);
		JArray rootRows = Select(ClassicEntitySchemaQuery.Query("SysProcessLog",
			new JObject {
				[StatusAlias] = ClassicEntitySchemaQuery.Column(StatusValuePath),
				[ErrorDescriptionColumn] = ClassicEntitySchemaQuery.Column(ErrorDescriptionColumn)
			},
			ClassicEntitySchemaQuery.Group(("byId", ClassicEntitySchemaQuery.Eq("Id", id, GuidDataValueType))),
			1), timeoutMs);
		JToken root = rootRows.FirstOrDefault();
		if (root is null) {
			return new ProcessRunState(false, null, null, []);
		}
		int? status = root[StatusAlias]?.Type == JTokenType.Integer ? root[StatusAlias].Value<int>() : null;
		string error = FirstLine(root[ErrorDescriptionColumn]?.ToString())
			?? (status == ErrorStatusValue ? ReadSubProcessError(id, Left()) : null);
		if (status != RunningStatusValue) {
			return new ProcessRunState(true, status, error, []);
		}
		// The root status is already read and stands on its own: a secondary read that cannot finish only loses the
		// elements, never the state.
		int left = Left();
		if (left < MinimumSecondaryReadMs) {
			return new ProcessRunState(true, status, error, []) {
				Note = "The elements the run waits on were not read: too little of the read's time was left."
			};
		}
		try {
			return new ProcessRunState(true, status, error, ReadWaitingElements(id, left));
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			return new ProcessRunState(true, status, error, []) {
				Note = "The elements the run waits on could not be read: "
					+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name) + "."
			};
		}
	}

	/// <inheritdoc />
	public MessageWaitReading ReadMessageWaits(Guid processId, IReadOnlyList<MessageWait> waits, int timeoutMs) {
		if (waits is not { Count: > 0 }) {
			return MessageWaitReading.None;
		}
		DateTimeOffset readUntil = DateTimeOffset.UtcNow.AddMilliseconds(Math.Max(1, timeoutMs));
		int Left() => (int)Math.Max(1, (readUntil - DateTimeOffset.UtcNow).TotalMilliseconds);
		IEnumerable<string> uIds = waits
			.SelectMany(wait => wait.Incoming.Concat(wait.Outgoing).Concat(wait.SharedOutgoing)
				.Concat(wait.JoinOutgoing.SelectMany(way => way.OtherWaysIn.Prepend(way.Chain)))
				.Concat(wait.IncomingGateways.SelectMany(gateway => gateway.WaysIn))
				.SelectMany(chain => chain).Prepend(wait.ElementUId))
			.Distinct()
			.Select(uId => uId.ToString("D"))
			.ToList();
		JArray rows = Select(ClassicEntitySchemaQuery.Query("SysProcessElementLog",
			new JObject {
				[SchemaElementUIdColumn] = ClassicEntitySchemaQuery.Column(SchemaElementUIdColumn),
				[StatusAlias] = ClassicEntitySchemaQuery.Column(StatusValuePath),
				["Type"] = ClassicEntitySchemaQuery.Column("Type")
			},
			ClassicEntitySchemaQuery.Group(
				("byProcess", ClassicEntitySchemaQuery.Eq("SysProcess", processId.ToString("D"), GuidDataValueType)),
				("byElement", ClassicEntitySchemaQuery.InFilter(SchemaElementUIdColumn, uIds, GuidDataValueType))),
			MessageWaitRowCap), timeoutMs);
		if (rows.Count >= MessageWaitRowCap) {
			throw new InvalidOperationException($"the run has {MessageWaitRowCap} or more log rows around its message "
				+ "waits, too many to count from");
		}
		List<(Guid ElementUId, int? Status, string Type)> logged = rows
			.Select(row => (Guid.TryParse(row[SchemaElementUIdColumn]?.ToString(), out Guid uId) ? uId : Guid.Empty,
				row[StatusAlias]?.Type == JTokenType.Integer ? row[StatusAlias].Value<int>() : (int?)null,
				row["Type"]?.ToString()))
			.Where(row => row.Item1 != Guid.Empty)
			.ToList();
		// Whether gateways are logged needs one gateway row of the run, not every one: the other gateways of the process
		// are asked for a single row apart, so a loop through gateways far from the waits cannot fill the capped read.
		List<string> otherGateways = waits.SelectMany(wait => wait.Gateways)
			.Select(uId => uId.ToString("D"))
			.Except(uIds)
			.ToList();
		bool otherGatewayLogged = otherGateways.Count > 0
			&& !logged.Any(row => waits.Any(wait => wait.Gateways.Contains(row.ElementUId)))
			&& AnyGatewayRow(processId, otherGateways, Left());
		return FindParkedMessageWaits(waits, OnePassPerIterator(logged), otherGatewayLogged);
	}

	// Whether any of the gateways has a row in the run. Only evidence that gateways are logged rides on it, so with too
	// little time left, or a read that fails, the answer is no: the reading keeps what it counted, and a wait a gateway
	// decides stays unconfirmed rather than the whole reading being lost.
	private bool AnyGatewayRow(Guid processId, IReadOnlyCollection<string> gateways, int left) {
		if (left < MinimumSecondaryReadMs) {
			return false;
		}
		try {
			return Select(ClassicEntitySchemaQuery.Query("SysProcessElementLog",
				new JObject { [SchemaElementUIdColumn] = ClassicEntitySchemaQuery.Column(SchemaElementUIdColumn) },
				ClassicEntitySchemaQuery.Group(
					("byProcess", ClassicEntitySchemaQuery.Eq("SysProcess", processId.ToString("D"), GuidDataValueType)),
					("byElement", ClassicEntitySchemaQuery.InFilter(SchemaElementUIdColumn, gateways, GuidDataValueType))),
				1), left).Count > 0;
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			return false;
		}
	}

	// The SysProcessElementLog.Type of the row a multi-instance element writes once per pass, before its iterations.
	private const string IteratorRowType = "Terrasoft.Core.Process.FlowIteratorGateway";

	// A multi-instance element writes one iterator row per pass and then one row per iteration (FlowIterationToken,
	// RegisterMultiInstanceElementLogRequest): N items leave N + 1 rows for one pass. Of an element that has an
	// iterator row, only its iterator rows are kept, so a pass counts once.
	internal static IReadOnlyList<(Guid ElementUId, int? Status)> OnePassPerIterator(
		IReadOnlyList<(Guid ElementUId, int? Status, string Type)> rows) {
		HashSet<Guid> iterated = rows.Where(row => IsIteratorRow(row.Type)).Select(row => row.ElementUId).ToHashSet();
		return rows.Where(row => !iterated.Contains(row.ElementUId) || IsIteratorRow(row.Type))
			.Select(row => (row.ElementUId, row.Status))
			.ToList();
	}

	private static bool IsIteratorRow(string type) => string.Equals(type, IteratorRowType, StringComparison.Ordinal);

	// A wait is parked when the runs that arrived at it outnumber the runs that went past it. An arrival is a completed
	// row of the nearest logged element of each way in, or one for a way in that reaches the start event with no row
	// before it (every run passes the start once, and it is never logged). A departure is a row of the nearest logged
	// element of a way out (the wait's own rows count too, should a platform log it): the largest count of any way out,
	// since every way out of an element is taken together. The difference, not a presence check, keeps a loop that
	// already passed the wait once right, when the loop comes back without a choice (a way in that only a choice takes
	// is never counted, so a wait reached again that way is not named).
	internal static MessageWaitReading FindParkedMessageWaits(IReadOnlyList<MessageWait> waits,
		IReadOnlyList<(Guid ElementUId, int? Status)> logged, bool otherGatewayLogged = false) {
		ILookup<Guid, int?> byElement = logged.ToLookup(row => row.ElementUId, row => row.Status);
		// Gateways log only from 8.3.4 (#RND-64267), and only while the UseProcessGatewayLogging feature is on: otherwise
		// a gateway has no row whether or not the run passed it. So a gateway's missing row is evidence only once some
		// gateway of the process has a row in this run.
		HashSet<Guid> gateways = waits.SelectMany(wait => wait.Gateways).ToHashSet();
		bool gatewaysLogged = otherGatewayLogged || gateways.Any(byElement.Contains);
		List<WaitingElement> parked = [];
		List<string> unconfirmed = [];
		foreach (MessageWait wait in waits) {
			List<(int Known, bool MaybeMore)> waysIn = wait.Incoming
				.Select(chain => ArrivalsThroughGateways(chain, wait, gatewaysLogged, gateways, byElement))
				.ToList();
			int arrived = waysIn.Sum(way => way.Known);
			int departed = Math.Max(Math.Max(Rows(wait.Outgoing, byElement),
					Rows(wait.JoinOutgoing.Select(way => way.Chain).ToList(), byElement)),
				byElement[wait.ElementUId].Count());
			if (arrived <= departed) {
				// A gateway on a way in whose own way in is a choice or another unlogged gateway may have been passed
				// unseen: the run may be at the wait.
				if (waysIn.Any(way => way.MaybeMore)) {
					unconfirmed.Add(wait.Caption);
				}
				continue;
			}
			// A way out whose deciding element (its last: the throws before it never log) is a gateway proves nothing
			// while gateways are not shown to log.
			bool Readable(IReadOnlyList<Guid> chain) => gatewaysLogged || !gateways.Contains(chain[^1]);
			List<IReadOnlyList<Guid>> outgoing = wait.Outgoing.Where(Readable).ToList();
			List<IReadOnlyList<Guid>> shared = wait.SharedOutgoing.Where(Readable).ToList();
			List<JoinWayOut> joins = wait.JoinOutgoing.Where(way => Readable(way.Chain)).ToList();
			bool hidden = outgoing.Count < wait.Outgoing.Count || shared.Count < wait.SharedOutgoing.Count
				|| joins.Count < wait.JoinOutgoing.Count;
			// Every way out is taken together, so one way out that proves the run is still at the wait is enough: an
			// unshared plain way out with fewer rows than arrivals; shared ways out with fewer rows than arrivals (their
			// rows are departures at most, as many or more may come from the other flow); or a join every other branch
			// into which has already arrived, so its missing row waits on the wait's branch alone. A join another branch
			// has not reached yet may be waiting on that branch, and the log cannot tell.
			bool proven = outgoing.Count > 0
				|| (shared.Count > 0 && arrived > Rows(shared, byElement))
				|| joins.Any(way => OthersArrived(way, byElement))
				|| (!hidden && wait.SharedOutgoing.Count == 0 && wait.JoinOutgoing.Count == 0);
			if (proven) {
				parked.Add(new WaitingElement(wait.Caption, MessageWaitType));
			} else {
				unconfirmed.Add(wait.Caption);
			}
		}
		return new MessageWaitReading(parked, unconfirmed);
	}

	// The largest row count of the nearest logged element of any of the chains; 0 when none has a row.
	private static int Rows(IReadOnlyList<IReadOnlyList<Guid>> chains, ILookup<Guid, int?> byElement) =>
		chains.Select(chain => chain.FirstOrDefault(byElement.Contains))
			.Where(uId => uId != Guid.Empty)
			.Select(uId => byElement[uId].Count())
			.DefaultIfEmpty(0)
			.Max();

	// Whether every other branch into the join has arrived more often than the join has completed, so the join is held
	// only by the wait's branch.
	private static bool OthersArrived(JoinWayOut way, ILookup<Guid, int?> byElement) {
		int completed = Rows([way.Chain], byElement);
		return way.OtherWaysIn.All(chain => Arrivals(chain, way.RunStart, byElement) > completed);
	}

	// A way in that ends at a join or an exclusive merge with no row, where gateways are not shown to be logged, is read
	// through that gateway's own ways in: a join is passed once every way in has arrived (the fewest arrivals of any),
	// a merge once per arrival on any of them (their sum). A way into the gateway that only a choice takes, or that ends
	// at another unlogged gateway, shows nothing either way: it adds no arrival, but marks the count as possibly short
	// (for a join, only when every way in it can read has arrived). Anywhere else the gateway's missing row stands.
	private static (int Known, bool MaybeMore) ArrivalsThroughGateways(IReadOnlyList<Guid> chain, MessageWait wait,
		bool gatewaysLogged, IReadOnlySet<Guid> gateways, ILookup<Guid, int?> byElement) {
		int arrivals = Arrivals(chain, wait.RunStart, byElement);
		if (arrivals > 0 || gatewaysLogged || chain.Count == 0 || chain.Any(byElement.Contains)) {
			return (arrivals, false);
		}
		GatewayWaysIn gateway = wait.IncomingGateways.FirstOrDefault(item => item.Gateway == chain[^1]);
		if (gateway is not { WaysIn.Count: > 0 }) {
			return (0, gateways.Contains(chain[^1]));
		}
		bool Unknown(IReadOnlyList<Guid> way) => way.Count == 0
			|| (!way.Any(byElement.Contains) && gateways.Contains(way[^1])
				&& !(gateway.RunStart is { } start && way.Contains(start)));
		List<int> known = gateway.WaysIn.Where(way => !Unknown(way))
			.Select(way => Arrivals(way, gateway.RunStart, byElement))
			.ToList();
		bool anyUnknown = known.Count < gateway.WaysIn.Count;
		if (gateway.IsJoin) {
			return anyUnknown ? (0, known.All(count => count > 0)) : (known.Min(), false);
		}
		return (known.Sum(), anyUnknown);
	}

	private static int Arrivals(IReadOnlyList<Guid> chain, Guid? runStart, ILookup<Guid, int?> byElement) {
		Guid nearest = chain.FirstOrDefault(byElement.Contains);
		if (nearest != Guid.Empty) {
			return byElement[nearest].Count(status => status == CompletedStatusValue);
		}
		return runStart is { } start && chain.Contains(start) ? 1 : 0;
	}

	/// <inheritdoc />
	public string Cancel(Guid processId, int timeoutMs) {
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.CancelProcessExecution);
		// One string of ';'-separated ids: the service splits it itself, and silently cancels nothing for a JSON array.
		string body = new JObject { ["processDataIds"] = processId.ToString("D") }.ToString(Formatting.None);
		string response = applicationClient.ExecuteNonReplayablePostRequest(url, body, timeoutMs, maxAttempts: 1);
		if (string.IsNullOrWhiteSpace(response)) {
			return null;
		}
		// The method returns void, so any body is an error envelope (a WCF fault, a login redirect, an IIS page).
		return "the cancel request was answered with an error: "
			+ (UntrustedText.Fenced(response.Length > 300 ? response[..300] : response) ?? "no detail");
	}

	// Read only when the failed root logged no text of its own (on 10.3.1314 it repeats the sub-process's): the reason is
	// then in the row of the failed sub-process. A read that fails only loses that detail.
	private string ReadSubProcessError(string rootId, int timeoutMs) {
		try {
			JArray rows = Select(ClassicEntitySchemaQuery.Query("SysProcessLog",
				new JObject { [ErrorDescriptionColumn] = ClassicEntitySchemaQuery.Column(ErrorDescriptionColumn) },
				ClassicEntitySchemaQuery.Group(
					("byRoot", ClassicEntitySchemaQuery.Eq(ProcessLogRootColumn, rootId, GuidDataValueType)),
					("failed", ClassicEntitySchemaQuery.Eq(StatusValuePath, ErrorStatusValue.ToString(),
						IntegerDataValueType))),
				5), timeoutMs);
			return rows.Select(row => FirstLine(row[ErrorDescriptionColumn]?.ToString()))
				.FirstOrDefault(line => line is not null);
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			return null;
		}
	}

	private IReadOnlyList<WaitingElement> ReadWaitingElements(string processId, int timeoutMs) {
		JArray rows = Select(ClassicEntitySchemaQuery.Query("SysProcessElementLog",
			new JObject {
				["Caption"] = ClassicEntitySchemaQuery.Column("Caption"),
				["Type"] = ClassicEntitySchemaQuery.Column("Type")
			},
			ClassicEntitySchemaQuery.Group(
				("byProcess", ClassicEntitySchemaQuery.Eq("SysProcess", processId, GuidDataValueType)),
				("running", ClassicEntitySchemaQuery.Eq(StatusValuePath, RunningStatusValue.ToString(),
					IntegerDataValueType))),
			20), timeoutMs);
		return rows.Select(row => new WaitingElement(
				row["Caption"]?.ToString(),
				ShortTypeName(row["Type"]?.ToString())))
			.ToList();
	}

	private JArray Select(JObject query, int timeoutMs) {
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select);
		string json = applicationClient.ExecutePostRequest(url, query.ToString(Formatting.None),
			Math.Max(1, timeoutMs), maxAttempts: 1);
		return DataServiceSelectResponse.ReadRows(json);
	}

	// "Terrasoft.Core.Process.ProcessSchemaUserTask" -> "ProcessSchemaUserTask".
	private static string ShortTypeName(string type) {
		if (string.IsNullOrWhiteSpace(type)) {
			return null;
		}
		int dot = type.LastIndexOf('.');
		return dot >= 0 ? type[(dot + 1)..] : type;
	}

	// The logged exception can quote what a web service element sent or received (ENG-105475), so a credential
	// recognisable by its shape is hidden before the line reaches run-process or trigger-smoke.
	internal static string FirstLine(string text) =>
		string.IsNullOrWhiteSpace(text)
			? null
			: CredentialShapeMasker.Mask(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
				.Select(line => line.Trim())
				.FirstOrDefault(line => line.Length > 0));
}
