using System.Text.Json;
using System.Text.RegularExpressions;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Common.BrowserSession;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the update-page MCP tool.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature(PageUpdateTool.ToolName)]
[NonParallelizable]
public sealed class PageUpdateToolE2ETests : McpContractFixtureBase {
	private const string ToolName = PageUpdateTool.ToolName;

	// Set by every test that writes the shared page ClioMcp_BlankPageToSave; ended by the [TearDown] below.
	// The fixture is [NonParallelizable] and NUnit runs its tests on one instance, one at a time.
	private SeededBlankPage.Lease? _seededPageLease;

	/// <summary>
	/// Ends the lease of a test that wrote the shared page. When the test failed, the lease first writes what
	/// the stand holds for the page, and what the test's saves reported, to the test output. It then always
	/// resets the page to its blank body and fails the test when the reset is refused or when the FIRST read
	/// after it does not show it (an editable schema with the checksum the reset save reported, blank body).
	/// In <c>[TearDown]</c>, not in a <c>finally</c> block of the test:
	/// NUnit reports a teardown failure next to the assertion that failed in the test, while an exception
	/// thrown in <c>finally</c> replaces it.
	/// </summary>
	[TearDown]
	public async Task ResetSeededPageAsync() {
		SeededBlankPage.Lease? lease = _seededPageLease;
		_seededPageLease = null;
		if (lease is not null) {
			await lease.EndAsync();
		}
	}

	[Test]
	[Description("GH-1189: the real update-page validation response gives safe remediation for an own-body field insert with an undeclared binding.")]
	[AllureTag(ToolName)]
	[AllureName("update-page preserves own-body inserts in binding remediation")]
	public async Task UpdatePage_ShouldExplainInsertPreservation_WhenBindingIsUndeclared() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		const string body = """
			define("UsrBindingRemediation", [], function() { return {
				viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
					{"operation":"insert","name":"NameField","values":{"type":"crt.Input","control":"$PDS_Name","label":"$Resources.Strings.PDS_Name"}}
				]/**SCHEMA_VIEW_CONFIG_DIFF*/,
				viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,
				modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/
			}; });
			""";

