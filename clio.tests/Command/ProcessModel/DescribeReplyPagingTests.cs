using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.ProcessModel;
using Clio.Common;
using ErrorOr;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// ENG-108230: no <c>describe-business-process</c> reply is over the inline line - whatever the mode, whatever the size
/// of the process - and an explicit <c>mode=full</c> is always the whole graph: over the line it is served in parts
/// that append to the unpaged reply, character for character.
/// </summary>
/// <remarks>
/// No mode and no size is exempt, and nothing here carries a ceiling to raise: a reply that grows is paged, so growth
/// can only fail these tests by breaking the pager.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public sealed class DescribeReplyPagingTests {

	private const string Call = "describe-business-process environment-name=dev process-name=UsrGenerated";

	private static readonly Regex MarkerPattern = new(@"^PART (\d+)/(\d+) of (\S+): ", RegexOptions.CultureInvariant);

	/// <summary>
	/// A process whose full graph is about <paramref name="targetChars"/> characters: chained elements with quote-heavy
	/// and Cyrillic text (each quote costs two bytes in the reply, each Cyrillic letter two), a process parameter and a
	/// version per few elements, and optionally one element far larger than a part.
	/// </summary>
	private static DescribeProcessResult Generated(int targetChars, bool giantElement = false, bool emoji = false) {
		DescribeProcessResult process = new() {
			Name = "UsrGenerated", Caption = "Згенерований \"процес\"", SchemaUId = Guid(0), Version = 3,
			IsActiveVersion = true, ActiveVersionName = "UsrGenerated", ActiveVersionSource = "library",
			Elements = [], Flows = [], Parameters = [], Versions = [],
			Methods = "public void Run() { var text = \"quoted\"; }"
		};
		if (giantElement) {
			process.Elements.Add(new DescribedElement {
				Name = "GiantScript", Caption = "One script task larger than three parts", BuildType = "scripttask",
				Type = "ScriptTask", Uid = Guid(1),
				Parameters = [new DescribedParameter {
					Name = "Body", UId = Guid(2), Type = "Text", Source = "ConstValue",
					Value = string.Concat(Enumerable.Range(0, 1_500)
						.Select(line => $"var line{line} = Get<string>(\"Column{line}\") ?? \"none\";\n"))
				}]
			});
		}
		for (int index = 0; Serialized(process).Length < targetChars; index++) {
			string name = $"Step{index}";
			process.Elements.Add(new DescribedElement {
				Name = name,
				Caption = emoji ? $"Крок 😀 \"{index}\" 🚀🚀" : $"Крок \"{index}\" - перевірка",
				BuildType = index % 3 == 0 ? "formulatask" : "usertask", Type = "UserTask", Uid = Guid(10 + index),
				UserTaskName = index % 3 == 0 ? null : "ReadDataUserTask",
				Parameters = [.. Enumerable.Range(0, 1 + (index % 4)).Select(parameter => new DescribedParameter {
					Name = $"Parameter{parameter}", UId = Guid((index * 10) + parameter), Type = "Text",
					Source = "ConstValue",
					Value = emoji ? $"😀 \"value\" 🚀 {parameter}" : $"[#Lookup.{Guid(index)}#] \"value\" C:\\path\\{parameter}"
				})]
			});
			process.Flows.Add(new DescribedFlow {
				Source = index == 0 ? name : $"Step{index - 1}", Target = name, Kind = "sequence",
				Label = $"до кроку \"{index}\""
			});
			if (index % 4 == 0) {
				process.Parameters.Add(new DescribedParameter {
					Name = $"ProcessParameter{index}", UId = Guid(100_000 + index), Type = "Lookup",
					ReferenceSchema = "Contact", Caption = $"Параметр \"{index}\""
				});
				process.Versions.Add(new DescribedProcessVersion {
					SchemaUId = Guid(200_000 + index), Name = $"UsrGenerated{index}", Caption = $"Версія \"{index}\"",
					Version = index, IsActiveVersion = false, PackageName = "UsrPackage", ModifiedOn = "2026-11-30T10:00:00"
				});
			}
		}
		return process;
	}

	private static string Guid(int seed) => new Guid(seed, 0, 0, new byte[8]).ToString();

	private static string Serialized(DescribeProcessResult process) =>
		JsonSerializer.Serialize(process, DescribeProcessCommand.OutputOptions);

	/// <summary>Every part of one describe request, read the way a caller reads it: part 1, then the rest by number.</summary>
	private static DescribeProcessCommand.DescribeReply[] AllParts(DescribeProcessResult process, string mode,
		string element) {
		DescribeProcessCommand.DescribeReply first =
			DescribeProcessCommand.BuildPagedReply(process, mode, element, null, Call, out string refusal);
		refusal.Should().BeNull(because: $"mode '{mode}' element '{element}' is answerable");
		return [first, .. Enumerable.Range(2, first.Parts - 1).Select(part =>
			DescribeProcessCommand.BuildPagedReply(process, mode, element, part, Call, out _))];
	}

	private static long ReplyBytes(DescribeProcessCommand.DescribeReply reply) =>
		reply.Marker is null
			? McpResultSize.OfCommandReply(reply.Body)
			: McpResultSize.OfCommandReply(reply.Marker, reply.Body);

	private static IEnumerable<TestCaseData> Graphs() {
		yield return new TestCaseData(1_000, false).SetName("{m}(1 KB)");
		yield return new TestCaseData(8_000, false).SetName("{m}(8 KB)");
		yield return new TestCaseData(17_000, false).SetName("{m}(17 KB, at the line)");
		yield return new TestCaseData(19_500, false).SetName("{m}(19.5 KB, just over the line)");
		yield return new TestCaseData(40_000, false).SetName("{m}(40 KB)");
		yield return new TestCaseData(60_000, true).SetName("{m}(one giant element)");
		yield return new TestCaseData(120_000, false).SetName("{m}(120 KB)");
		yield return new TestCaseData(300_000, false).SetName("{m}(300 KB)");
		yield return new TestCaseData(300_000, true).SetName("{m}(300 KB with one giant element)");
	}

	[TestCaseSource(nameof(Graphs))]
	[Description("ENG-108230, no exemptions: for graphs from ~1 KB to ~300 KB, one giant element included, every reply of every mode - default, summary, full, process, versions, element - and every part of it is within the 18,000-byte inline line as the agent reads it, marker included; the parts appended in order are the unpaged reply exactly; a reply that fits is returned whole with no marker; and every marker names its part, mode and the next call.")]
	public void EveryReplyOfEveryModeAndPart_ShouldFitTheInlineLine_AndAppendToTheUnpagedReply(int targetChars,
		bool giantElement) {
		// Arrange
		DescribeProcessResult process = Generated(targetChars, giantElement);
		string graph = Serialized(process);
		(string Mode, string Element)[] requests = [
			(null, null), ("summary", null), ("full", null), ("process", null), ("versions", null),
			(null, process.Elements[0].Name), ("element", process.Elements[^1].Name),
			("full", process.Elements[process.Elements.Count / 2].Name)
		];
		List<string> problems = [];
		int pagedRequests = 0;

		// Act
		foreach ((string mode, string element) in requests) {
			string label = $"mode={mode ?? "(none)"} element={element ?? "(none)"}";
			string whole = DescribeProcessCommand.BuildReply(process, mode, element, out _);
			DescribeProcessCommand.DescribeReply[] parts = AllParts(process, mode, element);
			pagedRequests += parts.Length > 1 ? 1 : 0;
			problems.AddRange(parts.Where(part => ReplyBytes(part) > ProcessDigest.AutoSummaryThresholdBytes)
				.Select(part => $"{label} part {part.Part}/{part.Parts}: {ReplyBytes(part)} bytes"));
			if (string.Concat(parts.Select(part => part.Body)) != whole) {
				problems.Add($"{label}: the parts do not append to the unpaged reply");
			}
			if (parts.Select((part, index) => part.Part != index + 1 || part.Parts != parts.Length).Any(wrong => wrong)) {
				problems.Add($"{label}: the parts are misnumbered");
			}
			if (parts.Length == 1) {
				if (parts[0].Marker is not null || McpResultSize.OfCommandReply(whole) > ProcessDigest.AutoSummaryThresholdBytes) {
					problems.Add($"{label}: a single reply must be the whole reply, unmarked and within the line");
				}
				continue;
			}
			string selector = element is null ? $"mode={mode ?? "summary"}" : $"element={element}";
			for (int index = 0; index < parts.Length; index++) {
				Match marker = MarkerPattern.Match(parts[index].Marker ?? string.Empty);
				bool last = index == parts.Length - 1;
				string next = $"Next call: {Call} {selector} part={index + 2}.";
				if (!marker.Success || marker.Groups[1].Value != $"{index + 1}" || marker.Groups[2].Value != $"{parts.Length}"
					|| marker.Groups[3].Value != selector
					|| !parts[index].Marker.Contains(
						$"({whole.Length} chars in all, checksum {DescribeProcessCommand.ReplyChecksum(whole)})")
					|| parts[index].Marker.Contains(next) == last
					|| parts[index].Marker.Contains("This is the last part.") != last) {
					problems.Add($"{label} part {index + 1}: wrong marker '{parts[index].Marker}'");
				}
			}
		}
		string full = DescribeProcessCommand.BuildReply(process, "full", null, out _);
		string byDefault = DescribeProcessCommand.BuildReply(process, null, null, out _);
		bool fits = McpResultSize.OfCommandReply("{\"mode\":\"full\"," + graph[1..]) <= ProcessDigest.AutoSummaryThresholdBytes;
		TestContext.Out.WriteLine($"graph {graph.Length} chars, {process.Elements.Count} elements; mode=full in "
			+ $"{AllParts(process, "full", null).Length} part(s); {pagedRequests} of {requests.Length} requests paged");

		// Assert
		problems.Should().BeEmpty(because: "no describe-business-process reply may pass the inline line, and paging "
			+ "may not lose, add or reorder a character");
		full.Should().Be(graph, because: "an explicit mode=full is the exact serialized graph at every size");
		JsonNode.Parse(byDefault)!["mode"]!.GetValue<string>().Should().Be(fits ? "full" : "summary",
			because: "without a mode the reply is the whole graph while it fits and the summary when it does not");
		if (graph.Length > ProcessDigest.AutoSummaryThresholdBytes) {
			pagedRequests.Should().BeGreaterThan(0, because: "anti-vacuity: a graph over the line pages mode=full");
		}
	}

	[Test]
	[Description("ENG-108230: a graph under the inline line is answered by mode=full exactly as before paging existed - one message, the serialized graph, no marker - and part=1 of it is that same reply.")]
	public void ExplicitFull_ShouldBeTheUnmarkedGraph_WhenItFitsTheLine() {
		// Arrange
		DescribeProcessResult process = Generated(8_000);

		// Act
		DescribeProcessCommand.DescribeReply reply =
			DescribeProcessCommand.BuildPagedReply(process, "full", null, null, Call, out string refusal);
		DescribeProcessCommand.DescribeReply partOne =
			DescribeProcessCommand.BuildPagedReply(process, "full", null, 1, Call, out _);

		// Assert
		refusal.Should().BeNull(because: "an explicit full is always answerable");
		reply.Marker.Should().BeNull(because: "a reply that fits carries no marker");
		reply.Body.Should().Be(Serialized(process), because: "it is the graph, byte for byte");
		reply.Parts.Should().Be(1, because: "a reply that fits has one part");
		partOne.Should().Be(reply, because: "part=1 of a reply that fits is that reply");
	}

	[Test]
	[Description("ENG-108230: a part ends right after an array item - a whole element, flow or parameter - whenever such a boundary lies within the last 128 characters that fit, and is cut hard otherwise, so a part is never left more than that short of full: every byte unused can cost one more call. An item larger than a part is cut hard and still pages.")]
	public void Parts_ShouldEndOnANearbyArrayItemBoundary_AndOtherwiseFillThePart() {
		// Arrange
		DescribeProcessResult ordinary = Generated(120_000);
		DescribeProcessResult giant = Generated(60_000, giantElement: true);
		// Every array of the generated graph holds objects, so an item boundary reads "},{".
		const string itemBoundary = "},{";

		// Act
		DescribeProcessCommand.DescribeReply[] ordinaryParts = AllParts(ordinary, "full", null);
		DescribeProcessCommand.DescribeReply[] giantParts = AllParts(giant, "full", null);
		DescribeProcessCommand.DescribeReply[] elementParts = AllParts(giant, null, "GiantScript");
		string[] bodies = [.. ordinaryParts.Select(part => part.Body)];
		int onBoundary = Enumerable.Range(0, bodies.Length - 1)
			.Count(index => bodies[index].EndsWith("},", StringComparison.Ordinal) && bodies[index + 1].StartsWith('{'));
		string[] missedBoundary = [.. Enumerable.Range(0, bodies.Length - 1)
			.Where(index => !(bodies[index].EndsWith("},", StringComparison.Ordinal) && bodies[index + 1].StartsWith('{')))
			.Where(index => (bodies[index][^(ProcessReplyPager.MaxBoundarySlackChars - 2)..] + bodies[index + 1][..1])
				.Contains(itemBoundary, StringComparison.Ordinal))
			.Select(index => $"part {index + 1}")];

		// Assert
		ordinaryParts.Length.Should().BeGreaterThan(5, because: "anti-vacuity: 120 KB takes several parts");
		onBoundary.Should().BeGreaterThan(0,
			because: "anti-vacuity: some parts of this graph do end between two items");
		missedBoundary.Should().BeEmpty(
			because: "a part that had an item boundary within its last characters ends there, not through an item");
		ordinaryParts.SkipLast(1).Select(ReplyBytes).Should().OnlyContain(
			bytes => bytes > ProcessDigest.AutoSummaryThresholdBytes - (4 * ProcessReplyPager.MaxBoundarySlackChars),
			because: "a part gives up at most the boundary slack, so a graph never takes more calls than its size needs");
		giantParts.SkipLast(1).Should().Contain(part => !part.Body.EndsWith(','),
			because: "anti-vacuity: the giant element holds no item boundary for several parts, so those are cut hard");
		string.Concat(giantParts.Select(part => part.Body)).Should().Be(Serialized(giant),
			because: "a hard cut loses nothing either");
		elementParts.Length.Should().BeGreaterThan(2,
			because: "element=<name> of one element larger than a part is paged too, not returned over the line");
		JsonNode.Parse(string.Concat(elementParts.Select(part => part.Body)))!["element"]!["name"]!.GetValue<string>()
			.Should().Be("GiantScript", because: "the element view's parts append to the element view");
	}

	[Test]
	[Description("ENG-108230: a hard or soft cut never splits a UTF-16 surrogate pair - half an emoji cannot be encoded, so a split one would reach the caller as two replacement characters and the parts would no longer append to the reply.")]
	public void Parts_ShouldNeverSplitASurrogatePair() {
		// Arrange
		DescribeProcessResult process = Generated(40_000, emoji: true);
		process.Methods = string.Concat(Enumerable.Repeat("😀🚀", 20_000));

		// Act
		string[] bodies = [.. AllParts(process, "full", null).Select(part => part.Body)];

		// Assert
		bodies.Length.Should().BeGreaterThan(5, because: "anti-vacuity: 80 000 emoji characters take several hard-cut parts");
		bodies.Should().OnlyContain(body => !char.IsLowSurrogate(body[0]) && !char.IsHighSurrogate(body[body.Length - 1]),
			because: "a part never starts or ends in the middle of a surrogate pair");
		string.Concat(bodies).Should().Be(Serialized(process), because: "the parts append to the reply");
	}

	[TestCase("full", null, "mode=full")]
	[TestCase("versions", null, "mode=versions")]
	[TestCase(null, "Step3", "element=Step3")]
	[Description("ENG-108230: a part number past the last part is refused with the number of parts the reply has, for every paged mode.")]
	public void BuildPagedReply_ShouldRefuseAPartPastTheLast(string mode, string element, string selector) {
		// Arrange
		DescribeProcessResult process = Generated(300_000);
		process.Elements[3].Parameters[0].Value = new string('v', 40_000);
		int parts = AllParts(process, mode, element).Length;

		// Act
		DescribeProcessCommand.DescribeReply reply =
			DescribeProcessCommand.BuildPagedReply(process, mode, element, parts + 1, Call, out string refusal);

		// Assert
		parts.Should().BeGreaterThan(1, because: "anti-vacuity: the request must be a paged one");
		reply.Should().BeNull(because: "there is no such part");
		refusal.Should().Be($"part {parts + 1} is out of range: this reply ({selector}) has {parts} parts; pass part "
			+ $"from 1 to {parts}.", because: "the refusal says how many parts there are");
	}

	[Test]
	[Description("ENG-108230: part pages the reply of the mode it is sent with. mode=summary - explicit, or the default of a graph over the line - fits one reply, so part=1 returns it and part=2 is refused with the mode that does page the graph; a part number below 1 is refused before anything is read.")]
	public void Part_ShouldApplyToTheModeItIsSentWith() {
		// Arrange
		DescribeProcessResult process = Generated(120_000);
		IProcessDescriber describer = Substitute.For<IProcessDescriber>();
		ILogger logger = Substitute.For<ILogger>();
		DescribeProcessCommand command = new(describer, logger);

		// Act
		DescribeProcessCommand.DescribeReply summaryPartOne =
			DescribeProcessCommand.BuildPagedReply(process, "summary", null, 1, Call, out string partOneRefusal);
		DescribeProcessCommand.BuildPagedReply(process, "summary", null, 2, Call, out string summaryRefusal);
		DescribeProcessCommand.BuildPagedReply(process, null, null, 2, Call, out string defaultRefusal);
		int exitCode = command.Execute(new DescribeProcessOptions {
			Environment = "dev", ProcessName = "UsrGenerated", Mode = "full", Part = 0
		});

		// Assert
		partOneRefusal.Should().BeNull(because: "part=1 of a reply that fits is that reply");
		JsonNode.Parse(summaryPartOne.Body)!["mode"]!.GetValue<string>().Should().Be("summary",
			because: "part does not change the mode");
		summaryRefusal.Should().StartWith("part 2 is out of range: this reply (mode=summary) fits one reply")
			.And.Contain("mode=full part=<n>", because: "the summary has one part, and the refusal names what pages the graph");
		defaultRefusal.Should().Be(summaryRefusal,
			because: "without a mode a graph over the line is the summary, so part=2 of it is refused the same way");
		exitCode.Should().Be(1, because: "part 0 does not exist");
		describer.DidNotReceiveWithAnyArgs().Describe(default, default);
		logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("part 0 is out of range")));
	}

	[TestCase("full")]
	[TestCase("FULL")]
	[TestCase("element")]
	[TestCase(null)]
	[Description("ENG-108230: element=<name> together with mode=full is accepted and returns that element in full - agents send the pair, and refusing it cost four wasted calls in CAADT build 16385358 - exactly as element=<name> alone or with mode=element does.")]
	public void Element_ShouldBeAccepted_WithModeFull(string mode) {
		// Arrange
		DescribeProcessResult process = Generated(40_000);
		string alone = DescribeProcessCommand.BuildReply(process, null, "Step5", out _);

		// Act
		string validation = DescribeProcessCommand.ValidateMode(mode, "Step5");
		string reply = DescribeProcessCommand.BuildReply(process, mode, "Step5", out string refusal);

		// Assert
		validation.Should().BeNull(because: "the pair names one unambiguous reply: that element, in full");
		refusal.Should().BeNull(because: "the pair is answerable");
		reply.Should().Be(alone, because: "element wins: the reply is the element view whatever full-ish mode rides along");
		JsonNode.Parse(reply)!["mode"]!.GetValue<string>().Should().Be("element", because: "the reply names its mode");
	}

	[Test]
	[Description("ENG-108230: the marker's checksum is a hash of the exact reply text, so it changes when anything in the reply does - an element moved on the diagram included, which the process content checksum ignores by design. Two parts of two different texts therefore never carry the same checksum, and a reader that compares them does not append slices of different replies.")]
	public void MarkerChecksum_ShouldChange_WhenOnlyTheLayoutChanges() {
		// Arrange
		DescribeProcessResult before = Generated(60_000);
		DescribeProcessResult after = Generated(60_000);
		after.Elements[20].Position = "700;360";

		// Act
		DescribeProcessCommand.DescribeReply first =
			DescribeProcessCommand.BuildPagedReply(before, "full", null, 1, Call, out _);
		DescribeProcessCommand.DescribeReply second =
			DescribeProcessCommand.BuildPagedReply(after, "full", null, 2, Call, out _);
		string Checksum(string marker) => Regex.Match(marker, @"checksum ([0-9a-f]{12})\)").Groups[1].Value;

		// Assert
		ProcessDigest.Checksum(after).Should().Be(ProcessDigest.Checksum(before),
			because: "anti-vacuity: the process content checksum ignores the diagram layout");
		Checksum(first.Marker).Should().Be(DescribeProcessCommand.ReplyChecksum(Serialized(before)),
			because: "the marker carries the checksum of the reply text the part was cut from");
		Checksum(second.Marker).Should().NotBe(Checksum(first.Marker),
			because: "a moved element shifts every cut after it, so the parts of the two reads must not look alike");
	}

	[Test]
	[Description("ENG-108230: messages written beside the reply count against the inline line. With room reserved for an argument-alias warning, every part together with that warning is within the line, the parts still append to the reply, and a default reply that fits only without the warning is answered with the summary instead of being paged.")]
	public void Parts_ShouldLeaveRoomForMessagesWrittenBesideTheReply() {
		// Arrange
		DescribeProcessResult process = Generated(120_000);
		const string warning = "Argument 'processName' was accepted as 'process-name'; use 'process-name' in future calls.";
		int reserved = (int)(McpResultSize.OfCommandReply(warning, string.Empty) - McpResultSize.OfCommandReply(string.Empty));
		DescribeProcessResult atTheLine = Generated(1_000);
		while (ProcessReplyPager.FitsUnmarked("{\"mode\":\"full\"," + Serialized(atTheLine)[1..], reserved)) {
			atTheLine.Methods += "x";
		}
		atTheLine.Methods = atTheLine.Methods[..^1] + new string('x', reserved / 2);

		// Act
		DescribeProcessCommand.DescribeReply first =
			DescribeProcessCommand.BuildPagedReply(process, "full", null, null, Call, out _, reserved);
		DescribeProcessCommand.DescribeReply[] parts = [first, .. Enumerable.Range(2, first.Parts - 1).Select(part =>
			DescribeProcessCommand.BuildPagedReply(process, "full", null, part, Call, out _, reserved))];
		DescribeProcessCommand.DescribeReply withoutWarning =
			DescribeProcessCommand.BuildPagedReply(atTheLine, null, null, null, Call, out _);
		DescribeProcessCommand.DescribeReply withWarning =
			DescribeProcessCommand.BuildPagedReply(atTheLine, null, null, null, Call, out _, reserved);

		// Assert
		reserved.Should().BeGreaterThan(80, because: "anti-vacuity: the warning takes real room in the reply");
		parts.Select(part => McpResultSize.OfCommandReply(warning, part.Marker, part.Body)).Should()
			.OnlyContain(bytes => bytes <= ProcessDigest.AutoSummaryThresholdBytes,
				because: "the reply the agent reads holds the warning, the marker and the slice, and all of it is "
					+ "within the inline line");
		string.Concat(parts.Select(part => part.Body)).Should().Be(Serialized(process),
			because: "reserving room moves the cuts, not the text");
		JsonNode.Parse(withoutWarning.Body)!["mode"]!.GetValue<string>().Should().Be("full",
			because: "anti-vacuity: this graph fits one reply when nothing is written beside it");
		JsonNode.Parse(withWarning.Body)!["mode"]!.GetValue<string>().Should().Be("summary",
			because: "a default reply is never paged: when the warning leaves the graph no room it is the summary");
		withWarning.Parts.Should().Be(1, because: "the summary fits one reply");
	}

	[Test]
	[Description("ENG-108230: on a credential-passthrough request the MCP boundary scrubs every message on its own. The command therefore scrubs the whole reply BEFORE it is cut, so every slice is already clean - scrubbing it again changes nothing, the parts append to the scrubbed reply, and a URL lying across two parts cannot reach the caller in two unredacted halves.")]
	public void Parts_ShouldBeCutFromTheScrubbedReply_OnAPassthroughRequest() {
		// Arrange
		DescribeProcessResult process = Generated(60_000);
		foreach (DescribedElement element in process.Elements) {
			element.Parameters[0].Value = $"https://user:secret@internal-host.example.com:8443/api/{element.Name}?token=abc";
		}
		string scrubbed = SensitiveErrorTextRedactor.Redact(Serialized(process));

		// Act
		DescribeProcessCommand.DescribeReply first =
			DescribeProcessCommand.BuildPagedReply(process, "full", null, null, Call, out _, redact: true);
		DescribeProcessCommand.DescribeReply[] parts = [first, .. Enumerable.Range(2, first.Parts - 1).Select(part =>
			DescribeProcessCommand.BuildPagedReply(process, "full", null, part, Call, out _, redact: true))];

		// Assert
		scrubbed.Should().NotContain("internal-host.example.com",
			because: "anti-vacuity: the redactor does scrub the URLs this graph carries");
		parts.Length.Should().BeGreaterThan(1, because: "anti-vacuity: the scrubbed reply is still over the line");
		string.Concat(parts.Select(part => part.Body)).Should().Be(scrubbed,
			because: "the parts are cut from the scrubbed reply");
		parts.Should().OnlyContain(part => SensitiveErrorTextRedactor.Redact(part.Body) == part.Body,
			because: "the boundary's own pass over each slice must change nothing, or the slices would no longer append "
				+ "to the reply the marker describes");
		first.Marker.Should().Contain($"({scrubbed.Length} chars in all, checksum "
			+ $"{DescribeProcessCommand.ReplyChecksum(scrubbed)})",
			because: "the marker describes the text that ships");
	}

	[TestCase("My process", "process-caption=\"My process\"")]
	[TestCase("My \"VIP\" process", "process-caption=\"My \\\"VIP\\\" process\"")]
	[TestCase("Plain", "process-caption=Plain")]
	[Description("ENG-108230: the next call a marker spells quotes a value that holds whitespace or a quote and escapes the quotes inside it, so a caption such as My \"VIP\" process is copied into the next call whole.")]
	public void CallSpelling_ShouldQuoteAndEscapeAValueWithSpacesOrQuotes(string caption, string expected) {
		// Arrange
		DescribeProcessOptions options = new() { Environment = "dev", ProcessCaption = caption, Culture = "uk-UA" };

		// Act
		string call = DescribeProcessCommand.CallSpelling(options);

		// Assert
		call.Should().Be($"describe-business-process environment-name=dev {expected} culture=uk-UA",
			because: "the marker's next call names the tool, the environment, the identity that was used and a "
				+ "culture other than the default");
	}

	[Test]
	[Description("ENG-108230 review: on a credential-passthrough call there is no environment-name, so the next call a marker spells cannot run as written. The marker then says the call takes the same connection arguments as this one - and carries none of them: no URI, login or password - while a call that named an environment is spelled exactly as before.")]
	public void Marker_ShouldSayToReuseTheConnectionArguments_WhenTheCallNamedNoEnvironment() {
		// Arrange
		DescribeProcessResult process = Generated(60_000);
		IProcessDescriber describer = Substitute.For<IProcessDescriber>();
		describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(_ => (ErrorOr<DescribeProcessResult>)Generated(60_000));
		ILogger logger = Substitute.For<ILogger>();
		List<string> infos = [];
		logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => infos.Add(call.Arg<string>()));
		DescribeProcessCommand command = new(describer, logger);

		// Act
		command.Execute(new DescribeProcessOptions {
			Uri = "https://tenant.example.com", Login = "Supervisor", Password = "s3cret-value",
			ProcessName = "UsrGenerated", Mode = "full"
		});
		string passthroughMarker = infos[0];
		long firstReplyBytes = McpResultSize.OfCommandReply(infos[0], infos[1]);
		int parts = int.Parse(MarkerPattern.Match(passthroughMarker).Groups[2].Value,
			System.Globalization.CultureInfo.InvariantCulture);
		infos.Clear();
		command.Execute(new DescribeProcessOptions {
			Uri = "https://tenant.example.com", Login = "Supervisor", Password = "s3cret-value",
			ProcessName = "UsrGenerated", Mode = "full", Part = parts
		});
		string lastMarker = infos[0];
		string namedMarker = DescribeProcessCommand.BuildPagedReply(process, "full", null, null, Call, out _).Marker;

		// Assert
		passthroughMarker.Should().Contain(
			"Next call: describe-business-process process-name=UsrGenerated mode=full part=2, with the same connection "
			+ "arguments as this call.",
			because: "without an environment name the spelled call says where its connection arguments come from");
		passthroughMarker.Should().NotContain("tenant.example.com").And.NotContain("Supervisor")
			.And.NotContain("s3cret-value", because: "the marker never repeats a URI or a credential");
		lastMarker.Should().Contain("This is the last part.").And.NotContain("connection arguments",
			because: "the last part spells no next call, so it has nothing to qualify");
		namedMarker.Should().Contain($"Next call: {Call} mode=full part=2. ",
			because: "a call that named its environment is runnable as spelled and is spelled as before");
		firstReplyBytes.Should().BeLessThanOrEqualTo(ProcessDigest.AutoSummaryThresholdBytes,
			because: "the longer marker is the one the part was cut with room for");
	}

	[Test]
	[Description("ENG-108230 through the command: a paged reply is written as TWO info messages - the PART k/N marker first, the slice second, so the slice stays the exact reply text - the marker spells the next call with the environment and the identity the caller used (a caption with spaces quoted), following the markers part by part rebuilds the graph, and the summary's fullParts is the number of parts mode=full then serves.")]
	public void Execute_ShouldWriteTheMarkerFirst_ThenTheSlice_AndSpellTheNextCall() {
		// Arrange
		DescribeProcessResult process = Generated(60_000);
		IProcessDescriber describer = Substitute.For<IProcessDescriber>();
		describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(_ => (ErrorOr<DescribeProcessResult>)Generated(60_000));
		ILogger logger = Substitute.For<ILogger>();
		List<string> infos = [];
		logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => infos.Add(call.Arg<string>()));
		DescribeProcessCommand command = new(describer, logger);
		List<string> Run(string mode, int? part) {
			infos.Clear();
			command.Execute(new DescribeProcessOptions {
				Environment = "dev", ProcessCaption = "Generated process", Mode = mode, Part = part
			}).Should().Be(0, because: $"mode={mode} part={part} is answerable");
			return [.. infos];
		}

		// Act
		List<string> summary = Run(null, null);
		List<string> first = Run("full", null);
		int parts = int.Parse(MarkerPattern.Match(first[0]).Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
		List<List<string>> all = [first, .. Enumerable.Range(2, parts - 1).Select(part => Run("full", part))];

		// Assert
		summary.Should().ContainSingle(because: "a reply that fits is one message");
		JsonNode.Parse(summary[0])!["mode"]!.GetValue<string>().Should().Be("summary",
			because: "without a mode a graph over the line is still answered with the summary");
		JsonNode.Parse(summary[0])!["fullParts"]!.GetValue<int>().Should().Be(parts,
			because: "the summary names the number of parts mode=full serves for the same call");
		all.Should().OnlyContain(messages => messages.Count == 2,
			because: "a paged reply is the marker and the slice, as separate messages");
		first[0].Should().StartWith($"PART 1/{parts} of mode=full: ").And.Contain(
			"Next call: describe-business-process environment-name=dev process-caption=\"Generated process\" mode=full part=2.",
			because: "the marker is the first message and spells the exact next call");
		all.Should().OnlyContain(messages => McpResultSize.OfCommandReply(messages[0], messages[1])
				<= ProcessDigest.AutoSummaryThresholdBytes,
			because: "the reply the agent reads - both messages - is within the inline line");
		string.Concat(all.Select(messages => messages[1])).Should().Be(Serialized(process),
			because: "the slices appended in order are the whole graph");
	}
}
