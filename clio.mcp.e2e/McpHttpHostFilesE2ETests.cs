using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// <c>mcp-http --allow-host-files</c> through the real process: who may name a file of this machine, and where the host
/// does not start. A loopback stand-in is the site of the request.
/// </summary>
/// <remarks>The unit fixture <c>PassthroughHostFileTests</c> covers the other tools without the process.</remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
// [AllureNUnit] is intentionally omitted, as in McpHttpHybridSessionModeE2ETests: its synchronization context deadlocks
// the disposal of the real child HTTP process.
[AllureFeature("mcp-http credential passthrough")]
[NonParallelizable]
public sealed class McpHttpHostFilesE2ETests {

	private const string PlatformApiKey = "e2e-platform-key";
	private const string Flag = "--allow-host-files";
	private const string Variable = "CLIO_MCP_HTTP_ALLOW_HOST_FILES";
	private const string PageBody =
		"define(\"TestPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private CreatioSiteStub _site = null!;
	private McpE2ESettings _settings = null!;
	private string _home = null!;
	private string _bodyFile = null!;

	[SetUp]
	public async Task CreateSiteAsync() {
		_site = new CreatioSiteStub();
		_home = Directory.CreateTempSubdirectory("clio-host-files-e2e-").FullName;
		await File.WriteAllTextAsync(Path.Combine(_home, "appsettings.json"), """{"Autoupdate":false,"Environments":{}}""");
		_bodyFile = Path.Combine(_home, "body.js");
		await File.WriteAllTextAsync(_bodyFile, PageBody);
		_settings = TestConfiguration.Load();
		_settings.ProcessEnvironmentVariables["CLIO_HOME"] = _home;
		// Nothing listens there: the page is checked without the component registry of the internet.
		_settings.ProcessEnvironmentVariables["CLIO_COMPONENT_REGISTRY_CDN_BASE_URL"] = "http://127.0.0.1:9";
	}

	[TearDown]
	public void DeleteSite() {
		_site.Dispose();
		Directory.Delete(_home, recursive: true);
	}

	[TestCase(Flag, null)]
	[TestCase(null, "true")]
	[AllureTag(PageValidateTool.ToolName)]
	[AllureName("A host for a caller on this machine reads the file the request names")]
	[Description("Started with --allow-host-files, or with the variable that stands for it, the host reads body-file for a request with its own credentials.")]
	public async Task ValidatePage_ShouldReadTheFile_WhenTheHostSharesItsFiles(string? flag, string? variable) {
		// Act
		PageValidateResponse answer = await ValidateAsync(flag, variable, withCredentials: true);

		// Assert
		answer.Valid.Should().BeTrue(because: $"the file holds a valid page; errors: {Errors(answer)}");
	}

	[TestCase(null, true, TestName = "ValidatePage_ShouldRefuseTheFile_WhenTheHostKeepsItsFiles")]
	[TestCase(Flag, false, TestName = "ValidatePage_ShouldRefuseTheFile_WhenTheRequestHasNoCredentials")]
	[AllureTag(PageValidateTool.ToolName)]
	[AllureName("Any other request cannot name a file")]
	[Description("Without the flag nobody can name a file of this machine, and with it a request without credentials of its own still cannot.")]
	public async Task ValidatePage_ShouldRefuseTheFile(string? flag, bool withCredentials) {
		// Act
		PageValidateResponse answer = await ValidateAsync(flag, variable: null, withCredentials);

		// Assert
		answer.Valid.Should().BeFalse(because: "the page was not read");
		Errors(answer).Should().Contain("mcp-http --allow-host-files", because: "the refusal says what has to be true");
	}

	[Test]
	[AllureName("A host that other computers can reach does not start with the flag")]
	[Description("On an address that is not loopback clio ends with an error that names --allow-host-files instead of sharing the files of this machine.")]
	public async Task McpHttp_ShouldNotStart_WhenOtherComputersCouldNameFiles() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));

		// Act
		// The address is reserved for documentation and is not on this machine, so no port is opened in any case.
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(_settings,
			["mcp-http", "--host", "192.0.2.1", "--port", "8005", "--allow-insecure-public", Flag],
			cancellationToken: cts.Token);

		// Assert
		result.ExitCode.Should().Be(1, because: "the host refuses to start");
		(result.StandardOutput + result.StandardError).Should().Contain("Refusing to start: --allow-host-files",
			because: "the person who started it has to read which option is in the way");
	}

	private async Task<PageValidateResponse> ValidateAsync(string? flag, string? variable, bool withCredentials) {
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(2));
		if (variable is not null) {
			_settings.ProcessEnvironmentVariables[Variable] = variable;
		}
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token,
			flag is null ? null : [flag]);
		string? credentials = withCredentials
			? McpHttpServerSession.EncodeLoginPasswordCredentials(_site.Url, "author", "request-password", isNetCore: true)
			: null;
		await using McpClient client = await server.ConnectAsync(PlatformApiKey, credentials, cts.Token);
		CallToolResult result = await client.CallToolAsync(PageValidateTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> { ["body-file"] = _bodyFile } },
			cancellationToken: cts.Token);
		return EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(result);
	}

	private static string Errors(PageValidateResponse answer) => string.Join(" ", answer.Validation?.Errors ?? []);
}
