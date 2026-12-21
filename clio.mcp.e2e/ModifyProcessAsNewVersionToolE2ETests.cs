using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for <c>modify-business-process-as-new-version</c>. NOT in CI — run manually. The
/// advertised-tool test is hermetic; the functional tests build a uniquely named process and then save
/// versions of it, gated on a reachable environment carrying CrtProcessBuilder 1.6.6.284 or newer and a
/// writable <c>Custom</c> package.
/// </summary>
/// <remarks>
/// Every process these tests create is PERMANENT on the target environment, and so is every version: the
/// platform has no delete for a version, and removing the root cancels every <c>SysProcessLog</c> row of the
/// schema. That is why the names are Guid-suffixed and why this fixture belongs on a disposable sandbox
/// rather than on a stand anyone else uses.
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature(ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class ModifyProcessAsNewVersionToolE2ETests {

	private const string ToolName = ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName;
	private const string CreateToolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;
	private const string DescribeToolName = DescribeProcessTool.ToolName;

	[Test]
	[Description("Starts the real clio MCP server and verifies modify-business-process-as-new-version is discoverable via the get-tool-contract compact index (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version is discoverable on the lazy surface of the clio MCP server")]
	public async Task ModifyProcessAsNewVersion_Should_Be_Advertised_By_Mcp_Server() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable on the lazy surface (get-tool-contract "
				+ "compact index) even though it is not resident in tools/list");
	}

	[Test]
	[Description("Over the real MCP path, with no Creatio needed, operations sent as a JSON ARRAY bind AND pass the tool's operations reader, while an object in the same place reaches that reader and is refused by it (ENG-100153). The environment is well-formed but unregistered, so the target guard passes and the call stops only after the reader.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version reads an operations array over the real server")]
	public async Task ModifyProcessAsNewVersion_Should_ReadAnOperationsArray_AndRefuseAnObject() {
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
	[Description("Over the real MCP path, builds a process and then saves an EDITED copy of it as a new version, then reads the family back through describe-business-process to confirm the new member exists, is inactive, and carries the edit.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version creates an inactive version carrying the edit")]
	public async Task ModifyProcessAsNewVersion_Should_CreateAnInactiveVersion_CarryingTheEdit() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpVersionE2e{Guid.NewGuid():N}";
		await CallToolExpectingSuccessAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["package-name"] = "Custom",
			["operations"] = BuildAddParameterOperations()
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("\\u0022exit-code\\u0022:0",
			because: "the transport reports isError:null for a tool that ran and failed, so the exit-code is "
				+ "what actually says the version was saved");
		callResultJson.Should().Contain("Version 1",
			because: "the platform allocates the number and the tool reports the one it got back — the first "
				+ "version in a package is 1, because the root's own stamp is not part of the count");
		callResultJson.Should().Contain($"{processName}Custom1",
			because: "the name is composed SERVER-side as root + package + number, so this is what proves clio "
				+ "reported the platform's name rather than one it guessed");
		callResultJson.Should().Contain("still the actual one",
			because: "the caller must be told on EVERY success that what the environment runs did not change — "
				+ "an agent that assumes otherwise stops one step early");
		callResultJson.Should().Contain(CommandExecutionResult.CompileNotRequiredNote,
			because: "a saved version stays interpreted and needs no compile (ENG-95706)");
		JsonObject digest = DescribedProcessGraph.ReadWriteDigest(callResult);
		digest["summary"]!["name"]!.GetValue<string>().Should().Be($"{processName}Custom1",
			because: "the digest summarizes the NEW version, not its source (ENG-103023)");
		digest["summary"]!["isActiveVersion"]!.GetValue<bool>().Should().BeFalse(
			because: "the digest states that the version just saved is not the one that runs (review #9)");
		digest["changesAgainst"]!.GetValue<string>().Should().Contain(processName,
			because: "the change list is relative to the source version, and says so");
		digest["changes"]!["parametersAdded"]!.ToJsonString().Should().Contain("RecordId",
			because: "the operation added RecordId to the clone, so the change list against the source names it");
		digest["changes"]!["elementsChanged"].Should().BeNull(
			because: "task1 maps a process parameter, so its stored value carries that parameter's UId as a "
				+ "[#...[Parameter:{uid}]#] macro; the clone keeps the source's identities, so an edit that touched no "
				+ "element must not report it as changed (review #8)");

		// Reading the family back is the only proof the version really exists and really carries the edit: a
		// server that answered success while saving nothing would satisfy every assertion above.
		//
		// Parsed rather than substring-matched: the graph is a JSON string nested inside the envelope, so
		// System.Text.Json escapes each of its quotes — which is why the exit-code assertion above searches for
		// \\u0022 — and a Contain("\\"isActiveVersion\\": false") looks for a sequence that cannot occur.
		CallToolResult describeResult = await CallToolAsync(context, DescribeToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["mode"] = "full",
				["process-name"] = $"{processName}Custom1"
			});
		JsonSerializer.Serialize(describeResult).Should().Contain("RecordId",
			because: "the operation was applied to the CLONE, so the parameter must be present on the version");
		JsonObject describedVersion = DescribedProcessGraph.Read(describeResult);
		describedVersion["isActiveVersion"]!.GetValue<bool>().Should().BeFalse(
			because: "creating a version must never change what the environment executes");
		describedVersion["version"]!.GetValue<int>().Should().Be(1,
			because: "the family the environment reports must agree with the number the tool reported, which "
				+ "is what separates a saved version from a response that merely claimed one");
	}

	[Test]
	[Description("APD-21134: over the real MCP path, an edit whose condition names something the formula engine does not know is refused by the platform's gate, and the refusal says what to write instead.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version explains a formula name the engine does not know")]
	public async Task ModifyProcessAsNewVersion_Should_ExplainAnUnknownFormulaName() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpVersionFormulaE2e{Guid.NewGuid():N}";
		await CallToolExpectingSuccessAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaBranchDescriptor(processName)
		});
		try {
			// Act
			CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["package-name"] = "Custom",
				["operations"] = """
					[ { "op": "setFlowCondition", "source": "task1", "target": "EndEvent1", "condition": "NoSuchThing == 1" } ]
					"""
			});

			// Assert
			string callResultJson = JsonSerializer.Serialize(callResult);
			callResultJson.Should().Contain("Formula value error",
				because: "the refusal is the platform's formula validation, not a client-side guess");
			callResultJson.Should().Contain("write [#NoSuchThing#]",
				because: "clio adds the remedy after the platform's verdict on this tool too");
			callResultJson.Should().Contain(Clio.Command.ProcessModel.ProcessFormulaRefusal.UsableNamesSentence,
				because: "the refusal lists the names a formula can use");
		} finally {
			await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, an OMITTED operations array is accepted and produces a plain snapshot of the source as a new version — the gesture an agent uses to take a restore point before editing in place.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version snapshots the source when no operations are given")]
	public async Task ModifyProcessAsNewVersion_Should_SnapshotTheSource_WhenNoOperationsGiven() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSnapshotE2e{Guid.NewGuid():N}";
		await CallToolExpectingSuccessAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["package-name"] = "Custom"
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain("\\u0022exit-code\\u0022:0",
			because: "an edit-free version is a legal request, not a validation error");
		JsonSerializer.Serialize(callResult).Should().Contain("0 operation(s) applied",
			because: "the snapshot applied nothing, and the count has to say so rather than be omitted");
	}

	[Test]
	[Description("Over the real MCP path, supplying neither process-name nor process-uid is refused by the tool itself, naming both options, without reaching the environment.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version refuses a request with no source identity")]
	public async Task ModifyProcessAsNewVersion_Should_Refuse_WhenNoSourceIdentityGiven() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = "any-environment",
			["operations"] = "[]"
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain("process-name",
			because: "the refusal must name WHICH rule was broken; a bare failure sends the agent guessing");
	}

	#region Methods: Private

	[Test]
	[Description("Over the real MCP path, a setElement carrying email.template in the operations array lands on the NEW VERSION (ENG-95986): the version's sendEmail element describes as messageSource 'template' with the template id and display name and no body. This route runs no read-back guard, so this describe is the only evidence clio can produce that the template member is not silently discarded on the way to a version. The test writes the template itself and removes it afterwards, so it needs no stock template.")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version carries a template-mode sendEmail into the new version")]
	public async Task ModifyProcessAsNewVersion_Should_CarryATemplateModeEmailIntoTheNewVersion() {
		// Arrange - a custom-message sendEmail element on the source process, and a template without a macro-source
		// object, so no templateEntity is needed
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpVersionEmailTplE2e{Guid.NewGuid():N}";
		await CallToolExpectingSuccessAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSendEmailDescriptor(processName)
		});
		E2EEmailTemplate template = await EmailTemplateE2EArrange.CreateAsync(context.Session,
			context.EnvironmentName!, objectSchemaName: null, context.CancellationTokenSource.Token);
		try {
			// Act - switch the element to the template ON THE VERSION
			CallToolResult callResult = await CallToolExpectingSuccessAsync(context, ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["package-name"] = "Custom",
				["operations"] = $$"""
					[ { "op": "setElement", "elementName": "SendEmail1",
					    "elementUpdate": { "email": { "template": "{{template.Name}}" } } } ]
					"""
			});

			// Assert
			JsonSerializer.Serialize(callResult).Should().Contain($"{processName}Custom1",
				because: "the version must have been saved under the platform-composed name before its content can be checked");
			CallToolResult describeResult = await CallToolAsync(context, DescribeToolName,
				new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = $"{processName}Custom1"
				});
			JsonObject describedVersion = DescribedProcessGraph.Read(describeResult);
			JsonObject sendEmail = describedVersion["elements"]!.AsArray()
				.Select(element => element!.AsObject())
				.Single(element => element["name"]!.GetValue<string>() == "SendEmail1");
			JsonObject email = sendEmail["email"]!.AsObject();
			email["messageSource"]!.GetValue<string>().Should().Be("template",
				because: "the template member must reach the version's element - this route has no read-back warning to catch a drop");
			email["template"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace(
				because: "the resolved template id is stored on the version's EmailTemplateId");
			email["templateDisplay"]!.GetValue<string>().Should().Be(template.Name,
				because: "the template NAME is stored as the lookup's display value");
			(email["hasBody"]?.GetValue<bool>() ?? false).Should().BeFalse(
				because: "the custom body is cleared on the switch and a template element reports no body");
			describedVersion["isActiveVersion"]!.GetValue<bool>().Should().BeFalse(
				because: "creating a version must never change what the environment executes");
		} finally {
			await EmailTemplateE2EArrange.DeleteAsync(context.Session, context.EnvironmentName!, template);
		}
	}

	[Test]
	[Description("Over the real MCP path, a new version of a process with a Modify data element whose column values the edit does not touch reports no element as changed: the server re-stamps every stored value with the new version's UId (ModifiedInSchemaUId), and that stamp is not a change (APD-21215).")]
	[AllureTag(ToolName)]
	[AllureName("modify-business-process-as-new-version does not report a re-stamped Modify data element as changed")]
	public async Task ModifyProcessAsNewVersion_Should_NotReportAnUntouchedChangeDataElement_AsChanged() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpVersionStampE2e{Guid.NewGuid():N}";
		await CallToolExpectingSuccessAsync(context, CreateToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildChangeDataDescriptor(processName)
		});

		// Act
		CallToolResult callResult = await CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["package-name"] = "Custom",
			["operations"] = BuildAddParameterOperations()
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain("\\u0022exit-code\\u0022:0",
			because: "the version has to be saved for its change list to mean anything");
		JsonObject digest = DescribedProcessGraph.ReadWriteDigest(callResult);
		digest["changes"]!["parametersAdded"]!.ToJsonString().Should().Contain("RecordId",
			because: "the edit added RecordId, so the change list is not empty and is read from the real write");
		digest["changes"]!["elementsChanged"].Should().BeNull(
			because: "the edit touched no element; SetTitle's column values differ from the source only in the "
				+ "ModifiedInSchemaUId stamp, which names the schema that wrote them, not what the element does");
	}

	private static string BuildChangeDataDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Version Stamp E2E",
		  "packageName": "Custom",
		  "parameters": [ { "name": "ContactIdParameter", "type": "Guid", "direction": "In", "caption": "Contact Id" } ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "SetTitle", "type": "changeData",
		      "changeData": { "source": "Contact", "values": [ { "column": "JobTitle", "value": "TBD" } ] },
		      "filter": { "object": "Contact", "conditions": [
		        { "column": "Id", "comparison": "equal", "processParameter": "ContactIdParameter" } ] } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "SetTitle" },
		    { "source": "SetTitle", "target": "EndEvent1" }
		  ]
		}
		""";

	// A source process with a custom-message sendEmail element, so the version edit has a mode to switch FROM.
	private static string BuildSendEmailDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Version Email Template E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "SendEmail1", "type": "sendEmail",
		      "email": { "mode": "manual", "subject": "Version template probe", "body": "<p>ClioVersionTemplateProbe</p>",
		        "to": [ { "value": "probe@example.com" } ] } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "SendEmail1" },
		    { "source": "SendEmail1", "target": "EndEvent1" }
		  ]
		}
		""";

	private static string BuildDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Version E2E",
		  "packageName": "Custom",
		  "parameters": [ { "name": "MyText", "type": "Text", "direction": "In" } ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "mappings": [
		    { "elementName": "task1", "elementParameter": "Recommendation", "processParameter": "MyText" }
		  ]
		}
		""";

	// The flow out of a script task carries a formula condition. Out of a user task (BuildDescriptor's performTask)
	// the branch is decided by the task's result, so clio refuses a condition there before the platform sees it.
	private static string BuildFormulaBranchDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Version Formula E2E",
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

	// An addParameter edit rather than a structural one: it survives the layout pass unchanged and shows up in
	// describe under a name this test can look for, so a server that saved an UNEDITED clone is still caught.
	private static string BuildAddParameterOperations() =>
		"""
		[
		  { "op": "addParameter", "parameter": { "name": "RecordId", "type": "Guid", "direction": "In", "caption": "Record Id" } }
		]
		""";

	// The MCP transport reports isError:null for a tool that ran and FAILED - the failure lives in the
	// payload's exit-code. An arrange step checked only for a transport error therefore "succeeds" against
	// a stand where nothing was created, and the act step then fails pointing at the wrong cause.
	private static async Task<CallToolResult> CallToolExpectingSuccessAsync(ArrangeContext context,
		string toolName, Dictionary<string, object?> args) {
		CallToolResult result = await CallToolAsync(context, toolName, args);
		JsonSerializer.Serialize(result).Should().Contain("\\u0022exit-code\\u0022:0",
			because: $"{toolName} had to succeed for the rest of this test to mean anything");
		return result;
	}

	private static async Task<CallToolResult> CallToolAsync(ArrangeContext context, string toolName,
		Dictionary<string, object?> args) {
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		toolNames.Should().Contain(toolName,
			because: $"the {toolName} tool must be discoverable via the get-tool-contract compact index before "
				+ "the end-to-end call");
		return await context.Session.CallToolAsync(
			toolName, new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
	}

	private static async Task<ArrangeContext> ArrangeAsync(bool requireReachableEnvironment) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (requireReachableEnvironment) {
			if (string.IsNullOrWhiteSpace(environmentName)) {
				Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName (carrying CrtProcessBuilder 1.6.6.284 or "
					+ "newer) to run modify-business-process-as-new-version MCP E2E.");
			}
			if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
				Assert.Ignore("modify-business-process-as-new-version MCP E2E requires a reachable configured "
					+ $"sandbox environment. '{environmentName}' was not reachable.");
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

	#endregion
}
