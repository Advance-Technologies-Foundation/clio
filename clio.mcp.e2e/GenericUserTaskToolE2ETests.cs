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

	private const string MinimumPackageVersion = "1.6.6.299";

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
			string described = Text(await ProcessDesignerE2EArrange.CallToolAsync(context,
				DescribeProcessTool.ToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName
				}));
			JsonElement allowed = await RunAsync(context, processName, SupervisorUserId);
			JsonElement unknown = await RunAsync(context, processName, Guid.NewGuid().ToString());

			// Assert
			created.Should().Contain(CommandExecutionResult.UserTaskCompileNote.Split('.')[0],
				because: "the request carries a userTask element, so the note must not claim that nothing can owe a compile");
			described.Should().ContainAll(["CheckCanExecuteOperationUserTask", "UserId", "OperationCode"],
				because: "the description names the task of the element and the inputs that are mapped");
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

	[Test]
	[Description("A custom user task keeps its code when its parameters change, gives the new code back after update-schema, and a body without the class of the task is refused by both tools and changes nothing. A source-code schema with the name of the task is refused. Nothing is compiled.")]
	[AllureTag(CreateUserTaskTool.CreateUserTaskToolName, ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName)]
	[AllureName("A custom user task keeps its code through a parameter change")]
	public async Task CustomUserTask_Should_KeepItsCode_WhenItsParametersChange() {
		// Arrange
		await using ProcessDesignerArrangeContext context =
			await ProcessDesignerE2EArrange.StartAsync("custom user task code", MinimumPackageVersion);
		await IgnoreInFileSystemModeAsync(context);
		bool sameNameRefused = true;
		string taskName = $"UsrClioTaskCodeE2e{Guid.NewGuid().ToString("N")[..12]}";
		try {
			// Act
			string refusedCreate = await CreateTaskAsync(context, taskName, "Result = Source;");
			string created = await CreateTaskAsync(context, taskName, TaskBody(taskName, "first"));
			created.Should().Contain("\"exit-code\":0", because: "the task is the subject of the calls below: {0}", created);
			sameNameRefused = false;
			string sameName = await CallTaskToolAsync(context, SchemaCreateTool.ToolName, new() {
				["schema-name"] = taskName, ["package-name"] = PackageName
			});
			sameNameRefused = sameName.Contains($"A process user task named '{taskName}' already exists", StringComparison.Ordinal);
			sameNameRefused.Should().BeTrue(
				because: "a source-code schema with this name would hide the task from the calls below: {0}", sameName);
			string modified = await CallTaskToolAsync(context, ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName, new() {
				["user-task-name"] = taskName, ["remove-parameter-names"] = new[] { "Unused" },
				["add-parameters"] = new object[] {
					new Dictionary<string, object?> { ["code"] = "Extra", ["title"] = "Extra", ["type"] = "Integer" }
				}
			});
			string afterModify = await CallTaskToolAsync(context, GetSchemaTool.ToolName, new() { ["schema-name"] = taskName });
			string refusedUpdate = await CallTaskToolAsync(context, SchemaUpdateTool.ToolName, new() {
				["schema-name"] = taskName, ["body"] = "Result = Source;"
			});
			string afterRefusal = await CallTaskToolAsync(context, GetSchemaTool.ToolName, new() { ["schema-name"] = taskName });
			string removedAgain = await RemoveParameterAsync(context, taskName, "Unused");
			string removedNew = await RemoveParameterAsync(context, taskName, "Extra");
			string updated = await CallTaskToolAsync(context, SchemaUpdateTool.ToolName, new() {
				["schema-name"] = taskName, ["body"] = TaskBody(taskName, "second")
			});
			string afterUpdate = await CallTaskToolAsync(context, GetSchemaTool.ToolName, new() { ["schema-name"] = taskName });

			// Assert
			refusedCreate.Should().Contain("InternalExecute", because: "the refusal shows the shape the code needs")
				.And.NotContain("\"exit-code\":0", because: "the same name could be created afterwards, so nothing was written");
			modified.Should().Contain("\"exit-code\":0", because: "both parameter changes are valid: {0}", modified);
			afterModify.Should().Contain("first",
				because: "a server side save of a user task drops the code that is not sent back: {0}", afterModify)
				.And.Contain("\"schemaKind\":\"user-task\"", because: "a source-code schema can have the same name: {0}", afterModify);
			refusedUpdate.Should().Contain("\"success\":false", because: "code without the class would never run: {0}", refusedUpdate);
			afterRefusal.Should().Contain("first", because: "a refused update leaves the stored code alone: {0}", afterRefusal);
			removedAgain.Should().NotContain("\"exit-code\":0", because: "the first change really removed it: {0}", removedAgain);
			removedNew.Should().Contain("\"exit-code\":0", because: "the first change really added it: {0}", removedNew);
			updated.Should().Contain("\"success\":true", because: "the body has the right shape: {0}", updated);
			afterUpdate.Should().Contain("second", because: "the new code is stored: {0}", afterUpdate)
				.And.NotContain("first", because: "the code is replaced, not added");
		} finally {
			// Also after a failed create: the task can be saved although the answer is a failure.
			await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName, taskName);
			if (!sameNameRefused) {
				// One call deletes one schema, and half a class that stays would break the builds of the stand.
				await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName, taskName);
			}
		}
	}

	// In file system mode a deleted task leaves its .cs file in the package folder when clio does not see that folder,
	// and that file breaks the next build of the whole configuration.
	private static async Task IgnoreInFileSystemModeAsync(ProcessDesignerArrangeContext context) {
		string mode = Text(await ProcessDesignerE2EArrange.CallToolAsync(context, FsmModeTool.GetFsmModeToolName,
			new Dictionary<string, object?> { ["environmentName"] = context.EnvironmentName }));
		if (mode.Contains("\"mode\":\"on\"", StringComparison.Ordinal)) {
			Assert.Ignore("The stand is in file system mode, where the deleted task could leave a file that breaks its builds.");
		}
		mode.Should().Contain("\"mode\":\"off\"", because: "the test writes only when the mode is known: {0}", mode);
	}

	private static Task<string> CreateTaskAsync(ProcessDesignerArrangeContext context, string taskName, string body) =>
		CallTaskToolAsync(context, CreateUserTaskTool.CreateUserTaskToolName, new() {
			["code"] = taskName, ["package-name"] = PackageName, ["title"] = "Task code E2E", ["body"] = body,
			["parameters"] = new[] { "Source", "Result", "Unused" }.Select(name => (object)new Dictionary<string, object?> {
				["code"] = name, ["title"] = name, ["type"] = "Text"
			}).ToArray()
		});

	private static Task<string> RemoveParameterAsync(ProcessDesignerArrangeContext context, string taskName, string name) =>
		CallTaskToolAsync(context, ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName, new() {
			["user-task-name"] = taskName, ["remove-parameter-names"] = new[] { name }
		});

	private static async Task<string> CallTaskToolAsync(ProcessDesignerArrangeContext context, string toolName,
			Dictionary<string, object?> args) {
		args["environment-name"] = context.EnvironmentName;
		return Text(await ProcessDesignerE2EArrange.CallToolAsync(context, toolName, args));
	}

	private static string TaskBody(string taskName, string marker) =>
		$$"""
		namespace Terrasoft.Core.Process.Configuration
		{
			using Terrasoft.Core.Process;

			public partial class {{taskName}}
			{
				protected override bool InternalExecute(ProcessExecutingContext context) {
					Result = Source + "{{marker}}";
					return true;
				}
			}
		}
		""";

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
