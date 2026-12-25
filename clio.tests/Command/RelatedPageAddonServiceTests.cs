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

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class RelatedPageAddonServiceTests {
	private const string Base = "http://test";
	private const string SelectQueryUrl = Base + "/DataService/json/SyncReply/SelectQuery";
	private const string PackageUId = "aa000000-0000-0000-0000-000000000001";
	private const string EntityUId = "bb000000-0000-0000-0000-000000000002";
	private const string PageAUId = "cc000000-0000-0000-0000-00000000000a";
	private const string PageBUId = "cc000000-0000-0000-0000-00000000000b";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private IAddonSchemaDesignerClient _addonSchemaDesignerClient;
	private IRemoteEntitySchemaDesignerClient _entitySchemaDesignerClient;
	private IRelatedPageSchemaResolver _pageSchemaResolver;
	private ILogger _logger;
	private RelatedPageAddonService _service;
	private AddonSchemaDto _savedSchema;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_addonSchemaDesignerClient = Substitute.For<IAddonSchemaDesignerClient>();
		_entitySchemaDesignerClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_logger = Substitute.For<ILogger>();
		_pageSchemaResolver = Substitute.For<IRelatedPageSchemaResolver>();
		// Default: any page name resolves to a UId that is deterministic by name (PageBUId for an add page, PageAUId
		// otherwise), and no schema has the UId a request passes.
		_pageSchemaResolver.ResolveByName(Arg.Any<string>()).Returns(call => PageUIdForName(call.Arg<string>()));
		_pageSchemaResolver.FindByUId(Arg.Any<string>()).Returns((string)null);
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_addonSchemaDesignerClient.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(new AddonSchemaDto { AdditionalData = TargetData(), MetaData = """{"Pages":[],"TypeColumnUId":null}""" });
		_addonSchemaDesignerClient
			.When(client => client.SaveSchema(Arg.Any<AddonSchemaDto>()))
			.Do(callInfo => _savedSchema = callInfo.Arg<AddonSchemaDto>());
		// The object (entity schema) is resolved through the entity schema designer, not a SelectQuery.
		StubEntitySchema(new EntityDesignSchemaDto { UId = Guid.Parse(EntityUId), Name = "UsrDeliveryItem" });
		// The real target resolver over the faked transport: these tests queue the package lookup together with the
		// page and role lookups, and several of them pin the resolver's package/object error messages.
		_service = new RelatedPageAddonService(
			_applicationClient, _serviceUrlBuilder, _addonSchemaDesignerClient,
			new EntityAddonTargetResolver(_applicationClient, _serviceUrlBuilder, _entitySchemaDesignerClient),
			_pageSchemaResolver, _logger);
	}

	// Deterministic name -> UId used by the default resolver stub (matches the positional UIds the old lookup gave).
	private static string PageUIdForName(string pageName) =>
		pageName != null && pageName.Trim().EndsWith("AddPage", StringComparison.OrdinalIgnoreCase)
			? PageBUId
			: PageAUId;

	private void StubEntitySchema(EntityDesignSchemaDto schema) =>
		_entitySchemaDesignerClient
			.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			// Fully qualified: DesignerResponse exists in both Clio.Command and Clio.Command.EntitySchemaDesigner.
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = schema
			});

	private void StubSelectQueue(params string[] responses) {
		Queue<string> queue = new(responses);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => queue.Dequeue());
	}

	private static string Rows(string uId) => $$"""{"success": true, "rows": [{"UId": "{{uId}}"}]}""";

	// SysSchema rows for the reverse page-UId -> name lookup expose the "Name" column.
	private static string NameRow(string name) => $$"""{"success": true, "rows": [{"Name": "{{name}}"}]}""";

	private void StubAddonMetadata(string metaData) =>
		_addonSchemaDesignerClient.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(new AddonSchemaDto { AdditionalData = TargetData(), MetaData = metaData });

	private static Dictionary<string, JsonElement> TargetData() => new() {
		["targetSchemaUId"] = JsonSerializer.SerializeToElement(EntityUId)
	};

	[TestCase(RelatedPageSchemaType.Web)]
	[TestCase(RelatedPageSchemaType.Mobile)]
	[Description("Reports the add-on target across changing designer IDs and preserves its wire metadata on save.")]
	public void GetAndCreate_ShouldReturnPersistedTarget_WhenDesignerCreatesTemporarySchemas(RelatedPageSchemaType type) {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PackageUId), Rows(PackageUId));
		var payload = TargetData();
		payload["futureField"] = JsonSerializer.SerializeToElement(new { enabled = true });
		_addonSchemaDesignerClient.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(new AddonSchemaDto { AdditionalData = payload, MetaData = "{}" });
		_entitySchemaDesignerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = new EntityDesignSchemaDto {
					UId = Guid.NewGuid(), Name = "UsrDeliveryItem",
					ParentSchema = new EntityDesignSchemaDto { UId = Guid.Parse(EntityUId) }
				}
			});

		// Act
		var first = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem", type));
		var created = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", [], null, type));
		var last = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem", type));

		// Assert
		new[] { first.EntitySchemaUId, created.EntitySchemaUId, last.EntitySchemaUId }.Should().OnlyContain(
			id => id == EntityUId, because: "the stable add-on target is the entity identity, not the temporary design item");
		_savedSchema.AdditionalData.Should().BeSameAs(payload, because: "reading the identity must not rewrite the save payload");
		_savedSchema.AdditionalData["futureField"].GetProperty("enabled").GetBoolean().Should().BeTrue(
			because: "unknown platform fields must survive the save");
	}

	[TestCase(null)]
	[TestCase("null")]
	[TestCase("42")]
	[TestCase("{}")]
	[TestCase("\"invalid\"")]
	[TestCase("\"00000000-0000-0000-0000-000000000000\"")]
	[Description("Rejects absent or malformed target identity consistently before any save or refresh.")]
	public void GetAndCreate_ShouldRejectInvalidTarget_WhenAddonResponseHasNoUsableIdentity(string json) {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PackageUId));
		_addonSchemaDesignerClient.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(new AddonSchemaDto {
			AdditionalData = json == null ? null : new Dictionary<string, JsonElement> {
				["targetSchemaUId"] = JsonSerializer.Deserialize<JsonElement>(json)
			}, MetaData = "{}"
		});

		// Act
		Action read = () => _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));
		Action write = () => _service.Create(Request());

		// Assert
		read.Should().Throw<InvalidOperationException>().WithMessage("*targetSchemaUId*", because: "a read cannot report an invented identity");
		write.Should().Throw<InvalidOperationException>().WithMessage("*targetSchemaUId*", because: "identity must be validated before saving");
		_addonSchemaDesignerClient.ReceivedCalls().Should().OnlyContain(
			call => call.GetMethodInfo().Name == nameof(IAddonSchemaDesignerClient.GetSchema),
			because: "invalid identity must prevent both the durable save and the subsequent refreshes");
	}

	[Test]
	[Description("Reads case-insensitive extension keys and normalizes the returned GUID without changing the payload.")]
	public void Get_ShouldNormalizeTargetIdentity_WhenWireCasingAndGuidFormatDiffer() {
		// Arrange
		StubSelectQueue(Rows(PackageUId));
		_addonSchemaDesignerClient.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(new AddonSchemaDto {
			AdditionalData = new Dictionary<string, JsonElement> {
				["TargetSchemaUId"] = JsonSerializer.SerializeToElement(Guid.Parse(EntityUId).ToString("B").ToUpperInvariant())
			}, MetaData = "{}"
		});

		// Act
		var result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.EntitySchemaUId.Should().Be(EntityUId, because: "the public GUID format stays canonical regardless of wire casing");
	}

	private static RelatedPageAddonRequest Request(params RelatedPageSpec[] pages) =>
		new("Custom", "UsrDeliveryItem", pages, null);

	[Test]
	[Description("Saves the RelatedPage add-on for a default+add page set and rebuilds static content so the change is visible.")]
	public void Create_ShouldSaveAddonAndRebuildConfiguration_WhenDefaultAndAddPagesProvided() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		RelatedPageAddonResult result = _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemAddPage", IsAdd: true)));

		// Assert
		result.EntitySchemaUId.Should().Be(EntityUId,
			because: "the result reports the resolved object schema UId");
		result.PackageUId.Should().Be(PackageUId,
			because: "the result reports the resolved package UId");
		result.PageCount.Should().Be(2,
			because: "both requested page entries were written");
		result.AddonName.Should().Be("RelatedPage",
			because: "the configured add-on is the RelatedPage add-on");
		result.Warning.Should().BeNull(
			because: "a clean create — save and both refreshes succeed, no type-column warning — surfaces no warning");
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
		_addonSchemaDesignerClient.Received(1).ResetClientScriptCache();
		_addonSchemaDesignerClient.Received(1).BuildConfiguration();
	}

	[Test]
	[Description("Surfaces the best-effort post-save refresh warnings (ResetClientScriptCache / BuildConfiguration) in the result Warning: both run after the durable save and warn-not-throw, so a caller who cannot read server logs still learns the binding was saved but the client refresh needs a retry.")]
	public void Create_ShouldSurfaceRefreshWarnings_InResult_WhenPostSaveRefreshWarns() {
		// Arrange — the save succeeds, but BOTH post-save refreshes report a non-fatal warning.
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));
		_addonSchemaDesignerClient.ResetClientScriptCache().Returns("cache reset failed: boomreset.");
		_addonSchemaDesignerClient.BuildConfiguration().Returns("rebuild failed: boombuild.");

		// Act
		RelatedPageAddonResult result = _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
		result.Warning.Should().Contain("boomreset").And.Contain("boombuild",
			because: "both best-effort post-save refresh warnings are aggregated into the single result Warning channel, not dropped");
	}

	[Test]
	[Description("Aggregates ALL non-fatal warnings into the single result Warning channel: the fail-soft type-column check (object exposes no columns) plus both post-save refresh warnings appear together.")]
	public void Create_ShouldAggregateTypeColumnAndRefreshWarnings_InResult() {
		// Arrange — a type-column-uid is supplied but the object exposes no columns, so the type-column check
		// fail-softs to a warning; both post-save refreshes also warn.
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));
		_addonSchemaDesignerClient.ResetClientScriptCache().Returns("cache reset failed: boomreset.");
		_addonSchemaDesignerClient.BuildConfiguration().Returns("rebuild failed: boombuild.");

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)
		}, typeColumnUId));

		// Assert — all three warnings surface in the one channel.
		result.Warning.Should().Contain("could not be verified",
			because: "the fail-soft type-column warning is aggregated");
		result.Warning.Should().Contain("boomreset").And.Contain("boombuild",
			because: "both post-save refresh warnings are aggregated alongside the type-column warning");
	}

	[Test]
	[Description("Requests the RelatedPage add-on for the resolved object with the EntitySchemaManager target and full hierarchy.")]
	public void Create_ShouldRequestRelatedPageAddonForResolvedObject_WhenInvoked() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		_addonSchemaDesignerClient.Received(1).GetSchema(Arg.Is<AddonGetRequestDto>(request =>
			request.AddonName == "RelatedPage"
			&& request.TargetSchemaManagerName == "EntitySchemaManager"
			&& request.UseFullHierarchy
			&& request.TargetSchemaUId == Guid.Parse(EntityUId)
			&& request.TargetPackageUId == Guid.Parse(PackageUId)
			&& request.TargetParentSchemaUId == Guid.Empty));
	}

	[Test]
	[Description("Targets the MobileRelatedPage add-on (not the web RelatedPage add-on) when the request's SchemaType is Mobile, so the mobile conversion flow can register a converted page as the object's default mobile edit page.")]
	public void Create_ShouldTargetMobileRelatedPageAddon_WhenSchemaTypeIsMobile() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act — a single role-less default page, scoped to the mobile add-on.
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemMobileFormPage", IsDefault: true)
		}, null, RelatedPageSchemaType.Mobile));

		// Assert
		result.AddonName.Should().Be("MobileRelatedPage",
			because: "a mobile-scoped request writes the MobileRelatedPage add-on, not the web RelatedPage add-on");
		// The mobile add-on attaches to the same object via the EntitySchemaManager; only the add-on name differs.
		_addonSchemaDesignerClient.Received(1).GetSchema(Arg.Is<AddonGetRequestDto>(request =>
			request.AddonName == "MobileRelatedPage"
			&& request.TargetSchemaManagerName == "EntitySchemaManager"
			&& request.TargetSchemaUId == Guid.Parse(EntityUId)));
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
	}

	[Test]
	[Description("Defaults to the web RelatedPage add-on when the request does not specify a SchemaType, preserving the existing web behavior for all current callers.")]
	public void Create_ShouldTargetWebRelatedPageAddon_WhenSchemaTypeOmitted() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act — the 4-arg request (no SchemaType) must behave exactly as before.
		RelatedPageAddonResult result = _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		result.AddonName.Should().Be("RelatedPage",
			because: "SchemaType defaults to Web, so an unspecified request writes the web RelatedPage add-on");
		_addonSchemaDesignerClient.Received(1).GetSchema(Arg.Is<AddonGetRequestDto>(request =>
			request.AddonName == "RelatedPage"));
	}

	[Test]
	[Description("Reads the MobileRelatedPage add-on when the read request's SchemaType is Mobile.")]
	public void Get_ShouldReadMobileRelatedPageAddon_WhenSchemaTypeIsMobile() {
		// Arrange
		StubSelectQueue(Rows(PackageUId));

		// Act
		RelatedPageAddonReadResult result = _service.Get(
			new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem", RelatedPageSchemaType.Mobile));

		// Assert
		result.AddonName.Should().Be("MobileRelatedPage",
			because: "a mobile-scoped read targets the MobileRelatedPage add-on");
		_addonSchemaDesignerClient.Received(1).GetSchema(Arg.Is<AddonGetRequestDto>(request =>
			request.AddonName == "MobileRelatedPage"));
	}

	[Test]
	[Description("Writes the default and add page entries (with the correct IsDefault and Actions.Add flags) into the saved metadata.")]
	public void Create_ShouldWriteDefaultAndAddPageFlagsIntoMetadata_WhenBothProvided() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		_service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemAddPage", IsAdd: true)));

		// Assert
		_savedSchema.Should().NotBeNull(
			because: "the add-on schema must be saved");
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages.Count.Should().Be(2,
			because: "both page entries are written into the metadata");
		pages[0]!["PageSchemaUId"]!.GetValue<string>().Should().Be(PageAUId,
			because: "the first entry resolves to the default page's schema UId");
		pages[0]!["IsDefault"]!.GetValue<bool>().Should().BeTrue(
			because: "the first entry is the default page");
		pages[0]!["Actions"]!["Add"]!.GetValue<bool>().Should().BeFalse(
			because: "the default page is not the add page in this request");
		pages[1]!["PageSchemaUId"]!.GetValue<string>().Should().Be(PageBUId,
			because: "the second entry resolves to the add page's schema UId");
		pages[1]!["IsDefault"]!.GetValue<bool>().Should().BeFalse(
			because: "the add page is not the default page in this request");
		pages[1]!["Actions"]!["Add"]!.GetValue<bool>().Should().BeTrue(
			because: "the second entry is the add page");
	}

	[Test]
	[Description("Stores an explicit (known-audience) role UId — the portal role layered over the role-less base — and the top-level type-column UId into the saved metadata.")]
	public void Create_ShouldStoreRoleAndTypeColumnIntoMetadata_WhenProvided() {
		// Arrange — the portal role's fixed seeded UId (a supported audience, so no SysAdminUnit lookup is issued).
		const string portalRoleUId = "720b771c-e7a7-4f31-9cfb-52cd21c3739f";
		const string typeColumnUId = "dd000000-0000-0000-0000-000000000003";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act — a role-less base default plus a portal-scoped default layered on top (distinct audiences).
		_service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemPortalPage", IsDefault: true, Role: portalRoleUId)
		}, typeColumnUId));

		// Assert
		JsonNode metadata = JsonNode.Parse(_savedSchema.MetaData)!;
		metadata["TypeColumnUId"]!.GetValue<string>().Should().Be(typeColumnUId,
			because: "the type column UId is stored at the top of the metadata");
		JsonArray pages = metadata["Pages"]!.AsArray();
		pages[0]!["Role"].Should().BeNull(
			because: "the base default is role-less");
		pages[1]!["Role"]!.GetValue<string>().Should().Be(portalRoleUId,
			because: "an explicit (known-audience) role UId is written verbatim onto the role-scoped page entry");
	}

	[Test]
	[Description("Fails before touching the add-on when the package cannot be resolved.")]
	public void Create_ShouldThrowWithoutTouchingAddon_WhenPackageNotFound() {
		// Arrange
		StubSelectQueue("""{"success": true, "rows": []}""");

		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*not found*",
			because: "an unresolved package must fail fast");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Fails before touching the add-on when the entity schema designer reports no such object.")]
	public void Create_ShouldThrowWithoutTouchingAddon_WhenObjectNotFound() {
		// Arrange — package resolves, then the entity schema designer returns no schema.
		StubSelectQueue(Rows(PackageUId));
		StubEntitySchema(null);

		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*UsrDeliveryItem*not found*",
			because: "an object that does not resolve in the package must fail with a clear message");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Fails without saving when a page schema name cannot be resolved.")]
	public void Create_ShouldThrowWithoutSaving_WhenPageNotFound() {
		// Arrange — package + object resolve, then the page resolver reports the page as not found.
		StubSelectQueue(Rows(PackageUId));
		_pageSchemaResolver.ResolveByName("UsrMissingPage")
			.Returns(_ => throw new InvalidOperationException("Page schema 'UsrMissingPage' not found."));

		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec("UsrMissingPage", IsDefault: true)));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*UsrMissingPage*not found*",
			because: "an unresolved page name must fail with a clear message naming the page");
		// Page resolution happens before the add-on round-trip, so neither GetSchema nor SaveSchema runs.
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts an explicitly empty pages set as a reset-to-inline: writes an empty Pages configuration (the effective delete) and saves, with no base-default error.")]
	public void Create_ShouldWriteEmptyConfiguration_WhenPagesEmpty() {
		// Arrange — only the package is resolved; an empty set triggers no page or role lookups.
		StubSelectQueue(Rows(PackageUId));

		// Act
		RelatedPageAddonResult result = _service.Create(Request());

		// Assert
		result.PageCount.Should().Be(0,
			because: "an explicitly empty page set clears all bindings (reset to inline)");
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages.Count.Should().Be(0,
			because: "reset-to-inline writes an empty Pages array — the effective delete");
	}

	[Test]
	[Description("A reset-to-inline (empty pages) drops any supplied type-column-uid — even a malformed one — instead of persisting an unvalidated value; an empty configuration has no typed page sets.")]
	public void Create_ShouldDropTypeColumnUId_WhenPagesEmpty() {
		// Arrange — only the package is resolved for an empty set.
		StubSelectQueue(Rows(PackageUId));

		// Act — empty pages with a malformed type-column-uid (the empty-clear path skips the GUID guard, so the
		// value must be dropped here rather than written into the metadata).
		_service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem",
			Array.Empty<RelatedPageSpec>(), "not-a-guid"));

		// Assert
		JsonNode metadata = JsonNode.Parse(_savedSchema.MetaData)!;
		metadata["TypeColumnUId"].Should().BeNull(
			because: "a reset-to-inline has no typed sets, so a supplied (even malformed) type-column-uid is dropped, not persisted");
	}

	[Test]
	[Description("Rejects an add-only configuration (no is-default page) before any remote call, because every binding needs a base default record page.")]
	public void Create_ShouldThrow_WhenNoBaseDefaultPageProvided() {
		// Arrange / Act
		Action act = () => _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemAddPage", IsAdd: true)));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*base default*",
			because: "an add-only configuration leaves records with no page to open");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a typed-only configuration (every is-default page carries a type-column-value) so record types without a dedicated set still have an untyped fallback page.")]
	public void Create_ShouldThrow_WhenOnlyTypedDefaultPagesProvided() {
		// Arrange
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		const string typeValue = "1b0bc159-150a-e111-a31b-00155d04c01d";

		// Act
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: typeValue)
		}, typeColumnUId));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*base default*",
			because: "a typed-only configuration has no untyped fallback for record types without a dedicated set");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a per-page type-column-value when no top-level type-column-uid is provided, since a typed page with no type column can never be matched to a record type.")]
	public void Create_ShouldThrow_WhenTypeColumnValueHasNoTypeColumnUid() {
		// Arrange
		const string typeValue = "1b0bc159-150a-e111-a31b-00155d04c01d";

		// Act — a valid base default is present (passes the base-default check), but a typed entry has no type-column-uid.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: typeValue)
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*type-column-uid*",
			because: "a per-page type-column-value is unmatchable without the type column it keys on");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a non-GUID type-column-value before any remote call — symmetric with the type-column-uid / role / page-schema-uid GUID guards. A type-column-value is a lookup RECORD Id; a non-GUID could only be written verbatim into a typed page the platform can never select (a silent Success with a dead page).")]
	public void Create_ShouldThrow_WhenTypeColumnValueIsNotAGuid() {
		// Arrange
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";

		// Act — a valid untyped base default is present; a typed entry carries a non-GUID type-column-value.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: "Incident")
		}, typeColumnUId));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*type-column-value*",
			because: "a type-column-value must be the lookup record's GUID; a non-GUID can never match a record type at runtime");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a custom role NAME (outside the two supported audiences) before any remote call: the designer produces no such audience and runtime support for it is unverified.")]
	public void Create_ShouldRejectCustomRoleName_WhenNotAKnownAudience() {
		// Act — a role-less base default keeps the base-default check happy so we reach the audience guard.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemRolePage", IsDefault: true, RoleName: "Sales Managers")
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*unsupported audience*",
			because: "only the general and portal audiences are supported; a custom role name is rejected");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a valid-but-unknown role UId (a custom role's GUID, not one of the two supported audiences) before any remote call.")]
	public void Create_ShouldRejectUnknownRoleUid_WhenNotAKnownAudience() {
		// Act — a well-formed GUID that is not the All-employees or All-external-users seeded Id.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemRolePage", IsDefault: true, Role: "11112222-3333-4444-5555-666677778888")
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*unsupported audience*",
			because: "a custom role UId is not one of the two supported audiences and must be rejected");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Maps a standard platform role name to its fixed seeded Id without issuing a SysAdminUnit lookup.")]
	public void Create_ShouldMapKnownSystemRoleNameToPlatformId_WithoutQuerying() {
		// Arrange — "All external users" is a standard platform role: it resolves to its fixed seeded Id
		// without a SysAdminUnit lookup, so the only SelectQueries are package and page resolution.
		const string portalRoleUId = "720b771c-e7a7-4f31-9cfb-52cd21c3739f";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act — a role-less base default plus the portal ("All external users") set layered on top.
		_service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemPortalPage", IsDefault: true, RoleName: "All external users")
		}, null));

		// Assert
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages[1]!["Role"]!.GetValue<string>().Should().Be(portalRoleUId,
			because: "the standard portal role name resolves to its fixed platform Id, not a queried unit with the same name");
	}

	[Test]
	[Description("Flows a replacing/derived object's parent schema UId from the entity designer into the add-on request's TargetParentSchemaUId.")]
	public void Create_ShouldPassParentSchemaUidFromEntityDesigner_WhenObjectIsDerived() {
		// Arrange — a replacing/derived object reports the parent schema it extends.
		const string parentUId = "99990000-0000-0000-0000-00000000000f";
		StubEntitySchema(new EntityDesignSchemaDto {
			UId = Guid.Parse(EntityUId),
			Name = "Case",
			ParentSchema = new EntityDesignSchemaDto { UId = Guid.Parse(parentUId), Name = "BaseCase" }
		});
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(new RelatedPageSpec("CaseFormPage", IsDefault: true)));

		// Assert
		_addonSchemaDesignerClient.Received(1).GetSchema(Arg.Is<AddonGetRequestDto>(request =>
			request.TargetSchemaUId == Guid.Parse(EntityUId)
			&& request.TargetParentSchemaUId == Guid.Parse(parentUId)));
	}

	[Test]
	[Description("Rejects an explicit role that is not a GUID without saving, rather than persisting a malformed audience.")]
	public void Create_ShouldRejectWithoutSaving_WhenExplicitRoleIsNotAGuid() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		Action act = () => _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true, Role: "not-a-guid")));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*not a valid SysAdminUnit GUID*",
			because: "an explicit role must be a SysAdminUnit GUID, otherwise the audience would be malformed");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Writes the top-level type-column UId and an untyped default plus a typed per-record-type page entry into the metadata.")]
	public void Create_ShouldWriteTypeColumnAndPerTypePageIntoMetadata_WhenTypedPageProvided() {
		// Arrange — no role names, so the order is package, then one query per page.
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		const string typeValue = "1b0bc159-150a-e111-a31b-00155d04c01d";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		_service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: typeValue)
		}, typeColumnUId));

		// Assert
		JsonNode metadata = JsonNode.Parse(_savedSchema.MetaData)!;
		metadata["TypeColumnUId"]!.GetValue<string>().Should().Be(typeColumnUId,
			because: "the type column UId is stored once at the top of the related-page metadata");
		JsonArray pages = metadata["Pages"]!.AsArray();
		pages[0]!["TypeColumnValue"].Should().BeNull(
			because: "the first page is the untyped default set (the fallback when a record's type has no set)");
		pages[1]!["TypeColumnValue"]!.GetValue<string>().Should().Be(typeValue,
			because: "the typed page entry must carry the type value record Id it applies to");
	}

	[Test]
	[Description("Resolves a page-schema name only once even when several entries name the same page (the same page used as both default and add).")]
	public void Create_ShouldResolveRepeatedPageNameOnlyOnce_WhenSamePageUsedTwice() {
		// Arrange — one package query and ONE page query must satisfy two entries that share a page name.
		// If the page were re-queried per entry the queue would be exhausted and Dequeue would throw.
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsAdd: true)));

		// Assert
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages.Count.Should().Be(2,
			because: "both entries are written even though they share a single resolved page UId");
		pages[0]!["PageSchemaUId"]!.GetValue<string>().Should().Be(PageAUId,
			because: "the default entry uses the single resolved page UId");
		pages[1]!["PageSchemaUId"]!.GetValue<string>().Should().Be(PageAUId,
			because: "the add entry reuses the same resolved page UId without a second query");
		_pageSchemaResolver.Received(1).ResolveByName("UsrDeliveryItemFormPage");
	}

	[Test]
	[Description("Flows the is-ssp-default flag from the spec into the saved page metadata (true on a marked entry, false by default).")]
	public void Create_ShouldWriteIsSspDefaultFlagIntoMetadata_WhenMarked() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		_service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true, IsSspDefault: true),
			new RelatedPageSpec("UsrDeliveryItemAddPage", IsAdd: true)));

		// Assert
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages[0]!["IsSspDefault"]!.GetValue<bool>().Should().BeTrue(
			because: "is-ssp-default must flow from the spec into the saved metadata");
		pages[1]!["IsSspDefault"]!.GetValue<bool>().Should().BeFalse(
			because: "an entry that does not set is-ssp-default defaults to false");
	}

	[Test]
	[Description("Replaces the object's existing related-page configuration wholesale rather than merging into the pages fetched by GetSchema.")]
	public void Create_ShouldReplaceExistingConfiguration_RatherThanMerging() {
		// Arrange — GetSchema returns a pre-existing config (a stale page and a stale type column).
		_addonSchemaDesignerClient.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(new AddonSchemaDto {
				AdditionalData = TargetData(),
				MetaData = """{"Pages":[{"UId":"old","PageSchemaUId":"99999999-9999-9999-9999-999999999999","IsDefault":true}],"TypeColumnUId":"88888888-8888-8888-8888-888888888888"}"""
			});
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		JsonNode metadata = JsonNode.Parse(_savedSchema.MetaData)!;
		JsonArray pages = metadata["Pages"]!.AsArray();
		pages.Count.Should().Be(1,
			because: "the saved configuration is exactly the request's pages, not a merge with the fetched pages");
		pages[0]!["PageSchemaUId"]!.GetValue<string>().Should().Be(PageAUId,
			because: "only the requested page is written; the stale pre-existing page is dropped");
		metadata["TypeColumnUId"].Should().BeNull(
			because: "the request omits type-column-uid, so the stale fetched type column is replaced with null");
	}

	[Test]
	[Description("Preserves an unknown top-level MetaData field on write: a field this tool does not model (e.g. a future platform addition) round-trips instead of being dropped, while the owned Pages/TypeColumnUId keys are still fully replaced.")]
	public void Create_ShouldPreserveUnknownTopLevelMetadataField_OnReplace() {
		// Arrange — the fetched add-on carries an extra top-level key the tool doesn't model, plus a stale page.
		StubAddonMetadata(
			"""{"Pages":[{"UId":"old","PageSchemaUId":"99999999-9999-9999-9999-999999999999","IsDefault":true}],"TypeColumnUId":null,"FutureField":"keepme"}""");
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		JsonObject metadata = JsonNode.Parse(_savedSchema.MetaData)!.AsObject();
		metadata["FutureField"]!.GetValue<string>().Should().Be("keepme",
			because: "an unknown top-level field must round-trip through the write, not be dropped by the wholesale replace");
		JsonArray writtenPages = metadata["Pages"]!.AsArray();
		writtenPages.Count.Should().Be(1,
			because: "the tool's own Pages key is still fully replaced (the stale entry is dropped)");
		writtenPages[0]!["PageSchemaUId"]!.GetValue<string>().Should().Be(PageAUId,
			because: "only the request's page is written into the owned Pages key");
	}

	[Test]
	[Description("Rejects a non-GUID type-column-uid before any remote call, since the platform can never match a malformed type column.")]
	public void Create_ShouldThrow_WhenTypeColumnUidIsNotAGuid() {
		// Arrange / Act — a valid base default is present, but the type-column-uid is not a GUID.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true)
		}, "not-a-guid"));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*not a valid GUID*",
			because: "a malformed type-column-uid must be rejected, not persisted into metadata");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a resolved package UId that is not a GUID before resolving the object or touching the add-on.")]
	public void Create_ShouldThrow_WhenResolvedPackageUidIsNotAGuid() {
		// Arrange — the package query resolves a row whose UId is present but not a GUID.
		StubSelectQueue(Rows("not-a-guid"));

		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*not a valid GUID*",
			because: "a malformed package UId must fail before any object or add-on call");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a page entry whose role and role-name point at DIFFERENT audiences (employee UId + portal name): role would silently win and the role-name's intent would be dropped, so the genuine conflict is surfaced.")]
	public void Create_ShouldThrow_WhenRoleAndRoleNameConflict() {
		// Arrange / Act — role is the employees UId but role-name says the portal audience.
		Action act = () => _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true,
				Role: "a29a3ba5-4b0d-de11-9a51-005056c00008", RoleName: "All external users")));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*different audiences*",
			because: "role and role-name naming different audiences is a genuine conflict and must be rejected");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts a page that sets BOTH role and role-name when they resolve to the same audience — the shape get-related-page-addon returns — so a verbatim read-modify-write replay is not rejected and role wins.")]
	public void Create_ShouldAccept_WhenRoleAndConsistentRoleNameBothSet() {
		// Arrange — the base default carries both the raw employee UId and its friendly name, exactly as `get` emits.
		const string employees = "a29a3ba5-4b0d-de11-9a51-005056c00008";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true, Role: employees, RoleName: "All employees")
		}, null));

		// Assert
		result.PageCount.Should().Be(1,
			because: "role + a consistent role-name (same audience) is the get output shape and must round-trip, not be rejected");
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray()[0]!["Role"]!.GetValue<string>().Should().Be(employees,
			because: "when both are set and agree, the explicit role UId wins");
	}

	[Test]
	[Description("End-to-end read-modify-write: entries returned by Get (which carry BOTH the raw role UId and the resolved role-name) feed straight back into Create without hand-editing — the round-trip the tool advertises, previously broken by the both-role-and-role-name guard.")]
	public void GetThenCreate_ShouldRoundTrip_WhenReplayingResolvedEntriesVerbatim() {
		// Arrange — Get decodes an employee default (name reverse-resolved); the entries are then replayed into
		// Create verbatim. Queue: [Get] package + page-name reverse; [Create] package + page-name forward.
		StubAddonMetadata(
			"""{"Pages":[{"UId":"u1","PageSchemaUId":"cc000000-0000-0000-0000-00000000000a","IsDefault":true,"Actions":{"Add":false},"Role":"a29a3ba5-4b0d-de11-9a51-005056c00008"}],"TypeColumnUId":null}""");
		StubSelectQueue(Rows(PackageUId), NameRow("UsrDeliveryItemFormPage"), Rows(PackageUId), Rows(PageAUId));

		// Act — read, then replay the decoded entries (raw role UId + resolved role-name both present) unchanged.
		RelatedPageAddonReadResult read = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));
		RelatedPageAddonResult written = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem",
			read.Pages.Select(p => new RelatedPageSpec(
				p.PageSchemaName, p.IsDefault, p.IsAdd, p.IsSspDefault, p.Role, p.TypeColumnValue, p.RoleName)).ToList(),
			read.TypeColumnUId));

		// Assert
		read.Pages[0].Role.Should().NotBeNull(because: "Get returns the raw role UId");
		read.Pages[0].RoleName.Should().Be("All employees", because: "Get also returns the resolved role-name");
		written.PageCount.Should().Be(1,
			because: "the get output (role + consistent role-name) must feed straight back into create without a conflict");
	}

	[Test]
	[Description("Get returns an empty configuration when the object's RelatedPage add-on has no pages.")]
	public void Get_ShouldReturnEmptyConfiguration_WhenObjectHasNoRelatedPages() {
		// Arrange — the default GetSchema stub returns an empty Pages array; only the package is queried.
		StubSelectQueue(Rows(PackageUId));

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.EntitySchemaUId.Should().Be(EntityUId,
			because: "the resolved object UId is reported even when there are no pages");
		result.PageCount.Should().Be(0,
			because: "an unconfigured object decodes to no related-page entries");
		result.Pages.Should().BeEmpty(
			because: "the empty Pages metadata yields no entries");
	}

	[Test]
	[Description("Get decodes the page set and reverse-resolves page names and the standard platform role names.")]
	public void Get_ShouldDecodeAndReverseResolvePages_WhenObjectIsConfigured() {
		// Arrange — addon has an employee default+add page and a portal default page, plus a type column.
		StubAddonMetadata(
			"""
			{"Pages":[{"UId":"u1","PageSchemaUId":"cc000000-0000-0000-0000-00000000000a","IsDefault":true,"IsSspDefault":false,"Actions":{"Add":true},"Role":"a29a3ba5-4b0d-de11-9a51-005056c00008","TypeColumnValue":null},{"UId":"u2","PageSchemaUId":"cc000000-0000-0000-0000-00000000000b","IsDefault":true,"IsSspDefault":false,"Actions":{"Add":false},"Role":"720b771c-e7a7-4f31-9cfb-52cd21c3739f","TypeColumnValue":null}],"TypeColumnUId":"af280321-e749-41dd-98e5-383906747e29"}
			""");
		// Resolution order: package, then one page-name reverse-lookup per entry.
		StubSelectQueue(Rows(PackageUId), NameRow("UsrDeliveryItemFormPage"), NameRow("UsrDeliveryItemPortalPage"));

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.TypeColumnUId.Should().Be("af280321-e749-41dd-98e5-383906747e29",
			because: "the top-level type column UId is decoded from the metadata");
		result.PageCount.Should().Be(2,
			because: "both page entries are decoded");
		result.Pages[0].PageSchemaUId.Should().Be(PageAUId,
			because: "the raw page UId is preserved for a safe read-modify-write");
		result.Pages[0].PageSchemaName.Should().Be("UsrDeliveryItemFormPage",
			because: "the page UId is reverse-resolved to its schema name");
		result.Pages[0].IsDefault.Should().BeTrue(
			because: "the employee entry is a default page");
		result.Pages[0].IsAdd.Should().BeTrue(
			because: "Actions.Add maps to the is-add flag");
		result.Pages[0].RoleName.Should().Be("All employees",
			because: "the standard employee role UId reverse-resolves to its name");
		result.Pages[1].RoleName.Should().Be("All external users",
			because: "the standard portal role UId reverse-resolves to its name");
		result.Pages[1].IsAdd.Should().BeFalse(
			because: "the portal entry has Actions.Add false");
	}

	[Test]
	[Description("Saves metadata whose only top-level keys are Pages and TypeColumnUId, pinning the verified RelatedPage add-on contract so a full MetaData replace can never silently introduce or drop a sibling field.")]
	public void Create_ShouldWriteOnlyPagesAndTypeColumnUidKeys_PinningTheAddonContract() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		System.Text.Json.Nodes.JsonObject metadata = JsonNode.Parse(_savedSchema.MetaData)!.AsObject();
		metadata.Select(pair => pair.Key).Should().BeEquivalentTo(new[] { "Pages", "TypeColumnUId" },
			because: "the RelatedPage add-on metadata contract is exactly {Pages, TypeColumnUId}; a full replace must "
				+ "not introduce or drop sibling fields");
	}

	[Test]
	[Description("Serializes a role-less default page's Role as JSON null (the set applies to all users) rather than omitting it or writing an empty string.")]
	public void Create_ShouldSerializeRoleAsNull_WhenDefaultIsRoleLess() {
		// Arrange
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		_service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages[0]!["Role"].Should().BeNull(
			because: "a role-less page set applies to all users and is written with a null Role");
	}

	[Test]
	[Description("Rejects a portal-only configuration (the only untyped default is scoped to the portal role, with no general base) before any remote call, so the general audience keeps a page to open.")]
	public void Create_ShouldThrow_WhenBaseDefaultIsPortalOnly() {
		// Arrange / Act — a single default scoped to the portal role, with no general (All employees / role-less) base.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemPortalPage", IsDefault: true, RoleName: "All external users")
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*base default*",
			because: "a portal-only default leaves the general audience with no page; a general base default is required");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts an 'All employees'-scoped base default (the shape the designer writes) as a valid general base.")]
	public void Create_ShouldAcceptAllEmployeesBaseDefault_AsGeneralBase() {
		// Arrange — "All employees" is a known platform role → no SysAdminUnit query; only package + page.
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true, RoleName: "All employees")
		}, null));

		// Assert
		result.PageCount.Should().Be(1,
			because: "an All employees base default is a valid general base (the designer's shape) and is saved");
		JsonArray pages = JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray();
		pages[0]!["Role"]!.GetValue<string>().Should().Be("a29a3ba5-4b0d-de11-9a51-005056c00008",
			because: "the All employees base is written with its seeded role Id");
	}

	[Test]
	[Description("Rejects two default pages targeting the same audience and type (ambiguous 'which page opens?') before any remote call.")]
	public void Create_ShouldThrow_WhenTwoDefaultsForSameAudienceAndType() {
		// Act — two untyped, role-less (general) defaults: the same (audience, type) cell.
		Action act = () => _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemOtherPage", IsDefault: true)));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*more than one default page*",
			because: "each (audience, type) cell may have only one default page");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Treats a role-less default and an 'All employees' default as the same general cell, rejecting the pair as duplicate defaults.")]
	public void Create_ShouldThrow_WhenRoleLessAndAllEmployeesDefaultsCollide() {
		// Act — role-less applies to everyone and "All employees" to employees; both untyped defaults would both
		// match an employee, so they normalize to the same general cell.
		Action act = () => _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemOtherPage", IsDefault: true, RoleName: "All employees")));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*more than one default page*",
			because: "role-less and 'All employees' collapse to one general cell; two defaults there are ambiguous");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects two add pages targeting the same audience and type before any remote call.")]
	public void Create_ShouldThrow_WhenTwoAddPagesForSameAudienceAndType() {
		// Act — a valid base default, then two add pages for the same general cell.
		Action act = () => _service.Create(Request(
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemAddPage", IsAdd: true),
			new RelatedPageSpec("UsrDeliveryItemOtherAddPage", IsAdd: true)));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*more than one add page*",
			because: "each (audience, type) cell may have only one add page");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts several default pages for the same audience when their type-column-values differ: distinct (audience x type) cells are not duplicates, so the uniqueness guard does not over-reject and all entries are written.")]
	public void Create_ShouldAcceptSameAudienceDistinctTypes_WhenTypeColumnValuesDiffer() {
		// Arrange — an untyped general default plus two typed general defaults with DISTINCT type values.
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		const string typeIncident = "1b0bc159-150a-e111-a31b-00155d04c01d";
		const string typeRequest = "2c0bc159-150a-e111-a31b-00155d04c01e";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId), Rows(PageAUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: typeIncident),
			new RelatedPageSpec("CaseRequestPage", IsDefault: true, TypeColumnValue: typeRequest)
		}, typeColumnUId));

		// Assert
		result.PageCount.Should().Be(3,
			because: "the untyped default and two distinct-typed defaults are three separate cells, all valid");
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray().Count.Should().Be(3,
			because: "distinct type-column-values are distinct cells; none is rejected as a duplicate default");
	}

	[Test]
	[Description("Treats the same type-column-value differing only in letter case as one cell: two general defaults for that type value are rejected as a duplicate default (the cell key is case-insensitive, like a lookup GUID).")]
	public void Create_ShouldThrow_WhenSameTypeValueDiffersOnlyInCase() {
		// Arrange
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";

		// Act — a base default plus two typed defaults whose type value differs ONLY in letter case.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: "1B0BC159-150A-E111-A31B-00155D04C01D"),
			new RelatedPageSpec("CaseOtherPage", IsDefault: true, TypeColumnValue: "1b0bc159-150a-e111-a31b-00155d04c01d")
		}, typeColumnUId));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*more than one default page*",
			because: "a type-column-value is case-insensitive, so the two typed defaults are the same cell — a duplicate");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Reverse-resolves a page name only ONCE when several entries share the same PageSchemaUId (the same page reused across a Role x Type matrix), mirroring the write path's dedup — O(distinct pages) lookups, not O(entries).")]
	public void Get_ShouldResolvePageNameOnlyOnce_WhenSamePageUidRepeats() {
		// Arrange — two entries share PageAUId. Only ONE name-lookup row is queued, so if the read re-queried per
		// entry the second Dequeue would throw (queue exhausted) and the test would fail.
		StubAddonMetadata(
			"""{"Pages":[{"UId":"u1","PageSchemaUId":"cc000000-0000-0000-0000-00000000000a","IsDefault":true,"Actions":{"Add":false}},{"UId":"u2","PageSchemaUId":"cc000000-0000-0000-0000-00000000000a","IsDefault":false,"Actions":{"Add":true}}],"TypeColumnUId":null}""");
		StubSelectQueue(Rows(PackageUId), NameRow("UsrDeliveryItemFormPage"));

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.PageCount.Should().Be(2,
			because: "both entries decode even though they share one PageSchemaUId");
		result.Pages[0].PageSchemaName.Should().Be("UsrDeliveryItemFormPage",
			because: "the shared page UId resolves to its name");
		result.Pages[1].PageSchemaName.Should().Be("UsrDeliveryItemFormPage",
			because: "the repeated PageSchemaUId reuses the single resolved name without a second lookup");
	}

	[Test]
	[Description("Rejects a well-formed type-column-uid that is not a column of the resolved object, so typed page sets are never written against a column the platform cannot match (which would silently save dead pages).")]
	public void Create_ShouldThrow_WhenTypeColumnUidIsNotAColumnOfTheObject() {
		// Arrange — the object resolves WITH its columns, but the supplied type-column-uid matches none of them.
		const string realColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		const string foreignColumnUId = "12341234-1234-1234-1234-123412341234";
		StubEntitySchema(new EntityDesignSchemaDto {
			UId = Guid.Parse(EntityUId),
			Name = "Case",
			Columns = new[] { new EntitySchemaColumnDto { UId = Guid.Parse(realColumnUId), Name = "Category" } }
		});
		StubSelectQueue(Rows(PackageUId));

		// Act — a valid base default plus a typed page, but the type-column-uid is a foreign GUID (not a real column).
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: "1b0bc159-150a-e111-a31b-00155d04c01d")
		}, foreignColumnUId));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*not a column of*",
			because: "a type-column-uid that is not a real column of the object would write unmatchable typed pages");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts a type-column-uid that matches an INHERITED column of the object (e.g. Category on Case), confirming the check spans inherited columns and does not false-reject a valid typed set.")]
	public void Create_ShouldAccept_WhenTypeColumnUidMatchesInheritedColumn() {
		// Arrange — the type column is inherited (the common case: Case.Category is inherited from the base object).
		const string categoryColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		StubEntitySchema(new EntityDesignSchemaDto {
			UId = Guid.Parse(EntityUId),
			Name = "Case",
			InheritedColumns = new[] { new EntitySchemaColumnDto { UId = Guid.Parse(categoryColumnUId), Name = "Category" } }
		});
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: "1b0bc159-150a-e111-a31b-00155d04c01d")
		}, categoryColumnUId));

		// Assert
		result.PageCount.Should().Be(2,
			because: "a type-column-uid matching an inherited column is valid and is saved");
		JsonNode.Parse(_savedSchema.MetaData)!["TypeColumnUId"]!.GetValue<string>().Should().Be(categoryColumnUId,
			because: "the validated inherited type column UId is written into the metadata");
	}

	[Test]
	[Description("Does not reject a typed set when the resolved object exposes no columns: an unverifiable check must never block a write (fail-soft, mirroring the codebase's best-effort existence checks).")]
	public void Create_ShouldNotValidateTypeColumn_WhenObjectExposesNoColumns() {
		// Arrange — the default stub resolves an object with no Columns/InheritedColumns, yet a type-column-uid is set.
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: "1b0bc159-150a-e111-a31b-00155d04c01d")
		}, typeColumnUId));

		// Assert
		result.PageCount.Should().Be(2,
			because: "with no columns to verify against, the type-column check is skipped and the set is saved");
		result.Warning.Should().Contain("could not be verified",
			because: "the fail-soft skip is surfaced as a warning in the result payload (not only logged), so an MCP/API caller who cannot see server logs can detect the unverified write");
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
	}

	[Test]
	[Description("Get decodes tolerantly when metadata fields are wrong-typed: a flag stored as a string still reads, and a non-object entry in Pages is skipped rather than throwing a raw framework exception out of a read.")]
	public void Get_ShouldDecodeTolerantly_WhenMetadataFieldsAreWrongTyped() {
		// Arrange — IsDefault as the string "true", Actions.Add as the string "false", plus a stray non-object entry.
		StubAddonMetadata(
			"""{"Pages":[{"UId":"u1","PageSchemaUId":"cc000000-0000-0000-0000-00000000000a","IsDefault":"true","Actions":{"Add":"false"}},42],"TypeColumnUId":null}""");
		StubSelectQueue(Rows(PackageUId), NameRow("UsrDeliveryItemFormPage"));

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.PageCount.Should().Be(1,
			because: "the stray non-object entry is skipped and the one object entry decodes");
		result.Pages[0].IsDefault.Should().BeTrue(
			because: "IsDefault stored as the string \"true\" is read tolerantly as true");
		result.Pages[0].IsAdd.Should().BeFalse(
			because: "Actions.Add stored as the string \"false\" is read tolerantly as false");
	}

	[Test]
	[Description("Get returns an empty configuration (not a thrown exception) when the add-on metadata body is malformed / not JSON.")]
	public void Get_ShouldReturnEmpty_WhenMetadataIsMalformed() {
		// Arrange — a body that is not valid JSON; the tolerant parse yields an empty object, not a throw.
		StubAddonMetadata("not-json {");
		StubSelectQueue(Rows(PackageUId));

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.PageCount.Should().Be(0,
			because: "a malformed metadata body decodes to an empty set rather than throwing out of a read");
		result.Pages.Should().BeEmpty(
			because: "there are no entries to decode from an unparseable body");
	}

	[Test]
	[Description("Get returns an entry with null names (best-effort) when a stored PageSchemaUId no longer resolves to a page and the stored Role UId is outside the known platform audiences — the read-modify-write safety guarantee, not a throw or a dropped entry.")]
	public void Get_ShouldReturnEntryWithNullNames_WhenPageAndRoleDoNotResolve() {
		// Arrange — an add-on (e.g. configured in the Interface Designer) whose page UId no longer resolves and whose
		// role is a custom/since-changed UId outside KnownPlatformRoleNamesById. The raw UIds must survive for a safe
		// round-trip; only the reverse-resolved names degrade to null.
		StubAddonMetadata(
			"""{"Pages":[{"UId":"u1","PageSchemaUId":"cc000000-0000-0000-0000-0000000000ff","IsDefault":true,"Actions":{"Add":false},"Role":"99998888-7777-6666-5555-444433332222"}],"TypeColumnUId":null}""");
		// package resolves, then the page-name reverse lookup returns no rows (the page no longer exists).
		StubSelectQueue(Rows(PackageUId), """{"success": true, "rows": []}""");

		// Act
		RelatedPageAddonReadResult result = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		result.PageCount.Should().Be(1,
			because: "an entry with unresolvable references is still returned for a safe read-modify-write, not dropped");
		result.Pages[0].PageSchemaUId.Should().Be("cc000000-0000-0000-0000-0000000000ff",
			because: "the raw page UId is preserved so the caller can round-trip it unchanged");
		result.Pages[0].PageSchemaName.Should().BeNull(
			because: "an unresolvable PageSchemaUId degrades to a null name rather than throwing or dropping the entry");
		result.Pages[0].Role.Should().Be("99998888-7777-6666-5555-444433332222",
			because: "the raw role UId is preserved for the round-trip");
		result.Pages[0].RoleName.Should().BeNull(
			because: "a role UId outside the known platform audiences degrades to a null name, not an error");
	}

	[Test]
	[Description("A page-schema-uid that no schema has is written as passed, without any name resolution, so a page that no longer exists still round-trips.")]
	public void Create_ShouldUsePageSchemaUId_WithoutResolvingName() {
		// Arrange
		const string pageUId = "cc000000-0000-0000-0000-0000000000ff";
		StubSelectQueue(Rows(PackageUId));

		// Act — base default identified by UId only (no page-schema-name), role-less general audience.
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec(null, IsDefault: true, PageSchemaUId: pageUId)
		}, null));

		// Assert
		result.PageCount.Should().Be(1, because: "a page identified by UId is written without a name lookup");
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray()[0]!["PageSchemaUId"]!.GetValue<string>()
			.Should().Be(pageUId, because: "an unknown page-schema-uid is stored as passed");
		_pageSchemaResolver.DidNotReceiveWithAnyArgs().ResolveByName(default!);
	}

	[TestCase(RelatedPageSchemaType.Web)]
	[TestCase(RelatedPageSchemaType.Mobile)]
	[Description("A page-schema-uid of a replacing schema is stored as the root schema UId and looked up once, so replaying an affected configuration repairs it.")]
	public void Create_ShouldStoreRootSchemaUId_WhenPageSchemaUIdIsReplacing(RelatedPageSchemaType schemaType) {
		// Arrange
		const string replacingUId = "cc000000-0000-0000-0000-0000000000ff";
		StubSelectQueue(Rows(PackageUId));
		_pageSchemaResolver.FindByUId(replacingUId).Returns(PageAUId);

		// Act
		_service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", [
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true, PageSchemaUId: replacingUId),
			new RelatedPageSpec(null, IsAdd: true, PageSchemaUId: replacingUId)
		], null, schemaType));

		// Assert
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray().Select(page => page!["PageSchemaUId"]!.GetValue<string>())
			.Should().Equal([PageAUId, PageAUId], because: "Creatio does not find a page by the UId of a replacing schema");
		_pageSchemaResolver.Received(1).FindByUId(replacingUId);
	}

	[Test]
	[Description("A failed lookup of a page-schema-uid fails the write without saving, instead of storing a UId that may never open.")]
	public void Create_ShouldFailWithoutSaving_WhenPageSchemaUIdLookupFails() {
		// Arrange
		StubSelectQueue(Rows(PackageUId));
		_pageSchemaResolver.FindByUId(Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException("Failed to query schema metadata"));

		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec(null, IsDefault: true, PageSchemaUId: PageAUId)));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*Failed to query schema metadata*",
			because: "the caller can repeat the call once the environment answers");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("When a page sets both page-schema-uid and page-schema-name, the explicit UId wins and no name resolution is issued.")]
	public void Create_ShouldPreferPageSchemaUId_OverName() {
		// Arrange
		const string pageUId = "cc000000-0000-0000-0000-0000000000ff";
		StubSelectQueue(Rows(PackageUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true, PageSchemaUId: pageUId)
		}, null));

		// Assert
		result.PageCount.Should().Be(1, because: "the entry is written");
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray()[0]!["PageSchemaUId"]!.GetValue<string>()
			.Should().Be(pageUId, because: "page-schema-uid wins over page-schema-name");
	}

	[Test]
	[Description("End-to-end read-modify-write of a page whose name no longer resolves: Get returns its raw pageSchemaUId with a null name; replaying via page-schema-uid re-sends it, so the binding is NOT silently dropped by the replace-not-merge write.")]
	public void GetThenCreate_ShouldRoundTripUnresolvablePage_ViaPageSchemaUId() {
		// Arrange — Get: the page-name reverse lookup returns no rows (name unresolvable) → PageSchemaName null, raw
		// UId survives. Create: no schema has this UId, so it is kept.
		StubAddonMetadata(
			"""{"Pages":[{"UId":"u1","PageSchemaUId":"cc000000-0000-0000-0000-0000000000ff","IsDefault":true,"Actions":{"Add":false},"Role":"a29a3ba5-4b0d-de11-9a51-005056c00008"}],"TypeColumnUId":null}""");
		StubSelectQueue(Rows(PackageUId), """{"success": true, "rows": []}""", Rows(PackageUId));

		// Act
		RelatedPageAddonReadResult read = _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));
		RelatedPageAddonResult written = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem",
			read.Pages.Select(p => new RelatedPageSpec(
				p.PageSchemaName, p.IsDefault, p.IsAdd, p.IsSspDefault, p.Role, p.TypeColumnValue, p.RoleName,
				p.PageSchemaUId)).ToList(),
			read.TypeColumnUId));

		// Assert
		read.Pages[0].PageSchemaName.Should().BeNull(because: "the page name no longer resolves");
		read.Pages[0].PageSchemaUId.Should().Be("cc000000-0000-0000-0000-0000000000ff",
			because: "the raw page UId still survives Get for the round-trip");
		written.PageCount.Should().Be(1,
			because: "replaying via page-schema-uid re-sends the unresolvable page instead of dropping it");
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray()[0]!["PageSchemaUId"]!.GetValue<string>()
			.Should().Be("cc000000-0000-0000-0000-0000000000ff",
				because: "the original page UId is preserved through the round-trip");
	}

	[Test]
	[Description("Rejects a page entry that supplies neither page-schema-name nor page-schema-uid before any remote call.")]
	public void Create_ShouldThrow_WhenPageHasNeitherNameNorUId() {
		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec(null, IsDefault: true)));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*page-schema-name or a page-schema-uid*",
			because: "a page with no name and no UId cannot be resolved");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Rejects a non-GUID page-schema-uid before any remote call.")]
	public void Create_ShouldThrow_WhenPageSchemaUIdIsNotAGuid() {
		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec(null, IsDefault: true, PageSchemaUId: "not-a-guid")));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*page-schema-uid*not a valid GUID*",
			because: "a malformed page-schema-uid must be rejected, not written into metadata");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts a supported audience role UId given in brace format ({…}) — recognition compares GUIDs, not strings — and stores it normalized to canonical D format, matching what the Interface Designer writes.")]
	public void Create_ShouldAcceptAndNormalizeBraceFormatRoleUId() {
		// Arrange — the portal role in brace format, layered on a role-less general base.
		const string portalBrace = "{720b771c-e7a7-4f31-9cfb-52cd21c3739f}";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemPortalPage", IsDefault: true, Role: portalBrace)
		}, null));

		// Assert
		result.PageCount.Should().Be(2,
			because: "a valid portal role UId in brace format is a recognized audience, not rejected as unsupported");
		JsonNode.Parse(_savedSchema.MetaData)!["Pages"]!.AsArray()[1]!["Role"]!.GetValue<string>()
			.Should().Be("720b771c-e7a7-4f31-9cfb-52cd21c3739f",
				because: "the role is stored normalized to canonical D format, as the Interface Designer writes it");
	}

	[Test]
	[Description("A page-resolution failure (e.g. the expired-session lookup error the page resolver surfaces from a non-JSON response — see RelatedPageSchemaResolverTests) propagates out of Create cleanly and without saving.")]
	public void Create_ShouldSurfaceResolverFailure_WithoutSaving() {
		// Arrange — the page resolver fails with a clean lookup error (the resolver itself turns an HTML / expired-
		// session response into this via the guarded ExecuteSelectQuery; that conversion is covered by RelatedPageSchemaResolverTests).
		StubSelectQueue(Rows(PackageUId));
		_pageSchemaResolver.ResolveByName(Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException("Failed to query schema metadata"));

		// Act
		Action act = () => _service.Create(Request(new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*Failed to query schema metadata*",
			because: "a page-resolution failure must surface cleanly from Create, without saving");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Normalizes type-column-uid and per-page type-column-value to canonical D format when stored, so a valid UId given in brace/N format matches what the Interface Designer writes (typed matching would otherwise silently fail at runtime).")]
	public void Create_ShouldNormalizeTypeColumnUidAndValue_ToDFormat() {
		// Arrange — the type column UId and the typed value both supplied in brace format.
		const string typeColumnBrace = "{af280321-e749-41dd-98e5-383906747e29}";
		const string typeValueBrace = "{1b0bc159-150a-e111-a31b-00155d04c01d}";
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId));

		// Act — a base default plus a typed page; both type identifiers are in brace format.
		_service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: typeValueBrace)
		}, typeColumnBrace));

		// Assert
		JsonNode metadata = JsonNode.Parse(_savedSchema.MetaData)!;
		metadata["TypeColumnUId"]!.GetValue<string>().Should().Be("af280321-e749-41dd-98e5-383906747e29",
			because: "type-column-uid is stored normalized to canonical D format, as the Interface Designer writes it");
		metadata["Pages"]!.AsArray()[1]!["TypeColumnValue"]!.GetValue<string>()
			.Should().Be("1b0bc159-150a-e111-a31b-00155d04c01d",
				because: "the typed value is stored normalized to canonical D format so runtime type matching succeeds");
	}

	[Test]
	[Description("Rejects an MCP full-pages configuration where the portal audience has an add page but no portal default page — that audience could add a record but have no page to open one (the invariant the CLI enforces via --portal-add-page requires --portal-default-page).")]
	public void Create_ShouldThrow_WhenAudienceHasAddButNoDefault() {
		// Arrange / Act — a valid GENERAL base default (satisfies the base-default guard) plus a PORTAL add page with
		// no portal default; this bypasses the CLI scalar check but must be rejected on the MCP path too.
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemPortalAddPage", IsAdd: true, RoleName: "All external users")
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*add page but no default page*",
			because: "a portal add page with no portal default leaves portal users a way to add a record but none to open one");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Accepts a portal audience that has BOTH a default and an add page (the --portal-default-page + --portal-add-page shape), so the add/default pairing guard does not over-reject a valid, complete portal set.")]
	public void Create_ShouldAccept_WhenPortalHasBothDefaultAndAdd() {
		// Arrange — general base default + portal default + portal add (three distinct pages).
		StubSelectQueue(Rows(PackageUId), Rows(PageAUId), Rows(PageBUId), Rows("cc000000-0000-0000-0000-00000000000c"));

		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true),
			new RelatedPageSpec("UsrDeliveryItemPortalPage", IsDefault: true, RoleName: "All external users"),
			new RelatedPageSpec("UsrDeliveryItemPortalAddPage", IsAdd: true, RoleName: "All external users")
		}, null));

		// Assert
		result.PageCount.Should().Be(3,
			because: "a portal audience with both a default and an add page is a valid, complete set");
	}

	[Test]
	[Description("Treats the same type-column-value in different GUID FORMATS (brace vs canonical D) as one cell: two general defaults for that type are rejected as a duplicate default — the cell key uses the same normalization as the stored value, so a brace/N variant cannot bypass the per-cell uniqueness guard.")]
	public void Create_ShouldThrow_WhenSameTypeValueDiffersOnlyInGuidFormat() {
		// Arrange / Act — a base default plus two typed defaults whose type value is the SAME GUID in different
		// formats (brace vs canonical). BuildPages normalizes both to the same stored value, so they are one cell.
		const string typeColumnUId = "af280321-e749-41dd-98e5-383906747e29";
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "Case", new[] {
			new RelatedPageSpec("CaseFormPage", IsDefault: true),
			new RelatedPageSpec("CaseIncidentPage", IsDefault: true, TypeColumnValue: "{1b0bc159-150a-e111-a31b-00155d04c01d}"),
			new RelatedPageSpec("CaseOtherPage", IsDefault: true, TypeColumnValue: "1b0bc159-150a-e111-a31b-00155d04c01d")
		}, typeColumnUId));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*more than one default page*",
			because: "a brace-format and a canonical type value normalize to the same stored value, so the two typed defaults are one cell — a duplicate that must not bypass the uniqueness guard");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Description("Get rejects a blank entity-schema-name before any remote call.")]
	public void Get_ShouldThrow_WhenEntitySchemaNameBlank() {
		// Act
		Action act = () => _service.Get(new RelatedPageAddonReadRequest("Custom", ""));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*entity-schema-name*",
			because: "a read needs the object name; a blank one must fail fast");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("Get rejects a blank package-name before any remote call.")]
	public void Get_ShouldThrow_WhenPackageNameBlank() {
		// Act
		Action act = () => _service.Get(new RelatedPageAddonReadRequest("", "UsrDeliveryItem"));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*package-name*",
			because: "a read needs the owning package; a blank one must fail fast");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("Get fails with a clear not-found error (and never fetches the add-on) when the object does not resolve in the package — AC4 for the read path.")]
	public void Get_ShouldThrow_WhenObjectNotFound() {
		// Arrange — the package resolves, then the entity schema designer returns no schema.
		StubSelectQueue(Rows(PackageUId));
		StubEntitySchema(null);

		// Act
		Action act = () => _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrDeliveryItem"));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*UsrDeliveryItem*not found*",
			because: "an object that does not resolve in the package must fail the read with a clear message (AC4)");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("Create rejects a null request before any remote call.")]
	public void Create_ShouldThrow_WhenRequestIsNull() {
		// Act
		Action act = () => _service.Create(null);

		// Assert
		act.Should().Throw<ArgumentNullException>(
			because: "a null request is invalid input and must fail before any remote call");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("Create rejects a null pages list with a message that steers the caller to the reset-to-inline semantics (an empty list clears bindings).")]
	public void Create_ShouldThrow_WhenPagesIsNull() {
		// Act
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "UsrDeliveryItem", null, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*pages is required*",
			because: "null pages is rejected, and the message must point the caller to sending an empty list to reset to inline");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("Create rejects a blank entity-schema-name at the service level before any remote call.")]
	public void Create_ShouldThrow_WhenEntitySchemaNameBlank() {
		// Act
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*entity-schema-name*",
			because: "a bind needs the object name; a blank one must fail fast");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("Create rejects a blank package-name at the service level before any remote call.")]
	public void Create_ShouldThrow_WhenPackageNameBlank() {
		// Act
		Action act = () => _service.Create(new RelatedPageAddonRequest("", "UsrDeliveryItem", new[] {
			new RelatedPageSpec("UsrDeliveryItemFormPage", IsDefault: true)
		}, null));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*package-name*",
			because: "a bind needs the owning package; a blank one must fail fast");
		_addonSchemaDesignerClient.DidNotReceiveWithAnyArgs().GetSchema(default!);
	}

	[Test]
	[Description("An intentional reset-to-inline (empty pages) is NOT blocked by a stray type-column-uid that is not a column of the object — the value is dropped for an empty set, so the type-column verification is skipped and the clear succeeds.")]
	public void Create_ShouldResetToInline_WhenEmptyPagesWithStrayTypeColumnUid() {
		// Arrange — the object resolves WITH a column, but the supplied type-column-uid matches none of them; pages
		// is empty. Without the empty-set skip, ValidateTypeColumn would throw and block the reset.
		StubEntitySchema(new EntityDesignSchemaDto {
			UId = Guid.Parse(EntityUId),
			Name = "Case",
			Columns = new[] {
				new EntitySchemaColumnDto { UId = Guid.Parse("af280321-e749-41dd-98e5-383906747e29"), Name = "Category" }
			}
		});
		StubSelectQueue(Rows(PackageUId));

		// Act — empty pages + a well-formed GUID that is NOT a column of the object.
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "Case",
			Array.Empty<RelatedPageSpec>(), "12341234-1234-1234-1234-123412341234"));

		// Assert
		result.PageCount.Should().Be(0,
			because: "an intentional reset-to-inline must not be blocked by a stray type-column-uid that is dropped anyway");
		JsonNode.Parse(_savedSchema.MetaData)!["TypeColumnUId"].Should().BeNull(
			because: "the empty-clear drops the type-column-uid");
		_addonSchemaDesignerClient.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
	}
}
