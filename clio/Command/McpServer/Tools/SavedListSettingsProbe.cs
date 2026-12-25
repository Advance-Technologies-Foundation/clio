using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Clio.Common.EntitySchema;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Reports, after a page write that landed, the owners whose saved layout of a list on that page the write left
/// broken or out of date (APD-21135). Only reads, and never fails the write: the report is there only when it names
/// somebody, and a check that could not run comes back as a warning that says why.
/// </summary>
/// <remarks>
/// Two steps around the save. <see cref="Before(IToolCommandResolver, EnvironmentOptions, string)"/> reads who saved
/// settings for the page and, only when somebody did, the page as it is before the save; <see cref="After"/> reads the
/// page again and compares. A page nobody saved settings for costs one select. The reads run in a site-response
/// capture of their own, so a refused read is never taken for the answer to the save.
/// </remarks>
internal static class SavedListSettingsProbe {

	/// <summary>Starts every warning this check adds, so a caller or a test can recognize them all.</summary>
	internal const string WarningPrefix = "Saved list settings for this page ";

	internal const string FailureWarningPrefix = WarningPrefix
		+ "could not be checked, so people who changed its lists' layout were not looked up: ";

	internal const string PartialWarningPrefix = WarningPrefix + "were checked only in part: ";

	internal const string PageNotReadAfterSave = "the page could not be read back after the save.";

	/// <summary>Reads the saved settings and, when there are any, the page before the save.</summary>
	/// <param name="resolver">Resolves the reads for the same target the write uses.</param>
	/// <param name="options">The write's environment options.</param>
	/// <param name="schemaName">The page about to be written.</param>
	internal static SavedListSettingsCheck Before(IToolCommandResolver resolver, EnvironmentOptions options,
		string schemaName) =>
		Isolated(() => Before(
			() => resolver.Resolve<ISavedPageSettingsReader>(options).Read(schemaName),
			() => ReadMergedPage(resolver, options, schemaName)));

	/// <summary>The first step with its reads supplied, so a test can arrange each one.</summary>
	internal static SavedListSettingsCheck Before(Func<SavedPageSettingsRead> readRows,
		Func<PageBundleInfo> readPage) {
		SavedPageSettingsRead rows;
		try {
			rows = readRows();
		} catch (Exception exception) {
			return new SavedListSettingsCheck(null, null, null, SensitiveErrorTextRedactor.Redact(exception.Message));
		}
		if (rows?.Rows is not { Count: > 0 } || rows.ObjectDataFailure is not null) {
			return new SavedListSettingsCheck(rows, null, null, null);
		}
		try {
			return new SavedListSettingsCheck(rows, readPage(), null, null);
		} catch (Exception exception) {
			// Without the page as it was, nothing is reported as replaced and the answer says why; the rest still runs.
			return new SavedListSettingsCheck(rows, null, SensitiveErrorTextRedactor.Redact(exception.Message), null);
		}
	}

	/// <summary>Reads the page after the save and returns the report and the warning, either of them absent.</summary>
	/// <param name="check">What <see cref="Before(IToolCommandResolver, EnvironmentOptions, string)"/> read.</param>
	/// <param name="resolver">Resolves the reads for the same target the write used.</param>
	/// <param name="options">The write's environment options.</param>
	/// <param name="schemaName">The page that was written.</param>
	internal static SavedListSettingsOutcome After(SavedListSettingsCheck check, IToolCommandResolver resolver,
		EnvironmentOptions options, string schemaName) =>
		Isolated(() => After(check,
			() => ReadMergedPage(resolver, options, schemaName),
			entity => ReadObjectColumns(resolver, options, entity)));

