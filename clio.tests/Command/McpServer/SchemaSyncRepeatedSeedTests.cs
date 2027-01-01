using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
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
/// A sync-schemas batch that was cut off after it created its schema and is sent again: the real row code runs against
/// a table kept in memory, so the tests see which rows the site has in the end.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class SchemaSyncRepeatedSeedTests {

	private const string Lookup = "UsrTaskStatus";
	private const string FirstId = "11111111-1111-4111-8111-111111111111";
	private const string SecondId = "22222222-2222-4222-8222-222222222222";

	private StatusTable _table;

	[SetUp]
	public void SetUp() => _table = new StatusTable();

	[Test]
	[Description("The repeat of a cut-off batch writes the rows the first run did not get to, and none of them twice.")]
	public async Task SchemaSync_ShouldFinishTheRows_WhenTheBatchWasCutOffInTheMiddle() {
		// Arrange
		_table.Add(FirstId, "New");
		SchemaSyncArgs batch = Batch(Row(name: "New"), Row(name: "In progress"), Row(name: "Done"));

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(batch);
		SchemaSyncResponse oneMore = await Tool().SchemaSync(batch);

		// Assert
		_table.Names.Should().Equal(["New", "In progress", "Done"],
			because: "the rows that were missing are written, and no row is written twice however often the batch is sent");
		_table.BoundIds.Should().BeEquivalentTo(_table.Ids, because: "the package has to ship every row of the batch");
		repeat.Success.Should().BeTrue(because: "nothing of the batch is left to do");
		repeat.ResumePlan.Should().BeNull(because: "a finished batch has nothing to resume");
		repeat.Results.Select(result => result.Outcome).Should().Equal(["already-satisfied", "reconciled"],
			because: "the schema was there, and rows were added to it");
		oneMore.Results.Select(result => result.Outcome).Should().Equal(["already-satisfied", "already-satisfied"],
			because: "the last call found every row in place");
	}

	[Test]
	[Description("A row without a Name is recognised by its Id.")]
	public async Task SchemaSync_ShouldFinishTheRows_WhenTheyAreKnownByTheirId() {
		// Arrange
		_table.Add(FirstId, null);

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(Batch(Row(id: FirstId), Row(id: SecondId)));

		// Assert
		_table.Ids.Should().Equal([FirstId, SecondId], because: "only the second row was missing");
		repeat.Success.Should().BeTrue(because: "nothing of the batch is left to do");
	}

	[Test]
	[Description("Rows that nothing can recognise are not written again; the answer is no success and starts with what is left and what to do.")]
	public async Task SchemaSync_ShouldSayWhatIsNotDone_WhenNothingTellsWhetherARowIsThere() {
		// Arrange
		_table.Add(FirstId, null);
		SchemaSyncArgs batch = Batch(Row(name: "New"), Row(), Row(name: "Done"), Row());

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(batch);

		// Assert
		_table.Names.Should().Equal([null, "New", "Done"], because: "a row that may be there already is not written a second time");
		string answer = JsonSerializer.Serialize(repeat);
		answer.Should().StartWith("{\"success\":false,\"not-done\":\"NOT DONE",
			because: "a caller that reads only the beginning must not take the batch for finished");
		using JsonDocument document = JsonDocument.Parse(answer);
		document.RootElement.GetProperty("not-done").GetString().Should().ContainAll(
			[Lookup, "seed-rows[1]", "seed-rows[3]", "resume-plan.operations"],
			because: "it names the rows that are left and the call that writes them");
		repeat.Results.Select(result => result.Success).Should().Equal([true, false], because: "the schema is fine, its rows are not");
		repeat.ResumePlan.Operations.Should().ContainSingle(because: "one operation has rows left")
			.Which.SeedRows.Should().HaveCount(2, because: "the rows that were written must not be sent again");
	}

	[Test]
	[Description("A batch with rows left goes on with its other operations.")]
	public async Task SchemaSync_ShouldGoOn_WhenAnEarlierOperationHasRowsLeft() {
		// Arrange
		SchemaSyncArgs batch = Batch(Row());
		batch = batch with {
			Operations = [.. batch.Operations, new SchemaSyncOperation("seed-data", Lookup, SeedRows: [Row(name: "Done")])]
		};

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(batch);

		// Assert
		_table.Names.Should().Equal(["Done"], because: "the operation after the one with rows left has run");
		repeat.Success.Should().BeFalse(because: "a row of the batch is not written");
	}

	[Test]
	[Description("When this very call created the schema, its table is new and every row is written, also one without a Name or an Id.")]
	public async Task SchemaSync_ShouldWriteEveryRow_WhenTheCallItselfCreatedTheSchemaOnAnEarlierAttempt() {
		// Arrange
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.Classify(Arg.Any<SchemaConvergenceTarget>()).Returns(
			new SchemaConvergencePlan(SchemaConvergenceOutcome.Create, [], [], null, null),
			new SchemaConvergencePlan(SchemaConvergenceOutcome.AlreadySatisfied, [], [], null, null));

		// Act
		SchemaSyncResponse response = await Tool(convergence, new LostAnswerCreateCommand()).SchemaSync(Batch(Row(), Row(name: "Done")));

		// Assert
		_table.Names.Should().Equal([null, "Done"], because: "nothing could be in a table this call has just made");
		response.Success.Should().BeTrue(because: "the schema and its rows are there");
	}

	[Test]
	[Description("The resume plan finishes the rows that were left out: the one that is there, with its Id added, joins the package and is not inserted again, and the other one is written.")]
	public async Task SchemaSync_ShouldFinishTheRowsLeftOut_WhenThePlanIsSentWithTheIdOfTheRowThatIsThere() {
		// Arrange
		_table.Add(FirstId, null);
		SchemaSyncOperation left = (await Tool().SchemaSync(Batch(Row(), Row()))).ResumePlan.Operations.Single();

		// Act
		SchemaSyncResponse response = await Tool().SchemaSync(new SchemaSyncArgs("dev", "UsrPkg",
			[left with { SeedRows = [Row(id: FirstId), left.SeedRows.Last()] }]));

		// Assert
		response.Success.Should().BeTrue(because: "nothing is left to do");
		_table.Ids.Should().HaveCount(2, because: "the row that was there is not inserted again")
			.And.StartWith(FirstId, because: "it is the record it was");
		_table.BoundIds.Should().BeEquivalentTo(_table.Ids, because: "the package has to ship both rows");
	}

	[Test]
	[Description("In a table with more records than one read of the names returns, a row with an unknown Name may be there, so only it is left out.")]
	public async Task SchemaSync_ShouldLeaveOutOnlyTheUnknownName_WhenTheTableIsLargerThanTheReadOfItsNames() {
		// Arrange
		for (int index = 0; index < 10000; index++) {
			_table.Add(Guid.NewGuid().ToString(), $"Status {index}");
		}

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(
			Batch(Row(name: "Status 7"), Row(name: "New"), Row(id: SecondId, name: "Done")));

		// Assert
		_table.Names.Skip(10000).Should().Equal(["Done"],
			because: "an Id is looked up by itself, and a Name past the limit of the read is not proof that the row is missing");
		repeat.Success.Should().BeFalse(because: "one row is not written");
		repeat.ResumePlan.Operations.Single().SeedRows.Should().ContainSingle(because: "only one row is in doubt")
			.Which.Values["Name"].GetString().Should().Be("New", because: "it is the row whose Name was not found");
	}

	[Test]
	[Description("The translations of a batch that is finished go to the records of their own rows, also when a row between them is left out.")]
	public async Task SchemaSync_ShouldTranslateTheRecordOfEachRow_WhenARowBetweenThemIsLeftOut() {
		// Arrange
		_table.Add(FirstId, "New");

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(Batch(
			Translated(Row(name: "New"), "Nouveau"), Translated(Row(), "Inconnu"),
			Translated(Row(name: "Done"), "Fait"), Translated(Row(id: SecondId), "Refus")));

		// Assert
		_table.Names.Should().Equal(["New", "Done", null], because: "the first row was there and the second one is left out");
		string doneId = _table.Ids.ElementAt(1);
		_table.Translations.Should().Equal([(FirstId, "Nouveau"), (doneId, "Fait"), (SecondId, "Refus")],
			because: "each translation belongs to the record of its own row, and the row left out has no record");
		repeat.ResumePlan.Operations.Single().SeedRows.Should().ContainSingle(because: "one row is left")
			.Which.Localizations["fr-FR"]["Name"].Should().Be("Inconnu", because: "its translation has to be sent with it");
	}

	[Test]
	[Description("A row with an Id is written and translated under that Id, although a row with the same Name before it was left out.")]
	public async Task SchemaSync_ShouldWriteTheRowWithAnId_WhenARowWithItsNameWasLeftOut() {
		// Arrange
		for (int index = 0; index < 10000; index++) {
			_table.Add(Guid.NewGuid().ToString(), $"Status {index}");
		}

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(
			Batch(Row(name: "New"), Translated(Row(id: SecondId, name: "New"), "Nouveau")));

		// Assert
		_table.Ids.Skip(10000).Should().Equal([SecondId], because: "the row that was left out is no record this one could repeat");
		_table.BoundIds.Should().Equal([SecondId], because: "the package must not name a record that does not exist");
		_table.Translations.Should().Equal([(SecondId, "Nouveau")], because: "the translation belongs to that record");
		repeat.ResumePlan.Operations.Single().SeedRows.Should().ContainSingle(because: "only the row without an Id is left");
	}

	[Test]
	[Description("An operation that fails later does not drop the rows an earlier one left out: the plan carries both, and says what to do about the rows first.")]
	public async Task SchemaSync_ShouldKeepTheRowsLeftOut_WhenALaterOperationStopsTheBatch() {
		// Arrange
		_table.RefusedName = "Done";
		SchemaSyncArgs batch = Batch(Row(name: "New"), Translated(Row(), "Inconnu"));
		batch = batch with {
			Operations = [.. batch.Operations,
				new SchemaSyncOperation("seed-data", Lookup, SeedRows: [Row(name: "Done")]),
				new SchemaSyncOperation("seed-data", Lookup, SeedRows: [Row(name: "Closed")])]
		};

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(batch);

		// Assert
		repeat.ResumePlan.FailedOperation.OperationIndex.Should().Be(1, because: "the second operation stopped the batch");
		repeat.ResumePlan.Operations.Select(operation => operation.Type).Should().Equal(["seed-data", "seed-data", "seed-data"],
			because: "the failed operation, the one that did not run and the rows left out are still to do");
		repeat.ResumePlan.Operations[2].SeedRows.Should().ContainSingle(because: "the first row of that operation is written")
			.Which.Localizations["fr-FR"]["Name"].Should().Be("Inconnu", because: "it is the row that was left out, whole");
		repeat.ResumePlan.Instruction.Should().Contain("for the seed rows left out: read the rows of these tables",
			because: "sent as it is, the plan would insert a row that may be there");
		JsonSerializer.Serialize(repeat).Should().StartWith("{\"success\":false,\"not-done\":\"NOT DONE",
			because: "the rows left out are named first, also when something else stopped the batch");
	}

	[Test]
	[Description("When a row is refused while a batch is finished, the plan carries the create with its rows: a seed-data operation would insert the rows without a key again.")]
	public async Task SchemaSync_ShouldResumeWithTheCreate_WhenARowIsRefusedInARepeatedBatch() {
		// Arrange
		_table.RefusedName = "Done";

		// Act
		SchemaSyncResponse repeat = await Tool().SchemaSync(Batch(Row(name: "New"), Row(), Row(name: "Done")));

		// Assert
		repeat.Success.Should().BeFalse(because: "the site refused a row");
		SchemaSyncOperation resumed = repeat.ResumePlan.Operations.Should().ContainSingle(because: "there is one operation").Subject;
		resumed.Type.Should().Be("create-lookup", because: "only the create tells the rows that may be there from the others");
		resumed.SeedRows.Should().HaveCount(3, because: "the create finds the written ones by itself");
	}

	[Test]
	[Description("When the resume plan is the very batch that was sent, its instruction asks for run-again: without it the stored failure is answered and nothing is applied.")]
	public async Task SchemaSync_ShouldAskForRunAgain_WhenThePlanIsTheBatchThatWasSent() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal();
		SchemaSyncArgs batch = Batch(Row(name: "New"), Row(name: "Done"));
		_table.RefusedName = "Done";
		SchemaSyncResumePlan plan = (await Tool(journal: journal).SchemaSync(batch)).ResumePlan;
		SchemaSyncArgs resumed = batch with { Operations = plan.Operations };
		_table.RefusedName = null;

		// Act
		SchemaSyncResponse plain = await Tool(journal: journal).SchemaSync(resumed);
		IReadOnlyList<string> afterPlain = [.. _table.Names];
		SchemaSyncResponse again = await Tool(journal: journal).SchemaSync(resumed with { RunAgain = true });

		// Assert
		plan.Instruction.Should().Contain("run-again: true", because: "the plan has to work when it is followed to the letter");
		plan.Instruction.Should().NotContain("inserts again", because: "a create recognises the rows that are there");
		plain.EarlierRun.Should().Contain("ALREADY RAN", because: "the plan is the batch whose failure is stored");
		afterPlain.Should().Equal(["New"], because: "the stored result is answered and nothing is applied");
		again.Success.Should().BeTrue(because: "the site takes the row now");
		_table.Names.Should().Equal(["New", "Done"], because: "the missing row is written, and no row twice");
	}

	[Test]
	[Description("A seed-data operation writes a row without a Name or an Id again, so a plan that sends such a batch once more says so.")]
	public async Task SchemaSync_ShouldWarnOfRowsWithoutAKey_WhenThePlanRunsASeedDataOperationAgain() {
		// Arrange
		_table.RefusedName = "Done";
		SchemaSyncArgs batch = new("dev", "UsrPkg", [new SchemaSyncOperation("seed-data", Lookup, SeedRows: [Row(), Row(name: "Done")])]);

		// Act
		SchemaSyncResumePlan plan = (await Tool(journal: Journal()).SchemaSync(batch)).ResumePlan;

		// Assert
		plan.Instruction.Should().ContainAll(["run-again: true", "inserts again"],
			because: "the first row was written before the second one was refused");
	}

	[Test]
	[Description("A plan that leaves out what is done is a batch of its own, so it needs no run-again.")]
	public async Task SchemaSync_ShouldNotAskForRunAgain_WhenThePlanIsAnotherBatch() {
		// Arrange
		_table.RefusedName = "Done";
		SchemaSyncArgs batch = Batch(Row(name: "New"));
		batch = batch with {
			Operations = [.. batch.Operations, new SchemaSyncOperation("seed-data", Lookup, SeedRows: [Row(name: "Done")])]
		};

		// Act
		SchemaSyncResumePlan plan = (await Tool(journal: Journal()).SchemaSync(batch)).ResumePlan;

		// Assert
		plan.Operations.Should().ContainSingle(because: "the first operation is done");
		plan.Instruction.Should().NotContain("run-again", because: "nothing is stored for the shorter batch");
	}

	[Test]
	[Description("The stored result of a batch with rows left out starts like the first answer, so a caller that lost that answer does not take the batch for finished.")]
	public async Task SchemaSync_ShouldSayWhatIsNotDone_WhenTheStoredResultIsAnswered() {
		// Arrange
		SchemaSyncBatchJournal journal = Journal();
		SchemaSyncArgs batch = Batch(Row(name: "New"), Row());
		await Tool(journal: journal).SchemaSync(batch);

		// Act
		SchemaSyncResponse stored = await Tool(journal: journal).SchemaSync(batch);

		// Assert
		stored.EarlierRun.Should().Contain("ALREADY RAN", because: "this call applied nothing");
		JsonSerializer.Serialize(stored).Should().StartWith("{\"success\":false,\"not-done\":\"NOT DONE",
			because: "the stored result is read by a caller that never saw the first answer");
	}

	private SchemaSyncTool Tool(ISchemaConvergenceService convergence = null, CreateEntitySchemaCommand create = null,
		ISchemaSyncBatchJournal journal = null) {
		if (convergence is null) {
			convergence = Substitute.For<ISchemaConvergenceService>();
			convergence.Classify(Arg.Any<SchemaConvergenceTarget>())
				.Returns(new SchemaConvergencePlan(SchemaConvergenceOutcome.AlreadySatisfied, [], [], null, null));
		}
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns("tenant-a");
		resolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(_ => new CreateDataBindingDbCommand(_table.CreateService(), Substitute.For<ILogger>()));
		resolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>()).Returns(create);
		resolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		return new SchemaSyncTool(resolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>(), batchJournal: journal);
	}

	private static SchemaSyncBatchJournal Journal() => new(new MockFileSystem(), Substitute.For<IFileSecurityHardening>(),
		new RecordingFileGate(), Substitute.For<IProcessLivenessProbe>(), TimeProvider.System, "/clio/mcp", 100, DateTime.UtcNow);

	private static SchemaSyncArgs Batch(params SchemaSyncSeedRow[] rows) => new("dev", "UsrPkg", [
		new SchemaSyncOperation("create-lookup", Lookup,
			TitleLocalizations: new Dictionary<string, string> { ["en-US"] = "Task status" }, SeedRows: rows)
	]);

	private static SchemaSyncSeedRow Row(string id = null, string name = null) {
		Dictionary<string, JsonElement> values = new() { ["Description"] = Text("a status") };
		if (id is not null) {
			values["Id"] = Text(id);
		}
		if (name is not null) {
			values["Name"] = Text(name);
		}
		return new SchemaSyncSeedRow(values);
	}

	private static SchemaSyncSeedRow Translated(SchemaSyncSeedRow row, string name) => row with {
		Localizations = new Dictionary<string, Dictionary<string, string>> { ["fr-FR"] = new() { ["Name"] = name } }
	};

	private static JsonElement Text(string value) => JsonSerializer.SerializeToElement(value);

	/// <summary>A create that reached the site, and whose answer was lost on the way back.</summary>
	private sealed class LostAnswerCreateCommand() : CreateEntitySchemaCommand(
		Substitute.For<IRemoteEntitySchemaCreator>(), Substitute.For<ILogger>()) {
		public override int Execute(CreateEntitySchemaOptions options) =>
			throw new System.Net.Http.HttpRequestException("No such host is known.");
	}

	/// <summary>The table of the lookup and the package's binding, as the site keeps them.</summary>
	private sealed class StatusTable {
		private static readonly DataBindingDbSchema Schema = new(Guid.NewGuid(), Lookup, ["Id", "Name", "Description"], [
			new DataBindingSchemaColumn(Guid.NewGuid(), "Id", 0, null),
			new DataBindingSchemaColumn(Guid.NewGuid(), "Name", 28, null),
			new DataBindingSchemaColumn(Guid.NewGuid(), "Description", 28, null)
		]);

		private readonly List<(string Id, string Name)> _rows = [];
		private Guid? _bindingUId;

		public IEnumerable<string> Ids => _rows.Select(row => row.Id);

		public IEnumerable<string> Names => _rows.Select(row => row.Name);

		public IReadOnlyList<string> BoundIds { get; private set; } = [];

		/// <summary>The French names, each with the Id of the record it was written to.</summary>
		public List<(string Id, string Name)> Translations { get; } = [];

		/// <summary>The Name of a row the site refuses to write.</summary>
		public string RefusedName { get; set; }

		public void Add(string id, string name) => _rows.Add((id, name));

		public IDataBindingDbService CreateService() {
			IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
			urls.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns(call => call.Arg<ServiceUrlBuilder.KnownRoute>().ToString());
			IApplicationClient client = Substitute.For<IApplicationClient>();
			client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
				.Returns(call => Answer(call.ArgAt<string>(0), call.ArgAt<string>(1)));
			return new DataBindingDbService(client, urls, CreateWriter(), CreateLocalizer(),
				Substitute.For<IBindingBinaryColumnTypeResolver>(), Substitute.For<IDataBindingSnapshotReader>(),
				Substitute.For<ICredentialPassthroughToolGuard>(), Substitute.For<ILogger>());
		}

		private IDataBindingDbLocalizer CreateLocalizer() {
			IDataBindingDbLocalizer localizer = Substitute.For<IDataBindingDbLocalizer>();
			localizer.Validate(default, default, default, default).ReturnsForAnyArgs(call =>
				call.Arg<IReadOnlyList<DataBindingRowLocalization>>().Any(row => row.Cultures.Count > 0)
					? new DataBindingLocalizationPlan("en-US")
					: null);
			localizer.Write(default, default, default).ReturnsForAnyArgs(call => {
				foreach ((string id, DataBindingRowLocalization row) in
					call.Arg<IReadOnlyList<(string RowId, DataBindingRowLocalization Localization)>>()) {
					if (row.Cultures.TryGetValue("fr-FR", out IReadOnlyDictionary<string, string> french)) {
						Translations.Add((id, french["Name"]));
					}
				}
				return [];
			});
			return localizer;
		}

		private IPackageDataBindingWriter CreateWriter() {
			IPackageDataBindingWriter writer = Substitute.For<IPackageDataBindingWriter>();
			writer.ResolvePackage(Arg.Any<string>()).Returns(new PackageRef(Guid.NewGuid(), "UsrPkg"));
			writer.FetchSchema(Lookup).Returns(Schema);
			writer.RowExists(Lookup, Arg.Any<Guid>())
				.Returns(call => _rows.Any(row => Guid.Parse(row.Id) == call.Arg<Guid>()));
			writer.FindBinding(Arg.Any<Guid>(), Arg.Any<string>())
				.Returns(_ => _bindingUId is { } uId ? new PackageDataBindingRef(uId, Lookup) : null);
			writer.FetchBoundRows(Arg.Any<Guid>()).Returns(_ => BoundIds
				.Select(id => new Dictionary<string, System.Text.Json.Nodes.JsonNode> { ["Id"] = id }).ToList());
			writer.ReadStoredShape(Arg.Any<PackageRef>(), Arg.Any<Guid>()).Returns(new StoredBindingShape(0,
				[.. Schema.SchemaColumns.Select(column => new StoredBindingColumn(column.UId, column.Name, column.Name == "Id", false))]));
			writer.SaveBinding(Arg.Any<PackageRef>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DataBindingDbSchema>(),
					Arg.Any<IReadOnlyList<string>>(), Arg.Any<Guid?>(), Arg.Any<DataBindingColumnPolicy>())
				.Returns(call => {
					BoundIds = [.. call.Arg<IReadOnlyList<string>>()];
					return (_bindingUId = Guid.NewGuid()).Value;
				});
			writer.When(it => it.ResaveBinding(Arg.Any<PackageRef>(), Arg.Any<string>(), Arg.Any<DataBindingContent>(),
					Arg.Any<Guid>(), Arg.Any<StoredBindingShape>(), Arg.Any<DataBindingColumnPolicy>()))
				.Do(call => BoundIds = [.. call.Arg<DataBindingContent>().BoundRecordIds]);
			return writer;
		}

		private string Answer(string route, string body) {
			if (route == nameof(ServiceUrlBuilder.KnownRoute.Select)) {
				return JsonSerializer.Serialize(new { success = true, rows = _rows.Select(row => new { row.Id, row.Name }) });
			}
			using JsonDocument insert = JsonDocument.Parse(body);
			JsonElement values = insert.RootElement.GetProperty("columnValues").GetProperty("items");
			if (RefusedName is not null && Read(values, "Name") == RefusedName) {
				return "{\"success\":false,\"rowsAffected\":0,\"errorInfo\":{\"errorCode\":\"SecurityException\",\"message\":\"Refused.\"}}";
			}
			Add(Read(values, "Id"), Read(values, "Name"));
			return "{\"success\":true,\"rowsAffected\":1}";
		}

		private static string Read(JsonElement values, string column) =>
			values.TryGetProperty(column, out JsonElement value)
				? value.GetProperty("parameter").GetProperty("value").GetString()
				: null;
	}
}
