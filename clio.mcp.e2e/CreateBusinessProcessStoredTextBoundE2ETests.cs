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
/// End-to-end coverage for APD-20811: create-business-process refuses a formula body longer than the 2048 characters
/// CrtProcessBuilder stores, in resolve-only and in the real call alike, before anything is sent. NOT in CI - the
/// process-designer fixtures need CrtProcessBuilder on a stand.
/// </summary>
/// <remarks>
/// The refusal is clio's own pre-send check (<c>ProcessStoredTextBound</c>), so no case here reaches BuildProcess:
/// the long-body cases must create nothing, and the control case is resolve-only. Every process name is unique and
/// deleted in <c>finally</c> should a regression build one.
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature("create-business-process-stored-text-bound")]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class CreateBusinessProcessStoredTextBoundE2ETests {

	private const string CreateToolName = "create-business-process";
	private const string DescribeToolName = "describe-business-process";
	private const string MinimumPackageVersion = "1.6.6.278";
	private const string Subject = "the stored-text length limit";
	private const string NothingSent = "Nothing was sent";

	[TestCase(true, TestName = "CreateBusinessProcess_Should_RefuseALongFormula_InResolveOnly")]
	[TestCase(false, TestName = "CreateBusinessProcess_Should_RefuseALongFormula_InTheRealCall")]
	[Description("Over the real MCP path, a formula body of 2282 characters is refused before sending, naming the element, the length and the limit, in resolve-only and in the real call alike, and no process is created.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process refuses a formula body over 2048 characters before sending")]
	public async Task CreateBusinessProcess_Should_RefuseALongFormula(bool resolveOnly) {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpLongFormulaE2e{Guid.NewGuid():N}";

		try {
			// Act
			CommandExecutionEnvelope execution = await CreateAsync(context, FormulaDescriptor(processName, 2282),
				resolveOnly);

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(1, because: "the site would refuse the build, so clio refuses it first");
			output.Should().Contain(NothingSent, because: "the caller must learn that nothing happened");
			output.Should().Contain("the expression of the formula element 'ComposeLeadName' is 2282 characters long",
				because: "the refusal names the element and the length");
			output.Should().Contain("2048", because: "the refusal names the limit");
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "a refused call creates no process at all");
		} finally {
			await DeleteIfBuiltAsync(context, processName);
		}
	}

	[Test]
	[Description("The CONTROL: a formula body of exactly 2048 characters passes resolve-only, whose answer says which lengths the site still checks when it builds.")]
	[AllureTag(CreateToolName)]
	[AllureName("create-business-process resolve-only passes a formula body of exactly 2048 characters")]
	public async Task CreateBusinessProcess_Should_PassAFormulaOfExactlyTheLimit_InResolveOnly() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion);
		string processName = $"UsrClioBpLimitFormulaE2e{Guid.NewGuid():N}";

		try {
			// Act
			CommandExecutionEnvelope execution = await CreateAsync(context, FormulaDescriptor(processName, 2048),
				resolveOnly: true);

			// Assert
			string output = OutputOf(execution);
			execution.ExitCode.Should().Be(0, because: "2048 characters is within the limit");
			output.Should().Contain("Not checked here", because: "the answer says which lengths were not measured");
			output.Should().Contain("nothing was written", because: "resolve-only writes nothing");
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "resolve-only creates no process");
		} finally {
			await DeleteIfBuiltAsync(context, processName);
		}
	}

	private static async Task<CommandExecutionEnvelope> CreateAsync(ProcessDesignerArrangeContext context,
			string descriptor, bool resolveOnly) =>
		McpCommandExecutionParser.Extract(
			await ProcessDesignerE2EArrange.CallToolAsync(context, CreateToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = descriptor,
				["resolve-only"] = resolveOnly
			}));

	// A numeric literal of the given length: a well-formed formula whose only fault, when long, is its length.
	private static string FormulaDescriptor(string processName, int bodyLength) =>
		new JsonObject {
			["name"] = processName,
			["caption"] = "Clio stored-text bound E2E",
			["packageName"] = "Custom",
			["elements"] = new JsonArray(
				new JsonObject { ["name"] = "Start1", ["type"] = "startEvent" },
				new JsonObject {
					["name"] = "ComposeLeadName", ["type"] = "formulaTask",
					["formula"] = new JsonObject { ["body"] = new string('1', bodyLength) }
				},
				new JsonObject { ["name"] = "End1", ["type"] = "endEvent" }),
			["flows"] = new JsonArray(
				new JsonObject { ["source"] = "Start1", ["target"] = "ComposeLeadName" },
				new JsonObject { ["source"] = "ComposeLeadName", ["target"] = "End1" })
		}.ToJsonString();

	private static string OutputOf(CommandExecutionEnvelope execution) =>
		string.Join("\n", (execution.Output ?? []).Select(message => message.Value));

	// Only a regression leaves a process behind; a failed describe is reported, not thrown, from finally.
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

	private static Task<CallToolResult> DescribeAsync(ProcessDesignerArrangeContext context, string processName) =>
		ProcessDesignerE2EArrange.CallToolAsync(context, DescribeToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName
		});
}
