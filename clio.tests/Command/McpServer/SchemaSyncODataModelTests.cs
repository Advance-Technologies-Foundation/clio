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
	private SchemaSyncODataLedger _ledger = null!;
	private List<IReadOnlyList<ODataModelExpectation>> _checked = null!;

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
		_resolver.Resolve<IODataModelFreshnessCheck>(Arg.Any<EnvironmentOptions>()).Returns(_check);
		Answer(confirmed: true);
		_ledger = new SchemaSyncODataLedger();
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
		_ledger.Pending("tenant-a").Should().BeEmpty(because: "a confirmed expectation leaves the ledger");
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
		_ledger.Pending("tenant-a").Should().ContainSingle(because: "the next sync-schemas call must check it again");
	}

	[Test]
	[Description("APD-20112: a re-submitted batch whose operations replay as already-satisfied still checks what an earlier call left unconfirmed, so the re-run cannot report plain success over a stale model.")]
	public async Task SchemaSync_ShouldCheckAgain_OnAReplayThatChangesNothing_WhenAnEarlierChangeIsUnconfirmed() {
		// Arrange
		Answer(confirmed: false);
		await Tool(Convergence(SchemaConvergenceOutcome.Create)).SchemaSync(CreateVehicle());
		Answer(confirmed: true);
		SchemaSyncTool replay = Tool(Convergence(SchemaConvergenceOutcome.AlreadySatisfied));

		// Act
		SchemaSyncResponse response = await replay.SchemaSync(CreateVehicle());

		// Assert
		_checked.Should().HaveCount(2);
		_checked[1].Should().BeEquivalentTo([new ODataModelExpectation("UsrVehicle", ["UsrRating", "UsrOwnerId"])]);
		response.ODataModel!.Confirmed.Should().BeTrue();
		_ledger.Pending("tenant-a").Should().BeEmpty();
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
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default!);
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
		_check.DidNotReceiveWithAnyArgs().WaitUntilFresh(default!, default!);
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
			"replay as already-satisfied", "odata-model");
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

	[TestCase("UsrOwner", "Lookup", "UsrOwnerId")]
	[TestCase("UsrPhoto", "ImageLookup", "UsrPhotoId")]
	[TestCase("UsrRating", "Integer", "UsrRating")]
	[TestCase("UsrFile", "Binary", null)]
	[TestCase("UsrNote", null, "UsrNote")]
	[Description("APD-20112: the probe selects a lookup by its foreign key and leaves binary columns out (selecting one fails on a fresh model too).")]
	public void ToODataProperty_ShouldMapColumnsToTheirODataNames(string name, string? type, string? expected) {
		SchemaSyncODataExpectations.ToODataProperty(name, type).Should().Be(expected);
	}

	private void Answer(bool confirmed, bool reRequested = false) {
		_check.WaitUntilFresh(Arg.Any<IReadOnlyList<ODataModelExpectation>>(), Arg.Any<Action<string>>())
			.Returns(call => {
				IReadOnlyList<ODataModelExpectation> expectations = call.Arg<IReadOnlyList<ODataModelExpectation>>();
				_checked.Add(expectations);
				return new ODataModelFreshness(confirmed, confirmed ? [] : expectations, false, reRequested,
					TimeSpan.FromSeconds(90));
			});
	}

	private SchemaSyncTool Tool(ISchemaConvergenceService convergence) =>
		new(_resolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>(), oDataLedger: _ledger);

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
