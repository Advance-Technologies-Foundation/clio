using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools.ProcessDesigner;

/// <summary>
/// MCP tool that changes an existing dynamic case (DCM) in place: its stage list, stage groups, captions and colours,
/// the steps inside its stages and when a stage moves on, its caption, or whether it is enabled.
/// </summary>
public class ModifyDynamicCaseTool(
	ModifyDynamicCaseCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) : BaseTool<ModifyDynamicCaseOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ModifyDynamicCaseToolName = "modify-dynamic-case";

	/// <summary>The canonical field list echoed back when an unknown argument key is refused.</summary>
	internal const string ValidArgsHint = "Valid: environment-name, case-name, case-uid, entity-schema-name, stages, "
		+ "caption, filter, remove-filter, enabled, confirm-running-instances, confirm-stage-records, "
		+ "confirm-value-rename, confirm-all-records, dry-run; for a column change: entity-schema-name, stage-column-name, "
		+ "filter-column-name, package-name, deactivate-cases, dry-run.";

	/// <summary>The arguments of a column change, named back when one is sent without stage-column-name or filter-column-name.</summary>
	internal const string ColumnChangeOnlyError = "package-name and deactivate-cases go with stage-column-name or "
		+ "filter-column-name: they belong to a change of the object's case columns, not to a change of a case.";

	/// <summary>Refusal for a column change that names a case instead of the object.</summary>
	internal const string ColumnChangeIdentityError = "stage-column-name and filter-column-name change the object's case "
		+ "settings: name the object by entity-schema-name and leave case-name and case-uid out.";

	/// <summary>Refusal for a column change sent together with a change of a case.</summary>
	internal const string ColumnChangeAloneError = "stage-column-name and filter-column-name are sent alone, with "
		+ "entity-schema-name, package-name, deactivate-cases and dry-run only: change the cases on the new column "
		+ "in a separate call.";

	/// <summary>Refusal for a call whose whole argument object is absent.</summary>
	/// <remarks>
	/// Inline rather than in the shared helper for the reason <see cref="CreateBusinessProcessTool.NullArgsError"/>
	/// gives: it runs before any field can be read.
	/// </remarks>
	internal const string NullArgsError = "args is required: the call carried no argument object. " + ValidArgsHint;

	/// <summary>The pseudo-argument the mini-contract names when the call identifies no case.</summary>
	internal const string CaseIdentityArgument = "case-name | case-uid | entity-schema-name";

	/// <summary>Minimal valid <c>args</c> object, used by the mini-contract: a dry run that writes nothing.</summary>
	internal const string MinimalExample =
		"{\"environment-name\":\"<env>\",\"entity-schema-name\":\"UsrOrder\",\"stages\":[\"New\",\"In progress\","
		+ "\"Done\"],\"dry-run\":true}";

	/// <summary>The stage item shape named back when an item carries an undeclared key.</summary>
	internal const string StageShape =
		"{\"value\": \"<lookup value Id or exact display value>\", \"caption\"?: \"...\", \"color\"?: \"#RRGGBB\", "
		+ "\"group\"?: \"<parent stage value>\" | null, \"successful\"?: false, \"steps\"?: [...], "
		+ "\"transitionType\"?: \"none\" | \"afterRequired\" | \"afterAll\"}";

	/// <summary>The stage item keys modify-dynamic-case declares; modify-dynamic-case-as-new-version reads the same
	/// list, so a key the package answers for itself (steps, transitionType) is never refused as unknown-keys.</summary>
	internal static readonly string[] StageKeys = [
		DynamicCaseStageArguments.ValueKey, DynamicCaseStageArguments.CaptionKey, DynamicCaseStageArguments.ColorKey,
		DynamicCaseStageArguments.GroupKey, DynamicCaseStageArguments.SuccessfulKey, DynamicCaseStageArguments.StepsKey,
		DynamicCaseStageArguments.TransitionTypeKey
	];

	/// <summary>
	/// Changes the case, or plans the change on a dry run, on the specified environment.
	/// </summary>
	/// <param name="args">The tool arguments; see <see cref="ModifyDynamicCaseArgs"/>.</param>
	/// <returns>The command execution result; the result document is in the log output.</returns>
	// Destructive: it rewrites the case schema, and a left-out stage is removed. Idempotent: the same declarative call
	// again finds nothing to change and answers unchanged. Destructive also keeps it out of the read-response deadline.
	[McpServerTool(Name = ModifyDynamicCaseToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		 OpenWorld = false),
	 Description("Change an existing dynamic case (DCM) in place. Read get-guidance name=process-dynamic-case-change "
		 + "first. Call describe-dynamic-case, then this tool with dry-run=true, show the user the planned diff and the "
		 + "notes and ask before writing. Name the case by case-name or case-uid, or by entity-schema-name when the "
		 + "object has one case; an inactive version named by case-name or case-uid is changed in place and stays "
		 + "inactive. To change the active case without touching what runs, use modify-dynamic-case-as-new-version. "
		 + "stages is the WHOLE desired list in order, matched to the stored stages by lookup "
		 + "value: a stage left out is removed, a new value is added, and an item member left out keeps its stored "
		 + "value. A stage shows its lookup value's name, so a stage caption renames that value for every record "
		 + "(confirm-value-rename). caption renames the case. filter gives the case a filter (which new records start "
		 + "it; the object's first filter splits all its cases by that column) and remove-filter=true removes it. "
		 + "enabled=false disables the case and true enables it; send enabled alone, on the active version only "
		 + "(invalid-request on an inactive one). Disabled, its running cases "
		 + "continue only when no other case of the object is enabled; otherwise they are cancelled at their record's "
		 + "next change of an enabled case's stage or filter column, and the record then starts the enabled case it "
		 + "fits, if any. Four writes need the user's yes first, each refused until then with what to show: "
		 + "running cases (confirm-running-instances), records in a removed stage (confirm-stage-records), a "
		 + "stage value rename (confirm-value-rename), an access-rights step with no filter, which changes EVERY "
		 + "record of its object (confirm-all-records, a separate yes). Every refusal answers outcome refused with a stable errorCode "
		 + "and writes nothing; the same call again answers unchanged. A case is interpreted: no compile-creatio and "
		 + "no restart, but open pages of the object need a reload (F5). A stage item's steps are the WHOLE step list "
		 + "of that stage (a step type is performTask, approval, openEditPage, subProcess, sendEmail or "
		 + "changeAccessRights; the guide has each shape) and transitionType says when it moves on by itself; steps "
		 + "start on real records, so ask the user first. COLUMN CHANGE, as the Cases page does it: read get-guidance "
		 + "name=process-dynamic-case-filters instead of the change guide, and call no describe-dynamic-case first: "
		 + "its dry run is the first call. entity-schema-name "
		 + "and package-name (required: where the settings rows are bound) with stage-column-name and/or filter-column-name "
		 + "(\"\" clears the filter column), sent alone; it writes the object's settings row and its portal twins and "
		 + "DEACTIVATES every enabled case of the object on another column, except one linked only to its other "
		 + "settings rows (otherRows), and no case is rebuilt: make the new ones afterwards, or enable again a disabled case the notes name. A dry "
		 + "run lists those cases in deactivatedCases; show them to the user. A write without deactivate-cases is "
		 + "refused " + DynamicCaseColumnChangeCodes.DeactivationConfirmationRequired
		 + "; set it only after their yes. No settings row is "
		 + "settings-not-found (use create-dynamic-case). A column change requires CrtProcessBuilder "
		 + DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion + " or later; everything else requires "
		 + DynamicCaseChangeRequirement.MinimumProcessBuilderVersion
		 + " or later (install-process-builder, after user approval).")]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	public CommandExecutionResult ModifyDynamicCase(
		[Description("modify-dynamic-case parameters")] [Required] ModifyDynamicCaseArgs args) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError(NullArgsError);
		}

		// The only unknown-key defence a long-tail tool has; McpToolArgumentSupport.BuildUnknownArgumentError says why.
		string argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData, ValidArgsHint);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return CommandExecutionResult.FromValidationError(argumentError);
		}

		List<string> missing = MissingRequired(args);
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return ToolMiniContract.Decorate(
				CommandExecutionResult.FromError("environment-name is required and cannot be empty."),
				missing, ForModifyDynamicCase);
		}
		if (missing.Count > 0) {
			return ToolMiniContract.Decorate(
				CommandExecutionResult.FromValidationError(
					"One of case-name, case-uid or entity-schema-name is required: name the case to change."),
				missing, ForModifyDynamicCase);
		}
		if (args.StageColumnName is not null || args.FilterColumnName is not null) {
			return ModifyColumns(args);
		}
		if (args.PackageName is not null || args.DeactivateCases == true) {
			return DynamicCaseStageArguments.Refuse(ColumnChangeOnlyError, DynamicCaseStageArguments.InvalidRequestCode);
		}
		if (args.Caption is not null && string.IsNullOrWhiteSpace(args.Caption)) {
			return DynamicCaseStageArguments.Refuse("caption cannot be empty: leave it out to keep the case caption.",
				DynamicCaseStageArguments.InvalidRequestCode);
		}
		if (!DynamicCaseStageArguments.TryRead(args.Stages ?? default, StageKeys, StageShape,
				out List<DynamicCaseStageItem> stages, out CommandExecutionResult stagesRefusal)) {
			return stagesRefusal;
		}
		if (!DynamicCaseFilterArguments.TryRead(args.Filter ?? default, out DynamicCaseFilterArgument filter,
				out CommandExecutionResult filterRefusal)) {
			return filterRefusal;
		}
		if (filter is not null && args.RemoveFilter == true) {
			return DynamicCaseStageArguments.Refuse("filter and remove-filter=true contradict each other: send one of them.",
				DynamicCaseStageArguments.InvalidRequestCode);
		}

		ModifyDynamicCaseOptions options = new() {
			Environment = args.EnvironmentName,
			CaseName = args.CaseName?.Trim(),
			CaseUId = args.CaseUId?.Trim(),
			EntitySchemaName = args.EntitySchemaName?.Trim(),
			Stages = stages,
			Caption = args.Caption?.Trim(),
			Enabled = args.Enabled,
			Filter = filter,
			RemoveFilter = args.RemoveFilter ?? false,
			ConfirmRunningInstances = args.ConfirmRunningInstances ?? false,
			ConfirmStageRecords = args.ConfirmStageRecords ?? false,
			ConfirmValueRename = args.ConfirmValueRename ?? false,
			ConfirmAllRecords = args.ConfirmAllRecords ?? false,
			DryRun = args.DryRun ?? false
		};
		return Execute(options);
	}

	// A case and the object's settings are interpreted, so the deterministic note can never contradict the response;
	// it rides success only, like on every other process-designer write.
	private CommandExecutionResult Execute(ModifyDynamicCaseOptions options) {
		CommandExecutionResult result = InternalExecute<ModifyDynamicCaseCommand>(options);
		return result.ExitCode != 0 ? result : result.WithCompileNotRequiredNote();
	}

	// The object mode of ModifyCase: a change of the object's stage or filter column. Every check here is a shape
	// check; whether the columns exist, differ and may be changed is the package's to answer.
	private CommandExecutionResult ModifyColumns(ModifyDynamicCaseArgs args) {
		if (!string.IsNullOrWhiteSpace(args.CaseName) || !string.IsNullOrWhiteSpace(args.CaseUId)
			|| string.IsNullOrWhiteSpace(args.EntitySchemaName)) {
			return DynamicCaseStageArguments.Refuse(ColumnChangeIdentityError,
				DynamicCaseStageArguments.InvalidRequestCode);
		}
		// A false flag asks for nothing, in either mode, so only a true one makes the call a change of a case too.
		if (args.Stages is not null || args.Caption is not null || args.Filter is not null || args.RemoveFilter == true
			|| args.Enabled is not null || args.ConfirmRunningInstances == true || args.ConfirmStageRecords == true
			|| args.ConfirmValueRename == true || args.ConfirmAllRecords == true) {
			return DynamicCaseStageArguments.Refuse(ColumnChangeAloneError, DynamicCaseStageArguments.InvalidRequestCode);
		}
		if (args.StageColumnName is not null && string.IsNullOrWhiteSpace(args.StageColumnName)) {
			return DynamicCaseStageArguments.Refuse("stage-column-name cannot be cleared: a case needs a stage column. "
				+ "Leave it out to keep the stage column.", DynamicCaseStageArguments.InvalidRequestCode);
		}
		if (string.IsNullOrWhiteSpace(args.PackageName)) {
			return DynamicCaseStageArguments.Refuse("package-name is required for a column change: the editable "
				+ "package the object's case settings rows are bound into, so the new column ships with it.",
				DynamicCaseStageArguments.InvalidRequestCode);
		}
		ModifyDynamicCaseOptions options = new() {
			Environment = args.EnvironmentName,
			EntitySchemaName = args.EntitySchemaName.Trim(),
			StageColumnName = args.StageColumnName?.Trim(),
			// A blank filter-column-name is the request to clear the filter column, sent on as "".
			FilterColumnName = args.FilterColumnName?.Trim(),
			PackageName = args.PackageName.Trim(),
			DeactivateCases = args.DeactivateCases ?? false,
			DryRun = args.DryRun ?? false
		};
		return Execute(options);
	}

	/// <summary>The mini-contract returned when a required argument is missing.</summary>
	/// <param name="missing">The required arguments the call lacked.</param>
	internal static string ForModifyDynamicCase(IReadOnlyList<string> missing) => ToolMiniContract.Build(
		ModifyDynamicCaseToolName,
		missing,
		[
			"environment-name (registered environment)",
			"case-name, case-uid or entity-schema-name (the case, or its object when the object has one case)",
			"optional: stages, caption, filter, remove-filter, enabled, confirm-running-instances, "
				+ "confirm-stage-records, confirm-value-rename, confirm-all-records, dry-run (see the tool description)",
			"column change, with entity-schema-name and package-name only: stage-column-name and/or filter-column-name (\"\" "
				+ "clears it), deactivate-cases, dry-run"
		],
		MinimalExample);

	private List<string> MissingRequired(ModifyDynamicCaseArgs args) {
		List<string> missing = [];
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			missing.Add("environment-name");
		}
		if (string.IsNullOrWhiteSpace(args.CaseName) && string.IsNullOrWhiteSpace(args.CaseUId)
			&& string.IsNullOrWhiteSpace(args.EntitySchemaName)) {
			missing.Add(CaseIdentityArgument);
		}
		return missing;
	}
}

