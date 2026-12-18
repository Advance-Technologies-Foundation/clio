using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Clio.Command.WebServiceDesigner;
using Clio.Common;
using Clio.Common.ObjectRights;
using static Clio.Command.SubAgentDesigner.SubAgentDesignSchema;
using static Clio.Command.SubAgentDesigner.SubAgentSchemaRows;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// Creates and changes Workflows-mode Creatio.ai Sub-agents through the designer service the Sub-agent page uses.
/// Every check of the request runs before the first designer call, because <c>CreateNewSchema</c> (and <c>GetSchema</c>
/// of a product Sub-agent) already write operation rights that a refused change cannot take back. Only what depends on
/// the stored parameters (the type of a parameter listed without one) is checked against the schema the designer opens.
/// </summary>
public interface ISubAgentDesigner {
	/// <summary>Creates a Sub-agent in an explicit writable package.</summary>
	/// <param name="args">What to create.</param>
	/// <returns>The Sub-agent as it reads back, or why nothing was created.</returns>
	SubAgentResult Create(CreateSubAgentArgs args);

	/// <summary>
	/// Changes a Sub-agent: the stored design schema is read, the fields sent are merged into it, and the whole schema
	/// is saved. A Sub-agent in a read-only package (Creatio's or another vendor's) is changed through a replacement in
	/// the writable package the request names, as the Sub-agent page does.
	/// </summary>
	/// <param name="args">What to change.</param>
	/// <returns>The Sub-agent as it reads back, the replacement and the callers when they apply, or why nothing changed.</returns>
	SubAgentResult Modify(ModifySubAgentArgs args);
}

/// <summary>A Sub-agent status: its designer value, its <c>CopilotIntent.Status</c> lookup value, and whether a
/// Sub-agent of the status is in the Call Creatio.ai element's list, where a duplicate caption breaks it.</summary>
/// <param name="Name">The designer value, also the name the tools take.</param>
/// <param name="LookupId">The lookup value of the <c>CopilotIntent</c> virtual entity.</param>
/// <param name="IsListed">Whether the element lists a Sub-agent of the status.</param>
public sealed record SubAgentStatus(string Name, Guid LookupId, bool IsListed) {
	internal static readonly SubAgentStatus Active =
		new("Active", Guid.Parse("1d73b111-07a9-49e2-aa15-c9415cce7470"), true);

	internal static readonly SubAgentStatus InDevelopment =
		new("InDevelopment", Guid.Parse("4670b068-ad03-4364-9350-6cc61efd1b7f"), true);

	internal static readonly SubAgentStatus Deactivated =
		new("Deactivated", Guid.Parse("2c547e71-7a05-42e1-8b65-2bf63f200156"), false);

	internal static readonly IReadOnlyList<SubAgentStatus> All = [Active, InDevelopment, Deactivated];

	internal static SubAgentStatus ById(Guid lookupId) => All.FirstOrDefault(status => status.LookupId == lookupId);

