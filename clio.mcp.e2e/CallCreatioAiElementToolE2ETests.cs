using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using Clio.Package;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerStoredReads;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the Call Creatio.ai (Sub-agent) element (<c>type:"callCreatioAi"</c>, the <c>creatioAi</c>
/// block) over the real MCP path. Run manually against a stand, one framework at a time (<c>-f net10.0</c>, then
/// <c>-f net8.0</c>); the process-designer lane runs it with the whole <c>McpE2E.ProcessDesigner</c> category.
/// <para>What only this level can show is the wire and the platform: the block travels as JSON members the server
/// contract must declare, the Sub-agent resolves against the stand's CrtCopilot catalog, the selection generates the
/// Sub-agent's parameters on a real saved schema, and describe reads the block, the fixed outputs and the status
/// codes back from it.</para>
/// <para>Stand prerequisites. CrtCopilot (the <c>ExecuteIntentUserTask</c> schema); without it every case is Ignored
/// with "install CrtCopilot". The Sub-agents the cases call are their own fixtures, created on first use and reused
/// afterwards, and re-saved when a stand holds them in another shape (<see cref="CallCreatioAiSubAgentFixtures"/>):
/// <c>UsrClioE2eSubAgentRecords</c> (Workflows mode, Active, a CompositeObjectList input <c>Records</c> and a text
/// input <c>Question</c>, no outputs of its own) for every case, <c>UsrClioE2eSubAgentAddress</c> (Workflows mode,
/// Active, a text input and the outputs <c>Zip</c> and <c>City</c>) for the retarget case,
/// <c>UsrClioE2eSubAgentChat</c> (Prompt agents, Deactivated so the chat never offers it) for the wrong-mode refusal,
/// <c>UsrClioE2eSubAgentOff</c> (Workflows mode, Deactivated) for the inactive refusal,
/// <c>UsrClioE2eSubAgentRecordsTwin</c> (Workflows mode, Deactivated, the records fixture's caption) for the
/// shared-caption selection and <c>UsrClioE2eSubAgentDev</c> (Workflows mode, In development) for the In-development
/// refusal, which reads <c>SysAdminOperation</c> to know which wording applies - so no product Sub-agent
/// package is needed, and every stand exercises the same shapes. A fixture that can be neither created nor re-saved
/// fails the case with the designer method and its answer. The read-only parity case needs the designer-built process
/// <c>UsrCallCreatioAiDesignerFixture</c>; the run case needs <c>McpE2E:AllowDestructiveMcpTests</c> and an AI
/// service URL. Every case builds its own processes and removes them, newest first, in <c>finally</c>; the fixture
/// Sub-agents are kept for the next run. Strictly sequential: schema writes in a parallel burst take a .NET Framework
/// stand's app pool down.</para>
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class CallCreatioAiElementToolE2ETests {

	private const string CreateToolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;
	private const string ModifyToolName = ModifyBusinessProcessTool.ModifyBusinessProcessToolName;
	private const string NewVersionToolName = ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName;

	/// <summary>
	/// The CrtProcessBuilder the fixture runs against. The creatioAi block was first released in 1.6.6.268; the pin is the
	/// create/modify floor this clio enforces (1.6.6.297, the intermediate events, the in-place caption rename, their review fixes, the write confirmations, their texts, their rewording, the retest fixes, the custom-signal narrowing, the start-count lower bound, the full review round, the message start): below it clio refuses create and modify, so a lower pin would fail the
	/// cases instead of Ignoring them. Raise it with that floor or when a case starts asserting newer package
	/// behaviour, not on every rebundle.
	/// </summary>
	private const string MinimumPackageVersion = "1.6.6.297";

	/// <summary>What the skip message calls these tests.</summary>
	private const string Subject = "Call Creatio.ai element";

	/// <summary>The user task the element is built on, shipped by CrtCopilot.</summary>
	private const string TaskName = "ExecuteIntentUserTask";

	/// <summary>The build token describe reports for a Call Creatio.ai element.</summary>
	private const string AiBuildType = "callcreatioai";

	/// <summary>The Workflows-mode Active fixture Sub-agent every case calls; it has a CompositeObjectList input.</summary>
	private const string WorkflowsAgent = CallCreatioAiSubAgentFixtures.RecordsAgent;

	/// <summary>The CompositeObjectList input of <see cref="WorkflowsAgent"/>.</summary>
	private const string CollectionInput = CallCreatioAiSubAgentFixtures.CollectionInput;

	/// <summary>A text input of <see cref="WorkflowsAgent"/>.</summary>
	private const string TextInput = CallCreatioAiSubAgentFixtures.TextInput;

	/// <summary>A Prompt-agents (Chat) fixture skill, deactivated, which a process may not call.</summary>
	private const string PromptAgentsSkill = CallCreatioAiSubAgentFixtures.ChatSkill;

	/// <summary>A deactivated Workflows-mode fixture Sub-agent, which a process may not call.</summary>
	private const string InactiveAgent = CallCreatioAiSubAgentFixtures.InactiveAgent;

	/// <summary>A second Workflows-mode fixture Sub-agent, with a text input and text outputs.</summary>
	private const string AddressAgent = CallCreatioAiSubAgentFixtures.AddressAgent;

	/// <summary>The text input of <see cref="AddressAgent"/>.</summary>
	private const string AddressInput = CallCreatioAiSubAgentFixtures.AddressInput;

	/// <summary>The en-US caption <see cref="WorkflowsAgent"/> shares with its deactivated twin.</summary>
	private const string SharedCaption = CallCreatioAiSubAgentFixtures.RecordsCaption;

	/// <summary>An In-development Workflows-mode fixture Sub-agent.</summary>
	private const string DevelopmentAgent = CallCreatioAiSubAgentFixtures.DevelopmentAgent;

	/// <summary>The designer-built fixture of the parity case.</summary>
	private const string DesignerFixtureName = "UsrCallCreatioAiDesignerFixture";

	/// <summary>The fixed outputs describe lists before the Sub-agent's own.</summary>
	private static readonly string[] FixedOutputs =
		["ExecutionStatus", "ExecutionStatusId", "ErrorMessage", "WarningMessage", "ResponseText"];

	/// <summary>The eight status codes a branch from the element takes, in the designer's order.</summary>
	private static readonly string[] StatusCodes = [
		"ExecutedSuccessfully", "FailedToExecute", "CantGenerateGoodResponse", "InsufficientPermissions",
		"ResponseParsingFailed", "IntentNotFound", "WrongIntentMode", "InactiveIntent"
	];

	#region Methods: Tests - create and describe

	[Test]
	[Description("TC-I-01: a create builds Start -> Read data (Contact, collection) -> Call Creatio.ai calling the Workflows-mode fixture Sub-agent UsrClioE2eSubAgentRecords, with its CompositeObjectList input Records mapped from the Read data ResultCompositeObjectList and its text input Question from a process parameter, then a conditional flow on ExecutedSuccessfully to a Formula element that reads the element's ResponseText output into a process parameter, and a default flow. Describe reads the block back - the agent by code, found, Workflows mode, the five fixed outputs, the eight status codes, both inputs bound - the conditional flow's results as codes, and the Formula's body as a reference to the element's ResponseText parameter. Re-applying the described block through setElement changes nothing.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds the Read data -> Call Creatio.ai -> status branch -> output reader chain and describe reads it back re-appliably")]
	public async Task CreateBusinessProcess_Should_BuildTheReadDataChain_AndDescribeItBackReappliably() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Chain");
			string descriptor = Descriptor(processName, """
				[ { "name": "IssueText", "type": "Text", "direction": "In" },
				  { "name": "Answer", "type": "Text", "direction": "Out" } ]
				""",
				[
					StartJson, ReadContactsJson, AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}" }"""),
					AnswerFormulaJson, EndJson("EndOk"), EndJson("EndFailed")
				],
				$$"""
				[ { "source": "StartEvent1", "target": "ReadData1" }, { "source": "ReadData1", "target": "Ai1" },
				  { "source": "Ai1", "target": "Formula1", "kind": "conditional", "results": ["ExecutedSuccessfully"], "label": "Success" },
				  { "source": "Formula1", "target": "EndOk" },
				  { "source": "Ai1", "target": "EndFailed", "kind": "default", "label": "Failed" } ]
				""",
				$$"""
				[ { "elementName": "Ai1", "elementParameter": "{{CollectionInput}}",
				    "sourceElement": "ReadData1", "sourceElementParameter": "ResultCompositeObjectList" },
				  { "elementName": "Ai1", "elementParameter": "{{TextInput}}", "processParameter": "IssueText" } ]
				""");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);
			JsonObject graph = await DescribeGraphAsync(context, processName);
			JsonObject element = Element(graph, "Ai1");
			JsonObject block = AiBlock(element);
			CallToolResult replayed = await ModifyAsync(context, processName,
				$$"""[ { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": {{block.ToJsonString()}} } } ]""");
			JsonObject after = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));

			// Assert
			ShouldHaveBuilt(callResult, "a Workflows-mode Sub-agent with a full collection and a text mapped is an ordinary create");
			Text(element, "buildType").Should().Be(AiBuildType, because: "describe reports the element's build token");
			Text(block, "agent").Should().Be(WorkflowsAgent, because: "describe names the stored Sub-agent by its code");
			Text(block, "agentUId").Should().NotBeNullOrWhiteSpace(because: "the stored Sub-agent UId reads back");
			block["found"]!.GetValue<bool>().Should().BeTrue(because: "the stored UId resolves to a Sub-agent on the stand");
			Text(block, "agentMode").Should().Be("Workflows", because: "the Sub-agent's Where to use reads back");
			Strings(block, "outputs").Should().Contain(FixedOutputs,
				because: "the fixed outputs are listed even when nothing reads them");
			Strings(block, "results").Should().Equal(StatusCodes,
				because: "describe lists the eight status codes in the designer's order");
			JsonObject collection = Input(block, CollectionInput);
			Text(collection, "type").Should().Be("CompositeObjectList", because: "the collection input keeps its type");
			collection["bound"]!.GetValue<bool>().Should().BeTrue(because: "the Read data collection is mapped onto it");
			Input(block, TextInput)["bound"]!.GetValue<bool>().Should().BeTrue(
				because: "the process parameter is mapped onto the text input");
			Strings(Flow(graph, "Ai1", "Formula1"), "results").Should().Equal(["ExecutedSuccessfully"],
				because: "a status branch reads back as its code, not a raw status GUID");
			JsonObject formula = Element(graph, "Formula1")["formula"].Should().BeOfType<JsonObject>(
				because: "the element on the success branch is described as a Formula").Which;
			string body = Text(formula, "body") ?? string.Empty;
			body.Should().ContainEquivalentOf($"[Element:{{{(Text(element, "uid") ?? string.Empty).Trim('{', '}')}}}]",
				because: $"the Formula on the success branch reads the Call Creatio.ai element; the body read: {body}");
			body.Should().ContainEquivalentOf($"[Parameter:{{{ParameterUId(element, "ResponseText")}}}]",
				because: $"and that element's ResponseText output; the body read: {body}");
			Text(formula["target"]!.AsObject(), "resultProcessParameter").Should().Be("Answer",
				because: "the Formula writes the AI answer into the process parameter it was given");
			replayed.IsError.Should().NotBeTrue(because: "a described block re-applies through setElement");
			ShouldHaveLanded(replayed, "a described block is an ordinary setElement");
			LogText(replayed).Should().NotContainEquivalentOf("is not a key",
				because: "every member describe reports is either a write key or a tolerated read-back");
			JsonNode.DeepEquals(after, block).Should().BeTrue(
				because: $"re-applying the described block changes nothing; before {block.ToJsonString()}, after {after.ToJsonString()}");
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	// The refusals are the package's own wording (CallCreatioAiAgentResolver); each case asserts only what the caller
	// needs: the name sent and where to go instead.
	// The sent name shares five words with the records fixture (code and caption) and four with the address fixture, so
	// the records fixture is listed first; a list in code order would start with the address fixture.
	[TestCase("UsrClioE2eNoSuchRecordsAgent", new[] { "no Sub-agent matches 'UsrClioE2eNoSuchRecordsAgent'",
		"Sub-agents a process may call: " + WorkflowsAgent + " (" }, TestName = "Unknown Sub-agent")]
	// The Prompt-agents fixture is also deactivated (so the chat never routes to it), and the refusal names every
	// failing condition: the case asserts the mode reason is among them, not that it is the only one.
	[TestCase(PromptAgentsSkill, new[] { "'" + PromptAgentsSkill + "' cannot be called from a process",
		"its Where to use is Prompt agents (chat only)", "set Where to use = Workflows" }, TestName = "Prompt-agents skill")]
	[TestCase(InactiveAgent, new[] { "'" + InactiveAgent + "' cannot be called from a process", "it is deactivated - activate it" },
		TestName = "Deactivated Sub-agent")]
	[Description("TC-I-02: an unknown Sub-agent is refused listing the Sub-agents a process may call, the closest names first; the Prompt-agents fixture skill UsrClioE2eSubAgentChat is refused naming its Where to use (Prompt agents, not Workflows) among the failing conditions; and the deactivated Workflows-mode fixture UsrClioE2eSubAgentOff is refused because it is deactivated. Nothing is created in any case: describe of the process name answers that it was not found.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process refuses a Sub-agent a process cannot call and creates nothing")]
	public async Task CreateBusinessProcess_Should_RefuseAnUncallableSubAgent_AndCreateNothing(string agent,
			string[] expectedFragments) {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Refuse");
			string descriptor = LinearDescriptor(processName, "[]",
				AiElementJson("Ai1", $$"""{ "agent": "{{agent}}" }"""), "[]");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldBeRefused(callResult, "a Sub-agent a process cannot call is refused before anything is saved");
			string log = LogText(callResult);
			foreach (string fragment in expectedFragments) {
				log.Should().Contain(fragment, because: "the refusal names what was sent and what to do instead");
			}
			await ShouldNotExistAsync(context, processName);
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	// RF12: a typed non-collection source gets the element's remedy (from CrtProcessBuilder 1.6.6.270; the generic type
	// check before), an entity collection the Sub-agent check that names ResultCompositeObjectList.
	[TestCase("""{ "elementName": "Ai1", "elementParameter": "Records", "processParameter": "IssueText" }""",
		new[] { "input 'Records' is a collection and", "is not. Map a full collection onto it" },
		TestName = "A text process parameter onto the collection input")]
	[TestCase("""{ "elementName": "Ai1", "elementParameter": "Records", "sourceElement": "ReadData1", "sourceElementParameter": "ResultEntityCollection" }""",
		new[] { "an entity collection is not passed to a Sub-agent", "ResultCompositeObjectList" }, TestName = "Read data ResultEntityCollection")]
	[Description("TC-I-03: a Text process parameter and a Read data ResultEntityCollection mapped onto the Sub-agent's CompositeObjectList input are refused - the first naming the input and asking for a full collection (not the generic type check), the second naming ResultCompositeObjectList as the collection to map instead. Nothing is created: describe of the process name answers that it was not found.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process refuses a non-collection source onto a Sub-agent collection input")]
	public async Task CreateBusinessProcess_Should_RefuseANonCollectionSource_OntoTheCollectionInput(string mappingJson,
			string[] expectedFragments) {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Coll");
			string descriptor = Descriptor(processName, IssueParameterJson,
				[StartJson, ReadContactsJson, AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}" }"""), EndJson("EndEvent1")],
				"""
				[ { "source": "StartEvent1", "target": "ReadData1" }, { "source": "ReadData1", "target": "Ai1" },
				  { "source": "Ai1", "target": "EndEvent1" } ]
				""",
				$"[ {mappingJson} ]");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldBeRefused(callResult, "a Sub-agent collection input takes a full CompositeObjectList only");
			string log = LogText(callResult);
			foreach (string fragment in expectedFragments) {
				log.Should().Contain(fragment, because: "the refusal names the input and the collection to map instead");
			}
			await ShouldNotExistAsync(context, processName);
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-12: a caption two Sub-agents share, of which only one can be called from a process (UsrClioE2eSubAgentRecords; its deactivated twin UsrClioE2eSubAgentRecordsTwin is not), selects the callable one, as the designer's list offers only that one: the build lands and describe reads the element back calling UsrClioE2eSubAgentRecords.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process selects the one callable Sub-agent among a shared caption")]
	public async Task CreateBusinessProcess_Should_SelectTheOneCallableSubAgent_OfASharedCaption() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Caption");
			string descriptor = LinearDescriptor(processName, "[]",
				AiElementJson("Ai1", $$"""{ "agent": "{{SharedCaption}}" }"""), "[]");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldHaveLanded(callResult, "one Sub-agent of the shared caption can be called, so the caption names it");
			JsonObject block = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));
			Text(block, "agent").Should().Be(WorkflowsAgent, because: "the callable Sub-agent was selected, not its twin");
			WarningText(callResult).Should().Contain(
				$"the caption '{SharedCaption}' is shared by 2 Sub-agents; selected '{WorkflowsAgent}', the only one a process may call",
				because: "the caption alone did not name the Sub-agent, so the build names the code it took");
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-13: the In-development fixture Sub-agent UsrClioE2eSubAgentDev is selectable only by a user who holds the CanDevelopAISkills operation. Without it the build is refused saying which case applies - the site has no such operation, or the user does not hold it - and nothing is created; with it the build lands with the In-development notice.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process words the In-development refusal by whether the site has the operation")]
	public async Task CreateBusinessProcess_Should_WordTheInDevelopmentRefusal_ByTheOperation() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		bool siteHasTheOperation = await SiteHasTheDevelopOperationAsync(context);
		List<string> created = [];
		try {
			string processName = NewProcessName("Dev");
			string descriptor = LinearDescriptor(processName, "[]",
				AiElementJson("Ai1", $$"""{ "agent": "{{DevelopmentAgent}}" }"""), "[]");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);

			// Assert
			if (!siteHasTheOperation) {
				ShouldBeRefused(callResult, "nobody can select an In-development Sub-agent where the site has no such operation");
				LogText(callResult).Should().Contain(
					"it is In development, and this site has no CanDevelopAISkills operation, so no user can select or run it",
					because: "the refusal says the site, not only the user, lacks the operation");
				await ShouldNotExistAsync(context, processName);
			} else if (McpCommandExecutionParser.Extract(callResult).ExitCode != 0) {
				ShouldBeRefused(callResult, "the site has the operation, so only a user without it is refused");
				LogText(callResult).Should().Contain("it is In development, and you do not have the CanDevelopAISkills operation",
					because: "the refusal says the user lacks the operation the site has");
				await ShouldNotExistAsync(context, processName);
			} else {
				ShouldHaveLanded(callResult, "a user holding the operation selects an In-development Sub-agent");
				WarningText(callResult).Should().Contain("In development",
					because: "the build carries the notice to activate the Sub-agent before the process goes live");
			}
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Tests - modify

	[Test]
	[Description("TC-I-04: two elements call the fixture Sub-agent UsrClioE2eSubAgentAddress and the second reads the first's output Zip. Retargeting the first to UsrClioE2eSubAgentRecords is refused naming only the read output (Zip, read by Ai2) and leaves it unchanged; re-selecting the same Sub-agent changes nothing; resync:true is accepted and leaves it in sync, with an empty drift.restamped; retargeting the second (whose outputs nobody reads) lands with a notice naming the removed parameters and the lost mapping - its inputs and outputs become UsrClioE2eSubAgentRecords' - and a changed mapping onto the new input lands too; the described block of the retargeted element re-applies unchanged.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process retargets a Call Creatio.ai element behind the removal guard")]
	public async Task ModifyBusinessProcess_Should_Retarget_BehindTheRemovalGuard() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Retarget");
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName,
				"""[ { "name": "Address", "type": "Text", "direction": "In" } ]""",
				[
					StartJson,
					AiElementJson("Ai1", $$"""{ "agent": "{{AddressAgent}}" }"""),
					AiElementJson("Ai2", $$"""{ "agent": "{{AddressAgent}}" }"""),
					EndJson("EndEvent1")
				],
				"""
				[ { "source": "StartEvent1", "target": "Ai1" }, { "source": "Ai1", "target": "Ai2" },
				  { "source": "Ai2", "target": "EndEvent1" } ]
				""",
				"""
				[ { "elementName": "Ai1", "elementParameter": "FullAddress", "processParameter": "Address" },
				  { "elementName": "Ai2", "elementParameter": "FullAddress", "sourceElement": "Ai1", "sourceElementParameter": "Zip" } ]
				"""), "the two-element address process");
			JsonObject before = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));

			// Act
			CallToolResult guarded = await ModifyAsync(context, processName, SetAgent("Ai1", WorkflowsAgent));
			JsonObject afterGuard = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));
			CallToolResult sameAgent = await ModifyAsync(context, processName, SetAgent("Ai1", AddressAgent));
			JsonObject afterSame = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));
			CallToolResult resync = await ModifyAsync(context, processName,
				"""[ { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": { "resync": true } } } ]""");
			CallToolResult retarget = await ModifyAsync(context, processName, SetAgent("Ai2", WorkflowsAgent));
			CallToolResult remapped = await ModifyAsync(context, processName, $$"""
				[ { "op": "addMapping", "mapping": { "elementName": "Ai2", "elementParameter": "{{TextInput}}",
				    "sourceElement": "Ai1", "sourceElementParameter": "Zip" } } ]
				""");
			JsonObject graph = await DescribeGraphAsync(context, processName);
			JsonObject second = AiBlock(Element(graph, "Ai2"));
			CallToolResult replayed = await ModifyAsync(context, processName,
				$$"""[ { "op": "setElement", "elementName": "Ai2", "elementUpdate": { "creatioAi": {{second.ToJsonString()}} } } ]""");
			JsonObject replayedBlock = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai2"));

			// Assert
			ShouldBeRefused(guarded, "a retarget that removes an output another element reads is refused");
			LogText(guarded).Should().Contain($"Cannot switch element 'Ai1' to the Sub-agent '{WorkflowsAgent}'",
				because: "the refusal says the switch was not applied");
			LogText(guarded).Should().Contain("that Sub-agent has no output Zip, and ",
				because: "the refusal names the parameter that is still read and why it goes");
			LogText(guarded).Should().Contain("Ai2", because: "the refusal names the reader");
			LogText(guarded).Should().NotContain("has no output City",
				because: "an output nothing reads is no reason to refuse and is not named");
			JsonNode.DeepEquals(afterGuard, before).Should().BeTrue(
				because: $"a refused retarget writes nothing; before {before.ToJsonString()}, after {afterGuard.ToJsonString()}");
			ShouldHaveLanded(sameAgent, "re-selecting the stored Sub-agent is an ordinary setElement");
			JsonNode.DeepEquals(afterSame, before).Should().BeTrue(
				because: $"re-selecting the same Sub-agent is a no-op; before {before.ToJsonString()}, after {afterSame.ToJsonString()}");
			ShouldHaveLanded(resync, "resync on an element whose Sub-agent resolves is accepted");
			JsonObject first = AiBlock(Element(graph, "Ai1"));
			Text(first, "agent").Should().Be(AddressAgent, because: "neither the refusal nor the resync changed the selection");
			first["inSync"]!.GetValue<bool>().Should().BeTrue(because: "after a resync the element matches its Sub-agent");
			(first["drift"]?["restamped"] as JsonArray).Should().NotBeNull(because: "the shipped CrtProcessBuilder reports drift.restamped")
				.And.BeEmpty(because: "every parameter of an element built in this process carries this process's stamp");
			ShouldHaveLanded(retarget, "a retarget whose removed outputs nobody reads is an ordinary setElement");
			WarningText(retarget).Should().Contain(
					$"Call Creatio.ai element 'Ai2' was switched to the Sub-agent '{WorkflowsAgent}': removed the input(s) "
					+ $"{AddressInput} and the output(s) ",
					because: "a switch reports the parameters it removed")
				.And.Contain($"the value (mapping or constant) of {AddressInput} is gone with it",
					because: "the input's mapping was removed with it")
				.And.Contain($"Map the new input(s) {CollectionInput}",
					because: "the switch names the inputs the new Sub-agent adds, which need a mapping");
			ShouldHaveLanded(remapped, "a mapping onto an input the retarget generated is an ordinary addMapping");
			Text(second, "agent").Should().Be(WorkflowsAgent, because: "the retarget landed");
			Strings(second, "outputs").Should().BeEquivalentTo(FixedOutputs,
				because: $"{WorkflowsAgent} declares no outputs of its own, so the address outputs are gone");
			((second["inputs"] as JsonArray) ?? []).OfType<JsonObject>().Select(input => Text(input, "name")).Should()
				.Contain(CollectionInput, because: "the new Sub-agent's inputs were generated")
				.And.NotContain("FullAddress", because: "the old Sub-agent's input was removed");
			Input(second, TextInput)["bound"]!.GetValue<bool>().Should().BeTrue(
				because: "the changed mapping onto the new input was stored");
			ShouldHaveLanded(replayed, "the described block of a retargeted element re-applies through setElement");
			JsonNode.DeepEquals(replayedBlock, second).Should().BeTrue(
				because: $"the described block round-trips; before {second.ToJsonString()}, after {replayedBlock.ToJsonString()}");
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-11: modify-business-process-as-new-version carries a Call Creatio.ai element into the new version: a process with one element calling the fixture Sub-agent UsrClioE2eSubAgentRecords (its text input mapped) is saved as a new version in Custom through a setElement that sends the described creatioAi block back. The version is saved, and its element describes back with the same block - the same Sub-agent, in sync, the input still bound - so the round trip through the new-version path changes nothing either.")]
	[AllureTag(NewVersionToolName)]
	[AllureName("modify-business-process-as-new-version round-trips a Call Creatio.ai element's described block")]
	public async Task ModifyAsNewVersion_Should_RoundTripTheDescribedBlock() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("NewVersion");
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName, IssueParameterJson,
				[StartJson, AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}" }"""), EndJson("EndEvent1")],
				"""[ { "source": "StartEvent1", "target": "Ai1" }, { "source": "Ai1", "target": "EndEvent1" } ]""",
				$$"""[ { "elementName": "Ai1", "elementParameter": "{{TextInput}}", "processParameter": "IssueText" } ]"""),
				"the one-element process");
			JsonObject before = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));

			// Act
			CallToolResult saved = await ProcessDesignerE2EArrange.CallToolAsync(context, NewVersionToolName,
				new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName,
					["package-name"] = "Custom",
					["operations"] = $$"""[ { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": {{before.ToJsonString()}} } } ]"""
				});
			IgnoreWhenProcessBuilderIsBehind(ToolText(saved), MinimumPackageVersion);
			// The platform composes the version's name, so it cannot be registered before the call; it is registered
			// as soon as the response names it, before any assertion on the response can throw past the cleanup. It is
			// registered last: the cleanup deletes newest first, so the version goes before its root, which the
			// platform refuses to delete while the version depends on it.
			if (ProcessDesignerE2EArrange.TryReadCreatedVersionName(saved, out string createdVersion)) {
				created.Add(createdVersion);
			}

			// Assert
			ShouldHaveLanded(saved, "a described block sent back through the new-version path is an ordinary setElement");
			string versionName = ProcessDesignerE2EArrange.CreatedVersionName(saved);
			JsonObject after = AiBlock(Element(await DescribeGraphAsync(context, versionName), "Ai1"));
			JsonNode.DeepEquals(after, before).Should().BeTrue(
				because: $"the version's element describes back with the block it was sent; before {before.ToJsonString()}, after {after.ToJsonString()}");
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-06: setFlowResults re-selects two status branches leaving a Call Creatio.ai element (built on placeholder codes beside a default flow, as the flow-kind rules require) by code (ExecutedSuccessfully) and by the designer's en-US caption alias (Execution Error), and describe returns both as codes (ExecutedSuccessfully, FailedToExecute); a status outside the eight (InProgress) is refused listing the codes the element offers.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process setFlowResults selects Call Creatio.ai status branches by code and caption")]
	public async Task ModifyBusinessProcess_Should_SelectStatusBranches_ByCodeAndCaption() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Results");
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName, "[]",
				[StartJson, AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}" }"""), EndJson("EndOk"), EndJson("EndFail"), EndJson("EndElse")],
				"""
				[ { "source": "StartEvent1", "target": "Ai1" },
				  { "source": "Ai1", "target": "EndOk", "kind": "conditional", "results": ["InsufficientPermissions"] },
				  { "source": "Ai1", "target": "EndFail", "kind": "conditional", "results": ["IntentNotFound"] },
				  { "source": "Ai1", "target": "EndElse", "kind": "default" } ]
				""", "[]"), "the process with two status branches and a default branch leaving the element");

			// Act
			CallToolResult selected = await ModifyAsync(context, processName, """
				[ { "op": "setFlowResults", "source": "Ai1", "target": "EndOk", "results": ["ExecutedSuccessfully"] },
				  { "op": "setFlowResults", "source": "Ai1", "target": "EndFail", "results": ["Execution Error"] } ]
				""");
			CallToolResult unknown = await ModifyAsync(context, processName, """
				[ { "op": "setFlowResults", "source": "Ai1", "target": "EndFail", "results": ["InProgress"] } ]
				""");
			JsonObject graph = await DescribeGraphAsync(context, processName);

			// Assert
			ShouldHaveLanded(selected, "a status code and a designer caption alias are both accepted");
			Strings(Flow(graph, "Ai1", "EndOk"), "results").Should().Equal(["ExecutedSuccessfully"],
				because: "a branch selected by code reads back as the code");
			Strings(Flow(graph, "Ai1", "EndFail"), "results").Should().Equal(["FailedToExecute"],
				because: "a branch selected by its en-US caption reads back as the code it aliases");
			ShouldBeRefused(unknown, "a status the element never answers with cannot select a branch");
			string log = LogText(unknown);
			log.Should().Contain("'InProgress'", because: "the refusal names the result sent");
			foreach (string code in StatusCodes) {
				log.Should().Contain(code, because: "the refusal lists every status code the element offers");
			}
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-10: a Process file element (one contact's attachments, handed to the following elements) feeds a Call Creatio.ai element through files: the first entry the Process file output ObjectFiles, the second a File process parameter. Describe shows the slots Files1 and Files2 with their sources; resync:true keeps both slots unchanged. A files entry carrying a value is refused naming the entry - a file has no constant form - and nothing is created.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process hands files to a Call Creatio.ai element and refuses a constant")]
	public async Task CreateBusinessProcess_Should_HandFilesToTheSubAgent_AndRefuseAConstant() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Files");
			string refusedName = NewProcessName("FilesValue");
			string fileParametersJson = """
				[ { "name": "ContactRef", "type": "Lookup", "referenceSchema": "Contact", "direction": "In" },
				  { "name": "Doc", "type": "File", "direction": "In" } ]
				""";
			string descriptor = Descriptor(processName, fileParametersJson,
				[
					StartJson, FileElementJson,
					AiElementJson("Ai1", $$"""
						{ "agent": "{{WorkflowsAgent}}",
						  "files": [ { "sourceElement": "OF1", "sourceElementParameter": "ObjectFiles" }, { "processParameter": "Doc" } ] }
						"""),
					EndJson("EndEvent1")
				],
				"""
				[ { "source": "StartEvent1", "target": "OF1" }, { "source": "OF1", "target": "Ai1" },
				  { "source": "Ai1", "target": "EndEvent1" } ]
				""", "[]");

			// Act
			CallToolResult callResult = await CreateAsync(context, created, processName, descriptor);
			JsonObject builtBlock = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));
			CallToolResult resync = await ModifyAsync(context, processName,
				"""[ { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": { "resync": true } } } ]""");
			JsonObject resyncedBlock = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));
			CallToolResult refused = await CreateAsync(context, created, refusedName, LinearDescriptor(refusedName, "[]",
				AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}", "files": [ { "value": "x" } ] }"""), "[]"));

			// Assert
			ShouldHaveBuilt(callResult, "a file collection and a single File parameter are both accepted as files");
			List<JsonObject> slots = FileSlots(builtBlock);
			slots.Select(slot => Text(slot, "slot")).Should().Equal(["Files1", "Files2"],
				because: "one slot per files entry, numbered in order");
			Text(slots[0], "sourceElement").Should().Be("OF1", because: "the first slot reads the Process file element");
			Text(slots[0], "sourceElementParameter").Should().Be("ObjectFiles",
				because: "the first slot is bound to the element's file collection output");
			Text(slots[1], "processParameter").Should().Be("Doc", because: "the second slot reads the File process parameter");
			ShouldHaveLanded(resync, "resync on an element with files slots is accepted");
			JsonNode.DeepEquals(resyncedBlock["files"], builtBlock["files"]).Should().BeTrue(
				because: $"a resync never touches the files slots; before {TimerStartE2ESupport.Json(builtBlock["files"])}, after {TimerStartE2ESupport.Json(resyncedBlock["files"])}");
			ShouldBeRefused(refused, "a files entry takes no constant");
			LogText(refused).Should().Contain("creatioAi.files[0].value", because: "the refusal names the entry and the member");
			LogText(refused).Should().Contain("no constant form", because: "the refusal says why a value cannot pass a file");
			await ShouldNotExistAsync(context, refusedName);
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Tests - validation, parity and run time

	[Test]
	[Description("TC-I-05: validate-process-graph over a described Call Creatio.ai element: the element's build type is read from describe and validated in a Start -> element -> End graph, which validates with no UNKNOWN finding.")]
	[AllureTag(ValidateProcessGraphTool.ToolName)]
	[AllureName("validate-process-graph accepts a described Call Creatio.ai element")]
	public async Task ValidateProcessGraph_Should_AcceptADescribedCallCreatioAiElement() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		List<string> created = [];
		try {
			string processName = NewProcessName("Validate");
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}" }"""), "[]"), "the process with a Call Creatio.ai element");
			string buildType = Text(Element(await DescribeGraphAsync(context, processName), "Ai1"), "buildType") ?? string.Empty;

			// Act
			CallToolResult callResult = await ProcessDesignerE2EArrange.CallToolAsync(context, ValidateProcessGraphTool.ToolName,
				new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["nodes"] = new[] { GraphNode("s", "startEvent"), GraphNode("a", buildType), GraphNode("e", "endEvent") },
					["edges"] = new[] { GraphEdge("s", "a"), GraphEdge("a", "e") }
				});

			// Assert
			buildType.Should().Be(AiBuildType,
				because: "the node type validated is the one describe reported, so the graph is the described one");
			ValidateProcessGraphResponse response =
				EntitySchemaStructuredResultParser.Extract<ValidateProcessGraphResponse>(callResult);
			response.Success.Should().BeTrue(because: "the graph is well formed; the error was: {0}", response.Error);
			(response.Findings ?? []).Where(finding => finding.RuleId == "UNKNOWN").Should().BeEmpty(
				because: "callcreatioai is a known build type");
			response.HasErrors.Should().NotBe(true, because: "Start -> Call Creatio.ai -> End violates no connection rule");
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-08: read-only parity - describe of the designer-built process UsrCallCreatioAiDesignerFixture reports its Call Creatio.ai element's block (found, the five fixed outputs, the eight status codes, any status branch as codes), and a server-built element selecting the same Sub-agent describes alike: the same agent, UId, caption, type, mode, status, outputs, results and input names and types - so what the designer stores and what the builder writes read the same. Ignored when the fixture is absent.")]
	[AllureTag(DescribeProcessTool.ToolName)]
	[AllureName("describe reads a designer-built Call Creatio.ai element in the same shape the builder writes")]
	public async Task DescribeProcess_Should_ReadTheDesignerFixture_InTheBuildersShape() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		await IgnoreUnlessDesignerFixtureExistsAsync(context);
		List<string> created = [];
		try {
			JsonObject designerGraph = await DescribeGraphAsync(context, DesignerFixtureName);
			JsonObject designerElement = (designerGraph["elements"] as JsonArray ?? []).OfType<JsonObject>()
				.Should().ContainSingle(element => Text(element, "buildType") == AiBuildType,
					because: "the fixture holds exactly one Call Creatio.ai element").Which;
			JsonObject designerBlock = AiBlock(designerElement);
			string designerName = Text(designerElement, "name") ?? string.Empty;
			string processName = NewProcessName("Parity");

			// Act
			await ArrangeProcessAsync(context, created, processName, LinearDescriptor(processName, "[]",
				AiElementJson("Ai1", new JsonObject { ["agent"] = Text(designerBlock, "agent") }.ToJsonString()), "[]"),
				"the server-built element selecting the fixture's Sub-agent");
			JsonObject builtBlock = AiBlock(Element(await DescribeGraphAsync(context, processName), "Ai1"));

			// Assert
			designerBlock["found"]!.GetValue<bool>().Should().BeTrue(because: "the fixture's Sub-agent resolves on the stand");
			Strings(designerBlock, "outputs").Should().Contain(FixedOutputs,
				because: "describe lists the fixed outputs of a designer-built element too");
			Strings(designerBlock, "results").Should().Equal(StatusCodes,
				because: "describe lists the eight status codes for a designer-built element too");
			foreach (JsonObject flow in (designerGraph["flows"] as JsonArray ?? []).OfType<JsonObject>()
					.Where(flow => Text(flow, "source") == designerName && flow["results"] is JsonArray)) {
				Strings(flow, "results").Should().BeSubsetOf(StatusCodes,
					because: "a designer-stored status branch reads back as codes, not raw status GUIDs");
			}
			JsonNode.DeepEquals(Comparable(builtBlock), Comparable(designerBlock)).Should().BeTrue(
				because: $"the builder writes what the designer stores; designer {designerBlock.ToJsonString()}, built {builtBlock.ToJsonString()}");
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-09: a run of Start -> Call Creatio.ai (the fixture Sub-agent UsrClioE2eSubAgentRecords, the issue text mapped) with a conditional flow on ExecutedSuccessfully and a default flow completes the instance on one of the two branches: ExecutionStatus holds one of the eight status codes, and a FailedToExecute run carries its ErrorMessage. Whether the stand's AI service answers is not knowable beforehand, so both branches pass; an instance still waiting past the timeout (the call completes asynchronously and an async failure can leave the element waiting) is Ignored. Ignored without McpE2E:AllowDestructiveMcpTests or without an AI service URL (GenAIServiceUrl or its fallback AccountEnrichmentServiceUrl).")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process completes a Call Creatio.ai element on its success or failure branch")]
	public async Task RunProcess_Should_CompleteOnTheSuccessOrTheFailureBranch() {
		// Arrange
		IgnoreUnlessDestructiveTestsAreAllowed("the Call Creatio.ai run case");
		await using ProcessDesignerArrangeContext context = await StartAsync();
		await IgnoreUnlessAnAiServiceIsConfiguredAsync(context);
		List<string> created = [];
		try {
			string processName = NewProcessName("Run");
			await ArrangeProcessAsync(context, created, processName, Descriptor(processName, """
				[ { "name": "IssueText", "type": "Text", "direction": "In", "value": "The printer does not print." },
				  { "name": "RunStatus", "type": "Text", "direction": "Out" },
				  { "name": "RunError", "type": "Text", "direction": "Out" } ]
				""",
				[StartJson, AiElementJson("Ai1", $$"""{ "agent": "{{WorkflowsAgent}}" }"""), EndJson("EndOk"), EndJson("EndFailed")],
				"""
				[ { "source": "StartEvent1", "target": "Ai1" },
				  { "source": "Ai1", "target": "EndOk", "kind": "conditional", "results": ["ExecutedSuccessfully"] },
				  { "source": "Ai1", "target": "EndFailed", "kind": "default" } ]
				""",
				$$"""
				[ { "elementName": "Ai1", "elementParameter": "{{TextInput}}", "processParameter": "IssueText" },
				  { "targetProcessParameter": "RunStatus", "sourceElement": "Ai1", "sourceElementParameter": "ExecutionStatus" },
				  { "targetProcessParameter": "RunError", "sourceElement": "Ai1", "sourceElementParameter": "ErrorMessage" } ]
				"""), "the process that calls the Sub-agent");

			// Act
			RunProcessEnvelope run = await RunAsync(context, processName, ["RunStatus", "RunError"]);

			// Assert
			if (run.Status is "running" or "still-running") {
				// The instance still waits on the async call: deleting its schema would leave it orphaned, so the process
				// is kept for the developer to inspect or cancel, and the message names it.
				created.Remove(processName);
				Assert.Ignore($"The Call Creatio.ai instance of '{processName}' (process kept) was still waiting after the run-process wait "
					+ $"(status {run.Status}): the call completes asynchronously, and an async failure can leave the element "
					+ "waiting. Check the stand's AI service and its EnableStandaloneApi / CanRunCreatioAIApi setup.");
			}
			run.Status.Should().Be("completed",
				because: "the success branch and the default branch both reach an end event (run error: {0})", run.Error);
			string status = Convert.ToString(run.ResultParameterValues?.GetValueOrDefault("RunStatus")) ?? string.Empty;
			status.Should().BeOneOf(StatusCodes, because: "ExecutionStatus holds the status code as text");
			if (status == "FailedToExecute") {
				Convert.ToString(run.ResultParameterValues?.GetValueOrDefault("RunError")).Should().NotBeNullOrWhiteSpace(
					because: "a failed call reports why in ErrorMessage");
			}
		} finally {
			await TimerStartE2ESupport.DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	#region Methods: Descriptors

	// The process parameter the Sub-agent's text input is mapped from.
	private const string IssueParameterJson = """
		[ { "name": "IssueText", "type": "Text", "direction": "In" } ]
		""";

	private const string StartJson = """{ "name": "StartEvent1", "type": "startEvent" }""";

	// A Read data element reading a collection of contacts: its ResultCompositeObjectList is the full collection a
	// Sub-agent's CompositeObjectList input takes.
	private const string ReadContactsJson = """
		{ "name": "ReadData1", "type": "readData", "caption": "Read contacts",
		  "readData": { "source": "Contact", "mode": "collection", "columns": ["Name"], "numberOfRecords": 3 } }
		""";

	// A Process file element handing one contact's attachments to the following elements (no saveTo infers
	// useInProcess); its ObjectFiles output is a file collection.
	private const string FileElementJson = """
		{ "name": "OF1", "type": "fileProcessing", "caption": "Process contact files",
		  "fileProcessing": { "attachments": { "object": "Contact", "recordId": { "processParameter": "ContactRef" } } } }
		""";

	// A Formula element reading the Call Creatio.ai element's answer: the element AC1 puts after the status branch.
	private const string AnswerFormulaJson = """
		{ "name": "Formula1", "type": "formulaTask", "caption": "Keep the answer",
		  "formula": { "body": "[#Ai1.ResponseText#]", "resultProcessParameter": "Answer" } }
		""";

	private static string EndJson(string name) => $$"""{ "name": "{{name}}", "type": "endEvent" }""";

	/// <summary>A Call Creatio.ai element with the given <c>creatioAi</c> block.</summary>
	private static string AiElementJson(string name, string blockJson) =>
		new JsonObject {
			["name"] = name,
			["type"] = "callCreatioAi",
			["caption"] = name,
			["creatioAi"] = JsonNode.Parse(blockJson)
		}.ToJsonString();

	/// <summary>A process with the given elements, flows and descriptor-level mappings.</summary>
	private static string Descriptor(string processName, string parametersJson, string[] elementsJson, string flowsJson,
			string mappingsJson) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Call Creatio.ai E2E",
		  "packageName": "Custom",
		  "parameters": {{parametersJson}},
		  "elements": [ {{string.Join(",\n", elementsJson)}} ],
		  "flows": {{flowsJson}},
		  "mappings": {{mappingsJson}}
		}
		""";

	/// <summary>Start -> the element Ai1 -> End, with the given descriptor-level mappings.</summary>
	private static string LinearDescriptor(string processName, string parametersJson, string elementJson,
			string mappingsJson) =>
		Descriptor(processName, parametersJson, [StartJson, elementJson, EndJson("EndEvent1")],
			"""[ { "source": "StartEvent1", "target": "Ai1" }, { "source": "Ai1", "target": "EndEvent1" } ]""",
			mappingsJson);

	/// <summary>A setElement selecting <paramref name="agent"/> on <paramref name="elementName"/>.</summary>
	private static string SetAgent(string elementName, string agent) =>
		$$"""[ { "op": "setElement", "elementName": "{{elementName}}", "elementUpdate": { "creatioAi": { "agent": "{{agent}}" } } } ]""";

	private static Dictionary<string, object?> GraphNode(string name, string type) =>
		new() { ["name"] = name, ["type"] = type };

	private static Dictionary<string, object?> GraphEdge(string source, string target) =>
		new() { ["source"] = source, ["target"] = target, ["flow-kind"] = "sequence" };

	/// <summary>
	/// What two elements calling the same Sub-agent share: the Sub-agent as described and the parameters it declares.
	/// Left out: which inputs are bound (a mapping of the process, not of the Sub-agent), the drift, the foreign
	/// parameters and the files slots, which belong to the element.
	/// </summary>
	private static JsonObject Comparable(JsonObject block) {
		JsonObject copy = new();
		foreach (string member in new[] { "agent", "agentUId", "agentCaption", "agentType", "agentMode", "agentStatus",
				"outputs", "results" }) {
			copy[member] = block[member]?.DeepClone();
		}
		copy["inputs"] = new JsonArray([.. (block["inputs"] as JsonArray ?? []).OfType<JsonObject>()
			.Select(input => (JsonNode?)new JsonObject {
				["name"] = Text(input, "name"),
				["type"] = Text(input, "type")
			})
			.OrderBy(input => Text(input!.AsObject(), "name"), StringComparer.Ordinal)]);
		return copy;
	}

	#endregion

	#region Methods: Arrange and cleanup

	/// <summary>
	/// Opens a session and ensures the fixture Sub-agents, or ignores the test when the stand is missing, unreachable,
	/// behind the cut, or lacks the CrtCopilot package that ships the user task.
	/// </summary>
	private static async Task<ProcessDesignerArrangeContext> StartAsync() {
		ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion, TimeSpan.FromMinutes(8));
		try {
			if (!await SchemaExistsAsync(context, TaskName, managerName: null)) {
				Assert.Ignore($"{TaskName} not found on '{context.EnvironmentName}': install CrtCopilot to run the {Subject} cases.");
			}
			await CallCreatioAiSubAgentFixtures.EnsureAsync(context);
		} catch {
			// The caller's 'await using' never receives this context, so the session it started is disposed here.
			await context.DisposeAsync();
			throw;
		}
		return context;
	}

	/// <summary>Whether a <c>SysSchema</c> row of the given name (and manager, when given) exists.</summary>
	private static async Task<bool> SchemaExistsAsync(ProcessDesignerArrangeContext context, string name,
			string? managerName) {
		List<SelectQueryHelper.SelectQueryFilterDefinition> filters = [
			new SelectQueryHelper.SelectQueryFilterDefinition("Name", name, SelectQueryHelper.TextDataValueType)
		];
		if (managerName is not null) {
			filters.Add(new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", managerName,
				SelectQueryHelper.TextDataValueType));
		}
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysSchema",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")], filters, rowCount: 1),
			$"the {name} schema row");
		return rows.GetArrayLength() > 0;
	}

	/// <summary>
	/// Ignores the test when the stand names no AI service: the platform reads GenAIServiceUrl, falls back to
	/// AccountEnrichmentServiceUrl, and otherwise fails the call before any status is set.
	/// </summary>
	private static async Task IgnoreUnlessAnAiServiceIsConfiguredAsync(ProcessDesignerArrangeContext context) {
		foreach (string code in new[] { "GenAIServiceUrl", "AccountEnrichmentServiceUrl" }) {
			CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context,
				SysSettingGetTool.GetSysSettingToolName,
				new Dictionary<string, object?> { ["environment-name"] = context.EnvironmentName, ["code"] = code });
			SysSettingGetResult setting = EntitySchemaStructuredResultParser.Extract<SysSettingGetResult>(result);
			if (setting.Success && !string.IsNullOrWhiteSpace(setting.Value)) {
				return;
			}
		}
		Assert.Ignore($"No AI service URL on '{context.EnvironmentName}' (GenAIServiceUrl and AccountEnrichmentServiceUrl "
			+ "are empty), so a Call Creatio.ai run cannot reach a model.");
	}

	/// <summary>A process code unique to this run, in the <c>UsrClioBpCrtAi&lt;Case&gt;E2e</c> family.</summary>
	private static string NewProcessName(string caseName) => $"UsrClioBpCrtAi{caseName}E2e{Guid.NewGuid():N}";

	/// <summary>
	/// Builds a process, recording its name for cleanup BEFORE the call: a build the server saved but whose answer
	/// never arrived must still be removed. Ignores the test when clio refused the call because the stand's
	/// CrtProcessBuilder is behind.
	/// </summary>
	private static async Task<CallToolResult> CreateAsync(ProcessDesignerArrangeContext context,
			List<string> created, string processName, string descriptor) {
		created.Add(processName);
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context, CreateToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = descriptor
			});
		IgnoreWhenProcessBuilderIsBehind(ToolText(result), MinimumPackageVersion);
		return result;
	}

	/// <summary>Builds a process for an ARRANGE step and fails the test on the spot unless it was created.</summary>
	private static async Task ArrangeProcessAsync(ProcessDesignerArrangeContext context, List<string> created,
			string processName, string descriptor, string what) {
		CallToolResult result = await CreateAsync(context, created, processName, descriptor);
		ShouldHaveBuilt(result, $"{what} is an arrange step, so every assertion below is about the wrong failure "
			+ "if it was not built");
	}

	private static async Task<CallToolResult> ModifyAsync(ProcessDesignerArrangeContext context, string processName,
			string operations) {
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context, ModifyToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["operations"] = operations
			});
		IgnoreWhenProcessBuilderIsBehind(ToolText(result), MinimumPackageVersion);
		return result;
	}

	/// <summary>Reads a process back in full and returns its graph.</summary>
	private static async Task<JsonObject> DescribeGraphAsync(ProcessDesignerArrangeContext context,
			string processName) =>
		DescribedProcessGraph.Read(await ProcessDesignerE2EArrange.DescribeAsync(context, processName));

	/// <summary>
	/// Whether the site defines the <c>CanDevelopAISkills</c> system operation (a <c>SysAdminOperation</c> row): no
	/// package ships it, so on most stands nobody can select an In-development Sub-agent.
	/// </summary>
	private static async Task<bool> SiteHasTheDevelopOperationAsync(ProcessDesignerArrangeContext context) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysAdminOperation",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")], [
				new SelectQueryHelper.SelectQueryFilterDefinition("Code", "CanDevelopAISkills",
					SelectQueryHelper.TextDataValueType)
			]), "the CanDevelopAISkills system operation");
		return rows.GetArrayLength() > 0;
	}

	/// <summary>Asserts a refused build created nothing: describing the process name finds no process.</summary>
	private static async Task ShouldNotExistAsync(ProcessDesignerArrangeContext context, string processName) {
		CallToolResult described = await ProcessDesignerE2EArrange.DescribeAsync(context, processName);
		JsonSerializer.Serialize(described).Should().Contain("was not found",
			because: "a refused build creates nothing, so describing it finds no process");
	}

	private static void IgnoreUnlessDestructiveTestsAreAllowed(string what) {
		if (!TestConfiguration.Load().AllowDestructiveMcpTests) {
			Assert.Ignore($"Set McpE2E:AllowDestructiveMcpTests=true to run {what}.");
		}
	}

	/// <summary>Ignores the test, with the build instructions, when the stand does not carry the designer fixture.</summary>
	private static async Task IgnoreUnlessDesignerFixtureExistsAsync(ProcessDesignerArrangeContext context) {
		if (!await SchemaExistsAsync(context, DesignerFixtureName, "ProcessSchemaManager")) {
			Assert.Ignore($"Designer fixture {DesignerFixtureName} not found on '{context.EnvironmentName}'. Build it in "
				+ $"the classic designer: one Sub-agent (Call Creatio.ai) element selecting {WorkflowsAgent}, a "
				+ "conditional flow on the Success status and a default flow - and save.");
		}
	}

	/// <summary>
	/// Runs the process and waits for it. <paramref name="resultParameters"/> must be parameters the process declares:
	/// run-process refuses an unknown one before starting anything.
	/// </summary>
	private static async Task<RunProcessEnvelope> RunAsync(ProcessDesignerArrangeContext context, string processName,
			string[] resultParameters) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["wait-timeout"] = 60
		};
		if (resultParameters.Length > 0) {
			args["result-parameters"] = resultParameters;
		}
		CallToolResult result = await context.Session.CallToolAsync(ClioRunTool.ToolName,
			new Dictionary<string, object?> { ["command"] = RunProcessTool.ToolName, ["args"] = args },
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<RunProcessEnvelope>(result);
	}

	#endregion

	#region Methods: Graph reading

	/// <summary>The described <c>creatioAi</c> block of an element; absent fails the test.</summary>
	private static JsonObject AiBlock(JsonObject element) {
		element["creatioAi"].Should().BeOfType<JsonObject>(
			because: "a Call Creatio.ai element must be described with its creatioAi block; what was read: {0}",
			element.ToJsonString());
		return element["creatioAi"]!.AsObject();
	}

	private static JsonObject Element(JsonObject graph, string name) =>
		(graph["elements"] as JsonArray ?? []).OfType<JsonObject>()
			.Should().ContainSingle(element => Text(element, "name") == name,
				because: $"the process carries one element named {name}").Which;

	private static JsonObject Flow(JsonObject graph, string source, string target) =>
		(graph["flows"] as JsonArray ?? []).OfType<JsonObject>()
			.Should().ContainSingle(flow => Text(flow, "source") == source && Text(flow, "target") == target,
				because: $"the process carries one flow {source} -> {target}").Which;

	private static JsonObject Input(JsonObject block, string name) =>
		(block["inputs"] as JsonArray ?? []).OfType<JsonObject>()
			.Should().ContainSingle(input => Text(input, "name") == name,
				because: $"the Sub-agent declares the input {name}; the inputs read: {TimerStartE2ESupport.Json(block["inputs"])}").Which;

	/// <summary>The stored UId of an element's parameter, as describe reports it, without braces.</summary>
	private static string ParameterUId(JsonObject element, string name) {
		JsonObject parameter = (element["parameters"] as JsonArray ?? []).OfType<JsonObject>()
			.Should().ContainSingle(candidate => Text(candidate, "name") == name,
				because: $"the element declares the parameter {name}").Which;
		string uId = (Text(parameter, "uid") ?? string.Empty).Trim('{', '}');
		uId.Should().NotBeNullOrWhiteSpace(because: $"describe reports the UId of the parameter {name}");
		return uId;
	}

	private static List<JsonObject> FileSlots(JsonObject block) {
		block["files"].Should().BeOfType<JsonArray>(
			because: "an element with files entries is described with its files slots; what was read: {0}",
			block.ToJsonString());
		return [.. block["files"]!.AsArray().OfType<JsonObject>()];
	}

	/// <summary>The string items of an array member; an absent member reads as empty.</summary>
	private static List<string> Strings(JsonObject owner, string key) =>
		[.. (owner[key] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty)];


	#endregion

}
