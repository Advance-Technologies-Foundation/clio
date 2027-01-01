using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.ProcessModel;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// The compact views of a described process (ENG-103023), over two describe results captured from CAADT process
/// builds (green build 16089398): <c>RequestHandling</c>, an agent-built request-handling process of 17 elements
/// whose compact graph is ~29 K characters - the size class that was spilled to a file on every describe - and
/// <c>ReviewChain</c>, a 5-element process that fits one reply in full.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public sealed class ProcessDigestTests {

	internal const string LargeFixture = "RequestHandling.describe.json";
	internal const string SmallFixture = "ReviewChain.describe.json";

	private static readonly JsonSerializerOptions WireOptions = new() { PropertyNameCaseInsensitive = true };

	/// <summary>Loads a captured describe result the way the describer binds the wire.</summary>
	internal static DescribeProcessResult LoadFixture(string name) {
		string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Examples", "ProcessDescribe", name);
		return JsonSerializer.Deserialize<DescribeProcessResult>(File.ReadAllText(path), WireOptions);
	}

	private static string FullGraph(DescribeProcessResult process) =>
		JsonSerializer.Serialize(DescribeProcessCommand.OmitDecodedFilterPayloads(process),
			DescribeProcessCommand.OutputOptions);

	[TestCase(LargeFixture)]
	[TestCase(SmallFixture)]
	[Description("Holds the summary of both captured processes within its ~3 KB budget, and reports the before/after sizes the PR quotes.")]
	public void BuildSummary_ShouldStayWithinBudget_OnCapturedProcesses(string fixture) {
		// Arrange
		DescribeProcessResult process = LoadFixture(fixture);
		int fullChars = FullGraph(process).Length;

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, ProcessDigest.Checksum(process));
		int summaryChars = ProcessDigest.Size(summary);
		TestContext.Out.WriteLine($"{fixture}: full {fullChars} chars, summary {summaryChars} chars");

		// Assert
		summaryChars.Should().BeLessThanOrEqualTo(ProcessDigest.SummaryBudgetBytes,
			because: "the summary exists to stay far below the ~20 KB line past which Copilot CLI spills a reply");
		summary["elements"]!.AsArray().Should().HaveCount(process.Elements.Count,
			because: "a process of this size fits whole, so nothing may be cut");
		summary["flows"]!.AsArray().Should().HaveCount(process.Flows.Count,
			because: "every flow fits as well");
		summary["omitted"].Should().BeNull(because: "nothing was cut");
	}

	[Test]
	[Description("Carries what the summary promises for the large captured process: type + caption per element, the two start signals with entity and trigger, typed parameters, the version standing and the checksum.")]
	public void BuildSummary_ShouldCarryElementsSignalsParametersAndVersion() {
		// Arrange
		DescribeProcessResult process = LoadFixture(LargeFixture);

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		JsonObject read = summary["elements"]!.AsArray().OfType<JsonObject>()
			.Single(element => element["name"]!.GetValue<string>() == "ReadFiledRequest");
		read["type"]!.GetValue<string>().Should().Be("ReadDataUserTask",
			because: "a user task is typed by its user-task schema, the name a caller writes back");
		read["caption"]?.GetValue<string>().Should().Be("Read the filed request",
			because: "a caption differing from the name is kept");
		summary["startSignals"]!.AsArray().Select(signal => signal!["on"]!.GetValue<string>())
			.Should().BeEquivalentTo(["added", "modified"], because: "both signal starts are reported with their trigger");
		summary["parameters"]!.AsArray().OfType<JsonObject>()
			.Single(parameter => parameter["name"]!.GetValue<string>() == "EmployeeIdParameter")["type"]!
			.GetValue<string>().Should().Be("Lookup(Contact)", because: "a lookup parameter names its object");
		summary["isActiveVersion"]!.GetValue<bool>().Should().BeFalse(
			because: "this capture is the family root while version 1 runs");
		summary["activeVersionName"]!.GetValue<string>().Should().Be("UsrReqHnd0925170438ReqHandlingCustom1",
			because: "a summary of a graph that does not run must name the one that does");
		summary["checksum"]!.GetValue<string>().Should().Be("abc123", because: "the checksum is carried through");
	}

	[Test]
	[Description("A merged parameter keeps its mergeFrom in the summary, in the server's order, and a parameter without one carries no mergeFrom key (ENG-103990): summary mode is the default for a large graph, and a merge it hid would invite the addMapping onto the parameter that the server refuses.")]
	public void BuildSummary_ShouldReportMergeFrom_OnlyOnAMergedParameter() {
		// Arrange
		DescribeProcessResult process = new() {
			Name = "UsrMerged",
			Elements = [],
			Flows = [],
			Parameters = [
				new DescribedParameter {
					Name = "RecordId", Type = "Guid", Direction = "Internal",
					MergeFrom = ["OnAdded.RecordId", "OnChanged.RecordId"]
				},
				new DescribedParameter { Name = "Plain", Type = "Text", Direction = "Variable" }
			]
		};

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		JsonObject[] parameters = [.. summary["parameters"]!.AsArray().OfType<JsonObject>()];
		parameters.Single(parameter => parameter["name"]!.GetValue<string>() == "RecordId")["mergeFrom"]!.AsArray()
			.Select(source => source!.GetValue<string>())
			.Should().Equal(new[] { "OnAdded.RecordId", "OnChanged.RecordId" },
				because: "the summary must show the merge, in the order the server reports the starts");
		parameters.Single(parameter => parameter["name"]!.GetValue<string>() == "Plain").ContainsKey("mergeFrom")
			.Should().BeFalse(because: "a parameter that merges nothing must not carry an empty or null mergeFrom");
	}

	[Test]
	[Description("Cuts a process too large for the budget down to it - captions first, then list tails - and says how much it left out instead of exceeding the budget.")]
	public void BuildSummary_ShouldTruncateAndReportOmissions_WhenTheProcessIsTooLarge() {
		// Arrange
		DescribeProcessResult process = LoadFixture(LargeFixture);
		List<DescribedElement> many = [];
		List<DescribedFlow> flows = [];
		for (int index = 0; index < 120; index++) {
			many.Add(new DescribedElement {
				Name = $"FormulaStepNumber{index}", Caption = $"Compute the value of step {index}",
				BuildType = "formulatask"
			});
			flows.Add(new DescribedFlow { Source = $"FormulaStepNumber{index}", Target = $"FormulaStepNumber{index + 1}" });
		}
		process.Elements = many;
		process.Flows = flows;
		process.Parameters = [.. Enumerable.Range(0, 150).Select(index =>
			new DescribedParameter { Name = $"ProcessParameterNumber{index}", Type = "Text", Direction = "Variable" })];

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		ProcessDigest.Size(summary).Should().BeLessThanOrEqualTo(ProcessDigest.SummaryBudgetBytes,
			because: "the budget holds whatever the process size");
		int omittedElements = summary["omitted"]!["elements"]!.GetValue<int>();
		int omittedFlows = summary["omitted"]!["flows"]!.GetValue<int>();
		(summary["elements"]!.AsArray().Count + omittedElements).Should().Be(120,
			because: "what is listed plus what is reported omitted is the whole element list");
		(summary["flows"]!.AsArray().Count + omittedFlows).Should().Be(120,
			because: "the same accounting holds for flows");
		(summary["parameters"]!.AsArray().Count + summary["omitted"]!["parameters"]!.GetValue<int>()).Should().Be(150,
			because: "parameters are cut and accounted for like the other lists");
		summary["elements"]!.AsArray().Should().NotBeEmpty(
			because: "every list keeps the same share, so a long parameter list cannot empty the element list");
		summary["elements"]!.AsArray().OfType<JsonObject>().Should().OnlyContain(element => element["caption"] == null,
			because: "captions are the first thing a too-large summary gives up");
	}

	[Test]
	[Description("Keeps the checksum stable across a layout change, a different version standing, a tracing switch and a caption-only edit (culture-resolved text is left out), and moves it when the structure changes.")]
	public void Checksum_ShouldIgnoreLayoutAndVersionFacts_AndTrackContent() {
		// Arrange
		DescribeProcessResult original = LoadFixture(LargeFixture);
		DescribeProcessResult relaidOut = LoadFixture(LargeFixture);
		relaidOut.Elements[0].Position = "999;999";
		relaidOut.Flows[0].Geometry = null;
		relaidOut.IsActiveVersion = true;
		relaidOut.Versions = [];
		relaidOut.Tracing = new DescribedProcessTracing { Enabled = true, TurnOffDate = "2026-10-20" };
		DescribeProcessResult edited = LoadFixture(LargeFixture);
		edited.Elements.RemoveAll(element => element.Name == "AskEmployeeToDoBetter");
		DescribeProcessResult recaptioned = LoadFixture(LargeFixture);
		recaptioned.Elements.First(element => element.Name == "ComposeTaskTitle").Caption = "Compose another title";

		// Act
		string before = ProcessDigest.Checksum(original);
		string afterLayout = ProcessDigest.Checksum(relaidOut);
		string afterEdit = ProcessDigest.Checksum(edited);
		string afterCaption = ProcessDigest.Checksum(recaptioned);

		// Assert
		before.Should().MatchRegex("^[0-9a-f]{12}$", because: "the checksum is short lower-case hex");
		afterLayout.Should().Be(before,
			because: "the server re-derives layout on every structural edit, and version facts and tracing belong to the family");
		afterEdit.Should().NotBe(before, because: "a content change has to show in the checksum");
		afterCaption.Should().Be(before,
			because: "captions are culture-resolved text, left out so a profile-culture read and an en-US read agree");
	}

	[Test]
	[Description("Reports elements, flows and parameters added, removed and changed, ignores layout and element identities, and returns an empty object for two equal reads.")]
	public void BuildChanges_ShouldListWhatDiffers_AndNothingElse() {
		// Arrange
		DescribeProcessResult before = LoadFixture(LargeFixture);
		DescribeProcessResult after = LoadFixture(LargeFixture);
		after.Elements.RemoveAll(element => element.Name == "AskEmployeeToDoBetter");
		after.Elements.Add(new DescribedElement { Name = "NotifyManager", BuildType = "usertask" });
		after.Elements.First(element => element.Name == "ComposeTaskTitle").Caption = "Compose another title";
		after.Elements.First(element => element.Name == "ReadEmployee").Position = "1;1";
		after.Flows.RemoveAll(flow => flow.Target == "AskEmployeeToDoBetter");
		after.Flows.Add(new DescribedFlow { Source = "DaysLeftDecision", Target = "NotifyManager", Kind = "default" });
		after.Parameters.Add(new DescribedParameter { Name = "ManagerParameter", Type = "Lookup" });

		// Act
		JsonObject changes = ProcessDigest.BuildChanges(before, after);
		DescribeProcessResult copy = LoadFixture(LargeFixture);
		copy.Elements.ForEach(element => element.Uid = Guid.NewGuid().ToString());
		JsonObject none = ProcessDigest.BuildChanges(before, copy);

		// Assert
		Names(changes, "elementsAdded").Should().Equal(["NotifyManager"], because: "one element was added");
		Names(changes, "elementsRemoved").Should().Equal(["AskEmployeeToDoBetter"], because: "one was removed");
		Names(changes, "elementsChanged").Should().Equal(["ComposeTaskTitle"],
			because: "a caption edit is a change, while a moved element is not");
		Names(changes, "flowsAdded").Should().Equal(["DaysLeftDecision -> NotifyManager [default]"],
			because: "flows are named the way the summary writes them");
		Names(changes, "flowsRemoved").Should().ContainSingle(flow => flow.StartsWith("DaysLeftDecision -> AskEmployeeToDoBetter"),
			because: "the flow into the removed element went with it");
		Names(changes, "parametersAdded").Should().Equal(["ManagerParameter"], because: "a parameter was added");
		none.Should().BeEmpty(
			because: "two reads of the same content differ in nothing, even when a saved copy carries fresh element UIds");
	}

	// A Set column values list as the server stores it (captured on se1031119b, APD-21215): a value nested as text,
	// whose parameterValue carries the stamp of the schema that wrote it.
	private static string ColumnValues(string stamp, string value = "TBD") =>
		"{\"$type\":\"Terrasoft.Core.Process.LocalizableParameterValuesList, Terrasoft.Core\",\"$values\":[{"
		+ "\"ItemUId\":\"c164d768-f6f6-4851-9ef1-7b705ab6b959\",\"columnMetaPath\":{\"value\":\"8b680ac7-e46c-466c-b630-e5cb4da13a55\"},"
		+ "\"value\":{\"isLczValue\":true,\"value\":\"" + value + "\"},\"parameterValue\":{\"value\":\"{\\\"Source\\\":1,"
		+ "\\\"Value\\\":\\\"\\\",\\\"ModifiedInSchemaUId\\\":\\\"" + stamp + "\\\",\\\"DefValueForDcm\\\":null}\"}}]}";

	private static DescribeProcessResult ChangeDataProcess(string stamp, string value = "TBD") => new() {
		Name = "UsrContact_RequestJobTitle",
		Elements = [
			new DescribedElement {
				Name = "SetJobTitleTbd", BuildType = "usertask", UserTaskName = "ChangeDataUserTask",
				Parameters = [
					new DescribedParameter { Name = "RecordColumnValues", Source = "ConstValue", Value = ColumnValues(stamp, value) }
				]
			}
		],
		Flows = [],
		Parameters = []
	};

	[Test]
	[Description("A new version re-stamps a stored value with its own schema UId (ModifiedInSchemaUId); that stamp alone is not a change of the element, nor of the checksum (APD-21215).")]
	public void BuildChanges_ShouldIgnoreTheProvenanceStamp_OfANewVersion() {
		// Arrange
		DescribeProcessResult source = ChangeDataProcess("9d6c7951-2e09-4e34-b7e8-2f8f2912769e");
		DescribeProcessResult version = ChangeDataProcess("aeb6b218-2e9e-4c30-a2e2-6c0e2a712801");

		// Act
		JsonObject changes = ProcessDigest.BuildChanges(source, version);

		// Assert
		changes.Should().BeEmpty(because: "only the schema that wrote the value differs, not what the element does");
		ProcessDigest.Checksum(version).Should().Be(ProcessDigest.Checksum(source),
			because: "the checksum leaves identities out, and the stamp names the schema read");
	}

	[Test]
	[Description("A real edit of the stored value is still reported once the provenance stamp is ignored (APD-21215).")]
	public void BuildChanges_ShouldStillReportAChangedValue_BesideANewStamp() {
		// Arrange
		DescribeProcessResult source = ChangeDataProcess("9d6c7951-2e09-4e34-b7e8-2f8f2912769e");
		DescribeProcessResult version = ChangeDataProcess("aeb6b218-2e9e-4c30-a2e2-6c0e2a712801", "Engineer");

		// Act
		JsonObject changes = ProcessDigest.BuildChanges(source, version);

		// Assert
		Names(changes, "elementsChanged").Should().Equal(["SetJobTitleTbd"],
			because: "the column value itself changed, which is a change of the element");
	}

	// A two-start process whose second start is a timer (ENG-91849), with the scheduler state describe reports.
	private static DescribeProcessResult TimerProcess(string state, string nextFire, string at = "02:30") =>
		new() {
			Name = "UsrNightly",
			Elements = [
				new DescribedElement { Name = "Start1", Type = "ProcessSchemaStartEvent", BuildType = "startevent" },
				new DescribedElement {
					Name = "Nightly", Uid = Guid.NewGuid().ToString(), Type = "ProcessSchemaStartTimerEvent",
					BuildType = "timerstart",
					Timer = new DescribedTimer {
						Schedule = "day", At = at, TimeZone = "FLE Standard Time", RepeatOnMisfire = false,
						Start = "2090-01-01T00:00:00", StoredCron = $"0 {at[3..]} {int.Parse(at[..2])} 1/1 * ? *",
						Scheduled = new DescribedTimerSchedule { State = state, NextFireTimeUtc = nextFire }
					}
				},
				new DescribedElement { Name = "End1", Type = "ProcessSchemaTerminateEvent", BuildType = "endevent" }
			],
			Flows = [
				new DescribedFlow { Source = "Start1", Target = "End1" },
				new DescribedFlow { Source = "Nightly", Target = "End1" }
			],
			Parameters = []
		};

	[Test]
	[Description("The summary lists timer starts in startTimers[] (TC-U-10): the element, its schedule kind, the cron as stored, the window start, the zone and whether the scheduler runs it with its next fire time - so a 'saved but never fires' timer shows without reading the element in full.")]
	public void BuildSummary_ShouldListTimerStarts() {
		// Arrange
		DescribeProcessResult process = TimerProcess("scheduled", "2090-01-01T00:30:00Z");

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		JsonObject timer = summary["startTimers"]!.AsArray().Should().ContainSingle(
			because: "the process has one timer start").Which!.AsObject();
		timer["element"]!.GetValue<string>().Should().Be("Nightly", because: "the entry names the element");
		timer["schedule"]!.GetValue<string>().Should().Be("day", because: "the entry names the schedule kind");
		timer["storedCron"]!.GetValue<string>().Should().Be("0 30 2 1/1 * ? *",
			because: "the stored cron stands in for the fields, under describe's own read-back name");
		timer.ContainsKey("cron").Should().BeFalse(
			because: "'cron' is a write member of schedule: cron only, so a day entry must not carry it");
		timer["start"]!.GetValue<string>().Should().Be("2090-01-01T00:00:00", because: "the window start is kept");
		timer["timeZone"]!.GetValue<string>().Should().Be("FLE Standard Time", because: "the zone is kept");
		timer["state"]!.GetValue<string>().Should().Be("scheduled", because: "the scheduler state is the point of the entry");
		timer["nextFireTimeUtc"]!.GetValue<string>().Should().Be("2090-01-01T00:30:00Z", because: "the next run is kept");
		summary["startSignals"].Should().BeNull(because: "a process without signal starts carries no startSignals list");
	}

	[Test]
	[Description("An event sub-process element in the summary carries the count of its nested elements, so its frame does not read as empty; an element with no nested block carries no count.")]
	public void BuildSummary_ShouldCountNestedElements_OfAnEventSubProcess() {
		// Arrange
		DescribeProcessResult process = new() {
			Name = "UsrProc",
			Elements = [
				new DescribedElement { Name = "Start1", BuildType = "startevent" },
				new DescribedElement {
					Name = "EventSubProcess1", Type = "ProcessSchemaEventSubProcess",
					EventSubProcess = new DescribedEventSubProcess {
						Elements = [
							new DescribedNestedElement { Name = "MsgStart", Type = "ProcessSchemaStartMessageEvent", Message = "Enrich" },
							new DescribedNestedElement { Name = "Reply", BuildType = "messagethrow", Message = "Enriched" }
						],
						Flows = [ new DescribedNestedFlow { Name = "SequenceFlow3", Source = "MsgStart", Target = "Reply" } ]
					}
				}
			],
			Flows = [],
			Parameters = []
		};

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		JsonArray elements = summary["elements"]!.AsArray();
		elements[1]!["nested"]!.GetValue<int>().Should().Be(2, because: "the sub-process holds two nested elements");
		elements[0]!.AsObject().ContainsKey("nested").Should().BeFalse(
			because: "an element without an event sub-process block carries no count");
	}

	[Test]
	[Description("A message start, throw and wait carry the message name in the summary, so a rename is confirmed from the write's own reply; an element of another kind carries none.")]
	public void BuildSummary_ShouldNameTheMessage_OfAMessageStartThrowAndWait() {
		// Arrange
		DescribeProcessResult process = new() {
			Name = "UsrProc",
			Elements = [
				new DescribedElement { Name = "Start1", BuildType = "startevent" },
				new DescribedElement { Name = "Throw1", BuildType = "messagethrow",
					MessageThrow = new DescribedIntermediateEventName { Name = "Order approved" } },
				new DescribedElement { Name = "Message1", BuildType = "messagestart",
					MessageStart = new DescribedIntermediateEventName { Name = "Order approved" } },
				new DescribedElement { Name = "Wait1", BuildType = "messagewait",
					MessageWait = new DescribedIntermediateEventName { Name = "Order paid" } }
			],
			Flows = [],
			Parameters = []
		};

		// Act
		JsonArray elements = ProcessDigest.BuildSummary(process, "abc123")["elements"]!.AsArray();

		// Assert
		elements.Select(element => element!["message"]?.GetValue<string>()).Should().Equal(
			[null, "Order approved", "Order approved", "Order paid"],
			because: "the name joins a throw to its start or wait, and nothing else in the summary shows a rename");
	}

	[Test]
	[Description("A process with no timer start carries no startTimers list in its summary (TC-U-10, negative case).")]
	public void BuildSummary_ShouldOmitStartTimers_WhenTheProcessHasNoTimerStart() {
		// Arrange
		DescribeProcessResult process = TimerProcess("scheduled", "2090-01-01T00:30:00Z");
		process.Elements.RemoveAll(element => element.Timer is not null);

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		summary.ContainsKey("startTimers").Should().BeFalse(
			because: "the list is written only when the process has a timer start");
	}

	[Test]
	[Description("A message start is listed in neither startSignals[] nor startTimers[]: its element entry already names the kind, and nothing outside the process triggers it.")]
	public void BuildSummary_ShouldListAMessageStartInNeitherStartList() {
		// Arrange
		DescribeProcessResult process = new() {
			Name = "UsrProc",
			Elements = [
				new DescribedElement { Name = "Start1", BuildType = "startevent" },
				new DescribedElement {
					Name = "OrderChanged", Type = "ProcessSchemaStartMessageEvent", BuildType = "messagestart",
					MessageStart = new DescribedIntermediateEventName { Name = "UsrOrderChanged" }
				}
			],
			Flows = [],
			Parameters = []
		};

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		summary.ContainsKey("startSignals").Should().BeFalse(because: "a message start waits for no signal");
		summary.ContainsKey("startTimers").Should().BeFalse(because: "a message start has no schedule");
		summary["elements"]![1]!.ToJsonString().Should().Contain("messagestart",
			because: "the element entry is where the summary names the kind");
	}

	[Test]
	[Description("A start that waits for a custom signal is listed in startSignals[] by the signal's name, without the entity and trigger only a record signal has.")]
	public void BuildSummary_ShouldListACustomSignalStartByItsName() {
		// Arrange
		DescribeProcessResult process = new() {
			Elements = [new DescribedElement {
				Name = "RequestApproved", Type = "ProcessSchemaStartSignalEvent", BuildType = "signalstart",
				Signal = new DescribedSignal { Name = "UsrRequestApproved" }
			}],
			Flows = [],
			Parameters = []
		};

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		summary["startSignals"]!.ToJsonString().Should().Be(
			"""[{"element":"RequestApproved","name":"UsrRequestApproved"}]""",
			because: "an entry with an empty entity and trigger reads like a broken record signal and hides the name");
	}

	[Test]
	[Description("A timer wait or a signal wait in the middle of a process is not a start: the summary lists neither in startTimers[] nor in startSignals[].")]
	public void BuildSummary_ShouldNotListIntermediateWaits_AsStarts() {
		// Arrange
		DescribeProcessResult process = TimerProcess("scheduled", "2090-01-01T00:30:00Z");
		process.Elements.RemoveAll(element => element.Timer is not null);
		process.Elements.Add(new DescribedElement {
			Name = "WaitTwoMinutes", Type = "ProcessSchemaIntermediateCatchTimerEvent", BuildType = "timerwait",
			TimerWait = new DescribedTimerWait { Value = 2, Unit = "minutes" }
		});
		process.Elements.Add(new DescribedElement {
			Name = "WaitForAccount", Type = "ProcessSchemaIntermediateCatchSignalEvent", BuildType = "signalwait",
			SignalWait = new DescribedSignalWait { Entity = "Account", On = "modified" }
		});

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		summary.ContainsKey("startTimers").Should().BeFalse(
			because: "a timer wait pauses a running instance and is never scheduled as a start");
		summary.ContainsKey("startSignals").Should().BeFalse(
			because: "a signal wait resumes a running instance and never starts one");
	}

	[Test]
	[Description("A timer start the budget cut drops from elements[] - addElement appends, so a timer just added sits last - is still listed in startTimers with its scheduler state.")]
	public void BuildSummary_ShouldListEveryTimerStart_WhenTheBudgetCutDropsItsElement() {
		// Arrange
		DescribeProcessResult process = TimerProcess("noJob", null);
		DescribedElement timer = process.Elements.Single(element => element.Timer is not null);
		process.Elements.Remove(timer);
		process.Elements.AddRange(Enumerable.Range(0, 120).Select(index => new DescribedElement {
			Name = $"FormulaStepNumber{index}", Caption = $"Compute the value of step {index}", BuildType = "formulatask"
		}));
		process.Elements.Add(timer);
		process.Parameters = [.. Enumerable.Range(0, 150).Select(index =>
			new DescribedParameter { Name = $"ProcessParameterNumber{index}", Type = "Text", Direction = "Variable" })];

		// Act
		JsonObject summary = ProcessDigest.BuildSummary(process, "abc123");

		// Assert
		summary["elements"]!.AsArray().OfType<JsonObject>().Should().NotContain(
			element => element["name"]!.GetValue<string>() == "Nightly",
			because: "the precondition: the share cut dropped the last element, the timer");
		JsonObject entry = summary["startTimers"]!.AsArray().Should().ContainSingle(
			because: "startTimers is built over every element, not the kept share").Which!.AsObject();
		entry["element"]!.GetValue<string>().Should().Be("Nightly", because: "the dropped timer is still named");
		entry["state"]!.GetValue<string>().Should().Be("noJob",
			because: "a timer saved but not scheduled must stay visible in a write's summary");
	}

	[Test]
	[Description("The checksum ignores the server's notices: they say how the process was read, so a reworded, added or missing notice leaves the checksum of an unchanged process alone.")]
	public void Checksum_ShouldIgnoreTheServerWarnings() {
		// Arrange
		DescribeProcessResult silent = LoadFixture(LargeFixture);
		DescribeProcessResult warned = LoadFixture(LargeFixture);
		warned.Warnings = ["Read from the generated class."];
		DescribeProcessResult reworded = LoadFixture(LargeFixture);
		reworded.Warnings = ["This process was read from its generated class.", "Second notice."];

		// Act
		string checksum = ProcessDigest.Checksum(silent);

		// Assert
		ProcessDigest.Checksum(warned).Should().Be(checksum, because: "a notice does not change what the process does");
		ProcessDigest.Checksum(reworded).Should().Be(checksum, because: "a later package can word the notice differently");
	}

	[Test]
	[Description("The checksum and the write digest's change list ignore a timer start's live scheduler state (TC-U-11): a timer that fired, or whose process was disabled, leaves both unchanged - as tracing does for the family - while a schedule change moves both.")]
	public void ChecksumAndChanges_ShouldIgnoreTheTimerScheduleState_AndTrackTheSchedule() {
		// Arrange
		DescribeProcessResult before = TimerProcess("scheduled", "2090-01-01T00:30:00Z");
		DescribeProcessResult fired = TimerProcess("scheduled", "2090-01-02T00:30:00Z");
		DescribeProcessResult disabled = TimerProcess("processDisabled", null);
		DescribeProcessResult rescheduled = TimerProcess("scheduled", "2090-01-01T01:45:00Z", at: "03:45");

		// Act
		string checksum = ProcessDigest.Checksum(before);
		JsonObject firedChanges = ProcessDigest.BuildChanges(before, fired);
		JsonObject disabledChanges = ProcessDigest.BuildChanges(before, disabled);
		JsonObject rescheduledChanges = ProcessDigest.BuildChanges(before, rescheduled);

		// Assert
		ProcessDigest.Checksum(fired).Should().Be(checksum,
			because: "a fire moves the next fire time, which is scheduler state, not content");
		ProcessDigest.Checksum(disabled).Should().Be(checksum,
			because: "disabling the process changes the state, not the schema");
		firedChanges.Should().BeEmpty(because: "a write must not report a phantom change when only the state moved");
		disabledChanges.Should().BeEmpty(because: "the change list ignores scheduled the way the checksum does");
		ProcessDigest.Checksum(rescheduled).Should().NotBe(checksum, because: "a schedule change is content");
		Names(rescheduledChanges, "elementsChanged").Should().Equal(["Nightly"],
			because: "the element whose schedule changed is reported");
	}

	[Test]
	[Description("Removing the first of two parallel conditional flows between the same elements reports that flow as removed, and does not report the surviving flow as changed.")]
	public void BuildChanges_ShouldPairParallelFlowsByContent() {
		// Arrange
		DescribeProcessResult before = new() {
			Flows = [
				new DescribedFlow { Source = "Gateway", Target = "Task", Kind = "conditional", Condition = "[#A#] > 1" },
				new DescribedFlow { Source = "Gateway", Target = "Task", Kind = "conditional", Condition = "[#B#] > 2" }
			]
		};
		DescribeProcessResult after = new() {
			Flows = [new DescribedFlow { Source = "Gateway", Target = "Task", Kind = "conditional", Condition = "[#B#] > 2" }]
		};

		// Act
		JsonObject changes = ProcessDigest.BuildChanges(before, after);

		// Assert
		Names(changes, "flowsRemoved").Should().Equal(["Gateway -> Task [conditional, condition]"],
			because: "exactly one of the two parallel flows was removed");
		changes.ContainsKey("flowsChanged").Should().BeFalse(because: "the surviving flow is unchanged");
		changes.ContainsKey("flowsAdded").Should().BeFalse(because: "nothing was added");
	}

	[Test]
	[Description("element=<name> prefers the element whose name matches exactly, and lists only that element's flows when another element's name differs only in case.")]
	public void BuildElement_ShouldPreferTheExactNameAndItsOwnFlows() {
		// Arrange
		DescribeProcessResult process = new() {
			Elements = [new DescribedElement { Name = "task" }, new DescribedElement { Name = "Task" }],
			Flows = [
				new DescribedFlow { Source = "Start", Target = "task" },
				new DescribedFlow { Source = "Start", Target = "Task" }
			]
		};

		// Act
		JsonObject view = ProcessDigest.BuildElement(process, "Task", "c");

		// Assert
		view["element"]!["name"]!.GetValue<string>().Should().Be("Task", because: "the exact name wins");
		view["flowsIn"]!.AsArray().Should().ContainSingle(because: "only the flow into this element is its own");
	}

	[TestCase(null, null, null, "A -> B")]
	[TestCase("sequence", null, null, "A -> B")]
	[TestCase("default", null, null, "A -> B [default]")]
	[TestCase("conditional", "[#X#] > 1", null, "A -> B [conditional, condition]")]
	[TestCase("conditional", null, true, "A -> B [conditional, results]")]
	[TestCase("conditional", null, false, "A -> B [conditional, NO condition]")]
	[TestCase("sequence", "[#X#] > 1", null, "A -> B [condition text, not evaluated]")]
	[Description("Writes a flow as one line that says, for a conditional branch, what decides it - including the case where nothing does.")]
	public void FlowLine_ShouldNameKindAndWhatDecidesTheBranch(string kind, string condition, bool? onResults,
		string expected) {
		// Arrange
		DescribedFlow flow = new() {
			Source = "A", Target = "B", Kind = kind, Condition = condition, BranchesOnActivityResult = onResults
		};

		// Act
		string line = ProcessDigest.FlowLine(flow);

		// Assert
		line.Should().Be(expected, because: "the summary line is the only place a flow's kind shows");
	}

	[Test]
	[Description("Returns one element in full - its parameters with values included - with the flows that enter and leave it, and null for a name the process does not have.")]
	public void BuildElement_ShouldReturnTheElementInFullWithItsFlows() {
		// Arrange
		DescribeProcessResult process = LoadFixture(LargeFixture);

		// Act
		JsonObject view = ProcessDigest.BuildElement(process, "daysleftdecision", "abc123");
		JsonObject missing = ProcessDigest.BuildElement(process, "NoSuchElement", "abc123");

		// Assert
		view!["mode"]!.GetValue<string>().Should().Be("element", because: "the reply names its mode");
		view["element"]!["name"]!.GetValue<string>().Should().Be("DaysLeftDecision",
			because: "the name is matched case-insensitively");
		view["flowsOut"]!.AsArray().Should().HaveCount(2, because: "the gateway has a conditional and a default branch");
		view["flowsOut"]!.AsArray().OfType<JsonObject>().Should().Contain(flow => flow["condition"] != null,
			because: "the element view carries flows in full, conditions included");
		missing.Should().BeEmpty(because: "an unknown element is the caller's error to report");
	}

	private static IEnumerable<string> Names(JsonObject changes, string member) =>
		changes[member]?.AsArray().Select(node => node!.GetValue<string>()) ?? [];
}
