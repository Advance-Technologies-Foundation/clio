using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP probe tool that resolves the package a run's design-time writes land in and verifies it can receive
/// them.
/// </summary>
[McpServerToolType]
public sealed class GetTargetPackageTool(
	GetTargetPackageCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) : BaseTool<GetTargetPackageOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "get-target-package";

	private const string PackageArgument = "package";

	// Every spelling of package-name, the key this tool's own result carries, once '-' and '_' are dropped and the
	// case is folded: package-name, packageName, package_name, PackageName.
	private const string PackageNameSynonym = "packagename";

	/// <summary>Resolves the target package and returns its name, or a classified failure.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Resolve the package a run's design-time writes land in on a registered environment, and " +
		"verify it can receive them. Pass package to resolve a package the user named (checks it exists and " +
		"is not locked); omit package to resolve the package the environment's CurrentPackageId system " +
		"setting names (a blank package is refused, not read as omitted). Call this BEFORE telling the user which package new data will be added to, and pass " +
		"the returned package-name to every command of the same run (create-business-process, create-theme, set-logo, " +
		"set-background-image) so everything lands in one package. State the package-name, never a raw id, " +
		"and never invent one. On success=false with resolutionFailed=true the environment answered and there " +
		"is no usable target — relay the error and ask the user for another package; with " +
		"resolutionFailed=false the environment could not be asked, so retry instead of reporting that there " +
		"is no target package. With resolutionFailed omitted the call was refused before the environment was asked: " +
		"an argument is missing, blank, unknown or contradictory, or the environment cannot be resolved locally " +
		"(environment-name is not registered, or clio's settings file is unusable). Do what the error says before " +
		"calling again - fix the argument, register the environment, or repair the settings file it names; when it " +
		"says a newer clio wrote the settings file, ask the user to restart the resident clio process (the MCP " +
		"session), then retry the same call. Otherwise never retry the same call unchanged. package-name is accepted " +
		"as package, with a warning.")]
	public GetTargetPackageResponse GetTargetPackage(
		[Description("Parameters: environment-name (required); package (optional — the package the user named; omit to resolve the environment's CurrentPackageId package; a blank value is refused).")]
		[Required] GetTargetPackageArgs args) {
		if (args is null) {
			return ArgumentRefusal("args is required.", null);
		}
		PackageResolution package = ResolvePackageArgument(args);
		if (package.Error is not null) {
			return ArgumentRefusal(package.Error, null);
		}
		IReadOnlyList<string>? warnings = package.Warning is null ? null : [package.Warning];
		string? aliasError = McpToolArgumentSupport.BuildUnknownArgumentError(
			package.Remaining, "Valid: environment-name, package.");
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return ArgumentRefusal(aliasError, warnings);
		}
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return ArgumentRefusal("environment-name is required and cannot be empty.", warnings);
		}
		GetTargetPackageOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = package.Package
		};
		return ExecuteResolved<GetTargetPackageCommand, GetTargetPackageResponse>(options,
			resolvedCommand => {
				resolvedCommand.TryGetTargetPackage(options, out GetTargetPackageResponse response);
				if (response.Success) {
					return response.WithWarnings(warnings);
				}
				return new GetTargetPackageResponse {
					Success = false,
					ResolutionFailed = response.ResolutionFailed,
					Error = SensitiveErrorTextRedactor.Redact(
						string.IsNullOrWhiteSpace(response.Error)
							? "Failed to resolve the target package."
							: response.Error),
					Warnings = warnings
				};
			},
			error => EnvironmentNotAsked(error, warnings),
			// An environment that cannot be resolved locally (an unregistered name, an unusable settings file, a
			// settings file a newer clio wrote) is not a failed read of the environment: no retry of the same call
			// helps until the caller or the user fixes what the error names, so resolutionFailed is omitted.
			error => ArgumentRefusal(error, warnings));
	}

	/// <summary>The package the call names, the overflow bag without the synonym it consumed, and a note or refusal.</summary>
	private sealed record PackageResolution(
		string? Package, IReadOnlyDictionary<string, JsonElement>? Remaining, string? Warning, string? Error);

	/// <summary>
	/// Accepts a spelling of <c>package-name</c> - the key this tool returns and <c>create-business-process</c>
	/// takes - as <c>package</c>, with a warning, the way <c>describe-business-process</c> accepts its identity
	/// synonyms. Only an unambiguous call is accepted: two spellings at once, a spelling next to <c>package</c>, a
	/// value that is not text, or a blank one (which would silently resolve the current package instead of the one
	/// the caller meant to name) are refused, never resolved by guessing. A blank <c>package</c> is refused for the
	/// same reason: only an omitted <c>package</c> means "the environment's current package".
	/// </summary>
	private static PackageResolution ResolvePackageArgument(GetTargetPackageArgs args) {
		if (args.Package is not null && string.IsNullOrWhiteSpace(args.Package)) {
			return new PackageResolution(null, null, null,
				$"Argument '{PackageArgument}' is blank. Name the package, or omit '{PackageArgument}' to resolve the "
				+ "environment's current package.");
		}
		if (args.ExtensionData is not { Count: > 0 } bag) {
			return new PackageResolution(args.Package, args.ExtensionData, null, null);
		}
		List<string> synonyms = bag.Keys
			.Where(key => McpToolArgumentSupport.NormalizeArgumentKey(key) == PackageNameSynonym).ToList();
		if (synonyms.Count == 0) {
			return new PackageResolution(args.Package, bag, null, null);
		}
		string shown = McpToolArgumentSupport.JoinCallerKeys(
			synonyms.Select(key => $"'{McpToolArgumentSupport.DescribeCallerKey(key)}'").ToList());
		if (synonyms.Count > 1) {
			return new PackageResolution(null, null, null,
				$"Arguments {shown} all name the package; send it once, as '{PackageArgument}'.");
		}
		string synonym = synonyms[0];
		if (args.Package is not null) {
			return new PackageResolution(null, null, null,
				$"Arguments '{PackageArgument}' and {shown} both name the package; send only '{PackageArgument}'.");
		}
		JsonElement value = bag[synonym];
		if (value.ValueKind != JsonValueKind.String) {
			return new PackageResolution(null, null, null,
				$"Argument {shown} must be the package name as text; send it as '{PackageArgument}'.");
		}
		if (string.IsNullOrWhiteSpace(value.GetString())) {
			return new PackageResolution(null, null, null,
				$"Argument {shown} is blank. Name the package in '{PackageArgument}', or omit both to resolve the "
				+ "environment's current package.");
		}
		Dictionary<string, JsonElement> remaining = bag.Where(pair => pair.Key != synonym)
			.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
		return new PackageResolution(value.GetString(), remaining,
			McpToolArgumentSupport.AcceptedSynonymNote(synonym, PackageArgument), null);
	}

	// The call never reached the environment because of its own arguments, so there is no resolution to classify:
	// resolutionFailed is omitted. false would tell the agent to retry the same call, which fails the same way.
	private static GetTargetPackageResponse ArgumentRefusal(string error, IReadOnlyList<string>? warnings) {
		return new GetTargetPackageResponse {
			Success = false,
			Error = string.IsNullOrWhiteSpace(error) ? "unknown" : error,
			Warnings = warnings
		};
	}

	private static GetTargetPackageResponse EnvironmentNotAsked(string error, IReadOnlyList<string>? warnings) {
		return new GetTargetPackageResponse {
			Success = false,
			ResolutionFailed = false,
			Error = string.IsNullOrWhiteSpace(error) ? "unknown" : error,
			Warnings = warnings
		};
	}
}

/// <summary>
/// MCP arguments for the <c>get-target-package</c> tool.
/// </summary>
public sealed record GetTargetPackageArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string? EnvironmentName = null,

	[property: JsonPropertyName("package")]
	[property: Description("Package the user named. Omit to resolve the package the environment's CurrentPackageId system setting names; a blank value is refused.")]
	string? Package = null
) {
	/// <summary>
	/// Overflow bag for unknown JSON fields: a <c>package-name</c> spelling is taken from it as <c>package</c>, and
	/// whatever else it holds drives the rename hints and the unknown-argument refusal.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
