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
	private ISubAgentReader _reader;

	[SetUp]
	public void SetUp() {
		_resolver = Substitute.For<IToolCommandResolver>();
		_designer = Substitute.For<ISubAgentDesigner>();
		_resolver.Resolve<ISubAgentDesigner>(Arg.Any<EnvironmentOptions>()).Returns(_designer);
		_reader = Substitute.For<ISubAgentReader>();
		_resolver.Resolve<ISubAgentReader>(Arg.Any<EnvironmentOptions>()).Returns(_reader);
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

	[Test]
	[Description("get-sub-agent resolves the reader for the environment named in the call, bounds the callers scan at 60 seconds and returns its answer.")]
	public void GetSubAgent_Should_Run_The_Reader_Of_The_Named_Environment() {
		// Arrange
		var args = new GetSubAgentArgs("dev", "UsrAddressSplitter");
		_reader.Get(args, Arg.Any<TimeSpan?>()).Returns(new SubAgentReadResult(true));

		// Act
		SubAgentReadResult result = new GetSubAgentTool(_resolver).GetSubAgent(args);

		// Assert
		result.Success.Should().BeTrue(because: "the reader's answer is returned as is");
		_resolver.Received(1).Resolve<ISubAgentReader>(Arg.Is<EnvironmentOptions>(options => options.Environment == "dev"));
		_reader.Received(1).Get(args, Arg.Is<TimeSpan?>(budget => budget == TimeSpan.FromSeconds(60)));
		_resolver.DidNotReceiveWithAnyArgs().Resolve<ISubAgentDesigner>(default);
	}

	[Test]
	[Description("A get-sub-agent list over the inline reply budget is cut to the Sub-agents that fit, with a notice naming how many were left out and the filters.")]
	public void GetSubAgent_Should_Cut_A_List_Over_The_Reply_Budget() {
		// Arrange
		List<SubAgentSummary> all = Enumerable.Range(0, 200)
			.Select(index => new SubAgentSummary($"UsrSubAgent{index:D3}", $"Caption {index}", "Active", "Custom", true,
				new string('d', 200), null))
			.ToList();
		var args = new GetSubAgentArgs("dev");
		_reader.Get(args, Arg.Any<TimeSpan?>()).Returns(new SubAgentReadResult(true, SubAgents: all));

		// Act
		SubAgentReadResult result = new GetSubAgentTool(_resolver).GetSubAgent(args);

		// Assert
		McpResultSize.Of(result).Should().BeLessThanOrEqualTo(McpResultSize.InlineReplyBudgetBytes,
			because: "a larger reply is written to a file and read back in pieces");
		result.SubAgents.Should().NotBeEmpty(because: "the Sub-agents that fit are still listed");
		result.SubAgents.Should().Equal(all.Take(result.SubAgents.Count),
			because: "the list keeps its order and is cut at the end");
		int left = all.Count - result.SubAgents.Count;
		result.Notices.Should().ContainSingle(because: "the cut is announced")
			.Which.Should().Contain($"{left} of the 200 Sub-agents are not listed", because: "the notice counts what was left out")
			.And.Contain("search, package-name or status", because: "the notice says how to narrow the list");
	}

	[Test]
	[Description("A get-sub-agent list within the reply budget and a single Sub-agent are returned unchanged.")]
	public void GetSubAgent_Should_Not_Cut_A_Reply_That_Fits() {
		// Arrange
		var list = new SubAgentReadResult(true, SubAgents: [new SubAgentSummary("UsrA", "A", "Active", "Custom", true, "d", null)]);
		var one = new SubAgentReadResult(true, SubAgent: new SubAgentDetails("UsrA", Guid.Empty.ToString(), "Custom", true,
			"A", "Active", "Workflows", "d", new string('p', 30_000), [], [], null));
		_reader.Get(Arg.Is<GetSubAgentArgs>(item => item.Code == null), Arg.Any<TimeSpan?>()).Returns(list);
		_reader.Get(Arg.Is<GetSubAgentArgs>(item => item.Code == "UsrA"), Arg.Any<TimeSpan?>()).Returns(one);
		var tool = new GetSubAgentTool(_resolver);

		// Act
		SubAgentReadResult listed = tool.GetSubAgent(new GetSubAgentArgs("dev"));
		SubAgentReadResult read = tool.GetSubAgent(new GetSubAgentArgs("dev", "UsrA"));

		// Assert
		listed.Should().BeSameAs(list, because: "a list that fits is not touched");
		read.Should().BeSameAs(one, because: "one Sub-agent is never cut: modify-sub-agent replaces its prompt whole");
	}

	[Test]
	[Description("get-sub-agent refuses a guessed argument name and answers a reader failure with the redacted message.")]
	public void GetSubAgent_Should_Answer_Refusals_And_Failures() {
		// Arrange
		_reader.Get(Arg.Any<GetSubAgentArgs>(), Arg.Any<TimeSpan?>()).Throws(new InvalidOperationException("The platform refused the read: boom"));
		var tool = new GetSubAgentTool(_resolver);
		var guessed = new GetSubAgentArgs("dev") {
			ExtensionData = new Dictionary<string, JsonElement> { ["subAgentCode"] = JsonSerializer.SerializeToElement("x") }
		};

		// Act
		SubAgentReadResult refused = tool.GetSubAgent(guessed);
		SubAgentReadResult failed = tool.GetSubAgent(new GetSubAgentArgs("dev", "UsrX"));

		// Assert
		refused.Success.Should().BeFalse(because: "a misspelled argument would otherwise be dropped silently");
		refused.Error.Should().Contain("'subAgentCode' -> 'code'", because: "the refusal names the argument to use");
		failed.Success.Should().BeFalse(because: "the reader failed");
		failed.Error.Should().Contain("refused the read", because: "the reader's message reaches the agent");
	}

	[Test]
	[Description("get-sub-agent has a curated contract: only the environment is required, the filters are listed, and the result names one Sub-agent or a list.")]
	public void ToolContract_Should_Describe_GetSubAgent() {
		// Arrange
		var tool = new ToolContractGetTool();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([GetSubAgentTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(because: "the long-tail tool is reachable only through its contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().BeEquivalentTo(["environment-name"], because: "a call without code lists");
		contract.InputSchema.Properties.Select(property => property.Name).Should().Contain(
			["code", "search", "package-name", "status"], because: "the contract lists every argument the tool accepts");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["sub-agent", "sub-agents", "notices"], because: "an agent reads the result from these fields");
	}
}
