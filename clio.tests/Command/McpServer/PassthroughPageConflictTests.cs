using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Creatio;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The check that a page was not changed by somebody else since it was read, for requests that bring their own
/// credentials: the page tools of the host against a stand-in site with one page; see <see cref="PassthroughHost"/>.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
[NonParallelizable] // PassthroughHost and the working directory are process-wide
public sealed class PassthroughPageConflictTests {

	private const string PageName = "UsrProbe_FormPage";
	private const string Reader = "reader";
	private const string OtherUser = "other-user";

	private MockFileSystem _fileSystem;
	private PassthroughHost _host;
	private FreedomPageStub _page;
	private string _folder;
	private string _workingDirectory;

	[SetUp]
	public void StartHost() {
		_folder = Directory.CreateTempSubdirectory("clio-page-conflict-").FullName;
		_workingDirectory = Environment.CurrentDirectory;
		Environment.CurrentDirectory = _folder;
		_folder = Environment.CurrentDirectory;
		_fileSystem = new MockFileSystem(new Dictionary<string, MockFileData>(), _folder);
		_host = new PassthroughHost(Path.Combine(_folder, "home"), _fileSystem);
		_page = new FreedomPageStub(PageName);
		_host.RequestSite.Page = _page;
	}

	[TearDown]
	public async Task StopHost() {
		await _host.DisposeAsync();
		Environment.CurrentDirectory = _workingDirectory;
		Directory.Delete(_folder, recursive: true);
	}

	[TestCase("update-page")]
	[TestCase("sync-pages")]
	[Description("With the credentials of the request, a save of a page somebody else changed after get-page is refused as a conflict and the other person's page stays on the site.")]
	public async Task Save_ShouldBeRefused_WhenSomebodyElseChangedThePageSinceItWasRead(string tool) {
		// Arrange
		await CallAsync(Reader, PageGetTool.ToolName, GetArguments());
		string theirs = _page.ChangeBySomebodyElse("theirs");

		// Act
		JsonElement answer = SavedPage(await CallAsync(Reader, tool, SaveArguments(tool, "mine")));

		// Assert
		_page.Body.Should().Be(theirs, because: $"the other person's work must not be overwritten; clio answered: {answer}");
		answer.GetProperty("success").GetBoolean().Should().BeFalse(because: "a refused save is not a success");
		answer.GetProperty("conflict").GetBoolean().Should().BeTrue(
			because: "the caller has to learn that the page changed, not that the save failed for another reason");
	}

	[TestCase("update-page", false)]
	[TestCase("sync-pages", false)]
	[TestCase("sync-pages", true)]
	[Description("With the credentials of the request, saves in a row are checked against the page the previous save left, so the caller's own save is no conflict and a change made between two saves is one.")]
	public async Task Save_ShouldStayChecked_WhenOnePageIsSavedSeveralTimes(string tool, bool verify) {
		// Arrange
		await CallAsync(Reader, PageGetTool.ToolName, GetArguments());

		// Act
		JsonElement first = SavedPage(await CallAsync(Reader, tool, SaveArguments(tool, "one", verify)));
		JsonElement second = SavedPage(await CallAsync(Reader, tool, SaveArguments(tool, "two", verify)));
		string theirs = _page.ChangeBySomebodyElse("theirs");
		JsonElement third = SavedPage(await CallAsync(Reader, tool, SaveArguments(tool, "three", verify)));

		// Assert
		foreach (JsonElement save in (JsonElement[])[first, second]) {
			save.GetProperty("success").GetBoolean().Should().BeTrue(because: $"nobody else touched the page: {save}");
			save.GetProperty(tool == PageUpdateTool.ToolName ? "conflictCheck" : "conflict-check").GetString().Should().Be("applied",
				because: "a save after get-page has the check, and a save after a save as well");
		}
		third.GetProperty("conflict").GetBoolean().Should().BeTrue(because: "somebody changed the page after the second save");
		_page.Body.Should().Be(theirs, because: "a refused save changes nothing");
	}

