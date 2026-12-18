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
	/// them, and the wait is returned as unconfirmed.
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

	private const string ErrorDescriptionColumn = "ErrorDescription";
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
				["StatusValue"] = ClassicEntitySchemaQuery.Column("Status.Value"),
				[ErrorDescriptionColumn] = ClassicEntitySchemaQuery.Column(ErrorDescriptionColumn)
			},
			ClassicEntitySchemaQuery.Group(("byId", ClassicEntitySchemaQuery.Eq("Id", id, GuidDataValueType))),
			1), timeoutMs);
		JToken root = rootRows.FirstOrDefault();
		if (root is null) {
			return new ProcessRunState(false, null, null, []);
		}
		int? status = root["StatusValue"]?.Type == JTokenType.Integer ? root["StatusValue"].Value<int>() : null;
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
		IEnumerable<string> uIds = waits
			.SelectMany(wait => wait.Incoming.Concat(wait.Outgoing).Concat(wait.SharedOutgoing)
				.Concat(wait.JoinOutgoing.SelectMany(way => way.OtherWaysIn.Prepend(way.Chain)))
				.SelectMany(chain => chain).Prepend(wait.ElementUId))
			.Distinct()
			.Select(uId => uId.ToString("D"));
		JArray rows = Select(ClassicEntitySchemaQuery.Query("SysProcessElementLog",
			new JObject {
				["SchemaElementUId"] = ClassicEntitySchemaQuery.Column("SchemaElementUId"),
				["StatusValue"] = ClassicEntitySchemaQuery.Column("Status.Value")
			},
			ClassicEntitySchemaQuery.Group(
				("byProcess", ClassicEntitySchemaQuery.Eq("SysProcess", processId.ToString("D"), GuidDataValueType)),
				("byElement", ClassicEntitySchemaQuery.InFilter("SchemaElementUId", uIds, GuidDataValueType))),
			MessageWaitRowCap), timeoutMs);
		if (rows.Count >= MessageWaitRowCap) {
			throw new InvalidOperationException($"the run has {MessageWaitRowCap} or more log rows around its message "
				+ "waits, too many to count from");
		}
		List<(Guid ElementUId, int? Status)> logged = rows
			.Select(row => (Guid.TryParse(row["SchemaElementUId"]?.ToString(), out Guid uId) ? uId : Guid.Empty,
				row["StatusValue"]?.Type == JTokenType.Integer ? row["StatusValue"].Value<int>() : (int?)null))
			.Where(row => row.Item1 != Guid.Empty)
			.ToList();
		return FindParkedMessageWaits(waits, logged);
	}

	// A wait is parked when the runs that arrived at it outnumber the runs that went past it. An arrival is a completed
	// row of the nearest logged element of each way in, or one for a way in that reaches the start event with no row
	// before it (every run passes the start once, and it is never logged). A departure is a row of the nearest logged
	// element of a way out (the wait's own rows count too, should a platform log it): the largest count of any way out,
	// since every way out of an element is taken together. The difference, not a presence check, keeps a loop that
	// already passed the wait once right, when the loop comes back without a choice (a way in that only a choice takes
	// is never counted, so a wait reached again that way is not named).
	internal static MessageWaitReading FindParkedMessageWaits(IReadOnlyList<MessageWait> waits,
		IReadOnlyList<(Guid ElementUId, int? Status)> logged) {
		ILookup<Guid, int?> byElement = logged.ToLookup(row => row.ElementUId, row => row.Status);
		List<WaitingElement> parked = [];
		List<string> unconfirmed = [];
		foreach (MessageWait wait in waits) {
			int arrived = wait.Incoming.Sum(chain => Arrivals(chain, wait.RunStart, byElement));
			int departed = Math.Max(Math.Max(Rows(wait.Outgoing, byElement),
					Rows(wait.JoinOutgoing.Select(way => way.Chain).ToList(), byElement)),
				byElement[wait.ElementUId].Count());
			if (arrived <= departed) {
				continue;
			}
			// Every way out is taken together, so one way out that proves the run is still at the wait is enough: an
			// unshared plain way out with fewer rows than arrivals; shared ways out with fewer rows than arrivals (their
			// rows are departures at most, as many or more may come from the other flow); or a join every other branch
			// into which has already arrived, so its missing row waits on the wait's branch alone. A join another branch
			// has not reached yet may be waiting on that branch, and the log cannot tell.
			bool proven = wait.Outgoing.Count > 0
				|| (wait.SharedOutgoing.Count > 0 && arrived > Rows(wait.SharedOutgoing, byElement))
				|| wait.JoinOutgoing.Any(way => OthersArrived(way, byElement))
				|| (wait.SharedOutgoing.Count == 0 && wait.JoinOutgoing.Count == 0);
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

	// A sub-process failure leaves the root's own ErrorDescription empty; RootId ties the sub-process rows to it. A
	// platform without RootId fails this read, which only loses the sub-process detail.
	private string ReadSubProcessError(string rootId, int timeoutMs) {
		try {
			JArray rows = Select(ClassicEntitySchemaQuery.Query("SysProcessLog",
				new JObject { [ErrorDescriptionColumn] = ClassicEntitySchemaQuery.Column(ErrorDescriptionColumn) },
				ClassicEntitySchemaQuery.Group(
					("byRoot", ClassicEntitySchemaQuery.Eq("RootId", rootId, GuidDataValueType)),
					("failed", ClassicEntitySchemaQuery.Eq("Status.Value", ErrorStatusValue.ToString(),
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
				("running", ClassicEntitySchemaQuery.Eq("Status.Value", RunningStatusValue.ToString(),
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
