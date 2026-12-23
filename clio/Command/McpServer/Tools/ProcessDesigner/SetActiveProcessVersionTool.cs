using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;
using System.Collections.Generic;
using System.Text.Json;

namespace Clio.Command.McpServer.Tools.ProcessDesigner;

/// <summary>
/// MCP tool that makes one member of a process version family the actual one.
/// </summary>
public class SetActiveProcessVersionTool(
	SetActiveProcessVersionCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<SetActiveProcessVersionOptions>(command, logger, commandResolver) {

	internal const string SetActiveProcessVersionToolName = "set-active-business-process-version";

	/// <summary>The canonical field list echoed back when an unknown argument key is refused (ENG-98566).</summary>
	internal const string ValidArgsHint = "Valid: environment-name, version-name, version-uid.";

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
	/// Activates the named version and reports the version the environment reports as actual afterwards.
	/// </summary>
	/// <param name="args">Identity of the version to activate.</param>
	/// <returns>The command execution result with the read-back active version in the log output.</returns>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	// Destructive=true excludes this tool from the 120 s read-response deadline by construction:
	// McpReadDeadlineGate.IsRetrySafe is `!destructive && …`, and that gate deliberately admits no server
	// write, idempotent or not — a deadline that abandoned this call would leave the family mid-switch with
	// nobody reading it back. Idempotent=true is about REPEATING it, which is safe and lands in the same
	// state; it is not a claim that an abandoned call is safe to retry blindly.
	[McpServerTool(Name = SetActiveProcessVersionToolName, ReadOnly = false, Destructive = true,
		 Idempotent = true, OpenWorld = false),
	 Description("Activates a process version. It becomes the ACTUAL one, the product's UI word for "
		 + "what the platform's data calls the active version. Identify the member by name (schema code) or "
		 + "uid. ANY member of the family is a valid target, the family ROOT included - activating the root is "
		 + "how you go back to the original, and the platform accepts it like any other member. This is the "
		 + "rollback gesture: point the environment at whichever member of the family should run. "
		 + "WHAT IT CHANGES: only which version NEW process instances start on. Instances already running stay "
		 + "on the version they started with and finish on it - activation never migrates them, so a long-lived "
		 + "process keeps executing the old graph after this call and that is correct, not a failure. "
		 + "WHAT IT DOES NOT DO: it does not delete anything. There is NO operation anywhere that deletes a "
		 + "version - not this tool, not any other - so 'roll back' means activating an earlier version, never "
		 + "removing the newer one, and the newer one stays visible in the family forever. "
		 + "The result is READ BACK from the environment after the write rather than echoed from the request, "
		 + "because the platform logs and SWALLOWS a failure to deactivate a sibling: a call that reported plain "
		 + "success could leave two members flagged active with package order deciding which one actually runs. "
		 + "So a mismatch FAILS and names the version the environment really reports as actual. If instead the "
		 + "environment answers SUCCESS while still reporting siblings flagged active, or while naming a "
		 + "different member as actual, the call succeeds and says so as a WARNING rather than failing - the "
		 + "write did take effect, so do not retry it; read the family back with describe-business-process "
		 + "before reporting a rollback as done. A family member in a READ-ONLY package keeps its active flag, "
		 + "because the platform does not change a schema of such a package: the call then succeeds with a warning "
		 + "that names the version that runs. That activation is done - do not retry it. Activation also "
		 + "re-saves every member of the family in one transaction - a write you did not ask for by name, "
		 + "reported as a warning. "
		 + "ASK FIRST: creating a version and making it actual are separate questions, and the product's own "
		 + "designer asks before making a new version actual. Do not call this on your own initiative after "
		 + "modify-business-process-as-new-version - call it because the user asked for it. "
		 + "Requires the ProcessDesignService (CrtProcessBuilder) package on the target environment at "
		 + "CrtProcessBuilder 1.6.1.0 or newer, which is where this operation first exists - an older package is "
		 + "refused up front, naming the version this operation needs; install or update it with "
		 + "install-process-builder after user approval. Activating does not normally require compile-creatio - but if the response "
		 + "warns that the version cannot execute until the configuration is compiled (from CrtProcessBuilder "
		 + "1.6.6.51 it does for a version that carries C# or is not interpreted), heed that warning: ask the user, "
		 + "then run it with process-name set to that version. One exception, for an interpreted version only "
		 + "(the warning calls it 'a schema of its own'): a process-name compile that SUCCEEDED after the version's "
		 + "C# last changed still covers it - activation re-saves the family but changes no code, so it owes no "
		 + "second compile (measured on .NET Framework; a .NET host also needs its restart after the compile). The "
		 + "warning speaks for THIS call only. Use describe-business-process "
		 + "to see the family and which member is active." + McpToolDescriptions.ProcessWriteDigest)]
	public CommandExecutionResult SetActiveProcessVersion(
		[Description("set-active-business-process-version parameters")] [Required]
		SetActiveProcessVersionArgs args
	) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError(NullArgsError);
		}

		// The only unknown-key defence this tool has; the helper's docs say why. ENG-98566.
		string argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(
			args.ExtensionData, ValidArgsHint);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return CommandExecutionResult.FromValidationError(argumentError);
		}

		if (string.IsNullOrWhiteSpace(args.EnvironmentName)) {
			return CommandExecutionResult.FromError("environment-name is required and cannot be empty.");
		}

		bool hasName = !string.IsNullOrWhiteSpace(args.VersionName);
		bool hasUid = !string.IsNullOrWhiteSpace(args.VersionUid);
		if (hasName == hasUid) {
			return CommandExecutionResult.FromError(hasName
				? "Provide only one of version-name or version-uid, not both."
				: "one of version-name or version-uid is required.");
		}

		SetActiveProcessVersionOptions options = new() {
			Environment = args.EnvironmentName,
			VersionName = args.VersionName ?? string.Empty,
			VersionUid = args.VersionUid ?? string.Empty
		};
		// Same post-op note as both edit paths: activating a version of a process WITHOUT C# puts the environment
		// into no state that needs compiling, and an agent that assumes otherwise runs compile-creatio for nothing
		// (ENG-95706).
		//
		// Gated for the same reason the create path gates it: the note must never be the sentence that contradicts
		// a warning in its own response. The server warns in the compile-required phrase when the activated version
		// carries C# or is not interpreted (CrtProcessBuilder 1.6.6.51+; ENG-91844's 1.6.6.49 and main's 1.6.6.50
		// do not) - a version is a schema of its own, so until it is compiled every new instance refuses to start -
		// and when it was saved from a non-interpretable source. Activation is the
		// more dangerous of the two to get wrong: it is the call that puts the version in front of the runtime.
		CommandExecutionResult result = InternalExecute<SetActiveProcessVersionCommand>(options);
		if (result.ExitCode != 0) {
			return result;
		}

		return result.WithCompileNotRequiredNote();
	}
}

/// <summary>
/// MCP arguments for the <c>set-active-business-process-version</c> tool (kebab-case wire keys, repo convention).
/// Provide exactly one of <c>version-name</c> / <c>version-uid</c>.
/// </summary>
public sealed record SetActiveProcessVersionArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("version-name")]
	[property: Description(
		"Code (schema Name) of the family member to make actual, the root included; provide exactly one of "
		+ "version-name or version-uid.")]
	string? VersionName = null,

	[property: JsonPropertyName("version-uid")]
	[property: Description(
		"Schema UId of the family member to make actual, the root included; provide exactly one of "
		+ "version-name or version-uid.")]
	string? VersionUid = null) {

	/// <summary>
	/// Overflow bag for top-level keys the SDK could not bind to a declared argument (ENG-98566).
	/// Inspected by the tool so a mis-keyed argument is named back to the caller; a bag that is
	/// never read is the failure mode, not the fix.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