	/// <summary>The status a request names, spaces and case ignored; <see langword="null"/> when it names none.</summary>
	internal static SubAgentStatus Parse(string value) {
		string text = value?.Replace(" ", string.Empty).Trim();
		return All.FirstOrDefault(item => string.Equals(text, item.Name, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>The status names a request may give.</summary>
	internal static string Names => string.Join(", ", All.Select(item => item.Name));
}

/// <inheritdoc cref="ISubAgentDesigner"/>
public sealed class SubAgentDesigner(
	ISubAgentDesignerClient client,
	IDataServiceRowReader reader,
	IWebServicePrefixReader prefixReader,
	IPackageEditabilityCheck editability,
	ISubAgentCallerFinder callerFinder,
	ISubAgentCultureResolver cultureResolver,
	ISubAgentSaveFollowUp followUp) : ISubAgentDesigner {

	private static readonly string[] IntentColumns = ["Id", "Code", "Type", "Mode", StatusColumn];

	#region Create

	/// <inheritdoc />
	public SubAgentResult Create(CreateSubAgentArgs args) {
		var errors = new List<string>();
		string code = args.Code?.Trim();
		RequireText(args.PackageName, "package-name", errors);
		RequireText(args.Caption, CaptionKey, errors);
		CheckCaptionLength(args.Caption, errors);
		RequireText(args.Prompt, PromptKey, errors);
		RequireText(args.Description, DescriptionKey, errors);
		CheckCode(code, errors);
		SubAgentStatus status = StatusOf(args.Status ?? SubAgentStatus.Active.Name, errors);
		List<PlannedParameter> inputs = PlanParameters(args.Inputs, [], isInput: true, storedKnown: true, errors);
		List<PlannedParameter> outputs = PlanParameters(args.Outputs, [], isInput: false, storedKnown: true, errors);
		ExplainReservedNames((args.Inputs ?? []).Concat(args.Outputs ?? []), errors);
		CheckUniqueNames(inputs, outputs, errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		string prefixError = CheckPrefix(code);
		if (prefixError is not null) {
			return Refused(prefixError);
		}
		(string systemMaintainer, string maintainerFailure) = editability.TryReadSystemMaintainer();
		if (maintainerFailure is not null) {
			return Refused(SubAgentPackages.Unchecked(
				$"whether package '{args.PackageName.Trim()}' can receive the Sub-agent", maintainerFailure));
		}
		(PackageRow package, string packageError) = WritablePackage(args.PackageName, "receive the Sub-agent",
			systemMaintainer);
		if (packageError is not null) {
			return Refused(packageError);
		}
		SchemaRow clash = FindSchemasNamed(reader, code).FirstOrDefault();
		if (clash is not null) {
			return Refused($"The code '{code}' is already used by {Describe(clash)}. A Sub-agent needs a code no "
				+ "schema uses, in any package: the package archive keeps one folder per code. Choose another code.");
		}
		(SubAgentCultures cultures, string culture, string cultureError) = cultureResolver.Resolve(args.Culture);
		if (cultureError is not null) {
			return Refused(cultureError);
		}
		JsonArray caption = LocalizableInAll(cultures, culture, args.Caption.Trim());
		if (status.IsListed) {
			string conflict = CaptionConflict(code,
				caption.OfType<JsonObject>().ToDictionary(item => item[CultureNameKey].ToString(),
					item => new List<string> { item["value"].ToString() }, StringComparer.OrdinalIgnoreCase),
				cultures, ReadCaptions(reader));
			if (conflict is not null) {
				return Refused(conflict);
			}
		}
		Guid uId = Guid.NewGuid();
		JsonObject schema = client.CreateNewSchema(package.UId, uId, cultures.Active);
		schema["name"] = code;
		schema[CaptionKey] = caption;
		schema[PromptKey] = args.Prompt;
		schema["intentDescription"] = args.Description;
		schema["type"] = "Skill";
		schema["status"] = status.Name;
		schema["mode"] = WorkflowsDesignerMode;
		schema["usePageContext"] = false;
		schema["useChatHistory"] = false;
		schema[InputParametersKey] = ParametersOf(inputs, [], cultures, culture);
		schema[OutputParametersKey] = ParametersOf(outputs, [], cultures, culture);
		// A new Sub-agent answers with its outputs, never with a JSON structure.
		schema[ResponseFormatJsonSchemaKey] = null;
		var notices = new List<string>();
		try {
			client.SaveSchema(schema);
		} catch (Exception exception) when (IsSaveFailure(exception)) {
			string unsaved = CreateSaveFailure(code, uId, exception, notices);
			if (unsaved is not null) {
				return Refused(unsaved);
			}
		}
		followUp.AddNotices(status, uId, notices);
		SubAgentView view = followUp.ReadBack(uId, cultures.Active, culture, schema, notices);
		return new SubAgentResult(true, SubAgent: view, Notices: notices.Count > 0 ? notices : null);
	}

	/// <summary>
	/// Why a failed create save stored nothing, or <see langword="null"/> when it did store the Sub-agent: an answer that
	/// was lost leaves the outcome unknown, so the code is looked up before the call is reported as refused.
	/// </summary>
	private string CreateSaveFailure(string code, Guid uId, Exception exception, List<string> notices) {
		IReadOnlyList<SchemaRow> rows;
		try {
			rows = FindSchemasNamed(reader, code);
		} catch (Exception) {
			// These calls take no cancellation token: an OperationCanceledException is an HTTP timeout.
			rows = [];
		}
		if (rows.Any(row => row.UId == uId)) {
			notices.Add($"The platform's answer to the save was lost ({Message(exception)}), but the Sub-agent is stored.");
			return null;
		}
		SchemaRow raced = rows.FirstOrDefault(row => row.UId != uId);
		if (raced is not null) {
			return $"{Describe(raced)} was created with the code '{code}' while this call ran; nothing was overwritten.";
		}
		return ObjectRightsSupport.LeavesOutcomeUnknown(exception)
			? $"The platform's answer to the save was lost ({Message(exception)}) and no schema '{code}' is found yet, "
				+ "so whether the Sub-agent was created is unknown. Look the code up before creating it again."
			: Message(exception);
	}

	#endregion

	#region Modify

	/// <inheritdoc />
	public SubAgentResult Modify(ModifySubAgentArgs args) {
		var errors = new List<string>();
		string code = args.Code?.Trim();
		SubAgentStatus requestedStatus = CheckModifyArgs(args, code, errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		IReadOnlyList<SchemaRow> rows = FindSchemasNamed(reader, code);
		(SchemaRow root, JsonObject intent, string rootError) = FindWorkflowsSubAgent(code, rows);
		if (rootError is not null) {
			return Refused(rootError);
		}
		SubAgentStatus storedStatus = SubAgentStatus.ById(DataServiceRow.Id(intent, StatusColumn));
		// The request alone first: what depends on the stored parameters waits for the schema the designer opens.
		CheckUniqueNames(PlanParameters(args.Inputs, [], isInput: true, storedKnown: false, errors),
			PlanParameters(args.Outputs, [], isInput: false, storedKnown: false, errors), errors);
		ExplainReservedNames((args.Inputs ?? []).Concat(args.Outputs ?? []), errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		(PackageRow target, SchemaRow replacement, string targetError) = ResolveTarget(args.PackageName, root, rows);
		if (targetError is not null) {
			return Refused(targetError);
		}
		SubAgentStatus finalStatus = requestedStatus ?? storedStatus;
		(SubAgentCultures cultures, string culture, string cultureError) = cultureResolver.Resolve(args.Culture);
		if (cultureError is not null) {
			return Refused(cultureError);
		}
		string conflict = ModifyCaptionConflict(root.Name, args.Caption, requestedStatus, finalStatus, culture,
			cultures);
		if (conflict is not null) {
			return Refused(conflict);
		}
		JsonObject schema = client.GetSchema(root.UId, cultures.Active);
		// The stored parameters come from the schema the designer just opened: CopilotIntentParameter is served from
		// the schema manager and can still show the parameters, and their types, of an earlier save.
		List<StoredParameter> stored = StoredParametersOf(schema);
		// A list the request does not send stays null: the stored parameters are kept.
		List<PlannedParameter> inputs = args.Inputs is null
			? null
			: PlanParameters(args.Inputs, Directed(stored, isInput: true), isInput: true, storedKnown: true, errors);
		List<PlannedParameter> outputs = args.Outputs is null
			? null
			: PlanParameters(args.Outputs, Directed(stored, isInput: false), isInput: false, storedKnown: true, errors);
		CheckUniqueNames(Effective(inputs, stored, isInput: true), Effective(outputs, stored, isInput: false), errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		string redirectError = RedirectToTarget(schema, root, rows, target, replacement)
			?? JsonStructureConflict(schema, root.Name, outputs);
		if (redirectError is not null) {
			return Refused(redirectError);
		}
		HashSet<string> signatureBefore = Signature(schema);
		List<string> removed = [.. Removed(inputs, stored, isInput: true), .. Removed(outputs, stored, isInput: false)];
		Merge(schema, args, cultures, culture, requestedStatus, inputs, outputs);
		HashSet<string> dependenciesBefore = null;
		if (target is not null) {
			TryReadDependencies(target, out dependenciesBefore);
		}
		string saveError = SaveChange(schema);
		if (saveError is not null) {
			return Refused(saveError);
		}
		var change = new SavedChange(root, target, replacement, SavedSchemaUId(schema, root.UId), storedStatus,
			finalStatus, !signatureBefore.SetEquals(Signature(schema)),
			rows.Where(row => IsIntent(row) && row.ExtendParent && row.UId != replacement?.UId).ToList(), removed,
			dependenciesBefore);
		return Answer(change, schema, cultures, culture);
	}

	/// <summary>Checks the request alone, before anything is read; answers the status it asks for, if any.</summary>
	private static SubAgentStatus CheckModifyArgs(ModifySubAgentArgs args, string code, List<string> errors) {
		CheckCode(code, errors);
		if (args.Caption is null && args.Prompt is null && args.Description is null && args.Status is null
			&& args.Inputs is null && args.Outputs is null) {
			errors.Add("nothing to change: send caption, prompt, description, status, inputs or outputs");
		}
		RejectBlank(args.Caption, CaptionKey, errors);
		CheckCaptionLength(args.Caption, errors);
		RejectBlank(args.Prompt, PromptKey, errors);
		RejectBlank(args.Description, DescriptionKey, errors);
		return args.Status is null ? null : StatusOf(args.Status, errors);
	}

	/// <summary>The Sub-agent the code names and its <c>CopilotIntent</c> row, or why it is not a Workflows Sub-agent.</summary>
	private (SchemaRow Root, JsonObject Intent, string Error) FindWorkflowsSubAgent(string code,
		IReadOnlyList<SchemaRow> rows) {
		SchemaRow root = rows.FirstOrDefault(row => IsIntent(row) && !row.ExtendParent);
		if (root is null) {
			SchemaRow other = rows.FirstOrDefault(row => !IsIntent(row));
			return (null, null, other is not null
				? $"'{code}' is {Describe(other)}, not a Sub-agent."
				: $"No Sub-agent has the code '{code}'. create-sub-agent creates one.");
		}
		JsonObject intent = SelectIntentRows(reader, "CopilotIntent", IntentColumns,
				new Dictionary<string, string> { ["Id"] = root.UId.ToString() })
			.FirstOrDefault(row => DataServiceRow.Id(row, "Id") == root.UId);
		if (intent is null) {
			return (null, null, NotListedAsSubAgent(reader, root, "modify-sub-agent changes"));
		}
		return IsWorkflows(intent)
			? (root, intent, null)
			: (null, null, $"'{root.Name}' is a Prompt agents (chat) Sub-agent or not a Sub-agent at all; "
				+ "modify-sub-agent changes Workflows Sub-agents only.");
	}

	/// <summary>
	/// Where the change is saved: in place for a Sub-agent in a writable package, where package-name must name no other
	/// package; else a replacement in the writable package-name, the existing one there if there is one.
	/// </summary>
	private (PackageRow Target, SchemaRow Replacement, string Error) ResolveTarget(string packageName, SchemaRow root,
		IReadOnlyList<SchemaRow> rows) {
		(string systemMaintainer, string maintainerFailure) = editability.TryReadSystemMaintainer();
		if (maintainerFailure is not null) {
			return (null, null, SubAgentPackages.Unchecked(
				$"whether the Sub-agent '{root.Name}' in package '{root.PackageName}' can be changed", maintainerFailure));
		}
		bool rootWritable = editability.Evaluate(root.PackageName, root.PackageMaintainer,
			root.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType, systemMaintainer).IsEditable;
		if (rootWritable) {
			bool otherPackage = !string.IsNullOrWhiteSpace(packageName)
				&& !string.Equals(packageName.Trim(), root.PackageName, StringComparison.OrdinalIgnoreCase);
			return otherPackage
				? (null, null, $"The Sub-agent '{root.Name}' is in package '{root.PackageName}' and is changed there; "
					+ "package-name is only for a Sub-agent in a read-only package. Leave it out.")
				: (null, null, null);
		}
		if (string.IsNullOrWhiteSpace(packageName)) {
			return (null, null, $"The Sub-agent '{root.Name}' is in "
				+ $"{SubAgentPackages.ReadOnlyPackage(root.PackageName, root.PackageMaintainer)}. It is changed, as on the "
				+ "Sub-agent page, through a replacement in a "
				+ "writable package: pass package-name. Every process that calls it then runs the replacement.");
		}
		(PackageRow target, string packageError) = WritablePackage(packageName, "receive the replacement",
			systemMaintainer);
		if (packageError is not null) {
			return (null, null, packageError);
		}
		return (target, rows.FirstOrDefault(row => IsIntent(row) && row.ExtendParent && row.PackageUId == target.UId),
			null);
	}

	/// <summary>
	/// The caption clash the change would cause: checked only for a new caption or a status sent to Active or In
	/// development, since a change of anything else does not create a clash, even where one already exists. A stored
	/// status that cannot be read is treated as listed: the caption check then runs rather than being skipped.
	/// </summary>
	private string ModifyCaptionConflict(string code, string caption, SubAgentStatus requestedStatus,
		SubAgentStatus finalStatus, string culture, SubAgentCultures cultures) {
		if (finalStatus is { IsListed: false } || (caption is null && requestedStatus is not { IsListed: true })) {
			return null;
		}
		Dictionary<string, Dictionary<string, List<string>>> captions = ReadCaptions(reader);
		Dictionary<string, List<string>> own = OwnCaptions(captions, code);
		if (caption is not null) {
			own[culture] = [caption.Trim()];
		}
		return CaptionConflict(code, own, cultures, captions);
	}

	/// <summary>
	/// Points the schema the designer opened at the target package of a replacement: the existing replacement's UId, or
	/// the new UId the designer offered. Nothing changes for a change in place.
	/// </summary>
	private static string RedirectToTarget(JsonObject schema, SchemaRow root, IReadOnlyList<SchemaRow> rows,
		PackageRow target, SchemaRow replacement) {
		if (target is null) {
			return null;
		}
		if (replacement is not null) {
			schema["uId"] = replacement.UId.ToString();
		} else if (!Guid.TryParse(schema["uId"]?.ToString(), out Guid offered) || offered == Guid.Empty
			|| rows.Any(row => row.UId == offered)) {
			// Saving another schema's UId under the target package would move or overwrite that schema.
			return $"The designer did not open a new replacement of '{root.Name}' (it answered "
				+ $"{schema["uId"]?.ToString() ?? "no UId"}); nothing was saved. Open the Sub-agent on the Sub-agent "
				+ "page to see which package it is designed in.";
		}
		schema["package"] = new JsonObject { ["uId"] = target.UId.ToString(), ["name"] = target.Name };
		return null;
	}

	private string SaveChange(JsonObject schema) {
		try {
			client.SaveSchema(schema);
			return null;
		} catch (Exception exception) when (IsSaveFailure(exception)) {
			return ObjectRightsSupport.LeavesOutcomeUnknown(exception)
				? $"The platform's answer to the save was lost ({Message(exception)}), so whether the change was "
					+ "stored is unknown. Read the Sub-agent before sending the change again."
				: Message(exception);
		}
	}

	private static Guid SavedSchemaUId(JsonObject schema, Guid fallback) =>
		Guid.TryParse(schema["uId"]?.ToString(), out Guid uId) ? uId : fallback;

	/// <summary>The answer to a saved change: the notices, the callers when they apply, and the Sub-agent.</summary>
	private SubAgentResult Answer(SavedChange change, JsonObject schema, SubAgentCultures cultures, string culture) {
		var notices = new List<string>();
		if (change.RemovedParameters.Count > 0) {
			notices.Add($"Removed {string.Join(", ", change.RemovedParameters)}: the lists sent did not name them, and a list "
				+ "replaces the stored one whole.");
		}
		followUp.AddNotices(change.FinalStatus, change.Root.UId, notices);
		IReadOnlyList<SubAgentCaller> callers = null;
		if (change.SignatureChanged || change.StatusChanged || change.Target is not null) {
			(callers, string callersNotice) = ListCallers(change);
			notices.Add(callersNotice);
		}
		if (change.OtherReplacements.Count > 0) {
			notices.Add($"'{change.Root.Name}' also has a replacement in "
				+ string.Join(", ", change.OtherReplacements.Select(row => $"'{row.PackageName}'"))
				+ "; a process may run that replacement rather than this change.");
		}
		if (change.Target is null) {
			SubAgentView view = followUp.ReadBack(change.Root.UId, cultures.Active, culture, schema, notices);
			return new SubAgentResult(true, SubAgent: view, Callers: callers,
				Notices: notices.Count > 0 ? notices : null);
		}
		(string dependency, string dependencyNotice) = AddedDependency(change);
		string undo = change.OtherReplacements.Count > 0
			? "To drop this change (processes then run the replacement in "
				+ string.Join(", ", change.OtherReplacements.Select(row => $"'{row.PackageName}'"))
				+ $", not the original in '{change.Root.PackageName}')"
			: $"To return to the original Sub-agent in '{change.Root.PackageName}'";
		notices.Add($"{dependencyNotice} {undo}, delete the replacement by its UId and package, since it has the original "
			+ $"Sub-agent's code: delete-schema {change.Root.Name} --remote --schema-uid {change.SavedUId:D} --package-name "
			+ $"{change.Target.Name} -e <environment>. A dependency stays until it is removed with "
			+ "remove-package-dependency.");
		var replacementView = new SubAgentReplacement(change.SavedUId.ToString(), change.Target.Name,
			change.Replacement is not null, dependency);
		// A read of the product Sub-agent would write another rights row, so the answer is the saved schema.
		return new SubAgentResult(true, SubAgent: ViewOf(schema, culture), Replacement: replacementView,
			Callers: callers, Notices: notices);
	}

	/// <summary>
	/// Reads the packages the target package depends on; <see langword="false"/>, with <paramref name="dependencies"/>
	/// <see langword="null"/>, when they cannot be read.
	/// </summary>
	private bool TryReadDependencies(PackageRow target, out HashSet<string> dependencies) {
		try {
			dependencies = reader.Select("SysPackageDependency", ["DependOnPackage.Name"],
					new Dictionary<string, string> { ["SysPackage.UId"] = target.UId.ToString() })
				.Select(row => DataServiceRow.Text(row, "DependOnPackage.Name"))
				.Where(name => !string.IsNullOrEmpty(name))
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
			return true;
		} catch (Exception) {
			// The read only explains the save: before it, a failure must not refuse the change; after it, the change is
			// already saved. Either way the dependency is reported as unknown.
			dependencies = null;
			return false;
		}
	}

	/// <summary>
	/// The dependency the save added to the replacement's package, as read before and after it, and the notice that
	/// names it. The platform makes the package depend on the package of the schema the replacement extends: the product
	/// package, or the package of a replacement already there, so the dependency is measured rather than assumed.
	/// </summary>
	private (string Dependency, string Notice) AddedDependency(SavedChange change) {
		HashSet<string> after = null;
		if (change.DependenciesBefore is null || !TryReadDependencies(change.Target, out after)) {
			return (null, $"The package dependency the replacement added to '{change.Target.Name}' could not be read: "
				+ "check the package's dependencies.");
		}
		List<string> added = [.. after.Where(name => !change.DependenciesBefore.Contains(name))
			.Order(StringComparer.OrdinalIgnoreCase)];
		if (added.Count == 0) {
			return (null, $"The save added no package dependency to '{change.Target.Name}': the one the replacement "
				+ "needs was already there.");
		}
		string names = string.Join(", ", added.Select(name => $"'{name}'"));
		return (string.Join(", ", added), $"The save made '{change.Target.Name}' depend on {names}, as the Sub-agent page "
			+ "does.");
	}

	/// <summary>
	/// Every process version that calls the Sub-agent, its replacements included, and the notice that explains them.
	/// When they cannot be listed the callers are <see langword="null"/>, unknown rather than none, and the notice says so.
	/// </summary>
	private (IReadOnlyList<SubAgentCaller> Callers, string Notice) ListCallers(SavedChange change) {
		var uIds = new HashSet<Guid> { change.Root.UId, change.SavedUId };
		uIds.UnionWith(change.OtherReplacements.Select(row => row.UId));
		try {
			IReadOnlyList<SubAgentCaller> callers = callerFinder.FindCallers(uIds);
			return (callers, CallersNotice(change, callers.Count));
		} catch (Exception exception) {
			// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
			return (null, $"The change is saved, but its callers could not be listed ({Message(exception)}): they are "
				+ "unknown, not none, and repeating the change does not list them. Tell the user, and do not report the "
				+ "change as safe for its callers.");
		}
	}

	private static void Merge(JsonObject schema, ModifySubAgentArgs args, SubAgentCultures cultures, string culture,
		SubAgentStatus status, List<PlannedParameter> inputs, List<PlannedParameter> outputs) {
		if (args.Caption is not null) {
			schema[CaptionKey] = Overlay(schema[CaptionKey] as JsonArray, culture, args.Caption.Trim());
		}
		if (args.Prompt is not null) {
			schema[PromptKey] = args.Prompt;
		}
		if (args.Description is not null) {
			schema["intentDescription"] = args.Description;
		}
		if (status is not null) {
			schema["status"] = status.Name;
		}
		// A save without the mode turns the Sub-agent into a Prompt agents one; it is always sent.
		schema["mode"] = WorkflowsDesignerMode;
		if (inputs is not null) {
			schema[InputParametersKey] = ParametersOf(inputs, Items(schema[InputParametersKey]), cultures, culture);
		}
		if (outputs is not null) {
			schema[OutputParametersKey] = ParametersOf(outputs, Items(schema[OutputParametersKey]), cultures, culture);
		}
	}

	private static string CallersNotice(SavedChange change, int count) {
		if (count == 0) {
			return SubAgentCallerFinder.NoneFound;
		}
		// Every reason that applies is named: a deactivation is the most severe and comes first.
		var reasons = new List<string>();
		if (change.Deactivated) {
			reasons.Add("a deactivated Sub-agent sends its callers down their failure branch");
		} else if (change.StatusChanged && change.FinalStatus == SubAgentStatus.InDevelopment) {
			reasons.Add("it is In development now, so a call from a process that runs with the permissions of a user "
				+ $"without {SubAgentSaveFollowUp.DevelopOperation} ends InactiveIntent");
		} else if (change.StatusChanged) {
			reasons.Add($"its status changed from {change.StoredStatus?.Name ?? "unknown"} to {change.FinalStatus.Name}");
		}
		if (change.Target is not null) {
			reasons.Add("every process that calls the original Sub-agent now runs the replacement");
		}
		if (change.SignatureChanged) {
			reasons.Add("its inputs or outputs changed, so the Call Creatio.ai elements that call it are out of sync");
		}
		string why = string.Join("; ", reasons);
		string resync = change.SignatureChanged
			? " describe-business-process shows the drift of each; re-sync the writable ones."
			: string.Empty;
		return $"{count} process version(s), in all packages, call this Sub-agent and are listed in callers: {why}."
			+ $"{resync} {SubAgentCallerFinder.NotScanned}";
	}

	#endregion

	#region Checks

	private static void RequireText(string value, string name, List<string> errors) {
		if (string.IsNullOrWhiteSpace(value)) {
			errors.Add($"{name} is required");
		}
	}

	/// <summary>
	/// Refuses a caption the platform cannot store: <c>SysSchema.Caption</c> holds 250 characters, and a longer one fails
	/// the save with a database error after <c>CreateNewSchema</c> has already written the rights rows.
	/// </summary>
	private static void CheckCaptionLength(string caption, List<string> errors) {
		if (caption is not null && caption.Trim().Length > MaxCaptionLength) {
			errors.Add($"caption is {caption.Trim().Length} characters long; the platform stores at most "
				+ $"{MaxCaptionLength}");
		}
	}

	private static void RejectBlank(string value, string name, List<string> errors) {
		if (value is not null && string.IsNullOrWhiteSpace(value)) {
			errors.Add($"{name} cannot be empty");
		}
	}

	private string CheckPrefix(string code) {
		string prefix;
		try {
			prefix = prefixReader.Read();
		} catch (InvalidOperationException) {
			// The reader's own text ends in "Retry the call", which misleads a user who may not read system settings.
			return SubAgentPackages.Unchecked($"whether the code '{code}' starts with the environment's schema-name prefix",
				"the SchemaNamePrefix system setting could not be read");
		}
		// The platform compares the prefix case-sensitively.
		return string.IsNullOrEmpty(prefix) || code.StartsWith(prefix, StringComparison.Ordinal)
			? null
			: $"The code '{code}' must start with the environment's schema-name prefix '{prefix}' (case-sensitive).";
	}

	private static SubAgentStatus StatusOf(string value, List<string> errors) {
		SubAgentStatus status = SubAgentStatus.Parse(value);
		if (status is null) {
			errors.Add($"status '{value}' is not one of {SubAgentStatus.Names}");
		}
		return status;
	}

	private (PackageRow Package, string Error) WritablePackage(string name, string purpose, string systemMaintainer) {
		string trimmed = name.Trim();
		PackageRow package = reader.Select("SysPackage", ["UId", "Name", "Maintainer", "InstallType"],
				new Dictionary<string, string> { ["Name"] = trimmed })
			.Select(row => new PackageRow(DataServiceRow.Id(row, "UId"), DataServiceRow.Text(row, "Name"),
				DataServiceRow.Text(row, "Maintainer"),
				DataServiceRow.Int(row, "InstallType") ?? PackageEditabilityCheck.UnknownInstallType))
			.FirstOrDefault(row => string.Equals(row.Name, trimmed, StringComparison.OrdinalIgnoreCase));
		if (package is null) {
			return (null, $"Package '{trimmed}' does not exist on this environment.");
		}
		PackageEditability decision = editability.Evaluate(package.Name, package.Maintainer, package.InstallType,
			systemMaintainer);
		return decision.IsEditable
			? (package, null)
			: (null, $"Package '{package.Name}' cannot {purpose}: {decision.Reason}. Choose a writable package.");
	}

	#endregion

	#region Parameters

	/// <summary>
	/// The parameters a request lists: names checked, types resolved; a parameter that is stored keeps its stored type
	/// when the request gives none, and may keep <c>Text</c>, which a new one cannot take.
	/// </summary>
	/// <param name="storedKnown">
	/// Whether <paramref name="stored"/> holds the stored parameters; without them, a type that only a stored parameter
	/// could give is left to be decided once they are read, and is not refused.
	/// </param>
	private static List<PlannedParameter> PlanParameters(IReadOnlyList<SubAgentParameterArg> items,
		IReadOnlyList<StoredParameter> stored, bool isInput, bool storedKnown, List<string> errors) {
		string kind = isInput ? "input" : "output";
		var planned = new List<PlannedParameter>();
		foreach (SubAgentParameterArg item in items ?? []) {
			string name = CheckedName(item, kind, errors);
			if (name is null) {
				continue;
			}
			StoredParameter existing = stored.FirstOrDefault(parameter =>
				string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase));
			Guid? type = TypeOf(item, name, existing, kind, isInput, storedKnown, errors);
			// A parameter whose type was refused is still planned, so the name check sees it too; the refusal
			// recorded in errors stops the call before any planned type is used.
			planned.Add(new PlannedParameter(name, type ?? Guid.Empty, item.Caption, item.Description));
		}
		return planned;
	}

	/// <summary>The stored inputs, or the stored outputs.</summary>
	private static List<StoredParameter> Directed(IEnumerable<StoredParameter> stored, bool isInput) =>
		stored.Where(item => item.IsInput == isInput).ToList();

	/// <summary>The parameter's trimmed name, or <see langword="null"/> when the parameter cannot be planned.</summary>
	private static string CheckedName(SubAgentParameterArg item, string kind, List<string> errors) {
		if (item is null) {
			errors.Add($"an {kind} is empty");
			return null;
		}
		if (item.ExtensionData is { Count: > 0 }) {
			errors.Add($"{kind} '{item.Name}' has unknown fields: {string.Join(", ", item.ExtensionData.Keys)}; "
				+ "a parameter takes name, type, caption and description");
		}
		string name = item.Name?.Trim();
		if (string.IsNullOrEmpty(name) || !NamePattern.IsMatch(name)) {
			errors.Add($"{kind} name '{item.Name}' must start with a letter and hold only letters, digits and _");
			return null;
		}
		if (IsReservedName(name)) {
			errors.Add($"{kind} name '{name}' is reserved");
		}
		return name;
	}

	/// <summary>Says once why a reserved parameter name was refused, when one of the parameters sent has one.</summary>
	private static void ExplainReservedNames(IEnumerable<SubAgentParameterArg> parameters, List<string> errors) {
		if (parameters.Any(item => item?.Name is { } name && IsReservedName(name.Trim()))) {
			errors.Add($"the Call Creatio.ai element has its own parameters {string.Join(", ", ElementParameterNames)} "
				+ "and Files<N> slots, and a process cannot call a Sub-agent with a parameter of one of these names, "
				+ "ignoring case. Choose other names");
		}
	}

	/// <summary>
	/// Whether the Call Creatio.ai element already has a parameter of the name, ignoring case: one the user task declares
	/// or a files slot. The process tools refuse to call a Sub-agent that has a parameter of such a name.
	/// </summary>
	private static bool IsReservedName(string name) =>
		ElementParameterNames.Contains(name, StringComparer.OrdinalIgnoreCase) || FilesSlotPattern.IsMatch(name);

	/// <summary>The parameter's type: the one named, or the stored one when none is named; null when it is refused.</summary>
	private static Guid? TypeOf(SubAgentParameterArg item, string name, StoredParameter existing, string kind,
		bool isInput, bool storedKnown, List<string> errors) {
		if (string.IsNullOrWhiteSpace(item.Type)) {
			if (!storedKnown) {
				return null;
			}
			if (existing is null) {
				errors.Add($"{kind} '{name}' is new and needs a type. Allowed: "
					+ (isInput ? SubAgentDataTypes.InputTypeNames : SubAgentDataTypes.OutputTypeNames) + ".");
				return null;
			}
			if (existing.Type == Guid.Empty) {
				// Keeping a type that could not be read would save an empty type over the stored one.
				errors.Add($"the stored type of {kind} '{name}' could not be read; send its type");
				return null;
			}
			return existing.Type;
		}
		if (existing is not null && string.Equals(SubAgentDataTypes.NameOf(existing.Type.ToString()),
			item.Type.Trim(), StringComparison.OrdinalIgnoreCase)) {
			// The stored type, Text included, named as it is reported.
			return existing.Type;
		}
		Guid? type = SubAgentDataTypes.Resolve(item.Type, isInput, out string error);
		if (type is null && (storedKnown || !MayNameStoredType(item.Type))) {
			errors.Add($"{kind} '{name}': {error}");
		}
		return type;
	}

	/// <summary>
	/// Whether a type a new parameter cannot take may still be a stored parameter's type as it is reported: Text, or the
	/// UId of a type the Sub-agent page does not offer.
	/// </summary>
	private static bool MayNameStoredType(string type) {
		string text = type.Trim();
		return string.Equals(text, SubAgentDataTypes.NameOf(SubAgentDataTypes.Text.ToString()),
			StringComparison.OrdinalIgnoreCase) || Guid.TryParse(text, out _);
	}

	private static void CheckUniqueNames(IEnumerable<PlannedParameter> inputs, IEnumerable<PlannedParameter> outputs,
		List<string> errors) {
		IEnumerable<string> duplicates = (inputs ?? []).Concat(outputs ?? [])
			.GroupBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
			.Where(group => group.Count() > 1)
			.Select(group => group.Key);
		foreach (string name in duplicates) {
			errors.Add($"parameter name '{name}' is used more than once; inputs and outputs need distinct names, "
				+ "ignoring case");
		}
	}

	/// <summary>The inputs and outputs of a design schema: name, data value type and direction.</summary>
	private static List<StoredParameter> StoredParametersOf(JsonObject schema) =>
		[
			.. Items(schema[InputParametersKey]).Select(parameter => StoredParameterOf(parameter, isInput: true)),
			.. Items(schema[OutputParametersKey]).Select(parameter => StoredParameterOf(parameter, isInput: false))
		];

	private static StoredParameter StoredParameterOf(JsonObject parameter, bool isInput) =>
		new(parameter["name"]?.ToString(),
			Guid.TryParse(parameter["dataValueTypeUId"]?.ToString(), out Guid type) ? type : Guid.Empty, isInput);

	/// <summary>The stored parameters a list sent leaves out, which the save removes, named with their kind.</summary>
	private static IEnumerable<string> Removed(List<PlannedParameter> planned, List<StoredParameter> stored,
		bool isInput) =>
		planned is null
			? []
			: stored.Where(parameter => parameter.IsInput == isInput && !planned.Any(item =>
					string.Equals(item.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)))
				.Select(parameter => $"{(isInput ? "input" : "output")} '{parameter.Name}'");

	/// <summary>The parameters after the change: the planned ones, or the stored ones when the request sent none.</summary>
	private static List<PlannedParameter> Effective(List<PlannedParameter> planned, List<StoredParameter> stored,
		bool isInput) =>
		planned ?? Keep(stored, isInput);

	private static List<PlannedParameter> Keep(IEnumerable<StoredParameter> stored, bool isInput) =>
		stored.Where(parameter => parameter.IsInput == isInput)
			.Select(parameter => new PlannedParameter(parameter.Name, parameter.Type, null, null))
			.ToList();

	/// <summary>The names and types of a design schema's inputs and outputs, what a calling element is synced to.</summary>
	private static HashSet<string> Signature(JsonObject schema) =>
		[
			.. Items(schema[InputParametersKey]).Select(parameter => "in:" + ParameterSignature(parameter)),
			.. Items(schema[OutputParametersKey]).Select(parameter => "out:" + ParameterSignature(parameter))
		];

	private static string ParameterSignature(JsonObject parameter) {
		string type = parameter["dataValueTypeUId"]?.ToString();
		return $"{parameter["name"]}:{(Guid.TryParse(type, out Guid uId) ? uId.ToString("D") : type)}";
	}

	/// <summary>
	/// Why outputs cannot be saved: a Sub-agent that answers with a JSON structure (set on the Sub-agent page) has its
	/// outputs cleared by every save, so outputs sent to it would be lost while the save reports success.
	/// </summary>
	private static string JsonStructureConflict(JsonObject schema, string code, List<PlannedParameter> outputs) {
		bool answersWithJson = schema[ResponseFormatJsonSchemaKey] is JsonValue value
			&& value.TryGetValue(out string content) && !string.IsNullOrEmpty(content);
		return answersWithJson && outputs is { Count: > 0 }
			? $"The Sub-agent '{code}' answers with a JSON structure, set on the Sub-agent page, so the platform keeps no "
				+ "outputs for it and every save clears the outputs sent; nothing was saved. Leave outputs out, or switch "
				+ "the Sub-agent to output parameters on the Sub-agent page first."
			: null;
	}

	/// <summary>
	/// The design-schema parameters: a stored one (matched by name, ignoring case) keeps its UId and the captions of
	/// other cultures; a new one gets a new UId, its caption (its name when none is given) in every active culture and
	/// an empty description.
	/// </summary>
	private static JsonArray ParametersOf(IEnumerable<PlannedParameter> planned, IReadOnlyList<JsonObject> stored,
		SubAgentCultures cultures, string culture) {
		var result = new JsonArray();
		foreach (PlannedParameter parameter in planned) {
			JsonObject existing = stored.FirstOrDefault(item =>
				string.Equals(item["name"]?.ToString(), parameter.Name, StringComparison.OrdinalIgnoreCase));
			JsonObject item = existing is null
				? NewParameter(parameter, cultures, culture)
				: (JsonObject)existing.DeepClone();
			item["name"] = parameter.Name;
			item["dataValueTypeUId"] = parameter.Type.ToString("D");
			if (existing is not null && !string.IsNullOrWhiteSpace(parameter.Caption)) {
				item[CaptionKey] = Overlay(item[CaptionKey] as JsonArray, culture, parameter.Caption.Trim());
			}
			if (existing is not null && parameter.Description is not null) {
				item[DescriptionKey] = parameter.Description;
			}
			if (item[CaptionKey] is not JsonArray) {
				// The designer throws on a parameter without a caption array.
				item[CaptionKey] = Localizable(culture, parameter.Name);
			}
			result.Add(item);
		}
		return result;
	}

	private static JsonObject NewParameter(PlannedParameter parameter, SubAgentCultures cultures, string culture) {
		string caption = parameter.Caption?.Trim();
		return new JsonObject {
			["uId"] = Guid.NewGuid().ToString(),
			[CaptionKey] = LocalizableInAll(cultures, culture, string.IsNullOrEmpty(caption) ? parameter.Name : caption),
			[DescriptionKey] = parameter.Description ?? string.Empty
		};
	}

	#endregion

	#region Captions

	/// <summary>
	/// The Sub-agent whose caption a user of some active culture would see equal to the new one, trimmed and ignoring
	/// case, among the Workflows Sub-agents that are Active or In development; <see langword="null"/> when none does.
	/// </summary>
	/// <param name="code">The Sub-agent being saved, left out of the comparison.</param>
	/// <param name="own">Its captions by culture after the save.</param>
	/// <param name="cultures">The active cultures and the default one.</param>
	/// <param name="stored">Every Sub-agent's stored captions, by code and culture.</param>
	private string CaptionConflict(string code, IReadOnlyDictionary<string, List<string>> own, SubAgentCultures cultures,
		IReadOnlyDictionary<string, Dictionary<string, List<string>>> stored) {
		var others = SelectIntentRows(reader, "CopilotIntent", IntentColumns, null)
			.Where(row => IsWorkflows(row)
				&& SubAgentStatus.ById(DataServiceRow.Id(row, StatusColumn)) is { IsListed: true })
			.Select(row => DataServiceRow.Text(row, "Code"))
			.Where(other => !string.IsNullOrEmpty(other)
				&& !string.Equals(other, code, StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		foreach (string culture in cultures.Active) {
			HashSet<string> mine = Visible(own, culture, cultures.Default, code);
			foreach (string other in others) {
				stored.TryGetValue(other, out Dictionary<string, List<string>> theirs);
				string same = Visible(theirs ?? [], culture, cultures.Default, other).FirstOrDefault(mine.Contains);
				if (same is not null) {
					return $"The caption '{same}' is already used in culture {culture} by the Sub-agent '{other}', "
						+ "which is Active or In development. Two such Sub-agents with one caption break the Call "
						+ "Creatio.ai element's Sub-agent list for everyone. Choose another caption, or deactivate "
						+ "one of them.";
				}
			}
		}
		return null;
	}

	/// <summary>
	/// What a user of the culture sees: the caption in the culture, else in the default culture, else the code;
	/// trimmed, compared ignoring case. A code with several rows (a product Sub-agent and its replacements) yields all
	/// their values, so the check is the stricter one.
	/// </summary>
	private static HashSet<string> Visible(IReadOnlyDictionary<string, List<string>> captions, string culture,
		string defaultCulture, string code) {
		static List<string> ValuesIn(IReadOnlyDictionary<string, List<string>> source, string key) =>
			source.TryGetValue(key, out List<string> values)
				? values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList()
				: [];
		List<string> values = ValuesIn(captions, culture);
		if (values.Count == 0) {
			values = ValuesIn(captions, defaultCulture);
		}
		if (values.Count == 0) {
			values = [code];
		}
		return new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>
	/// The captions of the Sub-agent being changed, every value of every row it has (the product Sub-agent and its
	/// replacements): which of them a user sees depends on the installed packages, so each one is checked.
	/// </summary>
	private static Dictionary<string, List<string>> OwnCaptions(
		IReadOnlyDictionary<string, Dictionary<string, List<string>>> captions, string code) =>
		captions.TryGetValue(code, out Dictionary<string, List<string>> byCulture)
			? byCulture.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.OrdinalIgnoreCase)
			: new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

	private static JsonArray Localizable(string culture, string value) =>
		[new JsonObject { [CultureNameKey] = culture, ["value"] = value }];

	/// <summary>
	/// A new caption in every active culture, the request's culture first. The platform checks a new schema's caption
	/// in the connected user's culture only, with no fallback, so a caption in one other culture is refused as not
	/// filled in; the next save copies a caption into every culture anyway.
	/// </summary>
	private static JsonArray LocalizableInAll(SubAgentCultures cultures, string culture, string value) {
		var result = new JsonArray();
		foreach (string name in cultures.Active.Prepend(culture).Distinct(StringComparer.OrdinalIgnoreCase)) {
			result.Add(new JsonObject { [CultureNameKey] = name, ["value"] = value });
		}
		return result;
	}

	/// <summary>The captions with the culture's value replaced or added, the other cultures kept.</summary>
	private static JsonArray Overlay(JsonArray captions, string culture, string value) {
		var result = new JsonArray();
		bool replaced = false;
		foreach (JsonObject item in (captions ?? []).OfType<JsonObject>()) {
			JsonObject copy = (JsonObject)item.DeepClone();
			if (string.Equals(copy[CultureNameKey]?.ToString(), culture, StringComparison.OrdinalIgnoreCase)) {
				copy["value"] = value;
				replaced = true;
			}
			result.Add(copy);
		}
		if (!replaced) {
			result.Add(new JsonObject { [CultureNameKey] = culture, ["value"] = value });
		}
		return result;
	}

	#endregion

	#region Helpers

	private static SubAgentResult Refused(IReadOnlyList<string> errors) =>
		Refused("Nothing was saved: " + string.Join("; ", errors.Select(error => error.TrimEnd('.'))) + ".");

	private static SubAgentResult Refused(string error) => new(false, Error: error);

	/// <summary>A save the platform refused, or whose answer was lost.</summary>
	private static bool IsSaveFailure(Exception exception) =>
		exception is InvalidOperationException || ObjectRightsSupport.LeavesOutcomeUnknown(exception);

	#endregion

	private sealed record PackageRow(Guid UId, string Name, string Maintainer, int InstallType);

	private sealed record PlannedParameter(string Name, Guid Type, string Caption, string Description);

	private sealed record StoredParameter(string Name, Guid Type, bool IsInput);

	/// <summary>
	/// A saved change: where it went, its statuses, whether its parameters changed, the other replacements, and the
	/// stored parameters it removed.
	/// </summary>
	private sealed record SavedChange(SchemaRow Root, PackageRow Target, SchemaRow Replacement, Guid SavedUId,
		SubAgentStatus StoredStatus, SubAgentStatus FinalStatus, bool SignatureChanged,
		List<SchemaRow> OtherReplacements, IReadOnlyList<string> RemovedParameters, HashSet<string> DependenciesBefore) {
		public bool Deactivated =>
			FinalStatus == SubAgentStatus.Deactivated && StoredStatus != SubAgentStatus.Deactivated;

		public bool StatusChanged => FinalStatus != StoredStatus;
	}
}
