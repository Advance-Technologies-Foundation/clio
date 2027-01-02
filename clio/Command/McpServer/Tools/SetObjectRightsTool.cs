using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ObjectRights;
using Clio.Common;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP surface of <c>set-object-rights</c>: grants or revokes one role's operation permissions on ONE object, or turns
/// the object's operation permissions on or off. Destructive: the call applies the change, and the host's approval of
/// the call is the confirmation — the arguments name every access-changing transition, so the approval shows
/// everything the call can do. <c>preview</c> is a dry run that writes nothing.
/// </summary>
[McpServerToolType]
public sealed class SetObjectRightsTool(
	SetObjectRightsCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<SetObjectRightsOptions>(command, logger, commandResolver) {

	internal const string ToolName = "set-object-rights";

	internal const string ValidArguments =
		"Valid: environment-name, entity-schema-name, grantee, operations, revoke, enable-operation-permissions, "
		+ "disable-operation-permissions, exclusive, position, above, remove-row, package, preview.";

	// The call is bounded as if it ran in a worker killed at the default budget (120 s,
	// McpWorkerCallDispatcher.DefaultBudget). Today it runs in the server process (it is in no McpWorkerCohort list,
	// and as a destructive tool the read-response deadline does not cut it off), so these limits are clio's own.
	// A call without the switch makes up to ten requests in sequence: the grantee lookup, the SysSchema lookup, the
	// read and the running switches, the external-role lookup (a move or a removal only), the read and the running
	// switches again right before the save, the save, the read-back and the running switches after it. So each request gets one
	// attempt of at most 25 s, all of them share a 100 s limit, and the save is sent only while 50 s are left for it and
	// the read-back. A save that gets no answer is then still read back and reported as "may still be applied".
	// The package binding adds reads before the save (the schema's package and the rights bindings, under the call's
	// options, so they count against the window the save needs; the package lookups and the bound-row reads of
	// bindings made by hand are not bounded) and the binding write after it, which is not under the budget: an
	// interruption there leaves the rights saved and the binding stale, and re-running the same call binds them.
	// A call that adds a row for a role the object has no row for reads the role bindings before the save as well, for
	// at most 20 s of the window (SetObjectRightsCommand.RoleCheckBudget, one attempt).
	// A call that turns the switch (enable- or disable-operation-permissions) also stores it in the object's schema and
	// publishes the configuration. The publish is not one request: the OData gate first waits out a running OData
	// build (up to 90 s) and the build itself takes 25-45 s, so OperationPermissionsSwitchStore.PublishCost (135 s)
	// counts it in the time gates, and the publish request gets what is left of the call's deadline, not 60 minutes.
	// The row save goes out only while 6 x 25 s + 135 s are left, the schema save only while 5 x 25 s + 135 s are,
	// within McpSwitchCallBudget (360 s, leaving 75 s for the reads before the row save).
	// That is longer than an MCP client waits: Claude Code desktop gives up on a call after 60 s and restarts the
	// server on its next call (McpProgressHeartbeat.DefaultResponseDeadline), which would kill the publish. So a
	// switch call runs under the same heartbeat and response-deadline envelope as compile-creatio and
	// create-app-section: progress beats while it works, and if it has not finished by the response deadline (45 s by
	// default) the call answers an IN PROGRESS note and the work goes on in the server, under the object's write lease
	// and the per-environment lock (BaseTool.InternalExecute), so every clio call to that environment waits until it
	// ends: about 360 s at most from when the lock was taken (the deadline starts then), longer while the binding is
	// written after the limit. The note tells the caller to wait that out and then run the same call once more,
	// whatever get-object-rights reads: a server that died between the switch store and the binding leaves the object
	// ON with unbound rows, and the re-run (no row change, layer and rights agreeing) saves and publishes nothing and
	// binds the rows. A cancel before the first write stops the call (ObjectRightsWriteGate); after it the work cannot
	// be stopped, so the cancel answers the same note. The tool is declared ParentKillExtended, like the other tools
	// whose call builds the configuration, so moving it into a worker would not kill it at 120 s.
	internal const int McpRequestTimeoutMilliseconds = 25_000;

	internal static readonly TimeSpan McpCallBudget = TimeSpan.FromSeconds(100);

	internal static readonly TimeSpan McpSwitchCallBudget = TimeSpan.FromSeconds(360);

	/// <summary>
	/// Test seam for the response deadline of a switch call; <see langword="null"/> in production, where
	/// <see cref="McpProgressHeartbeat.DefaultResponseDeadline"/> applies.
	/// </summary>
	internal TimeSpan? ResponseDeadlineOverride { get; set; }

	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillExtended,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
	[Description("Changes object permissions. Grants or revokes OBJECT operation permissions (read/create/edit/delete) for one role on ONE object, or moves or removes that role's row — the SysEntitySchemaOperationRight / \"Object permissions\" layer (DESTRUCTIVE — changes access rights). " +
		"Works like the Object permissions designer, one object per call, for ANY role. To cover an object's lookups, read them with get-object-rights include-connected, decide per object, and make one call per object. " +
		"entity-schema-name is the object's CODE, not its title: the developer's word can be another object's title, so a title is refused with the code it belongs to, and the output shows the title next to the code ('Creatio functionality' (Feature)) — before a write, name the object to the developer by both. " +
		"grantee is a SysAdminUnit id (roles/users; names are not unique); it must exist. " +
		"A grant or revoke needs grantee and operations (read,create,edit,delete): nothing is granted by default. revoke=true clears the named operations on the role's row while KEEPING the row, as a deny. " +
		"The rows are a priority list: a user in several roles gets the highest matching row, and a row with an operation cleared denies it to users for whom it is that row. A new row goes at the lowest priority; the result names the rows above the grantee's row. " +
		"To make operations ONE role's alone (e.g. only HR can read/edit), grant them with exclusive=true (plus enable-operation-permissions when off): the role's row goes first and every other row, All employees included, has them cleared; a plain enabling grant keeps All employees with every operation ABOVE the new row, so it restricts nothing. " +
		"To change where the grantee's row sits, pass grantee with ONE of position (0 = highest) or above (a role id whose single row it goes directly above): e.g. above All employees, so a narrower role's row decides first for its members. remove-row=true deletes the grantee's row: its members are then decided by the next matching row, which can WIDEN their access. Each is a call of its own (no operations, revoke or switch flag); the other rows keep their relative order and are renumbered 0..n-1. Preview first: it lists the rows before and after and every role, external roles included, whose access widens or narrows. " +
		"The switch changes only through its flags, or the call is refused: enable-operation-permissions turns the object's operation permissions ON, with a grant or alone (from then on its rows decide who can reach it; when the object has rows but none for All employees, an All employees row with every operation is added below them); disable-operation-permissions ALONE (no grantee, operations or revoke) turns them OFF and keeps every row (the object becomes available to ALL internal users). Either flag also stores the switch in the object's schema layer in the package the rows are bound to (it must hold that schema and be unlocked, else the call is refused before any write) and publishes the configuration when that layer changes, the rights service still reads the old value or the object still runs with it (a publish can take minutes); no compile or restart beyond that, and the call succeeds only once get-object-rights reads the switch back and the object runs with it. A failure says exactly what was stored and published; re-running the same call repairs it. Such a call streams notifications/progress; if it has not finished within the MCP response deadline (45 s by default) it answers success=false with an IN PROGRESS note while the work goes on in clio, and every clio call to this environment waits until it finishes: do NOT re-run it at once; after the wait the note names, run the same call once more (it changes nothing that is already in place and binds the rows). A revoke never turns them off; one that would leave no granting row is refused. " +
		"After every successful call the object's stored rows are bound to a package (binding SysEntitySchemaOperationRight_<object code>), so they install with the app on another site: package names it, default the package of the object's schema, or the CurrentPackageId package when that one is locked (product objects; the binding then carries every row this site stores for the object); a named package that does not exist or is locked is refused before any write, naming one to use. Rows already bound by hand elsewhere are reported, not bound twice. Install adds and updates rows but never deletes them, and a row names its role by id - see get-guidance object-rights. A grant that adds a row for a role in no package is refused before any write and the role is named in unbound-roles (preview=true shows it too), when the role check can be read (otherwise the call goes on with a warning, and a binding that then fails names the role): create roles with manage-role package, or bind a functional role first. The result says which part of the call was done, also when success=false. " +
		"site-change: none | applied (in place and read back) | unknown. " +
		"package-binding: bound | removed (no rows left) | nothing-to-bind | left-to-existing (a hand-made binding holds the rows and was not updated) | failed | not-attempted | unknown (no verdict from the site, or still running: do what error says). " +
		"unbound-roles: [] = none missing, absent = not known; error or output says when the check was incomplete. " +
		"preview=true is a dry run: it writes nothing and shows what the call would change and the binding it would write. Read the result back with get-object-rights. Does NOT change column or record permissions. " +
		"Unknown or misspelled argument names are REFUSED before any read or write.")]
	public async Task<ObjectRightsToolResponse> SetObjectRights(
		[Description("Parameters: environment-name, entity-schema-name (required); grantee and operations (required for a grant or revoke); grantee and one of position, above, remove-row (to move or remove a row); revoke, enable-operation-permissions, disable-operation-permissions, exclusive, package, preview (optional).")]
		[Required]
		SetObjectRightsArgs args,
		global::ModelContextProtocol.Server.McpServer server = null,
		RequestContext<CallToolRequestParams> requestContext = null,
		CancellationToken cancellationToken = default) {
		// A long-tail tool reached through clio-run: the flat-argument classifier never sees this wrapped payload,
		// and the serializer silently DROPS unknown keys. On a destructive tool that turns a typo into the opposite
		// change ({"revok":true} binds Revoke=false and GRANTS), so refuse before any read or write.
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".", ValidArguments);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return ObjectRightsToolResponse.FromValidationError(aliasError)
				.With(ObjectRightsSiteChange.None, ObjectRightsPackageOutcome.NotAttempted);
		}
		SetObjectRightsOptions options = BuildOptions(args);
		if (!WritesSwitch(options)) {
			return Run(options);
		}
		// The work outlives the response, so a cancel cannot stop it once it writes: the gate makes the call check the
		// cancel just before its first write, and tells this answer whether that point was passed.
		ObjectRightsWriteGate gate = null;
		try {
			return await McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ToolName,
				(_, workToken) => {
					options.WriteGate = gate = new ObjectRightsWriteGate(workToken);
					return Run(options);
				},
				deadline: ResponseDeadlineOverride,
				cancellationToken: cancellationToken).ConfigureAwait(false);
		} catch (McpResponseDeadlineExceededException) {
			return StillRunning(InProgressMessage(options,
				$"This call answered at its response deadline of "
				+ $"{(ResponseDeadlineOverride ?? McpProgressHeartbeat.DefaultResponseDeadline).TotalSeconds:0} s so the "
				+ "client does not drop it"));
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			return gate is { WritingStarted: true }
				? StillRunning(InProgressMessage(options,
					"The request was cancelled after the call had started writing, so it could not be stopped"))
				: ObjectRightsToolResponse.FromValidationError(
					$"Cancelled: set-object-rights on '{options.EntitySchemaName}' was cancelled before its first write. "
					+ "Nothing was changed.")
					.With(ObjectRightsSiteChange.None, ObjectRightsPackageOutcome.NotAttempted);
		}
	}

	// The work goes on after this answer, so neither part is known.
	private static ObjectRightsToolResponse StillRunning(string message) =>
		ObjectRightsToolResponse.FromValidationError(message)
			.With(ObjectRightsSiteChange.Unknown, ObjectRightsPackageOutcome.Unknown);

	private ObjectRightsToolResponse Run(SetObjectRightsOptions options) {
		ObjectRightsToolResponse response;
		try {
			response = ObjectRightsToolResponse.From(InternalExecute<SetObjectRightsCommand>(options));
		} catch (Exception ex) {
			response = ObjectRightsToolResponse.FromError(ex);
		}
		ObjectRightsCallReport report = options.Report;
		return response.With(report.SiteChange, report.PackageBinding, report.UnboundRoles);
	}

	// A confirmed call that turns the switch: it may store the switch in the schema and publish.
	internal static bool WritesSwitch(SetObjectRightsOptions options) =>
		!options.Preview && (options.EnableOperationPermissions || options.DisableOperationPermissions);

	/// <summary>The answer of a switch call still running when the response returns.</summary>
	/// <param name="options">The call's options.</param>
	/// <param name="why">Why the call answered before it finished, as a sentence without its full stop.</param>
	internal static string InProgressMessage(SetObjectRightsOptions options, string why) {
		string state = options.EnableOperationPermissions ? "ON" : "OFF";
		return $"IN PROGRESS — set-object-rights on '{options.EntitySchemaName}' in '{options.Environment}' is still "
			+ $"running: it saves the rows, stores the 'Use operation permissions' switch {state} in the object's schema, "
			+ $"publishes the configuration and binds the rows to a package, which can take minutes. {why}; nothing is "
			+ "confirmed yet, and the work goes on in clio. Until it finishes, every clio call to this environment waits. "
			+ $"It stops itself after about {McpSwitchCallBudget.TotalSeconds:0} s, longer while the binding is written. "
			+ "Do NOT run the call again at once: wait that long, then run the SAME set-object-rights call once more, "
			+ "whatever get-object-rights reads. The re-run changes nothing that is already in place (no row save, no "
			+ "publish when the schema and get-object-rights agree), finishes what is missing, binds the rows, and says "
			+ $"what it did. Then check with get-object-rights entity-schema-name={options.EntitySchemaName}.";
	}

	/// <summary>The command options an MCP call runs with.</summary>
	/// <param name="args">The call's arguments.</param>
	/// <returns>The options, with the MCP request limits.</returns>
	internal static SetObjectRightsOptions BuildOptions(SetObjectRightsArgs args) {
		bool preview = args.Preview ?? false;
		return new SetObjectRightsOptions {
			Environment = args.EnvironmentName,
			EntitySchemaName = args.EntitySchemaName,
			Grantee = args.Grantee,
			Operations = args.Operations,
			Revoke = args.Revoke ?? false,
			Exclusive = args.Exclusive ?? false,
			EnableOperationPermissions = args.EnableOperationPermissions ?? false,
			DisableOperationPermissions = args.DisableOperationPermissions ?? false,
			Position = args.Position,
			Above = args.Above,
			RemoveRow = args.RemoveRow ?? false,
			Package = args.Package,
			Preview = preview,
			// MCP cannot prompt anyone: the host's approval of this call is the confirmation (as for
			// set-record-rights and manage-access). A preview writes nothing, so it is never confirmed.
			Confirm = !preview,
			TimeOut = McpRequestTimeoutMilliseconds,
			MaxAttempts = 1,
			CallBudget = (args.EnableOperationPermissions ?? false) || (args.DisableOperationPermissions ?? false)
				? McpSwitchCallBudget
				: McpCallBudget
		};
	}
}

