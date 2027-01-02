using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.RuntimeVerification;
using Clio.Common;
using Clio.Common.EntitySchema;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.RuntimeVerification;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class CreatedRecordWatcherTests {

	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";
	private const string Baseline = "2026-10-12T23:24:50.907";
	private const string KnownId = "489ae227-5516-487b-aa09-77de84b6feb4";
	private const string NewId = "8b2a5bd0-138b-4d52-90f6-a50d5433b9b4";
	private const string MeId = "410006e1-ca4e-4502-a9ec-e54d922d2c00";

	private static RuntimeEntitySchemaResult Schema(string name, string titleColumn, params (string Column, string Reference)[] lookups) =>
		new(Guid.NewGuid(), name, Guid.NewGuid(), titleColumn, null,
			[.. lookups.Select(lookup => new RuntimeEntitySchemaColumnResult(Guid.NewGuid(), lookup.Column, null, null, 10,
				false, false, lookup.Reference))]);

	private sealed record Harness(CreatedRecordWatcher Watcher, List<JObject> Queries, IRuntimeEntitySchemaReader SchemaReader,
		IApplicationClient Client);

	// Answers the "newest" query (rowCount 1, no filter), the "at baseline" query (no title column) and the
	// "since baseline" query (title column requested) from the given row sets.
	private static Harness Create(string newestRows, string atBaselineRows, string sinceBaselineRows,
		RuntimeEntitySchemaResult schema = null) {
		List<JObject> queries = [];
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				JObject query = JObject.Parse(call.ArgAt<string>(1));
				queries.Add(query);
				JObject columns = (JObject)query["columns"]["items"];
				if (query.Value<string>("rootSchemaName") == "Contact") {
					return "{\"success\":true,\"rows\":[{\"Id\":\"" + MeId + "\"}]}";
				}
				string rows = query.Value<int>("rowCount") == 1 && columns.Count == 1 ? newestRows
					: columns.ContainsKey("Title") ? sinceBaselineRows
					: atBaselineRows;
				return "{\"success\":true,\"rows\":" + rows + "}";
			});
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		IRuntimeEntitySchemaReader schemaReader = Substitute.For<IRuntimeEntitySchemaReader>();
		schemaReader.GetByName(Arg.Any<string>(), Arg.Any<int>())
			.Returns(schema ?? Schema("Activity", "Title", ("Owner", "Contact")));
		return new Harness(new CreatedRecordWatcher(client, urlBuilder, schemaReader), queries, schemaReader, client);
	}

	[Test]
	[Description("A watch name typed in another case is stored in the platform's own spelling, so the cleanup can match it against the platform's reference names.")]
	public void Capture_Should_Use_The_Platforms_Spelling_Of_The_Entity_Name() {
		// Arrange
		Harness harness = Create("[]", "[]", "[]");

		// Act
		WatchBaseline baseline = harness.Watcher.Capture(["activity"], 10_000);

		// Assert
		baseline.Entities.Single().Entity.Should().Be("Activity",
			because: "the schema reader returns the canonical name, and References hold canonical names too");
	}

	[Test]
	[Description("A watch name in another case that the schema reader does not find is looked up in SysSchema, and the platform's spelling is watched (the sandbox's reader matched names exactly, so 'activity' was not watched).")]
	public void Capture_Should_Resolve_A_Name_The_Schema_Reader_Matches_Exactly() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				JObject query = JObject.Parse(call.ArgAt<string>(1));
				if (query.Value<string>("rootSchemaName") != "SysSchema") {
					return "{\"success\":true,\"rows\":[]}";
				}
				// As PostgreSQL would: a text filter matches exactly, so only a case-blind prefix match finds the name.
				bool byPrefix = query.ToString().Contains("\"comparisonType\": 9");
				return byPrefix
					? "{\"success\":true,\"rows\":[{\"Name\":\"Account\"},{\"Name\":\"ActivityCategory\"},{\"Name\":\"Activity\"}]}"
					: "{\"success\":true,\"rows\":[]}";
			});
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		IRuntimeEntitySchemaReader schemaReader = Substitute.For<IRuntimeEntitySchemaReader>();
		schemaReader.GetByName("activity", Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("Can't find EntitySchema by Name: activity"));
		schemaReader.GetByName("Activity", Arg.Any<int>()).Returns(Schema("Activity", "Title"));
		CreatedRecordWatcher watcher = new(client, urlBuilder, schemaReader);

		// Act
		WatchBaseline baseline = watcher.Capture(["activity"], 10_000);

		// Assert
		EntityWatch watch = baseline.Entities.Single();
		watch.Error.Should().BeNull(because: "the entity exists; only the case of its name differed");
		watch.Entity.Should().Be("Activity", because: "the platform's spelling is what is watched and reported");
	}

	[Test]
	[Description("The SysSchema lookup is narrowed by every case variant of the name's first three letters, so it is case-blind on PostgreSQL too.")]
	public void CasePrefixes_Should_List_Every_Case_Variant_Of_The_First_Three_Letters() {
		// Act
		IReadOnlyList<string> prefixes = CreatedRecordWatcher.CasePrefixes("activity");
		IReadOnlyList<string> digits = CreatedRecordWatcher.CasePrefixes("a1x");

		// Assert
		prefixes.Should().BeEquivalentTo(
			["act", "acT", "aCt", "aCT", "Act", "AcT", "ACt", "ACT"], because: "each letter is tried in both cases");
		digits.Should().BeEquivalentTo(["a1x", "a1X", "A1x", "A1X"], because: "a character without case is kept as is");
	}

	[Test]
	[Description("The SysSchema page is read in Name order, so the 5000 rows that are read are the same on every run and the entity's own row is not dropped by an arbitrary cut.")]
	public void Capture_Should_Read_The_SysSchema_Candidates_In_Name_Order() {
		// Arrange
		List<JObject> sysSchemaQueries = [];
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				JObject query = JObject.Parse(call.ArgAt<string>(1));
				if (query.Value<string>("rootSchemaName") == "SysSchema") {
					sysSchemaQueries.Add(query);
					return "{\"success\":true,\"rows\":[{\"Name\":\"Activity\"}]}";
				}
				return "{\"success\":true,\"rows\":[]}";
			});
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		IRuntimeEntitySchemaReader schemaReader = Substitute.For<IRuntimeEntitySchemaReader>();
		schemaReader.GetByName("activity", Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("Can't find EntitySchema by Name: activity"));
		schemaReader.GetByName("Activity", Arg.Any<int>()).Returns(Schema("Activity", "Title"));
		CreatedRecordWatcher watcher = new(client, urlBuilder, schemaReader);

		// Act
		watcher.Capture(["activity"], 10_000);

		// Assert
		JObject query = sysSchemaQueries.Should().ContainSingle().Subject;
		JToken nameColumn = query.SelectToken("columns.items.Name");
		nameColumn.Should().NotBeNull();
		nameColumn["orderDirection"]!.Value<int>().Should().Be(1, because: "the candidates are read in ascending Name order");
		nameColumn["orderPosition"]!.Value<int>().Should().Be(0);
	}

	[Test]
	[Description("A new record of an entity without CreatedBy is reported without its author: the server drops the column, and that must not make the entity unreadable.")]
	public void Collect_Should_Report_A_Record_Without_Author_When_The_Entity_Has_No_CreatedBy() {
		// Arrange
		Harness harness = Create("[]", "[]", "[]");
		WatchBaseline baseline = harness.Watcher.Capture(["Activity"], 10_000);
		harness.Client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"success\":true,\"notFoundColumns\":[\"ClioCreatedBy\"],\"rows\":[{{\"Id\":\"{NewId}\","
				+ $"\"CreatedOn\":\"{Baseline}\",\"Title\":\"Task\"}}]}}");

		// Act
		WatchOutcome outcome = harness.Watcher.Collect(baseline, 10_000);

		// Assert
		outcome.Warnings.Should().BeEmpty(because: "a missing author is handled, not a failed read");
		outcome.Created.Should().ContainSingle(because: "the record is new")
			.Which.CreatedById.Should().BeNull(because: "nothing says who created it, so a cleanup leaves it");
	}

	[Test]
	[Description("The baseline is the newest CreatedOn exactly as DataService wrote it - milliseconds kept - and is sent back as a quoted JSON date, so the after-run read compares like with like; a record already at the baseline is not reported, a new one is, with its primary display value as title.")]
	public void Collect_Should_Report_Only_Records_Created_After_The_Baseline() {
		// Arrange
		Harness harness = Create(
			$"[{{\"CreatedOn\":\"{Baseline}\"}}]",
			$"[{{\"Id\":\"{KnownId}\",\"CreatedOn\":\"{Baseline}\"}}]",
			$"[{{\"Id\":\"{KnownId}\",\"CreatedOn\":\"{Baseline}\",\"Title\":\"Old\"}},"
			+ $"{{\"Id\":\"{NewId}\",\"CreatedOn\":\"2026-10-12T23:25:16.345\",\"Title\":\"Task\","
			+ $"\"ClioCreatedBy\":{{\"value\":\"{MeId}\",\"displayValue\":\"Supervisor\"}}}}]");

		// Act
		WatchBaseline baseline = harness.Watcher.Capture(["Activity"], 10_000);
		WatchOutcome outcome = harness.Watcher.Collect(baseline, 10_000);

		// Assert
		CreatedRecord created = outcome.Created.Should()
			.ContainSingle(because: "only the row that was not there before the action is new").Which;
		(created.Entity, created.Id, created.Title).Should().Be(("Activity", NewId, "Task"),
			because: "the record is named by entity, id and its primary display value");
		created.CreatedById.Should().Be(MeId, because: "the creator decides whether a cleanup may delete the record");
		baseline.CurrentUserContactId.Should().Be(MeId,
			because: "the calling user's contact is read once, through the CurrentUserContact macro");
		JObject since = harness.Queries.Last();
		since["filters"]["items"]["sinceBaseline"]["rightExpression"]["parameter"]["value"].ToString()
			.Should().Be($"\"{Baseline}\"",
				because: "DataService refuses an unquoted date, and a culture-formatted one without milliseconds "
					+ "selects the wrong rows - the defect a JObject.Parse round trip caused live");
		since["filters"]["items"]["sinceBaseline"]["comparisonType"].Value<int>().Should().Be(8,
			because: "greater-or-equal keeps a record created in the same millisecond as the baseline");
		baseline.Entities.Single().References.Should().Contain("Contact",
			because: "the lookup targets order the cleanup");
		outcome.Warnings.Should().BeEmpty(because: "every read succeeded");
	}

	[Test]
	[Description("An entity that had no rows before the action has no baseline, so every row read afterwards is new.")]
	public void Collect_Should_Report_Every_Row_Of_A_Table_That_Was_Empty() {
		// Arrange
		Harness harness = Create("[]", "[]", $"[{{\"Id\":\"{NewId}\",\"CreatedOn\":\"2026-10-12T23:25:16.345\",\"Title\":\"Task\"}}]");

		// Act
		WatchBaseline baseline = harness.Watcher.Capture(["Activity"], 10_000);
		WatchOutcome outcome = harness.Watcher.Collect(baseline, 10_000);

		// Assert
		baseline.Entities.Single().Baseline.Should().BeNull(because: "an empty table has no newest row");
		outcome.Created.Select(record => record.Id).Should().Equal([NewId], because: "the table was empty before");
		((JObject)harness.Queries.Last()["filters"]["items"]).ContainsKey("sinceBaseline").Should().BeFalse(
			because: "with no baseline there is no lower bound to filter on");
	}

	[Test]
	[Description("A row with no CreatedOn never becomes the baseline: the newest query filters it out (PostgreSQL sorts NULL first in a descending order), and an empty value is treated as no baseline instead of a lower bound that could report every existing row.")]
	public void Capture_Should_Ignore_A_Row_Without_CreatedOn() {
		// Arrange
		Harness harness = Create("[{\"CreatedOn\":null}]", "[]", "[]");

		// Act
		WatchBaseline baseline = harness.Watcher.Capture(["Activity"], 10_000);
		harness.Watcher.Collect(baseline, 10_000);

		// Assert
		baseline.Entities.Single().Baseline.Should().BeNull(because: "an empty CreatedOn is no lower bound");
		JObject newest = CreatedRecordWatcher.BuildNewestQuery("Activity");
		newest["filters"]["items"]["hasCreatedOn"]["comparisonType"].Value<int>().Should().Be(2,
			because: "only rows that have a CreatedOn can be the newest one");
		harness.Queries.Last()["filters"]["items"]["hasCreatedOn"].Should().NotBeNull(
			because: "a row without CreatedOn predates the run and is never reported as created");
	}

	[Test]
	[Description("When more existing rows share the newest CreatedOn than can be remembered, the entity is not watched: a pre-existing row past the cap would otherwise be reported as created and deleted by a cleanup.")]
	public void Capture_Should_Not_Watch_An_Entity_Whose_Newest_Rows_Exceed_The_Known_Id_Cap() {
		// Arrange
		string atBaseline = "[" + string.Join(",", Enumerable.Range(0, 501)
			.Select(_ => $"{{\"Id\":\"{Guid.NewGuid()}\",\"CreatedOn\":\"{Baseline}\"}}")) + "]";
		Harness harness = Create($"[{{\"CreatedOn\":\"{Baseline}\"}}]", atBaseline, atBaseline);

		// Act
		WatchBaseline baseline = harness.Watcher.Capture(["Activity"], 10_000);
		WatchOutcome outcome = harness.Watcher.Collect(baseline, 10_000);

		// Assert
		baseline.Entities.Single().Error.Should().Contain("cannot be told apart",
			because: "the known ids would be truncated");
		outcome.Created.Should().BeEmpty(because: "an unwatched entity reports nothing, so nothing pre-existing is deleted");
	}

	[Test]
	[Description("An entity not yet read when stopAt passes is reported unread instead of being read after the tool answered.")]
	public void Collect_Should_Not_Read_After_StopAt() {
		// Arrange
		Harness harness = Create("[]", "[]", "[]");
		WatchBaseline baseline = harness.Watcher.Capture(["Activity"], 10_000);
		int before = harness.Queries.Count;

		// Act
		WatchOutcome outcome = harness.Watcher.Collect(baseline, 10_000, DateTimeOffset.UtcNow.AddSeconds(-1));

		// Assert
		harness.Queries.Should().HaveCount(before, because: "no request is sent past stopAt");
		outcome.Warnings.Should().ContainSingle(because: "the unread entity must be named")
			.Which.Should().Contain("response deadline", because: "the warning says why it was not read");
	}

	[Test]
	[Description("A name that is not a plain schema name is never sent to the server; it comes back as a warning, and the other entities are still watched.")]
	public void Capture_Should_Refuse_A_Name_That_Is_Not_A_Schema_Name() {
		// Arrange
		Harness harness = Create("[]", "[]", "[]");

		// Act
		WatchBaseline baseline = harness.Watcher.Capture(["Activity;drop", "Activity"], 10_000);
		WatchOutcome outcome = harness.Watcher.Collect(baseline, 10_000);

		// Assert
		harness.SchemaReader.DidNotReceive().GetByName("Activity;drop", Arg.Any<int>());
		outcome.Warnings.Should().ContainSingle(because: "the bad name must be reported, not silently dropped")
			.Which.Should().Contain("not a plain entity schema name", because: "the warning says why");
		baseline.Entities.Should().HaveCount(2, because: "the valid entity is still watched");
	}

	[Test]
	[Description("An entity whose schema cannot be read is reported as not watched instead of failing the whole verification.")]
	public void Capture_Should_Report_An_Entity_It_Cannot_Read() {
		// Arrange
		Harness harness = Create("[]", "[]", "[]");
		harness.SchemaReader.GetByName("Missing", Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("Schema not found"));

		// Act
		WatchOutcome outcome = harness.Watcher.Collect(harness.Watcher.Capture(["Missing"], 10_000), 10_000);

		// Assert
		outcome.Created.Should().BeEmpty(because: "nothing could be read");
		outcome.Warnings.Should().ContainSingle(because: "the unreadable entity must be named")
			.Which.Should().Contain("'Missing' was not watched", because: "the caller learns which entity is blind");
	}
}

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ProcessRunMonitorTests {

	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";
	private const string CancelUrl = "http://sandbox/0/ServiceModel/ProcessEngineService.svc/CancelExecution";
	private static readonly Guid ProcessId = Guid.Parse("e29511a0-b05e-4b8f-8155-a8a25b76754e");

	private static (ProcessRunMonitor Monitor, IApplicationClient Client) Create(Func<JObject, string> rows) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => "{\"success\":true,\"rows\":" + rows(JObject.Parse(call.ArgAt<string>(1))) + "}");
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.CancelProcessExecution).Returns(CancelUrl);
		return (new ProcessRunMonitor(client, urlBuilder), client);
	}

	[Test]
	[Description("A parked run reads as running, with the elements it waits on named by caption and short type.")]
	public void Read_Should_Report_The_Elements_A_Running_Run_Waits_On() {
		// Arrange
		(ProcessRunMonitor monitor, _) = Create(query => query.Value<string>("rootSchemaName") == "SysProcessLog"
			? "[{\"StatusValue\":1,\"ErrorDescription\":\"\"}]"
			: "[{\"Caption\":\"Task 1\",\"Type\":\"Terrasoft.Core.Process.ProcessSchemaUserTask\"}]");

		// Act
		ProcessRunState state = monitor.Read(ProcessId, 10_000);

		// Assert
		state.StatusValue.Should().Be(1, because: "SysProcessStatus.Value 1 is Running");
		state.IsTerminal.Should().BeFalse(because: "a running run has not ended");
		state.WaitingOn.Should().Equal([new WaitingElement("Task 1", "ProcessSchemaUserTask")],
			because: "the caller is told what the run waits for, which is what makes waiting longer unnecessary");
	}

	[Test]
	[Description("A failed run reads as terminal with the first line of the logged error; the stack trace is dropped.")]
	public void Read_Should_Report_The_First_Line_Of_The_Error() {
		// Arrange
		(ProcessRunMonitor monitor, _) = Create(_ =>
			"[{\"StatusValue\":3,\"ErrorDescription\":\"System.Exception: boom\\r\\n   at X()\"}]");

		// Act
		ProcessRunState state = monitor.Read(ProcessId, 10_000);

		// Assert
		state.IsTerminal.Should().BeTrue(because: "Error is a final status");
		state.ErrorSummary.Should().Be("System.Exception: boom", because: "the first line is the actionable part");
	}

	[Test]
	[Description("A failed run that logged no error of its own reports the error of its failed sub-process, found by the Root lookup of the sub-process's row; another run's failure is not picked up (APD-21431).")]
	public void Read_Should_Report_The_Error_Of_A_Failed_Sub_Process() {
		// Arrange
		const string otherRunId = "5d6d8c37-50f1-4d39-8a8b-2f8f7f7d1e11";
		string rootRunId = ProcessId.ToString("D");
		IApplicationClient client = Substitute.For<IApplicationClient>();
		ProcessLogTable processLog = new(
			new ProcessLogTable.Run(otherRunId, otherRunId, Status: 3, Error: "System.Exception: another run"),
			new ProcessLogTable.Run(rootRunId, rootRunId, Status: 3),
			new ProcessLogTable.Run("9a0a3b1e-6c0b-4f9b-9c43-1f7b8a0d9e22", rootRunId, Status: 3,
				Error: "System.Exception: boom\r\n   at X()"));
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => processLog.Answer(JObject.Parse(call.ArgAt<string>(1))));
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		ProcessRunMonitor monitor = new(client, urlBuilder);

		// Act
		ProcessRunState state = monitor.Read(ProcessId, 10_000);

		// Assert
		state.StatusValue.Should().Be(3, because: "the root run ended in error");
		state.ErrorSummary.Should().Be("System.Exception: boom",
			because: "the root logged no text, so the reason is the one its sub-process logged");
	}

	[Test]
	[Description("A failed read of the elements a running run waits on keeps the root status that was read, with an empty waitingOn and a note, instead of failing the whole read.")]
	public void Read_Should_Keep_The_Status_When_The_Waiting_Elements_Cannot_Be_Read() {
		// Arrange
		(ProcessRunMonitor monitor, _) = Create(query => query.Value<string>("rootSchemaName") == "SysProcessLog"
			? "[{\"StatusValue\":1,\"ErrorDescription\":\"\"}]"
			: throw new InvalidOperationException("The operation has timed out."));

		// Act
		ProcessRunState state = monitor.Read(ProcessId, 10_000);

		// Assert
		state.StatusValue.Should().Be(1, because: "the root status was read and stands on its own");
		state.WaitingOn.Should().BeEmpty(because: "the elements could not be read");
		state.Note.Should().Contain("could not be read", because: "the caller is told why waitingOn is empty");
	}

	[Test]
	[Description("A run whose log row does not exist reads as not found rather than as some status.")]
	public void Read_Should_Report_A_Missing_Row_As_Not_Found() {
		// Arrange
		(ProcessRunMonitor monitor, _) = Create(_ => "[]");

		// Act
		ProcessRunState state = monitor.Read(ProcessId, 10_000);

		// Assert
		state.Found.Should().BeFalse(because: "there is no row to read a status from");
	}

	[Test]
	[Description("Cancel posts the id as ONE string, the shape CancelExecution splits on ';' - a JSON array is accepted with 200 and cancels nothing - and reads an empty answer as accepted.")]
	public void Cancel_Should_Post_The_Id_As_A_Single_String() {
		// Arrange
		(ProcessRunMonitor monitor, IApplicationClient client) = Create(_ => "[]");
		client.ExecuteNonReplayablePostRequest(CancelUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);

		// Act
		string error = monitor.Cancel(ProcessId, 10_000);

		// Assert
		error.Should().BeNull(because: "the service returns nothing when it accepts the request");
		client.Received(1).ExecuteNonReplayablePostRequest(CancelUrl,
			$"{{\"processDataIds\":\"{ProcessId:D}\"}}", 10_000, 1, Arg.Any<int>());
	}

	[Test]
	[Description("Any body from CancelExecution, which returns void, is reported as an error.")]
	public void Cancel_Should_Report_A_Body_As_An_Error() {
		// Arrange
		(ProcessRunMonitor monitor, IApplicationClient client) = Create(_ => "[]");
		client.ExecuteNonReplayablePostRequest(CancelUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("<html>Request Error</html>");

		// Act
		string error = monitor.Cancel(ProcessId, 10_000);

		// Assert
		error.Should().Contain("Request Error", because: "the caller must learn the cancel did not go through");
	}

	private static readonly Guid SplitUId = Guid.Parse("6a0b1c64-2b43-4bd5-a7e6-0d7d1ef40a11");
	private static readonly Guid StartUId = Guid.Parse("0e8c0c55-87a4-4cc5-9a45-7d1e9a2b5c22");
	private static readonly Guid WaitUId = Guid.Parse("9d3f5b1e-4c2a-4e8b-b1f0-3a6c7d8e9f33");
	private static readonly Guid FollowUpUId = Guid.Parse("4b7e2d90-6f1a-4c3b-8e5d-1a2b3c4d5e44");
	private static readonly Guid OtherFollowUpUId = Guid.Parse("7c1d3e5f-8a2b-4d6c-9e0f-2b3c4d5e6f55");
	private static readonly Guid ThrowUId = Guid.Parse("2e4f6a8c-1b3d-4f5a-8c7e-3c4d5e6f7a66");
	private static readonly Guid TaskUId = Guid.Parse("5f7a9c1e-3d5b-4a7c-9e1f-4d5e6f7a8b77");
	private static readonly Guid OtherWaitUId = Guid.Parse("8a2c4e6f-5d7b-4b9c-8f2a-6e7f8a9b0c88");

	// Start -> parallel split -> "Wait for approval" -> FollowUp.
	private static MessageWait WaitAfterSplit() =>
		new(WaitUId, "Wait for approval", [[SplitUId, StartUId]]) { Outgoing = [[FollowUpUId]], RunStart = StartUId };

	[Test]
	[Description("A message wait has no log row, so a wait whose way in completed and whose way out has no row is named as the element the run is parked on, typed as the schema element the log would carry.")]
	public void ReadMessageWaits_Should_Name_A_Wait_Whose_Way_In_Completed_And_Which_Never_Ran() {
		// Arrange
		JObject sent = null;
		(ProcessRunMonitor monitor, _) = Create(query => {
			sent = query;
			return $"[{{\"SchemaElementUId\":\"{StartUId}\",\"StatusValue\":2}},"
				+ $"{{\"SchemaElementUId\":\"{SplitUId}\",\"StatusValue\":2}}]";
		});

		// Act
		IReadOnlyList<WaitingElement> parked = monitor.ReadMessageWaits(ProcessId, [WaitAfterSplit()], 10_000).Parked;

		// Assert
		parked.Should().Equal([new WaitingElement("Wait for approval", "ProcessSchemaIntermediateCatchMessageEvent")],
			because: "the split before the wait completed and the wait has no row, so the run is parked on it");
		sent.Value<string>("rootSchemaName").Should().Be("SysProcessElementLog",
			because: "per-element execution is logged there");
		sent.ToString().Should().Contain(ProcessId.ToString("D"), because: "only this run's rows count")
			.And.Contain(WaitUId.ToString("D"), because: "the wait's own rows also count, should a platform log it")
			.And.Contain(SplitUId.ToString("D"), because: "the rows of the way in are read to count arrivals")
			.And.Contain(FollowUpUId.ToString("D"), because: "the rows of the way out are read to count departures");
		sent.SelectToken("columns.items.Type").Should().NotBeNull(
			because: "the row type tells a multi-instance element's iterator row from its iteration rows");
	}

	[Test]
	[Description("The capped read takes only the elements around the waits. The process's other gateways are asked for one row apart, so a loop through them cannot fill the capped read, and that one row is enough to show gateways are logged: a wait whose deciding way out is a gateway is then named.")]
	public void ReadMessageWaits_Should_Ask_The_Other_Gateways_For_One_Row_Apart() {
		// Arrange
		List<JObject> sent = [];
		(ProcessRunMonitor monitor, _) = Create(query => {
			sent.Add(query);
			return sent.Count == 1
				? $"[{{\"SchemaElementUId\":\"{TaskUId}\",\"StatusValue\":2}}]"
				: $"[{{\"SchemaElementUId\":\"{OtherWaitUId}\"}}]";
		});
		MessageWait wait = new(WaitUId, "Wait for approval", [[TaskUId]]) {
			Outgoing = [[FollowUpUId]], Gateways = [FollowUpUId, OtherWaitUId]
		};

		// Act
		MessageWaitReading reading = monitor.ReadMessageWaits(ProcessId, [wait], 10_000);

		// Assert
		sent.Should().HaveCount(2, because: "no gateway around the wait has a row, so the other gateways are asked");
		sent[0].ToString().Should().NotContain(OtherWaitUId.ToString("D"),
			because: "a gateway far from the waits must not count against the capped read");
		sent[1].Value<int>("rowCount").Should().Be(1, because: "one gateway row of the run is all the check needs");
		sent[1].ToString().Should().Contain(OtherWaitUId.ToString("D"), because: "the other gateways are asked apart")
			.And.Contain(ProcessId.ToString("D"), because: "only a row of this run shows its gateways are logged");
		reading.Parked.Should().ContainSingle(
			because: "the other gateway's row shows gateways are logged, so the decision's missing row means the run is at the wait");
	}

	[Test]
	[Description("A gateway around the waits that already has a row in the capped read shows gateways are logged, so the other gateways are not asked at all.")]
	public void ReadMessageWaits_Should_Not_Ask_The_Other_Gateways_When_A_Gateway_Around_The_Waits_Has_A_Row() {
		// Arrange
		List<JObject> sent = [];
		(ProcessRunMonitor monitor, _) = Create(query => {
			sent.Add(query);
			return $"[{{\"SchemaElementUId\":\"{TaskUId}\",\"StatusValue\":2}},"
				+ $"{{\"SchemaElementUId\":\"{SplitUId}\",\"StatusValue\":2}}]";
		});
		MessageWait wait = new(WaitUId, "Wait for approval", [[TaskUId]]) {
			Outgoing = [[FollowUpUId]], SharedOutgoing = [[SplitUId]], Gateways = [FollowUpUId, SplitUId, OtherWaitUId]
		};

		// Act
		monitor.ReadMessageWaits(ProcessId, [wait], 10_000);

		// Assert
		sent.Should().ContainSingle(because: "the split's row already shows gateways are logged, so no second read is needed");
	}

	[Test]
	[Description("The read of the other gateways only decides whether gateways are logged. When it fails, the reading counted from the capped read is kept and gateways count as not shown to be logged, so a wait a gateway decides is returned as unconfirmed instead of the whole reading being lost.")]
	public void ReadMessageWaits_Should_Keep_The_Reading_When_The_Other_Gateways_Read_Fails() {
		// Arrange
		int calls = 0;
		(ProcessRunMonitor monitor, _) = Create(_ => ++calls == 1
			? $"[{{\"SchemaElementUId\":\"{TaskUId}\",\"StatusValue\":2}}]"
			: throw new InvalidOperationException("the select timed out"));
		MessageWait wait = new(WaitUId, "Wait for approval", [[TaskUId]]) {
			Outgoing = [[FollowUpUId]], Gateways = [FollowUpUId, OtherWaitUId]
		};

		// Act
		MessageWaitReading reading = monitor.ReadMessageWaits(ProcessId, [wait], 10_000);

		// Assert
		calls.Should().Be(2, because: "no gateway around the wait has a row, so the other gateways are asked");
		reading.Parked.Should().BeEmpty(because: "without the other read nothing shows the decision's missing row is evidence");
		reading.Unconfirmed.Should().Equal(["Wait for approval"],
			because: "the run reached the wait and may still be parked on it, and the reading survives the failed read");
	}

	[Test]
	[Description("A join on a wait's way in, one of whose own ways in is an unlogged merge, may have been passed unseen while gateways are not logged: once every other way into the join has arrived, the wait is returned as unconfirmed, not left out.")]
	public void FindParkedMessageWaits_Should_Leave_A_Wait_Unconfirmed_Behind_A_Join_Fed_By_An_Unlogged_Merge() {
		// Arrange
		MessageWait wait = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			Outgoing = [[FollowUpUId]], Gateways = [SplitUId, OtherWaitUId],
			IncomingGateways = [new GatewayWaysIn(SplitUId, true, [[TaskUId], [OtherWaitUId]], null)]
		};

		// Act
		MessageWaitReading arrived = ProcessRunMonitor.FindParkedMessageWaits([wait], [(TaskUId, 2)]);
		MessageWaitReading notArrived = ProcessRunMonitor.FindParkedMessageWaits([wait], []);

		// Assert
		arrived.Parked.Should().BeEmpty(because: "nothing shows the merge was passed");
		arrived.Unconfirmed.Should().Equal(["Wait for approval"],
			because: "the merge may have been passed unseen, so the join and the wait may have been reached");
		notArrived.Unconfirmed.Should().BeEmpty(
			because: "the join's readable way in has not arrived, so the join cannot have been passed");
	}

	[Test]
	[Description("A wait the run went past as often as it arrived at it is not named: its message came. The element after the wait shows it, running or completed, and so does a row of the wait itself. A loop that arrived twice and went past once is still parked.")]
	public void FindParkedMessageWaits_Should_Compare_Arrivals_With_Departures() {
		// Arrange
		MessageWait wait = WaitAfterSplit();
		List<(Guid, int?)> released = [(SplitUId, 2), (FollowUpUId, 1)];
		List<(Guid, int?)> waitLogged = [(SplitUId, 2), (WaitUId, 2)];
		List<(Guid, int?)> loopedBack = [(SplitUId, 2), (SplitUId, 2), (FollowUpUId, 2)];

		// Act
		IReadOnlyList<WaitingElement> afterRelease = ProcessRunMonitor.FindParkedMessageWaits([wait], released).Parked;
		IReadOnlyList<WaitingElement> afterLoggedRelease = ProcessRunMonitor.FindParkedMessageWaits([wait], waitLogged).Parked;
		IReadOnlyList<WaitingElement> afterLoop = ProcessRunMonitor.FindParkedMessageWaits([wait], loopedBack).Parked;

		// Assert
		afterRelease.Should().BeEmpty(
			because: "the step after the wait started for the one arrival, so the wait is no longer waited on");
		afterLoggedRelease.Should().BeEmpty(because: "a row of the wait itself also shows the run went past it");
		afterLoop.Should().ContainSingle(because: "the second arrival has not gone past the wait yet");
	}

	[Test]
	[Description("The nearest logged element of the way in is the one counted: an unlogged split falls back to the element before it. A way in that left no row counts the run once when it reaches the start event, which every run passes and the platform never logs; any other way in with no row names nothing rather than guessing.")]
	public void FindParkedMessageWaits_Should_Use_The_Nearest_Logged_Element_And_Not_Guess() {
		// Arrange
		MessageWait wait = WaitAfterSplit();
		MessageWait afterTask = new(WaitUId, "Wait for approval", [[TaskUId]]) { Outgoing = [[FollowUpUId]] };
		List<(Guid, int?)> splitNotLogged = [(StartUId, 2)];
		List<(Guid, int?)> nothingLogged = [];
		List<(Guid, int?)> splitStillRunning = [(StartUId, 2), (SplitUId, 1)];

		// Act
		IReadOnlyList<WaitingElement> throughStart = ProcessRunMonitor.FindParkedMessageWaits([wait], splitNotLogged).Parked;
		IReadOnlyList<WaitingElement> fromStart = ProcessRunMonitor.FindParkedMessageWaits([wait], nothingLogged).Parked;
		IReadOnlyList<WaitingElement> blind = ProcessRunMonitor.FindParkedMessageWaits([afterTask], nothingLogged).Parked;
		IReadOnlyList<WaitingElement> notYet = ProcessRunMonitor.FindParkedMessageWaits([wait], splitStillRunning).Parked;

		// Assert
		throughStart.Should().ContainSingle(because: "a parallel split activates every branch, so the completed start proves the wait was reached");
		fromStart.Should().ContainSingle(
			because: "a way in from the start event with no row before the wait counts the run itself as one arrival");
		blind.Should().BeEmpty(because: "a way in from an element that left no row shows nothing about the wait");
		notYet.Should().BeEmpty(because: "the split is logged but has not completed, and the start behind it is not counted then");
	}

	[Test]
	[Description("Every way out of a wait is taken together, so departures are the largest count of any way out, not their sum; a way out through a message throw, which the platform never logs, is read at the element after it.")]
	public void FindParkedMessageWaits_Should_Take_The_Largest_Way_Out_And_Read_Past_A_Throw() {
		// Arrange
		MessageWait twoWaysOut = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			Outgoing = [[FollowUpUId], [OtherFollowUpUId]]
		};
		MessageWait throughThrow = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			Outgoing = [[ThrowUId, FollowUpUId]]
		};
		List<(Guid, int?)> twoArrivalsOneRelease = [(SplitUId, 2), (SplitUId, 2), (FollowUpUId, 2), (OtherFollowUpUId, 2)];
		List<(Guid, int?)> releasedPastTheThrow = [(SplitUId, 2), (FollowUpUId, 2)];

		// Act
		IReadOnlyList<WaitingElement> twoWays = ProcessRunMonitor.FindParkedMessageWaits([twoWaysOut], twoArrivalsOneRelease).Parked;
		IReadOnlyList<WaitingElement> pastTheThrow =
			ProcessRunMonitor.FindParkedMessageWaits([throughThrow], releasedPastTheThrow).Parked;

		// Assert
		twoWays.Should().ContainSingle(
			because: "one release starts both ways out, so two rows after the wait are one departure for two arrivals");
		pastTheThrow.Should().BeEmpty(because: "the element after the unlogged throw shows the run went past the wait");
	}

	[Test]
	[Description("Arrivals are summed across every way into a wait: two branches that each completed once and one release leave the wait parked.")]
	public void FindParkedMessageWaits_Should_Sum_Arrivals_Across_Every_Way_In() {
		// Arrange
		MessageWait wait = new(WaitUId, "Wait for approval", [[SplitUId], [StartUId]]);
		List<(Guid, int?)> logged = [(SplitUId, 2), (StartUId, 2), (WaitUId, 2)];

		// Act
		IReadOnlyList<WaitingElement> parked = ProcessRunMonitor.FindParkedMessageWaits([wait], logged).Parked;

		// Assert
		parked.Should().ContainSingle(because: "two arrivals and one release leave one arrival still waiting");
	}

	[Test]
	[Description("A read that fills its row cap may have lost rows, so no count is made from it: the read fails with the reason, which run-process reports as a note instead of an empty answer.")]
	public void ReadMessageWaits_Should_Fail_With_A_Reason_When_The_Row_Cap_Is_Reached() {
		// Arrange
		string row = $"{{\"SchemaElementUId\":\"{SplitUId}\",\"StatusValue\":2}}";
		(ProcessRunMonitor monitor, _) = Create(_ => "[" + string.Join(",", Enumerable.Repeat(row, 500)) + "]");

		// Act
		Action read = () => monitor.ReadMessageWaits(ProcessId, [WaitAfterSplit()], 10_000);

		// Assert
		read.Should().Throw<InvalidOperationException>(because: "a count from a truncated read would be a guess")
			.WithMessage("*500 or more log rows*", because: "the caller is told why no wait is named");
	}

	[Test]
	[Description("A wait whose only way out leads to an element another flow also reaches: that element's rows are departures at most. Fewer rows than arrivals still name the wait; as many leave it unconfirmed, since they may come from the other flow. An unshared way out with fewer rows than arrivals names the wait whatever the shared one shows, as every way out is taken together.")]
	public void FindParkedMessageWaits_Should_Bound_Departures_By_A_Shared_Way_Out() {
		// Arrange
		MessageWait sharedOnly = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			SharedOutgoing = [[OtherFollowUpUId]]
		};
		MessageWait both = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			Outgoing = [[FollowUpUId]], SharedOutgoing = [[OtherFollowUpUId]]
		};
		List<(Guid, int?)> sharedHasARow = [(SplitUId, 2), (OtherFollowUpUId, 1)];
		List<(Guid, int?)> sharedHasNoRow = [(SplitUId, 2)];

		// Act
		MessageWaitReading unsure = ProcessRunMonitor.FindParkedMessageWaits([sharedOnly], sharedHasARow);
		MessageWaitReading provenBySharedRows = ProcessRunMonitor.FindParkedMessageWaits([sharedOnly], sharedHasNoRow);
		MessageWaitReading provenByTheOtherWay = ProcessRunMonitor.FindParkedMessageWaits([both], sharedHasARow);

		// Assert
		unsure.Parked.Should().BeEmpty(because: "the shared element's row may be the departure or the other flow's");
		unsure.Unconfirmed.Should().Equal(["Wait for approval"],
			because: "the run reached the wait and may still be parked on it");
		provenBySharedRows.Parked.Should().ContainSingle(
			because: "with no row after the wait at all, the run cannot have gone past it");
		provenBySharedRows.Unconfirmed.Should().BeEmpty(because: "the wait is proven, not possible");
		provenByTheOtherWay.Parked.Should().ContainSingle(
			because: "the unshared way out has no row, and a departure would have left one there");
	}

	[Test]
	[Description("A wait whose way out is a parallel join: a join row is a departure. With no join row the wait is named only when every other branch into the join has already arrived; while another branch has not, the join may be waiting on it, so the wait is returned as unconfirmed.")]
	public void FindParkedMessageWaits_Should_Name_A_Wait_Before_A_Join_Only_When_The_Other_Branches_Arrived() {
		// Arrange
		MessageWait wait = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			JoinOutgoing = [new JoinWayOut([FollowUpUId], [[TaskUId]], null)]
		};
		List<(Guid, int?)> otherBranchArrived = [(SplitUId, 2), (TaskUId, 2)];
		List<(Guid, int?)> otherBranchStillRunning = [(SplitUId, 2), (TaskUId, 1)];
		List<(Guid, int?)> joinPassed = [(SplitUId, 2), (TaskUId, 2), (FollowUpUId, 2)];

		// Act
		MessageWaitReading atTheJoin = ProcessRunMonitor.FindParkedMessageWaits([wait], otherBranchArrived);
		MessageWaitReading joinMayWait = ProcessRunMonitor.FindParkedMessageWaits([wait], otherBranchStillRunning);
		MessageWaitReading released = ProcessRunMonitor.FindParkedMessageWaits([wait], joinPassed);

		// Assert
		atTheJoin.Parked.Should().ContainSingle(
			because: "the other branch reached the join, so the join's missing row waits on the wait's branch alone");
		atTheJoin.Unconfirmed.Should().BeEmpty(because: "the wait is proven, not possible");
		joinMayWait.Parked.Should().BeEmpty(
			because: "the join may be waiting on the running task, and the wait's message may already have come");
		joinMayWait.Unconfirmed.Should().Equal(["Wait for approval"],
			because: "the run reached the wait and may still be parked on it");
		released.Parked.Should().BeEmpty(because: "the join's row needs the wait's branch, so the run went past the wait");
		released.Unconfirmed.Should().BeEmpty(because: "a departure is proven");
	}

	[Test]
	[Description("A join's other way in that shows no arrival cannot prove the join waits on the wait's branch alone: one a choice takes (an empty chain) or one from another message wait (never logged) leaves the wait unconfirmed, while one that walks back to the run's start counts the one arrival every run makes and names it.")]
	[TestCase("choice", false, TestName = "FindParkedMessageWaits_Should_Leave_A_Wait_Unconfirmed_When_The_Joins_Other_Way_In_Is_A_Choice")]
	[TestCase("message-wait", false, TestName = "FindParkedMessageWaits_Should_Leave_A_Wait_Unconfirmed_When_The_Joins_Other_Way_In_Is_Another_Message_Wait")]
	[TestCase("run-start", true, TestName = "FindParkedMessageWaits_Should_Count_The_Run_Start_As_An_Arrival_On_The_Joins_Other_Way_In")]
	public void FindParkedMessageWaits_Should_Read_The_Joins_Other_Way_In_By_Its_Arrivals(string otherWayIn, bool named) {
		// Arrange
		(IReadOnlyList<Guid> chain, Guid? runStart) = otherWayIn switch {
			"choice" => ((IReadOnlyList<Guid>)[], (Guid?)null),
			"message-wait" => ([OtherWaitUId], null),
			_ => ([SplitUId, StartUId], StartUId)
		};
		MessageWait wait = new(WaitUId, "Wait for approval", [[TaskUId]]) {
			JoinOutgoing = [new JoinWayOut([FollowUpUId], [chain], runStart)]
		};
		List<(Guid, int?)> reachedTheWait = [(TaskUId, 2)];

		// Act
		MessageWaitReading reading = ProcessRunMonitor.FindParkedMessageWaits([wait], reachedTheWait);

		// Assert
		if (named) {
			reading.Parked.Should().ContainSingle(
				because: "every run passes its start once, so the other branch has arrived and the join waits on the wait");
			reading.Unconfirmed.Should().BeEmpty(because: "the wait is proven, not possible");
		} else {
			reading.Parked.Should().BeEmpty(
				because: "nothing shows the other branch reached the join, so its missing row may wait on that branch");
			reading.Unconfirmed.Should().Equal(["Wait for approval"],
				because: "the run reached the wait and may still be parked on it");
		}
	}

	[Test]
	[Description("A platform before 8.3.4 logs no gateway rows, so a join's missing row proves nothing there. While no gateway of the process has a row in this run, a wait whose way out is a join is returned as unconfirmed rather than named; once the split before it shows a row, gateways are known to log and the same wait is named.")]
	public void FindParkedMessageWaits_Should_Not_Trust_A_Missing_Gateway_Row_Until_A_Gateway_Shows_One() {
		// Arrange
		MessageWait wait = new(WaitUId, "Wait for approval", [[SplitUId, StartUId]]) {
			RunStart = StartUId,
			JoinOutgoing = [new JoinWayOut([FollowUpUId], [[TaskUId, SplitUId, StartUId]], StartUId)],
			Gateways = [SplitUId, FollowUpUId]
		};
		List<(Guid, int?)> noGatewayRows = [(TaskUId, 2)];
		List<(Guid, int?)> gatewaysLogged = [(SplitUId, 2), (TaskUId, 2)];

		// Act
		MessageWaitReading oldPlatform = ProcessRunMonitor.FindParkedMessageWaits([wait], noGatewayRows);
		MessageWaitReading newPlatform = ProcessRunMonitor.FindParkedMessageWaits([wait], gatewaysLogged);

		// Assert
		oldPlatform.Parked.Should().BeEmpty(
			because: "the join's missing row may only mean the platform does not log gateways");
		oldPlatform.Unconfirmed.Should().Equal(["Wait for approval"],
			because: "the run reached the wait through its start and may still be parked on it");
		newPlatform.Parked.Should().ContainSingle(
			because: "the split's row shows gateways log, so the join's missing row waits on the wait's branch");
		newPlatform.Unconfirmed.Should().BeEmpty(because: "the wait is proven, not possible");
	}

	[Test]
	[Description("Where no gateway of the run has a row, a join or exclusive merge on a wait's way in is read through its own ways in: a merge is passed by an arrival on any of them, a join only once every one has arrived. A wait nothing shows the run reached is not reported at all.")]
	[TestCase(false, "task", true, TestName = "FindParkedMessageWaits_Should_Count_An_Arrival_Through_An_Unlogged_Merge")]
	[TestCase(true, "task", false, TestName = "FindParkedMessageWaits_Should_Not_Pass_An_Unlogged_Join_Before_Every_Branch_Arrived")]
	[TestCase(true, "both", true, TestName = "FindParkedMessageWaits_Should_Pass_An_Unlogged_Join_Once_Every_Branch_Arrived")]
	[TestCase(false, "none", false, TestName = "FindParkedMessageWaits_Should_Not_Report_A_Wait_After_A_Gateway_The_Run_Never_Reached")]
	public void FindParkedMessageWaits_Should_Read_An_Unlogged_Gateway_Through_Its_Ways_In(bool isJoin, string arrived,
		bool named) {
		// Arrange
		MessageWait wait = new(WaitUId, "Wait for approval", [[SplitUId]]) {
			Outgoing = [[FollowUpUId]], Gateways = [SplitUId],
			IncomingGateways = [new GatewayWaysIn(SplitUId, isJoin, [[TaskUId], [OtherFollowUpUId]], null)]
		};
		List<(Guid, int?)> logged = arrived switch {
			"task" => [(TaskUId, 2)],
			"both" => [(TaskUId, 2), (OtherFollowUpUId, 2)],
			_ => []
		};

		// Act
		MessageWaitReading reading = ProcessRunMonitor.FindParkedMessageWaits([wait], logged);

		// Assert
		reading.Unconfirmed.Should().BeEmpty(
			because: "the gateway's ways in decide the arrival, so nothing is left as merely possible");
		if (named) {
			reading.Parked.Should().ContainSingle(
				because: "the gateway's ways in show the run passed it, and nothing after the wait ran");
		} else {
			reading.Parked.Should().BeEmpty(because: "nothing shows the run passed the gateway to reach the wait");
		}
	}

	[Test]
	[Description("A wait whose only way out is a gateway the run has not reached yet - an exclusive decision after the wait - is named once any other gateway of the process has a row in this run, as that row shows gateways are logged; with no gateway row anywhere in the run it is returned as unconfirmed.")]
	public void FindParkedMessageWaits_Should_Trust_A_Deciding_Gateway_Once_Another_Gateway_Of_The_Run_Has_A_Row() {
		// Arrange
		MessageWait wait = new(WaitUId, "Wait for approval", [[TaskUId]]) {
			Outgoing = [[FollowUpUId]], Gateways = [FollowUpUId, SplitUId]
		};
		List<(Guid, int?)> otherGatewayLogged = [(SplitUId, 2), (TaskUId, 2)];
		List<(Guid, int?)> noGatewayRow = [(TaskUId, 2)];

		// Act
		MessageWaitReading logged = ProcessRunMonitor.FindParkedMessageWaits([wait], otherGatewayLogged);
		MessageWaitReading unknown = ProcessRunMonitor.FindParkedMessageWaits([wait], noGatewayRow);

		// Assert
		logged.Parked.Should().ContainSingle(
			because: "the split's row shows gateways are logged, so the decision's missing row means the run is at the wait");
		logged.Unconfirmed.Should().BeEmpty(because: "the wait is proven, not possible");
		unknown.Parked.Should().BeEmpty(because: "the decision's missing row may only mean gateways are not logged");
		unknown.Unconfirmed.Should().Equal(["Wait for approval"],
			because: "the run reached the wait and may still be parked on it");
	}

	[Test]
	[Description("A multi-instance element writes one iterator row per pass and one row per iteration. Of an element with an iterator row only the iterator rows are kept, so a pass over three items counts once; an element without one keeps all its rows.")]
	public void OnePassPerIterator_Should_Count_A_Multi_Instance_Pass_Once() {
		// Arrange
		const string iterator = "Terrasoft.Core.Process.FlowIteratorGateway";
		const string task = "Terrasoft.Core.Process.ProcessSchemaUserTask";
		List<(Guid, int?, string)> rows = [
			(TaskUId, 2, iterator), (TaskUId, 2, task), (TaskUId, 2, task), (TaskUId, 2, task),
			(SplitUId, 2, task), (SplitUId, 2, null)
		];

		// Act
		IReadOnlyList<(Guid ElementUId, int? Status)> kept = ProcessRunMonitor.OnePassPerIterator(rows);

		// Assert
		kept.Count(row => row.ElementUId == TaskUId).Should().Be(1,
			because: "the three iteration rows belong to the one pass the iterator row stands for");
		kept.Count(row => row.ElementUId == SplitUId).Should().Be(2,
			because: "an element with no iterator row keeps every row");
	}
}
