using System;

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
