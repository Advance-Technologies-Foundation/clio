using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.McpServer.Tools;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// Lints the C# body that <c>create-schema</c> / <c>update-schema</c> are about to save, with the rules of
/// <c>lint-page --schema</c>, and renders the findings as save warnings: the save never fails on them.
/// </summary>
public interface ICSharpSchemaSaveLint {

	/// <summary>Lints one schema against the target environment's <c>SchemaNamePrefix</c>.</summary>
	/// <param name="schemaName">The schema's name.</param>
	/// <param name="body">The C# body to save; null lints the name only (a schema created from the platform template).</param>
	/// <returns>One warning per finding, formatted like <c>update-page</c>'s lint warnings, and one more when the prefix
	/// rule could not run; null when there is nothing to report, so a response can omit its warnings field.</returns>
	IReadOnlyList<string> Lint(string schemaName, string body);
}

/// <inheritdoc />
public sealed class CSharpSchemaSaveLint : ICSharpSchemaSaveLint {

	/// <summary>Wall-clock budget of the <c>SchemaNamePrefix</c> read, in seconds.</summary>
	/// <remarks>The read only feeds a warning, so a stand that does not answer costs the save at most this long, and the
	/// prefix rule is skipped with a warning that says so.</remarks>
	internal const int DefaultReadBudgetSeconds = 15;

	private readonly EnvironmentSettings _environmentSettings;
	private readonly Func<EnvironmentSettings, ISysSettingsManager> _sysSettingsManagerFactory;
	private readonly TimeSpan _readBudget;
	private readonly Func<string, string, string, IReadOnlyList<PageBodyLintFinding>> _linter;

	/// <summary>Initializes the lint for the environment the save command resolved.</summary>
	/// <param name="environmentSettings">The environment the schema is saved to.</param>
	/// <param name="sysSettingsManagerFactory">Factory for a system-settings manager scoped to one environment.</param>
	public CSharpSchemaSaveLint(EnvironmentSettings environmentSettings,
		Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory)
		: this(environmentSettings, sysSettingsManagerFactory, TimeSpan.FromSeconds(DefaultReadBudgetSeconds)) { }

	/// <summary>Initializes the lint with an explicit read budget and linter, so a test can prove the timeout and the
	/// linter-failure branches quickly.</summary>
	internal CSharpSchemaSaveLint(EnvironmentSettings environmentSettings,
		Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory, TimeSpan readBudget,
		Func<string, string, string, IReadOnlyList<PageBodyLintFinding>> linter = null) {
		_environmentSettings = environmentSettings;
		_sysSettingsManagerFactory = sysSettingsManagerFactory
			?? throw new ArgumentNullException(nameof(sysSettingsManagerFactory));
		_readBudget = readBudget;
		_linter = linter ?? CSharpSchemaLinter.Lint;
	}

	/// <inheritdoc />
	public IReadOnlyList<string> Lint(string schemaName, string body) {
		(string prefix, string skipReason) = ReadPrefix();
		List<string> warnings;
		try {
			warnings = _linter(schemaName, body, prefix).Select(PageBodyAstLinter.FormatFinding).ToList();
		} catch (Exception exception) when (exception is not OperationCanceledException) {
			// The lint only feeds warnings: a regex timeout or a heuristic bug costs the lint, never the save.
			return [$"C# lint skipped: the linter failed ({exception.GetType().Name}), so the body was not checked."];
		}
		if (skipReason is not null) {
			warnings.Add($"{CSharpSchemaLinter.RuleSchemaPrefix} skipped: {skipReason}, so the schema and type names were "
				+ "not checked for the project prefix. Check them offline with "
				+ "`clio lint-page --schema <Schema>.cs --prefix <prefix>`.");
		}
		return warnings.Count > 0 ? warnings : null;
	}

	// The prefix, or null and why the prefix rule cannot run. A failed or slow read never fails the save: it only costs
	// the prefix rule. A genuine cancellation is not degraded: the save stops.
	private (string Prefix, string SkipReason) ReadPrefix() {
		if (_environmentSettings is null || string.IsNullOrWhiteSpace(_environmentSettings.Uri)) {
			return (null, "no environment was resolved to read SchemaNamePrefix from");
		}
		string prefix;
		try {
			if (!SysSettingCodes.TryReadSchemaNamePrefixWithinBudget(_sysSettingsManagerFactory, _environmentSettings,
					_readBudget, out prefix)) {
				return (null, $"reading the SchemaNamePrefix system setting timed out after {_readBudget.TotalSeconds:0.##} seconds");
			}
		} catch (Exception exception)
			when (SysSettingCodes.ClassifyReadFailure(exception) is var failure
				&& failure != SchemaNamePrefixReadFailure.Cancelled) {
			return (null, SysSettingCodes.DescribeReadFailure(failure));
		}
		if (string.IsNullOrEmpty(prefix)) {
			return (null, "the environment's SchemaNamePrefix system setting is empty");
		}
		return SchemaNamePrefixResolver.IsValidPrefix(prefix)
			? (prefix, null)
			: (null, "the environment's SchemaNamePrefix system setting is not a valid identifier prefix");
	}
}
