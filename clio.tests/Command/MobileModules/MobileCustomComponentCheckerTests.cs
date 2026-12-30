using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using Clio.Command.MobileModules;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class MobileCustomComponentCheckerTests {

	private const string NoElementsManifest = """{"manifestVersion":1,"module":"UsrPackage.UsrOther"}""";

	private static MobileCustomComponentReport CheckSave(string[] manifests, string body, string storedBody,
			string[] confirmed = null, bool checkManifests = true) =>
		TestMobileModules.Checker(TestMobileModules.Workspace(manifests)).CheckSave(
			new MobileCustomComponentSave(body, () => [storedBody]) {
				WorkspacePath = TestMobileModules.WorkspaceRoot,
				ConfirmedTypes = confirmed ?? [],
				CheckManifests = checkManifests
			});

	[Test]
	[Description("A declared and confirmed type passes without findings and is reported as confirmed.")]
	public void CheckSave_ShouldPass_WhenTypeIsDeclaredAndConfirmed() {
		// Act
		MobileCustomComponentReport report = CheckSave([TestMobileModules.DealSummaryManifest],
			TestMobileModules.Body("crt.Label", "usr.DealSummary"), TestMobileModules.Body("crt.Label"), ["usr.DealSummary"]);

		// Assert
		report.Errors.Should().BeEmpty(because: "a manifest declares the type and the user agreed to it");
		report.Warnings.Should().BeEmpty(because: "there is nothing to say about it");
		report.ConfirmedTypes.Should().Equal(["usr.DealSummary"], because: "the caller repeats it to the user");
	}

	[Test]
	[Description("The refusal names every unconfirmed new type, its place, and tells the agent to ask the user.")]
	public void CheckSave_ShouldAskForConfirmation_WhenNewTypesAreNotConfirmed() {
		// Act
		MobileCustomComponentReport report = CheckSave(
			["""{"manifestVersion":1,"viewElements":[{"type":"usr.A"},{"type":"usr.B"},{"type":"usr.C"}]}"""],
			TestMobileModules.Body("usr.A", "usr.B", "usr.C"), TestMobileModules.Body(), ["usr.B"]);

		// Assert
		string error = report.Errors.Should().ContainSingle(because: "one answer of the user covers all types").Subject;
		error.Should().StartWith("custom-component-confirmation-required", because: "skills look for this marker")
			.And.Contain("'usr.A' (viewConfigDiff[0].values)", because: "the agent has to name the element")
			.And.Contain("'usr.C'", because: "all missing types are named at once")
			.And.NotContain("'usr.B'", because: "the user already agreed to it")
			.And.Contain("add 'usr.A', 'usr.C' to confirm-custom-components, next to the types it already has",
				because: "a repeated call without 'usr.B' would be refused again")
			.And.Contain("Ask the user", because: "the agent must not confirm on its own");
	}

	[Test]
	[Description("A type the page already has needs neither a confirmation nor a manifest.")]
	public void CheckSave_ShouldOnlyWarn_WhenStoredTypeIsNotDeclared() {
		// Act
		MobileCustomComponentReport report = CheckSave([TestMobileModules.DealSummaryManifest],
			TestMobileModules.Body("usr.Old"), TestMobileModules.Body("usr.Old"));

		// Assert
		report.Errors.Should().BeEmpty(because: "the save does not add the component");
		report.Warnings.Should().ContainSingle(because: "the type is still not declared").Which.Should()
			.Contain("usr.Old", because: "the warning names it");
	}

	[Test]
	[Description("A confirmation does not lift the manifest check of a new type.")]
	public void CheckSave_ShouldRefuseUndeclaredNewType_WhenItIsConfirmed() {
		// Act
		MobileCustomComponentReport report = CheckSave([TestMobileModules.DealSummaryManifest],
			TestMobileModules.Body("usr.DealSumary"), TestMobileModules.Body(), ["usr.DealSumary"]);

		// Assert
		report.Errors.Should().ContainSingle(because: "the type is confirmed but no manifest declares it").Which.Should()
			.StartWith("custom-component-not-declared", because: "skills look for this marker")
			.And.Contain("'usr.DealSumary' (viewConfigDiff[0].values)", because: "the agent has to find the element");
	}

	[Test]
	[Description("The user is not asked to agree to a type that the manifest check already refused.")]
	public void CheckSave_ShouldNotAskForConfirmation_WhenNewTypeIsNotDeclared() {
		// Act
		MobileCustomComponentReport report = CheckSave([TestMobileModules.DealSummaryManifest],
			TestMobileModules.Body("usr.DealSumary"), TestMobileModules.Body());

		// Assert
		report.Errors.Should().ContainSingle(because: "the type may be a typo, so there is nothing to agree to").Which.Should()
			.StartWith("custom-component-not-declared", because: "that has to be solved first");
	}

	[TestCase(null)]
	[TestCase("not json")]
	[Description("When the stored version cannot be read, every type counts as new.")]
	public void CheckSave_ShouldTreatTypesAsNew_WhenStoredBodyIsUnreadable(string storedBody) {
		// Act
		MobileCustomComponentReport report = CheckSave([TestMobileModules.DealSummaryManifest],
			TestMobileModules.Body("usr.Old", "usr.DealSummary"), storedBody);

		// Assert
		report.Errors.Should().HaveCount(2, because: "nothing shows that the types are old");
		report.Errors[0].Should().Contain("custom-component-not-declared").And.Contain("usr.Old",
			because: "no manifest declares it");
		report.Errors[1].Should().Contain("custom-component-confirmation-required").And.Contain("usr.DealSummary",
			because: "the user has not agreed to it");
	}

	[Test]
	[Description("Without manifests, or when one does not list its elements, an undeclared type gives only a warning.")]
	public void CheckSave_ShouldOnlyWarnAboutManifests_WhenElementsAreNotKnown() {
		// Arrange
		string body = TestMobileModules.Body("usr.New");

		// Act
		MobileCustomComponentReport noManifest = CheckSave([], body, TestMobileModules.Body(), ["usr.New"]);
		MobileCustomComponentReport unknownElements = CheckSave(
			[TestMobileModules.DealSummaryManifest, NoElementsManifest], body, TestMobileModules.Body(), ["usr.New"]);
		MobileCustomComponentReport noWorkspace = TestMobileModules.Checker().CheckSave(
			new MobileCustomComponentSave(body, () => []) { ConfirmedTypes = ["usr.New"] });

		// Assert
		noManifest.Errors.Should().BeEmpty(because: "there is nothing to check the type against");
		noManifest.Warnings.Should().ContainSingle(w => w.Contains("no usable module-manifest.json"), because: "the caller learns why");
		unknownElements.Errors.Should().BeEmpty(because: "the module that does not list its elements may have the type");
		unknownElements.Warnings.Should().ContainSingle(w => w.Contains("UsrPackage1"), because: "the caller learns which manifest it is");
		noWorkspace.Errors.Should().BeEmpty(because: "no workspace is no reason to refuse");
		noWorkspace.Warnings.Should().ContainSingle(w => w.Contains("workspace-path"), because: "the argument solves it");
	}

	[Test]
	[Description("A type is not refused as undeclared when a linked package was not read: it may be declared there.")]
	public void CheckSave_ShouldOnlyWarn_WhenAFolderWasNotRead() {
		// Arrange
		MockFileSystem workspace = TestMobileModules.Workspace(TestMobileModules.DealSummaryManifest);
		string target = MockUnixSupport.Path(@"C:\outside");
		workspace.AddDirectory(target);
		workspace.Directory.CreateSymbolicLink(
			workspace.Path.Combine(TestMobileModules.WorkspaceRoot, "packages", "UsrLinked"), target);

		// Act
		MobileCustomComponentReport report = TestMobileModules.Checker(workspace).CheckSave(
			new MobileCustomComponentSave(TestMobileModules.Body("usr.New"), () => []) {
				WorkspacePath = TestMobileModules.WorkspaceRoot,
				ConfirmedTypes = ["usr.New"]
			});

		// Assert
		report.Errors.Should().BeEmpty(because: "clio did not look everywhere");
		report.Warnings.Should().Contain(w => w.Contains("UsrLinked"), because: "the caller learns what was not read")
			.And.Contain(w => w.Contains("usr.New") && w.Contains("was not checked"), because: "the type may still be wrong");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A manifest of an unknown version is named and not used; only the remaining manifests can refuse a type.")]
	public void Check_ShouldWarnAboutManifest_WhenItIsUnusable(bool hasValidManifest) {
		// Arrange
		const string unusable = """{"manifestVersion":2,"viewElements":[{"type":"usr.New"}]}""";
		string[] manifests = hasValidManifest ? [unusable, TestMobileModules.DealSummaryManifest] : [unusable];
		string body = TestMobileModules.Body("usr.New");

		// Act
		MobileCustomComponentReport saved = CheckSave(manifests, body, TestMobileModules.Body(), ["usr.New"]);
		MobileCustomComponentReport validated = TestMobileModules.Checker(TestMobileModules.Workspace(manifests))
			.CheckBody(body, TestMobileModules.WorkspaceRoot);

		// Assert
		saved.Errors.Any(e => e.StartsWith("custom-component-not-declared")).Should().Be(hasValidManifest,
			because: "without a usable manifest there is nothing to check the type against");
		saved.Warnings.Should().Contain(w => w.Contains("UsrPackage0") && w.Contains("is not used"),
			because: "the caller learns why the type is not found");
		validated.Errors.Should().BeEmpty(because: "nothing is being saved");
		validated.Warnings.Should().Contain(w => w.Contains("UsrPackage0") && w.Contains("is not used"), because: "both checks say it");
	}

	[Test]
	[Description("validate=false turns off the manifest check only; the confirmation stays.")]
	public void CheckSave_ShouldStillAskForConfirmation_WhenManifestCheckIsOff() {
		// Act
		MobileCustomComponentReport report = CheckSave([TestMobileModules.DealSummaryManifest],
			TestMobileModules.Body("usr.New"), TestMobileModules.Body(), checkManifests: false);

		// Assert
		report.Errors.Should().ContainSingle(because: "only the manifest check is off").Which.Should()
			.StartWith("custom-component-confirmation-required", because: "a component needs the user's agreement in any case");
	}

	[Test]
	[Description("A wrong workspace path is an error even when the page has no custom elements.")]
	public void Check_ShouldFail_WhenWorkspacePathIsWrong() {
		// Arrange
		IMobileCustomComponentChecker checker = TestMobileModules.Checker(TestMobileModules.Workspace());
		string body = TestMobileModules.Body("crt.Label");

		// Act
		string checkedError = checker.CheckBody(body, "missing").WorkspaceError;
		string savedError = checker.CheckSave(
			new MobileCustomComponentSave(body, () => []) { WorkspacePath = "missing", CheckManifests = false }).WorkspaceError;

		// Assert
		checkedError.Should().Contain("missing", because: "the caller named a folder that is no workspace");
		savedError.Should().Be(checkedError, because: "both checks answer the same");
	}

	[Test]
	[Description("The stored bodies are not read when the page has no custom elements.")]
	public void CheckSave_ShouldNotReadStoredBodies_WhenNoCustomElements() {
		// Arrange
		Func<IEnumerable<string>> readStored = () => throw new InvalidOperationException("must not be called");

		// Act
		Action act = () => TestMobileModules.Checker().CheckSave(
			new MobileCustomComponentSave(TestMobileModules.Body("crt.Label"), readStored));

		// Assert
		act.Should().NotThrow(because: "a page without custom elements must not cost a request");
	}

	[Test]
	[Description("A body check never refuses: an undeclared type gives a warning with its place, a declared one gives none.")]
	public void CheckBody_ShouldWarnOnlyAboutUndeclaredTypes_WhenManifestExists() {
		// Act
		MobileCustomComponentReport report = TestMobileModules.Checker(TestMobileModules.Workspace(TestMobileModules.DealSummaryManifest))
			.CheckBody(TestMobileModules.Body("usr.DealSummary", "usr.New"), TestMobileModules.WorkspaceRoot);

		// Assert
		report.Errors.Should().BeEmpty(because: "nothing is being saved");
		report.Warnings.Should().ContainSingle(because: "one type is declared").Which.Should()
			.Contain("'usr.New' (viewConfigDiff[1].values)", because: "the agent has to find the element")
			.And.Contain("not found in the local module manifests", because: "that is the finding");
	}
}
