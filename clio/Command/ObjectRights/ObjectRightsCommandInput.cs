using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Common.ObjectRights;

namespace Clio.Command.ObjectRights;

/// <summary>How the destructive gate of an object-rights write ended.</summary>
internal enum ConfirmDecision {
	Approved,
	Cancelled,
	Refused
}

/// <summary>What the destructive gate of an object-rights write shows and says.</summary>
/// <param name="CommandName">The command, for the refusal.</param>
/// <param name="What">What changes, for the prompt: <c>object permissions</c>.</param>
/// <param name="Summary">The one-line summary of the change.</param>
/// <param name="Facts">The facts the operator approves.</param>
/// <param name="Cancelled">What is written when the user answers no.</param>
/// <param name="HasPreview">The command has a <c>--preview</c> dry run, which the refusal then suggests.</param>
internal sealed record ConfirmRequest(string CommandName, string What, string Summary, IEnumerable<string> Facts,
	string Cancelled, bool HasPreview = true);

/// <summary>A one-shot write that is sent only while the call's deadline still covers it.</summary>
/// <param name="Name">The step, for the message: <c>save</c>, <c>launch</c>.</param>
/// <param name="Needs">What needs the time, for the message: <c>the launch needs</c>.</param>
/// <param name="Requests">How many requests the step makes.</param>
/// <param name="Extra">Time the step needs beyond its requests, such as a publish.</param>
internal sealed record TimedStep(string Name, string Needs, int Requests, TimeSpan Extra = default);

/// <summary>
/// What a name the caller passed resolved to. <see cref="ByCode"/> is the read of the object with that code — not found
/// when no object has it, <see langword="null"/> when the name is not a schema identifier; <see cref="TitleMatches"/> are
/// the objects whose title the name is, looked up only when no object has the code.
/// </summary>
/// <param name="Code">The name as a schema identifier, or <see langword="null"/> when it is not one.</param>
/// <param name="ByCode">The read of the object with that code.</param>
/// <param name="TitleMatches">The objects whose title the name is; empty when an object has the code.</param>
internal sealed record ObjectNameResolution(string Code, ObjectRightsInfo ByCode,
	IReadOnlyList<ObjectTitleMatch> TitleMatches);

/// <summary>
/// The inputs and steps the object-rights commands share — <c>get-object-rights</c>, <c>set-object-rights</c>,
/// <c>set-default-record-rights</c>, <c>apply-default-record-rights</c> — so their validation and their messages cannot
/// drift apart.
/// </summary>
internal static class ObjectRightsCommandInput {

	/// <summary>
	/// Reads <c>--entity-schema-name</c> for the default-record-rights commands: required, trimmed, and a plain schema
	/// identifier. Only such a name is read or written: SQL Server ignores trailing spaces in the <c>SysSchema.Name</c>
	/// comparison, so a padded name would reach the table under a spelling the approval does not show exactly.
	/// </summary>
	/// <param name="raw">The name as the caller passed it.</param>
	/// <param name="logger">Where the refusal is written.</param>
	/// <param name="schemaName">The trimmed name, when valid.</param>
	/// <returns><see langword="true"/> when the name is a valid schema identifier.</returns>
	internal static bool TryReadSchemaName(string raw, ILogger logger, out string schemaName) {
		schemaName = null;
		if (string.IsNullOrWhiteSpace(raw)) {
			logger.WriteError("Error: --entity-schema-name is required.");
			return false;
		}
		if (!ObjectRightsSupport.TryNormalizeSchemaName(raw, out schemaName)) {
			logger.WriteError($"Error: --entity-schema-name '{ObjectRightsSupport.Display(raw)}' is not a schema name "
				+ "(letters, digits and '_' only).");
			return false;
		}
		return true;
	}

	/// <summary>
	/// Reads <c>--entity-schema-name</c>: required and trimmed. Whether it is a code or a title is decided by
	/// <see cref="TryResolveObjectName"/>, which reads only a schema identifier as a code
	/// (<see cref="ObjectRightsSupport.TryNormalizeSchemaName"/>).
	/// </summary>
	/// <param name="raw">The name as the caller passed it.</param>
	/// <param name="logger">Where the refusal is written.</param>
	/// <param name="named">The trimmed name, when one was given.</param>
	/// <returns><see langword="true"/> when a name was given.</returns>
	internal static bool TryReadObjectName(string raw, ILogger logger, out string named) {
		named = raw?.Trim();
		if (string.IsNullOrEmpty(named)) {
			logger.WriteError("Error: --entity-schema-name is required.");
			return false;
		}
		return true;
	}

