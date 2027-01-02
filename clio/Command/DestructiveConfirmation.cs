using System.Collections.Generic;
using Clio.Common;

namespace Clio.Command;

/// <summary>How the gate of a destructive command ended.</summary>
internal enum ConfirmDecision {
	Approved,
	Cancelled,
	Refused
}

/// <summary>What the gate of a destructive command shows and says.</summary>
/// <param name="CommandName">The command, for the refusal.</param>
/// <param name="Action">What the command is about to do, for the prompt: <c>change object permissions</c>.</param>
/// <param name="Summary">The one-line summary of the change.</param>
/// <param name="Facts">The facts the operator approves.</param>
/// <param name="Cancelled">What is written when the user answers no.</param>
/// <param name="HasPreview">The command has a <c>--preview</c> dry run, which the refusal then suggests.</param>
internal sealed record ConfirmRequest(string CommandName, string Action, string Summary, IEnumerable<string> Facts,
	string Cancelled, bool HasPreview = true);

/// <summary>The confirmation gate the destructive commands share.</summary>
internal static class DestructiveConfirmation {

	/// <summary>
	/// The destructive gate: <c>--confirm</c> applies without a prompt; without it an interactive run asks y/n, and a
	/// non-interactive run refuses (rather than silently applying). On MCP the host approval is the gate and the tool
	/// passes <c>--confirm</c>.
	/// </summary>
	/// <param name="confirm">The caller passed <c>--confirm</c>.</param>
	/// <param name="console">The console to prompt on.</param>
	/// <param name="logger">Where the summary, the facts and the refusal are written.</param>
	/// <param name="request">What the gate shows and says.</param>
	/// <returns>Whether to apply, the user cancelled, or the run was refused.</returns>
	internal static ConfirmDecision Confirm(bool confirm, IInteractiveConsole console, ILogger logger,
		ConfirmRequest request) {
		if (confirm) {
			return ConfirmDecision.Approved;
		}
		if (!console.IsInteractive) {
			logger.WriteError($"Error: {request.CommandName} is destructive and needs confirmation. Re-run with --confirm "
				+ $"to apply the change{(request.HasPreview ? " (or --preview to see it first)" : "")}: {request.Summary}");
			return ConfirmDecision.Refused;
		}
		logger.WriteWarning($"About to {request.Action}: {request.Summary}");
		foreach (string fact in request.Facts) {
			logger.WriteWarning($"  {fact}");
		}
		if (!console.Prompt("Apply this change?")) {
			logger.WriteInfo(request.Cancelled);
			return ConfirmDecision.Cancelled;
		}
		return ConfirmDecision.Approved;
	}
}
