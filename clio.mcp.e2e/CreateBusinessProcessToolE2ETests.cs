using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using Timers = Clio.Mcp.E2E.Support.Mcp.TimerStartE2ESupport;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for <c>create-business-process</c>. NOT in CI — run manually. The advertised-tool test
/// is hermetic; the functional test builds a real (uniquely named) process and is gated on a reachable
/// environment with the ProcessDesignService package and a writable "Custom" package.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
[NonParallelizable]
[Category(McpE2ECategories.ProcessDesigner)]
public sealed class CreateBusinessProcessToolE2ETests {

	private const string ToolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;

	// ENG-92127 element-output mapping tests need a user task that (a) ships in CrtBase — always installed on any
	// stand — and (b) exposes a scalar OUTPUT parameter (a valid mapping source). CheckCanExecuteOperationUserTask
	// resolves by name via ProcessUserTaskSchemaManager (the builder's full superset, not the palette subset), and
	// its Boolean output CanExecuteOperation is the source. Swap these two constants if a stand lacks it — e.g. the
	// palette task ActivityUserTask (alias performTask) with the Guid output ActivityResult.
	private const string SourceUserTaskName = "CheckCanExecuteOperationUserTask";
	private const string SourceOutputParameter = "CanExecuteOperation";

	// element->element pairing (AC#1): performTask (ActivityUserTask) exposes the Guid output ActivityResult, which
	// flows into CheckCanExecuteOperationUserTask's Guid input UserId (Guid<->Guid). Both tasks and this mapping are
	// live-verified on the stand. performTask is a built-in alias, so it ships wherever the designer does.
	private const string ElementSourceTaskType = "performTask";
	private const string ElementSourceOutput = "ActivityResult";
	private const string ElementTargetInput = "UserId";

	// Open edit page (ENG-92715). AccountPageV2 is the base product's Classic Account edit page and is registered
	// on the Accounts section, so it is inside the designer's own candidate set on any stand. It also belongs to an
	// UNTYPED object, which is what keeps these tests free of a recordType discriminator. Swap the pair if a stand
	// lacks it - any section-registered edit page of an untyped object works.
	private const string OpenEditPageName = "AccountPageV2";
	private const string OpenEditPageObject = "Account";

	// A lookup column present on Account on every environment, so the results list needs no seeded metadata.
	private const string OpenEditPageResultColumn = "Owner";

	// The column the result-BRANCH tests decide on. Its referenced lookup (AccountCategory) ships four rows in CrtBase
	// - A, B, C and D - captioned identically in every shipped culture, and the results an Open edit page offers are
	// every row of that lookup. Owner would offer every contact on the stand, so its captions are not fixed anywhere.
	private const string OpenEditPageBranchColumn = "AccountCategory";

	// A platform role present on every environment, so the name-resolution path can be exercised without seeding data.
	private const string OpenEditPagePerformerRole = "All employees";
	// A text column of that object, for the add-mode pre-filled value: a constant is only storable on a TEXT column.
	private const string OpenEditPageTextColumn = "Address";

	[Test]
	[Description("Starts the real clio MCP server and verifies create-business-process is discoverable via the get-tool-contract compact index (hermetic).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process is discoverable on the lazy surface")]
	public async Task CreateBusinessProcess_Should_Be_Advertised_By_Mcp_Server() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a uniquely named process from an inline descriptor.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a process from an inline descriptor")]
	public async Task CreateBusinessProcess_Should_BuildProcess_FromInlineDescriptor() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpE2e{Guid.NewGuid():N}";
		string descriptor = BuildDescriptor(processName);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a successful build should return a normal MCP tool result, not a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name (run against an environment with the ProcessDesignService package and a writable Custom package)");
		callResultJson.Should().Contain(CommandExecutionResult.CompileNotRequiredNote,
			because: "a clio-built process is interpreted and needs no compile; the success result carries the compile-not-required note over the real MCP path so an agent does not force compile-creatio (ENG-95706)");
		JsonObject digest = DescribedProcessGraph.ReadWriteDigest(callResult);
		JsonObject summary = digest["summary"]!.AsObject();
		summary["name"]!.GetValue<string>().Should().Be(processName,
			because: "a successful build carries the post-write digest of the saved process, so no describe is needed to confirm it (ENG-103023)");
		summary["checksum"]!.GetValue<string>().Should().MatchRegex("^[0-9a-f]{12}$",
			because: "the digest carries the content checksum a later describe can be compared with");
		summary["elements"]!.ToJsonString().Should().Contain("task1",
			because: "the summary lists the elements the build saved");
		summary["isActiveVersion"]!.GetValue<bool>().Should().BeTrue(
			because: "the digest states the version standing of what was written, and a new process is its own active version (review #9)");

