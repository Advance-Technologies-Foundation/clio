using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Clio.Command.McpServer.Tools;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Prompts;

/// <summary>
/// Prompt helpers for workspace synchronization MCP tools.
/// </summary>
[McpServerPromptType, Description("Prompts for pushing and restoring clio workspaces")]
public static class WorkspaceSyncPrompt {

	/// <summary>
	/// Builds a prompt that directs the agent to push a local workspace to Creatio.
	/// </summary>
	[McpServerPrompt(Name = PushWorkspaceTool.PushWorkspaceToolName), Description("Prompt to push a local workspace")]
	public static string PushWorkspace(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Absolute path to the local workspace")]
		string workspacePath) =>
		$"""
		 Use clio mcp server `{PushWorkspaceTool.PushWorkspaceToolName}` tool to push the workspace at
		 `{workspacePath}` to Creatio environment `{environmentName}`.
		 Pass `workspace-path` exactly as provided and use `environment-name` `{environmentName}`.
		 Include `skip-backup` only when you explicitly want to skip the pre-install package backup.
		 Include `allow-packages-only-backup` true only when Creatio refuses the app-aware backup with
		 ValidateException, as it does for an archive whose packages carry more than one app's descriptor, and the user
		 accepts a backup of the packages only.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to restore a local workspace from Creatio.
	/// </summary>
	[McpServerPrompt(Name = RestoreWorkspaceTool.RestoreWorkspaceToolName), Description("Prompt to restore a local workspace")]
	public static string RestoreWorkspace(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Absolute path to the local workspace")]
		string workspacePath) =>
		$"""
		 Use clio mcp server `{RestoreWorkspaceTool.RestoreWorkspaceToolName}` tool to restore the packages listed
		 in `.clio/workspaceSettings.json` at `{workspacePath}` from Creatio environment `{environmentName}`.
		 Pass `workspace-path` exactly as provided and use `environment-name` `{environmentName}`.
		 If the tool warns that no packages are eligible, do not report that environment packages were restored.
		 """;
}
