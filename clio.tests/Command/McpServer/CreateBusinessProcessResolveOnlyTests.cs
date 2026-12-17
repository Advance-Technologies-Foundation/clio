using System;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Tests.Common;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// create-business-process resolve-only: every check the build runs before its one write, and no write. A host
/// that checks a call before showing it to the user (APD-19977) gets the same refusal the real call would give.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class CreateBusinessProcessResolveOnlyTests {

	private const string Env = "sandbox";
	private const string ValidDescriptor =
		"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[],\"flows\":[]}";

	#region Key check: the levels outside elements[]

	[TestCase("{\"name\":\"P\",\"processName\":\"P\"}", "'processName' is not a key of the descriptor")]
	[TestCase("{\"name\":\"P\",\"flows\":[{\"source\":\"a\",\"to\":\"b\"}]}", "'flows[0].to' is not a key of the 'flows' block")]
	[TestCase("{\"name\":\"P\",\"parameters\":[{\"name\":\"X\",\"dataValueType\":\"Text\"}]}", "'parameters[0].dataValueType' is not a key")]
	[TestCase("{\"name\":\"P\",\"parameters\":[{\"name\":\"X\",\"itemProperties\":[{\"name\":\"Y\",\"kind\":\"Text\"}]}]}", "'parameters[0].itemProperties[0].kind' is not a key")]
	[TestCase("{\"name\":\"P\",\"mappings\":[{\"elementName\":\"a\",\"parameter\":\"b\"}]}", "'mappings[0].parameter' is not a key of the 'mappings' block")]
	[TestCase("{\"name\":\"P\",\"usings\":[{\"namespace\":\"System\",\"as\":\"S\"}]}", "'usings[0].as' is not a key of the 'usings' block")]
	[TestCase("{\"name\":\"P\",\"parameters\":[{\"name\":\"X\",\"sourceElement\":\"ReadData1\"}]}", "bind it with a mapping")]
	[Description("A key the server's build request does not declare is refused before sending at every level of the descriptor, not only inside elements[].")]
	public void KeyCheck_Should_Refuse_An_Undeclared_Key_Outside_The_Elements(string descriptor, string expected) {
		// Act
		ProcessBlockKeyCheckResult result = ProcessBlockKeyCheck.Check(JsonNode.Parse(descriptor));

		// Assert
		result.Error.Should().Contain(expected, because: "the server refuses this key, so clio must refuse it first");
	}

	[Test]
	[Description("The MCP e2e descriptors of ProcessRequestUnknownKeyE2ETests are now refused by clio before sending, with the path and the key that was meant - the hint the server's refusal used to give.")]
	public void KeyCheck_Should_Name_The_Key_That_Was_Meant_Like_The_Server() {
		// Arrange
		const string misspelledFlow = "{\"name\":\"P\",\"caption\":\"C\",\"packageName\":\"Custom\","
			+ "\"elements\":[{\"name\":\"Start1\",\"type\":\"startEvent\"},{\"name\":\"End1\",\"type\":\"endEvent\"}],"
			+ "\"flows\":[{\"source\":\"Start1\",\"target\":\"End1\",\"lable\":\"Go\"}]}";
		const string boundParameter = "{\"name\":\"P\",\"packageName\":\"Custom\",\"parameters\":[{\"name\":\"RecordName\","
			+ "\"type\":\"Text\",\"sourceElement\":\"Read1\",\"sourceElementParameter\":\"Name\"}],"
			+ "\"elements\":[{\"name\":\"Read1\",\"type\":\"readData\",\"readData\":{\"source\":\"Contact\",\"mode\":\"first\"}}]}";

		// Act
		string flowError = ProcessBlockKeyCheck.Check(JsonNode.Parse(misspelledFlow)).Error;
		string bindingError = ProcessBlockKeyCheck.Check(JsonNode.Parse(boundParameter)).Error;

		// Assert
		flowError.Should().StartWith("Nothing was sent")
			.And.Contain("'flows[0].lable' is not a key of the 'flows' block - did you mean 'label'?",
				because: "ProcessRequestUnknownKeyE2ETests asserts this exact text over the real MCP path");
		bindingError.Should().StartWith("Nothing was sent")
			.And.Contain("targetProcessParameter", because: "the binding is written as a mapping on the parameter");
	}

	[TestCase("{\"name\":\"P\",\"schemaUId\":\"00000000-0000-0000-0000-000000000001\",\"tracing\":{}}")]
	[TestCase("{\"name\":\"P\",\"flows\":[{\"source\":\"a\",\"target\":\"b\",\"name\":\"Flow1\",\"geometry\":{}}]}")]
	[TestCase("{\"name\":\"P\",\"parameters\":[{\"name\":\"X\",\"uid\":\"u\",\"isRequired\":false,\"sourceElement\":null}]}")]
	[TestCase("{\"name\":\"P\",\"parameters\":[{\"name\":\"X\",\"itemProperties\":[{\"name\":\"Y\",\"tag\":\"t\",\"sourceColumn\":null}]}]}")]
	[TestCase("{\"name\":\"P\",\"usings\":[{\"namespace\":\"System\",\"ignored\":\"no\"}]}")]
	[Description("A field describe-business-process reports and the build ignores (or one written elsewhere, sent empty) keeps a describe -> build round trip working, as the server does.")]
	public void KeyCheck_Should_Tolerate_Describe_ReadBacks_Outside_The_Elements(string descriptor) {
		// Act
		ProcessBlockKeyCheckResult result = ProcessBlockKeyCheck.Check(JsonNode.Parse(descriptor));

		// Assert
		result.Error.Should().BeNull(because: "the server ignores these read-back fields with a warning of its own");
	}

	[Test]
	[Description("Every written-elsewhere field is one describe really reports and one the write contract lacks, so the rule cannot hide a write key.")]
	public void WrittenElsewhere_Fields_Should_Be_Describe_Only_Members() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act / Assert
		ProcessBlockKeyCheck.KeySet[] sets = [.. ProcessBlockKeyCheck.All.Where(set => set.WrittenElsewhere.Count > 0)];
		sets.Should().NotBeEmpty(because: "anti-vacuity: the parameter key sets carry written-elsewhere fields");
		foreach (ProcessBlockKeyCheck.KeySet set in sets) {
			set.WrittenElsewhere.Keys.Should().BeSubsetOf(
				BundledProcessBuilderSource.DataMemberNames(archive, set.DescribeType),
				because: $"{set.DescribeType} reports each written-elsewhere field");
			set.WrittenElsewhere.Keys.Should().NotIntersectWith(set.Keys,
				because: "a key the write declares is never written elsewhere");
		}
	}

	#endregion

	#region Service: no client, no write

	[Test]
	[Description("resolve-only refuses an undeclared key exactly as the build does, and never creates a site client - nothing can be posted.")]
	public void ResolveProcess_Should_Refuse_Without_A_Site_Client() {
		// Arrange
		CreateBusinessProcessService service = CreateService(out IApplicationClientFactory factory,
			out IProcessPageFactsChecker _);
		const string descriptor = "{\"name\":\"P\",\"packageName\":\"Custom\",\"flows\":[{\"source\":\"a\",\"to\":\"b\"}]}";

		// Act
		Action resolve = () => service.ResolveProcess(Env, new CreateBusinessProcessRequest(descriptor));
		Action build = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(descriptor));

		// Assert
		string resolveError = resolve.Should().Throw<InvalidOperationException>().Which.Message;
		build.Should().Throw<InvalidOperationException>().Which.Message.Should().Be(resolveError,
			because: "a resolve-only refusal is the one the real call gives before sending");
		factory.ReceivedCalls().Should().BeEmpty(because: "a refused descriptor reaches no site client");
	}

	[Test]
	[Description("A valid descriptor passes resolve-only with its name and package, after the page check, and still no site client is created.")]
	public void ResolveProcess_Should_Run_The_Page_Check_And_Write_Nothing() {
		// Arrange
		CreateBusinessProcessService service = CreateService(out IApplicationClientFactory factory,
			out IProcessPageFactsChecker checker);

		// Act
		CreateBusinessProcessResolution resolution = service.ResolveProcess(Env,
			new CreateBusinessProcessRequest(ValidDescriptor, "Override"));

		// Assert
		resolution.Should().Be(new CreateBusinessProcessResolution("UsrSampleProcess", "Override"),
			because: "the answer names what the build would send, package override applied");
		checker.Received(1).CheckPreconfiguredPages(Env, Arg.Any<JsonNode>());
		factory.ReceivedCalls().Should().BeEmpty(because: "resolve-only never opens a client to post BuildProcess");
	}

	[Test]
	[Description("APD-20811 AC-1/AC-3: a formula body over 2048 characters is refused by resolve-only and by the build with the same message, before any site client exists.")]
	public void ResolveProcess_Should_Refuse_A_Formula_Body_Over_The_Limit_As_The_Build_Does() {
		// Arrange
		CreateBusinessProcessService service = CreateService(out IApplicationClientFactory factory,
			out IProcessPageFactsChecker _);
		string descriptor = new JsonObject {
			["name"] = "UsrP",
			["packageName"] = "Custom",
			["elements"] = new JsonArray(new JsonObject {
				["name"] = "ComposeLeadName", ["type"] = "formulaTask",
				["formula"] = new JsonObject { ["body"] = new string('x', 2282) }
			})
		}.ToJsonString();

		// Act
		Action resolve = () => service.ResolveProcess(Env, new CreateBusinessProcessRequest(descriptor));
		Action build = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(descriptor));

		// Assert
		string resolveError = resolve.Should().Throw<InvalidOperationException>().Which.Message;
		resolveError.Should().Contain("formula element 'ComposeLeadName' is 2282 characters long",
			because: "the refusal names the element and the length");
		resolveError.Should().Contain("2048", because: "the refusal names the limit");
		build.Should().Throw<InvalidOperationException>().Which.Message.Should().Be(resolveError,
			because: "resolve-only and the real build give the same answer");
		factory.ReceivedCalls().Should().BeEmpty(because: "a refused descriptor reaches no site client");
	}

	[Test]
	[Description("The key check answers before the length check: a descriptor with an undeclared key and an over-limit formula is refused for the key, in both modes.")]
	public void ResolveProcess_Should_Report_The_Key_Error_Before_The_Length() {
		// Arrange
		CreateBusinessProcessService service = CreateService(out IApplicationClientFactory factory,
			out IProcessPageFactsChecker _);
		string descriptor = new JsonObject {
			["name"] = "UsrP",
			["packageName"] = "Custom",
			["elements"] = new JsonArray(new JsonObject {
				["name"] = "ComposeLeadName", ["type"] = "formulaTask",
				["formula"] = new JsonObject { ["body"] = new string('x', 2282) }
			}),
			["flows"] = new JsonArray(new JsonObject { ["source"] = "a", ["to"] = "b" })
		}.ToJsonString();

		// Act
		Action resolve = () => service.ResolveProcess(Env, new CreateBusinessProcessRequest(descriptor));
		Action build = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(descriptor));

		// Assert
		string resolveError = resolve.Should().Throw<InvalidOperationException>().Which.Message;
		resolveError.Should().Contain("'flows[0].to' is not a key",
			because: "the key check runs first, so a misplaced key is named before any length");
		resolveError.Should().NotContain("characters long",
			because: "the length check does not run on a descriptor the key check refused");
		build.Should().Throw<InvalidOperationException>().Which.Message.Should().Be(resolveError,
			because: "both modes run the checks in the same order");
		factory.ReceivedCalls().Should().BeEmpty(because: "a refused descriptor reaches no site client");
	}

	#endregion

	#region Tool: resolve-only reaches the command and the command does not build

	[Test]
	[Description("resolve-only on the MCP tool runs the checks, never calls BuildProcess, and says nothing was written.")]
	public void Tool_ResolveOnly_Should_Not_Build() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		ICreateBusinessProcessService service = Substitute.For<ICreateBusinessProcessService>();
		service.ResolveProcess(Arg.Any<string>(), Arg.Any<CreateBusinessProcessRequest>())
			.Returns(new CreateBusinessProcessResolution("UsrSampleProcess", "Custom"));
		CreateBusinessProcessCommand command = new(service, Substitute.For<IProcessDescriber>(), ConsoleLogger.Instance);
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>()).Returns(command);
		CreateBusinessProcessTool tool = new(command, ConsoleLogger.Instance, resolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs(Env, JsonArgument.Text(ValidDescriptor), ResolveOnly: true));

		// Assert
		result.ExitCode.Should().Be(0, because: "a descriptor that passes every pre-send check resolves");
		service.Received(1).ResolveProcess(Env, Arg.Any<CreateBusinessProcessRequest>());
		service.DidNotReceive().BuildProcess(Arg.Any<string>(), Arg.Any<CreateBusinessProcessRequest>());
		string text = string.Join("\n", result.Output.Select(message => message.Value?.ToString()));
		text.Should().Contain("nothing was written", because: "the answer must say the process does not exist");
		text.Should().NotContain("compile", because: "the runs-as-is note describes a process that was created");
		text.Should().NotContain("passed every check", because: "the site measures some texts clio does not (APD-20811)");
		text.Should().Contain(ProcessStoredTextBound.NotCheckedNote,
			because: "AC-4/AC-5: the answer says which lengths resolve-only did not check");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("get-tool-contract lists resolve-only for create-business-process, so a host can find it.")]
	public void Contract_Should_List_ResolveOnly() {
		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([CreateBusinessProcessTool.CreateBusinessProcessToolName], "full")).Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain("resolve-only");
		contract.InputSchema.Required.Should().NotContain("resolve-only", because: "resolve-only is optional");
	}

	#endregion

	private static CreateBusinessProcessService CreateService(out IApplicationClientFactory factory,
			out IProcessPageFactsChecker checker) {
		EnvironmentSettings env = new() { Uri = "http://sandbox" };
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns(env);
		factory = Substitute.For<IApplicationClientFactory>();
		checker = Substitute.For<IProcessPageFactsChecker>();
		checker.CheckPreconfiguredPages(Env, Arg.Any<JsonNode>()).Returns(new ProcessPageCheckResult(null, []));
		return new CreateBusinessProcessService(settings, factory, Substitute.For<IServiceUrlBuilder>(), checker,
			Substitute.For<ILogger>());
	}
}
