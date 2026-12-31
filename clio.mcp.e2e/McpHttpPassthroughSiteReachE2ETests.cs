using System.Text.Json;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Credential passthrough through the real <c>clio mcp-http</c> process: the credentials travel in the HTTP header, and
/// the tool has to reach the site they belong to. Two loopback stand-ins listen, the request's site and one registered
/// as the active environment, so a tool that falls back to the registration is caught by the request it sends there.
/// </summary>
/// <remarks>
/// One tool of each family that used to need a registered environment. The unit test over all tools,
/// <c>PassthroughSiteReachTests</c>, covers the rest without the HTTP layer.
/// </remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
// [AllureNUnit] is intentionally omitted, as in McpHttpHybridSessionModeE2ETests: its synchronization context deadlocks
// the disposal of the real child HTTP process.
[AllureFeature("mcp-http credential passthrough")]
[NonParallelizable]
public sealed class McpHttpPassthroughSiteReachE2ETests {

	private const string PlatformApiKey = "e2e-platform-key";
	private const string RegisteredName = "registered";
	private const string MixedInputRejectionMarker = "not accepted when credential passthrough is enabled";

	private CreatioSiteStub _requestSite = null!;
	private CreatioSiteStub _registeredSite = null!;
	private McpHttpServerSession _server = null!;
	private string _home = null!;

	[OneTimeSetUp]
	public async Task StartServerAsync() {
		_requestSite = new CreatioSiteStub();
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
		_server = await McpHttpServerSession.StartAsync(settings, PlatformApiKey, cts.Token);
	}

	[OneTimeTearDown]
	public async Task StopServerAsync() {
		if (_server is not null) {
			await _server.DisposeAsync();
		}
		_requestSite?.Dispose();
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
	}

	[TestCaseSource(nameof(Tools))]
	[AllureTag("mcp-http")]
	[AllureName("A tool works on the site of the credential header")]
	[Description("Over the real mcp-http process a tool that used to need a registered environment signs in to the site of the X-Integration-Credentials header as the header's user, and never to the registered active environment.")]
	public async Task ToolCall_ShouldReachTheSiteOfTheHeader_WhenNoEnvironmentIsNamed(string toolName, string arguments) {
		// Arrange
		string user = $"user-of-{toolName}";
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await using McpClient client = await ConnectAsync(user, cts.Token);

		// Act
		string answer = await CallAsync(client, toolName, Parse(arguments), cts.Token);

		// Assert
		_registeredSite.TakeRequests().Should().BeEmpty(
			because: $"the header names another site than the active environment; the tool answered: {answer}");
		_requestSite.TakeRequests().Should().Contain(request => request.User == user && !request.Path.Contains("AuthService"),
			because: $"the tool has to do its work there, signed in as the header's user; it answered: {answer}");
	}

	[TestCaseSource(nameof(Tools))]
	[AllureTag("mcp-http")]
	[AllureName("A tool refuses an environment name beside the credential header")]
	[Description("Over the real mcp-http process a call that brings credentials and names a registered environment as well is refused, and neither site is contacted.")]
	public async Task ToolCall_ShouldContactNobody_WhenAnEnvironmentIsNamedBesideTheHeader(string toolName, string arguments) {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await using McpClient client = await ConnectAsync("mixed-input-user", cts.Token);
		Dictionary<string, object?> named = Parse(arguments);
		named["environment-name"] = RegisteredName;

		// Act
		string answer = await CallAsync(client, toolName, named, cts.Token);

		// Assert
		answer.Should().Contain(MixedInputRejectionMarker, because: "the caller has to learn which of the two inputs to drop");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "credentials for one site must not open another");
		_requestSite.TakeRequests().Should().BeEmpty(because: "the call is refused before anything is sent");
	}

	[TestCase(FsmModeTool.SetFsmModeToolName, """{"mode":"on"}""")]
	[TestCase(UploadFileTool.ToolName,
		"""{"file":"/etc/hosts","entity":"ContactFile","parent-column":"Contact","parent-id":"11111111-1111-1111-1111-111111111111"}""")]
	[AllureTag("mcp-http")]
	[AllureName("A tool that works on the clio host refuses the credential header")]
	[Description("Over the real mcp-http process a tool that works on an installation or a file of the clio host answers a request with its own credentials with the uniform refusal, and neither site is contacted.")]
	public async Task ToolCall_ShouldBeRefused_WhenTheToolWorksOnTheHostOfClio(string toolName, string arguments) {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await using McpClient client = await ConnectAsync("host-tool-user", cts.Token);

		// Act
		string answer = await CallAsync(client, toolName, Parse(arguments), cts.Token);

		// Assert
		answer.Should().Contain($"Tool '{toolName}' is not supported under credential passthrough",
			because: "the header says whose site this is and nothing about the machine clio runs on");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "the refusal must not fall back to the active environment");
		_requestSite.TakeRequests().Should().BeEmpty(because: "the call is refused before anything is sent");
	}

	private async Task<McpClient> ConnectAsync(string user, CancellationToken cancellationToken) =>
		await _server.ConnectAsync(PlatformApiKey, McpHttpServerSession.EncodeLoginPasswordCredentials(
			_requestSite.Url, user, "request-password", isNetCore: true), cancellationToken);

	private static async Task<string> CallAsync(McpClient client, string toolName, Dictionary<string, object?> arguments,
		CancellationToken cancellationToken) {
		CallToolResult result = await client.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = toolName, ["args"] = arguments },
			cancellationToken: cancellationToken);
		return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
	}

	private static Dictionary<string, object?> Parse(string arguments) =>
		JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments)!;
}
