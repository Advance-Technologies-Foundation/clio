namespace Clio.Common;

/// <summary>
/// A failure raised for an answer that did come back, which says whether that answer settles the outcome of the
/// request.
/// </summary>
/// <remarks>
/// The HTTP client returns the body for any status, so a gateway's page arrives as an answer although the service may
/// have received the request and carried it out. A caller that reports the outcome of a write reads it through
/// <see cref="ObjectRights.ObjectRightsSupport.LeavesOutcomeUnknown"/>.
/// </remarks>
internal interface IServiceVerdictFailure {

	/// <summary>Whether the request may have been carried out although the call failed: the answer carries no verdict
	/// of the service. <see langword="false"/> for a refusal.</summary>
	bool LeavesOutcomeUnknown { get; }
}
