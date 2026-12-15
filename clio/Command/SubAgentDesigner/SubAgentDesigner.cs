using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Clio.Command.Localization;
using Clio.Command.WebServiceDesigner;
using Clio.Common;
using Clio.Common.ObjectRights;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// Creates and changes Workflows-mode Creatio.ai Sub-agents through the designer service the Sub-agent page uses.
/// Every check runs before the first designer call, because <c>CreateNewSchema</c> (and <c>GetSchema</c> of a product
/// Sub-agent) already write operation rights that a refused change cannot take back.
/// </summary>
public interface ISubAgentDesigner {
	/// <summary>Creates a Sub-agent in an explicit writable package.</summary>
	/// <param name="args">What to create.</param>
	/// <returns>The Sub-agent as it reads back, or why nothing was created.</returns>
	SubAgentResult Create(CreateSubAgentArgs args);

	/// <summary>
	/// Changes a Sub-agent: the stored design schema is read, the fields sent are merged into it, and the whole schema
	/// is saved. A Sub-agent in a Creatio-maintained package is changed through a replacement in the writable package
	/// the request names, as the Sub-agent page does.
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
internal sealed record SubAgentStatus(string Name, Guid LookupId, bool IsListed) {
	internal static readonly SubAgentStatus Active =
		new("Active", Guid.Parse("1d73b111-07a9-49e2-aa15-c9415cce7470"), true);

	internal static readonly SubAgentStatus InDevelopment =
		new("InDevelopment", Guid.Parse("4670b068-ad03-4364-9350-6cc61efd1b7f"), true);

	internal static readonly SubAgentStatus Deactivated =
		new("Deactivated", Guid.Parse("2c547e71-7a05-42e1-8b65-2bf63f200156"), false);

	internal static readonly IReadOnlyList<SubAgentStatus> All = [Active, InDevelopment, Deactivated];

