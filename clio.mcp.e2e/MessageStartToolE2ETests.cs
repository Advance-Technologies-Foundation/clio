using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Timers = Clio.Mcp.E2E.Support.Mcp.TimerStartE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.IntermediateEventsE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerStoredReads;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the message start (<c>messageStart</c>) - a second entry of a run that is already going,
/// continued by a <c>messageThrow</c> of the same name - over the real MCP path: create, modify (a start added beside
/// another, a start replaced, a rename), describe, validate-process-graph and run-process.
/// <para>Stand prerequisites: a CrtProcessBuilder at <see cref="IntermediateEventsE2ESupport.MinimumPackageVersion"/>
/// or newer (otherwise every case is Ignored) and a core that interprets new processes: a compiled process never enters
/// a message start, so the cases that depend on it are Ignored there. The run cases also need
/// <c>McpE2E:AllowDestructiveMcpTests</c>. The processes go into <c>McpE2E:Sandbox:PackageName</c> (<c>Custom</c> when
/// it is not set), which must accept edits. A message start and a message throw write no element log row, so the proof of
/// a run is always the step AFTER them.</para>
/// <para>Every case builds its own <c>UsrClioBpIevMst*</c> processes and removes them, newest first, in <c>finally</c>.
/// Strictly sequential: schema writes in a parallel burst take a .NET Framework stand's app pool down.</para>
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class MessageStartToolE2ETests {

	private const string CreateToolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;
	private const string ModifyToolName = ModifyBusinessProcessTool.ModifyBusinessProcessToolName;

	/// <summary>The build token describe reports for a message start (lower case).</summary>
	private const string MessageStartBuildType = "messagestart";

	/// <summary>The part of the server's notice that says no start of the process can begin a run.</summary>
	private const string NothingBeginsNotice = "Nothing in this process can begin a run";

	/// <summary>The part of the server's notice that says no throw a run can reach sends the start's message.</summary>
	private const string NeverRunsNotice = "sends on a path that a run of this process can take";

	/// <summary>The part of the server's notice about a parallel gateway directly after a message start.</summary>
	private const string GatewayNotice = "stands directly after the message start";

	/// <summary>The part of the server's notice about an end that stops the other branch.</summary>
	private const string EndNotice = "a terminate end, before a parallel join that waits for both branches";

	#region Methods: Tests - create and describe

	[Test]
	[Description("TC-I-01: A create builds the canonical shape - a simple start, a messageThrow and a step, and a messageStart of the same name with its own step, both led into one parallel join - with no notice; describe reads the start back as messagestart with its message name and its one flow to its step.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds a message start and describe reads it back")]
	[AllureDescription("Builds the canonical message start process and checks the described element, its flow and that no notice is given.")]
	public async Task CreateBusinessProcess_Should_BuildAMessageStart_AndDescribeIt() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstCreate");
			string messageName = NewSignalName("Mst");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName,
				CanonicalDescriptor(processName, messageName, messageName));

			// Assert
			ShouldHaveBuilt(callResult, "a message start whose message the main path sends is an ordinary create");
			IgnoreWhenNewProcessesRunCompiled(context, callResult);
			WarningText(callResult).Should().BeEmpty(because: "the working shape gives nothing to warn about");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			JsonObject start = Element(graph, "Message1");
			Text(start, "buildType").Should().Be(MessageStartBuildType, because: "describe reports the element's build token");
			Text(Block(start, "messageStart"), "name").Should().Be(messageName, because: "the message name reads back");
			Flows(graph).Where(flow => flow.Source == "Message1").Should().Equal([("Message1", "BranchStep")],
				because: "the start has its one flow, to its own step");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[TestCase("""{ "name": "Message1", "type": "messageStart" }""", "requires a 'messageStart' block", false,
		TestName = "Message start without its block")]
	[TestCase("""{ "name": "Message1", "type": "messageStart", "messageStart": { "name": "  " } }""",
		"must not be empty", false, TestName = "Message start with a blank name")]
	[TestCase("""{ "name": "Message1", "type": "messageStart", "messageStart": { "name": "a\"b" } }""",
		"double quote", false, TestName = "Message start with a quoted name")]
	[TestCase("""{ "name": "Message1", "type": "messageStart", "signal": { "name": "UsrMstRefused" } }""",
		"in its own 'messageStart' block", false, TestName = "Message start with a signal block")]
	[TestCase("""{ "name": "Message1", "type": "messageStart", "messageStart": { "name": "UsrMstRefused" } }""",
		"'Message1' must not have an incoming flow", true, TestName = "Message start with a flow into it")]
	[Description("TC-I-02: A message start with no block, a blank name, a quoted name, its name in a signal block, or a flow leading into it is refused, naming what to correct, and nothing is created: describe of the process name answers that it was not found.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process refuses an unusable message start and creates nothing")]
	[AllureDescription("Sends one unusable message start per case and checks the refusal and that nothing was saved.")]
	public async Task CreateBusinessProcess_Should_RefuseAnUnusableMessageStart_AndCreateNothing(string elementJson,
			string expectedFragment, bool withAFlowIntoIt) {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstRefuse");
			string descriptor = Descriptor(processName, [SimpleStartJson, elementJson, EndJson("End1")],
				[("Start1", withAFlowIntoIt ? "Message1" : "End1"), ("Message1", "End1")]);

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldBeRefused(callResult, "an unusable message start is refused before anything is saved");
			LogText(callResult).Should().Contain(expectedFragment, because: "the refusal names what to correct");
			CallToolResult described = await ProcessDesignerE2EArrange.DescribeAsync(context, processName);
			JsonSerializer.Serialize(described).Should().Contain("was not found",
				because: "a refused build creates nothing, so describing it finds no process");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-06: The stored metadata of a message start the builder wrote equals the one the process designer stores: the same class, palette item and interrupting flag, the message name in the same key, and no other key beyond identity, position and logging.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process stores a message start as the designer does")]
	[AllureDescription("Reads the built message start from the stored schema metadata and compares it with the designer's capture.")]
	public async Task CreateBusinessProcess_Should_StoreAMessageStart_AsTheDesignerDoes() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstStored");
			string messageName = NewSignalName("MstStored");
			await ArrangeProcessAsync(context, created, processName,
				CanonicalDescriptor(processName, messageName, messageName), "the process whose stored start is read");
			string startUId = Text(Element(await DescribeGraphAsync(context, processName), "Message1"), "uid")!;

			// Act
			JsonObject stored = JsonNode.Parse(await ReadLastElementNodeAsync(context, processName, startUId))!.AsObject();

			// Assert
			// The designer's element is fixture MS1-MessageStart.json of the crt-process-builder repository. The keys left
			// out are the ones its unit test leaves out: identity, container, position, size, logging and parameters.
			string[] perElementKeys = ["UId", "A2", "A3", "A4", "A5", "BL3", "BL8", "BN2", "BO3", "IL2", "FC1"];
			stored.Select(member => member.Key).Except(perElementKeys).Should().BeEquivalentTo(["BL1", "BL7", "CJ1", "ED1"],
				because: $"the builder writes the keys the designer stores; what was stored: {Escape(stored.ToJsonString())}");
			Text(stored, "BL1").Should().Be("Terrasoft.Core.Process.ProcessSchemaStartMessageEvent",
				because: "the element is the platform's message start class");
			Text(stored, "BL7").Should().Be("02340c80-8e75-4f7a-917b-04125bc07192",
				because: "the palette item is the message start's, not the simple start's the constructor leaves");
			Text(stored, "CJ1").Should().Be(messageName, because: "the message name is stored as sent");
			stored["ED1"]!.GetValue<bool>().Should().BeFalse(because: "the designer always stores the interrupting flag as false");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-12: A create whose message throw reaches its own end while the message start's branch still has a step answers with the notice that the terminate ends the whole run; a create with a parallel gateway directly after the message start answers with the notice that the gateway never fires. Both build, and neither carries the other's notice.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process warns about an end that cuts the branch off and a gateway that never fires")]
	[AllureDescription("Builds the two losing shapes of a message start and checks that each answer carries its own notice.")]
	public async Task CreateBusinessProcess_Should_WarnAboutTheShapesThatLoseTheMessageBranch() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string messageName = NewSignalName("MstShape");
			string endName = NewProcessName("MstEnd");
			string gatewayName = NewProcessName("MstGateway");
			string throwJson = EventElementJson("Throw1", "messageThrow", NameBlock(messageName));
			string startJson = EventElementJson("Message1", "messageStart", NameBlock(messageName));
			string endDescriptor = Descriptor(endName,
				[SimpleStartJson, throwJson, startJson, StepJson("BranchStep"), EndJson("End1"), EndJson("End2")],
				[("Start1", "Throw1"), ("Throw1", "End1"), ("Message1", "BranchStep"), ("BranchStep", "End2")]);
			string gatewayDescriptor = Descriptor(gatewayName,
				[SimpleStartJson, throwJson, startJson, StepJson("MainStep"), JoinJson, EndJson("End1")],
				[("Start1", "Throw1"), ("Throw1", "MainStep"), ("MainStep", "Join1"), ("Message1", "Join1"), ("Join1", "End1")]);

			// Act
			CallToolResult endResult = await CreateAsync(context, created, endName, endDescriptor);
			CallToolResult gatewayResult = await CreateAsync(context, created, gatewayName, gatewayDescriptor);

			// Assert
			ShouldHaveBuilt(endResult, "an end that cuts the branch off is a notice, not a refusal");
			ShouldHaveBuilt(gatewayResult, "a gateway that never fires is a notice, not a refusal");
			IgnoreWhenNewProcessesRunCompiled(context, endResult);
			WarningText(endResult).Should().Contain(EndNotice, because: "the throw's end stops the run under the start's step")
				.And.Contain("A terminate ends the WHOLE run", because: "the notice says what the end does")
				.And.Contain("Throw1", because: "the notice names the throw")
				.And.NotContain(GatewayNotice, because: "no gateway stands after this start");
			WarningText(gatewayResult).Should().Contain(GatewayNotice,
					because: "a gateway directly after a message start waits for ever")
				.And.Contain("it never fires", because: "the notice says what the gateway does")
				.And.Contain("Join1", because: "the notice names the gateway")
				.And.NotContain(EndNotice, because: "no end can be reached before the join here");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Tests - modify

	[Test]
	[Description("TC-I-03: addElement and addFlow put a message start beside the simple start of a process that sends no such message: the edit lands, the answer says that the start never runs and not that nothing begins a run, and the simple start keeps its UId and its flow.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process adds a message start and warns that nothing sends its message")]
	[AllureDescription("Adds a message start beside the simple start with no throw and checks the notice and the untouched start.")]
	public async Task ModifyBusinessProcess_Should_AddAMessageStart_AndWarnThatItNeverRuns() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstAdd");
			string messageName = NewSignalName("MstAdd");
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName,
				[SimpleStartJson, EndJson("End1")], [("Start1", "End1")]), "the process that gets a second start");
			string? simpleUId = Text(Element(await DescribeGraphAsync(context, processName), "Start1"), "uid");

			// Act
			CallToolResult callResult = await ModifyAsync(context, processName, $$"""
				[ { "op": "addElement", "element": {{EventElementJson("Message1", "messageStart", NameBlock(messageName))}} },
				  { "op": "addFlow", "source": "Message1", "target": "End1" } ]
				""");

			// Assert
			ShouldHaveLanded(callResult, "a message start beside a simple start is an ordinary modify");
			IgnoreWhenNewProcessesRunCompiled(context, callResult);
			WarningText(callResult).Should().Contain(NeverRunsNotice, because: "no throw of the process sends the message")
				.And.Contain("it never runs", because: "the notice says what follows from that")
				.And.Contain(messageName, because: "the notice names the message nothing sends")
				.And.NotContain(NothingBeginsNotice, because: "the simple start still begins a run");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			Text(Element(graph, "Start1"), "uid").Should().Be(simpleUId, because: "adding a start leaves the old one alone");
			Flows(graph).Should().BeEquivalentTo([("Start1", "End1"), ("Message1", "End1")],
				because: "the new start got its flow and the old one kept its own");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[TestCase("startEvent", TestName = "Replace a simple start by a message start and back")]
	[TestCase("signalStart", TestName = "Replace a signal start by a message start and back")]
	[TestCase("timerStart", TestName = "Replace a timer start by a message start and back")]
	[Description("TC-I-04: removeElement, addElement and addFlow in one request replace a simple, a signal or a timer start by a message start, and another such request puts the old kind back. After each there is one start, of the new kind, with one flow to the same next element. The replacement by a message start says that nothing can begin a run; the one back does not.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process replaces a start by a message start and back")]
	[AllureDescription("Replaces one kind of start by a message start and back, checking the starts, the flow and the notice each time.")]
	public async Task ModifyBusinessProcess_Should_ReplaceAStartByAMessageStart_AndBack(string otherKind) {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstReplace");
			string otherJson = StartJson(otherKind);
			string messageJson = EventElementJson("Message1", "messageStart", NameBlock(NewSignalName("MstReplace")));
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName,
				[otherJson, EndJson("End1")], [("Start1", "End1")]), $"the process that starts with a {otherKind}");

			// Act
			CallToolResult toMessage = await ModifyAsync(context, processName,
				ReplaceStartOperations("Start1", "Message1", messageJson, "End1"));
			JsonObject withMessage = await DescribeGraphAsync(context, processName);
			CallToolResult back = await ModifyAsync(context, processName,
				ReplaceStartOperations("Message1", "Start1", otherJson, "End1"));
			JsonObject withOther = await DescribeGraphAsync(context, processName);

			// Assert
			ShouldHaveLanded(toMessage, $"a {otherKind} is replaced by a message start in one request");
			WarningText(toMessage).Should().Contain(NothingBeginsNotice,
				because: "a message start is the only start left, and it only continues a run");
			ShouldHoldOneStart(withMessage, "Message1", MessageStartBuildType);
			ShouldHaveLanded(back, $"a message start is replaced by a {otherKind} in one request");
			WarningText(back).Should().NotContain(NothingBeginsNotice, because: "the process has a start of its own again");
			ShouldHoldOneStart(withOther, "Start1", otherKind.ToLowerInvariant());
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-04: Replacing a record signal start whose record id a later element reads by a message start is refused, naming the element that reads it, and nothing is saved: the signal start keeps its UId and its flow.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process refuses to replace a signal start a later element reads")]
	[AllureDescription("Replaces a signal start whose RecordId a record wait reads, and checks the refusal and the unchanged process.")]
	public async Task ModifyBusinessProcess_Should_RefuseToReplaceASignalStart_WhoseRecordIsRead() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstReader");
			string readerJson = EventElementJson("Wait1", "signalWait", """
				{ "entity": "Contact", "on": "modified",
				  "recordId": { "sourceElement": "Start1", "sourceElementParameter": "RecordId" } }
				""");
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName,
				[StartJson("signalStart"), readerJson, EndJson("End1")], [("Start1", "Wait1"), ("Wait1", "End1")]),
				"the process whose wait reads the record of its signal start");
			string? signalUId = Text(Element(await DescribeGraphAsync(context, processName), "Start1"), "uid");
			string messageJson = EventElementJson("Message1", "messageStart", NameBlock(NewSignalName("MstReader")));

			// Act
			CallToolResult callResult = await ModifyAsync(context, processName,
				ReplaceStartOperations("Start1", "Message1", messageJson, "Wait1"));

			// Assert
			ShouldBeRefused(callResult, "the wait would read the record of a start that is gone");
			LogText(callResult).Should().Contain("Wait1", because: "the refusal names the element that reads the record");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			Text(Element(graph, "Start1"), "uid").Should().Be(signalUId, because: "a refused edit saves nothing");
			Flows(graph).Should().BeEquivalentTo([("Start1", "Wait1"), ("Wait1", "End1")],
				because: "the signal start's flow is still there");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-05: setElement renames a message start's message in place, and sending the described block back changes nothing: the element keeps its name, UId and flow throughout.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process renames a message start's message in place")]
	[AllureDescription("Renames the message with setElement, replays the described block, and checks what stayed.")]
	public async Task ModifyBusinessProcess_Should_RenameTheMessageInPlace_AndReplayTheDescribedBlock() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("MstRename");
			string messageName = NewSignalName("MstOld");
			string renamedTo = NewSignalName("MstNew");
			await ArrangeProcessAsync(context, created, processName,
				CanonicalDescriptor(processName, messageName, messageName), "the process whose message is renamed");
			JsonObject before = await DescribeGraphAsync(context, processName);

			// Act
			CallToolResult renamed = await ModifyAsync(context, processName,
				SetMessageStartOperation(NameBlock(renamedTo)));
			JsonObject afterRename = Element(await DescribeGraphAsync(context, processName), "Message1");
			JsonObject block = Block(afterRename, "messageStart");
			CallToolResult replayed = await ModifyAsync(context, processName, SetMessageStartOperation(block.ToJsonString()));
			JsonObject afterReplay = await DescribeGraphAsync(context, processName);

			// Assert
			ShouldHaveLanded(renamed, "setElement changes the message in place");
			LogText(renamed).Should().Contain($"\"message\":\"{renamedTo}\"",
				because: "the write's own summary names the new message, so a rename needs no second read");
			Text(block, "name").Should().Be(renamedTo, because: "the new message name is stored");
			Text(afterRename, "uid").Should().Be(Text(Element(before, "Message1"), "uid"),
				because: "a rename in place keeps the element");
			ShouldHaveLanded(replayed, "the described block re-applies through setElement");
			JsonObject replayedElement = Element(afterReplay, "Message1");
			JsonNode.DeepEquals(replayedElement, afterRename).Should().BeTrue(
				because: $"re-applying the described block changes nothing; before {Escape(afterRename.ToJsonString())}, "
					+ $"after {Escape(replayedElement.ToJsonString())}");
			Flows(afterReplay).Should().BeEquivalentTo(Flows(before), because: "neither edit touches a flow");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Tests - validation and event sub-process read-back

	[Test]
	[Description("TC-I-07: validate-process-graph accepts the canonical message start graph - a simple start and a message start, each with its own step, joined before the end: no UNKNOWN finding and no error.")]
	[AllureTag(ValidateProcessGraphTool.ToolName)]
	[AllureName("validate-process-graph accepts a message start beside a simple start")]
	[AllureDescription("Validates the canonical message start graph.")]
	public async Task ValidateProcessGraph_Should_AcceptAMessageStart() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		(string Name, string Type)[] nodes = [("Start1", "startEvent"), ("Throw1", "messageThrow"),
			("MainStep", "formulaTask"), ("Message1", "messageStart"), ("BranchStep", "formulaTask"),
			("Join1", "parallelGateway"), ("End1", "endEvent")];

		// Act
		CallToolResult callResult = await ProcessDesignerE2EArrange.CallToolAsync(context, ValidateProcessGraphTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["nodes"] = nodes.Select(node => new Dictionary<string, object?> {
					["name"] = node.Name, ["type"] = node.Type }).ToArray(),
				["edges"] = CanonicalFlows.Select(flow => new Dictionary<string, object?> {
					["source"] = flow.Source, ["target"] = flow.Target, ["flow-kind"] = "sequence" }).ToArray()
			});

		// Assert
		ValidateProcessGraphResponse response = EntitySchemaStructuredResultParser.Extract<ValidateProcessGraphResponse>(callResult);
		response.Success.Should().BeTrue(because: "the graph is well formed; the error was: {0}", response.Error);
		(response.Findings ?? []).Where(finding => finding.RuleId == "UNKNOWN").Should().BeEmpty(
			because: "messageStart is a known build type");
		response.HasErrors.Should().NotBe(true, because: "a message start beside one simple start breaks no connection rule");
	}

	[Test]
	[Description("TC-I-08: describe of an event sub-process drawn in the designer reports the message start inside it with the message it starts on and with no buildType and no messageStart block: it is read, not built. Reads the process named by McpE2E:Sandbox:EventSubProcessProcessCode and changes nothing; Ignored while that setting is blank.")]
	[AllureTag(DescribeProcessTool.ToolName)]
	[AllureName("describe-business-process does not offer a nested message start as buildable")]
	[AllureDescription("Reads a designer-built event sub-process and checks the message start inside it.")]
	public async Task DescribeBusinessProcess_Should_ReportANestedMessageStart_AsNotBuildable() {
		// Arrange
		string? processCode = TestConfiguration.Load().Sandbox.EventSubProcessProcessCode;
		if (string.IsNullOrWhiteSpace(processCode)) {
			Assert.Ignore("McpE2E:Sandbox:EventSubProcessProcessCode is blank; set it to a process holding an event "
				+ "sub-process drawn in the designer (a message start inside it) to run this case.");
			return;
		}
		await using ProcessDesignerArrangeContext context = await StartAsync();

		// Act
		JsonObject graph = await DescribeGraphAsync(context, processCode);

		// Assert
		List<JsonObject> nestedStarts = [.. (graph["elements"] as JsonArray ?? []).OfType<JsonObject>()
			.Select(element => element["eventSubProcess"]).OfType<JsonObject>()
			.SelectMany(frame => (frame["elements"] as JsonArray ?? []).OfType<JsonObject>())
			.Where(element => Text(element, "type") == "ProcessSchemaStartMessageEvent")];
		nestedStarts.Should().NotBeEmpty(because: "the fixture's event sub-process holds a message start");
		nestedStarts.Should().OnlyContain(element => !string.IsNullOrWhiteSpace(Text(element, "message")),
			because: "a nested message start names the message it starts on");
		nestedStarts.Should().OnlyContain(element => element["buildType"] == null && element["messageStart"] == null,
			because: "a start inside an event sub-process is not one the builder can write");
	}

	#endregion

	#region Methods: Tests - run time

	[Test]
	[Description("TC-I-09: Run time: the canonical shape runs to Completed, and the step after the message start has exactly one completed row, as the step of the main path has: the throw continued the message start in the same run. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process runs the branch of a message start to the end")]
	[AllureDescription("Runs the canonical message start process and checks that both branches ran.")]
	public async Task RunProcess_Should_RunTheBranchOfAMessageStart() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the message start run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("MstRun");
			string messageName = NewSignalName("MstRun");
			CallToolResult built = await CreateAsync(context, created, processName,
				CanonicalDescriptor(processName, messageName, messageName));
			ShouldHaveBuilt(built, "the process with a message start is an arrange step");
			IgnoreWhenNewProcessesRunCompiled(context, built);
			JsonObject graph = await DescribeGraphAsync(context, processName);

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 60));
			AddRunStillGoing(parked, run);
			IReadOnlyList<string> mainRows = await StepRowsAsync(context, run, graph, "MainStep");
			IReadOnlyList<string> branchRows = await StepRowsAsync(context, run, graph, "BranchStep");

			// Assert
			run.Status.Should().Be("completed",
				because: "both branches reach the join, so the run ends (run error: {0}, waiting on: {1})", run.Error,
				JsonSerializer.Serialize(run.WaitingOn));
			mainRows.Should().Equal([CompletedStatusValue], because: "the main path ran its step once");
			branchRows.Should().Equal([CompletedStatusValue],
				because: "the throw continued the message start, whose own step then ran once");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-10: Run time: with a throw of another name the message start is never entered. The build says so about both elements; the run stays Running at the join, the step of the main path has a completed row (the positive control that this run's elements are logged), and the step after the message start and the join have none. The run is then cancelled and reads back as cancelled. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process never enters a message start whose message is not sent")]
	[AllureDescription("Runs a process whose throw sends another message, checks the branch did not run, and cancels the run.")]
	public async Task RunProcess_Should_NotEnterAMessageStart_WhenAnotherMessageIsThrown() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the unmatched message start run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("MstOther");
			CallToolResult built = await CreateAsync(context, created, processName,
				CanonicalDescriptor(processName, NewSignalName("MstAwaited"), NewSignalName("MstSent")));
			ShouldHaveBuilt(built, "the process whose throw sends another message is an arrange step");
			IgnoreWhenNewProcessesRunCompiled(context, built);
			JsonObject graph = await DescribeGraphAsync(context, processName);

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 5));
			AddParkedRun(parked, run);
			IReadOnlyList<string> mainRows = await StepRowsAsync(context, run, graph, "MainStep");
			IReadOnlyList<string> branchRows = await StepRowsAsync(context, run, graph, "BranchStep");
			IReadOnlyList<string> joinRows = await StepRowsAsync(context, run, graph, "Join1");

			// Assert
			WarningText(built).Should().Contain(NeverRunsNotice, because: "nothing sends the message the start waits for")
				.And.Contain("reaches nothing", because: "nothing waits for the message the throw sends");
			run.Status.Should().Be("running",
				because: "the join waits for the branch that never starts (run error: {0})", run.Error);
			mainRows.Should().Equal([CompletedStatusValue],
				because: "the main path ran its step, which also shows that this run's elements are logged");
			branchRows.Should().BeEmpty(because: "a message start is entered only by a throw of exactly its name");
			joinRows.Should().BeEmpty(because: "the join never got its second branch");
			(await CancelParkedRunAsync(context, parked, run.ProcessId!)).Should().Be(CancelledStatusValue,
				because: "a run whose join waits for ever never ends, so the test cancels it");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-11: Run time: a process whose only start is a message start builds with the notice that nothing can begin a run, and run-process answers not-started, saying that the process has no manual entry point, with no process id. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process refuses a process that has only a message start")]
	[AllureDescription("Runs a process with only a message start and checks the refusal.")]
	public async Task RunProcess_Should_RefuseAProcessWithOnlyAMessageStart() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the message-start-only run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("MstOnly");
			CallToolResult built = await CreateAsync(context, created, processName, Descriptor(processName,
				[EventElementJson("Message1", "messageStart", NameBlock(NewSignalName("MstOnly"))), EndJson("End1")],
				[("Message1", "End1")]));
			ShouldHaveBuilt(built, "the process with only a message start is an arrange step");
			IgnoreWhenNewProcessesRunCompiled(context, built);

			// Act
			RunProcessEnvelope run = await RunAsync(context, processName, waitTimeout: 5);
			AddRunStillGoing(parked, run);

			// Assert
			WarningText(built).Should().Contain(NothingBeginsNotice, because: "a message start only continues a run");
			run.Status.Should().Be(Timers.NotStartedStatus,
				because: "the platform refuses the launch before anything runs (run error: {0})", run.Error);
			run.Error.Should().Contain(Timers.ManualStartRefusal,
				because: "only the refusal of a process with no manual start carries this explanation");
			run.ProcessId.Should().BeNullOrEmpty(because: "a refused launch records no run");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Helpers

	private const string SimpleStartJson = """{ "name": "Start1", "type": "startEvent" }""";

	private const string JoinJson = """{ "name": "Join1", "type": "parallelGateway" }""";

	/// <summary>The flows of <see cref="CanonicalDescriptor"/>.</summary>
	private static readonly (string Source, string Target)[] CanonicalFlows = [
		("Start1", "Throw1"), ("Throw1", "MainStep"), ("MainStep", "Join1"),
		("Message1", "BranchStep"), ("BranchStep", "Join1"), ("Join1", "End1")
	];

	/// <summary>Opens a session, or ignores the test when the stand is missing, unreachable or behind the cut.</summary>
	private static Task<ProcessDesignerArrangeContext> StartAsync() =>
		ProcessDesignerE2EArrange.StartAsync("Message start", MinimumPackageVersion, TimeSpan.FromMinutes(8));

	/// <summary>
	/// Ignores a case on a stand whose new processes run compiled (a locally built core): a compiled process never enters
	/// a message start, and the server answers with that one notice instead of the ones the case is about.
	/// </summary>
	private static void IgnoreWhenNewProcessesRunCompiled(ProcessDesignerArrangeContext context, CallToolResult result) {
		if (WarningText(result).Contains("a compiled process does not enter a message start", StringComparison.Ordinal)) {
			Assert.Ignore($"'{context.EnvironmentName}' runs new processes compiled, where a message start is never "
				+ "entered; use a stand on a released core.");
		}
	}

	private static string NameBlock(string name) => $$"""{ "name": "{{name}}" }""";

	private static string EndJson(string name) => $$"""{ "name": "{{name}}", "type": "endEvent" }""";

	/// <summary>A formula step, whose element log row shows that it ran; it writes the <c>StepDone</c> parameter.</summary>
	private static string StepJson(string name) =>
		$$"""
		{ "name": "{{name}}", "type": "formulaTask", "caption": "{{name}}",
		  "formula": { "body": "1", "resultProcessParameter": "StepDone" } }
		""";

	/// <summary>
	/// A start named <c>Start1</c> of the given kind that no run can come from while the case works: the signal start is
	/// filtered to a name no contact has, and the timer's window opens in 2090.
	/// </summary>
	private static string StartJson(string kind) => kind switch {
		"startEvent" => SimpleStartJson,
		"signalStart" => $$"""
			{ "name": "Start1", "type": "signalStart", "signal": { "entity": "Contact", "on": "modified" },
			  "filter": { "object": "Contact", "logicalOperation": "and",
			    "conditions": [ { "column": "Name", "comparison": "equal", "value": "{{NewSignalName("MstNobody")}}" } ] } }
			""",
		"timerStart" => Timers.TimerElementJson("Start1", Timers.DailyTimerJson()),
		_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a start this fixture replaces.")
	};

	private static string Descriptor(string processName, IReadOnlyList<string> elements,
			IReadOnlyList<(string Source, string Target)> flows) =>
		$$"""
		{ "name": "{{processName}}", "caption": "Clio BP Message Start E2E", "packageName": "{{ProcessPackageName}}",
		  "parameters": [ { "name": "StepDone", "type": "Integer", "direction": "Internal" } ],
		  "elements": [ {{string.Join(", ", elements)}} ],
		  "flows": [ {{string.Join(", ", flows.Select(flow =>
			  $$"""{ "source": "{{flow.Source}}", "target": "{{flow.Target}}" }"""))}} ] }
		""";

	/// <summary>
	/// The working shape: <c>Start1 -&gt; Throw1 -&gt; MainStep</c> and <c>Message1 -&gt; BranchStep</c>, both led into the
	/// parallel join <c>Join1</c> before the one end.
	/// </summary>
	private static string CanonicalDescriptor(string processName, string awaitedMessage, string sentMessage) =>
		Descriptor(processName, [
			SimpleStartJson,
			EventElementJson("Throw1", "messageThrow", NameBlock(sentMessage)),
			StepJson("MainStep"),
			EventElementJson("Message1", "messageStart", NameBlock(awaitedMessage)),
			StepJson("BranchStep"),
			JoinJson,
			EndJson("End1")
		], CanonicalFlows);

	/// <summary>The three operations that replace a start: remove the old one, add the new one, lead it on.</summary>
	private static string ReplaceStartOperations(string oldName, string newName, string newJson, string next) =>
		$$"""
		[ { "op": "removeElement", "elementName": "{{oldName}}" },
		  { "op": "addElement", "element": {{newJson}} },
		  { "op": "addFlow", "source": "{{newName}}", "target": "{{next}}" } ]
		""";

	private static string SetMessageStartOperation(string blockJson) =>
		$$"""[ { "op": "setElement", "elementName": "Message1", "elementUpdate": { "messageStart": {{blockJson}} } } ]""";

	/// <summary>Asserts that a process of one start and one end holds exactly the given start, led to <c>End1</c>.</summary>
	private static void ShouldHoldOneStart(JsonObject graph, string name, string buildType) {
		(graph["elements"] as JsonArray ?? []).OfType<JsonObject>()
			.Select(element => (Name: Text(element, "name"), BuildType: Text(element, "buildType")))
			.Should().BeEquivalentTo([(name, buildType), ("End1", "endevent")],
				because: "the old start is gone and one start of the new kind stands in its place");
		Flows(graph).Should().Equal([(name, "End1")],
			because: "the old start's flow went with it and the new one leads to the same element");
	}

	/// <summary>Remembers a run that did not finish as the case expects, so <c>finally</c> cancels it.</summary>
	private static void AddRunStillGoing(List<string> parked, RunProcessEnvelope run) {
		if (run.Status is "running" or "still-running" && !string.IsNullOrEmpty(run.ProcessId)) {
			parked.Add(run.ProcessId);
		}
	}

	private static Task<IReadOnlyList<string>> StepRowsAsync(ProcessDesignerArrangeContext context, RunProcessEnvelope run,
			JsonObject graph, string elementName) {
		run.ProcessId.Should().NotBeNullOrEmpty(
			because: "the run must name its process id for its log to be read (status {0}, error {1})", run.Status, run.Error);
		return ElementLogStatusesAsync(context, run.ProcessId!, Text(Element(graph, elementName), "uid")!);
	}

	#endregion

}
