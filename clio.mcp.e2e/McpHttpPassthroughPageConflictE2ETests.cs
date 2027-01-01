using System.Text.Json;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// The page conflict check through the real <c>clio mcp-http</c> process, when the credentials travel in the HTTP header:
/// a page somebody else changed since it was read is not overwritten. A loopback stand-in holds the page.
/// </summary>
/// <remarks>The unit fixture <c>PassthroughPageConflictTests</c> covers the other cases without the HTTP layer.</remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
// [AllureNUnit] is intentionally omitted, as in McpHttpHybridSessionModeE2ETests: its synchronization context deadlocks
// the disposal of the real child HTTP process.
[AllureFeature("mcp-http credential passthrough")]
[NonParallelizable]
public sealed class McpHttpPassthroughPageConflictE2ETests {

	private const string PlatformApiKey = "e2e-platform-key";
	private const string PageName = "UsrProbe_FormPage";

	private CreatioSiteStub _site = null!;
	private McpHttpServerSession _server = null!;
	private string _home = null!;
	private string _output = null!;

	[OneTimeSetUp]
	public async Task StartServerAsync() {
		_site = new CreatioSiteStub();
		_home = Directory.CreateTempSubdirectory("clio-page-conflict-e2e-").FullName;
		await File.WriteAllTextAsync(Path.Combine(_home, "appsettings.json"), """{"Autoupdate":false,"Environments":{}}""");
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = _home;
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(2));
		_server = await McpHttpServerSession.StartAsync(settings, PlatformApiKey, cts.Token);
	}

	[SetUp]
	public void CreatePage() {
		_site.Page = new FreedomPageStub(PageName);
		_output = Directory.CreateTempSubdirectory("clio-page-conflict-output-").FullName;
	}

	[TearDown]
	public void DeleteOutput() => Directory.Delete(_output, recursive: true);

	[OneTimeTearDown]
	public async Task StopServerAsync() {
		if (_server is not null) {
			await _server.DisposeAsync();
		}
		_site?.Dispose();
		if (_home is not null) {
			Directory.Delete(_home, recursive: true);
		}
	}

	[Test]
	[AllureTag("mcp-http")]
	[AllureName("A page changed by somebody else is not overwritten")]
	[Description("Over the real mcp-http process with a credential header, update-page saves a page nobody touched since get-page, and refuses the next save as a conflict after somebody else changed the page.")]
	public async Task UpdatePage_ShouldRefuseTheSave_WhenSomebodyElseChangedThePageSinceItWasRead() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await using McpClient client = await ConnectAsync("reader", cts.Token);
		await CallAsync(client, PageGetTool.ToolName, new() { ["schema-name"] = PageName, ["output-directory"] = _output }, cts.Token);

		// Act
		JsonElement own = await SaveAsync(client, "mine", cts.Token);
		string theirs = _site.Page!.ChangeBySomebodyElse("theirs");
		JsonElement overTheirs = await SaveAsync(client, "again", cts.Token);

		// Assert
		own.GetProperty("success").GetBoolean().Should().BeTrue(because: $"nobody else touched the page yet; clio answered: {own}");
		overTheirs.TryGetProperty("conflict", out JsonElement conflict).Should().BeTrue(
			because: $"somebody else changed the page after the caller's save; clio answered: {overTheirs}");
		conflict.GetBoolean().Should().BeTrue(because: "the caller has to learn that the page changed");
		_site.Page.Body.Should().Be(theirs, because: "the other person's work must stay on the site");
	}

	[Test]
	[AllureTag("mcp-http")]
	[AllureName("One person's read does not answer for another's save")]
	[Description("Over the real mcp-http process a save under other credentials says that it was not checked, although another person read the same page into the same folder.")]
	public async Task UpdatePage_ShouldSayThatItWasNotChecked_WhenAnotherPersonReadThePage() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await using McpClient reader = await ConnectAsync("reader", cts.Token);
		await using McpClient other = await ConnectAsync("other-user", cts.Token);
		await CallAsync(reader, PageGetTool.ToolName, new() { ["schema-name"] = PageName, ["output-directory"] = _output }, cts.Token);

		// Act
		JsonElement answer = await SaveAsync(other, "mine", cts.Token);

		// Assert
		answer.GetProperty("conflictCheck").GetString().Should().Be("not-applied",
			because: $"the other person never read this page; clio answered: {answer}");
		answer.ToString().Should().Contain("another site or by another sign-in",
			because: "the caller has to learn why the save was not checked");
	}

	[Test]
	[AllureTag("mcp-http")]
	[AllureName("A person's own translation is no conflict")]
	[Description("Over the real mcp-http process with a credential header, localize-page moves the baseline of get-page forward, so the next update-page of the same person is checked and saved.")]
	public async Task UpdatePage_ShouldSaveThePage_WhenTheSamePersonLocalizedItAfterReadingIt() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await using McpClient client = await ConnectAsync("reader", cts.Token);
		await CallAsync(client, PageGetTool.ToolName, new() { ["schema-name"] = PageName, ["output-directory"] = _output }, cts.Token);
		string localized = await CallAsync(client, LocalizePageTool.ToolName, new() {
			["schema-name"] = PageName, ["culture"] = "es-ES", ["caption"] = "Pagina", ["output-directory"] = _output
		}, cts.Token);

		// Act
		JsonElement answer = await SaveAsync(client, "mine", cts.Token);

		// Assert
		answer.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"the only other change is the caller's own; localize-page answered {localized}, update-page {answer}");
		answer.GetProperty("conflictCheck").GetString().Should().Be("applied", because: "the baseline still describes the page");
	}

	private async Task<McpClient> ConnectAsync(string user, CancellationToken cancellationToken) =>
		await _server.ConnectAsync(PlatformApiKey, McpHttpServerSession.EncodeLoginPasswordCredentials(
			_site.Url, user, "request-password", isNetCore: true), cancellationToken);

	private async Task<JsonElement> SaveAsync(McpClient client, string mark, CancellationToken cancellationToken) =>
		JsonDocument.Parse(await CallAsync(client, PageUpdateTool.ToolName, new() {
			["schema-name"] = PageName,
			["body"] = FreedomPageStub.BuildBody(PageName, mark),
			["output-directory"] = _output
		}, cancellationToken)).RootElement.Clone();

	private static async Task<string> CallAsync(McpClient client, string toolName, Dictionary<string, object?> arguments,
		CancellationToken cancellationToken) {
		CallToolResult result = await client.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = toolName, ["args"] = arguments },
			cancellationToken: cancellationToken);
		return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
	}
}
