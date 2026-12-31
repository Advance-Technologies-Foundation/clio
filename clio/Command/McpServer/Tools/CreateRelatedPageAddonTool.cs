using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.RelatedPages;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class CreateRelatedPageAddonTool(
	CreateRelatedPageAddonCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<CreateRelatedPageAddonOptions>(command, logger, commandResolver) {

	internal const string ToolName = "create-related-page-addon";

	internal const string ValidArguments =
		"Valid arguments: entity-schema-name, package-name, pages, type-column-uid, schema-type, preview-page-schema-name, "
		+ "preview-page-schema-uid, clear-preview-page, environment-name (uri, login, password as an emergency fallback).";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Sets the Freedom UI pages of an object. Configures the RelatedPage add-on of the entity schema: which Freedom UI pages open by default and for adding records, optionally per user role and per record type.  Returns entitySchemaUId as the base/root entity identity resolved by Creatio, shared across replacing layers." +
		"Per-page role-name (or role, the UId) takes ANY organizational or functional role, of employees or of external users; 'All employees' is the internal audience and 'All external users' the PORTAL (self-service) one. " +
			"The ORDER of the pages list is the priority: for each record type and action the first entry with a role of the user wins; entries for 'All employees', 'All external users' or without a role are the fallback wherever they stand. " +
			"A role that does not exist, a name that several roles have, or an environment that does not choose pages by user role is refused with the reason and nothing is written. " +
		"Writes the RelatedPage add-on via AddonSchemaDesignerService and rebuilds static content. " +
		"The pages list fully REPLACES the object's current related-page configuration; an EMPTY pages list clears all page bindings (reset to inline — the effective delete). " +
		"A GENERAL base default page is MANDATORY: always include an is-default entry with no type-column-value scoped to the general audience — the 'All employees' role (or no role) — as the page opened for a record and the fallback for any record TYPE with no dedicated set (the general base is the INTERNAL audience; portal users still need their own 'All external users' default). The default page also serves record creation, so add a separate is-add page only when you want a DIFFERENT add page. Role-, portal- and type-specific pages layer on top; never bind only those, or only add pages, without the general base. " +
		"Set schema-type=mobile to write the MobileRelatedPage add-on instead (the object's default mobile edit page in the Creatio Mobile app) — pass a single is-default page with no role and no type-column-value; roles and record types are web-only. Used at the end of a web→mobile conversion to register the converted mobile form page. " +
			"Optional preview-page-schema-name / preview-page-schema-uid binds the record preview card shown when a user hovers a record link; omit both to keep the current one (an empty pages list keeps it too), clear-preview-page=true removes it. To change ONLY the preview page, read the pages with get-related-page-addon and send the full set back. " +
			"Resolve page-schema-name values with list-pages and the object/package with get-app-info. " +
		"Call get-guidance with name related-page-binding to learn the full flow. Prefer environment-name; keep direct connection args for emergency fallback only.")]
	public CreateRelatedPageAddonResponse CreateRelatedPageAddon(
		[Description("Parameters: entity-schema-name, package-name, pages (required); type-column-uid, preview-page-schema-name, preview-page-schema-uid, clear-preview-page optional; environment-name preferred; uri/login/password emergency fallback only.")]
		[Required] CreateRelatedPageAddonArgs args) {
		if (string.IsNullOrWhiteSpace(args?.EntitySchemaName)) {
			return new CreateRelatedPageAddonResponse { Success = false, Error = RelatedPageAddonMessages.EntitySchemaNameRequired };
		}
		if (string.IsNullOrWhiteSpace(args.PackageName)) {
			return new CreateRelatedPageAddonResponse { Success = false, Error = RelatedPageAddonMessages.PackageNameRequired };
		}
		if (args.Pages is null) {
			return new CreateRelatedPageAddonResponse { Success = false, Error = RelatedPageAddonMessages.PagesRequired };
		}
		if (args.Pages.Any(page => page is null)) {
			return new CreateRelatedPageAddonResponse { Success = false, Error = RelatedPageAddonMessages.PagesEntryRequired };
		}

		// A misspelled optional key ("preview-page-name") would otherwise be dropped by the binder: the pages would be
		// replaced and the call would report success without the requested change.
		string? argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData, ValidArguments);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return new CreateRelatedPageAddonResponse { Success = false, Error = argumentError };
		}

		List<RelatedPageSpec> pages = [];
		foreach (RelatedPageArg page in args.Pages) {
			if (!RelatedPageArgReader.TryRead(page, out RelatedPageSpec spec, out string? entryError)) {
				return new CreateRelatedPageAddonResponse { Success = false, Error = entryError };
			}
			pages.Add(spec);
		}

		CreateRelatedPageAddonOptions options = new() {
			EntitySchemaName = args.EntitySchemaName,
			PackageName = args.PackageName,
			TypeColumnUId = args.TypeColumnUId,
			SchemaType = args.SchemaType,
			PreviewPageSchemaName = args.PreviewPageSchemaName,
			PreviewPageSchemaUId = args.PreviewPageSchemaUId,
			ClearPreviewPage = args.ClearPreviewPage ?? false,
			Pages = pages,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};

		// Story 19 (ENG-95262), AC-04: the OPTIONS-AWARE overload — same defect as the sibling read tool.
		// The environment-less overload keys on McpToolExecutionLock.SharedFallbackKey, which this write's
		// Creatio round-trip would hold against every other tenant.
		return ExecuteWithCleanLog(options, () => {
			CreateRelatedPageAddonCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<CreateRelatedPageAddonCommand>(options);
			} catch (Exception ex) {
				return new CreateRelatedPageAddonResponse { Success = false, Error = ex.Message };
			}
			resolvedCommand.TryCreate(options, out CreateRelatedPageAddonResponse response);
			return response;
		});
	}
}