	/// <summary>
	/// Resolves what the caller named. The code always wins: a schema identifier is read as a code first, and an object
	/// with that code — read, or taken to exist because its read failed — is never resolved by title. Otherwise the name
	/// is looked up as a title; text that is not a schema identifier is only ever a title. What to do with the title
	/// matches is each command's own policy.
	/// </summary>
	/// <param name="named">The trimmed name the caller passed.</param>
	/// <param name="readByCode">Reads the object with a code, the way the command reads it.</param>
	/// <param name="reader">The object-rights reader, for the title lookup.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <param name="logger">Where an error is written.</param>
	/// <param name="resolution">What the name resolved to.</param>
	/// <returns><see langword="false"/> when the title lookup failed, or when the name is neither a schema identifier
	/// nor any object's title; the error is written.</returns>
	internal static bool TryResolveObjectName(string named, Func<string, ObjectRightsInfo> readByCode,
		IObjectRightsReader reader, CreatioRequestOptions requestOptions, ILogger logger,
		out ObjectNameResolution resolution) {
		resolution = null;
		string code = ObjectRightsSupport.TryNormalizeSchemaName(named, out string normalized) ? normalized : null;
		ObjectRightsInfo byCode = code is null ? null : readByCode(code);
		if (byCode is { Found: true }) {
			resolution = new ObjectNameResolution(code, byCode, Array.Empty<ObjectTitleMatch>());
			return true;
		}
		IReadOnlyList<ObjectTitleMatch> matches;
		// A lookup the service fails is reported as a failure, never as "no object has this title" — and when the name is
		// a code no object has, the failure says that too, so a typo is not taken for a passing fault.
		try {
			matches = reader.FindObjectsByTitle(named, requestOptions) ?? Array.Empty<ObjectTitleMatch>();
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			string lookup = $"the lookup of the objects titled '{ObjectRightsSupport.Display(named)}' failed: "
				+ ObjectRightsSupport.DisplayFailure(ex);
			logger.WriteError(code is null
				? $"Error: {lookup}"
				: $"Error: no object has the code '{code}', and {lookup}");
			return false;
		}
		if (code is null && matches.Count == 0) {
			logger.WriteError($"Error: --entity-schema-name '{ObjectRightsSupport.Display(named)}' is not an object code "
				+ "(letters, digits and '_' only), and no object has it as its title.");
			return false;
		}
		resolution = new ObjectNameResolution(code, byCode, matches);
		return true;
	}

	/// <summary>
	/// The read commands' policy for a name (<see cref="TryResolveObjectName"/> owns the code-first rule): when no object
	/// has the code, the one object with that title is read, and several are refused with the candidates, so the read
	/// never guesses between them. An object with the code that is not found is returned like any object that is not
	/// found, for the caller to report.
	/// </summary>
	/// <param name="named">The trimmed name the caller passed.</param>
	/// <param name="readByCode">Reads the object with a code, the way the command reads it.</param>
	/// <param name="reader">The object-rights reader, for the title lookup.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <param name="logger">Where an error is written.</param>
	/// <param name="code">The code of the object read.</param>
	/// <param name="info">The object as read.</param>
	/// <param name="byTitle">The object was found by its title.</param>
	/// <returns><see langword="false"/> after writing the error.</returns>
	internal static bool TryReadNamedObject(string named, Func<string, ObjectRightsInfo> readByCode,
		IObjectRightsReader reader, CreatioRequestOptions requestOptions, ILogger logger, out string code,
		out ObjectRightsInfo info, out bool byTitle) {
		code = null;
		info = null;
		byTitle = false;
		if (!TryResolveObjectName(named, readByCode, reader, requestOptions, logger,
				out ObjectNameResolution resolution)) {
			return false;
		}
		if (resolution.TitleMatches.Count == 0) {
			code = resolution.Code;
			info = resolution.ByCode;
			return true;
		}
		if (resolution.TitleMatches.Count > 1) {
			logger.WriteError($"Error: {NotACode(named, resolution.TitleMatches)}. Re-run with the exact code.");
			return false;
		}
		code = resolution.TitleMatches[0].Name;
		info = readByCode(code);
		byTitle = true;
		return true;
	}

