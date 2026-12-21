using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clio.Command.ProcessModel;

/// <summary>
/// The user-consent members of the CrtProcessBuilder write requests, and the <c>errorCode</c> a write answers with
/// when it refuses for want of one.
/// </summary>
/// <remarks>
/// <para>A write that throws a signal reaches every run and every signal start on the environment that waits for
/// that name, and an in-place edit that removes a wait strands every run already stopped at it. The server refuses
/// both until the request says the user agreed, and names the refusal with an <c>errorCode</c> so a caller can tell
/// a question for the user from a fault to fix.</para>
/// <para>From CrtProcessBuilder 1.6.6.136 the server refuses a key its contract does not declare, and the members exist
/// from 1.6.6.279. The <see cref="Clio.Common.RequiresPackageAttribute"/> floor of the three write tools keeps them off
/// an older package of the main line, but the two package lines stamp crossing numbers, so a package of the other line
/// numbered above the floor can still lack both. Sending a member only when it is <see langword="true"/> (an absent
/// member is <c>false</c> to the server) is what keeps every unconfirmed write working there; sending <c>false</c>
/// always would break every write on such a package. A <c>true</c> reaches it only with the user's yes, and is then
/// refused as an undeclared key. A member of the same name written
/// into a descriptor by the caller never gets this far: <see cref="ProcessBlockKeyCheck"/> refuses it as a key the
/// descriptor does not have, so the consent travels only through its own argument.</para>
/// </remarks>
public static class ProcessWriteConsent {

	/// <summary>The request member that says the user agreed to the signals the write throws.</summary>
	public const string SignalThrowMember = "confirmSignalThrow";

	/// <summary>The request member that says the user agreed to remove a wait while runs are running.</summary>
	public const string RunningInstancesMember = "confirmRunningInstances";

	/// <summary>The errorCode of a write refused until the user agrees to the signals it throws.</summary>
	public const string SignalThrowRequired = "signal-throw-confirmation-required";

	/// <summary>The errorCode of an edit refused until the user agrees to strand the runs at a removed wait.</summary>
	public const string RunningInstancesRequired = "running-instances-confirmation-required";

	// The errorCodes CrtProcessBuilder answers only from a check that runs before anything is written (its owner's
	// list, 1.6.6.287), so the write it names wrote nothing. The process writes set only the two confirmation codes;
	// the rest belong to the package's other write families and are listed so a code that moves into a process
	// handler keeps its meaning. Left out on purpose: internal-error (pre-write only because every write path catches
	// its own exceptions, which nothing enforces), write-failed (can follow a link row inserted and removed),
	// settings-conflict, case-exists, filter-required, filter-overlap and unfiltered-case-exists (also raised after
	// the save - the outcome tells, not the code) and version-number-taken (always after the write).
	// Ordinal: the codes are wire constants.
	private static readonly HashSet<string> RefusedBeforeWriteCodes = new(StringComparer.Ordinal) {
		SignalThrowRequired, RunningInstancesRequired,
		"rights-missing", "unknown-keys", "invalid-request", "steps-not-supported", "package-not-found",
		"package-read-only", "package-name-required", "entity-not-found", "entity-not-supported", "column-not-found",
		"column-not-published", "column-not-lookup", "lookup-empty", "lookup-too-small", "lookup-too-large",
		"stage-value-unknown", "stage-value-ambiguous", "stage-list-duplicate", "stage-group-invalid",
		"order-column-invalid", "name-invalid", "name-taken", "dependencies-missing", "platform-validation-failed",
		"case-not-found", "case-ambiguous", "version-not-found", "not-in-version", "settings-not-found", "stage-in-use",
		"stage-is-condition-target", "step-type-not-supported", "step-invalid", "step-after-invalid", "step-in-use",
		"step-read-by-formula", "step-condition-invalid", "step-condition-target-unknown",
		"step-condition-not-supported", "step-value-source-unsupported", "step-acts-on-all-records",
		"filter-column-invalid", "filter-value-unknown", "filter-value-ambiguous",
		"stage-records-confirmation-required", "value-rename-confirmation-required",
		"package-position-confirmation-required", "deactivation-confirmation-required"
	};

	/// <summary>
	/// Whether a create descriptor adds a signal throw - an element of type <c>signalThrow</c> - which the server
	/// writes only after the user's confirmation. A descriptor that is not a JSON object answers false: the build
	/// refuses it on its own.
	/// </summary>
	/// <param name="descriptorJson">The create descriptor as the caller sent it.</param>
	public static bool AddsSignalThrow(string? descriptorJson) {
		if (string.IsNullOrWhiteSpace(descriptorJson)) {
			return false;
		}
		try {
			return JsonNode.Parse(descriptorJson) is JsonObject { } descriptor
				&& descriptor["elements"] is JsonArray elements
				&& elements.OfType<JsonObject>().Any(element =>
					(element["type"] as JsonValue)?.TryGetValue(out string type) == true
					&& string.Equals(type?.Trim(), "signalThrow", StringComparison.OrdinalIgnoreCase));
		} catch (Exception exception) when (exception is JsonException or ArgumentException
			or InvalidOperationException) {
			return false;
		}
	}

	/// <summary>
	/// Whether a failed write answer is a refusal the server makes before it saves anything: it carries one of the
	/// errorCodes the server answers only from a pre-save check, and it names no saved schema. A failure that names
	/// the schema came after the save, whatever its code.
	/// </summary>
	/// <param name="errorCode">The server's errorCode; null or blank when the answer carries none.</param>
	/// <param name="savedSchemaUId">The schema UId the failed answer names; null or blank when it names none.</param>
	/// <returns><see langword="true"/> when the answer proves the server wrote nothing for this request.</returns>
	public static bool IsRefusedBeforeWrite(string? errorCode, string? savedSchemaUId) =>
		!string.IsNullOrWhiteSpace(errorCode) && RefusedBeforeWriteCodes.Contains(errorCode)
		&& string.IsNullOrWhiteSpace(savedSchemaUId);

	/// <summary>Sets <paramref name="member"/> on the request when the user agreed; sends nothing otherwise.</summary>
	/// <param name="request">The request object sent under the <c>request</c> wrapper.</param>
	/// <param name="member">The consent member's wire name.</param>
	/// <param name="confirmed">Whether the caller passed the consent argument.</param>
	public static void Apply(JsonObject request, string member, bool confirmed) {
		if (confirmed) {
			request[member] = true;
		}
	}

	/// <summary>Appends the server's errorCode to its refusal sentence, when it sent one.</summary>
	/// <param name="message">The server's errorMessage.</param>
	/// <param name="errorCode">The server's errorCode; null or blank when the answer carries none.</param>
	/// <returns>The message, followed by <c>(errorCode: ...)</c> when there is a code.</returns>
	public static string WithErrorCode(string message, string? errorCode) =>
		string.IsNullOrWhiteSpace(errorCode) ? message : $"{message} (errorCode: {errorCode})";
}
