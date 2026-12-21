using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for the <c>install-gate</c> command.
/// </summary>
public sealed class InstallGateTool(
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<InstallGateOptions>(null, logger, commandResolver) {

	/// <summary>
	/// Stable MCP tool name for installing the cliogate package.
	/// </summary>
	internal const string InstallGateToolName = "install-gate";

	/// <summary>
	/// Installs (or updates) the bundled cliogate package into a registered Creatio environment.
	/// </summary>
	[McpServerTool(Name = InstallGateToolName, ReadOnly = false, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Installs (or updates) the bundled cliogate package into a registered Creatio environment.

				 Run this when a gate-dependent tool (for example `restore-workspace`, `unlock-package`, or
				 `lock-package`) fails with "you need to install the cliogate package version ... or higher".
				 cliogate exposes the server-side API that workspace and package tooling depends on, so install
				 it once per freshly deployed instance before using those flows. A warning that downloading core
				 libraries or package dlls "requires cliogate" means the same: the site has no cliogate, or an
				 older one, and the download was skipped.

				 ASK THE USER BEFORE EVERY CALL: the install restarts the site for every connected user. A
				 refusal or warning that names this tool means the install is NEEDED, never that the user
				 approved it. Warn them that the site restarts and ask whether to install now or postpone; if
				 they postpone, do not call it and do not work around the missing cliogate - they can run
				 `clio install-gate -e <ENV>` themselves later. Once it has run, retry the original call.
				 """)]
	public CommandExecutionResult InstallGate(
		[Description("Install-gate parameters")] [Required] InstallGateArgs args) {
		InstallGateOptions options = new() {
			Environment = args.EnvironmentName
		};
		return InternalExecute<InstallGateCommand>(options);
	}
}

/// <summary>
/// MCP arguments for the <c>install-gate</c> tool.
/// </summary>
public sealed record InstallGateArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName
);
