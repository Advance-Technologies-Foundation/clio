using System.Globalization;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// Reads named tool contracts COMPLETE over a real MCP session, the way an agent does since ENG-108230.
/// </summary>
/// <remarks>
/// Every named get-tool-contract lookup is fitted to the inline reply budget whatever the detail, so
/// <c>detail=full</c> over several tools, or of one contract larger than the budget, no longer returns every contract
/// whole. A test whose subject is a contract's full text reads each tool alone with <c>detail=full</c> and
/// <c>part</c>, and joins the pages.
/// </remarks>
internal static class ToolContractPages {

	/// <summary>The complete contracts of <paramref name="toolNames"/>, in order, as one successful reply.</summary>
	internal static async Task<ToolContractGetResponse> GetCompleteContractsAsync(McpServerSession session,
		IReadOnlyList<string> toolNames, CancellationToken cancellationToken) {
		List<ToolContractDefinition> contracts = [];
		foreach (string toolName in toolNames) {
			contracts.Add(await ReadCompleteAsync(session, toolName, cancellationToken));
		}
		return new ToolContractGetResponse(true, contracts);
	}

	/// <summary>One contract complete: itself when it fits one reply, otherwise its pages joined.</summary>
	internal static async Task<ToolContractDefinition> ReadCompleteAsync(McpServerSession session, string toolName,
		CancellationToken cancellationToken) {
		IReadOnlyList<CallToolResult> pages = await ReadPagesAsync(session, toolName, cancellationToken);
		ToolContractDefinition[] contracts = [.. pages.Select(page =>
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(page).Tools!.Single())];
		if (contracts.Length == 1) {
			return contracts[0];
		}
		ToolContractDefinition head = contracts[0];
		return head with {
			Description = string.Concat(contracts.Select(page => page.Description)),
			InputSchema = head.InputSchema with {
				Properties = [.. contracts.SelectMany(page => page.InputSchema?.Properties ?? [])]
			},
			OutputContract = head.OutputContract with {
				Fields = [.. contracts.SelectMany(page => page.OutputContract?.Fields ?? [])]
			},
			Examples = [.. contracts.SelectMany(page => page.Examples ?? [])],
			Part = null
		};
	}

	/// <summary>
	/// Every page of one tool's <c>detail=full</c> contract as the raw tool results: one page when it fits one reply.
	/// </summary>
	internal static async Task<IReadOnlyList<CallToolResult>> ReadPagesAsync(McpServerSession session, string toolName,
		CancellationToken cancellationToken) {
		List<CallToolResult> pages = [await CallPageAsync(session, toolName, 1, cancellationToken)];
		string? part = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(pages[0]).Tools!.Single().Part;
		int count = part is null ? 1 : int.Parse(part.Split('/')[1], CultureInfo.InvariantCulture);
		for (int page = 2; page <= count; page++) {
			pages.Add(await CallPageAsync(session, toolName, page, cancellationToken));
		}
		return pages;
	}

	private static async Task<CallToolResult> CallPageAsync(McpServerSession session, string toolName, int part,
		CancellationToken cancellationToken) {
		CallToolResult result = await session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { toolName },
					["detail"] = ToolContractShortForm.FullDetail,
					["part"] = part
				}
			},
			cancellationToken);
		result.IsError.Should().NotBeTrue(because: $"page {part} of the {toolName} contract must be served");
		return result;
	}
}
