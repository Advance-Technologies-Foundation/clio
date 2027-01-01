using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// <c>clio mcp-server</c> with credentials in the <c>_meta</c> of a call, through the real process and its worker
/// processes. Two loopback stand-ins are the site of the call and the site registered as the active environment, which
/// such a call must never reach.
/// </summary>
/// <remarks>The unit fixture <c>PassthroughSiteReachTests</c> calls every tool this way without the process.</remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("mcp-server call credentials")]
[NonParallelizable]
public sealed class McpStdioCallCredentialsE2ETests {

	// Written out, not taken from clio: programs that start clio have this name in their code.
	private const string MetaKey = "com.creatio.clio/credentials";
	private const string Author = "author";
	private const string OtherUser = "other-user";
	private const string Password = "call-password-5f1c";
	private const string RegisteredName = "registered";

	private static readonly Dictionary<string, object?> NoArguments = [];

	private readonly ConcurrentQueue<string> _standardError = new();
	private CreatioSiteStub _site = null!;
	private CreatioSiteStub _registeredSite = null!;
	private McpServerSession _clio = null!;
	private CancellationTokenSource _patience = null!;
	private string _home = null!;
	private string _output = null!;

	[SetUp]
	public void CreateSites() {
		_site = new CreatioSiteStub();
		_registeredSite = new CreatioSiteStub();
		_home = Directory.CreateTempSubdirectory("clio-call-credentials-e2e-").FullName;
		_output = Directory.CreateTempSubdirectory("clio-call-credentials-e2e-output-").FullName;
		_patience = new CancellationTokenSource(TimeSpan.FromMinutes(3));
		_standardError.Clear();
	}

	[TearDown]
	public async Task DeleteSitesAsync() {
		if (_clio is not null) {
			await _clio.DisposeAsync();
		}
		_patience.Dispose();
		_site.Dispose();
		_registeredSite.Dispose();
		Directory.Delete(_home, recursive: true);
		Directory.Delete(_output, recursive: true);
	}

