namespace Clio.Tests.Command;

using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageUpdateCommandConflictTests
{
	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string SchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string SchemaName = "Test_FormPage";
	private const string ReplacingDesignPackageUId = "design-pkg-uid";

	private const string ValidBody =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	// A valid web body that inserts a crt.IndicatorWidget whose title binds an unregistered, non-Usr,
	// non-DS-bound localizable key — the ENG-93098 shape.
	private const string MetricBodyUnregisteredTitle =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"IndicatorWidget_CriticalRequests\"," +
		"\"parentName\":\"Main\",\"propertyName\":\"items\",\"values\":{\"type\":\"crt.IndicatorWidget\",\"config\":{" +
		"\"title\":\"#ResourceString(IndicatorWidget_CriticalRequests_title)#\"," +
		"\"text\":{\"template\":\"{0}\",\"metricMacros\":\"{0}\"}}}}]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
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
		ILogger logger = Substitute.For<ILogger>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema").Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema").Returns(SaveSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		StubNameMetadata();
		StubDesignerEndpoints();
		_command = new PageUpdateCommand(
			_applicationClient, _serviceUrlBuilder, logger, Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClient(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	private void StubNameMetadata() {
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{SchemaUId}}"}]}""");
	}

	private void StubChecksumRow(string checksum) {
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"Checksum": "{{checksum}}", "ModifiedOn": "2026-06-12T09:00:00"}]}""");
	}

	private void StubChecksumRowMissing() {
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""");
	}

	private void StubChecksumRowWithNullChecksum() {
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": [{"ModifiedOn": "2026-06-12T09:00:00"}]}""");
	}

	// The replacing schema does not yet exist in the design package, so the lookup by package must
	// return no rows — otherwise ResolveEditableUId treats it as an existing (non-replacing) schema.
	private void StubReplacingSchemaAbsentInPackage() {
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""");
	}

	private PageUpdateCommand CreateReplacingCommand() =>
		new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClient(isCreateReplacing: true));

	private void StubDesignerEndpoints() {
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "schema": {"body": "old body", "name": "{{SchemaName}}" } }""");
		_applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		// A require-checksum save is sent non-replayable (ENG-108457 review).
		_applicationClient.ExecuteNonReplayablePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
	}

	private static IPageDesignerHierarchyClient CreateHierarchyClient(bool isCreateReplacing = false) {
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		string designPackageUId = isCreateReplacing ? ReplacingDesignPackageUId : "test-pkg-uid";
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns(designPackageUId);
		hierarchyClient.GetParentSchemas(SchemaUId, designPackageUId).Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		return hierarchyClient;
	}

	private static PageUpdateOptions CreateOptions(
		string expectedChecksum = null,
		string expectedSchemaUId = null,
		bool expectedSchemaAbsent = false,
		bool force = false,
		bool dryRun = false) =>
		new() {
			SchemaName = SchemaName,
			Body = ValidBody,
			DryRun = dryRun,
			ExpectedChecksum = expectedChecksum,
			ExpectedSchemaUId = expectedSchemaUId,
			ExpectedSchemaAbsent = expectedSchemaAbsent,
			Force = force
		};

	[Test]
	[Description("TryUpdatePage must return a checksum-mismatch conflict and skip SaveSchema when the server checksum differs from the baseline.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenExpectedChecksumDiffersFromServer() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "an external modification must block the save");
		response.Conflict.Should().BeTrue(because: "the response must carry the machine-readable conflict marker");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the server checksum differs from the baseline checksum");
		response.ConflictDetails.ExpectedChecksum.Should().Be("baseline-checksum",
			because: "the details must show what the caller expected");
		response.ConflictDetails.ActualChecksum.Should().Be("server-checksum",
			because: "the details must show what the server currently holds");
		response.Error.Should().Contain("Re-run get-page",
			because: "the error must guide the agent to reload and rebase instead of retrying blindly");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must save despite a checksum mismatch when force=true, and populate the post-save checksum fields.")]
	public void TryUpdatePage_ShouldSaveSchemaAndReturnNewChecksum_WhenForceTrueDespiteChecksumMismatch() {
		// Arrange
		StubChecksumRow("fresh-after-save");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum", force: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "force=true deliberately bypasses the conflict check");
		response.Success.Should().BeTrue(because: "the save must proceed when forced");
		response.Conflict.Should().BeFalse(because: "no conflict is reported on a forced overwrite");
		response.NewChecksum.Should().Be("fresh-after-save",
			because: "a forced save must still return the fresh checksum so the caller can refresh its baseline");
		response.SavedSchemaUId.Should().Be(SchemaUId,
			because: "the caller needs to know which schema the save wrote to");
		_applicationClient.Received(1).ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must skip the conflict check and the post-save checksum query when no baseline options are supplied (regression-safe default).")]
	public void TryUpdatePage_ShouldSkipConflictCheck_WhenNoBaselineOptionsProvided() {
		// Arrange
		PageUpdateOptions options = CreateOptions();

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the legacy no-baseline flow must be unaffected");
		response.Success.Should().BeTrue(because: "the save must proceed exactly as before the feature");
		response.Conflict.Should().BeFalse(because: "no baseline means nothing to conflict with");
		response.NewChecksum.Should().BeNull(because: "the no-baseline path must cost zero extra SysSchema queries");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SelectQueryUrl, Arg.Is<string>(body => body.Contains("byUId")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must proceed and return the fresh checksum when the server checksum matches the baseline.")]
	public void TryUpdatePage_ShouldSaveSchema_WhenChecksumMatchesBaseline() {
		// Arrange
		StubChecksumRow("same-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "same-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a matching checksum proves no external modification happened");
		response.Success.Should().BeTrue(because: "the save must proceed on a clean baseline");
		response.NewChecksum.Should().Be("same-checksum",
			because: "the post-save refresh must report the current server checksum");
	}

	[Test]
	[Description("TryUpdatePage must preserve a stale caller checksum when target-package-uid names the existing package, so a concurrent edit is refused instead of overwritten.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenTargetPackageUidNamesExistingPackageAndChecksumIsStale() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.TargetPackageUId = "test-pkg-uid";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "an explicit checksum must remain an active precondition after target-package resolution");
		response.Conflict.Should().BeTrue(because: "a same-package target can still have been edited concurrently");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the resolved target exists and its checksum differs from the caller's pin");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must apply the CONDITIONAL on-disk baseline when target-package-uid resolves to the very schema it was captured for, so an UNPINNED caller - the ordinary case, since callers omit the optional pin and rely on the baseline - still gets a conflict instead of silently overwriting a concurrent writer (PR #1356 review).")]
	public void TryUpdatePage_ShouldReturnConflict_WhenTargetPackageUidResolvesToTheBaselineSchemaAndDiskBaselineIsStale() {
		// Arrange — no ExpectedChecksum: the baseline arrives only as the conditional one the guard carried.
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaUId = SchemaUId;
		options.ConditionalBaselineChecksum = "baseline-checksum";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the selector named the package that already owns the schema, so the baseline still describes the write's actual target and must keep protecting it");
		response.Conflict.Should().BeTrue(because: "the schema was edited concurrently");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the resolved target's server checksum differs from the baseline the guard recorded");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "a promoted baseline must also be refreshed after a successful save, or the next unpinned save arms from a superseded checksum");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must mark the conditional baseline as matched when a PINNED save's selector resolves to the schema the baseline describes, so the successful save refreshes it - without that, the caller's next UNPINNED save conflicted with its own previous save (issue #1538).")]
	public void TryUpdatePage_ShouldMarkTheBaselineMatched_WhenAPinnedSaveResolvesToTheBaselineSchema() {
		// Arrange — the caller pins the checksum the server currently holds, so the save proceeds.
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.ExpectedChecksum = "server-checksum";
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaUId = SchemaUId;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the pinned checksum matches the server's, so nothing was modified externally");
		response.Success.Should().BeTrue(because: "the save must land");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "the write landed on the very schema the on-disk baseline describes, so that baseline now holds a superseded checksum and must be refreshed");
		options.ExpectedChecksum.Should().Be("server-checksum",
			because: "the caller's explicit pin is the stronger witness and must keep governing the conflict check, unchanged by the refresh decision");
	}

	[Test]
	[Description("The target match compares schema UIds by VALUE, not by spelling: a braced --target-schema-uid against a bare recorded UId is the same schema written two ways, and reading it as a redirect reintroduces the issue #1538 stale baseline for that one input shape.")]
	public void TryUpdatePage_ShouldMarkTheBaselineMatched_WhenTheRecordedUIdIsSpelledDifferently() {
		// Arrange — the recorded baseline carries the braced spelling; the resolved schema carries the bare one.
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.ExpectedChecksum = "server-checksum";
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaUId = "{" + SchemaUId + "}";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the pin matches the server, so the save proceeds");
		response.Success.Should().BeTrue(because: "nothing about GUID spelling makes this an external modification");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "both spellings name the same schema, so the baseline describing it is still the one this save must refresh");
	}

	[Test]
	[Description("The downstream identity check must use the same VALUE comparison: an UNPINNED save promotes the recorded spelling into ExpectedSchemaUId, and comparing that braced spelling to the bare resolved UId as raw strings reported schema-uid-mismatch for one and the same schema (PR #1540 review, P3).")]
	public void TryUpdatePage_ShouldNotReportUIdMismatch_WhenAnUnpinnedSaveCarriesADifferentlySpelledUId() {
		// Arrange — no ExpectedChecksum: the promoted conditional baseline is the only witness, and it
		// carries the braced spelling of the very schema the selector resolves to.
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaUId = "{" + SchemaUId + "}";
		options.ConditionalBaselineChecksum = "server-checksum";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the promoted baseline matches the server checksum, so the save proceeds");
		response.Success.Should().BeTrue(
			because: "two spellings of the same GUID are the same schema — the identity check must not read them as a redirect");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "the write landed on the schema the on-disk baseline describes, so that baseline must be refreshed");
	}

	[Test]
	[Description("The value comparison must not turn into a loose one: a recorded UId that is not a GUID at all still falls back to an exact string comparison, so a non-matching value is not quietly accepted.")]
	public void TryUpdatePage_ShouldNotMarkTheBaselineMatched_WhenTheRecordedUIdIsNotAGuid() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.ExpectedChecksum = "server-checksum";
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaUId = "not-a-guid";

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Conflict.Should().BeFalse(because: "the pin matches the resolved target's checksum");
		options.ConditionalBaselineApplied.Should().BeFalse(
			because: "an unparseable recorded value that differs from the resolved UId is not evidence the write landed on the baseline's page");
	}

	[Test]
	[Description("TryUpdatePage must NOT mark the conditional baseline as matched when a PINNED save's selector resolves to a different schema - the genuine redirect, where refreshing would stamp another schema's identity into the schema-name-keyed baseline (issue #1538 AC-2).")]
	public void TryUpdatePage_ShouldNotMarkTheBaselineMatched_WhenAPinnedSaveResolvesElsewhere() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.ExpectedChecksum = "server-checksum";
		options.TargetPackageUId = "other-pkg-uid";
		options.ConditionalBaselineSchemaUId = "11111111-0000-0000-0000-000000000000";

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Conflict.Should().BeFalse(
			because: "the pin matches the resolved target's checksum, so nothing was modified externally");
		options.ConditionalBaselineApplied.Should().BeFalse(
			because: "the baseline describes another schema, so refreshing it from this write would corrupt the schema-name-keyed baseline");
	}

	[Test]
	[Description("TryUpdatePage must DISCARD the conditional baseline when the selector resolves to a different schema than the one it was captured for - that is the genuine redirect, where the baseline describes nothing about the write's target.")]
	public void TryUpdatePage_ShouldIgnoreTheConditionalBaseline_WhenTheResolvedTargetIsADifferentSchema() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = "other-pkg-uid";
		options.ConditionalBaselineSchemaUId = "11111111-0000-0000-0000-000000000000";
		options.ConditionalBaselineChecksum = "baseline-checksum";

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Conflict.Should().BeFalse(
			because: "a baseline captured for another schema is not evidence about this write's target, and refusing on it is the false conflict this change set removes");
		options.ExpectedChecksum.Should().BeNull(because: "an inapplicable baseline must not be promoted");
		options.ConditionalBaselineApplied.Should().BeFalse(because: "nothing was promoted, so nothing may be refreshed from it");
	}

	[Test]
	[Description("Issue #1741: a baseline that recorded no editable schema is carried by the design package get-page resolved. When target-package-uid resolves to that package (recorded braced and upper-case, typed bare and lower-case) and an editable schema now exists there, the save must be refused as schema-created-externally, exactly as the same save without the selector is. It used to save with success: true.")]
	public void TryUpdatePage_ShouldReturnSchemaCreatedExternally_WhenTargetPackageUidNamesTheAbsentBaselinePackage() {
		// Arrange — the hierarchy resolves an EXISTING editable schema in the targeted package.
		const string packageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetParentSchemas(SchemaUId, packageUId).Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = packageUId }
		]);
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient);
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = packageUId;
		options.ConditionalBaselineDesignPackageUId = "{" + packageUId.ToUpperInvariant() + "}";
		options.ConditionalBaselineSchemaAbsent = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(
			because: "the target is the design package the baseline was captured for, so the baseline still applies");
		response.Conflict.Should().BeTrue(because: "an editable schema appeared after get-page recorded none");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the baseline recorded no editable schema in that package, but the package now holds one");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "the package match is what decides that the baseline applies");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum a target-package-uid that resolves to the design package of an absent-schema baseline binds the promoted absence marker to that package, so the save proceeds and reports absence-checked.")]
	public void TryUpdatePage_ShouldSaveAndReportAbsenceChecked_WhenRequireChecksumAndTargetPackageUidNamesTheAbsentBaselinePackage() {
		// Arrange
		const string packageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";
		StubChecksumRow("fresh-after-save");
		StubReplacingSchemaAbsentInPackage();
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetParentSchemas(SchemaUId, packageUId).Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient);
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = packageUId;
		options.ConditionalBaselineDesignPackageUId = "{" + packageUId.ToUpperInvariant() + "}";
		options.ConditionalBaselineSchemaAbsent = true;
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the destination is the package the baseline was recorded for. Error: {response.Error}");
		response.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeAbsenceChecked,
			because: "the absence was checked for the package being written");
	}

	[Test]
	[Description("Issue #1741: the legitimate first save. When target-package-uid resolves to the design package of an absent-schema baseline (recorded braced and upper-case, typed bare and lower-case) and the replacing schema still does not exist, the save proceeds, and the baseline is marked applied so the successful save refreshes it.")]
	public void TryUpdatePage_ShouldSaveAndMarkTheBaselineApplied_WhenTargetPackageUidNamesTheAbsentBaselinePackageAndTheSchemaIsStillAbsent() {
		// Arrange — the hierarchy head lives in another package, so the write creates a replacing schema.
		const string packageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";
		StubChecksumRow("fresh-after-save");
		StubReplacingSchemaAbsentInPackage();
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetParentSchemas(SchemaUId, packageUId).Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient);
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = packageUId;
		options.ConditionalBaselineDesignPackageUId = "{" + packageUId.ToUpperInvariant() + "}";
		options.ConditionalBaselineSchemaAbsent = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "creating the replacing schema now is exactly what the absent baseline expects");
		response.Conflict.Should().BeFalse(because: "nothing was created externally");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "the save landed in the package the baseline describes, so that baseline must be refreshed");
		response.NewChecksum.Should().Be("fresh-after-save",
			because: "the applied baseline puts the post-save checksum query in play, which the refresh needs");
	}

	[Test]
	[Description("Issue #1741: a PINNED save whose target-package-uid names the design package of an absent-schema baseline. The caller's checksum keeps governing the conflict check, the absence marker is not armed (so an existing schema is not refused as schema-created-externally), and the baseline is marked applied so the successful save refreshes it.")]
	public void TryUpdatePage_ShouldLetThePinGovernAndMarkTheBaselineApplied_WhenAPinnedSaveNamesTheAbsentBaselinePackage() {
		// Arrange — the hierarchy resolves an EXISTING editable schema in the targeted package.
		const string packageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";
		StubChecksumRow("server-checksum");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetParentSchemas(SchemaUId, packageUId).Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = packageUId }
		]);
		PageUpdateCommand command = new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient,
			viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
		PageUpdateOptions options = CreateOptions(expectedChecksum: "server-checksum");
		options.TargetPackageUId = packageUId;
		options.ConditionalBaselineDesignPackageUId = "{" + packageUId.ToUpperInvariant() + "}";
		options.ConditionalBaselineSchemaAbsent = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the pinned checksum matches the server's, so nothing was modified externally");
		response.Conflict.Should().BeFalse(
			because: "the caller's pin is the stronger witness, so the absent-schema baseline must not refuse the save");
		options.ExpectedChecksum.Should().Be("server-checksum", because: "the caller's pin must stay unchanged");
		options.ExpectedSchemaAbsent.Should().BeFalse(because: "the absence marker must not be armed over a caller pin");
		options.ConditionalBaselineApplied.Should().BeTrue(
			because: "the save landed in the package the baseline describes, so that baseline must be refreshed");
	}

	[Test]
	[Description("Issue #1741: a target-package-uid that resolves to a DIFFERENT package than the one an absent-schema baseline was captured for is a real redirect. The baseline must stay dropped, or an existing schema in the other package would be refused as schema-created-externally.")]
	public void TryUpdatePage_ShouldIgnoreTheAbsentSchemaBaseline_WhenTargetPackageUidNamesAnotherPackage() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineDesignPackageUId = "other-pkg-uid";
		options.ConditionalBaselineSchemaAbsent = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a baseline captured for another package says nothing about this target");
		response.Conflict.Should().BeFalse(because: "refusing here would be a false conflict on a genuine redirect");
		options.ExpectedSchemaAbsent.Should().BeFalse(because: "an inapplicable baseline must not be promoted");
		options.ConditionalBaselineApplied.Should().BeFalse(because: "nothing was promoted, so nothing may be refreshed");
	}

	[Test]
	[Description("Issue #1741: on the target-schema-uid path the resolved context carries no design package, so an absent-schema baseline carried by design package must never be promoted there. Promoting it would refuse a real target-schema-uid redirect to an existing schema as schema-created-externally.")]
	public void TryUpdatePage_ShouldNotPromoteTheDesignPackageBaseline_WhenTargetSchemaUidIsSupplied() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetSchemaUId = SchemaUId;
		options.ConditionalBaselineDesignPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaAbsent = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "target-schema-uid bypasses package resolution, so the package baseline cannot apply");
		response.Conflict.Should().BeFalse(because: "refusing here would be a false conflict on a genuine redirect");
		options.ExpectedSchemaAbsent.Should().BeFalse(because: "the package baseline must not be promoted");
		options.ConditionalBaselineApplied.Should().BeFalse(because: "nothing was promoted, so nothing may be refreshed");
	}

	[Test]
	[Description("TryUpdatePage must return a schema-created-externally conflict when the baseline says absent but a replacing schema now exists.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenBaselineSaysAbsentButReplacingSchemaExists() {
		// Arrange
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a replacing schema created outside the session is an external modification");
		response.Conflict.Should().BeTrue(because: "the response must carry the conflict marker");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the baseline recorded no editable schema but the design package now contains one");
	}

	[Test]
	[Description("TryUpdatePage must return a schema-deleted-externally conflict when the baseline has a checksum but the editable schema row no longer exists.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenBaselineHasChecksumButSchemaRowMissing() {
		// Arrange
		StubChecksumRowMissing();
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "deletion of the editable schema outside the session is an external modification");
		response.Conflict.Should().BeTrue(because: "the response must carry the conflict marker");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaDeletedExternally,
			because: "the baseline expected an existing schema that is no longer in SysSchema");
	}

	[Test]
	[Description("TryUpdatePage must return a schema-uid-mismatch conflict when the resolved editable schema UId differs from the baseline UId.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenEditableSchemaUIdDiffersFromBaseline() {
		// Arrange
		PageUpdateOptions options = CreateOptions(
			expectedChecksum: "baseline-checksum",
			expectedSchemaUId: "11111111-0000-0000-0000-000000000000");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a different editable schema identity means the baseline no longer applies");
		response.Conflict.Should().BeTrue(because: "the response must carry the conflict marker");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaUIdMismatch,
			because: "the resolved editable UId does not match the baseline UId");
		response.ConflictDetails.ActualSchemaUId.Should().Be(SchemaUId,
			because: "the details must show which schema the write would actually target");
	}

	[Test]
	[Description("TryUpdatePage must save (no conflict) when the baseline says absent and the replacing schema is the legitimate first-time write being created now.")]
	public void TryUpdatePage_ShouldSaveSchema_WhenBaselineAbsentAndIsCreateReplacing() {
		// Arrange
		StubChecksumRow("fresh-after-save");
		StubReplacingSchemaAbsentInPackage();
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "an absent baseline plus a replacing-schema write is the legitimate first-time save, not an external modification");
		response.Success.Should().BeTrue(because: "the first-time replacing write must proceed");
		response.Conflict.Should().BeFalse(because: "creating the replacing schema now is exactly what the absent baseline expects");
		_applicationClient.Received(1).ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must return a schema-deleted-externally conflict when the baseline has a checksum but the editable schema now only exists as a replacing (not-yet-saved) schema.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenBaselineHasChecksumButIsCreateReplacing() {
		// Arrange
		StubReplacingSchemaAbsentInPackage();
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a baseline expecting an existing editable schema cannot reconcile with a replacing-only schema state");
		response.Conflict.Should().BeTrue(because: "the response must carry the conflict marker");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaDeletedExternally,
			because: "the editable schema the baseline expected is gone — only a replacing schema remains");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must fail open (save, no conflict) when the server row is present but its Checksum is NULL/blank, distinguishing 'checksum unavailable' from a value mismatch.")]
	public void TryUpdatePage_ShouldSaveSchema_WhenServerChecksumIsNull() {
		// Arrange
		StubChecksumRowWithNullChecksum();
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a present row with a NULL checksum is checksum-unavailable, not proof of an external edit");
		response.Conflict.Should().BeFalse(because: "fail-open avoids the misleading 'modified externally' that would loop the agent");
		_applicationClient.Received(1).ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage must report conflicts on dry-run too, before the dry-run short-circuit.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenDryRunWithStaleChecksum() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum", dryRun: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "dry-run must surface the conflict so the agent learns about it before a real save");
		response.Conflict.Should().BeTrue(because: "dry-run reports the same conflict contract as a real save");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the conflict reason is identical regardless of dry-run");
	}

	[Test]
	[Description("TryUpdatePage on a dry run surfaces an unresolved inserted widget title as a WARNING (not a hard failure) so update-page --dry-run does not report clean for exactly the ENG-93098 body a real save rejects.")]
	public void TryUpdatePage_ShouldWarnOnUnresolvedWidgetTitle_WhenDryRun() {
		// Arrange
		PageUpdateOptions options = CreateOptions(dryRun: true);
		options.Body = MetricBodyUnregisteredTitle;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(
			because: "a dry run validates without saving and must not hard-fail on the body-only heuristic (no schema context)");
		response.Success.Should().BeTrue(because: "dry run does not save, so it reports success");
		response.DryRun.Should().BeTrue(because: "the response reflects dry-run mode");
		response.Warnings.Should().NotBeNullOrEmpty(
			because: "the unresolved widget title must surface as a dry-run warning instead of a silent green result");
		response.Warnings.Should().Contain(
			w => w.Contains("IndicatorWidget_CriticalRequests_title") && w.Contains("render raw"),
			because: "the advisory must name the unresolved key and the raw-render failure");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TryUpdatePage on a dry run does NOT warn when the widget-title resource is supplied — the binding will resolve.")]
	public void TryUpdatePage_ShouldNotWarnOnWidgetTitle_WhenDryRunAndResourceProvided() {
		// Arrange
		PageUpdateOptions options = CreateOptions(dryRun: true);
		options.Body = MetricBodyUnregisteredTitle;
		options.Resources = "{\"IndicatorWidget_CriticalRequests_title\": \"Critical Requests\"}";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the dry run validates successfully");
		response.Success.Should().BeTrue(because: "dry run does not save");
		response.Warnings.Should().BeNullOrEmpty(
			because: "the title key is registered via resources, so the binding resolves and no warning is emitted");
	}

	[Test]
	[Description("ENG-103711: a selector save that resolves elsewhere than the conditional baseline records where the write went and reports conflictCheck: not-applied, so the caller can tell the user the save was unchecked.")]
	public void TryUpdatePage_ShouldReportTheCheckNotApplied_WhenTheSelectorResolvesElsewhere() {
		// Arrange
		StubChecksumRow("server-checksum");
		const string redirectedSchemaUId = "22222222-0000-0000-0000-000000000000";
		PageUpdateOptions options = CreateOptions();
		options.TargetSchemaUId = redirectedSchemaUId;
		options.ConditionalBaselineSchemaUId = SchemaUId;
		options.ConditionalBaselineChecksum = "baseline-checksum";

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Success.Should().BeTrue(because: $"the redirected save is not refused. Error: {response.Error}");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
			because: "the baseline describes another schema, so nothing was compared");
		options.ConflictCheckApplied.Should().BeFalse(because: "the write was let through without a comparison");
		options.ResolvedWriteTarget.Should().Be($"schema {redirectedSchemaUId}",
			because: "the outcome warning must name where the unchecked write went");
	}

	[Test]
	[Description("ENG-103711: a selector save that resolves to the baseline schema reports conflictCheck: applied, also when the comparison refuses the save.")]
	public void TryUpdatePage_ShouldReportTheCheckApplied_WhenTheSelectorResolvesToTheBaselineSchema() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetPackageUId = "test-pkg-uid";
		options.ConditionalBaselineSchemaUId = SchemaUId;
		options.ConditionalBaselineChecksum = "baseline-checksum";

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Conflict.Should().BeTrue(because: "the promoted baseline is stale");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the resolved target was compared with the baseline");
		options.ResolvedWriteTarget.Should().BeNull(because: "the write resolved to the page the baseline describes");
	}

	[Test]
	[Description("ENG-103711: a forced save reports conflictCheck: not-applied, because the check is skipped by request.")]
	public void TryUpdatePage_ShouldReportTheCheckNotApplied_WhenForced() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum", force: true);

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Success.Should().BeTrue(because: "force overwrites despite the stale pin");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
			because: "a forced save is not compared with any baseline");
	}

	[Test]
	[Description("ENG-103711: a save that fails before its target is resolved carries no conflictCheck, so nothing is claimed about a check that never ran.")]
	public void TryUpdatePage_ShouldOmitTheConflictCheck_WhenTheSaveFailsBeforeResolution() {
		// Arrange
		PageUpdateOptions options = CreateOptions();
		options.SchemaName = null;

		// Act
		_command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		response.Success.Should().BeFalse(because: "a schema name is required");
		response.ConflictCheck.Should().BeNull(because: "the target was never resolved");
	}

	private void StubChecksumRowSequence(string first, params string[] rest) {
		static string Row(string checksum) =>
			$$"""{"success": true, "rows": [{"Checksum": "{{checksum}}", "ModifiedOn": "2026-06-12T09:00:00"}]}""";
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(Row(first), System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(rest, Row)));
	}

	[Test]
	[Description("ENG-108457 AC2: with require-checksum and no checksum baseline, the save is refused with a checksum-missing conflict instead of saving with conflictCheck: not-applied.")]
	public void TryUpdatePage_ShouldReturnChecksumMissingConflict_WhenRequireChecksumAndNoBaseline() {
		// Arrange
		PageUpdateOptions options = CreateOptions();
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "require-checksum forbids a save that cannot be checked");
		response.Conflict.Should().BeTrue(because: "the refusal is a machine-readable conflict");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMissing,
			because: "no checksum baseline was available");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "AC2 requires a conflict rather than conflictCheck: not-applied");
		response.Error.Should().Contain("editable.checksum",
			because: "the message must say how to supply the missing baseline");
		response.Error.Should().NotContain("modified outside this session",
			because: "nothing was modified externally, and the external-modification advice would loop the agent");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 AC2: with require-checksum, a blank server checksum is refused with a checksum-unavailable conflict instead of failing open.")]
	public void TryUpdatePage_ShouldReturnChecksumUnavailableConflict_WhenRequireChecksumAndServerChecksumIsBlank() {
		// Arrange
		StubChecksumRowWithNullChecksum();
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "require-checksum turns the fail-open path into a refusal");
		response.Conflict.Should().BeTrue(because: "the refusal is a machine-readable conflict");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumUnavailable,
			because: "the server stores no checksum for the schema");
		response.ConflictDetails.ActualSchemaUId.Should().Be(SchemaUId,
			because: "the details must name the schema that has no checksum");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "AC2 requires a conflict rather than conflictCheck: not-applied");
		response.Error.Should().Contain("Retrying returns the same conflict",
			because: "a blind retry cannot succeed and the message must say so");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 AC1: with require-checksum, an edit committed after the first check but before the save request is caught by the re-check, and nothing is written.")]
	public void TryUpdatePage_ShouldReturnConflictAndNotSave_WhenChecksumChangesBeforeTheSaveRequest() {
		// Arrange
		StubChecksumRowSequence("baseline-checksum", "changed-by-someone-else");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the checksum changed between the first check and the save");
		response.Conflict.Should().BeTrue(because: "the re-check must report the external edit as a conflict");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the re-read checksum differs from the baseline");
		response.ConflictDetails.ActualChecksum.Should().Be("changed-by-someone-else",
			because: "the details must carry the checksum the re-check saw");
		_applicationClient.Received(2).ExecutePostRequest(
			SelectQueryUrl, Arg.Is<string>(body => body.Contains("byUId")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	private void StubSavedDtoPackage(string packageUId) {
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "schema": {"body": "old body", "name": "{{SchemaName}}", "package": {"uId": "{{packageUId}}"} } }""");
	}

	private void StubTwoPackageChecksumRows(string otherChecksum, string savedFirst, params string[] savedRest) {
		string Rows(string saved) =>
			$$"""{"success": true, "rows": [{"Checksum": "{{otherChecksum}}", "ModifiedOn": "2026-06-12T09:00:00", "PackageUId": "other-pkg-uid"}, {"Checksum": "{{saved}}", "ModifiedOn": "2026-06-12T09:00:00", "PackageUId": "test-pkg-uid"}]}""";
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(Rows(savedFirst), System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(savedRest, Rows)));
	}

	[Test]
	[Description("ENG-108457 review: when the schema UId is stored in several packages, require-checksum compares the row in the package the save writes to. An edit to that row is a conflict even though the first row by UId keeps the baseline checksum.")]
	public void TryUpdatePage_ShouldReturnConflict_WhenRequireChecksumAndOnlyTheSavedPackageRowChanged() {
		// Arrange
		StubSavedDtoPackage("test-pkg-uid");
		StubTwoPackageChecksumRows("baseline-checksum", "baseline-checksum", "changed-by-someone-else");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the row the save would overwrite changed after the first check");
		response.Conflict.Should().BeTrue(because: "the re-check must report the external edit as a conflict");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the saved package's row no longer carries the baseline checksum");
		response.ConflictDetails.ActualChecksum.Should().Be("changed-by-someone-else",
			because: "the comparison must read the saved package's row, not the first row by UId");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: with the schema UId stored in several packages, a require-checksum save whose own package row still matches is saved with the recheck-before-save guarantee.")]
	public void TryUpdatePage_ShouldSaveWithRecheckGuarantee_WhenRequireChecksumAndTheSavedPackageRowStillMatches() {
		// Arrange
		StubSavedDtoPackage("test-pkg-uid");
		StubTwoPackageChecksumRows("other-package-checksum", "baseline-checksum", "baseline-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the row in the saved package matched on both reads");
		response.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeRecheckBeforeSave,
			because: "the comparison read the row the save overwrites");
		_applicationClient.Received(1).ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: when the schema UId is stored in several packages and none of them is the package the save writes to, require-checksum refuses the save instead of comparing an arbitrary row.")]
	public void TryUpdatePage_ShouldRefuseAndNotSave_WhenRequireChecksumAndTheSavedRowIsAmbiguous() {
		// Arrange
		StubSavedDtoPackage("third-pkg-uid");
		StubTwoPackageChecksumRows("baseline-checksum", "baseline-checksum", "baseline-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "no single row is the one the save would overwrite");
		response.Success.Should().BeFalse(because: "nothing was written");
		response.Error.Should().Contain("stored in 2 packages",
			because: "the message must say why the save was refused");
		response.ConflictGuarantee.Should().BeNull(because: "no guarantee applies to a refused save");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457: a require-checksum save whose checksum still matches right before the save request succeeds and reports the recheck-before-save guarantee.")]
	public void TryUpdatePage_ShouldSaveAndReportRecheckGuarantee_WhenRequireChecksumAndChecksumStillMatches() {
		// Arrange
		StubChecksumRowSequence("baseline-checksum", "baseline-checksum", "fresh-after-save");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the checksum matched on both reads");
		response.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeRecheckBeforeSave,
			because: "the response must state which guarantee the save got");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the save was compared with its baseline");
		response.NewChecksum.Should().Be("fresh-after-save",
			because: "the post-save refresh still runs after the re-check");
		_applicationClient.Received(1).ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: a require-checksum save is never replayed after a re-login. When the save request meets an expired session, the call fails after that single request: no second SaveSchema is sent without a fresh checksum read, and no conflictGuarantee is reported.")]
	public void TryUpdatePage_ShouldFailWithoutReplayingTheSave_WhenRequireChecksumAndTheSaveMeetsAnExpiredSession() {
		// Arrange
		StubChecksumRowSequence("baseline-checksum", "baseline-checksum", "fresh-after-save");
		// What a non-replayable request hands back after the client signed in again: the login page it got.
		_applicationClient.ExecuteNonReplayablePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("<html><body><form action=\"/Login/NuiLogin.aspx\"></form></body></html>");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the save met an expired session and must not be reported as saved");
		response.Success.Should().BeFalse(because: "nothing confirms the save");
		response.ConflictGuarantee.Should().BeNull(
			because: "a guarantee is reported only for a save that succeeded right after its last read");
		_applicationClient.Received(1).ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 AC3: without require-checksum a checked save keeps its previous shape: no re-check before the save and no conflictGuarantee.")]
	public void TryUpdatePage_ShouldNotRecheckOrReportGuarantee_WhenRequireChecksumIsNotSet() {
		// Arrange
		StubChecksumRow("same-checksum");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "same-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a matching checksum still saves");
		response.ConflictGuarantee.Should().BeNull(because: "the field belongs to require-checksum saves only");
		_applicationClient.Received(2).ExecutePostRequest(
			SelectQueryUrl, Arg.Is<string>(body => body.Contains("byUId")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.Received(1).ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 AC3: without require-checksum a blank server checksum still fails open, exactly as before.")]
	public void TryUpdatePage_ShouldStillFailOpen_WhenServerChecksumIsBlankAndRequireChecksumIsNotSet() {
		// Arrange
		StubChecksumRowWithNullChecksum();
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the default behaviour must not change");
		response.ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
			because: "a blank checksum is still reported as an unchecked save by default");
		response.ConflictGuarantee.Should().BeNull(because: "no guarantee is claimed without require-checksum");
	}

	[Test]
	[Description("ENG-108457: require-checksum and force contradict each other, so the save is refused before anything is read or written.")]
	public void TryUpdatePage_ShouldRefuse_WhenRequireChecksumIsCombinedWithForce() {
		// Arrange
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum", force: true);
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "force must not silently win over require-checksum");
		response.Error.Should().Contain("cannot be combined", because: "the caller must learn which options clash");
		response.Conflict.Should().BeFalse(because: "this is invalid input, not an external modification");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457: a require-checksum save that creates the replacing schema an absent baseline expects proceeds and reports the absence-checked guarantee.")]
	public void TryUpdatePage_ShouldSaveAndReportAbsenceChecked_WhenRequireChecksumAndBaselineAbsentAndIsCreateReplacing() {
		// Arrange
		StubChecksumRow("fresh-after-save");
		StubReplacingSchemaAbsentInPackage();
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = ReplacingDesignPackageUId;
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the recorded absence is a baseline, so the first save of a replacing schema is checked");
		response.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeAbsenceChecked,
			because: "a new schema has no checksum to re-read, and the response must say what was checked instead");
		// Two design-package lookups: target resolution and the require-checksum absence re-check, which is
		// also the concurrent-create guard right before the create (issue #2038), so no third lookup runs.
		_applicationClient.Received(2).ExecutePostRequest(
			SelectQueryUrl, Arg.Is<string>(body => body.Contains("byPackage")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum the strict absence re-check is the last request before SaveSchema; no further package lookup (whose errors would be discarded) runs between them.")]
	public void TryUpdatePage_ShouldSendSaveSchemaRightAfterTheStrictAbsenceCheck_WhenRequireChecksumCreatesTheReplacingSchema() {
		// Arrange
		StubChecksumRow("fresh-after-save");
		StubDesignerEndpoints();
		// A third lookup, if one ran before the save, would fail; the strict check must be the last read.
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""", """{"success": true, "rows": []}""", """{"success": false}""");
		List<string> requests = [];
		_applicationClient
			.When(client => client.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()))
			.Do(call => requests.Add(call.ArgAt<string>(0) == SelectQueryUrl && call.ArgAt<string>(1).Contains("byPackage")
				? "byPackage"
				: call.ArgAt<string>(0)));
		// The strict save itself is sent non-replayable.
		_applicationClient
			.When(client => client.ExecuteNonReplayablePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()))
			.Do(call => requests.Add(call.ArgAt<string>(0)));
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = ReplacingDesignPackageUId;
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the strict re-check proved the schema absent. Error: {response.Error}");
		response.ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeAbsenceChecked,
			because: "the save rests on the strict absence check");
		int saveIndex = requests.IndexOf(SaveSchemaUrl);
		saveIndex.Should().BeGreaterThan(0, because: "the save must be sent once the absence is proven");
		requests[saveIndex - 1].Should().Be("byPackage",
			because: "no request may run between the strict absence check and SaveSchema");
		requests.Take(saveIndex).Count(request => request == "byPackage").Should().Be(2,
			because: "target resolution and the strict re-check are the only package lookups before the save");
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum an absence baseline recorded for design package A does not cover a save that resolves to an empty design package B; the save is refused as checksum-missing and SaveSchema is never posted.")]
	public void TryUpdatePage_ShouldReturnChecksumMissing_WhenRequireChecksumAndTheAbsenceBaselineWasRecordedForAnotherPackage() {
		// Arrange
		StubReplacingSchemaAbsentInPackage();
		StubDesignerEndpoints();
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the agent never read the package the save would create the schema in");
		response.Conflict.Should().BeTrue(because: $"the refusal must be a conflict. Error: {response.Error}");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMissing,
			because: "an absence marker for another package is no baseline for this destination");
		response.ConflictGuarantee.Should().BeNull(because: "no guarantee may be claimed for a save that was not sent");
		response.Error.Should().Contain("0f3c1d2e-aaaa-bbbb-cccc-1234567890ab").And.Contain(ReplacingDesignPackageUId,
			because: "the caller must see both the recorded and the resolved package");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum an absence baseline that does not name the design package it was recorded for is refused as checksum-missing and SaveSchema is never posted.")]
	public void TryUpdatePage_ShouldReturnChecksumMissing_WhenRequireChecksumAndTheAbsenceBaselineNamesNoPackage() {
		// Arrange
		StubReplacingSchemaAbsentInPackage();
		StubDesignerEndpoints();
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "nothing ties the absence marker to the package being written");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMissing,
			because: "an unbound absence marker is no baseline under require-checksum");
		response.Error.Should().Contain("does not name the design package",
			because: "the caller must learn why the recorded baseline does not apply");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: without require-checksum the absence baseline is not bound to a package, so the default path keeps saving when the recorded package differs.")]
	public void TryUpdatePage_ShouldSave_WhenRequireChecksumIsNotSetAndTheAbsenceBaselineWasRecordedForAnotherPackage() {
		// Arrange
		StubChecksumRow("fresh-after-save");
		StubReplacingSchemaAbsentInPackage();
		StubDesignerEndpoints();
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the default path is unchanged. Error: {response.Error}");
		_applicationClient.Received(1).ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum a replacing schema created in the target package after the target was resolved is caught by the absence re-check before the save request, and nothing is written.")]
	public void TryUpdatePage_ShouldReturnSchemaCreatedExternally_WhenRequireChecksumAndTheReplacingSchemaAppearsBeforeTheSave() {
		// Arrange
		const string createdUId = "33333333-0000-0000-0000-000000000000";
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				"""{"success": true, "rows": []}""",
				$$"""{"success": true, "rows": [{"UId": "{{createdUId}}"}]}""");
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = ReplacingDesignPackageUId;
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the schema the save would create already exists");
		response.Conflict.Should().BeTrue(because: $"the re-check must report the external creation as a conflict. Error: {response.Error}");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the baseline recorded the schema as absent");
		response.ConflictDetails.ActualSchemaUId.Should().Be(createdUId,
			because: "the details must name the schema that appeared");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum a failed absence re-check is a plain failure, not a pass as \"still absent\", and nothing is written.")]
	public void TryUpdatePage_ShouldFailWithoutConflict_WhenRequireChecksumAndTheAbsenceRecheckFails() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""", """{"success": false}""");
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = ReplacingDesignPackageUId;
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "an absence that could not be checked is not proven");
		response.Conflict.Should().BeFalse(because: "a failed read proves nothing about an external change");
		response.Error.Should().Contain("Retry the same call",
			because: "the caller must learn that a plain retry is the right reaction");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase("""{"success": true}""")]
	[TestCase("""{"success": true, "rows": null}""")]
	[TestCase("""{"success": true, "rows": [{}]}""")]
	[TestCase("""{"success": true, "rows": [{"UId": ""}]}""")]
	[TestCase("""{"success": true, "rows": [{"UId": "not-a-guid"}]}""")]
	[Description("ENG-108457 review: under require-checksum an incomplete absence re-check (success without a rows array, or a returned row without a valid UId) is inconclusive, so nothing is written and no absence-checked guarantee is reported.")]
	public void TryUpdatePage_ShouldRefuseTheSave_WhenRequireChecksumAndTheAbsenceRecheckIsIncomplete(string recheckResponse) {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""", recheckResponse);
		PageUpdateCommand command = CreateReplacingCommand();
		PageUpdateOptions options = CreateOptions(expectedSchemaAbsent: true);
		options.ExpectedSchemaAbsentDesignPackageUId = ReplacingDesignPackageUId;
		options.RequireChecksum = true;

		// Act
		bool result = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "only a well-formed empty result proves the schema is still absent");
		response.Conflict.Should().BeFalse(because: "an incomplete read proves nothing about an external change");
		response.ConflictGuarantee.Should().BeNull(because: "no guarantee may be claimed for a save that was not sent");
		response.Error.Should().Contain("Retry the same call",
			because: "the caller must learn that a plain retry is the right reaction");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457: with require-checksum, a selector that resolves away from the baseline schema discards the baseline, so the save is refused as checksum-missing.")]
	public void TryUpdatePage_ShouldReturnChecksumMissing_WhenRequireChecksumAndTheSelectorResolvesElsewhere() {
		// Arrange
		StubChecksumRow("server-checksum");
		PageUpdateOptions options = CreateOptions();
		options.TargetSchemaUId = "22222222-0000-0000-0000-000000000000";
		options.ConditionalBaselineSchemaUId = SchemaUId;
		options.ConditionalBaselineChecksum = "baseline-checksum";
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a redirected write has no applicable baseline");
		response.Conflict.Should().BeTrue(because: $"the refusal must be a conflict. Error: {response.Error}");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMissing,
			because: "the discarded baseline leaves nothing to compare with");
	}

	[Test]
	[Description("ENG-108457: a require-checksum dry run with no baseline returns the same checksum-missing conflict the real save would.")]
	public void TryUpdatePage_ShouldReturnChecksumMissing_WhenRequireChecksumDryRunHasNoBaseline() {
		// Arrange
		PageUpdateOptions options = CreateOptions(dryRun: true);
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a dry run must predict the refusal of the real save");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMissing,
			because: "the dry run runs the same check");
		response.DryRun.Should().BeTrue(because: "the failure is stamped as a dry-run failure");
	}

	[Test]
	[Description("ENG-108457 review: a baseline recorded for an unpublished schema names the schema but carries a blank checksum. Under require-checksum it must reach the server and report checksum-unavailable, not checksum-missing, whose advice (re-run get-page) loops on the same blank checksum.")]
	public void TryUpdatePage_ShouldReturnChecksumUnavailable_WhenRequireChecksumAndTheBaselineChecksumIsBlank() {
		// Arrange
		StubChecksumRowWithNullChecksum();
		PageUpdateOptions options = CreateOptions(expectedChecksum: "", expectedSchemaUId: SchemaUId);
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the save still cannot be checked");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumUnavailable,
			because: "the baseline exists; it is the server that has no checksum");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: a blank-checksum baseline whose schema has since been published (the server now has a checksum) is a stale read under require-checksum and is refused as checksum-mismatch.")]
	public void TryUpdatePage_ShouldReturnChecksumMismatch_WhenRequireChecksumAndTheBlankBaselineSchemaGotAChecksum() {
		// Arrange
		StubChecksumRow("published-since");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "", expectedSchemaUId: SchemaUId);
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the schema changed after the baseline was recorded");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the server checksum no longer matches the blank one get-page recorded");
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum a failed checksum read in the pre-save re-check is a plain failure, not a schema-deleted-externally conflict, and nothing is saved.")]
	public void TryUpdatePage_ShouldFailWithoutConflict_WhenRequireChecksumAndTheRecheckReadFails() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				"""{"success": true, "rows": [{"Checksum": "baseline-checksum", "ModifiedOn": "2026-06-12T09:00:00"}]}""",
				"""{"success": false}""");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "an unreadable checksum cannot be verified");
		response.Conflict.Should().BeFalse(because: "a failed read proves nothing about an external change");
		response.Error.Should().Contain("Retry the same call",
			because: "the caller must learn that a plain retry is the right reaction");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase("""{"success": true}""")]
	[TestCase("""{"success": true, "rows": null}""")]
	[Description("ENG-108457 review: under require-checksum a pre-save checksum re-read that succeeds without a rows array is a failed read, not a schema-deleted-externally conflict, and nothing is saved.")]
	public void TryUpdatePage_ShouldFailWithoutConflict_WhenRequireChecksumAndTheRecheckHasNoRowsArray(string recheckResponse) {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				"""{"success": true, "rows": [{"Checksum": "baseline-checksum", "ModifiedOn": "2026-06-12T09:00:00"}]}""",
				recheckResponse);
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a malformed checksum read cannot verify the schema");
		response.Conflict.Should().BeFalse(
			because: $"a response without rows proves nothing about a deletion. Reason: {response.ConflictDetails?.Reason}");
		response.ConflictGuarantee.Should().BeNull(because: "no guarantee may be claimed for a save that was not sent");
		response.Error.Should().Contain("Retry the same call",
			because: "the caller must learn that a plain retry is the right reaction");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457 review: without require-checksum a checksum read that succeeds without a rows array keeps its earlier verdict, schema-deleted-externally, so the default path is unchanged.")]
	public void TryUpdatePage_ShouldKeepSchemaDeletedExternally_WhenNotRequireChecksumAndTheChecksumReadHasNoRowsArray() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the default path still reads no row as a deleted schema");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaDeletedExternally,
			because: "the default behaviour must stay unchanged");
	}

	[Test]
	[Description("ENG-108457 review: under require-checksum a schema deleted between the first check and the pre-save re-check (the re-read finds no row) is reported as schema-deleted-externally, decided by the query result rather than its error text, and nothing is saved.")]
	public void TryUpdatePage_ShouldReturnSchemaDeletedExternally_WhenRequireChecksumAndTheSchemaIsDeletedBeforeTheSave() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl,
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				"""{"success": true, "rows": [{"Checksum": "baseline-checksum", "ModifiedOn": "2026-06-12T09:00:00"}]}""",
				"""{"success": true, "rows": []}""");
		PageUpdateOptions options = CreateOptions(expectedChecksum: "baseline-checksum");
		options.RequireChecksum = true;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the schema no longer exists");
		response.Conflict.Should().BeTrue(because: $"a deleted schema is an external modification. Error: {response.Error}");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaDeletedExternally,
			because: "the re-read query succeeded and returned no row");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}
}
