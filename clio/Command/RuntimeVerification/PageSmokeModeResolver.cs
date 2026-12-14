using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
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
	public PageSmokeModeDecision Resolve(string page) => DecideWith(page, RowsOf);

	internal static PageSmokeModeDecision DecideWith(string page, Func<string, IReadOnlyList<PageListItem>> rowsOf) {
		try {
			return PageSmokeModeClassifier.Classify(page, rowsOf);
		}
		catch (PageSmokeModeLookupException exception) {
			return new PageSmokeModeDecision(PageSmokeModes.Form,
				$"Could not read page '{page}' to tell its mode ({exception.Message}); it is opened as a form page.");
		}
	}

	private IReadOnlyList<PageListItem> RowsOf(string name) {
		bool answered = pageList.TryListPages(new PageListOptions { SearchPattern = name, Limit = RowLimit },
			out PageListResponse response);
		if (!answered || response is null || !response.Success) {
			throw new PageSmokeModeLookupException(
				SensitiveErrorTextRedactor.Redact(response?.Error ?? "the list-pages query failed"));
		}
		return (response.Pages ?? [])
			.Where(page => string.Equals(page.SchemaName, name, StringComparison.OrdinalIgnoreCase))
			.ToList();
	}
}

internal sealed class PageSmokeModeLookupException(string message) : Exception(message);