	[TestCase(OtherUser, "", TestName = "Save_ShouldNotUseTheBaseline_WhenAnotherPersonReadThePage")]
	[TestCase(Reader, "/second-site", TestName = "Save_ShouldNotUseTheBaseline_WhenThePageWasReadOnAnotherSite")]
	[Description("A baseline read with one person's credentials, or on one site, never answers for another person or site: the save says that it was not checked, and with require-checksum it is refused.")]
	public async Task Save_ShouldNotUseTheBaseline_OfAnotherRequest(string user, string sitePath) {
		// Arrange
		await CallAsync(Reader, PageGetTool.ToolName, GetArguments());
		Dictionary<string, object> strict = SaveArguments(PageUpdateTool.ToolName, "strict");
		strict["require-checksum"] = true;

		// Act
		JsonElement refused = await CallAsync(user, PageUpdateTool.ToolName, strict, sitePath);
		JsonElement saved = await CallAsync(user, PageUpdateTool.ToolName, SaveArguments(PageUpdateTool.ToolName, "mine"), sitePath);

		// Assert
		refused.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "a save that must be checked cannot borrow what somebody else read");
		saved.GetProperty("conflictCheck").GetString().Should().Be("not-applied",
			because: "the caller has to learn that nobody checked the page");
		string.Join(' ', saved.GetProperty("warnings").EnumerateArray().Select(warning => warning.GetString())).Should()
			.Contain("another site or by another sign-in", because: "the caller has to learn why the check did not run");
	}

	[TestCase("/", TestName = "Save_ShouldBeRefused_WhenTheAddressGotATrailingSlash")]
	[TestCase("/0", TestName = "Save_ShouldBeRefused_WhenTheAddressGotTheWorkspacePath")]
	[TestCase("/0/", TestName = "Save_ShouldBeRefused_WhenTheAddressGotTheWorkspacePathAndATrailingSlash")]
	[Description("One site is one site however the host writes its address, so a baseline read under one spelling still guards a save under another.")]
	public async Task Save_ShouldBeRefused_WhenTheSameSiteIsWrittenInAnotherWay(string addressEnd) {
		// Arrange
		await CallAsync(Reader, PageGetTool.ToolName, GetArguments());
		_page.ChangeBySomebodyElse("theirs");

		// Act
		JsonElement answer = await CallAsync(Reader, PageUpdateTool.ToolName, SaveArguments(PageUpdateTool.ToolName, "mine"), addressEnd);

		// Assert
		answer.GetProperty("conflict").GetBoolean().Should().BeTrue(
			because: $"'{addressEnd}' at the end does not make it another site; clio answered: {answer}");
	}

	[Test]
	[Description("The page files of a request that brings its own credentials name neither the person nor the site, and hold no secret.")]
	public async Task GetPage_ShouldWriteNoCredentials_WhenTheRequestBringsItsOwn() {
		// Act
		await CallAsync(Reader, PageGetTool.ToolName, GetArguments());

		// Assert
		string meta = _fileSystem.File.ReadAllText(Path.Combine(_folder, ".clio-pages", PageName, "meta.json"));
		meta.Should().NotContain("request-password", because: "clio stores no credential of a request")
			.And.NotContain($"\"{Reader}\"", because: "the file can be shared with the folder it lies in")
			.And.NotContain(_host.RequestSite.Url, because: "an address that is not a registered environment belongs to the caller");
	}

	private Dictionary<string, object> GetArguments() =>
		new() { ["schema-name"] = PageName, ["output-directory"] = _folder };

	private Dictionary<string, object> SaveArguments(string tool, string mark, bool verify = false) {
		string body = FreedomPageStub.BuildBody(PageName, mark);
		return tool == PageUpdateTool.ToolName
			? new() { ["schema-name"] = PageName, ["output-directory"] = _folder, ["body"] = body }
			: new() {
				["pages"] = new[] { new Dictionary<string, object> { ["schema-name"] = PageName, ["body"] = body } },
				["output-directory"] = _folder,
				["verify"] = verify
			};
	}

	// sync-pages answers per page, update-page about its one page.
	private static JsonElement SavedPage(JsonElement answer) =>
		answer.TryGetProperty("pages", out JsonElement pages) ? pages[0] : answer;

	private async Task<JsonElement> CallAsync(string user, string tool, Dictionary<string, object> arguments, string sitePath = "") {
		_host.ReceiveCredentials(user, sitePath);
		RequestContext<CallToolRequestParams> context = McpRequestContextTestFactory.CreateCallToolContext(ClioRunTool.ToolName);
		context.Services = _host.Services;
		CallToolResult result = await _host.RunCallAsync(() => _host.Services.GetRequiredService<IClioRunExecutor>()
			.RunAsync(tool, JsonSerializer.SerializeToElement(arguments), destructiveSurface: true, context, CancellationToken.None).AsTask());
		string text = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));
		TestContext.Out.WriteLine($"{tool} as {user}: {text}");
		return JsonDocument.Parse(text).RootElement;
	}
}
