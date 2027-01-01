using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools.ProcessDesigner;

/// <summary>MCP tool that enables or disables a business process.</summary>
[McpServerToolType]
public sealed class SetBusinessProcessEnabledTool(
	SetBusinessProcessEnabledCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<SetBusinessProcessEnabledOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "set-business-process-enabled";

	internal const string ValidArgsHint = "Valid: environment-name, process-name, process-uid, enabled.";

	internal const string NullArgsError = "args is required: the call carried no argument object. " + ValidArgsHint;

	/// <summary>Switches a process on or off in a registered environment.</summary>
	/// <param name="args">The process and the requested state.</param>
	/// <returns>The command result with the state read back from the environment.</returns>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
	[McpToolDeclaration(Effect = McpToolEffect.Change,
		RebuildsEnvironment = McpToolEnvironmentImpact.None,
		Scope = McpToolScope.Environment, Connections = McpToolConnections.None,
		Passthrough = McpToolPassthroughClassification.NotApplicable)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker, Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None, BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Enables or disables a process. The switch covers the WHOLE version family: any version names it, and "
		+ "every version is switched. "
		+ "ASK FIRST in both directions: name the process and the environment, say what changes, and call this only after "
		+ "the user's yes. "
		+ "enabled=false: nobody can start it by hand, and no signal or timer starts it; its start timers are removed from "
		+ "the schedule. It is NOT a full stop: an enabled process that calls it as a sub-process still runs it, and "
		+ "running instances are not cancelled. "
		+ "enabled=true: signals start the process again and the start timers of its active version are scheduled again, so "
		+ "it can run unattended at once: a timer whose start is in the past may fire immediately. "
		+ "When the process is already in the requested state, nothing is sent and the call succeeds. After a change the "
		+ "state is read back; exit-code 0 means the environment confirmed it. On a failure read the message: the state may "
		+ "have changed. describe-business-process shows the state in versions[].enabled, and a start timer's own state in "
		+ "its scheduled block. It does not choose the version that runs (set-active-business-process-version) and does not "
		+ "switch a dynamic case (modify-dynamic-case). Needs the Can manage process design permission; no clio package is "
		+ "needed, and no compile.")]
	public CommandExecutionResult SetEnabled(
		[Description("environment-name, enabled, and one of process-name or process-uid.")] [Required]
		SetBusinessProcessEnabledArgs args) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError(NullArgsError);
		}
		string argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData, ValidArgsHint);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return CommandExecutionResult.FromValidationError(argumentError);
		}
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return CommandExecutionResult.FromValidationError("environment-name is required and cannot be empty.");
		}
		// The command checks the rest, so the CLI and MCP refuse the same calls with the same words.
		return InternalExecute<SetBusinessProcessEnabledCommand>(new SetBusinessProcessEnabledOptions {
			Environment = args.EnvironmentName,
			ProcessName = args.ProcessName,
			ProcessUid = args.ProcessUid,
			Enabled = args.Enabled
		});
	}
}

/// <summary>Arguments of <see cref="SetBusinessProcessEnabledTool"/>.</summary>
public sealed record SetBusinessProcessEnabledArgs(
	[property: JsonPropertyName("environment-name"), Required,
		Description("Registered Creatio environment name.")]
	string EnvironmentName,
	[property: JsonPropertyName("enabled"), Required,
		Description("true enables the process, false disables it.")]
	bool? Enabled,
	[property: JsonPropertyName("process-name"),
		Description("Process code (schema name) of any version, not the caption. Give this or process-uid.")]
	string ProcessName = null,
	[property: JsonPropertyName("process-uid"),
		Description("Schema UId of any version. Give this or process-name.")]
	string ProcessUid = null) {

	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}
