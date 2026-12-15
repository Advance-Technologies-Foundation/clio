using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// GH-2118: the same sync-schemas batch sent again after an in-progress answer gets the first run's result instead of
/// applying the batch, and seed-data rows without a key, a second time.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class SchemaSyncBatchJournalTests {
	private const string Root = "/clio/mcp";
	private const int FirstProcess = 100;
	private const int SecondProcess = 200;
	private static readonly DateTime ProcessStart = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

	private MockFileSystem _fileSystem = null!;
	private IProcessLivenessProbe _liveness = null!;
	private CountingSeedCommand _seed = null!;
	private IToolCommandResolver _resolver = null!;

	[SetUp]
	public void SetUp() {
		_fileSystem = new MockFileSystem();
		_liveness = Substitute.For<IProcessLivenessProbe>();
		_liveness.IsAlive(Arg.Any<int>(), Arg.Any<DateTimeOffset?>()).Returns(false);
		_seed = new CountingSeedCommand();
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-a");
		_resolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>()).Returns(_seed);
	}

	[TearDown]
	public void TearDown() => _seed.Release.Set();

	[Test]
	[Description("GH-2118: the same batch sent while the first run goes on waits for it and answers its result; the rows are inserted once.")]
	public async Task SchemaSync_ShouldAnswerTheFirstRunsResult_WhenTheSameBatchComesWhileItRuns() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		SchemaSyncResponse first = await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		Task<SchemaSyncResponse> repeated = Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Act
		_seed.Release.Set();
		SchemaSyncResponse response = await repeated;

		// Assert
		first.InProgress.Should().ContainAll("submit the same batch once more, unchanged", "not applied again",
			"answers its result", "A changed batch is a new run");
		first.InProgress.Should().NotContain("Leave out seed-data rows");
		_seed.Invocations.Should().Be(1, because: "the repeated batch must not insert the rows again");
		response.Success.Should().BeTrue();
		response.Results.Should().ContainSingle().Which.Type.Should().Be("seed-data");
		response.EarlierRun.Should().Contain("did not apply the batch again");
	}

	[Test]
	[Description("GH-2118: the same batch sent after the first run ended, before anyone received its result, answers that result; the rows are inserted once.")]
	public async Task SchemaSync_ShouldAnswerTheFirstRunsResult_WhenTheSameBatchComesAfterItEnded() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");

		// Act
		SchemaSyncResponse response = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		_seed.Invocations.Should().Be(1);
		response.Success.Should().BeTrue();
		response.EarlierRun.Should().NotBeNull();
	}

	[Test]
	[Description("GH-2118: once a caller received a result, the same batch is a new run, so the rows can be inserted again on purpose.")]
	public async Task SchemaSync_ShouldRunTheBatchAgain_WhenItsResultWasReceived() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		_seed.Release.Set();
		SchemaSyncResponse first = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Act
		SchemaSyncResponse again = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		first.EarlierRun.Should().BeNull(because: "the first caller received the result of its own run");
		again.EarlierRun.Should().BeNull();
		_seed.Invocations.Should().Be(2, because: "a received result does not stop the same batch from running");
		_fileSystem.AllFiles.Should().NotContain(file => file.EndsWith(".json"),
			because: "a received result is not kept");
	}

	[TestCase("dev", "UsrPkg", "Drama", TestName = "SchemaSync_ShouldRunItsOwnBatch_WhenTheOperationsDiffer")]
	[TestCase("dev", "UsrOther", "Fiction", TestName = "SchemaSync_ShouldRunItsOwnBatch_WhenThePackageDiffers")]
	[TestCase("prod", "UsrPkg", "Fiction", TestName = "SchemaSync_ShouldRunItsOwnBatch_WhenTheEnvironmentDiffers")]
	[Description("GH-2118: a changed batch, another package or another environment is a run of its own.")]
	public async Task SchemaSync_ShouldRunItsOwnBatch_WhenTheBatchDiffers(string environment, string package,
		string genre) {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");

		// Act
		SchemaSyncResponse response = await Tool(journal, deadlineMs: 5000)
			.SchemaSync(SeedGenres(environment, package, genre));

		// Assert
		response.EarlierRun.Should().BeNull();
		_seed.Invocations.Should().Be(2);
	}

	[Test]
	[Description("GH-2118: a failed batch hands its result back once; sent after that, it runs again, as resume-plan describes.")]
	public async Task SchemaSync_ShouldHandBackAFailureOnce_ThenRunAgain() {
		// Arrange
		_seed.ExitCode = 1;
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");

		// Act
		SchemaSyncResponse handedBack = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());
		SchemaSyncResponse again = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		handedBack.Success.Should().BeFalse();
		handedBack.EarlierRun.Should().NotBeNull(because: "the failure is the first run's result");
		again.EarlierRun.Should().BeNull();
		_seed.Invocations.Should().Be(2, because: "after its failure was received, the batch runs again");
	}

	[Test]
	[Description("GH-2118: after a clio restart the repeated batch answers that the first run's outcome is unknown and inserts nothing.")]
	public async Task SchemaSync_ShouldSayTheOutcomeIsUnknown_WhenTheProcessThatRanItStopped() {
		// Arrange
		SchemaSyncBatchJournal stopped = Journal(FirstProcess);
		await Tool(stopped, deadlineMs: 200).SchemaSync(SeedGenres());
		SchemaSyncBatchJournal restarted = Journal(SecondProcess);

		// Act
		SchemaSyncResponse response = await Tool(restarted, deadlineMs: 5000).SchemaSync(SeedGenres());
		_seed.Release.Set();
		SchemaSyncResponse next = await Tool(restarted, deadlineMs: 5000).SchemaSync(SeedGenres(genre: "Drama"));

		// Assert
		_seed.Invocations.Should().Be(2, because: "the restarted clio ran only the other batch");
		response.Success.Should().BeFalse();
		response.Results.Should().BeEmpty();
		response.OutcomeUnknown.Should().StartWith("OUTCOME UNKNOWN — the same sync-schemas batch on 'dev' started at ");
		response.OutcomeUnknown.Should().ContainAll("stopped before it recorded a result", "This call applied nothing");
		next.OutcomeUnknown.Should().BeNull();
		JsonSerializer.Serialize(response).Should().Contain("\"outcome-unknown\":\"OUTCOME UNKNOWN");
	}

	[Test]
	[Description("GH-2118: while another clio process that is still alive runs the batch, the call waits for its record and answers its result.")]
	public async Task SchemaSync_ShouldAnswerTheResultOfAnotherProcess_WhenItEndsWithinTheDeadline() {
		// Arrange
		_liveness.IsAlive(FirstProcess, Arg.Any<DateTimeOffset?>()).Returns(true);
		SchemaSyncBatchJournal running = Journal(FirstProcess);
		await Tool(running, deadlineMs: 200).SchemaSync(SeedGenres());
		SchemaSyncTool other = Tool(Journal(SecondProcess), deadlineMs: 5000);
		other.OtherProcessPollInterval = TimeSpan.FromMilliseconds(20);
		Task<SchemaSyncResponse> repeated = other.SchemaSync(SeedGenres());

		// Act
		_seed.Release.Set();
		SchemaSyncResponse response = await repeated;

		// Assert
		_seed.Invocations.Should().Be(1);
		response.Success.Should().BeTrue();
		response.EarlierRun.Should().NotBeNull();
		response.Results.Should().ContainSingle();
	}

	[Test]
	[Description("GH-2118: a stored result reads back as the response the run returned.")]
	public async Task SchemaSync_ShouldHandBackTheStoredResultUnchanged() {
		// Arrange
		_seed.ExitCode = 1;
		_seed.Release.Set();
		SchemaSyncResponse direct = await Tool(Journal(FirstProcess), deadlineMs: 5000).SchemaSync(SeedGenres());
		_seed.Release.Reset();
		await Tool(Journal(FirstProcess), deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");

		// Act
		SchemaSyncResponse stored = await Tool(Journal(SecondProcess), deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		stored.EarlierRun.Should().NotBeNull();
		System.Text.Json.Nodes.JsonObject storedJson = JsonSerializer.SerializeToNode(stored)!.AsObject();
		storedJson.Remove("earlier-run");
		storedJson.ToJsonString().Should().Be(JsonSerializer.Serialize(direct));
	}

	[Test]
	[NonParallelizable]
	[Description("GH-2118: the container gives sync-schemas the batch journal, so the fix is on wherever the tool is built by clio.")]
	public void SchemaSync_ShouldGetTheBatchJournal_FromTheContainer() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		try {
			MockFileSystem fileSystem = Clio.Tests.Infrastructure.TestFileSystem.MockFileSystem();
			SettingsRepository.FileSystem = fileSystem;
			Microsoft.Extensions.DependencyInjection.IServiceCollection services =
				new Microsoft.Extensions.DependencyInjection.ServiceCollection();
			new BindingsModule(fileSystem).RegisterInto(services);
			using Microsoft.Extensions.DependencyInjection.ServiceProvider provider =
				Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions
					.BuildServiceProvider(services);

			// Act
			SchemaSyncTool tool = Microsoft.Extensions.DependencyInjection.ActivatorUtilities
				.CreateInstance<SchemaSyncTool>(provider);

			// Assert
			tool.KeepsBatchJournal.Should().BeTrue();
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("GH-2118: when the journal cannot be written the batch still runs, and its in-progress note keeps the old advice, since a re-submit may apply it again.")]
	public async Task SchemaSync_ShouldRunAndKeepTheOldAdvice_WhenTheJournalCannotBeWritten() {
		// Arrange
		ISchemaSyncBatchJournal broken = Substitute.For<ISchemaSyncBatchJournal>();
		broken.Begin(Arg.Any<SchemaSyncArgs>(), Arg.Any<Func<Task<SchemaSyncBatchOutcome>>>())
			.Returns(_ => throw new System.IO.IOException("disk full"));

		// Act
		SchemaSyncResponse response = await Tool(broken, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();

		// Assert
		response.InProgress.Should().Contain("Leave out seed-data rows that have neither a Name nor an Id");
		SpinWait.SpinUntil(() => _seed.Invocations == 1, TimeSpan.FromSeconds(10)).Should().BeTrue(
			because: "the batch runs without the journal");
	}

	private SchemaSyncBatchJournal Journal(int processId) =>
		new(_fileSystem, new PassThroughGate(), _liveness, TimeProvider.System, Root, processId, ProcessStart);

	private SchemaSyncTool Tool(ISchemaSyncBatchJournal journal, int deadlineMs) {
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		return new SchemaSyncTool(_resolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>(), batchJournal: journal) {
			ResponseDeadlineOverride = TimeSpan.FromMilliseconds(deadlineMs)
		};
	}

	private void WaitUntilRecorded(SchemaSyncArgs args, string state) {
		string path = $"{Root}/sync-schemas-batches/{SchemaSyncBatchJournal.KeyOf(args)}.json";
		SpinWait.SpinUntil(() => _fileSystem.File.Exists(path)
				&& _fileSystem.File.ReadAllText(path).Contains($"\"state\":\"{state}\""), TimeSpan.FromSeconds(10))
			.Should().BeTrue(because: $"the record should reach the {state} state");
	}

	private static SchemaSyncArgs SeedGenres(string environment = "dev", string package = "UsrPkg",
		string genre = "Fiction") =>
		new(environment, package, [
			new SchemaSyncOperation("seed-data", "UsrGenre", SeedRows: [
				new SchemaSyncSeedRow(new Dictionary<string, JsonElement> {
					["UsrCode"] = JsonSerializer.SerializeToElement(genre)
				})
			])
		]);

	private sealed class PassThroughGate : IInterprocessFileGate {
		private readonly object _lock = new();

		public T Enter<T>(string lockFilePath, Func<T> action) {
			lock (_lock) {
				return action();
			}
		}

		public void Enter(string lockFilePath, Action action) => Enter(lockFilePath, () => {
			action();
			return true;
		});
	}

	private sealed class CountingSeedCommand() : CreateDataBindingDbCommand(Substitute.For<IDataBindingDbService>(),
		Substitute.For<ILogger>()) {
		private int _invocations;
		public ManualResetEventSlim Release { get; } = new(false);
		public int ExitCode { get; set; }
		public int Invocations => Volatile.Read(ref _invocations);

		public override int Execute(CreateDataBindingDbOptions options) {
			Interlocked.Increment(ref _invocations);
			Release.Wait(TimeSpan.FromSeconds(10));
			return ExitCode;
		}
	}
}
