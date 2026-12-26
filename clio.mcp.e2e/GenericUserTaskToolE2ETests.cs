using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
/// The generic <c>userTask</c> element with a platform task that needs no compile: inputs are mapped, the process runs,
/// and the task's output reaches the process.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
[Category("McpE2E.Sandbox")]
[Category(McpE2ECategories.ProcessDesigner)]
[NonParallelizable]
public sealed class GenericUserTaskToolE2ETests {

	private const string MinimumPackageVersion = "1.6.6.290";

	/// <summary>The built-in Supervisor user, the same on every environment.</summary>
	private const string SupervisorUserId = "7f3b869f-34f3-4f20-ab4d-7480a5fdf647";

	[Test]
	[Description("A process with a generic userTask element runs a platform task with two mapped inputs and returns the task's own output, and the create answer says that a custom user task may still owe a compile.")]
	[AllureTag(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
	[AllureName("A generic user task element takes mapped inputs and returns the task's output")]
	public async Task GenericUserTask_Should_RunWithMappedInputs_AndReturnTheTaskOutput() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync("generic user task", MinimumPackageVersion);
		string processName = $"UsrClioBpGenericTaskE2e{Guid.NewGuid():N}";
		try {
			// Act
			string created = Text(await ProcessDesignerE2EArrange.CallToolAsync(context,
				CreateBusinessProcessTool.CreateBusinessProcessToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["descriptor"] = BuildDescriptor(processName, "CheckCanExecuteOperationUserTask")
				}));
			JsonElement allowed = await RunAsync(context, processName, SupervisorUserId);
			JsonElement unknown = await RunAsync(context, processName, Guid.NewGuid().ToString());

			// Assert
			created.Should().Contain(CommandExecutionResult.UserTaskCompileNote.Split('.')[0],
				because: "the request carries a userTask element, so the note must not claim that nothing can owe a compile");
			AssertResult(allowed, expected: true, "Supervisor may manage the solution, and the task says so");
			AssertResult(unknown, expected: false,
				"the second run differs only in the mapped user, so the input really reaches the task");
		} finally {
			await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName, processName);
		}
	}

	[Test]
	[Description("A userTask element that names a task the environment does not have is refused, the answer names it, and no process is left behind.")]
	[AllureTag(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
	[AllureName("An unknown user task name is refused")]
	public async Task GenericUserTask_Should_BeRefused_WhenTheTaskDoesNotExist() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync("generic user task", MinimumPackageVersion);
		string processName = $"UsrClioBpUnknownTaskE2e{Guid.NewGuid():N}";
		string taskName = $"UsrNoSuchTask{Guid.NewGuid():N}";
		bool refused = false;
		try {
			// Act
			string answer = Text(await ProcessDesignerE2EArrange.CallToolAsync(context,
				CreateBusinessProcessTool.CreateBusinessProcessToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["descriptor"] = BuildDescriptor(processName, taskName)
				}));
			string described = Text(await ProcessDesignerE2EArrange.CallToolAsync(context,
				DescribeProcessTool.ToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName
				}));
			refused = described.Contains("was not found", StringComparison.Ordinal);

			// Assert
			answer.Should().Contain(taskName, because: "the refusal names the task the caller has to correct");
			refused.Should().BeTrue(because: "a refused descriptor builds nothing: {0}", described);
		} finally {
			if (!refused) {
				await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName, processName);
			}
		}
	}

	private static string PackageName {
		get {
			string? configured = TestConfiguration.Load().Sandbox.PackageName;
			return string.IsNullOrWhiteSpace(configured) ? "Custom" : configured;
		}
	}

	private static async Task<JsonElement> RunAsync(ProcessDesignerArrangeContext context, string processName,
			string userId) {
		string text = Text(await ProcessDesignerE2EArrange.CallToolAsync(context, RunProcessTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["process-name"] = processName,
				["parameters"] = new Dictionary<string, object?> {
					["User"] = userId, ["Operation"] = "CanManageSolution"
				},
				["result-parameters"] = new[] { "Allowed" }
			}));
		using JsonDocument run = JsonDocument.Parse(text);
		return run.RootElement.Clone();
	}

	private static void AssertResult(JsonElement run, bool expected, string reason) {
		run.GetProperty("status").GetString().Should().Be("completed",
			because: "a platform task needs no compile, so the process runs at once: {0}", run.GetRawText());
		bool.Parse(run.GetProperty("resultParameterValues").GetProperty("Allowed").ToString()).Should().Be(expected,
			because: reason);
	}

	private static string Text(CallToolResult result) =>
		string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

	private static string BuildDescriptor(string processName, string taskName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Generic User Task E2E",
		  "packageName": "{{PackageName}}",
		  "parameters": [
		    { "name": "User", "type": "Guid", "direction": "In" },
		    { "name": "Operation", "type": "Text", "direction": "In" },
		    { "name": "Allowed", "type": "Boolean", "direction": "Out" }
		  ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Check", "type": "userTask", "userTaskName": "{{taskName}}" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Check" },
		    { "source": "Check", "target": "End1" }
		  ],
		  "mappings": [
		    { "elementName": "Check", "elementParameter": "UserId", "processParameter": "User" },
		    { "elementName": "Check", "elementParameter": "OperationCode", "processParameter": "Operation" },
		    { "targetProcessParameter": "Allowed", "sourceElement": "Check", "sourceElementParameter": "CanExecuteOperation" }
		  ]
		}
		""";
}
