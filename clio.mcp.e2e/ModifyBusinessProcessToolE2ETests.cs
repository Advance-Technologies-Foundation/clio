using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using Timers = Clio.Mcp.E2E.Support.Mcp.TimerStartE2ESupport;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for <c>modify-business-process</c>. NOT in CI — run manually. The advertised-tool test
/// is hermetic; the functional test builds a uniquely named process and then edits it (replace the start event
/// with a record-signal start), gated on a reachable environment with the ProcessDesignService package and a
/// writable "Custom" package.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(ModifyBusinessProcessTool.ModifyBusinessProcessToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class ModifyBusinessProcessToolE2ETests {

	private const string ToolName = ModifyBusinessProcessTool.ModifyBusinessProcessToolName;
	private const string CreateToolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;
	private const string DescribeToolName = DescribeProcessTool.ToolName;

	[Test]
	[Description("Starts the real clio MCP server and verifies modify-business-process is discoverable via the get-tool-contract compact index (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process is discoverable on the lazy surface of the clio MCP server")]
	public async Task ModifyBusinessProcess_Should_Be_Advertised_By_Mcp_Server() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
	}

	[Test]
	[Description("Over the real MCP path, with no Creatio needed, operations sent as a JSON ARRAY bind AND pass the tool's operations reader, while an object in the same place reaches that reader and is refused by it (ENG-100153). The environment is well-formed but unregistered, so the target guard passes and the call stops only after the reader.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process reads an operations array over the real server")]
	public async Task ModifyBusinessProcess_Should_ReadAnOperationsArray_AndRefuseAnObject() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);
		string unregisteredEnvironment = $"clio-e2e-unregistered-{Guid.NewGuid():N}";
		using JsonDocument operations = JsonDocument.Parse(
			"[{\"op\":\"removeElement\",\"elementName\":\"NotifyAccountOwner\"}]");
		using JsonDocument notAnArray = JsonDocument.Parse("{\"op\":\"removeElement\"}");

		// Act
		string arrayResultJson = JsonSerializer.Serialize(await CallToolAsync(context, ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = unregisteredEnvironment,
				["process-name"] = "UsrAccount_Onboard",
				["operations"] = operations.RootElement.Clone()
			}));
		CallToolResult objectResult = await CallToolAsync(context, ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = unregisteredEnvironment,
				["process-name"] = "UsrAccount_Onboard",
				["operations"] = notAnArray.RootElement.Clone()
			});
		string objectResultJson = JsonSerializer.Serialize(objectResult);

		// Assert
		arrayResultJson.Should().NotContain("invalid-parameter-type",
			because: "an operations array must bind rather than be refused as a non-string before the tool runs");
		arrayResultJson.Should().NotContain("operations must be a JSON array",
			because: "the array passed the tool's reader - the call stops later, on the unregistered environment");
		arrayResultJson.Should().Contain(unregisteredEnvironment,
			because: "the array call must get as far as resolving the environment, the step AFTER the reader - a "
				+ "reader that refused the array as missing would answer before naming it");
		arrayResultJson.Should().Contain("not found",
			because: "the unregistered environment is what stops the array call, which proves the reader let it through");
		objectResultJson.Should().Contain("operations must be a JSON array, or a string holding one",
			because: "the same call with an object reaches the reader and is refused by it, which proves the array "
				+ "above was read, not merely bound");
		string.Join(" ", objectResult.Content.OfType<TextContentBlock>().Select(block => block.Text))
			.Should().Contain("\"exit-code\":1",
				because: "operations of the wrong kind are a caller error, exit code 1 over the real server too - not -1, "
					+ "which means clio itself broke");
	}

	[Test]
	[Description("Over the real MCP path, with no Creatio needed, a call with no operations at all reaches the tool body and is refused there as a caller error, exit code 1 - not -1, which tells the caller that clio broke (ENG-100153). This tool has no snapshot form: the operations are the edit. The environment is unregistered, so a refusal that stopped firing could not reach a real Creatio.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses missing operations with exit code 1")]
	public async Task ModifyBusinessProcess_Should_RefuseMissingOperations_AsACallerError() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = $"clio-e2e-unregistered-{Guid.NewGuid():N}",
			["process-name"] = "UsrAccount_Onboard"
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain("operations is required and cannot be empty",
			because: "absent operations must reach the tool body and get its own refusal, not a binder error");
		string.Join(" ", callResult.Content.OfType<TextContentBlock>().Select(block => block.Text))
			.Should().Contain("\"exit-code\":1",
				because: "missing operations are a caller error fixed by sending them, exit code 1 over the real server "
					+ "too - not -1, which tells the caller that clio broke and a retry will not help");
	}

	[Test]
	[Description("Over the real MCP path, setFlow re-kinds an existing flow in place — the operation ENG-91853 added and the one nothing else in this suite sends. Two directions in one call, because they fail differently: sequence -> conditional must store the condition, and conditional -> sequence is the clear-condition route. The source is an ORDINARY element, and that is the correction: an earlier version of this test asked for kind sequence on a flow out of a GATEWAY, which the builder refuses whenever a conditional sibling exists, so its expected outcome was unreachable and the operation before it could never have been committed either. Unit tests build the operation record positionally in C#, so the JSON binder for op/kind/condition is exercised nowhere else.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process re-kinds a flow with setFlow in both directions")]
	public async Task ModifyBusinessProcess_Should_ReKindAFlowWithSetFlow() {
		// Arrange — an ordinary element with one plain and two conditional branches. Both re-kinds below
		// stay legal on it: neither leaves a conditional flow beside two unconditional ones, and neither
		// drops the LAST conditional flow off an element that still has other outgoing flows.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSetFlowE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildThreeBranchTaskDescriptor(processName));

		// Act — make the plain branch conditional, and clear the condition off one that already is.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "setFlow", "source": "Decide", "target": "EndA", "kind": "conditional",
				    "condition": "1 > 0" },
				  { "op": "setFlow", "source": "Decide", "target": "EndC", "kind": "sequence" }
				]
				"""
		});

		// Assert
		ShouldHaveLanded(callResult, "re-kinding a flow in both directions must be applied, not refused");

		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
			new Dictionary<string, object?> {
				["mode"] = "full",
				["environment-name"] = context.EnvironmentName, ["process-name"] = processName
			}));
		DescribedFlow toA = described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndA");
		DescribedFlow toC = described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndC");

		toA.Kind.Should().Be("conditional",
			because: "setFlow's kind has to reach the builder through the JSON binder - dropped, the flow stays "
				+ "plain and the operation reports success on an edit that did nothing");
		toA.Condition.Should().Be("1 > 0",
			because: "kind and condition are separate fields on the same operation and are dropped separately");
		toC.Kind.Should().Be("sequence",
			because: "this is the clear-condition route off an ordinary element - a flow that stayed "
				+ "conditional here means the op was accepted and ignored");
	}

	[Test]
	[Description("Over the real MCP path, a batch with no structural operation - a new parameter and a re-kind of a plain flow to conditional - is applied in place without a layout-change question and leaves every element where it was. A contract guard on an engine-drawn diagram: such a diagram would also come through unchanged on a server that still laid it out, so this cannot tell the two apart; the hand-arranged case is proven on a stand by the staging recipe in docs/knowledge/ProcessModel/a-hand-arranged-diagram-can-be-staged-without-the-designer.md. The re-kind goes through the flow-replacement path that has to carry the stored geometry.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process applies a structure-free batch without re-drawing the diagram")]
	public async Task ModifyBusinessProcess_Should_KeepEveryPosition_WhenTheBatchChangesNoStructure() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpNoRedrawE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildThreeBranchTaskDescriptor(processName));
		DescribeProcessResult before = ParseDescribeResult(await DescribeAsync(context, processName));

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "addParameter", "parameter": { "name": "NoRedrawProbe", "type": "Text" } },
				  { "op": "setFlowCondition", "source": "Decide", "target": "EndA", "condition": "1 > 0" }
				]
				"""
		});

		// Assert
		ShouldHaveLanded(callResult,
			"a parameter and a condition change nothing on the diagram, so there is no re-draw to refuse");
		LogText(callResult).Should().NotContain("re-draw",
			because: "a batch with no structural operation is never measured, so nothing about the layout is "
				+ "reported or asked");
		DescribeProcessResult after = ParseDescribeResult(await DescribeAsync(context, processName));
		after.Elements.ToDictionary(element => element.Name, element => element.Position).Should()
			.Equal(before.Elements.ToDictionary(element => element.Name, element => element.Position),
				because: "a batch of only non-structural operations is not laid out, so every element keeps "
					+ "the position it was saved with");
		DescribedFlow reKinded = after.Flows.Single(flow => flow.Source == "Decide" && flow.Target == "EndA");
		reKinded.Kind.Should().Be("conditional",
			because: "setFlowCondition re-kinds the plain flow by replacing it, which is the path that has to "
				+ "carry the stored connector");
		reKinded.Geometry.Should().NotBeNull(
			because: "mode=full reports the stored connector, and a null on both sides would compare equal");
		JsonSerializer.Serialize(reKinded.Geometry).Should().Be(JsonSerializer.Serialize(
				before.Flows.Single(flow => flow.Source == "Decide" && flow.Target == "EndA").Geometry),
			because: "the replacement flow keeps the routed chain the original carried");
	}

	[Test]
	[Description("Over the real MCP path, a refused re-draw states what the new-version route costs: making the lower branch the default one swaps the two branches, the server refuses the edit in place, and the server's own message says the version's diagram is re-drawn the same way (CrtProcessBuilder 1.6.6.125 and later; asserted on that server-only phrase), and clio's relay says the version cannot be deleted and is re-drawn too, for an older server that does not say it. Nothing is saved.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process says a version is permanent and re-drawn when it refuses a re-draw")]
	public async Task ModifyBusinessProcess_Should_SayAVersionIsPermanent_WhenItRefusesARedraw() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpRedrawTextE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildTwoBranchDescriptor(processName));
		Dictionary<string, string> before = ParseDescribeResult(await DescribeAsync(context, processName))
			.Elements.ToDictionary(element => element.Name, element => element.Position);

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "setFlow", "source": "Decide", "target": "EndA", "kind": "conditional",
				    "condition": "1 > 0" },
				  { "op": "setFlow", "source": "Decide", "target": "EndB", "kind": "default" }
				]
				"""
		});

		// Assert
		ShouldBeRefused(callResult, "a default branch moves to the split's own row, so the branches swap places");
		string text = LogText(callResult);
		text.Should().Contain("re-drawn the same way",
			because: "the server's own refusal names the cost of the version it offers - a phrase only the "
				+ "server sends, so this proves the package text arrived rather than clio's relay");
		text.Should().Contain("re-drawn too",
			because: "clio's relay repeats it for an older server, which does not say it");
		ParseDescribeResult(await DescribeAsync(context, processName)).Elements
			.ToDictionary(element => element.Name, element => element.Position)
			.Should().Equal(before, because: "a refused edit saves nothing");
	}

	[Test]
	[Description("Over the real MCP path, setFlow's `label` covers the four outcomes that can only be proven against a real server, because a flow's caption is a LocalizableString and lives in the schema RESOURCES rather than in metadata — nothing in-memory shows whether the row was written, moved or deleted. (1) THE TRAP: a re-kind re-derives a generated flow's NAME and the resource key is built from that name, so a label the caller never mentioned could be lost when its key moves; it is not. (2) a supplied label replaces the old one across the same re-kind. (3) an EMPTY label clears it, which is the only way to remove one. (4) a label applied while the KIND does not change still lands — `kind` is mandatory on setFlow, so relabelling alone takes the no-op early return, and returning before the label would report success and write nothing.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process writes, keeps and clears a flow label with setFlow")]
	public async Task ModifyBusinessProcess_Should_WriteKeepAndClearAFlowLabelWithSetFlow() {
		// Arrange — every branch labelled, which is the state a designer-authored process is normally in:
		// 84.9% of the conditional flows in the shipped product carry a label.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFlowLabelE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildLabelledThreeBranchTaskDescriptor(processName));

		// Act — one batch covering all four: EndA is re-kinded with NO label mentioned (the trap), EndB is
		// re-kinded WITH a new label, EndC's label is cleared, and Start1->Decide is relabelled while its kind
		// stays exactly what it already is.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "setFlow", "source": "Decide", "target": "EndA", "kind": "conditional",
				    "condition": "1 > 0" },
				  { "op": "setFlow", "source": "Decide", "target": "EndB", "kind": "conditional",
				    "condition": "2 > 1", "label": "Renamed outcome" },
				  { "op": "setFlow", "source": "Decide", "target": "EndC", "kind": "conditional",
				    "condition": "3 > 1", "label": "" },
				  { "op": "setFlow", "source": "Start1", "target": "Decide", "kind": "sequence",
				    "label": "Amount confirmed" },
				  { "op": "addFlow", "source": "EndA", "target": "EndB", "label": "Carried on" }
				]
				""",
			// The addFlow puts EndB below EndA, so the layout-change guard would refuse the whole batch unapplied
			// and ask for a confirmation. The diagram is not what this test is about, so the re-draw is confirmed.
			["confirm-layout-change"] = true
		});

		// Assert
		ShouldHaveLanded(callResult, "writing, keeping and clearing labels in one batch must be applied, not refused");

		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
			new Dictionary<string, object?> {
				["mode"] = "full",
				["environment-name"] = context.EnvironmentName, ["process-name"] = processName
			}));
		DescribedFlow toA = described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndA");
		DescribedFlow toB = described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndB");
		DescribedFlow toC = described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndC");
		DescribedFlow intoDecide = described.Flows.Single(f => f.Source == "Start1" && f.Target == "Decide");
		DescribedFlow added = described.Flows.Single(f => f.Source == "EndA" && f.Target == "EndB");

		// Through the extension-data bag: a flow's stored NAME is not a typed member of DescribedFlow - the
		// DTO carries only what the guards address by name, and a flow is addressed by its endpoint PAIR
		// everywhere in the write API. It still arrives, and it is what this assertion needs.
		toA.AdditionalData["name"].GetString().Should().Be("ConditionalFlow_Decide_EndA",
			because: "the generated name IS re-derived by the re-kind - that is what moves the resource key out "
				+ "from under the label, and without this assertion the next one proves nothing");
		toA.Label.Should().Be("Take this branch",
			because: "an omitted label means the caller said nothing about it, so the row has to be "
				+ "re-materialised under the NEW name rather than lost under the old one. What this "
				+ "asserts is the round trip through the real server; what happens to the row under the old "
				+ "key is the platform build's and is recorded in "
				+ "docs/knowledge/platform/a-flow-rekind-does-not-orphan-its-label.md, because describe reads "
				+ "the manager's runtime instance in the same warm app pool that just wrote through the design "
				+ "instance and a cached instance could satisfy this without touching storage");
		toB.Label.Should().Be("Renamed outcome",
			because: "a supplied label replaces the previous one across the same re-kind");
		toC.Label.Should().BeNull(
			because: "an empty label CLEARS the caption, and a cleared caption deletes its resource row rather "
				+ "than leaving a blank one - describe reports null, not an empty string");
		intoDecide.Label.Should().Be("Amount confirmed",
			because: "kind is mandatory on setFlow, so relabelling alone passes the kind the flow already has "
				+ "and takes the no-op early return - a label lost there is a success report on an edit that "
				+ "wrote nothing");
		intoDecide.Kind.Should().Be("sequence",
			because: "and the no-op is still a no-op: the flow must not be re-kinded by a relabel");
		added.Label.Should().Be("Carried on",
			because: "addFlow is the OTHER operation that writes a label, and nothing else in this suite sends "
				+ "one through it - dropping operation.Label from AddFlowOperation would otherwise leave every "
				+ "suite green while clio's guard blamed the environment's package version");
	}

	[Test]
	[Description("Over the real MCP path, removeFlow REFUSES a field it does not read rather than ignoring it, and the atomic batch around it applies nothing. removeFlow resolves a flow by its endpoint PAIR alone, so a kind, condition or label carried over from a describe used to be silently discarded for two of the three and refused for the third - the asymmetry the pre-merge review called the worst of both worlds. It is refused for all three now, and not for tidiness: on a pair joined by two flows, honouring the removal while ignoring a kind would delete a flow the caller did not name. The read-back is the point of running this against a real server - the whole batch must be intact, because ProcessModifyHandler aborts before SaveEdited and a partial apply would be invisible to a unit test.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses removeFlow with a field it does not read")]
	public async Task ModifyBusinessProcess_Should_RefuseRemoveFlowCarryingAFieldItDoesNotRead() {
		// Arrange — a labelled three-branch process, the shape a describe-then-echo workflow produces.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpRemoveFlowFieldE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildLabelledThreeBranchTaskDescriptor(processName));

		// Act — the echo an agent naturally produces from a described flow: the whole object, kind included.
		// A second operation follows it so the batch's atomicity is observable.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "removeFlow", "source": "Decide", "target": "EndC", "kind": "conditional" },
				  { "op": "setFlow", "source": "Decide", "target": "EndB", "kind": "conditional",
				    "condition": "2 > 1", "label": "Should not be written" }
				]
				"""
		});

		// Assert - on the call TEXT rather than IsError, which this surface measures null on a refusal (the
		// sibling gateway-refusal test below records the same thing; asserting IsError here failed against a
		// server that had refused correctly).
		// Quote-free fragments ONLY. The text is a serialized envelope, so every apostrophe in the refusal
		// arrives as ' - the trap this fixture already records, and the reason an assertion on
		// "does not take a 'kind'" fails against a server that refused perfectly.
		string message = SerializeToolText(callResult);
		message.Should().Contain("does not take a",
			because: "the refusal has to name the field the caller sent, or they cannot tell which of three "
				+ "to strip from their echo");
		message.Should().Contain("kind",
			because: "and the field it names has to be the one that was sent");
		message.Should().Contain("source and target alone",
			because: "a caller who does not learn WHY removeFlow cannot honour it will send it again");
		message.Should().Contain("act on one you did not name",
			because: "the CONSEQUENCE is what makes this a refusal rather than pedantry, and it is the half a "
				+ "caller needs to accept the extra step. Wording note: this read 'remove one you did not "
				+ "name' until the guard was generalised to serve setFlowCondition as well, which is also how "
				+ "this test confirmed the stand was really running the new package rather than a cached one");

		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
			new Dictionary<string, object?> {
				["mode"] = "full",
				["environment-name"] = context.EnvironmentName, ["process-name"] = processName
			}));
		described.Flows.Should().Contain(flow => flow.Source == "Decide" && flow.Target == "EndC",
			because: "the refused removal must not have happened - this is the half a unit test cannot see, "
				+ "because the abort has to land before SaveEdited on the real server");
		described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndB").Label
			.Should().NotBe("Should not be written",
				because: "the batch is ATOMIC: a refusal in operation one must discard operation two as well, "
					+ "and a label written here would prove it half-applied");
	}

	[Test]
	[Description("Off a deciding GATEWAY, setFlow kind sequence is refused when the gateway ALREADY has a default branch - the flow has nothing left to normalise into. A gateway with no default normalises the request instead, and re-kinding the gateway's own default is a silent no-op, so this is the one shape that refuses. Asserted here because the first version of the test above assumed a refusal that does not happen and could never have passed.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses a second unconditional branch out of a gateway")]
	public async Task ModifyBusinessProcess_Should_RefuseASecondUnconditionalBranchOutOfAGateway() {
		// Arrange — a gateway with a default branch and a conditional one.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpGatewayPlainE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildTwoBranchDescriptor(processName)
		});

		// Act — clear the condition off the branch whose gateway already has a default.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "setFlow", "source": "Decide", "target": "EndB", "kind": "sequence" }
				]
				"""
		});

		// Assert - on the call text rather than IsError, which this surface measures null on a refusal.
		JsonSerializer.Serialize(callResult).Should().Contain("chooses between its branches",
			because: "the refusal must say WHY a plain flow cannot leave a gateway, or the caller retries it");

		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
			new Dictionary<string, object?> {
				["mode"] = "full",
				["environment-name"] = context.EnvironmentName, ["process-name"] = processName
			}));
		described.Flows.Single(f => f.Source == "Decide" && f.Target == "EndB").Kind.Should().Be("conditional",
			because: "a refused operation must leave the flow exactly as it was");
	}

	[Test]
	[Description("Over the real MCP path, builds a process then edits it (replace start with a record-signal start).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process edits an existing process")]
	public async Task ModifyBusinessProcess_Should_EditExistingProcess() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpModifyE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildOperations()
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a successful edit should return a normal MCP tool result, not a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful edit reports the edited schema name (run against an environment with the ProcessDesignService package)");
		ProcessPublishE2ESupport.AssertCompileSignalOfAnEditWithoutCSharp(callResultJson);
		JsonObject digest = DescribedProcessGraph.ReadWriteDigest(callResult);
		digest["summary"]!["name"]!.GetValue<string>().Should().Be(processName,
			because: "the edit returns the edited process's summary, so the agent need not describe it again (ENG-103023)");
		digest["summary"]!["checksum"].Should().NotBeNull(because: "the digest carries the content checksum");
		digest["summary"]!["isActiveVersion"]!.GetValue<bool>().Should().BeTrue(
			because: "the digest states whether the edited version is the one that runs (review #9)");
		digest["changes"]!.ToJsonString().Should().Contain("elementsAdded",
			because: "the change list against the read taken before the edit names what the edit added");

		// Readback: describe the edited process and confirm the signal start really replaced the simple start —
		// a server that returned success but applied nothing would be caught here, unlike the success echo above.
		string describeJson = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		describeJson.Should().Contain("signalstart",
			because: "the edit added a signalStart element, which must appear in the read-back structured graph");
	}

	[Test]
	[Description("Over the real MCP path, setElement's sendEmail recipient semantics are MATCH-OR-APPEND against a real server: re-sending an address the line already carries is a no-op (no duplicate), while a genuinely new address appends. Unit tests assert only that the operation JSON is passed through, so this is the only coverage that can catch the merge behaviour drifting.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process match-or-appends sendEmail recipients")]
	public async Task ModifyBusinessProcess_Should_MatchOrAppendSendEmailRecipients() {
		// Arrange — a sendEmail element that already carries one To address.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmailRcptE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSendEmailWithRecipientDescriptor(processName)
		});

		// Act 1 — re-send the SAME address. Match-or-append means this must change nothing.
		CallToolResult repeat = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildRecipientOperations("first@example.com")
		});
		repeat.IsError.Should().NotBeTrue(because: "re-applying an identical recipient is a valid no-op, not an error");

		DescribedEmail afterRepeat = await ReadEmailAsync(context, processName);
		afterRepeat.To.Should().NotBeNull().And.HaveCount(1,
			because: "an entry whose resolved source and value the line already carries must NOT be appended again — "
				+ "a duplicate would make the process email that address twice, and there is no removal path to undo it");

		// Act 2 — send a genuinely different address. That must append rather than replace.
		CallToolResult appended = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildRecipientOperations("second@example.com")
		});
		appended.IsError.Should().NotBeTrue(because: "adding a new recipient through setElement is supported");

		// Assert
		DescribedEmail afterAppend = await ReadEmailAsync(context, processName);
		afterAppend.To.Should().NotBeNull().And.HaveCount(2,
			because: "a new address APPENDS to the existing line — it must not replace what was already there");
		afterAppend.To!.Select(recipient => recipient.Value).Should()
			.Contain("first@example.com").And.Contain("second@example.com",
				because: "both addresses must survive: append semantics, not overwrite");
	}

	[Test]
	[Description("Over the real MCP path, setElement switches an existing custom-message sendEmail element to TEMPLATE mode (ENG-95986) and back: after the template lands describe reports messageSource 'template', the template id and display name and no body (the stale custom body and the constant subject are cleared); a body then switches it back to custom and clears the template. Neither modify emits the template-landed warning on a package that supports the mode. The test writes the template itself and removes it afterwards, so it needs no stock template.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process switches a sendEmail element to template mode and back")]
	public async Task ModifyBusinessProcess_Should_SwitchSendEmailToTemplateModeAndBack() {
		// Arrange — a custom-message element with a subject and a recipient, and a template without a macro-source
		// object, so no templateEntity is needed.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmailTplSwitchE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildSendEmailWithRecipientDescriptor(processName));
		E2EEmailTemplate template = await EmailTemplateE2EArrange.CreateAsync(context.Session,
			context.EnvironmentName!, objectSchemaName: null, context.CancellationTokenSource.Token);
		try {
			// Act 1 — switch to the template.
			CallToolResult toTemplate = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = $$"""
					[ { "op": "setElement", "elementName": "SendEmail1",
					    "elementUpdate": { "email": { "template": "{{template.Name}}" } } } ]
					"""
			});

			// Assert 1
			ShouldHaveLanded(toTemplate, "switching an element to an existing email template is supported");
			JsonSerializer.Serialize(toTemplate).Should().NotContain(EmailBlockExpectation.TemplateWarningMarker,
				because: "the template-landed check must stay silent when the deployed package stored the template");
			DescribedEmail afterTemplate = await ReadEmailAsync(context, processName);
			afterTemplate.MessageSource.Should().Be("template", because: "BodyTemplateType '0' decodes to the template mode");
			afterTemplate.Template.Should().NotBeNullOrWhiteSpace(because: "the resolved template id is stored on EmailTemplateId");
			afterTemplate.TemplateDisplay.Should().Be(template.Name,
				because: "the template NAME is stored as the lookup's display value");
			afterTemplate.HasBody.Should().BeFalse(because: "a template element reports no body, and the custom body was cleared on the switch");
			afterTemplate.Subject.Should().BeNull(because: "a constant subject not re-supplied is cleared on the switch so the template's own subject is sent");
			afterTemplate.To.Should().NotBeNull().And.HaveCount(1, because: "recipients are untouched by the mode switch");
			AssertOptionsUnchanged(await ReadSendEmailElementAsync(context, processName), "the switch to template mode");

			// Act 2 — a body switches it back to a custom message.
			CallToolResult toCustom = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = """
					[ { "op": "setElement", "elementName": "SendEmail1",
					    "elementUpdate": { "email": { "body": "<p>ClioTemplateSwitchProbe</p>" } } } ]
					"""
			});

			// Assert 2
			ShouldHaveLanded(toCustom, "switching back to a custom message with a body is supported");
			DescribedEmail afterCustom = await ReadEmailAsync(context, processName);
			afterCustom.MessageSource.Should().Be("custom", because: "a body selects the custom message");
			afterCustom.Template.Should().BeNull(because: "the template and its macro source are cleared on the switch, as the designer's card does");
			afterCustom.HasBody.Should().BeTrue(because: "the body sent with the switch is stored");
			AssertOptionsUnchanged(await ReadSendEmailElementAsync(context, processName), "the switch back to a custom message");
		} finally {
			await EmailTemplateE2EArrange.DeleteAsync(context.Session, context.EnvironmentName!, template);
		}
	}

	// AC-7 of ENG-95986: sender, recipients, importance, ignoreErrors and useBackgroundMode behave identically in both
	// modes. A mode switch is exactly the operation that CLEARS what the other mode owns, so this is where an over-eager
	// clear of an option would show - the values are the ones BuildSendEmailWithRecipientDescriptor seeds.
	private static void AssertOptionsUnchanged(DescribedElement sendEmail, string afterWhat) {
		sendEmail.Email!.Importance.Should().Be("high",
			because: $"importance is not owned by either message mode, so {afterWhat} must leave it alone");
		sendEmail.Email.IgnoreErrors.Should().BeFalse(
			because: $"ignoreErrors is not owned by either message mode, so {afterWhat} must leave it alone");
		sendEmail.Email.Mode.Should().Be("manual",
			because: $"the send mode is not owned by either message mode, so {afterWhat} must leave it alone");
		sendEmail.UseBackgroundMode.Should().BeTrue(
			because: $"useBackgroundMode is an element-level flag outside the email block, so {afterWhat} must leave it alone");
	}

	// Reads the process back and returns the sendEmail element's email block, so a recipient assertion can be made
	// against typed fields instead of substring-matching the escaped MCP envelope.
	private static async Task<DescribedEmail> ReadEmailAsync(ArrangeContext context, string processName) =>
		(await ReadSendEmailElementAsync(context, processName)).Email!;

	// The whole SendEmail1 element, for the assertions that need element-level fields (useBackgroundMode) beside the
	// email block.
	private static async Task<DescribedElement> ReadSendEmailElementAsync(ArrangeContext context, string processName) {
		CallToolResult describeResult = await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			});
		CommandExecutionEnvelope envelope = McpCommandExecutionParser.Extract(describeResult);
		string graphJson = envelope.Output!
			.Select(message => message.Value)
			.First(value => !string.IsNullOrWhiteSpace(value)
				&& value!.TrimStart().StartsWith("{", StringComparison.Ordinal))!;
		DescribeProcessResult graph = JsonSerializer.Deserialize<DescribeProcessResult>(graphJson,
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
		return graph.Elements.Single(element => element.Name == "SendEmail1");
	}

	// A sendEmail element seeded with exactly one To recipient, so the modify calls that follow are measured against
	// a known starting count.
	private static string BuildSendEmailWithRecipientDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Email Recipients E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "SendEmail1", "type": "sendEmail", "useBackgroundMode": true,
		      "email": { "mode": "manual", "subject": "Recipient merge probe",
		        "importance": "high", "ignoreErrors": false,
		        "to": [ { "value": "first@example.com" } ] } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "SendEmail1" },
		    { "source": "SendEmail1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A setElement op whose email block carries a single To recipient — the same shape for both the duplicate and the
	// genuinely-new case, so the only variable between the two acts is the address itself.
	private static string BuildRecipientOperations(string address) =>
		$$"""
		[ { "op": "setElement", "elementName": "SendEmail1",
		    "elementUpdate": { "email": { "to": [ { "value": "{{address}}" } ] } } } ]
		""";

	[Test]
	[Description("Over the real MCP path, builds a process then adds process parameters via addParameter, including a Lookup referenceSchema; identifies the process by name only (exercises the optional processUid path).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process adds parameters including a lookup referenceSchema")]
	public async Task ModifyBusinessProcess_Should_AddParametersIncludingLookup() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpAddParamE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});

		// Act — processName only (processUid omitted) also exercises the optional-identity path
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildAddParameterOperations()
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "addParameter (including a Lookup referenceSchema) must succeed over the real MCP path");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful edit reports the edited schema name (run against an environment with the ProcessDesignService package and a 'City' object)");
	}

	[Test]
	[Description("ENG-94586: over the real MCP path, a text constant in the caller's own language is described with its value and WITHOUT valueCulture. The key means 'this text exists only in another language', so an agent that saw it on every text would warn the user for nothing. A text in another language only cannot be built over MCP - every write stores the caller's culture - so that half is covered by the unit tests of CrtProcessBuilder.")]
	[AllureTag(ToolName)]
	[AllureName("describe-business-process names no culture for a text in the caller's language")]
	public async Task ModifyBusinessProcess_Should_ReadBackATextConstantWithoutACulture_WhenItIsInTheCallersLanguage() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpTextCultureE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act
		await ModifyExpectingSuccessAsync(context, processName, """
			[ { "op": "addParameter", "parameter": { "name": "Greeting", "type": "Text", "direction": "In", "value": "Hello" } } ]
			""");
		CallToolResult reply = await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["mode"] = "full",
			["process-name"] = processName
		});

		// Assert
		ParseDescribeResult(reply).Parameters.Single(parameter => parameter.Name == "Greeting").Value.Should().Be("Hello",
			because: "the text was written in the caller's culture and is read in it");
		SerializeToolText(reply).Should().NotContain("valueCulture",
			because: "no text of this process exists only in another language");
	}

	[Test]
	[Description("Over the real MCP path: a Lookup PROCESS PARAMETER default set through addParameter's 'value' gets the referenced record's NAME resolved into valueDisplay exactly like a mapping does - and, on that same route, an already-composed [#Lookup...#] macro is REFUSED rather than decoded. Pins the documented distinction between the two paths: name resolution is shared (ProcessParameterService and ProcessMappingService both call the validator), the macro decode is the mapping route only (NormalizeConstantValue has no counterpart in ProcessParameterService). A refactor collapsing either path fails here.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process resolves a Lookup default's display name on addParameter and refuses the macro there")]
	public async Task ModifyBusinessProcess_Should_ResolveLookupDefaultName_OnAddParameter_AndRefuseTheMacroThere() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpLookupDefaultE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act 1 - a Lookup process parameter whose default is a bare record Guid
		await ModifyExpectingSuccessAsync(context, processName, $$"""
			[ { "op": "addParameter", "parameter": { "name": "DefaultCategory", "referenceSchema": "ActivityCategory",
			    "direction": "In", "value": "{{ToDoActivityCategoryId}}" } } ]
			""");
		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		DescribedParameter category = described.Parameters.Single(parameter => parameter.Name == "DefaultCategory");

		// Assert 1 - the default is the ConstValue the runtime reads, and it is NAMED, on this route too
		category.Source.Should().Be("ConstValue",
			because: "a process parameter's lookup default is stored in the same encoding as an element-parameter constant");
		category.Value.Should().BeEquivalentTo(ToDoActivityCategoryId,
			because: "the stored value stays the bare record id - the name is added beside it, never in its place");
		AssertResolvedDisplayName(category.ValueDisplay, category.Value);

		// Act 2 - the macro form on THIS route: setParameter has no decode, so it must be refused, not stored
		CallToolResult refusal = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = $$"""[ { "op": "setParameter", "parameterName": "DefaultCategory", "parameterUpdate": { "value": "[#Lookup.{{ActivityCategoryObjectUId}}.{{ToDoActivityCategoryId}}#]" } } ]"""
		});

		// Assert 2 - refused with the bare-Guid route named, and the earlier default untouched
		SerializeToolText(refusal).Should().Contain("expression",
			because: "addParameter/setParameter take a bare Guid only; the macro decode is the MAPPING route, so here the "
				+ "macro must fall through to the standard non-Guid refusal that names the routes");
		DescribedParameter after = ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			})).Parameters.Single(parameter => parameter.Name == "DefaultCategory");
		after.Value.Should().BeEquivalentTo(ToDoActivityCategoryId,
			because: "a refused setParameter leaves the parameter exactly as it was - the macro was neither decoded nor stored");
	}

	[Test]
	[Description("Over the real MCP path, builds a signal-start process then sets a data source filter via modify-business-process setFilter (describe confirms the distinctive value round-trips), then removes it via clearFilter (describe confirms it is gone). Covers the setFilter/clearFilter modify ops end-to-end (mandatory MCP e2e gate).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setFilter then clearFilter round-trips through describe")]
	public async Task ModifyBusinessProcess_Should_SetThenClearSignalStartFilter() {
		// Arrange — a signal-start process with NO filter yet.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSetFilterE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSignalStartDescriptor(processName)
		});

		// Act 1 — setFilter with a distinctive constant.
		CallToolResult setResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetFilterOperations()
		});

		// Assert 1 — set succeeds and describe reads the filter back (the distinctive value proves it was applied,
		// not merely echoed — a server that returned success but serialized nothing is caught here).
		setResult.IsError.Should().NotBeTrue(
			because: "setFilter on a signalStart must apply without a transport error");
		JsonSerializer.Serialize(setResult).Should().Contain(processName,
			because: "a successful setFilter reports the edited schema name");
		string afterSet = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		afterSet.Should().Contain("ClioModifyFilterProbe",
			because: "setFilter serialized the signalStart EntityFilters and describe decodes the distinctive value back");

		// Act 2 — clearFilter.
		CallToolResult clearResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildClearFilterOperations()
		});

		// Assert 2 — clear succeeds and the distinctive value is gone on read-back.
		clearResult.IsError.Should().NotBeTrue(
			because: "clearFilter must remove the filter without a transport error");
		string afterClear = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		afterClear.Should().NotContain("ClioModifyFilterProbe",
			because: "clearFilter removed the signalStart filter, so its distinctive value must be gone on read-back");
	}

	[Test]
	[Description("Over the real MCP path (clio#1742 / clio#1529, ENG-102110): describe reads a Read data filter's parameter reference back as its BARE meta path - for a process parameter AND for one column of another element's record - and setFilter REFUSES each wrapped in [# #] (the formula form a filter never evaluates: on a stand a wrapped parameter reference failed the element and a wrapped column reference matched no record) while the bare path describe reported re-applies unchanged. The refusal is the package's (CrtProcessBuilder 1.6.6.74+) and hands back the canonical token. A stand on an older package never reaches setFilter: clio's convergence check refuses the gated create call first, naming install-process-builder.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setFilter refuses a [#...#]-wrapped expression and re-applies the bare one")]
	public async Task ModifyBusinessProcess_Should_RefuseAWrappedFilterExpressionAndReapplyTheBareOne() {
		// Arrange — ReadContact filtered by a process parameter, ReadSame by a column of ReadContact's record.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFilterExprE2e{Guid.NewGuid():N}";
		try {
			await CreateProcessAsync(context, processName, BuildReadByParameterDescriptor(processName));
			string parameterPath = await ReadFilterExpressionAsync(context, processName, "ReadContact") ?? string.Empty;
			string columnPath = await ReadFilterExpressionAsync(context, processName, "ReadSame") ?? string.Empty;
			// Guards: the Act below sends these paths, so a describe that drifted must fail HERE, by name.
			parameterPath.Should().StartWith("[IsOwnerSchema:false].[IsSchema:false].[Parameter:",
				because: "describe reports a process-parameter reference as the bare meta path, never wrapped");
			columnPath.Should().Contain("].[EntityColumn:",
				because: "describe reports a record-column reference as the bare three-segment meta path");

			// Act — the wrapped form an agent carries over from formulas, then the bare form describe reported,
			// re-applied onto a CLEARED filter so the read-back can only come from the expression itself.
			string parameterRefusal = await ModifyExpectingRefusalAsync(context, processName,
				BuildSetFilterExpressionOperations("ReadContact", $"[#{parameterPath}#]"));
			string columnRefusal = await ModifyExpectingRefusalAsync(context, processName,
				BuildSetFilterExpressionOperations("ReadSame", $"[#{columnPath}#]"));
			await ModifyExpectingSuccessAsync(context, processName,
				BuildReplaceFilterWithExpressionOperations("ReadContact", parameterPath));
			await ModifyExpectingSuccessAsync(context, processName,
				BuildReplaceFilterWithExpressionOperations("ReadSame", columnPath));

			// Assert — quote-free fragments only: the refusal arrives as a serialized envelope.
			parameterRefusal.Should().Contain("BARE meta path",
				because: "a wrapped parameter reference must be refused at build, naming what a filter takes");
			parameterRefusal.Should().Contain("without the wrapper, spelled",
				because: "a wrapped reference that resolves is handed back in its canonical bare spelling");
			// Anchored to the hand-back phrase, so an envelope echoing the request cannot satisfy it; the quote may
			// arrive escaped (') in the serialized envelope.
			parameterRefusal.Should().MatchRegex(@"spelled (?:'|\\u0027)" + Regex.Escape(parameterPath),
				because: "the token handed back is the one describe reported, not the caller's unwrapped text");
			columnRefusal.Should().Contain("wrapper is never",
				because: "a wrapped column reference must be refused too - stored, it matched no record with no error");
			(await ReadFilterExpressionAsync(context, processName, "ReadContact")).Should().Be(parameterPath,
				because: "the filter was cleared first, so this reference was stored by the bare expression alone");
			(await ReadFilterExpressionAsync(context, processName, "ReadSame")).Should().Be(columnPath,
				because: "the filter was cleared first, so this column reference, segment included, was stored by the "
					+ "bare expression alone");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, builds a signal-start process then restricts it to a tracked-change column via modify-business-process setSignal (describe confirms changedColumns round-trips), then clears column tracking via setSignal with no changedColumns (describe confirms it is gone). Covers the setSignal modify op end-to-end (mandatory MCP e2e gate).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setSignal sets then clears tracked-change columns through describe")]
	public async Task ModifyBusinessProcess_Should_SetThenClearSignalTrackedColumns() {
		// Arrange — a signal-start process firing on ANY change (no tracked columns yet).
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSetSignalE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSignalStartDescriptor(processName)
		});

		// Act 1 — setSignal restricts the trigger to the Name column.
		CallToolResult setResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetSignalColumnsOperations()
		});

		// Assert 1 — set succeeds and describe reads the tracked column back (the distinctive changedColumns field
		// proves the op applied, not merely that a signalStart still exists).
		setResult.IsError.Should().NotBeTrue(
			because: "setSignal restricting a signalStart to a tracked column must apply without a transport error");
		JsonSerializer.Serialize(setResult).Should().Contain(processName,
			because: "a successful setSignal reports the edited schema name");
		string afterSet = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		afterSet.Should().Contain("changedColumns",
			because: "setSignal stored the tracked column and describe decodes the signal's changedColumns back");
		afterSet.Should().Contain("Name",
			because: "the tracked column Name round-trips: setSignal resolved it to a column UId and describe decoded it back to the name");

		// Act 2 — setSignal with no changedColumns clears column tracking.
		CallToolResult clearResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildClearSignalColumnsOperations()
		});

		// Assert 2 — clear succeeds and changedColumns is gone on read-back (fires on any change again).
		clearResult.IsError.Should().NotBeTrue(
			because: "setSignal without changedColumns must clear column tracking without a transport error");
		string afterClear = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		afterClear.Should().NotContain("changedColumns",
			because: "setSignal cleared column tracking, so the signal fires on any change and describe emits no changedColumns");
	}

	[Test]
	[Description("Over the real MCP path: setFilter with a date-only `equal` on a DateTime column (Contact.CreatedOn), then describe reads the value back as the BARE date (2026-05-01), not a full ISO midnight. Proves the whole-day-trim round-trip fix end-to-end. Self-diagnosing: a full-ISO (…T00:00:00) read-back means an older CrtProcessBuilder package is deployed on the stand.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setFilter date-only equal round-trips as a bare date")]
	public async Task ModifyBusinessProcess_Should_RoundTripDateOnlyFilterAsBareDate() {
		// Arrange — a signal-start process with NO filter yet.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpDateTrimE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSignalStartDescriptor(processName)
		});

		// Act — setFilter: CreatedOn (a DateTime column) equal a BARE date (no time).
		CallToolResult setResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetDateOnlyFilterOperations()
		});

		// Assert — the date-only value round-trips through describe as a bare date, not a full ISO midnight.
		setResult.IsError.Should().NotBeTrue(
			because: "setFilter with a date-only value on a DateTime column must apply without a transport error");
		string afterSet = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		afterSet.Should().Contain("2026-05-01",
			because: "the date-only filter value round-trips through describe");
		afterSet.Should().NotContain("2026-05-01T00:00:00",
			because: "a whole-day-trimmed date-only equal reads back as the BARE date (2026-05-01), NOT a full ISO midnight — proving today's reader round-trip fix is on the stand; a full-ISO read-back means an older CrtProcessBuilder package is deployed");
	}

	[Test]
	[Description("Over the real MCP path: setFilter on a signalStart REJECTS a condition whose right-hand side is a processParameter reference (a signal is evaluated before any process instance exists). Asserts the friendly rejection surfaces over MCP and that describe afterwards shows the signalStart still carries NO filter (the rejected edit was not persisted). Env-gated coverage for the promised negative case.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a parameter-reference filter on a signalStart")]
	public async Task ModifyBusinessProcess_Should_RejectSignalStartParameterReferenceFilter() {
		// Arrange — a signal-start process carrying a process parameter, so the filter references a REAL parameter and
		// the ONLY reason for rejection is the signalStart restriction (not an unresolved parameter name).
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSignalRefE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSignalStartWithParameterDescriptor(processName)
		});

		// Act — setFilter comparing Contact.Name to a process parameter on the signalStart (not allowed there).
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSignalStartParameterReferenceFilterOperations()
		});

		// Assert — the friendly rejection surfaces over MCP (same envelope pattern as the other reject tests).
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("process/element parameter",
			because: "a signalStart filter cannot compare a column to a process/element parameter, and the friendly server message must surface over the real MCP path");
		callResultJson.Should().Contain("SignalStart1",
			because: "the rejection names the offending element so the agent can locate it");

		// Readback: the rejected edit was discarded — the signalStart still carries NO filter (discriminating: the
		// referenced parameter legitimately appears in the params list, so absence of the element filter is the proof).
		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		DescribedElement signalStart = described.Elements.Single(element => element.Name == "SignalStart1");
		signalStart.Filter.Should().BeNull(
			because: "the rejected setFilter was discarded (any failure aborts the edit) — the signalStart carries no filter on read-back");
	}

	// A signal-start process with NO filter — the base for the setFilter/clearFilter e2e (setFilter targets a
	// signalStart or a DataSourceFilters-exposing data element). Contact.Name is a base column on every stand.
	[Test]
	[Description("Mandatory MCP e2e gate for the modify path, which is the higher-risk one: a supplied add/remove REPLACES the stored collection. Sets an accessRights block and a record filter in ONE operations array, then asserts the block round-trips through describe AND that clio's post-operation warning agrees with what actually landed. The guard's load-bearing assumption is that a real server surfaces the block on DescribedElement.AdditionalData; every unit test around it builds that dictionary by hand, so only this can falsify it.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setElement accessRights round-trips and its warning matches reality")]
	public async Task ModifyBusinessProcess_Should_KeepTheAccessRightsWarning_ConsistentWithWhatLanded() {
		// Arrange - a process carrying a Change access rights element with nothing configured yet.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpModAccessRightsE2e{Guid.NewGuid():N}";
		CallToolResult built = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildBareAccessRightsDescriptor(processName)
		});
		RequireBareElementCreated(built);

		// Act - configure the block and its record filter in one batch.
		CallToolResult edited = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildAccessRightsSetElementOperations()
		});

		// Assert
		edited.IsError.Should().NotBeTrue(because: "configuring the block must apply without a transport error");
		string payload = JsonSerializer.Serialize(edited);

		DescribeProcessResult graph = ParseDescribeGraph(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		DescribedElement element = graph.Elements.Single(e => e.Name == "GrantRights1");
		bool landed = element.AdditionalData is not null
			&& element.AdditionalData.Any(entry =>
				string.Equals(entry.Key, "accessRights", StringComparison.OrdinalIgnoreCase)
				&& entry.Value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null));
		bool warnedDiscarded = payload.Contains("does not implement IExtensibleDataObject");

		warnedDiscarded.Should().Be(!landed,
			because: "the drop warning has to track reality in BOTH directions on the modify path too - warning "
				+ "when the block DID land tells a caller to treat a real permission change as not applied, and "
				+ "silence when it did NOT land is the silent discard the guard exists to catch");
		if (landed) {
			payload.Should().NotContain("has NO record filter at all",
				because: "the same batch supplied a record filter, so clio's widest-configuration warning must "
					+ "not fire - if it does, setFilter and setElement did not compose in one array");
			payload.Should().NotContain("will apply the permission change to EVERY record of the new object",
				because: "the PACKAGE raises its own retarget notice, and this guard previously matched only "
					+ "clio's wording - so the notice could assert the element ends unbounded, in the very batch "
					+ "shape every surface prescribes, while this test stayed green. Two surfaces disagreeing "
					+ "inside one response is the thing to catch, not one of them");
		}
	}

	[Test]
	[Description("A clearFilter-only batch carries no accessRights block, so every block-shaped check skips it - yet clearing the filter moves the element from narrowing to acting on EVERY record of its object. Asserts the record-filter warning actually reaches the caller over the real MCP path, which is the one path a unit test cannot prove.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process clearFilter-only batch still warns about the widened element")]
	public async Task ModifyBusinessProcess_Should_WarnOnAClearFilterOnlyBatch() {
		// Arrange - build, then configure the element WITH a filter so there is one to clear.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpClearFilterWarnE2e{Guid.NewGuid():N}";
		CallToolResult built = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildBareAccessRightsDescriptor(processName)
		});
		RequireBareElementCreated(built);
		await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildAccessRightsSetElementOperations()
		});

		// Act - clearFilter ALONE. No block in the payload at all.
		CallToolResult cleared = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "clearFilter", "elementName": "GrantRights1" } ]"""
		});

		// Assert
		cleared.IsError.Should().NotBeTrue(because: "clearFilter must apply without a transport error");
		JsonSerializer.Serialize(cleared).Should().Contain("EVERY record of the target object",
			because: "this batch left the element acting on every record of its object, and it carries no block, "
				+ "so the filter-state check is the ONLY thing that speaks - a silent success here is exactly "
				+ "the gap the guard was widened to close");
	}

	// Same shape as the create fixture's: the described graph arrives as the Info log-message value inside the
	// clio command envelope, so a test can assert element fields instead of substring-matching the escaped payload.
	private static DescribeProcessResult ParseDescribeGraph(CallToolResult describeResult) {
		CommandExecutionEnvelope envelope = McpCommandExecutionParser.Extract(describeResult);
		string graphJson = envelope.Output!
			.Select(message => message.Value)
			.First(value => !string.IsNullOrWhiteSpace(value) && value!.TrimStart().StartsWith("{", StringComparison.Ordinal))!;
		return JsonSerializer.Deserialize<DescribeProcessResult>(graphJson,
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
	}

	[Test]
	[Description("setFlowResults writes an activity-result SELECTION, describe reads it back, and THEN the "
		+ "build path's flows[].results is exercised on a second process - in that order, because the order is "
		+ "what makes the version gate work.\n"
		+ "The gate cannot come from the build path, which was the first thing tried here and was wrong. An "
		+ "older server DROPS flows[].results (unknown DataMembers are discarded, measured), leaving "
		+ "kind:'conditional' with no condition - and FlowKindRules.EnsureConditionMatchesKind on the old "
		+ "package throws 'requires a non-empty condition'. So a descriptor declaring the selection does not "
		+ "merely lose it there, it fails the BUILD, and every sandbox today is old because nothing is "
		+ "rebundled yet.\n"
		+ "So the gate is setFlowResults itself, and the asymmetry is what carries it: an old package has "
		+ "neither the operation nor the field, so the operation being ACCEPTED proves the package is current "
		+ "while the field being absent proves nothing. Once accepted, the build-path case needs no gate of "
		+ "its own and its failure is a real failure.\n"
		+ "KNOWN RESIDUAL, stated rather than claimed closed: a regression that unregistered "
		+ "SetFlowResultsOperation on a CURRENT package answers the same unknown-operation refusal as an old "
		+ "one, and is Ignored. Separating those needs a package-version read this suite has no helper for.")]
	[AllureTag(ToolName)]
	[AllureName("setFlowResults writes a selection, then the build path declares one")]
	public async Task ModifyBusinessProcess_Should_WriteAnActivityResultSelection() {
		// Arrange - an Approval element, the one source whose result set is never empty by configuration.
		// Its flows are declared PLAIN: a descriptor carrying the selection cannot be built on the packages
		// this test still has to run against, which is the whole reason the gate sits where it does.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpResultsE2e{Guid.NewGuid():N}";
		CallToolResult built = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildApprovalBranchDescriptor(processName, declareSelection: false)
		});
		built.IsError.Should().NotBeTrue(
			because: "this descriptor uses nothing newer than the approval element, so a build failure here is "
				+ "a real failure and never the version gate");

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[
				  { "op": "setFlowResults", "source": "Approve", "target": "EndOk",
				    "results": ["Positive"] }
				]
				"""
		});
		SkipWhenTheOperationIsUnknown(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "writing a result selection onto an Approval branch must complete without a transport error");

		DescribedFlow branch = await DescribeBranchAsync(context, processName, "Approve", "EndOk");
		branch.Results.Should().Equal(new[] { "Positive" },
			because: "a selection has to read back as the captions it was written with, or a caller cannot "
				+ "verify, diff or preserve it");
		branch.ResultsActivity.Should().Be("Approve",
			because: "the read names the element whose results these are rather than leaving it assumed");
		branch.BranchesOnActivityResult.Should().BeTrue(
			because: "the flag and the values have to agree");

		// The BUILD path, now that the operation above has proved this package carries the surface. It is the
		// route the tool description tells callers to prefer - the two-step one leaves a window in which the
		// process is saved carrying a connector the designer already marks invalid - and it had no end-to-end
		// coverage at all. No gate here: a failure is a failure.
		string declaredName = $"UsrClioBpResultsBuildE2e{Guid.NewGuid():N}";
		CallToolResult declared = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildApprovalBranchDescriptor(declaredName, declareSelection: true)
		});
		declared.IsError.Should().NotBeTrue(
			because: "flows[].results is a build-path field on a package that has just accepted the equivalent "
				+ "operation, so a refusal here is the build wire and not the version");
		DescribedFlow declaredBranch = await DescribeBranchAsync(context, declaredName, "Approve", "EndNo");
		declaredBranch.Results.Should().Equal(new[] { "Negative" },
			because: "a selection declared WHERE THE FLOW IS has to reach the graph, which the modify path "
				+ "above cannot show - they are different wires into the same builder");
	}

	[Test]
	[Description("Over the real MCP path, setFlowResults writes a result selection onto a connector leaving an openEditPage element with a results-by-column list, describe reads it back as a result selection, and setFlowCondition on a sibling connector of the same element is refused with a pointer to setFlowResults. The results are the rows of the column's lookup, enumerated by the platform's own user task, so only a stand proves the captions map to stored results.")]
	[AllureTag(ToolName)]
	[AllureName("setFlowResults branches on openEditPage results; setFlowCondition is refused there")]
	public async Task ModifyBusinessProcess_Should_BranchOnOpenEditPageResults_ThroughSetFlowResults() {
		// Arrange - both connectors declared PLAIN, so every decision on them is made by the operations below.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageResultsModE2e{Guid.NewGuid():N}";
		// Built here rather than through CreateProcessAsync, so an outdated sandbox package is reported as such
		// instead of as a failed arrange.
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageResultBranchDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(SerializeToolText(created), "1.6.6.299");
		ShouldHaveBuilt(created, $"the arrange must actually create '{processName}', or the test measures nothing");

		try {
			// Act
			await ModifyExpectingSuccessAsync(context, processName, """
				[
				  { "op": "setFlowResults", "source": "OpenPage1", "target": "EndAB", "results": ["A", "B"] }
				]
				""");
			CallToolResult formula = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = """
					[
					  { "op": "setFlowCondition", "source": "OpenPage1", "target": "EndC", "condition": "1 > 0" }
					]
					"""
			});

			// Assert
			DescribedFlow branch = await DescribeBranchAsync(context, processName, "OpenPage1", "EndAB");
			branch.Results.Should().Equal(new[] { "A", "B" },
				because: "the selection reads back as the captions it was written with");
			branch.Kind.Should().Be("conditional",
				because: "writing a selection turns the plain connector into a conditional one");
			branch.BranchesOnActivityResult.Should().BeTrue(
				because: "the designer opens this connector as a checkbox list of results, not a formula field");
			branch.ResultsActivity.Should().Be("OpenPage1",
				because: "the results belong to the Open edit page the connector leaves");
			branch.Condition.Should().BeNull(because: "a selected branch carries no formula");

			ShouldBeRefused(formula,
				"a formula on a result-deciding connector would be stored where the designer cannot show it");
			LogText(formula).Should().Contain("Pass 'results' instead",
				because: "the refusal has to send the caller to the selection dialect this connector takes");
			LogText(formula).Should().Contain("'A', 'B', 'C', 'D'",
				because: "the refusal lists the results the element offers, which are the rows of the column's lookup");
			DescribedFlow untouched = await DescribeBranchAsync(context, processName, "OpenPage1", "EndC");
			untouched.Condition.Should().BeNull(because: "the refused formula must not have been written");
			untouched.Results.Should().BeNull(because: "the refused edit must leave the sibling connector unchanged");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	// An Open edit page deciding on AccountCategory, whose lookup ships four rows in CrtBase - A, B, C and D - captioned
	// identically in every shipped culture. Owner would offer every contact on the stand instead.
	private static string BuildOpenEditPageResultBranchDescriptor(string processName) => $$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio e2e Open edit page result branches",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Categorise the account",
		      "openEditPage": {
		        "page": "AccountPageV2",
		        "editMode": "add",
		        "recommendation": "Pick the account category",
		        "resultsByColumn": { "column": "AccountCategory" }
		      } },
		    { "name": "EndAB", "type": "endEvent" },
		    { "name": "EndC", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndAB" },
		    { "source": "OpenPage1", "target": "EndC" }
		  ]
		}
		""";

	// The version gate, and it is a NEGATIVE one - see the test's Description for what that does and does not
	// establish. It sits after a successful build deliberately: on a process that failed to build, the
	// operation is refused for not finding the process and this would never match. Read from the envelope's exit
	// code and the server's log: IsError is the transport's flag, which a refused operation never sets.
	private static void SkipWhenTheOperationIsUnknown(CallToolResult result) {
		string modifyLog = LogText(result);
		if (McpCommandExecutionParser.Extract(result).ExitCode != 0
				&& (modifyLog.Contains("not supported", StringComparison.OrdinalIgnoreCase)
					|| modifyLog.Contains("Unknown operation", StringComparison.OrdinalIgnoreCase))) {
			ProcessDesignerE2ESupport.IgnoreUnlessProcessBuilderIsRequired(
				"The sandbox's deployed CrtProcessBuilder does not offer setFlowResults, so it predates "
				+ "1.6.2.18; the rebundle and a deploy are what make this test meaningful.");
		}
	}

	// Describes the process and returns the branch between the named elements.
	private static async Task<DescribedFlow> DescribeBranchAsync(ArrangeContext context, string processName,
			string source, string target) {
		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
			new Dictionary<string, object?> {
				["mode"] = "full",
				["environment-name"] = context.EnvironmentName, ["process-name"] = processName
			}));
		return described.Flows.Single(f => f.Source == source && f.Target == target);
	}

	/// <summary>
	/// An Approval branching two ways - the shape the selection dialect is for. With
	/// <paramref name="declareSelection"/> the second arm declares its selection on the BUILD path, which an
	/// older package cannot build at all: it drops the unknown field and then refuses the conditional kind for
	/// having no condition. Only call it that way behind the gate.
	/// </summary>
	private static string BuildApprovalBranchDescriptor(string processName, bool declareSelection) => $$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio e2e activity-result selection",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Approve", "type": "approval", "caption": "Approve order" },
		    { "name": "EndOk", "type": "endEvent" },
		    { "name": "EndNo", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Approve" },
		    { "source": "Approve", "target": "EndOk" },
		    { "source": "Approve", "target": "EndNo"{{(declareSelection ? ", \"kind\": \"conditional\", \"results\": [\"Negative\"]" : string.Empty)}} }
		  ]
		}
		""";

	// The gate, in one place so both tests read the same way, named for what it does on every path: the bare
	// element has to exist before the modify path is exercised. A CrtProcessBuilder predating the element rejects
	// the element TYPE outright, before anything this fixture is about, so such an environment can exercise
	// neither direction. It is Ignored rather than failed - but named, so an ignored run is not mistaken for
	// coverage: the rebundle is the follow-up that makes these two tests meaningful. The process-designer lane,
	// which installs the bundled package itself, fails it instead (McpE2E:RequireProcessBuilder).
	// Matched on the package's OWN refusal text (ProcessElementFactory: "Element type '<type>' is not supported
	// yet" on an older package, "... is not supported by this builder" on a newer one - one "is not supported" match
	// covers both), as the create fixture does, not on "the create failed somehow": a bare exit-code gate would report a
	// malformed descriptor, an auth failure or a regression in this very block as the package predating the
	// element, and on the lane that text is the failure text, which sends triage to a rebundle. The signal is the
	// envelope's exit code, as ShouldHaveBuilt reads it: IsError is the transport's flag, which a refused command
	// never sets. Every other outcome fails right here, with the server's log in the message.
	private static void RequireBareElementCreated(CallToolResult built) {
		string createLog = LogText(built);
		bool elementTypeRejected = McpCommandExecutionParser.Extract(built).ExitCode != 0
			&& createLog.Contains("is not supported")
			&& createLog.Contains("changeAccessRights");
		if (elementTypeRejected) {
			ProcessDesignerE2ESupport.IgnoreUnlessProcessBuilderIsRequired(
				"The sandbox's deployed CrtProcessBuilder does not accept a 'changeAccessRights' element type, so "
				+ "the accessRights block never reaches the read-back guard. The package has to come from a source "
				+ "tree that CONTAINS the element; the version precondition cannot tell, because a package can report "
				+ "a version at or above the floor and still lack the element. On this stand the modify path is "
				+ "unverified end to end.");
		}
		ShouldHaveBuilt(built,
			"the arrange create of the bare Change access rights element has to land before the modify path is exercised");
	}

	// A Change access rights element with NO accessRights block yet: the modify path configures it. Kept separate
	// from the create fixture's descriptor so a change there cannot silently alter what this fixture edits.
	private static string BuildBareAccessRightsDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Modify AccessRights E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "GrantRights1", "type": "changeAccessRights", "caption": "Grant rights" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "GrantRights1" },
		    { "source": "GrantRights1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "ContactIdParameter", "type": "Guid", "direction": "In", "caption": "Contact Id" }
		  ]
		}
		""";


	[Test]
	[Description("Over the real MCP path, setElement reconfigures an existing openEditPage element IN PLACE, and the two DESTRUCTIVE changes are guarded: switching editMode without the new mode's payload is REFUSED, while supplying it succeeds AND clears the branch being left. The clearing matters beyond tidiness - the runtime applies stored pre-filled values in either mode, so a leftover set would be live configuration nobody asked for, and only a real server can prove it is gone.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setElement guards an openEditPage mode switch and clears the old branch")]
	public async Task ModifyBusinessProcess_Should_GuardOpenEditPageModeSwitch_AndClearOldBranch() {
		// Arrange - an edit-mode element opening a fixed record, so the switch to add mode has a branch to clear.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageSetElementE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildOpenEditPageEditModeDescriptor(processName));

		// Act 1 - switch the mode with NO replacement payload.
		CallToolResult refused = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildOpenEditPageModeSwitchOperations(withDefaultValues: false)
		});

		// Assert 1
		string refusedJson = JsonSerializer.Serialize(refused);
		// Matched WITHOUT apostrophes: the tool envelope escapes them as \u0027, so a quoted fragment never matches
		// however right the message is.
		refusedJson.Should().Contain("defaultValues",
			because: "the stored record belongs to the mode being left, so the new mode's payload must arrive with the "
				+ "switch - and the refusal has to name the field the caller is missing");
		refusedJson.Should().Contain("clears the branch being left",
			because: "the refusal must also say WHY the payload is required, not only which field");
		ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}))
			.Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!.EditMode.Should().Be("edit",
				because: "a refused update must leave the element exactly as it was, not half-switched");

		// Act 2 - the same switch WITH the replacement payload. Through the helper that asserts the success LINE:
		// on a test whose whole purpose is to prove a guard, the server's refusal text is the only diagnostic that
		// matters, and an IsError-only gate cannot fail for a refusal - it would fail three lines later on a state
		// mismatch instead.
		await ModifyExpectingSuccessAsync(context, processName,
			BuildOpenEditPageModeSwitchOperations(withDefaultValues: true));

		// Assert 2
		DescribedOpenEditPage block = ParseDescribeResult(
				await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = processName
				}))
			.Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!;
		block.EditMode.Should().Be("add", because: "the requested mode is now stored");
		block.DefaultValues.Should().NotBeNullOrEmpty(because: "the replacement payload was written");
		block.RecordId.Should().BeNull(
			because: "the branch being left is CLEARED - a leftover record from edit mode would be configuration "
				+ "nobody asked for, and the runtime does not ignore it");
	}


	[Test]
	[Description("Over the real MCP path, setElement with an EMPTY defaultValues array REMOVES every pre-filled value from an openEditPage element, and describe confirms the set is gone. Only a real server proves this: the values are stored through the platform's own packer, so 'cleared' has to be verified as the packer's absence rather than as an empty local object - and the runtime applies whatever stays stored, so a set that survives is live configuration nobody asked for.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process clears an openEditPage element's pre-filled values")]
	public async Task ModifyBusinessProcess_Should_ClearOpenEditPageDefaultValues_WhenEmptyArraySupplied() {
		// Arrange - an add-mode element that really carries a pre-filled value
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageClearE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildOpenEditPageAddModeDescriptor(processName));
		DescribedOpenEditPage before = ParseDescribeResult(
				await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = processName
				}))
			.Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!;
		before.DefaultValues.Should().NotBeNullOrEmpty(
			because: "the arrange step must really have stored a value for the clearing to prove anything");

		// Act
		CallToolResult applied = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
			[
			  { "op": "setElement", "elementName": "OpenPage1",
			    "elementUpdate": { "openEditPage": { "defaultValues": [] } } }
			]
			"""
		});

		// Assert
		SerializeToolText(applied).Should().Contain("edited (",
			because: "an empty array is a valid request - it is the only way to empty the block - and a refusal must "
				+ "not be readable as success: clio-run reports a refused edit with exit-code 1 INSIDE the payload "
				+ "while isError stays null");
		DescribedOpenEditPage after = ParseDescribeResult(
				await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = processName
				}))
			.Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!;
		after.DefaultValues.Should().BeNullOrEmpty(
			because: "the stored set must be GONE on the server, not merely absent from the request - the runtime "
				+ "applies whatever stays stored, in either editing mode");
		after.EditMode.Should().Be("add",
			because: "clearing the values must not disturb the rest of the configuration");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process stores a record type that is NOT the first one the page is registered for, and setElement naming the same page again keeps it. Before CrtProcessBuilder 1.6.6.322 the create was refused and the edit put the first type back with no warning, so the step could create records of another type. Only a real server proves it: the types come from the page registrations of the environment, which the unit tests substitute.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process keeps the record type of an openEditPage element")]
	public async Task ModifyBusinessProcess_Should_KeepOpenEditPageRecordType_WhenSamePageNamedAgain() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageTypeE2e{Guid.NewGuid():N}";
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageRecordTypeDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(SerializeToolText(created), "1.6.6.322");
		SerializeToolText(created).Should().Contain("created (UId:",
			because: "recordType names any type the page is registered for, not only the first one");

		try {
			DescribedOpenEditPage before = (await DescribeSchemaReferenceProcessAsync(context, processName))
				.Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!;

			// Act
			await ModifyExpectingSuccessAsync(context, processName, """
			[
			  { "op": "setElement", "elementName": "OpenPage1",
			    "elementUpdate": { "openEditPage": { "page": "ActivityPageV2" } } }
			]
			""");

			// Assert
			DescribedOpenEditPage after = (await DescribeSchemaReferenceProcessAsync(context, processName))
				.Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!;
			before.PageTypeUId.Should().BeEquivalentTo(CallActivityTypeId,
				because: "the create stored the type the descriptor named");
			after.PageTypeUId.Should().BeEquivalentTo(CallActivityTypeId,
				because: "a step that keeps its page keeps its record type - the first type of the page is Task");
			after.Page.Should().Be("ActivityPageV2", because: "the edit named the page the step already had");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	/// <summary>
	/// "Call" - a base-seed ActivityType row. The base product registers ActivityPageV2 for Task first and for Call
	/// second, so Call is a type the page serves and not the one a step gets by default.
	/// </summary>
	private const string CallActivityTypeId = "e1831dec-cfc0-df11-b00f-001d60e938c6";

	private static string BuildOpenEditPageRecordTypeDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Record Type E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Log the call",
		      "openEditPage": {
		        "page": "ActivityPageV2",
		        "recordType": "{{CallActivityTypeId}}",
		        "editMode": "add",
		        "recommendation": "Log the call"
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// An add-mode element carrying one pre-filled value, the starting state for the clearing test.
	private static string BuildOpenEditPageAddModeDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Clear E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Fill in the account",
		      "openEditPage": {
		        "page": "AccountPageV2",
		        "editMode": "add",
		        "recommendation": "Fill in the account details",
		        "defaultValues": [ { "column": "Address", "value": "ClioClearProbe" } ]
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// setElement + setFilter in ONE array: the composition the tool description prescribes after a retarget, and
	// the shape whose warning behaviour the modify guard is responsible for.
	private static string BuildAccessRightsSetElementOperations() =>
		"""
		[
		  { "op": "setElement", "elementName": "GrantRights1",
		    "elementUpdate": { "accessRights": {
		      "object": "Contact",
		      "add": [ { "operations": [ "read" ], "level": "permit",
		                 "grantee": { "type": "role", "role": "All employees" } } ] } } },
		  { "op": "setFilter", "elementName": "GrantRights1",
		    "filter": { "object": "Contact", "conditions": [
		      { "column": "Id", "comparison": "equal", "processParameter": "ContactIdParameter" } ] } }
		]
		""";


	[Test]
	[Description("Over the real MCP path, setElement REPLACES an openEditPage element's performer in place: a user assignment becomes a ROLE named by name. Only a real environment proves this end - the role name resolves against SysAdminUnit, and a role performer needs a RoleId parameter the user-task schema does not declare, so the element has to GROW it on an already-saved element rather than at create.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process replaces an openEditPage performer with a role")]
	public async Task ModifyBusinessProcess_Should_ReplaceOpenEditPagePerformer_WithRole() {
		// Arrange - an element already assigned to a user, so the change is a REPLACEMENT, not a first write.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPagePerformerSetE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildOpenEditPageSetElementDescriptor(processName, performerType: "user"));

		// Act
		await ModifyExpectingSuccessAsync(context, processName, """
			[
			  { "op": "setElement", "elementName": "OpenPage1",
			    "elementUpdate": { "openEditPage": {
			      "performer": { "type": "role", "role": "All employees", "showPage": false } } } }
			]
			""");

		// Assert - the helper already refused to read a refusal as success.
		DescribedPerformer performer = ReadOpenEditPage(
			await DescribeAsync(context, processName)).Performer!;
		performer.Type.Should().Be("role",
			because: "the supplied block REPLACES the assignment - a stale 'user' here would mean the element kept an "
				+ "assignment the caller overwrote");
		performer.RoleDisplay.Should().Be("All employees",
			because: "the name the caller used is kept as the display value, so a human opening the element sees a "
				+ "role name rather than a GUID");
		performer.Role.Should().NotBeNullOrWhiteSpace(
			because: "the macro must be written on the dynamically CREATED RoleId parameter - an empty read would mean "
				+ "the parameter was never added to the saved element");
		performer.ShowPage.Should().BeFalse(
			because: "the block carried showPage:false, which must win over the true written at create");
	}

	[Test]
	[Description("Over the real MCP path, setElement updates ONE Log activity interval and leaves the others stored. This is the partial-update contract where it matters most: each interval is two independent platform parameters, so the test proves both that the untouched interval survived AND that the touched one landed with its unit - a number stored without its period would read back with a null unit rather than failing.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process updates one Log activity interval and keeps the rest")]
	public async Task ModifyBusinessProcess_Should_UpdateOneLogActivityInterval_AndKeepTheRest() {
		// Arrange - an element logging an activity with a duration and the calendar flag already stored.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageActivitySetE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildOpenEditPageSetElementDescriptor(processName, withLogActivity: true));

		// Act - change the reminder only.
		await ModifyExpectingSuccessAsync(context, processName, """
			[
			  { "op": "setElement", "elementName": "OpenPage1",
			    "elementUpdate": { "openEditPage": {
			      "logActivity": { "remindIn": { "value": 3, "unit": "days" } } } } }
			]
			""");

		// Assert
		DescribedOpenEditPageLogActivity activity = ReadOpenEditPage(
			await DescribeAsync(context, processName)).LogActivity!;
		activity.RemindIn!.Value.Should().Be(3, because: "the requested amount reached the server");
		activity.RemindIn.Unit.Should().Be("days",
			because: "the PERIOD member landed too - a null unit here would mean the number was stored alone and is "
				+ "measured in whatever the schema default left behind");
		activity.Duration!.Value.Should().Be(20,
			because: "an omitted interval must keep its stored value; a partial update that wiped it would be silent "
				+ "loss - the panel would still show a duration, from the schema default");
		activity.Duration.Unit.Should().Be("minutes", because: "and keep its unit with it");
		activity.ShowInCalendar.Should().BeTrue(
			because: "an omitted flag is left alone, exactly like the untouched interval");
	}

	[Test]
	[Description("Over the real MCP path, setElement turns an openEditPage element's results-by-column list ON against a real lookup column and then OFF again. The OFF half is the one a stand has to prove: the designer clears that field with the literal string 'null', and the read-back has to report 'no column' rather than a column named null.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process enables then disables an openEditPage results-by-column list")]
	public async Task ModifyBusinessProcess_Should_EnableThenDisableOpenEditPageResultsByColumn() {
		// Arrange - an element with no results list at all, so enabling it is a first write.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageResultsSetE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildOpenEditPageSetElementDescriptor(processName));

		// Act 1 - enable it on the saved element.
		await ModifyExpectingSuccessAsync(context, processName, """
			[
			  { "op": "setElement", "elementName": "OpenPage1",
			    "elementUpdate": { "openEditPage": { "resultsByColumn": { "column": "Owner" } } } }
			]
			""");

		// Assert 1 - enabling an object-bound block on an existing element must NOT require the page back.
		DescribedOpenEditPageResultsByColumn after = ReadOpenEditPage(
			await DescribeAsync(context, processName)).ResultsByColumn!;
		after.Enabled.Should().BeTrue(because: "naming a column turns the list on");
		after.Column.Should().Be("Owner",
			because: "the stored UId resolved back to the column name, which is what proves the write used the "
				+ "platform's column identifier rather than the name");

		// Act 2 - turn it off.
		await ModifyExpectingSuccessAsync(context, processName, """
			[
			  { "op": "setElement", "elementName": "OpenPage1",
			    "elementUpdate": { "openEditPage": { "resultsByColumn": { "enabled": false } } } }
			]
			""");

		// Assert 2
		DescribedOpenEditPageResultsByColumn cleared = ReadOpenEditPage(
			await DescribeAsync(context, processName)).ResultsByColumn!;
		cleared.Enabled.Should().BeFalse(because: "the explicit off is stored, not left to a default");
		cleared.Column.Should().BeNull(
			because: "the designer's cleared marker is the literal string 'null', and reading it as a column named "
				+ "'null' would be worse than reporting no column");
		cleared.ColumnUId.Should().BeNull(
			because: "no UId remains stored - which is what distinguishes a cleared list from a column that merely "
				+ "does not resolve here");
	}

	// Reads the single Open edit page element out of a describe result, so each assertion above stays about the block
	// rather than about walking the graph.
	private static DescribedOpenEditPage ReadOpenEditPage(CallToolResult describeResult) =>
		ParseDescribeResult(describeResult).Elements.Single(element => element.Name == "OpenPage1").OpenEditPage!;

	private static async Task<CallToolResult> DescribeAsync(ArrangeContext context, string processName) =>
		await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["mode"] = "full",
			["process-name"] = processName
		});

	// The "already configured" starting state every setElement case above edits: an add-mode element whose
	// performer and Log activity block are optional. Deliberately NOT named ...AddModeDescriptor - that name
	// is taken by the clearing test's builder, and an overload pair would silently route a one-argument call
	// to the other one.
	private static string BuildOpenEditPageSetElementDescriptor(string processName, string? performerType = null,
			bool withLogActivity = false) {
		string performer = performerType == null
			? string.Empty
			: $$""", "performer": { "type": "{{performerType}}" }""";
		string logActivity = withLogActivity
			? """, "logActivity": { "duration": { "value": 20, "unit": "minutes" }, "showInCalendar": true }"""
			: string.Empty;
		return $$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page setElement E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Fill in the account",
		      "openEditPage": {
		        "page": "AccountPageV2",
		        "editMode": "add",
		        "recommendation": "Fill in the account details"{{performer}}{{logActivity}}
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";
	}

	// An edit-mode Open edit page element opening a fixed record, used as the starting state for the mode switch.
	private static string BuildOpenEditPageEditModeDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page setElement E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Review the account",
		      "openEditPage": {
		        "page": "AccountPageV2",
		        "editMode": "edit",
		        "recommendation": "Review the account",
		        "recordId": { "value": "e308b781-3c5b-4ecb-89ef-5c1ed4da488e" }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// The same mode switch with and without the replacement payload the guard requires.
	private static string BuildOpenEditPageModeSwitchOperations(bool withDefaultValues) {
		string payload = withDefaultValues
			? """, "defaultValues": [ { "column": "Address", "value": "ClioSetElementProbe" } ]"""
			: string.Empty;
		return $$"""
		[
		  { "op": "setElement", "elementName": "OpenPage1",
		    "elementUpdate": { "openEditPage": { "editMode": "add"{{payload}} } } }
		]
		""";
	}

	private static string BuildSignalStartDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP SetFilter E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart", "signal": { "entity": "Contact", "on": "modified" } },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	private static string BuildSetFilterOperations() =>
		"""
		[
		  { "op": "setFilter", "elementName": "SignalStart1",
		    "filter": { "object": "Contact", "logicalOperation": "and",
		      "conditions": [ { "column": "Name", "comparison": "contains", "value": "ClioModifyFilterProbe" } ] } }
		]
		""";

	private static string BuildClearFilterOperations() =>
		"""
		[
		  { "op": "clearFilter", "elementName": "SignalStart1" }
		]
		""";

	// Two Read data elements over Contact: ReadContact filtered by a Guid process parameter, ReadSame by one column of
	// ReadContact's record. The structured sources write the bare meta paths describe then reports as expressions.
	private static string BuildReadByParameterDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP filter expression E2E",
		  "packageName": "Custom",
		  "parameters": [ { "name": "ContactId", "type": "Guid", "direction": "In", "caption": "Contact id" } ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "ReadContact", "type": "readData", "readData": { "source": "Contact" },
		      "filter": { "object": "Contact",
		        "conditions": [ { "column": "Id", "comparison": "equal", "processParameter": "ContactId" } ] } },
		    { "name": "ReadSame", "type": "readData", "readData": { "source": "Contact" },
		      "filter": { "object": "Contact",
		        "conditions": [ { "column": "Id", "comparison": "equal",
		          "elementParameter": { "elementName": "ReadContact", "parameter": "ResultEntity", "column": "Id" } } ] } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "ReadContact" },
		    { "source": "ReadContact", "target": "ReadSame" },
		    { "source": "ReadSame", "target": "EndEvent1" }
		  ]
		}
		""";

	// Serialized rather than interpolated: the expression is caller data and must be JSON-escaped.
	private static string BuildSetFilterExpressionOperations(string elementName, string expression) =>
		JsonSerializer.Serialize(new object[] {
			new {
				op = "setFilter", elementName,
				filter = new {
					@object = "Contact", logicalOperation = "and",
					conditions = new[] { new { column = "Id", comparison = "equal", expression } }
				}
			}
		});

	// clearFilter, then setFilter with the expression, in ONE atomic batch: the stored filter can only be the one the
	// expression built, so a server that accepted the call but ignored the expression would read back no filter.
	private static string BuildReplaceFilterWithExpressionOperations(string elementName, string expression) =>
		JsonSerializer.Serialize(new object[] {
			new { op = "clearFilter", elementName },
			new {
				op = "setFilter", elementName,
				filter = new {
					@object = "Contact", logicalOperation = "and",
					conditions = new[] { new { column = "Id", comparison = "equal", expression } }
				}
			}
		});

	private static async Task<string> ReadFilterExpressionAsync(ArrangeContext context, string processName,
			string elementName) =>
		ParseDescribeResult(await CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
				["mode"] = "full",
				["environment-name"] = context.EnvironmentName, ["process-name"] = processName
			}))
			.Elements.Single(element => element.Name == elementName)
			.Filter.Conditions.Single().Expression;

	// setSignal restricting the existing signalStart to a tracked-change column (Contact.Name, a base column on every
	// stand). setSignal resolves the name to a column UId in place; describe decodes it back — proving the tracked
	// column round-trips through the setSignal op, not merely that the signal still exists.
	private static string BuildSetSignalColumnsOperations() =>
		"""
		[
		  { "op": "setSignal", "elementName": "SignalStart1",
		    "signal": { "on": "modified", "changedColumns": ["Name"] } }
		]
		""";

	[Test]
	[Description("Over the real MCP path, modify-business-process setElement switches an existing element's useBackgroundMode IN PLACE (off on a signalStart whose kind default is on, then back on), and describe reports the change — the element-level equivalent of toggling the checkbox on an existing element in the visual designer.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setElement toggles useBackgroundMode on an existing element")]
	public async Task ModifyBusinessProcess_Should_ToggleElementBackgroundMode() {
		// Arrange — a signal-start process; the signalStart kind defaults to background mode.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSetElementE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSignalStartDescriptor(processName)
		});

		// Act 1 — switch background mode OFF on the existing element.
		CallToolResult offResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetElementBackgroundModeOperations(enabled: false)
		});

		// Assert 1
		offResult.IsError.Should().NotBeTrue(
			because: "setElement on an existing element must apply without a transport error");
		ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}))
			.Elements.Single(element => element.Name == "SignalStart1").UseBackgroundMode.Should().BeFalse(
				because: "setElement turned background mode off on the existing signal start and the change persisted");

		// Act 2 — switch it back ON, proving the field is fully changeable, not one-way.
		CallToolResult onResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetElementBackgroundModeOperations(enabled: true)
		});

		// Assert 2
		onResult.IsError.Should().NotBeTrue(because: "the reverse setElement must apply too");
		ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}))
			.Elements.Single(element => element.Name == "SignalStart1").UseBackgroundMode.Should().BeTrue(
				because: "background mode is switchable both ways on an existing element");
	}

	// setElement toggling the element-level useBackgroundMode on the existing signal start.
	private static string BuildSetElementBackgroundModeOperations(bool enabled) =>
		$$"""
		[
		  { "op": "setElement", "elementName": "SignalStart1",
		    "elementUpdate": { "useBackgroundMode": {{(enabled ? "true" : "false")}} } }
		]
		""";

	// setSignal with NO changedColumns clears column tracking, so the signal fires on any change again.
	private static string BuildClearSignalColumnsOperations() =>
		"""
		[
		  { "op": "setSignal", "elementName": "SignalStart1",
		    "signal": { "on": "modified" } }
		]
		""";

	// A date-only equal on Contact.CreatedOn (a base DateTime column on every stand). The server sets
	// trimDateTimeParameterToDate so the whole day matches; describe must read the value back as the bare date.
	private static string BuildSetDateOnlyFilterOperations() =>
		"""
		[
		  { "op": "setFilter", "elementName": "SignalStart1",
		    "filter": { "object": "Contact", "logicalOperation": "and",
		      "conditions": [ { "column": "CreatedOn", "comparison": "equal", "value": "2026-05-01" } ] } }
		]
		""";

	// A signal-start process carrying a process parameter — the base for the negative test that a signalStart filter
	// may NOT reference a parameter. The parameter exists so the rejection is unambiguously the signalStart
	// restriction, not an unresolved parameter name.
	private static string BuildSignalStartWithParameterDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP SignalRef E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart", "signal": { "entity": "Contact", "on": "modified" } },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "NameFilter", "type": "Text", "direction": "In", "caption": "Name filter" }
		  ]
		}
		""";

	// A signalStart setFilter whose right-hand side is a process parameter — not allowed on a signalStart (evaluated
	// before a process instance exists); the server's FilterParameterGuard rejects it.
	private static string BuildSignalStartParameterReferenceFilterOperations() =>
		"""
		[
		  { "op": "setFilter", "elementName": "SignalStart1",
		    "filter": { "object": "Contact", "logicalOperation": "and",
		      "conditions": [ { "column": "Name", "comparison": "equal", "processParameter": "NameFilter" } ] } }
		]
		""";

	[Test]
	[Description("Over the real MCP path, setFlowCondition turns an existing plain flow into a conditional one and the condition reads back through describe. Unit tests cannot reach this: the platform's SaveSchema is non-virtual, so persisting the re-kinded flow and reading it back is only provable against a real server.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process sets a flow condition that reads back")]
	public async Task ModifyBusinessProcess_Should_SetFlowCondition_ThatReadsBack() {
		// Arrange - a linear start -> script task -> end process, whose task->end flow is a plain sequence flow.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFlowCondE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildFormulaBranchDescriptor(processName));

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetFlowConditionOperations("1 == 1")
		});

		// Assert
		ShouldHaveLanded(callResult, "setting a condition on an existing flow is a supported edit; no gateway is "
			+ "needed, the platform synthesizes one for a conditional flow whose source is an activity");
		DescribedFlow branch = await ReadFlowAsync(context, processName, "task1", "EndEvent1");
		branch.Kind.Should().Be("conditional",
			because: "the flow must be re-kinded to a real conditional flow, not merely carry the condition text");
		branch.Condition.Should().Be("1 == 1",
			because: "the condition has to survive the save AND clio's own re-serialize - DescribedFlow has no "
				+ "typed property, and a caller reads it by NAME - the extension-data bag added later carries an "
				+ "undeclared field but does not make it addressable, so a missing property still costs the "
				+ "caller the answer");
	}

	[Test]
	[Description("Over the real MCP path, a conditional flow reads back with branchesOnActivityResult present and FALSE. The field's whole purpose is to tell a caller that a branch's condition text will be ignored at run time, and a property lost in clio's re-serialize does not surface as an error, it surfaces as a flow that silently claims its condition is live - DescribedFlow has an extension-data bag now, which keeps an UNDECLARED field alive but does not make it addressable by name. The TRUE case cannot be arranged here: only the designer populates a flow's activity-result map, and setFlowCondition refuses to write a condition onto one, so it stays a manual case against a hand-authored process.")]
	[AllureTag(ToolName)]
	[AllureTag(DescribeToolName)]
	[AllureName("describe reports branchesOnActivityResult on a conditional flow")]
	public async Task ModifyBusinessProcess_Should_ReportBranchesOnActivityResult_OnAConditionalFlow() {
		// Arrange - the same linear process the condition round-trip uses, so the only new thing under test
		// is the field itself.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBranchFlagE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildFormulaBranchDescriptor(processName));
		await ModifyExpectingSuccessAsync(context, processName, BuildSetFlowConditionOperations("1 == 1"));

		// Act
		CallToolResult describeResult = await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			});

		// Assert
		string describeJson = JsonSerializer.Serialize(describeResult);
		describeJson.Should().Contain("branchesOnActivityResult",
			because: "the property has to reach the caller - a flow whose condition the platform ignores is "
				+ "indistinguishable from one it evaluates unless describe says so");
		DescribedFlow branch = await ReadFlowAsync(context, processName, "task1", "EndEvent1");
		branch.BranchesOnActivityResult.Should().BeFalse(
			because: "a condition written through setFlowCondition is a FORMULA branch; reporting it as "
				+ "result-driven would tell the caller its own condition will never be evaluated");
		branch.Condition.Should().Be("1 == 1",
			because: "the two fields are read from the same flow and both have to survive the round trip - "
				+ "asserting the flag alone would pass on a describe that dropped the condition");
	}

	[Test]
	[Description("Over the real MCP path, an unrecognised macro family is REFUSED by the platform's own pre-save validation. This test asserted a WARNING until it was first run against a stand; the correction is the point, and it is also what removed the package's own accept-with-a-notice for such a family, since the notice was raised and then dropped on every shape anyone measured. Measured at 1.4.0.38 over three families - a fictional one and the two REAL ones the package deliberately did not allow-list, [#ColumnValue...#] and [#SamplingColumnValue...#] - all three refused with 'Process validation failed'; the same holds on a CONDITION, where [#Price#] > 100 is refused with 'Expression expected (at index 0)'. From 1.4.0.41 there is no package-side check on this path at all, so this test now asserts the only thing that ever refused. The Warning channel is real on other paths (see BuildProcessResponse.Warnings) but a macro family cannot demonstrate it on any shape.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses an unrecognised macro family at the platform gate")]
	public async Task ModifyBusinessProcess_Should_RefuseAnUnrecognisedMacroFamily_AtThePlatformGate() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpWarnE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			// The FORMULA-TARGET descriptor, which declares the Sum parameter the mapping below targets.
			// With the plain one this test arranged a mapping onto a parameter that does not exist, so the
			// operation was refused with "Process parameter 'Sum' was not found." before the macro-family
			// notice could be raised - a test that never reached the guard it names. It had never been run
			// against a stand, because this tier is not in CI.
			["descriptor"] = BuildFormulaTargetDescriptor(processName)
		});

		// Act - a macro family no converter resolves, on a MAPPING. The platform's pre-save validation is what
		// refuses it, and since 1.4.0.41 it is the only thing that looks at the expression at all.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildFormulaMappingOperations("[#UsrUnknownDialect.Something#]")
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("Process validation failed",
			because: "the refusal comes from the PLATFORM's pre-save validation, not from this package's "
				+ "validator - naming the phrase is what distinguishes the two, and an earlier version of this "
				+ "test asserted a Warning that no stand ever produced");
		callResultJson.Should().Contain("UsrUnknownDialect",
			because: "the refusal has to quote the expression, or the caller cannot see which macro the platform "
				+ "could not convert. It survives VERBATIM here for a reason worth knowing: the platform quotes "
				+ "the CONVERTED text, and an unrecognised family is exactly the text no converter touches - a "
				+ "fractional literal would come back as 1.5m and a parameter reference as the parameter name");
	}

	[Test]
	[Description("Over the real MCP path, an invalid condition is refused BY THE SERVER and nothing is written. This is the check that proves validation is server-side rather than a client-side convenience an agent could route around.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses an invalid flow condition")]
	public async Task ModifyBusinessProcess_Should_RefuseInvalidFlowCondition() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBadCondE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildFormulaBranchDescriptor(processName));

		// Act - references an identifier that does not exist in this process.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetFlowConditionOperations("NoSuchThing == 1")
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("NoSuchThing",
			because: "the refusal must NAME the offending identifier - that is what makes it actionable");
		callResultJson.Should().Contain("Formula value error",
			because: "the refusal has to come from the PLATFORM's formula validation and be recognisable as such. "
				+ "This assertion used to pin \"which does not exist\", the wording of the package's own "
				+ "unknown-identifier arm; that validator is gone, the platform writes 'Formula value error: "
				+ "Parameter \"NoSuchThing\" not found' instead, and pinning the platform's phrase is what keeps "
				+ "this from passing on a generic failure that never reached formula validation at all");
		callResultJson.Should().Contain("not found",
			because: "the ARM has to be pinned, not just the identifier: every platform formula refusal carries "
				+ "the expression text, so the identifier alone would be present whichever fault ran, and only the "
				+ "unknown-identifier arm says 'not found'");
		callResultJson.Should().Contain("write [#NoSuchThing#]",
			because: "clio adds the remedy after the platform's verdict: a bare process parameter is written [#Name#] "
				+ "(APD-21134)");
		int usableNames = callResultJson.IndexOf(Clio.Command.ProcessModel.ProcessFormulaRefusal.UsableNamesSentence,
			StringComparison.Ordinal);
		usableNames.Should().BeGreaterThanOrEqualTo(0, because: "the refusal lists the names a formula can use");
		// The index sentence comes only when the server names the operation; when it does, it stays next to the
		// platform's verdict and clio's longer remedy follows it.
		int operationIndex = callResultJson.IndexOf("is the one that refused", StringComparison.Ordinal);
		if (operationIndex >= 0) {
			operationIndex.Should().BeLessThan(usableNames,
				because: "the operation index stays next to the platform's verdict, before clio's remedy");
		}
		DescribedFlow branch = await ReadFlowAsync(context, processName, "task1", "EndEvent1");
		branch.Kind.Should().Be("sequence",
			because: "a refused edit is atomic: the flow must be left exactly as it was, not half-converted");
		branch.Condition.Should().BeNull(
			because: "nothing may be stored when validation refused the condition");
	}

	[Test]
	[Description("Over the real MCP path, a condition whose parameter reference does not resolve is refused with a SENTENCE rather than with a serialised error object. Left to the platform, the flow-schema generator throws ProcessParameterValidateException carrying ProcessParameterErrorInfo.ToString(), which is Json.Serialize, so the caller was handed 'Internal error: \"{ErrorType:2,ErrorData:{ParameterUId:\"…\"}}\"' and no remedy. CrtProcessBuilder now checks every [#[Parameter:{uid}]#] token before the save (MetaPathTokenReference) and refuses one that names no parameter of the process, quoting the UId and listing the parameters the process does declare, so the platform's blob is not reached on this path. Only a real server proves the whole route: the token is checked inside the package's modify handler, which no clio unit test reaches.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process explains an unresolvable parameter reference in a condition")]
	public async Task ModifyBusinessProcess_Should_ExplainAnUnresolvableParameterReference_InACondition() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpRefBlobE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildFormulaBranchDescriptor(processName));

		// Act - a well-formed parameter metapath whose UId is on no parameter of this process. The SHAPE has to
		// be valid, or the fault is a parse error and the reference check is never reached.
		const string missingParameterUId = "11111111-1111-1111-1111-111111111111";
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildSetFlowConditionOperations(
				$"[#[Parameter:{{{missingParameterUId}}}]#] > 0")
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(missingParameterUId,
			because: "the UId is the only thing that says WHICH reference is wrong, so the refusal must quote it");
		callResultJson.Should().Contain("which is not a parameter of this process",
			because: "the caller has to be told what is wrong, in a sentence rather than in the platform's "
				+ "serialised error object");
		callResultJson.Should().NotContain("ErrorType",
			because: "the reference check refuses before the platform's generator runs, so its serialised "
				+ "ProcessParameterErrorInfo must not reach the caller at all");
		DescribedFlow branch = await ReadFlowAsync(context, processName, "task1", "EndEvent1");
		branch.Kind.Should().Be("sequence",
			because: "a refused edit is atomic: the flow must be left exactly as it was");
	}

	// Reads the process back and returns one flow, so a condition assertion can be made against typed fields
	// instead of substring-matching the escaped MCP envelope.
	private static async Task<DescribedFlow> ReadFlowAsync(ArrangeContext context, string processName,
		string source, string target) {
		CallToolResult describeResult = await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			});
		CommandExecutionEnvelope envelope = McpCommandExecutionParser.Extract(describeResult);
		string graphJson = envelope.Output!
			.Select(message => message.Value)
			.First(value => !string.IsNullOrWhiteSpace(value)
				&& value!.TrimStart().StartsWith("{", StringComparison.Ordinal))!;
		DescribeProcessResult graph = JsonSerializer.Deserialize<DescribeProcessResult>(graphJson,
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
		return graph.Flows.Single(flow => flow.Source == source && flow.Target == target);
	}

	private static string BuildSetFlowConditionOperations(string condition) =>
		$$"""
		[
		  { "op": "setFlowCondition", "source": "task1", "target": "EndEvent1", "condition": "{{condition}}" }
		]
		""";

	[Test]
	[Description("Over the real MCP path, an 'expression' mapping is validated, stored and read back. This is the OTHER use site of a formula. The check is the PLATFORM's, at the pre-save gate, on any parameter value whose Source is Script - which is every one of these. Unit tests cannot reach it: SaveSchema is non-virtual, so persisting a Script value and reading it back is only provable against a real server.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process stores a formula mapping that reads back")]
	public async Task ModifyBusinessProcess_Should_StoreAndReadBackAFormulaMapping() {
		// Arrange - a Float parameter, so a decimal-valued formula fits it.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFormulaE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaTargetDescriptor(processName)
		});

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildFormulaMappingOperations("FormulaUtilities.Max(1, 2, 3)")
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "FormulaUtilities.Max is one of the four Creatio formula functions and fits a Float parameter");
		DescribedParameter parameter = await ReadParameterAsync(context, processName, "Sum");
		parameter.Source.Should().Be("Script",
			because: "a formula is stored as a Script source, not a constant - that is how the runtime knows to evaluate it");
		parameter.Value.Should().Be("FormulaUtilities.Max(1, 2, 3)",
			because: "the formula text must survive the save verbatim; the platform, not clio, decides its meaning");
	}

	[Test]
	[Description("Over the real MCP path, a formula whose result cannot become the target's declared type is refused BY THE SERVER and nothing is stored. This check must agree with the platform's own pre-save gate: accepting here would only defer the same failure to save time with a worse message.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses a formula that does not fit the target type")]
	public async Task ModifyBusinessProcess_Should_RefuseFormulaMapping_WhenResultTypeDoesNotFitTheTarget() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFormulaTypeE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaTargetDescriptor(processName)
		});

		// Act - a fractional literal into the INTEGER parameter. Conversion retypes it as decimal, which an
		// Integer target cannot hold; the same expression into the Float parameter is legitimate.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildAmountMappingOperations("1.5")
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("Int32",
			because: "the refusal must name the TARGET type, so a caller can tell a type failure from a syntax one");
		callResultJson.Should().Contain("1.5",
			because: "the refusal has to echo the expression at all, and the bare '1.5' is deliberately the "
				+ "substring BOTH forms share: the platform quotes it as its own converter left it, so what "
				+ "comes back is '1.5m' - asserting on the converted form would pin a platform detail, and "
				+ "asserting it is quoted 'as written' would assert something measurably untrue");
		DescribedParameter parameter = await ReadParameterAsync(context, processName, "Amount");
		parameter.Source.Should().NotBe("Script",
			because: "a refused mapping must leave the parameter unbound, not half-applied");
	}

	[Test]
	[Description("Over the real MCP path, a formula referencing a parameter that is not in the process is refused and the offending token is NAMED - the ticket's AC5. The reference layer is what a caller cannot check for itself, so this is the refusal that carries the most weight.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses a formula with a dangling parameter reference")]
	public async Task ModifyBusinessProcess_Should_RefuseFormulaMapping_WhenItReferencesAMissingParameter() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFormulaRefE2e{Guid.NewGuid():N}";
		string missing = Guid.NewGuid().ToString();
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaTargetDescriptor(processName)
		});

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = BuildFormulaMappingOperations("[#[Parameter:{" + missing + "}]#]")
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain(missing,
			because: "AC5 requires the refusal to NAME the reference that does not resolve, not merely to refuse");
		DescribedParameter parameter = await ReadParameterAsync(context, processName, "Sum");
		parameter.Source.Should().NotBe("Script",
			because: "nothing may be stored when the reference layer refused the formula");
	}

	// Reads one process parameter back, so a formula assertion can be made against typed fields instead of
	// substring-matching the escaped MCP envelope.
	private static async Task<DescribedParameter> ReadParameterAsync(ArrangeContext context, string processName,
		string parameterName) {
		CallToolResult describeResult = await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			});
		CommandExecutionEnvelope envelope = McpCommandExecutionParser.Extract(describeResult);
		string graphJson = envelope.Output!
			.Select(message => message.Value)
			.First(value => !string.IsNullOrWhiteSpace(value)
				&& value!.TrimStart().StartsWith("{", StringComparison.Ordinal))!;
		DescribeProcessResult graph = JsonSerializer.Deserialize<DescribeProcessResult>(graphJson,
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
		return graph.Parameters.Single(parameter => parameter.Name == parameterName);
	}

	// A process carrying one Integer and one Float process parameter - the pair that makes the type rule
	// observable: the same fractional formula is refused for Integer and accepted for Float.
	private static string BuildFormulaTargetDescriptor(string processName) =>
		"{\"name\":\"" + processName + "\",\"caption\":\"Clio BP Formula E2E\",\"packageName\":\"Custom\","
		+ "\"elements\":[{\"name\":\"StartEvent1\",\"type\":\"startEvent\"},"
		+ "{\"name\":\"EndEvent1\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"StartEvent1\",\"target\":\"EndEvent1\"}],"
		+ "\"parameters\":[{\"name\":\"Amount\",\"type\":\"Integer\",\"direction\":\"Variable\"},"
		+ "{\"name\":\"Sum\",\"type\":\"Float\",\"direction\":\"Variable\"}]}";

	private static string BuildFormulaMappingOperations(string expression) =>
		"[{\"op\":\"addMapping\",\"mapping\":{\"targetProcessParameter\":\"Sum\",\"expression\":\""
		+ expression.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}}]";

	private static string BuildAmountMappingOperations(string expression) =>
		"[{\"op\":\"addMapping\",\"mapping\":{\"targetProcessParameter\":\"Amount\",\"expression\":\""
		+ expression.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}}]";

	// A gateway with two branches, so both directions of a setFlow re-kind are legal on it: a lone
	// unconditional flow out of a deciding gateway would be normalised to the default branch instead.
	// An ORDINARY element as the branch source, which is where both re-kind directions are legal. One plain
	// flow and two conditional ones: re-kinding the plain one leaves no unconditional sibling behind, and
	// re-kinding EndC leaves EndB conditional, so neither operation trips a rule. The element is a SCRIPT TASK
	// for the reason BuildFormulaBranchDescriptor gives: the connectors of a perform task refuse a formula.
	private static string BuildThreeBranchTaskDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP SetFlow E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Decide", "type": "scriptTask", "caption": "Decide",
		      "scriptTask": { "body": "return true;" } },
		    { "name": "EndA", "type": "endEvent" },
		    { "name": "EndB", "type": "endEvent" },
		    { "name": "EndC", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Decide" },
		    { "source": "Decide", "target": "EndA" },
		    { "source": "Decide", "target": "EndB", "kind": "conditional", "condition": "2 > 1" },
		    { "source": "Decide", "target": "EndC", "kind": "conditional", "condition": "3 > 1" }
		  ]
		}
		""";

	// The three-branch fixture with every flow LABELLED, which is the state a designer-authored process is
	// normally in. Kept separate from BuildThreeBranchTaskDescriptor so the re-kind test above keeps
	// asserting the unlabelled case - a label present in both would hide a label-only regression in either.
	private static string BuildLabelledThreeBranchTaskDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Flow Label E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Decide", "type": "scriptTask", "caption": "Decide",
		      "scriptTask": { "body": "return true;" } },
		    { "name": "EndA", "type": "endEvent" },
		    { "name": "EndB", "type": "endEvent" },
		    { "name": "EndC", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Decide", "label": "Amount known" },
		    { "source": "Decide", "target": "EndA", "label": "Take this branch" },
		    { "source": "Decide", "target": "EndB", "kind": "conditional", "condition": "2 > 1",
		      "label": "Original outcome" },
		    { "source": "Decide", "target": "EndC", "kind": "conditional", "condition": "3 > 1",
		      "label": "Everything else" }
		  ]
		}
		""";

	private static string BuildTwoBranchDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP SetFlow E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Decide", "type": "exclusiveGateway" },
		    { "name": "EndA", "type": "endEvent" },
		    { "name": "EndB", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Decide" },
		    { "source": "Decide", "target": "EndA", "kind": "default" },
		    { "source": "Decide", "target": "EndB", "kind": "conditional", "condition": "2 > 1" }
		  ]
		}
		""";

	private static string BuildDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Modify E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	// The linear process the flow-condition tests branch on. Its middle element is a SCRIPT TASK, not the perform
	// task of BuildDescriptor. A perform task offers activity results, so CrtProcessBuilder refuses a formula on
	// the connectors leaving it and asks for 'results' instead: the designer edits such a connector as a result
	// selection and shows no formula field (ProcessGraphBuilder.EnsureAFormulaBelongsOnThisConnector). A script
	// task offers no results, so a condition is the right dialect there. It keeps the name task1 that the
	// condition operations and the read-backs address.
	private static string BuildFormulaBranchDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Flow Condition E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "scriptTask", "caption": "Script task",
		      "scriptTask": { "body": "return true;" } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	// BuildFormulaBranchDescriptor plus an Integer parameter that nothing references until a test writes a
	// condition reading it, so a refused removal of it can only be the condition's doing.
	private static string BuildFormulaBranchDescriptorWithParameter(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Flow Condition Guard E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "scriptTask", "caption": "Script task",
		      "scriptTask": { "body": "return true;" } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "Linked", "type": "Integer", "direction": "In" }
		  ]
		}
		""";

	private static string BuildOperations() =>
		"""
		[
		  { "op": "removeElement", "elementName": "StartEvent1" },
		  { "op": "addElement", "element": { "name": "SignalStart1", "type": "signalStart", "signal": { "entity": "Contact", "on": "save" } } },
		  { "op": "addFlow", "source": "SignalStart1", "target": "task1" }
		]
		""";

	private static string BuildAddParameterOperations() =>
		"""
		[
		  { "op": "addParameter", "parameter": { "name": "RecordId", "type": "Guid", "direction": "In", "caption": "Record Id" } },
		  { "op": "addParameter", "parameter": { "name": "City", "referenceSchema": "City", "direction": "In" } }
		]
		""";

	[Test]
	[Description("Over the real MCP path: builds a process with a constant-default parameter, then setParameter changes its value, caption and direction in place; describe-business-process reads back the constant value and the new direction.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process sets a parameter value/direction and the read-back reflects it")]
	public async Task ModifyBusinessProcess_Should_SetParameter_AndReadBackValueAndDirection() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSetParamE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithParameter(processName)
		});

		// Act — setParameter updates value, caption and direction in place
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = SetParameterOperations()
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(because: "setParameter must succeed over the real MCP path");
		DescribedParameter amount = ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			})).Parameters.Single(p => p.Name == "Amount");
		amount.Source.Should().Be("ConstValue",
			because: "the parameter still carries a constant value source after setParameter");
		amount.Value.Should().Be("7", because: "setParameter updated the constant default value to 7");
		amount.Direction.Should().Be("Out",
			because: "setParameter changed the direction to Out, which describe reads back on the parameter");
	}

	[Test]
	[Description("Over the real MCP path: setParameter updates a parameter's description (and caption) in place; describe-business-process reads both back.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process sets a parameter description and the read-back reflects it")]
	public async Task ModifyBusinessProcess_Should_SetParameterDescription_AndReadBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSetDescE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithParameter(processName)
		});

		// Act — setParameter updates the description and caption in place
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = SetParameterDescriptionOperations()
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "setParameter updating the description must succeed over the real MCP path");
		string describeJson = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		describeJson.Should().Contain("How much to charge the customer",
			because: "setParameter updated the description and describe-business-process reads it back");
		describeJson.Should().Contain("Amount due",
			because: "setParameter also updated the caption and describe-business-process reads it back");
	}

	[Test]
	[Description("Over the real MCP path: the modify addParameter op carries a caption + description on a newly added parameter; describe-business-process reads them back.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process adds a parameter with a description")]
	public async Task ModifyBusinessProcess_Should_AddParameterWithDescription_AndReadBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpAddDescE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});

		// Act — addParameter carrying a caption + description on the new parameter
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = AddParameterWithDescriptionOperations()
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "addParameter carrying a description must succeed over the real MCP path");
		string describeJson = JsonSerializer.Serialize(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		describeJson.Should().Contain("Note added via the addParameter op",
			because: "the added parameter's description reads back via describe-business-process");
		describeJson.Should().Contain("Added note",
			because: "the added parameter's caption reads back via describe-business-process");
	}

	[Test]
	[Description("Over the real MCP path: removeParameter is hard-blocked when an element mapping still references the parameter, with an error naming the usage site (mirrors the visual designer).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process blocks removing a parameter an element mapping still references")]
	public async Task ModifyBusinessProcess_Should_BlockRemoveParameter_WhenReferenced() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpRemoveParamE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithMappedParameter(processName)
		});

		// Act — attempt to remove a parameter that the task mapping references
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "removeParameter", "parameterName": "Linked" } ]"""
		});

		// Assert — the dependency block surfaces; the parameter must NOT be silently removed
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("Cannot remove",
			because: "removing a referenced parameter is hard-blocked, not applied");
		callResultJson.Should().Contain("Linked",
			because: "the block message names the parameter that is still referenced");
	}

	[Test]
	[Description("Over the real MCP path: removeParameter is blocked when a conditional flow's CONDITION references the parameter, and the refusal names the flow. This is the arm a review found advertised and unverified - the sibling test above is scoped to the element-mapping arm in its own [Description], and no other test here touches the delete guard. It matters more than a routine coverage gap because the condition scan is load-bearing for a decision made in the same change: describe reports a condition on every flow that carries the text, INCLUDING one whose branch the platform decides from an activity result, precisely because the guards scan it - so hiding it would leave a caller refused over something no read API shows. The package pins the scan in unit tests; this pins that the whole path, through the MCP surface, still refuses.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process blocks removeParameter referenced by a flow condition")]
	public async Task ModifyBusinessProcess_Should_BlockRemoveParameter_WhenAFlowConditionReferencesIt() {
		// Arrange - a process with a parameter, then a conditional flow whose condition references it by
		// the meta-path form describe reports.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpCondGuardE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildFormulaBranchDescriptorWithParameter(processName));
		CallToolResult describeResult = await CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["mode"] = "full",
			["process-name"] = processName
		});
		DescribeProcessResult described = ParseDescribeResult(describeResult);
		string guardedUId = described.Parameters.Single(parameter => parameter.Name == "Linked").UId;

		// The condition has to be STORED for the guard to have anything to find, so it is asserted on the success
		// line: isError stays null on a refusal, and a refused condition left this test measuring nothing.
		await ModifyExpectingSuccessAsync(context, processName, $$"""
			[ { "op": "setFlowCondition", "source": "task1", "target": "EndEvent1",
			    "condition": "[#[Parameter:{{{guardedUId}}}]#] > 0" } ]
			""");

		// Act - remove the parameter the condition references.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "removeParameter", "parameterName": "Linked" } ]"""
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("Cannot remove",
			because: "a parameter a live condition references is hard-blocked, not applied - the alternative is "
				+ "a dangling reference the platform reports later as a raw GUID");
		callResultJson.Should().Contain("condition on flow",
			because: "the refusal has to name the SITE, not just refuse: the caller cannot re-point a reference "
				+ "it is not shown, and 'names each usage site' is what the contract promises");
	}

	[Test]
	[Description("Over the real MCP path: setParameter rejects an actual data-type change with a clear error; the parameter is not migrated.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a parameter data-type change")]
	public async Task ModifyBusinessProcess_Should_RejectDataTypeChange() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpTypeChangeE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithParameter(processName)
		});

		// Act — try to change the Integer 'Amount' to Text
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "setParameter", "parameterName": "Amount", "parameterUpdate": { "type": "Text" } } ]"""
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("data type",
			because: "changing a parameter's data type is rejected, not applied");
		callResultJson.Should().Contain("Amount",
			because: "the rejection names the parameter whose type change was refused");
	}

	[Test]
	[Description("Over the real MCP path: addParameter rejects Binary with a clear error, even though the platform resolves that type name. Refused for good: a file is type File - a process parameter carries a file by reference (File, or FileCollection for several), never its bytes.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects an unsupported parameter type")]
	public async Task ModifyBusinessProcess_Should_RejectUnsupportedParameterType() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBadTypeE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});

		// Act — try to add a Binary parameter (refused for good: a file is type File)
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addParameter", "parameter": { "name": "Blob", "type": "Binary" } } ]"""
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("not supported",
			because: "Binary is never a supported process parameter type: a file is carried by reference as File or FileCollection");
		callResultJson.Should().Contain("Binary",
			because: "the rejection names the unsupported type");
	}

	[Test]
	[Description("Over the real MCP path: setParameter rejects a constant value that cannot convert to the parameter's data type (a non-numeric string for an Integer), using the platform value converter.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a type-invalid constant parameter value")]
	public async Task ModifyBusinessProcess_Should_RejectTypeInvalidConstantValue() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBadValueE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithParameter(processName)
		});

		// Act — set the Integer 'Amount' default to a non-numeric string
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "setParameter", "parameterName": "Amount", "parameterUpdate": { "value": "not-a-number" } } ]"""
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("not valid",
			because: "a constant value that cannot convert to the parameter's type is rejected");
		callResultJson.Should().Contain("Amount",
			because: "the rejection names the parameter whose value was invalid");
	}

	[Test]
	[Description("Over the real MCP path: modify-business-process REJECTS an addMapping that maps a process parameter to itself, via the platform's pre-save interpretation validation (circular dependency); the edit is not persisted and the process survives.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a self-referential (circular) parameter mapping")]
	public async Task ModifyBusinessProcess_Should_RejectSelfReferentialMapping_WithCircularDependency() {
		// Arrange — build a valid process carrying a mappable process parameter
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpModCycleE2e{Guid.NewGuid():N}";
		await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithSelfMappableParameter(processName)
		});

		// Act — map the process parameter to itself (a circular dependency), which validates a design-session instance
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addMapping", "mapping": { "targetProcessParameter": "SelfRef", "processParameter": "SelfRef" } } ]"""
		});

		// Assert — the pre-save gate rejects the edit on the design instance (the build-path E2E covers a freshly built
		// schema; this covers the modify path's GetDesignInstance state, a different schema state).
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("Process validation failed",
			because: "the pre-save gate rejected the edit (clio-authored, culture-independent marker)");
		callResultJson.Should().Contain("circular dependency",
			because: "mapping a process parameter to itself is a circular dependency the platform rejects on save (English-culture sandbox)");
		// The rejected edit is discarded and the design session released — the process itself still exists and reads back.
		DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = processName
			}));
		// ParseDescribeResult already throws unless the process reads back (proving it survived); assert a DISCRIMINATING
		// value — the parameter is still unbound (source "None"), so the rejected self-mapping was NOT persisted.
		DescribedParameter selfRef = described.Parameters.Single(parameter => parameter.Name == "SelfRef");
		selfRef.Source.Should().Be("None",
			because: "a rejected modify discards the edit — the process survives and SelfRef stays unbound (the self-mapping was not persisted)");
	}

	private static string BuildDescriptorWithSelfMappableParameter(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Modify Cycle E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "SelfRef", "type": "Text", "direction": "Variable" }
		  ]
		}
		""";

	private static string SetParameterOperations() =>
		"""
		[ { "op": "setParameter", "parameterName": "Amount", "parameterUpdate": { "value": "7", "caption": "Amount due", "direction": "Out" } } ]
		""";

	private static string SetParameterDescriptionOperations() =>
		"""
		[ { "op": "setParameter", "parameterName": "Amount", "parameterUpdate": { "description": "How much to charge the customer", "caption": "Amount due" } } ]
		""";

	private static string AddParameterWithDescriptionOperations() =>
		"""
		[ { "op": "addParameter", "parameter": { "name": "AddedNote", "type": "Text", "direction": "In", "caption": "Added note", "description": "Note added via the addParameter op" } } ]
		""";

	private static string BuildDescriptorWithParameter(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP SetParam E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "Amount", "type": "Integer", "direction": "In", "caption": "Amount", "value": "1" }
		  ]
		}
		""";

	private static string BuildDescriptorWithMappedParameter(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP RemoveParam E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "Linked", "type": "Integer", "direction": "In" }
		  ],
		  "mappings": [
		    { "elementName": "task1", "elementParameter": "Duration", "processParameter": "Linked" }
		  ]
		}
		""";

	// Extracts the described graph from the MCP tool result and deserializes it into the typed DescribeProcessResult,
	// so a test can assert a parameter's fields (direction/source/value) directly instead of substring-matching the
	// serialized envelope. The graph is the Info log-message value inside the clio command envelope.
	// --- Connections ("Connected to") -------------------------------------------------------------------
	// These are the rows of the feature's verification matrix that only a real stand can answer. Everything
	// below the wire is unit-tested in the package; what these prove is that the operations are reachable
	// over the real MCP path, that the platform accepts the shape we write, and that the read-back a caller
	// gets is re-appliable.
	//
	// Every assertion here goes through the TYPED describe model rather than a substring of the serialized
	// envelope, and that is deliberate: a `Contain("AccountRef")` passes on the process-parameter list alone,
	// before any connection exists, and a `Contain("record")` matches the word in an unrelated error. Both
	// were written that way first and both were green for the wrong reason. Every modify call is also checked
	// for success, because a refusal that goes unchecked turns "the operation left the sibling alone" into
	// "the operation never ran".
	//
	// A perform task is used because it is the one connection-capable user task with no CreateActivity gate,
	// so a failure here can never be the effectiveness rule.

	[Test]
	[Description("Over the real MCP path: setConnections binds a connection on a perform task, and describe-business-process reads it back with BOTH the raw persisted macro and a decoded source in the shape setConnections accepts.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setConnections binds a connection that describe reads back decoded")]
	public async Task ModifyBusinessProcess_Should_BindConnection_AndDescribeShouldDecodeIt() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpConnBindE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — ONE describe, so the connection and the element-level verdict below are read from the same
		// snapshot. Two round trips would look like one to a reader and would put live I/O in the Assert block.
		await ModifyExpectingSuccessAsync(context, processName,
			SetAccountConnectionFromProcessParameterOperations());
		DescribedElement task = await ReadTaskAsync(context, processName);
		DescribedConnection connection = (task.Connections ?? []).Single(c => c.Column == "Account");

		// Assert
		connection.ProcessParameter.Should().Be("AccountRef",
			because: "the decoded source names the PROCESS PARAMETER, not a platform metapath — that decode is the whole point of the hybrid read-back, and it is what makes the output re-appliable");
		connection.Value.Should().Contain("Parameter:",
			because: "the raw persisted macro travels alongside the decoded form, which is what lets an unrecognised future macro survive a round trip");
		connection.Registered.Should().BeTrue(
			because: "Account carries a shipped connection-registry row, so the connection is a full citizen rather than the invisible half-citizen case");
		// The element-level capability verdict, asserted on the wire rather than in the package. Its own unit
		// tests prove the RULE; only a real describe proves the answer survives serialization at all — and a
		// silently dropped member is exactly the failure this feature already shipped once, where four new
		// fields were promised by the tool description and dropped by clio's DTO. `true` is the only correct
		// answer for a perform task: it has no CreateActivity gate, so the connection cannot be inert.
		task.WritesConnectionsAtRuntime.Should().BeTrue(
			because: "a perform task writes its connections unconditionally, and null here would mean the verdict never reached the caller who is told to read it before trusting a binding");
	}

	[Test]
	[Description("Over the real MCP path: a fixed-record connection needs NO entity-schema UId — the caller sends a bare recordId and the platform macro is synthesised from the target column's own reference entity.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setConnections synthesises the lookup macro from a bare recordId")]
	public async Task ModifyBusinessProcess_Should_SynthesiseLookupMacro_FromBareRecordId() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpConnRecordE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));
		Guid recordId = Guid.NewGuid();

		// Act
		await ModifyExpectingSuccessAsync(context, processName,
			SetConnectionFromRecordIdOperations("Account", recordId));
		DescribedConnection connection = await ReadConnectionAsync(context, processName, "Account");

		// Assert
		Guid.Parse(connection.RecordId!).Should().Be(recordId,
			because: "the record the caller named must be the record that was bound (parsed, so a casing or brace difference in the round trip is not read as a behavioural failure)");
		connection.ReferenceSchema.Should().Be("Account",
			because: "the entity-schema half of the macro is composed server-side and read back as a NAME, so the decoded source is re-appliable as-is");
		// On Activity every connection column is named after the entity it references, so the assertion above
		// cannot by itself distinguish a resolved entity from the requested column echoed back. What discriminates
		// is the macro: its first half must be a GUID the caller never sent — the reference-entity UId the server
		// looked up — and it must not be the record id. (The package's own unit tests pin the resolution itself,
		// with an entity deliberately named unlike its column.)
		string[] macroParts = connection.Value!.Replace("[#Lookup.", string.Empty).Replace("#]", string.Empty)
			.Split('.');
		macroParts.Should().HaveCount(2,
			because: "the fixed-record macro is exactly [#Lookup.<entitySchemaUId>.<recordId>#]");
		Guid.TryParse(macroParts[0], out Guid macroSchemaUId).Should().BeTrue(
			because: "the entity half is a schema UId the server composed from the target column, and the caller sent no UId at all");
		macroSchemaUId.Should().NotBe(recordId,
			because: "the two halves must be different values, or the 'synthesised from the column' claim would hold for a macro that just repeated the record id");
		connection.Value.Should().StartWith("[#Lookup.",
			because: "the persisted form is the platform's lookup macro, which the caller never had to write");
	}

	[Test]
	[Description("Over the real MCP path: setConnections is an UPSERT keyed on column — setting one connection leaves another already-bound one intact. Replace semantics would silently clear the sibling, and a cleared connection is filtered out of describe, so the damage would be invisible in the artefact meant to verify it.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setConnections leaves an unlisted connection alone")]
	public async Task ModifyBusinessProcess_Should_LeaveUnlistedConnectionAlone_WhenSettingAnother() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpConnUpsertE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));
		Guid contactRecordId = Guid.NewGuid();
		Guid accountRecordId = Guid.NewGuid();
		await ModifyExpectingSuccessAsync(context, processName,
			SetConnectionFromRecordIdOperations("Contact", contactRecordId));

		// Act — a second call that names ONLY Account
		await ModifyExpectingSuccessAsync(context, processName,
			SetConnectionFromRecordIdOperations("Account", accountRecordId));

		// Assert — both columns, because "the sibling survived" is only meaningful if the listed one was written
		IReadOnlyList<DescribedConnection> connections = await ReadConnectionsAsync(context, processName);
		Guid.Parse(connections.Single(c => c.Column == "Contact").RecordId!).Should().Be(contactRecordId,
			because: "a column absent from the request must be left exactly as it was — the one behaviour a replace reading of set* would break, invisibly");
		Guid.Parse(connections.Single(c => c.Column == "Account").RecordId!).Should().Be(accountRecordId,
			because: "and the column that WAS listed must have been written, or the test would pass for a request that did nothing");
	}

	[Test]
	[Description("Over the real MCP path: clearConnections unbinds a connection, the connection then DISAPPEARS from describe, and the operation reports that it cleared something — which is the only way a caller can tell 'cleared' from 'never bound' afterwards.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process clearConnections unbinds and reports it")]
	public async Task ModifyBusinessProcess_Should_ClearConnection_AndReportIt() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpConnClearE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));
		Guid recordId = Guid.NewGuid();
		await ModifyExpectingSuccessAsync(context, processName,
			SetConnectionFromRecordIdOperations("Account", recordId));
		// Positive control: without it, "the connection is gone" is equally satisfied by "it was never bound".
		(await ReadConnectionsAsync(context, processName)).Should().ContainSingle(c => c.Column == "Account",
			because: "the connection must be present BEFORE the clear, or its later absence proves nothing");

		// Act
		CallToolResult clearResult = await ModifyExpectingSuccessAsync(context, processName,
			ClearConnectionOperations("Account"));

		// Assert
		SerializeToolText(clearResult).Should().Contain("CLEARED",
			because: "the result is the only place a caller learns the unbind happened, since the read-back can only show what remains");
		(await ReadConnectionsAsync(context, processName)).Should().NotContain(c => c.Column == "Account",
			because: "an unbound connection is filtered out of the read-back");
	}

	[Test]
	[Description("Over the real MCP path: a column the host entity does not have is REFUSED with the data-model diagnosis rather than written, and the refusal says the change belongs outside this operation.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setConnections refuses a column the host entity lacks")]
	public async Task ModifyBusinessProcess_Should_RefuseConnection_WhenHostHasNoSuchColumn() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpConnNoColumnE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = SetConnectionFromRecordIdOperations("UsrClioNoSuchSection", Guid.NewGuid())
		});

		// Assert
		string text = SerializeToolText(callResult);
		text.Should().Contain("UsrClioNoSuchSection",
			because: "the refusal must name the column the caller asked for");
		text.Should().Contain("has no",
			because: "the diagnosis has to say WHICH precondition failed — the host entity lacking the column needs a data-model change this operation deliberately does not make");
		(await ReadConnectionsAsync(context, processName)).Should().BeEmpty(
			because: "a refused operation aborts the whole edit, so nothing may have been written");
	}

	[Test]
	[Description("Over the real MCP path: an expression whose macro family cannot hold a record reference is refused. Without this the platform stores it verbatim, the process compiles, and the column is silently never written.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process setConnections refuses a mistyped macro family")]
	public async Task ModifyBusinessProcess_Should_RefuseConnection_WhenMacroFamilyCannotHoldARecord() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpConnBadMacroE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = SetAccountConnectionFromDateConstantOperations()
		});

		// Assert
		string text = SerializeToolText(callResult);
		text.Should().Contain("DateValue",
			because: "the refusal quotes the offending macro family, which is what makes it actionable rather than a generic rejection");
		(await ReadConnectionsAsync(context, processName)).Should().BeEmpty(
			because: "the named failure mode is a value that persists and writes nothing, so proving the refusal means proving nothing was written");
	}

	// --- Perform task parameter families (ENG-91846) ------------------------------------------------------
	// The rows of the ticket's verification matrix that only a real stand can answer: the scheduling pairs,
	// the booleans, the performer expression route, the Recommendation constant (materialized into the schema
	// RESOURCE by SaveSchema — live-verified to reach Activity.Title), and the bare-Guid ActivityCategory
	// ConstValue the S2 validator relaxation admits (the encoding the runtime's allowed-results derivation
	// actually reads). Every assertion goes through the TYPED describe model, per this file's own rationale.

	[Test]
	[Description("Over the real MCP path: one modify-business-process call configures a Perform task's three scheduling pairs, both booleans, the performer (expression route), Recommendation, InformationOnStep, plus ActivityCategory AND ActivityPriority as bare-Guid ConstValues (ENG-91846 relaxation), and the typed describe reads every written parameter back with its source and value.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process configures perform-task parameter families and reads them back")]
	public async Task ModifyBusinessProcess_Should_ConfigurePerformTaskParameterFamilies() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpPerformTaskE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — one edit covering every parameter family the ticket certifies.
		await ModifyExpectingSuccessAsync(context, processName, ConfigurePerformTaskOperations());
		DescribedElement task = await ReadTaskAsync(context, processName);

		// Assert — typed read-back per family.
		DescribedParameter category = task.Parameters.Single(parameter => parameter.Name == "ActivityCategory");
		category.Source.Should().Be("ConstValue",
			because: "a bare record Guid on a Lookup parameter must persist as the ConstValue the runtime's allowed-results derivation reads — the whole point of the ENG-91846 relaxation");
		category.Value.Should().BeEquivalentTo(ToDoActivityCategoryId,
			because: "the record id is stored verbatim, so the runtime resolves exactly the requested category");
		AssertResolvedDisplayName(category.ValueDisplay, category.Value);
		category.ValueDisplay.Should().NotBe(category.Value,
			because: "a display value equal to the id is the defect itself, not a fix — the two must differ");
		DescribedParameter owner = task.Parameters.Single(parameter => parameter.Name == "OwnerId");
		owner.Source.Should().Be("Script",
			because: "the [#SysVariable.CurrentUserContact#] performer route is an expression and stores as a formula source");
		owner.Value.Should().Be("[#SysVariable.CurrentUserContact#]",
			because: "the macro is stored verbatim with zero rewriting");
		task.Parameters.Single(parameter => parameter.Name == "Recommendation").Value.Should()
			.Be("Call the client about the renewal",
				because: "the Recommendation constant is materialized into the process schema resource by SaveSchema and read back as the parameter value");
		DescribedParameter priority = task.Parameters.Single(parameter => parameter.Name == "ActivityPriority");
		priority.Source.Should().Be("ConstValue",
			because: "ActivityPriority rides the same bare-Guid relaxation as the category — the second parameter the route exists for");
		priority.Value.Should().BeEquivalentTo(HighActivityPriorityId,
			because: "the non-default priority proves the write took effect rather than reading back the shipped Medium default");
		task.Parameters.Single(parameter => parameter.Name == "InformationOnStep").Value.Should()
			.Be("Check the last invoice before calling",
				because: "the hint constant is materialized into the process schema resource exactly like Recommendation");
		task.Parameters.Single(parameter => parameter.Name == "Duration").Value.Should().Be("2",
			because: "the scheduling constants persist as plain integer ConstValues");
		task.Parameters.Single(parameter => parameter.Name == "DurationPeriod").Value.Should().Be("2",
			because: "period 2 selects Days in the shared 0=minutes/1=hours/2=days/3=weeks/4=months enum");
		task.Parameters.Single(parameter => parameter.Name == "StartIn").Value.Should().Be("1",
			because: "the third scheduling pair (start delay) persists as written");
		task.Parameters.Single(parameter => parameter.Name == "StartInPeriod").Value.Should().Be("1",
			because: "period 1 selects Hours in the shared period enum");
		task.Parameters.Single(parameter => parameter.Name == "RemindBefore").Value.Should().Be("30",
			because: "the reminder offset persists as written");
		task.Parameters.Single(parameter => parameter.Name == "RemindBeforePeriod").Value.Should().Be("0",
			because: "period 0 selects Minutes in the shared period enum");
		task.Parameters.Single(parameter => parameter.Name == "ShowExecutionPage").Value.Should().Be("true",
			because: "the auto-open flag persists as written");
		task.Parameters.Single(parameter => parameter.Name == "ShowInScheduler").Value.Should().Be("true",
			because: "the calendar flag persists as written (the designer exposes it as the \"Show in calendar\" checkbox inherited from the base user-task properties page; addMapping sets the same parameter)");
	}

	[Test]
	[Description("Over the real MCP path: a Perform task's OUTPUTS resolve as mapping SOURCES — CurrentActivityId (invisible in describe: no default, isResult=false) and ActivityResult both map into Guid PROCESS parameters and read back with the server-built [Element:{uid}] metapath (process parameters are the guidance-recommended target: mapping into a later task's own CurrentActivityId makes it ADOPT that activity, the documented wait-forever trap) — and the equivalent two-task graph shape validates clean.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process maps perform-task outputs into process parameters")]
	public async Task ModifyBusinessProcess_Should_MapPerformTaskOutputsIntoDownstreamElement() {
		// Arrange — two perform tasks in sequence plus two Guid process parameters to receive the outputs.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOutputSourceE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildTwoTaskDescriptor(processName));

		// Act — map both Task1 outputs into the process parameters, then read the graph back.
		await ModifyExpectingSuccessAsync(context, processName, MapOutputsDownstreamOperations());
		CallToolResult describeResult = await CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["mode"] = "full",
			["process-name"] = processName
		});
		DescribeProcessResult described = ParseDescribeResult(describeResult);
		DescribedElement task1 = described.Elements.Single(element => element.Name == "Task1");

		// Assert — the sources resolved even though CurrentActivityId is invisible in describe on Task1 itself.
		task1.Parameters.Should().NotContain(parameter => parameter.Name == "CurrentActivityId",
			because: "the unbound output has no default and no isResult, so describe omits it — absence is not non-existence, which is exactly what this test proves");
		DescribedParameter activityId = described.Parameters.Single(parameter => parameter.Name == "FirstTaskActivityId");
		activityId.Source.Should().Be("Script",
			because: "an element-output source is stored as a server-built metapath formula");
		activityId.Value.Should().Contain("[Element:{" + task1.Uid,
			because: "the metapath must reference the SOURCE element's UId — that is what makes the mapping resolvable at run time");
		DescribedParameter resultId = described.Parameters.Single(parameter => parameter.Name == "FirstTaskResultId");
		resultId.Value.Should().Contain("[Element:{" + task1.Uid,
			because: "the IsResult output rides the same server-built [Element:{uid}] metapath");

		// And the same two-task SHAPE (validate-process-graph takes an inline graph, not the saved process)
		// violates no BPMN connection rule.
		CallToolResult validateResult = await CallToolAsync(context, ValidateProcessGraphTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["nodes"] = new[] {
					new ProcessGraphNodeArg("s", "startEvent"), new ProcessGraphNodeArg("t1", "userTask"),
					new ProcessGraphNodeArg("t2", "userTask"), new ProcessGraphNodeArg("e", "endEvent")
				},
				["edges"] = new[] {
					new ProcessGraphEdgeArg("s", "t1", "sequence"), new ProcessGraphEdgeArg("t1", "t2", "sequence"),
					new ProcessGraphEdgeArg("t2", "e", "sequence")
				}
			});
		ValidateProcessGraphResponse validation =
			EntitySchemaStructuredResultParser.Extract<ValidateProcessGraphResponse>(validateResult);
		validation.Success.Should().BeTrue(because: "the graph validation call must succeed on a reachable environment");
		validation.HasErrors.Should().BeFalse(
			because: "start -> task -> task -> end over sequence flows violates no connection rule");
	}

	[Test]
	[Description("Over the real MCP path: a NON-Guid 'value' on a Lookup element parameter is still rejected with the message naming both 'expression' and the [#Lookup…#] macro — the ENG-91846 Guid relaxation must not widen to display names — and the rejected edit is not persisted.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a non-Guid lookup value and names the expression fallback")]
	public async Task ModifyBusinessProcess_Should_RejectNonGuidLookupValue_AndNameExpressionFallback() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpLookupRejectE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — the classic AI mistake: the lookup's display name instead of its record id.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory", "value": "To do" } } ]"""
		});

		// Assert — the instructive message survived the relaxation, and nothing was saved.
		string text = SerializeToolText(callResult);
		text.Should().Contain("expression",
			because: "the message leads with the bare-Guid route and must keep naming the expression fallback");
		text.Should().Contain("[#Lookup",
			because: "the fallback's macro shape must survive rewording, or a caller on the expression path cannot self-correct");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Parameters.Should().NotContain(parameter => parameter.Name == "ActivityCategory",
			because: "a rejected mapping aborts the edit, so the parameter stays unbound and invisible in describe");
	}

	[Test]
	[Description("Over the real MCP path: a MALFORMED lookup macro - the [#Lookup...#] wrapper around something that is not a record id - on a Lookup parameter is REJECTED with the same instructive message as any other non-Guid value, not decoded to garbage and not stored. The decode recognises exactly the stored shape; anything else falls through to the existing refusal.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a malformed fixed-lookup macro on a Lookup parameter")]
	public async Task ModifyBusinessProcess_Should_RejectMalformedLookupMacro_OnLookupParameter() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBadMacroE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act - the wrapper is right, the record segment is a word: nothing here is a record id.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory", "value": "[#Lookup.ActivityCategory.To do#]" } } ]"""
		});

		// Assert - refused the way a bare display name is, and nothing was saved.
		string text = SerializeToolText(callResult);
		text.Should().Contain("expression",
			because: "an unrecognised macro shape must fall through to the standard non-Guid refusal, which names the route");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Parameters.Should().NotContain(parameter => parameter.Name == "ActivityCategory",
			because: "a rejected mapping aborts the edit, so nothing is stored - a malformed macro must never land as a value");
	}

	[Test]
	[Description("Over the real MCP path: a well-formed lookup macro whose record id resolves to NO record of the parameter's reference object is REJECTED naming that object, exactly as the bare id would be - the decode hands the id to the same existence guard, so the macro form cannot smuggle a dangling reference past it.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a fixed-lookup macro whose record does not exist")]
	public async Task ModifyBusinessProcess_Should_RejectLookupMacro_WhenRecordDoesNotExist() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpGhostMacroE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act - shape-perfect, but no ActivityCategory row carries this id on any stand.
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = $$"""[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory", "value": "[#Lookup.{{ActivityCategoryObjectUId}}.11111111-2222-3333-4444-555555555555#]" } } ]"""
		});

		// Assert - the existence guard answered, naming the reference object, and nothing was saved.
		string text = SerializeToolText(callResult);
		text.Should().Contain("no ActivityCategory record has this id",
			because: "a decoded macro is checked against the reference object like a bare id; a dangling id must be refused naming that object");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Parameters.Should().NotContain(parameter => parameter.Name == "ActivityCategory",
			because: "a rejected mapping aborts the edit, so a reference to nothing is never stored");
	}

	[Test]
	[Description("Over the real MCP path: an already-composed [#Lookup.{objectUId}.{recordId}#] passed as a Lookup 'value' is decoded to the bare record id and stored as a ConstValue with the record's NAME as its display value — the round trip clio, its tests and the guide rely on, proven by feeding describe's own output straight back and reading an identical result.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process decodes a fixed-lookup macro value and round-trips describe's output")]
	public async Task ModifyBusinessProcess_Should_DecodeLookupMacroValue_AndRoundTripDescribeOutput() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpLookupMacroE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — the macro form a caller may legitimately hold, rather than the bare id.
		await ModifyExpectingSuccessAsync(context, processName, $$"""
			[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory",
			    "value": "[#Lookup.{{ActivityCategoryObjectUId}}.{{ToDoActivityCategoryId}}#]" } } ]
			""");
		DescribedParameter category = (await ReadTaskAsync(context, processName)).Parameters
			.Single(parameter => parameter.Name == "ActivityCategory");

		// Assert — decoded to the bare id in the encoding the allowed-results derivation reads, and named.
		category.Source.Should().Be("ConstValue",
			because: "a decoded macro must land in the SAME encoding a bare id does — a Script macro here silently "
				+ "degrades the Perform task's result list to the default");
		category.Value.Should().BeEquivalentTo(ToDoActivityCategoryId,
			because: "describe must return a bare Guid whatever form the caller wrote, or the round trip breaks");
		AssertResolvedDisplayName(category.ValueDisplay, category.Value);

		// And feeding describe's OWN output back is a no-op — the round trip the contract advertises.
		await ModifyExpectingSuccessAsync(context, processName, $$"""
			[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory",
			    "value": "{{category.Value}}" } } ]
			""");
		DescribedParameter reapplied = (await ReadTaskAsync(context, processName)).Parameters
			.Single(parameter => parameter.Name == "ActivityCategory");
		reapplied.Value.Should().BeEquivalentTo(category.Value,
			because: "re-submitting a described value must reproduce it exactly — that is what round-tripping means");
		reapplied.ValueDisplay.Should().Be(category.ValueDisplay,
			because: "the display name is re-derived on every write, so a re-apply must not lose or change it");
	}

	[Test]
	[Description("Over the real MCP path: Guid.Empty as a Lookup 'value' is refused as referencing no record — the second refusal the tool description documents, and the newer of the two, so the bundled package regressing it must fail this suite — and the rejected edit is not persisted.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects Guid.Empty as a lookup value")]
	public async Task ModifyBusinessProcess_Should_RejectGuidEmptyLookupValue_AsReferencingNoRecord() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmptyGuidE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — the placeholder an AI emits when it has no record id
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory", "value": "00000000-0000-0000-0000-000000000000" } } ]"""
		});

		// Assert — its own refusal (not the non-Guid macro message), and nothing saved.
		string text = SerializeToolText(callResult);
		text.Should().Contain("empty Guid",
			because: "the refusal must name the actual defect — a parseable Guid that references no record");
		text.Should().Contain("references no record",
			because: "the message must say WHY the placeholder is refused, or the caller retries the same value");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Parameters.Should().NotContain(parameter => parameter.Name == "ActivityCategory",
			because: "a rejected mapping aborts the edit, so the parameter stays unbound and invisible in describe");
	}

	[Test]
	[Description("Over the real MCP path: a 'performer' of type role on a Perform task resolves the role BY NAME, and the typed describe reads the block back top-level (type, the stored role macro, the display name, the designer-parity showPage=false); switching the performer to 'user' in a second edit replaces the choice in place.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process assigns a role performer and reads it back")]
	public async Task ModifyBusinessProcess_Should_AssignRolePerformer_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpPerformerE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — assign to a role by NAME ("All employees" is base-seed data present on every stand)
		await ModifyExpectingSuccessAsync(context, processName,
			@"[ { ""op"": ""setElement"", ""elementName"": ""Task1"", ""elementUpdate"": { ""performer"": { ""type"": ""role"", ""role"": ""All employees"" } } } ]");
		DescribedElement roleTask = await ReadTaskAsync(context, processName);

		// Assert — the claim model read back through the typed top-level block
		roleTask.Performer.Should().NotBeNull(
			because: "a Perform task's performer assignment must read back top-level, or the block is write-only");
		roleTask.Performer!.Type.Should().Be("role",
			because: "the Role assignment reads back as its contract token");
		roleTask.Performer.Role.Should().Contain("[#Lookup.",
			because: "the stored role macro is the re-appliable value the same block accepts back");
		roleTask.Performer.RoleDisplay.Should().Be("All employees",
			because: "a name-resolved role carries the human-readable name as its display value");
		roleTask.Performer.ShowPage.Should().BeFalse(
			because: "an omitted showPage defaults to false for a role performer — designer parity, because a "
			+ "role activity has an EMPTY owner and an auto-opened page would target nobody");

		// Act — switch the performer to a specific user; the choice replaces in place
		await ModifyExpectingSuccessAsync(context, processName,
			@"[ { ""op"": ""setElement"", ""elementName"": ""Task1"", ""elementUpdate"": { ""performer"": { ""type"": ""user"", ""contact"": ""[#SysVariable.CurrentUserContact#]"" } } } ]");
		DescribedElement userTask = await ReadTaskAsync(context, processName);

		// Assert
		userTask.Performer!.Type.Should().Be("user",
			because: "re-applying the performer replaces the previous choice in place, setElement semantics");
		userTask.Performer.Contact.Should().Be("[#SysVariable.CurrentUserContact#]",
			because: "the contact formula is stored verbatim and read back re-appliably");
	}

	[Test]
	[Description("Over the real MCP path: a 'performer' of type MANAGER configured from a BARE Contact Guid — the two newly documented contract shapes in one write. The bare id is existence-checked and stored as the composed [#Lookup…#] macro (the designer's own encoding, so describe hands back a re-appliable value), and the manager kind reads back as its token with the designer-parity showPage=false. The managerless RUNTIME error ('process error when the contact's employee record has no manager') is an ACCEPTED coverage gap: it surfaces only when the process runs, and this suite verifies design-time contracts.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process assigns a manager performer from a bare contact Guid")]
	public async Task ModifyBusinessProcess_Should_AssignManagerPerformer_FromBareContactGuid() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpManagerE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — a bare base-seed contact id, not a formula
		await ModifyExpectingSuccessAsync(context, processName,
			$$"""[ { "op": "setElement", "elementName": "Task1", "elementUpdate": { "performer": { "type": "manager", "contact": "{{SupervisorContactId}}" } } } ]""");
		DescribedElement task = await ReadTaskAsync(context, processName);

		// Assert
		task.Performer.Should().NotBeNull(
			because: "the manager assignment must read back top-level exactly like the role one");
		task.Performer!.Type.Should().Be("manager",
			because: "the Manager kind reads back as its contract token");
		task.Performer.Contact.Should().StartWith("[#Lookup.",
			because: "a bare EXISTING contact id is stored as the composed lookup macro — the designer's own "
			+ "encoding — instead of reaching the platform as a formula its pre-save validator refuses");
		task.Performer.Contact.Should().Contain(SupervisorContactId,
			because: "the macro must still carry the record the caller named");
		task.Performer.ShowPage.Should().BeFalse(
			because: "an omitted showPage defaults to false for a manager performer — designer parity: the "
			+ "manager is resolved only at run time, so at design time there is nobody to open the page for");
	}

	[Test]
	[Description("Over the real MCP path, at CREATE time: an element-level 'performer' inline in the create descriptor — the create tool's own deserialization path, distinct from modify's — lands on the created process and reads back with the bare contact Guid composed into the stored macro.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process takes an inline performer with a bare contact Guid")]
	public async Task CreateBusinessProcess_Should_TakeInlinePerformer_WithBareContactGuid() {
		// Arrange & Act — the performer travels INSIDE the create descriptor
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpCreatePerformerE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName,
			$$"""
			{
			  "name": "{{processName}}",
			  "caption": "Clio BP Create Performer E2E",
			  "packageName": "Custom",
			  "elements": [
			    { "name": "StartEvent1", "type": "startEvent" },
			    { "name": "Task1", "type": "performTask", "caption": "Perform task",
			      "performer": { "type": "user", "contact": "{{SupervisorContactId}}" } },
			    { "name": "EndEvent1", "type": "endEvent" }
			  ],
			  "flows": [
			    { "source": "StartEvent1", "target": "Task1" },
			    { "source": "Task1", "target": "EndEvent1" }
			  ]
			}
			""");
		DescribedElement task = await ReadTaskAsync(context, processName);

		// Assert
		task.Performer.Should().NotBeNull(
			because: "an inline performer in the CREATE descriptor must land like modify's — create has its own "
			+ "deserialization path, and a dropped member there would fail silently");
		task.Performer!.Type.Should().Be("user",
			because: "the User kind reads back as its contract token");
		task.Performer.Contact.Should().StartWith("[#Lookup.",
			because: "the bare contact id is composed into the stored macro on the create path too");
		task.Performer.Contact.Should().Contain(SupervisorContactId,
			because: "the macro must carry the record the descriptor named");
	}

	[Test]
	[Description("Over the real MCP path: a syntactically valid but NON-EXISTENT role Guid in performer.role is REFUSED — the id route is existence-checked exactly like the name route, because an arbitrary Guid would otherwise be written into the Activity's OwnerRole (a column that does not control integrity) and read back through describe as a normal team assignment nobody can see.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a non-existent role Guid in performer.role")]
	public async Task ModifyBusinessProcess_Should_RejectPerformerRole_WhenRoleGuidDoesNotExist() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpGhostRoleE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));
		string ghostRole = Guid.NewGuid().ToString();

		// Act — a well-formed Guid that belongs to no role on any environment
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = $$"""[ { "op": "setElement", "elementName": "Task1", "elementUpdate": { "performer": { "type": "role", "role": "{{ghostRole}}" } } } ]"""
		});

		// Assert — refused naming the value, and nothing was persisted
		string text = SerializeToolText(callResult);
		text.Should().Contain(ghostRole,
			because: "the refusal must name the value it rejected, or the caller cannot tell which of several "
			+ "ids in a batch was wrong");
		text.Should().Contain("role",
			because: "the refusal must say the id matched no ROLE, not merely that something was invalid");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Performer.Should().BeNull(
			because: "a rejected performer aborts the whole edit, so the element keeps no assignment — the "
			+ "failure this guard exists to prevent is precisely a stored one that LOOKS valid in describe");
	}

	[Test]
	[Description("Over the real MCP path: a SysAdminUnit role id pasted into the Contact-typed OwnerId is REFUSED naming the reference object — the shape check alone cannot tell a Contact id from a role id, and before this guard the value persisted as a well-formed ConstValue that referenced nothing at run time.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a role id on OwnerId as the wrong entity")]
	public async Task ModifyBusinessProcess_Should_RejectRoleGuidOnOwnerId_AsWrongEntity() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpWrongEntityE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — the "assign to a team" mistake: the base-seed "All employees" ROLE id into OwnerId
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = $$"""[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "OwnerId", "value": "{{AllEmployeesRoleId}}" } } ]"""
		});

		// Assert — refused naming the reference object, and nothing was saved.
		string text = SerializeToolText(callResult);
		text.Should().Contain("no Contact record has this id",
			because: "the refusal must name the reference object, or the caller retries other role ids forever");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Parameters.Should().NotContain(parameter => parameter.Name == "OwnerId",
			because: "a rejected mapping aborts the edit, so the fake assignment is not persisted");
	}

	[Test]
	[Description("Over the real MCP path: a 'performer' on the retired CallUserTask is REFUSED by name with the Perform task route in the message — the Call element's runtime ignores the performer-assignment options, so accepting the block would assign nobody silently — and the aborted edit leaves no element behind.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses a performer on the retired Call element")]
	public async Task ModifyBusinessProcess_Should_RefusePerformerOnRetiredCallTask() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpCallPerformerE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskDescriptor(processName));

		// Act — add the retired Call element WITH a performer in one operation
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = @"[ { ""op"": ""addElement"", ""element"": { ""name"": ""Call1"", ""type"": ""userTask"", ""userTaskName"": ""CallUserTask"", ""performer"": { ""type"": ""user"" } } } ]"
		});

		// Assert — refused naming the retirement and the working route, and the whole edit aborted.
		string text = SerializeToolText(callResult);
		text.Should().Contain("retired",
			because: "the refusal must say WHY the element cannot take a performer — its runtime ignores the options");
		text.Should().Contain("ActivityUserTask",
			because: "the refusal must route the caller to the Perform task element instead of dead-ending");
		DescribedElement callFree = await ReadTaskAsync(context, processName);
		callFree.Name.Should().Be("Task1",
			because: "any failed operation aborts the whole edit, so the half-configured Call element is not saved "
			+ "(the perform task remains the only task element)");
	}

	[Test]
	[Description("Over the real MCP path: addElement with a generic userTask naming PreconfiguredPageUserTask is REFUSED with the dedicated preconfiguredPage route in the message, and the aborted edit leaves no element behind. Before CrtProcessBuilder 1.6.6.88 the element was added with no page and failed at run time. Needs CrtProcessBuilder 1.6.6.299 on the stand (the create and modify floor; the behaviour arrived in 1.6.6.88).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses addElement of a generic userTask Pre-configured page")]
	public async Task ModifyBusinessProcess_Should_RefuseAddingAGenericUserTaskPreconfiguredPage() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpGenericPrePageAddE2e{Guid.NewGuid():N}";
		// Built here rather than through CreateProcessAsync, so an outdated sandbox package is reported as such
		// instead of as a failed arrange.
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildPerformTaskDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(SerializeToolText(created), "1.6.6.299");
		SerializeToolText(created).Should().Contain("created (UId:",
			because: $"the arrange must actually create '{processName}', or the test measures nothing");
		try {
			// Act
			CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = @"[ { ""op"": ""addElement"", ""element"": { ""name"": ""PrePage1"", ""type"": ""userTask"", ""userTaskName"": ""PreconfiguredPageUserTask"" } } ]"
			});

			// Assert
			string text = SerializeToolText(callResult);
			text.Should().Contain("PrePage1",
				because: "the refusal names the element the caller has to change");
			text.Should().Contain("type 'preconfiguredPage'",
				because: "the refusal must route the caller to the only element type that carries the page, its buttons and data sources");
			text.Should().Contain("get-process-page-facts",
				because: "the refusal says where the page's buttons and data sources are read from");
			DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
				new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = processName
				}));
			described.Elements.Should().NotContain(element => element.Name == "PrePage1",
				because: "a refused operation aborts the whole edit, so no unconfigured page element is saved");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[TestCase("AutoGeneratedPageUserTask", "Auto-generated page")]
	[TestCase("UserQuestionUserTask", "User dialog")]
	[Description("Over the real MCP path: addElement with a generic userTask naming AutoGeneratedPageUserTask or UserQuestionUserTask is REFUSED, naming the element types that do the job, and the aborted edit leaves no element behind. Nothing in CrtProcessBuilder can configure either task, so before 1.6.6.90 the element was added and the process then waited forever on a step no user could complete. Needs CrtProcessBuilder 1.6.6.299 on the stand (the create and modify floor; the behaviour arrived in 1.6.6.90).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses addElement of a user task it cannot configure")]
	public async Task ModifyBusinessProcess_Should_RefuseAddingAUserTaskItCannotConfigure(string userTaskName,
		string taskCaption) {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpUnconfigurableAddE2e{Guid.NewGuid():N}";
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildPerformTaskDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(SerializeToolText(created), "1.6.6.299");
		SerializeToolText(created).Should().Contain("created (UId:",
			because: $"the arrange must actually create '{processName}', or the test measures nothing");
		try {
			// Act
			CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = "[ { \"op\": \"addElement\", \"element\": { \"name\": \"Ask1\", \"type\": "
					+ "\"userTask\", \"userTaskName\": \"" + userTaskName + "\" } } ]"
			});

			// Assert
			string text = SerializeToolText(callResult);
			text.Should().Contain("Ask1", because: "the refusal names the element the caller has to change");
			text.Should().Contain(taskCaption, because: "the refusal names the task that cannot be built");
			text.Should().Contain("'openEditPage'",
				because: "the refusal names the element type that lets a user fill in a record instead");
			DescribeProcessResult described = ParseDescribeResult(await CallToolAsync(context, DescribeToolName,
				new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = processName
				}));
			described.Elements.Should().NotContain(element => element.Name == "Ask1",
				because: "a refused operation aborts the whole edit, so no element nobody can complete is saved");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path (ENG-103085): a filter nested inside a Read data block - on addElement and on setElement - is refused before anything is sent, each pointed to where the filter really goes (the element-level filter, the setFilter operation), and the process is left unchanged. Before the fix the server's serializer dropped the nested filter and the edit saved green.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses a filter nested inside readData")]
	public async Task ModifyBusinessProcess_Should_RefuseAFilterNestedInReadData() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpNestedFilterModE2e{Guid.NewGuid():N}";
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildPerformTaskDescriptor(processName)
		});
		SerializeToolText(created).Should().Contain("created (UId:",
			because: $"the arrange must actually create '{processName}', or the test measures nothing");
		try {
			// Act
			CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = """
					[
					  { "op": "addElement", "element": { "name": "ReadNested", "type": "readData",
					    "readData": { "source": "Contact", "filter": { "object": "Contact", "conditions": [] } } } },
					  { "op": "setElement", "elementName": "ReadNested",
					    "elementUpdate": { "readData": { "source": "Contact", "filter": { "object": "Contact" } } } }
					]
					"""
			});
			string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));

			// Assert
			string text = SerializeToolText(callResult);
			text.Should().Contain("'element.readData.filter' is not a key of the 'readData' block",
				because: "the addElement block's nested filter is refused instead of dropped");
			text.Should().Contain("ELEMENT-level 'filter'", because: "addElement is pointed to the element-level filter");
			text.Should().Contain("'elementUpdate.readData.filter'", because: "the setElement block's nested filter is refused too");
			text.Should().Contain("setFilter", because: "setElement is pointed to the setFilter operation");
			describeJson.Should().NotContain("ReadNested",
				because: "the refusal comes before anything is sent, so the process is left unchanged");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path: an element NAME sent in 'element' - the addElement OBJECT on the server - is refused by clio before anything is sent, on setElement pointed to 'elementName' and on addElement pointed to the element object. Sent, the server could not read the whole request and the caller saw only an unreadable response. The process named does not exist and nothing is built: a request that reached the server would be answered with a missing process, so a refusal that does not mention one proves the check fired first, and the stand is not written to. The environment has to be registered, because it is resolved before the check runs.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses a name in 'element' before sending")]
	public async Task ModifyBusinessProcess_Should_RefuseANameInElement_BeforeAnythingIsSent() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpStringElementE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult setResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """
				[ { "op": "setElement", "element": "SendInvoiceEmail",
				    "elementUpdate": { "email": { "attachments": [ { "processParameter": "Docs" } ] } } } ]
				"""
		});
		string setText = SerializeToolText(setResult);
		IgnoreWhenProcessBuilderIsBehind(setText, "1.6.6.299");
		CallToolResult addResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addElement", "element": "SendInvoiceEmail" } ]"""
		});
		string addText = SerializeToolText(addResult);

		// Assert - quote-free fragments: the text is a serialized envelope, so a double quote arrives escaped.
		setText.Should().Contain("Nothing was sent:",
			because: "a name in 'element' cannot be read by the server, so clio must stop the request itself");
		setText.Should().Contain("operations[0] (setElement",
			because: "the refusal names the operation the caller has to change");
		setText.Should().Contain("takes the element OBJECT that addElement adds",
			because: "the refusal says what 'element' really holds");
		setText.Should().Contain("Name an existing element with",
			because: "setElement is pointed to 'elementName', the key that names an existing element");
		setText.Should().Contain("SendInvoiceEmail", because: "the refusal repeats the caller's own element name");
		setText.Should().NotContainEquivalentOf("not found",
			because: "the process does not exist, so a request that reached the server would have been answered with "
				+ "a missing process - its absence proves nothing was sent");
		string.Join(" ", setResult.Content.OfType<TextContentBlock>().Select(block => block.Text))
			.Should().Contain("\"exit-code\":1",
				because: "a payload of the wrong shape is a caller error, exit code 1 - not -1, which means clio broke");
		addText.Should().Contain("Nothing was sent:", because: "addElement with a name in 'element' is refused too");
		addText.Should().Contain("operations[0] (addElement",
			because: "the refusal names the operation the caller has to change");
		addText.Should().Contain("as an object with its",
			because: "addElement adds a new element, so it is pointed to the element object rather than to a name");
		addText.Should().NotContain("Name an existing element with",
			because: "addElement has no existing element to name");
	}

	[Test]
	[Description("Over the real MCP path: one modify request adds two Read data elements without their block and finishes ONE of them with setElement.readData in the same request. Only the one still unconfigured at the END of the request is reported: the check is judged on the final schema, so the documented addElement -> setElement flow raises nothing for the element it completed, and the edit itself is not refused. Needs CrtProcessBuilder 1.6.6.299 on the stand (the create and modify floor; the behaviour arrived in 1.6.6.90).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process warns only about elements left unconfigured at the end of the request")]
	public async Task ModifyBusinessProcess_Should_WarnOnlyAboutElementsLeftUnconfigured() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpUnconfiguredWarnE2e{Guid.NewGuid():N}";
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildPerformTaskDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(SerializeToolText(created), "1.6.6.299");
		SerializeToolText(created).Should().Contain("created (UId:",
			because: $"the arrange must actually create '{processName}', or the test measures nothing");
		try {
			// Act
			CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = """
					[
					  { "op": "addElement", "element": { "name": "ReadLeftBare", "type": "readData" } },
					  { "op": "addElement", "element": { "name": "ReadFinished", "type": "readData" } },
					  { "op": "setElement", "elementName": "ReadFinished", "elementUpdate": { "readData": { "source": "Contact" } } }
					]
					"""
			});

			// Assert
			string text = SerializeToolText(callResult);
			text.Should().Contain("3 operation(s) applied",
				because: "an unconfigured element is a warning, not a refusal - the edit is saved");
			text.Should().Contain("Read data 'ReadLeftBare' has NO source object",
				because: "the element still without a source at the end of the request is reported");
			text.Should().NotContain("Read data 'ReadFinished'",
				because: "the element a later operation in the same request configured must not be reported - a "
					+ "warning about a state that no longer exists teaches the caller to ignore the channel");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path: an addMapping onto a PROCESS parameter touches no element, so a Read data element left without its source by an earlier request is not reported (ENG-102537: only elements the request touched are judged). A mapping that names an element AS WELL is refused by the mapping service before anything is tracked - measured on 1.6.6.91 - so this is the only shape a process-parameter mapping can take.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process does not warn about an untouched element when a mapping targets a process parameter")]
	public async Task ModifyBusinessProcess_Should_NotWarnAboutAnUntouchedElement_WhenAMappingTargetsAProcessParameter() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpProcParamMapE2e{Guid.NewGuid():N}";
		CallToolResult created = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildPerformTaskWithIntegerParameterDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(SerializeToolText(created), "1.6.6.299");
		SerializeToolText(created).Should().Contain("created (UId:",
			because: $"the arrange must actually create '{processName}', or the test measures nothing");
		try {
			CallToolResult added = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = """[ { "op": "addElement", "element": { "name": "ReadLeftBare", "type": "readData" } } ]"""
			});
			SerializeToolText(added).Should().Contain("Read data 'ReadLeftBare' has NO source object",
				because: "the arrange leaves an element the check would report whenever a request touches it");

			// Act
			CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = """[ { "op": "addMapping", "mapping": { "targetProcessParameter": "Attempts", "value": "3" } } ]"""
			});

			// Assert
			string text = SerializeToolText(callResult);
			text.Should().Contain("1 operation(s) applied", because: "the mapping onto the process parameter is saved");
			// On the WARNINGS, not the whole reply: the write digest lists every element of the saved process by name
			// (ENG-103023), so the untouched element's name is in the reply whether or not it was judged.
			IReadOnlyList<CommandLogMessageEnvelope> output = McpCommandExecutionParser.Extract(callResult).Output ?? [];
			output.Should().NotContain(message => message.MessageType == LogDecoratorType.Warning
					&& message.Value != null && message.Value.Contains("ReadLeftBare"),
				because: "the request changed no element, so the element left bare earlier is not judged");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path: mapping a type-incompatible source (an Integer process parameter) onto the Perform task's Lookup->Contact performer parameter is rejected with the incompatible-types diagnosis and the edit is not persisted.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process rejects a type-incompatible mapping onto the performer lookup")]
	public async Task ModifyBusinessProcess_Should_RejectTypeIncompatibleMapping_OntoPerformerLookup() {
		// Arrange — the descriptor carries an Integer parameter to misuse as the source.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpIncompatMapE2e{Guid.NewGuid():N}";
		await CreateProcessAsync(context, processName, BuildPerformTaskWithIntegerParameterDescriptor(processName));

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = """[ { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "OwnerId", "processParameter": "Attempts" } } ]"""
		});

		// Assert
		SerializeToolText(callResult).Should().Contain("incompatible data value types",
			because: "the type-compatibility gate is what stops a value the runtime could never assign to the performer");
		DescribedElement task = await ReadTaskAsync(context, processName);
		task.Parameters.Should().NotContain(parameter => parameter.Name == "OwnerId",
			because: "the rejected mapping was discarded, so the performer parameter stays unbound");
	}

	/// <summary>
	/// "All employees" — the base-seed SysAdminUnit role with the same UId on every stand. Used both as a
	/// REAL role (the performer tests resolve it by name, and this id is what the stored macro carries) and
	/// as the canonical WRONG-ENTITY id for the Contact-typed <c>OwnerId</c> in the rejection test.
	/// </summary>
	private const string AllEmployeesRoleId = "a29a3ba5-4b0d-de11-9a51-005056c00008";

	/// <summary>
	/// The Supervisor CONTACT — base-seed, same UId on every stand. Measured on the target stand: the
	/// Supervisor <c>SysAdminUnit</c> is a DIFFERENT id (7f3b869f-…), so the pair also proves the
	/// reference-existence guard distinguishes the two tables rather than matching a shared Guid. The
	/// bare-Guid performer tests need an id that EXISTS, because the guard refuses an invented one by design.
	/// </summary>
	private const string SupervisorContactId = "410006e1-ca4e-4502-a9ec-e54d922d2c00";

	/// <summary>
	/// "To do" — a base-seed ActivityCategory row with the same UId on every stand: the platform runtime
	/// itself hardcodes this Guid as the category fallback in <c>ActivityUserTask</c>, which is what makes
	/// asserting the literal safe against any environment this suite runs on.
	/// </summary>
	private const string ToDoActivityCategoryId = "f51c4643-58e6-df11-971b-001d60e938c6";

	/// <summary>
	/// The en-US display name of <see cref="ToDoActivityCategoryId"/> — what the designer shows in place of the id
	/// for an English-culture caller. The row is base seed on every stand this suite runs on.
	/// <para>A PROFILE-CULTURE value, and debug it as one: the server reads the name through the platform's entity
	/// read (<c>Entity.FetchFromDB</c> → <c>EntitySchemaQuery</c>), which localizes to the CALLER's culture with a
	/// fallback to the stand's primary language. So this literal holds only while the MCP user's profile culture
	/// is en-US; under ru-RU the same call yields "Выполнить". The assertions therefore check the SHAPE of the
	/// value (present, and not a Guid) rather than this literal — see
	/// <see cref="AssertResolvedDisplayName"/>. The literal is kept for the writes that need the name.</para>
	/// </summary>
	private const string ToDoActivityCategoryName = "To do";

	/// <summary>
	/// The culture-independent half of the display-name contract: a resolved name is PRESENT and is NOT the record
	/// id. The exact word depends on the MCP user's profile culture on the stand (the server localizes it), so
	/// asserting <see cref="ToDoActivityCategoryName"/> literally would make the suite fail on any non-English
	/// profile while proving nothing more than this does: the defect was the Guid, and the Guid is what is ruled out.
	/// </summary>
	private static void AssertResolvedDisplayName(string valueDisplay, string rawValue) {
		valueDisplay.Should().NotBeNullOrWhiteSpace(
			because: "the server resolves the referenced record's name into the display value; an absent one means the "
				+ "stand could not name the record, which this suite's base-seed category must never be");
		Guid.TryParse(valueDisplay, out _).Should().BeFalse(
			because: "the display value must be a NAME - the raw record id in that slot is exactly the designer defect "
				+ "ENG-96325 removed");
		valueDisplay.Should().NotBeEquivalentTo(rawValue,
			because: "the display value must differ from the stored value it labels - equality would mean the id was "
				+ "echoed back in a shape the Guid check did not recognise");
		valueDisplay.Should().NotContainEquivalentOf("error",
			because: "a message leaking through the name read would be non-empty and non-Guid and still be wrong");
		valueDisplay.Should().NotContain("[#",
			because: "on an element parameter the display value is the record's plain name, never a macro - a macro "
				+ "here means the change-data rendering path was applied to the wrong slot");
	}

	/// <summary>
	/// The ActivityCategory OBJECT's schema UId — the first segment of a fixed-lookup macro naming a category
	/// record. Only the macro-round-trip test needs it: everywhere else the parameter's own reference object
	/// supplies the typing.
	/// </summary>
	private const string ActivityCategoryObjectUId = "961e2086-a12b-4d27-b095-40b1e64d6cc0";

	/// <summary>
	/// "High" — a base-seed ActivityPriority row, same-UId-everywhere for the same reason as the category
	/// above (the shipped <c>ActivityUserTask</c> metadata hardcodes its sibling "Medium"
	/// ab96fa02-7fe6-df11-971b-001d60e938c6 as the default). High is chosen BECAUSE it is not the default,
	/// so the read-back discriminates an applied write from the shipped default.
	/// </summary>
	private const string HighActivityPriorityId = "d625a9fc-7ee6-df11-971b-001d60e938c6";

	private static string ConfigurePerformTaskOperations() =>
		$$"""
		[
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "Recommendation", "value": "Call the client about the renewal" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "OwnerId", "expression": "[#SysVariable.CurrentUserContact#]" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "InformationOnStep", "value": "Check the last invoice before calling" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "Duration", "value": "2" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "DurationPeriod", "value": "2" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "StartIn", "value": "1" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "StartInPeriod", "value": "1" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "RemindBefore", "value": "30" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "RemindBeforePeriod", "value": "0" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ShowExecutionPage", "value": "true" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ShowInScheduler", "value": "true" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityCategory", "value": "{{ToDoActivityCategoryId}}" } },
		  { "op": "addMapping", "mapping": { "elementName": "Task1", "elementParameter": "ActivityPriority", "value": "{{HighActivityPriorityId}}" } }
		]
		""";

	private static string MapOutputsDownstreamOperations() =>
		"""
		[
		  { "op": "addMapping", "mapping": { "targetProcessParameter": "FirstTaskActivityId", "sourceElement": "Task1", "sourceElementParameter": "CurrentActivityId" } },
		  { "op": "addMapping", "mapping": { "targetProcessParameter": "FirstTaskResultId", "sourceElement": "Task1", "sourceElementParameter": "ActivityResult" } }
		]
		""";

	private static string BuildTwoTaskDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Output Source E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "Task1", "type": "performTask", "caption": "First task" },
		    { "name": "Task2", "type": "performTask", "caption": "Second task" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "Task1" },
		    { "source": "Task1", "target": "Task2" },
		    { "source": "Task2", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "FirstTaskActivityId", "type": "Guid", "direction": "Variable" },
		    { "name": "FirstTaskResultId", "type": "Guid", "direction": "Variable" }
		  ]
		}
		""";

	private static string BuildPerformTaskWithIntegerParameterDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Incompatible Mapping E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "Task1", "type": "performTask", "caption": "Perform task" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "Task1" },
		    { "source": "Task1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "Attempts", "type": "Integer", "direction": "Variable" }
		  ]
		}
		""";

	/// <summary>
	/// Creates the process and asserts the create itself succeeded. An unchecked create turns every later
	/// assertion into a statement about a process that does not exist.
	/// </summary>
	/// <remarks>
	/// The success LINE, not <c>IsError</c> alone: clio-run reports a refused build with exit code 1 inside the
	/// payload while <c>isError</c> stays null, so an IsError-only gate cannot fail for a refusal. Without this the
	/// arrange's refusal — an older CrtProcessBuilder on the stand being the likely cause — surfaces much later as
	/// a Single(...) or null-reference failure in the act stage, pointing the reader at the wrong subsystem
	/// instead of showing the server's message.
	/// </remarks>
	private static async Task CreateProcessAsync(ArrangeContext context, string processName, string descriptor) {
		CallToolResult result = await CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});
		result.IsError.Should().NotBeTrue(
			because: $"the arrange must actually create '{processName}', or the test measures nothing");
		SerializeToolText(result).Should().Contain("created (UId:",
			because: "only a genuinely successful build logs the created-schema line; IsError stays null on a "
				+ "refusal, so without this the arrange's failure is read as success");
	}

	/// <summary>Applies operations and asserts the edit succeeded, returning the result so a caller can read its notices.</summary>
	private static async Task<CallToolResult> ModifyExpectingSuccessAsync(ArrangeContext context,
			string processName, string operations) {
		CallToolResult result = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = operations
		});
		result.IsError.Should().NotBeTrue(because: "the platform must accept the shape this package writes");
		SerializeToolText(result).Should().Contain("edited (",
			because: "the success line is what distinguishes an applied edit from a refusal the test would otherwise read as success");
		return result;
	}

	/// <summary>Reads the perform task itself through the TYPED describe model.</summary>
	private static async Task<DescribedElement> ReadTaskAsync(ArrangeContext context, string processName) {
		CallToolResult callResult = await CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["mode"] = "full",
			["process-name"] = processName
		});
		DescribeProcessResult described = ParseDescribeResult(callResult);
		return described.Elements.Single(element => element.Name == "Task1");
	}

	/// <summary>Reads the perform task's connections through the TYPED describe model.</summary>
	private static async Task<IReadOnlyList<DescribedConnection>> ReadConnectionsAsync(ArrangeContext context,
			string processName) {
		return (await ReadTaskAsync(context, processName)).Connections ?? [];
	}

	private static async Task<DescribedConnection> ReadConnectionAsync(ArrangeContext context, string processName,
			string column) {
		IReadOnlyList<DescribedConnection> connections = await ReadConnectionsAsync(context, processName);
		return connections.Single(connection => connection.Column == column);
	}

	/// <summary>
	/// Concatenates the tool result's text blocks. Serializing the whole result escapes the payload, so a literal
	/// with quotes in it can never match — which is how three of these assertions were unfalsifiable at first.
	/// </summary>
	private static string SerializeToolText(CallToolResult callResult) =>
		string.Join("\n", callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));

	/// <summary>
	/// A process whose single task is a PERFORM TASK — the one connection-capable user task with no
	/// CreateActivity gate, so a connections failure here can never be the effectiveness rule — plus a Guid
	/// process parameter to bind from.
	/// </summary>
	private static string BuildPerformTaskDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Connections E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "Task1", "type": "performTask", "caption": "Perform task" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "Task1" },
		    { "source": "Task1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "AccountRef", "type": "Guid", "direction": "Variable" }
		  ]
		}
		""";

	private static string SetAccountConnectionFromProcessParameterOperations() =>
		"""
		[ { "op": "setConnections", "elementName": "Task1", "connections": [ { "column": "Account", "processParameter": "AccountRef" } ] } ]
		""";

	private static string SetConnectionFromRecordIdOperations(string column, Guid recordId) =>
		$$"""
		[ { "op": "setConnections", "elementName": "Task1", "connections": [ { "column": "{{column}}", "recordId": "{{recordId}}" } ] } ]
		""";

	private static string ClearConnectionOperations(string column) =>
		$$"""
		[ { "op": "clearConnections", "elementName": "Task1", "connections": [ { "column": "{{column}}" } ] } ]
		""";

	private static string SetAccountConnectionFromDateConstantOperations() =>
		"""
		[ { "op": "setConnections", "elementName": "Task1", "connections": [ { "column": "Account", "expression": "[#DateValue.2026-01-01#]" } ] } ]
		""";

	[Test]
	[Description("clio#1300 over the real MCP path: a Modify data element's object is a Lookup on the schema registry, and the EntitySchemaUId describe reports for it re-submits through addMapping unchanged - the object stays Contact. Before the fix the value describe returned was refused with 'no SysSchema record has this id'. Needs CrtProcessBuilder 1.6.6.67 or later on the stand.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process re-submits the described object of a schema-registry Lookup")]
	public async Task ModifyBusinessProcess_Should_ResubmitTheDescribedObject_WhenAddMappingTargetsASchemaRegistryLookup() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSchemaRefE2e{Guid.NewGuid():N}";
		try {
			await CreateProcessAsync(context, processName, BuildSchemaReferenceDescriptor(processName));
			(_, string contactSchemaUId) = await ReadRootRegistryRowAsync(context, "Contact");
			string described = (await DescribeSchemaReferenceProcessAsync(context, processName)).Elements
				.Single(e => e.Name == "ChangeData1").Parameters.Single(p => p.Name == "EntitySchemaUId").Value;

			// Act - ModifyExpectingSuccessAsync asserts the success line, not merely the absence of a refusal
			await ModifyExpectingSuccessAsync(context, processName,
				AddMappingOperation("ChangeData1", "EntitySchemaUId", described));
			DescribeProcessResult resubmitted = await DescribeSchemaReferenceProcessAsync(context, processName);

			// Assert
			described.Should().BeEquivalentTo(contactSchemaUId,
				because: "the changeData block stores the schema UId, which describe reports verbatim");
			JsonElement changeData = resubmitted.Elements.Single(e => e.Name == "ChangeData1")
				.AdditionalData["changeData"];
			changeData.GetProperty("source").GetString().Should().Be("Contact",
				because: "re-submitting the described value is a no-op on the object, not a change of it");
			changeData.GetProperty("sourceSchemaUId").GetString().Should().BeEquivalentTo(contactSchemaUId,
				because: "what is stored is still the UId the runtime's GetInstanceByUId loads");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("addMapping only keeps a data element's object, over the real MCP path. Setting one on an Add data element that has none, changing a Modify data element's object to Account, and passing Contact's registry ROW Id (the view's primary column, which the runtime cannot load) are each refused, naming setElement.<block> or the schema UId to pass - and the element keeps its object. The block re-checks what this route cannot: dependent mappings, the values for the new object, a filter written for the old one. Needs CrtProcessBuilder 1.6.6.67 or later on the stand.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process refuses to set or change a data element's object through addMapping")]
	public async Task ModifyBusinessProcess_Should_RefuseToSetOrChange_ADataElementsObject() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSchemaKeepE2e{Guid.NewGuid():N}";
		try {
			await CreateProcessAsync(context, processName, BuildSchemaReferenceDescriptor(processName));
			(string contactRowId, string contactSchemaUId) = await ReadRootRegistryRowAsync(context, "Contact");
			(_, string accountSchemaUId) = await ReadRootRegistryRowAsync(context, "Account");

			// Act - one refusal per call, so each message is about one case
			string set = await ModifyExpectingRefusalAsync(context, processName,
				AddMappingOperation("AddData1", "EntitySchemaId", contactSchemaUId));
			string change = await ModifyExpectingRefusalAsync(context, processName,
				AddMappingOperation("ChangeData1", "EntitySchemaUId", accountSchemaUId));
			string rowId = await ModifyExpectingRefusalAsync(context, processName,
				AddMappingOperation("ChangeData1", "EntitySchemaUId", contactRowId));
			DescribeProcessResult after = await DescribeSchemaReferenceProcessAsync(context, processName);

			// Assert
			set.Should().Contain("holds no object yet",
				because: "setting an object skips the block's first-configuration checks");
			set.Should().Contain("setElement.addData {source:", because: "the refusal names the route that sets one");
			change.Should().Contain("is a different object", because: "the refusal says why the value was not taken");
			change.Should().Contain("setElement.changeData {source:",
				because: "the refusal names the route that re-checks the element for the new object");
			rowId.Should().Contain("is not the UId of an object",
				because: "a registry row Id is accepted as a row of the view but the runtime cannot load it");
			after.Elements.Single(e => e.Name == "ChangeData1").AdditionalData["changeData"].GetProperty("source")
				.GetString().Should().Be("Contact", because: "every refused call left the element on its object");
			DescribedElement addData = after.Elements.Single(e => e.Name == "AddData1");
			(addData.AdditionalData != null && addData.AdditionalData.TryGetValue("addData", out JsonElement block)
					&& block.ValueKind == JsonValueKind.Object && block.TryGetProperty("source", out JsonElement source)
						? source.GetString()
						: null)
				.Should().BeNull(because: "the refused set left the Add data element without an object - describe "
					+ "reports its block as null");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	/// <summary>Applies operations that must be REFUSED and returns the refusal text.</summary>
	private static async Task<string> ModifyExpectingRefusalAsync(ArrangeContext context, string processName,
		string operations) {
		CallToolResult result = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = operations
		});
		string text = SerializeToolText(result);
		text.Should().NotContain("edited (", because: "a refused edit must not be applied");
		return text;
	}

	private static string AddMappingOperation(string elementName, string elementParameter, string value) =>
		JsonSerializer.Serialize(new object[] {
			new Dictionary<string, object> {
				["op"] = "addMapping",
				["mapping"] = new Dictionary<string, string> {
					["elementName"] = elementName, ["elementParameter"] = elementParameter, ["value"] = value
				}
			}
		});

	private static async Task<DescribeProcessResult> DescribeSchemaReferenceProcessAsync(ArrangeContext context,
		string processName) =>
		ParseDescribeResult(await CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
			["mode"] = "full",
			["environment-name"] = context.EnvironmentName, ["process-name"] = processName
		}));

	/// <summary>
	/// A schema's ROOT row in the registry view: its row Id (the view's primary column) and its schema UId. The
	/// view also lists one row per package extending the schema, each with its own pair; ExtendParent picks the
	/// root.
	/// </summary>
	private static async Task<(string RowId, string SchemaUId)> ReadRootRegistryRowAsync(ArrangeContext context,
		string schemaName) {
		CallToolResult result = await context.Session.CallToolAsync(ClioRunTool.ToolName,
			new Dictionary<string, object?> {
				["command"] = ExecuteEsqTool.ToolName,
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["query"] = JsonSerializer.Deserialize<JsonElement>($$"""
						{ "rootSchemaName": "VwSysEntitySchemaInWorkspace", "operationType": 0, "allColumns": false,
						  "columns": { "items": {
						    "Id": { "expression": { "expressionType": 0, "columnPath": "Id" } },
						    "UId": { "expression": { "expressionType": 0, "columnPath": "UId" } } } },
						  "filters": { "filterType": 6, "logicalOperation": 0, "items": {
						    "name": { "filterType": 1, "comparisonType": 3,
						      "leftExpression": { "expressionType": 0, "columnPath": "Name" },
						      "rightExpression": { "expressionType": 2, "parameter": { "dataValueType": 1, "value": "{{schemaName}}" } } },
						    "root": { "filterType": 1, "comparisonType": 3,
						      "leftExpression": { "expressionType": 0, "columnPath": "ExtendParent" },
						      "rightExpression": { "expressionType": 2, "parameter": { "dataValueType": 12, "value": false } } } } } }
						""")
				}
			}, context.CancellationTokenSource.Token);
		ExecuteEsqResponse response = EntitySchemaStructuredResultParser.Extract<ExecuteEsqResponse>(result);
		response.Success.Should().BeTrue(because: $"arrange: the registry view must be readable to pick {schemaName}'s row");
		JsonElement row = response.Rows!.Value.EnumerateArray().Single();
		return (row.GetProperty("Id").GetString()!, row.GetProperty("UId").GetString()!);
	}

	private static string BuildSchemaReferenceDescriptor(string processName) =>
		JsonSerializer.Serialize(new Dictionary<string, object> {
			["name"] = processName,
			["caption"] = "Schema reference E2E",
			["packageName"] = "Custom",
			["elements"] = new object[] {
				new Dictionary<string, object> { ["name"] = "Start1", ["type"] = "startEvent", ["caption"] = "Start" },
				new Dictionary<string, object> {
					["name"] = "AddData1", ["type"] = "userTask", ["userTaskName"] = "AddDataUserTask",
					["caption"] = "Add data"
				},
				new Dictionary<string, object> {
					["name"] = "ChangeData1", ["type"] = "changeData", ["caption"] = "Modify data",
					["changeData"] = new Dictionary<string, object> {
						["source"] = "Contact",
						["values"] = new object[] {
							new Dictionary<string, string> { ["column"] = "JobTitle", ["value"] = "e2e" }
						}
					}
				},
				new Dictionary<string, object> { ["name"] = "End1", ["type"] = "endEvent", ["caption"] = "End" }
			},
			["flows"] = new object[] {
				new Dictionary<string, string> { ["source"] = "Start1", ["target"] = "AddData1" },
				new Dictionary<string, string> { ["source"] = "AddData1", ["target"] = "ChangeData1" },
				new Dictionary<string, string> { ["source"] = "ChangeData1", ["target"] = "End1" }
			}
		});

	private static DescribeProcessResult ParseDescribeResult(CallToolResult callResult) {
		JsonSerializerOptions options = new() { PropertyNameCaseInsensitive = true };
		JsonElement content = JsonSerializer.SerializeToElement(callResult.Content);
		foreach (JsonElement block in content.EnumerateArray()) {
			if (!block.TryGetProperty("text", out JsonElement textElement)
					|| textElement.ValueKind != JsonValueKind.String) {
				continue;
			}
			string? envelopeJson = textElement.GetString();
			if (string.IsNullOrWhiteSpace(envelopeJson) || !envelopeJson.TrimStart().StartsWith("{", StringComparison.Ordinal)) {
				continue;
			}
			using JsonDocument envelope = JsonDocument.Parse(envelopeJson);
			if (!envelope.RootElement.TryGetProperty("execution-log-messages", out JsonElement messages)
					|| messages.ValueKind != JsonValueKind.Array) {
				continue;
			}
			foreach (JsonElement message in messages.EnumerateArray()) {
				if (!message.TryGetProperty("value", out JsonElement value) || value.ValueKind != JsonValueKind.String) {
					continue;
				}
				string? graphJson = value.GetString();
				if (string.IsNullOrWhiteSpace(graphJson) || !graphJson.TrimStart().StartsWith("{", StringComparison.Ordinal)) {
					continue;
				}
				try {
					DescribeProcessResult? graph = JsonSerializer.Deserialize<DescribeProcessResult>(graphJson, options);
					if (graph is { SchemaUId: not null }) {
						return graph;
					}
				} catch (JsonException) {
					// Not the structured-graph log message; keep scanning.
				}
			}
		}
		throw new InvalidOperationException("The describe-business-process MCP result did not contain a structured graph.");
	}

	private static async Task<CallToolResult> CallToolAsync(ArrangeContext context, string toolName,
		Dictionary<string, object?> args) {
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		toolNames.Should().Contain(toolName,
			because: $"the {toolName} tool must be discoverable via the get-tool-contract compact index before the end-to-end call");
		return await context.Session.CallToolAsync(
			toolName, new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
	}

	#region Timer start (ENG-91849)

	[Test]
	[Description("TC-I-04: addElement adds a timerStart NEXT TO an existing Simple start (addElement + addFlow to the end), and describe reads both starts back - the Simple start untouched and the timer scheduled in 2090. The process is deleted in finally.")]
	[AllureTag(ModifyBusinessProcessTool.ModifyBusinessProcessToolName)]
	[AllureName("modify-business-process adds a timer start beside the Simple start")]
	public async Task ModifyBusinessProcess_Should_AddATimerStartBesideTheSimpleStart() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("AddBeside");
			await Timers.ArrangeProcessAsync(context, created, processName,
				Timers.Descriptor(processName, [], withSimpleStart: true), "the Simple start process");

			// Act
			CallToolResult modified = await Timers.ModifyAsync(context, processName, $$"""
				[ { "op": "addElement", "element": {{Timers.TimerElementJson("Nightly", Timers.DailyTimerJson())}} },
				  { "op": "addFlow", "source": "Nightly", "target": "End1" } ]
				""");

			// Assert
			ShouldHaveLanded(modified, "adding a timer start beside the Simple start is an ordinary edit");
			JsonObject graph = await Timers.DescribeGraphAsync(context, processName);
			Timers.SimpleStarts(graph).Should().ContainSingle(because: "the Simple start stays");
			Timers.TimerStarts(graph).Should().ContainSingle(because: "the timer start was added")
				.Which["name"]!.GetValue<string>().Should().Be("Nightly", because: "it keeps the name it was added with");
			Timers.ShouldBeScheduledInTheFarFuture(Timers.TimerBlock(Timers.Element(graph, "Nightly")),
				"the added timer");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-05: the replace recipe - removeElement the Simple start, addElement a timerStart, addFlow to the end - leaves a process with ONE start, the timer, scheduled in 2090. The process is deleted in finally.")]
	[AllureTag(ModifyBusinessProcessTool.ModifyBusinessProcessToolName)]
	[AllureName("modify-business-process replaces the Simple start with a timer start")]
	public async Task ModifyBusinessProcess_Should_ReplaceTheSimpleStartWithATimerStart() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("Replace");
			await Timers.ArrangeProcessAsync(context, created, processName,
				Timers.Descriptor(processName, [], withSimpleStart: true), "the Simple start process");

			// Act
			CallToolResult modified = await Timers.ModifyAsync(context, processName, $$"""
				[ { "op": "removeElement", "elementName": "Start1" },
				  { "op": "addElement", "element": {{Timers.TimerElementJson("Nightly", Timers.DailyTimerJson())}} },
				  { "op": "addFlow", "source": "Nightly", "target": "End1" } ]
				""");

			// Assert
			ShouldHaveLanded(modified, "replacing the Simple start with a timer start is an ordinary edit");
			JsonObject graph = await Timers.DescribeGraphAsync(context, processName);
			Timers.SimpleStarts(graph).Should().BeEmpty(because: "the Simple start was removed");
			Timers.TimerStarts(graph).Should().ContainSingle(because: "the timer start is the process's only start");
			Timers.ShouldBeScheduledInTheFarFuture(Timers.TimerBlock(Timers.Element(graph, "Nightly")),
				"the replacing timer");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-06: setTimer changes a timer start's schedule IN PLACE - the element keeps its UId and name (and with them its scheduler job key), the stored cron moves from the day schedule to the week one and the timer stays scheduled in 2090 - while setElement carrying a timer is refused before anything is sent, pointing to setTimer. The process is deleted in finally.")]
	[AllureTag(ModifyBusinessProcessTool.ModifyBusinessProcessToolName)]
	[AllureName("modify-business-process changes a timer schedule in place with setTimer")]
	public async Task ModifyBusinessProcess_Should_ChangeATimerScheduleInPlace_WithSetTimer() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("SetTimer");
			await Timers.ArrangeProcessAsync(context, created, processName, Timers.Descriptor(processName,
				[("Nightly", Timers.TimerElementJson("Nightly", Timers.DailyTimerJson()))]), "the day timer process");
			JsonObject before = Timers.Element(await Timers.DescribeGraphAsync(context, processName), "Nightly");

			// Act
			CallToolResult changed = await Timers.ModifyAsync(context, processName, $$"""
				[ { "op": "setTimer", "elementName": "Nightly",
				    "timer": { "schedule": "week", "daysOfWeek": [ "tue" ], "at": "04:45", "start": "{{Timers.FarFutureStart}}" } } ]
				""");
			CallToolResult refused = await Timers.ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Nightly", "elementUpdate": { "timer": { "schedule": "day" } } } ]
				""");

			// Assert
			ShouldHaveLanded(changed, "setTimer on an existing timer start is an ordinary edit");
			JsonObject after = Timers.Element(await Timers.DescribeGraphAsync(context, processName), "Nightly");
			Text(after, "uid").Should().Be(Text(before, "uid"),
				because: "setTimer keeps the element, so its scheduler job key does not change");
			JsonObject timer = Timers.TimerBlock(after);
			Text(timer, "schedule").Should().Be("week", because: "the schedule group was replaced as a whole");
			Text(timer, "storedCron").Should().NotBe(Text(Timers.TimerBlock(before), "storedCron"),
				because: "the stored cron follows the new schedule");
			Text(timer, "timeZone").Should().Be(Timers.Zone, because: "a zone not sent is kept as stored");
			(Text(timer, "start") ?? string.Empty).Should().StartWith("2090-01-01T00:00",
				because: "a kind change clears the window unless it is sent, so the case sends the far-future start again");
			ToolText(refused).Should().Contain("Nothing was sent",
				because: "clio refuses a setElement timer before sending it");
			ToolText(refused).Should().Contain("setTimer",
				because: "the refusal points to the operation that changes a timer start's schedule");
			// Last: an unavailable scheduler read Ignores the case, and every other check has run by then.
			Timers.ShouldBeScheduledInTheFarFuture(timer, "the changed timer");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	private static async Task<ArrangeContext> ArrangeAsync(bool requireReachableEnvironment) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (requireReachableEnvironment) {
			if (string.IsNullOrWhiteSpace(environmentName)) {
				Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName (with the ProcessDesignService package) to run modify-business-process MCP E2E.");
			}
			if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
				Assert.Ignore($"modify-business-process MCP E2E requires a reachable configured sandbox environment. '{environmentName}' was not reachable.");
			}
		}
		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(3));
		McpServerSession session = await McpServerSession.StartAsync(settings, cancellationTokenSource.Token);
		return new ArrangeContext(session, cancellationTokenSource, environmentName);
	}

	private sealed record ArrangeContext(
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource,
		string? EnvironmentName) : IAsyncDisposable {
		public async ValueTask DisposeAsync() {
			await Session.DisposeAsync();
			CancellationTokenSource.Dispose();
		}
	}
}
