using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for entity schema MCP tools.
/// </summary>
[TestFixture]
// [AllureNUnit] is intentionally omitted.
// Root cause: [AllureNUnit] installs NUnit lifecycle hooks that interact with
// NUnit's single-threaded SynchronizationContext in a way that deadlocks tests
// containing many sequential async operations. Short tests (1-2 awaits) complete
// fine, but longer flows (6+ sequential async MCP calls) hang indefinitely with
// no timeout or error — the test process simply never makes progress past the
// last awaited call. Confirmed by: commenting out [AllureNUnit] alone reduced
// the hanging test from 30+ minutes to ~50 seconds, with all steps completing
// normally. Individual [AllureStep] attributes on sync void assert methods are
// unaffected and remain in place.
[AllureFeature("entity-schema")]
[NonParallelizable]
public sealed class EntitySchemaToolE2ETests : McpContractFixtureBase {
	private const string CurrentDateTimeSystemValueUId = "d7c295d3-3146-4ee1-ac49-3a7bd0edc45d";
	private const string TextDefaultSettingCode = "UsrEntitySchemaE2EDefaultText";
	private const string DecimalDefaultSettingCode = "UsrEntitySchemaE2EDefaultDecimal";
	private const string CreateToolName = CreateEntitySchemaTool.CreateEntitySchemaToolName;
	private const string CreateLookupToolName = CreateLookupTool.CreateLookupToolName;
	private const string UpdateToolName = UpdateEntitySchemaTool.UpdateEntitySchemaToolName;
	private const string ReadSchemaToolName = GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName;
	private const string ReadColumnToolName = GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName;
	private const string ModifyToolName = ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName;
	private const string SetSchemaToolName = SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName;

	// Option A (ENG-92458): one shared workspace+package+push for the whole fixture instead of one per
	// test. Lazily initialized by the first ArrangeSandboxPackageAsync call (kept lazy rather than in
	// [OneTimeSetUp] so its Assert.Ignore on a missing destructive opt-in / cliogate only skips the
	// package tests; the InvalidEnvironment and FindEntitySchema tests need no package and stay green).
	// The fixture is [NonParallelizable], so the lazy init runs without a race; each package test still
	// creates its own unique schema inside the shared package, preserving per-test isolation.
	private string? _sharedEnvironmentName;
	private string? _sharedPackageName;
	private string? _sharedRootDirectory;

	// Extends Option A one level further: a single shared entity schema, lazily created once by
	// ArrangeSharedSchemaAsync, that every column-mutation test (add/modify/remove a column, structured
	// defaults, usage-type, masks, primary-display-column, ...) operates on instead of paying for its own
	// create-entity-schema round trip. Each such test still gets per-test isolation the same way the
	// shared package does: a column name unique to that test, so concurrent mutations inside the shared
	// schema never collide. No locking is needed for the lazy init because the fixture is
	// [NonParallelizable]. Tests whose subject IS schema creation itself — create-entity-schema behaviour,
	// create-lookup, the virtual-schema flag, the inherited-column-override case, and every
	// invalid-environment case — keep calling ArrangeSandboxPackageAsync directly so they still exercise
	// their own create-entity-schema call and are not diluted by the shared schema's accumulated state.
	private string? _sharedSchemaName;

	[OneTimeTearDown]
	public void CleanupSharedSandboxPackage() {
		if (_sharedRootDirectory is not null && Directory.Exists(_sharedRootDirectory)) {
			Directory.Delete(_sharedRootDirectory, recursive: true);
		}
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a remote entity schema, reads its structured properties, adds, modifies, and removes a column, and verifies the structured readbacks through the real MCP server.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureTag(ModifyToolName)]
	[AllureName("Entity schema MCP tools complete a create read add modify remove flow")]
	[AllureDescription("Arranges a unique package in the sandbox environment through the real CLI, then exercises create-entity-schema, get-entity-schema-properties, modify-entity-schema-column, and get-entity-schema-column-properties through the real MCP server and verifies real remote side effects plus structured readback parsing.")]
	public async Task EntitySchemaTools_Should_Complete_Create_Read_Modify_Flow() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();

		// Act
		CommandExecutionEnvelope createResult = await ActCreateEntitySchemaAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		CommandExecutionEnvelope addResult = await ActAddEntitySchemaColumnAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaPropertiesAfterAdd = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo addedColumnProperties = await ActGetColumnPropertiesAsync(arrangeContext);
		CommandExecutionEnvelope modifyResult = await ActModifyEntitySchemaColumnAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaPropertiesAfterModify = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo modifiedColumnProperties = await ActGetColumnPropertiesAsync(arrangeContext);
		CommandExecutionEnvelope removeResult = await ActRemoveEntitySchemaColumnAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaPropertiesAfterRemove = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		AssertCommandSucceeded(createResult,
			"create-entity-schema should succeed for a valid sandbox environment and prepared package");
		AssertIncludesInfoMessage(createResult,
			"successful schema creation should emit progress output");
		AssertIncludesPublishMessage(createResult,
			"create-entity-schema must publish the configuration so the schema becomes visible to lookup pickers and sys-setting reference lists (ENG-90403)");
		AssertIncludesODataBuildMessage(createResult,
			"create-entity-schema must request the OData entities rebuild so the schema is reachable over OData without a manual full compile (ENG-92048)");
		AssertSchemaProperties(schemaProperties, arrangeContext);
		AssertCommandSucceeded(addResult,
			"modify-entity-schema-column should succeed when adding a valid own text-like column");
		AssertIncludesInfoMessage(addResult,
			"successful add mutation should emit progress output");
		AssertIncludesPublishMessage(addResult,
			"adding a column must publish the configuration so the new column compiles into configuration (ENG-90403)");
		AssertIncludesODataBuildMessage(addResult,
			"adding a column must request the OData entities rebuild so the new column is reachable over OData without a manual compile (ENG-92048)");
		AssertSchemaPropertiesAfterAdd(schemaPropertiesAfterAdd, arrangeContext);
		AssertAddedColumnProperties(addedColumnProperties, arrangeContext);
		AssertCommandSucceeded(modifyResult,
			"modify-entity-schema-column should succeed when updating the previously added own column");
		AssertIncludesInfoMessage(modifyResult,
			"successful modify mutation should emit progress output");
		AssertSchemaPropertiesAfterModify(schemaPropertiesAfterModify, arrangeContext);
		AssertModifiedColumnProperties(modifiedColumnProperties, arrangeContext);
		AssertCommandSucceeded(removeResult,
			"modify-entity-schema-column should succeed when removing the previously added own column");
		AssertIncludesInfoMessage(removeResult,
			"successful remove mutation should emit progress output");
		AssertSchemaPropertiesAfterRemove(schemaProperties, schemaPropertiesAfterRemove, arrangeContext);
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a Color column via the real MCP server and verifies it reads back as the named Color type, not raw 18.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Entity schema MCP tools create a Color column and read it back as the named Color type")]
	[AllureDescription("Creates a sandbox schema, adds a Color (dataValueType 18) column through modify-entity-schema-column, and verifies get-entity-schema-column-properties reports the type as the named Color token.")]
	public async Task EntitySchemaTools_Should_Create_Color_Column_And_Read_It_Back_As_Named_Type() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string colorColumnName = "UsrHighlight";

