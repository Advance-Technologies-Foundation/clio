using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Common.ObjectRights;
using CommandLine;

namespace Clio.Command.ObjectRights;

/// <summary>
/// Options of <c>set-object-rights</c>: grant or revoke one role's operation permissions on one object, move or remove
/// that role's row, or turn the object's operation permissions on or off alone.
/// </summary>
[Verb("set-object-rights", HelpText =
	"Grant or revoke object operation permissions (read/create/edit/delete) for one role on one object, move or remove "
	+ "that role's row, or turn the object's operation permissions on or off (destructive)")]
public class SetObjectRightsOptions : RemoteCommandOptions {

	/// <summary>The object whose operation permissions change, by its code (entity schema name).</summary>
	[Option("entity-schema-name", Required = true, HelpText =
		"Object whose operation permissions are changed, by its code (entity schema name). One object per call. A title "
		+ "is refused, naming the code it belongs to; the output shows the object's title next to its code.")]
	public string EntitySchemaName { get; set; }

	/// <summary>
	/// The SysAdminUnit id of the role or user whose row changes. Required for a grant or revoke; not given when the call
	/// only turns operation permissions on or off.
	/// </summary>
	[Option("grantee", Required = false, HelpText =
		"SysAdminUnit id (organizational/functional role or user) to grant/revoke. Names are not unique — pass the id. "
		+ "Required for a grant or revoke; not given with --disable-operation-permissions, or with "
		+ "--enable-operation-permissions alone.")]
	public string Grantee { get; set; }

	/// <summary>
	/// Comma-separated operations to grant or revoke. Required for a grant or revoke: no operation is granted by default.
	/// </summary>
	[Option("operations", Required = false, HelpText =
		"Comma-separated operations to grant or revoke: read,create,edit,delete. Required for a grant or revoke - no "
		+ "operation is granted by default. Not given with --disable-operation-permissions, or with "
		+ "--enable-operation-permissions alone.")]
	public string Operations { get; set; }

	/// <summary>Revoke the operations instead of granting them.</summary>
	[Option("revoke", Required = false, HelpText =
		"Revoke the operations named in --operations instead of granting them. The role's row is kept, with those "
		+ "operations cleared, as a deny: a revoke never removes the row (--remove-row does).")]
	public bool Revoke { get; set; }

	/// <summary>Move the grantee's row to this position, 0 the highest; a call of its own.</summary>
	[Option("position", Required = false, HelpText =
		"Move the grantee's row to this position, 0 the highest priority. The other rows keep their relative order and "
		+ "are renumbered 0..n-1, as the Object permissions designer does. A call of its own, with --grantee: not with "
		+ "--operations, --revoke, --above, --remove-row or a switch flag.")]
	public int? Position { get; set; }

	/// <summary>Move the grantee's row directly above the row of this role; a call of its own.</summary>
	[Option("above", Required = false, HelpText =
		"Move the grantee's row directly above the row of this role (SysAdminUnit id), which must have exactly one row "
		+ "on the object; for example above All employees, so that the grantee's row decides first for its members. A "
		+ "call of its own, like --position.")]
	public string Above { get; set; }

	/// <summary>Remove the grantee's row; a call of its own.</summary>
	[Option("remove-row", Required = false, HelpText =
		"Remove the grantee's row. Its members are then decided by the next matching row (often All employees), which "
		+ "can WIDEN their access - unlike --revoke, which keeps the row as a deny. Refused when no row would grant any "
		+ "operation on an object that uses operation permissions. A call of its own, like --position.")]
	public bool RemoveRow { get; set; }

	/// <summary>Turn the object's operation permissions on: with a grant, or alone.</summary>
	[Option("enable-operation-permissions", Required = false, HelpText =
		"Turn the object's operation permissions ON; from then on its rows decide who can reach it. With a grant "
		+ "(--grantee, --operations) it lets the grant turn them on; alone it turns them on with the stored rows as they "
		+ "are. Either way the All employees row is kept, or added with read/create/edit/delete when the object has "
		+ "stored rows but none for All employees. The switch is also stored in the object's schema layer in the package "
		+ "the rows are bound to, which must hold that schema, and the configuration is published (can take minutes). "
		+ "Without this, a grant on an object that does not use operation permissions is refused.")]
	public bool EnableOperationPermissions { get; set; }

	/// <summary>
	/// Make the named operations the grantee's alone: its row moves to position 0 and every other row has them cleared.
	/// A grant only.
	/// </summary>
	[Option("exclusive", Required = false, HelpText =
		"With a grant: make the named operations the grantee's ALONE. Its row moves to position 0 and every other row "
		+ "(All employees included) has those operations cleared, kept as a deny, so no row above it grants them to "
		+ "everyone. Its row then decides every operation for its members: they get exactly that row's operations. Without it a grant only adds or changes the grantee's row, and a broader "
		+ "row above it (an enabling grant keeps All employees with every operation at the top) still decides first. "
		+ "Not with --revoke, a row move or --disable-operation-permissions.")]
	public bool Exclusive { get; set; }

	/// <summary>Turn the object's operation permissions off; a call of its own that changes no row.</summary>
	[Option("disable-operation-permissions", Required = false, HelpText =
		"Turn the object's operation permissions OFF, keeping every row as it is, operations included: the object "
		+ "becomes available to ALL internal users, and the rows apply again if operation permissions are turned back "
		+ "on. Stored in the object's schema like --enable-operation-permissions. A call of its own: not with "
		+ "--grantee, --operations or --revoke.")]
	public bool DisableOperationPermissions { get; set; }

	/// <summary>The package the object's operation permission rows are bound to; blank for the object's own package.</summary>
	[Option("package", Required = false, HelpText =
		"Package the object's operation permission rows are bound to, so they install with it on another site. Default: "
		+ "the package of the object's schema, or the CurrentPackageId package when that one is locked. A named package "
		+ "that does not exist or is locked is refused before any write. "
		+ "After every successful call the binding SysEntitySchemaOperationRight_<object code> holds exactly the rows "
		+ "stored for the object, in priority order.")]
	public string Package { get; set; }

	/// <summary>Apply the change without a prompt.</summary>
	[Option("confirm", Required = false, HelpText =
		"Confirm the destructive change without a prompt (required in non-interactive runs)")]
	public bool Confirm { get; set; }

	/// <summary>Write nothing; show what the call would change.</summary>
	[Option("preview", Required = false, HelpText =
		"Write nothing: show what the call would change, the rows it affects, and whether it would be refused")]
	public bool Preview { get; set; }

	/// <summary>
	/// The time the whole call may take, for a caller whose answer is bounded by a deadline (MCP); not a CLI option.
	/// Every request gets at most what is left of it, and the save is sent only while there is time left for it and
	/// for the read-back. <see langword="null"/>: no limit beyond each request's timeout.
	/// </summary>
	internal TimeSpan? CallBudget { get; set; }

	/// <summary>
	/// Marks the call's point of no return for a caller that can cancel it (MCP); not a CLI option. A call cancelled
	/// before it sends its first write changes nothing. <see langword="null"/>: the call is not cancelled.
	/// </summary>
	internal ObjectRightsWriteGate WriteGate { get; set; }

	/// <summary>
	/// What the call did on the site and to the package, filled while it runs, for a caller that answers them apart
	/// from the exit code (MCP); not a CLI option.
	/// </summary>
	internal ObjectRightsCallReport Report { get; } = new();
}

/// <summary>
/// The point after which a set-object-rights call writes. The call passes it just before its first write, and only
/// while its caller has not cancelled; a caller that cancelled asks it whether writing had started, so it can say
/// truthfully whether anything changed. Checking the token and marking the start under one lock means a cancel is
/// either seen by the call (nothing is written) or comes after the start (the work goes on).
/// </summary>
/// <param name="cancellation">The caller's cancellation token.</param>
public sealed class ObjectRightsWriteGate(System.Threading.CancellationToken cancellation) {
	private readonly object _sync = new();
	private bool _started;

	/// <summary>Marks the start of writing unless the caller cancelled.</summary>
	/// <returns><see langword="true"/> when the call may write; <see langword="false"/> when it was cancelled.</returns>
	public bool TryStartWriting() {
		lock (_sync) {
			if (cancellation.IsCancellationRequested) {
				return false;
			}
			_started = true;
			return true;
		}
	}

	/// <summary>Whether the call passed its point of no return.</summary>
	public bool WritingStarted {
		get {
			lock (_sync) {
				return _started;
			}
		}
	}
}

/// <summary>
/// <c>set-object-rights</c>: changes one role's operations on ONE object, or turns the object's "Use operation
/// permissions" switch on or off, like the "Object permissions" designer, with every access-changing transition named
/// in the arguments. The switch and the rows change separately: a revoke never turns the switch off, and turning it
/// off keeps every row. The flow is read → plan → policy → confirm → save → read back; the output and the exit code
/// come from the plan and the read-back. Destructive and confirm-gated.
/// </summary>
public class SetObjectRightsCommand : Command<SetObjectRightsOptions> {

	private readonly IObjectRightsReader _reader;
	private readonly IRuntimeEntitySchemaReader _runtimeSchemaReader;
	private readonly IObjectRightsWriter _writer;
	private readonly IObjectRightsPlanner _planner;
	private readonly IGranteeLookup _granteeLookup;
	private readonly IObjectRightsReadBackVerifier _readBackVerifier;
	private readonly IObjectRightsPackageBinder _binder;
	private readonly IUnboundRoleFinder _unboundRoles;
	private readonly IAdministratedObjectWriteLease _lease;
	private readonly IOperationPermissionsSwitchStore _switchStore;
	private readonly IInteractiveConsole _console;
	private readonly ILogger _logger;

