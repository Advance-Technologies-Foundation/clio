namespace Clio.Tests.Command;

using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageUpdateCommandResourceRemovalTests
{
	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string SchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string SchemaName = "Test_FormPage";
	private const string Checksum = "page-checksum";
	private const string AddedKey = "UsrAddedButton_caption";
	private const string KeptKey = "UsrKeptLabel_caption";

	private const string ValidBody =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	// A body that still references the added key: removing it would let the save register it again.
	private const string BodyReferencingAddedKey =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"SaveButton\"," +
		"\"values\":{\"caption\":\"#ResourceString(" + AddedKey + ")#\"}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private PageUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema").Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema").Returns(SaveSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{SchemaUId}}"}]}""");
		StubServerChecksum(Checksum);
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$$"""
				{"success": true, "schema": {"body": "old body", "name": "{{{SchemaName}}}", "localizableStrings": [
				  {"uId": "11111111-0000-0000-0000-000000000001", "name": "{{{AddedKey}}}",
				   "values": [{"cultureName": "en-US", "value": "Added"}, {"cultureName": "uk-UA", "value": "Додано"}]},
				  {"uId": "11111111-0000-0000-0000-000000000002", "name": "{{{KeptKey}}}",
				   "values": [{"cultureName": "en-US", "value": "Kept"}]}
				]}}
				""");
		_applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		_command = new PageUpdateCommand(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient,
			viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	private void StubServerChecksum(string checksum) {
		string row = checksum is null
			? """{"ModifiedOn": "2026-12-01T09:00:00"}"""
			: $$"""{"Checksum": "{{checksum}}", "ModifiedOn": "2026-12-01T09:00:00"}""";
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{{row}}]}""");
	}

	private static PageUpdateOptions CreateOptions(string removeResources, string expectedChecksum = Checksum,
		bool force = false, string body = ValidBody, bool dryRun = false, string resources = null) =>
		new() {
			SchemaName = SchemaName,
			Body = body,
			RemoveResources = removeResources,
			ExpectedChecksum = expectedChecksum,
			Force = force,
			DryRun = dryRun,
			Resources = resources
		};

	private void AssertNothingSaved() =>
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());

	[Test]
	[Description("A removal guarded by a matching checksum saves the page without the removed entry and keeps every other entry.")]
	public void TryUpdatePage_ShouldRemoveNamedEntry_WhenChecksumMatches() {
		// Arrange
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the checksum matches and the body no longer references the key");
		response.RemovedResourceKeys.Should().Equal([AddedKey],
			because: "the response must name the registration it removed");
		response.Warnings.Should().Contain(PageUpdateCommand.ResourceWorkspaceCaptureWarning,
			because: "a removal changes server-side resources the workspace source does not capture");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(payload => !payload.Contains(AddedKey) && payload.Contains(KeptKey)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Without remove-resources a body-only save still carries every stored entry forward (AC3).")]
	public void TryUpdatePage_ShouldKeepAllEntries_WhenNoRemovalRequested() {
		// Arrange
		PageUpdateOptions options = CreateOptions(removeResources: null);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "an ordinary save must behave as before");
		response.RemovedResourceKeys.Should().BeNull(because: "nothing was asked to be removed");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(payload => payload.Contains(AddedKey) && payload.Contains(KeptKey)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A removal without a checksum is refused before anything is read or saved.")]
	public void TryUpdatePage_ShouldRefuseRemoval_WhenChecksumMissing() {
		// Arrange
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", expectedChecksum: null);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a removal must always be guarded by the page checksum");
		response.Error.Should().Be(PageResourceRemoval.ChecksumRequiredError,
			because: "the error must tell the caller to pass the checksum");
		AssertNothingSaved();
	}

	[Test]
	[Description("A removal combined with force=true is refused, because force switches the checksum guard off.")]
	public void TryUpdatePage_ShouldRefuseRemoval_WhenForced() {
		// Arrange
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", force: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "force would bypass the guard the removal depends on");
		response.Error.Should().Be(PageResourceRemoval.ChecksumRequiredError,
			because: "the error must name the conflict between removal and force");
		AssertNothingSaved();
	}

	[Test]
	[Description("A removal with a stale checksum is refused with the update-page conflict shape.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenChecksumIsStale() {
		// Arrange
		StubServerChecksum("changed-meanwhile");
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the page changed since the checksum was taken");
		response.Conflict.Should().BeTrue(because: "the refusal must carry the machine-readable conflict marker");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the stored checksum differs from the expected one");
		AssertNothingSaved();
	}

	[Test]
	[Description("A removal is refused when the server has no checksum, because update-page would then skip its check.")]
	public void TryUpdatePage_ShouldRefuseRemoval_WhenServerChecksumIsBlank() {
		// Arrange
		StubServerChecksum(null);
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a removal must not run on the fail-open path of the conflict check");
		response.Error.Should().Be(PageResourceRemoval.ChecksumNotVerifiedError,
			because: "the error must say the checksum could not be verified");
		AssertNothingSaved();
	}

	[Test]
	[Description("A removal of a key the saved body still references is refused, because the save would register it again.")]
	public void TryUpdatePage_ShouldRefuseRemoval_WhenBodyStillReferencesKey() {
		// Arrange
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", body: BodyReferencingAddedKey);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a Usr key referenced by the body is registered again by the same save");
		response.Error.Should().Contain(AddedKey, because: "the error must name the referenced key")
			.And.Contain("still references", because: "the error must say why the key cannot be removed");
		AssertNothingSaved();
	}

	[Test]
	[Description("A removal of a key also passed in resources is refused.")]
	public void TryUpdatePage_ShouldRefuseRemoval_WhenResourcesAlsoPassKey() {
		// Arrange
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", resources: $"{{\"{AddedKey}\": \"Again\"}}");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the same call cannot both add and remove one key");
		response.Error.Should().Contain("also passed in resources",
			because: "the error must name the contradiction");
		AssertNothingSaved();
	}

	[Test]
	[Description("A key that is not registered on the page is a warning, so a repeated compensation still succeeds.")]
	public void TryUpdatePage_ShouldWarn_WhenKeyIsNotRegistered() {
		// Arrange
		PageUpdateOptions options = CreateOptions("[\"UsrNeverAdded_caption\"]");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a removal that has nothing to remove is not an error");
		response.RemovedResourceKeys.Should().BeNull(because: "nothing was removed");
		response.Warnings.Should().Contain(warning => warning.Contains("UsrNeverAdded_caption"),
			because: "the caller must learn that the key was not there");
	}

	[Test]
	[Description("A malformed remove-resources payload is rejected before any request.")]
	public void TryUpdatePage_ShouldRejectRemoval_WhenPayloadIsMalformed() {
		// Arrange
		PageUpdateOptions options = CreateOptions("{\"key\": 1}");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "remove-resources must be a JSON array of strings");
		response.Error.Should().Be(PageResourceRemoval.InvalidPayloadError,
			because: "the error must describe the expected shape");
		AssertNothingSaved();
	}

	[Test]
	[Description("A removal is refused when the save would create the replacing schema: that schema was never compared with a checksum.")]
	public void TryUpdatePage_ShouldRefuseRemoval_WhenSaveCreatesReplacingSchema() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("design-pkg-uid");
		hierarchyClient.GetParentSchemas(SchemaUId, "design-pkg-uid").Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient);
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]");
		options.ExpectedSchemaAbsent = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the conflict check passes a create-replacing save without comparing a checksum");
		response.Error.Should().Be(PageResourceRemoval.ChecksumNotVerifiedError,
			because: "the error must say the removal was not guarded by a comparison");
		AssertNothingSaved();
	}

	[Test]
	[Description("A replace-mode dry run reports the keys the removal would remove and saves nothing.")]
	public void TryUpdatePage_ShouldReportRemoval_WhenDryRun() {
		// Arrange
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", dryRun: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the dry run of a valid removal succeeds");
		response.DryRun.Should().BeTrue(because: "the response must say nothing was written");
		response.RemovedResourceKeys.Should().Equal([AddedKey],
			because: "the dry run must preview what the save would remove");
		AssertNothingSaved();
	}

	[Test]
	[Description("An append save with remove-resources merges the fragment into the stored body and removes the named entry.")]
	public void TryUpdatePage_ShouldRemoveNamedEntry_WhenAppendMode() {
		// Arrange: the stored body is a valid page, so the append fragment merges into it
		string escapedBody = Newtonsoft.Json.JsonConvert.ToString(ValidBody);
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$$"""
				{"success": true, "schema": {"body": {{{escapedBody}}}, "name": "{{{SchemaName}}}", "localizableStrings": [
				  {"uId": "11111111-0000-0000-0000-000000000001", "name": "{{{AddedKey}}}",
				   "values": [{"cultureName": "en-US", "value": "Added"}]},
				  {"uId": "11111111-0000-0000-0000-000000000002", "name": "{{{KeptKey}}}",
				   "values": [{"cultureName": "en-US", "value": "Kept"}]}
				]}}
				""");
		string fragment = ValidBody.Replace(
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"merge\",\"name\":\"SaveButton\",\"values\":{\"visible\":false}}]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", body: fragment);
		options.Mode = "append";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the checksum matches and the merged body does not reference the key");
		response.RemovedResourceKeys.Should().Equal([AddedKey],
			because: "an append save reports the registration it removed, the same as a replace save");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(payload => !payload.Contains(AddedKey) && payload.Contains(KeptKey)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A replace-mode dry run with remove-resources still runs the replace-mode placement-slot check on the body.")]
	public void TryUpdatePage_ShouldRejectPlacementWithoutSlot_WhenReplaceDryRunRemovesResources() {
		// Arrange: a move with a parentName but no propertyName; validate=false leaves only the mandatory checks
		string body = ValidBody.Replace(
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/",
			"/**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"move\",\"name\":\"Profile\",\"parentName\":\"Feed\",\"index\":0}]/**SCHEMA_VIEW_CONFIG_DIFF*/");
		PageUpdateOptions options = CreateOptions($"[\"{AddedKey}\"]", body: body, dryRun: true);
		options.Validate = false;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the dry run resolves the write and runs the same placement-slot check as the save");
		response.Error.Should().StartWith(PageUpdateCommand.PlacementSlotFailurePrefix,
			because: "a removal must not route a replace-mode dry run around the body checks");
		response.Error.Should().NotContain("In append mode",
			because: "the check runs in replace mode, on the caller's body");
		AssertNothingSaved();
	}
}