		// Act
		CommandExecutionEnvelope addColorResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				colorColumnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Color",
				titleLocalizations: BuildLocalizations("Highlight color")));
		EntitySchemaColumnPropertiesInfo colorColumnProperties =
			await ActGetColumnPropertiesAsync(arrangeContext, colorColumnName);

		// Assert
		AssertCommandSucceeded(addColorResult, "modify-entity-schema-column should accept the named Color type token");
		colorColumnProperties.Type.Should().Be("Color",
			because: "a dataValueType-18 column must read back as the named Color token, not the raw number 18");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Sets the primary-display column through set-entity-schema-properties and verifies the readback reports the chosen column.")]
	[AllureTag(CreateToolName)]
	[AllureTag(SetSchemaToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Set entity schema properties sets the primary-display column and reads it back")]
	[AllureDescription("Creates a sandbox schema, adds a second text column, sets it as the primary-display column through set-entity-schema-properties, and verifies get-entity-schema-properties reports it as primary-display-column-name.")]
	public async Task SetEntitySchemaProperties_Should_Set_Primary_Display_Column_And_Read_It_Back() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string displayColumnName = "UsrDisplayLabel";

		// Act
		CommandExecutionEnvelope addColumnResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				displayColumnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Text",
				titleLocalizations: BuildLocalizations("Display label")));
		CommandExecutionEnvelope setResult = McpCommandExecutionParser.Extract(
			await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				primaryDisplayColumn: displayColumnName));
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		AssertCommandSucceeded(addColumnResult, "the display-target text column should be added successfully");
		AssertCommandSucceeded(setResult, "set-entity-schema-properties should persist the primary-display column");
		schemaProperties.PrimaryDisplayColumnName.Should().Be(displayColumnName,
			because: "get-entity-schema-properties must report the column set via set-entity-schema-properties");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("ENG-90714: sets a Color-typed column as the schema color column through set-entity-schema-properties and verifies get-entity-schema-properties reports it as primary-color-column-name.")]
	[AllureTag(CreateToolName)]
	[AllureTag(SetSchemaToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Set entity schema properties sets the color column and reads it back")]
	[AllureDescription("Creates a sandbox schema, adds a Color column, sets it as the color column Freedom UI colors records from, and verifies both the package-scoped and the merged readback report it.")]
	public async Task SetEntitySchemaProperties_Should_Set_Primary_Color_Column_And_Read_It_Back() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string colorColumnName = "UsrValueColor";
		CommandExecutionEnvelope addColumnResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				colorColumnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Color",
				titleLocalizations: BuildLocalizations("Value color")));

		// Act
		CommandExecutionEnvelope setResult = McpCommandExecutionParser.Extract(
			await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				primaryColorColumn: colorColumnName));
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaPropertiesInfo mergedSchemaProperties = EntitySchemaStructuredResultParser
			.Extract<EntitySchemaPropertiesInfo>(await CallGetSchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				null,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token));

		// Assert
		AssertCommandSucceeded(addColumnResult, "the Color column should be added before it is set as the color column");
		AssertCommandSucceeded(setResult, "set-entity-schema-properties should persist the color column");
		schemaProperties.PrimaryColorColumnName.Should().Be(colorColumnName,
			because: "the package-scoped read must report the color column set via set-entity-schema-properties");
		mergedSchemaProperties.PrimaryColorColumnName.Should().Be(colorColumnName,
			because: "the merged runtime read must expose the same color column; a null here means the runtime payload field name differs from primaryColorColumnName/primaryColorColumnUId");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Toggles Enable live data update through MCP, verifies package-scoped readback, and checks that the merged read reports the same effective value.")]
	[AllureTag(SetSchemaToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Set entity schema properties toggles Enable live data update")]
	[AllureDescription("Changes only use-live-editing on a sandbox schema and reads the new value back from its package layer.")]
	public async Task SetEntitySchemaProperties_Should_ReportUseLiveEditing_WhenReadWithPackage() {
		// Arrange
		await using EntitySchemaArrangeContext context = await ArrangeSharedSchemaAsync();
		EntitySchemaPropertiesInfo before = await ActGetSchemaPropertiesAsync(context);
		bool requested = before.UseLiveEditing != true;

		// Act
		CallToolResult setResult = await AllureApi.Step("Set only the live data update flag", () =>
			CallSetEntitySchemaPropertiesAsync(context.Session, context.EnvironmentName, context.PackageName,
				context.SchemaName, context.CancellationTokenSource.Token, useLiveEditing: requested));
		EntitySchemaPropertiesInfo after = await ActGetSchemaPropertiesAsync(context);
		EntitySchemaPropertiesInfo merged = await AllureApi.Step("Read the merged schema without a package", async () =>
			EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(
				await CallGetSchemaPropertiesAsync(context.Session, context.EnvironmentName, null,
					context.SchemaName, context.CancellationTokenSource.Token)));

		// Assert
		AllureApi.Step("Verify the setter succeeded over MCP", () =>
			setResult.IsError.Should().NotBeTrue(because: "a valid flag-only call must succeed at the MCP boundary"));
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(setResult);
		AssertCommandSucceeded(execution, "the flag-only update must save and verify successfully");
		AssertIncludesInfoMessage(execution, "the setter must report the update");
		AssertNoLiveEditingNoEffectWarning(execution);
		AllureApi.Step("Verify the package-scoped read returns the saved flag", () =>
			after.UseLiveEditing.Should().Be(requested, because: "the designer must return the changed value"));
		AllureApi.Step("Verify the merged read reports the effective flag", () =>
			merged.UseLiveEditing.Should().NotBe(!requested,
				because: "the fixture schema has a single package layer, so the effective value is the one just saved where the site composes the full package hierarchy, and unknown elsewhere"));
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("ENG-90714: refuses a text column as the color column, because the platform colors records only from a Color-typed column.")]
	[AllureTag(SetSchemaToolName)]
	[AllureName("Set entity schema properties refuses a non-Color color column")]
	[AllureDescription("Creates a sandbox schema, adds a text column, and verifies set-entity-schema-properties refuses it as the color column without changing the schema.")]
	public async Task SetEntitySchemaProperties_Should_Refuse_Non_Color_Primary_Color_Column() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string textColumnName = "UsrHexText";
		CommandExecutionEnvelope addColumnResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				textColumnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Text",
				titleLocalizations: BuildLocalizations("Hex text")));

		// Act
		CommandExecutionEnvelope setResult = McpCommandExecutionParser.Extract(
			await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				primaryColorColumn: textColumnName));
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		AssertCommandSucceeded(addColumnResult, "the text column should be added before the refusal is exercised");
		setResult.ExitCode.Should().Be(1,
			because: "a text column holding hex codes colors nothing, so it must be refused as the color column");
		setResult.Output.Should().Contain(message =>
				message.Value != null
				&& message.Value.Contains($"Column '{textColumnName}'", StringComparison.Ordinal)
				&& message.Value.Contains("not 'Color'", StringComparison.Ordinal),
			because: "the failure must be the type refusal, not a transport or argument error");
		schemaProperties.PrimaryColorColumnName.Should().BeNull(
			because: "the sandbox schema had no color column and the refused column must not have been saved as one");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Renames an existing entity schema's caption through set-entity-schema-properties and verifies get-entity-schema-properties reports the new title. Before issue #1320 no tool could change an existing schema's caption, which left a duplicate-caption process lookup macro unfixable from clio.")]
	[AllureTag(CreateToolName)]
	[AllureTag(SetSchemaToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Set entity schema properties renames the schema caption and reads it back")]
	[AllureDescription("Creates a sandbox schema, changes its SCHEMA caption through set-entity-schema-properties title-localizations, and verifies get-entity-schema-properties reports the new title.")]
	public async Task SetEntitySchemaProperties_Should_Rename_Schema_Caption_And_Read_It_Back() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();
		const string renamedCaption = "Mention language";

		// Act
		CommandExecutionEnvelope createResult = await ActCreateEntitySchemaAsync(arrangeContext);
		CommandExecutionEnvelope renameResult = McpCommandExecutionParser.Extract(
			await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				titleLocalizations: BuildLocalizations(renamedCaption)));
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		AssertCommandSucceeded(createResult, "create-entity-schema should succeed before the caption is renamed");
		AssertCommandSucceeded(renameResult, "set-entity-schema-properties should persist the new schema caption");
		schemaProperties.Title.Should().Be(renamedCaption,
			because: "get-entity-schema-properties must report the caption set via set-entity-schema-properties title-localizations");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("A schema caption in a culture the environment does not have (fi-FI) is refused before saving with the Languages-section message; a caption in a culture the environment has (es-ES) is saved and leaves the en-US caption unchanged (ENG-90576 story 3). Creatio drops a caption in an unknown culture and still answers success, so without the check the first call would report a translation that was never stored.")]
	[AllureTag(SetSchemaToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Set entity schema properties refuses a caption culture absent from the environment")]
	[AllureDescription("On the shared sandbox schema: set-entity-schema-properties with title-localizations {fi-FI} fails with the Languages-section message; with {es-ES} it succeeds and get-entity-schema-properties still reports the original en-US title.")]
	public async Task SetEntitySchemaProperties_Should_Refuse_Caption_Culture_Absent_From_Environment() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		EntitySchemaPropertiesInfo before = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Act
		CommandExecutionEnvelope absentResult = McpCommandExecutionParser.Extract(
			await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				titleLocalizations: new Dictionary<string, string> { ["fi-FI"] = "Laboratorio-objekti" }));
		CommandExecutionEnvelope presentResult = McpCommandExecutionParser.Extract(
			await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				titleLocalizations: new Dictionary<string, string> { ["es-ES"] = "Objeto de laboratorio" }));
		EntitySchemaPropertiesInfo after = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		absentResult.ExitCode.Should().Be(1,
			because: "a caption in a culture that is not a SysCulture row would be dropped by the designer while it reports success");
		absentResult.Output.Should().Contain(message =>
				message.Value != null
				&& message.Value.Contains("Culture 'fi-FI' is not available in this environment", StringComparison.Ordinal)
				&& message.Value.Contains("Languages section", StringComparison.Ordinal),
			because: "the refusal must name the culture and tell the caller to add it in the Languages section");
		AssertCommandSucceeded(presentResult, "a caption in a culture the environment has must be saved");
		after.Title.Should().Be(before.Title,
			because: "writing es-ES must not change the en-US caption: the server keeps cultures the request does not list");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Adds a money column using the Creatio display name 'Money' — the alias of the command value Currency2 — and verifies it materializes, so a caller does not have to provoke a failed write to discover the vocabulary (issue #955).")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureName("Modify entity schema column accepts the Money alias for a Currency2 column")]
	[AllureDescription("Creates a sandbox schema, adds a column with type 'Money' (the name Creatio displays and clio's own sys-setting surface uses) and verifies through get-entity-schema-properties that the column was created, proving Money resolves to the Currency2 command value rather than being rejected.")]
	public async Task ModifyEntitySchemaColumn_Should_Accept_Money_Alias_For_Currency2_Column() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		string moneyColumnName = $"{arrangeContext.AddedColumnName}Amount";

		// Act
		CommandExecutionEnvelope addMoneyResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				moneyColumnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Money",
				titleLocalizations: BuildLocalizations("Amount")));
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		AssertCommandSucceeded(addMoneyResult,
			"'Money' is the Creatio display name for a two-decimal currency column and must be accepted as an " +
				"alias of Currency2 instead of being rejected as an unsupported type");
		schemaProperties.Columns.Should().Contain(column => column.Name == moneyColumnName,
			because: "the money column must actually materialize on the remote schema, not merely pass validation");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Overrides the caption of an inherited column and rejects a non-caption change to the same inherited column.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureName("Modify entity schema column overrides an inherited caption and rejects non-caption inherited changes")]
	[AllureDescription("Creates a sandbox schema (child of BaseEntity), overrides the caption of an inherited column (which the tool verifies persisted on readback), then confirms a non-caption change to the same inherited column is rejected.")]
	public async Task ModifyEntitySchemaColumn_Should_Override_Inherited_Caption_And_Reject_NonCaption_Change() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();
		// CreatedOn is inherited from BaseEntity; adjust to another inherited column if a stand filters it.
		const string inheritedColumnName = "CreatedOn";

		// Act
		CommandExecutionEnvelope createResult = await ActCreateEntitySchemaAsync(arrangeContext);
		CommandExecutionEnvelope captionOverrideResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				inheritedColumnName,
				arrangeContext.CancellationTokenSource.Token,
				titleLocalizations: BuildLocalizations("Registered on")));
		CommandExecutionEnvelope nonCaptionChangeResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				inheritedColumnName,
				arrangeContext.CancellationTokenSource.Token,
				indexed: true));

		// Assert
		AssertCommandSucceeded(createResult, "create-entity-schema should succeed before overriding an inherited caption");
		// A zero exit here also proves the override persisted: the tool verifies the reloaded inherited caption.
		AssertCommandSucceeded(captionOverrideResult,
			"a caption-only override of an inherited column should succeed and be verified on readback");
		nonCaptionChangeResult.ExitCode.Should().Be(1,
			because: "a non-caption change (indexed) to an inherited column must be rejected");
	}

	[Category("McpE2E.Sandbox")]
	// LocalOnly classifies the whole fixture; keep this probe explicit, manual, and CI-guarded.
	[Category("McpE2E.Manual")]
	[Explicit("Publishes schema changes on an exclusively owned disposable instance.")]
	[Test]
	[Description("Creates a BaseItemInFolder child whose inherited Folder references ContactFolder, reads it back, redirects it through update-entity-schema to a sandbox child of ContactFolder, refuses Contact as a target, and refuses a Folder column without override.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(UpdateToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Entity schema tools override an inherited lookup and refuse an unrelated target")]
	[AllureDescription("Creates a sandbox child of BaseItemInFolder with Folder overridden to ContactFolder and verifies through get-entity-schema-properties and get-entity-schema-column-properties that no own column exists and the inherited Folder references ContactFolder; modify-entity-schema-column accepts the same reference again. Creates a sandbox child of ContactFolder, redirects the inherited Folder to it through update-entity-schema and verifies the read-back. Verifies that Contact is refused as a target and that a Folder column without override is refused.")]
	public async Task CreateEntitySchema_Should_Override_Inherited_Folder_And_Refuse_Unrelated_Target() {
		// Arrange
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions("Requires an exclusive disposable instance.");
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();
		const string folderColumnName = "Folder";
		CancellationToken cancellationToken = arrangeContext.CancellationTokenSource.Token;

		// Act
		CommandExecutionEnvelope createResult = McpCommandExecutionParser.Extract(
			await CallCreateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				cancellationToken,
				columns: [
					new Dictionary<string, object?> {
						["name"] = folderColumnName,
						["override"] = true,
						["reference-schema-name"] = "ContactFolder"
					}
				],
				parentSchemaName: "BaseItemInFolder"));
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo folderProperties =
			await ActGetColumnPropertiesAsync(arrangeContext, folderColumnName);
		CommandExecutionEnvelope modifyResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				folderColumnName,
				cancellationToken,
				referenceSchemaName: "ContactFolder"));
		// A redirect target must inherit from the column's reference in the parent; the update step redirects to a ContactFolder child.
		string derivedFolderSchemaName = arrangeContext.SchemaName + "Fld";
		CommandExecutionEnvelope createDerivedFolderResult = McpCommandExecutionParser.Extract(
			await CallCreateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				derivedFolderSchemaName,
				cancellationToken,
				parentSchemaName: "ContactFolder"));
		CommandExecutionEnvelope updateResult = McpCommandExecutionParser.Extract(
			await CallUpdateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				cancellationToken,
				[
					new Dictionary<string, object?> {
						["action"] = "modify",
						["column-name"] = folderColumnName,
						["reference-schema-name"] = derivedFolderSchemaName
					}
				]));
		EntitySchemaPropertiesInfo updatedSchemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo folderAfterUpdate =
			await ActGetColumnPropertiesAsync(arrangeContext, folderColumnName);
		CommandExecutionEnvelope unrelatedTargetResult = McpCommandExecutionParser.Extract(
			await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				folderColumnName,
				cancellationToken,
				referenceSchemaName: "Contact"));
		CommandExecutionEnvelope missingOverrideResult = McpCommandExecutionParser.Extract(
			await CallCreateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName + "Dup",
				cancellationToken,
				columns: [
					new Dictionary<string, object?> {
						["name"] = folderColumnName,
						["type"] = "Lookup",
						["reference-schema-name"] = "ContactFolder",
						["title-localizations"] = BuildLocalizations("Folder")
					}
				],
				parentSchemaName: "BaseItemInFolder"));

		// Assert
		AssertCommandSucceeded(createResult,
			"create-entity-schema should save a BaseItemInFolder child whose inherited Folder is overridden; a zero exit also proves the read-back verified the reference");
		schemaProperties.OwnColumnCount.Should().Be(0,
			because: "an override changes the inherited Folder and must not add an own column");
		folderProperties.Source.Should().Be("inherited",
			because: "the overridden Folder must stay an inherited column");
		folderProperties.ReferenceSchemaName.Should().Be("ContactFolder",
			because: "the inherited Folder must reference the requested folder schema");
		AssertCommandSucceeded(modifyResult,
			"modify-entity-schema-column should accept reference-schema-name on the inherited Folder lookup");
		AssertCommandSucceeded(createDerivedFolderResult,
			"create-entity-schema should save a child of ContactFolder");
		AssertCommandSucceeded(updateResult,
			"update-entity-schema should redirect the inherited Folder lookup to a schema that inherits from its reference in the parent schema");
		updatedSchemaProperties.OwnColumnCount.Should().Be(0,
			because: "a reference redirect changes the inherited Folder and must not add an own column");
		folderAfterUpdate.Source.Should().Be("inherited",
			because: "the redirected Folder must stay an inherited column");
		folderAfterUpdate.ReferenceSchemaName.Should().Be(derivedFolderSchemaName,
			because: "update-entity-schema must persist the new reference of the inherited Folder");
		unrelatedTargetResult.ExitCode.Should().Be(1,
			because: "Contact does not inherit from BaseFolder, so the override must be refused before saving");
		unrelatedTargetResult.Output.Should().Contain(message =>
				message.Value != null && message.Value.Contains("does not inherit from", StringComparison.Ordinal),
			because: "the refusal must say why the target is invalid");
		missingOverrideResult.ExitCode.Should().Be(1,
			because: "a Folder column without override duplicates the inherited column and must be refused");
		missingOverrideResult.Output.Should().Contain(message =>
				message.Value != null && message.Value.Contains("BaseItemInFolder", StringComparison.Ordinal)
				&& message.Value.Contains("\"override\":true", StringComparison.Ordinal),
			because: "the refusal must name the parent schema and the override form");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a virtual entity schema and verifies both structured readback and absence of a PostgreSQL table through the real MCP server.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Virtual entity schema is saved without a physical table")]
	[AllureDescription("Creates a virtual entity through create-entity-schema, reads the virtual flag through get-entity-schema-properties, and queries the disposable sandbox PostgreSQL catalog to prove no physical table was created.")]
	public async Task CreateEntitySchema_Should_Create_Virtual_Schema_Without_Physical_Table() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.RequirePostgreSqlSandbox(settings);
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();
		SandboxEnvironmentContext sandbox = SandboxEnvironmentResolver.Resolve(settings);

		// Act
		CallToolResult callResult = await CallCreateEntitySchemaAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			arrangeContext.PackageName,
			arrangeContext.SchemaName,
			arrangeContext.CancellationTokenSource.Token,
			isVirtual: true);
		CommandExecutionEnvelope createResult = McpCommandExecutionParser.Extract(callResult);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		bool physicalTableExists = PostgresTableProbe.Exists(
			sandbox.DatabaseConnectionString,
			arrangeContext.SchemaName);

		// Assert
		AssertCommandSucceeded(createResult,
			"create-entity-schema should accept an explicit virtual entity request on the disposable sandbox");
		schemaProperties.Virtual.Should().BeTrue(
			because: "get-entity-schema-properties must read back the saved virtual-schema flag");
		physicalTableExists.Should().BeFalse(
			because: "Creatio must not materialize a PostgreSQL table for a virtual entity schema");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a remote lookup schema through MCP and verifies the resulting schema inherits from BaseLookup.")]
	[AllureTag(CreateLookupToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Create lookup MCP tool creates a BaseLookup schema")]
	[AllureDescription("Arranges a unique package in the sandbox environment through the real CLI, then exercises create-lookup and get-entity-schema-properties through the real MCP server and verifies real remote side effects plus BaseLookup inheritance.")]
	public async Task CreateLookup_Should_Create_BaseLookup_Schema() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();

		// Act
		CommandExecutionEnvelope createResult = await ActCreateLookupAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo customColumn = await ActGetColumnPropertiesAsync(arrangeContext, arrangeContext.LookupColumnName);
		LookupRegistrationSnapshot registrationSnapshot = LookupRegistrationProbe.Read(
			arrangeContext.EnvironmentName,
			arrangeContext.PackageName,
			arrangeContext.SchemaName);
		string lookupColumnName = arrangeContext.LookupColumnName;

		// Assert
		AssertCommandSucceeded(createResult,
			"create-lookup should succeed for a valid sandbox environment and prepared package");
		AssertIncludesInfoMessage(createResult,
			"successful lookup creation should emit progress output");
		AssertIncludesPublishMessage(createResult,
			"create-lookup must publish the configuration so the lookup becomes usable as a sys-setting Lookup reference (ENG-90403)");
		AssertIncludesODataBuildMessage(createResult,
			"create-lookup must request the OData entities rebuild so the lookup is reachable over OData without a manual full compile (ENG-92048)");
		schemaProperties.Name.Should().Be(arrangeContext.SchemaName,
			because: "the created lookup should be readable through the structured schema properties tool");
		schemaProperties.ParentSchemaName.Should().Be("BaseLookup",
			because: "create-lookup should force BaseLookup inheritance");
		schemaProperties.Columns.Should().NotBeNullOrEmpty(
			because: "lookup schema readback should expose nested columns for structured inspection");
		schemaProperties.Columns!.Should().Contain(column => column.Source == "inherited",
			because: "BaseLookup-derived schemas should expose inherited base columns in the schema read model");
		schemaProperties.Columns!.Should().Contain(column =>
				column.Name == lookupColumnName
				&& column.Source == "own"
				&& column.Type == "Integer",
			because: "create-lookup should still allow explicit custom columns beyond the inherited BaseLookup fields");
		customColumn.Cloneable.Should().BeFalse(because: "create-lookup must apply cloneable=false to the custom column");
		registrationSnapshot.LookupRowCount.Should().Be(1,
			because: "create-lookup should register the schema exactly once in the Lookup entity");
		registrationSnapshot.LookupRowTitle.Should().Be("Order status",
			because: "the Lookup registration row should reuse the requested business caption");
		registrationSnapshot.BindingCount.Should().Be(1,
			because: "create-lookup should create exactly one canonical package schema data binding");
		registrationSnapshot.BindingEntitySchemaName.Should().Be("Lookup",
			because: "the package schema data binding should target the Lookup entity");
		registrationSnapshot.BoundRecordIds.Should().Equal([registrationSnapshot.LookupRowId!],
			because: "the canonical Lookup binding should point only to the created registration row");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a remote lookup schema through MCP without custom columns and verifies BaseLookup inheritance plus registration side effects.")]
	[AllureTag(CreateLookupToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Create lookup MCP tool creates a BaseLookup schema when columns are omitted")]
	[AllureDescription("Arranges a unique package in the sandbox environment through the real CLI, then exercises create-lookup without the optional columns argument and verifies real remote side effects plus BaseLookup inheritance and canonical lookup registration.")]
	public async Task CreateLookup_Should_Create_BaseLookup_Schema_When_Columns_Are_Omitted() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();

		// Act
		CommandExecutionEnvelope createResult = await ActCreateLookupWithoutCustomColumnsAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		LookupRegistrationSnapshot registrationSnapshot = LookupRegistrationProbe.Read(
			arrangeContext.EnvironmentName,
			arrangeContext.PackageName,
			arrangeContext.SchemaName);

		// Assert
		AssertCommandSucceeded(createResult,
			"create-lookup should succeed when callers omit the optional custom columns collection");
		AssertIncludesInfoMessage(createResult,
			"successful lookup creation without custom columns should still emit progress output");
		schemaProperties.Name.Should().Be(arrangeContext.SchemaName,
			because: "the created lookup should still be readable through the structured schema properties tool");
		schemaProperties.ParentSchemaName.Should().Be("BaseLookup",
			because: "create-lookup should force BaseLookup inheritance even when no custom columns are supplied");
		schemaProperties.Columns.Should().NotBeNullOrEmpty(
			because: "lookup schema readback should still expose inherited columns when no custom columns were requested");
		schemaProperties.Columns!.Should().Contain(column => column.Source == "inherited",
			because: "BaseLookup-derived schemas should still expose inherited base columns in the read model");
		schemaProperties.Columns!.Should().NotContain(column => column.Name == arrangeContext.LookupColumnName,
			because: "omitting columns should not synthesize the custom test-only lookup column from the other create-lookup scenario");
		registrationSnapshot.LookupRowCount.Should().Be(1,
			because: "create-lookup should still register the schema exactly once in the Lookup entity when no custom columns are provided");
		registrationSnapshot.LookupRowTitle.Should().Be("Order status",
			because: "the Lookup registration row should still reuse the requested business caption");
		registrationSnapshot.BindingCount.Should().Be(1,
			because: "create-lookup should still create exactly one canonical package schema data binding");
		registrationSnapshot.BindingEntitySchemaName.Should().Be("Lookup",
			because: "the package schema data binding should still target the Lookup entity");
		registrationSnapshot.BoundRecordIds.Should().Equal([registrationSnapshot.LookupRowId!],
			because: "the canonical Lookup binding should still point only to the created registration row");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Adds Binary, Image, and File columns through update-entity-schema and verifies friendly type names through structured readback.")]
	[AllureTag(CreateToolName)]
	[AllureTag(UpdateToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Update entity schema MCP tool adds binary-like columns with friendly readback types")]
	[AllureDescription("Creates a sandbox entity schema, applies a batch update that adds Binary, Image, and File columns through the real MCP server, and verifies both schema and column readback use normalized friendly type names.")]
	public async Task UpdateEntitySchema_Should_Add_BinaryLike_Columns_And_Read_Back_Friendly_Types() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string binaryColumnName = BinaryColumnName;
		const string imageColumnName = ImageColumnName;
		const string fileColumnName = FileColumnName;

		// Act
		CommandExecutionEnvelope updateResult = await ActSharedBatchAddColumnsAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo binaryColumnProperties = await ActGetColumnPropertiesAsync(arrangeContext, binaryColumnName);
		EntitySchemaColumnPropertiesInfo imageColumnProperties = await ActGetColumnPropertiesAsync(arrangeContext, imageColumnName);
		EntitySchemaColumnPropertiesInfo fileColumnProperties = await ActGetColumnPropertiesAsync(arrangeContext, fileColumnName);

		// Assert
		AssertCommandSucceeded(updateResult,
			"update-entity-schema should succeed when adding supported binary-like column types");
		AssertIncludesInfoMessage(updateResult,
			"successful batch updates should emit progress output");
		AssertSchemaPropertiesIncludeBinaryLikeColumns(schemaProperties, binaryColumnName, imageColumnName, fileColumnName);
		AssertBinaryLikeColumnProperties(binaryColumnProperties, binaryColumnName, "Binary");
		AssertBinaryLikeColumnProperties(imageColumnProperties, imageColumnName, "Image");
		AssertBinaryLikeColumnProperties(fileColumnProperties, fileColumnName, "File");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Adds an ImageLookup ('Image link') column through update-entity-schema and verifies it auto-references the SysImage schema so crt.ImageInput can read and write it.")]
	[AllureTag(CreateToolName)]
	[AllureTag(UpdateToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Update entity schema MCP tool adds an ImageLookup column referencing SysImage")]
	[AllureDescription("Creates a sandbox entity schema, adds an ImageLookup column through the real MCP server, and verifies the structured readback reports type ImageLookup and the implicit SysImage reference schema for crt.ImageInput compatibility.")]
	public async Task UpdateEntitySchema_Should_Add_ImageLookup_Column_Referencing_SysImage() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string imageLookupColumnName = ImageLookupColumnName;

		// Act
		CommandExecutionEnvelope updateResult = await ActSharedBatchAddColumnsAsync(arrangeContext);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo imageLookupColumnProperties = await ActGetColumnPropertiesAsync(arrangeContext, imageLookupColumnName);

		// Assert
		AssertCommandSucceeded(updateResult,
			"update-entity-schema should succeed when adding an ImageLookup column");
		AssertIncludesInfoMessage(updateResult,
			"successful batch updates should emit progress output");
		schemaProperties.Columns.Should().NotBeNullOrEmpty(
			because: "schema readback after the batch update should expose nested columns for verification");
		schemaProperties.Columns!.Should().Contain(column => column.Name == imageLookupColumnName && column.Type == "ImageLookup",
			because: "the batch-added ImageLookup column should be reported with a normalized friendly type name");
		AssertImageLookupColumnProperties(imageLookupColumnProperties, imageLookupColumnName);
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Adds a column through update-entity-schema with only title-localizations, then applies default-value-config through modify-entity-schema-column and verifies the column remains readable.")]
	[AllureTag(CreateToolName)]
	[AllureTag(UpdateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Entity schema MCP tools keep localized columns valid for later structured default mutations")]
	[AllureDescription("Creates a sandbox entity schema through the real MCP server, adds a Text column through update-entity-schema using only title-localizations, then modifies that column through modify-entity-schema-column with default-value-config and verifies the follow-up mutation plus structured readback both succeed.")]
	public async Task UpdateEntitySchema_Should_Keep_Localized_Column_Valid_For_Later_DefaultValueConfig_Modify() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string localizedColumnName = LocalizedTextColumnName;

		// Act
		// Deliberately NOT the shared batch. This is the fixture's only witness that a SECOND
		// update-entity-schema succeeds against a schema an earlier batch already changed and
		// recompiled, and its "the add emitted progress" assertion only means something while the
		// envelope belongs to one operation rather than six.
		CommandExecutionEnvelope addResult = await ActBatchAddLocalizedTextColumnAsync(arrangeContext, localizedColumnName);
		CommandExecutionEnvelope modifyResult =
			await ActModifyLocalizedTextColumnWithStructuredSettingsDefaultAsync(arrangeContext, localizedColumnName);
		EntitySchemaColumnPropertiesInfo columnProperties =
			await ActGetColumnPropertiesAsync(arrangeContext, localizedColumnName);

		// Assert
		AssertCommandSucceeded(addResult,
			"update-entity-schema should succeed when adding a column that only provides title-localizations");
		AssertIncludesInfoMessage(addResult,
			"successful batch adds should emit progress output before the follow-up modify");
		AssertCommandSucceeded(modifyResult,
			"modify-entity-schema-column should succeed when applying default-value-config after a localized batch add");
		AssertIncludesInfoMessage(modifyResult,
			"successful follow-up default-value-config mutations should emit progress output");
		AssertStructuredSettingsColumnProperties(
			columnProperties,
			arrangeContext.SchemaName,
			localizedColumnName,
			"Status",
			TextDefaultSettingCode);
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Applies a structured system-value default through modify-entity-schema-column and verifies both legacy summary fields and structured readback metadata.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Modify entity schema column applies structured system-value defaults")]
	[AllureDescription("Creates a sandbox entity schema through the real MCP server, adds a DateTime column with default-value-config source SystemValue, and verifies the real remote side effect plus structured readback metadata.")]
	public async Task ModifyEntitySchemaColumn_Should_Apply_Structured_DefaultValueConfig_And_Read_Back_Metadata() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string startDateColumnName = "UsrStartDate";

		// Act
		CommandExecutionEnvelope addResult = await ActAddDateTimeColumnWithStructuredDefaultAsync(arrangeContext, startDateColumnName);
		EntitySchemaColumnPropertiesInfo columnProperties = await ActGetColumnPropertiesAsync(arrangeContext, startDateColumnName);

		// Assert
		AssertCommandSucceeded(addResult,
			"modify-entity-schema-column should succeed when adding a DateTime column with a system-value default");
		AssertIncludesInfoMessage(addResult,
			"successful structured default mutations should emit progress output");
		AssertStructuredSystemValueColumnProperties(columnProperties, arrangeContext.SchemaName, startDateColumnName, "Start date");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Applies a structured settings default through modify-entity-schema-column and verifies canonical setting code readback metadata.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Modify entity schema column applies structured settings defaults")]
	[AllureDescription("Creates a sandbox entity schema through the real MCP server, adds a Text column with default-value-config source Settings, and verifies structured readback exposes canonical setting-code metadata.")]
	public async Task ModifyEntitySchemaColumn_Should_Apply_Structured_Settings_Default_And_Read_Back_Canonical_Code() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string titleColumnName = "UsrTitle";

		// Act
		CommandExecutionEnvelope addResult = await ActAddTextColumnWithStructuredSettingsDefaultAsync(arrangeContext, titleColumnName);
		EntitySchemaColumnPropertiesInfo columnProperties = await ActGetColumnPropertiesAsync(arrangeContext, titleColumnName);

		// Assert
		AssertCommandSucceeded(addResult,
			"modify-entity-schema-column should succeed when adding a Text column with a settings default");
		AssertIncludesInfoMessage(addResult,
			"successful structured settings mutations should emit progress output");
		AssertStructuredSettingsColumnProperties(
			columnProperties,
			arrangeContext.SchemaName,
			titleColumnName,
			"Title",
			TextDefaultSettingCode);
	}

	[Category("McpE2E.Sandbox")]
	[TestCase("Decimal2", "Float", "UsrRate")]
	[TestCase("Currency2", "Currency2", "UsrAmount")]
	[Description("Applies a decimal system setting as the default of decimal and currency columns and verifies the setting code and the column type on readback.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Modify entity schema column applies a decimal setting default to numeric columns")]
	[AllureDescription("Creates a sandbox entity schema through the real MCP server, adds a numeric column whose default comes from a decimal system setting, and verifies the readback keeps the column type and exposes the setting code.")]
	public async Task ModifyEntitySchemaColumn_Should_Apply_Decimal_Setting_Default_To_Numeric_Column(
		string columnType, string readBackType, string columnName) {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();

		// Act
		CommandExecutionEnvelope addResult = await ActAddColumnWithDecimalSettingDefaultAsync(
			arrangeContext, columnName, columnType);
		EntitySchemaColumnPropertiesInfo columnProperties = await ActGetColumnPropertiesAsync(arrangeContext, columnName);

		// Assert
		AssertCommandSucceeded(addResult,
			$"modify-entity-schema-column should accept a decimal setting as the default of a {columnType} column");
		AssertIncludesInfoMessage(addResult,
			"successful structured settings mutations should emit progress output");
		columnProperties.Type.Should().Be(readBackType,
			because: "taking the default from a setting should not change the column type");
		columnProperties.DefaultValueConfig.Should().NotBeNull(
			because: "the saved settings default should be returned on readback");
		columnProperties.DefaultValueConfig!.Source.Should().Be("Settings",
			because: "the default should be saved as a settings default");
		columnProperties.DefaultValueConfig.ResolvedValueSource.Should().Be(DecimalDefaultSettingCode,
			because: "the saved default should point at the requested setting");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Applies a Sequence default with a masked value 'LN-{0}' through modify-entity-schema-column and verifies the static prefix (LN-) is persisted and read back instead of being silently dropped (ENG-93375).")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Modify entity schema column honors the Sequence mask prefix")]
	[AllureDescription("Creates a sandbox entity schema through the real MCP server, adds a Text column with default-value-config source Sequence and value mask 'LN-{0}', and verifies the structured readback exposes the extracted sequence prefix and width so a created record would be numbered LN-00001 rather than 00001.")]
	public async Task ModifyEntitySchemaColumn_Should_Apply_Sequence_Mask_Prefix_And_Read_Back() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string sequenceColumnName = "UsrLoanNumber";

		// Act
		CommandExecutionEnvelope addResult = await ActAddTextColumnWithSequenceMaskDefaultAsync(arrangeContext, sequenceColumnName);
		EntitySchemaColumnPropertiesInfo columnProperties = await ActGetColumnPropertiesAsync(arrangeContext, sequenceColumnName);

		// Assert
		AssertCommandSucceeded(addResult,
			"modify-entity-schema-column should succeed when adding a Text column with a Sequence default expressed as a masked value");
		AssertIncludesInfoMessage(addResult,
			"successful Sequence default mutations should emit progress output");
		AssertStructuredSequenceColumnProperties(
			columnProperties,
			arrangeContext.SchemaName,
			sequenceColumnName,
			"Loan number",
			"LN-",
			5);
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Rejects an update-entity-schema batch whose second operation has an unknown field, names the operation index, the field and the nearest known field, and saves no column of the batch (ENG-102218 TC-01/TC-03).")]
	[AllureTag(UpdateToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Update entity schema rejects an unknown operation field without a partial save")]
	[AllureDescription("Sends a valid add followed by an add carrying the misspelled field 'requird' through the real MCP server, verifies the call fails naming operation index 1, 'requird' and the suggestion 'required', then reads the schema back and verifies neither column exists.")]
	public async Task UpdateEntitySchema_Should_Reject_Unknown_Operation_Field_Without_Partial_Save() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string validColumnName = "UsrUnknownFieldOk";
		const string invalidColumnName = "UsrUnknownFieldBad";

		// Act
		CallToolResult callResult = await CallUpdateEntitySchemaAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			arrangeContext.PackageName,
			arrangeContext.SchemaName,
			arrangeContext.CancellationTokenSource.Token,
			[
				new Dictionary<string, object?> {
					["action"] = "add",
					["column-name"] = validColumnName,
					["type"] = "Text",
					["title-localizations"] = BuildLocalizations("Unknown field ok")
				},
				new Dictionary<string, object?> {
					["action"] = "add",
					["column-name"] = invalidColumnName,
					["type"] = "Text",
					["title-localizations"] = BuildLocalizations("Unknown field bad"),
					["requird"] = true
				}
			]);
		CommandExecutionEnvelope updateResult = McpCommandExecutionParser.Extract(callResult);
		EntitySchemaPropertiesInfo schemaProperties = await ActGetSchemaPropertiesAsync(arrangeContext);

		// Assert
		updateResult.ExitCode.Should().Be(1,
			because: "an operation with an unknown field must fail the whole call instead of being saved without the field");
		updateResult.Output.Should().Contain(message =>
				message.Value != null
				&& message.Value.Contains("Operation payload at index 1 has unknown field 'requird'. Did you mean 'required'?",
					StringComparison.Ordinal),
			because: "the error must name the operation index, the unknown field and the nearest known field");
		(schemaProperties.Columns ?? []).Should().NotContain(
			column => column.Name == validColumnName || column.Name == invalidColumnName,
			because: "no operation of a rejected batch may be applied, including the valid one before it");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Rejects a modify-entity-schema-column call that sends only the misspelled 'colum-name' and names that field instead of reporting a missing column (ENG-102218 TC-02).")]
	[AllureTag(ModifyToolName)]
	[AllureName("Modify entity schema column names a misspelled column-name field")]
	[AllureDescription("Calls modify-entity-schema-column through the real MCP server with 'colum-name' instead of 'column-name' and verifies the rejection names the unknown field and suggests 'column-name'.")]
	public async Task ModifyEntitySchemaColumn_Should_Name_Misspelled_ColumnName_Field() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ModifyToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["package-name"] = arrangeContext.PackageName,
					["schema-name"] = arrangeContext.SchemaName,
					["action"] = "add",
					["colum-name"] = "UsrMisspelledColumnName",
					["type"] = "Text"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		CommandExecutionEnvelope modifyResult = McpCommandExecutionParser.Extract(callResult);

		// Assert
		modifyResult.ExitCode.Should().Be(1, because: "an unknown field must fail the call");
		modifyResult.Output.Should().Contain(message =>
				message.Value != null
				&& message.Value.Contains("unknown field 'colum-name'. Did you mean 'column-name'?", StringComparison.Ordinal),
			because: "the misspelled field must be named, not only reported as a missing target column");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Rejects a Sequence default whose masked value carries an unsupported suffix after '{0}', verified end to end through the real MCP server (ENG-93375).")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureName("Modify entity schema column rejects an unsupported Sequence mask")]
	[AllureDescription("Creates a sandbox entity schema, then adds a Text column with a Sequence default whose value mask has static text after '{0}', and verifies the real MCP server rejects it before save instead of silently dropping the unsupported part.")]
	public async Task ModifyEntitySchemaColumn_Should_Reject_Unsupported_Sequence_Mask() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string sequenceColumnName = "UsrBadSequence";

		// Act
		CommandExecutionEnvelope addResult =
			await ActAddTextColumnWithSequenceMaskDefaultAsync(arrangeContext, sequenceColumnName, mask: "LN-{0}-END");

		// Assert
		addResult.ExitCode.Should().Be(1,
			because: "a Sequence mask with static text after '{0}' is not supported and must be rejected before save (ENG-93375)");
		addResult.Output.Should().Contain(message =>
				message.Value != null
				&& message.Value.Contains("not supported", StringComparison.Ordinal),
			because: "the rejection must explain that only a static prefix before a single trailing '{0}' is supported");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Rejects a lookup Const default whose referenced record does not exist, verified end to end through the real MCP server (DRAFT-AC-06).")]
	[AllureTag(CreateToolName)]
	[AllureTag(ModifyToolName)]
	[AllureName("Modify entity schema column rejects a lookup Const default for a missing record")]
	[AllureDescription("Creates a sandbox entity schema, then adds a lookup column referencing Contact with a Const default whose GUID does not exist, and verifies the real MCP server rejects the write before save with a not-found error.")]
	public async Task ModifyEntitySchemaColumn_Should_Reject_LookupConstDefault_When_RecordMissing() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string lookupColumnName = "UsrOwner";
		const string missingRecordId = "00000000-0000-0000-0000-0000000000aa";

		// Act
		CommandExecutionEnvelope addResult =
			await ActAddLookupColumnWithMissingConstDefaultAsync(arrangeContext, lookupColumnName, missingRecordId);

		// Assert
		addResult.ExitCode.Should().Be(1,
			because: "a Const lookup default pointing at a nonexistent record must be rejected before save (DRAFT-AC-06)");
		addResult.Output.Should().Contain(message =>
				message.Value != null
				&& message.Value.Contains("was not found in referenced schema", StringComparison.Ordinal),
			because: "the rejection must explain that the default record does not exist in the referenced schema");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a schema through create-entity-schema with masked=true on a Text column and verifies masked is preserved in structured readback.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Create entity schema applies masked argument for text columns")]
	[AllureDescription("Uses the real MCP server to call create-entity-schema with a Text column that sets masked=true, then verifies the structured get-entity-schema-column-properties response preserves masked=true for that column.")]
	public async Task CreateEntitySchema_Should_Apply_Masked_For_Text_Column_Through_Mcp() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();
		const string maskedColumnName = "UsrMaskedText";

		// Act
		CommandExecutionEnvelope createResult = await ActCreateEntitySchemaWithMaskedTextColumnAsync(arrangeContext, maskedColumnName);
		EntitySchemaColumnPropertiesInfo columnProperties = await ActGetColumnPropertiesAsync(arrangeContext, maskedColumnName);

		// Assert
		AssertCommandSucceeded(createResult,
			"create-entity-schema should succeed when a Text column explicitly requests masked=true");
		AssertIncludesInfoMessage(createResult,
			"successful schema creation with masked columns should emit progress output");
		AssertMaskedTextColumnProperties(columnProperties, arrangeContext.SchemaName, maskedColumnName, "Masked text");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Sets a non-General usage-type on add through modify-entity-schema-column, reads it back, then modifies only the title and verifies the usage-type is preserved unchanged (the empirical proof that the design-time load carries usageType and SaveSchema honors it).")]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Modify entity schema column persists and preserves usage type through MCP")]
	[AllureDescription("Uses the real MCP server to add a column with usage-type=None, reads it back as None, then modifies only the column title and verifies the structured readback still reports None — proving the value is written, loaded, and preserved across an unrelated modify.")]
	public async Task ModifyEntitySchemaColumn_Should_Persist_And_Preserve_UsageType_Through_Mcp() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string usageColumnName = "UsrUsage";

		// Act
		CommandExecutionEnvelope addResult = await ActAddColumnWithUsageTypeAsync(arrangeContext, usageColumnName, "None");
		EntitySchemaColumnPropertiesInfo afterAdd = await ActGetColumnPropertiesAsync(arrangeContext, usageColumnName);
		CommandExecutionEnvelope modifyTitleResult = await ActModifyColumnTitleOnlyAsync(arrangeContext, usageColumnName, "Usage renamed");
		EntitySchemaColumnPropertiesInfo afterUnrelatedModify = await ActGetColumnPropertiesAsync(arrangeContext, usageColumnName);

		// Assert
		AssertCommandSucceeded(addResult,
			"modify-entity-schema-column should succeed when adding a column with usage-type=None");
		afterAdd.UsageType.Should().Be("None",
			because: "a usage-type set on add must be written and read back as the same friendly name");
		AssertCommandSucceeded(modifyTitleResult,
			"modify-entity-schema-column should succeed when changing only the title");
		afterUnrelatedModify.UsageType.Should().Be("None",
			because: "a modify that does not supply usage-type must preserve the stored value — proving the load carries usageType and it is not silently reset to General");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates a schema with a plain column, a column that switches copying off and an auto-numbered column, and reads the copy flag of each back.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Create entity schema applies the copy default and the cloneable option")]
	[AllureDescription("Uses the real MCP server to call create-entity-schema with three columns and verifies through get-entity-schema-column-properties that the plain one is copied with the record, while the one with cloneable=false and the one with a Sequence default are not.")]
	public async Task CreateEntitySchema_Should_Apply_Copy_Default_And_Cloneable_Through_Mcp() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();

		// Act
		CommandExecutionEnvelope createResult = McpCommandExecutionParser.Extract(await CallCreateEntitySchemaAsync(
			arrangeContext.Session, arrangeContext.EnvironmentName, arrangeContext.PackageName, arrangeContext.SchemaName,
			arrangeContext.CancellationTokenSource.Token, columns: [
				new() { ["name"] = "UsrPlain", ["type"] = "Text" },
				new() { ["name"] = "UsrNotCopied", ["type"] = "Text", ["cloneable"] = false },
				new() {
					["name"] = "UsrNumber", ["type"] = "Text",
					["default-value-config"] = new Dictionary<string, object?> {
						["source"] = "Sequence", ["sequence-prefix"] = "R-", ["sequence-number-of-chars"] = 5
					}
				}
			]));
		AssertCommandSucceeded(createResult, "create-entity-schema should accept the cloneable option");
		EntitySchemaColumnPropertiesInfo plain = await ActGetColumnPropertiesAsync(arrangeContext, "UsrPlain");
		EntitySchemaColumnPropertiesInfo notCopied = await ActGetColumnPropertiesAsync(arrangeContext, "UsrNotCopied");
		EntitySchemaColumnPropertiesInfo number = await ActGetColumnPropertiesAsync(arrangeContext, "UsrNumber");

		// Assert
		plain.Cloneable.Should().BeTrue(because: "a new column is copied with its record in Creatio");
		notCopied.Cloneable.Should().BeFalse(because: "the call switched copying off");
		number.Cloneable.Should().BeFalse(because: "a copied record must not repeat the number of the original");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Adds a column without the cloneable option through modify-entity-schema-column, reads it back as copied with the record, then modifies only the title and verifies the flag is unchanged.")]
	[AllureTag(ModifyToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Modify entity schema column keeps Creatio's copy default through MCP")]
	[AllureDescription("Uses the real MCP server to add a column without cloneable, verifies the structured readback reports cloneable=true as Creatio's own designer does, then changes only the title and verifies the value stays.")]
	public async Task ModifyEntitySchemaColumn_Should_Copy_A_New_Column_By_Default_Through_Mcp() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string copiedColumnName = "UsrCopiedByDefault";

		// Act
		CommandExecutionEnvelope addResult = await ActAddColumnWithUsageTypeAsync(arrangeContext, copiedColumnName, "General");
		EntitySchemaColumnPropertiesInfo afterAdd = await ActGetColumnPropertiesAsync(arrangeContext, copiedColumnName);
		CommandExecutionEnvelope modifyResult = await ActModifyColumnTitleOnlyAsync(arrangeContext, copiedColumnName, "Copied renamed");
		EntitySchemaColumnPropertiesInfo afterModify = await ActGetColumnPropertiesAsync(arrangeContext, copiedColumnName);

		// Assert
		AssertCommandSucceeded(addResult, "modify-entity-schema-column should add a column without the cloneable option");
		afterAdd.Cloneable.Should().BeTrue(
			because: "a new column is copied with its record in Creatio unless the call switches that off");
		AssertCommandSucceeded(modifyResult, "modify-entity-schema-column should succeed when changing only the title");
		afterModify.Cloneable.Should().BeTrue(because: "a modify that does not name cloneable keeps the stored value");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Applies usage-type=Advanced through an update-entity-schema batch operation and verifies the structured readback reports Advanced.")]
	[AllureTag(UpdateToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Update entity schema applies usage type in a batch operation through MCP")]
	[AllureDescription("Uses the real MCP server to add a column via update-entity-schema with usage-type=Advanced, then verifies the structured get-entity-schema-column-properties response reports Advanced.")]
	public async Task UpdateEntitySchema_Should_Apply_UsageType_Through_Mcp() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSharedSchemaAsync();
		const string batchUsageColumnName = BatchUsageColumnName;

		// Act
		CommandExecutionEnvelope batchResult = await ActSharedBatchAddColumnsAsync(arrangeContext);
		EntitySchemaColumnPropertiesInfo columnProperties = await ActGetColumnPropertiesAsync(arrangeContext, batchUsageColumnName);

		// Assert
		AssertCommandSucceeded(batchResult,
			"update-entity-schema should succeed when a batch operation carries usage-type");
		columnProperties.UsageType.Should().Be("Advanced",
			because: "a usage-type set through a batch operation must be written and read back as the same friendly name");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Rejects inherited BaseLookup columns before environment resolution when create-lookup tries to redefine Name.")]
	[AllureTag(CreateLookupToolName)]
	[AllureName("Create lookup rejects inherited BaseLookup columns")]
	[AllureDescription("Uses the real MCP server to call create-lookup with a Name column and verifies the tool returns a structured validation failure before any environment lookup is needed.")]
	public async Task CreateLookup_Should_Reject_Inherited_BaseLookup_Columns() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallCreateLookupAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			"UsrPkg",
			"UsrInvalidLookup",
			arrangeContext.CancellationTokenSource.Token,
			columns: [
				new Dictionary<string, object?> {
					["name"] = "Name",
					["type"] = "Text",
					["title-localizations"] = BuildLocalizations("Lookup name")
				}
			]);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(callResult);
		string environmentName = arrangeContext.EnvironmentName;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "create-lookup should surface inherited-column validation as a structured command failure");
		execution.ExitCode.Should().Be(1,
			because: "create-lookup should fail when callers try to redefine inherited BaseLookup columns");
		execution.Output.Should().Contain(message =>
				message.Value != null && message.Value.Contains("BaseLookup", StringComparison.Ordinal),
			because: "the failure should explain that Name already comes from BaseLookup");
		execution.Output.Should().Contain(message =>
				message.Value != null && message.Value.Contains("Name", StringComparison.Ordinal),
			because: "the failure should identify the rejected inherited column");
		execution.Output.Should().NotContain(message =>
				message.Value != null && message.Value.Contains(environmentName, StringComparison.Ordinal),
			because: "validation should happen before environment resolution");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Rejects Cyrillic text under the en-US title key before environment resolution so a caption cannot be stored in the wrong language for the profile (ENG-91044).")]
	[AllureTag(CreateToolName)]
	[AllureName("Create entity schema rejects non-Latin text under the en-US localization key")]
	[AllureDescription("Uses the real MCP server to call create-entity-schema with Cyrillic text under the en-US title key and verifies the tool returns a structured validation failure that names en-US before any remote schema creation.")]
	public async Task CreateEntitySchema_Should_Reject_NonLatin_Text_Under_EnUs_Title() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			CreateToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["package-name"] = "UsrPkg",
					["schema-name"] = "UsrCyrillicSchema",
					["title-localizations"] = new Dictionary<string, string> { ["en-US"] = "Заявка" }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the script/culture guard should surface as a structured command failure, not a protocol error");
		execution.ExitCode.Should().Be(1,
			because: "create-entity-schema must fail when non-English text is stored under the mandatory en-US key");
		execution.Output.Should().Contain(message =>
				message.Value != null && message.Value.Contains("en-US", StringComparison.Ordinal),
			because: "the failure must name the en-US culture whose value is written in the wrong script");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when create-entity-schema is invoked with an unknown environment name.")]
	[AllureTag(CreateToolName)]
	[AllureName("Create entity schema reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call create-entity-schema with a guaranteed-missing environment name and verifies the failure is surfaced to the caller.")]
	public async Task CreateEntitySchema_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallCreateEntitySchemaAsync(arrangeContext.Session, arrangeContext.EnvironmentName,
			"UsrPkg", "UsrBadSchema", arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should fail before remote schema creation starts");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when get-entity-schema-properties is invoked with an unknown environment name.")]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Get entity schema properties reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call get-entity-schema-properties with a guaranteed-missing environment name and verifies the failure is surfaced to the caller.")]
	public async Task GetEntitySchemaProperties_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallGetSchemaPropertiesAsync(arrangeContext.Session, arrangeContext.EnvironmentName,
			"UsrPkg", "UsrBadSchema", arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should fail before schema properties are read");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when get-entity-schema-column-properties is invoked with an unknown environment name.")]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Get entity schema column properties reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call get-entity-schema-column-properties with a guaranteed-missing environment name and verifies the failure is surfaced to the caller.")]
	public async Task GetEntitySchemaColumnProperties_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallGetColumnPropertiesAsync(arrangeContext.Session, arrangeContext.EnvironmentName,
			"UsrPkg", "UsrBadSchema", "Name", arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should fail before column properties are read");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when modify-entity-schema-column is invoked with an unknown environment name.")]
	[AllureTag(ModifyToolName)]
	[AllureName("Modify entity schema column reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call modify-entity-schema-column with a guaranteed-missing environment name and verifies the failure is surfaced to the caller.")]
	public async Task ModifyEntitySchemaColumn_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			"UsrPkg",
			"UsrBadSchema",
			"add",
			"Name",
			arrangeContext.CancellationTokenSource.Token,
			type: "Text",
			titleLocalizations: BuildLocalizations("Name"));

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should fail before column mutations start");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when create-lookup is invoked with an unknown environment name.")]
	[AllureTag(CreateLookupToolName)]
	[AllureName("Create lookup reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call create-lookup with a guaranteed-missing environment name and verifies the failure is surfaced to the caller.")]
	public async Task CreateLookup_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallCreateLookupAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			"UsrPkg",
			"UsrBadLookup",
			arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should fail before remote lookup creation starts");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when set-entity-schema-properties is invoked with an unknown environment name.")]
	[AllureTag(SetSchemaToolName)]
	[AllureName("Set entity schema properties reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call set-entity-schema-properties with a guaranteed-missing environment name and verifies the failure is surfaced to the caller before any remote write.")]
	public async Task SetEntitySchemaProperties_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallSetEntitySchemaPropertiesAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			"UsrPkg",
			"UsrBadSchema",
			arrangeContext.CancellationTokenSource.Token,
			primaryDisplayColumn: "Name");

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should fail before the primary-display column is set");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Returns stable structured schema metadata for Contact so callers can inspect existing schemas without destructive setup.")]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Get entity schema properties returns stable structured metadata for Contact")]
	[AllureDescription("Uses the real MCP server to call get-entity-schema-properties against the configured sandbox environment for the built-in Contact schema and verifies key output fields are populated for inspection workflows.")]
	public async Task GetEntitySchemaProperties_Should_Return_Stable_Contact_Metadata() {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallGetSchemaPropertiesAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			"CrtCoreBase",
			"Contact",
			arrangeContext.CancellationTokenSource.Token);
		EntitySchemaPropertiesInfo properties = EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "get-entity-schema-properties should return structured MCP data for a valid sandbox environment");
		properties.Name.Should().Be("Contact",
			because: "the structured schema readback should identify the requested built-in schema");
		properties.PackageName.Should().NotBeNullOrWhiteSpace(
			because: "schema readback should expose package ownership for follow-up maintenance decisions");
		properties.ParentSchemaName.Should().NotBeNullOrWhiteSpace(
			because: "schema readback should expose inheritance context for existing-schema inspection");
		properties.PrimaryColumnName.Should().NotBeNullOrWhiteSpace(
			because: "schema readback should expose the primary key column");
		properties.PrimaryDisplayColumnName.Should().NotBeNullOrWhiteSpace(
			because: "schema readback should expose the primary display column");
		properties.Columns.Should().NotBeNullOrEmpty(
			because: "schema readback should expose nested columns for follow-up property inspection");
		properties.Columns!.Should().Contain(column => column.Name == "Name",
			because: "the built-in Contact schema should expose the Name column in the nested read model");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Returns the merged effective column set for a built-in schema when package-name is omitted.")]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("Get entity schema properties returns merged columns when package is omitted")]
	[AllureDescription("Uses the real MCP server to call get-entity-schema-properties WITHOUT package-name for the built-in Contact schema and verifies the merged/effective read returns the full column set, so custom columns contributed by other packages are not missed.")]
	public async Task GetEntitySchemaProperties_Should_Return_Merged_Columns_When_Package_Omitted() {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallGetSchemaPropertiesAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			null,
			"Contact",
			arrangeContext.CancellationTokenSource.Token);
		EntitySchemaPropertiesInfo properties = EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "get-entity-schema-properties must succeed without a package-name and return the merged effective schema");
		properties.Name.Should().Be("Contact",
			because: "the merged readback should identify the requested built-in schema");
		properties.Columns.Should().NotBeNullOrEmpty(
			because: "the merged read must expose the full column set even when no package is supplied");
		properties.Columns!.Should().Contain(column => column.Name == "Name",
			because: "standard columns must be present in the merged all-packages read");
		properties.Title.Should().NotBeNullOrWhiteSpace(
			because: "the merged read must map the schema caption from the runtime payload rather than leaving it null");
		properties.Columns!.Should().Contain(column => column.Indexed,
			because: "the merged read must map the per-column indexed flag from the runtime payload, not hardcode it to false");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Returns stable structured column metadata for Contact.Name so callers can inspect existing columns without destructive setup.")]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Get entity schema column properties returns stable metadata for Contact.Name")]
	[AllureDescription("Uses the real MCP server to call get-entity-schema-column-properties against the configured sandbox environment for Contact.Name and verifies key output fields are populated for column inspection workflows.")]
	public async Task GetEntitySchemaColumnProperties_Should_Return_Stable_ContactName_Metadata() {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallGetColumnPropertiesAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			"CrtCoreBase",
			"Contact",
			"Name",
			arrangeContext.CancellationTokenSource.Token);
		EntitySchemaColumnPropertiesInfo properties = EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "get-entity-schema-column-properties should return structured MCP data for a valid sandbox environment");
		properties.SchemaName.Should().Be("Contact",
			because: "the structured column readback should identify the requested schema");
		properties.ColumnName.Should().Be("Name",
			because: "the structured column readback should identify the requested column");
		properties.Source.Should().NotBeNullOrWhiteSpace(
			because: "column readback should expose whether the column is inherited or own");
		properties.Title.Should().NotBeNullOrWhiteSpace(
			because: "column readback should expose the business caption");
		properties.Type.Should().NotBeNullOrWhiteSpace(
			because: "column readback should expose the normalized friendly type name");
	}

	[Category("McpE2E.Sandbox")]
	[TestCase("CreatedBy", "4f367ca9-549b-4a1a-b64e-a40123f52ac0", "CrtCoreBase")]
	[TestCase("CreatedBy", "4f367ca9-549b-4a1a-b64e-a40123f52ac0", null)]
	[TestCase("CreatedOn", CurrentDateTimeSystemValueUId, "CrtCoreBase")]
	[TestCase("CreatedOn", CurrentDateTimeSystemValueUId, null)]
	[Description("Resolves native SystemValue captions on lookup and DateTime columns through both real MCP read modes without mutating the sandbox.")]
	[AllureTag(ReadColumnToolName)]
	[AllureName("SystemValue readback identifies the native default source")]
	[AllureDescription("Reads inherited Contact defaults through package-scoped and merged MCP routes and verifies localized source captions alongside unchanged canonical GUIDs.")]
	public async Task GetEntitySchemaColumnProperties_ShouldResolveSystemValueCaption_WhenColumnHasSystemDefault(
		string columnName, string sourceId, string? packageName) {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallGetColumnPropertiesAsync(
			arrangeContext.Session, arrangeContext.EnvironmentName, packageName, "Contact", columnName,
			arrangeContext.CancellationTokenSource.Token);
		EntitySchemaColumnPropertiesInfo properties =
			EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(callResult);

		// Assert
		AllureApi.Step("Verify successful structured readback", () =>
			callResult.IsError.Should().NotBeTrue(because: "native catalog enrichment must succeed for built-in defaults"));
		AllureApi.Step("Verify configured source identity", () => {
			properties.DefaultValue.Should().Be(sourceId, because: "the legacy value must remain the system-value identifier");
			properties.DefaultValueConfig.Should().NotBeNull(because: "SystemValue metadata must remain structured");
			properties.DefaultValueConfig!.Source.Should().Be("SystemValue", because: "the configured source is a system value");
			properties.DefaultValueConfig.ValueSource.Should().Be(sourceId, because: "the persisted selector must not become an evaluated value");
			properties.DefaultValueConfig.ResolvedValueSource.Should().Be(sourceId, because: "canonical IDs remain backward compatible");
		});
		AllureApi.Step("Verify native source caption", () => {
			properties.DefaultValueConfig!.DisplayValue.Should().NotBeNullOrWhiteSpace(
				because: "the connected user's native catalog must identify the configured source");
			properties.DefaultValueConfig.DisplayValue.Should().NotBe(sourceId, because: "the caption must add human-readable identification");
			properties.DefaultValueConfig.SourceResolution.Should().BeNull(because: "the built-in source resolves successfully");
			properties.DefaultValueConfig.RecordResolution.Should().BeNull(because: "system-value resolution is not record resolution");
		});
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Discovers Contact.Name through the merged runtime schema when package-name is omitted and reports unavailable designer-only flags as null.")]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Get entity schema column properties supports merged package-free discovery")]
	[AllureDescription("Uses the real MCP server and configured sandbox to verify package-free RuntimeEntitySchemaRequest discovery without replacing the package-scoped designer route.")]
	public async Task GetEntitySchemaColumnProperties_Should_Return_Merged_ContactName_Metadata() {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallGetColumnPropertiesAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			null,
			"Contact",
			"Name",
			arrangeContext.CancellationTokenSource.Token);
		EntitySchemaColumnPropertiesInfo properties =
			EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "omitting package-name must select merged runtime discovery on the real MCP path");
		properties.PackageName.Should().Be("(merged: all packages)",
			because: "the response must identify that it is not authoritative for one package layer");
		properties.ColumnName.Should().Be("Name",
			because: "the compiled Contact schema must expose its standard Name column");
		properties.TrackChanges.Should().BeNull(
			because: "the runtime route does not expose column track-changes and must not invent false");
		properties.LocalizableText.Should().BeNull(
			because: "the runtime route does not expose localizable-text and must not invent false");
		properties.DoNotControlIntegrity.Should().BeNull(
			because: "the runtime route does not expose integrity control and must not invent false");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Returns structured schema search results that already include package-name and title for follow-up MCP calls.")]
	[AllureTag(FindEntitySchemaTool.FindEntitySchemaToolName)]
	[AllureName("Find entity schema returns structured package ownership")]
	[AllureDescription("Uses the real MCP server to call find-entity-schema against the configured sandbox environment and verifies the structured response already contains package-name, package-maintainer, schema-name, and title fields so agents do not need a follow-up list-packages call.")]
	public async Task FindEntitySchema_Should_Return_Structured_Package_Ownership() {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallFindEntitySchemaAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			schemaName: "Contact",
			cancellationToken: arrangeContext.CancellationTokenSource.Token);
		EntitySchemaSearchResult[] results = EntitySchemaStructuredResultParser.Extract<EntitySchemaSearchResult[]>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "find-entity-schema should return structured MCP data for a valid sandbox environment");
		results.Should().NotBeEmpty(
			because: "the sandbox environment should expose the Contact schema for exact lookup");
		results.Should().Contain(result =>
				string.Equals(result.SchemaName, "Contact", StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(result.PackageName)
				&& result.PackageMaintainer != null,
			because: "find-entity-schema should return package-name and package-maintainer directly so callers can chain follow-up MCP requests without list-packages");
		results.Should().Contain(result =>
				string.Equals(result.SchemaName, "Contact", StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(result.Title),
			because: "the search must return the object's title, so callers do not need get-entity-schema-properties for it");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("The search and both properties tools read titles in the same culture over the real MCP server.")]
	[AllureTag(FindEntitySchemaTool.FindEntitySchemaToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("Entity schema tools agree on titles")]
	[AllureDescription("Reads the Contact title with find-entity-schema and get-entity-schema-properties, and the Contact.Name column title with both properties tools, each for the CrtCoreBase layer, and verifies that the titles are equal.")]
	public async Task EntitySchemaTools_ShouldReturnTheSameTitle_WhenReadingOneLayer() {
		// Arrange
		const string packageName = "CrtCoreBase";
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();
		CancellationToken cancellationToken = arrangeContext.CancellationTokenSource.Token;

		// Act
		EntitySchemaSearchResult[] layers = EntitySchemaStructuredResultParser.Extract<EntitySchemaSearchResult[]>(
			await CallFindEntitySchemaAsync(arrangeContext.Session, arrangeContext.EnvironmentName,
				schemaName: "Contact", cancellationToken: cancellationToken));
		EntitySchemaPropertiesInfo schema = EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(
			await CallGetSchemaPropertiesAsync(arrangeContext.Session, arrangeContext.EnvironmentName, packageName,
				"Contact", cancellationToken));
		EntitySchemaColumnPropertiesInfo column =
			EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(
				await CallGetColumnPropertiesAsync(arrangeContext.Session, arrangeContext.EnvironmentName, packageName,
					"Contact", "Name", cancellationToken));

		// Assert
		schema.Title.Should().NotBeNullOrWhiteSpace(because: "Contact has a title on every Creatio site");
		layers.Single(layer => layer.PackageName == packageName).Title.Should().Be(schema.Title,
			because: "both tools must answer in the connected user's culture");
		column.Title.Should().Be(schema.Columns!.Single(candidate => candidate.Name == "Name").Title,
			because: "the column tool must use the same culture as the schema tool");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("An object with an English title only reports its own title, never its parent's, in both properties views and in the search.")]
	[AllureTag(CreateToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureTag(FindEntitySchemaTool.FindEntitySchemaToolName)]
	[AllureName("Untranslated object keeps its own title")]
	[AllureDescription("Creates a sandbox child of BaseEntity, sets an en-US-only title through set-entity-schema-properties, and verifies the merged and the package views of get-entity-schema-properties and find-entity-schema all report that title. The sandbox user reads en-US: the skip of a title the site copied from the parent under another culture is covered by unit tests, because it needs a non-English profile on the shared sandbox user.")]
	public async Task EntitySchemaTools_ShouldReturnOwnTitle_WhenObjectHasEnglishTitleOnly() {
		// Arrange
		await using EntitySchemaArrangeContext arrangeContext = await ArrangeSandboxPackageAsync();
		CancellationToken cancellationToken = arrangeContext.CancellationTokenSource.Token;
		const string ownTitle = "Untranslated vehicle";
		AssertCommandSucceeded(await ActCreateEntitySchemaAsync(arrangeContext),
			"create-entity-schema should succeed before the title is set");
		AssertCommandSucceeded(McpCommandExecutionParser.Extract(await CallSetEntitySchemaPropertiesAsync(
				arrangeContext.Session, arrangeContext.EnvironmentName, arrangeContext.PackageName,
				arrangeContext.SchemaName, cancellationToken, titleLocalizations: BuildLocalizations(ownTitle))),
			"set-entity-schema-properties should store the en-US title");

		// Act
		EntitySchemaPropertiesInfo packageView = await ActGetSchemaPropertiesAsync(arrangeContext);
		EntitySchemaPropertiesInfo mergedView = EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(
			await CallGetSchemaPropertiesAsync(arrangeContext.Session, arrangeContext.EnvironmentName, null,
				arrangeContext.SchemaName, cancellationToken));
		EntitySchemaSearchResult[] layers = EntitySchemaStructuredResultParser.Extract<EntitySchemaSearchResult[]>(
			await CallFindEntitySchemaAsync(arrangeContext.Session, arrangeContext.EnvironmentName,
				schemaName: arrangeContext.SchemaName, cancellationToken: cancellationToken));

		// Assert
		packageView.Title.Should().Be(ownTitle, because: "the package layer's own title is the object's title");
		mergedView.Title.Should().Be(ownTitle, because: "the merged view must not answer with the parent's title");
		layers.Single(layer => layer.PackageName == arrangeContext.PackageName).Title.Should().Be(ownTitle,
			because: "the search and the properties tools must agree on an untranslated object's title");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Finds an entity schema through a case-insensitive substring search over the real MCP server.")]
	[AllureTag(FindEntitySchemaTool.FindEntitySchemaToolName)]
	[AllureName("Find entity schema supports substring discovery")]
	[AllureDescription("Calls find-entity-schema with a case-insensitive substring of Contact and verifies that the structured MCP response contains the matching schema.")]
	public async Task FindEntitySchema_Should_Return_Substring_Matches() {
		// Arrange
		await using SandboxFindEntitySchemaArrangeContext arrangeContext = await ArrangeSandboxFindEntitySchemaAsync();

		// Act
		CallToolResult callResult = await CallFindEntitySchemaAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			searchPattern: "ontac",
			cancellationToken: arrangeContext.CancellationTokenSource.Token);
		EntitySchemaSearchResult[] results = EntitySchemaStructuredResultParser.Extract<EntitySchemaSearchResult[]>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: $"a valid substring search should return structured MCP data without a transport error. Content: {JsonSerializer.Serialize(callResult.Content)}");
		results.Should().Contain(result =>
			string.Equals(result.SchemaName, "Contact", StringComparison.OrdinalIgnoreCase),
			because: "case-insensitive substring discovery should find the sandbox Contact schema");
	}

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("Reports a readable failure when find-entity-schema is invoked with an unknown environment name.")]
	[AllureTag(FindEntitySchemaTool.FindEntitySchemaToolName)]
	[AllureName("Find entity schema reports invalid environment failures")]
	[AllureDescription("Uses the real MCP server to call find-entity-schema with a guaranteed-missing environment name and verifies the failure is surfaced to the caller.")]
	public async Task FindEntitySchema_Should_Report_Invalid_Environment() {
		// Arrange
		await using InvalidEnvironmentArrangeContext arrangeContext = await ArrangeInvalidEnvironmentAsync();

		// Act
		CallToolResult callResult = await CallFindEntitySchemaAsync(
			arrangeContext.Session,
			arrangeContext.EnvironmentName,
			schemaName: "Contact",
			cancellationToken: arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertTopLevelFailure(callResult, arrangeContext.EnvironmentName,
			"unknown environment names should be reported before any schema search is executed");
	}

	private async Task<SandboxFindEntitySchemaArrangeContext> ArrangeSandboxFindEntitySchemaAsync() {
		return await AllureApi.Step("Arrange sandbox MCP session for non-destructive find-entity-schema checks", async () => {
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			TestConfiguration.EnsureSandboxIsConfigured(settings);
			CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(2));
			McpServerSession session = Session;
			await Task.CompletedTask;
			return new SandboxFindEntitySchemaArrangeContext(
				settings.Sandbox.EnvironmentName!,
				session,
				cancellationTokenSource);
		});
	}

	private async Task<EntitySchemaArrangeContext> ArrangeSandboxPackageAsync() {
		return await AllureApi.Step("Arrange a unique schema in the shared sandbox package and MCP session for entity schema tools", async () => {
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			if (!settings.AllowDestructiveMcpTests) {
				Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run destructive entity schema MCP end-to-end tests.");
			}

			TestConfiguration.EnsureSandboxIsConfigured(settings);
			CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(8));

			(string environmentName, string packageName) =
				await EnsureSharedSandboxPackageAsync(settings, cancellationTokenSource.Token);

			// Each test gets its own schema inside the shared package so creates never collide; the
			// column names are constants but live in distinct schemas, so they do not clash either.
			string schemaName = $"Usr{Guid.NewGuid():N}";
			McpServerSession session = Session;
			return new EntitySchemaArrangeContext(
				_sharedRootDirectory!,
				environmentName,
				packageName,
				schemaName,
				"UsrName",
				"UsrSortOrder",
				"UsrCode",
				session,
				cancellationTokenSource);
		});
	}

	/// <summary>
	/// Lazily creates one entity schema inside the shared sandbox package (created once, on the first
	/// call) that every column-mutation test operates on, instead of each test paying for its own
	/// create-entity-schema round trip. Subsequent calls return a context pointed at the same cached
	/// schema name — with a fresh CancellationTokenSource per test, so per-test timeouts stay isolated
	/// even though the schema is shared. Relies on the fixture being [NonParallelizable], the same as the
	/// shared package it builds on. Callers must still use a column name unique to that test: mutations
	/// land on the one shared schema, so a name collision would corrupt an unrelated test's fixture state.
	/// </summary>
	private async Task<EntitySchemaArrangeContext> ArrangeSharedSchemaAsync() {
		EntitySchemaArrangeContext packageContext = await ArrangeSandboxPackageAsync();
		if (_sharedSchemaName is null) {
			CommandExecutionEnvelope createResult = await ActCreateEntitySchemaAsync(packageContext);
			AssertCommandSucceeded(createResult,
				"create-entity-schema should succeed while provisioning the fixture's shared entity schema");
			_sharedSchemaName = packageContext.SchemaName;
		}

		return packageContext with { SchemaName = _sharedSchemaName };
	}

	/// <summary>
	/// Lazily provisions a single sandbox workspace + package (created, pushed and unlocked once) that
	/// every destructive entity-schema test shares, replacing the former per-test push-workspace round
	/// trip. Subsequent calls return the cached package. Guarded by Assert.Ignore so only the package
	/// tests skip when the stand is unavailable; relies on the fixture being [NonParallelizable].
	/// </summary>
	private async Task<(string environmentName, string packageName)> EnsureSharedSandboxPackageAsync(
		McpE2ESettings settings,
		CancellationToken cancellationToken) {
		if (_sharedPackageName is not null) {
			return (_sharedEnvironmentName!, _sharedPackageName);
		}

		string environmentName = settings.Sandbox.EnvironmentName!;
		try {
			await ClioCliCommandRunner.EnsureCliogateInstalledAsync(settings, environmentName, cancellationToken);
		}
		catch (Exception ex) {
			Assert.Ignore(
				$"Skipping destructive entity schema MCP end-to-end test because cliogate could not be installed or verified for '{environmentName}'. {ex.Message}");
		}

		string rootDirectory = Path.Combine(Path.GetTempPath(), $"clio-entity-schema-mcp-e2e-{Guid.NewGuid():N}");
		Directory.CreateDirectory(rootDirectory);
		string workspaceName = $"workspace-{Guid.NewGuid():N}";
		string workspacePath = Path.Combine(rootDirectory, workspaceName);
		string packageName = $"Pkg{Guid.NewGuid():N}".Substring(0, 18);

		await CreateEmptyWorkspaceAsync(settings, rootDirectory, workspaceName, cancellationToken);
		await AddPackageAsync(settings, workspacePath, packageName, cancellationToken);
		await PushWorkspaceAsync(settings, workspacePath, environmentName, packageName, cancellationToken);
		await ClioCliCommandRunner.WaitForEnvironmentRecoveryAsync(settings, environmentName, cancellationToken);
		await EnsureSysSettingAsync(
			settings,
			environmentName,
			TextDefaultSettingCode,
			"Entity schema MCP E2E default",
			"Text",
			cancellationToken);
		await EnsureSysSettingAsync(
			settings,
			environmentName,
			DecimalDefaultSettingCode,
			"1.5",
			"Decimal",
			cancellationToken);

		_sharedRootDirectory = rootDirectory;
		_sharedEnvironmentName = environmentName;
		_sharedPackageName = packageName;
		return (environmentName, packageName);
	}

	private async Task<InvalidEnvironmentArrangeContext> ArrangeInvalidEnvironmentAsync() {
		return await AllureApi.Step("Arrange invalid-environment MCP session for entity schema tools", async () => {
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(2));
			McpServerSession session = Session;
			await Task.CompletedTask;
			return new InvalidEnvironmentArrangeContext(
				$"missing-entity-schema-env-{Guid.NewGuid():N}",
				session,
				cancellationTokenSource);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActCreateEntitySchemaAsync(EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking create-entity-schema through MCP", async () => {
			CallToolResult callResult = await CallCreateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				columns: [
					// `column-name` (the canonical column identity field, alias `name`) on a create-entity-schema
					// column: the create path dropped it and serialized name:null before issue #947.
					new Dictionary<string, object?> {
						["column-name"] = arrangeContext.InitialColumnName,
						["type"] = "Text",
						["title-localizations"] = BuildLocalizations("Vehicle name")
					}
				]);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActCreateEntitySchemaWithMaskedTextColumnAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName) {
		return await AllureApi.Step("Act by invoking create-entity-schema through MCP with a masked text column", async () => {
			CallToolResult callResult = await CallCreateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				columns: [
					new Dictionary<string, object?> {
						["name"] = columnName,
						["type"] = "Text",
						["title-localizations"] = BuildLocalizations("Masked text"),
						["masked"] = true
					}
				]);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<EntitySchemaPropertiesInfo> ActGetSchemaPropertiesAsync(
		EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking get-entity-schema-properties through MCP", async () => {
			CallToolResult callResult = await CallGetSchemaPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token);
			return EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddEntitySchemaColumnAsync(
		EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				arrangeContext.AddedColumnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "ShortText",
				titleLocalizations: BuildLocalizations("Vehicle code"),
				indexed: true,
				defaultValueSource: "Const",
				defaultValue: "Draft");
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActCreateLookupAsync(EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking create-lookup through MCP", async () => {
			CallToolResult callResult = await CallCreateLookupAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				columns: [
					new Dictionary<string, object?> {
						["name"] = arrangeContext.LookupColumnName,
						["type"] = "Integer",
						["title-localizations"] = BuildLocalizations("Sort order"),
						["cloneable"] = false
					}
				]);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActCreateLookupWithoutCustomColumnsAsync(EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking create-lookup through MCP without custom columns", async () => {
			CallToolResult callResult = await CallCreateLookupAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActModifyEntitySchemaColumnAsync(
		EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for modify", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				arrangeContext.AddedColumnName,
				arrangeContext.CancellationTokenSource.Token,
				titleLocalizations: BuildLocalizations("Vehicle code updated"),
				defaultValueSource: "None");
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActRemoveEntitySchemaColumnAsync(
		EntitySchemaArrangeContext arrangeContext) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for remove", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"remove",
				arrangeContext.AddedColumnName,
				arrangeContext.CancellationTokenSource.Token);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddDateTimeColumnWithStructuredDefaultAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for a structured system-value default", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "DateTime",
				titleLocalizations: BuildLocalizations("Start date"),
				defaultValueConfig: BuildSystemValueDefaultValueConfig("Current Time and Date"));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddTextColumnWithStructuredSettingsDefaultAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for a structured settings default", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Text",
				titleLocalizations: BuildLocalizations("Title"),
				defaultValueConfig: BuildSettingsDefaultValueConfig(TextDefaultSettingCode));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddColumnWithDecimalSettingDefaultAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName,
		string columnType) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for a decimal setting default", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				type: columnType,
				titleLocalizations: BuildLocalizations(columnName),
				defaultValueConfig: BuildSettingsDefaultValueConfig(DecimalDefaultSettingCode));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddTextColumnWithSequenceMaskDefaultAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName,
		string mask = "LN-{0}") {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for a Sequence default expressed as a masked value", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Text",
				titleLocalizations: BuildLocalizations("Loan number"),
				defaultValueConfig: BuildSequenceDefaultValueConfig(mask, 5));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddLookupColumnWithMissingConstDefaultAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName,
		string missingRecordId) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for a lookup Const default pointing at a missing record", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "Lookup",
				titleLocalizations: BuildLocalizations("Owner"),
				referenceSchemaName: "Contact",
				defaultValueConfig: BuildConstDefaultValueConfig(missingRecordId));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActAddColumnWithUsageTypeAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName,
		string usageType) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP to add a column with a usage-type", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"add",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				type: "ShortText",
				titleLocalizations: BuildLocalizations("Usage column"),
				usageType: usageType);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActModifyColumnTitleOnlyAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName,
		string title) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP to change only the title", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				titleLocalizations: BuildLocalizations(title));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActBatchAddLocalizedTextColumnAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName) {
		return await AllureApi.Step("Act by invoking update-entity-schema through MCP for a localized text column", async () => {
			CallToolResult callResult = await CallUpdateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				[
					new Dictionary<string, object?> {
						["action"] = "add",
						["column-name"] = columnName,
						["type"] = "Text",
						["title-localizations"] = BuildLocalizations("Status")
					}
				]);
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	/// <summary>
	/// Adds every plain "add a column and read it back" fixture column in ONE update-entity-schema batch,
	/// once per fixture, and hands the same envelope to each test that asserts on one of them.
	/// </summary>
	/// <remarks>
	/// Four tests each ran their own batch against the one shared schema, so the stand compiled the same
	/// schema four times — about 25s apiece — to add columns that never interact. The batch is the tool's
	/// own supported shape, so nothing about the operation under test changes; each test still reads back
	/// and asserts only its own column. The trade-off is deliberate: a column type that fails to add now
	/// fails all three tests at once rather than one, which is the cost of paying for the compile once.
	/// The localized-text column stays outside this batch on purpose — see its test.
	/// </remarks>
	private async Task<CommandExecutionEnvelope> ActSharedBatchAddColumnsAsync(
		EntitySchemaArrangeContext arrangeContext) {
		if (_sharedBatchAddResult is not null) {
			return _sharedBatchAddResult;
		}
		CommandExecutionEnvelope batchResult = await AllureApi.Step(
			"Act by invoking update-entity-schema through MCP for the fixture's shared column batch", async () => {
			CallToolResult callResult = await CallUpdateEntitySchemaAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				arrangeContext.CancellationTokenSource.Token,
				[
					new Dictionary<string, object?> {
						["action"] = "add",
						["column-name"] = BinaryColumnName,
						["type"] = "Binary",
						["title-localizations"] = BuildLocalizations("Payload")
					},
					new Dictionary<string, object?> {
						["action"] = "add",
						["column-name"] = ImageColumnName,
						["type"] = "Image",
						["title-localizations"] = BuildLocalizations("Preview")
					},
					new Dictionary<string, object?> {
						["action"] = "add",
						["column-name"] = FileColumnName,
						["type"] = "File",
						["title-localizations"] = BuildLocalizations("Document")
					},
					new Dictionary<string, object?> {
						["action"] = "add",
						["column-name"] = ImageLookupColumnName,
						["type"] = "ImageLookup",
						["title-localizations"] = BuildLocalizations("Photo")
					},
					new Dictionary<string, object?> {
						["action"] = "add",
						["column-name"] = BatchUsageColumnName,
						["type"] = "ShortText",
						["title-localizations"] = BuildLocalizations("Batch usage column"),
						["usage-type"] = "Advanced"
					}
				]);
			return McpCommandExecutionParser.Extract(callResult);
		});
		if (batchResult.ExitCode != 0) {
			// Not cached: replaying one bad round trip to the other callers reports it as several broken
			// tests and hides that a rerun of the batch would have succeeded.
			return batchResult;
		}
		_sharedBatchAddResult = batchResult;
		return _sharedBatchAddResult;
	}

	private CommandExecutionEnvelope? _sharedBatchAddResult;

	private const string BinaryColumnName = "UsrPayload";
	private const string ImageColumnName = "UsrPreview";
	private const string FileColumnName = "UsrDocument";
	private const string ImageLookupColumnName = "UsrPhoto";
	private const string LocalizedTextColumnName = "UsrStatus";
	private const string BatchUsageColumnName = "UsrBatchUsage";

	private static async Task<EntitySchemaColumnPropertiesInfo> ActGetColumnPropertiesAsync(
		EntitySchemaArrangeContext arrangeContext,
		string? columnName = null) {
		return await AllureApi.Step("Act by invoking get-entity-schema-column-properties through MCP", async () => {
			CallToolResult callResult = await CallGetColumnPropertiesAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				columnName ?? arrangeContext.AddedColumnName,
				arrangeContext.CancellationTokenSource.Token);
			return EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(callResult);
		});
	}

	private static async Task<CommandExecutionEnvelope> ActModifyLocalizedTextColumnWithStructuredSettingsDefaultAsync(
		EntitySchemaArrangeContext arrangeContext,
		string columnName) {
		return await AllureApi.Step("Act by invoking modify-entity-schema-column through MCP for a localized column follow-up default", async () => {
			CallToolResult callResult = await CallModifyEntitySchemaColumnAsync(
				arrangeContext.Session,
				arrangeContext.EnvironmentName,
				arrangeContext.PackageName,
				arrangeContext.SchemaName,
				"modify",
				columnName,
				arrangeContext.CancellationTokenSource.Token,
				defaultValueConfig: BuildSettingsDefaultValueConfig(TextDefaultSettingCode));
			return McpCommandExecutionParser.Extract(callResult);
		});
	}

	[TestCase(true)]
	[TestCase(false)]
	[Category("McpE2E.Sandbox")]
	// LocalOnly classifies the whole fixture; keep this probe explicit, manual, and CI-guarded.
	[Category("McpE2E.Manual")]
	[Explicit("Publishes schema changes on an exclusively owned disposable instance.")]
	[Description("Persists the DB-view flag through create and set MCP tools and proves the database-table boundary.")]
	[AllureTag(CreateToolName)]
	[AllureTag(SetSchemaToolName)]
	public async Task EntitySchema_ShouldPersistDbView_WhenCreatedAndUpdated(bool initialValue) {
		// Arrange
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions("Requires an exclusive disposable instance.");
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.RequirePostgreSqlSandbox(settings);
		await using EntitySchemaArrangeContext context = await ArrangeSandboxPackageAsync();
		SandboxEnvironmentContext sandbox = SandboxEnvironmentResolver.Resolve(settings);
		// Act
		CallToolResult created = await CallCreateEntitySchemaAsync(context.Session, context.EnvironmentName,
			context.PackageName, context.SchemaName, context.CancellationTokenSource.Token, isDBView: initialValue);
		EntitySchemaPropertiesInfo before = await ActGetSchemaPropertiesAsync(context);
		bool tableExists = PostgresTableProbe.Exists(sandbox.DatabaseConnectionString, context.SchemaName);
		// Assert
		AllureApi.Step("Verify creation and physical table boundary", () => {
			AssertCommandSucceeded(McpCommandExecutionParser.Extract(created), "creation must persist the requested DB-view kind");
			before.DbView.Should().Be(initialValue, because: "the designer must return the saved flag");
			before.Virtual.Should().BeFalse(because: "a database view is independent of a virtual entity");
			tableExists.Should().Be(!initialValue, because: "the platform creates tables only for ordinary entities");
		});
		// Act
		CallToolResult updated = await CallSetEntitySchemaPropertiesAsync(context.Session, context.EnvironmentName,
			context.PackageName, context.SchemaName, context.CancellationTokenSource.Token, isDBView: !initialValue);
		EntitySchemaPropertiesInfo after = await ActGetSchemaPropertiesAsync(context);
		// Assert
		AllureApi.Step("Verify explicit true and false updates", () => {
			AssertCommandSucceeded(McpCommandExecutionParser.Extract(updated), "the flag-only property update must succeed");
			after.DbView.Should().Be(!initialValue, because: "both setting and clearing must survive reload");
		});
	}

	private static async Task<CallToolResult> CallCreateEntitySchemaAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string schemaName,
		CancellationToken cancellationToken,
		IReadOnlyList<Dictionary<string, object?>>? columns = null,
		bool isVirtual = false, bool? isDBView = null, string? parentSchemaName = null) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(CreateToolName,
			because: "the create-entity-schema MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["package-name"] = packageName,
			["schema-name"] = schemaName,
			["title-localizations"] = BuildLocalizations("Vehicle"),
			["columns"] = columns,
			["is-virtual"] = isVirtual,
			["is-db-view"] = isDBView
		};
		if (!string.IsNullOrWhiteSpace(parentSchemaName)) {
			args["parent-schema-name"] = parentSchemaName;
		}
		return await session.CallToolAsync(
			CreateToolName,
			new Dictionary<string, object?> { ["args"] = args },
			cancellationToken);
	}

	private static async Task<CallToolResult> CallCreateLookupAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string schemaName,
		CancellationToken cancellationToken,
		IReadOnlyList<Dictionary<string, object?>>? columns = null) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(CreateLookupToolName,
			because: "the create-lookup MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		return await session.CallToolAsync(
			CreateLookupToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["schema-name"] = schemaName,
					["title-localizations"] = BuildLocalizations("Order status"),
					["columns"] = columns
				}
			},
			cancellationToken);
	}

	private static async Task<CallToolResult> CallFindEntitySchemaAsync(
		McpServerSession session,
		string environmentName,
		CancellationToken cancellationToken,
		string? schemaName = null,
		string? searchPattern = null,
		string? uid = null) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(FindEntitySchemaTool.FindEntitySchemaToolName,
			because: "the find-entity-schema MCP tool must be advertised before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName
		};
		if (schemaName != null) args["schema-name"] = schemaName;
		if (searchPattern != null) args["search-pattern"] = searchPattern;
		if (uid != null) args["uid"] = uid;

		return await session.CallToolAsync(
			FindEntitySchemaTool.FindEntitySchemaToolName,
			new Dictionary<string, object?> { ["args"] = args },
			cancellationToken);
	}

	private static async Task<CallToolResult> CallGetSchemaPropertiesAsync(
		McpServerSession session,
		string environmentName,
		string? packageName,
		string schemaName,
		CancellationToken cancellationToken) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(ReadSchemaToolName,
			because: "the get-entity-schema-properties MCP tool must be advertised before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["schema-name"] = schemaName
		};
		if (packageName is not null) {
			args["package-name"] = packageName;
		}

		return await session.CallToolAsync(
			ReadSchemaToolName,
			new Dictionary<string, object?> {
				["args"] = args
			},
			cancellationToken);
	}

	private static async Task<CallToolResult> CallGetColumnPropertiesAsync(
		McpServerSession session,
		string environmentName,
		string? packageName,
		string schemaName,
		string columnName,
		CancellationToken cancellationToken) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(ReadColumnToolName,
			because: "the get-entity-schema-column-properties MCP tool must be advertised before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["schema-name"] = schemaName,
			["column-name"] = columnName
		};
		if (packageName is not null) {
			args["package-name"] = packageName;
		}

		return await session.CallToolAsync(
			ReadColumnToolName,
			new Dictionary<string, object?> {
				["args"] = args
			},
			cancellationToken);
	}

	private static async Task<CallToolResult> CallSetEntitySchemaPropertiesAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string schemaName,
		CancellationToken cancellationToken,
		string? primaryDisplayColumn = null,
		IReadOnlyDictionary<string, string>? titleLocalizations = null, bool? isDBView = null,
		string? primaryColorColumn = null,
		bool? useLiveEditing = null) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName,
			because: "the set-entity-schema-properties MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["package-name"] = packageName,
			["schema-name"] = schemaName
		};
		if (!string.IsNullOrWhiteSpace(primaryDisplayColumn)) {
			args["primary-display-column"] = primaryDisplayColumn;
		}
		if (!string.IsNullOrWhiteSpace(primaryColorColumn)) {
			args["primary-color-column"] = primaryColorColumn;
		}
		if (isDBView.HasValue) {
			args["is-db-view"] = isDBView.Value;
		}
		if (useLiveEditing.HasValue) {
			args["use-live-editing"] = useLiveEditing.Value;
		}
		if (titleLocalizations is { Count: > 0 }) {
			args["title-localizations"] = titleLocalizations;
		}

		return await session.CallToolAsync(
			SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName,
			new Dictionary<string, object?> { ["args"] = args },
			cancellationToken);
	}

	private static async Task<CallToolResult> CallModifyEntitySchemaColumnAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string schemaName,
		string action,
		string columnName,
		CancellationToken cancellationToken,
		string? type = null,
		Dictionary<string, string>? titleLocalizations = null,
		bool? indexed = null,
		string? defaultValueSource = null,
		string? defaultValue = null,
		Dictionary<string, object?>? defaultValueConfig = null,
		string? referenceSchemaName = null,
		string? usageType = null) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(ModifyToolName,
			because: "the modify-entity-schema-column MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["package-name"] = packageName,
			["schema-name"] = schemaName,
			["action"] = action,
			["column-name"] = columnName
		};
		if (!string.IsNullOrWhiteSpace(usageType)) {
			args["usage-type"] = usageType;
		}
		if (!string.IsNullOrWhiteSpace(type)) {
			args["type"] = type;
		}
		if (!string.IsNullOrWhiteSpace(referenceSchemaName)) {
			args["reference-schema-name"] = referenceSchemaName;
		}
		if (titleLocalizations?.Count > 0) {
			args["title-localizations"] = titleLocalizations;
		}
		if (indexed.HasValue) {
			args["indexed"] = indexed.Value;
		}
		if (!string.IsNullOrWhiteSpace(defaultValueSource)) {
			args["default-value-source"] = defaultValueSource;
		}
		if (defaultValue is not null) {
			args["default-value"] = defaultValue;
		}
		if (defaultValueConfig?.Count > 0) {
			args["default-value-config"] = defaultValueConfig;
		}

		return await session.CallToolAsync(
			ModifyToolName,
			new Dictionary<string, object?> { ["args"] = args },
			cancellationToken);
	}

	private static async Task<CallToolResult> CallUpdateEntitySchemaAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string schemaName,
		CancellationToken cancellationToken,
		IReadOnlyList<Dictionary<string, object?>> operations) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(UpdateToolName,
			because: "the update-entity-schema MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		return await session.CallToolAsync(
			UpdateToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["schema-name"] = schemaName,
					["operations"] = operations
				}
			},
			cancellationToken);
	}

	[AllureStep("Assert command execution succeeded")]
	private static void AssertCommandSucceeded(CommandExecutionEnvelope execution, string because) {
		execution.ExitCode.Should().Be(0, because: $"{because}.{DescribeExecution(execution)}");
	}

	/// <summary>
	/// Renders the execution log and log-file path carried by <paramref name="execution"/> so a non-zero
	/// exit code reports what the tool actually said. Without it a CI failure reads only
	/// "expected 0, found 1", which cannot distinguish a loaded stand from a real defect.
	/// </summary>
	private static string DescribeExecution(CommandExecutionEnvelope execution) {
		string separator = System.Environment.NewLine;
		string diagnostics = execution.Output is { Count: > 0 }
			? string.Join(separator, execution.Output.Select(message => $"[{message.MessageType}] {message.Value}"))
			: "(the tool returned no execution-log-messages)";
		string logFile = string.IsNullOrWhiteSpace(execution.LogFilePath)
			? "(none reported)"
			: execution.LogFilePath!;
		return $"{separator}Execution log:{separator}{diagnostics}{separator}Log file: {logFile}";
	}

	[AllureStep("Assert no live-data-update no-effect warning")]
	private static void AssertNoLiveEditingNoEffectWarning(CommandExecutionEnvelope execution) {
		execution.Output?.Should().NotContain(
			message => message.MessageType == LogDecoratorType.Warning
				&& message.Value != null
				&& message.Value.Contains("the value the runtime uses is still true"),
			because: "the sandbox schema is written in the package that owns it, so the write reaches the runtime and the no-effect warning must stay unraised");
	}

	[AllureStep("Assert execution includes Info message")]
	private static void AssertIncludesInfoMessage(CommandExecutionEnvelope execution, string because) {
		execution.Output.Should().NotBeNullOrEmpty(
			because: "successful command execution should emit human-readable diagnostics");
		execution.Output!.Should().Contain(message => message.MessageType == LogDecoratorType.Info,
			because: because);
	}

	[AllureStep("Assert configuration publish progress message")]
	private static void AssertIncludesPublishMessage(CommandExecutionEnvelope execution, string because) {
		execution.Output.Should().NotBeNullOrEmpty(
			because: "successful command execution should emit human-readable diagnostics");
		execution.Output!.Should().Contain(message => message.MessageType == LogDecoratorType.Info
				&& message.Value != null
				&& message.Value.Contains("published", StringComparison.OrdinalIgnoreCase),
			because: because);
	}

	[AllureStep("Assert OData entities rebuild progress message")]
	private static void AssertIncludesODataBuildMessage(CommandExecutionEnvelope execution, string because) {
		execution.Output.Should().NotBeNullOrEmpty(
			because: "successful command execution should emit human-readable diagnostics");
		execution.Output!.Should().Contain(message => message.MessageType == LogDecoratorType.Info
				&& message.Value != null
				&& message.Value.Contains("OData entities rebuild requested", StringComparison.OrdinalIgnoreCase),
			because: because);
	}

	[AllureStep("Assert structured schema properties")]
	private static void AssertSchemaProperties(EntitySchemaPropertiesInfo properties, EntitySchemaArrangeContext arrangeContext) {
		properties.Name.Should().Be(arrangeContext.SchemaName,
			because: "the created schema should be readable through the structured schema properties tool");
		properties.PackageName.Should().Be(arrangeContext.PackageName,
			because: "the structured result should report the package that owns the created schema");
		properties.ParentSchemaName.Should().NotBeNullOrWhiteSpace(
			because: "create-entity-schema should assign a parent schema so the entity has a valid inheritance chain");
		properties.Title.Should().Be("Vehicle",
			because: "the structured result should preserve the schema title from creation");
		properties.OwnColumnCount.Should().BeGreaterThan(0,
			because: "the created schema should contain at least the created text column and generated primary guid column");
		properties.Columns.Should().NotBeNullOrEmpty(
			because: "the structured schema readback should expose nested columns for direct verification");
		properties.Columns!.Should().Contain(column =>
			column.Name == arrangeContext.InitialColumnName
			&& column.Source == "own"
			&& column.Title == "Vehicle name",
			because: "the created schema should surface the initially created own column in data.columns");
	}

	[AllureStep("Assert schema properties after add")]
	private static void AssertSchemaPropertiesAfterAdd(
		EntitySchemaPropertiesInfo properties,
		EntitySchemaArrangeContext arrangeContext) {
		properties.Columns.Should().NotBeNull(
			because: "schema readback after add should still include nested columns");
		EntitySchemaPropertyColumnInfo addedColumn = properties.Columns!.Single(column =>
			column.Name == arrangeContext.AddedColumnName);
		addedColumn.Source.Should().Be("own",
			because: "columns added through modify-entity-schema-column should be reported as own");
		addedColumn.Type.Should().Be("ShortText",
			because: "the schema readback should preserve the added frontend-compatible column type alias");
		addedColumn.Indexed.Should().BeTrue(
			because: "schema readback should include indexed state for added columns");
	}

	[AllureStep("Assert schema properties after modify")]
	private static void AssertSchemaPropertiesAfterModify(
		EntitySchemaPropertiesInfo properties,
		EntitySchemaArrangeContext arrangeContext) {
		properties.Columns.Should().NotBeNull(
			because: "schema readback after modify should still include nested columns");
		EntitySchemaPropertyColumnInfo modifiedColumn = properties.Columns!.Single(column =>
			column.Name == arrangeContext.AddedColumnName);
		modifiedColumn.Title.Should().Be("Vehicle code updated",
			because: "schema readback should reflect updated column metadata after modify");
		modifiedColumn.Source.Should().Be("own",
			because: "the modified column should remain an own column after update");
	}

	[AllureStep("Assert structured column properties")]
	private static void AssertAddedColumnProperties(EntitySchemaColumnPropertiesInfo properties, EntitySchemaArrangeContext arrangeContext) {
		properties.SchemaName.Should().Be(arrangeContext.SchemaName,
			because: "the structured result should identify the mutated schema");
		properties.ColumnName.Should().Be(arrangeContext.AddedColumnName,
			because: "the added column should be readable through the structured column properties tool");
		properties.Source.Should().Be("own",
			because: "columns added through modify-entity-schema-column should be reported as own columns");
		properties.Type.Should().Be("ShortText",
			because: "the structured result should preserve the added frontend-compatible column type alias");
		properties.Title.Should().Be("Vehicle code",
			because: "the structured result should preserve the added column title");
		properties.Indexed.Should().BeTrue(
			because: "the structured result should preserve boolean mutation flags");
		properties.DefaultValueSource.Should().Be("Const",
			because: "the structured result should preserve explicit default-value-source metadata");
		properties.DefaultValue.Should().Be("Draft",
			because: "the structured result should preserve the configured default value");
	}

	[AllureStep("Assert structured modified column properties")]
	private static void AssertModifiedColumnProperties(EntitySchemaColumnPropertiesInfo properties, EntitySchemaArrangeContext arrangeContext) {
		properties.SchemaName.Should().Be(arrangeContext.SchemaName,
			because: "the structured result should still identify the mutated schema after modify");
		properties.ColumnName.Should().Be(arrangeContext.AddedColumnName,
			because: "the modified column should still be addressable by the same name");
		properties.Title.Should().Be("Vehicle code updated",
			because: "the structured result should preserve the updated column title");
		properties.DefaultValueSource.Should().BeNull(
			because: "clearing a default should be reflected in the structured result");
		properties.DefaultValue.Should().BeNull(
			because: "clearing a default should remove the stored value from the structured result");
	}

	[AllureStep("Assert structured system-value column properties")]
	private static void AssertStructuredSystemValueColumnProperties(
		EntitySchemaColumnPropertiesInfo properties,
		string schemaName,
		string columnName,
		string title) {
		properties.SchemaName.Should().Be(schemaName,
			because: "the structured result should identify the schema that received the system-value default");
		properties.ColumnName.Should().Be(columnName,
			because: "the structured result should identify the DateTime column that received the structured default");
		properties.Source.Should().Be("own",
			because: "columns added through modify-entity-schema-column should be reported as own columns");
		properties.Type.Should().Be("DateTime",
			because: "the structured result should preserve the requested DateTime column type");
		properties.Title.Should().Be(title,
			because: "the structured result should preserve the added DateTime column title");
		properties.DefaultValueSource.Should().Be("SystemValue",
			because: "legacy summary fields should still surface the resolved system-value source");
		properties.DefaultValue.Should().Be(CurrentDateTimeSystemValueUId,
			because: "legacy summary fields should expose the canonical resolved system value guid");
		properties.DefaultValueConfig.Should().NotBeNull(
			because: "structured column readback should expose default-value-config metadata for system-value defaults");
		properties.DefaultValueConfig!.Source.Should().Be("SystemValue",
			because: "the structured default value config should preserve the resolved system-value source");
		properties.DefaultValueConfig.ValueSource.Should().Be(CurrentDateTimeSystemValueUId,
			because: "the structured default value config should preserve the canonical system value guid");
		properties.DefaultValueConfig.ResolvedValueSource.Should().Be(CurrentDateTimeSystemValueUId,
			because: "structured default value readback should include the additive resolved-value-source field");
		properties.DefaultValueConfig.Value.Should().BeNull(
			because: "system-value defaults should not project a constant payload");
	}

	[AllureStep("Assert structured masked text column properties")]
	private static void AssertMaskedTextColumnProperties(
		EntitySchemaColumnPropertiesInfo properties,
		string schemaName,
		string columnName,
		string title) {
		properties.SchemaName.Should().Be(schemaName,
			because: "the structured result should identify the schema that contains the masked text column");
		properties.ColumnName.Should().Be(columnName,
			because: "the structured result should identify the masked column created through create-entity-schema");
		properties.Type.Should().Be("Text",
			because: "the structured result should preserve the requested Text type");
		properties.Title.Should().Be(title,
			because: "the structured result should preserve the masked column title");
		properties.Masked.Should().BeTrue(
			because: "create-entity-schema should forward masked=true through the MCP contract and persist it remotely");
	}

	[AllureStep("Assert structured settings column properties")]
	private static void AssertStructuredSettingsColumnProperties(
		EntitySchemaColumnPropertiesInfo properties,
		string schemaName,
		string columnName,
		string title,
		string expectedSettingCode) {
		properties.SchemaName.Should().Be(schemaName,
			because: "the structured result should identify the schema that received the settings default");
		properties.ColumnName.Should().Be(columnName,
			because: "the structured result should identify the Text column that received the settings default");
		properties.Source.Should().Be("own",
			because: "columns added through modify-entity-schema-column should be reported as own columns");
		properties.Type.Should().Be("Text",
			because: "the structured result should preserve the requested Text column type");
		properties.Title.Should().Be(title,
			because: "the structured result should preserve the added Text column title");
		properties.DefaultValueSource.Should().Be("Settings",
			because: "legacy summary fields should surface the resolved settings source");
		properties.DefaultValue.Should().Be(expectedSettingCode,
			because: "legacy summary fields should expose canonical setting code values");
		properties.DefaultValueConfig.Should().NotBeNull(
			because: "structured column readback should expose default-value-config metadata for settings defaults");
		properties.DefaultValueConfig!.Source.Should().Be("Settings",
			because: "the structured default value config should preserve the resolved settings source");
		properties.DefaultValueConfig.ValueSource.Should().Be(expectedSettingCode,
			because: "the structured default value config should preserve canonical setting code values");
		properties.DefaultValueConfig.ResolvedValueSource.Should().Be(expectedSettingCode,
			because: "structured default value readback should include additive resolved-value-source metadata");
	}

	[AllureStep("Assert structured sequence column properties")]
	private static void AssertStructuredSequenceColumnProperties(
		EntitySchemaColumnPropertiesInfo properties,
		string schemaName,
		string columnName,
		string title,
		string expectedPrefix,
		int expectedNumberOfChars) {
		properties.SchemaName.Should().Be(schemaName,
			because: "the structured result should identify the schema that received the Sequence default");
		properties.ColumnName.Should().Be(columnName,
			because: "the structured result should identify the Text column that received the Sequence default");
		properties.Source.Should().Be("own",
			because: "columns added through modify-entity-schema-column should be reported as own columns");
		properties.Type.Should().Be("Text",
			because: "the structured result should preserve the requested Text column type");
		properties.Title.Should().Be(title,
			because: "the structured result should preserve the added Text column title");
		properties.DefaultValueConfig.Should().NotBeNull(
			because: "structured column readback should expose default-value-config metadata for Sequence defaults");
		properties.DefaultValueConfig!.Source.Should().Be("Sequence",
			because: "the structured default value config should preserve the Sequence source");
		properties.DefaultValueConfig.SequencePrefix.Should().Be(expectedPrefix,
			because: "the static prefix parsed from the mask must be persisted and read back, not silently dropped (ENG-93375)");
		properties.DefaultValueConfig.SequenceNumberOfChars.Should().Be(expectedNumberOfChars,
			because: "the requested sequence width must round-trip alongside the extracted prefix");
	}

	[AllureStep("Assert schema properties include Binary, Image, and File columns")]
	private static void AssertSchemaPropertiesIncludeBinaryLikeColumns(
		EntitySchemaPropertiesInfo properties,
		string binaryColumnName,
		string imageColumnName,
		string fileColumnName) {
		properties.Columns.Should().NotBeNullOrEmpty(
			because: "schema readback after a batch update should expose nested columns for direct verification");
		properties.Columns!.Should().Contain(column => column.Name == binaryColumnName && column.Type == "Binary",
			because: "batch-added Binary columns should be reported with a normalized friendly type name");
		properties.Columns!.Should().Contain(column => column.Name == imageColumnName && column.Type == "Image",
			because: "batch-added Image columns should be reported with a normalized friendly type name");
		properties.Columns!.Should().Contain(column => column.Name == fileColumnName && column.Type == "File",
			because: "batch-added File columns should be reported with a normalized friendly type name");
	}

	[AllureStep("Assert structured binary-like column properties")]
	private static void AssertBinaryLikeColumnProperties(
		EntitySchemaColumnPropertiesInfo properties,
		string columnName,
		string expectedTypeName) {
		properties.ColumnName.Should().Be(columnName,
			because: "the structured column readback should identify the requested binary-like column");
		properties.Source.Should().Be("own",
			because: "columns added through batch update should be reported as own columns");
		properties.Type.Should().Be(expectedTypeName,
			because: "structured column readback should normalize binary-like type names into stable friendly values");
	}

	[AllureStep("Assert structured ImageLookup column properties")]
	private static void AssertImageLookupColumnProperties(
		EntitySchemaColumnPropertiesInfo properties,
		string columnName) {
		properties.ColumnName.Should().Be(columnName,
			because: "the structured column readback should identify the requested ImageLookup column");
		properties.Source.Should().Be("own",
			because: "columns added through batch update should be reported as own columns");
		properties.Type.Should().Be("ImageLookup",
			because: "structured column readback should normalize the 'Image link' type into the friendly ImageLookup name");
		properties.ReferenceSchemaName.Should().Be("SysImage",
			because: "an ImageLookup column must reference the platform SysImage schema so crt.ImageInput can bind to it");
	}

	[AllureStep("Assert schema properties after remove")]
	private static void AssertSchemaPropertiesAfterRemove(
		EntitySchemaPropertiesInfo propertiesBeforeAdd,
		EntitySchemaPropertiesInfo propertiesAfterRemove,
		EntitySchemaArrangeContext arrangeContext) {
		propertiesAfterRemove.Name.Should().Be(arrangeContext.SchemaName,
			because: "the schema should remain readable after removing the added column");
		propertiesAfterRemove.OwnColumnCount.Should().Be(propertiesBeforeAdd.OwnColumnCount,
			because: "removing the added column should restore the original own column count");
		propertiesAfterRemove.Columns.Should().NotContain(column => column.Name == arrangeContext.AddedColumnName,
			because: "removed columns should disappear from the schema readback columns list");
	}

	[AllureStep("Assert top-level MCP failure is readable")]
	private static void AssertTopLevelFailure(CallToolResult callResult, string environmentName, string because) {
		callResult.IsError.Should().NotBeFalse(because: because);
		string content = JsonSerializer.Serialize(callResult.Content);
		string structuredContent = JsonSerializer.Serialize(callResult.StructuredContent);
		$"{content}{Environment.NewLine}{structuredContent}".Should().MatchRegex(
			$"(?is)({Regex.Escape(environmentName)}|environment.*not.*found|not found|error occurred invoking)",
			because: "the failure should either identify the missing environment explicitly or at least report a readable MCP invocation failure");
	}

	private static async Task CreateEmptyWorkspaceAsync(
		McpE2ESettings settings,
		string rootDirectory,
		string workspaceName,
		CancellationToken cancellationToken) {
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(
			settings,
			["create-workspace", workspaceName, "--empty", "--directory", rootDirectory],
			workingDirectory: rootDirectory,
			cancellationToken: cancellationToken);
	}

	private static async Task AddPackageAsync(
		McpE2ESettings settings,
		string workspacePath,
		string packageName,
		CancellationToken cancellationToken) {
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(
			settings,
			["add-package", packageName],
			workingDirectory: workspacePath,
			cancellationToken: cancellationToken);
	}

	private static async Task PushWorkspaceAsync(
		McpE2ESettings settings,
		string workspacePath,
		string environmentName,
		string packageName,
		CancellationToken cancellationToken) {
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(
			settings,
			["push-workspace", "-e", environmentName],
			workingDirectory: workspacePath,
			cancellationToken: cancellationToken);
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(
			settings,
			["pkg-hotfix", packageName, "true", "-e", environmentName],
			workingDirectory: workspacePath,
			cancellationToken: cancellationToken);
	}

	private static async Task EnsureSysSettingAsync(
		McpE2ESettings settings,
		string environmentName,
		string code,
		string value,
		string valueTypeName,
		CancellationToken cancellationToken) {
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(
			settings,
			["set-syssetting", code, value, valueTypeName, "-e", environmentName],
			cancellationToken: cancellationToken);
	}

	private static Dictionary<string, string> BuildLocalizations(string enUs, string? ukUa = null) {
		Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase) {
			["en-US"] = enUs
		};
		if (!string.IsNullOrWhiteSpace(ukUa)) {
			result["uk-UA"] = ukUa;
		}
		return result;
	}

	private static Dictionary<string, object?> BuildSystemValueDefaultValueConfig(string valueSource) {
		return new Dictionary<string, object?> {
			["source"] = "SystemValue",
			["value-source"] = valueSource
		};
	}

	private static Dictionary<string, object?> BuildSettingsDefaultValueConfig(string valueSource) {
		return new Dictionary<string, object?> {
			["source"] = "Settings",
			["value-source"] = valueSource
		};
	}

	private static Dictionary<string, object?> BuildConstDefaultValueConfig(string value) {
		return new Dictionary<string, object?> {
			["source"] = "Const",
			["value"] = value
		};
	}

	private static Dictionary<string, object?> BuildSequenceDefaultValueConfig(string mask, int numberOfChars) {
		return new Dictionary<string, object?> {
			["source"] = "Sequence",
			["value"] = mask,
			["sequence-number-of-chars"] = numberOfChars
		};
	}

	private sealed record EntitySchemaArrangeContext(
		string RootDirectory,
		string EnvironmentName,
		string PackageName,
		string SchemaName,
		string InitialColumnName,
		string LookupColumnName,
		string AddedColumnName,
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource) : IAsyncDisposable {
		public ValueTask DisposeAsync() {
			// RootDirectory is the shared fixture workspace (see EnsureSharedSandboxPackageAsync); it is
			// deleted once in [OneTimeTearDown], so per-test disposal must NOT remove it.
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed record InvalidEnvironmentArrangeContext(
		string EnvironmentName,
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource) : IAsyncDisposable {
		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed record SandboxFindEntitySchemaArrangeContext(
		string EnvironmentName,
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource) : IAsyncDisposable {
		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}
}
