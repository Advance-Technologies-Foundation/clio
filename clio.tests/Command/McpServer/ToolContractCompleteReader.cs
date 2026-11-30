using System.Collections.Generic;
using System.Linq;
using Clio.Command.McpServer.Tools;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Reads named contracts COMPLETE through the public get-tool-contract surface, for tests that assert on contract text.
/// </summary>
/// <remarks>
/// ENG-108230: a named lookup is fitted to the inline reply budget for every detail, so <c>detail=full</c> over several
/// tools - or of one contract larger than the budget - no longer returns every contract whole. Reading each tool alone
/// with <c>detail=full</c> and <c>part</c>, and joining the pages, is how an agent reads a contract complete, so the
/// tests read it the same way rather than through a private catalog accessor.
/// </remarks>
internal static class ToolContractCompleteReader {

	/// <summary>The complete contracts of <paramref name="toolNames"/>, in order, as one successful reply.</summary>
	internal static ToolContractGetResponse GetCompleteContracts(this ToolContractGetTool tool,
		IReadOnlyList<string> toolNames) =>
		new(true, [.. toolNames.Select(name => ReadComplete(tool, name))]);

	/// <summary>One contract complete: itself when it fits one reply, otherwise its pages joined.</summary>
	internal static ToolContractDefinition ReadComplete(this ToolContractGetTool tool, string toolName) {
		ToolContractDefinition first = tool.GetToolContracts(
			new ToolContractGetArgs([toolName], ToolContractShortForm.FullDetail, 1)).Tools!.Single();
		if (first.Part is null) {
			return first;
		}
		int parts = int.Parse(first.Part.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture);
		List<ToolContractDefinition> pages = [first];
		for (int part = 2; part <= parts; part++) {
			pages.Add(tool.GetToolContracts(
				new ToolContractGetArgs([toolName], ToolContractShortForm.FullDetail, part)).Tools!.Single());
		}
		return Join(pages);
	}

	/// <summary>Joins the pages of one contract: page 1's members, with every page's pieces in order.</summary>
	internal static ToolContractDefinition Join(IReadOnlyList<ToolContractDefinition> pages) {
		ToolContractDefinition head = pages[0];
		return head with {
			Description = string.Concat(pages.Select(page => page.Description)),
			InputSchema = head.InputSchema is null
				? null!
				: head.InputSchema with {
					Properties = [.. pages.SelectMany(page => page.InputSchema?.Properties ?? [])]
				},
			OutputContract = head.OutputContract is null
				? null!
				: head.OutputContract with {
					Fields = [.. pages.SelectMany(page => page.OutputContract?.Fields ?? [])]
				},
			Examples = [.. pages.SelectMany(page => page.Examples ?? [])],
			Part = null
		};
	}
}
