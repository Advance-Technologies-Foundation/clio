using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the server-side refusal of undeclared request keys (ENG-95244): CrtProcessBuilder refuses a
/// build, modify or save-as-new-version request carrying a key its contract does not declare, naming the path and the
/// key that was meant, and saves nothing. NOT in CI - the process-designer fixtures need CrtProcessBuilder on a stand.
/// </summary>
/// <remarks>
/// <para>The refusal lives in the PACKAGE, not in clio: clio forwards the payload and relays the server's message. So
/// these tests need CrtProcessBuilder 1.6.6.136 or later on the stand - an older package drops such a key in silence
/// exactly as before - and they are ignored, with the reason, when it is behind.</para>
/// <para>They are also the only check that a HOST really keeps undeclared keys: the package can prove its own reader
/// works, but not that the platform binds the request with a serializer that fills the extension data. Run them on
/// both a .NET Framework and a .NET Core stand before a release.</para>
/// <para>The describe-echo case feeds a described Read data block back unchanged through setElement: it must SAVE,
/// its read-only fields (sourceSchemaUId, outputs ...) ignored by the SERVER and named in its warning, none refused or
/// listed as a typo - describe -> modify keeps working (decision Q4 of the package spec). It echoes the BLOCK, not the
/// whole element: clio's own pre-send check (<c>ProcessBlockKeyCheck</c>, ENG-103085) refuses element-level describe
/// fields in an elementUpdate before anything is sent, so a whole-element echo never reaches the server.</para>
/// <para>The two create cases (a flow's <c>lable</c>, a parameter carrying a decoded binding in <c>sourceElement</c>)
/// are refused by clio's own pre-send check, which walks the whole create descriptor - top level, flows, parameters,
/// mappings, usings - since create-business-process gained resolve-only: nothing reaches the server, and the
/// refusal names the path and the key that was meant, as the server's did. The modify cases still assert the
/// server's refusal.</para>
/// <para><c>lable</c> on a flow and on a <c>setFlow</c> operation are the misspellings the ENG-95244 stand probe
/// measured (the operation used to answer "1 operation(s) applied" and change nothing); <c>tpye</c> is the parameter
/// case of the package's own unit tests. Every process a test builds is deleted in <c>finally</c>; a test whose
/// refusal held built none.</para>
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature("process-request-unknown-keys")]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class ProcessRequestUnknownKeyE2ETests {

	private const string CreateToolName = "create-business-process";
	private const string ModifyToolName = "modify-business-process";
	private const string AsNewVersionToolName = "modify-business-process-as-new-version";
	private const string DescribeToolName = "describe-business-process";
	private const string MinimumPackageVersion = "1.6.6.136";
	private const string Subject = "unknown request keys";
	private const string Refused = "The request was refused and nothing was saved";
	private const string NothingSent = "Nothing was sent";

	[Test]
	[Description("Over the real MCP path, a create descriptor carrying flows[0].lable is refused by clio before sending, with the path and 'label', and no process is created: describe cannot find it afterwards.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process is refused for an undeclared descriptor key and creates nothing")]
	public async Task CreateBusinessProcess_Should_BeRefused_WhenADescriptorCarriesAnUndeclaredKey() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownKeyE2e{Guid.NewGuid():N}";

		try {
			// Act
			CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(
				await ProcessDesignerE2EArrange.CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["descriptor"] = TwoElementDescriptor(processName, "lable")
				}));

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(1, because: "clio refuses a request with an undeclared key before sending");
			output.Should().Contain(NothingSent, because: "the caller must learn that nothing happened");
			output.Should().Contain("'flows[0].lable' is not a key of the 'flows' block - did you mean 'label'?",
				because: "the refusal names the path and the key that was meant");
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "a refused build creates no process at all");
		} finally {
			await DeleteIfBuiltAsync(context, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, a create descriptor whose process parameter carries a decoded binding (sourceElement + sourceElementParameter, what describe reports) is refused by clio before sending, with the pointer to a mapping on targetProcessParameter - a field a write takes elsewhere is refused when it carries a value, not saved without it - and no process is created.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process is refused for a parameter binding sent where a write does not take it")]
	public async Task CreateBusinessProcess_Should_BeRefusedWithAPointer_WhenAParameterCarriesABinding() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownKeyBindE2e{Guid.NewGuid():N}";

		try {
			// Act
			CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(
				await ProcessDesignerE2EArrange.CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["descriptor"] = BoundParameterDescriptor(processName)
				}));

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(1, because: "the binding would be dropped from the saved parameter");
			output.Should().Contain(NothingSent, because: "the caller must learn that nothing happened");
			output.Should().Contain("targetProcessParameter",
				because: "the refusal says the binding is written as a mapping on the parameter");
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "a refused build creates no process at all");
		} finally {
			await DeleteIfBuiltAsync(context, processName);
		}
	}

	[Test]
	[Description("The CONTROL for the tests above: the same descriptor with the correctly spelled 'label' builds, so the refusal is about the key and not about the descriptor.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process builds a descriptor whose keys are all declared")]
	public async Task CreateBusinessProcess_Should_Build_WhenEveryKeyIsDeclared() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownKeyOkE2e{Guid.NewGuid():N}";

		try {
			// Act
			CommandExecutionEnvelope execution = await CreateAsync(context, processName, "label");

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(0, because: "a descriptor of declared keys is an ordinary build");
			output.Should().Contain("created (UId:", because: "the build reports the schema it created");
			output.Should().NotContain(Refused, because: "a declared key must never be refused");
		} finally {
			await DeleteIfBuiltAsync(context, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, a setFlow operation carrying 'lable' - measured to answer '1 operation(s) applied' and change nothing - is refused naming operations[0].lable, and the WHOLE request is refused: the valid addParameter sent beside it does not land either, and the flow keeps its label.")]
	[AllureTag(ModifyToolName)]
	[AllureName("modify-business-process is refused for an undeclared operation key and changes nothing")]
	public async Task ModifyBusinessProcess_Should_BeRefused_WhenAnOperationCarriesAnUndeclaredKey() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownKeyModE2e{Guid.NewGuid():N}";
		(await CreateAsync(context, processName, "label")).ExitCode.Should().Be(0,
			because: "the process to modify must exist");

		try {
			// Act
			CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(
				await ProcessDesignerE2EArrange.CallToolAsync(context, ModifyToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName,
					["operations"] = """[{"op":"setFlow","source":"Start1","target":"End1","kind":"sequence","lable":"Renamed"},{"op":"addParameter","parameter":{"name":"Amount","type":"Integer"}}]"""
				}));

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(1, because: "the server refuses an operation with an undeclared key");
			output.Should().Contain(Refused, because: "the caller must learn that nothing happened");
			output.Should().Contain("operations[0].lable - did you mean 'label'?",
				because: "the refusal names the operation key and the key that was meant");
			JsonObject graph = DescribedProcessGraph.Read(await DescribeAsync(context, processName));
			graph["flows"]![0]!["label"]!.GetValue<string>().Should().Be("Go",
				because: "a refused edit leaves the flow label as it was");
			graph.ToJsonString().Should().NotContain("\"Amount\"",
				because: "the valid operation sent with the refused one was not applied: the WHOLE request was refused");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, a Read data block copied verbatim from describe into a setElement elementUpdate is SAVED: the server ignores its read-only fields and names them, sourceSchemaUId among them, in the 'Read-only fields copied from describe were ignored' warning, and nothing is refused or listed as a typo.")]
	[AllureTag(ModifyToolName)]
	[AllureTag(DescribeToolName)]
	[AllureName("modify-business-process saves a described block fed back verbatim and names its ignored read-only fields")]
	public async Task ModifyBusinessProcess_Should_SaveAndNameIgnoredReadOnlyFields_WhenADescribedBlockIsFedBack() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownKeyEchoE2e{Guid.NewGuid():N}";
		McpCommandExecutionParser.Extract(await ProcessDesignerE2EArrange.CallToolAsync(context, CreateToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = ReadDataDescriptor(processName)
			})).ExitCode.Should().Be(0, because: "the process to modify must exist");

		try {
			JsonObject described = DescribedProcessGraph.Read(await DescribeAsync(context, processName));
			JsonNode? readData = ElementNamed(described, "Read1")["readData"];
			readData.Should().NotBeNull(because: "describe reports the Read data block");
			var operations = new JsonArray {
				new JsonObject {
					["op"] = "setElement",
					["elementName"] = "Read1",
					["elementUpdate"] = new JsonObject { ["readData"] = readData!.DeepClone() }
				}
			};

			// Act
			CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(
				await ProcessDesignerE2EArrange.CallToolAsync(context, ModifyToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName,
					["operations"] = operations.ToJsonString()
				}));

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(0, because: "a describe read-back fed back as is keeps working");
			output.Should().NotContain(Refused, because: "read-only fields are ignored, never refused");
			output.Should().Contain("Read-only fields copied from describe were ignored",
				because: "the fields describe added are named in a warning, not dropped in silence");
			output.Should().MatchRegex(@"operations\[\]\.elementUpdate\.readData: [^;]*\bsourceSchemaUId\b",
				because: "the read-only fields are named once per place, the block's sourceSchemaUId among them");
			output.Should().NotMatchRegex(@"operations\[0\]\.\S+ - ",
				because: "a verbatim describe echo holds no misspelled key, so no key may be listed one by one with a hint");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, modify-business-process-as-new-version with an undeclared operation key is refused, and the family still holds only the source version afterwards.")]
	[AllureTag(AsNewVersionToolName)]
	[AllureName("modify-business-process-as-new-version is refused for an undeclared key and creates no version")]
	public async Task ModifyAsNewVersion_Should_BeRefusedWithoutAVersion_WhenAnOperationCarriesAnUndeclaredKey() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownKeyVerE2e{Guid.NewGuid():N}";
		(await CreateAsync(context, processName, "label")).ExitCode.Should().Be(0,
			because: "the source process must exist");

		try {
			// Act
			CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(
				await ProcessDesignerE2EArrange.CallToolAsync(context, AsNewVersionToolName,
					new Dictionary<string, object?> {
						["environment-name"] = context.EnvironmentName,
						["process-name"] = processName,
						["operations"] = """[{"op":"addParameter","parameter":{"name":"Amount","tpye":"Integer"}}]"""
					}));

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(1, because: "the server refuses an operation with an undeclared key");
			output.Should().Contain(Refused, because: "the caller must learn that nothing happened");
			output.Should().Contain("operations[0].parameter.tpye - did you mean 'type'?",
				because: "the refusal names the parameter key and the key that was meant");
			JsonObject graph = DescribedProcessGraph.Read(await DescribeAsync(context, processName));
			JsonArray versions = graph["versions"].Should().BeOfType<JsonArray>(
				because: "describe reports the version family of the process").Subject;
			versions.Count.Should().Be(1, because: "no version was persisted, so the family still holds only the source");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	private static JsonObject ElementNamed(JsonObject graph, string name) {
		JsonArray elements = graph["elements"].Should().BeOfType<JsonArray>(
			because: "describe reports the elements of the process").Subject;
		return elements.OfType<JsonObject>().Should().ContainSingle(
			element => element["name"] != null && element["name"]!.GetValue<string>() == name,
			because: $"the described process holds the element {name}").Subject;
	}

	private static string ReadDataDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio unknown keys echo E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Read1", "type": "readData", "readData": { "source": "Contact", "mode": "first" } },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Read1" },
		    { "source": "Read1", "target": "End1" }
		  ]
		}
		""";

	private static string BoundParameterDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio unknown keys binding E2E",
		  "packageName": "Custom",
		  "parameters": [
		    { "name": "RecordName", "type": "Text", "sourceElement": "Read1", "sourceElementParameter": "Name" }
		  ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Read1", "type": "readData", "readData": { "source": "Contact", "mode": "first" } },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Read1" },
		    { "source": "Read1", "target": "End1" }
		  ]
		}
		""";

	private static string TwoElementDescriptor(string processName, string labelKey) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio unknown keys E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "End1", "{{labelKey}}": "Go" }
		  ]
		}
		""";

	// The DECODED log lines: serializing the raw result would escape the apostrophes in "did you mean 'label'?".
	private static string OutputOf(CommandExecutionEnvelope execution) =>
		string.Join("\n", (execution.Output ?? []).Select(message => message.Value));

	// Only a regression leaves a refused build behind; skip the slow remote delete when the refusal held. Called from
	// finally, so a failed describe is reported, not thrown: it would replace the assertion the test was reporting.
	private static async Task DeleteIfBuiltAsync(ProcessDesignerArrangeContext context, string processName) {
		string described;
		try {
			described = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		} catch (Exception exception) {
			TestContext.Progress.WriteLine($"Cleanup could not describe '{processName}': {exception.Message}");
			return;
		}
		if (!described.Contains("was not found")) {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	private static async Task<CommandExecutionEnvelope> CreateAsync(ProcessDesignerArrangeContext context,
			string processName, string labelKey) =>
		McpCommandExecutionParser.Extract(await ProcessDesignerE2EArrange.CallToolAsync(context, CreateToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = TwoElementDescriptor(processName, labelKey)
			}));

	private static Task<CallToolResult> DescribeAsync(ProcessDesignerArrangeContext context, string processName) =>
		ProcessDesignerE2EArrange.CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName
		});
}
