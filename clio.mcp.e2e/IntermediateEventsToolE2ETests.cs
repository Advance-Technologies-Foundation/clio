using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using Clio.Package;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using static Clio.Mcp.E2E.Support.Mcp.IntermediateEventsE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerStoredReads;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the five intermediate events - <c>timerWait</c>, <c>signalWait</c> (record and custom mode),
/// <c>signalThrow</c>, <c>messageWait</c> and <c>messageThrow</c> - over the real MCP path: create, modify
/// (<c>setElement</c>, the four-operation insert, <c>setFilter</c> on a record wait), describe and
/// validate-process-graph. Run manually against a stand, one framework at a time; the process-designer lane runs it with
/// the whole <c>McpE2E.ProcessDesigner</c> category.
/// <para>What only this level can show is the wire and the platform: each block travels as JSON members the server
/// contract must declare, the server stores the element the designer stores, and describe reads it back from a real
/// saved schema in the shape a later <c>setElement</c> accepts.</para>
/// <para>Stand prerequisites: a CrtProcessBuilder at <see cref="IntermediateEventsE2ESupport.MinimumPackageVersion"/>
/// or newer (otherwise every case is Ignored). The run cases also need <c>McpE2E:AllowDestructiveMcpTests</c>; they
/// launch processes, so every signal and message name they use is unique to the run and reaches no other process.
/// Every case builds its own <c>UsrClioBpIev*</c> processes and removes them, newest first, in <c>finally</c> (removing
/// a process also cancels a run still parked in it). Strictly sequential: schema writes in a parallel burst take a .NET
/// Framework stand's app pool down.</para>
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class IntermediateEventsToolE2ETests {

	private const string CreateToolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;
	private const string ModifyToolName = ModifyBusinessProcessTool.ModifyBusinessProcessToolName;

	/// <summary>
	/// The SysProcessStatus value of a finished run: the lookup's code, not its caption, which is translated on a stand
	/// whose user culture is not English.
	/// </summary>
	private const string CompletedStatusValue = "2";
	private const string CancelledStatusValue = "4";

	#region Methods: Tests - create and describe

	[Test]
	[Description("TC-I-01: A create builds Start -> timerWait of one hour -> End, and describe reports the element's build token timerwait and its block in seconds (3600), the unit the platform stores.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds a timer wait and describe reads it back in seconds")]
	[AllureDescription("Builds a one-hour timerWait and reads it back through describe-process.")]
	public async Task CreateBusinessProcess_Should_BuildATimerWait_AndDescribeItInSeconds() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Timer");
			string descriptor = LinearDescriptor(processName, "[]",
				[("Wait1", EventElementJson("Wait1", "timerWait", """{ "value": 1, "unit": "hours" }"""))]);

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldHaveBuilt(callResult, "a one-hour wait is an ordinary create");
			JsonObject element = Element(await DescribeGraphAsync(context, processName), "Wait1");
			Text(element, "buildType").Should().Be(TimerWaitBuildType, because: "describe reports the element's build token");
			JsonObject block = Block(element, "timerWait");
			block["value"]!.GetValue<int>().Should().Be(3600, because: "the platform stores the wait in seconds");
			Text(block, "unit").Should().Be("seconds", because: "a constant wait reads back in the unit it is stored in");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-02: A create builds a record signalWait (Contact, modified, the Name column, recordId from a Lookup process parameter) and a custom-mode signalWait; describe reads both blocks back, the record one with its describe-only entitySchemaUId, and re-applying each described block through setElement changes nothing.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds both signal wait modes and describe reads them back re-appliably")]
	[AllureDescription("Builds a record and a custom signalWait, then round-trips both described blocks through setElement.")]
	public async Task CreateBusinessProcess_Should_BuildBothSignalWaitModes_AndDescribeThemBackReappliably() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("SignalWait");
			string signalName = NewSignalName("Wait");
			string descriptor = LinearDescriptor(processName, ContactParameterJson, [
				("Record1", EventElementJson("Record1", "signalWait", """
					{ "entity": "Contact", "on": "modified", "changedColumns": [ "Name" ],
					  "recordId": { "processParameter": "ContactId" } }
					""")),
				("Custom1", EventElementJson("Custom1", "signalWait", $$"""{ "name": "{{signalName}}" }"""))
			]);

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldHaveBuilt(callResult, "a record wait bound to a parameter and a custom wait make an ordinary create");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			JsonObject record = Block(Element(graph, "Record1"), "signalWait");
			Text(record, "entity").Should().Be("Contact", because: "the watched object reads back by name");
			Text(record, "on").Should().Be("modified", because: "the change kind reads back");
			(record["changedColumns"] as JsonArray ?? []).Select(column => column!.GetValue<string>()).Should()
				.ContainSingle(column => string.Equals(column, "Name", StringComparison.OrdinalIgnoreCase),
					because: "the one tracked column reads back");
			Text(Block(record, "recordId"), "processParameter").Should().Be("ContactId",
				because: "the record the wait is bound to reads back as the process parameter");
			Text(record, "entitySchemaUId").Should().NotBeNullOrWhiteSpace(
				because: "describe names the watched object's schema UId, a read-back member");
			JsonObject custom = Block(Element(graph, "Custom1"), "signalWait");
			Text(custom, "name").Should().Be(signalName, because: "a custom wait reads back by its signal name");
			custom.ContainsKey("entity").Should().BeFalse(because: "a custom wait reports no record mode");
			foreach ((string name, JsonObject block) in new[] { ("Record1", record), ("Custom1", custom) }) {
				CallToolResult replayed = await ModifyAsync(context, processName,
					$$"""[ { "op": "setElement", "elementName": "{{name}}", "elementUpdate": { "signalWait": {{block.ToJsonString()}} } } ]""");
				ShouldHaveLanded(replayed, $"the described {name} block re-applies through setElement");
				JsonObject after = Block(Element(await DescribeGraphAsync(context, processName), name), "signalWait");
				JsonNode.DeepEquals(after, block).Should().BeTrue(
					because: $"re-applying the described block changes nothing; before {block.ToJsonString()}, after {after.ToJsonString()}");
			}
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-03: A create confirmed with confirm-signal-throw builds Start -> signalThrow -> End with a name unique to the run; the build warns that the signal reaches the whole environment, naming it, and describe reads the name back.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds a signal throw and warns that it reaches the whole environment")]
	[AllureDescription("Builds a signalThrow, checks the environment-wide notice and the described name.")]
	public async Task CreateBusinessProcess_Should_BuildASignalThrow_AndWarnItReachesTheEnvironment() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Throw");
			string signalName = NewSignalName("Throw");
			string descriptor = LinearDescriptor(processName, "[]",
				[("Throw1", EventElementJson("Throw1", "signalThrow", $$"""{ "name": "{{signalName}}" }"""))]);

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor,
				confirmSignalThrow: true);

			// Assert
			ShouldHaveBuilt(callResult, "a confirmed signal throw with a unique name is an ordinary create");
			WarningText(callResult).Should().Contain("to the whole environment",
				because: "a thrown signal reaches every process listening for it, so the build says so");
			WarningText(callResult).Should().Contain(signalName, because: "the notice names the signal");
			JsonObject element = Element(await DescribeGraphAsync(context, processName), "Throw1");
			Text(element, "buildType").Should().Be(SignalThrowBuildType, because: "describe reports the element's build token");
			Text(Block(element, "signalThrow"), "name").Should().Be(signalName, because: "the thrown name reads back");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-10: A create builds a parallel split whose branches carry a messageThrow and a messageWait of the same name, joined before the end: no unmatched-message notice. A second process holding a lone messageWait builds with the notice that no messageThrow sends its name.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds a message pair silently and warns on a lone message wait")]
	[AllureDescription("Builds a matched message pair and a lone messageWait, checking the unmatched-name notice.")]
	public async Task CreateBusinessProcess_Should_WarnOnlyOnALoneMessageWait() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string messageName = NewSignalName("Message");
			string pairName = NewProcessName("Pair");
			string loneName = NewProcessName("Lone");
			string pair = ParallelPairDescriptor(pairName,
				EventElementJson("Throw1", "messageThrow", $$"""{ "name": "{{messageName}}" }"""),
				EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{messageName}}" }"""));
			string lone = LinearDescriptor(loneName, "[]",
				[("Wait1", EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{messageName}}" }"""))]);

			// Act
			CallToolResult pairResult = await CreateAsync(context, created, pairName, pair);
			CallToolResult loneResult = await CreateAsync(context, created, loneName, lone);

			// Assert
			ShouldHaveBuilt(pairResult, "a throw and a wait of the same name in parallel branches make an ordinary create");
			WarningText(pairResult).Should().NotContain("which no", because: "each message of the pair has its partner");
			JsonObject graph = await DescribeGraphAsync(context, pairName);
			Text(Element(graph, "Throw1"), "buildType").Should().Be(MessageThrowBuildType, because: "describe reports the throw's token");
			Text(Element(graph, "Wait1"), "buildType").Should().Be(MessageWaitBuildType, because: "describe reports the wait's token");
			Text(Block(Element(graph, "Wait1"), "messageWait"), "name").Should().Be(messageName,
				because: "the awaited name reads back");
			ShouldHaveBuilt(loneResult, "an unmatched message wait still builds; it is a notice, not a refusal");
			WarningText(loneResult).Should().Contain("which no messageThrow",
				because: "a wait no throw in its process sends to never continues, and the build says so");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	// The refusals are the package's own wording (or clio's key check, for recordId as a string); each case asserts only
	// what the caller needs to correct the request.
	[TestCase("""{ "name": "Ev1", "type": "timerWait" }""", new[] { "timerWait" }, true, TestName = "Missing block")]
	[TestCase("""{ "name": "Ev1", "type": "timerWait", "timerWait": { "value": 0, "unit": "seconds" } }""",
		new[] { "greater than zero" }, true, TestName = "Zero seconds")]
	[TestCase("""{ "name": "Ev1", "type": "timerWait", "timerWait": { "value": 1, "unit": "months" } }""",
		new[] { "months" }, true, TestName = "Months")]
	[TestCase("""{ "name": "Ev1", "type": "signalThrow", "signalThrow": { "name": "  " } }""",
		new[] { "must not be empty" }, true, TestName = "Blank name")]
	[TestCase("""{ "name": "Ev1", "type": "signalThrow", "signalThrow": { "name": "a\"b" } }""",
		new[] { "double quote" }, true, TestName = "Quoted name")]
	[TestCase("""{ "name": "Ev1", "type": "signalWait", "signalWait": { "entity": "Contact", "on": "modified" } }""",
		new[] { "recordId" }, true, TestName = "Record mode without recordId")]
	[TestCase("""{ "name": "Ev1", "type": "timerWait", "useBackgroundMode": false, "timerWait": { "value": 1, "unit": "hours" } }""",
		new[] { "useBackgroundMode" }, true, TestName = "Foreground timer wait")]
	[TestCase("""{ "name": "Ev1", "type": "signalThrow", "useBackgroundMode": true, "signalThrow": { "name": "{name}" } }""",
		new[] { "useBackgroundMode" }, true, TestName = "Background signal throw")]
	[TestCase("""{ "name": "Ev1", "type": "signalWait", "signalWait": { "entity": "Contact", "recordId": "c4ed336c-3e9b-40fe-8b82-5632650b9d14" } }""",
		new[] { "recordId" }, true, TestName = "recordId as a string")]
	[TestCase("""{ "name": "Ev1", "type": "messageStart" }""", new[] { "messageStart" }, true, TestName = "Message start token")]
	[TestCase("""{ "name": "Ev1", "type": "messageWait", "messageWait": { "name": "{name}" } }""",
		new[] { "not reachable from a start event" }, false, TestName = "Unreached message wait")]
	[Description("TC-I-06: A missing block, a zero wait, a month unit, a blank or quoted name, a record wait without recordId, useBackgroundMode false on a timerWait or true on a signalThrow, a recordId sent as a string, a message start token and a messageWait nothing leads to (on create, by the build's reachability check) are each refused, naming what to correct. Nothing is created in any case: describe of the process name answers that it was not found.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process refuses an unusable intermediate event and creates nothing")]
	[AllureDescription("Sends one unusable intermediate event per case and checks the refusal and that nothing was saved.")]
	public async Task CreateBusinessProcess_Should_RefuseAnUnusableIntermediateEvent_AndCreateNothing(string elementJson,
			string[] expectedFragments, bool inTheChain) {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Refuse");
			// A name the case sends is unique to the run, so even a throw the server wrongly saved reaches no one else.
			elementJson = elementJson.Replace("{name}", NewSignalName("Refused"), StringComparison.Ordinal);
			string descriptor = inTheChain
				? LinearDescriptor(processName, ContactParameterJson, [("Ev1", elementJson)])
				: $$"""
					{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "Custom",
					  "elements": [ { "name": "Start1", "type": "startEvent" }, {{elementJson}}, { "name": "End1", "type": "endEvent" } ],
					  "flows": [ { "source": "Start1", "target": "End1" }, { "source": "Ev1", "target": "End1" } ] }
					""";

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldBeRefused(callResult, "an intermediate event the platform cannot run is refused before anything is saved");
			foreach (string fragment in expectedFragments) {
				LogText(callResult).Should().ContainEquivalentOf(fragment, because: "the refusal names what to correct");
			}
			CallToolResult described = await ProcessDesignerE2EArrange.DescribeAsync(context, processName);
			JsonSerializer.Serialize(described).Should().Contain("was not found",
				because: "a refused build creates nothing, so describing it finds no process");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Tests - modify

	[Test]
	[Description("TC-I-04: Four modify operations - removeFlow, addElement, addFlow, addFlow - insert a timerWait between two existing elements; describe then reports the wait between them and no direct flow.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process inserts a timer wait between two elements")]
	[AllureDescription("Inserts a timerWait into an existing flow with four operations and reads the order back.")]
	public async Task ModifyBusinessProcess_Should_InsertATimerWait_BetweenTwoElements() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Insert");
			string signalName = NewSignalName("Insert");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				[("Wait2", EventElementJson("Wait2", "signalWait", $$"""{ "name": "{{signalName}}" }"""))]),
				"the process to insert into");

			// Act
			CallToolResult callResult = await ModifyAsync(context, processName, """
				[ { "op": "removeFlow", "source": "Start1", "target": "Wait2" },
				  { "op": "addElement", "element": { "name": "Wait1", "type": "timerWait", "caption": "Wait1",
				    "timerWait": { "value": 30, "unit": "minutes" } } },
				  { "op": "addFlow", "source": "Start1", "target": "Wait1" },
				  { "op": "addFlow", "source": "Wait1", "target": "Wait2" } ]
				""");

			// Assert
			ShouldHaveLanded(callResult, "inserting an element into a flow is an ordinary modify");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			Block(Element(graph, "Wait1"), "timerWait")["value"]!.GetValue<int>().Should().Be(1800,
				because: "the inserted wait reads back in seconds");
			Flows(graph).Should().Contain([("Start1", "Wait1"), ("Wait1", "Wait2")],
				because: "the wait now stands between the two elements");
			Flows(graph).Should().NotContain(("Start1", "Wait2"), because: "the direct flow was removed");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-05: setElement changes a timerWait's length and switches a signalWait from custom to record mode, and setFilter then filters the record wait; describe reports the new length, record mode with no name, the filter value, and the elements' UIds unchanged.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process changes the waits in place and filters a record wait")]
	[AllureDescription("Changes a timerWait and switches a signalWait's mode with setElement, then setFilter on the record wait.")]
	public async Task ModifyBusinessProcess_Should_ChangeTheWaitsInPlace_AndFilterARecordWait() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Change");
			string probe = $"ClioIevFilterProbe{Guid.NewGuid():N}";
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, ContactParameterJson, [
				("Wait1", EventElementJson("Wait1", "timerWait", """{ "value": 1, "unit": "hours" }""")),
				("Sig1", EventElementJson("Sig1", "signalWait", $$"""{ "name": "{{NewSignalName("Change")}}" }"""))
			]), "the process whose waits change");
			JsonObject before = await DescribeGraphAsync(context, processName);
			string? waitUId = Text(Element(before, "Wait1"), "uid");
			string? signalUId = Text(Element(before, "Sig1"), "uid");

			// Act
			CallToolResult changed = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "timerWait": { "value": 2, "unit": "days" } } },
				  { "op": "setElement", "elementName": "Sig1", "elementUpdate": { "signalWait": { "entity": "Contact",
				    "on": "modified", "recordId": { "processParameter": "ContactId" } } } } ]
				""");
			CallToolResult filtered = await ModifyAsync(context, processName, $$"""
				[ { "op": "setFilter", "elementName": "Sig1", "filter": { "object": "Contact", "logicalOperation": "and",
				    "conditions": [ { "column": "Name", "comparison": "contains", "value": "{{probe}}" } ] } } ]
				""");

			// Assert
			ShouldHaveLanded(changed, "setElement changes an intermediate event's block in place");
			ShouldHaveLanded(filtered, "a record wait takes an element-level filter");
			CallToolResult described = await ProcessDesignerE2EArrange.DescribeAsync(context, processName);
			JsonObject after = DescribedProcessGraph.Read(described);
			Block(Element(after, "Wait1"), "timerWait")["value"]!.GetValue<int>().Should().Be(172800,
				because: "two days read back in seconds");
			JsonObject signal = Block(Element(after, "Sig1"), "signalWait");
			Text(signal, "entity").Should().Be("Contact", because: "the wait switched to record mode");
			signal.ContainsKey("name").Should().BeFalse(because: "a block replaces the previous one, so the custom name is gone");
			JsonSerializer.Serialize(described).Should().Contain(probe, because: "describe decodes the record wait's filter");
			Text(Element(after, "Wait1"), "uid").Should().Be(waitUId, because: "a change in place keeps the element");
			Text(Element(after, "Sig1"), "uid").Should().Be(signalUId, because: "a mode switch keeps the element");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-06: a modify that removes the only flow into a messageWait is refused with the wait named and 'no incoming flow' - the platform fails the whole instance at launch on such a wait - and nothing is saved: describe still reports the flow.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process refuses to leave a message wait with no incoming flow")]
	[AllureDescription("Removes the only flow into a messageWait and checks the refusal and the unchanged process.")]
	public async Task ModifyBusinessProcess_Should_RefuseToLeaveAMessageWaitUnreached() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Unreach");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				[("Wait1", EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{NewSignalName("Unreach")}}" }"""))]),
				"the process whose message wait loses its flow");

			// Act
			CallToolResult callResult = await ModifyAsync(context, processName, """
				[ { "op": "removeFlow", "source": "Start1", "target": "Wait1" },
				  { "op": "addFlow", "source": "Start1", "target": "End1" } ]
				""");

			// Assert
			ShouldBeRefused(callResult, "a message wait nothing leads to fails every run, so the edit is refused");
			LogText(callResult).Should().Contain("Wait1", because: "the refusal names the wait");
			LogText(callResult).Should().ContainEquivalentOf("no incoming flow", because: "the refusal says what is wrong");
			Flows(await DescribeGraphAsync(context, processName)).Should().Contain(("Start1", "Wait1"),
				because: "a refused edit saves nothing");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-11: setElement renames a timerWait's caption in place: describe reports the new caption, trimmed, with the element's name and UId unchanged. The same caption sent again beside a block change is no change to it. An empty caption, and one made only of characters a caption cannot store, are each refused naming the element, and the caption stays.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process renames an element's caption in place")]
	[AllureDescription("Renames a timerWait's caption with setElement, sends it again beside a block change, and checks the two empty-caption refusals.")]
	public async Task ModifyBusinessProcess_Should_RenameACaptionInPlace() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Caption");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				[("Wait1", EventElementJson("Wait1", "timerWait", """{ "value": 1, "unit": "hours" }"""))]),
				"the process whose wait is renamed");
			string? waitUId = Text(Element(await DescribeGraphAsync(context, processName), "Wait1"), "uid");

			// Act
			CallToolResult renamed = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "caption": "  Wait for the reply  " } } ]
				""");
			JsonObject afterRename = Element(await DescribeGraphAsync(context, processName), "Wait1");
			CallToolResult resent = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "caption": "Wait for the reply",
				    "timerWait": { "value": 2, "unit": "hours" } } } ]
				""");
			CallToolResult empty = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "caption": "   " } } ]
				""");
			CallToolResult unstorable = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "caption": "\u0001\uFFFF" } } ]
				""");

			// Assert
			ShouldHaveLanded(renamed, "setElement renames a caption in place");
			Text(afterRename, "caption").Should().Be("Wait for the reply", because: "the caption is stored trimmed");
			Text(afterRename, "uid").Should().Be(waitUId, because: "a rename in place keeps the element");
			ShouldHaveLanded(resent, "the same caption beside a block change is an ordinary setElement");
			JsonObject final = Element(await DescribeGraphAsync(context, processName), "Wait1");
			Text(final, "caption").Should().Be("Wait for the reply", because: "the same caption sent again keeps it");
			Block(final, "timerWait")["value"]!.GetValue<int>().Should().Be(7200, because: "the block change beside it landed");
			ShouldBeRefused(empty, "an element always has a caption");
			LogText(empty).Should().Contain("'setElement' on 'Wait1': 'caption' is empty. An element always has a caption",
				because: "the refusal names the element and says what is wrong");
			ShouldBeRefused(unstorable, "a caption made only of characters a caption cannot store is empty once stored");
			LogText(unstorable).Should().Contain(
				"'setElement' on 'Wait1': 'caption' is empty once the characters a caption cannot store are removed",
				because: "the refusal says the text is empty after the filter, not that it was empty");
			Text(final, "uid").Should().Be(waitUId, because: "nothing in the sequence replaced the element");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-13: A create with an empty timerWait builds a timer with no wait of its own (a stored zero, as when a script assigns the offset) and says so in a notice; describe reads its block back empty, and sending that empty block back with setElement changes nothing. The same empty block on a timer that has a wait is refused, naming the element, and that wait stays.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureName("an empty timerWait round-trips on a timer with no wait of its own")]
	[AllureDescription("Builds a timer with an empty timerWait, reads it back empty, replays it, and checks the refusal on a timer that has a wait.")]
	public async Task TimerWait_Should_RoundTripAnEmptyBlock_OnATimerWithNoWaitOfItsOwn() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("NoWait");
			string descriptor = LinearDescriptor(processName, "[]", [
				("Wait1", EventElementJson("Wait1", "timerWait", "{ }")),
				("Wait2", EventElementJson("Wait2", "timerWait", """{ "value": 1, "unit": "hours" }"""))]);

			// Act
			CallToolResult build = await CreateAsync(context, created, processName, descriptor);
			ShouldHaveBuilt(build, "an empty timerWait builds a timer with no wait of its own");
			JsonObject described = Element(await DescribeGraphAsync(context, processName), "Wait1");
			string? waitUId = Text(described, "uid");
			JsonObject readBack = Block(described, "timerWait");
			CallToolResult replayed = await ModifyAsync(context, processName,
				$$"""[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "timerWait": {{readBack.ToJsonString()}} } } ]""");
			CallToolResult onAWait = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Wait2", "elementUpdate": { "timerWait": { } } } ]
				""");
			JsonObject after = await DescribeGraphAsync(context, processName);

			// Assert
			LogText(build).Should().Contain("Element 'Wait1' has no wait of its own",
				because: "the build says the timer continues at once unless a script assigns its offset");
			readBack.Count.Should().Be(0, because: "a timer with no wait of its own reads back as an empty block, not a zero wait");
			ShouldHaveLanded(replayed, "the described empty block replays unchanged");
			JsonObject replayedElement = Element(after, "Wait1");
			Block(replayedElement, "timerWait").Count.Should().Be(0, because: "replaying the empty block keeps the timer as it was");
			Text(replayedElement, "uid").Should().Be(waitUId, because: "the replay does not replace the element");
			ShouldBeRefused(onAWait, "an empty block cannot clear a timer's wait");
			LogText(onAWait).Should().Contain("an empty 'timerWait' block keeps a timer that has no wait of its own as it is",
				because: "the refusal says what the empty block means and that this timer has a wait");
			Block(Element(after, "Wait2"), "timerWait")["value"]!.GetValue<int>().Should().Be(3600,
				because: "the refused setElement leaves the wait as it was");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Tests - event sub-process read-back

	[Test]
	[Description("TC-I-12: describe of a process holding an event sub-process drawn in the designer reports its inside as the read-only eventSubProcess block: nested elements, a message start among them naming its message, and flows whose ends are nested element names, each with its kind and activity-result flag. No top-level flow touches a nested element. Reads the process named by McpE2E:Sandbox:EventSubProcessProcessCode and changes nothing; Ignored while that setting is blank.")]
	[AllureTag(DescribeProcessTool.ToolName)]
	[AllureName("describe-business-process reports the inside of an event sub-process")]
	[AllureDescription("Reads a designer-built process with an event sub-process and checks the nested elements and flows.")]
	public async Task DescribeBusinessProcess_Should_ReportTheInsideOfAnEventSubProcess() {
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
		List<JsonObject> topLevel = [.. (graph["elements"] as JsonArray ?? []).OfType<JsonObject>()];
		List<JsonObject> frames = [.. topLevel.Where(element => element["eventSubProcess"] is JsonObject)];
		frames.Should().NotBeEmpty(because: "the fixture holds an event sub-process");
		JsonObject frame = frames[0];
		JsonObject inside = Block(frame, "eventSubProcess");
		List<JsonObject> nested = [.. (inside["elements"] as JsonArray ?? []).OfType<JsonObject>()];
		nested.Should().NotBeEmpty(because: "the frame holds the elements drawn inside it");
		nested.Should().Contain(element => Text(element, "type") == "ProcessSchemaStartMessageEvent"
			&& !string.IsNullOrWhiteSpace(Text(element, "message")),
			because: "the fixture's message start names the message it starts on");
		HashSet<string?> names = [.. nested.Select(element => Text(element, "name"))];
		List<JsonObject> innerFlows = [.. (inside["flows"] as JsonArray ?? []).OfType<JsonObject>()];
		innerFlows.Should().NotBeEmpty(because: "the fixture has at least one flow inside the frame");
		innerFlows.Should().OnlyContain(flow => names.Contains(Text(flow, "source")) && names.Contains(Text(flow, "target")),
			because: "a nested flow's ends are nested element names, not bare UIds");
		innerFlows.Should().OnlyContain(flow => Text(flow, "kind") == "sequence" || Text(flow, "kind") == "conditional"
				|| Text(flow, "kind") == "default",
			because: "an inner flow reports its kind as a top-level flow does");
		innerFlows.Should().OnlyContain(flow => flow["branchesOnActivityResult"] != null
				&& (flow["branchesOnActivityResult"]!.GetValueKind() == JsonValueKind.True
					|| flow["branchesOnActivityResult"]!.GetValueKind() == JsonValueKind.False),
			because: "an inner flow reports whether the activity result decides it, as a top-level flow does");
		Flows(graph).Should().NotContain(flow => names.Contains(flow.Source) || names.Contains(flow.Target),
			because: "a flow inside the frame is reported under it, not in the top-level flows");
		HashSet<string?> topLevelNames = [.. topLevel.Select(element => Text(element, "name"))];
		Flows(graph).Should().OnlyContain(flow => topLevelNames.Contains(flow.Source) && topLevelNames.Contains(flow.Target),
			because: "every top-level flow joins top-level elements; an inner flow once sat here with bare UIds as ends");
	}

	#endregion

	#region Methods: Tests - validation

	[Test]
	[Description("TC-I-07: validate-process-graph over Start -> timerWait -> signalWait -> signalThrow -> messageThrow -> messageWait -> End knows every intermediate token: no UNKNOWN finding and no error.")]
	[AllureTag(ValidateProcessGraphTool.ToolName)]
	[AllureName("validate-process-graph knows the five intermediate event tokens")]
	[AllureDescription("Validates a graph holding the five intermediate event tokens.")]
	public async Task ValidateProcessGraph_Should_KnowTheIntermediateEventTokens() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		string[] chain = ["startEvent", "timerWait", "signalWait", "signalThrow", "messageThrow", "messageWait", "endEvent"];

		// Act
		CallToolResult callResult = await ProcessDesignerE2EArrange.CallToolAsync(context, ValidateProcessGraphTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["nodes"] = chain.Select((type, index) => GraphNode($"n{index}", type)).ToArray(),
				["edges"] = chain.Skip(1).Select((_, index) => GraphEdge($"n{index}", $"n{index + 1}")).ToArray()
			});

		// Assert
		ValidateProcessGraphResponse response = EntitySchemaStructuredResultParser.Extract<ValidateProcessGraphResponse>(callResult);
		response.Success.Should().BeTrue(because: "the graph is well formed; the error was: {0}", response.Error);
		(response.Findings ?? []).Where(finding => finding.RuleId == "UNKNOWN").Should().BeEmpty(
			because: "every intermediate event token is a known build type");
		response.HasErrors.Should().NotBe(true, because: "a chain of intermediate events violates no connection rule");
	}

	#endregion

	#region Methods: Tests - run time

	[Test]
	[Description("TC-I-08: Run time: Start -> timerWait of 20 seconds -> End runs to Completed, and the run that completed it took at least the 20 seconds the wait holds. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process parks on a timer wait and completes after it")]
	[AllureDescription("Runs a 20-second timerWait and checks the run completes no sooner than the wait.")]
	public async Task RunProcess_Should_CompleteAfterTheTimerWait() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the timer wait run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("RunTimer");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				[("Wait1", EventElementJson("Wait1", "timerWait", """{ "value": 20, "unit": "seconds" }"""))]),
				"the process that waits 20 seconds");
			Stopwatch lastRun = new();

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => {
					lastRun.Restart();
					return RunAsync(context, processName, waitTimeout: 120);
				});
			lastRun.Stop();

			// Assert
			run.Status.Should().Be("completed",
				because: "the wait resumes once its 20 seconds pass (run error: {0}, waiting on: {1})", run.Error,
				JsonSerializer.Serialize(run.WaitingOn));
			lastRun.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(20),
				because: "the run cannot complete before the wait has held for its 20 seconds");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-09: Run time: process B parks on a custom signalWait; process A throws that signal (a name unique to the run) and completes; B's instance then reaches Completed. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process: a thrown signal continues a process waiting for it")]
	[AllureDescription("Parks one process on a custom signal, throws it from another, and checks the first completes.")]
	public async Task RunProcess_Should_ContinueASignalWait_WhenAnotherProcessThrowsTheSignal() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the signal throw and catch run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string signalName = NewSignalName("Run");
			string waiterName = NewProcessName("RunWaiter");
			string throwerName = NewProcessName("RunThrower");
			await ArrangeProcessAsync(context, created, waiterName, LinearDescriptor(waiterName, "[]",
				[("Wait1", EventElementJson("Wait1", "signalWait", $$"""{ "name": "{{signalName}}" }"""))]),
				"the process that waits for the signal");
			await ArrangeProcessAsync(context, created, throwerName, LinearDescriptor(throwerName, "[]",
				[("Throw1", EventElementJson("Throw1", "signalThrow", $$"""{ "name": "{{signalName}}" }"""))]),
				"the process that throws the signal", confirmSignalThrow: true);
			RunProcessEnvelope waiting = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, waiterName,
				() => RunAsync(context, waiterName, waitTimeout: 0, wait: false));
			waiting.Status.Should().Be("running", because: "the waiter parks on its signal (run error: {0})", waiting.Error);

			// Act
			RunProcessEnvelope thrown = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, throwerName,
				() => RunAsync(context, throwerName, waitTimeout: 60));
			string waiterStatus = await WaitForStatusAsync(context, waiting.ProcessId!, CompletedStatusValue,
				TimeSpan.FromSeconds(60));

			// Assert
			thrown.Status.Should().Be("completed", because: "throwing a signal completes the thrower (run error: {0})", thrown.Error);
			waiterStatus.Should().Be(CompletedStatusValue,
				because: "the thrown signal continues the instance waiting for it (2 is Completed)");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-10: Run time: the parallel message pair (messageThrow on one branch, messageWait of the same name on the other, joined before the end) runs to Completed. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process runs a message hand-over between parallel branches to the end")]
	[AllureDescription("Runs the parallel messageThrow / messageWait pair and checks the instance completes.")]
	public async Task RunProcess_Should_RunTheMessagePairToTheEnd() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the message pair run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string messageName = NewSignalName("RunMessage");
			string processName = NewProcessName("RunPair");
			await ArrangeProcessAsync(context, created, processName, ParallelPairDescriptor(processName,
				EventElementJson("Throw1", "messageThrow", $$"""{ "name": "{{messageName}}" }"""),
				EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{messageName}}" }""")),
				"the process that hands a message between branches");

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 60));

			// Assert
			run.Status.Should().Be("completed",
				because: "the throw continues the wait in the same run and both branches reach the join (run error: {0}, "
					+ "waiting on: {1})", run.Error, JsonSerializer.Serialize(run.WaitingOn));
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-14: Run time: the terminate-shaped message hand-over - a parallel split whose first branch throws message X and then reaches its own end (a terminate), and whose second branch waits for X and then runs a visible step - runs to Completed, but the step after the wait never runs: the terminate ends the whole run first. The split's completed row is the positive control that the run's elements are logged (the platform logs no row for a message throw or wait). Pins the platform behaviour the guide warns about, and the build's warning for this shape: a terminate end before any parallel join, which ends the WHOLE run, naming the throw and the wait. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process: a terminate after a message throw ends the run before the waiting branch's step")]
	[AllureDescription("Runs a throw that ends in a terminate beside a wait followed by a step, and checks the step never ran.")]
	public async Task RunProcess_Should_EndTheRunBeforeTheWaitingBranchsStep_WhenTheThrowReachesATerminate() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the terminate-shaped message hand-over run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string messageName = NewSignalName("RunTerminate");
			string processName = NewProcessName("RunHandOverEnd");
			CallToolResult built = await CreateAsync(context, created, processName,
				MessageHandOverDescriptor(processName, messageName, joined: false));
			ShouldHaveBuilt(built, "the process whose throw branch ends in a terminate is an arrange step, so every "
				+ "assertion below is about the wrong failure if it was not built");
			string buildWarnings = WarningText(built);
			JsonObject graph = await DescribeGraphAsync(context, processName);
			string splitUId = Text(Element(graph, "Split1"), "uid")!;
			string followUpUId = Text(Element(graph, "FollowUp1"), "uid")!;

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 60));
			IReadOnlyList<string> splitRows = await ElementLogStatusesAsync(context, run.ProcessId!, splitUId);
			IReadOnlyList<string> followUpRows = await ElementLogStatusesAsync(context, run.ProcessId!, followUpUId);

			// Assert
			run.Status.Should().Be("completed",
				because: "the terminate after the throw ends the run, and the platform reports that as Completed with no "
					+ "error (run error: {0}, waiting on: {1})", run.Error, JsonSerializer.Serialize(run.WaitingOn));
			splitRows.Should().Contain(CompletedStatusValue,
				because: "the split started both branches, which also shows this run's elements are logged, so a missing "
					+ "row below means the step did not run (a message throw or wait is never logged, so neither can be "
					+ "the control)");
			followUpRows.Should().BeEmpty(
				because: "the terminate ends the whole run before the waiting branch reaches its step - the silent loss "
					+ "the guide warns about");
			buildWarnings.Should().Contain("a terminate end, before any parallel join",
					because: "the build warns about the shape whose waiting branch the run never finishes")
				.And.Contain("ends the WHOLE run", because: "the warning says what the terminate does")
				.And.Contain("Throw1", because: "the warning names the throw")
				.And.Contain("Wait1", because: "the warning names the wait whose branch is lost");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-15: Run time: the same message hand-over with the throw's branch led into a parallel join instead of a terminate runs to Completed, and both the throw and the step after the wait ran: the join is the shape that keeps the waiting branch's work, and its build draws no terminate warning. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process: a message hand-over joined before the end runs both branches")]
	[AllureDescription("Runs a throw and a wait followed by a step, both led into a parallel join, and checks both ran.")]
	public async Task RunProcess_Should_RunBothBranchesOfTheMessageHandOver_WhenTheyMeetInAJoin() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the joined message hand-over run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string messageName = NewSignalName("RunJoin");
			string processName = NewProcessName("RunHandOverJoin");
			CallToolResult built = await CreateAsync(context, created, processName,
				MessageHandOverDescriptor(processName, messageName, joined: true));
			ShouldHaveBuilt(built, "the process whose branches meet in a parallel join is an arrange step, so every "
				+ "assertion below is about the wrong failure if it was not built");
			string buildWarnings = WarningText(built);
			JsonObject graph = await DescribeGraphAsync(context, processName);
			string joinUId = Text(Element(graph, "Join1"), "uid")!;
			string followUpUId = Text(Element(graph, "FollowUp1"), "uid")!;

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 60));
			IReadOnlyList<string> joinRows = await ElementLogStatusesAsync(context, run.ProcessId!, joinUId);
			IReadOnlyList<string> followUpRows = await ElementLogStatusesAsync(context, run.ProcessId!, followUpUId);

			// Assert
			run.Status.Should().Be("completed",
				because: "the throw releases the wait and both branches reach the join (run error: {0}, waiting on: {1})",
				run.Error, JsonSerializer.Serialize(run.WaitingOn));
			joinRows.Should().Contain(CompletedStatusValue,
				because: "the join completed, so the throw's branch reached it (a message throw is never logged itself)");
			followUpRows.Should().Contain(CompletedStatusValue,
				because: "with a join instead of a terminate the waiting branch runs its step after the message comes");
			buildWarnings.Should().NotContain("before any parallel join",
				because: "a throw that reaches a join is the safe shape and draws no terminate warning");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-22: Run time: the message hand-over with the throw inside its own inner parallel split and join, which then reaches a terminate, while the waiting branch never reaches that inner join. The build warns that the throw can reach a terminate before the waiting branch's join, naming the throw and the wait: the inner join is not the waiting branch's, so it holds nothing. With the inner step's flow ahead of the throw's, the inner join completes on the throw, so the run completes before the step after the wait runs; the outcome depends on that branch order. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process: a throw inside its own inner split and join still ends the run before the waiting branch's step")]
	[AllureDescription("Runs a throw inside an inner parallel split and join that ends in a terminate beside a wait followed by a step, and checks the build warns and, with the inner step's branch first, the step did not run.")]
	public async Task RunProcess_Should_EndTheRunBeforeTheWaitingBranchsStep_WhenTheThrowsInnerJoinIsNotTheWaitsJoin() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the nested-split message hand-over run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string messageName = NewSignalName("RunNested");
			string processName = NewProcessName("RunHandOverNested");
			CallToolResult built = await CreateAsync(context, created, processName,
				NestedSplitHandOverDescriptor(processName, messageName));
			ShouldHaveBuilt(built, "the process whose throw sits in its own inner split and join is an arrange step, so "
				+ "every assertion below is about the wrong failure if it was not built");
			string buildWarnings = WarningText(built);
			JsonObject graph = await DescribeGraphAsync(context, processName);
			string splitUId = Text(Element(graph, "Split1"), "uid")!;
			string followUpUId = Text(Element(graph, "FollowUp1"), "uid")!;

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 60));
			IReadOnlyList<string> splitRows = await ElementLogStatusesAsync(context, run.ProcessId!, splitUId);
			IReadOnlyList<string> followUpRows = await ElementLogStatusesAsync(context, run.ProcessId!, followUpUId);

			// Assert
			buildWarnings.Should().Contain("a terminate end, before any parallel join",
					because: "the inner join is not the waiting branch's, so the build still warns about the terminate")
				.And.Contain("ends the WHOLE run", because: "the warning says what the terminate does")
				.And.Contain("Throw1", because: "the warning names the throw")
				.And.Contain("Wait1", because: "the warning names the wait whose branch is lost");
			run.Status.Should().Be("completed",
				because: "the terminate after the inner join ends the run, which the platform reports as Completed with "
					+ "no error (run error: {0}, waiting on: {1})", run.Error, JsonSerializer.Serialize(run.WaitingOn));
			splitRows.Should().Contain(CompletedStatusValue,
				because: "the outer split started both branches, which also shows this run's elements are logged, so a "
					+ "missing row below means the step did not run");
			followUpRows.Should().BeEmpty(
				because: "the inner step's branch comes first, so the inner join completes on the throw's own flow and "
					+ "the terminate after it ends the run before the released waiting branch reaches its step");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-16: Run time: a run parked on a message wait that no throw releases answers `running` with that wait in waitingOn, typed as a message wait, although the platform logs no row for a message wait (nor for the start event before it). Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process names the message wait a parked run waits on")]
	[AllureDescription("Parks a run on a lone message wait and checks waitingOn names it.")]
	public async Task RunProcess_Should_NameTheMessageWait_ARunIsParkedOn() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the parked message wait run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("RunParkedMessage");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				[("Wait1", EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{NewSignalName("Parked")}}" }"""))]),
				"the process that waits for a message nobody throws");

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 5));
			AddParkedRun(parked, run);

			// Assert
			run.Status.Should().Be("running",
				because: "nothing throws the message, so the run stays parked (run error: {0})", run.Error);
			JsonSerializer.Serialize(run.WaitingOn).Should().Contain("Wait1",
					because: "waitingOn names the message wait the run is parked on")
				.And.Contain("ProcessSchemaIntermediateCatchMessageEvent",
					because: "the wait is typed as the schema element the log would carry");
			string.Join("\n", run.Warnings ?? []).Should().Contain("A message wait never ends by itself",
				because: "unlike a timer, the wait is released only by a throw in the same run");
			(await CancelParkedRunAsync(context, parked, run.ProcessId!)).Should().Be(CancelledStatusValue,
				because: "a run parked on a message nobody throws never ends, so the test cancels it");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-19: Run time: a run parked on a message wait that leads straight into a parallel join, which the other branch's step has already reached, names the wait in waitingOn: a parallel join writes no log row until every branch into it has arrived, so the empty join shows the run has not gone past the wait, and no 'may be parked' warning is drawn. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process names a message wait that leads into a join the other branch reached")]
	[AllureDescription("Parks a run on a message wait that leads into a join the other branch reached, and checks waitingOn names it.")]
	public async Task RunProcess_Should_NameTheMessageWait_WhenItLeadsIntoAJoinTheOtherBranchReached() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the message wait before a join run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("RunWaitBeforeJoin");
			string waitJson = EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{NewSignalName("Join")}}" }""");
			await ArrangeProcessAsync(context, created, processName, $$"""
				{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "Custom",
				  "parameters": [ { "name": "Stepped", "type": "Integer", "direction": "Variable", "value": "0" } ],
				  "elements": [
				    { "name": "Start1", "type": "startEvent" },
				    { "name": "Split1", "type": "parallelGateway" },
				    {{waitJson}},
				    { "name": "Step1", "type": "formulaTask", "formula": { "body": "1", "resultProcessParameter": "Stepped" } },
				    { "name": "Join1", "type": "parallelGateway" },
				    { "name": "End1", "type": "endEvent" } ],
				  "flows": [
				    { "source": "Start1", "target": "Split1" },
				    { "source": "Split1", "target": "Wait1" },
				    { "source": "Split1", "target": "Step1" },
				    { "source": "Wait1", "target": "Join1" },
				    { "source": "Step1", "target": "Join1" },
				    { "source": "Join1", "target": "End1" } ] }
				""", "the process whose message wait, never released, leads into the join the other branch reaches");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			string stepUId = Text(Element(graph, "Step1"), "uid")!;
			string joinUId = Text(Element(graph, "Join1"), "uid")!;

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 5));
			AddParkedRun(parked, run);
			IReadOnlyList<string> stepRows = await ElementLogStatusesAsync(context, run.ProcessId!, stepUId);
			IReadOnlyList<string> joinRows = await ElementLogStatusesAsync(context, run.ProcessId!, joinUId);

			// Assert
			run.Status.Should().Be("running",
				because: "nothing throws the message, so the run stays parked (run error: {0})", run.Error);
			stepRows.Should().Contain(CompletedStatusValue,
				because: "the positive control: the other branch ran its step and went on to the join");
			joinRows.Should().BeEmpty(
				because: "a parallel join writes no row until every branch into it has arrived, the wait's included");
			JsonSerializer.Serialize(run.WaitingOn).Should().Contain("Wait1",
					because: "the empty join shows the run has not gone past the wait")
				.And.Contain("ProcessSchemaIntermediateCatchMessageEvent",
					because: "the wait is typed as the schema element the log would carry");
			string.Join("\n", run.Warnings ?? []).Should().NotContain("may also be parked on the message wait",
				because: "a join is not a way out the other branch can pass alone, so the wait is certain, not possible");
			(await CancelParkedRunAsync(context, parked, run.ProcessId!)).Should().Be(CancelledStatusValue,
				because: "a run parked on a message nobody throws never ends, so the test cancels it");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-20: Run time: a run parked on a message wait whose way out is a plain step that the other branch also flows into, and has already passed, is not named in waitingOn: that step's log row may be the other branch's, so the log cannot show whether the run went past the wait. run-process names the wait in a warning as one the run may be parked on; the run itself is parked on a timer after the step. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process says a parked run may be waiting on a message wait whose way out another branch passes")]
	[AllureDescription("Parks a run on a message wait whose next step the other branch passed, and checks the warning.")]
	public async Task RunProcess_Should_WarnOfAPossibleMessageWait_WhenItsWayOutIsAStepAnotherBranchPasses() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the shared way-out message wait run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("RunSharedWayOut");
			string waitJson = EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{NewSignalName("Shared")}}" }""");
			string timerJson = EventElementJson("Timer1", "timerWait", """{ "value": 1, "unit": "days" }""");
			await ArrangeProcessAsync(context, created, processName, $$"""
				{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "Custom",
				  "parameters": [ { "name": "Stepped", "type": "Integer", "direction": "Variable", "value": "0" } ],
				  "elements": [
				    { "name": "Start1", "type": "startEvent" },
				    { "name": "Split1", "type": "parallelGateway" },
				    {{waitJson}},
				    { "name": "Step1", "type": "formulaTask", "formula": { "body": "1", "resultProcessParameter": "Stepped" } },
				    { "name": "Step2", "type": "formulaTask", "formula": { "body": "2", "resultProcessParameter": "Stepped" } },
				    {{timerJson}},
				    { "name": "End1", "type": "endEvent" } ],
				  "flows": [
				    { "source": "Start1", "target": "Split1" },
				    { "source": "Split1", "target": "Wait1" },
				    { "source": "Split1", "target": "Step1" },
				    { "source": "Wait1", "target": "Step2" },
				    { "source": "Step1", "target": "Step2" },
				    { "source": "Step2", "target": "Timer1" },
				    { "source": "Timer1", "target": "End1" } ] }
				""", "the process whose message wait, never released, leads into a step the other branch passes");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			string sharedUId = Text(Element(graph, "Step2"), "uid")!;

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 5));
			AddParkedRun(parked, run);
			IReadOnlyList<string> sharedRows = await ElementLogStatusesAsync(context, run.ProcessId!, sharedUId);

			// Assert
			run.Status.Should().Be("running",
				because: "nothing throws the message and the other branch waits a day on the timer (run error: {0})",
				run.Error);
			sharedRows.Should().Contain(CompletedStatusValue,
				because: "the positive control: the other branch passed the shared step, which is what hides the wait");
			JsonSerializer.Serialize(run.WaitingOn).Should().NotContain("Wait1",
				because: "the shared step's row may be the other branch's, so the wait is not named as certain");
			string.Join("\n", run.Warnings ?? []).Should().Contain("may also be parked on the message wait",
					because: "the wait the log can neither confirm nor rule out is named as possible")
				.And.Contain("Wait1", because: "the warning names the wait");
			(await CancelParkedRunAsync(context, parked, run.ProcessId!)).Should().Be(CancelledStatusValue,
				because: "a run parked on a message nobody throws and a day-long timer is cancelled by the test");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-21: Run time: a message wait whose message is thrown in the same run, on a parallel branch that meets it in a join, is not reported once the run has gone past it: the run is parked on a one-day timer after the join, waitingOn names the timer and not the wait, and no 'may be parked' warning is drawn - the join's row shows the wait's branch went on. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process does not report a message wait the run went past")]
	[AllureDescription("Releases a message wait by a throw in the same run, parks the run on a timer after the join, and checks waitingOn.")]
	public async Task RunProcess_Should_NotReportAMessageWait_TheRunWentPast() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the released message wait run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("RunWaitReleased");
			string messageName = NewSignalName("Released");
			string waitJson = EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{messageName}}" }""");
			string throwJson = EventElementJson("Throw1", "messageThrow", $$"""{ "name": "{{messageName}}" }""");
			string timerJson = EventElementJson("Timer1", "timerWait", """{ "value": 1, "unit": "days" }""");
			await ArrangeProcessAsync(context, created, processName, $$"""
				{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "Custom",
				  "parameters": [],
				  "elements": [
				    { "name": "Start1", "type": "startEvent" },
				    { "name": "Split1", "type": "parallelGateway" },
				    {{waitJson}},
				    {{throwJson}},
				    { "name": "Join1", "type": "parallelGateway" },
				    {{timerJson}},
				    { "name": "End1", "type": "endEvent" } ],
				  "flows": [
				    { "source": "Start1", "target": "Split1" },
				    { "source": "Split1", "target": "Wait1" },
				    { "source": "Split1", "target": "Throw1" },
				    { "source": "Wait1", "target": "Join1" },
				    { "source": "Throw1", "target": "Join1" },
				    { "source": "Join1", "target": "Timer1" },
				    { "source": "Timer1", "target": "End1" } ] }
				""", "the process whose message wait is released by a throw in the same run before a day-long timer");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			string joinUId = Text(Element(graph, "Join1"), "uid")!;

			// Act
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 10));
			AddParkedRun(parked, run);
			IReadOnlyList<string> joinRows = await ElementLogStatusesAsync(context, run.ProcessId!, joinUId);

			// Assert
			run.Status.Should().Be("running",
				because: "the throw releases the wait, both branches meet in the join, and the run waits a day on the "
					+ "timer (run error: {0})", run.Error);
			joinRows.Should().Contain(CompletedStatusValue,
				because: "the positive control: the join completed, so the wait's branch went past the wait");
			string waitingOn = JsonSerializer.Serialize(run.WaitingOn);
			waitingOn.Should().Contain("Timer1", because: "the run is parked on the timer after the join")
				.And.NotContain("Wait1", because: "the join's row shows the run went past the released wait");
			string.Join("\n", run.Warnings ?? []).Should().NotContain("may also be parked on the message wait",
				because: "a departure through the join is proven, so the wait is not even possible");
			(await CancelParkedRunAsync(context, parked, run.ProcessId!)).Should().Be(CancelledStatusValue,
				because: "a run parked on a day-long timer is cancelled by the test");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-17: A create holding a signalThrow and no confirm-signal-throw is refused with errorCode signal-throw-confirmation-required, naming the signal, the update-clio fallback and the argument, and saves nothing; the same create with the flag builds. Edits that write no throw name - a caption, a snapshot version - need no flag; renaming the signal is refused without it and lands with it, in place and as a new version, and a refused version saves no version.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName)]
	[AllureName("A signal throw is written only with the user's confirmation")]
	[AllureDescription("Checks the signal-throw refusal on create, rename and a renaming version, and that other edits and a plain version need no flag.")]
	public async Task CreateBusinessProcess_Should_RefuseASignalThrow_UntilTheUserConfirmedIt() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("ThrowConsent");
			string signalName = NewSignalName("Consent");
			string renamed = NewSignalName("ConsentRenamed");
			string versionRenamed = NewSignalName("ConsentVersion");
			string descriptor = LinearDescriptor(processName, "[]",
				[("Throw1", EventElementJson("Throw1", "signalThrow", $$"""{ "name": "{{signalName}}" }"""))]);

			// Act
			CallToolResult refused = await CreateAsync(context, created, processName, descriptor);
			CallToolResult confirmed = await CreateAsync(context, created, processName, descriptor,
				confirmSignalThrow: true);
			CallToolResult captionEdit = await ModifyAsync(context, processName, """
				[ { "op": "setElement", "elementName": "Throw1", "elementUpdate": { "caption": "Tell the others" } } ]
				""");
			CallToolResult version = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName,
					["package-name"] = "Custom"
				});
			if (ProcessDesignerE2EArrange.TryReadCreatedVersionName(version, out string versionName)) {
				created.Add(versionName);
			}
			string renameOperations = $$"""
				[ { "op": "setElement", "elementName": "Throw1", "elementUpdate": { "signalThrow": { "name": "{{renamed}}" } } } ]
				""";
			CallToolResult renameRefused = await ModifyAsync(context, processName, renameOperations);
			string afterRefusal = Text(Block(Element(await DescribeGraphAsync(context, processName), "Throw1"),
				"signalThrow"), "name")!;
			CallToolResult renameConfirmed = await ModifyAsync(context, processName, renameOperations,
				confirmSignalThrow: true);
			Dictionary<string, object?> versionArguments = new() {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["package-name"] = "Custom",
				["operations"] = $$"""
					[ { "op": "setElement", "elementName": "Throw1", "elementUpdate": { "signalThrow": { "name": "{{versionRenamed}}" } } } ]
					"""
			};
			CallToolResult versionRefused = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName, versionArguments);
			bool refusedVersionSaved = ProcessDesignerE2EArrange.TryReadCreatedVersionName(versionRefused,
				out string refusedVersionName);
			if (refusedVersionSaved) {
				created.Add(refusedVersionName);
			}
			string sourceAfterVersionRefusal = Text(Block(Element(await DescribeGraphAsync(context, processName),
				"Throw1"), "signalThrow"), "name")!;
			versionArguments["confirm-signal-throw"] = true;
			CallToolResult versionConfirmed = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName, versionArguments);
			bool confirmedVersionSaved = ProcessDesignerE2EArrange.TryReadCreatedVersionName(versionConfirmed,
				out string confirmedVersionName);
			if (confirmedVersionSaved) {
				created.Add(confirmedVersionName);
			}

			// Assert
			ShouldBeRefused(refused, "a throw reaches the whole environment, so the user decides before it is written");
			LogText(refused).Should().Contain("(errorCode: signal-throw-confirmation-required)",
				because: "the code tells the caller this is a question for the user, not a fault to fix");
			LogText(refused).Should().Contain(signalName, because: "the refusal names the signal the user is asked about");
			LogText(refused).Should().Contain("enabled process(es) that start on it",
				because: "the question counts the processes the throw would start, not only the runs waiting for it");
			ShouldReportNothingApplied(refused, "the create is refused before the build saves anything");
			LogText(refused).Should().Contain("confirm-signal-throw=true",
				because: "the refusal names the argument that carries the user's yes");
			LogText(refused).Should().Contain("tell the user to update clio",
				because: "an agent whose clio lacks the argument learns that clio, not the user's answer, is missing");
			ShouldHaveBuilt(confirmed, "the same create with the user's yes builds - and it could not, had the "
				+ "refused one saved the process under this name");
			WarningText(confirmed).Should().Contain("to the whole environment",
				because: "a confirmed throw still says it reaches the whole environment");
			ShouldHaveLanded(captionEdit, "an edit that writes no throw name needs no confirmation");
			ShouldHaveLanded(version, "a version copies the throw it already had, which writes no new name");
			ShouldBeRefused(renameRefused, "a new name is a new reach, so it needs the user's yes again");
			LogText(renameRefused).Should().Contain("(errorCode: signal-throw-confirmation-required)",
				because: "a rename is refused with the same code as a new throw");
			LogText(renameRefused).Should().Contain("renames the throw signal",
				because: "a renamed throw is asked about as a rename, not as a new throw");
			ShouldReportNothingApplied(renameRefused, "the edit is refused before it is saved");
			afterRefusal.Should().Be(signalName, because: "a refused edit saves nothing");
			ShouldHaveLanded(renameConfirmed, "the rename with the user's yes lands");
			Text(Block(Element(await DescribeGraphAsync(context, processName), "Throw1"), "signalThrow"), "name")
				.Should().Be(renamed, because: "the confirmed rename is stored");
			ShouldBeRefused(versionRefused, "a version that renames the throw writes a new name, so it needs the user's yes");
			LogText(versionRefused).Should().Contain("(errorCode: signal-throw-confirmation-required)",
				because: "a renaming version is refused with the same code as an in-place rename");
			ShouldReportNothingApplied(versionRefused, "the version is refused before it is saved");
			refusedVersionSaved.Should().BeFalse(because: "a refused version saves no version");
			sourceAfterVersionRefusal.Should().Be(renamed, because: "a refused version leaves the source as it was");
			ShouldHaveLanded(versionConfirmed, "the renaming version with the user's yes lands");
			confirmedVersionSaved.Should().BeTrue(because: "the confirmed version is saved and named in the answer");
			Text(Block(Element(await DescribeGraphAsync(context, confirmedVersionName), "Throw1"), "signalThrow"), "name")
				.Should().Be(versionRenamed, because: "the confirmed version carries the new name");
		} finally {
			await DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-18: Run time: an in-place edit that removes a timerWait while a run of the process is parked on it is refused with errorCode running-instances-confirmation-required and saves nothing; the same edit with confirm-running-instances lands. Ignored without McpE2E:AllowDestructiveMcpTests.")]
	[AllureTag(ModifyToolName)]
	[AllureName("Removing a wait a run is parked on needs the user's confirmation")]
	[AllureDescription("Parks a run on a day-long timer wait, then removes the wait with and without confirm-running-instances.")]
	public async Task ModifyBusinessProcess_Should_RefuseRemovingAWait_WhileARunIsParkedOnIt() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the running-instances confirmation case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		List<string> parked = [];
		try {
			string processName = NewProcessName("RunningRemove");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				[("Wait1", EventElementJson("Wait1", "timerWait", """{ "value": 1, "unit": "days" }"""))]),
				"the process whose wait a run is parked on");
			RunProcessEnvelope run = await ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync(context, processName,
				() => RunAsync(context, processName, waitTimeout: 5));
			AddParkedRun(parked, run);
			run.Status.Should().Be("running", because: "a day-long wait parks the run (run error: {0})", run.Error);
			const string removeWait = """
				[ { "op": "removeElement", "elementName": "Wait1" },
				  { "op": "addFlow", "source": "Start1", "target": "End1" } ]
				""";

			// Act
			CallToolResult refused = await ModifyAsync(context, processName, removeWait);
			IReadOnlyList<(string? Source, string? Target)> afterRefusal =
				Flows(await DescribeGraphAsync(context, processName));
			CallToolResult confirmed = await ModifyAsync(context, processName, removeWait,
				confirmRunningInstances: true);

			// Assert
			ShouldBeRefused(refused, "a run parked on a removed wait never continues, so the user decides");
			LogText(refused).Should().Contain("(errorCode: running-instances-confirmation-required)",
				because: "the code tells the caller this is a question for the user, not a fault to fix");
			LogText(refused).Should().Contain("Wait1", because: "the refusal names the wait the edit removes");
			LogText(refused).Should().Contain("a stranded run stays Running until someone cancels it",
				because: "the refusal tells the agent that a stranded run has to be cancelled");
			ShouldReportNothingApplied(refused, "the edit is refused before it is saved");
			LogText(refused).Should().Contain("confirm-running-instances=true",
				because: "the refusal names the argument that carries the user's yes");
			LogText(refused).Should().Contain("tell the user to update clio",
				because: "an agent whose clio lacks the argument learns that clio, not the user's answer, is missing");
			afterRefusal.Should().Contain(("Start1", "Wait1"), because: "a refused edit saves nothing");
			ShouldHaveLanded(confirmed, "the same edit with the user's yes lands");
			Flows(await DescribeGraphAsync(context, processName)).Should().Contain(("Start1", "End1"),
				because: "the confirmed edit is stored");
			(await CancelParkedRunAsync(context, parked, run.ProcessId!)).Should().Be(CancelledStatusValue,
				because: "the run stopped at the removed wait never continues, so the test cancels it");
		} finally {
			await CancelLeftoverRunsAsync(context, parked);
			await DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Helpers

	private static Dictionary<string, object?> GraphNode(string name, string type) =>
		new() { ["name"] = name, ["type"] = type };

	private static Dictionary<string, object?> GraphEdge(string source, string target) =>
		new() { ["source"] = source, ["target"] = target, ["flow-kind"] = "sequence" };

	private static void IgnoreUnlessDestructiveTestsAreAllowed(string what) {
		if (!TestConfiguration.Load().AllowDestructiveMcpTests) {
			Assert.Ignore($"Set McpE2E:AllowDestructiveMcpTests=true to run {what}.");
		}
	}

	/// <summary>Runs the process through clio-run; <paramref name="wait"/> false answers right after the launch.</summary>
	private static async Task<RunProcessEnvelope> RunAsync(ProcessDesignerArrangeContext context, string processName,
			int waitTimeout, bool wait = true) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["wait"] = wait,
			["wait-timeout"] = waitTimeout
		};
		CallToolResult result = await context.Session.CallToolAsync(ClioRunTool.ToolName,
			new Dictionary<string, object?> { ["command"] = RunProcessTool.ToolName, ["args"] = args },
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<RunProcessEnvelope>(result);
	}

	/// <summary>
	/// Remembers a run the test leaves parked, so the test cancels it rather than leave it waiting forever; the run must
	/// name its process id.
	/// </summary>
	private static void AddParkedRun(List<string> parked, RunProcessEnvelope run) {
		run.ProcessId.Should().NotBeNullOrEmpty(
			because: $"the run must name its process id, or the test could neither read its log nor cancel it "
				+ $"(status {run.Status}, error {run.Error})");
		parked.Add(run.ProcessId!);
	}

	/// <summary>
	/// Cancels the parked run <paramref name="processId"/> through ProcessEngineService CancelExecution and returns its
	/// SysProcessLog status once it is cancelled, the last status read after a minute, or why the cancel request
	/// failed. The run leaves <paramref name="parked"/> only once the request was accepted, so a failed request leaves
	/// it for <see cref="CancelLeftoverRunsAsync"/>. Deleting the process is not relied on to cancel its runs.
	/// </summary>
	private static async Task<string> CancelParkedRunAsync(ProcessDesignerArrangeContext context, List<string> parked,
			string processId) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		ClioCliCommandResult cancel = await ClioCliCommandRunner.RunAsync(settings,
			["call-service", "--service-path", "ServiceModel/ProcessEngineService.svc/CancelExecution", "-m", "POST",
				"-b", $$"""{ "processDataIds": "{{processId}}" }""", "-e", context.EnvironmentName],
			cancellationToken: context.CancellationTokenSource.Token);
		if (cancel.ExitCode != 0) {
			return $"cancel failed: {cancel.StandardOutput} {cancel.StandardError}";
		}
		parked.Remove(processId);
		return await WaitForStatusAsync(context, processId, CancelledStatusValue, TimeSpan.FromMinutes(1));
	}

	/// <summary>
	/// The finally block's cleanup: cancels, without asserting, every run still in <paramref name="parked"/> - one a
	/// failed assertion left before the test's own cancel - and reports any that did not turn cancelled, so a run left
	/// waiting on the stand is never silent.
	/// </summary>
	private static async Task CancelLeftoverRunsAsync(ProcessDesignerArrangeContext context, List<string> parked) {
		foreach (string id in parked.ToList()) {
			try {
				string status = await CancelParkedRunAsync(context, parked, id);
				if (status != CancelledStatusValue) {
					await TestContext.Error.WriteLineAsync($"The parked run {id} was not cancelled: {status}");
				}
			} catch (Exception exception) {
				await TestContext.Error.WriteLineAsync($"Could not cancel the parked run {id}: {exception.Message}");
			}
		}
	}

	/// <summary>
	/// The <c>SysProcessElementLog</c> status codes of one schema element in one process instance, one per time it ran;
	/// empty when it never ran (or the element is not logged, which the caller rules out with a positive control).
	/// </summary>
	private static async Task<IReadOnlyList<string>> ElementLogStatusesAsync(ProcessDesignerArrangeContext context,
			string processId, string elementUId) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysProcessElementLog",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Status.Value", "StatusValue")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("SysProcess", processId, SelectQueryHelper.GuidDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("SchemaElementUId", elementUId,
					SelectQueryHelper.GuidDataValueType)
			],
			rowCount: 50), "the run's element log rows");
		return [.. rows.EnumerateArray().Select(row => TextOf(row, "StatusValue"))];
	}

	/// <summary>
	/// Reads a process instance's <c>SysProcessLog</c> status code until it is <paramref name="expected"/> or
	/// <paramref name="timeout"/> passes, and returns the last status read.
	/// </summary>
	private static async Task<string> WaitForStatusAsync(ProcessDesignerArrangeContext context, string processId,
			string expected, TimeSpan timeout) {
		Stopwatch elapsed = Stopwatch.StartNew();
		string status = string.Empty;
		while (true) {
			JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysProcessLog",
				[new SelectQueryHelper.SelectQueryColumnDefinition("Status.Value", "StatusValue")],
				[new SelectQueryHelper.SelectQueryFilterDefinition("Id", processId, SelectQueryHelper.GuidDataValueType)],
				rowCount: 1), "the waiting instance's SysProcessLog row");
			status = rows.GetArrayLength() == 0 ? string.Empty : TextOf(rows[0], "StatusValue");
			if (status == expected || elapsed.Elapsed >= timeout) {
				return status;
			}
			await Task.Delay(TimeSpan.FromSeconds(3), context.CancellationTokenSource.Token);
		}
	}

	#endregion

	// A confirmation refusal is answered by the server before it saves, with a 2xx and its own envelope, and the
	// tool declares its one write: the result says nothing was applied. A 500 instead would leave it unknown.
	private static void ShouldReportNothingApplied(CallToolResult result, string because) {
		(string? sideEffect, int? siteStatus) = SiteRefusal(result);
		siteStatus.Should().BeInRange(200, 299,
			because: "the server answers a confirmation refusal in its own envelope, which the proof relies on");
		sideEffect.Should().Be("none", because: Escape(because));
	}
}
