using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using ModelContextProtocol.Server;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
[NonParallelizable]
public sealed class EntitySchemaToolTests {

	[TestCase(null)]
	[TestCase(true)]
	[TestCase(false)]
	[Category("Unit")]
	[Description("Preserves omitted, true, and false DB-view values when mapping create arguments.")]
	public void CreateOptions_ShouldPreserveDbView_WhenMapped(bool? requested) {
		// Arrange
		CreateEntitySchemaArgs args = new("UsrPkg", "UsrView",
			new Dictionary<string, string> { ["en-US"] = "View" }, "dev") { IsDBView = requested };
		// Act
		CreateEntitySchemaOptions options = CreateEntitySchemaTool.CreateOptions(args, null, false,
			isDBView: args.IsDBView);
		// Assert
		options.IsDBView.Should().Be(requested, because: "omission must remain distinguishable from explicit false");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises stable MCP tool names for the entity schema tool family so tests and callers share the same identifiers.")]
	public void EntitySchemaTools_Should_Advertise_Stable_Tool_Names() {
		// Arrange

		// Act
		string[] toolNames = [
			CreateEntitySchemaTool.CreateEntitySchemaToolName,
			CreateLookupTool.CreateLookupToolName,
			UpdateEntitySchemaTool.UpdateEntitySchemaToolName,
			GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
			SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName,
			GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
			ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
			FindEntitySchemaTool.FindEntitySchemaToolName
		];

		// Assert
			toolNames.Should().Equal(new[] {
				"create-entity-schema",
				"create-lookup",
				"update-entity-schema",
				"get-entity-schema-properties",
				"set-entity-schema-properties",
				"get-entity-schema-column-properties",
				"modify-entity-schema-column",
				"find-entity-schema"
			},
			because: "the entity schema MCP tool identifiers should remain stable for callers and tests");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the Color type token in the create-entity-schema and modify-entity-schema-column type descriptions so MCP callers can create Color columns.")]
	public void EntitySchemaColumnArgs_Should_Advertise_Color_TypeToken() {
		// Arrange
		System.Reflection.PropertyInfo createTypeProperty = typeof(CreateEntitySchemaColumnArgs)
			.GetProperty(nameof(CreateEntitySchemaColumnArgs.Type))!;
		System.Reflection.PropertyInfo modifyTypeProperty = typeof(ColumnModificationArgsBase)
			.GetProperty(nameof(ColumnModificationArgsBase.Type))!;

		// Act
		string createTypeDescription = createTypeProperty
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;
		string modifyTypeDescription = modifyTypeProperty
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;

		// Assert
		createTypeDescription.Should().Contain("Color",
			because: "create-entity-schema callers must see Color as a supported column type");
		modifyTypeDescription.Should().Contain("Color",
			because: "modify-entity-schema-column callers must see Color as a supported column type");
	}

	[Test]
	[Category("Unit")]
	[Description("Routes virtual entity creation callers to the canonical virtual-entities guidance at the decision point.")]
	public void CreateEntitySchemaTool_ShouldRouteToVirtualEntitiesGuidance_WhenVirtualSchemaIsConsidered() {
		// Arrange
		System.Reflection.MethodInfo method = typeof(CreateEntitySchemaTool)
			.GetMethod(nameof(CreateEntitySchemaTool.CreateEntitySchema))!;

		// Act
		string description = method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;

		// Assert
		description.Should().Contain("get-guidance with name virtual-entities",
			because: "is-virtual callers must see the canonical lifecycle and safety guide before creation");
	}

	[Test]
	[Category("Unit")]
	[Description("Documents inherited caption-override support in the modify and update entity-schema tool descriptions.")]
	public void ModifyAndUpdateTools_Should_Document_InheritedCaptionOverride() {
		// Arrange
		System.Reflection.MethodInfo modifyMethod = typeof(ModifyEntitySchemaColumnTool)
			.GetMethod(nameof(ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumn))!;
		System.Reflection.MethodInfo updateMethod = typeof(UpdateEntitySchemaTool)
			.GetMethod(nameof(UpdateEntitySchemaTool.UpdateEntitySchema))!;

		// Act
		string modifyDescription = modifyMethod
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;
		string updateDescription = updateMethod
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;

		// Assert
		modifyDescription.Should().Contain("INHERITED",
			because: "modify-entity-schema-column must document that inherited columns support a caption/description override");
		updateDescription.Should().Contain("INHERITED",
			because: "update-entity-schema must document that inherited columns support a caption/description override");
	}

	[TestCase(true)]
	[TestCase(false)]
	[TestCase(null)]
	[Category("Unit")]
	[Description("Maps set-entity-schema-properties arguments into environment-resolved command options, including an explicit or omitted live data update value.")]
	public void SetEntitySchemaProperties_Should_Map_All_Arguments(bool? useLiveEditing) {
		// Arrange
		FakeSetEntitySchemaPropertiesCommand defaultCommand = new();
		FakeSetEntitySchemaPropertiesCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<SetEntitySchemaPropertiesCommand>(Arg.Any<SetEntitySchemaPropertiesOptions>())
			.Returns(resolvedCommand);
		SetEntitySchemaPropertiesTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.SetEntitySchemaProperties(new SetEntitySchemaPropertiesArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			PrimaryDisplayColumn: "UsrName",
			TitleLocalizations: new Dictionary<string, string> { ["en-US"] = "Vehicle" }, IsDBView: false,
			PrimaryColorColumn: "UsrColor", UseLiveEditing: useLiveEditing));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid set request should forward through the resolved environment-specific command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance, not the injected one");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev",
			because: "the environment name must be forwarded to the command");
		resolvedCommand.CapturedOptions.Package.Should().Be("UsrPkg",
			because: "the package name must be forwarded to the command");
		resolvedCommand.CapturedOptions.SchemaName.Should().Be("UsrVehicle",
			because: "the schema name must be forwarded to the command");
		resolvedCommand.CapturedOptions.PrimaryDisplayColumn.Should().Be("UsrName",
			because: "the primary-display column argument must be forwarded to the command");
		resolvedCommand.CapturedOptions.PrimaryColorColumn.Should().Be("UsrColor",
			because: "the primary-color-column argument (ENG-90714) must be forwarded to the command");
		resolvedCommand.CapturedOptions.IsDBView.Should().BeFalse(
			because: "an explicit false must survive MCP argument mapping");
		resolvedCommand.CapturedOptions.UseLiveEditing.Should().Be(useLiveEditing,
			because: "the setter must distinguish either explicit value from an omitted MCP argument");
		// This assertion is the entire test for the AC-3 hop from the MCP title-localizations argument to
		// SetEntitySchemaPropertiesOptions.ParsedTitleLocalizations. Deleting the mapping expression in
		// EntitySchemaTool.SetEntitySchemaProperties must make this test red.
		resolvedCommand.CapturedOptions.ParsedTitleLocalizations.Should().NotBeNull(
			because: "the title-localizations argument must be forwarded as the parsed caption map");
		resolvedCommand.CapturedOptions.ParsedTitleLocalizations!.Should().ContainKey("en-US",
				because: "the requested caption culture must reach the command")
			.WhoseValue.Should().Be("Vehicle",
				because: "the caption for each supplied culture must reach the command unchanged");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-90714 review: an unknown key (a misspelled primary-color-column) is refused before the command runs, instead of being dropped while the other properties are saved and published.")]
	public void SetEntitySchemaProperties_Should_Reject_Unknown_Argument_Without_Executing() {
		// Arrange
		FakeSetEntitySchemaPropertiesCommand defaultCommand = new();
		FakeSetEntitySchemaPropertiesCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<SetEntitySchemaPropertiesCommand>(Arg.Any<SetEntitySchemaPropertiesOptions>())
			.Returns(resolvedCommand);
		SetEntitySchemaPropertiesTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);
		SetEntitySchemaPropertiesArgs args = System.Text.Json.JsonSerializer.Deserialize<SetEntitySchemaPropertiesArgs>(
			"""{"environment-name":"dev","package-name":"UsrPkg","schema-name":"UsrStatus","primary-display-column":"UsrName","primary-colour-column":"UsrColor"}""")!;

		// Act
		CommandExecutionResult result = tool.SetEntitySchemaProperties(args);

		// Assert
		result.ExitCode.Should().Be(1,
			because: "a request whose color column was misspelled must fail instead of reporting success");
		resolvedCommand.CapturedOptions.Should().BeNull(
			because: "nothing may be saved when part of the request would be silently ignored");
		result.Output.Should().ContainSingle(
			because: "the refusal is reported as one error message");
		result.Output!.Single().Value!.ToString().Should().Contain("primary-colour-column",
			because: "the error must name the key that was not recognized");
	}

