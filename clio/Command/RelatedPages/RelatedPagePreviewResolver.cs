using System;
using Clio.Common;
using Newtonsoft.Json.Linq;

namespace Clio.Command.RelatedPages;

/// <summary>
/// Requested change of the object's record preview page: the page shown as a card when a user hovers a link to a
/// record. A <c>null</c> spec on a request means "leave the current binding as it is".
/// </summary>
/// <param name="SchemaName">Preview page schema name; ignored when <paramref name="SchemaUId"/> is set.</param>
/// <param name="SchemaUId">Preview page schema UId.</param>
/// <param name="Clear">Removes the binding; mutually exclusive with the page name and UId.</param>
public sealed record RelatedPagePreviewSpec(string SchemaName = null, string SchemaUId = null, bool Clear = false) {
	/// <summary>
	/// Builds the spec from the raw CLI/MCP arguments, or returns <c>null</c> when none was passed. A blank value
	/// counts as passed, so <see cref="Validate"/> can reject it instead of silently keeping the old binding.
	/// </summary>
	public static RelatedPagePreviewSpec FromArguments(string schemaName, string schemaUId, bool clear) =>
		schemaName is null && schemaUId is null && !clear
			? null
			: new RelatedPagePreviewSpec(schemaName, schemaUId, clear);

	/// <summary>Validates the combination of arguments without any remote call.</summary>
	/// <param name="schemaType">Add-on the request writes; only the web one supports a preview page.</param>
	/// <exception cref="ArgumentException">The arguments are blank, malformed, contradictory or unsupported.</exception>
	internal void Validate(RelatedPageSchemaType schemaType) {
		if (schemaType == RelatedPageSchemaType.Mobile) {
			throw new ArgumentException(RelatedPageAddonMessages.PreviewPageIsWebOnly);
		}
		if (Clear) {
			if (SchemaName is not null || SchemaUId is not null) {
				throw new ArgumentException(RelatedPageAddonMessages.PreviewPageClearConflict);
			}
			return;
		}
		if ((SchemaName is null && SchemaUId is null)
			|| (SchemaName is not null && string.IsNullOrWhiteSpace(SchemaName))
			|| (SchemaUId is not null && string.IsNullOrWhiteSpace(SchemaUId))) {
			throw new ArgumentException(RelatedPageAddonMessages.PreviewPageBlank);
		}
		if (SchemaUId is not null && (!Guid.TryParse(SchemaUId.Trim(), out Guid uId) || uId == Guid.Empty)) {
			throw new ArgumentException(
				$"preview-page-schema-uid '{SchemaUId}' is not a valid GUID; it must be the preview page schema's u-id.");
		}
	}
}

/// <summary>Resolves the preview page of a request to the schema UId the platform can find at runtime.</summary>
internal interface IRelatedPagePreviewResolver {
	/// <summary>
	/// Resolves the page to the UId of its ROOT schema. The runtime looks the preview page up by the root UId only,
	/// so the UId of a replacing schema would be stored but never shown.
	/// </summary>
	/// <param name="preview">A validated spec that names a page.</param>
	/// <returns>The root page schema UId in canonical "D" format.</returns>
	/// <exception cref="InvalidOperationException">The page does not exist or the lookup failed.</exception>
	string ResolveRootSchemaUId(RelatedPagePreviewSpec preview);
}

/// <inheritdoc cref="IRelatedPagePreviewResolver" />
internal sealed class RelatedPagePreviewResolver(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder)
	: IRelatedPagePreviewResolver {

	private const string NameColumn = "Name";
	private const string UIdColumn = "UId";

	/// <inheritdoc />
	public string ResolveRootSchemaUId(RelatedPagePreviewSpec preview) {
		if (preview.SchemaUId is null) {
			return ResolveByName(preview.SchemaName.Trim());
		}
		Guid schemaUId = Guid.Parse(preview.SchemaUId.Trim());
		(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowByUId(
			applicationClient, serviceUrlBuilder, schemaUId.ToString("D"), (NameColumn, NameColumn));
		// The passed UId can belong to a replacing schema, so it only names the page.
		return row is null
			? throw NotResolved(schemaUId.ToString("D"), error)
			: ResolveByName(row[NameColumn]?.ToString());
	}

	private string ResolveByName(string schemaName) {
		(JArray variants, string error) = PageSchemaMetadataHelper.QuerySysSchemaRows(
			applicationClient, serviceUrlBuilder, schemaName, PageSchemaMetadataHelper.AllRows, (UIdColumn, UIdColumn),
			(ClassicEntitySchemaQuery.ExtendParentColumn, ClassicEntitySchemaQuery.ExtendParentColumn));
		if (variants is null) {
			throw NotResolved(schemaName, error);
		}
		return Guid.TryParse(PageHierarchyChain.FindRootVariantUId(variants), out Guid rootUId) && rootUId != Guid.Empty
			? rootUId.ToString("D")
			: throw NotResolved(schemaName, "the environment has no root schema for this page.");
	}

	private static InvalidOperationException NotResolved(string page, string reason) =>
		new($"Preview page '{page}' cannot be resolved: {reason}");
}
