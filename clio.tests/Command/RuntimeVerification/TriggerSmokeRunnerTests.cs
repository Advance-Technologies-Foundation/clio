using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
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
public sealed class TriggerSmokeRunnerTests {

	private const string Me = "410006e1-ca4e-4502-a9ec-e54d922d2c00";
	private const string TriggerId = "5b1c2f8e-0f8e-4d55-9a38-3bb4f6f0e001";
	private const string RunId = "e29511a0-b05e-4b8f-8155-a8a25b76754e";
	private const string ActivityId = "489ae227-5516-487b-aa09-77de84b6feb4";
	private const string CreateUrl = "http://sandbox/0/odata/UsrRequest";
	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";
	private const string ElementId = "0c1a2b3c-4d5e-4f60-8a9b-0c1d2e3f4a5b";
	private const string SubRunId = "7f0d6a52-3c1e-4b7a-9d25-6e8f1a2b3c4d";
	private const string TriggerCreatedOn = "2026-12-29T10:00:01.000";
	private const string BeforeTheTrigger = "2026-12-29T10:00:00.999";

	private sealed record Harness(
		TriggerSmokeRunner Runner,
		IApplicationClient Client,
		IProcessRunMonitor Monitor,
		ICreatedRecordWatcher Watcher,
		ICreatedRecordCleaner Cleaner);

	private static Harness Create(string createResponse, IReadOnlyList<CreatedRecord> runs,
		IReadOnlyList<CreatedRecord> records, params ProcessRunState[] states) =>
		Create(createResponse, runs, records, TriggerId, null, states);

	// activityPointsAt: the value of the activity's UsrRequest lookup; the activity is held by RunId's element.
	private static Harness Create(string createResponse, IReadOnlyList<CreatedRecord> runs,
		IReadOnlyList<CreatedRecord> records, string activityPointsAt, params ProcessRunState[] states) =>
		Create(createResponse, runs, records, activityPointsAt, null, states);

