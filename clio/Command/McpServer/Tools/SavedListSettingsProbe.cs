using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Clio.Common.EntitySchema;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// After a page write that landed, reports the owners whose saved list settings for that page name a column the
/// page no longer has (APD-21135). Only reads, and never fails the write: a check that fails comes back as a report
/// whose note says so.
/// </summary>
internal static class SavedListSettingsProbe {

	internal const string FailureNotePrefix =
		"Saved list settings for this page could not be checked, so users who sorted or resized its lists were not "
		+ "looked up: ";

	/// <summary>Runs the check against <paramref name="schemaName"/> on the target <paramref name="options"/> name.</summary>
	/// <param name="resolver">Resolves the reads for the same target the write used.</param>
	/// <param name="options">The write's environment options.</param>
	/// <param name="schemaName">The page that was written.</param>
	/// <returns>The report, or <see langword="null"/> when nobody is affected.</returns>
	internal static SavedListSettingsReport TryReport(IToolCommandResolver resolver, EnvironmentOptions options,
		string schemaName) =>
		TryReport(
			() => resolver.Resolve<ISavedPageSettingsReader>(options).Read(schemaName),
			() => ReadMergedPage(resolver, options, schemaName),
			entity => ReadObjectColumns(resolver, options, entity));

	/// <summary>The check with its three reads supplied, so a test can arrange each one.</summary>
	internal static SavedListSettingsReport TryReport(Func<SavedPageSettingsRead> readRows,
		Func<PageBundleInfo> readPage, Func<string, IReadOnlySet<string>> readObjectColumns) {
		try {
			SavedPageSettingsRead rows = readRows();
			if (rows?.Rows is not { Count: > 0 }) {
				return null;
			}
			// The page is read only when somebody saved settings for it, so most writes pay for one select.
			PageBundleInfo page = rows.ObjectDataFailure is null ? readPage() : null;
			if (rows.ObjectDataFailure is null && page is null) {
				return Failed("the page could not be read back after the save.");
			}
			return SavedListSettingsAnalyzer.Analyze(rows, page, readObjectColumns);
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception exception) {
			return Failed(SensitiveErrorTextRedactor.Redact(exception.Message));
		}
	}

	private static SavedListSettingsReport Failed(string reason) =>
		new() { Note = FailureNotePrefix + reason };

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

	// An object whose columns cannot be read is passed on as unknown, and the analyzer then judges only the list's
	// own columns, so a column a user added from the object is never reported as broken on a guess.
	private static IReadOnlySet<string> ReadObjectColumns(IToolCommandResolver resolver, EnvironmentOptions options,
		string entitySchemaName) {
		try {
			RuntimeEntitySchemaResult schema = resolver.Resolve<IRuntimeEntitySchemaReader>(options)
				.GetByName(entitySchemaName);
			return schema?.Columns is { Count: > 0 } columns
				? columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal)
				: null;
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception) {
			return null;
		}
	}
}
