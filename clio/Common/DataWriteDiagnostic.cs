using System;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Clio.Common;

/// <summary>Optional diagnostic context without an inferred HTTP status or offending field.</summary>
public sealed record DataWriteDiagnostic(
	[property: JsonPropertyName("operation")] string Operation,
	[property: JsonPropertyName("entity")] string Entity,
	[property: JsonPropertyName("item-index")] int? ItemIndex,
	[property: JsonPropertyName("write-attempted")] bool WriteAttempted,
	[property: JsonPropertyName("transport-outcome")] string TransportOutcome,
	[property: JsonPropertyName("side-effect")] string SideEffect,
	[property: JsonPropertyName("retry-advice")] string RetryAdvice,
	[property: JsonPropertyName("message")] string Message) {
	// The side effect and transport outcome a failed or unanswered write cannot rule out.
	private const string Unknown = "unknown";

	/// <summary>Builds bounded context from observed write boundaries, preserving uncertainty after submission.</summary>
	/// <param name="operation">Write verb such as insert, update or delete.</param>
	/// <param name="entity">Target entity name.</param>
	/// <param name="itemIndex">Index of the item in a batch, or null for a single write.</param>
	/// <param name="attempted">Whether the write request left clio.</param>
	/// <param name="responseReceived">Whether a response body arrived for the request.</param>
	/// <param name="acknowledged">Whether the server acknowledged the write.</param>
	/// <param name="message">Failure text, or null.</param>
	/// <remarks>
	/// When the server's answer proves the write was not applied, call <see cref="AsKnownNotApplied"/> on the result.
	/// </remarks>
	public static DataWriteDiagnostic Create(string operation, string entity, int? itemIndex, bool attempted,
		bool responseReceived, bool acknowledged, string message) {
		string transport = (attempted, responseReceived) switch {
			(false, _) => "not-attempted", (true, true) => "response-received", _ => Unknown
		};
		string effect = (attempted, acknowledged) switch {
			(false, _) => "not-attempted", (true, true) => "acknowledged", _ => Unknown
		};
		string advice = effect switch {
			"not-attempted" => "Correct the input or permissions before submitting.",
			"acknowledged" => "Verify important values by readback; do not repeat solely because later inspection fails.",
			_ => "A write may have applied despite failure. Read affected records before deciding whether to resubmit; no automatic retry was made."
		};
		// Legacy write errors may append an unrecognized response body. Keep that preview
		// out of the new diagnostic, which is bounded context rather than a payload dump.
		int preview = message?.IndexOf(" Response: ", StringComparison.Ordinal) ?? -1;
		if (preview >= 0) {
			message = message[..preview];
		}
		entity = entity?.Trim();
		string safeEntity = entity is not null && Regex.IsMatch(entity, "^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
			? entity : SensitiveErrorTextRedactor.RedactUntrustedOrNull(entity);
		return new(operation, safeEntity, itemIndex, attempted,
			transport, effect, advice, SensitiveErrorTextRedactor.RedactUntrustedOrNull(message));
	}

	/// <summary>
	/// Marks an attempted, answered, unacknowledged write as not applied, for example a request-body rejection
	/// that happens before the write. Reports side-effect <c>none</c> instead of <c>unknown</c>; every other
	/// boundary keeps its own outcome.
	/// </summary>
	public DataWriteDiagnostic AsKnownNotApplied() =>
		WriteAttempted && TransportOutcome == "response-received" && SideEffect == Unknown
			? this with {
				SideEffect = "none",
				RetryAdvice = "The server rejected the write before applying it. Correct the input and resubmit."
			}
			: this;

	/// <summary>Retry advice when the site refused the call's sole write without processing it.</summary>
	public const string RefusedWithoutProcessingAdvice =
		"The site refused the request without processing it, so nothing was applied. Fix what it refused - the "
		+ "request's method, size, URL length or media type - before resubmitting.";

	/// <summary>
	/// Marks an attempted, answered, unacknowledged write as not applied because the site refused it without
	/// processing it, and nothing the call sent before it could have written; see
	/// <see cref="SiteResponseCapture.RecordRefusalOfSoleWrite"/>. Every other boundary keeps its own outcome.
	/// </summary>
	public DataWriteDiagnostic AsRefusedWithoutProcessing() =>
		WriteAttempted && TransportOutcome == "response-received" && SideEffect == Unknown
			? this with { SideEffect = "none", RetryAdvice = RefusedWithoutProcessingAdvice }
			: this;

	/// <summary>
	/// The diagnostic that goes beside a <c>site-response</c> on a tool that has no data-write diagnostic of its
	/// own: the request was sent and answered, and the side effect is <c>none</c> only when the refusal proves
	/// it, otherwise <c>unknown</c>. Operation, entity and message are left empty: the tool's own result names
	/// what failed and why.
	/// </summary>
	/// <param name="itemIndex">The item's index in a batch result, or <see langword="null"/>.</param>
	/// <param name="nothingApplied">Whether the refusal proves the call (or the item) applied nothing.</param>
	/// <param name="nothingAppliedAdvice">The retry advice when it does, if the proof is not a refusal without
	/// processing; <see langword="null"/> for <see cref="RefusedWithoutProcessingAdvice"/>.</param>
	public static DataWriteDiagnostic ForSiteRefusal(int? itemIndex, bool nothingApplied,
		string nothingAppliedAdvice = null) {
		DataWriteDiagnostic answered = Create(null, null, itemIndex, true, true, false, null);
		if (!nothingApplied) {
			return answered with { RetryAdvice = SiteRefusalUnknownAdvice };
		}
		DataWriteDiagnostic notApplied = answered.AsRefusedWithoutProcessing();
		return nothingAppliedAdvice is null ? notApplied : notApplied with { RetryAdvice = nothingAppliedAdvice };
	}

	/// <summary>
	/// Retry advice when the site's application refused the call's sole write and said, after checking, that it left
	/// nothing behind; see <see cref="SiteResponseCapture.RecordRefusalThatLeftNothing"/>.
	/// </summary>
	public const string ApplicationLeftNothingAdvice =
		"The site refused the change and confirmed that it left nothing behind, so nothing was applied. Fix what its "
		+ "answer names before resubmitting.";

	/// <summary>
	/// Retry advice when the site's application refused the call's sole write before saving it with a question the
	/// user has to answer first, such as a process write's signal-throw or running-instances confirmation.
	/// </summary>
	public const string ConfirmationRequiredAdvice =
		"The site refused the request before writing anything, so nothing was applied. Put the question in its "
		+ "message to the user; send the request again with the confirmation argument only after their explicit "
		+ "yes, never on your own.";

	/// <summary>Retry advice when a site refusal does not prove that nothing was applied.</summary>
	public const string SiteRefusalUnknownAdvice =
		"The site's answer does not prove that nothing was applied: the call may have written before or despite "
		+ "it. Read back what the call changes before deciding whether to resubmit; no automatic retry was made.";
}
