using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Exercises the published <c>create-user-task</c> contract through the real offline MCP server.
/// </summary>
/// <remarks>
/// Hermetic, so it carries <c>McpE2E.NoEnvironment</c> rather than <c>McpE2E.ProcessDesigner</c>: the
/// latter is excluded by the TeamCity base filter AND by every exclusion the hosted job has to keep, so a
/// hermetic fixture tagged with it runs in neither lane and guards nothing.
/// </remarks>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(CreateUserTaskTool.CreateUserTaskToolName)]
public sealed class CreateUserTaskToolE2ETests : McpContractFixtureBase {

	private const string ToolName = CreateUserTaskTool.CreateUserTaskToolName;

	[Test]
	[Description("Starts the real clio MCP server and verifies create-user-task is discoverable via the get-tool-contract compact index.")]
	[AllureTag(ToolName)]
	[AllureName("create-user-task is discoverable on the lazy surface of the clio MCP server")]
	public async Task CreateUserTask_Should_Be_Advertised_By_Mcp_Server() {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
	}

	[Test]
	[Description("Verifies the published create-user-task contract describes the code argument in terms of the environment's SchemaNamePrefix rather than a hardcoded Usr prefix (ENG-104560).")]
	[AllureTag(ToolName)]
	[AllureName("create-user-task publishes a SchemaNamePrefix-aware code argument")]
	public async Task CreateUserTask_Should_Publish_SchemaNamePrefix_Aware_Code_Argument() {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		ToolContractDefinition contract = await ReadContractAsync(context, ToolName);

		// Assert
		string codeDescription = contract.InputSchema.Properties
			.Should().ContainSingle(property => property.Name == "code",
				because: "the user task code is published as a wire property of the args record")
			.Which.Description;
		codeDescription.Should().Contain("SchemaNamePrefix",
			because: "Creatio validates a schema code against the environment's SchemaNamePrefix, so the published contract must not leave an agent to guess the prefix");
		codeDescription.Should().NotContain("Usr",
			because: "naming the out-of-the-box prefix in the contract is what made agents send 'Usr' to environments configured otherwise (ENG-104560)");
		codeDescription.Should().Contain("correct that environment's system setting",
			because: "an unusable SchemaNamePrefix is the environment's defect, and an agent that is not told so answers the refusal by retrying codes that cannot work either");
	}

	[Test]
	[Description("Verifies the published create-user-task contract carries the C# code argument with the duty to ask the user, and does not require a workspace.")]
	[AllureTag(ToolName)]
	[AllureName("create-user-task publishes the code body argument and an optional workspace")]
	public async Task CreateUserTask_Should_Publish_Body_And_Optional_Workspace() {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		ToolContractDefinition contract = await ReadContractAsync(context, ToolName);

		// Assert
		string bodyDescription = contract.InputSchema.Properties
			.Should().ContainSingle(property => property.Name == "body",
				because: "the C# code of the task is sent in the call that creates it")
			.Which.Description;
		bodyDescription.Should().Contain("ask the user before adding it",
			because: "the body is server code, so the user has to agree to it");
		bodyDescription.Should().Contain("overrides InternalExecute",
			because: "a body of another shape is refused, so the contract has to describe the shape");
		contract.InputSchema.Required.Should().BeEquivalentTo(["code", "package-name", "title", "environment-name"],
			because: "neither the code nor a workspace is needed to create a task");
	}

	[TestCase(ToolName, "full", "It is needed only to store parameter directions")]
	[TestCase(ToolName, "short", "`workspace-path` is optional")]
	[TestCase(ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName, "full", "treat it as destructive")]
	[TestCase(ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName, "short", "treat it as destructive")]
	[Description("Verifies over the real MCP server that the full and the short contract of the user task tools name the guide about custom user tasks and keep the text around it.")]
	[AllureTag(ToolName, ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName)]
	[AllureName("user task tools name the custom user task guide in the full and the short contract")]
	public async Task UserTaskTools_Should_Name_The_Custom_User_Task_Guide(string toolName, string detail, string keptText) {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		ToolContractDefinition contract = await ReadContractAsync(context, toolName, detail);

		// Assert
		contract.Description.Should().Contain("get-guidance name=process-custom-user-task",
			because: "the rules for the class and for a task in use are only in that guide");
		contract.Description.Should().Contain(keptText,
			because: "naming the guide must not push the rest of the description out of the contract");
	}

	// A body of the wrong shape is not covered here: the check needs the final name of the task, and the prefix of that
	// name is read from the environment first. The unit tests of the command cover it.
	[TestCase(ToolName, """{"code":"UsrTask","package-name":"Custom","title":"Task","boddy":"x"}""", "boddy")]
	[TestCase(ToolName, """{"code":"UsrTask","package-name":"Custom","title":"Task","parameters":[{"code":"Limit","title":"Limit","type":"Integer","directon":"In"}]}""", "directon")]
	[TestCase(ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName, """{"user-task-name":"UsrTask","remove-parameters":["Limit"]}""", "remove-parameters")]
	[Description("Verifies over the real MCP server that the user task tools refuse an unknown argument, also inside a nested object, before the environment is resolved.")]
	[AllureTag(ToolName, ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName)]
	[AllureName("user task tools refuse an unknown argument without an environment")]
	public async Task UserTaskTools_Should_Refuse_An_Unknown_Argument(string toolName, string json, string unknownArgument) {
		// Arrange
		await using ArrangeContext context = Arrange();
		string environmentName = $"missing-env-{Guid.NewGuid():N}";
		JsonObject args = JsonNode.Parse(json)!.AsObject();
		args["environment-name"] = environmentName;

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			toolName,
			new Dictionary<string, object?> { ["args"] = args },
			context.CancellationTokenSource.Token);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(callResult);

		// Assert
		execution.ExitCode.Should().NotBe(0,
			because: "a dropped argument would let the call report success for something it did not do");
		string output = string.Join("\n", (execution.Output ?? []).Select(message => message.Value));
		output.Should().Contain($"Unknown args: '{unknownArgument}'",
			because: "the caller has to see which argument was not understood");
		output.Should().Contain("Valid: ", because: "the caller has to see the names that can be used instead");
		output.Should().NotContain(environmentName,
			because: "the refusal comes before the environment is looked up, so it needs no environment");
	}

	private static async Task<ToolContractDefinition> ReadContractAsync(ArrangeContext context, string toolName,
		string detail = "full") {
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { toolName },
					["detail"] = detail
				}
			},
			context.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(
			because: "get-tool-contract should return a normal MCP tool result envelope for a known tool name");
		ToolContractGetResponse response =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
		response.Tools.Should().NotBeNull(
			because: $"a contract request for {toolName} must return its definition");
		return response.Tools!.Should().ContainSingle(definition => definition.Name == toolName,
			because: $"the contract request named only {toolName}").Which;
	}
}