	/// <summary>
	/// Reads an optional SysAdminUnit id filter (<c>--grantee</c>, <c>--author</c>): omitted means "every role"; a given
	/// one must be a non-empty GUID.
	/// </summary>
	/// <param name="raw">The value as the caller passed it.</param>
	/// <param name="filter">The id, or <see langword="null"/> when omitted.</param>
	/// <returns><see langword="false"/> when a value was given that is not a non-empty GUID.</returns>
	internal static bool TryParseUnitFilter(string raw, out Guid? filter) {
		filter = null;
		if (string.IsNullOrWhiteSpace(raw)) {
			return true;
		}
		if (!Guid.TryParse(raw, out Guid parsed) || parsed == Guid.Empty) {
			return false;
		}
		filter = parsed;
		return true;
	}

	/// <summary>
	/// States that <paramref name="named"/> is a title, naming the object(s) it belongs to by their code:
	/// <c>'Creatio functionality' is not an object code: it is the title of Feature</c>.
	/// </summary>
	/// <param name="named">The name the caller passed.</param>
	/// <param name="matches">The objects whose title it is; at least one.</param>
	/// <returns>The display-safe clause.</returns>
	internal static string NotACode(string named, IReadOnlyList<ObjectTitleMatch> matches) =>
		$"'{ObjectRightsSupport.Display(named)}' is not an object code: it is the title of "
		+ (matches.Count == 1
			? matches[0].Name
			: $"{matches.Count} objects: {ObjectRightsSupport.FormatTitleMatches(matches)}");

	/// <summary>
	/// The request options built from a remote command's timeout and retry arguments and, for a caller bounded by a
	/// deadline (MCP), the time the whole call may take, which starts now.
	/// </summary>
	/// <param name="options">The command's options.</param>
	/// <param name="callBudget">The time every request of the call may take together; <see langword="null"/>: no limit
	/// beyond each request's timeout.</param>
	/// <param name="clock">The clock the deadline is measured on; <see langword="null"/>: the system clock.</param>
	/// <returns>The request options for the service calls.</returns>
	internal static CreatioRequestOptions RequestOptions(RemoteCommandOptions options, TimeSpan? callBudget = null,
		TimeProvider clock = null) => new() {
		TimeOut = options.TimeOut, MaxAttempts = options.MaxAttempts, RetryDelay = options.RetryDelay,
		Deadline = callBudget is { } budget ? new RequestDeadline(budget, clock ?? TimeProvider.System) : null
	};

	/// <summary>
	/// Resolves a role or user id to its name. The id must exist: changing rights for an unknown id would write a row
	/// for a principal nobody holds and still report the change as done.
	/// </summary>
	/// <param name="lookup">The SysAdminUnit lookup.</param>
	/// <param name="id">The SysAdminUnit id.</param>
	/// <param name="argumentName">What the id is in the call, for the messages: <c>grantee</c> or <c>author</c>.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <param name="logger">Where the refusal is written.</param>
	/// <param name="name">The name, when found.</param>
	/// <returns><see langword="true"/> when the id names an existing role or user.</returns>
	internal static bool TryResolveUnitName(IGranteeLookup lookup, Guid id, string argumentName,
		CreatioRequestOptions requestOptions, ILogger logger, out string name) {
		try {
			name = lookup.ResolveGranteeName(id, requestOptions);
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			name = null;
			logger.WriteError($"Error: could not check {argumentName} {id}: {ObjectRightsSupport.DisplayFailure(ex)}");
			return false;
		}
		if (name is null) {
			logger.WriteError($"Error: {argumentName} {id} was not found in SysAdminUnit. Nothing was changed — pass the id of an "
				+ "existing role or user.");
			return false;
		}
		return true;
	}

	/// <summary>
	/// Whether the call's deadline leaves time for the save AND the read-back after it: a save that started later could
	/// still be in flight — or unverified — when the caller's deadline ends the call, and its outcome would then be lost.
	/// Refused before anything is sent, so nothing has changed.
	/// </summary>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="schemaName">The object, for the message.</param>
	/// <param name="logger">Where the refusal is written.</param>
	/// <returns><see langword="true"/> when the save may be sent.</returns>
	internal static bool HasTimeToSave(CreatioRequestOptions requestOptions, string schemaName, ILogger logger) =>
		HasTimeFor(requestOptions, schemaName, new TimedStep("save", "the save and the read-back need", Requests: 2),
			() => "nothing was changed", logger);

