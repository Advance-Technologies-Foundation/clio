using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using Clio.Command;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public class PageToolsTests
{

	[Test]
	[Description("Verifies that PageListTool has the correct MCP tool name")]
	public void PageListTool_HasCorrectName() {
		PageListTool.ToolName.Should().Be("list-pages", "because the MCP tool name must match the protocol contract");
	}

	[Test]
	[Description("Verifies that PageGetTool has the correct MCP tool name")]
	public void PageGetTool_HasCorrectName() {
		PageGetTool.ToolName.Should().Be("get-page", "because the MCP tool name must match the protocol contract");
	}

	[Test]
	[Description("Verifies that PageUpdateTool has the correct MCP tool name")]
	public void PageUpdateTool_HasCorrectName() {
		PageUpdateTool.ToolName.Should().Be("update-page", "because the MCP tool name must match the protocol contract");
	}

	[Test]
	[Description("The update-page MCP contract documents validate=false as a guarded escape hatch while retaining the syntax and AST loadability floor.")]
	public void PageUpdateTool_Description_Should_Document_ValidationEscapeHatch() {
		// Arrange
		var method = typeof(PageUpdateTool).GetMethod(nameof(PageUpdateTool.UpdatePage))!;
		string description = method.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;

		// Act
		bool mentionsEscapeHatch = description.Contains("validate=false", StringComparison.Ordinal);

		// Assert
		mentionsEscapeHatch.Should().BeTrue(
			because: "callers need to know that validation can be bypassed only explicitly for pre-existing defects");
		description.Should().Contain("JavaScript syntax",
			because: "the contract must make clear that validate=false does not bypass the mandatory syntax floor");
	}

	[Test]
	[Description("Serializes the update-page validation escape hatch using the kebab-case MCP argument name.")]
	public void PageUpdateArgs_ShouldSerializeValidateUsingKebabCase() {
		// Arrange
		PageUpdateArgs args = new("UsrValidationEscape_FormPage", "define(...)", Validate: false);

		// Act
		string json = System.Text.Json.JsonSerializer.Serialize(args);

		// Assert
		json.Should().Contain("\"validate\":false",
			because: "the MCP contract must expose the explicit validation escape hatch");
		json.Should().NotContain("\"validation\":",
			because: "the argument is named validate in the MCP contract");
	}

	[Test]
	[Description("update-page validate=false bypasses pre-existing content and run-process validation while still allowing the command save path to run.")]
	public async System.Threading.Tasks.Task PageUpdateTool_Should_BypassContentValidation_WhenValidateIsFalse() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")), Arg.Any<string>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = CreatePageBody(),
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")), Arg.Any<string>())
			.Returns(new JObject { ["success"] = true }.ToString());
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		string body = CreatePageBody(
			viewConfigDiff: """[{"operation":"insert","name":"Playbook_g0bz14m","values":{"type":"crt.Playbook","_designOptions":{"templateValuesMapping":{"caption":"Playbook_KnowledgeBaseDS_Name"}}}},{"operation":"insert","name":"RunBpButton","values":{"type":"crt.Button","clicked":{"request":"crt.RunBusinessProcessRequest","params":{"processRunType":"RegardlessOfThePage"}}}}]""");
		PageUpdateArgs args = new("UsrValidationEscape_FormPage", body, null, false, TargetSchemaUId: "validation-schema-uid", Validate: false);

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		(response.Error ?? string.Empty).Should().NotContain("processName",
			because: "validate=false must bypass the pre-existing run-process structural false positive");
		(response.Error ?? string.Empty).Should().NotContain("user-visible text",
			because: "validate=false must bypass the pre-existing designer metadata false positive");
		response.Success.Should().BeTrue(
			because: "validation disabled must allow the syntactically valid replacement to be persisted");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")), Arg.Any<string>());
	}

	[Test]
	[Description("The MCP adapter words the escape-hatch hint for a command-layer content failure, so discoverability survives moving the hint off the CLI-reachable command.")]
	public async System.Threading.Tasks.Task PageUpdateTool_Should_NameTheEscapeHatch_WhenCommandContentValidationFails() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")), Arg.Any<string>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = CreatePageBody(),
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		// A mobile body carrying an AMD-only 'handlers' section - a CONTENT rule, the half validate=false skips.
		PageUpdateArgs args = new("UsrMobile_FormPage", """
			{
			  "viewConfigDiff": [],
			  "handlers": []
			}
			""", null, true, TargetSchemaUId: "validation-schema-uid");

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "the content rule applies with validation on");
		response.Error.Should().Contain("validate=false",
			because: "discoverability was the original complaint - an MCP caller must learn about the flag at "
				+ "the point of failure, even though the command layer no longer words the hint itself");
	}

	[Test]
	[Description("update-page allows validate=false together with force=true - the flags are orthogonal - but warns that both guards are down, instead of dead-ending a caller who must overwrite an external change on a page carrying a pre-existing defect.")]
	public async System.Threading.Tasks.Task PageUpdateTool_Should_WarnRatherThanReject_WhenValidationBypassMeetsForce() {
		// Arrange
		PageUpdateTool tool = BuildAppendGuardTool();
		PageUpdateArgs args = new("UsrValidationEscape_FormPage", CreatePageBody(), null, true, Force: true, Validate: false);

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		(response.Error ?? string.Empty).Should().NotContain("cannot be combined",
			because: "sync-pages already supports this pair through its per-page force flag, so update-page must not "
				+ "refuse it and leave the caller with no way through");
		response.Warnings.Should().Contain(warning => warning.Contains("baseline/conflict guard"),
			because: "relaxing both guards at once must be visible in the response rather than silent");
	}

	[Test]
	[Description("update-page validate=false does not bypass the mandatory JavaScript syntax gate.")]
	public async System.Threading.Tasks.Task PageUpdateTool_Should_RetainSyntaxGate_WhenValidateIsFalse() {
		// Arrange
		PageUpdateTool tool = BuildSyntaxFailureTool(out IApplicationClient applicationClient);
		PageUpdateArgs args = new("UsrValidationEscapeSyntax_FormPage", SyntaxBrokenMarkerBody, null, true, Validate: false);

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(
			because: "validation=false must not permit a JavaScript body that cannot load");
		response.Error.Should().Contain("JavaScript syntax error",
			because: "the mandatory syntax gate must remain the reported failure when content validation is disabled");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "a syntax-invalid body must never reach the remote save path");
	}

	[Test]
	[Description("Verifies that PageCreateTool has the correct MCP tool name")]
	public void PageCreateTool_HasCorrectName() {
		PageCreateTool.ToolName.Should().Be("create-page", "because the MCP tool name must match the protocol contract");
	}

	[Test]
	[Description("Verifies that PageTemplatesListTool has the correct MCP tool name")]
	public void PageTemplatesListTool_HasCorrectName() {
		PageTemplatesListTool.ToolName.Should().Be("list-page-templates", "because the MCP tool name must match the protocol contract");
	}

	[Test]
	[Description("Serializes create-page MCP request arguments using kebab-case field names")]
	public void PageCreateToolArgs_Should_Serialize_Using_Kebab_Case_Field_Names() {
		PageCreateArgs args = new("UsrDemo_BlankPage", "BlankPageTemplate", "Custom", "Demo page", "Demo description", "UsrDemoEntity", OptionalProperties: """[{"key":"DashboardsEntitySchemaName","value":"Contact"}]""") { EnvironmentName = "sandbox" };

		string json = System.Text.Json.JsonSerializer.Serialize(args);

		json.Should().Contain("\"schema-name\":\"UsrDemo_BlankPage\"");
		json.Should().Contain("\"template\":\"BlankPageTemplate\"");
		json.Should().Contain("\"package-name\":\"Custom\"");
		json.Should().Contain("\"entity-schema-name\":\"UsrDemoEntity\"");
		json.Should().Contain("\"environment-name\":\"sandbox\"");
		json.Should().Contain("\"optional-properties\"");
		json.Should().NotContain("\"schemaName\"");
		json.Should().NotContain("\"packageName\"");
		json.Should().NotContain("\"optionalProperties\":");
		json.Should().NotContain("\"dry-run\"");
		json.Should().NotContain("\"dryRun\"");
	}

	[Test]
	[Description("Serializes list-page-templates MCP request arguments using kebab-case field names")]
	public void PageTemplatesListArgs_Should_Serialize_Using_Kebab_Case_Field_Names() {
		PageTemplatesListArgs args = new("web", "sandbox", null, null, null);

		string json = System.Text.Json.JsonSerializer.Serialize(args);

		json.Should().Contain("\"schema-type\":\"web\"");
		json.Should().Contain("\"environment-name\":\"sandbox\"");
		json.Should().NotContain("\"schemaType\"");
	}

	[Test]
	[Description("list-page-templates rejects an invalid schema-type BEFORE resolving the environment (ENG-91825 validation-ordering invariant), so a bad schema-type is reported as a schema-type error instead of being masked by an environment-resolution failure")]
	public void ListPageTemplates_ShouldRejectInvalidSchemaTypeBeforeResolvingEnvironment_WhenSchemaTypeIsUnknown() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageTemplatesListCommand command = new(Substitute.For<ISchemaTemplateCatalog>(), ConsoleLogger.Instance);
		PageTemplatesListTool tool = new(command, ConsoleLogger.Instance, commandResolver);

		// Act — invalid schema-type paired with an environment that would also fail to resolve.
		PageTemplateListResponse response = tool.ListPageTemplates(
			new PageTemplatesListArgs("not-a-schema-type", "does-not-exist", null, null, null));

		// Assert
		response.Success.Should().BeFalse(because: "an unknown schema-type is a pure-input failure");
		response.Error.Should().Contain("Unknown schema-type",
			because: "the schema-type error must surface instead of an environment-resolution error");
		commandResolver.DidNotReceive().Resolve<PageTemplatesListCommand>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("list-page-templates resolves the environment for a valid schema-type, proving the schema-type gate blocks only invalid input and does not short-circuit the normal resolution path")]
	public void ListPageTemplates_ShouldResolveEnvironment_WhenSchemaTypeIsValid() {
		// Arrange
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageTemplatesListCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new EnvironmentResolutionException("environment 'does-not-exist' is not registered"));
		PageTemplatesListCommand command = new(Substitute.For<ISchemaTemplateCatalog>(), ConsoleLogger.Instance);
		PageTemplatesListTool tool = new(command, ConsoleLogger.Instance, commandResolver);

		// Act — valid schema-type, so the tool proceeds past the gate into environment resolution.
		PageTemplateListResponse response = tool.ListPageTemplates(
			new PageTemplatesListArgs("web", "does-not-exist", null, null, null));

		// Assert
		response.Success.Should().BeFalse(because: "the environment cannot be resolved");
		commandResolver.Received(1).Resolve<PageTemplatesListCommand>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("TryParseSchemaType maps every recognized web/mobile alias to its schema type, case- and whitespace-insensitively, so the MCP tool and the command accept the same documented filter values.")]
	[TestCase("web", PageSchemaType.Web)]
	[TestCase("freedomuipage", PageSchemaType.Web)]
	[TestCase("page", PageSchemaType.Web)]
	[TestCase("9", PageSchemaType.Web)]
	[TestCase("  WEB  ", PageSchemaType.Web)]
	[TestCase("mobile", PageSchemaType.Mobile)]
	[TestCase("mobilepage", PageSchemaType.Mobile)]
	[TestCase("10", PageSchemaType.Mobile)]
	[TestCase("MoBiLe", PageSchemaType.Mobile)]
	public void TryParseSchemaType_ShouldParseRecognizedAlias_WhenValueIsKnown(string value, PageSchemaType expected) {
		// Act
		bool parsed = PageTemplatesListCommand.TryParseSchemaType(value, out PageSchemaType schemaType, out string error);

		// Assert
		parsed.Should().BeTrue(because: "every documented schema-type alias must resolve to a schema type");
		schemaType.Should().Be(expected, because: "the alias must map to its canonical schema type regardless of case or surrounding whitespace");
		error.Should().BeNull(because: "a recognized alias produces no parse error");
	}

	[Test]
	[Description("TryParseSchemaType is total over its input: null, blank, or unknown values return a clean false with an actionable message instead of throwing, because the method is public and may be called without the IsNullOrWhiteSpace pre-guard.")]
	[TestCase(null)]
	[TestCase("")]
	[TestCase("   ")]
	[TestCase("desktop")]
	public void TryParseSchemaType_ShouldReturnFalseWithMessage_WhenValueIsNullBlankOrUnknown(string value) {
		// Act
		bool parsed = PageTemplatesListCommand.TryParseSchemaType(value, out PageSchemaType schemaType, out string error);

		// Assert
		parsed.Should().BeFalse(because: "null, blank, or unrecognized input is not a valid schema-type");
		schemaType.Should().Be(default(PageSchemaType), because: "an unparsed value must leave the out parameter at its default instead of a partial result");
		error.Should().Contain("Unknown schema-type", because: "the caller needs an actionable message naming the accepted values");
	}

	[Test]
	[Description("Serializes page MCP request arguments using kebab-case field names")]
	public void PageToolArgs_Should_Serialize_Using_Kebab_Case_Field_Names() {
		// Arrange
		PageGetArgs getArgs = new("UsrTodo_FormPage") { EnvironmentName = "sandbox", Uri = "https://sandbox", Login = "Supervisor", Password = "Supervisor" };
		PageListArgs listArgs = new("UsrTodo", null, "FormPage", 25) { EnvironmentName = "sandbox", Uri = "https://sandbox", Login = "Supervisor", Password = "Supervisor" };
		PageListArgs listArgsByApp = new(null, "UsrTodo", "FormPage", 25) { EnvironmentName = "sandbox", Uri = "https://sandbox", Login = "Supervisor", Password = "Supervisor" };
		PageUpdateArgs updateArgs = new("UsrTodo_FormPage", "define(...)", "{\"UsrTitle\":\"Title\"}", true) { EnvironmentName = "sandbox", Uri = "https://sandbox", Login = "Supervisor", Password = "Supervisor" };

		// Act
		string getJson = System.Text.Json.JsonSerializer.Serialize(getArgs);
		string listJson = System.Text.Json.JsonSerializer.Serialize(listArgs);
		string listByAppJson = System.Text.Json.JsonSerializer.Serialize(listArgsByApp);
		string updateJson = System.Text.Json.JsonSerializer.Serialize(updateArgs);

		// Assert
		getJson.Should().Contain("\"schema-name\":\"UsrTodo_FormPage\"",
			because: "get-page should expose the normalized schema-name request field");
		getJson.Should().Contain("\"environment-name\":\"sandbox\"",
			because: "get-page should expose the normalized environment-name request field");
		getJson.Should().NotContain("\"schemaName\"",
			because: "get-page should no longer serialize the removed camelCase request field");
		getJson.Should().NotContain("\"environmentName\"",
			because: "get-page should no longer serialize the removed camelCase request field");
		listJson.Should().Contain("\"package-name\":\"UsrTodo\"",
			because: "list-pages should expose the normalized package-name request field");
		listJson.Should().Contain("\"search-pattern\":\"FormPage\"",
			because: "list-pages should expose the normalized search-pattern request field");
		listJson.Should().Contain("\"environment-name\":\"sandbox\"",
			because: "list-pages should expose the normalized environment-name request field");
		listJson.Should().NotContain("\"packageName\"",
			because: "list-pages should no longer serialize the removed camelCase request field");
		listJson.Should().NotContain("\"searchPattern\"",
			because: "list-pages should no longer serialize the removed camelCase request field");
		listByAppJson.Should().Contain("\"code\":\"UsrTodo\"",
			because: "list-pages should expose the normalized code request field when app discovery is used");
		updateJson.Should().Contain("\"schema-name\":\"UsrTodo_FormPage\"",
			because: "update-page should expose the normalized schema-name request field");
		updateJson.Should().Contain("\"dry-run\":true",
			because: "update-page should expose the normalized dry-run request field");
		updateJson.Should().Contain("\"resources\":\"{\\u0022UsrTitle\\u0022:\\u0022Title\\u0022}\"",
			because: "update-page should include the optional resources payload when it is provided");
		updateJson.Should().Contain("\"environment-name\":\"sandbox\"",
			because: "update-page should expose the normalized environment-name request field");
		updateJson.Should().NotContain("\"schemaName\"",
			because: "update-page should no longer serialize the removed camelCase request field");
		updateJson.Should().NotContain("\"dryRun\"",
			because: "update-page should no longer serialize the removed camelCase request field");
		updateJson.Should().NotContain("\"environmentName\"",
			because: "update-page should no longer serialize the removed camelCase request field");
	}

	[Test]
	[Description("Rejects legacy list-pages aliases so callers do not silently fall back to an unscoped query.")]
	public void PageListTool_Should_Reject_Legacy_AppCode_Alias() {
		PageListCommand command = Substitute.For<PageListCommand>(
			Substitute.For<IApplicationClient>(),
			Substitute.For<IServiceUrlBuilder>(),
			Substitute.For<ILogger>());
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		PageListTool tool = new(command, logger, resolver);
		PageListArgs args = System.Text.Json.JsonSerializer.Deserialize<PageListArgs>("{\"app-code\":\"UsrTodoApp\"}")!;

		PageListResponse response = tool.ListPages(args);

		response.Success.Should().BeFalse(
			because: "legacy aliases should be rejected before list-pages runs an unscoped discovery query");
		response.Error.Should().Contain("'app-code' -> 'code'",
			because: "the MCP tool should direct callers to the canonical selector field");
	}

	[Test]
	[Description("Prompt guidance for page MCP tools references kebab-case request arguments and the optional resources payload.")]
	public void PagePrompt_Should_Mention_Kebab_Case_Arguments_And_Resources() {
		// Arrange

		// Act
		string prompt = PagePrompt.GetPage("UsrTodo_FormPage", "sandbox");

		// Assert
		prompt.Should().Contain("`schema-name`",
			because: "get-page prompt guidance should match the current MCP argument contract");
		prompt.Should().Contain("`code`",
			because: "page guidance should mention code as a valid discovery selector for list-pages");
		prompt.Should().Contain("`environment-name`",
			because: "get-page prompt guidance should match the current MCP argument contract");
		prompt.Should().Contain("call `reg-web-app` first",
			because: "page guidance should prefer registering the environment instead of normalizing direct URL credentials into the workflow");
		prompt.Should().Contain("emergency recovery flow",
			because: "page guidance should keep direct connection args in a fallback-only role");
		prompt.Should().Contain($"`{ComponentInfoTool.ToolName}`",
			because: "get-page prompt guidance should direct callers to get-component-info for unfamiliar Freedom UI types");
		prompt.Should().Contain("Before inserting ANY new component",
			because: "get-page prompt guidance must require verifying a component type exists before inserting it, so the agent does not author an invented crt.* type that saves successfully but renders broken");
		prompt.Should().Contain("ask the user whether to use one of the existing components or build a custom one",
			because: "get-page prompt guidance must instruct the agent to ask the user when no existing component matches, instead of fabricating a type (ENG-90939)");
		prompt.Should().Contain("files.bodyFile",
			because: "the prompt must route the agent to the file get-page materializes, which is the only place the editable body exists (issue #1185)");
		prompt.Should().NotContain("raw.body",
			because: "the MCP get-page envelope has no raw property, so a prompt naming raw.body sends the agent after a value that never arrives (issue #1185)");
		prompt.Should().Contain("REPLACES",
			because: "the prompt routes edits to files.bodyFile, so it must also say that the next get-page of that schema deletes and rewrites the directory holding it (PR #1351 review)");
		prompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "get-page prompt guidance should route guide lookups through the dedicated guidance tool");
		prompt.Should().Contain("`existing-app-maintenance`",
			because: "get-page prompt guidance should point callers to the MCP-owned existing-app maintenance guide name");
		prompt.Should().Contain("`page-modification`",
			because: "get-page prompt guidance should route page-body edits through the general page modification guide first");
		prompt.Should().Contain("pre-edit checklist",
			because: "get-page prompt guidance should use page-modification as the router for specialized page-authoring guides");
		prompt.Should().Contain("`page-schema-handlers`",
			because: "get-page prompt guidance should point handler edits to the dedicated clio-owned handler guide name");
		prompt.Should().Contain($"you must call `{GuidanceGetTool.ToolName}` with `name` set to `page-schema-handlers` before proposing or applying changes",
			because: "handler guidance should be mandatory before authorship so callers use the canonical handler contract");
		prompt.Should().Contain("must not author handler changes until that guidance has been read",
			because: "handler guidance should be framed as a hard workflow prerequisite rather than an optional recommendation");
		prompt.Should().Contain("`page-schema-validators`",
			because: "get-page prompt guidance should point validator edits to the dedicated clio-owned validator guide name");
		prompt.Should().Contain($"you must call `{GuidanceGetTool.ToolName}` with `name` set to `page-schema-validators` before proposing or applying changes",
			because: "validator guidance should be mandatory before authorship so callers do not drift into handler syntax");
		prompt.Should().Contain("must not author validator changes until that guidance has been read",
			because: "validator guidance should be framed as a hard workflow prerequisite rather than an optional recommendation");
		prompt.Should().Contain("never use handler signatures like `handler(request, next)`",
			because: "validator guidance should explicitly block handler contract leakage into SCHEMA_VALIDATORS");
		prompt.Should().Contain("If the requirement is field-value validation such as max/min/length/range/regex, including when the threshold comes from a system setting or other async SDK read, treat it as `validators` work and read `page-schema-validators`, not `page-schema-handlers`.",
			because: "page guidance should stop callers from choosing handlers for syssetting-backed length validation rules");
		prompt.Should().Contain($"`{ToolContractGetTool.ToolName}`",
			because: "get-page prompt guidance should bootstrap page workflows from the authoritative MCP contract before the first page tool call");
		prompt.Should().Contain($"`{PageSyncTool.ToolName}`",
			because: "page guidance should advertise sync-pages as the canonical page write path");
		prompt.Should().Contain("`validate`",
			because: "page guidance should surface the canonical validation semantics for sync-pages");
		prompt.Should().Contain("`verify`",
			because: "page guidance should surface the optional read-back semantics for sync-pages");
		prompt.Should().Contain("`resources`",
			because: "page guidance should surface the resources parameter so callers know it exists before authoring localizable strings");
		prompt.Should().Contain($"you must call `{GuidanceGetTool.ToolName}` with `name` set to `page-schema-resources`",
			because: "resources guidance should be mandatory before authorship so callers cannot register DS-bound caption keys that the platform already auto-provides");
		prompt.Should().Contain("NOT sufficient justification",
			because: "page guidance should block the common shortcut of passing resources just because the body contains a localizable-string reference");
		prompt.Should().Contain("declared view-model attribute from `viewModelConfig` / `viewModelConfigDiff`",
			because: "page guidance should steer standard fields toward declared view-model attributes instead of naming conventions");
		prompt.Should().Contain("If validator or handler logic moves to a different declared attribute for the same field, rebind the control to that same attribute.",
			because: "page guidance should call out the rebind rule that keeps control, validators, and handlers on the same attribute");
		prompt.Should().Contain("If the control is inherited from a parent schema and there is no local",
			because: "page guidance should explain that inherited controls need a local merge when rebinding is required");
		prompt.Should().Contain("Usr*_label",
			because: "page guidance should reserve custom Usr label resources for standalone UI only");
		prompt.Should().Contain("`list-pages -> get-page -> sync-pages -> get-page`",
			because: "page guidance should describe the canonical maintenance sequence for page edits");
		prompt.Should().Contain("single-page dry-run or legacy save workflows",
			because: "page guidance should keep update-page in a fallback-only role");
		prompt.Should().Contain("body.js",
			because: "page guidance should explicitly call out body.js as the editable JavaScript source");
		prompt.Should().Contain("Do not send bundle data back to page tools",
			because: "page guidance should explicitly reject submitting bundle content to write tools");
		prompt.Should().NotContain("Use `sync-pages` only when you need to save multiple pages in one workflow.",
			because: "sync-pages should no longer be presented as a multi-page-only path");
		prompt.Should().NotContain("`schemaName`",
			because: "get-page prompt guidance should no longer advertise removed camelCase request fields");
		prompt.Should().NotContain("`environmentName`",
			because: "get-page prompt guidance should no longer advertise removed camelCase request fields");
	}

	[Test]
	[Description("get-page tool description routes callers to the page-modification guide (whose pre-edit checklist owns the specialized handler/validator/lookup-routing rules) before they edit the body.")]
	public void PageGetTool_Description_Should_Contain_Validator_Binding_Location_Guidance() {
		// Arrange
		var method = typeof(PageGetTool).GetMethod(nameof(PageGetTool.GetPage))!;
		var descAttr = method.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single();

		// Act
		string description = descAttr.Description;

		// Assert
		description.Should().Contain("get-guidance `page-modification`",
			because: "get-page description should route callers to the general page modification guide before body edits (the detailed handler/validator/lookup routing now lives in that guide's pre-edit checklist, not inline)");
		description.Should().Contain("pre-edit checklist",
			because: "get-page description should defer specialized guide selection to the page-modification pre-edit checklist instead of duplicating it inline");
		description.Should().Contain("mobile-page-modification",
			because: "get-page description must still route mobile pages to the mobile-specific guide");
		description.Should().NotContain("page-schema-resources",
			because: "get-page should point at the general page-modification router instead of a localizable-string leaf guide");
		description.Should().NotContain("crt.InitRequest",
			because: "the verbose lookup-vs-handler routing prose is moved into the page-modification guide GATE table — it must not be re-inlined on get-page");
	}

	[Test]
	[Description("sync-pages tool description routes callers to the canonical validator guide so they read it before authoring validators.")]
	public void PageSyncTool_Description_Should_Contain_Validator_Section_Authoring_Rules() {
		// Arrange
		var method = typeof(PageSyncTool).GetMethod(nameof(PageSyncTool.SyncPages))!;
		var descAttr = method.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single();

		// Act
		string description = descAttr.Description;

		// Assert
		description.Should().Contain("SCHEMA_HANDLERS",
			because: "sync-pages description should surface the handler section name as part of body authoring rules");
		description.Should().Contain("call get-guidance with name `page-schema-handlers`",
			because: "sync-pages description should route callers to the dedicated handler guide through get-guidance");
		description.Should().Contain("SCHEMA_VALIDATORS",
			because: "sync-pages description should surface the validator section name as part of body authoring rules");
		description.Should().Contain("call get-guidance with name `page-schema-validators`",
			because: "sync-pages description should route callers to the dedicated validator guide through get-guidance");
		description.Should().Contain("call get-guidance with name `page-modification`",
			because: "sync-pages description should route broad page edits through the general page modification guide");
		description.Should().NotContain("page-schema-resources",
			because: "sync-pages should avoid surfacing localizable-string leaf guidance directly in the broad tool description");
	}

	[Test]
	[Description("update-page tool description routes page-body authoring to the page-modification guide instead of duplicating section rules inline, while keeping its load-bearing conflict-detection and Designer Presence behaviour.")]
	public void PageUpdateTool_Description_Should_Contain_Validator_Section_Authoring_Rules() {
		// Arrange
		var method = typeof(PageUpdateTool).GetMethod(nameof(PageUpdateTool.UpdatePage))!;
		var descAttr = method.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.Single();

		// Act
		string description = descAttr.Description;

		// Assert
		description.Should().Contain("get-guidance `page-modification`",
			because: "update-page description should route page-body edits through the general page modification guide (the per-section handler/validator/converter routing now lives in that guide's pre-edit checklist, not inline)");
		description.Should().Contain("pre-edit checklist",
			because: "update-page description should defer specialized guide selection to the page-modification pre-edit checklist instead of duplicating it inline");
		description.Should().Contain("Designer Presence",
			because: "update-page should disclose the best-effort live designer notification behaviour in its MCP description");
		description.Should().Contain("CONFLICT DETECTION",
			because: "update-page must keep the checksum-baseline conflict-detection contract in its description \u2014 it is behaviour, not duplicated guidance");
		description.Should().Contain("force=true",
			because: "update-page must keep the explicit conflict-override instruction so a model does not blindly retry the same body");
		description.Should().Contain("INSERTED-FIELD CONTRACT",
			because: "update-page must keep the inserted-field contract summary, which is the authoritative write-time contract reused across tools");
		description.Should().Contain("get-process-signature",
			because: "update-page should route run-process button parameter-code resolution through the get-process-signature probe");
	}

	[Test]
	[Description("get-page, sync-pages, and update-page tool descriptions all link to the validator guide so validator-specific rules live in one canonical location.")]
	public void PageTools_Descriptions_Should_Forbid_PDS_Control_Binding_For_Validators() {
		// Arrange
		var getDesc = typeof(PageGetTool).GetMethod(nameof(PageGetTool.GetPage))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;
		var syncDesc = typeof(PageSyncTool).GetMethod(nameof(PageSyncTool.SyncPages))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;
		var updateDesc = typeof(PageUpdateTool).GetMethod(nameof(PageUpdateTool.UpdatePage))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;

		// Act & Assert
		getDesc.Should().Contain("get-guidance",
			because: "get-page description must route callers to the handler and validator guides through get-guidance");
		syncDesc.Should().Contain("get-guidance",
			because: "sync-pages description must route callers to the handler and validator guides through get-guidance");
		updateDesc.Should().Contain("get-guidance",
			because: "update-page description must route callers to the handler and validator guides instead of duplicating page-body rules inline");
	}

	[Test]
	[Description("get-page, sync-pages, and update-page tool descriptions enforce #ResourceString(KeyName)# for validator message params and forbid $Resources.Strings.KeyName.")]
	public void PageTools_Descriptions_Should_Enforce_ResourceString_Format_For_Validator_Messages() {
		// Arrange
		var getDesc = typeof(PageGetTool).GetMethod(nameof(PageGetTool.GetPage))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;
		var syncDesc = typeof(PageSyncTool).GetMethod(nameof(PageSyncTool.SyncPages))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;
		var updateDesc = typeof(PageUpdateTool).GetMethod(nameof(PageUpdateTool.UpdatePage))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;

		// Act & Assert
		// all tools route callers to the guide which contains the ResourceString rules
		getDesc.Should().Contain("get-guidance",
			because: "get-page description must route callers to the validator guide which documents the #ResourceString(KeyName)# requirement");
		syncDesc.Should().Contain("get-guidance",
			because: "sync-pages description must route callers to the validator guide which documents the #ResourceString(KeyName)# requirement");
		updateDesc.Should().Contain("get-guidance",
			because: "update-page description must route callers to the validator guide which documents the #ResourceString(KeyName)# requirement");
	}

	[Test]
	[Description("Serializes update-page resource registration metadata in the command response.")]
	public void PageUpdateResponse_Should_Serialize_Resource_Registration_Metadata() {
		// Arrange
		PageUpdateResponse response = new() {
			Success = true,
			SchemaName = "UsrTodo_FormPage",
			BodyLength = 123,
			DryRun = false,
			ResourcesRegistered = 2,
			RegisteredResourceKeys = ["UsrTitle", "UsrDetails"],
			ResourcesUpdated = 1,
			UpdatedResourceKeys = ["UsrCaption"]
		};

		// Act
		string serializedResponse = System.Text.Json.JsonSerializer.Serialize(response);

		// Assert
		serializedResponse.Should().Contain("\"resourcesRegistered\":2",
			because: "update-page should surface the number of registered child-schema resources");
		serializedResponse.Should().Contain("\"registeredResourceKeys\":[\"UsrTitle\",\"UsrDetails\"]",
			because: "update-page should surface the concrete resource keys that were registered");
		serializedResponse.Should().Contain("\"resourcesUpdated\":1",
			because: "update-page should surface the number of existing resources whose value changed (GitHub #1850)");
		serializedResponse.Should().Contain("\"updatedResourceKeys\":[\"UsrCaption\"]",
			because: "update-page should surface the existing resource keys whose value changed");
	}

	[Test]
	[Description("GitHub #1150: appendProjection reaches the wire on BOTH serializers with camelCase names, and SupersededDropWarnings is excluded from both - it is copied into the top-level warnings, so serializing it here too would report one loss twice.")]
	public void PageUpdateResponse_Should_Serialize_AppendProjection_Without_SupersededDropWarnings() {
		// Arrange
		PageUpdateResponse response = new() {
			Success = true,
			SchemaName = "UsrTodo_FormPage",
			DryRun = true,
			AppendProjection = new PageAppendProjection {
				CurrentOperationCount = 3,
				IncomingOperationCount = 1,
				ProjectedOperationCount = 3,
				AddedOperationCount = 0,
				ReplacedOperations = ["merge UsrPanel"],
				ReplacedOperationCount = 1,
				DroppedOperations = ["merge UsrPanel"],
				DroppedOperationCount = 1,
				CollapsedIncomingOperations = ["set(properties) UsrPanel"],
				CollapsedIncomingOperationCount = 1,
				ViewConfigDiffApplied = true,
				SupersededDropWarnings = ["Component 'UsrPanel' carried more than one 'merge' operation"]
			}
		};

		// Act
		string systemTextJson = System.Text.Json.JsonSerializer.Serialize(response);
		string newtonsoftJson = Newtonsoft.Json.JsonConvert.SerializeObject(response);

		// Assert
		foreach ((string payload, string serializer) in new[] {
			(systemTextJson, "System.Text.Json (the MCP path)"),
			(newtonsoftJson, "Newtonsoft (the CLI output path)")
		}) {
			payload.Should().Contain("\"appendProjection\":{",
				because: $"the projection is the whole point of the dry run and must reach the caller through {serializer}");
			payload.Should().Contain("\"projectedOperationCount\":3",
				because: $"the count a caller compares against their expectation must survive {serializer}");
			payload.Should().Contain("\"droppedOperations\":[\"merge UsrPanel\"]",
				because: $"the loss labels are the machine-readable half of the report and must survive {serializer}");
			payload.Should().Contain("\"viewConfigDiffApplied\":true",
				because: $"the flag saying whether the counts describe a body the write keeps must survive {serializer}");
			payload.ToLowerInvariant().Should().NotContain("supersededdropwarnings",
				because: $"those sentences are copied into the top-level warnings, so emitting them inside appendProjection through {serializer} would report one loss twice");
		}
	}

	[Test]
	[Description("GitHub #1150: appendProjection is omitted entirely when no merge ran, so its absence is an unambiguous signal rather than a zeroed projection that reads as coverage.")]
	public void PageUpdateResponse_Should_Omit_AppendProjection_When_No_Merge_Ran() {
		// Arrange
		PageUpdateResponse response = new() {
			Success = true,
			SchemaName = "UsrTodo_FormPage",
			DryRun = true
		};

		// Act
		string systemTextJson = System.Text.Json.JsonSerializer.Serialize(response);
		string newtonsoftJson = Newtonsoft.Json.JsonConvert.SerializeObject(response);

		// Assert
		systemTextJson.Should().NotContain("appendProjection",
			because: "a replace-mode or empty-body call has no merge to project, and a zeroed projection would read as coverage of one that never happened");
		newtonsoftJson.Should().NotContain("appendProjection",
			because: "the CLI output path must agree with the MCP path about what absence means");
	}

	[Test]
	[Description("PageGetTool returns the nested MCP response contract with page, bundle, raw, and packageUId")]
	public void PageGetTool_WhenCalled_ReturnsNestedResponseContract() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrMcp_FormPage",
				"tool-page-uid",
				"tool-package-uid",
				"UsrMcp",
				"BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("tool-page-uid").Returns("tool-package-uid");
		hierarchyClient.GetParentSchemas("tool-page-uid", "tool-package-uid")
			.Returns([
				new PageDesignerHierarchySchema {
					UId = "tool-page-uid",
					Name = "UsrMcp_FormPage",
					PackageUId = "tool-package-uid",
					PackageName = "UsrMcp",
					SchemaVersion = 1,
					Body = CreatePageBody("""
						[
						  {
						    operation: 'insert',
						    name: 'MainContainer',
						    values: {
						      type: 'crt.FlexContainer'
						    }
						  }
						]
						""")
				}
			]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>())
			.Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		// Assert
		response.Success.Should().BeTrue(
			because: "the MCP tool should surface the successful get-page command result");
		response.Page.PackageUId.Should().Be("tool-package-uid",
			because: "the nested page metadata should include packageUId for MCP callers");
		response.Bundle.Should().BeNull(
			because: "bundle should be omitted from the response when files are written to disk");
		response.Raw.Should().BeNull(
			because: "raw should be omitted from the response when files are written to disk");
		response.Files.Should().NotBeNull(
			because: "the MCP tool should return file paths when output is written to disk");
		string serializedResponse = System.Text.Json.JsonSerializer.Serialize(response);
		JObject serializedObject = JObject.Parse(serializedResponse);
		serializedResponse.Should().Contain("\"page\"",
			because: "the serialized MCP response should include the page block");
		serializedResponse.Should().NotContain("\"bundle\"",
			because: "the serialized MCP response should omit bundle when files are written");
		serializedResponse.Should().NotContain("\"raw\"",
			because: "the serialized MCP response should omit raw when files are written");
		serializedResponse.Should().Contain("\"files\"",
			because: "the serialized MCP response should include file paths");
		serializedObject["schemaName"].Should().BeNull(
			because: "the old flat response contract should no longer emit schemaName at the root");
	}

	[Test]
	[Description("TryListPages returns success with pages when DataService returns valid rows")]
	public void TryListPages_WhenDataServiceReturnsRows_ReturnsSuccessWithPages() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/DataService/json/SyncReply/SelectQuery");
		var dataServiceResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "TestPage1", ["UId"] = "uid-1", ["PackageName"] = "TestPkg", ["ParentSchemaName"] = "PageWithTabsFreedomTemplate" },
				new JObject { ["Name"] = "TestPage2", ["UId"] = "uid-2", ["PackageName"] = "TestPkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataServiceResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };
		bool result = command.TryListPages(options, out PageListResponse response);
		result.Should().BeTrue("because the DataService returned a successful response");
		response.Success.Should().BeTrue("because the query succeeded");
		response.Count.Should().Be(2, "because two rows were returned from the DataService");
		response.Pages.Should().HaveCount(2, "because each row maps to a page item");
		response.Pages[0].SchemaName.Should().Be("TestPage1", "because the first row has Name=TestPage1");
		response.Pages[0].ParentSchemaName.Should().Be("PageWithTabsFreedomTemplate",
			"because list-pages should now preserve direct parent schema context for target selection");
	}

	[Test]
	[Description("TryListPages projects the direct parent schema name into the select query and response payload")]
	public void TryListPages_Should_Project_Parent_Schema_Context() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataServiceResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "TestPage1", ["UId"] = "uid-1", ["PackageName"] = "TestPkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataServiceResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };

		bool result = command.TryListPages(options, out PageListResponse response);

		result.Should().BeTrue("because the DataService returned a successful response");
		response.Pages[0].ParentSchemaName.Should().Be("BasePage",
			"because the response payload should keep the parent schema context returned by the query");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("[SysSchema:Id:Parent].Name") && body.Contains("ParentSchemaName")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryListPages returns failure when DataService returns unsuccessful response")]
	public void TryListPages_WhenDataServiceFails_ReturnsFailure() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataServiceResponse = new JObject { ["success"] = false };
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataServiceResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };
		bool result = command.TryListPages(options, out PageListResponse response);
		result.Should().BeFalse("because the DataService returned success=false");
		response.Success.Should().BeFalse("because the query failed");
		response.Error.Should().Be("Query failed", "because a non-success DataService response maps to this error");
	}

	[Test]
	[Description("TryListPages filters by package name when PackageName is provided")]
	public void TryListPages_WhenPackageNameProvided_IncludesPackageFilter() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataServiceResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "MyPage", ["UId"] = "page-uid", ["PackageName"] = "MyPackage" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataServiceResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { PackageName = "MyPackage", Limit = 50 };
		command.TryListPages(options, out PageListResponse response);
		// The data query returns one row (count 1 < limit 50), so the page is provably complete and
		// the supplementary count round-trip is skipped — only the single data query carries the filter.
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("SysPackage.Name") && body.Contains("MyPackage")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryListPages cross-checks an empty package filter with a broader query and filters package names case-insensitively")]
	public void TryListPages_ShouldCrossCheckBroaderQuery_WhenPackageFilterReturnsEmpty() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var filteredResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray()
		};
		var broaderResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "labReservation_FormPage", ["UId"] = "page-1", ["PackageName"] = "labFORENOM" },
				new JObject { ["Name"] = "Other_FormPage", ["UId"] = "page-2", ["PackageName"] = "OtherPackage" }
			}
		};
		List<string> requests = [];
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Do<string>(body => requests.Add(body)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(filteredResponse.ToString(), broaderResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { PackageName = "labforenom", Limit = 50 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue(
			because: "the broader cross-check returned a page from the requested package");
		response.Pages.Should().ContainSingle(
			page => page.SchemaName == "labReservation_FormPage",
			because: "package-name comparison should be ordinal-ignore-case and exclude other packages");
		response.Total.Should().Be(1,
			because: "the fallback total should count all locally matched package rows");
		response.Truncated.Should().BeFalse(
			because: "one matching page fits within the requested limit");
		requests.Should().HaveCount(2,
			because: "the broader query should run only after the filtered query returns no rows");
		JObject.Parse(requests[0])["filters"]!["items"]!["PackageName"].Should().NotBeNull(
			because: "the fast path should retain the server-side package filter");
		JObject.Parse(requests[1])["filters"]!["items"]!["PackageName"].Should().BeNull(
			because: "the fallback must remove the unreliable package filter before filtering locally");
	}

	[TestCase("{\"success\":false}")]
	[TestCase("not-json")]
	[TestCase("{\"success\":true}")]
	[Description("TryListPages refuses to confirm an empty package when its broader verification response is unsuccessful or malformed")]
	public void TryListPages_ShouldFail_WhenBroaderVerificationCannotBeRead(string fallbackResponse) {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		string filteredResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray()
		}.ToString();
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(filteredResponse, fallbackResponse);
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { PackageName = "labFORENOM", Limit = 50 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeFalse(
			because: "absence cannot be confirmed when the broader verification response is unusable");
		response.Success.Should().BeFalse(
			because: "the response must not encode an unverified empty package as success");
		response.Error.Should().Be(
			"The package-filtered query returned no rows, and the broader verification query failed.",
			because: "the caller needs an actionable but non-sensitive verification failure");
	}

	[Test]
	[Description("TryListPages redacts fallback transport failures by returning a stable verification error")]
	public void TryListPages_ShouldReturnStableError_WhenBroaderVerificationThrows() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		string filteredResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray()
		}.ToString();
		int requestCount = 0;
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => ++requestCount == 1
				? filteredResponse
				: throw new System.Net.WebException("https://user:secret@example.test?token=sensitive"));
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { PackageName = "labFORENOM", Limit = 50 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeFalse(
			because: "a fallback transport exception prevents absence from being verified");
		response.Error.Should().Be(
			"The package-filtered query returned no rows, and the broader verification query failed.",
			because: "connection details from the transport exception must not cross the command or MCP boundary");
		response.Error.Should().NotContain("secret",
			because: "credential material must not be exposed in the structured error");
	}

	[Test]
	[Description("TryListPages resolves the primary package from app-code before querying pages")]
	public void TryListPages_WhenAppCodeProvided_ResolvesPrimaryPackage_And_ReturnsPages() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetApplicationPackages).Returns("http://test/packages");
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				new JObject {
					["success"] = true,
					["rows"] = new JArray {
						new JObject { ["Id"] = "app-uid" }
					}
				}.ToString(),
				new JObject {
					["success"] = true,
					["packages"] = new JArray {
						new JObject {
							["name"] = "UsrTodo",
							["isApplicationPrimaryPackage"] = true
						}
					}
				}.ToString(),
				new JObject {
					["success"] = true,
					["rows"] = new JArray {
						new JObject { ["Name"] = "UsrTodo_FormPage", ["UId"] = "page-uid", ["PackageName"] = "UsrTodo", ["ParentSchemaName"] = "BasePage" }
					}
				}.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { AppCode = "UsrTodoApp", Limit = 50 };

		bool result = command.TryListPages(options, out PageListResponse response);

		result.Should().BeTrue("because the app-code selector should resolve the primary package and then list its pages");
		response.Success.Should().BeTrue("because the page query succeeded after package resolution");
		response.Pages.Should().ContainSingle("because one page row was returned");
		response.Pages[0].SchemaName.Should().Be("UsrTodo_FormPage");
		// app lookup + GetApplicationPackages + the single page data query = 3 calls. The page returns
		// one row (1 < limit 50), so it is provably complete and the supplementary count query is skipped.
		applicationClient.Received(3).ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("SysPackage.Name") && body.Contains("UsrTodo")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryListPages rejects the invalid selector combination of package-name and app-code")]
	public void TryListPages_WhenPackageNameAndAppCodeProvided_ReturnsFailure() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { PackageName = "UsrTodo", AppCode = "UsrTodoApp", Limit = 50 };

		bool result = command.TryListPages(options, out PageListResponse response);

		result.Should().BeFalse("because list-pages should reject ambiguous selectors");
		response.Success.Should().BeFalse("because the invalid selector combination should not execute");
		response.Error.Should().Contain("either package-name or app-code",
			because: "the failure should explain the mutually exclusive selector rule");
		applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("TryListPages returns empty list when DataService returns no rows")]
	public void TryListPages_WhenNoRows_ReturnsEmptyList() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataServiceResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray()
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataServiceResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };
		bool result = command.TryListPages(options, out PageListResponse response);
		result.Should().BeTrue("because the query itself succeeded even with zero results");
		response.Success.Should().BeTrue("because empty result set is still a successful query");
		response.Count.Should().Be(0, "because no rows were returned");
		response.Pages.Should().BeEmpty("because there are no pages to list");
	}

	[Test]
	[Description("TryListPages catches exceptions and returns error response")]
	public void TryListPages_WhenExceptionThrown_ReturnsErrorResponse() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(x => throw new System.Exception("Connection refused"));
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };
		bool result = command.TryListPages(options, out PageListResponse response);
		result.Should().BeFalse("because an exception occurred during execution");
		response.Success.Should().BeFalse("because the operation failed with an exception");
		response.Error.Should().Be("Connection refused", "because the exception message should be propagated");
	}

	[Test]
	[Description("TryListPages reports total and truncated=true when the full match count exceeds the returned page")]
	public void TryListPages_WhenMoreMatchesThanLimit_ReportsTotalAndTruncated() {
		// Arrange — the data query returns a capped page; the follow-up count query reports the full total
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" },
				new JObject { ["Name"] = "Page2", ["UId"] = "uid-2", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		var countResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["RecordCount"] = 3232 } }
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString(), countResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 2 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because the listing query itself succeeded");
		response.Count.Should().Be(2, "because the capped page returned two rows");
		response.Total.Should().Be(3232, "because the count query reports the full number of matching pages");
		response.Truncated.Should().BeTrue(
			"because total exceeds count, so a caller must be able to detect the result is incomplete");
	}

	[Test]
	[Description("TryListPages reports truncated=false when the full match count equals the returned count")]
	public void TryListPages_WhenAllMatchesReturned_ReportsNotTruncated() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		var countResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["RecordCount"] = 1 } }
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString(), countResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because the listing query succeeded");
		response.Count.Should().Be(1, "because a single page matched");
		response.Total.Should().Be(1, "because the count query confirms only one page matches");
		response.Truncated.Should().BeFalse(
			"because total equals count, so the result is complete");
	}

	[Test]
	[Description("TryListPages issues the supplementary count query and reports truncated=true only when the page is capped (count == effectiveLimit) and the count succeeds")]
	public void TryListPages_WhenPageIsCappedAndCountSucceeds_ReportsTotalAndTruncated() {
		// Arrange — Limit equals the row count, so the page is provably capped and the count query runs
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" },
				new JObject { ["Name"] = "Page2", ["UId"] = "uid-2", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		var countResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["RecordCount"] = 42 } }
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString(), countResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 2 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because the capped listing query itself succeeded");
		response.Total.Should().Be(42, "because the count query reports the full number of matching pages");
		response.Truncated.Should().BeTrue(
			"because the page was capped and the count proves more pages match than were returned");
		applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryListPages skips the supplementary count round-trip when the page is provably complete (count < effectiveLimit) and reports truncated=false")]
	public void TryListPages_WhenPageIsNotCapped_SkipsCountQueryAndReportsNotTruncated() {
		// Arrange — only one row returned for a limit of 50, so the result is provably complete
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because the listing query succeeded");
		response.Total.Should().Be(1, "because a short page is complete, so total equals the returned count");
		response.Truncated.Should().BeFalse("because a page shorter than the limit cannot be truncated");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryListPages reports truncated=true when the page is capped but the supplementary count query returns success:false, because completeness is unprovable on a capped page")]
	public void TryListPages_WhenPageIsCappedAndCountReturnsUnsuccessful_ReportsTruncated() {
		// Arrange — capped page, count query responds success:false
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		var countResponse = new JObject { ["success"] = false };
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString(), countResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 1 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because the data query succeeded even though the count query failed");
		response.Total.Should().Be(1, "because a failed count falls back to the returned count");
		response.Truncated.Should().BeTrue(
			"because a capped page whose count cannot be confirmed must be reported as possibly incomplete");
	}

	[Test]
	[Description("TryListPages reports truncated=true when the page is capped but the supplementary count query returns malformed JSON, because completeness is unprovable on a capped page")]
	public void TryListPages_WhenPageIsCappedAndCountReturnsMalformedJson_ReportsTruncated() {
		// Arrange — capped page, count query responds with unparseable JSON (JsonException branch)
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString(), "{ this is not valid json ");
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 1 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because the malformed count body must never fail the whole listing");
		response.Total.Should().Be(1, "because an unparseable count falls back to the returned count");
		response.Truncated.Should().BeTrue(
			"because a capped page whose count could not be parsed must be reported as possibly incomplete");
	}

	[Test]
	[Description("TryListPages rejects a negative limit instead of disabling the cap and returning every page")]
	public void TryListPages_WhenLimitNegative_ReturnsFailureWithoutQuerying() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = -5 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeFalse("because a negative limit is invalid and must not run an unbounded query");
		response.Success.Should().BeFalse("because the negative limit is rejected before any request");
		response.Error.Should().Contain("limit must be zero or greater",
			because: "the failure should explain why the negative limit was rejected");
		applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("TryListPages treats limit=0 as 'use the default' and sends the default rowCount to the server")]
	public void TryListPages_WhenLimitZero_UsesDefaultRowCount() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject { ["success"] = true, ["rows"] = new JArray() };
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 0 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because limit=0 is a valid request that falls back to the default cap");
		response.Success.Should().BeTrue("because the default-capped query succeeded");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rowCount\":50")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryListPages honors a small valid limit and sends it as the server rowCount")]
	public void TryListPages_WhenSmallValidLimit_SendsThatRowCount() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg", ["ParentSchemaName"] = "BasePage" }
			}
		};
		var countResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["RecordCount"] = 1 } }
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataResponse.ToString(), countResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 5 };

		// Act
		bool result = command.TryListPages(options, out PageListResponse response);

		// Assert
		result.Should().BeTrue("because a small valid limit is honored");
		response.Count.Should().Be(1, "because one row was returned");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rowCount\":5")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Execute delegates to TryListPages and logs result")]
	public void Execute_WhenSuccessful_ReturnsZeroAndLogsResponse() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var dataServiceResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["Name"] = "Page1", ["UId"] = "uid-1", ["PackageName"] = "Pkg1" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(dataServiceResponse.ToString());
		var command = new PageListCommand(applicationClient, serviceUrlBuilder, logger);
		var options = new PageListOptions { Limit = 50 };
		int exitCode = command.Execute(options);
		exitCode.Should().Be(0, "because TryListPages succeeded");
		logger.Received(1).WriteInfo(Arg.Is<string>(s => s.Contains("Page1")));
	}

	[Test]
	[Description("On .NET Framework, TryGetPage posts the hierarchy read to the GetParentSchemas designer URL the real ServiceUrlBuilder builds from KnownRoute, with exactly one 0/ prefix.")]
	public void TryGetPage_UsesGetParentSchemasDesignerEndpoint() {
		// Arrange — a real ServiceUrlBuilder in .NET Framework mode, so the 0/ prefix rule is exercised.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = new ServiceUrlBuilder(new EnvironmentSettings {
			Uri = "http://test",
			IsNetCore = false
		});
		ILogger logger = Substitute.For<ILogger>();
		JObject metadataResponse = CreateMetadataResponse(
			"TestPage_FormPage",
			"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
			"pkg-uid",
			"TestPkg",
			"PageWithTabsFreedomTemplate");
		JObject hierarchyResponse = CreateHierarchyResponse(
			new JObject {
				["uId"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
				["name"] = "TestPage_FormPage",
				["package"] = new JObject {
					["uId"] = "pkg-uid",
					["name"] = "TestPkg"
				},
				["schemaVersion"] = 1,
				["body"] = CreatePageBody("""
					[
					  {
					    operation: 'insert',
					    name: 'NameField',
					    parentName: 'MainContainer',
					    propertyName: 'items',
					    values: {
					      type: 'crt.Input'
					    }
					  }
					]
					""")
			},
			new JObject {
				["uId"] = "base-uid",
				["name"] = "PageWithTabsFreedomTemplate",
				["package"] = new JObject {
					["uId"] = "base-pkg-uid",
					["name"] = "CrtBase"
				},
				["schemaVersion"] = 1,
				["body"] = CreatePageBody("""
					[
					  {
					    operation: 'insert',
					    name: 'MainContainer',
					    values: {
					      type: 'crt.FlexContainer',
					      items: []
					    }
					  }
					]
					""")
			});
		List<string> postedUrls = [];
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(ci => {
				string url = ci.ArgAt<string>(0);
				postedUrls.Add(url);
				return url.EndsWith("/GetParentSchemas", StringComparison.Ordinal)
					? hierarchyResponse.ToString()
					: metadataResponse.ToString();
			});
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger);
		PageGetOptions options = new() { SchemaName = "TestPage_FormPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeTrue(
			because: "the metadata query and hierarchy read both succeeded");
		response.Success.Should().BeTrue(
			because: "the page read should return a success envelope");
		response.Bundle.Name.Should().Be("TestPage_FormPage",
			because: "the designer hierarchy should be interpreted in current-page-first order");
		postedUrls.Should().ContainSingle(
			url => url == "http://test/0/ServiceModel/ClientUnitSchemaDesignerService.svc/GetParentSchemas",
			because: "the hierarchy read must post to the GetParentSchemas designer route with a single 0/ prefix on .NET Framework");
		postedUrls.Should().NotContain(url => url.Contains("/0/0/"),
			because: "the framework prefix must be applied exactly once");
	}

	[Test]
	[Description("TryGetPage returns the new nested bundle envelope when a page is found")]
	public void TryGetPage_WhenSchemaExists_ReturnsBundleEnvelope() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => $"http://test{callInfo.Arg<string>()}");
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		JObject metadataResponse = CreateMetadataResponse(
			"UsrApp_FormPage",
			"11111111-2222-3333-4444-555555555555",
			"99999999-2222-3333-4444-555555555555",
			"UsrApp",
			"PageWithTabsFreedomTemplate");
		string parentBody = CreatePageBody("""
			[
			  {
			    operation: 'insert',
			    name: 'MainContainer',
			    values: {
			      type: 'crt.FlexContainer',
			      items: []
			    }
			  }
			]
			""",
			viewModelConfig: """
			{
			  values: {
			    ParentValue: {
			      _id: 'ParentValue',
			      type: 'crt.StringAttribute'
			    }
			  }
			}
			""",
			modelConfig: """
			{
			  dataSources: {
			    BaseDS: {
			      type: 'crt.EntityDataSource'
			    }
			  }
			}
			""");
		string expectedBody = CreatePageBody("""
			[
			  {
			    operation: 'insert',
			    name: 'NameField',
			    parentName: 'MainContainer',
			    propertyName: 'items',
			    values: {
			      type: 'crt.Input'
			    }
			  }
			]
			""",
			viewModelConfigDiff: """
			[
			  {
			    operation: 'insert',
			    path: ['values'],
			    propertyName: 'ChildValue',
			    values: {
			      _id: 'ChildValue',
			      type: 'crt.StringAttribute'
			    }
			  }
			]
			""",
			handlers: "[{ request: 'crt.HandleViewModelInitRequest' }]");
		JObject hierarchyResponse = CreateHierarchyResponse(
			new JObject {
				["uId"] = "11111111-2222-3333-4444-555555555555",
				["name"] = "UsrApp_FormPage",
				["package"] = new JObject {
					["uId"] = "99999999-2222-3333-4444-555555555555",
					["name"] = "UsrApp"
				},
				["schemaVersion"] = 1,
				["body"] = expectedBody,
				["localizableStrings"] = new JArray {
					new JObject {
						["name"] = "Title",
						["values"] = new JArray {
							new JObject {
								["cultureName"] = "en-US",
								["value"] = "Child title"
							}
						}
					}
				},
				["parameters"] = new JArray {
					new JObject {
						["uId"] = "param-child-uid",
						["name"] = "AccountId",
						["caption"] = new JObject {
							["en-US"] = "Account"
						},
						["type"] = 11,
						["required"] = false,
						["parentSchemaUId"] = "11111111-2222-3333-4444-555555555555",
						["lookup"] = "account-schema-uid",
						["schema"] = "Account"
					}
				},
				["optionalProperties"] = new JArray {
					new JObject {
						["key"] = "layout",
						["value"] = "child"
					}
				}
			},
			new JObject {
				["uId"] = "base-page-uid",
				["name"] = "PageWithTabsFreedomTemplate",
				["package"] = new JObject {
					["uId"] = "base-package-uid",
					["name"] = "CrtBase"
				},
				["schemaVersion"] = 1,
				["body"] = parentBody,
				["localizableStrings"] = new JArray {
					new JObject {
						["name"] = "Title",
						["values"] = new JArray {
							new JObject {
								["cultureName"] = "en-US",
								["value"] = "Base title"
							}
						}
					}
				},
				["parameters"] = new JArray {
					new JObject {
						["uId"] = "param-base-uid",
						["name"] = "ParentId",
						["caption"] = new JObject {
							["en-US"] = "Parent"
						},
						["type"] = 10,
						["required"] = true,
						["parentSchemaUId"] = "base-page-uid",
						["lookup"] = "contact-schema-uid",
						["schema"] = "Contact"
					}
				},
				["optionalProperties"] = new JArray {
					new JObject {
						["key"] = "layout",
						["value"] = "base"
					}
				}
			});
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(_ => ++callIndex == 1 ? metadataResponse.ToString() : hierarchyResponse.ToString());
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger);
		PageGetOptions options = new() { SchemaName = "UsrApp_FormPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeTrue(
			because: "the page metadata, hierarchy, and body parsing all succeeded");
		response.Success.Should().BeTrue(
			because: "the returned envelope should indicate success");
		response.Page.SchemaName.Should().Be("UsrApp_FormPage",
			because: "the nested page metadata should include the schema name");
		response.Page.SchemaUId.Should().Be("11111111-2222-3333-4444-555555555555",
			because: "the nested page metadata should include the schema identifier");
		response.Page.PackageName.Should().Be("UsrApp",
			because: "the page metadata should include the owning package name");
		response.Page.PackageUId.Should().Be("99999999-2222-3333-4444-555555555555",
			because: "the page metadata should include the owning package identifier");
		response.Page.ParentSchemaName.Should().Be("PageWithTabsFreedomTemplate",
			because: "the page metadata should preserve the direct parent schema name");
		response.Bundle.Name.Should().Be("UsrApp_FormPage",
			because: "the bundle should be keyed to the current schema");
		response.Bundle.ViewConfig.Should().HaveCount(1,
			because: "the child view config should be merged into the inherited container hierarchy");
		response.Bundle.ViewConfig[0]!["items"]!.AsArray().Should().ContainSingle(
			because: "the inherited container should receive the inserted child component");
		response.Bundle.ViewModelConfig["values"]!["ParentValue"]!.Should().NotBeNull(
			because: "the bundle should preserve inherited view-model config entries");
		response.Bundle.ViewModelConfig["values"]!["ChildValue"]!["_id"]!.ToString().Should().Be("ChildValue",
			because: "the child diff should be applied to the view-model config");
		response.Bundle.ModelConfig["dataSources"]!["BaseDS"]!.Should().NotBeNull(
			because: "the bundle should preserve merged model config");
		response.Bundle.Resources.Strings["Title"]!["en-US"]!.ToString().Should().Be("Child title",
			because: "child resource values should override parent values for the same key and culture");
		response.Bundle.Parameters.Should().ContainSingle(parameter => parameter.Name == "AccountId" && parameter.IsOwnParameter,
			because: "own parameters should be marked on the merged bundle output");
		JToken? mergedOptionalProperty = response.Bundle.OptionalProperties
			.Select(node => node is null ? null : JToken.Parse(node.ToJsonString()))
			.SingleOrDefault(token => token?["key"]?.ToString() == "layout");
		mergedOptionalProperty.Should().NotBeNull(
			because: "the merged bundle should keep the overridden optional property");
		mergedOptionalProperty!["value"]!.ToString().Should().Be("child",
			because: "child optional properties should override duplicated parent keys");
		response.Bundle.Handlers.Should().Be("[{ request: 'crt.HandleViewModelInitRequest' }]",
			because: "non-JSON sections should come from the current schema part");
		response.Raw.Body.Should().Be(expectedBody,
			because: "raw.body should keep the current schema body for update-page round-trips");
		string serializedResponse = System.Text.Json.JsonSerializer.Serialize(response);
		serializedResponse.Should().Contain("\"page\"",
			because: "the MCP-facing response should serialize the nested page block");
		serializedResponse.Should().Contain("\"bundle\"",
			because: "the MCP-facing response should serialize the nested bundle block");
		serializedResponse.Should().Contain("\"raw\"",
			because: "the MCP-facing response should serialize the raw payload block");
		serializedResponse.Should().Contain("\"packageUId\":\"99999999-2222-3333-4444-555555555555\"",
			because: "the MCP-facing response should keep the package identifier stable");
	}

	[Test]
	[Description("TryGetPage surfaces a named, actionable success:false failure (not a raw applier error) when the strict client-faithful applier rejects the merged inherited chain.")]
	public void TryGetPage_WhenStrictApplierRejectsChain_ReturnsActionableFailure() {
		// Arrange - the current page contributes a view-config op the platform itself rejects (parentName == name
		// is a cyclic dependency), so the strict applier throws while resolving the merged bundle.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => $"http://test{callInfo.Arg<string>()}");
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		JObject metadataResponse = CreateMetadataResponse(
			"UsrBad_FormPage",
			"bad-schema-uid",
			"bad-package-uid",
			"UsrBad",
			"PageWithTabsFreedomTemplate");
		JObject hierarchyResponse = CreateHierarchyResponse(
			new JObject {
				["uId"] = "bad-schema-uid",
				["name"] = "UsrBad_FormPage",
				["package"] = new JObject { ["uId"] = "bad-package-uid", ["name"] = "UsrBad" },
				["schemaVersion"] = 1,
				["body"] = CreatePageBody("""
					[
					  {
					    operation: 'insert',
					    name: 'Loop',
					    parentName: 'Loop',
					    values: { type: 'crt.Input' }
					  }
					]
					""")
			},
			new JObject {
				["uId"] = "base-uid",
				["name"] = "PageWithTabsFreedomTemplate",
				["package"] = new JObject { ["uId"] = "base-pkg-uid", ["name"] = "CrtBase" },
				["schemaVersion"] = 1,
				["body"] = CreatePageBody("""
					[
					  {
					    operation: 'insert',
					    name: 'MainContainer',
					    values: { type: 'crt.FlexContainer', items: [] }
					  }
					]
					""")
			});
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => ++callIndex == 1 ? metadataResponse.ToString() : hierarchyResponse.ToString());
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger);
		PageGetOptions options = new() { SchemaName = "UsrBad_FormPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeFalse(
			because: "a schema chain the platform would reject must not resolve to a silent wrong bundle");
		response.Success.Should().BeFalse(
			because: "the strict-applier rejection should be reported as an explicit failure envelope");
		response.Error.Should().Contain("Failed to resolve page bundle for 'UsrBad_FormPage'",
			because: "the failure should name the page instead of surfacing a bare applier error");
		response.Error.Should().Contain("the platform itself would reject",
			because: "the message should explain the chain is rejected by the same engine the platform uses");
		response.Error.Should().Contain("Cyclic dependency",
			because: "the original applier diagnostic should be preserved so the offending operation is identifiable");
	}

	[Test]
	[Description("TryGetPage returns success:false with the actionable message when a child is inserted into a container whose collection was never seeded - the strict applier rejects it (client parity) instead of silently auto-creating the collection.")]
	public void TryGetPage_WhenContainerCollectionNotSeeded_ReturnsActionableFailure() {
		// Arrange - the base template inserts MainContainer WITHOUT an items collection; the current page then
		// inserts a child into MainContainer.items. The faithful applier throws "not a container" (the client does
		// the same), where the retired tolerant applier would have auto-created the missing items array.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => $"http://test{callInfo.Arg<string>()}");
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		JObject metadataResponse = CreateMetadataResponse(
			"UsrUnseeded_FormPage",
			"unseeded-schema-uid",
			"unseeded-package-uid",
			"UsrUnseeded",
			"PageWithTabsFreedomTemplate");
		JObject hierarchyResponse = CreateHierarchyResponse(
			new JObject {
				["uId"] = "unseeded-schema-uid",
				["name"] = "UsrUnseeded_FormPage",
				["package"] = new JObject { ["uId"] = "unseeded-package-uid", ["name"] = "UsrUnseeded" },
				["schemaVersion"] = 1,
				["body"] = CreatePageBody("""
					[
					  {
					    operation: 'insert',
					    name: 'NameField',
					    parentName: 'MainContainer',
					    propertyName: 'items',
					    values: { type: 'crt.Input' }
					  }
					]
					""")
			},
			new JObject {
				["uId"] = "base-uid",
				["name"] = "PageWithTabsFreedomTemplate",
				["package"] = new JObject { ["uId"] = "base-pkg-uid", ["name"] = "CrtBase" },
				["schemaVersion"] = 1,
				["body"] = CreatePageBody("""
					[
					  {
					    operation: 'insert',
					    name: 'MainContainer',
					    values: { type: 'crt.FlexContainer' }
					  }
					]
					""")
			});
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => ++callIndex == 1 ? metadataResponse.ToString() : hierarchyResponse.ToString());
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger);
		PageGetOptions options = new() { SchemaName = "UsrUnseeded_FormPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeFalse(
			because: "a child insert into an unseeded container collection is rejected, not silently repaired");
		response.Success.Should().BeFalse(
			because: "the strict-applier rejection surfaces as an explicit failure envelope");
		response.Error.Should().Contain("Failed to resolve page bundle for 'UsrUnseeded_FormPage'",
			because: "the failure names the page instead of surfacing a bare applier error");
		response.Error.Should().Contain("not a container",
			because: "the preserved applier diagnostic identifies the unseeded container as the offending target");
	}

	[Test]
	[Description("TryGetPage returns error when schema metadata is not found in SysSchema")]
	public void TryGetPage_WhenSchemaNotFound_ReturnsError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns("http://test/url");
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		JObject metadataResponse = new() {
			["success"] = true,
			["rows"] = new JArray()
		};
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(metadataResponse.ToString());
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger);
		PageGetOptions options = new() { SchemaName = "NonExistentPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the page cannot be read when SysSchema does not contain the requested item");
		response.Success.Should().BeFalse(
			because: "the envelope should report the failed page lookup");
		response.Error.Should().Contain("NonExistentPage").And.Contain("not found",
			because: "the failure should explain which schema could not be resolved");
	}

	[Test]
	[Description("TryGetPage returns a readable failure when the hierarchy client reports an invalid response")]
	public void TryGetPage_WhenHierarchyReadFails_ReturnsReadableError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/DataService/json/SyncReply/SelectQuery");
		JObject metadataResponse = CreateMetadataResponse(
			"UsrBroken_FormPage",
			"broken-page-uid",
			"broken-package-uid",
			"UsrBroken",
			"PageWithTabsFreedomTemplate");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(metadataResponse.ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("broken-page-uid").Returns("broken-package-uid");
		hierarchyClient.GetParentSchemas("broken-page-uid", "broken-package-uid")
			.Returns(_ => throw new System.InvalidOperationException("Failed to load page schema hierarchy"));
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		PageGetOptions options = new() { SchemaName = "UsrBroken_FormPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the read should fail when the designer hierarchy cannot be loaded");
		response.Success.Should().BeFalse(
			because: "the returned envelope should flag the failed hierarchy read");
		response.Error.Should().Be("Failed to load hierarchy for 'UsrBroken_FormPage': Failed to load page schema hierarchy",
			because: "the hierarchy-read failure is surfaced by get-page's scoped hierarchy-read catch (ENG-94418 F2), which mirrors update-page's TryGetHierarchy wording and names the schema; no phantom-cache hint is attached because the message carries no empty-IN() signature");
	}

	[Test]
	[Description("TryGetPage returns a readable failure when a schema body contains malformed JSON5 markers")]
	public void TryGetPage_WhenBodySectionIsMalformed_ReturnsReadableError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/DataService/json/SyncReply/SelectQuery");
		JObject metadataResponse = CreateMetadataResponse(
			"UsrMalformed_FormPage",
			"malformed-page-uid",
			"malformed-package-uid",
			"UsrMalformed",
			"PageWithTabsFreedomTemplate");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(metadataResponse.ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("malformed-page-uid").Returns("malformed-package-uid");
		hierarchyClient.GetParentSchemas("malformed-page-uid", "malformed-package-uid")
			.Returns([
				new PageDesignerHierarchySchema {
					UId = "malformed-page-uid",
					Name = "UsrMalformed_FormPage",
					PackageUId = "malformed-package-uid",
					PackageName = "UsrMalformed",
					SchemaVersion = 1,
					Body = CreatePageBody("[{ operation: 'insert', ]")
				}
			]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		PageGetOptions options = new() { SchemaName = "UsrMalformed_FormPage" };

		// Act
		bool result = command.TryGetPage(options, out PageGetResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the malformed body section cannot be parsed into a bundle");
		response.Success.Should().BeFalse(
			because: "the returned envelope should surface the parsing failure");
		response.Error.Should().Contain("Failed to parse schema section 'SCHEMA_VIEW_CONFIG_DIFF'",
			because: "the parsing error should explain which marker section is invalid");
	}

	[Test]
	[Description("The raw body returned by TryGetPage can be passed unchanged to update-page dry-run")]
	public void TryGetPage_RawBody_CanBePassed_To_PageUpdate_DryRun() {
		// Arrange
		IApplicationClient getApplicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder getServiceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger getLogger = Substitute.For<ILogger>();
		getServiceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => $"http://test{callInfo.Arg<string>()}");
		getServiceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => getServiceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		JObject metadataResponse = CreateMetadataResponse(
			"UsrRoundTrip_FormPage",
			"roundtrip-page-uid",
			"roundtrip-package-uid",
			"UsrRoundTrip",
			"PageWithTabsFreedomTemplate");
		string rawBody = CreatePageBody();
		JObject hierarchyResponse = CreateHierarchyResponse(
			new JObject {
				["uId"] = "roundtrip-page-uid",
				["name"] = "UsrRoundTrip_FormPage",
				["package"] = new JObject {
					["uId"] = "roundtrip-package-uid",
					["name"] = "UsrRoundTrip"
				},
				["schemaVersion"] = 1,
				["body"] = rawBody
			});
		int getCallIndex = 0;
		getApplicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(_ => ++getCallIndex == 1 ? metadataResponse.ToString() : hierarchyResponse.ToString());
		PageGetCommand getCommand = CreatePageGetCommand(getApplicationClient, getServiceUrlBuilder, getLogger);
		PageGetOptions getOptions = new() { SchemaName = "UsrRoundTrip_FormPage" };

		IApplicationClient updateApplicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder updateServiceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger updateLogger = Substitute.For<ILogger>();
		updateServiceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		updateApplicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray {
					new JObject {
						["UId"] = "roundtrip-page-uid"
					}
				}
			}.ToString());
		PageUpdateCommand updateCommand = new(updateApplicationClient, updateServiceUrlBuilder, updateLogger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("roundtrip-page-uid", "roundtrip-pkg-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		// Act
		bool getResult = getCommand.TryGetPage(getOptions, out PageGetResponse getResponse);
		bool updateResult = updateCommand.TryUpdatePage(
			new PageUpdateOptions {
				SchemaName = "UsrRoundTrip_FormPage",
				Body = getResponse.Raw.Body,
				DryRun = true
			},
			out PageUpdateResponse updateResponse);

		// Assert
		getResult.Should().BeTrue(
			because: "the page must be readable before its raw body can be reused");
		updateResult.Should().BeTrue(
			because: "update-page should still accept the raw body returned by get-page");
		updateResponse.Success.Should().BeTrue(
			because: "the dry-run should validate the raw body without saving");
		updateResponse.DryRun.Should().BeTrue(
			because: "the regression should stay non-destructive");
		updateResponse.BodyLength.Should().Be(rawBody.Length,
			because: "update-page should receive the exact raw body emitted by get-page");
	}

	[Test]
	[Description("On .NET Core, TryUpdatePage posts GetSchema and SaveSchema to the designer-service URLs the real ServiceUrlBuilder builds from KnownRoute, with no 0/ prefix anywhere in the posted URLs.")]
	public void TryUpdatePage_UsesCorrectDesignerServiceUrls_WithoutDoubleZeroPrefix() {
		// Arrange — a real ServiceUrlBuilder in .NET Core mode, so the framework prefix rule is exercised.
		var applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = new ServiceUrlBuilder(new EnvironmentSettings {
			Uri = "http://test",
			IsNetCore = true
		});
		var logger = Substitute.For<ILogger>();
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["UId"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" }
			}
		};
		string validBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject {
				["body"] = "old body",
				["name"] = "Test_FormPage"
			}
		};
		var saveResponse = new JObject { ["success"] = true };
		List<string> postedUrls = [];
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				string url = ci.ArgAt<string>(0);
				postedUrls.Add(url);
				if (url.EndsWith("/GetSchema", StringComparison.Ordinal)) return getSchemaResponse.ToString();
				if (url.EndsWith("/SaveSchema", StringComparison.Ordinal)) return saveResponse.ToString();
				return metadataResponse.ToString();
			});
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		var options = new PageUpdateOptions {
			SchemaName = "Test_FormPage",
			Body = validBody,
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a valid body must be saved");
		response.Success.Should().BeTrue(because: "the fake designer service accepts the save");
		response.BodyLength.Should().Be(validBody.Length, because: "the saved body is the one supplied");
		postedUrls.Should().Contain("http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema",
			because: "GetSchema must go to the KnownRoute URL without the .NET Framework 0/ prefix on .NET Core");
		postedUrls.Should().Contain("http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema",
			because: "SaveSchema must go to the KnownRoute URL without the .NET Framework 0/ prefix on .NET Core");
		postedUrls.Should().NotContain(url => url.Contains("/0/", StringComparison.Ordinal),
			because: "no request of the .NET Core path may carry a 0/ prefix, doubled or single");
	}

	[Test]
	[Description("TryUpdatePage with dryRun skips GetSchema and SaveSchema calls")]
	public void TryUpdatePage_WhenDryRun_SkipsDesignerServiceCalls() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/url");
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject { ["UId"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" }
			}
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(metadataResponse.ToString());
		string validBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		var options = new PageUpdateOptions {
			SchemaName = "Test_FormPage",
			Body = validBody,
			DryRun = true
		};
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);
		result.Should().BeTrue();
		response.DryRun.Should().BeTrue();
		response.BodyLength.Should().Be(validBody.Length);
		serviceUrlBuilder.DidNotReceive().Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema);
		serviceUrlBuilder.DidNotReceive().Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema);
	}

	[Test]
	[Description("TryUpdatePage rejects a plain JSON body for a web schema even though the body shape looks like a mobile body.")]
	public void TryUpdatePage_WhenWebSchemaReceivesPlainJsonBody_ReturnsMarkerValidationError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray {
					new JObject { ["UId"] = "web-schema-uid" }
				}
			}.ToString());
		hierarchyClient.GetDesignPackageUId("web-schema-uid").Returns("web-pkg-uid");
		hierarchyClient.GetParentSchemas("web-schema-uid", "web-pkg-uid").Returns([
			new PageDesignerHierarchySchema {
				UId = "web-schema-uid",
				Name = "UsrWeb_FormPage",
				PackageUId = "web-pkg-uid",
				PackageName = "UsrWebPkg",
				SchemaVersion = 1,
				SchemaType = 9
			}
		]);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrWeb_FormPage",
			Body = """
				{
				  "viewConfigDiff": [],
				  "viewModelConfigDiff": [],
				  "modelConfigDiff": []
				}
				""",
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "hierarchy schema type, not body shape, must select the web validation path");
		response.Error.Should().Contain("SCHEMA_VIEW_CONFIG_DIFF",
			because: "a web schema still requires AMD marker pairs even if the body starts with a JSON object");
	}

	[Test]
	[Description("TryUpdatePage registers explicit resources for a mobile JSON body before saving the schema.")]
	public void TryUpdatePage_WhenMobileBodyHasExplicitResources_RegistersResourcesOnSave() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		string savedPayload = null;
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrMobile_FormPage",
				"mobile-schema-uid",
				"mobile-package-uid",
				"UsrMobilePackage",
				"BaseMobilePageTemplate").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = "{}",
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Do<string>(body => savedPayload = body),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		string mobileBody = """
			{
			  "viewConfigDiff": [
			    {
			      "operation": "insert",
			      "name": "UsrMobileTitle",
			      "values": {
			        "type": "crt.Label",
			        "caption": "$Resources.Strings.UsrMobileTitle"
			      }
			    }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = mobileBody,
			Resources = "{\"UsrMobileTitle\":\"Mobile title\"}",
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: "mobile JSON bodies with explicit resources should save successfully");
		response.ResourcesRegistered.Should().Be(1,
			because: "the explicit resource referenced by the mobile body should be registered");
		response.RegisteredResourceKeys.Should().Equal(["UsrMobileTitle"],
			because: "the response should report the resource key registered during save");
		response.Warnings.Should().Contain(PageUpdateCommand.ResourceWorkspaceCaptureWarning,
			because: "server resource registration must warn that a stale workspace push can revert it");
		savedPayload.Should().Contain("\"name\":\"UsrMobileTitle\"",
			because: "the saved schema payload should include the new localizable string");
		savedPayload.Should().Contain("\"value\":\"Mobile title\"",
			because: "the explicit resource value should be preserved in localizableStrings");
	}

	[Test]
	[Description("GitHub #1850: a supplied value for a key the schema already stores is reported as updated, not as registered, so a successful value change does not read as resourcesRegistered: 0 with nothing else.")]
	public void TryUpdatePage_WhenExistingResourceValueChanges_ReportsItAsUpdated() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		string savedPayload = null;
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrMobile_FormPage",
				"mobile-schema-uid",
				"mobile-package-uid",
				"UsrMobilePackage",
				"BaseMobilePageTemplate").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = "{}",
					["localizableStrings"] = JArray.Parse("""
						[{"uId":"title-uid","name":"UsrMobileTitle","values":[{"cultureName":"en-US","value":"Old title"}]}]
						""")
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Do<string>(body => savedPayload = body),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		string mobileBody = """
			{
			  "viewConfigDiff": [
			    {
			      "operation": "insert",
			      "name": "UsrMobileTitle",
			      "values": {
			        "type": "crt.Label",
			        "caption": "$Resources.Strings.UsrMobileTitle"
			      }
			    }
			  ],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = mobileBody,
			Resources = "{\"UsrMobileTitle\":\"New title\"}",
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: "changing the value of an existing resource is a valid save");
		response.ResourcesRegistered.Should().Be(0,
			because: "the key was already stored on the schema, so no new key was registered");
		response.RegisteredResourceKeys.Should().BeNull(
			because: "no key was registered");
		response.ResourcesUpdated.Should().Be(1,
			because: "the save changed the en-US value of the existing key, and the caller must see that it was applied");
		response.UpdatedResourceKeys.Should().Equal(["UsrMobileTitle"],
			because: "the response names the key whose value changed");
		savedPayload.Should().Contain("\"value\":\"New title\"",
			because: "the new value is written into the saved localizableStrings");
		savedPayload.Should().Contain("\"uId\":\"title-uid\"",
			because: "the existing declaration keeps its identity");
	}

	[Test]
	[Description("GitHub #1850: in append mode a supplied value for a key the schema already stores is reported as updated, not as registered - the reported mode: append scenario.")]
	public void TryUpdatePage_AppendMode_WhenExistingResourceValueChanges_ReportsItAsUpdated() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string schemaUId = "mobile-schema-uid";
		const string packageUId = "mobile-package-uid";
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(schemaUId).Returns(packageUId);
		hierarchyClient.GetParentSchemas(schemaUId, packageUId).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = schemaUId, Name = "UsrMobile_FormPage", PackageUId = packageUId, PackageName = "UsrMobilePackage" }
		});
		string savedPayload = null;
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrMobile_FormPage",
				schemaUId,
				packageUId,
				"UsrMobilePackage",
				"BaseMobilePageTemplate").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["uId"] = schemaUId,
					["name"] = "UsrMobile_FormPage",
					["body"] = "{ \"viewConfigDiff\": [{\"operation\":\"merge\",\"name\":\"Existing\",\"values\":{\"visible\":true}}], \"viewModelConfigDiff\": [], \"modelConfigDiff\": [] }",
					["package"] = new JObject { ["uId"] = packageUId },
					["localizableStrings"] = JArray.Parse("""
						[{"uId":"title-uid","name":"UsrMobileTitle","values":[{"cultureName":"en-US","value":"Old title"}]}]
						""")
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Do<string>(body => savedPayload = body),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		const string fragment = """
			{
			  "viewConfigDiff": [
			    {
			      "operation": "merge",
			      "name": "UsrMobileTitleLabel",
			      "values": {
			        "caption": "$Resources.Strings.UsrMobileTitle"
			      }
			    }
			  ]
			}
			""";
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = fragment,
			Mode = "append",
			Resources = "{\"UsrMobileTitle\":\"New title\"}",
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: $"changing the value of an existing resource in append mode is a valid save. Error: {response.Error}");
		response.ResourcesRegistered.Should().Be(0,
			because: "the key was already stored on the schema, so no new key was registered");
		response.ResourcesUpdated.Should().Be(1,
			because: "the append save changed the en-US value of the existing key, and the caller must see that it was applied");
		response.UpdatedResourceKeys.Should().Equal(["UsrMobileTitle"],
			because: "the response names the key whose value changed");
		savedPayload.Should().Contain("\"value\":\"New title\"",
			because: "the new value is written into the saved localizableStrings");
		savedPayload.Should().Contain("\"uId\":\"title-uid\"",
			because: "the existing declaration keeps its identity");
	}

	[Test]
	[Description("GitHub #1850: an append dry run reports the keys the save would register and the existing keys whose value it would change, and writes nothing.")]
	public void TryUpdatePage_AppendDryRun_WhenResourcesAreSupplied_ReportsRegisteredAndUpdatedKeys() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string schemaUId = "mobile-schema-uid";
		const string packageUId = "mobile-package-uid";
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(schemaUId).Returns(packageUId);
		hierarchyClient.GetParentSchemas(schemaUId, packageUId).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = schemaUId, Name = "UsrMobile_FormPage", PackageUId = packageUId, PackageName = "UsrMobilePackage" }
		});
		string savedPayload = null;
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrMobile_FormPage",
				schemaUId,
				packageUId,
				"UsrMobilePackage",
				"BaseMobilePageTemplate").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["uId"] = schemaUId,
					["name"] = "UsrMobile_FormPage",
					["body"] = "{ \"viewConfigDiff\": [{\"operation\":\"merge\",\"name\":\"Existing\",\"values\":{\"visible\":true}}], \"viewModelConfigDiff\": [], \"modelConfigDiff\": [] }",
					["package"] = new JObject { ["uId"] = packageUId },
					["localizableStrings"] = JArray.Parse("""
						[{"uId":"title-uid","name":"UsrMobileTitle","values":[{"cultureName":"en-US","value":"Old title"}]}]
						""")
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Do<string>(body => savedPayload = body),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		const string fragment = """
			{
			  "viewConfigDiff": [
			    {
			      "operation": "merge",
			      "name": "UsrMobileTitleLabel",
			      "values": {
			        "caption": "$Resources.Strings.UsrMobileTitle"
			      }
			    },
			    {
			      "operation": "merge",
			      "name": "UsrMobileHintLabel",
			      "values": {
			        "caption": "$Resources.Strings.UsrMobileHint"
			      }
			    }
			  ]
			}
			""";
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = fragment,
			Mode = "append",
			Resources = "{\"UsrMobileTitle\":\"New title\",\"UsrMobileHint\":\"Hint\"}",
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: $"an append dry run with valid resources succeeds. Error: {response.Error}");
		response.DryRun.Should().BeTrue(because: "the caller asked for validation only");
		response.ResourcesRegistered.Should().Be(1,
			because: "the dry run already prepared the write, so it knows the save would add the new key");
		response.RegisteredResourceKeys.Should().Equal(["UsrMobileHint"],
			because: "the response names the key the save would register");
		response.ResourcesUpdated.Should().Be(1,
			because: "the dry run already prepared the write, so it knows the save would change the en-US value of the existing key");
		response.UpdatedResourceKeys.Should().Equal(["UsrMobileTitle"],
			because: "the response names the key whose value the save would change");
		savedPayload.Should().BeNull(because: "a dry run must not save the schema");
	}

	[Test]
	[Description("TryUpdatePage surfaces an advisory warning (without blocking) when a replace body downgrades an own-body insert to a merge")]
	public void TryUpdatePage_WhenInsertDowngradedToMerge_ReturnsWarningAndSaves() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrDowngrade_FormPage",
				"downgrade-schema-uid",
				"downgrade-package-uid",
				"UsrDowngradePackage",
				"BasePage").ToString());
		// The schema currently stored on the server inserts UsrName in its own body.
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = CreatePageBody("""[{ "operation": "insert", "name": "UsrName", "values": { "type": "crt.Input" } }]"""),
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		// The incoming replace body changes that same UsrName from insert to merge.
		PageUpdateOptions options = new() {
			SchemaName = "UsrDowngrade_FormPage",
			Body = CreatePageBody("""[{ "operation": "merge", "name": "UsrName", "values": { "label": "X" } }]"""),
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: "the downgrade is advisory only and must not block the save");
		response.Warnings.Should().ContainSingle(w => w.Contains("UsrName") && w.Contains("merge"),
			because: "demoting an own-body insert to a merge orphans the component and must surface as a warning");
	}

	[Test]
	[Description("TryUpdatePage returns BOTH the insert-downgrade warning and the inert-operation warning instead of one overwriting the other (locks CombineWarnings).")]
	public void TryUpdatePage_WhenDowngradeAndInertPairBothApply_ReturnsBothWarningsAndSaves() {
		// Arrange — the stored schema inserts UsrName AND UsrPhone. The incoming replace body downgrades
		// UsrName's insert to a merge (a downgrade finding) and carries an insert+merge pair for UsrPhone
		// (an inert-operation finding), so the two detectors fire on one save.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrBothWarnings_FormPage",
				"both-schema-uid",
				"both-package-uid",
				"UsrBothPackage",
				"BasePage").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = CreatePageBody("""
						[
							{ "operation": "insert", "name": "UsrName", "values": { "type": "crt.Input" } },
							{ "operation": "insert", "name": "UsrPhone", "values": { "type": "crt.Input" } }
						]
						"""),
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrBothWarnings_FormPage",
			Body = CreatePageBody("""
				[
					{ "operation": "merge", "name": "UsrName", "values": { "label": "X" } },
					{ "operation": "insert", "name": "UsrPhone", "values": { "type": "crt.Input" } },
					{ "operation": "merge", "name": "UsrPhone", "values": { "visible": false } }
				]
				"""),
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: "both findings are advisory and neither may block the save");
		response.Warnings.Should().Contain(w => w.Contains("UsrName") && w.Contains("orphaned"),
			because: "the insert->merge downgrade warning must survive the second warning source");
		response.Warnings.Should().Contain(w => w.Contains("UsrPhone") && w.Contains("'merge'"),
			because: "the inert insert+merge pair must be reported too — assigning response.Warnings per source would silently drop whichever ran first");
	}

	[Test]
	[Description("TryUpdatePage reports an inert operation pair on a dry run, without saving, so the caller learns before writing.")]
	public void TryUpdatePage_WhenDryRunBodyCarriesInertPair_ReturnsWarningWithoutSaving() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrDryInert_FormPage",
				"dry-inert-schema-uid",
				"dry-inert-package-uid",
				"UsrDryInertPackage",
				"BasePage").ToString());
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("dry-inert-schema-uid", "dry-inert-package-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrDryInert_FormPage",
			Body = CreatePageBody("""
				[
					{ "operation": "remove", "name": "UsrName" },
					{ "operation": "move", "name": "UsrName", "parentName": "Other", "propertyName": "items", "index": 0 }
				]
				"""),
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a dry run of a valid body succeeds; the finding is advisory");
		response.DryRun.Should().BeTrue(because: "the dry-run flag must still be reported on the envelope");
		response.Warnings.Should().Contain(w => w.Contains("UsrName") && w.Contains("'move'"),
			because: "a dry run is exactly the call that asks whether a body is right before writing it, so a body-only finding belongs there");
		applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("PageUpdateTool merges the command's downgrade warning with body-only validation warnings instead of overwriting either (locks MergeWarnings).")]
	public async System.Threading.Tasks.Task UpdatePage_WhenDowngradeAndAwaitWarningsBothApply_MergesBothIntoResponse() {
		// Arrange — the stored schema inserts UsrName (so the incoming merge is a downgrade), and the
		// incoming body also reads $context without await (a body-only validation warning).
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrMerge_FormPage", "merge-schema-uid", "merge-package-uid", "UsrMergePackage", "BasePage").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = CreatePageBody("""[{ "operation": "insert", "name": "UsrName", "values": { "type": "crt.Input" } }]"""),
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			viewConfigDiff: """[{ "operation": "merge", "name": "UsrName", "values": { "label": "$Resources.Strings.UsrName" } }]""",
			handlers: """[{ request: "crt.HandleViewModelInitRequest", handler: async (request, next) => { const x = $context["UsrMode"]; return next?.handle(request); } }]""");
		PageUpdateArgs args = new("UsrMerge_FormPage", body, null, false) { EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeTrue(
			because: "both findings are advisory, so the save must still succeed");
		response.Warnings.Should().Contain(w => w.Contains("UsrName") && w.Contains("merge"),
			because: "the command-side insert->merge downgrade warning must be preserved");
		response.Warnings.Should().Contain(w => w.Contains("UsrMode") && w.Contains("await"),
			because: "the body-only un-awaited $context warning must coexist rather than being overwritten");
	}

	[Test]
	[Description("validate-page surfaces the un-awaited $context warning at the tool level without marking the body invalid (locks PageValidateTool ContextAwait wiring).")]
	public async System.Threading.Tasks.Task ValidatePage_WhenUnAwaitedContextRead_ReturnsWarningAndStaysValid() {
		// Arrange
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageValidateTool tool = new(mobileCatalog, webCatalog, Substitute.For<System.IO.Abstractions.IFileSystem>(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), TestDocumentedRequests.Unavailable(), TestMobileModules.Checker());
		string body = CreatePageBody(
			handlers: """[{ request: "crt.HandleViewModelInitRequest", handler: async (request, next) => { const x = $context["UsrMode"]; return next?.handle(request); } }]""");
		PageValidateArgs args = new(body);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "an un-awaited $context read is advisory and must not invalidate the body");
		response.Validation.Warnings.Should().Contain(w => w.Contains("UsrMode") && w.Contains("await"),
			because: "validate-page must surface the ValidateContextAccessAwait warning through its tool-level wiring");
	}

	[Test]
	[Description("validate-page returns valid:true with content-ok:true for the ENG-92940 reproduction body — a properly bound crt.ImageInput with a literal tooltip — proving the fix through the tool's REAL aggregate content-ok composition, not a hand-picked validator subset.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenImageInputCarriesLiteralTooltip_ReturnsValidAndContentOk() {
		// Arrange
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageValidateTool tool = new(mobileCatalog, webCatalog, Substitute.For<System.IO.Abstractions.IFileSystem>(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), TestDocumentedRequests.Unavailable(), TestMobileModules.Checker());
		string body = CreatePageBody(
			viewConfigDiff: """
				[
					{"operation":"insert","name":"OwnerFlex","values":{"type":"crt.FlexContainer","direction":"column"}},
					{"operation":"insert","name":"UsrPhoto","parentName":"OwnerFlex","propertyName":"items","values":{"type":"crt.ImageInput","value":"$UsrPhoto","size":"large","tooltip":"Upload a photo of the task owner"}}
				]
				""",
			viewModelConfigDiff: """[{"operation":"merge","path":[],"values":{"attributes":{"UsrPhoto":{"modelConfig":{"path":"PDS.UsrPhoto"}}}}}]""");
		PageValidateArgs args = new(body);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "the ImageInput literal tooltip is the only working authoring form and must validate (ENG-92940)");
		response.Validation.ContentOk.Should().BeTrue(
			because: "the tool's full content-ok composition must accept the reproduction body once the tooltip false-positive is removed");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "no content validator should report an error for the reproduction body");
	}

	[Test]
	[Description("validate=false does NOT disable the mobile structural floor: a body that is not valid JSON is still rejected, so a malformed mobile body can never be persisted.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenMobileBodyIsMalformedJson_AndValidateIsFalse_StillRejects() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMobile_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			// Unterminated array - valid enough to be recognised as a mobile body, not valid JSON.
			Body = "{ \"viewConfigDiff\": [ }",
			Validate = false,
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the structural floor is the mobile counterpart of the web syntax gate and is not bypassable; "
				+ "nothing downstream re-checks it (CollectMobileViewModelPaths is fail-soft)");
		response.Error.Should().Contain("not valid JSON",
			because: "the caller must be told the body is structurally broken, not silently get a saved page");
	}

	[Test]
	[Description("validate=false skips the mobile CONTENT rules: an AMD-only 'handlers' section no longer blocks the save once the escape hatch is on.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenMobileBodyHasHandlers_AndValidateIsFalse_SkipsContentRules() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMobile_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = """
				{
				  "viewConfigDiff": [],
				  "handlers": []
				}
				""",
			Validate = false,
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: "the disallowed 'handlers' section is a CONTENT rule, which is the half the escape hatch skips");
		(response.Error ?? string.Empty).Should().NotContain("handlers",
			because: "the content rule must not fire once validation is explicitly disabled");
	}

	[Test]
	[Description("validate=false does NOT drop replace-mode marker integrity on a web page - a markerless body would produce a page the tool could no longer read back.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenWebReplaceBodyMissesMarkers_AndValidateIsFalse_StillRejects() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray { new JObject { ["UId"] = "web-schema-uid", ["SchemaType"] = 9 } }
			}.ToString());
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger,
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClientFor("web-schema-uid"), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrWeb_FormPage",
			// Parses as JavaScript, so the syntax gate alone would let it through.
			Body = "define('UsrWeb_FormPage', [], function() { return { viewConfigDiff: [] }; });",
			Validate = false,
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "markers are the 'is this still a recognizable page' test - without them PageSchemaSectionReader "
				+ "cannot extract sections and append-merge is dead on that page");
		response.Error.Should().Contain("marker",
			because: "the marker floor, not a downstream failure, must be the reported reason");
	}

	[Test]
	[Description("A content-validation failure is MARKED as skippable but does not name validate=false in the command layer: PageUpdateCommand is CLI-reachable and Validate carries no [Option], so a CLI user must not be pointed at a flag their parser rejects. The MCP adapter words the hint off this marker.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenContentValidationFails_MarksTheFailureWithoutNamingTheMcpOnlyFlag() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMobile_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = """
				{
				  "viewConfigDiff": [],
				  "handlers": []
				}
				""",
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the content rule still applies with validation on");
		response.ContentValidationFailure.Should().BeTrue(
			because: "the MCP adapter needs to know this failure came from the half validate=false skips");
		response.Error.Should().NotContain("validate=false",
			because: "a CLI user cannot set validate, so the command layer must not advertise it");
	}

	[Test]
	[Description("A structural-floor failure is NOT marked as skippable, so the escape hatch is never advertised for a rule validate=false cannot bypass.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenStructuralFloorFails_DoesNotMarkTheFailureAsSkippable() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMobile_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = "{ this is not valid json",
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the mobile structural floor rejects a body that is not a JSON object");
		response.ContentValidationFailure.Should().BeFalse(
			because: "the structural floor is not bypassable, so the escape hatch must never be advertised for it");
	}

	[Test]
	[Description("TryUpdatePage rejects a mobile JSON body that contains a 'validators' section.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenMobileBodyHasValidators_ReturnsValidationError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMobile_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = """
				{
				  "viewConfigDiff": [],
				  "validators": {}
				}
				""",
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "mobile pages do not support validators \u2014 the command must reject the body");
		response.Error.Should().Contain("validators",
			because: "the error should identify the disallowed 'validators' key");
	}

	[Test]
	[Description("TryUpdatePage rejects a mobile JSON body that contains a 'handlers' section.")]
	[Category("Unit")]
	public void TryUpdatePage_WhenMobileBodyHasHandlers_ReturnsValidationError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMobile_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMobile_FormPage",
			Body = """
				{
				  "viewConfigDiff": [],
				  "handlers": []
				}
				""",
			DryRun = true
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "mobile pages do not support handlers \u2014 the command must reject the body");
		response.Error.Should().Contain("handlers",
			because: "the error should identify the disallowed 'handlers' key");
	}

	[Test]
	[Description("TryUpdatePage returns error when schema not found")]
	public void TryUpdatePage_WhenSchemaNotFound_ReturnsError() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns("http://test/url");
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray()
		};
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(metadataResponse.ToString());
		string validBody = "define(\"X\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), Substitute.For<IPageDesignerHierarchyClient>(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		var options = new PageUpdateOptions {
			SchemaName = "MissingPage",
			Body = validBody,
			DryRun = false
		};
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);
		result.Should().BeFalse(
			because: "a missing schema should fail before the command attempts to save it");
		response.Error.Should().Contain("MissingPage").And.Contain("not found",
			because: "the failure should identify the missing schema name");
	}

	[Test]
	[Description("TryUpdatePage rejects empty body payloads with a raw.body hint before any remote calls are made.")]
	public void TryUpdatePage_WhenBodyIsEmpty_ReturnsRawBodyHint() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), Substitute.For<IPageDesignerHierarchyClient>(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrEmptyBody_FormPage",
			Body = string.Empty,
			DryRun = true
		};

		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		result.Should().BeFalse(
			because: "an empty page body should fail before the command attempts remote validation or save");
		response.Success.Should().BeFalse(
			because: "the validation failure should be surfaced in the response envelope");
		response.Error.Should().Contain("files.bodyFile",
			because: "the error should teach callers which page payload shape is required");
		serviceUrlBuilder.ReceivedCalls().Should().BeEmpty(
			because: "validation should fail before the command builds any service URLs");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "validation should fail before the command sends any remote requests");
	}

	[Test]
	[Description("TryUpdatePage rejects malformed resources JSON before any remote calls are made.")]
	public void TryUpdatePage_WhenResourcesJsonIsInvalid_ReturnsValidationError() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), Substitute.For<IPageDesignerHierarchyClient>(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrInvalidResources_FormPage",
			Body = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });",
			Resources = "{\"UsrTitle\":",
			DryRun = true
		};
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);
		result.Should().BeFalse(
			because: "malformed resource payloads should be rejected instead of being ignored");
		response.Success.Should().BeFalse(
			because: "the command should surface the validation failure");
		response.Error.Should().Be("resources must be a valid JSON object string",
			because: "the validation error should explain how the resources payload must be formatted");
		serviceUrlBuilder.ReceivedCalls().Should().BeEmpty(
			because: "validation should fail before the command builds any service URLs");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "validation should fail before the command sends any remote requests");
	}

	[Test]
	[Description("TryUpdatePage dry-run rejects field inserts whose binding attribute is not declared in the body — even when other unrelated attributes are declared. An inserted control with an undeclared binding attribute has no data source after save, so update-page must reject the payload at validation time.")]
	public void TryUpdatePage_WhenInsertedFieldBindingHasNoMatchingViewModelDeclaration_ReturnsValidationError() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrProxyBinding_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrProxyBinding_FormPage",
			Body = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.PDS_UsrStatus\",\"control\":\"$UsrStatusField\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"values\":{\"UsrStatus\":{\"modelConfig\":{\"path\":\"PDS.UsrStatus\"}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });",
			DryRun = true
		};

		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		result.Should().BeFalse(
			because: "update-page must require the body to declare any attribute referenced by an inserted control");
		response.Success.Should().BeFalse(
			because: "the validation failure must be surfaced in the response");
		response.Error.Should().Contain("UsrStatusField",
			because: "the diagnostic should name the undeclared binding attribute the agent must add");
		response.Error.Should().Contain("viewModelConfigDiff",
			because: "the diagnostic should point at the section that needs the missing declaration");
	}

	[Test]
	[Description("TryUpdatePage dry-run accepts merge operations against parent-provided controls — only insert operations are required to declare their binding attributes locally.")]
	public void TryUpdatePage_WhenMergeOperationTargetsParentProvidedAttribute_Succeeds() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrMergeBinding_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrMergeBinding_FormPage",
			Body = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"UsrStatus\",\"values\":{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.PDS_UsrStatus\",\"control\":\"$UsrStatusField\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });",
			DryRun = true
		};

		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		result.Should().BeTrue(
			because: "merge operations target existing controls whose attribute and resource may legitimately come from a parent schema");
		response.Success.Should().BeTrue(
			because: "the new strict check applies only to insert operations");
	}

	[Test]
	[Description("TryUpdatePage dry-run rejects controls bound to a handler-updated attribute at a different name than the declared binding.")]
	public void TryUpdatePage_WhenHandlerDrivenFieldStaysOnDifferentDeclaredAttribute_ReturnsValidationError() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrHandlerDrivenBinding_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrHandlerDrivenBinding_FormPage",
			Body = CreatePageBody(
				viewConfigDiff: """[{"operation":"insert","name":"UsrName","values":{"type":"crt.Input","label":"$Resources.Strings.UsrName","control":"$UsrNameField"}}]""",
				viewModelConfig: """{"attributes":{"UsrName":{"modelConfig":{"path":"PDS.UsrName"}},"UsrNameField":{"modelConfig":{"path":"PDS.UsrName"}}}}""",
				handlers: """[{ request: "crt.HandleViewModelInitRequest", handler: async (request, next) => { const result = await next?.handle(request); await request.$context.set("UsrName", "Primary currency"); return result; } }]"""),
			DryRun = true
		};

		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		result.Should().BeFalse(
			because: "update-page should fail fast when the control binds to a different declared attribute than the handler updates");
		response.Success.Should().BeFalse(
			because: "the validation failure should be surfaced in the response envelope");
		response.Error.Should().Contain("invalid form field bindings")
			.And.Contain("$UsrNameField")
			.And.Contain("$UsrName")
			.And.Contain("$context.set",
				because: "the response should guide toward the correct declared attribute written by the handler");
		// The persisted-resource-key rescue (issue #1320) must NOT fire here: this body is blocked by a
		// standard-field BINDING error, and a persisted key can never clear one. The "no Creatio I/O for a
		// rejected body" cost contract therefore still holds - not one read, not one write.
		serviceUrlBuilder.DidNotReceive().Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema);
		serviceUrlBuilder.DidNotReceive().Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema);
	}

	[Test]
	[Description("TryUpdatePage dry-run rejects validators declared directly on a viewConfigDiff control.")]
	public void TryUpdatePage_WhenValidatorsAreDeclaredOnViewConfigDiffControl_ReturnsValidationError() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		SetupSchemaMetadata(applicationClient, serviceUrlBuilder, "UsrValidatorPlacement_FormPage");
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrValidatorPlacement_FormPage",
			Body = CreatePageBody(
				viewConfigDiff: """[{"operation":"insert","name":"UsrCode","values":{"type":"crt.Input","control":"$UsrCode","validators":[{"id":"usr.MaxLengthFromSysSettingValidator","params":{"settingCode":"MaxProcessLoopCount","message":"Too long"}}]}}]""",
				viewModelConfig: """{"attributes":{"UsrCode":{"modelConfig":{"path":"PDS.UsrCode"}}}}""",
				validators: """{"usr.MaxLengthFromSysSettingValidator":{"validator":function(config){return async function(control){return null;};},"params":[{"name":"settingCode"},{"name":"message"}],"async":true}}"""),
			DryRun = true
		};

		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		result.Should().BeFalse(
			because: "update-page should fail fast when validators are declared on the UI element instead of the bound attribute");
		response.Success.Should().BeFalse(
			because: "the validation failure should be surfaced in the response envelope");
		response.Error.Should().Contain("invalid validator bindings")
			.And.Contain("viewConfigDiff")
			.And.Contain("viewModelConfig/viewModelConfigDiff",
				because: "the response should explain the correct validator binding location");
		serviceUrlBuilder.DidNotReceive().Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema);
		serviceUrlBuilder.DidNotReceive().Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema);
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects a page body where a JSON marker section contains malformed JSON — when the markers themselves are intact the marker/content validator is preferred over the generic ENG-89796 syntax message, so the error names the specific SCHEMA_* section the caller must fix")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_Rejects_Body_With_Malformed_Json_Marker() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithBadJson = CreatePageBody(viewConfigDiff: "[{ bad json }]");
		PageUpdateArgs args = new("UsrTest_FormPage", bodyWithBadJson);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "update-page must reject page bodies where JSON marker sections contain malformed JSON");
		response.Error.Should().Contain("Invalid JSON in SCHEMA_VIEW_CONFIG_DIFF",
			because: "when the SCHEMA_* markers are intact the marker/content validator is preferred over the generic syntax message, so the error names the exact section with the malformed JSON");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "validation must fail before any remote call is made to Creatio");
	}

	[Test]
	[Description("ENG-89796: update-page fails fast on the canonical incident body (`await request.$context.X = Y`) — pins the dedicated syntax gate symmetrically with the equivalent test on sync-pages")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_ShouldFailFast_WhenBodyHasJavaScriptSyntaxError() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		// The actual broken body from the ENG-89796 production incident: `await X = Y`
		// — `await` is an expression and cannot be an assignment target.
		string incidentBody = "define(\"Bad_FormPage\", [], function() {\n" +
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
		PageUpdateArgs args = new("UsrTest_FormPage", incidentBody);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "the exact incident body that triggered ENG-89796 must NEVER pass — letting it through is a regression to the pre-fix behaviour update-page silently writing a broken page");
		response.Error.Should().Contain("JavaScript syntax error",
			because: "the failure message must name the actual class of problem so the operator does not chase a phantom marker issue when the parser rejected the body");
		response.Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the broken body did not reach the server (and therefore did not corrupt a saved page) without having to inspect logs");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "the syntax gate must short-circuit BEFORE any remote call — the entire point of the validator is to keep broken bodies off the wire");
	}

	// A body in the legacy marker-without-key shape (`{ /**MARKER*/[]/**MARKER*/, ... }`) — an object
	// literal whose entries have no keys. Acornima rejects it with "Unexpected token ']'" at column 139,
	// the exact JS-syntax failure the ENG-90640 e2e contracts feed update-page. Marker INTEGRITY still
	// passes (all required marker pairs present), so the offline content/argument validators can run on
	// the syntax-failure path.
	private const string SyntaxBrokenMarkerBody =
		"define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"/**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private static PageUpdateTool BuildSyntaxFailureTool(out IApplicationClient applicationClient) {
		applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		return new PageUpdateTool(
			command, logger, commandResolver,
			Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
	}

	[Test]
	[Description("ENG-90640: a body that fails the JS syntax gate but carries malformed optional-properties surfaces the specific optional-properties argument error over the generic JavaScript-syntax message.")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_PrefersOptionalPropertiesError_WhenBodyAlsoHasSyntaxError() {
		// Arrange
		PageUpdateTool tool = BuildSyntaxFailureTool(out IApplicationClient applicationClient);
		PageUpdateArgs args = new(
			"UsrBadOptionalProps_FormPage", SyntaxBrokenMarkerBody, null, DryRun: true,
			OptionalProperties: "{not-an-array}") { EnvironmentName = "local" };

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "a malformed optional-properties payload must reject the call");
		response.Error.Should().MatchRegex("(?i)optional-properties",
			because: "the specific optional-properties argument error must win over the generic JavaScript syntax error so the operator fixes the right thing");
		response.Error.Should().NotContain("JavaScript syntax error",
			because: "the actionable argument error must shadow the generic parser message on the syntax-failure path");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "argument validation is offline and must precede any remote call");
	}

	[Test]
	[Description("ENG-90640: a body that fails the JS syntax gate but carries malformed resources JSON surfaces the canonical resources argument error over the generic JavaScript-syntax message.")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_PrefersResourcesError_WhenBodyAlsoHasSyntaxError() {
		// Arrange
		PageUpdateTool tool = BuildSyntaxFailureTool(out IApplicationClient applicationClient);
		PageUpdateArgs args = new(
			"UsrValidationOnly_FormPage", SyntaxBrokenMarkerBody, Resources: "{\"UsrTitle\":", DryRun: true)
			{ EnvironmentName = "local" };

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "a malformed resources payload must reject the call");
		response.Error.Should().Be("resources must be a valid JSON object string",
			because: "the canonical resources argument error must win over the generic JavaScript syntax error");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "argument validation is offline and must precede any remote call");
	}

	[Test]
	[Description("ENG-90640: a run-process button missing processName inside a body that also fails the JS syntax gate surfaces the structural processName error (offline) over the generic JavaScript-syntax message, even though marker integrity fails.")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_PrefersRunProcessStructureError_WhenBodyAlsoHasSyntaxError() {
		// Arrange
		PageUpdateTool tool = BuildSyntaxFailureTool(out IApplicationClient applicationClient);
		// Same shape as the e2e contract body: a run-process button with processRunType but no
		// processName, wrapped in the legacy marker-without-key object literal (fails Acornima).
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
		PageUpdateArgs args = new(
			"UsrRunProcessValidation_FormPage", runProcessBody, null, DryRun: true)
			{ EnvironmentName = "local" };

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "a run-process button without processName must reject the call before any remote call");
		response.Error.Should().Contain("processName",
			because: "the structural run-process error names the missing processName and must win over the generic syntax error");
		response.Error.Should().Contain("RunBpButton",
			because: "the structural run-process error names the offending button");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "the structural run-process check is offline regex and must precede any remote signature call");
	}

	[Test]
	[Description("ENG-89796/ENG-90640: a genuine JS-only syntax error with clean argument payloads and no run-process structural problem still surfaces the generic JavaScript-syntax message — the actionable-error preference does not eat the fail-fast wording.")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_PreservesSyntaxError_WhenNoMoreSpecificOfflineErrorExists() {
		// Arrange
		PageUpdateTool tool = BuildSyntaxFailureTool(out IApplicationClient applicationClient);
		// Clean payloads, no run-process button, no environment supplied — nothing more specific than
		// the JS syntax error can be detected offline.
		PageUpdateArgs args = new(
			"UsrPlain_FormPage", SyntaxBrokenMarkerBody, null, DryRun: true,
			null, null, null, null);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "a body that cannot parse as JavaScript must never be persisted");
		response.Error.Should().Contain("JavaScript syntax error",
			because: "with clean payloads and no offline-detectable problem the generic ENG-89796 syntax wording must be preserved");
		response.Error.Should().Contain("NOT sent to Creatio",
			because: "the operator must know the broken body did not reach the server");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "the syntax gate must short-circuit before any remote call");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects schemas where validator params use $Resources.Strings.X binding syntax before saving to Creatio.")]
	public void PageUpdateTool_UpdatePage_Rejects_Schema_With_Resources_Strings_In_Validator_Params() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			viewModelConfig: """{"attributes":{"UsrName":{"modelConfig":{"path":"PDS.UsrName"},"validators":{"UpperCase":{"type":"usr.UpperCase","params":{"message":"$Resources.Strings.UsrUpperCaseValidator_Message"}}}}}}""",
			validators: """{"usr.UpperCase":{"validator":function(config){return function(control){return null;}},"params":[{"name":"message"}],"async":false}}""");
		PageUpdateArgs args = new("UsrTest_FormPage", body);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "update-page must reject schemas where validator params use $Resources.Strings.X — this syntax is not evaluated in validator params");
		response.Error.Should().Contain("Validation failed",
			because: "the error message must clearly communicate that client-side validation blocked the save");
		response.Error.Should().Contain("#ResourceString(",
			because: "the error message must suggest the correct #ResourceString(KeyName)# format");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "validation must fail before any remote call is made to Creatio");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage accepts a schema that correctly uses #ResourceString(KeyName)# in validator params.")]
	public void PageUpdateTool_UpdatePage_Accepts_Schema_With_Correct_ResourceString_In_Validator_Params() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns(System.Text.Json.JsonSerializer.Serialize(new { success = true }));
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			viewModelConfig: """{"attributes":{"UsrName":{"modelConfig":{"path":"PDS.UsrName"},"validators":{"UpperCase":{"type":"usr.UpperCase","params":{"message":"#ResourceString(UsrUpperCaseValidator_Message)#"}}}}}}""",
			validators: """{"usr.UpperCase":{"validator":function(config){return function(control){return null;}},"params":[{"name":"message"}],"async":false}}""");
		PageUpdateArgs args = new("UsrTest_FormPage", body);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Error.Should().NotContain("Validation failed",
			because: "#ResourceString(KeyName)# is the correct format and must not be rejected by the validator param check");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects handlers when SCHEMA_HANDLERS stops being an array literal.")]
	public void PageUpdateTool_UpdatePage_Rejects_NonArray_Handlers_Section() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			handlers: """{ request: "crt.HandleViewModelInitRequest", handler: async (request, next) => { await next?.handle(request); } }""");
		PageUpdateArgs args = new("UsrHandlerShape_FormPage", body, null, true);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "update-page must reject schemas where SCHEMA_HANDLERS is no longer an array literal");
		response.Error.Should().Contain("Validation failed")
			.And.Contain("SCHEMA_HANDLERS")
			.And.Contain("array literal",
				because: "the error should explain that the handlers section must stay an array");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "handler-shape validation must fail before any remote call is made");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects handler entries that omit the request property.")]
	public void PageUpdateTool_UpdatePage_Rejects_Handler_Entry_Without_Request() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			handlers: """[{ handler: async (request, next) => { await next?.handle(request); } }]""");
		PageUpdateArgs args = new("UsrHandlerShape_FormPage", body, null, true);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "update-page must reject handler entries that do not declare the handled request type");
		response.Error.Should().Contain("Validation failed")
			.And.Contain("'request'",
				because: "the error should identify the missing request property");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "handler-shape validation must fail before any remote call is made");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects crt.MaxLength bindings that use max instead of maxLength in params.")]
	public void PageUpdateTool_UpdatePage_Rejects_BuiltIn_MaxLength_With_Wrong_Param_Name() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			viewConfigDiff: """[{"operation":"insert","name":"UsrName","values":{"type":"crt.Input","control":"$UsrName"}}]""",
			viewModelConfig: """{"attributes":{"UsrName":{"modelConfig":{"path":"PDS.UsrName"},"validators":{"NameMaxLength":{"type":"crt.MaxLength","params":{"max":4}}}}}}""");
		PageUpdateArgs args = new("UsrTest_FormPage", body);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "crt.MaxLength expects maxLength in params, so max must be rejected before save");
		response.Error.Should().Contain("crt.MaxLength")
			.And.Contain("max")
			.And.Contain("maxLength",
				because: "the validation error should identify the wrong param and the required one");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "the validation failure must happen before any remote save call is made");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects validators declared directly on a viewConfigDiff control before saving.")]
	public void PageUpdateTool_UpdatePage_Rejects_Validators_Declared_On_ViewConfigDiff_Control() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string body = CreatePageBody(
			viewConfigDiff: """[{"operation":"insert","name":"UsrCode","values":{"type":"crt.Input","control":"$UsrCode","validators":[{"id":"usr.MaxLengthFromSysSettingValidator","params":{"settingCode":"MaxProcessLoopCount","message":"Too long"}}]}}]""",
			viewModelConfig: """{"attributes":{"UsrCode":{"modelConfig":{"path":"PDS.UsrCode"}}}}""",
			validators: """{"usr.MaxLengthFromSysSettingValidator":{"validator":function(config){return async function(control){return null;};},"params":[{"name":"settingCode"},{"name":"message"}],"async":true}}""");
		PageUpdateArgs args = new("UsrTest_FormPage", body);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "validators in viewConfigDiff are ignored by runtime and must be rejected before save");
		response.Error.Should().Contain("viewConfigDiff")
			.And.Contain("viewModelConfig/viewModelConfigDiff")
			.And.Contain("UsrCode",
				because: "the validation error should explain where validator bindings belong");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "the validation failure must happen before any remote save call is made");
	}

	[Test]
	[Description("PageUpdateTool description routes callers to the validator guide which covers both viewModelConfig and viewModelConfigDiff for validator bindings.")]
	public void PageUpdateTool_Description_Supports_Static_And_Diff_ViewModel_Config() {
		// Arrange
		System.ComponentModel.DescriptionAttribute? attribute = typeof(PageUpdateTool)
			.GetMethod(nameof(PageUpdateTool.UpdatePage))?
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.SingleOrDefault();

		// Act
		string? description = attribute?.Description;

		// Assert
		description.Should().Contain("get-guidance",
			because: "the tool contract should delegate static-vs-diff binding details to the canonical validator guidance");
	}

	[Test]
	[Description("PageSyncTool description routes callers to the validator guide which covers both viewModelConfig and viewModelConfigDiff binding variants.")]
	public void PageSyncTool_Description_Supports_Static_And_Diff_ViewModel_Config() {
		// Arrange
		System.ComponentModel.DescriptionAttribute? attribute = typeof(PageSyncTool)
			.GetMethod(nameof(PageSyncTool.SyncPages))?
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>()
			.SingleOrDefault();

		// Act
		string? description = attribute?.Description;

		// Assert
		description.Should().Contain("get-guidance",
			because: "sync-pages description must route callers to the validator guide which covers both static and diff-based viewModelConfig binding");
	}

	[Test]
	[Description("sync-pages rejects handlers when SCHEMA_HANDLERS stops being an array literal before any save attempt.")]
	public void PageSyncTool_SyncPages_Rejects_NonArray_Handlers_Section() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand updateCommand = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		MockFileSystem fileSystem = new();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, fileSystem, mobileCatalog, webCatalog, new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"local",
			[
				new PageSyncPageInput(
					"UsrHandlerShape_FormPage",
					CreatePageBody(
						handlers: """{ request: "crt.HandleViewModelInitRequest", handler: async (request, next) => { await next?.handle(request); } }"""))
			],
			true,
			false);

		// Act
		PageSyncResponse response = tool.SyncPages(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "sync-pages must reject schemas where SCHEMA_HANDLERS is no longer an array literal");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the invalid handlers section should fail client-side validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "sync-pages should include validation details for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "handler-shape validation contributes to content-ok for page bodies");
		response.Pages[0].Error.Should().Contain("SCHEMA_HANDLERS")
			.And.Contain("array literal",
				because: "the error should explain that the handlers section must stay an array");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "client-side handler validation must fail before any remote save call is made");
	}

	[Test]
	[Description("sync-pages rejects request.viewModel handler APIs and tells callers to read handler guidance before any save attempt.")]
	public void PageSyncTool_SyncPages_Rejects_Request_ViewModel_Handler_Api_With_Recovery_Hint() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand updateCommand = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		MockFileSystem fileSystem = new();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, fileSystem, mobileCatalog, webCatalog, new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"local",
			[
				new PageSyncPageInput(
					"UsrInvalidHandlerApi_FormPage",
					CreatePageBody(
						handlers: """[{ request: "crt.HandleViewModelAttributeChangeRequest", handler: async (request, next) => { const current = await request.viewModel.get("UsrParkingRequired"); await request.viewModel.set("UsrVehicleNumber", current ? "A-01" : null); return next?.handle(request); } }]"""))
			],
			true,
			false);

		// Act
		PageSyncResponse response = tool.SyncPages(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "sync-pages must reject invented request.viewModel handler APIs");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the invalid handler API should fail client-side validation");
		response.Pages[0].Error.Should().Contain("request.viewModel")
			.And.Contain("page-schema-handlers-context")
			.And.Contain("canonical clio handler examples")
			.And.Contain("request.value")
			.And.Contain("request.$context",
				because: "the error should reject the invented API and redirect the caller to the clio guidance and canonical handler patterns");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "client-side handler API validation must fail before any remote save call is made");
	}

	[Test]
	[Description("sync-pages rejects validators declared directly on a viewConfigDiff control before any save attempt.")]
	public void PageSyncTool_SyncPages_Rejects_Validators_Declared_On_ViewConfigDiff_Control() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand updateCommand = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		MockFileSystem fileSystem = new();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, fileSystem, mobileCatalog, webCatalog, new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"local",
			[
				new PageSyncPageInput(
					"UsrValidatorPlacement_FormPage",
					CreatePageBody(
						viewConfigDiff: """[{"operation":"insert","name":"UsrCode","values":{"type":"crt.Input","control":"$UsrCode","validators":[{"id":"usr.MaxLengthFromSysSettingValidator","params":{"settingCode":"MaxProcessLoopCount","message":"Too long"}}]}}]""",
						viewModelConfig: """{"attributes":{"UsrCode":{"modelConfig":{"path":"PDS.UsrCode"}}}}""",
						validators: """{"usr.MaxLengthFromSysSettingValidator":{"validator":function(config){return async function(control){return null;};},"params":[{"name":"settingCode"},{"name":"message"}],"async":true}}"""))
			],
			true,
			false);

		// Act
		PageSyncResponse response = tool.SyncPages(args).Result;

		// Assert
		response.Success.Should().BeFalse(
			because: "sync-pages must reject validators declared on the UI element before save");
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Success.Should().BeFalse(
			because: "the invalid validator placement should fail client-side validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "sync-pages should include validation details for the rejected page");
		response.Pages[0].Validation!.ContentOk.Should().BeFalse(
			because: "validator-placement validation contributes to content-ok for page bodies");
		response.Pages[0].Error.Should().Contain("viewConfigDiff")
			.And.Contain("viewModelConfig/viewModelConfigDiff")
			.And.Contain("UsrCode",
				because: "the error should explain that validators belong on the bound view-model attribute");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "client-side validator-placement validation must fail before any remote save call is made");
	}

	[Test]
	[Description("sync-pages reports a handler-shape validation failure only once when SCHEMA_HANDLERS is invalid.")]
	public void PageSyncTool_SyncPages_Does_Not_Duplicate_Handler_Validation_Error() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand updateCommand = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		MockFileSystem fileSystem = new();
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageSyncTool tool = new(commandResolver, fileSystem, mobileCatalog, webCatalog, new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageSyncArgs args = new(
			"local",
			[
				new PageSyncPageInput(
					"UsrHandlerShape_FormPage",
					CreatePageBody(
						handlers: """{ request: "crt.HandleViewModelInitRequest", handler: async (request, next) => { await next?.handle(request); } }"""))
			],
			true,
			false);

		// Act
		PageSyncResponse response = tool.SyncPages(args).Result;

		// Assert
		response.Pages.Should().ContainSingle(
			because: "one page was submitted for validation");
		response.Pages[0].Validation.Should().NotBeNull(
			because: "sync-pages should return validation details for the rejected page");
		response.Pages[0].Validation!.Errors!.Count(error =>
			error.Contains("SCHEMA_HANDLERS", StringComparison.Ordinal) &&
			error.Contains("array literal", StringComparison.Ordinal)).Should().Be(1,
			because: "the handler-shape error should be reported once even though marker-content validation already includes handler validation");
	}


	[Test]
	[Description("get-page persists a conflict-detection baseline (UId + checksum + environment identity) into meta.json when the editable schema exists")]
	public void PageGetTool_ShouldWriteBaselineIntoMetaJson_WhenEditableSchemaExists() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": [{"Checksum": "chk-001", "ModifiedOn": "2026-06-12T09:00:00"}]}""");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas("uid-1", "pkg-1")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = CreatePageBody()
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage") { EnvironmentName = "sandbox" });

		// Assert
		response.Success.Should().BeTrue(because: "the baseline capture must not affect a successful get-page");
		string metaContent = mockFs.GetFile(response.Files.MetaFile).TextContents;
		PageMetaFileModel meta = System.Text.Json.JsonSerializer.Deserialize<PageMetaFileModel>(metaContent);
		meta.Baseline.Should().NotBeNull(because: "an existing editable schema must produce a conflict-detection baseline");
		meta.Baseline.EditableSchemaExists.Should().BeTrue(because: "the editable schema was found in the design package");
		meta.Baseline.EditableSchemaUId.Should().Be("uid-1", because: "the baseline must pin the editable schema identity");
		meta.Baseline.Checksum.Should().Be("chk-001", because: "the baseline must capture the SysSchema checksum at fetch time");
		meta.Baseline.EnvironmentName.Should().Be("sandbox", because: "the baseline must record which environment it was captured against");
	}

	[Test]
	[Description("get-page records editableSchemaExists=false in the baseline when no replacing schema exists yet (willCreateReplacing)")]
	public void PageGetTool_ShouldWriteAbsentBaseline_WhenWillCreateReplacing() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => !body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("design-pkg");
		hierarchyClient.GetParentSchemas("uid-1", "design-pkg")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = CreatePageBody()
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage") { EnvironmentName = "sandbox" });

		// Assert
		response.Success.Should().BeTrue(because: "the baseline capture must not affect a successful get-page");
		PageMetaFileModel meta = System.Text.Json.JsonSerializer.Deserialize<PageMetaFileModel>(
			mockFs.GetFile(response.Files.MetaFile).TextContents);
		meta.Baseline.Should().NotBeNull(because: "absence of the editable schema is itself baseline information");
		meta.Baseline.EditableSchemaExists.Should().BeFalse(
			because: "no replacing schema exists yet, so an externally created one must be detectable later");
		meta.Baseline.Checksum.Should().BeNull(because: "a non-existent schema has no checksum");
	}

	[Test]
	[Description("get-page degrades to a meta.json without baseline when the checksum query fails, and still succeeds")]
	public void PageGetTool_ShouldOmitBaseline_WhenChecksumQueryFails() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": false}""");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas("uid-1", "pkg-1")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = CreatePageBody()
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage") { EnvironmentName = "sandbox" });

		// Assert
		response.Success.Should().BeTrue(because: "a failed checksum capture must never fail get-page (best-effort, FR-10)");
		PageMetaFileModel meta = System.Text.Json.JsonSerializer.Deserialize<PageMetaFileModel>(
			mockFs.GetFile(response.Files.MetaFile).TextContents);
		meta.Baseline.Should().BeNull(because: "without a checksum the consumer must skip the conflict check rather than compare garbage");
		meta.FetchedAt.Should().NotBeNullOrEmpty(because: "the legacy meta.json contract must stay intact");
	}

	private static PageGetCommand CreatePageGetCommand(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		ILogger logger,
		IPageDesignerHierarchyClient hierarchyClient = null) {
		return new PageGetCommand(
			applicationClient,
			serviceUrlBuilder,
			logger,
			hierarchyClient ?? new PageDesignerHierarchyClient(applicationClient, serviceUrlBuilder),
			new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			CreatePassthroughPageFileWriter(), Substitute.For<IPageLayerInspector>());
	}

	private static IPageFileWriter CreatePassthroughPageFileWriter() {
		IPageFileWriter writer = Substitute.For<IPageFileWriter>();
		writer.WritePageFiles(
				Arg.Any<PageGetResponse>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
			.Returns(callInfo => callInfo.Arg<PageGetResponse>());
		return writer;
	}

	private static (PageGetTool tool, MockFileSystem mockFs) CreatePageGetToolWithBody(string body) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas("uid-1", "pkg-1")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = body
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		return (new PageGetTool(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs))), mockFs);
	}

	private static JObject CreateMetadataResponse(
		string schemaName,
		string schemaUId,
		string packageUId,
		string packageName,
		string parentSchemaName) {
		return new JObject {
			["success"] = true,
			["rows"] = new JArray {
				new JObject {
					["Name"] = schemaName,
					["UId"] = schemaUId,
					["PackageName"] = packageName,
					["PackageUId"] = packageUId,
					["ParentSchemaName"] = parentSchemaName
				}
			}
		};
	}

	private static void SetupSchemaMetadata(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		string schemaName) {
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				schemaName,
				"test-schema-uid",
				"test-package-uid",
				"UsrTestPackage",
				"BasePage").ToString());
	}

	private static JObject CreateHierarchyResponse(params JObject[] values) {
		return new JObject {
			["success"] = true,
			["values"] = new JArray(values)
		};
	}

	private static string CreatePageBody(
		string viewConfigDiff = "[]",
		string viewModelConfig = "{}",
		string viewModelConfigDiff = "[]",
		string modelConfig = "{}",
		string modelConfigDiff = "[]",
		string deps = "[]",
		string args = "()",
		string handlers = "[]",
		string converters = "{}",
		string validators = "{}") {
		return $$"""
			define("TestPage", /**SCHEMA_DEPS*/{{deps}}/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/{{args}}/**SCHEMA_ARGS*/ {
				return {
					viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/{{viewConfigDiff}}/**SCHEMA_VIEW_CONFIG_DIFF*/,
					viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{{viewModelConfig}}/**SCHEMA_VIEW_MODEL_CONFIG*/,
					viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{{viewModelConfigDiff}}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,
					modelConfig: /**SCHEMA_MODEL_CONFIG*/{{modelConfig}}/**SCHEMA_MODEL_CONFIG*/,
					modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{{modelConfigDiff}}/**SCHEMA_MODEL_CONFIG_DIFF*/,
					handlers: /**SCHEMA_HANDLERS*/{{handlers}}/**SCHEMA_HANDLERS*/,
					converters: /**SCHEMA_CONVERTERS*/{{converters}}/**SCHEMA_CONVERTERS*/,
					validators: /**SCHEMA_VALIDATORS*/{{validators}}/**SCHEMA_VALIDATORS*/
				};
			});
			""";
	}

	[Test]
	[Category("Unit")]
	[Description("get-page writes body.js, bundle.json, meta.json and returns file paths instead of inline data")]
	public void PageGetTool_WhenCalled_WritesThreeFilesAndReturnsPaths() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas("uid-1", "pkg-1")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = CreatePageBody()
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		response.Success.Should().BeTrue(because: "page read and file write should both succeed");
		response.Bundle.Should().BeNull(because: "bundle must be omitted from MCP response when written to disk");
		response.Raw.Should().BeNull(because: "raw must be omitted from MCP response when written to disk");
		response.Files.Should().NotBeNull(because: "response should include file paths");
		response.Files.BodyFile.Should().EndWith("body.js", because: "body file must have .js extension");
		response.Files.BundleFile.Should().EndWith("bundle.json", because: "bundle file must have .json extension");
		response.Files.MetaFile.Should().EndWith("meta.json", because: "meta file must have .json extension");
		mockFs.AllFiles.Should().Contain(response.Files.BodyFile, because: "body.js must be written to disk");
		mockFs.AllFiles.Should().Contain(response.Files.BundleFile, because: "bundle.json must be written to disk");
		mockFs.AllFiles.Should().Contain(response.Files.MetaFile, because: "meta.json must be written to disk");
		mockFs.File.ReadAllText(response.Files.BodyFile).Should().NotBeNullOrWhiteSpace(
			because: "body.js must contain the raw JS body for update-page round-trips");
		string json = System.Text.Json.JsonSerializer.Serialize(response);
		json.Should().NotContain("\"bundle\":", because: "bundle must be absent from serialized MCP response");
		json.Should().NotContain("\"raw\":", because: "raw must be absent from serialized MCP response");
		json.Should().Contain("\"files\"", because: "file paths block must appear in serialized response");
	}

	internal const string PageBodyViewConfigDiffWithOperations = """
		[
			{ "operation": "insert", "name": "Field1", "parentName": "Main", "propertyName": "items", "values": { "type": "crt.Input" } },
			{ "operation": "insert", "name": "Field2", "parentName": "Main", "propertyName": "items", "values": { "type": "crt.Input" } },
			{ "operation": "merge", "name": "Main", "values": { "visible": true } },
			{ "operation": "remove", "name": "OldButton" }
		]
		""";

	[Test]
	[Category("Unit")]
	[Description("get-page with include-operations=true (the opt-in since ENG-103023 made counts the default) serializes to the pinned JSON the default used to produce, and the meta.json it writes is unchanged.")]
	public void PageGetTool_IncludeOperationsTrue_ShouldMatchPinnedJson() {
		// Arrange
		(PageGetTool tool, MockFileSystem mockFs) = CreatePageGetToolWithBody(
			CreatePageBody(viewConfigDiff: PageBodyViewConfigDiffWithOperations).ReplaceLineEndings("\n"));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage", IncludeOperations: true));

		// Assert
		response.Success.Should().BeTrue(because: "the fixture page is readable");
		McpResponseBaseline.Serialize(response.Page).Should().Be(PinnedPageWireJson,
			because: "an explicit opt-in caller receives the operation list byte-for-byte as before");
		McpResponseBaseline.Serialize(response.Editable).Should().Be(PinnedEditableWireJson,
			because: "the editable block of the MCP response stays byte-for-byte unchanged");
		System.Text.RegularExpressions.Regex.Replace(
				mockFs.File.ReadAllText(response.Files.MetaFile), "\\d{4}-\\d{2}-\\d{2}T[0-9:.]+Z", "<timestamp>")
			.Should().Be(PinnedMetaJson, because: "meta.json keeps every operation and stays byte-for-byte unchanged");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-103023: get-page without include-operations serializes exactly as include-operations=false - counts per operation type, no operation list.")]
	public void PageGetTool_DefaultResponse_ShouldMatchIncludeOperationsFalse() {
		// Arrange
		(PageGetTool tool, _) = CreatePageGetToolWithBody(
			CreatePageBody(viewConfigDiff: PageBodyViewConfigDiffWithOperations).ReplaceLineEndings("\n"));

		// Act
		PageGetResponse byDefault = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));
		PageGetResponse optedOut = tool.GetPage(new PageGetArgs("UsrMcp_FormPage", IncludeOperations: false));

		// Assert
		byDefault.Page.OwnBodySummary.ViewConfigDiffOps.Should().BeNull(
			because: "the operation list is opt-in since ENG-103023");
		McpResponseBaseline.Serialize(byDefault.Page).Should().Be(McpResponseBaseline.Serialize(optedOut.Page),
			because: "omitting include-operations is the same as passing false");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page with include-operations=false leaves viewConfigDiffOps out of the response, returns their counts by operation type, and still writes every operation to meta.json.")]
	public void PageGetTool_IncludeOperationsFalse_ShouldReturnCountsAndKeepMetaJsonFull() {
		// Arrange
		(PageGetTool tool, MockFileSystem mockFs) = CreatePageGetToolWithBody(
			CreatePageBody(viewConfigDiff: PageBodyViewConfigDiffWithOperations).ReplaceLineEndings("\n"));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage", IncludeOperations: false));

		// Assert
		response.Success.Should().BeTrue(because: "the fixture page is readable");
		response.Page.OwnBodySummary.ViewConfigDiffOps.Should().BeNull(
			because: "include-operations=false drops the operation list from the response");
		response.Page.OwnBodySummary.ViewConfigDiffOpCounts.Should().Equal(
			new Dictionary<string, int> { ["insert"] = 2, ["merge"] = 1, ["remove"] = 1 },
			because: "the counts per operation type replace the list and lose no operation");
		string pageJson = McpResponseBaseline.Serialize(response.Page);
		pageJson.Should().NotContain("\"viewConfigDiffOps\"", because: "the wire JSON must not carry the list at all");
		pageJson.Should().Be(PinnedPageWireJson.Replace(
				"\"viewConfigDiffOps\":[{\"operation\":\"insert\",\"name\":\"Field1\",\"type\":\"crt.Input\",\"parentName\":\"Main\"},{\"operation\":\"insert\",\"name\":\"Field2\",\"type\":\"crt.Input\",\"parentName\":\"Main\"},{\"operation\":\"merge\",\"name\":\"Main\"},{\"operation\":\"remove\",\"name\":\"OldButton\"}]",
				"\"viewConfigDiffOpCounts\":{\"insert\":2,\"merge\":1,\"remove\":1}"),
			because: "every other page field stays exactly as in the default response");
		System.Text.RegularExpressions.Regex.Replace(
				mockFs.File.ReadAllText(response.Files.MetaFile), "\\d{4}-\\d{2}-\\d{2}T[0-9:.]+Z", "<timestamp>")
			.Should().Be(PinnedMetaJson, because: "meta.json is written before the response is trimmed and keeps every operation");
	}

	private const string PinnedPageWireJson = """{"schemaName":"UsrMcp_FormPage","schemaUId":"uid-1","packageName":"UsrMcp","currentLeafPackageName":"UsrMcp","packageUId":"pkg-1","parentSchemaName":"BasePage","ownBodySummary":{"viewConfigDiffOperations":4,"viewModelConfigDiffOperations":0,"modelConfigDiffOperations":0,"handlerEntries":0,"bodyLength":1077,"viewConfigDiffOps":[{"operation":"insert","name":"Field1","type":"crt.Input","parentName":"Main"},{"operation":"insert","name":"Field2","type":"crt.Input","parentName":"Main"},{"operation":"merge","name":"Main"},{"operation":"remove","name":"OldButton"}],"handlerRequests":[]},"designPackageUId":"pkg-1","designPackageName":"UsrMcp_FormPage","willCreateReplacingInDesignPackage":false,"rootSchemaUId":"uid-1","schema-type":"unknown"}""";
	private const string PinnedEditableWireJson = """{"editableSchemaExists":true,"editableSchemaUId":"uid-1"}""";
	private const string PinnedMetaJson = """{"fetchedAt":"<timestamp>","page":{"schemaName":"UsrMcp_FormPage","schemaUId":"uid-1","packageName":"UsrMcp","currentLeafPackageName":"UsrMcp","packageUId":"pkg-1","parentSchemaName":"BasePage","ownBodySummary":{"viewConfigDiffOperations":4,"viewModelConfigDiffOperations":0,"modelConfigDiffOperations":0,"handlerEntries":0,"bodyLength":1077,"viewConfigDiffOps":[{"operation":"insert","name":"Field1","type":"crt.Input","parentName":"Main"},{"operation":"insert","name":"Field2","type":"crt.Input","parentName":"Main"},{"operation":"merge","name":"Main","type":null,"parentName":null},{"operation":"remove","name":"OldButton","type":null,"parentName":null}],"handlerRequests":[]},"designPackageUId":"pkg-1","designPackageName":"UsrMcp_FormPage","willCreateReplacingInDesignPackage":false,"rootSchemaUId":"uid-1","schema-type":"unknown"},"baseline":{"schemaName":"UsrMcp_FormPage","editableSchemaExists":true,"editableSchemaUId":"uid-1","capturedAt":"<timestamp>"}}""";

	[Test]
	[Category("Unit")]
	[Description("get-page places files under .clio-pages/{schema-name}/ subdirectory")]
	public void PageGetTool_WhenCalled_FilesAreUnderDotClioPagesSubdirectory() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas("uid-1", "pkg-1")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = CreatePageBody()
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		response.Files.BodyFile.Should().Contain(".clio-pages",
			because: "files must be written under .clio-pages directory");
		response.Files.BodyFile.Should().Contain("UsrMcp_FormPage",
			because: "files must be grouped under the schema name subdirectory");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page returns a plain JSON editable fallback body for a mobile page when no replacing schema exists in the design package.")]
	public void TryGetPage_WhenMobilePageHasNoEditableSchema_ReturnsPlainJsonFallbackBody() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		int selectCallIndex = 0;
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				selectCallIndex++;
				return selectCallIndex switch {
					1 => CreateMetadataResponse(
						"UsrMobile_FormPage",
						"mobile-schema-uid",
						"runtime-package-uid",
						"RuntimePkg",
						"BaseMobilePageTemplate").ToString(),
					2 => new JObject {
						["success"] = true,
						["rows"] = new JArray {
							new JObject { ["Name"] = "DesignPkg" }
						}
					}.ToString(),
					_ => new JObject {
						["success"] = true,
						["rows"] = new JArray()
					}.ToString()
				};
			});
		const string runtimeHierarchyBody = """
			{
			  "viewConfigDiff": [{"operation":"insert","name":"Marker","values":{"type":"crt.Label"}}],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("mobile-schema-uid").Returns("design-package-uid");
		hierarchyClient.GetParentSchemas("mobile-schema-uid", "design-package-uid")
			.Returns([
				new PageDesignerHierarchySchema {
					UId = "mobile-schema-uid",
					Name = "UsrMobile_FormPage",
					PackageUId = "runtime-package-uid",
					PackageName = "RuntimePkg",
					SchemaVersion = 1,
					SchemaType = 10,
					Body = runtimeHierarchyBody
				}
			]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);

		// Act
		bool result = command.TryGetPage(
			new PageGetOptions { SchemaName = "UsrMobile_FormPage" },
			out PageGetResponse response);

		// Assert
		result.Should().BeTrue(
			because: "mobile page metadata and hierarchy are valid");
		response.Page.SchemaType.Should().Be("mobile",
			because: "the schema type from the designer hierarchy should be surfaced to callers");
		response.Raw.Body.TrimStart().Should().StartWith("{",
			because: "mobile fallback editable bodies must be plain JSON, not AMD define modules");
		response.Raw.Body.Should().NotContain("define(",
			because: "AMD wrappers are invalid for mobile page bodies");
		response.Raw.Body.Should().NotContain("\"Marker\"",
			because: "when no replacing schema exists in the design package, get-page must return the empty mobile fallback, not the runtime-package hierarchy body");
		response.Raw.Body.Should().Be(
			"{\n\t\"viewConfigDiff\": [],\n\t\"viewModelConfigDiff\": [],\n\t\"modelConfigDiff\": []\n}",
			because: "BuildEmptyBody must return the canonical empty mobile JSON skeleton with the three required top-level arrays and no AMD/handlers/validators/converters sections");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page writes proxy bindings unchanged because body.js is the editable source body.")]
	public void PageGetTool_WhenBodyHasProxyBindings_WritesBodyUnchanged() {
		// Arrange
		string proxyBody = CreatePageBody(
			viewConfigDiff: """[{"operation":"insert","name":"UsrStatus","values":{"type":"crt.ComboBox","label":"$Resources.Strings.PDS_UsrStatus","control":"$UsrStatus"}}]""",
			viewModelConfigDiff: """[{"operation":"merge","values":{"UsrStatus":{"modelConfig":{"path":"PDS.UsrStatus"}}}}]""");
		(PageGetTool tool, MockFileSystem mockFs) = CreatePageGetToolWithBody(proxyBody);

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		// Assert
		response.Success.Should().BeTrue(because: "get-page should succeed even when the source body has proxy view-model attribute bindings");
		string writtenBody = mockFs.File.ReadAllText(response.Files.BodyFile);
		writtenBody.Should().Be(proxyBody,
			because: "get-page should not silently rewrite editable body.js content");
		writtenBody.Should().Contain("\"$UsrStatus\"",
			because: "callers must make any binding repairs explicitly in the page body");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page leaves body.js unchanged when it already uses canonical $PDS_* bindings.")]
	public void PageGetTool_WhenBodyHasNoProxyBindings_WritesBodyUnchanged() {
		// Arrange
		string canonicalBody = CreatePageBody(
			viewConfigDiff: """[{"operation":"insert","name":"PDS_UsrStatus","values":{"type":"crt.ComboBox","control":"$PDS_UsrStatus"}}]""",
			viewModelConfigDiff: """[{"operation":"merge","values":{"PDS_UsrStatus":{"modelConfig":{"path":"PDS.UsrStatus"}}}}]""");
		(PageGetTool tool, MockFileSystem mockFs) = CreatePageGetToolWithBody(canonicalBody);

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		// Assert
		response.Success.Should().BeTrue(because: "get-page should succeed for a body with canonical bindings");
		string writtenBody = mockFs.File.ReadAllText(response.Files.BodyFile);
		writtenBody.Should().Contain("$PDS_UsrStatus",
			because: "canonical binding must be preserved unchanged in body.js");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page wipes the schema directory before writing so stale files from prior fetches or AI-authored drafts do not leak into the fresh response")]
	public void PageGetTool_WhenSchemaDirHasStaleFiles_WipesBeforeWriting() {
		(PageGetTool tool, MockFileSystem mockFs) = CreatePageGetToolWithBody(CreatePageBody());
		string schemaDir = System.IO.Path.Combine(mockFs.Directory.GetCurrentDirectory(), ".clio-pages", "UsrMcp_FormPage");
		mockFs.Directory.CreateDirectory(schemaDir);
		string stalePath = System.IO.Path.Combine(schemaDir, "body.new.js");
		mockFs.File.WriteAllText(stalePath, "stale draft content");
		string oldBodyPath = System.IO.Path.Combine(schemaDir, "body.js");
		mockFs.File.WriteAllText(oldBodyPath, "previous session body");

		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		response.Success.Should().BeTrue();
		mockFs.File.Exists(stalePath).Should().BeFalse(
			because: "stale AI-authored files in the schema dir must not survive a fresh get-page call");
		mockFs.File.ReadAllText(oldBodyPath).Should().NotBe("previous session body",
			because: "body.js must be overwritten with the fresh fetched body");
		response.Files.FetchedAt.Should().NotBeNullOrEmpty(
			because: "get-page must report the ISO-8601 fetch timestamp so callers can detect cache staleness");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page writes a .gitignore entry under .clio-pages so the working tree stays clean by default")]
	public void PageGetTool_WhenWriting_AddsGitIgnoreEntry() {
		(PageGetTool tool, MockFileSystem mockFs) = CreatePageGetToolWithBody(CreatePageBody());

		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		response.Success.Should().BeTrue();
		string gitignorePath = System.IO.Path.Combine(mockFs.Directory.GetCurrentDirectory(), ".clio-pages", ".gitignore");
		mockFs.File.Exists(gitignorePath).Should().BeTrue(
			because: "the .clio-pages directory is ephemeral MCP state and must be git-ignored by default");
		string content = mockFs.File.ReadAllText(gitignorePath);
		content.Should().Contain("*",
			because: "the gitignore must exclude all cached page files");
	}

	[Test]
	[Category("Unit")]
	[Description("get-page returns error response when directory creation fails")]
	public void PageGetTool_WhenDirectoryCreationFails_ReturnsError() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse("UsrMcp_FormPage", "uid-1", "pkg-1", "UsrMcp", "BasePage").ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId("uid-1").Returns("pkg-1");
		hierarchyClient.GetParentSchemas("uid-1", "pkg-1")
			.Returns([new PageDesignerHierarchySchema {
				UId = "uid-1", Name = "UsrMcp_FormPage",
				PackageUId = "pkg-1", PackageName = "UsrMcp",
				SchemaVersion = 1, Body = CreatePageBody()
			}]);
		PageGetCommand command = CreatePageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient);
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		System.IO.Abstractions.IFileSystem failingFs = Substitute.For<System.IO.Abstractions.IFileSystem>();
		failingFs.Path.Combine(Arg.Any<string>(), Arg.Any<string>())
			.Returns(ci => System.IO.Path.Combine(ci.ArgAt<string>(0), ci.ArgAt<string>(1)));
		failingFs.Path.Combine(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
			.Returns(ci => System.IO.Path.Combine(ci.ArgAt<string>(0), ci.ArgAt<string>(1), ci.ArgAt<string>(2)));
		failingFs.Path.GetFullPath(Arg.Any<string>()).Returns(ci => ci.ArgAt<string>(0));
		failingFs.Directory.GetCurrentDirectory().Returns("/workspace");
		// The page tree's link check walks each path up to the output directory.
		failingFs.Path.GetDirectoryName(Arg.Any<string>())
			.Returns(ci => System.IO.Path.GetDirectoryName(ci.ArgAt<string>(0)));
		// Configure the workspace-root walk-up so it terminates: a bare IDirectoryInfo substitute
		// returns a non-null recursive substitute for .Parent, so PageOutputDirectoryResolver
		// would loop forever and exhaust memory. A single directory whose Parent is null models a
		// filesystem root and lets the resolver fall through to the current directory.
		System.IO.Abstractions.IDirectoryInfo workspaceDir = Substitute.For<System.IO.Abstractions.IDirectoryInfo>();
		workspaceDir.FullName.Returns("/workspace");
		workspaceDir.Parent.Returns((System.IO.Abstractions.IDirectoryInfo)null);
		failingFs.DirectoryInfo.New(Arg.Any<string>()).Returns(workspaceDir);
		// Nothing under the workspace exists yet, so no path of the page tree is a link.
		failingFs.FileInfo.New(Arg.Any<string>()).Returns(_ => {
			System.IO.Abstractions.IFileInfo absent = Substitute.For<System.IO.Abstractions.IFileInfo>();
			absent.LinkTarget.Returns((string)null);
			absent.Exists.Returns(false);
			return absent;
		});
		failingFs.Directory.When(d => d.CreateDirectory(Arg.Any<string>()))
			.Do(_ => throw new System.UnauthorizedAccessException("Access denied"));
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(failingFs, new MockConfinedFolderCleaner(failingFs)));

		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage"));

		response.Success.Should().BeFalse(because: "directory creation failure should produce a failed response");
		response.Error.Should().Contain("Failed to prepare output directory",
			because: "the error must explain what failed");
		response.Files.Should().BeNull(because: "no files block should be returned on failure");
	}

	[Test]
	[Category("Unit")]
	[Description("PageGetResponse with Files set serializes without bundle and raw fields")]
	public void PageGetResponse_WithFiles_SerializesOmittingBundleAndRaw() {
		PageGetResponse response = new() {
			Success = true,
			Page = new PageMetadataInfo {
				SchemaName = "UsrFoo", SchemaUId = "uid-1",
				PackageName = "UsrFoo", PackageUId = "pkg-1", ParentSchemaName = "BasePage"
			},
			Files = new PageGetFilesInfo {
				BodyFile = "/out/UsrFoo/body.js",
				BundleFile = "/out/UsrFoo/bundle.json",
				MetaFile = "/out/UsrFoo/meta.json"
			}
		};

		string json = System.Text.Json.JsonSerializer.Serialize(response);

		json.Should().NotContain("\"bundle\"", because: "bundle must be absent when null with WhenWritingNull");
		json.Should().NotContain("\"raw\"", because: "raw must be absent when null with WhenWritingNull");
		json.Should().Contain("\"files\"", because: "files block must appear in the serialized response");
		json.Should().Contain("\"bodyFile\":\"/out/UsrFoo/body.js\"", because: "body file path must be serialized");
		json.Should().Contain("\"bundleFile\":\"/out/UsrFoo/bundle.json\"", because: "bundle file path must be serialized");
		json.Should().Contain("\"metaFile\":\"/out/UsrFoo/meta.json\"", because: "meta file path must be serialized");
	}

	[Test]
	[Description("TryUpdatePage uses hierarchy[0] as editable schema when a replacing schema already lives in the design package")]
	public void TryUpdatePage_WhenReplacingExistsInDesignPackage_UpdatesThatReplacing() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "f537fd79-9bdc-43ea-a9ce-b068c29d0b22";
		const string replacingUId = "088384f8-5379-4f4c-b71a-3e86d5117909";
		const string designPackageUId = "082ea278-3ea9-4cca-96da-d5bb999b141e";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPackageUId);
		hierarchyClient.GetParentSchemas(originalUId, designPackageUId).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = replacingUId, Name = "Accounts_ListPage", PackageUId = designPackageUId, PackageName = "CrtCustomer360App_pcsejrm" },
			new() { UId = originalUId, Name = "Accounts_ListPage", PackageUId = "2ecba2bd-b810-47a5-a1b1-08c888529d6c", PackageName = "CrtCustomer360App" }
		});
		string validBody = "define(\"Accounts_ListPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject {
				["uId"] = replacingUId,
				["name"] = "Accounts_ListPage",
				["body"] = "old diff",
				["package"] = new JObject { ["uId"] = designPackageUId },
				["parent"] = new JObject { ["uId"] = originalUId }
			}
		};
		var saveResponse = new JObject { ["success"] = true };
		string lastSavePayload = null;
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				if (callIndex == 1) return metadataResponse.ToString();
				if (callIndex == 2) return getSchemaResponse.ToString();
				if (callIndex == 3) { lastSavePayload = ci.ArgAt<string>(1); return saveResponse.ToString(); }
				return new JObject { ["success"] = true }.ToString();
			});

		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		bool ok = command.TryUpdatePage(new PageUpdateOptions { SchemaName = "Accounts_ListPage", Body = validBody, DryRun = false }, out PageUpdateResponse response);

		ok.Should().BeTrue(because: "expected success; error: " + response.Error);
		response.Success.Should().BeTrue();
		hierarchyClient.Received(1).GetDesignPackageUId(originalUId);
		hierarchyClient.Received(1).GetParentSchemas(originalUId, designPackageUId);
		var savedDto = JObject.Parse(lastSavePayload);
		savedDto["uId"].ToString().Should().Be(replacingUId,
			because: "update path must target the existing replacing schema in design package");
	}

	[Test]
	[Description("TryUpdatePage creates a new replacing schema in design package when hierarchy[0] is not in design package (virtual package materialization)")]
	public void TryUpdatePage_WhenNoReplacingInDesignPackage_BuildsNewReplacingDto() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "f537fd79-9bdc-43ea-a9ce-b068c29d0b22";
		const string originalPackageUId = "2ecba2bd-b810-47a5-a1b1-08c888529d6c";
		const string virtualDesignPackageUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(virtualDesignPackageUId);
		hierarchyClient.GetParentSchemas(originalUId, virtualDesignPackageUId).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "Accounts_ListPage", PackageUId = originalPackageUId, PackageName = "CrtCustomer360App" }
		});
		string validBody = "define(\"Accounts_ListPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject {
				["uId"] = originalUId,
				["name"] = "Accounts_ListPage",
				["schemaType"] = 9,
				["schemaVersion"] = 1,
				["body"] = "original body",
				["localizableStrings"] = new JArray {
					new JObject {
						["name"] = "DefaultPageTitle",
						["values"] = new JArray { new JObject { ["cultureName"] = "en-US", ["value"] = "Page title" } }
					},
					new JObject {
						["name"] = "SaveButton",
						["values"] = new JArray { new JObject { ["cultureName"] = "en-US", ["value"] = "Save" } }
					}
				},
				["package"] = new JObject { ["uId"] = originalPackageUId, ["name"] = "CrtCustomer360App" },
				["parent"] = new JObject { ["uId"] = "b7b898d0-8c77-4953-c097-23fa6800da02", ["name"] = "ListPageV3Template" },
				["isReadOnly"] = true,
				["optionalProperties"] = new JArray()
			}
		};
		var saveResponse = new JObject { ["success"] = true };
		var noRowsResponse = new JObject { ["success"] = true, ["rows"] = new JArray() };
		string lastSavePayload = null;
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				if (callIndex == 1) return metadataResponse.ToString();
				if (callIndex == 2) return noRowsResponse.ToString();
				if (callIndex == 3) return getSchemaResponse.ToString();
				if (callIndex == 4) { lastSavePayload = ci.ArgAt<string>(1); return saveResponse.ToString(); }
				return new JObject { ["success"] = true }.ToString();
			});

		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		bool ok = command.TryUpdatePage(new PageUpdateOptions { SchemaName = "Accounts_ListPage", Body = validBody, DryRun = false }, out PageUpdateResponse response);

		ok.Should().BeTrue();
		response.Success.Should().BeTrue();
		var savedDto = JObject.Parse(lastSavePayload);
		savedDto["uId"].ToString().Should().NotBe(originalUId,
			because: "create path must issue a fresh uId so backend creates a new replacing schema");
		System.Guid.TryParse(savedDto["uId"].ToString(), out _).Should().BeTrue(
			because: "new uId must be a valid GUID generated by the client");
		savedDto["name"].ToString().Should().Be("Accounts_ListPage",
			because: "replacing schema keeps the original name so the hierarchy link matches");
		savedDto["package"]["uId"].ToString().Should().Be(virtualDesignPackageUId,
			because: "package must be the design package — backend materializes it if virtual");
		savedDto["parent"]["uId"].ToString().Should().Be(originalUId,
			because: "parent must reference the original schema so replacing inherits from it");
		savedDto["extendParent"].Value<bool>().Should().BeTrue(
			because: "replacing schemas must extend their parent for diff-based body merge");
		savedDto["localizableStrings"].Should().NotBeNull(
			because: "SaveSchema deletes schema-level strings omitted from the DTO, so new replacing schemas must carry template resources");
		savedDto["localizableStrings"].Children<JObject>().Select(item => item["name"].ToString())
			.Should().BeEquivalentTo(["DefaultPageTitle", "SaveButton"],
				because: "the designer sends inherited template localizable strings on first save");
		savedDto["body"].ToString().Should().Be(validBody,
			because: "the body passed to update-page must be written into the new replacing schema DTO");
	}

	[Test]
	[Description("TryUpdatePage materializes the parent schema caption onto a newly created replacing schema so its runtime title is not lost")]
	public void TryUpdatePage_WhenCreatingReplacing_PreservesParentCaption() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "f537fd79-9bdc-43ea-a9ce-b068c29d0b22";
		const string originalPackageUId = "2ecba2bd-b810-47a5-a1b1-08c888529d6c";
		const string virtualDesignPackageUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(virtualDesignPackageUId);
		hierarchyClient.GetParentSchemas(originalUId, virtualDesignPackageUId).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "Accounts_ListPage", PackageUId = originalPackageUId, PackageName = "CrtCustomer360App" }
		});
		string validBody = "define(\"Accounts_ListPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var parentCaption = new JArray {
			new JObject { ["cultureName"] = "en-US", ["value"] = "Accounts list" },
			new JObject { ["cultureName"] = "uk-UA", ["value"] = "Список контрагентів" }
		};
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject {
				["uId"] = originalUId,
				["name"] = "Accounts_ListPage",
				["schemaType"] = 9,
				["schemaVersion"] = 1,
				["body"] = "original body",
				["caption"] = parentCaption.DeepClone(),
				["localizableStrings"] = new JArray(),
				["package"] = new JObject { ["uId"] = originalPackageUId, ["name"] = "CrtCustomer360App" },
				["parent"] = new JObject { ["uId"] = "b7b898d0-8c77-4953-c097-23fa6800da02", ["name"] = "ListPageV3Template" },
				["isReadOnly"] = true,
				["optionalProperties"] = new JArray()
			}
		};
		var saveResponse = new JObject { ["success"] = true };
		var noRowsResponse = new JObject { ["success"] = true, ["rows"] = new JArray() };
		string lastSavePayload = null;
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				if (callIndex == 1) return metadataResponse.ToString();
				if (callIndex == 2) return noRowsResponse.ToString();
				if (callIndex == 3) return getSchemaResponse.ToString();
				if (callIndex == 4) { lastSavePayload = ci.ArgAt<string>(1); return saveResponse.ToString(); }
				return new JObject { ["success"] = true }.ToString();
			});

		// Act
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		bool ok = command.TryUpdatePage(new PageUpdateOptions { SchemaName = "Accounts_ListPage", Body = validBody, DryRun = false }, out PageUpdateResponse response);

		// Assert
		ok.Should().BeTrue(because: "the create-replacing save should succeed; error: " + response.Error);
		var savedDto = JObject.Parse(lastSavePayload);
		savedDto["extendParent"].Value<bool>().Should().BeTrue(
			because: "a create-replacing DTO must extend its parent");
		savedDto["caption"].Should().NotBeNull(
			because: "the replacing schema must carry a caption so its runtime title (e.g. a dashboard tab) is not lost");
		JToken.DeepEquals(savedDto["caption"], parentCaption).Should().BeTrue(
			because: "the parent schema caption must be materialized verbatim onto the replacing schema, mirroring the platform designer and CreateDesignSchema");
	}

	[Test]
	[Description("TryUpdatePage without hierarchy client falls back to legacy direct-update flow (backward compatibility)")]
	public void TryUpdatePage_WhenHierarchyClientOmitted_FallsBackToLegacyFlow() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		const string uid = "aaaaaaaa-bbbb-cccc-dddd-111111111111";
		string validBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var metadataResponse = new JObject { ["success"] = true, ["rows"] = new JArray { new JObject { ["UId"] = uid } } };
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = uid, ["name"] = "Test_FormPage", ["body"] = "old" }
		};
		var saveResponse = new JObject { ["success"] = true };
		int callIndex = 0;
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				return callIndex switch {
					1 => metadataResponse.ToString(),
					2 => getSchemaResponse.ToString(),
					_ => saveResponse.ToString()
				};
			});

		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		bool ok = command.TryUpdatePage(new PageUpdateOptions { SchemaName = "Test_FormPage", Body = validBody, DryRun = false }, out PageUpdateResponse response);

		ok.Should().BeTrue();
		response.Success.Should().BeTrue();
	}

	[Test]
	[Description("PageBundleBuilder.ExtractContainers flattens viewConfig into a list that AI callers can use as parentName source")]
	public void PageBundleBuilder_Containers_Flattens_ViewConfig_Tree() {
		var parser = Substitute.For<IPageSchemaBodyParser>();
		parser.Parse(Arg.Any<string>()).Returns(new PageParsedSchemaBody {
			ViewConfigDiff = new Newtonsoft.Json.Linq.JArray {
				new Newtonsoft.Json.Linq.JObject {
					["operation"] = "insert",
					["name"] = "RootContainer",
					["values"] = new Newtonsoft.Json.Linq.JObject {
						["type"] = "crt.FlexContainer",
						["items"] = new Newtonsoft.Json.Linq.JArray {
							new Newtonsoft.Json.Linq.JObject {
								["name"] = "NestedContainer",
								["type"] = "crt.Grid",
								["items"] = new Newtonsoft.Json.Linq.JArray {
									new Newtonsoft.Json.Linq.JObject {
										["name"] = "LeafButton",
										["type"] = "crt.Button"
									}
								}
							}
						}
					}
				}
			}
		});
		// The real client-faithful applier resolves the parser's ViewConfigDiff into the container tree under test.
		var builder = new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier());
		var parts = new List<PageSchemaBundlePart> {
			new(
				new PageDesignerHierarchySchema { UId = "u", Name = "TestPage", PackageUId = "p", Body = "x" },
				parser.Parse("x"))
		};

		PageBundleInfo bundle = builder.Build(parts);

		bundle.Containers.Should().HaveCount(2,
			because: "extractor must collect both the root container and the nested container (leaf button has no items array so is skipped)");
		bundle.Containers[0].Name.Should().Be("RootContainer");
		bundle.Containers[0].Type.Should().Be("crt.FlexContainer");
		bundle.Containers[0].ChildCount.Should().Be(1,
			because: "RootContainer holds one nested container");
		bundle.Containers[0].Path.Should().Be("RootContainer");
		bundle.Containers[1].Name.Should().Be("NestedContainer");
		bundle.Containers[1].ChildCount.Should().Be(1,
			because: "NestedContainer holds one leaf button (buttons are counted as children even though they don't appear as containers themselves)");
		bundle.Containers[1].Path.Should().Be("RootContainer/NestedContainer",
			because: "path must expose the ancestry chain so AI can disambiguate when same name appears in multiple branches");
	}

	[Test]
	[Description("BuildSaveErrorMessage appends an actionable hint for the 'Object vs Array' server error that typically happens when resending the full raw.body")]
	public void PageUpdateCommand_Should_Append_Hint_For_Object_Vs_Array_Error() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
		const string designPkg = "11111111-2222-3333-4444-555555555555";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPkg);
		hierarchyClient.GetParentSchemas(originalUId, designPkg).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "Test_FormPage", PackageUId = designPkg, PackageName = "DesignPkg" }
		});
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = originalUId, ["name"] = "Test_FormPage", ["body"] = "x", ["package"] = new JObject { ["uId"] = designPkg } }
		};
		var saveError = new JObject {
			["success"] = false,
			["errorInfo"] = new JObject {
				["message"] = "The requested operation requires an element of type 'Object', but the target element has type 'Array'."
			}
		};
		int callIndex = 0;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				return callIndex switch {
					1 => metadataResponse.ToString(),
					2 => getSchemaResponse.ToString(),
					_ => saveError.ToString()
				};
			});
		string validBody = "define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		bool ok = command.TryUpdatePage(new PageUpdateOptions { SchemaName = "Test_FormPage", Body = validBody, DryRun = false }, out PageUpdateResponse response);

		ok.Should().BeFalse();
		response.Error.Should().Contain("Object", "original server error must be preserved");
		response.Error.Should().Contain("hint:", "hint annotation must be appended");
		response.Error.Should().Contain("re-sending the full get-page body verbatim",
			"hint must explain the likely cause");
		response.Error.Should().Contain("page-modification",
			"hint must point back to the canonical guide resource");
	}

	[Test]
	[Description("PageGetCommand.BuildOwnBodySummary exposes operation counts so AI can detect when raw.body is not safe to resend")]
	public void PageGetCommand_Should_Populate_OwnBodySummary_On_Response() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		var bodyParser = Substitute.For<IPageSchemaBodyParser>();
		var bundleBuilder = Substitute.For<IPageBundleBuilder>();
		const string schemaUId = "c787571c-c8ca-4c9b-b05b-7ccbe0271a76";
		const string packageUId = "51a0fc55-ce4f-a533-0340-b70a0c04b905";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(schemaUId).Returns(packageUId);
		var hierarchySchema = new PageDesignerHierarchySchema {
			UId = schemaUId,
			Name = "Leads_ListPage",
			PackageUId = packageUId,
			PackageName = "CrtLead",
			Body = new string('x', 14000)
		};
		hierarchyClient.GetParentSchemas(schemaUId, packageUId).Returns(new List<PageDesignerHierarchySchema> { hierarchySchema });
		bodyParser.Parse(Arg.Any<string>()).Returns(new PageParsedSchemaBody {
			ViewConfigDiff = new Newtonsoft.Json.Linq.JArray { new Newtonsoft.Json.Linq.JObject(), new Newtonsoft.Json.Linq.JObject(), new Newtonsoft.Json.Linq.JObject() },
			ViewModelConfigDiff = new Newtonsoft.Json.Linq.JArray { new Newtonsoft.Json.Linq.JObject() },
			ModelConfigDiff = new Newtonsoft.Json.Linq.JArray(),
			Handlers = "[{request:'a',handler:()=>{}},{request:'b',handler:()=>{}}]"
		});
		bundleBuilder.Build(Arg.Any<IReadOnlyList<PageSchemaBundlePart>>()).Returns(new PageBundleInfo());
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = schemaUId, ["Name"] = "Leads_ListPage", ["PackageName"] = "CrtLead", ["PackageUId"] = packageUId, ["ParentSchemaName"] = "ListPageV3Template" } }
		};
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(metadataResponse.ToString());
		var command = new PageGetCommand(applicationClient, serviceUrlBuilder, logger, hierarchyClient, bodyParser, bundleBuilder, CreatePassthroughPageFileWriter(), Substitute.For<IPageLayerInspector>());

		bool ok = command.TryGetPage(new PageGetOptions { SchemaName = "Leads_ListPage" }, out PageGetResponse response);

		ok.Should().BeTrue();
		response.Page.OwnBodySummary.Should().NotBeNull(
			because: "every successful get-page response must include the own body summary so AI can decide whether raw.body is safe to resend");
		response.Page.OwnBodySummary.BodyLength.Should().Be(14000);
		response.Page.OwnBodySummary.ViewConfigDiffOperations.Should().Be(3,
			because: "viewConfigDiff operation count must match the parsed JArray length");
		response.Page.OwnBodySummary.ViewModelConfigDiffOperations.Should().Be(1);
		response.Page.OwnBodySummary.ModelConfigDiffOperations.Should().Be(0);
		response.Page.OwnBodySummary.HandlerEntries.Should().Be(2,
			because: "handler entries are counted by top-level object literals in the handlers marker block");
	}

	[Test]
	[Description("PageBodyMerger.Merge concatenates viewConfigDiff entries, replaces on an (operation, name) collision (incoming wins), and preserves other sections")]
	public void PageBodyMerger_Should_Merge_ViewConfigDiff_And_Handlers() {
		string currentBody = "define(\"P\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"RefreshButton\",\"values\":{\"size\":\"large\"}},{\"operation\":\"insert\",\"name\":\"Existing\",\"values\":{\"type\":\"crt.Input\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[{request:\"crt.KeepMeRequest\",handler:()=>null}]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		string incomingBody = "define(\"P\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"TestButton\",\"values\":{\"type\":\"crt.Button\",\"caption\":\"Test\"},\"parentName\":\"ActionButtonsContainer\"},{\"operation\":\"merge\",\"name\":\"RefreshButton\",\"values\":{\"size\":\"small\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[{request:\"usr.TestRequest\",handler:async(r)=>{alert(\"hi\");return r.next?.handle(r);}}]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("\"name\": \"Existing\"", because: "existing entries without collisions are preserved");
		merged.Should().Contain("\"name\": \"TestButton\"", because: "new entries are appended");
		merged.Should().Contain("\"size\": \"small\"", because: "incoming wins when operation AND name both collide (both entries are a merge on RefreshButton, so it gets size:small)");
		merged.Should().NotContain("\"size\": \"large\"", because: "the colliding entry is superseded");
		merged.Should().Contain("crt.KeepMeRequest", because: "existing handlers without request collision are preserved");
		merged.Should().Contain("usr.TestRequest", because: "new handlers are appended");
	}

	[Test]
	[Description("update-page: a save with nothing to report leaves response.Warnings NULL, so the envelope omits the field rather than emitting an empty array")]
	public void TryUpdatePage_Should_LeaveWarningsNull_WhenNothingToReport() {
		// Arrange - a body no detector has anything to say about: one insert, one name, no pairs, and a
		// current body that introduces nothing to downgrade. CombineWarnings must therefore collapse
		// three empty sources to null, NOT to an empty list: PageUpdateResponse.Warnings is serialized
		// with null-omission on both Newtonsoft and STJ, so returning [] would ship "warnings":[] on
		// every clean save. Nothing else pins that, and flipping the return would keep every other test
		// green while the envelope silently gained a field.
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(CreateMetadataResponse(
				"UsrCleanSave_FormPage", "clean-schema-uid", "clean-package-uid", "UsrCleanPackage", "BasePage").ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["body"] = CreatePageBody("""[{ "operation": "merge", "name": "UsrUntouched", "values": { "visible": true } }]"""),
					["localizableStrings"] = new JArray()
				}
			}.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true }.ToString());
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("ResetScriptCache")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(string.Empty);
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = new() {
			SchemaName = "UsrCleanSave_FormPage",
			Body = CreatePageBody("""[{ "operation": "insert", "name": "UsrSolo", "values": { "type": "crt.Input" } }]"""),
			DryRun = false
		};

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the body is clean, so the save succeeds");
		response.Warnings.Should().BeNull(
			because: "CombineWarnings must return null rather than an empty list when every source is empty - the envelope omits the field only when it is null, and an empty array would appear on every clean save");
	}

	[Test]
	[Description("update-page append: the #1132 AC4 superseded-drop warning reaches response.Warnings through the real save path, for web and mobile")]
	public void TryUpdatePage_AppendMode_Should_SurfaceSupersededDropWarning_WhenCurrentBodyCarriesOneIdentityTwice(
		[Values(PageSchemaType.Web, PageSchemaType.Mobile)] PageSchemaType kind) {
		// Arrange - the current body carries `merge UsrDup` TWICE with DISJOINT keys, and the incoming
		// fragment supersedes that identity. The merger replaces the first occurrence and must DROP the
		// later one, taking its `b` key with it - the one loss #1132 AC4 requires be reported rather than
		// applied silently. Without this test, removing mergeWarnings from the CombineWarnings call in
		// TryUpdatePage would leave every other test green.
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "86416224-550a-4087-87d9-d4ebc9aa69c8";
		const string designPkg = "520a3697-4d73-c598-38d4-a7501f8c8e9b";
		const string schemaName = "UsrSupersededDrop_FormPage";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPkg);
		hierarchyClient.GetParentSchemas(originalUId, designPkg).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = schemaName, PackageUId = designPkg, PackageName = "UsrSupersededDropPackage" }
		});
		const string duplicatedDiff =
			"[{\"operation\":\"merge\",\"name\":\"UsrDup\",\"values\":{\"a\":1}}," +
			"{\"operation\":\"merge\",\"name\":\"UsrDup\",\"values\":{\"b\":2}}]";
		const string supersedingDiff =
			"[{\"operation\":\"merge\",\"name\":\"UsrDup\",\"values\":{\"a\":99}}]";
		string currentBody = kind == PageSchemaType.Mobile
			? "{ \"viewConfigDiff\": " + duplicatedDiff + ", \"viewModelConfigDiff\": [], \"modelConfigDiff\": [] }"
			: "define(\"" + schemaName + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			  "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/" + duplicatedDiff + "/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			  "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			  "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			  "handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			  "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			  "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		string incomingFragment = kind == PageSchemaType.Mobile
			? "{ \"viewConfigDiff\": " + supersedingDiff + " }"
			: "/**SCHEMA_VIEW_CONFIG_DIFF*/" + supersedingDiff + "/**SCHEMA_VIEW_CONFIG_DIFF*/";
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = originalUId, ["name"] = schemaName, ["body"] = currentBody, ["package"] = new JObject { ["uId"] = designPkg } }
		};
		var saveResponse = new JObject { ["success"] = true };
		int callIndex = 0;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				return callIndex switch {
					1 => metadataResponse.ToString(),
					2 => getSchemaResponse.ToString(),
					_ => saveResponse.ToString()
				};
			});
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		// Act
		bool ok = command.TryUpdatePage(new PageUpdateOptions {
			SchemaName = schemaName,
			Body = incomingFragment,
			Mode = "append",
			DryRun = false
		}, out PageUpdateResponse response);

		// Assert
		ok.Should().BeTrue(
			because: $"the drop is advisory and must not block the save - refusing the write would leave the caller with no way to append at all ({kind})");
		response.Success.Should().BeTrue(because: $"the schema was saved ({kind}). Error: {response.Error}");
		response.Warnings.Should().NotBeNull(
			because: $"the merger reported a drop, so CombineWarnings must have materialized a list rather than leaving it null ({kind})");
		response.Warnings.Should().ContainSingle(w => w.Contains("UsrDup") && w.Contains("carried more than one"),
			because: $"the later 'merge UsrDup' entry was dropped and its disjoint 'b' key went with it - #1132 AC4 requires that be reported through the save response, once per identity ({kind})");
		response.Warnings.Should().Contain(w => w.Contains("get-page"),
			because: $"the caller cannot see the body they just overwrote, so the warning has to tell them how to recover it ({kind})");
	}

	[Test]
	[Description("update-page append mode permits bodies that omit sections — missing markers are not treated as validation failures because the current schema body supplies those sections")]
	public void TryUpdatePage_AppendMode_Should_Allow_Body_With_Missing_Markers() {
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "86416224-550a-4087-87d9-d4ebc9aa69c8";
		const string designPkg = "520a3697-4d73-c598-38d4-a7501f8c8e9b";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPkg);
		hierarchyClient.GetParentSchemas(originalUId, designPkg).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "Opportunities_ListPage", PackageUId = designPkg, PackageName = "CrtWaterfallPipelineInLeadOppMgmt" }
		});
		string currentBody = "define(\"Opportunities_ListPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"Existing\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/, viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = originalUId, ["name"] = "Opportunities_ListPage", ["body"] = currentBody, ["package"] = new JObject { ["uId"] = designPkg } }
		};
		var saveResponse = new JObject { ["success"] = true };
		int callIndex = 0;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				return callIndex switch {
					1 => metadataResponse.ToString(),
					2 => getSchemaResponse.ToString(),
					_ => saveResponse.ToString()
				};
			});
		string incomingFragment = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"TestButton\",\"values\":{\"type\":\"crt.Button\",\"caption\":\"Test\"},\"parentName\":\"ActionButtonsContainer\",\"propertyName\":\"items\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/ /**SCHEMA_HANDLERS*/[{request:\"usr.TestRequest\",handler:()=>alert(\"Test\")}]/**SCHEMA_HANDLERS*/";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		bool ok = command.TryUpdatePage(new PageUpdateOptions {
			SchemaName = "Opportunities_ListPage",
			Body = incomingFragment,
			Mode = "append",
			DryRun = false
		}, out PageUpdateResponse response);

		ok.Should().BeTrue(because: "append mode should accept bodies with only the sections that change");
		response.Error.Should().BeNull();
		response.Success.Should().BeTrue();
	}

	[Test]
	[Description("update-page append dry-run rejects a custom validator binding that remains unresolved after merging, before any save request")]
	public void TryUpdatePage_AppendDryRun_Should_Reject_Unresolved_CustomValidator_Before_Save() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "86416224-550a-4087-87d9-d4ebc9aa69c8";
		const string designPkg = "520a3697-4d73-c598-38d4-a7501f8c8e9b";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(call => "http://test" + call.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPkg);
		hierarchyClient.GetParentSchemas(originalUId, designPkg).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "UsrValidator_FormPage", PackageUId = designPkg, PackageName = "UsrValidator" }
		});
		string currentBody = "define(\"UsrValidator_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = originalUId, ["name"] = "UsrValidator_FormPage", ["body"] = currentBody, ["package"] = new JObject { ["uId"] = designPkg } }
		};
		bool saveAttempted = false;
		int callIndex = 0;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				callIndex++;
				if (callIndex == 1) return metadataResponse.ToString();
				if (callIndex == 2) return getSchemaResponse.ToString();
				saveAttempted = true;
				return new JObject { ["success"] = true }.ToString();
			});
		string incomingBody = "/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{\"UsrName\":{\"validators\":{\"Probe\":{\"type\":\"usr.Missing\"}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		// Act
		bool ok = command.TryUpdatePage(new PageUpdateOptions {
			SchemaName = "UsrValidator_FormPage",
			Body = incomingBody,
			Mode = "append",
			DryRun = true
		}, out PageUpdateResponse response);

		// Assert
		ok.Should().BeFalse(because: "dry-run must validate the same final merged body that a real append would save");
		response.ContentValidationFailure.Should().BeTrue(because: "an unresolved custom validator is a skippable content-rule failure");
		response.Error.Should().Contain("usr.Missing", because: "the failure must identify the unresolved validator type");
		saveAttempted.Should().BeFalse(because: "dry-run must never send a SaveSchema request");
	}

	[Test]
	[Description("update-page append: a valid diff-form incoming fragment against a full-config CURRENT server body fails through the public TryUpdatePage path with the server-side message, without the misdirecting 'Append merge failed'/'marker pairs' wrapper text (ENG-94422)")]
	public void TryUpdatePage_AppendMode_Should_ReportServerSideMessage_WhenCurrentBodyIsFullConfig() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "86416224-550a-4087-87d9-d4ebc9aa69c8";
		const string designPkg = "520a3697-4d73-c598-38d4-a7501f8c8e9b";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPkg);
		hierarchyClient.GetParentSchemas(originalUId, designPkg).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "UsrFcp_FormPage", PackageUId = designPkg, PackageName = "UsrFcp" }
		});
		// A full-config (generated) FormPage current body: carries the SCHEMA_VIEW_MODEL_CONFIG / SCHEMA_MODEL_CONFIG
		// full markers instead of the *_DIFF markers — exactly what create-app-section produces.
		string currentBody = "define(\"UsrFcp_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"modelConfig: /**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ }; });";
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = originalUId, ["name"] = "UsrFcp_FormPage", ["body"] = currentBody, ["package"] = new JObject { ["uId"] = designPkg } }
		};
		var saveResponse = new JObject { ["success"] = true };
		int callIndex = 0;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				return callIndex switch {
					1 => metadataResponse.ToString(),
					2 => getSchemaResponse.ToString(),
					_ => saveResponse.ToString()
				};
			});
		// Incoming fragment is valid diff form — the caller did nothing wrong; the blocker is the server body.
		string incomingFragment = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"TestButton\",\"values\":{\"type\":\"crt.Button\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		// Act
		bool ok = command.TryUpdatePage(new PageUpdateOptions {
			SchemaName = "UsrFcp_FormPage",
			Body = incomingFragment,
			Mode = "append",
			DryRun = false
		}, out PageUpdateResponse response);

		// Assert
		ok.Should().BeFalse(because: "append cannot merge into a full-config server body, so the save must not proceed");
		response.Success.Should().BeFalse(because: "the response must report the rejection");
		response.Error.Should().StartWith(PageBodyMerger.WebCurrentFullConfigNotSupportedMessage,
			because: "the caller must see the server-side message verbatim (it names the server body and points at replace mode), not a body they authored correctly (ENG-94422)");
		response.Error.Should().NotContain("Append merge failed:",
			because: "the redundant 'Append merge failed:' prefix is dropped for a full-config rejection whose message is already a complete sentence (ENG-94422)");
		response.Error.Should().NotContain("must contain valid marker pairs",
			because: "the generic marker-pairs hint misdirects for a full-config body, which HAS valid markers and is simply the wrong form (ENG-94422)");
	}

	[Test]
	[Description("update-page append: a genuine (non-full-config) marker-shape merge failure still surfaces the generic 'Append merge failed'/'marker pairs' wrapper through the public TryUpdatePage path — proving the exception-type classification keeps the negative branch for a plain InvalidOperationException (ENG-94422)")]
	public void TryUpdatePage_AppendMode_Should_KeepMarkerPairsWrapper_WhenMergeFailsForNonFullConfigReason() {
		// Arrange
		var applicationClient = Substitute.For<IApplicationClient>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		var logger = Substitute.For<ILogger>();
		var hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		const string originalUId = "86416224-550a-4087-87d9-d4ebc9aa69c8";
		const string designPkg = "520a3697-4d73-c598-38d4-a7501f8c8e9b";
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(ci => "http://test" + ci.ArgAt<string>(0));
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		hierarchyClient.GetDesignPackageUId(originalUId).Returns(designPkg);
		hierarchyClient.GetParentSchemas(originalUId, designPkg).Returns(new List<PageDesignerHierarchySchema> {
			new() { UId = originalUId, Name = "UsrFcp_FormPage", PackageUId = designPkg, PackageName = "UsrFcp" }
		});
		// A diff-form (NOT full-config) current web body whose SCHEMA_VIEW_CONFIG_DIFF section holds malformed
		// JSON: it clears the full-config gate but makes the merge throw a plain InvalidOperationException at
		// ReadJsonArray — the genuine marker-shape failure that must keep the generic wrapper + marker-pairs hint.
		string currentBody = "define(\"UsrFcp_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[not valid json/**SCHEMA_VIEW_CONFIG_DIFF*/ }; });";
		var getSchemaResponse = new JObject {
			["success"] = true,
			["schema"] = new JObject { ["uId"] = originalUId, ["name"] = "UsrFcp_FormPage", ["body"] = currentBody, ["package"] = new JObject { ["uId"] = designPkg } }
		};
		var metadataResponse = new JObject {
			["success"] = true,
			["rows"] = new JArray { new JObject { ["UId"] = originalUId } }
		};
		var saveResponse = new JObject { ["success"] = true };
		int callIndex = 0;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ci => {
				callIndex++;
				return callIndex switch {
					1 => metadataResponse.ToString(),
					2 => getSchemaResponse.ToString(),
					_ => saveResponse.ToString()
				};
			});
		// Incoming fragment is valid diff form — the caller did nothing wrong; the merge fails on the current body's shape.
		string incomingFragment = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"TestButton\",\"values\":{\"type\":\"crt.Button\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/";
		var command = new PageUpdateCommand(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient, viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());

		// Act
		bool ok = command.TryUpdatePage(new PageUpdateOptions {
			SchemaName = "UsrFcp_FormPage",
			Body = incomingFragment,
			Mode = "append",
			DryRun = false
		}, out PageUpdateResponse response);

		// Assert
		ok.Should().BeFalse(because: "a marker-shape merge failure must still abort the save");
		response.Success.Should().BeFalse(because: "the response must report the rejection");
		response.Error.Should().StartWith("Append merge failed:",
			because: "a plain InvalidOperationException (not a FullConfigAppendNotSupportedException) must keep the generic 'Append merge failed:' prefix — this is the else branch the exception-type classification protects (ENG-94422)");
		response.Error.Should().Contain("must contain valid marker pairs",
			because: "the generic marker-pairs hint is correct for a genuine marker-shape failure and must NOT be suppressed for the non-full-config branch (ENG-94422)");
	}

	[Test]
	[Description("PageBodyMerger handlers dedupe: when incoming declares the same request as current, incoming wins")]
	public void PageBodyMerger_Should_Dedupe_Handlers_By_Request() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[{request:\"usr.X\",handler:()=>{return 'old';}}]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[{request:\"usr.X\",handler:()=>{return 'new';}}]/**SCHEMA_HANDLERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("'new'", because: "incoming handler wins when request string matches");
		merged.Should().NotContain("'old'", because: "old handler with the same request is dropped");
	}

	[Test]
	[Description("PageBodyMerger converters merge: new converter keys from incoming are appended to existing converters")]
	public void PageBodyMerger_Should_Merge_Converters_By_Key() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.ToUpperCase\":function(value){return value.toUpperCase();}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.ToCurrency\":function(value){return '$'+value;}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.ToUpperCase", because: "existing converter without key collision must be preserved");
		merged.Should().Contain("usr.ToCurrency", because: "new converter from incoming must be added");
		merged.Should().Contain("value.toUpperCase()", because: "existing converter body must remain intact");
		merged.Should().Contain("'$'+value", because: "incoming converter body must be present in the result");
	}

	[Test]
	[Description("PageBodyMerger converters dedupe: when incoming declares the same key as current, incoming wins")]
	public void PageBodyMerger_Should_Dedupe_Converters_By_Key() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.ToUpperCase\":function(value){return value.toUpperCase();},\"usr.Keep\":function(v){return v;}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.ToUpperCase\":function(value){return value.toUpperCase().trim();}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("value.toUpperCase().trim()", because: "incoming converter wins when key collides");
		merged.Should().NotContain("value.toUpperCase();}", because: "old converter with the same key must be dropped");
		merged.Should().Contain("usr.Keep", because: "non-colliding existing converter must be preserved");
	}

	[Test]
	[Description("PageBodyMerger converters: empty current converters are replaced entirely by incoming")]
	public void PageBodyMerger_Should_Replace_Empty_Converters_With_Incoming() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.ToUpperCase\":function(value){return value?.toUpperCase()??'';}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.ToUpperCase", because: "incoming converter should appear when current is empty");
		merged.Should().Contain("value?.toUpperCase()??''", because: "incoming converter body should be preserved verbatim");
	}

	[Test]
	[Description("PageBodyMerger converters: incoming body with no SCHEMA_CONVERTERS marker leaves existing converters intact")]
	public void PageBodyMerger_Should_Preserve_Converters_When_Incoming_Has_No_Converters_Section() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.ToUpperCase\":function(value){return value.toUpperCase();}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		// Incoming body intentionally omits the SCHEMA_CONVERTERS marker entirely.
		// GH-1839: an all-empty fragment is rejected, so the fragment carries one unrelated modelConfigDiff entry.
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"usrKeep\":true}}]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.ToUpperCase", because: "existing converter must survive when incoming body has no SCHEMA_CONVERTERS section");
		merged.Should().Contain("value.toUpperCase()", because: "existing converter body must remain verbatim when incoming omits the section");
	}

	[Test]
	[Description("PageBodyMerger converters: incoming empty {} leaves existing converters intact")]
	public void PageBodyMerger_Should_Preserve_Converters_When_Incoming_Converters_Are_Empty() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.FormatDate\":function(value){return new Date(value).toLocaleDateString();}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		// GH-1839: an all-empty fragment is rejected, so the fragment carries one unrelated modelConfigDiff entry.
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"usrKeep\":true}}]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.FormatDate", because: "existing converter must survive when incoming carries an empty converter section");
		merged.Should().Contain("toLocaleDateString()", because: "existing converter body must remain verbatim when incoming is empty");
	}

	[Test]
	[Description("PageBodyMerger converters: async arrow function with await, template literal, and regex survives the merge unchanged")]
	public void PageBodyMerger_Should_Preserve_Async_Arrow_Converter_Body() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.FormatPhoneNumber\": async (value) => {" +
			"  if (!value) return \"\";" +
			"  const svc = new sdk.SysSettingsService();" +
			"  const setting = await svc.getByCode(\"UsrEnablePhoneFormatting\");" +
			"  if (!Boolean(setting?.value)) return value;" +
			"  const digits = String(value).replace(/\\D/g, \"\");" +
			"  if (digits.length !== 11) return value;" +
			"  return `+${digits.slice(0, 1)} (${digits.slice(1, 4)}) ${digits.slice(4, 7)}-${digits.slice(7, 9)}-${digits.slice(9, 11)}`;" +
			"}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.FormatPhoneNumber",
			because: "async converter key must survive the merge");
		merged.Should().Contain("await svc.getByCode",
			because: "await expression inside the converter value must be preserved verbatim");
		merged.Should().Contain("digits.slice(1, 4)",
			because: "template literal interpolation content must not be truncated by the depth-tracking parser");
		merged.Should().Contain("replace(/\\D/g",
			because: "regex literal inside the converter body must be preserved verbatim");
	}

	[Test]
	[Description("PageBodyMerger converters: converter value with multiple nested brace pairs is kept intact after merge")]
	public void PageBodyMerger_Should_Preserve_Converter_With_Nested_Braces() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{" +
			"\"usr.FormatScore\": function(value) {" +
			"  if (!value) { return \"\"; }" +
			"  if (value >= 90) { return \"Excellent\"; }" +
			"  return \"Poor\";" +
			"}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.NewConv\": function(v){return v;}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.FormatScore",
			because: "existing converter with nested braces must survive the merge");
		merged.Should().Contain("return \"Excellent\"",
			because: "inner brace content must not be truncated by the depth-tracking entry parser");
		merged.Should().Contain("usr.NewConv",
			because: "new incoming converter must be appended");
	}

	[Test]
	[Description("PageBodyMerger converters: curly braces and commas inside string literals do not confuse the entry splitter")]
	public void PageBodyMerger_Should_Not_Split_On_Structural_Chars_Inside_Strings() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{" +
			"\"usr.A\": function(v){ return v + \" {hello, world}\"; }," +
			"\"usr.B\": function(v){ return \"{x,y}\"; }" +
			"}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.C\": function(v){return v;}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.A",
			because: "converter whose value contains string literals with braces and commas must survive as a complete entry");
		merged.Should().Contain("{hello, world}",
			because: "string content with structural characters must be preserved verbatim");
		merged.Should().Contain("usr.B",
			because: "second existing converter following a string-containing entry must also be preserved");
		merged.Should().Contain("{x,y}",
			because: "string content of second converter must be preserved verbatim");
		merged.Should().Contain("usr.C",
			because: "new incoming converter must be appended");
	}

	[Test]
	[Description("PageBodyMerger converters: single-quoted converter keys are parsed and merged correctly")]
	public void PageBodyMerger_Should_Handle_Single_Quoted_Converter_Keys() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{'usr.OldConverter': function(v){return v;}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{'usr.NewConverter': function(v){return v + '!';}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.OldConverter",
			because: "existing single-quoted key converter must survive merge");
		merged.Should().Contain("usr.NewConverter",
			because: "incoming single-quoted key converter must be added");
	}

	[Test]
	[Description("PageBodyMerger converters: single-quoted key incoming overwrites same-named single-quoted key in current")]
	public void PageBodyMerger_Should_Overwrite_Single_Quoted_Key_On_Name_Clash() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{'usr.Format': function(v){return 'old';}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{'usr.Format': function(v){return 'new';}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("'usr.Format': function(v){return 'new';}",
			because: "incoming converter entry must replace the current one with the same key");
		merged.Should().NotContain("return 'old'",
			because: "overwritten converter body must not appear in the merged result");
	}

	[Test]
	[Description("PageBodyMerger converters: double-quoted current key and single-quoted incoming key with the same name deduplicate correctly")]
	public void PageBodyMerger_Should_Deduplicate_Cross_Quote_Key_Clash() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.Format\": function(v){return 'old';}}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{'usr.Format': function(v){return 'new';}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("'usr.Format': function(v){return 'new';}",
			because: "incoming single-quoted entry must win over the existing double-quoted entry with the same key");
		merged.Should().NotContain("return 'old'",
			because: "the double-quoted current entry must be removed — it refers to the same logical key");
	}

	[Test]
	[Description("PageBodyMerger converters: second entry is not absorbed when first entry value contains nested brackets")]
	public void PageBodyMerger_Should_Not_Absorb_Next_Entry_After_Nested_Brackets() {
		// Regression guard: balanced nested brackets in a value must not prevent the
		// top-level comma from splitting the next entry.
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{" +
			"\"usr.A\": function(v){return {x: v};}," +
			"\"usr.B\": function(v){return v;}" +
			"}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.C\": function(v){return v;}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.A",
			because: "first entry with a nested-object value must be preserved");
		merged.Should().Contain("usr.B",
			because: "second entry must not be absorbed into the first entry's value when the preceding value contains nested brackets");
		merged.Should().Contain("usr.C",
			because: "incoming entry must be appended");
	}

	[Test]
	[Description("PageBodyMerger converters: quoted entry following an unquoted ES6 method-shorthand entry is not corrupted")]
	public void PageBodyMerger_Should_Not_Corrupt_Quoted_Entry_After_Unquoted_Key() {
		// Regression guard: an unquoted key whose value contains a string literal (e.g. return "x")
		// must not cause the parser to misidentify that string as the next key. Without the fix,
		// ParseConverterEntries would treat "fallback" as a key and corrupt the subsequent "usr.A" entry.
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{" +
			"toDisplayValue(v) { return \"fallback\"; }," +
			"\"usr.A\": function(v){return v;}" +
			"}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{\"usr.B\": function(v){return v;}}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("usr.A",
			because: "the quoted entry after the unquoted key must survive merge without corruption");
		merged.Should().Contain("usr.B",
			because: "the incoming quoted entry must be appended");
	}

	[Test]
	[Description("PageBodyMerger converters: when both current and incoming converter sections are empty the result is also empty")]
	public void PageBodyMerger_Should_Return_Empty_Converters_When_Both_Are_Empty() {
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";
		// GH-1839: an all-empty fragment is rejected, so the fragment carries one unrelated modelConfigDiff entry.
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"usrKeep\":true}}]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/",
			because: "merging two empty converter sections must produce an empty converter section");
	}

	[Test]
	[Description("PageBodyMerger validators merge: incoming validator keys are added while existing validator factories remain intact")]
	public void PageBodyMerger_Should_Merge_Validators_By_Key() {
		// Arrange
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{\"usr.Existing\":{validator:function(){return function(){return null;};},params:[],async:false}}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_VALIDATORS*/{\"usr.Added\":{validator:function(config){return function(control){return control.value?null:{\"usr.Added\":{message:config.message}};};},params:[{name:\"message\"}],async:false}}/**SCHEMA_VALIDATORS*/";

		// Act
		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		merged.Should().Contain("usr.Existing", because: "the existing validator must survive an append");
		merged.Should().Contain("usr.Added", because: "the incoming validator must be added to the saved body");
		merged.Should().Contain("control.value?null", because: "the incoming JavaScript factory must be preserved verbatim");
	}

	[Test]
	[Description("PageBodyMerger validators dedupe: an incoming validator factory replaces the current entry with the same type key")]
	public void PageBodyMerger_Should_Replace_Validator_When_Key_Matches() {
		// Arrange
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{\"usr.Unique\":{validator:function(){return function(){return \"old\";};},params:[],async:false},\"usr.Keep\":{validator:function(){return function(){return null;};},params:[],async:false}}/**SCHEMA_VALIDATORS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_VALIDATORS*/{\"usr.Unique\":{validator:function(){return function(){return \"new\";};},params:[],async:false}}/**SCHEMA_VALIDATORS*/";

		// Act
		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		merged.Should().Contain("return \"new\"", because: "the incoming validator must win when its type key matches");
		merged.Should().NotContain("return \"old\"", because: "the replaced validator factory must not remain in the saved body");
		merged.Should().Contain("usr.Keep", because: "non-colliding existing validators must be preserved");
	}

	[Test]
	[Description("PageBodyMerger validators: an empty incoming validator section preserves current validator factories")]
	public void PageBodyMerger_Should_Preserve_Validators_When_Incoming_Is_Empty() {
		// Arrange
		string currentBody = "/**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/ /**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ " +
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/ " +
			"/**SCHEMA_VALIDATORS*/{\"usr.Keep\":{validator:function(){return function(){return null;};},params:[],async:false}}/**SCHEMA_VALIDATORS*/";
		// GH-1839: an all-empty fragment is rejected, so the fragment carries one unrelated modelConfigDiff entry.
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"usrKeep\":true}}]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/";

		// Act
		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		merged.Should().Contain("usr.Keep", because: "an empty incoming validator object must not erase current validators");
	}

	[Test]
	[Description("PageBodyMerger validators: regex literals and comments remain intact and do not consume sibling validator entries")]
	public void PageBodyMerger_Should_Preserve_Regex_Comment_And_Sibling_Validators() {
		// Arrange
		string currentBody = "define(\"X\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{\"usr.Regex\":{validator:function(){return function(control){/* keep }, comment */ return /[},]/.test(control.value)?null:{};};},params:[],async:false},\"usr.Keep\":{validator:function(){return function(){return null;};},params:[],async:false}}/**SCHEMA_VALIDATORS*/ }; });";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_VALIDATORS*/{\"usr.Added\":{validator:function(){return function(){return null;};},params:[],async:false}}/**SCHEMA_VALIDATORS*/";

		// Act
		string merged = PageBodyMerger.Merge(currentBody, incomingBody);
		PageBodySyntaxValidationResult syntax = PageBodySyntaxValidator.Validate(merged);

		// Assert
		merged.Should().Contain("/[},]/", because: "braces and commas inside a regex literal must remain raw JavaScript");
		merged.Should().Contain("keep }, comment", because: "comment text must not alter object-entry boundaries");
		merged.Should().Contain("usr.Keep", because: "a complex validator must not consume its following sibling");
		merged.Should().Contain("usr.Added", because: "the incoming validator must still be appended");
		syntax.IsValid.Should().BeTrue("because the keyed-object merge must produce syntactically valid JavaScript");
	}

	[Test]
	[Description("PageBodyMerger mobile: merges viewConfigDiff by (operation, name), viewModelConfigDiff and modelConfigDiff by append")]
	public void PageBodyMerger_Should_Merge_Mobile_Bodies() {
		string currentBody = "{\"viewConfigDiff\":[{\"operation\":\"merge\",\"name\":\"Existing\",\"values\":{\"size\":\"large\"}}],\"viewModelConfigDiff\":[{\"operation\":\"insert\",\"name\":\"VM1\"}],\"modelConfigDiff\":[{\"operation\":\"insert\",\"name\":\"M1\"}]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"NewButton\",\"values\":{\"type\":\"crt.Button\"}},{\"operation\":\"merge\",\"name\":\"Existing\",\"values\":{\"size\":\"small\"}}],\"viewModelConfigDiff\":[{\"operation\":\"insert\",\"name\":\"VM2\"}],\"modelConfigDiff\":[{\"operation\":\"insert\",\"name\":\"M2\"}]}";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		JObject result = JObject.Parse(merged);
		JArray viewConfigDiff = (JArray)result["viewConfigDiff"];
		viewConfigDiff.Count.Should().Be(2, because: "existing + new entry, collision replaced");
		viewConfigDiff.Any(t => t["name"]?.ToString() == "NewButton").Should().BeTrue(because: "new entry is appended");
		viewConfigDiff.Any(t => t["values"]?["size"]?.ToString() == "small").Should().BeTrue(because: "incoming wins on an (operation, name) collision");
		viewConfigDiff.Any(t => t["values"]?["size"]?.ToString() == "large").Should().BeFalse(because: "the old entry with the same operation and name is replaced");

		JArray viewModelConfigDiff = (JArray)result["viewModelConfigDiff"];
		viewModelConfigDiff.Count.Should().Be(2, because: "viewModelConfigDiff uses append, both items kept");

		JArray modelConfigDiff = (JArray)result["modelConfigDiff"];
		modelConfigDiff.Count.Should().Be(2, because: "modelConfigDiff uses append, both items kept");
	}

	[Test]
	[Description("PageBodyMerger mobile: incoming body with empty view arrays leaves current view arrays unchanged")]
	public void PageBodyMerger_Mobile_Should_Preserve_Current_When_Incoming_Is_Empty() {
		string currentBody = "{\"viewConfigDiff\":[{\"operation\":\"merge\",\"name\":\"A\"}],\"viewModelConfigDiff\":[{\"operation\":\"insert\",\"name\":\"VM1\"}],\"modelConfigDiff\":[]}";
		// GH-1839: an all-empty fragment is rejected, so the fragment carries one modelConfigDiff entry.
		string incomingBody = "{\"viewConfigDiff\":[],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[{\"operation\":\"merge\",\"path\":[],\"values\":{\"usrKeep\":true}}]}";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		JObject result = JObject.Parse(merged);
		((JArray)result["viewConfigDiff"]).Count.Should().Be(1, because: "current entry must survive when incoming viewConfigDiff is empty");
		((JArray)result["viewModelConfigDiff"]).Count.Should().Be(1, because: "current entry must survive when incoming viewModelConfigDiff is empty");
		((JArray)result["modelConfigDiff"]).Count.Should().Be(1, because: "the one incoming modelConfigDiff entry is appended");
	}

	[Test]
	[Description("PageBodyMerger: a fragment carrying only modelConfigDiff appends it and reports the count separately from viewConfigDiff (GH-1839)")]
	public void PageBodyMerger_Should_Append_ModelConfigDiff_Only_Fragment_And_Report_Its_Count() {
		// Arrange
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/";
		string incomingBody = "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[" +
			"{\"operation\":\"merge\",\"path\":[],\"values\":{\"primaryDataSourceName\":\"PDS\"}}," +
			"{\"operation\":\"merge\",\"path\":[\"dataSources\"],\"values\":{\"PDS\":{\"type\":\"crt.EntityDataSource\"}}}" +
			"]/**SCHEMA_MODEL_CONFIG_DIFF*/";

		// Act
		string merged = PageBodyMerger.Merge(currentBody, incomingBody, out PageAppendProjection projection);

		// Assert
		merged.Should().Contain("primaryDataSourceName", because: "the modelConfigDiff operations are appended");
		projection.IncomingOperationCount.Should().Be(0, because: "incomingOperationCount speaks for viewConfigDiff only");
		projection.IncomingModelConfigDiffOperationCount.Should().Be(2,
			because: "a config-diff-only fragment must not read as an append of nothing");
	}

	[Test]
	[Description("PageBodyMerger: a web fragment whose every section is empty is rejected instead of saving the page unchanged (GH-1839)")]
	public void PageBodyMerger_Should_Reject_Fragment_That_Contributes_No_Operation() {
		// Arrange
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/";

		// Act
		System.Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<System.InvalidOperationException>(because: "an append that adds nothing must not report success")
			.WithMessage("*contributes no operation*");
	}

	[Test]
	[Description("PageBodyMerger mobile: a fragment whose arrays are all empty is rejected (GH-1839)")]
	public void PageBodyMerger_Mobile_Should_Reject_Fragment_That_Contributes_No_Operation() {
		// Arrange
		string currentBody = "{\"viewConfigDiff\":[{\"operation\":\"merge\",\"name\":\"A\"}],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";

		// Act
		System.Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<System.InvalidOperationException>(because: "an empty mobile fragment appends nothing")
			.WithMessage("*contributes no operation*");
	}

	[Test]
	[Description("PageBodyMerger: a whitespace-only handlers array counts as empty, so a stored body without the handlers marker pair does not reject the fragment (GH-1839)")]
	public void PageBodyMerger_Should_Treat_Whitespace_Handlers_As_Empty() {
		// Arrange
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/";
		string incomingBody = "/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"a\":1}}]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[ \n ]/**SCHEMA_HANDLERS*/";

		// Act
		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		merged.Should().Contain("\"a\": 1", because: "the modelConfigDiff entry is appended and the empty handlers array carries nothing to lose");
	}

	[Test]
	[Description("PageBodyMerger: incoming modelConfigDiff against a stored body without that marker pair is rejected, not silently dropped (GH-1839)")]
	public void PageBodyMerger_Should_Reject_ModelConfigDiff_When_Current_Body_Lacks_Its_Marker_Pair() {
		// Arrange
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/";
		string incomingBody = "/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":{\"a\":1}}]/**SCHEMA_MODEL_CONFIG_DIFF*/";

		// Act
		System.Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<System.InvalidOperationException>(
				because: "the write-back is a marker-pair replace, so without the pair the operations would vanish behind success")
			.WithMessage("*SCHEMA_MODEL_CONFIG_DIFF*marker pair*");
	}

	[Test]
	[Description("PageBodyMerger mobile: incoming body missing array keys still produces a valid result")]
	public void PageBodyMerger_Mobile_Should_Handle_Missing_Keys_In_Incoming() {
		string currentBody = "{\"viewConfigDiff\":[{\"operation\":\"merge\",\"name\":\"A\"}],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"B\"}]}";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		JObject result = JObject.Parse(merged);
		((JArray)result["viewConfigDiff"]).Count.Should().Be(2, because: "A (existing) and B (incoming) should both be present");
		((JArray)result["viewModelConfigDiff"]).Count.Should().Be(0, because: "incoming has no viewModelConfigDiff, current is empty");
	}

	[Test]
	[Description("PageBodyMerger mobile: current body missing array keys gets them from incoming")]
	public void PageBodyMerger_Mobile_Should_Handle_Missing_Keys_In_Current() {
		string currentBody = "{}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"A\"}],\"viewModelConfigDiff\":[{\"operation\":\"insert\",\"name\":\"VM1\"}]}";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		JObject result = JObject.Parse(merged);
		((JArray)result["viewConfigDiff"]).Count.Should().Be(1, because: "incoming entry should appear when current has no viewConfigDiff key");
		((JArray)result["viewModelConfigDiff"]).Count.Should().Be(1, because: "incoming entry should appear when current has no viewModelConfigDiff key");
	}

	[Test]
	[Description("PageBodyMerger mobile: invalid incoming JSON throws InvalidOperationException")]
	public void PageBodyMerger_Mobile_Should_Throw_On_Invalid_Incoming_Json() {
		string currentBody = "{\"viewConfigDiff\":[]}";
		string incomingBody = "{not valid json";

		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		act.Should().Throw<InvalidOperationException>(because: "invalid incoming JSON must be rejected with a descriptive error");
	}

	[Test]
	[Description("PageBodyMerger mobile: preserves extra top-level properties that are not merge targets")]
	public void PageBodyMerger_Mobile_Should_Preserve_Extra_Properties() {
		string currentBody = "{\"viewConfigDiff\":[],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[],\"customProp\":\"keep\"}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"A\"}]}";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		JObject result = JObject.Parse(merged);
		result["customProp"]?.ToString().Should().Be("keep", because: "extra properties in the current body must not be discarded");
	}

	[Test]
	[Description("PageBodyMerger mobile: full-config 'viewModelConfig' form on the current body is rejected by append merge")]
	public void PageBodyMerger_Mobile_Should_Throw_When_Current_Uses_Full_ViewModelConfig_Form() {
		string currentBody = "{\"viewModelConfig\":{\"attributes\":{}},\"viewConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"A\"}]}";

		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		act.Should().Throw<InvalidOperationException>(
				because: "append merge does not support the full 'viewModelConfig' form and must fail loudly instead of silently producing a mixed body")
			.WithMessage("*viewModelConfig*");
	}

	[Test]
	[Description("PageBodyMerger mobile: full-config 'modelConfig' form on the current body is rejected by append merge")]
	public void PageBodyMerger_Mobile_Should_Throw_When_Current_Uses_Full_ModelConfig_Form() {
		string currentBody = "{\"modelConfig\":{\"path\":\"x\"},\"viewConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"A\"}]}";

		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		act.Should().Throw<InvalidOperationException>(
				because: "append merge does not support the full 'modelConfig' form and must fail loudly instead of silently producing a mixed body")
			.WithMessage("*modelConfig*");
	}

	[Test]
	[Description("PageBodyMerger mobile: merged body is indented JSON, not a single minified line")]
	public void PageBodyMerger_Mobile_Should_Return_Indented_Json() {
		string currentBody = "{\"viewConfigDiff\":[{\"operation\":\"merge\",\"name\":\"Existing\",\"values\":{\"size\":\"large\"}}],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"NewButton\",\"values\":{\"type\":\"crt.Button\"}}],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("\n",
			because: "the merged mobile body must be indented JSON so that subsequent get-page writes produce a readable body.js");
		merged.Should().NotBe(merged.ReplaceLineEndings("").Replace(" ", ""),
			because: "a minified single-line output would make the saved body.js unreadable in source control");
		JObject.Parse(merged)["viewConfigDiff"].Should().NotBeNull(
			because: "the output must still be valid JSON regardless of formatting");
	}

	[Test]
	[Description("PageBodyMerger web: JSON sections inside marker pairs are written as indented JSON, not minified single lines")]
	public void PageBodyMerger_Web_Should_Write_Indented_Json_Inside_Marker_Sections() {
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"NewButton\",\"values\":{\"type\":\"crt.Button\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"VM1\"}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"M1\"}]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		string merged = PageBodyMerger.Merge(currentBody, incomingBody);

		merged.Should().Contain("/**SCHEMA_VIEW_CONFIG_DIFF*/",
			because: "the marker envelope must be preserved verbatim");
		merged.Should().NotContain("[{\"operation\":\"insert\",\"name\":\"NewButton\"",
			because: "the merged JSON section must be indented, not written as a single minified line");
		merged.Should().Contain("\"name\": \"NewButton\"",
			because: "Newtonsoft's Indented formatting inserts a space after the colon — its presence proves the section was not serialized with Formatting.None");
		merged.Should().Contain("\"name\": \"VM1\"",
			because: "viewModelConfigDiff content inside its marker pair must also be indented");
		merged.Should().Contain("\"name\": \"M1\"",
			because: "modelConfigDiff content inside its marker pair must also be indented");
	}

	[Test]
	[Description("PageBodyMerger web: full-form 'SCHEMA_VIEW_MODEL_CONFIG' marker on the current body is rejected by append merge")]
	public void PageBodyMerger_Web_Should_Throw_When_Current_Uses_Full_ViewModelConfig_Marker() {
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/ " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"A\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		act.Should().Throw<InvalidOperationException>(
				because: "append merge against a form-page body (full SCHEMA_VIEW_MODEL_CONFIG marker) would silently drop the incoming diff and must fail loudly instead")
			.WithMessage("*SCHEMA_VIEW_MODEL_CONFIG*");
	}

	[Test]
	[Description("PageBodyMerger web: full-form 'SCHEMA_MODEL_CONFIG' marker on the current body is rejected by append merge")]
	public void PageBodyMerger_Web_Should_Throw_When_Current_Uses_Full_ModelConfig_Marker() {
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"A\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		act.Should().Throw<InvalidOperationException>(
				because: "append merge against a body with the full SCHEMA_MODEL_CONFIG marker would silently drop the incoming SCHEMA_MODEL_CONFIG_DIFF and must fail loudly instead")
			.WithMessage("*SCHEMA_MODEL_CONFIG*");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a web body with the full SCHEMA_VIEW_MODEL_CONFIG marker is flagged with the web message (ENG-93090)")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnTrueWithWebMessage_WhenWebBodyUsesFullViewModelConfig() {
		// Arrange
		string body = "define(\"UsrX_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"modelConfig: /**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ }; });";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, out string message);

		// Assert
		result.Should().BeTrue(because: "a web body carrying the full SCHEMA_VIEW_MODEL_CONFIG marker cannot be append-merged");
		message.Should().Contain("SCHEMA_VIEW_MODEL_CONFIG", because: "the web message must name the unsupported marker so the caller can act");
		message.Should().Contain("replace", because: "the message must point the caller at the working alternative (replace mode)");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a web body with only the *_DIFF markers is not flagged (ENG-93090)")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnFalse_WhenWebBodyIsDiffFormOnly() {
		// Arrange
		string body = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, out string message);

		// Assert
		result.Should().BeFalse(because: "a diff-form body is exactly what append merge supports and must never be flagged");
		message.Should().BeNull(because: "no message is produced when the body is acceptable");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a mobile body with the full viewModelConfig object is flagged with the mobile message (ENG-93090)")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnTrueWithMobileMessage_WhenMobileBodyUsesFullViewModelConfig() {
		// Arrange
		string body = "{\"viewModelConfig\":{\"attributes\":{}},\"viewConfigDiff\":[]}";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, out string message);

		// Assert
		result.Should().BeTrue(because: "a mobile body carrying the full viewModelConfig object cannot be append-merged");
		message.Should().Contain("viewModelConfig", because: "the mobile message must name the unsupported key so the caller can act");
		message.Should().Contain("replace", because: "the message must point the caller at the working alternative (replace mode)");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a mobile body with only *Diff arrays is not flagged (ENG-93090)")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnFalse_WhenMobileBodyIsDiffFormOnly() {
		// Arrange
		string body = "{\"viewConfigDiff\":[],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, out string message);

		// Assert
		result.Should().BeFalse(because: "a diff-form mobile body is supported by append merge and must not be flagged");
		message.Should().BeNull(because: "no message is produced when the body is acceptable");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: null/blank and unparseable-mobile bodies fail open so the merge surfaces the precise error (ENG-93090)")]
	public void UsesUnsupportedFullConfigForm_ShouldFailOpen_WhenBodyIsBlankOrUnparseable() {
		// Act
		bool blank = PageBodyMerger.UsesUnsupportedFullConfigForm("   ", out string blankMessage);
		bool badJson = PageBodyMerger.UsesUnsupportedFullConfigForm("{ not valid json", out string badJsonMessage);

		// Assert
		blank.Should().BeFalse(because: "a blank body is not our concern here — the empty-body check owns that error");
		blankMessage.Should().BeNull(because: "no message is produced when the guard fails open");
		badJson.Should().BeFalse(because: "an unparseable mobile body must fail open so the merge/JSON validators surface the precise parse error");
		badJsonMessage.Should().BeNull(because: "no message is produced when the guard fails open");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a web full-config body inspected as the CURRENT (server-side) role is flagged with the server-side message, not the incoming-body message (ENG-94422)")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnServerSideWebMessage_WhenRoleIsCurrent() {
		// Arrange
		string body = "define(\"UsrX_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"modelConfig: /**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ }; });";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, PageBodyMerger.PageBodyRole.Current, out string message);

		// Assert
		result.Should().BeTrue(because: "a full-config current body still cannot be append-merged regardless of role");
		message.Should().Contain("server", because: "the current-body message must state the page ON THE SERVER is full-config, so the caller does not chase converting a body they did not author (ENG-94422)");
		message.Should().Contain("replace", because: "--mode replace is the actionable path for a full-config server body");
		message.Should().Be(PageBodyMerger.WebCurrentFullConfigNotSupportedMessage, because: "the Current role must select the server-side web message");
		message.Should().NotBe(PageBodyMerger.WebIncomingFullConfigNotSupportedMessage, because: "the current-body message must be distinct from the incoming-body message the caller can act on by converting their own body");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a mobile full-config body inspected as the CURRENT (server-side) role is flagged with the server-side mobile message, not the incoming-body message (ENG-94422)")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnServerSideMobileMessage_WhenRoleIsCurrent() {
		// Arrange
		string body = "{\"viewModelConfig\":{\"attributes\":{}},\"viewConfigDiff\":[]}";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, PageBodyMerger.PageBodyRole.Current, out string message);

		// Assert
		result.Should().BeTrue(because: "a full-config current mobile body still cannot be append-merged regardless of role");
		message.Should().Contain("server", because: "the current-body mobile message must state the page ON THE SERVER is full-config (ENG-94422)");
		message.Should().Be(PageBodyMerger.MobileCurrentFullConfigNotSupportedMessage, because: "the Current role must select the server-side mobile message");
		message.Should().NotBe(PageBodyMerger.MobileIncomingFullConfigNotSupportedMessage, because: "the current-body message must be distinct from the incoming-body message");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: the default (no-role) overload keeps the incoming-body message so the up-front MCP guard, which only ever inspects the incoming body, is unchanged (ENG-94422)")]
	public void UsesUnsupportedFullConfigForm_ShouldDefaultToIncomingMessage_WhenRoleOmitted() {
		// Arrange
		string body = "define(\"UsrX_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/ }; });";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, out string message);

		// Assert
		result.Should().BeTrue(because: "the no-role overload must still detect a full-config body");
		message.Should().Be(PageBodyMerger.WebIncomingFullConfigNotSupportedMessage, because: "the no-role overload defaults to the Incoming role, which the up-front MCP guard depends on (it only inspects the caller's incoming body)");
	}

	[Test]
	[Description("PageBodyMerger.Merge: a diff-form incoming body against a full-config CURRENT web body is rejected with the server-side message (blames the server body, not the caller's) (ENG-94422)")]
	public void Merge_ShouldThrowServerSideMessage_WhenCurrentWebBodyIsFullConfig() {
		// Arrange
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/ " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"A\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		// Act
		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a valid diff-form incoming body must not be blamed when the blocker is the full-config body already on the server (ENG-94422)")
			.WithMessage(PageBodyMerger.WebCurrentFullConfigNotSupportedMessage,
				because: "the rejection must name the server-side body and point at replace mode, not tell the caller to convert their own already-diff-form body");
	}

	[Test]
	[Description("PageBodyMerger.Merge: a full-config INCOMING web body against a diff-form current body is rejected with the incoming-body message (blames the caller's body) (ENG-94422)")]
	public void Merge_ShouldThrowIncomingMessage_WhenIncomingWebBodyIsFullConfig() {
		// Arrange
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/ " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		// Act
		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a full-config incoming body the caller authored is correctly blamed and can be converted or replaced (ENG-94422)")
			.WithMessage(PageBodyMerger.WebIncomingFullConfigNotSupportedMessage,
				because: "the incoming-body case must keep the convert-your-body advice; incoming is checked before current so the caller's own body wins the message");
	}

	[Test]
	[Description("PageBodyMerger.Merge: a full-config body is rejected with the dedicated FullConfigAppendNotSupportedException so the CLI wrapper classifies it by TYPE (not by re-parsing the message) and suppresses the misdirecting marker-pairs hint; a genuine marker-shape failure stays a plain InvalidOperationException that keeps the hint (ENG-94422)")]
	public void Merge_ShouldThrowTypedFullConfigException_OnlyForFullConfigRejections() {
		// Arrange
		string diffFormCurrent = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string fullConfigIncoming = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/ " +
			"/**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		// A genuine marker-shape failure: SCHEMA_VIEW_CONFIG_DIFF holds invalid JSON (not the full-config form).
		string malformedIncoming = "/**SCHEMA_VIEW_CONFIG_DIFF*/[not valid json/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";

		// Act
		Action fullConfig = () => PageBodyMerger.Merge(diffFormCurrent, fullConfigIncoming);
		Action markerShape = () => PageBodyMerger.Merge(diffFormCurrent, malformedIncoming);

		// Assert
		fullConfig.Should().Throw<PageBodyMerger.FullConfigAppendNotSupportedException>(
			because: "a full-config rejection must carry the dedicated type so the CLI wrapper classifies it without re-parsing the message (ENG-94422)");
		markerShape.Should().Throw<InvalidOperationException>(
				because: "a genuine marker-shape merge failure is still an error")
			.Which.Should().NotBeOfType<PageBodyMerger.FullConfigAppendNotSupportedException>(
				because: "a marker-shape failure is NOT a full-config rejection, so it keeps the generic marker-pairs hint");
	}

	[Test]
	[Description("PageBodyMerger.Merge: a diff-form incoming body against a full-config CURRENT mobile body is rejected with the server-side mobile message (ENG-94422)")]
	public void Merge_ShouldThrowServerSideMessage_WhenCurrentMobileBodyIsFullConfig() {
		// Arrange
		string currentBody = "{\"viewModelConfig\":{\"attributes\":{}},\"viewConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"A\"}],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";

		// Act
		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a valid diff-form incoming mobile body must not be blamed when the blocker is the full-config mobile body on the server (ENG-94422)")
			.WithMessage(PageBodyMerger.MobileCurrentFullConfigNotSupportedMessage,
				because: "the rejection must name the server-side mobile body and point at replace mode");
	}

	[Test]
	[Description("PageBodyMerger.Merge: a full-config INCOMING mobile body against a diff-form current mobile body is rejected with the incoming-body mobile message (blames the caller's body) (ENG-94422)")]
	public void Merge_ShouldThrowIncomingMessage_WhenIncomingMobileBodyIsFullConfig() {
		// Arrange
		string currentBody = "{\"viewConfigDiff\":[],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";
		string incomingBody = "{\"viewModelConfig\":{\"attributes\":{}},\"viewConfigDiff\":[]}";

		// Act
		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a full-config incoming mobile body the caller authored is correctly blamed and can be converted or replaced (ENG-94422)")
			.WithMessage(PageBodyMerger.MobileIncomingFullConfigNotSupportedMessage,
				because: "the mobile incoming-body case must keep the convert-your-body advice; incoming is checked before current so the caller's own body wins the message");
	}

	[Test]
	[Description("update-page append: a full-config incoming body is rejected up-front with an actionable hint and no server round-trip (ENG-93090)")]
	public async System.Threading.Tasks.Task UpdatePage_ShouldRejectAppendUpFront_WhenIncomingBodyIsFullConfigForm() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog,
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string fullConfigBody = "define(\"UsrX_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
			"modelConfig: /**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageUpdateArgs args = new("UsrX_FormPage", fullConfigBody, null, false, Mode: "append") { EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(because: "append cannot merge a full-config body and must fail rather than silently drop the change");
		response.Error.Should().StartWith(PageUpdateTool.AppendFullConfigRejectionPrefix, because: "the up-front guard message must begin with the shared rejection-prefix constant, not a duplicated string literal (ENG-93090 RC-5)");
		response.Error.Should().Contain("replace", because: "the hint must route the caller to replace mode as the corrective action");
		applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	private static IPageDesignerHierarchyClient CreateHierarchyClientFor(string schemaUId, string packageUId = "test-pkg-uid") {
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(schemaUId).Returns(packageUId);
		hierarchyClient.GetParentSchemas(schemaUId, packageUId).Returns([
			new PageDesignerHierarchySchema { UId = schemaUId, PackageUId = packageUId }
		]);
		return hierarchyClient;
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage accepts a valid mobile JSON body (plain JSON starting with '{'), skips AMD validation, AND reaches the save path so the schema lookup is attempted — proves the mobile bypass is not silently short-circuited at any upstream gate (a regression that swallowed the mobile body before TryUpdatePage would now fail the SelectQuery assertion below, where the old NOT-CONTAIN form would still pass on a null Error).")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_Accepts_Valid_Mobile_Json_Body() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns(System.Text.Json.JsonSerializer.Serialize(new { success = true }));
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string mobileBody = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";
		PageUpdateArgs args = new("UsrMobile_FormPage", mobileBody);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert — the mobile body must reach the save path. The mock here
		// intentionally does NOT wire the full SelectQuery / SaveSchema chain
		// (that's exercised by other tests), so the response surfaces a
		// downstream "Schema 'UsrMobile_FormPage' not found" once schema
		// lookup runs. Asserting on that downstream error string is the
		// strongest available "no upstream short-circuit happened" signal in
		// this fixture: any regression that swallowed the mobile body before
		// TryUpdatePage would surface a different error (or none at all) and
		// the test would fail. The old NOT-CONTAIN form passed on a null
		// Error too, which is exactly why the reviewer flagged it as
		// structurally unable to fail.
		response.Error.Should().Contain("not found",
			because: "TryUpdatePage must reach the SelectQuery step and surface the lookup failure from the deliberately-thin mock — proves the mobile body got past every upstream validation gate");
		response.Error.Should().NotContain("AMD",
			because: "mobile JSON bodies must NOT trigger AMD marker validation");
		response.Error.Should().NotContain("SCHEMA_VIEW_CONFIG_DIFF",
			because: "AMD marker validation errors must NOT appear for mobile bodies");
		response.Error.Should().NotContain("Mobile page validation failed",
			because: "the body is well-formed mobile JSON; the mobile validator must accept it");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage rejects the call when neither 'body' nor 'body-file' is provided.")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_Rejects_When_Body_And_BodyFile_Both_Missing() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		PageUpdateArgs args = new("UsrTest_FormPage");

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(because: "the tool must fail fast when no body content is supplied");
		response.Error.Should().Contain("body-file",
			because: "the error must explicitly mention both 'body' and 'body-file' so the caller can pick either input");
		applicationClient.ReceivedCalls().Should().BeEmpty(
			because: "no save attempt may be made when there is no body to send");
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage loads body from BodyFile and runs validation against the resolved content (catches malformed JSON markers loaded from disk).")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_BodyFile_Triggers_Validation_On_Resolved_Content() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string bodyWithBadJson = CreatePageBody(viewConfigDiff: "[{ bad json }]");
		string tempFile = Path.Combine(Path.GetTempPath(), $"clio-bodyfile-{Path.GetRandomFileName()}.js");
		File.WriteAllText(tempFile, bodyWithBadJson);
		try {
			PageUpdateArgs args = new("UsrTest_FormPage", BodyFile: tempFile);

			// Act
			PageUpdateResponse response = tool.UpdatePage(args).Result;

			// Assert
			response.Success.Should().BeFalse(
				because: "validation must run against the body loaded from BodyFile, not be skipped because inline body is empty");
			response.Error.Should().Contain("Invalid JSON in SCHEMA_VIEW_CONFIG_DIFF",
				because: "malformed JSON inside an otherwise-intact SCHEMA_* marker is now reported against the specific marker (the marker/content validator is preferred over the generic ENG-89796 syntax message when marker integrity holds) so the caller knows exactly which section to fix");
			applicationClient.ReceivedCalls().Should().BeEmpty(
				because: "no save attempt may be made when validation fails");
		}
		finally {
			if (File.Exists(tempFile)) {
				File.Delete(tempFile);
			}
		}
	}

	[Test]
	[Description("PageUpdateTool.UpdatePage returns a descriptive error when BodyFile points to a missing file.")]
	[Category("Unit")]
	public void PageUpdateTool_UpdatePage_Rejects_When_BodyFile_Missing() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		IMobileComponentInfoCatalog mobileCatalog = Substitute.For<IMobileComponentInfoCatalog>();
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageUpdateTool tool = new(command, logger, commandResolver, mobileCatalog, webCatalog, new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		string missingPath = Path.Combine(Path.GetTempPath(), $"clio-missing-{Path.GetRandomFileName()}.js");
		PageUpdateArgs args = new("UsrTest_FormPage", BodyFile: missingPath);

		// Act
		PageUpdateResponse response = tool.UpdatePage(args).Result;

		// Assert
		response.Success.Should().BeFalse(because: "a missing BodyFile must produce a load failure before any save attempt");
		response.Error.Should().Contain(missingPath, because: "the error must identify the missing file path so the caller can fix the input");
		applicationClient.ReceivedCalls().Should().BeEmpty(because: "no save attempt may be made when the body cannot be loaded");
	}

	[Test]
	[Description("PageBodyMerger: a full-config INCOMING body (against a diff-form current body) is rejected by the shared Merge path so the CLI verb cannot silently drop its full-config content (ENG-93090 RC-1)")]
	[Category("Unit")]
	public void PageBodyMerger_Should_Throw_When_Incoming_Body_Uses_Full_Config_Form() {
		// Arrange — current body is diff-form (a merge would otherwise proceed); the INCOMING fragment
		// carries a real viewConfigDiff insert AND the full-config SCHEMA_VIEW_MODEL_CONFIG marker.
		string currentBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/ " +
			"/**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/ " +
			"/**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/";
		string incomingBody = "/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"A\"}]/**SCHEMA_VIEW_CONFIG_DIFF*/ " +
			"/**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/";

		// Act
		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "the shared merge path must reject a full-config incoming body on BOTH the CLI and MCP surfaces instead of silently dropping its full-config content (ENG-93090 RC-1)")
			.WithMessage("*SCHEMA_VIEW_MODEL_CONFIG*");
	}

	[Test]
	[Description("UsesUnsupportedFullConfigForm: a mobile full-config key present as a non-object (array) value is still flagged so it cannot slip past detection and be silently dropped (ENG-93090 RC-8)")]
	[Category("Unit")]
	public void UsesUnsupportedFullConfigForm_ShouldReturnTrue_WhenMobileFullConfigKeyIsNonObject() {
		// Arrange — viewModelConfig is present but as an array rather than an object.
		string body = "{\"viewModelConfig\":[],\"viewConfigDiff\":[]}";

		// Act
		bool result = PageBodyMerger.UsesUnsupportedFullConfigForm(body, out string message);

		// Assert
		result.Should().BeTrue(because: "a present-but-non-object full-config key must be flagged, not slip past the JObject-only check and get dropped by the merge (ENG-93090 RC-8)");
		message.Should().Contain("viewModelConfig", because: "the mobile message must name the unsupported key so the caller can act");
	}

	[Test]
	[Description("PageBodyMerger mobile: a CURRENT-body full-config key present as a non-object is now rejected via the shared predicate, closing the mixed-form gap on the current body too (ENG-93090 RC-9)")]
	[Category("Unit")]
	public void PageBodyMerger_Mobile_Should_Throw_When_Current_FullConfig_Key_Is_NonObject() {
		// Arrange — the CURRENT server body carries `viewModelConfig` as an array (present, non-object);
		// the incoming fragment is clean diff form.
		string currentBody = "{\"viewModelConfig\":[],\"viewConfigDiff\":[]}";
		string incomingBody = "{\"viewConfigDiff\":[{\"operation\":\"insert\",\"name\":\"A\"}]}";

		// Act
		Action act = () => PageBodyMerger.Merge(currentBody, incomingBody);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "the shared current-body predicate must reject a present-but-non-object full-config key instead of merging into a mixed full-config/*Diff body (ENG-93090 RC-9)")
			.WithMessage("*viewModelConfig*");
	}

	[Test]
	[Description("update-page replace: a full-config body is NOT tripped by the append guard — replace saves it verbatim (ENG-93090 RC-6)")]
	[Category("Unit")]
	public async System.Threading.Tasks.Task UpdatePage_ShouldNotRejectFullConfigBody_WhenModeIsReplace() {
		// Arrange
		PageUpdateTool tool = BuildAppendGuardTool();
		PageUpdateArgs args = new("UsrX_FormPage", FullConfigWebBody, null, false, Mode: "replace") { EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		(response.Error ?? string.Empty).Should().NotStartWith(PageUpdateTool.AppendFullConfigRejectionPrefix,
			because: "replace mode saves a full-config body verbatim and must never trip the append/full-config guard (ENG-93090 RC-6)");
	}

	[Test]
	[Description("update-page default mode (null resolves to replace): a full-config body is NOT tripped by the append guard (ENG-93090 RC-6)")]
	[Category("Unit")]
	public async System.Threading.Tasks.Task UpdatePage_ShouldNotRejectFullConfigBody_WhenModeIsDefault() {
		// Arrange
		PageUpdateTool tool = BuildAppendGuardTool();
		PageUpdateArgs args = new("UsrX_FormPage", FullConfigWebBody, null, false, Mode: null) { EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		(response.Error ?? string.Empty).Should().NotStartWith(PageUpdateTool.AppendFullConfigRejectionPrefix,
			because: "the default (replace) path must not trip the append/full-config guard so a regression of the Mode gate cannot break the common path (ENG-93090 RC-6)");
	}

	[Test]
	[Description("update-page append: the full-config guard matches mode case-insensitively ('Append') (ENG-93090 RC-7)")]
	[Category("Unit")]
	public async System.Threading.Tasks.Task UpdatePage_ShouldRejectAppendUpFront_WhenModeCasingIsMixed() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		PageUpdateArgs args = new("UsrX_FormPage", FullConfigWebBody, null, false, Mode: "Append") { EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(because: "the Mode gate is OrdinalIgnoreCase, so 'Append' must be guarded exactly like 'append' (ENG-93090 RC-7)");
		response.Error.Should().StartWith(PageUpdateTool.AppendFullConfigRejectionPrefix, because: "the mixed-case append must produce the same up-front rejection");
		applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("update-page append: a full-config body loaded from --body-file is rejected up-front (proves load-then-guard ordering) (ENG-93090 RC-7)")]
	[Category("Unit")]
	public void UpdatePage_ShouldRejectAppend_WhenFullConfigLoadedFromBodyFile() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		string tempFile = Path.Combine(Path.GetTempPath(), $"clio-fullconfig-{Path.GetRandomFileName()}.js");
		File.WriteAllText(tempFile, FullConfigWebBody);
		try {
			PageUpdateArgs args = new("UsrX_FormPage", null, null, false, Mode: "append", BodyFile: tempFile) { EnvironmentName = "dev" };

			// Act
			PageUpdateResponse response = tool.UpdatePage(args).Result;

			// Assert
			response.Success.Should().BeFalse(because: "a full-config body loaded from disk must be rejected once resolved, before any save (ENG-93090 RC-7)");
			response.Error.Should().StartWith(PageUpdateTool.AppendFullConfigRejectionPrefix, because: "the guard runs after the body is loaded from --body-file, so the body-file path is guarded identically to inline --body");
			applicationClient.ReceivedCalls().Should().BeEmpty(because: "no save attempt may be made once the append/full-config guard rejects the body");
		}
		finally {
			if (File.Exists(tempFile)) {
				File.Delete(tempFile);
			}
		}
	}

	[Test]
	[Description("update-page append: a body that is BOTH full-config form AND syntactically invalid yields the append/full-config prefix — the guard runs before the JS-syntax gate, locking the RC-12 ordering (ENG-93090 RC-16)")]
	[Category("Unit")]
	public async System.Threading.Tasks.Task UpdatePage_ShouldPreferAppendRejection_OverSyntaxError_WhenBodyIsFullConfigAndMalformed() {
		// Arrange — the full-config SCHEMA_VIEW_MODEL_CONFIG marker pair is present (regex-detected by the
		// guard), but the surrounding JavaScript is deliberately broken so the syntax gate would also fire.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		string fullConfigButMalformed =
			"define(\"UsrX_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
			"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, @@@ not valid javascript (((";
		PageUpdateArgs args = new("UsrX_FormPage", fullConfigButMalformed, null, false, Mode: "append") { EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(because: "a full-config append body must be rejected");
		response.Error.Should().StartWith(PageUpdateTool.AppendFullConfigRejectionPrefix,
			because: "the append/full-config guard runs before the JS-syntax gate, so the actionable form-mismatch hint wins over a generic syntax error and a future reorder would fail this test (ENG-93090 RC-12/RC-16)");
		applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	// Shared full-config web body for the append-guard tests (ENG-93090): valid AMD JS carrying the
	// non-diff SCHEMA_VIEW_MODEL_CONFIG / SCHEMA_MODEL_CONFIG markers that append merge cannot process.
	private const string FullConfigWebBody =
		"define(\"UsrX_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{}/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
		"modelConfig: /**SCHEMA_MODEL_CONFIG*/{}/**SCHEMA_MODEL_CONFIG*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	// Builds a PageUpdateTool wired with substitutes for the append-guard tests. The guard runs before
	// any command resolution or network call, so the substitutes only need to exist, not behave.
	private static PageUpdateTool BuildAppendGuardTool(IApplicationClient applicationClient = null) {
		applicationClient ??= Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		ILogger logger = Substitute.For<ILogger>();
		PageUpdateCommand command = new(applicationClient, serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(command);
		return new PageUpdateTool(command, logger, commandResolver,
			Substitute.For<IMobileComponentInfoCatalog>(), Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
	}

	[Test]
	[Description("update-page: a dry-run append rejected by the MCP tool's OWN pre-execution guard still reports dryRun: true.")]
	public async System.Threading.Tasks.Task PageUpdateTool_ShouldReportTheFailureAsADryRun_WhenTheAppendGuardRejectsBeforeTheCommandRuns() {
		// Arrange - the tool's TryValidateAppendBodyForm rejects a full-config incoming body offline, BEFORE
		// PageUpdateCommand.TryUpdatePage is ever called, so the command's own exit stamp cannot cover it.
		// This is the failure the curated contract tells an agent will carry dryRun: true, and it is the
		// likeliest one an agent hits (it is what re-sending get-page's body verbatim produces).
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		PageUpdateArgs args = new("UsrX_FormPage", FullConfigWebBody, null, true, Mode: "append")
			{ EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(because: "append cannot merge a full-config incoming body");
		response.DryRun.Should().BeTrue(
			because: "a failed dry run must stay distinguishable from a failed real save on EVERY entry point, "
				+ "not just the CLI command - the contract promises it for this exact rejection");
	}

	[Test]
	[Description("update-page: the same pre-execution rejection on a real save is NOT mislabelled as a dry run.")]
	public async System.Threading.Tasks.Task PageUpdateTool_ShouldNotReportTheFailureAsADryRun_WhenTheAppendGuardRejectsARealSave() {
		// Arrange - pairs with the test above: the stamp is conditional on the caller's dry-run flag, so
		// stamping unconditionally would make every failed save claim nothing was written.
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		PageUpdateTool tool = BuildAppendGuardTool(applicationClient);
		PageUpdateArgs args = new("UsrX_FormPage", FullConfigWebBody, null, false, Mode: "append")
			{ EnvironmentName = "dev" };

		// Act
		PageUpdateResponse response = await tool.UpdatePage(args);

		// Assert
		response.Success.Should().BeFalse(because: "append cannot merge a full-config incoming body");
		response.DryRun.Should().BeFalse(
			because: "a real save that failed must never borrow the safety a dry run implies");
	}


}
