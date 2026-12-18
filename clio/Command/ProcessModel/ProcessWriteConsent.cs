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