	/// <summary>The second step with its reads supplied, so a test can arrange each one.</summary>
	internal static SavedListSettingsOutcome After(SavedListSettingsCheck check, Func<PageBundleInfo> readPage,
		Func<string, ObjectColumns> readObjectColumns) {
		if (check is null) {
			return SavedListSettingsOutcome.None;
		}
		if (check.Failure is not null) {
			return Failed(check.Failure);
		}
		SavedPageSettingsRead rows = check.Rows;
		if (rows?.Rows is not { Count: > 0 }) {
			// The rows read can all be other settings while this page's layouts are among the rest.
			return rows?.IsTruncated == true
				? new SavedListSettingsOutcome(null, PartialWarningPrefix + SavedListSettingsAnalyzer.TruncatedNote)
				: SavedListSettingsOutcome.None;
		}
		try {
			// Where the site refused the saved data, a row under the page's key names its owner without the page.
			if (rows.ObjectDataFailure is not null && rows.Rows.All(row => row.ListKey is null)) {
				return new SavedListSettingsOutcome(
					SavedListSettingsAnalyzer.Analyze(rows, null, null, null, _ => null), null);
			}
			// The page is read again only when somebody saved settings for it.
			PageBundleInfo pageAfter = readPage();
			if (pageAfter is null) {
				return Failed(PageNotReadAfterSave);
			}
			SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(rows, check.PageBefore,
				check.PageBeforeFailure, pageAfter, readObjectColumns);
			// A report that names somebody says in its note what the check left out; one that names nobody is absent,
			// so the answer still has to say it.
			IReadOnlyList<string> gaps =
				SavedListSettingsAnalyzer.Gaps(rows, check.PageBefore, check.PageBeforeFailure);
			string warning = report is null && gaps.Count > 0
				? PartialWarningPrefix + string.Join(" ", gaps)
				: null;
			return new SavedListSettingsOutcome(report, warning);
		} catch (Exception exception) {
			return Failed(SensitiveErrorTextRedactor.Redact(exception.Message));
		}
	}

	private static SavedListSettingsOutcome Failed(string reason) => new(null, FailureWarningPrefix + reason);

	private static T Isolated<T>(Func<T> read) {
		using SiteResponseCapture.Scope _ = SiteResponseCapture.Begin();
		return read();
	}

	// A page get-page cannot read is thrown as its error, so the warning can say why.
	private static PageBundleInfo ReadMergedPage(IToolCommandResolver resolver, EnvironmentOptions options,
		string schemaName) {
		var getOptions = new PageGetOptions {
			SchemaName = schemaName,
			Environment = options.Environment,
			Uri = options.Uri,
			Login = options.Login,
			Password = options.Password
		};
		PageGetCommand command = resolver.Resolve<PageGetCommand>(getOptions);
		if (command.TryGetPage(getOptions, out PageGetResponse response) && response?.Success == true
			&& response.Bundle is not null) {
			return response.Bundle;
		}
		throw new InvalidOperationException(string.IsNullOrWhiteSpace(response?.Error)
			? "get-page returned no page."
			: response.Error);
	}

	// An object whose columns cannot be read is passed on as unknown, and the analyzer then does not judge a saved
	// column with its own path, so a column a user added from the object is never reported as broken on a guess.
	private static ObjectColumns ReadObjectColumns(IToolCommandResolver resolver, EnvironmentOptions options,
		string entitySchemaName) {
		try {
			RuntimeEntitySchemaResult schema = resolver.Resolve<IRuntimeEntitySchemaReader>(options)
				.GetByName(entitySchemaName);
			return schema?.Columns is { Count: > 0 } columns
				? new ObjectColumns(columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal))
				: null;
		} catch (Exception) {
			return null;
		}
	}
}

/// <summary>What the probe read before a save: the saved settings, and the page as it was when somebody had any.</summary>
/// <param name="Rows">The saved rows, or <see langword="null"/> when they could not be read.</param>
/// <param name="PageBefore">The page before the save, or <see langword="null"/> when nobody saved settings or it could
/// not be read.</param>
/// <param name="PageBeforeFailure">Why the page before the save could not be read, credentials redacted.</param>
/// <param name="Failure">Why the saved settings could not be read, credentials redacted.</param>
internal sealed record SavedListSettingsCheck(
	SavedPageSettingsRead Rows,
	PageBundleInfo PageBefore,
	string PageBeforeFailure,
	string Failure);

/// <summary>What the check adds to a save's answer.</summary>
/// <param name="Report">The owners it names, or <see langword="null"/> when it names nobody.</param>
/// <param name="Warning">Why the check, or its comparison with the page before the save, could not run; or
/// <see langword="null"/>.</param>
internal sealed record SavedListSettingsOutcome(SavedListSettingsReport Report, string Warning) {

	internal static readonly SavedListSettingsOutcome None = new(null, null);

	/// <summary>The warnings to answer with: <paramref name="warnings"/> plus this one, if any.</summary>
	internal IReadOnlyList<string> AddWarningTo(IReadOnlyList<string> warnings) =>
		Warning is null ? warnings : [.. warnings ?? [], Warning];
}
