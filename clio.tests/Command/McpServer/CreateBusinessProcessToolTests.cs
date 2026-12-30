using Clio.Command;
using System.Reflection;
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
public class CreateBusinessProcessToolTests {
	private const string SampleDescriptor =
		"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[],\"flows\":[]}";

	[Test]
	[Category("Unit")]
	[Description("Pins the destructive classification of create-business-process. This annotation - not the description prose - is what an MCP host reads to decide whether a call needs human approval, so a silent flip back to false would let a host auto-run it.")]
	public void CreateBusinessProcess_Should_Be_Marked_As_Destructive() {
		// Arrange
		System.Reflection.MethodInfo method = typeof(CreateBusinessProcessTool).GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!;
		McpServerToolAttribute attribute = method
			.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false)
			.Cast<McpServerToolAttribute>()
			.Single();

		// Act
		bool destructive = attribute.Destructive;

		// Assert
		destructive.Should().BeTrue(because: "create-business-process can author a changeAccessRights element with remove entries or a restrict-level entry on a signalStart process, so a host set to auto-run non-destructive tools would otherwise install an autonomous permission revoke unattended");
	}

	[Test]
	[Description("Resolves the create-business-process MCP tool for the requested environment and forwards the inline descriptor and package override into command options.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Resolve_Command_And_Forward_Descriptor() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeCreateBusinessProcessCommand defaultCommand = new();
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleDescriptor), "MyApp"));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "the create-business-process tool should forward a valid command payload for the requested environment");
		commandResolver.Received(1).Resolve<CreateBusinessProcessCommand>(Arg.Is<CreateBusinessProcessOptions>(options =>
			options.Environment == "docker_fix2" &&
			options.DescriptorJson == SampleDescriptor &&
			options.PackageName == "MyApp"));
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool path should use the resolved command instance, not the startup one");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded create-business-process options");
		resolvedCommand.CapturedOptions!.DescriptorJson.Should().Be(SampleDescriptor,
			because: "the inline descriptor must be carried through to the command without modification");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("create-business-process emits the deterministic compile-not-required note after a successful create, so an agent does not mistake 'created' for 'must be compiled to run' and force compile-creatio (ENG-95706).")]
	public void CreateBusinessProcess_Should_Emit_CompileNotRequiredNote_On_Success() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleDescriptor), "MyApp"));

		// Assert
		result.ExitCode.Should().Be(0, because: "the fake command reports a successful create");
		result.Note.Should().Be(CommandExecutionResult.CompileNotRequiredNote,
			because: "a clio-built process is interpreted and needs no compile; the response note is the one channel the agent cannot skip, and it stops the force-compile the incident showed (ENG-95706)");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("create-business-process replaces the compile-not-required note when the request itself adds an element of type userTask: the task behind it may be a custom one that still needs a compile.")]
	public void CreateBusinessProcess_Should_Emit_UserTaskCompileNote_When_The_Request_Adds_A_User_Task() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>()).Returns(new FakeCreateBusinessProcessCommand());
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);
		const string payload = """{"name":"UsrProc","packageName":"Custom","elements":[{"name":"Check1","type":"userTask","userTaskName":"UsrCheckTask"}],"flows":[]}""";

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(payload), "MyApp"));

		// Assert
		result.ExitCode.Should().Be(0, because: "the fake command reports success");
		result.Note.Should().Be(CommandExecutionResult.UserTaskCompileNote,
			because: "a flat 'not required' would let the agent run a process whose task was never compiled");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("create-business-process suppresses the compile-not-required note when the create FAILS — a failed mutation must not be told 'no compile needed' (ENG-95706; mirrors UpdateEntitySchema_Should_NotEmitCompileNotRequiredNote_WhenUpdateFails).")]
	public void CreateBusinessProcess_Should_Not_Emit_CompileNotRequiredNote_On_Failure() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeCreateBusinessProcessCommand resolvedCommand = new(exitCode: 1);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(exitCode: 1), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleDescriptor), "MyApp"));

		// Assert
		result.ExitCode.Should().NotBe(0, because: "the fake command reports a failed create");
		result.Note.Should().NotBe(CommandExecutionResult.CompileNotRequiredNote,
			because: "a success-only signal must not ride a failed mutation — a failed create may still need follow-up work");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards a descriptor that contains a sendEmail element with its full email block verbatim — the tool is an opaque pass-through, so the new element type and every email field (mode, sender, To/Cc recipients, subject, HTML body — including the [[param:…]] / [[element:…]] process-macro placeholders clio never resolves or rewrites, the server does — importance, ignoreErrors, manual-mode performer), plus the readData element, flows and parameters the macros reference, ride through to the command byte-for-byte.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Forward_SendEmail_Descriptor_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string sendEmailDescriptor =
			"{\"name\":\"UsrSendEmailProc\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"ReadOrder\",\"type\":\"readData\",\"readData\":{\"source\":\"Order\",\"mode\":\"first\"}},{\"name\":\"SendEmail1\","
			+ "\"type\":\"sendEmail\",\"email\":{\"mode\":\"manual\",\"sender\":\"sales@example.com\","
			+ "\"subject\":\"Order update\",\"body\":\"<p>Hello [[param:ContactName]], order [[element:ReadOrder.ResultEntity.Number]]</p>\",\"bodyFormat\":\"html\","
			+ "\"to\":[{\"value\":\"to@example.com\"}],\"cc\":[{\"processParameter\":\"ManagerContact\"}],"
			+ "\"importance\":\"high\",\"ignoreErrors\":true,"
			+ "\"performer\":{\"type\":\"role\",\"role\":\"All employees\",\"showPage\":true}}}],"
			+ "\"flows\":[{\"source\":\"ReadOrder\",\"target\":\"SendEmail1\"}],"
			+ "\"parameters\":[{\"name\":\"ContactName\",\"type\":\"Text\",\"direction\":\"In\"}]}";
		FakeCreateBusinessProcessCommand defaultCommand = new();
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(sendEmailDescriptor), null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid sendEmail descriptor must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded sendEmail descriptor");
		resolvedCommand.CapturedOptions!.DescriptorJson.Should().Be(sendEmailDescriptor,
			because: "the sendEmail element, its whole email block, and the [[param:…]] / [[element:…]] body "
				+ "placeholders must pass through byte-for-byte (opaque pass-through) — clio never resolves or "
				+ "rewrites the macros; the server does");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards a descriptor whose sendEmail element carries an email.attachments list verbatim - one entry per source kind (an element file output, a dotted collection item, a process parameter, an expression) - so the opaque pass-through never reshapes the list the server turns into attachment rows.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Forward_SendEmailAttachments_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string attachmentsDescriptor =
			"{\"name\":\"UsrSendFilesProc\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"SE1\",\"type\":\"sendEmail\","
			+ "\"email\":{\"mode\":\"manual\",\"subject\":\"Your invoice\",\"to\":[{\"processParameter\":\"Contact\"}],"
			+ "\"attachments\":[{\"sourceElement\":\"GenerateInvoice\",\"sourceElementParameter\":\"ReportFiles\"},"
			+ "{\"sourceElement\":\"ReadContractFiles\",\"sourceElementParameter\":\"ObjectFiles.File\"},"
			+ "{\"processParameter\":\"Documents\"},{\"expression\":\"[#Documents#]\"}]}}],\"flows\":[]}";
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(attachmentsDescriptor), null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a descriptor with an attachments list must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions!.DescriptorJson.Should().Be(attachmentsDescriptor,
			because: "every attachment entry and its source must reach the server byte for byte, or the email attaches "
				+ "other files than the caller named");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards a descriptor whose webService element carries the whole block - service, method, timeoutSeconds, ignoreErrors - and whose mappings[] set a request value, a nested item and RequestBody on the generated names in the same request (Q2, Q5, Q10) verbatim, so the opaque pass-through never reshapes what the server resolves and binds.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Forward_WebService_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string webServiceDescriptor =
			"{\"name\":\"UsrCallEchoProc\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"CallEcho\","
			+ "\"type\":\"webService\",\"webService\":{\"service\":\"UsrWscEchoService\",\"method\":\"UsrWscEcho\","
			+ "\"timeoutSeconds\":30,\"ignoreErrors\":true}}],\"flows\":[],"
			+ "\"mappings\":[{\"elementName\":\"CallEcho\",\"elementParameter\":\"title_In\",\"processParameter\":\"Title\"},"
			+ "{\"elementName\":\"CallEcho\",\"elementParameter\":\"items_In.name_In\",\"value\":\"first\"},"
			+ "{\"elementName\":\"CallEcho\",\"elementParameter\":\"RequestBody\",\"expression\":\"[#Body#]\"}]}";
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(webServiceDescriptor), null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a descriptor with a webService element must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions!.DescriptorJson.Should().Be(webServiceDescriptor,
			because: "the block and the mappings onto its generated names must reach the server byte for byte");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names email.attachments in the email shape with its three source members and tells the agent to read its guide, and the prompt names the member and the Process file element as a source of the files an email sends - an agent that cannot see the member builds an email without its files.")]
	public void CreateBusinessProcessTool_ShouldNameEmailAttachments_InTheContractAndThePrompt() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("attachments? (files the email SENDS, one row per entry, each exactly one of processParameter | "
				+ "sourceElement+sourceElementParameter | expression; read get-guidance name=process-send-email-attachments)",
			because: "the email shape is where an agent learns the member, its entry shape and the guide to read for it");
		prompt.Should().Contain("`performer`, and `attachments` - the files the email sends, one entry per attachment row",
			because: "the prompt's Send email sentence must name the member beside the other email fields");
		prompt.Should().Contain("list that output in a Send email element's `email.attachments`",
			because: "the Process file paragraph must name the consumer, or the agent does not know the files can be emailed");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract says a Send email performer contact takes a process parameter or an element output by name - the server expands the name before the save - so an agent does not hand-write a meta path it can misspell.")]
	public void CreateBusinessProcessTool_ShouldNameTheByNameForms_OfTheEmailPerformerContact() {
		// Arrange
		System.ComponentModel.DescriptionAttribute attribute = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!;

		// Act
		string toolDescription = attribute.Description;

		// Assert
		toolDescription.Should().Contain(
			"contact? (a formula, [#Param#]/[#Element.Output#] by name; defaults to the current user)",
			because: "the email shape is where an agent learns which spelling the performer contact accepts and its default");
	}

	[Test]
	[Description("Forwards a descriptor that contains an openEditPage element with its full block verbatim - the tool is an opaque pass-through, so the new element type and every field (page, recordType, editMode, defaultValues, recordId, recommendation, hint, performer, logActivity, resultsByColumn, completion) rides through to the command byte-for-byte. EDIT mode with a record is used deliberately: the add-mode path is what every describer fixture already pins, so the mode that carries a record is the one whose pass-through was unproven.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Forward_OpenEditPage_Descriptor_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string openEditPageDescriptor =
			"{\"name\":\"UsrOpenEditPageProc\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"OpenPage1\","
			+ "\"type\":\"openEditPage\",\"openEditPage\":{\"page\":\"AccountPageV2\",\"editMode\":\"edit\","
			+ "\"recordId\":{\"processParameter\":\"AccountIdParameter\"},"
			+ "\"recommendation\":\"Check the account details\",\"hint\":\"Confirm the address\","
			+ "\"performer\":{\"type\":\"role\",\"role\":\"All employees\"},"
			+ "\"logActivity\":{\"enabled\":false},"
			+ "\"completion\":{\"mode\":\"onSave\"}}}],"
			+ "\"flows\":[],"
			+ "\"parameters\":[{\"name\":\"AccountIdParameter\",\"type\":\"Lookup\",\"referenceSchema\":\"Account\",\"direction\":\"In\"}]}";
		FakeCreateBusinessProcessCommand defaultCommand = new();
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(openEditPageDescriptor), null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid openEditPage descriptor must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded openEditPage descriptor");
		resolvedCommand.CapturedOptions!.DescriptorJson.Should().Be(openEditPageDescriptor,
			because: "the openEditPage element and its whole block must pass through byte-for-byte - clio validates "
				+ "none of it and the server owns every refusal, so a tool that reshaped the block would change "
				+ "which refusals the caller sees");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Returns a failed result without resolving any command when the environment name is empty.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Fail_When_Environment_Is_Empty() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeCreateBusinessProcessCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CreateBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("   ", JsonArgument.Text(SampleDescriptor), null));

		// Assert
		result.ExitCode.Should().Be(-1,
			because: "an empty environment name is a validation error that must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<CreateBusinessProcessCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Refuses an empty descriptor as a caller error (exit code 1) without resolving any command.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Fail_When_Descriptor_Is_Empty() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeCreateBusinessProcessCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		CreateBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text("   "), null));

		// Assert
		result.ExitCode.Should().Be(1,
			because: "an empty descriptor is a validation error the caller fixes by sending one, so it answers 1, "
				+ "not -1, which means clio itself broke - and it must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<CreateBusinessProcessCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Forwards a descriptor that contains a changeAccessRights element with its full accessRights block verbatim — the tool is an opaque pass-through, so the target object, considerTimeInFilter, both permission collections and every grantee kind (role by name, employee by contact formula, and selectedEmployees with its Contact-rooted filter), plus the element record filter that decides WHICH records are affected, ride through to the command byte-for-byte. Guards the one thing this repo CAN assert about the accessRights contract: that clio does not reshape it on the way to the server.")]
	[Category("Unit")]
	public void CreateBusinessProcess_Should_Forward_AccessRights_Descriptor_Verbatim() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		const string accessRightsDescriptor =
			"{\"name\":\"UsrGrantRightsProc\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"GrantRights\","
			+ "\"type\":\"changeAccessRights\",\"caption\":\"Grant rights\",\"accessRights\":{\"object\":\"Order\","
			+ "\"considerTimeInFilter\":true,"
			+ "\"add\":[{\"operations\":[\"read\",\"edit\"],\"level\":\"delegate\","
			+ "\"grantee\":{\"type\":\"role\",\"role\":\"All employees\"}},"
			+ "{\"operations\":[\"delete\"],\"grantee\":{\"type\":\"selectedEmployees\","
			+ "\"filter\":{\"conditions\":[{\"column\":\"Name\",\"comparison\":\"contain\",\"value\":\"Supervisor\"}]}}}],"
			+ "\"remove\":[{\"operations\":[\"delete\"],"
			+ "\"grantee\":{\"type\":\"employee\",\"contact\":\"[#SysVariable.CurrentUserContact#]\"}}]},"
			+ "\"filter\":{\"object\":\"Order\",\"conditions\":[{\"column\":\"Id\",\"comparison\":\"equal\","
			+ "\"processParameter\":\"OrderId\"}]}}],"
			+ "\"parameters\":[{\"name\":\"OrderId\",\"type\":\"Guid\",\"direction\":\"In\"}]}";
		FakeCreateBusinessProcessCommand defaultCommand = new();
		FakeCreateBusinessProcessCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(accessRightsDescriptor), null));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid changeAccessRights descriptor must be forwarded for the requested environment");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded accessRights descriptor");
		resolvedCommand.CapturedOptions!.DescriptorJson.Should().Be(accessRightsDescriptor,
			because: "the accessRights block, every grantee kind and the element record filter must pass "
				+ "through byte-for-byte — the server owns the semantics, and this element has no output "
				+ "parameters, so a reshaping here would change what rights are written with nothing to report it");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("create-business-process drops the compile-not-required note when the server warns that the process cannot run until the configuration is compiled - the warning a Script task produces (ENG-92711). The two cannot both be acted on, and the note used to be appended unconditionally.")]
	public void CreateBusinessProcess_Should_Not_Emit_CompileNotRequiredNote_When_The_Server_Requires_A_Compile() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeCreateBusinessProcessCommand resolvedCommand = new(warning: "Process 'UsrSampleProcess' carries C# in script task 'CalcTotal', so it cannot run until the configuration is compiled. Run compile-creatio on this environment after the save.");
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(resolvedCommand);
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateBusinessProcess(
			new CreateBusinessProcessArgs("docker_fix2", JsonArgument.Text(SampleDescriptor), "MyApp"));

		// Assert
		result.ExitCode.Should().Be(0, because: "a build that needs a compile still succeeded");
		(result.Note ?? string.Empty).Should().NotContain(CommandExecutionResult.CompileNotRequiredNote,
			because: "the server said this process cannot run until the configuration is compiled, and a note saying the opposite is what sends an agent past the compile");
		ConsoleLogger.Instance.ClearMessages();
	}

	private sealed class FakeCreateBusinessProcessCommand : CreateBusinessProcessCommand {
		private readonly int _exitCode;
		private readonly string? _warning;

		public CreateBusinessProcessOptions? CapturedOptions { get; private set; }

		public FakeCreateBusinessProcessCommand(int exitCode = 0, string? warning = null)
			: base(Substitute.For<ICreateBusinessProcessService>(), Substitute.For<IProcessDescriber>(),
				Substitute.For<ILogger>()) {
			_exitCode = exitCode;
			_warning = warning;
		}

		public override int Execute(CreateBusinessProcessOptions options) {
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
	[Description("Both process-write contracts state what a targetProcessParameter mapping is - a binding read whenever the parameter is read, one per parameter - rather than an assignment made when a branch runs, route signal starts on one object to mergeFrom and every other branch to a formulaTask each, and say a merged parameter takes no direction (ENG-103081, ENG-103990). Without it a multi-start process mapped each branch into one shared parameter and read it empty.")]
	public void ProcessWriteTools_ShouldStateTheBindingSemanticsOfAProcessParameterMapping() {
		// Arrange
		string create = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
		string modify = typeof(ModifyBusinessProcessTool)
			.GetMethod(nameof(ModifyBusinessProcessTool.ModifyBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Assert
		create.Should().Contain("a BINDING, read live, not a flow-time assignment",
			because: "the build contract must say a mapping is not an assignment made when a branch runs");
		create.Should().Contain("last per parameter wins (warned)",
			because: "a second mapping silently replaced the first");
		create.Should().Contain("signal starts on one object use mergeFrom, other branches a formulaTask each",
			because: "mergeFrom merges only signal starts on one object, so the contract must also name the route for "
				+ "every other branch - the same decision the binding warnings apply (ENG-103990)");
		create.Should().Contain("mergeFrom (process-multi-start; omit direction: always Internal)",
			because: "the server refuses any other direction on a merged parameter, so a first attempt with Variable "
				+ "would cost a round trip");
		modify.Should().Contain("A targetProcessParameter mapping is a BINDING, read live, not a flow-time assignment",
			because: "addMapping shares the semantics and must state them too");
		modify.Should().Contain("signal starts on one object use mergeFrom, other branches a formulaTask each",
			because: "modify has no removeMapping, so the caller needs the route that replaces a binding per branch");
		modify.Should().Contain("mergeFrom (omit direction: always Internal)",
			because: "addParameter takes the same member, and the server refuses a direction on it");
	}

	[Test]
	[Category("Unit")]
	[Description("The always-loaded tool description and the prompt route a Pre-configured page to type preconfiguredPage and say the generic userTask route naming PreconfiguredPageUserTask is refused. That route cannot carry the page, and a package that does not refuse it builds an element that fails at run time, so the prose is what keeps a caller off it.")]
	public void CreateBusinessProcessTool_ShouldSteerAPreconfiguredPageOffTheGenericUserTaskRoute() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		// Whole phrases on purpose: both surfaces already say "refused" about other things (a Classic UI page,
		// an unknown type), so a bare word would pass with this sentence deleted.
		toolDescription.Should().Contain("userTask naming PreconfiguredPageUserTask cannot carry the block and is REFUSED",
			because: "the always-loaded description must say the generic route is refused, not merely discouraged");
		prompt.Should().Contain("`PreconfiguredPageUserTask`, which cannot carry the block and is refused",
			because: "the prompt steers the build and must name the task the generic route is refused for");
		prompt.Should().Contain("except `PreconfiguredPageUserTask` and `OpenEditPageUserTask`",
			because: "step (1) sends every list-user-tasks name to a generic userTask, so it must carve out the two page tasks");
	}

	[Test]
	[Category("Unit")]
	[Description("The create-business-process prompt's step (1) carves out AutoGeneratedPageUserTask and UserQuestionUserTask: the server refuses both on every route (ENG-102537) because nothing in this builder can configure them, so a list-user-tasks name must not be sent down the generic userTask route for them.")]
	public void CreateBusinessProcessPrompt_ShouldCarveOutTheRefusedPageTasks() {
		// Arrange
		const string environmentName = "sandbox";

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName(environmentName);

		// Assert
		prompt.Should().Contain("`AutoGeneratedPageUserTask` and `UserQuestionUserTask`, which are refused",
			because: "step (1) must carve out the two tasks the server refuses on every route");
	}

	[Test]
	[Category("Unit")]
	[Description("Pins the DIRECTION of the record-filter consequence in the always-loaded tool description and in the prompt. An ABSENT record filter is the WIDENING state - the runtime gates on a non-empty filter, so the query runs unfiltered with record permissions disabled - while a PRESENT-but-conditionless one is the inert state. The shipped text had these two swapped, on every surface at once, which told callers that the widest permission change the feature can produce was harmless. Prose is the whole contract here: the element has no output parameters, so nothing at run time contradicts a wrong description.")]
	public void CreateBusinessProcessTool_ShouldStateTheRecordFilterConsequence_InTheWideningDirection() {
		// Arrange
		string[] surfaces = [
			typeof(CreateBusinessProcessTool).GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
				.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description,
			CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox")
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
	[Description("The create contract, its descriptor argument and its prompt name the isTracing field and route to process-tracing (ENG-102111): an agent that does not know the field opens the designer for a checkbox, and one that does not know the costs switches it on by default.")]
	public void CreateBusinessProcessTool_ShouldOfferIsTracingAndRouteToItsGuide() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("isTracing:true (process tracing: a traced run logs every parameter value) by name=process-tracing",
			because: "the always-loaded description must name the field and the guide that explains its costs");
		toolDescription.Should().Contain("this clio requires 1.6.6.299 (for messageStart, creatioAi, timer, chatMessage, values, mergeFrom, webService, email.attachments, itemProperties, isTracing,",
			because: "the stated floor must match the [RequiresPackage] literal (raised by isTracing, then by the File types, then by the fileProcessing element and its report and files groups, then by itemProperties, then by email.attachments, then by the tightened unscoped-files refusal, then by the webService block, then by mergeFrom, then by filter-condition values, then by the chatMessage block; the tokens this description names elsewhere are left out of the clause)");
		prompt.Should().Contain("Add `isTracing: true` only when the user wants runs traced",
			because: "the prompt must keep tracing a diagnostic, never a default");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract's parameters[] clause names the File and FileCollection types and refuses a constant on a File (ENG-95984, CU-03). No other test pins the type list, so a later description trim would drop the two types unseen and an agent would read them as unsupported.")]
	public void CreateBusinessProcessTool_ShouldNameTheFileParameterTypes_InTheParametersClause() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		toolDescription.Should().Contain("type (a supported scalar, Lookup, Collection, File or FileCollection - other types rejected;",
			because: "the parameters[] type list is where an agent learns which types a build accepts");
		toolDescription.Should().Contain("not a formula; refused on a Collection or File)",
			because: "a File has no constant form, and the contract must say so before the server refuses it");
		toolDescription.Should().Contain("a Collection defaults to direction Out, a FileCollection to Variable, unless you set one",
			because: "a FileCollection does not follow a Collection's Out default, and an agent expecting Out gets a Variable parameter with no notice");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract's parameters[] clause offers itemProperties to declare the columns of a Collection, with its per-item keys, the Variable item default and the one nested level. It is where the always-loaded contract tells an agent that a collection no output can be mirrored from can still be shaped, and the guidance gates on this exact wording, so a trim that drops it sends agents back to a shapeless collection.")]
	public void CreateBusinessProcessTool_ShouldOfferTheDeclaredItemShape_InTheParametersClause() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		// (nothing to act on - the contract is the attribute itself)

		// Assert
		toolDescription.Should().Contain("or itemProperties [{name, type, direction?, caption?, description?, referenceSchema?, "
				+ "itemProperties?}] to declare the columns of a Collection (each Variable unless set; one nested "
				+ "Collection level)",
			because: "the declared item shape, its keys and its two limits are stated where the parameters are");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the fileProcessing element type (not its never-emitted processFile alias), its fileProcessing block and the three groups that select its variant - attachments, report and files - and routes the block to process-files; its prompt says the group is the variant and that a generic userTask naming any of the three Process file tasks is refused. No other test pins the token, so a later description trim would drop it unseen and an agent would build the generic userTask the server refuses.")]
	public void CreateBusinessProcessTool_ShouldOfferTheFileProcessingElementAndRouteToItsGuide() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("|scriptTask|fileProcessing|webService|sendChatMessage|callCreatioAi|timerWait|signalWait|signalThrow|messageWait|messageThrow (aliases ",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().NotContain("processFile",
			because: "the server accepts processFile on build but never emits it, and it reads like the Process-parameter variant, so the contract names only fileProcessing");
		toolDescription.Should().Contain("fileProcessing? (fileProcessing elements only - the Process file element, whose ONE group is its variant: attachments (Object attachments) | report (Generated report) | files (Process parameter); get-guidance name=process-files owns the block)",
			because: "the block clause names the element, the three groups that select the variant and the guide that owns the block");
		prompt.Should().Contain("not a generic `userTask` naming one of the three Process file tasks, which carries no",
			because: "the prompt must keep the agent off the generic route the server refuses");
		prompt.Should().Contain("except the three Process file tasks (`ObjectFileProcessingUserTask`,",
			because: "the list-user-tasks step must not hand the agent a Process file task name for a generic userTask");
		prompt.Should().Contain("`ReportFileProcessingUserTask`, `ProcessFileProcessingUserTask`), which are built as a `fileProcessing` element;",
			because: "the Generated report and Process parameter tasks are carved out as well");
		prompt.Should().Contain("Object attachments; `report` for Generated report (an MS Word printable: `report.printable` takes",
			because: "the report group selects the Generated report variant and takes list-printables' templateId");
		prompt.Should().Contain("since this element cannot create one); `files` for Process parameter (a FileCollection, a File or an",
			because: "the files group selects the Process parameter variant");
		prompt.Should().Contain("element's file output; it only saves, so `saveTo` is required and `useInProcess` is refused).",
			because: "the Process parameter variant's run time cannot use its files in the process");
		prompt.Should().Contain("The ONE group the block carries IS the element's variant: `attachments` for",
			because: "the group selects the variant, so an agent must send exactly one");
		prompt.Should().Contain("Read `get-guidance name=process-files` before writing it",
			because: "the guide owns the block's members and refusals");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the webService element type and its webService block - a registered web service, REST or SOAP alike, and its method (Q2, Q15) - and its prompt carves WebServiceUserTask out of the generic userTask route (Q1), says request values go through mappings on the generated names and that an unregistered service is the user's to register, and routes the block to process-web-service. A later description trim would drop the token unseen, and an agent would build the generic userTask the server refuses.")]
	public void CreateBusinessProcessTool_ShouldOfferTheWebServiceElementAndRouteToItsGuide() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("|fileProcessing|webService|sendChatMessage|callCreatioAi|timerWait|signalWait|signalThrow|messageWait|messageThrow (aliases ",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().Contain("webService? (webService elements only - a registered REST/SOAP service and its method; get-guidance name=process-web-service owns the block)",
			because: "the block clause names what the block selects, that the service must already be registered, and the guide that owns the block");
		prompt.Should().Contain("and except `WebServiceUserTask` (Call web service), which is built as a `webService` element;",
			because: "the list-user-tasks step must not hand the agent the Call web service task for a generic userTask");
		prompt.Should().Contain("`userTask` naming `WebServiceUserTask`, which is refused.",
			because: "the prompt must keep the agent off the generic route the server refuses");
		prompt.Should().Contain("(`<name>_In`, a nested item dotted, `RequestBody` for a raw body)",
			because: "request values are set through mappings on the generated names, not inside the block");
		prompt.Should().Contain("that is not registered cannot be called from here - tell the user to register it in Studio > Web",
			because: "registering a service is outside the builder, so the agent stops and tells the user");
		prompt.Should().Contain("Read `get-guidance name=process-web-service` before writing it",
			because: "the guide owns the block's members, notices and refusals");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the timerStart type and its timer block and says to confirm the schedule with the user before saving, and the prompt names all three for a scheduled process (TC-U-13) - the contract carries only the type and the block (Q10); the schedule vocabulary lives in the timer-start guide, whose pointer is a merge gate behind its release.")]
	public void CreateBusinessProcessTool_ShouldOfferTheTimerStartElement() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("type:startEvent|signalStart|timerStart|messageStart|endEvent|",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().Contain("signal?, timer?, ",
			because: "the element fields name the timer block beside the signal block of the other triggered start");
		toolDescription.Should().Contain("A timerStart runs unattended: ask the user to confirm its schedule first.",
			because: "a timer start schedules runs nobody watches, so the contract gates the save on the user's confirmation");
		foreach (string member in new[] { "daysOfWeek", "repeatOnMisfire", "fromHour", "toHour", "dayOfMonth", "workday", "weekday" }) {
			toolDescription.Should().NotContain(member,
				because: "the contract carries no schedule vocabulary; that is the guide's (Q10)");
		}
		prompt.Should().Contain("use a `timerStart` element with its `timer` block",
			because: "the prompt routes a scheduled process to the timer start instead of a workaround");
		prompt.Should().Contain("save one only after the user confirms that schedule",
			because: "the prompt carries the same confirm-before-save rule as the contract");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the sendChatMessage type, its chatMessage block and the guide that owns it, and the prompt keeps the agent off the generic SendChatMessageUserTask route the server refuses (Q1) - the contract carries only the type, the block and the pointer (Q10), the guide everything else.")]
	public void CreateBusinessProcessTool_ShouldOfferTheSendChatMessageElementAndRouteToItsGuide() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("|webService|sendChatMessage|callCreatioAi|timerWait|signalWait|signalThrow|messageWait|messageThrow (aliases ",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().Contain("chatMessage? (sendChatMessage elements only - get-guidance name=process-send-chat-message owns the block)",
			because: "the block clause names the element type and the guide that owns the block");
		prompt.Should().Contain("and except `SendChatMessageUserTask` (Send chat message), which is built as a `sendChatMessage` element;",
			because: "the list-user-tasks step must not hand the agent the chat task for a generic userTask");
		prompt.Should().Contain("`userTask` naming `SendChatMessageUserTask`, which is refused.",
			because: "the prompt must keep the agent off the generic route the server refuses");
		prompt.Should().Contain("personalised text is a formula mapped onto the element's `Message`",
			because: "a constant message is sent verbatim, so personalisation goes through a mapping");
		prompt.Should().Contain("Read `get-guidance name=process-send-chat-message` before",
			because: "the guide owns the block's members, notices and refusals");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the callCreatioAi type, its creatioAi block and the guide that owns it, and the prompt keeps the agent off the generic ExecuteIntentUserTask route the server refuses - the contract carries only the type, the block and the pointer, the guide everything else; the prompt says how the Sub-agent's parameters are bound, read and branched on.")]
	public void CreateBusinessProcessTool_ShouldOfferTheCallCreatioAiElementAndRouteToItsGuide() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("|sendChatMessage|callCreatioAi|timerWait|signalWait|signalThrow|messageWait|messageThrow (aliases ",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().Contain("creatioAi? (callCreatioAi elements only - get-guidance name=process-call-creatio-ai owns the block)",
			because: "the block clause names the element type and the guide that owns the block");
		toolDescription.Should().Contain("this clio requires 1.6.6.299 (for messageStart, creatioAi,",
			because: "the floor clause names the block an older package refuses as an undeclared key");
		prompt.Should().Contain("and except `ExecuteIntentUserTask` (Call Creatio.ai), which is built as a `callCreatioAi` element;",
			because: "the list-user-tasks step must not hand the agent the Sub-agent task for a generic userTask");
		prompt.Should().Contain("`userTask` naming `ExecuteIntentUserTask`, which is refused.",
			because: "the prompt must keep the agent off the generic route the server refuses");
		prompt.Should().Contain("branch on its status with `flows[].results` naming the status codes",
			because: "a branch from the element is an activity-result branch, not a formula");
		prompt.Should().Contain("Read `get-guidance name=process-call-creatio-ai` before",
			because: "the guide owns the block's members, notices and refusals");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the five intermediate event types, their blocks and the guide that owns them, and gates a signalThrow on the user's confirmation of its name; the prompt routes a wait, a notification and a hand-over to them and keeps a scheduled or record-triggered process on its start.")]
	public void CreateBusinessProcessTool_ShouldOfferTheIntermediateEventsAndRouteToTheirGuide() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		toolDescription.Should().Contain("|callCreatioAi|timerWait|signalWait|signalThrow|messageWait|messageThrow (aliases ",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().Contain("timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart? (each on its own type only - get-guidance name=process-intermediate-events first)",
			because: "the block clause names the event blocks and the guide that owns them");
		toolDescription.Should().Contain("A signalThrow reaches other processes: ask the user first.",
			because: "a thrown signal can start or resume processes the user never named, so the save waits for the user's confirmation");
		ToolContractShortForm.SafetyDuty.IsMatch("A signalThrow reaches other processes: ask the user first.")
			.Should().BeTrue(because: "the sentence must carry a safety marker so the short contract keeps it");
		prompt.Should().Contain("wait a fixed time (\"wait 2 days, then remind\") -> `timerWait`",
			because: "the prompt routes a delay to the timer wait");
		prompt.Should().Contain("`signalThrow`, which reaches every process listening for that name on the environment",
			because: "the prompt routes a notification to the throw signal and says why its name needs confirming");
		prompt.Should().Contain("hand over to a parallel branch of the same run -> `messageThrow` and `messageWait`",
			because: "the prompt routes a hand-over between parallel branches to the message pair");
		prompt.Should().Contain("(`timerStart`, `signalStart`), not a wait",
			because: "a scheduled or record-triggered process is a start, not a wait");
		prompt.Should().Contain("Read `get-guidance name=process-intermediate-events` before",
			because: "the guide owns the five blocks");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract names the messageStart type, its block and the floor that brings it; the prompt says what a message start is not - no e-mail, chat, webhook or other process starts a process through it - keeps another start beside it, joins both branches before the end, and sends 'start when a message arrives' to the elements that do that.")]
	public void CreateBusinessProcessTool_ShouldOfferTheMessageStartAndSayWhatItIsNot() {
		// Arrange
		string toolDescription = typeof(CreateBusinessProcessTool)
			.GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox").ReplaceLineEndings(" ")
			.Replace("\t", string.Empty);

		// Assert
		toolDescription.Should().Contain("type:startEvent|signalStart|timerStart|messageStart|endEvent|",
			because: "the element type list is where an agent learns which type tokens a build accepts");
		toolDescription.Should().Contain("messageThrow?, messageStart? (each on its own type only",
			because: "the block clause names the block beside the other name-only event blocks");
		toolDescription.Should().Contain("(for messageStart,",
			because: "the floor clause names the type an older package refuses");
		prompt.Should().Contain("It does NOT start a process: an e-mail, a chat message, a webhook or another process",
			because: "the element's name reads as a trigger, and an agent that trusts it builds a process that never starts");
		prompt.Should().Contain("Keep a `startEvent`, `signalStart` or `timerStart`",
			because: "nothing can run a process that has message starts only");
		prompt.Should().Contain("lead both branches into one `parallelGateway` before the end",
			because: "an end on either branch stops the whole run and loses the other one");
		prompt.Should().Contain("Put at least one step between the message start and any parallel gateway, that join included",
			because: "a parallel gateway right after a message start never fires, so the join advice alone builds a hang");
		prompt.Should().Contain("the join belongs on the throw's own path, before that path merges with the one that skips",
			because: "a join that a run reaches without the throw waits for ever");
		prompt.Should().Contain("Read `get-guidance name=process-intermediate-events-details` before writing one",
			because: "that guide owns the message start rules");
		prompt.Should().Contain("ask what sends it",
			because: "the request 'start when a message arrives' needs a signal start or a sub-process call");
	}

	[Test]
	[Category("Unit")]
	[Description("The create contract's flows[] clause says, for every element kind, that a branch on an activity RESULT takes flows[].results and no condition. The clause around it says a conditional flow REQUIRES a condition, and only the Approval block said otherwise, so without this sentence an agent branching on a Perform task, Pre-configured page or Open edit page result writes a formula the build refuses. The Process file element's description trimmed the sentence once to pay for its own text; this pin keeps the next trim from doing so unseen.")]
	public void CreateBusinessProcessTool_ShouldSayAnActivityResultBranchTakesResults_ForEveryResultSource() {
		// Arrange
		MethodInfo method = typeof(CreateBusinessProcessTool).GetMethod(nameof(CreateBusinessProcessTool.CreateBusinessProcess))!;

		// Act
		string toolDescription = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Assert
		toolDescription.Should().Contain(
			"An activity-RESULT branch (approval, performTask, preconfiguredPage, openEditPage resultsByColumn, callCreatioAi) takes flows[].results, no condition.",
			because: "the element-agnostic rule must name every result-enumerating element, not only the Approval whose block repeats it");
	}


	[Test]
	[Category("Unit")]
	[Description("confirm-signal-throw binds from its declared kebab-case name and reaches the command options; omitted, the options carry no consent. The refusal the server sends names exactly this spelling.")]
	public void CreateBusinessProcess_Should_Forward_The_Signal_Throw_Consent_From_Its_Declared_Name() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateBusinessProcessCommand>(Arg.Any<CreateBusinessProcessOptions>())
			.Returns(new FakeCreateBusinessProcessCommand());
		CreateBusinessProcessTool tool = new(new FakeCreateBusinessProcessCommand(), ConsoleLogger.Instance, commandResolver);
		CreateBusinessProcessArgs confirmed = System.Text.Json.JsonSerializer.Deserialize<CreateBusinessProcessArgs>(
			"{\"environment-name\":\"docker_fix2\",\"descriptor\":" + SampleDescriptor + ",\"confirm-signal-throw\":true}")!;
		CreateBusinessProcessArgs plain = System.Text.Json.JsonSerializer.Deserialize<CreateBusinessProcessArgs>(
			"{\"environment-name\":\"docker_fix2\",\"descriptor\":" + SampleDescriptor + "}")!;

		// Act
		tool.CreateBusinessProcess(confirmed);
		tool.CreateBusinessProcess(plain);

		// Assert
		commandResolver.Received(1).Resolve<CreateBusinessProcessCommand>(
			Arg.Is<CreateBusinessProcessOptions>(options => options.ConfirmSignalThrow));
		commandResolver.Received(1).Resolve<CreateBusinessProcessCommand>(
			Arg.Is<CreateBusinessProcessOptions>(options => !options.ConfirmSignalThrow));
		CreateBusinessProcessTool.ValidArgsHint.Should().Contain("confirm-signal-throw",
			because: "the unknown-argument hint is where an agent recovering a re-send learns the spelling that binds");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	[Description("The create prompt says a start on a custom signal is not buildable and names what to offer instead, so an agent asked for a signal start with a name does not guess a key of the signal block.")]
	public void CreateBusinessProcessPrompt_ShouldSayACustomSignalStartIsNotBuildable() {
		// Act
		string prompt = CreateBusinessProcessPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		prompt.Should().Contain("A start on a custom signal",
				because: "the request reaches the not-buildable refusal, and the prompt should say so first")
			.And.Contain("is not buildable here", because: "the agent tells the user instead of retrying keys")
			.And.Contain("a plain start followed by a `signalWait` with that name",
				because: "the prompt names the buildable shape to offer");
	}
}
