using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using FluentAssertions.Execution;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the sync-pages composite MCP tool.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("sync-pages")]
[NonParallelizable]
public sealed class PageSyncToolE2ETests : McpContractFixtureBase {

	private const string ToolName = PageSyncTool.ToolName;
	private const string SavePage = SeededBlankPage.SchemaName;
	// Set by every test that writes the shared page; ended by the [TearDown] below. The fixture is
	// [NonParallelizable] and NUnit runs its tests on one instance, one at a time.
	private SeededBlankPage.Lease? _seededPageLease;
	// PageSyncTool_Should_Make_Completed_Write_Immediately_Observable failed twice in 60 CI runs with a
	// stale read-back body: a completed sync-pages write is not always visible to the very next get-page
	// call. Poll instead of reading once, bounded to a few seconds total (small budget on purpose — this
	// guards a short eventual-consistency window, not the multi-minute schema-recompile window
	// ApplicationToolE2ETests.CanonicalMainEntityReadbackAttempts polls for).
	// The window itself is recorded in
	// docs/knowledge/McpServer/a-completed-sync-pages-write-is-not-always-visible-to-the-next-get-page.md,
	// because agents chaining sync-pages then get-page hit exactly the same gap — it is not a
	// test-only concern, and the record also names why re-adding a fixed post-save delay is the wrong fix.
	private const int MarkerReadbackAttempts = 6;
	private static readonly TimeSpan MarkerReadbackPollInterval = TimeSpan.FromSeconds(1);
	// The returned object must carry the real schema-section property keys
	// (viewConfigDiff, viewModelConfigDiff, ...). Without them the body is invalid
	// JavaScript — `return { [] , {} , ... }` parses `[]` as an empty computed
	// property key and throws "Unexpected token ']'", so the syntax stage rejects
	// the body before any env/content check can run. The markers wrap the VALUES,
	// the keys live outside them (same shape update-page expects).
	private const string ValidPageBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	/// <summary>
	/// Ends the lease of a test that wrote the shared page. When the test failed, the lease first writes what
	/// the stand holds for the page, and what the test's saves reported, to the test output. It then always
	/// resets the page to its blank body and fails the test when the reset is refused or when the FIRST read
	/// after it does not show it (an editable schema with the checksum the reset save reported, blank body).
	/// In <c>[TearDown]</c>, not in a <c>finally</c> block of the test:
	/// NUnit reports a teardown failure next to the assertion that failed in the test, while an exception
	/// thrown in <c>finally</c> replaces it (the cleanup assertion of the visibility test hid the result of the
	/// visibility assertion in TeamCity build 16330482).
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
	[Description("Exposes sync-pages via the get-tool-contract compact index so callers can discover and invoke it on the lazy tool surface.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages tool is discoverable on the lazy surface")]
	[AllureDescription("Verifies that sync-pages is discoverable via the get-tool-contract compact index of the MCP server.")]
	public async Task PageSyncTool_Should_Be_Listed_By_MCP_Server() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync();

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: $"the {ToolName} MCP tool must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list, so MCP clients can discover the composite tool");
	}

	[Test]
	[Description("The sync-pages get-tool-contract description carries the ENG-92541 custom-CSS policy (native-first + upgrade-risk + explicit confirmation) and routes to page-modification-components, over the real MCP contract surface (AGENTS.md mandates e2e for a changed tool [Description], not only unit-level reflection).")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages contract description carries the custom-CSS policy")]
	[AllureDescription("Fetches the sync-pages contract via get-tool-contract over the real clio MCP server and asserts the served description carries the native-first custom-CSS policy and routes to page-modification-components.")]
	public async Task PageSyncTool_Contract_Should_Carry_CustomCssPolicy() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync();

		// Act
		CallToolResult contractResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			context.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		ToolContractDefinition contract = contracts.Tools!.Single(definition => definition.Name == ToolName);
		contract.Description.Should().Contain("CUSTOM CSS IS A LAST RESORT",
			because: "the real MCP contract surface for sync-pages must carry the native-first custom-CSS policy end to end, not only via the unit-level reflection test (AGENTS.md e2e mandate, N-1)");
		contract.Description.Should().Contain("platform-upgrade compatibility",
			because: "AC4: the upgrade-compatibility risk must be present on the served contract description");
		contract.Description.Should().Contain("extraStyles",
			because: "AC1/AC8: extraStyles must be named as custom CSS on the served contract description");
		contract.Description.Should().Contain("page-modification-components",
			because: "RC-3: the served contract must route the CSS policy to the sub-guide that carries the STOP block");
	}

	[Test]
	[Description("Reports readable failures when sync-pages is called with an invalid environment name.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages reports invalid environment failures")]
	[AllureDescription("Starts the real clio MCP server, invokes sync-pages with an unknown environment name, and verifies that the failure stays human-readable.")]
	public async Task PageSyncTool_Should_Report_Invalid_Environment_Failure() {
		await using ArrangeContext context = await ArrangeAsync();
		string invalidEnvironmentName = $"missing-sync-pages-env-{Guid.NewGuid():N}";

		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = invalidEnvironmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = "UsrMissing_FormPage",
							["body"] = ValidPageBody
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		bool structuredFailure = TryExtractFailure(callResult, out PageSyncResponse? response)
			&& response is not null
			&& !response.Success;
		string serializedCallResult = JsonSerializer.Serialize(new {
			callResult.IsError,
			callResult.StructuredContent,
			callResult.Content
		});

		(callResult.IsError == true || structuredFailure).Should().BeTrue(
			because: "sync-pages should fail when the requested environment does not exist");
		// sync-pages is a hidden long-tail tool routed through the clio-run executor, so an
		// invocation-layer failure may also surface as the wrapped "Error: tool '<name>' failed:" text.
		serializedCallResult.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidEnvironmentName)}|environment.*not.*found|not found|error occurred invoking|tool '{Regex.Escape(ToolName)}' failed)",
			because: "the failure should explain that the requested environment is missing");
	}

	[Test]
	[Description("Rejects a page body with missing schema markers through the real MCP server before any remote save is attempted. Body is syntactically valid JavaScript so the syntax gate passes — the markers validator catches the missing SCHEMA_* envelope.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects body with missing markers during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a syntactically valid page body whose SCHEMA_* markers are missing through sync-pages, and verifies that the markers validator (not the upstream syntax gate) fails the call without requiring a real page save.")]
	public async Task PageSyncTool_Should_Reject_Invalid_Page_Body_When_Validation_Is_Enabled() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrValidationOnly_{Guid.NewGuid():N}",
							["body"] = "define('BadPage', [], function() { return {}; });"
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "validation failures should be reported as structured tool results");
		response.Success.Should().BeFalse(
			because: "client-side validation should reject page bodies with missing schema markers");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the body without markers should fail validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned when validation is enabled");
		response.Pages[0].Validation!.MarkersOk.Should().BeFalse(
			because: "the body is missing the required SCHEMA_* marker envelope");
		response.Pages[0].Error.Should().Contain("validation failed",
			because: "the response should explain that client-side validation blocked the save");
	}

	[Test]
	[Description("sync-pages validate=false propagates into the command: a body whose ONLY defect is a content-rule violation gets past client-side validation and fails on schema resolution instead. Uses a schema name that does not exist, so nothing is ever saved.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages validate=false reaches the command path")]
	[AllureDescription("Sends a marker-valid body carrying an inline placeholder literal - a content-rule violation - through sync-pages with validate=false against a non-existent schema, and verifies the call fails past client-side validation rather than on the skipped content rule.")]
	public async Task PageSyncTool_Should_Bypass_Content_Validation_When_Explicitly_Disabled() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		string missingSchemaName = $"UsrSyncValidationBypass_{Guid.NewGuid():N}";
		string inlinePlaceholderBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { "
			+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrInput\",\"values\":{\"type\":\"crt.Input\",\"placeholder\":\"Type a value\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, "
			+ "handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
			+ "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
			+ "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		await using ArrangeContext context = await ArrangeAsync();

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = missingSchemaName,
							["body"] = inlinePlaceholderBody
						}
					},
					["validate"] = false
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the bypass result must still be a structured sync-pages response");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted");
		(response.Pages[0].Error ?? string.Empty).Should().NotContain("placeholder",
			because: "validate=false must skip the content rule on BOTH the tool-level chain and the command-level chain");
		response.Pages[0].Success.Should().BeFalse(
			because: "the schema does not exist, so the call must fail after the skipped validation - never save");
	}

	[Test]
	[Description("sync-pages accepts a per-page force=true alongside validate=false: the flags are orthogonal, so the pair must not be refused. Uses a schema name that does not exist, so nothing is saved.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages accepts force=true together with validate=false")]
	[AllureDescription("Sends a valid page body carrying force=true through sync-pages with validate=false against a non-existent schema and verifies the call is not refused on the flag combination itself - the remaining failure comes from schema resolution.")]
	public async Task PageSyncTool_Should_Accept_Forced_Page_When_Validation_Is_Disabled() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		string forcedSchemaName = $"UsrSyncForcedBypass_{Guid.NewGuid():N}";
		await using ArrangeContext context = await ArrangeAsync();

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = forcedSchemaName,
							["body"] = ValidPageBody,
							["force"] = true
						}
					},
					["validate"] = false
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the rejection must be reported as a structured sync-pages response");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted");
		(response.Pages[0].Error ?? string.Empty).Should().NotContain("cannot be combined",
			because: "the flag pair itself must not be refused - one gates content checks, the other the baseline guard");
		response.Pages[0].Success.Should().BeFalse(
			because: "the schema does not exist, so the call still fails - on schema resolution, never on the flag pair");
	}

	[Test]
	[Description("Rejects a marker-valid page body that sets a user-visible text property (placeholder) to an inline string literal instead of a localizable-string binding, before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects inline placeholder literal during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a marker-valid page body whose inserted crt.Input carries a hardcoded placeholder through sync-pages with validation enabled, and verifies that the localizable-text check fails the call without requiring a real page save.")]
	public async Task PageSyncTool_Should_Reject_Inline_Placeholder_Literal_When_Validation_Is_Enabled() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		string inlinePlaceholderBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[" +
			"{\"operation\":\"insert\",\"name\":\"EmailField\",\"values\":{\"type\":\"crt.Input\"," +
			"\"control\":\"$Email\",\"placeholder\":\"name@firm.com\"}}" +
			"]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		await using ArrangeContext context = await ArrangeAsync();
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrInlinePlaceholder_{Guid.NewGuid():N}",
							["body"] = inlinePlaceholderBody
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "validation failures should be reported as structured tool results");
		response.Success.Should().BeFalse(
			because: "client-side validation should reject a hardcoded placeholder that cannot be translated");
		response.Pages.Should().ContainSingle(because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(because: "the inline placeholder literal must fail validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned when validation is enabled");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "the localizable-text rule is a content-level validator");
		response.Pages[0].Validation.Errors!.Should().Contain(
			e => e.Contains("EmailField") && e.Contains("placeholder") && e.Contains("page-schema-resources"),
			because: "the diagnostic must name the node, the offending property, and point to the localization guide");
	}

	[Test]
	[Description("sync-pages fails fast at the JavaScript-syntax gate BEFORE any remote save when a body contains an `await X = Y` assignment shape (the actual production incident). Verifies the gate runs end-to-end through the real MCP transport per the AC.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages fails fast on JavaScript syntax error before any remote save")]
	[AllureDescription("Starts the real clio MCP server, sends a single-page sync-pages call with the incident body (`await request.$context.X = Y`), and verifies that the per-page result carries the JavaScript-syntax-error message and the 'NOT sent to Creatio' assurance — without any remote save attempted.")]
	public async Task PageSyncTool_Should_FailFast_When_Body_Has_JavaScript_Syntax_Error() {
		await using ArrangeContext context = await ArrangeAsync();
		// `await` cannot be an assignment target; no environment-name because the
		// syntax gate must short-circuit before environment resolution.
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

		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrSyntaxIncident_{Guid.NewGuid():N}",
							["body"] = nonValidBody
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "the syntax failure is a structured tool response, not an MCP transport error");
		response.Success.Should().BeFalse(
			because: "the incident body must be rejected end-to-end via the real MCP transport — the unit test alone is not enough per AGENTS.md MCP e2e rule");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted");
		response.Pages[0].Success.Should().BeFalse(
			because: "the per-page result must mirror the overall failure");
		response.Pages[0].Error.Should().Contain("JavaScript syntax error",
			because: "the agent-facing error must name the actual class of problem (parser rejection) so the caller does not chase a phantom environment or marker failure");
		response.Pages[0].Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the broken body did not reach the server without inspecting logs, even when the failure surfaces through the MCP wire");
	}

	[Test]
	[Description("sync-pages fails fast at the AST lint gate when a custom converter uses the reserved `crt.*` prefix — the lint rule `converter-crt-prefix-reserved` is unique to the AST pass (the regex layer treats `crt.*` as a valid vendor prefix), so this body is what proves the lint pass surfaces through the real MCP transport, with no remote save attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages fails fast on converter-crt-prefix-reserved lint error")]
	[AllureDescription("Starts the real clio MCP server and submits a body whose `converters` section registers a custom converter under the reserved `crt.*` namespace. The existing regex validators accept the body (their shape checks explicitly skip `crt.*` keys); verifying the per-page response carries `Page body lint failed` confirms the AST lint pass surfaces end-to-end through the real MCP wire.")]
	public async Task PageSyncTool_Should_FailFast_When_Custom_Converter_Uses_Crt_Prefix() {
		await using ArrangeContext context = await ArrangeAsync();
		// Body uses the reserved `crt.*` namespace for a custom converter
		// — only the AST lint pass catches this; the regex layer treats
		// `crt.*` as a valid vendor prefix.
		string crtPrefixConverterBody =
			"define(\"Bad_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{ \"crt.MyConverter\": function(v) { return v; } }/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrLintCrtConverter_{Guid.NewGuid():N}",
							["body"] = crtPrefixConverterBody
						}
					}
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "the lint failure is a structured tool response, not an MCP transport error");
		response.Success.Should().BeFalse(
			because: "the reserved `crt.*` namespace is for Creatio built-in converters; lint must catch the custom-name usage end-to-end via the real MCP transport per AGENTS.md MCP rule");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted");
		response.Pages[0].Success.Should().BeFalse(
			because: "the per-page result must mirror the overall failure");
		response.Pages[0].Error.Should().Contain("Page body lint failed",
			because: "the canonical lint error prefix is the contract surface the agent keys on to distinguish lint rejection from syntax rejection");
		response.Pages[0].Error.Should().Contain("converter-crt-prefix-reserved",
			because: "the rule id must be visible in the wire response so the agent can map the failure back to the guidance doc that describes the anti-pattern");
		response.Pages[0].Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the body did not reach the server without inspecting logs, mirroring the syntax-gate tail");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A NON-dry-run sync-pages of a body whose handler calls an uninitialized or Designer-discarded helper fails at the lint gate and leaves the page on the stand byte-identical — the existing lint scenario targets a page that does not exist, so it cannot show that a real save was prevented.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages blocks a real save on unsafe helper calls and leaves the page unchanged")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: captures the body with get-page, submits a marker-complete body whose returned handler calls a helper either declared inside an `if (false)` block or discarded by Designer, asserts the lint gate rejects the page, then re-reads the page and asserts the stored body is unchanged.")]
	public async Task PageSyncTool_Should_Block_Real_Save_And_Leave_Page_Unchanged_When_HelperIsUnsafe(bool designerDiscarded) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping the real-save lint-gate test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);

		// Act 1: capture the body the stand currently holds.
		CallToolResult baselineResult = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["environment-name"] = environmentName
				}
			},
			context.CancellationTokenSource.Token);
		PageGetResponse baseline = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(baselineResult);
		baseline.Success.Should().BeTrue(
			because: $"get-page must succeed for the seeded page '{SavePage}' before the gate can be proven. Error: {baseline.Error}");
		string originalBody = await File.ReadAllTextAsync(baseline.Files.BodyFile);

		// Act 2: the real save path — no dry-run — with a body only the AST lint pass rejects.
		CallToolResult syncResult = await SyncBodyAsync(context, environmentName,
			(designerDiscarded ? PageLintProbeBodies.DesignerDiscardedHelper(SavePage) : PageLintProbeBodies.ConditionallyDeclaredHelper(SavePage)));
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(syncResult);

		// Act 3: read the page back.
		CallToolResult readbackResult = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["environment-name"] = environmentName
				}
			},
			context.CancellationTokenSource.Token);
		PageGetResponse readback = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(readbackResult);
		string? bodyAfter = readback.Success ? await File.ReadAllTextAsync(readback.Files.BodyFile) : null;

		// Assert
		// When the gate lets the probe body through - the failure this test exists to catch - the shared
		// page is put back by the fixture's [TearDown], which also fails the test when that reset is refused.
		response.Success.Should().BeFalse(
			because: "the helper is either uninitialized now or removed by the next Designer save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted");
		response.Pages[0].Error.Should().Contain("Page body lint failed",
			because: "the canonical lint prefix is what tells the agent this was a lint rejection rather than a syntax or transport failure");
		response.Pages[0].Error.Should().Contain(designerDiscarded ? "designer-unsafe-section-call" : "undefined-section-call",
			because: "the rule id must reach the wire so the agent can map the refusal back to the authoring rule");
		readback.Success.Should().BeTrue(
			because: $"the page must still be readable after the refused write. Error: {readback.Error}");
		bodyAfter.Should().Be(originalBody,
			because: "a refused write must leave the stand untouched — this is the assertion the dry-run scenario cannot make");
	}

	[Test]
	[Description("ENG-108457 AC2/AC4: live, a sync-pages page with require-checksum and no checksum baseline is refused with a per-page checksum-missing conflict and the stored page is not changed.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages require-checksum refuses a page with no checksum baseline")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: get-page captures the body, sync-pages saves a changed body with per-page require-checksum, no checksum and an empty .clio-pages anchor, and must return conflict:true / checksum-missing / conflict-check applied; a re-read must show the body unchanged.")]
	public async Task PageSyncTool_Should_Refuse_Page_When_RequireChecksum_And_No_Baseline() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping the sync-pages require-checksum test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string emptyAnchorDir = Directory.CreateTempSubdirectory("clio-e2e-sync-require-").FullName;
		try {
			PageGetResponse baseline = await ReadSavePageAsync(context, environmentName);
			baseline.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{SavePage}'. Error: {baseline.Error}");
			string originalBody = await File.ReadAllTextAsync(baseline.Files.BodyFile);
			string changedBody = originalBody.Replace(
				"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
				"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"remove\",\"name\":\"UsrE2ERequireChecksumProbe\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/");
			changedBody.Should().NotBe(originalBody,
				because: "the seeded page must carry an empty viewConfigDiff, or the unchanged-body assertion proves nothing");

			// Act
			CallToolResult syncResult = await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["pages"] = new[] {
							new Dictionary<string, object?> {
								["schema-name"] = SavePage,
								["body"] = changedBody,
								["require-checksum"] = true
							}
						},
						["environment-name"] = environmentName,
						["output-directory"] = emptyAnchorDir,
						["validate"] = false
					}
				},
				context.CancellationTokenSource.Token);
			PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(syncResult);
			PageGetResponse readback = await ReadSavePageAsync(context, environmentName);

			// Assert
			response.Pages.Should().ContainSingle(because: "one page was submitted");
			response.Pages[0].Success.Should().BeFalse(because: "require-checksum forbids a save with nothing to compare with");
			response.Pages[0].Conflict.Should().BeTrue(
				because: $"the refusal must be a per-page conflict. Error: {response.Pages[0].Error}");
			response.Pages[0].ConflictDetails!.Reason.Should().Be("checksum-missing",
				because: "neither a per-page checksum nor a .clio-pages baseline was available");
			response.Pages[0].ConflictCheck.Should().Be("applied",
				because: "AC2: a conflict, not conflict-check: not-applied");
			readback.Success.Should().BeTrue(because: $"the page must still be readable. Error: {readback.Error}");
			(await File.ReadAllTextAsync(readback.Files.BodyFile)).Should().Be(originalBody,
				because: "a refused page must leave the stand untouched");
		} finally {
			try { Directory.Delete(emptyAnchorDir, recursive: true); } catch { /* best-effort temp cleanup */ }
		}
	}

	private static async Task<PageGetResponse> ReadSavePageAsync(ArrangeContext context, string environmentName) {
		CallToolResult result = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["environment-name"] = environmentName
				}
			},
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);
	}

	/// <summary>Saves one body to <c>SavePage</c> through the real (non-dry-run) sync-pages path.</summary>
	private static Task<CallToolResult> SyncBodyAsync(ArrangeContext context, string environmentName,
		string body) =>
		context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = SavePage,
							["body"] = body
						}
					},
					["environment-name"] = environmentName,
					["skip-sampling"] = true
				}
			},
			context.CancellationTokenSource.Token);

	[Test]
	[Description("Keeps JavaScript handlers out of JSON content validation failures.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages ignores handler JavaScript during content validation")]
	[AllureDescription("Uses any reachable environment, sends a page body with JavaScript handlers plus a malformed JSON-backed marker, and verifies that validation reports the real JSON marker instead of the handler block.")]
	public async Task PageSyncTool_Should_Not_Report_Handler_Marker_As_Invalid_Json() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithHandlerAndBrokenJson = ValidPageBody
			.Replace(
				"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
				"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"name\":\"DataTable\"},,]/**SCHEMA_VIEW_CONFIG_DIFF*/")
			.Replace(
				"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
				"/**SCHEMA_HANDLERS*/[{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => { await next?.handle(request); } }]/**SCHEMA_HANDLERS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrHandlerValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithHandlerAndBrokenJson
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "validation failures should stay in the structured response");
		response.Success.Should().BeFalse(
			because: "the malformed JSON-backed marker should still fail validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "sync-pages should return validation details for the rejected body");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "viewConfigDiff contains invalid JSON-like content");
		response.Pages[0].Error.Should().Contain("SCHEMA_VIEW_CONFIG_DIFF",
			because: "the malformed JSON-backed marker should be identified in the validation error");
		response.Pages[0].Error.Should().NotContain("SCHEMA_HANDLERS",
			because: "handler blocks may contain JavaScript and should not be parsed as JSON");
	}

	[Test]
	[Description("Keeps JavaScript converters and validators out of JSON content validation failures.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages ignores converter and validator JavaScript during content validation")]
	[AllureDescription("Uses a reachable sandbox environment, sends a page body with function-based converters and validators plus a malformed JSON-backed marker, and verifies that validation reports the real JSON marker instead of SCHEMA_CONVERTERS or SCHEMA_VALIDATORS.")]
	public async Task PageSyncTool_Should_Not_Report_Converter_Or_Validator_Markers_As_Invalid_Json() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName to run sync-pages validation E2E.");
		}
		// The resolver may fall back to another registered stand, so its ANSWER is the environment
		// the test must use. Discarding it and keeping the configured name sent the call to a stand
		// already known to be unreachable, turning a skip into a failure.
		environmentName = await ReachableSandboxEnvironment.ResolveAsync(settings);
		if (environmentName is null) {
			Assert.Ignore($"sync-pages validation E2E requires a reachable sandbox environment. '{settings.Sandbox.EnvironmentName}' was not reachable.");
		}

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithConverterValidatorAndBrokenJson = ValidPageBody
			.Replace(
				"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
				"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"name\":\"DataTable\"},,]/**SCHEMA_VIEW_CONFIG_DIFF*/")
			.Replace(
				"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
				"/**SCHEMA_CONVERTERS*/{ \"usr.ToUpperCase\": function(value) { return value?.toUpperCase() ?? \"\"; } }/**SCHEMA_CONVERTERS*/")
			.Replace(
				"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
				"/**SCHEMA_VALIDATORS*/{ \"usr.ValidateFieldValue\": { \"validator\": function(config) { return function(control) { return control.value !== config.invalidName ? null : { \"usr.ValidateFieldValue\": { message: config.message } }; }; }, \"params\": [{ \"name\": \"invalidName\" }, { \"name\": \"message\" }], \"async\": false } }/**SCHEMA_VALIDATORS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrConverterValidatorValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithConverterValidatorAndBrokenJson
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "validation failures should stay in the structured response");
		response.Success.Should().BeFalse(
			because: "the malformed JSON-backed marker should still fail validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "sync-pages should return validation details for the rejected body");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "viewConfigDiff contains invalid JSON-like content");
		response.Pages[0].Error.Should().Contain("SCHEMA_VIEW_CONFIG_DIFF",
			because: "the malformed JSON-backed marker should be identified in the validation error");
		response.Pages[0].Error.Should().NotContain("SCHEMA_CONVERTERS",
			because: "converter blocks may contain JavaScript functions and should not be parsed as JSON");
		response.Pages[0].Error.Should().NotContain("SCHEMA_VALIDATORS",
			because: "validator blocks may contain JavaScript functions and should not be parsed as JSON");
	}

	[Test]
	[Description("Rejects proxy standard field bindings through the real MCP server before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects proxy field bindings during semantic validation")]
	[AllureDescription("Uses any reachable environment, sends a page body with a standard field bound through a proxy Usr attribute, and verifies that semantic validation blocks the save with a structured response.")]
	public async Task PageSyncTool_Should_Reject_Proxy_Field_Bindings_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithProxyBinding = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.PDS_UsrStatus\",\"control\":\"$UsrStatus\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"values\":{\"UsrStatus\":{\"modelConfig\":{\"path\":\"PDS.UsrStatus\"}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrProxyValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithProxyBinding
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "semantic validation failures should stay in the structured tool response");
		response.Success.Should().BeFalse(
			because: "the broken proxy binding should be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail semantic validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "semantic field validation contributes to the content-ok decision");
		response.Pages[0].Error.Should().Contain("$UsrStatus")
			.And.Contain("$PDS_UsrStatus",
				because: "the failure should explain both the rejected proxy binding and the expected datasource binding");
	}

	[Test]
	[Description("Rejects non-array handlers through the real MCP server before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects non-array handlers during semantic validation")]
	[AllureDescription("Uses any reachable environment, sends a page body with SCHEMA_HANDLERS authored as an object instead of an array, and verifies that client-side validation blocks the save with a structured response.")]
	public async Task PageSyncTool_Should_Reject_NonArray_Handlers_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithNonArrayHandlers = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"/**SCHEMA_HANDLERS*/{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => { await next?.handle(request); } }/**SCHEMA_HANDLERS*/, " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrInvalidHandlers_{Guid.NewGuid():N}",
							["body"] = bodyWithNonArrayHandlers
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "handler validation failures should stay in the structured tool response");
		response.Success.Should().BeFalse(
			because: "sync-pages should reject schemas where SCHEMA_HANDLERS is no longer an array literal");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail handler-shape validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "handler-shape validation contributes to the content-ok decision");
		response.Pages[0].Error.Should().Contain("SCHEMA_HANDLERS")
			.And.Contain("array literal",
				because: "the failure should explain that the handlers section must stay an array");
	}

	[Test]
	[Description("ENG-107305: a grid that binds selectionState without _selectionOptions reaches the sync-pages result as a grid-selection-without-write-back warning over the real MCP transport, and the seeded page is still saved; the original body is restored in teardown.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages saves a page and warns about a grid selection that is never written back")]
	[AllureDescription("Reads ClioMcp_BlankPageToSave through get-page, replaces its viewConfigDiff with a DataGrid that binds selectionState without _selectionOptions and its viewModelConfigDiff with the bound attribute, saves it with sync-pages and validate=true, and verifies the save succeeds and the per-page warnings carry grid-selection-without-write-back. The seeded-page lease restores the original body in teardown.")]
	public async Task PageSyncTool_Should_Save_And_Warn_On_Grid_Selection_Without_WriteBack() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages grid-selection save test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string body = await ReadSeededBodyAsync(context, environmentName);
		string changedBody = ReplaceSection(body, "SCHEMA_VIEW_CONFIG_DIFF",
			PageUpdateToolE2ETests.GridSelectionViewConfigDiff(hasWriteBack: false));
		changedBody = ReplaceSection(changedBody, "SCHEMA_VIEW_MODEL_CONFIG_DIFF",
			PageUpdateToolE2ETests.GridSelectionViewModelConfigDiff);
		changedBody.Should().Contain("UsrClioE2EGridProbe",
			because: "the seeded page body carries a SCHEMA_VIEW_CONFIG_DIFF section to replace");

		// Act
		PageSyncResponse syncResponse = await SyncWithValidationAsync(context, environmentName, changedBody);

		// Assert
		syncResponse.Success.Should().BeTrue(
			because: $"the grid-selection rule is a warning and must not reject the save. Per-page error: {syncResponse.Pages.FirstOrDefault()?.Error}");
		(syncResponse.Pages[0].Validation?.Warnings ?? []).Should().Contain(
			warning => warning.Contains("grid-selection-without-write-back"),
			because: "the grid binds selectionState but never writes the selection back");
	}

	[Test]
	[Description("A code-quality finding (a catch block that only logs) reaches the sync-pages result as a warning over the real MCP transport and the seeded page is still saved; the original body is restored in teardown.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages saves a page and carries its code-quality warnings")]
	[AllureDescription("Reads ClioMcp_BlankPageToSave through get-page, replaces its SCHEMA_HANDLERS section with a handler whose catch block only calls console.error, saves it with sync-pages and validate=true, and verifies the save succeeds and the per-page validation warnings carry catch-log-only. The seeded-page lease restores the original body in teardown.")]
	public async Task PageSyncTool_Should_Save_And_Warn_On_Code_Quality() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages code-quality save test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string body = await ReadSeededBodyAsync(context, environmentName);
		string changedBody = ReplaceSection(body, "SCHEMA_HANDLERS",
			"[{request:\"usr.ClioE2EQualityProbe\",handler:async (request, next)=>{ "
			+ "try { await request.$context.save(); } catch (e) { console.error(e); } return next?.handle(request); }}]");
		changedBody.Should().Contain("usr.ClioE2EQualityProbe", because: "the seeded page body carries a SCHEMA_HANDLERS section to replace");

		// Act
		PageSyncResponse syncResponse = await SyncWithValidationAsync(context, environmentName, changedBody);

		// Assert
		syncResponse.Success.Should().BeTrue(
			because: $"code-quality rules are warnings and must not reject the save. Per-page error: {syncResponse.Pages.FirstOrDefault()?.Error}");
		(syncResponse.Pages[0].Validation?.Warnings ?? []).Should().Contain(
			warning => warning.Contains(PageBodyAstLinter.RuleCatchLogOnly),
			because: "the save-time lint must tell the agent the catch block swallows the error");
	}

	[Test]
	[Description("APD-21135, review of 71c6919: sync-pages reads saved list settings before its batch and reports after it. Re-saving the seeded page, which nobody saved list settings for, answers with no saved-list-settings and no validation warning that the saved settings could not be checked.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages re-saves a page nobody saved list settings for without a saved-list-settings report")]
	[AllureDescription("Reads ClioMcp_BlankPageToSave through get-page, saves the same body with sync-pages and validate=true, and verifies the save succeeds, the page result has no saved-list-settings, and its validation warnings carry no saved-settings check failure. The seeded-page lease restores the original body in teardown.")]
	public async Task PageSyncTool_Should_Not_Report_SavedListSettings_When_Nobody_Saved_Any() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages saved list settings test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string body = await ReadSeededBodyAsync(context, environmentName);

		// Act
		PageSyncResponse syncResponse = await SyncWithValidationAsync(context, environmentName, body);

		// Assert
		syncResponse.Success.Should().BeTrue(
			because: $"re-saving the seeded page's own body must succeed. Per-page error: {syncResponse.Pages.FirstOrDefault()?.Error}");
		syncResponse.Pages[0].SavedListSettings.Should().BeNull(
			because: $"nobody saved list settings for the seeded page, so the check names nobody: {syncResponse.Pages[0].SavedListSettings?.Note}");
		(syncResponse.Pages[0].Validation?.Warnings ?? []).Should().NotContain(
			warning => warning.StartsWith(SavedListSettingsProbe.WarningPrefix, StringComparison.Ordinal),
			because: "the check must run in full on a real stand");
	}

	[TestCase(true, TestName = "PageSyncTool_Should_Name_The_Owner_Of_A_Layout_Under_The_Lists_Own_Key")]
	[TestCase(false, TestName = "PageSyncTool_Should_Name_The_Owner_Of_A_Layout_Under_The_Pages_Key")]
	[Description("APD-21135, review of f2512b159: a person who saved their own layout of a list is named after sync-pages takes a column off that list. The layout is saved through the endpoint the browser uses and reset the same way in the end, so the select, get-page before and after the save, and the object's columns are all read from the stand. It is saved both under the list's own key, as the browser does today, and under the page's key, as earlier versions did.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages names the owner of a saved list layout the save left behind")]
	[AllureDescription("Creates a page, saves a list with two columns to it with sync-pages, saves a list layout for the current user through DataService UserSchemaProfile, then saves the page without one of the columns. The page result must name the user: the removed column in replaced and a column with no row attribute in broken, or the user in unchecked-owners on a site that does not return ObjectData. The saved layout is reset and the page deleted at the end.")]
	public async Task PageSyncTool_Should_Name_The_Owner_Whose_Saved_Layout_The_Save_Left_Behind(bool underTheListsKey) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages saved list settings test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		string pageName = $"UsrE2E_SavedLayout_{Guid.NewGuid():N}"[..40];
		try {
			await CreateOwnPageAsync(context, environmentName, pageName);
			string body = await ReadBodyAsync(context, environmentName, pageName);
			PageSyncResponse listSaved = await SyncWithValidationAsync(context, environmentName,
				ContactListBody(body, "PDS_Name", "PDS_CreatedOn"), pageName);
			listSaved.Success.Should().BeTrue(
				because: $"the page needs a list before somebody can save a layout of it. Per-page error: {listSaved.Pages.FirstOrDefault()?.Error}");
			(string key, string layout) = underTheListsKey
				? (ListsOwnKey(pageName), ContactListDesignSettings)
				: (PagesKey(pageName), SavedContactListLayout);
			await SaveOwnListLayoutAsync(settings, environmentName, key, layout);

			// Act
			PageSyncResponse syncResponse = await SyncWithValidationAsync(context, environmentName,
				ContactListBody(body, "PDS_Name"), pageName);

			// Assert
			syncResponse.Success.Should().BeTrue(
				because: $"the check never fails a save. Per-page error: {syncResponse.Pages.FirstOrDefault()?.Error}");
			SavedListSettingsReport? report = syncResponse.Pages[0].SavedListSettings;
			report.Should().NotBeNull(because: "the current user saved a layout of the list this save changed. Warnings: "
				+ string.Join(" | ", syncResponse.Pages[0].Validation?.Warnings ?? []));
			// A .NET Framework site refuses ObjectData in a select; then the owner is named as unchecked.
			if (report!.UncheckedOwners is { } uncheckedOwners) {
				uncheckedOwners.Should().ContainSingle(because: "only the current user saved a layout of this page");
				return;
			}
			SavedListSettingsOwner replaced = report.Replaced.Should().ContainSingle(
				because: "only the current user saved a layout of this page").Which;
			replaced.List.Should().Be(ContactListName, because: "the owner is named under the list's name on the page");
			replaced.Columns.Should().Equal(["PDS_CreatedOn"], because: "the save took this column off the list");
			report.Broken.Should().ContainSingle(because: "only the current user saved a layout of this page")
				.Which.Columns.Should().Equal(["UsrClioE2EGone"], because: "no row attribute exists for this column");
		} finally {
			await RemoveOwnPageAsync(settings, environmentName, pageName);
		}
	}

	private static async Task CreateOwnPageAsync(ArrangeContext context, string environmentName, string pageName) {
		CallToolResult createResult = await context.Session.CallToolAsync(
			PageCreateTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = pageName,
					["template"] = "BlankPageTemplate",
					["package-name"] = "Custom",
					["caption"] = "E2E saved list layout",
					["environment-name"] = environmentName
				}
			},
			context.CancellationTokenSource.Token);
		PageCreateResponse created = EntitySchemaStructuredResultParser.Extract<PageCreateResponse>(createResult);
		created.Success.Should().BeTrue(because: $"the scenario needs a page of its own. Error: {created.Error}");
	}

	// Every step runs even when an earlier one fails; none hides the assertion that failed in the test.
	private static async Task RemoveOwnPageAsync(McpE2ESettings settings, string environmentName, string pageName) {
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(3));
		ClioCliCommandResult listReset = await ClioCliCommandRunner.RunAsync(settings,
			SaveListLayoutArguments(environmentName, ListsOwnKey(pageName), string.Empty), cancellationToken: cts.Token);
		ClioCliCommandResult pageReset = await ClioCliCommandRunner.RunAsync(settings,
			SaveListLayoutArguments(environmentName, PagesKey(pageName), string.Empty), cancellationToken: cts.Token);
		ClioCliCommandResult deleted = await ClioCliCommandRunner.RunAsync(settings,
			["delete-schema", pageName, "--remote", "-e", environmentName], cancellationToken: cts.Token);
		if (listReset.ExitCode != 0 || pageReset.ExitCode != 0 || deleted.ExitCode != 0) {
			await TestContext.Error.WriteLineAsync($"Cleanup of {pageName} is not complete: layout resets exited with "
				+ $"{listReset.ExitCode} and {pageReset.ExitCode}, page delete with {deleted.ExitCode}. "
				+ $"{deleted.StandardOutput} {deleted.StandardError}");
		}
	}

	private const string ContactListName = "UsrClioE2EContactList";

	// The current user's own layout of the list, in the shape the browser of Creatio 10.2.1119 saved under the list's own
	// key after a column resize (24 Dec 2026): the two columns the page had, and one that no page or object declares.
	private const string ContactListDesignSettings =
		"""{"columns":[{"viewModelMetadata":{"attributeName":"PDS_Id"},"modelMetadata":{"name":"Id","path":"Id"}},{"viewMetadata":{"code":"PDS_Name","width":344},"modelMetadata":{"type":"default","path":"Name","name":"Name"}},{"viewMetadata":{"code":"PDS_CreatedOn"},"modelMetadata":{"type":"default","path":"CreatedOn","name":"CreatedOn"}},{"viewMetadata":{"code":"UsrClioE2EGone"}}],"sorting":[],"resources":{"localizableStrings":{}}}""";

	// The same layout as earlier versions saved it under the page's key: a diff of the page.
	private const string SavedContactListLayout =
		$$$$"""{"schema":{"viewConfigDiff":[{"operation":"merge","name":"{{{{ContactListName}}}}","values":{"_designOptions":{"designSettings":{{{{ContactListDesignSettings}}}}}}}]}}""";

	private static string ListsOwnKey(string pageName) =>
		pageName + SavedPageSettingsReader.KeySeparator + ContactListName;

	private static string PagesKey(string pageName) => SavedPageSettingsReader.KeyPrefix + pageName;

	/// <summary>Saves the current user's list layout the way the browser does.</summary>
	private static async Task SaveOwnListLayoutAsync(McpE2ESettings settings, string environmentName, string key,
		string layout) {
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(2));
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(settings,
			SaveListLayoutArguments(environmentName, key, layout), cancellationToken: cts.Token);
	}

	/// <summary>The call behind the browser's list settings; an empty layout deletes the row, as "Restore default
	/// settings" does.</summary>
	private static string[] SaveListLayoutArguments(string environmentName, string key, string layout) => [
		"call-service", "-e", environmentName, "--service-path", "DataService/json/SyncReply/UserSchemaProfile",
		"-b", JsonSerializer.Serialize(new { key, data = layout, sysAdminUnitIds = Array.Empty<string>() })
	];

	/// <summary>A blank page's body with a list of contacts that shows <paramref name="columns"/>; the row attributes
	/// of both possible columns stay declared.</summary>
	private static string ContactListBody(string body, params string[] columns) {
		string gridColumns = string.Join(",", columns.Select((code, index) =>
			$$"""{"id":"0e2e0000-0000-4000-8000-00000000000{{index}}","code":"{{code}}","caption":"#ResourceString({{code}})#","dataValueType":1}"""));
		string changed = ReplaceSection(body, "SCHEMA_VIEW_CONFIG_DIFF",
			$$$"""[{"operation":"insert","name":"{{{ContactListName}}}","parentName":"MainContainer","propertyName":"items","index":0,"values":{"type":"crt.DataGrid","items":"$UsrClioE2EContacts","columns":[{{{gridColumns}}}]}}]""");
		changed = ReplaceSection(changed, "SCHEMA_VIEW_MODEL_CONFIG_DIFF",
			"""[{"operation":"merge","path":[],"values":{"attributes":{"UsrClioE2EContacts":{"isCollection":true,"modelConfig":{"path":"PDS"},"viewModelConfig":{"attributes":{"PDS_Name":{"modelConfig":{"path":"PDS.Name"}},"PDS_CreatedOn":{"modelConfig":{"path":"PDS.CreatedOn"}}}}}}}}]""");
		changed = ReplaceSection(changed, "SCHEMA_MODEL_CONFIG_DIFF",
			"""[{"operation":"merge","path":[],"values":{"dataSources":{"PDS":{"type":"crt.EntityDataSource","scope":"viewElement","config":{"entitySchemaName":"Contact","attributes":{"Name":{"path":"Name"},"CreatedOn":{"path":"CreatedOn"}}}}}}}]""");
		changed.Should().Contain(ContactListName,
			because: "the blank page body carries the sections to replace");
		return changed;
	}

	/// <summary>Reads the seeded page through get-page and returns its body.</summary>
	private static Task<string> ReadSeededBodyAsync(ArrangeContext context, string environmentName) =>
		ReadBodyAsync(context, environmentName, SavePage);

	private static async Task<string> ReadBodyAsync(ArrangeContext context, string environmentName, string pageName) {
		CallToolResult getResult = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = pageName,
					["environment-name"] = environmentName
				}
			},
			context.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
		getResponse.Success.Should().BeTrue(because: $"get-page must read '{pageName}' first. Error: {getResponse.Error}");
		return await File.ReadAllTextAsync(getResponse.Files.BodyFile);
	}

	/// <summary>Saves one body of a page, the seeded one by default, through sync-pages with validation on.</summary>
	private static async Task<PageSyncResponse> SyncWithValidationAsync(ArrangeContext context, string environmentName,
		string changedBody, string pageName = SavePage) {
		CallToolResult syncResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = pageName,
							["body"] = changedBody
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		syncResult.IsError.Should().NotBeTrue(because: "the save should produce a structured sync-pages response");
		return EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(syncResult);
	}

	/// <summary>Replaces the content of one marker-delimited section of a page body.</summary>
	private static string ReplaceSection(string body, string marker, string content) =>
		Regex.Replace(body, $@"/\*\*{marker}\*/[\s\S]*?/\*\*{marker}\*/",
			($"/**{marker}*/" + content + $"/**{marker}*/").Replace("$", "$$"), RegexOptions.None, TimeSpan.FromSeconds(1));

	[Test]
	[Description("Writes a unique reversible marker to the seeded Freedom UI page, polls get-page within a short bounded budget until the write is observable after sync-pages returns, and restores the original body.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages makes a completed write observable within a short bounded poll")]
	[AllureDescription("Uses the real clio MCP server to append a unique JavaScript comment to ClioMcp_BlankPageToSave, polls get-page within a short bounded budget after sync-pages returns, verifies the marker becomes visible without a fixed settling delay, and restores the original body in cleanup.")]
	public async Task PageSyncTool_Should_Make_Completed_Write_Immediately_Observable() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages save-and-verify test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		// What each call resolved, kept for the failure message: on a stale read-back it shows whether the
		// read came from the schema the save wrote (same editable schema, checksum moved, old body) or from
		// another one (another schema UId or design package, or the checksum the page had before the save).
		List<string> observations = [];

		// Act 1: get-page reads the seeded page's body to disk
		CallToolResult getResult = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["environment-name"] = environmentName
				}
			},
			context.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);

		getResult.IsError.Should().NotBeTrue(
			because: $"get-page should return a structured payload for the seeded page '{SavePage}' before the reversible save can run");
		getResponse.Success.Should().BeTrue(
			because: $"get-page must succeed for the seeded page '{SavePage}'. Error: {getResponse.Error}");
		getResponse.Files.Should().NotBeNull(
			because: "successful get-page calls must return the materialized file paths");
		getResponse.Files.BodyFile.Should().NotBeNullOrWhiteSpace(
			because: "sync-pages needs a body-file path to read the raw body from disk");
		string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
		body.Should().NotBeNullOrWhiteSpace(
			because: "the reversible visibility check requires a non-empty original body");
		observations.Add($"before the save: {DescribeRead(getResponse, body, marker: null)}");
		string marker = $"// clio-sync-visibility-{Guid.NewGuid():N}";
		string changedBody = $"{body.TrimEnd()}{Environment.NewLine}{marker}{Environment.NewLine}";

		// Act 2: sync-pages saves a uniquely identifiable body with validation.
		CallToolResult syncResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = SavePage,
							["body"] = changedBody
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse syncResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(syncResult);

		// Assert sync-pages save succeeded.
		syncResult.IsError.Should().NotBeTrue(
			because: "the reversible save should produce a structured sync-pages response instead of a transport-level error");
		syncResponse.Success.Should().BeTrue(
			because: $"sync-pages must persist the uniquely marked body for '{SavePage}'. Per-page error: {syncResponse.Pages.FirstOrDefault()?.Error}");
		syncResponse.Pages.Should().ContainSingle(
			because: "one page was submitted for sync");
		syncResponse.Pages[0].Success.Should().BeTrue(
			because: $"per-page sync-pages result must succeed for '{SavePage}'. Error: {syncResponse.Pages[0].Error}");
		observations.Add(
			$"the save: checksumAfterSave={syncResponse.Pages[0].Digest?.Checksum ?? "none"} "
			+ $"conflictCheck={syncResponse.Pages[0].ConflictCheck ?? "none"} bodyLength={syncResponse.Pages[0].BodyLength} "
			+ $"warnings=[{string.Join(" | ", syncResponse.Pages[0].Validation?.Warnings ?? [])}]");

		// Act 3: read after sync-pages returns, polling briefly instead of reading exactly once. This
		// guards the removed fixed post-save delay: successful completion must itself be a sufficient
		// sequencing boundary for the next MCP operation, but the tool call returning is not always the
		// same instant as the write becoming visible to a subsequent read (observed twice in 60 CI
		// runs as a stale read-back body). The poll is bounded to a few seconds total
		// (MarkerReadbackAttempts x MarkerReadbackPollInterval) and stops as soon as the marker is
		// observed, so a genuinely immediate write still passes on the first attempt. A probe that
		// lands mid-write can get back an envelope EntitySchemaStructuredResultParser.Extract cannot
		// parse yet; treat that InvalidOperationException as "not yet" instead of letting it abort the
		// whole poll, the same way ApplicationToolE2ETests.WaitForCanonicalMainEntityAsync treats its
		// own transiently-unparsable probe.
		(CallToolResult readBackResult, PageGetResponse readBackResponse, string readBackBody) =
			await BoundedPollGate.PollUntilAsync(
				async pollToken => {
					CallToolResult pollResult = await context.Session.CallToolAsync(
						PageGetTool.ToolName,
						new Dictionary<string, object?> {
							["args"] = new Dictionary<string, object?> {
								["schema-name"] = SavePage,
								["environment-name"] = environmentName
							}
						},
						pollToken);
					PageGetResponse pollResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(pollResult);
					string pollBody = pollResponse.Success && !string.IsNullOrWhiteSpace(pollResponse.Files?.BodyFile)
						? await File.ReadAllTextAsync(pollResponse.Files!.BodyFile!, pollToken)
						: string.Empty;
					observations.Add($"read {observations.Count - 1} after the save: {DescribeRead(pollResponse, pollBody, marker)}");
					return (pollResult, pollResponse, pollBody);
				},
				probe => probe.pollBody.Contains(marker, StringComparison.Ordinal),
				MarkerReadbackAttempts,
				MarkerReadbackPollInterval,
				context.CancellationTokenSource.Token,
				isTransientProbeFailure: probeException => probeException is InvalidOperationException);
		// The visibility verdict is recorded BEFORE the restore, and so is what the stand holds when the write
		// was not seen: the restore overwrites that state. Nothing here retries a read or changes what the
		// assertions below require.
		bool writeObserved = readBackBody.Contains(marker, StringComparison.Ordinal);
		string visibilityDiagnostics = writeObserved
			? string.Empty
			: string.Join(Environment.NewLine, observations) + await DescribeSeededPageAsync(context.Session, environmentName);

		// Act 4: the test's own restore of the body it read, checked on ONE read. This is the assertion that
		// failed TeamCity build 16330482 (the read after the completed restore showed the body of an OLDER
		// save). It runs here and not in a finally block. An exception in it (a transport error, an
		// unparsable answer, its own timeout) is caught and reported NEXT TO the visibility verdict above,
		// never instead of it. Its own token: the operation token may be what the test is failing on.
		CallToolResult? restoreResult = null;
		PageSyncResponse? restoreResponse = null;
		CallToolResult? restoredReadResult = null;
		PageGetResponse? restoredReadResponse = null;
		string restoredBody = string.Empty;
		Exception? restoreFailure = null;
		try {
			using CancellationTokenSource restoreCts = new(TimeSpan.FromMinutes(2));
			restoreResult = await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = environmentName,
						["pages"] = new[] {
							new Dictionary<string, object?> {
								["schema-name"] = SavePage,
								["body"] = body,
								["force"] = true
							}
						},
						["validate"] = true
					}
				},
				restoreCts.Token);
			restoreResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(restoreResult);
			observations.Add(
				$"the restore: success={restoreResponse.Success} "
				+ $"checksumAfterSave={restoreResponse.Pages.FirstOrDefault()?.Digest?.Checksum ?? "none"} "
				+ $"conflictCheck={restoreResponse.Pages.FirstOrDefault()?.ConflictCheck ?? "none"}");
			restoredReadResult = await context.Session.CallToolAsync(
				PageGetTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = SavePage,
						["environment-name"] = environmentName
					}
				},
				restoreCts.Token);
			restoredReadResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(restoredReadResult);
			restoredBody = restoredReadResponse.Success && !string.IsNullOrWhiteSpace(restoredReadResponse.Files?.BodyFile)
				? await File.ReadAllTextAsync(restoredReadResponse.Files!.BodyFile!, restoreCts.Token)
				: string.Empty;
			observations.Add($"the single read after the restore: {DescribeRead(restoredReadResponse, restoredBody, marker)}");
		} catch (Exception failure) {
			// Not swallowed: restoreFailure fails the test in the scope below, next to the visibility verdict.
			restoreFailure = failure;
			observations.Add($"the restore threw {failure.GetType().Name}: {failure.Message}");
		}
		string restoreDiagnostics = restoreFailure is null && string.Equals(restoredBody, body, StringComparison.Ordinal)
			? string.Empty
			: string.Join(Environment.NewLine, observations) + await DescribeSeededPageAsync(context.Session, environmentName);

		// Assert the read-back proves the new write, not merely the pre-existing body, and that the single
		// read after the restore shows the restore. One scope: every failed assertion is reported.
		// The fixture's [TearDown] then resets the shared page and applies the same single-read rule to its
		// own reset, next to these assertions and not in their place.
		using AssertionScope assertions = new();
		readBackResult.IsError.Should().NotBeTrue(
			because: "reading back after sync-pages returns must be safe within the short observability polling budget");
		readBackResponse.Success.Should().BeTrue(
			because: $"get-page must observe '{SavePage}' within {MarkerReadbackAttempts} attempt(s) of the completed write");
		readBackResponse.Files.Should().NotBeNull(
			because: "a successful read-back must materialize the saved page files");
		readBackBody.Should().Contain(marker,
			because: "observing the unique marker proves the completed write became visible; polled up to "
				+ $"{MarkerReadbackAttempts} time(s) over ~{MarkerReadbackAttempts * MarkerReadbackPollInterval.TotalSeconds:0}s "
				+ "and the write was still not observable within that budget, so this is not a fixed-delay flake. "
				+ "What each call resolved, and the state before the restore: {0}",
			visibilityDiagnostics);
		restoreFailure.Should().BeNull(
			because: "the test's own restore of '{0}' must complete; it ran after the visibility verdict above, which is "
				+ "reported next to this failure. What each call resolved: {1}",
			SavePage, restoreDiagnostics);
		if (restoreFailure is not null) {
			return;
		}
		restoreResult!.IsError.Should().NotBeTrue(
			because: "the restore must return a structured sync-pages response");
		restoreResponse!.Success.Should().BeTrue(
			because: "sync-pages must restore the original body of '{0}'. Per-page error: {1}",
			SavePage, restoreResponse.Pages.FirstOrDefault()?.Error);
		restoredReadResult!.IsError.Should().NotBeTrue(
			because: "the read after the restore must return a structured get-page response");
		restoredReadResponse!.Success.Should().BeTrue(
			because: "get-page must read '{0}' after the restore. Error: {1}", SavePage, restoredReadResponse.Error);
		restoredBody.Should().Be(body,
			because: "the restore completed, so the very next read must return the body it wrote - the body the "
				+ "page had before the visibility test. One read, no poll: a read that still shows the marker or "
				+ "an older save is the defect. What each call resolved: {0}",
			restoreDiagnostics);
		restoredBody.Should().NotContain(marker,
			because: "the restore removed the unique visibility marker, and the next read must show that");
	}

	/// <summary>
	/// The facts of one <c>get-page</c> read that tell which stored schema it resolved and whether it shows
	/// the body the test saved.
	/// </summary>
	private static string DescribeRead(PageGetResponse response, string body, string? marker) =>
		response.Success
			? $"editableSchema={response.Editable?.EditableSchemaUId ?? "none"} "
				+ $"checksum={response.Editable?.Checksum ?? "none"} modifiedOn={response.Editable?.ModifiedOn ?? "none"} "
				+ $"designPackage={response.Page?.DesignPackageName} ({response.Page?.DesignPackageUId}) "
				+ $"willCreateReplacing={response.Page?.WillCreateReplacingInDesignPackage} bodyLength={body.Length}"
				+ (marker is null ? string.Empty : $" marker={body.Contains(marker, StringComparison.Ordinal)}")
			: $"failed: {response.Error}";

	/// <summary>
	/// Describes the shared page's stored layers for a failure message. Uses its own token: the test's token
	/// may be the reason the test is failing.
	/// </summary>
	private static async Task<string> DescribeSeededPageAsync(McpServerSession session, string environmentName) {
		using CancellationTokenSource diagnosticsCts = new(TimeSpan.FromMinutes(2));
		return await SeededBlankPage.DescribeAsync(session, environmentName, diagnosticsCts.Token);
	}

	private static async Task<string> ResolveReachableEnvironmentAsync(McpE2ESettings settings) =>
		// Destructive fixture: configured-only. The AllowDestructiveMcpTests opt-in authorizes writes to
		// the disposable stand named in settings, never to a fallback environment that merely answers.
		await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(
			settings,
			$"sync-pages MCP E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");

	[Test]
	[Description("ENG-91317: sync-pages surfaces a per-page conflict for a stale-baseline page after an out-of-band modification, and the per-page force flag overwrites it deliberately (restoring the seed body).")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages detects out-of-band schema modification per page and honors per-page force")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: (1) get-page anchored at a temp directory stores the checksum baseline; (2) an update-page anchored at a DIFFERENT temp directory simulates the out-of-band modification; (3) sync-pages from the first anchor must fail that page with conflict:true / conflict-details (checksum-mismatch); (4) the same batch entry resubmitted with force:true must overwrite, restoring the original blank body (built-in cleanup).")]
	public async Task PageSyncTool_Should_Surface_PerPage_Conflict_And_Honor_PerPage_Force() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages conflict-detection test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-sync-conflict-").FullName;
		string outOfBandDir = Directory.CreateTempSubdirectory("clio-e2e-sync-oob-").FullName;
		try {
			// Act 1: get-page anchored at sessionDir — captures the baseline.
			CallToolResult getResult = await context.Session.CallToolAsync(
				PageGetTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = SavePage,
						["environment-name"] = environmentName,
						["output-directory"] = sessionDir
					}
				},
				context.CancellationTokenSource.Token);
			PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{SavePage}'. Error: {getResponse.Error}");
			string originalBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);

			// Act 2: out-of-band modification via update-page anchored elsewhere (no baseline there).
			string outOfBandBody = BodyWithSyncContainer(originalBody, "UsrE2ESyncOobContainer");
			CallToolResult outOfBandResult = await context.Session.CallToolAsync(
				PageUpdateTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = SavePage,
						["body"] = outOfBandBody,
						["environment-name"] = environmentName,
						["output-directory"] = outOfBandDir
					}
				},
				context.CancellationTokenSource.Token);
			PageUpdateResponse outOfBandResponse = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(outOfBandResult);
			outOfBandResponse.Success.Should().BeTrue(
				because: $"the simulated out-of-band save must succeed to set up the conflict. Error: {outOfBandResponse.Error}");

			// Act 3: sync-pages from the stale session anchor — the page must fail with a conflict.
			CallToolResult conflictResult = await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = environmentName,
						["pages"] = new[] {
							new Dictionary<string, object?> {
								["schema-name"] = SavePage,
								["body"] = originalBody
							}
						},
						["validate"] = true,
						["output-directory"] = sessionDir
					}
				},
				context.CancellationTokenSource.Token);
			PageSyncResponse conflictResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(conflictResult);

			// Assert per-page conflict
			conflictResponse.Success.Should().BeFalse(
				because: "the stale-baseline page must fail the batch");
			conflictResponse.Pages.Should().ContainSingle(
				because: "one page was submitted for sync");
			conflictResponse.Pages[0].Conflict.Should().BeTrue(
				because: "the per-page result must carry the conflict marker through the real MCP transport");
			conflictResponse.Pages[0].ConflictDetails.Should().NotBeNull(
				because: "the per-page conflict must explain itself with structured details");
			conflictResponse.Pages[0].ConflictDetails.Reason.Should().Be("checksum-mismatch",
				because: "the out-of-band SaveSchema bumped SysSchema.Checksum (risk A-01) and the baseline went stale");

			// Act 4: per-page force=true overwrites deliberately, restoring the seed body (cleanup).
			CallToolResult forceResult = await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = environmentName,
						["pages"] = new[] {
							new Dictionary<string, object?> {
								["schema-name"] = SavePage,
								["body"] = originalBody,
								["force"] = true
							}
						},
						["validate"] = true,
						["output-directory"] = sessionDir
					}
				},
				context.CancellationTokenSource.Token);
			PageSyncResponse forceResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(forceResult);

			// Assert force overwrite
			forceResponse.Success.Should().BeTrue(
				because: $"per-page force=true must bypass the conflict check after user confirmation. Per-page error: {forceResponse.Pages.FirstOrDefault()?.Error}");
			forceResponse.Pages[0].Conflict.Should().BeFalse(
				because: "a forced overwrite reports no conflict");
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(outOfBandDir);
		}
	}

	[Test]
	[Description("sync-pages warns per page that external-modification detection did not run when a page has no baseline and no checksum, naming the missing baseline, and gives no such warning for the same page with force: true.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages warns per page that the conflict check did not run when no baseline exists")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave: get-page reads the body into one temp directory, then sync-pages saves that same body back anchored at an empty directory, first unforced and then with force: true. The unforced page must carry the 'External-modification detection did not run' warning naming the missing .clio-pages baseline; the forced page must carry none. Both saves write the unchanged body, so the seed page stays as it was.")]
	public async Task PageSyncTool_Should_Warn_That_Detection_Did_Not_Run_When_No_Baseline_Exists() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages no-baseline warning test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-sync-nobaseline-session-").FullName;
		string emptyAnchorDir = Directory.CreateTempSubdirectory("clio-e2e-sync-nobaseline-empty-").FullName;
		try {
			CallToolResult getResult = await context.Session.CallToolAsync(
				PageGetTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = SavePage,
						["environment-name"] = environmentName,
						["output-directory"] = sessionDir
					}
				},
				context.CancellationTokenSource.Token);
			PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
			getResponse.Success.Should().BeTrue(
				because: $"get-page must succeed for the seeded page '{SavePage}'. Error: {getResponse.Error}");
			string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);

			// Act
			PageSyncResponse uncheckedResponse = await SyncWithoutBaselineAsync(context, environmentName, body, emptyAnchorDir, force: false);
			PageSyncResponse forcedResponse = await SyncWithoutBaselineAsync(context, environmentName, body, emptyAnchorDir, force: true);

			// Assert
			uncheckedResponse.Success.Should().BeTrue(
				because: $"the warning never refuses the save. Per-page error: {uncheckedResponse.Pages.FirstOrDefault()?.Error}");
			(uncheckedResponse.Pages.Single().Validation?.Warnings ?? []).Should().Contain(
				warning => warning.Contains("External-modification detection did not run")
					&& warning.Contains("no .clio-pages baseline"),
				because: "the caller must learn the page was saved unchecked and why");
			forcedResponse.Success.Should().BeTrue(
				because: $"the forced save of the unchanged body must succeed. Per-page error: {forcedResponse.Pages.FirstOrDefault()?.Error}");
			(forcedResponse.Pages.Single().Validation?.Warnings ?? []).Should().NotContain(
				warning => warning.Contains("External-modification detection did not run"),
				because: "force skips the check by request");
		} finally {
			TryDeleteDirectory(sessionDir);
			TryDeleteDirectory(emptyAnchorDir);
		}
	}

	/// <summary>Saves one body to <c>SavePage</c> through sync-pages, anchored at a directory with no baseline.</summary>
	private static async Task<PageSyncResponse> SyncWithoutBaselineAsync(
		ArrangeContext context, string environmentName, string body, string anchorDir, bool force) {
		CallToolResult result = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = SavePage,
							["body"] = body,
							["force"] = force
						}
					},
					["validate"] = true,
					["output-directory"] = anchorDir
				}
			},
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(result);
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

	[Test]
	[Description("Rejects a SCHEMA_CONVERTERS entry whose key is missing the required dot separator before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects converter key without dot during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a page body with a converter key that has no dot, and verifies that client-side validation blocks the save with a structured response naming the key and the VendorPrefix requirement.")]
	public async Task PageSyncTool_Should_Reject_Converter_Key_Without_Dot_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithBadConverter = ValidPageBody.Replace(
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			"/**SCHEMA_CONVERTERS*/{ \"UsrBadConverter\": function(value) { return value; } }/**SCHEMA_CONVERTERS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrConverterKeyValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithBadConverter
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "converter key validation failures should be reported as structured tool results, not protocol errors");
		response.Success.Should().BeFalse(
			because: "a converter key without a dot causes a Creatio runtime error and must be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail client-side converter key validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "converter key format failure is a content-level error");
		response.Pages[0].Error.Should().Contain("UsrBadConverter")
			.And.Contain("VendorPrefix",
				because: "the error must name the offending key and reference the VendorPrefix.Name format requirement");
	}

	[Test]
	[Description("Rejects a SCHEMA_VALIDATORS entry that uses 'validate' alias instead of the canonical 'validator' factory key before any remote save.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects validator with 'validate' key alias during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a page body where SCHEMA_VALIDATORS uses the misleading 'validate' key alias, and verifies that client-side validation blocks the save with a factory-shape error.")]
	public async Task PageSyncTool_Should_Reject_Validator_With_Validate_Key_Alias_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithValidateAlias = ValidPageBody.Replace(
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
			"/**SCHEMA_VALIDATORS*/{ \"usr.PhoneFormatValidator\": { params: [{ \"name\": \"message\" }], async: false, " +
			"validate: function(value, config) { return null; } } }/**SCHEMA_VALIDATORS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrValidatorFactoryShape_{Guid.NewGuid():N}",
							["body"] = bodyWithValidateAlias
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "validator factory-shape failures should be reported as structured tool results, not protocol errors");
		response.Success.Should().BeFalse(
			because: "the runtime ignores any key other than 'validator', so the validator never executes and must be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail client-side validator factory-shape validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "validator factory shape failure is a content-level error");
		response.Pages[0].Error.Should().Contain("usr.PhoneFormatValidator")
			.And.Contain("'validate'")
			.And.Contain("'validator'")
			.And.Contain("page-schema-validators",
				because: "the error must name the offending validator and the wrong key, and direct the agent at the validator guidance");
	}

	[Test]
	[Description("Rejects a SCHEMA_CONVERTERS entry whose value is an object literal instead of a callable function expression before any remote save.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects converter with object literal value during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a page body where a SCHEMA_CONVERTERS entry has an object literal in place of a function value, and verifies that client-side validation blocks the save with a function-shape error.")]
	public async Task PageSyncTool_Should_Reject_Converter_With_Object_Literal_Value_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithObjectConverter = ValidPageBody.Replace(
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			"/**SCHEMA_CONVERTERS*/{ \"usr.WrongShape\": { transform: \"upper\" } }/**SCHEMA_CONVERTERS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrConverterFunctionShape_{Guid.NewGuid():N}",
							["body"] = bodyWithObjectConverter
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "converter function-shape failures should be reported as structured tool results, not protocol errors");
		response.Success.Should().BeFalse(
			because: "an object-literal converter silently fails to apply at the binding site and must be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail client-side converter function-shape validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "converter function shape failure is a content-level error");
		response.Pages[0].Error.Should().Contain("usr.WrongShape")
			.And.Contain("not callable")
			.And.Contain("page-schema-converters",
				because: "the error must name the offending converter and direct the agent at the converter guidance");
	}

	[Test]
	[Description("Rejects a SCHEMA_HANDLERS entry whose request value is missing the required dot separator before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects handler request value without dot during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a page body with a SCHEMA_HANDLERS array entry whose request value has no dot, and verifies that client-side validation blocks the save with a structured response naming the value and the VendorPrefix requirement.")]
	public async Task PageSyncTool_Should_Reject_Handler_Request_Without_Dot_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithBadHandler = ValidPageBody.Replace(
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/",
			"/**SCHEMA_HANDLERS*/[{ request: \"BadHandlerRequest\", " +
			"handler: async (request, next) => { await next?.handle(request); } }]/**SCHEMA_HANDLERS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrHandlerRequestValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithBadHandler
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "handler request validation failures should be reported as structured tool results, not protocol errors");
		response.Success.Should().BeFalse(
			because: "a handler request value without a dot causes a Creatio runtime error and must be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail client-side handler request validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "handler request format failure is a content-level error");
		response.Pages[0].Error.Should().Contain("BadHandlerRequest")
			.And.Contain("VendorPrefix")
			.And.Contain("page-schema-handlers",
				because: "the error must name the offending request value and direct the agent at the handler guidance");
	}

	[Test]
	[Description("Rejects a SCHEMA_VALIDATORS entry whose key is missing the required dot separator before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects validator key without dot during client-side validation")]
	[AllureDescription("Uses any reachable environment, sends a page body with a validator key that has no dot, and verifies that client-side validation blocks the save with a structured response naming the key and the VendorPrefix requirement.")]
	public async Task PageSyncTool_Should_Reject_Validator_Key_Without_Dot_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string environmentName = await ResolveReachableEnvironmentAsync(settings);

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithBadValidator = ValidPageBody.Replace(
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/",
			"/**SCHEMA_VALIDATORS*/{ \"BadValidator\": { params: [] } }/**SCHEMA_VALIDATORS*/");
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrValidatorKeyValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithBadValidator
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "validator key validation failures should be reported as structured tool results, not protocol errors");
		response.Success.Should().BeFalse(
			because: "a validator key without a dot causes a Creatio runtime error and must be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail client-side validator key validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "validator key format failure is a content-level error");
		response.Pages[0].Error.Should().Contain("BadValidator")
			.And.Contain("VendorPrefix")
			.And.Contain("page-schema-validators",
				because: "the error must name the offending key and direct the agent at the validator guidance");
	}

	[Test]
	[Description("Rejects obvious custom max-length validators through the real MCP server before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects obvious custom max-length validators during semantic validation")]
	[AllureDescription("Uses a reachable sandbox environment, sends a page body with a custom usr.NameMaxLength validator, and verifies that semantic validation blocks the save and recommends crt.MaxLength.")]
	public async Task PageSyncTool_Should_Reject_Obvious_Custom_MaxLength_Validators_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName to run sync-pages semantic validation E2E.");
		}
		// The resolver may fall back to another registered stand, so its ANSWER is the environment
		// the test must use. Discarding it and keeping the configured name sent the call to a stand
		// already known to be unreachable, turning a skip into a failure.
		environmentName = await ReachableSandboxEnvironment.ResolveAsync(settings);
		if (environmentName is null) {
			Assert.Ignore($"sync-pages semantic validation E2E requires a reachable sandbox environment. '{settings.Sandbox.EnvironmentName}' was not reachable.");
		}

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithCustomMaxLengthValidator = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrName\",\"values\":{\"type\":\"crt.Input\",\"control\":\"$UsrName\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{\"attributes\":{\"UsrName\":{\"modelConfig\":{\"path\":\"PDS.UsrName\"},\"validators\":{\"NameMaxLength\":{\"type\":\"usr.NameMaxLength\",\"params\":{\"message\":\"#ResourceString(UsrNameMaxLength_Message)#\"}}}}}}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/, " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"/**SCHEMA_VALIDATORS*/{\"usr.NameMaxLength\":{\"validator\":function(config){return function(control){if (control.value && control.value.length >= 5) { return {\"usr.NameMaxLength\": { message: config.message }}; } return null;};},\"params\":[{\"name\":\"message\"}],\"async\":false}}/**SCHEMA_VALIDATORS*/ }; });";
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrCustomMaxLengthValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithCustomMaxLengthValidator
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "semantic validation failures should stay in the structured tool response");
		response.Success.Should().BeFalse(
			because: "obvious custom max-length validators should be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail semantic validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "standard-validator enforcement contributes to the content-ok decision");
		response.Pages[0].Error.Should().Contain("usr.NameMaxLength")
			.And.Contain("crt.MaxLength",
				because: "the failure should identify the rejected custom validator and the built-in replacement");
	}

	[Test]
	[Description("Rejects built-in crt.MaxLength bindings that use max instead of maxLength before any remote save is attempted.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects invalid built-in validator param names during semantic validation")]
	[AllureDescription("Uses a reachable sandbox environment, sends a page body with crt.MaxLength configured through params.max, and verifies that semantic validation blocks the save and requires maxLength.")]
	public async Task PageSyncTool_Should_Reject_BuiltIn_MaxLength_With_Wrong_Param_Name_Before_Save() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName to run sync-pages semantic validation E2E.");
		}
		// The resolver may fall back to another registered stand, so its ANSWER is the environment
		// the test must use. Discarding it and keeping the configured name sent the call to a stand
		// already known to be unreachable, turning a skip into a failure.
		environmentName = await ReachableSandboxEnvironment.ResolveAsync(settings);
		if (environmentName is null) {
			Assert.Ignore($"sync-pages semantic validation E2E requires a reachable sandbox environment. '{settings.Sandbox.EnvironmentName}' was not reachable.");
		}

		await using ArrangeContext context = await ArrangeAsync();
		string bodyWithWrongBuiltInParam = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrName\",\"values\":{\"type\":\"crt.Input\",\"control\":\"$UsrName\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{\"attributes\":{\"UsrName\":{\"modelConfig\":{\"path\":\"PDS.UsrName\"},\"validators\":{\"NameMaxLength\":{\"type\":\"crt.MaxLength\",\"params\":{\"max\":4}}}}}}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/, " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = $"UsrBuiltInMaxLengthValidation_{Guid.NewGuid():N}",
							["body"] = bodyWithWrongBuiltInParam
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		callResult.IsError.Should().NotBeTrue(
			because: "semantic validation failures should stay in the structured tool response");
		response.Success.Should().BeFalse(
			because: "crt.MaxLength with params.max should be rejected before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the page should fail semantic validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "validation details should be returned for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "validator-param contract enforcement contributes to the content-ok decision");
		response.Pages[0].Error.Should().Contain("crt.MaxLength")
			.And.Contain("max")
			.And.Contain("maxLength",
				because: "the failure should identify both the wrong param and the required param name");
	}

	private async Task<ArrangeContext> ArrangeAsync() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string rootDirectory = Path.Combine(Path.GetTempPath(), $"clio-sync-pages-e2e-{Guid.NewGuid():N}");
		Directory.CreateDirectory(rootDirectory);
		string workspaceName = $"workspace-{Guid.NewGuid():N}";
		string workspacePath = Path.Combine(rootDirectory, workspaceName);
		CancellationTokenSource cancellationTokenSource = new(System.TimeSpan.FromMinutes(5));
		// No create-workspace here. Every test in this fixture calls sync-pages with an explicit
		// environment-name and page bodies; none reads WorkspacePath and none pushes or restores a
		// workspace, so the clio CLI round trip that used to build one per test (25 invocations, about
		// 43s of the run) produced a directory nothing then looked at.
		Directory.CreateDirectory(workspacePath);
		McpServerSession session = Session;
		return new ArrangeContext(rootDirectory, workspacePath, session, cancellationTokenSource);
	}

	private static bool TryExtractFailure(CallToolResult callResult, out PageSyncResponse? response) {
		try {
			response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);
			return true;
		}
		catch (InvalidOperationException exception) {
			// The throw is used as a boolean here, so a caller that returns false is a PASSING test.
			// Its dump would otherwise be left in the published TestResults artifact with its path
			// discarded along with the exception, making the one dump from a real failure hard to find.
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			response = null;
			return false;
		}
	}

	[Test]
	[Description("Rejects a mobile JSON body containing a 'converters' section when validate=true is requested.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages rejects mobile body with 'converters' key when validate=true")]
	[AllureDescription("Verifies that sync-pages returns a per-page validation failure for a mobile body containing the 'converters' key when validate mode is enabled.")]
	public async Task PageSyncTool_Should_Reject_Mobile_Body_With_Converters_When_Validate_Is_True() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync();
		string environmentName = TestConfiguration.Load().Sandbox.EnvironmentName ?? "dev";
		string mobileBodyWithConverters = """
			{
			  "viewConfigDiff": [],
			  "converters": {}
			}
			""";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = "UsrMobile_FormPage",
							["body"] = mobileBodyWithConverters
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "sync-pages mobile validation failures should be surfaced as structured tool results");

		TryExtractFailure(callResult, out PageSyncResponse? response).Should().BeTrue(
			because: "a mobile validation rejection must use the structured sync-pages response contract");
		response.Should().NotBeNull(
			because: "the structured sync-pages response must be available for validation assertions");
		response!.Pages.Should().ContainSingle(
			because: "one page was submitted");
		PageSyncPageResult page = response.Pages[0];
		page.Validation.Should().NotBeNull(
			because: $"a validation rejection must include its structured validation details. Error: {page.Error}");
		page.Validation!.ContentOk.Should().BeFalse(
			because: "a mobile body containing 'converters' must fail mobile content validation");
		page.Validation.Errors.Should().Contain(error => error.Contains("converters", StringComparison.Ordinal),
			because: "the rejection must identify the unsupported converters property rather than an unrelated validation failure");
	}

	[Test]
	[Description("Accepts a valid mobile JSON body through sync-pages without AMD marker checks.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages accepts a valid mobile JSON body")]
	[AllureDescription("Verifies that sync-pages does not trigger AMD marker validation for plain-JSON mobile bodies — only mobile-specific validation runs.")]
	public async Task PageSyncTool_Should_Accept_Valid_Mobile_Body_Without_AMD_Marker_Errors() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync();
		string environmentName = TestConfiguration.Load().Sandbox.EnvironmentName ?? "dev";
		string mobileBody = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = "UsrMobile_FormPage",
							["body"] = mobileBody
						}
					},
					["validate"] = true
				}
			},
			context.CancellationTokenSource.Token);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a valid mobile body must not raise a protocol-level error");

		TryExtractFailure(callResult, out PageSyncResponse? response).Should().BeTrue(
			because: "valid mobile validation must use the structured sync-pages response contract");
		response.Should().NotBeNull(
			because: "the structured sync-pages response must be available for validation assertions");
		response!.Pages.Should().ContainSingle(
			because: "one page was submitted");
		PageSyncPageResult page = response.Pages[0];
		page.Validation.Should().NotBeNull(
			because: $"validation details must be returned for the submitted mobile body. Error: {page.Error}");
		page.Validation!.ContentOk.Should().BeTrue(
			because: "the plain mobile JSON object contains no unsupported properties");
		page.Validation.Errors.Should().NotContain(e => e.Contains("SCHEMA_", StringComparison.Ordinal),
			because: "AMD marker errors must not appear when the body is a mobile JSON object");
	}

		[Test]
		[Description("sync-pages pre-resolves the mobile apply-oracle base OFF the per-tenant lock for MULTIPLE mobile pages; when the base cannot be resolved the degraded validation surfaces as a per-page warning — proving PreResolveValidationBases runs end-to-end for a multi-page batch through the real MCP transport.")]
		[AllureTag(ToolName)]
		[AllureName("sync-pages pre-resolves mobile bases off-lock and surfaces degradation for a multi-page batch")]
		[AllureDescription("Uses a reachable environment and submits TWO mobile pages whose viewModelConfigDiff inserts into a template-owned array (so each NEEDS an external base) for non-existent schemas. The off-lock pre-resolution therefore fails for both, and each page's result must carry the degraded-base warning through the real MCP server — confirming PreResolveValidationBases ran for every page and that a degraded validation is not reported as a clean pass.")]
		public async Task PageSyncTool_Should_Surface_Degraded_MobileBase_For_MultiplePages() {
			// Arrange
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			string environmentName = await ResolveReachableEnvironmentAsync(settings);
			// A mobile body (plain JSON) whose viewModelConfigDiff inserts into a template-owned array with no inline
			// base -> MobileDiffApplyValidator.NeedsResolvedBase is true, so sync-pages pre-resolves the base off the
			// lock. The schema does not exist, so the pre-resolution read fails and the page degrades to the seeded base.
			static string MobileBody() =>
				"{ \"viewConfigDiff\": [], " +
				"\"viewModelConfigDiff\": [ { \"operation\": \"insert\", \"path\": [\"attributes\",\"Items\",\"modelConfig\",\"filterAttributes\"], \"values\": { \"name\": \"QuickFilter\" } } ], " +
				"\"modelConfigDiff\": [] }";

			await using ArrangeContext context = await ArrangeAsync();
			CallToolResult callResult = await context.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = environmentName,
						["pages"] = new[] {
							new Dictionary<string, object?> { ["schema-name"] = $"UsrMobileDegradedA_{Guid.NewGuid():N}", ["body"] = MobileBody() },
							new Dictionary<string, object?> { ["schema-name"] = $"UsrMobileDegradedB_{Guid.NewGuid():N}", ["body"] = MobileBody() }
						},
						["validate"] = true
					}
				},
				context.CancellationTokenSource.Token);
			PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

			// Assert
			callResult.IsError.Should().NotBeTrue(
				because: "a degraded base resolution is a structured per-page outcome, not an MCP transport error");
			response.Pages.Should().HaveCount(2,
				because: "both submitted mobile pages must be processed off the lock by PreResolveValidationBases");
			response.Pages.Should().OnlyContain(
				p => p.Validation != null && p.Validation.Warnings != null
					&& p.Validation.Warnings.Any(w => w.Contains("could not be resolved") && w.Contains("seeded base")),
				because: "when the off-lock base pre-resolution fails, each page's result must carry the degraded-validation warning end-to-end through the real MCP server");
		}

	private new sealed record ArrangeContext(
		string RootDirectory,
		string WorkspacePath,
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource) : System.IAsyncDisposable {

		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			if (Directory.Exists(RootDirectory)) {
				Directory.Delete(RootDirectory, recursive: true);
			}
			return ValueTask.CompletedTask;
		}
	}

	[Test]
	[Description("The served sync-pages contract exposes the per-page `checksum` conflict baseline and states that `resources` is additions on top of the keys already persisted on the schema - the two contract changes for issue #1464, asserted over the real MCP surface rather than only in unit reflection. Both landed on update-page in #1356 while sync-pages - the tool update-page's own ToolDeprecation points callers at - kept neither.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages contract exposes the per-page checksum baseline and additive resources")]
	[AllureDescription("Fetches the sync-pages contract via get-tool-contract over the real clio MCP server and asserts the served `pages` description carries the per-page checksum conflict-baseline argument and the additive-resources wording introduced for issue #1464.")]
	public async Task PageSyncTool_Contract_Should_Expose_PerPage_Checksum_And_Additive_Resources() {
		// Arrange
		await using ArrangeContext context = await ArrangeAsync();

		// Act
		CallToolResult contractResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			context.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		ToolContractDefinition contract = contracts.Tools!.Single(definition => definition.Name == ToolName);
		string pagesDescription = contract.InputSchema.Properties
			.Single(field => field.Name == "pages").Description;
		pagesDescription.Should().Contain("checksum",
			because: "without a per-page checksum the caller on the CANONICAL write path had only force:true to get past a baseline that describes a different body (issue #1464)");
		pagesDescription.Should().Contain("get-page",
			because: "the served contract must tell the caller which value to pass as the per-page conflict baseline");
		pagesDescription.Should().Contain("updates supplied en-US values",
			because: "a caller who reads `resources` as a full replacement set re-sends every key on every save, which is the behaviour issue #1320 reports and #1464 closes on sync-pages");
		pagesDescription.Should().Contain("restore-workspace",
			because: "resource changes must be captured before a workspace push can replace them");
	}

	[Test]
	[Description("AC-1 behavioural round trip on the CANONICAL write path (issue #1464): get-page's `editable.checksum` is passed verbatim as a per-page `checksum` and the save proceeds; a stale pin is refused with per-page conflict:true / checksum-mismatch and lands nothing; the same stale pin plus per-page force:true overwrites deliberately. #1356 proved this on update-page only, where PageSyncPageInput had no checksum member at all.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages round-trips get-page's checksum through a per-page pin")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave on a real stand: (1) get-page captures editable.checksum; (2) sync-pages pins that value as the page's `checksum` and must save with conflict:false; (3) re-sending the now-stale pin must fail with per-page conflict:true / checksum-mismatch without landing a save; (4) the stale pin plus force:true must overwrite, restoring the original body (built-in cleanup).")]
	public async Task PageSyncTool_Should_RoundTrip_GetPage_Checksum_Through_A_PerPage_Pin() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages checksum round-trip test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		// A DEDICATED anchor with no .clio-pages baseline in it: the pin must be the only thing arming the
		// check, otherwise an on-disk baseline could carry the assertions and the argument under test would
		// not be exercised at all.
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-sync-checksum-").FullName;
		try {
			PageGetResponse firstGet = await ReadSeededPageAsync(context, environmentName, sessionDir);
			string firstChecksum = firstGet.Editable.Checksum;
			firstChecksum.Should().NotBeNullOrWhiteSpace(
				because: "an empty baseline would make every pinned assertion below vacuous");
			string originalBody = await File.ReadAllTextAsync(firstGet.Files.BodyFile);

			// Act 1: pin the checksum get-page just returned, verbatim.
			PageSyncResponse pinnedSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir,
				BodyWithSyncContainer(originalBody, "UsrE2ESyncPinContainerA"), firstChecksum);

			// Assert 1
			pinnedSave.Pages.Should().ContainSingle().Which.Success.Should().BeTrue(
				because: $"the checksum came straight from get-page, so the pinned save must go through. Error: {pinnedSave.Pages.FirstOrDefault()?.Error}");
			pinnedSave.Pages[0].Conflict.Should().BeFalse(
				because: "a baseline that matches the server state is not a conflict");
			// ENG-103023: each saved page carries a digest, so the save is confirmed without a get-page.
			pinnedSave.Pages[0].Digest.Should().NotBeNull(because: "a saved page returns its digest");
			pinnedSave.Pages[0].Digest.Components.Should().Contain(
				line => line.StartsWith("insert UsrE2ESyncPinContainerA"),
				because: "the digest lists the component the saved body carries");
			pinnedSave.Pages[0].Digest.Checksum.Should().NotBeNullOrWhiteSpace().And.NotBe(firstChecksum,
				because: "the digest's checksum is the post-save one, which the save moved");

			// Act 2: non-vacuity - re-send the now-stale pin.
			PageSyncResponse staleSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir,
				BodyWithSyncContainer(originalBody, "UsrE2ESyncPinContainerB"), firstChecksum);

			// Assert 2: the pin actually bites, so the success above is not "the check never runs".
			staleSave.Pages.Should().ContainSingle().Which.Success.Should().BeFalse(
				because: "a pin naming a superseded checksum must be refused, otherwise the success above proves nothing");
			staleSave.Pages[0].Conflict.Should().BeTrue(
				because: "the refusal must carry the per-page conflict marker through the real MCP transport");
			staleSave.Pages[0].ConflictDetails.Should().NotBeNull(
				because: "the per-page conflict must explain itself with structured details the caller can branch on");
			staleSave.Pages[0].ConflictDetails.Reason.Should().Be("checksum-mismatch",
				because: "the stale pin differs from the server checksum, which is precisely the checksum-mismatch reason");

			// Act 3: force keeps its meaning alongside a pin. The stale pin is deliberately re-sent, so a
			// success here can only come from force.
			PageSyncResponse forcedSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir,
				BodyWithSyncContainer(originalBody, "UsrE2ESyncPinContainerC"), firstChecksum, force: true);

			// Assert 3
			forcedSave.Pages.Should().ContainSingle().Which.Success.Should().BeTrue(
				because: $"per-page force:true must bypass the conflict check after explicit user confirmation. Error: {forcedSave.Pages.FirstOrDefault()?.Error}");
			forcedSave.Pages[0].Conflict.Should().BeFalse(
				because: "a forced overwrite reports no conflict");
		} finally {
			// The probe containers are removed by the fixture's [TearDown], which resets the SHARED seeded
			// page after a failed assertion too and fails the test when that reset is refused.
			TryDeleteDirectory(sessionDir);
		}
	}

	[Test]
	[Description("AC-2 behavioural round trip on the CANONICAL write path (issue #1464): a sync-pages save registers a label resource key, and the NEXT sync-pages save of the same page does NOT repeat that key and must still be accepted. Before this the tool's own pre-execution gate rejected the second save before the command - whose gate #1356 already fixed - was ever resolved.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages accepts a later save whose label key is only persisted on the schema")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave on a real stand: (0) the body - an INSERTED FIELD (crt.Input with a label and a control bound to a differently named declared attribute, the only shape that produces the UnresolvedLabelResource rejection) - is saved with the key registered nowhere and must be REFUSED, which is what makes the rest non-vacuous; (1) the same body is saved with <key> registered through `resources`; (2) the SAME body is saved again with `resources` omitted entirely - the key now exists only in the schema's localizableStrings - and must be accepted. The original body is restored with force:true in cleanup.")]
	public async Task PageSyncTool_Should_Accept_A_Later_Save_Whose_Label_Key_Is_Only_Persisted() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages persisted-resource test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-sync-resources-").FullName;
		try {
			PageGetResponse firstGet = await ReadSeededPageAsync(context, environmentName, sessionDir);
			string originalBody = await File.ReadAllTextAsync(firstGet.Files.BodyFile);
			string resourceKey = "UsrE2ESyncPersistedField_" + Guid.NewGuid().ToString("N");
			string labelledBody = BodyWithLabelledField(originalBody, resourceKey);

			// Act 0: the same body with the key registered NOWHERE. Non-vacuity for the whole test - if the
			// body shape did not actually trip the label-resource validator, every assertion below would
			// pass on the pre-fix build too.
			PageSyncResponse unregisteredSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir, labelledBody, checksum: null);

			// Assert 0
			PageSyncPageResult unregistered = unregisteredSave.Pages.Should().ContainSingle().Subject;
			unregistered.Success.Should().BeFalse(
				because: "the key is neither passed in `resources` nor stored on the schema yet, so the label would render blank");
			(unregistered.Error ?? string.Empty).Should().Contain(
				"is neither auto-provided by a DS-bound attribute nor registered",
				because: "this exact rejection is the one a persisted key must later clear - without it the test measures nothing");

			// Act 1: register the key.
			PageSyncResponse firstSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir, labelledBody, checksum: null,
				resources: "{\"" + resourceKey + "\": \"Persisted label\"}");

			// Assert 1
			firstSave.Pages.Should().ContainSingle().Which.Success.Should().BeTrue(
				because: $"the first save carries the key in `resources`, so it must be accepted on any build. Error: {firstSave.Pages.FirstOrDefault()?.Error}");

			// Act 2: save again WITHOUT re-sending the key.
			PageSyncResponse secondSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir, labelledBody, checksum: null);

			// Assert 2: this is the whole point - on the base build this save is refused.
			secondSave.Pages.Should().ContainSingle().Which.Success.Should().BeTrue(
				because: $"a key stored in the schema's localizableStrings resolves at runtime whether or not this call repeats it, so sync-pages must not demand it again (issue #1464). Error: {secondSave.Pages.FirstOrDefault()?.Error}");
			(secondSave.Pages[0].Error ?? string.Empty).Should().NotContain(
				"is neither auto-provided by a DS-bound attribute nor registered",
				because: "the unresolved-label rejection is exactly the one a persisted key must clear");
		} finally {
			// The labelled field is removed by the fixture's [TearDown]. The restore that used to run here did
			// not check its own result: in TeamCity build 16330482 this test passed and the next tests still
			// read its field from the shared page.
			TryDeleteDirectory(sessionDir);
		}
	}

	[Test]
	[Description("Issue #1740: once a sync-pages save has registered an inserted button's caption key through `resources`, the next sync-pages save of the same body WITHOUT `resources` reports no dangling-binding warning for it, while a key registered nowhere is still reported.")]
	[AllureTag(ToolName)]
	[AllureName("sync-pages does not warn about a caption key already registered on the schema")]
	[AllureDescription("Against the seeded page ClioMcp_BlankPageToSave on a real stand: (1) a save inserts a button whose caption binds a fixed, non-Usr key and registers it via `resources`; (2) the same body is saved again without `resources` and must not warn that the key 'will not be registered' - the false warning of issue #1740; (3) a save binding a key registered nowhere must still name it in a warning or the refusal, so the silence in (2) is not a disabled check. The original body is restored with force:true in cleanup.")]
	public async Task PageSyncTool_Should_Not_Warn_About_A_Caption_Key_Already_Registered_On_The_Schema() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping destructive sync-pages caption-key test.");
		}
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		await using ArrangeContext context = await ArrangeAsync();
		_seededPageLease = await SeededBlankPage.LeaseAsync(context.Session, environmentName);
		string sessionDir = Directory.CreateTempSubdirectory("clio-e2e-sync-caption-key-").FullName;
		// NOT Usr-prefixed: a Usr key is auto-derived and would never warn. The registered key is fixed so
		// repeated runs reuse one stored entry instead of growing the shared seeded page.
		const string registeredKey = PersistedCaptionProbeKey;
		string neverRegisteredKey = $"E2EMissingCaption{Guid.NewGuid().ToString("N")[..8]}_caption";
		try {
			PageGetResponse firstGet = await ReadSeededPageAsync(context, environmentName, sessionDir);
			string originalBody = await File.ReadAllTextAsync(firstGet.Files.BodyFile);
			PageSyncResponse registeringSave = await SyncSeededPageAsync(
				context, environmentName, sessionDir, BodyWithSyncCaptionButton(originalBody, registeredKey),
				checksum: null, force: true, resources: "{\"" + registeredKey + "\": \"E2E caption\"}");
			registeringSave.Pages.Should().ContainSingle().Which.Success.Should().BeTrue(
				because: $"the caption key is supplied in `resources`, so the save must go through. Error: {registeringSave.Pages.FirstOrDefault()?.Error}");

			// Act
			PageSyncResponse layoutOnlySave = await SyncSeededPageAsync(
				context, environmentName, sessionDir, BodyWithSyncCaptionButton(originalBody, registeredKey),
				checksum: null, force: true);
			PageSyncResponse missingKeySave = await SyncSeededPageAsync(
				context, environmentName, sessionDir, BodyWithSyncCaptionButton(originalBody, neverRegisteredKey),
				checksum: null, force: true);

			// Assert
			PageSyncPageResult layoutOnly = layoutOnlySave.Pages.Should().ContainSingle().Subject;
			layoutOnly.Success.Should().BeTrue(
				because: $"a re-save of an already-saved body must succeed. Error: {layoutOnly.Error}");
			(layoutOnly.Validation?.Warnings ?? []).Should().NotContain(
				warning => warning.Contains(registeredKey) && warning.Contains("will not be registered"),
				because: "the key is stored on the schema and renders at runtime, so the warning is the false positive of issue #1740");
			PageSyncPageResult missingKey = missingKeySave.Pages.Should().ContainSingle().Subject;
			IEnumerable<string> missingKeyMessages = (missingKey.Validation?.Warnings ?? [])
				.Append(missingKey.Error ?? string.Empty);
			missingKeyMessages.Should().Contain(
				message => message.Contains(neverRegisteredKey),
				because: "a key registered nowhere still renders raw, so sync-pages must keep reporting it");
		} finally {
			// The probe button is removed by the fixture's [TearDown].
			TryDeleteDirectory(sessionDir);
		}
	}

	/// <summary>
	/// Caption key the issue #1740 probes register on the seeded page. Kept fixed - and equal to the one in
	/// <c>PageUpdateToolE2ETests</c> - so repeated runs reuse one stored entry instead of growing the page.
	/// </summary>
	private const string PersistedCaptionProbeKey = "E2ECaptionProbe_caption";

	/// <summary>
	/// Returns <paramref name="body"/> with one inserted button whose caption binds <paramref name="resourceKey"/>,
	/// the shape the inserted-widget-caption check reports on (mirrors <c>PageUpdateToolE2ETests.BodyWithCaptionButton</c>).
	/// </summary>
	private static string BodyWithSyncCaptionButton(string body, string resourceKey) => ReplaceEmptyMarker(
		body, "SCHEMA_VIEW_CONFIG_DIFF",
		"[{\"operation\":\"insert\",\"name\":\"E2ECaptionKeyButton\"," +
		"\"values\":{\"type\":\"crt.Button\",\"caption\":\"$Resources.Strings." + resourceKey + "\"}," +
		"\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0}]");

	private async Task<PageGetResponse> ReadSeededPageAsync(
		ArrangeContext context, string environmentName, string sessionDir) {
		CallToolResult getResult = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["environment-name"] = environmentName,
					["output-directory"] = sessionDir
				}
			},
			context.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
		getResponse.Success.Should().BeTrue(
			because: $"get-page must load the seeded page '{SavePage}'. Error: {getResponse.Error}");
		getResponse.Editable.Should().NotBeNull(
			because: "the editable state carries the checksum these tests round-trip");
		return getResponse;
	}

	private async Task<PageSyncResponse> SyncSeededPageAsync(
		ArrangeContext context, string environmentName, string sessionDir, string body,
		string checksum, bool? force = null, string resources = null) {
		Dictionary<string, object?> page = new() {
			["schema-name"] = SavePage,
			["body"] = body
		};
		if (checksum is not null) {
			page["checksum"] = checksum;
		}
		if (force is not null) {
			page["force"] = force;
		}
		if (resources is not null) {
			page["resources"] = resources;
		}
		CallToolResult syncResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["pages"] = new[] { page },
					["validate"] = true,
					["skip-sampling"] = true,
					["output-directory"] = sessionDir
				}
			},
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(syncResult);
	}

	// Through ReplaceEmptyMarker, not string.Replace: on a body whose section is not exactly "[]" a plain
	// replace returns the body unchanged, and the caller then asserts against a save that changed nothing.
	private static string BodyWithSyncContainer(string body, string containerName) => ReplaceEmptyMarker(
		body, "SCHEMA_VIEW_CONFIG_DIFF",
		"[{\"operation\":\"insert\",\"name\":\"" + containerName +
		"\",\"values\":{\"type\":\"crt.FlexContainer\",\"direction\":\"row\",\"items\":[]},\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0}]");

	/// <summary>
	/// Returns <paramref name="body"/> with an INSERTED FIELD whose label points at
	/// <paramref name="resourceKey"/> while its control binds to a differently named declared attribute,
	/// so the platform cannot auto-provide the caption.
	/// </summary>
	/// <remarks>
	/// The shape is load-bearing and mirrors <c>PageUpdateToolE2ETests.BodyWithLabelResource</c>. The
	/// <c>UnresolvedLabelResource</c> rejection is produced only by <c>AppendLabelResourceError</c>, which
	/// runs after <c>TryGetInsertedFieldDescriptor</c> — and that requires a STANDARD FIELD component
	/// type, a <c>control</c> binding and a <c>label</c> property. A container with a <c>caption</c> is
	/// checked by the separate inserted-widget-caption rule, which <c>sync-pages</c> reports as a WARNING;
	/// a test written that way passes on the pre-fix build too and proves nothing.
	/// </remarks>
	private static string BodyWithLabelledField(string body, string resourceKey) {
		string withField = ReplaceEmptyMarker(
			body, "SCHEMA_VIEW_CONFIG_DIFF",
			"[{\"operation\":\"insert\",\"name\":\"UsrE2ESyncPersistedField\"," +
			"\"values\":{\"type\":\"crt.Input\",\"label\":\"$Resources.Strings." + resourceKey +
			"\",\"control\":\"$UsrE2ESyncPersistedAttribute\"}," +
			"\"parentName\":\"MainContainer\",\"propertyName\":\"items\",\"index\":0}]");
		return ReplaceEmptyMarker(
			withField, "SCHEMA_VIEW_MODEL_CONFIG_DIFF",
			"[{\"operation\":\"merge\",\"path\":[\"attributes\"]," +
			"\"values\":{\"UsrE2ESyncPersistedAttribute\":{\"value\":\"\"}}}]");
	}

	/// <summary>
	/// Substitutes <paramref name="content"/> between the named marker pair, accepting only an EMPTY
	/// current content so the helper never discards authoring the seeded page already carries. Throws
	/// instead of returning the body unchanged: a silent no-op would make every assertion below run
	/// against a body that does not carry the shape under test.
	/// </summary>
	private static string ReplaceEmptyMarker(string body, string markerName, string content) {
		string marker = $"/**{markerName}*/";
		Match match = Regex.Match(
			body,
			$@"{Regex.Escape(marker)}\s*(\[\s*\]|\{{\s*\}})?\s*{Regex.Escape(marker)}",
			RegexOptions.CultureInvariant);
		if (!match.Success) {
			throw new InvalidOperationException(
				$"The seeded page's {marker} section is missing or not empty, so the probe body cannot be built "
				+ "without discarding existing authoring.");
		}
		return body.Remove(match.Index, match.Length).Insert(match.Index, marker + content + marker);
	}
}
