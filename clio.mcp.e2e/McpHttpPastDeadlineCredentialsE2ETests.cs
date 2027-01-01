using System.Diagnostics;
using System.Text.Json;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Work of a real <c>mcp-http</c> process that goes on after its call was answered at the response deadline, for
/// requests that bring their own credentials. A loopback stand-in keeps the rows and remembers who sent what.
/// </summary>
/// <remarks>The unit fixture <c>PassthroughPastDeadlineTests</c> covers the other tools without a process.</remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
// [AllureNUnit] is intentionally omitted, as in McpHttpHybridSessionModeE2ETests: its synchronization context deadlocks
// the disposal of the real child HTTP process.
[AllureFeature(SchemaSyncTool.ToolName)]
[NonParallelizable]
public sealed class McpHttpPastDeadlineCredentialsE2ETests {

	private const string PlatformApiKey = "e2e-platform-key";
	private const string SchemaName = "UsrProbeStatus";
	private const string Author = "author";
	private const string Colleague = "colleague";
	private const string Password = "request-password";
	private const string DeadlineVariable = "CLIO_MCP_RESPONSE_DEADLINE_SECONDS";

	// Before 2026-07-28 a client keeps a session, and the two get their answers and their cancellation in other ways.
	private const string SessionProtocol = "2025-11-25";
	private const string CurrentProtocol = "2026-07-28";

	private static readonly TimeSpan TestTime = TimeSpan.FromMinutes(3);

	private CreatioSiteStub _site = null!;
	private Dictionary<string, EntityTableStub> _tables = null!;
	private McpE2ESettings _settings = null!;
	private string _home = null!;

	[SetUp]
	public async Task CreateSiteAsync() {
		_site = new CreatioSiteStub();
		_tables = _site.TablesByUser;
		foreach (string user in (string[])[Author, Colleague]) {
			_tables[user] = new EntityTableStub(SchemaName);
		}
		_home = Directory.CreateTempSubdirectory("clio-past-deadline-e2e-").FullName;
		await File.WriteAllTextAsync(Path.Combine(_home, "appsettings.json"), """{"Autoupdate":false,"Environments":{}}""");
		_settings = TestConfiguration.Load();
		_settings.ProcessEnvironmentVariables["CLIO_HOME"] = _home;
		_settings.ProcessEnvironmentVariables[DeadlineVariable] = "2";
	}

	[TearDown]
	public void DeleteSite() {
		foreach (EntityTableStub table in _tables.Values) {
			table.Dispose();
		}
		_site.Dispose();
		Directory.Delete(_home, recursive: true);
	}

	[TestCase(SessionProtocol)]
	[TestCase(CurrentProtocol)]
	[AllureTag(SchemaSyncTool.ToolName)]
	[AllureName("A batch that outlives its answer is finished under the sign-in of its request")]
	[Description("The operations that start after the call was answered reach the site signed in as the person who sent the batch, the same batch sent again gets the result, and neither the log nor clio's files hold the password.")]
	public async Task SyncSchemas_ShouldFinishSignedIn_WhenTheBatchOutlivesItsAnswer(string protocol) {
		// Arrange
		using CancellationTokenSource cts = new(TestTime);
		string[] rows = ["New", "In progress", "Done"];
		_tables[Author].StopsAt = rows[0];
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token);
		await using McpClient client = await ConnectAsync(server, Author, protocol, cts.Token);
		await using McpClient colleague = await ConnectAsync(server, Colleague, protocol, cts.Token);

		// Act
		JsonElement answer = await SyncAsync(client, rows, cts.Token);
		_tables[Author].LetGo();
		JsonElement result = await SyncUntilDoneAsync(client, rows, cts.Token);
		IReadOnlyList<CreatioSiteRequest> requests = _site.TakeRequests();
		await SyncUntilDoneAsync(colleague, rows, cts.Token);

