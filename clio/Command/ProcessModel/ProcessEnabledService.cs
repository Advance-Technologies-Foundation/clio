using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ATF.Repository;
using ATF.Repository.Providers;
using Clio.Common;
using Clio.CreatioModel;

namespace Clio.Command.ProcessModel;

/// <summary>Enables or disables a business process with the operation of the Process Library.</summary>
public interface IProcessEnabledService {

	/// <summary>
	/// Switches the version family of a process on or off and reads the state back. Sends nothing when the process is
	/// already in the requested state.
	/// </summary>
	/// <param name="process">The process code (schema name) or schema UId of any version of the family.</param>
	/// <param name="enabled">The requested state.</param>
	/// <returns>The process and whether it was changed; the state after the call is the requested one.</returns>
	/// <exception cref="ProcessEnabledException">
	/// The process was not found, the platform refused, or the environment does not confirm the requested state.
	/// </exception>
	ProcessEnabledResult SetEnabled(ProcessIdentity process, bool enabled);
}

/// <summary>A process that is in the requested state.</summary>
/// <param name="Name">The process code of the version the caller named.</param>
/// <param name="UId">The schema UId of that version.</param>
/// <param name="Changed">Whether this call changed the state; <see langword="false"/> when nothing was sent.</param>
public sealed record ProcessEnabledResult(string Name, Guid UId, bool Changed);

/// <summary>The requested state was not reached or could not be confirmed.</summary>
/// <param name="message">What happened, ready for the caller.</param>
public sealed class ProcessEnabledException(string message) : Exception(message);

