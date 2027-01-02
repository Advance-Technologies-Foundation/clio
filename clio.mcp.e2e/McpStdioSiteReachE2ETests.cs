using System.Text.Json;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Calls that bring their own credentials to the real <c>clio mcp-server</c> process: the tool has to reach the site they
/// belong to. Two loopback stand-ins listen, the call's site and one registered as the active environment, so a tool that
/// falls back to the registration is caught by the request it sends there.
/// </summary>
/// <remarks>
/// One tool of each family that used to need a registered environment. The unit test over all tools,
/// <c>PassthroughSiteReachTests</c>, covers the rest without the process.
/// </remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("mcp-server call credentials")]
[NonParallelizable]
public sealed class McpStdioSiteReachE2ETests {

	private const string RegisteredName = "registered";
	private const string MixedInputRejectionMarker = "not accepted when credential passthrough is enabled";

	private CreatioSiteStub _callSite = null!;
	private CreatioSiteStub _registeredSite = null!;
	private McpServerSession _clio = null!;
	private string _home = null!;

	[OneTimeSetUp]
	public async Task StartServerAsync() {
		_callSite = new CreatioSiteStub();
		_registeredSite = new CreatioSiteStub();
		_home = Directory.CreateTempSubdirectory("clio-passthrough-e2e-").FullName;
		await File.WriteAllTextAsync(Path.Combine(_home, "appsettings.json"), JsonSerializer.Serialize(new {
			ActiveEnvironmentKey = RegisteredName,
			Autoupdate = false,
			Environments = new Dictionary<string, object> {
				[RegisteredName] = new {
					Uri = _registeredSite.Url, Login = "registered-user", Password = "registered-password", IsNetCore = true
				}
			}
		}));
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = _home;
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(2));
		_clio = await McpServerSession.StartAsync(settings, cts.Token);
	}

	[OneTimeTearDown]
	public async Task StopServerAsync() {
		if (_clio is not null) {
			await _clio.DisposeAsync();
		}
		_callSite?.Dispose();
		_registeredSite?.Dispose();
		if (_home is not null) {
			Directory.Delete(_home, recursive: true);
		}
	}

	private static IEnumerable<TestCaseData> Tools() {
		yield return new TestCaseData(CreatePackageTool.CreatePackageToolName, """{"package-name":"UsrNew"}""");
		yield return new TestCaseData(ListUserTasksTool.ListUserTasksToolName, "{}");
		yield return new TestCaseData(CreateBusinessProcessTool.CreateBusinessProcessToolName, """
			{"descriptor":{"name":"UsrProbe","caption":"UsrProbe","packageName":"UsrProbe",
			"elements":[{"name":"start","type":"startEvent"},{"name":"end","type":"endEvent"}],
			"flows":[{"source":"start","target":"end"}]}}
			""");
		yield return new TestCaseData(ExecuteSqlScriptTool.ToolName, """{"script":"select 1"}""");
		yield return new TestCaseData(ListThemesTool.ToolName, "{}");
		yield return new TestCaseData(ODataReadTool.ToolName, """{"entity":"Contact"}""");
		yield return new TestCaseData(ApplicationGetListTool.ApplicationGetListToolName, "{}");
		yield return new TestCaseData(ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
			"""{"application-code":"UsrProbe","caption":"UsrProbe"}""");
		yield return new TestCaseData(GetUserCultureTool.ToolName, "{}");
	}

	[TestCaseSource(nameof(Tools))]
	[AllureName("A tool works on the site of the credentials")]
	[Description("Over the real mcp-server process a tool that used to need a registered environment signs in to the site of the call's credentials as their user, and never to the registered active environment.")]
	public async Task ToolCall_ShouldReachTheSiteOfTheCredentials_WhenNoEnvironmentIsNamed(string toolName, string arguments) {
		// Arrange
		string user = $"user-of-{toolName}";
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));

		// Act
		string answer = await CallAsync(user, toolName, Parse(arguments), cts.Token);

		// Assert
		_registeredSite.TakeRequests().Should().BeEmpty(
			because: $"the credentials name another site than the active environment; the tool answered: {answer}");
		_callSite.TakeRequests().Should().Contain(request => request.User == user && !request.Path.Contains("AuthService"),
			because: $"the tool has to do its work there, signed in as the user of the call; it answered: {answer}");
	}

	[TestCaseSource(nameof(Tools))]
	[AllureName("A tool refuses an environment name beside the credentials")]
	[Description("Over the real mcp-server process a call that brings credentials and names a registered environment as well is refused, and neither site is contacted.")]
	public async Task ToolCall_ShouldContactNobody_WhenAnEnvironmentIsNamedBesideTheCredentials(string toolName, string arguments) {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		Dictionary<string, object?> named = Parse(arguments);
		named["environment-name"] = RegisteredName;

		// Act
		string answer = await CallAsync("mixed-input-user", toolName, named, cts.Token);

		// Assert
		answer.Should().Contain(MixedInputRejectionMarker, because: "the caller has to learn which of the two inputs to drop");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "credentials for one site must not open another");
		_callSite.TakeRequests().Should().BeEmpty(because: "the call is refused before anything is sent");
	}

	[TestCase(FsmModeTool.SetFsmModeToolName, """{"mode":"on"}""")]
	[TestCase(LinkFromRepositoryTool.LinkFromRepositoryUnlockedToolName, """{"repoPath":"/no/such/repository"}""")]
	[TestCase(LinkFromRepositoryTool.LinkFromRepositoryUnlockedToolName,
		"""{"repoPath":"/no/such/repository","environmentName":"registered"}""")]
	[AllureName("A tool that needs a registered environment refuses credentials")]
	[Description("Over the real mcp-server process a tool that works on an installation only a registered environment describes answers a call with its own credentials with the uniform refusal, also when the call names one, and neither site is contacted.")]
	public async Task ToolCall_ShouldBeRefused_WhenOnlyARegisteredEnvironmentWillDo(string toolName, string arguments) {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));

		// Act
		string answer = await CallAsync("installation-user", toolName, Parse(arguments), cts.Token);

		// Assert
		answer.Should().Contain($"Tool '{toolName}' is not supported under credential passthrough",
			because: "the credentials say whose site this is and nothing about an installation on this machine");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "the refusal must not fall back to the active environment");
		_callSite.TakeRequests().Should().BeEmpty(because: "the call is refused before anything is sent");
	}

	private async Task<string> CallAsync(string user, string toolName, Dictionary<string, object?> arguments,
		CancellationToken cancellationToken) {
		CallToolResult result = await _clio.Client.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = toolName, ["args"] = arguments },
			options: new RequestOptions { Meta = CallCredentialsMeta.Of(_callSite.Url, user, "call-password") },
			cancellationToken: cancellationToken);
		return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
	}

	private static Dictionary<string, object?> Parse(string arguments) =>
		JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments)!;
}
