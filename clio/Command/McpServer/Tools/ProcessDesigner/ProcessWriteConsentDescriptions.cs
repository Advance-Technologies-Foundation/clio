namespace Clio.Command.McpServer.Tools.ProcessDesigner;

/// <summary>
/// The descriptions of the consent arguments the process write tools share, so the three tools say one thing.
/// </summary>
/// <remarks>
/// One short sentence each, on purpose: the seven process-designer contracts answer one inline reply under the
/// 19000-byte spill line with a few bytes to spare, and a field description is kept there whole. The refusal the
/// server answers with names the argument and says what the user has to agree to.
/// </remarks>
internal static class ProcessWriteConsentDescriptions {

	/// <summary>The description of <c>confirm-signal-throw</c>.</summary>
	internal const string SignalThrowDescription = "true only after the user's yes.";

	/// <summary>The description of <c>confirm-running-instances</c>.</summary>
	internal const string RunningInstancesDescription = SignalThrowDescription;
}
