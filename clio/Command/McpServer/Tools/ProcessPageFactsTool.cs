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

[McpServerToolType]
public sealed class ProcessPageFactsTool(
	ProcessPageFactsCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<ProcessPageFactsOptions>(command, logger, commandResolver) {

	internal const string ToolName = "get-process-page-facts";
	private const string SchemaNameParam = "schema-name";

	private static readonly Dictionary<string, string> LegacyAliases =
		// Seeded from the shared environment-name pair (which includes the snake_case spelling this map used to
		// miss) so the canonical aliases are defined once, exactly as the shared map's own doc instructs.
		new(McpToolArgumentSupport.EnvironmentNameAliases.ToDictionary(pair => pair.Key, pair => pair.Value),
				StringComparer.Ordinal) {
			["schemaName"] = SchemaNameParam,
			["pageName"] = SchemaNameParam,
			["page-name"] = SchemaNameParam,
			["page"] = SchemaNameParam,
			["name"] = SchemaNameParam
		};

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	// Classified like the other page READS this tool sits beside: it merges the page's schema chain in
	// process and returns a projection, touching no file. SharedFileResource stays None for that reason —
	// nothing here read-modify-writes .clio-pages the way update-page/sync-pages do.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Reads page facts for a process element. What a Pre-configured page element needs to know about a Freedom UI page: the buttons that can "
		+ "complete the page (with the caption the process designer records) and the page-scoped entity data "
		+ "sources. Pass these verbatim into the process descriptor's preconfiguredPage.buttons / .dataSources — "
		+ "they are page FACTS, not choices, and cannot be derived server-side because a page inherits buttons "
		+ "from its template chain. Choosing WHICH candidates complete the page is still yours. Items of a button "
		+ "menu are not candidates, because a menu item never completes a process step; 'warnings' names the "
		+ "ones that look like completing buttons. Fails for a Classic UI page, which completes "
		+ "through its own page-designer buttons instead.")]
	public ProcessPageFactsResponse GetProcessPageFacts(
		[Description("Parameters: schema-name (required), culture (optional, default en-US); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required] ProcessPageFactsArgs args) {
		string? legacyAliasError = GetLegacyAliasError(args);
		if (!string.IsNullOrWhiteSpace(legacyAliasError)) {
			return new ProcessPageFactsResponse {
				Success = false, SchemaName = args.SchemaName, Error = legacyAliasError
			};
		}
		if (string.IsNullOrWhiteSpace(args.SchemaName)) {
			return new ProcessPageFactsResponse { Success = false, Error = "schema-name is required." };
		}
		ProcessPageFactsOptions options = new() {
			SchemaName = args.SchemaName,
			Culture = args.Culture,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};
		return ExecuteWithCleanLog(options, () => {
			ProcessPageFactsCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<ProcessPageFactsCommand>(options);
			} catch (Exception ex) {
				return new ProcessPageFactsResponse {
					Success = false,
					SchemaName = args.SchemaName,
					Error = SensitiveErrorTextRedactor.Redact(ex.Message)
				};
			}
			resolvedCommand.TryGetFacts(options, out ProcessPageFactsResponse response);
			if (!string.IsNullOrEmpty(response?.Error)) {
				// The command's inner error can carry an HTTP/DataService message with the environment
				// URI/host; redact before it lands in the MCP transcript (parity with the resolution-failure
				// redaction above, and with GetClassicPageSourcesTool). Redacted HERE and not in the command:
				// the CLI shows the full message, where it goes no further than the operator's terminal.
				response.Error = SensitiveErrorTextRedactor.Redact(response.Error);
			}
			return response;
		});
	}

	private static string? GetLegacyAliasError(ProcessPageFactsArgs args) {
		return McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, LegacyAliases, ".",
			"Valid: schema-name, culture, environment-name, uri, login, password.");
	}

}

/// <summary>Arguments for <see cref="ProcessPageFactsTool"/>.</summary>
public sealed class ProcessPageFactsArgs {

	[JsonPropertyName("schema-name")]
	[Description("Freedom UI page schema name, e.g. 'UsrMyApp_FormPage'.")]
	public string? SchemaName { get; set; }

	[JsonPropertyName("culture")]
	[Description("Culture used to resolve resource-backed button captions. Default en-US.")]
	public string? Culture { get; set; }

	[JsonPropertyName("environment-name")]
	[Description("Registered clio environment name. Preferred.")]
	public string? EnvironmentName { get; set; }

	[JsonPropertyName("uri")]
	[Description("Direct Creatio URL; emergency/bootstrap fallback. Prefer environment-name.")]
	public string? Uri { get; set; }

	[JsonPropertyName("login")]
	[Description("Direct login paired with uri; fallback only.")]
	public string? Login { get; set; }

	[JsonPropertyName("password")]
	[Description("Direct password paired with uri; fallback only.")]
	public string? Password { get; set; }

	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; set; }

}