	/// <summary>
	/// Whether the call's deadline leaves time for the requests of <paramref name="step"/>, of at most one timeout each.
	/// A one-shot write started later could still be in flight when the caller's deadline ends the call, and its
	/// outcome would then be unknown, so it is refused before anything is sent.
	/// </summary>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="schemaName">The object, for the message.</param>
	/// <param name="step">The step to send.</param>
	/// <param name="outcome">Says what the refusal leaves: <c>nothing was changed</c>. It runs only on a refusal, so it
	/// may read the site.</param>
	/// <param name="logger">Where the refusal is written.</param>
	/// <returns><see langword="true"/> when the step may be sent.</returns>
	internal static bool HasTimeFor(CreatioRequestOptions requestOptions, string schemaName, TimedStep step,
		Func<string> outcome, ILogger logger) {
		if (requestOptions.Deadline is not { } deadline) {
			return true;
		}
		TimeSpan needed = TimeSpan.FromMilliseconds((double)step.Requests * requestOptions.TimeOut) + step.Extra;
		if (deadline.Remaining >= needed) {
			return true;
		}
		logger.WriteError($"Error: '{schemaName}': the reads before the {step.Name} took most of the call's time limit "
			+ $"of {deadline.Budget.TotalSeconds:0} s: {deadline.Remaining.TotalSeconds:0} s are left, and {step.Needs} "
			+ $"up to {needed.TotalSeconds:0} s. The {step.Name} was not sent — {outcome()}. Re-run the call.");
		return false;
	}

	/// <summary>
	/// The destructive gate, mirroring other destructive clio commands: <c>--confirm</c> applies without a prompt;
	/// without it an interactive run asks y/n, and a non-interactive run refuses (rather than silently applying). On MCP
	/// the host approval is the gate and the tool passes <c>--confirm</c>.
	/// </summary>
	/// <param name="confirm">The caller passed <c>--confirm</c>.</param>
	/// <param name="console">The console to prompt on.</param>
	/// <param name="logger">Where the prompt and the refusal are written.</param>
	/// <param name="request">What the gate shows and says.</param>
	/// <returns>Whether to apply, the user cancelled, or the run was refused.</returns>
	internal static ConfirmDecision Confirm(bool confirm, IInteractiveConsole console, ILogger logger,
		ConfirmRequest request) {
		if (confirm) {
			return ConfirmDecision.Approved;
		}
		if (!console.IsInteractive) {
			logger.WriteError($"Error: {request.CommandName} is destructive and needs confirmation. Re-run with --confirm "
				+ $"to apply the change{(request.HasPreview ? " (or --preview to see it first)" : "")}: {request.Summary}");
			return ConfirmDecision.Refused;
		}
		logger.WriteWarning($"About to change {request.What}: {request.Summary}");
		foreach (string fact in request.Facts) {
			logger.WriteWarning($"  {fact}");
		}
		if (!console.Prompt("Apply this change?")) {
			logger.WriteInfo(request.Cancelled);
			return ConfirmDecision.Cancelled;
		}
		return ConfirmDecision.Approved;
	}

