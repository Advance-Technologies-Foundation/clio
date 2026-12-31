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
/// A sync-schemas batch whose clio process ends between two rows and that is sent again to a new process. A loopback
/// stand-in keeps the rows, so the test sees what the site has in the end.
/// </summary>
/// <remarks>The unit fixture <c>SchemaSyncRepeatedSeedTests</c> covers the other cases without a process.</remarks>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
// [AllureNUnit] is intentionally omitted, as in McpHttpHybridSessionModeE2ETests: its synchronization context deadlocks
// the disposal of the real child HTTP process.
[AllureFeature(SchemaSyncTool.ToolName)]
[NonParallelizable]
public sealed class McpHttpInterruptedSchemaSyncE2ETests {

	private const string PlatformApiKey = "e2e-platform-key";
	private const string SchemaName = "UsrProbeStatus";

	private CreatioSiteStub _site = null!;
	private EntityTableStub _table = null!;
	private McpE2ESettings _settings = null!;
	private string _home = null!;

	[SetUp]
	public async Task CreateSiteAsync() {
		_table = new EntityTableStub(SchemaName);
		_site = new CreatioSiteStub { Table = _table };
		_home = Directory.CreateTempSubdirectory("clio-interrupted-sync-e2e-").FullName;
		await File.WriteAllTextAsync(Path.Combine(_home, "appsettings.json"), """{"Autoupdate":false,"Environments":{}}""");
		_settings = TestConfiguration.Load();
		_settings.ProcessEnvironmentVariables["CLIO_HOME"] = _home;
	}

	[TearDown]
	public void DeleteSite() {
		_table.Dispose();
		_site.Dispose();
		Directory.Delete(_home, recursive: true);
	}

	[Test]
	[AllureTag(SchemaSyncTool.ToolName)]
	[AllureName("A batch that was cut off between two rows is finished by its repeat")]
	[Description("After the clio process ended between two rows, a new process says that the outcome is unknown, and the same batch with run-again writes the rows that are missing, each of them once.")]
	public async Task SyncSchemas_ShouldWriteTheMissingRows_WhenTheProcessEndedBetweenTwoRows() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(3));
		string[] rows = ["New", "In progress", "Done"];
		await CutOffAsync(rows, stopsAt: "In progress", cts.Token);
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token);
		await using McpClient client = await ConnectAsync(server, cts.Token);

		// Act
		JsonElement sentAgain = await SyncAsync(client, rows, runAgain: false, cts.Token);
		IReadOnlyList<string?> afterSentAgain = _table.Names;
		JsonElement finished = await SyncAsync(client, rows, runAgain: true, cts.Token);

		// Assert
		sentAgain.GetProperty("success").GetBoolean().Should().BeFalse(because: $"nobody knows how far the first run came: {sentAgain}");
		sentAgain.TryGetProperty("outcome-unknown", out _).Should().BeTrue(because: $"the caller has to learn that: {sentAgain}");
		afterSentAgain.Should().Equal(["New"], because: "the first run was cut off there, and the second call applies nothing");
		_table.Names.Should().Equal(rows, because: $"the missing rows are written and none is written twice; clio answered: {finished}");
		_table.BoundRows.Should().Be(rows.Length, because: "the package has to ship every row of the batch");
		finished.GetProperty("success").GetBoolean().Should().BeTrue(because: $"nothing of the batch is left to do: {finished}");
	}

	[Test]
	[AllureTag(SchemaSyncTool.ToolName)]
	[AllureName("A row without a key is not written by a repeat, and the answer says so first")]
	[Description("A row with neither a Name nor an Id may have been written by the run that was cut off, so the repeat leaves it out, answers success:false and begins with not-done.")]
	public async Task SyncSchemas_ShouldBeginWithWhatIsNotDone_WhenARowHasNoKey() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(3));
		string?[] rows = [null, "New"];
		await CutOffAsync(rows, stopsAt: "New", cts.Token);
		await using McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cts.Token);
		await using McpClient client = await ConnectAsync(server, cts.Token);

		// Act
		JsonElement answer = await SyncAsync(client, rows, runAgain: true, cts.Token);

		// Assert
		answer.ToString().Should().StartWith("{\"success\":false,\"not-done\":\"NOT DONE",
			because: "a caller that reads only the beginning must not take the batch for finished");
		_table.Names.Count(name => name is null).Should().BeLessThanOrEqualTo(1, because: "the row may be there from the first run");
		_table.Names.Should().ContainSingle(name => name == "New", because: "the row with a Name was missing");
	}

	// The stand-in keeps the insert of one row waiting, and the process is killed there.
	private async Task CutOffAsync(IReadOnlyList<string?> rows, string stopsAt, CancellationToken cancellationToken) {
		_table.StopsAt = stopsAt;
		await using (McpHttpServerSession server = await McpHttpServerSession.StartAsync(_settings, PlatformApiKey, cancellationToken)) {
			McpClient client = await ConnectAsync(server, cancellationToken);
			Task<JsonElement> lost = SyncAsync(client, rows, runAgain: false, cancellationToken);
			Task first = await Task.WhenAny(_table.Stopped, lost);
			first.Should().BeSameAs(_table.Stopped, because: "the first run has to reach that row before it is cut off; "
				+ $"clio answered: {(lost.IsCompletedSuccessfully ? await lost : lost.Exception?.Message)}");
			_ = lost.ContinueWith(answer => _ = answer.Exception, TaskScheduler.Default);
		}
		_table.StopsAt = null;
	}

	private async Task<McpClient> ConnectAsync(McpHttpServerSession server, CancellationToken cancellationToken) =>
		await server.ConnectAsync(PlatformApiKey, McpHttpServerSession.EncodeLoginPasswordCredentials(
			_site.Url, "author", "request-password", isNetCore: true), cancellationToken);

	private static async Task<JsonElement> SyncAsync(McpClient client, IReadOnlyList<string?> rows, bool runAgain,
		CancellationToken cancellationToken) {
		Dictionary<string, object?> arguments = new() {
			["package-name"] = "UsrProbe",
			["operations"] = new[] {
				new Dictionary<string, object?> {
					["type"] = "create-entity",
					["schema-name"] = SchemaName,
					["title-localizations"] = new Dictionary<string, string> { ["en-US"] = SchemaName },
					["seed-rows"] = rows.Select(row => new Dictionary<string, object?> {
						["values"] = row is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["Name"] = row }
					}).ToArray()
				}
			}
		};
		if (runAgain) {
			arguments["run-again"] = true;
		}
		CallToolResult result = await client.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = SchemaSyncTool.ToolName, ["args"] = arguments },
			cancellationToken: cancellationToken);
		string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
		return JsonDocument.Parse(text).RootElement.Clone();
	}
}
