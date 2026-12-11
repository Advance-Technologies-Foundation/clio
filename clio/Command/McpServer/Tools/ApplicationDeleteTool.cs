using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Command.PackageCommand;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for uninstalling Creatio applications.
/// </summary>
[McpServerToolType]
public sealed class ApplicationDeleteTool(
	UninstallAppCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<UninstallAppOptions>(command, logger, commandResolver) {

	internal const string ToolName = "delete-app";

	/// <summary>
	/// Uninstalls a Creatio application by name or code and reads the environment back.
	/// </summary>
	/// <remarks>
	/// Three phases under the per-tenant lock: a read-only snapshot of the application, its packages and their
	/// entity schema rows (those rows leave with the application, so they are read first); the uninstall, the one
	/// write of the call; and the read-back. <c>UninstallApp</c> can answer success and still leave a
	/// <c>SysPackage</c> row behind, which breaks the next <c>create-app</c> of the same name, so a row still
	/// present fails the call. Tables and package folders the platform keeps by design are warnings.
	/// </remarks>
	/// <param name="args">MCP arguments describing the target application and connection.</param>
	/// <returns>A structured response that reports whether the uninstall completed and left no rows.</returns>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Uninstall (delete) a Creatio application by name or code. success is true only when the read-back after the uninstall finds no SysInstalledApp, SysPackage or SysSchema row of the app (leftovers name any it finds). Entity tables and package folders the platform keeps are warnings, never deleted. A snapshot or read-back that cannot read the site gives success true with a warning. Prefer `environment-name`; keep direct connection args only for bootstrap or emergency fallback flows.")]
	public ApplicationDeleteResponse DeleteApplication(
		[Description("Parameters: app-name (required); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required]
		ApplicationDeleteArgs args) {
		try {
			if (string.IsNullOrWhiteSpace(args.AppName)) {
				return new ApplicationDeleteResponse {
					Success = false,
					Error = "app-name is required. Provide the application name or code."
				};
			}
			UninstallAppOptions options = new() {
				Name = args.AppName,
				Environment = args.EnvironmentName,
				Uri = args.Uri,
				Login = args.Login,
				Password = args.Password
			};
			return ExecuteUnderTenantLock(options, () => DeleteVerified(options));
		} catch (Exception ex) {
			return new ApplicationDeleteResponse {
				Success = false,
				Error = SensitiveErrorTextRedactor.Redact(ex.Message)
			};
		}
	}

	private ApplicationDeleteResponse DeleteVerified(UninstallAppOptions options) {
		// Phase 1: the snapshot. Reads only; a failure skips the read-back but never blocks the uninstall.
		ApplicationDeletionSnapshot? snapshot = null;
		string? snapshotWarning = null;
		try {
			snapshot = ExecuteWithCleanLog(options,
				() => ResolveFromCallContainer<IApplicationDeletionVerifier>(options).Snapshot(options.Name));
		} catch (Exception exception) {
			snapshotWarning = "Could not read the application before the uninstall, so its removal is not verified: "
				+ ApplicationDeletionReadBack.RedactReason(exception);
		}

		// Phase 2: the uninstall, the one write of the call. The command's own read-back is off: phase 3 is it.
		CommandExecutionResult result = InternalExecute<UninstallAppCommand>(options,
			command => command.VerifyRemoval = false);
		if (result.ExitCode != 0) {
			return new ApplicationDeleteResponse {
				Success = false,
				Error = ResolveError(result)
			};
		}
		if (snapshot is null) {
			return new ApplicationDeleteResponse {
				Success = true,
				Warnings = snapshotWarning is null ? null : [snapshotWarning]
			};
		}

		// Phase 3: the read-back. A row still present fails the call; a read that fails is a warning, never a
		// failure of an uninstall the site confirmed.
		ApplicationDeletionReadBack readBack;
		try {
			readBack = ExecuteWithCleanLog(options,
				() => ResolveFromCallContainer<IApplicationDeletionVerifier>(options).ReadBack(snapshot));
		} catch (Exception exception) {
			return new ApplicationDeleteResponse {
				Success = true,
				Warnings = ["Could not verify the removal after the uninstall: " + ApplicationDeletionReadBack.RedactReason(exception)]
			};
		}

		// Phase 4: the configuration cache reset, kept out of the read-back so the reads stay reads. It tells a
		// stale server cache apart from a row left in the database.
		// A reset that throws keeps the verified result: the uninstall and the read-back already stand.
		ApplicationDeletionReadBack verified = readBack;
		try {
			readBack = ExecuteWithCleanLog(options,
				() => ResolveFromCallContainer<IApplicationDeletionVerifier>(options).ResetConfigurationCache(verified))
				?? verified;
		} catch (Exception exception) {
			readBack = verified with {
				Warnings = [..verified.Warnings, ApplicationDeletionReadBack.DescribeCacheNotReset(exception)]
			};
		}
		return new ApplicationDeleteResponse {
			Success = readBack.Leftovers.Count == 0,
			Error = readBack.DescribeLeftovers(),
			Leftovers = readBack.Leftovers.Count == 0 ? null : readBack.Leftovers,
			Warnings = readBack.Warnings.Count == 0 ? null : readBack.Warnings,
			CacheReset = readBack.CacheReset ? true : null
		};
	}

	private static string? ResolveError(CommandExecutionResult result) {
		if (result.ExitCode == 0) {
			return null;
		}
		string[] outputMessages = result.Output
			.Select(message => message.Value?.ToString())
			.Where(message => !string.IsNullOrWhiteSpace(message))
			.Distinct()
			.ToArray();
		return outputMessages.Length > 0
			? string.Join("; ", outputMessages)
			: "Application uninstall failed.";
	}
}

/// <summary>
/// Arguments for the <c>delete-app</c> MCP tool.
/// </summary>
public sealed record ApplicationDeleteArgs(
	[property: JsonPropertyName("app-name")]
	[property: Description("Application name or code to uninstall, e.g. 'UsrMyApp'")]
	[property: Required]
	string AppName,

	[property: JsonPropertyName("uri")]
	[property: Description(McpToolDescriptions.Uri)]
	string? Uri = null,
	[property: JsonPropertyName("login")]
	[property: Description(McpToolDescriptions.Login)]
	string? Login = null,
	[property: JsonPropertyName("password")]
	[property: Description(McpToolDescriptions.Password)]
	string? Password = null,
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	string? EnvironmentName = null
);

/// <summary>
/// Structured response from the <c>delete-app</c> MCP tool.
/// </summary>
public sealed class ApplicationDeleteResponse {
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Error { get; init; }

	/// <summary>
	/// Gets the SysInstalledApp, SysPackage and SysSchema rows the read-back still found after the uninstall;
	/// omitted when there are none.
	/// </summary>
	[JsonPropertyName("leftovers")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<ApplicationDeletionLeftover>? Leftovers { get; init; }

	/// <summary>
	/// Gets what survives by design (entity tables, package folders in file system mode), what could not be
	/// verified, and a stale server cache; omitted when there is nothing to say.
	/// </summary>
	[JsonPropertyName("warnings")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? Warnings { get; init; }

	/// <summary>
	/// Gets <see langword="true"/> when the configuration cache was reset after the read-back; omitted otherwise.
	/// </summary>
	[JsonPropertyName("cache-reset")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? CacheReset { get; init; }
}
