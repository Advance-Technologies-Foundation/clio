using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Clio.Command.RuntimeVerification;

/// <summary>A record that appeared in a watched entity while a verified action ran.</summary>
/// <param name="Entity">Entity schema name.</param>
/// <param name="Id">Record id.</param>
/// <param name="Title">Value of the entity's primary display column, or <see langword="null"/> when it has none.</param>
public sealed record CreatedRecord(
	[property: JsonProperty("entity")]
	[property: System.Text.Json.Serialization.JsonPropertyName("entity")]
	string Entity,
	[property: JsonProperty("id")]
	[property: System.Text.Json.Serialization.JsonPropertyName("id")]
	string Id,
	[property: JsonProperty("title")]
	[property: System.Text.Json.Serialization.JsonPropertyName("title")]
	string Title) {

	/// <summary>The record's CreatedOn as DataService returned it (session time zone); orders the cleanup.</summary>
	[JsonIgnore]
	[System.Text.Json.Serialization.JsonIgnore]
	public string CreatedOn { get; init; }

	/// <summary>The contact in the record's CreatedBy; a cleanup deletes only the caller's own records.</summary>
	[JsonIgnore]
	[System.Text.Json.Serialization.JsonIgnore]
	public string CreatedById { get; init; }
}

/// <summary>A record a cleanup could not delete, with the reason.</summary>
public sealed record CleanupFailure(
	[property: JsonProperty("entity")]
	[property: System.Text.Json.Serialization.JsonPropertyName("entity")]
	string Entity,
	[property: JsonProperty("id")]
	[property: System.Text.Json.Serialization.JsonPropertyName("id")]
	string Id,
	[property: JsonProperty("error")]
	[property: System.Text.Json.Serialization.JsonPropertyName("error")]
	string Error);

/// <summary>What a cleanup deleted and what it could not.</summary>
public sealed class CleanupReport {

	/// <summary>Records deleted, in the order they were deleted.</summary>
	[JsonProperty("deleted")]
	[System.Text.Json.Serialization.JsonPropertyName("deleted")]
	public List<CreatedRecord> Deleted { get; set; } = [];

	/// <summary>Records still present after every pass, with the last refusal.</summary>
	[JsonProperty("failed")]
	[System.Text.Json.Serialization.JsonPropertyName("failed")]
	public List<CleanupFailure> Failed { get; set; } = [];

	/// <summary>
	/// Records left alone because nothing ties them to the action: on a shared environment another session - another
	/// user's, or the same login's - can create records in a watched entity during the same window, and a cleanup
	/// never deletes them.
	/// </summary>
	[JsonProperty("skipped")]
	[System.Text.Json.Serialization.JsonPropertyName("skipped")]
	public List<CreatedRecord> Skipped { get; set; } = [];
}

/// <summary>A process element a run is parked on.</summary>
public sealed record WaitingElement(
	[property: JsonProperty("caption")]
	[property: System.Text.Json.Serialization.JsonPropertyName("caption")]
	string Caption,
	[property: JsonProperty("type")]
	[property: System.Text.Json.Serialization.JsonPropertyName("type")]
	string Type);

/// <summary>
/// A message wait (an intermediate catch message event) of the process a run executes, with the elements whose
/// log rows show that a run reached it and that a run went past it. The platform logs no row for a message wait,
/// a message throw or a start event, so both are read from the elements around it.
/// </summary>
/// <param name="ElementUId">The wait's schema element UId, which its SysProcessElementLog rows carry as SchemaElementUId.</param>
/// <param name="Caption">The wait's caption, or its code when it has none.</param>
/// <param name="Incoming">
/// One chain per flow into the wait, nearest element first: the flow's source, then, while that source is a parallel
/// split or a message throw with one plain flow into it, that flow's source.
/// </param>
public sealed record MessageWait(Guid ElementUId, string Caption, IReadOnlyList<IReadOnlyList<Guid>> Incoming) {

