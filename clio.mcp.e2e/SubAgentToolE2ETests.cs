using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.SubAgentDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// create-sub-agent, modify-sub-agent and get-sub-agent through the real clio MCP server (long-tail tools). The
/// writing test creates one Sub-agent with a unique code in Custom, reads it, changes it, deactivates it and deletes
/// it; the refusal and list tests write nothing.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("sub-agent")]
[NonParallelizable]
public sealed class SubAgentToolE2ETests : McpContractFixtureBase {

	private const string CreateToolName = CreateSubAgentTool.ToolName;
	private const string ModifyToolName = ModifySubAgentTool.ToolName;
	private const string GetToolName = GetSubAgentTool.ToolName;
	private const string Package = "Custom";

	[Test]
	[AllureTag(CreateToolName)]
	[AllureName("create-sub-agent refuses a bad code, an ambiguous type, a reserved name, a long caption and a product package before writing")]
	[AllureDescription("Sends five invalid creates and verifies each is refused with its reason and that no schema of that code exists afterwards.")]
	[Description("Sends five invalid creates and verifies each is refused with its reason and that no schema of that code exists afterwards.")]
	public async Task CreateSubAgent_Should_Refuse_Before_Writing() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);
		string code = NewCode();

		// Act
		SubAgentResult noPrefix = await AllureApi.Step("Create with a code without the prefix",
			() => CreateAsync(arrangeContext, code[3..], Package, []));
		SubAgentResult bareText = await AllureApi.Step("Create with a bare Text input",
			() => CreateAsync(arrangeContext, code, Package, [Parameter("Address", "Text")]));
		SubAgentResult reserved = await AllureApi.Step("Create with an output the Call Creatio.ai element already has",
			() => CreateAsync(arrangeContext, code, Package, [], [Parameter("ExecutionStatus", "LongText")]));
		SubAgentResult longCaption = await AllureApi.Step("Create with a caption longer than 250 characters",
			() => CreateAsync(arrangeContext, code, Package, [], caption: new string('a', 251)));
		SubAgentResult product = await AllureApi.Step("Create in a Creatio-maintained package",
			() => CreateAsync(arrangeContext, code, "CrtCopilot", []));
		SubAgentResult modifyUnknown = await AllureApi.Step("Change a code nobody uses",
			() => ModifyAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = code, ["prompt"] = "x" }));

		// Assert
		AllureApi.Step("Assert each refusal names its reason", () => {
			noPrefix.Success.Should().BeFalse(because: "the code has no schema-name prefix");
			noPrefix.Error.Should().Contain("prefix", because: "the refusal names the prefix rule");
			bareText.Error.Should().Contain("ambiguous", because: "a bare Text has two meanings");
			reserved.Error.Should().Contain("'ExecutionStatus' is reserved",
				because: "a process could not call a Sub-agent with a parameter the element already has");
			longCaption.Error.Should().Contain("251 characters long",
				because: "the platform cannot store the caption and would leave its rights rows behind");
			product.Error.Should().Contain("CrtCopilot", because: "the refusal names the package that is not writable");
			modifyUnknown.Error.Should().Contain("create-sub-agent", because: "an unknown code points to create");
		});
		AllureApi.Step("Assert nothing was written", () =>
			new[] { noPrefix, bareText, reserved, longCaption, product }.Should().OnlyContain(result => result.SubAgent == null,
				because: "every check runs before the first designer call"));
	}

	[Test]
	[AllureTag(GetToolName)]
	[AllureName("get-sub-agent lists Workflows Sub-agents and refuses a code that is none")]
	[AllureDescription("Lists the Sub-agents, filters them by status, and verifies an unknown code and an unknown status are refused; nothing is written.")]
	[Description("Lists the Sub-agents, filters them by status, and verifies an unknown code and an unknown status are refused; nothing is written.")]
	public async Task GetSubAgent_Should_List_And_Refuse() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);

		// Act
		SubAgentReadResult all = await AllureApi.Step("List every Workflows Sub-agent",
			() => GetAsync(arrangeContext, []));
		SubAgentReadResult active = await AllureApi.Step("List the Active ones",
			() => GetAsync(arrangeContext, new Dictionary<string, object?> { ["status"] = "Active" }));
		SubAgentReadResult unknown = await AllureApi.Step("Read a code nobody uses",
			() => GetAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = NewCode() }));
		SubAgentReadResult badStatus = await AllureApi.Step("List with a status that does not exist",
			() => GetAsync(arrangeContext, new Dictionary<string, object?> { ["status"] = "Published" }));

		// Assert
		AllureApi.Step("Assert the lists", () => {
			all.Success.Should().BeTrue(because: $"the list is read through DataService: {all.Error}");
			all.SubAgents.Should().NotBeNull(because: "a call without code lists");
			all.SubAgents!.Select(item => item.Code).Should().BeInAscendingOrder(StringComparer.OrdinalIgnoreCase,
				because: "the list is sorted by code");
			all.SubAgents.Should().OnlyContain(item => !string.IsNullOrEmpty(item.Code) && item.Status != null,
				because: "every listed Sub-agent has a code and a status");
			active.SubAgents.Should().OnlyContain(item => item.Status == "Active", because: "the status filter applies");
			active.SubAgents!.Count.Should().BeLessThanOrEqualTo(all.SubAgents.Count, because: "a filter only narrows");
		});
		AllureApi.Step("Assert the refusals", () => {
			unknown.Success.Should().BeFalse(because: "no Sub-agent has the code");
			unknown.Error.Should().Contain("No Sub-agent has the code", because: "the refusal says the code is unknown");
			badStatus.Error.Should().Contain("Active, InDevelopment, Deactivated", because: "the refusal lists the statuses");
		});
	}

	[Test]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(GetToolName)]
	[AllureName("create-sub-agent creates a Workflows Sub-agent that modify-sub-agent changes and deactivates")]
	[AllureDescription("Creates a Sub-agent in Custom, checks the read-back, refuses a second one with the same caption, changes the prompt, adds an input keeping the stored ones, reads it with its callers, removes an input, deactivates it and deletes it.")]
	[Description("Creates a Sub-agent in Custom, checks the read-back, refuses a second one with the same caption, changes the prompt, adds an input keeping the stored ones, reads it with its callers, removes an input, deactivates it and deletes it.")]
	public async Task SubAgent_Should_Be_Created_Changed_And_Deactivated() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = NewCode();
		string caption = $"clio e2e {code}";
		try {
			// Act
			SubAgentResult created = await AllureApi.Step("Create the Sub-agent",
				() => CreateAsync(arrangeContext, code, Package,
					[Parameter("FullAddress", "MaxSizeText"), Parameter("Rows", "CompositeObjectList")],
					[Parameter("Zip", "LongText")], caption));
			SubAgentResult duplicate = await AllureApi.Step("Create another one with the same caption",
				() => CreateAsync(arrangeContext, NewCode(), Package, [], caption: "  " + caption.ToUpperInvariant()));
			SubAgentResult prompted = await AllureApi.Step("Change the prompt only",
				() => ModifyAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = code, ["prompt"] = "New prompt" }));
			SubAgentResult extended = await AllureApi.Step("Add an input and keep the stored ones",
				() => ModifyAsync(arrangeContext, new Dictionary<string, object?> {
					["code"] = code,
					["inputs"] = new object[] {
						new Dictionary<string, object?> { ["name"] = "FullAddress" },
						new Dictionary<string, object?> { ["name"] = "Rows" },
						new Dictionary<string, object?> { ["name"] = "Country", ["type"] = "Text (500 characters)" }
					}
				}));
			SubAgentReadResult read = await AllureApi.Step("Read the changed Sub-agent",
				() => GetAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = code }));
			SubAgentReadResult found = await AllureApi.Step("Find it by its caption",
				() => GetAsync(arrangeContext, new Dictionary<string, object?> {
					["search"] = caption.ToUpperInvariant(), ["package-name"] = Package
				}));
			SubAgentResult reduced = await AllureApi.Step("Leave an input out of the list",
				() => ModifyAsync(arrangeContext, new Dictionary<string, object?> {
					["code"] = code,
					["inputs"] = new object[] {
						new Dictionary<string, object?> { ["name"] = "FullAddress" },
						new Dictionary<string, object?> { ["name"] = "Country" }
					}
				}));
			SubAgentResult deactivated = await AllureApi.Step("Deactivate the Sub-agent",
				() => ModifyAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["status"] = "Deactivated" }));

			// Assert
			AllureApi.Step("Assert the create read back a Workflows Sub-agent", () => {
				created.Success.Should().BeTrue(because: $"the create is valid: {created.Error}");
				created.SubAgent!.Code.Should().Be(code, because: "the code is the one requested");
				created.SubAgent.Mode.Should().Be("Workflows", because: "the tool creates Workflows Sub-agents only");
				created.SubAgent.Status.Should().Be("Active", because: "Active is the default status");
				created.SubAgent.Package.Should().Be(Package, because: "the Sub-agent is in the package requested");
				created.SubAgent.Inputs.Select(input => input.Type).Should().Equal(["MaxSizeText", "CompositeObjectList"],
					because: "the input types read back as sent");
				created.Notices.Should().BeNull(because: "the element's Sub-agent list still loads");
			});
			AllureApi.Step("Assert the duplicate caption is refused", () =>
				duplicate.Error.Should().Contain(code, because: "the refusal names the Sub-agent that has the caption"));
			AllureApi.Step("Assert the prompt change kept the rest", () => {
				prompted.Success.Should().BeTrue(because: $"the change is valid: {prompted.Error}");
				prompted.SubAgent!.Caption.Should().Be(caption, because: "the caption was not sent");
				prompted.SubAgent.Inputs.Should().HaveCount(2, because: "the inputs were not sent");
				prompted.Callers.Should().BeNull(because: "a prompt change does not affect the callers");
			});
			AllureApi.Step("Assert the new input was added and callers were scanned", () => {
				extended.Success.Should().BeTrue(because: $"the change is valid: {extended.Error}");
				extended.SubAgent!.Inputs.Select(input => input.Name).Should().Equal(["FullAddress", "Rows", "Country"],
					because: "listed inputs stay and the new one is added");
				extended.Callers.Should().NotBeNull(because: "a changed input set lists the callers");
			});
			AllureApi.Step("Assert get-sub-agent reads what was saved", () => {
				read.Success.Should().BeTrue(because: $"the Sub-agent exists: {read.Error}");
				read.SubAgent!.Prompt.Should().Be("New prompt", because: "the read shows the prompt in effect");
				read.SubAgent.Writable.Should().BeTrue(because: "Custom is writable");
				read.SubAgent.Caption.Should().Be(caption, because: "the read shows the caption the create saved");
				read.SubAgent.Description.Should().Be("clio e2e Sub-agent.",
					because: "the read shows the description modify-sub-agent would replace whole");
				read.SubAgent.Inputs.Select(input => $"{input.Name}:{input.Type}").Should().Equal(
					["FullAddress:MaxSizeText", "Rows:CompositeObjectList", "Country:LongText"],
					because: "the read shows every stored input with its type");
				read.SubAgent.Outputs.Select(output => output.Name).Should().Equal(["Zip"],
					because: "the outputs were not changed");
				read.Callers.Should().NotBeNull(because: "a read by code lists the callers before a change");
				read.Notices.Should().Contain(notice => notice.Contains("Freedom UI pages"),
					because: "the read says what the callers scan does not cover");
				found.SubAgents.Should().ContainSingle(item => item.Code == code,
					because: "the search matches the caption, case ignored, in the package named");
				found.SubAgents.Single(item => item.Code == code).Inputs.Select(input => input.Name)
					.Should().Equal(["FullAddress", "Rows", "Country"], because: "the list shows each Sub-agent's inputs");
			});
			AllureApi.Step("Assert the input left out is named", () => {
				reduced.Success.Should().BeTrue(because: $"the change is valid: {reduced.Error}");
				reduced.Notices.Should().Contain(notice => notice.Contains("input 'Rows'"),
					because: "the user learns which input the list removed");
			});
			AllureApi.Step("Assert the deactivation", () => {
				deactivated.SubAgent!.Status.Should().Be("Deactivated", because: "the status was changed");
				deactivated.Callers.Should().NotBeNull(because: "a deactivation lists the callers");
			});
		} finally {
			await DeleteAsync(arrangeContext, code);
		}
	}

	private static string NewCode() => $"UsrClioE2eSa{Guid.NewGuid():N}"[..28];

	private static Dictionary<string, object?> Parameter(string name, string type) =>
		new() { ["name"] = name, ["type"] = type };

	private static Task<SubAgentResult> CreateAsync(ArrangeContext arrangeContext, string code, string package,
		object[] inputs, object[]? outputs = null, string? caption = null) =>
		CallAsync(arrangeContext, CreateToolName, new Dictionary<string, object?> {
			["package-name"] = package, ["code"] = code, ["caption"] = caption ?? $"clio e2e {code}",
			["prompt"] = "Split [#FullAddress#] into zip code and city.", ["description"] = "clio e2e Sub-agent.",
			["inputs"] = inputs, ["outputs"] = outputs ?? []
		});

	private static Task<SubAgentResult> ModifyAsync(ArrangeContext arrangeContext, Dictionary<string, object?> args) =>
		CallAsync(arrangeContext, ModifyToolName, args);

	private static Task<SubAgentReadResult> GetAsync(ArrangeContext arrangeContext, Dictionary<string, object?> args) =>
		CallAsync<SubAgentReadResult>(arrangeContext, GetToolName, args);

	private static Task<SubAgentResult> CallAsync(ArrangeContext arrangeContext, string toolName,
		Dictionary<string, object?> args) =>
		CallAsync<SubAgentResult>(arrangeContext, toolName, args);

	private static async Task<TResult> CallAsync<TResult>(ArrangeContext arrangeContext, string toolName,
		Dictionary<string, object?> args) {
		args["environment-name"] = arrangeContext.EnvironmentName;
		IReadOnlyCollection<string> toolNames =
			await arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token);
		toolNames.Should().Contain(toolName, because: $"the {toolName} tool must be discoverable on the lazy surface");
		CallToolResult result = await arrangeContext.Session.CallToolAsync(toolName,
			new Dictionary<string, object?> { ["args"] = args }, arrangeContext.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(because: "a refusal is a structured result, not a transport error");
		return EntitySchemaStructuredResultParser.Extract<TResult>(result);
	}

	/// <summary>Deletes the scratch Sub-agent; a Sub-agent that cannot be deleted is left Deactivated.</summary>
	private static async Task DeleteAsync(ArrangeContext arrangeContext, string code) {
		await ModifyAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = code, ["status"] = "Deactivated" });
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(arrangeContext.Settings,
			["delete-schema", code, "--remote", "-e", arrangeContext.EnvironmentName!],
			cancellationToken: CancellationToken.None);
		TestContext.Progress.WriteLine(
			$"Deleting the scratch Sub-agent {code}: exit {result.ExitCode} {result.StandardOutput}{result.StandardError}");
	}

	private async Task<ArrangeContext> ArrangeAsync(bool requireDestructiveOptIn) {
		McpE2ESettings settings = TestConfiguration.Load();
		if (requireDestructiveOptIn && !settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run the writing Sub-agent MCP end-to-end tests.");
		}
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(10));
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"Configure McpE2E:Sandbox:EnvironmentName to run Sub-agent MCP E2E tests.");
		return new ArrangeContext(Session, cancellationTokenSource, environmentName, settings);
	}

	private new sealed record ArrangeContext(
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource,
		string? EnvironmentName,
		McpE2ESettings Settings) : IAsyncDisposable {
		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}
}