	[TestCase(true)]
	[TestCase(false)]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("A call with its own credentials works with the site they name")]
	[Description("Whether clio has a registered active environment or none, a call that brings credentials signs in with them to their site, whichever way the tool is called: by its name, by the name of a tool that tools/list leaves out, or through clio-run. The password stays out of clio's files, its log and the answers.")]
	public async Task Call_ShouldReachTheSiteOfItsCredentials(bool hasActiveEnvironment) {
		// Arrange
		await StartClioAsync(hasActiveEnvironment);
		JsonObject meta = MetaOf(_site.Url, Author);
		_clio.StartCapturingLogNotifications();

		// Act
		CallToolResult listed = await CallAsync(PageListTool.ToolName, NoArguments, meta);
		IReadOnlyList<CreatioSiteRequest> byName = _site.TakeRequests();
		CallToolResult hidden = await CallAsync(CheckThemingAccessTool.ToolName, NoArguments, meta);
		IReadOnlyList<CreatioSiteRequest> byHiddenName = _site.TakeRequests();
		CallToolResult ran = await RunAsync(CheckThemingAccessTool.ToolName, meta);
		IReadOnlyList<CreatioSiteRequest> throughClioRun = _site.TakeRequests();
		CallToolResult logged = await RunAsync(ClearThemesCacheTool.ToolName, meta);
		IReadOnlyList<CreatioSiteRequest> withLog = _site.TakeRequests();
		bool hasLog = await _clio.WaitForCapturedLogAsync(log => log.ToJsonString().Contains(ClearThemesCacheTool.ToolName, StringComparison.Ordinal),
			TimeSpan.FromSeconds(20), _patience.Token);

		// Assert
		foreach ((IReadOnlyList<CreatioSiteRequest> requests, CallToolResult answer) in
			new[] { (byName, listed), (byHiddenName, hidden), (throughClioRun, ran), (withLog, logged) }) {
			requests.Should().Contain(request => request.User == Author, because: $"the call is signed in as its user; it answered: {TextOf(answer)}")
				.And.OnlyContain(request => request.User == Author || request.User == null, because: "nobody else asked for this work");
		}
		_registeredSite.TakeRequests().Should().BeEmpty(because: "the call named no registered environment");
		hasLog.Should().BeTrue(because: $"what this command logs goes to the client, so there is a log to look into; the command answered: {TextOf(logged)}");
		foreach (string secret in new[] { Password, LongestWordOf(meta) }) {
			foreach (CallToolResult answer in new[] { listed, hidden, ran, logged }) {
				JsonSerializer.Serialize(answer).Should().NotContain(secret, because: "the answer goes to the agent, which must not see the credentials");
			}
			FilesWith(secret).Should().BeEmpty(because: "the credentials of a call are kept in memory only");
			_standardError.Concat(_clio.CapturedLogParams.Select(log => log.ToJsonString()))
				.Should().NotContain(line => line.Contains(secret, StringComparison.Ordinal), because: "a log holds no credentials");
		}
	}

	[TestCase(ODataReadTool.ToolName, TestName = "Calls_ShouldNotMix_WhenEachRunsInItsOwnWorker")]
	[TestCase(ODataReadToFileTool.ToolName, TestName = "Calls_ShouldNotMix_WhenTheyRunInOneProcess")]
	[AllureTag(ODataReadTool.ToolName)]
	[AllureName("Calls for different sites and users that run at once do not mix")]
	[Description("Calls that are open at the same time, each from a user of its own who reads an object of their own on one of two sites, all reach their site under their user.")]
	public async Task Calls_ShouldNotMix(string toolName) {
		// Arrange
		using CreatioSiteStub secondSite = new();
		await StartClioAsync(hasActiveEnvironment: true);
		async Task<string> ReadAsync(int number) {
			Dictionary<string, object?> arguments = new() { ["entity"] = $"UsrOf{number}" };
			string file = Path.Combine(_output, $"{number}.json");
			if (toolName == ODataReadToFileTool.ToolName) {
				arguments["output-file"] = file;
			}
			CallToolResult answer = await RunAsync(toolName, arguments, MetaOf(number % 2 == 0 ? _site.Url : secondSite.Url, $"{number}"));
			return File.Exists(file) ? await File.ReadAllTextAsync(file) : TextOf(answer);
		}

		// Act
		_site.Answers = secondSite.Answers = false;
		Task<string[]> reading = Task.WhenAll(Enumerable.Range(1, 12).Select(ReadAsync));
		await Task.WhenAll(WaitForTwoUsersAsync(_site), WaitForTwoUsersAsync(secondSite));
		_site.Answers = secondSite.Answers = true;
		string[] answers = await reading;

		// Assert
		answers.Select(answer => Regex.Match(answer, "\"ReadBy\":\\s*\"(\\d+)\"").Groups[1].Value)
			.Should().Equal(Enumerable.Range(1, 12).Select(number => $"{number}"), because: "every call gets the rows its own user read");
		ReadsOf(_site).Should().BeEquivalentTo(["2 reads UsrOf2", "4 reads UsrOf4", "6 reads UsrOf6", "8 reads UsrOf8", "10 reads UsrOf10", "12 reads UsrOf12"],
			because: "every user of this site read their own object, and nobody else came");
		ReadsOf(secondSite).Should().BeEquivalentTo(["1 reads UsrOf1", "3 reads UsrOf3", "5 reads UsrOf5", "7 reads UsrOf7", "9 reads UsrOf9", "11 reads UsrOf11"],
			because: "every user of the other site read their own object there");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "no call named a registered environment");
	}

	[Test]
	[AllureTag(CompileCreatioTool.CompileCreatioToolName)]
	[AllureName("The status of a compilation is told to the person who started it")]
	[Description("A compilation and the question about it are served by one worker process that stays; the question of another user of the same site does not get that person's compilation.")]
	public async Task CompileStatus_ShouldAnswerThePersonWhoAsked_WhenTheWorkerStays() {
		// Arrange
		await StartClioAsync(hasActiveEnvironment: true);

		// Act
		CallToolResult compiled = await RunAsync(CompileCreatioTool.CompileCreatioToolName, MetaOf(_site.Url, Author));
		IReadOnlyList<CreatioSiteRequest> compilation = _site.TakeRequests();
		CompileStatusResponse own = StatusOf(await RunAsync(CompileStatusTool.CompileStatusToolName, MetaOf(_site.Url, Author)));
		_site.TakeRequests();
		CompileStatusResponse ofAnother = StatusOf(await RunAsync(CompileStatusTool.CompileStatusToolName, MetaOf(_site.Url, OtherUser)));
		IReadOnlyList<CreatioSiteRequest> questionOfAnother = _site.TakeRequests();

		// Assert
		compilation.Should().Contain(request => request.User == Author, because: $"the site is compiled as the user of the call; it answered: {TextOf(compiled)}")
			.And.OnlyContain(request => request.User == Author || request.User == null, because: "nobody else asked for it");
		own.OperationId.Should().NotBeNull(because: $"the person who started the compilation is told about it, not '{own.Status}'");
		ofAnother.OperationId.Should().BeNull(because: $"another user did not start one; it was told '{ofAnother.Status}'");
		questionOfAnother.Should().OnlyContain(request => request.User == OtherUser || request.User == null,
			because: "the question is asked as the one who asks it");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "no call named a registered environment");
	}

	[TestCase("\"not-base64!\"", false, "cannot be used", TestName = "Call_ShouldBeRefused_WhenTheCredentialsAreBroken")]
	[TestCase("{\"login\":\"author\"}", false, "cannot be used", TestName = "Call_ShouldBeRefused_WhenTheCredentialsAreNotAString")]
	[TestCase(null, true, "not accepted when credential passthrough is enabled", TestName = "Call_ShouldBeRefused_WhenItAlsoNamesAnEnvironment")]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("A call whose credentials are broken or ambiguous is refused")]
	[Description("Credentials that cannot be read, and credentials next to the name of a registered environment, end the call before it contacts anybody.")]
	public async Task Call_ShouldBeRefused(string? brokenCredentials, bool namesEnvironment, string refusal) {
		// Arrange
		await StartClioAsync(hasActiveEnvironment: true);
		JsonObject meta = brokenCredentials is null
			? MetaOf(_site.Url, Author)
			: new JsonObject { [MetaKey] = JsonNode.Parse(brokenCredentials) };
		Dictionary<string, object?> arguments = namesEnvironment ? new() { ["environment-name"] = RegisteredName } : NoArguments;

		// Act
		CallToolResult answer = await CallAsync(PageListTool.ToolName, arguments, meta);

		// Assert
		TextOf(answer).Should().Contain(refusal, because: "the program has to learn why the call did not run");
		_registeredSite.TakeRequests().Should().BeEmpty(because: "a call that came with credentials never falls back to a registered environment");
		_site.TakeRequests().Should().BeEmpty(because: "the call is refused before it contacts a site");
	}

	[Test]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("A call without credentials works with a registered environment as before")]
	[Description("The same process serves calls with and without credentials; one without them that names a registered environment signs in with its stored credentials, also right after a call that brought its own.")]
	public async Task Call_ShouldReachTheRegisteredEnvironment_WhenItBringsNoCredentials() {
		// Arrange
		await StartClioAsync(hasActiveEnvironment: true);
		await CallAsync(PageListTool.ToolName, NoArguments, MetaOf(_site.Url, Author));
		_site.TakeRequests();

		// Act
		CallToolResult answer = await CallAsync(PageListTool.ToolName, new() { ["environment-name"] = RegisteredName }, meta: null);

		// Assert
		_registeredSite.TakeRequests().Should().Contain(request => request.User == "registered-user",
			because: $"the call named this environment; it answered: {TextOf(answer)}");
		_site.TakeRequests().Should().BeEmpty(because: "the credentials of the call before went with its answer");
	}

	private async Task StartClioAsync(bool hasActiveEnvironment) {
		await File.WriteAllTextAsync(Path.Combine(_home, "appsettings.json"), JsonSerializer.Serialize(new {
			Autoupdate = false,
			ActiveEnvironmentKey = hasActiveEnvironment ? RegisteredName : null,
			Environments = hasActiveEnvironment
				? new Dictionary<string, object> {
					[RegisteredName] = new { Uri = _registeredSite.Url, Login = "registered-user", Password = "registered-password", IsNetCore = true }
				}
				: []
		}), _patience.Token);
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = _home;
		_clio = await McpServerSession.StartAsync(settings, elicitationHandler: null, _patience.Token, _standardError.Enqueue);
	}

	private Task<CallToolResult> CallAsync(string toolName, Dictionary<string, object?> arguments, JsonObject? meta) =>
		SendAsync(toolName, new() { ["args"] = arguments }, meta);

	private Task<CallToolResult> RunAsync(string toolName, JsonObject meta) => RunAsync(toolName, NoArguments, meta);

	private Task<CallToolResult> RunAsync(string toolName, Dictionary<string, object?> arguments, JsonObject meta) =>
		SendAsync(ClioRunTool.ToolName, new() { ["command"] = toolName, ["args"] = arguments }, meta);

	private async Task<CallToolResult> SendAsync(string toolName, Dictionary<string, object?> arguments, JsonObject? meta) =>
		await _clio.Client.CallToolAsync(toolName, arguments, options: new RequestOptions { Meta = meta },
			cancellationToken: _patience.Token);

	private static JsonObject MetaOf(string url, string user) => new() {
		[MetaKey] = McpHttpServerSession.EncodeLoginPasswordCredentials(url, user, Password, isNetCore: true)
	};

	// While the site does not answer, two users at once mean that their calls are open at the same time.
	private async Task WaitForTwoUsersAsync(CreatioSiteStub site) {
		HashSet<string> users = [];
		while (users.Count < 2) {
			await Task.Delay(TimeSpan.FromMilliseconds(20), _patience.Token);
			users.UnionWith(site.TakeRequests().Select(request => request.User).OfType<string>());
		}
	}

	// Base64 has signs that JSON writes in another way, so a part without them is looked for.
	private static string LongestWordOf(JsonObject meta) =>
		meta[MetaKey]!.GetValue<string>().Split('+', '/', '=').MaxBy(word => word.Length)!;

	private static IEnumerable<string> ReadsOf(CreatioSiteStub site) => site.TakeRequests()
		.Select(request => (request.User, Object: Regex.Match(request.Path, @"UsrOf\d+").Value))
		.Where(read => read.Object.Length > 0)
		.Select(read => $"{read.User} reads {read.Object}")
		.Distinct();

	private static string TextOf(CallToolResult answer) =>
		string.Join('\n', answer.Content.OfType<TextContentBlock>().Select(block => block.Text)) + answer.StructuredContent;

	private static CompileStatusResponse StatusOf(CallToolResult answer) =>
		EntitySchemaStructuredResultParser.Extract<CompileStatusResponse>(answer);

	private string[] FilesWith(string text) => [.. Directory.EnumerateFiles(_home, "*", SearchOption.AllDirectories)
		.Where(file => File.ReadAllText(file).Contains(text, StringComparison.Ordinal))];
}
