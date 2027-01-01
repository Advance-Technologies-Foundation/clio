using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.RelatedPages;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class GetRelatedPageAddonTool(
	GetRelatedPageAddonCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<GetRelatedPageAddonOptions>(command, logger, commandResolver) {

	internal const string ToolName = "get-related-page-addon";

	private const string ValidArguments =
		"Valid arguments: entity-schema-name, package-name, schema-type, environment-name, uri, login, password.";

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Reads the Freedom UI pages of an object. Returns its current RelatedPage configuration: which Freedom UI pages are bound as the default and the add page, per audience (role) and per record type.  Returns entitySchemaUId as the base/root entity identity resolved by Creatio, shared across replacing layers." +
		"Returns each entry's page-schema-uid + resolved page-schema-name, the role uid + resolved role-name (any role; absent when the role no longer exists), the is-default / is-add / is-ssp-default flags, and any type-column-value, plus the top-level type-column-uid and the bound record preview page (previewPageSchemaUId + resolved previewPageSchemaName; absent when none). " +
		"Read-only — makes no changes. Use this BEFORE create-related-page-addon for a safe read-modify-write: create REPLACES the whole configuration, so read the current pages first, modify, then send the full set back (otherwise the omitted entries are lost). The returned pages array is accepted by create-related-page-addon without changes; pass typeColumnUId as type-column-uid. The order of the entries is their priority: the first entry with a role of the user wins. " +
		"Prefer environment-name; keep direct connection args for emergency fallback only.")]
	public GetRelatedPageAddonResponse GetRelatedPageAddon(
		[Description("Parameters: entity-schema-name, package-name (required); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required] GetRelatedPageAddonArgs args) {
		// A mistyped schema-type would otherwise be dropped by the binder and the call would read the other add-on.
		string argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args?.ExtensionData, ValidArguments);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return new GetRelatedPageAddonResponse { Success = false, Error = argumentError };
		}
		if (string.IsNullOrWhiteSpace(args?.EntitySchemaName)) {
			return new GetRelatedPageAddonResponse { Success = false, Error = RelatedPageAddonMessages.EntitySchemaNameRequired };
		}
		if (string.IsNullOrWhiteSpace(args.PackageName)) {
			return new GetRelatedPageAddonResponse { Success = false, Error = RelatedPageAddonMessages.PackageNameRequired };
		}

		GetRelatedPageAddonOptions options = new() {
			EntitySchemaName = args.EntitySchemaName,
			PackageName = args.PackageName,
			SchemaType = args.SchemaType,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};

		// Story 19 (ENG-95262): the OPTIONS-AWARE overload, like every sibling in this cohort
		// (page-get, page-list, get-schema). The environment-less overload keys the execution lock on
		// McpToolExecutionLock.SharedFallbackKey, so holding it across this Creatio round-trip would make
		// every OTHER environment wait behind this one tenant's read.
		return ExecuteWithCleanLog(options, () => {
			GetRelatedPageAddonCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<GetRelatedPageAddonCommand>(options);
			} catch (Exception ex) {
				return new GetRelatedPageAddonResponse { Success = false, Error = ex.Message };
			}
			resolvedCommand.TryGet(options, out GetRelatedPageAddonResponse response);
			return response;
		});
	}
}

public sealed record GetRelatedPageAddonArgs(
	[property: JsonPropertyName("entity-schema-name")]
	[property: Description("Object (entity schema) name whose related pages to read, e.g. 'UsrDeliveryItem'.")]
	[property: Required]
	string EntitySchemaName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Package that owns the add-on configuration.")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name, e.g. 'local'. Preferred for normal MCP work.")]
	string? EnvironmentName = null,

	[property: JsonPropertyName("uri")]
	[property: Description("Direct Creatio URL. Use only when bootstrap is broken or before the environment can be registered through reg-web-app.")]
	string? Uri = null,

	[property: JsonPropertyName("login")]
	[property: Description("Direct Creatio login paired with `uri`. Emergency fallback only.")]
	string? Login = null,

	[property: JsonPropertyName("password")]
	[property: Description("Direct Creatio password paired with `uri`. Emergency fallback only.")]
	string? Password = null,

	[property: JsonPropertyName("schema-type")]
	[property: Description("Which add-on to read: 'web' (RelatedPage, default) or 'mobile' (MobileRelatedPage — the object's default mobile edit page).")]
	string? SchemaType = null
) {
	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
