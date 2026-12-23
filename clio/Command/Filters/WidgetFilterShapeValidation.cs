using System.Collections.Generic;
using System.Linq;

namespace Clio.Command.Filters;

internal static class WidgetFilterShapeValidation {

	internal static SchemaValidationResult Validate(string body) {
		// An unreadable view-config diff is reported by the page's own JSON checks, so here it has no filters.
		IReadOnlyList<string> errors = EsqFilterShapeError.ToCappedMessages((WidgetFilterLocator.Locate(body) ?? [])
			.SelectMany(filter => EsqFilterReader.Read(filter.Group, filter.Path, filter.IsPartial).ShapeErrors));
		return new SchemaValidationResult { IsValid = errors.Count == 0, Errors = [.. errors] };
	}
}
