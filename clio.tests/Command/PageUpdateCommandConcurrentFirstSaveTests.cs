namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

/// <summary>
/// Issue #2038: two writers that make the FIRST save of one page at the same time must end with ONE replacing
/// schema in the design package. Both find no replacing schema there and take the create branch; the replacing
/// schema's UId is therefore derived from the design package and the page name, so both send one UId and the
/// platform (find-by-UId, unique index on UId + package) converges them. When the overlapping insert is refused,
/// update-page retries once into the schema the other writer created.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageUpdateCommandConcurrentFirstSaveTests {

	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string BaseSchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string DesignPackageUId = "7d535b7f-d6d1-43bc-bba1-1290f4f4be0f";
	private const string SchemaName = "ClioMcp_BlankPageToSave";
	private const string SaveRefused = """{"success": false, "errorInfo": {"message": "duplicate key value violates unique constraint \"IUSysSchemaUIdSysPackageId\""}}""";
	private const string SaveAccepted = """{"success": true}""";

	private const string WebBody =
		"define(\"ClioMcp_BlankPageToSave\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private List<string> _savedPayloads;
	private Func<string> _replacingSchemaInPackage;
	private Queue<string> _saveAnswers;
	private Queue<int> _saveStatuses;
	private int _packageLookups;

	[SetUp]
	public void SetUp() {
		_savedPayloads = [];
		_replacingSchemaInPackage = () => null;
		_saveAnswers = new Queue<string>();
		_saveStatuses = new Queue<int>();
		_packageLookups = 0;
		_applicationClient = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(b => !b.Contains("byUId") && !b.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{BaseSchemaUId}}"}]}""");
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(b => b.Contains("byPackage")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				_packageLookups++;
				return _replacingSchemaInPackage() is { } uId
					? $$"""{"success": true, "rows": [{"UId": "{{uId}}"}]}"""
					: """{"success": true, "rows": []}""";
			});
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			// The designer returns the schema it was asked for, with its own UId.
			.Returns(call => $$"""{"success": true, "schema": {"uId": "{{JObject.Parse(call.ArgAt<string>(1))["schemaUId"]}}", "body": "old body", "name": "{{SchemaName}}" } }""");
		_applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				_savedPayloads.Add(call.ArgAt<string>(1));
				return _saveAnswers.Count > 0 ? _saveAnswers.Dequeue() : SaveAccepted;
			});
		// Designer requests keep the HTTP status: the save's comes from _saveStatuses (200 when empty), the
		// body from the same routes as above.
		((IStatusPreservingApplicationClient)_applicationClient)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(call => {
				string url = call.ArgAt<string>(1);
				string body = _applicationClient.ExecutePostRequest(url, call.ArgAt<string>(2), call.ArgAt<int>(3),
					call.ArgAt<int>(4), call.ArgAt<int>(5));
				int status = url == SaveSchemaUrl && _saveStatuses.Count > 0 ? _saveStatuses.Dequeue() : 200;
				return new SiteHttpResponse(status, body);
			});
	}

	[TearDown]
	public void TearDown() {
		_applicationClient.ClearReceivedCalls();
	}

	private static IPageDesignerHierarchyClient HierarchyClient() {
		IPageDesignerHierarchyClient client = Substitute.For<IPageDesignerHierarchyClient>();
		client.GetDesignPackageUId(BaseSchemaUId).Returns(DesignPackageUId);
		// The page lives in another package than the design package, so a save with no replacing schema in the
		// design package takes the create branch.
		client.GetParentSchemas(BaseSchemaUId, DesignPackageUId).Returns([
			new PageDesignerHierarchySchema {
				UId = BaseSchemaUId, Name = SchemaName, PackageUId = "eedeee76-c4cf-4d00-850e-89cb8f7efe8a",
				PackageName = "AutoTestClioMcp", SchemaType = 9, Body = WebBody
			}
		]);
		return client;
	}

	private PageUpdateCommand Command() =>
		new(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), HierarchyClient());

	// Force, as the e2e test of the race passes it: the save reports the schema it wrote.
	private static PageUpdateOptions Options() => new() { SchemaName = SchemaName, Body = WebBody, Force = true };

	// The baseline get-page leaves when the design package holds no schema of the page; no force.
	private static PageUpdateOptions AbsenceBaselineOptions() =>
		new() { SchemaName = SchemaName, Body = WebBody, ExpectedSchemaAbsent = true };

	private static string SavedUId(string payload) => JObject.Parse(payload)["uId"]?.ToString();

	[Test]
	[Description("Two writers that both find no replacing schema in the design package send the SAME replacing-schema UId, so the platform can converge them on one schema instead of creating two.")]
	public void TryUpdatePage_Should_SendOneReplacingUId_When_TwoWritersBothTakeTheCreateBranch() {
		// Arrange
		PageUpdateCommand first = Command();
		PageUpdateCommand second = Command();

		// Act
		bool firstSaved = first.TryUpdatePage(Options(), out PageUpdateResponse firstResponse);
		bool secondSaved = second.TryUpdatePage(Options(), out PageUpdateResponse secondResponse);

		// Assert
		firstSaved.Should().BeTrue(because: $"the first create must succeed: {firstResponse?.Error}");
		secondSaved.Should().BeTrue(because: $"the second create must succeed: {secondResponse?.Error}");
		_savedPayloads.Should().HaveCount(2, because: "each writer sends exactly one save");
		_savedPayloads.Select(SavedUId).Distinct().Should().ContainSingle(
			because: "two random UIds are what left two replacing schemas of one page in the design package (issue #2038)");
		SavedUId(_savedPayloads[0]).Should().Be(ReplacingSchemaUId.For(DesignPackageUId, SchemaName),
			because: "the UId is derived from the design package and the page name");
		firstResponse.SavedSchemaUId.Should().Be(SavedUId(_savedPayloads[0]),
			because: "the post-save read and the baseline must address the schema the save created");
	}

	[Test]
	[Description("A create that the platform refused because the other writer's insert of the same UId won is retried once, and the retry updates that schema.")]
	public void TryUpdatePage_Should_RetryIntoTheOtherWritersSchema_When_TheOverlappingCreateIsRefused() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		// Before this writer's save the package held nothing; after it, the other writer's schema is there.
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"the retry must land in the schema the other writer created: {response?.Error}");
		_savedPayloads.Should().HaveCount(2, because: "the refused create is retried exactly once");
		_savedPayloads.Select(SavedUId).Should().AllBe(expectedUId,
			because: "the retry writes the same schema the refused create named, which now exists");
	}

	[Test]
	[Description("A refused create is NOT retried when the design package still holds no schema under the derived UId: the refusal has another cause and is returned unchanged.")]
	public void TryUpdatePage_Should_NotRetry_When_TheRefusedCreateLeftNoSchemaUnderItsUId() {
		// Arrange
		_saveAnswers.Enqueue(SaveRefused);
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: "nothing shows another writer created the schema, so the refusal stands");
		_savedPayloads.Should().ContainSingle(because: "a refusal with another cause must not be sent again");
		response.Error.Should().Contain("IUSysSchemaUIdSysPackageId",
			because: "the caller must see the platform's own refusal");
	}

	[Test]
	[Description("A refused create is NOT retried when the design package now holds a replacing schema under ANOTHER UId (one created by an older clio with a random UId): retrying would not converge on it.")]
	public void TryUpdatePage_Should_NotRetry_When_TheDesignPackageHoldsASchemaUnderAnotherUId() {
		// Arrange
		_saveAnswers.Enqueue(SaveRefused);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? "11111111-2222-3333-4444-555555555555" : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse _);

		// Assert
		saved.Should().BeFalse(because: "the retry is only safe into the schema the refused create named");
		_savedPayloads.Should().ContainSingle(because: "no second save is sent for a schema under another UId");
	}

	[Test]
	[Description("A refused save of an EXISTING replacing schema is never retried: the convergence retry belongs to the create branch only.")]
	public void TryUpdatePage_Should_NotRetry_When_TheRefusedSaveUpdatedAnExistingSchema() {
		// Arrange
		const string existingUId = "99999999-8888-7777-6666-555555555555";
		_replacingSchemaInPackage = () => existingUId;
		_saveAnswers.Enqueue(SaveRefused);
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse _);

		// Assert
		saved.Should().BeFalse(because: "an update refusal is returned as it was before issue #2038");
		_savedPayloads.Should().ContainSingle(because: "the update branch never retries");
		SavedUId(_savedPayloads[0]).Should().Be(existingUId,
			because: "an existing replacing schema keeps its own UId whatever the derived one would be");
	}

	[Test]
	[Description("A retry that lands in the other writer's schema says so in the response warnings, so the caller learns that it replaced a concurrent save.")]
	public void TryUpdatePage_Should_WarnAboutTheRetry_When_TheOverlappingCreateIsRetried() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"the retry must succeed: {response?.Error}");
		response.Warnings.Should().Contain(w => w.Contains(expectedUId) && w.Contains("sent once more"),
			because: "a save that replaced another writer's content must not report a plain success");
	}

	[Test]
	[Description("When the retry is refused too, update-page fails with the retry's refusal and sends no third save.")]
	public void TryUpdatePage_Should_Fail_When_TheRetryIsRefusedToo() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_saveAnswers.Enqueue("""{"success": false, "errorInfo": {"message": "second refusal"}}""");
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: "a refused retry is a failed save");
		_savedPayloads.Should().HaveCount(2, because: "the convergence retry is sent once, never in a loop");
		response.Error.Should().Contain("second refusal", because: "the caller must see why the retry failed");
	}

	[Test]
	[Description("A save against the baseline 'no schema in the design package' that finds the schema created by another writer right before its create gets the schema-created-externally conflict and sends nothing.")]
	public void TryUpdatePage_Should_ReportConflictWithoutSaving_When_TheSchemaAppearsBeforeTheCreate() {
		// Arrange
		string otherWritersUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		// Resolution sees no schema; the re-check right before the create sees the other writer's.
		_replacingSchemaInPackage = () => _packageLookups > 1 ? otherWritersUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AbsenceBaselineOptions(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: "the caller's baseline says the package holds no schema, and now it does");
		response.Conflict.Should().BeTrue(because: "this is the conflict a sequential save would report");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "another writer created the schema the caller expected to be absent");
		response.ConflictDetails.ActualSchemaUId.Should().Be(otherWritersUId,
			because: "the conflict names the schema that now exists");
		_savedPayloads.Should().BeEmpty(because: "a save over another writer's schema would silently discard its content");
	}

	[Test]
	[Description("A save against the baseline 'no schema in the design package' whose create is refused because the other writer created the schema is NOT retried: it gets the schema-created-externally conflict.")]
	public void TryUpdatePage_Should_ReportConflictInsteadOfRetry_When_AbsenceWasExpected() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AbsenceBaselineOptions(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: "a retry would replace the other writer's content behind the caller's back");
		response.Conflict.Should().BeTrue(because: "the caller's baseline no longer holds");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the schema the caller expected to be absent exists");
		_savedPayloads.Should().ContainSingle(because: "the refused create is not sent again");
	}

	[Test]
	[Description("A save against the baseline 'no schema in the design package' that still finds none right before the create creates it as before: the re-check costs one lookup and changes nothing else.")]
	public void TryUpdatePage_Should_Create_When_AbsenceWasExpectedAndStillHolds() {
		// Arrange
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AbsenceBaselineOptions(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"the baseline holds, so the first save creates the schema: {response?.Error}");
		_savedPayloads.Should().ContainSingle(because: "one create is sent");
		SavedUId(_savedPayloads[0]).Should().Be(ReplacingSchemaUId.For(DesignPackageUId, SchemaName),
			because: "the create uses the derived UId");
		_packageLookups.Should().Be(2,
			because: "the absence baseline costs exactly one extra lookup: the re-check right before the create");
		response.ConflictCheck.Should().Be("applied", because: "the caller's baseline was checked");
	}

	[Test]
	[Description("A forced first save does not re-check the design package before the create: the absence re-check belongs to the baseline path only.")]
	public void TryUpdatePage_Should_NotRecheckBeforeTheCreate_When_Forced() {
		// Arrange
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"a forced first save creates the schema: {response?.Error}");
		_packageLookups.Should().Be(1, because: "only the target resolution looks the schema up; force adds no round trip");
	}

	[Test]
	[Description("A create with no baseline (neither force nor the absence marker) whose create is refused while the other writer created the schema under the derived UId is retried once into it, with the warning.")]
	public void TryUpdatePage_Should_RetryWithWarning_When_ACreateWithNoBaselineIsRefused() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();
		PageUpdateOptions options = new() { SchemaName = SchemaName, Body = WebBody };

		// Act
		bool saved = command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"without a baseline the later writer wins, as for an existing schema: {response?.Error}");
		_savedPayloads.Should().HaveCount(2, because: "the refused create is retried exactly once");
		_savedPayloads.Select(SavedUId).Should().AllBe(expectedUId, because: "the retry writes the schema the create named");
		_packageLookups.Should().Be(2,
			because: "no baseline means no re-check before the create; only the lookup after the refusal is added");
		response.Warnings.Should().Contain(w => w.Contains(expectedUId) && w.Contains("sent once more"),
			because: "replacing the other writer's content must not read as a plain success");
		response.ConflictCheck.Should().NotBe("applied", because: "the caller supplied no baseline");
	}

	// An append fragment: one handler the other writer's schema does not hold.
	private const string AppendFragment =
		"define(\"ClioMcp_BlankPageToSave\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[{ request: \"usr.ClioAppendRequest\", handler: async (request, next) => next?.handle(request) }]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private static PageUpdateOptions AppendOptions(bool force = false) =>
		new() { SchemaName = SchemaName, Body = AppendFragment, Mode = "append", Force = force, Validate = false };

	[Test]
	[Description("An append with no baseline whose create is refused because another writer created the schema is NOT retried: its payload is the fragment merged into an EMPTY body, and resending it would replace the other writer's operations, so it gets the schema-created-externally conflict.")]
	public void TryUpdatePage_Should_ReportConflictInsteadOfRetry_When_AnAppendCreateIsRefused() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AppendOptions(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: "a retry would replace the other writer's operations with this fragment alone");
		response.Conflict.Should().BeTrue(because: $"the caller must re-read the page and append again: {response?.Error}");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "the schema the append merged into as empty exists now");
		response.ConflictDetails.ActualSchemaUId.Should().Be(expectedUId,
			because: "the conflict names the schema the caller should read");
		_savedPayloads.Should().ContainSingle(because: "the refused create is not sent again");
	}

	[Test]
	[Description("An append with no baseline re-checks the design package right before its create, and when another writer's schema appeared it gets the conflict and sends nothing, instead of overwriting that schema with the fragment merged into an empty body.")]
	public void TryUpdatePage_Should_ReportConflictWithoutSaving_When_TheSchemaAppearsBeforeAnAppendCreate() {
		// Arrange
		string otherWritersUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_replacingSchemaInPackage = () => _packageLookups > 1 ? otherWritersUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AppendOptions(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: "the platform would update the other writer's schema with this body silently");
		response.Conflict.Should().BeTrue(because: $"the append's empty-body premise no longer holds: {response?.Error}");
		response.ConflictDetails.Reason.Should().Be(PageConflictReasons.SchemaCreatedExternally,
			because: "another writer created the schema meanwhile");
		_savedPayloads.Should().BeEmpty(because: "nothing is saved over the other writer's operations");
	}

	[Test]
	[Description("An append with no baseline that still finds no schema right before the create creates it with the derived UId; the re-check costs one lookup.")]
	public void TryUpdatePage_Should_CreateWithOneRecheck_When_AnAppendFindsTheDesignPackageStillEmpty() {
		// Arrange
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AppendOptions(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"nothing raced the append, so it creates the schema: {response?.Error}");
		_savedPayloads.Should().ContainSingle(because: "one create is sent");
		SavedUId(_savedPayloads[0]).Should().Be(ReplacingSchemaUId.For(DesignPackageUId, SchemaName),
			because: "the create uses the derived UId");
		JObject.Parse(_savedPayloads[0])["body"]!.ToString().Should().Contain("usr.ClioAppendRequest",
			because: "the fragment is merged into the empty replacing body");
		_packageLookups.Should().Be(2, because: "the append adds exactly one lookup: the re-check before the create");
	}

	[Test]
	[Description("A forced append keeps last-writer-wins: a refused create that finds the other writer's schema is retried once with the warning.")]
	public void TryUpdatePage_Should_RetryWithWarning_When_AForcedAppendCreateIsRefused() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();

		// Act
		bool saved = command.TryUpdatePage(AppendOptions(force: true), out PageUpdateResponse response);

		// Assert
		saved.Should().BeTrue(because: $"force asks for the later writer to win: {response?.Error}");
		_savedPayloads.Should().HaveCount(2, because: "the refused create is retried exactly once");
		response.Warnings.Should().Contain(w => w.Contains(expectedUId) && w.Contains("sent once more"),
			because: "replacing the other writer's content must not read as a plain success");
	}

	[Test]
	[Description("The convergence retry is the call's second write, so its refusal - even one the site refused without processing - never claims the update-page call applied nothing.")]
	public void TryUpdatePage_ShouldNotProveNothingApplied_When_TheRetryIsRefusedWithoutProcessing() {
		// Arrange
		string expectedUId = ReplacingSchemaUId.For(DesignPackageUId, SchemaName);
		_saveAnswers.Enqueue(SaveRefused);
		_saveStatuses.Enqueue(200);
		_saveAnswers.Enqueue("<html>Request Entity Too Large</html>");
		_saveStatuses.Enqueue(413);
		_replacingSchemaInPackage = () => _savedPayloads.Count > 0 ? expectedUId : null;
		PageUpdateCommand command = Command();
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: $"the retry was refused: {response?.Error}");
		_savedPayloads.Should().HaveCount(2, because: "the refused create was retried once");
		capture.Last.Should().NotBeNull(because: "the retry's refusal is what failed the call");
		capture.Last.Status.Should().Be(413, because: "the last refusal - the retry's - is the one reported");
		capture.LastProvesNothingApplied.Should().BeFalse(
			because: "two saves were sent, so the call is no longer a sole write");
	}

	[Test]
	[Description("Control for the retry case: a first save the site refuses without processing, with no retry, still proves the call applied nothing.")]
	public void TryUpdatePage_ShouldProveNothingApplied_When_TheOnlySaveIsRefusedWithoutProcessing() {
		// Arrange
		_saveAnswers.Enqueue("<html>Request Entity Too Large</html>");
		_saveStatuses.Enqueue(413);
		PageUpdateCommand command = Command();
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		bool saved = command.TryUpdatePage(Options(), out PageUpdateResponse response);

		// Assert
		saved.Should().BeFalse(because: $"the save was refused: {response?.Error}");
		_savedPayloads.Should().ContainSingle(because: "no schema appeared under the derived UId, so there is no retry");
		capture.Last.Status.Should().Be(413);
		capture.LastProvesNothingApplied.Should().BeTrue(
			because: "the sole save was refused for its shape before any application code ran");
	}
}
