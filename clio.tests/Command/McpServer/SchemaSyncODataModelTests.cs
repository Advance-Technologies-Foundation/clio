using System;
using System.Collections.Generic;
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
		response.Warnings![0].Should().ContainAll("compile-creatio", "with the user's OK", "submit this sync-schemas batch again");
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

	private SchemaSyncTool Tool(ISchemaConvergenceService convergence) =>
		new(_resolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>());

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
