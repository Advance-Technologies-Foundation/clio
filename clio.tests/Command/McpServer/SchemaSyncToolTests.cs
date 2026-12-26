using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using ConsoleTables;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class SchemaSyncToolTests {

	[Test]
	[Category("Unit")]
	[Description("Advertises a stable MCP tool name for sync-schemas")]
	public async Task SchemaSyncTool_Should_Advertise_Stable_Tool_Name() {
		// Arrange

		// Act
		string toolName = SchemaSyncTool.ToolName;

		// Assert
		toolName.Should().Be("sync-schemas",
			because: "the sync-schemas MCP tool identifier must remain stable for callers");
	}

	[Test]
	[Category("Unit")]
	[Description("Marks sync-schemas as destructive and not read-only")]
	public async Task SchemaSyncTool_Should_Advertise_Safety_Metadata() {
		// Arrange
		var method = typeof(SchemaSyncTool).GetMethod(nameof(SchemaSyncTool.SchemaSync))!;
		var attribute = method
			.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false)
			.Cast<ModelContextProtocol.Server.McpServerToolAttribute>()
			.Single();

		// Act
		bool readOnly = attribute.ReadOnly;
		bool destructive = attribute.Destructive;

		// Assert
		readOnly.Should().BeFalse(
			because: "sync-schemas mutates remote schemas and should not be marked read-only");
		destructive.Should().BeTrue(
			because: "sync-schemas creates and modifies remote schemas and should warn clients");
	}

	[Test]
	[Category("Unit")]
	[Description("Routes batched virtual entity creation callers to the canonical virtual-entities guidance at the decision point.")]
	public void SchemaSyncTool_ShouldRouteToVirtualEntitiesGuidance_WhenVirtualSchemaIsConsidered() {
		// Arrange
		System.Reflection.MethodInfo method = typeof(SchemaSyncTool)
			.GetMethod(nameof(SchemaSyncTool.SchemaSync))!;

		// Act
		string description = method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;

		// Assert
		description.Should().Contain("get-guidance with name virtual-entities",
			because: "batched is-virtual operations must expose the canonical lifecycle and safety guide");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("TC-U-31: guards that the sync-schemas tool description states whole-batch verbatim re-run safety, that already-applied ops replay as already-satisfied/reconciled, and that a hand-composed catch-up batch is forbidden, so the shipped re-run-safety contract cannot silently regress.")]
	public void SchemaSyncTool_ShouldDocumentReRunSafetyAndForbidHandComposedCatchUp_WhenBatchIsReSubmitted() {
		// Arrange
		System.Reflection.MethodInfo method = typeof(SchemaSyncTool)
			.GetMethod(nameof(SchemaSyncTool.SchemaSync))!;

		// Act
		string description = method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single().Description;

		// Assert
		description.Should().Contain("re-submit the whole batch verbatim",
			because: "the tool contract must tell callers a whole-batch verbatim re-submit is the safe recovery path");
		description.Should().Contain("replay as already-satisfied/reconciled",
			because: "the tool contract must state that already-applied schema operations replay convergently with no duplicate mutation");
		description.Should().Contain("do NOT hand-compose a batch of only the remaining operations",
			because: "the tool contract must forbid a hand-composed catch-up batch of only the remaining operations");
		description.Should().Contain("Whole-batch verbatim replay is safe for the convergent SCHEMA operations only",
			because: "the whole-batch re-run safety must be explicitly scoped to schema operations so it does not overstate replay safety when seed data is present");
		description.Should().Contain("seed-data is NOT replay-safe",
			because: "the tool contract must warn that seed-data is not replay-safe and steer callers to resume-plan.operations");
	}

	[Test]
	[Category("Unit")]
	[Description("A failed operation carries the site's answer to it as site-response on its own result")]
	public async Task SchemaSync_ShouldCarryTheSiteResponse_OnTheFailedOperation() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(new SiteRefusingCreateEntitySchemaCommand(exitCode: 1));
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse();
		response.Results[0].SiteResponse.Should().BeEquivalentTo(new SiteResponse(200, "Schema exists",
			"SchemaDesignerException", SiteResponse.JsonBody),
			because: "each failed operation reports what the site answered to it");
		System.Text.Json.JsonSerializer.Serialize(response).Should().Contain("\"site-response\":{\"status\":200");
	}

	[Test]
	[Category("Unit")]
	[Description("An operation that succeeded after a refusal it recovered from carries no site response")]
	public async Task SchemaSync_ShouldCarryNoSiteResponse_OnASucceededOperation() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(new SiteRefusingCreateEntitySchemaCommand(exitCode: 0));
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue();
		response.Results[0].SiteResponse.Should().BeNull();
	}

	[Test]
	[Category("Unit")]
	[Description("Routes create-lookup operation through CreateEntitySchemaCommand with BaseLookup parent")]
	public async Task SchemaSync_CreateLookup_Should_Route_Through_CreateEntitySchemaCommand() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a create-lookup with exit code 0 should succeed");
		response.Results.Should().HaveCount(1,
			because: "one create-lookup operation was requested");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "sync-schemas results should expose the canonical type field");
		fakeCreateCommand.CapturedOptions.Should().NotBeNull(
			because: "the tool should forward the operation to CreateEntitySchemaCommand");
		fakeCreateCommand.CapturedOptions!.Package.Should().Be("UsrPkg",
			because: "the package name should be forwarded from the batch args");
		fakeCreateCommand.CapturedOptions.SchemaName.Should().Be("UsrTodoStatus",
			because: "the schema name should come from the operation");
		fakeCreateCommand.CapturedOptions.ParentSchemaName.Should().Be("BaseLookup",
			because: "create-lookup must always inherit from BaseLookup");
		fakeCreateCommand.CapturedOptions.Environment.Should().Be("dev",
			because: "the environment should be forwarded from the batch args");
		fakeCreateCommand.CapturedOptions.IsVirtual.Should().BeFalse(
			because: "lookup schemas remain persistent even if the virtual property is absent");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-20579: the seed-data result of a create-lookup with seed-rows lists every row with its index, its id and created or skipped-existing, and keeps the 'Created row:' messages as they were.")]
	public async Task SchemaSync_SeedRows_Should_Return_Rows_With_Ids_By_Index() {
		// Arrange
		const string NewId = "11111111-1111-1111-1111-111111111111";
		const string OpenId = "22222222-2222-2222-2222-222222222222";
		const string DoneId = "33333333-3333-3333-3333-333333333333";
		TestLogger logger = new();
		IDataBindingDbService seedService = Substitute.For<IDataBindingDbService>();
		seedService.CreateBinding(Arg.Any<CreateDataBindingDbOptions>()).Returns(new DataBindingResult(
			"UsrTodoStatus",
			[
				new DataBindingCreatedRow(NewId, new Dictionary<string, string?> { ["Name"] = "New" }, Index: 0),
				new DataBindingCreatedRow(DoneId, new Dictionary<string, string?> { ["Name"] = "Done" }, Index: 2)
			],
			[
				new DataBindingCreatedRow(OpenId, new Dictionary<string, string?> { ["Name"] = "Open", ["Id"] = OpenId },
					DataBindingCreatedRow.MatchedByName, Index: 1)
			],
			[]));
		IToolCommandResolver commandResolver = SeedResolver(new CreateDataBindingDbCommand(seedService, logger));
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence());

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(SeedArgs("New", "Open", "Done"));
		JsonElement seedResult = JsonSerializer.SerializeToElement(response.Results[1], BindingsModule.CreateMcpSerializerOptions());

		// Assert
		response.Success.Should().BeTrue(because: "the create and the seed succeeded");
		seedResult.GetProperty("rows").GetRawText().Should().Be(
			$$"""[{"index":0,"id":"{{NewId}}","outcome":"created"},{"index":1,"id":"{{OpenId}}","outcome":"skipped-existing"},{"index":2,"id":"{{DoneId}}","outcome":"created"}]""",
			because: "each requested row is joined to its record id by its position in seed-rows, not by parsing text");
		GetMessageValues(response.Results[1]).Should().Contain($"Created row: {NewId} (Name=New)",
			because: "the message text stays as it was for callers that still read it");
		JsonSerializer.SerializeToElement(response.Results[0], BindingsModule.CreateMcpSerializerOptions()).TryGetProperty("rows", out _).Should().BeFalse(
			because: "only a seed-data result carries rows");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-20579: when the seed fails without reporting its rows, every requested row is listed as failed with no id.")]
	public async Task SchemaSync_SeedRows_Should_Return_Failed_Rows_When_Seed_Fails() {
		// Arrange
		TestLogger logger = new();
		IDataBindingDbService seedService = Substitute.For<IDataBindingDbService>();
		seedService.CreateBinding(Arg.Any<CreateDataBindingDbOptions>())
			.Throws(new InvalidOperationException("Insert refused."));
		IToolCommandResolver commandResolver = SeedResolver(new CreateDataBindingDbCommand(seedService, logger));
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence());

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(SeedArgs("New", "Open"));
		JsonElement seedResult = JsonSerializer.SerializeToElement(response.Results[1], BindingsModule.CreateMcpSerializerOptions());

		// Assert
		response.Success.Should().BeFalse(because: "the seed failed");
		seedResult.GetProperty("rows").GetRawText().Should().Be(
			"""[{"index":0,"id":null,"outcome":"failed"},{"index":1,"id":null,"outcome":"failed"}]""",
			because: "a row the failed seed did not report has no id a caller may use");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-20579: when the seed fails on a translation after it inserted its rows, the inserted rows are still listed as created with their ids.")]
	public async Task SchemaSync_SeedRows_Should_Return_Created_Rows_When_Translations_Fail() {
		// Arrange
		const string NewId = "11111111-1111-1111-1111-111111111111";
		TestLogger logger = new();
		IDataBindingDbService seedService = Substitute.For<IDataBindingDbService>();
		seedService.CreateBinding(Arg.Any<CreateDataBindingDbOptions>()).Throws(new DataBindingDbException(
			DataBindingDbException.TranslationsFailedBindingSaved, "Translation write failed.", null, [NewId],
			[new DataBindingCreatedRow(NewId, new Dictionary<string, string?> { ["Name"] = "New" }, Index: 0)]));
		IToolCommandResolver commandResolver = SeedResolver(new CreateDataBindingDbCommand(seedService, logger));
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence());

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(SeedArgs("New"));
		JsonElement seedResult = JsonSerializer.SerializeToElement(response.Results[1], BindingsModule.CreateMcpSerializerOptions());

		// Assert
		seedResult.GetProperty("rows").GetRawText().Should().Be(
			$$"""[{"index":0,"id":"{{NewId}}","outcome":"created"}]""",
			because: "the row is on the site even though its translation failed");
	}

	private static IToolCommandResolver SeedResolver(CreateDataBindingDbCommand seedCommand) {
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(new FakeCreateEntitySchemaCommand());
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(seedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		return commandResolver;
	}

	private static SchemaSyncArgs SeedArgs(params string[] names) =>
		new("dev", "UsrPkg", [
			new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
				TitleLocalizations: Localizations("Todo Status"),
				SeedRows: [.. names.Select(name => new SchemaSyncSeedRow(
					new Dictionary<string, JsonElement> { ["Name"] = ToJsonElement(name) }))])
		]);

	[Test]
	[Category("Unit")]
	[Description("Rejects inherited BaseLookup columns inside sync-schemas create-lookup operations before any command executes.")]
	public async Task SchemaSync_CreateLookup_Should_Reject_Inherited_BaseLookup_Columns() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation(
					"create-lookup",
					"UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status"),
					Columns: [
						new CreateEntitySchemaColumnArgs("Name", "Text", Localizations("Name"))
					])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "sync-schemas should fail fast when a create-lookup operation tries to redefine inherited BaseLookup columns");
		response.Results.Should().HaveCount(1,
			because: "validation should stop the batch on the rejected create-lookup operation");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "validation failures should still report the canonical type field");
		response.Results[0].Error.Should().Contain("BaseLookup",
			because: "the failure should explain the inherited-column guardrail");
		response.Results[0].Error.Should().Contain("Name",
			because: "the failure should identify the rejected inherited column");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "sync-schemas should not execute the create command after validation fails");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects inherited BaseLookup columns inside sync-schemas create-lookup operations when the column identity is spelled with the contract's canonical 'column-name' field rather than the 'name' alias (PR #984 review).")]
	public async Task SchemaSync_CreateLookup_Should_Reject_Inherited_BaseLookup_Columns_WhenSpelledAsColumnName() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation(
					"create-lookup",
					"UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status"),
					Columns: [
						// `column-name` only, no `name` — the spelling get-tool-contract calls canonical.
						new CreateEntitySchemaColumnArgs(null, "Text", Localizations("Name")) {
							ColumnNameAlias = "Name"
						}
					])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the guardrail must fire on the canonical spelling too, otherwise the shadowing column " +
				"reaches the remote creator through this entry point as well");
		response.Results[0].Error.Should().Contain("BaseLookup",
			because: "the caller should get clio's purpose-built explanation");
		response.Results[0].Error.Should().Contain("Name",
			because: "the failure should identify the rejected inherited column");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "no create command may run once the guardrail rejects the operation");
	}

	[Test]
	[Category("Unit")]
	[Description("Routes create-entity operation with custom parent schema")]
	public async Task SchemaSync_CreateEntity_Should_Use_Custom_Parent_Schema() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-entity", "UsrTodoList",
				TitleLocalizations: Localizations("Todo List"), ParentSchemaName: "BaseEntity") { IsVirtual = true, IsDBView = true }]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a create-entity with exit code 0 should succeed");
		fakeCreateCommand.CapturedOptions!.ParentSchemaName.Should().Be("BaseEntity",
			because: "create-entity should use the specified parent schema");
		fakeCreateCommand.CapturedOptions.IsVirtual.Should().BeTrue(
			because: "create-entity should preserve the explicit virtual-schema request");
		fakeCreateCommand.CapturedOptions.IsDBView.Should().BeTrue(
			because: "sync must forward the DB-view flag to creation");
	}

	[Test]
	[Category("Unit")]
	[Description("Carries the canonical 'column-name' spelling from a create-entity operation through to the command layer, instead of stopping the ordered batch on a name:null column (issue #947).")]
	public async Task SchemaSync_CreateEntity_Should_Carry_Canonical_ColumnName_Alias() {
		// Arrange — the column supplies ONLY `column-name`, exactly as the sync-schemas contract describes the
		// column identity field.
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-entity", "UsrOrder",
				TitleLocalizations: Localizations("Order"),
				ParentSchemaName: "BaseEntity",
				Columns: [
					new CreateEntitySchemaColumnArgs(null!, "MediumText", Localizations("Customer name")) {
						ColumnNameAlias = "UsrName",
						Cloneable = false
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a contract-following column must not fail the batch");
		string serializedColumn = fakeCreateCommand.CapturedOptions!.Columns!.Single();
		using JsonDocument document = JsonDocument.Parse(serializedColumn);
		document.RootElement.GetProperty("name").GetString().Should().Be("UsrName",
			because: "the ordered batch previously stopped here because the alias was serialized as name:null");
		document.RootElement.GetProperty("type").GetString().Should().Be("MediumText",
			because: "the type token is passed through verbatim — resolution is case-insensitive downstream");
		document.RootElement.GetProperty("cloneable").GetBoolean().Should().BeFalse(
			because: "create-entity must hand on the request not to copy the value");
	}

	[Test]
	[Category("Unit")]
	[Description("Forwards an override column of a create-entity operation to the create command with override set to true.")]
	public async Task SchemaSync_CreateEntity_ShouldForwardOverride_WhenColumnOverridesInheritedLookup() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(FolderOverrideArgs("ContactFolder"));

		// Assert
		response.Success.Should().BeTrue(because: "an override column is a valid create-entity column");
		response.Results[0].Outcome.Should().Be("created", because: "the schema was absent");
		using JsonDocument document = JsonDocument.Parse(fakeCreateCommand.CapturedOptions!.Columns!.Single());
		document.RootElement.GetProperty("override").GetBoolean().Should().BeTrue(
			because: "the create command must receive the override flag to redirect the inherited lookup");
		document.RootElement.GetProperty("reference-schema-name").GetString().Should().Be("ContactFolder",
			because: "the create command must receive the requested reference");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports already-satisfied and issues no write when a create-entity replay requests the reference the inherited lookup already has.")]
	public async Task SchemaSync_CreateEntityReplay_ShouldBeAlreadySatisfied_WhenOverrideReferenceIsUnchanged() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = ExistingFolderItemResolver("ContactFolder", fakeCreateCommand, fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), new SchemaConvergenceService(commandResolver));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(FolderOverrideArgs("ContactFolder"));

		// Assert
		response.Success.Should().BeTrue(because: "a verbatim replay is a successful no-op");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "the inherited lookup already references the requested schema");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(because: "nothing has to change");
		fakeCreateCommand.CapturedOptions.Should().BeNull(because: "an existing schema is never recreated");
	}

	[Test]
	[Category("Unit")]
	[Description("Reconciles a create-entity replay whose override requests a different reference through one update-entity-schema modify carrying reference-schema-name.")]
	public async Task SchemaSync_CreateEntityReplay_ShouldReconcileWithReferenceModify_WhenOverrideReferenceChanges() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = ExistingFolderItemResolver("ContactFolder", fakeCreateCommand, fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), new SchemaConvergenceService(commandResolver));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(FolderOverrideArgs("UsrContactSubFolder"));

		// Assert
		response.Success.Should().BeTrue(because: "the redirect is written through the update command");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "the stored inherited reference differs from the requested one");
		fakeCreateCommand.CapturedOptions.Should().BeNull(because: "an existing schema is never recreated");
		fakeUpdateCommand.CapturedOptions.Should().NotBeNull(because: "the redirect must be written");
		string serializedOperation = fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			because: "only the inherited lookup changes").Subject;
		using JsonDocument document = JsonDocument.Parse(serializedOperation);
		JsonElement operation = document.RootElement;
		operation.GetProperty("action").GetString().Should().Be("modify",
			because: "the redirect goes through the column-manager modify path");
		operation.GetProperty("column-name").GetString().Should().Be("Folder",
			because: "the modify targets the inherited column");
		operation.GetProperty("reference-schema-name").GetString().Should().Be("UsrContactSubFolder",
			because: "the modify carries the requested reference");
		operation.GetProperty("type").ValueKind.Should().Be(JsonValueKind.Null,
			because: "the type of an inherited column is read-only");
		operation.GetProperty("required").ValueKind.Should().Be(JsonValueKind.Null,
			because: "the required flag of an inherited column is read-only");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports a create-entity replay whose override item names no reference-schema-name as a collision and writes nothing.")]
	public async Task SchemaSync_CreateEntityReplay_ShouldReportCollision_WhenOverrideHasNoReference() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = ExistingFolderItemResolver("ContactFolder", fakeCreateCommand, fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), new SchemaConvergenceService(commandResolver));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(FolderOverrideArgs(null));

		// Assert
		response.Success.Should().BeFalse(because: "an override without a target cannot converge");
		response.Results[0].Outcome.Should().Be("collision", because: "the refusal is reported as a collision");
		response.Results[0].Error.Should().Contain("Override column 'Folder' must specify reference-schema-name",
			because: "the message matches the create-entity-schema refusal");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(because: "a refused plan writes nothing");
		fakeCreateCommand.CapturedOptions.Should().BeNull(because: "an existing schema is never recreated");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports a create-entity replay whose override item names an own column of the existing schema as a collision and writes nothing.")]
	public async Task SchemaSync_CreateEntityReplay_ShouldReportCollision_WhenOverrideNamesOwnColumn() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = ExistingFolderItemResolver("ContactFolder", fakeCreateCommand,
			fakeUpdateCommand, folderSource: "own");
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), new SchemaConvergenceService(commandResolver));

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(FolderOverrideArgs("ContactFolder"));

		// Assert
		response.Success.Should().BeFalse(because: "an override cannot converge on an own column");
		response.Results[0].Outcome.Should().Be("collision", because: "the refusal is reported as a collision");
		response.Results[0].Error.Should().Contain("is an own column of schema 'UsrContactInFolder'",
			because: "the message matches the create-entity-schema refusal");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(because: "a refused plan writes nothing");
		fakeCreateCommand.CapturedOptions.Should().BeNull(because: "an existing schema is never recreated");
	}

	private static SchemaSyncArgs FolderOverrideArgs(string? referenceSchemaName) {
		return new SchemaSyncArgs(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-entity", "UsrContactInFolder",
				TitleLocalizations: Localizations("Contact in folder"),
				ParentSchemaName: "BaseItemInFolder",
				Columns: [
					new CreateEntitySchemaColumnArgs("Folder", null, null, referenceSchemaName) { Override = true }
				])]);
	}

	private static IToolCommandResolver ExistingFolderItemResolver(string storedReferenceSchemaName,
		FakeCreateEntitySchemaCommand createCommand, FakeUpdateEntitySchemaCommand updateCommand,
		string folderSource = "inherited") {
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>()).Returns(createCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>()).Returns(updateCommand);
		FindEntitySchemaCommand find = Substitute.For<FindEntitySchemaCommand>(
			Substitute.For<IApplicationClient>(), Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());
		find.FindSchemas(Arg.Any<FindEntitySchemaOptions>()).Returns([
			new EntitySchemaSearchResult("UsrContactInFolder", "UsrPkg", "Contact in folder", "BaseItemInFolder")
		]);
		commandResolver.Resolve<FindEntitySchemaCommand>(Arg.Any<EnvironmentOptions>()).Returns(find);
		GetEntitySchemaPropertiesCommand properties = Substitute.For<GetEntitySchemaPropertiesCommand>(
			Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>());
		properties.GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>()).Returns(
			new EntitySchemaPropertiesInfo(
				Name: "UsrContactInFolder", Title: "Contact in folder", Description: null, PackageName: "UsrPkg",
				ParentSchemaName: null, ExtendParent: false, PrimaryColumnName: "Id", PrimaryDisplayColumnName: null,
				OwnColumnCount: 0, InheritedColumnCount: 1, IndexesCount: null, TrackChangesInDb: false, DbView: false,
				SspAvailable: null, Virtual: false, UseRecordDeactivation: null, ShowInAdvancedMode: false,
				AdministratedByOperations: false, AdministratedByColumns: false, AdministratedByRecords: false,
				UseDenyRecordRights: null, UseLiveEditing: null,
				Columns: [
					new EntitySchemaPropertyColumnInfo("Folder", Guid.NewGuid(), folderSource, "Folder", null, "Lookup",
						false, true, storedReferenceSchemaName)
				]));
		commandResolver.Resolve<GetEntitySchemaPropertiesCommand>(Arg.Any<EnvironmentOptions>()).Returns(properties);
		return commandResolver;
	}

	[Test]
	[Category("Unit")]
	[Description("Routes update-entity operation through UpdateEntitySchemaCommand")]
	public async Task SchemaSync_UpdateEntity_Should_Route_Through_UpdateEntitySchemaCommand() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrStatus",
						Type: "Lookup", TitleLocalizations: Localizations("Status"), ReferenceSchemaName: "UsrTodoStatus"),
					new UpdateEntitySchemaOperationArgs("add", "UsrDueDate",
						Type: "Date", TitleLocalizations: Localizations("Due date"))
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "an update-entity with exit code 0 should succeed");
		response.Results.Should().HaveCount(1,
			because: "one update-entity operation was requested");
		fakeUpdateCommand.CapturedOptions.Should().NotBeNull(
			because: "the tool should forward the operation to UpdateEntitySchemaCommand");
		fakeUpdateCommand.CapturedOptions!.Package.Should().Be("UsrPkg",
			because: "the package name should be forwarded");
		fakeUpdateCommand.CapturedOptions.SchemaName.Should().Be("UsrTodoList",
			because: "the schema name should come from the operation");
		fakeUpdateCommand.CapturedOptions.Operations.Should().HaveCount(2,
			because: "both column operations should be serialized");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("ENG-105291: passes each seed row's localizations through to create-data-binding-db unchanged, and leaves the key out of a row that has none, so translations sent on the canonical sync-schemas path are not dropped.")]
	public async Task SchemaSync_SeedRows_Should_Forward_Localizations() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
				TitleLocalizations: Localizations("Todo Status"),
				SeedRows: [
					new SchemaSyncSeedRow(
						new Dictionary<string, System.Text.Json.JsonElement> { ["Name"] = ToJsonElement("New") },
						new Dictionary<string, Dictionary<string, string>> { ["uk-UA"] = new() { ["Name"] = "Нове" } }),
					new SchemaSyncSeedRow(
						new Dictionary<string, System.Text.Json.JsonElement> { ["Name"] = ToJsonElement("Done") })
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(because: "both operations succeed");
		System.Text.Json.Nodes.JsonArray rows = System.Text.Json.Nodes.JsonNode.Parse(
			fakeSeedCommand.CapturedOptions!.RowsJson!)!.AsArray();
		rows[0]!["localizations"]!["uk-UA"]!["Name"]!.GetValue<string>().Should().Be("Нове",
			because: "create-data-binding-db reads the translations from the row's localizations key");
		rows[1]!.AsObject().ContainsKey("localizations").Should().BeFalse(
			because: "a row without translations is serialized exactly as before");
	}

	[Test]
	[Category("Unit")]
	[Description("Executes seed-data after a successful create-lookup with seed-rows")]
	public async Task SchemaSync_SeedRows_Should_Execute_After_Create() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
				TitleLocalizations: Localizations("Todo Status"),
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("New")
					}),
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Done")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "both create-lookup and seed-data should succeed");
		response.Results.Should().HaveCount(2,
			because: "a create-lookup and its seed-data produce two results");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "create results should expose the canonical type field");
		response.Results[1].Type.Should().Be("seed-data",
			because: "seed results should expose the canonical type field");
		fakeSeedCommand.CapturedOptions.Should().NotBeNull(
			because: "seed-data should be executed after create");
		fakeSeedCommand.CapturedOptions!.SchemaName.Should().Be("UsrTodoStatus",
			because: "seed-data should target the same schema as the create operation");
		fakeSeedCommand.CapturedOptions.RowsJson.Should().Contain("New",
			because: "the seed rows should be serialized to JSON");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("Inline seed-rows are SKIPPED when the create converged to already-satisfied (ENG-93807 review, AC-2): a verbatim replay of a create+inline-seed batch whose schema already fully existed must not re-run the seed, because no-Name/no-Id rows mint a fresh Id and would double-insert. The skip is surfaced as an explicit, replay-safe result note, not a silent drop.")]
	public async Task SchemaSync_InlineSeed_ShouldSkip_WhenCreateAlreadySatisfied() {
		// Arrange - the create classifies AlreadySatisfied (the schema already exists, e.g. on a verbatim replay
		// of a previously-successful create+seed batch). The inline seed row carries no Name/Id, so re-running it
		// would double-insert. The guard must skip the seed and never resolve/execute the seeding command.
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.AlreadySatisfied));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
				TitleLocalizations: Localizations("Todo Status"),
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Caption"] = ToJsonElement("New")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "skipping a replay-unsafe inline seed on an already-satisfied create is a success, not a failure");
		fakeSeedCommand.CapturedOptions.Should().BeNull(
			because: "the inline seed must NOT execute when the create converged to already-satisfied, or a verbatim replay would double-insert the no-Name rows");
		response.Results.Should().HaveCount(2,
			because: "the create result and an explicit seed-skipped result are both surfaced");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "the create observed an existing schema, so it converges to already-satisfied");
		response.Results[1].Type.Should().Be("seed-data",
			because: "the skipped inline seed is reported under the canonical seed-data type");
		response.Results[1].Success.Should().BeTrue(
			because: "the seed was intentionally skipped for replay-safety, not failed");
		GetMessageValues(response.Results[1]).Should().Contain(
			message => message.Contains("SKIPPED", StringComparison.Ordinal) && message.Contains("standalone seed-data", StringComparison.Ordinal),
			because: "the skip must be observable and steer a genuine seed-an-existing-schema intent to a standalone seed-data op");
		response.ResumePlan.Should().NotBeNull(
			because: "a skipped inline seed must still hand the caller a recovery affordance — an already-satisfied "
				+ "create may also come from a landed-but-lost-response attempt of THIS call, where the rows were never seeded");
		response.ResumePlan!.FailedOperation.Should().BeNull(
			because: "nothing failed: the plan is a deferred-seed affordance, not an abort report");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("A fully-successful batch whose inline seed was skipped (already-satisfied create) emits a resume-plan carrying the equivalent STANDALONE seed-data operation (ENG-93807 review, AC-2/AC-3): the already-satisfied outcome cannot distinguish 'rows already there' from 'attempt 1 of this call committed and lost its response', so a success-keyed consumer must still get a keyed, replay-safe way to apply the rows instead of silently losing them.")]
	public async Task SchemaSync_InlineSeed_Skipped_Should_Emit_DeferredSeed_ResumePlan() {
		// Arrange - same shape as the skip test, but asserting the recovery affordance: the create converges to
		// already-satisfied, the inline seed is skipped, and the response must carry a resume-plan whose single
		// operation is a standalone seed-data op (which reconciles rows by key) for the same schema and rows.
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.AlreadySatisfied));
		SchemaSyncSeedRow seedRow = new(new Dictionary<string, System.Text.Json.JsonElement> {
			["Caption"] = ToJsonElement("New")
		});
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
				TitleLocalizations: Localizations("Todo Status"),
				SeedRows: [seedRow])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the batch itself completed — the deferred seed is an affordance, not a failure");
		response.ResumePlan.Should().NotBeNull(
			because: "the skipped inline seed must be recoverable, so a resume-plan is emitted even on full success");
		response.ResumePlan!.FailedOperation.Should().BeNull(
			because: "no operation failed, so the plan carries no failed-operation");
		response.ResumePlan.Operations.Should().HaveCount(1,
			because: "only the one skipped inline seed is deferred");
		response.ResumePlan.Operations[0].Type.Should().Be("seed-data",
			because: "the deferred operation must be a STANDALONE seed-data op, which reconciles rows by key, not a re-submitted create");
		response.ResumePlan.Operations[0].SchemaName.Should().Be("UsrTodoStatus",
			because: "the deferred seed must target the schema whose inline seed was skipped");
		response.ResumePlan.Operations[0].SeedRows.Should().BeEquivalentTo([seedRow],
			because: "the deferred seed must carry the original rows so it is ready to resubmit verbatim");
		response.ResumePlan.NotRunOperationIndexes.Should().Equal([0],
			because: "the plan must name which operation's inline seed was deferred");
		response.ResumePlan.Instruction.Should().Contain("SKIPPED",
			because: "the instruction must explain that the seed was deliberately skipped, not lost");
		fakeSeedCommand.CapturedOptions.Should().BeNull(
			because: "emitting the affordance must not itself run the replay-unsafe inline seed");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("Inline seed-rows DO run when the create converged to reconciled (ENG-93807 review, test completeness): only already-satisfied is the verbatim-replay signal — a reconcile applied a genuine delta on this call, so its rows have never been seeded and the inline seed must execute (and emit no deferred-seed resume-plan).")]
	public async Task SchemaSync_InlineSeed_Should_Run_WhenCreateReconciled() {
		// Arrange - the create classifies Reconcile (the schema existed but was missing a column, which this call
		// adds). This is a FIRST application, not a replay, so the inline seed must run exactly as on a fresh create.
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Reconcile,
			columnsToAdd: [new CreateEntitySchemaColumnArgs("UsrExtra", "Text", Localizations("Extra"))]);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
				TitleLocalizations: Localizations("Todo Status"),
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Caption"] = ToJsonElement("New")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a reconciled create followed by its inline seed is a fully successful operation");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "the create applied the missing-column delta on this call");
		fakeSeedCommand.CapturedOptions.Should().NotBeNull(
			because: "a reconcile is a first application, not a verbatim replay, so its inline seed must actually run");
		fakeSeedCommand.CapturedOptions!.SchemaName.Should().Be("UsrTodoStatus",
			because: "the inline seed must target the reconciled schema");
		response.Results[1].Type.Should().Be("seed-data",
			because: "the executed inline seed is reported as its own seed-data result");
		response.Results[1].Success.Should().BeTrue(
			because: "the seeding succeeded");
		response.ResumePlan.Should().BeNull(
			because: "nothing failed and no seed was deferred, so the batch emits no resume plan");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("A durable collision observed on the FIRST classify fails fast (ENG-93807 review, test completeness): a collision is not a transient fault, so the retry loop must not spin — Classify is called exactly once, no create is attempted, and attempts stays null.")]
	public async Task ExecuteCreateSchema_FirstReadCollision_Should_FailFast_WithoutRetrySpin() {
		// Arrange - the very first classify observes a same-name schema in a different package.
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Collision,
			collisionPackageName: "OtherPackage",
			error: "Error: schema 'UsrGenre' already exists in package 'OtherPackage'.");
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence,
			retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a durable cross-package collision is a real failure, not a convergent success");
		response.Results[0].Outcome.Should().Be("collision",
			because: "the structured collision shape must be surfaced from the first-read path too");
		response.Results[0].CollisionInfo!.ExistingPackageName.Should().Be("OtherPackage",
			because: "the caller needs to know which package owns the colliding schema");
		convergence.Received(1).Classify(Arg.Any<SchemaConvergenceTarget>());
		response.Results[0].Attempts.Should().BeNull(
			because: "a collision fails fast on the first attempt, so no retry count is reported");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "no create may be attempted once a durable collision is classified");
	}

	[Test]
	[Category("Unit")]
	[Description("Stops processing on first operation failure")]
	public async Task SchemaSync_Should_Stop_On_First_Failure() {
		// Arrange
		var failingCommand = new FakeCreateEntitySchemaCommand(exitCode: 1);
		var secondCommand = new FakeCreateEntitySchemaCommand();
		int resolveCount = 0;
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(_ => resolveCount++ == 0 ? failingCommand : secondCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrFirst", TitleLocalizations: Localizations("First")),
				new SchemaSyncOperation("create-lookup", "UsrSecond", TitleLocalizations: Localizations("Second"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the first operation failed");
		response.Results.Should().HaveCount(1,
			because: "processing should stop after the first failure");
		response.Results[0].SchemaName.Should().Be("UsrFirst",
			because: "only the first operation result should be present");
		response.Results[0].Success.Should().BeFalse(
			because: "the first operation returned a non-zero exit code");
		secondCommand.CapturedOptions.Should().BeNull(
			because: "the second operation should not be executed after the first failure");
	}

	[Test]
	[Category("Unit")]
	[Description("Surfaces command error details in sync-schemas operation error when available")]
	public async Task SchemaSync_Should_Include_Detailed_Command_Error_When_Present() {
		// Arrange
		TestLogger logger = new();
		var failingCommand = new FakeCreateEntitySchemaCommand(
			logger,
			exitCode: 1,
			messages: ["Schema 'UsrFirst' already exists."]);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(failingCommand);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrFirst", TitleLocalizations: Localizations("First"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the underlying command returned a non-zero exit code");
		response.Results.Should().HaveCount(1,
			because: "processing should stop after the first failed operation");
		response.Results[0].Error.Should().Contain("Schema 'UsrFirst' already exists.",
			because: "the sync-schemas error should include the command-level error details");
	}

	[Test]
	[Category("Unit")]
	[Description("Surfaces the cross-package collision pre-emptively without ever attempting the create when the convergence classifier reports a different owning package.")]
	public async Task SchemaSync_CreateLookup_Should_Include_CollisionInfo_When_Schema_Exists_In_Different_Package() {
		// Arrange
		TestLogger logger = new();
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand(logger);
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Collision,
			collisionPackageName: "OtherPackage",
			error: "Error: schema 'UsrFirst' already exists in package 'OtherPackage'.");
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrFirst", TitleLocalizations: Localizations("First"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeFalse(
			because: "a cross-package name collision is a durable failure, not a success");
		response.Results[0].Outcome.Should().Be("collision",
			because: "the collision outcome discriminator must be surfaced to callers");
		response.Results[0].CollisionInfo.Should().NotBeNull(
			because: "the classifier found the schema in a different package");
		response.Results[0].CollisionInfo!.ExistingPackageName.Should().Be("OtherPackage",
			because: "the collision info should name the package that owns the stale schema");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "the collision must be detected pre-emptively — create is never attempted");
		registrationService.DidNotReceive().EnsureLookupRegistration(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
	}

	[Test]
	[Category("Unit")]
	[Description("Omits collision-info and reports the created outcome when the convergence classifier reports the schema is absent.")]
	public async Task SchemaSync_CreateLookup_Should_Not_Include_CollisionInfo_When_Schema_Not_Found() {
		// Arrange
		TestLogger logger = new();
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand(logger);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrFirst", TitleLocalizations: Localizations("First"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].CollisionInfo.Should().BeNull(
			because: "no existing schema was found, so there is no collision to report");
		response.Results[0].Outcome.Should().Be("created",
			because: "an absent schema that is created must report the created outcome");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns error for unknown operation type without stopping")]
	public async Task SchemaSync_Unknown_OperationType_Should_Return_Error() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("delete-schema", "UsrOops")]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an unknown operation type should fail");
		response.Results.Should().HaveCount(1,
			because: "one operation was attempted");
		response.Results[0].Error.Should().Contain("operations[0].type",
			because: "the error should identify the failing operation slot and field name");
		response.Results[0].Error.Should().Contain("delete-schema",
			because: "the error should describe the unsupported type value");
		response.Results[0].Error.Should().Contain("Supported values",
			because: "the error should list the accepted sync-schemas operation types");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects the legacy operation field name with a targeted sync-schemas validation message.")]
	public async Task SchemaSync_Should_Reject_Legacy_Operation_Field_Name() {
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev",
			"UsrPkg",
			[
				new SchemaSyncOperation(
					null!,
					"UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["operation"] = ToJsonElement("create-lookup")
					}
				}
			]);

		SchemaSyncResponse response = await tool.SchemaSync(args);

		response.Success.Should().BeFalse(
			because: "legacy request field names should fail before any schema command executes");
		response.Results.Should().HaveCount(1,
			because: "the rejected request should produce one targeted validation result");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "the validation result should preserve the reported legacy operation name in the canonical type field");
		response.Results[0].Error.Should().Contain("unsupported request field 'operation'",
			because: "the error should explain the legacy field-name mistake directly");
		response.Results[0].Error.Should().Contain("Send 'type': 'create-lookup' instead",
			because: "the error should point callers to the exact canonical replacement");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns error when update-entity has no update-operations")]
	public async Task SchemaSync_UpdateEntity_Without_Operations_Should_Fail() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList")]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "update-entity without operations should fail validation");
		response.Results[0].Error.Should().Contain("update-operations",
			because: "the error should indicate that update-operations are required");
	}

	[Test]
	[Category("Unit")]
	[Description("Enumerates the accepted update-entity shapes and read-shape aliases when neither update-operations nor columns are supplied (ENG-90313 AC4).")]
	public async Task SchemaSync_UpdateEntity_Without_Operations_Should_Enumerate_Accepted_Shapes() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList")]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		string error = response.Results[0].Error!;
		error.Should().Contain("columns",
			because: "the rejection must tell the agent the implicit add-batch 'columns' shape is also accepted");
		error.Should().Contain("action",
			because: "the rejection must explain that update-operations require an add|modify|remove action verb");
		error.Should().Contain("name",
			because: "the rejection must list the read-shape 'name' alias for column-name");
		error.Should().Contain("data-value-type",
			because: "the rejection must list the read-shape 'data-value-type' alias for type");
		error.Should().Contain("get-app-info",
			because: "the rejection must point the agent at the read shape it can send back verbatim");
	}

	[Test]
	[Category("Unit")]
	[Description("Coerces an update-entity 'columns' payload (read/create shape, no action verbs) into an implicit add-batch (ENG-90313 Option A).")]
	public async Task SchemaSync_UpdateEntity_Should_Coerce_Columns_To_Add_Batch() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrPriority", "Integer", Localizations("Priority")),
					new CreateEntitySchemaColumnArgs("UsrOwner", "Lookup", Localizations("Owner"),
						ReferenceSchemaName: "Contact") { Required = true, Cloneable = false }
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a columns-only update-entity should be accepted as an implicit add-batch");
		fakeUpdateCommand.CapturedOptions.Should().NotBeNull(
			because: "the coerced add-batch should be routed to UpdateEntitySchemaCommand");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().HaveCount(2,
			because: "each column should become one add operation");
		fakeUpdateCommand.CapturedOptions.Operations.Should().OnlyContain(
			operation => operation.Contains("\"action\":\"add\"", StringComparison.Ordinal),
			because: "columns without action verbs must be coerced to add operations");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrPriority\"", StringComparison.Ordinal),
			because: "the column identity should be carried into the coerced add operation");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"reference-schema-name\":\"Contact\"", StringComparison.Ordinal),
			because: "lookup reference metadata should survive the coercion");
		fakeUpdateCommand.CapturedOptions.Operations.Should().ContainSingle(
			operation => operation.Contains("\"cloneable\":false", StringComparison.Ordinal),
			because: "only the column that switches copying off carries the flag; the other keeps the default");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts the get-app-info read-shape aliases (name, data-value-type, reference-schema) on update-operations and resolves them to canonical fields (ENG-90313 AC1/AC2).")]
	public async Task SchemaSync_UpdateEntity_Should_Accept_Read_Shape_Aliases_On_Update_Operations() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		// Both target columns already exist (UsrStatus with a different type, UsrObsolete present) so the
		// modify converges and the remove is issued — the reconcile keeps both operations in the delta.
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrStatus", "Text"), ("UsrObsolete", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					// modify echoes the read shape: identity as 'name', type as 'data-value-type'
					new UpdateEntitySchemaOperationArgs("modify", null!) {
						NameAlias = "UsrStatus",
						DataValueTypeAlias = "Lookup",
						ReferenceSchemaAlias = "UsrTodoStatus"
					},
					// remove echoes only the read-shape 'name'
					new UpdateEntitySchemaOperationArgs("remove", null!) { NameAlias = "UsrObsolete" }
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the read-shape aliases should be accepted without manual field translation");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrStatus\"", StringComparison.Ordinal),
			because: "the 'name' read-shape alias must resolve to the canonical column-name");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"type\":\"Lookup\"", StringComparison.Ordinal),
			because: "the 'data-value-type' read-shape alias must resolve to the canonical type");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"reference-schema-name\":\"UsrTodoStatus\"", StringComparison.Ordinal),
			because: "the 'reference-schema' read-shape alias must resolve to the canonical reference-schema-name");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrObsolete\"", StringComparison.Ordinal),
			because: "a remove echoing only the read-shape 'name' must still resolve the target column");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts a legacy scalar title as an en-US fallback in a sync-schemas create operation when title-localizations is omitted.")]
	public async Task SchemaSync_CreateLookup_Should_Use_Legacy_Title_As_EnUs_Fallback() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev",
			"UsrPkg",
			[
				new SchemaSyncOperation(
					"create-lookup",
					"UsrTodoStatus") {
					LegacyTitle = "Todo Status"
				}
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a scalar title must be promoted to the en-US localization instead of hard-failing the create");
		fakeCreateCommand.CapturedOptions!.TitleLocalizations.Should().ContainKey("en-US",
			because: "the legacy scalar title is the en-US fallback when no localization map is supplied");
		fakeCreateCommand.CapturedOptions!.TitleLocalizations!["en-US"].Should().Be("Todo Status",
			because: "the derived en-US caption must be the scalar title value");
	}

	[Test]
	[Category("Unit")]
	[Description("Stops seed-data when create-lookup fails and does not seed")]
	public async Task SchemaSync_SeedRows_Should_Not_Execute_When_Create_Fails() {
		// Arrange
		var failingCreateCommand = new FakeCreateEntitySchemaCommand(exitCode: 1);
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(failingCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrBroken",
				TitleLocalizations: Localizations("Broken"),
				SeedRows: [new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
					["Name"] = ToJsonElement("value")
				})])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the create operation failed");
		response.Results.Should().HaveCount(1,
			because: "seed-data should be skipped when create fails");
		fakeSeedCommand.CapturedOptions.Should().BeNull(
			because: "seed-data should not be executed when the preceding create failed");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects malformed seed-rows before executing the schema operation command")]
	public async Task SchemaSync_SeedRows_Should_Fail_Before_Command_Resolution_When_Values_Are_Missing() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"missing-env", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status"),
					SeedRows: [new SchemaSyncSeedRow(null!)])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "malformed seed-rows must fail sync-schemas before any remote command is executed");
		response.Results.Should().ContainSingle(
			because: "the batch should stop immediately on the malformed seed-data payload");
		response.Results[0].Type.Should().Be("seed-data",
			because: "the failure should be attributed to the seed-data step");
		response.Results[0].Error.Should().Contain("values",
			because: "the caller must be told that each seed row requires a values wrapper");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "sync-schemas should not attempt create-lookup after local seed-row validation fails");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects seed rows for virtual entity creation before executing any remote command.")]
	public async Task SchemaSync_VirtualEntityWithSeedRows_Should_Fail_Before_Command_Resolution() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"missing-env", "UsrPkg",
			[
				new SchemaSyncOperation("create-entity", "UsrVirtualItem",
					TitleLocalizations: Localizations("Virtual item"),
					SeedRows: [new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Unavailable")
					})]) {
					IsVirtual = true
				}
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a virtual entity has no physical table that seed rows could populate");
		response.Results.Should().ContainSingle(
			because: "the invalid combined operation must stop before mutating the target environment");
		response.Results[0].Error.Should().Contain("cannot include seed-rows",
			because: "the caller needs an actionable explanation of the incompatible fields");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "validation must reject the request before resolving or executing the create command");
	}

	[TestCase("create-entity", true, "seed-rows")]
	[TestCase("create-lookup", false, "only for create-entity")]
	[TestCase("update-entity", false, "only for create-entity")]
	[Category("Unit")]
	[Description("Rejects DB-view seeding and unsupported operation kinds before resolving any remote command.")]
	public async Task SchemaSync_ShouldRejectDbViewInput_WhenStorageRequestIsInvalid(string type, bool seed,
		string expectedMessage) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IServiceCollection services = new ServiceCollection();
		services.AddSingleton(resolver);
		services.AddSingleton<ILogger>(ConsoleLogger.Instance);
		services.AddSingleton<IOptionSuggestionService, OptionSuggestionService>();
		services.AddSingleton(Convergence());
		services.AddTransient<SchemaSyncTool>();
		using ServiceProvider provider = services.BuildServiceProvider();
		SchemaSyncTool tool = provider.GetRequiredService<SchemaSyncTool>();
		SchemaSyncOperation op = new(type, "UsrView", TitleLocalizations: Localizations("View"),
			SeedRows: seed ? [new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
				["Name"] = ToJsonElement("Rejected")
			})] : null) { IsDBView = true };
		// Act
		SchemaSyncResponse response = await tool.SchemaSync(new SchemaSyncArgs("missing-env", "UsrPkg", [op]));
		// Assert
		response.Success.Should().BeFalse(because: "unsupported DB-view operations must fail before mutation");
		response.Results[0].Error.Should().Contain(expectedMessage, because: "the diagnostic must identify the invalid combination");
		resolver.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == "Resolve",
			because: "local validation must not resolve environment-bound commands");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects malformed seed-rows when the batch contains a null seed row entry")]
	public async Task SchemaSync_SeedRows_Should_Fail_Before_Command_Resolution_When_Row_Is_Null() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"missing-env", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status"),
					SeedRows: [null!, new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("New")
					})])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a null seed row should produce a structured validation failure instead of throwing");
		response.Results.Should().ContainSingle(
			because: "the batch should stop immediately on the malformed seed-data payload");
		response.Results[0].Type.Should().Be("seed-data",
			because: "the failure should be attributed to the seed-data step");
		response.Results[0].Error.Should().Contain("values",
			because: "the caller must be told that each seed row requires a non-null values wrapper");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "sync-schemas should not attempt create-lookup after local seed-row validation fails");
	}

	[Test]
	[Category("Unit")]
	[Description("Executes multiple operations in order when all succeed")]
	public async Task SchemaSync_Should_Execute_Multiple_Operations_In_Order() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Status")),
				new SchemaSyncOperation("update-entity", "UsrTodoList",
					UpdateOperations: [
						new UpdateEntitySchemaOperationArgs("add", "UsrStatus",
							Type: "Lookup", TitleLocalizations: Localizations("Status"), ReferenceSchemaName: "UsrTodoStatus")
					])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "all operations should succeed");
		response.Results.Should().HaveCount(2,
			because: "two operations were requested");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "operations should be processed in order");
		response.Results[1].Type.Should().Be("update-entity",
			because: "the update should follow the create");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Status");
	}

	[Test]
	[Category("Unit")]
	[Description("Captures each sync-schemas message under the matching operation result without leaking into adjacent results")]
	public async Task SchemaSync_Should_Assign_Messages_To_The_Correct_Operation() {
		// Arrange
		TestLogger logger = new();
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand(logger, messages: [
			"Entity schema 'UsrTodoStatus' created in package 'UsrPkg'.",
			"Done"
		]);
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand(logger, messages: [
			"Created row: 11111111-1111-1111-1111-111111111111 (Name=New)",
			"Done"
		]);
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand(logger, messages: [
			"Column 'UsrStatus' action 'add' completed for schema 'UsrTodoList'.",
			"Done"
		]);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status"),
					SeedRows: [
						new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
							["Name"] = ToJsonElement("New")
						})
					]),
				new SchemaSyncOperation("update-entity", "UsrTodoList",
					UpdateOperations: [
						new UpdateEntitySchemaOperationArgs("add", "UsrStatus",
							Type: "Lookup", TitleLocalizations: Localizations("Status"), ReferenceSchemaName: "UsrTodoStatus")
					])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);
		string[] createMessages = GetMessageValues(response.Results[0]);
		string[] seedMessages = GetMessageValues(response.Results[1]);
		string[] updateMessages = GetMessageValues(response.Results[2]);

		// Assert
		response.Success.Should().BeTrue(
			because: "all operations in the batch completed successfully");
		response.Results.Should().HaveCount(3,
			because: "create-lookup with seed rows followed by update-entity should emit three results");
		createMessages.Should().Contain(message => message.Contains("UsrTodoStatus", System.StringComparison.Ordinal),
			because: "the create result should keep only schema creation messages");
		createMessages.Should().NotContain(message => message.Contains("Created row:", System.StringComparison.Ordinal),
			because: "seed-data messages must not leak into the create result");
		createMessages.Should().NotContain(message => message.Contains("UsrTodoList", System.StringComparison.Ordinal),
			because: "update-entity messages must not leak into the create result");
		seedMessages.Should().Contain(message => message.Contains("Created row:", System.StringComparison.Ordinal),
			because: "the seed result should keep only seed-data messages");
		seedMessages.Should().NotContain(message => message.Contains("Entity schema", System.StringComparison.Ordinal),
			because: "schema creation messages must not leak into the seed result");
		seedMessages.Should().NotContain(message => message.Contains("UsrTodoList", System.StringComparison.Ordinal),
			because: "update-entity messages must not leak into the seed result");
		updateMessages.Should().Contain(message => message.Contains("UsrTodoList", System.StringComparison.Ordinal),
			because: "the update result should keep only update-entity messages");
		updateMessages.Should().NotContain(message => message.Contains("Created row:", System.StringComparison.Ordinal),
			because: "seed-data messages must not leak into the update result");
		updateMessages.Should().NotContain(message => message.Contains("Entity schema", System.StringComparison.Ordinal),
			because: "schema creation messages must not leak into the update result");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails create-lookup when Lookups registration throws so sync-schemas does not report partial success")]
	public async Task SchemaSync_CreateLookup_Should_Fail_When_Lookup_Registration_Fails() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		registrationService
			.When(service => service.EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status"))
			.Do(_ => throw new InvalidOperationException("Lookup registration failed."));
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(new SchemaSyncArgs(
			"dev",
			"UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]));

		// Assert
		response.Success.Should().BeFalse(
			because: "lookup registration is part of successful create-lookup execution");
		response.Results.Should().HaveCount(1,
			because: "sync-schemas should stop after the create-lookup registration failure");
		response.Results[0].Success.Should().BeFalse(
			because: "the create-lookup result should surface the registration failure");
		response.Results[0].Error.Should().Contain("Lookup registration failed",
			because: "the failing registration error should be returned to the caller");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves the read-shape column aliases (data-value-type, reference-schema) when coercing update-entity columns into an add-batch (ENG-90313).")]
	public async Task SchemaSync_UpdateEntity_Coercion_Should_Resolve_Read_Shape_Column_Aliases() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					// a column copied from the get-app-info read shape: type as 'data-value-type', lookup as 'reference-schema'
					new CreateEntitySchemaColumnArgs("UsrOwner", null!, Localizations("Owner")) {
						DataValueTypeAlias = "Lookup",
						ReferenceSchemaAlias = "Contact"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a read-shape column copied verbatim should coerce into a valid add operation");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"type\":\"Lookup\"", StringComparison.Ordinal),
			because: "the column 'data-value-type' read-shape alias must resolve to the canonical type");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"reference-schema-name\":\"Contact\"", StringComparison.Ordinal),
			because: "the column 'reference-schema' read-shape alias must resolve to the canonical reference-schema-name");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts the 'is-required' read-shape spelling on update-operations and resolves it to the canonical required flag (ENG-90313).")]
	public async Task SchemaSync_UpdateEntity_Should_Accept_IsRequired_Alias_On_Update_Operations() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					// modify echoes the read shape and sends the flag as the natural kebab-case 'is-required'
					new UpdateEntitySchemaOperationArgs("modify", null!) {
						NameAlias = "UsrStatus",
						IsRequiredAlias = true
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "the 'is-required' alias should be accepted without manual field translation");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"required\":true", StringComparison.Ordinal),
			because: "the 'is-required' read-shape alias must resolve to the canonical required flag instead of being dropped");
	}

	[Test]
	[Category("Unit")]
	[Description("Coerces a columns add-batch that uses the 'is-required' alias and resolves it to the canonical required flag (ENG-90313).")]
	public async Task SchemaSync_UpdateEntity_Coercion_Should_Resolve_IsRequired_Alias() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrFlag", "Boolean", Localizations("Flag")) {
						IsRequiredAlias = true
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a columns add-batch using the 'is-required' alias should be accepted");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrFlag\"", StringComparison.Ordinal)
				&& operation.Contains("\"required\":true", StringComparison.Ordinal),
			because: "the column 'is-required' alias must resolve to the canonical required flag on the coerced add");
	}

	[Test]
	[Category("Unit")]
	[Description("Coerces a columns add-batch whose item identifies the column via the contract-advertised 'column-name' alias and resolves it to a non-empty ColumnName (field-test defect #1).")]
	public async Task SchemaSync_UpdateEntity_Coercion_Should_Resolve_ColumnName_Alias_In_Columns_Array() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					// an agent following get-tool-contract puts the advertised 'column-name' field into columns[]
					new CreateEntitySchemaColumnArgs(null!, "Text", Localizations("Status")) {
						ColumnNameAlias = "UsrStatus"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a columns[] add specifying the contract-advertised 'column-name' field must resolve to a valid ColumnName instead of failing 'Column name is required'");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrStatus\"", StringComparison.Ordinal),
			because: "the 'column-name' alias must resolve to the canonical column name on the coerced add");
	}

	[Test]
	[Category("Unit")]
	[Description("Coerces a columns add-batch whose item identifies the column via the canonical 'name' field and resolves it to a non-empty ColumnName (field-test defect #1).")]
	public async Task SchemaSync_UpdateEntity_Coercion_Should_Resolve_Name_In_Columns_Array() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrPriority", "Text", Localizations("Priority"))
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a columns[] add using the canonical 'name' field must keep working unchanged");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrPriority\"", StringComparison.Ordinal),
			because: "the canonical 'name' field must resolve to the canonical column name on the coerced add");
	}

	[Test]
	[Category("Unit")]
	[Description("Prefers the canonical 'name' over the 'column-name' alias when both are present on a columns add-batch item (field-test defect #1 precedence).")]
	public async Task SchemaSync_UpdateEntity_Coercion_Should_Prefer_Name_Over_ColumnName_Alias() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrCanonical", "Text", Localizations("Canonical")) {
						ColumnNameAlias = "UsrAlias"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "an explicit canonical 'name' must take precedence over the 'column-name' alias");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrCanonical\"", StringComparison.Ordinal),
			because: "the explicit canonical 'name' wins over the 'column-name' alias when both are present");
	}

	[Test]
	[Category("Unit")]
	[Description("Promotes the read-shape scalar 'caption' to title-localizations when coercing a columns add-batch so a get-app-info column round-trips into an add (ENG-90313 AC1).")]
	public async Task SchemaSync_UpdateEntity_Coercion_Should_Promote_Caption_To_TitleLocalizations() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					// a column copied verbatim from get-app-info: caption as a scalar, no title-localizations
					new CreateEntitySchemaColumnArgs("UsrCaptioned", "Integer", null!) {
						LegacyCaption = "Captioned"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a get-app-info column carrying only a scalar caption must round-trip into an add without manual translation");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrCaptioned\"", StringComparison.Ordinal)
				&& operation.Contains("Captioned", StringComparison.Ordinal),
			because: "the read-shape scalar caption must be promoted to the en-US title-localization so the add is accepted");
	}

	[Test]
	[Category("Unit")]
	[Description("Enumerates the 'is-required' and 'caption' read-shape aliases in the missing-operations rejection (ENG-90313 AC4).")]
	public async Task SchemaSync_UpdateEntity_Without_Operations_Should_Enumerate_IsRequired_And_Caption_Aliases() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList")]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		string error = response.Results[0].Error!;
		error.Should().Contain("is-required",
			because: "the rejection must list the 'is-required' alias agents commonly send for the required flag");
		error.Should().Contain("caption",
			because: "the rejection must tell the agent the read-shape scalar 'caption' is accepted in place of title-localizations");
	}

	[Test]
	[Category("Unit")]
	[Description("Auto-derives the en-US caption from the humanized column name for an update-operations add that supplies only column-name and type (field-test title-localizations blocker).")]
	public async Task SchemaSync_UpdateOperations_Add_Should_AutoDefault_EnUs_From_ColumnName_When_Title_Localizations_Omitted() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrDueDate", Type: "Date")
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a bare {column-name, type} add must not hard-fail purely for a missing localization map");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrDueDate\"", StringComparison.Ordinal)
				&& operation.Contains("Due Date", StringComparison.Ordinal),
			because: "the en-US caption must be the humanized column name (Usr prefix stripped, PascalCase space-split)");
	}

	[Test]
	[Category("Unit")]
	[Description("Promotes a scalar legacy title to the en-US caption for an update-operations add when no localization map is provided.")]
	public async Task SchemaSync_UpdateOperations_Add_Should_Promote_Scalar_Title_When_Map_Omitted() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrDueDate", Type: "Date") {
						LegacyTitle = "Deadline"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a scalar title must be promoted to en-US instead of hard-failing the add");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("Deadline", StringComparison.Ordinal),
			because: "the scalar title outranks the humanized column name in the en-US derivation precedence");
	}

	[Test]
	[Category("Unit")]
	[Description("Promotes a scalar legacy caption to the en-US caption for an update-operations add when no title or localization map is provided.")]
	public async Task SchemaSync_UpdateOperations_Add_Should_Promote_Scalar_Caption_When_Title_And_Map_Omitted() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrDueDate", Type: "Date") {
						LegacyCaption = "Target Date"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a scalar caption must be promoted to en-US instead of hard-failing the add");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("Target Date", StringComparison.Ordinal),
			because: "the scalar caption outranks the humanized column name when no scalar title is present");
	}

	[Test]
	[Category("Unit")]
	[Description("Honors an explicit title-localizations.en-US over every scalar/column-name fallback for an update-operations add.")]
	public async Task SchemaSync_UpdateOperations_Add_Should_Prefer_Explicit_EnUs_Over_Fallbacks() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrDueDate", Type: "Date",
						TitleLocalizations: Localizations("Explicit Caption")) {
						LegacyTitle = "Scalar Title",
						LegacyCaption = "Scalar Caption"
					}
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "an explicit en-US map remains valid for an add");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("Explicit Caption", StringComparison.Ordinal)
				&& !operation.Contains("Scalar Title", StringComparison.Ordinal),
			because: "the explicit title-localizations.en-US must win over the scalar title/caption fallbacks");
	}

	[Test]
	[Category("Unit")]
	[Description("Still rejects a Cyrillic en-US value supplied explicitly for an update-operations add (ENG-91044 script guard preserved).")]
	public async Task SchemaSync_UpdateOperations_Add_Should_Reject_Cyrillic_EnUs() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrDueDate", Type: "Date",
						TitleLocalizations: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
							["en-US"] = "Термін"
						})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "non-English text under en-US must still be rejected by the script/culture guard");
		response.Results[0].Error.Should().Contain("en-US",
			because: "the error must identify the culture key whose value is in the wrong script");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "an invalid en-US value must be rejected before the command executes");
	}

	[Test]
	[Category("Unit")]
	[Description("Degrades an operational enrichment failure into a dataforge: warning without failing an otherwise-valid batch (diagnostic enrichment must never gate schema operations).")]
	public async Task SchemaSync_Should_Degrade_Operational_Enrichment_Failure_Into_Warning() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		ISchemaEnrichmentService enrichmentService = Substitute.For<ISchemaEnrichmentService>();
		enrichmentService
			.Enrich(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
			.Throws(new InvalidOperationException("baseUri: Value cannot be null"));
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(), enrichmentService);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a throwing enrichment service is diagnostic-only and must not fail an otherwise-valid operation");
		response.DataForge.Should().NotBeNull(
			because: "the degraded enrichment result must still be attached so the warning surfaces");
		response.DataForge!.Warnings.Should().ContainSingle(warning => warning.StartsWith("dataforge:", StringComparison.Ordinal),
			because: "the operational failure must be reported as a dataforge: warning, not swallowed silently");
	}

	[Test]
	[Category("Unit")]
	[Description("Redacts paths/URIs out of the degraded dataforge: warning before it surfaces, so a data-layer failure carrying an absolute path or target host never leaks into the MCP transcript.")]
	public async Task SchemaSync_Should_Redact_Sensitive_Tokens_In_Degraded_Enrichment_Warning() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		ISchemaEnrichmentService enrichmentService = Substitute.For<ISchemaEnrichmentService>();
		enrichmentService
			.Enrich(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
			.Throws(new InvalidOperationException("dataforge call to https://target.creatio.com/0/rest failed: /Users/dev/secret/appsettings.json missing"));
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(), enrichmentService);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.DataForge.Should().NotBeNull(
			because: "the degraded enrichment result must still be attached so the warning surfaces");
		string warning = response.DataForge!.Warnings.Single();
		warning.Should().StartWith("dataforge:",
			because: "the operational failure must still be reported as a dataforge: warning");
		warning.Should().NotContain("https://target.creatio.com",
			because: "the target host/URI must be redacted before surfacing to the MCP transcript");
		warning.Should().NotContain("/Users/dev/secret/appsettings.json",
			because: "the absolute path must be redacted before surfacing to the MCP transcript");
		warning.Should().Contain("[redacted",
			because: "redaction replaces the sensitive tokens with a stable placeholder rather than dropping them");
	}

	[Test]
	[Category("Unit")]
	[Description("Does NOT mask an unrecoverable exception (programming defect) from enrichment as a warning — it propagates so the real bug is not hidden as a recoverable degradation.")]
	public async Task SchemaSync_Should_Propagate_Unrecoverable_Enrichment_Exception() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		ISchemaEnrichmentService enrichmentService = Substitute.For<ISchemaEnrichmentService>();
		enrichmentService
			.Enrich(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
			.Throws(new NullReferenceException("object reference not set"));
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(), enrichmentService);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		Func<Task> act = async () => await tool.SchemaSync(args);

		// Assert
		await act.Should().ThrowAsync<NullReferenceException>(
			because: "a programming defect must not be hidden as a benign dataforge: degradation");
	}

	[Test]
	[Category("Unit")]
	[Description("Propagates OperationCanceledException from enrichment instead of degrading it into a dataforge: warning and letting the batch continue, and confirms a token that is cancelled with the caller's — not CancellationToken.None — reaches Enrich (review #1143 on PR #1143, APD-20112).")]
	public async Task SchemaSync_Should_Propagate_Cancellation_From_Enrichment_Instead_Of_Continuing_Batch() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		using CancellationTokenSource cts = new();
		TaskCompletionSource<bool> enrichTokenCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
		ISchemaEnrichmentService enrichmentService = Substitute.For<ISchemaEnrichmentService>();
		// The work gets a token of its own source linked to the caller's (APD-20112), so the mock proves the link by
		// behavior: it cancels the CALLER's source and records whether that cancelled the token Enrich received.
		// The source is really cancelled (rather than only an already-"canceled" exception constructed), so
		// SchemaSyncTool's `when (cancellationToken.IsCancellationRequested)` filter sees it genuinely true — this is what distinguishes real caller cancellation from an unrelated OperationCanceledException
		// (e.g. TaskCanceledException from an independent enrichment-side timeout), which must NOT propagate
		// (see SchemaSync_Should_Degrade_Independent_Enrichment_Timeout_Into_Warning_When_CallerToken_Is_Not_Canceled).
		enrichmentService
			.Enrich(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>?>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				cts.Cancel();
				enrichTokenCancelled.TrySetResult(call.Arg<CancellationToken>().IsCancellationRequested);
				throw new OperationCanceledException(cts.Token);
			});
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(), enrichmentService);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		Func<Task> act = async () => await tool.SchemaSync(args, cts.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(
			because: "cancellation must propagate rather than be degraded into a dataforge: warning that lets the batch continue");
		(await enrichTokenCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue(
			because: "the token Enrich receives must be cancelled with the caller's, not be CancellationToken.None");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "the batch must never reach the tenant lock or execute an operation once enrichment observes cancellation");
	}

	[Test]
	[Category("Unit")]
	[Description("Still degrades an independent enrichment-side timeout (TaskCanceledException, which derives from OperationCanceledException) into a dataforge: warning and lets the batch continue, when the CALLER's own token was never canceled — distinguishing it from real caller cancellation (review #1143 follow-up).")]
	public async Task SchemaSync_Should_Degrade_Independent_Enrichment_Timeout_Into_Warning_When_CallerToken_Is_Not_Canceled() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		using CancellationTokenSource callerCts = new();
		// Never canceled: models the CALLER's own token staying live while an unrelated internal
		// enrichment-side operation independently times out (e.g. Data Forge's own 60s HTTP timeout).
		using CancellationTokenSource unrelatedTimeoutCts = new();
		unrelatedTimeoutCts.Cancel();
		ISchemaEnrichmentService enrichmentService = Substitute.For<ISchemaEnrichmentService>();
		enrichmentService
			.Enrich(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<string>?>(),
				Arg.Is<CancellationToken>(token => token.CanBeCanceled))
			.Throws(new TaskCanceledException("Data Forge request timed out", null, unrelatedTimeoutCts.Token));
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(), enrichmentService);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args, callerCts.Token);

		// Assert
		response.Success.Should().BeTrue(
			because: "an enrichment-side timeout unrelated to the caller's own token must not fail an otherwise-valid batch");
		response.DataForge.Should().NotBeNull(
			because: "the degraded enrichment result must still be attached so the timeout warning surfaces");
		response.DataForge!.Warnings.Should().ContainSingle(warning => warning.StartsWith("dataforge:", StringComparison.Ordinal),
			because: "an independent timeout is an operational enrichment failure and must be reported as a dataforge: warning, not propagated");
		fakeCreateCommand.CapturedOptions.Should().NotBeNull(
			because: "the batch must continue and execute the operation once the degraded enrichment result is attached");
	}

	[Test]
	[Category("Unit")]
	[Description("Retries a transient network failure on the first attempt and continues the batch when the retry succeeds (ENG-93374 AC1).")]
	public async Task SchemaSync_Should_Retry_Transient_Failure_And_Continue_Batch() {
		// Arrange
		var logger = new TestLogger();
		// First attempt reports a transient DNS flap; the retry succeeds.
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("One or more errors occurred. (No such host is known.)"),
			Success());
		var scriptedUpdate = new ScriptedUpdateEntitySchemaCommand(logger, Success());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(scriptedUpdate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: retryDelay);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre")),
				new SchemaSyncOperation("update-entity", "UsrBooks",
					UpdateOperations: [new UpdateEntitySchemaOperationArgs(Action: "add", ColumnName: "UsrPages", Type: "Integer")])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a single transient network flap must no longer abort the batch once the retry succeeds");
		scriptedCreate.Invocations.Should().Be(2,
			because: "the create must be retried exactly once after the transient failure");
		response.Results.Should().HaveCount(2,
			because: "both the create-lookup and the update-entity should have executed");
		response.Results[1].Type.Should().Be("update-entity",
			because: "the batch must proceed to the operation that previously never ran");
		response.ResumePlan.Should().BeNull(
			because: "a fully-successful batch must not carry a resume plan");
		response.Results[0].Attempts.Should().Be(2,
			because: "the number of attempts should be surfaced when the operation was retried");
		string[] createMessages = GetMessageValues(response.Results[0]);
		createMessages.Should().NotContain(message => message.Contains("No such host is known", StringComparison.Ordinal),
			because: "the discarded failed-attempt error text must not leak into the successful result (only the final attempt's messages are kept)");
		createMessages.Should().Contain(message => message.Contains("transient network failure on attempt", StringComparison.Ordinal),
			because: "an info-level retry note should record that a retry happened");
	}

	[Test]
	[Category("Unit")]
	[Description("Retries a transient failure up to the attempt budget, then fails the operation and emits a resume plan (ENG-93374 AC2/AC4).")]
	public async Task SchemaSync_Should_Fail_After_Exhausting_Retries_And_Emit_Resume_Plan() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("No such host is known."),
			Transient("No such host is known."),
			Transient("No such host is known."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: retryDelay);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre")),
				new SchemaSyncOperation("update-entity", "UsrBooks",
					UpdateOperations: [new UpdateEntitySchemaOperationArgs(Action: "add", ColumnName: "UsrPages", Type: "Integer")])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the operation still fails once the transient retries are exhausted");
		scriptedCreate.Invocations.Should().Be(SchemaSyncTool.MaxAttempts,
			because: "the create must be attempted exactly MaxAttempts times before failing");
		retryDelay.Received(1).Wait(TimeSpan.FromSeconds(1));
		retryDelay.Received(1).Wait(TimeSpan.FromSeconds(2));
		response.Results.Should().HaveCount(1,
			because: "the batch aborts at the failed operation and the update-entity never runs");
		response.Results[0].Status.Should().Be("failed",
			because: "the aborting operation must be marked failed");
		response.ResumePlan.Should().NotBeNull(
			because: "a mid-batch abort must surface a resume plan");
		response.ResumePlan!.FailedOperation!.OperationIndex.Should().Be(0,
			because: "the failed operation is the first one in the batch");
		response.ResumePlan.NotRunOperationIndexes.Should().Equal([1],
			because: "the second operation never ran");
		response.ResumePlan.Operations.Should().HaveCount(2,
			because: "the resume plan must carry the failed op plus every not-run op");
		response.ResumePlan.Operations[0].Type.Should().Be("create-lookup",
			because: "the failed create-lookup must be resubmittable as-is");
		response.ResumePlan.Operations[1].Type.Should().Be("update-entity",
			because: "the not-run update-entity must be resubmittable as-is");
	}

	[Test]
	[Category("Unit")]
	[Description("Does not retry a non-transient (business/validation) failure — it fails on the first attempt (ENG-93374 AC6).")]
	public async Task SchemaSync_Should_Not_Retry_Non_Transient_Failure() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Fail("Schema UsrGenre already exists in package UsrApp."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: retryDelay);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a durable business error must fail the operation");
		scriptedCreate.Invocations.Should().Be(1,
			because: "a non-transient failure must not be retried");
		retryDelay.DidNotReceive().Wait(Arg.Any<TimeSpan>());
		response.Results[0].Attempts.Should().BeNull(
			because: "attempts is omitted when the operation was not retried");
	}

	[Test]
	[Category("Unit")]
	[Description("Retries only the lookup registration after a successful create, never re-running the applied create (ENG-93374).")]
	public async Task SchemaSync_Should_Retry_Only_Registration_After_Successful_Create() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger, Success());
		int registrationCalls = 0;
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		registrationService
			.When(service => service.EnsureLookupRegistration(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()))
			.Do(_ => {
				registrationCalls++;
				if (registrationCalls < 3) {
					throw new System.Net.Sockets.SocketException();
				}
			});
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: retryDelay);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a transient registration flap must be retried and eventually succeed");
		scriptedCreate.Invocations.Should().Be(1,
			because: "the create already applied server-side and must not be re-run on a registration retry");
		registrationCalls.Should().Be(3,
			because: "the registration must be retried until it succeeds within the attempt budget");
		response.Results[0].Attempts.Should().Be(3,
			because: "the combined result must surface the maximum attempt count across the create and registration steps");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("A transient flap on the create whose mutation actually applied re-classifies on retry and converges IN-CALL to already-satisfied — success, no duplicate create, no deferral to batch resubmit (ENG-93807 convergent-retry).")]
	public async Task ExecuteCreateSchema_ShouldConvergeInCallToAlreadySatisfied_WhenTransientFlapAfterMutationApplied() {
		// Arrange - the first classify sees an absent schema (Create); the transient flap after the mutation
		// actually applied means the retry's RE-classify observes the schema now present (AlreadySatisfied).
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("One or more errors occurred. (No such host is known.)"));
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.Classify(Arg.Any<SchemaConvergenceTarget>())
			.Returns(
				new SchemaConvergencePlan(SchemaConvergenceOutcome.Create, [], [], null, null),
				new SchemaConvergencePlan(SchemaConvergenceOutcome.AlreadySatisfied, [], [], null, null));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), convergence, retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a lost-response create whose mutation applied must converge in-call, not fail on the retry");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "the retry re-classifies and observes the already-applied schema, so the outcome is already-satisfied");
		response.Results[0].Status.Should().Be("completed",
			because: "the in-call convergence is a genuine success");
		scriptedCreate.Invocations.Should().Be(1,
			because: "the create must be attempted once; the retry re-classifies to a no-op and must NOT re-create");
		convergence.Received(2).Classify(Arg.Any<SchemaConvergenceTarget>());
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrGenre", "Genre");
		response.Results[0].Attempts.Should().Be(2,
			because: "the operation was retried once before it converged in-call");
		response.ResumePlan.Should().BeNull(
			because: "the op succeeded in-call, so no resume plan is emitted and no batch resubmit is required");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("update-entity converges IN-CALL on a retry re-read (ENG-93807 review, AC-2): attempt 1 sees an absent column and issues an add that transiently flaps AFTER applying server-side; the retry RE-READS the columns, observes the now-present same-type column, recomputes an empty delta and converges to already-satisfied — one update invocation, no duplicate add, attempts==2.")]
	public async Task ExecuteUpdateEntity_ShouldConvergeInCallToAlreadySatisfied_WhenTransientFlapAfterAddApplied() {
		// Arrange - mirror of ExecuteCreateSchema_ShouldConvergeInCallToAlreadySatisfied for the update path.
		// ReadColumns returns "absent" on the first read and "present same-type" on the retry re-read; the update
		// command flaps transient on the first (and only) execution so the retry re-reads and finds nothing to do.
		var logger = new TestLogger();
		var scriptedUpdate = new ScriptedUpdateEntitySchemaCommand(logger,
			Transient("One or more errors occurred. (No such host is known.)"));
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.ReadColumns(Arg.Any<string>(), Arg.Any<string>())
			.Returns(
				new Dictionary<string, EntitySchemaPropertyColumnInfo>(StringComparer.OrdinalIgnoreCase),
				ExistingColumns(("UsrPages", "Integer")));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(scriptedUpdate);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), convergence, retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrBooks",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs(Action: "add", ColumnName: "UsrPages", Type: "Integer")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a lost-response add whose mutation applied must converge in-call on the retry re-read, not fail as a duplicate add");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "the retry re-reads the columns, finds the add already applied, recomputes an empty delta and converges to already-satisfied");
		response.Results[0].Status.Should().Be("completed",
			because: "the in-call convergence is a genuine success");
		scriptedUpdate.Invocations.Should().Be(1,
			because: "the add is executed once on the transient flap; the retry re-reads to an empty delta and must NOT re-issue the add");
		convergence.Received(2).ReadColumns("dev", "UsrBooks");
		response.Results[0].Attempts.Should().Be(2,
			because: "the operation was retried once before it converged in-call on the re-read");
		response.ResumePlan.Should().BeNull(
			because: "the op succeeded in-call, so no resume plan is emitted and no batch resubmit is required");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("A collision observed only on the retry re-classify (attempt-1 transient flap, then a concurrent different-package create) fails fast with the structured collision shape — success:false, outcome:collision, collision-info — and never re-attempts the create (ENG-93807 convergent-retry contract consistency).")]
	public async Task ExecuteCreateSchema_ShouldReturnStructuredCollision_WhenCollisionSurfacesOnRetryReclassify() {
		// Arrange - attempt 1 classifies Create and the create flaps transient WITHOUT landing; before the
		// retry, a concurrent create lands the same name in a DIFFERENT package, so the retry's re-classify
		// observes a durable cross-package collision.
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("One or more errors occurred. (No such host is known.)"));
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.Classify(Arg.Any<SchemaConvergenceTarget>())
			.Returns(
				new SchemaConvergencePlan(SchemaConvergenceOutcome.Create, [], [], null, null),
				new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], "OtherPackage",
					"Error: schema 'UsrGenre' already exists in package 'OtherPackage'."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), convergence, retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeFalse(
			because: "a durable collision observed on the retry is a genuine failure, not a resumable flap");
		response.Results[0].Outcome.Should().Be("collision",
			because: "the retry-surfaced collision must carry the same outcome discriminator as the pre-emptive path");
		response.Results[0].CollisionInfo.Should().NotBeNull(
			because: "the structured collision result must include collision-info, not a bare error");
		response.Results[0].CollisionInfo!.ExistingPackageName.Should().Be("OtherPackage",
			because: "the collision-info must name the owning package resolved by the re-classify");
		scriptedCreate.Invocations.Should().Be(1,
			because: "the create is attempted once on the transient flap; the retry re-classifies to a collision and must NOT re-create");
		registrationService.DidNotReceive().EnsureLookupRegistration(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("A transient network fault on the FIRST convergence classify read is retried in-call (ENG-93807): the initial classify runs inside the retry loop, so a lost/flapped first read converges on the retry instead of aborting the operation.")]
	public async Task ExecuteCreateSchema_ShouldRetryFirstClassify_WhenInitialClassifyFaultsTransiently() {
		// Arrange - the FIRST classify read throws a transient timeout; the retry's classify then succeeds
		// with a Create plan and the create applies. If the first classify were outside the retry loop (the
		// pre-ENG-93807 behaviour) this would abort with a failed result instead of retrying.
		var logger = new TestLogger();
		var fakeCreate = new FakeCreateEntitySchemaCommand();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.Classify(Arg.Any<SchemaConvergenceTarget>())
			.Returns(
				_ => throw new TimeoutException("The operation has timed out."),
				_ => new SchemaConvergencePlan(SchemaConvergenceOutcome.Create, [], [], null, null));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), convergence, retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a transient fault on the first classify read must be retried in-call, not surfaced as a failure");
		response.Results[0].Outcome.Should().Be("created",
			because: "the retry's classify returns Create and the create applies, so the outcome is created");
		convergence.Received(2).Classify(Arg.Any<SchemaConvergenceTarget>());
		fakeCreate.CapturedOptions.Should().NotBeNull(
			because: "the create runs once, on the successful retry attempt");
		response.Results[0].Attempts.Should().Be(2,
			because: "the operation was retried once after the first classify's transient fault");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrGenre", "Genre");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("An update-entity operation with an unsupported action verb on a present same-type column is FORWARDED unchanged, not silently dropped (ENG-93807 review): the reconcile never treats a non add|modify|remove action as satisfied, so UpdateEntitySchemaCommand's own validator can reject it.")]
	public async Task ExecuteUpdateEntity_ShouldForwardUnsupportedAction_WhenColumnPresentSameType() {
		// Arrange - the schema already has UsrCol as Text; the caller sends an invalid 'rename' action for it.
		// Pre-fix, a present same-type column with a non-remove/non-modify action fell through and was dropped
		// as already-satisfied, bypassing update validation.
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrCol", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("rename", "UsrCol", Type: "Text")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		fakeUpdateCommand.CapturedOptions.Should().NotBeNull(
			because: "an unsupported action must reach the update command, not be dropped as already-satisfied");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrCol\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"rename\"", StringComparison.Ordinal),
			because: "the invalid action is forwarded verbatim so the downstream validator can reject it");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("An update-entity operation with an unsupported action verb on a present DIFFERENT-type column is FORWARDED verbatim, never rewritten to modify (ENG-93807 review): an invalid action cannot masquerade as a modify and bypass validation, and it is not treated as a column collision either (that rule is scoped to adds).")]
	public async Task ExecuteUpdateEntity_ShouldNotRewriteUnsupportedActionToModify_WhenColumnPresentDifferentType() {
		// Arrange - the schema already has UsrCol as Text; the caller sends an invalid 'rename' action with a
		// divergent type. Pre-fix, a present different-type column had ANY action rewritten to 'modify'; today an
		// add there is a collision, but an unsupported verb must still reach the command's own validator.
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrCol", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("rename", "UsrCol", Type: "Integer")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		fakeUpdateCommand.CapturedOptions.Should().NotBeNull(
			because: "the invalid action must reach the update command");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"action\":\"rename\"", StringComparison.Ordinal),
			because: "an unsupported action on a type-divergent column must be forwarded, not silently coerced to modify");
		fakeUpdateCommand.CapturedOptions.Operations.Should().NotContain(
			operation => operation.Contains("\"action\":\"modify\"", StringComparison.Ordinal),
			because: "an unsupported action is never rewritten on a type divergence — an add now collides there, and only an explicit modify converges the type");
	}

	[Test]
	[Category("Unit")]
	[Description("An ordered remove + re-add of the SAME column in one update-entity issues BOTH operations: the re-add is reconciled against the post-remove state, not the pre-batch snapshot (ENG-93807 review).")]
	public async Task ExecuteUpdateEntity_ShouldIssueBothOperations_WhenColumnRemovedAndReaddedInSameBatch() {
		// Arrange - UsrExternalId exists as Guid and is removed then re-added at the same type. Against the
		// pre-batch snapshot the re-add looked already-satisfied and was dropped, so the column was removed
		// and never restored.
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrExternalId", "Guid"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("remove", "UsrExternalId"),
					new UpdateEntitySchemaOperationArgs("add", "UsrExternalId", Type: "Guid")
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "an ordered remove + re-add is a supported way to recreate a column in one call");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().HaveCount(2,
			because: "both the remove and the re-add must be issued — dropping the re-add would delete the column");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"action\":\"remove\"", StringComparison.Ordinal),
			because: "the remove must reach the update command");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"action\":\"add\"", StringComparison.Ordinal),
			because: "the re-add must be reconciled against the post-remove state, where the column is absent");
	}

	[Test]
	[Category("Unit")]
	[Description("A remove followed by a re-add at a DIFFERENT type is a legitimate recreate, not a column collision — the collision gate reads the advancing state, not the pre-batch snapshot (ENG-93807 review).")]
	public async Task ExecuteUpdateEntity_ShouldNotCollide_WhenColumnRemovedThenReaddedAtDifferentType() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrCode", "Integer"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("remove", "UsrCode"),
					new UpdateEntitySchemaOperationArgs("add", "UsrCode", Type: "Text")
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().NotBe("collision",
			because: "the caller explicitly removed the column first, so the re-add cannot collide with it");
		response.Results[0].Success.Should().BeTrue(
			because: "remove-then-re-add is the sanctioned way to recreate a column at a different type");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().HaveCount(2,
			because: "both the remove and the differently-typed re-add must be issued");
	}

	[Test]
	[Category("Unit")]
	[Description("An explicit add naming a present column of a DIFFERENT type is reported as a column collision, never silently rewritten to a type-changing modify (ENG-93807 review, FR-04).")]
	public async Task ExecuteUpdateEntity_ShouldReportCollision_WhenAddNamesPresentDifferentTypeColumn() {
		// Arrange - the schema already has UsrCode as Integer; the caller asks to ADD UsrCode as Text. Pre-fix
		// this silently mutated the existing column's type; it must now surface the name collision instead.
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrCode", "Integer"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("add", "UsrCode", Type: "Text")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeFalse(
			because: "an add that collides with a different pre-existing column must not report success");
		response.Results[0].Outcome.Should().Be("collision",
			because: "the per-column name collision is surfaced with the collision outcome");
		response.Results[0].Error.Should().Contain("UsrCode",
			because: "the error must name the colliding column");
		response.Results[0].Error.Should().Contain("modify",
			because: "the error must point at the explicit-modify remedy");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "a collision is detected before any mutation — no update command may run");
		response.Results[0].Attempts.Should().BeNull(
			because: "a collision is durable, not transient, so it must not burn the retry budget");
	}

	[Test]
	[Category("Unit")]
	[Description("A columns add-batch (implicit adds, ENG-90313 round-trip) also collides on a present different-type column, and one response names EVERY colliding column (ENG-93807 review, FR-04).")]
	public async Task ExecuteUpdateEntity_ShouldReportEveryCollision_WhenColumnsBatchDivergesOnType() {
		// Arrange - two present columns diverge by type and one is absent; the batch carries no action verbs,
		// so every item is an implicit add. All collisions must be reported together, not just the first.
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrCode", "Integer"), ("UsrTitle", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrCode", "Text", Localizations("Code")),
					new CreateEntitySchemaColumnArgs("UsrTitle", "Integer", Localizations("Title")),
					new CreateEntitySchemaColumnArgs("UsrAbsent", "Text", Localizations("Absent"))
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be("collision",
			because: "the implicit add-batch is held to the same no-silent-type-mutation rule as an explicit add");
		response.Results[0].Error.Should().Contain("UsrCode",
			because: "the first colliding column must be named");
		response.Results[0].Error.Should().Contain("UsrTitle",
			because: "every colliding column must be named, not only the first");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "the whole operation aborts before any mutation — the absent column is not added either");
	}

	[Test]
	[Category("Unit")]
	[Description("An explicit modify of a present different-type column still converges the type — the collision rule is scoped to adds (ENG-93807 review, FR-04).")]
	public async Task ExecuteUpdateEntity_ShouldStillConvergeType_WhenExplicitModifyOnPresentDifferentTypeColumn() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrCode", "Integer"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("modify", "UsrCode", Type: "Text")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "an explicit modify is the sanctioned way to change a present column's type");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "the type divergence is converged through the modify write path");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"action\":\"modify\"", StringComparison.Ordinal)
				&& operation.Contains("\"column-name\":\"UsrCode\"", StringComparison.Ordinal),
			because: "the explicit modify must reach the update command unchanged");
	}

	[Test]
	[Category("Unit")]
	[Description("When a create succeeds but its inline seeding fails, the resume plan carries a standalone seed-data op — never a recreate (ENG-93374 AC4).")]
	public async Task SchemaSync_Should_Emit_SeedData_Resume_Op_When_Seed_Fails_After_Create() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger, Success());
		var scriptedSeed = new ScriptedCreateDataBindingDbCommand(logger, Fail("Seeding failed: duplicate key."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(scriptedSeed);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre",
				TitleLocalizations: Localizations("Genre"),
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Fiction")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the seeding step failed");
		response.ResumePlan.Should().NotBeNull(
			because: "a failed seed after a successful create must produce a resume plan");
		response.ResumePlan!.Operations.Should().HaveCount(1,
			because: "only the failed seeding needs to be resubmitted");
		response.ResumePlan.Operations[0].Type.Should().Be("seed-data",
			because: "resuming must seed the already-created schema, not recreate it");
		response.ResumePlan.Operations[0].SchemaName.Should().Be("UsrGenre",
			because: "the resume seed-data op must target the created schema");
		response.ResumePlan.Operations[0].SeedRows.Should().NotBeNull(
			because: "the seed rows must be echoed so the seeding is resubmittable as-is");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts a standalone seed-data operation as a first-class batch operation type (ENG-93374).")]
	public async Task SchemaSync_Should_Execute_Standalone_SeedData_Operation() {
		// Arrange
		var logger = new TestLogger();
		var scriptedSeed = new ScriptedCreateDataBindingDbCommand(logger, Success());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(scriptedSeed);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("seed-data", "UsrGenre",
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Fiction")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a standalone seed-data operation should be executed like any other operation");
		response.Results.Should().HaveCount(1,
			because: "a standalone seed-data op must not also trigger the post-create seeding step");
		response.Results[0].Type.Should().Be("seed-data",
			because: "the result must expose the canonical seed-data type");
		scriptedSeed.Invocations.Should().Be(1,
			because: "the seeding command must run exactly once for a standalone seed-data op");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a standalone seed-data operation that carries no seed rows (ENG-93374).")]
	public async Task SchemaSync_Should_Reject_SeedData_Operation_Without_Rows() {
		// Arrange
		var logger = new TestLogger();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("seed-data", "UsrGenre")]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a seed-data operation without rows is invalid");
		response.Results[0].Error.Should().Contain("seed-rows",
			because: "the validation error must name the missing seed-rows array");
	}

	[Test]
	[Category("Unit")]
	[Description("A standalone seed-data operation is NOT retried on a transient failure — it fails fast into the resume-plan so a committed-but-lost insert is never silently double-applied (ENG-93374 AC2).")]
	public async Task SchemaSync_SeedData_Should_Not_Retry_On_Transient_Failure() {
		// Arrange
		var logger = new TestLogger();
		var scriptedSeed = new ScriptedCreateDataBindingDbCommand(logger, Transient("No such host is known."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(scriptedSeed);
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: retryDelay);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("seed-data", "UsrGenre",
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Fiction")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		scriptedSeed.Invocations.Should().Be(1,
			because: "a non-idempotent seed-data write must never be auto-retried, even on a transient fault");
		retryDelay.DidNotReceive().Wait(Arg.Any<TimeSpan>());
		response.Success.Should().BeFalse(
			because: "the transient seed failure fails fast rather than retrying");
		response.ResumePlan.Should().NotBeNull(
			because: "the failed seed-data op must be offered for a deliberate resubmit via the resume plan");
		response.ResumePlan!.Operations[0].Type.Should().Be("seed-data",
			because: "the resume plan must echo the seed-data op so the operator resubmits it consciously");
	}

	[Test]
	[Category("Unit")]
	[Description("The inline seeding after a successful create is NOT retried on a transient failure (ENG-93374 AC2).")]
	public async Task SchemaSync_InlineSeed_Should_Not_Retry_On_Transient_Failure() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger, Success());
		var scriptedSeed = new ScriptedCreateDataBindingDbCommand(logger, Transient("Connection refused"));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(scriptedSeed);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: retryDelay);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre",
				TitleLocalizations: Localizations("Genre"),
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Fiction")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		scriptedSeed.Invocations.Should().Be(1,
			because: "the inline seeding step is also a non-idempotent write and must not be auto-retried");
		retryDelay.DidNotReceive().Wait(Arg.Any<TimeSpan>());
		response.Success.Should().BeFalse(
			because: "the transient inline-seed failure fails fast");
		response.ResumePlan!.Operations[0].Type.Should().Be("seed-data",
			because: "the create already applied, so the resume plan must offer a seed-only op, not a recreate");
	}

	[Test]
	[Category("Unit")]
	[Description("The batch-level cumulative retry budget caps total in-lock backoff: once spent, a later flapping operation fails fast without sleeping and surfaces a budget-exhausted note (ENG-93374 AC4).")]
	public async Task SchemaSync_Should_Fail_Fast_When_Cumulative_Retry_Budget_Is_Exhausted() {
		// Arrange
		var logger = new TestLogger();
		// A tiny 1.5s budget: the single op's first retry consumes 1s (allowed), the second wants 2s
		// which exceeds the remaining 0.5s, so retry stops and the op fails fast with the exhausted note.
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("No such host is known."),
			Transient("No such host is known."),
			Transient("No such host is known."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		int waitCount = 0;
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		retryDelay.When(delay => delay.Wait(Arg.Any<TimeSpan>())).Do(_ => waitCount++);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create),
			retryDelay: retryDelay, maxCumulativeRetryDelay: TimeSpan.FromSeconds(1.5));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		waitCount.Should().Be(1,
			because: "only the first 1s backoff fits the 1.5s budget; the 2s second backoff is denied");
		scriptedCreate.Invocations.Should().Be(2,
			because: "the op runs twice (initial + one budget-allowed retry) then fails fast on budget exhaustion");
		response.Success.Should().BeFalse(
			because: "the operation fails once the batch retry budget is exhausted");
		string[] messages = GetMessageValues(response.Results[0]);
		messages.Should().Contain(message => message.Contains("batch retry budget exhausted", StringComparison.Ordinal),
			because: "the result must record that retry stopped due to the batch-level budget cap");
	}

	[Test]
	[Category("Unit")]
	[Description("The cumulative retry budget is shared ACROSS operations: once an earlier op spends most of it, a later flapping op fails fast without sleeping, proving the cap is per-batch and not per-op (ENG-93374 AC4).")]
	public async Task SchemaSync_RetryBudget_Should_Be_Shared_Across_Operations() {
		// Arrange
		var logger = new TestLogger();
		// Shared 1.5s budget. op0 flaps once (consumes the single allowed 1s backoff) then succeeds,
		// leaving 0.5s. op1 flaps and its first 1s backoff cannot be funded, so it must fail fast with
		// no additional sleep — only possible if op0 and op1 draw from ONE batch budget.
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("No such host is known."), // op0 attempt 1
			Success(),                            // op0 attempt 2
			Transient("No such host is known.")); // op1 attempt 1 (fails fast on exhausted budget)
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		int waitCount = 0;
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		retryDelay.When(delay => delay.Wait(Arg.Any<TimeSpan>())).Do(_ => waitCount++);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create),
			retryDelay: retryDelay, maxCumulativeRetryDelay: TimeSpan.FromSeconds(1.5));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre")),
				new SchemaSyncOperation("create-lookup", "UsrAuthor", TitleLocalizations: Localizations("Author"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		waitCount.Should().Be(1,
			because: "op0 spends the only budget-funded backoff; op1 gets none because the budget is shared across the batch");
		response.Success.Should().BeFalse(
			because: "op1 aborts the batch once the shared retry budget is exhausted");
		response.Results.Should().HaveCount(2,
			because: "both create-lookup ops produce a result row even though op1 aborts the batch");
		response.Results[0].Success.Should().BeTrue(
			because: "op0 recovered after its single funded retry");
		response.Results[1].Success.Should().BeFalse(
			because: "op1 could not fund its backoff from the residual shared budget");
		GetMessageValues(response.Results[1]).Should().Contain(
			message => message.Contains("batch retry budget exhausted", StringComparison.Ordinal),
			because: "op1's failure must record that the shared batch budget was exhausted");
	}

	[Test]
	[Category("Unit")]
	[Description("Within a single create-lookup op the create and registration steps share ONE retry budget: a create retry that spends the budget starves a subsequent registration flap, so the op fails fast at registration (ENG-93374 AC4).")]
	public async Task SchemaSync_RetryBudget_Should_Be_Shared_Between_Create_And_Registration() {
		// Arrange
		var logger = new TestLogger();
		// Create flaps once (spends the only 1s backoff the 1.5s budget can fund), then succeeds.
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger,
			Transient("No such host is known."),
			Success());
		// Registration then flaps; its 1s backoff cannot be funded from the residual 0.5s, so the op fails fast.
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		registrationService
			.When(service => service.EnsureLookupRegistration(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()))
			.Do(_ => throw new TimeoutException("registration attempt timed out"));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		int waitCount = 0;
		IRetryDelay retryDelay = Substitute.For<IRetryDelay>();
		retryDelay.When(delay => delay.Wait(Arg.Any<TimeSpan>())).Do(_ => waitCount++);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create),
			retryDelay: retryDelay, maxCumulativeRetryDelay: TimeSpan.FromSeconds(1.5));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		scriptedCreate.Invocations.Should().Be(2,
			because: "the create step retried once (funded by the budget) before succeeding");
		waitCount.Should().Be(1,
			because: "the create retry consumed the budget, leaving nothing for a registration retry");
		response.Success.Should().BeFalse(
			because: "registration flapped with no budget left to retry, so the op fails fast");
		GetMessageValues(response.Results[0]).Should().Contain(
			message => message.Contains("batch retry budget exhausted", StringComparison.Ordinal),
			because: "the shared budget must be reported exhausted at the registration step");
	}

	[Test]
	[Category("Unit")]
	[Description("When inline seeding fails after a successful create, response.Results carries two rows sharing operation-index 0: the completed create then the failed seed-data, cleanly separating completed/failed (ENG-93374 AC2).")]
	public async Task SchemaSync_InlineSeed_Failure_Should_Emit_Completed_Create_Then_Failed_Seed_Rows() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger, Success());
		var scriptedSeed = new ScriptedCreateDataBindingDbCommand(logger, Fail("Seeding failed: duplicate key."));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(scriptedSeed);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrGenre",
				TitleLocalizations: Localizations("Genre"),
				SeedRows: [
					new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("Fiction")
					})
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results.Should().HaveCount(2,
			because: "a create-succeeded / inline-seed-failed op emits a completed create row and a failed seed row");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "the first row is the completed create it followed");
		response.Results[0].Status.Should().Be("completed",
			because: "the create applied server-side before the seeding failed");
		response.Results[0].OperationIndex.Should().Be(0,
			because: "the create is the first (index 0) batch operation");
		response.Results[0].Success.Should().BeTrue(
			because: "the create step succeeded before the seeding failed");
		response.Results[1].Type.Should().Be("seed-data",
			because: "the second row is the inline seed reported under the canonical seed-data type");
		response.Results[1].Status.Should().Be("failed",
			because: "the inline seeding failed");
		response.Results[1].OperationIndex.Should().Be(0,
			because: "the failed seed row shares the operation-index of the create it followed");
		response.Results[1].Success.Should().BeFalse(
			because: "the inline seeding failed");
	}

	[Test]
	[Category("Unit")]
	[Description("A two-op batch where op0's inline seed fails lists the untouched op1 in not-run-operation-indexes starting at abortedAtIndex+1, and the resume plan carries the seed-only resume plus the not-run op (ENG-93374 AC2).")]
	public async Task SchemaSync_InlineSeed_Failure_TwoOps_Should_List_Remaining_Op_As_NotRun() {
		// Arrange
		var logger = new TestLogger();
		var scriptedCreate = new ScriptedCreateEntitySchemaCommand(logger, Success());
		var scriptedSeed = new ScriptedCreateDataBindingDbCommand(logger, Fail("Seeding failed: duplicate key."));
		var scriptedUpdate = new ScriptedUpdateEntitySchemaCommand(logger, Success());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(scriptedCreate);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(scriptedSeed);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(scriptedUpdate);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create), retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrGenre",
					TitleLocalizations: Localizations("Genre"),
					SeedRows: [
						new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
							["Name"] = ToJsonElement("Fiction")
						})
					]),
				new SchemaSyncOperation("update-entity", "UsrBooks",
					UpdateOperations: [new UpdateEntitySchemaOperationArgs(Action: "add", ColumnName: "UsrPages", Type: "Integer")])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "op0's inline seed failed, so the batch is not fully successful");
		response.Results.Should().HaveCount(2,
			because: "op0 emits the completed create and the failed seed; op1 never runs");
		response.Results[0].Status.Should().Be("completed",
			because: "op0's create applied server-side before its seeding failed");
		response.Results[1].Type.Should().Be("seed-data",
			because: "op0's failed inline seed is reported under the canonical seed-data type");
		response.Results[1].Status.Should().Be("failed",
			because: "op0's inline seeding failed");
		scriptedUpdate.Invocations.Should().Be(0,
			because: "the batch aborts on op0's seed failure before op1 runs");
		response.ResumePlan.Should().NotBeNull(
			because: "a mid-batch abort must emit a resume plan for the failed and not-run operations");
		response.ResumePlan!.NotRunOperationIndexes.Should().Equal([1],
			because: "op1 (index 1) never ran and must be listed starting at abortedAtIndex+1");
		response.ResumePlan.Operations.Should().HaveCount(2,
			because: "the resume plan carries the seed-only resume for op0 plus the not-run op1");
		response.ResumePlan.Operations[0].Type.Should().Be("seed-data",
			because: "op0's create already applied, so its resume is a seed-only op, never a recreate");
		response.ResumePlan.Operations[1].Type.Should().Be("update-entity",
			because: "the untouched op1 is echoed re-submittable after the failed op");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes the additive response fields with their kebab-case JSON names and omits resume-plan/attempts when not applicable, preserving the wire contract (ENG-93374).")]
	public async Task SchemaSyncResponse_Should_Serialize_Additive_Fields_With_Stable_Contract() {
		// Arrange
		var completed = new SchemaSyncOperationResult {
			Type = "create-lookup", SchemaName = "UsrGenre", Success = true, Status = "completed", OperationIndex = 0
		};
		var fullSuccess = new SchemaSyncResponse { Success = true, Results = [completed] };
		var failed = new SchemaSyncOperationResult {
			Type = "create-lookup", SchemaName = "UsrGenre", Success = false, Status = "failed", OperationIndex = 0, Attempts = 3, Error = "boom"
		};
		var midAbort = new SchemaSyncResponse {
			Success = false,
			Results = [failed],
			ResumePlan = new SchemaSyncResumePlan {
				Instruction = "resubmit",
				FailedOperation = new SchemaSyncResumeFailure(0, "create-lookup", "UsrGenre", "boom"),
				NotRunOperationIndexes = [1],
				Operations = [new SchemaSyncOperation("update-entity", "UsrBooks")]
			}
		};

		// Act
		string fullSuccessJson = System.Text.Json.JsonSerializer.Serialize(fullSuccess);
		string midAbortJson = System.Text.Json.JsonSerializer.Serialize(midAbort);

		// Assert
		fullSuccessJson.Should().Contain("\"status\":\"completed\"",
			because: "each result must expose the kebab/lower-case status field");
		fullSuccessJson.Should().Contain("\"operation-index\":0",
			because: "the operation-index must serialize with its kebab-case name");
		fullSuccessJson.Should().NotContain("resume-plan",
			because: "a fully-successful response must omit the resume-plan block");
		fullSuccessJson.Should().NotContain("attempts",
			because: "attempts must be omitted when the operation was not retried");
		fullSuccessJson.Should().NotContain("dataforge",
			because: "the dataforge block must be omitted when null, preserving the existing contract");
		midAbortJson.Should().Contain("\"resume-plan\"",
			because: "a mid-batch abort must serialize the resume-plan block with its kebab-case name");
		midAbortJson.Should().Contain("\"failed-operation\"",
			because: "the resume plan must expose the failed-operation summary");
		midAbortJson.Should().Contain("\"not-run-operation-indexes\":[1]",
			because: "the resume plan must list the not-run operation indexes with the kebab-case name");
		midAbortJson.Should().Contain("\"attempts\":3",
			because: "attempts must serialize when the operation was retried");
	}

	private static AttemptOutcome Success() => new(0, null, null);

	private static AttemptOutcome Fail(string message) => new(1, message, null);

	private static AttemptOutcome Transient(string message) => new(1, message, null);

	[Test]
	[Category("Unit")]
	[Description("Streams a per-operation stage marker before each operation and before the seed step, in batch order (ENG-93087).")]
	public void ExecuteBatch_Should_Stream_Ordered_Stage_Markers_When_Operations_Succeed() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-entity", "UsrAlpha",
					TitleLocalizations: Localizations("Alpha"),
					SeedRows: [
						new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
							["Name"] = ToJsonElement("New")
						})
					]),
				new SchemaSyncOperation("create-lookup", "UsrBeta", TitleLocalizations: Localizations("Beta"))
			]);
		var markers = new List<string>();

		// Act
		SchemaSyncResponse response = tool.ExecuteBatch(args, markers.Add);

		// Assert
		response.Success.Should().BeTrue(
			because: "every operation in the batch returned exit code 0");
		markers.Should().Equal(
			["1/2: create-entity UsrAlpha", "1/2: seed-data UsrAlpha", "2/2: create-lookup UsrBeta"],
			because: "sync-schemas must stream one marker per operation plus one before the seed step, in batch order");
	}

	[Test]
	[Category("Unit")]
	[Description("Does not stream a marker for a later operation when an earlier operation fails (stop-on-failure).")]
	public void ExecuteBatch_Should_Not_Stream_Later_Marker_When_Earlier_Operation_Fails() {
		// Arrange
		var failingCreateCommand = new FakeCreateEntitySchemaCommand(exitCode: 1);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(failingCreateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-entity", "UsrAlpha", TitleLocalizations: Localizations("Alpha")),
				new SchemaSyncOperation("create-lookup", "UsrBeta", TitleLocalizations: Localizations("Beta"))
			]);
		var markers = new List<string>();

		// Act
		SchemaSyncResponse response = tool.ExecuteBatch(args, markers.Add);

		// Assert
		response.Success.Should().BeFalse(
			because: "the first operation returned a non-zero exit code");
		markers.Should().Contain("1/2: create-entity UsrAlpha",
			because: "the first operation's marker is streamed before it runs");
		markers.Should().NotContain(marker => marker.Contains("2/2", StringComparison.Ordinal),
			because: "sync-schemas must stop on the first failure and never announce a later operation");
	}

	[Test]
	[Category("Unit")]
	[Description("Aborts the batch and never resolves the second operation's backend command when cancellation is signalled mid-batch after the first operation's marker (ENG-93087).")]
	public void ExecuteBatch_Should_Abort_Remaining_Operations_When_Cancelled_MidBatch() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-entity", "UsrAlpha", TitleLocalizations: Localizations("Alpha")),
				new SchemaSyncOperation("create-lookup", "UsrBeta", TitleLocalizations: Localizations("Beta"))
			]);
		using var cts = new System.Threading.CancellationTokenSource();
		Action<string> reportStage = marker => {
			if (marker.Contains("1/2", StringComparison.Ordinal)) {
				cts.Cancel();
			}
		};

		// Act
		Action act = () => tool.ExecuteBatch(args, reportStage, cts.Token);

		// Assert
		FluentActions.Invoking(act).Should().Throw<OperationCanceledException>(
			because: "a cancellation signalled after the first operation's marker must abort the batch on the calling thread");
		commandResolver.DidNotReceive().Resolve<CreateEntitySchemaCommand>(
			Arg.Is<CreateEntitySchemaOptions>(options => options.SchemaName == "UsrBeta"));
	}

	[Test]
	[Category("Unit")]
	[Description("Creates the schema and ensures the Lookups registration when the convergence classifier reports the schema is absent.")]
	public async Task ExecuteCreateSchema_ShouldReturnCreatedOutcomeAndEnsureRegistration_WhenSchemaAbsent() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "an absent schema must be created successfully");
		response.Results[0].Outcome.Should().Be("created",
			because: "the created outcome discriminator must be surfaced for an absent schema");
		fakeCreateCommand.CapturedOptions.Should().NotBeNull(
			because: "the create path must run when the schema is absent");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status");
	}

	[Test]
	[Category("Unit")]
	[Description("Adds only the missing columns via the update-entity add-column path without recreating the schema when the classifier reports a same-package subset.")]
	public async Task ExecuteCreateSchema_ShouldAddOnlyMissingColumnsWithoutRecreate_WhenSchemaExistsWithSubset() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Reconcile,
			columnsToAdd: [new CreateEntitySchemaColumnArgs("UsrExtra", "Text", Localizations("Extra"))]);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "adding a missing column to an existing schema should succeed");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "an existing schema with a missing column must report the reconciled outcome");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "CreateEntitySchemaCommand is create-only and must never recreate an existing schema");
		fakeUpdateCommand.CapturedOptions.Should().NotBeNull(
			because: "missing columns are added through the update-entity add-column path");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrExtra\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"add\"", StringComparison.Ordinal),
			because: "only the single missing column must be added, as an add operation");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status");
	}

	[Test]
	[Category("Unit")]
	[Description("Applies the classifier's ColumnsToModify delta (the redirect of an inherited lookup) through the update-entity write path on the create/reconcile branch.")]
	public async Task ExecuteCreateSchema_ShouldApplyModifyDelta_WhenClassifierSurfacesColumnsToModify() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Reconcile,
			columnsToModify: [new UpdateEntitySchemaOperationArgs("modify", "UsrScore", ReferenceSchemaName: "UsrScoreKind")]);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "redirecting an inherited lookup of an existing schema must succeed");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "a modify-only reconcile still reports the reconciled outcome");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "a modify-only reconcile must never recreate the schema");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrScore\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"modify\"", StringComparison.Ordinal),
			because: "the classifier's ColumnsToModify delta must now be applied through the update-entity write path");
	}

	[TestCase("create-lookup")]
	[TestCase("create-entity")]
	[Category("Unit")]
	[Description("A create that names an existing column with another type changes nothing: no save, no Lookups registration, no seed rows, and the batch stops with a collision that names the column and both types.")]
	public async Task SchemaSync_ShouldChangeNothing_WhenCreateNamesExistingColumnWithAnotherType(string operationType) {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", operationType, ExistingColumns(("UsrCode", "Integer")));
		SchemaSyncTool tool = fakes.Tool(ConsoleLogger.Instance);
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation(operationType, "UsrTodo", TitleLocalizations: Localizations("Todo"),
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrCode", "Text", Localizations("Code")),
					new CreateEntitySchemaColumnArgs("UsrNew", "Text", Localizations("New"))
				],
				SeedRows: [new SchemaSyncSeedRow(new Dictionary<string, JsonElement>())]),
			new SchemaSyncOperation("create-entity", "UsrLater", TitleLocalizations: Localizations("Later"))
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(because: "the create can't give the column the requested type");
		SchemaSyncOperationResult result = response.Results.Should().ContainSingle(
			because: "neither the seed rows nor the next operation may run").Subject;
		result.Outcome.Should().Be("collision", because: "an existing column has another type");
		result.Error.Should().Contain("'UsrCode' exists as 'Integer' but was requested as 'Text'",
			because: "the caller needs both types to decide");
		result.Error.Should().Contain("update-entity", because: "a create has no modify; the caller must learn which operation does");
		result.CollisionInfo.Should().BeNull(because: "collision-info names the package of a colliding schema, and only a column collides");
		result.Attempts.Should().BeNull(because: "a collision is not a transient fault, so it is not retried");
		fakes.Update.CapturedOptions.Should().BeNull(because: "no column may be changed or added");
		fakes.Create.Invocations.Should().Be(0, because: "the schema exists");
		fakes.Registration.DidNotReceiveWithAnyArgs().EnsureLookupRegistration(default, default, default);
		response.ResumePlan.FailedOperation.OperationIndex.Should().Be(0,
			because: "the caller has to correct the refused create and send it again with the rest");
	}

	[TestCase("create-lookup")]
	[TestCase("create-entity")]
	[Category("Unit")]
	[Description("A create whose answer was lost is satisfied on the retry: the types it asked for read back in other words, and a File column reads back as Binary, yet nothing collides with the create's own columns.")]
	public async Task SchemaSync_ShouldConverge_WhenCreateAnswerWasLost(string operationType) {
		// Arrange
		var logger = new TestLogger();
		ExistingSchemaFakes fakes = new("UsrTodo", operationType,
			ExistingColumns(("UsrCode", "ShortText"), ("UsrDay", "DateTime"), ("UsrDocument", "Binary")),
			ExistingColumns(("UsrCode", "ShortText"), ("UsrDay", "DateTime"), ("UsrDocument", "File")),
			logger, absentOnFirstRead: true, Transient("One or more errors occurred. (No such host is known.)"));
		SchemaSyncTool tool = fakes.Tool(logger);
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation(operationType, "UsrTodo", TitleLocalizations: Localizations("Todo"),
				Columns: [
					new CreateEntitySchemaColumnArgs("UsrCode", "text50", Localizations("Code")),
					new CreateEntitySchemaColumnArgs("UsrDay", "Date", Localizations("Day")),
					new CreateEntitySchemaColumnArgs("UsrDocument", "File", Localizations("Document"))
				])
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Error.Should().BeNull(because: "the first attempt created exactly these columns");
		response.Results[0].Outcome.Should().Be("already-satisfied", because: "nothing is left to change");
		response.Results[0].Attempts.Should().Be(2, because: "the lost answer is retried once");
		fakes.Create.Invocations.Should().Be(1, because: "the schema must not be created twice");
		fakes.Update.CapturedOptions.Should().BeNull(because: "no type may be changed on the retry");
	}

	[TestCase("UsrCode ", "Text", "already-satisfied")]
	[TestCase("UsrCode ", "Integer", "collision")]
	[TestCase("UsrCode", "Integer", "collision")]
	[Category("Unit")]
	[Description("An update-entity add finds the existing column when the requested name has a stray space, instead of adding a second column.")]
	public async Task SchemaSync_ShouldFindTheColumn_WhenAddNameHasStraySpace(string name, string type, string expected) {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", "create-entity", ExistingColumns(("UsrCode", "Text")));
		SchemaSyncTool tool = fakes.Tool(ConsoleLogger.Instance);
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrTodo",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("add", name, Type: type)])
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be(expected, because: "the space is not part of the column's name");
		fakes.Update.CapturedOptions.Should().BeNull(because: "the column exists, so nothing may be saved");
	}

	[Test]
	[Category("Unit")]
	[Description("An add is compared with the type an earlier modify of the same operation writes: Date is written as DateTime, so a following DateTime add is satisfied.")]
	public async Task SchemaSync_ShouldCompareWithTheModifiedType_WhenAddFollowsModify() {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", "create-entity", ExistingColumns(("UsrDay", "8")));
		SchemaSyncTool tool = fakes.Tool(ConsoleLogger.Instance);
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrTodo", UpdateOperations: [
				new UpdateEntitySchemaOperationArgs("modify", "UsrDay", Type: "Date"),
				new UpdateEntitySchemaOperationArgs("add", "UsrDay", Type: "DateTime")
			])
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be("reconciled", because: "the modify is sent and the add is satisfied by it");
		fakes.Update.CapturedOptions.Operations.Should().ContainSingle(because: "only the modify is left to send");
	}

	[Test]
	[Category("Unit")]
	[Description("The column name is sent to the site without stray spaces, as the create sends it.")]
	public void BuildOperationPayload_ShouldTrimColumnName() {
		// Act
		Dictionary<string, object> payload = UpdateEntitySchemaTool.BuildOperationPayload(
			new UpdateEntitySchemaOperationArgs("remove", " UsrCode "), "operation");

		// Assert
		payload["column-name"].Should().Be("UsrCode", because: "a saved name with a space would be another column");
	}

	[TestCase("File", "already-satisfied")]
	[TestCase("Binary", "collision")]
	[Category("Unit")]
	[Description("An update-entity add that is sent again for a File column is satisfied, although the merged read reports the column as Binary; a Binary add on it collides.")]
	public async Task SchemaSync_ShouldCompareTheStoredType_WhenUpdateEntityAddsFileColumnAgain(string requested, string expected) {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", "create-entity",
			ExistingColumns(("UsrDocument", "Binary")), ExistingColumns(("UsrDocument", "File")));
		SchemaSyncTool tool = fakes.Tool(ConsoleLogger.Instance);
		SchemaSyncArgs args = new("dev", "UsrPkg", [
			new SchemaSyncOperation("update-entity", "UsrTodo",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("add", "UsrDocument", Type: requested)])
		]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be(expected, because: "the column is stored as File");
		fakes.Update.CapturedOptions.Should().BeNull(because: "an add never changes an existing column");
	}

	[Test]
	[Category("Unit")]
	[Description("Ensures the Lookups registration on the already-exists path (moved out of the freshly-created branch) when the classifier reports the schema is already satisfied.")]
	public async Task ExecuteCreateSchema_ShouldEnsureLookupRegistrationOnAlreadyExistsPath_WhenRegistrationMissing() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.AlreadySatisfied));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "an already-satisfied schema requires no mutation and must succeed");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "a schema that already matches the requested shape must report already-satisfied");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "an already-satisfied schema must not be recreated");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "an already-satisfied schema has no columns to add");
		registrationService.Received(1).EnsureLookupRegistration("UsrPkg", "UsrTodoStatus", "Todo Status");
	}

	[Test]
	[Category("Unit")]
	[Description("Cross-package pre-existing schema is surfaced pre-emptively as a collision without ever calling create.")]
	public async Task ExecuteCreateSchema_ShouldFailWithCollisionAndNotCallCreate_WhenSchemaInDifferentPackage() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Collision,
			collisionPackageName: "OtherPkg",
			error: "Error: schema 'UsrTodoStatus' already exists in package 'OtherPkg'.");
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeFalse(
			because: "a cross-package name collision is a durable failure, not a success");
		response.Results[0].Outcome.Should().Be("collision",
			because: "the collision outcome discriminator must be surfaced to callers");
		response.Results[0].CollisionInfo.Should().NotBeNull(
			because: "the owning package must be machine-readable");
		response.Results[0].CollisionInfo!.ExistingPackageName.Should().Be("OtherPkg",
			because: "the collision info must name the owning package");
		response.Results[0].Error.Should().StartWith("Error:",
			because: "errors must be user-friendly Error: {message} strings");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "the collision must be detected pre-emptively — create is never attempted (no masked collision)");
	}

	[Test]
	[Category("Unit")]
	[Description("Stops the batch on the first operation when a create collision is detected and never runs the following operation.")]
	public async Task SchemaSync_ShouldStopOnFirstFailure_WhenCreateCollisionDetected() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		ISchemaConvergenceService convergence = Convergence(
			SchemaConvergenceOutcome.Collision,
			collisionPackageName: "OtherPkg",
			error: "Error: schema 'UsrFirst' already exists in package 'OtherPkg'.");
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrFirst", TitleLocalizations: Localizations("First")),
				new SchemaSyncOperation("create-lookup", "UsrSecond", TitleLocalizations: Localizations("Second"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a collision on the first operation fails the batch");
		response.Results.Should().HaveCount(1,
			because: "stop-on-first-failure must prevent the second operation from running");
		response.Results[0].SchemaName.Should().Be("UsrFirst",
			because: "only the first (failing) operation result should be present");
		fakeCreateCommand.CapturedOptions.Should().BeNull(
			because: "the collision is pre-emptive, so no create is attempted on either operation");
	}

	[Test]
	[Category("Unit")]
	[Description("Omits the outcome field from the serialized result when the outcome is null so the existing wire shape is preserved.")]
	public void SchemaSyncOperationResult_ShouldOmitOutcomeField_WhenOutcomeIsNull() {
		// Arrange
		SchemaSyncOperationResult result = new() {
			Type = "create-lookup",
			SchemaName = "UsrTodoStatus",
			Success = true,
			Outcome = null
		};

		// Act
		string json = System.Text.Json.JsonSerializer.Serialize(result);

		// Assert
		json.Should().NotContain("\"outcome\"",
			because: "the outcome field is JsonIgnoreCondition.WhenWritingNull, so a null outcome must not appear on the wire");
	}

	[Test]
	[Category("Unit")]
	[Description("Adds a requested column that is absent on the server and reports the reconciled outcome (FR-04, AC-FR04).")]
	public async Task ExecuteUpdateEntity_ShouldAddColumn_WhenRequestedColumnAbsent() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [new CreateEntitySchemaColumnArgs("UsrExtra", "Text", Localizations("Extra"))])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "adding an absent column must succeed");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "an update-entity that applies a delta reports the reconciled outcome");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrExtra\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"add\"", StringComparison.Ordinal),
			because: "the absent column must be issued as a single add operation");
	}

	[Test]
	[Category("Unit")]
	[Description("Converges a requested column that is present but of a different type into a modify for exactly that column (FR-04, AC-FR04). The request uses an explicit modify: post-ENG-93807-review only a modify converges a type divergence, an add there collides.")]
	public async Task ExecuteUpdateEntity_ShouldModifyColumn_WhenRequestedColumnPresentButDifferent() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrScore", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("modify", "UsrScore", Type: "Integer")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "modifying a differing column must succeed");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "an update-entity that applies a delta reports the reconciled outcome");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrScore\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"modify\"", StringComparison.Ordinal),
			because: "a present-but-different column must be converged via a modify for exactly that column");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns already-satisfied and never calls the update command when every requested column is present and identical (FR-05, AC-05, residual hole b).")]
	public async Task ExecuteUpdateEntity_ShouldReturnAlreadySatisfiedAndNotCallUpdate_WhenColumnsIdentical() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrExtra", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [new CreateEntitySchemaColumnArgs("UsrExtra", "Text", Localizations("Extra"))])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "an already-applied change on replay must be reported as a success, not a failure");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "an empty reconcile delta must report already-satisfied");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "no duplicate mutation may be issued when the requested columns already match");
	}

	[Test]
	[Category("Unit")]
	[Description("Treats a remove of an already-absent column as a satisfied ensure-absent no-op with no mutation issued (FR-04, AC-06).")]
	public async Task ExecuteUpdateEntity_ShouldTreatRemoveAsSuccess_WhenColumnAlreadyAbsent() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("remove", "UsrGone")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "remove means ensure-absent, and the column is already absent");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "an ensure-absent remove of an absent column leaves an empty delta");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "no remove mutation may be issued for an already-absent column");
	}

	[Test]
	[Category("Unit")]
	[Description("Issues a remove for a requested column that is present on the server (FR-04).")]
	public async Task ExecuteUpdateEntity_ShouldIssueRemove_WhenRequestedRemoveColumnPresent() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrObsolete", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [new UpdateEntitySchemaOperationArgs("remove", "UsrObsolete")])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "removing a present column must succeed");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "issuing a remove delta reports the reconciled outcome");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrObsolete\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"remove\"", StringComparison.Ordinal),
			because: "the present column must be issued as a single remove operation");
	}

	[Test]
	[Category("Unit")]
	[Description("Leaves columns not named in the request out of the delta — no delete-unlisted reconcile (FR-04, AC-07).")]
	public async Task ExecuteUpdateEntity_ShouldLeaveUnlistedColumnsOutOfDelta_WhenReconciling() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		// The schema already has UsrExisting, which the request never names; only UsrNew is requested.
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrExisting", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [new CreateEntitySchemaColumnArgs("UsrNew", "Text", Localizations("New"))])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "adding the single named column must succeed");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrNew\"", StringComparison.Ordinal),
			because: "only the requested column belongs to the delta");
		fakeUpdateCommand.CapturedOptions.Operations.Should().NotContain(
			operation => operation.Contains("UsrExisting", StringComparison.Ordinal),
			because: "a column not named in the request must never enter the delta — no delete-unlisted reconcile");
	}

	[Test]
	[Category("Unit")]
	[Description("Emits exactly the computed delta (one add, one modify) and drops the identical column when column states are mixed (FR-04, AC-FR04). The type-divergent column is sent as an EXPLICIT modify — post-ENG-93807-review an add of a present different-type column is a collision, not an implicit modify.")]
	public async Task ExecuteUpdateEntity_ShouldEmitExactlyComputedDelta_WhenColumnStatesMixed() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrDiff", "Text"), ("UsrSame", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrAbsent", Type: "Text"),
					new UpdateEntitySchemaOperationArgs("modify", "UsrDiff", Type: "Integer"),
					new UpdateEntitySchemaOperationArgs("add", "UsrSame", Type: "Text")
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "a non-empty mixed delta reports the reconciled outcome");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().HaveCount(2,
			because: "only the absent column (add) and the differing column (modify) belong to the delta");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrAbsent\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"add\"", StringComparison.Ordinal),
			because: "the absent column must be added");
		fakeUpdateCommand.CapturedOptions.Operations.Should().Contain(
			operation => operation.Contains("\"column-name\":\"UsrDiff\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"modify\"", StringComparison.Ordinal),
			because: "the differing column must be modified");
		fakeUpdateCommand.CapturedOptions.Operations.Should().NotContain(
			operation => operation.Contains("UsrSame", StringComparison.Ordinal),
			because: "the identical column produces no mutation");
	}

	[Test]
	[Category("Unit")]
	[Description("Surfaces a per-column type incompatibility on an EXPLICIT modify as a modify-conflict (success:false, Error, outcome not collision) and preserves stop-on-first-failure (FR-04, AC-ERR). A backend-rejected modify stays a modify-conflict — only an add of a present different-type column is a collision.")]
	public async Task ExecuteUpdateEntity_ShouldFailWithModifyConflictNotCollision_WhenColumnTypeIncompatible() {
		// Arrange
		TestLogger logger = new();
		var failingUpdateCommand = new FakeUpdateEntitySchemaCommand(logger, exitCode: 1, messages: ["Cannot change column type from Text to Integer."]);
		var secondUpdateCommand = new FakeUpdateEntitySchemaCommand();
		int resolveCount = 0;
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(_ => resolveCount++ == 0 ? failingUpdateCommand : secondUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrScore", "Text"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("update-entity", "UsrTodoList",
					UpdateOperations: [new UpdateEntitySchemaOperationArgs("modify", "UsrScore", Type: "Integer")]),
				new SchemaSyncOperation("update-entity", "UsrOther",
					Columns: [new CreateEntitySchemaColumnArgs("UsrLate", "Text", Localizations("Late"))])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeFalse(
			because: "an incompatible per-column modify that the backend rejects is a failure");
		response.Results[0].Error.Should().Contain("Cannot change column type",
			because: "the user-friendly modify-conflict message must be surfaced");
		response.Results[0].Outcome.Should().NotBe("collision",
			because: "a per-column modify-conflict is not a whole-schema collision");
		response.Results.Should().HaveCount(1,
			because: "stop-on-first-failure must prevent the second update-entity operation from running");
		secondUpdateCommand.CapturedOptions.Should().BeNull(
			because: "the second operation must not execute after the first fails");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns already-satisfied and issues no mutation when the requested type token (text50) matches the server's divergent friendly read-back name (ShortText) on replay (SM-02/AC-05, ordinal-normalized comparison).")]
	public async Task ExecuteUpdateEntity_ShouldReturnAlreadySatisfied_WhenRequestedTypeTokenMatchesFriendlyReadbackName() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		// The column was created as 'text50' and is read back with the divergent friendly name 'ShortText'.
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrNote", "ShortText"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [new CreateEntitySchemaColumnArgs("UsrNote", "text50", Localizations("Note"))])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "a byte-different but type-equivalent read-back must not turn an already-applied add into a failure");
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "text50 and its ShortText read-back denote the same DataValueType, so the delta is empty");
		fakeUpdateCommand.CapturedOptions.Should().BeNull(
			because: "a divergent friendly read-back name must not force a spurious re-issue on replay (SM-02: zero new mutations)");
	}

	[Test]
	[Category("Unit")]
	[Description("Forwards an explicit modify of a present, matching-type column unconditionally so caption/flag changes are preserved (add-shape reconciles by type only).")]
	public async Task ExecuteUpdateEntity_ShouldForwardExplicitModify_WhenColumnPresentWithMatchingType() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(),
			Convergence(existingColumns: ExistingColumns(("UsrScore", "Integer"))));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("modify", "UsrScore", Type: "Integer") { IsRequired = true }
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "an explicit modify of a present column must succeed");
		response.Results[0].Outcome.Should().Be("reconciled",
			because: "an explicit modify is forwarded as a delta even when only non-type attributes change");
		fakeUpdateCommand.CapturedOptions!.Operations.Should().ContainSingle(
			operation => operation.Contains("\"column-name\":\"UsrScore\"", StringComparison.Ordinal)
				&& operation.Contains("\"action\":\"modify\"", StringComparison.Ordinal),
			because: "an explicit modify is the channel for non-type attribute changes and must be forwarded unconditionally");
	}

	// ------------------------------------------------------------------------------------------------
	#region Ambiguous-failure re-run class (AC-03 - SM-01c/SM-02c counter-metric)
	// ------------------------------------------------------------------------------------------------
	// AC-03 (the thesis): re-submitting an identical batch after an ambiguous/lost-response failure must
	// CONVERGE - an already-applied convergent operation replays as created/reconciled/already-satisfied
	// with NO masked failure and NO duplicate or rejected mutation. The full re-run matrix for the
	// convergent create/update paths IS the SM-01c/SM-02c counter-metric; keeping every cell green is the
	// guard. Rather than physically relocate the (already-green) discriminating tests introduced in
	// Stories 1/2/3, this region is the authoritative MANIFEST mapping each matrix cell to the test that
	// covers it, plus the genuinely-missing read-budget cells added below.
	//
	//   create-lookup/entity | created             -> ExecuteCreateSchema_ShouldReturnCreatedOutcomeAndEnsureRegistration_WhenSchemaAbsent
	//                        | reconciled (add)     -> ExecuteCreateSchema_ShouldAddOnlyMissingColumnsWithoutRecreate_WhenSchemaExistsWithSubset
	//                        | reconciled (redirect) -> ExecuteCreateSchema_ShouldApplyModifyDelta_WhenClassifierSurfacesColumnsToModify
	//                        | already-satisfied    -> ExecuteCreateSchema_ShouldEnsureLookupRegistrationOnAlreadyExistsPath_WhenRegistrationMissing
	//                        | collision            -> ExecuteCreateSchema_ShouldFailWithCollisionAndNotCallCreate_WhenSchemaInDifferentPackage
	//                        | collision (stop)     -> SchemaSync_ShouldStopOnFirstFailure_WhenCreateCollisionDetected
	//                        | collision (column)   -> SchemaSync_ShouldChangeNothing_WhenCreateNamesExistingColumnWithAnotherType
	//                        | lost answer          -> SchemaSync_ShouldConverge_WhenCreateAnswerWasLost
	//   update-entity        | reconciled (add)     -> ExecuteUpdateEntity_ShouldAddColumn_WhenRequestedColumnAbsent
	//                        | reconciled (modify)  -> ExecuteUpdateEntity_ShouldModifyColumn_WhenRequestedColumnPresentButDifferent
	//                        | reconciled (remove)  -> ExecuteUpdateEntity_ShouldIssueRemove_WhenRequestedRemoveColumnPresent
	//                        | already-satisfied    -> ExecuteUpdateEntity_ShouldReturnAlreadySatisfiedAndNotCallUpdate_WhenColumnsIdentical
	//                        | no-op / remove-absent -> ExecuteUpdateEntity_ShouldTreatRemoveAsSuccess_WhenColumnAlreadyAbsent
	//                        | idempotent type-eq   -> ExecuteUpdateEntity_ShouldReturnAlreadySatisfied_WhenRequestedTypeTokenMatchesFriendlyReadbackName
	//                        | no delete-unlisted   -> ExecuteUpdateEntity_ShouldLeaveUnlistedColumnsOutOfDelta_WhenReconciling
	//
	// The SERVER-side read-count budget (AC-BUDGET: 1 create-only / 2 reconcile) is proven at the service
	// tier in SchemaConvergenceServiceTests (Classify_ShouldReadSchemaExactlyOnce_WhenSchemaIsAbsent /
	// Classify_ShouldReadSchemaTwice_WhenSchemaExistsInTargetPackage). The two tests below add the
	// remaining TOOL-tier cell: the clean path adds ZERO extra MCP round-trips and performs NO post-write
	// verify read-back (exactly one state read per operation, and none after the mutation).

	[Test]
	[Category("Unit")]
	[Description("Reads server state exactly once (a single Classify) and performs no post-write verify read-back on the clean create path, so the convergent create adds zero extra MCP round-trips (AC-BUDGET, round-trip formulation per OI-01).")]
	public async Task SchemaSync_CreateLookup_ShouldClassifyOnceAndNotReadBackAfterWrite_WhenSchemaCreatedCleanly() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ILookupRegistrationService registrationService = Substitute.For<ILookupRegistrationService>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(registrationService);
		ISchemaConvergenceService convergence = Convergence(SchemaConvergenceOutcome.Create);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "a clean create must succeed");
		convergence.Received(1).Classify(Arg.Any<SchemaConvergenceTarget>());
		convergence.DidNotReceive().ReadColumns(Arg.Any<string>(), Arg.Any<string>());
	}

	[Test]
	[Category("Unit")]
	[Description("Reads the current columns exactly once (a single ReadColumns) and performs no post-write verify read-back on the clean update-entity reconcile path, so it adds zero extra MCP round-trips (AC-BUDGET, round-trip formulation per OI-01).")]
	public async Task SchemaSync_UpdateEntity_ShouldReadColumnsOnceAndNotReadBackAfterWrite_WhenReconcilingCleanly() {
		// Arrange
		var fakeUpdateCommand = new FakeUpdateEntitySchemaCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("update-entity", "UsrTodoList",
				Columns: [new CreateEntitySchemaColumnArgs("UsrExtra", "Text", Localizations("Extra"))])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Success.Should().BeTrue(
			because: "a clean update reconcile must succeed");
		convergence.Received(1).ReadColumns("dev", "UsrTodoList");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	#endregion

	#region Field-shape rejection (issue #1303)

	[Test]
	[Category("Unit")]
	[Description("Rejects an operation that carries the rows under the 'seed-data' PROPERTY key, naming both the rename to 'seed-rows' and the fact that seed-data is an operation TYPE, and applies nothing (issue #1303 A1).")]
	public async Task SchemaSync_ShouldRejectSeedDataProperty_WhenRowsAreSentUnderTheWrongKey() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["seed-data"] = ToJsonElement("New")
					}
				}
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "rows sent under an unbindable key must fail loudly instead of reporting a created schema with no rows");
		response.Results[0].Status.Should().Be("failed",
			because: "a field-shape rejection is a failed operation");
		response.Results[0].Error.Should().Contain("'seed-data' -> 'seed-rows'",
			because: "the caller must be told the exact rename to apply");
		response.Results[0].Error.Should().Contain("is an operation TYPE",
			because: "'seed-data' is a legitimate value of 'type', so the hint must say which of the two the caller got wrong");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
		commandResolver.DidNotReceive().Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects an operation that carries 'name' instead of 'schema-name' with the rename hint, and never leaks the find-entity-schema CLI switches into the MCP answer (issue #1303 C2).")]
	public async Task SchemaSync_ShouldRejectNameProperty_WithoutLeakingCliSwitches() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", null!,
					TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["name"] = ToJsonElement("UsrTodoStatus")
					}
				}
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an operation whose schema name did not bind must be rejected before any server call");
		response.Results[0].Error.Should().Contain("'name' -> 'schema-name'",
			because: "the caller must be told the exact rename to apply");
		response.Results[0].Error.Should().NotContain("--schema-name",
			because: "an MCP caller never used a CLI switch, so find-entity-schema's CLI message must not leak into the answer");
		response.Results[0].Error.Should().NotContain("--search-pattern",
			because: "an MCP caller never used a CLI switch, so find-entity-schema's CLI message must not leak into the answer");
		response.Results[0].Error.Should().NotContain("--uid",
			because: "an MCP caller never used a CLI switch, so find-entity-schema's CLI message must not leak into the answer");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	[Test]
	[Category("Unit")]
	[Description("Reports a genuinely unknown operation property under 'Unknown args' together with the valid-field hint (issue #1303).")]
	public async Task SchemaSync_ShouldReportUnknownOperationField_WithValidFieldHint() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["bogus-field"] = ToJsonElement("whatever")
					}
				}
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an unbindable operation property must fail loudly instead of being dropped by the JSON binder");
		response.Results[0].Error.Should().Contain("Unknown args: 'bogus-field'",
			because: "the unknown property must be named back to the caller");
		response.Results[0].Error.Should().Contain("Valid operation fields: type, schema-name",
			because: "the rejection must list the accepted operation fields so the caller can correct the call in one round-trip");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	[Test]
	[Category("Unit")]
	[Description("REGRESSION: the legacy 'operation' key stays consumed by the tool itself, so the field-shape validator must not report it as an unknown or renameable field (issue #1303).")]
	public async Task SchemaSync_ShouldNotReportLegacyOperationKeyAsUnknownField_WhenTypeIsMissing() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation(null!, "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["operation"] = ToJsonElement("create-lookup")
					}
				}
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Results[0].Error.Should().NotContain("Unknown args",
			because: "'operation' is consumed by GetReportedOperationType/BuildUnknownOperationError and must never be reported as unbound");
		response.Results[0].Error.Should().NotContain("Rename:",
			because: "'operation' has its own dedicated legacy-field message and must not be routed through the alias-rename hint");
		response.Results[0].Error.Should().Contain("unsupported request field 'operation'",
			because: "the dedicated legacy-field message must still be the one the caller sees");
		response.Results[0].Type.Should().Be("create-lookup",
			because: "the legacy operation name must still bind for reporting purposes");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects an operation with a blank schema-name by naming the field, not the find-entity-schema CLI switches (issue #1303 C2).")]
	public async Task SchemaSync_ShouldRejectBlankSchemaName_WithFieldNameNotCliSwitches() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "   ", TitleLocalizations: Localizations("Todo Status"))]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an operation with no target schema name cannot be applied");
		response.Results[0].Error.Should().Contain("'schema-name' is required",
			because: "the rejection must name the MCP field the caller has to fill in");
		response.Results[0].Error.Should().NotContain("--schema-name",
			because: "the CLI switch vocabulary of FindEntitySchemaCommand must not reach an MCP caller");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	[Test]
	[Category("Unit")]
	[Description("A field-shape rejection excludes the failed operation from resume-plan.operations and tells the caller to correct the field names first (issue #1303).")]
	public async Task SchemaSync_ResumePlan_ShouldExcludeFailedOperation_WhenRejectedForFieldShape() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["seed-data"] = ToJsonElement("New")
					}
				},
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.ResumePlan.Should().NotBeNull(
			because: "a mid-batch abort must carry a resume plan");
		response.ResumePlan!.Operations.Should().HaveCount(1,
			because: "only the not-run operation may be echoed; the shape-rejected operation must not be replayed verbatim");
		response.ResumePlan.Operations[0].SchemaName.Should().Be("UsrGenre",
			because: "the single echoed operation must be the one that never ran");
		response.ResumePlan.NotRunOperationIndexes.Should().Equal([1],
			because: "operation index 1 never ran after the abort at index 0");
		response.ResumePlan.Instruction.Should().Contain("correct the field names",
			because: "the caller must be told to fix the field names before resubmitting the rejected operation");
	}

	[Test]
	[Category("Unit")]
	[Description("A seed-row validation failure (unlike a field-shape rejection) still echoes the failed operation in resume-plan.operations because it is resubmittable once the rows are corrected.")]
	public async Task SchemaSync_ResumePlan_ShouldEchoFailedOperation_WhenSeedRowValidationFails() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence());
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("seed-data", "UsrTodoStatus"),
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a seed-data operation without rows is invalid");
		response.ResumePlan.Should().NotBeNull(
			because: "a mid-batch abort must carry a resume plan");
		response.ResumePlan!.Operations.Should().HaveCount(2,
			because: "a seed-row failure is resubmittable verbatim, so the failed op is echoed alongside the not-run op");
		response.ResumePlan.Operations[0].SchemaName.Should().Be("UsrTodoStatus",
			because: "the failed seed-data operation itself must lead the resume plan");
		response.ResumePlan.Instruction.Should().Contain("Resubmit ONLY the operations in resume-plan.operations",
			because: "a resubmittable failure keeps the verbatim-resubmit instruction");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a camelCase top-level packageName with a rename hint and runs no operation at all (issue #1303).")]
	public async Task SchemaSync_ShouldRejectCamelCaseTopLevelArgs_WithRenameHint() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", null!,
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]) {
			ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
				["packageName"] = ToJsonElement("UsrPkg")
			}
		};

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a mis-keyed top-level field would otherwise run the whole batch against a null target");
		response.Results.Should().HaveCount(1,
			because: "the top-level rejection replaces the whole batch with one targeted validation result");
		response.Results[0].Type.Should().Be("sync-schemas",
			because: "the failure belongs to the call as a whole, not to a single operation");
		response.Results[0].Error.Should().Contain("'packageName' -> 'package-name'",
			because: "the caller must be told the exact rename to apply");
		response.Results[0].Error.Should().Contain("Nothing was applied",
			because: "the caller must know the batch had no server-side effect");
		response.Results[0].OperationIndex.Should().Be(SchemaSyncTool.NoOperationIndex,
			because: "the arguments were rejected before the operations array was materialized, so no operation was even examined — "
				+ "serializing operation-index 0 would tell a recovering agent that operations[0] is the culprit and invite it to resubmit from index 1");
		response.ResumePlan.Should().BeNull(
			because: "no operation ran, so there is nothing to resume — the whole call is resubmitted after the rename");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	[Test]
	[Category("Unit")]
	[Description("A MIS-KEYED operations array ('ops') is rejected by the alias branch with the exact rename, never the ArgumentNullException the ToList() used to throw. The null guard itself is pinned separately, by SchemaSync_ShouldRejectNullOperations_WithNoExtensionData (PR #1354 review round 2).")]
	public async Task SchemaSync_ShouldRejectOmittedOperations_WithoutThrowingArgumentNullException() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new("dev", "UsrPkg", null!) {
			ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
				["ops"] = ToJsonElement("[]")
			}
		};

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a mis-keyed operations array must be reported, not dropped");
		response.Results.Should().HaveCount(1,
			because: "the top-level rejection replaces the whole batch with one targeted validation result");
		response.Results[0].Type.Should().Be("sync-schemas",
			because: "the failure belongs to the call as a whole, not to a single operation");
		response.Results[0].Error.Should().Contain("'ops' -> 'operations'",
			because: "the caller must be told the exact rename to apply");
		response.Results[0].Error.Should().Contain("Nothing was applied",
			because: "the caller must know the batch had no server-side effect");
		response.Results[0].Error.Should().NotContain("Value cannot be null",
			because: "an opaque ArgumentNullException from Enumerable.ToList(null) is the unactionable answer this validation exists to remove — "
				+ "the alias branch returns before the materialization is reached");
		response.ResumePlan.Should().BeNull(
			because: "no operation ran, so there is nothing to resume");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
		commandResolver.DidNotReceive().Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("The payload #1303 describes: 'operations' simply OMITTED, with no unknown key at all. Nothing short-circuits, so the null guard is the only thing between the caller and Enumerable.ToList(null) — this is what pins that guard ABOVE the materialization (PR #1354 review round 2).")]
	public async Task SchemaSync_ShouldRejectNullOperations_WithNoExtensionData() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new("dev", "UsrPkg", null!);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an omitted operations array cannot be applied and must not be reported as success");
		response.Results.Should().HaveCount(1,
			because: "the top-level rejection replaces the whole batch with one targeted validation result");
		response.Results[0].Error.Should().Contain("'operations' is required and must be a non-empty array",
			because: "this is the caller-fixable text the guard exists to produce, and nothing else asserts it");
		response.Results[0].Error.Should().NotContain("Value cannot be null",
			because: "Enumerable.ToList(null) is the unactionable answer this validation exists to remove — "
				+ "moving the guard below the materialization must turn this test red");
		response.Results[0].OperationIndex.Should().Be(SchemaSyncTool.NoOperationIndex,
			because: "no operation was even examined, so index 0 would point a recovering agent at operations[0]");
		response.ResumePlan.Should().BeNull(
			because: "no operation ran, so there is nothing to resume");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
		commandResolver.DidNotReceive().Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("An EMPTY 'operations' array is rejected with the same valid-field hint the null branch carries, and applies nothing (PR #1354 review).")]
	public async Task SchemaSync_ShouldRejectEmptyOperations_WithTheValidFieldHint() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new("dev", "UsrPkg", []);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an empty batch applies nothing, so reporting success would be the wrong signal");
		response.Results.Should().HaveCount(1,
			because: "the top-level rejection replaces the whole batch with one targeted validation result");
		response.Results[0].Error.Should().Contain("'operations' is empty",
			because: "the caller must be told which field is at fault");
		response.Results[0].Error.Should().Contain("Valid fields: environment-name, package-name, operations, run-again.",
			because: "the empty-array branch must carry the same field hint the null branch does");
		response.Results[0].OperationIndex.Should().Be(SchemaSyncTool.NoOperationIndex,
			because: "no operation was examined");
		response.ResumePlan.Should().BeNull(
			because: "no operation ran, so there is nothing to resume");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	[Test]
	[Category("Unit")]
	[Description("An operation sent with the legacy 'operation' key instead of 'type' is omitted from resume-plan.operations — replaying that payload verbatim can never bind, so echoing it back would send an agent into an endless retry (PR #1354 review).")]
	public async Task SchemaSync_ShouldOmitUnbindableOperationType_FromResumePlan() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation(null!, "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status")) {
					ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
						["operation"] = ToJsonElement("create-lookup")
					}
				},
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "an operation whose type never bound applied nothing");
		response.Results[0].Error.Should().Contain("unsupported request field 'operation'",
			because: "the caller must be told to send 'type' instead");
		response.ResumePlan.Should().NotBeNull(
			because: "operation 1 never ran and must still be resumable");
		response.ResumePlan!.Operations.Should().NotContain(op => op.SchemaName == "UsrTodoStatus",
			because: "no edit to the rows or the environment can make an unbindable payload succeed, so echoing it back under "
				+ "'resubmit ONLY the operations in resume-plan.operations' would be an infinite-retry trap");
		response.ResumePlan.Operations.Should().ContainSingle(op => op.SchemaName == "UsrGenre",
			because: "the not-run operation is still resubmittable as sent");
		response.ResumePlan.Instruction.Should().Contain("FIELD SHAPE",
			because: "the instruction must tell the caller to correct the payload before resubmitting it");
	}

	[Test]
	[Category("Unit")]
	[Description("A virtual create-entity carrying seed-rows is a SHAPE rejection: it never reaches the server, its error names the fix, and it is excluded from resume-plan.operations while the not-run operation stays in (PR #1354 review).")]
	public async Task SchemaSync_ShouldRejectVirtualSeedRows_AsAShapeRejection() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-entity", "UsrVirtual",
					TitleLocalizations: Localizations("Virtual"),
					SeedRows: [new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("New")
					})]) { IsVirtual = true },
				new SchemaSyncOperation("create-lookup", "UsrGenre", TitleLocalizations: Localizations("Genre"))
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a virtual entity has no table to seed, so the operation cannot be applied");
		response.Results[0].Error.Should().Contain("virtual create-entity operations cannot include seed-rows",
			because: "the caller must be told which combination is impossible");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
		commandResolver.DidNotReceive().Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>());
		response.ResumePlan.Should().NotBeNull(
			because: "operation 1 never ran and must still be resumable");
		response.ResumePlan!.Operations.Should().NotContain(op => op.SchemaName == "UsrVirtual",
			because: "the guard moved from a CONTENT failure to a SHAPE rejection, so the payload is no longer resubmittable verbatim");
		response.ResumePlan.Operations.Should().ContainSingle(op => op.SchemaName == "UsrGenre",
			because: "the not-run operation is still resubmittable as sent");
	}

	[Test]
	[Category("Unit")]
	[Description("A shape rejection on the LAST operation still emits a resume plan — with an empty operations array — so failed-operation and the completed/not-run split survive; and the earlier operation stands as completed (PR #1354 review).")]
	public async Task SchemaSync_ShouldStillEmitResumePlan_WhenTheLastOperationIsShapeRejected() {
		// Arrange - operation 0 classifies AlreadySatisfied so it completes without a server call, leaving the
		// shape rejection on the LAST operation as the only reason the batch aborts.
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence(SchemaConvergenceOutcome.AlreadySatisfied);
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status")),
				new SchemaSyncOperation("create-entity", "UsrVirtual",
					TitleLocalizations: Localizations("Virtual"),
					SeedRows: [new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
						["Name"] = ToJsonElement("New")
					})]) { IsVirtual = true }
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the batch aborted on operation 1");
		response.Results[0].Status.Should().Be("completed",
			because: "operations earlier in the batch stand as completed and must not be resent");
		response.ResumePlan.Should().NotBeNull(
			because: "suppressing the plan makes resume-plan absent on an abort, which contradicts the served contract and drops "
				+ "the structured failed-operation summary consumers key off");
		response.ResumePlan!.Operations.Should().BeEmpty(
			because: "the shape-rejected operation is not resubmittable as sent and nothing follows it — an empty array says exactly that");
		response.ResumePlan.FailedOperation.OperationIndex.Should().Be(1,
			because: "the failed-operation summary is what a recovering caller reads when operations is empty");
		response.ResumePlan.Instruction.Should().Contain("FIELD SHAPE",
			because: "the instruction must tell the caller to correct the field names and resubmit that operation itself");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a camelCase top-level environmentName with a rename hint and runs no operation at all (issue #1303).")]
	public async Task SchemaSync_ShouldRejectCamelCaseEnvironmentName_WithRenameHint() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ISchemaConvergenceService convergence = Convergence();
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), convergence);
		SchemaSyncArgs args = new(
			null!, "UsrPkg",
			[new SchemaSyncOperation("create-lookup", "UsrTodoStatus", TitleLocalizations: Localizations("Todo Status"))]) {
			ExtensionData = new Dictionary<string, System.Text.Json.JsonElement> {
				["environmentName"] = ToJsonElement("dev")
			}
		};

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "a mis-keyed environment name would otherwise run the batch against a null environment");
		response.Results[0].Error.Should().Contain("'environmentName' -> 'environment-name'",
			because: "the caller must be told the exact rename to apply");
		convergence.DidNotReceive().Classify(Arg.Any<SchemaConvergenceTarget>());
	}

	[Test]
	[Category("Unit")]
	[Description("HAPPY PATH REGRESSION: a well-formed operation using the canonical 'seed-rows' key is not rejected by the field-shape validator and still creates and seeds the schema.")]
	public async Task SchemaSync_ShouldNotRejectWellFormedOperation_WhenSeedRowsUsesTheCanonicalKey() {
		// Arrange
		var fakeCreateCommand = new FakeCreateEntitySchemaCommand();
		var fakeSeedCommand = new FakeCreateDataBindingDbCommand();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<CreateEntitySchemaOptions>())
			.Returns(fakeCreateCommand);
		commandResolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(fakeSeedCommand);
		commandResolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ILookupRegistrationService>());
		SchemaSyncTool tool = new(commandResolver, ConsoleLogger.Instance, new OptionSuggestionService(), Convergence(SchemaConvergenceOutcome.Create));
		SchemaSyncArgs args = new(
			"dev", "UsrPkg",
			[
				new SchemaSyncOperation("create-lookup", "UsrTodoStatus",
					TitleLocalizations: Localizations("Todo Status"),
					SeedRows: [
						new SchemaSyncSeedRow(new Dictionary<string, System.Text.Json.JsonElement> {
							["Name"] = ToJsonElement("New")
						})
					])
			]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "a well-formed operation must pass the new field-shape validator untouched");
		response.Results.Should().HaveCount(2,
			because: "the create step and its inline seed step each report a result");
		fakeCreateCommand.CapturedOptions.Should().NotBeNull(
			because: "the create must still reach CreateEntitySchemaCommand");
		fakeSeedCommand.CapturedOptions.Should().NotBeNull(
			because: "rows under the canonical 'seed-rows' key must still reach the seeding command");
		fakeSeedCommand.CapturedOptions.SchemaName.Should().Be("UsrTodoStatus",
			because: "the seed step must target the schema just created");
	}

	#endregion

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("APD-21115: the tool hands the requested title to the convergence check, so a create-entity that renames an existing object is a collision and writes nothing.")]
	public async Task SchemaSync_Should_RefuseTitleChange_When_CreatingAnExistingEntity() {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", "create-entity", ExistingColumns(("UsrCode", "Text"))) {
			StoredTitle = new Dictionary<string, string> { ["en-US"] = "Old title" }
		};
		SchemaSyncArgs args = new("dev", "UsrPkg",
			[new SchemaSyncOperation("create-entity", "UsrTodo", TitleLocalizations: Localizations("New title"))]);

		// Act
		SchemaSyncResponse response = await fakes.Tool(ConsoleLogger.Instance).SchemaSync(args);

		// Assert
		response.Success.Should().BeFalse(because: "the new title was not applied");
		response.Results[0].Outcome.Should().Be("collision", because: "a create never renames an existing schema");
		response.Results[0].Error.Should().Contain("'Old title' -> 'New title'",
			because: "the caller must see which title was refused");
		fakes.Create.Invocations.Should().Be(0, because: "a collision is reported before any write");
		fakes.Update.CapturedOptions.Should().BeNull(because: "a collision is reported before any write");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("APD-21115: a title read that failed for good leaves the replay successful, but its messages warn that the title was not compared.")]
	public async Task SchemaSync_Should_WarnInMessages_When_TheStoredTitleCannotBeRead() {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", "create-entity", ExistingColumns(("UsrCode", "Text"))) {
			PackageReadErrors = new Queue<Exception>([new InvalidOperationException("read failed")])
		};
		SchemaSyncArgs args = new("dev", "UsrPkg",
			[new SchemaSyncOperation("create-entity", "UsrTodo", TitleLocalizations: Localizations("New title"))]);

		// Act
		SchemaSyncResponse response = await fakes.Tool(ConsoleLogger.Instance).SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be("already-satisfied",
			because: "a failed title read must not fail a replay that used to succeed");
		response.Results[0].Messages.Should().Contain(
			message => message.LogDecoratorType == LogDecoratorType.Warning
				&& message.Value.ToString().Contains("was not compared with the requested title"),
			because: "the skipped check must not be silent");
	}

	[Test]
	[Category("Unit")]
	[Property("Module", "McpServer")]
	[Description("APD-21115: a transient fault on the title read is retried, and the next read still catches the rename.")]
	public async Task SchemaSync_Should_RetryTheTitleRead_When_ItFailsTransiently() {
		// Arrange
		ExistingSchemaFakes fakes = new("UsrTodo", "create-entity", ExistingColumns(("UsrCode", "Text"))) {
			StoredTitle = new Dictionary<string, string> { ["en-US"] = "Old title" },
			PackageReadErrors = new Queue<Exception>([new TimeoutException("timed out")])
		};
		SchemaSyncArgs args = new("dev", "UsrPkg",
			[new SchemaSyncOperation("create-entity", "UsrTodo", TitleLocalizations: Localizations("New title"))]);

		// Act
		SchemaSyncResponse response = await fakes.Tool(ConsoleLogger.Instance).SchemaSync(args);

		// Assert
		response.Results[0].Outcome.Should().Be("collision",
			because: "the second read answers with the stored title, which differs");
		fakes.PackageReadErrors.Should().BeEmpty(because: "the first read consumed the transient fault");
	}

	/// <summary>
	/// Runs the tool on the real <see cref="SchemaConvergenceService"/>, with only the site reads and the writing
	/// commands faked: a schema in the target package, as the merged read and as the package's own read show it.
	/// </summary>
	private sealed class ExistingSchemaFakes {
		private readonly IToolCommandResolver _resolver = Substitute.For<IToolCommandResolver>();

		public FakeUpdateEntitySchemaCommand Update { get; } = new();
		public ScriptedCreateEntitySchemaCommand Create { get; }
		public ILookupRegistrationService Registration { get; } = Substitute.For<ILookupRegistrationService>();

		/// <summary>The title the package's own read answers with, by culture.</summary>
		public IReadOnlyDictionary<string, string> StoredTitle { get; init; }

		/// <summary>The faults the package's own reads throw, one per read, before they start to answer.</summary>
		public Queue<Exception> PackageReadErrors { get; init; } = new();

		public ExistingSchemaFakes(string schemaName, string operationType,
			IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> merged,
			IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> package = null,
			ILogger logger = null, bool absentOnFirstRead = false, params AttemptOutcome[] createOutcomes) {
			Create = new ScriptedCreateEntitySchemaCommand(logger ?? Substitute.For<ILogger>(), createOutcomes);
			FindEntitySchemaCommand find = Substitute.For<FindEntitySchemaCommand>(
				Substitute.For<IApplicationClient>(), Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());
			IReadOnlyList<EntitySchemaSearchResult> found = [new(schemaName, "UsrPkg", "Customer",
				operationType == "create-lookup" ? "BaseLookup" : "BaseEntity")];
			find.FindSchemas(Arg.Any<FindEntitySchemaOptions>()).Returns(absentOnFirstRead ? [] : found, found);
			GetEntitySchemaPropertiesCommand properties = Substitute.For<GetEntitySchemaPropertiesCommand>(
				Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>());
			properties.GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>()).Returns(call => {
				if (call.Arg<GetEntitySchemaPropertiesOptions>().Package is null) {
					return Properties(schemaName, merged);
				}
				if (PackageReadErrors.TryDequeue(out Exception error)) {
					throw error;
				}
				return Properties(schemaName, package ?? merged) with { TitleLocalizations = StoredTitle };
			});
			_resolver.Resolve<FindEntitySchemaCommand>(Arg.Any<EnvironmentOptions>()).Returns(find);
			_resolver.Resolve<GetEntitySchemaPropertiesCommand>(Arg.Any<EnvironmentOptions>()).Returns(properties);
			_resolver.Resolve<CreateEntitySchemaCommand>(Arg.Any<EnvironmentOptions>()).Returns(Create);
			_resolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<EnvironmentOptions>()).Returns(Update);
			_resolver.Resolve<ILookupRegistrationService>(Arg.Any<EnvironmentOptions>()).Returns(Registration);
		}

		public SchemaSyncTool Tool(ILogger logger) => new(_resolver, logger, new OptionSuggestionService(),
			new SchemaConvergenceService(_resolver), retryDelay: Substitute.For<IRetryDelay>());

		private static EntitySchemaPropertiesInfo Properties(string schemaName,
			IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> columns) => new(
			Name: schemaName, Title: schemaName, Description: null, PackageName: "UsrPkg", ParentSchemaName: null,
			ExtendParent: false, PrimaryColumnName: "Id", PrimaryDisplayColumnName: null, OwnColumnCount: columns.Count,
			InheritedColumnCount: 0, IndexesCount: 0, TrackChangesInDb: false, DbView: false, SspAvailable: false,
			Virtual: false, UseRecordDeactivation: false, ShowInAdvancedMode: false, AdministratedByOperations: false,
			AdministratedByColumns: false, AdministratedByRecords: false, UseDenyRecordRights: false,
			UseLiveEditing: false, Columns: [.. columns.Values]);
	}

	private static ISchemaConvergenceService Convergence(
		SchemaConvergenceOutcome outcome = SchemaConvergenceOutcome.Create,
		IReadOnlyList<CreateEntitySchemaColumnArgs>? columnsToAdd = null,
		IReadOnlyList<UpdateEntitySchemaOperationArgs>? columnsToModify = null,
		string? collisionPackageName = null,
		string? error = null,
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo>? existingColumns = null) {
		ISchemaConvergenceService convergence = Substitute.For<ISchemaConvergenceService>();
		convergence.Classify(Arg.Any<SchemaConvergenceTarget>())
			.Returns(new SchemaConvergencePlan(outcome, columnsToAdd ?? [], columnsToModify ?? [], collisionPackageName, error));
		convergence.ReadColumns(Arg.Any<string>(), Arg.Any<string>())
			.Returns(existingColumns ?? new Dictionary<string, EntitySchemaPropertyColumnInfo>(StringComparer.OrdinalIgnoreCase));
		return convergence;
	}

	private static IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> ExistingColumns(
		params (string Name, string Type)[] columns) {
		Dictionary<string, EntitySchemaPropertyColumnInfo> map = new(StringComparer.OrdinalIgnoreCase);
		foreach ((string name, string type) in columns) {
			map[name] = new EntitySchemaPropertyColumnInfo(
				Name: name,
				UId: Guid.NewGuid(),
				Source: "own",
				Title: name,
				Description: null,
				Type: type,
				Required: false,
				Indexed: false,
				ReferenceSchemaName: null);
		}
		return map;
	}

	private static System.Text.Json.JsonElement ToJsonElement(string value) {
		return System.Text.Json.JsonDocument.Parse($"\"{value}\"").RootElement.Clone();
	}

	[Test]
	[Category("Unit")]
	[Description("Carries the whole schema-unavailable diagnosis through the sync-schemas pipeline: issue #722 reports the failure on this surface too, and the candidate packages, the ready-to-run add-package-dependency call and the endpoint fragment must survive redaction rather than be flattened into a bare exit code.")]
	public async Task SchemaSync_UpdateEntity_Should_Preserve_The_SchemaUnavailable_Diagnosis() {
		// Arrange - the exact shape RemoteEntitySchemaColumnManager builds for a designer that answered markup.
		const string enrichedError =
			"Schema 'Opportunity' could not be opened in package 'UsrI722B'. The usual cause is that 'UsrI722B' "
			+ "has no dependency on the package that owns the layer of 'Opportunity' it is trying to extend. "
			+ "These packages contribute 'Opportunity' and are not already dependencies of 'UsrI722B', installed "
			+ "applications first: CrtLeadOppMgmtApp, SalesEnterprise. Add the owning one with: clio "
			+ "add-package-dependency --package-name UsrI722B --dependencies <PACKAGE>. Underlying failure: "
			+ "GetSchemaDesignItem answered with an HTML/XML page instead of JSON (URL: "
			+ "http://stand/0/ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem).";
		TestLogger logger = new();
		FakeUpdateEntitySchemaCommand fakeUpdateCommand = new(logger, exitCode: 1, messages: [enrichedError]);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<UpdateEntitySchemaCommand>(Arg.Any<UpdateEntitySchemaOptions>())
			.Returns(fakeUpdateCommand);
		SchemaSyncTool tool = new(commandResolver, logger, new OptionSuggestionService(), Convergence(),
			retryDelay: Substitute.For<IRetryDelay>());
		SchemaSyncArgs args = new(
			"dev", "UsrI722B",
			[new SchemaSyncOperation("update-entity", "Opportunity",
				UpdateOperations: [
					new UpdateEntitySchemaOperationArgs("add", "UsrProbe",
						Type: "Text", TitleLocalizations: Localizations("Probe"))
				])]);

		// Act
		SchemaSyncResponse response = await tool.SchemaSync(args);
		string surfaced = response.Results[0].Error + " " + string.Join(" ", GetMessageValues(response.Results[0]));

		// Assert
		response.Success.Should().BeFalse(
			because: "the update-entity operation failed and the batch must not report success");
		surfaced.Should().Contain("CrtLeadOppMgmtApp",
			because: "the candidate package names are the only actionable part of the diagnosis and must reach the caller through this surface too");
		surfaced.Should().Contain("add-package-dependency --package-name UsrI722B",
			because: "the ready-to-run fix must survive the sync-schemas result pipeline");
		surfaced.Should().Contain("GetSchemaDesignItem",
			because: "the endpoint fragment is what lets the caller tell which request failed");
		response.Results[0].Attempts.Should().NotBe(3,
			because: "a missing package dependency is not a transient fault, so the retry loop must not spin three times over an environment that will answer identically");
	}

	private static string[] GetMessageValues(SchemaSyncOperationResult result) {
		return result.Messages?
			.Select(message => message.Value?.ToString() ?? string.Empty)
			.ToArray() ?? [];
	}

	private static Dictionary<string, string> Localizations(string enUs, string? ukUa = null) {
		Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase) {
			["en-US"] = enUs
		};
		if (!string.IsNullOrWhiteSpace(ukUa)) {
			result["uk-UA"] = ukUa;
		}
		return result;
	}

	private sealed class SiteRefusingCreateEntitySchemaCommand(int exitCode) : CreateEntitySchemaCommand(
		Substitute.For<IRemoteEntitySchemaCreator>(), Substitute.For<ILogger>()) {
		public override int Execute(CreateEntitySchemaOptions options) {
			SiteResponseCapture.RecordRefusal(new SiteHttpResponse(200,
				"{\"success\":false,\"errorInfo\":{\"errorCode\":\"SchemaDesignerException\",\"message\":\"Schema exists\"}}"));
			return exitCode;
		}
	}

	private sealed class FakeCreateEntitySchemaCommand : CreateEntitySchemaCommand {
		private readonly int _exitCode;
		private readonly ILogger _logger;
		private readonly IReadOnlyList<string> _messages;
		public CreateEntitySchemaOptions CapturedOptions { get; private set; }
		public FakeCreateEntitySchemaCommand(ILogger logger = null, int exitCode = 0, IReadOnlyList<string> messages = null)
			: base(Substitute.For<IRemoteEntitySchemaCreator>(), logger ?? Substitute.For<ILogger>()) {
			_logger = logger ?? Substitute.For<ILogger>();
			_exitCode = exitCode;
			_messages = messages ?? [];
		}
		public override int Execute(CreateEntitySchemaOptions options) {
			CapturedOptions = options;
			foreach (string message in _messages) {
				if (_exitCode == 0) {
					_logger.WriteInfo(message);
				} else {
					_logger.WriteError(message);
				}
			}
			return _exitCode;
		}
	}

	private sealed class FakeUpdateEntitySchemaCommand : UpdateEntitySchemaCommand {
		private readonly int _exitCode;
		private readonly ILogger _logger;
		private readonly IReadOnlyList<string> _messages;
		public UpdateEntitySchemaOptions CapturedOptions { get; private set; }
		public FakeUpdateEntitySchemaCommand(ILogger logger = null, int exitCode = 0, IReadOnlyList<string> messages = null)
			: base(Substitute.For<IRemoteEntitySchemaColumnManager>(), logger ?? Substitute.For<ILogger>(), Substitute.For<Clio.Common.IOptionSuggestionService>(), Substitute.For<Clio.Common.IFileSystem>()) {
			_logger = logger ?? Substitute.For<ILogger>();
			_exitCode = exitCode;
			_messages = messages ?? [];
		}
		public override int Execute(UpdateEntitySchemaOptions options) {
			CapturedOptions = options;
			foreach (string message in _messages) {
				if (_exitCode == 0) {
					_logger.WriteInfo(message);
				} else {
					_logger.WriteError(message);
				}
			}
			return _exitCode;
		}
	}

	private sealed class FakeCreateDataBindingDbCommand : CreateDataBindingDbCommand {
		private readonly ILogger _logger;
		private readonly IReadOnlyList<string> _messages;
		public CreateDataBindingDbOptions CapturedOptions { get; private set; }
		public FakeCreateDataBindingDbCommand(ILogger logger = null, IReadOnlyList<string> messages = null)
			: base(Substitute.For<IDataBindingDbService>(), logger ?? Substitute.For<ILogger>()) {
			_logger = logger ?? Substitute.For<ILogger>();
			_messages = messages ?? [];
		}
		public override int Execute(CreateDataBindingDbOptions options) {
			CapturedOptions = options;
			foreach (string message in _messages) {
				_logger.WriteInfo(message);
			}
			return 0;
		}
	}

	private sealed record AttemptOutcome(int ExitCode, string? Message, Exception? Throw);

	private sealed class ScriptedCreateEntitySchemaCommand : CreateEntitySchemaCommand {
		private readonly ILogger _logger;
		private readonly Queue<AttemptOutcome> _outcomes;
		public int Invocations { get; private set; }
		public ScriptedCreateEntitySchemaCommand(ILogger logger, params AttemptOutcome[] outcomes)
			: base(Substitute.For<IRemoteEntitySchemaCreator>(), logger) {
			_logger = logger;
			_outcomes = new Queue<AttemptOutcome>(outcomes);
		}
		public override int Execute(CreateEntitySchemaOptions options) {
			Invocations++;
			AttemptOutcome outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : new AttemptOutcome(0, null, null);
			if (outcome.Throw is not null) {
				throw outcome.Throw;
			}
			if (!string.IsNullOrEmpty(outcome.Message)) {
				if (outcome.ExitCode == 0) {
					_logger.WriteInfo(outcome.Message);
				} else {
					_logger.WriteError(outcome.Message);
				}
			}
			return outcome.ExitCode;
		}
	}

	private sealed class ScriptedUpdateEntitySchemaCommand : UpdateEntitySchemaCommand {
		private readonly ILogger _logger;
		private readonly Queue<AttemptOutcome> _outcomes;
		public int Invocations { get; private set; }
		public ScriptedUpdateEntitySchemaCommand(ILogger logger, params AttemptOutcome[] outcomes)
			: base(Substitute.For<IRemoteEntitySchemaColumnManager>(), logger, Substitute.For<Clio.Common.IOptionSuggestionService>(), Substitute.For<Clio.Common.IFileSystem>()) {
			_logger = logger;
			_outcomes = new Queue<AttemptOutcome>(outcomes);
		}
		public override int Execute(UpdateEntitySchemaOptions options) {
			Invocations++;
			AttemptOutcome outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : new AttemptOutcome(0, null, null);
			if (outcome.Throw is not null) {
				throw outcome.Throw;
			}
			if (!string.IsNullOrEmpty(outcome.Message)) {
				if (outcome.ExitCode == 0) {
					_logger.WriteInfo(outcome.Message);
				} else {
					_logger.WriteError(outcome.Message);
				}
			}
			return outcome.ExitCode;
		}
	}

	private sealed class ScriptedCreateDataBindingDbCommand : CreateDataBindingDbCommand {
		private readonly ILogger _logger;
		private readonly Queue<AttemptOutcome> _outcomes;
		public int Invocations { get; private set; }
		public ScriptedCreateDataBindingDbCommand(ILogger logger, params AttemptOutcome[] outcomes)
			: base(Substitute.For<IDataBindingDbService>(), logger) {
			_logger = logger;
			_outcomes = new Queue<AttemptOutcome>(outcomes);
		}
		public override int Execute(CreateDataBindingDbOptions options) {
			Invocations++;
			AttemptOutcome outcome = _outcomes.Count > 0 ? _outcomes.Dequeue() : new AttemptOutcome(0, null, null);
			if (outcome.Throw is not null) {
				throw outcome.Throw;
			}
			if (!string.IsNullOrEmpty(outcome.Message)) {
				if (outcome.ExitCode == 0) {
					_logger.WriteInfo(outcome.Message);
				} else {
					_logger.WriteError(outcome.Message);
				}
			}
			return outcome.ExitCode;
		}
	}

	private sealed class TestLogger : ILogger {
		List<LogMessage> ILogger.LogMessages => LogMessages;
		bool ILogger.PreserveMessages { get; set; }
		internal List<LogMessage> LogMessages { get; } = [];

		public void ClearMessages() => LogMessages.Clear();
		public IDisposable BeginScopedFileSink(string logFilePath) => Substitute.For<IDisposable>();
		public void Start(string logFilePath = "") { }
		public void SetCreatioLogStreamer(ILogStreamer creatioLogStreamer) { }
		public void StartWithStream() { }
		public void Stop() { }
		public void Write(string value) => LogMessages.Add(new UndecoratedMessage(value));
		public void WriteLine() => LogMessages.Add(new UndecoratedMessage(string.Empty));
		public void WriteLine(string value) => LogMessages.Add(new UndecoratedMessage(value));
		public void WriteWarning(string value) => LogMessages.Add(new WarningMessage(value));
		public void WriteError(string value) => LogMessages.Add(new ErrorMessage(value));
		public void WriteInfo(string value) => LogMessages.Add(new InfoMessage(value));
		public void WriteDebug(string value) => LogMessages.Add(new DebugMessage(value));
		public void PrintTable(ConsoleTable table) => LogMessages.Add(new TableMessage(table));
		public void PrintValidationFailureErrors(IEnumerable<FluentValidation.Results.ValidationFailure> errors) { }
	}
}
