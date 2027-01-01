using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.Rights;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Read-only MCP tool that reports, for each named system operation, whether the environment's user may execute
/// it, so a caller can tell before a write whether the site will refuse it for want of a right.
/// </summary>
public sealed class CheckOperationRightsTool(
	CheckOperationRightsCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) : BaseTool<CheckOperationRightsOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "check-operation-rights";

	/// <summary>Asks the site whether the environment's user may execute each named system operation.</summary>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
	 Description("Checks own system operation rights. It answers whether the environment's user may execute each named "
		+ "Creatio system operation, for example CanManageSolution (install, push or create packages) or CanManageProcessDesign (the process designer). "
		+ "Use it before an operation to learn whether the site will refuse it for want of a right. "
		+ "Reads RightsService.GetCanExecuteOperation for each code and changes nothing. "
		+ "Returns { success, operations: { <code>: true|false }, error? }; false means the user may not execute it. "
		+ "A site error returns success:false, never false values; the site also answers a code it does not know "
		+ "with an error (Access is denied), so check the spelling when one fails the call. "
		+ "1 to 20 codes per call; codes are case-sensitive, and an exact repeat is asked once. Each code is a "
		+ "letter followed by 1 to 63 letters, digits or underscores.")]
	public OperationRightsResult CheckOperationRights(
		[Description("Parameters: environment-name (required); codes (required, 1-20 system operation codes).")]
		[Required] CheckOperationRightsArgs args) {
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".",
			"Valid: environment-name, codes.");
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return OperationRightsResult.Failure(aliasError);
		}
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return OperationRightsResult.Failure("environment-name is required and cannot be empty.");
		}
		string? refusal = CheckOperationRightsCommand.Validate(args.Codes);
		if (refusal is not null) {
			return OperationRightsResult.Failure(refusal);
		}
		CheckOperationRightsOptions options = new() {
			Environment = args.EnvironmentName
		};
		string[] codes = args.Codes!.Select(code => code!).ToArray();
		return ExecuteResolved<CheckOperationRightsCommand, OperationRightsResult>(options,
			resolvedCommand => OperationRightsResult.Successful(resolvedCommand.GetOperationRights(codes)),
			OperationRightsResult.Failure);
	}
}

/// <summary>
/// MCP arguments for the <c>check-operation-rights</c> tool.
/// </summary>
public sealed record CheckOperationRightsArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string? EnvironmentName = null,
	[property: JsonPropertyName("codes")]
	[property: Description("1 to 20 system operation codes, for example [\"CanManageSolution\", \"CanManageProcessDesign\"].")]
	[property: Required]
	IReadOnlyList<string?>? Codes = null
) {
	/// <summary>Overflow bag for unknown JSON fields; drives the legacy-alias rename hints.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Structured result of the <c>check-operation-rights</c> MCP tool.
/// </summary>
public sealed record OperationRightsResult {
	/// <summary>Whether the check completed.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>Each distinct code asked about, with whether the user may execute it. Omitted on failure.</summary>
	[JsonPropertyName("operations")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyDictionary<string, bool>? Operations { get; init; }

	/// <summary>The failure message; omitted on success.</summary>
	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Error { get; init; }

	/// <summary>Creates a success result.</summary>
	public static OperationRightsResult Successful(IReadOnlyDictionary<string, bool> operations) =>
		new() { Success = true, Operations = operations };

	/// <summary>Creates a failure result carrying the diagnostic message.</summary>
	public static OperationRightsResult Failure(string error) =>
		new() { Success = false, Error = string.IsNullOrWhiteSpace(error) ? "unknown" : error };
}
