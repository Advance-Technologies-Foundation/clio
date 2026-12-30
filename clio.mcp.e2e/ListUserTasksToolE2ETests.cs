using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for <c>list-user-tasks</c>. The contract tests are hermetic; the functional ones are gated on a
/// reachable environment with the ProcessDesignService package.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(ListUserTasksTool.ListUserTasksToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class ListUserTasksToolE2ETests {

	private const string ToolName = ListUserTasksTool.ListUserTasksToolName;

	private const string ReadDataTaskName = "ReadDataUserTask";
	private const string ReadDataTaskUId = "cb455b6f-78ff-4b1e-b241-c2bbc0b37e9f";

	/// <summary>A task of the CrtBase package without a row on the palette.</summary>
	private const string TaskOffThePalette = "CheckCanExecuteOperationUserTask";
	private const string UIdOffThePalette = "b9cdf58c-44b2-4c80-b6d6-8cb0c5c99cb9";

	[Test]
	[Description("Starts the real clio MCP server and verifies list-user-tasks is discoverable via the get-tool-contract compact index (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("list-user-tasks is discoverable on the lazy surface of the clio MCP server")]
	public async Task ListUserTasks_Should_Be_Advertised_By_Mcp_Server() {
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
	[Description("Over the real MCP path, list-user-tasks returns the user task palette for a reachable environment.")]
	[AllureTag(ToolName)]
	[AllureName("list-user-tasks returns the user task palette of an environment")]
	public async Task ListUserTasks_Should_ReturnPalette_ForReachableEnvironment() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName
		});

		// Assert
		AllureApi.Step("Assert the call returned a normal tool result", () =>
			callResult.IsError.Should().NotBeTrue(
				because: "a successful palette read should return a normal MCP tool result, not a transport error"));
		string answer = ProcessDesignerE2ESupport.LogText(callResult);
		AllureApi.Step("Assert the palette has a known stock task with its UId", () =>
			answer.Split('\n').Should().Contain($"{ReadDataTaskName}\t{ReadDataTaskUId}",
				because: "Read data is on the palette of every environment, and its UId never changes: {0}", answer));
		AllureApi.Step("Assert a task without a palette row is not listed", () =>
			answer.Should().NotContain(TaskOffThePalette,
				because: "a call without a search answers with the palette only"));
	}

	[Test]
	[Description("Over the real MCP path, a search finds a user task that is not on the palette, by words in any order and any letter case, and shows its UId, its package and that it is not on the palette.")]
	[AllureTag(ToolName)]
	[AllureName("list-user-tasks finds a user task that is not on the palette")]
	[AllureDescription("Searches by two words of a name over the real MCP path, checks the line of the task that was found, and searches for words that no task has.")]
	public async Task ListUserTasks_Should_FindATaskThatIsNotOnThePalette_WhenSearched() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await AllureApi.Step("Arrange an MCP session for the sandbox environment", () =>
			ProcessDesignerE2EArrange.StartAsync("user task search", UserTaskLookupRequirement.MinimumProcessBuilderVersion));

		// Act
		CallToolResult found = await AllureApi.Step("Search by two words of the name", () =>
			SearchAsync(context, "operationuser CANEXECUTE"));
		CallToolResult nothing = await AllureApi.Step("Search for words that no task has", () =>
			SearchAsync(context, $"NoSuchTask{Guid.NewGuid():N}"));

		// Assert
		string answer = ProcessDesignerE2ESupport.LogText(found);
		string line = answer.Split('\n').FirstOrDefault(row => row.StartsWith(TaskOffThePalette + "\t", StringComparison.Ordinal)) ?? string.Empty;
		AllureApi.Step("Assert the search found the task", () =>
			line.Should().Contain(UIdOffThePalette, because: "both words are in the name of the task: {0}", answer));
		AllureApi.Step("Assert the answer names the package of the task", () =>
			line.Should().Contain("package: CrtBase", because: "a compile call and a package dependency need it: {0}", line));
		AllureApi.Step("Assert the answer says that the task is not on the palette", () =>
			line.Should().Contain("onPalette: false", because: "the designer does not offer this task: {0}", line));
		AllureApi.Step("Assert the search left other tasks out", () =>
			answer.Should().NotContain(ReadDataTaskName, because: "the name and the caption of Read data have neither word: {0}", answer));
		AllureApi.Step("Assert an empty result is a success", () =>
			ProcessDesignerE2ESupport.ShouldHaveLanded(nothing, "a search without a match is an answer, not an error"));
		AllureApi.Step("Assert an empty result says what to try", () =>
			ProcessDesignerE2ESupport.LogText(nothing).Should().Contain(ListUserTasksCommand.NothingFoundAdvice,
				because: "an agent must not read an empty result as a task that does not exist"));
	}

	[Test]
	[Description("TC-I-13: over the real MCP path the list-user-tasks contract that get-tool-contract publishes names WebServiceUserTask as REFUSED on the generic userTask route and points to type webService with its webService block, so an agent picking a task from the palette is told before the build refuses it (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("list-user-tasks publishes the generic-route refusal of WebServiceUserTask")]
	public async Task ListUserTasks_Should_PublishTheGenericRouteRefusalOfWebServiceUserTask() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName },
					["detail"] = "full"
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "get-tool-contract should return a normal MCP tool result envelope for a known tool name");
		ToolContractGetResponse response =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
		string description = (response.Tools ?? [])
			.Should().ContainSingle(definition => definition.Name == ToolName,
				because: $"the contract request named only {ToolName}")
			.Which.Description;
		description.Should().Contain("WebServiceUserTask (Call web service) is REFUSED on the generic route",
			because: "the palette lists WebServiceUserTask, and the contract must say the generic route refuses it");
		description.Should().Contain("build it as type webService with its webService block",
			because: "the contract points to the element type that builds a Call web service element");
	}

	[Test]
	[Description("TC-I-10: over the real MCP path the list-user-tasks contract that get-tool-contract publishes names SendChatMessageUserTask as REFUSED on the generic userTask route and points to type sendChatMessage with its chatMessage block, so an agent picking the chat task from the palette is told before the build refuses it (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("list-user-tasks publishes the generic-route refusal of SendChatMessageUserTask")]
	public async Task ListUserTasks_Should_PublishTheGenericRouteRefusalOfSendChatMessageUserTask() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName },
					["detail"] = "full"
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "get-tool-contract should return a normal MCP tool result envelope for a known tool name");
		ToolContractGetResponse response =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
		string description = (response.Tools ?? [])
			.Should().ContainSingle(definition => definition.Name == ToolName,
				because: $"the contract request named only {ToolName}")
			.Which.Description;
		description.Should().Contain("SendChatMessageUserTask (Send chat message) is REFUSED",
			because: "the palette lists SendChatMessageUserTask, and the contract must say the generic route refuses it");
		description.Should().Contain("build it as type sendChatMessage with its chatMessage block",
			because: "the contract points to the element type that builds a Send chat message element");
	}

	[Test]
	[Description("TC-I-07: over the real MCP path the list-user-tasks contract that get-tool-contract publishes names ExecuteIntentUserTask (Call Creatio.ai) as REFUSED on the generic userTask route and points to type callCreatioAi with its creatioAi block, so an agent picking the Sub-agent task from the palette is told before the build refuses it (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("list-user-tasks publishes the generic-route refusal of ExecuteIntentUserTask")]
	public async Task ListUserTasks_Should_PublishTheGenericRouteRefusalOfExecuteIntentUserTask() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName },
					["detail"] = "full"
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "get-tool-contract should return a normal MCP tool result envelope for a known tool name");
		ToolContractGetResponse response =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
		string description = (response.Tools ?? [])
			.Should().ContainSingle(definition => definition.Name == ToolName,
				because: $"the contract request named only {ToolName}")
			.Which.Description;
		description.Should().Contain("ExecuteIntentUserTask (Call Creatio.ai) is REFUSED on the generic route",
			because: "the palette lists ExecuteIntentUserTask, and the contract must say the generic route refuses it");
		description.Should().Contain("build it as type callCreatioAi with its creatioAi block",
			because: "the contract points to the element type that builds a Call Creatio.ai element");
	}

	private static async Task<CallToolResult> SearchAsync(ProcessDesignerArrangeContext context, string search) {
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context, ToolName, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["search"] = search
		});
		ProcessDesignerE2ESupport.IgnoreWhenProcessBuilderIsBehind(ProcessDesignerE2ESupport.ToolText(result),
			UserTaskLookupRequirement.MinimumProcessBuilderVersion);
		return result;
	}

	private static async Task<CallToolResult> CallToolAsync(ArrangeContext context, Dictionary<string, object?> args) {
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		toolNames.Should().Contain(ToolName,
			because: "the list-user-tasks tool must be discoverable via the get-tool-contract compact index before the end-to-end call");
		return await context.Session.CallToolAsync(
			ToolName, new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
	}

	private static async Task<ArrangeContext> ArrangeAsync(bool requireReachableEnvironment) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (requireReachableEnvironment) {
			if (string.IsNullOrWhiteSpace(environmentName)) {
				Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName (with the ProcessDesignService package) to run list-user-tasks MCP E2E.");
			}
			if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
				Assert.Ignore($"list-user-tasks MCP E2E requires a reachable configured sandbox environment. '{environmentName}' was not reachable.");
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