/// <inheritdoc cref="IProcessEnabledService"/>
public sealed class ProcessEnabledService(
	IDataProvider dataProvider,
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder) : IProcessEnabledService {

	/// <summary>
	/// The longest wait for the write. With a read before it and a read after it the call stays under 60 seconds:
	/// Claude Code desktop gives up then, and the caller would never hear that the state is unknown.
	/// </summary>
	internal static readonly TimeSpan DefaultWriteBudget = TimeSpan.FromSeconds(30);

	/// <summary>How long one read of the process library may take; the data provider has no timeout to set.</summary>
	internal TimeSpan ReadBudget { get; init; } = ProcessVersionLibReader.DefaultReadBudget;

	/// <summary>
	/// How long the write may take on the clock. The request timeout alone does not cover a sign-in before the request.
	/// </summary>
	internal TimeSpan WriteBudget { get; init; } = DefaultWriteBudget;

	/// <inheritdoc />
	public ProcessEnabledResult SetEnabled(ProcessIdentity process, bool enabled) {
		VwProcessLib row = Find(process);
		if (row.Enabled == enabled) {
			return new ProcessEnabledResult(row.Name, row.UId, Changed: false);
		}
		string failure = Send(row.SysSchemaId, enabled, out bool answered);
		bool? actual = ReadState(row.UId, out string readFailure);
		if (failure is null && actual == enabled) {
			return new ProcessEnabledResult(row.Name, row.UId, Changed: true);
		}
		throw new ProcessEnabledException(
			Describe(row.Name, enabled, failure, answered, actual, readFailure));
	}

	private VwProcessLib Find(ProcessIdentity process) {
		bool hasUId = !string.IsNullOrWhiteSpace(process.UId);
		VwProcessLib row;
		if (hasUId) {
			if (!Guid.TryParse(process.UId, out Guid uid) || uid == Guid.Empty) {
				throw new ProcessEnabledException("The process UId is not a valid GUID.");
			}
			row = Read(() => ReadRow(uid), Expired);
		} else {
			string name = process.Code.Trim();
			row = Read(() => Models().Where(item => item.Name == name).ToList()
				.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)), Expired);
		}
		if (row is null) {
			throw new ProcessEnabledException("The process library has no business process with "
				+ (hasUId ? $"UId {process.UId.Trim()}" : $"code '{process.Code.Trim()}'")
				+ ", or this user cannot read it. Give the process code or schema UId, not the caption.");
		}
		// The endpoint takes the record Id of the schema. Without it the request would name no process.
		if (row.SysSchemaId == Guid.Empty) {
			throw new ProcessEnabledException($"The process library reports no schema Id for {Label(row.Name)}, "
				+ "so nothing was sent.");
		}
		return row;
	}

	private T Read<T>(Func<T> read, Func<T> onExpiry) => ProcessLibRead.WithinBudget(ReadBudget, read, onExpiry);

	private VwProcessLib Expired() => throw new ProcessEnabledException(
		$"The process library did not answer within {ReadBudget.TotalSeconds:0} seconds, so nothing was sent.");

	private VwProcessLib ReadRow(Guid uid) =>
		Models().Where(item => item.UId == uid).ToList().FirstOrDefault(item => item.UId == uid);

	// A new context for every read: a context keeps the models it has loaded, and the read-back needs the stored state.
	private IQueryable<VwProcessLib> Models() =>
		AppDataContextFactory.GetAppDataContext(dataProvider).Models<VwProcessLib>();

	private bool? ReadState(Guid uid, out string failure) {
		string expiry = null;
		failure = null;
		try {
			bool? state = Read(() => ReadRow(uid)?.Enabled, () => {
				expiry = $"no answer within {ReadBudget.TotalSeconds:0} seconds";
				return null;
			});
			failure = expiry;
			return state;
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// The write is already sent: whatever the read threw, the caller must hear that the state is unknown.
			failure = Detail(exception.Message);
			return null;
		}
	}

	/// <summary>Sends the request.</summary>
	/// <param name="sysSchemaId">The record Id of the schema.</param>
	/// <param name="enabled">The requested state.</param>
	/// <param name="answered">Whether the operation answered; without an answer it may still be running.</param>
	/// <returns><see langword="null"/> when the platform confirmed it, otherwise what went wrong.</returns>
	private string Send(Guid sysSchemaId, bool enabled, out bool answered) {
		answered = false;
		string url = serviceUrlBuilder.Build(enabled
			? ServiceUrlBuilder.KnownRoute.EnableProcess
			: ServiceUrlBuilder.KnownRoute.DisableProcess) + $"?sysSchemaId={sysSchemaId:D}";
		string response;
		bool expired = false;
		try {
			response = ProcessLibRead.WithinBudget(WriteBudget,
				() => applicationClient.ExecuteNonReplayablePostRequest(url, string.Empty,
					(int)WriteBudget.TotalMilliseconds),
				() => {
					expired = true;
					return null;
				});
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// The request may have reached the platform, so the caller still reads the state back.
			return "The request failed: " + Detail(exception.Message);
		}
		return expired
			? $"The request got no answer within {WriteBudget.TotalSeconds:0} seconds."
			: ReadFailure(response, out answered);
	}

	private static string ReadFailure(string response, out bool answered) {
		answered = false;
		try {
			using JsonDocument document = JsonDocument.Parse(response ?? string.Empty);
			JsonElement root = document.RootElement;
			if (root.ValueKind == JsonValueKind.Object
				&& root.TryGetProperty("success", out JsonElement success)) {
				answered = true;
				if (success.ValueKind == JsonValueKind.True) {
					return null;
				}
				string message = root.TryGetProperty("errorInfo", out JsonElement error)
					&& error.ValueKind == JsonValueKind.Object
					&& error.TryGetProperty("message", out JsonElement text)
					&& text.ValueKind == JsonValueKind.String
						? text.GetString()
						: null;
				return "The platform refused the request: " + Detail(message);
			}
		} catch (Exception exception) when (exception is JsonException or InvalidOperationException) {
			// InvalidOperationException: a string JSON accepts and UTF-16 does not, such as a lone surrogate.
			// Reported below with every other answer that is not the service's envelope.
		}
		return "The platform sent an answer that is not a result of this operation.";
	}

	private static string Describe(string name, bool requested, string failure, bool answered, bool? actual,
			string readFailure) {
		List<string> parts = [$"Process {Label(name)} was not confirmed as {Word(requested)}."];
		if (failure is not null) {
			parts.Add(failure);
			if (!answered) {
				// In every state below: a repeat sent now could overlap the first request.
				parts.Add("The request may still complete, so wait before you check or repeat it.");
			}
		}
		if (actual is null) {
			parts.Add("Its state could not be read back"
				+ (readFailure is null ? "" : $" ({readFailure})")
				+ ", so it is unknown. " + WhereToCheck + " before you try again.");
		} else if (actual != requested) {
			parts.Add($"The environment reports it as {Word(actual.Value)}."
				+ (answered ? "" : " " + WhereToCheck + " before you try again."));
		} else if (requested) {
			// The platform stores the state first and updates the timer jobs after it.
			parts.Add("The environment reports it as enabled, but its start timers may not have been "
				+ "updated. Another call with the same value changes nothing. "
				+ WhereToCheck + ". To repeat the operation, set the opposite value and then this one, each only "
				+ "after the user's yes: manual starts, signals and timers do not start it in between.");
		} else {
			// The platform checks the state when a timer fires, so a timer job that was left behind starts nothing.
			parts.Add("The environment reports it as disabled. A timer that is still in the schedule does not start it, "
				+ "so do not repeat the operation.");
		}
		return string.Join(" ", parts);
	}

	private const string WhereToCheck =
		"Check it with the MCP tool describe-business-process, or in the Process Library";

	private static string Word(bool enabled) => enabled ? "enabled" : "disabled";

	/// <summary>Quotes a process code; stored text that is not a code is fenced, because an agent reads it.</summary>
	internal static string Label(string name) =>
		name is not null && Regex.IsMatch(name, @"\A\w{1,250}\z", RegexOptions.None, TimeSpan.FromSeconds(1))
			? $"'{name}'"
			: UntrustedText.Fenced(name) ?? "without a name";

	private static string Detail(string message) =>
		UntrustedText.Fenced(message) ?? "no detail was reported.";
}
