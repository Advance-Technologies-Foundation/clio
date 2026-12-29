using System.Collections.Generic;
using System.Linq;
using Clio.Command.ProcessModel;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// Covers the two warnings a process-parameter mapping earns (ENG-103081). A <c>targetProcessParameter</c> mapping
/// is a BINDING the parameter is read through, not an assignment made when a branch runs: a second binding of the
/// same parameter silently replaces the first, and in a multi-start process a binding to one branch's element reads
/// the default on a run started from another start. Measured on a stand; these tests pin the pure analysis, and in
/// particular that it stays silent where the binding works, so the warning cannot teach a caller to ignore it.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public class ProcessParameterBindingWarningsTests {

	#region Fields: Private

	// The ENG-103081 scenario: two signal starts on one object, each followed by its own read of the triggering record,
	// both branches joining into one consumer.
	private const string TwoStartElements = """
		"elements":[
			{"name":"SigA","type":"signalStart","signal":{"entity":"Contact","on":"added"}},
			{"name":"SigB","type":"signalStart","signal":{"entity":"Contact","on":"modified"}},
			{"name":"ReadA","type":"readData"},{"name":"ReadB","type":"readData"},
			{"name":"Join","type":"formulaTask"},{"name":"End1","type":"endEvent"}],
		"flows":[
			{"source":"SigA","target":"ReadA"},{"source":"SigB","target":"ReadB"},
			{"source":"ReadA","target":"Join"},{"source":"ReadB","target":"Join"},
			{"source":"Join","target":"End1"}]
		""";

	private const string ReadAName =
		"""{"targetProcessParameter":"PName","sourceElement":"ReadA","sourceElementParameter":"ResultEntity","sourceColumn":"Name"}""";

	private const string ReadBName =
		"""{"targetProcessParameter":"PName","sourceElement":"ReadB","sourceElementParameter":"ResultEntity","sourceColumn":"Name"}""";

	#endregion

	#region Methods: Private

	private static string Descriptor(string elementsAndFlows, params string[] mappings) =>
		$$"""{"name":"UsrProc",{{elementsAndFlows}},"mappings":[{{string.Join(",", mappings)}}]}""";

	private static DescribedSignal NamedSignal(string name) => name is null ? null : new DescribedSignal { Name = name };

	private static DescribeProcessResult TwoStartProcess(params DescribedParameter[] parameters) =>
		new() {
			Elements = [
				new DescribedElement {
					Name = "SigA", Uid = "a0000000-0000-0000-0000-000000000001", Type = "ProcessSchemaStartSignalEvent",
					BuildType = "signalstart", Signal = new DescribedSignal { Entity = "Contact", On = "added" }
				},
				new DescribedElement {
					Name = "SigB", Uid = "a0000000-0000-0000-0000-000000000002", Type = "ProcessSchemaStartSignalEvent",
					BuildType = "signalstart", Signal = new DescribedSignal { Entity = "Contact", On = "modified" }
				},
				new DescribedElement {
					Name = "ReadA", Uid = "a0000000-0000-0000-0000-000000000003", Type = "ProcessSchemaUserTask",
					BuildType = "readdata",
					Parameters = [new DescribedParameter { Name = "ResultCount", UId = "b0000000-0000-0000-0000-000000000003" }]
				},
				new DescribedElement { Name = "ReadB", Uid = "a0000000-0000-0000-0000-000000000004", Type = "ProcessSchemaUserTask", BuildType = "readdata" },
				new DescribedElement { Name = "Join", Uid = "a0000000-0000-0000-0000-000000000005", Type = "ProcessSchemaFormulaTask", BuildType = "formulatask" }
			],
			Flows = [
				new DescribedFlow { Source = "SigA", Target = "ReadA" },
				new DescribedFlow { Source = "SigB", Target = "ReadB" },
				new DescribedFlow { Source = "ReadA", Target = "Join" },
				new DescribedFlow { Source = "ReadB", Target = "Join" }
			],
			Parameters = [.. parameters]
		};

	private static string AddMapping(string mapping) => $$"""{"op":"addMapping","mapping":{{mapping}}}""";

	// Two signal starts lead to ReadA; ReadB stands only behind the element that receives a message.
	private static DescribeProcessResult MessageBranchProcess(string receiverType, string message) {
		DescribedIntermediateEventName name = new() { Name = message };
		bool isStart = receiverType == "messagestart";
		DescribeProcessResult process = TwoStartProcess();
		process.Elements.Add(new DescribedElement {
			Name = "Receiver", BuildType = receiverType,
			Type = isStart ? "ProcessSchemaStartMessageEvent" : "ProcessSchemaIntermediateCatchMessageEvent",
			MessageStart = isStart ? name : null, MessageWait = isStart ? null : name
		});
		process.Flows = [
			new DescribedFlow { Source = "SigA", Target = "ReadA" },
			new DescribedFlow { Source = "SigB", Target = "ReadA" },
			new DescribedFlow { Source = "Receiver", Target = "ReadB" }
		];
		return process;
	}

	private static void AssertMissedByBothStarts(IReadOnlyList<string> warnings, bool missed) {
		if (missed) {
			warnings.Should().ContainSingle(w => w.Contains("started by 'SigA', 'SigB' does not reach"),
				because: "nothing in either run sends the message that leads to ReadB");
			return;
		}
		warnings.Should().BeEmpty(because: "the message is sent in the run of either start, and it leads to ReadB");
	}

	// mergeFrom covers only signal starts on one object, so a remedy that named it alone would leave a process with
	// a timer start, starts on two objects or gateway branches no remedy at all; the Formula per branch stays, after
	// the merge and conditioned on the cases the merge cannot take. The merge names a NEW parameter - the server
	// refuses mergeFrom on one that already takes a value - and the Formula names the warned parameter itself.
	private static bool RecommendsMergeFirst(string warning, string parameter) {
		int merge = warning.IndexOf("give a NEW Guid parameter mergeFrom [", System.StringComparison.Ordinal);
		int readInstead = warning.IndexOf("filter ONE shared chain by it (for example one Read data), and bind "
			+ $"'{parameter}' once to that chain's output", System.StringComparison.Ordinal);
		int fallback = warning.IndexOf("Otherwise (signal starts on different objects, a named signal start, a timer "
			+ "start, gateway branches)", System.StringComparison.Ordinal);
		int formula = warning.IndexOf($"formula.resultProcessParameter is '{parameter}'", System.StringComparison.Ordinal);
		return merge >= 0 && readInstead > merge
			&& warning.Contains("process-multi-start", System.StringComparison.Ordinal)
			&& fallback > readInstead && formula > fallback
			&& warning.Contains("name=process-parameters", System.StringComparison.Ordinal);
	}

	// Where mergeFrom cannot apply the remedy must not name it at all - the server would refuse the merge - and the
	// Formula must name the parameter it sets.
	private static bool RecommendsOnlyAFormula(string warning, string parameter) =>
		!warning.Contains("mergeFrom", System.StringComparison.Ordinal)
		&& !warning.Contains("process-multi-start", System.StringComparison.Ordinal)
		&& warning.Contains($"a formulaTask on each branch whose formula.resultProcessParameter is '{parameter}'",
			System.StringComparison.Ordinal);

	#endregion

	#region Methods: ForDescriptor

	[Test]
	[Description("Two mappings onto one process parameter in a build warn once, naming both sources and the one that is saved (the last listed, measured), and - the starts being signal starts on one object - point first at a NEW parameter with mergeFrom (ENG-103990), naming a formulaTask per branch that sets PName only for branches mergeFrom cannot merge. This is the ENG-103081 scenario: the build used to succeed in silence and the shared parameter read empty on the run.")]
	public void ForDescriptor_ShouldWarn_WhenTwoMappingsBindTheSameProcessParameter() {
		// Arrange
		string descriptor = Descriptor(TwoStartElements, ReadAName, ReadBName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().ContainSingle(w => w.Contains("binds process parameter 'PName' 2 times"),
			because: "a second binding of one parameter silently replaces the first");
		warnings.Should().Contain(w => w.Contains("only the last one listed (ReadB.ResultEntity.Name) is saved")
				&& RecommendsMergeFirst(w, "PName"),
			because: "the caller must learn which binding survived and that merging the starts is the remedy");
	}

	[Test]
	[Description("In a process with two starts, a binding whose source element only one start reaches warns, naming the start whose runs read the default. The surviving binding of the ENG-103081 scenario is exactly this: ReadB never runs on a SigA run.")]
	public void ForDescriptor_ShouldWarn_WhenSomeStartDoesNotReachTheSourceElement() {
		// Arrange
		string descriptor = Descriptor(TwoStartElements, ReadAName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().ContainSingle(because: "one binding, one start that bypasses its source");
		warnings[0].Should().Contain("started by 'SigB' does not reach",
			because: "the warning has to name the start whose runs read the default value");
		warnings[0].Should().NotContain("'SigA'",
			because: "the start that does reach the element is not a problem and must not be named as one");
		RecommendsMergeFirst(warnings[0], "PName").Should().BeTrue(
			because: "with two signal starts on one object the remedy recommends a new mergeFrom parameter first and keeps "
				+ "a Formula per branch only for branches it cannot merge (ENG-103990 D7, review of clio#1899)");
	}

	[Test]
	[Description("A single mapping of a single-start process raises no warning, even though its source element runs after the start: that is the supported 'expose an element output as a process output' pattern, measured to read the element's value once it ran, so warning there would be false.")]
	public void ForDescriptor_ShouldNotWarn_ForOneBindingInASingleStartProcess() {
		// Arrange
		const string singleStart = """
			"elements":[{"name":"Start1","type":"startEvent"},{"name":"ReadA","type":"readData"},{"name":"End1","type":"endEvent"}],
			"flows":[{"source":"Start1","target":"ReadA"},{"source":"ReadA","target":"End1"}]
			""";
		string descriptor = Descriptor(singleStart, ReadAName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().BeEmpty(because: "the binding reads correctly once the element ran; a warning would be false");
	}

	[TestCase("timerWait")]
	[TestCase("signalWait")]
	[TestCase("messageWait")]
	[TestCase("signalThrow")]
	[TestCase("messageThrow")]
	[Description("An intermediate event built by its token is not a start: a single-start process with a wait or a throw between the start and the read keeps one start, so its lone binding raises no warning.")]
	public void ForDescriptor_ShouldNotCountAnIntermediateEventAsAStart(string token) {
		// Arrange
		string elementsAndFlows = $$"""
			"elements":[{"name":"Start1","type":"startEvent"},{"name":"Event1","type":"{{token}}"},{"name":"ReadA","type":"readData"},{"name":"End1","type":"endEvent"}],
			"flows":[{"source":"Start1","target":"Event1"},{"source":"Event1","target":"ReadA"},{"source":"ReadA","target":"End1"}]
			""";
		string descriptor = Descriptor(elementsAndFlows, ReadAName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().BeEmpty(
			because: $"'{token}' pauses or notifies a running instance and never starts one, so the process keeps a single start");
	}

	[Test]
	[Description("In a multi-start process a binding whose source element sits AFTER the join - so every start reaches it - raises no warning: the value exists on every run that reads it after that element.")]
	public void ForDescriptor_ShouldNotWarn_WhenEveryStartReachesTheSourceElement() {
		// Arrange
		string descriptor = Descriptor(TwoStartElements,
			"""{"targetProcessParameter":"PTitle","sourceElement":"Join","sourceElementParameter":"Result"}""");

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().BeEmpty(because: "both starts reach the element, so neither run reads a value that cannot exist");
	}

	[Test]
	[Description("Mappings onto ELEMENT inputs and non-element sources available from the start (a value, another process parameter) raise no warning: neither the duplicate rule nor the reachability rule concerns them.")]
	public void ForDescriptor_ShouldNotWarn_ForElementInputsOrSourcesAvailableAtStart() {
		// Arrange
		string descriptor = Descriptor(TwoStartElements,
			"""{"elementName":"Join","elementParameter":"Body","value":"x"}""",
			"""{"elementName":"Join","elementParameter":"Body","value":"y"}""",
			"""{"targetProcessParameter":"PName","processParameter":"PInput"}""",
			"""{"targetProcessParameter":"PCount","value":3}""");

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().BeEmpty(because: "only a process parameter bound twice, or bound to an element some start skips, is a hazard");
	}

	[Test]
	[Description("An unparseable descriptor yields no warning rather than an exception: the analysis runs after a build that already succeeded, and must not turn it into a reported failure.")]
	public void ForDescriptor_ShouldReturnNothing_WhenTheDescriptorIsNotJson() {
		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor("{not json");

		// Assert
		warnings.Should().BeEmpty(because: "a post-success analysis must be tolerant of any payload");
	}

	[Test]
	[Description("The unreached-start warning stays quiet for a start whose path assigns the parameter with a Formula: that assignment wins over the binding (measured), so after the caller applied the remedy the warning recommends, warning again would be false.")]
	public void ForDescriptor_ShouldNotWarn_WhenTheOtherStartAssignsTheParameterWithAFormula() {
		// Arrange
		const string withFormulaOnB = """
			"elements":[
				{"name":"SigA","type":"signalStart"},{"name":"SigB","type":"signalStart"},
				{"name":"ReadA","type":"readData"},{"name":"ReadB","type":"readData"},
				{"name":"SetFromB","type":"formulaTask","formula":{"body":"1","resultProcessParameter":"PName"}},
				{"name":"Join","type":"formulaTask"}],
			"flows":[
				{"source":"SigA","target":"ReadA"},{"source":"SigB","target":"ReadB"},
				{"source":"ReadB","target":"SetFromB"},
				{"source":"ReadA","target":"Join"},{"source":"SetFromB","target":"Join"}]
			""";
		string descriptor = Descriptor(withFormulaOnB, ReadAName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().BeEmpty(because: "the SigB run sets PName in its own Formula, so its value exists there");
	}

	[Test]
	[Description("A single-start process whose gateway arms each bind the same parameter warns with the Formula remedy only, naming the parameter it sets: mergeFrom needs at least two signal starts, so the server would refuse the merge a remedy pointed at (review of clio#1899).")]
	public void ForDescriptor_ShouldRecommendOnlyAFormula_WhenTheGatewayArmsOfOneStartBindOneParameter() {
		// Arrange
		const string gatewayArms = """
			"elements":[
				{"name":"Start1","type":"startEvent"},{"name":"Gate","type":"exclusiveGateway"},
				{"name":"ReadA","type":"readData"},{"name":"ReadB","type":"readData"},
				{"name":"Join","type":"formulaTask"},{"name":"End1","type":"endEvent"}],
			"flows":[
				{"source":"Start1","target":"Gate"},{"source":"Gate","target":"ReadA"},{"source":"Gate","target":"ReadB"},
				{"source":"ReadA","target":"Join"},{"source":"ReadB","target":"Join"},{"source":"Join","target":"End1"}]
			""";
		string descriptor = Descriptor(gatewayArms, ReadAName, ReadBName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().ContainSingle(because: "the two arms bind one parameter, and a single start reaches every element");
		RecommendsOnlyAFormula(warnings[0], "PName").Should().BeTrue(
			because: "one start leaves nothing to merge, so the remedy is a Formula per branch setting PName by name");
		warnings[0].Should().Contain("get-guidance name=process-parameters",
			because: "the Formula rule is owned by the process-parameters guide");
	}

	[TestCase("""{"name":"SigA","type":"signalStart","signal":{"entity":"Contact","on":"added"}},{"name":"SigB","type":"signalStart","signal":{"entity":"Account","on":"added"}}""",
		TestName = "ForDescriptor_ShouldRecommendOnlyAFormula_WhenTheSignalStartsAreOnDifferentObjects")]
	[TestCase("""{"name":"SigA","type":"signalStart","signal":{"entity":"Contact","on":"added"}},{"name":"SigB","type":"startEventTimer"}""",
		TestName = "ForDescriptor_ShouldRecommendOnlyAFormula_WhenOneStartIsATimer")]
	[TestCase("""{"name":"SigA","type":"signalStart","signal":{"entity":"Contact","on":"added"}},{"name":"SigB","type":"timerStart","timer":{"schedule":"day"}}""",
		TestName = "ForDescriptor_ShouldRecommendOnlyAFormula_WhenOneStartIsATimerStartBuildToken")]
	[Description("Two starts mergeFrom cannot merge - signal starts on different objects, or a signal start beside a timer start - earn the unreached warning with the Formula remedy only: naming mergeFrom there would send the caller to a merge the server refuses.")]
	public void ForDescriptor_ShouldRecommendOnlyAFormula_WhenTheStartsCannotBeMerged(string starts) {
		// Arrange
		string elements = $$"""
			"elements":[
				{{starts}},
				{"name":"ReadA","type":"readData"},{"name":"ReadB","type":"readData"},
				{"name":"Join","type":"formulaTask"}],
			"flows":[
				{"source":"SigA","target":"ReadA"},{"source":"SigB","target":"ReadB"},
				{"source":"ReadA","target":"Join"},{"source":"ReadB","target":"Join"}]
			""";
		string descriptor = Descriptor(elements, ReadAName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().ContainSingle(w => w.Contains("started by 'SigB' does not reach"),
			because: "the SigB run never executes ReadA, whatever kind of start SigB is");
		RecommendsOnlyAFormula(warnings[0], "PName").Should().BeTrue(
			because: "mergeFrom merges only signal starts on one object, so a Formula per branch is the remedy here");
	}

	[TestCase(null)]
	[TestCase("UsrRequestApproved")]
	[Description("On the modify path a named signal start is described with the signal's name, or without a signal block by an older server. The server refuses to merge such starts, so two of them earn the Formula remedy only - not the merge the server would refuse.")]
	public void ForOperations_ShouldRecommendOnlyAFormula_WhenTheSignalStartsAreNotRecordSignals(string signalName) {
		// Arrange
		DescribeProcessResult after = TwoStartProcess();
		after.Elements[0].Signal = NamedSignal(signalName);
		after.Elements[1].Signal = NamedSignal(signalName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations($"[{AddMapping(ReadAName)}]",
			null, after);

		// Assert
		warnings.Should().ContainSingle(w => w.Contains("started by 'SigB' does not reach"),
			because: "the SigB run never executes ReadA");
		RecommendsOnlyAFormula(warnings[0], "PName").Should().BeTrue(
			because: "a start that is not on an object cannot be merged, so naming mergeFrom would send the caller to a refusal");
	}

	[TestCase(null)]
	[TestCase("UsrRequestApproved")]
	[Description("One record signal start beside one named signal start is not a pair mergeFrom can merge: the named start is on no object, so the unreached warning names the Formula only. This is the graph where the named start's exclusion decides the count.")]
	public void ForOperations_ShouldRecommendOnlyAFormula_WhenARecordSignalStartSitsBesideANamedOne(string signalName) {
		// Arrange
		DescribeProcessResult after = TwoStartProcess();
		after.Elements[1].Signal = NamedSignal(signalName);

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations($"[{AddMapping(ReadAName)}]",
			null, after);

		// Assert
		string warning = warnings.Should().ContainSingle(w => w.Contains("started by 'SigB' does not reach"),
			because: "the SigB run never executes ReadA").Which;
		RecommendsOnlyAFormula(warning, "PName").Should().BeTrue(
			because: "one record start has nothing to merge with, and the named start can never be listed in mergeFrom");
	}

	[Test]
	[Description("Binding the warned parameter to the shared chain's output is the step the merge remedy asks for, and on modify it replaces a stored binding. A process that already holds a merged parameter is told the replacement may be the intended one, so a caller who has just merged is not sent to a second merged parameter; a process with no merge gets no such sentence.")]
	public void ForOperations_ShouldSayTheBindingMayBeTheMergeStep_WhenTheProcessAlreadyMerges() {
		// Arrange
		DescribedParameter stored = new() {
			Name = "PName", Source = "Script", Value = "[#...#]",
			SourceElement = "ReadA", SourceElementParameter = "ResultEntity", SourceColumn = "Name"
		};
		DescribedParameter merged = new() { Name = "RecordIdParameter", MergeFrom = ["SigA.RecordId", "SigB.RecordId"] };
		DescribeProcessResult before = TwoStartProcess(stored);
		DescribeProcessResult after = TwoStartProcess(stored, merged);

		// Act
		IReadOnlyList<string> withMerge = ProcessParameterBindingWarnings.ForOperations(
			$"[{AddMapping(ReadBName)}]", before, after);
		IReadOnlyList<string> withoutMerge = ProcessParameterBindingWarnings.ForOperations(
			$"[{AddMapping(ReadBName)}]", before, before);

		// Assert
		withMerge.Should().Contain(w => w.Contains("replaced the existing binding of process parameter 'PName'")
				&& w.Contains("this binding is the intended one: add no second merged parameter")
				&& RecommendsMergeFirst(w, "PName"),
			because: "the process already merges its starts, so the replacement may be the remedy carried out");
		withoutMerge.Should().Contain(w => w.Contains("replaced the existing binding of process parameter 'PName'"))
			.And.NotContain(w => w.Contains("add no second merged parameter"),
				because: "with no merged parameter the sentence would describe a step nobody took");
	}

	#endregion

	#region Methods: ForOperations

	[Test]
	[Description("Two addMapping operations onto one process parameter in one modify warn, the same way the build path does.")]
	public void ForOperations_ShouldWarn_WhenOneBatchBindsTheSameParameterTwice() {
		// Arrange
		string operations = $"[{AddMapping(ReadAName)},{AddMapping(ReadBName)}]";

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(operations, null, null);

		// Assert
		warnings.Should().ContainSingle(w => w.Contains("this addMapping batch binds process parameter 'PName' 2 times"),
			because: "the batch keeps only the last binding");
		RecommendsOnlyAFormula(warnings[0], "PName").Should().BeTrue(
			because: "without a read-back nothing shows the two signal starts on one object mergeFrom needs, so only the "
				+ "Formula that fits every graph can be named");
	}

	[Test]
	[Description("An addMapping onto a parameter the process already binds to a DIFFERENT source warns, naming the binding it replaced - modify has no removeMapping, so a re-map is a silent overwrite of what another branch may still rely on.")]
	public void ForOperations_ShouldWarn_WhenTheEditReplacesADifferentStoredBinding() {
		// Arrange
		DescribeProcessResult before = TwoStartProcess(new DescribedParameter {
			Name = "PName", Source = "Script", Value = "[#...#]",
			SourceElement = "ReadA", SourceElementParameter = "ResultEntity", SourceColumn = "Name"
		});

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(
			$"[{AddMapping(ReadBName)}]", before, null);

		// Assert
		warnings.Should().ContainSingle(w => w.Contains("replaced the existing binding of process parameter 'PName'")
				&& w.Contains("was ReadA.ResultEntity.Name, now ReadB.ResultEntity.Name")
				&& RecommendsMergeFirst(w, "PName"),
			because: "the caller must see which binding the edit dropped, and the one remedy every warning names");
	}

	[Test]
	[Description("Re-applying the binding a parameter already has - including a whole element output the read-back reports only as a UId meta path - and overwriting a literal default raise no warning: nothing a caller relies on is lost.")]
	public void ForOperations_ShouldNotWarn_WhenTheStoredValueIsTheSameBindingOrALiteral() {
		// Arrange
		DescribeProcessResult before = TwoStartProcess(
			new DescribedParameter {
				Name = "PCount", Source = "Script",
				Value = "[#[IsOwnerSchema:false].[IsSchema:false].[Element:{a0000000-0000-0000-0000-000000000003}]."
					+ "[Parameter:{b0000000-0000-0000-0000-000000000003}]#]",
				ValueDisplay = "Number of records"
			},
			new DescribedParameter { Name = "PLabel", Source = "ConstValue", Value = "draft" });
		string operations = "[" + AddMapping(
				"""{"targetProcessParameter":"PCount","sourceElement":"ReadA","sourceElementParameter":"ResultCount"}""")
			+ "," + AddMapping("""{"targetProcessParameter":"PLabel","value":"final"}""") + "]";

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(operations, before, null);

		// Assert
		warnings.Should().BeEmpty(because: "the same binding re-applied and a replaced literal default lose nothing");
	}

	[Test]
	[Description("Re-applying a stored binding with the element named by its UId - which the modify path accepts - is recognised as the same binding, and a stored non-element source (a formula or another process parameter) is not reported as a replaced branch binding: its read-back cannot be compared with the request, and replacing a default is ordinary.")]
	public void ForOperations_ShouldNotWarn_ForAUidNamedSameBindingOrANonElementStoredSource() {
		// Arrange
		DescribeProcessResult before = TwoStartProcess(
			new DescribedParameter {
				Name = "PName", Source = "Script", Value = "[#...#]",
				SourceElement = "ReadA", SourceElementParameter = "ResultEntity", SourceColumn = "Name"
			},
			new DescribedParameter { Name = "PCopy", Source = "Script", Value = "[#Amount#]", ValueDisplay = "Amount" });
		string operations = "[" + AddMapping("""
				{"targetProcessParameter":"PName","sourceElement":"a0000000-0000-0000-0000-000000000003",
				 "sourceElementParameter":"ResultEntity","sourceColumn":"Name"}
				""")
			+ "," + AddMapping("""{"targetProcessParameter":"PCopy","processParameter":"Amount"}""") + "]";

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(operations, before, null);

		// Assert
		warnings.Should().BeEmpty(because: "neither mapping drops a branch binding a caller relies on");
	}

	[Test]
	[Description("A binding the saved read-back no longer carries - a later operation in the same batch replaced it with a literal - earns neither the replaced nor the unreached warning: both would describe a binding that does not exist.")]
	public void ForOperations_ShouldNotWarn_WhenTheSavedParameterNoLongerCarriesTheBinding() {
		// Arrange
		DescribeProcessResult before = TwoStartProcess(new DescribedParameter {
			Name = "PName", Source = "Script", Value = "[#...#]",
			SourceElement = "ReadB", SourceElementParameter = "ResultEntity", SourceColumn = "Name"
		});
		DescribeProcessResult after = TwoStartProcess(new DescribedParameter {
			Name = "PName", Source = "ConstValue", Value = "x"
		});

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(
			$"[{AddMapping(ReadAName)}]", before, after);

		// Assert
		warnings.Should().BeEmpty(because: "the saved parameter holds a literal, not the binding the batch added");
	}

	[Test]
	[Description("On modify, reachability is judged on the SAVED graph: an added binding to one branch's element in a two-start process warns, and one to an element after the join does not.")]
	public void ForOperations_ShouldJudgeReachabilityOnTheSavedGraph() {
		// Arrange
		DescribeProcessResult after = TwoStartProcess();
		string unreached = $"[{AddMapping(ReadAName)}]";
		string reached = "[" + AddMapping(
			"""{"targetProcessParameter":"PTitle","sourceElement":"Join","sourceElementParameter":"Result"}""") + "]";

		// Act
		IReadOnlyList<string> unreachedWarnings = ProcessParameterBindingWarnings.ForOperations(unreached, null, after);
		IReadOnlyList<string> reachedWarnings = ProcessParameterBindingWarnings.ForOperations(reached, null, after);

		// Assert
		unreachedWarnings.Should().ContainSingle(w => w.Contains("started by 'SigB' does not reach"),
			because: "a SigB run never executes ReadA, so PName reads its default there");
		reachedWarnings.Should().BeEmpty(because: "both starts reach the element after the join");
	}

	[Test]
	[Description("A single addMapping onto an unbound parameter, with nothing else in the batch and a single-start read-back, raises no warning.")]
	public void ForOperations_ShouldNotWarn_ForOneNewBindingInASingleStartProcess() {
		// Arrange
		DescribeProcessResult process = new() {
			Elements = [
				new DescribedElement { Name = "Start1", Type = "ProcessSchemaStartEvent", BuildType = "startevent" },
				new DescribedElement { Name = "ReadA", Type = "ProcessSchemaUserTask", BuildType = "readdata" }
			],
			Flows = [new DescribedFlow { Source = "Start1", Target = "ReadA" }],
			Parameters = [new DescribedParameter { Name = "PName", Source = "None" }]
		};

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(
			$"[{AddMapping(ReadAName)}]", process, process);

		// Assert
		warnings.Should().BeEmpty(because: "a lone binding read after its element ran is the supported pattern");
	}

	[TestCase("timerstart", "ProcessSchemaStartTimerEvent", TestName = "ForOperations_ShouldCountADescribedTimerStartAsAStart")]
	[TestCase(null, "ProcessSchemaStartTimerEvent", TestName = "ForOperations_ShouldCountATimerStartWithNoBuildTypeAsAStart")]
	[Description("Start detection on the saved graph (TC-U-12): a described timer start (buildType timerstart) counts as a start, and so does an element the server reports with NO buildType whose runtime type is a start class, so a binding the second start does not reach still warns.")]
	public void ForOperations_ShouldCountTheSecondStart(string buildType, string runtimeType) {
		// Arrange
		DescribeProcessResult after = TwoStartProcess();
		after.Elements[1] = new DescribedElement {
			Name = "SigB", Uid = "a0000000-0000-0000-0000-000000000002", Type = runtimeType, BuildType = buildType
		};

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations($"[{AddMapping(ReadAName)}]",
			null, after);

		// Assert
		warnings.Should().ContainSingle(w => w.Contains("started by 'SigB' does not reach"),
			because: "SigB is a start event whatever token describe reports for it, and its runs never execute ReadA");
		RecommendsOnlyAFormula(warnings[0], "PName").Should().BeTrue(
			because: "mergeFrom merges signal starts only, so a timer start leaves the Formula remedy");
	}

	[TestCase("messagestart", "Go", TestName = "ForOperations_ShouldNotCountADescribedMessageStartAsAStart")]
	[TestCase(null, null, TestName = "ForOperations_ShouldNotCountAMessageStartWithNoBuildTypeAsAStart")]
	[Description("A message start begins no run, it joins one that is already going: beside one other start the process has a single way in, so a binding the message start's branch does not contain does not warn, whether or not describe gives the start a buildType.")]
	public void ForOperations_ShouldNotWarn_ForAMessageStartBesideOneStart(string buildType, string message) {
		// Arrange
		DescribeProcessResult after = TwoStartProcess();
		after.Elements[1] = new DescribedElement {
			Name = "SigB", Uid = "a0000000-0000-0000-0000-000000000002", Type = "ProcessSchemaStartMessageEvent",
			BuildType = buildType,
			MessageStart = message is null ? null : new DescribedIntermediateEventName { Name = message }
		};

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations($"[{AddMapping(ReadAName)}]",
			null, after);

		// Assert
		warnings.Should().BeEmpty(because: "no run is started by a message start, so there is no run that misses ReadA");
	}

	[TestCase("ReadA", "Order changed", null, TestName = "ForDescriptor_ShouldNotWarn_WhenTheSourceRunsBeforeTheThrow")]
	[TestCase("ReadB", "Order changed", "SigB", TestName = "ForDescriptor_ShouldReachTheMessageBranch_ThroughTheThrow")]
	[TestCase("ReadB", "order changed", "Start1|SigB", TestName = "ForDescriptor_ShouldNotReachTheMessageBranch_ThroughAThrowOfAnotherName")]
	[Description("In a build descriptor a throw leads to the message start of exactly its name, in the same run: the start on the throw's path reaches the source on the message branch, another start does not, and a name that differs in letter case leads nowhere. No warning ever says that a run was started by the message start.")]
	public void ForDescriptor_ShouldFollowAMessageToItsStart(string source, string startMessage, string missedStarts) {
		// Arrange
		string secondStart = missedStarts is null ? string.Empty
			: """{"name":"SigB","type":"signalStart","signal":{"entity":"Contact","on":"added"}},""";
		string descriptor = $$"""
			{"elements":[{"name":"Start1","type":"startEvent"},{{secondStart}}
				{"name":"ReadA","type":"readData"},
				{"name":"Throw1","type":"messageThrow","messageThrow":{"name":"Order changed"} },
				{"name":"MsgStart","type":"messageStart","messageStart":{"name":"{{startMessage}}" } },
				{"name":"ReadB","type":"readData"},{"name":"Join","type":"parallelGateway"},{"name":"End1","type":"endEvent"}],
			"flows":[{"source":"Start1","target":"ReadA"},{"source":"ReadA","target":"Throw1"},
				{"source":"Throw1","target":"Join"},{"source":"MsgStart","target":"ReadB"},
				{"source":"ReadB","target":"Join"},{"source":"Join","target":"End1"}],
			"mappings":[{"targetProcessParameter":"PName","sourceElement":"{{source}}",
				"sourceElementParameter":"ResultEntity","sourceColumn":"Name"}]}
			""";

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		warnings.Should().NotContain(w => w.Contains("'MsgStart'"),
			because: "a message start begins no run, so no run is 'started by' it");
		if (missedStarts is null) {
			warnings.Should().BeEmpty(because: "the only start of a run reaches the source");
			return;
		}
		string expected = string.Join(", ", missedStarts.Split('|').Select(start => $"'{start}'"));
		warnings.Should().ContainSingle(w => w.Contains($"started by {expected} does not reach"),
			because: "exactly the starts whose runs never get to the message branch miss the source");
	}

	[TestCase("Order changed", TestName = "ForDescriptor_ShouldReachTheMessageWait_ThroughTheThrow")]
	[TestCase("order changed", TestName = "ForDescriptor_ShouldNotReachTheMessageWait_ThroughAThrowOfAnotherName")]
	[Description("In a build descriptor a throw leads to the message wait of exactly its name: the start on the throw's path reaches the source behind the wait, and with a name that differs in letter case only the start on the wait's own path does.")]
	public void ForDescriptor_ShouldFollowAMessageToItsWait(string waitMessage) {
		// Arrange
		string descriptor = $$"""
			{"elements":[{"name":"SigA","type":"signalStart","signal":{"entity":"Contact","on":"added"} },
				{"name":"SigB","type":"signalStart","signal":{"entity":"Contact","on":"modified"} },
				{"name":"Throw1","type":"messageThrow","messageThrow":{"name":"Order changed"} },
				{"name":"Wait1","type":"messageWait","messageWait":{"name":"{{waitMessage}}" } },
				{"name":"ReadB","type":"readData"}],
			"flows":[{"source":"SigA","target":"Throw1"},{"source":"SigB","target":"Wait1"},
				{"source":"Wait1","target":"ReadB"}],
			"mappings":[{{ReadBName}}]}
			""";

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForDescriptor(descriptor);

		// Assert
		if (waitMessage == "Order changed") {
			warnings.Should().BeEmpty(because: "the throw on SigA's path continues the wait that leads to ReadB");
			return;
		}
		warnings.Should().ContainSingle(w => w.Contains("started by 'SigA' does not reach"),
			because: "the throw continues no wait of another name, so only SigB's own path leads to ReadB");
	}

	[TestCase("messagestart", "Order changed", false, TestName = "ForOperations_ShouldReachTheMessageStart_ThroughTheThrow")]
	[TestCase("messagewait", "Order changed", false, TestName = "ForOperations_ShouldReachTheMessageWait_ThroughTheThrow")]
	[TestCase("messagestart", "order changed", true, TestName = "ForOperations_ShouldNotReachTheMessageStart_ThroughAThrowOfAnotherName")]
	[TestCase("messagewait", "order changed", true, TestName = "ForOperations_ShouldNotReachTheMessageWait_ThroughAThrowOfAnotherName")]
	[Description("On the saved graph a throw leads to the message start and to the message wait of exactly its name, so both starts on the throw's path reach the source behind it; a name that differs in letter case leads nowhere.")]
	public void ForOperations_ShouldFollowAMessageToItsReceiver(string receiverType, string receiverMessage, bool missed) {
		// Arrange
		DescribeProcessResult after = MessageBranchProcess(receiverType, receiverMessage);
		after.Elements.Add(new DescribedElement {
			Name = "Throw1", Type = "ProcessSchemaIntermediateThrowMessageEvent", BuildType = "messagethrow",
			MessageThrow = new DescribedIntermediateEventName { Name = "Order changed" }
		});
		after.Flows.Add(new DescribedFlow { Source = "ReadA", Target = "Throw1" });

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations($"[{AddMapping(ReadBName)}]",
			null, after);

		// Assert
		AssertMissedByBothStarts(warnings, missed);
	}

	[TestCase("messagethrow", "Order changed", false, TestName = "ForOperations_ShouldReachTheMessageStart_ThroughANestedThrow")]
	[TestCase("messagethrow", "order changed", true, TestName = "ForOperations_ShouldNotReachTheMessageStart_ThroughANestedThrowOfAnotherName")]
	[TestCase(null, "Order changed", true, TestName = "ForOperations_ShouldNotReachTheMessageStart_ThroughANestedStartOfItsName")]
	[Description("A throw inside an event sub-process counts as sent in every run, so the source behind the message start of its name is not reported as missed; a nested throw of another name, and a nested message start (no buildType), which sends nothing, do not count.")]
	public void ForOperations_ShouldTakeANestedThrowAsSentInEveryRun(string nestedType, string nestedMessage, bool missed) {
		// Arrange
		DescribeProcessResult after = MessageBranchProcess("messagestart", "Order changed");
		after.Elements.Add(new DescribedElement {
			Name = "EventSub", Type = "ProcessSchemaEventSubProcess",
			EventSubProcess = new DescribedEventSubProcess {
				Elements = [null, new DescribedNestedElement { Name = "Nested1", BuildType = nestedType, Message = nestedMessage }]
			}
		});

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations($"[{AddMapping(ReadBName)}]",
			null, after);

		// Assert
		AssertMissedByBothStarts(warnings, missed);
	}

	[Test]
	[Description("An element with no buildType whose runtime type is NOT a start class does not count as a start (TC-U-12): the runtime-type fallback is for start events only, so a single-start process with a read-only element of another kind stays silent.")]
	public void ForOperations_ShouldNotCountANonStartWithNoBuildTypeAsAStart() {
		// Arrange
		DescribeProcessResult process = new() {
			Elements = [
				new DescribedElement { Name = "Start1", Type = "ProcessSchemaStartEvent", BuildType = "startevent" },
				new DescribedElement { Name = "Catch1", Type = "ProcessSchemaIntermediateCatchMessageEvent" },
				new DescribedElement { Name = "ReadA", Type = "ProcessSchemaUserTask", BuildType = "readdata" }
			],
			Flows = [
				new DescribedFlow { Source = "Start1", Target = "Catch1" },
				new DescribedFlow { Source = "Catch1", Target = "ReadA" }
			],
			Parameters = [new DescribedParameter { Name = "PName", Source = "None" }]
		};

		// Act
		IReadOnlyList<string> warnings = ProcessParameterBindingWarnings.ForOperations(
			$"[{AddMapping(ReadAName)}]", process, process);

		// Assert
		warnings.Should().BeEmpty(
			because: "an intermediate event with no buildType is not a start, so the process keeps a single start");
	}

	#endregion
}
