using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for the <c>install-application</c> command.
/// </summary>
[McpServerToolType]
public sealed class InstallApplicationTool(
	InstallApplicationCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<InstallApplicationOptions>(command, logger, commandResolver) {

	/// <summary>
	/// Stable MCP tool name for application installation.
	/// </summary>
	internal const string InstallApplicationToolName = "install-application";

	/// <summary>
	/// Installs an application package into the requested Creatio environment.
	/// </summary>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[McpServerTool(Name = InstallApplicationToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[Description("Installs an application package into the specified Creatio environment.")]
	public CommandExecutionResult InstallApplication(
		[Description("install-application parameters")]
		[Required]
		InstallApplicationArgs args) {
		InstallApplicationOptions options = new() {
			Name = args.Name,
			ReportPath = args.ReportPath,
			CheckCompilationErrors = args.CheckCompilationErrors,
			SkipBackup = args.SkipBackup,
			AllowPackagesOnlyBackup = args.AllowPackagesOnlyBackup,
			Environment = args.EnvironmentName
		};
		return InternalExecute<InstallApplicationCommand>(options);
	}
}

/// <summary>
/// MCP arguments for the <c>install-application</c> tool.
/// </summary>
public sealed record InstallApplicationArgs(
	[property: JsonPropertyName("name")]
	[property: Description("Absolute path to the package to install as application")]
	[property: Required]
	string Name,

	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("report-path")]
	[property: Description("Optional local path where the install report should be written")]
	string? ReportPath = null,

	[property: JsonPropertyName("check-compilation-errors")]
	[property: Description("Optional flag that enables compilation-error checking during installation")]
	bool? CheckCompilationErrors = null,

	[property: JsonPropertyName("skip-backup")]
	[property: Description("When true, installs without the backup Creatio otherwise makes first; "
		+ "restore-configuration then restores the latest backup there is, from before an earlier installation. "
		+ "Use it only when Creatio refuses the backup and the installation must go ahead without one.")]
	bool? SkipBackup = null,

	[property: JsonPropertyName("allow-packages-only-backup")]
	[property: Description(McpToolDescriptions.AllowPackagesOnlyBackup)]
	bool? AllowPackagesOnlyBackup = null
);
