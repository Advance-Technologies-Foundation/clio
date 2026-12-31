using System.Linq;
using Clio.Command;
using CommandLine;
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

	[Test]
	[Description("A replace dry run that cannot read the stored page says so and why: a component the page already has looks new then.")]
	public void TryUpdatePage_ShouldGiveTheReason_WhenDryRunCannotReadStoredPage() {
		// Arrange
		_harness.StubStoredBodyFailure("Schema is locked");
		PageUpdateOptions options = Options(TestMobileModules.Body(DealSummary));
		options.DryRun = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a dry run writes nothing: {response.Error}");
		response.Warnings.Should().ContainSingle(w => w.Contains("stored body") && w.Contains("Schema is locked"),
			because: "without the reason the announced refusal looks like a finding about the page");
	}

	[TestCase("replace")]
	[TestCase("append")]
	[Description("A dry run reads the stored page, so a component that the page already has is not reported as a refusal.")]
	public void TryUpdatePage_ShouldNotAnnounceRefusal_WhenDryRunKeepsStoredType(string mode) {
		// Arrange
		_harness.StubStoredBody(TestMobileModules.Body(DealSummary));
		PageUpdateOptions options = Options(TestMobileModules.Body(DealSummary));
		options.DryRun = true;
		options.Mode = mode;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a dry run writes nothing: {response.Error}");
		(response.Warnings ?? []).Should().NotContain(w => w.Contains("would be refused"), because: "the save adds no component");
	}

	[Test]
	[Description("An append is checked with the merged body, so the components of the stored page are checked too.")]
	public void TryUpdatePage_ShouldCheckMergedBody_WhenModeIsAppend() {
		// Arrange
		_harness.StubStoredBody(TestMobileModules.Body("usr.Old"));
		PageUpdateOptions options = Options(PagePlacementSlotValidationTests.MobileBody(
			"""[{"operation":"insert","name":"Label","values":{"type":"crt.Label"}}]"""));
		options.Mode = "append";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the fragment adds no custom component: {response.Error}");
		response.Warnings.Should().Contain(w => w.Contains("usr.Old") && w.Contains("already has it"),
			because: "the saved page still has the undeclared component");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A save by schema UId reads the parent layers itself; when that fails, their components count as new.")]
	public void TryUpdatePage_ShouldKnowInheritedTypes_WhenTargetSchemaIsGiven(bool canReadLayers) {
		// Arrange
		if (canReadLayers) {
			_harness.StubHierarchy(TestMobileModules.Body(DealSummary));
		} else {
			_harness.StubHierarchyFailure();
		}
		PageUpdateOptions options = Options(TestMobileModules.Body(DealSummary));
		options.TargetSchemaUId = CustomComponentPageHarness.SchemaUId;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().Be(canReadLayers, because: $"only a layer that was read shows that the component is not new: {response.Error}");
		(response.Warnings ?? []).Any(w => w.Contains("parent layers") && w.Contains("Failed to load page schema hierarchy"))
			.Should().Be(!canReadLayers, because: "the refusal alone would say that the save adds a component the page inherits, "
				+ "and without the reason nobody knows what to repair");
		_harness.AssertSaved(canReadLayers);
	}

	[Test]
	[Description("The command line options reach the check: the confirmed types are separated by commas.")]
	public void Parse_ShouldBindCustomComponentOptions_WhenTheyArePassed() {
		// Act
		ParserResult<PageUpdateOptions> result = Parser.Default.ParseArguments<PageUpdateOptions>(
			["--schema-name", "UsrPage", "--workspace-path", "C:/ws", "--confirm-custom-components", "usr.A,usr.B"]);

		// Assert
		PageUpdateOptions options = result.Should().BeOfType<Parsed<PageUpdateOptions>>(because: "both options exist").Subject.Value;
		options.WorkspacePath.Should().Be("C:/ws", because: "the manifests are read from there");
		options.ConfirmCustomComponents.Should().Equal(["usr.A", "usr.B"], because: "each type is checked on its own");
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
		string body = PagePlacementSlotValidationTests.WebBody(
			"""[{"operation":"insert","name":"A","values":{"type":"usr.Web"}}]""");
		PageUpdateOptions options = Options(body);
		options.WorkspacePath = "missing";
		options.DryRun = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a web page does not use the workspace path: {response.Error}");
		(response.Warnings ?? []).Should().NotContain(w => w.Contains("usr.Web"), because: "web components are declared elsewhere");
	}
}
