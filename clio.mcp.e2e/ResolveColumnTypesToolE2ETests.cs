using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the resolve-column-types MCP tool. It translates text in memory, so the real clio MCP server
/// answers it without any Creatio environment.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("resolve-column-types")]
[NonParallelizable]
public sealed class ResolveColumnTypesToolE2ETests : McpContractFixtureBase {
	private const string ToolName = ResolveColumnTypesTool.ToolName;

	[Test]
	[AllureTag(ToolName)]
	[AllureName("resolve-column-types is discoverable and answers one entry per requested text")]
	[Description("Starts the real clio MCP server, finds resolve-column-types in the compact index as a non-destructive long-tail tool, and checks the exact JSON it answers on the wire for supported, unsupported, repeated, blank and null texts.")]
	public async Task ResolveColumnTypes_ShouldAnswerTheAgreedJson_WhenCalledWithoutAnEnvironment() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IReadOnlyList<ToolContractIndexEntry> index =
			await context.Session.GetToolContractIndexAsync(context.CancellationTokenSource.Token);
		CallToolResult result = await CallAsync(context, new Dictionary<string, object?> {
			["types"] = new object?[] { "text50", "date", "nope", "text50", "", null }
		});

		// Assert
		ToolContractIndexEntry entry = index.Should().ContainSingle(item => item.Name == ToolName,
			because: "a long-tail tool is discovered through the get-tool-contract index").Which;
		entry.Resident.Should().BeFalse(because: "the tool is not in tools/list");
		entry.Destructive.Should().BeFalse(because: "the tool changes nothing");
		result.IsError.Should().NotBeTrue(because: "an unsupported text is an answer, not a failed call");
		result.Content.OfType<TextContentBlock>().Single().Text.Should().Be(
			"""{"success":true,"resolved-types":[{"requested":"text50","type":"ShortText"},"""
			+ """{"requested":"date","type":"DateTime"},{"requested":"nope","supported":false},"""
			+ """{"requested":"text50","type":"ShortText"},{"requested":"","supported":false},"""
			+ """{"requested":null,"supported":false}]}""",
			because: "hosts read this JSON, so its shape on the wire is the contract");
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("resolve-column-types refuses missing, empty and unknown arguments")]
	[Description("Starts the real clio MCP server and checks that a call without types, with an empty list, or with an environment argument is refused with a readable error and no entries.")]
	public async Task ResolveColumnTypes_ShouldRefuse_WhenArgumentsAreInvalid() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult missing = await CallAsync(context, new Dictionary<string, object?>());
		CallToolResult empty = await CallAsync(context, new Dictionary<string, object?> {
			["types"] = Array.Empty<string>()
		});
		CallToolResult unknown = await CallAsync(context, new Dictionary<string, object?> {
			["types"] = new[] { "text" },
			["environment-name"] = "dev"
		});

		// Assert
		ErrorOf(missing).Should().Be("types is required and cannot be empty.",
			because: "a missing list has nothing to resolve");
		ErrorOf(empty).Should().Be("types is required and cannot be empty.",
			because: "an empty answer would read as 'nothing is unsupported'");
		ErrorOf(unknown).Should().Be("Unknown args: 'environment-name'. Valid: types.",
			because: "the tool takes no environment, and dropping the argument silently would hide that");
	}

	private static async Task<CallToolResult> CallAsync(ArrangeContext context, Dictionary<string, object?> args) =>
		await context.Session.CallToolAsync(ToolName, new Dictionary<string, object?> { ["args"] = args },
			context.CancellationTokenSource.Token);

	private static string? ErrorOf(CallToolResult result) {
		ResolveColumnTypesResponse response =
			EntitySchemaStructuredResultParser.Extract<ResolveColumnTypesResponse>(result);
		response.Success.Should().BeFalse(because: "invalid arguments are refused");
		response.ResolvedTypes.Should().BeNull(because: "a refused call resolves nothing");
		return response.Error;
	}
}
