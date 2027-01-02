using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Workspaces;
using ModelContextProtocol.Server;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Shared workspace-path validation and working-directory execution flow for workspace MCP tools.
/// </summary>
public abstract class WorkspaceCommandToolBase<TOptions>(
	Command<TOptions> command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IFileSystem fileSystem)
	: BaseTool<TOptions>(command, logger, commandResolver)
	where TOptions : EnvironmentOptions {

	protected CommandExecutionResult ExecuteInWorkspace(
		string workspacePath, TOptions options, Func<CommandExecutionResult> execute) {
		if (string.IsNullOrWhiteSpace(workspacePath)) {
			return CreateFailureResult("Workspace path is required.");
		}

		if (IsNetworkPath(workspacePath)) {
			return CreateFailureResult($"Workspace path must be a local absolute path: {workspacePath}");
		}

		if (!IsAbsolutePath(workspacePath)) {
			return CreateFailureResult($"Workspace path must be absolute: {workspacePath}");
		}

		if (!fileSystem.Directory.Exists(workspacePath)) {
			return CreateFailureResult($"Workspace path not found: {workspacePath}");
		}

		// ENG-93208 (H1 fix): route the workspace root through IWorkspacePathBuilder.RootPath — the same
		// settable seam Workspace.PublishToFile/PublishToFolder already use — instead of pinning the
		// PROCESS-WIDE working directory. IWorkspacePathBuilder is resolved from the per-tenant session
		// container (ToolCommandResolver/SessionContainerCache), the SAME container execute()'s
		// InternalExecute<TCommand> resolves the command from, so different tenants never share this
		// instance; only THIS tenant's own concurrent calls could race on it, which ExecuteUnderTenantLock
		// below serializes (same key InternalExecute<TCommand> reacquires reentrantly). The push/restore
		// network operation therefore no longer touches process cwd at all, so it no longer contends with
		// McpToolExecutionLock.CwdLock (held by PageSyncTool/PageFileWriter/PageBaselineGuard while
		// anchoring page output to cwd) — removing the cross-tenant head-of-line blocking (review #4).
		return ExecuteUnderTenantLock(options, () => {
			// An unknown or unreachable environment must fail the SAME graceful way whether it surfaces
			// resolving IWorkspacePathBuilder right below, or a moment later resolving the command itself
			// inside execute() (BaseTool's own resolve path) — both go through the same per-tenant
			// container and environment-settings lookup, so the exception shapes here mirror that path.
			IWorkspacePathBuilder workspacePathBuilder;
			try {
				workspacePathBuilder = ResolveFromCallContainer<IWorkspacePathBuilder>(options);
			}
			catch (EnvironmentResolutionException e) {
				return CommandExecutionResult.FromResolverError(e);
			}
			catch (Exception e) {
				return CommandExecutionResult.FromException(
					e, redactSensitive: McpPassthroughRedaction.IsPassthroughKey(ResolveTenantLockKey(options)));
			}

			try {
				workspacePathBuilder.RootPath = workspacePath;
				return execute();
			}
			finally {
				workspacePathBuilder.RootPath = null;
			}
		});
	}

	private static CommandExecutionResult CreateFailureResult(string message) =>
		new(1, [new ErrorMessage(message)]);

	private bool IsAbsolutePath(string path) {
		if (string.IsNullOrWhiteSpace(path)) {
			return false;
		}

		string root = fileSystem.Path.GetPathRoot(path);
		return fileSystem.Path.IsPathRooted(path) &&
			!string.IsNullOrWhiteSpace(root) &&
			(root.EndsWith(fileSystem.Path.DirectorySeparatorChar) ||
			 root.EndsWith(fileSystem.Path.AltDirectorySeparatorChar));
	}

	private bool IsNetworkPath(string path) {
		if (string.IsNullOrWhiteSpace(path)) {
			return false;
		}

		return path.StartsWith(@"\\", StringComparison.Ordinal) ||
			path.StartsWith("//", StringComparison.Ordinal);
	}
}

