using System;
using System.Collections.Generic;
using Clio.Common;

namespace Clio.Command.RelatedPages;

/// <summary>
/// User-facing validation messages shared by the related-page MCP tools and the service, so the
/// required-field wording stays identical across the CLI and MCP surfaces. Mirrors the
/// <see cref="PageSchemaMetadataHelper.SchemaNameFormatError"/> pattern (no duplicated user-facing
/// string literals across call sites).
/// </summary>
internal static class RelatedPageAddonMessages {
	internal const string EntitySchemaNameRequired = "entity-schema-name is required.";
	internal const string TargetSchemaUIdInvalid =
		"The related-page add-on response is missing a valid targetSchemaUId.";
	internal const string PackageNameRequired = "package-name is required.";

	// The pages list itself. Shared by the MCP tool's argument guard and the service's ValidateRequest, which
	// previously carried near-identical inline literals (one with a trailing period, one without) — centralized
	// here so the CLI and MCP wording cannot drift.
	internal const string PagesRequired = "pages is required (send an empty list to clear all bindings / reset to inline)";
	internal const string PagesEntryRequired = "each entry in pages is required (a null pages entry was provided)";

	internal const string PreviewPageIsWebOnly =
		"The preview page is supported only by the web related-page add-on: the Creatio Mobile app does not read it. "
		+ "Remove the preview page arguments or use schema-type 'web'.";
	internal const string PreviewPageClearConflict =
		"clear-preview-page cannot be combined with preview-page-schema-name or preview-page-schema-uid; provide only one.";
	internal const string PreviewPageBlank =
		"The preview page is empty. Pass a page schema name or UId, use clear-preview-page to remove the binding, or "
		+ "omit the argument to keep the current one.";
	internal const string PreviewPageNotStored =
		"The page set WAS saved, but the environment did not store the preview page: this Creatio version probably does "
		+ "not support PreviewPageSchemaUId in the RelatedPage add-on.";
	internal static string AnotherPreviewPageStored(string storedPreviewUId) =>
		$"The page set WAS saved, but the environment still reports another preview page ({storedPreviewUId}): the "
		+ "requested one was not bound.";
	internal const string PreviewPageNotCleared =
		"The page set WAS saved, but the environment still reports a preview page for the object: the binding was not removed.";

	private const int MaxEchoedLength = 250;

	/// <summary>
	/// A caller-supplied value for a quoted place in a message: one line, bounded, and without quotes, so it cannot end
	/// the quoted text and go on as clio's own.
	/// </summary>
	internal static string Echo(string value) =>
		TextUtilities.SanitizeForDisplay(value?.Trim() ?? string.Empty, MaxEchoedLength)
			.Replace("'", string.Empty, StringComparison.Ordinal)
			.Replace("\"", string.Empty, StringComparison.Ordinal);

	internal static string UnsupportedAudience(string reason) =>
		$"A page entry targets an unsupported audience: {reason}. Without that support related-page bindings accept only "
		+ "the general audience (no role, or the 'All employees' role) and the portal audience (the 'All external users' "
		+ "role). Nothing was written.";
	internal static string RoleConflict(string role, string roleName) =>
		$"A page entry sets both role ('{Echo(role)}') and role-name ('{Echo(roleName)}') and they point at different audiences; "
		+ "provide only one, or make role-name resolve to the same audience as role.";
	internal static string RoleNameNotFound(string roleName) =>
		$"There is no organizational or functional role with the name '{Echo(roleName)}'. Nothing was written.";
	internal static string RoleNameAmbiguous(string roleName, IEnumerable<string> roleIds) =>
		$"Several roles have the name '{Echo(roleName)}': {string.Join(", ", roleIds)}. Pass the UId of the right one in role. "
		+ "Nothing was written.";
	internal static string RoleIdNotFound(string roleId) =>
		$"There is no role with the UId '{roleId}'. Nothing was written.";
	internal static string NotARole(string roleId) =>
		$"'{roleId}' is a user, not a role; a page can be bound only to an organizational or functional role. "
		+ "Nothing was written.";

	// CLI scalar-option pairing (RelatedPageSpecBuilder): an add page needs its matching default page, and a
	// no-option invocation is rejected rather than silently wiping the configuration.
	internal const string AddPageRequiresDefaultPage =
		"--add-page requires --default-page: the internal audience needs a default page to open a record, not just an add page.";
	internal const string PortalAddPageRequiresPortalDefaultPage =
		"--portal-add-page requires --portal-default-page: the portal audience needs a default page to open a record, not just an add page.";
	internal const string NoPageOptionsSpecified =
		"No pages specified. Provide --default-page (optionally with --add-page, --portal-default-page, or --portal-add-page). To clear all bindings (reset to inline), call the MCP tool with an empty pages list.";
}
