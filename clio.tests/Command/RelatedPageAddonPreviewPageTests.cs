namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.AddonSchemaDesigner;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.RelatedPages;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

/// <summary>Covers the record preview page (<c>PreviewPageSchemaUId</c>) of the RelatedPage add-on.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class RelatedPageAddonPreviewPageTests {
	private const string SelectQueryUrl = "http://test/SelectQuery";
	private const string PackageUId = "aa000000-0000-0000-0000-000000000001";
	private const string EntityUId = "bb000000-0000-0000-0000-000000000002";
	private const string PageUId = "cc000000-0000-0000-0000-00000000000a";
	private const string PreviewUId = "dd000000-0000-0000-0000-00000000000d";
	private const string ReplacingPreviewUId = "dd000000-0000-0000-0000-0000000000ff";
	private const string OldPreviewUId = "ee000000-0000-0000-0000-00000000000e";
	private const string TypeValue = "ff000000-0000-0000-0000-0000000000f0";
	private const string PreviewName = "UsrOrderPreview";
	private const string PreviewKey = "PreviewPageSchemaUId";

	private IApplicationClient _applicationClient;
	private IAddonSchemaDesignerClient _addonClient;
	private IPageSchemaResolver _pageSchemaResolver;
	private RelatedPageAddonService _service;
	private string _storedMetadata;
	private Func<string, string> _serverSave;
	private List<PageRow> _pageRows;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_pageRows = [new PageRow(PreviewUId, PreviewName, ExtendParent: false)];
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(call =>
			call.ArgAt<string>(1).Contains("\"SysPackage\"")
				? $$"""{"success":true,"rows":[{"UId":"{{PackageUId}}"}]}"""
				: SelectPageRows(call.ArgAt<string>(1)));

		// A tiny server: every GetSchema returns a fresh DTO with the stored metadata, SaveSchema replaces it.
		_storedMetadata = """{"Pages":[],"TypeColumnUId":null}""";
		_serverSave = metadata => metadata;
		_addonClient = Substitute.For<IAddonSchemaDesignerClient>();
		_addonClient.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(_ => Schema(_storedMetadata));
		_addonClient.When(client => client.SaveSchema(Arg.Any<AddonSchemaDto>()))
			.Do(call => _storedMetadata = _serverSave(call.Arg<AddonSchemaDto>().MetaData));

		IRemoteEntitySchemaDesignerClient entityClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		entityClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = new EntityDesignSchemaDto { UId = Guid.Parse(EntityUId), Name = "UsrOrder" }
			});

		_pageSchemaResolver = Substitute.For<IPageSchemaResolver>();
		_pageSchemaResolver.ResolveHierarchy(Arg.Any<string>(), Arg.Any<Guid>())
			.Returns(call => [new PageDesignerHierarchySchema { UId = PageUId, Name = call.Arg<string>() }]);

		_service = new RelatedPageAddonService(applicationClient: _applicationClient, serviceUrlBuilder: urlBuilder,
			addonSchemaDesignerClient: _addonClient,
			targetResolver: new EntityAddonTargetResolver(_applicationClient, urlBuilder, entityClient),
			pageSchemaResolver: _pageSchemaResolver,
			previewResolver: new RelatedPagePreviewResolver(_applicationClient, urlBuilder),
			logger: Substitute.For<ILogger>());
	}

	private static AddonSchemaDto Schema(string metadata) => new() {
		MetaData = metadata,
		AdditionalData = new Dictionary<string, JsonElement> {
			["targetSchemaUId"] = JsonSerializer.SerializeToElement(EntityUId)
		}
	};

	private sealed record PageRow(string UId, string Name, bool ExtendParent);

	// Answers a SysSchema query like the server: only the rows the filter names, only the columns it asks for.
	private string SelectPageRows(string query) {
		JsonObject columns = JsonNode.Parse(query)!["columns"]!["items"]!.AsObject();
		var rows = new JsonArray();
		foreach (PageRow page in _pageRows.Where(page => query.Contains($"\"{page.UId}\"") || query.Contains($"\"{page.Name}\""))) {
			JsonObject row = JsonSerializer.SerializeToNode(page)!.AsObject();
			foreach (string column in row.Select(field => field.Key).Except(columns.Select(field => field.Key)).ToList()) {
				row.Remove(column);
			}
			rows.Add(row);
		}
		int rowCount = JsonNode.Parse(query)!["rowCount"]?.GetValue<int>() ?? -1;
		while (rowCount > 0 && rows.Count > rowCount) {
			rows.RemoveAt(rows.Count - 1);
		}
		return new JsonObject { ["success"] = true, ["rows"] = rows }.ToJsonString();
	}

	private static RelatedPageAddonRequest Request(RelatedPagePreviewSpec preview, params RelatedPageSpec[] pages) =>
		new("Custom", "UsrOrder", pages, null, Preview: preview);

	private static RelatedPageSpec DefaultPage(string name = "UsrOrderFormPage") => new(name, IsDefault: true);

	private JsonObject Stored => JsonNode.Parse(_storedMetadata)!.AsObject();

	private void AssertNothingSaved() =>
		_addonClient.ReceivedCalls().Should().NotContain(
			call => call.GetMethodInfo().Name == nameof(IAddonSchemaDesignerClient.SaveSchema),
			because: "an invalid preview page must leave the add-on untouched");

	[Test]
	[Description("Get returns the bound preview page UId and its schema name.")]
	public void Get_ShouldReturnPreviewPage_WhenItIsBound() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[],"{{PreviewKey}}":"{{PreviewUId}}"}""";

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrOrder"));

		// Assert
		result.PreviewPageSchemaUId.Should().Be(PreviewUId, because: "the bound page is stored in the add-on metadata");
		result.PreviewPageSchemaName.Should().Be(PreviewName, because: "the UId is resolved to the page name");
	}

	[Test]
	[Description("Get returns the raw preview page UId without a name when the page no longer resolves.")]
	public void Get_ShouldReturnPreviewUIdOnly_WhenNameCannotBeResolved() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[],"{{PreviewKey}}":"{{PreviewUId}}"}""";
		_pageRows.Clear();

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrOrder"));

		// Assert
		result.PreviewPageSchemaUId.Should().Be(PreviewUId, because: "a dangling binding must stay visible to the caller");
		result.PreviewPageSchemaName.Should().BeNull(because: "a missing page has no name to report");
	}

	[TestCase("""{"Pages":[]}""")]
	[TestCase("""{"Pages":[],"PreviewPageSchemaUId":null}""")]
	[TestCase("""{"Pages":[],"PreviewPageSchemaUId":"00000000-0000-0000-0000-000000000000"}""")]
	[Description("Get reports no preview page when the key is absent, null or an empty GUID.")]
	public void Get_ShouldReturnNoPreviewPage_WhenNoneIsBound(string metadata) {
		// Arrange
		_storedMetadata = metadata;

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrOrder"));

		// Assert
		result.PreviewPageSchemaUId.Should().BeNull(because: "the platform treats all three forms as 'no preview'");
		result.PreviewPageSchemaName.Should().BeNull(because: "there is no page to name");
	}

	[TestCase(PreviewName, null)]
	[TestCase(null, PreviewUId)]
	[TestCase("UsrIgnoredName", "{DD000000-0000-0000-0000-00000000000D}")]
	[Description("Create binds the preview page by name or UId in the same save as the pages.")]
	public void Create_ShouldBindPreviewPage_WhenItIsPassed(string name, string uId) {
		// Act
		RelatedPageAddonResult result = _service.Create(
			Request(new RelatedPagePreviewSpec(name, uId), DefaultPage()));

		// Assert
		Stored[PreviewKey]!.GetValue<string>().Should().Be(PreviewUId, because: "the root key names the preview page");
		Stored["Pages"]!.AsArray().Should().HaveCount(1, because: "the page set is written together with the preview page");
		result.PreviewPageSchemaUId.Should().Be(PreviewUId, because: "the stored binding is reported");
		result.Warning.Should().BeNull(because: "a verified binding needs no warning");
		_addonClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
	}

	[TestCase(PreviewName, null)]
	[TestCase(null, ReplacingPreviewUId)]
	[Description("Create stores the root schema UId when the page is replaced in a package, because the runtime does not find a replacing schema by its own UId.")]
	public void Create_ShouldStoreRootSchemaUId_WhenPreviewPageIsReplaced(string name, string uId) {
		// Arrange
		_pageRows = [
			new PageRow(ReplacingPreviewUId, PreviewName, ExtendParent: true),
			new PageRow(PreviewUId, PreviewName, ExtendParent: false)
		];

		// Act
		_service.Create(Request(new RelatedPagePreviewSpec(name, uId), DefaultPage()));

		// Assert
		Stored[PreviewKey]!.GetValue<string>().Should().Be(PreviewUId,
			because: "a replacing schema UId would be saved but the card would never appear");
	}

	[Test]
	[Description("Create keeps the bound preview page when the pages change and no preview page is passed.")]
	public void Create_ShouldKeepPreviewPage_WhenItIsNotPassed() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[],"{{PreviewKey}}":"{{OldPreviewUId}}"}""";

		// Act
		RelatedPageAddonResult result = _service.Create(Request(null, DefaultPage()));

		// Assert
		Stored[PreviewKey]!.GetValue<string>().Should().Be(OldPreviewUId, because: "an omitted argument means 'no change'");
		result.PreviewPageSchemaUId.Should().Be(OldPreviewUId, because: "the response reports the binding that stays");
		_addonClient.Received(1).GetSchema(Arg.Any<AddonGetRequestDto>());
	}

	[Test]
	[Description("Create does not add the preview key to an add-on that has none.")]
	public void Create_ShouldNotAddPreviewKey_WhenItIsNotPassedAndNotBound() {
		// Act
		RelatedPageAddonResult result = _service.Create(Request(null, DefaultPage()));

		// Assert
		Stored.ContainsKey(PreviewKey).Should().BeFalse(because: "a plain pages write must not touch the preview key");
		result.PreviewPageSchemaUId.Should().BeNull(because: "nothing is bound");
	}

	[Test]
	[Description("Create removes the binding on an explicit clear.")]
	public void Create_ShouldRemovePreviewPage_WhenClearIsRequested() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[],"{{PreviewKey}}":"{{OldPreviewUId}}"}""";

		// Act
		RelatedPageAddonResult result = _service.Create(Request(new RelatedPagePreviewSpec(Clear: true), DefaultPage()));

		// Assert
		Stored.ContainsKey(PreviewKey).Should().BeFalse(because: "clear removes the key");
		result.PreviewPageSchemaUId.Should().BeNull(because: "no preview page is bound any more");
	}

	[Test]
	[Description("An empty pages array resets the pages only: the preview page stays bound.")]
	public void Create_ShouldKeepPreviewPage_WhenPagesAreReset() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[{"PageSchemaUId":"{{PageUId}}","IsDefault":true}],"{{PreviewKey}}":"{{OldPreviewUId}}"}""";

		// Act
		_service.Create(Request(null));

		// Assert
		Stored["Pages"]!.AsArray().Should().BeEmpty(because: "the pages are reset to inline");
		Stored[PreviewKey]!.GetValue<string>().Should().Be(OldPreviewUId,
			because: "the preview page is separate from the page set and has its own clear argument");
	}

	[Test]
	[Description("A preview page can be bound and validated together with an empty pages array.")]
	public void Create_ShouldBindPreviewPage_WhenPagesAreEmpty() {
		// Act
		_service.Create(Request(new RelatedPagePreviewSpec(PreviewName)));

		// Assert
		Stored[PreviewKey]!.GetValue<string>().Should().Be(PreviewUId, because: "a preview page does not need a page set");
	}

	[TestCase("", null, false, "*preview page is empty*")]
	[TestCase(null, " ", false, "*preview page is empty*")]
	[TestCase(null, null, false, "*preview page is empty*")]
	[TestCase(null, "not-a-guid", false, "*not a valid GUID*")]
	[TestCase(null, "00000000-0000-0000-0000-000000000000", false, "*not a valid GUID*")]
	[TestCase(PreviewName, null, true, "*cannot be combined*")]
	[TestCase(null, PreviewUId, true, "*cannot be combined*")]
	[Description("Create rejects a blank, malformed or contradictory preview page before any remote call, also for an empty pages array.")]
	public void Create_ShouldRejectPreviewArguments_BeforeAnyRemoteCall(string name, string uId, bool clear, string message) {
		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(name, uId, clear)));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage(message, because: "the caller needs to know what to fix");
		_applicationClient.ReceivedCalls().Should().BeEmpty(because: "local validation needs no environment");
		AssertNothingSaved();
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("Create rejects a preview change for the mobile add-on, which the mobile app does not read.")]
	public void Create_ShouldRejectPreviewChange_WhenSchemaTypeIsMobile(bool clear) {
		// Arrange
		RelatedPagePreviewSpec preview = clear ? new(Clear: true) : new(PreviewName);

		// Act
		Action act = () => _service.Create(Request(preview, DefaultPage()) with { SchemaType = RelatedPageSchemaType.Mobile });

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*only by the web*", because: "the write would have no effect");
		_applicationClient.ReceivedCalls().Should().BeEmpty(because: "the arguments alone show that the call is wrong");
		AssertNothingSaved();
	}

	[Test]
	[Description("Create fails without saving when the preview page UId does not exist.")]
	public void Create_ShouldFailWithoutSaving_WhenPreviewUIdIsUnknown() {
		// Arrange
		_pageRows.Clear();

		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(SchemaUId: PreviewUId), DefaultPage()));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*{PreviewUId}*cannot be resolved*not found*",
			because: "the error names the page that is missing");
		AssertNothingSaved();
	}

	[Test]
	[Description("Create fails without saving when the preview page name does not exist.")]
	public void Create_ShouldFailWithoutSaving_WhenPreviewNameIsUnknown() {
		// Arrange
		_pageRows.Clear();

		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*{PreviewName}*not found*",
			because: "the error names the page that is missing");
		AssertNothingSaved();
	}

	[Test]
	[Description("Create fails without saving when only replacing schemas of the page exist.")]
	public void Create_ShouldFailWithoutSaving_WhenPageHasNoRootSchema() {
		// Arrange
		_pageRows = [new PageRow(ReplacingPreviewUId, PreviewName, ExtendParent: true)];

		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*cannot be resolved*",
			because: "the UId of a replacing schema must never be stored as the preview page");
		AssertNothingSaved();
	}

	[Test]
	[Description("Create fails and says that the pages were saved when the environment drops the unknown preview key.")]
	public void Create_ShouldFail_WhenEnvironmentDoesNotStorePreviewPage() {
		// Arrange
		_serverSave = DropPreviewKey;

		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*page set WAS saved*did not store the preview page*",
			because: "a binding that was not stored must not be reported as successful");
		_addonClient.Received(1).BuildConfiguration();
	}

	[Test]
	[Description("Create fails when the environment keeps the previous preview page instead of the requested one, and the error carries the warnings of the save.")]
	public void Create_ShouldFail_WhenEnvironmentKeepsAnotherPreviewPage() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[],"{{PreviewKey}}":"{{OldPreviewUId}}"}""";
		_serverSave = _ => _storedMetadata;
		_addonClient.BuildConfiguration().Returns("build warning");

		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*another preview page ({OldPreviewUId})*build warning*",
			because: "another bound page is not the requested one, and the caller has no result to read the warning from");
	}

	[TestCase("")]
	[TestCase("[]")]
	[TestCase("{\"Pages\":[")]
	[Description("Create warns, and does not claim a result, when the metadata read back after the save is unusable.")]
	public void Create_ShouldWarn_WhenReadBackMetadataIsUnusable(string readBackMetadata) {
		// Arrange
		_serverSave = _ => readBackMetadata;

		// Act
		RelatedPageAddonResult result = _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		result.PreviewPageSchemaUId.Should().BeNull(because: "the stored value is not known");
		result.Warning.Should().Contain("could not be verified",
			because: "unusable metadata proves neither that the page was bound nor that it was not");
	}

	[Test]
	[Description("Create accepts a stored UId that the environment returns in another GUID format.")]
	public void Create_ShouldSucceed_WhenEnvironmentReturnsAnotherGuidFormat() {
		// Arrange
		_serverSave = metadata => metadata.Replace(PreviewUId, PreviewUId.ToUpperInvariant());

		// Act
		RelatedPageAddonResult result = _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		result.PreviewPageSchemaUId.Should().Be(PreviewUId, because: "the same GUID in another format is the same page");
	}

	[Test]
	[Description("Create fails when the environment still reports a preview page after a clear.")]
	public void Create_ShouldFail_WhenPreviewPageIsStillBoundAfterClear() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[],"{{PreviewKey}}":"{{OldPreviewUId}}"}""";
		_serverSave = _ => _storedMetadata;

		// Act
		Action act = () => _service.Create(Request(new RelatedPagePreviewSpec(Clear: true), DefaultPage()));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*was not removed*",
			because: "a clear that had no effect must not be reported as successful");
	}

	[Test]
	[Description("A read-back without metadata does not count as a verified clear.")]
	public void Create_ShouldWarn_WhenReadBackHasNoMetadata() {
		// Arrange
		_serverSave = _ => "";

		// Act
		RelatedPageAddonResult result = _service.Create(Request(new RelatedPagePreviewSpec(Clear: true), DefaultPage()));

		// Assert
		result.Warning.Should().Contain("could not be verified", because: "an empty answer proves nothing about the binding");
	}

	[Test]
	[Description("Create succeeds with a warning and reports no binding when the read-back itself fails.")]
	public void Create_ShouldWarn_WhenReadBackFails() {
		// Arrange
		_addonClient.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(
			_ => Schema(_storedMetadata), _ => throw new InvalidOperationException("session expired"));

		// Act
		RelatedPageAddonResult result = _service.Create(Request(new RelatedPagePreviewSpec(PreviewName), DefaultPage()));

		// Assert
		result.Warning.Should().Contain("could not be verified").And.Contain("session expired",
			because: "the save is committed, so the failed check is a warning");
		result.PreviewPageSchemaUId.Should().BeNull(because: "an unverified binding is not reported as stored");
	}

	[Test]
	[Description("Create keeps the row keys it does not model when a row keeps its audience, type and flags, even if its page changes.")]
	public void Create_ShouldKeepUnknownRowKeys_WhenRowKeepsItsPlace() {
		// Arrange
		_storedMetadata = $$$"""
			{"Pages":[
				{"UId":"old2","PageSchemaUId":"{{{OldPreviewUId}}}","IsDefault":false,"Actions":{"Add":true},"Role":null,"FutureKey":"dropped"},
				{"UId":"old","PageSchemaUId":"{{{OldPreviewUId}}}","IsDefault":true,"Actions":{"Add":false,"FutureAction":1},"Role":null,"FutureKey":{"a":"b"}}
			]}
			""";

		// Act
		_service.Create(Request(null, DefaultPage() with { RoleName = "All employees" }));

		// Assert
		JsonObject row = Stored["Pages"]!.AsArray().Should().ContainSingle(because: "only the default row was sent").Subject!.AsObject();
		row["FutureKey"]!["a"]!.GetValue<string>().Should().Be("b", because: "a key clio does not know must survive the write");
		row["Actions"]!["FutureAction"]!.GetValue<int>().Should().Be(1, because: "unknown nested action flags survive too");
		row["PageSchemaUId"]!.GetValue<string>().Should().Be(PageUId, because: "the keys clio owns are still replaced");
		row["UId"]!.GetValue<string>().Should().NotBe("old", because: "the row identifier is one of the owned keys");
	}

	[Test]
	[Description("Create keeps the unknown keys of a default row when record creation moves from it to a separate add row.")]
	public void Create_ShouldKeepUnknownRowKeysOnDefaultRow_WhenAddPageBecomesSeparate() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[{"PageSchemaUId":"{{PageUId}}","IsDefault":true,"Actions":{"Add":true},"FutureKey":1}]}""";

		// Act
		_service.Create(Request(null, DefaultPage(), DefaultPage() with { IsDefault = false, IsAdd = true }));

		// Assert
		JsonArray rows = Stored["Pages"]!.AsArray();
		rows[0]!.AsObject().ContainsKey("FutureKey").Should().BeTrue(because: "it is still the default row of the same audience");
		rows[1]!.AsObject().ContainsKey("FutureKey").Should().BeFalse(because: "the add row is new");
	}

	[Test]
	[Description("Create does not copy unknown row keys to a row of another audience.")]
	public void Create_ShouldNotCopyUnknownRowKeys_ToAnotherAudience() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[{"PageSchemaUId":"{{PageUId}}","IsDefault":true,"Actions":{"Add":false},"FutureKey":1}]}""";

		// Act
		_service.Create(Request(null, DefaultPage() with { RoleName = "All external users" }, DefaultPage()));

		// Assert
		JsonArray rows = Stored["Pages"]!.AsArray();
		rows[0]!.AsObject().ContainsKey("FutureKey").Should().BeFalse(because: "the portal row is new");
		rows[1]!.AsObject().ContainsKey("FutureKey").Should().BeTrue(because: "the general default row already existed");
	}

	[Test]
	[Description("Create keeps the unknown keys of a typed row on the row of the same record type only.")]
	public void Create_ShouldKeepUnknownRowKeys_OnSameRecordTypeOnly() {
		// Arrange
		_storedMetadata = $$"""{"Pages":[{"PageSchemaUId":"{{PageUId}}","IsDefault":true,"TypeColumnValue":"{{TypeValue}}","FutureKey":1}]}""";

		// Act
		_service.Create(Request(null, DefaultPage(), DefaultPage() with { TypeColumnValue = TypeValue }) with {
			TypeColumnUId = "ff000000-0000-0000-0000-000000000001"
		});

		// Assert
		JsonArray rows = Stored["Pages"]!.AsArray();
		rows[0]!.AsObject().ContainsKey("FutureKey").Should().BeFalse(because: "the untyped row is another row");
		rows[1]!.AsObject().ContainsKey("FutureKey").Should().BeTrue(because: "the typed row already existed");
	}

	[Test]
	[Description("Create uses each existing row once: two rows of the same audience, type and default flag give their unknown keys to two different new rows.")]
	public void Create_ShouldUseEachExistingRowOnce_WhenTwoRowsShareAPlace() {
		// Arrange
		_storedMetadata = $$"""
			{"Pages":[
				{"PageSchemaUId":"{{PageUId}}","IsDefault":false,"Actions":{"Add":true},"FirstKey":1},
				{"PageSchemaUId":"{{PageUId}}","IsDefault":false,"Actions":{"Add":false},"SecondKey":2}
			]}
			""";
		RelatedPageSpec otherRow = DefaultPage() with { IsDefault = false };

		// Act
		_service.Create(Request(null, DefaultPage(), otherRow with { IsAdd = true }, otherRow));

		// Assert
		JsonArray rows = Stored["Pages"]!.AsArray();
		string[][] unknownKeys = rows.Select(row => row!.AsObject().Select(pair => pair.Key)
			.Where(key => key is "FirstKey" or "SecondKey").ToArray()).ToArray();
		unknownKeys.Should().BeEquivalentTo(new[] { Array.Empty<string>(), ["FirstKey"], ["SecondKey"] },
			options => options.WithStrictOrdering(),
			because: "a row that is used twice would copy a key to a second row and lose the key of the other one");
	}

	private static string DropPreviewKey(string metadata) {
		JsonObject root = JsonNode.Parse(metadata)!.AsObject();
		root.Remove(PreviewKey);
		return root.ToJsonString();
	}
}
