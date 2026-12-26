using System.Text.Json;
using System.Linq;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Common;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("reg-web-app")]
[NonParallelizable]
public sealed class RegWebAppToolE2ETests {
	private const string ToolName = "reg-web-app";

	[Test]
	[AllureTag(ToolName)]
	[AllureName("reg-web-app auto-detects .NET Framework when only the /0 SelectQuery route is valid")]
	[AllureDescription("Starts the real clio MCP server with isolated settings, invokes reg-web-app and verifies that the stored environment has IsNetCore=false when only the framework DataService route succeeds.")]
	[Description("Auto-detects the .NET Framework runtime through MCP registration and persists IsNetCore=false in the clio settings file.")]
	public async Task RegisterWebApp_Should_Persist_Framework_Runtime_When_AutoDetection_Finds_Framework_Route() {
		(McpE2ESettings settings, TemporaryClioSettingsOverride settingsOverride) = ArrangeIsolatedClio();
		using TemporaryClioSettingsOverride _ = settingsOverride;
		await using RuntimeDetectionStubServer stubServer = RuntimeDetectionStubServer.Start(
			new RuntimeDetectionStubServerConfiguration(
				NetCoreHealthEnabled: true,
				NetFrameworkHealthEnabled: true,
				NetCoreServiceEnabled: false,
				NetFrameworkServiceEnabled: true,
				NetCoreUiMarkerEnabled: false,
				NetFrameworkUiMarkerEnabled: true));
		await using ArrangeContext context = await ArrangeAsync(settings, stubServer);

		RegWebAppActResult actResult = await ActAsync(context);

		AssertToolCallSucceeded(actResult);
		AssertCommandSucceeded(actResult);
		AssertInfoOutputIncludesAutoDetectedFrameworkMessage(actResult);
		AssertSettingsPersistedFrameworkRuntime(context.SettingsFilePath, actResult.EnvironmentName);
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("reg-web-app auto-detects .NET Framework on a cold site where the framework login marker drops the connection")]
	[AllureDescription("Reproduces issue #1428 end to end: neither SelectQuery route works, the .NET Core login marker answers 404, and the framework login marker drops the connection the way a Creatio site does on the first request after an application-pool start. Registration must still resolve .NET Framework instead of demanding --IsNetCore.")]
	[Description("Auto-detects the .NET Framework runtime when the only conclusive evidence is a 404 on the .NET Core login marker and the framework marker never answers.")]
	public async Task RegisterWebApp_Should_Persist_Framework_Runtime_When_Only_The_NetCore_Login_Marker_Answers() {
		// Arrange
		(McpE2ESettings settings, TemporaryClioSettingsOverride settingsOverride) = ArrangeIsolatedClio();
		using TemporaryClioSettingsOverride _ = settingsOverride;
		await using RuntimeDetectionStubServer stubServer = RuntimeDetectionStubServer.Start(
			new RuntimeDetectionStubServerConfiguration(
				NetCoreHealthEnabled: true,
				NetFrameworkHealthEnabled: true,
				NetCoreServiceEnabled: false,
				NetFrameworkServiceEnabled: false,
				NetCoreUiMarkerMode: "notfound",
				NetFrameworkUiMarkerMode: "drop"));
		await using ArrangeContext context = await ArrangeAsync(settings, stubServer);

		// Act
		RegWebAppActResult actResult = await ActAsync(context);

		// Assert
		AssertToolCallSucceeded(actResult);
		AssertCommandSucceeded(actResult);
		AssertInfoOutputIncludesAutoDetectedFrameworkMessage(actResult);
		AssertSettingsPersistedFrameworkRuntime(context.SettingsFilePath, actResult.EnvironmentName);
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("reg-web-app auto-detects .NET Framework when the framework login marker answers with a redirect")]
	[AllureDescription("A real .NET Framework site answers /0/Login/NuiLogin.aspx with a 302 to the same page off the site root. The probe client must not follow it, and the redirect itself must count as the route being served.")]
	[Description("Treats a 302 on the framework login marker as the route being served rather than as a probe failure.")]
	public async Task RegisterWebApp_Should_Persist_Framework_Runtime_When_The_Framework_Login_Marker_Redirects() {
		// Arrange
		(McpE2ESettings settings, TemporaryClioSettingsOverride settingsOverride) = ArrangeIsolatedClio();
		using TemporaryClioSettingsOverride _ = settingsOverride;
		await using RuntimeDetectionStubServer stubServer = RuntimeDetectionStubServer.Start(
			new RuntimeDetectionStubServerConfiguration(
				NetCoreHealthEnabled: true,
				NetFrameworkHealthEnabled: true,
				NetCoreServiceEnabled: false,
				NetFrameworkServiceEnabled: false,
				NetCoreUiMarkerMode: "notfound",
				NetFrameworkUiMarkerMode: "redirect"));
		await using ArrangeContext context = await ArrangeAsync(settings, stubServer);

		// Act
		RegWebAppActResult actResult = await ActAsync(context);

		// Assert
		AssertToolCallSucceeded(actResult);
		AssertCommandSucceeded(actResult);
		AssertInfoOutputIncludesAutoDetectedFrameworkMessage(actResult);
		AssertSettingsPersistedFrameworkRuntime(context.SettingsFilePath, actResult.EnvironmentName);
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("reg-web-app registers nothing when runtime auto-detection refuses")]
	[AllureDescription("Issue #1435: a refused detection used to leave a registered environment behind, carrying an IsNetCore value nothing verified. The command must fail and persist nothing.")]
	[Description("Leaves the clio settings untouched when auto-detection cannot name a runtime.")]
	public async Task RegisterWebApp_Should_Not_Persist_The_Environment_When_Detection_Refuses() {
		// Arrange
		(McpE2ESettings settings, TemporaryClioSettingsOverride settingsOverride) = ArrangeIsolatedClio();
		using TemporaryClioSettingsOverride _ = settingsOverride;
		await using RuntimeDetectionStubServer stubServer = RuntimeDetectionStubServer.Start(
			new RuntimeDetectionStubServerConfiguration(
				NetCoreHealthEnabled: true,
				NetFrameworkHealthEnabled: true,
				NetCoreServiceEnabled: false,
				NetFrameworkServiceEnabled: false,
				NetCoreUiMarkerMode: "notfound",
				NetFrameworkUiMarkerMode: "notfound"));
		await using ArrangeContext context = await ArrangeAsync(settings, stubServer);

		// Act
		RegWebAppActResult actResult = await ActAsync(context);

		// Assert
		actResult.Execution.ExitCode.Should().NotBe(0,
			because: $"a runtime that could not be determined is a registration failure. Actual execution: {DescribeExecution(actResult.Execution)}");
		AssertEnvironmentWasNotPersisted(context.SettingsFilePath, actResult.EnvironmentName);
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("reg-web-app persists the runtime the caller supplies when auto-detection would refuse")]
	[AllureDescription("The other half of the refusal case: a refusal is only survivable if the MCP surface can express the override the error text asks for. Same stub configuration as the refusal test, plus is-net-core.")]
	[Description("Registers the environment with the supplied runtime, skipping auto-detection, on a site detection cannot classify.")]
	public async Task RegisterWebApp_Should_Persist_The_Supplied_Runtime_When_Detection_Would_Refuse() {
		// Arrange
		(McpE2ESettings settings, TemporaryClioSettingsOverride settingsOverride) = ArrangeIsolatedClio();
		using TemporaryClioSettingsOverride _ = settingsOverride;
		await using RuntimeDetectionStubServer stubServer = RuntimeDetectionStubServer.Start(
			new RuntimeDetectionStubServerConfiguration(
				NetCoreHealthEnabled: true,
				NetFrameworkHealthEnabled: true,
				NetCoreServiceEnabled: false,
				NetFrameworkServiceEnabled: false,
				NetCoreUiMarkerMode: "notfound",
				NetFrameworkUiMarkerMode: "notfound"));
		await using ArrangeContext context = await ArrangeAsync(settings, stubServer);

		// Act
		RegWebAppActResult actResult = await ActAsync(context,
			new Dictionary<string, object?> { ["is-net-core"] = true });

		// Assert
		AssertToolCallSucceeded(actResult);
		AssertCommandSucceeded(actResult);
		AssertSettingsPersistedNetCoreRuntime(context.SettingsFilePath, actResult.EnvironmentName);
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("reg-web-app reports a stopped site instead of asking for a runtime")]
	[AllureDescription("Issue #1435: when every probe route answers 503 the operator was told to pass --IsNetCore, which cannot fix a site that is down.")]
	[Description("Reports that the site is not serving requests when every probe route answers an HTTP server error.")]
	public async Task RegisterWebApp_Should_Report_An_Unavailable_Site_When_Every_Route_Answers_503() {
		// Arrange
		(McpE2ESettings settings, TemporaryClioSettingsOverride settingsOverride) = ArrangeIsolatedClio();
		using TemporaryClioSettingsOverride _ = settingsOverride;
		await using RuntimeDetectionStubServer stubServer = RuntimeDetectionStubServer.Start(
			new RuntimeDetectionStubServerConfiguration(
				NetCoreHealthEnabled: false,
				NetFrameworkHealthEnabled: false,
				NetCoreServiceEnabled: false,
				NetFrameworkServiceEnabled: false,
				AllRoutesUnavailable: true));
		await using ArrangeContext context = await ArrangeAsync(settings, stubServer);

		// Act
		RegWebAppActResult actResult = await ActAsync(context);

		// Assert
		actResult.Execution.ExitCode.Should().NotBe(0,
			because: $"a site that serves nothing cannot be registered. Actual execution: {DescribeExecution(actResult.Execution)}");
		string reported = DescribeExecution(actResult.Execution);
		reported.Should().Contain("is not serving requests",
			because: "the operator has to be sent to the stopped application rather than to the --IsNetCore flag");
		AssertEnvironmentWasNotPersisted(context.SettingsFilePath, actResult.EnvironmentName);
	}