		// Act
		CallToolResult result = await context.Session.CallToolAsync(ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["schema-name"] = "UsrBindingRemediation", ["body"] = body,
				["mode"] = "append", ["dry-run"] = true,
				["environment-name"] = "missing-binding-remediation-environment"
			} }, context.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(result);

		// Assert
		result.IsError.Should().NotBeTrue(because: "validation errors use the structured response envelope");
		response.Success.Should().BeFalse(because: "the missing binding must remain a validation failure");
		response.Error.Should().Contain("component itself is introduced by a parent schema",
			because: "attribute ownership alone does not make a merge safe");
		response.Error.Should().Contain("keep its complete 'insert' operation",
			because: "the proposed correction must preserve an own-body component");
		response.Error.Should().Contain("include the attribute declaration",
			because: "the corrected fragment must satisfy the self-contained binding check");
	}

	private const string MinimalMarkerPageBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"/**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	[Test]
	[Description("Exposes update-page via the get-tool-contract compact index so callers can discover it directly on the lazy tool surface.")]
	[AllureTag(ToolName)]
	[AllureName("update-page tool is discoverable on the lazy surface")]
	[AllureDescription("Verifies that update-page is discoverable via the get-tool-contract compact index of the MCP server.")]
	public async Task PageUpdateTool_Should_Be_Listed_By_MCP_Server() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IReadOnlyCollection<string> toolNames =
			await arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list, so MCP callers can discover the single-page save tool");
	}

	[Test]
	[Description("The update-page get-tool-contract response carries the custom-CSS policy and the append-mode validator merge contract over the real MCP surface.")]
	[AllureTag(ToolName)]
	[AllureName("update-page contract description carries the custom-CSS policy")]
	[AllureDescription("Fetches the update-page contract via get-tool-contract over the real clio MCP server and asserts the served description carries both the native-first custom-CSS policy and append-mode SCHEMA_VALIDATORS merge behavior.")]
	public async Task PageUpdateTool_Contract_Should_Carry_CustomCssPolicy() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		ToolContractDefinition contract = contracts.Tools!.Single(definition => definition.Name == ToolName);
		contract.Description.Should().Contain("CUSTOM CSS IS A LAST RESORT",
			because: "the real MCP contract surface for update-page must carry the native-first custom-CSS policy end to end, not only via the unit-level reflection test (AGENTS.md e2e mandate, N-1)");
		contract.Description.Should().Contain("platform-upgrade compatibility",
			because: "AC4: the upgrade-compatibility risk must be present on the served contract description");
		contract.Description.Should().Contain("extraStyles",
			because: "AC1/AC8: extraStyles must be named as custom CSS on the served contract description");
		contract.Description.Should().Contain("page-modification-design",
			because: "RC-3: the served contract must route the CSS policy to the sub-guide that carries the custom-CSS rule");
		contract.Description.Should().Contain("validate=false",
			because: "the served update-page contract must expose the explicit escape hatch for pre-existing page defects");
		contract.Description.Should().Contain("JavaScript syntax",
			because: "the served contract must state that disabling content validation does not bypass syntax validation");
		contract.InputSchema.Properties.Should().Contain(field =>
			field.Name == "validate" && field.Description.Contains("pre-existing"),
			because: "the served input schema must expose the guarded validation escape hatch, not only the prose tool description");
		contract.InputSchema.Properties.Should().Contain(field =>
			field.Name == "mode" && field.Description.Contains("SCHEMA_VALIDATORS") &&
			field.Description.Contains("incoming wins"),
			because: "the served append contract must tell MCP callers that custom validator declarations merge by type key");
	}

	[Test]
	[Description("The served update-page contract exposes the caller-supplied conflict `checksum` argument and states that `resources` is additions/overrides on top of the keys already persisted on the schema — the two contract changes for issue #1320, asserted over the real MCP surface rather than only in unit reflection.")]
	[AllureTag(ToolName)]
	[AllureName("update-page contract exposes the caller checksum baseline and additive resources")]
	[AllureDescription("Fetches the update-page contract via get-tool-contract over the real clio MCP server and asserts the served input schema carries the checksum conflict-baseline field and the additive-resources wording introduced for issue #1320.")]
	public async Task PageUpdateTool_Contract_Should_Expose_Checksum_And_Additive_Resources() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		ToolContractDefinition contract = contracts.Tools!.Single(definition => definition.Name == ToolName);
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "checksum",
			because: "without a checksum argument the caller's get-page baseline was silently dropped and the conflict check fell back to a possibly stale on-disk baseline (issue #1320)");
		contract.InputSchema.Properties.Single(field => field.Name == "checksum").Description
			.Should().Contain("get-page",
				because: "the served contract must tell the caller which value to pass as the conflict baseline");
		// The contract must expose both value updates and the required workspace capture.
		string servedResourcesDescription = contract.InputSchema.Properties
			.Single(field => field.Name == "resources").Description;
		servedResourcesDescription.Should().Contain("updates supplied en-US values",
			because: "the served contract must name the payload semantics - a caller who reads it as a full replacement set re-sends every key on every save, which is the behavior issue #1320 reports");
		servedResourcesDescription.Should().Contain("restore-workspace",
			because: "a successful server save must not imply that workspace metadata and XML were captured");
		servedResourcesDescription.Should().NotContain("replaces the full set",
			because: "no wording that promises replacement semantics is acceptable for an additive payload");
	}

	[Test]
	[Description("update-page fails fast at the JavaScript-syntax gate before any remote call when the body contains an `await X = Y` (the actual production incident body), and the structured response carries the {line, column, message} per the AC.")]
	[AllureTag(ToolName)]
	[AllureName("update-page fails fast on JavaScript syntax error before any remote call")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page with the incident body (`await request.$context.X = Y`), and verifies that the response carries success=false, a 'JavaScript syntax error at line N, column M' message, and the 'NOT sent to Creatio' assurance — the deterministic floor of the validator must surface through the real MCP transport before any remote call is even attempted.")]
	public async Task PageUpdateTool_Should_FailFast_When_Body_Has_JavaScript_Syntax_Error() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		// `await` cannot be an assignment target; no environment-name because the
		// syntax gate must short-circuit before any environment resolution.
		string nonValidBody =
			"define(\"Bad_FormPage\", [], function() {\n" +
			"    return {\n" +
			"        handlers: [{\n" +
			"            request: 'crt.HandleViewModelInitRequest',\n" +
			"            handler: async function(request, next) {\n" +
			"                await request.$context.FieldX = \"value\";\n" +
			"                return next?.handle(request);\n" +
			"            }\n" +
			"        }]\n" +
			"    };\n" +
			"});";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrSyntaxIncident_FormPage",
					["body"] = nonValidBody,
					["dry-run"] = true
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the syntax failure is a structured tool response, not an MCP transport error");
		response.Success.Should().BeFalse(
			because: "the incident body must be rejected end-to-end via the real MCP transport — the unit test alone is not enough per AGENTS.md MCP e2e rule");
		response.Error.Should().Contain("JavaScript syntax error",
			because: "the agent-facing error must name the actual class of problem (parser rejection) so the caller does not chase a phantom environment or marker failure");
		response.Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the broken body did not reach the server without inspecting logs, even when the failure surfaces through the MCP wire");
	}

	[Test]
	[Description("update-page fails fast on the up-front append/full-config guard (ENG-93090): mode=append with a full-config body (SCHEMA_VIEW_MODEL_CONFIG) is rejected with an actionable hint before any remote call, so the agent does not burn a fetch+merge round-trip discovering the incompatibility server-side.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects append of a full-config body up-front before any remote call")]
	[AllureDescription("Starts the real clio MCP server and invokes update-page in mode=append with a full-config web body (the non-diff SCHEMA_VIEW_MODEL_CONFIG / SCHEMA_MODEL_CONFIG markers). Verifies the structured response carries success=false and the corrective 'Append merge cannot use this body … replace' hint end-to-end via the real MCP transport, with no environment-name supplied so the guard must short-circuit before any environment resolution or merge attempt.")]
	public async Task PageUpdateTool_Should_FailFast_When_Append_Body_Is_FullConfigForm() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		// Full-config (static) FormPage body: carries SCHEMA_VIEW_MODEL_CONFIG / SCHEMA_MODEL_CONFIG
		// (no *_DIFF). Append cannot merge this shape; the up-front guard must reject it offline.
		// No environment-name — the guard must short-circuit before any environment resolution.
		string fullConfigBody =
			"define(\"FullConfig_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"modelConfig: /**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrAppendFullConfig_FormPage",
					["body"] = fullConfigBody,
					["mode"] = "append"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the append/full-config rejection is a structured tool response, not an MCP transport error");
		response.Success.Should().BeFalse(
			because: "append cannot merge a full-config body; the up-front guard must reject it end-to-end via the real MCP transport per AGENTS.md MCP e2e rule");
		response.Error.Should().Contain(Clio.Command.McpServer.Tools.PageUpdateTool.AppendFullConfigRejectionPrefix,
			because: "the agent-facing error must begin with the shared rejection-prefix constant so the caller does not chase a phantom environment / syntax failure (ENG-93090 RC-5)");
		response.Error.Should().Contain("replace",
			because: "the corrective hint must route the caller to replace mode, the working alternative for a full-config body");
	}

	[Test]
	[Description("GitHub #1132: the update-page contract served over the real MCP transport describes the append merge identity as (operation, name) and promises existing operations are preserved. update-page is non-resident, so this curated string is the ENTIRE description an agent receives — the tool's [Description] attribute is never merged in.")]
	[AllureTag(ToolName)]
	[AllureName("update-page contract states the (operation, name) append merge identity")]
	[AllureDescription("Starts the real clio MCP server, fetches the update-page contract through get-tool-contract, and verifies the served 'mode' field description states that a viewConfigDiff entry is replaced only on an (operation, name) match and that every other existing operation is preserved. Guards against the contract rotting back to the pre-#1132 'dedupe by name' claim, which described behaviour that silently dropped an existing move operation. No environment-name is supplied: contract resolution must not touch an environment.")]
	public async Task PageUpdateTool_Contract_Should_State_Operation_And_Name_Merge_Identity() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		contractResult.IsError.Should().NotBeTrue(
			because: "resolving a tool contract is a structured read, not an MCP transport error");
		ToolContractField modeField = contracts.Tools!.Single(definition => definition.Name == ToolName)
			.InputSchema.Properties.Single(field => field.Name == "mode");
		modeField.Description.Should().Contain("`operation` and `name`",
			because: "the append merge identity an agent plans against must reach it end-to-end through the real MCP transport, per the AGENTS.md MCP e2e rule");
		modeField.Description.Should().Contain("does not collide with is preserved",
			because: "the safety guarantee the issue disputed — an unrelated append never drops an existing operation — must be stated on the wire");
		modeField.Description.Should().Contain("The one exception",
			because: "the caller must also learn the one case where an existing entry IS dropped, or the contract repeats #1132 by promising more than the code delivers");
		modeField.Description.Should().Contain("dedupe by `request`, in place",
			because: "ENG-104715: the caller must learn that a re-sent handler keeps its position, so an append save does not reorder the schema");
		modeField.Description.Should().NotContain("dedupe by `name`",
			because: "the pre-#1132 claim describes behaviour the merger no longer has, and shipping it would keep steering agents into the data-loss assumption");
	}

	[Test]
	[Description("GitHub #1240: the update-page contract served over the real MCP transport discloses that the differ applies whole operation GROUPS in a fixed order, so an operation preserved beside another for one component name can be silently dropped — and declares the `warnings` array that reports it. update-page is non-resident, so this curated string is the ENTIRE description an agent receives.")]
	[AllureTag(ToolName)]
	[AllureName("update-page contract discloses that a transform beside an insert never applies")]
	[AllureDescription("Starts the real clio MCP server, fetches the update-page contract through get-tool-contract, and verifies the served 'mode' field states that the differ applies whole operation groups in a fixed order — never in viewConfigDiff array order — so a transform beside an insert for one name is silently dropped, that this is not append-specific, and that the output envelope declares the advisory 'warnings' array carrying the finding. #1132 shipped a merger that PRESERVES both operations, which reads as 'both take effect'; it does not, and the contract has to say so on the wire. No environment-name is supplied: contract resolution must not touch an environment.")]
	public async Task PageUpdateTool_Contract_Should_Disclose_ApplyOrder_Inertness_And_Warnings_Envelope() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName },
					// Named contracts are short by default (ENG-100154); this test pins the full field text.
					["detail"] = "full"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		contractResult.IsError.Should().NotBeTrue(
			because: "resolving a tool contract is a structured read, not an MCP transport error");
		ToolContractDefinition pageUpdate = contracts.Tools!.Single(definition => definition.Name == ToolName);
		ToolContractField modeField = pageUpdate.InputSchema.Properties.Single(field => field.Name == "mode");
		modeField.Description.Should().Contain("whole operation GROUPS in a fixed order",
			because: "an agent that believes the viewConfigDiff array is applied in order will keep authoring a transform beside an insert and keep wondering why nothing happened");
		modeField.Description.Should().Contain("silently dropped",
			because: "preserved-but-inert is exactly the confusion #1240 filed, and naming the outcome on the wire is what makes the warning actionable");
		modeField.Description.Should().Contain("not append-specific",
			because: "the inertness comes from the differ rather than the merger, so a hand-authored 'replace' body produces it too — scoping the caveat to append would mislead");
		ToolContractField warningsField = pageUpdate.OutputContract.Fields.Single(field => field.Name == "warnings");
		warningsField.Description.Should().Contain("never retry on a warning",
			because: "the save already succeeded; an agent that reads an advisory finding as a failure will re-save and can trip conflict detection");
		warningsField.Description.Should().Contain("a config `merge` whose `path` the parent schemas and earlier merges do not produce",
			because: "GH-1753: a config merge into a missing path is saved but skipped by the differ, and the contract must name that warning so the agent acts on it");
		warningsField.Description.Should().Contain("breaks the page",
			because: "GH-1753: on a dry run a merge the runtime throws on is a warning, and the contract must say the real save is rejected");
	}

	[Test]
	[Description("GitHub #1150: the update-page contract served over the real MCP transport states that an append dry run projects the merge and returns `appendProjection`, and declares that field in the output envelope. update-page is non-resident, so this curated string is the ENTIRE description an agent receives — the tool's [Description] attribute is never merged in.")]
	[AllureTag(ToolName)]
	[AllureName("update-page contract states that an append dry run projects the merge")]
	[AllureDescription("Starts the real clio MCP server, fetches the update-page contract through get-tool-contract, and verifies the served 'dry-run' field states that append mode is not an offline check — it runs the real merge and returns appendProjection — and that the output envelope declares appendProjection with its projected count and dropped-operation fields. Guards against the contract rotting back to the bare 'Validate without saving', the claim the issue reported as useless: a dry run that names nothing the write would change. No environment-name is supplied: contract resolution must not touch an environment.")]
	public async Task PageUpdateTool_Contract_Should_State_That_An_Append_DryRun_Projects_The_Merge() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		contractResult.IsError.Should().NotBeTrue(
			because: "resolving a tool contract is a structured read, not an MCP transport error");
		ToolContractDefinition pageUpdate = contracts.Tools!.Single(definition => definition.Name == ToolName);
		ToolContractField dryRunField = pageUpdate.InputSchema.Properties.Single(field => field.Name == "dry-run");
		dryRunField.Description.Should().Contain("appendProjection",
			because: "an agent has to know a dry run answers what the write would change, or it will keep treating success as the whole answer — the #1150 report");
		dryRunField.Description.Should().Contain("not an offline check",
			because: "an append dry run now costs a schema fetch and can fail, and a caller planning around a free local validation must be told on the wire");
		ToolContractField projectionField =
			pageUpdate.OutputContract.Fields.Single(field => field.Name == "appendProjection");
		projectionField.Description.Should().Contain("projectedOperationCount",
			because: "the count the reporter compared against their expected total is the field that makes the projection actionable");
		projectionField.Description.Should().Contain("droppedOperations",
			because: "a loss from the server body must be named in the envelope, not left for the caller to derive from the counts");
		projectionField.Description.Should().Contain("collapsedIncomingOperations",
			because: "the caller-side loss channel must reach an agent end-to-end through the real MCP transport, per the AGENTS.md MCP e2e rule");
		projectionField.Description.Should().Contain("removedHandlers",
			because: "ENG-107305: handlers removed by the append merge are reported, and an agent must know where to look");
		projectionField.Description.Should().Contain("viewConfigDiffApplied",
			because: "the case where every count describes a discarded array is the one that makes a confident projection dangerous");
	}

	[Test]
	[Description("GitHub #1150 behavioural coverage: an append dry-run over the real MCP transport returns a populated appendProjection for a seeded page and leaves the body untouched. Pins the wire serialization of the nested object (reflection-based; no JsonSerializerContext entry exists) and the no-write invariant that the unit suite can only assert against a substitute.")]
	[AllureTag(ToolName)]
	[AllureName("update-page append dry-run returns a projection and writes nothing")]
	[AllureDescription("Reads the seeded page ClioMcp_BlankPageToSave with get-page, submits a one-operation append fragment through update-page with mode=append and dry-run=true, and verifies the structured response carries appendProjection with the seeded page's own operation count plus one, dryRun=true, and no error. Then re-reads the page and asserts the stored body is byte-identical, proving the dry run wrote nothing end-to-end rather than only against a mocked application client. Non-destructive by construction: a dry run never reaches TrySaveSchema, so this needs no AllowDestructiveMcpTests opt-in.")]
	public async Task PageUpdateTool_Should_Return_AppendProjection_For_An_Append_DryRun_Without_Writing() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = SeededBlankPage.SchemaName;
		string bodyBefore = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		int operationsBefore = CountViewConfigDiffOperations(bodyBefore);
		string fragment = BuildAppendFragment(savePage);

		// Act
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["body"] = fragment,
					["mode"] = "append",
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response =
			EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert
		updateResult.IsError.Should().NotBeTrue(
			because: "an append dry run against a seeded diff-form page is a structured read, not a transport error");
		response.Success.Should().BeTrue(
			because: $"the fragment is a valid append against '{savePage}'. Error: {response.Error}");
		response.DryRun.Should().BeTrue(because: "the caller asked for validation only");
		response.AppendProjection.Should().NotBeNull(
			because: "GH-1150: the whole point is that an append dry run reports what the write would change, and this is the only test proving the nested object survives MCP serialization");
		response.AppendProjection.CurrentOperationCount.Should().Be(operationsBefore,
			because: "the projection must describe the page's real stored body, which only a live fetch can supply");
		response.AppendProjection.ProjectedOperationCount.Should().Be(operationsBefore + 1,
			because: "the fragment adds one uniquely named operation, so the projected total is the current count plus one");
		response.AppendProjection.AddedOperationCount.Should().Be(1,
			because: "the fragment's single entry introduces a new identity rather than replacing one");
		response.AppendProjection.ViewConfigDiffApplied.Should().BeTrue(
			because: "a seeded diff-form page carries the marker pair, so the merged array would reach the written body");
		response.AppendProjection.RemovedHandlers.Should().NotBeNull(
				because: "ENG-107305: the handler channel survives MCP serialization as an array, never as an absent field")
			.And.BeEmpty(because: "the fragment carries no handlers, so no current handler is removed");

		// Assert the dry run wrote nothing, read back over the same transport
		string bodyAfter = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		bodyAfter.Should().Be(bodyBefore,
			because: "a dry run must never reach TrySaveSchema; a unit test can only assert this against a substitute, so the wire path needs its own proof");
	}

	[Test]
	[Description("ENG-101592: with verify=true, include-operations=false makes the update-page read-back carry page.ownBodySummary.viewConfigDiffOpCounts instead of viewConfigDiffOps, and omitting the argument keeps the full operation list.")]
	[AllureTag(ToolName)]
	[AllureName("update-page verify read-back honours include-operations")]
	[AllureDescription("Submits the same one-operation append fragment to the seeded page ClioMcp_BlankPageToSave twice through update-page with dry-run=true and verify=true: once with include-operations=false, once without the argument. Reads the wire JSON of each response and verifies the first read-back summary has viewConfigDiffOpCounts and no viewConfigDiffOps, and the second keeps viewConfigDiffOps. Non-destructive: a dry run never reaches TrySaveSchema, and the verify read-back runs on every successful update-page call.")]
	public async Task PageUpdateTool_Should_Honour_IncludeOperations_In_The_Verify_ReadBack() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = SeededBlankPage.SchemaName;
		string fragment = BuildAppendFragment(savePage);

		// Act
		JsonElement countsSummary = await ReadVerifiedOwnBodySummaryAsync(
			arrangeContext, environmentName, savePage, fragment, includeOperations: false);
		JsonElement listSummary = await ReadVerifiedOwnBodySummaryAsync(
			arrangeContext, environmentName, savePage, fragment, includeOperations: null);

		// Assert
		countsSummary.TryGetProperty("viewConfigDiffOps", out _).Should().BeFalse(
			because: "include-operations=false leaves the per-operation list out of the verify read-back");
		countsSummary.TryGetProperty("viewConfigDiffOpCounts", out JsonElement counts).Should().BeTrue(
			because: "include-operations=false puts the number of operations per operation type in place of the list");
		counts.ValueKind.Should().Be(JsonValueKind.Object,
			because: "the counts map each operation type to its number of operations");
		listSummary.TryGetProperty("viewConfigDiffOps", out _).Should().BeTrue(
			because: "without include-operations the read-back must stay byte-for-byte what update-page returned before ENG-101592");
		listSummary.TryGetProperty("viewConfigDiffOpCounts", out _).Should().BeFalse(
			because: "the counts are added only when the caller opts out of the operation list");
	}

	/// <summary>
	/// Reads the page, runs an append dry run with verify=true and returns <c>page.ownBodySummary</c> of the wire response,
	/// read from JSON because the typed summary defaults the operation list to empty and cannot show absence.
	/// </summary>
	private static async Task<JsonElement> ReadVerifiedOwnBodySummaryAsync(
			ArrangeContext arrangeContext, string environmentName, string schemaName, string fragment,
			bool? includeOperations) {
		// Read the page first, as the append-projection test does: get-page re-arms this session's checksum
		// baseline, and an earlier test in the fixture that saved the page out of band would otherwise make
		// update-page refuse the call as an external modification.
		await ReadRawBodyAsync(arrangeContext, environmentName, schemaName);
		Dictionary<string, object?> args = new() {
			["schema-name"] = schemaName,
			["body"] = fragment,
			["mode"] = "append",
			["dry-run"] = true,
			["verify"] = true,
			["environment-name"] = environmentName
		};
		if (includeOperations is not null) {
			args["include-operations"] = includeOperations;
		}
		CallToolResult result = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> { ["args"] = args },
			arrangeContext.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(
			because: "an append dry run against a seeded diff-form page is a structured result, not a transport error");
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(result);
		response.Success.Should().BeTrue(
			because: $"the fragment is a valid append against '{schemaName}'. Error: {response.Error}");
		JsonElement raw = EntitySchemaStructuredResultParser.Extract<JsonElement>(result);
		raw.TryGetProperty("page", out JsonElement page).Should().BeTrue(
			because: "verify=true must attach the read-back page to a successful update-page response");
		page.TryGetProperty("ownBodySummary", out JsonElement summary).Should().BeTrue(
			because: "include-operations changes the content of the summary, not whether it is returned");
		return summary.Clone();
	}

	/// <summary>Reads a page's raw stored body through <c>get-page</c> and returns its text.</summary>
	private static async Task<string> ReadRawBodyAsync(
			ArrangeContext arrangeContext, string environmentName, string schemaName) {
		CallToolResult getResult = await arrangeContext.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
		getResponse.Success.Should().BeTrue(
			because: $"the append projection can only be checked against a page get-page can read. Error: {getResponse.Error}");
		getResponse.Files?.BodyFile.Should().NotBeNullOrWhiteSpace(
			because: "get-page must materialize the raw body so the projection can be compared against it");
		return await File.ReadAllTextAsync(getResponse.Files!.BodyFile);
	}

	/// <summary>
	/// Counts the <c>viewConfigDiff</c> operations in a raw web body, so the expected projection is derived
	/// from the seeded page rather than hardcoded against a fixture that can drift.
	/// </summary>
	private static int CountViewConfigDiffOperations(string body) {
		Match match = Regex.Match(
			body,
			@"/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/(?<content>[\s\S]*?)/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/",
			RegexOptions.CultureInvariant,
			TimeSpan.FromSeconds(5));
		match.Success.Should().BeTrue(
			because: "the seeded page must be in diff form for an append to be meaningful");
		return JArray.Parse(match.Groups["content"].Value.Trim()).Count;
	}

	[Test]
	[Description("GitHub #1753: a modelConfigDiff merge whose path does not exist is saved but skipped by the platform differ. update-page must still succeed and must name the operation in `warnings` over the real MCP transport, against the seeded page's real parent schemas.")]
	[AllureTag(ToolName)]
	[AllureName("update-page warns about a config merge whose path does not resolve")]
	[AllureDescription("Reads the seeded page ClioMcp_BlankPageToSave, submits an append fragment whose modelConfigDiff merges into a data source key no schema defines, with dry-run=true, and verifies the structured response is successful and carries a warning naming that merge's path. Then re-reads the page and asserts the stored body is unchanged. Non-destructive by construction: a dry run never reaches TrySaveSchema.")]
	public async Task PageUpdateTool_Should_Warn_When_A_Config_Merge_Path_Does_Not_Resolve() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = SeededBlankPage.SchemaName;
		string bodyBefore = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		string fragment = "define(\"" + savePage + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[\"dataSources\",\"UsrClioE2EMissingDS\",\"config\"]," +
			"\"values\":{\"entitySchemaName\":\"Contact\"}}]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["body"] = fragment,
					["mode"] = "append",
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response =
			EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert
		updateResult.IsError.Should().NotBeTrue(
			because: "an append dry run against a seeded diff-form page is a structured read, not a transport error");
		response.Success.Should().BeTrue(
			because: $"the warning is advisory and must not block the write. Error: {response.Error}");
		response.Warnings.Should().Contain(
			warning => warning.StartsWith("modelConfigDiff merge at path [\"dataSources\",\"UsrClioE2EMissingDS\",\"config\"]"),
			because: "no schema in the page's chain defines that data source, so the differ skips the merge and the caller must be told");
		string bodyAfter = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		bodyAfter.Should().Be(bodyBefore, because: "a dry run must not write the page");
	}

	[Test]
	[Description("A code-quality finding (a catch block that only logs) reaches the update-page response as a warning over the real MCP transport and does not reject the call.")]
	[AllureTag(ToolName)]
	[AllureName("update-page carries code-quality warnings without rejecting the save")]
	[AllureDescription("Reads the seeded page ClioMcp_BlankPageToSave, submits an append fragment whose handler wraps a save in a catch block that only calls console.error, with dry-run=true, and verifies the structured response is successful and carries the catch-log-only warning. Then re-reads the page and asserts the stored body is unchanged. Non-destructive by construction: a dry run never reaches TrySaveSchema.")]
	public async Task PageUpdateTool_Should_Warn_On_Code_Quality_Without_Rejecting() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = SeededBlankPage.SchemaName;
		string bodyBefore = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		string fragment = "define(\"" + savePage + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[{request:\"usr.ClioE2EQualityProbe\",handler:async (request, next)=>{ " +
			"try { await request.$context.save(); } catch (e) { console.error(e); } return next?.handle(request); }}]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["body"] = fragment,
					["mode"] = "append",
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response =
			EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert
		updateResult.IsError.Should().NotBeTrue(
			because: "an append dry run against a seeded diff-form page is a structured read, not a transport error");
		response.Success.Should().BeTrue(
			because: $"code-quality rules are warnings and must not reject the save. Error: {response.Error}");
		response.Warnings.Should().Contain(warning => warning.Contains(PageBodyAstLinter.RuleCatchLogOnly),
			because: "the save-time lint must tell the agent the catch block swallows the error");
		string bodyAfter = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		bodyAfter.Should().Be(bodyBefore, because: "a dry run must not write the page");
	}

	[Test]
	[Description("GitHub #1753: a modelConfigDiff merge into a single value makes the Creatio runtime throw, so update-page rejects the real save. On a dry run the same merge must be listed in `warnings` as breaking the page, over the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("update-page dry run warns about a config merge that breaks the page")]
	[AllureDescription("Reads the seeded page ClioMcp_BlankPageToSave, submits an append fragment whose modelConfigDiff merges into the single value dataSources.PageParameters.type (the runtime seeds that data source on every page), with dry-run=true, and verifies the structured response is successful and carries a warning saying the merge breaks the page. Then re-reads the page and asserts the stored body is unchanged. The real-save rejection is covered by unit tests: running it here would write a broken merge to the shared seeded page if the rejection regressed.")]
	public async Task PageUpdateTool_Should_Warn_On_Dry_Run_When_A_Config_Merge_Breaks_The_Page() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = SeededBlankPage.SchemaName;
		string bodyBefore = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		string fragment = "define(\"" + savePage + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[\"dataSources\",\"PageParameters\",\"type\"]," +
			"\"values\":{\"x\":1}}]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["body"] = fragment,
					["mode"] = "append",
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response =
			EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert
		updateResult.IsError.Should().NotBeTrue(
			because: "an append dry run against a seeded diff-form page is a structured read, not a transport error");
		response.Success.Should().BeTrue(
			because: $"a dry run reports what the save would do instead of refusing. Error: {response.Error}");
		response.Warnings.Should().Contain(
			warning => warning.StartsWith("modelConfigDiff merge at path [\"dataSources\",\"PageParameters\",\"type\"]")
				&& warning.Contains("breaks the page"),
			because: "the runtime throws when it sets keys on a single value, so the real save would be rejected and the caller must be told");
		string bodyAfter = await ReadRawBodyAsync(arrangeContext, environmentName, savePage);
		bodyAfter.Should().Be(bodyBefore, because: "a dry run must not write the page");
	}

	[Test]
	[Description("ENG-105680: a page customized only in its default target needs no package choice — get-page reports packageChoice.required=false with the design package as the default target, and update-page without target-package-uid is not refused.")]
	[AllureTag(ToolName)]
	[AllureName("update-page needs no package choice for a page customized in one package")]
	[AllureDescription("Reads the seeded page ClioMcp_BlankPageToSave with get-page over the real MCP transport and verifies page.packageChoice is present on the wire with required=false, no layer list and defaultTargetPackageUId equal to page.designPackageUId. Then sends an append dry run through update-page WITHOUT target-package-uid and verifies it is not refused with package-choice-required, so the check added for pages customized in several editable packages does not block the common single-package case. Non-destructive: a dry run never reaches TrySaveSchema.")]
	public async Task PageUpdateTool_Should_Not_Require_A_Package_Choice_For_A_Single_Package_Page() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = "ClioMcp_BlankPageToSave";

		// Act
		CallToolResult getResult = await arrangeContext.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["body"] = BuildAppendFragment(savePage),
					["mode"] = "append",
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse updateResponse =
			EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert
		getResponse.Success.Should().BeTrue(because: $"get-page must read the seeded page. Error: {getResponse.Error}");
		PagePackageChoice choice = getResponse.Page!.PackageChoice;
		choice.Should().NotBeNull(because: "packageChoice must survive the MCP serialization of the compacted get-page response");
		choice.Required.Should().BeFalse(because: "the seeded page is customized only in its own app package");
		choice.Layers.Should().BeEmpty(because: "a page with nothing to choose carries no layer list");
		choice.DefaultTargetPackageUId.Should().Be(getResponse.Page.DesignPackageUId,
			because: "the default target is where a write without target-package-uid goes");
		updateResponse.Success.Should().BeTrue(
			because: $"a single-package page must save without naming its target. Error: {updateResponse.Error}");
		updateResponse.PackageChoice.Should().BeNull(because: "the write was not refused");
	}

	[Test]
	[Description("An explicit replace into a package with no page layer passes the real MCP dry-run path without force and leaves the page unchanged.")]
	[AllureTag(ToolName)]
	[AllureName("update-page allows a new layer without force")]
	public async Task UpdatePage_ShouldAllowReplace_WhenTargetPackageHasNoLayer() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping sandbox page creation.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var context = Arrange(TimeSpan.FromMinutes(5));
		string outputDirectory = CreateFixtureDirectory("package-choice-new-layer");
		PageGetResponse seeded = await GetPageAsync(context, "ClioMcp_BlankPageToSave", environmentName, outputDirectory);
		seeded.Success.Should().BeTrue(because: "the seeded page identifies the test application's package");
		string targetPackageUId = seeded.Page!.DesignPackageUId;
		seeded.Page.DesignPackageName.Should().NotBe("Custom",
			because: "the new page must start in a different package from its replacement target");
		string schemaName = "UsrPackageChoice" + Guid.NewGuid().ToString("N")[..12];
		CallToolResult created = await context.Session.CallToolAsync(PageCreateTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["schema-name"] = schemaName, ["template"] = "BlankPageTemplate",
				["package-name"] = "Custom", ["environment-name"] = environmentName
			} }, context.CancellationTokenSource.Token);
		EntitySchemaStructuredResultParser.Extract<PageCreateResponse>(created).Success.Should().BeTrue(
			because: "a unique base page ensures the target package has no layer of it");
		string before = await ReadRawBodyAsync(context, environmentName, schemaName);

		// Act
		CallToolResult result = await context.Session.CallToolAsync(ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
				["schema-name"] = schemaName, ["body"] = BuildAppendFragment(schemaName),
				["target-package-uid"] = targetPackageUId, ["mode"] = "replace",
				["dry-run"] = true, ["environment-name"] = environmentName
			} }, context.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(result);

		// Assert
		result.IsError.Should().NotBeTrue(because: "the dry run must return a structured response");
		response.Success.Should().BeTrue(because: $"a new layer erases no existing body and requires no force: {response.Error}");
		string after = await ReadRawBodyAsync(context, environmentName, schemaName);
		after.Should().Be(before, because: "a dry run never saves the proposed replacement");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("ENG-107305: an append dry run of a grid that binds selectionState carries the grid-selection-without-write-back warning over the real MCP transport only when _selectionOptions is missing, and never rejects the call.")]
	[AllureTag(ToolName)]
	[AllureName("update-page warns about a grid selection that is never written back")]
	[AllureDescription("Submits, with mode=append and dry-run=true, a fragment that inserts a DataGrid with selectionState (and, in one case, _selectionOptions.attribute) on ClioMcp_BlankPageToSave and declares the bound attribute. Verifies the call succeeds and the warning appears only without the write-back. Non-destructive: a dry run never saves.")]
	public async Task PageUpdateTool_Should_Warn_On_Grid_Selection_Without_WriteBack(bool hasWriteBack) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		const string savePage = SeededBlankPage.SchemaName;
		string fragment = BuildGridSelectionFragment(savePage, hasWriteBack);

		// Act
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = savePage,
					["body"] = fragment,
					["mode"] = "append",
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert
		updateResult.IsError.Should().NotBeTrue(because: "an append dry run is a structured read, not a transport error");
		response.Success.Should().BeTrue(because: $"the grid-selection rule is a warning and never rejects. Error: {response.Error}");
		bool warned = (response.Warnings ?? []).Any(warning => warning.Contains("grid-selection-without-write-back"));
		warned.Should().Be(!hasWriteBack,
			because: "only a grid without _selectionOptions.attribute never writes its selection back");
	}

	/// <summary>Builds an append fragment inserting a DataGrid that binds selectionState, with or without the write-back.</summary>
	internal static string BuildGridSelectionFragment(string schemaName, bool hasWriteBack) =>
		"define(\"" + schemaName + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/" + GridSelectionViewConfigDiff(hasWriteBack) + "/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/" + GridSelectionViewModelConfigDiff + "/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	/// <summary>A viewConfigDiff inserting the probe DataGrid that binds selectionState.</summary>
	internal static string GridSelectionViewConfigDiff(bool hasWriteBack) =>
		"[{\"operation\":\"insert\",\"name\":\"UsrClioE2EGridProbe\",\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0," +
		"\"values\":{\"type\":\"crt.DataGrid\",\"selectionState\":\"$UsrClioE2EGridProbe_SelectionState\"" +
		(hasWriteBack ? ",\"_selectionOptions\":{\"attribute\":\"UsrClioE2EGridProbe_SelectionState\"}" : string.Empty) +
		"}}]";

	/// <summary>Declares the attribute the probe grid's selectionState binds, so only the write-back differs.</summary>
	internal const string GridSelectionViewModelConfigDiff =
		"[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{\"UsrClioE2EGridProbe_SelectionState\":{}}}]";

	/// <summary>Builds a minimal diff-form append fragment adding one uniquely named container.</summary>
	private static string BuildAppendFragment(string schemaName) =>
		"define(\"" + schemaName + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrClioE2EProjectionProbe\"," +
		"\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0," +
		"\"values\":{\"type\":\"crt.FlexContainer\",\"direction\":\"column\",\"items\":[]}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	[Test]
	[Description("update-page fails fast at the AST lint gate when a custom converter uses the reserved `crt.*` prefix — the lint rule `converter-crt-prefix-reserved` is unique to the AST pass (the regex layer treats `crt.*` as a valid vendor prefix), so this body is what proves the lint pass surfaces through the real MCP transport.")]
	[AllureTag(ToolName)]
	[AllureName("update-page fails fast on converter-crt-prefix-reserved lint error before any remote call")]
	[AllureDescription("Starts the real clio MCP server and submits a body whose `converters` section registers a custom converter under the reserved `crt.*` namespace. The existing regex validators accept the body (their shape checks explicitly skip `crt.*` keys), so verifying the structured response carries `Page body lint failed` proves the AST lint pass adds detection beyond the regex layer end-to-end via the real MCP wire.")]
	public async Task PageUpdateTool_Should_FailFast_When_Custom_Converter_Uses_Crt_Prefix() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		// Body uses the reserved `crt.*` namespace for a custom converter
		// — only the AST lint pass catches this; the regex layer treats
		// `crt.*` as a valid vendor prefix and the converter shape checks
		// explicitly skip `crt.*` keys (SchemaValidationService.cs:1899-1901).
		string crtPrefixConverterBody =
			"define(\"Bad_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{ \"crt.MyConverter\": function(v) { return v; } }/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrLintCrtConverter_FormPage",
					["body"] = crtPrefixConverterBody,
					["dry-run"] = true
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the lint failure is a structured tool response, not an MCP transport error");
		response.Success.Should().BeFalse(
			because: "the reserved `crt.*` namespace is for Creatio built-in converters; the lint gate must catch the custom-name usage end-to-end via the real MCP transport per AGENTS.md MCP rule");
		response.Error.Should().Contain("Page body lint failed",
			because: "the canonical lint error prefix is the contract surface the agent keys on to distinguish lint rejection from syntax rejection");
		response.Error.Should().Contain("converter-crt-prefix-reserved",
			because: "the rule id must be visible in the wire response so the agent can map the failure back to the guidance doc that describes the anti-pattern");
		response.Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the body did not reach the server without inspecting logs, mirroring the syntax-gate tail");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A NON-dry-run update-page of a body whose handler calls an uninitialized or Designer-discarded helper fails at the lint gate and leaves the page on the stand byte-identical — dry-run scenarios make 'nothing was persisted' trivially true, so the real save path is what proves the gate actually blocks the write.")]
	[AllureTag(ToolName)]
	[AllureName("update-page blocks a non-dry-run save on unsafe helper calls and leaves the page unchanged")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: captures the body with get-page, submits a marker-complete body whose returned handler calls a helper either declared inside an `if (false)` block or discarded by Designer through the real save path (no dry-run), asserts the lint gate rejects it, then re-reads the page and asserts the stored body is unchanged.")]
	public async Task PageUpdateTool_Should_Block_Real_Save_And_Leave_Page_Unchanged_When_HelperIsUnsafe(bool designerDiscarded) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping the real-save lint-gate test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string baselineDir = Directory.CreateTempSubdirectory("clio-e2e-lint-gate-before-").FullName;
		string readbackDir = Directory.CreateTempSubdirectory("clio-e2e-lint-gate-after-").FullName;
		try {
			PageGetResponse baseline = await GetPageAsync(arrangeContext, savePage, environmentName, baselineDir);
			baseline.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}' before the gate can be proven. Error: {baseline.Error}");
			string originalBody = await File.ReadAllTextAsync(baseline.Files.BodyFile);

			// Act
			PageUpdateResponse response = await UpdatePageAsync(
				arrangeContext,
				savePage,
				(designerDiscarded ? PageLintProbeBodies.DesignerDiscardedHelper(savePage) : PageLintProbeBodies.ConditionallyDeclaredHelper(savePage)),
				environmentName,
				baselineDir);
			PageGetResponse readback = await GetPageAsync(arrangeContext, savePage, environmentName, readbackDir);
			string? bodyAfter = readback.Success ? await File.ReadAllTextAsync(readback.Files.BodyFile) : null;

			// Assert
			// When the gate lets the probe body through - the failure this test exists to catch - the shared
			// page is put back by the fixture's [TearDown], which also fails the test when that reset is refused.
			response.Success.Should().BeFalse(
				because: "the helper is either uninitialized now or removed by the next Designer save");
			response.Error.Should().Contain("Page body lint failed",
				because: "the canonical lint prefix is what tells the agent this was a lint rejection rather than a syntax or transport failure");
			response.Error.Should().Contain(designerDiscarded ? "designer-unsafe-section-call" : "undefined-section-call",
				because: "the rule id must reach the wire so the agent can map the refusal back to the authoring rule");
			readback.Success.Should().BeTrue(
				because: $"the page must still be readable after the refused write. Error: {readback.Error}");
			bodyAfter.Should().Be(originalBody,
				because: "a refused write must leave the stand untouched — this is the assertion a dry-run scenario cannot make");
		} finally {
			TryDeleteDirectory(baselineDir);
			TryDeleteDirectory(readbackDir);
		}
	}

	[TestCase("Name", false)]
	[TestCase("NameTypo", true)]
	[Description("ENG-95270: an update-page dry run checks the widget's stored ESQ filter against the environment's entity schemas over the real MCP transport. A filter on a column the widget's schema does not have is reported as a finding that would block the save; the same widget with an existing column produces no finding.")]
	[AllureTag(ToolName)]
	[AllureName("update-page dry run checks widget filters against the entity schema")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: submits, as a dry run, an indicator widget whose data.providing.filters.filter compares a Contact column, once with an existing column and once with a misspelled one, and asserts that only the misspelled one yields the 'Stored filter would block the save' warning naming the filter leaf.")]
	public async Task PageUpdateTool_DryRun_Should_Check_Widget_Filters_Against_The_Entity_Schema(string columnPath, bool expectFinding) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping the seeded-page widget-filter dry run.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string widget = """
			[{"operation":"insert","name":"UsrFilteredIndicator","parentName":"MainContainer","propertyName":"items","index":0,
			  "values":{"type":"crt.IndicatorWidget","config":{"title":"$Resources.Strings.UsrFilteredIndicator_title","data":{"providing":{
			    "attribute":"UsrFilteredIndicator_Data","schemaName":"Contact",
			    "aggregation":{"column":{"orderDirection":0,"orderPosition":-1,"isVisible":true,
			      "expression":{"expressionType":1,"functionType":2,"aggregationType":1,"aggregationEvalType":2,
			        "functionArgument":{"expressionType":0,"columnPath":"Id"}}}},
			    "filters":{"filter":{"filterType":6,"isEnabled":true,"logicalOperation":0,"rootSchemaName":"Contact","items":{
			      "nameIsSet":{"filterType":2,"comparisonType":2,"isEnabled":true,"isNull":false,
			        "leftExpression":{"expressionType":0,"columnPath":"__COLUMN__"}}}},"filterAttributes":[]}},
			    "formatting":{"type":"number","decimalSeparator":".","decimalPrecision":0,"thousandSeparator":","}}}}}]
			""".Replace("__COLUMN__", columnPath);
		string body = SeededBlankPage.BuildBlankBody().Replace(
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/" + widget + "/**SCHEMA_VIEW_CONFIG_DIFF*/");
		string outputDir = Directory.CreateTempSubdirectory("clio-e2e-widget-filter-").FullName;
		try {
			// Act
			PageUpdateResponse response = await UpdatePageAsync(arrangeContext, savePage, body, environmentName, outputDir,
				resources: """{"UsrFilteredIndicator_title":"Contacts"}""", dryRun: true);

			// Assert
			response.Success.Should().BeTrue(because: $"a dry run reports instead of refusing. Error: {response.Error}");
			IEnumerable<string> findings = (response.Warnings ?? []).Where(w => w.StartsWith("Stored filter would block the save"));
			if (expectFinding) {
				findings.Should().ContainSingle(
						because: "a filter on a column Contact does not have breaks the widget at runtime, so the save would be refused")
					.Which.Should().Contain("UsrFilteredIndicator.values.config.data.providing.filters.filter.items.nameIsSet.leftExpression.columnPath",
						because: "the finding must name the exact filter leaf the agent has to fix");
			} else {
				findings.Should().BeEmpty(because: "Contact.Name exists, so the filter fits the schema");
			}
		} finally {
			TryDeleteDirectory(outputDir);
		}
	}

	[Test]
	[Description("Reports readable failures when update-page is called with an invalid environment name.")]
	[AllureTag(ToolName)]
	[AllureName("update-page reports invalid environment failures")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page with an unknown environment name in dry-run mode, and verifies that the failure remains human-readable.")]
	public async Task PageUpdateTool_Should_Report_Invalid_Environment_Failure() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string invalidEnvironmentName = $"missing-update-page-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrMissing_FormPage",
					["body"] = MinimalMarkerPageBody,
					["dry-run"] = true,
					["environment-name"] = invalidEnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "structured update-page failures should stay inside the tool response envelope");
		response.Success.Should().BeFalse(
			because: "update-page should fail when the requested environment does not exist");
		response.Error.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidEnvironmentName)}|environment.*not.*found|not found)",
			because: "the failure should explain that the requested environment is missing");
	}

	[Test]
	[Description("Rejects malformed resources JSON through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects malformed resources JSON")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with malformed resources JSON against any reachable environment, and verifies that the tool returns a structured validation error.")]
	public async Task PageUpdateTool_Should_Reject_Invalid_Resources_Json() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrValidationOnly_FormPage",
					["body"] = MinimalMarkerPageBody,
					["dry-run"] = true,
					["environment-name"] = environmentName,
					["resources"] = "{\"UsrTitle\":"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "malformed resources payloads should be surfaced as structured validation failures");
		response.Success.Should().BeFalse(
			because: "update-page should reject malformed resources JSON before save or dry-run validation continues");
		response.Error.Should().Be("resources must be a valid JSON object string",
			because: "the failure should explain how the resources payload must be formatted");
	}

	[Test]
	[Description("Rejects a run-process button that omits processName through update-page before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects run-process button without processName")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a crt.RunBusinessProcessRequest button missing processName, and verifies a structured validation failure that names the button and processName.")]
	public async Task PageUpdateTool_Should_Reject_RunProcess_Button_Without_ProcessName() {
		// Arrange
		string invalidEnvironmentName = $"missing-runproc-env-{Guid.NewGuid():N}";
		string runProcessBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function() { return { "
			+ "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"RunBpButton\",\"values\":{"
			+ "\"type\":\"crt.Button\",\"clicked\":{\"request\":\"crt.RunBusinessProcessRequest\","
			+ "\"params\":{\"processRunType\":\"RegardlessOfThePage\"}}},\"parentName\":\"MainHeaderTop\","
			+ "\"propertyName\":\"items\",\"index\":0}]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "/**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, "
			+ "/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
			+ "/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
			+ "/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrRunProcessValidation_FormPage",
					["body"] = runProcessBody,
					["dry-run"] = true,
					["environment-name"] = invalidEnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a missing processName should be surfaced as a structured validation failure");
		response.Success.Should().BeFalse(
			because: "update-page must reject a run-process button without processName before any remote call");
		response.Error.Should().Contain("processName",
			because: "the failure must point at the missing processName");
		response.Error.Should().Contain("RunBpButton",
			because: "the failure should name the offending button");
	}

	[Test]
	[Description("Allows an explicitly disabled client-side validation chain to pass a pre-existing run-process defect to the update-page command while retaining the syntax gate.")]
	[AllureTag(ToolName)]
	[AllureName("update-page allows explicit validation bypass for pre-existing defects")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page with a syntactically valid body whose pre-existing run-process button omits processName, and sets validate=false. An invalid environment makes the command fail after pre-execution; the response must contain the environment failure rather than the skipped processName validation error.")]
	public async Task PageUpdateTool_Should_Bypass_Content_Validation_When_Explicitly_Disabled() {
		// Arrange
		string invalidEnvironmentName = $"missing-validation-bypass-env-{Guid.NewGuid():N}";
		// The syntax gate stays mandatory when validate=false, so this body must be VALID
		// JavaScript: every SCHEMA_* marker block needs its property name. The defect under
		// test is semantic - a run-process button without processName - not a parse error.
		string runProcessBody = "define(\"UsrValidationBypass_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, "
			+ "function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { "
			+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"RunBpButton\",\"values\":{\"type\":\"crt.Button\",\"clicked\":{\"request\":\"crt.RunBusinessProcessRequest\",\"params\":{\"processRunType\":\"RegardlessOfThePage\"}}}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, "
			+ "handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
			+ "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
			+ "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrValidationBypass_FormPage",
					["body"] = runProcessBody,
					["dry-run"] = true,
					["validate"] = false,
					["environment-name"] = invalidEnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the validation bypass result should remain a structured update-page response");
		response.Success.Should().BeFalse(
			because: "the deliberately invalid environment must fail after the body passes pre-execution validation");
		response.Error.Should().NotContain("processName",
			because: "validate=false must suppress the pre-existing run-process structural error");
		response.Error.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidEnvironmentName)}|environment.*not.*found|not found)",
			because: "the remaining failure must come from environment resolution, proving the body reached the command path");
	}

	[Test]
	[Description("Rejects a ForTheSelectedPage run-process button that omits recordIdProcessParameterName through update-page before any remote calls (ENG-95822) — the record is never handed to the process, and update-page must catch it up front.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects a ForTheSelectedPage run-process button without recordIdProcessParameterName")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a crt.RunBusinessProcessRequest button that sets processName + processRunType=ForTheSelectedPage but omits recordIdProcessParameterName, and verifies a structured validation failure that names the button and the missing key.")]
	public async Task PageUpdateTool_Should_Reject_ForTheSelectedPage_RunProcess_Button_Without_RecordIdProcessParameterName() {
		// Arrange — the incident shape: processName + ForTheSelectedPage set, record binding omitted, so the
		// process runs with NO record. processName is present, isolating the missing record-binding as the fault.
		string invalidEnvironmentName = $"missing-runproc-env-{Guid.NewGuid():N}";
		string runProcessBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function() { return { "
			+ "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"RunBpButton\",\"values\":{"
			+ "\"type\":\"crt.Button\",\"clicked\":{\"request\":\"crt.RunBusinessProcessRequest\","
			+ "\"params\":{\"processName\":\"UsrProcess_e629820\",\"processRunType\":\"ForTheSelectedPage\"}}},"
			+ "\"parentName\":\"MainHeaderTop\","
			+ "\"propertyName\":\"items\",\"index\":0}]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "/**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, "
			+ "/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
			+ "/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
			+ "/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrRunProcessValidation_FormPage",
					["body"] = runProcessBody,
					["dry-run"] = true,
					["environment-name"] = invalidEnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a ForTheSelectedPage button missing its record binding should surface as a structured validation failure");
		response.Success.Should().BeFalse(
			because: "update-page must reject a ForTheSelectedPage run-process button that hands no record to the process, before any remote call (ENG-95822)");
		response.Error.Should().Contain("recordIdProcessParameterName",
			because: "the failure must point at the missing record-binding key");
		response.Error.Should().Contain("RunBpButton",
			because: "the failure should name the offending button");
	}

	[Test]
	[Description("Rejects field bindings to undeclared attributes through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects undeclared field bindings in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a field control bound to an undeclared attribute, and verifies that the tool returns a structured validation error.")]
	public async Task PageUpdateTool_Should_Reject_Undeclared_Field_Bindings_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string proxyBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.PDS_UsrStatus\",\"control\":\"$UsrStatusField\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"values\":{\"UsrStatus\":{\"modelConfig\":{\"path\":\"PDS.UsrStatus\"}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrProxyBinding_FormPage",
					["body"] = proxyBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "semantic page-validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "update-page should fail fast when a field control points to an undeclared attribute");
		response.Error.Should().Contain("invalid form field bindings")
			.And.Contain("UsrStatusField")
			.And.Contain("undeclared attribute",
				because: "the failure should explain that the control binding is missing from viewModelConfig");
	}

	[Test]
	[Description("Rejects through update-page dry-run a combobox whose items use a list attribute of its own, because the page would stop at its loading mask.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects a combobox with its own list in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a combobox bound to a page parameter and to a list attribute of its own, and verifies that the error names the list the platform uses.")]
	public async Task PageUpdateTool_Should_Reject_ComboBox_With_Its_Own_List_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string body = "define(\"Test_Page\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrReason\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.UsrReason\",\"control\":\"$UsrReason\",\"items\":\"$UsrReasonItems\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"attributes\":{\"UsrReason\":{\"modelConfig\":{\"path\":\"PageParameters.Reason\"}},\"UsrReasonItems\":{\"isCollection\":true,\"modelConfig\":{\"path\":\"UsrReasonDS\"}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"dataSources\":{\"UsrReasonDS\":{\"type\":\"crt.EntityDataSource\",\"scope\":\"viewElement\",\"config\":{\"entitySchemaName\":\"Contact\"}}}}}]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await AllureApi.Step("Dry-run update-page with the combobox", async () =>
			await arrangeContext.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = "UsrOwnComboBoxList_Page",
						["body"] = body,
						["dry-run"] = true,
						["environment-name"] = environmentName
					}
				},
				arrangeContext.CancellationTokenSource.Token));
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		AllureApi.Step("The tool returns a structured response", () => {
			callResult.IsError.Should().NotBeTrue(
				because: "semantic page-validation failures should be surfaced as structured update-page responses");
		});
		AllureApi.Step("The body is rejected", () => {
			response.Success.Should().BeFalse(because: "a page with this combobox does not open");
		});
		AllureApi.Step("The error names both lists", () => {
			response.Error.Should().Contain("$UsrReasonItems").And.Contain("UsrReason_List",
				because: "the failure names the wrong list and the list the platform uses");
		});
	}

	[Test]
	[Description("Rejects stale control bindings through update-page dry-run when handlers populate a different declared attribute.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects divergent handler-driven control bindings in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with handlers writing one declared attribute while the control stays bound to another declared attribute for the same field, and verifies that the tool returns a structured validation error.")]
	public async Task PageUpdateTool_Should_Reject_HandlerDriven_Divergent_Bindings_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string handlerDrivenBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrName\",\"values\":{\"type\":\"crt.Input\",\"label\":\"$Resources.Strings.UsrName\",\"control\":\"$UsrNameField\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{\"attributes\":{\"UsrName\":{\"modelConfig\":{\"path\":\"PDS.UsrName\"}},\"UsrNameField\":{\"modelConfig\":{\"path\":\"PDS.UsrName\"}}}}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => { const result = await next?.handle(request); await request.$context.set(\"UsrName\", \"Primary currency\"); return result; } }]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrHandlerDrivenBinding_FormPage",
					["body"] = handlerDrivenBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "semantic page-validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "update-page should fail fast when handlers and controls diverge onto different declared attributes for the same field");
		response.Error.Should().Contain("invalid form field bindings")
			.And.Contain("$UsrNameField")
			.And.Contain("$UsrName")
			.And.Contain("$context.set",
				because: "the failure should explain that the handler and the control must use the same declared attribute");
	}

	[Test]
	[Description("Rejects an insert of a new field control whose binding attribute is not declared in viewModelConfigDiff and whose label resource is neither registered in 'resources' nor auto-provided.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects inserted field without matching binding or resource in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a viewConfigDiff insert that omits the matching viewModelConfigDiff attribute declaration and any resources payload, and verifies that the tool returns a structured validation error naming the field, the missing attribute, and the section that needs the edit.")]
	public async Task PageUpdateTool_Should_Reject_Inserted_Field_Without_Binding_Or_Resource_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string bareInsertBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
			"{\"operation\":\"insert\",\"name\":\"UsrCompleted\",\"values\":{\"type\":\"crt.Checkbox\"," +
			"\"label\":\"$Resources.Strings.PDS_UsrCompleted\",\"control\":\"$PDS_UsrCompleted\"}}" +
			"]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrInsertedField_FormPage",
					["body"] = bareInsertBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the inserted-field self-consistency check should surface as a structured update-page response, not a protocol-level error");
		response.Success.Should().BeFalse(
			because: "update-page must reject inserts that would render with no data source and a blank label");
		response.Error.Should().Contain("inserted field controls")
			.And.Contain("UsrCompleted")
			.And.Contain("PDS_UsrCompleted")
			.And.Contain("viewModelConfigDiff",
				because: "the failure must name the offending field, the missing attribute, and the section that needs the edit so the agent can fix the payload in one pass");
	}

	[Test]
	[Description("Rejects a body that sets a user-visible text property (placeholder) to an inline string literal instead of a localizable-string binding, before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects inline placeholder literal in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a viewConfigDiff insert whose placeholder is a hardcoded string, and verifies that the tool returns a structured validation error naming the node, the placeholder property, and the page-schema-resources guide.")]
	public async Task PageUpdateTool_Should_Reject_Inline_Placeholder_Literal_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string inlinePlaceholderBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
			"{\"operation\":\"insert\",\"name\":\"EmailField\",\"values\":{\"type\":\"crt.Input\"," +
			"\"control\":\"$Email\",\"placeholder\":\"name@firm.com\"}}" +
			"]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrInlinePlaceholder_FormPage",
					["body"] = inlinePlaceholderBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the localizable-text check should surface as a structured update-page response, not a protocol-level error");
		response.Success.Should().BeFalse(
			because: "update-page must reject a hardcoded placeholder that cannot be translated");
		response.Error.Should().Contain("EmailField")
			.And.Contain("placeholder")
			.And.Contain("page-schema-resources",
				because: "the failure must name the node, the offending property, and point to the localization guide so the agent can fix the payload in one pass");
	}

	[Test]
	[Description("Rejects invalid handler section shape through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects non-array handlers in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with SCHEMA_HANDLERS authored as an object instead of an array, and verifies that the tool returns a structured validation error.")]
	public async Task PageUpdateTool_Should_Reject_NonArray_Handlers_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string invalidHandlersBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => { await next?.handle(request); } }/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrInvalidHandlers_FormPage",
					["body"] = invalidHandlersBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "handler validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "update-page should reject schemas where SCHEMA_HANDLERS is no longer an array literal");
		response.Error.Should().Contain("SCHEMA_HANDLERS")
			.And.Contain("array literal",
				because: "the failure should explain that the handlers section must stay an array");
	}

	[Test]
	[Description("Rejects a custom validator that uses 'validate' alias instead of the canonical 'validator' factory key through update-page dry-run.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects validator with 'validate' key alias in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with SCHEMA_VALIDATORS using the misleading 'validate' key alias, and verifies that the tool returns a structured factory-shape validation error pointing at page-schema-validators guidance.")]
	public async Task PageUpdateTool_Should_Reject_Validator_With_Validate_Key_Alias_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithValidateAlias = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{ \"usr.PhoneFormatValidator\": { params: [{ \"name\": \"message\" }], async: false, " +
			"validate: function(value, config) { return null; } } }/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrValidatorAlias_FormPage",
					["body"] = bodyWithValidateAlias,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "validator factory-shape failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "the runtime ignores any key other than 'validator', so update-page must reject the schema before save");
		response.Error.Should().Contain("usr.PhoneFormatValidator")
			.And.Contain("'validate'")
			.And.Contain("'validator'")
			.And.Contain("page-schema-validators",
				because: "the error must name the offending validator and the wrong key, and direct the agent at the validator guidance");
	}

	[Test]
	[Description("Rejects a custom converter declared as object literal instead of a callable function value through update-page dry-run.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects converter with object literal value in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with SCHEMA_CONVERTERS containing an object literal in place of a function value, and verifies that the tool returns a structured function-shape validation error pointing at page-schema-converters guidance.")]
	public async Task PageUpdateTool_Should_Reject_Converter_With_Object_Literal_Value_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithObjectConverter = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{ \"usr.WrongShape\": { transform: \"upper\" } }/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrConverterShape_FormPage",
					["body"] = bodyWithObjectConverter,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "converter function-shape failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "an object-literal converter silently fails to apply at the binding site and must be rejected before save");
		response.Error.Should().Contain("usr.WrongShape")
			.And.Contain("not callable")
			.And.Contain("page-schema-converters",
				because: "the error must name the offending converter and direct the agent at the converter guidance");
	}

	[Test]
	[Description("Rejects request.viewModel handler APIs through update-page dry-run and returns a handler-guidance recovery hint.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects request.viewModel handler APIs in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with SCHEMA_HANDLERS that use request.viewModel accessors, and verifies that the tool returns a structured validation error with a handler-guidance recovery hint.")]
	public async Task PageUpdateTool_Should_Reject_Request_ViewModel_Handler_Apis_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string invalidHandlerApiBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[{ request: \"crt.HandleViewModelAttributeChangeRequest\", handler: async (request, next) => { const current = await request.viewModel.get(\"UsrParkingRequired\"); await request.viewModel.set(\"UsrVehicleNumber\", current ? \"A-01\" : null); return next?.handle(request); } }]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrInvalidHandlerApi_FormPage",
					["body"] = invalidHandlerApiBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "handler API validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "update-page should reject handlers that invent request.viewModel accessors");
		response.Error.Should().Contain("request.viewModel")
			.And.Contain("page-schema-handlers-context")
			.And.Contain("canonical clio handler examples")
			.And.Contain("request.value")
			.And.Contain("request.$context",
				because: "the failure should redirect callers to the clio handler guidance and canonical handler patterns");
	}

	[Test]
	[Description("Rejects a SCHEMA_CONVERTERS entry whose key is missing the required dot separator through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects converter key without dot in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a SCHEMA_CONVERTERS entry whose key has no dot separator, and verifies that the tool returns a structured validation error naming the key and the VendorPrefix requirement.")]
	public async Task PageUpdateTool_Should_Reject_Converter_Key_Without_Dot_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithBadConverter = MinimalMarkerPageBody.Replace(
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			"/**SCHEMA_CONVERTERS*/{ \"UsrBadConverter\": function(value) { return value; } }/**SCHEMA_CONVERTERS*/");

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrBadConverter_FormPage",
					["body"] = bodyWithBadConverter,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "converter key validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "a converter key without a dot causes a Creatio runtime error and must be rejected before save");
		response.Error.Should().Contain("UsrBadConverter")
			.And.Contain("VendorPrefix",
				because: "the failure should name the offending key and reference the VendorPrefix.Name format requirement");
	}

	[Test]
	[Description("Rejects a SCHEMA_HANDLERS entry whose request value is missing the required dot separator through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects handler request value without dot in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a SCHEMA_HANDLERS array entry whose request value has no dot separator, and verifies that the tool returns a structured validation error naming the value and the VendorPrefix requirement.")]
	public async Task PageUpdateTool_Should_Reject_Handler_Request_Without_Dot_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithBadHandler = MinimalMarkerPageBody.Replace(
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{ request: \"BadHandlerRequest\", " +
			"handler: async (request, next) => { await next?.handle(request); } }]/**SCHEMA_HANDLERS*/");

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrBadHandler_FormPage",
					["body"] = bodyWithBadHandler,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "handler request validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "a handler request value without a dot causes a Creatio runtime error and must be rejected before save");
		response.Error.Should().Contain("BadHandlerRequest")
			.And.Contain("VendorPrefix")
			.And.Contain("page-schema-handlers",
				because: "the failure should name the offending request value and direct the agent at the handler guidance");
	}

	[Test]
	[Description("Rejects a SCHEMA_VALIDATORS entry whose key is missing the required dot separator through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects validator key without dot in dry-run mode")]
	[AllureDescription("Starts the real clio MCP server, invokes update-page in dry-run mode with a SCHEMA_VALIDATORS entry whose key has no dot separator, and verifies that the tool returns a structured validation error naming the key and the VendorPrefix requirement.")]
	public async Task PageUpdateTool_Should_Reject_Validator_Key_Without_Dot_In_DryRun_Mode() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string bodyWithBadValidator = MinimalMarkerPageBody.Replace(
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
			"/**SCHEMA_VALIDATORS*/{ \"BadValidator\": { params: [] } }/**SCHEMA_VALIDATORS*/");

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrBadValidator_FormPage",
					["body"] = bodyWithBadValidator,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "validator key validation failures should be surfaced as structured update-page responses");
		response.Success.Should().BeFalse(
			because: "a validator key without a dot causes a Creatio runtime error and must be rejected before save");
		response.Error.Should().Contain("BadValidator")
			.And.Contain("VendorPrefix")
			.And.Contain("page-schema-validators",
				because: "the failure should name the offending key and direct the agent at the validator guidance");
	}

	[Test]
	[Description("Accepts optional-properties JSON array and verify flag through update-page dry-run without rejecting them as invalid parameters.")]
	[AllureTag(ToolName)]
	[AllureName("update-page accepts optional-properties and verify in dry-run")]
	[AllureDescription("Verifies the new ENG-88190 parameters (optional-properties merge payload and verify flag) flow through the dry-run path without triggering parameter-validation errors.")]
	public async Task PageUpdateTool_Should_Accept_OptionalProperties_And_Verify_In_DryRun() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrOptionalProps_FormPage",
					["body"] = MinimalMarkerPageBody,
					["dry-run"] = true,
					["environment-name"] = environmentName,
					["optional-properties"] = "[{\"key\":\"layout\",\"value\":\"sidebar\"}]",
					["verify"] = true
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the new optional-properties and verify parameters must flow through the tool without triggering envelope-level errors");
		response.Error.Should().NotMatch(
			"*optional-properties*invalid*",
			because: "a valid JSON array for optional-properties must not be rejected at the parameter-validation stage");
		response.Error.Should().NotContain("verify",
			because: "verify is a tool-layer read-back flag and must not surface as a validation error");
	}

	[Test]
	[Description("Rejects malformed optional-properties JSON through update-page dry-run before any remote calls are attempted.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects malformed optional-properties JSON")]
	[AllureDescription("Verifies that optional-properties validation rejects payloads that are not valid JSON arrays with a readable structured error.")]
	public async Task PageUpdateTool_Should_Reject_Invalid_OptionalProperties_Json() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrBadOptionalProps_FormPage",
					["body"] = MinimalMarkerPageBody,
					["dry-run"] = true,
					["environment-name"] = environmentName,
					["optional-properties"] = "{not-an-array}"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "malformed optional-properties payloads should be surfaced as structured validation failures");
		response.Success.Should().BeFalse(
			because: "update-page should reject malformed optional-properties JSON before save or dry-run validation continues");
		response.Error.Should().MatchRegex("(?i)optional-properties",
			because: "the error message must identify the offending parameter");
	}

	[Test]
	[Description("Issue 1249: append persists both a view-model custom-validator binding and its SCHEMA_VALIDATORS factory through the real MCP server and Creatio save path.")]
	[AllureTag(ToolName)]
	[AllureName("update-page append preserves custom validator declaration")]
	[AllureDescription("Uses the real clio MCP server and a dedicated Creatio sandbox to append a custom validator binding plus its matching SCHEMA_VALIDATORS factory, then reads the page back and proves both survived the server save. The original page body is restored in cleanup.")]
	public async Task PageUpdateTool_Should_Persist_CustomValidator_Through_Append() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive issue-1249 append regression test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string savePage = "McpServer_FormPage";
		const string validatorType = "usr.Issue1249Validator";
		string outputDirectory = Directory.CreateTempSubdirectory("clio-e2e-validator-append-").FullName;
		string? originalBody = null;
		try {
			PageGetResponse original = await GetPageAsync(arrangeContext, savePage, environmentName, outputDirectory);
			original.Success.Should().BeTrue(
				because: $"get-page must load the seeded page before the append regression. Error: {original.Error}");
			originalBody = await File.ReadAllTextAsync(original.Files.BodyFile);
			string appendBody = "define('Issue1249', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
				"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
				"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
				"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{\"UsrIssue1249Probe\":{\"validators\":{\"Probe\":{\"type\":\"usr.Issue1249Validator\",\"params\":{\"message\":\"#ResourceString(DefaultHeaderCaption)#\"}}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
				"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
				"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
				"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
				"validators: /**SCHEMA_VALIDATORS*/{\"usr.Issue1249Validator\":{\"validator\":function(config){return function(control){return control.value?null:{\"usr.Issue1249Validator\":{\"message\":config.message}};};},\"params\":[{\"name\":\"message\"}],\"async\":false}}/**SCHEMA_VALIDATORS*/ }; });";

			// Act
			PageUpdateResponse saveResponse = await UpdatePageAsync(
				arrangeContext, savePage, appendBody, environmentName, outputDirectory, mode: "append");
			PageGetResponse readBack = await GetPageAsync(arrangeContext, savePage, environmentName, outputDirectory);

			// Assert
			saveResponse.Success.Should().BeTrue(
				because: $"append must save the self-contained custom validator change. Error: {saveResponse.Error}");
			// ENG-103023: the save carries a digest, so the write is confirmed without a get-page. This fragment
			// has NO viewConfigDiff operations (review #11): it lost nothing, so it keeps its digest.
			saveResponse.Digest.Should().NotBeNull(
				because: "a successful real save returns a digest, even for a fragment without component operations");
			saveResponse.Digest.Basis.Should().Be("fragment", because: "an append digests the fragment it wrote");
			saveResponse.Digest.Components.Should().BeEmpty(because: "the fragment wrote no components");
			saveResponse.Digest.OtherSections.Should().ContainKey("viewModelConfigDiff",
				because: "the digest counts the view-model operations the fragment wrote");
			saveResponse.Digest.Checksum.Should().NotBeNullOrWhiteSpace(
				because: "the digest carries the post-save checksum, the next save's conflict baseline");
			readBack.Success.Should().BeTrue(
				because: $"get-page must read the saved page back from Creatio. Error: {readBack.Error}");
			string readBackBody = await File.ReadAllTextAsync(readBack.Files.BodyFile);
			Match validatorsSection = Regex.Match(
				readBackBody,
				@"/\*\*SCHEMA_VALIDATORS\*/(?<content>[\s\S]*?)/\*\*SCHEMA_VALIDATORS\*/",
				RegexOptions.CultureInvariant);
			readBackBody.Should().Contain("UsrIssue1249Probe",
				because: "the view-model validator binding must survive the append and server save");
			validatorsSection.Success.Should().BeTrue(
				because: "the read-back body must contain a SCHEMA_VALIDATORS marker pair");
			validatorsSection.Groups["content"].Value.Should().Contain($"\"{validatorType}\"",
				because: "the matching validator type key must survive inside SCHEMA_VALIDATORS, not only in the binding");
			validatorsSection.Groups["content"].Value.Should().Contain("function(config){return function(control)",
				because: "the raw JavaScript validator factory must remain intact after keyed-object merging");
		} finally {
			if (!string.IsNullOrWhiteSpace(originalBody)) {
				PageUpdateResponse restore = await UpdatePageAsync(
					arrangeContext, savePage, originalBody, environmentName, outputDirectory, force: true);
				restore.Success.Should().BeTrue(
					because: $"the E2E test must restore the seeded page body. Error: {restore.Error}");
			}
			TryDeleteDirectory(outputDirectory);
		}
	}

	[Test]
	[Description("An append saves the module import its handler uses through the real MCP server and Creatio save path.")]
	[AllureTag(ToolName)]
	[AllureName("update-page append saves the fragment's module import")]
	[AllureDescription("Uses the real clio MCP server to append, onto the blank seeded page ClioMcp_BlankPageToSave, a handler that calls sdk together with its SCHEMA_DEPS and SCHEMA_ARGS import, then reads the page back and proves the import is stored. The page is reset to blank in teardown.")]
	public async Task PageUpdateTool_Should_Persist_Module_Import_Through_Append() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive import append regression test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string fragment = HandlersFragment(
				"{ request: \"usr.ClioE2EImport\", handler: async (request, next) => { "
				+ "await sdk.HandlerChainService.instance.process(request); return next?.handle(request); } }")
			.Replace("/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/", "/**SCHEMA_DEPS*/[\"@creatio-devkit/common\"]/**SCHEMA_DEPS*/")
			.Replace("/**SCHEMA_ARGS*//**SCHEMA_ARGS*/", "/**SCHEMA_ARGS*/sdk/**SCHEMA_ARGS*/");
		string outputDirectory = Directory.CreateTempSubdirectory("clio-e2e-import-append-").FullName;
		try {
			// Act
			PageUpdateResponse saveResponse = await UpdatePageAsync(
				arrangeContext, savePage, fragment, environmentName, outputDirectory, mode: "append");
			PageGetResponse readBack = await GetPageAsync(arrangeContext, savePage, environmentName, outputDirectory);

			// Assert
			saveResponse.Success.Should().BeTrue(
				because: $"append must save the handler together with its import. Error: {saveResponse.Error}");
			readBack.Success.Should().BeTrue(
				because: $"get-page must read the saved page back from Creatio. Error: {readBack.Error}");
			string readBackBody = await File.ReadAllTextAsync(readBack.Files.BodyFile);
			readBackBody.Should().MatchRegex(
				@"/\*\*SCHEMA_DEPS\*/[^/]*@creatio-devkit/common[\s\S]*?/\*\*SCHEMA_DEPS\*/",
				because: "the stored page must load the module the appended handler uses");
			readBackBody.Should().MatchRegex(@"/\*\*SCHEMA_ARGS\*/[^/]*\bsdk\b[^/]*/\*\*SCHEMA_ARGS\*/",
				because: "the stored page must bind that module to the alias the handler calls");
		} finally {
			TryDeleteDirectory(outputDirectory);
		}
	}

	[Test]
	[Description("ENG-104715 / GitHub #1827: an append that re-saves a handler keeps it at its position in SCHEMA_HANDLERS through the real MCP server and Creatio save path.")]
	[AllureTag(ToolName)]
	[AllureName("update-page append replaces a handler in place")]
	[AllureDescription("Uses the real clio MCP server and a dedicated Creatio sandbox to append three handlers (A, X, B), then appends a new version of X only. Reads the page back and proves the new X is stored between A and B and the old X is gone, so an append save does not reorder the schema. The original page body is restored in cleanup.")]
	public async Task PageUpdateTool_Should_Replace_Handler_In_Place_Through_Append() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive ENG-104715 append regression test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string savePage = "McpServer_FormPage";
		const string oldHandlerBody = "handler: async (request, next) => { return next?.handle(request); }";
		const string newHandlerBody = "handler: async (request, next) => { const result = await next?.handle(request); return result; }";
		string outputDirectory = Directory.CreateTempSubdirectory("clio-e2e-handler-append-").FullName;
		string? originalBody = null;
		try {
			PageGetResponse original = await GetPageAsync(arrangeContext, savePage, environmentName, outputDirectory);
			original.Success.Should().BeTrue(
				because: $"get-page must load the seeded page before the append regression. Error: {original.Error}");
			originalBody = await File.ReadAllTextAsync(original.Files.BodyFile);
			PageUpdateResponse seedResponse = await UpdatePageAsync(arrangeContext, savePage,
				HandlersFragment(
					"{ request: \"usr.ClioE2E1827A\", " + oldHandlerBody + " }, " +
					"{ request: \"usr.ClioE2E1827X\", " + oldHandlerBody + " }, " +
					"{ request: \"usr.ClioE2E1827B\", " + oldHandlerBody + " }"),
				environmentName, outputDirectory, mode: "append");
			seedResponse.Success.Should().BeTrue(
				because: $"append must save the three seed handlers. Error: {seedResponse.Error}");

			// Act
			PageUpdateResponse saveResponse = await UpdatePageAsync(arrangeContext, savePage,
				HandlersFragment("{ request: \"usr.ClioE2E1827X\", " + newHandlerBody + " }"),
				environmentName, outputDirectory, mode: "append");
			PageGetResponse readBack = await GetPageAsync(arrangeContext, savePage, environmentName, outputDirectory);

			// Assert
			saveResponse.Success.Should().BeTrue(
				because: $"append must save the re-sent handler. Error: {saveResponse.Error}");
			readBack.Success.Should().BeTrue(
				because: $"get-page must read the saved page back from Creatio. Error: {readBack.Error}");
			string readBackBody = await File.ReadAllTextAsync(readBack.Files.BodyFile);
			Match handlersSection = Regex.Match(
				readBackBody,
				@"/\*\*SCHEMA_HANDLERS\*/(?<content>[\s\S]*?)/\*\*SCHEMA_HANDLERS\*/",
				RegexOptions.CultureInvariant);
			handlersSection.Success.Should().BeTrue(
				because: "the read-back body must contain a SCHEMA_HANDLERS marker pair");
			string handlers = handlersSection.Groups["content"].Value;
			int indexA = handlers.IndexOf("usr.ClioE2E1827A", StringComparison.Ordinal);
			int indexX = handlers.IndexOf("usr.ClioE2E1827X", StringComparison.Ordinal);
			int indexB = handlers.IndexOf("usr.ClioE2E1827B", StringComparison.Ordinal);
			indexA.Should().BeGreaterThanOrEqualTo(0, because: "the untouched handler A must survive the append");
			indexB.Should().BeGreaterThan(indexA, because: "the untouched handler B must survive the append after A");
			indexX.Should().BeInRange(indexA, indexB,
				because: "the re-saved handler X must stay between A and B instead of moving to the end of the array");
			handlers.Should().Contain("const result = await next?.handle(request); return result;",
				because: "the incoming version of handler X must be the one stored");
			Regex.Matches(handlers, "usr\\.ClioE2E1827X").Count.Should().Be(1,
				because: "the old version of handler X must be replaced, not kept beside the new one");
		} finally {
			if (!string.IsNullOrWhiteSpace(originalBody)) {
				PageUpdateResponse restore = await UpdatePageAsync(
					arrangeContext, savePage, originalBody, environmentName, outputDirectory, force: true);
				restore.Success.Should().BeTrue(
					because: $"the E2E test must restore the seeded page body. Error: {restore.Error}");
			}
			TryDeleteDirectory(outputDirectory);
		}
	}

	private static string HandlersFragment(string handlers) =>
		"define('Issue1827', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[" + handlers + "]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	[Test]
	[Description("ENG-91317 ticket scenario: get-page captures a checksum baseline, an out-of-band save changes the schema, update-page detects the conflict (verifying SysSchema.Checksum is bumped on save — risk A-01), recovery via get-page + retry succeeds, and force=true overwrites deliberately.")]
	[AllureTag(ToolName)]
	[AllureName("update-page detects out-of-band schema modification via checksum baseline and recovers")]
	[AllureDescription("Uses the real clio MCP server against the seeded page ClioMcp_BlankPageToSave: (1) get-page anchored at a temp directory stores the baseline; (2) a second update-page anchored at a DIFFERENT temp directory simulates the out-of-band modification (no baseline there, so no conflict check and no refresh of the first baseline); (3) update-page anchored at the first directory must fail with conflict:true / checksum-mismatch — this is the live proof that Creatio bumps SysSchema.Checksum on SaveSchema; (4) re-running get-page refreshes the baseline and the retry succeeds, restoring the original body (built-in cleanup).")]
	public async Task PageUpdateTool_Should_Detect_OutOfBand_Modification_And_Recover_Via_GetPage() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive update-page conflict-detection test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-conflict-session-").FullName;
		string outOfBandDir = Directory.CreateTempSubdirectory("clio-e2e-conflict-oob-").FullName;
		try {
			// Act 1: get-page anchored at sessionDir — captures the checksum baseline.
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			string originalBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
			string metaJson = await File.ReadAllTextAsync(getResponse.Files.MetaFile);
			metaJson.Should().Contain("\"baseline\"",
				because: "get-page must persist the conflict-detection baseline into meta.json (story 2 contract, live)");

			// Act 2: out-of-band modification — update-page anchored at a DIFFERENT directory
			// (no baseline there → no conflict check, and the session baseline stays untouched).
			// Through BodyWithContainer, not string.Replace: on a body whose section is not exactly "[]" a
			// plain replace returns the body unchanged, and the "out-of-band" save then changes nothing.
			string outOfBandBody = BodyWithContainer(originalBody, "UsrE2EOobContainer");
			PageUpdateResponse outOfBandResponse = await UpdatePageAsync(
				arrangeContext, savePage, outOfBandBody, environmentName, outOfBandDir);
			outOfBandResponse.Success.Should().BeTrue(
				because: $"the simulated out-of-band save must succeed to set up the conflict. Error: {outOfBandResponse.Error}");
			outOfBandResponse.Digest.Should().NotBeNull(
				because: "a successful real save returns a digest (ENG-103023)");
			outOfBandResponse.Digest.Components.Should().Contain(line => line.StartsWith("insert UsrE2EOobContainer"),
				because: "the replace digest lists the component the body wrote");

			// Act 3: update-page with the stale session baseline — must surface the conflict.
			PageUpdateResponse conflictResponse = await UpdatePageAsync(
				arrangeContext, savePage, originalBody, environmentName, sessionDir);

			// Assert: structured conflict, proving Creatio bumped SysSchema.Checksum on save (A-01).
			conflictResponse.Success.Should().BeFalse(
				because: "the schema changed outside the session, so the stale-baseline write must be blocked");
			conflictResponse.Conflict.Should().BeTrue(
				because: "the response must carry the machine-readable conflict marker through the real MCP transport");
			conflictResponse.ConflictDetails.Should().NotBeNull(
				because: "the conflict must explain itself with structured details");
			conflictResponse.ConflictDetails.Reason.Should().Be("checksum-mismatch",
				because: "the out-of-band SaveSchema must have bumped SysSchema.Checksum — the load-bearing assumption (A-01) of the whole feature");
			conflictResponse.Error.Should().Contain("Re-run get-page",
				because: "the error must guide the agent toward the reload-and-rebase recovery");

			// Act 4: recovery — re-run get-page (fresh baseline), retry the save (restores the
			// original blank body, doubling as cleanup of the out-of-band container).
			PageGetResponse refreshedGet = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			refreshedGet.Success.Should().BeTrue(
				because: $"the recovery get-page must succeed. Error: {refreshedGet.Error}");
			PageUpdateResponse retryResponse = await UpdatePageAsync(
				arrangeContext, savePage, originalBody, environmentName, sessionDir);
			retryResponse.Success.Should().BeTrue(
				because: $"after reloading the baseline the retry must succeed and restore the seed body. Error: {retryResponse.Error}");
			retryResponse.Conflict.Should().BeFalse(
				because: "the refreshed baseline matches the server state, so no conflict remains");
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(outOfBandDir);
		}
	}

	[Test]
	[Description("ENG-108457: the served update-page contract exposes the opt-in require-checksum argument and states that it is not atomic, over the real MCP surface.")]
	[AllureTag(ToolName)]
	[AllureName("update-page contract exposes require-checksum")]
	[AllureDescription("Fetches the update-page contract via get-tool-contract over the real clio MCP server and asserts the served input schema carries require-checksum with its conflict reasons and the not-atomic caveat.")]
	public async Task PageUpdateTool_Contract_Should_Expose_RequireChecksum() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		ToolContractDefinition contract = contracts.Tools!.Single(definition => definition.Name == ToolName);
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "require-checksum",
			because: "an agent that edits a shared page needs a way to refuse an unchecked save (ENG-108457)");
		string description = contract.InputSchema.Properties.Single(field => field.Name == "require-checksum").Description;
		description.Should().Contain("checksum-unavailable",
			because: "the contract must name the conflict a blank server checksum now produces");
		description.Should().ContainEquivalentOf("not atomic",
			because: "the contract must not promise more than the platform allows");
	}

	[Test]
	[Description("ENG-108457 AC2/AC4: live, a require-checksum dry run with no checksum baseline is refused with a checksum-missing conflict instead of being let through with conflictCheck: not-applied, while the same dry run without the flag still succeeds (AC3).")]
	[AllureTag(ToolName)]
	[AllureName("update-page require-checksum refuses a save with no checksum baseline")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave, from an empty .clio-pages anchor and with no checksum argument: a dry-run update-page with require-checksum must fail with conflict:true / checksum-missing and conflictCheck: applied; the same dry run without require-checksum must succeed with conflictCheck: not-applied. Non-destructive: only dry runs reach the stand.")]
	public async Task PageUpdateTool_Should_Refuse_Unchecked_Save_When_RequireChecksum_And_No_Baseline() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string savePage = SeededBlankPage.SchemaName;
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-require-read-").FullName;
		string emptyAnchorDir = Directory.CreateTempSubdirectory("clio-e2e-require-empty-").FullName;
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, readDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);

			// Act
			PageUpdateResponse required = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, emptyAnchorDir, dryRun: true, requireChecksum: true);
			PageUpdateResponse unrequired = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, emptyAnchorDir, dryRun: true);

			// Assert
			required.Success.Should().BeFalse(because: "require-checksum forbids a save that has nothing to compare with");
			required.Conflict.Should().BeTrue(because: "the refusal must travel as a machine-readable conflict");
			required.ConflictDetails.Reason.Should().Be("checksum-missing",
				because: "neither a checksum argument nor a .clio-pages baseline was available");
			required.ConflictCheck.Should().Be("applied",
				because: "AC2: a conflict, not conflictCheck: not-applied");
			unrequired.Success.Should().BeTrue(
				because: $"AC3: without require-checksum the unchecked dry run proceeds as before. Error: {unrequired.Error}");
			unrequired.ConflictCheck.Should().Be("not-applied",
				because: "AC3: the default still reports the unchecked save");
		} finally {
			TryDeleteDirectory(readDir);
			TryDeleteDirectory(emptyAnchorDir);
		}
	}

	[Test]
	[Description("ENG-109662: the served update-page and get-page contracts expose the guarded create (parent-*) and the exact layer read (schema-uid / package-name), over the real MCP surface.")]
	[AllureTag(ToolName)]
	[AllureName("update-page / get-page contracts expose the guarded replacing create and the exact layer read")]
	[AllureDescription("Fetches the update-page and get-page contracts via get-tool-contract over the real clio MCP server and asserts the parent-* and schema-uid / package-name arguments, the fail-closed reason and the not-atomic caveat.")]
	public async Task PageTools_Contract_Should_Expose_Guarded_Replacing_Create_And_Exact_Layer_Read() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName, PageGetTool.ToolName },
					// Named contracts are short by default (ENG-100154); this test pins the full field text.
					["detail"] = "full"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		ToolContractDefinition update = contracts.Tools!.Single(definition => definition.Name == ToolName);
		update.InputSchema.Properties.Select(field => field.Name).Should().Contain(
			["parent-schema-uid", "parent-package-name", "parent-checksum"],
			because: "the guarded create of a replacing schema is reachable only through these arguments");
		string parentDescription = update.InputSchema.Properties.Single(field => field.Name == "parent-schema-uid").Description;
		parentDescription.Should().Contain("parent-checksum-unavailable",
			because: "the contract must say that an unverifiable parent checksum refuses the create");
		parentDescription.Should().ContainEquivalentOf("not atomic",
			because: "the contract must not promise more than the platform allows");
		ToolContractDefinition get = contracts.Tools!.Single(definition => definition.Name == PageGetTool.ToolName);
		get.InputSchema.Properties.Select(field => field.Name).Should().Contain(["schema-uid", "package-name"],
			because: "the exact layer read is reachable only through these arguments");
	}

	[Test]
	[Description("ENG-109662 AC3: live, get-page by schema-uid / package-name for a layer that does not exist is an error, not a generated body, and writes no files. Read-only, so it runs without AllowDestructiveMcpTests.")]
	[AllureTag(PageGetTool.ToolName)]
	[AllureName("get-page refuses an exact read of a missing layer")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: a default get-page names the page's package; an exact read of a random UId in that package fails, returns no body and writes no files into its anchor. Non-destructive.")]
	public async Task PageGetTool_Should_Refuse_Exact_Read_Of_Missing_Layer() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string page = SeededBlankPage.SchemaName;
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-missing-read-").FullName;
		string exactDir = Directory.CreateTempSubdirectory("clio-e2e-missing-anchor-").FullName;
		try {
			PageGetResponse byName = await GetPageAsync(arrangeContext, page, environmentName, readDir);
			byName.Success.Should().BeTrue(because: $"get-page must succeed for '{page}'. Error: {byName.Error}");

			// Act
			PageGetResponse missing = await GetExactLayerAsync(arrangeContext, page, Guid.NewGuid().ToString(),
				byName.Page.PackageName, environmentName, exactDir);

			// Assert
			missing.Success.Should().BeFalse(because: "AC3: a layer that does not exist is an error");
			missing.Raw.Should().BeNull(because: "AC3: no empty body is generated for a missing layer");
			Directory.EnumerateFileSystemEntries(exactDir, "*", SearchOption.AllDirectories).Should().BeEmpty(
				because: "a refused exact read must not write the name-keyed .clio-pages baseline");
		} finally {
			TryDeleteDirectory(readDir);
			TryDeleteDirectory(exactDir);
		}
	}

	[Test]
	[Description("ENG-109662 AC3/AC4: live, get-page by schema-uid / package-name returns exactly the layer get-page resolved by name - its own stored body, which equals the blank body the arrange step saved, and its checksum - inline and without touching .clio-pages, and a layer that does not exist is an error, not a generated body.")]
	[AllureTag(PageGetTool.ToolName)]
	[AllureName("get-page reads an exact layer and refuses a missing one")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave, held by a SeededBlankPage lease; the arrange step saves the known blank body into its editable layer: a default get-page names the page's layer; an exact read of that layer from a separate anchor returns the blank body and the same checksum inline and writes no files there; an exact read of a random UId fails. Writes the stand: the arrange save and the lease reset. The missing-layer refusal also runs read-only in PageGetTool_Should_Refuse_Exact_Read_Of_Missing_Layer.")]
	public async Task PageGetTool_Should_Read_Exact_Layer_And_Refuse_Missing_Layer() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false - the seeded-page lease of the exact layer read may reset the page. "
				+ "The read-only missing-layer refusal runs in PageGetTool_Should_Refuse_Exact_Read_Of_Missing_Layer.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		string blankBody = SeededBlankPage.BuildBlankBody();
		const string page = SeededBlankPage.SchemaName;
		string seedDir = Directory.CreateTempSubdirectory("clio-e2e-exact-seed-").FullName;
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-exact-read-").FullName;
		string exactDir = Directory.CreateTempSubdirectory("clio-e2e-exact-anchor-").FullName;
		try {
			// The arrange step saves the blank body into the page's editable layer: the independent witness of the body
			// the exact read must return (tetiana-moshon's review of #2132). The lease does not do it: the first lease
			// of a test process leaves a page without an editable layer as it is (TeamCity build 16439874).
			PageGetResponse beforeSeed = await GetPageAsync(arrangeContext, page, environmentName, seedDir);
			beforeSeed.Success.Should().BeTrue(because: $"get-page must succeed for '{page}'. Error: {beforeSeed.Error}");
			PageUpdateResponse seeded = await UpdatePageAsync(arrangeContext, page, blankBody, environmentName, seedDir,
				force: true);
			seeded.Success.Should().BeTrue(because: $"the arrange step must save the blank body. Error: {seeded.Error}");
			seeded.NewChecksum.Should().NotBeNullOrWhiteSpace(
				because: "the seeded layer's checksum is how the reads below are tied to the arrange save");
			PageGetResponse byName = await GetPageAsync(arrangeContext, page, environmentName, readDir);
			byName.Success.Should().BeTrue(because: $"get-page must succeed for '{page}'. Error: {byName.Error}");
			string nameBody = await File.ReadAllTextAsync(byName.Files.BodyFile);

			// Act
			PageGetResponse exact = await GetExactLayerAsync(arrangeContext, page, byName.Page.SchemaUId,
				byName.Page.PackageName, environmentName, exactDir);
			PageGetResponse missing = await GetExactLayerAsync(arrangeContext, page, Guid.NewGuid().ToString(),
				byName.Page.PackageName, environmentName, exactDir);

			// Assert
			exact.Success.Should().BeTrue(because: $"the layer exists. Error: {exact.Error}");
			exact.Page.SchemaUId.Should().Be(byName.Page.SchemaUId, because: "the exact read names the layer it read");
			// get-page by name returns the editable layer - the page's layer stored in the design package - as raw.body
			// (and body.js), while page.schemaUId is the top layer of the hierarchy. The arrange step wrote the blank body
			// into the editable layer, so that layer's exact read must return exactly it.
			// Bodies are compared without line endings: on TeamCity the by-name read returned a layer with LF and the
			// exact read with CRLF (build 16438753).
			byName.Editable.EditableSchemaExists.Should().BeTrue(
				because: "the arrange step saved the blank body, so the page has an editable layer");
			byName.Editable.Checksum.Should().Be(seeded.NewChecksum,
				because: "get-page by name must resolve the layer the arrange step saved");
			string expectedBody = blankBody.ReplaceLineEndings("\n");
			bool editableIsTopLayer =
				string.Equals(byName.Editable.EditableSchemaUId, byName.Page.SchemaUId, StringComparison.OrdinalIgnoreCase);
			PageGetResponse exactEditable = editableIsTopLayer
				? exact
				// The editable layer is not the top one: read the editable layer exactly as well. Then only the editable
				// layer's body and checksum are verified below; the top layer's exact read is checked for Success and
				// SchemaUId only, because the test has no independent witness of a body it did not write.
				: await GetExactLayerAsync(arrangeContext, page, byName.Editable.EditableSchemaUId,
					byName.Page.DesignPackageName, environmentName, exactDir);
			exactEditable.Success.Should().BeTrue(because: $"the editable layer exists. Error: {exactEditable.Error}");
			exactEditable.Raw.Body.ReplaceLineEndings("\n").Should().Be(expectedBody,
				because: "the exact read of the editable layer returns its own stored body, which the arrange step wrote");
			nameBody.ReplaceLineEndings("\n").Should().Be(expectedBody,
				because: "get-page by name returns the editable (design-package) layer's body, which the arrange step wrote");
			exactEditable.Editable.Checksum.Should().Be(seeded.NewChecksum,
				because: "the exact read names the SysSchema row the arrange step saved");
			exact.Files.Should().BeNull(because: "an exact read writes no files");
			Directory.EnumerateFileSystemEntries(exactDir, "*", SearchOption.AllDirectories).Should().BeEmpty(
				because: "an exact read must not write the name-keyed .clio-pages baseline");
			missing.Success.Should().BeFalse(because: "AC3: a layer that does not exist is an error");
			missing.Raw.Should().BeNull(because: "AC3: no empty body is generated for a missing layer");
		} finally {
			TryDeleteDirectory(seedDir);
			TryDeleteDirectory(readDir);
			TryDeleteDirectory(exactDir);
		}
	}

	[Test]
	[Description("ENG-109662: live, a guarded create into a package that already holds the page's layer is refused as schema-created-externally; a dry run, nothing is written.")]
	[AllureTag(ToolName)]
	[AllureName("update-page guarded create refuses a target package that already holds the layer")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: a dry-run update-page with parent-* and target-package-uid = the page's own package must fail with conflict / schema-created-externally. Non-destructive.")]
	public async Task PageUpdateTool_Should_Refuse_Guarded_Create_When_Target_Package_Holds_Layer() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string page = SeededBlankPage.SchemaName;
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-guarded-create-").FullName;
		try {
			PageGetResponse byName = await GetPageAsync(arrangeContext, page, environmentName, readDir);
			byName.Success.Should().BeTrue(because: $"get-page must succeed for '{page}'. Error: {byName.Error}");
			string body = await File.ReadAllTextAsync(byName.Files.BodyFile);
			// get-page by name reports editable.checksum only for a layer in the design package, which the seeded page
			// may not have; a blank parent-checksum is an argument error, not the conflict asserted here. The top
			// layer's own checksum comes from the exact read.
			PageGetResponse topLayer = await GetExactLayerAsync(arrangeContext, page, byName.Page.SchemaUId,
				byName.Page.PackageName, environmentName, readDir);
			topLayer.Success.Should().BeTrue(because: $"the top layer exists. Error: {topLayer.Error}");
			string parentChecksum = topLayer.Editable.Checksum;
			parentChecksum.Should().NotBeNullOrWhiteSpace(because: "the guarded create needs the replaced layer's checksum");

			// Act
			PageUpdateResponse intoOwnPackage = await GuardedCreateAsync(arrangeContext, page, body, environmentName,
				readDir, byName.Page.PackageUId, byName.Page.SchemaUId, byName.Page.PackageName, parentChecksum);

			// Assert
			intoOwnPackage.Success.Should().BeFalse(because: "the page's own package already holds its layer");
			intoOwnPackage.Conflict.Should().BeTrue(
				because: $"the refusal travels as a machine-readable conflict. Error: {intoOwnPackage.Error}");
			intoOwnPackage.ConflictDetails.Reason.Should().Be("schema-created-externally",
				because: "a guarded create never writes into an existing schema");
			intoOwnPackage.Error.Should().Contain("Nothing was written", because: "the caller must know nothing was created");
		} finally {
			TryDeleteDirectory(readDir);
		}
	}

	[Test]
	[Description("ENG-109662 AC1/AC2: live, against the OOTB BlankPageTemplate (one layer in a platform package, no layer in its design package), a guarded create dry run is refused as parent-checksum-mismatch for a wrong checksum and as parent-changed for a wrong parent package, and passes with the parent identity and checksum an exact get-page read returned. Dry runs only, nothing is written.")]
	[AllureTag(ToolName)]
	[AllureName("update-page guarded create checks the replaced layer")]
	[AllureDescription("get-page BlankPageTemplate names the top layer and the design package; get-page schema-uid/package-name of that layer gives its checksum; three dry-run update-page calls with target-package-uid = the design package and parent-* = (layer, wrong checksum), (wrong package, checksum), (layer, checksum) must give conflict parent-checksum-mismatch, conflict parent-changed, and success with conflictCheck applied. Non-destructive.")]
	public async Task PageUpdateTool_Should_Check_The_Replaced_Layer_In_A_Guarded_Create_DryRun() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string page = "BlankPageTemplate";
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-guarded-parent-").FullName;
		try {
			PageGetResponse byName = await GetPageAsync(arrangeContext, page, environmentName, readDir);
			if (!byName.Success || byName.Page.WillCreateReplacingInDesignPackage != true) {
				Assert.Ignore($"'{page}' has no read-only top layer below its design package on this stand. Error: {byName.Error}");
			}
			string body = await File.ReadAllTextAsync(byName.Files.BodyFile);
			string parentUId = byName.Page.SchemaUId;
			string parentPackage = byName.Page.PackageName;
			string designPackageUId = byName.Page.DesignPackageUId;
			PageGetResponse parent = await GetExactLayerAsync(arrangeContext, page, parentUId, parentPackage,
				environmentName, readDir);
			parent.Success.Should().BeTrue(because: $"the top layer exists. Error: {parent.Error}");
			string parentChecksum = parent.Editable.Checksum;

			// Act
			PageUpdateResponse wrongChecksum = await GuardedCreateAsync(arrangeContext, page, body, environmentName,
				readDir, designPackageUId, parentUId, parentPackage, "0000");
			PageUpdateResponse wrongPackage = await GuardedCreateAsync(arrangeContext, page, body, environmentName,
				readDir, designPackageUId, parentUId, "UsrNoSuchPackage", parentChecksum);
			PageUpdateResponse matching = await GuardedCreateAsync(arrangeContext, page, body, environmentName,
				readDir, designPackageUId, parentUId, parentPackage, parentChecksum);

			// Assert
			wrongChecksum.Conflict.Should().BeTrue(because: "AC2: a changed parent checksum refuses the create");
			wrongChecksum.ConflictDetails.Reason.Should().Be("parent-checksum-mismatch", because: "only the checksum differs");
			wrongChecksum.Error.Should().Contain("Nothing was written", because: "AC2: nothing is created");
			wrongPackage.Conflict.Should().BeTrue(because: "AC2: a changed parent identity refuses the create");
			wrongPackage.ConflictDetails.Reason.Should().Be("parent-changed", because: "the parent is identified by UId and package");
			matching.Success.Should().BeTrue(because: $"AC1: the parent still matches. Error: {matching.Error}");
			matching.ConflictCheck.Should().Be("applied", because: "the dry run checked the replaced layer");
		} finally {
			TryDeleteDirectory(readDir);
		}
	}

	[Test]
	[Description("ENG-109662 AC1/AC5: live, on the configured disposable sandbox, a guarded create writes the replacing schema of a disposable page into a fixture package that depends on Custom, and the exact read of that layer returns the checksum the save reported. Destructive; the replacing layer, the fixture package and the page are removed afterwards.")]
	[AllureTag(ToolName)]
	[AllureName("update-page guarded create writes the replacing schema into a fixture package")]
	[AllureDescription("On the configured sandbox: (1) create-package makes a disposable package that depends on Custom; (2) page-create makes a disposable blank page in Custom; (3) get-page captures its body, and get-page schema-uid/package-name gives the Custom layer checksum; (4) a real guarded update-page with target-package-uid = the fixture package and the matching parent-* writes the replacing schema and reports parent-checked and newChecksum; (5) get-page schema-uid/package-name of the created layer returns that newChecksum. Cleanup deletes the replacing layer, the package and the page.")]
	public async Task PageUpdateTool_Should_Create_The_Replacing_Schema_In_A_Fixture_Package_When_The_Parent_Still_Matches() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false - skipping the guarded create test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var context = Arrange(TimeSpan.FromMinutes(8));
		string suffix = Guid.NewGuid().ToString("N")[..10];
		string schemaName = "UsrGrdPage" + suffix;
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-guarded-create-").FullName;
		string? fixturePackageName = null;
		try {
			CallToolResult packageCall = await context.Session.CallDestructiveAsync(CreatePackageTool.CreatePackageToolName,
				new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = "ClioE2EGrd" + suffix,
					["dependencies"] = new[] { "Custom" }
				},
				context.CancellationTokenSource.Token);
			packageCall.IsError.Should().NotBeTrue(because: "create-package returns a structured result");
			CreatePackageResponse fixturePackage = EntitySchemaStructuredResultParser.Extract<CreatePackageResponse>(packageCall);
			fixturePackage.Success.Should().BeTrue(because: $"the fixture package depends on Custom. Error: {fixturePackage.Error}");
			fixturePackageName = fixturePackage.PackageName;

			CallToolResult created = await context.Session.CallToolAsync(PageCreateTool.ToolName,
				new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName, ["template"] = "BlankPageTemplate",
					["package-name"] = "Custom", ["environment-name"] = environmentName
				} }, context.CancellationTokenSource.Token);
			EntitySchemaStructuredResultParser.Extract<PageCreateResponse>(created).Success.Should().BeTrue(
				because: "a disposable page in Custom is the parent of the replacing schema");

			// Act
			PageGetResponse byName = await GetPageAsync(context, schemaName, environmentName, readDir);
			byName.Success.Should().BeTrue(because: $"get-page must read the disposable page. Error: {byName.Error}");
			string body = await File.ReadAllTextAsync(byName.Files.BodyFile);
			string parentUId = byName.Page.SchemaUId;
			string parentPackage = byName.Page.PackageName;
			PageGetResponse parent = await GetExactLayerAsync(context, schemaName, parentUId, parentPackage,
				environmentName, readDir);
			parent.Success.Should().BeTrue(because: $"the parent layer exists. Error: {parent.Error}");
			PageUpdateResponse guarded = await GuardedCreateAsync(context, schemaName, body, environmentName,
				readDir, fixturePackage.PackageUId, parentUId, parentPackage, parent.Editable.Checksum, dryRun: false);

			// Assert
			guarded.Success.Should().BeTrue(because: $"AC1: the parent still matches. Error: {guarded.Error}");
			guarded.Conflict.Should().BeFalse(because: "the create was not refused");
			guarded.SavedPackageUId.Should().Be(fixturePackage.PackageUId,
				because: "the replacing schema is created in the target package");
			Guid.TryParse(guarded.SavedSchemaUId, out _).Should().BeTrue(
				because: "the response names the UId of the created layer");
			guarded.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeParentChecked,
				because: "the parent was re-checked right before the save");
			guarded.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied, because: "the create was checked");
			guarded.NewChecksum.Should().NotBeNullOrWhiteSpace(
				because: "the caller needs the new layer's checksum for its next guarded write");
			PageGetResponse createdLayer = await GetExactLayerAsync(context, schemaName, guarded.SavedSchemaUId,
				fixturePackage.PackageName, environmentName, readDir);
			createdLayer.Success.Should().BeTrue(because: $"the created layer is readable. Error: {createdLayer.Error}");
			createdLayer.Editable.Checksum.Should().Be(guarded.NewChecksum,
				because: "newChecksum is read from the row the save wrote");
		} finally {
			if (fixturePackageName is not null) {
				await TryRunCleanupAsync(settings, ["delete-schema", schemaName, "--remote", "--package-name",
					fixturePackageName, "-e", environmentName], "replacing layer");
				await TryRunCleanupAsync(settings, ["delete-pkg-remote", fixturePackageName, "-e", environmentName],
					"fixture package");
			}
			await TryDeleteDisposablePageAsync(settings, schemaName, environmentName);
			TryDeleteDirectory(readDir);
		}
	}

	private static async Task TryRunCleanupAsync(McpE2ESettings settings, string[] arguments, string what) {
		// Best effort: a failed cleanup must not hide the test's own outcome; the output says what was left behind.
		try {
			using CancellationTokenSource cleanupCts = new(TimeSpan.FromMinutes(2));
			ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(settings, arguments,
				cancellationToken: cleanupCts.Token);
			if (result.ExitCode != 0) {
				TestContext.Progress.WriteLine(
					$"Cleanup of the {what} failed (exit {result.ExitCode}): {result.StandardOutput} {result.StandardError}");
			}
		} catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException
			or System.ComponentModel.Win32Exception or IOException) {
			TestContext.Progress.WriteLine($"Cleanup of the {what} failed: {exception.Message}");
		}
	}

	private static async Task<PageGetResponse> GetExactLayerAsync(ArrangeContext arrangeContext, string schemaName,
		string schemaUId, string packageName, string environmentName, string outputDirectory) {
		CallToolResult result = await arrangeContext.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["schema-uid"] = schemaUId,
					["package-name"] = packageName,
					["environment-name"] = environmentName,
					["output-directory"] = outputDirectory
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(because: "get-page must return a structured payload, not an MCP transport error");
		return EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);
	}

	[Test]
	[Description("ENG-109662 reopen: live, against the OOTB BlankPageTemplate, a guarded create dry run whose target package is one the parent's package depends on (so the target ranks below the parent's package) is refused as parent-changed and names the target package, even though the parent identity and checksum match. Dry run only, nothing is written.")]
	[AllureTag(ToolName)]
	[AllureName("update-page guarded create refuses a target package that ranks below the parent's package")]
	[AllureDescription("get-page BlankPageTemplate names the top layer; get-page schema-uid/package-name gives its checksum; a SysPackageDependency read picks a package the parent's package depends on; a dry-run update-page with that package as target-package-uid and the matching parent-* must give conflict parent-changed with targetPackageName set. Non-destructive.")]
	public async Task PageUpdateTool_Should_Refuse_Guarded_Create_When_Target_Package_Does_Not_Depend_On_Parent_Package() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string page = "BlankPageTemplate";
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-guarded-dependency-").FullName;
		try {
			PageGetResponse byName = await GetPageAsync(arrangeContext, page, environmentName, readDir);
			if (!byName.Success || byName.Page.WillCreateReplacingInDesignPackage != true) {
				Assert.Ignore($"'{page}' has no read-only top layer below its design package on this stand. Error: {byName.Error}");
			}
			string body = await File.ReadAllTextAsync(byName.Files.BodyFile);
			string parentUId = byName.Page.SchemaUId;
			string parentPackage = byName.Page.PackageName;
			PageGetResponse parent = await GetExactLayerAsync(arrangeContext, page, parentUId, parentPackage,
				environmentName, readDir);
			parent.Success.Should().BeTrue(because: $"the top layer exists. Error: {parent.Error}");
			(string lowerPackageUId, string lowerPackageName) =
				await ResolveADependencyOfPackageAsync(settings, environmentName, parentPackage, arrangeContext);

			// Act
			PageUpdateResponse refused = await GuardedCreateAsync(arrangeContext, page, body, environmentName,
				readDir, lowerPackageUId, parentUId, parentPackage, parent.Editable.Checksum);

			// Assert
			if (refused.ConflictDetails?.Reason == "schema-created-externally") {
				Assert.Ignore($"'{lowerPackageName}' holds a layer of '{page}' on this stand, so it cannot test the dependency check.");
			}
			refused.Conflict.Should().BeTrue(
				because: $"a layer in '{lowerPackageName}' would rank below '{parentPackage}' instead of replacing it. Error: {refused.Error}");
			refused.ConflictDetails.Reason.Should().Be("parent-changed",
				because: "the docs promise parent-changed for a target that does not rank above the parent's package");
			refused.ConflictDetails.TargetPackageName.Should().BeEquivalentTo(lowerPackageName,
				because: "the refusal names the package that ranks too low");
			refused.Error.Should().Contain("Nothing was written", because: "the refused create writes nothing");
		} finally {
			TryDeleteDirectory(readDir);
		}
	}

	[Test]
	[Description("ENG-109662 retest: live, against the OOTB BlankPageTemplate, a guarded create dry run into the design package get-page proposes (usually Custom, which depends on CrtCore only but ranks above the parent's package by HierarchyLevel) passes the guard. Dry run only, nothing is written.")]
	[AllureTag(ToolName)]
	[AllureName("update-page guarded create accepts the design package get-page proposes")]
	[AllureDescription("get-page BlankPageTemplate names the top layer and the design package; get-page schema-uid/package-name gives the top layer's checksum; a dry-run update-page with the design package as target-package-uid and the matching parent-* must succeed without a conflict. Non-destructive.")]
	public async Task PageUpdateTool_Should_Accept_Guarded_Create_Into_The_Proposed_Design_Package() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string page = "BlankPageTemplate";
		string readDir = Directory.CreateTempSubdirectory("clio-e2e-guarded-design-package-").FullName;
		try {
			PageGetResponse byName = await GetPageAsync(arrangeContext, page, environmentName, readDir);
			if (!byName.Success || byName.Page.WillCreateReplacingInDesignPackage != true
				|| string.IsNullOrWhiteSpace(byName.Page.DesignPackageUId)) {
				Assert.Ignore($"'{page}' has no read-only top layer below its design package on this stand. Error: {byName.Error}");
			}
			string body = await File.ReadAllTextAsync(byName.Files.BodyFile);
			string parentUId = byName.Page.SchemaUId;
			string parentPackage = byName.Page.PackageName;
			PageGetResponse parent = await GetExactLayerAsync(arrangeContext, page, parentUId, parentPackage,
				environmentName, readDir);
			parent.Success.Should().BeTrue(because: $"the top layer exists. Error: {parent.Error}");

			// Act
			PageUpdateResponse accepted = await GuardedCreateAsync(arrangeContext, page, body, environmentName,
				readDir, byName.Page.DesignPackageUId, parentUId, parentPackage, parent.Editable.Checksum);

			// Assert
			accepted.Conflict.Should().BeFalse(
				because: $"a replacing layer in design package '{byName.Page.DesignPackageName}' ranks above '{parentPackage}'. "
					+ $"Error: {accepted.Error}");
			accepted.Success.Should().BeTrue(because: $"the dry run passes the guard. Error: {accepted.Error}");
		} finally {
			TryDeleteDirectory(readDir);
		}
	}

	private static async Task<(string UId, string Name)> ResolveADependencyOfPackageAsync(McpE2ESettings settings,
		string environmentName, string packageName, ArrangeContext arrangeContext) {
		string query = JsonSerializer.Serialize(new {
			rootSchemaName = "SysPackageDependency",
			operationType = 0,
			rowCount = 1,
			columns = new {
				items = new Dictionary<string, object> {
					["UId"] = new { expression = new { expressionType = 0, columnPath = "DependOnPackage.UId" } },
					["Name"] = new { expression = new { expressionType = 0, columnPath = "DependOnPackage.Name" } }
				}
			},
			filters = new {
				rootSchemaName = "SysPackageDependency", filterType = 6, logicalOperation = 0, isEnabled = true,
				items = new Dictionary<string, object> {
					["byPackage"] = new {
						filterType = 1, comparisonType = 3, isEnabled = true, dataValueType = 1,
						leftExpression = new { expressionType = 0, columnPath = "SysPackage.Name" },
						rightExpression = new { expressionType = 2, parameter = new { dataValueType = 1, value = packageName } }
					}
				}
			}
		});
		ClioCliCommandResult queried = await ClioCliCommandRunner.RunAsync(settings, [
			"call-service", "-e", environmentName, "--service-path", "DataService/json/SyncReply/SelectQuery", "-b", query
		], cancellationToken: arrangeContext.CancellationTokenSource.Token);
		queried.ExitCode.Should().Be(0,
			because: $"the test needs a package below '{packageName}'; output: {queried.StandardOutput} {queried.StandardError}");
		using JsonDocument answer = JsonDocument.Parse(queried.StandardOutput[queried.StandardOutput.IndexOf('{')..]);
		JsonElement rows = answer.RootElement.GetProperty("rows");
		if (rows.GetArrayLength() == 0) {
			Assert.Ignore($"Package '{packageName}' depends on no package on this stand.");
		}
		return (rows[0].GetProperty("UId").GetString()!, rows[0].GetProperty("Name").GetString()!);
	}

	private static async Task<PageUpdateResponse> GuardedCreateAsync(ArrangeContext arrangeContext,
		string schemaName, string body, string environmentName, string outputDirectory, string targetPackageUId,
		string parentSchemaUId, string parentPackageName, string parentChecksum, bool dryRun = true) {
		CallToolResult result = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["body"] = body,
					["dry-run"] = dryRun,
					["environment-name"] = environmentName,
					["output-directory"] = outputDirectory,
					["target-package-uid"] = targetPackageUId,
					["parent-schema-uid"] = parentSchemaUId,
					["parent-package-name"] = parentPackageName,
					["parent-checksum"] = parentChecksum
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(because: "update-page must return a structured payload, not an MCP transport error");
		return EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(result);
	}

	[Test]
	[Description("ENG-108457 AC2/AC4 review: live, a page whose server checksum is verified blank, with a get-page baseline for that same page, is refused under require-checksum as checksum-unavailable and the stored page is left unchanged. The test that runs from an empty anchor stops at checksum-missing before any server checksum is read, so it cannot see this branch regress to an unchecked save.")]
	[AllureTag(ToolName)]
	[AllureName("update-page require-checksum refuses a page whose server checksum is blank")]
	[AllureDescription("On the configured sandbox: (1) page-create makes a disposable blank page in Custom; (2) get-page captures its baseline; (3) execute-sql-script blanks SysSchema.Checksum of that page and a SELECT verifies it is blank; (4) a real (not dry-run) update-page from the baseline anchor with the baseline checksum and require-checksum must fail with conflict:true / checksum-unavailable; (5) get-page proves the stored body does not carry the probe container.")]
	public async Task PageUpdateTool_Should_Refuse_Save_As_ChecksumUnavailable_When_RequireChecksum_And_Server_Checksum_Is_Blank() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping the blank-checksum require-checksum test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		string schemaName = "UsrReqCs" + Guid.NewGuid().ToString("N")[..12];
		await using var context = Arrange(TimeSpan.FromMinutes(5));
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-require-blank-session-").FullName;
		string verifyDir = Directory.CreateTempSubdirectory("clio-e2e-require-blank-verify-").FullName;
		string sqlDir = Directory.CreateTempSubdirectory("clio-e2e-require-blank-sql-").FullName;
		try {
			CallToolResult created = await context.Session.CallToolAsync(PageCreateTool.ToolName,
				new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName, ["template"] = "BlankPageTemplate",
					["package-name"] = "Custom", ["environment-name"] = environmentName
				} }, context.CancellationTokenSource.Token);
			EntitySchemaStructuredResultParser.Extract<PageCreateResponse>(created).Success.Should().BeTrue(
				because: "a disposable page keeps the blanked checksum away from every shared page");
			PageGetResponse getResponse = await GetPageAsync(context, schemaName, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the new page '{schemaName}'. Error: {getResponse.Error}");
			string originalBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
			string? baselineChecksum = getResponse.Editable?.Checksum;
			string? schemaUId = getResponse.Editable?.EditableSchemaUId;
			baselineChecksum.Should().NotBeNullOrWhiteSpace(
				because: "the baseline must hold a checksum, so the refusal comes from the blank server value and not from a missing baseline");
			Guid.TryParse(schemaUId, out _).Should().BeTrue(
				because: "the editable schema UId selects the row whose checksum is blanked");
			await ExecuteSqlAsync(context, environmentName,
				$"UPDATE \"SysSchema\" SET \"Checksum\" = '' WHERE \"UId\" = '{schemaUId}'", destination: null);
			string checksumFile = Path.Combine(sqlDir, "checksum.json");
			await ExecuteSqlAsync(context, environmentName,
				$"SELECT \"Checksum\" AS value FROM \"SysSchema\" WHERE \"UId\" = '{schemaUId}'", checksumFile);
			using (JsonDocument checksumRows = JsonDocument.Parse(await File.ReadAllTextAsync(checksumFile))) {
				checksumRows.RootElement.GetArrayLength().Should().Be(1,
					because: "the SELECT must find the page row the UPDATE blanked");
				JsonElement value = checksumRows.RootElement[0].GetProperty("value");
				(value.ValueKind == JsonValueKind.Null || string.IsNullOrWhiteSpace(value.GetString())).Should().BeTrue(
					because: "the server checksum must be verified blank before the save is attempted");
			}

			// Act
			PageUpdateResponse response = await UpdatePageAsync(
				context, schemaName, BodyWithContainer(originalBody, "UsrE2ERequireBlankContainer"),
				environmentName, sessionDir, checksum: baselineChecksum, requireChecksum: true);
			PageGetResponse afterRefusal = await GetPageAsync(context, schemaName, environmentName, verifyDir);
			string bodyAfterRefusal = await File.ReadAllTextAsync(afterRefusal.Files.BodyFile);

			// Assert
			response.Success.Should().BeFalse(because: "AC2: require-checksum forbids a save it cannot check");
			response.Conflict.Should().BeTrue(
				because: $"the refusal must travel as a machine-readable conflict. Error: {response.Error}");
			response.ConflictDetails.Reason.Should().Be("checksum-unavailable",
				because: "a baseline exists, so the refusal must name the blank server checksum");
			response.ConflictGuarantee.Should().BeNull(because: "no guarantee is reported for a save that was not sent");
			bodyAfterRefusal.Should().NotContain("UsrE2ERequireBlankContainer",
				because: "the refused save must leave the stored page unchanged");
		} finally {
			// The page carries a deliberately blanked SysSchema.Checksum, so it must not stay on the shared stand.
			await TryDeleteDisposablePageAsync(settings, schemaName, environmentName);
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(verifyDir);
			TryDeleteDirectory(sqlDir);
		}
	}

	private static async Task TryDeleteDisposablePageAsync(
			McpE2ESettings settings, string schemaName, string environmentName) {
		// Best effort: a failed cleanup must not hide the test's own outcome. The package guard keeps the delete
		// on the disposable layer this test created in Custom.
		try {
			using CancellationTokenSource cleanupCts = new(TimeSpan.FromMinutes(2));
			ClioCliCommandResult deleted = await ClioCliCommandRunner.RunAsync(
				settings,
				["delete-schema", schemaName, "--remote", "--package-name", "Custom", "-e", environmentName],
				cancellationToken: cleanupCts.Token);
			if (deleted.ExitCode != 0) {
				TestContext.Progress.WriteLine(
					$"Cleanup of the disposable page '{schemaName}' failed (exit {deleted.ExitCode}): "
					+ $"{deleted.StandardOutput} {deleted.StandardError}");
			}
		} catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException
			or System.ComponentModel.Win32Exception or IOException) {
			TestContext.Progress.WriteLine($"Cleanup of the disposable page '{schemaName}' failed: {exception.Message}");
		}
	}

	private static async Task ExecuteSqlAsync(
			ArrangeContext context, string environmentName, string sql, string? destination) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["script"] = sql
		};
		if (destination is not null) {
			args["view"] = "json";
			args["destination-path"] = destination;
			args["silent"] = true;
		}
		CallToolResult result = await context.Session.CallToolAsync(ExecuteSqlScriptTool.ToolName,
			new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(result);
		result.IsError.Should().NotBeTrue(because: $"the SQL step must not fail at the MCP transport: {sql}");
		execution.ExitCode.Should().Be(0, because: $"the SQL step must succeed: {sql}. Output: " +
			string.Join(" | ", (execution.Output ?? []).Select(message => $"{message.MessageType}: {message.Value}")));
	}

	[Test]
	[Description("ENG-108457 AC1/AC4: live, with require-checksum an edit committed between the agent's get-page and its save makes the save fail with a checksum-mismatch conflict and nothing is overwritten; a save on a fresh checksum succeeds and reports conflictGuarantee recheck-before-save. This covers the option's wiring over the real server; the narrower check-to-save window cannot be hit from a test and is covered by the unit tests of the pre-save re-check.")]
	[AllureTag(ToolName)]
	[AllureName("update-page require-checksum refuses a stale save and reports its guarantee")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: (1) get-page captures the checksum; (2) an out-of-band update-page from another anchor changes the page; (3) update-page with the stale checksum and require-checksum must fail with conflict:true / checksum-mismatch, and the page must still hold the out-of-band body; (4) after a fresh get-page, the same save with its checksum must succeed with conflictGuarantee recheck-before-save, restoring the seed body. The check-to-save window itself cannot be hit deterministically from a test; unit tests cover the re-check.")]
	public async Task PageUpdateTool_Should_Refuse_Stale_Save_And_Report_Guarantee_When_RequireChecksum() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive update-page require-checksum test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-require-session-").FullName;
		string outOfBandDir = Directory.CreateTempSubdirectory("clio-e2e-require-oob-").FullName;
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			string originalBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
			string staleChecksum = getResponse.Editable.Checksum;
			staleChecksum.Should().NotBeNullOrWhiteSpace(
				because: "the seeded page must have a server checksum for require-checksum to compare with");
			PageUpdateResponse outOfBandResponse = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithContainer(originalBody, "UsrE2ERequireOobContainer"),
				environmentName, outOfBandDir);
			outOfBandResponse.Success.Should().BeTrue(
				because: $"the simulated out-of-band save must succeed to set up the conflict. Error: {outOfBandResponse.Error}");

			// Act
			PageUpdateResponse staleResponse = await UpdatePageAsync(
				arrangeContext, savePage, originalBody, environmentName, sessionDir,
				checksum: staleChecksum, requireChecksum: true);
			PageGetResponse afterRefusal = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			string bodyAfterRefusal = await File.ReadAllTextAsync(afterRefusal.Files.BodyFile);
			PageUpdateResponse freshResponse = await UpdatePageAsync(
				arrangeContext, savePage, originalBody, environmentName, sessionDir,
				checksum: afterRefusal.Editable.Checksum, requireChecksum: true);

			// Assert
			staleResponse.Success.Should().BeFalse(because: "AC1: the page changed after the agent read it");
			staleResponse.Conflict.Should().BeTrue(
				because: $"the refusal must be a machine-readable conflict. Error: {staleResponse.Error}");
			staleResponse.ConflictDetails.Reason.Should().Be("checksum-mismatch",
				because: "the out-of-band save bumped SysSchema.Checksum");
			bodyAfterRefusal.Should().Contain("UsrE2ERequireOobContainer",
				because: "AC1: the refused save must not overwrite the out-of-band edit");
			freshResponse.Success.Should().BeTrue(
				because: $"a save on the fresh checksum must go through. Error: {freshResponse.Error}");
			freshResponse.ConflictGuarantee.Should().Be("recheck-before-save",
				because: "the response must state which guarantee the save got");
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(outOfBandDir);
		}
	}

	[Test]
	[Description("Issue #1741: a target-package-uid that names the design package get-page resolved must keep the external-modification check. The meta.json baseline is rewritten to the state get-page records before an editable schema exists, while the schema does exist, which is what a schema created by someone else after get-page looks like: the same dry-run save must be refused as schema-created-externally with and without the selector. With no baseline at all, the selector save must warn that no baseline was found instead of claiming a redirect.")]
	[AllureTag(ToolName)]
	[AllureName("update-page keeps the conflict check when target-package-uid names the resolved design package")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: (1) get-page anchored at a temp directory; (2) its meta.json baseline is rewritten to editableSchemaExists:false; (3) a dry-run update-page without a selector and one with target-package-uid = page.designPackageUId (upper-case) must both fail with conflict:true / schema-created-externally; (4) a dry-run update-page with the same selector from an empty anchor must succeed and warn that no .clio-pages baseline was found, without saying the selector redirected the write. Non-destructive by construction: only dry runs reach the stand and only a local meta.json is rewritten, so this needs no AllowDestructiveMcpTests opt-in.")]
	public async Task PageUpdateTool_Should_Keep_Conflict_Check_When_TargetPackageUid_Names_The_Resolved_Design_Package() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-selector-session-").FullName;
		string emptyAnchorDir = Directory.CreateTempSubdirectory("clio-e2e-selector-empty-").FullName;
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			getResponse.Editable.EditableSchemaExists.Should().BeTrue(
				because: "the seeded page owns its schema, which is what makes the rewritten baseline stand for a schema created after get-page");
			string designPackageUId = getResponse.Page.DesignPackageUId;
			designPackageUId.Should().NotBeNullOrWhiteSpace(
				because: "get-page must report the design package the target-package-uid is compared with");
			string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
			System.Text.Json.Nodes.JsonNode meta =
				System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(getResponse.Files.MetaFile))!;
			System.Text.Json.Nodes.JsonObject baseline = meta["baseline"]!.AsObject();
			baseline["editableSchemaExists"] = false;
			baseline.Remove("editableSchemaUId");
			baseline.Remove("checksum");
			baseline.Remove("modifiedOn");
			await File.WriteAllTextAsync(getResponse.Files.MetaFile, meta.ToJsonString());

			// Act
			PageUpdateResponse withoutSelector = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, sessionDir, dryRun: true);
			PageUpdateResponse withSelector = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, sessionDir,
				targetPackageUId: designPackageUId.ToUpperInvariant(), dryRun: true);
			PageUpdateResponse withoutBaseline = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, emptyAnchorDir,
				targetPackageUId: designPackageUId, dryRun: true);

			// Assert
			withoutSelector.Conflict.Should().BeTrue(
				because: "the baseline recorded no editable schema, but the design package now holds one");
			withoutSelector.ConflictDetails.Reason.Should().Be("schema-created-externally",
				because: "that is the conflict the absent-schema baseline exists to report");
			withSelector.Conflict.Should().BeTrue(
				because: $"target-package-uid names the design package get-page resolved, so nothing is redirected and the check must still run. Warnings: {string.Join(" | ", withSelector.Warnings ?? [])}");
			withSelector.ConflictDetails.Reason.Should().Be("schema-created-externally",
				because: "the selector names the same write, so it must get the same verdict as the save without it");
			withoutBaseline.Success.Should().BeTrue(
				because: $"with no baseline there is nothing to compare, so the dry run proceeds. Error: {withoutBaseline.Error}");
			(withoutBaseline.Warnings ?? []).Should().Contain(warning => warning.Contains("no .clio-pages baseline"),
				because: "the caller must learn that the check did not run because no baseline was found");
			(withoutBaseline.Warnings ?? []).Should().NotContain(warning => warning.Contains("redirect the write"),
				because: "a selector that names the resolved design package does not redirect anything");
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(emptyAnchorDir);
		}
	}

	[Test]
	[Description("ENG-103711 (scenario B5): after a target-package-uid save clio states the actual outcome instead of the pre-save condition. With the get-page baseline intact the selector resolves to the page it describes and the dry run reports conflictCheck: applied and that the check WAS applied. With the baseline's schema UId rewritten to another schema the same selector resolves elsewhere, so the dry run reports conflictCheck: not-applied and a warning that the save was NOT checked, naming where the write went and asking to tell the user.")]
	[AllureTag(ToolName)]
	[AllureName("update-page states whether a target-package-uid save was checked for conflicts")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: (1) get-page anchored at a temp directory; (2) a dry-run update-page with target-package-uid = page.designPackageUId must report conflictCheck: applied and say the check WAS applied; (3) the meta.json baseline's editableSchemaUId is rewritten to a random GUID, so it describes another schema; (4) the same dry run must succeed with conflictCheck: not-applied and warn that the save was NOT checked for conflicts, naming the resolved editable schema, without repeating the 'applied only if' condition. Non-destructive by construction: only dry runs reach the stand and only a local meta.json is rewritten, so this needs no AllowDestructiveMcpTests opt-in.")]
	public async Task PageUpdateTool_Should_State_Whether_A_TargetPackageUid_Save_Was_Checked() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-check-outcome-").FullName;
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			string designPackageUId = getResponse.Page.DesignPackageUId;
			string editableSchemaUId = getResponse.Editable.EditableSchemaUId;
			designPackageUId.Should().NotBeNullOrWhiteSpace(
				because: "get-page must report the design package the target-package-uid names");
			editableSchemaUId.Should().NotBeNullOrWhiteSpace(
				because: "the seeded page owns its schema, which the selector resolves to");
			string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);

			// Act
			PageUpdateResponse checkedSave = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, sessionDir,
				targetPackageUId: designPackageUId, dryRun: true);
			System.Text.Json.Nodes.JsonNode meta =
				System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(getResponse.Files.MetaFile))!;
			meta["baseline"]!.AsObject()["editableSchemaUId"] = Guid.NewGuid().ToString();
			await File.WriteAllTextAsync(getResponse.Files.MetaFile, meta.ToJsonString());
			PageUpdateResponse uncheckedSave = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, sessionDir,
				targetPackageUId: designPackageUId, dryRun: true);

			// Assert
			checkedSave.Success.Should().BeTrue(
				because: $"the baseline matches the server, so the dry run proceeds. Error: {checkedSave.Error}");
			checkedSave.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
				because: "the selector resolved to the page the baseline describes, so it was compared");
			(checkedSave.Warnings ?? []).Should().Contain(warning => warning.Contains("conflict check WAS applied"),
				because: $"the caller must learn the save was protected. Warnings: {string.Join(" | ", checkedSave.Warnings ?? [])}");
			uncheckedSave.Success.Should().BeTrue(
				because: $"a baseline describing another schema is not a conflict. Error: {uncheckedSave.Error}");
			uncheckedSave.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
				because: "the baseline describes another schema, so nothing was compared");
			(uncheckedSave.Warnings ?? []).Should().Contain(warning => warning.Contains("was NOT checked for conflicts")
					&& warning.Contains(editableSchemaUId, StringComparison.OrdinalIgnoreCase)
					&& warning.Contains("Tell the user"),
				because: $"the caller must be told as a fact that the save was unchecked and where it went. Warnings: {string.Join(" | ", uncheckedSave.Warnings ?? [])}");
			(uncheckedSave.Warnings ?? []).Should().NotContain(warning => warning.Contains("applied only if"),
				because: "the condition is resolved and must not reach the caller as a general note");
		} finally {
			TryDeleteDirectory(sessionDir);
		}
	}

	[Test]
	[Description("An update-page with no baseline, no checksum and no selector proceeds and warns that external-modification detection did not run, naming the missing baseline as the cause.")]
	[AllureTag(ToolName)]
	[AllureName("update-page warns that the conflict check did not run when no baseline exists")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: get-page reads the body into one temp directory, then a dry-run update-page without a selector or checksum is anchored at an empty directory. It must succeed and carry the 'External-modification detection did not run' warning that names the missing .clio-pages baseline. Only a dry run reaches the stand, so this needs no AllowDestructiveMcpTests opt-in.")]
	public async Task PageUpdateTool_Should_Warn_That_Detection_Did_Not_Run_When_No_Baseline_Exists() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-nobaseline-session-").FullName;
		string emptyAnchorDir = Directory.CreateTempSubdirectory("clio-e2e-nobaseline-empty-").FullName;
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);

			// Act
			PageUpdateResponse response = await UpdatePageAsync(
				arrangeContext, savePage, body, environmentName, emptyAnchorDir, dryRun: true);

			// Assert
			response.Success.Should().BeTrue(
				because: $"the warning never refuses the save. Error: {response.Error}");
			(response.Warnings ?? []).Should().Contain(
				warning => warning.Contains("External-modification detection did not run")
					&& warning.Contains("no .clio-pages baseline"),
				because: "the caller must learn the save was unchecked and why");
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(emptyAnchorDir);
		}
	}

	[Test]
	[Description("AC-1 behavioural round trip (PR #1356 review): get-page's `editable.checksum` is passed verbatim as update-page's `checksum` on two consecutive pinned saves, both of which must report conflict:false, and the checksum get-page returns after a save must be byte-identical to the `newChecksum` that save reported. The stale first baseline is then re-sent and must be refused with reason `checksum-mismatch` without landing a save. This is the exact reproduction in issue #1320; the contract test above only asserts that the served description mentions `checksum`.")]
	[AllureTag(ToolName)]
	[AllureName("update-page round-trips get-page's checksum through two consecutive pinned saves")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave on a real stand: (1) get-page captures editable.checksum; (2) update-page pins that value via `checksum` and must save with conflict:false; (3) get-page again and its editable.checksum must equal the newChecksum the save reported - the byte-for-byte equality between the value get-page hands out and the value the update comparison performs StringComparison.Ordinal against; (4) a second update-page pinned to the fresh checksum must also save with conflict:false, which no existing test drives; (5) re-sending the now-stale first baseline must fail with conflict:true / checksum-mismatch and must not change the server checksum. The original body is restored with force=true in cleanup.")]
	public async Task PageUpdateTool_Should_RoundTrip_GetPage_Checksum_Through_Consecutive_Pinned_Saves() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive update-page checksum round-trip test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-checksum-roundtrip-").FullName;
		string? originalBody = null;
		try {
			PageGetResponse firstGet = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			firstGet.Success.Should().BeTrue(
				because: $"get-page must load the seeded page '{savePage}' before the round trip. Error: {firstGet.Error}");
			firstGet.Editable.Should().NotBeNull(
				because: "the editable state carries the checksum this whole test round-trips");
			string firstChecksum = firstGet.Editable.Checksum;
			firstChecksum.Should().NotBeNullOrWhiteSpace(
				because: "an empty baseline would make every pinned assertion below vacuous");
			originalBody = await File.ReadAllTextAsync(firstGet.Files.BodyFile);

			// Act 1: pin the checksum get-page just returned, verbatim.
			PageUpdateResponse firstSave = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithContainer(originalBody, "UsrE2ERoundTripContainerA"),
				environmentName, sessionDir, checksum: firstChecksum);

			// Assert 1: the value get-page handed out is accepted as the baseline by the save that pins it.
			firstSave.Success.Should().BeTrue(
				because: $"the checksum came straight from get-page, so the pinned save must go through. Error: {firstSave.Error}");
			firstSave.Conflict.Should().BeFalse(
				because: "a baseline that matches the server state is not a conflict");
			firstSave.NewChecksum.Should().NotBeNullOrWhiteSpace(
				because: "the post-save query must report the fresh checksum for the next pinned save to use");
			firstSave.NewChecksum.Should().NotBe(firstChecksum,
				because: "SaveSchema must bump SysSchema.Checksum, otherwise the pin cannot detect anything (assumption A-01)");

			// Act 2: read the page back and compare what get-page returns against what the save reported.
			PageGetResponse secondGet = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			secondGet.Success.Should().BeTrue(
				because: $"get-page must read the saved page back. Error: {secondGet.Error}");
			secondGet.Editable.Should().NotBeNull(
				because: "the read-back must carry an editable state for its checksum to be comparable");
			string secondChecksum = secondGet.Editable.Checksum;

			// Assert 2: byte-for-byte equality of the two baselines - the subject of issue #1320.
			secondChecksum.Should().Be(firstSave.NewChecksum,
				because: "the value get-page returns as editable.checksum must be byte-identical to the value the " +
					"update comparison performs StringComparison.Ordinal against; any divergence here is issue #1320");

			// Act 3: a second consecutive pinned save, on the fresh baseline.
			PageUpdateResponse secondSave = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithContainer(originalBody, "UsrE2ERoundTripContainerB"),
				environmentName, sessionDir, checksum: secondChecksum);

			// Assert 3: two consecutive pinned saves both succeed - the reported #1320 symptom is gone.
			secondSave.Success.Should().BeTrue(
				because: $"the second save pins the checksum the first save produced, so it must not conflict. Error: {secondSave.Error}");
			secondSave.Conflict.Should().BeFalse(
				because: "a chain of pinned saves each carrying the previous save's checksum must never report a conflict");
			secondSave.NewChecksum.Should().NotBeNullOrWhiteSpace(
				because: "the second save's fresh checksum is the evidence the no-save-landed check below relies on");

			// Act 4: non-vacuity - re-send the now two-generations-stale first baseline.
			PageUpdateResponse staleSave = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithContainer(originalBody, "UsrE2ERoundTripContainerC"),
				environmentName, sessionDir, checksum: firstChecksum);

			// Assert 4: the pin actually bites, so the two successes above are not "the check never runs".
			staleSave.Success.Should().BeFalse(
				because: "a pin naming a superseded checksum must be refused, otherwise the two successes prove nothing");
			staleSave.Conflict.Should().BeTrue(
				because: "the refusal must carry the machine-readable conflict marker through the real MCP transport");
			staleSave.ConflictDetails.Should().NotBeNull(
				because: "the conflict must explain itself with structured details");
			staleSave.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
				because: "the stale pin differs from the server checksum, which is precisely the checksum-mismatch reason");

			// Assert 5: the refused save must not have landed.
			PageGetResponse thirdGet = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			thirdGet.Success.Should().BeTrue(
				because: $"get-page must confirm the server state after the refusal. Error: {thirdGet.Error}");
			thirdGet.Editable.Checksum.Should().Be(secondSave.NewChecksum,
				because: "a refused save must leave the schema exactly as the last accepted save left it");
		} finally {
			// The probe content is removed by the fixture's [TearDown], which resets the shared seeded page
			// and fails the test when that reset is refused or cannot be read back.
			TryDeleteDirectory(sessionDir);
		}
	}

	[Test]
	[Description("AC-2 behavioural pin (PR #1356 review): a label resource key registered through `resources` on a first real save does NOT have to be repeated on the second save - the persisted-key rescue in the tool's pre-execution gate resolves it from the schema. The same body carrying a key that was never registered anywhere is refused, so the acceptance is not just 'the validator never looked'.")]
	[AllureTag(ToolName)]
	[AllureName("update-page accepts a persisted label resource that a later save omits")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave on a real stand: (1) a body whose inserted field labels itself with a resource key while its control binds to a differently named attribute (so the platform cannot auto-provide the caption) is refused when the key is registered nowhere - the non-vacuity probe; (2) the same shape saves once with the key supplied via `resources`, which persists it on the schema; (3) a second save of the same body omits `resources` entirely and must still succeed, which is the additive behaviour the tool contract advertises and issue #1320's second symptom. The original body is restored with force=true in cleanup.")]
	public async Task PageUpdateTool_Should_Accept_Persisted_Label_Resource_Omitted_By_A_Later_Save() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive update-page persisted-resource test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		// Both probe keys are UNIQUE PER RUN. Registration is additive - ResourceStringHelper.CleanAndMerge
		// copies every existing entry before adding - so re-sending a key this test already persisted on the
		// shared seeded page answers resourcesRegistered: 0, and Assert 2 below (which requires the key in
		// RegisteredResourceKeys) would fail on every run after the first. The cleanup block can only restore
		// the BODY; a localizableStrings entry cannot be removed through update-page, so a fresh key per run
		// is what keeps the only behavioural AC-2 proof re-runnable. Accepted cost: each run leaves one
		// unreferenced resource string on ClioMcp_BlankPageToSave.
		string runId = Guid.NewGuid().ToString("N")[..8];
		string persistedKey = $"UsrE2EPersistedLabel{runId}";
		string neverRegisteredKey = $"UsrE2ENeverRegisteredLabel{runId}";
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-persisted-resource-").FullName;
		string? originalBody = null;
		try {
			PageGetResponse firstGet = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			firstGet.Success.Should().BeTrue(
				because: $"get-page must load the seeded page '{savePage}' before the resource probes. Error: {firstGet.Error}");
			originalBody = await File.ReadAllTextAsync(firstGet.Files.BodyFile);

			// Act 1: non-vacuity probe - a key registered nowhere must be refused.
			PageUpdateResponse unregistered = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithLabelResource(originalBody, neverRegisteredKey),
				environmentName, sessionDir, force: true);

			// Assert 1: without this refusal the acceptance below would prove nothing.
			unregistered.Success.Should().BeFalse(
				because: "the label binds a resource key that is neither supplied nor persisted, so the caption cannot resolve");
			unregistered.Error.Should().Contain(neverRegisteredKey,
				because: "the diagnostic must name the key that could not be resolved");

			// Act 2: register the key on a real save.
			PageUpdateResponse registeringSave = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithLabelResource(originalBody, persistedKey),
				environmentName, sessionDir, force: true,
				resources: $"{{\"{persistedKey}\":\"E2E persisted label\"}}");

			// Assert 2: the save lands and reports the key it registered.
			registeringSave.Success.Should().BeTrue(
				because: $"the key is supplied in `resources`, so the save must go through. Error: {registeringSave.Error}");
			registeringSave.RegisteredResourceKeys.Should().Contain(persistedKey,
				because: "the response must report the key it persisted on the schema for the omission below to be meaningful");
			registeringSave.ResourcesUpdated.Should().Be(0,
				because: "a newly registered key is counted as registered, never also as updated");
			registeringSave.Warnings.Should().Contain(PageUpdateCommand.ResourceWorkspaceCaptureWarning,
				because: "the real MCP response must warn about a stale workspace push");

			// Act: change an existing value through the real MCP save, then read native resources back.
			PageUpdateResponse updated = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithLabelResource(originalBody, persistedKey),
				environmentName, sessionDir, force: true,
				resources: $"{{\"{persistedKey}\":\"E2E updated label\"}}");
			PageGetResponse updatedReadback = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);

			// Assert
			AllureApi.Step("Existing caption updates without registering another key", () => {
				updated.Success.Should().BeTrue(because: "native SaveSchema must accept the changed value");
				updated.ResourcesRegistered.Should().Be(0, because: "updating a value preserves declaration identity");
				updated.ResourcesUpdated.Should().Be(1,
					because: "GitHub #1850: a changed value of an existing key must be reported as applied, not as resourcesRegistered: 0 alone");
				updated.UpdatedResourceKeys.Should().Equal([persistedKey],
					because: "the response must name the key whose value the save changed");
				updated.Warnings.Should().Contain(PageUpdateCommand.ResourceWorkspaceCaptureWarning,
					because: "value updates need the same capture warning as new keys");
			});
			await AllureApi.Step("Readback contains the new English caption", async () => {
				updatedReadback.Success.Should().BeTrue(because: "server readback is required to prove the save");
				JObject bundle = JObject.Parse(await File.ReadAllTextAsync(updatedReadback.Files.BundleFile));
				bundle["resources"]?[persistedKey]?["en-US"]?.Value<string>().Should().Be("E2E updated label",
					because: "a successful save alone previously hid an ignored resource update");
			});

			// Act 3: the same body, `resources` omitted entirely.
			PageUpdateResponse omittingSave = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithLabelResource(originalBody, persistedKey),
				environmentName, sessionDir, force: true);

			// Assert 3: the persisted-key rescue resolves the key from the schema.
			omittingSave.Success.Should().BeTrue(
				because: $"the key is already persisted on the schema, so it does not have to be repeated. Error: {omittingSave.Error}");
		} finally {
			// The probe content is removed by the fixture's [TearDown], which resets the shared seeded page
			// and fails the test when that reset is refused or cannot be read back.
			TryDeleteDirectory(sessionDir);
		}
	}

	[Test]
	[Description("Issue #1740: once a real save has registered an inserted button's caption key through `resources`, a replace dry run of the same body WITHOUT `resources` reports no dangling-binding warning for it, while a key registered nowhere is still reported.")]
	[AllureTag(ToolName)]
	[AllureName("update-page dry run does not warn about a caption key already registered on the schema")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave on a real stand: (1) a real save inserts a button whose caption binds a run-unique, non-Usr key and registers it via `resources`; (2) a replace dry run of the same body without `resources` must not warn that the key 'will not be registered' - the false warning of issue #1740; (3) a dry run binding a key registered nowhere must still warn and name it, so the silence in (2) is not a disabled check. The original body is restored with force=true in cleanup.")]
	public async Task PageUpdateTool_Should_Not_Warn_About_A_Caption_Key_Already_Registered_On_The_Schema() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive update-page caption-key test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		// NOT Usr-prefixed: a Usr key is auto-derived and would never warn, which would make the dry-run
		// assertion vacuous. The registered key is FIXED: a localizableStrings entry cannot be removed through
		// update-page, so a run-unique key would leave one more resource string on the shared seeded page on
		// every run. The never-registered key is only dry-run, never saved, so it can stay run-unique.
		string registeredKey = PersistedCaptionProbeKey;
		string neverRegisteredKey = $"E2EMissingCaption{Guid.NewGuid().ToString("N")[..8]}_caption";
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-caption-key-").FullName;
		string? originalBody = null;
		try {
			PageGetResponse firstGet = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			firstGet.Success.Should().BeTrue(
				because: $"get-page must load the seeded page '{savePage}' before the caption probes. Error: {firstGet.Error}");
			originalBody = await File.ReadAllTextAsync(firstGet.Files.BodyFile);
			PageUpdateResponse registeringSave = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithCaptionButton(originalBody, registeredKey),
				environmentName, sessionDir, force: true,
				resources: $"{{\"{registeredKey}\":\"E2E caption\"}}");
			registeringSave.Success.Should().BeTrue(
				because: $"the caption key is supplied in `resources`, so the save must go through. Error: {registeringSave.Error}");

			// Act
			PageUpdateResponse layoutOnlyDryRun = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithCaptionButton(originalBody, registeredKey),
				environmentName, sessionDir, force: true, dryRun: true);
			PageUpdateResponse missingKeyDryRun = await UpdatePageAsync(
				arrangeContext, savePage, BodyWithCaptionButton(originalBody, neverRegisteredKey),
				environmentName, sessionDir, force: true, dryRun: true);

			// Assert
			layoutOnlyDryRun.Success.Should().BeTrue(
				because: $"a dry run of an already-saved body must succeed. Error: {layoutOnlyDryRun.Error}");
			(layoutOnlyDryRun.Warnings ?? []).Should().NotContain(
				warning => warning.Contains(registeredKey) && warning.Contains("will not be registered"),
				because: "the key is stored on the schema and renders at runtime, so the warning is the false positive of issue #1740");
			(missingKeyDryRun.Warnings ?? []).Should().Contain(
				warning => warning.Contains(neverRegisteredKey) && warning.Contains("will not be registered"),
				because: "a key registered nowhere still renders raw, so the dry run must keep reporting it");
		} finally {
			// The probe content is removed by the fixture's [TearDown], which resets the shared seeded page
			// and fails the test when that reset is refused or cannot be read back.
			TryDeleteDirectory(sessionDir);
		}
	}

	/// <summary>
	/// Caption key the issue #1740 probes register on the seeded page. Kept fixed - and equal to the one in
	/// <c>PageSyncToolE2ETests</c> - so repeated runs reuse one stored entry instead of growing the page.
	/// </summary>
	private const string PersistedCaptionProbeKey = "E2ECaptionProbe_caption";

	/// <summary>
	/// Returns <paramref name="originalBody"/> with one inserted button whose caption binds
	/// <paramref name="resourceKey"/>, placed into the page's (empty) <c>SCHEMA_VIEW_CONFIG_DIFF</c>.
	/// </summary>
	private static string BodyWithCaptionButton(string originalBody, string resourceKey) => ReplaceEmptyMarker(
		originalBody,
		"SCHEMA_VIEW_CONFIG_DIFF",
		"[{\"operation\":\"insert\",\"name\":\"E2ECaptionKeyButton\"," +
		"\"values\":{\"type\":\"crt.Button\",\"caption\":\"$Resources.Strings." + resourceKey + "\"}," +
		"\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0}]");

	/// <summary>
	/// Returns <paramref name="originalBody"/> with a single container insert placed into its (empty)
	/// <c>SCHEMA_VIEW_CONFIG_DIFF</c>, so consecutive saves submit genuinely different bodies and each one
	/// bumps <c>SysSchema.Checksum</c>. Throws when the marker was not empty, rather than silently returning a
	/// body identical to the input and turning the caller's checksum assertions vacuous.
	/// </summary>
	private static string BodyWithContainer(string originalBody, string containerName) => ReplaceEmptyMarker(
		originalBody,
		"SCHEMA_VIEW_CONFIG_DIFF",
		"[{\"operation\":\"insert\",\"name\":\"" + containerName +
		"\",\"values\":{\"type\":\"crt.FlexContainer\",\"direction\":\"row\",\"items\":[]}," +
		"\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0}]");

	/// <summary>
	/// Returns <paramref name="originalBody"/> with an inserted field whose label points at
	/// <paramref name="resourceKey"/> while its control binds to a DIFFERENTLY named declared attribute, so the
	/// platform cannot auto-provide the caption: the body is accepted only when the key is supplied in
	/// <c>resources</c> or already persisted on the schema.
	/// </summary>
	private static string BodyWithLabelResource(string originalBody, string resourceKey) {
		string withField = ReplaceEmptyMarker(
			originalBody,
			"SCHEMA_VIEW_CONFIG_DIFF",
			"[{\"operation\":\"insert\",\"name\":\"UsrE2EResourceField\"," +
			"\"values\":{\"type\":\"crt.Input\",\"label\":\"$Resources.Strings." + resourceKey +
			"\",\"control\":\"$UsrE2EResourceAttribute\"}," +
			"\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0}]");
		return ReplaceEmptyMarker(
			withField,
			"SCHEMA_VIEW_MODEL_CONFIG_DIFF",
			"[{\"operation\":\"merge\",\"path\":[\"attributes\"]," +
			"\"values\":{\"UsrE2EResourceAttribute\":{\"value\":\"\"}}}]");
	}

	/// <summary>
	/// Substitutes <paramref name="content"/> between the named marker pair, accepting only an empty current
	/// content (<c>[]</c>, <c>{}</c> or nothing) so the helper never discards authoring the seeded page already
	/// carries. Throws an explicit diagnostic instead of returning the body unchanged - a silent no-op here
	/// would make the caller assert against the wrong body and report an unrelated cause.
	/// </summary>
	private static string ReplaceEmptyMarker(string body, string markerName, string content) {
		string marker = $"/**{markerName}*/";
		Match match = Regex.Match(
			body,
			$@"{Regex.Escape(marker)}\s*(\[\s*\]|\{{\s*\}})?\s*{Regex.Escape(marker)}",
			RegexOptions.CultureInvariant);
		if (!match.Success) {
			throw new InvalidOperationException(
				$"The seeded page body has no empty '{markerName}' marker pair to fill, so this fixture cannot " +
				"build its probe body. Re-seed the page from BlankPageTemplate, or update the helper for the new shape.");
		}
		return body.Remove(match.Index, match.Length)
			.Insert(match.Index, marker + content + marker);
	}

	[Test]
	[Description("A successful update-page save pushes a Designer Presence save event that a second session can receive for the page sender.")]
	[AllureTag(ToolName)]
	[AllureName("update-page publishes Designer Presence save event")]
	[AllureDescription("Starts the real MCP server, connects a second authenticated session to the page Designer Presence sender, performs a real update-page save against the seeded page ClioMcp_BlankPageToSave, and verifies receipt of a Designer Presence save event.")]
	public async Task PageUpdateTool_Should_Publish_DesignerPresence_Save_Event() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping live Designer Presence save-event E2E.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string outputDirectory = Directory.CreateTempSubdirectory("clio-e2e-presence-").FullName;
		await using var listener = await DesignerPresenceListener.StartAsync(environmentName, savePage);
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, outputDirectory);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}' before the save-event probe. Error: {getResponse.Error}");
			string originalBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);

			// Act
			PageUpdateResponse saveResponse = await UpdatePageAsync(
				arrangeContext,
				savePage,
				originalBody,
				environmentName,
				outputDirectory);
			DesignerPresenceServerEvent receivedEvent = await listener.WaitForSaveEventAsync(TimeSpan.FromSeconds(30));

			// Assert
			saveResponse.Success.Should().BeTrue(
				because: $"the seeded page save must succeed before Designer Presence can rebroadcast it. Error: {saveResponse.Error}");
			receivedEvent.SchemaName.Should().Be(savePage,
				because: "the save event should be scoped to the same page sender that the listener joined");
			receivedEvent.SchemaType.Should().Be("page",
				because: "update-page publishes page designer presence only in this iteration");
			receivedEvent.Users.Should().Contain(user => string.Equals(user.Mode, "save", StringComparison.OrdinalIgnoreCase),
				because: "the aggregated presence event should contain a collaborator in save mode after update-page succeeds");
		} finally {
			TryDeleteDirectory(outputDirectory);
		}
	}

	[Test]
	[Description("ENG-91317: update-page with force=true overwrites an out-of-band modification deliberately, and a no-baseline flow stays unaffected (regression guard).")]
	[AllureTag(ToolName)]
	[AllureName("update-page force=true overwrites out-of-band changes; no-baseline flow unaffected")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: stores a baseline via get-page, makes an out-of-band save from a different anchor, then saves the original body with force=true from the session anchor — the overwrite must succeed (restoring the seed body). A final save without any baseline directory proves the legacy no-baseline flow is unaffected.")]
	public async Task PageUpdateTool_Should_Overwrite_With_Force_And_Keep_NoBaseline_Flow_Unaffected() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive update-page force-overwrite test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(5));
		_seededPageLease = await SeededBlankPage.LeaseAsync(arrangeContext.Session, environmentName);
		const string savePage = SeededBlankPage.SchemaName;
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-force-session-").FullName;
		string outOfBandDir = Directory.CreateTempSubdirectory("clio-e2e-force-oob-").FullName;
		try {
			PageGetResponse getResponse = await GetPageAsync(arrangeContext, savePage, environmentName, sessionDir);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{savePage}'. Error: {getResponse.Error}");
			string originalBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
			string outOfBandBody = BodyWithContainer(originalBody, "UsrE2EForceContainer");
			PageUpdateResponse outOfBandResponse = await UpdatePageAsync(
				arrangeContext, savePage, outOfBandBody, environmentName, outOfBandDir);
			outOfBandResponse.Success.Should().BeTrue(
				because: $"the simulated out-of-band save must succeed to set up the overwrite. Error: {outOfBandResponse.Error}");

			// Act 1: force=true from the stale session anchor — deliberate overwrite (also restores the seed body).
			PageUpdateResponse forceResponse = await UpdatePageAsync(
				arrangeContext, savePage, originalBody, environmentName, sessionDir, force: true);

			// Assert
			forceResponse.Success.Should().BeTrue(
				because: $"force=true must bypass the conflict check after explicit user confirmation. Error: {forceResponse.Error}");
			forceResponse.Conflict.Should().BeFalse(
				because: "a forced overwrite reports no conflict");

			// Act 2: regression guard — a save with no baseline anywhere must behave exactly as before the feature.
			string noBaselineDir = Directory.CreateTempSubdirectory("clio-e2e-nobaseline-").FullName;
			try {
				PageUpdateResponse noBaselineResponse = await UpdatePageAsync(
					arrangeContext, savePage, originalBody, environmentName, noBaselineDir);
				noBaselineResponse.Success.Should().BeTrue(
					because: $"the legacy no-baseline flow must stay unaffected (AC-11). Error: {noBaselineResponse.Error}");
				noBaselineResponse.Conflict.Should().BeFalse(
					because: "without a baseline there is nothing to conflict with");
			} finally {
				TryDeleteDirectory(noBaselineDir);
			}
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(outOfBandDir);
		}
	}

	[TestCase(PageUpdateTool.ToolName)]
	[TestCase(PageSyncTool.ToolName)]
	[Description("Saves Gallery and Playbook attribute mappings with validation enabled and verifies the persisted identifiers through get-page on the explicitly configured sandbox.")]
	[AllureTag(PageUpdateTool.ToolName, PageSyncTool.ToolName)]
	[AllureName("Page writers preserve Gallery and Playbook mappings")]
	[AllureDescription("Creates a unique blank page in Custom, saves both mapping shapes with validation enabled, and reads it back to prove the identifiers were not localized or removed.")]
	public async Task PageWriters_ShouldPreserveMappings_WhenValidationEnabled(string toolName) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping sandbox page writes.");
		}
		string environmentName = settings.Sandbox.EnvironmentName!;
		environmentName.Should().NotBeNullOrWhiteSpace(because: "this test must never fall back to a shared environment");
		string schemaName = "UsrMapping" + Guid.NewGuid().ToString("N")[..12];
		string outputDirectory = CreateFixtureDirectory("page-mapping-roundtrip");
		await using var context = Arrange(TimeSpan.FromMinutes(5));
		await AllureApi.Step("Create a uniquely named sandbox page", async () => {
			CallToolResult created = await context.Session.CallToolAsync(PageCreateTool.ToolName,
				new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName, ["template"] = "BlankPageTemplate",
					["package-name"] = "Custom", ["environment-name"] = environmentName
				} }, context.CancellationTokenSource.Token);
			EntitySchemaStructuredResultParser.Extract<PageCreateResponse>(created).Success.Should().BeTrue(
				because: "a fresh page isolates this test from existing sandbox content");
		});
		PageGetResponse original = await GetPageAsync(context, schemaName, environmentName, outputDirectory);
		original.Success.Should().BeTrue(because: "the new page must be readable before editing");
		string originalBody = await File.ReadAllTextAsync(original.Files.BodyFile);
		const string mappingDiff = """
			[{"operation":"insert","name":"GalleryProbe","parentName":"MainContainer","propertyName":"items","values":{"type":"crt.Gallery","itemConfig":{"templateValuesMapping":{"caption":"GalleryDS_Name","description":"GalleryDS_Description","image":"GalleryDS_Image","id":"GalleryDS_Id"}}}},
			{"operation":"insert","name":"PlaybookProbe","parentName":"MainContainer","propertyName":"items","values":{"type":"crt.Playbook","_designOptions":{"templateValuesMapping":{"caption":"PlaybookDS_Name"}}}}]
			""";
		string body = Regex.Replace(originalBody,
			@"/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/[\s\S]*?/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/" + mappingDiff + "/**SCHEMA_VIEW_CONFIG_DIFF*/",
			RegexOptions.None, TimeSpan.FromSeconds(1));
		body.Should().NotBe(originalBody, because: "the probe must actually add both mapping shapes");

		// Act
		await AllureApi.Step("Save with content validation enabled", async () => {
			if (toolName == PageUpdateTool.ToolName) {
				PageUpdateResponse saved = await UpdatePageAsync(context, schemaName, body, environmentName, outputDirectory);
				saved.Success.Should().BeTrue(because: $"valid mappings must save through update-page: {saved.Error}");
			} else {
				CallToolResult saved = await context.Session.CallToolAsync(PageSyncTool.ToolName,
					new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> {
						["environment-name"] = environmentName, ["validate"] = true,
						["output-directory"] = outputDirectory,
						["pages"] = new[] { new Dictionary<string, object?> { ["schema-name"] = schemaName, ["body"] = body } }
					} }, context.CancellationTokenSource.Token);
				PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(saved);
				response.Success.Should().BeTrue(because: $"valid mappings must save through sync-pages: {string.Join("; ", response.Pages.Select(page => page.Error))}");
			}
		});

		// Assert
		PageGetResponse readback = await AllureApi.Step("Read the saved schema from Creatio", async () =>
			await GetPageAsync(context, schemaName, environmentName, outputDirectory));
		readback.Success.Should().BeTrue(because: "a save response alone does not prove persistence");
		string persisted = await File.ReadAllTextAsync(readback.Files.BodyFile);
		string persistedDiff = Regex.Match(persisted,
			@"/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/(?<diff>[\s\S]*?)/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/",
			RegexOptions.None, TimeSpan.FromSeconds(1)).Groups["diff"].Value;
		using JsonDocument actual = JsonDocument.Parse(persistedDiff);
		using JsonDocument expected = JsonDocument.Parse(mappingDiff);
		foreach (JsonElement expectedNode in expected.RootElement.EnumerateArray()) {
			string nodeName = expectedNode.GetProperty("name").GetString()!;
			JsonElement actualNode = actual.RootElement.EnumerateArray().Single(node => node.GetProperty("name").GetString() == nodeName);
			string configProperty = nodeName == "GalleryProbe" ? "itemConfig" : "_designOptions";
			Dictionary<string, string?> actualMapping = actualNode.GetProperty("values").GetProperty(configProperty)
				.GetProperty("templateValuesMapping").EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString());
			Dictionary<string, string?> expectedMapping = expectedNode.GetProperty("values").GetProperty(configProperty)
				.GetProperty("templateValuesMapping").EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString());
			AllureApi.Step($"Verify {nodeName} mapping values and paths are unchanged", () => actualMapping.Should().BeEquivalentTo(expectedMapping,
				because: "mapping slots must retain plain record identifiers at their original paths, without resource prefixes"));
		}
	}

	private static async Task<PageGetResponse> GetPageAsync(
		ArrangeContext arrangeContext, string schemaName, string environmentName, string outputDirectory) {
		CallToolResult result = await arrangeContext.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["environment-name"] = environmentName,
					["output-directory"] = outputDirectory
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(
			because: "get-page must return a structured payload, not an MCP transport error");
		return EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);
	}

	private static async Task<PageUpdateResponse> UpdatePageAsync(
		ArrangeContext arrangeContext,
		string schemaName,
		string body,
		string environmentName,
		string outputDirectory,
		bool? force = null,
		string? mode = null,
		string? checksum = null,
		string? resources = null,
		string? targetPackageUId = null,
		bool? dryRun = null,
		bool? requireChecksum = null) {
		Dictionary<string, object?> args = new() {
			["schema-name"] = schemaName,
			["body"] = body,
			["environment-name"] = environmentName,
			["output-directory"] = outputDirectory
		};
		if (force == true) {
			args["force"] = true;
		}
		if (targetPackageUId is not null) {
			args["target-package-uid"] = targetPackageUId;
		}
		if (dryRun == true) {
			args["dry-run"] = true;
		}
		if (requireChecksum == true) {
			args["require-checksum"] = true;
		}
		if (!string.IsNullOrWhiteSpace(mode)) {
			args["mode"] = mode;
		}
		if (checksum is not null) {
			args["checksum"] = checksum;
		}
		if (resources is not null) {
			args["resources"] = resources;
		}
		CallToolResult result = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> { ["args"] = args },
			arrangeContext.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(
			because: "update-page must return a structured payload, not an MCP transport error");
		return EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(result);
	}

	private static void TryDeleteDirectory(string path) {
		try {
			if (Directory.Exists(path)) {
				Directory.Delete(path, recursive: true);
			}
		} catch {
			// best-effort temp cleanup; never fail the test on it.
		}
	}

	private static async Task<string> ResolveReachableEnvironmentAsync(McpE2ESettings settings) =>
		// Destructive fixture: configured-only. The AllowDestructiveMcpTests opt-in authorizes writes to
		// the disposable stand named in settings, never to a fallback environment that merely answers.
		await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(
			settings,
			$"update-page MCP E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");

	[Test]
	[Description("Rejects a mobile JSON body that contains a 'validators' section without making any remote call.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects mobile body with 'validators' key")]
	[AllureDescription("Verifies that update-page returns a structured validation error for a mobile body containing the 'validators' key, without reaching Creatio.")]
	public async Task PageUpdateTool_Should_Reject_Mobile_Body_With_Validators() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithValidators = """
			{
			  "viewConfigDiff": [],
			  "validators": {}
			}
			""";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrMobile_FormPage",
					["body"] = mobileBodyWithValidators
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "mobile validation failures should be surfaced as structured tool results, not protocol errors");
		response.Success.Should().BeFalse(
			because: "mobile pages do not support the 'validators' key — update-page must reject the body");
		response.Error.Should().Contain("validators",
			because: "the error should identify the disallowed 'validators' key");
	}

	[Test]
	[Description("ENG-95429 on the WRITE path: update-page refuses to save a mobile body whose merge authors a button inside the Scaffold actions slot. The insert-scoped slot rule cannot see this shape, and a stand run proved the write otherwise succeeds while the button reaches the merged config zero times.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects a mobile merge that authors children in a Scaffold slot")]
	[AllureDescription("Sends the stand-verified merge shape through the real MCP server and verifies update-page returns success=false naming the child that would go missing.")]
	public async Task PageUpdateTool_Should_Reject_Mobile_Merge_Authoring_Children_In_Scaffold_Slot() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithMergeAuthoredButton = """
			{
			  "viewConfigDiff": [
			    { "operation": "merge", "name": "Scaffold",
			      "values": { "actions": [ { "type": "crt.Button", "name": "UsrMergeProbeButton",
			                                 "clicked": { "request": "crt.SaveRecordRequest" } } ] } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrMobile_FormPage",
					["body"] = mobileBodyWithMergeAuthoredButton
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a validation failure is a structured tool result, not a protocol error");
		response.Success.Should().BeFalse(
			because: "the differ strips the slot out of the merge, so the save must abort instead of persisting an operation that creates nothing");
		response.Error.Should().Contain("UsrMergeProbeButton",
			because: "the entry is named after the merged element, so only the child name locates the defect");
	}

	[Test]
	[Description("ENG-95429 on the WRITE path: update-page refuses to save a mobile body whose viewConfigDiff insert carries its component type on the operation object instead of inside 'values'. The defect being fixed is a write that SUCCEEDS while persisting an unrenderable element, so this asserts the save is actually aborted end to end — unit coverage of the validator alone cannot show that.")]
	[AllureTag(ToolName)]
	[AllureName("update-page rejects a mobile insert whose type sits outside values")]
	[AllureDescription("Sends the ENG-95429 shape through the real MCP server and verifies update-page returns success=false naming the element, rather than saving an element the mobile runtime cannot render.")]
	public async Task PageUpdateTool_Should_Reject_Mobile_Insert_With_Type_Outside_Values() {
		// Arrange
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string mobileBodyWithMisplacedType = """
			{
			  "viewConfigDiff": [
			    { "operation": "insert", "name": "RunProcessButton", "type": "crt.Button",
			      "parentName": "MainContainer", "propertyName": "items",
			      "values": { "clicked": { "request": "crt.RunBusinessProcessRequest",
			                               "params": { "processName": "UsrSomeProcess",
			                                           "processRunType": "RegardlessOfThePage" } } } }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrMobile_FormPage",
					["body"] = mobileBodyWithMisplacedType
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a validation failure is a structured tool result, not a protocol error");
		response.Success.Should().BeFalse(
			because: "the differ discards an operation-level type, so the save must abort instead of persisting an unrenderable element");
		response.Error.Should().Contain("RunProcessButton",
			because: "the failure must name the offending element so the agent fixes the right entry");
		response.Error.Should().Contain("values",
			because: "the actionable fix must survive into the write-path response, not only the validator result");
	}

	[Test]
	[Description("Accepts a valid mobile JSON body (plain JSON starting with '{') and skips AMD marker validation.")]
	[AllureTag(ToolName)]
	[AllureName("update-page accepts a valid mobile JSON body without AMD markers")]
	[AllureDescription("Verifies that update-page passes a well-formed mobile body through mobile validation only (no AMD marker checks) before attempting the save.")]
	public async Task PageUpdateTool_Should_Accept_Valid_Mobile_Body_Without_AMD_Markers() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using var arrangeContext = Arrange(TimeSpan.FromMinutes(3));
		string mobileBody = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrMobile_FormPage",
					["body"] = mobileBody,
					["dry-run"] = true,
					["environment-name"] = environmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a valid mobile body should produce a structured result even when dry-run fails because the schema doesn't exist");
		response.Error.Should().NotContain("SCHEMA_",
			because: "AMD marker errors must not appear when the body is a mobile JSON object");
	}

	private sealed class DesignerPresenceListener : IAsyncDisposable {
		private readonly IApplicationClient _applicationClient;
		private readonly IServiceProvider _provider;
		private readonly CancellationTokenSource _listenCancellationTokenSource;
		private readonly Task _listenTask;
		private readonly TaskCompletionSource<bool> _connectedTcs =
			new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource<DesignerPresenceServerEvent> _saveEventTcs =
			new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly string _senderName;
		private readonly EventHandler<System.Net.WebSockets.WebSocketState> _connectionHandler;
		private readonly EventHandler<Creatio.Client.Dto.WsMessage> _messageHandler;

		private DesignerPresenceListener(
			IServiceProvider provider,
			IApplicationClient applicationClient,
			string senderName,
			CancellationTokenSource listenCancellationTokenSource) {
			_provider = provider;
			_applicationClient = applicationClient;
			_senderName = senderName;
			_listenCancellationTokenSource = listenCancellationTokenSource;
			_connectionHandler = (_, state) => {
				if (state == System.Net.WebSockets.WebSocketState.Open) {
					_connectedTcs.TrySetResult(true);
				}
			};
			_messageHandler = (_, message) => OnMessageReceived(message);
			_applicationClient.ConnectionStateChanged += _connectionHandler;
			_applicationClient.MessageReceived += _messageHandler;
			_listenTask = Task.Run(() => _applicationClient.Listen(_listenCancellationTokenSource.Token));
		}

		public static async Task<DesignerPresenceListener> StartAsync(string environmentName, string schemaName) {
			EnvironmentSettings environmentSettings = RegisteredClioEnvironmentSettingsResolver.Resolve(environmentName);
			IServiceProvider provider = new BindingsModule().Register(environmentSettings);
			IApplicationClient applicationClient = provider.GetRequiredService<IApplicationClient>();
			var listenCancellationTokenSource = new CancellationTokenSource();
			string senderName = $"DesignerPresence_page_{schemaName.ToLowerInvariant()}";
			var listener = new DesignerPresenceListener(
				provider,
				applicationClient,
				senderName,
				listenCancellationTokenSource);
			await listener.WaitUntilConnectedAsync(TimeSpan.FromSeconds(30));
			await listener.SendViewJoinAsync(schemaName);
			return listener;
		}

		public async Task<DesignerPresenceServerEvent> WaitForSaveEventAsync(TimeSpan timeout) {
			using CancellationTokenSource timeoutTokenSource = new(timeout);
			using CancellationTokenRegistration _ = timeoutTokenSource.Token.Register(() =>
					   _saveEventTcs.TrySetCanceled(timeoutTokenSource.Token));
			{
				return await _saveEventTcs.Task.ConfigureAwait(false);
			}
		}

		private async Task WaitUntilConnectedAsync(TimeSpan timeout) {
			using CancellationTokenSource timeoutTokenSource = new(timeout);
			using CancellationTokenRegistration _ = timeoutTokenSource.Token.Register(() =>
					   _connectedTcs.TrySetCanceled(timeoutTokenSource.Token));
			{
				await _connectedTcs.Task.ConfigureAwait(false);
			}
		}

		private void OnMessageReceived(Creatio.Client.Dto.WsMessage? message) {
			if (message is null) {
				return;
			}
			if (!string.Equals(message.Header?.Sender, _senderName, StringComparison.Ordinal)) {
				return;
			}
			if (string.IsNullOrWhiteSpace(message.Body)) {
				return;
			}
			try {
				DesignerPresenceServerEvent? payload = JsonSerializer.Deserialize<DesignerPresenceServerEvent>(message.Body);
				if (payload is null) {
					return;
				}
				if (payload.Users.Any(user => string.Equals(user.Mode, "save", StringComparison.OrdinalIgnoreCase))) {
					_saveEventTcs.TrySetResult(payload);
				}
			} catch (JsonException) {
				// Ignore unrelated or malformed channel messages; the listener is scoped by sender.
			}
		}

		private async Task SendViewJoinAsync(string schemaName) {
			IBrowserSessionService browserSessionService = _provider.GetRequiredService<IBrowserSessionService>();
			IServiceUrlBuilder serviceUrlBuilder = _provider.GetRequiredService<IServiceUrlBuilder>();
			IReadOnlyList<IMessageChannelPublisher> publishers = _provider.GetServices<IMessageChannelPublisher>().ToArray();
			string sessionPath = await browserSessionService
				.GetSessionPathAsync(_provider.GetRequiredService<EnvironmentSettings>(), forceRefresh: false, ct: CancellationToken.None)
				.ConfigureAwait(false);
			string storageStateJson = await File.ReadAllTextAsync(sessionPath).ConfigureAwait(false);
			IReadOnlyList<BrowserCookie> cookies = StorageStateJson.ParseCookies(storageStateJson);
			(JsonDocument applicationInfo, JsonDocument userInfo) = ReadPresenceContext(serviceUrlBuilder);
			string? clientConnectionClassName = applicationInfo.RootElement
				.GetProperty("applicationInfo")
				.GetProperty("clientConnectionClassName")
				.GetString();
			string rawServiceUrl = applicationInfo.RootElement
				.GetProperty("applicationInfo")
				.GetProperty("serviceUrl")
				.GetString()!;
			Uri serviceUrl = ResolvePresenceServiceUrl(_provider.GetRequiredService<EnvironmentSettings>().Uri, rawServiceUrl, clientConnectionClassName);
			IMessageChannelPublisher publisher = publishers.Single(p => p.ClientConnectionClassName == clientConnectionClassName);
			string sessionId = userInfo.RootElement.GetProperty("userInfo").GetProperty("sessionId").GetString()!;
			string body = JsonSerializer.Serialize(new {
				mode = "view",
				schemaType = "page",
				schemaName = schemaName,
				schemaCaption = schemaName,
				user = new {
					sessionId,
					id = userInfo.RootElement.GetProperty("userInfo").GetProperty("id").GetString(),
					name = userInfo.RootElement.GetProperty("userInfo").GetProperty("contactName").GetString(),
					contactId = userInfo.RootElement.GetProperty("userInfo").GetProperty("contactId").GetString(),
					contactName = userInfo.RootElement.GetProperty("userInfo").GetProperty("contactName").GetString(),
					photoId = userInfo.RootElement.GetProperty("userInfo").GetProperty("photoId").GetString(),
					email = userInfo.RootElement.GetProperty("userInfo").GetProperty("email").GetString()
				},
				sessionId
			});
			await publisher.PublishAsync(new MessageChannelPublishRequest(
				serviceUrl,
				cookies,
				MessageChannelEnvelope.Create("DesignerPresence", "ServerMsg", body))).ConfigureAwait(false);
		}

		private (JsonDocument ApplicationInfo, JsonDocument UserInfo) ReadPresenceContext(IServiceUrlBuilder serviceUrlBuilder) {
			string applicationInfoJson = _applicationClient.ExecutePostRequest(
				serviceUrlBuilder.Build(CreatioServicePaths.GetApplicationInfo),
				"{}");
			string userInfoJson = _applicationClient.ExecutePostRequest(
				serviceUrlBuilder.Build(CreatioServicePaths.GetCurrentUserInfo),
				"{}");
			return (JsonDocument.Parse(applicationInfoJson), JsonDocument.Parse(userInfoJson));
		}

		private static Uri ResolvePresenceServiceUrl(string environmentUri, string rawServiceUrl, string? transportClassName) {
			Uri resolved = Uri.TryCreate(rawServiceUrl, UriKind.Absolute, out Uri? absolute)
				? absolute
				: new Uri(new Uri(environmentUri.TrimEnd('/') + "/", UriKind.Absolute), rawServiceUrl);
			if (string.Equals(transportClassName, WebSocketMessageChannelPublisher.TransportClassName, StringComparison.Ordinal)
				&& (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps)) {
				var builder = new UriBuilder(resolved) {
					Scheme = resolved.Scheme == Uri.UriSchemeHttps ? "wss" : "ws"
				};
				if (resolved.IsDefaultPort) {
					builder.Port = -1;
				}
				return builder.Uri;
			}
			return resolved;
		}

		public async ValueTask DisposeAsync() {
			_applicationClient.ConnectionStateChanged -= _connectionHandler;
			_applicationClient.MessageReceived -= _messageHandler;
			_listenCancellationTokenSource.Cancel();
			try {
				await _listenTask.ConfigureAwait(false);
			} catch (OperationCanceledException) {
				// Expected when the listener is disposed.
			} catch (AggregateException ex) when (ex.InnerExceptions.All(inner => inner is OperationCanceledException)) {
				// Expected when the listener is disposed.
			}
			_listenCancellationTokenSource.Dispose();
			if (_provider is IDisposable disposable) {
				disposable.Dispose();
			}
		}
	}

	private sealed class DesignerPresenceServerEvent {
		[System.Text.Json.Serialization.JsonPropertyName("schemaName")]
		public string SchemaName { get; set; } = string.Empty;

		[System.Text.Json.Serialization.JsonPropertyName("schemaType")]
		public string SchemaType { get; set; } = string.Empty;

		[System.Text.Json.Serialization.JsonPropertyName("schemaCaption")]
		public string SchemaCaption { get; set; } = string.Empty;

		[System.Text.Json.Serialization.JsonPropertyName("users")]
		public List<DesignerPresenceServerUser> Users { get; set; } = [];
	}

	private sealed class DesignerPresenceServerUser {
		[System.Text.Json.Serialization.JsonPropertyName("mode")]
		public string Mode { get; set; } = string.Empty;
	}
}
