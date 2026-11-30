using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// ENG-108230: the one helper that reads a multi-part <c>describe-business-process</c> reply
/// (<see cref="DescribedProcessGraph.ReadAllPartsAsync(Func{int?, Task{CallToolResult}})"/>) against the replies the
/// real command writes, serialized as the MCP server serializes them - without a stand.
/// </summary>
/// <remarks>
/// Every stand-gated process-designer fixture reads its graph through this helper, and the helper recognises a part
/// by the marker text the command writes. Nothing else ties the two together, so a reworded marker would turn all of
/// those fixtures red on TeamCity only, hours after the change; this fixture runs in the GitHub lane.
/// </remarks>
[TestFixture]
[AllureNUnit]
[Category("McpE2E.NoEnvironment")]
[AllureFeature(DescribeProcessTool.ToolName)]
public sealed class DescribeAllPartsReaderE2ETests {

	private const string Call = "describe-business-process environment-name=dev process-name=UsrPagedReaderProbe";

	private const string AliasWarning =
		"Argument 'processName' was accepted as 'process-name'; use 'process-name' in future calls.";

	private static DescribeProcessResult LargeProcess() => new() {
		Name = "UsrPagedReaderProbe", Caption = "Paged \"reader\" probe", SchemaUId = Guid.Empty.ToString(), Version = 0,
		IsActiveVersion = true,
		Elements = [.. Enumerable.Range(0, 90).Select(index => new DescribedElement {
			Name = $"Step{index}", Caption = $"Крок \"{index}\"", BuildType = "usertask", Type = "UserTask",
			Uid = Guid.NewGuid().ToString(),
			Parameters = [new DescribedParameter {
				Name = "Value", UId = Guid.NewGuid().ToString(), Type = "Text", Source = "ConstValue",
				Value = $"\"quoted\" value {index} " + new string('v', 300)
			}]
		})],
		Flows = [.. Enumerable.Range(1, 89).Select(index => new DescribedFlow {
			Source = $"Step{index - 1}", Target = $"Step{index}", Kind = "sequence"
		})],
		Parameters = []
	};

	// One reply as the tool writes it: the alias warning the tool adds, then the command's messages.
	private static CallToolResult Reply(DescribeProcessResult process, string element, int? part, bool withWarning) {
		DescribeProcessCommand.DescribeReply reply = DescribeProcessCommand.BuildPagedReply(process,
			element is null ? "full" : null, element, part, Call, out string refusal);
		refusal.Should().BeNull(because: "the probe request is answerable");
		List<LogMessage> messages = withWarning ? [new WarningMessage(AliasWarning)] : [];
		if (reply.Marker is not null) {
			messages.Add(new InfoMessage(reply.Marker));
		}
		messages.Add(new InfoMessage(reply.Body));
		string text = JsonSerializer.Serialize(new CommandExecutionResult(0, messages, CorrelationId: Guid.NewGuid().ToString()),
			BindingsModule.CreateMcpSerializerOptions());
		return new CallToolResult { Content = [new TextContentBlock { Text = text }] };
	}

	[TestCase(false, null)]
	[TestCase(true, null)]
	[TestCase(false, "Read data 1")]
	[Description("The all-parts helper joins the replies the real describe command writes for a graph over the inline line - with and without an argument-alias warning in front of the marker, and for an element whose name holds spaces - into one result that DescribedProcessGraph.Read parses to the whole reply, while Read on any single part fails loudly naming the helper.")]
	[AllureTag(DescribeProcessTool.ToolName)]
	[AllureName("the e2e all-parts helper reads the parts the describe command writes")]
	public async Task ReadAllParts_ShouldJoinThePartsTheCommandWrites_AndReadShouldRefuseOnePart(bool withWarning,
		string? element) {
		// Arrange
		DescribeProcessResult process = LargeProcess();
		if (element is not null) {
			process.Elements[0].Name = element;
			process.Elements[0].Parameters[0].Value = new string('e', 40_000);
		}
		string whole = DescribeProcessCommand.BuildReply(process, element is null ? "full" : null, element, out _);
		List<int?> asked = [];

		// Act
		DescribedProcessGraph.AllParts all = await DescribedProcessGraph.ReadAllPartsAsync(part => {
			asked.Add(part);
			return Task.FromResult(Reply(process, element, part, withWarning));
		});
		JsonObject graph = DescribedProcessGraph.Read(all.Whole);
		Action readOnePart = () => DescribedProcessGraph.Read(all.Parts[^1]);

		// Assert
		all.Parts.Count.Should().BeGreaterThan(1, because: "anti-vacuity: the probe reply is over the inline line");
		asked.Should().Equal([null, .. Enumerable.Range(2, all.Parts.Count - 1).Select(part => (int?)part)],
			because: "the helper asks for the reply, then for part=2..N, once each, as an agent does");
		JsonNode.DeepEquals(graph, JsonNode.Parse(whole)).Should().BeTrue(
			because: "the joined result carries the whole reply, exactly as the command would have written it unpaged");
		string joinedText = string.Concat(all.Whole.Content.OfType<TextContentBlock>().Select(block => block.Text));
		joinedText.Should().NotContain("PART 1/", because: "the marker message is not part of the joined reply");
		joinedText.Contains(AliasWarning, StringComparison.Ordinal).Should().Be(withWarning,
			because: "the other messages of the first reply are kept");
		readOnePart.Should().Throw<Exception>().WithMessage("*DescribeAllPartsAsync*",
			because: "ONE part read as if it were the graph must fail loudly and name the helper that reads all parts");
	}

	[Test]
	[Description("The all-parts helper returns a reply that fits one inline reply untouched and asks for nothing more, and refuses to join parts whose checksum differs - the sign that the process changed between two part calls.")]
	[AllureTag(DescribeProcessTool.ToolName)]
	[AllureName("the e2e all-parts helper passes a small reply through and refuses a changed checksum")]
	public async Task ReadAllParts_ShouldPassASingleReplyThrough_AndRefuseAChangedChecksum() {
		// Arrange
		DescribeProcessResult small = LargeProcess();
		small.Elements = [.. small.Elements.Take(3)];
		small.Flows = [.. small.Flows.Take(2)];
		DescribeProcessResult before = LargeProcess();
		DescribeProcessResult after = LargeProcess();
		after.Elements[5].Position = "700;360";
		int calls = 0;

		// Act
		DescribedProcessGraph.AllParts single = await DescribedProcessGraph.ReadAllPartsAsync(part => {
			calls++;
			return Task.FromResult(Reply(small, null, part, withWarning: false));
		});
		Func<Task> changed = () => DescribedProcessGraph.ReadAllPartsAsync(part =>
			Task.FromResult(Reply(part is null ? before : after, null, part, withWarning: false)));

		// Assert
		calls.Should().Be(1, because: "a reply that is not paged needs no further call");
		single.Parts.Should().ContainSingle(because: "the reply is the whole reply");
		DescribedProcessGraph.Read(single.Whole)["elements"]!.AsArray().Should().HaveCount(3,
			because: "an unpaged reply is read as it always was");
		await changed.Should().ThrowAsync<Exception>().WithMessage("*checksum*",
			because: "slices cut from two different replies must not be appended into one graph");
	}
}
