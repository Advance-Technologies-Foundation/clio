using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;

namespace Clio.Command.RuntimeVerification;

/// <summary>Works out whether a page opens as a list page or a form page on one environment.</summary>
public interface IPageSmokeModeResolver {

	/// <summary>Decides the mode of a page. A lookup that fails gives a form page with a warning; it never throws.</summary>
	/// <param name="page">Freedom UI page schema name.</param>
	/// <returns>The mode and the warning, if any.</returns>
	PageSmokeModeDecision Resolve(string page);
}

internal sealed class PageSmokeModeResolver(PageListCommand pageList) : IPageSmokeModeResolver {

	// Enough for the page itself and the same-named overrides of it in other packages.
	private const int RowLimit = 200;

	/// <inheritdoc />
	public PageSmokeModeDecision Resolve(string page) => PageSmokeModeClassifier.Classify(page, RowsOf);

	private IReadOnlyList<PageListItem> RowsOf(string name) {
		bool answered = pageList.TryListPages(new PageListOptions { SearchPattern = name, ExactName = true, Limit = RowLimit },
			out PageListResponse response);
		if (!answered) {
			throw new PageSmokeModeLookupException(
				SensitiveErrorTextRedactor.ClampPreservingFence(
                    SensitiveErrorTextRedactor.Redact(response?.Error ?? "the list-pages query failed"), PageSmokeRunner.MaxErrorChars));
		}
		return response.Pages
			.Where(page => string.Equals(page.SchemaName, name, StringComparison.OrdinalIgnoreCase))
			.ToList();
	}
}

/// <summary>
/// Thrown by <see cref="PageSmokeModeResolver"/> when the list-pages query for a page or one of its parents fails, so the
/// mode of the page cannot be read. <see cref="PageSmokeModeClassifier.Classify"/> catches it and opens the page as a form
/// page with a warning that carries the redacted reason.
/// </summary>
/// <param name="message">The redacted, length-clamped reason the list-pages query failed.</param>
public sealed class PageSmokeModeLookupException(string message) : Exception(message);