	internal static SubAgentStatus ById(Guid lookupId) => All.FirstOrDefault(status => status.LookupId == lookupId);
}

/// <inheritdoc cref="ISubAgentDesigner"/>
public sealed class SubAgentDesigner(
	ISubAgentDesignerClient client,
	IDataServiceRowReader reader,
	IWebServicePrefixReader prefixReader,
	IPackageEditabilityCheck editability,
	ICreatioRightsClient rights,
	ISubAgentCallerFinder callerFinder,
	ICreatioCultureCatalog cultureCatalog,
	IPrimaryCultureReader primaryCultureReader,
	IRetryDelay retryDelay) : ISubAgentDesigner {

	internal const string IntentManagerName = "CopilotIntentSchemaManager";
	internal const string DefaultCulture = "en-US";
	internal const int MaxCodeLength = 41;
	internal const int ReadAttempts = 3;

	/// <summary>The designer's Where to use: <c>API</c> is Workflows; anything else is Prompt agents (Chat).</summary>
	internal const string WorkflowsDesignerMode = "API";

	internal const string DevelopOperation = "CanDevelopAISkills";

	// Lookup values of the CopilotIntent virtual entity.
	internal static readonly Guid SkillTypeId = Guid.Parse("6d940b75-21c8-4a90-89ab-9867e6e4a045");
	internal static readonly Guid WorkflowsModeId = Guid.Parse("5f2dc095-4543-4972-b6bc-6599bf6bc3fd");

	/// <summary>The wait between read-back attempts; a read right after a save can fail while another writer saves.</summary>
	internal static readonly TimeSpan ReadRetryDelay = TimeSpan.FromSeconds(3);

	private static readonly Regex CodePattern = new("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

	private static readonly string[] SchemaColumns = [
		"UId", "Name", "ManagerName", "ExtendParent", "SysPackage.Name", "SysPackage.UId", "SysPackage.Maintainer",
		"SysPackage.InstallType"
	];

	#region Create

	/// <inheritdoc />
	public SubAgentResult Create(CreateSubAgentArgs args) {
		var errors = new List<string>();
		string code = args.Code?.Trim();
		RequireText(args.PackageName, "package-name", errors);
		RequireText(args.Caption, "caption", errors);
		RequireText(args.Prompt, "prompt", errors);
		RequireText(args.Description, "description", errors);
		CheckCode(code, errors);
		SubAgentStatus status = StatusOf(args.Status ?? SubAgentStatus.Active.Name, errors);
		List<PlannedParameter> inputs = PlanParameters(args.Inputs, [], isInput: true, errors);
		List<PlannedParameter> outputs = PlanParameters(args.Outputs, [], isInput: false, errors);
		CheckUniqueNames(inputs, outputs, errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		string prefixError = CheckPrefix(code);
		if (prefixError is not null) {
			return Refused(prefixError);
		}
		(PackageRow package, string packageError) = WritablePackage(args.PackageName, "receive the Sub-agent",
			editability.ReadSystemMaintainer());
		if (packageError is not null) {
			return Refused(packageError);
		}
		SchemaRow clash = FindSchemasNamed(code).FirstOrDefault();
		if (clash is not null) {
			return Refused($"The code '{code}' is already used by {Describe(clash)}. A Sub-agent needs a code no "
				+ "schema uses, in any package: the package archive keeps one folder per code. Choose another code.");
		}
		(CultureSet cultures, string culture, string cultureError) = ResolveCultures(args.Culture);
		if (cultureError is not null) {
			return Refused(cultureError);
		}
		if (status.IsListed) {
			string conflict = CaptionConflict(code,
				new Dictionary<string, List<string>> { [culture] = [args.Caption.Trim()] }, cultures, ReadCaptions());
			if (conflict is not null) {
				return Refused(conflict);
			}
		}
		Guid uId = Guid.NewGuid();
		JsonObject schema = client.CreateNewSchema(package.UId, uId, cultures.Active);
		schema["name"] = code;
		schema["caption"] = Localizable(culture, args.Caption.Trim());
		schema["prompt"] = args.Prompt;
		schema["intentDescription"] = args.Description;
		schema["type"] = "Skill";
		schema["status"] = status.Name;
		schema["mode"] = WorkflowsDesignerMode;
		schema["usePageContext"] = false;
		schema["useChatHistory"] = false;
		schema["inputParameters"] = ParametersOf(inputs, [], culture);
		schema["outputParameters"] = ParametersOf(outputs, [], culture);
		var notices = new List<string>();
		try {
			client.SaveSchema(schema);
		} catch (Exception exception) when (IsSaveFailure(exception)) {
			string unsaved = CreateSaveFailure(code, uId, exception, notices);
			if (unsaved is not null) {
				return Refused(unsaved);
			}
		}
		Safely(notices, "the Call Creatio.ai element's Sub-agent list could not be checked",
			() => AddListNotices(status, uId, notices));
		Safely(notices, $"the {DevelopOperation} check could not run", () => AddDevelopNotice(status, notices));
		SubAgentView view = ReadBack(uId, cultures.Active, culture, schema, notices);
		return new SubAgentResult(true, SubAgent: view, Notices: NoticesOrNull(notices));
	}

	/// <summary>
	/// Why a failed create save stored nothing, or <see langword="null"/> when it did store the Sub-agent: an answer that
	/// was lost leaves the outcome unknown, so the code is looked up before the call is reported as refused.
	/// </summary>
	private string CreateSaveFailure(string code, Guid uId, Exception exception, List<string> notices) {
		IReadOnlyList<SchemaRow> rows;
		try {
			rows = FindSchemasNamed(code);
		} catch (Exception) {
			// These calls take no cancellation token: an OperationCanceledException is an HTTP timeout.
			rows = null;
		}
		if (rows?.Any(row => row.UId == uId) == true) {
			notices.Add($"The platform's answer to the save was lost ({Message(exception)}), but the Sub-agent is stored.");
			return null;
		}
		SchemaRow raced = rows?.FirstOrDefault(row => row.UId != uId);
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
		CheckCode(code, errors);
		if (args.Caption is null && args.Prompt is null && args.Description is null && args.Status is null
			&& args.Inputs is null && args.Outputs is null) {
			errors.Add("nothing to change: send caption, prompt, description, status, inputs or outputs");
		}
		RejectBlank(args.Caption, "caption", errors);
		RejectBlank(args.Prompt, "prompt", errors);
		RejectBlank(args.Description, "description", errors);
		SubAgentStatus requestedStatus = args.Status is null ? null : StatusOf(args.Status, errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		IReadOnlyList<SchemaRow> rows = FindSchemasNamed(code);
		SchemaRow root = rows.FirstOrDefault(row => IsIntent(row) && !row.ExtendParent);
		if (root is null) {
			SchemaRow other = rows.FirstOrDefault(row => !IsIntent(row));
			return Refused(other is not null
				? $"'{code}' is {Describe(other)}, not a Sub-agent."
				: $"No Sub-agent has the code '{code}'. create-sub-agent creates one.");
		}
		JsonObject intent = reader.Select("CopilotIntent", ["Id", "Code", "Type", "Mode", "Status"],
			new Dictionary<string, string> { ["Id"] = root.UId.ToString() }).FirstOrDefault();
		if (intent is null) {
			return Refused($"The Sub-agent '{code}' could not be read.");
		}
		if (DataServiceRow.Id(intent, "Type") != SkillTypeId || DataServiceRow.Id(intent, "Mode") != WorkflowsModeId) {
			return Refused($"'{root.Name}' is a Prompt agents (chat) Sub-agent or not a Sub-agent at all; "
				+ "modify-sub-agent changes Workflows Sub-agents only.");
		}
		SubAgentStatus storedStatus = SubAgentStatus.ById(DataServiceRow.Id(intent, "Status"));
		List<StoredParameter> stored = ReadStoredParameters(root.UId);
		List<PlannedParameter> inputs = args.Inputs is null
			? null
			: PlanParameters(args.Inputs, stored.Where(item => item.IsInput).ToList(), isInput: true, errors);
		List<PlannedParameter> outputs = args.Outputs is null
			? null
			: PlanParameters(args.Outputs, stored.Where(item => !item.IsInput).ToList(), isInput: false, errors);
		CheckUniqueNames(inputs ?? Keep(stored, true), outputs ?? Keep(stored, false), errors);
		if (errors.Count > 0) {
			return Refused(errors);
		}
		string systemMaintainer = editability.ReadSystemMaintainer();
		bool rootWritable = editability.Evaluate(root.PackageName, root.PackageMaintainer,
			root.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType, systemMaintainer).IsEditable;
		PackageRow target = null;
		SchemaRow replacement = null;
		if (rootWritable) {
			if (!string.IsNullOrWhiteSpace(args.PackageName)
				&& !string.Equals(args.PackageName.Trim(), root.PackageName, StringComparison.OrdinalIgnoreCase)) {
				return Refused($"The Sub-agent '{root.Name}' is in package '{root.PackageName}' and is changed there; "
					+ "package-name is only for a Sub-agent in a Creatio-maintained package. Leave it out.");
			}
		} else {
			if (string.IsNullOrWhiteSpace(args.PackageName)) {
				return Refused($"The Sub-agent '{root.Name}' is in the Creatio-maintained package "
					+ $"'{root.PackageName}'. It is changed, as on the Sub-agent page, through a replacement in a "
					+ "writable package: pass package-name. Every process that calls it then runs the replacement.");
			}
			string packageError;
			(target, packageError) = WritablePackage(args.PackageName, "receive the replacement", systemMaintainer);
			if (packageError is not null) {
				return Refused(packageError);
			}
			replacement = rows.FirstOrDefault(row => IsIntent(row) && row.ExtendParent && row.PackageUId == target.UId);
		}
		List<SchemaRow> otherReplacements = rows.Where(row => IsIntent(row) && row.ExtendParent
			&& row.UId != replacement?.UId).ToList();
		SubAgentStatus finalStatus = requestedStatus ?? storedStatus;
		(CultureSet cultures, string culture, string cultureError) = ResolveCultures(args.Culture);
		if (cultureError is not null) {
			return Refused(cultureError);
		}
		// A status that cannot be read is treated as listed: the caption check then runs rather than being skipped.
		if (finalStatus?.IsListed ?? true) {
			Dictionary<string, Dictionary<string, List<string>>> captions = ReadCaptions();
			Dictionary<string, List<string>> own = OwnCaptions(captions, root.Name);
			if (args.Caption is not null) {
				own[culture] = [args.Caption.Trim()];
			}
			string conflict = CaptionConflict(root.Name, own, cultures, captions);
			if (conflict is not null) {
				return Refused(conflict);
			}
		}
		JsonObject schema = client.GetSchema(root.UId, cultures.Active);
		if (target is not null) {
			if (replacement is not null) {
				schema["uId"] = replacement.UId.ToString();
			} else if (!Guid.TryParse(schema["uId"]?.ToString(), out Guid offered) || offered == Guid.Empty
				|| rows.Any(row => row.UId == offered)) {
				// Saving another schema's UId under the target package would move or overwrite that schema.
				return Refused($"The designer did not open a new replacement of '{root.Name}' (it answered "
					+ $"{schema["uId"]?.ToString() ?? "no UId"}); nothing was saved. Open the Sub-agent on the Sub-agent "
					+ "page to see which package it is designed in.");
			}
			schema["package"] = new JsonObject { ["uId"] = target.UId.ToString(), ["name"] = target.Name };
		}
		Merge(schema, args, culture, requestedStatus, inputs, outputs);
		try {
			client.SaveSchema(schema);
		} catch (Exception exception) when (IsSaveFailure(exception)) {
			return Refused(ObjectRightsSupport.LeavesOutcomeUnknown(exception)
				? $"The platform's answer to the save was lost ({Message(exception)}), so whether the change was "
					+ "stored is unknown. Read the Sub-agent before sending the change again."
				: Message(exception));
		}
		Guid savedUId = Guid.TryParse(schema["uId"]?.ToString(), out Guid uId) ? uId : root.UId;
		var notices = new List<string>();
		Safely(notices, "the Call Creatio.ai element's Sub-agent list could not be checked",
			() => AddListNotices(finalStatus, root.UId, notices));
		Safely(notices, $"the {DevelopOperation} check could not run", () => AddDevelopNotice(finalStatus, notices));
		bool signatureChanged = !Signature(Keep(stored, true), Keep(stored, false))
			.SetEquals(Signature(inputs ?? Keep(stored, true), outputs ?? Keep(stored, false)));
		bool deactivated = finalStatus == SubAgentStatus.Deactivated && storedStatus != SubAgentStatus.Deactivated;
		IReadOnlyList<SubAgentCaller> callers = null;
		if (signatureChanged || deactivated || target is not null) {
			var uIds = new HashSet<Guid> { root.UId, savedUId };
			uIds.UnionWith(otherReplacements.Select(row => row.UId));
			try {
				callers = callerFinder.FindCallers(uIds);
				notices.Add(CallersNotice(signatureChanged, deactivated, target is not null, callers.Count));
			} catch (Exception exception) {
				// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
				notices.Add($"The change is saved, but its callers could not be listed ({Message(exception)}): they are "
					+ "unknown, not none. Re-run the change, or list them later with describe-business-process.");
			}
		}
		if (otherReplacements.Count > 0) {
			notices.Add($"'{root.Name}' also has a replacement in "
				+ string.Join(", ", otherReplacements.Select(row => $"'{row.PackageName}'"))
				+ "; a process may run that replacement rather than this change.");
		}
		SubAgentReplacement replacementView = null;
		SubAgentView view;
		if (target is not null) {
			replacementView = new SubAgentReplacement(savedUId.ToString(), target.Name, replacement is not null,
				root.PackageName);
			notices.Add($"The replacement in '{target.Name}' makes that package depend on '{root.PackageName}', as "
				+ "the Sub-agent page does. Delete the replacement to return to the product Sub-agent; the dependency "
				+ "stays until it is removed.");
			// A read of the product Sub-agent would write another rights row, so the answer is the saved schema.
			view = ViewOf(schema, culture);
		} else {
			view = ReadBack(root.UId, cultures.Active, culture, schema, notices);
		}
		return new SubAgentResult(true, SubAgent: view, Replacement: replacementView, Callers: callers,
			Notices: NoticesOrNull(notices));
	}

	private static void Merge(JsonObject schema, ModifySubAgentArgs args, string culture, SubAgentStatus status,
		List<PlannedParameter> inputs, List<PlannedParameter> outputs) {
		if (args.Caption is not null) {
			schema["caption"] = Overlay(schema["caption"] as JsonArray, culture, args.Caption.Trim());
		}
		if (args.Prompt is not null) {
			schema["prompt"] = args.Prompt;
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
			schema["inputParameters"] = ParametersOf(inputs, Items(schema["inputParameters"]), culture);
		}
		if (outputs is not null) {
			schema["outputParameters"] = ParametersOf(outputs, Items(schema["outputParameters"]), culture);
		}
	}

	private static string CallersNotice(bool signatureChanged, bool deactivated, bool replaced, int count) {
		string why = replaced
			? "every process that calls the product Sub-agent now runs the replacement"
			: deactivated
				? "a deactivated Sub-agent sends its callers down their failure branch"
				: "its inputs or outputs changed, so the Call Creatio.ai elements that call it are out of sync";
		return count == 0
			? "No process in any package calls this Sub-agent, so no Call Creatio.ai element needs a re-sync."
			: $"{count} process version(s), in all packages, call this Sub-agent and are listed in callers: {why}."
				+ (signatureChanged
					? " describe-business-process shows the drift of each; re-sync the writable ones."
					: string.Empty);
	}

	#endregion

	#region Checks

	private static void RequireText(string value, string name, List<string> errors) {
		if (string.IsNullOrWhiteSpace(value)) {
			errors.Add($"{name} is required");
		}
	}

	private static void RejectBlank(string value, string name, List<string> errors) {
		if (value is not null && string.IsNullOrWhiteSpace(value)) {
			errors.Add($"{name} cannot be empty");
		}
	}

	private static void CheckCode(string code, List<string> errors) {
		if (string.IsNullOrEmpty(code)) {
			errors.Add("code is required");
			return;
		}
		if (!CodePattern.IsMatch(code)) {
			errors.Add($"code '{code}' must start with a letter and hold only letters, digits and _");
		}
		if (code.Length > MaxCodeLength) {
			errors.Add($"code '{code}' is longer than {MaxCodeLength} characters");
		}
	}

	private string CheckPrefix(string code) {
		string prefix = prefixReader.Read();
		// The platform compares the prefix case-sensitively.
		return string.IsNullOrEmpty(prefix) || code.StartsWith(prefix, StringComparison.Ordinal)
			? null
			: $"The code '{code}' must start with the environment's schema-name prefix '{prefix}' (case-sensitive).";
	}

	private static SubAgentStatus StatusOf(string value, List<string> errors) {
		string text = value?.Replace(" ", string.Empty).Trim();
		SubAgentStatus status = SubAgentStatus.All.FirstOrDefault(item =>
			string.Equals(text, item.Name, StringComparison.OrdinalIgnoreCase));
		if (status is null) {
			errors.Add($"status '{value}' is not one of "
				+ string.Join(", ", SubAgentStatus.All.Select(item => item.Name)));
		}
		return status;
	}

	/// <summary>
	/// The environment's active cultures with its default culture first, and the culture the request writes captions
	/// in. A designer save keeps a caption in a culture the environment does not have, or has inactive, where no user
	/// sees it, so such a culture is refused.
	/// </summary>
	private (CultureSet Cultures, string Culture, string Error) ResolveCultures(string requested) {
		IReadOnlyList<CreatioCulture> all = cultureCatalog.GetCultures();
		List<string> active = all.Where(item => item.Active).Select(item => item.Name).ToList();
		string name = string.IsNullOrWhiteSpace(requested) ? DefaultCulture : requested.Trim();
		CreatioCulture match = all.FirstOrDefault(item =>
			string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
		if (match is not { Active: true }) {
			return (null, null, $"The culture '{name}' is not an active culture of this environment, so no user would "
				+ $"see a caption in it. Active cultures: {string.Join(", ", active)}.");
		}
		// An unreadable default culture falls back to the platform's own fallback; it only decides which caption a user
		// of a culture without one sees.
		string primary = primaryCultureReader.Read().Culture ?? PrimaryCultureReader.PlatformFallbackCulture;
		primary = all.FirstOrDefault(item => string.Equals(item.Name, primary, StringComparison.OrdinalIgnoreCase))
			?.Name ?? primary;
		// The default culture first, so a caption clash is named in the culture most users see.
		if (active.RemoveAll(item => string.Equals(item, primary, StringComparison.OrdinalIgnoreCase)) > 0) {
			active.Insert(0, primary);
		}
		return (new CultureSet(active, primary), match.Name, null);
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

	private static string Describe(SchemaRow row) {
		string kind = row.ManagerName switch {
			IntentManagerName => "the Sub-agent",
			"EntitySchemaManager" => "the object",
			"ProcessSchemaManager" => "the business process",
			"ClientUnitSchemaManager" => "the client module",
			"SourceCodeSchemaManager" => "the source code schema",
			"ServiceSchemaManager" => "the web service",
			_ => $"the {row.ManagerName} schema"
		};
		return $"{kind} '{row.Name}' in package '{row.PackageName}'";
	}

	private static bool IsIntent(SchemaRow row) =>
		string.Equals(row.ManagerName, IntentManagerName, StringComparison.Ordinal);

	/// <summary>
	/// Every schema whose name equals <paramref name="code"/> ignoring case, under any manager and in any package. The
	/// read filters with "contains", which matches a superset on any collation; the ignore-case match keeps the exact
	/// names.
	/// </summary>
	private IReadOnlyList<SchemaRow> FindSchemasNamed(string code) =>
		reader.Select("SysSchema", SchemaColumns, new Dictionary<string, string> { ["Name"] = code },
				comparison: RowFilterComparison.Contains)
			.Select(row => new SchemaRow(DataServiceRow.Id(row, "UId"), DataServiceRow.Text(row, "Name"),
				DataServiceRow.Text(row, "ManagerName"), DataServiceRow.Bool(row, "ExtendParent") ?? false,
				DataServiceRow.Text(row, "SysPackage.Name"), DataServiceRow.Id(row, "SysPackage.UId"),
				DataServiceRow.Text(row, "SysPackage.Maintainer"), DataServiceRow.Int(row, "SysPackage.InstallType")))
			.Where(row => string.Equals(row.Name, code, StringComparison.OrdinalIgnoreCase))
			.ToList();

	#endregion

	#region Parameters

	/// <summary>
	/// The parameters a request lists: names checked, types resolved; a parameter that is stored keeps its stored type
	/// when the request gives none, and may keep <c>Text</c>, which a new one cannot take.
	/// </summary>
	private static List<PlannedParameter> PlanParameters(IReadOnlyList<SubAgentParameterArg> items,
		IReadOnlyList<StoredParameter> stored, bool isInput, List<string> errors) {
		string kind = isInput ? "input" : "output";
		var planned = new List<PlannedParameter>();
		foreach (SubAgentParameterArg item in items ?? []) {
			if (item is null) {
				errors.Add($"an {kind} is empty");
				continue;
			}
			if (item.ExtensionData is { Count: > 0 }) {
				errors.Add($"{kind} '{item.Name}' has unknown fields: {string.Join(", ", item.ExtensionData.Keys)}; "
					+ "a parameter takes name, type, caption and description");
			}
			string name = item.Name?.Trim();
			if (string.IsNullOrEmpty(name) || !CodePattern.IsMatch(name)) {
				errors.Add($"{kind} name '{item.Name}' must start with a letter and hold only letters, digits and _");
				continue;
			}
			StoredParameter existing = stored.FirstOrDefault(parameter =>
				string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase));
			Guid? type;
			if (string.IsNullOrWhiteSpace(item.Type)) {
				type = existing?.Type;
				if (type is null) {
					errors.Add($"{kind} '{name}' is new and needs a type. Allowed: "
						+ (isInput ? SubAgentDataTypes.InputTypeNames : SubAgentDataTypes.OutputTypeNames) + ".");
				} else if (type == Guid.Empty) {
					// Keeping a type that could not be read would save an empty type over the stored one.
					errors.Add($"the stored type of {kind} '{name}' could not be read; send its type");
					type = null;
				}
			} else if (existing is not null && string.Equals(SubAgentDataTypes.NameOf(existing.Type.ToString()),
				item.Type.Trim(), StringComparison.OrdinalIgnoreCase)) {
				// The stored type, Text included, named as it is reported.
				type = existing.Type;
			} else {
				type = SubAgentDataTypes.Resolve(item.Type, isInput, out string error);
				if (type is null) {
					errors.Add($"{kind} '{name}': {error}");
				}
			}
			// A parameter whose type was refused is still planned, so the name check sees it too; the refusal
			// recorded in errors stops the call before any planned type is used.
			planned.Add(new PlannedParameter(name, type ?? Guid.Empty, item.Caption, item.Description));
		}
		return planned;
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

	private List<StoredParameter> ReadStoredParameters(Guid subAgentUId) =>
		reader.Select("CopilotIntentParameter", ["Code", "SourceCollection", "DataValueTypeUId"],
				new Dictionary<string, string> { ["[CopilotIntent:Id:Intent].Id"] = subAgentUId.ToString() })
			.Select(row => new StoredParameter(DataServiceRow.Text(row, "Code"),
				DataServiceRow.Id(row, "DataValueTypeUId"),
				string.Equals(DataServiceRow.Text(row, "SourceCollection"), "InputParameters",
					StringComparison.OrdinalIgnoreCase)))
			.ToList();

	private static List<PlannedParameter> Keep(IEnumerable<StoredParameter> stored, bool isInput) =>
		stored.Where(parameter => parameter.IsInput == isInput)
			.Select(parameter => new PlannedParameter(parameter.Name, parameter.Type, null, null))
			.ToList();

	private static HashSet<string> Signature(IEnumerable<PlannedParameter> inputs,
		IEnumerable<PlannedParameter> outputs) =>
		[
			.. inputs.Select(parameter => $"in:{parameter.Name}:{parameter.Type:D}"),
			.. outputs.Select(parameter => $"out:{parameter.Name}:{parameter.Type:D}")
		];

	/// <summary>
	/// The design-schema parameters: a stored one (matched by name, ignoring case) keeps its UId and the captions of
	/// other cultures; a new one gets a new UId, its name as caption when none is given and an empty description.
	/// </summary>
	private static JsonArray ParametersOf(IEnumerable<PlannedParameter> planned, IReadOnlyList<JsonObject> stored,
		string culture) {
		var result = new JsonArray();
		foreach (PlannedParameter parameter in planned) {
			JsonObject existing = stored.FirstOrDefault(item =>
				string.Equals(item["name"]?.ToString(), parameter.Name, StringComparison.OrdinalIgnoreCase));
			JsonObject item = existing is null
				? new JsonObject {
					["uId"] = Guid.NewGuid().ToString(),
					["caption"] = Localizable(culture, parameter.Caption?.Trim() is { Length: > 0 } caption
						? caption
						: parameter.Name),
					["description"] = parameter.Description ?? string.Empty
				}
				: (JsonObject)existing.DeepClone();
			item["name"] = parameter.Name;
			item["dataValueTypeUId"] = parameter.Type.ToString("D");
			if (existing is not null && !string.IsNullOrWhiteSpace(parameter.Caption)) {
				item["caption"] = Overlay(item["caption"] as JsonArray, culture, parameter.Caption.Trim());
			}
			if (existing is not null && parameter.Description is not null) {
				item["description"] = parameter.Description;
			}
			if (item["caption"] is not JsonArray) {
				// The designer throws on a parameter without a caption array.
				item["caption"] = Localizable(culture, parameter.Name);
			}
			result.Add(item);
		}
		return result;
	}

	private static List<JsonObject> Items(JsonNode node) => (node as JsonArray ?? []).OfType<JsonObject>().ToList();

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
	private string CaptionConflict(string code, IReadOnlyDictionary<string, List<string>> own, CultureSet cultures,
		IReadOnlyDictionary<string, Dictionary<string, List<string>>> stored) {
		var others = reader.Select("CopilotIntent", ["Id", "Code", "Type", "Mode", "Status"], null)
			.Where(row => DataServiceRow.Id(row, "Type") == SkillTypeId
				&& DataServiceRow.Id(row, "Mode") == WorkflowsModeId
				&& SubAgentStatus.ById(DataServiceRow.Id(row, "Status")) is { IsListed: true })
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

	/// <summary>Every Sub-agent's stored captions, by code and culture, in one read.</summary>
	private Dictionary<string, Dictionary<string, List<string>>> ReadCaptions() {
		var captions = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
		foreach (JsonObject row in reader.Select("SysLocalizableValue", ["SysSchema.Name", "SysCulture.Name", "Value"],
			new Dictionary<string, string> { ["Key"] = "Caption", ["SysSchema.ManagerName"] = IntentManagerName })) {
			string code = DataServiceRow.Text(row, "SysSchema.Name");
			string culture = DataServiceRow.Text(row, "SysCulture.Name");
			if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(culture)) {
				continue;
			}
			if (!captions.TryGetValue(code, out Dictionary<string, List<string>> byCulture)) {
				captions[code] = byCulture = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			}
			if (!byCulture.TryGetValue(culture, out List<string> values)) {
				byCulture[culture] = values = [];
			}
			values.Add(DataServiceRow.Text(row, "Value"));
		}
		return captions;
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
		[new JsonObject { ["cultureName"] = culture, ["value"] = value }];

	/// <summary>The captions with the culture's value replaced or added, the other cultures kept.</summary>
	private static JsonArray Overlay(JsonArray captions, string culture, string value) {
		var result = new JsonArray();
		bool replaced = false;
		foreach (JsonObject item in (captions ?? []).OfType<JsonObject>()) {
			JsonObject copy = (JsonObject)item.DeepClone();
			if (string.Equals(copy["cultureName"]?.ToString(), culture, StringComparison.OrdinalIgnoreCase)) {
				copy["value"] = value;
				replaced = true;
			}
			result.Add(copy);
		}
		if (!replaced) {
			result.Add(new JsonObject { ["cultureName"] = culture, ["value"] = value });
		}
		return result;
	}

	#endregion

	#region After the save

	/// <summary>Reads the element's Sub-agent list once and says when the save broke it or left the Sub-agent out.</summary>
	private void AddListNotices(SubAgentStatus status, Guid uId, List<string> notices) {
		if (status is not { IsListed: true }) {
			return;
		}
		SubAgentListAnswer list = client.GetActiveApiSchemas();
		if (!list.Success) {
			notices.Add("The Call Creatio.ai element's Sub-agent list now fails for every user"
				+ (list.Error is null ? "." : $": {list.Error}.")
				+ " Two Active or In development Sub-agents probably share a caption; change one of them.");
		} else if (status == SubAgentStatus.Active && !list.UIds.Contains(uId)) {
			notices.Add("The Sub-agent is saved but the Call Creatio.ai element's Sub-agent list does not show it yet; "
				+ "on a web farm another node can lag behind.");
		}
	}

	private void AddDevelopNotice(SubAgentStatus status, List<string> notices) {
		if (status != SubAgentStatus.InDevelopment) {
			return;
		}
		IReadOnlyList<JsonObject> operation = reader.Select("SysAdminOperation", ["Id"],
			new Dictionary<string, string> { ["Code"] = DevelopOperation });
		if (operation.Count == 0) {
			notices.Add($"Saved In development, but this environment has no {DevelopOperation} operation: nobody can "
				+ $"select or run it until an administrator adds `{DevelopOperation}` and grants it, or the Sub-agent "
				+ "is made Active.");
			return;
		}
		bool granted;
		try {
			granted = rights.GetCanExecuteOperation(DevelopOperation, new CreatioRequestOptions());
		} catch (InvalidOperationException) {
			// The rights service answers a refusal with a non-JSON page.
			granted = false;
		}
		if (!granted) {
			notices.Add($"Saved In development, but you do not have {DevelopOperation}: only users who have it can "
				+ "select or run an In development Sub-agent. An administrator can grant it, or make the Sub-agent Active.");
		}
	}

	/// <summary>
	/// Reads the saved Sub-agent back. A read right after a save can fail while another writer saves the same
	/// Sub-agent, so it is retried; when it still fails the answer is the saved schema, with a notice.
	/// </summary>
	private SubAgentView ReadBack(Guid uId, IReadOnlyList<string> cultures, string culture, JsonObject saved,
		List<string> notices) {
		string lastError = null;
		for (int attempt = 1; attempt <= ReadAttempts; attempt++) {
			try {
				return ViewOf(client.GetSchema(uId, cultures), culture);
			} catch (Exception exception) {
				// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
				lastError = Message(exception);
				if (attempt < ReadAttempts) {
					retryDelay.Wait(ReadRetryDelay);
				}
			}
		}
		notices.Add($"The save succeeded, but reading the Sub-agent back failed ({lastError}); the answer shows what "
			+ "was sent.");
		return ViewOf(saved, culture);
	}

	internal static SubAgentView ViewOf(JsonObject schema, string culture) {
		string mode = schema["mode"]?.ToString();
		return new SubAgentView(schema["name"]?.ToString(), schema["uId"]?.ToString(),
			schema["package"]?["name"]?.ToString(), CaptionIn(schema["caption"], culture), schema["status"]?.ToString(),
			string.Equals(mode, WorkflowsDesignerMode, StringComparison.Ordinal) ? "Workflows" : $"Prompt agents ({mode})",
			ParameterViews(schema["inputParameters"], culture), ParameterViews(schema["outputParameters"], culture));
	}

	private static List<SubAgentParameterView> ParameterViews(JsonNode parameters, string culture) =>
		Items(parameters).Select(item => new SubAgentParameterView(item["name"]?.ToString(),
			SubAgentDataTypes.NameOf(item["dataValueTypeUId"]?.ToString()), CaptionIn(item["caption"], culture)))
			.ToList();

	private static string CaptionIn(JsonNode captions, string culture) {
		List<JsonObject> items = Items(captions);
		JsonObject match = items.FirstOrDefault(item =>
			string.Equals(item["cultureName"]?.ToString(), culture, StringComparison.OrdinalIgnoreCase))
			?? items.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item["value"]?.ToString()));
		return match?["value"]?.ToString();
	}

	#endregion

	#region Helpers

	private static SubAgentResult Refused(IReadOnlyList<string> errors) =>
		Refused("Nothing was saved: " + string.Join("; ", errors.Select(error => error.TrimEnd('.'))) + ".");

	private static SubAgentResult Refused(string error) => new(false, Error: error);

	private static IReadOnlyList<string> NoticesOrNull(List<string> notices) => notices.Count > 0 ? notices : null;

	/// <summary>
	/// Runs a step that follows a save: the save is done, so a failure of the step is a notice, never a failed answer
	/// that would make the caller repeat the save.
	/// </summary>
	private static void Safely(List<string> notices, string what, Action step) {
		try {
			step();
		} catch (Exception exception) {
			// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
			notices.Add($"The Sub-agent is saved, but {what}: {Message(exception)}");
		}
	}

	/// <summary>A save the platform refused, or whose answer was lost.</summary>
	private static bool IsSaveFailure(Exception exception) =>
		exception is InvalidOperationException || ObjectRightsSupport.LeavesOutcomeUnknown(exception);

	/// <summary>An exception's message, redacted: a transport error can carry the request URL.</summary>
	private static string Message(Exception exception) =>
		SensitiveErrorTextRedactor.Redact(exception.Message).TrimEnd('.');

	#endregion

	private sealed record PackageRow(Guid UId, string Name, string Maintainer, int InstallType);

	private sealed record SchemaRow(Guid UId, string Name, string ManagerName, bool ExtendParent, string PackageName,
		Guid PackageUId, string PackageMaintainer, int? PackageInstallType);

	private sealed record PlannedParameter(string Name, Guid Type, string Caption, string Description);

	private sealed record StoredParameter(string Name, Guid Type, bool IsInput);

	private sealed record CultureSet(List<string> Active, string Default);
}
