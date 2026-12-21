using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Clio.Common.EntitySchema;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Reports, after a page write that landed, the owners whose saved layout of a list on that page the write left
/// broken or out of date (APD-21135). Only reads, and never fails the write: a check that fails comes back as a report
/// whose note says so.
/// </summary>
/// <remarks>
/// Two steps around the save. <see cref="Before(IToolCommandResolver, EnvironmentOptions, string)"/> reads who saved
/// settings for the page and, only when somebody did, the page as it is before the save; <see cref="After"/> reads the
/// page again and compares. A page nobody saved settings for costs one select. The reads run in a site-response
/// capture of their own, so a refused read is never taken for the answer to the save.
/// </remarks>
internal static class SavedListSettingsProbe {

	internal const string FailureNotePrefix =
		"Saved list settings for this page could not be checked, so people who changed its lists' layout were not "
		+ "looked up: ";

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
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception exception) {
			return new SavedListSettingsCheck(null, null, SensitiveErrorTextRedactor.Redact(exception.Message));
		}
		if (rows?.Rows is not { Count: > 0 } || rows.ObjectDataFailure is not null) {
			return new SavedListSettingsCheck(rows, null, null);
		}
		PageBundleInfo pageBefore;
		try {
			pageBefore = readPage();
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception) {
			// Without the page as it was, nothing is reported as replaced and the note says so; the rest still runs.
			pageBefore = null;
		}
		return new SavedListSettingsCheck(rows, pageBefore, null);
	}

	/// <summary>Reads the page after the save and returns the report, or <see langword="null"/> when nobody is affected.</summary>
	/// <param name="check">What <see cref="Before(IToolCommandResolver, EnvironmentOptions, string)"/> read.</param>
	/// <param name="resolver">Resolves the reads for the same target the write used.</param>
	/// <param name="options">The write's environment options.</param>
	/// <param name="schemaName">The page that was written.</param>
	internal static SavedListSettingsReport After(SavedListSettingsCheck check, IToolCommandResolver resolver,
		EnvironmentOptions options, string schemaName) =>
		Isolated(() => After(check,
			() => ReadMergedPage(resolver, options, schemaName),
			entity => ReadObjectColumns(resolver, options, entity)));

	/// <summary>The second step with its reads supplied, so a test can arrange each one.</summary>
	internal static SavedListSettingsReport After(SavedListSettingsCheck check, Func<PageBundleInfo> readPage,
		Func<string, ObjectColumns> readObjectColumns) {
		if (check is null) {
			return null;
		}
		if (check.Failure is not null) {
			return Failed(check.Failure);
		}
		SavedPageSettingsRead rows = check.Rows;
		if (rows?.Rows is not { Count: > 0 }) {
			return null;
		}
		try {
			if (rows.ObjectDataFailure is not null) {
				return SavedListSettingsAnalyzer.Analyze(rows, null, null, _ => null);
			}
			// The page is read again only when somebody saved settings for it.
			PageBundleInfo pageAfter = readPage();
			return pageAfter is null
				? Failed("the page could not be read back after the save.")
				: SavedListSettingsAnalyzer.Analyze(rows, check.PageBefore, pageAfter, readObjectColumns);
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception exception) {
			return Failed(SensitiveErrorTextRedactor.Redact(exception.Message));
		}
	}

	private static SavedListSettingsReport Failed(string reason) =>
		new() { Note = FailureNotePrefix + reason };

	private static T Isolated<T>(Func<T> read) {
		using SiteResponseCapture.Scope _ = SiteResponseCapture.Begin();
		return read();
	}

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
		return command.TryGetPage(getOptions, out PageGetResponse response) && response?.Success == true
			? response.Bundle
			: null;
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
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception) {
			return null;
		}
	}
}

/// <summary>What the probe read before a save: the saved settings, and the page as it was when somebody had any.</summary>
/// <param name="Rows">The saved rows, or <see langword="null"/> when they could not be read.</param>
/// <param name="PageBefore">The page before the save, or <see langword="null"/> when nobody saved settings or it could
/// not be read.</param>
/// <param name="Failure">Why the saved settings could not be read, credentials redacted.</param>
internal sealed record SavedListSettingsCheck(SavedPageSettingsRead Rows, PageBundleInfo PageBefore, string Failure);