/// <summary>
/// MCP arguments for the <c>modify-dynamic-case</c> tool (kebab-case wire keys, repo convention).
/// </summary>
public sealed record ModifyDynamicCaseArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("case-name")]
	[property: Description("The case's schema name: any member of its version family.")]
	string CaseName = null,

	[property: JsonPropertyName("case-uid")]
	[property: Description("The case's schema UId: any member of its version family.")]
	string CaseUId = null,

	[property: JsonPropertyName("entity-schema-name")]
	[property: Description("The object's schema name (e.g. UsrOrder); a unique caption is resolved. Accepted only "
		+ "when it has exactly one case (else case-ambiguous with the list); for a column change (stage-column-name / "
		+ "filter-column-name) it names the object whatever its number of cases.")]
	string EntitySchemaName = null,

	// JsonElement, not a typed list: an array of stage objects, an array of strings and a string holding either are
	// all accepted, an undeclared item key is refused instead of being dropped by the binder, and an explicit
	// "group": null stays apart from an absent key. Nullable because the schema exporter serializes a parameter's
	// default value, and default(JsonElement) has none.
	[property: JsonPropertyName("stages")]
	[property: Description("Optional WHOLE desired stage list in order: an array of {\"value\": \"<lookup value Id or "
		+ "exact display value>\", \"caption\"?, \"color\"?: \"#RRGGBB\", \"group\"?, \"successful\"?} (a bare string "
		+ "is {\"value\"}). A stored stage left out is removed with its steps and their conditions (refused "
		+ "stage-is-condition-target while a kept step's condition still moves records to it); a member left out "
		+ "keeps its stored value. group: the "
		+ "parent stage's value, a stage of the list in no group itself (one level); \"group\": null takes the stage out "
		+ "of its group. successful: false for a stage of the final group (the last top-level stage and its members) "
		+ "that ends the case unsuccessfully. caption renames the stage's lookup value for every record "
		+ "(a stage shows its value's name), only with confirm-value-rename. steps: the stage's whole ordered step list "
		+ "(type performTask, approval, openEditPage, subProcess, sendEmail or changeAccessRights; a stored step left out "
		+ "is removed; omit to keep them); transitionType: none, afterRequired or afterAll. Omit "
		+ "to keep the stages.")]
	JsonElement? Stages = null,

	[property: JsonPropertyName("caption")]
	[property: Description("Optional new case caption; omit to keep it.")]
	string Caption = null,

	// JsonElement for the reason stages gives: an object or a string holding one, and an undeclared key refused.
	[property: JsonPropertyName("filter")]
	[property: Description("Optional new case filter: {\"column\": \"<lookup column of the object, not the stage "
		+ "column>\", \"values\": [\"<value Id or exact display value>\", ...]} or {\"column\": \"...\", \"empty\": "
		+ "true}. It decides which NEW records start the case; omit to keep the filter.")]
	JsonElement? Filter = null,

	[property: JsonPropertyName("remove-filter")]
	[property: Description("Optional: true removes the case's filter, so it starts for every new record; refused while "
		+ "the object's cases are split by a filter column (filter-required).")]
	bool? RemoveFilter = null,

	[property: JsonPropertyName("enabled")]
	[property: Description("Optional: false disables the case (new records start none; its running cases continue only "
		+ "when no other case of the object is enabled, otherwise they are cancelled at their record's next change "
		+ "of an enabled case's stage or filter column), true enables it. Send it alone, with no other change, to the active version only.")]
	bool? Enabled = null,

	[property: JsonPropertyName("confirm-running-instances")]
	[property: Description("LEAVE IT OUT unless the user said yes to changing a case that has running cases; never "
		+ "set it on your own. Without it such a change is refused (running-instances-confirmation-required) with "
		+ "the counts to show the user.")]
	bool? ConfirmRunningInstances = null,

	[property: JsonPropertyName("confirm-stage-records")]
	[property: Description("LEAVE IT OUT unless the user said yes to removing a stage that records hold (finished "
		+ "cases included); never set it on your own. Without it such a removal is refused "
		+ "(stage-records-confirmation-required) with the counts.")]
	bool? ConfirmStageRecords = null,

	[property: JsonPropertyName("confirm-value-rename")]
	[property: Description("LEAVE IT OUT unless the user said yes to renaming the stage's lookup value, which every "
		+ "record shares; never set it on your own. Without it a stage caption change is refused "
		+ "(value-rename-confirmation-required).")]
	bool? ConfirmValueRename = null,

	[property: JsonPropertyName("confirm-all-records")]
	[property: Description("LEAVE IT OUT unless the user said yes, SEPARATELY, to an access-rights step with no "
		+ "filter, which changes the rights on EVERY record of its object each time a record enters the stage; never "
		+ "set it on your own. Without it such a step is refused (step-acts-on-all-records).")]
	bool? ConfirmAllRecords = null,

	[property: JsonPropertyName("dry-run")]
	[property: Description("Run every check and return the planned diff without writing anything; default false.")]
	bool? DryRun = null,

	[property: JsonPropertyName("stage-column-name")]
	[property: Description("Column change only: the object's new stage column (a lookup column of the object, not "
		+ "the filter column); needs entity-schema-name and no case change. It cannot be cleared. Omit to keep it.")]
	string StageColumnName = null,

	[property: JsonPropertyName("filter-column-name")]
	[property: Description("Column change only: the object's new filter column, which splits its cases (a lookup "
		+ "column, not the stage column); \"\" clears it. Needs entity-schema-name and no case change. Omit to keep it.")]
	string FilterColumnName = null,

	[property: JsonPropertyName("package-name")]
	[property: Description("Column change only, and required there: the editable package the object's settings rows "
		+ "are bound into, so the new column ships with it. Refused without stage-column-name or filter-column-name.")]
	string PackageName = null,

	[property: JsonPropertyName("deactivate-cases")]
	[property: Description("Column change only. LEAVE IT OUT unless the user said yes to deactivating the cases the "
		+ "column change leaves on another column; never set it on your own. A dry run lists those cases and their "
		+ "running cases in deactivatedCases without it; a write without it is refused "
		+ "(" + DynamicCaseColumnChangeCodes.DeactivationConfirmationRequired + ") with the same list.")]
	bool? DeactivateCases = null) {

	/// <summary>
	/// Overflow bag for top-level keys the SDK could not bind to a declared argument. Inspected by the tool so a
	/// mis-keyed argument is named back to the caller.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}
