using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Creatio;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Long tools that answer at their response deadline and go on working, for requests that bring their own credentials:
/// the rest of the work reaches the site of the request under its user; see <see cref="PassthroughHost"/>.
/// </summary>
[TestFixture(McpTransport.Http)]
[TestFixture(McpTransport.Stdio)]
[Category("Unit")]
[Property("Module", "McpServer")]
[NonParallelizable] // PassthroughHost and the standard error stream are process-wide
public sealed class PassthroughPastDeadlineTests(McpTransport transport) {

	private const string SchemaName = "UsrProbeStatus";
	private const string Author = "author";
	private const string OtherUser = "other-user";

	private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(100);
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

	private MockFileSystem _fileSystem;
	private PassthroughHost _host;
	private EntityTableStub _table;

	[SetUp]
	public void StartHost() {
		_fileSystem = new MockFileSystem();
		_host = new PassthroughHost(_fileSystem.Path.Combine(_fileSystem.Path.GetTempPath(), "clio-home"), _fileSystem, transport: transport);
		_table = new EntityTableStub(SchemaName);
		_host.RequestSite.Table = _table;
	}

	[TearDown]
	public async Task StopHost() {
		_table.Dispose();
		await _host.DisposeAsync();
	}

	[Test]
	[Description("Every operation of a sync-schemas batch reaches the site under the user of its request, also those that start after the call answered; the same batch sent again gets the result, and only that person does.")]
	public async Task SyncSchemas_ShouldFinishTheBatchSignedIn_WhenItOutlivesItsRequest() {
		// Arrange
		string[] rows = ["New", "In progress", "Done"];
		_table.StopsAt = rows[0];

		// Act
		SchemaSyncResponse answer = await SyncAsync(Author, rows);
		await _table.Stopped.WaitAsync(Patience);
		_host.ReceiveCredentials(OtherUser);
		_table.LetGo();
		SchemaSyncResponse result = await SyncUntilDoneAsync(Author, rows);
		IReadOnlyList<CreatioSiteRequest> requests = _host.RequestSite.TakeRequests();
		string journal = ReadJournal();
		await SyncUntilDoneAsync(OtherUser, rows);
		IReadOnlyList<CreatioSiteRequest> requestsOfAnother = _host.RequestSite.TakeRequests();

		// Assert
		answer.InProgress.Should().NotBeNull(because: "the batch was still at its first row when the deadline came");
		_table.Names.Should().Equal(rows, because: $"the operations after the answer are signed in like the first: {JsonSerializer.Serialize(result)}");
		result.Success.Should().BeTrue(because: $"every operation was done: {JsonSerializer.Serialize(result)}");
		result.EarlierRun.Should().NotBeNull(because: "the repeat gets the result of the first call");
		requests.Should().OnlyContain(request => request.User == Author, because: "nobody else asked for this work");
		_host.RegisteredSite.TakeRequests().Should().BeEmpty(because: "the request named no registered environment");
		requestsOfAnother.Should().NotBeEmpty(because: "a result belongs to the person who sent the batch, so for another one it runs")
			.And.OnlyContain(request => request.User == OtherUser, because: "the finished batch left nothing behind");
		journal.Should().Contain("finished", because: "the record of the batch is what the next lines look at")
			.And.NotContain(PassthroughHost.RequestPassword, because: "the record outlives the request, so it holds none of its credentials")
			.And.NotContain($"\"{Author}\"", because: "a record says what was done, not who may read it");
	}