	private static Harness Create(string createResponse, IReadOnlyList<CreatedRecord> runs,
		IReadOnlyList<CreatedRecord> records, string activityPointsAt, string processLogError,
		params ProcessRunState[] states) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(createResponse);
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				JObject query = JObject.Parse(call.ArgAt<string>(1));
				string rows = query.Value<string>("rootSchemaName") switch {
					"Activity" => $"[{{\"Id\":\"{ActivityId}\",\"ProcessElementId\":\"{ElementId}\","
						+ $"\"UsrRequest\":{{\"value\":\"{activityPointsAt}\",\"displayValue\":\"x\"}}}}]",
					"UsrRequest" => $"[{{\"Id\":\"{TriggerId}\",\"CreatedOn\":\"{TriggerCreatedOn}\"}}]",
					_ => "[]"
				};
				return "{\"success\":true,\"rows\":" + rows + "}";
			});
		SetProcessLog(client, RunId, new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling"));
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(Arg.Any<string>()).Returns(call => "http://sandbox/0/" + call.Arg<string>());
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		IRuntimeEntitySchemaReader schemas = Substitute.For<IRuntimeEntitySchemaReader>();
		schemas.GetByName("Activity", Arg.Any<int>()).Returns(new RuntimeEntitySchemaResult(Guid.NewGuid(), "Activity",
			Guid.NewGuid(), "Title", null, [
				new RuntimeEntitySchemaColumnResult(Guid.NewGuid(), "UsrRequest", null, null, 10, false, false, "UsrRequest"),
				new RuntimeEntitySchemaColumnResult(Guid.NewGuid(), "ProcessElementId", null, null, 0, false, false, null)
			]));
		schemas.GetByName("UsrRequest", Arg.Any<int>()).Returns(new RuntimeEntitySchemaResult(Guid.NewGuid(), "UsrRequest",
			Guid.NewGuid(), "UsrName", null, []));
		WatchBaseline recordBaseline = new() {
			Entities = [new EntityWatch { Entity = "UsrRequest" }, new EntityWatch { Entity = "Activity", References = ["UsrRequest"] }],
			CurrentUserContactId = Me
		};
		WatchBaseline processBaseline = new() {
			Entities = [new EntityWatch { Entity = "SysProcessLog", Error = processLogError }], CurrentUserContactId = Me
		};
		ICreatedRecordWatcher watcher = Substitute.For<ICreatedRecordWatcher>();
		watcher.Capture(Arg.Is<IReadOnlyList<string>>(list => list.Contains("SysProcessLog")), Arg.Any<int>(),
			Arg.Any<DateTimeOffset?>()).Returns(processBaseline);
		watcher.Capture(Arg.Is<IReadOnlyList<string>>(list => !list.Contains("SysProcessLog")), Arg.Any<int>(),
			Arg.Any<DateTimeOffset?>()).Returns(recordBaseline);
		WatchOutcome runOutcome = new();
		runOutcome.Created.AddRange(runs);
		watcher.Collect(processBaseline, Arg.Any<int>(), Arg.Any<DateTimeOffset?>()).Returns(runOutcome);
		WatchOutcome recordOutcome = new();
		recordOutcome.Created.AddRange(records);
		watcher.Collect(recordBaseline, Arg.Any<int>(), Arg.Any<DateTimeOffset?>()).Returns(recordOutcome);
		IProcessRunMonitor monitor = Substitute.For<IProcessRunMonitor>();
		if (states.Length > 0) {
			monitor.Read(Arg.Any<Guid>(), Arg.Any<int>()).Returns(states[0], states.Skip(1).ToArray());
		}
		monitor.Cancel(Arg.Any<Guid>(), Arg.Any<int>()).Returns((string)null);
		ICreatedRecordCleaner cleaner = Substitute.For<ICreatedRecordCleaner>();
		cleaner.Delete(Arg.Any<IReadOnlyList<CreatedRecord>>(),
			Arg.Any<IReadOnlyDictionary<string, IReadOnlyCollection<string>>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset?>())
			.Returns(call => new CleanupReport { Deleted = [.. call.Arg<IReadOnlyList<CreatedRecord>>()] });
		DateTimeOffset now = DateTimeOffset.UtcNow;
		TriggerSmokeRunner runner = new(client, urls,
			new RunVerificationServices(monitor, watcher, cleaner, new RunRecordProvenance(client, urls, schemas))) {
			Clock = () => now,
			Sleep = ms => now = now.AddMilliseconds(ms)
		};
		return new Harness(runner, client, monitor, watcher, cleaner);
	}

	// holder: the run the activity's element belongs to.
	private static void SetProcessLog(IApplicationClient client, string holder, params ProcessLogTable.Run[] rows) =>
		SetProcessLog(client, new ProcessLogTable(rows) { Elements = new Dictionary<string, string> { [ElementId] = holder } });

	// A run of the named process that started before the trigger record, and the sub-process it calls.
	private static void SetOlderRunWithSubProcess(IApplicationClient client) => SetProcessLog(client, RunId,
		new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling", Started: BeforeTheTrigger),
		new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify"));

	private static void SetProcessLog(IApplicationClient client, ProcessLogTable table) => SetProcessLog(client, () => table);

	private static void SetProcessLog(IApplicationClient client, Func<ProcessLogTable> table) {
		client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"SysProcessLog\"")
				|| body.Contains("\"SysProcessElementData\"")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => table().Answer(JObject.Parse(call.ArgAt<string>(1))));
	}

	private static TriggerSmokeRequest Request(bool cleanup = true, string process = null, int timeout = 5) =>
		new("UsrRequest", new Dictionary<string, JsonElement> { ["UsrName"] = JsonSerializer.SerializeToElement("Smoke") },
			["Activity"], timeout, cleanup, process);

	private static CreatedRecord Run() => new("SysProcessLog", RunId, "Request handling") { CreatedById = Me };

	private static CreatedRecord SubRun() => new("SysProcessLog", SubRunId, "Notify the owner") { CreatedById = Me };

	private static CreatedRecord Trigger() => new("UsrRequest", TriggerId, "Smoke") { CreatedById = Me };

	private static CreatedRecord Activity() => new("Activity", ActivityId, "Notify") { CreatedById = Me };

	[Test]
	[Description("The trigger is created, the run it started is reported with its state, the activity it created is listed without the trigger, and cleanup cancels the parked run before deleting the activity and the trigger.")]
	public void Run_Should_Report_The_Started_Run_And_Clean_Up() {
		// Arrange
		ProcessRunState parked = new(true, 1, null, [new WaitingElement("Notify", "ProcessSchemaUserTask")]);
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger(), Activity()],
			// Seven reads during the 6 s minimum wait, one after the cancel, then the cancelled state.
			parked, parked, parked, parked, parked, parked, parked, parked, new ProcessRunState(true, 4, null, []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		result.Success.Should().BeTrue(because: "a parked run is not a failure");
		result.Processes.Single().Status.Should().Be("cancelled",
			because: "after cleanup cancelled the run, processes must not still say running");
		result.Trigger.Id.Should().Be(TriggerId, because: "the triggering record is reported");
		result.Processes.Should().ContainSingle(because: "one run started");
		result.Created.Select(record => record.Id).Should().Equal([ActivityId],
			because: "created lists what the run made, not the trigger");
		result.Cancelled.Should().Equal([RunId], because: "the caller's parked run is cancelled before deleting");
		result.Processes.Single().StateBeforeCancel.Should().BeEquivalentTo(new SmokeRunState("running", parked.WaitingOn),
			because: "QA D4: the answer keeps what the run was parked on before cleanup cancelled it");
		Received.InOrder(() => {
			harness.Monitor.Cancel(Guid.Parse(RunId), Arg.Any<int>());
			harness.Cleaner.Delete(Arg.Is<IReadOnlyList<CreatedRecord>>(records =>
					records.Select(record => record.Id).OrderBy(id => id).SequenceEqual(new[] { ActivityId, TriggerId }.OrderBy(id => id))),
				Arg.Any<IReadOnlyDictionary<string, IReadOnlyCollection<string>>>(), Arg.Any<int>(), Arg.Any<DateTimeOffset?>());
		});
	}

	[Test]
	[Description("A started run that ended in error fails the check and names the logged error.")]
	public void Run_Should_Fail_When_A_Started_Run_Failed() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()],
			new ProcessRunState(true, 3, "System.Exception: boom", []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false));

		// Assert
		result.Success.Should().BeFalse(because: "a run the trigger started failed");
		result.Processes.Single().Error.Should().Contain("System.Exception: boom", because: "the logged error is reported");
		harness.Cleaner.DidNotReceiveWithAnyArgs().Delete(default, default, default, default);
	}

	[Test]
	[Description("When no run starts, the check fails and says so with the likely causes: a smoke check whose process never ran has not passed.")]
	public void Run_Should_Warn_When_No_Process_Started() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [], [Trigger()]);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		result.Processes.Should().BeEmpty(because: "nothing started");
		result.Success.Should().BeFalse(because: "the process under test never ran");
		result.Error.Should().Contain("No run of this call started", because: "an empty result must be explained");
		result.Cleanup.Deleted.Select(record => record.Id).Should().Equal([TriggerId],
			because: "the trigger is cleaned up even when nothing started");
	}

	[Test]
	[Description("A refused create stops the check before any wait, with the server's reasons.")]
	public void Run_Should_Stop_When_The_Trigger_Is_Refused() {
		// Arrange
		Harness harness = Create(
			"{\"error\":{\"code\":\"\",\"message\":\"An error has occurred.\",\"innererror\":{\"message\":\"Column UsrName is required\"}}}",
			[], []);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		result.Success.Should().BeFalse(because: "there is no trigger to check");
		result.Error.Should().Contain("Column UsrName is required", because: "the server's own reason is surfaced");
		harness.Monitor.DidNotReceiveWithAnyArgs().Read(default, default);
	}

	[Test]
	[Description("A running run another user started in the same window is never cancelled, and another user's record is never deleted.")]
	public void Run_Should_Not_Touch_Another_Users_Run_Or_Record() {
		// Arrange
		CreatedRecord foreignRun = new("SysProcessLog", RunId, "Scheduled job") { CreatedById = "c4ed336c-3e9b-40fe-8b82-5632650c7b8d" };
		CreatedRecord foreignActivity = new("Activity", ActivityId, "Other") { CreatedById = "c4ed336c-3e9b-40fe-8b82-5632650c7b8d" };
		ProcessRunState parked = new(true, 1, null, [new WaitingElement("Wait", "ProcessSchemaUserTask")]);
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [foreignRun], [Trigger(), foreignActivity], parked);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		harness.Monitor.DidNotReceiveWithAnyArgs().Cancel(default, default);
		result.Cleanup.Skipped.Select(record => record.Id).Should().Equal([ActivityId],
			because: "another user's record is reported, never deleted");
	}

	[Test]
	[Description("A record the same login created in the window with no lookup to the trigger is not tied to this call: it is skipped, never deleted, and the parked run that holds it is not cancelled.")]
	public void Run_Should_Not_Touch_A_Same_Login_Record_Not_Tied_To_The_Trigger() {
		// Arrange
		ProcessRunState parked = new(true, 1, null, [new WaitingElement("Notify", "ProcessSchemaUserTask")]);
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger(), Activity()],
			"9d3c55a1-2b6e-4a43-9f43-6f3f1a2b7c11", parked);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		harness.Monitor.DidNotReceiveWithAnyArgs().Cancel(default, default);
		result.Cleanup.Skipped.Select(record => record.Id).Should().Equal([ActivityId],
			because: "nothing ties the activity to the trigger, so it may be another session's record");
		result.Cleanup.Deleted.Select(record => record.Id).Should().Equal([TriggerId],
			because: "only the record this call created is deleted");
	}

	[Test]
	[Description("When the trigger create was not confirmed, cleanup cancels and deletes nothing: no record in the window can be shown to come from this call.")]
	public void Run_Should_Not_Clean_Up_When_The_Trigger_Was_Not_Confirmed() {
		// Arrange
		Harness harness = Create("{}", [Run()], [Trigger(), Activity()]);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		harness.Cleaner.DidNotReceiveWithAnyArgs().Delete(default, default, default, default);
		harness.Monitor.DidNotReceiveWithAnyArgs().Cancel(default, default);
		result.Cleanup.Skipped.Should().HaveCount(2, because: "everything that appeared is reported, nothing is deleted");
	}

	[Test]
	[Description("With `process`, a completed run of another process in the window is listed under unrelated and never makes the check pass (review: an unrelated scheduled run answered success).")]
	public void Run_Should_Not_Pass_On_An_Unrelated_Run() {
		// Arrange
		CreatedRecord scheduled = new("SysProcessLog", RunId, "Scheduled cleanup") { CreatedById = Me };
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [scheduled], [Trigger()], new ProcessRunState(true, 2, null, []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrOtherProcess"));

		// Assert
		result.Success.Should().BeFalse(because: "the process under test never ran");
		result.Processes.Should().BeEmpty(because: "only runs of the named process count");
		result.Unrelated.Should().ContainSingle(because: "the scheduled run is reported apart")
			.Which.Reason.Should().Contain("UsrOtherProcess", because: "the reason says why it does not count");
		harness.Monitor.DidNotReceiveWithAnyArgs().Read(default, default);
	}

	[Test]
	[Description("`process` matches a run by its process code (SysSchema.Name) as well as by its caption.")]
	public void Run_Should_Attribute_A_Run_By_Its_Process_Code() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 2, null, []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeTrue(because: "the run of the named process completed");
		result.Processes.Should().ContainSingle(because: "the run's code matches");
	}

	[Test]
	[Description("`process` names a version family by its root's code: a run of the active newer version "
		+ "(SysSchema.Name = root + package + number) is attributed through SysSchema.Parent.Name (APD-21214).")]
	public void Run_Should_Attribute_A_Run_Of_A_Newer_Version_By_The_Family_Root_Code() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetProcessLog(harness.Client, RunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandlingCustom1", "UsrRequestHandling"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeTrue(because: "the run of the family's active version completed");
		result.Processes.Should().ContainSingle(because: "the family root's code matches the run's version")
			.Which.Code.Should().Be("UsrRequestHandlingCustom1", because: "the versions share the caption, so only the "
				+ "code says which one ran (APD-21431)");
		result.Unrelated.Should().BeEmpty(because: "the run of the newer version is not unrelated");
	}

	[Test]
	[Description("A sub-process of a newer version's run is attributed by the family root's code: its own code and "
		+ "family differ from `process`, and only the run its Root names belongs to the family. That run "
		+ "started after the trigger record was created, although the list of new runs does not have it.")]
	public void Run_Should_Attribute_A_Sub_Process_Of_A_Newer_Versions_Run_By_The_Family_Root_Code() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [SubRun()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetProcessLog(harness.Client, RunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandlingCustom1", "UsrRequestHandling",
				Started: TriggerCreatedOn),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeTrue(because: "the sub-process belongs to a run of the family's active version");
		result.Processes.Should().ContainSingle(because: "the root run's family code matches `process`");
		result.Unrelated.Should().BeEmpty(because: "a sub-process of the family's run is not unrelated");
	}

	[Test]
	[Description("A sub-process that an older run of the named process starts while the check waits does not count: its root "
		+ "started before the trigger record was created, so the trigger did not start it.")]
	[TestCase("UsrRequestHandling")]
	[TestCase("Request handling")]
	public void Run_Should_Not_Count_A_Sub_Process_Of_A_Run_Started_Before_The_Trigger(string process) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [SubRun()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetOlderRunWithSubProcess(harness.Client);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: process));

		// Assert
		result.Success.Should().BeFalse(because: "the trigger started nothing");
		result.Processes.Should().BeEmpty(because: "the older run's sub-process is not a run of this call");
		UnrelatedRun unrelated = result.Unrelated.Should().ContainSingle(because: "the run is still reported").Subject;
		unrelated.ProcessId.Should().Be(SubRunId, because: "the sub-process is the run of the window");
		unrelated.Reason.Should().Contain(RunId, because: "the reason names the run that started it")
			.And.Contain("before the trigger record was created", because: "the reason says why it does not count");
	}

	[Test]
	[Description("The row of a root run can appear in the log after the row of its sub-process. The sub-process is read again "
		+ "until it does, and then the root's start decides: a failed sub-process of a run the trigger started fails the "
		+ "check, one of an older run does not count.")]
	[TestCase(ProcessLogTable.DefaultStart, true)]
	[TestCase(BeforeTheTrigger, false)]
	public void Run_Should_Decide_By_The_Root_Start_When_The_Root_Row_Appears_Later(string rootStart, bool counts) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [SubRun()], [Trigger()],
			new ProcessRunState(true, 3, "System.Exception: boom", []));
		ProcessLogTable.Run root = new(RunId, RunId, "Request handling", "UsrRequestHandling", Started: rootStart);
		ProcessLogTable.Run subProcess = new(SubRunId, RunId, "Notify the owner", "UsrNotify", Status: 3);
		int polls = 0;
		harness.Watcher.When(watcher => watcher.Collect(Arg.Is<WatchBaseline>(baseline =>
				baseline.Entities[0].Entity == "SysProcessLog"), Arg.Any<int>(), Arg.Any<DateTimeOffset?>()))
			.Do(_ => polls++);
		SetProcessLog(harness.Client, () => polls < 3 ? new ProcessLogTable(subProcess) : new ProcessLogTable(root, subProcess));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeFalse(because: "either the sub-process failed, or the trigger started nothing");
		result.Processes.Select(run => run.ProcessId).Should().Equal(counts ? [SubRunId] : [],
			because: "only the root's start decides whether the sub-process counts");
		result.Unrelated.Select(run => run.ProcessId).Should().Equal(counts ? [] : [SubRunId],
			because: "a sub-process that does not count is reported apart");
	}

	[Test]
	[Description("The row of a root run can appear between the read of its sub-process and the read of the root itself. The "
		+ "sub-process then has no caption of its root, and the root's own row still ties it to `process`.")]
	[TestCase("UsrRequestHandling")]
	[TestCase("Request handling")]
	public void Run_Should_Count_A_Sub_Process_When_The_Root_Row_Appears_Between_Two_Reads(string process) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [SubRun()], [Trigger()],
			new ProcessRunState(true, 3, "System.Exception: boom", []));
		ProcessLogTable.Run root = new(RunId, RunId, "Request handling", "UsrRequestHandling");
		ProcessLogTable.Run subProcess = new(SubRunId, RunId, "Notify the owner", "UsrNotify", Status: 3);
		int reads = 0;
		SetProcessLog(harness.Client,
			() => ++reads == 1 ? new ProcessLogTable(subProcess) : new ProcessLogTable(root, subProcess));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: process));

		// Assert
		result.Success.Should().BeFalse(because: "a sub-process of the triggered run failed");
		result.Processes.Select(run => run.ProcessId).Should().Equal([SubRunId],
			because: "the sub-process belongs to a run of the named process");
	}

	[Test]
	[Description("A run of the named process that started before the trigger record was created, but after the baseline was "
		+ "read, does not count either, and neither does its sub-process.")]
	public void Run_Should_Not_Count_A_New_Run_Started_Before_The_Trigger() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run(), SubRun()], [Trigger()],
			new ProcessRunState(true, 2, null, []));
		SetOlderRunWithSubProcess(harness.Client);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeFalse(because: "the trigger cannot have started a run older than itself");
		result.Unrelated.Select(run => run.ProcessId).Should().Equal([RunId, SubRunId],
			because: "the run and its sub-process are reported apart");
		result.Unrelated.Should().OnlyContain(run => run.Reason.Contains("before the trigger record was created"),
			because: "both have the same reason");
	}

	[Test]
	[Description("When `values` sets CreatedOn, the record does not tell when it was created. A sub-process then counts only "
		+ "with a root that is itself a new run, and a warning says that the start times were not compared.")]
	[TestCase(true)]
	[TestCase(false)]
	public void Run_Should_Say_That_Start_Times_Were_Not_Compared_When_The_Caller_Sets_CreatedOn(bool rootInWindow) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", rootInWindow ? [Run(), SubRun()] : [SubRun()], [Trigger()],
			new ProcessRunState(true, 2, null, []));
		SetOlderRunWithSubProcess(harness.Client);
		TriggerSmokeRequest request = Request(cleanup: false, process: "UsrRequestHandling") with {
			Values = new Dictionary<string, JsonElement> {
				["CreatedOn"] = JsonSerializer.SerializeToElement("2030-01-01T00:00:00Z")
			}
		};

		// Act
		TriggerSmokeResult result = harness.Runner.Run(request);

		// Assert
		result.Success.Should().Be(rootInWindow, because: "only a new root run shows that the sub-process is of this call");
		result.Processes.Should().HaveCount(rootInWindow ? 2 : 0, because: "the runs count together or not at all");
		result.Unrelated.Should().HaveCount(rootInWindow ? 0 : 1, because: "a run that does not count is reported apart");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("`values` sets CreatedOn"),
			because: "a verdict without the comparison must say so");
	}

	[Test]
	[Description("A run whose own start is not in the log cannot be compared with the trigger. It counts, and a warning says "
		+ "that it was not checked.")]
	public void Run_Should_Say_That_A_Run_Without_A_Start_Was_Not_Checked() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetProcessLog(harness.Client, RunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling", Started: null));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeTrue(because: "the run is new and of the named process");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("the start of a run could not be read"),
			because: "a verdict without the comparison must say so");
	}

	[Test]
	[Description("A creation time that cannot be read is explained once, with the reason, and does not hide the runs of the call.")]
	public void Run_Should_Explain_Once_That_The_Trigger_Time_Could_Not_Be_Read() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 2, null, []));
		harness.Client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"UsrRequest\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("denied"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeTrue(because: "the run is new and of the named process");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("denied"),
			because: "the failure is explained once, not on every poll");
		harness.Client.Received(1).ExecutePostRequest(SelectUrl,
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"UsrRequest\"")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A failed sub-process of the named process fails the check, whether `process` is the root's code or its "
		+ "caption: SysProcessLog names the root run in the Root lookup, and reading it as RootId left the sub-process in "
		+ "unrelated with no warning (APD-21431).")]
	[TestCase("UsrRequestHandling")]
	[TestCase("Request handling")]
	public void Run_Should_Fail_When_A_Sub_Process_Of_The_Named_Process_Failed(string process) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run(), SubRun()], [Trigger()]);
		harness.Monitor.Read(Guid.Parse(RunId), Arg.Any<int>()).Returns(new ProcessRunState(true, 2, null, []));
		harness.Monitor.Read(Guid.Parse(SubRunId), Arg.Any<int>())
			.Returns(new ProcessRunState(true, 3, "System.Exception: boom", []));
		SetProcessLog(harness.Client, RunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling"),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify", Status: 3));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: process));

		// Assert
		result.Success.Should().BeFalse(because: "a sub-process of the process under test ended in error");
		result.Processes.Select(run => run.ProcessId).Should().Equal([RunId, SubRunId],
			because: "the root run and its sub-process both belong to the process under test");
		result.Processes[1].Error.Should().Contain("System.Exception: boom", because: "the sub-process's error is reported");
		result.Unrelated.Should().BeEmpty(because: "the sub-process is not an unrelated run");
	}

	[Test]
	[Description("A record held by a parked sub-process is released by cancelling the ROOT run: the platform answers a "
		+ "cancel of a sub-process's own run and does nothing (APD-21431). Both runs are reported as cancelled with the "
		+ "state they had, and a sub-process that had already completed keeps its status.")]
	public void Run_Should_Cancel_The_Root_Run_When_A_Sub_Process_Holds_A_Record() {
		// Arrange
		const string doneRunId = "3b9e1f70-52c4-4a8d-b6e3-0d1c2b3a4f55";
		CreatedRecord doneRun = new("SysProcessLog", doneRunId, "Check the request") { CreatedById = Me };
		WaitingElement task = new("Notify", "ProcessSchemaUserTask");
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run(), SubRun(), doneRun], [Trigger(), Activity()]);
		SetProcessLog(harness.Client, SubRunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling", Status: 1),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify", Status: 1),
			new ProcessLogTable.Run(doneRunId, RunId, "Check the request", "UsrCheck"));
		bool rootCancelled = false;
		harness.Monitor.When(monitor => monitor.Cancel(Guid.Parse(RunId), Arg.Any<int>())).Do(_ => rootCancelled = true);
		harness.Monitor.Read(Guid.Parse(RunId), Arg.Any<int>()).Returns(_ => rootCancelled
			? new ProcessRunState(true, 4, null, [])
			: new ProcessRunState(true, 1, null, [new WaitingElement("Call notify", "ProcessSchemaSubProcess")]));
		harness.Monitor.Read(Guid.Parse(SubRunId), Arg.Any<int>()).Returns(new ProcessRunState(true, 1, null, [task]));
		harness.Monitor.Read(Guid.Parse(doneRunId), Arg.Any<int>()).Returns(new ProcessRunState(true, 2, null, []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(process: "UsrRequestHandling"));

		// Assert
		harness.Monitor.DidNotReceive().Cancel(Guid.Parse(SubRunId), Arg.Any<int>());
		result.Cancelled.Should().Equal([RunId], because: "only the root run can be cancelled");
		result.Processes.Select(run => run.Status).Should().Equal(["cancelled", "cancelled", "completed"],
			because: "cancelling the root stops its running sub-process and changes nothing about a finished one");
		result.Processes[1].StateBeforeCancel.Should().BeEquivalentTo(new SmokeRunState("running", [task]),
			because: "the answer keeps what the sub-process was parked on");
		result.Warnings.Should().NotContain(warning => warning.Contains("left running"),
			because: "the sub-process stops with its root");
		result.Cleanup.Deleted.Select(record => record.Id).Should().BeEquivalentTo([ActivityId, TriggerId],
			because: "nothing holds the records once the root run is cancelled");
	}

	[Test]
	[Description("A sub-process whose root is not a run of this call - `process` names the sub-process itself, or the root "
		+ "started before the call - is not stopped by cancelling that root: cleanup says which run holds the records "
		+ "instead of only failing to delete them (APD-21431).")]
	[TestCase("UsrNotify", true)]
	[TestCase(null, false)]
	public void Run_Should_Name_The_Root_Run_That_Holds_A_Record_When_It_Is_Not_Of_This_Call(string process, bool rootInWindow) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", rootInWindow ? [Run(), SubRun()] : [SubRun()],
			[Trigger(), Activity()],
			new ProcessRunState(true, 1, null, [new WaitingElement("Notify", "ProcessSchemaUserTask")]));
		SetProcessLog(harness.Client, SubRunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling", Status: 1),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify", Status: 1));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(process: process));

		// Assert
		harness.Monitor.DidNotReceive().Cancel(Arg.Any<Guid>(), Arg.Any<int>());
		result.Processes.Select(run => run.ProcessId).Should().Equal([SubRunId],
			because: "only the sub-process is a run of this call");
		result.Warnings.Should().ContainSingle(warning => warning.Contains(SubRunId) && warning.Contains(RunId),
			because: "the caller has to know which run to cancel before the records can be deleted");
		result.Warnings.Should().NotContain(warning => warning.Contains("left running"),
			because: "that warning says nothing ties the runs to the trigger, and this one holds a record");
	}

	[Test]
	[Description("A root run of this call whose state could not be read is not cancelled blindly: cleanup names it as the run "
		+ "that holds the records (APD-21431).")]
	public void Run_Should_Not_Cancel_A_Root_Run_Whose_State_Could_Not_Be_Read() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run(), SubRun()], [Trigger(), Activity()],
			new ProcessRunState(true, 1, null, [new WaitingElement("Notify", "ProcessSchemaUserTask")]));
		harness.Monitor.Read(Guid.Parse(RunId), Arg.Any<int>()).Returns(_ => throw new InvalidOperationException("denied"));
		SetProcessLog(harness.Client, SubRunId,
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling", Status: 1),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify", Status: 1));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(process: "UsrRequestHandling"));

		// Assert
		harness.Monitor.DidNotReceive().Cancel(Arg.Any<Guid>(), Arg.Any<int>());
		result.Warnings.Should().ContainSingle(warning => warning.Contains($"Run {RunId} holds records")
				&& warning.Contains($"sub-process {SubRunId}"),
			because: "the caller has to know which run holds the records and that it still runs");
	}

	[Test]
	[Description("On a platform that does not name the root run the sub-processes of `process` cannot be recognized: they stay "
		+ "in unrelated, and a warning says so once (APD-21431).")]
	public void Run_Should_Say_That_The_Platform_Does_Not_Name_Root_Runs() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run(), SubRun()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetProcessLog(harness.Client, new ProcessLogTable(
			new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling"),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify")) { WithoutRoot = true });

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Unrelated.Select(run => run.ProcessId).Should().Equal([SubRunId],
			because: "nothing shows whose sub-process it is");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("does not name the root run"),
			because: "a verdict that leaves sub-processes out must say so");
	}

	[Test]
	[Description("A sub-process of another process's run stays unrelated: its Root names a run that is not of `process`.")]
	public void Run_Should_Not_Attribute_A_Sub_Process_Of_Another_Process() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [SubRun()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetProcessLog(harness.Client, RunId,
			new ProcessLogTable.Run(RunId, RunId, "Other handling", "UsrOther"),
			new ProcessLogTable.Run(SubRunId, RunId, "Notify the owner", "UsrNotify"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeFalse(because: "no run of the named process started");
		result.Unrelated.Select(run => run.ProcessId).Should().Equal([SubRunId],
			because: "a sub-process belongs to the process its root run executes");
	}

	[Test]
	[Description("Without `process` the runs still carry the code of the version that ran, read once and not on every poll "
		+ "(APD-21431).")]
	public void Run_Should_Name_The_Code_Of_A_Run_Without_A_Named_Process() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 1, null, []),
			new ProcessRunState(true, 1, null, []), new ProcessRunState(true, 2, null, []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false));

		// Assert
		result.Processes.Single().Code.Should().Be("UsrRequestHandling", because: "the version that ran is always named");
		harness.Client.ReceivedCalls()
			.Count(call => call.GetArguments().OfType<string>().Any(body => body.Contains("SysSchema.Name")))
			.Should().Be(1, because: "one read after the wait is enough, whatever the number of polls");
	}

	[Test]
	[Description("A process log that cannot be read for the codes is reported once. Without `process` it only leaves the "
		+ "code out; with `process` the warning also says that only the caption is matched and that its sub-processes are "
		+ "not recognized (APD-21431).")]
	[TestCase(null, "processes[].code is missing: ")]
	[TestCase("Request handling", "its sub-processes stay in `unrelated`")]
	public void Run_Should_Explain_Once_That_The_Codes_Could_Not_Be_Read(string process, string expected) {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 2, null, []));
		harness.Client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("SysSchema.Name")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("denied"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: process));

		// Assert
		result.Success.Should().BeTrue(because: "the run counts whatever its code is");
		result.Processes.Single().Code.Should().BeNull(because: "the code could not be read");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("denied"),
				because: "the failure is explained once, not on every poll")
			.Which.Should().Contain(expected, because: "the caller has to know what the missing codes change");
	}

	[Test]
	[Description("The root of the run that holds a record comes with the holder, so the root is cancelled even when the "
		+ "process log says nothing about the sub-process: its logging is off, or its row came after the last poll "
		+ "(APD-21431).")]
	public void Run_Should_Cancel_The_Root_Run_When_The_Holding_Sub_Process_Is_Not_In_The_Log() {
		// Arrange
		bool cancelled = false;
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger(), Activity()]);
		harness.Monitor.When(monitor => monitor.Cancel(Guid.Parse(RunId), Arg.Any<int>())).Do(_ => cancelled = true);
		harness.Monitor.Read(Guid.Parse(RunId), Arg.Any<int>()).Returns(_ => cancelled
			? new ProcessRunState(true, 4, null, [])
			: new ProcessRunState(true, 1, null, [new WaitingElement("Call notify", "ProcessSchemaSubProcess")]));
		SetProcessLog(harness.Client, SubRunId, new ProcessLogTable.Run(RunId, RunId, "Request handling", "UsrRequestHandling"),
			new ProcessLogTable.Run(SubRunId, RunId));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		result.Cancelled.Should().Equal([RunId], because: "the root run holds the record through its sub-process");
		result.Warnings.Should().NotContain(warning => warning.Contains("left running"),
			because: "the only running run was cancelled");
	}

	[Test]
	[Description("A run whose own code and family root's code both differ from `process` stays unrelated.")]
	public void Run_Should_Not_Attribute_A_Run_Of_Another_Family() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], new ProcessRunState(true, 2, null, []));
		SetProcessLog(harness.Client, RunId,
			new ProcessLogTable.Run(RunId, RunId, "Other handling", "UsrOtherCustom1", "UsrOther"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, process: "UsrRequestHandling"));

		// Assert
		result.Success.Should().BeFalse(because: "no run of the named family started");
		result.Unrelated.Should().ContainSingle(because: "the other family's run is reported apart");
	}

	[Test]
	[Description("A run another user started counts for nothing even without `process`: it is unrelated, and the check fails when it is the only run.")]
	public void Run_Should_Not_Count_Another_Users_Run() {
		// Arrange
		CreatedRecord foreign = new("SysProcessLog", RunId, "Request handling") { CreatedById = "c4ed336c-3e9b-40fe-8b82-5632650c7b8d" };
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [foreign], [Trigger()], new ProcessRunState(true, 2, null, []));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false));

		// Assert
		result.Success.Should().BeFalse(because: "no run of this call started");
		result.Error.Should().Contain("unrelated", because: "the error points at the runs that did not count");
		result.Unrelated.Single().Reason.Should().Contain("another user", because: "the reason is named");
	}

	[Test]
	[Description("A run whose state could not be read leaves the check not verified: success is false with an explanation, never a silent pass.")]
	public void Run_Should_Not_Pass_When_A_Runs_State_Is_Unknown() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()]);
		harness.Monitor.Read(Arg.Any<Guid>(), Arg.Any<int>()).Returns(_ => throw new InvalidOperationException("timed out"));

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false));

		// Assert
		result.Success.Should().BeFalse(because: "a run that may have failed is not a pass");
		result.Error.Should().Contain("Not verified", because: "the answer says why it is not a pass");
	}

	[Test]
	[Description("When the SysProcessLog baseline cannot be read, the trigger is not created and the error names the real cause.")]
	public void Run_Should_Not_Create_The_Trigger_Without_A_Process_Log_Baseline() {
		// Arrange
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], TriggerId, "access denied");

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request());

		// Assert
		result.Success.Should().BeFalse(because: "no run could be seen");
		result.Error.Should().Contain("SysProcessLog").And.Contain("access denied", because: "the real cause is the error");
		harness.Client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("A run whose only running element is an executing one (a script task) is not parked: the wait does not settle on it and lasts until the timeout.")]
	public void Run_Should_Wait_For_A_Run_That_Is_Still_Executing() {
		// Arrange
		ProcessRunState executing = new(true, 1, null, [new WaitingElement("Long script", "ProcessSchemaScriptTask")]);
		Harness harness = Create($"{{\"Id\":\"{TriggerId}\"}}", [Run()], [Trigger()], executing);

		// Act
		TriggerSmokeResult result = harness.Runner.Run(Request(cleanup: false, timeout: 15));

		// Assert
		harness.Monitor.ReceivedCalls().Count(call => call.GetMethodInfo().Name == "Read").Should().BeGreaterThan(10,
			because: "an executing run keeps the wait going to the 15 s timeout; a parked one would settle after about 6 s");
		result.Processes.Single().Status.Should().Be("running", because: "the run is reported as running, not parked");
	}

	[Test]
	[Description("Settling: a parked run settles after the quiet period once the minimum wait passed; an executing one, a run list that is empty, or a quiet period too short does not.")]
	[TestCase("ProcessSchemaUserTask", 3_000, 6_000, true)]
	[TestCase("ProcessSchemaIntermediateCatchTimerEvent", 3_000, 6_000, true)]
	[TestCase("ProcessSchemaScriptTask", 3_000, 6_000, false)]
	[TestCase("ProcessSchemaUserTask", 2_000, 6_000, false)]
	[TestCase("ProcessSchemaUserTask", 3_000, 5_000, false)]
	public void IsSettled_Should_Settle_Only_On_Parked_Runs(string type, int quietMs, int waitedMs, bool expected) {
		// Arrange
		SmokeProcessRun run = new(RunId, "x", "running", null, [new WaitingElement("e", type)]);

		// Act
		bool settled = TriggerSmokeRunner.IsSettled([run], TimeSpan.FromMilliseconds(quietMs),
			TimeSpan.FromMilliseconds(waitedMs), 15);
		bool empty = TriggerSmokeRunner.IsSettled([], TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), 15);

		// Assert
		settled.Should().Be(expected, because: "only a parked run, quiet long enough after the minimum wait, settles");
		empty.Should().BeFalse(because: "no run yet is not settled: a background run may still start");
	}

	[Test]
	[Description("The tool validates its arguments before anything is resolved or created.")]
	[TestCase("UsrRequest", "{}", "Activity", 15, "values is required")]
	[TestCase("UsrRequest", "{\"UsrName\":\"x\"}", null, 15, "watch is required")]
	[TestCase("Usr Request", "{\"UsrName\":\"x\"}", "Activity", 15, "entity must be")]
	[TestCase("UsrRequest", "{\"UsrName\":\"x\"}", "Activity", 31, "timeout must be")]
	public void Tool_Should_Validate_Arguments(string entity, string values, string watch, int timeout, string expected) {
		// Arrange
		TriggerSmokeArgs args = new() {
			EnvironmentName = "dev", Entity = entity,
			Values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(values),
			Watch = watch is null ? null : [watch], Timeout = timeout
		};

		// Act
		string error = TriggerSmokeTool.Validate(args);

		// Assert
		error.Should().Contain(expected, because: "the argument is outside the contract");
	}
}
