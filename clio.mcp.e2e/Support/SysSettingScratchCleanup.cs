using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Mcp.E2E.Support.Configuration;

namespace Clio.Mcp.E2E.Support;

/// <summary>
/// Deletes the system settings an E2E test created, with clio's own two-call delete: a preview, then the confirmed
/// call with the preview's plan checksum.
/// </summary>
/// <remarks>
/// Only a code that starts with <see cref="ScratchCodePrefix"/> is deleted: the suite never sends a confirmed delete
/// for a product setting, so a mistyped code in a teardown cannot remove one. A setting that is already gone counts as
/// cleaned. The call never throws; it returns what went wrong, so a teardown cannot hide the test's own verdict. It runs
/// on its own bounded token, because the test's token may already be cancelled - that is the run whose leftovers still
/// have to go.
/// </remarks>
internal static class SysSettingScratchCleanup {

	/// <summary>The prefix of every system setting code an E2E test creates.</summary>
	internal const string ScratchCodePrefix = "UsrMcpE2E";

	private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

	/// <summary>Deletes the scratch setting <paramref name="code"/> when it exists.</summary>
	/// <param name="settings">The E2E settings that name the clio build to run.</param>
	/// <param name="environmentName">The sandbox environment.</param>
	/// <param name="code">The code the test created.</param>
	/// <returns><see langword="null"/> when the setting is gone, otherwise what to clean up by hand.</returns>
	internal static async Task<string?> DeleteAsync(McpE2ESettings settings, string environmentName, string code) {
		if (!code.StartsWith(ScratchCodePrefix, StringComparison.Ordinal)) {
			return $"Refused to delete '{code}': only codes that start with {ScratchCodePrefix} are E2E scratch settings.";
		}
		using CancellationTokenSource budget = new(Timeout);
		try {
			(string? status, string? checksum, string output) = await RunAsync(settings, budget.Token,
				["delete-sys-setting", "-e", environmentName, "--code", code, "--preview"]);
			if (status == SysSettingDeleteStatuses.NotFound) {
				return null;
			}
			if (status != SysSettingDeleteStatuses.NeedsUserConfirmation || checksum is null) {
				return $"Scratch sys-setting '{code}' is left on '{environmentName}': its delete preview answered "
					+ $"'{status ?? "no JSON"}'. {output}";
			}
			(status, _, output) = await RunAsync(settings, budget.Token,
				["delete-sys-setting", "-e", environmentName, "--code", code, "--confirm", "--plan-checksum", checksum]);
			return status == SysSettingDeleteStatuses.Deleted
				? null
				: $"Scratch sys-setting '{code}' may be left on '{environmentName}': its delete answered "
					+ $"'{status ?? "no JSON"}'. {output}";
		} catch (OperationCanceledException) {
			return $"Deleting scratch sys-setting '{code}' did not finish within {Timeout.TotalSeconds:0}s; "
				+ "it may be left on the stand.";
		}
	}

	private static async Task<(string? Status, string? Checksum, string Output)> RunAsync(McpE2ESettings settings,
		CancellationToken cancellationToken, string[] arguments) {
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(settings, arguments,
			cancellationToken: cancellationToken);
		try {
			using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
			JsonElement root = document.RootElement;
			return (root.TryGetProperty("status", out JsonElement status) ? status.GetString() : null,
				root.TryGetProperty("plan-checksum", out JsonElement checksum) ? checksum.GetString() : null,
				result.StandardOutput);
		} catch (JsonException) {
			return (null, null, result.StandardOutput + result.StandardError);
		}
	}
}
