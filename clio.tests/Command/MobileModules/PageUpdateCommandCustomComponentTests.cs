using Clio.Command;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>What a save of a mobile page does with custom components, over the real checker and manifests.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageUpdateCommandCustomComponentTests {

	private const string DealSummary = CustomComponentPageHarness.DealSummary;

	private CustomComponentPageHarness _harness;
	private PageUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_harness = new CustomComponentPageHarness();
		_command = _harness.CreateCommand();
	}

	private static PageUpdateOptions Options(string body, params string[] confirmed) => new() {
		SchemaName = CustomComponentPageHarness.SchemaName,
		Body = body,
		WorkspacePath = TestMobileModules.WorkspaceRoot,
		ConfirmCustomComponents = confirmed
	};

	[TestCase(true)]
	[TestCase(false)]
	[Description("A new custom component without the user's agreement is not saved, with and without validation.")]
	public void TryUpdatePage_ShouldRefuse_WhenNewTypeIsNotConfirmed(bool validate) {
		// Arrange
		PageUpdateOptions options = Options(TestMobileModules.Body(DealSummary));
		options.Validate = validate;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the user has not agreed to the component");
		response.Error.Should().Contain("custom-component-confirmation-required", because: "the agent has to ask the user")
			.And.Contain(DealSummary, because: "the agent has to name the component");
		response.ConfirmedCustomComponents.Should().BeNull(because: "nothing was saved");
		_harness.AssertSaved(false);
	}

	[Test]
	[Description("A declared and confirmed component is saved and the response repeats its type.")]
	public void TryUpdatePage_ShouldSaveAndReportTypes_WhenNewTypeIsConfirmed() {
		// Act
		bool result = _command.TryUpdatePage(Options(TestMobileModules.Body(DealSummary), DealSummary), out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a manifest declares the type and the user agreed: {response.Error}");
		response.ConfirmedCustomComponents.Should().Equal([DealSummary], because: "the summary for the user names it");
		_harness.AssertSaved(true);
	}

	[Test]
	[Description("A confirmed type that no manifest declares is refused with its place on the page.")]
	public void TryUpdatePage_ShouldRefuse_WhenNewTypeIsNotDeclared() {
		// Act
		bool result = _command.TryUpdatePage(Options(TestMobileModules.Body("usr.Typo"), "usr.Typo"), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the app has no such component");
		response.Error.Should().Contain("custom-component-not-declared", because: "that is the reason")
			.And.Contain("viewConfigDiff[0].values", because: "the agent has to find the element");
		_harness.AssertSaved(false);
	}

	[Test]
	[Description("A component of the stored page or of a layer below it needs no confirmation.")]
	public void TryUpdatePage_ShouldSave_WhenTypesAreAlreadyOnThePage() {
		// Arrange
		_harness.StubStoredBody(TestMobileModules.Body("usr.Own"));
		_harness.StubHierarchy(TestMobileModules.Body("usr.Inherited"));

		// Act
		bool result = _command.TryUpdatePage(Options(TestMobileModules.Body("usr.Own", "usr.Inherited")), out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the save adds no component: {response.Error}");
		response.Warnings.Should().Contain(w => w.Contains("usr.Own"), because: "no manifest declares it");
		response.ConfirmedCustomComponents.Should().BeNull(because: "there was nothing to confirm");
		_harness.AssertSaved(true);
	}

	[TestCase("replace")]
	[TestCase("append")]
	[Description("A dry run succeeds and says why the save would be refused.")]
	public void TryUpdatePage_ShouldOnlyWarn_WhenDryRun(string mode) {
		// Arrange
		PageUpdateOptions options = Options(TestMobileModules.Body(DealSummary));
		options.DryRun = true;
		options.Mode = mode;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a dry run writes nothing: {response.Error}");
		response.Warnings.Should().Contain(w => w.Contains("would be refused") && w.Contains(DealSummary),
			because: "the agent can ask the user before the save");
		_harness.AssertSaved(false);
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A wrong workspace path stops a save and a dry run.")]
	public void TryUpdatePage_ShouldFail_WhenWorkspacePathIsWrong(bool dryRun) {
		// Arrange
		PageUpdateOptions options = Options(TestMobileModules.Body());
		options.WorkspacePath = "missing";
		options.DryRun = dryRun;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the caller named a folder that is no workspace");
		response.Error.Should().Contain("missing", because: "the error names the wrong path");
		_harness.AssertSaved(false);
	}

	[Test]
	[Description("Without the checker a page with custom components is refused, not saved unchecked.")]
	public void TryUpdatePage_ShouldRefuse_WhenCheckerIsMissing() {
		// Act
		bool result = _harness.CreateCommand(null).TryUpdatePage(
			Options(TestMobileModules.Body(DealSummary), DealSummary), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a gate that is not wired must not open");
		response.Error.Should().Contain("cannot be checked", because: "the error says what is wrong");
		_harness.AssertSaved(false);
	}

	[Test]
	[Description("A web page is not checked: neither its custom components nor the workspace path.")]
	public void TryUpdatePage_ShouldIgnoreCustomComponents_WhenPageIsWeb() {
		// Arrange
		const string body = "define(\"UsrDeal_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { "
			+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"A\",\"parentName\":\"Main\",\"propertyName\":\"items\",\"index\":0,\"values\":{\"type\":\"usr.Web\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, "
			+ "handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
			+ "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
			+ "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";
		PageUpdateOptions options = Options(body);
		options.WorkspacePath = "missing";
		options.DryRun = true;

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		(response.Error ?? string.Empty).Should().NotContain("custom-component", because: "the check is for mobile pages")
			.And.NotContain("workspace", because: "a web page does not use the workspace path");
		(response.Warnings ?? []).Should().NotContain(w => w.Contains("usr.Web"), because: "web components are declared elsewhere");
	}
}
