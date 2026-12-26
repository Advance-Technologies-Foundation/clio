using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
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
/// APD-20112: sync-schemas must not report plain success while the OData model it changed is stale.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class SchemaSyncODataModelTests {
	private IToolCommandResolver _resolver = null!;
	private IODataModelFreshnessCheck _check = null!;
	private List<IReadOnlyList<ODataModelExpectation>> _checked = null!;
	private List<ODataModelCheckMode> _modes = null!;

	[SetUp]
	public void SetUp() {
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-a");
		_resolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(_ => new PassingCreateCommand());
		_resolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(_ => new PassingUpdateCommand());
		_check = Substitute.For<IODataModelFreshnessCheck>();
		_checked = [];
		_modes = [];
		_resolver.Resolve<IODataModelFreshnessCheck>(Arg.Any<EnvironmentOptions>()).Returns(_check);
		Answer(confirmed: true);
	}

	[Test]
	[Description("APD-20112 AC-1: a created entity is checked over OData with Id and its columns (a lookup as <Name>Id, a binary column left out) before the reply, and a confirmed model is reported as such.")]
	public async Task SchemaSync_ShouldCheckTheODataModel_WhenAnEntityIsCreated() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		response.Success.Should().BeTrue();
		_checked.Should().ContainSingle(because: "the publish only queued the OData rebuild; the reply must wait for it");
		_checked[0].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrRating", "UsrOwnerId"])]);
		response.ODataModel.Should().NotBeNull();
		response.ODataModel!.Confirmed.Should().BeTrue();
		response.ODataModel.Checked.Should().Equal("UsrVehicle");
		response.Warnings.Should().BeNull(because: "a confirmed model needs no warning");
		_modes.Should().Equal([ODataModelCheckMode.Poll], because: "this call created the entity, so it may wait for the rebuild");
	}

	[Test]
	[Description("APD-20112 AC-1/AC-3: when the model is still stale after the budget, the schema operations stay successful and the reply carries a top-level warning with the required wording and odata-model.not-confirmed with the columns.")]
	public async Task SchemaSync_ShouldWarnAtTheTopLevel_WhenTheODataModelIsNotConfirmed() {
		// Arrange
		Answer(confirmed: false, reRequested: true);
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		response.Success.Should().BeTrue(because: "the schema change is saved and published; replaying it cannot rebuild OData");
		response.Results.Should().OnlyContain(result => result.Success);
		response.ODataModel!.Confirmed.Should().BeFalse();
		response.ODataModel.NotConfirmed.Should().BeEquivalentTo(
			[new SchemaSyncODataEntity("UsrVehicle", ["UsrRating", "UsrOwnerId"])]);
		response.ODataModel.RebuildReRequested.Should().BeTrue();
		response.Warnings.Should().ContainSingle().Which.Should().StartWith(
			"the OData model of UsrVehicle is not confirmed; OData reads of the new columns may fail until it is rebuilt (columns: UsrRating, UsrOwnerId).");
		response.Warnings![0].Should().Contain("submit this sync-schemas batch again in a minute",
			because: "sending the batch again is the way to rebuild the model");
		response.Warnings[0].Should().NotContain("compile-creatio",
			because: "a full compile does not restore a stale model on .NET (APD-21902)");
		response.Warnings[0].Should().Contain("leave out seed-data rows that have neither a Name nor an Id",
			because: "without the batch journal a re-submit runs the batch again, keyless seed rows included");
		string json = JsonSerializer.Serialize(response);
		json.Should().Contain("\"warnings\":[").And.Contain("\"odata-model\":{\"confirmed\":false");
		response.Warnings[0].Should().Contain("clio waited 90 s and requested one more OData rebuild, and an OData read selecting those columns still failed.");
	}

	[Test]
	[Description("APD-20112 review #1: a re-submitted batch whose operations replay as already-satisfied checks the same columns from its own operations, in one round, so the re-run cannot report plain success over a stale model.")]
	public async Task SchemaSync_ShouldCheckOnce_OnAReplayThatChangesNothing() {
		// Arrange
		SchemaSyncTool replay = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied));

		// Act
		SchemaSyncResponse response = await replay.SchemaSync(CreateVehicle());

		// Assert
		_checked.Should().ContainSingle();
		_checked[0].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrRating", "UsrOwnerId"])]);
		_modes.Should().Equal([ODataModelCheckMode.SingleRound], because: "the replay changed nothing, so it must not wait");
		response.ODataModel!.Confirmed.Should().BeTrue();
	}

	[Test]
	[Description("APD-20112: a change OData does not see (a caption) queues no rebuild, so the reply neither waits nor checks.")]
	public async Task SchemaSync_ShouldSkipTheCheck_WhenTheChangeLeavesTheODataContractAlone() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied,
			existing: [("UsrRating", "Integer")]));
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrVehicle", UpdateOperations: [
				new UpdateEntitySchemaOperationArgs("modify", "UsrRating", TitleLocalizations: Titles("Score"))
			])
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue();
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
		response.ODataModel.Should().BeNull();
		response.Warnings.Should().BeNull();
	}

	[Test]
	[Description("APD-20112: update-entity adds and renames are checked by their OData names - an added lookup as <Name>Id, a renamed column under its new name with the type it already had.")]
	public async Task SchemaSync_ShouldCheckAddedAndRenamedColumns_OfAnUpdateEntity() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied,
			existing: [("UsrOwner", "Lookup")]));
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrVehicle", UpdateOperations: [
				new UpdateEntitySchemaOperationArgs("add", "UsrColor", Type: "ShortText", TitleLocalizations: Titles("Color")),
				new UpdateEntitySchemaOperationArgs("modify", "UsrOwner", NewName: "UsrDriver")
			])
		]);

		// Act
		await tool.SchemaSync(args);

		// Assert
		_checked.Should().ContainSingle();
		_checked[0].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrColor", "UsrDriverId"])]);
	}

	[Test]
	[Description("APD-20112: a virtual entity is not probed - its read goes to a provider, so a failed read would not mean a stale model.")]
	public async Task SchemaSync_ShouldNotProbeAVirtualEntity() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("create-entity", "UsrRemoteRow", TitleLocalizations: Titles("Remote row"),
				ParentSchemaName: "BaseEntity") { IsVirtual = true }
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue();
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
	}

	[Test]
	[Description("APD-20112: a batch still running at the response deadline answers IN PROGRESS (success false, no results) instead of being dropped by the client, and the work finishes in clio.")]
	public async Task SchemaSync_ShouldAnswerInProgress_WhenTheBatchOutlivesTheResponseDeadline() {
		// Arrange
		using ManualResetEventSlim release = new(false);
		_resolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(_ => new PassingCreateCommand(release));
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));
		tool.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(200);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());
		release.Set();

		// Assert
		response.Success.Should().BeFalse();
		response.Results.Should().BeEmpty();
		response.InProgress.Should().StartWith("IN PROGRESS — sync-schemas on 'dev' is still running");
		response.InProgress.Should().ContainAll("answered at its response deadline of 0 s",
			"every clio call to this environment waits", "submit the same batch once more",
			"replay as already-satisfied", "reads OData once without waiting", "odata-model");
		JsonSerializer.Serialize(response).Should().Contain("\"in-progress\":\"IN PROGRESS");
		SpinWait.SpinUntil(() => _checked.Count == 1, TimeSpan.FromSeconds(10)).Should().BeTrue(
			because: "the batch goes on in clio and still runs its OData check");
	}

	[Test]
	[Description("APD-20112 retest: the MCP SDK disposes the request's token source as soon as the call answers IN PROGRESS; the OData check that goes on after it must still be able to pause on its token.")]
	public async Task SchemaSync_ShouldLetTheCheckPauseOnItsToken_AfterTheRequestEnded() {
		// Arrange
		using ManualResetEventSlim requestEnded = new(false);
		TaskCompletionSource<Exception?> pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
				Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				requestEnded.Wait(TimeSpan.FromSeconds(10));
				pause.SetResult(Caught(() => ThreadSleepRetryDelay.Shared.Wait(TimeSpan.FromMilliseconds(1),
					call.Arg<CancellationToken>())));
				return new ODataModelFreshness(true, [], [], false, false, TimeSpan.Zero, true, ODataModelCheckMode.Poll);
			});
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));
		tool.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(200);
		CancellationTokenSource request = new();

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle(), request.Token);
		request.Dispose();
		requestEnded.Set();
		Exception? fault = await pause.Task.WaitAsync(TimeSpan.FromSeconds(10));

		// Assert
		response.InProgress.Should().NotBeNull(because: "the check outlives the response deadline");
		fault.Should().BeNull(
			because: "the work goes on after the call answered, so its token must not depend on the request's disposed source");
	}

	[Test]
	[Description("APD-20112 retest: the batch still ends early when its request is cancelled, although the work has a token of its own.")]
	public async Task SchemaSync_ShouldCancelTheCheck_WhenTheRequestIsCancelled() {
		// Arrange
		using CancellationTokenSource request = new();
		TaskCompletionSource<bool> cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
		_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
				Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				request.Cancel();
				CancellationToken token = call.Arg<CancellationToken>();
				cancelled.SetResult(token.IsCancellationRequested);
				throw new OperationCanceledException(token);
			});
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));

		// Act
		Func<Task> act = () => tool.SchemaSync(CreateVehicle(), request.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(because: "the caller cancelled the request");
		(await cancelled.Task).Should().BeTrue(because: "the work's own token is linked to the request's");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("APD-20112 retest: an internal fault of the batch's own OData check leaves the model not confirmed and names the fault; it is not reported as an access problem and does not send the caller after the URL and credentials.")]
	public async Task SchemaSync_ShouldNotCallAnInternalFaultAnAccessProblem_WhenTheCheckFaults(bool faultInResolve) {
		// Arrange
		if (faultInResolve) {
			_resolver.Resolve<IODataModelFreshnessCheck>(Arg.Any<EnvironmentOptions>())
				.Returns(_ => throw new ObjectDisposedException(null, "The provider has been disposed."));
		}
		else {
			_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
					Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
				.Returns(_ => throw new ObjectDisposedException(null, "The provider has been disposed."));
		}

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create)).SchemaSync(CreateVehicle());

		// Assert
		response.Success.Should().BeTrue(because: "the schema change itself is saved and published");
		response.ODataModel!.Confirmed.Should().BeFalse(because: "a check that stopped confirms nothing");
		response.ODataModel.Unreachable.Should().BeNull(because: "clio's own fault says nothing about access to the site");
		response.ODataModel.NotConfirmed.Should().BeEquivalentTo([Vehicle()],
			because: "the same batch sent again reads the entities listed here once more");
		response.Warnings.Should().ContainSingle(because: "the batch names one entity").Which.Should()
			.StartWith("the OData model of UsrVehicle is not confirmed; ", because: "nothing is known about the model")
			.And.Contain("The check stopped on an error on clio's side (ObjectDisposedException: The provider has been disposed), "
				+ "not on an answer from the site, so clio does not know whether OData serves those columns.",
				because: "the caller needs the real error")
			.And.Contain("submit this sync-schemas batch again", because: "that repeat reads OData again")
			.And.NotContainAny(["access or connection problem", "credentials", "clio waited"],
				because: "the site refused nothing and clio does not know how long the check waited");
	}

	[Test]
	[Description("APD-20112 retest: a timeout inside the OData check, with the request still alive, does not fail the saved and published batch; only the request's own cancellation does.")]
	public async Task SchemaSync_ShouldKeepTheBatchSuccessful_WhenTheCheckTimesOutOnItsOwn() {
		// Arrange
		using CancellationTokenSource request = new();
		_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
				Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
			.Returns(_ => throw new TaskCanceledException("the read timed out"));

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create))
			.SchemaSync(CreateVehicle(), request.Token);

		// Assert
		response.Success.Should().BeTrue(because: "the schema change itself is saved and published");
		response.ODataModel!.NotConfirmed.Should().BeEquivalentTo([Vehicle()],
			because: "a check that timed out on its own confirms nothing");
		response.ODataModel.Unreachable.Should().BeNull(because: "the site refused nothing");
	}

	[Test]
	[Description("APD-20112: sync-schemas runs under the response-deadline envelope and is declared like the other tools whose call builds the configuration.")]
	public void SchemaSync_ShouldBeDeclaredParentKillExtended() {
		// Arrange
		var attribute = (Clio.Command.McpServer.McpToolExecutionAttribute)typeof(SchemaSyncTool)
			.GetMethod(nameof(SchemaSyncTool.SchemaSync))!
			.GetCustomAttributes(typeof(Clio.Command.McpServer.McpToolExecutionAttribute), false).Single();

		// Assert
		attribute.BudgetPolicy.Should().Be(Clio.Command.McpServer.McpToolBudgetPolicy.ParentKillExtended);
	}

	[Test]
	[Description("APD-20112 review #1: under the response deadline, the first call answers IN PROGRESS while the stale-model poll runs; a re-submit after it finished reads once and carries the AC-3 warning within the deadline.")]
	public async Task SchemaSync_ShouldDeliverTheWarning_OnAReSubmitWithinTheDeadline_WhenTheModelStaysStale() {
		// Arrange
		using ManualResetEventSlim pollGate = new(false);
		Answer(confirmed: false, reRequested: true, pollGate: pollGate);
		SchemaSyncTool first = Tool(Convergence(SchemaConvergenceOutcome.Create));
		first.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(300);
		SchemaSyncResponse firstReply = await first.SchemaSync(CreateVehicle());
		pollGate.Set();
		SpinWait.SpinUntil(() => _checked.Count == 1, TimeSpan.FromSeconds(10)).Should().BeTrue();
		SchemaSyncTool replay = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied));
		replay.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(300);

		// Act
		SchemaSyncResponse response = await replay.SchemaSync(CreateVehicle());

		// Assert
		firstReply.InProgress.Should().NotBeNull(because: "the poll outlives the deadline");
		response.InProgress.Should().BeNull(because: "the re-submit changed nothing, so it reads once and answers");
		response.Success.Should().BeTrue();
		response.Warnings.Should().ContainSingle().Which.Should().StartWith(
			"the OData model of UsrVehicle is not confirmed; OData reads of the new columns may fail until it is rebuilt (columns: UsrRating, UsrOwnerId). This call changed nothing OData sees, so clio read OData once, without waiting and requested one more OData rebuild; the read selecting those columns still failed.");
		response.ODataModel!.Confirmed.Should().BeFalse();
		response.ODataModel.BuildStatus.Should().Be("not-read");
		_modes.Should().Equal(ODataModelCheckMode.Poll, ODataModelCheckMode.SingleRound);
	}

	[Test]
	[Description("APD-20112 review #1: when the background poll confirmed the model, the re-submit's reply carries odata-model.confirmed=true, not a bare success.")]
	public async Task SchemaSync_ShouldReportTheConfirmation_OnAReSubmit_AfterTheBackgroundCheckConfirmed() {
		// Arrange
		using ManualResetEventSlim pollGate = new(false);
		Answer(confirmed: true, pollGate: pollGate);
		SchemaSyncTool first = Tool(Convergence(SchemaConvergenceOutcome.Create));
		first.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(300);
		await first.SchemaSync(CreateVehicle());
		pollGate.Set();
		SpinWait.SpinUntil(() => _checked.Count == 1, TimeSpan.FromSeconds(10)).Should().BeTrue();
		SchemaSyncTool replay = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied));
		replay.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(300);

		// Act
		SchemaSyncResponse response = await replay.SchemaSync(CreateVehicle());

		// Assert
		response.InProgress.Should().BeNull();
		response.ODataModel.Should().NotBeNull(because: "the re-submit checks the columns its own operations name");
		response.ODataModel!.Confirmed.Should().BeTrue();
		response.ODataModel.Checked.Should().Equal("UsrVehicle");
		response.Warnings.Should().BeNull();
	}

	[Test]
	[Description("APD-20112: a batch the journal keeps words the warning's recovery for the journal - resend it unchanged, without run-again, and nothing is applied again - instead of warning about keyless seed rows.")]
	public async Task SchemaSync_ShouldWordTheRecoveryForTheJournal_WhenTheJournalKeepsTheRun() {
		// Arrange
		Answer(confirmed: false, reRequested: true);
		ISchemaSyncBatchJournal journal = Substitute.For<ISchemaSyncBatchJournal>();
		journal.Begin(Arg.Any<SchemaSyncArgs>(), Arg.Any<string>(), Arg.Any<Func<Task<SchemaSyncBatchOutcome>>>())
			.Returns(call => new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.Run, "key", null,
				Run: call.Arg<Func<Task<SchemaSyncBatchOutcome>>>()()));
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create), journal);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		response.Warnings.Should().ContainSingle(because: "the model stayed stale");
		response.Warnings![0].Should().Contain("submit this sync-schemas batch again in a minute, unchanged and without "
			+ "run-again (its schema operations are not applied again;",
			because: "the journal answers the same batch with its stored result and reads OData again");
		response.Warnings[0].Should().NotContain("seed-data rows",
			because: "the journal keeps the batch from being applied again");
		response.Warnings[0].Should().NotContain("compile-creatio",
			because: "a full compile does not restore a stale model on .NET (APD-21902)");
	}

	[Test]
	[Description("APD-20112: the same batch answered from the journal reads OData once more for the entity its stored result left not confirmed; the stored warning is replaced by that read, and the batch is not applied again.")]
	public async Task SchemaSync_ShouldReadTheODataModelAgain_WhenTheStoredResultLeftItNotConfirmed() {
		// Arrange
		SchemaSyncResponse stored = StoredResult(StoredModel(notConfirmed: [Vehicle()]));
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		_resolver.DidNotReceiveWithAnyArgs().Resolve<CreateEntitySchemaCommand>(default!);
		_checked.Should().ContainSingle(because: "the stored result left the model not confirmed, so it is read once more");
		_checked[0].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrRating", "UsrOwnerId"])],
			because: "the read covers the entity and the columns the stored result left not confirmed");
		_modes.Should().Equal([ODataModelCheckMode.SingleRound], because: "nothing is applied, so the call must not wait");
		response.Results.Should().BeEquivalentTo(stored.Results, because: "the operations' results are the stored ones");
		response.Success.Should().BeTrue(because: "the stored schema operations succeeded");
		response.ODataModel!.Confirmed.Should().BeTrue(because: "the read this call made served the columns");
		response.ODataModel.NotConfirmed.Should().BeNull(because: "nothing is left unconfirmed after this read");
		response.ODataModel.Checked.Should().Equal(["UsrVehicle", "UsrOwner"],
			because: "the reply still names every entity the batch checked");
		response.Warnings.Should().BeNull(because: "the stale warning described the earlier read, not this one");
		response.EarlierRun.Should().ContainAll(["ALREADY RAN", "applied nothing",
			"applied nothing. Its OData model was not confirmed, so this call read OData once more"],
			because: "the note says the answer is stored and that its OData part comes from a new read");
		response.EarlierRun.Should().EndWith("To apply the same batch again on purpose, send it with run-again: true.",
			because: "run-again stays the last resort, after the OData sentence");
	}

	[Test]
	[Description("APD-20112: when the model is still stale on the repeat, the warning describes this call's single read and its rebuild request, and an unreachable entity of the stored result is read again too.")]
	public async Task SchemaSync_ShouldWarnFromThisRead_WhenTheStoredResultsModelIsStillStale() {
		// Arrange
		Answer(confirmed: false, reRequested: true);
		SchemaSyncResponse stored = StoredResult(StoredModel(notConfirmed: [Vehicle()],
			unreachable: [new SchemaSyncODataEntity("UsrOwner", ["UsrName"])]));
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		_checked.Should().ContainSingle(because: "one read covers every open entity");
		_checked[0].Select(expectation => expectation.EntityName).Should().Equal(["UsrVehicle", "UsrOwner"],
			because: "a not-confirmed and an unreachable entity are both read again");
		response.ODataModel!.Confirmed.Should().BeFalse(because: "the read still failed");
		response.ODataModel.RebuildReRequested.Should().BeTrue(because: "this call requested one more rebuild");
		response.ODataModel.BuildStatus.Should().Be("not-read", because: "a single round does not ask for the build status");
		response.ODataModel.WaitedSeconds.Should().Be(0, because: "the fields describe this call's read, not the stored 90 s");
		response.Warnings.Should().HaveCount(2, because: "each entity the read did not confirm gets its own warning");
		response.Warnings![0].Should().Contain("This call changed nothing OData sees, so clio read OData once, without "
			+ "waiting and requested one more OData rebuild; the read selecting those columns still failed.",
			because: "the warning describes this call's read");
		response.Warnings[0].Should().ContainAll(["submit this sync-schemas batch again in a minute, unchanged and without run-again",
			"its schema operations are not applied again"], because: "a journal answer applies nothing");
	}

	[Test]
	[Description("APD-20112: a stored result whose OData model was confirmed is answered as stored, with no read.")]
	public async Task SchemaSync_ShouldAnswerTheStoredResultAsItIs_WhenItsODataModelWasConfirmed() {
		// Arrange
		SchemaSyncResponse confirmed = StoredResult(new SchemaSyncODataModel {
			Confirmed = true, Checked = ["UsrVehicle"], BuildStatus = "read", WaitedSeconds = 12
		});

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(confirmed))
			.SchemaSync(CreateVehicle());

		// Assert
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
		JsonSerializer.Serialize(response.ODataModel).Should().Be(JsonSerializer.Serialize(confirmed.ODataModel),
			because: "nothing was left to read");
		response.EarlierRun.Should().NotContain("read OData once more", because: "no read was made");
	}

	[Test]
	[Description("APD-20112: a stored result with only unverified columns is answered as stored, with no read, because a read cannot confirm a same-name retype.")]
	public async Task SchemaSync_ShouldAnswerTheStoredResultAsItIs_WhenItLeftOnlyUnverifiedColumns() {
		// Arrange
		SchemaSyncResponse unverifiedOnly = StoredResult(new SchemaSyncODataModel {
			Confirmed = false, Checked = ["UsrVehicle"], Unverified = [new SchemaSyncODataEntity("UsrVehicle", ["UsrRating"])],
			BuildStatus = "read"
		});

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(unverifiedOnly))
			.SchemaSync(CreateVehicle());

		// Assert
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
		JsonSerializer.Serialize(response.ODataModel).Should().Be(JsonSerializer.Serialize(unverifiedOnly.ODataModel),
			because: "a read of the old model selects a retyped column too, so it cannot add anything");
		response.EarlierRun.Should().NotContain("read OData once more", because: "no read was made");
	}

	[TestCaseSource(nameof(UntrustedRecords))]
	[Description("APD-20112: a stored record with an entry that is missing or names something that is not an identifier is not read at all, so nothing reaches the probe URL and a read of its valid part cannot report the model as confirmed; the stored answer is given as it is.")]
	public async Task SchemaSync_ShouldNotReadTheODataModelAgain_WhenTheRecordHasAnUntrustedEntry(
		IReadOnlyList<SchemaSyncODataEntity> notConfirmed) {
		// Arrange
		SchemaSyncResponse stored = StoredResult(StoredModel(notConfirmed: notConfirmed));

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored))
			.SchemaSync(CreateVehicle());

		// Assert
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
		response.Warnings.Should().Equal(stored.Warnings, because: "the stored answer is given as it is");
		response.ODataModel!.Confirmed.Should().BeFalse(because: "nothing was read, so nothing is confirmed");
		response.EarlierRun.Should().NotContain("read OData once more", because: "no read was made");
	}

	private static IEnumerable<TestCaseData> UntrustedRecords() {
		yield return new TestCaseData((IReadOnlyList<SchemaSyncODataEntity>)[
			Vehicle(), new SchemaSyncODataEntity("UsrOwner?$expand=x", ["UsrName"])
		]).SetName("SchemaSync_ShouldNotReadTheODataModelAgain_WhenAnEntityNameIsNotAnIdentifier");
		yield return new TestCaseData((IReadOnlyList<SchemaSyncODataEntity>)[
			Vehicle(), new SchemaSyncODataEntity("UsrOwner", ["UsrName&$top=1"])
		]).SetName("SchemaSync_ShouldNotReadTheODataModelAgain_WhenAColumnNameIsNotAnIdentifier");
		yield return new TestCaseData((IReadOnlyList<SchemaSyncODataEntity>)[Vehicle(), null!])
			.SetName("SchemaSync_ShouldNotReadTheODataModelAgain_WhenAnEntryIsMissing");
		yield return new TestCaseData((IReadOnlyList<SchemaSyncODataEntity>)[new SchemaSyncODataEntity("UsrOwner", null!)])
			.SetName("SchemaSync_ShouldNotReadTheODataModelAgain_WhenAnEntryHasNoColumns");
	}

	[Test]
	[Description("APD-20112: while another call holds the environment's tenant lock past the bounded wait, the stored answer is given without a read, so repeats sent during a long call do not queue up reads.")]
	public async Task SchemaSync_ShouldAnswerTheStoredResult_WhenTheTenantLockStaysTaken() {
		// Arrange
		const string tenant = "tenant-lock-held";
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns(tenant);
		SchemaSyncResponse stored = StoredResult(StoredModel(notConfirmed: [Vehicle()]));
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored));
		tool.StoredResultLockWait = TimeSpan.FromMilliseconds(100);
		object tenantLock = McpToolExecutionLock.GetLock(tenant);
		using ManualResetEventSlim held = new(false);
		using ManualResetEventSlim release = new(false);
		Thread holder = new(() => {
			lock (tenantLock) {
				held.Set();
				release.Wait(TimeSpan.FromSeconds(10));
			}
		});
		holder.Start();
		held.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue(because: "the other call must hold the lock first");

		// Act
		SchemaSyncResponse response;
		try {
			response = await tool.SchemaSync(CreateVehicle());
		}
		finally {
			release.Set();
			holder.Join(TimeSpan.FromSeconds(10));
			McpToolExecutionLock.MarkAvailable(tenant);
		}

		// Assert
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
		response.Warnings.Should().Equal(stored.Warnings, because: "the stored answer is given as it is");
		response.EarlierRun.Should().NotContain("read OData once more", because: "no read was made");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("APD-20112: a fault in the repeated read, whether the check cannot be resolved or the read throws, gives the stored answer as it is, so its 'not confirmed… To rebuild' warning is not replaced by a connection warning.")]
	public async Task SchemaSync_ShouldAnswerTheStoredResult_WhenTheRepeatedReadFaults(bool faultInResolve) {
		// Arrange
		if (faultInResolve) {
			_resolver.Resolve<IODataModelFreshnessCheck>(Arg.Any<EnvironmentOptions>())
				.Returns(_ => throw new InvalidOperationException("the environment is not registered"));
		}
		else {
			_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
					Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
				.Returns(_ => throw new HttpRequestException("connection refused"));
		}
		SchemaSyncResponse stored = StoredResult(StoredModel(notConfirmed: [Vehicle()]));

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored))
			.SchemaSync(CreateVehicle());

		// Assert
		JsonSerializer.Serialize(response.ODataModel).Should().Be(JsonSerializer.Serialize(stored.ODataModel),
			because: "a read that faulted confirms nothing and makes nothing unreachable that the stored result did not say");
		response.Warnings.Should().Equal(stored.Warnings,
			because: "the stored warning carries the recovery; a connection warning would send the agent after credentials");
		response.Success.Should().BeTrue(because: "the stored schema operations succeeded");
		response.EarlierRun.Should().NotContain("read OData once more", because: "no read gave an answer");
	}

	[Test]
	[Description("APD-20112: a stored result that left an entity not confirmed and a column unverified stays not confirmed after a read that serves every column, because a read cannot confirm a same-name retype; the unverified entry is kept.")]
	public async Task SchemaSync_ShouldKeepTheModelNotConfirmed_WhenTheStoredResultAlsoLeftAnUnverifiedColumn() {
		// Arrange
		SchemaSyncODataModel model = StoredModel(notConfirmed: [Vehicle()],
			unverified: [new SchemaSyncODataEntity("UsrVehicle", ["UsrColor"])]);
		SchemaSyncResponse stored = StoredResult(model);

		// Act
		SchemaSyncResponse response = await Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored))
			.SchemaSync(CreateVehicle());

		// Assert
		_checked.Should().ContainSingle(because: "the not-confirmed entity is read again");
		_checked[0].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrRating", "UsrOwnerId"])],
			because: "an unverified column is not read: a read of the old model selects it too");
		response.ODataModel!.NotConfirmed.Should().BeNull(because: "the read served the columns it was asked for");
		response.ODataModel.Unverified.Should().BeEquivalentTo(model.Unverified,
			because: "the stored unverified column is still unverified");
		response.ODataModel.Confirmed.Should().BeFalse(
			because: "an unverified column keeps the model not confirmed, whatever the read served");
	}

	[Test]
	[Description("APD-20112: when the repeated read outlives the response deadline (another call holds the environment, or the site is slow), the stored answer is given: it still says the model is not confirmed.")]
	public async Task SchemaSync_ShouldAnswerTheStoredResult_WhenTheRepeatedReadOutlivesTheDeadline() {
		// Arrange
		const string tenant = "tenant-read-past-deadline";
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns(tenant);
		using ManualResetEventSlim readGate = new(false);
		using ManualResetEventSlim readStarted = new(false);
		_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
				Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				readStarted.Set();
				readGate.Wait(TimeSpan.FromSeconds(10));
				return new ODataModelFreshness(true, [], [], null, false, TimeSpan.Zero, true,
					call.Arg<ODataModelCheckMode>());
			});
		SchemaSyncResponse stored = StoredResult(StoredModel(notConfirmed: [Vehicle()]));
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create), Journal(stored));
		tool.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(200);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());
		readGate.Set();
		bool lockFreedAfterTheRead = await Task.Run(() => {
			object tenantLock = McpToolExecutionLock.GetLock(tenant);
			bool entered = Monitor.TryEnter(tenantLock, TimeSpan.FromSeconds(10));
			if (entered) {
				Monitor.Exit(tenantLock);
			}
			return entered;
		});

		// Assert
		readStarted.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue(
			because: "the stored result left the model not confirmed, so the read must have started");
		lockFreedAfterTheRead.Should().BeTrue(
			because: "the abandoned read must release the tenant lock when it ends, or every later call to the "
				+ "environment would wait for it");
		response.InProgress.Should().BeNull(because: "the batch is not running; only the read is late");
		response.ODataModel!.Confirmed.Should().BeFalse(because: "the late read's answer is not used");
		response.Warnings.Should().Equal(stored.Warnings, because: "the stored answer is given as it is");
		response.EarlierRun.Should().NotContain("read OData once more", because: "no read finished in time");
	}

	[Test]
	[Description("APD-20112 review #2: a later call that renames a column checks only the new name; nothing an earlier call named lingers.")]
	public async Task SchemaSync_ShouldNotCheckAnOldName_AfterALaterRename() {
		// Arrange
		Answer(confirmed: false);
		await Tool(Convergence(SchemaConvergenceOutcome.Create)).SchemaSync(CreateVehicle());
		SchemaSyncTool rename = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied,
			existing: [("UsrRating", "Integer")]));

		// Act
		await rename.SchemaSync(new SchemaSyncArgs("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrVehicle", UpdateOperations: [
				new UpdateEntitySchemaOperationArgs("modify", "UsrRating", NewName: "UsrScore")
			])
		]));

		// Assert
		_checked.Should().HaveCount(2);
		_checked[1].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrScore"])]);
	}

	[Test]
	[Description("APD-20112 review #2: within one batch a later rename replaces and a later remove drops a column an earlier operation named.")]
	public async Task SchemaSync_ShouldFollowRenamesAndRemoves_WithinOneBatch() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create,
			existing: [("UsrRating", "Integer"), ("UsrOwner", "Lookup")]));
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			CreateVehicle().Operations.Single(),
			new SchemaSyncOperation("update-entity", "UsrVehicle", UpdateOperations: [
				new UpdateEntitySchemaOperationArgs("modify", "UsrRating", NewName: "UsrScore"),
				new UpdateEntitySchemaOperationArgs("remove", "UsrOwner")
			])
		]);

		// Act
		await tool.SchemaSync(args);

		// Assert
		_checked.Should().ContainSingle();
		_checked[0].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrScore"])]);
	}

	[Test]
	[Description("APD-20112 review #3: a same-name retype passes an OData read on the old model too, so it is reported as unverified and never as confirmed:true.")]
	public async Task SchemaSync_ShouldReportASameNameRetypeAsUnverified_NotConfirmed() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied,
			existing: [("UsrRating", "Integer")]));
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrVehicle", UpdateOperations: [
				new UpdateEntitySchemaOperationArgs("modify", "UsrRating", Type: "ShortText")
			])
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
		response.ODataModel.Should().NotBeNull();
		response.ODataModel!.Confirmed.Should().BeFalse();
		response.ODataModel.Unverified.Should().BeEquivalentTo([new SchemaSyncODataEntity("UsrVehicle", ["UsrRating"])]);
		response.ODataModel.BuildStatus.Should().Be("not-read");
		JsonSerializer.Serialize(response).Should().Contain("\"unverified\":[{\"entity\":\"UsrVehicle\",\"columns\":[\"UsrRating\"]}]");
	}

	[Test]
	[Description("APD-20112 review #8: an entity whose OData read could not run is reported as an access problem, not as a stale model.")]
	public async Task SchemaSync_ShouldWordAnUnreachableEntityAsAnAccessProblem() {
		// Arrange
		Answer(confirmed: false, unreachable: true);
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		response.ODataModel!.Unreachable.Should().BeEquivalentTo(
			[new SchemaSyncODataEntity("UsrVehicle", ["UsrRating", "UsrOwnerId"])]);
		response.ODataModel.NotConfirmed.Should().BeNull();
		response.Warnings.Should().ContainSingle().Which.Should().Be(
			"the OData model of UsrVehicle could not be checked (columns: UsrRating, UsrOwnerId): the OData read was refused, got no answer or was not answered by OData. That is an access or connection problem, not a stale model, so clio did not wait for it. The schema change itself is saved and published. Check the environment's URL and credentials, for example with odata-read on UsrVehicle.");
	}

	[Test]
	[Description("APD-20112 review #9: when the site reported a build running for the whole budget, the warning does not claim a read that never ran.")]
	public async Task SchemaSync_ShouldNotClaimAFailedRead_WhenNoProbeRan() {
		// Arrange
		Answer(confirmed: false, probed: false);
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(CreateVehicle());

		// Assert
		response.Warnings.Should().ContainSingle().Which.Should().Contain(
			"clio waited 90 s; the site reported an OData build running the whole time, so no OData read was tried.")
			.And.NotContain("still failed");
	}

	[Test]
	[Description("APD-20112 review #7: a schema name that is not an identifier never reaches the probe.")]
	public async Task SchemaSync_ShouldNotProbeAnEntityNameThatIsNotAnIdentifier() {
		// Arrange
		SchemaSyncTool tool = Tool(Convergence(SchemaConvergenceOutcome.Create));
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("create-entity", "UsrVehicle?$top=1", TitleLocalizations: Titles("Vehicle"),
				ParentSchemaName: "BaseEntity")
		]);

		// Act
		await tool.SchemaSync(args);

		// Assert
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default, default!, default);
	}

	[TestCase("UsrOwner", "Lookup", "UsrOwnerId")]
	[TestCase("UsrPhoto", "ImageLookup", "UsrPhotoId")]
	[TestCase("UsrRating", "Integer", "UsrRating")]
	[TestCase("UsrFile", "Binary", null)]
	[TestCase("UsrNote", null, "UsrNote")]
	[Description("APD-20112: the probe selects a lookup by its foreign key and leaves binary columns out (selecting one fails on a fresh model too).")]
	public void ToODataProperty_ShouldMapColumnsToTheirODataNames(string name, string? type, string? expected) {
		SchemaSyncODataExpectations.ToODataProperty(name, type).Should().Be(expected);
	}

	/// <summary>
	/// Fakes the check. <paramref name="pollGate"/> models the real poll, which outlives the response deadline when the
	/// model stays stale: the poll waits until the test opens the gate after the reply, so the deadline wins whatever
	/// the load on the machine (a sleep raced the deadline timer and lost on a busy CI agent). A single round answers
	/// at once.
	/// </summary>
	private void Answer(bool confirmed, bool reRequested = false, ManualResetEventSlim? pollGate = null,
		bool probed = true, bool unreachable = false) {
		_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<ODataModelCheckMode>(),
				Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				IReadOnlyList<ODataModelExpectation> expectations = call.Arg<IReadOnlyList<ODataModelExpectation>>();
				ODataModelCheckMode mode = call.Arg<ODataModelCheckMode>();
				if (mode == ODataModelCheckMode.Poll && pollGate is not null) {
					pollGate.Wait(TimeSpan.FromSeconds(10));
				}
				lock (_checked) {
					_checked.Add(expectations);
					_modes.Add(mode);
				}
				IReadOnlyList<ODataModelExpectation> failed = confirmed ? [] : expectations;
				return new ODataModelFreshness(confirmed, unreachable ? [] : failed, unreachable ? failed : [],
					mode == ODataModelCheckMode.Poll ? false : null, reRequested,
					mode == ODataModelCheckMode.Poll ? TimeSpan.FromSeconds(90) : TimeSpan.Zero, probed, mode);
			});
	}

	private SchemaSyncTool Tool(ISchemaConvergenceService convergence, ISchemaSyncBatchJournal? journal = null) =>
		new(_resolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>(), batchJournal: journal);

	/// <summary>A journal that holds <paramref name="stored"/> as the result of an earlier run of every batch.</summary>
	private static ISchemaSyncBatchJournal Journal(SchemaSyncResponse stored) {
		ISchemaSyncBatchJournal journal = Substitute.For<ISchemaSyncBatchJournal>();
		journal.Begin(Arg.Any<SchemaSyncArgs>(), Arg.Any<string>(), Arg.Any<Func<Task<SchemaSyncBatchOutcome>>>())
			.Returns(new SchemaSyncBatchTurn(SchemaSyncBatchTurnKind.Result, "key",
				new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 18, 12, 1, 30, DateTimeKind.Utc),
				Response: stored));
		return journal;
	}

	private static Exception? Caught(Action action) {
		try {
			action();
			return null;
		}
		catch (Exception exception) {
			return exception;
		}
	}

	private static SchemaSyncODataEntity Vehicle() => new("UsrVehicle", ["UsrRating", "UsrOwnerId"]);

	private static SchemaSyncODataModel StoredModel(IReadOnlyList<SchemaSyncODataEntity> notConfirmed,
		IReadOnlyList<SchemaSyncODataEntity>? unreachable = null, IReadOnlyList<SchemaSyncODataEntity>? unverified = null) =>
		new() {
			Confirmed = false, Checked = ["UsrVehicle", "UsrOwner"], NotConfirmed = notConfirmed, Unreachable = unreachable,
			Unverified = unverified, BuildStatus = "unavailable", RebuildReRequested = true, WaitedSeconds = 90
		};

	private static SchemaSyncResponse StoredResult(SchemaSyncODataModel model) =>
		new() {
			Success = true,
			Results = [
				new SchemaSyncOperationResult {
					Type = "create-entity", SchemaName = "UsrVehicle", Success = true, Status = "completed",
					OperationIndex = 0
				}
			],
			ODataModel = model,
			Warnings = model.Confirmed ? null : ["the OData model of UsrVehicle is not confirmed (stored)"]
		};

	private static SchemaSyncArgs CreateVehicle() =>
		new("dev", "UsrPkg", [
			new SchemaSyncOperation("create-entity", "UsrVehicle", TitleLocalizations: Titles("Vehicle"),
				ParentSchemaName: "BaseEntity",
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrRating", "Integer", Titles("Rating")),
					new CreateEntitySchemaColumnArgs("UsrOwner", "Lookup", Titles("Owner")) { ReferenceSchemaName = "Contact" },
					new CreateEntitySchemaColumnArgs("UsrPicture", "Binary", Titles("Picture"))
				])
		]);

	private static ISchemaConvergenceService Convergence(SchemaConvergenceOutcome outcome,
		(string Name, string Type)[]? existing = null) {
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.Classify(Arg.Any<SchemaConvergenceTarget>())
			.Returns(new SchemaConvergencePlan(outcome, [], [], null, null));
		Dictionary<string, EntitySchemaPropertyColumnInfo> columns = new(StringComparer.OrdinalIgnoreCase);
		foreach ((string name, string type) in existing ?? []) {
			columns[name] = new EntitySchemaPropertyColumnInfo(name, Guid.NewGuid(), "own", name, null, type, false,
				false, null);
		}
		convergence.ReadColumns(Arg.Any<string>(), Arg.Any<string>()).Returns(columns);
		return convergence;
	}

	private static Dictionary<string, string> Titles(string enUs) =>
		new(StringComparer.OrdinalIgnoreCase) { ["en-US"] = enUs };

	private sealed class PassingCreateCommand(ManualResetEventSlim? release = null) : CreateEntitySchemaCommand(
		Substitute.For<IRemoteEntitySchemaCreator>(), Substitute.For<ILogger>()) {
		public override int Execute(CreateEntitySchemaOptions options) {
			release?.Wait(TimeSpan.FromSeconds(10));
			return 0;
		}
	}

	private sealed class PassingUpdateCommand() : UpdateEntitySchemaCommand(
		Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>(),
		Substitute.For<IOptionSuggestionService>(), Substitute.For<IFileSystem>()) {
		public override int Execute(UpdateEntitySchemaOptions options) => 0;
	}
}
