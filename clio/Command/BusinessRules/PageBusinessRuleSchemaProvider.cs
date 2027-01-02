using System;
using System.Collections.Generic;
using System.Linq;

namespace Clio.Command.BusinessRules;

internal interface IPageBusinessRuleSchemaProvider {
	PageBusinessRuleSchemaContext GetSchema(string pageSchemaName, Guid packageUId);
}

internal sealed record PageBusinessRuleSchemaContext(
	string SchemaUId,
	Guid ParentSchemaUId,
	PageBundleInfo Bundle);

internal sealed class PageBusinessRuleSchemaProvider(
	IPageSchemaResolver pageSchemaResolver,
	IPageSchemaBodyParser bodyParser,
	IPageBundleBuilder bundleBuilder)
	: IPageBusinessRuleSchemaProvider {

	public PageBusinessRuleSchemaContext GetSchema(string pageSchemaName, Guid packageUId) {
		IReadOnlyList<PageDesignerHierarchySchema> hierarchy =
			pageSchemaResolver.ResolveHierarchy(pageSchemaName, packageUId);

		List<PageSchemaBundlePart> parts = hierarchy
			.Where(schema => schema.Body is not null)
			.Select(schema => new PageSchemaBundlePart(schema, bodyParser.Parse(schema.Body)))
			.ToList();
		PageBundleInfo bundle;
		try {
			bundle = bundleBuilder.Build(parts);
		} catch (JsonDiffApplierException resolveEx) {
			// Keep this provider's single failure contract (InvalidOperationException): strict resolution can now
			// reject an inherited chain the platform itself would reject, so translate it into a named, actionable error.
			throw new InvalidOperationException(resolveEx.ToPageBundleResolutionError(pageSchemaName), resolveEx);
		}

		PageDesignerHierarchySchema currentSchema = hierarchy[0];
		string parentSchemaUId = hierarchy.Skip(1).FirstOrDefault()?.UId;
		return new PageBusinessRuleSchemaContext(
			currentSchema.UId,
			string.IsNullOrWhiteSpace(parentSchemaUId) ? Guid.Empty : Guid.Parse(parentSchemaUId),
			bundle);
	}
}
