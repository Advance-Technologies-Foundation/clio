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
public sealed class PageListTool(
	PageListCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<PageListOptions>(command, logger, commandResolver) {

	internal const string ToolName = "list-pages";
	private const string SearchPatternParam = "search-pattern";

	/// <summary>
	/// What a list-pages item can be and where its type is confirmed. Shared by the get-tool-contract
	/// texts of list-pages and of the <c>pages</c> fields of create-app and get-app-info, which read pages
	/// through the same query; the resident <see cref="ListPages"/> description states the same facts in
	/// compact form because tools/list is size-budgeted.
	/// </summary>
	internal const string ResultKindsDescription =
		"Items are client-unit (JavaScript) schemas of the package: Freedom UI web and mobile pages, and also Classic modules and details. "
		+ "No item carries a type field. To confirm a Freedom UI page, call get-page and read page.schema-type "
		+ "(web = schema type 9, mobile = 10); 'unknown' or a failed read leaves the type unconfirmed. "
		+ "get-page REPLACES .clio-pages/{schema-name}/ on every call, so classify with a separate output-directory "
		+ "to keep in-place edits. To inspect a Classic schema, call get-client-unit-schema through clio-run "
		+ "with the item's uId as schema-uid (it is not in tools/list).";

	private static readonly Dictionary<string, string> LegacyAliases = new(StringComparer.Ordinal) {
		["app-code"] = "code",
		["appCode"] = "code",
		["packageName"] = "package-name",
		["searchPattern"] = SearchPatternParam,
		["search_pattern"] = SearchPatternParam,
		["nameFilter"] = SearchPatternParam,
		["name-filter"] = SearchPatternParam,
		["name_filter"] = SearchPatternParam,
		["pattern"] = SearchPatternParam,
		["name"] = SearchPatternParam,
		["pageName"] = SearchPatternParam,
		["page-name"] = SearchPatternParam,
		["schemaName"] = SearchPatternParam,
		["schema-name"] = SearchPatternParam,
		["environmentName"] = "environment-name"
	};

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	// tools/list is size-budgeted (McpProfileGatingTests), so this resident text is the compact form of
	// ResultKindsDescription: the same facts, fewer bytes, no apostrophes (JSON escapes each to 6 bytes).
	[Description("Lists client-unit (JavaScript) schemas: Freedom UI web and mobile pages, and Classic modules and details. No item carries a type field: get-page page.schema-type confirms a Freedom UI page (unknown or a failed read leaves the type unconfirmed; get-page replaces .clio-pages per call, so classify with a separate output-directory). Classic: clio-run get-client-unit-schema, item uId as schema-uid. Empty package results are cross-checked once; a failed check returns success:false.")]
	public PageListResponse ListPages([Description("environment-name preferred.")] [Required] PageListArgs args) {
		string? legacyAliasError = GetLegacyAliasError(args);
		if (!string.IsNullOrWhiteSpace(legacyAliasError)) {
			return new PageListResponse { Success = false, Error = legacyAliasError };
		}
		if (!string.IsNullOrWhiteSpace(args.PackageName) && !string.IsNullOrWhiteSpace(args.Code)) {
			return new PageListResponse { Success = false, Error = "Provide either package-name or code, not both." };
		}
		PageListOptions options = new() {
			PackageName = args.PackageName,
			AppCode = args.Code,
			SearchPattern = args.SearchPattern,
			// When limit is omitted, pass zero so the command applies its default cap; an
			// explicit zero means the same. The command rejects a negative limit instead of
			// treating it as "disable the cap".
			Limit = args.Limit ?? 0,
			UId = args.UId,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};
		return ExecuteWithCleanLog(options, () => {
			PageListCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<PageListCommand>(options);
			} catch (Exception ex) {
				return new PageListResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			resolvedCommand.TryListPages(options, out PageListResponse response);
			return response;
		});
	}

	private static string? GetLegacyAliasError(PageListArgs args) {
		return McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, LegacyAliases, string.Empty,
			"Valid: package-name, code, search-pattern, limit, environment-name, uri, login, password.");
	}
}

public sealed record PageListArgs(
	[property: JsonPropertyName("package-name")]
	[property: Description("Filter by package name")]
	string? PackageName = null,

	[property: JsonPropertyName("code")]
	[property: Description("Filter by installed application code using its primary package")]
	string? Code = null,

	[property: JsonPropertyName("search-pattern")]
	[property: Description("Filter by schema name pattern, e.g. 'UsrMyApp*'")]
	string? SearchPattern = null,

	[property: JsonPropertyName("limit")]
	[property: Description("Max results; omit or 0 = default 50; negative is rejected. Response reports total/truncated.")]
	int? Limit = null,

	[property: JsonPropertyName("uid")]
	[property: Description("Filter by schema UId (exact match). Use to locate a specific page directly from its UId in a Creatio designer URL (#/PageDesigner/<pageUId>).")]
	string? UId = null
) : ConnectionArgsBase {
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