	private static void AssertEnvironmentWasNotPersisted(string settingsFilePath, string environmentName) {
		using JsonDocument document = JsonDocument.Parse(File.ReadAllText(settingsFilePath));
		document.RootElement
			.GetProperty("Environments")
			.TryGetProperty(environmentName, out _)
			.Should().BeFalse(
				because: "a failed registration must not leave an environment whose runtime was never verified");
	}

	private string? _clioHome;

	[TearDown]
	public void DeleteClioHome() {
		if (_clioHome is null) {
			return;
		}
		try {
			Directory.Delete(_clioHome, recursive: true);
		}
		catch (IOException) { /* best-effort cleanup */ }
		catch (UnauthorizedAccessException) { /* best-effort cleanup */ }
		_clioHome = null;
	}

	private (McpE2ESettings Settings, TemporaryClioSettingsOverride Override) ArrangeIsolatedClio() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		_clioHome = IsolatedClioHome.CreateAndRedirect(settings, "clio-reg-web-app-e2e");
		TemporaryClioSettingsOverride settingsOverride = TemporaryClioSettingsOverride.ReplaceContent(
			"""
			{
			  "ActiveEnvironmentKey": null,
			  "Environments": {}
			}
			""",
			settings.ClioProcessPath,
			settings.ProcessEnvironmentVariables);
		return (settings, settingsOverride);
	}

	private static async Task<ArrangeContext> ArrangeAsync(
		McpE2ESettings settings,
		RuntimeDetectionStubServer stubServer) {
		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(2));
		McpServerSession session = await McpServerSession.StartAsync(settings, cancellationTokenSource.Token);
		string settingsFilePath = await ResolveSettingsFilePathAsync(settings, cancellationTokenSource.Token);
		return new ArrangeContext(session, cancellationTokenSource, stubServer, settingsFilePath);
	}

	private static Task<RegWebAppActResult> ActAsync(ArrangeContext context) =>
		ActAsync(context, null);

	private static async Task<RegWebAppActResult> ActAsync(
		ArrangeContext context,
		IReadOnlyDictionary<string, object?>? additionalArguments) {
		string environmentName = $"runtime-auto-{Guid.NewGuid():N}";
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable via the get-tool-contract compact index before the test can invoke it through the lazy surface");

		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = BuildToolArguments(environmentName, context, additionalArguments)
			},
			context.CancellationTokenSource.Token);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(callResult);
		return new RegWebAppActResult(environmentName, callResult, execution);
	}

	private static Dictionary<string, object?> BuildToolArguments(
		string environmentName,
		ArrangeContext context,
		IReadOnlyDictionary<string, object?>? additionalArguments) {
		Dictionary<string, object?> arguments = new() {
			["environment-name"] = environmentName,
			["uri"] = context.StubServer.BaseUrl,
			["login"] = "Supervisor",
			["password"] = "Supervisor"
		};
		foreach ((string name, object? value) in additionalArguments ?? new Dictionary<string, object?>()) {
			arguments[name] = value;
		}
		return arguments;
	}

	private static void AssertSettingsPersistedNetCoreRuntime(string settingsFilePath, string environmentName) {
		using JsonDocument document = JsonDocument.Parse(File.ReadAllText(settingsFilePath));
		JsonElement environment = document.RootElement
			.GetProperty("Environments")
			.GetProperty(environmentName);
		environment.GetProperty("IsNetCore").GetBoolean().Should().BeTrue(
			because: "the runtime the caller supplied explicitly should be persisted as given, with no detection run");
	}

	private static void AssertToolCallSucceeded(RegWebAppActResult actResult) {
		actResult.CallResult.IsError.Should().NotBeTrue(
			because: "reg-web-app should return a normal MCP tool result when auto-detection succeeds");
	}

	private static void AssertCommandSucceeded(RegWebAppActResult actResult) {
		actResult.Execution.ExitCode.Should().Be(0,
			because: $"the underlying reg-web-app command should finish successfully after auto-detecting the runtime. Actual execution: {DescribeExecution(actResult.Execution)}");
		actResult.Execution.Output.Should().NotBeNullOrEmpty(
			because: "successful MCP command execution should include command log output");
		actResult.Execution.Output.Should().Contain(
			message => message.MessageType == LogDecoratorType.Info,
			because: "successful MCP command execution should include info-level log output");
	}

	private static void AssertInfoOutputIncludesAutoDetectedFrameworkMessage(RegWebAppActResult actResult) {
		actResult.Execution.Output.Should().Contain(
			message => message.MessageType == LogDecoratorType.Info
				&& string.Equals(message.Value, "Auto-detected runtime: .NET Framework", StringComparison.Ordinal),
			because: "the command should report which runtime was selected during registration");
	}

	private static void AssertSettingsPersistedFrameworkRuntime(string settingsFilePath, string environmentName) {
		using JsonDocument document = JsonDocument.Parse(File.ReadAllText(settingsFilePath));
		JsonElement environment = document.RootElement
			.GetProperty("Environments")
			.GetProperty(environmentName);
		environment.GetProperty("IsNetCore").GetBoolean().Should().BeFalse(
			because: "the auto-detected framework route should be persisted in the clio environment settings");
		environment.GetProperty("Uri").GetString().Should().NotBeNullOrWhiteSpace(
			because: "reg-web-app should persist the registered environment URL");
	}

	private static async Task<string> ResolveSettingsFilePathAsync(
		McpE2ESettings settings,
		CancellationToken cancellationToken) {
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(
			settings,
			["info", "--settings-file"],
			cancellationToken: cancellationToken);
		result.ExitCode.Should().Be(0,
			because: $"the test must resolve the isolated clio settings file path before asserting persisted output. stderr: {result.StandardError}");
		string pathLine = result.StandardOutput
			.Split([Environment.NewLine], StringSplitOptions.RemoveEmptyEntries)
			.Select(line => line.Trim())
			.Last(line => line.EndsWith("appsettings.json", StringComparison.OrdinalIgnoreCase));
		int separatorIndex = pathLine.IndexOf("- ", StringComparison.Ordinal);
		return separatorIndex >= 0
			? pathLine[(separatorIndex + 2)..].Trim()
			: pathLine;
	}

	private sealed record ArrangeContext(
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource,
		RuntimeDetectionStubServer StubServer,
		string SettingsFilePath) : IAsyncDisposable {
		public async ValueTask DisposeAsync() {
			await Session.DisposeAsync();
			CancellationTokenSource.Dispose();
		}
	}

	private sealed record RegWebAppActResult(
		string EnvironmentName,
		CallToolResult CallResult,
		CommandExecutionEnvelope Execution);

	private static string DescribeExecution(CommandExecutionEnvelope execution) {
		string output = execution.Output is null
			? "<none>"
			: string.Join(" | ", execution.Output.Select(message => $"{message.MessageType}:{message.Value}"));
		return $"ExitCode={execution.ExitCode}; Output={output}; LogFilePath={execution.LogFilePath ?? "<none>"}";
	}
}
