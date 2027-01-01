using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Prompts.ProcessDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class DescribeProcessToolTests {

	[Test]
	[Category("Unit")]
	[Description("describe-business-process is a read-only, non-destructive, idempotent, closed-world MCP tool.")]
	public void DescribeProcess_ShouldCarryReadOnlySafetyFlags_WhenInspected() {
		// Arrange
		MethodInfo method = typeof(DescribeProcessTool).GetMethod(nameof(DescribeProcessTool.DescribeProcess));
		McpServerToolAttribute attribute = method!.GetCustomAttribute<McpServerToolAttribute>();

		// Assert
		attribute.Should().NotBeNull(because: "describe-business-process must be exposed as an MCP tool");
		attribute!.ReadOnly.Should().BeTrue(because: "describe-business-process only reads a process");
		attribute.Destructive.Should().BeFalse(because: "describe-business-process changes nothing");
		attribute.Idempotent.Should().BeTrue(because: "reading the same process yields the same description");
		attribute.OpenWorld.Should().BeFalse(because: "it reads a known environment, not an open world");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves the environment-aware describe-business-process command and maps MCP arguments into command options.")]
	public void DescribeProcess_ShouldResolveCommandAndMapArguments_WhenInvoked() {
		// Arrange
		FakeDescribeProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DescribeProcessCommand>(Arg.Any<EnvironmentOptions>()).Returns(resolvedCommand);
		DescribeProcessTool tool = new(resolvedCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.DescribeProcess(new DescribeProcessArgs(
			EnvironmentName: "dev",
			ProcessName: "UsrProcess_493d4c9",
			ProcessUid: null,
			ProcessCaption: null,
			Culture: "uk-UA"));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid describe-business-process request executes the resolved environment-aware command");
		commandResolver.Received(1).Resolve<DescribeProcessCommand>(Arg.Is<EnvironmentOptions>(o => o.Environment == "dev"));
		resolvedCommand.CapturedOptions.Should().NotBeNull(because: "the resolved command receives mapped options");
		resolvedCommand.CapturedOptions!.ProcessName.Should().Be("UsrProcess_493d4c9",
			because: "the process name must be forwarded from MCP arguments");
		resolvedCommand.CapturedOptions.Culture.Should().Be("uk-UA",
			because: "the requested culture must be forwarded to the command");
		resolvedCommand.CapturedOptions.Environment.Should().Be("dev",
			because: "the environment name must be preserved for environment-aware resolution");
	}

	[Test]
	[Category("Unit")]
	[Description("Omitted optional culture falls back to the command default so MCP and CLI stay aligned.")]
	public void DescribeProcess_ShouldUseDefaultCulture_WhenCultureOmitted() {
		// Arrange
		FakeDescribeProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DescribeProcessCommand>(Arg.Any<EnvironmentOptions>()).Returns(resolvedCommand);
		DescribeProcessTool tool = new(resolvedCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		tool.DescribeProcess(new DescribeProcessArgs("dev", null, null, "AI PoC Read Contact", null));

		// Assert
		resolvedCommand.CapturedOptions!.Culture.Should().Be("en-US",
			because: "omitting culture should use the command default");
		resolvedCommand.CapturedOptions.ProcessCaption.Should().Be("AI PoC Read Contact",
			because: "the caption identity must be forwarded");
	}

	[Test]
	[Category("Unit")]
	[Description("The prompt references the exact tool name and keeps the identity arguments visible.")]
	public void DescribeProcessPrompt_ShouldMentionToolNameAndArguments_WhenRendered() {
		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		prompt.Should().Contain(DescribeProcessTool.ToolName, because: "the prompt references the production tool name");
		prompt.Should().Contain("process-name", because: "the prompt keeps the identity arguments visible");
		prompt.Should().Contain("process-modeling", because: "the prompt points callers at the narration guidance");
	}

	[Test]
	[Category("Unit")]
	[Description("The prompt's per-flow field list names EVERY field describe reports, and this pins it field by field because the prompt does NOT defer that list to guidance - step 2 sends the caller to get-guidance for the element catalog and connection-rule vocabulary only. An agent driven by this prompt is told what a flow carries and has no reason to look further, so a field added to the tool and not to the prompt is invisible to it. That is exactly what happened to `label`: the tool, the capability map, the unit tests and the e2e all gained it while the prompt still enumerated six fields, and nothing turned red because this fixture asserted only the tool name and the identity arguments. Add the next flow field here as well as to the prompt. It also pins the ABSENT-label wording in BOTH clio-owned describe channels - the tool [Description] and the prompt - because an agent reads one or the other, and the inverse version pin in BundledProcessBuilderPackageTests only forbids a NUMBER: deleting the sentence outright would make that test greener rather than redder.")]
	public void DescribeProcessPrompt_ShouldEnumerateEveryFlowFieldDescribeReports() {
		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert - on the CONTIGUOUS enumeration, not on the bare words. Asserting Contain("label") was
		// useless: the prompt discusses labels in five other places, so deleting `label` from the flows
		// enumeration - the exact regression this test is named for - left it green. Same for "kind" and
		// "condition", which appear throughout the surrounding prose. Only branchesOnActivityResult was
		// really pinned. The fragment below is the enumeration itself, so a field removed from it fails here.
		prompt.Should().Contain("`flows` (name, source, target, kind, `label`, `geometry`, and on a branch its `condition`",
			because: "the per-flow field list is what an agent reads to learn a flow's shape, and this prompt "
				+ "does NOT defer that list to guidance - so a field missing from THIS enumeration is a field "
				+ "no agent looks for, whatever else the prose mentions");
		prompt.Should().Contain("`branchesOnActivityResult`, `results` and `resultsActivity`",
			because: "the enumeration continues on the next line and would otherwise fall outside the "
				+ "fragment above - and `results` is the field that says WHICH results decide the branch, so "
				+ "a reader who learns only the boolean can see THAT a selection exists and never read it");
		prompt.Should().Contain("`start`, `points[]`, `end`, `exitSide`, `entrySide`",
			because: "the members of a flow's geometry are the vocabulary an agent answers a question about "
				+ "the PICTURE in - which arrow leaves where, which one crosses what - and naming the field "
				+ "without naming its parts leaves that unanswerable");
		prompt.Should().Contain("READ-ONLY",
			because: "position, size and geometry are re-derived on every structural edit and no write argument carries "
				+ "them, and a field an agent can see is a field it will otherwise try to set");

		// The TOOL description carries the same disambiguation, and an agent may read either one. Asserted
		// on both because the inverse pin in BundledProcessBuilderPackageTests only forbids a VERSION -
		// deleting the sentence outright would make that test greener, not redder.
		string toolText = ((System.ComponentModel.DescriptionAttribute)typeof(DescribeProcessTool)
			.GetMethod(nameof(DescribeProcessTool.DescribeProcess))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;
		toolText.Should().Contain("which does not mean it does not exist; a generic userTask lists all, an unset one without source and value",
			because: "a missing input of another element must not be read as an input that the element does not have");
		toolText.Should().Contain("PREDATES",
			because: "an agent reading the tool contract instead of the prompt must reach the same warning "
				+ "about what an absent label can mean");
		prompt.Should().Contain("PREDATES",
			because: "an absent label has two meanings - no label, or a package that cannot report one - and "
				+ "the prompt has to name the second one, or an agent reports the ambiguous read as a fact");
		prompt.Should().Contain("version NUMBER cannot tell those apart",
			because: "naming a version here would be worse than saying nothing: clio already refuses a "
				+ "package older than the one it ships, so a high number reads as evidence the member is "
				+ "present when it is no evidence at all");
	}

	[Test]
	[Category("Unit")]
	[Description("The version-family entry advertises packageName, and separates the two absences the reader really produces: ONE package that did not resolve is silent, and only a package read that failed outright - which loses every name at once - reaches versionReadWarning. The first draft of this sentence promised a warning for both, which the reader's own test pins the opposite of; an agent reading it treats silence as proof the names are complete.")]
	public void DescribeProcess_Description_ShouldAdvertisePackageNameAndScopeItsAbsence() {
		// Arrange
		MethodInfo method = typeof(DescribeProcessTool).GetMethod(nameof(DescribeProcessTool.DescribeProcess));

		// Act
		string description = ((System.ComponentModel.DescriptionAttribute)method!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;

		// Assert
		description.Should().Contain("packageName",
			because: "the field is what a person asking which package a version lives in actually reads, and "
				+ "nothing else in CI notices when it stops being advertised");
		description.Should().Contain("that single absence is SILENT",
			because: "a lone unresolved name raises no warning, and a contract that promises one teaches the "
				+ "agent to read silence as completeness");
		description.Should().Contain("answered for NO member",
			because: "only the whole-table case is announced, and the two have different remedies - the phrase "
				+ "also has to cover a stall and an empty result, not just an outright refusal");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe-business-process description states the version contract: which field reaches the running version, and that absent version fields mean unknown rather than unversioned.")]
	public void DescribeProcess_ShouldStateTheVersionContract_WhenItsDescriptionIsRead() {
		// Arrange
		MethodInfo method = typeof(DescribeProcessTool).GetMethod(nameof(DescribeProcessTool.DescribeProcess))!;

		// Act
		System.ComponentModel.DescriptionAttribute description = (System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single();
		McpServerToolAttribute toolAttribute = (McpServerToolAttribute)method
			.GetCustomAttributes(typeof(McpServerToolAttribute), false).Single();

		// Assert
		description.Description.Should().Contain("activeVersionSchemaUId",
			because: "an agent told the graph is not the running one needs the field that addresses the one that is");
		description.Description.Should().Contain("versionReadWarning",
			because: "the description must name where the reason for absent version facts is reported");
		description.Description.Should().Contain("never unversioned",
			because: "reading absent version fields as 'this process has no versions' reproduces the ENG-94374 defect with the fields in place");
		description.Description.Should().Contain("FAMILY state",
			because: "a family entry's enabled flag is per-family, and an agent that reads it per-version reports the wrong thing");
		toolAttribute.ReadOnly.Should().BeTrue(
			because: "the version read is an additional read on the describe path; it must not change the tool's classification");
	}

	[Test]
	[Category("Unit")]
	[Description("Cross-channel drift guard: the active-version invariant must appear in BOTH clio-owned describe channels — the tool [Description] and the describe prompt — so dropping it from either fails the build.")]
	public void ActiveVersionInvariant_Should_Appear_In_All_Clio_Channels() {
		// Arrange
		string toolDescription = ((System.ComponentModel.DescriptionAttribute)typeof(DescribeProcessTool)
			.GetMethod(nameof(DescribeProcessTool.DescribeProcess))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert — the guidance article that repeats this lives in clio-knowledge and is guarded there, not here.
		toolDescription.Should().Contain("isActiveVersion",
			because: "the tool contract has to name the flag that decides whether the returned graph can be trusted");
		prompt.Should().Contain("isActiveVersion",
			because: "an agent following the prompt instead of the tool description must reach the same check");
		toolDescription.Should().Contain("activeVersionSchemaUId",
			because: "both channels have to point at the same field for reaching the running version");
		prompt.Should().Contain("activeVersionSchemaUId",
			because: "a prompt that says to check the flag but not how to act on it leaves the agent stuck");
		prompt.Should().Contain("BEFORE narrating",
			because: "the check is worthless after the answer is written, so the prompt has to order it first");
		toolDescription.Should().Contain("ALONGSIDE fields that WERE established",
			because: "a read can succeed and still not settle everything, and an agent that reads the warning as 'no version data' throws away facts it has");
		prompt.Should().Contain("nothing to redirect to",
			because: "the branch with no activeVersionSchemaUId is reachable, and without it the prompt tells the agent to redirect by a field that is not there");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe tool contract documents the multiInstanceOptions read block and routes the "
		+ "caller to calleeInSync. inSync compares the callee against the element's ROOT parameters, which on "
		+ "a multi-instance element are the five service ones - so it is false whenever the callee declares "
		+ "anything, and VACUOUSLY TRUE against a callee that declares nothing, because the test is an All "
		+ "over an empty sequence. 'FALSE BY CONSTRUCTION' was the earlier wording and it was wrong in the "
		+ "second case; the package's own shipped contract already recorded the vacuous one. calleeInSync is "
		+ "the field that answers the question one level down, and it is a SEPARATE field precisely so that "
		+ "no deserializer, schema check or version negotiation has to notice a redefinition.")]
	public void DescribeProcess_ShouldDocumentMultiInstanceOptions_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		toolText.Should().Contain("multiInstanceOptions",
			because: "the block is reported on every multi-instance element and an agent that cannot find "
				+ "its name here cannot ask for it");
		toolText.Should().Contain("calleeInSync",
			because: "it is the only field that answers whether the callee's contract is still carried, and "
				+ "inSync cannot answer it on a multi-instance element");
		toolText.Should().Contain("VACUOUSLY TRUE",
			because: "an agent must be told WHY inSync cannot answer there - false whenever the callee "
				+ "declares anything, true when it declares nothing - or it reads one of the two as evidence. "
				+ "The earlier wording claimed the test can NEVER pass, which a parameterless callee refutes");
		toolText.Should().NotContain("FALSE BY CONSTRUCTION",
			because: "that phrasing asserts the vacuous case cannot happen, and it can - the package's own "
				+ "DescribeContracts records a multi-instance element reporting true against such a callee");
		foreach (string parameterName in new[] {
				"inputCollection", "outputCollection", "completedIterationsCount",
				"terminatedIterationsCount", "totalIterationsCount" }) {
			toolText.Should().Contain(parameterName,
				because: $"'{parameterName}' is one of the five names a converted element carries instead of "
					+ "the callee's parameters, and a mapping is written in terms of it");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("THE RETRACTION SWEEP. Three clio-owned agent-facing surfaces used to state that a "
		+ "multi-instance element cannot be built or re-synchronized. Both claims are now false - the "
		+ "element is buildable through subProcess.multiInstanceOptions and a re-synchronization is "
		+ "subProcess.resync:true - and a false sentence left beside a true one is worse than silence, "
		+ "because an agent that reads the stale half stops looking. This sweeps all three in one test so "
		+ "the correction cannot be applied to one surface and forgotten on the others.")]
	public void AgentFacingSurfaces_ShouldNotClaimMultiInstanceIsUnsupported_WhenSwept() {
		// Arrange
		string toolText = ReadDescribeToolDescription();
		string validatePrompt = ValidateProcessGraphPrompt.ProcessDesignGuidance();
		string validateTool = ((System.ComponentModel.DescriptionAttribute)typeof(ValidateProcessGraphTool)
			.GetMethod(nameof(ValidateProcessGraphTool.Validate))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;

		// Act
		// (the surfaces are the subject; nothing is invoked)

		// Assert
		toolText.Should().NotContain("re-sync is REFUSED",
			because: "a re-synchronization IS available on a multi-instance element - subProcess.resync:true "
				+ "de-converts, re-synchronizes and re-converts it, which is what the process designer does "
				+ "for the same edit");
		validatePrompt.Should().NotContain("neither is one that runs the called process once per item",
			because: "such an element is buildable now, and this prompt is what tells an agent which slice "
				+ "of the palette it may plan with");
		validatePrompt.Should().Contain("multiInstanceOptions",
			because: "removing the refusal is only half the correction - the prompt has to name the member "
				+ "that replaced it, or an agent learns only that its previous knowledge was wrong");
		validateTool.Should().NotContain("once per item of a collection.",
			because: "THIS description is the CANONICAL buildable-slice list - the prompt defers to it BY NAME "
				+ "and deliberately does not restate it - so a retraction applied to the prompt alone leaves "
				+ "the authoritative copy still claiming the element cannot be built. That is precisely what "
				+ "happened: the first version of this sweep named three surfaces, read two, and the one it "
				+ "skipped was this one");
		validateTool.Should().Contain("multiInstanceOptions",
			because: "the canonical list has to name the member that replaced the refusal, for the same reason "
				+ "the prompt does");
	}

	/// <summary>
	/// The retracted multi-instance claims, as NORMALIZED prose (see <see cref="NormalizeProse"/>), each with
	/// the fact that retracted it. Two claims, several spellings: the sweep has to catch the paraphrase as well
	/// as the phrase, because a correction applied to one wording is exactly how the second one survived.
	/// </summary>
	private static readonly (string Phrase, string Truth)[] RetractedMultiInstanceClaims = [
		("false by construction", "on a multi-instance element inSync carries no information in EITHER direction: "
			+ "it is false whenever the callee declares anything and VACUOUSLY TRUE against a callee that declares "
			+ "nothing, because an all-present test holds over an empty set"),
		("can never be satisfied", "the same test IS satisfied, vacuously, against a parameterless callee"),
		("false is permanent", "false is not permanent there - a parameterless callee reads true"),
		("permanent and meaningless", "the guidance's paraphrase of the same retracted claim"),
		("refused on it", "a re-synchronization IS available on a multi-instance element - subProcess.resync:true "
			+ "de-converts, re-synchronizes and re-converts it"),
		("configures such an element refuses it", "such an element is configurable through "
			+ "subProcess.multiInstanceOptions"),
		("and any element that runs the called process once per item of a collection", "the element is no longer "
			+ "one of the sub-process refusals - it is buildable through subProcess.multiInstanceOptions")
	];

	[TestCase("docs/McpCapabilityMap.md")]
	[TestCase("clio/Command/ProcessModel/IProcessDescriber.cs")]
	[Category("Unit")]
	[Description("THE RETRACTION SWEEP, over the two repository surfaces the tool-contract sweep above cannot reach: the capability map, and the XML docs on the describe DTO - the typed member's doc is the agent-facing contract for that field. Both retracted multi-instance claims are swept (the element cannot be configured or re-synchronized; inSync is false by construction there), in every spelling that shipped, against prose NORMALIZED for XML tags, comment markers and line breaks - because the stale 'false by construction' in IProcessDescriber.cs was split across two lines by '<c>false</c> by' / 'construction', so a plain substring search over the raw file walks straight past it.")]
	public void RepositorySurfaces_ShouldNotCarryARetractedMultiInstanceClaim_WhenSwept(string relativePath) {
		// Arrange
		string prose = NormalizeProse(ReadRepositoryText(relativePath));

		// Act
		// (the surface is the subject; nothing is invoked)

		// Assert
		foreach ((string phrase, string truth) in RetractedMultiInstanceClaims) {
			prose.Should().NotContain(phrase,
				because: $"'{phrase}' is a retracted multi-instance claim and {relativePath} is agent-facing: {truth}");
		}
		prose.Should().Contain("vacuously",
			because: "removing the claim is half the correction - the surface has to say what IS true about inSync "
				+ "on a multi-instance element, or a reader who meets a true there has no rule to apply to it");
		prose.Should().Contain("calleeinsync",
			because: "the surface has to name the field that DOES answer the question on a multi-instance element");
	}

	/// <summary>
	/// The creatioAi replay rules every agent-facing surface states, as NORMALIZED prose (see
	/// <see cref="NormalizeProse"/>), each with why it has to be there. The capability map spreads them over its
	/// describe and modify entries, so each phrase is looked up in the whole surface.
	/// </summary>
	private static readonly (string Phrase, string Why)[] CreatioAiReplayRules = [
		("drop the describe-only members (sent back, they are ignored and named in a warning)",
			"a replayed describe-only member is ignored with a warning, and the agent has to know to drop it"),
		("the same agent sent back on a drifted element",
			"a same-agent resend on a drifted element re-syncs it under the reader guard"),
		("to avoid that refusal send files alone - the incidental re-sync then runs only if nothing reads what it "
			+ "removes or retypes, and is otherwise skipped with a notice",
			"a files-only block is the way around the reader guard, and its re-sync can still be skipped"),
		("a files entry with no source member (an empty slot, or a designer formula on the collection) is refused",
			"the server refuses a source-less entry, so the agent must not send one back"),
		("a list without that entry removes the slot (refused while something reads that slot - then omit files",
			"the server refuses to remove a slot something reads, so omitting files is then the only way to keep it"),
		("changes only files (and binds copilotrootsessionid",
			"with the Sub-agent not found or unreadable the replay is a files-only edit, not a refusal"),
		("a block with no agent means the element calls no sub-agent",
			"an element that calls no Sub-agent describes no agent"),
		("without files its replay is refused (\"specifies nothing to change\") - select a sub-agent with agent",
			"the server refuses a no-agent replay that names nothing to change")
	];

	private const string DescribePromptSurface = "describe-business-process prompt";
	private const string ModifyPromptSurface = "modify-business-process prompt";

	[TestCase("docs/McpCapabilityMap.md")]
	[TestCase("clio/Command/ProcessModel/IProcessDescriber.cs")]
	[TestCase(DescribePromptSurface)]
	[TestCase(ModifyPromptSurface)]
	[Category("Unit")]
	[Description("Every agent-facing surface that documents the creatioAi block - the capability map, the XML docs on the describe DTO and the describe and modify prompts - states the same replay rules: drop the describe-only members, a same-agent resend on a drifted element is guarded and files alone avoids that, a source-less files entry is refused and dropping it is refused while something reads the slot, a missing or unreadable Sub-agent makes the replay a files-only edit, and a block with no agent needs files or a Sub-agent. The phrases are matched against prose NORMALIZED for XML tags, markdown and line breaks, so a re-wrap cannot break the check and a surface that drifts from the others fails it.")]
	public void CreatioAiReplayRules_ShouldBeStatedOnEveryAgentFacingSurface_WhenRead(string surface) {
		// Arrange
		string text = surface switch {
			DescribePromptSurface => DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev"),
			ModifyPromptSurface => ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess"),
			_ => ReadRepositoryText(surface)
		};

		// Act
		string prose = NormalizeProse(text);

		// Assert
		foreach ((string phrase, string why) in CreatioAiReplayRules) {
			prose.Should().Contain(phrase,
				because: $"{surface} is agent-facing and must carry the same creatioAi replay rule as the other surfaces: {why}");
		}
	}

	/// <summary>
	/// Flattens agent-facing prose so a phrase is found however the file happens to wrap or mark it up: XML doc
	/// comment markers and tags, markdown code spans and emphasis are dropped, every whitespace run - line
	/// breaks included - becomes one space, and the text is lower-cased.
	/// </summary>
	private static string NormalizeProse(string text) {
		TimeSpan timeout = TimeSpan.FromSeconds(2);
		string withoutMarkers = text.Replace("///", " ", StringComparison.Ordinal);
		string withoutTags = Regex.Replace(withoutMarkers, "<[^>]+>", " ", RegexOptions.None, timeout);
		string withoutMarkdown = Regex.Replace(withoutTags, "[`*]", string.Empty, RegexOptions.None, timeout);
		return Regex.Replace(withoutMarkdown, @"\s+", " ", RegexOptions.None, timeout).ToLowerInvariant();
	}

	/// <summary>
	/// Reads a repository file by walking up from the test assembly to the checkout that holds it - the same
	/// helper <c>BundledProcessBuilderPackageTests</c> uses, for the same reason: a repository doc is not copied
	/// to the build output. Fails loudly rather than skipping, because a sweep that silently stops reading a
	/// surface is how this one came to cover less than its description claimed.
	/// </summary>
	private static string ReadRepositoryText(string relativePath) {
		string platformPath = relativePath.Replace('/', Path.DirectorySeparatorChar);
		var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
		while (directory != null && !File.Exists(Path.Combine(directory.FullName, platformPath))) {
			directory = directory.Parent;
		}
		directory.Should().NotBeNull(
			because: $"'{relativePath}' must be reachable from the test directory - without it this sweep would "
				+ "silently stop covering that surface");
		return File.ReadAllText(Path.Combine(directory!.FullName, platformPath));
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract says a value that IS another element's output is decoded to sourceElement + sourceElementParameter, not only a value reading one column of a record (ENG-95984, CU-05): a CrtProcessBuilder from 1.6.6.99 names the source of an element-output binding whenever re-sending those names would change nothing else, and an agent told only about the column form would not look for it.")]
	public void DescribeProcess_ShouldDocumentTheElementOutputSource_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		toolText.Should().Contain("a value that IS another element's output, or reads ONE column of its record, also carries sourceElement + sourceElementParameter (+ sourceColumn)",
			because: "the decoded source covers a whole element output as well as one column of a record");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe prompt narrates both decoded parameter sources the tool reports - a whole element output and one column of a record - so an agent does not read an element-output binding (sourceElement without sourceColumn) as a column (ENG-95984, gate-3 review).")]
	public void DescribeProcessPrompt_ShouldNarrateTheElementOutputSource_WhenRendered() {
		// Arrange
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Act
		// (nothing to act on - the prompt text is the contract under test)

		// Assert
		prompt.Should().Contain("another element's output and a value reading ONE column of its record",
			because: "the prompt must match the tool contract, which decodes a whole element output as well as one column");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract's rebuild rule sends a described collection back by how it was made, read from the parameter's own tag: a mirrored one through typeFromElement without its itemProperties, a declared one as described with a bound value dropped and replayed as a mapping, and a FileCollection by its alias - and the old rule that forbade re-sending a shape is gone, since it would leave a declared collection unrebuildable.")]
	public void DescribeProcess_ShouldStateTheRebuildRuleByHowTheCollectionWasMade() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		toolText.Should().Contain("Feed a described collection back by how it was made: one with its own tag through addParameter's typeFromElement (naming its source, without its itemProperties); an untagged one as described, type + itemProperties (drop a bound one's value and replay its binding as a mapping); a parameter described as FileCollection (or FileLocator, one file) by type FileCollection (or File) with its itemProperties, which keep its item (sent without them, the item is renamed File).",
			because: "the always-loaded rebuild rule must send a mirrored, a declared and a FileCollection parameter each down the path the write side takes");
		toolText.Should().NotContain("never by re-typing the shape",
			because: "a declared collection is rebuilt by re-sending its shape, so the old rule would leave it unrebuildable");
	}

	/// <summary>Reads the describe tool's own [Description] - the agent-facing contract under test.</summary>
	private static string ReadDescribeToolDescription() =>
		((System.ComponentModel.DescriptionAttribute)typeof(DescribeProcessTool)
			.GetMethod(nameof(DescribeProcessTool.DescribeProcess))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).Single()).Description;

	private sealed class FakeDescribeProcessCommand : DescribeProcessCommand {
		public DescribeProcessOptions CapturedOptions { get; private set; }

		public FakeDescribeProcessCommand()
			: base(Substitute.For<IProcessDescriber>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(DescribeProcessOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract names the tracing block and says it is present ONLY while tracing is on (ENG-102111): without that sentence an absent key reads as 'unknown' rather than 'not traced'.")]
	public void DescribeProcessTool_ShouldDescribeTheTracingBlock() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		bool namesTheBlock = toolText.Contains("tracing {enabled, turnOffDate} ONLY while process tracing is on");

		// Assert
		namesTheBlock.Should().BeTrue(because: "a caller reads the tracing state from this block");
		toolText.Should().Contain("absent = runs are not traced; rarely, the switch could not be read",
			because: "the meaning of an absent key has to be stated, since the server omits the block while off");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt say a Send email element reads back its attachments in the email.attachments write shape with the describe-only slot, bindingLevels and issues, so an agent can edit the described list and send it back, and knows which members are read-back only.")]
	public void DescribeProcess_ShouldDocumentTheEmailAttachments_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("and attachments (one per row, in the email.attachments write shape plus describe-only slot, bindingLevels, issues)",
			because: "the email read-back line is where an agent learns the list exists and which members are derived");
		prompt.Should().Contain("A `sendEmail` element's `email.attachments` lists one entry per attachment row, in the write shape of",
			because: "the prompt narrates the attachments the contract reports");
		prompt.Should().Contain("`email.attachments` plus the describe-only `slot`, `bindingLevels` and `issues`: narrate which files each",
			because: "the prompt must match the contract on the describe-only members");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt tell the agent to read the server's warnings before the values and not to repeat a saved edit that such an answer does not show.")]
	public void DescribeProcess_ShouldDocumentTheServerWarnings_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("version, checksum, warnings)", because: "the contract lists what the summary carries");
		toolText.Should().Contain("If the reply has warnings, read them first",
			because: "a notice is worth nothing to a caller who reads the values first, and without one a missing edit really is missing");
		toolText.Should().Contain("do not repeat a saved edit",
			because: "repeating a saved edit is the mistake the notice exists to prevent");
		prompt.Should().Contain("When the reply carries `warnings`", because: "the prompt walks through the same reply");
		prompt.Should().Contain("do not repeat it", because: "the prompt gives the same instruction");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract names the timer block a timer start reads back with its describe-only storedCron, designerKind and scheduled, and the prompt explains the scheduler states, the startTimers summary list; the contract carries no schedule vocabulary (Q10).")]
	public void DescribeProcess_ShouldDocumentTheTimerBlock_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("a timerStart timer block (storedCron, designerKind and scheduled, the scheduler state, are describe-only)",
			because: "the contract names the block and its describe-only members");
		prompt.Should().Contain("A `timerStart` element (the designer's \"Start timer\") carries its `timer` block",
			because: "the prompt lists every configuration block the tool reports");
		prompt.Should().Contain("`processDisabled`, `notActiveVersion`",
			because: "the prompt names why the platform will not run a saved timer");
		prompt.Should().Contain("start signals, start timers, parameters",
			because: "the summary mode lists timer starts");
		foreach (string member in new[] { "daysOfWeek", "repeatOnMisfire", "fromHour", "toHour", "dayOfMonth", "workday", "weekday" }) {
			toolText.Should().NotContain(member,
				because: "the contract names the block and its read-backs only; the schedule vocabulary is the guide's (Q10)");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt name the chatMessage block a Send chat message element reads back: the block replays in its write shape and templateName, outputs and issues are describe-only; the prompt says a constant ignoreErrors is reported (absent when bound), both outputs are listed even unmapped, template mode reports no message, and the connections entries describe lists for the task must never be replayed (setConnections refuses it).")]
	public void DescribeProcess_ShouldDocumentTheChatMessageBlock_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("a sendChatMessage element's chatMessage block (templateName, outputs and issues are describe-only; name=process-send-chat-message owns it)",
			because: "the contract names the block, its describe-only members and the guide that owns it");
		prompt.Should().Contain("A `sendChatMessage` element (the designer's \"Send chat message\") carries its `chatMessage` block",
			because: "the prompt lists every configuration block the tool reports");
		prompt.Should().Contain("`ignoreErrors` (`false` means a failed send stops the process;",
			because: "an unset chat element stops the process on a failed send, unlike Send email");
		prompt.Should().Contain("and `SendStatusDetails`, listed even when unmapped)",
			because: "the outputs carry no direction, so the generic parameters list would hide them");
		prompt.Should().Contain("`setConnections` refuses this task.",
			because: "a replayed connections entry for the chat task aborts the edit (Q17)");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt name the five intermediate event blocks a described wait or throw reads back, which of their members are describe-only, and the guide that owns them; the prompt says a wait is never listed among the starts and that an empty timerWait is a timer with no wait of its own that replays unchanged.")]
	public void DescribeProcess_ShouldDocumentTheIntermediateEventBlocks_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("the timerWait, signalWait, signalThrow, messageWait, messageThrow and messageStart blocks (signalWait entitySchemaUId and recordId.display are describe-only; name=process-intermediate-events first)",
			because: "the contract names the event blocks, the members a write does not take back and the guide that owns them");
		prompt.Should().Contain("plus the describe-only `entitySchemaUId` and `recordId.display`",
			because: "the prompt says which read-back members to drop before a replay");
		prompt.Should().Contain("source giving seconds; an empty block is a timer with no wait of its own, whose offset a script assigns -",
			because: "an empty timerWait read-back must not be mistaken for a broken block or dropped before a replay");
		prompt.Should().Contain("A wait is not a start: it is never listed in",
			because: "a wait must not be mistaken for a trigger of the process");
		prompt.Should().Contain("`get-guidance name=process-intermediate-events` owns the five blocks.",
			because: "the prompt routes the blocks to the guide that owns them");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe prompt names the messagestart buildType and the messageStart block a message start reads back, says that it does not start the process, and keeps the read-only case: a message start inside an event sub-process, or on a package that does not build it, has no buildType.")]
	public void DescribeProcess_ShouldDocumentTheMessageStart_WhenPromptIsRead() {
		// Arrange
		const string process = "UsrProcess_493d4c9";

		// Act
		string prompt = string.Join(' ', DescribeProcessPrompt.DescribeProcessGuidance(process, "dev")
			.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

		// Assert
		prompt.Should().Contain("A message start (`buildType` `messagestart`) carries its `messageStart` block",
			because: "the prompt lists every configuration block the tool reports");
		prompt.Should().Contain("does not start the process",
			because: "a narration that says 'runs when a message arrives' tells the user something false");
		prompt.Should().Contain("such a block is refused when sent back, so give it a name",
			because: "a message start with no name reads back, but the server refuses that block on a replay");
		prompt.Should().Contain("Inside an event sub-process it has no `buildType` and is read-only; so is one on a CrtProcessBuilder too old to build it",
			because: "a nested message start keeps no buildType, so it is not rebuilt as a top-level one");
		prompt.Should().NotContain("A message start has no `buildType`",
			because: "a message start outside an event sub-process is buildable and changeable");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt name the read-only eventSubProcess block of an event sub-process: its nested elements and the flows between them, kept out of the top-level flows; the prompt says an inner flow carries kind, condition and label, and the summary gives only their count and element=<name> gives the block.")]
	public void DescribeProcess_ShouldDocumentTheEventSubProcessBlock_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("a read-only eventSubProcess {elements, flows} (not in flows)",
			because: "the contract names the block and says its flows are not among the top-level flows");
		prompt.Should().Contain("An event sub-process carries the read-only `eventSubProcess` block: its nested `elements` (`name`, `type`,",
			because: "the prompt names the block and the members of a nested element");
		prompt.Should().Contain("`buildType`, `caption`, and `message` or `signal` on a message or custom signal event) and the `flows`",
			because: "the prompt says which nested elements carry a message or signal name");
		prompt.Should().Contain("between them by nested name, each with its `kind`, its `branchesOnActivityResult` and, when set, its `condition`",
			because: "an inner flow reads back kind, the activity-result flag, condition and label as a top-level flow does");
		prompt.Should().Contain("The summary gives only their count (`nested`); `element=<name>` gives the block.",
			because: "the summary does not list nested elements, so the prompt says how to read them");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt name the creatioAi block a Call Creatio.ai element reads back: agent, agentUId and files replay, the Sub-agent's identity, its parameters, the status codes and the drift are describe-only, inSync is null - an absent member - when the Sub-agent is not found or cannot be read, and resubmitting the block then changes only files; the prompt says to drop the describe-only members, that a same-agent resend on a drifted element is guarded and how files alone avoids that, that a source-less files entry is refused and omitting it removes the slot unless something reads that slot, and that a block with no agent needs files or a Sub-agent.")]
	public void DescribeProcess_ShouldDocumentTheCreatioAiBlock_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("a callCreatioAi element's creatioAi block (agent, agentUId and files replay;",
			because: "the contract names the block and which members a write takes back");
		toolText.Should().Contain("name=process-call-creatio-ai owns it)",
			because: "the contract routes the block to the guide that owns it");
		prompt.Should().Contain("A `callCreatioAi` element (the designer's \"Call Creatio.ai\") carries its `creatioAi` block",
			because: "the prompt lists every configuration block the tool reports");
		prompt.Should().Contain("`inSync` is null - absent from the output - when the Sub-agent is not found or cannot be read",
			because: "a missing or unreadable Sub-agent is unknown, not out of sync, and the member is then omitted");
		prompt.Should().Contain("While `inSync` is absent, resubmitting the block changes only `files`",
			because: "sending back the block of a missing or unreadable Sub-agent is a files-only edit, not a refusal");
		prompt.Should().Contain("without `files` its replay is refused (\"specifies nothing to change\") - select a Sub-agent with `agent`.",
			because: "an element that calls no Sub-agent describes no agent, and the server refuses a replay that names nothing to change");
		prompt.Should().Contain("To resubmit the block, drop the describe-only members (sent back, they are ignored and named in a warning).",
			because: "the resubmit advice must agree with the guide, which drops every describe-only member");
		prompt.Should().Contain("While `inSync` is false, the same `agent` sent back on a drifted element re-syncs it under the",
			because: "a resend of the same Sub-agent on a drifted element is guarded like resync: true");
		prompt.Should().Contain("to avoid that refusal send `files` alone - the incidental re-sync then runs only if nothing reads what it",
			because: "a files-only block avoids the refusal but still re-syncs when nothing reads what the re-sync changes");
		prompt.Should().Contain("to keep such slots omit `files` - a list without that entry removes the slot (refused while something",
			because: "dropping a source-less entry from the list removes a working designer slot");
		prompt.Should().Contain("reads that slot - then omit `files`), so tell the user first.",
			because: "the server refuses to remove a slot something reads, so omitting files is then the only way to keep it");
		prompt.Should().Contain("`results` (the status codes a branch takes)",
			because: "the codes are what setFlowResults and flows[].results take");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt name the webService block a Call web service element reads back (Q14): every write member keeps its write shape, so the block is sent back unchanged, and serviceUId, serviceResolved, methodResolved, issues and parameters - the whole stored tree, unbound inputs included - are describe-only and draw a warning; methodResolved false over a service that could not be read means unchecked, not failing. A describe-then-modify round trip works only when the agent knows the block replays as is.")]
	public void DescribeProcess_ShouldDocumentTheWebServiceBlock_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("a webService element's webService block (the describe-only serviceUId, serviceResolved, methodResolved, issues and parameters - the stored tree, unbound inputs included - draw a warning when it is sent back unchanged",
			because: "the read-back members are describe-only and the block replays in its write shape");
		toolText.Should().Contain("sent back unchanged; get-guidance name=process-web-service owns the block)",
			because: "the contract must route the block to the guide that owns it");
		prompt.Should().Contain("A `webService` element (the designer's \"Call web service\") carries its `webService` block",
			because: "the prompt lists every configuration block the tool reports");
		prompt.Should().Contain("parameter), `direction`, `type`, nested `items` and the `required`, `bound` and `result` flags.",
			because: "the prompt must say what one node of the stored tree carries");
		prompt.Should().Contain("unless an issue says the service could not be read: then nothing was checked and",
			because: "methodResolved false over an unreadable service means unchecked, not a failing call");
		prompt.Should().Contain("To resubmit, send the block back unchanged: `serviceUId`,",
			because: "the prompt must match the tool contract on the resubmit rule");
		prompt.Should().Contain("`get-guidance name=process-web-service` owns the block.",
			because: "the prompt routes the block to the guide that owns it");
		prompt.Should().Contain("Four blocks do not replay as they are:",
			because: "every block that is not a no-op replay is listed");
		prompt.Should().Contain("and a stored `method` whose letter case",
			because: "a case-drifted stored method turns a replay into a retarget, as the bundled package does");
	}

	[Test]
	[Category("Unit")]
	[Description("The describe contract and its prompt name the fileProcessing block a Process file element reads back, its three groups, and the describe-only members to remove before resubmitting: the server reports actionStored, outputs, issues, bindingLevels, report.caption, report.convertToPdf and each value source's display beside the write members, and none of them is a write member, so a describe-then-modify round trip works only when the agent knows which members to drop.")]
	public void DescribeProcess_ShouldDocumentTheFileProcessingBlock_WhenToolContractIsRead() {
		// Arrange
		string toolText = ReadDescribeToolDescription();

		// Act
		string prompt = DescribeProcessPrompt.DescribeProcessGuidance("UsrProcess_493d4c9", "dev");

		// Assert
		toolText.Should().Contain("a fileProcessing element's fileProcessing block (the Process file element: its ONE group is its variant",
			because: "the describe contract must say which block a Process file element reports and what selects its variant");
		toolText.Should().Contain("attachments (Object attachments), report (Generated report) or files (Process parameter)",
			because: "the contract must name the three groups a described element can carry");
		toolText.Should().Contain("with the record scope in attachments.recordId or report.recordId rather than the filter",
			because: "both groups lift the record scope out of the stored filter");
		toolText.Should().Contain("the describe-only actionStored, outputs, issues, report.caption, report.convertToPdf, bindingLevels and each value source's display are removed before resubmitting (sent back, they are ignored with a warning)",
			because: "those members are read-back only, so a resubmitted block must not carry them");
		toolText.Should().Contain("get-guidance name=process-files owns the block",
			because: "the contract must route the block to the guide that owns it");
		prompt.Should().Contain("A `fileProcessing` element (the designer's \"Process file\") carries its `fileProcessing` block",
			because: "the prompt lists every configuration block the tool reports");
		prompt.Should().Contain("in those terms. Its describe-only members (`actionStored`, `outputs`, `issues`, `report.caption`,",
			because: "the prompt must match the tool contract on the describe-only members");
		prompt.Should().Contain("`report.convertToPdf`, `bindingLevels`, and each value source's `display`) are removed before",
			because: "the two variants' describe-only members are named as well");
		prompt.Should().Contain("`report` for Generated report - which printable, for which record, how its files",
			because: "the prompt narrates the Generated report group");
		prompt.Should().Contain("are named; `files` for Process parameter - which files it copies), plus `action` and `saveTo`.",
			because: "the prompt narrates the Process parameter group");
		prompt.Should().Contain("sent back, they are ignored with a warning.",
			because: "the prompt states the same fallback as the contract, so neither surface claims a resubmitted read-back member is refused or applied");
		prompt.Should().Contain("`outerOnly` fails at run time, and with `none` the process cannot start.",
			because: "a Process parameter element whose Files is bound to nothing is rejected by the platform's start-time validation, so the process never runs - it does not copy nothing and succeed");
		prompt.Should().NotContain("`none` copies nothing",
			because: "that was the earlier, unmeasured claim");
	}
}
