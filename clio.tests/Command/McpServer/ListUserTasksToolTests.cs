using System.Reflection;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class ListUserTasksToolTests {

	[Test]
	[Description("Resolves the list-user-tasks MCP tool for the requested environment and forwards the environment key into command options.")]
	[Category("Unit")]
	public void ListUserTasks_Should_Resolve_Command_For_Requested_Environment() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeListUserTasksCommand defaultCommand = new();
		FakeListUserTasksCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ListUserTasksCommand>(Arg.Any<ListUserTasksOptions>()).Returns(resolvedCommand);
		ListUserTasksTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ListUserTasks(new ListUserTasksArgs("docker_fix2"));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "the list-user-tasks tool should forward a valid command payload for the requested environment");
		commandResolver.Received(1).Resolve<ListUserTasksCommand>(Arg.Is<ListUserTasksOptions>(options =>
			options.Environment == "docker_fix2"));
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool path should use the resolved command instance, not the startup one");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the forwarded list-user-tasks options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("docker_fix2",
			because: "the requested environment key must be preserved");
		ConsoleLogger.Instance.ClearMessages();
	}

	[TestCase("""{ "environment-name": "dev", "search": "create invoice" }""", "create invoice", true)]
	[TestCase("""{ "environment-name": "dev" }""", null, false)]
	[TestCase("""{ "environment-name": "dev", "search": " " }""", " ", false)]
	[Description("search binds from its wire key and reaches the command; only a call that really searches raises the package floor.")]
	[Category("Unit")]
	public void ListUserTasks_ShouldForwardTheSearch_WhenItIsGiven(string json, string expected, bool searches) {
		// Arrange
		FakeListUserTasksCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ListUserTasksCommand>(Arg.Any<ListUserTasksOptions>()).Returns(resolvedCommand);
		ListUserTasksTool tool = new(new FakeListUserTasksCommand(), ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ListUserTasks(
			System.Text.Json.JsonSerializer.Deserialize<ListUserTasksArgs>(json)!);

		// Assert
		result.ExitCode.Should().Be(0, because: "search is a declared, optional argument");
		resolvedCommand.CapturedOptions!.Search.Should().Be(expected, because: "the words must reach the request");
		resolvedCommand.CapturedOptions.IsSearch.Should().Be(searches,
			because: "a call for the palette must keep working on an older package");
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("The description and the prompt say that a custom task is normally not on the palette and how to find it: an agent that takes the palette for the whole list builds a second copy of an existing task.")]
	[Category("Unit")]
	public void ListUserTasks_ShouldSendTheCallerToTheSearch_ForACustomTask() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName("sandbox");

		// Assert
		description.Should().Contain("A CUSTOM task is normally NOT on the palette",
			because: "the palette holds only registered tasks");
		description.Should().Contain("CrtProcessBuilder " + UserTaskLookupRequirement.MinimumProcessBuilderVersion,
			because: "the search has a floor of its own");
		prompt.Should().Contain("`search` set to words of its name or caption", because: "the prompt has to match its tool");
		foreach (string text in new[] { description, prompt }) {
			text.Should().NotContain("including custom", because: "the palette does not list them");
			text.Should().MatchRegex(@"language of the\s+connection and in the default one",
				because: "a search in a third language finds nothing, and that must not read as a task that does not exist");
			text.Should().Contain("get-user-task-signature", because: "the parameters are the next thing to read");
		}
	}

	[Test]
	[Description("Returns a failed result without resolving any command when the environment name is empty.")]
	[Category("Unit")]
	public void ListUserTasks_Should_Fail_When_Environment_Is_Empty() {
		// Arrange
		ConsoleLogger.Instance.ClearMessages();
		FakeListUserTasksCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ListUserTasksTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.ListUserTasks(new ListUserTasksArgs("   "));

		// Assert
		result.ExitCode.Should().Be(-1,
			because: "an empty environment name is a validation error that must not reach command resolution");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<ListUserTasksCommand>(default!);
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Description("list-user-tasks tells the caller to pass a task name on a generic userTask, so its description must carve out PreconfiguredPageUserTask - that route is refused, and a package that does not refuse it builds a page-less element.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldRoutePreconfiguredPageToItsDedicatedType() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act & Assert
		description.Should().Contain("PreconfiguredPageUserTask (Pre-configured page) is built ONLY as type preconfiguredPage",
			because: "the description names the generic userTask route as the default, so the one task it is refused for must be named");
		description.Should().Contain("the generic route cannot carry that block and is REFUSED",
			because: "the caller must learn that the generic route fails, not that it is merely second best - "
				+ "and a bare word would stay green if another clause said REFUSED while this one was removed");
		description.Should().Contain("for EmailTemplateUserTask and ApprovalUserTask only, fall back to a generic userTask named after the schema",
			because: "the older-package fallback is named positively, for the two tasks whose block a generic userTask carries");
		description.Should().Contain("a generic PreconfiguredPageUserTask or OpenEditPageUserTask has no page and fails at run time",
			because: "the fallback must not send the caller to a route that builds a page-less element");
	}

	[Test]
	[Description("list-user-tasks routes OpenEditPageUserTask to type openEditPage. Its block is refused on a generic userTask, so that route can only build an element with no page, which fails at run time (measured: ItemNotFoundException in OpenEditPageUserTask) - and the element catalog already lists Open edit page among the dedicated types.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldRouteOpenEditPageToItsDedicatedType() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act & Assert
		description.Should().Contain("OpenEditPageUserTask (Open edit page) is built as type openEditPage",
			because: "the description sends every other task name down the generic userTask route, which cannot carry this task's block");
		description.Should().Contain("generic route builds a page-less element that fails at run time",
			because: "the caller has to learn why the generic route is wrong for this task, not only that another type exists");
	}

	[Test]
	[Description("The list-user-tasks prompt tells the caller to use a returned name on a generic userTask, so it must carve out the two page tasks whose block a generic userTask cannot carry - the prompt has to match its tool's contract.")]
	[Category("Unit")]
	public void ListUserTasksPrompt_ShouldCarveOutThePageTasks() {
		// Arrange
		const string environmentName = "sandbox";

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName(environmentName);

		// Assert
		prompt.Should().Contain("except `PreconfiguredPageUserTask` and `OpenEditPageUserTask`",
			because: "the prompt otherwise sends both page tasks down a generic route that builds a page-less element");
	}

	[Test]
	[Description("list-user-tasks tells the caller that AutoGeneratedPageUserTask and UserQuestionUserTask are refused: CrtProcessBuilder has no block that configures either, so the server refuses them at create (ENG-102537) - measured on a stand, an unconfigured Auto-generated page opens empty and an unconfigured User dialog cannot be saved, so the process waits forever.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldNameTheRefusedPageTasks() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act & Assert
		description.Should().Contain("AutoGeneratedPageUserTask (Auto-generated page) and UserQuestionUserTask (User "
				+ "dialog) are REFUSED on every route",
			because: "the description sends task names down the generic route by default, so the two the server refuses must be named");
		description.Should().Contain("use type openEditPage, preconfiguredPage or performTask instead",
			because: "a refusal without the alternative leaves the caller guessing which element does the job");
	}

	[Test]
	[Description("The list-user-tasks prompt carves out the two refused page tasks the same way its tool description does - the prompt has to match its tool's contract.")]
	[Category("Unit")]
	public void ListUserTasksPrompt_ShouldCarveOutTheRefusedTasks() {
		// Arrange
		const string environmentName = "sandbox";

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName(environmentName);

		// Assert
		prompt.Should().Contain("except `AutoGeneratedPageUserTask` and `UserQuestionUserTask`, which are refused",
			because: "the prompt otherwise sends a caller to build a task the server refuses");
	}

	[Test]
	[Description("list-user-tasks routes the three Process file tasks - ObjectFileProcessingUserTask, ReportFileProcessingUserTask and ProcessFileProcessingUserTask - to type fileProcessing and says their generic route is refused: that route carries no file source, printable, record or target, so the element would save green and fail at run time. They stand apart from the EmailTemplateUserTask / ApprovalUserTask fallback, which an older package builds with the block.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldRouteEveryFileProcessingTaskToItsDedicatedType() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		int dedicated = description.IndexOf("ObjectFileProcessingUserTask, ReportFileProcessingUserTask and ProcessFileProcessingUserTask (Process ", System.StringComparison.Ordinal);
		int fallback = description.IndexOf("for EmailTemplateUserTask and ApprovalUserTask only", System.StringComparison.Ordinal);

		// Assert
		description.Should().Contain("ObjectFileProcessingUserTask, ReportFileProcessingUserTask and ProcessFileProcessingUserTask (Process "
				+ "file: Object attachments, Generated report, Process parameter) are built ONLY as type fileProcessing "
				+ "with its fileProcessing block - the generic route carries no file source and is REFUSED",
			because: "the description sends task names down the generic route by default, and the server refuses that route for all three tasks");
		dedicated.Should().BeGreaterThanOrEqualTo(0,
			because: "the three tasks must be named among the exceptions");
		fallback.Should().BeGreaterThan(dedicated,
			because: "the older-package fallback to a generic userTask covers only the Send email and Approval tasks, and no Process file task may read as one of them");
	}

	[Test]
	[Description("The list-user-tasks prompt carves out the three Process file tasks and points to the fileProcessing element and its three groups, the same way its tool description does - the prompt has to match its tool's contract.")]
	[Category("Unit")]
	public void ListUserTasksPrompt_ShouldRouteEveryFileProcessingTaskToFileProcessing() {
		// Arrange
		const string environmentName = "sandbox";

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName(environmentName);

		// Assert
		prompt.Should().Contain("the three Process file tasks - `ObjectFileProcessingUserTask` (Object attachments),",
			because: "the prompt otherwise sends a caller down the generic userTask route the server refuses for the Object task");
		prompt.Should().Contain("`ReportFileProcessingUserTask` (Generated report) and `ProcessFileProcessingUserTask` (Process parameter) -",
			because: "the Generated report and Process parameter tasks are refused on the generic route too");
		prompt.Should().Contain("each built as a `fileProcessing` element with its `fileProcessing` block (the group `attachments`, `report`",
			because: "the prompt names the dedicated type and the groups that select the variant");
	}

	[Test]
	[Description("list-user-tasks names WebServiceUserTask as refused on the generic userTask route and routes it to type webService with its webService block (Q1), in the tool description and its prompt alike, outside the EmailTemplateUserTask / ApprovalUserTask older-package fallback: the generic route carries no service or method, so the server refuses it.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldRefuseTheWebServiceTaskOnTheGenericRoute() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName("sandbox");
		int refused = description.IndexOf("WebServiceUserTask (Call web service) is REFUSED", System.StringComparison.Ordinal);
		int fallback = description.IndexOf("for EmailTemplateUserTask and ApprovalUserTask only", System.StringComparison.Ordinal);

		// Assert
		description.Should().Contain("WebServiceUserTask (Call web service) is REFUSED on the generic route - build it as type webService with its "
				+ "webService block (a registered service and its method)",
			because: "the description sends task names down the generic route by default, and the server refuses it for this task");
		fallback.Should().BeGreaterThan(refused,
			because: "the older-package fallback to a generic userTask covers only the Send email and Approval tasks");
		prompt.Should().Contain("and except `WebServiceUserTask` (Call web service), which is refused on a `userTask` - build a",
			because: "the prompt has to match its tool's contract");
	}

	[Test]
	[Description("list-user-tasks names SendChatMessageUserTask as refused on the generic userTask route and routes it to type sendChatMessage with its chatMessage block (Q1), in the tool description and its prompt alike, outside the EmailTemplateUserTask / ApprovalUserTask older-package fallback: the generic route builds an element that runs in template mode with no template.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldRefuseTheSendChatMessageTaskOnTheGenericRoute() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName("sandbox");
		int refused = description.IndexOf("SendChatMessageUserTask (Send chat message) is REFUSED", System.StringComparison.Ordinal);
		int fallback = description.IndexOf("for EmailTemplateUserTask and ApprovalUserTask only", System.StringComparison.Ordinal);

		// Assert
		description.Should().Contain("SendChatMessageUserTask (Send chat message) is REFUSED on the generic route - build it as type "
				+ "sendChatMessage with its chatMessage block",
			because: "the description sends task names down the generic route by default, and the server refuses it for this task");
		fallback.Should().BeGreaterThan(refused,
			because: "the older-package fallback to a generic userTask covers only the Send email and Approval tasks");
		prompt.Should().Contain("`SendChatMessageUserTask` (Send chat message), which is refused on a `userTask` - build a `sendChatMessage`",
			because: "the prompt has to match its tool's contract");
	}

	[Test]
	[Description("list-user-tasks names ExecuteIntentUserTask as refused on the generic userTask route and routes it to type callCreatioAi with its creatioAi block, in the tool description and its prompt alike, outside the EmailTemplateUserTask / ApprovalUserTask older-package fallback: the generic route builds an element that calls no Sub-agent.")]
	[Category("Unit")]
	public void ListUserTasks_Description_ShouldRefuseTheExecuteIntentTaskOnTheGenericRoute() {
		// Arrange
		string description = typeof(ListUserTasksTool).GetMethod(nameof(ListUserTasksTool.ListUserTasks))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Act
		string prompt = Clio.Command.McpServer.Prompts.ListUserTasksPrompt.PromptByEnvironmentName("sandbox");
		int refused = description.IndexOf("ExecuteIntentUserTask (Call Creatio.ai) is REFUSED", System.StringComparison.Ordinal);
		int fallback = description.IndexOf("for EmailTemplateUserTask and ApprovalUserTask only", System.StringComparison.Ordinal);

		// Assert
		description.Should().Contain("(Call Creatio.ai) is REFUSED on the generic route - build it as type callCreatioAi with its "
				+ "creatioAi block",
			because: "the description sends task names down the generic route by default, and the server refuses it for this task");
		refused.Should().BeGreaterThan(-1, because: "the refusal names the task by its schema name and caption");
		fallback.Should().BeGreaterThan(refused,
			because: "the older-package fallback to a generic userTask covers only the Send email and Approval tasks");
		prompt.Should().Contain("refused on a `userTask` - build a `callCreatioAi` element with its `creatioAi` block instead.",
			because: "the prompt has to match its tool's contract");
	}

	private sealed class FakeListUserTasksCommand : ListUserTasksCommand {
		public ListUserTasksOptions? CapturedOptions { get; private set; }

		public FakeListUserTasksCommand()
			: base(Substitute.For<IListUserTasksService>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(ListUserTasksOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}
}