		// Assert
		IsInProgress(answer).Should().BeTrue(because: $"the first row was not written yet: {answer}");
		_tables[Author].Names.Should().Equal(rows, because: $"the batch goes on after the answer; its result was: {result}");
		result.GetProperty("success").GetBoolean().Should().BeTrue(because: $"every operation was done: {result}");
		result.TryGetProperty("earlier-run", out _).Should().BeTrue(because: $"the repeat gets the result of the first call: {result}");
		requests.Should().OnlyContain(request => request.User == Author, because: "nobody else sent anything yet");
		_tables[Colleague].Names.Should().Equal(rows,
			because: "a result belongs to the person whose batch it was, so the same batch of a colleague runs");
		AssertNoPassword(server);
	}

	[Test]
	[AllureTag(SchemaSyncTool.ToolName)]
	[AllureName("Two people's batches outlive their answers at once, each under its own sign-in")]
	[Description("Two batches that go on at the same time after both calls were answered write only the rows of their own person: no request ever arrives under the other's sign-in.")]
	public async Task SyncSchemas_ShouldKeepPeopleApart_WhenTwoBatchesOutliveTheirAnswers() {
		// Arrange
		using CancellationTokenSource cts = new(TestTime);
		string[] people = [Author, Colleague];
		Dictionary<string, string[]> rows = people.ToDictionary(user => user,
			user => Enumerable.Range(1, 12).Select(number => $"{user} {number}").ToArray());
		foreach (string user in people) {
			_tables[user].StopsAt = rows[user][0];
		}
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token);
		await using McpClient author = await ConnectAsync(server, Author, CurrentProtocol, cts.Token);
		await using McpClient colleague = await ConnectAsync(server, Colleague, CurrentProtocol, cts.Token);
		McpClient ClientOf(string user) => user == Author ? author : colleague;

		// Act
		JsonElement[] answers = await Task.WhenAll(people.Select(user => SyncAsync(ClientOf(user), rows[user], cts.Token)));
		foreach (string user in people) {
			_tables[user].LetGo();
		}
		JsonElement[] results = await Task.WhenAll(people.Select(user => SyncUntilDoneAsync(ClientOf(user), rows[user], cts.Token)));

		// Assert
		answers.Should().OnlyContain(answer => IsInProgress(answer),
			because: "both batches were at their first row when the deadline came");
		foreach (string user in people) {
			_tables[user].Names.Should().Equal(rows[user],
				because: $"every row of {user}, and no other, is written under the sign-in of {user}: {string.Join('\n', results)}");
		}
		_site.TakeRequests().Should().OnlyContain(request => people.Contains(request.User), because: "each request is somebody's");
		AssertNoPassword(server);
	}

	[TestCase(SessionProtocol)]
	[TestCase(CurrentProtocol)]
	[AllureTag(SchemaSyncTool.ToolName)]
	[AllureName("A cancelled batch stops")]
	[Description("A batch whose call is cancelled while a row is written does not go on to its end, and sent again it says that its outcome is unknown.")]
	public async Task SyncSchemas_ShouldStop_WhenTheCallIsCancelled(string protocol) {
		// Arrange
		using CancellationTokenSource cts = new(TestTime);
		_settings.ProcessEnvironmentVariables[DeadlineVariable] = "60";
		string[] rows = Enumerable.Range(1, 12).Select(number => $"Row {number}").ToArray();
		_tables[Author].StopsAt = rows[0];
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token);
		await using McpClient client = await ConnectAsync(server, Author, protocol, cts.Token);
		using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
		JsonRpcRequest request = new() {
			Id = new RequestId("batch"),
			Method = RequestMethods.ToolsCall,
			Params = JsonSerializer.SerializeToNode(new {
				name = ClioRunDestructiveTool.ToolName,
				arguments = new { command = SchemaSyncTool.ToolName, args = BatchOf(rows) }
			})
		};
		Task call = client.SendRequestAsync(request, caller.Token);
		await _tables[Author].Stopped.WaitAsync(cts.Token);

		// Act
		if (protocol == SessionProtocol) {
			// With a session a closed connection cancels nothing, so the client names the call it gives up.
			await client.SendNotificationAsync(NotificationMethods.CancelledNotification,
				new CancelledNotificationParams { RequestId = request.Id }, cancellationToken: cts.Token);
		}
		await caller.CancelAsync();
		await call.Invoking(cancelled => cancelled).Should().ThrowAsync<OperationCanceledException>(because: "the caller gave up");
		// Gives the server the time to read the cancel, which nothing answers.
		await client.ListToolsAsync(cancellationToken: cts.Token);
		_tables[Author].LetGo();
		JsonElement repeat = await SyncUntilDoneAsync(client, rows, cts.Token);

		// Assert
		repeat.TryGetProperty("outcome-unknown", out _).Should().BeTrue(because: $"the batch ended without a result: {repeat}");
		_tables[Author].Names.Should().HaveCountLessThan(rows.Length, because: "a batch nobody waits for does not go on");
		AssertNoPassword(server);
	}

	[Test]
	[AllureTag(ApplicationSectionCreateTool.ApplicationSectionCreateToolName)]
	[AllureName("A section whose turn comes after its answer is created under the sign-in of its request")]
	[Description("create-app-section waits while a batch of the same person runs, is answered at the deadline, and then starts its work signed in as that person.")]
	public async Task CreateAppSection_ShouldStartSignedIn_WhenItsTurnComesAfterItsAnswer() {
		// Arrange
		using CancellationTokenSource cts = new(TestTime);
		_tables[Author].StopsAt = "New";
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token);
		await using McpClient client = await ConnectAsync(server, Author, CurrentProtocol, cts.Token);
		await SyncAsync(client, ["New"], cts.Token);
		List<CreatioSiteRequest> requests = [.. _site.TakeRequests()];
		bool AsksForTheApplication(CreatioSiteRequest request) => request.Table == "SysInstalledApp";
		bool askedBefore = requests.Exists(AsksForTheApplication);

		// Act
		JsonElement answer = await CallAsync(client, ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
			new() { ["application-code"] = "UsrProbe", ["caption"] = "Probe" }, cts.Token);
		_tables[Author].LetGo();
		Stopwatch waited = Stopwatch.StartNew();
		while (!requests.Exists(AsksForTheApplication) && waited.Elapsed < TimeSpan.FromSeconds(20)) {
			await Task.Delay(100, cts.Token);
			requests.AddRange(_site.TakeRequests());
		}

		// Assert
		askedBefore.Should().BeFalse(because: "only create-app-section looks for the application");
		answer.GetProperty("section-created").GetString().Should().Be("in-progress", because: $"it was not its turn yet: {answer}");
		requests.Where(AsksForTheApplication).Should().NotBeEmpty(because: $"the call said that it goes on; clio wrote: {server.Output}")
			.And.OnlyContain(request => request.User == Author, because: "the person who asked for the section is the only one it may act for");
	}

	private async Task<McpClient> ConnectAsync(McpHttpServerSession server, string user, string protocol, CancellationToken cancellationToken) =>
		await server.ConnectAsync(PlatformApiKey, McpHttpServerSession.EncodeLoginPasswordCredentials(
			_site.Url, user, Password, isNetCore: true), cancellationToken, protocol);

	private static Task<JsonElement> SyncAsync(McpClient client, IReadOnlyList<string> rows, CancellationToken cancellationToken) =>
		CallAsync(client, SchemaSyncTool.ToolName, BatchOf(rows), cancellationToken);

	// The object is made by the first operation, and each other row is an operation of its own.
	private static Dictionary<string, object?> BatchOf(IReadOnlyList<string> rows) => new() {
		["package-name"] = "UsrProbe",
		["operations"] = rows.Select((row, index) => {
			Dictionary<string, object?> operation = new() {
				["type"] = index == 0 ? "create-entity" : "seed-data",
				["schema-name"] = SchemaName,
				["seed-rows"] = new[] { new { values = new Dictionary<string, string> { ["Name"] = row } } }
			};
			if (index == 0) {
				operation["title-localizations"] = new Dictionary<string, string> { ["en-US"] = SchemaName };
			}
			return operation;
		}).ToArray()
	};

	private static async Task<JsonElement> SyncUntilDoneAsync(McpClient client, IReadOnlyList<string> rows, CancellationToken cancellationToken) {
		JsonElement answer;
		do {
			answer = await SyncAsync(client, rows, cancellationToken);
		} while (IsInProgress(answer));
		return answer;
	}

	private static bool IsInProgress(JsonElement answer) => answer.TryGetProperty("in-progress", out _);

	// Asks for progress, so the work also reports its later stages on the request that has been answered.
	private static async Task<JsonElement> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments,
		CancellationToken cancellationToken) {
		CallToolResult result = await client.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = tool, ["args"] = arguments },
			new Progress<ProgressNotificationValue>(), cancellationToken: cancellationToken);
		string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
		return JsonDocument.Parse(text).RootElement.Clone();
	}

	private void AssertNoPassword(McpHttpServerSession server) {
		server.Output.Should().NotContain(Password, because: "a log holds no credentials");
		foreach (string file in Directory.EnumerateFiles(_home, "*", SearchOption.AllDirectories)) {
			File.ReadAllText(file).Should().NotContain(Password, because: $"the credentials of a request are not stored, also not in {file}");
		}
	}
}
