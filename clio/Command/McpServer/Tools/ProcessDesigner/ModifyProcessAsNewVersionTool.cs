using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using ModelContextProtocol.Server;
using System.Collections.Generic;
using System.Text.Json;

namespace Clio.Command.McpServer.Tools.ProcessDesigner;

/// <summary>
/// MCP tool that applies edits to a NEW VERSION of an existing business process instead of to the running one.
/// </summary>
public class ModifyProcessAsNewVersionTool(
	ModifyProcessAsNewVersionCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<ModifyProcessAsNewVersionOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ModifyProcessAsNewVersionToolName = "modify-business-process-as-new-version";

	/// <summary>The canonical field list echoed back when an unknown argument key is refused (ENG-98566).</summary>
	internal const string ValidArgsHint = "Valid: environment-name, process-name, process-uid, package-name, operations, confirm-signal-throw.";

	/// <summary>
	/// Refusal for a call whose whole argument object is absent (ENG-98566, Sonar S2259).
	/// </summary>
	/// <remarks>
	/// Stays inline rather than moving into the shared helper: it has to run before any field can be read,
	/// and that is what lets the analyser prove no field read is reached with null (csharpsquid:S2259). See
	/// <see cref="McpToolArgumentSupport.BuildUnknownArgumentError"/>.
	/// </remarks>
	internal const string NullArgsError = "args is required: the call carried no argument object. " + ValidArgsHint;

	/// <summary>
	/// Applies an inline JSON operations array to a CLONE of an existing process and saves it as a new version.
	/// </summary>
	/// <param name="args">Source identity, optional target package, and the operations array.</param>
	/// <returns>The command execution result with the created version's identity in the log output.</returns>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	// Destructive=false is the substantive claim here, not a formality: this operation never opens, saves or
	// activates the source. Everything it writes goes to a clone, and what the environment executes is unchanged
	// when it returns — so a caller gated on destructive consent must not be stopped by it. The one live effect is
	// a setTracing beside real edits (ENG-102111): it switches tracing for the whole family at once, the running
	// version included, so the description tells the caller to put that to the user first - it changes what each
	// run records, not which version runs. The other is a save that FAILS on a family with timer starts (ENG-91849):
	// the platform drops the family's timer jobs and the package re-registers the ACTIVE version's, so its schedule
	// is restored rather than changed, but a timer whose start lies in the past may fire one catch-up run. That is an
	// extra run on a failure path, of a schedule already registered, and the description discloses it. The annotation
	// stays false: flipping it would put every version write - a plain snapshot included - behind destructive
	// consent for a run that happens only when the save fails.
	[McpServerTool(Name = ModifyProcessAsNewVersionToolName, ReadOnly = false, Destructive = false,
		 Idempotent = false, OpenWorld = false),
	 Description("Saves a process edit as a NEW VERSION. It edits an existing business process and saves the "
		 + "result as a new version, leaving "
		 + "the current one untouched and still running. This is what the product's designer calls "
		 + "\"Save new version\" (Ctrl+Alt+N), as opposed to \"Save current version\" - which is what "
		 + "modify-business-process does. Identify the SOURCE process by name (schema code) or uid; the "
		 + "'operations' array is exactly the one modify-business-process takes, with the same op vocabulary and "
		 + "the same descriptors, so read that tool's description for the operation reference. An EMPTY or "
		 + "omitted operations array is legal and takes a plain snapshot of the source as a new version. "
		 + "Optionally name the target package with 'package-name'; omitted, the version goes to the SOURCE's "
		 + "package, always - there is no fallback to a design package, so if the source's package does not "
		 + "accept edits the call is refused and you must name an editable one. A version does NOT inherit the "
		 + "root's package, and cross-package version families are normal. "
		 + "THIS IS THE ANSWER to modify-business-process refusing an edit that would re-draw someone's "
		 + "diagram: send it the same operations here once the user has agreed, and their process keeps the "
		 + "diagram it has while the edit lands somewhere they can look at. Unlike that tool, this one never "
		 + "refuses over layout - it reports how the new version's diagram differs and creates it anyway; when the "
		 + "batch has addElement, removeElement, addFlow, removeFlow or setFlow that diagram is re-drawn as "
		 + "well, so the arrangement survives on the SOURCE only. From CrtProcessBuilder 1.6.6.125 any other "
		 + "batch re-draws nothing either way, so the layout is never a reason to make it a version; whether an "
		 + "edit goes to a version is still the user's answer (get-guidance name=process-version-writes). "
		 + "The new version is created INACTIVE: creating it changes NOTHING about what the environment "
		 + "executes, and the source keeps running until something activates the new one. Activating is the "
		 + "SECOND question and a SEPARATE call: ASK the user to open this version, look at it, and say "
		 + "whether to make it actual; only then call set-active-business-process-version. Never chain the "
		 + "two - a version is created inactive precisely so they get to look first. The response reports the created version's schema UId, the name the PLATFORM composed "
		 + "(root name + package + number - you cannot predict or choose it), the version NUMBER the platform "
		 + "allocated, isActiveVersion (false), the family ROOT UId (the family is FLAT - a version of a version "
		 + "still points at the root) and the applied-operation count. The number and the flag are reported only "
		 + "when the environment reported them: an omitted number is stated as ABSENT rather than as 0 (0 means "
		 + "family ROOT in this surface's vocabulary, which is the opposite of a new version), and an omitted "
		 + "flag yields 'the environment did not report which version is actual' instead of the reassuring "
		 + "'the source still runs' - do not read that as a claim about what executes. Operations apply in order and any failure "
		 + "aborts the whole call; a failure BEFORE the save leaves nothing behind at all, so there is no "
		 + "half-created version to clean up. A save that FAILS on a family with timer starts drops the family's timer jobs; "
		 + "the active version's are re-registered, so its timer with a past start may run once right away (the error "
		 + "says so). A version can never be DELETED - the platform has no such "
		 + "operation - so every version you create is permanent; take that into account before creating one "
		 + "speculatively. Requires the ProcessDesignService (CrtProcessBuilder) package on the target "
		 + "environment at CrtProcessBuilder 1.6.6.299 or newer - an older package is refused up front, naming the "
		 + "version this operation needs; install or update it with install-process-builder after user approval. (The operation itself "
		 + "first exists in 1.6.1.0; the floor has risen with the operations vocabulary (mergeFrom, subProcess.multiInstanceOptions, sourceColumn, the File types, itemProperties, ...), because an older "
		 + "server silently discards or mis-applies a newer input while answering success, or refuses it as unknown, and "
		 + "this route runs NO read-back check that could tell you.) A batch made ONLY of setTracing is refused and creates nothing - it would be an undeletable version made to flip a switch: send it to modify-business-process (get-guidance name=process-tracing). Beside real edits setTracing switches tracing for the WHOLE family at once, the running version included: tell the user first. After a successful save the version normally stays INTERPRETED and "
		 + "runs as-is once activated, so compile-creatio is not needed - UNLESS the response warns that the "
		 + "version cannot execute until the configuration is compiled, which happens when the source process "
		 + "was itself not interpretable, or when the process carries a script task or process methods (a version "
		 + "is a new process name, whose generated code does not exist until compiled), or when the edit adds or changes an element on a user task whose class is not loaded (an untouched one gives no warning: check classLoaded with get-user-task-signature). Heed the warning over this "
		 + "sentence: in each case, ask the user and run the compile-creatio call the warning names. "
		 + "Either signal speaks for THIS call only: a compile an earlier save made owed is still owed. "
		 + "Use describe-business-process to inspect the family." + McpToolDescriptions.ProcessWriteDigest)]
	public CommandExecutionResult ModifyProcessAsNewVersion(
		[Description("modify-business-process-as-new-version parameters")] [Required]
		ModifyProcessAsNewVersionArgs args
	) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError(NullArgsError);
		}

		// ENG-103025: the identity synonyms modify-business-process accepts are accepted here too, by the same rule.
		ProcessToolArgumentAliases.IdentityResolution identity = ProcessToolArgumentAliases.ResolveWriteTarget(
			args.ExtensionData, args.ProcessName, args.ProcessUid);
		if (identity.Error is not null) {
			return CommandExecutionResult.FromValidationError(identity.Error);
		}
		args = args with {
			ProcessName = identity.ProcessName, ProcessUid = identity.ProcessUid, ExtensionData = identity.Remaining
		};

		CommandExecutionResult targetError = ProcessTargetArguments.Validate(
			args.ExtensionData, ValidArgsHint, IsTargetSiteMissing(args.EnvironmentName), args.ProcessName, args.ProcessUid);
		if (targetError is not null) {
			return targetError;
		}

		// Absent, null and an empty string all mean "no operations" here - the snapshot form - so only a
		// value that is actually present goes through the object-or-string reader (ENG-100153).
		string operationsJson = string.Empty;
		JsonElement operations = args.Operations ?? default;
		if (!McpToolArgumentSupport.IsAbsentJsonDocument(operations)
			&& !McpToolArgumentSupport.TryReadJsonDocumentArgument(operations, JsonValueKind.Array,
				"operations", out operationsJson, out CommandExecutionResult? operationsRefusal)) {
			return operationsRefusal;
		}

		ModifyProcessAsNewVersionOptions options = new() {
			Environment = args.EnvironmentName,
			ProcessName = args.ProcessName ?? string.Empty,
			ProcessUid = args.ProcessUid ?? string.Empty,
			PackageName = args.PackageName ?? string.Empty,
			OperationsJson = operationsJson,
			ConfirmSignalThrow = args.ConfirmSignalThrow == true
		};
		// Same post-op note as the in-place edit: a saved version is interpreted and runs as-is once activated,
		// so "saved" must not be read as "must be compiled" (ENG-95706).
		//
		// CONDITIONAL, as the in-place sibling's now is too (ENG-92711), and here it was first. A clone
		// inherits IsInterpretable through the metadata round-trip and the server never recomputes it, so a
		// version taken from a non-interpretable source is saved with IsInterpretable false and the package
		// warns that it cannot execute until the configuration is compiled. Appending the note anyway put that
		// warning and its exact opposite in one response - and an agent that believed the note would activate
		// a version that throws NotImplementedException out of CreateProcess on first run. A version of a process
		// with a script task is the second case: interpretable, yet its MethodsWrapper does not exist until a
		// compile, and the package (from 1.6.6.30) warns in the same phrase.
		// One modify-business-process-as-new-version call sends one write, ModifyProcessAsNewVersion: the describe and
		// page reads come before it, and the describe read after it runs only when it succeeded.
		CommandExecutionResult result =
			InternalExecute<ModifyProcessAsNewVersionCommand>(options, soleWriteCall: true);
		if (result.ExitCode != 0) {
			return ProcessToolArgumentAliases.WithWarnings(result, identity.Warnings);
		}

		return ProcessToolArgumentAliases.WithWarnings(result.WithCompileNotRequiredNote(
				BlockExpectationJson.BringsElementOfType(operationsJson, "userTask")), identity.Warnings);
	}
}

