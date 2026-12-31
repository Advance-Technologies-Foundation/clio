using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>Long-tail MCP adapter of <c>bind-printable</c>.</summary>
[McpServerToolType]
public sealed class BindPrintableTool(ILogger logger, IToolCommandResolver commandResolver, ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<BindPrintableOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "bind-printable";

	/// <summary>Binds MS Word printables, their table parts and templates into a package.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
	// InProcess: one call runs for minutes (70 printables took 2 min 39 s), longer than any worker budget (120 s per
	// call), and a worker killed between the report save and the table save leaves a half-bound package. In the host
	// clio sets the call no limit; only a client that restarts the server (Claude Code desktop after 60 s) ends it.
	[McpToolExecution(Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable, OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Binds printables to a package. " +
		"Saves MS Word printables with their table parts and template into package-name as SysModuleReport_<Entity> and SysModuleReportTable_<Entity>; a re-run adds ids and never drops one. " +
		"Pass printable-id (array) or entity-name; refuses a non-editable package, a row bound in another editable package, and a column outside the package's dependencies, before any save. " +
		"For MS Word printables, read get-guidance name=word-printable.")]
	public BindPrintableResult Bind([Required] BindPrintableArgs args) {
		if (args is null) {
			return BindPrintableResult.Failure("Arguments are required.");
		}
		string? argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData,
			BindPrintableArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return BindPrintableResult.Failure(argumentError);
		}
		if (IsTargetSiteMissing(args.EnvironmentName) || string.IsNullOrWhiteSpace(args.PackageName)) {
			return BindPrintableResult.Failure("environment-name and package-name are required.");
		}
		bool hasIds = args.PrintableIds is { Count: > 0 };
		bool hasEntity = !string.IsNullOrWhiteSpace(args.EntityName);
		if (hasIds == hasEntity) {
			return BindPrintableResult.Failure("Pass printable-id or entity-name, exactly one of them.");
		}
		BindPrintableOptions options = new() {
			Environment = args.EnvironmentName, PackageName = args.PackageName,
			PrintableIds = args.PrintableIds?.ToList(), EntityName = args.EntityName
		};
		return ExecuteResolved<BindPrintableCommand, BindPrintableResult>(options,
			command => BindPrintableResult.Success(command.Bind(options)),
			BindPrintableResult.Failure);
	}
}

/// <summary>Arguments of <c>bind-printable</c>.</summary>
/// <param name="EnvironmentName">Registered Creatio environment.</param>
/// <param name="PackageName">The package that receives the bindings.</param>
/// <param name="PrintableIds">The printable ids; exclusive with <paramref name="EntityName"/>.</param>
/// <param name="EntityName">The entity whose MS Word printables are bound.</param>
public sealed record BindPrintableArgs(
	[property: JsonPropertyName("environment-name"), Required, Description("Registered Creatio environment name.")] string EnvironmentName,
	[property: JsonPropertyName("package-name"), Required, Description("Target package; it must be editable.")] string PackageName,
	[property: JsonPropertyName("printable-id"), Description("Ids of MS Word printables (the templateId list-printables returns). Exclusive with entity-name.")] IReadOnlyList<string>? PrintableIds = null,
	[property: JsonPropertyName("entity-name"), Description("Bind every MS Word printable of this entity, except those bound only in non-editable packages. Exclusive with printable-id.")] string? EntityName = null) {

	internal const string ValidArguments = "Valid: environment-name, package-name, printable-id, entity-name.";

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>Result of <c>bind-printable</c>.</summary>
/// <param name="ExitCode">Zero on success; nonzero on failure.</param>
/// <param name="Output">Information or error diagnostics.</param>
/// <param name="Receipt">What was saved, on success.</param>
public sealed record BindPrintableResult(
	[property: JsonPropertyName("exit-code")] int ExitCode,
	[property: JsonPropertyName("execution-log-messages")] LogMessage[] Output,
	[property: JsonPropertyName("result")] PrintableBindingReceipt? Receipt) {

	/// <summary>Builds a success result.</summary>
	/// <remarks>
	/// The warnings are redacted like a failure message: some carry an exception's or the environment's own text.
	/// </remarks>
	internal static BindPrintableResult Success(PrintableBindingReceipt receipt) =>
		new(0, [new InfoMessage("Printables bound.")], receipt with {
			Warnings = receipt.Warnings.Select(SensitiveErrorTextRedactor.Redact).ToList()
		});

	/// <summary>Builds a failure result; the message is redacted.</summary>
	internal static BindPrintableResult Failure(string message) =>
		new(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(message))], null);
}