/// <summary>Arguments of the <c>set-object-rights</c> MCP tool.</summary>
/// <param name="EnvironmentName">The registered environment.</param>
/// <param name="EntitySchemaName">The one object whose operation permissions change.</param>
/// <param name="Grantee">The SysAdminUnit id of the role or user; required for a grant or revoke.</param>
/// <param name="Operations">Comma-separated operations to grant or revoke; required for a grant or revoke.</param>
/// <param name="Revoke">Revoke instead of grant.</param>
/// <param name="EnableOperationPermissions">Turn operation permissions on: with a grant, or alone.</param>
/// <param name="DisableOperationPermissions">Turn operation permissions off, alone: no row changes.</param>
/// <param name="Exclusive">Make the granted operations the grantee's alone.</param>
/// <param name="Position">Move the grantee's row to this position, 0 the highest.</param>
/// <param name="Above">Move the grantee's row directly above this role's row.</param>
/// <param name="RemoveRow">Remove the grantee's row.</param>
/// <param name="Package">The package the object's rows are bound to; null for the object's own package.</param>
/// <param name="Preview">Write nothing; show what the call would change.</param>
public sealed record SetObjectRightsArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("entity-schema-name")]
	[property: Description("The one object whose operation permissions are changed, by its CODE (entity schema name). A title is refused, naming the code it belongs to.")]
	[property: Required]
	string EntitySchemaName,

	[property: JsonPropertyName("grantee")]
	[property: Description("SysAdminUnit id (role or user) to grant/revoke. Names are not unique — pass the id. Required for a grant or revoke; not given when the call only turns operation permissions on or off.")]
	string? Grantee = null,

	[property: JsonPropertyName("operations")]
	[property: Description("Comma-separated operations to grant or revoke: read,create,edit,delete. Required for a grant or revoke: nothing is granted by default. An empty value is refused.")]
	string? Operations = null,

	[property: JsonPropertyName("revoke")]
	[property: Description("Revoke the operations named in operations instead of granting them (default false). The role's row is kept, with those operations cleared.")]
	bool? Revoke = null,

	[property: JsonPropertyName("enable-operation-permissions")]
	[property: Description("Turn the object's operation permissions ON (default false, which refuses a grant on an object that does not use them yet): with grantee and operations it lets the grant turn them on; alone it turns them on with the stored rows as they are. From then on the object's rows decide who can reach it.")]
	bool? EnableOperationPermissions = null,

	[property: JsonPropertyName("disable-operation-permissions")]
	[property: Description("Turn the object's operation permissions OFF, keeping every row as it is (default false): the object becomes available to ALL internal users, and external users have no access while it is off. A call of its own: not with grantee, operations or revoke.")]
	bool? DisableOperationPermissions = null,

	[property: JsonPropertyName("exclusive")]
	[property: Description("With a grant (default false): make the named operations the grantee's ALONE. Its row moves to position 0 and every other row, All employees included, has them cleared (kept as a deny). Its row then decides EVERY operation for its members: they get exactly that row's operations (those it already held plus the named ones). Not with revoke, a row move or disable-operation-permissions.")]
	bool? Exclusive = null,

	[property: JsonPropertyName("position")]
	[property: Description("Move the grantee's row to this position, 0 the highest priority; the other rows keep their relative order and are renumbered 0..n-1. A call of its own with grantee: not with operations, revoke, above, remove-row or a switch flag. A position past the last row is refused.")]
	int? Position = null,

	[property: JsonPropertyName("above")]
	[property: Description("Move the grantee's row directly above the row of this role (SysAdminUnit id), which must have exactly one row on the object — e.g. above All employees (a29a3ba5-4b0d-de11-9a51-005056c00008), so the grantee's row decides first for its members. A call of its own, like position.")]
	string? Above = null,

	[property: JsonPropertyName("remove-row")]
	[property: Description("Remove the grantee's row (default false). Its members are then decided by the next matching row, which can WIDEN their access — unlike revoke, which keeps the row as a deny. Refused when the object uses operation permissions and no row would grant any operation. A call of its own, like position.")]
	bool? RemoveRow = null,

	[property: JsonPropertyName("package")]
	[property: Description("Package the object's operation permission rows are bound to, so they install with it on another site. Default: the package of the object's schema, or the CurrentPackageId package when that one is locked. Must exist and be editable (unlocked); otherwise the call is refused before any write and names a package to use.")]
	string? Package = null,

	[property: JsonPropertyName("preview")]
	[property: Description("Dry run (default false): write nothing and show what the call would change, the rows it affects, and whether it would be refused.")]
	bool? Preview = null
) {
	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call before any read or write.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