	/// <summary>
	/// Reads the columns of <paramref name="schemaName"/> from the merged entity schema (every package layer, inherited
	/// columns included), for the column-rights commands, which get a column's UId from the service and are given its
	/// code. The read gets what is left of the call's budget; once it is spent the columns are not read.
	/// </summary>
	/// <param name="columnManager">The entity schema reader.</param>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="columns">The columns with a UId and a code; empty when the read failed.</param>
	/// <param name="error">Why the columns were not read; <see langword="null"/> on success.</param>
	/// <returns><see langword="false"/> when the columns could not be read.</returns>
	internal static bool TryReadSchemaColumns(IRemoteEntitySchemaColumnManager columnManager, string schemaName,
		CreatioRequestOptions requestOptions, out IReadOnlyList<EntitySchemaPropertyColumnInfo> columns,
		out string error) {
		columns = Array.Empty<EntitySchemaPropertyColumnInfo>();
		error = null;
		int timeout;
		try {
			if (requestOptions.Deadline is { IsSpent: true }) {
				error = "the call's time limit is spent";
				return false;
			}
			timeout = requestOptions.ForNextRequest().TimeOut;
		}
		catch (TimeoutException) {
			error = "the call's time limit is spent";
			return false;
		}
		EntitySchemaPropertiesInfo schema;
		// Only the service call is guarded: a failure in the code that works on its result is a bug, not a service failure.
		try {
			schema = columnManager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
				SchemaName = schemaName, RuntimeReadTimeoutMilliseconds = timeout
			});
		}
		catch (Exception ex) when (ex is EntitySchemaDesignerException || ObjectRightsSupport.IsServiceFailure(ex)) {
			error = ObjectRightsSupport.DisplayFailure(ex);
			return false;
		}
		columns = (schema?.Columns ?? Array.Empty<EntitySchemaPropertyColumnInfo>())
			.Where(entry => entry.UId != Guid.Empty && !string.IsNullOrWhiteSpace(entry.Name))
			.ToArray();
		return true;
	}

	/// <summary>
	/// Takes the object's write lease (<see cref="IAdministratedObjectWriteLease"/>) for a write that is not a preview, so
	/// the saves of every writer of one object — set-object-rights, set-default-record-rights, set-column-rights — run one
	/// at a time. Each writer takes it after its confirmation prompt (never across it) and holds it over its fresh read,
	/// its save and its read-back. A name that is not a code takes no lease. When no lock folder can be used, the write
	/// goes on without the lease and a warning says so: the fresh read right before the save still refuses a change made
	/// since the plan.
	/// </summary>
	/// <param name="lease">The lease.</param>
	/// <param name="named">The object as the caller named it.</param>
	/// <param name="preview">The call writes nothing: no lease is taken.</param>
	/// <param name="logger">Where a refusal is written.</param>
	/// <param name="held">The lease to dispose after the read-back; a no-op one when none is needed.</param>
	/// <returns><see langword="false"/> after writing why another call holds the lease.</returns>
	internal static bool TryTakeWriteLease(IAdministratedObjectWriteLease lease, string named, bool preview,
		ILogger logger, out IDisposable held) {
		held = NoLease.Instance;
		if (preview || !ObjectRightsSupport.TryNormalizeSchemaName(named, out string code)) {
			return true;
		}
		try {
			held = lease.Acquire(code);
			if (held is UnheldLease unheld) {
				logger.WriteWarning($"Warning: no lock folder could be used ({unheld.Reason}): this write runs without the "
					+ "object's lease, so a parallel write of the object by clio is not kept out; the read right before the "
					+ "save still refuses a change made since the plan.");
			}
			return true;
		}
		catch (InvalidOperationException ex) {
			logger.WriteError($"Error: {ex.Message}");
			held = null;
			return false;
		}
	}

	/// <summary>
	/// The object's three switches and its schema UId that differ between <paramref name="before"/> and
	/// <paramref name="fresh"/>, as clauses: <c>column permissions are ON (were OFF)</c>.
	/// </summary>
	/// <param name="before">The object as the plan read it.</param>
	/// <param name="fresh">The object read again.</param>
	/// <returns>The changes; empty when none.</returns>
	internal static List<string> SwitchesChanged(ObjectRightsInfo before, ObjectRightsInfo fresh) {
		List<string> changed = new();
		AddIfChanged(changed, "column", before.AdministratedByColumns, fresh.AdministratedByColumns);
		AddIfChanged(changed, "operation", before.AdministratedByOperations, fresh.AdministratedByOperations);
		AddIfChanged(changed, "record", before.AdministratedByRecords, fresh.AdministratedByRecords);
		if (fresh.SchemaUId != before.SchemaUId) {
			changed.Add($"the schema UId is {fresh.SchemaUId} (was {before.SchemaUId})");
		}
		return changed;
	}

	/// <summary>
	/// Reads the object again right before the save, under the write lease, and refuses when any of its three switches,
	/// its schema UId or the layer the call writes changed since the plan read it — in the designer while the prompt was
	/// open, say: the plan and its preview describe the object as it was. The save goes out from the object read here,
	/// with the switches <see cref="TryReadSwitchesToSend"/> reads.
	/// </summary>
	/// <param name="reader">The object-rights reader.</param>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="label">The object as the output names it.</param>
	/// <param name="before">The object as the plan read it.</param>
	/// <param name="layer">What the call writes, for the message: <c>the operation rows</c>.</param>
	/// <param name="layerChanged">Whether that layer differs between the plan's read and the fresh one.</param>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="logger">Where a refusal is written.</param>
	/// <param name="fresh">The object read again.</param>
	/// <returns><see langword="false"/> after writing why nothing is saved.</returns>
	internal static bool TryReadFresh(IObjectRightsReader reader, string schemaName, string label, ObjectRightsInfo before,
		string layer, Func<ObjectRightsInfo, bool> layerChanged, CreatioRequestOptions requestOptions, ILogger logger,
		out ObjectRightsInfo fresh) {
		fresh = reader.GetObjectRights(schemaName, requestOptions);
		if (!fresh.IsRead) {
			logger.WriteError($"Error: '{schemaName}' could not be read again before the save: {fresh.FailureReason}. "
				+ "Nothing was changed.");
			return false;
		}
		List<string> changed = SwitchesChanged(before, fresh);
		if (layerChanged(fresh)) {
			changed.Add($"{layer} changed");
		}
		return UnchangedSincePlan(label, changed, logger);
	}

	// Writes the changes as the refusal; true when there is none.
	private static bool UnchangedSincePlan(string label, List<string> changed, ILogger logger) {
		if (changed.Count == 0) {
			return true;
		}
		logger.WriteError($"Error: {label} changed after the call read it ({string.Join("; ", changed)}): another "
			+ "client changed the object. Nothing was changed: re-run the call to plan on the object as it is now.");
		return false;
	}

	/// <summary>
	/// Reads the three permission switches the object runs with. The rights service can list another value: it takes the
	/// switches from one package layer of the object, not always the one that applies.
	/// </summary>
	/// <param name="reader">The runtime schema reader.</param>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="running">The running switches; <see langword="null"/> when the read failed.</param>
	/// <param name="error">Why the switches were not read; <see langword="null"/> on success.</param>
	/// <returns><see langword="false"/> when the switches could not be read.</returns>
	internal static bool TryReadRunningSwitches(IRuntimeEntitySchemaReader reader, string schemaName,
		CreatioRequestOptions requestOptions, out ObjectPermissionSwitches running, out string error) {
		running = null;
		error = null;
		RuntimeEntitySchemaResult schema;
		// Only the service call is guarded, as in TryReadSchemaColumns.
		try {
			schema = reader.GetByName(schemaName, requestOptions.ForNextRequest().TimeOut);
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			error = ObjectRightsSupport.DisplayFailure(ex);
			return false;
		}
		if (schema is not {
				AdministratedByOperations: { } operations,
				AdministratedByColumns: { } columns,
				AdministratedByRecords: { } records
			}) {
			error = "the site's answer does not contain all three";
			return false;
		}
		running = new ObjectPermissionSwitches(operations, columns, records);
		return true;
	}

	/// <summary>
	/// Reads the switches the object runs with and returns the object with them, which is what a call plans on: a plan
	/// from the listed switches would describe rows as deciding access while their layer is off, or the reverse.
	/// </summary>
	/// <param name="reader">The runtime schema reader.</param>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="label">The object as the output names it.</param>
	/// <param name="listed">The object as the rights service lists it.</param>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="logger">Where a refusal is written.</param>
	/// <param name="running">The object with the switches it runs with; <see langword="null"/> when they were not
	/// read.</param>
	/// <returns><see langword="false"/> after writing why nothing is planned or saved.</returns>
	internal static bool TryReadAsRunning(IRuntimeEntitySchemaReader reader, string schemaName, string label,
		ObjectRightsInfo listed, CreatioRequestOptions requestOptions, ILogger logger, out ObjectRightsInfo running) {
		if (TryReadRunningSwitches(reader, schemaName, requestOptions, out ObjectPermissionSwitches switches,
				out string error)) {
			running = listed.RunningWith(switches);
			return true;
		}
		running = null;
		logger.WriteError($"Error: the permission switches {label} runs with could not be read: {error}. The call plans on "
			+ "them and a save sends them, so nothing was changed.");
		return false;
	}

	/// <summary>
	/// The switches the rights service lists with another value than the object runs with, as a fact for the preview and
	/// the result; <see langword="null"/> when there is none.
	/// </summary>
	/// <param name="listed">The object as the rights service lists it.</param>
	/// <param name="running">The object with the switches it runs with.</param>
	/// <returns>The fact, or <see langword="null"/>.</returns>
	internal static string DescribeListedOtherwise(ObjectRightsInfo listed, ObjectRightsInfo running) {
		List<string> differences = new();
		AddIfListedOtherwise(differences, "operation", listed.AdministratedByOperations, running.AdministratedByOperations);
		AddIfListedOtherwise(differences, "column", listed.AdministratedByColumns, running.AdministratedByColumns);
		AddIfListedOtherwise(differences, "record", listed.AdministratedByRecords, running.AdministratedByRecords);
		return differences.Count == 0
			? null
			: "The object runs with other permission switches than the rights service lists (get-object-rights and "
				+ $"get-column-rights show the listed ones): {string.Join(", ", differences)}. This call goes by the running "
				+ "values, and a save sends them for every switch the call does not turn.";
	}

	// A switch the service's answer does not carry is not listed at all, so there is nothing to compare.
	private static void AddIfListedOtherwise(List<string> differences, string layer, bool? listed, bool? running) {
		if (listed is not null && listed != running) {
			differences.Add($"{layer} permissions are {OnOff(running)}, listed {OnOff(listed)}");
		}
	}

	/// <summary>
	/// Reads the running switches again right before a save, and refuses when one changed since the plan.
	/// <c>SaveAdministratedObject</c> carries all three and the platform applies each one it is sent, so a call sends
	/// these values for every switch it does not turn.
	/// </summary>
	/// <param name="reader">The runtime schema reader.</param>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="label">The object as the output names it.</param>
	/// <param name="before">The object the plan was made on, from <see cref="TryReadAsRunning"/>.</param>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="logger">Where a refusal is written.</param>
	/// <param name="running">The switches to send; <see langword="null"/> when nothing is saved.</param>
	/// <returns><see langword="false"/> after writing why nothing is saved.</returns>
	internal static bool TryReadSwitchesToSend(IRuntimeEntitySchemaReader reader, string schemaName, string label,
		ObjectRightsInfo before, CreatioRequestOptions requestOptions, ILogger logger,
		out ObjectPermissionSwitches running) {
		running = null;
		if (!TryReadAsRunning(reader, schemaName, label, before, requestOptions, logger, out ObjectRightsInfo now)
			|| !UnchangedSincePlan(label, SwitchesChanged(before, now), logger)) {
			return false;
		}
		running = RunningSwitches(now);
		return true;
	}

	private static ObjectPermissionSwitches RunningSwitches(ObjectRightsInfo running) =>
		new(running.AdministratedByOperations, running.AdministratedByColumns == true, running.AdministratedByRecords);

	/// <summary>The switches after a save: those it sent and those the object runs with then.</summary>
	/// <param name="Sent">The switches the save sent.</param>
	/// <param name="Running">The switches read after it; <see langword="null"/> when they were not read.</param>
	/// <param name="Error">Why they were not read; <see langword="null"/> when they were.</param>
	internal sealed record SwitchesReadBack(ObjectPermissionSwitches Sent, ObjectPermissionSwitches Running, string Error) {

		/// <summary>
		/// The object read back, with the switches to compare with the plan: those it runs with, or those sent when the
		/// running ones were not read (the warning says so). The switch the call turns must also be what the rights
		/// service lists, so one listed otherwise stays as listed.
		/// </summary>
		/// <param name="actual">The object as the rights service lists it after the save.</param>
		/// <param name="turned">The switch the call turns; <see langword="null"/> for none.</param>
		/// <returns>The object to compare with the plan.</returns>
		public ObjectRightsInfo Of(ObjectRightsInfo actual, ObjectPermissionSwitch? turned) {
			ObjectRightsInfo running = actual.RunningWith(Running ?? Sent);
			return turned switch {
				ObjectPermissionSwitch.Operations when actual.AdministratedByOperations != Sent.Operations =>
					running with { AdministratedByOperations = actual.AdministratedByOperations },
				ObjectPermissionSwitch.Columns when actual.AdministratedByColumns != Sent.Columns =>
					running with { AdministratedByColumns = actual.AdministratedByColumns },
				ObjectPermissionSwitch.Records when actual.AdministratedByRecords != Sent.Records =>
					running with { AdministratedByRecords = actual.AdministratedByRecords },
				_ => running
			};
		}
	}

	/// <summary>Reads, after a save, the switches the object runs with.</summary>
	/// <param name="reader">The runtime schema reader.</param>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="before">The object the plan was made on.</param>
	/// <param name="sent">The switches the save sent.</param>
	/// <param name="requestOptions">The request options of the read-back.</param>
	/// <returns>The switches sent and read; a failed read is in <see cref="SwitchesReadBack.Error"/>.</returns>
	internal static SwitchesReadBack ReadSwitchesBack(IRuntimeEntitySchemaReader reader, string schemaName,
		ObjectRightsInfo before, ObjectPermissionSwitches sent, CreatioRequestOptions requestOptions) =>
		TryReadRunningSwitches(reader, schemaName, requestOptions, out ObjectPermissionSwitches running, out string error)
			? new SwitchesReadBack(sent, RunningSwitches(before.RunningWith(running)), null)
			: new SwitchesReadBack(sent, null, error);

	/// <summary>
	/// Warns, after the call's own result, about a switch the call does not change that the object runs with another
	/// value for than the save sent, and about a check that could not run.
	/// </summary>
	/// <param name="label">The object as the output names it.</param>
	/// <param name="switches">The switches sent and read back.</param>
	/// <param name="reported">The switch the call's own result covers, left out here; <see langword="null"/> for
	/// none.</param>
	/// <param name="logger">Where the warning is written.</param>
	internal static void WarnIfOtherSwitchesMoved(string label, SwitchesReadBack switches,
		ObjectPermissionSwitch? reported, ILogger logger) {
		if (switches.Running is not { } running) {
			logger.WriteWarning($"Warning: {label}: the permission switches the object runs with could not be read back "
				+ $"({switches.Error}), so whether they are as the save sent them was not checked.");
			return;
		}
		ObjectPermissionSwitches sent = switches.Sent;
		List<string> moved = new();
		if (reported != ObjectPermissionSwitch.Columns) {
			AddIfChanged(moved, "column", sent.Columns, running.Columns);
		}
		if (reported != ObjectPermissionSwitch.Operations) {
			AddIfChanged(moved, "operation", sent.Operations, running.Operations);
		}
		if (reported != ObjectPermissionSwitch.Records) {
			AddIfChanged(moved, "record", sent.Records, running.Records);
		}
		if (moved.Count > 0) {
			logger.WriteWarning($"Warning: {label}: after the save, {string.Join("; ", moved)}. This call did not change "
				+ "them: it sent them as they were right before the save. Another client or a publish of the object may "
				+ "have changed them since. Check the object with get-object-rights and get-column-rights.");
		}
	}

	private static void AddIfChanged(List<string> changed, string layer, bool? was, bool? now) {
		if (now != was) {
			changed.Add($"{layer} permissions are {OnOff(now)} (were {OnOff(was)})");
		}
	}

	private static string OnOff(bool? value) => value switch { true => "ON", false => "OFF", null => "UNKNOWN" };

	private sealed class NoLease : IDisposable {
		public static readonly NoLease Instance = new();
		public void Dispose() { }
	}

	/// <summary>
	/// The number of existing records of <paramref name="schemaName"/> as a fact for the output — what a user needs to
	/// decide whether, and when, to apply the default record rules to them. A failed count is reported, never thrown:
	/// it never fails the call.
	/// </summary>
	/// <param name="counter">The record counter.</param>
	/// <param name="schemaName">The object.</param>
	/// <param name="requestOptions">The call's request options.</param>
	/// <param name="count">The number of records, when counted.</param>
	/// <returns><c>N existing record(s), counted under the calling account</c>, or why they were not counted.</returns>
	internal static string DescribeRecordCount(IObjectRecordCounter counter, string schemaName,
		CreatioRequestOptions requestOptions, out long? count) {
		try {
			count = counter.CountRecords(schemaName, requestOptions);
			return $"{count} existing record(s), counted under the calling account";
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex) || ex is TimeoutException) {
			count = null;
			return $"existing records not counted ({ObjectRightsSupport.DisplayFailure(ex)})";
		}
	}
}
