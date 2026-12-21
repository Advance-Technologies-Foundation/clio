using System;
using System.Collections.Generic;
using System.Linq;

namespace Clio.Command.RuntimeVerification;

/// <summary>The kinds of Freedom UI page page-smoke can open.</summary>
public static class PageSmokeModes {

	/// <summary>A form page: <c>#Card/&lt;page&gt;/add</c>, or <c>#Card/&lt;page&gt;/edit/&lt;id&gt;</c> with a record.</summary>
	public const string Form = "form";

	/// <summary>A list page: <c>#Section/&lt;page&gt;</c>, which takes no record.</summary>
	public const string List = "list";
}

/// <summary>The mode page-smoke opens a page in, with a caveat when the mode was a fallback.</summary>
/// <param name="Mode"><see cref="PageSmokeModes.Form"/> or <see cref="PageSmokeModes.List"/>.</param>
/// <param name="Warning">What the caller must know about the mode, or null when it was read from the page.</param>
/// <param name="Refusal">
/// Why the page must not be opened at all - it is not on the environment, or it is a mobile page - or null. A refused page
/// would only wait out the whole timeout in the browser.
/// </param>
public sealed record PageSmokeModeDecision(string Mode, string Warning, string Refusal = null) {

	/// <summary>True when the mode was read from the page, not guessed after a failed lookup.</summary>
	public bool IsRead => Warning is null && Refusal is null;
}

/// <summary>
/// Decides whether a page is a list page, from the parent chain that list-pages reports for it. A page is a list page
/// when its parent, or a named parent up to three steps away, is built on a list template.
/// </summary>
public static class PageSmokeModeClassifier {

	/// <summary>How many named parents the walk follows; a deeper chain is treated as a form page.</summary>
	internal const int MaxParentDepth = 3;

	// Freedom UI record templates (docs/knowledge/Command/create-page-entity-binds-a-data-source-by-template-shape.md).
	// A page built on one is a form page, so the walk does not follow its parents.
	private static readonly HashSet<string> FormTemplates = new(StringComparer.OrdinalIgnoreCase) {
	    "PageWithTabsFreedomTemplate",
	    "BaseMiniPageTemplate",
	    "BlankPageTemplate"
	};

	// Mobile templates (ListEntityClientSchemasCommand): a mobile page opens in neither web route, so it is refused.
	private static readonly HashSet<string> MobileTemplates = new(StringComparer.OrdinalIgnoreCase) {
		"BaseMobileListTemplate",
		"BaseMobilePageTemplate",
		"MobilePageWithTabsFreedomTemplate"
	};

	private static readonly HashSet<string> ListTemplates = new(StringComparer.OrdinalIgnoreCase) {
		"ListPageV3Template",
		"ListPageV2Template",
		"ListFreedomTemplate",
		"BaseGridSectionTemplate"
	};

	/// <summary>Decides the mode of a page. A lookup that fails gives a form page with a warning; it never throws.</summary>
	/// <param name="page">Freedom UI page schema name.</param>
	/// <param name="rowsOf">The list-pages rows of a schema name; several rows when packages override one another.</param>
	/// <returns>The mode, with a warning when the page is not on the environment or its mode could not be read.</returns>
	public static PageSmokeModeDecision Classify(string page, Func<string, IReadOnlyList<PageListItem>> rowsOf) {
		try {
			Func<string, IReadOnlyList<PageListItem>> lookup = Remembering(rowsOf);
			IReadOnlyList<PageListItem> rows = lookup(page);
			if (rows.Count == 0) {
				return new PageSmokeModeDecision(PageSmokeModes.Form, null,
					$"Page '{page}' was not found on the environment, so nothing was opened. Schema names are case-sensitive "
					+ "on some databases: copy the exact name from list-pages.");
			}
			string template = FindTemplate(page, rows, lookup, 0);
			if (template is not null && MobileTemplates.Contains(template)) {
				return new PageSmokeModeDecision(PageSmokeModes.Form, null,
					$"Page '{page}' is a mobile page (built on {template}); page-smoke opens only web Freedom UI pages, "
					+ "so nothing was opened.");
			}
			return new PageSmokeModeDecision(template is null ? PageSmokeModes.Form : PageSmokeModes.List, null);
		}
		catch (PageSmokeModeLookupException exception) {
			return new PageSmokeModeDecision(PageSmokeModes.Form,
				$"Could not read page '{page}' to tell its mode ({exception.Message}); it is opened as a form page.");
		}
	}

	// A parent shared by two branches is asked for once per decision, not once per branch. A failed answer is kept as well:
	// Lazy rethrows the same failure to every branch that asks, without a second query.
	private static Func<string, IReadOnlyList<PageListItem>> Remembering(Func<string, IReadOnlyList<PageListItem>> rowsOf) {
		Dictionary<string, Lazy<IReadOnlyList<PageListItem>>> answers = new(StringComparer.OrdinalIgnoreCase);
		return name => {
			if (!answers.TryGetValue(name, out Lazy<IReadOnlyList<PageListItem>> answer)) {
				answer = new Lazy<IReadOnlyList<PageListItem>>(() => rowsOf(name) ?? []);
				answers[name] = answer;
			}
			return answer.Value;
		};
	}

	// The list or mobile template the page is built on, or null for a form page. A failed lookup of one named parent does
	// not decide the mode while another row still proves a list or mobile page. The failure is rethrown only when no row
	// does, so the caller reports the fallback with its reason.
	private static string FindTemplate(string name, IReadOnlyList<PageListItem> rows,
		Func<string, IReadOnlyList<PageListItem>> rowsOf, int depth) {
		PageSmokeModeLookupException failure = null;
		foreach (string parent in rows.Select(row => row.ParentSchemaName)) {
			if (string.IsNullOrWhiteSpace(parent)) {
				continue;
			}
			if (ListTemplates.Contains(parent) || MobileTemplates.Contains(parent)) {
				return parent;
			}
			if (!ShouldFollow(parent, name, depth)) {
				continue;
			}
			try {
				string template = FindTemplate(parent, rowsOf(parent) ?? [], rowsOf, depth + 1);
				if (template is not null) {
					return template;
				}
			}
			catch (PageSmokeModeLookupException exception) {
				failure ??= exception;
			}
		}
		if (failure is not null) {
			throw failure;
		}
		return null;
	}

	// A form template ends the walk. A page with the same name as its parent is an override in another package; its base
	// row is in rows too.
	private static bool ShouldFollow(string parent, string name, int depth) =>
		!FormTemplates.Contains(parent)
		&& depth < MaxParentDepth
		&& !string.Equals(parent, name, StringComparison.OrdinalIgnoreCase);
}
