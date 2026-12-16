using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;

namespace Clio.Common;

#region Enum: SchemaNamePrefixReadFailure

/// <summary>
/// Category a failed <c>SchemaNamePrefix</c> read falls into.
/// </summary>
/// <remarks>
/// The read is exposed by two independent surfaces - <see cref="SchemaNamePrefixResolver"/>, which warns
/// and degrades, and the <c>get-schema-name-prefix</c> MCP tool, which returns a structured error. They
/// render different text but must agree on WHICH category an exception belongs to, cancellation
/// included; the classification therefore lives once, here.
/// </remarks>
internal enum SchemaNamePrefixReadFailure {

	/// <summary>Transport failure, including a timeout: the environment did not answer.</summary>
	Network,

	/// <summary>The environment answered and refused the credentials.</summary>
	Authentication,

	/// <summary>The caller cancelled the read; the operation must stop rather than degrade.</summary>
	Cancelled,

	/// <summary>Anything else, including an unregistered environment name.</summary>
	Other

}

#endregion

#region Class: SysSettingCodes

internal static class SysSettingCodes {

	internal const string SchemaNamePrefix = "SchemaNamePrefix";

	/// <summary>
	/// Whether <paramref name="code"/> follows the sys-setting code rule (a letter, then letters, digits or
	/// underscores), which is also what makes it safe to echo into an error or log line.
	/// </summary>
	internal static bool IsValid(string code) =>
		!string.IsNullOrWhiteSpace(code) && SysSettingsManager.SysSettingCodeRegex.IsMatch(code);

	internal static string ReadSchemaNamePrefix(ISysSettingsManager sysSettingsManager) {
		string value = sysSettingsManager.GetSysSettingValueByCode(SchemaNamePrefix);
		// Trimmed on both sides of the quote strip: a legacy shape that arrives as "\" Usr \"" would
		// otherwise keep its inner spaces and read as a prefix no generated identifier can use.
		return value?.Trim().Trim('"').Trim() ?? string.Empty;
	}

	/// <summary>
	/// Reads <c>SchemaNamePrefix</c> of <paramref name="environmentSettings"/> under a finite wall-clock budget.
	/// </summary>
	/// <param name="sysSettingsManagerFactory">Factory for a manager scoped to one environment.</param>
	/// <param name="environmentSettings">The environment to read from.</param>
	/// <param name="budget">How long to wait for the answer.</param>
	/// <param name="prefix">The value read, when the read finished within budget; otherwise empty.</param>
	/// <returns><see langword="false"/> when the budget expired first.</returns>
	/// <exception cref="Exception">Whatever the read threw, unwrapped: classify it with
	/// <see cref="ClassifyReadFailure"/>.</exception>
	/// <remarks>
	/// The budget is enforced by waiting, not by a cancellation token, on purpose: an expiry that
	/// surfaced as an <see cref="OperationCanceledException"/> would be indistinguishable from a caller
	/// cancelling the command, and callers must degrade for the first and stop for the second.
	/// <see cref="Task.WaitAny(Task[], TimeSpan)"/> rather than <see cref="Task.Wait(TimeSpan)"/> because
	/// Wait raises an <see cref="AggregateException"/> for a task that faulted inside the budget, which would
	/// hide the real exception type from the caller's catch filter; the awaiter rethrow below preserves it.
	/// A read that overruns is abandoned rather than aborted - a thread cannot be interrupted safely - and
	/// its eventual fault is observed so it cannot resurface as an unhandled exception.
	/// </remarks>
	internal static bool TryReadSchemaNamePrefixWithinBudget(
		Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory,
		EnvironmentSettings environmentSettings, TimeSpan budget, out string prefix) {
		// The factory itself is part of the read: it can build a connection for the environment.
		Task<string> readTask = Task.Run(() => ReadSchemaNamePrefix(sysSettingsManagerFactory(environmentSettings)));
		if (Task.WaitAny([readTask], budget) < 0) {
			_ = readTask.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
			prefix = string.Empty;
			return false;
		}
		prefix = readTask.GetAwaiter().GetResult();
		return true;
	}

	/// <summary>
	/// Describes a failed <c>SchemaNamePrefix</c> read by its category, never by the raw exception text: a
	/// sys-setting read surfaces the server's own response body, which can carry a login page, a redirect
	/// carrying a token or a connection string, and these messages reach MCP clients.
	/// </summary>
	internal static string DescribeReadFailure(SchemaNamePrefixReadFailure failure) =>
		failure switch {
			SchemaNamePrefixReadFailure.Network => "Network error reading the SchemaNamePrefix system setting",
			SchemaNamePrefixReadFailure.Authentication =>
				"Authentication error reading the SchemaNamePrefix system setting",
			_ => "Failed to read the SchemaNamePrefix system setting"
		};

	/// <summary>
	/// Classifies a failed <c>SchemaNamePrefix</c> read. Single owner of the taxonomy: every consumer
	/// renders its own message but none of them decides the category on its own.
	/// </summary>
	/// <param name="exception">Exception the read threw.</param>
	/// <returns>The category the failure belongs to.</returns>
	/// <remarks>
	/// The cancellation decision is made here once, and it is not the same for the two cancellation
	/// shapes. <see cref="TaskCanceledException"/> is what a transport timeout surfaces as - nothing on
	/// this path supplies a cancellation token, so a task that "cancels" itself did so because the
	/// environment stopped answering - and it is therefore a network failure a caller may degrade past.
	/// A bare <see cref="OperationCanceledException"/> is a genuine cooperative cancellation and must
	/// stop the operation instead.
	/// </remarks>
	internal static SchemaNamePrefixReadFailure ClassifyReadFailure(Exception exception) =>
		exception switch {
			TaskCanceledException => SchemaNamePrefixReadFailure.Network,
			OperationCanceledException => SchemaNamePrefixReadFailure.Cancelled,
			HttpRequestException or WebException or SocketException => SchemaNamePrefixReadFailure.Network,
			UnauthorizedAccessException or AuthenticationException =>
				SchemaNamePrefixReadFailure.Authentication,
			_ => SchemaNamePrefixReadFailure.Other
		};

}

#endregion
