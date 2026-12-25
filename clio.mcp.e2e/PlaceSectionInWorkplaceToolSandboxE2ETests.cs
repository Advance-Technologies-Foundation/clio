using System.Text.Json;
using System.Text.RegularExpressions;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end proof on a disposable sandbox that place-section-in-workplace moves a new app out of
/// <c>My applications</c> into a new workplace with a complete binding and a role grant, that a second identical
/// call changes nothing, and that mode=none only reports.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("place-section-in-workplace")]
[NonParallelizable]
public sealed class PlaceSectionInWorkplaceToolSandboxE2ETests : McpContractFixtureBase {

	private const string ToolName = PlaceSectionInWorkplaceTool.ToolName;
	private const string GrantedRole = "System administrators";
	private const string EmptyGuid = "00000000-0000-0000-0000-000000000000";
	private const string SeededPortalTypeId = "111c7ff1-8224-45b0-a24e-fcc983fc0c70";
	private string _environmentName = null!;
	private McpE2ESettings _settings = null!;

	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		if (!settings.AllowDestructiveMcpTests || string.IsNullOrWhiteSpace(settings.Sandbox.EnvironmentName)) {
			Assert.Ignore("Configure an explicitly disposable sandbox and AllowDestructiveMcpTests=true.");
		}
		_environmentName = settings.Sandbox.EnvironmentName!;
		_settings = settings;
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("place-section-in-workplace moves a new app into a new workplace, binds it, and converges")]
	[Description("Creates an app (create-app places it in My applications), moves its section into a new uniquely named workplace with a role grant, verifies the live rows (the section is gone from My applications, Type and LoaderId are filled) and the shipped workplace binding columns, then verifies that a re-run changes nothing and that mode=none reports the same location.")]
	public async Task PlaceSectionInWorkplace_Should_Move_New_App_Bind_Grant_And_Converge() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationContextResponseEnvelope app = await CreateAppAsync(context, suffix);
		string workplaceName = "ClioE2E Workplace " + suffix;

		// Act
		PlaceSectionInWorkplaceResponse first = await PlaceAsync(context, app, workplaceName, "new");
		PlaceSectionInWorkplaceResponse second = await PlaceAsync(context, app, workplaceName, "new");
		PlaceSectionInWorkplaceResponse report = await PlaceAsync(context, app, null, "none");
		string bindingText = await ReadBindingAsync(context, app.PackageName!, first.Workplace?.BindingName);
		JsonElement liveWorkplace = await ODataAsync(context,
			$"odata/SysWorkplace({first.Workplace?.Id})?$select=TypeId,LoaderId,SysApplicationClientTypeId");
		JsonElement livePlacements = await ODataAsync(context,
			$"odata/SysModuleInWorkplace?$select=Id,SysWorkplaceId&$filter=SysModule/Id%20eq%20{first.Section?.SectionId}");

		// Assert
		AllureApi.Step("Assert the first call created the workplace, moved the section and granted the role", () => {
			first.Success.Should().BeTrue(because: first.Error ?? "the placement succeeds");
			first.Workplace!.Created.Should().BeTrue(because: "the workplace name is unique to this run");
			(first.Warnings ?? []).Should().NotContain(warning => warning.Contains("could not be verified"),
				because: "System administrators is bound in CrtBase, which every app package reaches");
			first.Section!.Action.Should().Be("moved", because: "create-app put the section in My applications");
			first.Roles!.Single().Action.Should().Be("granted", because: "the new workplace had no grant");
			first.SectionWorkplaces!.Select(location => location.Id).Should().Equal([first.Workplace.Id],
				because: "after a move the section is only in the target");
			first.NextStep.Should().Contain("log out", because: "navigation lists are cached per session");
		});
		AllureApi.Step("Assert the live rows", () => {
			liveWorkplace.GetProperty("TypeId").GetString().Should().NotBe(EmptyGuid,
				because: "the platform fills Type on the DataService insert");
			liveWorkplace.GetProperty("LoaderId").GetString().Should().NotBe(EmptyGuid,
				because: "the platform fills LoaderId on the DataService insert");
			livePlacements.GetProperty("value").EnumerateArray()
				.Select(row => row.GetProperty("SysWorkplaceId").GetString())
				.Should().Equal([first.Workplace!.Id.ToString()],
					because: "the one placement row now belongs to the target workplace");
		});
		AllureApi.Step("Assert the workplace binding ships the full column set", () => {
			// Compare exact column names: a substring check passes "Type" through "SysApplicationClientType".
			Match columnsLine = Regex.Match(bindingText, @"columns \(\d+\): ([^""\r\n]*)");
			columnsLine.Success.Should().BeTrue(because: "read-data-binding-db reports the bound columns");
			string[] columns = columnsLine.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);
			columns.Should().Contain(["LoaderId", "Type", "SysApplicationClientType", "Position", "Name"],
				because: "an install supplies no default for any of these columns");
		});
		AllureApi.Step("Assert the second call changed nothing", () => {
			second.Success.Should().BeTrue(because: second.Error ?? "a re-run with mode=new finds its own workplace");
			second.Workplace!.Id.Should().Be(first.Workplace!.Id, because: "the same workplace is reused");
			second.Workplace.Created.Should().BeFalse(because: "nothing new is created");
			second.Section!.Action.Should().Be("already-present", because: "the placement exists");
			second.Section.PlacementId.Should().Be(first.Section!.PlacementId, because: "no duplicate placement");
			second.Roles!.Single().Action.Should().Be("already-granted", because: "the grant exists");
		});
		AllureApi.Step("Assert mode=none only reports", () => {
			report.Success.Should().BeTrue(because: report.Error ?? "mode=none needs no workplace name");
			report.Workplace.Should().BeNull(because: "mode=none targets no workplace");
			report.SectionWorkplaces!.Select(location => location.Id).Should().Equal([first.Workplace!.Id],
				because: "the report names where the section is");
		});
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("place-section-in-workplace uses a workplace another package ships without binding it")]
	[Description("Creates an app and moves its section into a product workplace that another package ships. Verifies the call succeeds, does not bind the workplace row into the app package (no workplace binding-name, a warning names the owning package), and that the app package's placement binding saves and ships the moved row.")]
	public async Task PlaceSectionInWorkplace_Should_Use_But_Not_Bind_Another_Packages_Workplace() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string? productWorkplace = await FindProductWorkplaceAsync(context);
		if (productWorkplace is null) {
			Assert.Ignore("The sandbox has none of the product workplaces this test uses.");
		}
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationContextResponseEnvelope app = await CreateAppAsync(context, suffix);

		// Act
		PlaceSectionInWorkplaceResponse placed = await PlaceAsync(context, app, productWorkplace, "existing");
		if (placed.Success && placed.Workplace?.BindingName is not null) {
			Assert.Inconclusive($"No package ships workplace '{productWorkplace}' on this sandbox.");
		}
		string placementBinding = await ReadBindingAsync(context, app.PackageName!, placed.Section?.BindingName);

		// Assert
		placed.Success.Should().BeTrue(because: placed.Error ?? "a product workplace can hold an app's section");
		placed.Workplace!.Created.Should().BeFalse(because: "the product workplace is reused");
		placed.Warnings.Should().Contain(warning => warning.Contains("used but not bound"),
			because: "the caller learns that the app package depends on the workplace's owner");
		placed.Section!.Action.Should().Be("moved", because: "create-app put the section in My applications");
		placementBinding.Should().Contain(placed.Section.PlacementId.ToString(),
			because: "the placement binding saves and ships the moved row although the workplace is not in the package");
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("place-section-in-workplace creates a Portal workplace and refuses to retype a General one")]
	[Description("Creates an app, places its section in a new workplace with workplace-type=portal, verifies the live Type is Portal and the binding carries Type, LoaderId and SysApplicationClientType; then calls mode=existing with workplace-type=portal on a General workplace and verifies the call is refused before any write and the workplace keeps its General type.")]
	public async Task PlaceSectionInWorkplace_Should_Create_Portal_Workplace_And_Refuse_To_Retype() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationContextResponseEnvelope app = await CreateAppAsync(context, suffix);
		string portalName = "ClioE2E Portal " + suffix;
		string generalName = "ClioE2E General " + suffix;
		PlaceSectionInWorkplaceResponse general = await PlaceAsync(context, app, generalName, "new",
			removeFromMyApplications: false);

		string portalTypeId = await ResolvePortalTypeIdAsync(context);

		// Act
		PlaceSectionInWorkplaceResponse portal = await PlaceAsync(context, app, portalName, "new", "portal");
		string generalTypeBefore = (await ODataAsync(context,
			$"odata/SysWorkplace({general.Workplace?.Id})?$select=TypeId")).GetProperty("TypeId").GetString()!;
		PlaceSectionInWorkplaceResponse retype = await PlaceAsync(context, app, generalName, "existing", "portal");
		string bindingText = await ReadBindingAsync(context, app.PackageName!, portal.Workplace?.BindingName);
		JsonElement livePortal = await ODataAsync(context,
			$"odata/SysWorkplace({portal.Workplace?.Id})?$select=TypeId,LoaderId,SysApplicationClientTypeId");
		JsonElement liveGeneral = await ODataAsync(context,
			$"odata/SysWorkplace({general.Workplace?.Id})?$select=TypeId");

		// Assert
		AllureApi.Step("Assert the portal workplace was created with the Portal type", () => {
			general.Success.Should().BeTrue(because: general.Error ?? "the General workplace is the test's precondition");
			general.Workplace!.Type.Should().Be("general", because: "without workplace-type the platform default is kept");
			portal.Success.Should().BeTrue(because: portal.Error ?? "a portal workplace can be created");
			portal.Workplace!.Type.Should().Be("portal", because: "the result reports the type read back");
			livePortal.GetProperty("TypeId").GetString().Should().Be(portalTypeId,
				because: "the type is set on the live insert");
			livePortal.GetProperty("LoaderId").GetString().Should().NotBe(EmptyGuid,
				because: "the platform still fills LoaderId when Type is passed");
		});
		AllureApi.Step("Assert the portal workplace binding ships Type, LoaderId and the client type", () => {
			Match columnsLine = Regex.Match(bindingText, @"columns \(\d+\): ([^""\r\n]*)");
			columnsLine.Success.Should().BeTrue(because: "read-data-binding-db reports the bound columns");
			string[] columns = columnsLine.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);
			columns.Should().Contain(["LoaderId", "Type", "SysApplicationClientType"],
				because: "an install creates the workplace from these columns only");
			bindingText.Should().Contain(portalTypeId, because: "the binding ships the Portal type, not General");
		});
		AllureApi.Step("Assert a General workplace is not retyped", () => {
			retype.Success.Should().BeFalse(because: "the existing workplace is not of the requested type");
			retype.WritesStarted.Should().BeNull(because: "the type is checked before the first write");
			retype.Error.Should().Contain("type general, not portal", because: "the error names the current type");
			liveGeneral.GetProperty("TypeId").GetString().Should().Be(generalTypeBefore,
				because: "the tool never changes the type of an existing workplace");
		});
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("place-section-in-workplace drops the package's My applications bindings when it leaves My applications")]
	[Description("Creates an app (create-app binds the My applications workplace and its grant into the app package), moves its only section into a new workplace with remove-from-my-applications, and verifies that source-bindings reports the workplace binding dropped, that the binding is gone from the package, and that the My applications workplace and its grants stay on the environment (APD-20804).")]
	public async Task PlaceSectionInWorkplace_Should_Drop_My_Applications_Bindings_When_The_Package_Leaves_It() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationContextResponseEnvelope app = await CreateAppAsync(context, suffix);
		IReadOnlyList<string> bindingsBefore = await ListPackageBindingsAsync(context, app.PackageName!, "SysWorkplace_");
		if (!bindingsBefore.Contains(WorkplacePlacementService.MyApplicationsBindingName)) {
			Assert.Inconclusive("create-app on this sandbox does not bind My applications into the app package.");
		}
		string myApplicationsId = await FindMyApplicationsIdAsync(context);
		int grantsBefore = await CountMyApplicationsGrantsAsync(context, myApplicationsId);

		// Act
		PlaceSectionInWorkplaceResponse placed = await PlaceAsync(context, app, "ClioE2E Leave " + suffix, "new");
		IReadOnlyList<string> bindingsAfter = await ListPackageBindingsAsync(context, app.PackageName!, "Sys");
		JsonElement workplaceAfter = await ODataAsync(context, $"odata/SysWorkplace({myApplicationsId})?$select=Id");
		int grantsAfter = await CountMyApplicationsGrantsAsync(context, myApplicationsId);

		// Assert
		AllureApi.Step("Assert the answer reports the dropped bindings", () => {
			placed.Success.Should().BeTrue(because: placed.Error ?? "the move succeeds");
			placed.Section!.Action.Should().Be("moved", because: "create-app put the section in My applications");
			placed.SourceBindings.Should().NotBeNullOrEmpty(because: "the package shipped a binding to My applications");
			placed.SourceBindings!.Should().Contain(binding =>
				binding.BindingName == WorkplacePlacementService.MyApplicationsBindingName
				&& binding.Schema == "SysWorkplace"
				&& binding.Action == WorkplacePlacementService.SourceBindingDropped
				&& !string.IsNullOrWhiteSpace(binding.Reason),
				because: "the package places no section in My applications any more");
			placed.SourceBindings.Should().OnlyContain(
				binding => binding.Action == WorkplacePlacementService.SourceBindingDropped,
				because: "the package's only section left My applications, so nothing keeps a binding");
		});
		AllureApi.Step("Assert the bindings left the package and the rows stayed", () => {
			bindingsAfter.Should().NotContain(placed.SourceBindings!.Select(binding => binding.BindingName),
				because: "every dropped binding is gone from the package");
			workplaceAfter.GetProperty("Id").GetString().Should().Be(myApplicationsId,
				because: "only the binding left the package; the shared workplace stays");
			grantsAfter.Should().Be(grantsBefore, because: "the grants on My applications stay on the environment");
		});
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("place-section-in-workplace keeps the My applications bindings while another section of the package stays there")]
	[Description("Creates an app with a second section in My applications, moves the first section into a new workplace with remove-from-my-applications, and verifies that every My applications binding is reported kept with a reason and is still in the package (APD-20804).")]
	public async Task PlaceSectionInWorkplace_Should_Keep_My_Applications_Bindings_While_Another_Section_Stays() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationContextResponseEnvelope app = await CreateAppAsync(context, suffix);
		string secondCode = await CreateSecondSectionAsync(context, app, suffix);
		string myApplicationsId = await FindMyApplicationsIdAsync(context);
		JsonElement secondPlacements = await ODataAsync(context,
			$"odata/SysModuleInWorkplace?$select=Id&$filter=SysModule/Code%20eq%20'{secondCode}'%20and%20SysWorkplace/Id%20eq%20{myApplicationsId}");
		string? secondPlacementId = secondPlacements.GetProperty("value").EnumerateArray()
			.Select(row => row.GetProperty("Id").GetString()).FirstOrDefault();
		if (secondPlacementId is null || !await PackageShipsRowAsync(context, app.PackageName!, secondPlacementId)) {
			Assert.Inconclusive("create-app-section on this sandbox does not place and bind the section in My applications.");
		}
		IReadOnlyList<string> bindingsBefore = await ListPackageBindingsAsync(context, app.PackageName!, "SysWorkplace_");

		// Act
		PlaceSectionInWorkplaceResponse placed = await PlaceAsync(context, app, "ClioE2E Keep " + suffix, "new");
		IReadOnlyList<string> bindingsAfter = await ListPackageBindingsAsync(context, app.PackageName!, "SysWorkplace_");

		// Assert
		placed.Success.Should().BeTrue(because: placed.Error ?? "the move succeeds");
		placed.SourceBindings.Should().NotBeNullOrEmpty(because: "the package ships a binding to My applications");
		placed.SourceBindings!.Should().OnlyContain(binding =>
			binding.Action == WorkplacePlacementService.SourceBindingKept && binding.Reason.Contains(secondPlacementId!),
			because: "the second section still sits in My applications, and the reason names its placement");
		bindingsAfter.Should().Contain(bindingsBefore,
			because: "no workplace binding leaves the package (the new workplace only adds its own)");
	}

	private async Task<string> CreateSecondSectionAsync(ArrangeContext context, ApplicationContextResponseEnvelope app,
		string suffix) {
		// CallDestructiveAsync already puts these arguments under the target tool's `args`.
		CallToolResult callResult = await TransientPlatformConditionRetryGate.InvokeWithRetryAsync(
			attemptToken => context.Session.CallDestructiveAsync(
				ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
				new Dictionary<string, object?> {
					["environment-name"] = _environmentName,
					["application-code"] = app.ApplicationCode,
					["caption"] = $"Second {suffix}"
				},
				attemptToken),
			reauthenticateAsync: null,
			context.CancellationTokenSource.Token);
		ApplicationSectionContextResponseEnvelope section = ApplicationResultParser.ExtractSectionCreate(callResult);
		section.Success.Should().BeTrue(because: section.Error ?? "the test needs a second section");
		return section.Section!.Code;
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("place-section-in-workplace refuses a live-only role before any write")]
	[Description("Creates an app and a functional role that no package binds, then places the section in a new workplace with that role and System administrators. Verifies the call is refused before any write with one refusal that names the live-only role and the step that binds it, and creates no workplace.")]
	public async Task PlaceSectionInWorkplace_Should_Refuse_A_Live_Only_Role_Before_Any_Write() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationContextResponseEnvelope app = await CreateAppAsync(context, suffix);
		string workplaceName = "ClioE2E Refused " + suffix;
		string roleName = "ClioE2E live-only role " + suffix;
		Guid roleId = Guid.NewGuid();
		bool roleCreated = false;
		try {
			roleCreated = true;
			await ManageRoleAsync(context, new() {
				["action"] = "create", ["id"] = roleId, ["name"] = roleName, ["type"] = 6,
				["parent-id"] = AllEmployeesId
			});

			// Act
			PlaceSectionInWorkplaceResponse refused = await PlaceAsync(context, app, workplaceName, "new",
				roles: [GrantedRole, roleName]);
			JsonElement workplaces = await ODataAsync(context,
				$"odata/SysWorkplace?$select=Id&$filter=Name%20eq%20'{Uri.EscapeDataString(workplaceName)}'");

			// Assert
			AllureApi.Step("Assert the call is refused before any write", () => {
				refused.Success.Should().BeFalse(because: "no package binds the functional role");
				refused.WritesStarted.Should().BeNull(because: "bindability is checked before the first write");
				refused.Error.Should().Contain("Nothing was changed").And.Contain(roleName)
					.And.Contain("create-data-binding-db",
						because: "the package-carries-role check refuses the live-only role first and names the step that binds it");
				refused.Error.Should().NotContain("bound in no package",
					because: "a role in no package gets one refusal, not a second one from the reach check");
				refused.Error.Should().NotContain($"'{GrantedRole}'", because: "System administrators is bindable");
				workplaces.GetProperty("value").GetArrayLength().Should().Be(0,
					because: "a refusal before any write creates no workplace");
			});
		}
		finally {
			if (roleCreated) {
				await ManageRoleAsync(context, new() { ["action"] = "delete", ["id"] = roleId }, requireSuccess: false);
			}
		}
	}

	private const string AllEmployeesId = "a29a3ba5-4b0d-de11-9a51-005056c00008";

	private async Task ManageRoleAsync(ArrangeContext context, Dictionary<string, object?> args,
		bool requireSuccess = true) {
		args["environment-name"] = _environmentName;
		CallToolResult call = await context.Session.CallToolAsync(ManageRoleTool.ToolName,
			new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
		if (requireSuccess) {
			call.IsError.Should().NotBeTrue(because: "the role payload must bind");
			McpCommandExecutionParser.Extract(call).ExitCode.Should().Be(0,
				because: $"manage-role/{args["action"]} prepares the test's role");
		}
	}

	private async Task<string> FindMyApplicationsIdAsync(ArrangeContext context) {
		JsonElement workplaces = await ODataAsync(context,
			$"odata/SysWorkplace?$select=Id&$filter=Name%20eq%20'{Uri.EscapeDataString(WorkplacePlacementService.MyApplicationsWorkplaceName)}'%20and%20SysApplicationClientType/Name%20eq%20'Web'");
		return workplaces.GetProperty("value").EnumerateArray().Single().GetProperty("Id").GetString()!;
	}

	private async Task<int> CountMyApplicationsGrantsAsync(ArrangeContext context, string myApplicationsId) {
		JsonElement grants = await ODataAsync(context,
			$"odata/SysAdminUnitInWorkplace?$select=Id&$filter=SysWorkplace/Id%20eq%20{myApplicationsId}");
		return grants.GetProperty("value").GetArrayLength();
	}

	/// <summary>The names of the package's data bindings that start with <paramref name="prefix"/>.</summary>
	private async Task<IReadOnlyList<string>> ListPackageBindingsAsync(ArrangeContext context, string packageName,
		string prefix) {
		JsonElement bindings = await ODataAsync(context,
			$"odata/SysPackageSchemaData?$select=Name&$filter=SysPackage/Name%20eq%20'{packageName}'%20and%20startswith(Name,'{prefix}')");
		return bindings.GetProperty("value").EnumerateArray()
			.Select(row => row.GetProperty("Name").GetString() ?? string.Empty)
			.Order(StringComparer.Ordinal)
			.ToList();
	}

	private async Task<bool> PackageShipsRowAsync(ArrangeContext context, string packageName, string rowId) {
		foreach (string bindingName in await ListPackageBindingsAsync(context, packageName, "SysModuleInWorkplace_")) {
			if ((await ReadBindingAsync(context, packageName, bindingName)).Contains(rowId, StringComparison.OrdinalIgnoreCase)) {
				return true;
			}
		}
		return false;
	}

	private async Task<string?> FindProductWorkplaceAsync(ArrangeContext context) {
		JsonElement workplaces = await ODataAsync(context,
			"odata/SysWorkplace?$select=Name&$filter=SysApplicationClientType/Name%20eq%20'Web'");
		HashSet<string> names = workplaces.GetProperty("value").EnumerateArray()
			.Select(row => row.GetProperty("Name").GetString() ?? string.Empty)
			.ToHashSet(StringComparer.Ordinal);
		return new[] { "Studio", "Sales", "Service", "CRM", "Order and Contract" }.FirstOrDefault(names.Contains);
	}

	private async Task<ApplicationContextResponseEnvelope> CreateAppAsync(ArrangeContext context, string suffix) {
		// A create-app earlier in the run can leave the global OData rebuild running, and create-app refuses to
		// start until it ends.
		CallToolResult callResult = await TransientPlatformConditionRetryGate.InvokeWithRetryAsync(
			attemptToken => context.Session.CallDestructiveAsync(
				ApplicationCreateTool.ApplicationCreateToolName,
				new Dictionary<string, object?> {
					["environment-name"] = _environmentName,
					["name"] = $"Workplace e2e {suffix}",
					["code"] = $"WpE2E{suffix}",
					["template-code"] = "AppFreedomUI",
					["with-mobile-pages"] = false
				},
				attemptToken),
			reauthenticateAsync: null,
			context.CancellationTokenSource.Token);
		ApplicationContextResponseEnvelope app = ApplicationResultParser.ExtractInfo(callResult);
		app.Success.Should().BeTrue(because: app.Error ?? "the test needs its own app in My applications");
		return app;
	}

	private async Task<PlaceSectionInWorkplaceResponse> PlaceAsync(ArrangeContext context,
		ApplicationContextResponseEnvelope app, string? workplaceName, string mode, string? workplaceType = null,
		bool? removeFromMyApplications = null, string[]? roles = null) {
		CallToolResult callResult = await context.Session.CallDestructiveAsync(ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = _environmentName,
				["package-name"] = app.PackageName,
				["section-code"] = app.ApplicationCode,
				["workplace-name"] = workplaceName,
				["roles"] = mode == "none" ? null : roles ?? [GrantedRole],
				["mode"] = mode,
				["workplace-type"] = workplaceType,
				["remove-from-my-applications"] = removeFromMyApplications
			},
			context.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: "the tool returns a structured result");
		return EntitySchemaStructuredResultParser.Extract<PlaceSectionInWorkplaceResponse>(callResult);
	}

	private async Task<string> ReadBindingAsync(ArrangeContext context, string packageName, string? bindingName) {
		CallToolResult callResult = await context.Session.CallDestructiveAsync(
			ReadDataBindingDbTool.ReadDataBindingDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = _environmentName,
				["package-name"] = packageName,
				["binding-name"] = bindingName
			},
			context.CancellationTokenSource.Token);
		return string.Join("\n", callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));
	}

	/// <summary>
	/// The Portal type the tool resolves: the platform-seeded id when the stand has it, otherwise the only
	/// SysWorkplaceType row with Code 1.
	/// </summary>
	private async Task<string> ResolvePortalTypeIdAsync(ArrangeContext context) {
		JsonElement types = await ODataAsync(context, "odata/SysWorkplaceType?$select=Id&$filter=Code%20eq%201");
		List<string> ids = types.GetProperty("value").EnumerateArray()
			.Select(row => row.GetProperty("Id").GetString() ?? string.Empty)
			.ToList();
		if (ids.Contains(SeededPortalTypeId, StringComparer.OrdinalIgnoreCase)) {
			return SeededPortalTypeId;
		}
		ids.Should().ContainSingle(because: "the stand needs exactly one Portal workplace type for this test");
		return ids[0];
	}

	private async Task<JsonElement> ODataAsync(ArrangeContext context, string servicePath) {
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(_settings,
			["call-service", "--method", "GET", "-e", _environmentName, "--service-path", servicePath],
			cancellationToken: context.CancellationTokenSource.Token);
		result.ExitCode.Should().Be(0, because: result.StandardError);
		string output = result.StandardOutput;
		return JsonDocument.Parse(output[output.IndexOf('{')..]).RootElement.Clone();
	}
}