	[TestCase("set-object-rights")]
	[TestCase("restart-by-environment-name")]
	[Description("A tool that waits for another call of the same person, and is answered meanwhile at its deadline, starts its work signed in as that person once it is its turn.")]
	public async Task Tool_ShouldStartSignedIn_WhenItsTurnComesAfterItsRequestEnded(string toolName) {
		// Arrange
		_host.ReceiveCredentials(Author);
		using ManualResetEventSlim isDone = new();
		Task otherCall = OccupyTheSite(await GetKeyAsync(), isDone);

		// Act
		string answer = JsonSerializer.Serialize(await StartAsync(toolName));
		_host.ReceiveCredentials(OtherUser);
		IReadOnlyList<CreatioSiteRequest> before = _host.RequestSite.TakeRequests();
		using CancellationTokenSource patience = new(Patience);
		Task signedIn = _host.RequestSite.WaitForRequestAsync(Author, patience.Token);
		isDone.Set();
		await otherCall;
		bool came = await Task.WhenAny(signedIn, Task.Delay(Patience)) == signedIn && signedIn.IsCompletedSuccessfully;

		// Assert
		before.Should().BeEmpty(because: $"it was not its turn yet; it answered: {answer}");
		came.Should().BeTrue(because: $"'{toolName}' said that it goes on: {answer}");
		_host.RequestSite.TakeRequests().Should().OnlyContain(request => request.User == Author,
			because: "the person who asked for it is the only one it may act for");
		_host.RegisteredSite.TakeRequests().Should().BeEmpty(because: "the request named no registered environment");
	}

	[TestCase("install-process-builder")]
	[TestCase("install-dashboards-migrator")]
	[Description("An install that fails after its call was answered is logged with the address of its site and without the credentials.")]
	public async Task Install_ShouldLogItsSite_WhenItFailsAfterItsRequestEnded(string toolName) {
		// Arrange
		_host.ReceiveCredentials(Author);
		_host.RequestSite.Answers = false;
		TextWriter original = Console.Error;
		using StringWriter written = new();
		Console.SetError(TextWriter.Synchronized(written));
		try {
			// Act
			CommandExecutionResult answer = (CommandExecutionResult)await StartAsync(toolName);
			_host.EndRequest();
			_host.RequestSite.Answers = true;
			SpinWait.SpinUntil(() => written.ToString().Contains("FAILED", StringComparison.Ordinal), Patience);

			// Assert
			answer.ExitCode.Should().Be(0, because: "the install was still running when the deadline came");
			written.ToString().Should().Contain($"[{toolName}] the install on '{_host.RequestSite.Url}' FAILED",
				because: "nobody waits for the answer any more, so the log has to say which site it was");
			written.ToString().Should().NotContain(PassthroughHost.RequestPassword, because: "a log holds no credentials");
		}
		finally {
			Console.SetError(original);
		}
	}

	[Test]
	[Description("The outcome of a restart that began after its call was answered is told to the person who asked for it, and to nobody else.")]
	public async Task RestartStatus_ShouldAnswerOnlyThePersonWhoAsked_WhenTheRestartOutlivesItsRequest() {
		// Arrange
		_host.ReceiveCredentials(Author);
		using ManualResetEventSlim isDone = new();
		Task otherCall = OccupyTheSite(await GetKeyAsync(), isDone);
		await StartAsync(RestartTool.RestartByEnvironmentNameToolName);
		_host.EndRequest();
		isDone.Set();
		await otherCall;
		RestartStatusTool status = Create<RestartStatusTool>();

		// Act
		_host.ReceiveCredentials(Author);
		RestartStatusResponse own;
		using CancellationTokenSource patience = new(Patience);
		do {
			await Task.Delay(20, patience.Token);
			own = await AskAsync(operationId: null);
		} while (own.Status == "running");
		_host.ReceiveCredentials(OtherUser);
		RestartStatusResponse ofAnother = await AskAsync(own.OperationId);

		// Assert
		own.Status.Should().Be("ready", because: "the site restarted and answers again");
		ofAnother.Status.Should().Be("not-found", because: "a restart is told only to the credentials it was asked with, also when somebody knows its id");

		Task<RestartStatusResponse> AskAsync(string operationId) =>
			_host.RunCallAsync(() => Task.FromResult(status.GetStatus(new RestartStatusArgs(null, operationId))));
	}

	// What the calls of the current person on the site wait for.
	private Task<string> GetKeyAsync() => _host.RunCallAsync(() =>
		Task.FromResult(_host.Services.GetRequiredService<IToolCommandResolver>().GetTenantKey(new EnvironmentOptions())));

