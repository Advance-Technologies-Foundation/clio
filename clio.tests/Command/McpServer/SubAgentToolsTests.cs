using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Command.SubAgentDesigner;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class SubAgentToolsTests {

	private IToolCommandResolver _resolver;
	private ISubAgentDesigner _designer;

	[SetUp]
	public void SetUp() {
		_resolver = Substitute.For<IToolCommandResolver>();
		_designer = Substitute.For<ISubAgentDesigner>();
		_resolver.Resolve<ISubAgentDesigner>(Arg.Any<EnvironmentOptions>()).Returns(_designer);
	}

	private static CreateSubAgentArgs CreateArgs() =>
		new("dev", "Custom", "UsrAddressSplitter", "Address splitter", "Prompt", "Description");

	[Test]
	[Description("create-sub-agent resolves the designer for the environment named in the call and returns its answer.")]
	public void CreateSubAgent_Should_Run_The_Designer_Of_The_Named_Environment() {
		// Arrange
		CreateSubAgentArgs args = CreateArgs();
		_designer.Create(args).Returns(new SubAgentResult(true));

		// Act
		SubAgentResult result = new CreateSubAgentTool(_resolver).CreateSubAgent(args);

		// Assert
		result.Success.Should().BeTrue(because: "the designer's answer is returned as is");
		_resolver.Received(1).Resolve<ISubAgentDesigner>(Arg.Is<EnvironmentOptions>(options => options.Environment == "dev"));
	}

	[TestCase("sub-agent-code", "code")]
	[TestCase("packageName", "package-name")]
	[TestCase("environment", "environment-name")]
	[Description("A guessed argument name is refused with the canonical one before any environment is touched.")]
	public void CreateSubAgent_Should_Hint_The_Canonical_Argument(string guessed, string canonical) {
		// Arrange
		CreateSubAgentArgs args = CreateArgs() with {
			ExtensionData = new Dictionary<string, JsonElement> { [guessed] = JsonSerializer.SerializeToElement("x") }
		};

		// Act
		SubAgentResult result = new CreateSubAgentTool(_resolver).CreateSubAgent(args);

		// Assert
		result.Success.Should().BeFalse(because: "a misspelled argument would otherwise be dropped silently");
		result.Error.Should().Contain($"'{guessed}' -> '{canonical}'", because: "the refusal names the argument to use");
		_resolver.DidNotReceiveWithAnyArgs().Resolve<ISubAgentDesigner>(default);
	}

	[Test]
	[Description("modify-sub-agent without an environment, or with a designer that throws, answers a failure with the redacted message.")]
	public void ModifySubAgent_Should_Answer_Failures() {
		// Arrange
		_designer.Modify(Arg.Any<ModifySubAgentArgs>()).Throws(new InvalidOperationException("The platform refused to save the Sub-agent: boom"));
		var tool = new ModifySubAgentTool(_resolver);

		// Act
		SubAgentResult missing = tool.ModifySubAgent(new ModifySubAgentArgs(" ", "UsrX", Prompt: "x"));
		SubAgentResult failed = tool.ModifySubAgent(new ModifySubAgentArgs("dev", "UsrX", Prompt: "x"));

		// Assert
		missing.Error.Should().Contain("environment-name is required", because: "the environment is required");
		failed.Success.Should().BeFalse(because: "the designer failed");
		failed.Error.Should().Contain("refused to save", because: "the designer's message reaches the agent");
	}

	[TestCase(CreateSubAgentTool.ToolName, new[] { "environment-name", "package-name", "code", "caption", "prompt", "description" })]
	[TestCase(ModifySubAgentTool.ToolName, new[] { "environment-name", "code" })]
	[Description("The Sub-agent tools have curated contracts with the required arguments, the result fields and an example.")]
	public void ToolContract_Should_Describe_The_SubAgent_Tools(string toolName, string[] required) {
		// Arrange
		var tool = new ToolContractGetTool();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		result.Success.Should().BeTrue(because: "the long-tail tool is reachable only through its contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().BeEquivalentTo(required, because: "only these arguments are required");
		contract.InputSchema.Properties.Select(property => property.Name).Should().Contain(
			["status", "inputs", "outputs", "culture"], because: "the contract lists every argument the tool accepts");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["sub-agent", "replacement", "callers", "notices"], because: "an agent reads the result from these fields");
		contract.Examples.Should().ContainSingle(because: "the contract shows one call");
	}
}
