using System.Linq;
using Clio.Command.SubAgentDesigner;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Keeps a get-sub-agent list within <see cref="McpResultSize.InlineReplyBudgetBytes"/>, measured as the agent receives
/// it: a larger reply is written to a file by Copilot CLI and read back in pieces, one model request per piece.
/// </summary>
/// <remarks>
/// Applied at the tool boundary: the CLI prints the whole list. A single Sub-agent read by code is never cut, since
/// modify-sub-agent replaces its prompt whole and needs it in full.
/// </remarks>
internal static class SubAgentReplyBudget {

	/// <summary>
	/// The list unchanged when it fits; otherwise its first Sub-agents, as many as fit, and a notice naming how many were
	/// left out and the filters that narrow the list.
	/// </summary>
	/// <param name="result">The reply as the reader built it.</param>
	/// <returns>The reply within the budget, or unchanged when it has no list.</returns>
	internal static SubAgentReadResult Fit(SubAgentReadResult result) {
		if (result?.SubAgents is not { Count: > 0 } all || Fits(result)) {
			return result;
		}
		SubAgentReadResult Cut(int count) => result with {
			SubAgents = all.Take(count).ToList(),
			Notices = [.. result.Notices ?? [], $"{all.Count - count} of the {all.Count} Sub-agents are not listed, to "
				+ $"keep this reply within {McpResultSize.InlineReplyBudgetBytes:N0} bytes. Call get-sub-agent again with "
				+ "search, package-name or status."]
		};
		// A shorter list is never larger, so the longest one that fits is found by halving.
		int low = 0;
		int high = all.Count - 1;
		while (low < high) {
			int middle = low + (high - low + 1) / 2;
			if (Fits(Cut(middle))) {
				low = middle;
			} else {
				high = middle - 1;
			}
		}
		return Cut(low);
	}

	private static bool Fits(SubAgentReadResult reply) =>
		McpResultSize.Of(reply) <= McpResultSize.InlineReplyBudgetBytes;
}