	// Another call of the same person works on the site until the test says that it is done.
	private static Task OccupyTheSite(string key, ManualResetEventSlim isDone) {
		using ManualResetEventSlim isWorking = new();
		Task call = Task.Factory.StartNew(() => {
			lock (McpToolExecutionLock.GetLock(key)) {
				isWorking.Set();
				isDone.Wait(Patience);
			}
		}, TaskCreationOptions.LongRunning);
		isWorking.Wait(Patience);
		return call;
	}

	private Task<object> StartAsync(string toolName) => _host.RunCallAsync<object>(async () => toolName switch {
		SetObjectRightsTool.ToolName => await CreateSetObjectRights().SetObjectRights(
			new SetObjectRightsArgs(null, "Contact", EnableOperationPermissions: true), cancellationToken: _host.RequestToken),
		RestartTool.RestartByEnvironmentNameToolName =>
			await CreateRestart().RestartInstanceByName(cancellationToken: _host.RequestToken),
		InstallProcessBuilderTool.InstallProcessBuilderToolName =>
			await CreateInstallProcessBuilder().InstallProcessBuilder(new(null), cancellationToken: _host.RequestToken),
		InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName =>
			await CreateInstallDashboardsMigrator().InstallDashboardsMigrator(new(null), cancellationToken: _host.RequestToken),
		_ => throw new ArgumentOutOfRangeException(nameof(toolName), toolName, null)
	});

	private SetObjectRightsTool CreateSetObjectRights() {
		SetObjectRightsTool tool = Create<SetObjectRightsTool>();
		tool.ResponseDeadlineOverride = Deadline;
		return tool;
	}

	private RestartTool CreateRestart() {
		RestartTool tool = Create<RestartTool>();
		tool.ResponseDeadlineOverride = Deadline;
		return tool;
	}

	private InstallProcessBuilderTool CreateInstallProcessBuilder() {
		InstallProcessBuilderTool tool = Create<InstallProcessBuilderTool>();
		tool.ResponseDeadlineOverride = Deadline;
		return tool;
	}

	private InstallDashboardsMigratorTool CreateInstallDashboardsMigrator() {
		InstallDashboardsMigratorTool tool = Create<InstallDashboardsMigratorTool>();
		tool.ResponseDeadlineOverride = Deadline;
		return tool;
	}

	private T Create<T>() => ActivatorUtilities.CreateInstance<T>(_host.Services);

	// One operation per row: the object is made with the first, and each other row is an operation of its own.
	// Not async: the request has to stay the one of the caller's flow, which ends it.
	private Task<SchemaSyncResponse> SyncAsync(string user, IReadOnlyList<string> rows) {
		_host.ReceiveCredentials(user);
		string operations = string.Join(',', rows.Select((row, index) => index == 0
			? $$$"""{"type":"create-entity","schema-name":"{{{SchemaName}}}","title-localizations":{"en-US":"{{{SchemaName}}}"},"seed-rows":[{"values":{"Name":"{{{row}}}"}}]}"""
			: $$$"""{"type":"seed-data","schema-name":"{{{SchemaName}}}","seed-rows":[{"values":{"Name":"{{{row}}}"}}]}"""));
		SchemaSyncTool tool = Create<SchemaSyncTool>();
		tool.ResponseDeadlineOverride = Deadline;
		SchemaSyncArgs batch = JsonSerializer.Deserialize<SchemaSyncArgs>($$"""{"package-name":"UsrProbe","operations":[{{operations}}]}""");
		return _host.RunCallAsync(() => tool.SchemaSync(batch, null, null, _host.RequestToken));
	}

	private async Task<SchemaSyncResponse> SyncUntilDoneAsync(string user, IReadOnlyList<string> rows) {
		using CancellationTokenSource patience = new(Patience);
		SchemaSyncResponse answer;
		do {
			patience.Token.ThrowIfCancellationRequested();
			answer = await SyncAsync(user, rows);
		} while (answer.InProgress is not null);
		return answer;
	}

	private string ReadJournal() => string.Join('\n', _fileSystem.AllFiles
		.Where(file => file.Contains("sync-schemas-batches", StringComparison.Ordinal))
		.Select(file => _fileSystem.File.ReadAllText(file)));
}
