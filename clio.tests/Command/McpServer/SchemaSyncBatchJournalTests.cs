using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Reflection;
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
	private IFileSecurityHardening _hardening = null!;
	private ManualClock _clock = null!;

	[SetUp]
	public void SetUp() {
		_fileSystem = new MockFileSystem();
		_liveness = Substitute.For<IProcessLivenessProbe>();
		_liveness.IsAlive(Arg.Any<int>(), Arg.Any<DateTimeOffset?>()).Returns(false);
		_seed = new CountingSeedCommand();
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-a");
		_hardening = Substitute.For<IFileSecurityHardening>();
		_clock = new ManualClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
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
		response.EarlierRun.Should().ContainAll("ALREADY RAN", "this is its stored result", "applied nothing",
			"run-again: true");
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
	[Description("GH-2118: a retry after an answer that may have been lost gets the stored result, visibly: it says the batch already ran, when, and names run-again.")]
	public async Task SchemaSync_ShouldReplayTheStoredResultVisibly_WhenTheBatchAlreadyRanAndItsAnswerWasReturned() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		_seed.Release.Set();
		SchemaSyncResponse first = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());
		_clock.Now += TimeSpan.FromMinutes(5);

		// Act
		SchemaSyncResponse again = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		first.EarlierRun.Should().BeNull(because: "the first caller ran the batch itself");
		_seed.Invocations.Should().Be(1, because: "clio cannot tell a lost answer from a received one");
		again.Results.Should().BeEquivalentTo(first.Results);
		again.EarlierRun.Should().Be("ALREADY RAN — this same batch already ran (started 2026-12-15 12:00:00 UTC, "
			+ "finished 2026-12-15 12:00:00 UTC); this is its stored result, and this call applied nothing. To apply "
			+ "the same batch again on purpose, send it with run-again: true.");
		JsonSerializer.Serialize(again).Should().Contain("\"earlier-run\":\"ALREADY RAN");
	}

	[Test]
	[Description("GH-2118: run-again: true applies the same batch again on purpose, and the next repeat answers that new run.")]
	public async Task SchemaSync_ShouldRunTheBatchAgain_WhenRunAgainIsSet() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		_seed.Release.Set();
		await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());
		_clock.Now += TimeSpan.FromMinutes(5);

		// Act
		SchemaSyncResponse again = await Tool(journal, deadlineMs: 5000)
			.SchemaSync(SeedGenres() with { RunAgain = true });
		SchemaSyncResponse repeat = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		again.EarlierRun.Should().BeNull(because: "run-again ran the batch instead of replaying it");
		_seed.Invocations.Should().Be(2);
		repeat.EarlierRun.Should().Contain("started 2026-12-15 12:05:00 UTC",
			because: "the stored result is now the one of the deliberate second run");
		RecordCount().Should().Be(1);
	}

	[Test]
	[Description("GH-2118: run-again while the same batch still runs joins that run; two runs of one batch never race.")]
	public async Task SchemaSync_ShouldJoinTheRunningBatch_EvenWithRunAgain() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		Task<SchemaSyncResponse> runAgain = Tool(journal, deadlineMs: 5000)
			.SchemaSync(SeedGenres() with { RunAgain = true });

		// Act
		_seed.Release.Set();
		SchemaSyncResponse response = await runAgain;

		// Assert
		_seed.Invocations.Should().Be(1);
		response.EarlierRun.Should().NotBeNull();
	}

	[Test]
	[Description("GH-2118: the sync-schemas contract names run-again and the stored-result replay.")]
	public void SchemaSyncContract_ShouldNameRunAgain() {
		// Arrange
		string description = typeof(SchemaSyncTool).GetMethod(nameof(SchemaSyncTool.SchemaSync))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
		string argument = typeof(SchemaSyncArgs).GetProperty(nameof(SchemaSyncArgs.RunAgain))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Assert
		description.Should().ContainAll("stored result", "'earlier-run'", "run-again: true");
		argument.Should().Contain("applies nothing");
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
	[Description("GH-2118: a failed batch hands its stored result back on a repeat too; run-again runs it again, as resume-plan describes.")]
	public async Task SchemaSync_ShouldHandBackAFailure_UntilRunAgain() {
		// Arrange
		_seed.ExitCode = 1;
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");

		// Act
		SchemaSyncResponse handedBack = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());
		SchemaSyncResponse repeated = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());
		SchemaSyncResponse again = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres() with { RunAgain = true });

		// Assert
		handedBack.Success.Should().BeFalse();
		handedBack.EarlierRun.Should().NotBeNull(because: "the failure is the first run's result");
		repeated.EarlierRun.Should().NotBeNull();
		again.EarlierRun.Should().BeNull();
		_seed.Invocations.Should().Be(2, because: "only run-again runs the failed batch again");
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
		SchemaSyncResponse repeated = await Tool(restarted, deadlineMs: 5000).SchemaSync(SeedGenres());
		_seed.Release.Set();
		SchemaSyncResponse next = await Tool(restarted, deadlineMs: 5000).SchemaSync(SeedGenres(genre: "Drama"));

		// Assert
		_seed.Invocations.Should().Be(2, because: "the restarted clio ran only the other batch");
		response.Success.Should().BeFalse();
		response.Results.Should().BeEmpty();
		response.OutcomeUnknown.Should().StartWith("OUTCOME UNKNOWN — the same sync-schemas batch on 'dev' started at ");
		response.OutcomeUnknown.Should().ContainAll("stopped before it recorded a result", "This call applied nothing");
		repeated.OutcomeUnknown.Should().StartWith("OUTCOME UNKNOWN", because: "the unknown outcome is kept like a result");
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
	[Description("GH-2118 review: the same environment name resolving to another site or user is another batch, so it never answers that caller with the old site's result.")]
	public async Task SchemaSync_ShouldRunItsOwnBatch_WhenTheNameResolvesToAnotherTarget() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-b");

		// Act
		SchemaSyncResponse response = await Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		response.EarlierRun.Should().BeNull();
		_seed.Invocations.Should().Be(2);
	}

	[Test]
	[Description("GH-2118 review: the record holds only what the answer needs; the target identity, which carries the credential fingerprint, is neither in it nor in its name, and the record is made owner-only before its content is written.")]
	public async Task SchemaSync_ShouldKeepNoSecretInTheRecord_AndMakeItOwnerOnly() {
		// Arrange
		const string secret = "Password=S3cr3t-Token-42";
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns($"http://site|Supervisor|{secret}");
		SchemaSyncBatchJournal journal = Journal(FirstProcess);

		// Act
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());

		// Assert
		string record = _fileSystem.AllFiles.Single(file => file.EndsWith(".json"));
		record.Should().NotContain("S3cr3t");
		string content = _fileSystem.File.ReadAllText(record);
		content.Should().NotContain("S3cr3t").And.NotContain("Supervisor").And.NotContain("http://site");
		JsonDocument.Parse(content).RootElement.EnumerateObject().Select(property => property.Name).Should()
			.BeSubsetOf(["state", "process-id", "process-start-utc", "started-utc", "finished-utc", "response"]);
		Received.InOrder(() => {
			_hardening.HardenDirectory(Path.Combine(Root, "sync-schemas-batches"));
			_hardening.HardenFile(Arg.Is<string>(path => path.EndsWith(".json.tmp")));
		});
	}

	[Test]
	[Description("GH-2118 review: on a Unix disk the record and its folder are readable by their owner only.")]
	public async Task SchemaSync_ShouldWriteOwnerOnlyRecords_OnAUnixDisk() {
		if (OperatingSystem.IsWindows()) {
			Assert.Ignore("Unix permissions only; Windows relies on the per-user profile ACL.");
		}
		// Arrange
		string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"clio-journal-{Guid.NewGuid():N}");
		try {
			SchemaSyncBatchJournal journal = new(new System.IO.Abstractions.FileSystem(), new FileSecurityHardening(),
				new PassThroughGate(), _liveness, _clock, root, FirstProcess, ProcessStart);

			// Act
			await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());

			// Assert
			string folder = System.IO.Path.Combine(root, "sync-schemas-batches");
			string record = System.IO.Directory.GetFiles(folder, "*.json").Single();
			System.IO.File.GetUnixFileMode(record).Should().Be(System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite);
			System.IO.File.GetUnixFileMode(folder).Should().Be(
				System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute);
		}
		finally {
			_seed.Release.Set();
			SpinWait.SpinUntil(() => _seed.Invocations == 1, TimeSpan.FromSeconds(10));
			Thread.Sleep(200);
			if (System.IO.Directory.Exists(root)) {
				System.IO.Directory.Delete(root, recursive: true);
			}
		}
	}

	[Test]
	[Description("GH-2118: a record older than the journal's lifetime, on its own clock, is swept; a younger one is kept.")]
	public async Task SchemaSync_ShouldSweepRecords_OlderThanTheirLifetime() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");
		_clock.Now += SchemaSyncBatchJournal.RecordLifetime - TimeSpan.FromMinutes(1);
		await Tool(Journal(SecondProcess), deadlineMs: 5000).SchemaSync(SeedGenres(genre: "Drama"));
		int keptBeforeExpiry = RecordCount();
		_clock.Now += TimeSpan.FromMinutes(2);

		// Act
		SchemaSyncResponse response = await Tool(Journal(SecondProcess), deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		keptBeforeExpiry.Should().Be(2, because: "both results are younger than their lifetime");
		response.EarlierRun.Should().BeNull(because: "the expired record was swept, so the batch runs as new");
		_seed.Invocations.Should().Be(3);
	}

	[Test]
	[Description("GH-2118 review: two calls that joined the run while it went on both answer its result; the rows are inserted once.")]
	public async Task SchemaSync_ShouldAnswerEveryCallThatJoinedTheRun() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal(FirstProcess);
		await Tool(journal, deadlineMs: 200).SchemaSync(SeedGenres());
		Task<SchemaSyncResponse> one = Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());
		Task<SchemaSyncResponse> two = Tool(journal, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Act
		_seed.Release.Set();
		SchemaSyncResponse[] answers = await Task.WhenAll(one, two);

		// Assert
		_seed.Invocations.Should().Be(1);
		answers.Should().AllSatisfy(answer => answer.EarlierRun.Should().NotBeNull());
		RecordCount().Should().Be(1, because: "the result is kept for a retry after a lost answer");
	}

	[Test]
	[Description("GH-2118 review: the process that ran the batch and another process both answer the stored result from the record; no run stays in memory after it ended.")]
	public async Task SchemaSync_ShouldAnswerTheStoredResult_InTheProcessThatRanIt_AndInAnother() {
		// Arrange
		SchemaSyncBatchJournal ranIt = Journal(FirstProcess);
		await Tool(ranIt, deadlineMs: 200).SchemaSync(SeedGenres());
		_seed.Release.Set();
		WaitUntilRecorded(SeedGenres(), "finished");
		SchemaSyncResponse received = await Tool(Journal(SecondProcess), deadlineMs: 5000).SchemaSync(SeedGenres());

		// Act
		SchemaSyncResponse again = await Tool(ranIt, deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		received.EarlierRun.Should().NotBeNull();
		again.EarlierRun.Should().Contain("finished", because: "it was read from the record, not a run kept in memory");
		_seed.Invocations.Should().Be(1);
	}

	[Test]
	[Description("GH-2118 review: a clio restarted with the same process id (a container) does not wait on the record its predecessor left; the outcome is unknown.")]
	public async Task SchemaSync_ShouldSayTheOutcomeIsUnknown_WhenTheRecordIsFromAnEarlierProcessWithTheSameId() {
		// Arrange
		_liveness.IsAlive(Arg.Any<int>(), Arg.Any<DateTimeOffset?>()).Returns(true);
		await Tool(Journal(FirstProcess), deadlineMs: 200).SchemaSync(SeedGenres());
		SpinWait.SpinUntil(() => _seed.Invocations == 1, TimeSpan.FromSeconds(10)).Should().BeTrue(
			because: "the first run outlives its 200 ms answer and must have reached the seed before the restart");

		// Act
		SchemaSyncResponse response = await Tool(Journal(FirstProcess), deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		response.OutcomeUnknown.Should().NotBeNull();
		_seed.Invocations.Should().Be(1);
	}

	[Test]
	[Description("GH-2118 review: a journal that fails after the batch ran does not take the result from its caller.")]
	public async Task SchemaSync_ShouldAnswerTheResult_WhenTheJournalFailsAfterTheRun() {
		// Arrange
		_seed.Release.Set();
		int hardened = 0;
		_hardening.When(hardening => hardening.HardenFile(Arg.Any<string>())).Do(_ => {
			if (++hardened > 1) {
				throw new IOException("disk full");
			}
		});

		// Act
		SchemaSyncResponse response = await Tool(Journal(FirstProcess), deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		response.Success.Should().BeTrue();
		response.Results.Should().ContainSingle();
	}

	[Test]
	[Description("GH-2118 site check: a stored result whose operations carry messages, a site response and a diagnostic, as a real failure does, is answered again whole in another process instead of as an unknown outcome.")]
	public void Begin_ShouldAnswerAStoredResultWithMessages_InAnotherProcess() {
		// Arrange
		SchemaSyncResponse failure = new() {
			Success = false,
			Results = [
				new SchemaSyncOperationResult {
					Type = "create-lookup", SchemaName = "UsrGenre", Success = false, Status = "failed", OperationIndex = 0,
					Error = "create-lookup failed with exit code 1: Unable to save changes for item \"UsrGenre\".",
					SiteResponse = JsonSerializer.Deserialize<SiteResponse>(
						"{\"status\":200,\"message\":\"Unable to save changes.\",\"code\":\"ObjectIsReadOnlyException\",\"body\":\"json\"}"),
					Diagnostic = JsonSerializer.Deserialize<DataWriteDiagnostic>(
						"{\"write-attempted\":true,\"transport-outcome\":\"response-received\",\"side-effect\":\"unknown\",\"retry-advice\":\"Read back first.\"}"),
					Messages = [new ErrorMessage("Unable to save changes."), new InfoMessage("create-lookup UsrGenre")]
				}
			]
		};
		SchemaSyncBatchJournal ranIt = Journal(FirstProcess);
		SchemaSyncBatchTurn first = ranIt.Begin(SeedGenres(), "tenant-a",
			() => Task.FromResult(new SchemaSyncBatchOutcome(failure, null)));
		first.Run!.GetAwaiter().GetResult();

		// Act
		SchemaSyncBatchTurn replay = Journal(SecondProcess).Begin(SeedGenres(), "tenant-a",
			() => throw new AssertionException("the stored result must be answered, not run again"));

		// Assert
		replay.Kind.Should().Be(SchemaSyncBatchTurnKind.Result,
			because: "a result with messages was stored, so it is answered, not reported as an unknown outcome");
		JsonSerializer.Serialize(replay.Response).Should().Be(JsonSerializer.Serialize(failure));
		replay.Response!.Results.Single().Messages!.Select(message => message.LogDecoratorType)
			.Should().Equal(LogDecoratorType.Error, LogDecoratorType.Info);
	}

	[TestCase("{\"Value\":\"Unable to save changes.\",\"LogDecoratorType\":1}", TestName = "Begin_ShouldSayTheOutcomeIsUnknown_ForAMessageInTheOldShape")]
	[TestCase("{\"message-type\":\"Shout\",\"value\":\"x\"}", TestName = "Begin_ShouldSayTheOutcomeIsUnknown_ForAMessageOfAnUnknownType")]
	[TestCase("{\"message-type\":\"Error\"}", TestName = "Begin_ShouldSayTheOutcomeIsUnknown_ForAMessageWithoutAValue")]
	[Description("GH-2118: a stored message this journal did not write stays unreadable, so its record answers an unknown outcome, never a result with its messages blanked.")]
	public void Begin_ShouldSayTheOutcomeIsUnknown_ForAMessageItCannotRead(string message) {
		// Arrange
		string path = Path.Combine(Root, "sync-schemas-batches", $"{SchemaSyncBatchJournal.KeyOf(SeedGenres(), "tenant-a")}.json");
		_fileSystem.AddFile(path, new MockFileData(
			"{\"state\":\"finished\",\"process-id\":7,\"started-utc\":\"2026-12-15T12:00:00Z\","
			+ "\"finished-utc\":\"2026-12-15T12:00:01Z\",\"response\":{\"success\":false,\"results\":[{\"type\":\"seed-data\","
			+ "\"schema-name\":\"UsrGenre\",\"success\":false,\"messages\":[" + message + "]}]}}"));

		// Act
		SchemaSyncBatchTurn turn = Journal(SecondProcess).Begin(SeedGenres(), "tenant-a",
			() => throw new AssertionException("an unreadable record must not start a run"));

		// Assert
		turn.Kind.Should().Be(SchemaSyncBatchTurnKind.OutcomeUnknown);
		turn.Response.Should().BeNull();
	}

	[Test]
	[Description("APD-20112: the same batch sent again after a run that left the OData model not confirmed, in another clio process, reads OData once more from the record and answers that read, not the stored stale warning; the rows are not inserted again.")]
	public async Task SchemaSync_ShouldReadTheODataModelAgain_WhenTheRecordLeftItNotConfirmed() {
		// Arrange
		SchemaSyncResponse stale = new() {
			Success = true,
			Results = [
				new SchemaSyncOperationResult {
					Type = "seed-data", SchemaName = "UsrGenre", Success = true, Status = "completed", OperationIndex = 0
				}
			],
			ODataModel = new SchemaSyncODataModel {
				Confirmed = false, Checked = ["UsrGenre"], NotConfirmed = [new SchemaSyncODataEntity("UsrGenre", ["UsrCode"])],
				BuildStatus = "unavailable", RebuildReRequested = true, WaitedSeconds = 90
			},
			Warnings = ["the OData model of UsrGenre is not confirmed; OData reads of the new columns may fail"]
		};
		await Journal(FirstProcess).Begin(SeedGenres(), "tenant-a",
			() => Task.FromResult(new SchemaSyncBatchOutcome(stale, null))).Run!;
		List<ODataModelExpectation> read = [];
		IODataModelFreshnessCheck check = Substitute.For<IODataModelFreshnessCheck>();
		check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
				Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				read.AddRange(call.Arg<IReadOnlyList<ODataModelExpectation>>());
				return new ODataModelFreshness(true, [], [], null, false, TimeSpan.FromSeconds(1), true,
					call.Arg<ODataModelCheckMode>());
			});
		_resolver.Resolve<IODataModelFreshnessCheck>(Arg.Any<EnvironmentOptions>()).Returns(check);
		_seed.Release.Set();

		// Act
		SchemaSyncResponse again = await Tool(Journal(SecondProcess), deadlineMs: 5000).SchemaSync(SeedGenres());

		// Assert
		_seed.Invocations.Should().Be(0, because: "the stored result is answered; the batch is not applied again");
		read.Should().BeEquivalentTo([new ODataModelExpectation("UsrGenre", ["UsrCode"])],
			because: "the record's not-confirmed entity, read back from the file, is what this call reads again");
		again.ODataModel!.Confirmed.Should().BeTrue(because: "the read this call made served the column");
		again.Warnings.Should().BeNull(because: "the stored stale warning described the earlier read");
		again.Results.Should().BeEquivalentTo(stale.Results, because: "the operations' results are the stored ones");
		again.EarlierRun.Should().ContainAll(["ALREADY RAN", "read OData once more"],
			because: "the note says the answer is stored and that its OData part comes from a new read");
	}

	private int RecordCount() => _fileSystem.AllFiles.Count(file => file.EndsWith(".json"));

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
		broken.Begin(Arg.Any<SchemaSyncArgs>(), Arg.Any<string>(), Arg.Any<Func<Task<SchemaSyncBatchOutcome>>>())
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
		new(_fileSystem, _hardening, new PassThroughGate(), _liveness, _clock, Root, processId, ProcessStart);

	private SchemaSyncTool Tool(ISchemaSyncBatchJournal journal, int deadlineMs) {
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		return new SchemaSyncTool(_resolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>(), batchJournal: journal) {
			ResponseDeadlineOverride = TimeSpan.FromMilliseconds(deadlineMs)
		};
	}

	private void WaitUntilRecorded(SchemaSyncArgs args, string state) {
		string path = Path.Combine(Root, "sync-schemas-batches", $"{SchemaSyncBatchJournal.KeyOf(args, "tenant-a")}.json");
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

	private sealed class ManualClock(DateTimeOffset now) : TimeProvider {
		public DateTimeOffset Now { get; set; } = now;
		public override DateTimeOffset GetUtcNow() => Now;
	}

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