/// <summary>
/// MCP tool surface for the <c>push-workspace</c> command.
/// </summary>
public sealed class PushWorkspaceTool(
	PushWorkspaceCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IFileSystem fileSystem)
	: WorkspaceCommandToolBase<PushWorkspaceCommandOptions>(command, logger, commandResolver, fileSystem) {

	internal const string PushWorkspaceToolName = "push-workspace";

	/// <summary>
	/// Pushes the current local workspace to the specified Creatio environment.
	/// </summary>
	[McpServerTool(Name = PushWorkspaceToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	// Local workspace files are only the payload: the call installs them into the resolved environment, so it
	// can block on Creatio. SharedFileResource is None — the workspace root travels through
	// IWorkspacePathBuilder.RootPath on a per-tenant container, not through a shared clio-managed artifact.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Pushes the local workspace at `workspace-path` to the specified Creatio environment. Warns, non-blocking, per Freedom UI page schema whose text update-page rejects (inline literal, or resource binding on a literal-only property), naming the elements. Fails before installing anything (exit-code 1) when a package holds a Schemas/<Name>/ or Data/<Name>/ folder without descriptor.json, naming each folder's local path with a verdict: a folder with only Localization files is a deleted binding's leftover, delete it; a folder with other files lost its descriptor, restore descriptor.json and do not delete it, or the next install can remove the element. A failed installation fails the call (exit-code 1): usually the installer's 'Package installation failed: <reason>' line is followed by one naming the packages not installed; an invalid package archive fails with the archive error alone. Installs through the application installer: a package that does not yet exist in the environment is created locked (InstallType 1, not editable) and registered as an installed application; this tool has no option to install it unlocked. To create a new editable package in the environment use create-package instead.")]
	public CommandExecutionResult PushWorkspace(
		[Description("Push-workspace parameters")] [Required] PushWorkspaceArgs args
	) {
		PushWorkspaceCommandOptions options = new() {
			Environment = args.EnvironmentName,
			UseApplicationInstaller = true,
			SkipBackup = args.SkipBackup,
			AllowPackagesOnlyBackup = args.AllowPackagesOnlyBackup
		};
		return ExecuteInWorkspace(args.WorkspacePath, options, () => InternalExecute<PushWorkspaceCommand>(options));
	}
}

/// <summary>
/// MCP tool surface for the <c>restore-workspace</c> command.
/// </summary>
public sealed class RestoreWorkspaceTool(
	RestoreWorkspaceCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IFileSystem fileSystem)
	: WorkspaceCommandToolBase<RestoreWorkspaceOptions>(command, logger, commandResolver, fileSystem) {

	internal const string RestoreWorkspaceToolName = "restore-workspace";

	/// <summary>
	/// Restores the packages listed in the local workspace settings from the specified Creatio environment.
	/// </summary>
	[McpServerTool(Name = RestoreWorkspaceToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	// Pulls package content out of the resolved environment into the local workspace, so it can block on
	// Creatio; the workspace root is per-tenant state, not a shared clio-managed artifact (see push-workspace).
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Restores packages listed in `.clio/workspaceSettings.json` at `workspace-path` from the specified Creatio environment. When no packages are eligible, returns success with a warning and does not clear or delete existing package directories. When the environment does not answer - a rejected login, a stopped site - the call fails with the reason and restores nothing. When the site has no cliogate, the packages are restored without their Autogenerated folders and a warning names install-gate; it restarts the site, so ask the user before installing.")]
	public CommandExecutionResult RestoreWorkspace(
		[Description("Restore-workspace parameters")] [Required] RestoreWorkspaceArgs args
	) {
		RestoreWorkspaceOptions options = new() {
			Environment = args.EnvironmentName
		};
		return ExecuteInWorkspace(args.WorkspacePath, options, () => InternalExecute<RestoreWorkspaceCommand>(options));
	}
}

/// <summary>
/// MCP arguments for the <c>push-workspace</c> tool.
/// </summary>
public sealed record PushWorkspaceArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("workspace-path")]
	[property: Description("Absolute path to the local workspace to push")]
	[property: Required]
	string WorkspacePath,

	[property: JsonPropertyName("skip-backup")]
	[property: Description("When true, installs without the backup Creatio otherwise makes first. Use it only when Creatio refuses the backup and the installation must go ahead without one")]
	bool? SkipBackup = null,

	[property: JsonPropertyName("allow-packages-only-backup")]
	[property: Description(McpToolDescriptions.AllowPackagesOnlyBackup)]
	bool? AllowPackagesOnlyBackup = null
);

/// <summary>
/// MCP arguments for the <c>restore-workspace</c> tool.
/// </summary>
public sealed record RestoreWorkspaceArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("workspace-path")]
	[property: Description("Absolute path to the local workspace to restore")]
	[property: Required]
	string WorkspacePath
);
