namespace Clio.Tests.Command;

using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageCreateCommandTests
{
	private const string TestBase = "http://test";
	private const string TemplateUId = "f691e828-0b36-42a7-898f-c337e9af67d0";
	private const string TemplateName = "BlankPageTemplate";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string SaveSchemaUrl = TestBase + "/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string GetSchemaUrl = TestBase + "/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string PackageUId = "aa000000-0000-0000-0000-000000000001";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ISchemaTemplateCatalog _catalog;
	private ILogger _logger;
	private PageCreateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_catalog = Substitute.For<ISchemaTemplateCatalog>();
		_logger = Substitute.For<ILogger>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>())
			.Returns("""
				{"success": true, "schema": {"localizableStrings": [
					{"name": "DefaultPageTitle", "values": [{"cultureName": "en-US", "value": "Page title"}]},
					{"name": "SaveButton", "values": [{"cultureName": "en-US", "value": "Save"}]}
				]}}
				""");
		_catalog.FindTemplate(TemplateName).Returns(new PageTemplateInfo {
			UId = TemplateUId,
			Name = TemplateName,
			Title = "Blank page",
			GroupName = "Page",
			SchemaType = 9
		});
		_command = new PageCreateCommand(_applicationClient, _serviceUrlBuilder, _catalog, _logger,
			Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>());
	}

	[Test]
	public void TryCreatePage_Rejects_Missing_Schema_Name() {
		PageCreateOptions options = new() { Template = TemplateName, PackageName = "Custom" };

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Success.Should().BeFalse();
		response.Error.Should().Contain("schema-name");
	}

	[Test]
	public void TryCreatePage_Rejects_Malformed_Schema_Name() {
		PageCreateOptions options = new() { SchemaName = "1InvalidName", Template = TemplateName, PackageName = "Custom" };

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("schema-name must start with a letter");
	}

	[Test]
	public void TryCreatePage_Rejects_Missing_Template() {
		PageCreateOptions options = new() { SchemaName = "UsrDemo_BlankPage", PackageName = "Custom" };

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("template is required");
	}

	[Test]
	public void TryCreatePage_Rejects_Missing_Package_Name() {
		PageCreateOptions options = new() { SchemaName = "UsrDemo_BlankPage", Template = TemplateName };

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("package-name");
	}

	[Test]
	public void TryCreatePage_Rejects_Unknown_Template() {
		_catalog.FindTemplate("NoSuchTemplate").Returns((PageTemplateInfo)null);
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = "NoSuchTemplate",
			PackageName = "Custom"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("is not supported").And.Contain("list-page-templates");
	}

	[Test]
	public void TryCreatePage_Rejects_Missing_Package() {
		StubSelectQueryResponse(SelectQueryUrl, """{"success": true, "rows": []}""");
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "DoesNotExist"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("DoesNotExist").And.Contain("not found");
	}

	[Test]
	public void TryCreatePage_Rejects_Duplicate_Schema_Name() {
		Queue<string> responses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": [{"UId": "11111111-2222-3333-4444-555555555555"}]}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => responses.Dequeue());
		PageCreateOptions options = new() {
			SchemaName = "UsrExisting_Page",
			Template = TemplateName,
			PackageName = "Custom"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("already exists");
	}

	// A command whose client keeps the status: GetSchema and SaveSchema go through SendKeepingStatus.
	private PageCreateCommand KeepingStatusCommand(SiteHttpResponse getSchema, SiteHttpResponse saveSchema) {
		IApplicationClient client = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		client.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(_ => selectResponses.Dequeue());
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(call => call.ArgAt<string>(1) == SaveSchemaUrl ? saveSchema : getSchema);
		return new PageCreateCommand(client, _serviceUrlBuilder, _catalog, _logger,
			Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>());
	}

	private static PageCreateOptions DemoPageOptions() => new() {
		SchemaName = "UsrDemo_BlankPage", Template = TemplateName, PackageName = "Custom", Caption = "Demo page"
	};

	private const string TemplateSchemaAnswer = """{"success": true, "schema": {"localizableStrings": []}}""";

	[TestCase(200, """{"success": false, "errorInfo": {"message": "Schema name is not unique"}}""",
		"Schema name is not unique", "json", TestName = "TryCreatePage_ShouldRecordTheSiteAnswer_WhenTheSaveIsRefused")]
	[TestCase(500, "<html><title>500 - Internal server error.</title></html>", null, "html",
		TestName = "TryCreatePage_ShouldRecordTheSiteAnswer_WhenTheSaveIsAnsweredWithAnHtmlPage")]
	[TestCase(502, "", null, "empty", TestName = "TryCreatePage_ShouldRecordTheSiteAnswer_WhenTheSaveIsEmpty")]
	public void TryCreatePage_ShouldRecordTheSiteAnswer(int status, string body, string message, string kind) {
		// Arrange
		PageCreateCommand command = KeepingStatusCommand(new SiteHttpResponse(200, TemplateSchemaAnswer),
			new SiteHttpResponse(status, body));
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = command.TryCreatePage(DemoPageOptions(), out PageCreateResponse response);

		// Assert
		result.Should().BeFalse();
		response.Success.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(status, message, null, kind),
			because: "the failed create reports what the site answered to its save");
	}

	[TestCase(413, """{"success": false, "errorInfo": {"message": "Too large"}}""", true, false,
		TestName = "TryCreatePage_ShouldNotProve_WhenA413CarriesTheDesignersEnvelope")]
	[TestCase(413, "<html>Request Entity Too Large</html>", true, true,
		TestName = "TryCreatePage_ShouldProveNothingSaved_WhenTheDeclaredSaveIsRefusedWithAPage")]
	[TestCase(500, "", true, false, TestName = "TryCreatePage_ShouldNotProve_WhenTheSaveIsAnswered500")]
	[TestCase(413, "", false, false, TestName = "TryCreatePage_ShouldNotProve_WhenTheCaptureIsNotDeclared")]
	[TestCase(401, "<html>Unauthorized</html>", true, false, TestName = "TryCreatePage_ShouldNotProve_WhenA401PageAnswers")]
	[TestCase(403, "<html>Forbidden</html>", true, false, TestName = "TryCreatePage_ShouldNotProve_WhenA403PageAnswers")]
	[Description("The save is create-page's one write: in its declared capture a refusal without processing proves nothing was saved")]
	public void TryCreatePage_ShouldProveNothingSaved_OnlyWhenProven(int status, string body, bool declared, bool proves) {
		// Arrange
		PageCreateCommand command = KeepingStatusCommand(new SiteHttpResponse(200, TemplateSchemaAnswer),
			new SiteHttpResponse(status, body));
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: declared);

		// Act
		bool result = false;
		System.Action act = () => result = command.TryCreatePage(DemoPageOptions(), out _);

		// Assert
		act.Should().NotThrow();
		result.Should().BeFalse();
		capture.Last.Status.Should().Be(status);
		capture.LastProvesNothingApplied.Should().Be(proves);
	}

	[Test]
	public void TryCreatePage_ShouldRecordTheSiteAnswer_WhenTheTemplateLoadIsRefused() {
		// Arrange
		PageCreateCommand command = KeepingStatusCommand(
			new SiteHttpResponse(403, """{"success": false, "errorInfo": {"message": "No rights to read the template"}}"""),
			new SiteHttpResponse(200, """{"success": true}"""));
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = command.TryCreatePage(DemoPageOptions(), out _);

		// Assert
		result.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(403, "No rights to read the template", null,
			SiteResponse.JsonBody));
		capture.LastProvesNothingApplied.Should().BeFalse(
			because: "only the save's refusal is recorded as the sole write's");
	}

	[Test]
	public void TryCreatePage_ShouldRecordNothing_WhenTheSaveSucceeds() {
		// Arrange
		PageCreateCommand command = KeepingStatusCommand(new SiteHttpResponse(200, TemplateSchemaAnswer),
			new SiteHttpResponse(200, """{"success": true}"""));
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = command.TryCreatePage(DemoPageOptions(), out _);

		// Assert
		result.Should().BeTrue();
		capture.Last.Should().BeNull();
	}

	[Test]
	public void TryCreatePage_Happy_Path_Posts_SaveSchema_And_Returns_SchemaUId() {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom",
			Caption = "Demo page"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeTrue();
		response.Success.Should().BeTrue();
		response.SchemaName.Should().Be("UsrDemo_BlankPage");
		response.SchemaUId.Should().NotBeNullOrWhiteSpace();
		response.TemplateName.Should().Be(TemplateName);
		response.PackageUId.Should().Be(PackageUId);
		response.Caption.Should().Be("Demo page");
		response.SchemaType.Should().Be(9);
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains(TemplateUId)
				&& s.Contains("\"extendParent\":false")
				&& s.Contains("\"group\":\"Page\"")
				&& s.Contains("\"DefaultPageTitle\"")
				&& s.Contains("\"SaveButton\"")));
		_applicationClient.Received(1).ExecutePostRequest(GetSchemaUrl,
			Arg.Is<string>(s => s.Contains(TemplateUId) && s.Contains("\"useFullHierarchy\":false")));
	}

	private PageCreateCommand CommandWithDesignPackage(string designPackageUId, bool throws = false) {
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		if (throws) {
			hierarchyClient.GetDesignPackageUId(Arg.Any<string>())
				.Returns(_ => throw new System.InvalidOperationException("probe failed"));
		} else {
			hierarchyClient.GetDesignPackageUId(Arg.Any<string>()).Returns(designPackageUId);
		}
		return new PageCreateCommand(_applicationClient, _serviceUrlBuilder, _catalog, _logger,
			Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>(), hierarchyClient);
	}

	private void StubHappyPathSelectAndSave() {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
	}

	[Test]
	[Description("When the app design package differs from the chosen package, create-page surfaces designPackageUId + willCreateReplacingInDesignPackage and a note pointing to target-schema-uid.")]
	public void TryCreatePage_WhenChosenPackageIsNotDesignPackage_WarnsAboutSplit() {
		StubHappyPathSelectAndSave();
		PageCreateCommand command = CommandWithDesignPackage(designPackageUId: "design-pkg-uid");
		PageCreateOptions options = new() { SchemaName = "UsrDemo_BlankPage", Template = TemplateName, PackageName = "Custom" };

		bool result = command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeTrue(response.Error);
		response.WillCreateReplacingInDesignPackage.Should().BeTrue();
		response.DesignPackageUId.Should().Be("design-pkg-uid");
		response.Note.Should().Contain("target-schema-uid=" + response.SchemaUId);
	}

	[Test]
	[Description("When the chosen package IS the design package there is no split, so no warning is emitted.")]
	public void TryCreatePage_WhenChosenPackageIsDesignPackage_NoWarning() {
		StubHappyPathSelectAndSave();
		PageCreateCommand command = CommandWithDesignPackage(designPackageUId: PackageUId);
		PageCreateOptions options = new() { SchemaName = "UsrDemo_BlankPage", Template = TemplateName, PackageName = "Custom" };

		bool result = command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeTrue(response.Error);
		response.WillCreateReplacingInDesignPackage.Should().BeNull();
		response.DesignPackageUId.Should().BeNull();
	}

	[Test]
	[Description("The design-package probe is best-effort: a failure must not fail page creation.")]
	public void TryCreatePage_WhenDesignPackageProbeThrows_StillSucceeds() {
		StubHappyPathSelectAndSave();
		PageCreateCommand command = CommandWithDesignPackage(designPackageUId: null, throws: true);
		PageCreateOptions options = new() { SchemaName = "UsrDemo_BlankPage", Template = TemplateName, PackageName = "Custom" };

		bool result = command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeTrue(response.Error);
		response.WillCreateReplacingInDesignPackage.Should().BeNull();
	}

	[Test]
	public void TryCreatePage_Rejects_Caption_Whose_Script_Mismatches_Resolved_Culture() {
		// Arrange — resolve the profile culture to the Latin-script en-US, then pass a Cyrillic caption.
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver enUsResolver =
			Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>();
		enUsResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("en-US");
		PageCreateCommand command = new(_applicationClient, _serviceUrlBuilder, _catalog, _logger, enUsResolver);
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom",
			Caption = "Замовлення"
		};

		// Act
		bool result = command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeFalse("because a Cyrillic caption must not be stored under the Latin-script en-US culture (ENG-91044)");
		response.Error.Should().Contain("en-US", "because the failure must name the culture whose value is in the wrong script");
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[Test]
	public void TryCreatePage_Copies_Template_Localizable_Strings_To_SaveSchema_Payload() {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		string savePayload = null;
		_applicationClient.When(client => client.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()))
			.Do(call => savePayload = call.ArgAt<string>(1));
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_FormPage",
			Template = TemplateName,
			PackageName = "Custom",
			Caption = "Demo page"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeTrue(response.Error);
		JArray localizableStrings = (JArray)JObject.Parse(savePayload)["localizableStrings"];
		localizableStrings.Select(item => item["name"]!.ToString())
			.Should().BeEquivalentTo(["DefaultPageTitle", "SaveButton"],
				because: "SaveSchema deletes schema-level strings omitted from the request, so create-page must seed template resources");
	}

	[Test]
	public void TryCreatePage_Surface_Save_Error_From_DesignerService() {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false, "errorInfo": {"message": "schema name conflict"}}""");
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Success.Should().BeFalse();
		response.Error.Should().Be("schema name conflict");
	}

	[Test]
	public void TryCreatePage_Resolves_Entity_Schema_When_Provided() {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": [{"UId": "cccccccc-cccc-cccc-cccc-cccccccccccc"}]}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom",
			EntitySchemaName = "UsrDemoEntity"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeTrue();
		response.EntitySchemaName.Should().Be("UsrDemoEntity");
		response.EntitySchemaUId.Should().Be("cccccccc-cccc-cccc-cccc-cccccccccccc");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains("dependsOn") && s.Contains("cccccccc-cccc-cccc-cccc-cccccccccccc")));
		_applicationClient.Received(1).ExecutePostRequest(SelectQueryUrl,
			Arg.Is<string>(s => s.Contains("UsrDemoEntity") && s.Contains("ExtendParent")));
	}

	[Test]
	[Description("With entity-schema-name a web page asks the seeder for the template's binding and saves a body that binds the primary data source PDS to the entity (GH-1839).")]
	public void TryCreatePage_Seeds_Primary_Data_Source_For_Entity() {
		// Arrange
		IPageEntityDataSourceSeeder seeder = Substitute.For<IPageEntityDataSourceSeeder>();
		seeder.BuildSeed(TemplateUId, PackageUId, "UsrDemoEntity").Returns(
			PageEntityDataSourceSeeder.BuildFromTemplateModelConfig(
				new System.Text.Json.Nodes.JsonObject { ["dataSources"] = new System.Text.Json.Nodes.JsonObject() },
				"UsrDemoEntity"));

		// Act
		(bool result, PageCreateResponse response, string body) = CreateEntityBoundPage(seeder);

		// Assert
		result.Should().BeTrue(response.Error);
		seeder.Received(1).BuildSeed(TemplateUId, PackageUId, "UsrDemoEntity");
		response.PrimaryDataSourceName.Should().Be("PDS", because: "a template without a primary data source gets PDS as primary");
		response.DataSourceName.Should().Be("PDS", because: "PDS is the data source bound to the entity");
		response.Note.Should().BeNull(because: "the template was read");
		body.Should().StartWith("define(\"UsrDemo_FormPage\"", because: "the page is saved with a full diff-form body");
		string modelConfigDiff = ReadModelConfigDiff(body);
		modelConfigDiff.Should().Contain("\"primaryDataSourceName\": \"PDS\"",
			because: "components bound to the primary data source need it to be named");
		modelConfigDiff.Should().Contain("\"entitySchemaName\": \"UsrDemoEntity\"",
			because: "PDS must be bound to the requested entity");
	}

	[Test]
	[Description("A list-template seed binds PDS to the entity without making it primary (GH-1839).")]
	public void TryCreatePage_Binds_List_Data_Source_Without_Making_It_Primary() {
		// Arrange
		IPageEntityDataSourceSeeder seeder = Substitute.For<IPageEntityDataSourceSeeder>();
		seeder.BuildSeed(TemplateUId, PackageUId, "UsrDemoEntity").Returns(
			PageEntityDataSourceSeeder.BuildFromTemplateModelConfig(
				(System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
					"""{"dataSources":{"PDS":{"type":"crt.EntityDataSource","scope":"viewElement","config":{}}}}""")!,
				"UsrDemoEntity"));

		// Act
		(bool result, PageCreateResponse response, string body) = CreateEntityBoundPage(seeder);

		// Assert
		result.Should().BeTrue(response.Error);
		response.DataSourceName.Should().Be("PDS", because: "the template's list source is the one bound to the entity");
		response.PrimaryDataSourceName.Should().BeNull(because: "the list template's PDS is a viewElement source, not the primary one");
		string modelConfigDiff = ReadModelConfigDiff(body);
		modelConfigDiff.Should().Contain("\"entitySchemaName\": \"UsrDemoEntity\"",
			because: "the list source must be bound to the requested entity");
		modelConfigDiff.Should().NotContain("primaryDataSourceName",
			because: "making the list source primary would change how the list page loads its data");
	}

	[Test]
	[Description("A seed with a warning (unreadable template) saves an empty body and reports the warning as the note (GH-1839).")]
	public void TryCreatePage_Saves_Empty_Body_And_Note_When_Seed_Has_Warning() {
		// Arrange
		IPageEntityDataSourceSeeder seeder = Substitute.For<IPageEntityDataSourceSeeder>();
		PageEntityDataSourceSeed unbound = PageEntityDataSourceSeeder.Unbound("UsrDemoEntity", "Could not read the template's model config (designer down)");
		seeder.BuildSeed(TemplateUId, PackageUId, "UsrDemoEntity").Returns(unbound);

		// Act
		(bool result, PageCreateResponse response, string body) = CreateEntityBoundPage(seeder);

		// Assert
		result.Should().BeTrue(because: "an unreadable template never fails page creation");
		body.Should().BeEmpty(because: "nothing is bound when the template shape is unknown");
		response.DataSourceName.Should().BeNull(because: "no data source was bound");
		response.PrimaryDataSourceName.Should().BeNull(because: "no data source was bound");
		response.Note.Should().Be(unbound.Warning, because: "the caller must learn why the entity was not bound");
	}

	[Test]
	[Description("Without a seeder the template shape is unknown, so nothing is bound and the note says so (GH-1839).")]
	public void TryCreatePage_Binds_Nothing_When_No_Seeder_Is_Registered() {
		// Act
		(bool result, PageCreateResponse response, string body) = CreateEntityBoundPage(seeder: null);

		// Assert
		result.Should().BeTrue(response.Error);
		body.Should().BeEmpty(because: "a blind primary PDS would be wrong for the list template");
		response.PrimaryDataSourceName.Should().BeNull(because: "no data source was bound");
		response.Note.Should().Contain("no data source was bound to 'UsrDemoEntity'",
			because: "the caller must learn the entity reached the dependencies only");
	}

	private (bool Result, PageCreateResponse Response, string Body) CreateEntityBoundPage(IPageEntityDataSourceSeeder seeder) {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": [{"UId": "cccccccc-cccc-cccc-cccc-cccccccccccc"}]}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		string savePayload = null;
		_applicationClient.When(client => client.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()))
			.Do(call => savePayload = call.ArgAt<string>(1));
		PageCreateCommand command = new(_applicationClient, _serviceUrlBuilder, _catalog, _logger,
			Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>(), dataSourceSeeder: seeder);
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_FormPage",
			Template = TemplateName,
			PackageName = "Custom",
			EntitySchemaName = "UsrDemoEntity"
		};
		bool result = command.TryCreatePage(options, out PageCreateResponse response);
		string body = savePayload is null ? null : JObject.Parse(savePayload)["body"]!.ToString();
		return (result, response, body);
	}

	private static string ReadModelConfigDiff(string body) =>
		((JArray)new PageSchemaBodyParser().Parse(body).ModelConfigDiff).ToString();

	[Test]
	[Description("A mobile page with entity-schema-name keeps the empty body and says that no data source was added (GH-1839).")]
	public void TryCreatePage_Does_Not_Seed_Data_Source_For_Mobile_Page() {
		// Arrange
		_catalog.FindTemplate("BaseMobilePageTemplate").Returns(new PageTemplateInfo {
			UId = "a6a776d7-4415-4726-bf63-a1f19edef6e7", Name = "BaseMobilePageTemplate",
			Title = "Record page mobile", GroupName = "MobilePage", SchemaType = 10
		});
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": [{"UId": "cccccccc-cccc-cccc-cccc-cccccccccccc"}]}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		string savePayload = null;
		_applicationClient.When(client => client.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()))
			.Do(call => savePayload = call.ArgAt<string>(1));
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_MobileFormPage",
			Template = "BaseMobilePageTemplate",
			PackageName = "Custom",
			EntitySchemaName = "UsrDemoEntity"
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(response.Error);
		JObject.Parse(savePayload)["body"]!.ToString().Should().BeEmpty(
			because: "mobile bodies are not seeded by create-page");
		response.PrimaryDataSourceName.Should().BeNull(because: "no data source was added to the mobile page");
		response.Note.Should().Contain("no data source", because: "the caller must learn the page is not bound");
	}

	[Test]
	public void TryCreatePage_Fails_When_Entity_Schema_Missing() {
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom",
			EntitySchemaName = "Ghost"
		};

		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("Ghost").And.Contain("not found");
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[Test]
	[Description("Seeds the supplied optional-properties into the SaveSchema optionalProperties array.")]
	public void TryCreatePage_Seeds_Optional_Properties_Into_SaveSchema_Payload() {
		// Arrange
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		string savePayload = null;
		_applicationClient.When(client => client.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()))
			.Do(call => savePayload = call.ArgAt<string>(1));
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_Dashboard",
			Template = TemplateName,
			PackageName = "Custom",
			OptionalProperties = """[{"key":"DashboardsEntitySchemaName","value":"Contact"},{"key":"DashboardsElementName","value":"Dashboards"}]"""
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(response.Error);
		JArray optionalProperties = (JArray)JObject.Parse(savePayload)["optionalProperties"];
		optionalProperties.Select(item => item["key"]!.ToString())
			.Should().BeEquivalentTo(["DashboardsEntitySchemaName", "DashboardsElementName"],
				because: "create-page must seed the caller-supplied optional properties so a dashboard is linked at creation time");
	}

	[Test]
	[Description("Rejects a malformed optional-properties payload before any SaveSchema call.")]
	public void TryCreatePage_Rejects_Malformed_Optional_Properties() {
		// Arrange
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_Dashboard",
			Template = TemplateName,
			PackageName = "Custom",
			OptionalProperties = "{ not-an-array }"
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeFalse("because a malformed optional-properties payload must fail fast");
		response.Error.Should().Be(PageOptionalPropertiesHelper.InvalidOptionalPropertiesError,
			because: "the failure must use the canonical shared error wording");
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[Test]
	[Description("Writes an empty optionalProperties array when the caller supplies none.")]
	public void TryCreatePage_Writes_Empty_Optional_Properties_When_None_Supplied() {
		// Arrange
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		string savePayload = null;
		_applicationClient.When(client => client.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()))
			.Do(call => savePayload = call.ArgAt<string>(1));
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom"
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(response.Error);
		((JArray)JObject.Parse(savePayload)["optionalProperties"]).Should().BeEmpty(
			because: "omitting optional-properties must preserve the prior empty-array behavior");
	}

	[Test]
	[Description("Stamps group Desktop on the SaveSchema payload when the CentralAreaDesktopTemplate is used, because the schema group (not the parent) is what makes the platform register the desktop in the selector.")]
	public void TryCreatePage_Desktop_Template_Stamps_Desktop_Group() {
		// Arrange
		_catalog.FindTemplate(SchemaTemplateCatalog.DesktopTemplateName).Returns(new PageTemplateInfo {
			UId = SchemaTemplateCatalog.DesktopTemplateUId,
			Name = SchemaTemplateCatalog.DesktopTemplateName,
			Title = "Desktop",
			GroupName = SchemaTemplateCatalog.DesktopGroupName,
			SchemaType = 9
		});
		Queue<string> selectResponses = new([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		PageCreateOptions options = new() {
			SchemaName = "UsrSalesDesktop",
			Template = SchemaTemplateCatalog.DesktopTemplateName,
			PackageName = "Custom",
			Caption = "Sales desktop"
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(response.Error);
		response.TemplateName.Should().Be(SchemaTemplateCatalog.DesktopTemplateName,
			because: "a desktop is created from the CentralAreaDesktopTemplate like any other page");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains(SchemaTemplateCatalog.DesktopTemplateUId)
				&& s.Contains("\"group\":\"Desktop\"")));
	}

	private const string HomePageTemplateUId = "c1a0e5b4-0000-4000-8000-00000000a001";

	private void StubHeaderCaptionTemplates() {
		_catalog.FindTemplate(SchemaTemplateCatalog.HomePageTemplateName).Returns(new PageTemplateInfo {
			UId = HomePageTemplateUId, Name = SchemaTemplateCatalog.HomePageTemplateName,
			Title = "Home page", GroupName = "Homepage", SchemaType = 9
		});
		_catalog.FindTemplate(HomePageTemplateUId).Returns(new PageTemplateInfo {
			UId = HomePageTemplateUId, Name = SchemaTemplateCatalog.HomePageTemplateName,
			Title = "Home page", GroupName = "Homepage", SchemaType = 9
		});
		_catalog.FindTemplate(SchemaTemplateCatalog.DashboardTemplateName).Returns(new PageTemplateInfo {
			UId = SchemaTemplateCatalog.DashboardTemplateUId, Name = SchemaTemplateCatalog.DashboardTemplateName,
			Title = "Dashboard", GroupName = "Dashboard", SchemaType = 9
		});
	}

	[TestCase(SchemaTemplateCatalog.HomePageTemplateName, null)]
	[TestCase(SchemaTemplateCatalog.HomePageTemplateName, "   ")]
	[TestCase(SchemaTemplateCatalog.HomePageTemplateName, "UsrItRequestsOverviewHomePage")]
	[TestCase(SchemaTemplateCatalog.HomePageTemplateName, " usritrequestsoverviewhomepage ")]
	[TestCase(SchemaTemplateCatalog.DashboardTemplateName, null)]
	[TestCase(SchemaTemplateCatalog.DashboardTemplateName, "   ")]
	[TestCase(SchemaTemplateCatalog.DashboardTemplateName, "UsrItRequestsOverviewHomePage")]
	[TestCase(SchemaTemplateCatalog.DashboardTemplateName, " USRITREQUESTSOVERVIEWHOMEPAGE ")]
	[TestCase(HomePageTemplateUId, null)]
	[TestCase(HomePageTemplateUId, "UsrItRequestsOverviewHomePage")]
	[Description("ENG-107757: with RequireHeaderCaption (the MCP path) a home page or dashboard without a caption, or with a caption equal to schema-name, is refused before any request, also when the template is given by UId.")]
	public void TryCreatePage_RefusesHeaderTemplateWithoutHumanCaption_WhenRequired(string template, string caption) {
		// Arrange
		StubHeaderCaptionTemplates();
		PageCreateOptions options = new() {
			SchemaName = "UsrItRequestsOverviewHomePage",
			Template = template,
			PackageName = "Custom",
			Caption = caption,
			RequireHeaderCaption = true
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the header would otherwise show the technical schema name");
		response.Error.Should().Contain("caption").And.Contain("page header",
			because: "the error must tell the agent what to pass so it can retry");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[TestCase(SchemaTemplateCatalog.HomePageTemplateName)]
	[TestCase(SchemaTemplateCatalog.DashboardTemplateName)]
	[Description("ENG-107757: with RequireHeaderCaption a home page or dashboard with a human-readable caption is saved with that caption.")]
	public void TryCreatePage_SavesHeaderTemplateWithHumanCaption_WhenRequired(string template) {
		// Arrange
		StubHeaderCaptionTemplates();
		StubHappyPathSelectAndSave();
		PageCreateOptions options = new() {
			SchemaName = "UsrItRequestsOverviewHomePage",
			Template = template,
			PackageName = "Custom",
			Caption = "IT Requests overview",
			RequireHeaderCaption = true
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a human-readable caption satisfies the header-caption check (error: {response.Error})");
		response.Caption.Should().Be("IT Requests overview", because: "the supplied caption is the header title");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains("IT Requests overview")));
	}

	[Test]
	[Description("ENG-107757: without RequireHeaderCaption (the CLI path) a home page without a caption still defaults the caption to schema-name.")]
	public void TryCreatePage_DefaultsHeaderTemplateCaptionToSchemaName_WhenNotRequired() {
		// Arrange
		StubHeaderCaptionTemplates();
		StubHappyPathSelectAndSave();
		PageCreateOptions options = new() {
			SchemaName = "UsrItRequestsOverviewHomePage",
			Template = SchemaTemplateCatalog.HomePageTemplateName,
			PackageName = "Custom"
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the CLI keeps its documented default");
		response.Caption.Should().Be("UsrItRequestsOverviewHomePage",
			because: "an omitted caption defaults to schema-name outside the MCP path");
	}

	[Test]
	[Description("ENG-107757: RequireHeaderCaption leaves templates without a header title alone, so a blank page without a caption is still created.")]
	public void TryCreatePage_DoesNotRequireCaptionForOtherTemplates_WhenRequired() {
		// Arrange
		StubHappyPathSelectAndSave();
		PageCreateOptions options = new() {
			SchemaName = "UsrDemo_BlankPage",
			Template = TemplateName,
			PackageName = "Custom",
			RequireHeaderCaption = true
		};

		// Act
		bool result = _command.TryCreatePage(options, out PageCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "only BaseHomePage and BaseDashboardTemplate require a caption");
		response.Caption.Should().Be("UsrDemo_BlankPage", because: "other templates keep the schema-name default");
	}

	private void StubSelectQueryResponse(string url, string responseJson) {
		_applicationClient.ExecutePostRequest(url, Arg.Any<string>()).Returns(responseJson);
	}
}
