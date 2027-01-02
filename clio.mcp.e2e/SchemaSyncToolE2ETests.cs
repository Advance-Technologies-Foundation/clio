using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the sync-schemas composite MCP tool.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("sync-schemas")]
[NonParallelizable]
public sealed class SchemaSyncToolE2ETests : McpContractFixtureBase {

	private const string ToolName = SchemaSyncTool.ToolName;
	private const string AddPackageDependencyToolName = AddPackageDependencyTool.AddPackageDependencyToolName;
	private const string ReadSchemaToolName = GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName;
	private const string ReadColumnToolName = GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName;
	private const string CurrentDateTimeSystemValueUId = "d7c295d3-3146-4ee1-ac49-3a7bd0edc45d";

	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) =>
		TestConfiguration.RaiseResponseDeadlineForSchemaSync(settings);

	[Test]
	// LocalOnly classifies the whole fixture; keep this probe explicit, manual, and CI-guarded.
	[Category("McpE2E.Manual")]
	[Explicit("Publishes on an exclusively owned disposable Creatio instance.")]
	[Description("Creates a DB-view entity through sync, replays it without mutation, and rejects a conflicting storage kind.")]
	[AllureTag(ToolName)]
	public async Task SchemaSync_ShouldPersistDbView_WhenCreatedAndReplayed() {
		// Arrange
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions("Requires an exclusive disposable instance.");
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		CancellationToken token = context.CancellationTokenSource.Token;
		Dictionary<string, object?> operation = new() {
			["type"] = "create-entity", ["schema-name"] = context.EntitySchemaName,
			["title-localizations"] = BuildLocalizations("View"), ["is-db-view"] = true
		};
		Dictionary<string, object?> args = new() { ["args"] = new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
			["operations"] = new[] { operation }
		} };
		// Act
		JsonElement created = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, args, token));
		EntitySchemaPropertiesInfo schema = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, context.EntitySchemaName!, token);
		JsonElement replayed = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, WithRunAgain(args), token));
		operation["is-db-view"] = false;
		JsonElement collision = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, args, token));
		// Assert
		AllureApi.Step("Verify native DB-view creation", () => {
			created.GetProperty("success").GetBoolean().Should().BeTrue(because: FormatPayload(created));
			GetMessageTypes(created.GetProperty("results")[0]).Should().Contain(LogDecoratorType.Info,
				because: "successful creation reports publication evidence");
			schema.DbView.Should().BeTrue(because: "sync must forward the DB-view flag into the native designer");
		});
		AllureApi.Step("Verify replay and conflict", () => {
			replayed.GetProperty("results")[0].GetProperty("outcome").GetString().Should().Be("already-satisfied",
				because: "a repeated DB-view request must not recreate the entity");
			collision.GetProperty("success").GetBoolean().Should().BeFalse(because: "sync cannot implicitly change the storage kind");
			collision.GetProperty("results")[0].GetProperty("outcome").GetString().Should().Be("collision",
				because: "an explicit mismatch must be actionable rather than silently ignored");
		});
	}

	[Test]
	[Description("APD-21115: a create-entity of an existing entity with no columns and another title is refused as a collision that changed nothing, the stored title stays, and the same title replays as already-satisfied.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas refuses to rename an existing entity through create-entity")]
	public async Task SchemaSync_ShouldRefuseTitleChange_WhenCreatingAnExistingEntity() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		CancellationToken token = context.CancellationTokenSource.Token;
		Dictionary<string, object?> operation = new() {
			["type"] = "create-entity", ["schema-name"] = context.EntitySchemaName,
			["title-localizations"] = BuildLocalizations("Used Car Trade Bids"), ["columns"] = Array.Empty<object>()
		};
		Dictionary<string, object?> args = new() { ["args"] = new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
			["operations"] = new[] { operation }
		} };
		JsonElement created = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, args, token));
		// Act
		JsonElement replayed = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, WithRunAgain(args), token));
		operation["title-localizations"] = BuildLocalizations("Trade request");
		JsonElement renamed = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, WithRunAgain(args), token));
		EntitySchemaPropertiesInfo schema = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, context.EntitySchemaName!, token);
		// Assert
		AllureApi.Step("Verify the replay and the refused rename", () => {
			created.GetProperty("success").GetBoolean().Should().BeTrue(because: FormatPayload(created));
			replayed.GetProperty("results")[0].GetProperty("outcome").GetString().Should().Be("already-satisfied",
				because: "the same title is a replay, not a rename");
			renamed.GetProperty("success").GetBoolean().Should().BeFalse(because: "a create must not drop a new title silently");
			renamed.GetProperty("results")[0].GetProperty("outcome").GetString().Should().Be("collision",
				because: FormatPayload(renamed));
			schema.Title.Should().Be("Used Car Trade Bids", because: "the refused operation changed nothing");
		});
	}

	[Test]
	[Category("McpE2E.Manual")]
	[Explicit("Publishes on an exclusively owned disposable Creatio instance.")]
	[Description("The first column a package adds to a Base object creates a replacing schema with the permission switches the object has on the site, and turning column permissions on afterwards leaves its operation and record switches as they were.")]
	[AllureTag(ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName)]
	[AllureTag(SetColumnRightsTool.ToolName)]
	[AllureName("modify-entity-schema-column keeps the object's permission switches in a new replacing schema")]
	public async Task ModifyEntitySchemaColumn_ShouldKeepPermissionSwitches_WhenItCreatesAReplacingSchema() {
		// Arrange
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions("Requires an exclusive disposable instance.");
		// The fixture shares one package, so this object must be one that no other test here replaces.
		const string schemaName = "City";
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		CancellationToken token = context.CancellationTokenSource.Token;
		await AddBaseDependencyAsync(context, token);
		EntitySchemaPropertiesInfo baseLayer = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, "Base", schemaName, token);
		EntitySchemaPropertiesInfo runtimeBefore = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, packageName: null, schemaName, token);

		// Act
		CallToolResult added = await context.Session.CallToolAsync(
			ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
				["schema-name"] = schemaName, ["action"] = "add", ["type"] = "Text",
				["column-name"] = "UsrNote" + Guid.NewGuid().ToString("N")[..8],
				["title-localizations"] = BuildLocalizations("Note")
			} }, token);

		// Assert
		AllureApi.Step("Verify the column was added", () => McpCommandExecutionParser.Extract(added).ExitCode.Should()
			.Be(0, because: "a package may add a column to an object of a package it depends on"));
		EntitySchemaPropertiesInfo replacement = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, schemaName, token);
		AssertPermissionSwitchesKept(replacement, runtimeBefore, baseLayer);
		runtimeBefore.AdministratedByColumns.Should().BeFalse(
			because: "the next step turns column permissions on, and off again at the end");

		// Act
		await SetColumnPermissionsAsync(context, schemaName, "enable-column-permissions", token);
		try {
			// Assert
			EntitySchemaPropertiesInfo runtimeAfter = await GetSchemaPropertiesAsync(context.Session,
				context.EnvironmentName!, packageName: null, schemaName, token);
			AllureApi.Step("Verify the running switches", () => PermissionSwitches(runtimeAfter).Should()
				.Be((runtimeBefore.AdministratedByOperations, true, runtimeBefore.AdministratedByRecords),
					because: "turning column permissions on changes no other switch"));
		} finally {
			await SetColumnPermissionsAsync(context, schemaName, "disable-column-permissions", token);
		}
	}

	private static async Task SetColumnPermissionsAsync(ArrangeContext context, string schemaName, string switchArgument,
		CancellationToken token) {
		CallToolResult result = await context.Session.CallToolAsync(SetColumnRightsTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["entity-schema-name"] = schemaName,
				[switchArgument] = true
			} }, token);
		ObjectRightsToolResponse response = EntitySchemaStructuredResultParser.Extract<ObjectRightsToolResponse>(result);
		AllureApi.Step($"Verify {switchArgument}", () => response.Success.Should()
			.BeTrue(because: $"the object exists and the account may change its permissions: {response.Error}"));
	}

	private static async Task AddBaseDependencyAsync(ArrangeContext context, CancellationToken token) {
		CallToolResult dependency = await context.Session.CallToolAsync(AddPackageDependencyToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
				["dependencies"] = new[] { new { name = "Base" } }
			} }, token);
		AllureApi.Step("Verify Base dependency", () => McpCommandExecutionParser.Extract(dependency).ExitCode.Should()
			.Be(0, because: "the new package must be able to replace a Base schema"));
	}

	// When the Base layer and the running object agree, the check passes whatever clio saved, so the run says which it was.
	private static void AssertPermissionSwitchesKept(EntitySchemaPropertiesInfo replacement,
		EntitySchemaPropertiesInfo runtimeBefore, EntitySchemaPropertiesInfo baseLayer) {
		TestContext.Out.WriteLine($"Operation, column, record switches of {runtimeBefore.Name}: Base layer "
			+ $"{PermissionSwitches(baseLayer)}, running object {PermissionSwitches(runtimeBefore)}.");
		AllureApi.Step("Verify replacement permission switches", () => PermissionSwitches(replacement).Should()
			.Be(PermissionSwitches(runtimeBefore),
				because: "a new replacing layer must not turn the object's permissions on or off"));
	}

	private static (bool Operations, bool Columns, bool Records) PermissionSwitches(EntitySchemaPropertiesInfo schema) =>
		(schema.AdministratedByOperations, schema.AdministratedByColumns, schema.AdministratedByRecords);

	[TestCase("Contact", false, false)]
	[TestCase("Account", true, true)]
	[Description("Creates and replays a replacing entity schema with inferred or explicit parent, preserving the base package.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas replacing schema creation and replay")]
	public async Task SchemaSync_ShouldPersistReplacement_WhenBaseExistsInAnotherPackage(string schemaName, bool explicitParent, bool directCreate) {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		CancellationToken token = context.CancellationTokenSource.Token;
		await AddBaseDependencyAsync(context, token);
		EntitySchemaPropertiesInfo before = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, "Base", schemaName, token);
		EntitySchemaPropertiesInfo runtimeBefore = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, packageName: null, schemaName, token);
		string columnName = "UsrReplacement" + Guid.NewGuid().ToString("N")[..8];
		Dictionary<string, object?> operation = new() {
			["type"] = "create-entity", ["schema-name"] = schemaName, ["extend-parent"] = true,
			["title-localizations"] = BuildLocalizations(schemaName),
			["columns"] = new[] { new Dictionary<string, object?> {
				["name"] = columnName, ["type"] = "Lookup", ["reference-schema-name"] = "Account",
				["title-localizations"] = BuildLocalizations("Replacement lookup")
			} }
		};
		if (explicitParent) {
			operation["parent-schema-name"] = schemaName;
		}
		Dictionary<string, object?> args = new() { ["args"] = new Dictionary<string, object?> {
			["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
			["operations"] = new[] { operation }
		} };
		// Act
		if (directCreate) {
			CallToolResult direct = await context.Session.CallToolAsync(CreateEntitySchemaTool.CreateEntitySchemaToolName,
				new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
					["schema-name"] = schemaName, ["title-localizations"] = BuildLocalizations(schemaName),
					["parent-schema-name"] = schemaName, ["extend-parent"] = true, ["columns"] = operation["columns"]
				} }, token);
			CommandExecutionEnvelope directEnvelope = McpCommandExecutionParser.Extract(direct);
			AllureApi.Step("Verify direct replacement creation", () => directEnvelope.ExitCode.Should()
				.Be(0, because: "the direct create tool must support the same native replacing-schema path"));
			AllureApi.Step("Verify direct publication log", () => directEnvelope.Output.Should()
				.Contain(message => message.MessageType == LogDecoratorType.Info, because: "successful direct publication reports execution evidence"));
		}
		CallToolResult created = await context.Session.CallToolAsync(ToolName, args, token);
		JsonElement first = ExtractSchemaSyncResponse(created);
		// Assert
		AllureApi.Step("Verify replacement creation", () => first.GetProperty("success").GetBoolean().Should()
			.BeTrue(because: $"a same-name base schema is a replacement target: {FormatPayload(first)}"));
		AllureApi.Step("Verify first batch outcome", () => first.GetProperty("results")[0].GetProperty("outcome").GetString().Should()
			.Be(directCreate ? "already-satisfied" : "created", because: "the batch creates only when direct creation has not already satisfied the request"));
		if (!directCreate) {
			AllureApi.Step("Verify creation log", () => GetMessageTypes(first.GetProperty("results")[0]).Should()
				.Contain(LogDecoratorType.Info, because: "successful publication reports execution evidence"));
		}
		EntitySchemaPropertiesInfo replacement = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, schemaName, token);
		AllureApi.Step("Verify replacement metadata", () => replacement.ExtendParent.Should()
			.BeTrue(because: "the saved schema must extend its same-name parent"));
		AllureApi.Step("Verify replacement parent", () => replacement.ParentSchemaName.Should()
			.Be(schemaName, because: "the native same-name parent must persist"));
		AssertPermissionSwitchesKept(replacement, runtimeBefore, before);
		AllureApi.Step("Verify replacement column", () => replacement.Columns.Should()
			.ContainSingle(column => column.Name == columnName && column.Source == "own" && column.Type == "Lookup",
				because: "the requested lookup must persist on the replacing layer"));
		CallToolResult replayed = await context.Session.CallToolAsync(ToolName, WithRunAgain(args), token);
		JsonElement replay = ExtractSchemaSyncResponse(replayed);
		AllureApi.Step("Verify replay succeeded", () => replay.GetProperty("success").GetBoolean().Should()
			.BeTrue(because: $"replaying the same replacement must converge: {FormatPayload(replay)}"));
		AllureApi.Step("Verify replay did no work", () => replay.GetProperty("results")[0].GetProperty("outcome").GetString().Should()
			.Be("already-satisfied", because: "a replay must not recreate the replacing schema or column"));
		CallToolResult ordinaryResult = await context.Session.CallToolAsync(CreateEntitySchemaTool.CreateEntitySchemaToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
				["schema-name"] = context.EntitySchemaName, ["title-localizations"] = BuildLocalizations("Ordinary entity")
			} }, token);
		AllureApi.Step("Prepare ordinary target schema", () => McpCommandExecutionParser.Extract(ordinaryResult).ExitCode.Should()
			.Be(0, because: "the collision probe needs an editable ordinary schema, not a read-only package refusal"));
		Dictionary<string, object?> ordinaryReplacement = new(operation) {
			["schema-name"] = context.EntitySchemaName, ["parent-schema-name"] = context.EntitySchemaName
		};
		CallToolResult collisionResult = await context.Session.CallToolAsync(ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
				["operations"] = new[] { ordinaryReplacement }
			} }, token);
		JsonElement collision = ExtractSchemaSyncResponse(collisionResult);
		AllureApi.Step("Verify original schema is not a replacement", () => collision.GetProperty("success").GetBoolean().Should()
			.BeFalse(because: "an ordinary schema must not receive replacement columns"));
		AllureApi.Step("Verify original schema collision", () => collision.GetProperty("results")[0].GetProperty("outcome").GetString().Should()
			.Be("collision", because: "an ordinary schema already in the target package cannot be reconciled as a replacement"));
		EntitySchemaPropertiesInfo ordinaryAfter = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, context.EntitySchemaName!, token);
		AllureApi.Step("Verify ordinary schema unchanged", () => ordinaryAfter.Columns.Should()
			.NotContain(column => column.Name == columnName, because: "a replacement collision must not apply any column changes"));
		EntitySchemaPropertiesInfo after = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, "Base", schemaName, token);
		AllureApi.Step("Verify base columns unchanged", () => after.Columns.Select(column => column.Name).Should()
			.BeEquivalentTo(before.Columns.Select(column => column.Name), because: "replacement writes must leave the base package untouched"));
		CallToolResult duplicate = await context.Session.CallToolAsync(CreateEntitySchemaTool.CreateEntitySchemaToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
				["schema-name"] = schemaName, ["title-localizations"] = BuildLocalizations(schemaName), ["extend-parent"] = true
			} }, token);
		CommandExecutionEnvelope duplicateEnvelope = McpCommandExecutionParser.Extract(duplicate);
		AllureApi.Step("Verify direct duplicate refused", () => duplicateEnvelope.ExitCode.Should()
			.Be(1, because: "the create-only tool must not overwrite a replacement already in the target package"));
		AllureApi.Step("Verify duplicate diagnostic", () => duplicateEnvelope.Output.Should()
			.Contain(message => message.MessageType == LogDecoratorType.Error, because: "duplicate refusal must explain the failure"));
	}

	[Test]
	[Explicit("Publishes schemas; requires an exclusively owned local Creatio sandbox.")]
	// LocalOnly is a whole-fixture classification; this shared fixture also contains automatic tests.
	// Keep this method explicit/manual and CI-guarded instead (pinned by McpFixturePolicyTests).
	[Category("McpE2E.Manual")]
	[Description("Date and Time columns persist and read back as types of their own on real Creatio, and a DateTime column is never turned into one of them.")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas keeps Date, Time and DateTime columns apart")]
	[AllureDescription("Reads the published MCP contract, creates and adds Date, Time and DateTime columns through sync-schemas, then names Date for the DateTime column in an add and in a modify, and verifies the persisted types through Creatio schema readback.")]
	public async Task SchemaSync_ShouldKeepTemporalTypesApart_WhenDateAndTimeAreWritten() {
		// Arrange
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions("Temporal type schema publication requires an exclusive local sandbox.");
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		CancellationToken token = context.CancellationTokenSource.Token;
		CallToolResult contractResult = await context.Session.CallToolAsync(ToolContractGetTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["tool-names"] = new[] { ToolName }
			} }, token);
		ToolContractGetResponse contract = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);
		string description = contract.Tools!.Single().InputSchema.Properties.Single(field => field.Name == "operations").Description;
		AllureApi.Step("Verify the published temporal types", () => description.Should().Contain("Date holds only a date and Time only a time",
			because: "the rule must reach agents over the real MCP transport before they write columns"));
		AllureApi.Step("Verify explicit date picker guidance", () => description.Should().Contain("pickerType: \"date\"",
			because: "the contract must explain how to preserve date-only UI intent"));

		// Act
		CallToolResult write = await context.Session.CallToolAsync(ToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["package-name"] = context.PackageName,
				["operations"] = new object[] {
					new Dictionary<string, object?> {
						["type"] = "create-entity", ["schema-name"] = context.EntitySchemaName,
						["title-localizations"] = BuildLocalizations("Temporal type probe"),
						["columns"] = new object[] {
							new Dictionary<string, object?> { ["name"] = "UsrCreatedDate", ["type"] = "Date" },
							new Dictionary<string, object?> { ["name"] = "UsrCreatedTime", ["type"] = "Time" },
							new Dictionary<string, object?> { ["name"] = "UsrMoment", ["type"] = "DateTime" }
						}
					},
					new Dictionary<string, object?> {
						["type"] = "update-entity", ["schema-name"] = context.EntitySchemaName,
						["update-operations"] = new object[] {
							new Dictionary<string, object?> { ["action"] = "add", ["column-name"] = "UsrAddedDate", ["type"] = "Date" },
							new Dictionary<string, object?> { ["action"] = "add", ["column-name"] = "UsrAddedTime", ["type"] = "Time" }
						}
					}
				}
			}
		}, token);

		// Assert
		AllureApi.Step("Verify the MCP call succeeded", () => write.IsError.Should().NotBeTrue(because: "both types are accepted on the schema write path"));
		JsonElement response = ExtractSchemaSyncResponse(write);
		AllureApi.Step("Verify both schema operations succeeded", () => response.GetProperty("success").GetBoolean().Should().BeTrue(because: $"both schema operations must succeed: {FormatPayload(response)}"));
		foreach (JsonElement operation in response.GetProperty("results").EnumerateArray()) {
			AllureApi.Step("Verify operation execution evidence", () => GetMessageTypes(operation).Should().Contain(LogDecoratorType.Info, because: "successful writes report execution evidence"));
		}
		JsonElement added = await SendColumnAsync("add");
		AllureApi.Step("Verify the add collides", () => added.GetProperty("outcome").GetString().Should().Be("collision",
			because: $"a DateTime column is not the Date column that was asked for: {added}"));
		JsonElement modified = await SendColumnAsync("modify");
		AllureApi.Step("Verify the modify is refused", () => {
			modified.GetProperty("success").GetBoolean().Should().BeFalse(because: "the change would cut stored values");
			modified.GetRawText().Should().Contain("clio does not change DateTime to Date or Time",
				because: "the caller has to learn why nothing changed");
		});
		EntitySchemaPropertiesInfo readback = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, context.EntitySchemaName!, token);
		foreach ((string name, string type) in new[] { ("UsrCreatedDate", "Date"), ("UsrCreatedTime", "Time"),
			("UsrAddedDate", "Date"), ("UsrAddedTime", "Time"), ("UsrMoment", "DateTime") }) {
			AllureApi.Step($"Verify {name} reads back as {type}", () => readback.Columns.Should().ContainSingle(
				column => column.Name == name && column.Source == "own" && column.Type == type,
				because: $"{name} must keep the type it was created with"));
		}

		async Task<JsonElement> SendColumnAsync(string action) {
			CallToolResult result = await context.Session.CallToolAsync(ToolName, new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["package-name"] = context.PackageName,
					["operations"] = new object[] {
						new Dictionary<string, object?> {
							["type"] = "update-entity", ["schema-name"] = context.EntitySchemaName,
							["update-operations"] = new object[] {
								new Dictionary<string, object?> { ["action"] = action, ["column-name"] = "UsrMoment", ["type"] = "Date" }
							}
						}
					}
				}
			}, token);
			return ExtractSchemaSyncResponse(result).GetProperty("results")[0];
		}
	}

	[TestCase("create-entity")]
	[TestCase("create-lookup")]
	[Description("A create that names an existing column with another type changes nothing and reports both types; the same create sent again stays satisfied, its File and Date columns included.")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas create keeps the type of an existing column")]
	[AllureDescription("Creates a schema with a column of every writable type that needs no reference in a sandbox package, sends the same create again, then sends a create that names two columns with another type beside a new column, and reads the schema back through the MCP server.")]
	public async Task SchemaSync_ShouldKeepColumnType_WhenCreateNamesAnotherType(string operationType) {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		CancellationToken token = context.CancellationTokenSource.Token;
		string schemaName = operationType == "create-lookup" ? context.LookupSchemaName! : context.EntitySchemaName!;
		Dictionary<string, object?> Request(params (string Name, string Type)[] columns) => new() {
			["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName, ["package-name"] = context.PackageName,
				["operations"] = new object[] {
					new Dictionary<string, object?> {
						["type"] = operationType, ["schema-name"] = schemaName,
						["title-localizations"] = BuildLocalizations("Column type probe"),
						["columns"] = columns.Select(column => new Dictionary<string, object?> {
							["name"] = column.Name, ["type"] = column.Type,
							["title-localizations"] = BuildLocalizations(column.Name)
						}).ToArray()
					}
				}
			}
		};
		// Every writable type that needs no reference: one that read back as another would fail the repeated create.
		string[] otherTypes = ["Text", "Text50", "Text250", "Text500", "TextUnlimited", "RichText", "PhoneNumber", "WebLink",
			"Email", "SecureText", "Boolean", "DateTime", "Time", "Guid", "Color", "Binary", "Image", "Decimal0", "Decimal1", "Decimal2",
			"Decimal3", "Decimal4", "Decimal8", "Currency0", "Currency1", "Currency2", "Currency3"];
		Dictionary<string, object?> original = Request([("UsrAmount", "Integer"), ("UsrDocument", "File"), ("UsrDay", "Date"),
			.. otherTypes.Select(type => ($"Usr{type}Probe", type))]);

		// Act
		JsonElement created = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, original, token));
		AllureApi.Step("Verify the schema was created", () => created.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"the arranged columns are supported: {FormatPayload(created)}"));
		JsonElement repeated = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName, WithRunAgain(original), token));
		JsonElement retyped = ExtractSchemaSyncResponse(await context.Session.CallToolAsync(ToolName,
			Request(("UsrAmount", "Text"), ("UsrDocument", "Binary"), ("UsrAdded", "Text")), token));
		EntitySchemaPropertiesInfo readback = await GetSchemaPropertiesAsync(context.Session,
			context.EnvironmentName!, context.PackageName!, schemaName, token);

		// Assert
		AllureApi.Step("Verify the same create again is satisfied", () =>
			repeated.GetProperty("results")[0].GetProperty("outcome").GetString().Should().Be("already-satisfied",
				because: $"a create must not collide with its own columns: {FormatPayload(repeated)}"));
		AllureApi.Step("Verify the other type is refused", () => {
			JsonElement result = retyped.GetProperty("results")[0];
			result.TryGetProperty("outcome", out JsonElement outcome).Should().BeTrue(
				because: $"a refused create names its outcome, and only a failed operation has none: {FormatPayload(retyped)}");
			outcome.GetString().Should().Be("collision",
				because: $"a create never changes the type of an existing column: {FormatPayload(retyped)}");
			result.GetProperty("error").GetString().Should().Contain("'UsrAmount' exists as 'Integer' but was requested as 'Text'",
				because: "the caller needs both types to decide");
			result.GetProperty("error").GetString().Should().Contain("'UsrDocument' exists as 'File' but was requested as 'Binary'",
				because: "the stored type has to be told from the one the merged read shows");
		});
		AllureApi.Step("Verify the schema is unchanged", () => {
			readback.Columns.Should().ContainSingle(column => column.Name == "UsrAmount" && column.Type == "Integer",
				because: "the refused create must leave the type as it was");
			readback.Columns.Should().ContainSingle(column => column.Name == "UsrDocument" && column.Type == "File",
				because: "the refused create must leave the type as it was");
			readback.Columns.Should().NotContain(column => column.Name == "UsrAdded",
				because: "a refused create adds nothing either");
		});
	}

	// ENG-92459: one shared workspace+package+push for the whole fixture instead of one push-workspace
	// round-trip per environment-bound test. Lazily initialized by the first requireEnvironment arrange so
	// its Assert.Ignore on a missing destructive opt-in / unreachable environment / cliogate only skips the
	// environment-bound tests; the non-environment tests need no package and stay green. The fixture is
	// [NonParallelizable], so the lazy init runs without a race; each environment-bound test still creates
	// its own unique schemas (entity + lookup) inside the shared package, preserving per-test isolation.
	private string? _sharedRootDirectory;
	private string? _sharedWorkspacePath;
	private string? _sharedEnvironmentName;
	private string? _sharedPackageName;

	[OneTimeTearDown]
	public void CleanupSharedSandboxPackage() {
		if (_sharedRootDirectory is not null && Directory.Exists(_sharedRootDirectory)) {
			Directory.Delete(_sharedRootDirectory, recursive: true);
		}
	}

	[Test]
	[Description("Exposes sync-schemas via the get-tool-contract compact index so callers can discover and invoke it on the lazy surface.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas tool is discoverable on the lazy surface")]
	[AllureDescription("Verifies that sync-schemas is discoverable via the get-tool-contract compact index of the MCP server.")]
	public async Task SchemaSyncTool_Should_Be_Listed_By_MCP_Server() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: "sync-schemas must be discoverable on the lazy surface (get-tool-contract compact index) so MCP clients can find the composite tool even though it is not resident in tools/list");
	}

	[Test]
	[Description("Returns a binding-layer error when sync-schemas is called without the required args wrapper on the lazy surface.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas returns invocation error when args wrapper is missing")]
	[AllureDescription("Starts the real MCP server, invokes sync-schemas without the args wrapper, and verifies that binding fails before sync-schemas can produce a structured SchemaSyncResponse payload. On the lazy surface the call is dispatched via clio-run, so the SDK binding failure of the target's args record is wrapped in the executor's \"Error: tool 'sync-schemas' failed:\" text.")]
	public async Task SchemaSyncTool_Should_Return_Invocation_Error_When_Args_Wrapper_Is_Missing() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?>(),
			context.CancellationTokenSource.Token);

		// Assert
		// sync-schemas is hidden from tools/list, so the session routes this call through clio-run with the
		// `args` payload omitted. The SDK still fails binding the target's args record INSIDE the dispatch;
		// the executor wraps that failure ("Error: tool 'sync-schemas' failed: ..."). A native resident call
		// would have surfaced "An error occurred invoking 'sync-schemas'." — both shapes are the same
		// binding-layer contract (IsError=true, no structured payload), so either diagnostic is accepted.
		AssertInvocationFailure(
			callResult,
			because: "missing args should fail during MCP binding before sync-schemas can produce a structured tool response");
	}

	[Test]
	[Description("Returns a binding-layer error when sync-schemas args has the wrong type on the lazy surface.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas returns invocation error when args has invalid type")]
	[AllureDescription("Starts the real MCP server, invokes sync-schemas with args set to a string instead of an object, and verifies that the binding layer rejects the payload before sync-schemas can produce a structured SchemaSyncResponse payload. On the lazy surface the call is dispatched via clio-run, whose args-shape validation rejects the non-object payload.")]
	public async Task SchemaSyncTool_Should_Return_Invocation_Error_When_Args_Has_Invalid_Type() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = "invalid"
			},
			context.CancellationTokenSource.Token);

		// Assert
		// sync-schemas is hidden from tools/list, so a present-but-wrong-type `args` no longer reaches the
		// SDK's per-tool argument deserializer ("Failed to deserialize argument 'args' for MCP tool
		// 'sync-schemas'"). The session routes the call through clio-run, which validates the args shape
		// itself and rejects the non-object payload ("'args' for tool 'sync-schemas' must be a JSON object
		// ..."). Either shape is the same binding-layer contract: the failure happens before the target tool
		// executes, IsError=true, and no structured SchemaSyncResponse payload is produced.
		AssertInvocationFailure(
			callResult,
			because: "wrong-type args should fail at the binding layer before sync-schemas can produce a structured tool response");
	}

	[Test]
	[Description("Executes sync-schemas on a real sandbox environment and keeps each result message list aligned with its own operation.")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("sync-schemas keeps operation messages aligned on real environment")]
	[AllureDescription("Creates a temporary package in a reachable sandbox environment, runs sync-schemas with create-entity, create-lookup with seed rows, and update-entity, then verifies both the remote side effects and that each result message list contains only its own operation evidence.")]
	public async Task SchemaSyncTool_Should_Keep_Messages_On_The_Correct_Operation() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);

		// Act
		SharedCompositeBatch batch = await GetOrRunCompositeBatchAsync(context);
		CallToolResult callResult = batch.CallResult;
		callResult.IsError.Should().NotBeTrue(
			because: "sync-schemas should return a structured success payload for a valid sandbox package");
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement[] results = response.GetProperty("results").EnumerateArray().ToArray();
		string responsePayload = FormatPayload(response);
		response.TryGetProperty("in-progress", out _).Should().BeFalse(
			because: $"the fixture's response deadline covers the publishes and the OData check. Payload: {responsePayload}");
		response.TryGetProperty("odata-model", out _).Should().BeTrue(
			because: $"the batch created schemas and columns, so the reply reports the OData model check (APD-20112). Payload: {responsePayload}");
		response.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"the composite batch should succeed on the reachable sandbox environment. Payload: {responsePayload}");
		results.Should().HaveCount(4,
			because: $"create-entity, create-lookup, seed-data, and update-entity should each produce one result. Payload: {responsePayload}");
		JsonElement createLookupResult = FindResult(results, "create-lookup", batch.LookupSchemaName);
		JsonElement seedResult = FindResult(results, "seed-data", batch.LookupSchemaName);
		JsonElement updateResult = FindResult(results, "update-entity", batch.EntitySchemaName);
		string[] createLookupMessages = GetMessageValues(createLookupResult);
		string[] seedMessages = GetMessageValues(seedResult);
		string[] updateMessages = GetMessageValues(updateResult);
		EntitySchemaPropertiesInfo lookupProperties = await GetSchemaPropertiesAsync(
			context.Session,
			batch.EnvironmentName,
			batch.PackageName,
			batch.LookupSchemaName,
			context.CancellationTokenSource.Token);
		LookupRegistrationSnapshot registrationSnapshot = LookupRegistrationProbe.Read(
			batch.EnvironmentName,
			batch.PackageName,
			batch.LookupSchemaName);
		EntitySchemaColumnPropertiesInfo columnProperties = await GetColumnPropertiesAsync(
			context.Session,
			batch.EnvironmentName,
			batch.PackageName,
			batch.EntitySchemaName,
			context.LookupColumnName,
			context.CancellationTokenSource.Token);

		// Assert
		results.Select(result => result.GetProperty("type").GetString()).Should().OnlyContain(type =>
				!string.IsNullOrWhiteSpace(type),
			because: "sync-schemas should expose the canonical type field on every result");
		createLookupMessages.Should().Contain(message => message.Contains(batch.LookupSchemaName, StringComparison.Ordinal),
			because: "create-lookup should keep its schema creation message on its own result");
		createLookupMessages.Should().NotContain(message => message.Contains("Created row:", StringComparison.Ordinal),
			because: "seed-data messages must not leak into the create-lookup result");
		createLookupMessages.Should().NotContain(message => message.Contains(context.LookupColumnName, StringComparison.Ordinal),
			because: "update-entity messages must not leak into the create-lookup result");
		seedMessages.Should().Contain(message => message.Contains("Created row:", StringComparison.Ordinal),
			because: "seed-data should keep the inserted row messages on its own result");
		seedMessages.Should().Contain(message => message.Contains("Name=New", StringComparison.Ordinal),
			because: "the seed-data result should surface the seeded lookup row names");
		seedMessages.Should().NotContain(message => message.Contains("Entity schema", StringComparison.Ordinal),
			because: "schema creation messages must not leak into the seed-data result");
		seedMessages.Should().NotContain(message => message.Contains(context.LookupColumnName, StringComparison.Ordinal),
			because: "update-entity messages must not leak into the seed-data result");
		updateMessages.Should().Contain(message => message.Contains(batch.EntitySchemaName, StringComparison.Ordinal),
			because: "update-entity should keep its column mutation message on its own result");
		updateMessages.Should().Contain(message => message.Contains(context.LookupColumnName, StringComparison.Ordinal),
			because: "update-entity should report the added lookup column");
		updateMessages.Should().NotContain(message => message.Contains("Created row:", StringComparison.Ordinal),
			because: "seed-data messages must not leak into the update-entity result");
		updateMessages.Should().NotContain(message => message.Contains("Entity schema", StringComparison.Ordinal),
			because: "schema creation messages must not leak into the update-entity result");
		lookupProperties.ParentSchemaName.Should().Be("BaseLookup",
			because: "sync-schemas should create the lookup with BaseLookup inheritance");
		registrationSnapshot.LookupRowCount.Should().Be(1,
			because: "sync-schemas should register the created lookup exactly once in the Lookup entity");
		registrationSnapshot.LookupRowTitle.Should().Be("Schema Sync Lookup",
			because: "sync-schemas should reuse the create-lookup title for the Lookup registration caption");
		registrationSnapshot.BindingCount.Should().Be(1,
			because: "sync-schemas should create exactly one canonical package schema data binding for the lookup");
		registrationSnapshot.BindingEntitySchemaName.Should().Be("Lookup",
			because: "the lookup registration binding should target the Lookup entity");
		registrationSnapshot.BoundRecordIds.Should().Equal([registrationSnapshot.LookupRowId!],
			because: "the canonical lookup binding should point only to the created registration row");
		columnProperties.SchemaName.Should().Be(context.EntitySchemaName,
			because: "the added lookup column should be readable from the updated entity schema");
		columnProperties.ColumnName.Should().Be(context.LookupColumnName,
			because: "the updated entity should expose the lookup column that sync-schemas added");
		columnProperties.ReferenceSchemaName.Should().Be(context.LookupSchemaName,
			because: "the added column should reference the lookup created in the same sync-schemas batch");
	}

	[Test]
	[Description("Runs sync-schemas on a real sandbox environment with an IProgress sink and verifies it streams per-operation stage markers (e.g. '1/2: create-entity ...'), so MCP clients see semantic progress instead of one silent await (ENG-93087).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas streams per-operation stage markers")]
	[AllureDescription("Runs sync-schemas with two operations through the real clio MCP server with an IProgress sink and asserts the client observed a per-operation stage marker naming the operation index and type — proving the tool-level progress path is wired end to end (ENG-93087). Batch success is asserted before the markers and the raw tool result is dumped, so an operation that failed on the environment is reported as that failure instead of as a missing marker.")]
	public async Task SchemaSyncTool_Should_Stream_Per_Operation_Progress_Markers() {
		// Arrange & Act — the composite batch this fixture already runs for its message-alignment test.
		// The markers and the message alignment are two properties of ONE batch, so it is run once with a
		// progress sink attached instead of twice. Its first two operations are still create-entity and
		// create-lookup, in that order, which is what this test's marker expectations name.
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		SharedCompositeBatch batch = await GetOrRunCompositeBatchAsync(context);
		CallToolResult callResult = batch.CallResult;
		IReadOnlyList<string> progressMessages = batch.ProgressMessages;

		// Diagnostic: surface the exact progress stream the client received (markers + heartbeats).
		foreach (string progressMessage in progressMessages) {
			TestContext.Out.WriteLine($"[progress] {progressMessage}");
		}

		// Diagnostic: dump the raw tool result BEFORE any parsing/assertion. A batch operation that fails on
		// the environment aborts the remaining operations (sync-schemas is stop-on-first-failure), so a missing
		// stage marker is far more often a failed earlier operation than a broken progress path — and without
		// the payload in the log that per-operation error is invisible in CI. Dumped from the raw result rather
		// than through ExtractSchemaSyncResponse because that helper throws on an unparsable result, which is
		// exactly the case this diagnostic exists for.
		TestContext.Out.WriteLine($"[payload] {FormatRawToolResult(callResult)}");

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "sync-schemas should return a structured payload on the reachable sandbox environment");
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		string responsePayload = FormatPayload(response);
		// Asserted BEFORE the marker expectations on purpose: the batch runs stop-on-first-failure, so a failed
		// operation swallows every later marker. Checking batch success first makes the failure message name the
		// operation that actually broke instead of reporting a missing marker as if the progress path were at fault.
		response.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"every operation in the batch must succeed before the per-operation markers can be judged — a failed operation aborts the batch and suppresses the markers of the operations after it. Payload: {responsePayload}");
		progressMessages.Should().Contain(
			message => message.Contains("1/", StringComparison.Ordinal) && message.Contains("create-entity", StringComparison.Ordinal),
			because: $"sync-schemas must stream a per-operation stage marker naming the operation index and type so the client can show which operation is running. Payload: {responsePayload}");
		progressMessages.Should().Contain(
			message => message.Contains("2/", StringComparison.Ordinal) && message.Contains("create-lookup", StringComparison.Ordinal),
			because: $"sync-schemas must also stream a marker for the second operation naming its index and type. Payload: {responsePayload}");
		List<string> orderedMessages = progressMessages.ToList();
		int firstOperationMarkerIndex = orderedMessages.FindIndex(message => message.Contains("1/", StringComparison.Ordinal));
		int secondOperationMarkerIndex = orderedMessages.FindIndex(message => message.Contains("2/", StringComparison.Ordinal));
		firstOperationMarkerIndex.Should().BeLessThan(secondOperationMarkerIndex,
			because: "the first operation's stage marker must reach the client before the second operation's, matching batch execution order");
	}

	[Test]
	[Description("Creates a virtual entity through sync-schemas and verifies readback plus absence of a PostgreSQL table.")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas creates a virtual entity without a physical table")]
	[AllureDescription("Runs a real sync-schemas create-entity operation with is-virtual=true, verifies the schema readback, and checks the disposable PostgreSQL catalog for table absence.")]
	public async Task SchemaSync_CreateEntity_Should_Create_Virtual_Schema_Without_Physical_Table() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.RequirePostgreSqlSandbox(settings);
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		SandboxEnvironmentContext sandbox = SandboxEnvironmentResolver.Resolve(settings);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["package-name"] = context.PackageName,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = context.EntitySchemaName,
							["title-localizations"] = BuildLocalizations("Virtual schema sync entity"),
							["is-virtual"] = true
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		EntitySchemaPropertiesInfo schemaProperties = await GetSchemaPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.CancellationTokenSource.Token);
		bool physicalTableExists = PostgresTableProbe.Exists(
			sandbox.DatabaseConnectionString,
			context.EntitySchemaName!);

		// Assert
		response.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"sync-schemas should create the virtual schema successfully. Payload: {FormatPayload(response)}");
		schemaProperties.Virtual.Should().BeTrue(
			because: "get-entity-schema-properties must read back the virtual flag created through sync-schemas");
		physicalTableExists.Should().BeFalse(
			because: "sync-schemas must not cause Creatio to materialize a PostgreSQL table for a virtual entity");
	}

	[Test]
	[Description("Rejects seed rows for virtual entity creation before environment resolution.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects seed rows for virtual entities before mutation")]
	[AllureDescription("Starts the real MCP server without a reachable environment and verifies that is-virtual plus seed-rows returns a structured validation failure before any schema is created.")]
	public async Task SchemaSyncTool_Should_Reject_SeedRows_For_Virtual_Entity_Before_Environment_Resolution() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = "UsrVirtualItem",
							["title-localizations"] = BuildLocalizations("Virtual item"),
							["is-virtual"] = true,
							["seed-rows"] = new object?[] {
								new Dictionary<string, object?> {
									["values"] = new Dictionary<string, object?> { ["Name"] = "Unavailable" }
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "invalid field combinations should use the normal structured MCP result envelope");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "virtual entities cannot accept table-backed seed data");
		result.GetProperty("error").GetString().Should().Contain("cannot include seed-rows",
			because: "the caller must receive actionable guidance before any remote mutation");
		result.GetProperty("error").GetString().Should().NotContain(invalidEnvironmentName,
			because: "local validation must happen before environment resolution");
		// The shape rejection hit the ONLY operation, so nothing is resubmittable as sent. The plan is still
		// emitted with an EMPTY operations array rather than suppressed: `failed-operation` is what a
		// recovering caller reads, and an absent `resume-plan` on an abort contradicts the served contract
		// (PR #1354 review).
		JsonElement virtualResumePlan = response.GetProperty("resume-plan");
		virtualResumePlan.GetProperty("operations").GetArrayLength().Should().Be(0,
			because: "the rejected operation is not resubmittable verbatim and nothing followed it");
		virtualResumePlan.GetProperty("failed-operation").GetProperty("operation-index").GetInt32().Should().Be(0,
			because: "the plan must still name which operation failed even when it lists no resubmittable operations");
		virtualResumePlan.GetProperty("instruction").GetString().Should().Contain("FIELD SHAPE",
			because: "the caller must be told to correct the field shape before resubmitting the operation itself");
	}

	[Test]
	[Description("Rejects inherited BaseLookup columns in create-lookup operations before environment resolution.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects inherited BaseLookup columns before environment resolution")]
	[AllureDescription("Starts the real MCP server without requiring a reachable environment, invokes sync-schemas with a create-lookup operation that tries to redefine Name, and verifies the tool returns a structured validation failure.")]
	public async Task SchemaSyncTool_Should_Reject_Inherited_BaseLookup_Columns_Before_Environment_Resolution() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";
		IReadOnlyCollection<string> reachableToolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		reachableToolNames.Should().Contain(ToolName,
			because: "sync-schemas must be discoverable via the get-tool-contract compact index before the validation scenario can be invoked");

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status"),
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = "Name",
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Name")
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement[] results = response.GetProperty("results").EnumerateArray().ToArray();
		JsonElement createLookupResult = results.Single();
		string error = createLookupResult.GetProperty("error").GetString()!;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "sync-schemas should return a structured failure payload for inherited-column validation");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "the batch should fail when create-lookup tries to redefine inherited BaseLookup columns");
		results.Should().HaveCount(1,
			because: "validation should stop the batch on the rejected create-lookup operation");
		createLookupResult.GetProperty("type").GetString().Should().Be("create-lookup",
			because: "the failed result should identify the rejected operation through the canonical type field");
		error.Should().Contain("BaseLookup",
			because: "the failure should explain the inherited-column guardrail");
		error.Should().Contain("Name",
			because: "the failure should identify the rejected inherited column");
		error.Should().NotContain(invalidEnvironmentName,
			because: "validation should happen before environment resolution");
	}

	[Test]
	[Description("Emits a machine-readable resume plan when a batch aborts mid-way (ENG-93374).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas emits a resume plan on a mid-batch abort")]
	[AllureDescription("Starts the real MCP server without a reachable environment and submits a two-operation batch whose first operation fails local SEED-ROW validation (a content problem, not a field-shape one, so the op stays resubmittable verbatim). Verifies the structured response separates completed/failed/not-run operations and carries a resume-plan whose operations echo the failed op plus the not-run op in re-submittable shape.")]
	public async Task SchemaSyncTool_Should_Emit_ResumePlan_On_MidBatch_Abort() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						// Op 0 fails local seed-row validation (a standalone seed-data with no rows) before
						// any environment resolution, so the batch aborts at index 0 and op 1 never runs.
						// A CONTENT failure like this stays resubmittable verbatim, unlike a field-shape
						// rejection — see SchemaSyncTool_Should_Omit_ShapeRejected_Operation_From_ResumePlan
						// for the counterpart contract (issue #1303).
						new Dictionary<string, object?> {
							["type"] = "seed-data",
							["schema-name"] = "UsrGenre"
						},
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = "UsrBooks",
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = "UsrPages",
									["type"] = "Integer"
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement[] results = response.GetProperty("results").EnumerateArray().ToArray();

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a mid-batch abort should use the normal structured MCP result envelope");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "the batch did not complete every operation");
		results.Should().HaveCount(1,
			because: "only the failed operation ran; the second operation never executed");
		results[0].GetProperty("status").GetString().Should().Be("failed",
			because: "the aborting operation must be marked failed in the machine-readable status");
		results[0].GetProperty("operation-index").GetInt32().Should().Be(0,
			because: "the failed operation is the first one in the request");
		JsonElement resumePlan = response.GetProperty("resume-plan");
		resumePlan.GetProperty("failed-operation").GetProperty("operation-index").GetInt32().Should().Be(0,
			because: "the resume plan must name the failed operation by its request index");
		resumePlan.GetProperty("not-run-operation-indexes").EnumerateArray().Select(e => e.GetInt32())
			.Should().Equal([1],
			because: "the second operation never ran and must be listed as not-run");
		JsonElement[] resumeOperations = resumePlan.GetProperty("operations").EnumerateArray().ToArray();
		resumeOperations.Should().HaveCount(2,
			because: "the resume plan must carry the failed op followed by every not-run op");
		resumeOperations[0].GetProperty("type").GetString().Should().Be("seed-data",
			because: "the failed seed-data op only needs its rows corrected, so it must be echoed back as resubmittable");
		resumeOperations[1].GetProperty("type").GetString().Should().Be("update-entity",
			because: "the not-run update-entity must be resubmittable as-is");
	}

	// ---------------------------------------------------------------------------------------------------
	// issue #1303: field-shape rejection. Before the fix, System.Text.Json silently dropped every JSON field
	// that did not bind, so a create-lookup carrying its rows under 'seed-data' reported outcome "created"
	// and seeded nothing. Each test below runs with a deliberately unregistered environment name and asserts
	// that name never appears in the diagnostic, proving the rejection happens BEFORE environment resolution.
	// ---------------------------------------------------------------------------------------------------

	[Test]
	[Description("Rejects a top-level camelCase argument instead of running the whole batch against a null target (issue #1303).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects an unbindable top-level argument with a rename hint")]
	[AllureDescription("Starts the real MCP server, sends sync-schemas with camelCase environmentName/packageName, and verifies the batch is refused up front with a rename hint naming the canonical kebab-case fields, applying nothing.")]
	public async Task SchemaSyncTool_Should_Reject_Unbindable_TopLevel_Argument_With_Rename_Hint() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environmentName"] = invalidEnvironmentName,
					["packageName"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status")
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString()!;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an unbindable argument is a caller-actionable structured failure, not an MCP protocol error");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "a batch whose target fields did not bind must never report success");
		result.GetProperty("type").GetString().Should().Be("sync-schemas",
			because: "a top-level argument rejection is attributed to the call itself, not to any single operation");
		error.Should().Contain("'environmentName' -> 'environment-name'",
			because: "the caller must be told the exact rename instead of having the field silently dropped");
		error.Should().Contain("'packageName' -> 'package-name'",
			because: "every unbound top-level field must be reported, not just the first one");
		error.Should().Contain("Nothing was applied",
			because: "the caller must know the batch had no server-side effect before retrying");
		error.Should().NotContain(invalidEnvironmentName,
			because: "the field-shape check must run before environment resolution");
	}

	[Test]
	[Description("Rejects seed rows sent under the 'seed-data' field name and explains that seed-data is an operation type (issue #1303 A1).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects rows sent under 'seed-data' with the operation-TYPE note")]
	[AllureDescription("Starts the real MCP server and submits a create-lookup whose rows are keyed 'seed-data' instead of 'seed-rows'. Verifies the operation is refused with the rename hint plus the note that seed-data is an operation TYPE, instead of reporting a successful create that seeded nothing.")]
	public async Task SchemaSyncTool_Should_Reject_SeedData_Field_With_OperationType_Note() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status"),
							["seed-data"] = new object?[] {
								new Dictionary<string, object?> {
									["values"] = new Dictionary<string, object?> { ["Name"] = "Open" }
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString()!;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a mis-keyed operation field is a caller-actionable structured failure, not an MCP protocol error");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "the pre-fix defect was exactly this: outcome 'created' while the rows were silently dropped");
		error.Should().Contain("'seed-data' -> 'seed-rows'",
			because: "the caller must be told which field name carries rows");
		error.Should().Contain("operation TYPE",
			because: "'seed-data' is a legitimate value of 'type', so an unqualified rename hint would read as 'the seed-data operation is gone'");
		error.Should().Contain("Nothing was applied for this operation",
			because: "the caller must know the lookup was not created before retrying");
		error.Should().NotContain(invalidEnvironmentName,
			because: "the field-shape check must run before environment resolution");
	}

	[Test]
	[Description("Rejects an operation that names the schema with 'name' instead of 'schema-name' (issue #1303).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects the 'name' alias with a rename hint")]
	[AllureDescription("Starts the real MCP server and submits a create-lookup keyed 'name' instead of 'schema-name'. Verifies the operation is refused with the rename hint rather than binding an empty schema name.")]
	public async Task SchemaSyncTool_Should_Reject_Name_Alias_With_Rename_Hint() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status")
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString()!;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a mis-keyed operation field is a caller-actionable structured failure, not an MCP protocol error");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "an operation whose schema name did not bind must never be reported as applied");
		error.Should().Contain("'name' -> 'schema-name'",
			because: "the caller must be told the canonical field name for the schema");
		error.Should().NotContain(invalidEnvironmentName,
			because: "the field-shape check must run before environment resolution");
	}

	[Test]
	[Description("Rejects a genuinely unknown operation field and lists the valid field names (issue #1303).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects an unknown operation field with a valid-field hint")]
	[AllureDescription("Starts the real MCP server and submits a create-lookup carrying a field with no canonical counterpart. Verifies the operation is refused, the unknown field is quoted back, and the valid operation field names are listed.")]
	public async Task SchemaSyncTool_Should_Reject_Unknown_Operation_Field_With_ValidField_Hint() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status"),
							["totally-made-up-field"] = "whatever"
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString()!;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an unknown operation field is a caller-actionable structured failure, not an MCP protocol error");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "an operation carrying a field the tool cannot bind must never be reported as applied");
		error.Should().Contain("Unknown args: 'totally-made-up-field'",
			because: "the caller must see exactly which field could not be bound");
		error.Should().Contain("Valid operation fields:",
			because: "the caller must be able to correct the call without re-reading the whole contract");
		error.Should().Contain("seed-rows",
			because: "the valid-field hint must enumerate the real operation field names");
		error.Should().NotContain(invalidEnvironmentName,
			because: "the field-shape check must run before environment resolution");
	}

	[Test]
	[Description("Rejects an update-entity operation whose update-operations entry carries a misspelled column field, naming the entry, the field and the nearest known field before any environment is contacted (ENG-102218 TC-05).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects an unknown field inside update-operations")]
	[AllureDescription("Starts the real MCP server and submits an update-entity whose single update-operations entry sends 'requird' instead of 'required'. Verifies the operation is refused with the entry index, the unknown field and the suggestion 'required', and that the refusal does not depend on the environment.")]
	public async Task SchemaSyncTool_Should_Reject_Unknown_Field_In_UpdateOperations_With_Suggestion() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = "UsrTodo",
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = "UsrDue",
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Due"),
									["requird"] = true
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString()!;

		// Assert
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "an update operation carrying a field the tool cannot bind must never be reported as applied");
		error.Should().Contain("update-operations[0] has unknown field 'requird'. Did you mean 'required'?",
			because: "the caller must see which entry and which field could not be bound, and the nearest known field");
		error.Should().NotContain(invalidEnvironmentName,
			because: "the field-shape check must run before environment resolution");
	}

	[Test]
	[Description("Rejects an operation with a blank schema-name in MCP terms, never leaking the find-entity-schema CLI switches (issue #1303 C2).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects a blank schema-name without leaking CLI switch names")]
	[AllureDescription("Starts the real MCP server and submits an update-entity with an empty schema-name. Verifies the failure names the kebab-case MCP field and does not surface the --search-pattern/--uid CLI message from find-entity-schema.")]
	public async Task SchemaSyncTool_Should_Reject_Blank_SchemaName_Without_Leaking_Cli_Switches() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = "   ",
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = "UsrPages",
									["type"] = "Integer"
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString()!;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a missing required field is a caller-actionable structured failure, not an MCP protocol error");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "an operation with no schema name cannot be applied");
		error.Should().Contain("'schema-name' is required",
			because: "the failure must name the exact kebab-case MCP field the caller has to fill in");
		error.Should().NotContain("--search-pattern",
			because: "an MCP caller never used a CLI switch, so find-entity-schema's message must not leak through");
		error.Should().NotContain("--uid",
			because: "an MCP caller never used a CLI switch, so find-entity-schema's message must not leak through");
		error.Should().NotContain(invalidEnvironmentName,
			because: "the required-field check must run before environment resolution");
	}

	[Test]
	[Description("Omits a shape-rejected operation from resume-plan.operations so the caller is not told to replay the payload just rejected (issue #1303).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas omits a shape-rejected operation from the resume plan")]
	[AllureDescription("Submits a two-operation batch whose first operation carries an unbindable field. Verifies resume-plan.operations carries ONLY the not-run second operation, that failed-operation still reports index 0, and that the instruction tells the caller to fix the field names first.")]
	public async Task SchemaSyncTool_Should_Omit_ShapeRejected_Operation_From_ResumePlan() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						// Op 0 is rejected for its FIELD SHAPE before any server call, so it must NOT be
						// echoed back as resubmittable — the caller has to rename 'seed-data' first.
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status"),
							["seed-data"] = new object?[] {
								new Dictionary<string, object?> {
									["values"] = new Dictionary<string, object?> { ["Name"] = "Open" }
								}
							}
						},
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = "UsrBooks",
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = "UsrPages",
									["type"] = "Integer"
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement resumePlan = response.GetProperty("resume-plan");
		JsonElement[] resumeOperations = resumePlan.GetProperty("operations").EnumerateArray().ToArray();

		// Assert
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "the batch aborted on the shape-rejected first operation");
		resumePlan.GetProperty("failed-operation").GetProperty("operation-index").GetInt32().Should().Be(0,
			because: "the resume plan must still name the failed operation by its request index even when it is not resubmittable verbatim");
		resumePlan.GetProperty("not-run-operation-indexes").EnumerateArray().Select(e => e.GetInt32())
			.Should().Equal([1],
			because: "the second operation never ran and must be listed as not-run");
		resumeOperations.Should().HaveCount(1,
			because: "only the not-run operation is resubmittable as-is; replaying the rejected payload verbatim would fail again");
		resumeOperations[0].GetProperty("type").GetString().Should().Be("update-entity",
			because: "the single resume operation must be the not-run update-entity, not the shape-rejected create-lookup");
		resumePlan.GetProperty("instruction").GetString().Should().Contain("FIELD SHAPE",
			because: "the instruction must explain why the failed operation is absent from the resubmit list");
	}

	[Test]
	[Description("Keeps binding the legacy 'operation' key so the field-shape rejection does not break callers that spell the operation type the old way (issue #1303 regression guard).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas still accepts the legacy 'operation' key")]
	[AllureDescription("Submits an operation that names its type with the legacy 'operation' key instead of 'type'. Verifies the new unknown-field rejection does NOT fire: the operation is consumed and fails later for an environment reason, not for its field shape.")]
	public async Task SchemaSyncTool_Should_Still_Bind_Legacy_Operation_Key() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["operation"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status")
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();
		string error = result.GetProperty("error").GetString() ?? string.Empty;

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the legacy spelling must still travel through the normal structured MCP result envelope");
		result.GetProperty("type").GetString().Should().Be("create-lookup",
			because: "the tool must have READ the legacy 'operation' key to report the type back — this is the positive binding proof, not merely the absence of a rejection");
		error.Should().NotContain("Unknown args: 'operation'",
			because: "'operation' is consumed by the tool itself as the legacy spelling of 'type' and must never be reported as unbindable");
		error.Should().NotContain("Valid operation fields:",
			because: "the field-shape rejection must not fire for an operation the tool can still read");
	}

	[Test]
	[Description("Rejects a standalone seed-data operation with no seed rows before environment resolution (ENG-93374).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects an empty standalone seed-data operation")]
	[AllureDescription("Starts the real MCP server without a reachable environment and verifies that a standalone seed-data operation without seed-rows returns a structured validation failure naming the missing field.")]
	public async Task SchemaSyncTool_Should_Reject_Empty_SeedData_Operation_Before_Environment_Resolution() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string invalidEnvironmentName = $"missing-sync-schemas-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "seed-data",
							["schema-name"] = "UsrGenre"
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement result = response.GetProperty("results").EnumerateArray().Single();

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an invalid seed-data operation should use the normal structured MCP result envelope");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "a seed-data operation without rows is invalid");
		result.GetProperty("error").GetString().Should().Contain("seed-rows",
			because: "the caller must be told the seed-rows array is required");
		result.GetProperty("error").GetString().Should().NotContain(invalidEnvironmentName,
			because: "local validation must happen before environment resolution");
	}

	[Test]
	[Description("Applies structured default-value-config through sync-schemas update-entity and verifies the resulting DateTime column readback.")]
	[AllureTag(ToolName)]
	[AllureTag(ReadColumnToolName)]
	[AllureName("sync-schemas applies structured system-value defaults on update-entity")]
	[AllureDescription("Creates a sandbox entity through sync-schemas on a real environment, adds a DateTime column with default-value-config source SystemValue, and verifies the remote side effect plus structured readback metadata.")]
	public async Task SchemaSyncTool_Should_Apply_Structured_DefaultValueConfig_On_UpdateEntity() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		const string startDateColumnName = "UsrStartDate";

		// Act
		CallToolResult callResult = await CallSchemaSyncWithStructuredDefaultValueAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			startDateColumnName,
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement[] results = response.GetProperty("results").EnumerateArray().ToArray();
		JsonElement createEntityResult = FindResult(results, "create-entity", context.EntitySchemaName!);
		JsonElement updateResult = FindResult(results, "update-entity", context.EntitySchemaName!);
		string[] createEntityMessages = GetMessageValues(createEntityResult);
		string[] updateMessages = GetMessageValues(updateResult);
		EntitySchemaColumnPropertiesInfo columnProperties = await GetColumnPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			startDateColumnName,
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "sync-schemas should return a structured success payload when update-entity applies a valid system-value default");
		response.GetProperty("success").GetBoolean().Should().BeTrue(
			because: "the sync-schemas batch should succeed when adding a DateTime column with a structured system-value default");
		results.Should().HaveCount(2,
			because: "the focused batch should produce one result for create-entity and one for update-entity");
		createEntityMessages.Should().Contain(message => message.Contains(context.EntitySchemaName!, StringComparison.Ordinal),
			because: "the create-entity result should keep its own schema creation evidence");
		updateMessages.Should().Contain(message => message.Contains(startDateColumnName, StringComparison.Ordinal),
			because: "the update-entity result should report the DateTime column mutated by the structured default flow");
		columnProperties.ColumnName.Should().Be(startDateColumnName,
			because: "the structured column readback should identify the DateTime column created by sync-schemas");
		columnProperties.Type.Should().Be("DateTime",
			because: "the structured column readback should preserve the DateTime type created by sync-schemas");
		columnProperties.DefaultValueSource.Should().Be("SystemValue",
			because: "legacy summary fields should expose the resolved system-value source for sync-schemas updates");
		columnProperties.DefaultValue.Should().Be(CurrentDateTimeSystemValueUId,
			because: "legacy summary fields should expose the canonical resolved system value guid for sync-schemas updates");
		columnProperties.DefaultValueConfig.Should().NotBeNull(
			because: "structured column readback should expose default-value-config metadata for sync-schemas updates");
		columnProperties.DefaultValueConfig!.Source.Should().Be("SystemValue",
			because: "the structured default value config should preserve the resolved system-value source");
		columnProperties.DefaultValueConfig.ValueSource.Should().Be(CurrentDateTimeSystemValueUId,
			because: "the structured default value config should preserve the canonical system value guid");
		columnProperties.DefaultValueConfig.ResolvedValueSource.Should().Be(CurrentDateTimeSystemValueUId,
			because: "structured default value readback should include the resolved system value guid");
	}

	private async Task<ArrangeContext> ArrangeAsync(bool requireEnvironment) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (requireEnvironment && !settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run destructive sync-schemas MCP end-to-end tests.");
		}

		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(8));
		McpServerSession session = Session;
		const string lookupColumnName = "UsrStatus";

		if (!requireEnvironment) {
			// Non-environment tests only need a live MCP session; they never touch the workspace or a
			// package, so skip the shared sandbox provisioning entirely and use a throwaway root that is
			// owned (and deleted) by the per-test context.
			string throwawayRoot = Path.Combine(Path.GetTempPath(), $"clio-sync-schemas-e2e-{Guid.NewGuid():N}");
			return new ArrangeContext(
				throwawayRoot,
				WorkspacePath: throwawayRoot,
				EnvironmentName: null,
				PackageName: null,
				EntitySchemaName: null,
				LookupSchemaName: null,
				lookupColumnName,
				OwnsRootDirectory: true,
				session,
				cancellationTokenSource);
		}

		(string environmentName, string packageName) =
			await EnsureSharedSandboxPackageAsync(settings, cancellationTokenSource.Token);

		// Each environment-bound test gets its own entity and lookup schemas inside the shared package so
		// concurrent creates never collide; the schema names are unique guids while the column names are
		// constants that live in distinct schemas, so they do not clash either.
		string entitySchemaName = $"Usr{Guid.NewGuid():N}";
		string lookupSchemaName = $"Usr{Guid.NewGuid():N}";
		return new ArrangeContext(
			_sharedRootDirectory!,
			_sharedWorkspacePath!,
			environmentName,
			packageName,
			entitySchemaName,
			lookupSchemaName,
			lookupColumnName,
			OwnsRootDirectory: false,
			session,
			cancellationTokenSource);
	}

	/// <summary>
	/// Lazily provisions a single sandbox workspace + package (created, pushed and unlocked once) that every
	/// environment-bound sync-schemas test shares, replacing the former per-test push-workspace round trip.
	/// Subsequent calls return the cached package. Guarded by Assert.Ignore so only the environment-bound
	/// tests skip when the stand is unavailable; relies on the fixture being [NonParallelizable].
	/// </summary>
	private async Task<(string environmentName, string packageName)> EnsureSharedSandboxPackageAsync(
		McpE2ESettings settings,
		CancellationToken cancellationToken) {
		if (_sharedPackageName is not null) {
			return (_sharedEnvironmentName!, _sharedPackageName);
		}

		string environmentName = await ResolveReachableEnvironmentAsync(settings, cancellationToken);
		try {
			await ClioCliCommandRunner.EnsureCliogateInstalledAsync(settings, environmentName, cancellationToken);
		}
		catch (Exception ex) {
			Assert.Ignore(
				$"Skipping destructive sync-schemas MCP end-to-end test because cliogate could not be installed or verified for '{environmentName}'. {ex.Message}");
		}

		string rootDirectory = Path.Combine(Path.GetTempPath(), $"clio-sync-schemas-e2e-{Guid.NewGuid():N}");
		Directory.CreateDirectory(rootDirectory);
		string workspaceName = $"workspace-{Guid.NewGuid():N}";
		string workspacePath = Path.Combine(rootDirectory, workspaceName);
		string packageName = $"Pkg{Guid.NewGuid():N}".Substring(0, 18);

		await CreateEmptyWorkspaceAsync(settings, rootDirectory, workspaceName, cancellationToken);
		await AddPackageAsync(settings, workspacePath, packageName, cancellationToken);
		await PushWorkspaceAsync(settings, workspacePath, environmentName, packageName, cancellationToken);
		await ClioCliCommandRunner.WaitForEnvironmentRecoveryAsync(settings, environmentName, cancellationToken);

		_sharedRootDirectory = rootDirectory;
		_sharedWorkspacePath = workspacePath;
		_sharedEnvironmentName = environmentName;
		_sharedPackageName = packageName;
		return (environmentName, packageName);
	}

	private static async Task<string> ResolveReachableEnvironmentAsync(
		McpE2ESettings settings,
		CancellationToken cancellationToken) =>
		// Destructive fixture: configured-only. The AllowDestructiveMcpTests opt-in authorizes writes to
		// the disposable stand named in settings, never to a fallback environment that merely answers.
		await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(
			settings,
			$"sync-schemas MCP E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");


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

	/// <summary>
	/// Runs the fixture's composite sync-schemas batch (create-entity, create-lookup with seed rows,
	/// update-entity) once, with a progress sink attached, and hands the same result and progress stream to
	/// every test that asserts on it.
	/// </summary>
	/// <remarks>
	/// The per-operation progress markers and the per-operation message alignment are two properties of one
	/// and the same batch, but each was verified by its own run against the stand — about 100s together on a
	/// slow agent. Attaching the sink to the composite call costs nothing and lets the marker test read the
	/// stream the message test already produced. The marker test keeps its own expectations: the composite
	/// batch's first two operations are still create-entity and create-lookup, in that order.
	/// </remarks>
	private async Task<SharedCompositeBatch> GetOrRunCompositeBatchAsync(ArrangeContext context) {
		if (_sharedCompositeBatch is not null) {
			return _sharedCompositeBatch;
		}
		MessageCollectingProgress progress = new();
		CallToolResult callResult = await CallSchemaSyncAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.LookupSchemaName!,
			context.LookupColumnName,
			context.CancellationTokenSource.Token,
			progress);
		// Waited for, not snapshotted. Progress delivery and call completion are independent SDK
		// continuations, so a marker can land microseconds after the result — and the collector of this
		// batch is the message-alignment test, which does not read progress at all. Freezing the list the
		// instant the call returned would drop a late "2/4 create-lookup" permanently and fail the marker
		// test with no regression behind it. An elapsed wait is not an error here: the condition is
		// re-checked by the caller's own assertions, which report the real gap.
		try {
			await progress.WaitForMessagesAsync(
				messages => messages.Any(m => m.Contains("1/", StringComparison.Ordinal))
					&& messages.Any(m => m.Contains("2/", StringComparison.Ordinal)),
				TimeSpan.FromSeconds(10),
				context.CancellationTokenSource.Token);
		} catch (TimeoutException) {
			// WaitForMessagesAsync reports an elapsed wait as TimeoutException, not as a cancellation.
		}
		_sharedCompositeBatch = new SharedCompositeBatch(
			callResult,
			[.. progress.Messages],
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.LookupSchemaName!);
		return _sharedCompositeBatch;
	}

	private SharedCompositeBatch? _sharedCompositeBatch;

	/// <summary>One run of the fixture's composite sync-schemas batch, shared by the tests that assert on it.</summary>
	private sealed record SharedCompositeBatch(
		CallToolResult CallResult,
		IReadOnlyList<string> ProgressMessages,
		string EnvironmentName,
		string PackageName,
		string EntitySchemaName,
		string LookupSchemaName);

	// A repeated batch answers its stored result; with run-again the tool applies it again, which is what a
	// convergence check has to observe.
	private static Dictionary<string, object?> WithRunAgain(Dictionary<string, object?> callArguments) => new() {
		["args"] = new Dictionary<string, object?>((Dictionary<string, object?>)callArguments["args"]!) {
			["run-again"] = true
		}
	};

	private static async Task<CallToolResult> CallSchemaSyncAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string entitySchemaName,
		string lookupSchemaName,
		string lookupColumnName,
		CancellationToken cancellationToken,
		// Required and non-nullable: the 4-arg CallToolAsync overload below takes a non-nullable progress,
		// so an optional null default would let null flow into it from any future caller.
		IProgress<ProgressNotificationValue> progress) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(ToolName,
			because: "sync-schemas must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		return await session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = entitySchemaName,
							["title-localizations"] = BuildLocalizations("Schema Sync Entity"),
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = "UsrTitle",
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Title")
								}
							}
						},
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = lookupSchemaName,
							["title-localizations"] = BuildLocalizations("Schema Sync Lookup"),
							["seed-rows"] = new object?[] {
								new Dictionary<string, object?> {
									["values"] = new Dictionary<string, object?> {
										["Name"] = "New"
									}
								},
								new Dictionary<string, object?> {
									["values"] = new Dictionary<string, object?> {
										["Name"] = "Done"
									}
								}
							}
						},
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = entitySchemaName,
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = lookupColumnName,
									["type"] = "Lookup",
									["title-localizations"] = BuildLocalizations("Status"),
									["reference-schema-name"] = lookupSchemaName,
									["required"] = true
								}
							}
						}
					}
				}
			},
			progress,
			cancellationToken);
	}

	private static async Task<CallToolResult> CallSchemaSyncWithStructuredDefaultValueAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string entitySchemaName,
		string columnName,
		CancellationToken cancellationToken) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(ToolName,
			because: "sync-schemas must be discoverable via the get-tool-contract compact index before the structured default-value scenario can be executed");

		return await session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = entitySchemaName,
							["title-localizations"] = BuildLocalizations("Schema Sync Entity"),
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = "UsrTitle",
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Title")
								}
							}
						},
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = entitySchemaName,
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = columnName,
									["type"] = "DateTime",
									["title-localizations"] = BuildLocalizations("Start date"),
									["default-value-config"] = BuildSystemValueDefaultValueConfig("CurrentDateTime")
								}
							}
						}
					}
				}
			},
			cancellationToken);
	}

	private static async Task<EntitySchemaPropertiesInfo> GetSchemaPropertiesAsync(
		McpServerSession session,
		string environmentName,
		string? packageName,
		string schemaName,
		CancellationToken cancellationToken) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(ReadSchemaToolName,
			because: "the get-entity-schema-properties MCP tool must be advertised before readback verification");

		CallToolResult callResult = await session.CallToolAsync(
			ReadSchemaToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["schema-name"] = schemaName
				}
			},
			cancellationToken);
		return EntitySchemaStructuredResultParser.Extract<EntitySchemaPropertiesInfo>(callResult);
	}

	private static async Task<EntitySchemaColumnPropertiesInfo> GetColumnPropertiesAsync(
		McpServerSession session,
		string environmentName,
		string packageName,
		string schemaName,
		string columnName,
		CancellationToken cancellationToken) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(ReadColumnToolName,
			because: "the get-entity-schema-column-properties MCP tool must be advertised before column readback verification");

		CallToolResult callResult = await session.CallToolAsync(
			ReadColumnToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["schema-name"] = schemaName,
					["column-name"] = columnName
				}
			},
			cancellationToken);
		return EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(callResult);
	}

	private static JsonElement ExtractSchemaSyncResponse(CallToolResult callResult) {
		if (TryExtractSchemaSyncResponse(callResult.StructuredContent, out JsonElement structuredPayload)) {
			return structuredPayload;
		}

		if (TryExtractSchemaSyncResponse(callResult.Content, out JsonElement contentPayload)) {
			return contentPayload;
		}

		throw new InvalidOperationException(
			"Could not parse SchemaSyncResponse MCP result: "
			+ McpResultDiagnostics.Describe(callResult));
	}

	private static bool TryExtractSchemaSyncResponse(object? value, out JsonElement payload) {
		if (value is null) {
			payload = default;
			return false;
		}

		JsonElement element = JsonSerializer.SerializeToElement(value);
		if (TryExtractPayloadElement(element, out payload)) {
			return true;
		}

		if (element.ValueKind == JsonValueKind.Array) {
			foreach (JsonElement item in element.EnumerateArray()) {
				if (TryGetTextPayload(item, out string? textPayload) &&
					!string.IsNullOrWhiteSpace(textPayload) &&
					TryParseJson(textPayload, out JsonElement parsedPayload) &&
					TryExtractPayloadElement(parsedPayload, out payload)) {
					return true;
				}
			}
		}

		if (element.ValueKind == JsonValueKind.String) {
			string? textPayload = element.GetString();
			if (!string.IsNullOrWhiteSpace(textPayload) &&
				TryParseJson(textPayload, out JsonElement parsedPayload) &&
				TryExtractPayloadElement(parsedPayload, out payload)) {
				return true;
			}
		}

		payload = default;
		return false;
	}

	private static bool TryExtractPayloadElement(JsonElement element, out JsonElement payload) {
		if (element.ValueKind == JsonValueKind.Object &&
			element.TryGetProperty("success", out JsonElement successElement) &&
			successElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
			element.TryGetProperty("results", out JsonElement resultsElement) &&
			resultsElement.ValueKind == JsonValueKind.Array) {
			payload = element;
			return true;
		}

		payload = default;
		return false;
	}

	private static bool TryGetTextPayload(JsonElement element, out string? textPayload) {
		textPayload = null;
		if (element.ValueKind != JsonValueKind.Object) {
			return false;
		}

		if (element.TryGetProperty("text", out JsonElement textElement) &&
			textElement.ValueKind == JsonValueKind.String) {
			textPayload = textElement.GetString();
			return true;
		}

		return false;
	}

	private static bool TryParseJson(string value, out JsonElement element) {
		try {
			element = JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<JsonElement>(value));
			return true;
		}
		catch (JsonException) {
			element = default;
			return false;
		}
	}

	private static JsonElement FindResult(IEnumerable<JsonElement> results, string operation, string schemaName) {
		return results.Single(result =>
			string.Equals(result.GetProperty("type").GetString(), operation, StringComparison.Ordinal) &&
			string.Equals(result.GetProperty("schema-name").GetString(), schemaName, StringComparison.Ordinal));
	}

	private static string FormatPayload(JsonElement payload) =>
		JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = false });

	/// <summary>
	/// Serializes the raw MCP tool result for a diagnostic log line — the error flag together with both payload
	/// channels, matching the <c>DescribeCallResult</c> shape used across the other e2e suites. Deliberately
	/// bypasses <see cref="ExtractSchemaSyncResponse"/>, which throws when the result is not a parsable
	/// <c>SchemaSyncResponse</c>: that is precisely the case this dump has to survive. Any serialization failure
	/// is returned as text so the diagnostic can never become the reported test failure and mask the real one.
	/// </summary>
	private static string FormatRawToolResult(CallToolResult callResult) {
		object rawResult = new { callResult.IsError, callResult.StructuredContent, callResult.Content };

		try {
			return JsonSerializer.Serialize(rawResult, new JsonSerializerOptions { WriteIndented = false });
		} catch (Exception ex) {
			return $"<unserializable tool result: {ex.Message}>";
		}
	}

	private static string[] GetMessageValues(JsonElement result) {
		if (!result.TryGetProperty("messages", out JsonElement messagesElement) ||
			messagesElement.ValueKind != JsonValueKind.Array) {
			return [];
		}

		return [
			.. messagesElement
				.EnumerateArray()
				.Select(message => message.TryGetProperty("value", out JsonElement valueElement)
					? valueElement.GetString() ?? string.Empty
					: string.Empty)
		];
	}

	private static LogDecoratorType[] GetMessageTypes(JsonElement result) {
		if (!result.TryGetProperty("messages", out JsonElement messagesElement) ||
			messagesElement.ValueKind != JsonValueKind.Array) {
			return [];
		}

		return [
			.. messagesElement
				.EnumerateArray()
				.Select(message => message.TryGetProperty("message-type", out JsonElement typeElement)
					? ParseMessageType(typeElement)
					: LogDecoratorType.None)
		];
	}

	private static LogDecoratorType ParseMessageType(JsonElement typeElement) {
		if (typeElement.ValueKind == JsonValueKind.Number && typeElement.TryGetInt32(out int typeValue) &&
			Enum.IsDefined(typeof(LogDecoratorType), typeValue)) {
			return (LogDecoratorType)typeValue;
		}

		return typeElement.ValueKind == JsonValueKind.String &&
			Enum.TryParse(typeElement.GetString(), ignoreCase: true, out LogDecoratorType messageType)
			? messageType
			: LogDecoratorType.None;
	}

	// Binding-layer failures reach the client through several equivalent surfaces on the lazy tool
	// surface. Since ENG-93365 the pre-method binder emits the contracted diagnostic
	// ("invalid-parameter-type: argument 'args' for MCP tool 'clio-run' must be an array."); older
	// surfaces remain accepted because they express the same contract:
	// a native resident call fails with the SDK diagnostics ("An error occurred invoking
	// 'sync-schemas'." / "Failed to deserialize argument 'args' for MCP tool 'sync-schemas'"), while a
	// clio-run-dispatched call can fail at TWO different layers — (a) the executor's own dispatch wraps
	// a target-side failure and names the target ("Error: tool 'sync-schemas' failed: ..." / "'args' for
	// tool 'sync-schemas' must be a JSON object ..."), or (b) a payload that clio-run's OWN `args`
	// parameter (typed `Dictionary<string, JsonElement>`) cannot bind (e.g. a JSON string instead of an
	// object) fails the SDK's per-parameter deserializer for clio-run itself, BEFORE dispatch ever runs —
	// that diagnostic names 'clio-run', not the target tool, because the target was never reached. All
	// four shapes mean the same contract — the failure happened before sync-schemas executed — so the
	// assert accepts either tool name being identified.
	private static void AssertInvocationFailure(CallToolResult callResult, string because) {
		callResult.IsError.Should().BeTrue(
			because: because);
		callResult.StructuredContent.Should().BeNull(
			because: "binding-layer failures should not return a structured sync-schemas payload");
		string diagnostics = string.Join(
			Environment.NewLine,
			(callResult.Content ?? []).Select(content => content.ToString()));
		(diagnostics.Contains(ToolName, StringComparison.Ordinal)
			|| diagnostics.Contains(ClioRunTool.ToolName, StringComparison.Ordinal))
			.Should().BeTrue(
				because: "the binding-layer failure diagnostic should identify either the sync-schemas tool or, when clio-run's own argument binding rejected the payload before dispatch, clio-run itself");
		diagnostics.Should().MatchRegex(
			"(invalid-parameter-type|An error occurred invoking|Failed to deserialize argument|failed:|must be a JSON object)",
			because: "the failure should surface a binding-layer diagnostic — either the SDK's native message or the clio-run executor's wrapped equivalent");
	}

	[Test]
	[Description("Rejects flat seed-rows (missing 'values' wrapper) without requiring a reachable environment.")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas rejects flat seed-rows format before environment resolution")]
	[AllureDescription("Starts the real MCP server without a reachable environment, invokes sync-schemas with create-lookup using flat seed-rows (missing 'values' wrapper), and verifies the tool returns a structured failure on the seed-data step with a clear error about the missing 'values' map.")]
	public async Task SchemaSyncTool_Should_Reject_Flat_SeedRows_Before_Environment_Resolution() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: false);
		string missingEnv = $"missing-sync-schemas-env-{Guid.NewGuid():N}";
		IReadOnlyCollection<string> reachableToolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		reachableToolNames.Should().Contain(ToolName,
			because: "sync-schemas must be discoverable via the get-tool-contract compact index before the flat seed-rows validation scenario can be invoked");

		// Act - seed-rows use the flat {"Name":"New"} format (missing "values" wrapper)
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = missingEnv,
					["package-name"] = "UsrPkg",
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-lookup",
							["schema-name"] = "UsrTodoStatus",
							["title-localizations"] = BuildLocalizations("Todo Status"),
							["seed-rows"] = new object?[] {
								new Dictionary<string, object?> { ["Name"] = "New" },
								new Dictionary<string, object?> { ["Name"] = "Done" }
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		JsonElement[] results = response.GetProperty("results").EnumerateArray().ToArray();

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "sync-schemas should return a structured failure payload, not an MCP error envelope");
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "flat seed-rows without the 'values' wrapper must cause the batch to fail");
		JsonElement seedResult = results.Single(r =>
			string.Equals(r.GetProperty("type").GetString(), "seed-data", StringComparison.Ordinal));
		seedResult.GetProperty("type").GetString().Should().Be("seed-data",
			because: "failed seed-data results should still expose the canonical type field");
		seedResult.GetProperty("success").GetBoolean().Should().BeFalse(
			because: "the seed-data step must report failure when rows have a null values map");
		string seedError = seedResult.GetProperty("error").GetString()!;
		seedError.Should().Contain("values",
			because: "the error must name the missing 'values' wrapper so the caller can correct the format");
	}

	[Test]
	[Description("Round-trips the get-entity read shape through sync-schemas update-entity: adds via the columns coercion path and the data-value-type alias, modifies via the name alias, and removes via the name alias, then verifies all three on a real environment (ENG-90313).")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas round-trips the read shape for add, modify, and remove")]
	[AllureDescription("Creates an entity with two columns, reads the column shape back, then sends that read shape back to sync-schemas update-entity — adding a column through the columns coercion path (using the data-value-type alias), modifying an existing column via the name alias, and removing one via the name alias — and verifies the materialized add/modify/remove via get-entity-schema-properties.")]
	public async Task SchemaSyncTool_Should_RoundTrip_Read_Shape_For_Add_Modify_Remove() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		string keepColumnName = "UsrKeep";
		string dropColumnName = "UsrDrop";
		string addedColumnName = "UsrAdded";

		// Seed an entity with two columns to later modify and remove.
		CallToolResult seedResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = context.EntitySchemaName!,
							["title-localizations"] = BuildLocalizations("Round Trip Entity"),
							["columns"] = new object?[] {
								// `column-name` — the CANONICAL column identity field the contract advertises —
								// on a create-entity column. It used to be dropped here, serialized as
								// name:null, which stopped the whole ordered batch (issue #947).
								new Dictionary<string, object?> {
									["column-name"] = keepColumnName,
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Keep")
								},
								// The `name` alias on a sibling column, so both spellings stay covered.
								new Dictionary<string, object?> {
									["name"] = dropColumnName,
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Drop")
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		ExtractSchemaSyncResponse(seedResult).GetProperty("success").GetBoolean().Should().BeTrue(
			because: "the entity and its initial columns must be created before the read-modify-write round trip");

		// Capture the read shape that an agent would echo back.
		EntitySchemaPropertiesInfo beforeReadback = await GetSchemaPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.CancellationTokenSource.Token);
		beforeReadback.Columns.Should().Contain(column => column.Name == keepColumnName,
			because: "the column to modify must exist before the round trip");

		// Act - send the read shape back verbatim: columns-coercion add (data-value-type alias),
		// name-alias modify, and name-alias remove, all in one sync-schemas call.
		CallToolResult roundTripResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						// Add via the columns coercion path using the read shape verbatim: the data-value-type
						// alias for the type, the scalar caption (promoted to title-localizations), and the
						// is-required alias for the required flag.
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = context.EntitySchemaName!,
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = addedColumnName,
									["data-value-type"] = "Integer",
									["caption"] = "Added",
									["is-required"] = true
								}
							}
						},
						// Modify + remove echoing only the read-shape "name" identity field.
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = context.EntitySchemaName!,
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "modify",
									["name"] = keepColumnName,
									["required"] = true
								},
								new Dictionary<string, object?> {
									["action"] = "remove",
									["name"] = dropColumnName
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		JsonElement roundTripResponse = ExtractSchemaSyncResponse(roundTripResult);
		roundTripResponse.GetProperty("success").GetBoolean().Should().BeTrue(
			because: "the get-entity read shape must round-trip into update-entity without manual field translation");

		EntitySchemaPropertiesInfo afterReadback = await GetSchemaPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.CancellationTokenSource.Token);
		afterReadback.Columns.Should().Contain(
			column => column.Name == addedColumnName && column.Type == "Integer" && column.Required,
			because: "the columns-coercion add path using the data-value-type alias, scalar caption, and is-required alias must materialize a required new column");
		afterReadback.Columns.Should().Contain(
			column => column.Name == keepColumnName && column.Required,
			because: "the name-alias modify must set the required flag on the existing column");
		afterReadback.Columns.Should().NotContain(
			column => column.Name == dropColumnName,
			because: "the name-alias remove must drop the existing column");
	}

	[Test]
	[Description("Preserves the inherited Id primary column when sync-schemas creates a BaseEntity-derived schema with a custom Guid, and accepts an ordered remove/re-add of that Guid in one update batch.")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas preserves inherited primary column and verifies final remove-readd state")]
	[AllureDescription("Creates a BaseEntity-derived schema with text and Guid custom columns on a real sandbox, verifies inherited Id remains primary, then removes and re-adds the Guid in one ordered update-entity batch and verifies both success and final readback.")]
	public async Task SchemaSyncTool_ShouldPreserveInheritedPrimaryColumn_WhenCustomGuidIsRemovedAndReadded() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		const string nameColumnName = "UsrName";
		const string externalIdColumnName = "UsrExternalRecordId";
		CallToolResult dependencyResult = await context.Session.CallToolAsync(
			AddPackageDependencyToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["dependencies"] = new object?[] {
						new Dictionary<string, object?> { ["name"] = "Base" }
					}
				}
			},
			context.CancellationTokenSource.Token);
		dependencyResult.IsError.Should().NotBeTrue(
			because: "the sandbox package must depend on Base before it can extend BaseEntity");
		CommandExecutionEnvelope dependencyExecution = McpCommandExecutionParser.Extract(dependencyResult);
		dependencyExecution.ExitCode.Should().Be(0,
			because: "the Base package dependency is required for Creatio to save a BaseEntity-derived schema");

		// Act
		CallToolResult createResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = context.EntitySchemaName!,
							["title-localizations"] = BuildLocalizations("Inherited Primary Entity"),
							["parent-schema-name"] = "BaseEntity",
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = nameColumnName,
									["type"] = "MediumText",
									["title-localizations"] = BuildLocalizations("Name"),
									["required"] = true
								},
								new Dictionary<string, object?> {
									["name"] = externalIdColumnName,
									["type"] = "Guid",
									["title-localizations"] = BuildLocalizations("External record Id")
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		createResult.IsError.Should().NotBeTrue(
			because: "valid derived schema creation should return a structured MCP success response");
		JsonElement createResponse = ExtractSchemaSyncResponse(createResult);
		createResponse.GetProperty("success").GetBoolean().Should().BeTrue(
			because: "a custom Guid must not prevent creation of a BaseEntity-derived schema");
		JsonElement createOperationResult = FindResult(
			createResponse.GetProperty("results").EnumerateArray(), "create-entity", context.EntitySchemaName!);
		GetMessageTypes(createOperationResult).Should().Contain(LogDecoratorType.Info,
			because: "successful create-entity output should carry at least one informational execution message");
		EntitySchemaPropertiesInfo createdSchema = await GetSchemaPropertiesAsync(
			context.Session, context.EnvironmentName!, context.PackageName!, context.EntitySchemaName!,
			context.CancellationTokenSource.Token);

		CallToolResult updateResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = context.EntitySchemaName!,
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "remove",
									["column-name"] = externalIdColumnName
								},
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = externalIdColumnName,
									["type"] = "Guid",
									["title-localizations"] = BuildLocalizations("External record Id")
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		updateResult.IsError.Should().NotBeTrue(
			because: "the remove/re-add batch should return a structured MCP success response");
		JsonElement updateResponse = ExtractSchemaSyncResponse(updateResult);
		updateResponse.GetProperty("success").GetBoolean().Should().BeTrue(
			because: "post-save verification must evaluate the final ordered batch state");
		JsonElement updateOperationResult = FindResult(
			updateResponse.GetProperty("results").EnumerateArray(), "update-entity", context.EntitySchemaName!);
		GetMessageTypes(updateOperationResult).Should().Contain(LogDecoratorType.Info,
			because: "successful update-entity output should carry at least one informational execution message");
		EntitySchemaPropertiesInfo updatedSchema = await GetSchemaPropertiesAsync(
			context.Session, context.EnvironmentName!, context.PackageName!, context.EntitySchemaName!,
			context.CancellationTokenSource.Token);

		// Assert
		createdSchema.ParentSchemaName.Should().Be("BaseEntity",
			because: "the regression requires a schema that inherits its primary column from BaseEntity");
		createdSchema.PrimaryColumnName.Should().Be("Id",
			because: "a custom Guid on a derived schema must not replace the inherited Id primary column");
		createdSchema.Columns.Should().Contain(column =>
				column.Name == externalIdColumnName && column.Source == "own" && column.Type == "Guid",
			because: "the custom Guid should be persisted as an ordinary own column");

		updatedSchema.PrimaryColumnName.Should().Be("Id",
			because: "removing and re-adding the ordinary custom Guid must not change the inherited primary column");
		updatedSchema.Columns.Should().ContainSingle(column =>
				column.Name == externalIdColumnName && column.Source == "own" && column.Type == "Guid",
			because: "the final schema should contain exactly one re-added custom Guid column");
	}

	[Test]
	[Description("Creates an absent schema through sync-schemas on a real sandbox environment and reports the convergent created outcome (Story 5 AC-E2E absent-create).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas reports the created outcome for an absent schema")]
	[AllureDescription("Runs a create-entity operation for a schema that does not yet exist on a reachable sandbox environment and verifies the operation succeeds with outcome:created.")]
	public async Task SchemaSync_AbsentSchema_ShouldReportCreatedOutcome_WhenCreatedOnRealEnvironment() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = context.EntitySchemaName!,
							["title-localizations"] = BuildLocalizations("Created Outcome Entity"),
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = "UsrTitle",
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Title")
								},
								new Dictionary<string, object?> {
									["name"] = "UsrNotCopied",
									["type"] = "Text",
									["cloneable"] = false
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		string payload = FormatPayload(response);
		response.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"creating an absent schema on a reachable sandbox must succeed. Payload: {payload}");
		JsonElement createResult = FindResult(
			response.GetProperty("results").EnumerateArray(), "create-entity", context.EntitySchemaName!);
		createResult.GetProperty("outcome").GetString().Should().Be("created",
			because: $"an absent schema created on the real environment must report the convergent created outcome. Payload: {payload}");
		EntitySchemaColumnPropertiesInfo title = await GetColumnPropertiesAsync(context.Session, context.EnvironmentName!,
			context.PackageName!, context.EntitySchemaName!, "UsrTitle", context.CancellationTokenSource.Token);
		EntitySchemaColumnPropertiesInfo notCopied = await GetColumnPropertiesAsync(context.Session, context.EnvironmentName!,
			context.PackageName!, context.EntitySchemaName!, "UsrNotCopied", context.CancellationTokenSource.Token);
		title.Cloneable.Should().BeTrue(because: "a new column is copied with its record in Creatio");
		notCopied.Cloneable.Should().BeFalse(because: "the batch switched copying off for this column");
	}

	[Test]
	[Description("Re-running create-entity for an existing schema with one extra column adds only the missing column and reports the reconciled outcome (Story 5 AC-E2E existing-reconcile).")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas reports the reconciled outcome and adds only the missing column")]
	[AllureDescription("Creates a schema with a single column, then re-runs create-entity for the same schema with the original column plus one new column, and verifies the second run reports outcome:reconciled and materializes only the missing column while preserving the pre-existing one.")]
	public async Task SchemaSync_ExistingSchema_ShouldReportReconciledOutcomeAndAddOnlyMissingColumn_WhenReconciledOnRealEnvironment() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		const string keepColumnName = "UsrTitle";
		const string addedColumnName = "UsrExtra";
		CallToolResult firstResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = context.EntitySchemaName!,
							["title-localizations"] = BuildLocalizations("Reconcile Outcome Entity"),
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = keepColumnName,
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Title")
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		ExtractSchemaSyncResponse(firstResult).GetProperty("success").GetBoolean().Should().BeTrue(
			because: "the schema and its initial column must be created before the reconcile run");

		// Act - re-run create-entity for the SAME schema with the original column plus one new column.
		CallToolResult reconcileResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = context.EntitySchemaName!,
							["title-localizations"] = BuildLocalizations("Reconcile Outcome Entity"),
							["columns"] = new object?[] {
								new Dictionary<string, object?> {
									["name"] = keepColumnName,
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Title")
								},
								new Dictionary<string, object?> {
									["name"] = addedColumnName,
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Extra")
								}
							}
						}
					}
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		JsonElement response = ExtractSchemaSyncResponse(reconcileResult);
		string payload = FormatPayload(response);
		response.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"reconciling an existing schema by adding a missing column must succeed. Payload: {payload}");
		JsonElement reconcileOperationResult = FindResult(
			response.GetProperty("results").EnumerateArray(), "create-entity", context.EntitySchemaName!);
		reconcileOperationResult.GetProperty("outcome").GetString().Should().Be("reconciled",
			because: $"an existing schema whose only delta is one missing column must report the reconciled outcome. Payload: {payload}");
		EntitySchemaPropertiesInfo readback = await GetSchemaPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.CancellationTokenSource.Token);
		readback.Columns.Should().Contain(column => column.Name == keepColumnName,
			because: "the pre-existing column must be preserved by the reconcile");
		readback.Columns.Should().Contain(column => column.Name == addedColumnName,
			because: "the reconcile must add only the missing column");
	}

	[Test]
	[Description("Re-running an identical convergent batch (no seed-rows) reports success with every operation already-satisfied and applies no duplicate mutation (Story 5 AC-03 replay idempotency).")]
	[AllureTag(ToolName)]
	[AllureTag(ReadSchemaToolName)]
	[AllureName("sync-schemas replays an identical batch as already-satisfied with no duplicate mutation")]
	[AllureDescription("Runs a convergent create-entity + create-lookup + update-entity batch (no seed-rows), then applies the identical batch again with run-again: true and verifies the replay reports success with every convergent operation reporting outcome:already-satisfied and no duplicate columns on readback.")]
	public async Task SchemaSync_IdenticalReplay_ShouldReportAlreadySatisfiedWithNoDuplicateMutation_WhenBatchReRun() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		const string lookupColumnName = "UsrStatus";
		// A purely convergent batch: create-entity, create-lookup WITHOUT seed-rows (seed-data is NOT
		// replay-safe), and an update-entity add-column referencing the lookup. On replay every op converges.
		Dictionary<string, object?> batchArgs = new() {
			["args"] = new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName!,
				["package-name"] = context.PackageName!,
				["operations"] = new object?[] {
					new Dictionary<string, object?> {
						["type"] = "create-entity",
						["schema-name"] = context.EntitySchemaName!,
						["title-localizations"] = BuildLocalizations("Replay Idempotency Entity"),
						["columns"] = new object?[] {
							new Dictionary<string, object?> {
								["name"] = "UsrTitle",
								["type"] = "Text",
								["title-localizations"] = BuildLocalizations("Title")
							}
						}
					},
					new Dictionary<string, object?> {
						["type"] = "create-lookup",
						["schema-name"] = context.LookupSchemaName!,
						["title-localizations"] = BuildLocalizations("Replay Idempotency Lookup")
					},
					new Dictionary<string, object?> {
						["type"] = "update-entity",
						["schema-name"] = context.EntitySchemaName!,
						["update-operations"] = new object?[] {
							new Dictionary<string, object?> {
								["action"] = "add",
								["column-name"] = lookupColumnName,
								["type"] = "Lookup",
								["title-localizations"] = BuildLocalizations("Status"),
								["reference-schema-name"] = context.LookupSchemaName!
							}
						}
					}
				}
			}
		};
		// This first call is arrange, not the subject: the test is about what the REPLAY reports. An
		// OData rebuild left running by an earlier test on the shared stand would fail it here for a
		// reason that has nothing to do with replay semantics, so it goes through the retry gate. The
		// batch is convergent by construction (no seed-rows), which is exactly what makes a repeat safe.
		// Every attempt sends run-again: without it a retry answers the stored failure of the attempt before it.
		CallToolResult firstResult = await TransientPlatformConditionRetryGate.InvokeWithRetryAsync(
			async attemptToken => await context.Session.CallToolAsync(ToolName, WithRunAgain(batchArgs), attemptToken),
			reauthenticateAsync: null,
			context.CancellationTokenSource.Token);
		ExtractSchemaSyncResponse(firstResult).GetProperty("success").GetBoolean().Should().BeTrue(
			because: "the initial convergent batch must apply before the identical replay");
		EntitySchemaPropertiesInfo afterFirst = await GetSchemaPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.CancellationTokenSource.Token);
		int columnCountAfterFirst = (afterFirst.Columns ?? []).Count();

		// Act - apply the IDENTICAL batch again.
		CallToolResult replayResult = await context.Session.CallToolAsync(
			ToolName, WithRunAgain(batchArgs), context.CancellationTokenSource.Token);

		// Assert
		JsonElement replay = ExtractSchemaSyncResponse(replayResult);
		string payload = FormatPayload(replay);
		replay.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"AC-03: re-running an identical convergent batch must report success, not a masked failure. Payload: {payload}");
		foreach (JsonElement operationResult in replay.GetProperty("results").EnumerateArray()) {
			operationResult.GetProperty("outcome").GetString().Should().Be("already-satisfied",
				because: $"AC-03: every already-applied convergent operation must replay as already-satisfied. Payload: {payload}");
		}
		EntitySchemaPropertiesInfo afterReplay = await GetSchemaPropertiesAsync(
			context.Session,
			context.EnvironmentName!,
			context.PackageName!,
			context.EntitySchemaName!,
			context.CancellationTokenSource.Token);
		(afterReplay.Columns ?? []).Count().Should().Be(columnCountAfterFirst,
			because: "AC-03: an identical replay must apply no duplicate mutation, so the schema column set is unchanged");
	}

	[Test]
	[Description("Attempting to create a schema whose name is already owned by a different (base) package reports success:false with the collision outcome and collision-info (Story 5 AC-E2E cross-package collision).")]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas reports the collision outcome for a cross-package name collision")]
	[AllureDescription("Attempts to create-entity a schema whose name is already owned by a base Creatio package (never the sandbox package) and verifies the operation fails with success:false, outcome:collision, and a populated collision-info naming the owning package.")]
	public async Task SchemaSync_CrossPackageSchema_ShouldReportCollisionOutcome_WhenSchemaExistsInDifferentPackage() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync(requireEnvironment: true);
		// 'Contact' is an out-of-the-box entity owned by a base Creatio package - never the sandbox package -
		// so creating it into the sandbox package is a durable cross-package name collision. A columnless
		// create-entity reaches the classifier (only localization + lookup-column guards run before Classify).
		const string collidingSchemaName = "Contact";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName!,
					["package-name"] = context.PackageName!,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = collidingSchemaName,
							["title-localizations"] = BuildLocalizations("Collision Probe")
						}
					}
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		JsonElement response = ExtractSchemaSyncResponse(callResult);
		string payload = FormatPayload(response);
		response.GetProperty("success").GetBoolean().Should().BeFalse(
			because: $"creating a schema whose name is owned by a different package is a durable collision. Payload: {payload}");
		JsonElement collisionResult = FindResult(
			response.GetProperty("results").EnumerateArray(), "create-entity", collidingSchemaName);
		collisionResult.GetProperty("outcome").GetString().Should().Be("collision",
			because: $"a cross-package name collision must surface the collision outcome discriminator. Payload: {payload}");
		collisionResult.TryGetProperty("collision-info", out JsonElement collisionInfo).Should().BeTrue(
			because: $"the collision result must carry collision-info naming the owning package. Payload: {payload}");
		collisionInfo.GetProperty("existing-package-name").GetString().Should().NotBeNullOrWhiteSpace(
			because: $"collision-info must name the package that owns the existing schema. Payload: {payload}");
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

	private new sealed record ArrangeContext(
		string RootDirectory,
		string WorkspacePath,
		string? EnvironmentName,
		string? PackageName,
		string? EntitySchemaName,
		string? LookupSchemaName,
		string LookupColumnName,
		bool OwnsRootDirectory,
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource) : IAsyncDisposable {

		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			// Environment-bound contexts reuse the shared fixture workspace (see EnsureSharedSandboxPackageAsync),
			// which is deleted once in [OneTimeTearDown]; only the per-test throwaway roots are owned here.
			if (OwnsRootDirectory && Directory.Exists(RootDirectory)) {
				Directory.Delete(RootDirectory, recursive: true);
			}
			return ValueTask.CompletedTask;
		}
	}
}
