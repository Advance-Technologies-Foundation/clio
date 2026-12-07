using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
	/// rule could not run; empty when there is nothing to report. Never null.</returns>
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

	/// <summary>Initializes the lint for the environment the save command resolved.</summary>
	/// <param name="environmentSettings">The environment the schema is saved to.</param>
	/// <param name="sysSettingsManagerFactory">Factory for a system-settings manager scoped to one environment.</param>
	public CSharpSchemaSaveLint(EnvironmentSettings environmentSettings,
		Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory)
		: this(environmentSettings, sysSettingsManagerFactory, TimeSpan.FromSeconds(DefaultReadBudgetSeconds)) { }

	/// <summary>Initializes the lint with an explicit read budget, so a test can prove the timeout branch quickly.</summary>
	internal CSharpSchemaSaveLint(EnvironmentSettings environmentSettings,
		Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory, TimeSpan readBudget) {
		_environmentSettings = environmentSettings;
		_sysSettingsManagerFactory = sysSettingsManagerFactory
			?? throw new ArgumentNullException(nameof(sysSettingsManagerFactory));
		_readBudget = readBudget;
	}

	/// <inheritdoc />
	public IReadOnlyList<string> Lint(string schemaName, string body) {
		(string prefix, string skipReason) = ReadPrefix();
		List<string> warnings = CSharpSchemaLinter.Lint(schemaName, body, prefix)
			.Select(PageBodyAstLinter.FormatFinding)
			.ToList();
		if (skipReason is not null) {
			warnings.Add($"{CSharpSchemaLinter.RuleSchemaPrefix} skipped: {skipReason}, so the schema and type names were "
				+ "not checked for the project prefix. Check them offline with "
				+ "`clio lint-page --schema <Schema>.cs --prefix <prefix>`.");
		}
		return warnings;
	}

	// The prefix, or null and why the prefix rule cannot run. A failed or slow read never fails the save: it only costs
	// the prefix rule. A genuine cancellation is not degraded: the save stops.
	private (string Prefix, string SkipReason) ReadPrefix() {
		if (_environmentSettings is null || string.IsNullOrWhiteSpace(_environmentSettings.Uri)) {
			return (null, "no environment was resolved to read SchemaNamePrefix from");
		}
		string prefix;
		try {
			Task<string> read = Task.Run(() =>
				SysSettingCodes.ReadSchemaNamePrefix(_sysSettingsManagerFactory(_environmentSettings)));
			if (Task.WaitAny([read], _readBudget) < 0) {
				_ = read.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
				return (null, $"reading the SchemaNamePrefix system setting timed out after {_readBudget.TotalSeconds:0.##} seconds");
			}
			prefix = read.GetAwaiter().GetResult();
		} catch (Exception exception)
			when (SysSettingCodes.ClassifyReadFailure(exception) != SchemaNamePrefixReadFailure.Cancelled) {
			// By category, never the raw text: a sys-setting read can surface a login page or a token in its message.
			return (null, SysSettingCodes.ClassifyReadFailure(exception) switch {
				SchemaNamePrefixReadFailure.Network => "a network error stopped the SchemaNamePrefix system setting read",
				SchemaNamePrefixReadFailure.Authentication => "an authentication error stopped the SchemaNamePrefix system setting read",
				_ => "the SchemaNamePrefix system setting could not be read"
			});
		}
		return string.IsNullOrWhiteSpace(prefix)
			? (null, "the environment's SchemaNamePrefix system setting is empty")
			: (prefix, null);
	}
}
