using System;
using System.Linq;
using System.Text.Json;

namespace Clio.Common;

/// <summary>
/// Interprets a Creatio service response envelope.
/// </summary>
internal static class DataServiceResponse {

	/// <summary>
	/// Same check for an answer whose HTTP status is known, recording the answer as the site's response when
	/// the check fails.
	/// </summary>
	/// <remarks>
	/// One rule is added to the body check: a status the client kept that is not 2xx is a failure even when the
	/// body would pass it - an empty body or an envelope without a <c>success</c> flag - because accepting it would
	/// report a write that may not have happened as done. With such a status and no service envelope (an empty
	/// body, an error page), the status decides the wording: only a refusal without processing
	/// (<see cref="SiteHttpResponse.IsRefusedWithoutProcessing"/>) says the write was not applied; a 5xx says it
	/// is not confirmed (a gateway can answer after the service applied it); any other 3xx or 4xx says the refusal
	/// does not prove it was not applied.
	/// </remarks>
	/// <param name="answer">The answer as <see cref="SiteCall"/> returned it.</param>
	/// <param name="operationName">The operation to name in the failure message.</param>
	/// <param name="soleWriteAttempts">
	/// The attempt count of the request when it is the sole write of the tools that run it, so its refusal is
	/// recorded through <see cref="SiteResponseCapture.RecordRefusalOfSoleWrite"/>; <see langword="null"/> for
	/// any other write.
	/// </param>
	/// <exception cref="InvalidOperationException">Thrown as by the body check, or for a non-2xx status.</exception>
	/// <exception cref="NoServiceVerdictException">Thrown when the answer does not say whether the service carried the
	/// request out; every other failure is a refusal.</exception>
	internal static void ThrowIfUnsuccessful(SiteHttpResponse answer, string operationName,
		int? soleWriteAttempts = null) {
		ArgumentNullException.ThrowIfNull(answer);
		try {
			if (answer.IsKnownFailureStatus && !IsServiceEnvelope(answer.Body)) {
				throw FailureStatusException(answer, operationName);
			}
			ThrowIfUnsuccessful(answer.Body, operationName);
			if (answer.IsKnownFailureStatus) {
				throw FailureStatusException(answer, operationName);
			}
		}
		catch (InvalidOperationException) {
			if (soleWriteAttempts is int attempts) {
				SiteResponseCapture.RecordRefusalOfSoleWrite(answer, attempts);
			}
			else {
				SiteResponseCapture.RecordRefusal(answer);
			}
			throw;
		}
	}

	/// <summary>
	/// Throws when the response envelope reports failure, naming <paramref name="operationName"/> and the
	/// server's message. An absent body is accepted, as is an envelope carrying no <c>success</c> flag at all.
	/// Everything that leaves the outcome undetermined is a failure: a non-empty body that is not JSON (an
	/// authentication redirect, an error page) proves nothing about the request, and a
	/// <c>success</c> flag that is present but not a true/false value means the envelope cannot be read.
	/// Accepting either would report a write that did not happen as done.
	/// </summary>
	/// <param name="response">The raw response body.</param>
	/// <param name="operationName">The operation to name in the failure message.</param>
	/// <exception cref="InvalidOperationException">
	/// Thrown when the envelope reports failure, when the body is not an envelope at all, or when its
	/// <c>success</c> flag cannot be read as a true/false value.
	/// </exception>
	/// <exception cref="NoServiceVerdictException">The last two of these: they carry no verdict of the service.</exception>
	internal static void ThrowIfUnsuccessful(string response, string operationName) {
		if (string.IsNullOrWhiteSpace(response)) {
			return;
		}

		JsonDocument document;
		try {
			document = JsonDocument.Parse(response);
		}
		catch (JsonException exception) {
			throw new NoServiceVerdictException(
				$"{operationName} failed: the environment answered with a body that is not a service response " +
				"(an authentication redirect or an error page), so whether the request reached the service is unknown.",
				exception);
		}

		using (document) {
			if (document.RootElement.ValueKind is not JsonValueKind.Object) {
				throw new NoServiceVerdictException(
					$"{operationName} failed: the environment answered with a bare JSON value rather than a service " +
					"response envelope, so whether the request reached the service is unknown.");
			}
			if (!document.RootElement.TryGetProperty("success", out JsonElement successElement)) {
				return;
			}
			if (successElement.ValueKind is JsonValueKind.True) {
				return;
			}
			if (successElement.ValueKind is not JsonValueKind.False) {
				throw new NoServiceVerdictException(
					$"{operationName} failed: the environment answered with a 'success' flag that is not a " +
					"true/false value, so whether the write reached the service cannot be determined.");
			}
			string errorMessage = "Unknown error";
			if (document.RootElement.TryGetProperty("errorInfo", out JsonElement errorInfo) &&
				errorInfo.ValueKind is JsonValueKind.Object &&
				errorInfo.TryGetProperty("message", out JsonElement messageElement)) {
				errorMessage = messageElement.GetString() ?? errorMessage;
			}
			else if (document.RootElement.TryGetProperty("responseStatus", out JsonElement responseStatus) &&
					 responseStatus.ValueKind is JsonValueKind.Object &&
					 responseStatus.TryGetProperty("Message", out JsonElement rsMessage)) {
				errorMessage = rsMessage.GetString() ?? errorMessage;
			}

			throw new InvalidOperationException(
				$"{operationName} failed: {errorMessage}{BuildProtectedObjectGuidance(errorMessage)}");
		}
	}

