namespace Clio.Tests.Command;

using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageReplacingParentGuardTests {
	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string ParentUId = "11111111-2222-3333-4444-555555555555";
	private const string ParentPackage = "CrtBase";

	private IApplicationClient _applicationClient;
	private PageReplacingParentGuard _guard;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_guard = new PageReplacingParentGuard(_applicationClient, serviceUrlBuilder);
	}

	private void StubParentRow(string json) =>
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
				Arg.Any<int>())
			.Returns(json);

	private static PageUpdateOptions Options(string checksum = "parent-sum") => new() {
		SchemaName = "Contacts_FormPage",
		TargetPackageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab",
		ParentSchemaUId = ParentUId,
		ParentPackageName = ParentPackage,
		ParentChecksum = checksum
	};

	private static PageDesignerHierarchySchema Parent(string uId = ParentUId, string package = ParentPackage) =>
		new() { UId = uId, Name = "Contacts_FormPage", PackageName = package, PackageUId = "pkg" };

	[Test]
	[Description("AC1: the parent layer still has the caller's identity and checksum, so the guard lets the create go on.")]
	public void Check_ShouldReturnNull_WhenIdentityAndChecksumMatch() {
		// Arrange
		StubParentRow("""{"success": true, "rows": [{"Checksum": "parent-sum"}]}""");

		// Act
		PageConflictDetails refusal = _guard.Check(Options(), Parent(uId: "{" + ParentUId.ToUpperInvariant() + "}", package: "crtbase"));

		// Assert
		refusal.Should().BeNull(because: "UIds compare by value and package names case-insensitively, and the checksum matches");
		_applicationClient.Received(1).ExecutePostRequest(SelectQueryUrl,
			Arg.Is<string>(body => body.Contains(ParentUId) && body.Contains(ParentPackage)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("AC2: another layer now sits where the caller's parent was, so the create is refused as parent-changed without reading any checksum.")]
	public void Check_ShouldRefuseAsParentChanged_WhenTheResolvedParentIsAnotherLayer() {
		// Act
		PageConflictDetails refusal = _guard.Check(Options(), Parent(uId: "99999999-2222-3333-4444-555555555555", package: "UsrOther"));

		// Assert
		refusal.Reason.Should().Be(PageConflictReasons.ParentChanged, because: "the layer the new schema would replace changed");
		refusal.ActualPackageName.Should().Be("UsrOther", because: "the refusal names the layer that is there now");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("AC2: the same UId in another package is another layer, so the create is refused as parent-changed.")]
	public void Check_ShouldRefuseAsParentChanged_WhenThePackageDiffers() {
		// Act
		PageConflictDetails refusal = _guard.Check(Options(), Parent(package: "UsrOther"));

		// Assert
		refusal.Reason.Should().Be(PageConflictReasons.ParentChanged, because: "the parent is identified by UId and package together");
	}

	[Test]
	[Description("A parent that could not be read at all is refused as parent-changed, never let through.")]
	public void Check_ShouldRefuseAsParentChanged_WhenNoParentWasRead() {
		// Act
		PageConflictDetails refusal = _guard.Check(Options(), null);

		// Assert
		refusal.Reason.Should().Be(PageConflictReasons.ParentChanged, because: "an unknown parent proves nothing");
	}

	[Test]
	[Description("AC2: the parent layer was edited since the caller read it, so the create is refused as parent-checksum-mismatch and both checksums are reported.")]
	public void Check_ShouldRefuseAsChecksumMismatch_WhenTheParentChecksumChanged() {
		// Arrange
		StubParentRow("""{"success": true, "rows": [{"Checksum": "edited"}]}""");

		// Act
		PageConflictDetails refusal = _guard.Check(Options(), Parent());

		// Assert
		refusal.Reason.Should().Be(PageConflictReasons.ParentChecksumMismatch, because: "the parent's content changed");
		refusal.ActualChecksum.Should().Be("edited", because: "the caller is told what is stored now");
		refusal.ExpectedChecksum.Should().Be("parent-sum", because: "and what it passed");
	}

	[TestCase("""{"success": true, "rows": [{"Checksum": ""}]}""", TestName = "blank checksum")]
	[TestCase("""{"success": true, "rows": []}""", TestName = "no row")]
	[TestCase("""{"success": false}""", TestName = "failed query")]
	[Description("Fails closed like the guarded delete: a parent checksum that is blank or cannot be read refuses the create as parent-checksum-unavailable.")]
	public void Check_ShouldRefuseAsChecksumUnavailable_WhenTheChecksumCannotBeVerified(string answer) {
		// Arrange
		StubParentRow(answer);

		// Act
		PageConflictDetails refusal = _guard.Check(Options(), Parent());

		// Assert
		refusal.Reason.Should().Be(PageConflictReasons.ParentChecksumUnavailable,
			because: "an unverifiable checksum must never let the create through");
	}

	[Test]
	[Description("Without any parent argument update-page behaves as before: the argument check passes.")]
	public void ValidateArguments_ShouldPass_WhenNoParentArgumentIsGiven() {
		// Act
		string error = PageReplacingParentGuard.ValidateArguments(new PageUpdateOptions { SchemaName = "X" });

		// Assert
		error.Should().BeNull(because: "a write without the guard is not affected");
	}

	[Test]
	[Description("A complete guarded create with target-package-uid passes the argument check.")]
	public void ValidateArguments_ShouldPass_WhenTheGuardIsComplete() {
		// Act
		string error = PageReplacingParentGuard.ValidateArguments(Options());

		// Assert
		error.Should().BeNull(because: "every precondition and the target package are given");
	}

	[TestCase(null, ParentPackage, "parent-sum", "parent-schema-uid")]
	[TestCase(ParentUId, "  ", "parent-sum", "parent-package-name")]
	[TestCase(ParentUId, ParentPackage, "", "parent-checksum")]
	[Description("A missing or blank precondition is refused: it would otherwise turn the guarded create into an unguarded one.")]
	public void ValidateArguments_ShouldRefuse_WhenAPreconditionIsMissingOrBlank(string uId, string package, string checksum,
		string expectedName) {
		// Arrange
		PageUpdateOptions options = Options(checksum);
		options.ParentSchemaUId = uId;
		options.ParentPackageName = package;

		// Act
		string error = PageReplacingParentGuard.ValidateArguments(options);

		// Assert
		error.Should().Contain(expectedName, because: "the error names the precondition that is missing")
			.And.Contain("Nothing was written", because: "the caller must know no write happened");
	}

	[Test]
	[Description("parent-schema-uid must be a GUID.")]
	public void ValidateArguments_ShouldRefuse_WhenParentSchemaUidIsNotAGuid() {
		// Arrange
		PageUpdateOptions options = Options();
		options.ParentSchemaUId = "not-a-guid";

		// Act
		string error = PageReplacingParentGuard.ValidateArguments(options);

		// Assert
		error.Should().Contain("not a valid GUID", because: "a malformed UId cannot identify a layer");
	}

	[TestCase("no-target")]
	[TestCase("target-schema-uid")]
	[TestCase("force")]
	[TestCase("checksum")]
	[Description("The guard is refused with arguments that contradict a create in a named package: no target-package-uid, target-schema-uid, force, or an editable-schema checksum.")]
	public void ValidateArguments_ShouldRefuse_WhenCombinedWithAContradictingArgument(string variant) {
		// Arrange
		PageUpdateOptions options = Options();
		switch (variant) {
			case "no-target": options.TargetPackageUId = null; break;
			case "target-schema-uid": options.TargetSchemaUId = ParentUId; break;
			case "force": options.Force = true; break;
			case "checksum": options.ExpectedChecksum = "editable-sum"; break;
		}

		// Act
		string error = PageReplacingParentGuard.ValidateArguments(options);

		// Assert
		error.Should().NotBeNull(because: $"{variant} contradicts a guarded create")
			.And.Contain("Nothing was written", because: "the caller must know no write happened");
	}
}
