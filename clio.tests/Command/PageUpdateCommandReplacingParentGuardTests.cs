namespace Clio.Tests.Command;

using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

/// <summary>
/// ENG-109662: <c>update-page</c> with <c>parent-schema-uid</c> / <c>parent-package-name</c> / <c>parent-checksum</c>
/// creates a replacing schema in <c>target-package-uid</c> only while the layer it replaces is unchanged.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageUpdateCommandReplacingParentGuardTests {
	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string RootUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string ParentUId = "11111111-2222-3333-4444-555555555555";
	private const string SchemaName = "Test_FormPage";
	private const string TargetPackageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";

	private const string ValidBody =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private IPageDesignerHierarchyClient _hierarchyClient;
	private IPageReplacingParentGuard _parentGuard;
	private PageUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{RootUId}}", "Checksum": "new-layer-sum"}]}""");
		// The target package holds no layer of the page yet (absence lookups filter by package).
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Is<string>(body => body.Contains("\"byPackage\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""");
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "schema": {"body": "", "name": "{{SchemaName}}" } }""");
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		_hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		StubTopLayer(ParentUId, "CrtBase", "crt-base-uid");
		_parentGuard = Substitute.For<IPageReplacingParentGuard>();
		_command = new PageUpdateCommand(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), _hierarchyClient,
			replacingParentGuard: _parentGuard);
	}

	private void StubTopLayer(string uId, string packageName, string packageUId) =>
		_hierarchyClient.GetParentSchemas(RootUId, TargetPackageUId).Returns([
			new PageDesignerHierarchySchema { UId = uId, Name = SchemaName, PackageName = packageName, PackageUId = packageUId },
			new PageDesignerHierarchySchema { UId = RootUId, Name = SchemaName, PackageName = "CrtUIv2", PackageUId = "ui-uid" }
		]);

	private static PageUpdateOptions GuardedCreate(bool dryRun = false) => new() {
		SchemaName = SchemaName,
		Body = ValidBody,
		DryRun = dryRun,
		TargetPackageUId = TargetPackageUId,
		ParentSchemaUId = ParentUId,
		ParentPackageName = "CrtBase",
		ParentChecksum = "parent-sum"
	};

	private void AssertNothingSaved() =>
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());

	[Test]
	[Description("AC1: with a matching parent the replacing schema is created in the named package, and the response names its UId, package and checksum.")]
	public void TryUpdatePage_ShouldCreateTheReplacingSchema_WhenTheParentStillMatches() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(TargetPackageUId, SchemaName);

		// Act
		bool result = _command.TryUpdatePage(GuardedCreate(), out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the parent is unchanged. Error: {response.Error}");
		response.SavedSchemaUId.Should().Be(expectedUId, because: "the created layer gets the UId update-page would derive for that package");
		response.SavedPackageUId.Should().Be(TargetPackageUId, because: "the response states the package of the created schema");
		response.NewChecksum.Should().Be("new-layer-sum", because: "the caller needs the new layer's checksum for its next guarded write");
		response.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeParentChecked,
			because: "the parent was re-checked right before the save");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied, because: "the create was checked");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(body => body.Contains(expectedUId) && body.Contains("\"extendParent\":true")
				&& body.Contains(TargetPackageUId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_parentGuard.Received(2).Check(Arg.Any<PageUpdateOptions>(),
			Arg.Is<PageDesignerHierarchySchema>(parent => parent.UId == ParentUId));
	}

	[Test]
	[Description("AC2: a changed parent refuses the create with a conflict, and nothing is saved.")]
	public void TryUpdatePage_ShouldRefuseAndSaveNothing_WhenTheParentChanged() {
		// Arrange
		_parentGuard.Check(Arg.Any<PageUpdateOptions>(), Arg.Any<PageDesignerHierarchySchema>())
			.Returns(new PageConflictDetails { Reason = PageConflictReasons.ParentChecksumMismatch, ExpectedChecksum = "parent-sum", ActualChecksum = "edited" });

		// Act
		bool result = _command.TryUpdatePage(GuardedCreate(), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the parent changed since the caller read it");
		response.Conflict.Should().BeTrue(because: "the refusal is a conflict the caller must resolve");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ParentChecksumMismatch, because: "the reason is passed through");
		response.Error.Should().Contain("Nothing was written", because: "the caller must know nothing was created");
		AssertNothingSaved();
	}

	[Test]
	[Description("AC2: a parent that changes between the first check and the save is caught by the re-check, and nothing is saved.")]
	public void TryUpdatePage_ShouldRefuseAndSaveNothing_WhenTheParentChangesBeforeTheSave() {
		// Arrange
		_parentGuard.Check(Arg.Any<PageUpdateOptions>(), Arg.Any<PageDesignerHierarchySchema>())
			.Returns(null, new PageConflictDetails { Reason = PageConflictReasons.ParentChanged });

		// Act
		bool result = _command.TryUpdatePage(GuardedCreate(), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the re-check right before the save saw a different parent");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ParentChanged, because: "the re-check's verdict is reported");
		AssertNothingSaved();
	}

	[Test]
	[Description("A target package that already holds a layer of the page is refused: a guarded create never writes into an existing schema.")]
	public void TryUpdatePage_ShouldRefuseAsSchemaCreatedExternally_WhenTheTargetPackageAlreadyHoldsALayer() {
		// Arrange
		StubTopLayer("33333333-2222-3333-4444-555555555555", "UsrApp", TargetPackageUId);

		// Act
		bool result = _command.TryUpdatePage(GuardedCreate(), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "there is nothing to create");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the target package already has the layer");
		_parentGuard.DidNotReceiveWithAnyArgs().Check(default, default);
		AssertNothingSaved();
	}

	[Test]
	[Description("A layer that appears in the target package between the first check and the save is caught by the re-check, and nothing is saved.")]
	public void TryUpdatePage_ShouldRefuseAndSaveNothing_WhenALayerAppearsInTheTargetBeforeTheSave() {
		// Arrange
		_hierarchyClient.GetParentSchemas(RootUId, TargetPackageUId).Returns(
			[
				new PageDesignerHierarchySchema { UId = ParentUId, Name = SchemaName, PackageName = "CrtBase", PackageUId = "crt-base-uid" }
			],
			[
				new PageDesignerHierarchySchema { UId = "44444444-2222-3333-4444-555555555555", Name = SchemaName, PackageName = "UsrApp", PackageUId = TargetPackageUId }
			]);

		// Act
		bool result = _command.TryUpdatePage(GuardedCreate(), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "another writer created the layer after the first check");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the re-check reads the target package again right before the save");
		AssertNothingSaved();
	}

	[Test]
	[Description("A guarded create names its target and refuses an existing layer itself, so the package-choice check does not run for it.")]
	public void TryUpdatePage_ShouldSkipThePackageChoiceCheck_ForAGuardedCreate() {
		// Arrange
		IPageLayerInspector inspector = Substitute.For<IPageLayerInspector>();
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), _hierarchyClient,
			pageLayerInspector: inspector, replacingParentGuard: _parentGuard);
		PageUpdateOptions options = GuardedCreate();
		options.EnforcePackageChoice = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the guarded create is checked by its parent preconditions. Error: {response.Error}");
		inspector.DidNotReceiveWithAnyArgs().Inspect(default, default, default);
	}

	[Test]
	[Description("A dry run of a guarded create checks the parent and saves nothing.")]
	public void TryUpdatePage_ShouldCheckTheParentAndSaveNothing_OnDryRun() {
		// Act
		bool result = _command.TryUpdatePage(GuardedCreate(dryRun: true), out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the parent matches. Error: {response.Error}");
		_parentGuard.Received(1).Check(Arg.Any<PageUpdateOptions>(), Arg.Any<PageDesignerHierarchySchema>());
		AssertNothingSaved();
	}

	[Test]
	[Description("An incomplete guard is refused before any request: it would otherwise become an unguarded create.")]
	public void TryUpdatePage_ShouldRefuseBeforeAnyRequest_WhenTheGuardIsIncomplete() {
		// Arrange
		PageUpdateOptions options = GuardedCreate();
		options.ParentChecksum = " ";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a blank parent-checksum cannot guard anything");
		response.Error.Should().Contain("parent-checksum", because: "the error names the blank argument");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("Without a guard collaborator (hand-built construction) a guarded create is refused, never let through unchecked.")]
	public void TryUpdatePage_ShouldRefuse_WhenNoGuardIsAvailable() {
		// Arrange
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), _hierarchyClient);

		// Act
		bool result = command.TryUpdatePage(GuardedCreate(), out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the parent cannot be checked");
		AssertNothingSaved();
	}
}