	/// <summary>Creates the command.</summary>
	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "The command composes independent DI collaborators (reader, runtime schema reader, writer, "
			+ "planner, grantee lookup, read-back verifier, package binder, unbound-role finder, write lease, switch "
			+ "store, console, logger); grouping them into a parameter object "
			+ "would hide the injected contract without changing behaviour.")]
	public SetObjectRightsCommand(IObjectRightsReader reader, IRuntimeEntitySchemaReader runtimeSchemaReader,
		IObjectRightsWriter writer, IObjectRightsPlanner planner, IGranteeLookup granteeLookup,
		IObjectRightsReadBackVerifier readBackVerifier, IObjectRightsPackageBinder binder,
		IUnboundRoleFinder unboundRoles, IAdministratedObjectWriteLease lease,
		IOperationPermissionsSwitchStore switchStore, IInteractiveConsole console,
		ILogger logger) {
		_reader = reader;
		_runtimeSchemaReader = runtimeSchemaReader;
		_writer = writer;
		_planner = planner;
		_granteeLookup = granteeLookup;
		_readBackVerifier = readBackVerifier;
		_binder = binder;
		_unboundRoles = unboundRoles;
		_lease = lease;
		_switchStore = switchStore;
		_console = console;
		_logger = logger;
	}

	/// <inheritdoc />
	public override int Execute(SetObjectRightsOptions options) {
		if (!TryParseInputs(options, out string named, out Guid grantee,
				out IReadOnlyCollection<ObjectOperation> operations, out RowLayoutRequest layout)) {
			return 1;
		}
		CreatioRequestOptions requestOptions = ObjectRightsCommandInput.RequestOptions(options, options.CallBudget);
		ObjectRightsChangeRequest request = new(grantee, null, operations, options.Revoke,
			options.EnableOperationPermissions, options.DisableOperationPermissions, layout, options.Exclusive);
		// A call that only turns the switch names no grantee: there is no row of a role to change, so none is looked up.
		if (!request.SwitchOnly) {
			if (!ObjectRightsCommandInput.TryResolveUnitName(_granteeLookup, grantee, "grantee", requestOptions, _logger,
				out string granteeName)) {
				return 1;
			}
			request = request with { GranteeName = granteeName };
		}
		if (!TryReadObject(named, requestOptions, out string schemaName, out ObjectRightsInfo listed)
			|| !ObjectRightsCommandInput.TryReadAsRunning(_runtimeSchemaReader, schemaName,
				ObjectRightsSupport.FormatObject(schemaName, listed.Caption), listed, requestOptions, _logger,
				out ObjectRightsInfo before)) {
			return 1;
		}
		string listedOtherwise = ObjectRightsCommandInput.DescribeListedOtherwise(listed, before);
		ObjectRightsPlan plan = _planner.Plan(before.State, request);
		// The effect of a move or a removal is named per role, external ones as such. The lookup runs only for a layout
		// that will be written: a refusal or a no-op is decided by the rows alone, and while operation permissions are off
		// the rows decide nothing, so there is no effect to name.
		if ((request.ChangesLayout || request.Exclusive) && before.AdministratedByOperations && !plan.Refused
			&& plan.Changes) {
			if (!TryFindExternalUnits(before, request.Grantee, schemaName, requestOptions,
					out IReadOnlySet<Guid> externalUnits)) {
				return 1;
			}
			plan = _planner.Plan(before.State, request, externalUnits);
		}
		Change change = new(schemaName, before.Caption,
			request.SwitchOnly ? null : $"'{ObjectRightsSupport.Display(request.GranteeName)}' ({grantee})", request, plan,
			AnchorLabel(before, layout));
		if (plan.Refused) {
			_logger.WriteError($"Error: {RefusalMessage(change)} Nothing was changed."
				+ (listedOtherwise is null ? "" : $" {listedOtherwise}"));
			return 1;
		}
		change = WithGranteeKind(change, requestOptions);
		// The package is checked before any write: a call whose rows could not be bound changes nothing. A preview
		// writes nothing, so it shows the refusal instead of failing on it.
		ObjectRightsBindingTarget target = _binder.ResolveTarget(schemaName, before.SchemaUId, options.Package,
			requestOptions);
		if (target.Refused && !options.Preview) {
			_logger.WriteError($"Error: {change.Label}: {target.Refusal}");
			return 1;
		}
		// The switch is stored in the object's schema, so it is written into the schema layer of the package that
		// receives the rows; a package without a layer of the schema is refused before any write.
		string switchRefusal = SwitchStoreRefusal(change, target);
		if (switchRefusal is not null && !options.Preview) {
			_logger.WriteError($"Error: {change.Label}: {switchRefusal}");
			return 1;
		}
		// A switch the object already runs with as asked, but the rights service lists otherwise, is still saved: the call
		// succeeds only once get-object-rights reads it back too.
		bool listedSwitchDiffers = TurnsSwitch(change) && listed.AdministratedByOperations != SwitchValue(change);
		if (!plan.Changes && !listedSwitchDiffers) {
			_logger.WriteInfo($"{change.Label}: {NoChangeReason(change)} (no change).");
			if (listedOtherwise is not null) {
				_logger.WriteInfo($"  {listedOtherwise}");
			}
			string shadowedNoChange = DescribeAllEmployeesAbove(change);
			if (shadowedNoChange is not null) {
				_logger.WriteWarning($"Warning: {change.Label}: {shadowedNoChange}");
			}
			// A call that changes no row still brings the binding in step, so a binding that a failed earlier call left
			// behind is repaired by running the same call again — a write, so only a confirmed call makes it. The stored
			// switch is brought in step the same way: the rights service can read it ON while the schema still holds OFF.
			if (options.Preview || !options.Confirm) {
				_logger.WriteInfo($"  {DescribeBindingPreview(target)}"
					+ (options.Preview ? "" : " Run the call with --confirm to bring the binding in step."));
				PreviewUnboundRoles(options.Report, target, switchRefusal, before.State, before.State, requestOptions);
				WriteSwitchPreview(change, target, switchRefusal);
				return 0;
			}
			if (!StartWriting(options, change.Label)) {
				return 1;
			}
			return StoreSwitchUnchanged(options.Report, change, target, requestOptions)
				?? BindRows(options.Report, change, target, before.SchemaUId, before.State, requestOptions);
		}
		IReadOnlyList<string> facts = DescribePlan(change);
		if (listedOtherwise is not null) {
			facts = [listedOtherwise, .. facts];
		}
		string switchFact = DescribeSwitchStore(change, target, switchRefusal);
		if (switchFact is not null) {
			facts = [.. facts, switchFact];
		}
		if (options.Preview) {
			_logger.WriteInfo($"PREVIEW — nothing was changed. {change.Summary}");
			WriteFacts(facts);
			_logger.WriteInfo($"  {DescribeBindingPreview(target)}");
			PreviewUnboundRoles(options.Report, target, switchRefusal, before.State, plan.After, requestOptions);
			return 0;
		}
		if (RefuseUnboundRoles(options.Report, change, target, before.State, plan.After, requestOptions)) {
			return 1;
		}
		switch (DestructiveConfirmation.Confirm(options.Confirm, _console, _logger, new ConfirmRequest(
					"set-object-rights", "change object permissions", change.Summary, facts,
					"Object-permissions change cancelled."))) {
			case ConfirmDecision.Cancelled:
				return 0;
			case ConfirmDecision.Refused:
				return 1;
		}
		// The object's write lease, shared with set-default-record-rights and set-column-rights, is taken after the
		// prompt — never held while a person answers it. Under it the object is read again: a switch, the schema UId or
		// an operation row changed since the plan refuses the save, which then goes out from that fresh read.
		if (!ObjectRightsCommandInput.TryTakeWriteLease(_lease, schemaName, false, _logger, out IDisposable held)) {
			return 1;
		}
		using IDisposable lease = held;
		if (!ObjectRightsCommandInput.TryReadFresh(_reader, schemaName, change.Label, listed, "the operation rows",
				fresh => !fresh.State.SameAs(listed.State), requestOptions, _logger, out ObjectRightsInfo fresh)
			|| !ObjectRightsCommandInput.TryReadSwitchesToSend(_runtimeSchemaReader, schemaName, change.Label,
				before, requestOptions, _logger, out ObjectPermissionSwitches running)) {
			return 1;
		}
		ObjectPermissionSwitches switches = TurnsSwitch(change)
			? running with { Operations = SwitchValue(change) }
			: running;
		// A call that turns the switch also saves the schema and publishes, so it starts only while the call's time
		// limit leaves room for those requests too; otherwise nothing is sent.
		if (TurnsSwitch(change)
				? !ObjectRightsCommandInput.HasTimeFor(requestOptions, change.SchemaName,
					new TimedStep("save", "the save, the schema save of the switch, its publish and the read-backs need",
						SwitchWriteRequests, OperationPermissionsSwitchStore.PublishCost), () => "nothing was changed", _logger)
				: !ObjectRightsCommandInput.HasTimeToSave(requestOptions, change.SchemaName, _logger)) {
			return 1;
		}
		if (!StartWriting(options, change.Label)) {
			return 1;
		}
		options.Report.SiteChange = ObjectRightsSiteChange.Unknown;
		ObjectRightsSaveResult save = plan.RowSources is not null
			? _writer.SaveRows(fresh.Snapshot, switches, plan.After, plan.RowSources, requestOptions)
			: plan.RewritesAllRows
				? _writer.SaveRowLayout(fresh.Snapshot, switches, plan.After, requestOptions)
				: _writer.Save(fresh.Snapshot, switches, plan.After, requestOptions);
		// The rows are saved first; only then is the switch stored, so a refused row save leaves the schema untouched.
		// SaveAdministratedObject does not write the switch to a package layer, so the read-back below could otherwise
		// read the layer's value, which the save never wrote.
		bool publishWhenStored = listedSwitchDiffers
			|| (TurnsSwitch(change) && before.AdministratedByOperations != SwitchValue(change));
		if (save.Succeeded
				&& StoreSwitch(change, target, publishWhenStored, rowsSent: true, requestOptions, out _) is int switchFailed) {
			return switchFailed;
		}
		// After a failed save the read-back is one attempt as well: the object is checked once, and on MCP the answer
		// still arrives within the call's budget.
		CreatioRequestOptions readBackOptions = save.Succeeded ? requestOptions : requestOptions with { MaxAttempts = 1 };
		ObjectPermissionSwitch? turned = TurnsSwitch(change) ? ObjectPermissionSwitch.Operations : null;
		ObjectRightsInfo actual = _reader.GetObjectRights(schemaName, readBackOptions);
		ObjectRightsCommandInput.SwitchesReadBack switchesBack = ObjectRightsCommandInput.ReadSwitchesBack(
			_runtimeSchemaReader, schemaName, before, switches, readBackOptions);
		actual = switchesBack.Of(actual, turned);
		int saved = save.Succeeded
			? ReportSaved(change, facts, actual)
			: ReportFailedSave(change, facts, save, actual);
		int result = saved;
		if (saved == 0) {
			options.Report.SiteChange = ObjectRightsSiteChange.Applied;
			result = BindRows(options.Report, change, target, before.SchemaUId, actual.State, requestOptions);
		}
		// The call's own result and the binding come first; a switch it does not change that moved after the save is a
		// separate warning.
		ObjectRightsCommandInput.WarnIfOtherSwitchesMoved(change.Label, switchesBack,
			actual.IsRead ? ObjectPermissionSwitch.Operations : turned, _logger);
		return result;
	}

	// Everything the output of one call is rendered from.
	private sealed record Change(string SchemaName, string Caption, string GranteeLabel, ObjectRightsChangeRequest Request,
		ObjectRightsPlan Plan, string AnchorLabel) {

		// The object by its title and its code, so the developer sees which object the code names.
		public string Label => ObjectRightsSupport.FormatObject(SchemaName, Caption);

		public string Summary {
			get {
				if (Request.SwitchOnly) {
					string state = Request.DisableOperationPermissions ? "OFF" : "ON";
					return $"Turn operation permissions {state} on {Label}.";
				}
				if (Request.ChangesLayout) {
					return Request.Layout.Kind switch {
						RowLayoutKind.Remove => $"Remove the row of grantee {GranteeLabel} on {Label}.",
						RowLayoutKind.MoveToPosition =>
							$"Move the row of grantee {GranteeLabel} to position {Request.Layout.Position} on {Label}.",
						_ => $"Move the row of grantee {GranteeLabel} above the row of {AnchorLabel} on {Label}."
					};
				}
				if (Request.Exclusive) {
					return $"Grant [{Operations}] to grantee {GranteeLabel} ALONE on {Label}: its row first, every other "
						+ "row without them.";
				}
				string verb = Request.Revoke ? "Revoke" : "Grant";
				return $"{verb} [{Operations}] for grantee {GranteeLabel} on {Label}.";
			}
		}

		public string Operations => ObjectRightsSupport.FormatOperations(Request.Operations);

		public RoleOperationRights GranteeRowBefore =>
			Plan.Before.Roles.FirstOrDefault(row => row.GranteeId == Request.Grantee);

		public RoleOperationRights GranteeRowAfter =>
			Plan.After.Roles.FirstOrDefault(row => row.GranteeId == Request.Grantee);

		// Whether the grantee is an external role (portal users), so the All employees row does not decide for it.
		public bool GranteeExternal { get; init; }

		// The planner refuses a grantee with several rows, so each side has at most one row for it.
		public bool GranteeRowChanges => GranteeRowAfter is not null && !GranteeRowAfter.SameRowAs(GranteeRowBefore);
	}

	private bool TryParseInputs(SetObjectRightsOptions options, out string named, out Guid grantee,
		out IReadOnlyCollection<ObjectOperation> operations, out RowLayoutRequest layout) {
		grantee = Guid.Empty;
		operations = Array.Empty<ObjectOperation>();
		layout = null;
		if (!ObjectRightsCommandInput.TryReadObjectName(options.EntitySchemaName, _logger, out named)) {
			return false;
		}
		if (options.Preview && options.Confirm) {
			_logger.WriteError("Error: --preview writes nothing, so it cannot be combined with --confirm.");
			return false;
		}
		if (options.Position.HasValue || options.Above is not null || options.RemoveRow) {
			return TryReadLayout(options, out grantee, out layout);
		}
		if (!TryReadCallShape(options, out bool switchOnly)) {
			return false;
		}
		if (switchOnly) {
			return true;
		}
		if (options.Revoke && options.Exclusive) {
			_logger.WriteError("Error: --exclusive applies to a grant: it makes the named operations the grantee's alone. "
				+ "A revoke clears operations on the grantee's row only.");
			return false;
		}
		if (options.Revoke && options.EnableOperationPermissions) {
			_logger.WriteError("Error: --enable-operation-permissions applies to a grant; a revoke never turns operation "
				+ "permissions on.");
			return false;
		}
		if (!TryReadGrantee(options.Grantee, out grantee)) {
			return false;
		}
		// The arguments show the whole effect: every grant or revoke names its operations; none is implied.
		if (options.Operations is null) {
			_logger.WriteError("Error: --operations is required: name the operations to grant or revoke "
				+ "(read,create,edit,delete).");
			return false;
		}
		if (!TryParseOperations(options.Operations, out operations, out string opError)) {
			_logger.WriteError(opError);
			return false;
		}
		return true;
	}

	private bool TryReadGrantee(string raw, out Guid grantee) {
		if (Guid.TryParse(raw, out grantee) && grantee != Guid.Empty) {
			return true;
		}
		_logger.WriteError("Error: --grantee must be a SysAdminUnit id (GUID).");
		return false;
	}

	// A move or a removal is a call of its own: it changes no operation and no switch, so an argument about either beside
	// it would read as part of the change while nothing of it happens — and one call naming two row changes could not
	// show a single before and after.
	private bool TryReadLayout(SetObjectRightsOptions options, out Guid grantee, out RowLayoutRequest layout) {
		grantee = Guid.Empty;
		layout = null;
		int changes = (options.Position.HasValue ? 1 : 0) + (options.Above is null ? 0 : 1)
			+ (options.RemoveRow ? 1 : 0);
		if (changes > 1) {
			_logger.WriteError("Error: --position, --above and --remove-row each name one change of the "
				+ "grantee's row; pass one of them.");
			return false;
		}
		if (options.Operations is not null || options.Revoke || options.EnableOperationPermissions
			|| options.DisableOperationPermissions || options.Exclusive) {
			_logger.WriteError("Error: --position, --above and --remove-row are a call of their own: they move or "
				+ "remove the grantee's row and change no operation, so --operations, --revoke, --exclusive, "
				+ "--enable-operation-permissions and --disable-operation-permissions do not go with them. Make the grant, "
				+ "the revoke or the switch change in a separate call.");
			return false;
		}
		if (!TryReadGrantee(options.Grantee, out grantee)) {
			return false;
		}
		if (options.RemoveRow) {
			layout = new RowLayoutRequest(RowLayoutKind.Remove);
			return true;
		}
		if (options.Position is { } position) {
			if (position < 0) {
				_logger.WriteError("Error: --position must be 0 (the highest priority) or more.");
				return false;
			}
			layout = new RowLayoutRequest(RowLayoutKind.MoveToPosition, position);
			return true;
		}
		if (!Guid.TryParse(options.Above, out Guid anchor) || anchor == Guid.Empty) {
			_logger.WriteError("Error: --above must be the SysAdminUnit id (GUID) of a role with a row on the object.");
			return false;
		}
		if (anchor == grantee) {
			_logger.WriteError("Error: --above names the grantee itself; name the role whose row the grantee's row goes "
				+ "above.");
			return false;
		}
		layout = new RowLayoutRequest(RowLayoutKind.MoveAbove, Anchor: anchor);
		return true;
	}

	// A failed lookup fails the call: an external role reported as internal would hide exactly the change to portal
	// users that the operator must see.
	// The grantee is looked up with the roles that have a row: an exclusive grant compares it even when it had none.
	private bool TryFindExternalUnits(ObjectRightsInfo before, Guid grantee, string schemaName,
		CreatioRequestOptions requestOptions, out IReadOnlySet<Guid> externalUnits) {
		try {
			externalUnits = _granteeLookup.FindExternalUnits(
				before.Roles.Select(row => row.GranteeId).Append(grantee).Where(id => id != Guid.Empty).Distinct()
					.ToArray(), requestOptions);
			return true;
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			externalUnits = null;
			_logger.WriteError($"Error: '{schemaName}': could not tell which roles with a row are external, so the effect "
				+ $"of the change cannot be shown: {ObjectRightsSupport.DisplayFailure(ex)}. Nothing was changed.");
			return false;
		}
	}

	private static string AnchorLabel(ObjectRightsInfo before, RowLayoutRequest layout) {
		if (layout is not { Kind: RowLayoutKind.MoveAbove }) {
			return null;
		}
		RoleOperationRights row = before.Roles.FirstOrDefault(role => role.GranteeId == layout.Anchor);
		return row is null
			? $"role {layout.Anchor}"
			: $"'{ObjectRightsSupport.Display(row.GranteeName)}' ({layout.Anchor})";
	}

	// Which kind of call the arguments describe. A switch-only call (--enable- or --disable-operation-permissions
	// alone) needs nothing else; any other call goes on to name a grantee and operations.
	private bool TryReadCallShape(SetObjectRightsOptions options, out bool switchOnly) {
		switchOnly = false;
		if (options.EnableOperationPermissions && options.DisableOperationPermissions) {
			_logger.WriteError("Error: --enable-operation-permissions and --disable-operation-permissions turn the switch "
				+ "opposite ways; pass one of them.");
			return false;
		}
		bool namesRow = options.Grantee is not null || options.Operations is not null;
		if (options.Exclusive && (!namesRow || options.DisableOperationPermissions)) {
			_logger.WriteError("Error: --exclusive applies to a grant: pass it with --grantee and --operations (and "
				+ "--enable-operation-permissions when the object does not use operation permissions yet).");
			return false;
		}
		// Turning operation permissions off changes no row, so it is a call of its own: an argument about a row beside it
		// would read as part of the change while nothing of it happens.
		if (options.DisableOperationPermissions) {
			if (namesRow || options.Revoke) {
				_logger.WriteError("Error: --disable-operation-permissions is a call of its own: it turns operation "
					+ "permissions OFF and keeps every row as it is, so --grantee, --operations and --revoke do not go with "
					+ "it. To clear a role's operations, revoke them in a separate call.");
				return false;
			}
			switchOnly = true;
			return true;
		}
		if (options.EnableOperationPermissions && !namesRow && !options.Revoke) {
			switchOnly = true;
			return true;
		}
		if (!namesRow && !options.Revoke) {
			_logger.WriteError("Error: name the change: --grantee and --operations for a grant or a revoke, or "
				+ "--enable-operation-permissions / --disable-operation-permissions alone to turn operation permissions on "
				+ "or off.");
			return false;
		}
		return true;
	}

	// The write's own policy for a title (ObjectRightsCommandInput.TryResolveObjectName owns the code-first rule): the
	// object a write changes is named by its CODE, which the approval shows. A title is not unique, and the same word can
	// be one object's code and another's title, so a name that is no object's code but is a title is refused with the
	// code(s) it belongs to, as run-process refuses a process caption. Returns false after writing the error.
	private bool TryReadObject(string named, CreatioRequestOptions requestOptions, out string schemaName,
		out ObjectRightsInfo before) {
		schemaName = null;
		before = null;
		if (!ObjectRightsCommandInput.TryResolveObjectName(named, code => _reader.GetObjectRights(code, requestOptions),
				_reader, requestOptions, _logger, out ObjectNameResolution resolution)) {
			return false;
		}
		if (resolution.TitleMatches.Count > 0) {
			_logger.WriteError($"Error: {ObjectRightsCommandInput.NotACode(named, resolution.TitleMatches)}. Pass the code — "
				+ "a title is not unique, and this call changes access rights. Nothing was changed.");
			return false;
		}
		// Not found, or found but not read: either way nothing is known that a change could be planned on.
		if (!resolution.ByCode.IsRead) {
			_logger.WriteError($"Error: '{resolution.Code}': {resolution.ByCode.FailureReason}. Nothing was changed.");
			return false;
		}
		schemaName = resolution.Code;
		before = resolution.ByCode;
		return true;
	}

	private static string RefusalMessage(Change change) {
		string label = change.Label;
		ObjectRightsPlan plan = change.Plan;
		return plan.Refusal switch {
			ObjectRightsRefusal.EnableNotRequested =>
				$"{label} does not use operation permissions yet. Granting would turn them ON, and from then on its rows "
				+ "decide who can reach it"
				+ (plan.RowsBecomingEffective.Count > 0
					? $" ({ObjectRightsSupport.FormatRows(plan.RowsBecomingEffective)})"
					: "")
				+ (plan.AddsAllEmployeesRow
					? "; an 'All employees' row with read/create/edit/delete would be added below them"
					: "")
				+ ". Re-run with --enable-operation-permissions if that is intended.",
			ObjectRightsRefusal.RevokeOnNotAdministered =>
				$"{label} is not administered by operation permissions (they are OFF), so the tool does not revoke on "
				+ "it. To limit access, turn operation permissions on first with a grant and "
				+ "--enable-operation-permissions; see get-guidance object-rights.",
			ObjectRightsRefusal.LeavesNoGrantingRow when change.Request.SwitchOnly =>
				$"turning operation permissions on would leave no row on {label} that grants any operation "
				+ $"({ObjectRightsSupport.FormatRows(plan.RowsBecomingEffective)}), so every internal user would be cut "
				+ "off. Grant the operations in the same call instead (--grantee, --operations and "
				+ "--enable-operation-permissions); for internal users grant them to All employees, whose row decides "
				+ "before a new row of any other role, which goes at the lowest priority.",
			ObjectRightsRefusal.LeavesNoGrantingRow when change.Request.ChangesLayout =>
				$"removing the row of grantee {change.GranteeLabel} would leave no row on {label} that grants any "
				+ $"operation ({ObjectRightsSupport.FormatRows(plan.Before.Roles.Where(row => row.GranteeId != change.Request.Grantee))}), "
				+ "so only the holders of the '…any data' system operations could reach it. Grant operations to another "
				+ "role first, or turn operation permissions OFF with --disable-operation-permissions alone.",
			ObjectRightsRefusal.NoGranteeRow =>
				$"grantee {change.GranteeLabel} has no row on {label}, so there is no row to "
				+ $"{(change.Request.Layout.Kind == RowLayoutKind.Remove ? "remove" : "move")}. A grant adds a row, at the "
				+ "lowest priority.",
			ObjectRightsRefusal.AnchorHasNoRow =>
				$"{change.AnchorLabel} has no row on {label}, so there is no row to move the grantee's row above. "
				+ $"Rows: {ObjectRightsSupport.FormatRows(plan.Before.Roles)}.",
			ObjectRightsRefusal.AnchorHasSeveralRows =>
				$"{change.AnchorLabel} has {plan.DuplicatePositions.Count} rows on {label} (positions "
				+ $"{string.Join(", ", plan.DuplicatePositions)}), so the place above it is ambiguous. Remove "
				+ "the duplicates in the Object permissions designer, or move the row with --position.",
			ObjectRightsRefusal.PositionOutOfRange =>
				$"position {change.Request.Layout.Position} is past the last row: {label} has "
				+ $"{plan.Before.Roles.Count} rows, so the positions are 0..{plan.Before.Roles.Count - 1}.",
			ObjectRightsRefusal.LeavesNoGrantingRow =>
				$"after this revoke no row on {label} would grant any operation. A revoke never turns operation "
				+ "permissions off: to turn them OFF instead — the object becomes available to ALL internal users and "
				+ "every row is kept as it is — call set-object-rights with --entity-schema-name and "
				+ "--disable-operation-permissions only.",
			ObjectRightsRefusal.DuplicateGranteeRows =>
				$"grantee {change.GranteeLabel} has {plan.DuplicatePositions.Count} rows on {label} (positions "
				+ $"{string.Join(", ", plan.DuplicatePositions)}). Which of them decides depends on the other rows, so "
				+ "the tool changes none of them. Remove the duplicates in the Object permissions designer, then re-run.",
			_ => $"the change on {label} is refused ({plan.Refusal})."
		};
	}

	// Why a call changes nothing. A disable that finds the switch already off — typically a retry — says what OFF means,
	// so "(no change)" never reads as "nobody has access".
	private static string NoChangeReason(Change change) {
		if (!change.Request.SwitchOnly) {
			return RowNoChangeReason(change);
		}
		return change.Request.DisableOperationPermissions
			? "operation permissions are already OFF — the object is available to all internal users"
			: "operation permissions are already ON";
	}

	// A fact about the grantee's row only: other rows may still decide for the grantee's members.
	private static string RowNoChangeReason(Change change) {
		RoleOperationRights row = change.GranteeRowBefore;
		if (row is null) {
			return $"grantee {change.GranteeLabel} has no row, so there is nothing to revoke";
		}
		string granteeRow = $"the row of grantee {change.GranteeLabel} at position {row.Position}";
		if (change.Request.ChangesLayout) {
			return $"{granteeRow} is already where the call puts it";
		}
		if (change.Request.Exclusive) {
			return $"{granteeRow} already has [{change.Operations}] and no other row grants them";
		}
		return change.Request.Revoke
			? $"{granteeRow} already has none of [{change.Operations}]"
			: $"{granteeRow} already has [{change.Operations}]";
	}

	// The facts the operator approves: what turns on or off, which rows start to decide, where the grantee's row sits
	// and which rows decide before it. Facts only — no conclusion about who can actually reach the object.
	private static IReadOnlyList<string> DescribePlan(Change change) {
		ObjectRightsPlan plan = change.Plan;
		string label = change.Label;
		List<string> facts = new();
		if (plan.EnablesOperationPermissions) {
			facts.Add($"Operation permissions on {label} are turned ON: from then on its rows decide, in priority order, "
				+ "who can reach it.");
			if (plan.RowsBecomingEffective.Count > 0) {
				facts.Add($"Rows that start to decide: {ObjectRightsSupport.FormatRows(plan.RowsBecomingEffective)}.");
			}
			if (plan.AddsAllEmployeesRow) {
				RoleOperationRights allEmployees = plan.After.Roles.First(row => row.GranteeId == SysAdminUnitIds.AllEmployees);
				facts.Add($"An '{ObjectRightsSupport.Display(allEmployees.GranteeName)}' row with "
					+ $"{ObjectRightsSupport.FormatOperations(allEmployees)} is added at position {allEmployees.Position}, "
					+ "below the existing rows.");
			}
		}
		if (plan.DisablesOperationPermissions) {
			facts.Add($"Operation permissions on {label} are turned OFF: it becomes available to ALL internal users. "
				+ "Every row is kept as it is, operations included, and applies again if operation permissions are turned "
				+ "back on"
				+ (plan.Before.Roles.Count > 0
					? $": {ObjectRightsSupport.FormatRows(plan.Before.Roles)}."
					: "; it has no stored rows."));
		}
		if (change.Request.SwitchOnly) {
			return facts;
		}
		if (change.Request.ChangesLayout) {
			return DescribeLayout(change);
		}
		if (change.Request.Exclusive) {
			facts.AddRange(DescribeExclusive(change));
			return facts;
		}
		facts.Add(DescribeGranteeRow(change));
		if (plan.RowsAboveGrantee.Count > 0) {
			facts.Add("Rows above the grantee's row, which decide first for a user who is also in those roles: "
				+ $"{ObjectRightsSupport.FormatRows(plan.RowsAboveGrantee)}.");
		}
		string shadowed = DescribeAllEmployeesAbove(change);
		if (shadowed is not null) {
			facts.Add(shadowed);
		}
		return facts;
	}

	// QA-045: an enabling grant keeps (or adds) the All employees row with every operation above the grantee's new row,
	// and every internal user is in All employees, so for an internal member of the grantee that row decides first and
	// the grant restricts nothing. A fact about the rows, stated so the call is not taken for a restriction. External
	// users are not in All employees, so for an external grantee that row decides nothing and nothing is said.
	private static string DescribeAllEmployeesAbove(Change change) {
		RoleOperationRights allEmployees = AllEmployeesAboveGrantee(change);
		if (allEmployees is null || change.GranteeExternal) {
			return null;
		}
		ObjectOperation[] shared = change.Request.Operations.Where(op => allEmployees.With([op], true) == allEmployees)
			.ToArray();
		if (shared.Length == change.Request.Operations.Count) {
			return $"The row {ObjectRightsSupport.FormatRow(allEmployees)} is above the grantee's row and grants "
				+ $"[{change.Operations}]: it decides first for every internal user, so this grant restricts nothing for "
				+ "the grantee's internal members and keeps those operations open to all employees. To make them the "
				+ "grantee's alone, run the grant again with --exclusive (its row goes first and every other row has "
				+ $"them cleared), or move the row with --above {SysAdminUnitIds.AllEmployees} and revoke them from All "
				+ "employees.";
		}
		if (shared.Length == 0) {
			return $"The row {ObjectRightsSupport.FormatRow(allEmployees)} is above the grantee's row and decides first "
				+ $"for every internal user: it grants none of [{change.Operations}], so the grantee's internal members do "
				+ $"NOT get them. Move the grantee's row with --above {SysAdminUnitIds.AllEmployees}, or grant with "
				+ "--exclusive (its row goes first).";
		}
		return $"The row {ObjectRightsSupport.FormatRow(allEmployees)} is above the grantee's row and decides first for "
			+ $"every internal user: it grants [{ObjectRightsSupport.FormatOperations(shared)}] to all employees and "
			+ "denies the rest to the grantee's internal members. Use --exclusive to make "
			+ $"[{change.Operations}] the grantee's alone.";
	}

	// The All employees row above the grantee's row; null when there is none, for a revoke, an exclusive grant (its row goes first), and when the grantee is All employees or All external
	// users.
	private static RoleOperationRights AllEmployeesAboveGrantee(Change change) {
		ObjectRightsChangeRequest request = change.Request;
		if (request.Revoke || request.Exclusive || request.SwitchOnly || request.ChangesLayout
			|| request.Grantee == SysAdminUnitIds.AllEmployees || request.Grantee == SysAdminUnitIds.AllPortalUsers) {
			return null;
		}
		ObjectRightsState state = change.Plan.Changes ? change.Plan.After : change.Plan.Before;
		RoleOperationRights granteeRow = state.Roles.FirstOrDefault(row => row.GranteeId == request.Grantee);
		if (granteeRow is null) {
			return null;
		}
		return state.Roles.FirstOrDefault(row => row.GranteeId == SysAdminUnitIds.AllEmployees
			&& row.Position < granteeRow.Position);
	}

	// Looks the grantee up only when the All employees warning would otherwise be given, with the same external-role
	// check the access changes use; when the lookup fails the warning is still given, since it may hold.
	private Change WithGranteeKind(Change change, CreatioRequestOptions requestOptions) {
		if (AllEmployeesAboveGrantee(change) is null) {
			return change;
		}
		try {
			return change with {
				GranteeExternal = _granteeLookup.FindExternalUnits([change.Request.Grantee], requestOptions)
					.Contains(change.Request.Grantee)
			};
		} catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			return change;
		}
	}

	// An exclusive grant rewrites the order and other rows' operations, so the operator sees the whole list before and
	// after and, on an administered object, every role whose operations change.
	private static IEnumerable<string> DescribeExclusive(Change change) {
		ObjectRightsPlan plan = change.Plan;
		List<string> facts = new() {
			$"[{change.Operations}] become the grantee's alone: its row goes to position 0 and every other row has them "
				+ "cleared (kept as a deny), so no other row grants them, apart from holders of the '…any data' system "
				+ "operations.",
			$"{change.GranteeLabel} at [0] will hold: {ObjectRightsSupport.FormatOperations(change.GranteeRowAfter)}; "
				+ "its members get exactly these, other rows no longer decide for them.",
			$"Rows before: {ObjectRightsSupport.FormatRows(plan.Before.Roles)}.",
			$"Rows after: {ObjectRightsSupport.FormatRows(plan.After.Roles)}."
		};
		if (plan.RoleAccessChanges.Count > 0) {
			facts.Add("What changes, for a member who is in no other role with a row (a member of several listed roles, "
				+ "or of a parent role, can be decided by another row):");
			facts.AddRange(plan.RoleAccessChanges.Select(DescribeAccessChange));
		}
		return facts;
	}

	// While operation permissions are off the rows decide nothing, so no one's access changes until they are turned on.
	private static IReadOnlyList<string> DescribeLayout(Change change) {
		ObjectRightsPlan plan = change.Plan;
		List<string> facts = new() {
			$"Rows before: {ObjectRightsSupport.FormatRows(plan.Before.Roles)}.",
			$"Rows after: {ObjectRightsSupport.FormatRows(plan.After.Roles)}."
		};
		if (!plan.Before.AdministratedByOperations) {
			facts.Add($"Operation permissions on {change.Label} are OFF: the rows decide nothing until they are turned on "
				+ "(--enable-operation-permissions), so no one's access changes now.");
			return facts;
		}
		if (plan.RoleAccessChanges.Count == 0) {
			facts.Add("No role's operations change.");
			return facts;
		}
		facts.Add("What changes, for a member who is in no other role with a row (a member of several listed roles, or "
			+ "of a parent role, can be decided by another row):");
		facts.AddRange(plan.RoleAccessChanges.Select(DescribeAccessChange));
		return facts;
	}

	private static string DescribeAccessChange(RoleAccessChange change) {
		string role = $"{(change.External ? "external role" : "role")} "
			+ $"'{ObjectRightsSupport.Display(change.GranteeName)}' ({change.GranteeId})";
		string decided = $"decided by {DecidingRow(change.DecidingBefore)} before, by {DecidingRow(change.DecidingAfter)} "
			+ "after";
		HashSet<string> before = change.OperationsBefore.ToHashSet();
		HashSet<string> after = change.OperationsAfter.ToHashSet();
		if (before.SetEquals(after)) {
			return $"  {role}: unchanged, {FormatAccess(change.OperationsAfter)} — {decided}.";
		}
		string direction = after.IsSupersetOf(before) ? "WIDENS"
			: after.IsSubsetOf(before) ? "NARROWS"
			: "CHANGES";
		// Any operation portal users lose — also inside a mixed CHANGES — is the external-access revoke the operator must
		// not miss.
		string revoke = change.External && before.Except(after).Any() ? " (a revoke of external access)" : "";
		return $"  {role}: access {direction}{revoke} from {FormatAccess(change.OperationsBefore)} to "
			+ $"{FormatAccess(change.OperationsAfter)} — {decided}.";
	}

	private static string DecidingRow(RoleOperationRights row) =>
		row is null ? "no row" : ObjectRightsSupport.FormatRow(row);

	private static string FormatAccess(IReadOnlyList<string> operations) =>
		operations.Count == 0 ? "no access" : string.Join("/", operations);

	private static string DescribeGranteeRow(Change change) {
		RoleOperationRights before = change.GranteeRowBefore;
		RoleOperationRights after = change.GranteeRowAfter;
		if (change.Plan.AddsGranteeRow && after is not null) {
			return $"A row for the grantee is added at position {after.Position}, the lowest priority, with "
				+ $"{ObjectRightsSupport.FormatOperations(after)}.";
		}
		if (change.GranteeRowChanges && after is not null) {
			string operationsNow = ObjectRightsSupport.FormatOperations(after);
			return change.Request.Revoke
				? $"The grantee's row stays at position {after.Position} with [{change.Operations}] cleared; it now has "
					+ $"{operationsNow}."
				: $"The grantee's row at position {after.Position} now has {operationsNow}.";
		}
		return before is null
			? "The grantee has no row; no row changes."
			: $"The grantee's row at position {before.Position} is unchanged "
				+ $"({ObjectRightsSupport.FormatOperations(before)}).";
	}

	// An object that is off with no stored rows reads back with the All employees row the service synthesizes, and
	// that row cannot be told from a stored one; the result says which state the object is in instead of claiming more.
	private static string NoStoredRowsNote(ObjectRightsPlan plan) =>
		!plan.After.AdministratedByOperations && plan.After.Roles.Count == 0
			? " The object has no stored rows now, so it reads back with the All employees row the service shows for "
				+ "that state."
			: string.Empty;

	// The call's own result line, from the plan: a row that changed, or — when only the switch changes — that.
	private static string DoneLine(Change change) {
		if (change.Request.SwitchOnly) {
			return $"{change.Label}: operation permissions turned "
				+ $"{(change.Request.DisableOperationPermissions ? "OFF; every row is kept as it is" : "ON")}.";
		}
		if (change.Request.ChangesLayout) {
			return change.Request.Layout.Kind == RowLayoutKind.Remove
				? $"{change.Label}: removed the row of grantee {change.GranteeLabel}.{NoStoredRowsNote(change.Plan)}"
				: $"{change.Label}: moved the row of grantee {change.GranteeLabel} to position "
					+ $"{change.GranteeRowAfter.Position}.";
		}
		if (change.Request.Exclusive) {
			return $"{change.Label}: granted [{change.Operations}] to grantee {change.GranteeLabel} alone: its row is at "
				+ "position 0 and no other row grants them"
				+ (change.Plan.EnablesOperationPermissions ? "; operation permissions turned ON." : ".");
		}
		if (change.GranteeRowChanges) {
			return $"{change.Label}: {(change.Request.Revoke ? "revoked" : "granted")} [{change.Operations}] for "
				+ $"grantee {change.GranteeLabel}.";
		}
		// A grant that changed no row: only its enable did something. A grant or revoke never turns the switch off.
		string granteeRow = change.GranteeRowAfter is null
			? $"grantee {change.GranteeLabel} has no row"
			: $"the row of grantee {change.GranteeLabel} is unchanged";
		return $"{change.Label}: operation permissions turned ON; {granteeRow}.";
	}

	// The save succeeded; the read-back is compared with the plan, so a change that did not land is never reported as
	// done. When the read-back itself fails, nothing shows that the rows this call writes landed — a retry would even
	// plan "no change" once the switch and the grantee's row are in place — so the call fails and says so.
	private int ReportSaved(Change change, IReadOnlyList<string> facts, ObjectRightsInfo actual) {
		string label = change.Label;
		if (!actual.IsRead) {
			_logger.WriteError($"Error: {label}: saved, but NOT verified — on the read-back "
				+ $"{actual.FailureReason}. Check it with get-object-rights before retrying: the plan was:");
			WriteFacts(facts);
			return 1;
		}
		ObjectRightsReadBackComparison comparison =
			_readBackVerifier.Compare(change.Plan, change.Request.Grantee, actual.State);
		if (comparison.Critical.Count > 0) {
			_logger.WriteError($"Error: {label}: the save reported success, but the object read back does not match "
				+ $"the plan: {string.Join("; ", comparison.Critical)}. Check it with get-object-rights.");
			return 1;
		}
		ReportDone(change, facts, actual.State, comparison);
		return 0;
	}

	// A save that reported an error — a timeout, for example — may still have been committed, so the object is read
	// back before the call is reported as failed. A save that got no usable answer (a hang, an error page, or a connection that broke after
	// the request went out) can even land AFTER the read-back, so that failure says the change may still be applied
	// instead of that it did not happen.
	private int ReportFailedSave(Change change, IReadOnlyList<string> facts, ObjectRightsSaveResult save,
		ObjectRightsInfo actual) {
		string label = change.Label;
		string failure = save.OutcomeUnknown
			? $"the save got no usable answer ({save.Error}) and may still be applied"
			: $"the save failed ({save.Error})";
		string recheck = save.OutcomeUnknown
			? " Re-read the object with get-object-rights before retrying or reporting a failure."
			: " Read the object with get-object-rights before retrying.";
		if (!actual.IsRead) {
			_logger.WriteError($"Error: {label}: {failure}, and on the read-back {actual.FailureReason}.{recheck}");
			return 1;
		}
		ObjectRightsReadBackComparison comparison =
			_readBackVerifier.Compare(change.Plan, change.Request.Grantee, actual.State);
		if (comparison.Critical.Count > 0) {
			_logger.WriteError($"Error: {label}: {failure}. The object now: operation permissions "
				+ $"{ObjectRightsSupport.FormatSwitch(actual.State)}; rows "
				+ $"{ObjectRightsSupport.FormatRows(actual.State.Roles)}.{(save.OutcomeUnknown ? recheck : "")}");
			return 1;
		}
		_logger.WriteWarning($"{label}: the save reported an error ({save.Error}), but the object read back "
			+ (comparison.Differences.Count == 0
				? "matches the plan."
				: "shows the switch and the rows this call writes as planned."));
		ReportDone(change, facts, actual.State, comparison);
		return 0;
	}

	private void ReportDone(Change change, IReadOnlyList<string> facts, ObjectRightsState state,
		ObjectRightsReadBackComparison comparison) {
		_logger.WriteInfo(DoneLine(change));
		WriteFacts(facts);
		_logger.WriteInfo($"  Rows now: {ObjectRightsSupport.FormatRows(state.Roles)}.");
		foreach (string difference in comparison.Differences) {
			_logger.WriteWarning($"  Differs from the plan: {difference} — another client may have changed the object "
				+ "meanwhile.");
		}
	}

	private static string DescribeBindingPreview(ObjectRightsBindingTarget target) {
		if (target.Refused) {
			return $"The rows could not be bound, so the call would be refused: {target.Refusal}";
		}
		return target.Existing is null
			? $"The rows would be bound to package '{target.PackageName}' (binding '{target.BindingName}')."
			: $"The rows are already bound in binding '{target.Existing.BindingName}' of package "
				+ $"'{target.Existing.PackageName}', so no second binding would be written.";
	}

	// The requests a call that turns the switch makes from the row save on, besides the publish: the row save, the
	// store's designer requests (layer read, its save, the layer read-back, the database structure save) and the rights
	// read-back. The publish is counted by its own cost (OperationPermissionsSwitchStore.PublishCost: the OData gate's
	// wait plus the build), not as one request.
	private const int SwitchWriteRequests = 1 + OperationPermissionsSwitchStore.DesignerRequests + 1;

	// The same, once the rows are saved (or unchanged): the store's designer requests and the rights read-back.
	private const int SwitchStoreRequests = OperationPermissionsSwitchStore.DesignerRequests + 1;

	// The point of no return: a caller that cancelled before it gets a call that changed nothing.
	private bool StartWriting(SetObjectRightsOptions options, string label) {
		if (options.WriteGate is null || options.WriteGate.TryStartWriting()) {
			return true;
		}
		_logger.WriteError($"Error: {label}: the call was cancelled before its first write. Nothing was changed.");
		return false;
	}

	// Whether the call turns the switch, and so stores it in the object's schema.
	private static bool TurnsSwitch(Change change) =>
		change.Request.EnableOperationPermissions || change.Request.DisableOperationPermissions;

	private static bool SwitchValue(Change change) => change.Request.EnableOperationPermissions;

	private static string SwitchState(bool value) => value ? "ON" : "OFF";

	// Why the switch cannot be stored where the rows go; null when it can, or when the call does not turn it.
	private static string SwitchStoreRefusal(Change change, ObjectRightsBindingTarget target) {
		if (!TurnsSwitch(change) || target.Refused || target.SwitchInSamePackage) {
			return null;
		}
		string schemaPackages = target.SchemaPackages.Count == 0
			? "a package that could not be read"
			: $"package(s) '{string.Join("', '", target.SchemaPackages)}'";
		string why = target.OwnBindingHere
			? $" The rows are already bound in '{target.PackageName}' (binding '{target.BindingName}'), so naming another "
				+ "package is refused while that binding exists: add a replacing schema of the object to "
				+ $"'{target.PackageName}', or remove that binding and name a package that holds a layer of the schema."
			: target.BasePackageLocked
				? " Its own package is locked (a product object), so the switch can only go into a replacing object in an "
					+ "editable package (InstallType 0): create a replacing object of it in such a package, then pass "
					+ "package naming that package."
				: " Pass package naming a package that holds a layer of the schema and is unlocked (InstallType 0).";
		return $"the 'Use operation permissions' switch is stored in the object's schema, in {schemaPackages}, and is "
			+ $"written into the schema layer of the package that receives the rows, '{target.PackageName}', which holds "
			+ $"no layer of that schema.{why} Nothing was changed.";
	}

	// The fact a write that turns the switch adds to the plan (preview and confirmation alike).
	private static string DescribeSwitchStore(Change change, ObjectRightsBindingTarget target, string switchRefusal) {
		if (!TurnsSwitch(change)) {
			return null;
		}
		return switchRefusal is not null
			? $"The call would be refused: {switchRefusal}"
			: $"The switch is also stored {SwitchState(SwitchValue(change))} in the object's schema layer in package "
				+ $"'{target.PackageName}': if that layer holds the other value it is saved and the configuration "
				+ "published, which can take minutes; if it already holds it, the configuration is published only when the "
				+ "object ran with the other value, or get-object-rights listed it, before the call. The call succeeds only "
				+ "once get-object-rights reads the switch back and the object runs with it.";
	}

	private void WriteSwitchPreview(Change change, ObjectRightsBindingTarget target, string switchRefusal) {
		string fact = DescribeSwitchStore(change, target, switchRefusal);
		if (fact is not null) {
			_logger.WriteInfo($"  {fact}");
		}
	}

	// A confirmed call whose rows are already in place: stores (and publishes) the switch when it turns, then reads it
	// back from get-object-rights. Returns the exit code when that failed, null to go on to the binding.
	private int? StoreSwitchUnchanged(ObjectRightsCallReport report, Change change,
		ObjectRightsBindingTarget target, CreatioRequestOptions requestOptions) {
		if (!TurnsSwitch(change)) {
			return null;
		}
		bool value = SwitchValue(change);
		report.SiteChange = ObjectRightsSiteChange.Unknown;
		if (StoreSwitch(change, target, publishWhenStored: false, rowsSent: false, requestOptions,
				out bool wrote) is int failed) {
			return failed;
		}
		if (!wrote) {
			report.SiteChange = ObjectRightsSiteChange.None;
			return null;
		}
		ObjectRightsInfo actual = _reader.GetObjectRights(change.SchemaName, requestOptions);
		if (!actual.IsRead) {
			_logger.WriteError($"Error: {change.Label}: the switch was stored {SwitchState(value)} and published, but NOT "
				+ $"verified — on the read-back {actual.FailureReason}. Check it with get-object-rights.");
			return 1;
		}
		bool now = actual.AdministratedByOperations;
		string readBy = "get-object-rights reads";
		// The publish rebuilds the running object from its layers, so the switch it runs with is read as well.
		if (now == value) {
			if (ObjectRightsCommandInput.TryReadRunningSwitches(_runtimeSchemaReader, change.SchemaName, requestOptions,
					out ObjectPermissionSwitches running, out string error)) {
				now = running.Operations;
				readBy = "the object runs with";
			} else {
				_logger.WriteWarning($"Warning: {change.Label}: whether the object runs with operation permissions "
					+ $"{SwitchState(value)} after the publish was not checked: {error}.");
			}
		}
		if (now != value) {
			_logger.WriteError($"Error: {change.Label}: the switch was stored {SwitchState(value)} in the object's schema "
				+ $"layer in package '{target.PackageName}' and published, but {readBy} operation "
				+ $"permissions {SwitchState(now)}. Publishing again does not change that when a "
				+ "layer of the object's schema in a package that depends on "
				+ $"'{target.PackageName}' holds {SwitchState(!value)} and decides the value: read get-entity-schema-properties "
				+ "in each package that has the object, and set it there, or compile the configuration with compile-creatio "
				+ "(ask the user first: it reloads the application for every user) as the manual fallback.");
			return 1;
		}
		report.SiteChange = ObjectRightsSiteChange.Applied;
		return null;
	}

	// Stores the switch the call turns in the object's schema layer. Returns the exit code when that failed, null when
	// it was stored, was already stored, or the call does not turn it. publishWhenStored: the object ran with the other
	// value, or the rights service listed it, before the call. rowsSent: the row save already sent the new
	// value to SaveAdministratedObject, so the running application may hold it whatever happens here. wrote: the store
	// saved or published, so the switch is due a read-back.
	private int? StoreSwitch(Change change, ObjectRightsBindingTarget target, bool publishWhenStored, bool rowsSent,
		CreatioRequestOptions requestOptions, out bool wrote) {
		wrote = false;
		if (!TurnsSwitch(change)) {
			return null;
		}
		bool value = SwitchValue(change);
		string state = SwitchState(value);
		string package = $"package '{target.PackageName}'";
		// What the running application may hold, by what the schema layer holds after the failure.
		string treatedAs = value ? "restricted by its rows" : "open to all internal users";
		string Runtime(string reload) => rowsSent
			? $" The rows were saved, and with them the request to turn operation permissions {state}: the running "
				+ $"application may already treat the object as {treatedAs}. {reload}"
			: "";
		string RunningNow() => rowsSent ? DescribeRunningSwitch(change.SchemaName, value, requestOptions) : "";
		if (!ObjectRightsCommandInput.HasTimeFor(requestOptions, change.SchemaName,
				new TimedStep("schema save of the switch", "the schema save, its publish and the read-backs need",
					SwitchStoreRequests, OperationPermissionsSwitchStore.PublishCost),
				() => $"the switch was not stored.{RunningNow()} The rows are not bound", _logger)) {
			return 1;
		}
		OperationPermissionsSwitchResult result = _switchStore.Write(change.SchemaName, target.PackageName,
			target.PackageUId, value, publishWhenStored, requestOptions);
		string retry = " Run the same call again: it stores and publishes what is missing and reads the switch back.";
		switch (result.Status) {
			case OperationPermissionsSwitchStatus.NotStored:
				_logger.WriteError($"Error: {change.Label}: the 'Use operation permissions' switch was NOT stored "
					+ $"{state} in the object's schema layer in {package}: {result.Error}. Nothing was published and the "
					+ $"rows are not bound.{RunningNow()}{retry}");
				return 1;
			case OperationPermissionsSwitchStatus.StoredNotPublished:
				_logger.WriteError($"Error: {change.Label}: the 'Use operation permissions' switch was stored {state} in "
					+ $"the object's schema layer in {package}, but {result.FailedStep ?? OperationPermissionsSwitchStore.PublishStep} "
					+ $"failed: {result.Error}. Nothing was published, so the rights service applies the stored value only "
					+ $"after a publish or the next reload, and get-object-rights may still read {SwitchState(!value)}; the "
					+ "rows are not bound."
					+ Runtime($"The layer holds {state} as well, so a reload keeps the object {treatedAs}.")
					+ retry + " If the re-run reports nothing to change while the object still behaves as before, compile "
					+ "the configuration with compile-creatio (ask the user first: it reloads the application for every "
					+ "user) as the manual fallback.");
				return 1;
			case OperationPermissionsSwitchStatus.OutcomeUnknown:
				_logger.WriteError($"Error: {change.Label}: storing the 'Use operation permissions' switch {state} in the "
					+ $"object's schema layer in {package} got no usable answer: {result.Error}. It may or may not be stored, and "
					+ "nothing was published; the rows are not bound. Read the layer with get-entity-schema-properties "
					+ $"package-name='{target.PackageName}' and the object with get-object-rights."
					+ RunningNow()
					+ retry);
				return 1;
			case OperationPermissionsSwitchStatus.PublishOutcomeUnknown:
				_logger.WriteError($"Error: {change.Label}: the 'Use operation permissions' switch was stored {state} in "
					+ $"the object's schema layer in {package} and the publish was sent, but it got no usable answer: "
					+ $"{result.Error}. The configuration may have been published, or the build may still be running; the "
					+ "rows are not bound." + Runtime($"The layer holds {state} as well, so a reload keeps the object {treatedAs}.")
					+ " Wait a few minutes, then run the same call again: it publishes only if get-object-rights still reads "
					+ $"{SwitchState(!value)} or the object still runs with {SwitchState(!value)}, and it binds the rows.");
				return 1;
			case OperationPermissionsSwitchStatus.Stored:
				wrote = true;
				_logger.WriteInfo($"  The 'Use operation permissions' switch was stored {state} in the object's schema "
					+ $"layer in {package} and the configuration was published.");
				return null;
			case OperationPermissionsSwitchStatus.Published:
				wrote = true;
				_logger.WriteInfo($"  The object's schema layer in {package} already held the switch {state}, but the "
					+ "object ran with the other value, or the rights service listed it, so the configuration was published.");
				return null;
			default:
				return null;
		}
	}

	// What the object runs with after its rows went out with the new switch and the package layer was not written, or may
	// not have been. Whether SaveAdministratedObject keeps the value over a reload depends on the Creatio version, so
	// the text does not say.
	private string DescribeRunningSwitch(string schemaName, bool requested, CreatioRequestOptions requestOptions) {
		string saved = " The rows were saved, and with them the request to turn operation permissions "
			+ $"{SwitchState(requested)}.";
		if (!ObjectRightsCommandInput.TryReadRunningSwitches(_runtimeSchemaReader, schemaName, requestOptions,
				out ObjectPermissionSwitches running, out string error)) {
			return $"{saved} clio could not read whether the object runs with them ON or OFF now ({error}): it may be "
				+ "restricted by its rows or open to all internal users. Read it with get-entity-schema-properties "
				+ "without package-name.";
		}
		string still = running.Operations == requested ? "" : "still ";
		string access = running.Operations ? "restricted by its rows" : "open to all internal users";
		return $"{saved} The object {still}runs with operation permissions {SwitchState(running.Operations)} now, so it "
			+ $"is {access}. Whether that lasts after the application reloads is not known.";
	}

	// Binds the rows stored now; the rows themselves are already saved and verified, so a failed binding says so and
	// names the step that completes it: the roles to bind first when no package carries them, else the re-run.
	private int BindRows(ObjectRightsCallReport report, Change change, ObjectRightsBindingTarget target, Guid schemaUId,
		ObjectRightsState state, CreatioRequestOptions requestOptions) {
		report.PackageBinding = ObjectRightsPackageOutcome.Unknown;
		ObjectRightsBindingResult result = _binder.Bind(target, change.SchemaName, schemaUId);
		report.PackageBinding = PackageOutcome(result.Status);
		// Creatio saved the binding, or there is no row to bind: no role is missing.
		if (result.Status is ObjectRightsBindingStatus.Written or ObjectRightsBindingStatus.Removed
			or ObjectRightsBindingStatus.NothingToBind) {
			report.UnboundRoles = [];
		}
		string package = $"package '{target.PackageName}'";
		switch (result.Status) {
			case ObjectRightsBindingStatus.Failed:
				string repeat = RepeatAdvice(change, target, state);
				UnboundRolesResult found = _unboundRoles.Find(GranteeIds(state), RoleCheckOptions(requestOptions));
				report.UnboundRoles = SaysWhichRoles(found) ? found.Roles : null;
				_logger.WriteError($"Error: {change.Label}: the operation permissions are in place, but they are NOT "
					+ $"bound to {package}: {result.Error}. "
					+ (found.Roles.Count > 0
						? UnboundRoleText.Describe(found.Roles, target.PackageName, repeat, UnboundRoleSubject.ObjectRights)
						: repeat)
					+ (found.Error is null
						? string.Empty
						: $" Whether a package carries every role these rows name could not be read ({found.Error}): "
							+ "a role in no package is a cause that a repeat does not cure. A preview checks it."));
				return 1;
			case ObjectRightsBindingStatus.Unconfirmed:
				_logger.WriteError($"Error: {change.Label}: the operation permissions are in place, but whether they are "
					+ $"bound to {package} is NOT known: the write got no verdict from the site ({result.Error}). "
					+ RepeatAdvice(change, target, state));
				return 1;
			case ObjectRightsBindingStatus.LeftToExisting:
				_logger.WriteWarning($"  The rows are already bound in binding '{target.Existing.BindingName}' of package "
					+ $"'{target.Existing.PackageName}', so no second binding was written to {package}. That binding is "
					+ "not updated by this call: keep it in step with get-object-rights, or remove it and run the call "
					+ "again to bind the rows here."
					+ (change.Request.Layout is { Kind: RowLayoutKind.Remove }
						? " It still ships the removed row, so a site that installs it gets that row back."
						: ""));
				return 0;
			case ObjectRightsBindingStatus.NothingToBind:
				_logger.WriteInfo($"  The object has no stored rows, so there is nothing to bind to {package}.");
				return 0;
			case ObjectRightsBindingStatus.Removed:
				_logger.WriteInfo($"  The object has no stored rows, so binding '{target.BindingName}' was removed from "
					+ $"{package}.");
				break;
			default:
				_logger.WriteInfo($"  Bound to {package}: binding '{target.BindingName}' holds the {result.RowCount} "
					+ "stored row(s) in priority order.");
				break;
		}
		WriteBindingNotes(change, target, state);
		return 0;
	}

	private static ObjectRightsPackageOutcome PackageOutcome(ObjectRightsBindingStatus status) => status switch {
		ObjectRightsBindingStatus.Written => ObjectRightsPackageOutcome.Bound,
		ObjectRightsBindingStatus.Removed => ObjectRightsPackageOutcome.Removed,
		ObjectRightsBindingStatus.NothingToBind => ObjectRightsPackageOutcome.NothingToBind,
		ObjectRightsBindingStatus.LeftToExisting => ObjectRightsPackageOutcome.LeftToExisting,
		ObjectRightsBindingStatus.Unconfirmed => ObjectRightsPackageOutcome.Unknown,
		_ => ObjectRightsPackageOutcome.Failed
	};

	// An unfinished check that found no role is not "none is missing".
	private static bool SaysWhichRoles(UnboundRolesResult found) => found.Error is null || found.Roles.Count > 0;

	// The check reads the site's role bindings one by one, so under a call budget (MCP) it gets a share of its own: an
	// MCP client may drop an answer that comes too late, and what was saved matters more than the roles' names.
	private static readonly TimeSpan RoleCheckBudget = TimeSpan.FromSeconds(20);

	private static CreatioRequestOptions RoleCheckOptions(CreatioRequestOptions requestOptions) {
		if (requestOptions?.Deadline is not { } deadline) {
			return requestOptions;
		}
		TimeSpan remaining = deadline.Remaining;
		return requestOptions with {
			MaxAttempts = 1,
			Deadline = new RequestDeadline(remaining < RoleCheckBudget ? remaining : RoleCheckBudget)
		};
	}

	private static IEnumerable<Guid> GranteeIds(ObjectRightsState state) => state.Roles.Select(row => row.GranteeId);

	// The call that binds the rows as they are now. A removal cannot be repeated (the role has no row any more), so a
	// call that turns the switch to the value it already has does it. That call needs a layer of the schema in the
	// package; without one, a grant a remaining row already holds does it, which needs the switch ON.
	private static string RepeatAdvice(Change change, ObjectRightsBindingTarget target, ObjectRightsState state) {
		if (change.Request.Layout is not { Kind: RowLayoutKind.Remove }) {
			return "Run the same call again: it changes no row and binds them.";
		}
		string call = $"Run set-object-rights on the object with package={target.PackageName} and ";
		if (target.SwitchInSamePackage) {
			return call + "only "
				+ (state.AdministratedByOperations ? "enable-operation-permissions" : "disable-operation-permissions")
				+ ", which it already has: it changes no row and binds them.";
		}
		RoleOperationRights held = state.AdministratedByOperations
			? state.Roles.FirstOrDefault(row => OperationNames(row).Length > 0
				&& state.Roles.Count(other => other.GranteeId == row.GranteeId) == 1)
			: null;
		return held is null
			? $"No repeat binds them now: {target.PackageName} holds no layer of the object's schema. The next call that "
				+ "changes these rows does."
			: call + $"grantee={held.GranteeId} operations={OperationNames(held)}, which that role already has: it changes no "
				+ "row and binds them.";
	}

	private static string OperationNames(RoleOperationRights row) => string.Join(",", new[] {
		row.CanRead ? "read" : null, row.CanCreate ? "create" : null, row.CanEdit ? "edit" : null,
		row.CanDelete ? "delete" : null
	}.Where(name => name is not null));

	// Creatio refuses a binding whose row names a role that no package carries, so a call that adds a row for such a
	// role would leave the rights on the site and out of the package: it is refused before its first write, naming the
	// role, whatever its kind. Only the roles the call adds are checked: a row the object already holds is left to the
	// binding, which names it if it fails, so a move, a revoke or the removal of such a row is never blocked by another
	// one. A check that cannot be read lets the call go on: a role scan that runs out of time must not block a grant to a
	// role a package does carry.
	private bool RefuseUnboundRoles(ObjectRightsCallReport report, Change change, ObjectRightsBindingTarget target,
		ObjectRightsState before, ObjectRightsState after, CreatioRequestOptions requestOptions) {
		HashSet<Guid> stored = [.. GranteeIds(before)];
		Guid[] added = GranteeIds(after).Where(stored.Add).ToArray();
		if (target.Existing is not null || added.Length == 0) {
			return false;
		}
		UnboundRolesResult found = _unboundRoles.Find(added, RoleCheckOptions(requestOptions));
		string refusal = UnboundRoleText.Refusal(found, target.PackageName, UnboundRoleSubject.ObjectRightsGrant);
		if (refusal is not null) {
			report.UnboundRoles = found.Roles;
			_logger.WriteError($"Error: {change.Label}: the rows could not be bound to package '{target.PackageName}'. "
				+ refusal);
			return true;
		}
		if (found.Error is not null) {
			_logger.WriteWarning($"  Whether a package carries {RoleCountLabel(added.Length)} this call adds could not be "
				+ $"read ({found.Error}). The call goes on; if the binding fails after the save, its error names the role.");
		}
		return false;
	}

	private static string RoleCountLabel(int count) => count == 1 ? "the role" : "every role";

	// Names the roles that would keep the rows out of the package, before anything is written: a role the call adds
	// stops the call before its first write; a row the object already holds fails the binding after it.
	private void PreviewUnboundRoles(ObjectRightsCallReport report, ObjectRightsBindingTarget target, string switchRefusal,
		ObjectRightsState before, ObjectRightsState after, CreatioRequestOptions requestOptions) {
		if (target.Refused || switchRefusal is not null || target.Existing is not null) {
			return;
		}
		UnboundRolesResult found = _unboundRoles.Find(GranteeIds(after), RoleCheckOptions(requestOptions));
		report.UnboundRoles = SaysWhichRoles(found) ? found.Roles : null;
		if (found.Error is not null) {
			_logger.WriteWarning("  Whether a package carries every role these rows name could not be read "
				+ $"({found.Error}). A role the call adds that is in no package may refuse the call before any write (if "
				+ "the call's own check gets no answer either, the call goes on and the binding fails after the save); a "
				+ "row the object already holds would fail the binding after the save.");
		}
		if (found.Roles.Count == 0) {
			return;
		}
		HashSet<Guid> stored = [.. GranteeIds(before)];
		_logger.WriteWarning(found.Roles.Any(role => !role.ParentOnly && !stored.Contains(role.Id))
			? "  The call would be refused before any write. " + UnboundRoleText.Describe(found.Roles,
				target.PackageName, "Then make this call.", UnboundRoleSubject.ObjectRightsGrant)
			: "  The rights would be saved, but the binding would FAIL. " + UnboundRoleText.Describe(found.Roles,
				target.PackageName, "Then make this call.", UnboundRoleSubject.ObjectRights));
	}

	// What travels with the binding and what does not.
	private void WriteBindingNotes(Change change, ObjectRightsBindingTarget target, ObjectRightsState state) {
		string switchPackages = string.Join("', '", target.SchemaPackages);
		_logger.WriteInfo(target.SwitchInSamePackage
			? $"  The 'Use operation permissions' switch is part of the object's schema, which package "
				+ $"'{target.PackageName}' also holds, so it travels with the binding."
			: $"  The 'Use operation permissions' switch is part of the object's schema, in package(s) "
				+ $"'{switchPackages}', not in '{target.PackageName}': it travels with that schema, so install both.");
		if (!state.AdministratedByOperations) {
			_logger.WriteInfo("  Operation permissions are OFF: the bound rows decide nothing until they are turned on.");
		}
		string[] localRoles = state.Roles
			.Where(row => row.GranteeId != SysAdminUnitIds.AllEmployees && row.GranteeId != SysAdminUnitIds.AllPortalUsers)
			.Select(row => $"'{ObjectRightsSupport.Display(row.GranteeName)}' ({row.GranteeId})")
			.Distinct()
			.ToArray();
		if (localRoles.Length > 0) {
			_logger.WriteInfo($"  The rows name their roles by id, so on another site they apply only where these roles "
				+ $"exist with the same id: {string.Join(", ", localRoles)}. A role created on this site must be "
				+ "shipped too.");
		}
		if (change.Request.Layout is { Kind: RowLayoutKind.Remove }) {
			_logger.WriteInfo("  The removed row left the binding. A site that already installed the package keeps it: "
				+ "package install adds and updates rows, it never deletes them.");
		}
	}

	private void WriteFacts(IEnumerable<string> facts) {
		foreach (string fact in facts) {
			_logger.WriteInfo($"  {fact}");
		}
	}

	private static bool TryParseOperations(string raw, out IReadOnlyCollection<ObjectOperation> operations,
		out string error) {
		error = null;
		List<ObjectOperation> parsed = new();
		foreach (string token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			if (!ObjectOperationNames.TryParse(token, out ObjectOperation operation)) {
				operations = Array.Empty<ObjectOperation>();
				error = $"Error: --operations: unknown operation '{ObjectRightsSupport.Display(token)}'. Use "
					+ $"{ObjectOperationNames.Accepted}.";
				return false;
			}
			parsed.Add(operation);
		}
		if (parsed.Count == 0) {
			// Given but empty ("", " ", ","): the value the approval shows names no operation.
			operations = Array.Empty<ObjectOperation>();
			error = $"Error: --operations: no operation given. Use {ObjectOperationNames.Accepted}.";
			return false;
		}
		operations = parsed.Distinct().OrderBy(op => op).ToArray();
		return true;
	}
}
