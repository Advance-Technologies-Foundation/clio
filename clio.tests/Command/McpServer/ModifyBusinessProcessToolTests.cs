using System;
using System.IO;
using System.Text.Json;
using System.Reflection;
using Clio.Command;
using Clio.Command.McpServer.Prompts.ProcessDesigner;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Prompts.ProcessDesigner;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using System.Linq;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class ModifyBusinessProcessToolTests {
	private const string SampleOperations =
		"[{\"op\":\"removeElement\",\"elementName\":\"StartEvent1\"}]";

	private static readonly string RepositoryRoot = Path.GetFullPath(
		Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

	/// <summary>
	/// Reads a tool method's shipped <see cref="System.ComponentModel.DescriptionAttribute"/> text - the string an
	/// agent actually receives from <c>tools/list</c>, rather than a copy of it kept in the test.
	/// </summary>
	private static string ReadToolDescription(Type toolType, string methodName) =>
		toolType.GetMethod(methodName)!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

	[Test]
	[Category("Unit")]
	[Description("The modify contract names the timer block on addElement, the setTimer operation and that setElement refuses timer, and says to confirm a schedule with the user before saving; the prompt routes a timer like a filter or a signal to its own operation, says a kind change clears an unsent window, and carries the same confirmation (TC-U-14). No schedule vocabulary is in the contract (Q10).")]
	public void ModifyBusinessProcess_Description_ShouldOfferSetTimerAndTheTimerBlock() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("changedColumns?:[<ColumnName>,...]}, timer?, ",
			because: "addElement takes the timer block of a timerStart beside the signal block");
		description.Should().Contain("setTimer (elementName + timer:{...} - changes a timerStart schedule in place; setElement refuses timer)",
			because: "the operation that changes a timer start is named with its arguments and the setElement pointer");
		description.Should().Contain("A timerStart runs unattended: ask the user to confirm its schedule first.",
			because: "addElement and setTimer schedule runs nobody watches, so the contract gates the save on the user's confirmation");
		foreach (string member in new[] { "daysOfWeek", "repeatOnMisfire", "fromHour", "toHour", "dayOfMonth", "workday", "weekday" }) {
			description.Should().NotContain(member,
				because: "the contract carries no schedule vocabulary; that is the guide's (Q10)");
		}
		prompt.Should().Contain("(setFilter, setSignal, setTimer, setConnections)",
			because: "the prompt lists the timer among the members that have their own operation");
		prompt.Should().Contain("`setTimer` changes a `timerStart`'s schedule in place",
			because: "the prompt says what setTimer keeps and how the schedule group is replaced");
		prompt.Should().Contain("a change of kind clears a `start`/`end` you",
			because: "the server clears an unsent window when the kind changes, which a field-by-field reading would miss");
		prompt.Should().Contain("save one only after the user confirms its",
			because: "the prompt carries the same confirm-before-save rule as the contract");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract names the five intermediate event blocks on addElement and setElement with the guide that owns them, and gates a signalThrow on the user's confirmation of its name; the prompt says setElement changes those blocks in place, that setSignal and setTimer serve the start events only, and that setFilter sets a record wait's filter.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheIntermediateEventBlocks() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("formula?, scriptTask?, timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart?})",
			because: "addElement takes the event blocks on the element it adds");
		description.Should().Contain("creatioAi?, timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart? (get-guidance",
			because: "setElement changes the event blocks in place");
		description.Should().Contain("name=process-intermediate-events(-details) waits, throws, messageStart",
			because: "the setElement clause names the guide that owns the blocks");
		description.Should().Contain("A signalThrow reaches other processes: ask the user first.",
			because: "a thrown signal can start or resume processes the user never named, so the save waits for the user's confirmation");
		prompt.Should().Contain("`setSignal` and `setTimer` serve the START events only",
			because: "the start-event operations refuse a wait, so the prompt routes the wait to setElement");
		prompt.Should().Contain("`setFilter` / `clearFilter` set a",
			because: "a record wait's filter is set with the filter operations, not inside its block");
		prompt.Should().Contain("`get-guidance name=process-intermediate-events` owns",
			because: "the guide owns the five blocks and how to put one into an existing flow");
	}

	[Test]
	[Description("Both consent flags are set only after the user's yes: the confirm-running-instances description fits a refusal that counted the runs and one that could not, and the prompt says each flag goes only after their yes.")]
	public void ModifyBusinessProcess_ConsentTexts_ShouldAskForTheUsersYesFirst() {
		// Arrange
		PropertyInfo runningInstances = typeof(ModifyBusinessProcessArgs).GetProperties()
			.Single(property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name
				== "confirm-running-instances");

		// Act
		string description = runningInstances.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Be("Only after a user yes to the refusal's running-instances question; never unasked.",
			because: "the refusal asks one question whether or not it could count the runs, and the flag answers that question only");
		prompt.Should().Contain("`confirm-signal-throw: true` only after their",
			because: "the throw flag follows the user's yes to the signal's reach, never a guess");
		prompt.Should().Contain("`confirm-running-instances: true` only after their yes",
			because: "the running-instances flag follows the user's yes to stranding the runs");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract lists caption first among setElement's element-level fields, and the prompt says a caption renames a top-level element in place, keeping its code name, UId and parked runs, that the same caption sent back is no change, and that a caption empty after trimming and stripping is refused.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheCaptionRename() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("{caption?, useBackgroundMode?, ",
			because: "setElement's elementUpdate takes caption beside the other element-level fields");
		prompt.Should().Contain("`caption` renames a top-level element in the caller's language and keeps its code name, UId and parked runs",
			because: "the prompt says a rename changes only the caption");
		prompt.Should().Contain("(the same caption sent back is no change; text empty once trimmed and stripped of the characters a caption",
			because: "the prompt says a resend is a no-op and an empty caption is refused");
		prompt.Should().Contain("cannot store is refused, because an element always has a caption),",
			because: "the prompt gives the reason the empty caption is refused");
	}

	[Test]
	[Category("Unit")]
	[Description("The addElement field list names the openEditPage and preconfiguredPage blocks, each on its own element type, and says a generic userTask naming PreconfiguredPageUserTask is refused; the prompt says the same. Without it the modify contract offered no way to add either page element, and the server's refusal pointed at a block the contract never mentioned.")]
	public void ModifyBusinessProcess_Description_ShouldOfferBothPageBlocksOnAddElement() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act & Assert
		description.Should().Contain("openEditPage?, preconfiguredPage?, fileProcessing?, webService?, chatMessage?, creatioAi? (each only on its own element type",
			because: "addElement applies both page blocks (and the fileProcessing block), and each is valid only on its own element type");
		description.Should().Contain("a generic userTask cannot carry either page block, and one naming PreconfiguredPageUserTask",
			because: "the caller must learn the generic route is refused before the server tells it");
		ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess").Should().Contain(
			"a generic `userTask` cannot carry either block, and one naming",
			because: "the prompt must match its tool's contract");
	}

	[Test]
	[Category("Unit")]
	[Description("The addElement field list and the prompt say that a generic userTask naming AutoGeneratedPageUserTask or UserQuestionUserTask is refused (ENG-102537): nothing in CrtProcessBuilder can configure either task, so the server refuses them on every route, and the contract must say so before the refusal does.")]
	public void ModifyBusinessProcess_Description_ShouldNameTheRefusedPageTasks() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("PreconfiguredPageUserTask, AutoGeneratedPageUserTask, UserQuestionUserTask, ObjectFileProcessingUserTask, ReportFileProcessingUserTask, ProcessFileProcessingUserTask, WebServiceUserTask, SendChatMessageUserTask or ExecuteIntentUserTask is REFUSED",
			because: "the always-loaded field list must name every task the generic route is refused for, the three Process file tasks and the Call web service task included");
		prompt.Should().Contain("as is one naming `AutoGeneratedPageUserTask` or",
			because: "the prompt must match its tool's contract");
		prompt.Should().Contain("`UserQuestionUserTask`, which nothing here can configure",
			because: "both refused tasks must be named, not only the first");
		prompt.Should().Contain("In a process the designer built, User",
			because: "User dialog and Auto-generated page enumerate results only where the designer built them");
		prompt.Should().NotContain("results by column, User dialog",
			because: "the prompt must not present User dialog and Auto-generated page among the types clio builds");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102116: the modify-business-process prompt ties its package-update remedy to the user's approval, like the tool contracts, because the install rebuilds the configuration and restarts the site for every user.")]
	public void ModifyBusinessProcess_Prompt_ShouldTieThePackageUpdateToTheUsersApproval() {
		// Arrange, Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		prompt.Should().Contain("(install-process-builder, after user approval)",
			because: "a prompt that says only 'update it' reads as permission to run the install unasked");
	}

	[Test]
	[Category("Unit")]
	[Description("Pins the destructive classification of modify-business-process. This annotation - not the description prose - is what an MCP host reads to decide whether a call needs human approval, so a silent flip back to false would let a host auto-run it.")]
	public void ModifyBusinessProcess_Should_Be_Marked_As_Destructive() {
		// Arrange
		System.Reflection.MethodInfo method = typeof(ModifyBusinessProcessTool).GetMethod(nameof(ModifyBusinessProcessTool.ModifyBusinessProcess))!;
		McpServerToolAttribute attribute = method
			.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false)
			.Cast<McpServerToolAttribute>()
			.Single();

		// Act
		bool destructive = attribute.Destructive;

		// Assert
		destructive.Should().BeTrue(because: "modify-business-process edits an existing process in place and can revoke record permissions through an accessRights block");
	}

	[Test]
	[Description("Resolves the modify-business-process MCP tool for the requested environment and forwards the identity and operations into command options.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Resolve_Command_And_Forward_Operations() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand defaultCommand = new();
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleOperations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "the modify-business-process tool should forward a valid command payload for the requested environment");
		commandResolver.Received(1).Resolve<ModifyBusinessProcessCommand>(Arg.Is<ModifyBusinessProcessOptions>(options =>
			options.Environment == "docker_fix2" &&
			options.ProcessName == "UsrSampleProcess" &&
			options.OperationsJson == SampleOperations));
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool path should use the resolved command instance, not the startup one");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded modify-business-process options");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(SampleOperations,
			because: "the inline operations must be carried through to the command without modification");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("modify-business-process emits the deterministic compile-not-required note after a successful edit, so an agent does not mistake 'edited' for 'must be compiled to run' and force compile-creatio (ENG-95706).")]
	public void ModifyBusinessProcess_Should_Emit_CompileNotRequiredNote_On_Success() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleOperations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0, because: "the fake command reports a successful edit");
		result.Note.Should().Be(CommandExecutionResult.CompileNotRequiredNote,
			because: "a clio-edited process stays interpreted and needs no compile; the response note is the one channel the agent cannot skip (ENG-95706)");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("modify-business-process replaces the compile-not-required note when the request itself adds an element of type userTask: the task behind it may be a custom one that still needs a compile.")]
	public void ModifyBusinessProcess_Should_Emit_UserTaskCompileNote_When_The_Request_Adds_A_User_Task() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>()).Returns(new FakeModifyBusinessProcessCommand());
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);
		const string payload = """[{"op":"addElement","element":{"name":"Check1","type":"userTask","userTaskName":"UsrCheckTask"}}]""";

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(payload), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0, because: "the fake command reports success");
		result.Note.Should().Be(CommandExecutionResult.UserTaskCompileNote,
			because: "a flat 'not required' would let the agent run a process whose task was never compiled");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("modify-business-process suppresses the compile-not-required note when the edit FAILS — a failed mutation must not be told 'no compile needed' (ENG-95706).")]
	public void ModifyBusinessProcess_Should_Not_Emit_CompileNotRequiredNote_On_Failure() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand resolvedCommand = new(exitCode: 1);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(exitCode: 1), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleOperations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().NotBe(0, because: "the fake command reports a failed edit");
		result.Note.Should().NotBe(CommandExecutionResult.CompileNotRequiredNote,
			because: "a success-only signal must not ride a failed mutation");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards an addElement operation that adds a sendEmail element with its full email block verbatim — the tool is an opaque pass-through, so the new element type and every email field (mode, sender, To recipients, subject, HTML body, importance, ignoreErrors, manual-mode performer) ride through to the command without modification.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Forward_SendEmail_AddElement_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string sendEmailOps =
			"[{\"op\":\"addElement\",\"element\":{\"name\":\"SendEmail1\",\"type\":\"sendEmail\","
			+ "\"email\":{\"mode\":\"manual\",\"sender\":\"sales@example.com\",\"subject\":\"Order update\","
			+ "\"body\":\"<p>Hello</p>\",\"bodyFormat\":\"html\",\"to\":[{\"value\":\"to@example.com\"}],"
			+ "\"importance\":\"high\",\"ignoreErrors\":true,"
			+ "\"performer\":{\"type\":\"role\",\"role\":\"All employees\",\"showPage\":true}}}}]";
		FakeModifyBusinessProcessCommand defaultCommand = new();
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(sendEmailOps), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid sendEmail addElement operation must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded operations");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(sendEmailOps,
			because: "the sendEmail addElement operation and its whole email block must pass through unchanged (opaque pass-through)");
		ConsoleLogger.Instance.ClearMessages();
	}

	[TestCase("[{\"sourceElement\":\"OF1\",\"sourceElementParameter\":\"ObjectFiles\"},{\"processParameter\":\"Doc\"}]")]
	[TestCase("[]")]
	[Description("Forwards a setElement whose email block carries an attachments list verbatim - a list, and an EMPTY list, which removes every attachment: a forwarder that dropped the empty array would leave the attachments in place while the caller believes they are gone.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Forward_SendEmailAttachments_Verbatim(string attachments) {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		string operations = "[{\"op\":\"setElement\",\"elementName\":\"SE1\",\"elementUpdate\":{\"email\":{\"attachments\":"
			+ attachments + "}}}]";
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(operations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a setElement with an attachments list must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(operations,
			because: "the list, an empty one included, is the whole instruction of the replace rule and must arrive unchanged");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards an addElement carrying a webService block and a setElement changing it verbatim - service, method, timeoutSeconds and ignoreErrors, and an addMapping onto a generated parameter in the same batch (Q2, Q10) - so the opaque pass-through never reshapes the block the server resolves the service and method from.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Forward_WebService_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string operations =
			"[{\"op\":\"addElement\",\"element\":{\"name\":\"CallEcho\",\"type\":\"webService\","
			+ "\"webService\":{\"service\":\"UsrWscEchoService\",\"method\":\"UsrWscEcho\",\"timeoutSeconds\":30,"
			+ "\"ignoreErrors\":true}}},"
			+ "{\"op\":\"addMapping\",\"mapping\":{\"elementName\":\"CallEcho\",\"elementParameter\":\"title_In\","
			+ "\"processParameter\":\"Title\"}},"
			+ "{\"op\":\"setElement\",\"elementName\":\"CallDrift\",\"elementUpdate\":{\"webService\":"
			+ "{\"method\":\"UsrWscOrders2\",\"timeoutSeconds\":0,\"ignoreErrors\":false}}}]";
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(operations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a batch with a webService block must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(operations,
			because: "a zero timeout and a false flag clear stored values, so the block must reach the server byte for byte");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract and prompt state the attachments replace rule - to add one, send the described list plus the new one, and [] removes them all - beside the recipients' match-or-append, so an agent does not send one new entry expecting it to be appended and remove every other attachment.")]
	public void ModifyBusinessProcessTool_ShouldStateTheAttachmentsReplaceRule_InTheContractAndThePrompt() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("attachments REPLACES the list: to add one, send the described list plus the new one; [] removes them all",
			because: "the replace rule differs from the recipients' match-or-append and is decided at call time");
		description.Should().Contain("(read get-guidance name=process-send-email-attachments)",
			because: "the contract tells the agent which guide to read for the attachments block");
		prompt.Should().Contain("and `attachments` REPLACES the element's attachment list: describe the element immediately before, then send",
			because: "the prompt must make the agent describe first, because a stale list deletes rows added since");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract and prompt say a Send email recipient is replaced by an addMapping onto its slot; the prompt says a plain mapping keeps the recipient's type, a single Lookup record macro or a bare record id onto a recipient that references an object ends as a Lookup recipient of that object and repairs a designer-retyped one, a record id onto a recipient with no reference object or as an email.to value is refused naming the Contact or Account route, and an entry naming what the recipient holds changes nothing.")]
	public void ModifyBusinessProcessTool_ShouldStateTheRecipientReplacementRoute_InTheContractAndThePrompt() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("(replace one by addMapping onto its slot, e.g. Recipient1: same kind, or a record id/[#Lookup#] to make it Lookup; no removal)",
			because: "match-or-append never replaces a recipient, so the contract names the route that does, including the record route that retypes it Lookup");
		description.Should().NotContain("same-kind addMapping",
			because: "a record id or a single Lookup macro onto a recipient retypes it Lookup, so a same-kind-only rule would steer the agent off the repair route");
		description.Should().NotContain("cannot be replaced or removed through modify",
			because: "addMapping onto a recipient slot replaces it, so the retired claim would steer the agent away from the route");
		prompt.Should().Contain("to REPLACE one, `addMapping` onto its slot - `Recipient1`, `CopyRecipient1`, … - rewrites it in place.",
			because: "the prompt names the replacement route beside match-or-append");
		prompt.Should().Contain("mapping keeps the recipient's type, so map a source of the same kind (check describe's `type`/`referenceSchema`)",
			because: "a plain mapping keeps the slot's type, which is how the run reads the value");
		prompt.Should().NotContain("recipient KEEPS its type",
			because: "a record formula or a record id onto a recipient that references an object retypes it to Lookup, so the blanket claim is false");
		prompt.Should().Contain("A mapping whose `expression` or `value` is exactly one `[#Lookup.<object UId>.<record id>#]` macro, or a bare record",
			because: "both shapes of a fixed record are stored as the Lookup formula of the record's object");
		prompt.Should().Contain("ends as a Lookup recipient of that object (the record is",
			because: "the server types the recipient Lookup to the record's object and checks the record exists");
		prompt.Should().Contain("checked) and so also repairs a recipient a designer save retyped",
			because: "a designer save retypes a constant contact recipient, and the record route is the repair");
		prompt.Should().Contain("A record id onto a recipient with no reference object, or as an",
			because: "a record id has no object to resolve against on a recipient without a reference object");
		prompt.Should().Contain("`email.to`/`cc`/`bcc` `value`, is refused naming the route: add the contact or account through `email.to` with that",
			because: "the refusal names the accepted route, and the prompt names the same one");
		prompt.Should().Contain("`[#Lookup.<Contact or Account UId>.<id>#]`",
			because: "the server looks a record id up in Contact and Account, so advice naming only Contact sends an Account id into a second refusal");
		prompt.Should().Contain("`referenceSchema` `Contact` or `Account`",
			because: "the refusal names Contact or Account as the reference object of the accepted route");
		prompt.Should().Contain("An entry naming what the recipient already holds changes nothing",
			because: "a held recipient is a no-op before any refusal, so re-sending a described recipient is safe");
		prompt.Should().NotContain("never a bare contact id `value`",
			because: "a bare contact id onto a recipient that references Contact is stored as the formula, so the retired claim is false");
	}

	[Test]
	[Description("Forwards a setElement operation carrying a changeData block verbatim — the tool is an opaque pass-through, so the target source, every value-source kind (constant, processParameter, sourceElement pair, expression) and the whole block ride through to the command unmodified. Guards the one thing this repo CAN assert about the changeData contract: that clio does not reshape it on the way to the server.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Forward_ChangeData_SetElement_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string changeDataOps =
			"[{\"op\":\"setElement\",\"elementName\":\"UpdateContact\",\"elementUpdate\":{\"changeData\":{"
			+ "\"source\":\"Contact\",\"values\":["
			+ "{\"column\":\"JobTitle\",\"value\":\"Manager\"},"
			+ "{\"column\":\"Notes\",\"processParameter\":\"NoteTextParameter\"},"
			+ "{\"column\":\"AccountId\",\"sourceElement\":\"RecordModifiedSignal\","
			+ "\"sourceElementParameter\":\"RecordId\"},"
			+ "{\"column\":\"DueDate\",\"expression\":\"[#DateValue.2026-09-01#]\"}]}}}]";
		FakeModifyBusinessProcessCommand defaultCommand = new();
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(changeDataOps), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid changeData setElement operation must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded operations");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(changeDataOps,
			because: "the changeData block and every value-source kind in it must pass through unchanged — the "
				+ "server owns the semantics, so any reshaping here would silently alter what the caller asked for");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards a setElement operation carrying an openEditPage block verbatim - the tool is an opaque pass-through, so the destructive mode switch and its replacement payload ride through to the command unmodified. The mode switch is chosen deliberately: it is the operation whose refusal rules live entirely server-side, so a tool that reshaped the block would change which refusals the caller sees while every clio-side test still passed.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Forward_OpenEditPage_SetElement_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string openEditPageOps =
			"[{\"op\":\"setElement\",\"elementName\":\"OpenPage1\",\"elementUpdate\":{\"openEditPage\":{"
			+ "\"editMode\":\"edit\",\"recordId\":{\"processParameter\":\"AccountIdParameter\"},"
			+ "\"performer\":{\"type\":\"user\",\"showPage\":true},"
			+ "\"logActivity\":{\"enabled\":true,\"duration\":{\"value\":5,\"unit\":\"minutes\"}},"
			+ "\"completion\":{\"mode\":\"onSave\"}}}}]";
		FakeModifyBusinessProcessCommand defaultCommand = new();
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(openEditPageOps), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid openEditPage setElement operation must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded operations");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(openEditPageOps,
			because: "the openEditPage block must pass through unchanged - the mode switch, its record payload and "
				+ "the nested completion block are all judged server-side, so reshaping any of them here would "
				+ "alter the request without changing a single clio-side assertion");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("The rendered modify prompt carries no line duplicated verbatim and no clause left without its object. This is a MERGE guard, not a style check: the text is one 30-line sentence assembled from per-element fragments, so a merge that lands the same fragment twice, or truncates one mid-clause, produces a string that still compiles, still ships, and is fed verbatim to an LLM on every invocation - degrading instruction-following with nothing to notice it. That damage reached this file once already.")]
	[Category("Unit")]
	public void RenderedPrompt_Should_CarryNoDuplicatedLine_NorAClauseWithoutItsObject() {
		// Arrange
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("docker_fix2", "UsrSampleProcess");
		string[] lines = prompt.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();

		// Act
		string[] duplicatedNeighbours = lines
			.Zip(lines.Skip(1), (first, second) => first == second ? first : null)
			.Where(line => line != null)
			.ToArray()!;
		int connectionsClause = Regex.Matches(prompt,
			Regex.Escape("`setConnections` binds the \"Connected to\" links of the")).Count;

		// Assert
		duplicatedNeighbours.Should().BeEmpty(
			because: "a fragment landing twice is what a bad merge produces here, and a duplicated noun phrase "
				+ "inside one long sentence reads as emphasis to a model rather than as damage");
		connectionsClause.Should().Be(1,
			because: "the clause is what introduces setConnections; a second copy means one of them was cut off "
				+ "from the object it introduces, leaving an enumeration item that never says what it binds");
	}

	[Test]
	[Description("Returns a failed result without resolving any command when the environment name is empty.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Fail_When_Environment_Is_Empty() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("   ", JsonArgument.Text(SampleOperations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(-1,
			because: "an empty environment name is a validation error that must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<ModifyBusinessProcessCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Returns a failed result without resolving any command when no process identity is provided.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Fail_When_No_Identity_Provided() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleOperations), null, null));

		// Assert
		result.ExitCode.Should().Be(-1,
			because: "a missing process identity is a validation error that must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<ModifyBusinessProcessCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Returns a failed result without resolving any command when both a process name and uid are provided.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Fail_When_Both_Name_And_Uid_Provided() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(new ModifyBusinessProcessArgs(
			"docker_fix2", JsonArgument.Text(SampleOperations), "UsrSampleProcess", "5c58c4c4-134b-4744-9c67-96d9c69c9d55"));

		// Assert
		result.ExitCode.Should().Be(-1,
			because: "an ambiguous identity (both name and uid) is a validation error that must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<ModifyBusinessProcessCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Refuses empty operations as a caller error (exit code 1) without resolving any command.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Fail_When_Operations_Are_Empty() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text("   "), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(1,
			because: "empty operations is a validation error the caller fixes by sending them, so it answers 1, "
				+ "not -1, which means clio itself broke - and it must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<ModifyBusinessProcessCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards a setElement operation carrying an accessRights block verbatim — the tool is an opaque pass-through, so a replaced add collection, a remove collection cleared with an empty array, and the object retarget that clears the stored record filter all ride through unchanged, together with the setFilter re-issued in the same array.")]
	[Category("Unit")]
	public void ModifyBusinessProcess_Should_Forward_AccessRights_SetElement_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string accessRightsOps =
			"[{\"op\":\"setElement\",\"elementName\":\"GrantRights\",\"elementUpdate\":{\"accessRights\":{"
			+ "\"object\":\"Contact\",\"considerTimeInFilter\":false,"
			+ "\"add\":[{\"operations\":[\"read\"],\"level\":\"permit\","
			+ "\"grantee\":{\"type\":\"role\",\"role\":\"System administrators\"}}],"
			+ "\"remove\":[]}}},"
			+ "{\"op\":\"setFilter\",\"elementName\":\"GrantRights\",\"filter\":{\"object\":\"Contact\","
			+ "\"conditions\":[{\"column\":\"Id\",\"comparison\":\"equal\",\"processParameter\":\"ContactId\"}]}}]";
		FakeModifyBusinessProcessCommand defaultCommand = new();
		FakeModifyBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(accessRightsOps), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid accessRights setElement operation must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded operations");
		resolvedCommand.CapturedOptions!.OperationsJson.Should().Be(accessRightsOps,
			because: "replace-and-clear semantics live in the exact arrays the caller sent — an empty "
				+ "remove array means CLEAR, so dropping or rewriting it here would silently keep permissions "
				+ "the caller asked to stop revoking, and the paired setFilter must survive in the same order");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("modify-business-process drops the compile-not-required note when the server warns that the process cannot run until the configuration is compiled - the warning a Script task produces (ENG-92711), and any edit of a process the runtime does not interpret (ENG-94586). The two cannot both be acted on, and the note used to be appended unconditionally.")]
	[TestCase("Process 'UsrSampleProcess' carries C# in script task 'CalcTotal', so it cannot run until the configuration is compiled. Run compile-creatio on this environment after the save.",
		TestName = "ModifyBusinessProcess_Should_Not_Emit_CompileNotRequiredNote_When_A_ScriptTask_Requires_A_Compile")]
	[TestCase("The runtime does not interpret this process: it runs the process's generated class, so this edit was saved but does not run until the configuration is compiled. Until then a process compiled before keeps running as it was BEFORE the edit, with no error, and one never compiled cannot run.",
		TestName = "ModifyBusinessProcess_Should_Not_Emit_CompileNotRequiredNote_When_The_Runtime_Does_Not_Interpret_The_Process")]
	public void ModifyBusinessProcess_Should_Not_Emit_CompileNotRequiredNote_When_The_Server_Requires_A_Compile(string warning) {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeModifyBusinessProcessCommand resolvedCommand = new(warning: warning);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(resolvedCommand);
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleOperations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(0, because: "an edit that needs a compile still succeeded");
		(result.Note ?? string.Empty).Should().NotContain(CommandExecutionResult.CompileNotRequiredNote,
			because: "the server said this process cannot run until the configuration is compiled, and a note saying the opposite is what sends an agent past the compile");
		ConsoleLogger.Instance.ClearMessages();
	}

	private sealed class FakeModifyBusinessProcessCommand : ModifyBusinessProcessCommand {
		private readonly int _exitCode;
		private readonly string? _warning;

		public ModifyBusinessProcessOptions? CapturedOptions { get; private set; }

		public FakeModifyBusinessProcessCommand(int exitCode = 0, string? warning = null)
			: base(Substitute.For<IModifyBusinessProcessService>(), Substitute.For<IProcessDescriber>(),
				Substitute.For<ILogger>()) {
			_exitCode = exitCode;
			_warning = warning;
		}

		public override int Execute(ModifyBusinessProcessOptions options) {
			CapturedOptions = options;
			// The real command writes the server's warnings through the logger the tool captures; the fake
			// writes one the same way.
			if (_warning != null) {
				ConsoleLogger.Instance.WriteWarning(_warning);
			}
			return _exitCode;
		}
	}
	[Test]
	[Category("Unit")]
	[Description("Pins the DIRECTION of the record-filter consequence in the always-loaded tool description and in the prompt. An ABSENT record filter is the WIDENING state - the runtime gates on a non-empty filter, so the query runs unfiltered with record permissions disabled - while a PRESENT-but-conditionless one is the inert state. The shipped text had these two swapped, on every surface at once, which told callers that the widest permission change the feature can produce was harmless. Prose is the whole contract here: the element has no output parameters, so nothing at run time contradicts a wrong description.")]
	public void ModifyBusinessProcessTool_ShouldStateTheRecordFilterConsequence_InTheWideningDirection() {
		// Arrange
		string[] surfaces = [
			typeof(ModifyBusinessProcessTool).GetMethod(nameof(ModifyBusinessProcessTool.ModifyBusinessProcess))!
				.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description,
			ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess")
		];

		// Act & Assert
		foreach (string surface in surfaces) {
			surface.Should().Contain("EVERY record",
				because: "a Change access rights element with no record filter applies the change to every row of "
					+ "its object, and this is the only place a caller is ever told so");
			surface.Should().NotContain("matches no records",
				because: "that is the inverted claim this feature shipped with - it describes the "
					+ "present-but-conditionless state, and applying it to an absent filter presents the widest "
					+ "possible configuration as a no-op");
			surface.Should().NotContain("match no records",
				because: "the same inversion in the future tense - both phrasings reached shipped text before");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-102114: clio-knowledge decides whether a modify-path condition takes [#Name#] forms by finding the exact phrase 'every segment dot-separated' in this contract (process-branch-conditions, MODIFY PATH). The guidance ships on its own train, so the phrase is a cross-repository contract: rewording it under byte pressure would silently send every agent back to hand-assembling UId tokens.")]
	public void ModifyBusinessProcess_ShouldCarryThePhraseTheGuidanceGatesOn() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		bool carriesGate = description.Contains("every segment dot-separated", StringComparison.Ordinal);
		bool namesTheNameForm = description.Contains("Name a parameter as on create", StringComparison.Ordinal);

		// Assert
		carriesGate.Should().BeTrue(
			because: "clio-knowledge gates modify-path name expansion on this exact phrase; change both together");
		namesTheNameForm.Should().BeTrue(
			because: "the phrase only gates the guidance; the contract itself must still say a condition takes names");
	}

	[Test]
	[Category("Unit")]
	[Description("clio#1368 / #1300: the Lookup-value rule in modify-business-process carries its one exception. A Lookup on the schema registry (Add data EntitySchemaId, Modify data EntitySchemaUId, Delete data EntitySchemaId) holds the SCHEMA UId describe reports, not a record id; without the sentence the 'bare record Guid' rule beside it sends a caller to the view's row Id, the one value that failed at run time. And the object itself is set or changed only through setElement, which re-checks the element's values, filter and dependents - addMapping refuses both.")]
	public void ModifyBusinessProcess_ShouldStateTheSchemaRegistryLookupRule() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		int recordRule = description.IndexOf("takes a bare non-empty record Guid", StringComparison.Ordinal);
		int schemaRule = description.IndexOf("holds the schema UId", StringComparison.Ordinal);

		// Assert
		recordRule.Should().BeGreaterThan(-1, because: "the general rule the exception narrows must still be stated");
		schemaRule.Should().BeGreaterThan(recordRule,
			because: "the exception has to follow the general rule it narrows, in the same addMapping clause");
		description.Should().Contain("Add/Delete data EntitySchemaId, Modify data EntitySchemaUId",
			because: "naming the parameters is what lets a caller recognise the case before it writes one");
		description.Should().Contain("never a row Id",
			because: "the row id is the reference object's primary column, so a caller holding one must learn it is "
				+ "the wrong value before it writes one");
		description.Should().Contain("only setElement sets or changes that object",
			because: "addMapping refuses to set or change the object, so the contract has to name the route that does");
		ModifyBusinessProcessPrompt.PromptByProcess("env", "UsrSampleProcess").Should()
			.Contain("never the registry row Id", because: "the prompt states the same Lookup rule and must carry "
				+ "the same exception, or an agent following it passes the view's row Id and is refused");
	}


	[Test]
	[Category("Unit")]
	[Description("Neither write tool promises the character index for the whole 'Formula value error:' family, because the index is a PARSE artifact and half the measured family carries none. Three classes carry it - a syntax fault, 'Expression expected', and 'No applicable method'. Three do not - an unknown identifier ('Parameter \"X\" not found'), a type conversion ('Cannot convert type A to B'), and a newline. The last two are the commonest ways to get a formula wrong, so a caller told to expect an index goes looking for a missing one on exactly the messages that already say what to fix.")]
	public void FormulaRefusalDescriptions_ShouldScopeTheCharacterIndexToParseFaults() {
		// Arrange
		string modifyDescription = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));
		string createDescription = ReadToolDescription(typeof(CreateBusinessProcessTool),
			nameof(CreateBusinessProcessTool.CreateBusinessProcess));

		// Act
		(string Surface, string Text)[] surfaces = [
			("modify-business-process [Description]", modifyDescription),
			("create-business-process [Description]", createDescription)
		];

		// Assert
		foreach ((string surface, string text) in surfaces) {
			text.Should().NotContain("whole 'Formula value error:' family",
				because: $"'{surface}' would be scoping the index to the whole family, and the platform splits it "
					+ "down the middle: the index comes from the parser, so a fault raised after the parse - a "
					+ "binding or a conversion - has no position to report");
			text.Should().Contain("type mismatch",
				because: $"'{surface}' has to name a conversion fault as one that carries no index; 'Cannot convert "
					+ "type \"Decimal\" to \"Int32\"' is measured and says exactly what to fix, so sending a caller "
					+ "to look for an index it does not have is what makes them distrust it");
			text.Should().Contain("unknown identifier",
				because: $"'{surface}' has to name the other one; 'Parameter \"System\" not found' was measured "
					+ "three times over and appears in no exception list either description offered");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Every shipped clio surface that tells a caller how to get rid of a flow condition also carries the consequence of the destructive route. Removing the last conditional flow off an element stops the platform synthesizing the exclusive gateway, so EVERY outgoing flow is then taken - and describe reports kind:'sequence' on both, which reads exactly like the condition was cleared as asked. A surface that teaches remove-and-add without that sentence turns an approval gate into a parallel split silently.")]
	public void ClearingACondition_ShouldCarryTheGatewayHazard_OnEveryShippedSurface() {
		// Arrange
		const string hazard = "stops synthesizing the gateway";
		string toolDescription = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("env", "UsrSampleProcess");
		string capabilityMap = File.ReadAllText(Path.Combine(RepositoryRoot, "docs", "McpCapabilityMap.md"));

		// Act
		(string Surface, string Text)[] surfaces = [
			("modify-business-process [Description]", toolDescription),
			("modify-business-process prompt", prompt),
			("docs/McpCapabilityMap.md", capabilityMap)
		];

		// Assert
		foreach ((string surface, string text) in surfaces) {
			text.Should().Contain(hazard,
				because: $"'{surface}' tells a caller what to do about an unwanted flow condition, and without this "
					+ "consequence they take the remove-and-add route, lose the synthesized gateway, and every "
					+ "outgoing branch runs - measured on a stand at the shipping archive: an approval path became "
					+ "unreachable for every input and describe still reported kind:'sequence' on both flows");
		}
	}

	[Test]
	[Description("The unknown-argument hint lists confirm-layout-change. It is what an agent reads to recover "
		+ "from a rejected argument, and the call that needs recovering is the re-send after a layout refusal "
		+ "the user has already agreed to - an agent told the flag is not valid cannot act on that consent.")]
	public void ValidArgsHint_ShouldNameTheConfirmationArgument() {
		// Assert
		ModifyBusinessProcessTool.ValidArgsHint.Should().Contain("confirm-layout-change",
			because: "the hint is the only place an agent learns which spelling binds, and the two-spellings "
				+ "hazard is exactly what strands a re-send the user already approved");
	}

	[Test]
	[Category("Unit")]
	[Description("The consent flag binds from the name the tool DECLARES, and does not bind from the wire name the server uses. Every other fixture here builds the args record positionally in C#, so the kebab-case attribute was bound nowhere - and that is not hypothetical: the refusal message relayed to an agent used to name the server's camelCase spelling, the agent sent that, it deserialized to null, coalesced to false, and the user who had already agreed received the identical refusal with nothing to tell them why. The gate exists to collect that consent; this is the assertion that it is not dropped.")]
	public void ConfirmLayoutChange_ShouldBindFromTheDeclaredName_AndNotFromTheServersWireName() {
		// Act
		ModifyBusinessProcessArgs declared = JsonSerializer.Deserialize<ModifyBusinessProcessArgs>(
			"{\"env\":\"e\",\"Operations\":\"[]\",\"confirm-layout-change\":true}")!;
		ModifyBusinessProcessArgs wireName = JsonSerializer.Deserialize<ModifyBusinessProcessArgs>(
			"{\"env\":\"e\",\"Operations\":\"[]\",\"confirmLayoutChange\":true}")!;

		// Assert
		declared.ConfirmLayoutChange.Should().BeTrue(
			because: "confirm-layout-change is the only spelling the tool declares, so it is the only one an "
				+ "agent can be told to send");
		wireName.ConfirmLayoutChange.Should().BeNull(
			because: "an undeclared member deserializes to null and is then SILENTLY coalesced to false - which "
				+ "is why no message reaching an agent may name the server's wire spelling. If this ever starts "
				+ "binding, the two names have been merged and the relay sentence can be reconsidered");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract's addParameter type list names File and FileCollection and refuses a constant on a File (ENG-95984, CU-04). No other test pins the type list, so a later description trim would drop the two types unseen.")]
	public void ModifyBusinessProcess_Description_ShouldNameTheFileParameterTypes_InAddParameter() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		description.Should().Contain("Date/Date-time/Time/Guid/Collection/File/FileCollection - plus Lookup,",
			because: "the addParameter type list is where an agent learns which types an edit accepts");
		description.Should().Contain("not a formula; refused on a Collection or File), or ",
			because: "a File has no constant form, and the contract must say so before the server refuses it");
		description.Should().Contain("a Collection defaults to Out, a FileCollection to Variable, unless you set one",
			because: "a FileCollection does not follow a Collection's Out default, and an agent expecting Out gets a Variable parameter with no notice");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract's addParameter offers itemProperties to declare the columns of a Collection, with its per-item keys, the Variable item default and the one nested level - the same clause as create, so the two tools cannot teach different shapes.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheDeclaredItemShape_InAddParameter() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		description.Should().Contain("or itemProperties [{name, type, direction?, caption?, description?, referenceSchema?, "
				+ "itemProperties?}] to declare the columns of a Collection (each Variable unless set; one nested "
				+ "Collection level)",
			because: "the declared item shape, its keys and its two limits are stated where addParameter is");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract and its prompt offer setTracing with its one argument and send the caller to process-tracing (ENG-102111): a traced run stores every parameter value, so the always-loaded text must name the switch AND where its costs are explained, or an agent switches it on without telling the user.")]
	public void ModifyBusinessProcess_Description_ShouldOfferSetTracingAndRouteToItsGuide() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("setTracing (enabled:true|false): process tracing, on the version root",
			because: "the operation, its argument and its family-wide scope are what a caller decides at call time");
		description.Should().Contain("get-guidance name=process-tracing",
			because: "the data and volume costs live in the guide, and the contract must route there");
		description.Should().Contain("this clio requires 1.6.6.299, for caption, messageStart, creatioAi, timer, setTimer, chatMessage, values, mergeFrom, webService, email.attachments, itemProperties, setTracing,",
			because: "the stated floor must match the [RequiresPackage] literal (raised by setTracing, then by the File types, then by the fileProcessing element and its report and files groups, then by itemProperties, then by email.attachments, then by the tightened unscoped-files refusal, then by the webService block, then by mergeFrom)");
		prompt.Should().Contain("`clearConnections`, or `setTracing`",
			because: "the prompt's operation list must match its tool's contract");
		prompt.Should().Contain("`get-guidance name=process-tracing`, tell the user",
			because: "the prompt must make the agent explain the cost before switching tracing on");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify prompt names the message start's type and block, says that nothing outside the run continues it, renames its message through setElement, and gives the recipe that replaces a start - three operations in one call, because removeElement deletes the start's flow - with the warning that a process without its simple start can no longer be run by hand or by API and hangs its callers.")]
	public void ModifyBusinessProcessPrompt_ShouldOfferTheMessageStartAndTheReplacementRecipe() {
		// Arrange
		const string processName = "UsrSampleProcess";

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", processName).ReplaceLineEndings(" ")
			.Replace("\t", string.Empty);

		// Assert
		prompt.Should().Contain("a message start is `type:\"messageStart\"` with its `messageStart` block (`name`)",
			because: "the prompt's element list must match its tool's contract");
		prompt.Should().Contain("and by nothing outside the run",
			because: "an agent must not add a message start as a trigger for an e-mail or another process");
		prompt.Should().Contain("that block renames its message in place",
			because: "a rename keeps the element, its UId and its flow");
		prompt.Should().Contain("`removeElement` also deletes the start's flow, so the `addFlow` is required",
			because: "a replacement without addFlow leaves a start that leads nowhere");
		prompt.Should().Contain("first point whatever reads a record signal start's `RecordId` at another source",
			because: "removeElement keeps the readers of the removed start: a parameter value that reads it makes the save refuse the edit, a record filter that reads it saves without a word and fails at run time");
		prompt.Should().Contain("Before you replace the `startEvent` by ANY other start, tell the user what is lost",
			because: "a signal or timer start loses the manual launch and the callers just as a message start does");
		prompt.Should().Contain("Never leave message starts as the only starts",
			because: "replacing the last signal or timer start by a message start leaves a process nothing can run");
		prompt.Should().Contain("the process can no longer be run by hand or by API",
			because: "the user must hear what replacing the simple start costs before it is saved");
		prompt.Should().Contain("process that already calls it hangs, even when a signal or timer start remains",
			because: "a sub-process call needs the simple start, and the callers are not in the process being edited");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract offers the fileProcessing block on addElement and setElement and routes it to process-files, and its prompt carries the setElement merge rule: inside attachments and saveTo an omitted member keeps its stored value, a value source replaces as a whole, and a different group is a refused source change. An agent that resends the whole described block on every edit, or expects an omitted member to clear, rewrites or loses configuration nobody asked to change.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheFileProcessingBlockAndItsMergeRule() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("openEditPage, preconfiguredPage, fileProcessing, webService, sendChatMessage, callCreatioAi - and the same block as create-business-process",
			because: "addElement applies the fileProcessing block only on its own element type");
		description.Should().Contain("subProcess?, fileProcessing?, webService?, chatMessage?, creatioAi?, timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart? (get-guidance",
			because: "setElement reconfigures a Process file element in place through the same block");
		description.Should().Contain("name=process-files the fileProcessing block",
			because: "the contract must route the block to the guide that owns it");
		prompt.Should().Contain("and a `fileProcessing` element's `fileProcessing` block, merged MEMBER BY MEMBER",
			because: "a partial setElement keeps every member it does not send");
		prompt.Should().Contain("a value source (`recordId`) replaces as a whole when sent",
			because: "a value source is the one member that is not merged field by field");
		prompt.Should().Contain("and null never clears",
			because: "the wire cannot tell an explicit null from an omitted member");
		prompt.Should().Contain("different group is refused as a source change (remove the element and add a new one;",
			because: "the variant is fixed once built");
		prompt.Should().Contain("drops the element's flows and the mappings INTO it, but NOT the bindings that read its outputs",
			because: "removeElement removes only the mappings that target the element, so the readers of its outputs survive");
		prompt.Should().Contain("are left dangling and the process saves but cannot start, so re-point or remove them BEFORE the",
			because: "a dangling reader is saved without error and only the run refuses, so the agent must clear readers first");
		prompt.Should().Contain("`removeElement` (an earlier operation of the same batch is enough), and confirm with the user first)",
			because: "replacing the element breaks every binding that reads its outputs, which the user must agree to");
		prompt.Should().NotContain("the mappings that read its outputs, so confirm",
			because: "the earlier rule claimed removing the element drops the mappings that read its outputs, which the package never does");
		prompt.Should().Contain("never a generic `userTask` naming `ObjectFileProcessingUserTask`,",
			because: "addElement must not take the generic route the server refuses");
		prompt.Should().Contain("`ReportFileProcessingUserTask` or `ProcessFileProcessingUserTask`;",
			because: "the generic route is refused for the Generated report and Process parameter tasks too");
	}

	[Test]
	[Category("Unit")]
	[Description("modify-business-process names the chatMessage block on addElement and setElement, refuses SendChatMessageUserTask on the generic route (Q1), routes the block to its guide, and its prompt states the partial-update rules: an omitted member is kept, columnValues: [] clears, and a switch to custom needs the new message in the same update.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheChatMessageBlockAndItsSetElementRules() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("fileProcessing, webService, sendChatMessage, callCreatioAi - and the same block",
			because: "addElement applies the chatMessage block only on its own element type");
		description.Should().Contain("WebServiceUserTask, SendChatMessageUserTask or ExecuteIntentUserTask is REFUSED",
			because: "the Send chat message task is refused on the generic route (Q1)");
		description.Should().Contain("name=process-send-chat-message the chatMessage block",
			because: "the contract must route the block to the guide that owns it");
		prompt.Should().Contain("a Send chat message element is `type:\"sendChatMessage\"` with its `chatMessage` block, never a generic",
			because: "the prompt must match its tool's generic-route refusal");
		prompt.Should().Contain("`columnValues: []` clears the column values, and switching to `messageSource: \"custom\"` needs the new",
			because: "an empty list is the only way to clear the column values, and a switch to custom must carry its text");
		prompt.Should().Contain("A described `chatMessage` block",
			because: "describe reports the block in its write shape with three describe-only members");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract offers the creatioAi block on addElement and setElement, names ExecuteIntentUserTask among the generic-route refusals, takes a Call Creatio.ai status code in setFlowResults and routes the block to its guide; the prompt carries the setElement rules - retarget re-syncs and is guarded, resync and a same-agent resend on a drifted element re-sync under that guard, files alone avoids that refusal, files replaces the slots, a source-less entry is refused and dropping it is refused while something reads the slot - and the replay rules for a described block: drop the describe-only members, a missing or unreadable Sub-agent makes the replay a files-only edit, and a block with no agent needs files or a Sub-agent.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheCreatioAiBlockAndItsSetElementRules() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("webService, sendChatMessage, callCreatioAi - and the same block",
			because: "addElement applies the creatioAi block only on its own element type");
		description.Should().Contain("SendChatMessageUserTask or ExecuteIntentUserTask is REFUSED",
			because: "the Call Creatio.ai task is refused on the generic route");
		description.Should().Contain("name=process-call-creatio-ai the creatioAi block",
			because: "the contract must route the block to the guide that owns it");
		description.Should().Contain("by caption, record id or (Approval, callCreatioAi) outcome code",
			because: "a branch from the element selects its status codes, not captions only");
		description.Should().Contain("this clio requires 1.6.6.299, for caption, messageStart, creatioAi,",
			because: "the floor clause names the block an older package refuses as an undeclared key");
		prompt.Should().Contain("a Call Creatio.ai element is `type:\"callCreatioAi\"` with its",
			because: "the prompt must match its tool's generic-route refusal");
		prompt.Should().Contain("another `agent` retargets the element and re-syncs its",
			because: "a retarget regenerates the element's parameters, which the agent must expect");
		prompt.Should().Contain("`[]` removes every slot, omitted leaves them unchanged",
			because: "an empty files list is the only way to remove every slot");
		prompt.Should().Contain("members other than `agent`, `agentUId` and `files` are describe-only: drop the describe-only members (sent",
			because: "describe reports the block with describe-only members, which the guide says to drop before a replay");
		prompt.Should().Contain("While its `inSync` is absent (the Sub-agent not found or",
			because: "sending back the block of a missing or unreadable Sub-agent is a files-only edit, not a refusal");
		prompt.Should().Contain("without `files` its replay is refused (\"specifies nothing to change\") - select a Sub-agent with `agent`.",
			because: "an element that calls no Sub-agent describes no agent, and the server refuses a replay that names nothing to change");
		prompt.Should().Contain("A described `timer` block re-applies unchanged: its `storedCron`, `designerKind` and `scheduled` are",
			because: "the timer replay rule must name what it re-applies like, not lean on the creatioAi sentence before it");
		prompt.Should().Contain("retypes); `resync: true`, or the same `agent` sent back on a drifted element, re-syncs with the",
			because: "a resend of the same Sub-agent on a drifted element is guarded like resync: true");
		prompt.Should().Contain("to avoid that refusal send `files` alone - the incidental re-sync then runs only if nothing reads what it",
			because: "a files-only block avoids the refusal but still re-syncs when nothing reads what the re-sync changes");
		prompt.Should().Contain("to keep such slots omit `files` - a list without that entry removes the slot (refused while something",
			because: "dropping a source-less entry from the list removes a working designer slot");
		prompt.Should().Contain("reads that slot - then omit `files`), so tell the user first.",
			because: "the server refuses to remove a slot something reads, so omitting files is then the only way to keep it");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract offers the webService block on addElement and setElement and names WebServiceUserTask among the generic-route refusals (Q1, Q15), and its prompt carries the setElement rules - an omitted member is kept, method alone switches within the service, service without method is refused, 0 and false clear - and the replay rule for a described block. An agent that cannot see the block builds the generic userTask the server refuses.")]
	public void ModifyBusinessProcess_Description_ShouldOfferTheWebServiceBlockAndItsSetElementRules() {
		// Arrange
		string description = ReadToolDescription(typeof(ModifyBusinessProcessTool),
			nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", "UsrSampleProcess");

		// Assert
		description.Should().Contain("fileProcessing?, webService?, chatMessage?, creatioAi? (each only on",
			because: "addElement applies the webService block only on its own element type");
		description.Should().Contain("ProcessFileProcessingUserTask, WebServiceUserTask, SendChatMessageUserTask or ExecuteIntentUserTask is REFUSED",
			because: "the Call web service task is refused on the generic route (Q1)");
		description.Should().Contain("fileProcessing?, webService?, chatMessage?, creatioAi?, timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart? (get-guidance",
			because: "setElement reconfigures a Call web service element in place through the same block");
		description.Should().Contain("name=process-web-service the webService block",
			because: "the contract must route the block to the guide that owns it");
		prompt.Should().Contain("never a generic `userTask` naming `WebServiceUserTask`;",
			because: "the prompt must match its tool's generic-route refusal");
		prompt.Should().Contain("and a `webService` element's `webService` block: an omitted member keeps its stored value (except that a",
			because: "a partial setElement keeps every member it does not send");
		prompt.Should().Contain("service change resets the timeout unless `timeoutSeconds` is sent), `method`",
			because: "the package resets the timeout on a service change, as the designer does, unless the block sends one");
		prompt.Should().Contain("service's methods, `timeoutSeconds: 0` clears the timeout and `ignoreErrors: false` clears the flag.",
			because: "0 and false are how a stored timeout and flag are cleared, not values to store");
		prompt.Should().Contain("A described `webService` block re-applies unchanged: its `serviceUId`, `serviceResolved`,",
			because: "describe reports service in its write shape and the UId in a describe-only member");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify prompt states how a fileProcessing setElement clears and what it does to a stored storage pair, as the bundled CrtProcessBuilder behaves: attachments.recordId and attachments.sort are objects cleared by an EMPTY OBJECT; saveTo.linkColumn \"\" re-derives the designer's column (or is refused when none can be derived) and never clears the link; without attachments.object a consistent pair - dedicated or SysFile - is kept and an unpaired or invalid one is rewritten with a notice. An agent told that an empty string clears the link column sends it expecting an unlinked copy and gets the designer's column, and one told the pair is always kept is surprised by a rewrite.")]
	public void ModifyBusinessProcessPrompt_ShouldStateTheFileProcessingClearingAndPairRules() {
		// Arrange
		const string processName = "UsrSampleProcess";

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", processName);

		// Assert
		prompt.Should().Contain("and `attachments.sort` are objects, so an EMPTY OBJECT `{}` clears one, and null never clears;",
			because: "the two clearable members are objects on the wire, so an empty string cannot clear them");
		prompt.Should().Contain("`saveTo.linkColumn: \"\"` does NOT clear the link - it goes back to the column the designer derives, and is",
			because: "the package resolves an empty linkColumn as 'not given' and derives the designer's column again");
		prompt.Should().NotContain("an empty string or",
			because: "the earlier rule said an empty string clears saveTo.linkColumn, which the package never does");
		prompt.Should().Contain("consistent stored pair (dedicated or SysFile) is kept, and an unpaired or invalid one is rewritten from its own",
			because: "the package keeps a consistent stored pair, SysFile included, and repairs any other with a notice");
		prompt.Should().NotContain("a SysFile pair refuses",
			because: "the earlier rule refused the whole fileProcessing update on a stored SysFile pair");
		prompt.Should().NotContain("SysFile storage is not supported",
			because: "the bundled CrtProcessBuilder writes SysFile storage as the Object source and as every variant's target");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify prompt states how a setElement merges the report and files groups: report.recordId and report.fileNameSuffix replace as a whole and an empty object clears one, an empty fileNameSuffixColumn clears the column, an omitted separateReports is written true only on create or with a different printable and kept otherwise, a printable of another object clears the filter, scope and suffix column while one of the same object keeps them, and files replaces as a whole and cannot be emptied. An agent that expects an omitted member to clear, or a printable swap to keep a filter written for another object, edits a report element into one that generates the wrong records.")]
	public void ModifyBusinessProcessPrompt_ShouldStateTheReportAndFilesMergeRules() {
		// Arrange
		const string processName = "UsrSampleProcess";

		// Act
		string prompt = ModifyBusinessProcessPrompt.PromptByProcess("sandbox", processName);

		// Assert
		prompt.Should().Contain("Inside `report` the same merge holds:",
			because: "the report group merges member by member like attachments and saveTo");
		prompt.Should().Contain("`report.recordId` and `report.fileNameSuffix` replace as a whole and an EMPTY OBJECT clears one,",
			because: "the two value sources of the report group are cleared by an empty object, never by null");
		prompt.Should().Contain("`report.fileNameSuffixColumn: \"\"` clears the column, and an omitted `separateReports` is written `true`",
			because: "an empty suffix column clears it, and an MS Word printable forces separate reports on");
		prompt.Should().Contain("only on create or when `report.printable` names a DIFFERENT printable - otherwise (the same printable",
			because: "the package forces separateReports on only when the printable changes, not when the same one is re-sent");
		prompt.Should().Contain("re-sent, or none sent) the stored value is kept.",
			because: "an agent told every edit rewrites separateReports to true expects a stored false to be reset when it is kept");
		prompt.Should().Contain("A `report.printable` of ANOTHER object clears the stored filter, record",
			because: "a printable of another object invalidates the stored filter, scope and suffix column");
		prompt.Should().Contain("scope and suffix column unless the same block sends their replacement; one of the SAME object keeps them and",
			because: "a printable of the same object keeps them, which differs from the designer and must be stated");
		prompt.Should().Contain("`files` is ONE value source: sent, it replaces the binding as a whole;",
			because: "the files group is not merged field by field");
		prompt.Should().Contain("it cannot be emptied, because an element whose `Files` are bound to nothing keeps",
			because: "the server refuses a files group naming no source");
		prompt.Should().Contain("the whole process from starting.",
			because: "an element whose Files is bound to nothing makes the platform refuse to start the process - it does not copy nothing and succeed");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify contract's accessRights clause keeps the hazard that a Change access rights element can build green and change nothing, beside its route to process-access-rights. docs/knowledge/ProcessModel/change-access-rights-runs-green-and-changes-nothing.md requires the tool descriptions to keep carrying it: the element has no output parameters, so an agent that reads a successful build as 'the rights changed' has nothing at run time to correct it. The Process file element's description trimmed the sentence once to pay for its own text; this pin keeps the next trim from doing so unseen.")]
	public void ModifyBusinessProcess_Description_ShouldKeepTheAccessRightsBuildsGreenAndChangesNothingHazard() {
		// Arrange
		Type toolType = typeof(ModifyBusinessProcessTool);

		// Act
		string description = ReadToolDescription(toolType, nameof(ModifyBusinessProcessTool.ModifyBusinessProcess));

		// Assert
		description.Should().Contain(
			"get-guidance name=process-access-rights owns that block in full, including what a supplied collection REPLACES, what a read-back cannot see and the configuration that builds green and changes nothing)",
			because: "the always-loaded contract must say a green build is no evidence the rights changed, and route to the guide that names that configuration");
	}


	[Test]
	[Category("Unit")]
	[Description("confirm-signal-throw and confirm-running-instances bind from their declared kebab-case names and reach the command options each on its own; the server's camelCase wire names do not bind. The refusals the server sends name exactly the declared spellings.")]
	public void ModifyBusinessProcess_Should_Forward_Each_Consent_From_Its_Declared_Name() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(new FakeModifyBusinessProcessCommand());
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);
		const string prefix = "{\"environment-name\":\"docker_fix2\",\"process-name\":\"UsrSampleProcess\",\"operations\":[]";
		ModifyBusinessProcessArgs signal = JsonSerializer.Deserialize<ModifyBusinessProcessArgs>(
			prefix + ",\"confirm-signal-throw\":true}")!;
		ModifyBusinessProcessArgs running = JsonSerializer.Deserialize<ModifyBusinessProcessArgs>(
			prefix + ",\"confirm-running-instances\":true}")!;
		ModifyBusinessProcessArgs wireNames = JsonSerializer.Deserialize<ModifyBusinessProcessArgs>(
			prefix + ",\"confirmSignalThrow\":true,\"confirmRunningInstances\":true}")!;

		// Act
		tool.ModifyBusinessProcess(signal);
		tool.ModifyBusinessProcess(running);

		// Assert
		commandResolver.Received(1).Resolve<ModifyBusinessProcessCommand>(Arg.Is<ModifyBusinessProcessOptions>(
			options => options.ConfirmSignalThrow && !options.ConfirmRunningInstances));
		commandResolver.Received(1).Resolve<ModifyBusinessProcessCommand>(Arg.Is<ModifyBusinessProcessOptions>(
			options => !options.ConfirmSignalThrow && options.ConfirmRunningInstances));
		wireNames.ConfirmSignalThrow.Should().BeNull(
			because: "the server's wire spelling is not the argument, so it must not carry a consent");
		wireNames.ConfirmRunningInstances.Should().BeNull(
			because: "the server's wire spelling is not the argument, so it must not carry a consent");
		ModifyBusinessProcessTool.ValidArgsHint.Should().Contain("confirm-signal-throw",
				because: "the unknown-argument hint is where an agent recovering a re-send learns the spelling that binds")
			.And.Contain("confirm-running-instances",
				because: "the unknown-argument hint is where an agent recovering a re-send learns the spelling that binds");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("modify-business-process declares its one write, so a refusal the server asks before the save reaches the caller as side-effect none with advice to do what the refusal asks.")]
	public void ModifyBusinessProcess_Should_Report_No_Side_Effect_When_The_Server_Asks_Before_The_Save() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyBusinessProcessCommand>(Arg.Any<ModifyBusinessProcessOptions>())
			.Returns(new RefusedBeforeWriteModifyCommand());
		ModifyBusinessProcessTool tool = new(new FakeModifyBusinessProcessCommand(), ConsoleLogger.Instance,
			commandResolver);

		// Act
		CommandExecutionResult result = tool.ModifyBusinessProcess(
			new ModifyBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleOperations), "UsrSampleProcess", null));

		// Assert
		result.ExitCode.Should().Be(1, because: "the edit was refused");
		result.SiteResponse.Should().NotBeNull(because: "the refusal is the site's own answer");
		result.Diagnostic.SideEffect.Should().Be("none",
			because: "the server asked before saving and the call sends no other write");
		result.Diagnostic.RetryAdvice.Should().Be(DataWriteDiagnostic.ConfirmationRequiredAdvice,
			because: "the next step is the user's answer, not a fix of the request's shape");
	}

	private sealed class RefusedBeforeWriteModifyCommand : ModifyBusinessProcessCommand {
		public RefusedBeforeWriteModifyCommand()
			: base(Substitute.For<IModifyBusinessProcessService>(), Substitute.For<IProcessDescriber>(),
				Substitute.For<ILogger>()) {
		}

		public override int Execute(ModifyBusinessProcessOptions options) {
			SiteResponseCapture.RecordRefusalThatLeftNothing(new SiteHttpResponse(200,
				"{\"ModifyProcessResult\":{\"success\":false,\"errorMessage\":\"Nothing was saved.\"}}"), 1,
				DataWriteDiagnostic.ConfirmationRequiredAdvice);
			return 1;
		}
	}
}
