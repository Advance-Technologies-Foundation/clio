using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// Stand-free end-to-end coverage of what get-process-page-facts ADVERTISES, read through
/// <c>get-tool-contract</c> over the real MCP stdio transport. What the tool answers for a page with a menu needs
/// such a page on a stand; the seeded sandbox page is blank, so that half is covered by unit tests only.
/// </summary>
[TestFixture]
[AllureNUnit]
[Category("McpE2E.NoEnvironment")]
[Parallelizable(ParallelScope.Self)]
public sealed class ProcessPageFactsContractToolE2ETests : McpContractFixtureBase {

	private const string ToolName = ProcessPageFactsTool.ToolName;

	[Test]
	[Description("get-process-page-facts advertises that menu items are not completing-button candidates and that the warnings name them, so a caller who sees such an action on the page knows why it is not offered.")]
	[AllureFeature(ToolName)]
	[AllureTag(ToolName)]
	[AllureName("get-process-page-facts advertises that menu items are not candidates")]
	public async Task ProcessPageFactsTool_Should_AdvertiseThatMenuItemsAreNotCandidates() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName },
					["detail"] = ToolContractShortForm.FullDetail
				}
			},
			context.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		string? description = contracts.Tools!.Single(definition => definition.Name == ToolName).Description;
		description.Should().Contain("a menu item never completes a process step",
			because: "the process designer offers menu items, so a caller needs the reason for the difference");
		description.Should().Contain("'warnings' names the ones that look like completing buttons",
			because: "the caller has to know where to look for the actions that were left out");
	}
}
