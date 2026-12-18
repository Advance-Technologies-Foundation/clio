using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class DataBindingDbToolTests : BaseClioModuleTests {
	private const string PackageName = "TestPkg";
	private static readonly string WorkspaceRoot = Path.Combine(Path.GetTempPath(), $"clio-data-binding-db-tool-{Guid.NewGuid():N}");
	private static readonly Guid PackageUId = Guid.Parse("1d07fd0e-2ca4-4d20-93b4-eb5a795ea03f");
	private static readonly Guid ExistingRowId = Guid.Parse("4f41bcc2-7ed0-45e8-a1fd-474918966d15");

	private IApplicationClient _applicationClient = null!;
	private IApplicationPackageListProvider _packageListProvider = null!;
	private IFileDesignModeStateReader _fileDesignModeStateReader = null!;

	public override void Setup() {
		base.Setup();
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns(false);
	}

	public override void TearDown() {
		base.TearDown();
		_applicationClient.ClearReceivedCalls();
		_packageListProvider.ClearReceivedCalls();
		_fileDesignModeStateReader.ClearReceivedCalls();
	}

	protected override MockFileSystem CreateFs() {
		return new MockFileSystem(new Dictionary<string, MockFileData>(), currentDirectory: WorkspaceRoot);
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(callInfo => BuildApplicationClientResponse(
				callInfo.ArgAt<string>(0), callInfo.ArgAt<string>(1)));
		_packageListProvider = Substitute.For<IApplicationPackageListProvider>();
		_packageListProvider.GetPackages().Returns([
			new PackageInfo(new PackageDescriptor { Name = PackageName, UId = PackageUId },
				string.Empty, Enumerable.Empty<string>())
		]);

		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("http://localhost/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select)
			.Returns("http://localhost/0/DataService/json/SyncReply/SelectQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Delete)
			.Returns("http://localhost/0/DataService/json/SyncReply/DeleteQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Insert)
			.Returns("http://localhost/0/DataService/json/SyncReply/InsertQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveSchemaData)
			.Returns("http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DeletePackageSchemaData)
			.Returns("http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetBoundSchemaData)
			.Returns("http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/GetBoundSchemaData");

		_fileDesignModeStateReader = Substitute.For<IFileDesignModeStateReader>();

		containerBuilder.AddTransient(_ => _applicationClient);
		containerBuilder.AddTransient(_ => _packageListProvider);
		containerBuilder.AddTransient(_ => serviceUrlBuilder);
		containerBuilder.AddTransient(_ => _fileDesignModeStateReader);
	}

	[Test]
	[Description("Advertises stable MCP tool names for the DB-first create/upsert/remove data-binding MCP surface so tests and callers reuse the production constants.")]
	public void DataBindingDbTools_Should_Advertise_Stable_Tool_Names() {
		// Arrange & Act
		string[] toolNames = [
			CreateDataBindingDbTool.CreateDataBindingDbToolName,
			UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName,
			RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName
		];

		// Assert
		toolNames[0].Should().Be("create-data-binding-db",
			because: "the MCP DB tool name should remain stable for prompts, tests, and external callers");
		toolNames[1].Should().Be("upsert-data-binding-row-db",
			because: "the MCP DB tool name should remain stable for prompts, tests, and external callers");
		toolNames[2].Should().Be("remove-data-binding-row-db",
			because: "the MCP DB tool name should remain stable for prompts, tests, and external callers");
	}

	[Test]
	[Description("Marks every DB-first data-binding MCP method as destructive so MCP clients can enforce safety checks before remote DB mutations.")]
	[TestCase(nameof(CreateDataBindingDbTool.CreateDataBindingDb))]
	[TestCase(nameof(UpsertDataBindingRowDbTool.UpsertDataBindingRowDb))]
	[TestCase(nameof(RemoveDataBindingRowDbTool.RemoveDataBindingRowDb))]
	[TestCase(nameof(DeleteDataBindingDbTool.DeleteDataBindingDb))]
	public void DataBindingDbTools_Should_Be_Marked_As_Destructive(string methodName) {
		// Arrange
		Type toolType = methodName switch {
			nameof(CreateDataBindingDbTool.CreateDataBindingDb) => typeof(CreateDataBindingDbTool),
			nameof(UpsertDataBindingRowDbTool.UpsertDataBindingRowDb) => typeof(UpsertDataBindingRowDbTool),
			nameof(RemoveDataBindingRowDbTool.RemoveDataBindingRowDb) => typeof(RemoveDataBindingRowDbTool),
			nameof(DeleteDataBindingDbTool.DeleteDataBindingDb) => typeof(DeleteDataBindingDbTool),
			_ => throw new InvalidOperationException($"Unsupported method: {methodName}")
		};
		System.Reflection.MethodInfo method = toolType.GetMethod(methodName)!;
		McpServerToolAttribute attribute = method
			.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false)
			.Cast<McpServerToolAttribute>()
			.Single();

		// Act
		bool destructive = attribute.Destructive;

		// Assert
		destructive.Should().BeTrue(
			because: "all DB-first data-binding tools mutate a remote Creatio database");
	}

	[Test]
	[Description("Returns failure result from create-data-binding-db when neither environment-name is provided, matching the file-first tool's environment guard.")]
	public void CreateDataBindingDb_Should_Return_Failure_Without_Environment() {
		// Arrange
		// Resolve before configuring the substitute: building the command calls other substitutes, and NSubstitute
		// must not see those calls inside Returns().
		CreateDataBindingDbCommand resolvedCommand = Container.GetRequiredService<CreateDataBindingDbCommand>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		CreateDataBindingDbTool tool = new(
			Container.GetRequiredService<CreateDataBindingDbCommand>(),
			Container.GetRequiredService<ILogger>(),
			commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateDataBindingDb(new CreateDataBindingDbArgs(
			EnvironmentName: string.Empty,
			PackageName: PackageName,
			SchemaName: "SysSettings"));

		// Assert
		result.ExitCode.Should().Be(1,
			because: "create-data-binding-db requires a remote environment and should fail gracefully without one");
	}

	[Test]
	[Description("Binds force-update-columns as a string array and refresh as a boolean from the MCP payload of create-data-binding-db.")]
	public void CreateDataBindingDbArgs_Should_Bind_Force_Update_Columns_And_Refresh() {
		// Arrange
		const string payload = """{"environment-name":"dev","package-name":"Pkg","schema-name":"UsrDoc","force-update-columns":["Name","File"],"refresh":true}""";

		// Act
		CreateDataBindingDbArgs? args = JsonSerializer.Deserialize<CreateDataBindingDbArgs>(payload,
			Clio.BindingsModule.CreateMcpSerializerOptions());

		// Assert
		args!.ForceUpdateColumns.Should().Equal(["Name", "File"], because: "the marks arrive as an array of column names");
		args.Refresh.Should().BeTrue(because: "refresh is a boolean argument");
		args.ExtensionData.Should().BeNullOrEmpty(because: "both arguments are declared, so nothing is refused");
	}

	[TestCase(null, null)]
	[TestCase(new string[0], new[] { "" })]
	[TestCase(new[] { "Name" }, new[] { "Name" })]
	[Description("Maps the MCP force-update-columns value to the CLI option: omitted stays omitted, and an empty array becomes the empty value that clears every mark.")]
	public void ForceUpdateColumnsArgument_Should_Map_The_Mcp_Value_To_The_Cli_Option(string[]? mcp, string[]? expected) {
		// Act
		IEnumerable<string>? option = ForceUpdateColumnsArgument.ToOption(mcp);
		IReadOnlyList<string>? marks = DataBindingForceUpdateMarks.Normalize(option);

		// Assert
		if (expected is null) {
			option.Should().BeNull(because: "an omitted argument keeps the stored marks");
			marks.Should().BeNull(because: "an omitted argument keeps the stored marks");
		} else {
			option.Should().Equal(expected, because: "the CLI parser gives one empty entry for an empty value");
			marks.Should().Equal(expected.Where(column => column.Length > 0),
				because: "an empty array clears every mark and a list sets exactly those marks");
		}
	}

	[TestCase("create")]
	[TestCase("upsert")]
	[TestCase("remove")]
	[TestCase("read")]
	[Description("Refuses a legacy camelCase environment argument on the DB-first binding tools with the exact rename, before resolving any command.")]
	public void DataBindingDbTools_Should_Refuse_A_Legacy_Environment_Argument(string tool) {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILogger logger = Container.GetRequiredService<ILogger>();
		Dictionary<string, JsonElement> extension = new() {
			["environmentName"] = JsonSerializer.SerializeToElement("dev")
		};

		// Act
		CommandExecutionResult result = tool switch {
			"create" => new CreateDataBindingDbTool(Container.GetRequiredService<CreateDataBindingDbCommand>(), logger,
				commandResolver).CreateDataBindingDb(new CreateDataBindingDbArgs(null!, PackageName, "SysSettings") {
					ExtensionData = extension
				}),
			"upsert" => new UpsertDataBindingRowDbTool(Container.GetRequiredService<UpsertDataBindingRowDbCommand>(), logger,
				commandResolver).UpsertDataBindingRowDb(new UpsertDataBindingRowDbArgs(null!, PackageName, "SysSettings", "{}") {
					ExtensionData = extension
				}),
			"remove" => new RemoveDataBindingRowDbTool(Container.GetRequiredService<RemoveDataBindingRowDbCommand>(), logger,
				commandResolver).RemoveDataBindingRowDb(new RemoveDataBindingRowDbArgs(null!, PackageName, "SysSettings",
					ExistingRowId.ToString()) {
					ExtensionData = extension
				}),
			_ => new ReadDataBindingDbTool(Container.GetRequiredService<ReadDataBindingDbCommand>(), logger,
				commandResolver).ReadDataBindingDb(new ReadDataBindingDbArgs(null!, PackageName, "SysSettings") {
					ExtensionData = extension
				})
		};

		// Assert
		result.ExitCode.Should().Be(1, because: "a legacy argument name is a caller-actionable validation error");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("'environmentName' -> 'environment-name'"),
			because: "the failure must name the exact rename that fixes the call");
		commandResolver.ReceivedCalls().Should().BeEmpty(because: "nothing runs for a refused call");
	}

	[Test]
	[Description("Calls SchemaDataDesignerService.svc/SaveSchema through the MCP wrapper and resolves the command via the environment-aware command resolver.")]
	public void CreateDataBindingDb_Should_Call_SaveSchema() {
		// Arrange
		CreateDataBindingDbCommand resolvedCommand = Container.GetRequiredService<CreateDataBindingDbCommand>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<EnvironmentOptions>()).Returns(resolvedCommand);
		CreateDataBindingDbTool tool = new(
			Container.GetRequiredService<CreateDataBindingDbCommand>(),
			Container.GetRequiredService<ILogger>(),
			commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateDataBindingDb(new CreateDataBindingDbArgs(
			EnvironmentName: "dev",
			PackageName: PackageName,
			SchemaName: "SysSettings",
			RowsJson: """[{"values":{"Name":"MCP row"}}]"""));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "create-data-binding-db should succeed when environment is provided and the schema is resolvable");
		commandResolver.Received(1).Resolve<CreateDataBindingDbCommand>(Arg.Is<EnvironmentOptions>(opts =>
			opts.Environment == "dev"));
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body =>
				body.Contains(PackageUId.ToString()) &&
				body.Contains("\"entitySchemaName\":\"SysSettings\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Returns the file system development mode warning as a typed warning in the MCP result of create-data-binding-db, with exit code 0, so an agent learns that the package folder on disk lacks the binding (GitHub #1747).")]
	public void CreateDataBindingDb_Should_Return_Package_Folder_Warning_In_Mcp_Output_When_File_Design_Mode_Is_Enabled() {
		// Arrange
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns(true);
		CreateDataBindingDbCommand resolvedCommand = Container.GetRequiredService<CreateDataBindingDbCommand>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<EnvironmentOptions>()).Returns(resolvedCommand);
		CreateDataBindingDbTool tool = new(
			Container.GetRequiredService<CreateDataBindingDbCommand>(),
			Container.GetRequiredService<ILogger>(),
			commandResolver);

		// Act
		CommandExecutionResult result = tool.CreateDataBindingDb(new CreateDataBindingDbArgs(
			EnvironmentName: "dev",
			PackageName: PackageName,
			SchemaName: "SysSettings",
			RowsJson: """[{"values":{"Name":"MCP row"}}]"""));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "the warning reports where the binding is missing and must not turn the saved binding into a failure");
		result.Output.Should().Contain(message => message is WarningMessage
				&& message.Value.ToString()!.Contains($"Pkg/{PackageName}/Data/")
				&& message.Value.ToString()!.Contains(LoadPackagesTool.LoadPackagesToFileSystemToolName),
			because: "MCP callers must receive the typed warning naming the folder and the export tool");
	}

	[Test]
	[Description("Returns failure result from upsert-data-binding-row-db when environment-name is empty, matching the DB-first command-layer validation guard.")]
	public void UpsertDataBindingRowDb_Should_Return_Failure_Without_Environment() {
		// Arrange
		// Resolve before configuring the substitute: building the command calls other substitutes, and NSubstitute
		// must not see those calls inside Returns().
		UpsertDataBindingRowDbCommand resolvedCommand = Container.GetRequiredService<UpsertDataBindingRowDbCommand>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpsertDataBindingRowDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		UpsertDataBindingRowDbTool tool = new(
			Container.GetRequiredService<UpsertDataBindingRowDbCommand>(),
			Container.GetRequiredService<ILogger>(),
			commandResolver);

		// Act
		CommandExecutionResult result = tool.UpsertDataBindingRowDb(new UpsertDataBindingRowDbArgs(
			EnvironmentName: string.Empty,
			PackageName: PackageName,
			BindingName: "SysSettings",
			ValuesJson: """{"Name":"Row from db tool"}"""));

		// Assert
		result.ExitCode.Should().Be(1,
			because: "upsert-data-binding-row-db requires a remote environment and should fail gracefully without one");
	}

	[Test]
	[Description("Maps upsert-data-binding-row-db arguments into the environment-aware command resolver and preserves the JSON values payload.")]
	public void UpsertDataBindingRowDb_Should_Map_All_Arguments() {
		// Arrange
		FakeUpsertDataBindingRowDbCommand defaultCommand = new();
		FakeUpsertDataBindingRowDbCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpsertDataBindingRowDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		UpsertDataBindingRowDbTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);
		const string valuesJson = """{"Id":"4f41bcc2-7ed0-45e8-a1fd-474918966d15","Name":"Updated row"}""";

		// Act
		CommandExecutionResult result = tool.UpsertDataBindingRowDb(new UpsertDataBindingRowDbArgs(
			EnvironmentName: "dev",
			PackageName: PackageName,
			BindingName: "UsrRemoteBinding",
			ValuesJson: valuesJson));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "upsert-data-binding-row-db should forward a valid row payload through the resolved command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped upsert options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev",
			because: "the requested environment must be preserved");
		resolvedCommand.CapturedOptions.PackageName.Should().Be(PackageName,
			because: "the requested package must be preserved");
		resolvedCommand.CapturedOptions.BindingName.Should().Be("UsrRemoteBinding",
			because: "the target binding name must be preserved");
		resolvedCommand.CapturedOptions.ValuesJson.Should().Be(valuesJson,
			because: "the JSON values payload must be forwarded unchanged");
	}

	[Test]
	[Description("Returns failure result from remove-data-binding-row-db when environment-name is empty, matching the DB-first command-layer validation guard.")]
	public void RemoveDataBindingRowDb_Should_Return_Failure_Without_Environment() {
		// Arrange
		// Resolve before configuring the substitute: building the command calls other substitutes, and NSubstitute
		// must not see those calls inside Returns().
		RemoveDataBindingRowDbCommand resolvedCommand = Container.GetRequiredService<RemoveDataBindingRowDbCommand>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RemoveDataBindingRowDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		RemoveDataBindingRowDbTool tool = new(
			Container.GetRequiredService<RemoveDataBindingRowDbCommand>(),
			Container.GetRequiredService<ILogger>(),
			commandResolver);

		// Act
		CommandExecutionResult result = tool.RemoveDataBindingRowDb(new RemoveDataBindingRowDbArgs(
			EnvironmentName: string.Empty,
			PackageName: PackageName,
			BindingName: "SysSettings",
			KeyValue: ExistingRowId.ToString()));

		// Assert
		result.ExitCode.Should().Be(1,
			because: "remove-data-binding-row-db requires a remote environment and should fail gracefully without one");
	}

	[Test]
	[Description("Maps remove-data-binding-row-db arguments into the environment-aware command resolver and preserves the key-value selector.")]
	public void RemoveDataBindingRowDb_Should_Map_All_Arguments() {
		// Arrange
		FakeRemoveDataBindingRowDbCommand defaultCommand = new();
		FakeRemoveDataBindingRowDbCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<RemoveDataBindingRowDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		RemoveDataBindingRowDbTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);
		string keyValue = ExistingRowId.ToString();

		// Act
		CommandExecutionResult result = tool.RemoveDataBindingRowDb(new RemoveDataBindingRowDbArgs(
			EnvironmentName: "dev",
			PackageName: PackageName,
			BindingName: "UsrRemoteBinding",
			KeyValue: keyValue));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "remove-data-binding-row-db should forward a valid delete request through the resolved command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped remove options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev",
			because: "the requested environment must be preserved");
		resolvedCommand.CapturedOptions.PackageName.Should().Be(PackageName,
			because: "the requested package must be preserved");
		resolvedCommand.CapturedOptions.BindingName.Should().Be("UsrRemoteBinding",
			because: "the target binding name must be preserved");
		resolvedCommand.CapturedOptions.KeyValue.Should().Be(keyValue,
			because: "the primary-key selector must be forwarded unchanged");
	}

	[Test]
	[Description("Prompt guidance for DB-first data-binding tools mentions environment-name and restore-workspace for workspace sync.")]
	public void DataBindingDbPrompt_Should_Mention_Key_Concepts() {
		// Arrange & Act
		string createPrompt = DataBindingDbPrompt.CreateDataBindingDb("dev", PackageName, "SysSettings");
		string upsertPrompt = DataBindingDbPrompt.UpsertDataBindingRowDb("dev", PackageName, "SysSettings", """{"Name":"x"}""");
		string removePrompt = DataBindingDbPrompt.RemoveDataBindingRowDb("dev", PackageName, "SysSettings", ExistingRowId.ToString());

		// Assert
		createPrompt.Should().Contain(CreateDataBindingDbTool.CreateDataBindingDbToolName,
			because: "the create prompt should reference the exact production MCP tool name");
		createPrompt.Should().Contain("environment-name",
			because: "the create prompt should highlight the required environment-name argument");
		createPrompt.Should().Contain("restore-workspace",
			because: "the create prompt should guide users to restore-workspace for syncing");
		createPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the create prompt should route callers to the canonical binding guide for workflow selection");
		createPrompt.Should().Contain("data-bindings",
			because: "the create prompt should name the canonical binding guide explicitly");
		createPrompt.Should().Contain("sync-schemas",
			because: "the create prompt should advertise sync-schemas as the canonical batched path");
		createPrompt.Should().Contain("explicit fallback",
			because: "the create prompt should frame create-data-binding-db as explicit fallback or standalone work");
		createPrompt.Should().Contain("prefer this tool over dropping to direct SQL commands",
			because: "the prompt should steer standalone lookup seeding back to the supported MCP path");
		createPrompt.Should().Contain("values",
			because: "the create prompt should explain the required row wrapper shape");
		createPrompt.Should().Contain("every column the binding already stores",
			because: "the create prompt should explain that a save keeps the stored columns");
		createPrompt.Should().Contain("force-update-columns",
			because: "the create prompt should explain the update-on-install marks");
		createPrompt.Should().Contain("`refresh`",
			because: "the create prompt should explain the refresh of an existing binding");
		createPrompt.Should().Contain("only with `null`",
			because: "the create prompt should explain the binary-column rule");
		createPrompt.Should().Contain("read back from Creatio",
			because: "the create prompt should require remote read-back instead of trusting mutation intent");
		upsertPrompt.Should().Contain(UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName,
			because: "the upsert prompt should reference the exact production MCP tool name");
		upsertPrompt.Should().Contain("environment-name",
			because: "the upsert prompt should reference the environment-name argument");
		upsertPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the upsert prompt should route callers to the canonical binding guide for workflow selection");
		upsertPrompt.Should().Contain("data-bindings",
			because: "the upsert prompt should name the canonical binding guide explicitly");
		upsertPrompt.Should().Contain("must already exist",
			because: "the upsert prompt should state the existing-binding precondition");
		upsertPrompt.Should().Contain(CreateDataBindingDbTool.CreateDataBindingDbToolName,
			because: "the upsert prompt should tell callers to create the binding first when needed");
		upsertPrompt.Should().Contain("every column it stores, plus the primary key and the columns of the upsert payload",
			because: "the upsert prompt should explain which columns the re-save keeps");
		upsertPrompt.Should().Contain("read back from Creatio",
			because: "the upsert prompt should require remote read-back instead of trusting mutation intent");
		removePrompt.Should().Contain(RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName,
			because: "the remove prompt should reference the exact production MCP tool name");
		removePrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the remove prompt should route callers to the canonical binding guide for workflow selection");
		removePrompt.Should().Contain("data-bindings",
			because: "the remove prompt should name the canonical binding guide explicitly");
		removePrompt.Should().Contain("package schema data record",
			because: "the remove prompt should mention the cleanup of orphaned package schema data");
		removePrompt.Should().Contain("re-saved with every column it stores",
			because: "the remove prompt should explain which columns the re-save keeps after deletion");
		removePrompt.Should().Contain("read back from Creatio",
			because: "the remove prompt should require remote read-back instead of trusting mutation intent");
	}

	[Test]
	[Description("Advertises the stable delete-data-binding-db MCP tool name so tests and callers reuse the production constant.")]
	public void DeleteDataBindingDb_Should_Advertise_Stable_Tool_Name() {
		// Arrange & Act
		string toolName = DeleteDataBindingDbTool.DeleteDataBindingDbToolName;

		// Assert
		toolName.Should().Be("delete-data-binding-db",
			because: "the MCP DB tool name should remain stable for prompts, tests, and external callers");
	}

	[Test]
	[Description("Declares delete-data-binding-db as a destructive, non-read-only, non-idempotent, closed-world MCP tool, because it removes a binding from the package on the environment.")]
	public void DeleteDataBindingDb_Should_Declare_Safety_Hints() {
		// Arrange
		System.Reflection.MethodInfo method =
			typeof(DeleteDataBindingDbTool).GetMethod(nameof(DeleteDataBindingDbTool.DeleteDataBindingDb))!;

		// Act
		McpServerToolAttribute attribute = method
			.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false)
			.Cast<McpServerToolAttribute>()
			.Single();

		// Assert
		attribute.Name.Should().Be(DeleteDataBindingDbTool.DeleteDataBindingDbToolName,
			because: "the method must be registered under the production tool-name constant");
		attribute.ReadOnly.Should().BeFalse(
			because: "the tool removes a binding from the package");
		attribute.Destructive.Should().BeTrue(
			because: "deleting a binding removes something from the package that the next export no longer ships");
		attribute.Idempotent.Should().BeFalse(
			because: "a second call fails because the binding is already gone");
		attribute.OpenWorld.Should().BeFalse(
			because: "the tool talks only to the named Creatio environment");
	}

	[Test]
	[Description("Returns failure result from delete-data-binding-db when environment-name is empty, matching the DB-first command-layer validation guard.")]
	public void DeleteDataBindingDb_Should_Return_Failure_Without_Environment() {
		// Arrange
		// Resolve before configuring the substitute: building the command calls other substitutes, and NSubstitute
		// must not see those calls inside Returns().
		DeleteDataBindingDbCommand resolvedCommand = Container.GetRequiredService<DeleteDataBindingDbCommand>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DeleteDataBindingDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		DeleteDataBindingDbTool tool = new(
			Container.GetRequiredService<DeleteDataBindingDbCommand>(),
			Container.GetRequiredService<ILogger>(),
			commandResolver);

		// Act
		CommandExecutionResult result = tool.DeleteDataBindingDb(new DeleteDataBindingDbArgs(
			EnvironmentName: string.Empty,
			PackageName: PackageName,
			BindingName: "SysSettings"));

		// Assert
		result.ExitCode.Should().Be(1,
			because: "delete-data-binding-db requires a remote environment and should fail gracefully without one");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("DeletePackageSchemaDataRequest")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Maps delete-data-binding-db arguments into the environment-aware command resolver.")]
	public void DeleteDataBindingDb_Should_Map_All_Arguments() {
		// Arrange
		FakeDeleteDataBindingDbCommand defaultCommand = new();
		FakeDeleteDataBindingDbCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<DeleteDataBindingDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedCommand);
		DeleteDataBindingDbTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.DeleteDataBindingDb(new DeleteDataBindingDbArgs(
			EnvironmentName: "dev",
			PackageName: PackageName,
			BindingName: "UsrRemoteBinding"));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "delete-data-binding-db should forward a valid delete request through the resolved command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped delete options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev",
			because: "the requested environment must be preserved");
		resolvedCommand.CapturedOptions.PackageName.Should().Be(PackageName,
			because: "the requested package must be preserved");
		resolvedCommand.CapturedOptions.BindingName.Should().Be("UsrRemoteBinding",
			because: "the target binding name must be preserved");
	}

	[Test]
	[Description("Prompt guidance for delete-data-binding-db names the tool, says the records stay in the table, and points to remove-data-binding-row-db for deleting a live record.")]
	public void DeleteDataBindingDbPrompt_Should_Say_The_Records_Stay() {
		// Arrange & Act
		string prompt = DataBindingDbPrompt.DeleteDataBindingDb("dev", PackageName, "UsrRemoteBinding");

		// Assert
		prompt.Should().Contain($"`{DeleteDataBindingDbTool.DeleteDataBindingDbToolName}`",
			because: "the prompt must name the tool to call");
		prompt.Should().Contain("`UsrRemoteBinding`",
			because: "the prompt must carry the binding to delete");
		prompt.Should().Contain("stay in the table",
			because: "an agent must know the tool does not delete the bound records");
		prompt.Should().Contain($"`{RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName}`",
			because: "the prompt must point to the tool that deletes a live record");
		prompt.Should().Contain("read back from Creatio",
			because: "the prompt should require remote read-back instead of trusting mutation intent");
	}

	[Test]
	[Description("Prompt guidance for every DB-first data-binding tool tells agents that in file system development mode the change reaches the database only and names pkg-to-file-system as the step that writes it to the package folder (GitHub #1747).")]
	public void DataBindingDbPrompt_Should_Name_The_File_System_Export_For_File_Design_Mode() {
		// Arrange & Act
		string[] prompts = [
			DataBindingDbPrompt.CreateDataBindingDb("dev", PackageName, "SysSettings"),
			DataBindingDbPrompt.UpsertDataBindingRowDb("dev", PackageName, "SysSettings", """{"Name":"x"}"""),
			DataBindingDbPrompt.RemoveDataBindingRowDb("dev", PackageName, "SysSettings", ExistingRowId.ToString()),
			DataBindingDbPrompt.DeleteDataBindingDb("dev", PackageName, "SysSettings")
		];

		// Assert
		prompts.Should().AllSatisfy(prompt => {
			prompt.Should().Contain("file system development mode the binding change reaches the database only",
				because: "an agent on an FSM environment must not commit the package folder believing it carries the binding");
			prompt.Should().Contain($"`{LoadPackagesTool.LoadPackagesToFileSystemToolName}`",
				because: "the prompt must name the tool that writes the binding into the package folder on disk");
			prompt.Should().Contain($"`{LoadPackagesTool.LoadPackagesToDbToolName}`",
				because: "pkg-to-db makes the database match the disk, so the export has to come first");
			prompt.Should().Contain($"`{ClioRunTool.ToolName}`",
				because: "the export tool is not resident, so the prompt must name the route an agent can call");
			prompt.Should().Contain("confirm with the user",
				because: "the export rewrites every package folder on disk and must not run without the user's consent");
		});
	}

	private static string BuildApplicationClientResponse(string url, string body) {
		if (url.Contains("RuntimeEntitySchemaRequest", StringComparison.Ordinal)) {
			return SchemaResponseJson;
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal) && body.Contains("\"SysPackageSchemaDataColumn\"", StringComparison.Ordinal)) {
			// The columns the binding stores, before and after the save: the post-save check reads them back.
			return """{"success":true,"rows":[{"ColumnName":"Id","IsKey":true,"IsForceUpdate":false},{"ColumnName":"Name","IsKey":false,"IsForceUpdate":false}]}""";
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal)) {
			return IsPackageLookup(body)
				? $$"""{"success":true,"rows":[{"Name":"{{PackageName}}","UId":"{{PackageUId}}","InstallType":0}]}"""
				: BindingLookupResponseJson;
		}

		if (url.Contains("GetBoundSchemaData", StringComparison.Ordinal)) {
			string itemsJson = JsonSerializer.Serialize(new[] {
				new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["Name"] = "Existing row" }
			});
			return $$"""{"success":true,"items":{{JsonSerializer.Serialize(itemsJson)}}}""";
		}

		return """{"success":true,"rowsAffected":1}""";
	}

	private static bool IsPackageLookup(string body) {
		using JsonDocument document = JsonDocument.Parse(body);
		return document.RootElement.TryGetProperty("rootSchemaName", out JsonElement rootSchemaName)
			&& rootSchemaName.ValueKind == JsonValueKind.String
			&& string.Equals(rootSchemaName.GetString(), "SysPackage", StringComparison.Ordinal);
	}

	private static string BindingLookupResponseJson => $$"""
		{
		  "success": true,
		  "rows": [
		    {
		      "Id": "{{Guid.NewGuid()}}",
		      "UId": "{{Guid.NewGuid()}}",
		      "Name": "SysSettings",
		      "EntitySchemaName": "SysSettings"
		    }
		  ]
		}
		""";

	private const string SchemaResponseJson = """
		{
		  "schema": {
		    "columns": {
		      "Items": {
		        "ae0e45ca-c495-4fe7-a39d-3ab7278e1617": {
		          "uId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
		          "name": "Id",
		          "dataValueType": 0
		        },
		        "736c30a7-c0ec-4fa9-b034-2552b319b633": {
		          "uId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
		          "name": "Name",
		          "dataValueType": 28
		        }
		      }
		    },
		    "primaryColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
		    "uId": "27aeadd6-d508-4572-8061-5b55b667c902",
		    "name": "SysSettings"
		  },
		  "success": true
		}
		""";

	private sealed class FakeUpsertDataBindingRowDbCommand : UpsertDataBindingRowDbCommand {
		public UpsertDataBindingRowDbOptions CapturedOptions { get; private set; }

		public FakeUpsertDataBindingRowDbCommand()
			: base(Substitute.For<IDataBindingDbService>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(UpsertDataBindingRowDbOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private sealed class FakeRemoveDataBindingRowDbCommand : RemoveDataBindingRowDbCommand {
		public RemoveDataBindingRowDbOptions CapturedOptions { get; private set; }

		public FakeRemoveDataBindingRowDbCommand()
			: base(Substitute.For<IDataBindingDbService>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(RemoveDataBindingRowDbOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private sealed class FakeDeleteDataBindingDbCommand : DeleteDataBindingDbCommand {
		public DeleteDataBindingDbOptions CapturedOptions { get; private set; }

		public FakeDeleteDataBindingDbCommand()
			: base(Substitute.For<IDataBindingDbService>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(DeleteDataBindingDbOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}
}
