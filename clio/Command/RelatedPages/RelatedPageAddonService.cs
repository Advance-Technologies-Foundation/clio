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
/// read-modify-write round-trip); names are the best-effort reverse resolution and may be <c>null</c>
/// when not resolvable. The entries keep the stored order, which is their priority.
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
	/// silently; a change that was not stored fails the call even though the page set is already saved. The order of the
	/// entries is kept: it is their priority. The UId of a row and the row keys this tool does not model are carried over
	/// to the new row of the same role, record type and default flag. A role other than the two standard ones is accepted
	/// only when the environment chooses pages by user role; a role error writes nothing.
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
	IRelatedPageSchemaResolver pageSchemaResolver,
	IRelatedPageRoleResolver roleResolver,
	ILogger logger)
	: IRelatedPageAddonService {

	private const string RelatedPageAddonName = "RelatedPage";
	// The mobile counterpart of the web RelatedPage add-on. It attaches to the same object (entity schema) via the
	// same EntitySchemaManager and carries the same Pages metadata shape — so only the add-on name changes. Selected
	// by RelatedPageAddonRequest/RelatedPageAddonReadRequest.SchemaType == Mobile (used by the mobile conversion flow
	// to register a converted mobile form page as the object's default mobile edit page).
	private const string MobileRelatedPageAddonName = "MobileRelatedPage";
	private const string PagesKey = "Pages";
	private const string UIdKey = "UId";
	private const string RoleKey = "Role";
	private const string PageSchemaUIdKey = "PageSchemaUId";
	private const string ActionsKey = "Actions";
	private const string PreviewPageSchemaUIdKey = "PreviewPageSchemaUId";

	// Maps the requested UI target to the platform add-on name written into the schema-designer request.
	private static string AddonNameFor(RelatedPageSchemaType schemaType) =>
		schemaType == RelatedPageSchemaType.Mobile ? MobileRelatedPageAddonName : RelatedPageAddonName;
	/// <summary>
	/// Validates the whole request before any remote call: required fields, a mandatory base default page,
	/// type-column consistency, and audience-role well-formedness (role and role-name must agree when both are set, and
	/// an explicit role must be a GUID). Centralizing the guard clauses keeps <see cref="Create"/> as orchestration.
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
		ValidateTypeColumnUId(request);
		foreach (RelatedPageSpec page in request.Pages) {
			ValidatePageIdentity(page);
		}
		foreach (RelatedPageSpec page in request.Pages) {
			ValidateRole(page);
		}
		// The Creatio Mobile app offers no audience choice, so a custom role there could never work.
		if (request.SchemaType == RelatedPageSchemaType.Mobile && request.Pages.Any(RelatedPageAudience.IsCustom)) {
			throw new ArgumentException(RelatedPageAddonMessages.UnsupportedAudience(
				"pages by user role exist only in the web related-page add-on (schema-type 'web')"));
		}
		ValidateDefaults(request.Pages);
	}

	private static void ValidateTypeColumnUId(RelatedPageAddonRequest request) {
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
	}

	private static void ValidatePageIdentity(RelatedPageSpec page) {
		// Each page needs a way to identify its page schema: a page-schema-name (resolved to a UId) OR an explicit
		// page-schema-uid (the round-trip vehicle from get-related-page-addon, robust to a page whose
		// name no longer reverse-resolves). Require at least one, and validate an explicit UId as a GUID up front
		// (symmetric with the role / package / type-column UId guards).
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

	private static void ValidateRole(RelatedPageSpec page) {
		if (string.IsNullOrWhiteSpace(page.Role)) {
			return;
		}
		// An explicit role must be a SysAdminUnit GUID. Validated here — before any remote call — symmetric with
		// the guards above.
		if (!Guid.TryParse(page.Role.Trim(), out _)) {
			throw new ArgumentException(
				$"role '{RelatedPageAddonMessages.Echo(page.Role)}' is not a valid SysAdminUnit GUID; use role-name to "
				+ "resolve a role by name.");
		}
		// get-related-page-addon returns BOTH the role UId and its name, so a replay carries both. For a standard role the
		// two are compared here; for a custom one the resolver compares the name with the role it reads.
		if (!string.IsNullOrWhiteSpace(page.RoleName) && !RelatedPageAudience.IsCustom(page)
			&& RelatedPageAudience.FindStandardRoleId(page.RoleName) != RelatedPageAudience.FindRoleId(page)) {
			throw new ArgumentException(RelatedPageAddonMessages.RoleConflict(page.Role, page.RoleName));
		}
	}

	private static void ValidateDefaults(IReadOnlyList<RelatedPageSpec> pages) {
		// A base default page for the GENERAL audience is mandatory: at least one is-default entry with no
		// type-column-value whose audience is general — role-less OR the "All employees" role (the shape the
		// Interface Designer writes for the base set). It is the page opened for a record and the fallback for any
		// type; portal ("All external users") and other role- or type-specific sets are layered on top. So an
		// add-only, typed-only, or audience-scoped-only configuration (e.g. a lone portal default) is rejected: the
		// designer does not guard against it, but it leaves the general audience with no page, so the tool must.
		// Checked after the role guards so an ambiguous/malformed role reports its own error first.
		if (!pages.Any(page => page.IsDefault
				&& string.IsNullOrWhiteSpace(page.TypeColumnValue)
				&& RelatedPageAudience.IsGeneral(page))) {
			throw new ArgumentException(
				"A base default page for the general audience is required: include one page with is-default=true, no "
				+ "type-column-value, and either no role or the 'All employees' role (the page opened for a record and "
				+ "the fallback for any record type without a dedicated set). Portal ('All external users') and "
				+ "type-specific pages are layered on top; a portal-only or other audience-scoped-only binding is rejected.");
		}
		ValidateAudienceCells(pages);
		// The portal audience with an ADD page must also have a DEFAULT page: an add page alone leaves portal users able to
		// ADD a record but with no page to OPEN one. The CLI enforces the same (--portal-add-page needs
		// --portal-default-page), and the general default is guaranteed above. A custom role needs no default of its own:
		// its users fall back to the default of their audience (see DescribeExternalRolesWithoutDefault).
		if (pages.Any(page => page.IsAdd && RelatedPageAudience.IsPortal(page))
			&& !pages.Any(page => page.IsDefault && RelatedPageAudience.IsPortal(page))) {
			throw new ArgumentException(
				$"The '{RelatedPageSpecBuilder.PortalRoleName}' audience has an add page but no default page. A page used to "
				+ "ADD a record needs a page to OPEN one for the same audience; add an is-default page for that audience.");
		}
	}

	// Runs before any remote call, and once more after custom role names are resolved: a role named in one entry and
	// passed by UId in another is one audience.
	private static void ValidateAudienceCells(IReadOnlyList<RelatedPageSpec> pages) {
		// At most one default page and one add page per (audience x type) cell — the shape the designer enforces
		// structurally. Two defaults for the same audience+type is ambiguous (which page opens?), as is two add
		// pages. The SAME page may still be both the default and the add for a cell (one is-default entry + one
		// is-add entry) — the designer's own two-entry pattern — so this guards duplicate FLAGS, not duplicate pages.
		foreach (IGrouping<(string, string), RelatedPageSpec> cell in pages.GroupBy(AudienceTypeCell)) {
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
	}

	// One normalization for the type-column value — used BOTH as the per-(audience, type) uniqueness key
	// (AudienceTypeCell) AND as the stored value (BuildPages), so the grouping key can never diverge from what is
	// persisted. NormalizeGuid canonicalizes a GUID (lower-case "D") regardless of input case/format; a blank value
	// is null (untyped) and a non-GUID value is returned trimmed as-is.
	private static string NormalizeTypeColumnValue(string typeColumnValue) =>
		string.IsNullOrWhiteSpace(typeColumnValue) ? null : RelatedPageAudience.NormalizeGuid(typeColumnValue);

	// Normalizes a page to its (audience, type) cell for the uniqueness guard. The type key uses the SAME helper BuildPages
	// uses for the stored value, so a lookup GUID that differs only in letter case or format is one cell.
	private static (string audience, string type) AudienceTypeCell(RelatedPageSpec page) =>
		(RelatedPageAudience.Key(page), NormalizeTypeColumnValue(page.TypeColumnValue));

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

		RelatedPageRoleResolution roles = roleResolver.Resolve(request.Pages);
		ValidateAudienceCells(roles.Pages);
		JsonArray pages = BuildPages(roles.Pages);
		string requestedPreviewUId = request.Preview is null or { Clear: true }
			? null
			: ResolvePreviewPageUId(request.Preview);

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
		JsonArray existingPages = metadata[PagesKey] as JsonArray;
		EnsureMissingRolesAreStored(roles.MissingRoleIds, existingPages);
		CarryOverExistingRows(existingPages, pages);
		metadata[PagesKey] = pages;
		// A reset-to-inline (empty page set) carries no typed page sets, and the empty-clear path early-returns from
		// ValidateRequest before the TypeColumnUId GUID guard — so drop any TypeColumnUId here instead of persisting
		// an unvalidated value that could never apply to an empty configuration.
		metadata["TypeColumnUId"] = request.Pages.Count == 0 || string.IsNullOrWhiteSpace(request.TypeColumnUId)
			? null
			: RelatedPageAudience.NormalizeGuid(request.TypeColumnUId);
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
		string saveWarning = CombineWarnings(typeColumnWarning, DescribeMissingRoles(roles.MissingRoleIds),
			DescribeExternalRolesWithoutDefault(roles), resetWarning, buildWarning);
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

	// A role that no longer exists is accepted only when the add-on already has a row for it: get-related-page-addon returns
	// such a row, and its result has to be accepted back. For a new row the UId is a mistake.
	private static void EnsureMissingRolesAreStored(IReadOnlyCollection<string> missingRoleIds, JsonArray existingPages) {
		HashSet<string> storedRoles = (existingPages?.OfType<JsonObject>() ?? [])
			.Select(row => RelatedPageAudience.NormalizeGuid(ReadString(row, RoleKey)))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		string unknownRole = missingRoleIds.FirstOrDefault(role => !storedRoles.Contains(role));
		if (unknownRole is not null) {
			throw new ArgumentException(RelatedPageAddonMessages.RoleIdNotFound(unknownRole));
		}
	}

	private static string DescribeMissingRoles(IReadOnlyCollection<string> missingRoleIds) =>
		missingRoleIds.Count == 0
			? null
			: $"The configuration keeps pages of roles that no longer exist: {string.Join(", ", missingRoleIds)}. "
				+ "Nobody gets these pages; remove the entries.";

	// Only a warning: the Interface Designer can save this shape, and what get-related-page-addon returns must be accepted.
	private static string DescribeExternalRolesWithoutDefault(RelatedPageRoleResolution roles) {
		string[] withoutDefault = roles.Pages
			.Where(page => page.IsAdd && roles.ExternalRoleIds.Contains(page.Role)
				&& !roles.Pages.Any(candidate => CanOpenRecordFor(candidate, page)))
			.DistinctBy(page => page.Role)
			.Select(page => $"'{RelatedPageAddonMessages.Echo(string.IsNullOrWhiteSpace(page.RoleName) ? page.Role : page.RoleName)}'").ToArray();
		return withoutDefault.Length == 0
			? null
			: $"External roles {string.Join(", ", withoutDefault)} have an add page but no page to open a record: add an "
				+ $"is-default page for the role or for '{RelatedPageSpecBuilder.PortalRoleName}'.";
	}

	// A default page of the role itself, of all external users or of everybody, for the same record type or for any type.
	private static bool CanOpenRecordFor(RelatedPageSpec candidate, RelatedPageSpec addPage) {
		string candidateType = NormalizeTypeColumnValue(candidate.TypeColumnValue);
		return candidate.IsDefault
			&& (candidate.Role == addPage.Role || RelatedPageAudience.IsPortal(candidate) || RelatedPageAudience.IsRoleLess(candidate))
			&& (candidateType is null || candidateType == NormalizeTypeColumnValue(addPage.TypeColumnValue));
	}

	// Keeps what an existing row has and the new row that takes its place does not: the UId, by which packages layer their
	// changes to a row, and the keys this tool does not model. A row with the same page goes first; then the page and the
	// add flag are not compared, so replacing the page of a row, or moving record creation to a separate page, does not
	// lose its other settings. An existing row is used once.
	private static void CarryOverExistingRows(JsonArray existingPages, JsonArray newPages) {
		List<JsonObject> existingRows = existingPages?.OfType<JsonObject>().ToList() ?? [];
		List<JsonObject> newRows = newPages.OfType<JsonObject>().ToList();
		HashSet<Guid> usedUIds = [];
		MatchRows((existingRow, newRow) => PagePlace(existingRow) == PagePlace(newRow)
			&& ReadBool(existingRow[ActionsKey] as JsonObject, "Add") == ReadBool(newRow[ActionsKey] as JsonObject, "Add")
			&& RelatedPageAudience.NormalizeGuid(ReadString(existingRow, PageSchemaUIdKey))
				== RelatedPageAudience.NormalizeGuid(ReadString(newRow, PageSchemaUIdKey)));
		MatchRows((existingRow, newRow) => PagePlace(existingRow) == PagePlace(newRow));

		void MatchRows(Func<JsonObject, JsonObject, bool> isSameRow) {
			foreach (JsonObject newRow in newRows.ToArray()) {
				JsonObject existingRow = existingRows.Find(row => isSameRow(row, newRow));
				if (existingRow is null) {
					continue;
				}
				existingRows.Remove(existingRow);
				newRows.Remove(newRow);
				CarryOverRow(existingRow, newRow, usedUIds);
			}
		}
	}

	private static void CarryOverRow(JsonObject existingRow, JsonObject newRow, HashSet<Guid> usedUIds) {
		// Two rows with one UId would be one row for the platform, so a repeated UId stays with the first row only.
		if (Guid.TryParse(ReadString(existingRow, UIdKey), out Guid uId) && uId != Guid.Empty && usedUIds.Add(uId)) {
			newRow[UIdKey] = uId.ToString("D");
		}
		CopyMissingKeys(existingRow, newRow);
		if (existingRow[ActionsKey] is JsonObject existingActions && newRow[ActionsKey] is JsonObject newActions) {
			CopyMissingKeys(existingActions, newActions);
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
		string role = ReadString(row, RoleKey);
		return (
			string.IsNullOrWhiteSpace(role) ? SysAdminUnitIds.AllEmployees.ToString("D") : RelatedPageAudience.NormalizeGuid(role),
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
		IReadOnlyDictionary<string, string> roleNameByUId = ResolveRoleNames(pages);
		foreach (JsonNode page in pages) {
			if (page is not JsonObject pageObject) {
				continue; // skip a null or non-object entry rather than dereferencing it
			}
			string pageSchemaUId = ReadString(pageObject, PageSchemaUIdKey);
			string role = ReadString(pageObject, RoleKey);
			bool isAdd = pageObject[ActionsKey] is JsonObject actions && ReadBool(actions, "Add");
			entries.Add(new RelatedPageEntry(
				pageSchemaUId,
				pageSchemaUId is not null && pageNameByUId.TryGetValue(pageSchemaUId, out string pageName) ? pageName : null,
				ReadBool(pageObject, "IsDefault"),
				isAdd,
				ReadBool(pageObject, "IsSspDefault"),
				role,
				role is null ? null : roleNameByUId.GetValueOrDefault(RelatedPageAudience.NormalizeGuid(role)),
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
			string pageSchemaUId = page is JsonObject pageObject ? ReadString(pageObject, PageSchemaUIdKey) : null;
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
		if (parent?[key] is not JsonValue value) {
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

	// Best effort, like the page names: the raw role UId is enough to send the entries back.
	private IReadOnlyDictionary<string, string> ResolveRoleNames(JsonArray pages) {
		string[] roles = pages.OfType<JsonObject>().Select(page => ReadString(page, RoleKey)).ToArray();
		try {
			return roleResolver.FindNames(roles);
		} catch (Exception exception) {
			logger.WriteWarning($"The names of the roles could not be read: {exception.Message}");
			return roles.Where(role => RelatedPageAudience.FindStandardRoleName(role) is not null)
				.Select(RelatedPageAudience.NormalizeGuid).Distinct()
				.ToDictionary(role => role, RelatedPageAudience.FindStandardRoleName);
		}
	}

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
	/// Builds the <c>Pages</c> array stored in the add-on's <c>metaData</c> string, mirroring the shape the
	/// Interface Designer sends: each entry carries a new <c>UId</c> (an
	/// existing row's one replaces it in <see cref="CarryOverExistingRows"/>), the resolved <c>PageSchemaUId</c>,
	/// <c>IsDefault</c>/<c>IsSspDefault</c> flags, an <c>Actions.Add</c> flag, and an optional audience
	/// <c>Role</c> plus <c>TypeColumnValue</c>. The rows keep the order of the request: it is their priority.
	/// </summary>
	private JsonArray BuildPages(IReadOnlyList<RelatedPageSpec> specs) {
		IReadOnlyDictionary<string, string> rootUIdByPage = ResolvePageSchemaUIds(specs);
		var pages = new JsonArray();
		foreach (RelatedPageSpec spec in specs) {
			pages.Add(new JsonObject {
				[UIdKey] = Guid.NewGuid().ToString("D"),
				[PageSchemaUIdKey] = rootUIdByPage[PageKey(spec)],
				["IsDefault"] = spec.IsDefault,
				["IsSspDefault"] = spec.IsSspDefault,
				[ActionsKey] = new JsonObject { ["Add"] = spec.IsAdd },
				[RoleKey] = spec.Role,
				["TypeColumnValue"] = NormalizeTypeColumnValue(spec.TypeColumnValue)
			});
		}
		return pages;
	}

	/// <summary>
	/// Resolves every DISTINCT page of the request to the <c>PageSchemaUId</c> to store: the UId of the page's root
	/// schema. A page named by several specs — e.g. the same page used as both the default and the add page — is
	/// resolved a single time. An explicit <c>page-schema-uid</c> can belong to a replacing schema, so it is resolved
	/// too; one that no schema has is stored as passed, so a configuration that points at a missing page still
	/// round-trips from <c>get-related-page-addon</c>.
	/// </summary>
	private IReadOnlyDictionary<string, string> ResolvePageSchemaUIds(IReadOnlyList<RelatedPageSpec> specs) {
		var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (RelatedPageSpec spec in specs) {
			string page = PageKey(spec);
			if (!resolved.ContainsKey(page)) {
				resolved[page] = string.IsNullOrWhiteSpace(spec.PageSchemaUId)
					? pageSchemaResolver.ResolveByName(page)
					: pageSchemaResolver.FindByUId(page) ?? page;
			}
		}
		return resolved;
	}

	// What identifies the page in a spec: the explicit UId wins over the name. ValidateRequest guarantees one of them.
	private static string PageKey(RelatedPageSpec spec) =>
		(string.IsNullOrWhiteSpace(spec.PageSchemaUId) ? spec.PageSchemaName : spec.PageSchemaUId).Trim();

	// Unlike a row of the page set, a preview page that does not exist is an error: there is nothing to round-trip.
	private string ResolvePreviewPageUId(RelatedPagePreviewSpec preview) =>
		preview.SchemaUId is null
			? pageSchemaResolver.ResolveByName(preview.SchemaName)
			: pageSchemaResolver.FindByUId(preview.SchemaUId)
				?? throw new InvalidOperationException(
					$"Preview page '{preview.SchemaUId.Trim()}' cannot be resolved: schema not found.");
}
