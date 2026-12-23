using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command.AddonSchemaDesigner;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;

namespace Clio.Command.RelatedPages;

/// <summary>
/// Target UI of a related-page add-on: the web designer (<c>RelatedPage</c>) or the Creatio Mobile app
/// (<c>MobileRelatedPage</c>). Both add-ons attach to the same object (entity schema) and share the same
/// <c>Pages</c> metadata shape — only the add-on name differs — so the service handles both from one code path.
/// </summary>
public enum RelatedPageSchemaType {
	Web,
	Mobile
}

/// <summary>
/// Parses the CLI/MCP <c>schema-type</c> argument into a <see cref="RelatedPageSchemaType"/>. Null/empty defaults
/// to <see cref="RelatedPageSchemaType.Web"/> (back-compat with the web-only origin of the tool); an unrecognized
/// value is rejected so a typo cannot silently write the wrong add-on.
/// </summary>
public static class RelatedPageSchemaTypeParser {
	public static RelatedPageSchemaType Parse(string schemaType) {
		if (string.IsNullOrWhiteSpace(schemaType)
			|| string.Equals(schemaType.Trim(), "web", StringComparison.OrdinalIgnoreCase)) {
			return RelatedPageSchemaType.Web;
		}
		if (string.Equals(schemaType.Trim(), "mobile", StringComparison.OrdinalIgnoreCase)) {
			return RelatedPageSchemaType.Mobile;
		}
		throw new ArgumentException($"schema-type '{schemaType}' is not valid; use 'web' or 'mobile'.");
	}
}

/// <summary>
/// Input for configuring the <c>RelatedPage</c> / <c>MobileRelatedPage</c> add-on of an object.
/// <see cref="Pages"/> fully replaces the object's current related-page configuration. <see cref="SchemaType"/>
/// selects which add-on is written (default <see cref="RelatedPageSchemaType.Web"/>). <see cref="Preview"/> changes
/// the object's record preview page; <c>null</c> keeps the current one, also when <see cref="Pages"/> is empty.
/// </summary>
public sealed record RelatedPageAddonRequest(
	string PackageName,
	string EntitySchemaName,
	IReadOnlyList<RelatedPageSpec> Pages,
	string TypeColumnUId,
	RelatedPageSchemaType SchemaType = RelatedPageSchemaType.Web,
	RelatedPagePreviewSpec Preview = null);

/// <summary>
/// Outcome of a <see cref="IRelatedPageAddonService.Create"/> call.
/// </summary>
/// <param name="EntitySchemaUId">The base/root entity UId resolved by the add-on service, shared across
/// replacing layers, rather than an unsaved designer or replacing schema's UId.</param>
/// <param name="PreviewPageSchemaUId">The preview page bound after the write, or <c>null</c> when there is none or
/// a requested change could not be verified (then <paramref name="Warning"/> says so).</param>
public sealed record RelatedPageAddonResult(
	string EntitySchemaUId,
	string PackageUId,
	int PageCount,
	string AddonName,
	// Non-fatal warning surfaced to the caller (e.g. a fail-soft type-column check that could not be verified
	// because the fetched schema exposed no columns). Null when the write completed with nothing to flag.
	string Warning = null,
	string PreviewPageSchemaUId = null);

/// <summary>
/// Identifies the object whose current <c>RelatedPage</c> configuration should be read.
/// </summary>
public sealed record RelatedPageAddonReadRequest(
	string PackageName,
	string EntitySchemaName,
	RelatedPageSchemaType SchemaType = RelatedPageSchemaType.Web);

/// <summary>
/// The object's current <c>RelatedPage</c> configuration, decoded from the add-on metadata. Lets a caller
/// read the existing page set before a (replace-not-merge) <see cref="IRelatedPageAddonService.Create"/>,
/// so a single page can be added or removed without losing the rest.
/// </summary>
/// <param name="EntitySchemaUId">The base/root entity UId resolved by the add-on service, shared across
/// replacing layers, rather than an unsaved designer or replacing schema's UId.</param>
/// <param name="PreviewPageSchemaUId">The object's record preview page, or <c>null</c> when none is bound.</param>
/// <param name="PreviewPageSchemaName">Best-effort name of the preview page; <c>null</c> when not resolvable.</param>
public sealed record RelatedPageAddonReadResult(
	string EntitySchemaName,
	string EntitySchemaUId,
	string PackageName,
	string PackageUId,
	string AddonName,
	string TypeColumnUId,
	int PageCount,
	IReadOnlyList<RelatedPageEntry> Pages,
	string PreviewPageSchemaUId = null,
	string PreviewPageSchemaName = null);

/// <summary>
/// One decoded entry of the <c>RelatedPage</c> add-on's page set. Raw UIds are always returned (for a safe
/// read-modify-write round-trip); names are the best-effort reverse resolution (page schema name; the
/// standard platform audience role names) and may be <c>null</c> when not resolvable.
/// </summary>
public sealed record RelatedPageEntry(
	string PageSchemaUId,
	string PageSchemaName,
	bool IsDefault,
	bool IsAdd,
	bool IsSspDefault,
	string Role,
	string RoleName,
	string TypeColumnValue);

/// <summary>
/// Configures the <c>RelatedPage</c> add-on attached to an object (entity schema). Public seam over the
/// internal <see cref="IAddonSchemaDesignerClient"/> so the public command can depend on it.
/// </summary>
public interface IRelatedPageAddonService {
	/// <summary>
	/// Resolves the object/package/pages, then performs the add-on round-trip:
	/// <c>GetSchema</c> (the server auto-provisions the descriptor), replace the <c>Pages</c> metadata,
	/// <c>SaveSchema</c>, reset the client script cache, and rebuild static configuration. A requested preview page
	/// change is written in the same save and then read back, because an environment without that field drops it
	/// silently; a change that was not stored fails the call even though the page set is already saved. Row keys this
	/// tool does not model are carried over to the new row of the same audience, record type and default flag.
	/// </summary>
	RelatedPageAddonResult Create(RelatedPageAddonRequest request);