	[Test]
	[Category("Unit")]
	[Description("Leaves the parsed caption map unset when set-entity-schema-properties supplies no title-localizations.")]
	public void SetEntitySchemaProperties_Should_Not_Set_Parsed_Map_Without_Title_Localizations() {
		// Arrange
		FakeSetEntitySchemaPropertiesCommand defaultCommand = new();
		FakeSetEntitySchemaPropertiesCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<SetEntitySchemaPropertiesCommand>(Arg.Any<SetEntitySchemaPropertiesOptions>())
			.Returns(resolvedCommand);
		SetEntitySchemaPropertiesTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		// Act
		CommandExecutionResult result = tool.SetEntitySchemaProperties(new SetEntitySchemaPropertiesArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			PrimaryDisplayColumn: "UsrName",
			TitleLocalizations: new Dictionary<string, string>()));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "an empty caption map is not an error - the primary-display column alone is a valid request");
		resolvedCommand.CapturedOptions!.ParsedTitleLocalizations.Should().BeNull(
			because: "an empty map must map to null so HasAnyPropertyToSet is not satisfied by an empty caption map");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns structured schema properties from the resolved environment-specific command.")]
	public void GetEntitySchemaProperties_Should_Return_Structured_Result() {
		// Arrange
		EntitySchemaPropertiesInfo expectedResult = new(
			"UsrVehicle",
			"Vehicle",
			"Vehicle catalog",
			"UsrPkg",
			"BaseEntity",
			false,
			"Id",
			"Name",
			2,
			1,
			3,
			true,
			false,
			true,
			false,
			false,
			true,
			false,
			true,
			false,
			false,
			true,
			[
				new EntitySchemaPropertyColumnInfo(
					"Name",
					System.Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
					"own",
					"Vehicle name",
					"Primary vehicle name",
					"Text",
					true,
					true,
					null)
			]);
		IRemoteEntitySchemaColumnManager columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		columnManager.GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>()).Returns(expectedResult);
		GetEntitySchemaPropertiesCommand resolvedCommand = new(columnManager, Substitute.For<ILogger>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetEntitySchemaPropertiesCommand>(Arg.Any<GetEntitySchemaPropertiesOptions>())
			.Returns(resolvedCommand);
		GetEntitySchemaPropertiesTool tool = new(
			new GetEntitySchemaPropertiesCommand(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()),
			ConsoleLogger.Instance,
			commandResolver);

		// Act
		EntitySchemaPropertiesInfo result = tool.GetEntitySchemaProperties(
			new GetEntitySchemaPropertiesArgs(
				EnvironmentName: "dev", SchemaName: "UsrVehicle", PackageName: "UsrPkg"));

		// Assert
		result.Should().BeEquivalentTo(expectedResult,
			because: "the read-only MCP tool should return the structured schema snapshot from the resolved command");
		commandResolver.Received(1).Resolve<GetEntitySchemaPropertiesCommand>(Arg.Is<GetEntitySchemaPropertiesOptions>(
			options => options.Environment == "dev" && options.Package == "UsrPkg" && options.SchemaName == "UsrVehicle"));
	}

	[Test]
	[Category("Unit")]
	[Description("Maps a null package-name argument to a null package option so the command reads the merged schema.")]
	public void GetEntitySchemaProperties_Should_Map_Null_Package_For_Merged_Read() {
		// Arrange
		IRemoteEntitySchemaColumnManager columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		columnManager.GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>())
			.Returns(new EntitySchemaPropertiesInfo("Account", null, null, "(merged: all packages)", null, false,
				"Id", "Name", 0, 0, 0, false, false, false, false, false, false, false, false, false, false, false, []));
		GetEntitySchemaPropertiesCommand resolvedCommand = new(columnManager, Substitute.For<ILogger>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetEntitySchemaPropertiesCommand>(Arg.Any<GetEntitySchemaPropertiesOptions>())
			.Returns(resolvedCommand);
		GetEntitySchemaPropertiesTool tool = new(
			new GetEntitySchemaPropertiesCommand(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()),
			ConsoleLogger.Instance,
			commandResolver);

		// Act
		// Omitting package-name must flow through as a null package so the command returns the merged schema.
		tool.GetEntitySchemaProperties(new GetEntitySchemaPropertiesArgs(
			EnvironmentName: "dev", SchemaName: "Account", PackageName: null));

		// Assert
		commandResolver.Received(1).Resolve<GetEntitySchemaPropertiesCommand>(Arg.Is<GetEntitySchemaPropertiesOptions>(
			options => options.Environment == "dev" && options.Package == null && options.SchemaName == "Account"));
		columnManager.Received(1).GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(
			options => options.ResolveEffectiveLiveEditing && options.UseProfileCulture));
	}

	[Test]
	[Category("Unit")]
	[Description("Returns structured column properties from the resolved environment-specific command.")]
	public void GetEntitySchemaColumnProperties_Should_Return_Structured_Result() {
		// Arrange
		EntitySchemaColumnPropertiesInfo expectedResult = new(
			"UsrVehicle",
			"UsrPkg",
			"Name",
			"own",
			"Vehicle name",
			"Readable vehicle name",
			"Text",
			true,
			true,
			false,
			true,
			"Const",
			"Vehicle",
			null,
			false,
			false,
			false,
			true,
			true,
			true,
			false,
			false,
			false);
		IRemoteEntitySchemaColumnManager columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		columnManager.GetColumnProperties(Arg.Any<GetEntitySchemaColumnPropertiesOptions>()).Returns(expectedResult);
		GetEntitySchemaColumnPropertiesCommand resolvedCommand = new(columnManager, Substitute.For<ILogger>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetEntitySchemaColumnPropertiesCommand>(Arg.Any<GetEntitySchemaColumnPropertiesOptions>())
			.Returns(resolvedCommand);
		GetEntitySchemaColumnPropertiesTool tool = new(
			new GetEntitySchemaColumnPropertiesCommand(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()),
			ConsoleLogger.Instance,
			commandResolver);

		// Act
		EntitySchemaColumnPropertiesInfo result = tool.GetEntitySchemaColumnProperties(
			new GetEntitySchemaColumnPropertiesArgs("dev", "UsrPkg", "UsrVehicle", "Name"));

		// Assert
		result.Should().BeEquivalentTo(expectedResult,
			because: "the read-only MCP tool should return the structured column snapshot from the resolved command");
		commandResolver.Received(1).Resolve<GetEntitySchemaColumnPropertiesCommand>(
			Arg.Is<GetEntitySchemaColumnPropertiesOptions>(options =>
				options.Environment == "dev"
				&& options.Package == "UsrPkg"
				&& options.SchemaName == "UsrVehicle"
				&& options.ColumnName == "Name"));
	}

	[Test]
	[Category("Unit")]
	[Description("Maps an omitted package to merged column discovery on the resolved environment-specific command.")]
	public void GetEntitySchemaColumnProperties_Should_Allow_Omitted_Package() {
		// Arrange
		IRemoteEntitySchemaColumnManager columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		columnManager.GetColumnProperties(Arg.Any<GetEntitySchemaColumnPropertiesOptions>()).Returns(
			new EntitySchemaColumnPropertiesInfo(
				"Contact", "(merged: all packages)", "UsrStatus", "own", "Status", null, "Lookup",
				false, false, true, null, null, null, "UsrStatus", true, false, null, false, null,
				false, false, false, false));
		GetEntitySchemaColumnPropertiesCommand resolvedCommand = new(columnManager, Substitute.For<ILogger>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetEntitySchemaColumnPropertiesCommand>(Arg.Any<GetEntitySchemaColumnPropertiesOptions>())
			.Returns(resolvedCommand);
		GetEntitySchemaColumnPropertiesTool tool = new(
			new GetEntitySchemaColumnPropertiesCommand(
				Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()),
			ConsoleLogger.Instance,
			commandResolver);

		// Act
		EntitySchemaColumnPropertiesInfo result = tool.GetEntitySchemaColumnProperties(
			new GetEntitySchemaColumnPropertiesArgs("dev", null, "Contact", "UsrStatus"));

		// Assert
		result.PackageName.Should().Be("(merged: all packages)",
			because: "the MCP result should make the merged discovery scope explicit");
		commandResolver.Received(1).Resolve<GetEntitySchemaColumnPropertiesCommand>(
			Arg.Is<GetEntitySchemaColumnPropertiesOptions>(options =>
				options.Environment == "dev"
				&& options.Package == null
				&& options.SchemaName == "Contact"
				&& options.ColumnName == "UsrStatus"));
	}

	[Test]
	[Category("Unit")]
	[Description("Maps create-lookup arguments into BaseLookup create options and registers the lookup after successful creation.")]
	public async Task CreateLookup_Should_Map_Arguments_And_Register_Lookup_On_Success() {
		// Arrange
		FakeCreateEntitySchemaCommand defaultCommand = new();
		FakeCreateEntitySchemaCommand resolvedCommand = new();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(resolvedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(registrationService);
		CreateLookupTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());
		CreateEntitySchemaColumnArgs[] columns = [
			new("UsrSortOrder", "Integer", Localizations("Sort order")) { Cloneable = false }
		];

		// Act
		CommandExecutionResult result = await tool.CreateLookup(new CreateLookupArgs(
			"UsrPkg",
			"UsrOrderStatus",
			Localizations("Order status"),
			"dev",
			columns));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid create-lookup payload should execute through the resolved create-schema command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive mapped lookup creation options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev",
			because: "the requested environment must be preserved");
		resolvedCommand.CapturedOptions.Package.Should().Be("UsrPkg",
			because: "the requested package must be preserved");
		resolvedCommand.CapturedOptions.SchemaName.Should().Be("UsrOrderStatus",
			because: "the requested lookup schema name must be preserved");
		resolvedCommand.CapturedOptions.ParentSchemaName.Should().Be("BaseLookup",
			because: "create-lookup must force BaseLookup inheritance");
		resolvedCommand.CapturedOptions.ExtendParent.Should().BeFalse(
			because: "create-lookup should create a concrete lookup instead of a replacement schema");
		resolvedCommand.CapturedOptions.Title.Should().Be("Order status",
			because: "the internal scalar title should be derived from title-localizations");
		resolvedCommand.CapturedOptions.TitleLocalizations.Should().ContainKey("en-US",
			because: "the canonical en-US localization must be preserved");
		resolvedCommand.CapturedOptions.Columns.Should().NotBeNullOrEmpty(
			because: "custom columns should be serialized into the underlying create-schema options");
		resolvedCommand.CapturedOptions.Columns!.Single().Should().Contain("\"name\":\"UsrSortOrder\"",
			because: "the create-lookup custom column name must be preserved");
		resolvedCommand.CapturedOptions.Columns!.Single().Should().Contain("\"cloneable\":false",
			because: "a caller who switches copying off must get a column that is not copied");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrOrderStatus", "Order status");
	}

	[Test]
	[Category("Unit")]
	[Description("Exposes the expected required and optional JSON fields for create-entity-schema MCP callers.")]
	public void CreateEntitySchemaArgs_Should_Expose_Expected_Json_Contract() {
		// Arrange
		System.Reflection.PropertyInfo environmentProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.EnvironmentName))!;
		System.Reflection.PropertyInfo packageProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.PackageName))!;
		System.Reflection.PropertyInfo schemaProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.SchemaName))!;
		System.Reflection.PropertyInfo titleLocalizationsProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.TitleLocalizations))!;
		System.Reflection.PropertyInfo parentSchemaProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.ParentSchemaName))!;
		System.Reflection.PropertyInfo extendParentProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.ExtendParent))!;
		System.Reflection.PropertyInfo columnsProperty = typeof(CreateEntitySchemaArgs)
			.GetProperty(nameof(CreateEntitySchemaArgs.Columns))!;

		// Act
		string environmentJsonName = environmentProperty.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>()
			.Single()
			.Name;
		string packageJsonName = packageProperty.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>()
			.Single()
			.Name;
		string schemaJsonName = schemaProperty.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>()
			.Single()
			.Name;
		string titleLocalizationsJsonName = titleLocalizationsProperty.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>()
			.Single()
			.Name;
		string parentSchemaJsonName = parentSchemaProperty.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>()
			.Single()
			.Name;
		string extendParentJsonName = extendParentProperty.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>()
			.Single()
			.Name;
		bool columnsHasRequired = columnsProperty.GetCustomAttributes(typeof(RequiredAttribute), false).Any();

		// Assert
		environmentJsonName.Should().Be("environment-name",
			because: "create-entity-schema callers should use the canonical environment selector");
		packageJsonName.Should().Be("package-name",
			because: "create-entity-schema callers should use the canonical package selector");
		schemaJsonName.Should().Be("schema-name",
			because: "create-entity-schema callers should use the canonical schema selector");
		titleLocalizationsJsonName.Should().Be("title-localizations",
			because: "create-entity-schema should require the explicit localization map contract");
		parentSchemaJsonName.Should().Be("parent-schema-name",
			because: "parent schema should stay exposed as an optional extension field");
		extendParentJsonName.Should().Be("extend-parent",
			because: "replacement-schema mode should stay exposed through the canonical boolean field");
		environmentProperty.GetCustomAttributes(typeof(RequiredAttribute), false).Should().NotBeEmpty(
			because: "environment-name is required for remote schema creation");
		packageProperty.GetCustomAttributes(typeof(RequiredAttribute), false).Should().NotBeEmpty(
			because: "package-name is required for remote schema creation");
		schemaProperty.GetCustomAttributes(typeof(RequiredAttribute), false).Should().NotBeEmpty(
			because: "schema-name is required for remote schema creation");
		titleLocalizationsProperty.GetCustomAttributes(typeof(RequiredAttribute), false).Should().NotBeEmpty(
			because: "title-localizations is required for MCP callers");
		columnsHasRequired.Should().BeFalse(
			because: "columns must remain optional so callers can create minimal schemas without custom columns");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps structured batch MCP mutation arguments into update-entity-schema command options.")]
	public async Task UpdateEntitySchema_Should_Map_All_Arguments() {
		// Arrange
		FakeUpdateEntitySchemaCommand defaultCommand = new();
		FakeUpdateEntitySchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(resolvedCommand);
		UpdateEntitySchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = await tool.UpdateEntitySchema(new UpdateEntitySchemaArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			[
				new UpdateEntitySchemaOperationArgs(
					"add",
					"UsrStatus",
					Type: "Lookup",
					TitleLocalizations: Localizations("Status"),
					ReferenceSchemaName: "UsrVehicleStatus",
					IsRequired: true),
				new UpdateEntitySchemaOperationArgs(
					"modify",
					"UsrDueDate",
					TitleLocalizations: Localizations("Due date"),
					DefaultValueSource: "None")
			]));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "the tool should forward a valid batch update through the resolved command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped batch update options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev");
		resolvedCommand.CapturedOptions.Package.Should().Be("UsrPkg");
		resolvedCommand.CapturedOptions.SchemaName.Should().Be("UsrVehicle");
		resolvedCommand.CapturedOptions.Operations.Should().HaveCount(2);
		resolvedCommand.CapturedOptions.Operations!.First().Should().Contain("\"title-localizations\"");
		resolvedCommand.CapturedOptions.Operations!.First().Should().Contain("\"en-US\":\"Status\"");
		resolvedCommand.CapturedOptions.Operations!.Last().Should().Contain("\"default-value-source\":\"None\"");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps lookup-specific optional flags in update-entity-schema batch operations.")]
	public async Task UpdateEntitySchema_Should_Map_Lookup_Optional_Flags() {
		// Arrange
		FakeUpdateEntitySchemaCommand defaultCommand = new();
		FakeUpdateEntitySchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(resolvedCommand);
		UpdateEntitySchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = await tool.UpdateEntitySchema(new UpdateEntitySchemaArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			[
				new UpdateEntitySchemaOperationArgs(
					"add",
					"UsrOwner",
					Type: "Lookup",
					TitleLocalizations: Localizations("Owner"),
					ReferenceSchemaName: "Contact",
					SimpleLookup: true,
					Cascade: true,
					DoNotControlIntegrity: true)
			]));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "lookup-specific optional flags should be accepted in batch update operations");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved batch command should receive the serialized operations");
		resolvedCommand.CapturedOptions!.Operations.Should().NotBeNullOrEmpty(
			because: "the lookup add operation should be serialized for the underlying command");
		string operation = resolvedCommand.CapturedOptions.Operations!.Single();
		operation.Should().Contain("\"simple-lookup\":true",
			because: "simple-lookup must survive MCP batch serialization");
		operation.Should().Contain("\"cascade\":true",
			because: "cascade must survive MCP batch serialization");
		operation.Should().Contain("\"do-not-control-integrity\":true",
			because: "do-not-control-integrity must survive MCP batch serialization");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes the usage-type field in update-entity-schema batch operations so the batch command can apply it.")]
	public async Task UpdateEntitySchema_Should_Serialize_UsageType() {
		// Arrange
		FakeUpdateEntitySchemaCommand defaultCommand = new();
		FakeUpdateEntitySchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(resolvedCommand);
		UpdateEntitySchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = await tool.UpdateEntitySchema(new UpdateEntitySchemaArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			[
				new UpdateEntitySchemaOperationArgs("modify", "UsrStatus") { UsageType = "Advanced" }
			]));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a batch operation carrying usage-type should be accepted");
		string operation = resolvedCommand.CapturedOptions!.Operations!.Single();
		operation.Should().Contain("\"usage-type\":\"Advanced\"",
			because: "usage-type must survive MCP batch serialization so the batch command can apply it");
	}

	[Test]
	[Category("Unit")]
	[Description("Preserves add, modify, and remove operations in order when update-entity-schema serializes the batch payload.")]
	public async Task UpdateEntitySchema_Should_Preserve_Mixed_Operation_Order() {
		// Arrange
		FakeUpdateEntitySchemaCommand defaultCommand = new();
		FakeUpdateEntitySchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(resolvedCommand);
		UpdateEntitySchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = await tool.UpdateEntitySchema(new UpdateEntitySchemaArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			[
				new UpdateEntitySchemaOperationArgs("add", "UsrStatus", Type: "Text", TitleLocalizations: Localizations("Status")),
				new UpdateEntitySchemaOperationArgs("modify", "UsrName", Indexed: true),
				new UpdateEntitySchemaOperationArgs("remove", "UsrLegacy")
			]));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "a valid mixed batch should still execute through the resolved command");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the serialized mixed batch");
		string[] serializedOperations = resolvedCommand.CapturedOptions!.Operations!.ToArray();
		serializedOperations.Should().HaveCount(3,
			because: "all requested operations should be serialized");
		serializedOperations[0].Should().Contain("\"action\":\"add\"")
			.And.Contain("\"column-name\":\"UsrStatus\"",
				because: "the first serialized operation should preserve the add payload");
		serializedOperations[1].Should().Contain("\"action\":\"modify\"")
			.And.Contain("\"column-name\":\"UsrName\"",
				because: "the second serialized operation should preserve the modify payload");
		serializedOperations[2].Should().Contain("\"action\":\"remove\"")
			.And.Contain("\"column-name\":\"UsrLegacy\"",
				because: "the third serialized operation should preserve the remove payload");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps structured MCP mutation arguments into modify-entity-schema-column command options.")]
	public void ModifyEntitySchemaColumn_Should_Map_All_Arguments() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"modify",
			"Name",
			NewName: "DisplayName",
			Type: "Text",
			TitleLocalizations: Localizations("Vehicle name", "Назва транспорту"),
			DescriptionLocalizations: Localizations("Readable vehicle name"),
			ReferenceSchemaName: "Contact",
			IsRequired: true,
			Indexed: true,
			Cloneable: false,
			TrackChanges: true,
			DefaultValueSource: "Const",
			DefaultValue: "Vehicle",
			MultilineText: true,
			LocalizableText: true,
			AccentInsensitive: true,
			Masked: false,
			FormatValidated: false,
			UseSeconds: false,
			SimpleLookup: false,
			Cascade: false,
			DoNotControlIntegrity: false));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "the tool should forward a valid modify request through the resolved command");
		defaultCommand.CapturedOptions.Should().BeNull(
			because: "the environment-aware tool should execute the resolved command instance");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped mutation options");
		resolvedCommand.CapturedOptions!.Environment.Should().Be("dev",
			because: "the requested environment must be preserved");
		resolvedCommand.CapturedOptions.Package.Should().Be("UsrPkg",
			because: "the package name must be preserved");
		resolvedCommand.CapturedOptions.SchemaName.Should().Be("UsrVehicle",
			because: "the schema name must be preserved");
		resolvedCommand.CapturedOptions.Action.Should().Be("modify",
			because: "the requested mutation action must be preserved");
		resolvedCommand.CapturedOptions.ColumnName.Should().Be("Name",
			because: "the target column name must be preserved");
		resolvedCommand.CapturedOptions.NewName.Should().Be("DisplayName",
			because: "rename options should be mapped");
		resolvedCommand.CapturedOptions.TitleLocalizations.Should().BeEquivalentTo(Localizations("Vehicle name", "Назва транспорту"));
		resolvedCommand.CapturedOptions.DescriptionLocalizations.Should().BeEquivalentTo(Localizations("Readable vehicle name"));
		resolvedCommand.CapturedOptions.ReferenceSchemaName.Should().Be("Contact",
			because: "lookup reference changes should be mapped");
		resolvedCommand.CapturedOptions.Required.Should().BeTrue(
			because: "nullable boolean mutation flags should be mapped");
		resolvedCommand.CapturedOptions.DefaultValueSource.Should().Be("Const",
			because: "default-value-source should be mapped for mutation flows that need explicit clearing or const defaults");
		resolvedCommand.CapturedOptions.LocalizableText.Should().BeTrue(
			because: "text-specific options should be mapped");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps the usage-type MCP argument onto modify-entity-schema-column command options.")]
	public void ModifyEntitySchemaColumn_Should_Map_UsageType() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(
			new ModifyEntitySchemaColumnArgs("dev", "UsrPkg", "UsrVehicle", "modify", "Name") {
				UsageType = "Advanced"
			});

		// Assert
		result.ExitCode.Should().Be(0, because: "a usage-type-only modify is a valid mutation request");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive the mapped mutation options");
		resolvedCommand.CapturedOptions!.UsageType.Should().Be("Advanced",
			because: "the MCP usage-type argument must be forwarded to the command options unchanged");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps structured default-value-config MCP mutation arguments into modify-entity-schema-column command options.")]
	public void ModifyEntitySchemaColumn_Should_Map_DefaultValueConfig() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"modify",
			"UsrStartDate") {
			DefaultValueConfig = new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "CurrentDateTime"
			}
		});

		// Assert
		result.ExitCode.Should().Be(0, because: "structured default-value-config should be a valid MCP mutation payload");
		resolvedCommand.CapturedOptions!.DefaultValueConfig.Should().NotBeNull(
			because: "the resolved command should receive the structured default value config");
		resolvedCommand.CapturedOptions.DefaultValueConfig!.Source.Should().Be("SystemValue",
			because: "the source should be preserved through tool mapping");
		resolvedCommand.CapturedOptions.DefaultValueConfig.ValueSource.Should().Be("CurrentDateTime",
			because: "the value-source should be preserved through tool mapping");
		resolvedCommand.CapturedOptions.DefaultValueSource.Should().BeNull(
			because: "structured default configs should not be flattened into legacy shorthand fields");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps lookup-specific optional flags for modify-entity-schema-column add flows.")]
	public void ModifyEntitySchemaColumn_Should_Map_Lookup_Optional_Flags() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"add",
			"UsrOwner",
			Type: "Lookup",
			TitleLocalizations: Localizations("Owner"),
			ReferenceSchemaName: "Contact",
			SimpleLookup: true,
			Cascade: true,
			DoNotControlIntegrity: true));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "lookup-specific optional flags should be accepted for single-column add flows");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved mutation command should receive mapped lookup options");
		resolvedCommand.CapturedOptions!.ReferenceSchemaName.Should().Be("Contact",
			because: "lookup add flows must preserve the reference schema");
		resolvedCommand.CapturedOptions.SimpleLookup.Should().BeTrue(
			because: "simple-lookup must be preserved for lookup add flows");
		resolvedCommand.CapturedOptions.Cascade.Should().BeTrue(
			because: "cascade must be preserved for lookup add flows");
		resolvedCommand.CapturedOptions.DoNotControlIntegrity.Should().BeTrue(
			because: "do-not-control-integrity must be preserved for lookup add flows");
	}

	[Test]
	[Category("Unit")]
	[Description("Preserves omitted optional mutation flags as null so modify-entity-schema-column does not force defaults that were not requested.")]
	public void ModifyEntitySchemaColumn_Should_Keep_Omitted_Optional_Flags_As_Null() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"modify",
			"Name"));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "minimal valid modify calls should still execute through the resolved command");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive mapped mutation options");
		resolvedCommand.CapturedOptions!.Indexed.Should().BeNull(
			because: "omitted indexed should stay unspecified instead of forcing a default");
		resolvedCommand.CapturedOptions.SimpleLookup.Should().BeNull(
			because: "omitted simple-lookup should stay unspecified instead of forcing a default");
		resolvedCommand.CapturedOptions.Cascade.Should().BeNull(
			because: "omitted cascade should stay unspecified instead of forcing a default");
		resolvedCommand.CapturedOptions.DoNotControlIntegrity.Should().BeNull(
			because: "omitted do-not-control-integrity should stay unspecified instead of forcing a default");
	}

	[Test]
	[Category("Unit")]
	[Description("Derives the internal scalar title from MCP title-localizations and passes provided localizations through as-is without synthesizing additional cultures.")]
	public void ModifyEntitySchemaColumn_Should_Derive_Title_From_TitleLocalizations_Without_CultureSynthesis() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"modify",
			"Name",
			TitleLocalizations: Localizations("Vehicle name")));

		// Assert
		result.ExitCode.Should().Be(0,
			because: "localized MCP mutation payloads should still map to validator-safe internal options");
		resolvedCommand.CapturedOptions.Should().NotBeNull(
			because: "the resolved command should receive mapped mutation options");
		resolvedCommand.CapturedOptions!.Title.Should().Be("Vehicle name",
			because: "Clio should derive the internal scalar title from title-localizations");
		resolvedCommand.CapturedOptions.TitleLocalizations.Should().ContainKey("en-US",
			because: "the canonical en-US title localization must be preserved");
		resolvedCommand.CapturedOptions.TitleLocalizations.Should().HaveCount(1,
			because: "Clio must not synthesize additional culture localizations beyond what was explicitly provided");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects legacy scalar title and description fields on the MCP mutation surface.")]
	public void ModifyEntitySchemaColumn_Should_Reject_Legacy_Localization_Fields() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"modify",
			"Name",
			TitleLocalizations: Localizations("Vehicle name"),
			DescriptionLocalizations: Localizations("Readable vehicle name")) {
			LegacyTitle = "Vehicle name",
			LegacyDescription = "Readable vehicle name"
		});

		// Assert
		result.ExitCode.Should().Be(1);
		result.Output.Should().Contain(message =>
				message.Value != null && message.Value.ToString().Contains("legacy 'title'", System.StringComparison.Ordinal),
			because: "the tool should force callers onto the explicit localization contract");
		resolvedCommand.CapturedOptions.Should().BeNull();
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects localization maps on remove actions because remove must not carry property updates.")]
	public void ModifyEntitySchemaColumn_Should_Reject_Remove_With_Localization_Fields() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"remove",
			"Name",
			TitleLocalizations: Localizations("Vehicle name")));

		// Assert
		result.ExitCode.Should().Be(1);
		result.Output.Should().Contain(message =>
				message.Value != null && message.Value.ToString().Contains("action is 'remove'", System.StringComparison.Ordinal),
			because: "remove must reject localization-map fields");
		resolvedCommand.CapturedOptions.Should().BeNull();
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects description-localizations payloads that omit en-US.")]
	public void ModifyEntitySchemaColumn_Should_Reject_Description_Localizations_Without_EnUs() {
		// Arrange
		FakeModifyEntitySchemaColumnCommand defaultCommand = new();
		FakeModifyEntitySchemaColumnCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<ModifyEntitySchemaColumnCommand>(Arg.Any<ModifyEntitySchemaColumnOptions>())
			.Returns(resolvedCommand);
		ModifyEntitySchemaColumnTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver, new OptionSuggestionService());

		// Act
		CommandExecutionResult result = tool.ModifyEntitySchemaColumn(new ModifyEntitySchemaColumnArgs(
			"dev",
			"UsrPkg",
			"UsrVehicle",
			"modify",
			"Name",
			DescriptionLocalizations: new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase) {
				["uk-UA"] = "Опис"
			}));

		// Assert
		result.ExitCode.Should().Be(1);
		result.Output.Should().Contain(message =>
				message.Value != null && message.Value.ToString().Contains("en-US", System.StringComparison.Ordinal),
			because: "optional localization maps still require the canonical en-US value");
		resolvedCommand.CapturedOptions.Should().BeNull();
	}

	[Test]
	[Category("Unit")]
	[Description("Marks the entity schema read tools as read-only and the mutating tools as destructive.")]
	[TestCase(typeof(CreateEntitySchemaTool), nameof(CreateEntitySchemaTool.CreateEntitySchema), false, true)]
	[TestCase(typeof(CreateLookupTool), nameof(CreateLookupTool.CreateLookup), false, true)]
	[TestCase(typeof(UpdateEntitySchemaTool), nameof(UpdateEntitySchemaTool.UpdateEntitySchema), false, true)]
	[TestCase(typeof(GetEntitySchemaPropertiesTool), nameof(GetEntitySchemaPropertiesTool.GetEntitySchemaProperties), true, false)]
	[TestCase(typeof(GetEntitySchemaColumnPropertiesTool), nameof(GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnProperties), true, false)]
	[TestCase(typeof(ModifyEntitySchemaColumnTool), nameof(ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumn), false, true)]
	public void EntitySchemaTools_Should_Advertise_Safety_Metadata(
		System.Type toolType,
		string methodName,
		bool readOnly,
		bool destructive) {
		// Arrange
		System.Reflection.MethodInfo method = toolType.GetMethod(methodName)!;
		McpServerToolAttribute attribute = method
			.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false)
			.Cast<McpServerToolAttribute>()
			.Single();

		// Act
		bool actualReadOnly = attribute.ReadOnly;
		bool actualDestructive = attribute.Destructive;

		// Assert
		actualReadOnly.Should().Be(readOnly,
			because: "the tool metadata should distinguish read-only and mutating entity schema operations");
		actualDestructive.Should().Be(destructive,
			because: "the tool metadata should warn clients before mutating remote schema state");
	}

	[Test]
	[Category("Unit")]
	[Description("Prompt guidance for entity schema tools references the exact production tool names and argument shapes.")]
	public void EntitySchemaPrompt_Should_Reference_Production_Tool_Names() {
		// Arrange

		// Act
		string createPrompt = EntitySchemaPrompt.CreateEntitySchema("UsrPkg", "UsrVehicle", "Vehicle", "dev");
		string lookupPrompt = EntitySchemaPrompt.CreateLookup("UsrPkg", "UsrOrderStatus", "Order status", "dev");
		string updatePrompt = EntitySchemaPrompt.UpdateEntitySchema("UsrPkg", "UsrVehicle", "dev");
		string schemaPrompt = EntitySchemaPrompt.GetEntitySchemaProperties("UsrVehicle", "dev", "UsrPkg");
		string columnPrompt = EntitySchemaPrompt.GetEntitySchemaColumnProperties("UsrPkg", "UsrVehicle", "Name", "dev");
		string modifyPrompt = EntitySchemaPrompt.ModifyEntitySchemaColumn("UsrPkg", "UsrVehicle", "modify", "Name", "dev");

		// Assert
		createPrompt.Should().Contain(CreateEntitySchemaTool.CreateEntitySchemaToolName,
			because: "create prompt guidance should reference the exact production tool name");
		createPrompt.Should().Contain("canonical clio MCP",
			because: "create prompt guidance should position the tool inside the neutral clio MCP contract instead of ADAC framing");
		createPrompt.Should().NotContain("ADAC",
			because: "create prompt guidance should no longer describe the entity-schema surface as ADAC-specific");
		lookupPrompt.Should().Contain(CreateLookupTool.CreateLookupToolName,
			because: "lookup prompt guidance should reference the exact production tool name");
		lookupPrompt.Should().Contain("Lookups",
			because: "lookup prompt guidance should mention automatic registration in the standard Lookups section");
		lookupPrompt.Should().Contain(GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
			because: "lookup prompt guidance should direct callers to the canonical post-create verification path");
		lookupPrompt.Should().Contain("`Name`",
			because: "lookup prompt guidance should explain the inherited display-field contract for BaseLookup");
		lookupPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "lookup prompt guidance should point callers to the MCP-owned modeling guide through the guidance tool");
		lookupPrompt.Should().Contain("app-modeling",
			because: "lookup prompt guidance should identify the exact guidance name callers must pass to the guidance tool");
		updatePrompt.Should().Contain(UpdateEntitySchemaTool.UpdateEntitySchemaToolName,
			because: "batch update prompt guidance should reference the exact production tool name");
		updatePrompt.Should().Contain("title-localizations",
			because: "batch update prompt guidance should instruct callers to use localization maps");
		updatePrompt.Should().Contain("schema default",
			because: "batch update prompt guidance should explain that seed rows do not define defaults");
		updatePrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "batch update prompt guidance should point callers to the dedicated maintenance guide for existing-app edits");
		updatePrompt.Should().Contain("get-entity-schema-properties",
			because: "batch update prompt guidance should tell callers to inspect the current schema before mutating it");
		updatePrompt.Should().Contain("modify-entity-schema-column",
			because: "batch update prompt guidance should distinguish single-column edits from batch schema updates");
		schemaPrompt.Should().Contain(GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
			because: "schema-read prompt guidance should reference the exact production tool name");
		schemaPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "schema-read prompt guidance should point callers to the existing-app maintenance guide through the guidance tool");
		schemaPrompt.Should().Contain("read step before `modify-entity-schema-column` or `sync-schemas`",
			because: "schema-read prompt guidance should describe the canonical inspect step before mutation");
		schemaPrompt.Should().Contain("MERGED/EFFECTIVE",
			because: "schema-read prompt guidance should steer callers to the merged all-packages view for column discovery");
		schemaPrompt.Should().Contain("does NOT prove a",
			because: "schema-read prompt guidance must warn that an empty single-package read is not proof a column is absent");
		columnPrompt.Should().Contain(GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
			because: "column-read prompt guidance should reference the exact production tool name");
		columnPrompt.Should().Contain("MERGED/EFFECTIVE",
			because: "column-read prompt guidance should explain the package-free discovery mode");
		columnPrompt.Should().Contain("null rather than false",
			because: "column-read prompt guidance should preserve unknown metadata in merged mode");
		columnPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "column-read prompt guidance should point callers to the existing-app maintenance guide through the guidance tool");
		columnPrompt.Should().Contain("before and after `modify-entity-schema-column`",
			because: "column-read prompt guidance should describe the canonical verification pattern for single-column edits");
		createPrompt.Should().Contain("`override: true`",
			because: "create prompt guidance should describe the column form that redirects an inherited lookup");
		updatePrompt.Should().Contain("on an inherited Lookup its",
			because: "batch update prompt guidance should allow redirecting an inherited lookup");
		updatePrompt.Should().NotContain("override ONLY",
			because: "batch update prompt guidance must not forbid the inherited lookup redirect");
		modifyPrompt.Should().Contain("on an inherited Lookup its",
			because: "modify prompt guidance should allow redirecting an inherited lookup");
		modifyPrompt.Should().NotContain("override ONLY",
			because: "modify prompt guidance must not forbid the inherited lookup redirect");
		modifyPrompt.Should().Contain(ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
			because: "modify prompt guidance should reference the exact production tool name");
		modifyPrompt.Should().Contain("description-localizations",
			because: "modify prompt guidance should instruct callers to use localization maps");
		modifyPrompt.Should().Contain("type",
			because: "mutation prompt guidance should remind callers about action-specific options");
		modifyPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "modify prompt guidance should point callers to the existing-app maintenance guide through the guidance tool");
		modifyPrompt.Should().Contain(GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
			because: "modify prompt guidance should tell callers to inspect current column metadata before mutating it");
	}

	[Test]
	[Category("Unit")]
	[Description("The column-properties MCP prompt keeps packageName optional so callers can request merged discovery.")]
	public void ColumnPropertiesPrompt_Should_Keep_PackageName_Optional() {
		// Arrange
		System.Reflection.ParameterInfo packageParameter = typeof(EntitySchemaPrompt)
			.GetMethod(nameof(EntitySchemaPrompt.GetEntitySchemaColumnPropertiesPrompt))!
			.GetParameters()
			.Single(parameter => parameter.Name == "packageName");

		// Act
		bool isRequired = packageParameter.GetCustomAttributes(typeof(RequiredAttribute), inherit: false).Any();
		object? defaultValue = packageParameter.DefaultValue;

		// Assert
		isRequired.Should().BeFalse(
			because: "omitting packageName is the supported merged entity-schema discovery contract");
		defaultValue.Should().BeNull(
			because: "the prompt should naturally select merged discovery when packageName is omitted");
	}

	[Test]
	[Category("Unit")]
	[Description("Deserializes package-free column-property arguments after adding the merged convenience constructor.")]
	public void ColumnPropertiesArgs_Should_Deserialize_Without_PackageName() {
		// Arrange
		const string json = """
			{"environment-name":"dev","schema-name":"Contact","column-name":"Name"}
			""";

		// Act
		GetEntitySchemaColumnPropertiesArgs? args = System.Text.Json.JsonSerializer
			.Deserialize<GetEntitySchemaColumnPropertiesArgs>(json);

		// Assert
		args.Should().NotBeNull(
			because: "MCP dispatch must deserialize the package-free merged-discovery payload");
		args!.PackageName.Should().BeNull(
			because: "an omitted package-name must remain null and select merged discovery");
		args.SchemaName.Should().Be("Contact",
			because: "JSON constructor selection must preserve named MCP arguments");
	}

	[Test]
	[Category("Unit")]
	[Description("MCP argument descriptions and prompts advertise Binary, Blob, SecureText, and Email aliases plus binary default restrictions.")]
	public void EntitySchemaMcpContract_Should_Advertise_Type_Aliases_And_Default_Restrictions() {
		// Arrange
		string createTypeDescription = typeof(CreateEntitySchemaColumnArgs)
			.GetProperty(nameof(CreateEntitySchemaColumnArgs.Type))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single()
			.Description;
		string createDefaultSourceDescription = typeof(CreateEntitySchemaColumnArgs)
			.GetProperty(nameof(CreateEntitySchemaColumnArgs.DefaultValueSource))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single()
			.Description;
		string modifyTypeDescription = typeof(ColumnModificationArgsBase)
			.GetProperty(nameof(ColumnModificationArgsBase.Type))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single()
			.Description;
		string modifyDefaultDescription = typeof(ColumnModificationArgsBase)
			.GetProperty(nameof(ColumnModificationArgsBase.DefaultValue))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single()
			.Description;

		// Act
		string createPrompt = EntitySchemaPrompt.CreateEntitySchema("UsrPkg", "UsrVehicle", "Vehicle", "dev");
		string updatePrompt = EntitySchemaPrompt.UpdateEntitySchema("UsrPkg", "UsrVehicle", "dev");
		string modifyPrompt = EntitySchemaPrompt.ModifyEntitySchemaColumn("UsrPkg", "UsrVehicle", "add", "Payload", "dev");

		// Assert
		createTypeDescription.Should().Contain("Binary",
			because: "create MCP input descriptions should list supported binary-like column types");
		createTypeDescription.Should().Contain("Image",
			because: "create MCP input descriptions should list supported image column types");
		createTypeDescription.Should().Contain("File",
			because: "create MCP input descriptions should list supported file column types");
		createTypeDescription.Should().Contain("Blob",
			because: "create MCP input descriptions should advertise the Binary compatibility alias");
		createTypeDescription.Should().Contain("Email",
			because: "create MCP input descriptions should advertise the dedicated Email data type");
		createTypeDescription.Should().Contain("EmailAddress",
			because: "create MCP input descriptions should advertise the supported Email aliases");
		createDefaultSourceDescription.Should().Contain("do not support Const",
			because: "create MCP input descriptions should explain binary-like default restrictions");
		createDefaultSourceDescription.Should().Contain("default-value-config",
			because: "create MCP input descriptions should direct callers to the structured default value contract");
		modifyTypeDescription.Should().Contain("Binary",
			because: "mutation MCP input descriptions should list supported binary-like column types");
		modifyTypeDescription.Should().Contain("Blob",
			because: "mutation MCP input descriptions should advertise the Binary compatibility alias");
		modifyTypeDescription.Should().Contain("EmailAddress",
			because: "mutation MCP input descriptions should advertise the supported Email aliases");
		modifyDefaultDescription.Should().Contain("do not support constant defaults",
			because: "mutation MCP input descriptions should explain binary-like default restrictions");
		createPrompt.Should().Contain("Blob",
			because: "create prompt guidance should advertise the Binary compatibility alias");
		createPrompt.Should().Contain("Email",
			because: "create prompt guidance should advertise the dedicated Email data type");
		createPrompt.Should().Contain("EmailAddress",
			because: "create prompt guidance should advertise the supported Email aliases");
		createPrompt.Should().Contain("default-value-config",
			because: "create prompt guidance should advertise the structured default value contract");
		updatePrompt.Should().Contain("Binary",
			because: "update prompt guidance should advertise binary-like column support");
		updatePrompt.Should().Contain("default-value-config",
			because: "update prompt guidance should advertise the structured default value contract");
		updatePrompt.Should().Contain("EmailAddress",
			because: "update prompt guidance should advertise the supported Email aliases");
		updatePrompt.Should().Contain("default-value-source=Const",
			because: "update prompt guidance should still explain unsupported legacy binary default usage");
		updatePrompt.Should().Contain("sync-schemas",
			because: "update prompt guidance should steer multi-step schema workflows toward the composite MCP tool");
		modifyPrompt.Should().Contain("File",
			because: "modify prompt guidance should advertise file column support");
		modifyPrompt.Should().Contain("default-value-config",
			because: "modify prompt guidance should advertise the structured default value contract");
		modifyPrompt.Should().Contain("EmailAddress",
			because: "modify prompt guidance should advertise the supported Email aliases");
	}

	private sealed class FakeModifyEntitySchemaColumnCommand : ModifyEntitySchemaColumnCommand {
		public ModifyEntitySchemaColumnOptions CapturedOptions { get; private set; }

		public FakeModifyEntitySchemaColumnCommand()
			: base(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(ModifyEntitySchemaColumnOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private sealed class FakeCreateEntitySchemaCommand : CreateEntitySchemaCommand {
		public CreateEntitySchemaOptions CapturedOptions { get; private set; }

		public FakeCreateEntitySchemaCommand()
			: base(Substitute.For<IRemoteEntitySchemaCreator>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(CreateEntitySchemaOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private sealed class FakeUpdateEntitySchemaCommand : UpdateEntitySchemaCommand {
		public UpdateEntitySchemaOptions CapturedOptions { get; private set; }

		public FakeUpdateEntitySchemaCommand()
			: base(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>(), Substitute.For<Clio.Common.IOptionSuggestionService>(), Substitute.For<Clio.Common.IFileSystem>()) {
		}

		public override int Execute(UpdateEntitySchemaOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private sealed class FakeSetEntitySchemaPropertiesCommand : SetEntitySchemaPropertiesCommand {
		public SetEntitySchemaPropertiesOptions CapturedOptions { get; private set; }

		public FakeSetEntitySchemaPropertiesCommand()
			: base(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()) {
		}

		public override int Execute(SetEntitySchemaPropertiesOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}

	private static Dictionary<string, string> Localizations(string enUs, string? ukUa = null) {
		Dictionary<string, string> result = new(System.StringComparer.OrdinalIgnoreCase) {
			["en-US"] = enUs
		};
		if (!string.IsNullOrWhiteSpace(ukUa)) {
			result["uk-UA"] = ukUa;
		}
		return result;
	}

	private sealed class CultureScope : IDisposable {
		private readonly CultureInfo _originalCurrentCulture;
		private readonly CultureInfo _originalCurrentUiCulture;

		public CultureScope(string cultureName) {
			_originalCurrentCulture = CultureInfo.CurrentCulture;
			_originalCurrentUiCulture = CultureInfo.CurrentUICulture;
			CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
			CultureInfo.CurrentCulture = culture;
			CultureInfo.CurrentUICulture = culture;
		}

		public void Dispose() {
			CultureInfo.CurrentCulture = _originalCurrentCulture;
			CultureInfo.CurrentUICulture = _originalCurrentUiCulture;
		}
	}
}