	/// <summary>
	/// One chain per flow out of the wait, nearest element first: the flow's target, then, while that target is a
	/// message throw with one flow out of it, that flow's target. A row of a chain's nearest logged element means a run
	/// went past the wait.
	/// </summary>
	public IReadOnlyList<IReadOnlyList<Guid>> Outgoing { get; init; } = [];

	/// <summary>
	/// The ways out (chains as in <see cref="Outgoing"/>) that lead to an element another flow also reaches and that logs
	/// whenever any flow passes it - a plain element, an exclusive or inclusive merge; never a parallel join, which logs
	/// only once every branch into it has arrived. Their rows may come from that other flow, so they bound the
	/// departures from above but prove none.
	/// </summary>
	public IReadOnlyList<IReadOnlyList<Guid>> SharedOutgoing { get; init; } = [];

	/// <summary>
	/// The ways out that end at a parallel join another flow also reaches. The join writes a row only once every branch
	/// into it has arrived, so a row proves a departure; a missing row proves the run is still at the wait only when
	/// every other branch has already arrived at the join, as it may be waiting on one of them instead.
	/// </summary>
	public IReadOnlyList<JoinWayOut> JoinOutgoing { get; init; } = [];

	/// <summary>
	/// The process's start event, when an <see cref="Incoming"/> chain ends at it. Every run passes it exactly once
	/// and the platform logs no row for it, so a chain with no logged row before it counts one arrival.
	/// </summary>
	public Guid? RunStart { get; init; }

	/// <summary>
	/// Every gateway of the process. A gateway writes log rows only where gateways are logged (platform 8.3.4 and
	/// later, #RND-64267, behind the UseProcessGatewayLogging feature), so a gateway's missing row proves nothing until
	/// some gateway of the process has a row in this run.
	/// </summary>
	public IReadOnlyCollection<Guid> Gateways { get; init; } = [];

	/// <summary>
	/// The joins and exclusive merges an <see cref="Incoming"/> chain ends at, each with its own ways in. Where
	/// gateways are not shown to be logged, the run's arrivals at such a gateway are read from its ways in instead.
	/// </summary>
	public IReadOnlyList<GatewayWaysIn> IncomingGateways { get; init; } = [];
}

/// <summary>A parallel join or an exclusive merge on a message wait's way in, with the gateway's own ways in.</summary>
/// <param name="Gateway">The gateway's schema element UId.</param>
/// <param name="IsJoin">
/// A parallel join, passed once every way in has arrived; otherwise an exclusive merge, passed by each arrival.
/// </param>
/// <param name="WaysIn">
/// One chain per flow into the gateway, built as <see cref="MessageWait.Incoming"/> is; a flow only a choice takes gets
/// an empty chain, which shows no arrival.
/// </param>
/// <param name="RunStart">The process's start event, when one of <paramref name="WaysIn"/> ends at it.</param>
public sealed record GatewayWaysIn(Guid Gateway, bool IsJoin, IReadOnlyList<IReadOnlyList<Guid>> WaysIn,
	Guid? RunStart);

/// <summary>A way out of a message wait that ends at a parallel join, with the join's other ways in.</summary>
/// <param name="Chain">The way out, nearest element first, as in <see cref="MessageWait.Outgoing"/>; the join is last.</param>
/// <param name="OtherWaysIn">
/// One chain per other flow into the join, nearest element first, built as <see cref="MessageWait.Incoming"/> is. A
/// flow that only a choice takes gets an empty chain, which shows no arrival.
/// </param>
/// <param name="RunStart">The process's start event, when one of <paramref name="OtherWaysIn"/> ends at it.</param>
public sealed record JoinWayOut(IReadOnlyList<Guid> Chain, IReadOnlyList<IReadOnlyList<Guid>> OtherWaysIn,
	Guid? RunStart);

