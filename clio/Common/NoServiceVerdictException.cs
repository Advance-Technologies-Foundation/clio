using System;

namespace Clio.Common;

/// <summary>
/// Raised when the answer to a request carries no verdict of the Creatio service: a gateway's error page, an empty
/// error, a body that is no service envelope, or an envelope whose <c>success</c> cannot be read. Such an answer does
/// not say whether a write was carried out, so a caller that reports the outcome must say it is unknown.
/// </summary>
/// <remarks>
/// Derives from <see cref="InvalidOperationException"/>, so callers that only need to know the call failed stay as they
/// are. A refusal of the service (<c>success</c> false), and a request refused without processing
/// (<see cref="SiteHttpResponse.IsRefusedWithoutProcessing"/>), are verdicts and never raise this type.
/// </remarks>
internal sealed class NoServiceVerdictException : InvalidOperationException, IServiceVerdictFailure {

	/// <inheritdoc />
	public bool LeavesOutcomeUnknown => true;

	/// <summary>Initializes the exception with the message for the caller.</summary>
	/// <param name="message">What was asked and what came back.</param>
	/// <param name="innerException">The parser failure, when the body was not JSON.</param>
	internal NoServiceVerdictException(string message, Exception? innerException = null)
		: base(message, innerException) {
	}
}
