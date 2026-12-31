using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using NSubstitute;
using NSubstitute.Core;
using NUnit.Framework;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ValidatePageToolTests {
	private const string ValidWebBody =
		"define(\"TestPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	[TestCase("// explanation\n")]
	[TestCase("/* explanation */")]
	[Description("JSON section comments do not prevent full page validation.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldAcceptComments_InJsonSections(string comment) {
		// Arrange
		string body = ValidWebBody.Replace("[]/**SCHEMA_VIEW_CONFIG_DIFF*/", "[" + comment + "]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		PageValidateTool tool = CreateTool();
		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(Body: body));
		// Assert
		response.Valid.Should().BeTrue(because: "JavaScript comments are valid documentation inside page JSON sections");
	}
	private static string BodyWithInsertedCaptions(params (string Node, string Property, string Key)[] captions) {
		string inserts = string.Join(",", captions.Select(c =>
			"{\"operation\":\"insert\",\"name\":\"" + c.Node + "\",\"parentName\":\"Main\",\"propertyName\":\"items\"," +
			"\"values\":{\"type\":\"crt.Button\",\"" + c.Property + "\":\"$Resources.Strings." + c.Key + "\"}}"));
		return ValidWebBody.Replace("[]/**SCHEMA_VIEW_CONFIG_DIFF*/", "[" + inserts + "]/**SCHEMA_VIEW_CONFIG_DIFF*/");
	}

	private static List<string> CaptionWarnings(PageValidateResponse response) =>
		(response.Validation.Warnings ?? []).Where(w => w.Contains("will not be registered")).ToList();

	[Test]
	[Description("Unregistered widget captions on several nodes produce one warning that states the rule once and lists every node, property and key.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldGroupUnresolvedCaptionWarnings_WhenSeveralCaptionsAreUnregistered() {
		// Arrange
		string body = BodyWithInsertedCaptions(
			("SaveButton", "caption", "SaveButton_caption"),
			("CancelButton", "caption", "CancelButton_caption"),
			("HelpButton", "tooltip", "HelpButton_tooltip"));

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		List<string> warnings = CaptionWarnings(response);
		warnings.Should().ContainSingle(because: "the three unresolved captions share one rule, reported once");
		string warning = warnings[0];
		Regex.Matches(warning, Regex.Escape(SchemaValidationService.InsertedWidgetCaptionClause)).Count.Should().Be(1,
			because: "the rule text must appear exactly once however many captions it applies to");
		warning.Should().Contain("3 view-node bindings", because: "the warning states how many bindings it lists");
		warning.Should().Contain("render raw", because: "the consequence of the missing registration stays in the warning");
		warning.Should().Contain("\n- 'SaveButton', 'caption', 'SaveButton_caption'",
			because: "every binding keeps its node, property and key");
		warning.Should().Contain("\n- 'CancelButton', 'caption', 'CancelButton_caption'",
			because: "every binding keeps its node, property and key");
		warning.Should().Contain("\n- 'HelpButton', 'tooltip', 'HelpButton_tooltip'",
			because: "the property name is kept per binding, not assumed to be caption");
		response.Valid.Should().BeTrue(because: "the caption check stays advisory on validate-page");
		response.Validation.ContentOk.Should().BeTrue(because: "grouping must not turn the advisory into a content failure");
	}

	[Test]
	[Description("The same unregistered key bound on two nodes is listed once per node, so no binding is dropped by the grouping.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldListEachBinding_WhenTwoNodesShareOneUnregisteredKey() {
		// Arrange
		string body = BodyWithInsertedCaptions(
			("FirstButton", "caption", "Shared_caption"),
			("SecondButton", "caption", "Shared_caption"));

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		string warning = CaptionWarnings(response).Should().ContainSingle(because: "one rule, one warning").Subject;
		warning.Should().Contain("'FirstButton', 'caption', 'Shared_caption'", because: "the first binding is listed");
		warning.Should().Contain("'SecondButton', 'caption', 'Shared_caption'", because: "the second binding of the same key is listed too");
	}

	[Test]
	[Description("A single unregistered caption still yields one warning carrying the rule, the node, the property and the key.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReportSingleUnresolvedCaption_WithRuleAndBinding() {
		// Arrange
		string body = BodyWithInsertedCaptions(("SaveButton", "caption", "SaveButton_caption"));

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		string warning = CaptionWarnings(response).Should().ContainSingle(because: "one binding, one warning").Subject;
		warning.Should().StartWith("1 view-node binding of a user-visible text property",
			because: "the count is stated in the singular for one binding");
		warning.Should().Contain(SchemaValidationService.InsertedWidgetCaptionClause, because: "the rule text is kept");
		warning.Should().EndWith("\n- 'SaveButton', 'caption', 'SaveButton_caption'", because: "the binding is listed last");
	}

	[Test]
	[Description("A node name carrying a newline cannot add a binding line to the grouped warning, and a long name is capped.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldSanitizeNodeNames_InGroupedCaptionWarning() {
		// Arrange
		string longName = new('N', 80);
		string body = BodyWithInsertedCaptions(
			("Evil\\n- 'Fake', 'caption', 'Forged_caption'", "caption", "Evil_caption"),
			(longName, "caption", "Long_caption"));

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		string warning = CaptionWarnings(response).Should().ContainSingle(because: "one rule, one warning").Subject;
		warning.Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal)).Should().Be(2,
			because: "the warning lists exactly the two bindings the body has, however the node names are spelled");
		warning.Should().Contain("'Evil - 'Fake', 'caption', 'Forged_caption'', 'caption', 'Evil_caption'",
			because: "the newline in the node name is replaced, so the forged text stays inside its own binding line");
		warning.Should().Contain(new string('N', 60) + "…", because: "a long node name is capped like in the per-occurrence form");
	}

	[Test]
	[Description("Fifty unregistered captions, the size of page that motivated grouping, still produce one warning that lists all fifty bindings.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldListEveryBinding_WhenFiftyCaptionsAreUnregistered() {
		// Arrange
		(string Node, string Property, string Key)[] captions = Enumerable.Range(1, 50)
			.Select(i => ($"Button{i}", "caption", $"Button{i}_caption"))
			.ToArray();
		string body = BodyWithInsertedCaptions(captions);

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		string warning = CaptionWarnings(response).Should().ContainSingle(because: "fifty bindings of one rule are one warning").Subject;
		warning.Should().StartWith("50 view-node bindings", because: "the warning states how many bindings it lists");
		warning.Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal)).Should().Be(50,
			because: "grouping shortens the rule text, never the list of bindings");
		foreach ((string node, string property, string key) in captions) {
			warning.Should().Contain($"\n- '{node}', '{property}', '{key}'", because: "no binding may be dropped from the list");
		}
	}

	[Test]
	[Description("A localizable key carrying a newline cannot add a binding line to the grouped warning.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldSanitizeKeys_InGroupedCaptionWarning() {
		// Arrange
		string insert = "{\"operation\":\"insert\",\"name\":\"SaveButton\",\"parentName\":\"Main\",\"propertyName\":\"items\"," +
			"\"values\":{\"type\":\"crt.Button\",\"caption\":\"#ResourceString(Evil\\n- 'Fake', 'caption', 'Forged_caption')#\"}}";
		string body = ValidWebBody.Replace("[]/**SCHEMA_VIEW_CONFIG_DIFF*/", "[" + insert + "]/**SCHEMA_VIEW_CONFIG_DIFF*/");

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		string warning = CaptionWarnings(response).Should().ContainSingle(because: "one rule, one warning").Subject;
		warning.Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal)).Should().Be(1,
			because: "the body has one binding, however its key is spelled");
		warning.Should().Contain("'SaveButton', 'caption', 'Evil - 'Fake'",
			because: "the newline in the key is replaced, so the forged text stays inside its own binding line");
	}

	[Test]
	[Description("Registered captions produce no caption warning, so grouping adds nothing for a clean page.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldNotWarn_WhenCaptionKeysAreRegistered() {
		// Arrange
		string body = BodyWithInsertedCaptions(
			("SaveButton", "caption", "SaveButton_caption"),
			("CancelButton", "caption", "CancelButton_caption"));

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(
			Body: body, Resources: "{\"SaveButton_caption\":\"Save\",\"CancelButton_caption\":\"Cancel\"}"));

		// Assert
		CaptionWarnings(response).Should().BeEmpty(because: "every caption key is registered through resources");
	}

	[TestCase("SCHEMA_DEPS")]
	[TestCase("SCHEMA_ARGS")]
	[TestCase("SCHEMA_VIEW_CONFIG_DIFF")]
	[TestCase("SCHEMA_VIEW_MODEL_CONFIG_DIFF")]
	[TestCase("SCHEMA_MODEL_CONFIG_DIFF")]
	[TestCase("SCHEMA_HANDLERS")]
	[TestCase("SCHEMA_CONVERTERS")]
	[TestCase("SCHEMA_VALIDATORS")]
	[Description("Both marker boundaries remain mandatory even when ordinary comments are allowed.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectMissingMarkerBoundary(string marker) {
		// Arrange
		string token = "/**" + marker + "*/";
		string body = ValidWebBody.Remove(ValidWebBody.IndexOf(token, StringComparison.Ordinal), token.Length);
		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));
		// Assert
		response.Valid.Should().BeFalse(because: "Creatio needs both markers to read and replace section contents");
	}

	[TestCase("[/* explanation */ {\"operation\": }]")]
	[TestCase("[/* explanation */ {\"operation\":\"insert\",\"name\":\"Button\",\"values\":{\"type\":\"crt.Button\",\"caption\":\"Not localized\"}}]")]
	[Description("Comment support does not bypass malformed JSON or diff semantic validation.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectInvalidCommentedContent(string content) {
		// Arrange
		string body = ValidWebBody.Replace("[]/**SCHEMA_VIEW_CONFIG_DIFF*/", content + "/**SCHEMA_VIEW_CONFIG_DIFF*/");
		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));
		// Assert
		response.Valid.Should().BeFalse(because: "comments must not suppress syntax or semantic failures");
	}

	[Test]
	[Description("Resources preserve comment-like strings and accept comments after trailing commas.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldAcceptCommentedResourcesAndTrailingComma() {
		// Arrange
		const string resources = "{\"Caption\":\"https://example.test/*text*/,]\", /* explanation */}";
		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: ValidWebBody, Resources: resources));
		// Assert
		response.Valid.Should().BeTrue(because: "native parsing handles comments and trailing commas without rewriting strings");
	}

	private static string WebBodyWithModel(string viewModelConfig, string modelConfig) =>
		"define(\"UsrPdsRepro_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/" + viewModelConfig + "/**SCHEMA_VIEW_MODEL_CONFIG*/, " +
		"modelConfig: /**SCHEMA_MODEL_CONFIG*/" + modelConfig + "/**SCHEMA_MODEL_CONFIG*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private const string PdsBindings = """{ "attributes": { "UsrName": { "modelConfig": { "path": "PDS.UsrName" } } } }""";

	[Test]
	[Description("validate-page has no base: a web body that declares every data source it binds passes without a data-source warning.")]
	public async System.Threading.Tasks.Task ValidatePage_WebBodyDeclaringItsDataSources_PassesWithoutWarning() {
		// Arrange
		string body = WebBodyWithModel(PdsBindings, """{ "dataSources": { "PDS": { "type": "crt.EntityDataSource" } }, "primaryDataSourceName": "PDS" }""");

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Valid.Should().BeTrue(because: $"the body declares PDS itself. Errors: {string.Join("; ", response.Validation.Errors ?? [])}");
		(response.Validation.Warnings ?? []).Should().NotContain(w => w.Contains("were not checked"),
			because: "nothing needed the inherited base, so the check ran completely");
	}

	[Test]
	[Description("validate-page has no base: a web body whose binding only the template could declare passes with a warning that the check did not run.")]
	public async System.Threading.Tasks.Task ValidatePage_WebBodyNeedingTheBase_WarnsThatTheCheckDidNotRun() {
		// Arrange
		string body = WebBodyWithModel(PdsBindings, """{ "dataSources": { "OtherDS": { "type": "crt.EntityDataSource" } } }""");

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Valid.Should().BeTrue(because: "the template may declare PDS, and validate-page cannot read it");
		response.Validation.Warnings.Should().Contain(w => w.Contains("PDS") && w.Contains("were not checked"),
			because: "a green validate-page must not be read as proof that PDS is declared");
	}

	[Test]
	[Description("validate-page has no base: a mobile body whose binding only the template could declare passes with a warning that the check did not run.")]
	public async System.Threading.Tasks.Task ValidatePage_MobileBodyNeedingTheBase_WarnsThatTheCheckDidNotRun() {
		// Arrange
		const string body = """
			{ "viewConfigDiff": [], "modelConfigDiff": [],
			  "viewModelConfigDiff": [ { "operation": "merge", "path": ["attributes"], "values": {
				"UsrName": { "modelConfig": { "path": "PDS.UsrName" } } } } ] }
			""";

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Valid.Should().BeTrue(
			because: $"the mobile template may declare PDS, and validate-page cannot read it. Errors: {string.Join("; ", response.Validation.Errors ?? [])}");
		response.Validation.Warnings.Should().Contain(w => w.Contains("PDS") && w.Contains("no inherited modelConfig is available"),
			because: "the mobile path must say the check did not run, as the web path does");
	}

	private static PageValidateTool CreateTool(IFileSystem? fileSystem = null, IDocumentedRequestCatalog? documented = null) => new(
		Substitute.For<IMobileComponentInfoCatalog>(),
		Substitute.For<IComponentInfoCatalog>(),
		fileSystem ?? new MockFileSystem(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
		documented ?? TestDocumentedRequests.Unavailable());

	private const string UndocumentedSend =
		"await sdk.HandlerChainService.instance.process({ type: \"crt.SecretInternalRequest\", $context: request.$context });";

	[Test]
	[Description("validate-page loads the documented requests of the given version and warns on an undocumented one in a page and in a client module")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldWarnOnUndocumentedRequest_FromTheVersionsDocumentedList() {
		// Arrange
		IDocumentedRequestCatalog documented = TestDocumentedRequests.Of("crt.HandleViewModelInitRequest");
		PageValidateTool tool = CreateTool(documented: documented);
		string page = ValidWebBody
			.Replace("[]/**SCHEMA_DEPS*/", "[\"@creatio-devkit/common\"]/**SCHEMA_DEPS*/")
			.Replace("()/**SCHEMA_ARGS*/", "(sdk)/**SCHEMA_ARGS*/")
			.Replace("[]/**SCHEMA_HANDLERS*/", "[{ request: \"crt.HandleViewModelInitRequest\", handler: async (request, next) => {\n"
				+ UndocumentedSend + "\nreturn next?.handle(request); } }]/**SCHEMA_HANDLERS*/");
		string module = "define(\"UsrTestModule\", [\"@creatio-devkit/common\"], function(sdk) {\n"
			+ "async function run(request) {\n" + UndocumentedSend + "\n}\nreturn { run };\n});";

		// Act
		PageValidateResponse pageResponse = await tool.ValidatePage(new PageValidateArgs(Body: page, Version: "8.2.1"));
		PageValidateResponse moduleResponse = await tool.ValidatePage(new PageValidateArgs(Body: module, Version: "8.2.1"));

		// Assert
		await documented.Received(2).LoadCachedAsync("8.2.1", Arg.Any<System.Threading.CancellationToken>());
		(pageResponse.Validation.Warnings ?? []).Should().Contain(w => w.Contains("crt.SecretInternalRequest"),
			because: "the page sends a request the version's documented list does not have");
		(moduleResponse.Validation.Warnings ?? []).Should().Contain(w => w.Contains("crt.SecretInternalRequest"),
			because: "a client module is linted with the same documented list");
		pageResponse.Valid.Should().BeTrue(because: "an undocumented request is a warning, never an error");
	}

	[Test]
	[Description("With a cold request cache validate-page returns the syntax diagnostics at once and never asks the registry chain for the network")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReturnSyntaxDiagnostics_WithoutTheNetwork_WhenTheRequestCacheIsCold() {
		// Arrange
		IRequestRegistryClient registryClient = Substitute.For<IRequestRegistryClient>();
		registryClient.TryGetCachedAsync(Arg.Any<string>(), Arg.Any<System.Threading.CancellationToken>())
			.Returns((ComponentRegistryFetchResult?)null);
		Clio.Command.McpServer.Knowledge.IKnowledgeGuidanceSource guidance =
			Substitute.For<Clio.Command.McpServer.Knowledge.IKnowledgeGuidanceSource>();
		PageValidateTool tool = CreateTool(documented: new DocumentedRequestCatalog(registryClient, guidance));
		string body = ValidWebBody.Replace("handlers: /**SCHEMA_HANDLERS*/[]", "handlers: /**SCHEMA_HANDLERS*/[{");

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(Body: body, Version: "8.2.1"));

		// Assert
		response.Valid.Should().BeFalse(because: "the body does not parse");
		(response.Validation.Errors ?? []).Should().NotBeEmpty(because: "the syntax diagnostics are returned");
		await registryClient.DidNotReceive().GetAsync(Arg.Any<string>(), Arg.Any<System.Threading.CancellationToken>());
	}

	[TestCase(false, TestName = "documented list unavailable: the rule is listed as skipped with the reason")]
	[TestCase(true, TestName = "documented list available: nothing is skipped")]
	[Description("validate-page says when undocumented-platform-api could not run, as lint-page does, instead of looking like a clean run")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldListSkippedRule_WhenTheDocumentedListIsUnavailable(bool available) {
		// Arrange
		PageValidateTool tool = CreateTool(documented: available
			? TestDocumentedRequests.Of("crt.HandleViewModelInitRequest")
			: TestDocumentedRequests.Unavailable());

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(Body: ValidWebBody, Version: "8.2.1"));

		// Assert
		if (available) {
			response.Skipped.Should().BeNull(because: "every rule ran");
			return;
		}
		response.Skipped.Should().ContainSingle(because: "only the documented-request rule depends on the cache")
			.Which.Should().Be(new LintPageSkippedRule(PageBodyAstLinter.RuleUndocumentedPlatformApi, "not loaded in this test"),
				because: "the response names the rule and the catalog's reason");
		response.Valid.Should().BeTrue(because: "a skipped advisory rule does not make the page invalid");
	}

	private static string BodyFilePath(string schemaName = "TestPage") =>
		Path.GetFullPath(Path.Combine("workspace", ".clio-pages", schemaName, "body.js"));

	[Test]
	[Description("Advertises the stable MCP tool name for validate-page.")]
	public void PageValidateTool_Should_Advertise_Stable_Tool_Name() {
		// Arrange

		// Act
		string toolName = PageValidateTool.ToolName;

		// Assert
		toolName.Should().Be("validate-page",
			because: "the MCP tool name must stay centralized on the production type");
	}

	[Test]
	[Description("Reads and validates the page body from body-file when no inline body is supplied.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldValidateFileContent_WhenBodyFileIsProvided() {
		// Arrange
		string bodyFile = BodyFilePath("ContactPageV2");
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(ValidWebBody)
		});
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "validate-page must consume the exact body file returned by get-page");
		response.Validation.Errors.Should().BeNullOrEmpty(
			because: "a well-formed body loaded from disk should validate the same as the inline body");
	}

	[Test]
	[Description("Prefers the inline body when both body and body-file are supplied, preserving the existing inline contract.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldPreferInlineBody_WhenBothBodySourcesAreProvided() {
		// Arrange
		PageValidateTool tool = CreateTool(new MockFileSystem());
		PageValidateArgs args = new(Body: ValidWebBody, BodyFile: "C:\\missing\\body.js");

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "body-file is a fallback and must not override a populated inline body");
	}

	[Test]
	[Description("Rejects a validate-page request that supplies neither inline body nor body-file with honest validation flags.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectRequest_WhenNoBodySourceIsProvided() {
		// Arrange
		PageValidateTool tool = CreateTool();
		PageValidateArgs args = new();

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "validation cannot run without page body content");
		response.Validation.MarkersOk.Should().BeFalse(
			because: "no body exists in which markers could be verified");
		response.Validation.JsSyntaxOk.Should().BeFalse(
			because: "missing JavaScript must not be reported as syntactically valid");
		response.Validation.ContentOk.Should().BeFalse(
			because: "missing content must not be reported as valid");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("body-file"),
			because: "the error must identify both supported body sources");
	}

	[Test]
	[Description("Reports a stable missing-file classification instead of treating the request as an empty JavaScript body.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReportMissingFile_WhenBodyFileDoesNotExist() {
		// Arrange
		string bodyFile = BodyFilePath("MissingPage");
		PageValidateTool tool = CreateTool(new MockFileSystem());
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a missing file cannot supply validation content");
		response.Validation.JsSyntaxOk.Should().BeFalse(
			because: "a file read failure is not a successful syntax check");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("not found"),
			because: "the caller needs a stable missing-file classification");
		response.Validation.Errors.Should().NotContain(error => error.Contains(bodyFile),
			because: "structured MCP failures must not disclose host filesystem paths");
	}

	[Test]
	[Description("Rejects a body-file containing only whitespace with an actionable file-specific diagnostic.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectFile_WhenBodyFileIsEmpty() {
		// Arrange
		string bodyFile = BodyFilePath("EmptyPage");
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new("   ")
		});
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "whitespace-only file content cannot be validated as a page body");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("empty"),
			because: "the diagnostic must distinguish an empty file from a missing one");
	}

	[Test]
	[Description("Rejects a zero-length body-file before opening it so Unix special files cannot block the MCP request.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectBodyFileBeforeOpen_WhenLengthIsZero() {
		// Arrange
		string bodyFile = BodyFilePath("ZeroLengthPage");
		var backingFileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(Array.Empty<byte>())
		});
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		fileSystem.Path.Returns(backingFileSystem.Path);
		fileSystem.FileInfo.Returns(backingFileSystem.FileInfo);
		fileSystem.File.Returns(Substitute.For<IFile>());
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "zero-length files cannot provide a page body");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("empty"),
			because: "the caller needs the stable empty-file classification");
		fileSystem.File.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == nameof(IFile.Open),
			because: "zero-length special files such as Unix FIFOs must be rejected before a blocking open");
	}

	[Test]
	[Description("Converts body-file access failures into a structured validation response instead of an MCP invocation error.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReturnStructuredFailure_WhenBodyFileCannotBeRead() {
		// Arrange
		string bodyFile = BodyFilePath("ProtectedPage");
		var backingFileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(ValidWebBody)
		});
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		fileSystem.Path.Returns(backingFileSystem.Path);
		fileSystem.FileInfo.Returns(backingFileSystem.FileInfo);
		IFile file = Substitute.For<IFile>();
		file.GetAttributes(Arg.Any<string>()).Returns(call => backingFileSystem.File.GetAttributes(call.Arg<string>()));
		file.Open(bodyFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)
			.Returns(_ => throw new UnauthorizedAccessException("access denied at C:\\secret"));
		fileSystem.File.Returns(file);
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "an unreadable file cannot supply validation content");
		response.Validation.Errors.Should().ContainSingle(error => error == "body-file could not be read.",
			because: "filesystem errors must remain actionable without leaking paths or provider exception text");
	}

	[Test]
	[Description("Rejects network body-file paths before touching the filesystem.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectBodyFile_WhenPathIsNetworkLocation() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: @"\\server\share\body.js");

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "an OpenWorld=false tool must not initiate network filesystem access");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("local path"),
			because: "the caller needs a stable explanation of the rejected path class");
		fileSystem.File.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == nameof(IFile.Open),
			because: "network paths must be rejected before any open attempt can negotiate remote credentials");
	}

	[Test]
	[Description("Rejects relative body-file paths so concurrent process working-directory changes cannot retarget a read.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectBodyFile_WhenPathIsRelative() {
		// Arrange
		PageValidateTool tool = CreateTool(new MockFileSystem());
		PageValidateArgs args = new(BodyFile: Path.Combine(".clio-pages", "TestPage", "body.js"));

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "an absolute path is required to preserve the exact get-page handoff across concurrent calls");
	}

	[Test]
	[Description("Rejects body-file over MCP HTTP before touching the filesystem.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectBodyFile_WhenHttpRequestIsActive() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		var httpContextAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
		var tool = new PageValidateTool(
			Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			fileSystem,
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			TestDocumentedRequests.Unavailable(),
			httpContextAccessor);
		PageValidateArgs args = new(BodyFile: BodyFilePath());

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "remote MCP callers must not gain a server-side local-file oracle");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("local stdio"),
			because: "the caller needs a stable explanation of the transport boundary");
		fileSystem.File.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == nameof(IFile.Open),
			because: "HTTP body-file requests must be rejected before any filesystem access");
	}

	[Test]
	[Description("Reads body-file over MCP HTTP when the host was started for a caller on the same machine.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReadBodyFile_WhenHttpHostSharesItsFiles() {
		// Arrange
		string bodyFile = BodyFilePath();
		ICredentialPassthroughToolGuard guard = Substitute.For<ICredentialPassthroughToolGuard>();
		guard.IsPassthroughActive.Returns(true);
		guard.AllowsHostFiles.Returns(true);
		var tool = new PageValidateTool(
			Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new MockFileSystem(new Dictionary<string, MockFileData> { [bodyFile] = new(ValidWebBody) }),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			TestDocumentedRequests.Unavailable(),
			new HttpContextAccessor { HttpContext = new DefaultHttpContext() },
			guard);

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(BodyFile: bodyFile));

		// Assert
		response.Valid.Should().BeTrue(because: "the caller sits at the machine whose file it names");
	}

	[Test]
	[Description("Accepts a regular body-file with a non-link reparse attribute, as used by cloud-backed files.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldAcceptBodyFile_WhenReparsePointIsNotLink() {
		// Arrange
		string bodyFile = BodyFilePath("LinkedBody");
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(ValidWebBody)
		});
		fileSystem.File.SetAttributes(bodyFile, FileAttributes.ReparsePoint);
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "cloud-backed regular files must remain valid inputs when they are not symbolic links");
	}

	[Test]
	[Description("Rejects a body-file that is itself a symbolic link before reading its target.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectBodyFile_WhenFileHasLinkTarget() {
		// Arrange
		string bodyFile = BodyFilePath("LinkedBody");
		var backingFileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(ValidWebBody)
		});
		IFileInfo linkedFile = Substitute.For<IFileInfo>();
		linkedFile.LinkTarget.Returns(BodyFilePath("TargetBody"));
		IFileInfoFactory fileInfoFactory = Substitute.For<IFileInfoFactory>();
		fileInfoFactory.New(bodyFile).Returns(linkedFile);
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		fileSystem.Path.Returns(backingFileSystem.Path);
		fileSystem.File.Returns(backingFileSystem.File);
		fileSystem.FileInfo.Returns(fileInfoFactory);
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "a symbolic link must not redirect validation to a different file");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("could not be read"),
			because: "symbolic links must produce the same path-safe structured failure as other unreadable files");
	}

	[Test]
	[Description("Rejects an oversized body-file before allocating or parsing its contents.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectBodyFile_WhenFileExceedsLimit() {
		// Arrange
		string bodyFile = BodyFilePath("OversizedPage");
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(new byte[PageValidateTool.MaxBodyFileBytes + 1])
		});
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "file input must not bypass the bounded MCP payload policy");
		response.Validation.Errors.Should().ContainSingle(error => error.Contains("byte limit"),
			because: "the caller needs an actionable size-limit diagnostic");
	}

	[Test]
	[Description("Accepts a valid body-file whose byte length is exactly the inclusive input limit.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldAcceptBodyFile_WhenFileIsExactlyAtLimit() {
		// Arrange
		string bodyFile = BodyFilePath("BoundaryPage");
		string body = ValidWebBody.PadRight(PageValidateTool.MaxBodyFileBytes, ' ');
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(Encoding.UTF8.GetBytes(body))
		});
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "the documented byte limit is inclusive and a valid body at that boundary must be parsed");
	}

	[Test]
	[Description("Detects a UTF-8 BOM before classifying and validating a mobile page body.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldValidateMobileBody_WhenBodyFileHasUtf8Bom() {
		// Arrange
		string bodyFile = BodyFilePath("BomMobilePage");
		const string body = "{\"viewConfigDiff\":[],\"viewModelConfigDiff\":[],\"modelConfigDiff\":[]}";
		byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(body)).ToArray();
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(bytes)
		});
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "body-file decoding should match normal text-file BOM detection before mobile/web classification");
	}

	[Test]
	[Description("Honors cancellation while reading a body-file before validation begins.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldCancelBodyFileRead_WhenRequestIsCancelled() {
		// Arrange
		string bodyFile = BodyFilePath("CancelledPage");
		var fileSystem = new MockFileSystem(new Dictionary<string, MockFileData> {
			[bodyFile] = new(ValidWebBody)
		});
		PageValidateTool tool = CreateTool(fileSystem);
		PageValidateArgs args = new(BodyFile: bodyFile);
		using var cancellation = new System.Threading.CancellationTokenSource();
		cancellation.Cancel();

		// Act
		System.Func<System.Threading.Tasks.Task> act = () =>
			tool.ValidatePage(args, cancellation.Token);

		// Assert
		await act.Should().ThrowAsync<System.OperationCanceledException>(
			because: "a cancelled MCP request must not continue reading and validating a file payload");
	}

	[Test]
	[Description("Returns valid for a well-formed mobile JSON body (plain JSON starting with '{') without AMD markers.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenBodyIsValidMobileJson_ReturnsValid() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBody = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [],
			  "modelConfigDiff": []
			}
			""";
		PageValidateArgs args = new(mobileBody, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a well-formed mobile JSON body with no disallowed keys should pass validation");
		response.Validation.MarkersOk.Should().BeTrue(
			because: "mobile pages have no AMD markers — MarkersOk should default to true");
		response.Validation.JsSyntaxOk.Should().BeTrue(
			because: "mobile pages have no JS syntax — JsSyntaxOk should default to true");
		response.Validation.ContentOk.Should().BeTrue(
			because: "a mobile body with no disallowed sections should pass content validation");
	}

	[Test]
	[Description("Returns invalid for a mobile JSON body that contains a 'validators' section.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileBodyContainsValidators_ReturnsInvalid() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBodyWithValidators = """
			{
			  "viewConfigDiff": [],
			  "validators": {}
			}
			""";
		PageValidateArgs args = new(mobileBodyWithValidators, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "mobile pages do not support validators — validate-page must reject the body");
		response.Validation.ContentOk.Should().BeFalse(
			because: "the 'validators' key is disallowed in mobile page bodies");
		response.Validation.Errors.Should().ContainSingle(e => e.Contains("validators"),
			because: "the error should identify the disallowed 'validators' key");
	}

	[Test]
	[Description("Returns invalid for a mobile JSON body that contains a 'handlers' section.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileBodyContainsHandlers_ReturnsInvalid() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBodyWithHandlers = """
			{
			  "viewConfigDiff": [],
			  "handlers": []
			}
			""";
		PageValidateArgs args = new(mobileBodyWithHandlers, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "mobile pages do not support handlers — validate-page must reject the body");
		response.Validation.ContentOk.Should().BeFalse(
			because: "the 'handlers' key is disallowed in mobile page bodies");
		response.Validation.Errors.Should().ContainSingle(e => e.Contains("handlers"),
			because: "the error should identify the disallowed 'handlers' key");
	}

	[Test]
	[Description("Returns invalid for a mobile JSON body that contains a 'converters' section.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileBodyContainsConverters_ReturnsInvalid() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBodyWithConverters = """
			{
			  "viewConfigDiff": [],
			  "converters": {}
			}
			""";
		PageValidateArgs args = new(mobileBodyWithConverters, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "mobile pages do not support custom converters — validate-page must reject the body");
		response.Validation.ContentOk.Should().BeFalse(
			because: "the 'converters' key is disallowed in mobile page bodies");
		response.Validation.Errors.Should().ContainSingle(e => e.Contains("converters"),
			because: "the error should identify the disallowed 'converters' key");
	}

	// Chart-widget validation moved to a registry-driven walk (SchemaValidationService.ValidateChartWidgetConfig
	// + ChartWidgetValidation) that needs the component catalog. It is unit-tested against a registry fixture in
	// SchemaValidationServiceTests; an end-to-end tool test would require stubbing IComponentInfoCatalog
	// (ComponentCatalogState.GlobalReferences + per-component References), which the substituted catalog here
	// does not provide — so the empty-catalog path is fail-open (no chart error) by design.

	[Test]
	[Description("Returns all errors when mobile body contains multiple disallowed sections.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileBodyContainsMultipleDisallowedSections_ReturnsAllErrors() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBodyWithMultiple = """
			{
			  "viewConfigDiff": [],
			  "handlers": [],
			  "validators": {}
			}
			""";
		PageValidateArgs args = new(mobileBodyWithMultiple, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeFalse(
			because: "both 'handlers' and 'validators' are disallowed in mobile pages");
		response.Validation.Errors!.Count.Should().Be(2,
			because: "each disallowed key should produce a distinct validation error");
	}

	[Test]
	[Description("Mobile path: warns when a label references a $Resources.Strings key that is not DS-auto-provided and is not present in the supplied resources argument.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileLabelResourceKeyMissingFromSuppliedResources_ReturnsWarning() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBody = """
			{
			  "viewConfigDiff": [
			    {"operation":"merge","name":"UsrName","values":{"type":"crt.Input","label":"$Resources.Strings.PDS_UsrName","control":"$UsrName"}}
			  ],
			  "viewModelConfigDiff": [
			    {"operation":"merge","path":["attributes"],"values":{"UsrName":{"modelConfig":{"path":"PDS.UsrName"}}}}
			  ]
			}
			""";
		// Empty resources object — required to opt the page into label-resource validation (parity with web flow).
		PageValidateArgs args = new(mobileBody, "{}");

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert — proves resources are threaded into mobile validation: the empty object opts in, the label-warning fires.
		response.Valid.Should().BeTrue(
			because: "missing label resources are warnings, not errors");
		response.Validation.Warnings.Should().NotBeNull(
			because: "the page validator must surface label-resource warnings on the mobile path when resources are supplied");
		response.Validation.Warnings!.Should().Contain(w => w.Contains("PDS_UsrName") && w.Contains("render blank"),
			because: "the platform auto-provides captions only under the attribute name 'UsrName', not under the path-with-underscores form 'PDS_UsrName'");
	}

	[Test]
	[Description("Mobile path: suppresses the label-warning when the resources argument supplies the referenced key — proves that args.Resources is threaded into mobile validation.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileLabelResourceKeyDeclaredInResources_ReturnsNoWarning() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBody = """
			{
			  "viewConfigDiff": [
			    {"operation":"merge","name":"UsrName","values":{"type":"crt.Input","label":"$Resources.Strings.PDS_UsrName","control":"$UsrName"}}
			  ],
			  "viewModelConfigDiff": [
			    {"operation":"merge","path":["attributes"],"values":{"UsrName":{"modelConfig":{"path":"PDS.UsrName"}}}}
			  ]
			}
			""";
		// Resources is a JSON object whose keys are resource names (matches PageValidateArgs.Resources contract used by web flow).
		string resources = """{"PDS_UsrName":"Name"}""";
		PageValidateArgs args = new(mobileBody, resources);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue();
		(response.Validation.Warnings ?? []).Should().NotContain(w => w.Contains("PDS_UsrName"),
			because: "the resource key is explicitly declared in args.Resources and must be honored on the mobile path");
	}

	[Test]
	[Description("Mobile path: the differ oracle surfaces a not-a-container error when a child insert targets a slot the in-diff parent does not declare (no auto-repair).")]
	public async System.Threading.Tasks.Task ValidatePage_WhenMobileInsertTargetsUndeclaredParentSlot_ReturnsInvalid() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string mobileBody = """
			{ "viewConfigDiff": [
				{ "operation": "insert", "name": "ProductsList", "parentName": "ProductsListContainer", "propertyName": "items",
					"values": { "type": "crt.List", "items": "$ProductsList" } },
				{ "operation": "insert", "name": "ProductsList_ListItem", "parentName": "ProductsList", "propertyName": "itemLayout",
					"values": { "type": "crt.ListItem", "title": "$PDS_Name" } }
			] }
			""";
		PageValidateArgs args = new(mobileBody, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert — the validator now reproduces the server error instead of injecting the missing slot.
		response.Valid.Should().BeFalse(
			because: "the differ rejects an insert into a slot the parent does not declare");
		response.Validation.Errors.Should().Contain(e => e.Contains("ProductsList") && e.Contains("is not a container for other items"),
			because: "the differ oracle must surface the faithful error for model analysis");
	}

	[Test]
	[Description("Routes AMD bodies through AMD validation (not mobile path) when body starts with 'define('.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenBodyIsAmd_UsesAmdValidation() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string amdBody =
			"define(\"UsrPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/{ return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageValidateArgs args = new(amdBody, null);

		// Act
		PageValidateResponse response = await tool.ValidatePage(args);

		// Assert
		response.Valid.Should().BeTrue(
			because: "a well-formed AMD body should pass all AMD validations");
		response.Validation.MarkersOk.Should().BeTrue(
			because: "the AMD body has all required markers in correct order");
		response.Validation.JsSyntaxOk.Should().BeTrue(
			because: "the AMD body is syntactically valid JavaScript");
	}

	[Test]
	[Description("Web path: rejects a syntactically valid AMD body whose handler calls an undeclared module-scope helper, so the Page Designer loss is caught before save")]
	public async System.Threading.Tasks.Task ValidatePage_WhenHandlerCallsUndeclaredHelper_ReturnsInvalid() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string amdBody =
			"define(\"UsrPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/{ return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[{ request: \"crt.HandleViewModelInitRequest\", " +
			"handler: async (request, next) => { await missingModuleHelper(request); return next?.handle(request); } }]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(amdBody, null));

		// Assert
		response.Valid.Should().BeFalse(
			because: "a missing module-scope helper causes a runtime ReferenceError even though the JavaScript is syntactically valid");
		response.Validation.ContentOk.Should().BeFalse(
			because: "undefined handler calls are blocking content findings before update-page or sync-pages can save the body");
		response.Validation.Errors.Should().Contain(e => e.Contains("undefined-section-call") && e.Contains("missingModuleHelper"),
			because: "the MCP response must expose both the stable rule id and the missing helper name");
	}

	[Test]
	[Description("Web path: scopes the registry-driven chart-widget validation to the explicit version argument.")]
	public async System.Threading.Tasks.Task ValidatePage_WhenVersionProvided_ScopesChartCatalogToThatVersion() {
		// Arrange
		IComponentInfoCatalog webCatalog = Substitute.For<IComponentInfoCatalog>();
		PageValidateTool tool = new(Substitute.For<IMobileComponentInfoCatalog>(), webCatalog, new MockFileSystem(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()), TestDocumentedRequests.Unavailable());
		string amdBody =
			"define(\"UsrPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
			"function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/{ return { " +
			"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
			"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
			"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
			"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
			"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageValidateArgs args = new(amdBody, null, "8.1.5");

		// Act
		await tool.ValidatePage(args);

		// Assert
		string requestedVersion = (string)webCatalog.ReceivedCalls()
			.Single(c => c.GetMethodInfo().Name == nameof(IComponentInfoCatalog.LoadAsync))
			.GetArguments()[0];
		requestedVersion.Should().Be("8.1.5",
			because: "validate-page must scope its chart-widget pre-flight check to the version the agent passed");
	}

	[Test]
	[Description("A client module body (a define() with no page-schema markers) is linted with the code-quality rules and gets no page rule.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldLintClientModule_WhenBodyHasNoPageMarkers() {
		// Arrange
		string moduleBody =
			"define(\"UsrDemoModule\", [\"@creatio-devkit/common\"], function(sdk) {\n" +
			"  async function save($context) { try { await $context.save(); } catch (e) { console.error(e); } }\n" +
			"  return { save: save };\n" +
			"});";

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: moduleBody));

		// Assert
		response.Valid.Should().BeTrue(because: "a code-quality finding is a warning and a module has no page markers to miss");
		response.Validation.Errors.Should().BeNull(because: "no page rule applies to a client module");
		response.Validation.Warnings.Should().ContainSingle(w => w.Contains(PageBodyAstLinter.RuleCatchLogOnly),
			because: "the module's log-only catch block is reported the way it is on a page");
		response.Validation.Warnings[0].Should().Be(PageValidateTool.ClientModuleNote,
			because: "a caller must be able to tell a module result from a page result");
	}

	[Test]
	[Description("validate-page returns the designer-readonly-binding warnings of a page with bound read-only rules, and the page stays valid.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReturnDesignerReadonlyWarnings_WithoutRejectingThePage() {
		// Arrange
		string body = PageBodyAstLinterQualityTests.Fixture("UsrDemoLine_FormPage.js", "PageLintPoRetest");

		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Validation.MarkersOk.Should().BeTrue(because: "the fixture is a complete page body");
		(response.Validation.Errors ?? []).Should().NotContain(e => e.Contains(PageBodyAstLinter.RuleDesignerReadonlyBinding),
			because: "a bound read-only rule is a warning, never an error");
		response.Validation.Warnings.Count(w => w.Contains(PageBodyAstLinter.RuleDesignerReadonlyBinding)).Should().Be(3,
			because: "UsrAmount, UsrStatus and UsrComment bind readonly to an attribute");
	}

	[TestCase("const a = 1;")]
	[TestCase("define(\"UsrX\", []);")]
	[TestCase("define(\"UsrX_FormPage\", [], function() { return { viewConfigDiff: [], handlers: [], converters: {}, validators: {} }; });")]
	[TestCase("define(\"UsrX_FormPage\", [], function() { const schema = { viewConfigDiff: [], handlers: [], converters: {}, validators: {} }; return schema; });")]
	[Description("A body without page-schema markers that is not a client module - a plain script, a define without a factory, a page that lost its markers - goes down the page path and fails on the markers.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReportMissingMarkers_WhenBodyIsNotAClientModule(string body) {
		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Valid.Should().BeFalse(because: "a body that is not a client module is validated as a page");
		response.Validation.MarkersOk.Should().BeFalse(because: "the page path reports the missing page-schema markers");
		(response.Validation.Warnings ?? []).Should().NotContain(PageValidateTool.ClientModuleNote,
			because: "the body was not validated as a client module");
	}

	[Test]
	[Description("A client-module body that does not parse goes down the page path, which reports the syntax error.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldReportSyntaxError_WhenModuleBodyDoesNotParse() {
		// Act
		PageValidateResponse response = await CreateTool().ValidatePage(
			new PageValidateArgs(Body: "define(\"UsrDemoModule\", [], function() { return {"));

		// Assert
		response.Valid.Should().BeFalse(because: "a body that does not parse is not valid");
		response.Validation.JsSyntaxOk.Should().BeFalse(because: "the syntax error is what is wrong with it");
	}

	private static string IndicatorInsert(string name, string filterItems) =>
		"{\"operation\":\"insert\",\"name\":\"" + name + "\","
		+ "\"values\":{\"type\":\"crt.IndicatorWidget\",\"config\":{\"data\":{\"providing\":{\"schemaName\":\"Case\","
		+ "\"filters\":{\"filter\":{\"filterType\":6,\"logicalOperation\":0,\"rootSchemaName\":\"Case\",\"items\":{"
		+ filterItems + "}}}}}}}}";

	private static string BodyWithInserts(params string[] inserts) =>
		ValidWebBody.Replace("[]/**SCHEMA_VIEW_CONFIG_DIFF*/", "[" + string.Join(",", inserts) + "]/**SCHEMA_VIEW_CONFIG_DIFF*/");

	private static string BodyWithIndicatorInFilter(string rightExpressions) =>
		BodyWithInserts(IndicatorInsert("OpenCritical", "\"PriorityIsCritical\":{\"filterType\":4,\"comparisonType\":3,"
			+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"Priority\"},"
			+ "\"rightExpressions\":" + rightExpressions + "}"));

	private const string CriticalPriority =
		"{\"expressionType\":2,\"parameter\":{\"dataValueType\":10,\"value\":\"ae6c95b8-0000-0000-0000-000000000001\"}}";

	[Test]
	[Description("ENG-110748: an in filter whose rightExpressions is a keyed map fails validation and the error names the leaf; the array shape passes.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectInFilter_WhenRightExpressionsIsNotAnArray() {
		// Arrange
		PageValidateTool tool = CreateTool();

		// Act
		PageValidateResponse keyed = await tool.ValidatePage(
			new PageValidateArgs(Body: BodyWithIndicatorInFilter("{\"c1\":" + CriticalPriority + "}")));
		PageValidateResponse array = await tool.ValidatePage(
			new PageValidateArgs(Body: BodyWithIndicatorInFilter("[" + CriticalPriority + "]")));

		// Assert
		keyed.Valid.Should().BeFalse(because: "the saved metric would show 0");
		keyed.Validation.Errors.Should().Contain(
			"OpenCritical.values.config.data.providing.filters.filter.items.PriorityIsCritical: an in filter (filterType 4) "
				+ "needs 'rightExpressions' as a non-empty array of expressions, got an object",
			because: "the error names the leaf and the shape that works");
		(array.Validation.Errors ?? []).Should().NotContain(e => e.Contains("rightExpressions"),
			because: "an array of values is the shape the runtime builds");
	}

	[Test]
	[Description("ENG-110748: a list's predefined filter is checked like a widget filter, so an in filter with a keyed map there fails validation and the error names its path.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldRejectInFilter_InAListPredefinedFilter() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string body = ValidWebBody.Replace("[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
			"[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{\"Grid_PredefinedFilter\":{\"value\":"
			+ "{\"filterType\":6,\"logicalOperation\":0,\"rootSchemaName\":\"Case\",\"items\":{\"PriorityIsCritical\":"
			+ "{\"filterType\":4,\"comparisonType\":3,\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"Priority\"},"
			+ "\"rightExpressions\":{\"c1\":" + CriticalPriority + "}}}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/");

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Valid.Should().BeFalse(because: "the list would send a filter the server cannot build");
		response.Validation.Errors.Should().Contain(
			"viewModelConfigDiff[0].values.Grid_PredefinedFilter.value.items.PriorityIsCritical: an in filter (filterType 4) "
				+ "needs 'rightExpressions' as a non-empty array of expressions, got an object",
			because: "the error names the leaf and the shape that works");
	}

	[Test]
	[Description("ENG-110748: a model-diff merge that changes only one value of an inherited filter passes, since the page merges it deep.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldAcceptAMerge_ThatChangesPartOfAnInheritedFilter() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string body = ValidWebBody.Replace("[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
			"[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{\"OpenCases\":{\"modelConfig\":{\"aggregationConfig\":"
			+ "{\"filter\":{\"items\":{\"PriorityIsCritical\":{\"rightExpression\":" + CriticalPriority + "}}}}}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/");

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		body.Should().Contain("PriorityIsCritical", because: "the filter must really be in the validated body");
		(response.Validation.Errors ?? []).Should().NotContain(error => error.Contains("PriorityIsCritical"),
			because: "refusing a partial merge would block a page that works");
	}

	[Test]
	[Description("Broken filter leaves across all widgets of a body are listed at most ten times, with one line counting the rest, so the response does not grow with the number of widgets.")]
	public async System.Threading.Tasks.Task ValidatePage_ShouldListAtMostTenFilterShapeErrors_AcrossWidgets() {
		// Arrange
		PageValidateTool tool = CreateTool();
		string brokenLeaves = string.Join(",", Enumerable.Range(1, 6).Select(index => $"\"L{index}\":{{\"filterType\":2}}"));
		string body = BodyWithInserts(IndicatorInsert("First", brokenLeaves), IndicatorInsert("Second", brokenLeaves));

		// Act
		PageValidateResponse response = await tool.ValidatePage(new PageValidateArgs(Body: body));

		// Assert
		response.Validation.Errors.Should().ContainSingle(error => error == "2 more stored filters with a broken shape are not listed.",
			because: "twelve broken leaves in two widgets give ten listed errors and one count line");
		response.Validation.Errors.Count(error => error.Contains("an is-null filter (filterType 2)")).Should().Be(10,
			because: "only the first ten broken leaves of the whole body are listed");
	}
}
