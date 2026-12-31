using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>The page tools name an argument they cannot bind instead of dropping it.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageToolUnknownArgumentTests {

	private const string SchemaName = CustomComponentPageHarness.SchemaName;

	private CustomComponentPageHarness _harness;
	private IToolCommandResolver _resolver;
	private PageUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_harness = new CustomComponentPageHarness();
		_command = _harness.CreateCommand();
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(_command);
	}

	private Task<PageSyncResponse> Sync(string json) {
		MockFileSystem fileSystem = new();
		PageSyncTool tool = new(_resolver, fileSystem, Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(), new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		return tool.SyncPages(JsonSerializer.Deserialize<PageSyncArgs>(json));
	}

	private Task<PageUpdateResponse> Update(string json) {
		PageUpdateTool tool = new(_command, Substitute.For<ILogger>(), _resolver,
			Substitute.For<IMobileComponentInfoCatalog>(), Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(new MockFileSystem()), new PersistedResourceKeyReader(),
			new PageDataSourceReferenceValidator(new PageSchemaBodyParser()));
		return tool.UpdatePage(JsonSerializer.Deserialize<PageUpdateArgs>(json));
	}

	private static string Body() => JsonSerializer.Serialize(TestMobileModules.Body());

	[Test]
	[Description("sync-pages refuses a call-level argument inside a page, says where it belongs, and still saves the other page.")]
	public async Task SyncPages_ShouldRefuseOnlyThatPage_WhenWorkspacePathIsInsideAPage() {
		// Arrange
		string json = $$"""
			{"environment-name":"dev","validate":false,"pages":[
				{"schema-name":"{{SchemaName}}","body":{{Body()}},"workspace-path":"C:/work/app"},
				{"schema-name":"{{SchemaName}}","body":{{Body()}}}]}
			""";

		// Act
		PageSyncResponse response = await Sync(json);

		// Assert
		response.Success.Should().BeFalse(because: "one page was not saved");
		response.Pages[0].Success.Should().BeFalse(because: "a dropped workspace-path would turn the manifest check off unnoticed");
		response.Pages[0].Error.Should().Contain("'workspace-path'", because: "the caller has to find the argument")
			.And.Contain("next to pages", because: "the argument is right, only its place is wrong");
		response.Pages[1].Success.Should().BeTrue(because: $"a bad page does not stop the batch: {response.Pages[1].Error}");
		_harness.AssertSaved(true);
	}

	[Test]
	[Description("sync-pages refuses the whole call when a page-level argument is next to pages.")]
	public async Task SyncPages_ShouldSaveNothing_WhenConfirmationIsNextToPages() {
		// Arrange
		string json = $$"""
			{"environment-name":"dev","validate":false,"confirm-custom-components":["usr.DealSummary"],"pages":[
				{"schema-name":"{{SchemaName}}","body":{{Body()}}}]}
			""";

		// Act
		PageSyncResponse response = await Sync(json);

		// Assert
		response.Success.Should().BeFalse(because: "the call has an argument the tool cannot bind");
		PageSyncPageResult page = response.Pages.Should().ContainSingle(because: "one page was sent").Subject;
		page.SchemaName.Should().Be(SchemaName, because: "the result belongs to the page");
		page.Error.Should().Contain("'confirm-custom-components'", because: "the caller has to find the argument")
			.And.Contain("into the page", because: "the agreement is given per page");
		_harness.AssertSaved(false);
	}

	[Test]
	[Description("sync-pages names an unknown argument also when the call has no pages.")]
	public async Task SyncPages_ShouldNameTheArgument_WhenPagesAreMissing() {
		// Act
		PageSyncResponse response = await Sync("""{"environment-name":"dev","page":[]}""");

		// Assert
		response.Success.Should().BeFalse(because: "nothing was saved");
		response.Pages.Should().ContainSingle(because: "the error needs a place in the response")
			.Which.Error.Should().Contain("'page'", because: "that is the misspelled argument")
			.And.Contain("pages", because: "the valid arguments are listed");
	}

	[TestCase("confirm-custom-component", "Unknown args")]
	[TestCase("confirmCustomComponents", "'confirm-custom-components'")]
	[TestCase("workspace_path", "'workspace-path'")]
	[TestCase("environmentName", "'environment-name'")]
	[Description("update-page saves nothing when it cannot bind an argument, and gives the right spelling when it knows it.")]
	public async Task UpdatePage_ShouldSaveNothing_WhenArgumentIsUnknown(string argument, string expected) {
		// Arrange
		string json = $$"""{"schema-name":"{{SchemaName}}","body":{{Body()}},"validate":false,"dry-run":true,"{{argument}}":"x"}""";

		// Act
		PageUpdateResponse response = await Update(json);

		// Assert
		response.Success.Should().BeFalse(because: "a dropped argument would look like a call that honoured it");
		response.Error.Should().Contain($"'{argument}'", because: "the caller has to find the argument")
			.And.Contain(expected, because: "the caller has to correct it");
		response.DryRun.Should().BeTrue(because: "every failed dry run says that it was one");
		_harness.AssertSaved(false);
	}

	[Test]
	[Description("validate-page reports an argument it cannot bind as an error of the call.")]
	public async Task ValidatePage_ShouldBeInvalid_WhenArgumentIsUnknown() {
		// Arrange
		PageValidateTool tool = new(Substitute.For<IMobileComponentInfoCatalog>(), Substitute.For<IComponentInfoCatalog>(),
			new MockFileSystem(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			TestDocumentedRequests.Unavailable(), TestMobileModules.Checker());

		// Act
		PageValidateResponse response = await tool.ValidatePage(
			JsonSerializer.Deserialize<PageValidateArgs>($$"""{"body":{{Body()}},"workspacePath":"C:/work/app"}"""));

		// Assert
		response.Valid.Should().BeFalse(because: "the page was not checked the way the caller asked");
		response.Validation.Errors.Should().ContainSingle(because: "the argument is the only problem")
			.Which.Should().Contain("'workspacePath' -> 'workspace-path'", because: "the caller has to rename it");
	}
}