public sealed record CreateRelatedPageAddonArgs(
	[property: JsonPropertyName("entity-schema-name")]
	[property: Description("Object (entity schema) name the related pages belong to, e.g. 'UsrDeliveryItem'.")]
	[property: Required]
	string EntitySchemaName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Package that owns the add-on configuration.")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("pages")]
	[property: Description("Related-page entries in order of priority: the first entry with a role of the user wins. Fully replaces the object's current configuration. The pages array returned by get-related-page-addon is accepted without changes. Mark at most one entry per role/type bucket with is-default=true (the page opened on a record) and one with is-add=true (the page used to add a record); the same page may serve both. A general base default entry is MANDATORY — always include one with is-default=true, no type-column-value, and the 'All employees' role (or no role): the main record page and the fallback for any record TYPE. Portal ('All external users') users need their own default entry — the internal base is not a substitute for the portal audience. The default also serves adding, so add a separate is-add entry only for a DIFFERENT add page. Portal ('All external users') and type-specific pages layer on top; never bind only portal, only typed, or only add pages without the general base. Send an EMPTY list to clear ALL page bindings (reset to inline) — that is the effective delete; the base-default rule does not apply to an intentional clear.")]
	[property: Required]
	IReadOnlyList<RelatedPageArg> Pages,

	[property: JsonPropertyName("type-column-uid")]
	[property: Description("Optional UId of the type column that drives type-specific page sets. Omit for a single page set.")]
	string? TypeColumnUId = null,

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
	[property: Description("Target UI: 'web' (RelatedPage add-on, default) or 'mobile' (MobileRelatedPage add-on — the page opened for a record in the Creatio Mobile app). For 'mobile' pass a single is-default page with no role and no type-column-value (the object's default mobile edit page); roles, record types and portal audiences are web-only concepts.")]
	string? SchemaType = null,

	[property: JsonPropertyName("preview-page-schema-name")]
	[property: Description("Optional page schema name of the record preview card (a page based on BasePreviewPageTemplate). Omit to keep the current preview page. Web only.")]
	string? PreviewPageSchemaName = null,

	[property: JsonPropertyName("preview-page-schema-uid")]
	[property: Description("Optional page schema UId of the record preview card; wins over preview-page-schema-name. Omit to keep the current preview page. Web only.")]
	string? PreviewPageSchemaUId = null,

	[property: JsonPropertyName("clear-preview-page")]
	[property: Description("When true, removes the object's preview page. Cannot be combined with preview-page-schema-name or preview-page-schema-uid. Default false. Web only.")]
	bool? ClearPreviewPage = null
) {
	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

public sealed record RelatedPageArg(
	[property: JsonPropertyName("page-schema-name")]
	[property: Description("Freedom UI page schema name, e.g. 'UsrDeliveryItemFormPage'. Required UNLESS page-schema-uid is supplied. When both are present, page-schema-uid wins and the name is ignored.")]
	string? PageSchemaName = null,

	[property: JsonPropertyName("is-default")]
	[property: Description("When true, this page opens by default when a record is opened. Default false.")]
	bool? IsDefault = null,

	[property: JsonPropertyName("is-add")]
	[property: Description("When true, this page is used when adding a new record. Default false.")]
	bool? IsAdd = null,

	[property: JsonPropertyName("is-ssp-default")]
	[property: Description("Low-level RelatedPagesMetadata IsSspDefault flag; leave false. This is NOT how the portal audience is set — to target portal (self-service) users, add a page entry with role-name 'All external users'. Default false.")]
	bool? IsSspDefault = null,

	[property: JsonPropertyName("role")]
	[property: Description("Optional role UId: any organizational or functional role, never a user. Use it instead of role-name when several roles have the same name. Omit for all users (the general audience).")]
	string? Role = null,

	[property: JsonPropertyName("type-column-value")]
	[property: Description("Optional type-column value (used with type-column-uid) for a type-specific page set.")]
	string? TypeColumnValue = null,

	[property: JsonPropertyName("role-name")]
	[property: Description("Optional role NAME (alternative to role): 'All employees' (internal), 'All external users' (portal/self-service) or any other organizational or functional role. The name must belong to exactly one role. Omit for all users (the general audience).")]
	string? RoleName = null,

	[property: JsonPropertyName("page-schema-uid")]
	[property: Description("Optional explicit page schema UId. Prefer this when replaying a get-related-page-addon result: page-schema-name is not resolved, the UId of a replacing schema is stored as the page's root schema UId, and a UId that no schema has is stored as passed, so a page whose name no longer reverse-resolves still round-trips instead of being silently dropped. Omit to resolve by page-schema-name.")]
	string? PageSchemaUId = null
) {
	/// <summary>
	/// Keys without a parameter of their own: the camelCase keys of a <c>get-related-page-addon</c> entry are read from
	/// here, any other key refuses the call.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Reads one entry of <c>pages</c>. Besides the documented kebab-case keys it takes exactly the keys that
/// <c>get-related-page-addon</c> returns (<see cref="RelatedPageEntryDto"/>), so its result can be sent back unchanged.
/// </summary>
internal static class RelatedPageArgReader {
	private const string ValidKeys =
		"page-schema-name, page-schema-uid, is-default, is-add, is-ssp-default, role, role-name, type-column-value";

	private static readonly JsonSerializerOptions EntryOptions = new() {
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	// A returned key and the parameter that means the same.
	private static readonly (string Key, string Parameter, Func<RelatedPageArg, bool> IsSet)[] ReturnedKeys = [
		("pageSchemaUId", "page-schema-uid", page => page.PageSchemaUId is not null),
		("pageSchemaName", "page-schema-name", page => page.PageSchemaName is not null),
		("isDefault", "is-default", page => page.IsDefault is not null),
		("isAdd", "is-add", page => page.IsAdd is not null),
		("isSspDefault", "is-ssp-default", page => page.IsSspDefault is not null),
		("roleName", "role-name", page => page.RoleName is not null),
		("typeColumnValue", "type-column-value", page => page.TypeColumnValue is not null)
	];

	internal static bool TryRead(RelatedPageArg page, out RelatedPageSpec spec, out string? error) {
		spec = null;
		Dictionary<string, JsonElement> extra = page.ExtensionData ?? [];
		string? unknownKey = extra.Keys.FirstOrDefault(key => ReturnedKeys.All(returned => returned.Key != key));
		if (unknownKey is not null) {
			error = $"Unknown key '{McpToolArgumentSupport.DescribeCallerKey(unknownKey)}' in an entry of pages. Valid keys: "
				+ $"{ValidKeys}. An entry returned by get-related-page-addon is accepted without changes.";
			return false;
		}
		(string Key, string Parameter, Func<RelatedPageArg, bool> IsSet) repeated =
			ReturnedKeys.FirstOrDefault(returned => extra.ContainsKey(returned.Key) && returned.IsSet(page));
		if (repeated.Key is not null) {
			error = $"An entry of pages sets both '{repeated.Parameter}' and '{repeated.Key}'; send only one of them.";
			return false;
		}
		RelatedPageEntryDto returnedEntry;
		try {
			// A null means "not set", as for the documented keys.
			returnedEntry = JsonSerializer.SerializeToElement(
					extra.Where(pair => pair.Value.ValueKind != JsonValueKind.Null).ToDictionary())
				.Deserialize<RelatedPageEntryDto>(EntryOptions);
		} catch (JsonException exception) {
			error = $"An entry of pages has a value of a wrong type at '{McpToolArgumentSupport.DescribeCallerKey(exception.Path ?? "$")}'.";
			return false;
		}
		error = null;
		spec = new RelatedPageSpec(
			page.PageSchemaName ?? returnedEntry.PageSchemaName,
			page.IsDefault ?? returnedEntry.IsDefault,
			page.IsAdd ?? returnedEntry.IsAdd,
			page.IsSspDefault ?? returnedEntry.IsSspDefault,
			page.Role,
			page.TypeColumnValue ?? returnedEntry.TypeColumnValue,
			page.RoleName ?? returnedEntry.RoleName,
			page.PageSchemaUId ?? returnedEntry.PageSchemaUId);
		return true;
	}
}