/// <summary>What the log shows about the message waits of a running run.</summary>
/// <param name="Parked">The waits the run is parked on, typed as the schema element type the log would carry.</param>
/// <param name="Unconfirmed">
/// The captions of waits the run reached and may still be parked on, whose departures the log cannot show: every way
/// out leads to an element another flow also reaches, and that element has rows enough to hide one, or to a parallel
/// join that may be waiting on another of its branches; or the deciding element is a gateway and no gateway of the
/// process has a row in this run to show that gateways are logged.
/// </param>
public sealed record MessageWaitReading(IReadOnlyList<WaitingElement> Parked, IReadOnlyList<string> Unconfirmed) {

	/// <summary>A reading that shows nothing.</summary>
	public static MessageWaitReading None { get; } = new([], []);
}

/// <summary>The state of one process run as its SysProcessLog row reports it.</summary>
/// <param name="Found">Whether the run's log row exists.</param>
/// <param name="StatusValue">SysProcessStatus.Value: 0 inactive, 1 running, 2 completed, 3 error, 4 cancelled, 5 cancelling.</param>
/// <param name="ErrorSummary">First line of the run's own ErrorDescription, or of a failed sub-process's.</param>
/// <param name="WaitingOn">Elements of the run still in the Running state.</param>
public sealed record ProcessRunState(
	bool Found,
	int? StatusValue,
	string ErrorSummary,
	IReadOnlyList<WaitingElement> WaitingOn) {

	/// <summary>Whether the status is final: completed, error or cancelled.</summary>
	public bool IsTerminal => StatusValue is 2 or 3 or 4;

	/// <summary>Why part of the state is missing (for example the waiting elements could not be read), or <see langword="null"/>.</summary>
	public string Note { get; init; }
}

/// <summary>Per-entity state captured before a verified action.</summary>
public sealed class EntityWatch {

	/// <summary>Entity schema name.</summary>
	public string Entity { get; init; }

	/// <summary>Primary display column, or <see langword="null"/>.</summary>
	public string TitleColumn { get; init; }

	/// <summary>Entities this entity's lookup columns reference; orders the cleanup.</summary>
	public IReadOnlyCollection<string> References { get; init; } = [];

	/// <summary>Newest CreatedOn before the action, as DataService returned it; <see langword="null"/> for an empty table.</summary>
	public string Baseline { get; init; }

	/// <summary>Ids already at or after <see cref="Baseline"/> before the action.</summary>
	public IReadOnlySet<string> KnownIds { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>Why the entity could not be watched; <see langword="null"/> when it is watched.</summary>
	public string Error { get; init; }
}

/// <summary>Everything captured before a verified action.</summary>
public sealed class WatchBaseline {

	/// <summary>One entry per watched entity, in the caller's order.</summary>
	public IReadOnlyList<EntityWatch> Entities { get; init; } = [];

	/// <summary>The calling user's contact id, or <see langword="null"/> when it could not be read.</summary>
	public string CurrentUserContactId { get; init; }
}

/// <summary>The records a watch found, and why some entities could not be read.</summary>
public sealed class WatchOutcome {

	/// <summary>Records created since the baseline, oldest first per entity.</summary>
	public List<CreatedRecord> Created { get; } = [];

	/// <summary>One line per entity that could not be watched or read in full.</summary>
	public List<string> Warnings { get; } = [];
}

/// <summary>The runtime-verification services run-process uses, grouped so its constructor stays small.</summary>
public interface IRunVerificationServices {

	/// <summary>Reads and cancels a process run.</summary>
	IProcessRunMonitor Monitor { get; }

	/// <summary>Diffs watched entities before and after a run.</summary>
	ICreatedRecordWatcher Watcher { get; }

	/// <summary>Deletes what a run created.</summary>
	ICreatedRecordCleaner Cleaner { get; }

	/// <summary>Ties the records that appeared in the window to the run, so a cleanup deletes only those.</summary>
	IRunRecordProvenance Provenance { get; }
}

internal sealed record RunVerificationServices(
	IProcessRunMonitor Monitor,
	ICreatedRecordWatcher Watcher,
	ICreatedRecordCleaner Cleaner,
	IRunRecordProvenance Provenance) : IRunVerificationServices;
