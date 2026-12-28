using System.Collections.Generic;
using System.Linq;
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

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests of <c>set-business-process-enabled</c>. The refusal of an unknown argument is covered without an
/// environment in <see cref="ProcessDesignerUnknownArgumentE2ETests"/>.
/// </summary>
/// <remarks>
/// The tool needs no clio package, but the test does: it builds the process it switches. The timer starts in 2090, so
/// nothing runs on a schedule, and the process is deleted at the end.
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature(SetBusinessProcessEnabledTool.ToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class SetBusinessProcessEnabledToolE2ETests {

	[Test]
	[Description("A process is disabled and enabled again: describe-business-process shows the state and the timer's schedule each time, and a repeated call changes nothing.")]
	[AllureTag(SetBusinessProcessEnabledTool.ToolName)]
	[AllureName("set-business-process-enabled switches a process off and on again")]
	public async Task SetBusinessProcessEnabled_ShouldSwitchTheProcessOffAndOn_WhenCalledForEachState() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("Enabled");
			await Timers.ArrangeProcessAsync(context, created, processName, Timers.Descriptor(processName,
				[("Nightly", Timers.TimerElementJson("Nightly", Timers.DailyTimerJson()))], withSimpleStart: true),
				"the process with a timer");

			// Act
			string disabled = await SetEnabledAsync(context, processName, enabled: false);
			JsonObject disabledGraph = await Timers.DescribeGraphAsync(context, processName);
			string repeated = await SetEnabledAsync(context, processName, enabled: false);
			string enabled = await SetEnabledAsync(context, processName, enabled: true);
			JsonObject enabledGraph = await Timers.DescribeGraphAsync(context, processName);

			// Assert
			disabled.Should().Contain("is now disabled", because: "the environment confirmed the switch");
			EnabledFlags(disabledGraph).Should().NotBeEmpty().And.OnlyContain(flag => !flag,
				because: "the process was disabled");
			TimerState(disabledGraph).Should().BeOneOf(["processDisabled", Timers.SchedulerUnavailableState],
				because: "disabling removes the timer from the schedule");
			repeated.Should().Contain("is already disabled", because: "the second call has nothing to change");
			enabled.Should().Contain("is now enabled", because: "the environment confirmed the switch back");
			EnabledFlags(enabledGraph).Should().NotBeEmpty().And.OnlyContain(flag => flag,
				because: "the process was enabled again");
			Timers.ShouldBeScheduledInTheFarFuture(Timers.TimerBlock(Timers.Element(enabledGraph, "Nightly")),
				"the timer after the process was enabled again");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("A switch that names a version other than the root changes the whole family: describe-business-process shows the state for both members.")]
	[AllureTag(SetBusinessProcessEnabledTool.ToolName)]
	[AllureName("set-business-process-enabled switches every version of the process")]
	public async Task SetBusinessProcessEnabled_ShouldSwitchTheWholeFamily_WhenAVersionIsNamed() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string rootName = Timers.NewProcessName("EnabledFamily");
			await Timers.ArrangeProcessAsync(context, created, rootName,
				Timers.Descriptor(rootName, [], withSimpleStart: true), "the process with two versions");
			CallToolResult versioned = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = rootName,
					["operations"] = """[ { "op": "addParameter", "parameter": { "name": "Note", "type": "Text", "direction": "In" } } ]"""
				});
			string versionName = ProcessDesignerE2EArrange.CreatedVersionName(versioned);
			created.Add(versionName);

			// Act
			string disabled = await SetEnabledAsync(context, versionName, enabled: false);
			JsonObject disabledGraph = await Timers.DescribeGraphAsync(context, rootName);
			string enabled = await SetEnabledAsync(context, versionName, enabled: true);
			JsonObject enabledGraph = await Timers.DescribeGraphAsync(context, rootName);

			// Assert
			disabled.Should().Contain($"'{versionName}'", because: "the call named this version, not the root");
			EnabledFlags(disabledGraph).Should().Equal([false, false],
				because: "disabling one version disables the root and the version");
			enabled.Should().Contain("is now enabled", because: "the environment confirmed the switch back");
			EnabledFlags(enabledGraph).Should().Equal([true, true],
				because: "enabling one version enables the root and the version");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("A process the environment does not hold is refused by name.")]
	[AllureTag(SetBusinessProcessEnabledTool.ToolName)]
	[AllureName("set-business-process-enabled refuses an unknown process")]
	public async Task SetBusinessProcessEnabled_ShouldFail_WhenTheProcessDoesNotExist() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		string processName = Timers.NewProcessName("Missing");

		// Act
		CommandExecutionEnvelope execution = await CallAsync(context, processName, enabled: false);

		// Assert
		execution.ExitCode.Should().Be(1, because: "there is nothing to switch");
		Output(execution).Should().Contain(processName, because: "the caller must see which code was not found");
	}

	private static async Task<string> SetEnabledAsync(ProcessDesignerArrangeContext context, string processName,
			bool enabled) {
		CommandExecutionEnvelope execution = await CallAsync(context, processName, enabled);
		execution.ExitCode.Should().Be(0, because: $"the state must be confirmed; the output was: {Output(execution)}");
		return Output(execution);
	}

	private static async Task<CommandExecutionEnvelope> CallAsync(ProcessDesignerArrangeContext context,
			string processName, bool enabled) {
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context,
			SetBusinessProcessEnabledTool.ToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["enabled"] = enabled
			});
		return McpCommandExecutionParser.Extract(result);
	}

	private static string Output(CommandExecutionEnvelope execution) =>
		string.Join(" ", (execution.Output ?? []).Select(message => message.Value));

	private static IReadOnlyList<bool> EnabledFlags(JsonObject graph) =>
		[.. (graph["versions"] as JsonArray ?? []).OfType<JsonObject>()
			.Select(version => version["enabled"]!.GetValue<bool>())];

	private static string? TimerState(JsonObject graph) =>
		Timers.Scheduled(Timers.TimerBlock(Timers.Element(graph, "Nightly")))["state"]?.GetValue<string>();
}
