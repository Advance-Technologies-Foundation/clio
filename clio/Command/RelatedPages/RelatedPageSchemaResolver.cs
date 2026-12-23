using System;
using Clio.Common;
using Newtonsoft.Json.Linq;

namespace Clio.Command.RelatedPages;

/// <summary>
/// Resolves a page of the related-page add-on to the UId of its ROOT schema. The platform looks the page up by the
/// root UId only, so the UId of a replacing schema would be stored but the page would never open.
/// </summary>
internal interface IRelatedPageSchemaResolver {
	/// <summary>Resolves a page schema name.</summary>
	/// <param name="schemaName">Page schema name.</param>
	/// <returns>The root page schema UId in canonical "D" format.</returns>
	/// <exception cref="InvalidOperationException">The page does not exist or the lookup failed.</exception>
	string ResolveByName(string schemaName);

	/// <summary>Resolves the UId of any schema of the page, the root one or a replacing one.</summary>
	/// <param name="schemaUId">Page schema UId in any GUID format.</param>
	/// <returns>The root page schema UId in canonical "D" format, or <c>null</c> when no schema has this UId.</returns>
	/// <exception cref="InvalidOperationException">The lookup failed, or the page has no root schema.</exception>
	string FindByUId(string schemaUId);
}

/// <inheritdoc cref="IRelatedPageSchemaResolver" />
internal sealed class RelatedPageSchemaResolver(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder)
	: IRelatedPageSchemaResolver {

	private const string NameColumn = "Name";
	private const string UIdColumn = "UId";
	private const string ExtendParentColumn = ClassicEntitySchemaQuery.ExtendParentColumn;

	/// <inheritdoc />
	public string ResolveByName(string schemaName) {
		string name = schemaName.Trim();
		(JArray variants, string error) = PageSchemaMetadataHelper.QuerySysSchemaRows(
			applicationClient, serviceUrlBuilder, name, PageSchemaMetadataHelper.AllRows, (UIdColumn, UIdColumn),
			(ExtendParentColumn, ExtendParentColumn));
		if (variants is null) {
			throw NotResolved(name, error);
		}
		return Guid.TryParse(PageHierarchyChain.FindRootVariantUId(variants), out Guid rootUId) && rootUId != Guid.Empty
			? rootUId.ToString("D")
			: throw NotResolved(name, "the environment has no root schema for this page.");
	}

	/// <inheritdoc />
	public string FindByUId(string schemaUId) {
		string uId = Guid.Parse(schemaUId.Trim()).ToString("D");
		(JToken row, string error, bool notFound) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdWithStatus(
			applicationClient, serviceUrlBuilder, uId, requireRowsArray: true, (NameColumn, NameColumn),
			(ExtendParentColumn, ExtendParentColumn));
		if (notFound) {
			return null;
		}
		if (row is null) {
			throw NotResolved(uId, error);
		}
		return row[ExtendParentColumn]?.Value<bool?>() == false
			? uId
			: ResolveByName(row[NameColumn]?.ToString() ?? string.Empty);
	}

	private static InvalidOperationException NotResolved(string page, string reason) =>
		new($"Page '{page}' cannot be resolved: {reason}");
}