/// <summary>
/// MCP arguments for the <c>modify-business-process-as-new-version</c> tool (kebab-case wire keys, repo convention).
/// Provide exactly one of <c>process-name</c> / <c>process-uid</c>.
/// </summary>
public sealed record ModifyProcessAsNewVersionArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("process-name")]
	[property: Description("Code (schema Name) of the SOURCE process.")]
	string? ProcessName = null,

	[property: JsonPropertyName("process-uid")]
	[property: Description("Schema UId of the SOURCE process, instead of process-name.")]
	string? ProcessUid = null) {

	/// <summary>
	/// Package the new version is saved into; <see langword="null"/> when the caller named none.
	/// </summary>
	/// <remarks>
	/// An init property for a C# reason, not a wire one: <see cref="Operations"/> left the constructor (ENG-100153),
	/// and a positional <c>PackageName</c> would have slid into the fourth slot the operations string used to hold.
	/// A call written for the old shape - <c>new(env, name, uid, operationsJson)</c> - would then still compile and
	/// save the version into a package named after a JSON array. Out of the constructor, that call fails to compile.
	/// </remarks>
	[JsonPropertyName("package-name")]
	[Description(
		"Package the new version is saved into. Omit to let the platform choose; a version does not inherit the "
		+ "root's package.")]
	public string? PackageName { get; init; }

	/// <summary>
	/// The operations array, or a string holding its JSON; absent, null or empty snapshots the source unchanged.
	/// </summary>
	/// <remarks>
	/// <see cref="JsonElement"/>, not <see cref="string"/>: the array itself is the natural call, and a string
	/// holding the same JSON keeps working - <c>McpToolArgumentSupport.TryReadJsonDocumentArgument</c> says why
	/// (ENG-100153). An init property rather than a positional parameter ON PURPOSE: the SDK emits an optional
	/// positional <c>JsonElement? = null</c> as <c>{"default":null}</c> and drops its description, and for this
	/// non-resident tool that description is the only one an agent reads. An init property keeps the description
	/// and stays out of <c>required</c>.
	/// </remarks>
	[JsonPropertyName("operations")]
	[Description(
		"Inline JSON operations array, identical in shape to modify-business-process. A string holding the same "
		+ "JSON is also accepted. Omit or pass [] to snapshot the source unchanged as a new version.")]
	public JsonElement? Operations { get; init; }

	/// <summary>Says the user agreed to the signals the version throws.</summary>
	[JsonPropertyName("confirm-signal-throw")]
	[Description(ProcessWriteConsentDescriptions.SignalThrowDescription)]
	public bool? ConfirmSignalThrow { get; init; }

	/// <summary>
	/// Overflow bag for top-level keys the SDK could not bind to a declared argument (ENG-98566).
	/// Inspected by the tool so a mis-keyed argument is named back to the caller; a bag that is
	/// never read is the failure mode, not the fix.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
