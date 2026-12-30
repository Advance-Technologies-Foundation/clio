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

/// <summary>
/// Pages by any user role: the real service, role resolver and support probe over a faked DataService that answers by
/// the queried schema.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class RelatedPageAddonRoleTests {
	private const string SelectUrl = "http://test/select";
	private const string Employees = "a29a3ba5-4b0d-de11-9a51-005056c00008";
	private const string ExternalUsers = "720b771c-e7a7-4f31-9cfb-52cd21c3739f";
	private const string SalesId = "10000000-0000-0000-0000-000000000001";
	private const string ManagersId = "10000000-0000-0000-0000-000000000002";
	private const string PartnersId = "10000000-0000-0000-0000-000000000003";
	private const string TwinAId = "10000000-0000-0000-0000-000000000004";
	private const string TwinBId = "10000000-0000-0000-0000-000000000005";
	private const string UserId = "10000000-0000-0000-0000-000000000006";
	private const string DeletedId = "10000000-0000-0000-0000-0000000000ff";
	private const string BasePage = "cc000000-0000-0000-0000-00000000000a";
	private const string OtherPage = "cc000000-0000-0000-0000-00000000000b";

	private Dictionary<string, string> _rowsBySchema;
	private List<string> _queriedSchemas;
	private Dictionary<string, string> _queries;
	private IApplicationClient _applicationClient;
	private IAddonSchemaDesignerClient _addonClient;
	private ILogger _logger;
	private AddonSchemaDto _saved;
	private RelatedPageAddonService _service;

	[SetUp]
	public void SetUp() {
		_saved = null;
		_queriedSchemas = [];
		_queries = [];
		_rowsBySchema = new Dictionary<string, string> {
			["SysPackage"] = """[{"UId":"aa000000-0000-0000-0000-000000000001"}]""",
			["SysSchema"] = """[{"Name":"RelatedPagesUserRoles"}]""",
			["AppFeature"] = """[{"Source":"DbFeatureProvider","State":false,"StateForCurrentUser":false}]""",
			["AdminUnitFeatureState"] = States((Employees, 1), (ExternalUsers, 1)),
			["SysAdminUnit"] = $$"""
				[{"Id":"{{SalesId}}","Name":"Sales","Type":1,"ConnectionType":0},
				 {"Id":"{{ManagersId}}","Name":"Deal managers","Type":6,"ConnectionType":0},
				 {"Id":"{{PartnersId}}","Name":"Partners","Type":0,"ConnectionType":1},
				 {"Id":"{{TwinAId}}","Name":"Twin","Type":1,"ConnectionType":0},
				 {"Id":"{{TwinBId}}","Name":"Twin","Type":6,"ConnectionType":0},
				 {"Id":"{{UserId}}","Name":"John Best","Type":4,"ConnectionType":0}]
				"""
		};
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient.ExecutePostRequest(SelectUrl, Arg.Any<string>()).Returns(call => Answer(call.ArgAt<string>(1)));
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns(SelectUrl);
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		_addonClient = Substitute.For<IAddonSchemaDesignerClient>();
		StubStoredPages("[]");
		_addonClient.When(client => client.SaveSchema(Arg.Any<AddonSchemaDto>()))
			.Do(call => _saved = call.Arg<AddonSchemaDto>());
		IRemoteEntitySchemaDesignerClient entityClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		entityClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true,
				Schema = new EntityDesignSchemaDto { UId = Guid.NewGuid(), Name = "UsrOrder" }
			});
		IRelatedPageSchemaResolver pageResolver = Substitute.For<IRelatedPageSchemaResolver>();
		pageResolver.ResolveByName(Arg.Any<string>()).Returns(call => call.Arg<string>() == "Base" ? BasePage : OtherPage);
		pageResolver.FindByUId(Arg.Any<string>()).Returns((string)null);
		_logger = Substitute.For<ILogger>();
		_service = new RelatedPageAddonService(_applicationClient, urlBuilder, _addonClient,
			new EntityAddonTargetResolver(_applicationClient, urlBuilder, entityClient), pageResolver,
			new RelatedPageRoleResolver(_applicationClient, urlBuilder,
				new RelatedPageRoleSupportProbe(_applicationClient, urlBuilder)), _logger);
	}

	private static string States(params (string Role, int State)[] states) =>
		"[" + string.Join(",", states.Select(state =>
			$$"""{"SysAdminUnitId":"{{state.Role}}","FeatureState":{{state.State}}}""")) + "]";

	// SysAdminUnit rows are filtered by the values the query really sends, so a wrong filter fails the tests. Case is
	// ignored, as MSSQL does.
	private string Answer(string body) {
		string schema = JsonNode.Parse(body)!["rootSchemaName"]!.GetValue<string>();
		_queriedSchemas.Add(schema);
		_queries[schema] = JsonNode.Parse(body)!.ToJsonString();
		if (!_rowsBySchema.TryGetValue(schema, out string rows)) {
			return """{"success":true,"rows":[]}""";
		}
		if (rows is null) {
			return """{"success":false,"errorInfo":{"message":"no access"}}""";
		}
		if (schema == "SysAdminUnit") {
			rows = new JsonArray(JsonNode.Parse(rows)!.AsArray()
				.Where(row => body.Contains($"\"{row!["Id"]}\"", StringComparison.OrdinalIgnoreCase)
					|| body.Contains($"\"{row["Name"]}\"", StringComparison.OrdinalIgnoreCase))
				.Select(row => row.DeepClone()).ToArray()).ToJsonString();
		}
		return $$"""{"success":true,"rows":{{rows}}}""";
	}

	private void StubStoredPages(string pages) =>
		_addonClient.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(_ => new AddonSchemaDto {
			AdditionalData = new Dictionary<string, JsonElement> {
				["targetSchemaUId"] = JsonSerializer.SerializeToElement("bb000000-0000-0000-0000-000000000002")
			},
			MetaData = $$"""{"Pages":{{pages}},"TypeColumnUId":null}"""
		});

	private static string Row(string uId, string page, string role, bool isDefault = true, bool isAdd = false) =>
		$$"""{"UId":"{{uId}}","PageSchemaUId":"{{page}}","IsDefault":{{(isDefault ? "true" : "false")}},"IsSspDefault":false,"Actions":{"Add":{{(isAdd ? "true" : "false")}}},"Role":"{{role}}","TypeColumnValue":null}""";

	private RelatedPageAddonResult Create(params RelatedPageSpec[] pages) =>
		_service.Create(new RelatedPageAddonRequest("Custom", "UsrOrder", pages, null));

	private RelatedPageAddonReadResult Get() => _service.Get(new RelatedPageAddonReadRequest("Custom", "UsrOrder"));

	private string[] SavedValues(string key) =>
		JsonNode.Parse(_saved.MetaData)!["Pages"]!.AsArray().Select(row => row![key]?.GetValue<string>()).ToArray();

	private static RelatedPageSpec Default(string role = null, string roleName = null, string page = "Role page") =>
		new(page, IsDefault: true, Role: role, RoleName: roleName);

	private static readonly RelatedPageSpec BaseDefault = new("Base", IsDefault: true, RoleName: "All employees");

	private void AssertNothingSaved() => _addonClient.DidNotReceiveWithAnyArgs().SaveSchema(default!);

	[TestCase("Sales", null, SalesId)]
	[TestCase("Deal managers", null, ManagersId)]
	[TestCase("Partners", null, PartnersId)]
	[TestCase(" sales ", null, SalesId)]
	[TestCase(null, SalesId, SalesId)]
	[TestCase(null, "{10000000-0000-0000-0000-000000000003}", PartnersId)]
	[TestCase("Sales", SalesId, SalesId)]
	[Description("Binds a page to an organizational, functional or external role given by name, by UId or by both.")]
	public void Create_ShouldStoreRoleId_WhenRoleExists(string roleName, string role, string expected) {
		// Act
		RelatedPageAddonResult result = Create(Default(role, roleName), BaseDefault);

		// Assert
		SavedValues("Role").Should().Equal([expected, Employees], because: "the add-on stores the UId of the role");
		result.Warning.Should().BeNull(because: "nothing about this configuration needs attention");
	}

	[TestCase("Nobody", "*no organizational or functional role with the name 'Nobody'*")]
	[TestCase("John Best", "*no organizational or functional role with the name 'John Best'*")]
	[TestCase("Twin", "*Several roles have the name 'Twin'*" + TwinAId + "*" + TwinBId + "*")]
	[Description("Refuses a role name that no role or several roles have and writes nothing.")]
	public void Create_ShouldWriteNothing_WhenRoleNameIsNotUnique(string roleName, string message) {
		// Act
		Action act = () => Create(Default(roleName: roleName), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage(message, because: "the caller must see what is wrong with the name");
		AssertNothingSaved();
	}

	[TestCase(DeletedId, null, "*no role with the UId*")]
	[TestCase(UserId, null, "*is a user, not a role*")]
	[TestCase(SalesId, "Partners", "*different audiences*")]
	[TestCase(SalesId, "All employees", "*different audiences*")]
	[TestCase(Employees, "Sales", "*different audiences*")]
	[Description("Refuses a UId that is no role, a user, or a role with another name than the entry says.")]
	public void Create_ShouldWriteNothing_WhenRoleIdIsWrong(string role, string roleName, string message) {
		// Act
		Action act = () => Create(Default(role, roleName), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage(message, because: "the entry does not name one existing role");
		AssertNothingSaved();
	}

	[Test]
	[Description("Resolves a role that has the same name as others when its UId is given.")]
	public void Create_ShouldAcceptAmbiguousName_WhenUIdIsGiven() {
		// Act
		Create(Default(TwinBId, "Twin"), BaseDefault);

		// Assert
		SavedValues("Role")[0].Should().Be(TwinBId, because: "the UId decides which of the two roles is meant");
	}

	[Test]
	[Description("Stores the entries in the order of the request: it is the priority of the roles.")]
	public void Create_ShouldKeepOrder_WhenStoredOrderDiffers() {
		// Arrange
		StubStoredPages($"[{Row(Guid.NewGuid().ToString(), BasePage, Employees)},{Row(Guid.NewGuid().ToString(), OtherPage, SalesId)}]");

		// Act
		Create(Default(roleName: "Deal managers"), Default(roleName: "Sales"), BaseDefault, Default(roleName: "Partners"));

		// Assert
		SavedValues("Role").Should().Equal([ManagersId, SalesId, Employees, PartnersId],
			because: "the first entry with a role of the user wins, so the order must not change");
	}

	[Test]
	[Description("Keeps the UId of the entries that stay, also when they move or get another page, and gives a new one to a new entry.")]
	public void Create_ShouldKeepRowUIds_WhenEntriesStay() {
		// Arrange
		const string baseRow = "20000000-0000-0000-0000-000000000001";
		const string salesDefaultRow = "20000000-0000-0000-0000-000000000002";
		const string salesAddRow = "20000000-0000-0000-0000-000000000003";
		StubStoredPages($"[{Row(baseRow, BasePage, Employees)},{Row(salesDefaultRow, BasePage, SalesId)},"
			+ $"{Row(salesAddRow, OtherPage, SalesId, isDefault: false, isAdd: true)}]");

		// Act
		Create(new RelatedPageSpec("Role page", IsAdd: true, RoleName: "Sales"), Default(roleName: "Sales"),
			Default(roleName: "Deal managers"), BaseDefault);

		// Assert
		string[] uIds = SavedValues("UId");
		new[] { uIds[0], uIds[1], uIds[3] }.Should().Equal([salesAddRow, salesDefaultRow, baseRow],
			because: "packages layer their changes to a row by its UId");
		Guid.Parse(uIds[2]).Should().NotBeEmpty(because: "a new entry needs a UId of its own");
		uIds.Should().OnlyHaveUniqueItems(because: "a UId identifies one row");
	}

	[Test]
	[Description("Does not repeat a UId that two stored rows share.")]
	public void Create_ShouldReplaceRepeatedRowUId_WhenStoredRowsShareIt() {
		// Arrange
		const string shared = "20000000-0000-0000-0000-000000000001";
		StubStoredPages($"[{Row(shared, OtherPage, SalesId)},{Row(shared, BasePage, Employees)}]");

		// Act
		Create(Default(roleName: "Sales"), BaseDefault);

		// Assert
		SavedValues("UId")[0].Should().Be(shared, because: "the first row keeps the UId");
		SavedValues("UId").Should().OnlyHaveUniqueItems(because: "two rows with one UId are one row for the platform");
	}

	[TestCase("Sales")]
	[TestCase("Partners")]
	[Description("Refuses a custom role on a version without the server class, although the feature row exists.")]
	public void Create_ShouldRejectRole_WhenVersionIsOlder(string roleName) {
		// Arrange
		_rowsBySchema["SysSchema"] = "[]";

		// Act
		Action act = () => Create(Default(roleName: roleName), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*unsupported audience*version does not choose pages by user role*",
			because: "a page of the role would never open on such a version");
		AssertNothingSaved();
	}

	private static IEnumerable<TestCaseData> DisabledToggles() {
		yield return new TestCaseData("Sales", "[]", "[]", "All employees").SetName("Toggle_NoFeatureRow");
		yield return new TestCaseData("Sales", null, "[]", "All employees").SetName("Toggle_DefaultOff");
		yield return new TestCaseData("Sales", null, States((Employees, 0), (ExternalUsers, 1)), "All employees")
			.SetName("Toggle_OnOnlyForExternalUsers");
		yield return new TestCaseData("Partners", null, States((Employees, 1)), "All external users")
			.SetName("Toggle_OnOnlyForEmployees");
		yield return new TestCaseData("Sales", null, States((SalesId, 1), (UserId, 1)), "All employees")
			.SetName("Toggle_OnOnlyForOneRoleAndUser");
		yield return new TestCaseData("Sales", null, States((Employees, 0), (SalesId, 1)), "All employees")
			.SetName("Toggle_OffForAudienceWinsOverRole");
		yield return new TestCaseData("Sales", """[{"Source":"DbFeatureProvider","State":true,"StateForCurrentUser":true}]""",
			States((Employees, 0)), "All employees").SetName("Toggle_OffForAudienceWinsOverDefault");
		yield return new TestCaseData("Sales", """[{"Source":"DbFeatureProvider","State":true,"StateForCurrentUser":true}]""",
			States((SalesId, 0)), "Sales").SetName("Toggle_OffForRoleWinsOverDefault");
		yield return new TestCaseData("Partners", null, States((ExternalUsers, 1), (PartnersId, 0)), "Partners")
			.SetName("Toggle_OffForRoleWinsOverAudience");
		yield return new TestCaseData("Sales", """[{"Source":"GlobalAppSettings","State":false,"StateForCurrentUser":false}]""",
			States((Employees, 1)), "All employees").SetName("Toggle_OffInSiteConfiguration");
	}

	[TestCaseSource(nameof(DisabledToggles))]
	[Description("Refuses a custom role when the toggle is not on for the whole audience of the role and names the audience.")]
	public void Create_ShouldRejectRole_WhenToggleIsOff(string roleName, string feature, string states, string audience) {
		// Arrange
		_rowsBySchema["AppFeature"] = feature ?? _rowsBySchema["AppFeature"];
		_rowsBySchema["AdminUnitFeatureState"] = states;

		// Act
		Action act = () => Create(Default(roleName: roleName), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage($"*unsupported audience*RelatedPagesByUserRole*off for '{audience}'*",
			because: "the message has to say for whom the feature must be turned on");
		AssertNothingSaved();
	}

	[Test]
	[Description("Names both audiences in one refusal when roles of employees and of external users are requested and the toggle is off for both.")]
	public void Create_ShouldNameBothAudiences_WhenToggleIsOffForBoth() {
		// Arrange
		_rowsBySchema["AdminUnitFeatureState"] = States((Employees, 0), (ExternalUsers, 0));

		// Act
		Action act = () => Create(Default(roleName: "Sales"), Default(roleName: "Partners"), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*off for 'All employees' and 'All external users'*",
			because: "the caller has to learn about both audiences from the first refusal");
		AssertNothingSaved();
	}

	[TestCase("""[{"Source":"DbFeatureProvider","State":true,"StateForCurrentUser":true}]""")]
	[TestCase("""[{"Source":"GlobalAppSettings","State":true,"StateForCurrentUser":true}]""")]
	[TestCase("""[{"Source":"GlobalAppSettings","State":false,"StateForCurrentUser":true}]""")]
	[Description("Accepts a custom role when the toggle is on by default or in the site configuration.")]
	public void Create_ShouldAcceptRole_WhenToggleIsOnForEverybody(string feature) {
		// Arrange
		_rowsBySchema["AppFeature"] = feature;
		_rowsBySchema["AdminUnitFeatureState"] = "[]";

		// Act
		Create(Default(roleName: "Sales"), Default(roleName: "Partners"), BaseDefault);

		// Assert
		SavedValues("Role").Should().Equal([SalesId, PartnersId, Employees], because: "the feature is on for every user");
	}

	[Test]
	[Description("Asks for the runtime schema, the toggle and its state per role by the names the platform uses.")]
	public void Create_ShouldQuerySupportByPlatformNames_WhenRoleIsCustom() {
		// Act
		Create(Default(roleName: "Sales"), BaseDefault);

		// Assert
		_queries["SysSchema"].Should().ContainAll(["\"columnPath\":\"Name\"", "\"RelatedPagesUserRoles\"",
			"\"columnPath\":\"ManagerName\"", "\"SourceCodeSchemaManager\""],
			because: "only the server class proves that the version supports pages by role");
		_queries["AppFeature"].Should().ContainAll(["\"columnPath\":\"Code\"", "\"RelatedPagesByUserRole\"",
			"\"Source\":", "\"State\":", "\"StateForCurrentUser\":"],
			because: "another feature or a missing column would give a wrong answer");
		_queries["AdminUnitFeatureState"].Should().ContainAll(["\"columnPath\":\"Feature.Code\"", "\"RelatedPagesByUserRole\"",
			"\"FeatureState\":", "\"SysAdminUnitId\":", "\"columnPath\":\"SysAdminUnit.Id\""],
			because: "without the filter the states of other features would count");
	}

	[Test]
	[Description("Quotes a role name from the request as one bounded line that cannot leave its quotes.")]
	public void Create_ShouldSanitizeRoleName_WhenNameIsUnknown() {
		// Act
		Action act = () => Create(Default(roleName: "No'body\nError: forged" + new string('x', 1000)), BaseDefault);

		// Assert
		string message = act.Should().Throw<ArgumentException>(because: "no role has the name").Which.Message;
		message.Should().NotContain("\n", because: "the value must not add lines to the output");
		message.Should().NotContain("No'body", because: "a quote would end the quoted value");
		message.Length.Should().BeLessThan(500, because: "the value is bounded");
	}

	[TestCase("SysAdminUnit")]
	[TestCase("SysSchema")]
	[TestCase("AppFeature")]
	[TestCase("AdminUnitFeatureState")]
	[Description("Writes nothing when the roles or the support cannot be read.")]
	public void Create_ShouldWriteNothing_WhenLookupFails(string schema) {
		// Arrange
		_rowsBySchema[schema] = null;

		// Act
		Action act = () => Create(Default(roleName: "Sales"), BaseDefault);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*no access*", because: "an unknown answer is not a yes");
		AssertNothingSaved();
	}

	[Test]
	[Description("Asks the environment nothing new when only the two standard audiences or no role are used.")]
	public void Create_ShouldNotQueryRolesOrSupport_WhenAudiencesAreStandard() {
		// Arrange
		_rowsBySchema["SysSchema"] = "[]";

		// Act
		Create(BaseDefault, Default(ExternalUsers), new RelatedPageSpec("Add", IsAdd: true));

		// Assert
		_queriedSchemas.Should().Equal(["SysPackage"], because: "the standard audiences work on every version as before");
		SavedValues("Role").Should().Equal([Employees, ExternalUsers, null], because: "their ids are known in advance");
	}

	[Test]
	[Description("Refuses a role in the mobile add-on before any remote call.")]
	public void Create_ShouldRejectRole_WhenAddonIsMobile() {
		// Act
		Action act = () => _service.Create(new RelatedPageAddonRequest("Custom", "UsrOrder",
			[Default(roleName: "Sales"), BaseDefault], null, RelatedPageSchemaType.Mobile));

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*unsupported audience*web related-page add-on*",
			because: "the mobile app offers no choice by role");
		_queriedSchemas.Should().BeEmpty(because: "nothing has to be read to refuse it");
	}

	[Test]
	[Description("Treats a role given by name in one entry and by UId in another as one audience.")]
	public void Create_ShouldRejectSecondDefault_WhenOneRoleIsGivenTwoWays() {
		// Act
		Action act = () => Create(Default(SalesId), Default(roleName: "Sales"), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*More than one default page*", because: "both entries are for one role");
		AssertNothingSaved();
	}

	[TestCase("Sales", false)]
	[TestCase("Partners", true)]
	[Description("Accepts a role with only an add page and warns when its users have no page to open a record.")]
	public void Create_ShouldWarn_WhenExternalRoleHasNoDefault(string roleName, bool warns) {
		// Act
		RelatedPageAddonResult result = Create(new RelatedPageSpec("Add", IsAdd: true, RoleName: roleName), BaseDefault);

		// Assert
		(result.Warning?.Contains($"'{roleName}'") ?? false).Should().Be(warns,
			because: "employees fall back to the page of all employees, external users do not");
	}

	[Test]
	[Description("Warns about an external role when the only page of all external users is for another record type.")]
	public void Create_ShouldWarn_WhenPortalDefaultIsForAnotherType() {
		// Act
		RelatedPageAddonResult result = _service.Create(new RelatedPageAddonRequest("Custom", "UsrOrder", [
			new RelatedPageSpec("Add", IsAdd: true, RoleName: "Partners"),
			Default(ExternalUsers) with { TypeColumnValue = TwinAId },
			BaseDefault
		], TwinBId));

		// Assert
		result.Warning.Should().Contain("'Partners'", because: "records of the other types have no page for the role");
	}

	[Test]
	[Description("Keeps a stored row of a deleted role without asking for support when no other custom role is used.")]
	public void Create_ShouldNotCheckSupport_WhenOnlyDeletedRoleIsUsed() {
		// Arrange
		_rowsBySchema["AdminUnitFeatureState"] = "[]";
		StubStoredPages($"[{Row("dd000000-0000-0000-0000-000000000001", OtherPage, DeletedId)}]");

		// Act
		Create(Default(DeletedId), BaseDefault);

		// Assert
		_queriedSchemas.Should().NotContain("SysSchema", because: "the row affects nobody and must not block the others");
	}

	[Test]
	[Description("Refuses the UId of a deleted role together with a role name, also when the add-on has a row for the role.")]
	public void Create_ShouldWriteNothing_WhenDeletedRoleHasName() {
		// Arrange
		StubStoredPages($"[{Row("dd000000-0000-0000-0000-000000000001", OtherPage, DeletedId)}]");

		// Act
		Action act = () => Create(Default(DeletedId, "Sales"), BaseDefault);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*no role with the UId*",
			because: "the entry names a role that exists, so ignoring the name would bind the page to nobody");
		AssertNothingSaved();
	}

	[Test]
	[Description("Names the external role by its UId in the warning when the entry has a blank role name.")]
	public void Create_ShouldWarnWithRoleId_WhenRoleNameIsBlank() {
		// Act
		RelatedPageAddonResult result = Create(
			new RelatedPageSpec("Add", IsAdd: true, Role: PartnersId, RoleName: ""), BaseDefault);

		// Assert
		result.Warning.Should().Contain($"'{PartnersId}'", because: "the warning has to say which role it is about");
	}

	[Test]
	[Description("Keeps a stored row of a deleted role when the toggle is on only for external users.")]
	public void Create_ShouldKeepDeletedRole_WhenToggleIsOnForExternalUsersOnly() {
		// Arrange
		_rowsBySchema["AdminUnitFeatureState"] = States((ExternalUsers, 1));
		StubStoredPages($"[{Row("dd000000-0000-0000-0000-000000000001", OtherPage, DeletedId)}]");

		// Act
		Create(Default(DeletedId), Default(roleName: "Partners"), BaseDefault);

		// Assert
		SavedValues("Role").Should().Equal([DeletedId, PartnersId, Employees],
			because: "nobody has the deleted role, so no toggle has to be on for it");
	}

	[Test]
	[Description("Get returns the names of any roles, in the stored order, with one request for all of them.")]
	public void Get_ShouldReturnRoleNames_WhenRolesAreCustom() {
		// Arrange
		StubStoredPages($"[{Row("1", OtherPage, PartnersId)},{Row("2", OtherPage, SalesId)},"
			+ $"{Row("3", OtherPage, SalesId, false, true)},{Row("4", BasePage, Employees)},{Row("5", OtherPage, DeletedId)}]");

		// Act
		RelatedPageAddonReadResult result = Get();

		// Assert
		result.Pages.Select(page => page.RoleName).Should().Equal(["Partners", "Sales", "Sales", "All employees", null],
			because: "every existing role has a name and the order is the priority");
		_queriedSchemas.Count(schema => schema == "SysAdminUnit").Should().Be(1, because: "one request reads all the names");
	}

	[Test]
	[Description("Get still returns the entries and the standard names when the roles cannot be read.")]
	public void Get_ShouldReturnRoleIds_WhenRoleLookupFails() {
		// Arrange
		_rowsBySchema["SysAdminUnit"] = null;
		StubStoredPages($"[{Row("1", OtherPage, SalesId)},{Row("2", BasePage, Employees)}]");

		// Act
		RelatedPageAddonReadResult result = Get();

		// Assert
		result.Pages.Select(page => page.RoleName).Should().Equal([null, "All employees"], because: "the names are best effort");
		result.Pages[0].Role.Should().Be(SalesId, because: "the UId is enough to send the entry back");
		_logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("no access")));
	}

	[Test]
	[Description("Create accepts the result of get and stores the same rows, also with a role that was deleted since.")]
	public void GetThenCreate_ShouldStoreSameRows_WhenResultIsSentBack() {
		// Arrange
		string stored = $"[{Row("20000000-0000-0000-0000-000000000001", OtherPage, TwinAId)},"
			+ $"{Row("20000000-0000-0000-0000-000000000002", OtherPage, DeletedId)},"
			+ $"{Row("20000000-0000-0000-0000-000000000003", OtherPage, PartnersId, false, true)},"
			+ $"{Row("20000000-0000-0000-0000-000000000004", BasePage, Employees)}]";
		StubStoredPages(stored);

		// Act
		RelatedPageAddonResult result = Create(Get().Pages.Select(page => new RelatedPageSpec(page.PageSchemaName,
			page.IsDefault, page.IsAdd, page.IsSspDefault, page.Role, page.TypeColumnValue, page.RoleName,
			page.PageSchemaUId)).ToArray());

		// Assert
		JsonNode.DeepEquals(JsonNode.Parse(_saved.MetaData)!["Pages"], JsonNode.Parse(stored)).Should().BeTrue(
			because: "sending the result back without changes must change nothing");
		result.Warning.Should().Contain(DeletedId, because: "the caller should know that nobody gets this page");
	}
}
