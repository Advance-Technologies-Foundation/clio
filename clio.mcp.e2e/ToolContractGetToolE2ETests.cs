using System;
using System.Text;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(ToolContractGetTool.ToolName)]
[NonParallelizable]
public sealed class ToolContractGetToolE2ETests : McpContractFixtureBase {
	[Test]
	[Description("An unknown set-system-setting name suggests the update tool first over real stdio.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract suggests update for set")]
	[AllureDescription("Checks the serialized shortlist without executing any system-setting operation.")]
	public async Task GetToolContracts_ShouldSuggestUpdateFirst_WhenSetVerbIsRequested() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["tool-names"] = new[] { "set-sys-setting" } });

		// Assert
		AllureApi.Step("Assert lookup remains a failure", () =>
			response.Success.Should().BeFalse(because: "suggestions must not execute or alias the unknown tool"));
		AllureApi.Step("Assert update ranks first", () =>
			response.Error!.Suggestions!.First().Should().Be(SysSettingUpdateTool.UpdateSysSettingToolName,
				because: "the matching write intent must survive the real wire path"));
	}

	[Test]
	[Description("Over the real stdio server, the create-sys-setting contract routes a setting that package code reads to the SysSettings_<Code> / SysSettingsValue_<Code> binding pair and its read-back.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract create-sys-setting carries the package binding flow")]
	[AllureDescription("Reads the full contract over stdio without executing any system-setting operation.")]
	public async Task GetToolContracts_Should_RouteCreateSysSetting_ToThePackageBindingPair() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult result = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { SysSettingCreateTool.CreateSysSettingToolName },
					["detail"] = "full"
				}
			},
			context.CancellationTokenSource.Token);
		string text = string.Concat((result.Content ?? []).OfType<TextContentBlock>().Select(block => block.Text));

		// Assert
		AllureApi.Step("Assert the binding pair survives the wire path", () =>
			text.Should().Contain("SysSettingsValue_<Code>",
				because: "an agent reading the contract over MCP must learn the value binding name"));
		AllureApi.Step("Assert the flow reaches the binding read-back", () =>
			text.Should().Contain(ReadDataBindingDbTool.ReadDataBindingDbToolName,
				because: "the preferred flow must end with reading both bindings back"));
	}

	[Test]
	[Description("Over the real stdio server, the text of a tool result is written with the relaxed encoder: an apostrophe and a quote in a contract arrive as themselves, not as six-character \\u escapes the agent pays for (ENG-99970).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract result text is not HTML-escaped")]
	public async Task GetToolContracts_Should_WriteTheResultText_WithoutHtmlEscaping() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult result = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				// A named lookup returns the short contract since ENG-100154, which keeps neither the apostrophe nor a
				// quote inside a string; "full" keeps this test reading the text it was written against.
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { CreateBusinessProcessTool.CreateBusinessProcessToolName },
					["detail"] = "full"
				}
			},
			context.CancellationTokenSource.Token);
		string text = string.Concat((result.Content ?? []).OfType<TextContentBlock>().Select(block => block.Text));

		// Assert
		AllureApi.Step("Assert the apostrophe arrives as itself", () =>
			text.Should().Contain("the designer's Approval element",
				because: "the process-build tool's description says so, and an apostrophe needs no escaping"));
		AllureApi.Step("Assert no HTML escape survives", () => {
			text.Should().NotContain("\\u0027",
				because: "the default encoder wrote an apostrophe as six characters; a JSON-RPC reader needs none of them");
			text.Should().NotContain("\\u0022",
				because: "the default encoder wrote a quote inside a string as six characters, not the two JSON needs");
			text.Should().Contain("\\\"",
				because: "anti-vacuity: the contract carries quotes inside strings, so the short escape must be there");
		});
	}

	[Test]
	[TestCase(false)]
	[TestCase(true)]
	[Description("Returns valid contracts and individual misses through the real MCP server in either request order.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract preserves partial batch results")]
	[AllureDescription("Requests one real tool and two unknown names over stdio and checks contracts plus per-name suggestions.")]
	public async Task GetToolContracts_ShouldReturnPartialResults_WhenBatchContainsUnknownNames(bool unknownFirst) {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string known = SysSettingUpdateTool.UpdateSysSettingToolName;
		string[] names = unknownFirst
			? ["update-pgae", known, "missing-tool-two"]
			: [known, "update-pgae", "missing-tool-two"];

		// Act
		ToolContractGetResponse response = await CallAsync(context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["tool-names"] = names });

		// Assert
		AllureApi.Step("Assert partial lookup succeeds", () =>
			response.Success.Should().BeTrue(because: "the valid contract remains usable"));
		AllureApi.Step("Assert the valid contract survives", () =>
			response.Tools!.Select(item => item.Name).Should().Equal([known],
				because: "unknown names must not discard the registered tool contract"));
		AllureApi.Step("Assert every miss is identified", () =>
			response.NotFound!.Select(item => item.Name).Should().Equal(["update-pgae", "missing-tool-two"],
				because: "both unknown names need separate diagnostics"));
		AllureApi.Step("Assert suggestions survive serialization", () =>
			response.NotFound![0].Error.Suggestions.Should().Contain(PageUpdateTool.ToolName,
				because: "the misspelled page tool must suggest its registered name"));
	}

	[Test]
	[Description("Returns the list-packages paging inputs, defaults, and completeness fields through the real MCP contract endpoint.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises list-packages paging")]
	[AllureDescription("Starts the real clio MCP server without a Creatio environment, requests the list-packages contract, and verifies that limit, offset, total, count, and truncated are discoverable before a live call.")]
	public async Task ToolContractGet_ShouldAdvertisePackagePaging_WhenListPackagesIsRequested() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { GetPkgListTool.GetPkgListToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the resident list-packages tool must expose a named full contract");
		ToolContractDefinition contract = response.Tools.Should().ContainSingle(
			because: "the named lookup should return exactly the requested list-packages contract").Which;
		contract.InputSchema.Required.Should().Equal(["environment-name"],
			because: "paging and filtering are optional while the registered environment remains required");
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain(["filter", "limit", "offset"],
			because: "agents must discover both page controls alongside the existing filter");
		contract.Defaults.Should().Contain(value => value.Name == "limit" && value.Value == "50",
			because: "the bounded default must be explicit before a caller invokes a large environment");
		contract.Defaults.Should().Contain(value => value.Name == "offset" && value.Value == "0",
			because: "the first-page offset must be explicit in the contract");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["packages", "count", "total", "offset", "limit", "truncated"],
			because: "the response contract must expose the data page and every completeness field needed to continue paging");
		contract.OutputContract.Fields.Single(field => field.Name == "truncated").Description.Should()
			.Contain("Advance offset by count",
				because: "the contract must explain the deterministic continuation rule instead of leaving callers to guess");
	}

	[Test]
	[Description("Returns the virtual entity create defaults and readback fields for both standalone and batched schema tools.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises virtual entity schema support")]
	public async Task ToolContractGet_Should_Advertise_Virtual_Entity_Contracts() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["detail"] = ToolContractShortForm.FullDetail,
				["tool-names"] = new[] {
					CreateEntitySchemaTool.CreateEntitySchemaToolName,
					SchemaSyncTool.ToolName,
					GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the MCP server should return all virtual entity related contracts in one request");
		response.Tools.Should().NotBeNull(
			because: "a successful contract lookup must include the requested tool definitions");
		IReadOnlyList<ToolContractDefinition> contracts = response.Tools!;
		ToolContractDefinition createContract = contracts.Single(tool =>
			tool.Name == CreateEntitySchemaTool.CreateEntitySchemaToolName);
		createContract.InputSchema.Properties.Should().Contain(field => field.Name == "is-virtual",
			because: "the standalone creation contract must expose the virtual-schema argument");
		createContract.Defaults.Should().Contain(value => value.Name == "is-virtual" && value.Value == "false",
			because: "standalone entity creation must document persistent schemas as the default");
		createContract.Description.Should().Contain("get-guidance with name virtual-entities",
			because: "the live standalone contract should route virtual schema work to its canonical guide");
		ToolContractDefinition syncContract = contracts.Single(tool => tool.Name == SchemaSyncTool.ToolName);
		syncContract.Defaults.Should().Contain(value =>
				value.Name == "operations[*].is-virtual" && value.Value == "false",
			because: "batched create-entity operations must advertise the same persistent default");
		syncContract.Description.Should().Contain("get-guidance with name virtual-entities",
			because: "the live batched contract should route virtual schema work to its canonical guide");
		contracts.Single(tool => tool.Name == GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName)
			.OutputContract.Fields.Should().Contain(field => field.Name == "virtual",
				because: "schema properties must advertise virtual status for readback verification");
		contracts.Single(tool => tool.Name == ApplicationGetInfoTool.ApplicationGetInfoToolName)
			.OutputContract.Fields.Should().Contain(field =>
				field.Name == "entities" && field.Description.Contains("`virtual`", StringComparison.Ordinal),
				because: "application context must document the virtual flag on each entity");
	}

	[Test]
	[Description("Advertises the inherited lookup override on create-entity-schema columns, sync-schemas operations and the modify reference-schema-name field, and not on create-lookup columns.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises the inherited lookup override")]
	public async Task ToolContractGet_Should_Advertise_Inherited_Lookup_Override() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["detail"] = ToolContractShortForm.FullDetail,
				["tool-names"] = new[] {
					CreateEntitySchemaTool.CreateEntitySchemaToolName,
					ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
					CreateLookupTool.CreateLookupToolName,
					SchemaSyncTool.ToolName
				}
			});
		IList<McpClientTool> tools = await context.Session.ListToolsAsync(context.CancellationTokenSource.Token);

		// Assert
		response.Success.Should().BeTrue(because: "the requested entity-schema contracts should be served");
		ToolContractDefinition createContract = response.Tools!.Single(tool =>
			tool.Name == CreateEntitySchemaTool.CreateEntitySchemaToolName);
		createContract.InputSchema.Properties.Single(field => field.Name == "columns").Description
			.Should().Contain("`override: true`",
				because: "the columns contract must name the flag that redirects an inherited lookup");
		bool hasFolderItemExample = createContract.Examples.Any(example =>
			example.Arguments.TryGetValue("parent-schema-name", out object? parent)
			&& string.Equals(parent?.ToString(), "BaseItemInFolder", StringComparison.Ordinal));
		hasFolderItemExample.Should().BeTrue(
			because: "the contract must show a folder-item example that overrides the inherited Folder");
		response.Tools!.Single(tool => tool.Name == ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName)
			.InputSchema.Properties.Single(field => field.Name == "reference-schema-name").Description
			.Should().Contain("INHERITED Lookup",
				because: "modify must document that reference-schema-name redirects an inherited lookup");
		response.Tools!.Single(tool => tool.Name == CreateLookupTool.CreateLookupToolName)
			.InputSchema.Properties.Single(field => field.Name == "columns").Description
			.Should().NotContain("override",
				because: "a create-lookup schema has a BaseLookup parent, so the override does not apply to it");
		string syncOperationsDescription = response.Tools!.Single(tool => tool.Name == SchemaSyncTool.ToolName)
			.InputSchema.Properties.Single(field => field.Name == "operations").Description;
		syncOperationsDescription.Should().Contain("create-entity `columns` item with `override: true`",
			because: "sync-schemas create-entity accepts the same override column as create-entity-schema");
		syncOperationsDescription.Should().Contain(
			"an override item naming an absent or own column, or without `reference-schema-name`, is refused",
			because: "a replay on an existing schema refuses an override with no inherited column or no target");
		syncOperationsDescription.Should().Contain("inherits from the column's reference in the parent schema",
			because: "the override target is validated against the reference the parent schema declares");
		McpClientTool? createTool = tools.SingleOrDefault(tool => tool.Name == CreateEntitySchemaTool.CreateEntitySchemaToolName);
		if (createTool is not null) {
			createTool.JsonSchema.GetRawText().Should().Contain("\"override\"",
				because: "the emitted create-entity-schema input schema must accept the override flag on a column");
		}
	}

	[Test]
	[Description("Over the real stdio server, tools/list and get-tool-contract describe list-pages items, and the pages fields of create-app and get-app-info, as client-unit schemas of several kinds with the kind confirmed by get-page (ENG-108051 AC-1, AC-2).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("list-pages and app pages fields describe client-unit schema kinds")]
	[AllureDescription("Reads tools/list and the full contracts over stdio; no environment and no Creatio call.")]
	public async Task ListPages_Descriptions_Should_Describe_Client_Unit_Schema_Kinds_As_Agent_Sees_Them() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IList<McpClientTool> tools = await context.Session.ListToolsAsync(context.CancellationTokenSource.Token);
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["detail"] = ToolContractShortForm.FullDetail,
				["tool-names"] = new[] {
					PageListTool.ToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName,
					ApplicationCreateTool.ApplicationCreateToolName
				}
			});

		// Assert
		McpClientTool listPagesTool = tools.Single(tool => tool.Name == PageListTool.ToolName);
		AssertDescribesClientUnitSchemaKinds(listPagesTool.Description ?? string.Empty, "the tools/list description of list-pages");
		AllureApi.Step("Assert the contracts are served", () =>
			response.Success.Should().BeTrue(because: "the list-pages, get-app-info and create-app contracts are served"));
		ToolContractDefinition listPagesContract = response.Tools!.Single(tool => tool.Name == PageListTool.ToolName);
		AssertDescribesClientUnitSchemaKinds(listPagesContract.Description, "the list-pages contract summary");
		foreach (string toolName in new[] {
			ApplicationGetInfoTool.ApplicationGetInfoToolName,
			ApplicationCreateTool.ApplicationCreateToolName
		}) {
			string pagesDescription = response.Tools!.Single(tool => tool.Name == toolName)
				.OutputContract.Fields.Single(field => field.Name == "pages").Description;
			AssertDescribesClientUnitSchemaKinds(pagesDescription, $"the {toolName} pages field");
		}
	}

	// One Allure step per requirement, so the report names the requirement that failed.
	private static void AssertDescribesClientUnitSchemaKinds(string text, string surface) {
		(string Phrase, string Requirement)[] required = [
			("Freedom UI web and mobile pages", "names both Freedom UI page kinds"),
			("Classic modules and details", "says Classic schemas come back too"),
			("No item carries a type field", "says the kind cannot be read from the item"),
			("get-page", "names get-page as the source of the page kind"),
			("page.schema-type", "names the get-page field that carries the page kind"),
			("unknown", "names the unknown schema-type case"),
			("a failed read leaves the type unconfirmed", "says an unknown or failed read confirms nothing"),
			("separate output-directory", "says to classify in a separate output-directory so get-page keeps in-place edits"),
			("clio-run", "names clio-run as the route to get-client-unit-schema"),
			("get-client-unit-schema", "says how to inspect a Classic schema"),
			("uId as schema-uid", "maps the item uId to schema-uid")
		];
		AllureApi.Step($"Assert {surface} no longer says every item is a Freedom UI page", () =>
			text.Should().NotContain("Lists Freedom UI pages",
				because: $"{surface} must no longer claim every item is a Freedom UI page"));
		AllureApi.Step($"Assert {surface} warns that get-page replaces the local page copy", () =>
			text.Should().ContainEquivalentOf("get-page replaces .clio-pages",
				because: $"{surface} must warn that the get-page type check can discard in-place edits"));
		foreach ((string phrase, string requirement) in required) {
			AllureApi.Step($"Assert {surface} {requirement}", () =>
				text.Should().Contain(phrase, because: $"{surface} must say this: {requirement}"));
		}
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract tool is advertised by the MCP server")]
	public async Task ToolContractGet_Should_Be_Listed_By_Mcp_Server() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IList<McpClientTool> tools = await context.Session.ListToolsAsync(context.CancellationTokenSource.Token);

		// Assert
		tools.Select(tool => tool.Name).Should().Contain(ToolContractGetTool.ToolName,
			because: "the MCP server should advertise get-tool-contract as the bootstrap contract entry point");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns maintenance-oriented canonical flows")]
	public async Task ToolContractGet_Should_Return_Maintenance_Oriented_Canonical_Contracts() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["detail"] = ToolContractShortForm.FullDetail,
				["tool-names"] = new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageSyncTool.ToolName,
					PageUpdateTool.ToolName,
					ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the requested maintenance-oriented tools are all registered by the MCP server");
		response.Tools.Should().NotBeNull(
			because: "a successful lookup should return the requested contract payload");
		response.Tools!.Select(tool => tool.Name).Should().Equal(
			new[] {
				ApplicationGetListTool.ApplicationGetListToolName,
				PageListTool.ToolName,
				PageGetTool.ToolName,
				PageSyncTool.ToolName,
				PageUpdateTool.ToolName,
				ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
			},
			because: "the response should preserve the requested tool order");
		response.Tools.Single(tool => tool.Name == ApplicationGetListTool.ApplicationGetListToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				},
				because: "application discovery should flow into application inspection for existing-app edits");
		response.Tools.Single(tool => tool.Name == PageListTool.ToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageSyncTool.ToolName,
					PageGetTool.ToolName
				},
				because: "page discovery should lead into the canonical clio page workflow");
		response.Tools.Single(tool => tool.Name == PageGetTool.ToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageSyncTool.ToolName,
					PageGetTool.ToolName
				},
				because: "page inspection should advertise sync-pages as the canonical save path");
		response.Tools.Single(tool => tool.Name == PageSyncTool.ToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageSyncTool.ToolName,
					PageGetTool.ToolName
				},
				because: "sync-pages should advertise itself as the canonical page write path");
		response.Tools.Single(tool => tool.Name == PageUpdateTool.ToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageGetTool.ToolName,
					PageUpdateTool.ToolName,
					PageGetTool.ToolName
				},
				because: "update-page should still expose a concrete fallback flow for callers that explicitly require it");
		response.Tools.Single(tool => tool.Name == PageUpdateTool.ToolName)
			.Deprecations.Should().ContainSingle(deprecation =>
				deprecation.ReplacementTools.SequenceEqual(new[] { PageSyncTool.ToolName }) &&
				deprecation.Message.Contains("fallback"),
				because: "update-page should advertise sync-pages as the canonical replacement");
		response.Tools.Single(tool => tool.Name == PageSyncTool.ToolName)
			.InputSchema.Properties.Should().Contain(field =>
				field.Name == "pages" &&
				field.Description.Contains("get-page.files.bodyFile", StringComparison.Ordinal) &&
				field.Description.Contains("localizable string", StringComparison.Ordinal),
				because: "sync-pages should advertise the materialized body file as the source of page write payloads and clarify resources as localizable strings");
		response.Tools.Single(tool => tool.Name == PageSyncTool.ToolName)
			.Description.Should().Contain("page-modification",
				because: "sync-pages should route body and resource-payload edits through the general page modification guide");
		response.Tools.Single(tool => tool.Name == PageSyncTool.ToolName)
			.OutputContract.Fields.Should().Contain(field =>
				field.Name == "pages" &&
				field.Description.Contains("verified-body-file", StringComparison.Ordinal) &&
				field.Description.Contains("page", StringComparison.Ordinal),
				because: "sync-pages should advertise the richer per-page verify response through get-tool-contract");
		response.Tools.Single(tool => tool.Name == PageUpdateTool.ToolName)
			.InputSchema.Properties.Should().Contain(field =>
				field.Name == "resources" &&
				field.Description.Contains("JSON object string", StringComparison.Ordinal),
				because: "update-page should clarify the concrete resources payload shape through the MCP server");
		response.Tools.Single(tool => tool.Name == ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
					ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
					GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName
				},
				because: "single-column schema edits should inspect current metadata first and verify it again after saving");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns explicit Data Forge contracts and keeps maintenance tools out of the default bootstrap set")]
	public async Task ToolContractGet_Should_Handle_DataForge_Contract_Policy() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse defaultResponse = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["detail"] = "full" });
		ToolContractGetResponse explicitResponse = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					DataForgeTool.DataForgeStatusToolName,
					DataForgeTool.DataForgeFindTablesToolName,
					DataForgeTool.DataForgeFindLookupsToolName,
					DataForgeTool.DataForgeGetRelationsToolName,
					DataForgeTool.DataForgeGetTableColumnsToolName,
					DataForgeTool.DataForgeContextToolName,
					DataForgeTool.DataForgeInitializeToolName,
					DataForgeTool.DataForgeUpdateToolName
				}
			});

		// Assert
		defaultResponse.Success.Should().BeTrue(
			because: "the detail=full bootstrap lookup should succeed before the caller decides whether it needs explicit Data Forge maintenance contracts");
		defaultResponse.Tools!.Select(tool => tool.Name).Should().Contain(DataForgeTool.DataForgeContextToolName,
			because: "the default bootstrap set should include read-only Data Forge discovery/context contracts");
		defaultResponse.Tools!.Select(tool => tool.Name).Should().NotContain(DataForgeTool.DataForgeInitializeToolName,
			because: "destructive Data Forge initialize should stay out of the default bootstrap set");
		defaultResponse.Tools!.Select(tool => tool.Name).Should().NotContain(DataForgeTool.DataForgeUpdateToolName,
			because: "destructive Data Forge update should stay out of the default bootstrap set");
		explicitResponse.Success.Should().BeTrue(
			because: "explicit get-tool-contract lookup should expose the full Data Forge contract surface");
		explicitResponse.Tools!.Select(tool => tool.Name).Should().Contain(DataForgeTool.DataForgeInitializeToolName,
			because: "explicit lookup should still return Data Forge initialize for remediation workflows");
		explicitResponse.Tools!.Select(tool => tool.Name).Should().Contain(DataForgeTool.DataForgeUpdateToolName,
			because: "explicit lookup should still return Data Forge update for remediation workflows");
		explicitResponse.Tools.Should().OnlyContain(tool =>
				tool.Description.Contains("Creatio platform version 10.0.0 or later"),
			because: "Data Forge contracts should advertise the platform version requirement through the real MCP server");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns a compact tool index by default and expands full contracts on detail=full")]
	public async Task ToolContractGet_Should_Return_Compact_Index_By_Default_And_Full_On_Detail() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse indexResponse = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?>());
		ToolContractGetResponse fullResponse = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["detail"] = "full" });

		// Assert
		indexResponse.Success.Should().BeTrue(
			because: "the no-args default is the cheap compact-discovery entry point");
		indexResponse.Tools.Should().BeNull(
			because: "the compact index must not pay for the heavy full contracts by default");
		indexResponse.Index.Should().BeNull(
			because: "the per-tool objects come back only for detail=index-entries; by default the index is lines");
		indexResponse.ToolIndex.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index so an agent can see what tools exist");
		indexResponse.ToolIndex!.Select(ToolIndexLineName).Should().Contain(GuidanceGetTool.ToolName,
			because: "the compact index must cover the canonical tool surface");
		indexResponse.ToolIndex!.Should().OnlyContain(line => line.Contains(": ", StringComparison.Ordinal),
			because: "every index line must carry a purpose after the name so the agent can choose a tool without the full schema");
		fullResponse.Success.Should().BeTrue(
			because: "detail=full should still return the legacy full contract set");
		fullResponse.Index.Should().BeNull(
			because: "detail=full preserves the legacy behavior and must not emit the compact index");
		fullResponse.ToolIndex.Should().BeNull(
			because: "detail=full must not emit the line index either");
		fullResponse.Tools.Should().NotBeNullOrEmpty(
			because: "detail=full must expand the full contracts of all canonical tools");
	}

	// ENG-102796: the object index is ~47 KB and Copilot CLI spills a tool result past ~20 KB to a file the agent
	// reads back in pieces. Measured on the text block the server actually writes, which is what the agent reads.
	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract answers a no-args call with one line per tool that fits one inline reply")]
	[Description("Verifies over the real MCP transport that a no-args get-tool-contract call returns one tool-index line per tool with a legend, in the same order and over the same tools as the detail=index-entries objects, and that the reply text stays under 19,000 UTF-8 bytes.")]
	public async Task ToolContractGet_Should_Return_Line_Index_That_Fits_Inline_By_Default() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult lineResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?>() },
			context.CancellationTokenSource.Token);
		ToolContractGetResponse lines = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(lineResult);
		int replyTextBytes = Encoding.UTF8.GetByteCount(
			string.Concat(lineResult.Content.OfType<TextContentBlock>().Select(block => block.Text)));
		ToolContractGetResponse objects = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["detail"] = ToolContractCatalog.IndexEntriesDetail });

		// Assert
		AllureApi.Step("Assert the reply text fits one inline tool result", () =>
			replyTextBytes.Should().BeInRange(1, 19_000,
				because: $"past ~20 KB an agent CLI spills the result to a file and reads it back in pieces; the reply text is {replyTextBytes} bytes"));
		AllureApi.Step("Assert the legend explains the markers", () =>
			lines.Legend.Should().Contain("(R) = resident, resident=true in detail=index-entries",
				because: "the markers are meaningless without the legend, and core-rules relies on the resident=true wording"));
		AllureApi.Step("Assert the lines cover the object index in order", () =>
			lines.ToolIndex!.Select(ToolIndexLineName).Should().Equal(objects.Index!.Select(entry => entry.Name),
				because: "both shapes enumerate the same tools in the same ordinal order"));
		AllureApi.Step("Assert a resident tool carries (R)", () =>
			lines.ToolIndex!.Single(line => ToolIndexLineName(line) == ApplicationGetListTool.ApplicationGetListToolName)
				.Should().StartWith(ApplicationGetListTool.ApplicationGetListToolName + " (R): ",
					because: "list-apps is resident in tools/list and read-only on the real server, so its line carries (R) and "
						+ "no (D); a server that lost its invoker registry would mark every line (D)"));
		AllureApi.Step("Assert a long-tail tool carries no (R)", () =>
			lines.ToolIndex!.Single(line => ToolIndexLineName(line) == SchemaSyncTool.ToolName)
				.Should().NotContain("(R)",
					because: "sync-schemas is reachable only through clio-run, and an (R) would tell the agent to call it directly"));
	}

	private static string ToolIndexLineName(string line) => line[..line.IndexOfAny([' ', ':'])];

	// ENG-92761 (F2): against the REAL running MCP server, the compact index must carry the resident
	// flag so an agent can tell a native tools/list tool (list-apps) apart from a hidden long-tail tool
	// (sync-schemas) reachable only through clio-run.
	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract compact index carries the resident flag for a core tool and a hidden long-tail tool")]
	public async Task ToolContractGet_Should_PopulateResidentFlag_InCompactIndex() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse indexResponse = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["detail"] = ToolContractCatalog.IndexEntriesDetail });

		// Assert
		indexResponse.Success.Should().BeTrue(
			because: "the no-args default is the cheap compact-discovery entry point");
		indexResponse.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		ToolContractIndexEntry listApps = indexResponse.Index!.Single(
			entry => entry.Name == ApplicationGetListTool.ApplicationGetListToolName);
		listApps.Resident.Should().BeTrue(
			because: "list-apps is a core tool present in tools/list against the real running MCP server");
		ToolContractIndexEntry syncSchemas = indexResponse.Index!.Single(
			entry => entry.Name == SchemaSyncTool.ToolName);
		syncSchemas.Resident.Should().BeFalse(
			because: "sync-schemas is a hidden long-tail tool reachable only via clio-run against the real running MCP server");
	}

	// ENG-96389 (4.1): against the REAL running MCP server, a compact-index purpose must not stop at an
	// abbreviation whose own period is followed by whitespace (e.g., i.e., etc., vs.). The index is the
	// ONLY discovery surface for a long-tail tool, so a one-liner cut at "e.g." hides what the tool does
	// behind a truncated example. Asserted over the wire because the purpose is distilled server-side.
	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract compact index does not cut a purpose at an abbreviation")]
	[AllureDescription("Drives the real stdio MCP server: reads the compact index plus the full contract of each tool whose description carries an 'e.g.', then asserts the abbreviation still sits in the first sentence the server distils (so the check cannot go vacuous after a reword), that the served purpose does not stop at the marker, and that no two advertised purposes collide.")]
	[Description("Verifies over the real MCP transport that a description containing 'e.g.' yields a compact-index purpose describing the tool rather than one truncated at the abbreviation.")]
	public async Task ToolContractGet_Should_NotCutCompactIndexPurposeAtAbbreviation() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse indexResponse = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["detail"] = ToolContractCatalog.IndexEntriesDetail });

		// Assert
		AllureApi.Step("Assert the compact index is populated", () =>
			indexResponse.Index.Should().NotBeNullOrEmpty(
				because: "the no-args default is the discovery entry point for every long-tail tool"));
		// Only `e.g.` is asserted: it is the only abbreviation that reaches a first-sentence boundary in
		// the real corpus. `i.e.` and `vs.` are covered by the synthetic table in ToolContractGetToolTests
		// - asserting them here against descriptions that do not contain them would be decoration, not
		// coverage.
		foreach (string toolName in new[] {
			         ValidateProcessGraphTool.ToolName, GetUserCultureTool.ToolName }) {
			ToolContractIndexEntry? entry = indexResponse.Index!.FirstOrDefault(item => item.Name == toolName);
			AllureApi.Step($"Assert '{toolName}' is advertised in the index", () =>
				entry.Should().NotBeNull(
					because: $"'{toolName}' must be advertised in the compact index for the purpose assertions to mean anything"));

			ToolContractGetResponse full = await CallAsync(
				context.Session,
				context.CancellationTokenSource.Token,
				new Dictionary<string, object?> { ["tool-names"] = new[] { toolName } });
			string description = full.Tools!.Single().Description;

			// Non-vacuity precondition, asserted over the wire for the same reason the unit test asserts
			// it in-process: once a purpose reaches the 120-character cap, NotEndWith holds for ANY text,
			// so a reword that moved `e.g.` past the first sentence would leave the next step green while
			// exercising the abbreviation skip not at all.
			AllureApi.Step($"Assert '{toolName}' still carries the abbreviation it is tested for", () =>
				description.Should().Contain("e.g. ",
					because: $"'{toolName}' must still carry the example this test exists to protect; a reword that drops it has to fail here rather than silently disarm the assertion below"));

			AllureApi.Step($"Assert '{toolName}' purpose does not stop at the marker", () =>
				entry!.Purpose.TrimEnd('…').TrimEnd().Should().NotEndWith("e.g.",
					because: $"'{toolName}' index purpose '{entry.Purpose}' must carry the example it introduces, not stop at the marker"));
		}
		AllureApi.Step("Assert every advertised purpose is distinct", () =>
			indexResponse.Index!.Select(entry => entry.Purpose).Should().OnlyHaveUniqueItems(
				because: "two tools sharing a byte-identical one-liner are indistinguishable on the only discovery surface a non-resident tool has, and the real server is where that has to hold"));
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract requires the navigation placement decision before create-app")]
	[Description("Verifies over the real MCP transport that the create-app contract carries the precondition and anti-pattern, so an agent reading the contract before its first call learns the placement decision is due beforehand.")]
	public async Task ToolContractGet_Should_Require_NavigationPlacement_Before_ApplicationCreate() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					ApplicationCreateTool.ApplicationCreateToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "create-app should remain discoverable through the executable clio MCP contract catalog");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "the placement requirement must survive the wire, since the contract is what an agent reads before its first create-app call");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("BEFORE this call", StringComparison.Ordinal),
			because: "the ordering is the substance of the requirement, and a live run took the decision only after the app was built");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("get-guidance name=workplaces", StringComparison.Ordinal),
			because: "the contract states the requirement and routes to the guide owning the option set and the write recipes");
		contract.AntiPatterns!.Should().Contain(
			pattern => pattern.Pattern.Contains("THEN ask which workplace", StringComparison.Ordinal),
			because: "the observed failure order must reach the agent as a named anti-pattern");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract settles the create-app template before the call")]
	[Description("Verifies over the real MCP transport that create-app, read together with the tools of the same flow, still says what each template creates and when to use EmptyApp.")]
	public async Task ToolContractGet_Should_Carry_TemplateChoice_For_ApplicationCreate() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					ApplicationCreateTool.ApplicationCreateToolName,
					SchemaSyncTool.ToolName,
					PageSyncTool.ToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(because: "the contracts of the new-app flow are served together");
		ToolContractDefinition contract = response.Tools!
			.Single(tool => tool.Name == ApplicationCreateTool.ApplicationCreateToolName);
		contract.InputSchema.Properties.Single(field => field.Name == "template-code").Description
			.Should().Contain("EmptyApp only the app and its package",
				because: "the template outcomes must survive the wire in whatever form the lookup returns");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("template-code EmptyApp", StringComparison.Ordinal),
			because: "an agent decides the template before its first create-app call");
		contract.AntiPatterns!.Should().Contain(
			pattern => pattern.Pattern.Contains("to get an app without a section", StringComparison.Ordinal),
			because: "creating a section only to delete it must reach the agent as a named anti-pattern");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises check-settings-health bootstrap diagnostics contract")]
	public async Task ToolContractGet_Should_Advertise_Settings_Health_Contract() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					SettingsHealthTool.ToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "check-settings-health should remain discoverable through the executable clio MCP contract catalog");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "status",
			because: "bootstrap diagnostics should expose the health status");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "settings-file-path",
			because: "bootstrap diagnostics should expose the physical settings file path");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "repairs-applied",
			because: "bootstrap diagnostics should expose automatic repairs");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns canonical entity-schema contracts from clio")]
	public async Task ToolContractGet_Should_Return_Canonical_Entity_Schema_Surface() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					SchemaSyncTool.ToolName,
					CreateLookupTool.CreateLookupToolName,
					CreateEntitySchemaTool.CreateEntitySchemaToolName,
					UpdateEntitySchemaTool.UpdateEntitySchemaToolName,
					GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
					GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
					ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the authoritative entity/schema contract surface should be served by clio MCP");
		response.Tools.Should().NotBeNull(
			because: "a successful lookup should return the canonical entity/schema contracts");
		response.Tools!.Select(tool => tool.Name).Should().Equal(
			new[] {
				SchemaSyncTool.ToolName,
				CreateLookupTool.CreateLookupToolName,
				CreateEntitySchemaTool.CreateEntitySchemaToolName,
				UpdateEntitySchemaTool.UpdateEntitySchemaToolName,
				GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
				GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
				ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
			},
			because: "the response should preserve the requested canonical schema tool order");
		response.Tools.Single(tool => tool.Name == SchemaSyncTool.ToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					ApplicationCreateTool.ApplicationCreateToolName,
					SchemaSyncTool.ToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				},
				because: "sync-schemas should advertise the canonical batched schema workflow");
		response.Tools.Single(tool => tool.Name == CreateLookupTool.CreateLookupToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					SchemaSyncTool.ToolName
				},
				because: "create-lookup should advertise sync-schemas as the preferred canonical path");
		response.Tools.Single(tool => tool.Name == CreateEntitySchemaTool.CreateEntitySchemaToolName)
			.PreferredFlow.Tools.Should().Equal(
				new[] {
					SchemaSyncTool.ToolName
				},
				because: "create-entity-schema should advertise sync-schemas as the preferred canonical path");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises the convergent sync-schemas outcome, collision, and Name-or-Id seed contract")]
	[Description("Asserts the live get-tool-contract BuildSchemaSync text advertises the convergent outcome discriminators (created/reconciled/already-satisfied/collision), the collision result shape (collision-info), the seed-data replay-safety contract (a row with neither a Name nor an Id is inserted again), and the optional run-again input (Story 4 contract surface asserted end to end).")]
	public async Task ToolContractGet_Should_Advertise_Convergent_SchemaSync_Contract() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					SchemaSyncTool.ToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the sync-schemas contract must be discoverable through the executable clio MCP catalog");
		ToolContractDefinition contract = response.Tools!.Single(tool => tool.Name == SchemaSyncTool.ToolName);
		contract.Description.Should().Contain("convergent",
			because: "the contract must advertise that create-lookup/create-entity/update-entity are convergent");
		contract.Description.Should().Contain("already-satisfied/reconciled",
			because: "the contract must advertise that already-applied operations replay as already-satisfied/reconciled with no duplicate mutation (AC-03 recovery guidance)");
		contract.Description.Should().Contain("only an explicit `modify` changes a type",
			because: "the short contract, which agents get by default, must say that a create never changes a column's type");
		contract.Description.Should().Contain("`Name`",
			because: "the contract must advertise the seed-data replay-safety rule, which names the Name key");
		contract.Description.Should().Contain("NOT replay-safe",
			because: "the contract must warn that a seed row with neither a Name nor an Id is not replay-safe");
		contract.InputSchema.Properties.Should().Contain(
			field => field.Name == "run-again" && field.Type == "boolean",
			because: "the served contract must list run-again, the argument that applies the same batch again on purpose");
		contract.InputSchema.Required.Should().NotContain("run-again",
			because: "run-again is optional: without it the same batch answers its stored result");
		contract.OutputContract.Fields.Should().Contain(
			field => field.Name == "results"
				&& field.Description.Contains("created", StringComparison.Ordinal)
				&& field.Description.Contains("reconciled", StringComparison.Ordinal)
				&& field.Description.Contains("already-satisfied", StringComparison.Ordinal)
				&& field.Description.Contains("collision", StringComparison.Ordinal)
				&& field.Description.Contains("collision-info", StringComparison.Ordinal),
			because: "the results output field must document the convergent outcome discriminators and the collision-info shape");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns canonical DB-first binding contracts from clio")]
	public async Task ToolContractGet_Should_Return_Canonical_DbFirst_Binding_Surface() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					CreateDataBindingDbTool.CreateDataBindingDbToolName,
					UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName,
					RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName
				},
				// The three together are over the inline budget, so a default lookup shortens the largest.
				["detail"] = ToolContractShortForm.FullDetail
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the DB-first binding contract surface should be discoverable through the MCP server");
		response.Tools.Should().NotBeNull(
			because: "a successful lookup should return the requested DB-first binding contracts");
		response.Tools!.Select(tool => tool.Name).Should().Equal(
			new[] {
				CreateDataBindingDbTool.CreateDataBindingDbToolName,
				UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName,
				RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName
			},
			because: "the response should preserve the requested binding tool order");

		ToolContractDefinition createContract = response.Tools.Single(tool => tool.Name == CreateDataBindingDbTool.CreateDataBindingDbToolName);
		createContract.Description.Should().Contain(
			"every column the binding already stores",
			because: "the canonical DB-first create contract should say a re-save keeps the stored columns");
		createContract.Description.Should().Contain(
			"plus the primary key and the columns the rows reference",
			because: "the canonical DB-first create contract should explain the subset-column projection rule");
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "resolve-only" &&
				field.Description.Contains("writes nothing") &&
				field.Description.Contains("snapshot"),
			because: "a host must learn that resolve-only writes nothing and that its answer can go stale");
		createContract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "rows-resolved" &&
				field.Description.Contains("matched-row") &&
				field.Description.Contains("name-candidate-count"),
			because: "a host reads the decision of every row from this field");
		createContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					SchemaSyncTool.ToolName
				},
				because: "create-data-binding-db should advertise sync-schemas as the canonical batched path");
		createContract.Deprecations.Should().ContainSingle(
			because: "create-data-binding-db should advertise its explicit fallback positioning");
		createContract.Deprecations[0].Message.Should().Contain("seed-rows",
			because: "the fallback guidance should direct callers to inline seed-rows inside sync-schemas");
		createContract.Deprecations[0].Message.Should().Contain("direct SQL",
			because: "the fallback guidance should keep standalone lookup seeding on the MCP surface");
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "rows" &&
				field.Description.Contains("{\"values\":{\"<column>\":<value>}}", StringComparison.Ordinal),
			because: "the canonical contract should describe the required rows[].values wrapper shape");
		createContract.Examples.Should().Contain(example =>
				example.Arguments != null &&
				example.Arguments.ContainsKey("rows") &&
				example.Arguments["rows"] != null &&
				example.Arguments["rows"]!.ToString()!.Contains("In Progress", StringComparison.Ordinal),
			because: "the canonical contract should expose a realistic multi-row lookup seeding example");

		ToolContractDefinition upsertContract = response.Tools.Single(tool => tool.Name == UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName);
		upsertContract.Description.Should().Contain(
			"keeps every stored column plus the primary key and the columns of the upsert payload",
			because: "the canonical DB-first upsert contract should explain which columns the re-save keeps");
		upsertContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					CreateDataBindingDbTool.CreateDataBindingDbToolName,
					UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName
				},
				because: "upsert-data-binding-row-db should advertise the create-then-upsert sequence");
		upsertContract.ErrorContract.Codes.Should().Contain(code => code.Code == "binding-not-found",
			because: "the DB-first upsert contract should advertise the missing-binding failure mode");

		ToolContractDefinition removeContract = response.Tools.Single(tool => tool.Name == RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName);
		removeContract.Description.Should().Contain("re-saved with every column it stores",
			because: "the canonical DB-first remove contract should explain which columns the re-save keeps after deletion");
		removeContract.Description.Should().Contain("package schema data record",
			because: "the DB-first remove contract should document the final-row lifecycle cleanup");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns canonical local binding contracts from clio")]
	public async Task ToolContractGet_Should_Return_Canonical_Local_Binding_Surface() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					CreateDataBindingTool.CreateDataBindingToolName,
					AddDataBindingRowTool.AddDataBindingRowToolName,
					RemoveDataBindingRowTool.RemoveDataBindingRowToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the local binding contract surface should be discoverable through the MCP server");
		response.Tools.Should().NotBeNull(
			because: "a successful lookup should return the requested local binding contracts");
		response.Tools!.Select(tool => tool.Name).Should().Equal(
			new[] {
				CreateDataBindingTool.CreateDataBindingToolName,
				AddDataBindingRowTool.AddDataBindingRowToolName,
				RemoveDataBindingRowTool.RemoveDataBindingRowToolName
			},
			because: "the response should preserve the requested local binding tool order");

		foreach (ToolContractDefinition contract in response.Tools) {
			contract.InputSchema.Properties.Single(field => field.Name == "workspace-path").Description.Should()
				.Contain(".clio/workspaceSettings.json", because: "the MCP contract must identify the workspace root")
				.And.Contain("packages/<package-name>", because: "the contract must explain package resolution");
			contract.Examples.Should().OnlyContain(example => example.Arguments["workspace-path"]!.ToString() == "<workspace-root>",
				because: "serialized local binding examples must not suggest a package directory");
		}

		ToolContractDefinition createContract = response.Tools.Single(tool => tool.Name == CreateDataBindingTool.CreateDataBindingToolName);
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "environment-name" &&
				field.Description.Contains("Required when schema-name is not SysSettings", StringComparison.Ordinal),
			because: "the canonical contract should advertise the runtime-schema environment requirement");
		createContract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "require-environment-name-for-runtime-schema"
				&& validator.Code == "missing-required-parameter"
				&& validator.Required == true
				&& validator.Fields != null
				&& validator.Fields.SequenceEqual(new[] { "schema-name", "environment-name" }),
			because: "the serialized contract should expose the conditional environment requirement for non-template schemas");
		createContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					CreateDataBindingTool.CreateDataBindingToolName,
					AddDataBindingRowTool.AddDataBindingRowToolName
				},
				because: "the local binding contract should advertise the create-then-edit artifact flow");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns canonical required field name for modify-entity-schema-column")]
	public async Task ToolContractGet_Should_Return_Canonical_Required_Field_Name() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the modify-entity-schema-column contract should be readable through the MCP server");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "required",
			because: "the contract should advertise the canonical required field name");
		contract.InputSchema.Properties.Should().NotContain(field => field.Name == "is-required",
			because: "legacy aliases should not be exposed as canonical request fields");
		contract.Examples.SelectMany(example => example.Arguments.Keys).Should().Contain("required",
			because: "the examples should use the canonical required field name");
		contract.Examples.SelectMany(example => example.Arguments.Keys).Should().NotContain("is-required",
			because: "the examples should not teach callers to use the removed legacy alias");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises installed application identity fields for get-app-info")]
	public async Task ToolContractGet_Should_Advertise_Application_Info_Identity_Fields() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the get-app-info contract should be readable through the MCP server");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-id",
			because: "the contract should advertise the installed application identifier");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-name",
			because: "the contract should advertise the installed application display name");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-code",
			because: "the contract should advertise the installed application code");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-version",
			because: "the contract should advertise the installed application version");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "pages",
			because: "the contract should advertise the shared primary-package page summaries");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "schema-name-prefix",
			because: "the contract should advertise the active SchemaNamePrefix so agents know the correct prefix for subsequent schema names");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("tool-contract-get advertises create-entity-business-rule validation, actual response fields, and workflow guidance")]
	public async Task ToolContractGet_Should_Advertise_Entity_Business_Rule_Create_Contract() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["detail"] = ToolContractShortForm.FullDetail,
				["tool-names"] = new[] {
					CreateEntityBusinessRuleTool.BusinessRuleCreateToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the new business-rule mutation tool should be discoverable through tool-contract-get");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Required.Should().Contain(["environment-name", "package-name", "entity-schema-name", "rules"],
			because: "entity-business-rule creation requires environment package entity and rule payload");
		contract.InputSchema.Validators.Should().Contain(validator =>

				validator.Name == "enum" &&
				validator.Field == "rules[*].condition.logicalOperation",
			because: "the contract should advertise the target architecture logicalOperation field");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].condition.conditions[*].comparisonType",
			because: "the contract should advertise the target architecture comparisonType field");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "conditional-field" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression" &&
				validator.Context!.Contains("Omit or null for is-filled-in and is-not-filled-in", StringComparison.Ordinal),
			because: "the contract should advertise the unary-versus-binary rightExpression rule");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "comparison-family" &&
				validator.Field == "rules[*].condition.conditions[*]" &&
				validator.Context!.Contains("date/time left attributes", StringComparison.Ordinal),
			because: "the contract should advertise the numeric and date/time scope of relational comparisons");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "comparison-family" &&
				validator.Code == "unsupported-equality-operands" &&
				validator.Field == "rules[*].condition.conditions[*]" &&
				validator.Context!.Contains("RichText or Image", StringComparison.Ordinal),
			because: "the contract should advertise Creatio's equality limitation for rich text and image columns");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "date-time-constant" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains("timezone suffix", StringComparison.Ordinal),
			because: "the contract should require timezone-aware DateTime and Time constants");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains(ODataReadTool.ToolName, StringComparison.Ordinal),
			because: "the contract should advertise odata-read lookup validation for condition constants");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].actions[*].type",
			because: "the contract should advertise the target architecture action field");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-shape" &&
				validator.Field == "rules[*].actions[*].items[*]" &&
				validator.Context!.Contains("forward reference paths like LookupColumn.SourceColumn", StringComparison.Ordinal),
			because: "the contract should advertise AttributeValue source support for Set values");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-shape" &&
				validator.Field == "rules[*].actions[*].items[*]" &&
				validator.Context!.Contains("direct-field arithmetic expression", StringComparison.Ordinal),
			because: "the real MCP server contract should advertise the simple direct-field formula scope");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-constant" &&
				validator.Field == "rules[*].actions[*].items[*].value.value" &&
				validator.Context!.Contains("GUID string constants for Lookup targets", StringComparison.Ordinal),
			because: "the contract should document typed constant payloads for Set values including lookup targets");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-formula" &&
				validator.Field == "rules[*].actions[*].items[*].value.expression" &&
				validator.Context!.Contains("ExpressionService.svc/Validate", StringComparison.Ordinal),
			because: "the contract should document formula payloads for Set values");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].actions[*].items[*].value.value" &&
				validator.Context!.Contains(ODataReadTool.ToolName, StringComparison.Ordinal),
			because: "the contract should advertise odata-read lookup validation for set-values constants");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].condition.conditions[*].comparisonType" &&
				validator.Context!.Contains("greater-than-or-equal", StringComparison.Ordinal),
			because: "the contract should advertise the full supported comparison set");
		contract.Defaults.Should().BeEmpty(
			because: "the contract should not have defaults after enabled was removed");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "rule-name",
			because: "the generated internal rule name is surfaced through execution logs rather than a dedicated top-level field");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "rule",
			because: "the contract should not advertise a structured rule object that the tool does not return today");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "package-u-id",
			because: "the contract should not advertise package identifiers that are absent from the real tool response");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "entity-schema-u-id",
			because: "the contract should not advertise entity identifiers that are absent from the real tool response");
		contract.OutputContract.Kind.Should().Be("business-rule-batch-result",
			because: "create-entity-business-rules returns the batch result payload");
		contract.OutputContract.SuccessField.Should().BeNull(
			because: "batch result payloads do not include a single success field");
		contract.OutputContract.FailureSignals.Should().Contain("failed > 0",
			because: "contract-driven clients should detect batch failures from the failed count");
		contract.OutputContract.FailureSignals.Should().NotContain("success == false",
			because: "create-entity-business-rules does not emit a single success field");
		contract.PreferredFlow.Tools.Should().Equal(
			[
				ApplicationGetListTool.ApplicationGetListToolName,
				ApplicationGetInfoTool.ApplicationGetInfoToolName,
				ToolContractGetTool.ToolName,
				GuidanceGetTool.ToolName,
				CreateEntityBusinessRuleTool.BusinessRuleCreateToolName
			],
			because: "entity business-rule creation should read the exact contract and guidance before mutation");
		bool hasUnaryExample = contract.Examples.Any(example =>
			string.Equals(example.Summary, "Create a readonly rule when a text field is filled in", StringComparison.Ordinal));
		hasUnaryExample.Should().BeTrue(
			because: "the contract should include a unary example without rightExpression");
		bool hasRelationalExample = contract.Examples.Any(example =>
			string.Equals(example.Summary, "Create a required-field rule when created date is before a cutoff", StringComparison.Ordinal));
		hasRelationalExample.Should().BeTrue(
			because: "the contract should include a relational example for numeric or date/time comparisons");
		bool hasTimezoneAwareTimeExample = contract.Examples.Any(example =>
			string.Equals(example.Summary, "Create a readonly rule when reminder time is after a timezone-aware cutoff", StringComparison.Ordinal));
		hasTimezoneAwareTimeExample.Should().BeTrue(
			because: "the contract should include a timezone-aware Time example for agent callers");
		bool hasSetValuesExample = contract.Examples.Any(example =>
			string.Equals(example.Summary, "Create a Set values rule with text number boolean Date DateTime and Time constants",
				StringComparison.Ordinal));
		hasSetValuesExample.Should().BeTrue(
			because: "the contract should include a Set values example for constant assignments across supported target families");
		bool hasSetValuesAttributeExample = contract.Examples.Any(example =>
			string.Equals(example.Summary, "Create a Set values rule from a forward reference attribute",
				StringComparison.Ordinal));
		hasSetValuesAttributeExample.Should().BeTrue(
			because: "the contract should include a Set values example for AttributeValue source assignments");
	}

	[Test]
	[Description("Advertises create-page-business-rule validation and workflow guidance through the real MCP server.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("tool-contract-get advertises create-page-business-rule validation and workflow guidance")]
	public async Task ToolContractGet_Should_Advertise_Page_Business_Rule_Create_Contract() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					CreatePageBusinessRuleTool.BusinessRuleCreateToolName
				}
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the page business-rule mutation tool should be discoverable through tool-contract-get");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Required.Should().Contain(["environment-name", "package-name", "rules"],
			because: "page-business-rule creation requires environment package and rule payload");
		contract.InputSchema.Required.Should().NotContain("page-schema-name",
			because: "the page schema may arrive under the accepted 'schema-name' alias, so a client validating against the advertised schema must not reject that call");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].actions[*].type" &&
				validator.Context!.Contains("hide-element", StringComparison.Ordinal) &&
				validator.Context.Contains("show-element", StringComparison.Ordinal) &&
				validator.Context.Contains("make-editable", StringComparison.Ordinal) &&
				validator.Context.Contains("make-read-only", StringComparison.Ordinal) &&
				validator.Context.Contains("make-required", StringComparison.Ordinal) &&
				validator.Context.Contains("make-optional", StringComparison.Ordinal),
			because: "the contract should advertise page-only action values");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "page-element" &&
				validator.Field == "rules[*].actions[*].items" &&
				validator.Context!.Contains("recursive get-page bundle.viewConfig", StringComparison.Ordinal),
			because: "the contract should point callers to recursive page element discovery");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains(ODataReadTool.ToolName, StringComparison.Ordinal),
			because: "the page contract should advertise odata-read lookup validation for condition constants");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "page-attribute" &&
				validator.Field == "rules[*].condition.conditions[*].leftExpression.path" &&
				validator.Context!.Contains("'$RentalStep' gives 'RentalStep'", StringComparison.Ordinal) &&
				validator.Context.Contains("'<StepperName>_ActiveStep' when activeStep is unbound or a constant step name", StringComparison.Ordinal) &&
				validator.Context.Contains("a '.' in the stepper name becomes '_'", StringComparison.Ordinal) &&
				validator.Context.Contains("any other activeStep binding", StringComparison.Ordinal),
			because: "the contract should name both stepper active-step forms, the bound attribute and the generated name with dots in the stepper name turned into underscores");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "page-attribute" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.path" &&
				validator.Context!.Contains("its bound attribute or '<StepperName>_ActiveStep'", StringComparison.Ordinal) &&
				validator.Context.Contains("a '.' in the stepper name becoming '_'", StringComparison.Ordinal),
			because: "the right-side path accepts the same stepper active-step forms, including the dot-to-underscore rule");
		contract.PreferredFlow.Tools.Should().Equal(
			[
				PageListTool.ToolName,
				PageGetTool.ToolName,
				ToolContractGetTool.ToolName,
				GuidanceGetTool.ToolName,
				CreatePageBusinessRuleTool.BusinessRuleCreateToolName
			],
			because: "page business-rule creation should inspect the page and read guidance plus the exact contract before mutation");
		contract.OutputContract.Kind.Should().Be("business-rule-batch-result",
			because: "create-page-business-rules returns the batch result payload");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises page discovery selectors and raw body semantics")]
	public async Task ToolContractGet_Should_Advertise_Page_List_And_Page_Get_Metadata() {
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName
				}
			});

		response.Success.Should().BeTrue(
			because: "page discovery and inspection contracts should be readable through the MCP server");
		ToolContractDefinition pageListContract = response.Tools!.Single(tool => tool.Name == PageListTool.ToolName);
		pageListContract.InputSchema.Properties.Should().Contain(field => field.Name == "code",
			because: "list-pages should advertise code as a first-class selector");
		pageListContract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "code"
				&& alias.Alias == "app-code"
				&& alias.Status == "rejected",
			because: "list-pages should advertise the legacy app-code selector as rejected");
		pageListContract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "pages" &&
				field.Description.Contains("schema-name", StringComparison.Ordinal),
			because: "list-pages should describe page discovery items through schema-name");
		pageListContract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
				PageListTool.ToolName,
				PageGetTool.ToolName,
				PageUpdateTool.ToolName,
				PageGetTool.ToolName
			}),
			because: "list-pages should advertise a single update-page fallback sequence after discovery");
		ToolContractDefinition pageGetContract = response.Tools!.Single(tool => tool.Name == PageGetTool.ToolName);
		pageGetContract.Description.Should().Contain("page-modification",
			because: "get-page should route planned body edits to the general page modification guide through get-tool-contract");
		pageGetContract.Description.Should().NotContain("page-schema-resources",
			because: "get-page should avoid surfacing localizable-string leaf guidance directly in the broad contract description");
		pageGetContract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "files" &&
				field.Description.Contains("bodyFile", StringComparison.Ordinal),
			because: "get-page materializes the editable JavaScript source on disk, so the contract must advertise files.bodyFile");
		// Issue #1185: the default get-page envelope carries no raw property. Only the exact layer read (ENG-109662)
		// returns one, and its contract entry must say so.
		pageGetContract.OutputContract.Fields.Where(field => field.Name == "raw").Should().OnlyContain(
			field => field.Description.Contains("Exact layer read", StringComparison.Ordinal),
			because: "the default get-page MCP envelope carries no raw property (issue #1185); only the exact layer read documents one");
		pageGetContract.OutputContract.Fields.Should().NotContain(field => field.Name == "bundle",
			because: "the successful get-page MCP envelope writes the bundle to disk instead of inlining it (issue #1185)");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns structured unknown tool suggestions")]
	public async Task ToolContractGet_Should_Return_Structured_Unknown_Tool_Suggestions() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { "update-pgae" }
			});

		// Assert
		response.Success.Should().BeFalse(
			because: "a misspelled tool name should fail contract lookup");
		response.Error.Should().NotBeNull(
			because: "the MCP tool should return a structured error envelope for unknown names");
		response.Error!.Code.Should().Be("tool-not-found",
			because: "unknown tool names should map to the tool-not-found error code");
		response.Error.Suggestions.Should().Contain(PageUpdateTool.ToolName,
			because: "the error should suggest the closest matching registered tool name");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns field-level validation errors for blank tool names")]
	public async Task ToolContractGet_Should_Return_Field_Level_Validation_Error() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { " " }
			});

		// Assert
		response.Success.Should().BeFalse(
			because: "blank tool names are invalid input");
		response.Error.Should().NotBeNull(
			because: "the MCP tool should return a structured validation error");
		response.Error!.Code.Should().Be("missing-required-parameter",
			because: "blank tool names should be treated as missing required values");
		response.Error.FieldErrors.Should().ContainSingle(
			because: "the validation error should identify the exact offending entry");
		response.Error.FieldErrors![0].Field.Should().Be("tool-names[0]",
			because: "the field path should point to the blank element inside tool-names");
	}

	[Test]
	[Description("Returns the get-schema-name-prefix contract through the live MCP server with the correct required input and response field shape.")]
	public async Task ToolContractGet_Should_Return_GetSchemaNamePrefix_Contract() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { SchemaNamePrefixTool.GetSchemaNamePrefixToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "get-schema-name-prefix is a registered clio MCP tool and its contract should be discoverable through get-tool-contract");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Required.Should().Contain("environment-name",
			because: "get-schema-name-prefix requires the target environment to resolve the active SchemaNamePrefix setting");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "schema-name-prefix",
			because: "the contract should advertise the schema-name-prefix field so callers know how to read the returned prefix");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "success",
			because: "the contract should advertise the success field so callers can detect read failures structurally");
		contract.Examples.Should().NotBeEmpty(
			because: "the contract should include at least one example showing the minimal required input shape");
	}

	[Test]
	[Description("Returns the compact discovery index when get-tool-contract is called without any args — the no-args call is the documented lazy-surface discovery entrypoint, not a binding failure.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract returns the compact index when called without args")]
	public async Task ToolContractGet_Should_Return_Compact_Index_When_Args_Wrapper_Is_Missing() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?>(),
			context.CancellationTokenSource.Token);

		// Assert
		// On the lazy tool surface a no-args get-tool-contract call is the documented compact-index
		// discovery call (every args field is optional), so omitting the args wrapper must SUCCEED with
		// the index payload — the historical binding-failure expectation is stale.
		callResult.IsError.Should().NotBeTrue(
			because: "a no-args get-tool-contract call is the documented compact-index discovery call and must not fail at the binding layer");
		ToolContractGetResponse response =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
		response.Success.Should().BeTrue(
			because: "the no-args discovery call should report structured success");
		response.ToolIndex.Should().NotBeNullOrEmpty(
			because: "the no-args discovery call should return the non-empty compact index of all clio MCP tools");
	}

	[Test]
	[Description("Returns a top-level MCP invocation error when get-tool-contract receives args in an invalid transport shape.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract rejects calls with args of the wrong type")]
	public async Task ToolContractGet_Should_Return_Invocation_Error_When_Args_Has_Invalid_Type() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = "invalid"
			},
			context.CancellationTokenSource.Token);

		// Assert
		AssertInvocationFailure(callResult,
			because: "MCP argument binding should reject transport envelopes whose args payload cannot bind to ToolContractGetArgs");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises the compile-creatio proceed/postpone confirmation precondition")]
	[Description("ENG-93157: the real MCP server must serve the compile-creatio contract with a precondition requiring the user was warned and confirmed proceed-or-postpone before compiling (and that a repeated request is not standing consent), so the new consent invariant is verified end to end, not only in unit/guidance tests.")]
	public async Task ToolContractGet_Should_Advertise_CompileCreatio_Confirmation_Precondition() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { CompileCreatioTool.CompileCreatioToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the compile-creatio contract must be discoverable through the executable clio MCP catalog");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.Name.Should().Be(CompileCreatioTool.CompileCreatioToolName);
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "the live contract must spell out when compilation is allowed");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("postpone", StringComparison.Ordinal)
				&& precondition.Contains("standing consent", StringComparison.Ordinal),
			because: "the real MCP server must advertise the ENG-93157 proceed/postpone confirmation invariant, including that a repeated request is not standing consent");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract serves compile-creatio's process-name argument")]
	[Description("compile-creatio is long-tail, so an agent learns its arguments from the served contract: the process-name mode - the compile a script task saved by create/modify-business-process needs - must be in it, with an example.")]
	public async Task ToolContractGet_Should_Serve_CompileCreatio_ProcessName() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { CompileCreatioTool.CompileCreatioToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the compile-creatio contract must be discoverable through the executable clio MCP catalog");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "process-name",
			because: "the served contract is where an agent finds the process compile");
		contract.Examples.Should().Contain(example => example.Arguments.ContainsKey("process-name"),
			because: "an example keeps an agent from reaching for package-name instead");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises that a package compile fails on a C# compile error")]
	[AllureDescription("Issues #1632/#1633: the real MCP server must serve the compile-creatio contract saying that a package compile waits for the finished build and fails with the CSxxxx compiler diagnostics, so an agent does not treat a package compile's success as unverified any more - and does not treat a failure as a transport glitch to retry.")]
	[Description("The served compile-creatio contract says a package compile waits for the finished build and fails with CSxxxx diagnostics on a compile error.")]
	public async Task ToolContractGet_Should_Advertise_PackageCompile_Fails_On_Compile_Error() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { CompileCreatioTool.CompileCreatioToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the compile-creatio contract must be discoverable through the executable clio MCP catalog");
		response.Tools!.Single().InputSchema.Properties.Should().Contain(field =>
				field.Name == "package-name"
				&& field.Description.Contains("waits for the finished build", StringComparison.Ordinal)
				&& field.Description.Contains("CSxxxx", StringComparison.Ordinal),
			because: "the live contract must tell the agent that a package compile's result is the finished build's verdict, with compiler diagnostics on failure");
	}

	[Test]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract advertises that a business process's NeedInstall is not a compile trigger")]
	[Description("ENG-95706: the real MCP server must serve the compile-creatio contract with a create-business-process anti-pattern (a process is interpreted; NeedInstall=true is not a compile trigger; compile only for a Script Task) and a matching Script-Task carve-out precondition, so the steering that stops an agent forcing a full compile off a process's NeedInstall flag is verified end to end, not only in unit tests.")]
	public async Task ToolContractGet_Should_Advertise_ProcessNeedInstall_Is_Not_A_Compile_Trigger() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { CompileCreatioTool.CompileCreatioToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "the compile-creatio contract must be discoverable through the executable clio MCP catalog");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.Name.Should().Be(CompileCreatioTool.CompileCreatioToolName);
		contract.AntiPatterns.Should().NotBeNullOrEmpty(
			because: "the live contract enumerates unnecessary-compile anti-patterns");
		contract.AntiPatterns!.Should().Contain(
			antiPattern => antiPattern.Pattern.Contains(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool.CreateBusinessProcessToolName, StringComparison.Ordinal)
				&& antiPattern.Why.Contains("NeedInstall", StringComparison.Ordinal)
				&& antiPattern.Why.Contains("Script Task", StringComparison.Ordinal),
			because: "the real MCP server must advertise the ENG-95706 anti-pattern naming NeedInstall as a false compile trigger and Script Task as the only case that needs a compile");
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "the live contract must spell out when compilation is allowed");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool.CreateBusinessProcessToolName, StringComparison.Ordinal)
				&& precondition.Contains("Script Task", StringComparison.Ordinal),
			because: "the live contract must keep the Script-Task carve-out explicit so the process precondition never reads as a blanket 'never compile after a process' prohibition");
	}

	[Test]
	[Description("The live get-request-info contract describes baseParameters as producer-defined metadata without hard-coding a BaseRequest field list.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract keeps request base parameters producer-driven")]
	[AllureDescription("Requests the get-request-info contract from the live MCP server and verifies its baseParameters description follows the producer catalog rather than naming a fixed BaseRequest field set.")]
	public async Task ToolContractGet_Should_Keep_Request_BaseParameters_Producer_Driven_When_Contract_Is_Requested() {
		// Arrange
		await using var context = AllureApi.Step(
			"Arrange a real MCP server session",
			() => Arrange(TimeSpan.FromMinutes(3)));

		// Act
		ToolContractGetResponse response = await AllureApi.Step(
			"Act by requesting the get-request-info contract",
			async () => await CallAsync(
				context.Session,
				context.CancellationTokenSource.Token,
				new Dictionary<string, object?> {
					["tool-names"] = new[] { RequestInfoTool.ToolName }
				}));

		// Assert
		AllureApi.Step("Assert the contract request succeeded", () =>
			response.Success.Should().BeTrue(
				because: "the live MCP server should expose the curated get-request-info contract"));
		ToolContractDefinition contract = AllureApi.Step(
			"Assert the requested contract is returned",
			() => {
				response.Tools.Should().ContainSingle(
					because: "only get-request-info was requested");
				return response.Tools!.Single();
			});
		ToolContractField baseParameters = AllureApi.Step(
			"Assert the baseParameters output field is present",
			() => contract.OutputContract.Fields.Single(field => field.Name == "baseParameters"));
		AllureApi.Step("Assert the baseParameters description is producer-driven", () =>
			baseParameters.Description.Should().Contain("Current BaseRequest fields and producer metadata",
				because: "the live contract must describe a producer-driven field surface instead of a fixed list"));
		AllureApi.Step("Assert the baseParameters description explains deprecation metadata", () =>
			baseParameters.Description.Should().Contain("deprecated/deprecationReason",
				because: "the live contract must tell agents to honor producer deprecation metadata"));
		AllureApi.Step("Assert the baseParameters description requires honoring deprecations", () =>
			baseParameters.Description.Should().Contain("honor that guidance",
				because: "the live contract must turn producer deprecation metadata into an agent action"));
		AllureApi.Step("Assert the baseParameters description forbids authoring platform fields", () =>
			baseParameters.Description.Should().Contain("must NEVER be passed via params",
				because: "producer-owned BaseRequest fields are not authorable request parameters"));
		AllureApi.Step("Assert the baseParameters description omits known producer field names", () =>
			baseParameters.Description.Should().NotContainAny(["$context", "scopes", "$initialEvent"],
				because: "the served contract must not restore a fixed list of producer fields"));
	}

	[Test]
	[Description("Verifies the live registry-derived contracts of the page/addon long-tail tools advertise no connection field as required and state the environment-name OR uri/login/password alternative instead (issue #965).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract stops demanding every connection field at once")]
	[AllureDescription("Starts the real clio MCP server without a Creatio environment, requests the contracts of list-page-templates, create-page, get-related-page-addon, create-related-page-addon, get-entity-connections and update-entity-connections, and verifies each one advertises only its genuine inputs as required while carrying the connection any-of.")]
	public async Task ToolContractGet_ShouldNotRequireConnectionFields_ForPageAndAddonTools() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string[] connectionFields = ["environment-name", "uri", "login", "password"];
		Dictionary<string, string[]> expectedRequired = new() {
			[PageTemplatesListTool.ToolName] = [],
			[PageCreateTool.ToolName] = ["schema-name", "template", "package-name"],
			[GetRelatedPageAddonTool.ToolName] = ["entity-schema-name", "package-name"],
			[CreateRelatedPageAddonTool.ToolName] = ["entity-schema-name", "package-name", "pages"],
			[GetEntityConnectionsTool.ToolName] = ["entity-schema-name", "package-name"],
			[UpdateEntityConnectionsTool.ToolName] = ["entity-schema-name", "package-name", "connections"]
		};

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = expectedRequired.Keys.ToArray()
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "each of these long-tail tools must expose a registry-derived contract");
		foreach ((string toolName, string[] required) in expectedRequired) {
			ToolContractDefinition contract = response.Tools!.Single(definition => definition.Name == toolName);
			(contract.InputSchema.Required ?? []).Should().BeEquivalentTo(required,
				because: $"'{toolName}' accepts an environment-name-only payload, so its live contract must " +
					"advertise only the inputs it genuinely cannot run without");
			(contract.InputSchema.Required ?? []).Should().NotContain(connectionFields,
				because: $"a strict client validating '{toolName}' against this contract would otherwise refuse " +
					"to send the very payload the tool documentation advertises");
			contract.InputSchema.AnyOf.Should().BeEquivalentTo(
				new[] { new[] { "environment-name" }, new[] { "uri", "login", "password" } },
				because: $"'{toolName}' must still tell the caller HOW to connect now that no single connection " +
					"field is mandatory");
		}
	}

	[Test]
	[Description("Verifies the live contract of get-entity-schema-properties no longer demands package-name, so an agent planning from get-tool-contract can reach the merged all-packages column view its own description recommends (issue #965).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract agrees with the emitted schema on optional package-name")]
	[AllureDescription("Starts the real clio MCP server and requests the curated contract of get-entity-schema-properties, verifying package-name is advertised but not required — the exact disagreement with tools/list that issue #965 reports.")]
	public async Task ToolContractGet_ShouldNotRequirePackageName_ForGetEntitySchemaProperties() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "get-entity-schema-properties has a curated contract and must resolve");
		ToolContractDefinition contract = response.Tools!.Single();
		(contract.InputSchema.Required ?? []).Should().BeEquivalentTo(
			["environment-name", "schema-name"],
			because: "supplying package-name switches the tool to a single package layer and reports zero own " +
				"columns, so the contract must not force it on every caller");
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain("package-name",
			because: "the single-package-layer read stays available, it is simply no longer mandatory");
	}

	[Test]
	[Description("Verifies the live registry-derived contract of reg-web-app carries no connection any-of, because there uri is the application being registered and a credential-only payload is rejected with exit code 1 (issue #965, PR #1396 review).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract does not offer reg-web-app a credential-only branch")]
	[AllureDescription("Starts the real clio MCP server and requests the registry-derived contract of reg-web-app, verifying it advertises environment-name and uri without claiming the two are alternatives.")]
	public async Task ToolContractGet_ShouldOmitConnectionAlternative_ForRegWebApp() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(
			context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { "reg-web-app" }
			});

		// Assert
		response.Success.Should().BeTrue(
			because: "reg-web-app is a registered tool and must expose a registry-derived contract");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Properties.Select(field => field.Name)
			.Should().Contain(["environment-name", "uri"],
				because: "this is the control case precisely BECAUSE it advertises both names the any-of " +
					"heuristic keys on");
		contract.InputSchema.AnyOf.Should().BeNull(
			because: "a uri/login/password payload with no environment-name, active-environment or " +
				"add-from-iis is refused by the tool itself, so advertising it as a complete alternative " +
				"would send an agent into a guaranteed failure with credentials attached");
	}

	[Test]
	[Description("Advertises the validate-page body-file alternative and its local-stdio boundary through the real MCP server.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(PageValidateTool.ToolName)]
	[AllureName("get-tool-contract advertises validate-page body-file")]
	[AllureDescription("Requests the validate-page contract over a real stdio MCP session and verifies body-file is an alternative input tied to get-page files.bodyFile and unavailable over mcp-http.")]
	public async Task GetToolContracts_ShouldAdvertiseValidatePageBodyFile_WhenRequested() {
		// Arrange
		await using var context = await AllureApi.Step(
			"Arrange a real stdio MCP server session",
			() => Task.FromResult(Arrange(TimeSpan.FromMinutes(3))));

		// Act
		ToolContractGetResponse response = await AllureApi.Step(
			"Request the validate-page tool contract",
			async () => await CallAsync(
				context.Session,
				context.CancellationTokenSource.Token,
				new Dictionary<string, object?> {
					["tool-names"] = new[] { PageValidateTool.ToolName }
				}));

		// Assert
		AllureApi.Step("Assert contract lookup succeeded", () => response.Success.Should().BeTrue(
			because: "validate-page must be discoverable through the executable MCP contract catalog"));
		ToolContractDefinition contract = AllureApi.Step(
			"Assert only validate-page was returned",
			() => {
				response.Tools.Should().ContainSingle(
					because: "only validate-page was requested");
				return response.Tools!.Single();
			});
		AllureApi.Step("Assert neither alternative is unconditionally required", () =>
			contract.InputSchema.Required.Should().BeEmpty(
				because: "body and body-file are alternatives"));
		AllureApi.Step("Assert the one-of input rule", () =>
			contract.InputSchema.AnyOf.Should().BeEquivalentTo(
				[new[] { "body" }, new[] { "body-file" }],
				because: "the live contract must match runtime alternative-input validation"));
		ToolContractField bodyFile = AllureApi.Step(
			"Assert body-file is present",
			() => contract.InputSchema.Properties.Single(field => field.Name == "body-file"));
		AllureApi.Step("Assert the get-page handoff is named", () =>
			bodyFile.Description.Should().Contain("files.bodyFile",
				because: "callers should pass the exact path returned by get-page"));
		AllureApi.Step("Assert the transport boundary is named", () =>
			bodyFile.Description.Should().Contain("Over mcp-http only when the host was started with --allow-host-files",
				because: "remote callers must not mistake body-file for a server-side arbitrary-file API"));
		AllureApi.Step("Assert a body-file example is included", () =>
			contract.Examples.Should().Contain(example => example.Arguments.ContainsKey("body-file"),
				because: "the live contract should demonstrate the file handoff"));
	}

	[Test]
	[Description("Over the real stdio server, the SHORT odata-read contract still shows the shape of its filters field: the cut field description carries one compact example from the contract, so a caller that reads only detail=short does not have to guess the all/any group of {field, op, value} conditions.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(ODataReadTool.ToolName)]
	[AllureName("get-tool-contract detail=short keeps one example on a cut object field")]
	public async Task GetToolContracts_ShouldKeepTheFiltersExample_WhenODataReadIsReadShort() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { ODataReadTool.ToolName },
				["detail"] = ToolContractShortForm.ShortDetail
			});
		ToolContractDefinition contract = response.Tools!.Single();
		ToolContractField filters = contract.InputSchema.Properties.Single(field => field.Name == "filters");

		// Assert
		AllureApi.Step("Assert the contract is the short form", () =>
			contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
				because: "the case is about what a caller sees when it asks for the short contract"));
		AllureApi.Step("Assert the cut filters field shows its shape and operators", () => {
			filters.Description.Should().Contain("op?: eq|ne|gt|ge|lt|le|contains|startswith|endswith (default eq)",
				because: "the first sentence the short form keeps names every operator the filter accepts");
			filters.Description.Should().Contain(
				"Example: {\"all\":[{\"field\":\"Account/Id\",\"op\":\"eq\",\"value\":\"8ecab4a1-0ca3-4515-9399-efe0a19390bd\"}]}",
				because: "the field's own example is the shape of a structured filter in one line");
		});
	}

	[Test]
	[Description("Over the real stdio server, the DEFAULT lookup of create-business-process - a 34 KB contract in full - comes back in its short form, inside the inline reply budget, marked short and sized, and detail=full still returns it complete (ENG-100154).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract fits a large contract inline and keeps the full form one flag away")]
	public async Task GetToolContracts_ShouldReturnTheShortForm_ByDefault_AndTheFullFormOnRequest() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		const string toolName = "create-business-process";

		// Act
		CallToolResult shortResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["tool-names"] = new[] { toolName } }
			},
			context.CancellationTokenSource.Token);
		ToolContractGetResponse full = await CallAsync(context.Session, context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { toolName },
				["detail"] = ToolContractShortForm.FullDetail
			});
		string shortText = string.Concat((shortResult.Content ?? []).OfType<TextContentBlock>().Select(block => block.Text));
		ToolContractDefinition shortContract =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(shortResult).Tools!.Single();
		ToolContractDefinition fullContract = full.Tools!.Single();

		// Assert
		AllureApi.Step("Assert the default reply fits inline", () =>
			System.Text.Encoding.UTF8.GetByteCount(shortText).Should().BeLessThanOrEqualTo(
				ToolContractShortForm.InlineReplyBudgetBytes,
				because: "the reply the agent receives is what an agent CLI decides to show inline or spill to a file"));
		AllureApi.Step("Assert the default contract is marked short", () =>
			shortContract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
				because: "a short contract must say so over the wire, or its omissions read as absences"));
		AllureApi.Step("Assert the short form keeps the call-time contract", () =>
			shortContract.InputSchema.Required.Should().Contain("descriptor",
				because: "the required list survives shortening"));
		AllureApi.Step("Assert the full form is one flag away", () =>
			fullContract.Detail.Should().BeNull(because: "detail=full returns the complete contract, unmarked"));
		AllureApi.Step("Assert the full description is the one the short form stands in for", () =>
			fullContract.Description.Length.Should().BeGreaterThan(shortContract.Description.Length * 5,
				because: "the short form leaves out the reference detail of the description"));
		AllureApi.Step("Assert the advertised size is the real one", () =>
			shortContract.FullContractBytes.Should().Be(ToolContractShortForm.MeasureBytes(fullContract),
				because: "full-contract-bytes tells the caller what detail=full will cost before it asks, so it must "
					+ "be the size of the contract detail=full actually returns"));
		AllureApi.Step("Assert the short form keeps the confirmation duty", () =>
			shortContract.Description.Should().Contain("get an explicit yes",
				because: "the short form over the wire must carry the duty the full form states"));
	}

	[Test]
	[Description("Over the real stdio server, the request measured in the CAADT transcripts - seven process-designer contracts in one call - is answered inline, within 19 000 bytes of result text, with every requested contract present (ENG-100154, ENG-102797).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract fits seven process-designer contracts in one inline reply")]
	public async Task GetToolContracts_ShouldFitSevenProcessDesignerContracts_InOneInlineReply() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string[] processTools = [
			"create-business-process", "modify-business-process", "describe-business-process",
			"validate-process-graph", "list-user-tasks", "modify-business-process-as-new-version",
			"set-active-business-process-version"
		];

		// Act
		CallToolResult result = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["tool-names"] = processTools }
			},
			context.CancellationTokenSource.Token);
		string text = string.Concat((result.Content ?? []).OfType<TextContentBlock>().Select(block => block.Text));
		ToolContractGetResponse response = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(result);

		// Assert
		AllureApi.Step("Assert every requested contract is returned", () =>
			response.Tools!.Select(contract => contract.Name).Should().BeEquivalentTo(processTools,
				because: "fitting shortens contracts, it never drops one"));
		// The result TEXT as clio writes it is what an agent CLI shows inline or spills, so it is held to the
		// 19 000-byte inline limit the CAADT release gate is budgeted against (Copilot CLI inlined up to ~19.8 KB
		// in release build 16156272 and the ENG-99970 A/B), not to InlineReplyBudgetBytes: Fit measures with the
		// default encoder, which overstates this text by about 1 KB and keeps fitting conservative. The short
		// create- and modify-business-process call shapes (ENG-102797) spend that difference;
		// ToolContractPayloadBudgetTests pins what it costs.
		AllureApi.Step("Assert the reply fits inline", () =>
			System.Text.Encoding.UTF8.GetByteCount(text).Should().BeLessThanOrEqualTo(19_000,
				because: "this request answered with well over 100 KB before ENG-100154"));
	}

	[Test]
	[Description("Over the real stdio server, the default lookup of create-business-process and modify-business-process returns both short, and each short contract carries its call shape - the descriptor fields and element blocks, the operations - whole, so building the call needs no detail=full read (ENG-102797).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
	[AllureTag(ModifyBusinessProcessTool.ModifyBusinessProcessToolName)]
	[AllureName("get-tool-contract short process write contracts carry their call shape")]
	public async Task GetToolContracts_ShouldCarryTheCallShape_InTheShortProcessWriteContracts() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string[] processWriteTools = [
			CreateBusinessProcessTool.CreateBusinessProcessToolName,
			ModifyBusinessProcessTool.ModifyBusinessProcessToolName
		];

		// Act
		ToolContractGetResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token,
			new Dictionary<string, object?> { ["tool-names"] = processWriteTools });

		// Assert
		AllureApi.Step("Assert both contracts are returned", () =>
			response.Tools!.Select(contract => contract.Name).Should().BeEquivalentTo(processWriteTools,
				because: "fitting shortens contracts, it never drops one"));
		foreach (ToolContractDefinition contract in response.Tools!) {
			AllureApi.Step($"Assert {contract.Name} is short and carries its call shape", () => {
				contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
					because: "anti-vacuity: the shape rides on the short form, and these contracts are 33 KB in full");
				contract.Description.Should().Contain(ToolContractShortForm.CallShapes[contract.Name],
					because: "the shape must survive the real wire path whole, not only the in-process catalog");
			});
		}
	}

	[Test]
	[Description("Over the real stdio server, the default lookup of create-business-process - its short form - says the sentence the process-data-source-filters guide quotes as its gate for values, so an agent that never asks for detail=full builds several lookup records of one column as ONE condition (ENG-105557).")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
	[AllureName("get-tool-contract short create-business-process says the values gate sentence")]
	[AllureDescription("Requests the create-business-process contract with no detail, verifies the reply is the short form, and verifies its description contains \"any of several lookup records is ONE condition with values\" word for word.")]
	public async Task GetToolContracts_ShouldSayTheValuesGateSentence_InTheShortCreateContract() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync(context.Session, context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] { CreateBusinessProcessTool.CreateBusinessProcessToolName }
			});
		ToolContractDefinition contract = response.Tools!.Single();

		// Assert
		AllureApi.Step("Assert the default contract is the short form", () =>
			contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
				because: "anti-vacuity: the sentence has to reach the form agents read by default"));
		AllureApi.Step("Assert the short form says the gate sentence word for word", () =>
			contract.Description.Should().Contain("any of several lookup records is ONE condition with values",
				because: "the process-data-source-filters guide uses values only when the contract says these words"));
	}

	[Test]
	[Description("Serves the curated contracts of the four *-to-file tools through the real MCP server, and each of them requires output-file.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(ExecuteEsqToFileTool.ToolName)]
	[AllureTag(ComponentInfoToFileTool.ToolName)]
	[AllureTag(RequestInfoToFileTool.ToolName)]
	[AllureTag(ListEntityClientSchemasToFileTool.ToolName)]
	[AllureName("get-tool-contract serves the *-to-file contracts with output-file required")]
	[AllureDescription("Requests the contracts of execute-esq-to-file, get-component-info-to-file, get-request-info-to-file and list-entity-client-schemas-to-file in one call and verifies all four are returned and each lists output-file among its required inputs.")]
	public async Task ToolContractGet_ShouldRequireOutputFile_ForToFileTools() {
		// Arrange
		string[] toFileTools = [
			ExecuteEsqToFileTool.ToolName,
			ComponentInfoToFileTool.ToolName,
			RequestInfoToFileTool.ToolName,
			ListEntityClientSchemasToFileTool.ToolName
		];
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await AllureApi.Step(
			"Request the four *-to-file contracts",
			async () => await CallAsync(
				context.Session,
				context.CancellationTokenSource.Token,
				new Dictionary<string, object?> {
					["tool-names"] = toFileTools
				}));

		// Assert
		AllureApi.Step("Assert contract lookup succeeded", () => response.Success.Should().BeTrue(
			because: "every *-to-file tool has a curated contract and must resolve"));
		AllureApi.Step("Assert all four contracts are returned", () =>
			response.Tools!.Select(contract => contract.Name).Should().BeEquivalentTo(toFileTools,
				because: "one contract is returned per requested tool"));
		foreach (ToolContractDefinition contract in response.Tools!) {
			AllureApi.Step($"Assert {contract.Name} requires output-file", () =>
				(contract.InputSchema.Required ?? []).Should().Contain("output-file",
					because: $"{contract.Name} writes its result to a caller-named file, so the file path is mandatory"));
		}
	}

	[Test]
	[Description("Serves update-page and get-page contracts that advertise the optional boolean include-operations input, with update-page stating that it applies only with verify=true.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureTag(PageGetTool.ToolName)]
	[AllureName("get-tool-contract advertises include-operations on update-page and get-page")]
	[AllureDescription("Requests the update-page and get-page contracts over a real stdio MCP session and verifies each lists include-operations as an optional boolean field that swaps the operation list for per-type counts, and that the update-page field is tied to verify=true.")]
	public async Task ToolContractGet_ShouldAdvertiseIncludeOperations_ForUpdatePageAndGetPage() {
		// Arrange
		const string includeOperations = "include-operations";
		await using var context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await AllureApi.Step(
			"Request the update-page and get-page contracts",
			async () => await CallAsync(
				context.Session,
				context.CancellationTokenSource.Token,
				new Dictionary<string, object?> {
					["tool-names"] = new[] { PageUpdateTool.ToolName, PageGetTool.ToolName },
					// update-page is over the inline budget alone, so its default read is short and cuts field text.
					["detail"] = ToolContractShortForm.FullDetail
				}));

		// Assert
		AllureApi.Step("Assert contract lookup succeeded", () => response.Success.Should().BeTrue(
			because: "update-page and get-page have curated contracts and must resolve"));
		foreach (string toolName in new[] { PageUpdateTool.ToolName, PageGetTool.ToolName }) {
			ToolContractDefinition contract = AllureApi.Step($"Assert the {toolName} contract is returned", () =>
				response.Tools.Should().ContainSingle(definition => definition.Name == toolName,
					because: "one contract is returned per requested tool").Which);
			ToolContractField field = AllureApi.Step($"Assert {toolName} advertises include-operations", () =>
				contract.InputSchema.Properties.Should().ContainSingle(item => item.Name == includeOperations,
					because: "callers plan the argument from the served contract").Which);
			AllureApi.Step($"Assert {toolName} include-operations is boolean", () =>
				field.Type.Should().Be("boolean",
					because: "include-operations switches between the operation list and the per-type counts"));
			AllureApi.Step($"Assert {toolName} include-operations is optional", () =>
				(contract.InputSchema.Required ?? []).Should().NotContain(includeOperations,
					because: "the argument has a default, so omitting it is always valid"));
			AllureApi.Step($"Assert {toolName} include-operations names the counts field", () =>
				field.Description.Should().Contain("viewConfigDiffOpCounts",
					because: "the caller must be told what replaces the operation list"));
		}
		AllureApi.Step("Assert update-page ties include-operations to verify", () =>
			response.Tools!.Single(definition => definition.Name == PageUpdateTool.ToolName)
				.InputSchema.Properties.Single(item => item.Name == includeOperations)
				.Description.Should().Contain("verify=true",
					because: "update-page returns a page summary only in the verify read-back, so the argument has no effect without it"));
	}

	[Test]
	[Description("APD-21168: over the real stdio server, the four business-rule write contracts publish the keys every rule item must carry, name only on the update tools.")]
	[AllureTag(ToolContractGetTool.ToolName)]
	[AllureName("get-tool-contract publishes required business-rule item keys")]
	[AllureDescription("Reads the contracts over stdio without saving any business rule.")]
	public async Task GetToolContracts_Should_PublishRuleItemRequiredKeys_ForBusinessRuleWriteTools() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		string[] createKeys = ["caption", "condition", "actions"];
		string[] updateKeys = ["caption", "condition", "actions", "name"];

		// Act
		ToolContractGetResponse response = await CallAsync(context.Session,
			context.CancellationTokenSource.Token,
			new Dictionary<string, object?> {
				["tool-names"] = new[] {
					CreateEntityBusinessRuleTool.BusinessRuleCreateToolName,
					CreatePageBusinessRuleTool.BusinessRuleCreateToolName,
					UpdateEntityBusinessRuleTool.ToolName,
					UpdatePageBusinessRuleTool.ToolName
				}
			});

		// Assert
		AllureApi.Step("Assert each contract publishes the rule item keys", () => {
			response.Success.Should().BeTrue(because: "all four business-rule write tools have curated contracts");
			RulesItemRequired(response, CreateEntityBusinessRuleTool.BusinessRuleCreateToolName).Should()
				.BeEquivalentTo(createKeys, because: "a create rule is refused without caption, condition and actions");
			RulesItemRequired(response, CreatePageBusinessRuleTool.BusinessRuleCreateToolName).Should()
				.BeEquivalentTo(createKeys, because: "a page create rule is refused without caption, condition and actions");
			RulesItemRequired(response, UpdateEntityBusinessRuleTool.ToolName).Should()
				.BeEquivalentTo(updateKeys, because: "an update also matches the stored rule by name");
			RulesItemRequired(response, UpdatePageBusinessRuleTool.ToolName).Should()
				.BeEquivalentTo(updateKeys, because: "a page update also matches the stored rule by name");
		});
	}

	private static IReadOnlyList<string>? RulesItemRequired(ToolContractGetResponse response, string toolName) =>
		response.Tools!.Single(tool => tool.Name == toolName)
			.InputSchema.Properties.Single(field => field.Name == "rules").ItemRequired;

	private static async Task<ToolContractGetResponse> CallAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		IReadOnlyDictionary<string, object?> arguments) {
		CallToolResult callResult = await session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> { ["args"] = arguments },
			cancellationToken);
		callResult.IsError.Should().NotBeTrue(
			because: "get-tool-contract should return a normal MCP tool result envelope for valid request shapes");
		return EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
	}

	private static void AssertInvocationFailure(CallToolResult callResult, string because) {
		callResult.IsError.Should().BeTrue(
			because: because);
		callResult.StructuredContent.Should().BeNull(
			because: "binding-layer failures should not return a structured get-tool-contract payload");
		string diagnostics = string.Join(
			Environment.NewLine,
			(callResult.Content ?? []).Select(content => content.ToString()));
		// A binding-layer failure surfaces in one of four forms, each of which correctly identifies a
		// pre-execution binding failure for this tool (ENG-91828 contract drift):
		//   * "invalid-parameter-type", the contracted diagnostic the pre-method binder now emits;
		//   * the SDK's generic invocation error (e.g. a missing required args wrapper);
		//   * clio's argument-deserialization diagnostic (an args payload whose type cannot bind);
		//   * ENG-95885's precise shape-naming error, which now pre-empts the raw deserializer text
		//     whenever an argument the tool expects as a JSON OBJECT arrives as a JSON string. That
		//     replacement is the point of the change — "... BytePositionInLine: 9" told an agent nothing
		//     about the required shape.
		(diagnostics.Contains("invalid-parameter-type", StringComparison.Ordinal)
			|| diagnostics.Contains("An error occurred invoking 'get-tool-contract'.", StringComparison.Ordinal)
			|| diagnostics.Contains("Failed to deserialize argument 'args' for MCP tool 'get-tool-contract'", StringComparison.Ordinal)
			|| diagnostics.Contains("must be a JSON object", StringComparison.Ordinal))
			.Should().BeTrue(
				because: "the transport-level failure should surface as a binding-layer invocation/deserialization error for the tool");
	}

}
