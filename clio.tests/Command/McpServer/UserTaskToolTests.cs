using Microsoft.AspNetCore.Http;
using System.IO.Abstractions.TestingHelpers;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class UserTaskToolTests {

	private const string CreateTool = CreateUserTaskTool.CreateUserTaskToolName;
	private const string ModifyTool = ModifyUserTaskParametersTool.ModifyUserTaskParametersToolName;
	private static readonly string WorkspacePath = Path.Combine(Path.GetTempPath(), "clio-workspace");
	private static readonly string BodyFile = Path.GetFullPath("user-task-code.cs");

	private FakeCreateUserTaskCommand _createCommand;
	private FakeModifyUserTaskParametersCommand _modifyCommand;
	private IToolCommandResolver _commandResolver;
	private MockFileSystem _files;

	[SetUp]
	public void Setup() {
		ConsoleLogger.Instance.ClearMessages();
		_createCommand = new FakeCreateUserTaskCommand();
		_modifyCommand = new FakeModifyUserTaskParametersCommand();
		_files = new MockFileSystem(new Dictionary<string, MockFileData> { [BodyFile] = new("class Code { }") });
		_commandResolver = Substitute.For<IToolCommandResolver>();
		_commandResolver.Resolve<CreateUserTaskCommand>(Arg.Any<CreateUserTaskOptions>()).Returns(_createCommand);
		_commandResolver.Resolve<ModifyUserTaskParametersCommand>(Arg.Any<ModifyUserTaskParametersOptions>())
			.Returns(_modifyCommand);
	}

	[TearDown]
	public void TearDown() {
		_commandResolver.ClearReceivedCalls();
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("Resolves the create user task command for the requested environment, leaves the build out, and maps the code and the structured parameters into command options.")]
	[Category("Unit")]
	public void CreateUserTask_Should_Resolve_Command_For_Requested_Environment() {
		// Arrange
		string json = $$"""
			{
				"code": "UsrSendInvoice", "package-name": "MyPackage", "title": "Send invoice",
				"environment-name": "docker_fix2", "workspace-path": {{JsonSerializer.Serialize(WorkspacePath)}},
				"description": "Creates and sends invoice", "culture": "uk-UA",
				"body": "class Overridden { }", "body-file": {{JsonSerializer.Serialize(BodyFile)}},
				"parameters": [
					{ "code": "ErrorMessage", "title": "Error message", "type": "Unlimited text", "direction": "Out",
						"required": false, "resulting": true, "serializable": true, "copy-value": true, "lazy-load": false,
						"contains-performer-id": true },
					{ "code": "AccountRef", "title": "Account reference", "type": "Lookup", "lookup": "Account" },
					{ "code": "MyList", "title": "My list", "type": "Serializable list of composite values", "items": [
						{ "code": "Inner", "title": "Inner", "type": "Serializable list of composite values", "items": [
							{ "code": "Flag", "title": "Flag", "type": "Boolean" }
						] }
					] }
				]
			}
			""";

		// Act
		CommandExecutionResult result = Call(CreateTool, json);

		// Assert
		result.ExitCode.Should().Be(0, because: "the tool should forward a valid command payload");
		_commandResolver.Received(1).Resolve<CreateUserTaskCommand>(
			Arg.Is<CreateUserTaskOptions>(options => options.Environment == "docker_fix2"));
		CreateUserTaskOptions options = _createCommand.CapturedOptions;
		options.Should().BeEquivalentTo(new {
				Code = "UsrSendInvoice",
				Package = "MyPackage",
				Title = "Send invoice",
				WorkspacePath,
				Description = "Creates and sends invoice",
				Culture = "uk-UA",
				Body = "class Code { }",
				BodyFile = (string)null
			}, because: "every argument has to reach the command, the code as the text that was checked");
		options.SkipBuild.Should().BeTrue(because: "a build outlives an MCP call, compile-creatio owns it");
		Settings(options.ParameterDefinitions).Should().Equal([
			"code=ErrorMessage|title=Error message|type=Unlimited text|direction=Out|required=False|resulting=True"
				+ "|serializable=True|copyValue=True|lazyLoad=False|containsPerformerId=True",
			"code=AccountRef|title=Account reference|type=Lookup|lookup=Account",
			"code=MyList|title=My list|type=Serializable list of composite values"
		], because: "the settings the caller gave, and only those, describe the parameters");
		Settings(options.ParameterItemDefinitions).Should().Equal([
			"parent=MyList|code=Inner|title=Inner|type=Serializable list of composite values",
			"parent=Inner|code=Flag|title=Flag|type=Boolean"
		], because: "an item comes before its own children, so its parent exists when a child is attached");
	}

	[TestCase("http", McpBodyFile.HttpMessage)]
	[TestCase("relative", McpBodyFile.NonLocalMessage)]
	[TestCase("network", McpBodyFile.NonLocalMessage)]
	[TestCase("network, mixed separators", McpBodyFile.NonLocalMessage)]
	[TestCase("raw device path", McpBodyFile.NonLocalMessage)]
	[TestCase("missing", McpBodyFile.MissingMessage)]
	[TestCase("empty, as a Unix pipe or device looks", McpBodyFile.EmptyMessage)]
	[TestCase("folder", McpBodyFile.UnreadableMessage)]
	[TestCase("too large", "body-file exceeds the 4194304-byte limit.")]
	[Description("Refuses a code file that the caller may not name or that is not a plain local file, before the command is resolved.")]
	[Category("Unit")]
	public void CreateUserTask_Should_Refuse_BodyFile_It_Must_Not_Read(string situation, string expected) {
		// Arrange
		string path = situation switch {
			"relative" => "user-task-code.cs",
			"network" => "//server/share/user-task-code.cs",
			"network, mixed separators" => @"\/server\share\user-task-code.cs",
			"raw device path" => @"\??\UNC\server\share\user-task-code.cs",
			"missing" => BodyFile + ".missing",
			"folder" => Path.GetDirectoryName(BodyFile),
			_ => BodyFile
		};
		if (situation == "too large") {
			_files.AddFile(BodyFile, new MockFileData(new byte[McpBodyFile.MaxBytes + 1]));
		} else if (situation.StartsWith("empty", StringComparison.Ordinal)) {
			_files.AddFile(BodyFile, new MockFileData(string.Empty));
		}
		IHttpContextAccessor http = situation == "http"
			? new HttpContextAccessor { HttpContext = new DefaultHttpContext() }
			: null;

		// Act
		CommandExecutionResult result = Call(CreateTool, $$"""
			{ "code": "UsrTask", "package-name": "MyPackage", "title": "Task", "environment-name": "dev",
				"body-file": {{JsonSerializer.Serialize(path)}} }
			""", http);

		// Assert
		result.ExitCode.Should().NotBe(0, because: "the file is on the machine that runs clio, not always on the caller's");
		Text(result).Should().Contain(expected, because: "the caller has to know what to change");
		_commandResolver.ReceivedCalls().Should().BeEmpty(because: "a refused call must not reach the environment");
	}

	[Test]
	[Description("Resolves the modify user task parameters command for the requested environment, leaves the build out, and maps add, remove and direction inputs into command options.")]
	[Category("Unit")]
	public void ModifyUserTaskParameters_Should_Resolve_Command_For_Requested_Environment() {
		// Arrange
		string json = $$"""
			{
				"user-task-name": "UsrSendInvoice", "environment-name": "docker_fix2",
				"workspace-path": {{JsonSerializer.Serialize(WorkspacePath)}},
				"add-parameters": [
					{ "code": "IsError", "title": "Is error", "type": "Boolean", "direction": "1" },
					{ "code": "MyList", "title": "My list", "type": "Serializable list of composite values", "items": [
						{ "code": "Bool1", "title": "Bool1", "type": "Boolean" }
					] }
				],
				"add-parameter-items": [
					{ "parent-parameter-name": "ExistingList", "code": "Child", "title": "Child", "type": "Lookup",
						"lookup": "Account", "required": true, "direction": "In", "resulting": false, "serializable": true,
						"copy-value": false, "lazy-load": true, "contains-performer-id": false, "items": [
							{ "code": "Grandchild", "title": "Grandchild", "type": "Boolean" }
						] }
				],
				"remove-parameter-names": ["ObsoleteFlag"],
				"set-parameter-directions": [{ "parameter-name": "ExistingText", "direction": "Out" }]
			}
			""";

		// Act
		CommandExecutionResult result = Call(ModifyTool, json);

		// Assert
		result.ExitCode.Should().Be(0, because: "the tool should forward a valid modification request");
		_commandResolver.Received(1).Resolve<ModifyUserTaskParametersCommand>(
			Arg.Is<ModifyUserTaskParametersOptions>(options => options.Environment == "docker_fix2"));
		ModifyUserTaskParametersOptions options = _modifyCommand.CapturedOptions;
		options.UserTaskName.Should().Be("UsrSendInvoice", because: "the task name has to reach the command");
		options.WorkspacePath.Should().Be(WorkspacePath, because: "the workspace has to reach the command");
		options.Culture.Should().Be("en-US", because: "that is the documented default");
		options.SkipBuild.Should().BeTrue(because: "a build outlives an MCP call, compile-creatio owns it");
		options.RemoveParameters.Should().Equal(["ObsoleteFlag"], because: "the removal was requested");
		options.SetDirections.Should().Equal(["ExistingText=Out"], because: "the direction change was requested");
		Settings(options.ParameterDefinitions).Should().Equal([
			"code=IsError|title=Is error|type=Boolean|direction=1",
			"code=MyList|title=My list|type=Serializable list of composite values"
		], because: "the settings the caller gave, and only those, describe the parameters");
		Settings(options.ParameterItemDefinitions).Should().Equal([
			"parent=MyList|code=Bool1|title=Bool1|type=Boolean",
			"parent=ExistingList|code=Child|title=Child|type=Lookup|lookup=Account|direction=In|required=True"
				+ "|resulting=False|serializable=True|copyValue=False|lazyLoad=True|containsPerformerId=False",
			"parent=Child|code=Grandchild|title=Grandchild|type=Boolean"
		], because: "items of new and of existing lists reach the command with their parents");
	}

	[TestCase(CreateTool, """{"parameters":[{"code":"Limit","title":"@","type":"Text","items":[{"code":"Item","title":"@","type":"Text"}]}]}""")]
	[TestCase(ModifyTool, """{"add-parameters":[{"code":"Limit","title":"@","type":"Text"}],"add-parameter-items":[{"parent-parameter-name":"List","code":"Item","title":"@","type":"Text"}]}""")]
	[Description("A title that contains the separators of the command line text form reaches the command unchanged.")]
	[Category("Unit")]
	public void Tool_ShouldKeepSeparatorsInATitle(string toolName, string json) {
		// Arrange
		const string title = "Limit; days=30: max|min";

		// Act
		CommandExecutionResult result = Call(toolName, json.Replace("@", title, StringComparison.Ordinal));

		// Assert
		result.ExitCode.Should().Be(0, because: "a title may contain any character");
		IReadOnlyList<UserTaskParameterDefinition> definitions = toolName == CreateTool
			? [.. _createCommand.CapturedOptions.ParameterDefinitions, .. _createCommand.CapturedOptions.ParameterItemDefinitions]
			: [.. _modifyCommand.CapturedOptions.ParameterDefinitions, .. _modifyCommand.CapturedOptions.ParameterItemDefinitions];
		definitions.Select(definition => definition.Values["title"]).Should().Equal([title, title],
			because: "typed arguments are not turned into text and parsed again");
		definitions.Should().OnlyContain(definition => !definition.Values.ContainsKey(" days"),
			because: "no part of a title may become a setting");
	}

	[TestCase(CreateTool, """{"boddy":"x"}""", "boddy", "body-file")]
	[TestCase(CreateTool, """{"parameters":[{"code":"A","directon":"In"}]}""", "directon", "direction")]
	[TestCase(CreateTool, """{"parameters":[{"code":"A"},{"code":"B","items":[{"code":"C","items":[{"code":"D","lookupp":"Account"}]}]}]}""", "lookupp", "lookup")]
	[TestCase(ModifyTool, """{"remove-parameters":["A"]}""", "remove-parameters", "remove-parameter-names")]
	[TestCase(ModifyTool, """{"add-parameters":[{"code":"A","directon":"In"}]}""", "directon", "direction")]
	[TestCase(ModifyTool, """{"add-parameter-items":[{"code":"A","parent":"List"}]}""", "parent", "parent-parameter-name")]
	[TestCase(ModifyTool, """{"add-parameter-items":[{"code":"A","items":[{"code":"B","directon":"In"}]}]}""", "directon", "direction")]
	[TestCase(ModifyTool, """{"set-parameter-directions":[{"parameter-name":"A","value":"In"}]}""", "value", "direction")]
	[Description("Refuses an argument the tool does not know, at the top level and in every nested object, and names it with the valid ones.")]
	[Category("Unit")]
	public void Tool_ShouldRefuseAnUnknownArgument(string toolName, string json, string unknown, string expectedValidName) {
		// Arrange

		// Act
		CommandExecutionResult result = Call(toolName, json);

		// Assert
		result.ExitCode.Should().NotBe(0,
			because: "the binder drops such a key without an error, and the call would then report success");
		string message = Text(result);
		message.Should().Contain($"Unknown args: '{unknown}'", because: "the caller has to see what was not understood");
		message[message.IndexOf("Valid: ", StringComparison.Ordinal)..].Should().Contain(expectedValidName,
			because: "the valid names belong to the object that carries the unknown one");
		_commandResolver.ReceivedCalls().Should().BeEmpty(because: "nothing runs after a refusal");
	}

	[TestCase(CreateTool, """{"parameters":[null]}""")]
	[TestCase(CreateTool, """{"parameters":[{"code":"A","items":[null]}]}""")]
	[TestCase(ModifyTool, """{"add-parameters":[null]}""")]
	[TestCase(ModifyTool, """{"add-parameter-items":[null]}""")]
	[TestCase(ModifyTool, """{"add-parameter-items":[{"code":"A","items":[null]}]}""")]
	[TestCase(ModifyTool, """{"set-parameter-directions":[null]}""")]
	[TestCase(CreateTool, "null")]
	[TestCase(ModifyTool, "null")]
	[Description("Refuses a null where an object is expected instead of failing with a null reference.")]
	[Category("Unit")]
	public void Tool_ShouldRefuseANullObject(string toolName, string json) {
		// Arrange

		// Act
		CommandExecutionResult result = Call(toolName, json);

		// Assert
		result.ExitCode.Should().NotBe(0, because: "a null object says nothing the tool could do");
		Text(result).Should().ContainAny(["must not contain null", "args is required"],
			because: "the caller has to know which part of the call is wrong");
		_commandResolver.ReceivedCalls().Should().BeEmpty(because: "nothing runs after a refusal");
	}

	[TestCase(CreateTool, "parameters", typeof(UserTaskParameterArgs))]
	[TestCase(ModifyTool, "add-parameters", typeof(UserTaskParameterArgs))]
	[TestCase(ModifyTool, "add-parameter-items", typeof(UserTaskParameterItemArgs))]
	[TestCase(ModifyTool, "set-parameter-directions", typeof(UserTaskParameterDirectionArgs))]
	[Description("The full contract names the required keys of the objects in a list argument, and only keys that exist.")]
	[Category("Unit")]
	public void Contract_ShouldNameTheKeysOfNestedObjects(string toolName, string argument, Type nestedType) {
		// Arrange
		ToolContractGetTool tool = BuildContractTool();
		(string Name, bool Required)[] keys = [.. nestedType.GetConstructors()
			.OrderByDescending(constructor => constructor.GetParameters().Length).First().GetParameters()
			.Select(parameter => nestedType.GetProperty(parameter.Name!)!)
			.Select(property => (property.GetCustomAttribute<JsonPropertyNameAttribute>()!.Name,
				property.GetCustomAttribute<RequiredAttribute>() is not null
				|| nestedType.GetConstructors().SelectMany(constructor => constructor.GetParameters())
					.Any(parameter => parameter.Name == property.Name && parameter.GetCustomAttribute<RequiredAttribute>() is not null)))];

		// Act
		string description = tool.GetToolContracts(new ToolContractGetArgs([toolName], ToolContractShortForm.FullDetail))
			.Tools!.Single().InputSchema.Properties.Single(property => property.Name == argument).Description;

		// Assert
		string shape = description[description.IndexOf('{')..(description.IndexOf('}') + 1)];
		string[] named = [.. Regex.Replace(shape, @"\([^)]*\)", string.Empty).Trim('{', '}').Split(',').Select(key => key.Trim())];
		named.Should().Contain(keys.Where(key => key.Required).Select(key => key.Name),
			because: "the contract shows the list as a plain array, so a caller sees its keys only in the description");
		named.Should().BeSubsetOf(keys.Select(key => key.Name), because: "an unknown key is refused");
	}

	[TestCase(ToolContractShortForm.FullDetail)]
	[TestCase(ToolContractShortForm.ShortDetail)]
	[Description("Both forms of the create-user-task contract publish the code argument with the duty to ask the user and the shape of the code, and do not require a workspace.")]
	[Category("Unit")]
	public void CreateUserTaskContract_ShouldPublishTheCodeArgument(string detail) {
		// Arrange
		ToolContractGetTool tool = BuildContractTool();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([CreateTool], detail)).Tools!.Single();

		// Assert
		string body = contract.InputSchema.Properties.Should().ContainSingle(property => property.Name == "body",
			because: "the code of the task is an argument of the tool").Which.Description;
		body.Should().Contain("ask the user before adding it", because: "it is server code, the user has to agree to it");
		body.Should().Contain("overrides InternalExecute", because: "a body of another shape is refused")
			.And.Contain("a guessed one breaks the build", because: "an agent guessed an override that does not exist");
		contract.InputSchema.Properties.Should().Contain(property => property.Name == "body-file",
			because: "a large body is sent as a file");
		contract.InputSchema.Required.Should().BeEquivalentTo(["code", "package-name", "title", "environment-name"],
			because: "a task without code and without a workspace is a valid request");
	}

	[TestCase(CreateTool)]
	[TestCase(ModifyTool)]
	[Description("The published description says that the tool does not compile and names the compile tool, and the published facts agree with it.")]
	[Category("Unit")]
	public void ToolContract_ShouldSayThatNothingIsCompiled(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildContractTool();

		// Act
		string description = tool.GetToolContracts(new ToolContractGetArgs([toolName], ToolContractShortForm.FullDetail))
			.Tools!.Single().Description;
		bool found = McpToolFactsReader.TryGet(toolName, out McpToolFacts facts);

		// Assert
		description.Should().Contain("The tool does not compile", because: "the task cannot run right after the call");
		description.Should().Contain("compile-creatio", because: "the agent has to know the next call");
		found.Should().BeTrue(because: "every tool publishes its facts");
		facts.EnvironmentImpact.Should().Be(McpToolEnvironmentImpact.None,
			because: "the tool only saves the task, the environment is rebuilt by the compile tool");
	}

	[Test]
	[Description("The prompt to create a user task sends the agent to the user before the code, and to the compile and the schema tools after it.")]
	[Category("Unit")]
	public void CreateUserTaskPrompt_ShouldDescribeTheWayFromCodeToCompile() {
		// Arrange

		// Act
		string prompt = UserTaskPrompt.CreateUserTask("UsrSendInvoice", "MyPackage", "Send invoice", "dev");

		// Assert
		prompt.Should().ContainAll(
			["`create-user-task`", "`UsrSendInvoice`", "`MyPackage`", "`Send invoice`", "`dev`"],
			because: "the prompt has to name the tool and the requested values");
		prompt.Should().ContainAll(["with the user", "`body`", "`body-file`"],
			because: "the code is agreed with the user and sent in the same call");
		prompt.Should().ContainAll(["does not compile", "`compile-creatio`", "`get-schema`", "`update-schema`"],
			because: "the task needs a compile, and its code is changed with the schema tools");
		prompt.Should().Contain("workspace path: `<not provided>`", because: "a workspace is optional");
		prompt.Should().Contain("get-guidance name=process-custom-user-task",
			because: "the rules for the class are only in that guide");
	}

	[Category("Unit")]
	[TestCase(typeof(CreateUserTaskTool), nameof(CreateUserTaskTool.CreateUserTask))]
	[TestCase(typeof(ModifyUserTaskParametersTool), nameof(ModifyUserTaskParametersTool.ModifyUserTaskParameters))]
	[Description("The descriptions of the user task tools send the agent to the guide about custom user tasks.")]
	public void UserTaskSurface_ShouldNameTheCustomUserTaskGuide(Type owner, string methodName) {
		// Arrange
		MethodInfo method = owner.GetMethod(methodName)!;

		// Act
		string text = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Assert
		text.Should().Contain("get-guidance name=process-custom-user-task",
			because: "the rules for the class and for a task in use are only in that guide");
	}

	[Test]
	[Description("The prompt to change parameters names the tool and the compile it leaves to the caller.")]
	[Category("Unit")]
	public void ModifyUserTaskParametersPrompt_ShouldNameTheCompile() {
		// Arrange

		// Act
		string prompt = UserTaskPrompt.ModifyUserTaskParameters("UsrSendInvoice", "dev", WorkspacePath);

		// Assert
		prompt.Should().ContainAll(["`modify-user-task-parameters`", "`UsrSendInvoice`", "`dev`", $"`{WorkspacePath}`"],
			because: "the prompt has to name the tool and the requested values");
		prompt.Should().ContainAll(["does not compile", "`compile-creatio`"],
			because: "a changed task cannot run before a compile");
	}

	[Test]
	[Category("Unit")]
	[Description("Reads the code file of an HTTP call when the host was started for a caller on the same machine.")]
	public void CreateUserTask_Should_Read_BodyFile_Over_Http_When_The_Host_Shares_Its_Files() {
		// Arrange
		ICredentialPassthroughToolGuard guard = Substitute.For<ICredentialPassthroughToolGuard>();
		guard.IsPassthroughActive.Returns(true);
		guard.AllowsHostFiles.Returns(true);

		// Act
		CommandExecutionResult result = Call(CreateTool, $$"""
			{ "code": "UsrTask", "package-name": "MyPackage", "title": "Task", "environment-name": "dev",
				"body-file": {{JsonSerializer.Serialize(BodyFile)}} }
			""", new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, guard);

		// Assert
		result.ExitCode.Should().Be(0, because: "the caller sits at the machine whose file it names");
		_createCommand.CapturedOptions.Body.Should().Be(_files.File.ReadAllText(BodyFile),
			because: "the command gets the code from the file");
	}

	// The arguments go through JSON, because only the binder puts an unknown key where the tool can see it.
	private CommandExecutionResult Call(string toolName, string json, IHttpContextAccessor http = null,
		ICredentialPassthroughToolGuard guard = null) => toolName == CreateTool
		? new CreateUserTaskTool(new FakeCreateUserTaskCommand(), ConsoleLogger.Instance, _commandResolver, _files, http, guard)
			.CreateUserTask(JsonSerializer.Deserialize<CreateUserTaskArgs>(json)).GetAwaiter().GetResult()
		: new ModifyUserTaskParametersTool(new FakeModifyUserTaskParametersCommand(), ConsoleLogger.Instance, _commandResolver)
			.ModifyUserTaskParameters(JsonSerializer.Deserialize<ModifyUserTaskParametersArgs>(json));

	private static string Text(CommandExecutionResult result) =>
		string.Join("\n", result.Output.Select(message => message.Value?.ToString()));

	private static IEnumerable<string> Settings(IEnumerable<UserTaskParameterDefinition> definitions) =>
		definitions.Select(definition => string.Join("|", definition.Values.Select(value => $"{value.Key}={value.Value}")));

	private static ToolContractGetTool BuildContractTool() {
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);
		return new ToolContractGetTool(new McpToolInvokerRegistry(Substitute.For<IServiceProvider>(),
			typeof(CreateUserTaskTool).Assembly, featureToggle, JsonSerializerOptions.Default));
	}

	private sealed class FakeCreateUserTaskCommand : CreateUserTaskCommand {
		public CreateUserTaskOptions CapturedOptions { get; private set; }

		public FakeCreateUserTaskCommand()
			: base(
				Substitute.For<IApplicationClient>(),
				new EnvironmentSettings(),
				Substitute.For<IServiceUrlBuilder>(),
				Substitute.For<IWorkspacePathBuilder>(),
				Substitute.For<IJsonConverter>(),
				Substitute.For<IFileSystem>(),
				Substitute.For<IUserTaskSchemaWriter>(),
				Substitute.For<IUserTaskMetadataDirectionApplier>(),
				Substitute.For<IUserTaskLookupSchemaResolver>(),
				Substitute.For<ICSharpSchemaSaveLint>(),
				Substitute.For<IPackageBuilder>(),
				_ => Substitute.For<ISysSettingsManager>()) {
		}

		public override int Execute(CreateUserTaskOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private sealed class FakeModifyUserTaskParametersCommand : ModifyUserTaskParametersCommand {
		public ModifyUserTaskParametersOptions CapturedOptions { get; private set; }

		public FakeModifyUserTaskParametersCommand()
			: base(
				Substitute.For<IApplicationClient>(),
				new EnvironmentSettings(),
				Substitute.For<IServiceUrlBuilder>(),
				Substitute.For<IWorkspacePathBuilder>(),
				Substitute.For<IJsonConverter>(),
				Substitute.For<IUserTaskSchemaWriter>(),
				Substitute.For<IUserTaskMetadataDirectionApplier>(),
				Substitute.For<IUserTaskLookupSchemaResolver>(),
				Substitute.For<IPackageBuilder>()) {
		}

		public override int Execute(ModifyUserTaskParametersOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}
}
