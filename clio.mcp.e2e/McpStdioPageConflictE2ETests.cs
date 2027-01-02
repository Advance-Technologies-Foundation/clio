using System.Text.Json;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// The page conflict check through the real <c>clio mcp-server</c> process, when each call brings its credentials: a page
/// somebody else changed since it was read is not overwritten. A loopback stand-in holds the page.
/// </summary>
/// <remarks>The unit fixture <c>PassthroughPageConflictTests</c> covers the other cases without the process.</remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("mcp-server call credentials")]
[NonParallelizable]
public sealed class McpStdioPageConflictE2ETests {

	private const string PageName = "UsrProbe_FormPage";

	private CreatioSiteStub _site = null!;
	private McpServerSession _clio = null!;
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
		_clio = await McpServerSession.StartAsync(settings, cts.Token);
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
		if (_clio is not null) {
			await _clio.DisposeAsync();
		}
		_site?.Dispose();
		if (_home is not null) {
			Directory.Delete(_home, recursive: true);
		}
	}

	[Test]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("A page changed by somebody else is not overwritten")]
	[Description("Over the real mcp-server process with credentials in the call, update-page saves a page nobody touched since get-page, and refuses the next save as a conflict after somebody else changed the page.")]
	public async Task UpdatePage_ShouldRefuseTheSave_WhenSomebodyElseChangedThePageSinceItWasRead() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await CallAsync("reader", PageGetTool.ToolName, new() { ["schema-name"] = PageName, ["output-directory"] = _output }, cts.Token);

		// Act
		JsonElement own = await SaveAsync("reader", "mine", cts.Token);
		string theirs = _site.Page!.ChangeBySomebodyElse("theirs");
		JsonElement overTheirs = await SaveAsync("reader", "again", cts.Token);

		// Assert
		own.GetProperty("success").GetBoolean().Should().BeTrue(because: $"nobody else touched the page yet; clio answered: {own}");
		overTheirs.TryGetProperty("conflict", out JsonElement conflict).Should().BeTrue(
			because: $"somebody else changed the page after the caller's save; clio answered: {overTheirs}");
		conflict.GetBoolean().Should().BeTrue(because: "the caller has to learn that the page changed");
		_site.Page.Body.Should().Be(theirs, because: "the other person's work must stay on the site");
	}

	[Test]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("One person's read does not answer for another's save")]
	[Description("Over the real mcp-server process a save under other credentials says that it was not checked, although another person read the same page into the same folder.")]
	public async Task UpdatePage_ShouldSayThatItWasNotChecked_WhenAnotherPersonReadThePage() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await CallAsync("reader", PageGetTool.ToolName, new() { ["schema-name"] = PageName, ["output-directory"] = _output }, cts.Token);

		// Act
		JsonElement answer = await SaveAsync("other-user", "mine", cts.Token);

		// Assert
		answer.GetProperty("conflictCheck").GetString().Should().Be("not-applied",
			because: $"the other person never read this page; clio answered: {answer}");
		answer.ToString().Should().Contain("another site or by another sign-in",
			because: "the caller has to learn why the save was not checked");
	}

	[Test]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("A person's own translation is no conflict")]
	[Description("Over the real mcp-server process with credentials in the call, localize-page moves the baseline of get-page forward, so the next update-page of the same person is checked and saved.")]
	public async Task UpdatePage_ShouldSaveThePage_WhenTheSamePersonLocalizedItAfterReadingIt() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(1));
		await CallAsync("reader", PageGetTool.ToolName, new() { ["schema-name"] = PageName, ["output-directory"] = _output }, cts.Token);
		string localized = await CallAsync("reader", LocalizePageTool.ToolName, new() {
			["schema-name"] = PageName, ["culture"] = "es-ES", ["caption"] = "Pagina", ["output-directory"] = _output
		}, cts.Token);

		// Act
		JsonElement answer = await SaveAsync("reader", "mine", cts.Token);

		// Assert
		answer.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"the only other change is the caller's own; localize-page answered {localized}, update-page {answer}");
		answer.GetProperty("conflictCheck").GetString().Should().Be("applied", because: "the baseline still describes the page");
	}

	private async Task<JsonElement> SaveAsync(string user, string mark, CancellationToken cancellationToken) =>
		JsonDocument.Parse(await CallAsync(user, PageUpdateTool.ToolName, new() {
			["schema-name"] = PageName,
			["body"] = FreedomPageStub.BuildBody(PageName, mark),
			["output-directory"] = _output
		}, cancellationToken)).RootElement.Clone();

	private async Task<string> CallAsync(string user, string toolName, Dictionary<string, object?> arguments,
		CancellationToken cancellationToken) {
		CallToolResult result = await _clio.Client.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = toolName, ["args"] = arguments },
			options: new RequestOptions { Meta = CallCredentialsMeta.Of(_site.Url, user, "call-password") },
			cancellationToken: cancellationToken);
		return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
	}
}