		// Readback: describe the built process and confirm the structure is really there — a server that
		// returned success but built nothing would be caught here, unlike the success-echo assertion above.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("task1",
			because: "the read-back graph must contain the user-task element that was actually built");
		describeJson.Should().Contain("buildType",
			because: "describe returns the structured element graph (buildType tokens), confirming a real build rather than an echo");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a process from a descriptor sent as a JSON OBJECT rather than a string (ENG-100153), and describe reads it back. Before that change the binder refused the object before the tool ran, so an agent had to serialize and escape the descriptor through a shell.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a process from an object descriptor")]
	public async Task CreateBusinessProcess_Should_BuildProcess_FromAnObjectDescriptor() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpE2e{Guid.NewGuid():N}";
		using JsonDocument descriptor = JsonDocument.Parse(BuildDescriptor(processName));

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor.RootElement.Clone()
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a successful build from an object descriptor returns a normal MCP tool result, as the string form does");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().NotContain("invalid-parameter-type",
			because: "an object descriptor must bind; the refusal this replaces came from the binder, before the tool body");
		callResultJson.Should().Contain(processName,
			because: "a successful build from an object descriptor reports the created schema name, exactly as the string form does");
		callResultJson.Should().Contain(CommandExecutionResult.CompileNotRequiredNote,
			because: "the object form takes the same success path as the string form, compile-not-required note included (ENG-95706)");
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("task1",
			because: "the read-back graph must contain the element the object descriptor declared - an echo is not a build");
	}

	[Test]
	[Description("Over the real MCP path, with no Creatio needed, an OBJECT descriptor gets past the binder into the tool body: the call is answered by the tool's own environment check rather than by an invalid-parameter-type refusal (ENG-100153). This is the binder layer the unit tests reach only through an in-process SDK adapter.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process binds an object descriptor over the real server")]
	public async Task CreateBusinessProcess_Should_BindAnObjectDescriptor_BeforeTheToolRuns() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);
		using JsonDocument descriptor = JsonDocument.Parse(BuildDescriptor("UsrAccount_Onboard"));

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = "   ",
			["descriptor"] = descriptor.RootElement.Clone()
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().NotContain("invalid-parameter-type",
			because: "the object descriptor must bind rather than be refused as a non-string before the tool runs");
		callResultJson.Should().Contain("environment-name is required and cannot be empty",
			because: "the tool's own first guard answering proves the call reached the tool body with the object bound");
	}

	[Test]
	[Description("Over the real MCP path, with no Creatio needed, a descriptor that is neither an object nor a string holding one is refused by the tool with a message naming both accepted forms (ENG-100153).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a descriptor of the wrong JSON kind")]
	public async Task CreateBusinessProcess_Should_RefuseADescriptorOfTheWrongKind() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = "sandbox",
			["descriptor"] = new[] { 1, 2, 3 }
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain("descriptor must be a JSON object, or a string holding one",
			because: "an array is not a descriptor, and the refusal must name both forms the tool accepts");
		ToolText(callResult)
			.Should().Contain("\"exit-code\":1",
				because: "a descriptor of the wrong kind is a caller error, exit code 1 over the real server too - not -1, "
					+ "which means clio itself broke");
	}

	[Test]
	[Description("Over the real MCP path, with no Creatio needed, a call with no descriptor at all reaches the tool body and is refused there as a caller error, exit code 1 - not -1, which tells the caller that clio broke (ENG-100153). The unit tests reach the binder only in-process; this call also crosses the long-tail dispatch. The environment is unregistered, so a refusal that stopped firing could not reach a real Creatio.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a missing descriptor with exit code 1")]
	public async Task CreateBusinessProcess_Should_RefuseAMissingDescriptor_AsACallerError() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: false);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = $"clio-e2e-unregistered-{Guid.NewGuid():N}"
		});

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain("descriptor is required and cannot be empty",
			because: "an absent descriptor must reach the tool body and get its own refusal, not a binder error");
		ToolText(callResult)
			.Should().Contain("\"exit-code\":1",
				because: "a missing descriptor is a caller error fixed by sending one, exit code 1 over the real server "
					+ "too - not -1, which tells the caller that clio broke and a retry will not help");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process accepts the ENG-92127 type-mirror (typeFromElement) parameter, and describe-business-process reads the built process back with each parameter's direction surfaced.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process mirrors an element parameter's type and describe surfaces direction")]
	public async Task CreateBusinessProcess_Should_MirrorElementParameterType_AndSurfaceDirectionOnReadback() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpMapE2e{Guid.NewGuid():N}";
		string descriptor = BuildTypeMirrorDescriptor(processName);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});

		// Assert — the tool forwards the extended ENG-92127 contract and the server builds the process
		callResult.IsError.Should().NotBeTrue(
			because: "a descriptor using the typeFromElement type-mirror must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name (run against an environment with the ProcessDesignService package and the ActivityUserTask 'Recommendation' parameter)");

		// Readback: the type-mirror process parameter exists, and describe now surfaces each parameter's direction
		// (the clio DescribedParameter DTO no longer strips direction/isResult — ENG-92127 describe enhancement).
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("MirroredType",
			because: "the typeFromElement type-mirror created a process parameter cloning the element parameter's exact type");
		// The describe graph is embedded as an escaped JSON string in the tool result, so match a quote-free
		// substring (like the sibling readbacks Contain("task1")/Contain("buildType")) — a quoted "direction"
		// would appear as \"direction\" and never match.
		describeJson.Should().Contain("direction",
			because: "describe-business-process now surfaces each parameter's direction over the real MCP path (the clio DescribedParameter DTO no longer strips it), so a caller can tell an element's outputs from its inputs");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process maps a user-task element OUTPUT into a process parameter via a targetProcessParameter mapping (element->process, ENG-92127 AC#2); describe reads the process parameter and the element output back.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process maps an element output into a process parameter")]
	public async Task CreateBusinessProcess_Should_MapElementOutputIntoProcessParameter() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOutMapE2e{Guid.NewGuid():N}";
		string descriptor = BuildElementOutputToProcessDescriptor(processName);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});

		// Assert — the server accepts the element->process mapping (an invalid one would error) and reports the build
		callResult.IsError.Should().NotBeTrue(
			because: "mapping a compatible element output into a process parameter must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: $"a successful build reports the created schema name (run against an environment with CrtBase's {SourceUserTaskName})");

		// Readback: the target process parameter and the source element output are both present in the graph. The
		// binding value on the process parameter is an element-qualified meta-path built from UIds (not names), so we
		// assert the surfaced names + a successful build rather than substring-matching the meta-path.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("ProcResult",
			because: "the target process parameter that receives the element output is present in the read-back graph");
		describeJson.Should().Contain(SourceOutputParameter,
			because: "the element's output parameter (the mapping source) is surfaced by describe because it is a result/output");
	}

	[Test]
	[Description("Over the real MCP path, a build descriptor's mappings[] may carry an 'expression' source, and it is validated, stored and read back as a Script. The formula is checked by the PLATFORM at the pre-save gate, not by clio's package - from CrtProcessBuilder 1.4.0.41 the package does not look at it at all - so what this proves is that a valid formula survives the gate, is stored as a Script and reads back. The modify path had this coverage and create did not, while the floor was raised on both.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process stores a formula mapping that reads back")]
	public async Task CreateBusinessProcess_Should_StoreAndReadBackAFormulaMapping() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpCreateFormulaE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaMappingDescriptor(processName, "FormulaUtilities.Max(1, 2, 3)")
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "FormulaUtilities.Max is one of the four Creatio formula functions and its result fits a Float parameter, so the build must be accepted on the create path exactly as it is on modify");
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("FormulaUtilities.Max(1, 2, 3)",
			because: "the formula text must survive the save verbatim - the platform, not clio, decides its meaning");
		describeJson.Should().Contain("Script",
			because: "a formula is stored as a Script source, not a constant; that is how the runtime knows to evaluate it rather than read it");
	}

	[Test]
	[Description("Over the real MCP path, a build descriptor's formula whose result cannot become the target's declared type is refused BY THE SERVER, and the process is not created. Without this the create path would accept what modify refuses, and the difference would only surface at run time.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a formula the target type cannot hold")]
	public async Task CreateBusinessProcess_Should_RefuseAFormulaTheTargetTypeCannotHold() {
		// Arrange - the target is Integer and the formula is fractional.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpCreateBadFormulaE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildIntegerTargetFormulaDescriptor(processName, "1.5")
		});

		// Assert
		// NOT on callResult.IsError: measured null on this refusal, exactly as it is on success — every
		// sibling assertion in this fixture is deliberately NotBeTrue for that reason, so the flag carries no
		// signal here. What the description promises is that nothing was CREATED, so that is what is asserted.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("was not found",
			because: "the description promises the process is not created, and the refusal now comes from the "
				+ "whole-schema save gate rather than from the operation - so atomicity is newly load-bearing "
				+ "on this path and asserting only the message text would not notice a half-created schema. "
				+ "Asserted POSITIVELY on the not-found answer rather than as NotContain(processName): the "
				+ "not-found message quotes the name it looked for, so the negative form fails on a correct "
				+ "result");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("Int32",
			because: "the refusal must name the type the result cannot become, so the caller can correct the formula instead of guessing");
		callResultJson.Should().Contain("1.5",
			because: "the refusal must quote the expression, or the caller cannot find it in a multi-mapping "
				+ "descriptor. Deliberately a SUBSTRING and not equality to \"1.5\": the platform quotes the "
				+ "expression as its own converter left it, and the converter suffixes a fractional literal with m "
				+ "- measured, the message reads 'Error while executing expression \"1.5m\"'. An earlier version of "
				+ "this rationale claimed the text is quoted AS WRITTEN, which the same measurement disproves: a "
				+ "parameter reference is shown by the parameter NAME, not by the metapath the caller sent");
	}

	[Test]
	[Description("APD-21134: over the real MCP path, a formula naming DayOfWeek.Monday is refused BY THE SERVER, and clio adds a remedy after the platform's sentence; the two comparisons the remedy offers then build on the same stand. The D&M Leasing rehearsal lost about 14 minutes and three refusals to this name and to TimeZoneInfo.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process explains an unknown formula name, and its advice builds")]
	public async Task CreateBusinessProcess_Should_ExplainAnUnknownFormulaName_AndItsAdviceShouldBuild() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string refusedName = $"UsrClioBpUnknownNameE2e{Guid.NewGuid():N}";
		string builtName = $"UsrClioBpDayOfWeekE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult refused = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaMappingDescriptor(refusedName,
				"DateTime.UtcNow.DayOfWeek == DayOfWeek.Monday ? 1 : 0")
		});
		IgnoreWhenProcessBuilderIsBehind(ToolText(refused), "1.6.6.290");
		CallToolResult built = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFormulaMappingDescriptor(builtName,
				"(DateTime.UtcNow.DayOfWeek.ToString() == \"Monday\" || ((int)DateTime.UtcNow.DayOfWeek) == 1) ? 1 : 0")
		});

		try {
			// Assert
			ShouldBeRefused(refused, "the formula engine does not load the DayOfWeek type");
			string log = LogText(refused);
			log.Should().Contain("Parameter \"DayOfWeek\" not found",
				because: "the platform's own verdict still leads the message");
			log.Should().Contain(ProcessFormulaRefusal.DayOfWeekRemedy,
				because: "clio adds what to write instead");
			log.Should().Contain(ProcessFormulaRefusal.UsableNamesSentence,
				because: "clio adds the names a formula can use");
			ShouldHaveBuilt(built,
				"both comparisons the remedy offers must pass the same platform gate, or the remedy sends the caller "
				+ "into another refusal");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, builtName);
			if (!JsonSerializer.Serialize(await DescribeAsync(context, refusedName)).Contains("was not found")) {
				await DeleteProcessAsync(context.EnvironmentName!, refusedName);
			}
		}
	}

	[Test]
	[Description("Over the real MCP path, a generic userTask naming PreconfiguredPageUserTask is refused BY THE SERVER and the process is not created. That route can never carry the preconfiguredPage block, and before CrtProcessBuilder 1.6.6.88 it built green with no page, which failed at run time with an ItemNotFoundException. Needs CrtProcessBuilder 1.6.6.290 on the stand (the create and modify floor; the behaviour arrived in 1.6.6.88).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a generic userTask Pre-configured page")]
	public async Task CreateBusinessProcess_Should_RefuseAGenericUserTaskPreconfiguredPage() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpGenericPrePageE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildGenericPreconfiguredPageDescriptor(processName)
		});
		// The tool TEXT, not the serialized result: serializing escapes the apostrophes the message quotes with.
		string text = ToolText(callResult);
		// Before the try: when this fires nothing was built, and the cleanup's describe would be refused too.
		IgnoreWhenProcessBuilderIsBehind(text, "1.6.6.290");

		try {
			// Assert
			string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
			describeJson.Should().Contain("was not found",
				because: "the refusal must leave nothing behind - a saved process with an unconfigured page element is "
					+ "exactly the defect, so the message alone would not prove the fix");
			text.Should().Contain("PrePage1",
				because: "the refusal names the element the caller has to change");
			text.Should().Contain("type 'preconfiguredPage'",
				because: "the refusal names the only route that carries the page, its buttons and data sources");
			text.Should().Contain("get-process-page-facts",
				because: "the buttons and data sources are facts of the page, and the refusal says where to read them");
		} finally {
			// Only a regression leaves the page-less process behind; remove it then, and skip the slow remote
			// delete when the refusal held.
			if (!JsonSerializer.Serialize(await DescribeAsync(context, processName)).Contains("was not found")) {
				await DeleteProcessAsync(context.EnvironmentName!, processName);
			}
		}
	}

	[TestCase("AutoGeneratedPageUserTask", "Auto-generated page")]
	[TestCase("UserQuestionUserTask", "User dialog")]
	[Description("Over the real MCP path, a generic userTask naming AutoGeneratedPageUserTask or UserQuestionUserTask is refused BY THE SERVER and the process is not created. Nothing in CrtProcessBuilder can configure either task, and before 1.6.6.90 such an element built green and then waited forever at run time (measured: an empty page with only Close, and a dialog that cannot be saved). Needs CrtProcessBuilder 1.6.6.290 on the stand (the create and modify floor; the behaviour arrived in 1.6.6.90).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a user task it cannot configure")]
	public async Task CreateBusinessProcess_Should_RefuseAUserTaskItCannotConfigure(string userTaskName,
		string taskCaption) {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpUnconfigurableTaskE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSingleElementDescriptor(processName,
				"{\"name\":\"Ask1\",\"type\":\"userTask\",\"userTaskName\":\"" + userTaskName + "\"}")
		});
		string text = ToolText(callResult);
		// Before the try: when this fires nothing was built, and the cleanup's describe would be refused too.
		IgnoreWhenProcessBuilderIsBehind(text, "1.6.6.290");

		try {
			// Assert
			string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
			describeJson.Should().Contain("was not found",
				because: "the refusal must leave nothing behind - a saved process with a step nobody can complete is "
					+ "exactly the defect");
			text.Should().Contain("Ask1", because: "the refusal names the element the caller has to change");
			text.Should().Contain(taskCaption, because: "the refusal names the task that cannot be built");
			text.Should().Contain("'openEditPage'",
				because: "the refusal names the element type that lets a user fill in a record instead");
		} finally {
			if (!JsonSerializer.Serialize(await DescribeAsync(context, processName)).Contains("was not found")) {
				await DeleteProcessAsync(context.EnvironmentName!, processName);
			}
		}
	}

	[Test]
	[Description("Over the real MCP path, an element built WITHOUT its configuration block is not refused - building a skeleton and configuring it in a later call is supported - but the build answers with a warning naming the element and the setElement field that configures it. Before CrtProcessBuilder 1.6.6.90 a Read data element with no source built with no warning and failed on its first run. Needs CrtProcessBuilder 1.6.6.290 on the stand (the create and modify floor; the behaviour arrived in 1.6.6.90).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process warns about an element left without its block")]
	public async Task CreateBusinessProcess_Should_WarnAboutAnElementLeftWithoutItsBlock() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBareReadDataE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSingleElementDescriptor(processName,
				"{\"name\":\"Read1\",\"type\":\"readData\"}")
		});
		string text = ToolText(callResult);
		IgnoreWhenProcessBuilderIsBehind(text, "1.6.6.290");

		try {
			// Assert
			text.Should().Contain("created (UId:",
				because: "an unconfigured element is a warning, not a refusal - the skeleton is saved");
			text.Should().Contain("Read data 'Read1' has NO source object",
				because: "the caller must learn at build time that the element fails on its first run");
			text.Should().Contain("setElement.readData",
				because: "the warning names the operation that finishes the element in a later call");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, the ENG-103085 repro - a Read data whose filter is nested inside its readData block - is refused before anything is built and pointed to the element-level filter; the same element with the filter beside the block builds, and describe-business-process shows the filter decoded with its DataSourceFilters parameter. Before the fix the nested filter was dropped by the server's serializer, the process saved green and every run read the first record.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a filter nested inside readData and builds the element-level one")]
	public async Task CreateBusinessProcess_Should_RefuseAFilterNestedInReadData_AndBuildTheElementLevelOne() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string refusedName = $"UsrClioBpNestedFilterE2e{Guid.NewGuid():N}";
		string builtName = $"UsrClioBpElementFilterE2e{Guid.NewGuid():N}";
		const string filter = "{\"object\":\"Contact\",\"conditions\":[{\"column\":\"Id\",\"comparison\":\"equal\","
			+ "\"elementParameter\":{\"elementName\":\"ContactAddedSignal\",\"parameter\":\"RecordId\"}}]}";

		try {
			// Act
			string refused = ToolText(await CallToolAsync(context, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = BuildSignalReadDescriptor(refusedName,
					"\"readData\":{\"source\":\"Contact\",\"mode\":\"first\",\"filter\":" + filter + "}")
			}));
			string refusedDescribe = JsonSerializer.Serialize(await DescribeAsync(context, refusedName));
			string built = ToolText(await CallToolAsync(context, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = BuildSignalReadDescriptor(builtName,
					"\"readData\":{\"source\":\"Contact\",\"mode\":\"first\"},\"filter\":" + filter)
			}));
			DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, builtName));

			// Assert
			refused.Should().Contain("'readData.filter' is not a key of the 'readData' block",
				because: "the nested filter is refused instead of being dropped by the server");
			refused.Should().Contain("ELEMENT-level 'filter'", because: "the refusal points to where the filter belongs");
			refusedDescribe.Should().Contain("was not found", because: "a refused descriptor builds nothing");
			built.Should().Contain("created (UId:", because: "the element-level filter is the documented shape and builds");
			DescribedElement read = graph.Elements.Single(element => element.Name == "ReadFiledContact");
			read.Filter.Should().NotBeNull(because: "the element-level filter landed on the Read data element");
			read.Filter!.Conditions.Should().Contain(condition => condition.Column == "Id",
				because: "the decoded filter carries the Id condition bound to the signal's record");
			read.Parameters.Should().Contain(parameter => parameter.Name == "DataSourceFilters",
				because: "the filter is persisted in the element's DataSourceFilters parameter");
		} finally {
			if (!JsonSerializer.Serialize(await DescribeAsync(context, refusedName)).Contains("was not found")) {
				await DeleteProcessAsync(context.EnvironmentName!, refusedName);
			}
			if (!JsonSerializer.Serialize(await DescribeAsync(context, builtName)).Contains("was not found")) {
				await DeleteProcessAsync(context.EnvironmentName!, builtName);
			}
		}
	}

	private static string BuildSignalReadDescriptor(string processName, string readElementBody) =>
		"{\"name\":\"" + processName + "\",\"caption\":\"Clio BP Read Filter Placement E2E\",\"packageName\":\"Custom\","
		+ "\"elements\":[{\"name\":\"ContactAddedSignal\",\"type\":\"signalStart\","
		+ "\"signal\":{\"entity\":\"Contact\",\"on\":\"added\"}},"
		+ "{\"name\":\"ReadFiledContact\",\"type\":\"readData\"," + readElementBody + "},"
		+ "{\"name\":\"EndEvent1\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"ContactAddedSignal\",\"target\":\"ReadFiledContact\"},"
		+ "{\"source\":\"ReadFiledContact\",\"target\":\"EndEvent1\"}]}";

	/// <summary>The tool's text content, unescaped - the serialized result escapes the quotes messages use.</summary>
	private static string ToolText(CallToolResult callResult) =>
		string.Join(" ", callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));

	private static string BuildSingleElementDescriptor(string processName, string elementJson) =>
		"{\"name\":\"" + processName + "\",\"caption\":\"Clio BP Unconfigured Element E2E\","
		+ "\"packageName\":\"Custom\","
		+ "\"elements\":[{\"name\":\"StartEvent1\",\"type\":\"startEvent\"}," + elementJson + ","
		+ "{\"name\":\"EndEvent1\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"StartEvent1\",\"target\":\"" + ElementName(elementJson) + "\"},"
		+ "{\"source\":\"" + ElementName(elementJson) + "\",\"target\":\"EndEvent1\"}]}";

	private static string ElementName(string elementJson) =>
		JsonDocument.Parse(elementJson).RootElement.GetProperty("name").GetString()!;

	private static string BuildGenericPreconfiguredPageDescriptor(string processName) =>
		"{\"name\":\"" + processName + "\",\"caption\":\"Clio BP Generic Pre-configured Page E2E\","
		+ "\"packageName\":\"Custom\","
		+ "\"elements\":[{\"name\":\"StartEvent1\",\"type\":\"startEvent\"},"
		+ "{\"name\":\"PrePage1\",\"type\":\"userTask\",\"userTaskName\":\"PreconfiguredPageUserTask\"},"
		+ "{\"name\":\"EndEvent1\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"StartEvent1\",\"target\":\"PrePage1\"},"
		+ "{\"source\":\"PrePage1\",\"target\":\"EndEvent1\"}]}";

	private static string BuildFormulaMappingDescriptor(string processName, string expression) =>
		"{\"name\":\"" + processName + "\",\"caption\":\"Clio BP Create Formula E2E\",\"packageName\":\"Custom\","
		+ "\"elements\":[{\"name\":\"StartEvent1\",\"type\":\"startEvent\"},"
		+ "{\"name\":\"EndEvent1\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"StartEvent1\",\"target\":\"EndEvent1\"}],"
		+ "\"parameters\":[{\"name\":\"Sum\",\"type\":\"Float\",\"direction\":\"Variable\"}],"
		+ "\"mappings\":[{\"targetProcessParameter\":\"Sum\",\"expression\":\""
		+ expression.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}]}";

	private static string BuildIntegerTargetFormulaDescriptor(string processName, string expression) =>
		"{\"name\":\"" + processName + "\",\"caption\":\"Clio BP Create Bad Formula E2E\",\"packageName\":\"Custom\","
		+ "\"elements\":[{\"name\":\"StartEvent1\",\"type\":\"startEvent\"},"
		+ "{\"name\":\"EndEvent1\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"StartEvent1\",\"target\":\"EndEvent1\"}],"
		+ "\"parameters\":[{\"name\":\"Count\",\"type\":\"Integer\",\"direction\":\"Variable\"}],"
		+ "\"mappings\":[{\"targetProcessParameter\":\"Count\",\"expression\":\""
		+ expression.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}]}";

	[Test]
	[Description("Over the real MCP path, create-business-process REJECTS an element->process mapping whose types are incompatible (a Boolean element output into an Integer process parameter), enforcing the ENG-92127 type-compatibility rule (AC#3).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process rejects an incompatible-type mapping")]
	public async Task CreateBusinessProcess_Should_RejectMapping_WhenTypesAreIncompatible() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBadTypeE2e{Guid.NewGuid():N}";
		string descriptor = BuildIncompatibleTypeMappingDescriptor(processName);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});

		// Assert — the type-compatibility gate rejects a Boolean source into an Integer target; the server's rejection
		// message (authored in ProcessMappingService) is surfaced through the MCP result (verified live on the stand
		// for the equivalent modify-business-process addMapping: "... incompatible data value types ...").
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("incompatible",
			because: "mapping a Boolean element output into an Integer process parameter must be rejected by the type-compatibility check");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process REJECTS a self-referential parameter mapping (a process parameter mapped to itself) with the platform's circular-dependency validation — the pre-save interpretation-validation gate, which the per-mapping type check cannot catch.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process rejects a self-referential (circular) parameter mapping")]
	public async Task CreateBusinessProcess_Should_RejectSelfReferentialMapping_WithCircularDependency() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpCycleE2e{Guid.NewGuid():N}";
		string descriptor = BuildSelfReferentialMappingDescriptor(processName);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});

		// Assert — the pre-save platform interpretation-validation gate rejects the self-referential mapping.
		// Requires a stand whose CrtProcessBuilder package includes the pre-save validation gate.
		string callResultJson = JsonSerializer.Serialize(callResult);
		// Primary, culture-stable: the clio-authored prefix that ONLY the gate emits (ProcessSchemaValidator) — proves
		// the gate fired regardless of the stand's profile culture (the platform's own message below is localizable).
		callResultJson.Should().Contain("Process validation failed",
			because: "the pre-save gate rejected the schema (clio-authored, culture-independent marker)");
		// Secondary: the specific platform rule. Platform-localized text, so this holds on an English-culture sandbox.
		callResultJson.Should().Contain("circular dependency",
			because: "a process parameter mapped to itself forms a circular dependency the platform rejects on save (a case the per-mapping type check does not detect)");
		// The rejected build must leave NO orphaned schema — describe reports the clio-owned 'was not found' message.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("was not found",
			because: "a rejected build is rolled back, leaving no orphaned schema on the stand");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process maps one element's OUTPUT into ANOTHER element's INPUT (element->element, ENG-92127 AC#1): performTask's Guid output ActivityResult into CheckCanExecuteOperationUserTask's Guid input UserId; describe reads the target element's input back bound to the source element's output.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process maps one element's output into another element's input")]
	public async Task CreateBusinessProcess_Should_MapElementOutputIntoAnotherElementInput() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpElemMapE2e{Guid.NewGuid():N}";
		string descriptor = BuildElementToElementDescriptor(processName);

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		});

		// Assert — the server accepts the element->element mapping (an invalid one would error) and reports the build
		callResult.IsError.Should().NotBeTrue(
			because: "mapping one element's output into another element's compatible input must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name");

		// Readback: the target element's input parameter and the source element's output are both present in the
		// graph. The binding on the input is an element-qualified meta-path built from UIds (not names), so we assert
		// the surfaced names + a successful build rather than substring-matching the meta-path.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain(ElementTargetInput,
			because: "the target element's input parameter that receives the mapping is present in the read-back graph");
		describeJson.Should().Contain(ElementSourceOutput,
			because: "the source element's output parameter (the mapping source) is surfaced by describe because it is a result/output");
	}

	[Test]
	[Description("Over the real MCP path: a parameter built with a constant default value reads back with source ConstValue.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process persists a constant default value on a parameter")]
	public async Task CreateBusinessProcess_Should_PersistConstantDefault_OnParameter() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpDefaultE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithDefault(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(because: "building a process with a constant default must succeed");
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("ConstValue",
			because: "the parameter's constant default is persisted and reads back as a ConstValue source");
		describeJson.Should().Contain("Retries",
			because: "the defaulted parameter is present in the read-back graph");
	}

	[Test]
	[Description("Over the real MCP path: a parameter built with a caption and description reads both back via describe.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process persists caption and description on a parameter")]
	public async Task CreateBusinessProcess_Should_PersistCaptionAndDescription_OnParameter() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpDescE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptorWithDescription(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "building a process with a parameter caption + description must succeed");
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("Customer note",
			because: "the parameter caption is persisted and read back by describe-business-process");
		describeJson.Should().Contain("Free-text note about the customer",
			because: "the parameter description is persisted and read back by describe-business-process");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a signalStart with a data source filter, and describe-business-process reads the filter back (round-trip).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a filtered signal start and describe reads the filter back")]
	public async Task CreateBusinessProcess_Should_BuildSignalStartFilter_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFilterE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFilteredDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a signalStart with a data source filter must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name (run against an environment with the ProcessDesignService package and a writable Custom package)");

		// Readback: describe and confirm the signal-start filter round-tripped. The distinctive constant value proves
		// the filter both serialized on build AND decoded back on describe — not merely that a signalStart exists.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("ClioFilterProbe",
			because: "describe-business-process decodes the signalStart EntityFilters back into the filter descriptor, so the distinctive filter value round-trips");
	}

	[Test]
	[Description("Over the real MCP path, a Read data element with a plain record filter is described with its filter DECODED, the server's filterDecodedCompletely true, and the raw platform FilterGroup of its DataSourceFilters parameter left out and marked rather than repeated (ENG-99970: the raw value was 16-27% of a measured describe result). Needs CrtProcessBuilder 1.6.6.39 on the stand; an older package does not judge the decode and the raw value stays.")]
	[AllureTag(ToolName)]
	[AllureName("describe-business-process leaves out a completely decoded Read data filter's raw value")]
	public async Task CreateBusinessProcess_Should_DescribeAReadDataFilter_WithoutItsRawValue() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpReadFilterE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFilteredReadDataDescriptor(processName)
		});
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));

		// Assert
		JsonSerializer.Serialize(callResult).Should().Contain(processName,
			because: "a Read data element with a record filter must build (run against an environment with a writable Custom package)");
		DescribedElement read = graph.Elements.Single(element => element.Name == "ReadContact1");
		read.Filter.Should().NotBeNull(because: "the Read data element's filter is decoded");
		read.Filter!.Conditions.Should().Contain(condition => condition.Value == "ClioReadFilterProbe",
			because: "the decoded filter carries the condition value");
		read.FilterDecodedCompletely.Should().BeTrue(
			because: "a plain contains condition is carried back without loss, and the server says so");
		DescribedParameter raw = read.Parameters.Single(parameter => parameter.Name == "DataSourceFilters");
		raw.Value.Should().BeNull(because: "the raw FilterGroup duplicates a completely decoded filter and is left out");
		raw.ValueOmitted.Should().Be("decoded into the element's filter",
			because: "the parameter says where its left-out value is, so it does not read as empty");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a signalStart filter using a relative-date macro (Today), an integer date-part (Year(CreatedOn) = 2026) and a Time-of-day date-part (HourMinute(CreatedOn) = 14:30), and describe-business-process reads the macro and both date-parts back (round-trip of the extended filter vocabulary).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a macro + date-part filter and describe reads them back")]
	public async Task CreateBusinessProcess_Should_BuildSignalStartFilterWithMacroAndDatePart_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpFilterVocabE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildMacroAndDatePartFilteredDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a signalStart filter using a macro and a date-part must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name (run against an environment with the ProcessDesignService package and a writable Custom package)");

		// Readback: describe and confirm BOTH extended-vocabulary fields round-tripped. A macro or date-part that
		// serialized on build but was dropped by either descriptor DTO on decode would be caught here — the same
		// both-sides drop that silently lost macros before clio's DescribedFilterCondition carried them.
		string describeJson = JsonSerializer.Serialize(await DescribeAsync(context, processName));
		describeJson.Should().Contain("Today",
			because: "the relative-date macro round-trips: describe decodes the right-hand Macros function back to macro=Today");
		describeJson.Should().Contain("datePart",
			because: "the left-hand date-part modifier round-trips: describe decodes the DatePart function and surfaces the datePart field");
		describeJson.Should().Contain("Year",
			because: "the date-part name round-trips on read-back (Year(CreatedOn) = 2026)");
		describeJson.Should().Contain("HourMinute",
			because: "the Time-valued date-part round-trips on read-back (time-of-day comparison HourMinute(CreatedOn) = 14:30)");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a signalStart restricted to a tracked-change column (on:modified, changedColumns:[Name]), and describe-business-process reads the tracked column back (round-trip).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a column-restricted signal start and describe reads the tracked column back")]
	public async Task CreateBusinessProcess_Should_BuildSignalStartTrackedColumns_AndReadThemBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSignalColsE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildTrackedColumnsDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a signalStart restricted to specific changed columns must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name (run against an environment with the ProcessDesignService package and a writable Custom package)");

		// Readback: describe and confirm the tracked column round-tripped. Build resolves the column NAME to its column
		// UId; describe decodes that UId back to the name — a drop on either side (package or clio DTO) is caught here,
		// not merely that a signalStart exists. Asserted on the typed graph (not a substring of the serialized
		// envelope), so a wrong or extra column cannot slip through on an incidental token match.
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedSignal signal = graph.Elements.Single(element => element.Name == "SignalStart1").Signal;
		signal.Should().NotBeNull(because: "describe reports the signal start's record trigger");
		signal.On.Should().Be("modified", because: "the trigger type round-trips");
		signal.ChangedColumns.Should().BeEquivalentTo(new[] { "Name" },
			because: "exactly the requested tracked column round-trips: build resolves it to its column UId and describe decodes that UId back to the name");
	}

	// A signal-start process whose EntityFilters carry a distinctive constant value, so the describe read-back can
	// prove the filter round-tripped (build serialize -> describe decode) rather than just that a signalStart exists.
	// Contact.Name is a base column present on every stand.
	// A Read data element whose record filter carries a distinctive constant, so the describe read-back can show
	// the value arrived through the DECODED filter while the raw DataSourceFilters value was left out.
	private static string BuildFilteredReadDataDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Read Filter E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "ReadContact1", "type": "readData", "caption": "Read the probe contact",
		      "readData": { "source": "Contact", "mode": "first" },
		      "filter": { "object": "Contact", "logicalOperation": "and",
		        "conditions": [ { "column": "Name", "comparison": "contains", "value": "ClioReadFilterProbe" } ] } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "ReadContact1" },
		    { "source": "ReadContact1", "target": "EndEvent1" }
		  ]
		}
		""";

	private static string BuildFilteredDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Filter E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart", "signal": { "entity": "Contact", "on": "added" },
		      "filter": { "object": "Contact", "logicalOperation": "and",
		        "conditions": [ { "column": "Name", "comparison": "contains", "value": "ClioFilterProbe" } ] } },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A signal-start filter exercising the extended vocabulary over the real MCP path: a relative-date MACRO
	// (CreatedOn = Today, a right-hand Macros function), an integer DATE-PART (Year(CreatedOn) = 2026) and a
	// Time-of-day DATE-PART (HourMinute(CreatedOn) = 14:30, compared against a Time value). CreatedOn is a base
	// DateTime column on every entity, so this runs on any stand. All conditions must survive the
	// build-serialize -> describe-decode round-trip on BOTH the package and clio descriptor DTOs.
	private static string BuildMacroAndDatePartFilteredDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Filter Vocab E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart", "signal": { "entity": "Contact", "on": "modified" },
		      "filter": { "object": "Contact", "logicalOperation": "and",
		        "conditions": [
		          { "column": "CreatedOn", "comparison": "equal", "macro": "Today" },
		          { "column": "CreatedOn", "comparison": "equal", "datePart": "Year", "value": "2026" },
		          { "column": "CreatedOn", "comparison": "equal", "datePart": "HourMinute", "value": "14:30" }
		        ] } },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	// ENG-91853's whole build-path contract in one descriptor, over the real MCP path: an exclusiveGateway
	// ELEMENT (a type token the package refused before 1.4.0.58), flows[].kind on all three kinds, and a
	// flows[].condition written as a parameter NAME — which is the only way a caller can write one here,
	// because the parameter's UId is generated by this same call. Nothing else in this suite sends any of
	// these fields, so a binder that silently dropped kind or condition would go unnoticed everywhere.
	//
	// It now also carries flows[].label on all three kinds, for the same reason and with a sharper
	// version of it: a dropped label is the failure the whole field exists to prevent (two identical
	// unlabelled arrows), it is invisible in metadata because a caption lives in the schema RESOURCES,
	// and the unit tests construct these records positionally in C# so the JSON member name is
	// exercised nowhere else.
	private static string BuildGatewayAndDeclaredBranchDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Gateway Branch E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Decide", "type": "exclusiveGateway", "caption": "Check the amount" },
		    { "name": "EndApprove", "type": "endEvent", "caption": "Approval path" },
		    { "name": "EndFast", "type": "endEvent", "caption": "Fast-track path" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Decide", "label": "Amount known" },
		    { "source": "Decide", "target": "EndApprove", "kind": "conditional",
		      "condition": "[#AmountParameter#] > 100", "label": "Above the threshold" },
		    { "source": "Decide", "target": "EndFast", "kind": "default", "label": "Everything else" }
		  ],
		  "parameters": [
		    { "name": "AmountParameter", "type": "Integer", "direction": "In", "caption": "Amount" }
		  ]
		}
		""";

	[Test]
	[Description("APD-21126: over the real MCP path, a flow condition that is short as written but longer than the 2048 characters allowed for stored process text once its parameter names are expanded is refused BY THE SERVER before anything is saved, and clio reports the refusal as nothing applied (diagnostic side-effect none). The D&M Leasing rehearsal hit this refusal, clio answered side-effect unknown, and the author was told part of the change might be on the site.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process reports an expanded-length refusal as nothing applied")]
	public async Task CreateBusinessProcess_Should_ReportAnExpandedLengthRefusal_AsNothingApplied() {
		// Arrange - 30 references to one parameter: about 800 characters as written, far under the limit a check
		// of the sent text applies, and about 2 900 once each name becomes its 89-character meta path.
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpExpandedLengthE2e{Guid.NewGuid():N}";
		string condition = string.Join(" || ",
			Enumerable.Range(1, 30).Select(index => $"[#AmountParameter#] > {index}"));

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildGatewayDescriptorWithCondition(processName, condition)
		});
		IgnoreWhenProcessBuilderIsBehind(ToolText(callResult), "1.6.6.293");

		try {
			// Assert
			ShouldBeRefused(callResult,
				"the condition is longer than stored process text may be once its parameter names are expanded");
			string log = LogText(callResult);
			log.Should().Contain("after expanding its parameter names",
				because: "the refusal says the limit applies to the expanded text, which the caller cannot see");
			log.Should().Contain("Nothing was saved.",
				because: "the length check runs in the build pipeline, before the save is attempted");
			ShouldSayNothingWasApplied(callResult);
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "the answer says nothing was applied, so the process must not exist");
		} finally {
			// Unconditional: the delete reports rather than throws, so a describe here could only mask the failure.
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, a process name without the site's object prefix passes every check of the builder and is refused inside the platform's save. The builder then reads the database, finds no row of the process and answers failed-rolled-back, so clio reports nothing applied (diagnostic side-effect none).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process reports a save the platform refused as nothing applied")]
	public async Task CreateBusinessProcess_Should_ReportASaveThePlatformRefused_AsNothingApplied() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"ClioBpRefusedSaveE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDescriptor(processName)
		});
		IgnoreWhenProcessBuilderIsBehind(ToolText(callResult), "1.6.6.293");

		try {
			if (LogText(callResult).Contains($"Process '{processName}' created", StringComparison.Ordinal)) {
				string reason = $"'{context.EnvironmentName}' has no SchemaNamePrefix, so its save refuses no name.";
				if (TestConfiguration.Load().RequireProcessBuilder) {
					Assert.Fail(reason + " The process-designer lane needs one: no other test there gets a refusal from "
						+ "inside the save.");
				}
				Assert.Ignore(reason);
			}

			// Assert
			ShouldBeRefused(callResult, "the platform saves no object whose code lacks the site's prefix");
			string log = LogText(callResult);
			log.Should().Contain("must start with", because: "the refusal is the platform's own, raised inside the save");
			log.Should().Contain("Nothing was left behind.",
				because: "the builder adds this only after a save it attempted, once it has read the database");
			log.Should().NotContain("Nothing was saved.",
				because: "that is the builder's answer to a request it refuses before the save");
			ShouldSayNothingWasApplied(callResult);
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "the answer says nothing was applied, so the process must not exist");
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	private static void ShouldSayNothingWasApplied(CallToolResult callResult) {
		RefusedBuild refusal = EntitySchemaStructuredResultParser.Extract<RefusedBuild>(callResult);
		refusal.Diagnostic.Should().NotBeNull(
			because: "a failed write tool result carries a diagnostic beside its site-response");
		refusal.Diagnostic!.SideEffect.Should().Be("none",
			because: "the builder refused the one write clio sent and its outcome says nothing is stored; unknown "
				+ "would tell the author part of the change may be on the site");
		refusal.Diagnostic.RetryAdvice.Should().Be(Clio.Common.DataWriteDiagnostic.ApplicationLeftNothingAdvice,
			because: "the advice says the site checked and left nothing, not that it refused without processing");
	}

	private sealed record RefusedBuild(
		[property: System.Text.Json.Serialization.JsonPropertyName("diagnostic")] RefusalDiagnostic? Diagnostic);

	private sealed record RefusalDiagnostic(
		[property: System.Text.Json.Serialization.JsonPropertyName("side-effect")] string? SideEffect,
		[property: System.Text.Json.Serialization.JsonPropertyName("retry-advice")] string? RetryAdvice);

	private static string BuildGatewayDescriptorWithCondition(string processName, string condition) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Expanded Length E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Decide", "type": "exclusiveGateway" },
		    { "name": "EndMatched", "type": "endEvent" },
		    { "name": "EndOther", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Decide" },
		    { "source": "Decide", "target": "EndMatched", "kind": "conditional", "condition": "{{condition}}" },
		    { "source": "Decide", "target": "EndOther", "kind": "default" }
		  ],
		  "parameters": [
		    { "name": "AmountParameter", "type": "Integer", "direction": "In", "caption": "Amount" }
		  ]
		}
		""";

	[Test]
	[Description("Over the real MCP path, create-business-process builds an exclusiveGateway ELEMENT with a declared conditional branch and a declared default branch, and the condition — written as a parameter NAME — comes back EXPANDED into its UId meta-path. This is the only e2e that sends flows[].kind, flows[].condition or a gateway type token at all; the unit tests construct those records positionally in C#, so the JSON binder is never exercised by them and a renamed or mistyped property would drop the value with the whole suite green.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a gateway with declared branches and expands a named condition")]
	public async Task CreateBusinessProcess_Should_BuildDeclaredBranches_AndExpandTheNamedCondition() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpGatewayE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildGatewayAndDeclaredBranchDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a gateway element with declared branches must build without a transport error");
		JsonSerializer.Serialize(callResult).Should().Contain(processName,
			because: "a successful build reports the created schema name");

		// Readback on the typed graph, because every one of these can fail silently: a dropped `kind` leaves a
		// plain flow that describe still reports, and an unexpanded condition is stored verbatim and only fails
		// later, at run time, on a graph that looked correct at every earlier step.
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedFlow conditional = graph.Flows.Single(f => f.Source == "Decide" && f.Target == "EndApprove");
		DescribedFlow fallback = graph.Flows.Single(f => f.Source == "Decide" && f.Target == "EndFast");

		conditional.Kind.Should().Be("conditional",
			because: "flows[].kind has to survive the JSON binder, the build and the save - dropped, this reads "
				+ "back as 'sequence' and the branch silently never branches");
		fallback.Kind.Should().Be("default",
			because: "the default marker is a separate field from the condition and is dropped independently");
		conditional.Condition.Should().Contain("[Parameter:",
			because: "the NAME the caller wrote must be expanded into the UId meta-path the runtime evaluates - "
				+ "this is the only route by which a build-path condition can reference a parameter at all");
		conditional.Condition.Should().NotContain("AmountParameter",
			because: "a condition still carrying the bare name was never expanded, and the platform would refuse "
				+ "it at run time on a process that built and described cleanly");
		conditional.Condition.Should().EndWith("> 100",
			because: "only the token is rewritten - the operator and the literal around it must survive verbatim");

		// The labels, on the same read-back. A dropped one is silent in the worst way: the process builds,
		// describes and RUNS correctly, and the only symptom is a diagram a human cannot read.
		conditional.Label.Should().Be("Above the threshold",
			because: "flows[].label has to survive the JSON binder, the build, the resource extraction and the "
				+ "read-back - and it is stored in the schema RESOURCES, not in metadata, so no metadata check "
				+ "anywhere else in this suite would notice it missing");
		fallback.Label.Should().Be("Everything else",
			because: "a default branch carries a label as readily as a conditional one, and this is the pair "
				+ "whose two arrows are otherwise indistinguishable");
		graph.Flows.Single(f => f.Source == "Start1" && f.Target == "Decide").Label.Should()
			.Be("Amount known",
				because: "a plain sequence flow takes a label through the same field - it is unusual in the "
					+ "shipped corpus, not unsupported");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a signalStart with a DELETE trigger (on:deleted) and describe-business-process reads the trigger back as 'deleted' (round-trip of the third record-event type).")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a delete-trigger signal start and describe reads it back")]
	public async Task CreateBusinessProcess_Should_BuildSignalStartDeleteTrigger_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSignalDelE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildDeleteTriggerDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a signalStart with a record-deleted trigger must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(processName,
			because: "a successful build reports the created schema name (run against an environment with the ProcessDesignService package and a writable Custom package)");

		// Readback: the delete trigger must survive save->reload and decode back to the canonical token. A change type
		// dropped or coerced to the 'modified' default on either side is caught here.
		// Asserted on the typed graph so the trigger token is checked exactly, not matched incidentally anywhere in the
		// serialized envelope.
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedSignal signal = graph.Elements.Single(element => element.Name == "SignalStart1").Signal;
		signal.Should().NotBeNull(because: "describe reports the signal start's record trigger");
		signal.On.Should().Be("deleted",
			because: "the record-deleted trigger round-trips: it persists on save, is decoded back to the 'deleted' token, and is not coerced to the default 'modified'");
		signal.ChangedColumns.Should().BeNull(because: "a delete trigger carries no tracked columns");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process honours the element-level useBackgroundMode override — false on a signalStart (whose kind default is true) and true on a plain userTask — and describe-business-process reports the flag per element.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process applies useBackgroundMode per element and describe reads it back")]
	public async Task CreateBusinessProcess_Should_ApplyElementBackgroundMode_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpBgModeE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildBackgroundModeDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an element-level useBackgroundMode override must build without a transport error");
		JsonSerializer.Serialize(callResult).Should().Contain(processName,
			because: "a successful build reports the created schema name");

		// Readback: the flag must persist per element — the signalStart override to false (against its own default of
		// true) is the meaningful assertion; a dropped override would read back as true.
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		graph.Elements.Single(element => element.Name == "SignalStart1").UseBackgroundMode.Should().BeFalse(
			because: "an explicit useBackgroundMode:false must override the signal start's own background-mode default and survive the save");
		graph.Elements.Single(element => element.Name == "task1").UseBackgroundMode.Should().BeTrue(
			because: "the flag is element-level: an explicit true on a plain user task must persist too");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds a sendEmail element with a custom-message HTML body, and describe-business-process reads the body back (round-trip): the element resolves to the sendEmail build type and its Body parameter carries the distinctive HTML verbatim.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a sendEmail HTML body and describe reads it back")]
	public async Task CreateBusinessProcess_Should_BuildSendEmailHtmlBody_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpSendEmailE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildSendEmailDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a sendEmail element with a custom-message HTML body must build without a transport error");
		string callResultJson = JsonSerializer.Serialize(callResult);
		// The success LINE, not merely the name: the command logs "Building process '<name>'..." before it calls the
		// server, so a name match alone also passes when the build then FAILS - which lets a rejected descriptor reach
		// the describe parser and surface as an unrelated parse error instead of the real server message.
		callResultJson.Should().Contain("created (UId:",
			because: "only a genuinely successful build logs the created-schema line (run against an environment with the ProcessDesignService package that supports the sendEmail element)");

		// Readback proves the FULL macro round-trip on a real server: the author wrote [[param:ClioProbeParam]] in the
		// body, the server RESOLVED it into a platform <img data-value="[#…#]"> token on build, and describe DECODES it
		// back into the same [[param:…]] author form on read. describe echoes the decoded HTML on the email block's own
		// `body` field (not just the hasBody flag, and not only via the value-bearing Body parameter) — so this asserts
		// the [Description]/IProcessDescriber contract that `body` round-trips, which no unit test can verify end to end.
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedElement sendEmail = graph.Elements.Single(element => element.Name == "SendEmail1");
		sendEmail.BuildType.Should().Be("sendemail",
			because: "a Send email element round-trips to the dedicated sendEmail build token, not the generic userTask");
		sendEmail.Email.Should().NotBeNull(
			because: "describe surfaces a Send email element's configuration in its own email block");
		sendEmail.Email.HasBody.Should().BeTrue(
			because: "hasBody is the email block's lightweight presence flag for a custom-message body");
		sendEmail.Email.Body.Should().NotBeNullOrWhiteSpace(
			because: "describe now echoes the decoded body HTML on the email block, not only the hasBody flag");
		sendEmail.Email.Body.Should().Contain("ClioSendEmailProbe",
			because: "the custom-message HTML body round-trips through build and describe");
		sendEmail.Email.Body.Should().Contain("[[param:ClioProbeParam]]",
			because: "the body macro was resolved into a platform token on build and DECODED back into its "
				+ "[[param:…]] author form on describe — the full encode/decode round-trip on a real server");
		sendEmail.Email.Body.Should().NotContain("data-value",
			because: "a resolved body is decoded back to author form, so the raw <img data-value=\"[#…#]\"> token "
				+ "must NOT leak into the read-back body");
	}

	[Test]
	[Description("Over the real MCP path, a descriptor built to the FULL documented email contract - mode, subject, body/bodyFormat, all three recipient value sources, importance, ignoreErrors and a manual-mode performer - is accepted and every field reads back, so drift between the tool's [Description] prose and what the server actually accepts cannot ship undetected.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process accepts the full documented email contract and describe reads every field back")]
	public async Task CreateBusinessProcess_Should_AcceptTheFullEmailContract_AndReadEveryFieldBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmailContractE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildFullEmailContractDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "every field the tool's email contract advertises must be accepted by the server it targets");
		// Asserting the success LINE, not just the process name: the command logs "Building process '<name>'..."
		// before it calls the server, so a name match alone passes even when the build then fails - which sent a
		// rejected descriptor into the describe parser and surfaced as an unrelated "no matching element" error.
		JsonSerializer.Serialize(callResult).Should().Contain("created (UId:",
			because: "only a genuinely successful build logs the created-schema line, so this is what proves the "
				+ "whole email contract was accepted rather than merely transported");

		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedElement element = graph.Elements.Single(e => e.Name == "SendEmail1");
		DescribedEmail email = element.Email!;
		email.Should().NotBeNull(because: "the element must round-trip as a configured Send email element");
		email.Mode.Should().Be("manual", because: "the send mode is part of the advertised contract");
		email.Subject.Should().Be("Clio full-contract probe",
			because: "a plain constant subject must survive verbatim");
		email.HasBody.Should().BeTrue(because: "bodyFormat html + body must register as a custom message");
		email.Importance.Should().Be("high", because: "the importance token must round-trip, not be normalised away");
		email.IgnoreErrors.Should().BeTrue(because: "the ignore-errors flag is part of the contract");
		email.Performer.Should().NotBeNull(
			because: "a manual-mode performer is advertised and must be readable back");
		email.Performer!.Type.Should().Be("user", because: "the performer assignment type must survive");

		// All three recipient value sources, on the three separate address lines they were sent on. This is the part
		// the prose could silently drift on: the value-source triple is documented in a [Description] string with no
		// type-checked DTO behind it, so only a round trip proves the shapes the server accepts still match.
		email.To.Should().NotBeNull().And.HaveCount(2,
			because: "the To line carried a constant address AND a process-parameter recipient");
		email.To!.Select(r => r.Source).Should().Contain("ConstValue",
			because: "the constant address is stored inline on the element");
		email.Cc.Should().NotBeNull().And.HaveCount(1, because: "the Cc line carried one constant address");
		email.Bcc.Should().NotBeNull().And.HaveCount(1, because: "the Bcc line carried one formula recipient");
		email.Bcc!.Single().Source.Should().Be("Script",
			because: "an 'expression' recipient is stored as a formula, which is what makes it resolve at send time");
	}

	[Test]
	[Description("Closes the accessRights guard's load-bearing assumption end to end. AccessRightsBlockExpectation decides whether to warn by looking for the block on DescribedElement.AdditionalData, and every unit test around it CONSTRUCTS that dictionary by hand - so if the real server never surfaces the block there, the block-presence check returns false on a SUCCESSFUL write and clio tells the caller the permissions were not changed when they were. Requires a sandbox whose deployed CrtProcessBuilder understands the element: one that predates it rejects the changeAccessRights element TYPE outright, before any block-level check, so that environment is Ignored rather than failed.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process: the accessRights drop warning agrees with what actually landed")]
	public async Task CreateBusinessProcess_Should_KeepTheAccessRightsDropWarning_ConsistentWithWhatLanded() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpAccessRightsE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildAccessRightsDescriptor(processName)
		});

		// Gate BEFORE asserting: a CrtProcessBuilder that predates the element rejects the element TYPE, which is
		// a different failure from the block-level discard this test is about. Such a sandbox cannot exercise
		// either direction, so Ignore it instead of reporting a red that means "environment too old".
		//
		// Matched on the package's OWN refusal text (ProcessElementFactory: "Element type '<type>' is not
		// supported yet" on an older package, "... is not supported by this builder" from the ENG-92722 QA round on - the
		// one "is not supported" match covers both),
		// not on "the create failed somehow". A bare exit-code gate swallows every other create
		// failure too - a malformed descriptor, an auth failure, a genuine regression in this very block - and
		// reports each of them as "environment too old", so the test could never go red for the thing it exists
		// to catch. The signal is the envelope's exit code, as ShouldHaveBuilt reads it: IsError is the
		// transport's flag, which a refused command never sets.
		string payload = JsonSerializer.Serialize(callResult);
		string createLog = LogText(callResult);
		// The process-designer lane, which installs the bundled package itself, fails it instead
		// (McpE2E:RequireProcessBuilder): there the package is the one this branch ships.
		bool elementTypeRejected = McpCommandExecutionParser.Extract(callResult).ExitCode != 0
			&& createLog.Contains("is not supported")
			&& createLog.Contains("changeAccessRights");
		if (elementTypeRejected) {
			ProcessDesignerE2ESupport.IgnoreUnlessProcessBuilderIsRequired(
				"The sandbox's deployed CrtProcessBuilder does not accept a 'changeAccessRights' element type, so "
				+ "the accessRights block never reaches the read-back guard. The package has to come from a source "
				+ "tree that CONTAINS the element; the version precondition cannot tell, because a package can report "
				+ "a version at or above the floor and still lack the element. On this stand the create path is "
				+ "unverified end to end.");
		}

		ShouldHaveBuilt(callResult,
			"once the element type is accepted, the build must succeed whether or not the deployed package "
			+ "understands the BLOCK - a server that cannot deserialize it discards it and still answers success, "
			+ "which is the whole reason the read-back guard exists");

		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedElement element = graph.Elements.Single(e => e.Name == "GrantRights1");

		// The exact predicate AccessRightsBlockExpectation applies internally, run against a REAL read-back
		// instead of a hand-built dictionary.
		bool blockLanded = element.AdditionalData is not null
			&& element.AdditionalData.Any(entry =>
				string.Equals(entry.Key, "accessRights", StringComparison.OrdinalIgnoreCase)
				&& entry.Value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null));
		bool warnedItWasDiscarded = payload.Contains("does not implement IExtensibleDataObject");

		warnedItWasDiscarded.Should().Be(!blockLanded,
			because: "the warning must track reality in BOTH directions. Warning when the block DID land tells a "
				+ "caller to treat a real permission change as not applied; staying silent when it did NOT land "
				+ "is the silent discard the guard was written to catch. Either way round the caller acts on a "
				+ "false belief about who can reach the records.");

		if (blockLanded) {
			// Read from AdditionalData deliberately: DescribedElement has no typed AccessRights member, so the
			// extension bag is not a convenience here — it is the ONLY channel the block travels on, which is
			// what makes the guard's dependency on that bag structural rather than incidental.
			JsonElement block = element.AdditionalData!.First(entry =>
				string.Equals(entry.Key, "accessRights", StringComparison.OrdinalIgnoreCase)).Value;
			block.GetProperty("object").GetString().Should().Be("Contact",
				because: "the target object must round-trip through build and describe");
			block.GetProperty("add").GetArrayLength().Should().Be(1,
				because: "the single add entry that was sent must read back, so a landed block means a landed "
					+ "CONFIGURATION and not merely a present key");
		}
	}

	// A minimal but COMPLETE changeAccessRights element: an object that uses record permissions, one add entry with
	// an explicit level and a role grantee, and a record filter targeting a single record through a process
	// parameter. The filter matters even though this process is never run — without one the element is a documented
	// silent no-op, and clio emits a second, different warning that would muddy the assertion this test makes.
	private static string BuildAccessRightsDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Access Rights E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "GrantRights1", "type": "changeAccessRights", "caption": "Grant read",
		      "accessRights": {
		        "object": "Contact",
		        "add": [
		          { "operations": [ "read" ], "level": "permit",
		            "grantee": { "type": "role", "role": "All employees" } }
		        ]
		      },
		      "filter": {
		        "object": "Contact",
		        "conditions": [
		          { "column": "Id", "comparison": "equal", "processParameter": "ContactIdParameter" }
		        ]
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "GrantRights1" },
		    { "source": "GrantRights1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "ContactIdParameter", "type": "Guid", "direction": "In", "caption": "Contact Id" }
		  ]
		}
		""";

	// Exercises EVERY field the create-business-process email contract advertises, in one element, so the write path
	// has executable verification rather than only prose. `sender` is deliberately omitted: it needs a mailbox record
	// (or an address configured on that specific environment), which would make this test depend on stand data rather
	// than on the contract. The recipient triple is the point - a constant, a process parameter and a raw formula.
	private static string BuildFullEmailContractDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Email Contract E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "SendEmail1", "type": "sendEmail", "caption": "Send email",
		      "email": {
		        "mode": "manual",
		        "subject": "Clio full-contract probe",
		        "body": "<html><body><p>ClioEmailContractProbe</p></body></html>",
		        "bodyFormat": "html",
		        "to": [ { "value": "to-const@example.com" }, { "processParameter": "RecipientAddress" } ],
		        "cc": [ { "value": "cc-const@example.com" } ],
		        "bcc": [ { "expression": "[#SysVariable.CurrentUserContact#]", "referenceSchema": "Contact" } ],
		        "importance": "high",
		        "ignoreErrors": true,
		        "performer": { "type": "user", "showPage": true }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "SendEmail1" },
		    { "source": "SendEmail1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "RecipientAddress", "type": "Text", "direction": "In", "caption": "Recipient address" }
		  ]
		}
		""";

	[Test]
	[Description("Over the real MCP path, create-business-process builds a sendEmail element in TEMPLATE mode (ENG-95986) - a template authored against Contact, with its macro source bound to a Lookup process parameter - and describe-business-process reads the template id, its display name, the macro-source object and the templateEntity binding back, with no body reported. The test writes the template itself and removes it afterwards, so it needs no stock template.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a template-mode sendEmail and describe reads the template back")]
	public async Task CreateBusinessProcess_Should_BuildTemplateModeSendEmail_AndReadTemplateBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmailTplE2e{Guid.NewGuid():N}";
		E2EEmailTemplate template = await EmailTemplateE2EArrange.CreateAsync(context.Session,
			context.EnvironmentName!, "Contact", context.CancellationTokenSource.Token);
		try {
			// Act
			CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["descriptor"] = BuildTemplateModeEmailDescriptor(processName, template.Name)
			});

			// Assert
			callResult.IsError.Should().NotBeTrue(
				because: "a template-mode sendEmail element must build without a transport error");
			string callResultJson = JsonSerializer.Serialize(callResult);
			callResultJson.Should().Contain("created (UId:",
				because: "only a genuinely successful build logs the created-schema line (run against an environment whose CrtProcessBuilder supports template mode)");
			callResultJson.Should().NotContain(EmailBlockExpectation.TemplateWarningMarker,
				because: "the template-landed check must stay silent when the deployed package stored the template");

			DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
			DescribedElement sendEmail = graph.Elements.Single(element => element.Name == "AskFeedback");
			sendEmail.Email.Should().NotBeNull(because: "describe surfaces the element's configuration in its email block");
			sendEmail.Email.MessageSource.Should().Be("template",
				because: "BodyTemplateType '0' decodes to the template message source");
			sendEmail.Email.Template.Should().NotBeNullOrWhiteSpace(
				because: "the resolved template's record id is stored on EmailTemplateId and reads back for re-application");
			sendEmail.Email.TemplateDisplay.Should().Be(template.Name,
				because: "the template NAME is stored as the lookup's display value, the shape the designer shows");
			sendEmail.Email.TemplateObject.Should().Be("Contact",
				because: "the macro-source parameter's reference is set to the template's object, and describe names it");
			sendEmail.Email.TemplateEntity.Should().NotBeNull(
				because: "the templateEntity binding to the ContactId process parameter must read back");
			sendEmail.Email.TemplateEntity.ReferenceSchema.Should().Be("Contact",
				because: "the macro-source parameter is typed as a Lookup to the template's object");
			sendEmail.Email.HasBody.Should().BeFalse(
				because: "a template element reports no body, so the block re-applies without a template-beside-body refusal");
		} finally {
			await EmailTemplateE2EArrange.DeleteAsync(context.Session, context.EnvironmentName!, template);
		}
	}

	[Test]
	[Description("Over the real MCP path, a sendEmail element carrying BOTH a template and a body is refused BY THE SERVER, naming the element and the two fields, and no process is created (ENG-95986: template and body/bodyFormat are mutually exclusive). Without this the create contract's refusal text would rest on a manual stand run alone.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a template beside a body and creates nothing")]
	public async Task CreateBusinessProcess_Should_RefuseATemplateBesideABody_AndCreateNothing() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmailTplBodyE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildRefusedTemplateEmailDescriptor(processName,
				"\"template\": \"Case closure notification\", \"body\": \"<p>ClioTemplateBesideBodyProbe</p>\"")
		});

		// Assert
		// NOT on callResult.IsError: measured null on a server refusal, exactly as on success (see the bad-formula
		// test above). What the description promises is the diagnostic and that nothing was CREATED.
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain("mutually exclusive",
			because: "the refusal must say WHY - one element, one message - so the caller drops one of the two rather than guessing");
		callResultJson.Should().Contain("AskFeedback",
			because: "the refusal must name the element, or the caller cannot find it in a multi-element descriptor");
		JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
			because: "a refused descriptor must leave no process behind - asserted positively on the not-found answer, "
				+ "because the not-found message quotes the name it looked for");
	}

	[Test]
	[Description("Over the real MCP path, a sendEmail element naming a template that does not exist is refused BY THE SERVER at build time, the refusal names the template, and no process is created (ENG-95986 AC: an unresolved reference fails at build with a message naming the template). A template that slipped through would fail only at run time with 'Localizable template not found', which the element's ignore-errors default then swallows.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses an unknown template, naming it, and creates nothing")]
	public async Task CreateBusinessProcess_Should_RefuseAnUnknownTemplate_NamingIt_AndCreateNothing() {
		// Arrange - a name no environment carries
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpEmailTplUnknownE2e{Guid.NewGuid():N}";
		string templateName = $"ClioNoSuchTemplate{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildRefusedTemplateEmailDescriptor(processName, $"\"template\": \"{templateName}\"")
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().Contain(templateName,
			because: "the refusal must name the template the caller passed, so a typo is visible in the message");
		callResultJson.Should().Contain("no email template is named",
			because: "the refusal must say the name resolved to NOTHING of the email type, distinguishing it from an ambiguous name");
		JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
			because: "an unresolved template must fail the BUILD, leaving no process behind for a run-time failure to hide in");
	}

	// A sendEmail element whose email block is supplied by the caller, for the refusal tests: the surrounding process
	// is valid, so the only thing the server can object to is the email block itself.
	private static string BuildRefusedTemplateEmailDescriptor(string processName, string emailFields) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Email Template Refusal E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "AskFeedback", "type": "sendEmail", "caption": "Ask for feedback",
		      "email": { {{emailFields}}, "mode": "manual",
		        "to": [ { "value": "probe@example.com" } ] } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "AskFeedback" },
		    { "source": "AskFeedback", "target": "EndEvent1" }
		  ]
		}
		""";

	// A sendEmail element in TEMPLATE mode against a template authored against Contact, with the macro source bound
	// to a Lookup process parameter of that object. `sender` is omitted for the same reason as in the full-contract
	// descriptor; the template is the one the test wrote (EmailTemplateE2EArrange), not stock content.
	private static string BuildTemplateModeEmailDescriptor(string processName, string templateName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Email Template E2E",
		  "packageName": "Custom",
		  "parameters": [
		    { "name": "ContactId", "type": "Lookup", "referenceSchema": "Contact", "direction": "In", "caption": "Contact" }
		  ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "AskFeedback", "type": "sendEmail", "caption": "Ask for feedback",
		      "email": {
		        "messageSource": "template",
		        "template": "{{templateName}}",
		        "templateEntity": { "processParameter": "ContactId" },
		        "mode": "auto",
		        "to": [ { "expression": "[#SysVariable.CurrentUserContact#]", "referenceSchema": "Contact" } ]
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "AskFeedback" },
		    { "source": "AskFeedback", "target": "EndEvent1" }
		  ]
		}
		""";

	// A sendEmail element carrying a custom-message HTML body with a distinctive probe token, so the describe read-back
	// proves the body round-tripped (build stores it as a ConstValue on the Body parameter, describe decodes it) rather
	// than just that a sendEmail element exists. StartEvent1 -> SendEmail1 -> EndEvent1 is a minimal valid graph.

	[Test]
	[Description("Over the real MCP path, create-business-process builds an openEditPage element in ADD mode with a pre-filled column value, and describe-business-process reads the whole block back. This is the ONLY place the page-candidate query is exercised end to end: the unit tests substitute that reader, so the SysModule/SysModuleEntity/SysModuleEdit join, the SysSchema name resolution and the derivation of the object from the page are proven here and nowhere else.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds an openEditPage add-mode element and describe reads it back")]
	public async Task CreateBusinessProcess_Should_BuildOpenEditPageAddMode_AndReadItBack() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageAddE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageAddDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an openEditPage element with a page and pre-filled values must build without a transport error");
		// The success LINE, not merely the name: the command logs "Building process '<name>'..." BEFORE it calls the
		// server, so a name match alone also passes when the build then fails - and a rejected descriptor would then
		// surface as an unrelated describe parse error instead of the real server message.
		JsonSerializer.Serialize(callResult).Should().Contain("created (UId:",
			because: "only a genuinely successful build logs the created-schema line (run against an environment whose "
				+ "ProcessDesignService package supports the openEditPage element)");

		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedElement element = graph.Elements.Single(node => node.Name == "OpenPage1");
		element.BuildType.Should().Be("openeditpage",
			because: "an Open edit page element round-trips to the dedicated openEditPage build token, not the generic "
				+ "userTask - which is what the handler registration order guarantees");
		element.OpenEditPage.Should().NotBeNull(
			because: "describe surfaces the element's configuration in its own openEditPage block");
		element.OpenEditPage!.Page.Should().Be(OpenEditPageName,
			because: "the stored page UId resolves back to the name the descriptor asked for - the SysSchema read");
		element.OpenEditPage.Object.Should().Be(OpenEditPageObject,
			because: "the object is DERIVED from the page by the candidate query, never supplied by the caller, so "
				+ "reading it back is what proves that query ran against the real tables");
		element.OpenEditPage.EditMode.Should().Be("add",
			because: "the stored RecordEditMode maps back to the token the caller used");
		element.OpenEditPage.PageTypeUId.Should().BeNull(
			because: "the target object is untyped, so no record type is stored - the same result all three designer "
				+ "captures show");
		element.OpenEditPage.CompletionMode.Should().Be("onSave",
			because: "the completion mode is written explicitly at create, so describe can report it rather than "
				+ "answering 'no mode' for an element that completes on save");
		element.OpenEditPage.Recommendation.Should().Be("Fill in the account details",
			because: "the recommendation is stored as a single-line constant and round-trips");
		element.OpenEditPage.DefaultValues.Should().NotBeNullOrEmpty(
			because: "the pre-filled column value must read back - it is stored through the platform's own packer, so "
				+ "an empty read here would mean the designer card cannot show it either");
		JsonSerializer.Serialize(element.OpenEditPage.DefaultValues).Should().Contain(OpenEditPageTextColumn,
			because: "the read-back names the column that was pre-filled");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds an openEditPage element in EDIT mode whose record comes from a signalStart element's RecordId output, and describe reads the block back. This pairs the element with the trigger it is used with in practice, and exercises the element-output value source rather than a fixed record id.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds an openEditPage edit-mode element from a trigger record")]
	public async Task CreateBusinessProcess_Should_BuildOpenEditPageEditMode_FromTriggerRecord() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageEditE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageEditDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an edit-mode element taking its record from an earlier element's output must build cleanly");
		JsonSerializer.Serialize(callResult).Should().Contain("created (UId:",
			because: "only a successful build logs the created-schema line");

		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedElement element = graph.Elements.Single(node => node.Name == "OpenPage1");
		element.OpenEditPage.Should().NotBeNull(because: "the element is configured, so it reports its block");
		element.OpenEditPage!.EditMode.Should().Be("edit",
			because: "edit mode is what makes the element open an EXISTING record");
		element.OpenEditPage.RecordId.Should().NotBeNull(
			because: "edit mode requires a record, so the read-back must report which one it opens");
		element.OpenEditPage.DefaultValues.Should().BeNullOrEmpty(
			because: "pre-filled values belong to add mode only and the write path refuses them here, so an edit-mode "
				+ "element must come back without any");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process turns on an openEditPage element's results-by-column list against a real LOOKUP column, and describe resolves the stored UId back to the column name. Only a stand proves this end: the column is stored as a UId resolved through the platform's own metadata, so a wrong encoding would read back as 'no column' rather than failing the build.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process configures an openEditPage results-by-column list")]
	public async Task CreateBusinessProcess_Should_ConfigureOpenEditPageResultsByColumn() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageResultsE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageResultsByColumnDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "Owner is a lookup column on Account on every environment, so the list must configure cleanly");
		JsonSerializer.Serialize(callResult).Should().Contain("created (UId:",
			because: "IsError stays null on a refusal, so without the success line a refused build surfaces as an "
				+ "unrelated failure inside the describe step instead of as the server's refusal");
		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedOpenEditPageResultsByColumn results = graph.Elements
			.Single(node => node.Name == "OpenPage1").OpenEditPage!.ResultsByColumn;
		results.Should().NotBeNull(because: "describe is how a caller sees which results a step offers");
		results!.Enabled.Should().BeTrue(because: "naming a column turns the list on");
		results.Column.Should().Be(OpenEditPageResultColumn,
			because: "the stored UId resolved back to the column name, which is what proves the write used the "
				+ "platform's own column identifier rather than the name");
		results.ColumnUId.Should().NotBeNullOrWhiteSpace(
			because: "an empty UId here would mean the column never landed, however successful the build looked");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process builds an openEditPage element with a results-by-column list and BRANCHES on those results through flows[].results, and describe reads every branch back as a result selection rather than a formula. The results are the rows of the column's lookup, resolved by the platform's own user task on the server, so only a stand proves that a caption the caller names maps to a stored result.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process branches on openEditPage results through flows[].results")]
	public async Task CreateBusinessProcess_Should_BranchOnOpenEditPageResults_ThroughFlowResults() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageBranchE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageResultBranchDescriptor(processName,
				"\"results\": [\"A\", \"B\"]", "\"results\": [\"C\"]")
		});
		// Before the try: when this fires nothing was built, and there is nothing to clean up.
		IgnoreWhenProcessBuilderIsBehind(ToolText(callResult), "1.6.6.290");

		try {
			// Assert
			ShouldHaveBuilt(callResult,
				"an Open edit page with a results list is a result-deciding activity, so branches selecting its "
				+ "results are the dialect its connectors take");
			DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
			graph.Elements.Single(node => node.Name == "OpenPage1").OpenEditPage!.ResultsByColumn!.Column
				.Should().Be(OpenEditPageBranchColumn,
					because: "the results the branches select are the rows of this column's lookup");
			DescribedFlow first = graph.Flows.Single(flow => flow.Source == "OpenPage1" && flow.Target == "EndAB");
			DescribedFlow second = graph.Flows.Single(flow => flow.Source == "OpenPage1" && flow.Target == "EndC");
			first.Results.Should().Equal(new[] { "A", "B" },
				because: "a selection reads back as the captions it was written with, which is what lets a caller "
					+ "verify, diff or preserve it");
			second.Results.Should().Equal(new[] { "C" },
				because: "each branch keeps its own selection rather than sharing the activity's");
			foreach (DescribedFlow branch in new[] { first, second }) {
				branch.Kind.Should().Be("conditional",
					because: "a result selection is stored on a conditional connector");
				branch.BranchesOnActivityResult.Should().BeTrue(
					because: "the designer opens this connector as a checkbox list of results, not a formula field");
				branch.ResultsActivity.Should().Be("OpenPage1",
					because: "the results belong to the Open edit page the connector leaves");
				branch.Condition.Should().BeNull(
					because: "a selected branch carries no formula, so nothing unreadable is stored beside it");
			}
		} finally {
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, a CONDITION on a connector leaving an openEditPage element with a results-by-column list is refused and the process is not created. The platform would run such a formula, but the designer edits that connector as a result selection and shows no formula field, so it opens as an empty panel; the refusal sends the caller to flows[].results and lists the results the element offers.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a condition on an openEditPage result branch")]
	public async Task CreateBusinessProcess_Should_RefuseACondition_OnAnOpenEditPageResultBranch() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageFormulaE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageResultBranchDescriptor(processName,
				"\"condition\": \"1 > 0\"", "\"results\": [\"C\"]")
		});
		IgnoreWhenProcessBuilderIsBehind(ToolText(callResult), "1.6.6.290");

		try {
			// Assert
			ShouldBeRefused(callResult,
				"a formula on a result-deciding connector would be stored where the designer cannot show it");
			string log = LogText(callResult);
			log.Should().Contain("Pass 'results' instead",
				because: "the refusal has to name the field that expresses this branch, or the caller cannot act on it");
			log.Should().Contain("OpenPage1 offers",
				because: "the refusal names the deciding element whose results the caller can select");
			log.Should().Contain("'A', 'B', 'C', 'D'",
				because: "the offered results are the rows of the column's lookup, so the caller can pick captions "
					+ "without a second round trip");
			JsonSerializer.Serialize(await DescribeAsync(context, processName)).Should().Contain("was not found",
				because: "a refused build must leave nothing behind");
		} finally {
			// Unconditional: the delete reports rather than throws, so a describe here could only mask the failure.
			await DeleteProcessAsync(context.EnvironmentName!, processName);
		}
	}

	[Test]
	[Description("Over the real MCP path, create-business-process configures an openEditPage element's Log activity block and describe reads every scheduling PAIR back with its unit. Only a real server proves the pairing: each interval is two independent platform parameters, and a stand is the only place that shows both members actually landed - a number stored without its period would read back with a null unit here rather than failing anywhere.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process configures an openEditPage element's Log activity block")]
	public async Task CreateBusinessProcess_Should_ConfigureOpenEditPageLogActivity() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageActivityE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageLogActivityDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(because: "a logged activity with paired intervals must build cleanly");
		JsonSerializer.Serialize(callResult).Should().Contain("created (UId:",
			because: "only a successful build logs the created-schema line");

		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedOpenEditPageLogActivity activity = graph.Elements
			.Single(node => node.Name == "OpenPage1").OpenEditPage!.LogActivity;
		activity.Should().NotBeNull(
			because: "the element stores the block, and describe is how a caller confirms an activity is logged at all");
		activity!.Enabled.Should().BeTrue(
			because: "supplying the block turns the gate on - without it the platform creates no activity and every "
				+ "scheduling field below is inert");
		activity.Duration!.Value.Should().Be(20, because: "the amount reached the server as written");
		activity.Duration.Unit.Should().Be("minutes",
			because: "the PERIOD member landed too and decoded back - a unit of null here would mean the number was "
				+ "stored alone, measured in whatever the schema default happened to be");
		activity.RemindIn!.Unit.Should().Be("hours", because: "each interval carries its own unit independently");
		activity.ShowInCalendar.Should().BeTrue(because: "the calendar flag persists as written");
	}

	[Test]
	[Description("Over the real MCP path, create-business-process assigns an openEditPage element to a ROLE named by name, and describe reads the assignment back. Only a real environment can prove this end of it: the role name is resolved against SysAdminUnit, and the assignment lives on a RoleId parameter the user-task schema does not declare - the element has to grow it, exactly as the designer does, or the designer card shows no performer at all.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process assigns an openEditPage element to a role by name")]
	public async Task CreateBusinessProcess_Should_AssignOpenEditPagePerformer_ByRoleName() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPagePerformerE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPagePerformerDescriptor(processName)
		});

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a role named by name must resolve on a real environment - All employees is a platform role "
				+ "present on every stand");
		JsonSerializer.Serialize(callResult).Should().Contain("created (UId:",
			because: "only a successful build logs the created-schema line");

		DescribeProcessResult graph = ParseDescribeGraph(await DescribeAsync(context, processName));
		DescribedPerformer performer = graph.Elements
			.Single(node => node.Name == "OpenPage1").OpenEditPage!.Performer;
		performer.Should().NotBeNull(
			because: "the assignment is stored on the element's own options, so a null here would mean the designer "
				+ "card renders an unassigned step whatever the parameters say");
		performer!.Type.Should().Be("role",
			because: "the stored assignment type is what the read-back derives the kind from");
		performer.Role.Should().NotBeNullOrWhiteSpace(
			because: "the role macro must be written on the dynamically CREATED RoleId parameter - an empty read here "
				+ "would mean the parameter was never added, which no schema-declared lookup would reveal");
		performer.RoleDisplay.Should().Be(OpenEditPagePerformerRole,
			because: "the name the caller used is kept as the display value, so a human opening the element sees a "
				+ "role name rather than a GUID");
		performer.ShowPage.Should().BeFalse(
			because: "the flag is written explicitly at create — so describe can report it rather than leaving it to an "
				+ "unreportable schema default — but its VALUE follows the performer, and a ROLE performer cannot have "
				+ "the page open by itself: the platform opens it only for the user a step is assigned to, and the "
				+ "designer disables that checkbox for role/manager");
	}

	[Test]
	[Description("Over the real MCP path, a page the process designer does NOT offer is REFUSED rather than stored. This is the protective half of the page rule: the designer resolves a stored page against its own candidate list, so an unlisted one would render 'Which page to open?' empty and lose the element's configuration on the next human save.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a page outside the designer's candidate set")]
	public async Task CreateBusinessProcess_Should_RefuseOpenEditPage_WhenPageIsNotOffered() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpOpenEditPageRefuseE2e{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildOpenEditPageUnlistedPageDescriptor(processName)
		});

		// Assert
		string callResultJson = JsonSerializer.Serialize(callResult);
		callResultJson.Should().NotContain("created (UId:",
			because: "the build must be refused, not saved - storing an unshowable page is the silent data-loss case "
				+ "this rule exists to prevent");
		callResultJson.Should().Contain("not a page the process designer can open",
			because: "the refusal has to say WHY and point at how to find a valid page, or the caller cannot act on it");
	}

	private static string BuildOpenEditPageAddDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Add E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Open the account page",
		      "openEditPage": {
		        "page": "{{OpenEditPageName}}",
		        "editMode": "add",
		        "recommendation": "Fill in the account details",
		        "hint": "Confirm the billing address with the customer",
		        "defaultValues": [ { "column": "{{OpenEditPageTextColumn}}", "value": "ClioOpenEditPageProbe" } ],
		        "completion": { "mode": "onSave" }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A results-by-column list on a lookup column that exists on Account everywhere, so the test needs no seeding.
	private static string BuildOpenEditPageResultsByColumnDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Results By Column E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Fill in the account",
		      "openEditPage": {
		        "page": "{{OpenEditPageName}}",
		        "editMode": "add",
		        "recommendation": "Fill in the account details",
		        "resultsByColumn": { "column": "{{OpenEditPageResultColumn}}" }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// An Open edit page deciding on AccountCategory with two conditional branches. Each branch's deciding member is
	// passed as raw JSON - a results selection or a condition - so one shape serves the build and the refusal.
	private static string BuildOpenEditPageResultBranchDescriptor(string processName, string firstBranch,
		string secondBranch) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Result Branches E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Categorise the account",
		      "openEditPage": {
		        "page": "{{OpenEditPageName}}",
		        "editMode": "add",
		        "recommendation": "Pick the account category",
		        "resultsByColumn": { "column": "{{OpenEditPageBranchColumn}}" }
		      } },
		    { "name": "EndAB", "type": "endEvent" },
		    { "name": "EndC", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndAB", "kind": "conditional", {{firstBranch}} },
		    { "source": "OpenPage1", "target": "EndC", "kind": "conditional", {{secondBranch}} }
		  ]
		}
		""";

	// A logged activity with two of the three scheduling pairs set to DIFFERENT units, so a server that mixed the
	// period parameters up would be caught by the read-back rather than passing on symmetry.
	private static string BuildOpenEditPageLogActivityDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Log Activity E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Fill in the account",
		      "openEditPage": {
		        "page": "{{OpenEditPageName}}",
		        "editMode": "add",
		        "recommendation": "Fill in the account details",
		        "logActivity": {
		          "duration": { "value": 20, "unit": "minutes" },
		          "remindIn": { "value": 2, "unit": "hours" },
		          "showInCalendar": true
		        }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A performer assigned by ROLE NAME. The role is resolved server-side against SysAdminUnit, so this descriptor is
	// also what proves the name-resolution path against real data rather than a substituted reader.
	private static string BuildOpenEditPagePerformerDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Performer E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Open the account page",
		      "openEditPage": {
		        "page": "{{OpenEditPageName}}",
		        "editMode": "add",
		        "recommendation": "Fill in the account details",
		        "performer": { "type": "role", "role": "{{OpenEditPagePerformerRole}}" }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// Edit mode taking its record from the signal that STARTED the process - the shape this element is actually used
	// in, and the one that exercises the element-output value source instead of a fixed record id.
	private static string BuildOpenEditPageEditDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Edit E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "signalStart",
		      "signal": { "entity": "{{OpenEditPageObject}}", "on": "added" } },
		    { "name": "OpenPage1", "type": "openEditPage", "caption": "Review the new account",
		      "openEditPage": {
		        "page": "{{OpenEditPageName}}",
		        "editMode": "edit",
		        "recommendation": "Review the account that was just created",
		        "recordId": { "sourceElement": "Start1", "sourceElementParameter": "RecordId" }
		      } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A real schema that is NOT a section-registered edit page. ProcessSchemaManager is a configuration schema that
	// exists on every stand, so the refusal proves the CANDIDATE-SET check rather than a name-resolution failure.
	private static string BuildOpenEditPageUnlistedPageDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Open Edit Page Refusal E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "OpenPage1", "type": "openEditPage",
		      "openEditPage": { "page": "BaseUserTaskPropertiesPage", "editMode": "add" } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "OpenPage1" },
		    { "source": "OpenPage1", "target": "EndEvent1" }
		  ]
		}
		""";

	private static string BuildSendEmailDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Send Email E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "SendEmail1", "type": "sendEmail",
		      "email": { "bodyFormat": "html", "body": "<html><body><p>ClioSendEmailProbe for [[param:ClioProbeParam]]</p></body></html>" } },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "SendEmail1" },
		    { "source": "SendEmail1", "target": "EndEvent1" }
		  ],
		  "parameters": [
		    { "name": "ClioProbeParam", "type": "ShortText", "direction": "In" }
		  ]
		}
		""";

	// Deserializes the described graph (the Info log-message value inside the clio command envelope) into the typed
	// DescribeProcessResult, so a test can assert element fields directly instead of substring-matching the escaped
	// envelope.
	private static DescribeProcessResult ParseDescribeGraph(CallToolResult describeResult) {
		CommandExecutionEnvelope envelope = McpCommandExecutionParser.Extract(describeResult);
		string graphJson = envelope.Output!
			.Select(message => message.Value)
			.First(value => !string.IsNullOrWhiteSpace(value) && value!.TrimStart().StartsWith("{", StringComparison.Ordinal))!;
		return JsonSerializer.Deserialize<DescribeProcessResult>(graphJson,
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
	}

	// Exercises the element-level flag on TWO different element kinds at once: the signalStart is forced OFF (its kind
	// default is background mode, so this proves the override wins) and the user task is forced ON.
	private static string BuildBackgroundModeDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Background Mode E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart", "useBackgroundMode": false,
		      "signal": { "entity": "Contact", "on": "modified" } },
		    { "name": "task1", "type": "performTask", "useBackgroundMode": true },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A signal-start firing on record DELETION — the one record-event type the other e2e descriptors never exercise
	// (they use added / modified / save). No changedColumns: tracked columns are rejected for a delete trigger.
	private static string BuildDeleteTriggerDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Signal Delete E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart",
		      "signal": { "entity": "Contact", "on": "deleted" } },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	// A signal-start restricted to a tracked-change column (on:modified, changedColumns:[Name]). Contact.Name is a base
	// column on every stand, so build resolves the name->UId and describe decodes the UId->name — proving the tracked
	// column round-trips through BOTH the package and the clio DTO, not merely that a signalStart exists.
	private static string BuildTrackedColumnsDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Signal Cols E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "SignalStart1", "type": "signalStart",
		      "signal": { "entity": "Contact", "on": "modified", "changedColumns": ["Name"] } },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "SignalStart1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ]
		}
		""";

	private static string BuildDescriptorWithDescription(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Desc E2E",
		  "packageName": "Custom",
		  "parameters": [ { "name": "Note", "type": "Text", "direction": "In", "caption": "Customer note", "description": "Free-text note about the customer" } ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "EndEvent1" }
		  ]
		}
		""";

	private static string BuildDescriptorWithDefault(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Default E2E",
		  "packageName": "Custom",
		  "parameters": [ { "name": "Retries", "type": "Integer", "direction": "In", "value": "3" } ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "EndEvent1" }
		  ]
		}
		""";

	[Test]
	[Description("ENG-103023 over the real MCP path: describe-business-process with NO mode on a process whose full reply would pass the 18,000-byte spill line answers with mode=summary, carries fullChars and the way to more, and stays far below the line; an explicit mode=full still returns the whole graph.")]
	[AllureTag(DescribeProcessTool.ToolName)]
	[AllureName("describe-business-process answers a large process with the summary by default")]
	public async Task DescribeProcess_Should_AnswerALargeProcessWithTheSummary_WhenNoModeIsGiven() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireReachableEnvironment: true);
		string processName = $"UsrClioBpLargeE2e{Guid.NewGuid():N}";
		CallToolResult built = await CallToolAsync(context, new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = BuildChainDescriptor(processName, taskCount: 30)
		});
		JsonSerializer.Serialize(built).Should().Contain("\\u0022exit-code\\u0022:0",
			because: "the arrange step must really build the large process");

		// Act
		CallToolResult defaultResult = await context.Session.CallToolAsync(DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName
				}
			},
			context.CancellationTokenSource.Token);
		CallToolResult fullResult = await DescribeAsync(context, processName);

		// Assert
		long fullBytes = System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fullResult));
		long defaultBytes = System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(defaultResult));
		fullBytes.Should().BeGreaterThan(18_000,
			because: "anti-vacuity: the full reply of this process must be past the line for the default to matter");
		JsonObject summary = DescribedProcessGraph.Read(defaultResult);
		summary["mode"]!.GetValue<string>().Should().Be("summary",
			because: "without a mode, a process whose full reply would spill is answered with the summary");
		summary["fullChars"]!.GetValue<int>().Should().BeGreaterThan(0,
			because: "the summary says what mode=full would cost");
		summary["more"]!.GetValue<string>().Should().Contain("mode=full",
			because: "the summary names the way to the whole graph");
		defaultBytes.Should().BeLessThan(8_192,
			because: "the summary reply exists to stay far below the ~20 KB spill line");
		DescribedProcessGraph.Read(fullResult)["elements"]!.AsArray().Count.Should().BeGreaterThan(30,
			because: "an explicit mode=full still returns every element");
	}

	// A start, taskCount chained performTask elements and an end: large enough that the full describe reply passes
	// the 18,000-byte line, because each performTask reports its whole parameter set.
	private static string BuildChainDescriptor(string processName, int taskCount) {
		IEnumerable<string> tasks = Enumerable.Range(1, taskCount)
			.Select(index => $$"""{ "name": "Task{{index}}", "type": "performTask", "caption": "Task {{index}}" }""");
		IEnumerable<string> flows = Enumerable.Range(0, taskCount + 1)
			.Select(index => $$"""{ "source": "{{(index == 0 ? "StartEvent1" : $"Task{index}")}}", "target": "{{(index == taskCount ? "EndEvent1" : $"Task{index + 1}")}}" }""");
		return $$"""
			{
			  "name": "{{processName}}",
			  "caption": "Clio BP Large E2E",
			  "packageName": "Custom",
			  "elements": [
			    { "name": "StartEvent1", "type": "startEvent" },
			    {{string.Join(",\n    ", tasks)}},
			    { "name": "EndEvent1", "type": "endEvent" }
			  ],
			  "flows": [ {{string.Join(", ", flows)}} ]
			}
			""";
	}

	// Reads the built process back as a structured graph via describe-business-process (for build readback).
	private static async Task<CallToolResult> DescribeAsync(ArrangeContext context, string processCode) =>
		await context.Session.CallToolAsync(
			DescribeProcessTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["mode"] = "full",
					["process-name"] = processCode
				}
			},
			context.CancellationTokenSource.Token);

	private static string BuildDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP E2E",
		  "packageName": "Custom",
		  "parameters": [ { "name": "MyText", "type": "Text", "direction": "In" } ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "mappings": [
		    { "elementName": "task1", "elementParameter": "Recommendation", "processParameter": "MyText" }
		  ]
		}
		""";

	// ENG-92127: a process parameter whose type mirrors task1's "Recommendation" element parameter via
	// typeFromElement/typeFromElementParameter (the type is copied verbatim, no conversion), alongside a
	// process-parameter -> element-input mapping. Exercises the extended create-business-process contract.
	private static string BuildTypeMirrorDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Mapping E2E",
		  "packageName": "Custom",
		  "parameters": [
		    { "name": "MyText", "type": "Text", "direction": "In" },
		    { "name": "MirroredType", "typeFromElement": "task1", "typeFromElementParameter": "Recommendation", "direction": "Out" }
		  ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "task1", "type": "performTask" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "task1" },
		    { "source": "task1", "target": "EndEvent1" }
		  ],
		  "mappings": [
		    { "elementName": "task1", "elementParameter": "Recommendation", "processParameter": "MyText" }
		  ]
		}
		""";

	// ENG-92127 (AC#2): a Boolean process parameter (ProcResult) fed by the user-task element's OUTPUT via a
	// targetProcessParameter mapping — the element->process shape. Source/target share the Boolean type group.
	private static string BuildElementOutputToProcessDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Output Mapping E2E",
		  "packageName": "Custom",
		  "parameters": [
		    { "name": "ProcResult", "type": "Boolean", "direction": "Out" }
		  ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "check", "type": "userTask", "userTaskName": "{{SourceUserTaskName}}" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "check" },
		    { "source": "check", "target": "End1" }
		  ],
		  "mappings": [
		    { "targetProcessParameter": "ProcResult", "sourceElement": "check", "sourceElementParameter": "{{SourceOutputParameter}}" }
		  ]
		}
		""";

	// ENG-92127 (AC#3): an INCOMPATIBLE element->process mapping — the Boolean element output into an Integer
	// process parameter — which the type-compatibility gate must reject (Boolean and Number are different kinds).
	private static string BuildIncompatibleTypeMappingDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Bad-Type Mapping E2E",
		  "packageName": "Custom",
		  "parameters": [
		    { "name": "BadNum", "type": "Integer", "direction": "Out" }
		  ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "check", "type": "userTask", "userTaskName": "{{SourceUserTaskName}}" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "check" },
		    { "source": "check", "target": "End1" }
		  ],
		  "mappings": [
		    { "targetProcessParameter": "BadNum", "sourceElement": "check", "sourceElementParameter": "{{SourceOutputParameter}}" }
		  ]
		}
		""";

	// A self-referential parameter mapping — a process parameter mapped to ITSELF — forms a
	// circular dependency the platform interpretation validator rejects on save; the pre-save gate
	// (ProcessSchemaValidator -> GetProcessValidationResult) surfaces that rejection instead of persisting it.
	private static string BuildSelfReferentialMappingDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Self-Map E2E",
		  "packageName": "Custom",
		  "parameters": [
		    { "name": "SelfRef", "type": "Text", "direction": "Variable" }
		  ],
		  "elements": [
		    { "name": "StartEvent1", "type": "startEvent" },
		    { "name": "EndEvent1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "StartEvent1", "target": "EndEvent1" }
		  ],
		  "mappings": [
		    { "targetProcessParameter": "SelfRef", "processParameter": "SelfRef" }
		  ]
		}
		""";

	// ENG-92127 (AC#1): one element's OUTPUT into ANOTHER element's INPUT. performTask (ActivityUserTask) exposes
	// the Guid output ActivityResult, which flows into CheckCanExecuteOperationUserTask's Guid input UserId
	// (Guid<->Guid). The source element precedes the target in the flow so its output exists first.
	private static string BuildElementToElementDescriptor(string processName) =>
		$$"""
		{
		  "name": "{{processName}}",
		  "caption": "Clio BP Element-to-Element E2E",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "task1", "type": "{{ElementSourceTaskType}}" },
		    { "name": "check", "type": "userTask", "userTaskName": "{{SourceUserTaskName}}" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "task1" },
		    { "source": "task1", "target": "check" },
		    { "source": "check", "target": "End1" }
		  ],
		  "mappings": [
		    { "elementName": "check", "elementParameter": "{{ElementTargetInput}}", "sourceElement": "task1", "sourceElementParameter": "{{ElementSourceOutput}}" }
		  ]
		}
		""";

	private static async Task<CallToolResult> CallToolAsync(ArrangeContext context, Dictionary<string, object?> args) {
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		toolNames.Should().Contain(ToolName,
			because: "the create-business-process tool must be discoverable via the get-tool-contract compact index before the end-to-end call");
		return await context.Session.CallToolAsync(
			ToolName, new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
	}

	#region Timer start (ENG-91849)

	// SysAdminUnit "All employees": the row the platform stores a setting's All-Users value under.
	private const string AllEmployeesRoleId = "a29a3ba5-4b0d-de11-9a51-005056c00008";

	[Test]
	[Description("TC-I-01: a create builds a day timer start (02:30 UTC, window from 2090) and describe reads it back in its write shape - buildType timerstart, schedule day, at, start, timeZone, the stored cron - and the platform scheduler holds the job with a next fire time in 2090; the post-save notice says the timer is scheduled. The process is deleted in finally.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds a day timer start that the scheduler holds")]
	public async Task CreateBusinessProcess_Should_BuildADayTimerStart_ThatTheSchedulerHolds() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("Day");
			string descriptor = Timers.Descriptor(processName,
				[("Nightly", Timers.TimerElementJson("Nightly", Timers.DailyTimerJson()))]);

			// Act
			CallToolResult callResult = await Timers.CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldHaveBuilt(callResult, "a day timer with a future window and a named zone is an ordinary create");
			JsonObject element = Timers.Element(await Timers.DescribeGraphAsync(context, processName), "Nightly");
			Text(element, "buildType").Should().Be(Timers.TimerBuildType, because: "describe reports the timer's build token");
			JsonObject timer = Timers.TimerBlock(element);
			Text(timer, "schedule").Should().Be("day", because: "the schedule kind reads back");
			Text(timer, "at").Should().Be("02:30", because: "the time of day reads back");
			(Text(timer, "start") ?? string.Empty).Should().StartWith("2090-01-01T00:00",
				because: "the window start reads back as wall clock");
			Text(timer, "timeZone").Should().Be(Timers.Zone, because: "the zone reads back as its lookup Code");
			Text(timer, "storedCron").Should().NotBeNullOrEmpty(because: "a recurring timer reports the cron it stores");
			timer.ContainsKey("cron").Should().BeFalse(because: "cron is emitted only for schedule: cron");
			Timers.ShouldBeScheduledInTheFarFuture(timer, "the day timer");
			LogText(callResult).Should().Contain("Timer 'Nightly' is scheduled: next run 2090-",
				because: "the post-save notice reads the scheduler and names the first run");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-02 and TC-I-03: one create builds five timer starts - week (Monday and Friday), month (third Wednesday), month on day 15 sent as a NUMBER, cron and once - each with the 2090 window, and describe reads each back in its write shape (storedCron for every recurring kind, cron only for schedule: cron, no storedCron for once, dayOfMonth as the string 15). Each described block, copied into a second process with its read-back members, rebuilds the same write shape, and the server's warning names the ignored read-backs. On a stand whose scheduler read is unavailable the case is Ignored after the shape checks. Both processes are deleted in finally.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process builds every timer kind and a describe -> rebuild round trip keeps it")]
	public async Task CreateBusinessProcess_Should_BuildEveryTimerKind_AndRoundTripThroughDescribe() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		(string Name, string Json)[] timers = [
			("Weekly", Timers.TimerElementJson("Weekly", $$"""
				{ "schedule": "week", "daysOfWeek": [ "mon", "fri" ], "at": "08:00", "start": "{{Timers.FarFutureStart}}", "timeZone": "{{Timers.Zone}}" }
				""")),
			("Monthly", Timers.TimerElementJson("Monthly", $$"""
				{ "schedule": "month", "weekday": { "position": "third", "day": "wed" }, "at": "09:15", "start": "{{Timers.FarFutureStart}}", "timeZone": "{{Timers.Zone}}" }
				""")),
			("MonthDay", Timers.TimerElementJson("MonthDay", $$"""
				{ "schedule": "month", "dayOfMonth": 15, "at": "07:45", "start": "{{Timers.FarFutureStart}}", "timeZone": "{{Timers.Zone}}" }
				""")),
			("OtherFrequency", Timers.TimerElementJson("OtherFrequency", $$"""
				{ "schedule": "cron", "cron": "0 15 10 ? * MON-FRI", "start": "{{Timers.FarFutureStart}}", "timeZone": "{{Timers.Zone}}" }
				""")),
			("OnceOnly", Timers.TimerElementJson("OnceOnly", $$"""
				{ "schedule": "once", "start": "{{Timers.FarFutureOnce}}", "timeZone": "{{Timers.Zone}}" }
				"""))
		];
		try {
			string processName = Timers.NewProcessName("Kinds");
			await Timers.ArrangeProcessAsync(context, created, processName, Timers.Descriptor(processName, timers),
				"the four-kind timer process");

			// Act
			JsonObject graph = await Timers.DescribeGraphAsync(context, processName);
			string copyName = Timers.NewProcessName("Copy");
			(string Name, string Json)[] copies = [.. timers.Select(timer => (timer.Name,
				Timers.TimerElementJson(timer.Name, Timers.Json(Timers.TimerBlock(Timers.Element(graph, timer.Name))))))];
			CallToolResult copyResult = await Timers.CreateAsync(context, created, copyName,
				Timers.Descriptor(copyName, copies));
			JsonObject copyGraph = await Timers.DescribeGraphAsync(context, copyName);

			// Assert
			JsonObject weekly = Timers.TimerBlock(Timers.Element(graph, "Weekly"));
			Text(weekly, "schedule").Should().Be("week", because: "the week kind reads back");
			(weekly["daysOfWeek"] as JsonArray ?? []).Select(day => day!.GetValue<string>()).Should()
				.Equal(["mon", "fri"], because: "the weekdays read back in week order");
			JsonObject monthly = Timers.TimerBlock(Timers.Element(graph, "Monthly"));
			Text(monthly, "schedule").Should().Be("month", because: "the month kind reads back");
			Text(monthly["weekday"]!.AsObject(), "position").Should().Be("third", because: "the Nth weekday reads back");
			Text(monthly["weekday"]!.AsObject(), "day").Should().Be("wed", because: "and its day");
			JsonObject monthDay = Timers.TimerBlock(Timers.Element(graph, "MonthDay"));
			monthDay["dayOfMonth"].Should().BeAssignableTo<JsonValue>(because: "the day of the month reads back; read: {0}",
				Timers.Json(monthDay));
			monthDay["dayOfMonth"]!.GetValueKind().Should().Be(JsonValueKind.String,
				because: "dayOfMonth is a string member on the wire, so a number sent in reads back as a string");
			monthDay["dayOfMonth"]!.GetValue<string>().Should().Be("15",
				because: "the host's serializer read the number 15 into the string member");
			JsonObject cron = Timers.TimerBlock(Timers.Element(graph, "OtherFrequency"));
			Text(cron, "schedule").Should().Be("cron", because: "a cron timer reads back as schedule cron");
			Text(cron, "cron").Should().NotBeNullOrEmpty(because: "cron is emitted for schedule: cron");
			JsonObject once = Timers.TimerBlock(Timers.Element(graph, "OnceOnly"));
			Text(once, "schedule").Should().Be("once", because: "the once kind reads back");
			(Text(once, "start") ?? string.Empty).Should().StartWith("2090-06-15T09:30", because: "the once instant reads back");
			once.ContainsKey("storedCron").Should().BeFalse(because: "a once timer stores no cron");
			foreach (JsonObject recurring in new[] { weekly, monthly, monthDay, cron }) {
				Text(recurring, "storedCron").Should().NotBeNullOrEmpty(because: "every recurring kind reports its stored cron");
			}
			ShouldHaveBuilt(copyResult, "a described timer block is a valid build block, read-backs included");
			LogText(copyResult).Should().NotContainEquivalentOf("is not a key",
				because: "storedCron, designerKind and scheduled are tolerated read-backs, never refused");
			LogText(copyResult).Should().Contain("Read-only fields copied from describe were ignored",
				because: "the server ignores the describe-only members with a warning instead of saving them");
			// The package groups the ignored members once per place ("elements[].timer: scheduled, storedCron"), so the
			// path and the member name are never joined as "timer.storedCron".
			LogText(copyResult).Should().MatchRegex(@"elements\[\]\.timer: [^;\r\n]*\bstoredCron\b",
				because: "the warning names the ignored read-backs once per place, the timer block's storedCron among them");
			foreach ((string name, _) in timers) {
				JsonObject before = Timers.WriteShape(Timers.TimerBlock(Timers.Element(graph, name)));
				JsonObject after = Timers.WriteShape(Timers.TimerBlock(Timers.Element(copyGraph, name)));
				JsonNode.DeepEquals(after, before).Should().BeTrue(
					because: $"the rebuilt {name} must read back the same write shape; before {Timers.Json(before)}, after {Timers.Json(after)}");
			}
			// Last: an unavailable scheduler read Ignores the case, and every shape check above has run by then.
			foreach (JsonObject recurring in new[] { weekly, monthly, monthDay, cron }) {
				Timers.ShouldBeScheduledInTheFarFuture(recurring, Text(recurring, "schedule")!);
			}
			Timers.ShouldBeScheduledInTheFarFuture(once, "the once timer");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-07: a timer created WITHOUT timeZone takes the e2e user's profile zone, else the All-Users DefaultTimeZone, and the post-save notice names the zone and where it came from; describe reports that zone, and it is the e2e login's own SysAdminUnit.TimeZoneId (Code compared case-insensitively, as the server matches it), or the Code of the TimeZone the All-Users DefaultTimeZone value points at - not the caller's effective setting value. On a stand where neither names one the create is refused with the Q2 reason and nothing is built. The process is deleted in finally.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process defaults an omitted timer zone to the profile, else DefaultTimeZone")]
	public async Task CreateBusinessProcess_Should_DefaultAnOmittedTimerZone_AndNameItsSource() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("Zone");
			string descriptor = Timers.Descriptor(processName, [("NoZone", Timers.TimerElementJson("NoZone", $$"""
				{ "schedule": "day", "at": "06:00", "start": "{{Timers.FarFutureStart}}" }
				"""))]);

			// Act
			CallToolResult callResult = await Timers.CreateAsync(context, created, processName, descriptor);

			// Assert
			string log = LogText(callResult);
			if (log.Contains(Timers.NoDefaultZoneReason, StringComparison.Ordinal)) {
				ShouldBeRefused(callResult, "with neither a profile zone nor DefaultTimeZone the server refuses rather than guess");
				log.Should().Contain("timeZone", because: "the refusal names the field to send");
				return;
			}
			ShouldHaveBuilt(callResult, "a stand whose profile or DefaultTimeZone names a zone builds the timer");
			string zone = Text(Timers.TimerBlock(Timers.Element(await Timers.DescribeGraphAsync(context, processName),
				"NoZone")), "timeZone")!;
			zone.Should().NotBeNullOrEmpty(because: "the defaulted zone is stored and reads back as a lookup Code");
			bool fromProfile = log.Contains("from your profile", StringComparison.Ordinal);
			bool fromSetting = log.Contains("from the DefaultTimeZone setting", StringComparison.Ordinal);
			(fromProfile || fromSetting).Should().BeTrue(
				because: "the notice names where the zone came from, because the clio login may be a technical user; it said: {0}", log);
			log.Should().Contain(zone, because: "the notice names the zone it chose");
			if (fromProfile) {
				// The e2e login's OWN row: the server reads the profile of the calling user, and any other user that
				// happens to carry the same zone proves nothing.
				string login = RegisteredClioEnvironmentSettingsResolver.Resolve(context.EnvironmentName).Login ?? string.Empty;
				JsonElement users = await ProcessDesignerStoredReads.SelectInlineAsync(context,
					Clio.Package.SelectQueryHelper.BuildSelectQuery("SysAdminUnit",
						[new Clio.Package.SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
							new Clio.Package.SelectQueryHelper.SelectQueryColumnDefinition("TimeZoneId", "TimeZoneId")],
						[new Clio.Package.SelectQueryHelper.SelectQueryFilterDefinition("Name", login,
							Clio.Package.SelectQueryHelper.TextDataValueType)], rowCount: 1),
					"the e2e user's own SysAdminUnit row");
				users.GetArrayLength().Should().Be(1, because: $"the e2e login '{login}' names one SysAdminUnit");
				ProcessDesignerStoredReads.TextOf(users[0], "TimeZoneId").Trim().Should().BeEquivalentTo(zone,
					because: "a zone taken from your profile is the e2e user's own SysAdminUnit.TimeZoneId, matched "
						+ "case-insensitively as the server matches the Code");
			} else {
				// The All-Users value (SysSettings.GetDefValue on the server), not the caller's effective one: a personal
				// DefaultTimeZone on the e2e user would otherwise make this branch compare against the wrong value.
				JsonElement values = await ProcessDesignerStoredReads.SelectInlineAsync(context,
					Clio.Package.SelectQueryHelper.BuildSelectQuery("SysSettingsValue",
						[new Clio.Package.SelectQueryHelper.SelectQueryColumnDefinition("GuidValue", "GuidValue")],
						[new Clio.Package.SelectQueryHelper.SelectQueryFilterDefinition("SysSettings.Code", "DefaultTimeZone",
								Clio.Package.SelectQueryHelper.TextDataValueType),
							new Clio.Package.SelectQueryHelper.SelectQueryFilterDefinition("SysAdminUnit", AllEmployeesRoleId,
								Clio.Package.SelectQueryHelper.GuidDataValueType)], rowCount: 1),
					"the All-Users value of DefaultTimeZone");
				values.GetArrayLength().Should().Be(1, because: "the zone came from DefaultTimeZone, so it has an All-Users value");
				string zoneId = ProcessDesignerStoredReads.TextOf(values[0], "GuidValue");
				JsonElement zones = await ProcessDesignerStoredReads.SelectInlineAsync(context,
					Clio.Package.SelectQueryHelper.BuildSelectQuery("TimeZone",
						[new Clio.Package.SelectQueryHelper.SelectQueryColumnDefinition("Code", "Code")],
						[new Clio.Package.SelectQueryHelper.SelectQueryFilterDefinition("Id", zoneId,
							Clio.Package.SelectQueryHelper.GuidDataValueType)], rowCount: 1),
					"the TimeZone the All-Users DefaultTimeZone points at");
				zones.GetArrayLength().Should().Be(1, because: $"the All-Users DefaultTimeZone '{zoneId}' is a TimeZone record");
				ProcessDesignerStoredReads.TextOf(zones[0], "Code").Should().BeEquivalentTo(zone,
					because: "the defaulted zone is the Code of the TimeZone the All-Users DefaultTimeZone points at");
			}
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[Test]
	[Description("TC-I-09: run-process on a process whose ONLY start is a timer is refused by the platform's manual-start check (ProcessCannotBeManuallyStartedException, which run-process reports as not-started with its no-manual-entry-point explanation) and no run is recorded (no processId). Any other launch failure fails the case. The process is deleted in finally.")]
	[AllureTag(RunProcessTool.ToolName)]
	[AllureName("run-process refuses a timer-only process")]
	public async Task RunProcess_Should_RefuseATimerOnlyProcess() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName("RunOnly");
			await Timers.ArrangeProcessAsync(context, created, processName, Timers.Descriptor(processName,
				[("Nightly", Timers.TimerElementJson("Nightly", Timers.DailyTimerJson()))]), "the timer-only process");

			// Act
			CallToolResult ran = await ProcessDesignerE2EArrange.CallToolAsync(context, RunProcessTool.ToolName,
				new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["process-name"] = processName
				});

			// Assert
			JsonObject reply = JsonNode.Parse(ToolText(ran))!.AsObject();
			Text(reply, "status").Should().Be(Timers.NotStartedStatus,
				because: "the platform refuses the launch before anything runs; the reply was: {0}", ToolText(ran));
			(Text(reply, "error") ?? string.Empty).Should().Contain(Timers.ManualStartRefusal,
				because: "only the ProcessCannotBeManuallyStartedException refusal carries this explanation, so a "
					+ "deadline, a credential fault or an uncompiled process cannot pass for it; the reply was: {0}", ToolText(ran));
			Text(reply, "processId").Should().BeNullOrEmpty(
				because: "a refused launch records no run, so no process id comes back; the reply was: {0}", ToolText(ran));
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	[TestCase("PastOnce", """{ "schedule": "once", "start": "2020-01-01T08:00", "timeZone": "UTC" }""", "is not in the future")]
	[TestCase("Feb30", """{ "schedule": "cron", "cron": "0 0 8 30 2 ? *", "start": "2090-01-01T00:00", "timeZone": "UTC" }""", "never fires")]
	[TestCase("EveryTwoWeeks", """{ "schedule": "week", "every": 2, "daysOfWeek": [ "mon" ], "at": "08:00", "start": "2090-01-01T00:00", "timeZone": "UTC" }""", TimerStartE2ESupport.EveryWeeksReason)]
	[TestCase("EveryFourteenDays", """{ "schedule": "day", "every": 14, "at": "08:00", "start": "2090-01-01T00:00", "timeZone": "UTC" }""", TimerStartE2ESupport.EveryWeeksReason)]
	[TestCase("CronFourteenDays", """{ "schedule": "cron", "cron": "0 0 8 */14 * ? *", "start": "2090-01-01T00:00", "timeZone": "UTC" }""", TimerStartE2ESupport.EveryWeeksReason)]
	[Description("TC-I-10: a timer the scheduler would never run as asked is refused before anything is saved - a once instant in the past, Feb 30, and \"every N weeks\" as week + every, as a day step of 14 and as a cron day-of-month step of 14 (Q12) - and the refusal names the reason. Nothing is built; the name is still recorded and removed in finally in case a server saved it.")]
	[AllureTag(ToolName)]
	[AllureName("create-business-process refuses a timer that would never run as asked")]
	public async Task CreateBusinessProcess_Should_RefuseATimerThatWouldNeverRunAsAsked(string caseName, string timerJson,
			string reason) {
		// Arrange
		await using ProcessDesignerArrangeContext context = await Timers.StartAsync();
		List<string> created = [];
		try {
			string processName = Timers.NewProcessName(caseName);
			string descriptor = Timers.Descriptor(processName, [("Refused", Timers.TimerElementJson("Refused", timerJson))]);

			// Act
			CallToolResult callResult = await Timers.CreateAsync(context, created, processName, descriptor);

			// Assert
			ShouldBeRefused(callResult, $"the {caseName} timer is checked before the save");
			LogText(callResult).Should().Contain(reason, because: "the refusal names why the timer cannot run as asked");
			LogText(callResult).Should().NotContain(CreatedLine, because: "a refused build creates nothing");
		} finally {
			await Timers.DeleteProcessesAsync(context, created);
		}
	}

	#endregion

	private static async Task<ArrangeContext> ArrangeAsync(bool requireReachableEnvironment) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (requireReachableEnvironment) {
			if (string.IsNullOrWhiteSpace(environmentName)) {
				Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName (with the ProcessDesignService package) to run create-business-process MCP E2E.");
			}
			if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
				Assert.Ignore($"create-business-process MCP E2E requires a reachable configured sandbox environment. '{environmentName}' was not reachable.");
			}
		}
		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(3));
		McpServerSession session = await McpServerSession.StartAsync(settings, cancellationTokenSource.Token);
		return new ArrangeContext(session, cancellationTokenSource, environmentName);
	}

	private sealed record ArrangeContext(
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource,
		string? EnvironmentName) : IAsyncDisposable {
		public async ValueTask DisposeAsync() {
			await Session.DisposeAsync();
			CancellationTokenSource.Dispose();
		}
	}
}