	/// <summary>
	/// Reads the warning a service puts in a successful envelope: <c>success</c> true with a non-empty
	/// <c>errorInfo.message</c>. The binding save answers this way when it accepts a row that another package also binds.
	/// </summary>
	/// <param name="response">The raw response body of a call that <see cref="ThrowIfUnsuccessful(string,string)"/>
	/// already accepted.</param>
	/// <returns>The warning text, or <see langword="null"/> when the envelope carries none or is not an envelope.</returns>
	internal static string? ReadSuccessWarning(string? response) {
		if (string.IsNullOrWhiteSpace(response)) {
			return null;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(response);
			JsonElement root = document.RootElement;
			if (root.ValueKind is not JsonValueKind.Object
				|| !root.TryGetProperty("success", out JsonElement success) || success.ValueKind is not JsonValueKind.True
				|| !root.TryGetProperty("errorInfo", out JsonElement errorInfo) || errorInfo.ValueKind is not JsonValueKind.Object
				|| !errorInfo.TryGetProperty("message", out JsonElement message) || message.ValueKind is not JsonValueKind.String) {
				return null;
			}
			string? text = message.GetString();
			return string.IsNullOrWhiteSpace(text) ? null : text;
		}
		catch (JsonException) {
			return null;
		}
	}

	/// <summary>
	/// Whether <paramref name="response"/> says if the request succeeded: a JSON object with a true/false
	/// <c>success</c>, in any letter case. An answer without one is not the service's verdict.
	/// </summary>
	/// <param name="response">The raw response body.</param>
	internal static bool StatesSuccess(string? response) {
		if (string.IsNullOrWhiteSpace(response)) {
			return false;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(response.TrimStart('\uFEFF'));
			return document.RootElement.ValueKind is JsonValueKind.Object
				&& document.RootElement.EnumerateObject().Any(property =>
					property.Name.Equals("success", StringComparison.OrdinalIgnoreCase)
					&& property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False);
		}
		catch (JsonException) {
			return false;
		}
	}

	private static string BuildProtectedObjectGuidance(string errorMessage) {
		if (errorMessage is null
			|| !errorMessage.Contains("does not have permissions for the", StringComparison.OrdinalIgnoreCase)) {
			return string.Empty;
		}

		return " This is an object-permission refusal, not a bad request: DB-first bindings apply rows through "
			+ "the DataService, which enforces object permissions, so a protected system object is refused "
			+ "regardless of the authenticated user's administrative rights. Bindings for ordinary schemas are "
			+ "unaffected. For record-level access rights use the set-record-rights tool (it goes through the "
			+ "native RightsService instead). For object operation rights (SysEntitySchemaOperationRight) use the "
			+ "set-object-rights tool, which goes through the native Object permissions service instead.";
	}

	private static InvalidOperationException FailureStatusException(SiteHttpResponse answer, string operationName) {
		string message = DescribeFailureStatus(answer, operationName);
		return answer.IsRefusedWithoutProcessing
			? new InvalidOperationException(message)
			: new NoServiceVerdictException(message);
	}

	private static string DescribeFailureStatus(SiteHttpResponse answer, string operationName) {
		if (answer.IsRefusedWithoutProcessing) {
			return $"{operationName} failed: the environment refused it without processing it (HTTP "
				+ $"{answer.StatusCode}), so it was not applied.";
		}
		return answer.StatusCode >= 500
			? $"{operationName} was not confirmed: the environment answered HTTP {answer.StatusCode} without a "
				+ "service verdict, so whether it was applied is unknown. Read the data before retrying."
			: $"{operationName} failed: the environment refused it with HTTP {answer.StatusCode} and no service "
				+ "verdict, which does not prove it was not applied. Read the data before retrying.";
	}

	// Whether the body is a JSON object, the shape every service envelope has. Anything else - no body, an error
	// page, plain text - carries no verdict of the service.
	private static bool IsServiceEnvelope(string body) {
		if (string.IsNullOrWhiteSpace(body)) {
			return false;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			return document.RootElement.ValueKind is JsonValueKind.Object;
		}
		catch (JsonException) {
			return false;
		}
	}
}
