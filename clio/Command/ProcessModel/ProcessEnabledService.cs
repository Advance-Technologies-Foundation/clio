using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

	internal const int RequestTimeoutMs = 60_000;

	/// <inheritdoc />
	public ProcessEnabledResult SetEnabled(ProcessIdentity process, bool enabled) {
		VwProcessLib row = Find(process);
		if (row.Enabled == enabled) {
			return new ProcessEnabledResult(row.Name, row.UId, Changed: false);
		}
		string failure = Send(row.SysSchemaId, enabled);
		bool? actual = ReadState(row.UId, out string readFailure);
		if (failure is null && actual == enabled) {
			return new ProcessEnabledResult(row.Name, row.UId, Changed: true);
		}
		throw new ProcessEnabledException(
			Describe(row.Name, enabled, failure, actual, readFailure));
	}

	private VwProcessLib Find(ProcessIdentity process) {
		bool hasUId = !string.IsNullOrWhiteSpace(process.UId);
		VwProcessLib row;
		if (hasUId) {
			if (!Guid.TryParse(process.UId, out Guid uid) || uid == Guid.Empty) {
				throw new ProcessEnabledException("The process UId is not a valid GUID.");
			}
			row = ReadRow(uid);
		} else {
			string name = process.Code.Trim();
			row = Models().Where(item => item.Name == name).ToList()
				.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
		}
		if (row is null) {
			throw new ProcessEnabledException("The process library has no business process with "
				+ (hasUId ? $"UId {process.UId.Trim()}" : $"code '{process.Code.Trim()}'")
				+ ". Give the process code or schema UId, not the caption.");
		}
		// The endpoint takes the record Id of the schema. Without it the request would name no process.
		if (row.SysSchemaId == Guid.Empty) {
			throw new ProcessEnabledException($"The process library reports no schema Id for '{row.Name}', "
				+ "so nothing was sent.");
		}
		return row;
	}

	private VwProcessLib ReadRow(Guid uid) =>
		Models().Where(item => item.UId == uid).ToList().FirstOrDefault(item => item.UId == uid);

	// A new context for every read: a context keeps the models it has loaded, and the read-back needs the stored state.
	private IQueryable<VwProcessLib> Models() =>
		AppDataContextFactory.GetAppDataContext(dataProvider).Models<VwProcessLib>();

	private bool? ReadState(Guid uid, out string failure) {
		failure = null;
		try {
			return ReadRow(uid)?.Enabled;
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// The write is already sent: whatever the read threw, the caller must hear that the state is unknown.
			failure = Detail(exception.Message);
			return null;
		}
	}

	/// <summary>Sends the request.</summary>
	/// <returns><see langword="null"/> when the platform confirmed it, otherwise what went wrong.</returns>
	private string Send(Guid sysSchemaId, bool enabled) {
		string url = serviceUrlBuilder.Build(enabled
			? ServiceUrlBuilder.KnownRoute.EnableProcess
			: ServiceUrlBuilder.KnownRoute.DisableProcess) + $"?sysSchemaId={sysSchemaId:D}";
		string response;
		try {
			response = applicationClient.ExecuteNonReplayablePostRequest(url, string.Empty, RequestTimeoutMs);
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// The request may have reached the platform, so the caller still reads the state back.
			return "The request failed: " + Detail(exception.Message);
		}
		return ReadFailure(response);
	}

	private static string ReadFailure(string response) {
		try {
			using JsonDocument document = JsonDocument.Parse(response ?? string.Empty);
			JsonElement root = document.RootElement;
			if (root.ValueKind == JsonValueKind.Object
				&& root.TryGetProperty("success", out JsonElement success)) {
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
		} catch (JsonException) {
			// Reported below with every other answer that is not the service's envelope.
		}
		return "The platform sent an answer that is not a result of this operation.";
	}

	private static string Describe(string name, bool requested, string failure, bool? actual, string readFailure) {
		List<string> parts = [$"Process '{name}' was not confirmed as {Word(requested)}."];
		if (failure is not null) {
			parts.Add(failure);
		}
		if (actual is null) {
			parts.Add("Its state could not be read back"
				+ (readFailure is null ? "" : $" ({readFailure})")
				+ ", so it is unknown. Read it with describe-business-process before you try again.");
		} else if (actual != requested) {
			parts.Add($"The environment reports it as {Word(actual.Value)}.");
		} else {
			// The platform stores the state first and updates the timer jobs after it.
			parts.Add($"The environment reports it as {Word(actual.Value)}, but its start timers may not have been "
				+ "updated. Another call with the same value changes nothing: check the timers with "
				+ "describe-business-process, and set the opposite value and then this one to repeat the operation.");
		}
		return string.Join(" ", parts);
	}

	private static string Word(bool enabled) => enabled ? "enabled" : "disabled";

	private static string Detail(string message) =>
		UntrustedText.Fenced(message) ?? "no detail was reported.";
}