	/// <summary>
	/// Reads the object's current <c>RelatedPage</c> configuration: resolves the object/package, fetches the
	/// add-on via <c>GetSchema</c>, and decodes the page set (with best-effort reverse resolution of page and
	/// role names). Read-only — performs no save/rebuild. Pairs with <see cref="Create"/> so a caller can do a
	/// safe read-modify-write instead of blindly replacing the configuration.
	/// </summary>
	RelatedPageAddonReadResult Get(RelatedPageAddonReadRequest request);
}

internal sealed class RelatedPageAddonService(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IAddonSchemaDesignerClient addonSchemaDesignerClient,
	IEntityAddonTargetResolver targetResolver,
	IPageSchemaResolver pageSchemaResolver,
	IRelatedPagePreviewResolver previewResolver,
	ILogger logger)
	: IRelatedPageAddonService {

	private const string RelatedPageAddonName = "RelatedPage";
	// The mobile counterpart of the web RelatedPage add-on. It attaches to the same object (entity schema) via the
	// same EntitySchemaManager and carries the same Pages metadata shape — so only the add-on name changes. Selected
	// by RelatedPageAddonRequest/RelatedPageAddonReadRequest.SchemaType == Mobile (used by the mobile conversion flow
	// to register a converted mobile form page as the object's default mobile edit page).
	private const string MobileRelatedPageAddonName = "MobileRelatedPage";
	private const string PagesKey = "Pages";
	private const string ActionsKey = "Actions";
	private const string PreviewPageSchemaUIdKey = "PreviewPageSchemaUId";

	// Maps the requested UI target to the platform add-on name written into the schema-designer request.
	private static string AddonNameFor(RelatedPageSchemaType schemaType) =>
		schemaType == RelatedPageSchemaType.Mobile ? MobileRelatedPageAddonName : RelatedPageAddonName;
	// Single source of truth for the two audience role names is RelatedPageSpecBuilder (the CLI emitter of these
	// role names); alias them here so the emitter and this validator cannot drift, while the validation code below
	// still reads with the short unqualified names.
	private const string EmployeesRoleName = RelatedPageSpecBuilder.EmployeesRoleName;
	private const string PortalRoleName = RelatedPageSpecBuilder.PortalRoleName;

	/// <summary>
	/// The two audiences a related-page binding supports, mapped to their fixed seeded <c>SysAdminUnit</c> Ids
	/// (identical across Creatio installs): the general audience "All employees" (<c>a29a3ba5-…</c>) and the
	/// portal "All external users" role, which Creatio core references by the seeded constant
	/// <c>SysAdminUnitAllPortalUsersId</c>. Mapping them by their fixed Ids avoids a lookup and is safe because
	/// the Ids are invariant. These are the ONLY audiences the Interface Designer can produce: a custom role
	/// (by name or UId) is rejected up front by <see cref="ValidateRequest"/>, because the platform's runtime
	/// resolution of an arbitrary role in a related-page set has never been verified — writing one would risk a
	/// silently non-working configuration.
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> KnownPlatformRoleIds =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
			[EmployeesRoleName] = SysAdminUnitIds.AllEmployees.ToString(),
			[PortalRoleName] = SysAdminUnitIds.AllPortalUsers.ToString()
		};

	// Reverse of KnownPlatformRoleIds (UId -> name), used by the read path to surface friendly audience names
	// for the standard platform roles without a SysAdminUnit lookup.
	private static readonly IReadOnlyDictionary<string, string> KnownPlatformRoleNamesById =
		KnownPlatformRoleIds.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// Validates the whole request before any remote call: required fields, a mandatory base default page,
	/// type-column consistency, and audience-role well-formedness (role/role-name are mutually exclusive and an
	/// explicit role must be a GUID). Centralizing the guard clauses keeps <see cref="Create"/> as orchestration.
	/// </summary>
	private static void ValidateRequest(RelatedPageAddonRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.EntitySchemaName)) {
			throw new ArgumentException(RelatedPageAddonMessages.EntitySchemaNameRequired);
		}
		if (string.IsNullOrWhiteSpace(request.PackageName)) {
			throw new ArgumentException(RelatedPageAddonMessages.PackageNameRequired);
		}
		if (request.Pages is null) {
			throw new ArgumentException(RelatedPageAddonMessages.PagesRequired);
		}
		request.Preview?.Validate(request.SchemaType);
		if (request.Pages.Count == 0) {
			// An explicitly empty page set is a deliberate reset-to-inline: it clears every related-page binding.
			// This is the effective delete — the platform has no add-on delete, and an unconfigured object also
			// reports an empty Pages set — so there is nothing further to validate. The per-page, base-default,
			// and uniqueness guards below apply only to a non-empty configuration.
			return;
		}
		// A per-page type-column-value is meaningless without the type column it keys on: the platform matches
		// typed page sets by (TypeColumnUId, TypeColumnValue), so a typed page with no TypeColumnUId can never be
		// selected for a record type. Reject the inconsistent combination instead of silently saving dead pages.
		if (string.IsNullOrWhiteSpace(request.TypeColumnUId)
			&& request.Pages.Any(page => !string.IsNullOrWhiteSpace(page.TypeColumnValue))) {
			throw new ArgumentException(
				"type-column-uid is required when any page sets a type-column-value: a typed page set needs the "
				+ "type column it is keyed by, otherwise the platform can never match those pages to a record type.");
		}
		// type-column-uid is the entity column's u-id; reject a non-GUID up front (symmetric with the role and
		// package UId guards) instead of persisting a malformed value the platform can never resolve.
		if (!string.IsNullOrWhiteSpace(request.TypeColumnUId) && !Guid.TryParse(request.TypeColumnUId.Trim(), out _)) {
			throw new ArgumentException(
				$"type-column-uid '{request.TypeColumnUId}' is not a valid GUID; it must be the entity column's u-id.");
		}
		// Each page needs a way to identify its page schema: a page-schema-name (resolved to a UId) OR an explicit
		// page-schema-uid (used verbatim — the round-trip vehicle from get-related-page-addon, robust to a page whose
		// name no longer reverse-resolves). Require at least one, and validate an explicit UId as a GUID up front
		// (symmetric with the role / package / type-column UId guards).
		foreach (RelatedPageSpec page in request.Pages) {
			bool hasName = !string.IsNullOrWhiteSpace(page.PageSchemaName);
			bool hasUId = !string.IsNullOrWhiteSpace(page.PageSchemaUId);
			if (!hasName && !hasUId) {
				throw new ArgumentException("Each page entry requires a page-schema-name or a page-schema-uid.");
			}
			if (hasUId && !Guid.TryParse(page.PageSchemaUId.Trim(), out _)) {
				throw new ArgumentException(
					$"page-schema-uid '{page.PageSchemaUId}' is not a valid GUID; it must be the page schema's u-id.");
			}
			// type-column-value is a lookup RECORD Id — the platform matches typed page sets by
			// (TypeColumnUId, TypeColumnValue) as GUIDs — so reject a non-GUID up front, symmetric with the
			// type-column-uid / role / page-schema-uid GUID guards. Otherwise a malformed value is written verbatim
			// (NormalizeTypeColumnValue returns a non-GUID trimmed as-is) into a typed page the platform can never
			// select: a silent Success with a dead page — the very failure ValidateTypeColumn exists to prevent.
			if (!string.IsNullOrWhiteSpace(page.TypeColumnValue) && !Guid.TryParse(page.TypeColumnValue.Trim(), out _)) {
				throw new ArgumentException(
					$"type-column-value '{page.TypeColumnValue}' is not a valid GUID; it must be the lookup record's Id "
					+ "(the record in the reference lookup that type-column-uid points at).");
			}
		}
		// A page may describe its audience by an explicit role UId OR by role-name. get-related-page-addon returns
		// BOTH (the raw UId for a safe round-trip plus the friendly name), so a verbatim read-modify-write replay
		// legitimately carries both. Reject ONLY a genuine conflict — both set but pointing at DIFFERENT audiences
		// (role wins downstream via ResolvePageRole, so a disagreeing role-name would be silently dropped). When
		// they agree (the round-trip case) accept it and let role win. A malformed role is deferred to the GUID
		// guard below; a role-name outside the supported audiences surfaces here as a conflict.
		foreach (RelatedPageSpec page in request.Pages) {
			if (string.IsNullOrWhiteSpace(page.Role) || string.IsNullOrWhiteSpace(page.RoleName)
				|| !Guid.TryParse(page.Role.Trim(), out Guid roleId)) {
				continue;
			}
			bool roleNameAgrees =
				KnownPlatformRoleIds.TryGetValue(page.RoleName.Trim(), out string roleNameUId)
				&& Guid.TryParse(roleNameUId, out Guid roleNameId)
				&& roleNameId == roleId;
			if (!roleNameAgrees) {
				throw new ArgumentException(
					$"A page entry sets both role ('{page.Role.Trim()}') and role-name ('{page.RoleName.Trim()}') and "
					+ "they point at different audiences; provide only one, or make role-name resolve to the same "
					+ "audience as role.");
			}
		}
		// An explicit role must be a SysAdminUnit GUID. Validated here — before any remote call — symmetric with
		// the guards above (it previously fired inside BuildPages, after several round-trips).
		foreach (RelatedPageSpec page in request.Pages) {
			if (!string.IsNullOrWhiteSpace(page.Role) && !Guid.TryParse(page.Role.Trim(), out _)) {
				throw new ArgumentException(
					$"role '{page.Role}' is not a valid SysAdminUnit GUID; use role-name to resolve a role by name.");
			}
		}
		// Strict parity with the Interface Designer: a binding supports ONLY the two audiences the designer can
		// produce — the general audience (no role, or the "All employees" role) and the portal audience (the
		// "All external users" role). A custom role (by name or by a valid-but-other UId) is rejected: the
		// designer offers no such column, and the platform's runtime resolution of an arbitrary role in a
		// related-page set has never been verified, so writing one would risk a config that silently never
		// resolves. Checked after the GUID guard so a malformed role reports its own error first.
		foreach (RelatedPageSpec page in request.Pages) {
			if (!IsRecognizedAudience(page)) {
				throw new ArgumentException(
					"A page entry targets an unsupported audience. Related-page bindings support only the general "
					+ "audience (no role, or the 'All employees' role) and the portal audience (the 'All external "
					+ "users' role); a custom role is not supported.");
			}
		}
		// A base default page for the GENERAL audience is mandatory: at least one is-default entry with no
		// type-column-value whose audience is general — role-less OR the "All employees" role (the shape the
		// Interface Designer writes for the base set). It is the page opened for a record and the fallback for any
		// type; portal ("All external users") and other role- or type-specific sets are layered on top. So an
		// add-only, typed-only, or audience-scoped-only configuration (e.g. a lone portal default) is rejected: the
		// designer does not guard against it, but it leaves the general audience with no page, so the tool must.
		// Checked after the role guards so an ambiguous/malformed role reports its own error first.
		if (!request.Pages.Any(page => page.IsDefault
				&& string.IsNullOrWhiteSpace(page.TypeColumnValue)
				&& IsGeneralAudience(page))) {
			throw new ArgumentException(
				"A base default page for the general audience is required: include one page with is-default=true, no "
				+ "type-column-value, and either no role or the 'All employees' role (the page opened for a record and "
				+ "the fallback for any record type without a dedicated set). Portal ('All external users') and "
				+ "type-specific pages are layered on top; a portal-only or other audience-scoped-only binding is rejected.");
		}
		// At most one default page and one add page per (audience x type) cell — the shape the designer enforces
		// structurally. Two defaults for the same audience+type is ambiguous (which page opens?), as is two add
		// pages. The SAME page may still be both the default and the add for a cell (one is-default entry + one
		// is-add entry) — the designer's own two-entry pattern — so this guards duplicate FLAGS, not duplicate pages.
		foreach (IGrouping<(string, string), RelatedPageSpec> cell in request.Pages.GroupBy(AudienceTypeCell)) {
			if (cell.Count(page => page.IsDefault) > 1) {
				throw new ArgumentException(
					"More than one default page targets the same audience and type. Each (audience, type) may have "
					+ "only one is-default page; remove the duplicate default.");
			}
			if (cell.Count(page => page.IsAdd) > 1) {
				throw new ArgumentException(
					"More than one add page targets the same audience and type. Each (audience, type) may have only "
					+ "one is-add page; remove the duplicate add page.");
			}
		}
		// Every audience that has an ADD page must also have a DEFAULT page for that audience — an add page with no
		// matching default leaves that audience able to ADD a record but with no page to OPEN one. The CLI already
		// enforces this (--add-page needs --default-page, --portal-add-page needs --portal-default-page); the MCP
		// full-pages path must enforce the same invariant. The general audience's default is guaranteed above, so
		// this closes the portal (and any audience-scoped) gap.
		foreach (IGrouping<string, RelatedPageSpec> audience in request.Pages.GroupBy(AudienceKey)) {
			if (audience.Any(page => page.IsAdd) && !audience.Any(page => page.IsDefault)) {
				throw new ArgumentException(
					$"The '{audience.Key}' audience has an add page but no default page. A page used to ADD a record "
					+ "needs a page to OPEN one for the same audience; add an is-default page for that audience.");
			}
		}
	}

	// A page targets the GENERAL audience when it is role-less (applies to everyone) or scoped to the "All
	// employees" role — the base set the designer writes. Portal ("All external users") and custom roles are not
	// general, so a configuration whose only untyped default is one of those has no base page for the general audience.
	private static bool IsGeneralAudience(RelatedPageSpec page) =>
		(string.IsNullOrWhiteSpace(page.Role) && string.IsNullOrWhiteSpace(page.RoleName))
		|| string.Equals(page.RoleName?.Trim(), EmployeesRoleName, StringComparison.OrdinalIgnoreCase)
		|| IsRoleUId(page.Role, KnownPlatformRoleIds[EmployeesRoleName]);

	// A page targets the PORTAL audience when it is scoped to the "All external users" role — by name or by its
	// seeded UId.
	private static bool IsPortalAudience(RelatedPageSpec page) =>
		string.Equals(page.RoleName?.Trim(), PortalRoleName, StringComparison.OrdinalIgnoreCase)
		|| IsRoleUId(page.Role, KnownPlatformRoleIds[PortalRoleName]);

	// The audience bucket a page belongs to — general (role-less / "All employees") vs portal ("All external
	// users"). The audience half of AudienceTypeCell, reused by the add/default pairing guard.
	private static string AudienceKey(RelatedPageSpec page) =>
		IsPortalAudience(page) ? PortalRoleName : EmployeesRoleName;

	// True when a role reference equals a known platform role Id AS A GUID — so a valid UId in ANY format (canonical
	// "D", brace "{…}", or dash-less "N") matches the seeded Id. A plain string compare would wrongly reject e.g.
	// "{720b771c-…}" (accepted by Guid.TryParse) as an unsupported audience.
	private static bool IsRoleUId(string role, string knownRoleId) =>
		Guid.TryParse(role?.Trim(), out Guid roleId)
		&& Guid.TryParse(knownRoleId, out Guid knownId)
		&& roleId == knownId;

	// Normalizes a UId/GUID string to canonical "D" format (accepting e.g. brace "{…}" or dash-less "N" input), so
	// values written into the add-on metadata match what the Interface Designer stores and the platform matches at
	// runtime. A non-GUID value is returned trimmed (callers validate GUID-ness where it is required).
	private static string NormalizeGuid(string value) =>
		Guid.TryParse(value?.Trim(), out Guid parsed) ? parsed.ToString("D") : value?.Trim();

	// One normalization for the type-column value — used BOTH as the per-(audience, type) uniqueness key
	// (AudienceTypeCell) AND as the stored value (BuildPages), so the grouping key can never diverge from what is
	// persisted. NormalizeGuid canonicalizes a GUID (lower-case "D") regardless of input case/format; a blank value
	// is null (untyped) and a non-GUID value is returned trimmed as-is.
	private static string NormalizeTypeColumnValue(string typeColumnValue) =>
		string.IsNullOrWhiteSpace(typeColumnValue) ? null : NormalizeGuid(typeColumnValue);

	// A page's audience is recognized when it is the general audience (role-less / "All employees") or the portal
	// audience ("All external users") — the only two the designer produces. Anything else is a custom role, which
	// is not supported (see ValidateRequest).
	private static bool IsRecognizedAudience(RelatedPageSpec page) =>
		IsGeneralAudience(page) || IsPortalAudience(page);

	// Normalizes a page to its (audience, type) cell for the uniqueness guard. The general audience (role-less or
	// "All employees") collapses to one bucket — two untyped general defaults would both match an employee — and
	// the portal audience to another. The type key uses NormalizeTypeColumnValue — the SAME helper BuildPages uses
	// for the stored value — so the grouping key is byte-identical to what is persisted, and a lookup GUID that
	// differs only in letter case OR format (brace "{…}" / dash-less "N") is treated as one cell (it cannot slip
	// past as a distinct cell yet be written as the same value). Only recognized audiences reach here (ValidateRequest
	// rejects the rest first).
	private static (string audience, string type) AudienceTypeCell(RelatedPageSpec page) =>
		(AudienceKey(page), NormalizeTypeColumnValue(page.TypeColumnValue));

	// Parses the add-on's existing MetaData into a mutable object so the write can PRESERVE any top-level field
	// this tool does not model (see Create — keeps us safe against a future platform field added without a tool
	// update). A null / blank / non-object / unparseable body yields an empty object, so a fresh or malformed
	// baseline just starts clean instead of failing the write.
	private static JsonObject ParseMetadataObject(string metaData) {
		if (string.IsNullOrWhiteSpace(metaData)) {
			return new JsonObject();
		}
		try {
			return JsonNode.Parse(metaData) as JsonObject ?? new JsonObject();
		} catch (System.Text.Json.JsonException) {
			return new JsonObject();
		}
	}

	// Joins the non-null, non-blank warnings (the fail-soft type-column check plus the best-effort post-save
	// refreshes) into the single RelatedPageAddonResult.Warning channel, so an MCP/API caller — who cannot read
	// server logs — sees every non-fatal issue from one create. Null when there is nothing to flag.
	private static string CombineWarnings(params string[] warnings) {
		string[] present = warnings.Where(warning => !string.IsNullOrWhiteSpace(warning)).ToArray();
		return present.Length == 0 ? null : string.Join(" ", present);
	}

	public RelatedPageAddonResult Create(RelatedPageAddonRequest request) {
		ValidateRequest(request);

		(string packageUId, Guid packageId, EntityDesignSchemaDto entitySchema) =
			ResolveTarget(request.PackageName, request.EntitySchemaName);
		// Skip the type-column verification for a reset-to-inline (empty pages): the TypeColumnUId is dropped below
		// for an empty set (it can key no typed pages), so an ignored, stray value must not block the clear.
		string typeColumnWarning = request.Pages.Count == 0
			? null
			: ValidateTypeColumn(request.TypeColumnUId, entitySchema);

		IReadOnlyDictionary<string, string> roleByName = ResolveRoleNames(request.Pages);
		JsonArray pages = BuildPages(request.Pages, roleByName, packageId);
		string requestedPreviewUId = request.Preview is null or { Clear: true }
			? null
			: previewResolver.ResolveRootSchemaUId(request.Preview);

		string addonName = AddonNameFor(request.SchemaType);
		AddonGetRequestDto addonRequest = BuildAddonGetRequest(entitySchema, packageId, addonName);
		AddonSchemaDto schema = addonSchemaDesignerClient.GetSchema(addonRequest);
		string entitySchemaUId = ReadTargetSchemaUId(schema);
		// Start from the FETCHED metadata and replace only the keys this tool owns (Pages, TypeColumnUId and, only on
		// request, PreviewPageSchemaUId), so any OTHER top-level field survives the write: a wholesale rebuild would
		// silently drop a field the platform adds before this tool learns about it. Pages and TypeColumnUId are still
		// FULLY replaced (replace-not-merge for the configuration this tool manages); a row that keeps its place in
		// the configuration also keeps the keys this tool does not model.
		JsonObject metadata = ParseMetadataObject(schema.MetaData);
		CarryOverUnknownPageKeys(metadata[PagesKey] as JsonArray, pages);
		metadata[PagesKey] = pages;
		// A reset-to-inline (empty page set) carries no typed page sets, and the empty-clear path early-returns from
		// ValidateRequest before the TypeColumnUId GUID guard — so drop any TypeColumnUId here instead of persisting
		// an unvalidated value that could never apply to an empty configuration.
		metadata["TypeColumnUId"] = request.Pages.Count == 0 || string.IsNullOrWhiteSpace(request.TypeColumnUId)
			? null
			: NormalizeGuid(request.TypeColumnUId);
		if (request.Preview is { Clear: true }) {
			metadata.Remove(PreviewPageSchemaUIdKey);
		} else if (requestedPreviewUId is not null) {
			metadata[PreviewPageSchemaUIdKey] = requestedPreviewUId;
		}
		schema.MetaData = metadata.ToJsonString();

		addonSchemaDesignerClient.SaveSchema(schema);
		// Make the saved add-on visible to the current session without a full reload, then rebuild static client
		// content so online and offline users pick up the change. Both run AFTER the durable save and are best-effort
		// (warn-not-throw): each returns a non-fatal warning instead of failing an already-committed write, and those
		// warnings are surfaced to the caller (who cannot see server logs) alongside the type-column warning rather
		// than silently dropped.
		string resetWarning = addonSchemaDesignerClient.ResetClientScriptCache();
		string buildWarning = addonSchemaDesignerClient.BuildConfiguration();
		string saveWarning = CombineWarnings(typeColumnWarning, resetWarning, buildWarning);
		(string previewUId, string previewWarning) = request.Preview is null
			? (ReadPreviewPageSchemaUId(metadata), null)
			: VerifyStoredPreview(addonRequest, requestedPreviewUId, saveWarning);

		return new RelatedPageAddonResult(
			entitySchemaUId, packageUId, pages.Count, addonName,
			CombineWarnings(saveWarning, previewWarning),
			previewUId);
	}

	// Reads the add-on back after a requested preview change and compares it with the expected value (null = cleared).
	// A mismatch throws: reporting success would claim a binding that does not exist. A read-back that itself fails
	// proves nothing about the committed save, so it is a warning. The error carries the warnings of the save itself:
	// the caller gets no result to read them from.
	private (string previewUId, string warning) VerifyStoredPreview(
		AddonGetRequestDto addonRequest, string expectedPreviewUId, string saveWarning) {
		string storedPreviewUId;
		try {
			AddonSchemaDto stored = addonSchemaDesignerClient.GetSchema(addonRequest);
			// Not ParseMetadataObject: it reads unusable metadata as an empty object, which looks like "no preview page".
			if (string.IsNullOrWhiteSpace(stored.MetaData) || JsonNode.Parse(stored.MetaData) is not JsonObject metadata) {
				throw new InvalidOperationException("the environment returned the add-on without metadata");
			}
			storedPreviewUId = ReadPreviewPageSchemaUId(metadata);
		} catch (Exception exception) {
			string warning =
				"The add-on was saved, but the preview page change could not be verified: " + exception.Message
				+ ". Check it with get-related-page-addon.";
			logger.WriteWarning(warning);
			return (null, warning);
		}
		if (storedPreviewUId == expectedPreviewUId) {
			return (storedPreviewUId, null);
		}
		string error = RelatedPageAddonMessages.PreviewPageNotCleared;
		if (expectedPreviewUId is not null) {
			error = storedPreviewUId is null
				? RelatedPageAddonMessages.PreviewPageNotStored
				: RelatedPageAddonMessages.AnotherPreviewPageStored(storedPreviewUId);
		}
		throw new InvalidOperationException(CombineWarnings(error, saveWarning));
	}

	// The bound preview page in canonical form. The platform treats an empty GUID as "no preview", so does this.
	private static string ReadPreviewPageSchemaUId(JsonObject metadata) =>
		Guid.TryParse(ReadString(metadata, PreviewPageSchemaUIdKey), out Guid previewUId) && previewUId != Guid.Empty
			? previewUId.ToString("D")
			: null;

	// Copies the keys this tool does not model from each existing row to the new row that takes its place: the same
	// audience, record type and default flag. The page and the add flag are not compared, so replacing the page of a
	// row, or moving record creation to a separate page, does not lose its other settings. An existing row is used once.
	private static void CarryOverUnknownPageKeys(JsonArray existingPages, JsonArray newPages) {
		List<JsonObject> existingRows = existingPages?.OfType<JsonObject>().ToList() ?? [];
		foreach (JsonObject newRow in newPages.OfType<JsonObject>()) {
			var place = PagePlace(newRow);
			JsonObject existingRow = existingRows.Find(row => PagePlace(row) == place);
			if (existingRow is null) {
				continue;
			}
			existingRows.Remove(existingRow);
			CopyMissingKeys(existingRow, newRow);
			if (existingRow[ActionsKey] is JsonObject existingActions && newRow[ActionsKey] is JsonObject newActions) {
				CopyMissingKeys(existingActions, newActions);
			}
		}
	}

	// A new row always carries every key this tool models, so a key it lacks is one the tool does not know.
	private static void CopyMissingKeys(JsonObject source, JsonObject target) {
		foreach ((string key, JsonNode value) in source) {
			if (!target.ContainsKey(key)) {
				target[key] = value?.DeepClone();
			}
		}
	}

	// A role-less row and an "All employees" row are the same general audience, as in AudienceTypeCell.
	private static (string role, string type, bool isDefault) PagePlace(JsonObject row) {
		string role = ReadString(row, "Role");
		return (
			string.IsNullOrWhiteSpace(role) ? KnownPlatformRoleIds[EmployeesRoleName] : NormalizeGuid(role),
			NormalizeTypeColumnValue(ReadString(row, "TypeColumnValue")),
			ReadBool(row, "IsDefault"));
	}

	public RelatedPageAddonReadResult Get(RelatedPageAddonReadRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.EntitySchemaName)) {
			throw new ArgumentException(RelatedPageAddonMessages.EntitySchemaNameRequired);
		}
		if (string.IsNullOrWhiteSpace(request.PackageName)) {
			throw new ArgumentException(RelatedPageAddonMessages.PackageNameRequired);
		}

		(string packageUId, Guid packageId, EntityDesignSchemaDto entitySchema) =
			ResolveTarget(request.PackageName, request.EntitySchemaName);

		string addonName = AddonNameFor(request.SchemaType);
		AddonGetRequestDto addonRequest = BuildAddonGetRequest(entitySchema, packageId, addonName);
		// Read-only: GetSchema returns the (server auto-provisioned) add-on with its current metadata; no save.
		AddonSchemaDto schema = addonSchemaDesignerClient.GetSchema(addonRequest);
		string entitySchemaUId = ReadTargetSchemaUId(schema);
		// Parsed defensively, like on the write path: a malformed body or a non-object root yields an empty object, and
		// every field is read tolerantly, so a wrong-typed payload decodes to what it can instead of failing the read.
		JsonObject metadata = ParseMetadataObject(schema.MetaData);
		IReadOnlyList<RelatedPageEntry> pages = DecodePages(metadata);
		string typeColumnUId = ReadString(metadata, "TypeColumnUId");
		string previewUId = ReadPreviewPageSchemaUId(metadata);

		return new RelatedPageAddonReadResult(
			request.EntitySchemaName, entitySchemaUId, request.PackageName, packageUId,
			addonName, typeColumnUId, pages.Count, pages, previewUId, ResolvePageName(previewUId));
	}

	// Keep the fetched wire payload intact: the designer UId may identify an unsaved replacement,
	// whereas the add-on service has already resolved its persisted root target.
	private static string ReadTargetSchemaUId(AddonSchemaDto schema) =>
		EntityAddonTargetResolver.TryReadTargetSchemaUId(schema)?.ToString("D")
		?? throw new InvalidOperationException(RelatedPageAddonMessages.TargetSchemaUIdInvalid);

	/// <summary>
	/// Decodes the add-on's parsed <c>metaData</c> into the page set, mirroring the shape
	/// <see cref="BuildPages"/> writes. Raw UIds are preserved; page and role names are best-effort reverse
	/// resolutions (null when not resolvable). Returns an empty list for a never-configured object.
	/// </summary>
	private IReadOnlyList<RelatedPageEntry> DecodePages(JsonObject root) {
		var entries = new List<RelatedPageEntry>();
		if (root[PagesKey] is not JsonArray pages) {
			return entries;
		}
		// Reverse-resolve every DISTINCT PageSchemaUId to its name ONCE, then look up locally — mirroring the write
		// path's dedup (ResolvePageSchemaUIds). A Role x Type matrix reuses the same page across many entries (e.g.
		// one page as both the default and the add for several types), so a per-entry lookup would issue O(entries)
		// round-trips instead of O(distinct pages).
		IReadOnlyDictionary<string, string> pageNameByUId = ResolvePageNames(pages);
		foreach (JsonNode page in pages) {
			if (page is not JsonObject pageObject) {
				continue; // skip a null or non-object entry rather than dereferencing it
			}
			string pageSchemaUId = ReadString(pageObject, "PageSchemaUId");
			string role = ReadString(pageObject, "Role");
			bool isAdd = pageObject[ActionsKey] is JsonObject actions && ReadBool(actions, "Add");
			entries.Add(new RelatedPageEntry(
				pageSchemaUId,
				pageSchemaUId is not null && pageNameByUId.TryGetValue(pageSchemaUId, out string pageName) ? pageName : null,
				ReadBool(pageObject, "IsDefault"),
				isAdd,
				ReadBool(pageObject, "IsSspDefault"),
				role,
				ResolveRoleName(role),
				ReadString(pageObject, "TypeColumnValue")));
		}
		return entries;
	}

	/// <summary>
	/// Reverse-resolves every DISTINCT non-empty <c>PageSchemaUId</c> in the page set to its schema name with a
	/// single lookup per distinct UId (case-insensitive), mirroring the write path's
	/// <see cref="ResolvePageSchemaUIds"/> dedup. A UId that does not resolve maps to <c>null</c> (best-effort) and
	/// is not re-queried.
	/// </summary>
	private IReadOnlyDictionary<string, string> ResolvePageNames(JsonArray pages) {
		var pageNameByUId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (JsonNode page in pages) {
			string pageSchemaUId = page is JsonObject pageObject ? ReadString(pageObject, "PageSchemaUId") : null;
			if (string.IsNullOrWhiteSpace(pageSchemaUId) || pageNameByUId.ContainsKey(pageSchemaUId)) {
				continue;
			}
			pageNameByUId[pageSchemaUId] = ResolvePageName(pageSchemaUId);
		}
		return pageNameByUId;
	}

	// Reads a string field WITHOUT throwing on a wrong-typed payload: null when the key is absent or not a scalar;
	// the raw scalar text when it is present but not a JSON string (e.g. stored as a number). The platform is not
	// known to emit such shapes, but a read must degrade gracefully rather than surface a framework exception.
	private static string ReadString(JsonObject parent, string key) =>
		parent[key] is JsonValue value
			? (value.TryGetValue(out string text) ? text : value.ToString())
			: null;

	// Reads a boolean flag WITHOUT throwing: a real JSON bool passes through; a bool stored as the string
	// "true"/"false" is parsed; anything else (absent, number, object) is false.
	private static bool ReadBool(JsonObject parent, string key) {
		if (parent[key] is not JsonValue value) {
			return false;
		}
		if (value.TryGetValue(out bool flag)) {
			return flag;
		}
		return value.TryGetValue(out string text) && bool.TryParse(text, out bool parsed) && parsed;
	}

	/// <summary>Best-effort reverse resolution of a page <c>PageSchemaUId</c> to its schema name; null if absent/unresolvable.</summary>
	private string ResolvePageName(string pageSchemaUId) =>
		PageSchemaMetadataHelper.QueryPageSchemaNameByUId(applicationClient, serviceUrlBuilder, pageSchemaUId);

	/// <summary>Reverse resolution of a role UId to the standard platform audience name; null for custom/unknown roles.</summary>
	private static string ResolveRoleName(string roleUId) =>
		!string.IsNullOrWhiteSpace(roleUId) && KnownPlatformRoleNamesById.TryGetValue(roleUId, out string name)
			? name
			: null;

	/// <summary>
	/// Shared prologue for <see cref="Create"/> and <see cref="Get"/>: resolves the package to its UId (rejecting a
	/// missing package or a non-GUID UId), then resolves the target object (entity schema) from that package. Both
	/// entry points target the same object in the same package, so the resolution lives here rather than being
	/// duplicated (and drifting) in each.
	/// </summary>
	private (string packageUId, Guid packageId, EntityDesignSchemaDto entitySchema) ResolveTarget(
		string packageName, string entitySchemaName) {
		EntityAddonTarget target = targetResolver.Resolve(packageName, entitySchemaName);
		return (target.PackageUId, target.PackageId, target.EntitySchema);
	}

	/// <summary>
	/// Builds the related-page add-on <c>GetSchema</c> request for the resolved object — the single shape both
	/// <see cref="Create"/> and <see cref="Get"/> send. <paramref name="addonName"/> selects the web
	/// (<c>RelatedPage</c>) or mobile (<c>MobileRelatedPage</c>) add-on.
	/// </summary>
	private static AddonGetRequestDto BuildAddonGetRequest(
		EntityDesignSchemaDto entitySchema, Guid packageId, string addonName) =>
		EntityAddonTargetResolver.BuildGetRequest(entitySchema, packageId, addonName);

	/// <summary>
	/// Verifies a supplied <c>TypeColumnUId</c> is a real column of the resolved object (its own or an inherited
	/// column). Typed page sets are matched by (TypeColumnUId, TypeColumnValue), so a well-formed-but-wrong column
	/// UId would write typed pages the platform can never select — a silent <c>Success=true</c> with dead pages.
	/// The object's schema was already fetched to resolve it, so this adds no round-trip. Fail-soft: if the fetched
	/// schema exposes no columns (an unverifiable response), the check is skipped rather than false-rejecting a
	/// valid set — mirroring the codebase's other best-effort existence checks. The GUID shape is enforced upstream
	/// by <see cref="ValidateRequest"/>; a non-empty non-GUID value never reaches here with a column to match.
	/// </summary>
	// Returns a non-fatal warning when the type-column check had to be skipped (fail-soft), or null when there is
	// nothing to flag. The warning is BOTH logged (server-side trail) AND returned so the command/tool can surface
	// it in the result payload — an MCP/API caller does not see server logs.
	private string ValidateTypeColumn(string typeColumnUId, EntityDesignSchemaDto entitySchema) {
		if (string.IsNullOrWhiteSpace(typeColumnUId) || !Guid.TryParse(typeColumnUId.Trim(), out Guid typeColumnId)) {
			return null;
		}
		var columns = SchemaColumns(entitySchema).ToList();
		if (columns.Count == 0) {
			// Never false-reject: an unverifiable schema must not block a valid write. But an object that supports
			// related pages exposing ZERO columns (own + inherited) is unlikely — a partial/incomplete GetSchema (a
			// transient server condition) is the more probable cause — so both log AND return a warning, because an
			// unverified TypeColumnUId is about to be written straight into the add-on (replace-not-merge).
			string warning =
				$"type-column-uid '{typeColumnUId.Trim()}' could not be verified: object '{entitySchema.Name}' returned "
				+ "no columns (own or inherited), so the type-column existence check was skipped and the value was written "
				+ "unverified. If the typed pages do not resolve at runtime, re-check the type column — the schema fetch "
				+ "may have been incomplete.";
			logger.WriteWarning(warning);
			return warning;
		}
		if (columns.All(column => column.UId != typeColumnId)) {
			throw new InvalidOperationException(
				$"type-column-uid '{typeColumnUId}' is not a column of object '{entitySchema.Name}'. It must be the "
				+ "u-id of a column on the object — the record-type lookup (e.g. Type or Category) the typed page sets "
				+ "are keyed by.");
		}
		return null;
	}

	// The object's own plus inherited columns (a type column is commonly inherited — e.g. Case.Category), matching
	// how the column-properties read path spans both sets.
	private static IEnumerable<EntitySchemaColumnDto> SchemaColumns(EntityDesignSchemaDto entitySchema) =>
		(entitySchema.Columns ?? []).Concat(entitySchema.InheritedColumns ?? []);

	/// <summary>
	/// Resolves every distinct role NAME referenced by the page specs to its <c>SysAdminUnit</c> Id. An explicit
	/// role UId on a spec wins and is not resolved here. Only the two supported audiences ("All employees" and
	/// "All external users") map to their fixed seeded Ids — no remote lookup is issued; any other name is
	/// rejected upstream by <see cref="ValidateRequest"/>, so it never reaches here.
	/// </summary>
	private static IReadOnlyDictionary<string, string> ResolveRoleNames(IReadOnlyList<RelatedPageSpec> specs) {
		var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (RelatedPageSpec spec in specs) {
			if (!string.IsNullOrWhiteSpace(spec.Role)
				|| string.IsNullOrWhiteSpace(spec.RoleName)) {
				continue;
			}
			string roleName = spec.RoleName.Trim();
			if (resolved.ContainsKey(roleName)) {
				continue;
			}
			if (KnownPlatformRoleIds.TryGetValue(roleName, out string knownRoleId)) {
				resolved[roleName] = knownRoleId;
				continue;
			}
			// Unreachable in the normal flow: ValidateRequest already rejects any audience outside the two known
			// roles. Kept as a defensive guard so a caller that bypasses validation fails loudly rather than
			// silently dropping the audience.
			throw new InvalidOperationException(
				$"Role name '{roleName}' is not a supported audience; only 'All employees' and 'All external users' "
				+ "are supported.");
		}
		return resolved;
	}

	/// <summary>
	/// Builds the <c>Pages</c> array stored in the add-on's <c>metaData</c> string, mirroring the shape the
	/// Interface Designer sends: each entry carries a fresh <c>UId</c>, the resolved <c>PageSchemaUId</c>,
	/// <c>IsDefault</c>/<c>IsSspDefault</c> flags, an <c>Actions.Add</c> flag, and an optional audience
	/// <c>Role</c> (from an explicit UId or a resolved role name — e.g. the portal "All external users"
	/// role) plus <c>TypeColumnValue</c>.
	/// </summary>
	private JsonArray BuildPages(
		IReadOnlyList<RelatedPageSpec> specs,
		IReadOnlyDictionary<string, string> roleByName,
		Guid packageId) {
		IReadOnlyDictionary<string, string> pageUIdByName = ResolvePageSchemaUIds(specs, packageId);
		var pages = new JsonArray();
		foreach (RelatedPageSpec spec in specs) {
			string role = ResolvePageRole(spec, roleByName);
			pages.Add(new JsonObject {
				["UId"] = Guid.NewGuid().ToString("D"),
				["PageSchemaUId"] = ResolvePageUId(spec, pageUIdByName),
				["IsDefault"] = spec.IsDefault,
				["IsSspDefault"] = spec.IsSspDefault,
				[ActionsKey] = new JsonObject { ["Add"] = spec.IsAdd },
				["Role"] = string.IsNullOrWhiteSpace(role) ? null : role,
				["TypeColumnValue"] = NormalizeTypeColumnValue(spec.TypeColumnValue)
			});
		}
		return pages;
	}

	/// <summary>
	/// Resolves every DISTINCT page-schema name to its effective <c>PageSchemaUId</c> once (case-insensitive), so a
	/// page named by several specs — e.g. the same page used as both the default and the add page — is resolved a
	/// single time rather than per entry. Resolution is package-aware and replacement-aware (via
	/// <see cref="IPageSchemaResolver"/>): a page replaced across packages resolves to the variant effective from
	/// the ADDON's package, not an arbitrary SysSchema row. Also validates each resolved UId as a GUID (symmetric
	/// with the role/package/type-column UId guards).
	/// </summary>
	private IReadOnlyDictionary<string, string> ResolvePageSchemaUIds(IReadOnlyList<RelatedPageSpec> specs, Guid packageId) {
		var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (RelatedPageSpec spec in specs) {
			// A spec with an explicit page-schema-uid is used verbatim (validated as a GUID in ValidateRequest), so
			// only a spec WITHOUT one needs its name resolved. ValidateRequest already guaranteed name-or-uid, so a
			// blank name here means the uid path is taken.
			if (!string.IsNullOrWhiteSpace(spec.PageSchemaUId) || string.IsNullOrWhiteSpace(spec.PageSchemaName)) {
				continue;
			}
			string pageName = spec.PageSchemaName.Trim();
			if (resolved.ContainsKey(pageName)) {
				continue;
			}
			// Resolve the effective page in the ADDON's package context (package-first + replacement hierarchy),
			// not a flat by-name lookup — element [0] of the hierarchy is the effective (current) schema.
			string pageUId = pageSchemaResolver.ResolveHierarchy(pageName, packageId)[0].UId;
			if (!Guid.TryParse(pageUId, out _)) {
				throw new InvalidOperationException(
					$"Resolved page '{pageName}' UId '{pageUId}' is not a valid GUID.");
			}
			resolved[pageName] = pageUId;
		}
		return resolved;
	}

	/// <summary>
	/// The <c>PageSchemaUId</c> stored for a spec: an explicit <c>page-schema-uid</c> wins (the round-trip vehicle
	/// from <c>get-related-page-addon</c>, which also survives a page whose name no longer resolves); otherwise the
	/// UId resolved from <c>page-schema-name</c> via <see cref="ResolvePageSchemaUIds"/>.
	/// </summary>
	private static string ResolvePageUId(RelatedPageSpec spec, IReadOnlyDictionary<string, string> pageUIdByName) =>
		!string.IsNullOrWhiteSpace(spec.PageSchemaUId)
			? spec.PageSchemaUId.Trim()
			: pageUIdByName[spec.PageSchemaName.Trim()];

	/// <summary>
	/// Chooses the audience role UId stored on a page entry: an explicit role UId wins (already validated as a
	/// GUID upfront in <see cref="ValidateRequest"/>), otherwise the role resolved from the spec's role name,
	/// otherwise none (the set applies to all users).
	/// </summary>
	private static string ResolvePageRole(RelatedPageSpec spec, IReadOnlyDictionary<string, string> roleByName) {
		if (!string.IsNullOrWhiteSpace(spec.Role)) {
			// Normalize to canonical "D" format so a valid UId given in brace/N format is stored the way the
			// Interface Designer writes it (and is matched by the platform at runtime), not verbatim.
			return NormalizeGuid(spec.Role);
		}
		if (string.IsNullOrWhiteSpace(spec.RoleName)) {
			return null;
		}
		string roleName = spec.RoleName.Trim();
		if (!roleByName.TryGetValue(roleName, out string roleUId)) {
			// ValidateRequest already rejects any audience outside the two known roles, so this is unreachable in the
			// normal flow. Look up via TryGetValue rather than the indexer so that, if that upstream invariant ever
			// diverges, this fails with a clear, traceable message instead of a bare KeyNotFoundException.
			throw new InvalidOperationException(
				$"Unexpected unresolved audience '{roleName}' — ValidateRequest should have rejected it before this point.");
		}
		return roleUId;
	}
}
