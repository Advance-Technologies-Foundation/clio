using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.ProcessModel;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// The reply-size rules of ENG-103023, measured the way the spill line measures them: the tool reply the agent
/// reads, in UTF-8 bytes (QA: the old 15,000-character threshold let a quote-heavy graph past the ~20 KB line).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public sealed class ProcessDigestBudgetTests {

	private static DescribeProcessResult Small() {
		DescribeProcessResult process = ProcessDigestTests.LoadFixture(ProcessDigestTests.SmallFixture);
		DescribeProcessCommand.OmitDecodedFilterPayloads(process);
		return process;
	}

	/// <summary>
	/// The first two elements of the small capture (no flows) with <paramref name="extra"/> formula elements and a
	/// flow to each appended: a base well under the line, grown one element at a time.
	/// </summary>
	private static DescribeProcessResult Grown(int extra) {
		DescribeProcessResult process = Small();
		List<DescribedElement> elements = [.. process.Elements.Take(2)];
		List<DescribedFlow> flows = [];
		for (int index = 0; index < extra; index++) {
			elements.Add(new DescribedElement {
				Name = $"ComputeStep{index}", Caption = $"Compute \"step\" {index}", BuildType = "formulatask",
				Type = "FormulaTask", Uid = Guid.NewGuid().ToString()
			});
			flows.Add(new DescribedFlow {
				Source = index == 0 ? elements[0].Name : $"ComputeStep{index - 1}", Target = $"ComputeStep{index}",
				Kind = "sequence"
			});
		}
		process.Elements = elements;
		process.Flows = flows;
		return process;
	}

	private static string Full(DescribeProcessResult process) =>
		JsonSerializer.Serialize(process, DescribeProcessCommand.OutputOptions);

	private static string Labelled(string full) => "{\"mode\":\"full\"," + full[1..];

	private static string ModeOf(string reply) => JsonNode.Parse(reply)!["mode"]?.GetValue<string>();

	[Test]
	[Description("QA ENG-103023 regression: a graph whose CHARACTER count is under the 18,000 line but whose reply - where every quote is escaped - is over it is answered with the summary, so the unit the spill line counts decides.")]
	public void DefaultReply_ShouldBeSummary_WhenTheReplyIsOverTheLine_ThoughTheGraphIsUnderItInCharacters() {
		// Arrange
		int extra = 0;
		while (Full(Grown(extra + 1)).Length < ProcessDigest.AutoSummaryThresholdBytes) {
			extra++;
		}
		DescribeProcessResult process = Grown(extra);
		string full = Full(process);

		// Act
		string reply = DescribeProcessCommand.BuildReply(process, null, null, out string refusal);
		long fullReply = McpResultSize.OfCommandReply(Labelled(full));
		TestContext.Out.WriteLine($"graph {full.Length} chars, full reply {fullReply} bytes");

		// Assert
		refusal.Should().BeNull(because: "a default describe is always answerable");
		full.Length.Should().BeLessThan(ProcessDigest.AutoSummaryThresholdBytes,
			because: "anti-vacuity: a character rule would have picked full");
		fullReply.Should().BeGreaterThan(ProcessDigest.AutoSummaryThresholdBytes,
			because: "anti-vacuity: the reply the agent reads is past the line");
		ModeOf(reply).Should().Be("summary", because: "the reply size, not the character count, decides");
	}

	[Test]
	[Description("QA ENG-103023: near the threshold, the largest graph answered in full stays at or below 18,000 bytes as the agent reads it, and one more element switches to the summary.")]
	public void DefaultReply_ShouldSwitchExactlyAtTheWireThreshold() {
		// Arrange
		int extra = 0;
		while (ModeOf(DescribeProcessCommand.BuildReply(Grown(extra + 1), null, null, out _)) == "full") {
			extra++;
		}

		// Act
		string lastFull = DescribeProcessCommand.BuildReply(Grown(extra), null, null, out _);
		string firstSummary = DescribeProcessCommand.BuildReply(Grown(extra + 1), null, null, out _);
		long lastFullWire = McpResultSize.OfCommandReply(lastFull);
		long nextFullWire = McpResultSize.OfCommandReply(Labelled(Full(Grown(extra + 1))));
		TestContext.Out.WriteLine($"last full reply {lastFullWire} bytes; the next one would be {nextFullWire} bytes");

		// Assert
		ModeOf(lastFull).Should().Be("full", because: "this graph still fits");
		lastFullWire.Should().BeLessThanOrEqualTo(18_000, because: "a full reply never passes 18,000 bytes as the agent reads it");
		lastFullWire.Should().BeGreaterThan(17_000, because: "anti-vacuity: the probe really is at the threshold");
		ModeOf(firstSummary).Should().Be("summary", because: "one element more crosses the line");
		nextFullWire.Should().BeGreaterThan(18_000, because: "the switch happens where the wire size crosses the line");
	}

	[Test]
	[Description("Pins the literal budgets, so changing one is a deliberate act and not a side effect of a refactor.")]
	public void Budgets_ShouldHaveTheirDocumentedValues() {
		// Assert
		ProcessDigest.AutoSummaryThresholdBytes.Should().Be(18_000, because: "~2 KB under Copilot CLI's ~20 KB spill line");
		ProcessDigest.SummaryBudgetBytes.Should().Be(3_072, because: "the summary reply is held to ~3 KB");
		ProcessDigest.MaxChangeEntries.Should().Be(25, because: "each change list carries at most 25 entries");
	}

	[TestCase("Compute the value of step", "Process caption")]
	[TestCase("Обчислити значення кроку", "Процес погодження заявки")]
	[Description("Review ENG-103023 #7: the summary REPLY - mode, fullChars and more included - stays within its budget in UTF-8 bytes, Cyrillic captions included.")]
	public void SummaryReply_ShouldStayWithinBudget_InBytes_IncludingTheEnvelope(string captionStem, string processCaption) {
		// Arrange
		DescribeProcessResult process = Small();
		process.Caption = processCaption;
		process.Elements = [.. Enumerable.Range(0, 120).Select(index => new DescribedElement {
			Name = $"FormulaStepNumber{index}", Caption = $"{captionStem} {index}", BuildType = "formulatask"
		})];
		process.Flows = [.. Enumerable.Range(0, 120).Select(index => new DescribedFlow {
			Source = $"FormulaStepNumber{index}", Target = $"FormulaStepNumber{index + 1}"
		})];

		// Act
		JsonObject reply = ProcessDigest.BuildSummaryReply(process, "abc123", 99_999);

		// Assert
		ProcessDigest.Size(reply).Should().BeLessThanOrEqualTo(ProcessDigest.SummaryBudgetBytes,
			because: "the budget covers the whole reply in the unit the spill line counts");
		reply.First().Key.Should().Be("mode", because: "every reply names its mode first");
		reply["more"]!.GetValue<string>().Should().Contain("mode=full", because: "the way to more survives the cut");
		reply["omitted"].Should().NotBeNull(because: "a cut says how much it left out");
	}

	[Test]
	[Description("Review ENG-103023 #7: a header too long for the budget on its own (a huge caption and version warning) is shortened, so even the empty cut fits.")]
	public void SummaryReply_ShouldShortenTheHeader_WhenEvenAnEmptyCutIsOverBudget() {
		// Arrange
		DescribeProcessResult process = Small();
		process.Caption = new string('C', 4_000);
		process.VersionReadWarning = new string('W', 4_000);

		// Act
		JsonObject reply = ProcessDigest.BuildSummaryReply(process, "abc123", 1);

		// Assert
		ProcessDigest.Size(reply).Should().BeLessThanOrEqualTo(ProcessDigest.SummaryBudgetBytes,
			because: "the header's free text is the last thing cut, but it is cut");
		reply["name"]!.GetValue<string>().Should().Be(process.Name, because: "the identity is never cut");
	}

	[Test]
	[Description("The server's notices are never shortened, whatever the rest of the summary loses: their point can sit at the end (do not repeat a saved edit). The rest keeps to the budget, and the notices come on top of it.")]
	public void SummaryReply_ShouldKeepTheServerWarningsWhole_WhenTheRestIsCut() {
		// Arrange
		string notice = new string('N', 700) + " do not repeat the edit.";
		JsonObject wire = JsonSerializer.SerializeToNode(Grown(150), DescribeProcessCommand.OutputOptions)!.AsObject();
		wire["warnings"] = new JsonArray(notice);
		DescribeProcessResult process = wire.Deserialize<DescribeProcessResult>();
		process.Caption = new string('C', 4_000);
		process.VersionReadWarning = new string('W', 4_000);

		// Act
		JsonObject reply = ProcessDigest.BuildSummaryReply(process, "abc123", 99_999);

		// Assert
		reply["omitted"]!["elements"]!.GetValue<int>().Should().BeGreaterThan(0,
			because: "anti-vacuity: the summary really was cut");
		reply["warnings"].Should().NotBeNull(because: "the notice outlives every cut");
		reply["warnings"]!.AsArray().Select(warning => warning!.GetValue<string>()).Should().Equal([notice],
			because: "a shortened notice can lose the one instruction it carries");
		reply.Remove("warnings");
		ProcessDigest.Size(reply).Should().BeLessThanOrEqualTo(ProcessDigest.SummaryBudgetBytes,
			because: "only the notice comes on top of the budget");
	}

	[TestCase(582)]
	[TestCase(ProcessDigest.SummaryBudgetBytes)]
	[Description("A server notice pushes nothing of the graph out of the summary: the reply with a notice is the reply without one plus the warnings member, for a process that fits the budget and for one that is cut.")]
	public void SummaryReply_ShouldKeepTheSameGraphContent_WhenTheServerGivesAWarning(int noticeChars) {
		// Arrange
		foreach (Func<DescribeProcessResult> load in new Func<DescribeProcessResult>[] {
			() => ProcessDigestTests.LoadFixture(ProcessDigestTests.LargeFixture), () => Grown(150)
		}) {
			DescribeProcessResult warned = load();
			warned.Warnings = [new string('N', noticeChars)];

			// Act
			JsonObject plain = ProcessDigest.BuildSummaryReply(load(), "abc123", 99_999);
			JsonObject reply = ProcessDigest.BuildSummaryReply(warned, "abc123", 99_999);

			// Assert
			reply.Remove("warnings").Should().BeTrue(because: "anti-vacuity: the notice is in the reply");
			ProcessDigest.Write(reply).Should().Be(ProcessDigest.Write(plain),
				because: "the agent must not need one more call to see what the notice pushed out");
		}
	}

	[Test]
	[Description("A server notice that is over the summary budget on its own still arrives whole: it comes on top of the budget rather than lose what it tells the caller to do.")]
	public void SummaryReply_ShouldKeepAServerWarningWhole_WhenItAloneIsOverTheBudget() {
		// Arrange
		string notice = new string('N', ProcessDigest.SummaryBudgetBytes) + " do not repeat the edit.";
		DescribeProcessResult process = Small();
		process.Warnings = [notice];

		// Act
		JsonObject reply = ProcessDigest.BuildSummaryReply(process, "abc123", 1);

		// Assert
		reply["warnings"]!.AsArray().Select(warning => warning!.GetValue<string>()).Should().Equal([notice],
			because: "the budget is a target and the notice is an instruction");
		reply["name"]!.GetValue<string>().Should().Be(process.Name, because: "the identity is never cut");
	}

	[Test]
	[Description("Review ENG-103023 #1: each post-write change list is capped at 25 entries with an omitted count, and the whole write-digest line between two very different large processes stays under the 18,000-byte wire line.")]
	public void WriteDigest_ShouldCapChangeLists_AndStayUnderTheWireLine() {
		// Arrange
		DescribeProcessResult before = Grown(150);
		DescribeProcessResult after = Grown(0);
		after.Elements = [.. after.Elements, .. Enumerable.Range(0, 150).Select(index => new DescribedElement {
			Name = $"ReplacementStepWithALongerName{index}", Caption = $"Replacement {index}", BuildType = "formulatask"
		})];
		ILogger logger = Substitute.For<ILogger>();
		List<string> infos = [];
		logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => infos.Add(call.Arg<string>()));

		// Act
		JsonObject changes = ProcessDigest.BuildChanges(before, after);
		ProcessWriteDigest.Report(logger, after, before, versionFactsRead: true);
		long wire = McpResultSize.OfCommandReply(infos.Single());
		TestContext.Out.WriteLine($"write-digest line: {infos.Single().Length} chars, {wire} bytes as the agent reads it");

		// Assert
		changes["elementsAdded"]!.AsArray().Should().HaveCount(25, because: "a list is capped");
		changes["elementsAddedOmitted"]!.GetValue<int>().Should().Be(125, because: "the rest is counted, not dropped silently");
		changes["elementsRemoved"]!.AsArray().Should().HaveCount(25, because: "every list is capped");
		changes["elementsRemovedOmitted"]!.GetValue<int>().Should().Be(125,
			because: "listed plus omitted is the whole list of 150 removed elements");
		wire.Should().BeLessThanOrEqualTo(ProcessDigest.AutoSummaryThresholdBytes,
			because: "the write reply must not spill by itself");
	}

	[TestCase(582)]
	[TestCase(ProcessDigest.SummaryBudgetBytes + 24)]
	[Description("A write digest carries the server's notices whole, and they cost it nothing: without the warnings member it is the digest of the same write with no notice, checksum and change list included, for a process that fits the summary budget and for one that is cut.")]
	public void WriteDigest_ShouldCarryTheServerWarningsWhole_AndKeepTheRest(int noticeChars) {
		// Arrange
		string[] notices = [new string('N', noticeChars) + " do not repeat the edit.", "Second notice."];
		foreach (int extraElements in new[] { 0, 150 }) {
			DescribeProcessResult warned = Grown(extraElements);
			warned.Warnings = [.. notices];

			// Act
			JsonObject plain = ReportedDigest(Grown(extraElements), Grown(extraElements + 1));
			JsonObject digest = ReportedDigest(warned, Grown(extraElements + 1));

			// Assert
			digest["warnings"].Should().NotBeNull(because: "an old read after a saved edit must say that it is old");
			digest["warnings"]!.AsArray().Select(warning => warning!.GetValue<string>()).Should().Equal(notices,
				because: "a shortened notice can lose the one instruction it carries");
			digest.Remove("warnings");
			ProcessDigest.Write(digest).Should().Be(ProcessDigest.Write(plain),
				because: "a notice pushes nothing of the graph out and moves neither the checksum nor the change list");
		}
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A write digest has no warnings key when the read-back gave no notice, whether the server left the member out or sent an empty list.")]
	public void WriteDigest_ShouldOmitTheWarningsKey_WhenTheServerGivesNone(bool emptyList) {
		// Arrange
		DescribeProcessResult saved = Small();
		saved.Warnings = emptyList ? [] : null;

		// Act
		JsonObject digest = ReportedDigest(saved, Small());

		// Assert
		digest["summary"].Should().NotBeNull(because: "anti-vacuity: the digest was reported");
		digest.ContainsKey("warnings").Should().BeFalse(
			because: "an empty key would tell the caller that there is something to read");
	}

	private static JsonObject ReportedDigest(DescribeProcessResult after, DescribeProcessResult before) {
		ILogger logger = Substitute.For<ILogger>();
		List<string> infos = [];
		logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => infos.Add(call.Arg<string>()));
		ProcessWriteDigest.Report(logger, after, before, versionFactsRead: true);
		return JsonNode.Parse(infos.Single())!.AsObject();
	}

	[Test]
	[Description("Review ENG-103023 #3: the checksum ignores culture-resolved text (captions, descriptions, flow labels, display values), so a write digest read in the profile culture and a default en-US describe agree on an unchanged process; a structural change still moves it.")]
	public void Checksum_ShouldIgnoreLocalizedText_ButNotStructure() {
		// Arrange
		DescribeProcessResult english = Grown(3);
		DescribeProcessResult ukrainian = Grown(3);
		ukrainian.Caption = "Перевірити контакт";
		foreach (DescribedElement element in ukrainian.Elements) {
			element.Caption = "Крок " + element.Name;
		}
		foreach (DescribedFlow flow in ukrainian.Flows) {
			flow.Label = "Так";
		}
		DescribeProcessResult restructured = Grown(4);

		// Act
		string en = ProcessDigest.Checksum(english);
		string uk = ProcessDigest.Checksum(ukrainian);
		string other = ProcessDigest.Checksum(restructured);

		// Assert
		uk.Should().Be(en, because: "the same process read in another culture is the same process");
		other.Should().NotBe(en, because: "an added element is a real change");
		en.Should().MatchRegex("^[0-9a-f]{12}$", because: "the checksum is 12 lower-case hex characters");
	}

	private static IEnumerable<TestCaseData> LocalizedMemberFamilies() {
		yield return Family("sub-process caption", (element, text) => element.SubProcess = new DescribedSubProcess { ProcessCaption = text });
		yield return Family("open-edit-page recommendation and hint", (element, text) =>
			element.OpenEditPage = new DescribedOpenEditPage { Recommendation = text, Hint = text });
		yield return Family("email subject, sender and template display", (element, text) =>
			element.Email = new DescribedEmail { Subject = text, SenderDisplay = text, TemplateDisplay = text });
		yield return Family("approval display members", (element, text) =>
			element.Approval = new DescribedApproval {
				RecordIdDisplay = text, ApproverEmployeeDisplay = text, ApproverRoleDisplay = text,
				ApproverEmailTemplateDisplay = text, AuthorEmailTemplateDisplay = text
			});
		yield return Family("pre-configured page recommendation", (element, text) =>
			element.PreconfiguredPage = new DescribedPreconfiguredPage { Recommendation = text });
		yield return Family("performer role display", (element, text) =>
			element.Performer = new DescribedPerformer { RoleDisplay = text });
		yield return new TestCaseData("flow result captions", null, (Action<DescribeProcessResult, string>)((process, text) =>
			process.Flows[0].Results = [text])).SetArgDisplayNames("flow result captions");
	}

	private static TestCaseData Family(string name, Action<DescribedElement, string> set) =>
		new TestCaseData(name, set, null).SetArgDisplayNames(name);

	[TestCaseSource(nameof(LocalizedMemberFamilies))]
	[Description("Re-review ENG-103023 N2: each family of culture-resolved members the server localizes is left out of the checksum, so the same process read in en-US and in uk-UA has one checksum.")]
	public void Checksum_ShouldIgnoreEachLocalizedMemberFamily(string family, Action<DescribedElement, string> setOnElement,
		Action<DescribeProcessResult, string> setOnProcess) {
		// Arrange
		DescribeProcessResult english = Grown(3);
		DescribeProcessResult ukrainian = Grown(3);
		void Apply(DescribeProcessResult process, string text) {
			setOnElement?.Invoke(process.Elements[2], text);
			setOnProcess?.Invoke(process, text);
		}
		Apply(english, "Approve the request");
		Apply(ukrainian, "Погодити заявку");

		// Act
		string en = ProcessDigest.Checksum(english);
		string uk = ProcessDigest.Checksum(ukrainian);

		// Assert
		uk.Should().Be(en, because: $"the {family} is text the server resolves in the read's culture");
		ProcessDigest.Checksum(Grown(3)).Should().NotBe(ProcessDigest.Checksum(Grown(4)),
			because: "anti-vacuity: the same fixture still moves the checksum on a structural change");
	}

	[Test]
	[Description("Review ENG-103023 #13: an element-not-found refusal lists at most 30 names and points at the summary for the rest.")]
	public void ElementNotFound_ShouldCapTheListedNames() {
		// Arrange
		DescribeProcessResult process = Grown(100);

		// Act
		string reply = DescribeProcessCommand.BuildReply(process, null, "NoSuchElement", out string refusal);

		// Assert
		reply.Should().BeNull(because: "the element does not exist");
		refusal.Should().Contain("and ", because: "the rest is counted").And.Contain("mode=summary",
			because: "the caller is told where the full list is");
		refusal.Should().NotContain("ComputeStep99", because: "names past the cap are not listed");
	}
}
