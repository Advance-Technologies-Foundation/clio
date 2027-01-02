using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ProcessPageUsages;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>MCP tool that finds the business processes and cases whose steps open a page or work with an object.</summary>
/// <remarks>
/// One call is bounded twice: by time, because a client gives up on a call after about a minute, and by the size of the
/// reply. Either bound ends the reply at a schema and returns <c>continue-from</c>, so nothing is dropped.
/// </remarks>
[McpServerToolType]
public sealed class FindProcessPageUsagesTool(
	FindProcessPageUsagesCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<FindProcessPageUsagesOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "find-process-page-usages";

	internal const string ValidArguments =
		"environment-name, page-names, object-names, element-types, active-only, continue-from";

	/// <summary>How long one call scans. The rest up to a client's usual 60 seconds is for sign-in and the last reads.</summary>
	internal const int ScanSeconds = 45;

	/// <summary>Searches the processes and cases of a registered environment.</summary>
	/// <param name="args">What to look for and where to continue.</param>
	/// <returns>The usages, or why nothing was searched.</returns>
	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolDeclaration(Effect = McpToolEffect.Read,
		RebuildsEnvironment = McpToolEnvironmentImpact.None,
		Scope = McpToolScope.Environment, Connections = McpToolConnections.None,
		Passthrough = McpToolPassthroughClassification.NotApplicable)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker, Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None, BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Finds process steps that open a page. Lists every business process and case version with a step that opens a page "
		+ "or works with an object. "
		+ "Give page-names, object-names or element-types. Page and object names are joined by OR; element-types narrows "
		+ "them. For a record page give its object too: at run time an Open edit page step takes the page from the "
		+ "object's page settings, not from the step. Each version has its package, writable, active-version and enabled, "
		+ "and each step its container, page, page-ui-type (classic, freedom, unknown), object, record type and "
		+ "has-result-branches; match=possible marks a page or object taken from a formula. "
		+ "step-totals counts the steps of this reply by page-ui-type and active-version: add these numbers up over the "
		+ "replies, do not count the steps yourself. "
		+ "active-only reads only the versions that can start now, much faster on a site with many old versions. "
		+ "To list the steps of a whole site, use find-process-page-usages-to-file. "
		+ "One call scans for up to 45 seconds: while complete is false, call again with the same "
		+ "arguments and continue-from. Never conclude that nothing uses the page until complete is true and "
		+ "unreadable-count is 0 in every reply. Schemas hidden from the user by record rights on SysSchema are missed "
		+ "without a notice. Reads only.")]
	public ProcessPageUsageResult Find(
		[Description("environment-name (required) and at least one of page-names, object-names, element-types; active-only, continue-from.")]
		[Required]
		FindProcessPageUsagesArgs args) =>
		Search(args, ValidArguments, reply => McpResultSize.Of(reply) <= McpResultSize.InlineReplyBudgetBytes);

	/// <summary>Checks the arguments and searches; shared with the tool that writes the reply to a file.</summary>
	/// <param name="args">What to look for and where to continue.</param>
	/// <param name="validArguments">The arguments of the calling tool, named when an unknown one is refused.</param>
	/// <param name="fits">Whether a reply is small enough; <see langword="null"/> when any size is.</param>
	/// <returns>The usages, or why nothing was searched.</returns>
	internal ProcessPageUsageResult Search(FindProcessPageUsagesArgs args, string validArguments,
		Func<ProcessPageUsageResult, bool> fits) {
		if (args is null) {
			return new ProcessPageUsageResult(false, "args is required.");
		}
		// A dropped misspelled filter would widen the search or change its meaning without a word.
		string unknownArgument = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData, validArguments);
		if (!string.IsNullOrWhiteSpace(unknownArgument)) {
			return new ProcessPageUsageResult(false, unknownArgument);
		}
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return new ProcessPageUsageResult(false, "environment-name is required.");
		}
		FindProcessPageUsagesOptions options = new() {
			Environment = args.EnvironmentName,
			PageNames = args.PageNames,
			ObjectNames = args.ObjectNames,
			ElementTypes = args.ElementTypes,
			ActiveOnly = args.ActiveOnly,
			ContinueFrom = args.ContinueFrom,
			MaxSeconds = ScanSeconds,
			Fits = fits
		};
		return ExecuteResolved<FindProcessPageUsagesCommand, ProcessPageUsageResult>(options,
			resolved => Redact(resolved.Find(options)),
			error => new ProcessPageUsageResult(false, error));
	}

	private static ProcessPageUsageResult Redact(ProcessPageUsageResult result) => result with {
		Error = result.Error is null ? null : SensitiveErrorTextRedactor.Redact(result.Error),
		Notices = result.Notices?.Select(SensitiveErrorTextRedactor.Redact).ToList()
	};
}

/// <summary>Arguments of <see cref="FindProcessPageUsagesTool"/>.</summary>
public record FindProcessPageUsagesArgs(
	[property: JsonPropertyName("environment-name"), Required,
		Description("Registered Creatio environment name.")]
	string EnvironmentName,
	[property: JsonPropertyName("page-names"),
		Description("Page schema names (codes, not captions). An unknown name is refused.")]
	string[] PageNames = null,
	[property: JsonPropertyName("object-names"),
		Description("Object names, such as Contact. An unknown name is refused.")]
	string[] ObjectNames = null,
	[property: JsonPropertyName("element-types"),
		Description("Step types: openEditPage, preconfiguredPage, autoGeneratedPage, userQuestion, verificationAction.")]
	string[] ElementTypes = null,
	[property: JsonPropertyName("continue-from"),
		Description("The continue-from of the previous reply, with the same other arguments.")]
	string ContinueFrom = null,
	[property: JsonPropertyName("active-only"),
		Description("Search only the active versions of the processes and cases that are switched on. Default false.")]
	bool ActiveOnly = false) {

	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}
