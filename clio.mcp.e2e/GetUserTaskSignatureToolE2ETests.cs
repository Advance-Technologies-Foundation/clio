using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// <c>get-user-task-signature</c> against a real environment: the parameters of a stock task that is not on the palette,
/// and the refusal of a name that does not exist. Both tests only read. The refusal of an unknown argument is covered
/// without an environment in <see cref="ProcessDesignerUnknownArgumentE2ETests"/>.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(GetUserTaskSignatureTool.ToolName)]
[Category("McpE2E.Sandbox")]
[Category(McpE2ECategories.ProcessDesigner)]
[NonParallelizable]
public sealed class GetUserTaskSignatureToolE2ETests {

	private const string MinimumPackageVersion = UserTaskLookupRequirement.MinimumProcessBuilderVersion;

	/// <summary>A task of the CrtBase package, so every environment has it. It has no row on the palette.</summary>
	private const string StockTaskName = "CheckCanExecuteOperationUserTask";
	private const string StockTaskUId = "b9cdf58c-44b2-4c80-b6d6-8cb0c5c99cb9";

	[Test]
	[Description("The signature of a stock user task names the task, says that its class is loaded, and lists its parameters with their names, types and flags; the UId of the task gives the same answer as its name.")]
	[AllureTag(GetUserTaskSignatureTool.ToolName)]
	[AllureName("get-user-task-signature reads the parameters of a stock user task")]
	[AllureDescription("Reads one task of the product by its name and by its UId over the real MCP path and checks the identity, the load state and the parameters.")]
	public async Task GetUserTaskSignature_Should_ReadTheParametersOfAStockTask() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();

		// Act
		CallToolResult byName = await AllureApi.Step("Read the signature by the name of the task", () =>
			ReadAsync(context, StockTaskName));
		CallToolResult byUId = await AllureApi.Step("Read the signature by the UId of the task", () =>
			ReadAsync(context, StockTaskUId));

		// Assert
		AllureApi.Step("Assert the call succeeded", () =>
			ProcessDesignerE2ESupport.ShouldHaveLanded(byName, "the task is part of the product"));
		string json = ProcessDesignerE2ESupport.LogText(byName);
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement signature = document.RootElement;
		Dictionary<string, JsonElement> parameters = signature.GetProperty("parameters").EnumerateArray()
			.ToDictionary(parameter => parameter.GetProperty("name").GetString()!);
		AllureApi.Step("Assert the answer is about the asked task", () =>
			signature.GetProperty("uid").GetString().Should().Be(StockTaskUId,
				because: "the UId of a stock task is the same on every environment: {0}", json));
		AllureApi.Step("Assert the class of the task is loaded", () =>
			signature.GetProperty("classLoaded").GetBoolean().Should().BeTrue(
				because: "a stock task is compiled with the product: {0}", json));
		AllureApi.Step("Assert the task is built as a userTask element", () =>
			signature.TryGetProperty("useInstead", out _).Should().BeFalse(
				because: "no element type of its own exists for this task: {0}", json));
		AllureApi.Step("Assert the parameters have the names a mapping needs", () =>
			parameters.Keys.Should().BeEquivalentTo(["UserId", "OperationCode", "CanExecuteOperation"],
				because: "these are the parameters of the task in the product: {0}", json));
		AllureApi.Step("Assert the input for the user is a Guid", () =>
			parameters["UserId"].GetProperty("type").GetString().Should().Be("Guid",
				because: "the type tells what can be mapped to the parameter: {0}", json));
		AllureApi.Step("Assert the input for the user is required", () =>
			parameters["UserId"].GetProperty("isRequired").GetBoolean().Should().BeTrue(
				because: "the task marks it as required: {0}", json));
		AllureApi.Step("Assert the verdict is a result", () =>
			parameters["CanExecuteOperation"].GetProperty("isResult").GetBoolean().Should().BeTrue(
				because: "the task marks it as a result: {0}", json));
		AllureApi.Step("Assert the verdict is a Boolean", () =>
			parameters["CanExecuteOperation"].GetProperty("type").GetString().Should().Be("Boolean",
				because: "a condition of a flow needs to know the type of the output: {0}", json));
		AllureApi.Step("Assert the UId gives the same answer as the name", () =>
			ProcessDesignerE2ESupport.LogText(byUId).Should().Be(json,
				because: "list-user-tasks returns both, and either of them names the task"));
	}

	[Test]
	[Description("The name of a user task that the environment does not have is refused; the answer repeats the name and sends the caller to the search.")]
	[AllureTag(GetUserTaskSignatureTool.ToolName)]
	[AllureName("get-user-task-signature refuses an unknown user task")]
	public async Task GetUserTaskSignature_Should_RefuseAnUnknownTask() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		string unknownName = $"UsrNoSuchTask{Guid.NewGuid():N}";

		// Act
		CallToolResult result = await AllureApi.Step("Read the signature of an unknown task", () =>
			ReadAsync(context, unknownName));

		// Assert
		AllureApi.Step("Assert the call is refused", () =>
			ProcessDesignerE2ESupport.ShouldBeRefused(result, "no task has this name"));
		AllureApi.Step("Assert the refusal repeats the name", () =>
			ProcessDesignerE2ESupport.LogText(result).Should().Contain(unknownName,
				because: "the caller has to see which name was wrong"));
		AllureApi.Step("Assert the refusal names the search", () =>
			ProcessDesignerE2ESupport.LogText(result).Should().Contain("list-user-tasks",
				because: "the search is how the right name is found"));
	}

	private static Task<ProcessDesignerArrangeContext> StartAsync() =>
		AllureApi.Step("Arrange an MCP session for the sandbox environment", () =>
			ProcessDesignerE2EArrange.StartAsync("user task signature", MinimumPackageVersion));

	private static async Task<CallToolResult> ReadAsync(ProcessDesignerArrangeContext context, string task) {
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context, GetUserTaskSignatureTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["user-task-name"] = task
			});
		ProcessDesignerE2ESupport.IgnoreWhenProcessBuilderIsBehind(ProcessDesignerE2ESupport.ToolText(result), MinimumPackageVersion);
		return result;
	}
}
