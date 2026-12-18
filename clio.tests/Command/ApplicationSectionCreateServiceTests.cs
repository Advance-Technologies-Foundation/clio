using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.Common.Responses;
using Clio.UserEnvironment;
using Creatio.Client;
using Creatio.Client.Dto;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ApplicationSectionCreateServiceTests {
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
	private ISettingsRepository _settingsRepository = null!;
	private IApplicationClientFactory _applicationClientFactory = null!;
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Structure", "NUnit1032:An IDisposable field/property should be Disposed in a TearDown method",
		Justification = "The system under test owns and disposes the factory-returned substitute.")]
	private IOwnedApplicationClient _applicationClient = null!;
	private IServiceUrlBuilder _serviceUrlBuilder = null!;
	private IApplicationInfoService _applicationInfoService = null!;
	private INavigationCacheResetter _navigationCacheResetter = null!;
	private ISysSettingsManager _sysSettingsManager = null!;
	private EnvironmentSettings _environmentSettings = null!;
	private ApplicationSectionCreateService _sut = null!;
	private ILogger _logger = null!;
	private ICaptionCultureResolver _captionCultureResolver = null!;
	private IAppTargetPackageResolver _appTargetPackageResolver = null!;

	[SetUp]
	public void SetUp() {
		// Arrange
		_settingsRepository = Substitute.For<ISettingsRepository>();
		_applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		_applicationClient = Substitute.For<IOwnedApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_applicationInfoService = Substitute.For<IApplicationInfoService>();
		_navigationCacheResetter = NavigationCacheResetterSubstitute.Succeeding();
		_logger = new NullLogger();
		_environmentSettings = new EnvironmentSettings {
			Uri = "https://example.invalid",
			Login = "Supervisor",
			Password = "Supervisor",
			IsNetCore = true
		};
		_settingsRepository.FindEnvironment("sandbox").Returns(_environmentSettings);
		_applicationClientFactory.CreateEnvironmentClient(_environmentSettings).Returns(_applicationClient);
		_serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => $"https://example.invalid/{callInfo.ArgAt<string>(0)}");
		IServiceUrlBuilderFactory serviceUrlBuilderFactory = Substitute.For<IServiceUrlBuilderFactory>();
		serviceUrlBuilderFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_serviceUrlBuilder);
		_sysSettingsManager = Substitute.For<ISysSettingsManager>();
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Usr");
		_captionCultureResolver = Substitute.For<ICaptionCultureResolver>();
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string>())
			.Returns("en-US");
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentSettings>(), Arg.Any<string>())
			.Returns("en-US");
		_appTargetPackageResolver = Substitute.For<IAppTargetPackageResolver>();
		ConfigureDefaultPackageCollaborators();
		_sut = CreateSutWithResolver(_captionCultureResolver);
	}

	// ENG-107381: the service resolves the app identity through FindApplicationId, predicts the target package
	// through IAppTargetPackageResolver, loads the package-scoped GetApplicationInfo overloads, and reads the
	// landing package from the SysModuleEntity_<Code> binding. The defaults below keep every pre-existing test on
	// its original stubs: the scoped overloads forward to the unscoped stub the test arranged.
	private void ConfigureDefaultPackageCollaborators() {
		_applicationInfoService.FindApplicationId(Arg.Any<string>(), Arg.Any<string>())
			.Returns(callInfo => new InstalledAppSummary("app-id", callInfo.ArgAt<string>(1), "Orders App", "8.3.0"));
		_applicationInfoService.FindApplicationId(Arg.Any<EnvironmentSettings>(), Arg.Any<string>())
			.Returns(callInfo => new InstalledAppSummary("app-id", callInfo.ArgAt<string>(1), "Orders App", "8.3.0"));
		_applicationInfoService.GetApplicationInfo(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
				Arg.Any<AppPackageReference>())
			.Returns(callInfo => _applicationInfoService.GetApplicationInfo(
				callInfo.ArgAt<string>(0), callInfo.ArgAt<string?>(1), callInfo.ArgAt<string?>(2)));
		_applicationInfoService.GetApplicationInfo(Arg.Any<EnvironmentSettings>(), Arg.Any<string?>(),
				Arg.Any<string?>(), Arg.Any<AppPackageReference>())
			.Returns(callInfo => _applicationInfoService.GetApplicationInfo(
				callInfo.ArgAt<EnvironmentSettings>(0), callInfo.ArgAt<string?>(1), callInfo.ArgAt<string?>(2)));
		_appTargetPackageResolver.Predict(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<ISysSettingsManager>(), Arg.Any<string>())
			.Returns(new AppTargetPackagePrediction(AppTargetPackageKind.Primary, "pkg-uid", "UsrOrdersApp", []));
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns(new AppPackageReference("pkg-uid", "UsrOrdersApp"));
	}

	[TearDown]
	public void TearDown() {
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, null);
	}

	[Test]
	[Description("Creates a new-object section with web-only pages and returns structured readback data including the created pages diff.")]
	public void CreateSection_Should_Create_New_Object_Section_With_Web_Pages_Only() {
		// Arrange
		string? insertBody = null;
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid",
			"UsrOrdersApp",
			[],
			[
				new PageListItem {
					SchemaName = "UsrOrdersApp_Main",
					UId = "page-old",
					PackageName = "UsrOrdersApp",
					ParentSchemaName = "BasePage"
				}
			],
			"app-id",
			"Orders App",
			"UsrOrdersApp",
			"8.3.0");
		ApplicationEntityInfoResult entity = new(
			"entity-uid",
			"UsrOrders",
			"Orders",
			[]);
		ApplicationInfoResult afterInfo = new(
			"pkg-uid",
			"UsrOrdersApp",
			[entity],
			[
				new PageListItem {
					SchemaName = "UsrOrdersApp_Main",
					UId = "page-old",
					PackageName = "UsrOrdersApp",
					ParentSchemaName = "BasePage"
				},
				new PageListItem {
					SchemaName = "UsrOrders_FormPage",
					UId = "page-new",
					PackageName = "UsrOrdersApp",
					ParentSchemaName = "BasePageV2"
				}
			],
			"app-id",
			"Orders App",
			"UsrOrdersApp",
			"8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"ClientTypeId\"", StringComparison.Ordinal) &&
				body.Contains("\"LogoId\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				!body.Contains("\"EntitySchemaName\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns(callInfo => {
				insertBody = callInfo.ArgAt<string>(1);
				return """{"success":true}""";
			});
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"{\"en-US\":\"Orders\"}","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":"195785B4-F55A-4E72-ACE3-6480B54C8FA5"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders",
				Description: "Order workspace",
				EntitySchemaName: null,
				WithMobilePages: false));

		// Assert
		result.PackageName.Should().Be("UsrOrdersApp",
			because: "the create result should preserve the target application's primary package");
		result.Section.Code.Should().Be("UsrOrders",
			because: "the section code should be generated from the caption");
		result.Section.EntitySchemaName.Should().Be("UsrOrders",
			because: "the section readback should expose the created entity schema name");
		result.Section.ClientTypeId.Should().Be("195785B4-F55A-4E72-ACE3-6480B54C8FA5",
			because: "web-only section creation should set the explicit web client type");
		result.Entity.Should().Be(entity,
			because: "the create result should include the created entity metadata from the refreshed app context");
		result.Pages.Should().ContainSingle(
			because: "the create result should return only the pages introduced by the section flow");
		result.Pages[0].SchemaName.Should().Be("UsrOrders_FormPage",
			because: "the page diff should surface the created section pages");
		insertBody.Should().NotBeNullOrWhiteSpace(
			because: "the section create flow should send an insert payload for the new section");
		insertBody.Should().Contain("\"value\":\"Orders\"",
			because: "the section caption should be inserted as plain text so the UI header is rendered correctly");
		insertBody.Should().NotContain("{\\u0022en-US\\u0022:\\u0022Orders\\u0022",
			because: "the section caption must not be serialized as a JSON string literal");
		result.Section.IconBackground.Should().MatchRegex("^#[0-9A-Fa-f]{6}$",
			because: "the create flow should set a valid hex color on the section via explicit UpdateQuery");
	}

	[Test]
	[Description("Emits fine-grained stage markers in execution order on the successful section-create path when a reportStage callback is supplied.")]
	public void CreateSection_Should_Report_Stage_Markers_In_Order_When_Callback_Provided() {
		// Arrange
		List<string> markers = [];
		SetUpSuccessfulCreateWithReadbackCapture();

		// Act
		_ = _sut.CreateSection("sandbox", CreateReuseEntityRequest(), reportStage: markers.Add);

		// Assert
		markers.Should().ContainInOrder(
			["loading application info", "creating section", "loading created section"],
			because: "the happy path must emit each stage marker in execution order (load info, insert, readback)");
	}

	[Test]
	[Description("Creates an existing-entity section with mobile pages and omits the web-only client type selector from the insert payload.")]
	public void CreateSection_Should_Create_Existing_Entity_Section_With_Mobile_Pages() {
		// Arrange
		ApplicationEntityInfoResult existingEntity = new(
			"entity-uid",
			"UsrTaskStatus",
			"Task statuses",
			[]);
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid",
			"UsrOrdersApp",
			[existingEntity],
			[],
			"app-id",
			"Orders App",
			"UsrOrdersApp",
			"8.3.0");
		ApplicationInfoResult afterInfo = new(
			"pkg-uid",
			"UsrOrdersApp",
			[existingEntity],
			[
				new PageListItem {
					SchemaName = "UsrTaskStatus_FormPage",
					UId = "page-mobile",
					PackageName = "UsrOrdersApp",
					ParentSchemaName = "BasePageV2"
				}
			],
			"app-id",
			"Orders App",
			"UsrOrdersApp",
			"8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		StubExistingEntitySchema("UsrTaskStatus");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"EntitySchemaName\"", StringComparison.Ordinal) &&
				body.Contains("\"LogoId\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				!body.Contains("\"ClientTypeId\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"{\"en-US\":\"Task statuses\"}","Code":"UsrTaskStatuses","Description":null,"EntitySchemaName":"UsrTaskStatus","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Task statuses",
				Description: null,
				EntitySchemaName: "UsrTaskStatus",
				WithMobilePages: true));

		// Assert
		result.Section.EntitySchemaName.Should().Be("UsrTaskStatus",
			because: "existing-entity section creation should preserve the provided entity schema name");
		result.Section.ClientTypeId.Should().BeNull(
			because: "mobile section creation should omit the explicit web-only client type selector");
		result.Entity.Should().Be(existingEntity,
			because: "existing-entity section creation should resolve the targeted entity from refreshed app metadata");
		result.Pages.Should().ContainSingle(
			because: "the refreshed readback should still report pages created by the section flow");
		result.Section.IconBackground.Should().MatchRegex("^#[0-9A-Fa-f]{6}$",
			because: "the create flow should set a valid hex color on the section via explicit UpdateQuery");
	}

	[Test]
	[Description("When EntitySchemaName is provided, Creatio stores Code = EntitySchemaName on the section " +
		"instead of the caption-derived code sent in the INSERT. The readback must match by EntitySchemaName " +
		"so that the polling loop finds the section and returns success.")]
	public void CreateSection_WithPlatformEntity_Should_Match_Section_By_EntitySchemaName_As_Code() {
		// Arrange
		ApplicationEntityInfoResult entity = new("entity-uid", "Case", "Cases", []);
		ApplicationInfoResult appInfo = new(
			"pkg-uid", "UsrTaskApp", [entity], [], "app-id", "Task App", "UsrTaskApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrTaskApp")
			.Returns(appInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		StubExistingEntitySchema("Case");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"Code\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"My Case Section","Code":"Case","Description":null,"EntitySchemaName":"Case","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrTaskApp",
				Caption: "My Case Section",
				EntitySchemaName: "Case"));

		// Assert
		result.Section.Code.Should().Be("Case",
			because: "Creatio stores Code = EntitySchemaName for platform entity sections; " +
				"the readback must match this server-assigned code, not the caption-derived code sent in the INSERT");
		result.Section.EntitySchemaName.Should().Be("Case",
			because: "the entity schema name from the request should be reflected in the section result");
	}

	[Test]
	[Description("Section code uses the default Usr prefix when SchemaNamePrefix returns Usr.")]
	public void CreateSection_Should_Generate_Code_With_Usr_Prefix() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Usr");
		SetUpPrefixTestMocks("UsrTestSection");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "TestSection"));

		// Assert
		result.Section.Code.Should().Be("UsrTestSection",
			because: "SchemaNamePrefix=Usr should produce the Usr-prefixed section code");
		result.Entity!.Name.Should().Be("UsrTestSection",
			because: "the entity schema name should match the prefix-derived section code");
	}

	[Test]
	[Description("Section code uses a custom prefix when SchemaNamePrefix returns a non-default value.")]
	public void CreateSection_Should_Generate_Code_With_Custom_Prefix() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Tst");
		SetUpPrefixTestMocks("TstTestSection");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "TestSection"));

		// Assert
		result.Section.Code.Should().Be("TstTestSection",
			because: "SchemaNamePrefix=Tst should produce the Tst-prefixed section code instead of the hardcoded Usr");
		result.Entity!.Name.Should().Be("TstTestSection",
			because: "the entity schema name should match the prefix-derived section code");
	}

	[Test]
	[Description("Section code has no prefix when SchemaNamePrefix is empty.")]
	public void CreateSection_Should_Generate_Code_With_No_Prefix_When_Prefix_Is_Empty() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		SetUpPrefixTestMocks("TestSection");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "TestSection"));

		// Assert
		result.Section.Code.Should().Be("TestSection",
			because: "empty SchemaNamePrefix should produce an unprefixed section code");
		result.Entity!.Name.Should().Be("TestSection",
			because: "the entity schema name should match the unprefixed section code");
	}

	[Test]
	[Description("Section code inserts an underscore separator after the prefix when the caption starts with a digit, using the actual prefix length instead of the legacy hardcoded value.")]
	public void CreateSection_Should_Insert_Underscore_After_Prefix_When_Caption_Starts_With_Digit() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("MyPrefix");
		SetUpPrefixTestMocks("MyPrefix_2024Orders");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "2024 Orders"));

		// Assert
		result.Section.Code.Should().Be("MyPrefix_2024Orders",
			because: "the underscore separator must be inserted at the prefix boundary (length 8) so the identifier does not start with a digit");
		result.Entity!.Name.Should().Be("MyPrefix_2024Orders",
			because: "the entity schema name should match the prefix-derived section code");
	}

	[TestCase("Usr", "TestSection", null, "UsrTestSection")]
	[TestCase("Tst", "TestSection", null, "TstTestSection")]
	[TestCase("", "TestSection", null, "TestSection")]
	[TestCase("MyPrefix", "2024 Orders", null, "MyPrefix_2024Orders")]
	[TestCase("Usr", "Contacts", "usrContacts", "UsrContacts")]
	[Description("resolve-only answers the exact section code CreateSection then creates for the same request, because both run the same code resolution with the same SchemaNamePrefix read; the resolution looks nothing else up.")]
	public void ResolveSectionIdentity_Should_Return_The_Code_CreateSection_Uses(
		string prefix, string caption, string? code, string expectedCode) {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(prefix);
		ApplicationSectionCreateRequest request = new(ApplicationCode: "UsrOrdersApp", Caption: caption, Code: code);

		// Act
		ResolvedCreationIdentity identity = _sut.ResolveSectionIdentity(_environmentSettings, request);
		_applicationInfoService.DidNotReceiveWithAnyArgs().FindApplicationId(default(EnvironmentSettings)!, default!);
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		SetUpPrefixTestMocks(expectedCode);
		ApplicationSectionCreateResult created = _sut.CreateSection("sandbox", request);

		// Assert
		identity.Code.Should().Be(expectedCode, because: "the resolved code follows clio's own section-code rules");
		identity.SchemaNamePrefix.Should().Be(prefix, because: "the answer names the prefix it was resolved with");
		created.Section.Code.Should().Be(identity.Code,
			because: "resolve-only must answer the code the real call creates");
	}

	[TestCase("Контакти", "Contacts", null, Description = "caption script does not match the en-US profile culture")]
	[TestCase("Contacts", null, "Опис", Description = "description script does not match the en-US profile culture")]
	[Description("resolve-only refuses a section with the real create call's own exception and message for the profile-culture script guard (PR #2082 review).")]
	public void ResolveSectionIdentity_Should_Refuse_With_The_Real_Calls_Exception(string caption, string? code, string? description) {
		// Arrange
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentSettings>(), Arg.Any<string?>()).Returns("en-US");
		ApplicationSectionCreateRequest request = new(ApplicationCode: "UsrOrdersApp", Caption: caption,
			Description: description, Code: code);

		// Act
		Exception? real = Catch(() => _sut.CreateSection(_environmentSettings, request));
		Exception? resolved = Catch(() => _sut.ResolveSectionIdentity(_environmentSettings, request));

		// Assert
		real.Should().NotBeNull(because: "the real call refuses this request");
		resolved.Should().NotBeNull(because: "resolve-only must refuse what the real call refuses");
		resolved!.GetType().Should().Be(real!.GetType(), because: "the refusal is the real call's refusal");
		resolved.Message.Should().Be(real.Message, because: "a caller reads the same message either way");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	private static Exception? Catch(Action action) {
		try {
			action();
			return null;
		} catch (Exception exception) {
			return exception;
		}
	}

	[TestCase("Контакти", null, "*no Latin letters or digits*")]
	[TestCase("Contacts", "Контакти", "*invalid*")]
	[Description("resolve-only refuses a section request for the same reason the real create call would, before any lookup or write.")]
	public void ResolveSectionIdentity_Should_Refuse_Like_CreateSection(string caption, string? code, string expectedMessage) {
		// Arrange
		// A uk-UA profile lets a Cyrillic caption past the culture guard, so the code rule is what refuses it.
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentSettings>(), Arg.Any<string?>())
			.Returns(caption.Any(char.IsAsciiLetter) ? "en-US" : "uk-UA");
		ApplicationSectionCreateRequest request = new(ApplicationCode: "UsrOrdersApp", Caption: caption, Code: code);

		// Act
		Action resolve = () => _sut.ResolveSectionIdentity(_environmentSettings, request);

		// Assert
		resolve.Should().Throw<ArgumentException>().WithMessage(expectedMessage,
			because: "a resolve-only refusal must be the refusal the create call gives");
		_applicationInfoService.DidNotReceiveWithAnyArgs().FindApplicationId(default(EnvironmentSettings)!, default!);
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects requests that omit application-code before any remote calls are made.")]
	public void CreateSection_Should_Reject_Missing_ApplicationCode() {
		// Arrange
		ApplicationSectionCreateRequest request = new(
			string.Empty,
			"Orders");

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*application-code is required*",
				because: "the section-create contract now requires the installed application code");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects icon-background values that are not Freedom UI palette colors.")]
	public void CreateSection_Should_Reject_Non_Palette_Icon_Background() {
		ApplicationSectionCreateRequest request = new(
			"UsrOrdersApp",
			"Orders",
			IconBackground: "#FF00FF");

		Action action = () => _sut.CreateSection("sandbox", request);

		action.Should().Throw<ArgumentException>()
			.WithMessage("*Freedom UI palette*",
				because: "non-palette hex colors render as a white tile in the app manager UI");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects icon-background values that are not #RRGGBB hex strings.")]
	public void CreateSection_Should_Reject_Invalid_Format_Icon_Background() {
		ApplicationSectionCreateRequest request = new(
			"UsrOrdersApp",
			"Orders",
			IconBackground: "red");

		Action action = () => _sut.CreateSection("sandbox", request);

		action.Should().Throw<ArgumentException>()
			.WithMessage("*#RRGGBB format*",
				because: "non-hex strings are never valid palette values");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("When the culture resolver returns a non-en-US culture, ResolveLocalizedCaption returns the effective-culture value from the localized readback map.")]
	public void CreateSection_ShouldSurfaceEffectiveCultureCaption_WhenResolverReturnsNonEnUSCulture() {
		// Arrange
		ICaptionCultureResolver ukResolver = Substitute.For<ICaptionCultureResolver>();
		ukResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("uk-UA");
		ApplicationSectionCreateService sut = CreateSutWithResolver(ukResolver);

		ApplicationEntityInfoResult entity = new("entity-uid", "UsrOrders", "Orders", []);
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ApplicationInfoResult afterInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity],
			[new PageListItem { SchemaName = "UsrOrders_FormPage", UId = "page-new", PackageName = "UsrOrdersApp", ParentSchemaName = "BasePageV2" }],
			"app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"Code\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"{\"en-US\":\"Orders\",\"uk-UA\":\"Замовлення\"}","Code":"UsrOrders","Description":null,"EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "Orders"));

		// Assert
		result.Section.Caption.Should().Be("Замовлення",
			because: "when the resolver returns uk-UA and the readback map has a uk-UA entry, " +
				"ResolveLocalizedCaption must return the effective-culture value, not the en-US fallback");
	}

	[Test]
	[Description("Rejects a Cyrillic section caption when the effective culture is the Latin-script en-US profile, before any remote call.")]
	public void CreateSection_ShouldThrow_WhenCaptionScriptDoesNotMatchEnUsProfileCulture() {
		// Arrange
		// The default fixture resolver returns en-US; a Cyrillic caption would be stored under the
		// English profile and render foreign-language labels (the ENG-91044 regression).
		ApplicationSectionCreateRequest request = new(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Заявки");

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<EntitySchemaDesignerException>(
				because: "a Cyrillic caption must not be stored under the Latin-script en-US profile culture")
			.Which.Message.Should().Contain("en-US",
				because: "the error must name the effective culture so the caller can fix the language");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
	}

	[Test]
	[Description("A caption-culture override does not bypass the section guard: the caption is validated against the profile culture because the stored caption is localized under the profile, not the readback override.")]
	public void CreateSection_ShouldThrow_WhenCaptionCultureOverrideMasksNonProfileScript() {
		// Arrange
		// Profile is en-US (override = null resolves to the profile); the caller passes a uk-UA readback
		// override. Because the stored section caption is localized under the en-US profile, a Cyrillic
		// caption must still be rejected — the override must NOT smuggle it past the guard.
		ICaptionCultureResolver resolver = Substitute.For<ICaptionCultureResolver>();
		resolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("en-US");
		resolver.Resolve(Arg.Any<EnvironmentOptions>(), "uk-UA").Returns("uk-UA");
		ApplicationSectionCreateService sut = CreateSutWithResolver(resolver);
		ApplicationSectionCreateRequest request = new(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Заявки",
			CaptionCulture: "uk-UA");

		// Act
		Action action = () => sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<EntitySchemaDesignerException>(
				because: "for sections the caption-culture override is readback-only; the caption is stored under the en-US profile, so a Cyrillic caption must still be rejected")
			.Which.Message.Should().Contain("en-US",
				because: "the guard must validate against the resolved profile culture, not the readback override");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
	}

	private ApplicationSectionCreateService CreateSutWithResolver(ICaptionCultureResolver resolver) {
		IServiceUrlBuilderFactory serviceUrlBuilderFactory = Substitute.For<IServiceUrlBuilderFactory>();
		serviceUrlBuilderFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_serviceUrlBuilder);
		return new ApplicationSectionCreateService(
			_settingsRepository,
			_applicationClientFactory,
			_serviceUrlBuilder,
			serviceUrlBuilderFactory,
			_applicationInfoService,
			_ => _sysSettingsManager,
			_logger,
			resolver,
			new SectionCreateSerializationGuard(_logger),
			_navigationCacheResetter,
			_appTargetPackageResolver,
			// No-op delay seam: run the contention backoff and settle/poll loops instantly under test.
			contentionDelay: _ => { });
	}

	// Mirrors CreateSutWithResolver but injects a fake monotonic timestamp source so a test can drive the
	// cumulative timeout-recovery budget deterministically (ENG-94419, PR #1002 RC-1). Keeps the no-op delay seam.
	private ApplicationSectionCreateService CreateSutWithRecoveryClock(Func<long> recoveryTimestampProvider) =>
		CreateSutWithClocks(contentionDelay: _ => { }, recoveryTimestampProvider: recoveryTimestampProvider);

	// Mirrors CreateSutWithResolver but injects BOTH the delay seam and the monotonic timestamp source, so a test
	// can couple a virtual clock (delay advances 'now', timestamp reads it) and exercise the backoff schedule vs
	// cumulative-budget interaction with the real backoff amounts (ENG-94419, PR #1002 RC-3/RC-4).
	private ApplicationSectionCreateService CreateSutWithClocks(
		Action<TimeSpan> contentionDelay, Func<long> recoveryTimestampProvider) {
		IServiceUrlBuilderFactory serviceUrlBuilderFactory = Substitute.For<IServiceUrlBuilderFactory>();
		serviceUrlBuilderFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_serviceUrlBuilder);
		return new ApplicationSectionCreateService(
			_settingsRepository,
			_applicationClientFactory,
			_serviceUrlBuilder,
			serviceUrlBuilderFactory,
			_applicationInfoService,
			_ => _sysSettingsManager,
			_logger,
			_captionCultureResolver,
			new SectionCreateSerializationGuard(_logger),
			_navigationCacheResetter,
			_appTargetPackageResolver,
			contentionDelay: contentionDelay,
			recoveryTimestampProvider: recoveryTimestampProvider);
	}

	// Builds a SUT whose ILogger (and the guard's ILogger) is a caller-supplied substitute, so a test can
	// assert spinner lifecycle (BeginSpinner/EndSpinner) and info-line emission. Mirrors CreateSutWithResolver
	// except it swaps the NullLogger for the injected substitute.
	private ApplicationSectionCreateService CreateSutWithLogger(ILogger logger) {
		IServiceUrlBuilderFactory serviceUrlBuilderFactory = Substitute.For<IServiceUrlBuilderFactory>();
		serviceUrlBuilderFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_serviceUrlBuilder);
		return new ApplicationSectionCreateService(
			_settingsRepository,
			_applicationClientFactory,
			_serviceUrlBuilder,
			serviceUrlBuilderFactory,
			_applicationInfoService,
			_ => _sysSettingsManager,
			logger,
			_captionCultureResolver,
			new SectionCreateSerializationGuard(logger),
			_navigationCacheResetter,
			_appTargetPackageResolver,
			// No-op delay seam: run the contention backoff and settle/poll loops instantly under test.
			contentionDelay: _ => { });
	}

	[Test]
	[Description("Spinner lifecycle (PR #3606768964): the happy path ends the create-section spinner EXACTLY ONCE with success=true — the single BeginSpinner is matched by one EndSpinner(true) and never an EndSpinner(false).")]
	public void CreateSection_ShouldEndSpinnerExactlyOnceSuccess_WhenInsertSucceeds() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationSectionCreateService sut = CreateSutWithLogger(logger);
		SetUpSuccessfulCreateWithReadbackCapture();

		// Act
		_ = sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.EndSpinner))
			.Select(call => (bool)call.GetArguments()[0])
			.Should().ContainSingle(because: "the happy path ends the create-section spinner exactly once")
			.Which.Should().BeTrue(because: "the single spinner end must report success=true and never a failure end");
	}

	[Test]
	[Description("Spinner lifecycle (PR #3606768964): after a detail-less contention rejection whose section is verified absent and the auto-retry then succeeds, the spinner ends EXACTLY ONCE with success=true — the many EndSpinner call sites across the contention/retry branches never double-end.")]
	public void CreateSection_ShouldEndSpinnerExactlyOnceSuccess_WhenContentionRetrySucceeds() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationSectionCreateService sut = CreateSutWithLogger(logger);
		SetUpDetailLessThenSuccessfulInsertWithReadback();

		// Act — enableContentionRetry:true drives insert #1 (contention) → verified absent → retry succeeds.
		_ = sut.CreateSection("sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.EndSpinner))
			.Select(call => (bool)call.GetArguments()[0])
			.Should().ContainSingle(because: "the contention retry that finally succeeds ends the spinner exactly once across all retry branches")
			.Which.Should().BeTrue(because: "the single spinner end must report success=true and never double-end with a failure");
	}

	[Test]
	[Description("Spinner lifecycle (PR #3606768964): when contention persists — insert #1 and the single retry both abort detail-lessly and the section is verified absent throughout — the spinner ends EXACTLY ONCE with success=false, never an EndSpinner(true).")]
	public void CreateSection_ShouldEndSpinnerExactlyOnceFailure_WhenContentionPersists() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationSectionCreateService sut = CreateSutWithLogger(logger);
		SetUpDetailLessInsertWithReadback(sectionVisibleOnVerify: false);

		// Act — both inserts stay detail-less and the section is verified absent, so the contention failure surfaces.
		Action act = () => sut.CreateSection("sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "a persistent detail-less rejection surfaces as a classified contention failure");
		logger.Received(1).EndSpinner(false);
		logger.DidNotReceive().EndSpinner(true);
	}

	[Test]
	[Description("Spinner lifecycle (PR #3606768964): on the insert-timeout recovery path where the section is already visible despite the timeout, the spinner ends EXACTLY ONCE with success=true — the timeout-recovery branch does not leave the spinner double-ended.")]
	public void CreateSection_ShouldEndSpinnerExactlyOnceSuccess_WhenInsertTimesOutButSectionVisible() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationSectionCreateService sut = CreateSutWithLogger(logger);
		SetUpTimedOutInsertWithReadbackMocks();

		// Act
		_ = sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.EndSpinner))
			.Select(call => (bool)call.GetArguments()[0])
			.Should().ContainSingle(because: "the insert-timeout recovery path where the section is already visible ends the spinner exactly once")
			.Which.Should().BeTrue(because: "the single spinner end must report success=true and never leave the spinner double-ended");
	}

	[Test]
	[Description("Sentinel-drift observability (PR #3606768984): a DETAILED insert rejection (not the detail-less contention sentinel) emits a single low-noise INFO recording the actual server message, so production surfaces the message if Creatio ever rewords the detail-less sentinel; classification stays a terminal ServerError.")]
	public void CreateSection_ShouldEmitInfoWithServerMessage_WhenRejectionIsDetailed() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationSectionCreateService sut = CreateSutWithLogger(logger);
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Section with this code already exists"}}""");

		// Act
		Action act = () => sut.CreateSection("sandbox", CreateNewEntityRequest());

		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "a detailed rejection stays a terminal server-error failure")
			.Which.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
				because: "the observability info line must not change the classification of a detailed rejection");
		logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.Contains("not classified as contention", StringComparison.Ordinal)
			&& message.Contains("Section with this code already exists", StringComparison.Ordinal)));
	}

	private ApplicationSectionCreateService CreateSutWithGuard(ISectionCreateSerializationGuard guard) {
		IServiceUrlBuilderFactory serviceUrlBuilderFactory = Substitute.For<IServiceUrlBuilderFactory>();
		serviceUrlBuilderFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_serviceUrlBuilder);
		return new ApplicationSectionCreateService(
			_settingsRepository,
			_applicationClientFactory,
			_serviceUrlBuilder,
			serviceUrlBuilderFactory,
			_applicationInfoService,
			_ => _sysSettingsManager,
			_logger,
			_captionCultureResolver,
			guard,
			_navigationCacheResetter,
			_appTargetPackageResolver,
			// No-op delay seam: run the contention backoff and settle/poll loops instantly under test.
			contentionDelay: _ => { });
	}

	[Test]
	[Description("Both create-app-section overloads (registered-name and settings/MCP passthrough) derive the SAME serialization guard key for one physical server, so concurrent creates via different overloads serialize against each other instead of drifting onto different gates (ENG-93089 #3594140065).")]
	public void CreateSection_ShouldUseSameGuardKeyForBothOverloads_WhenTargetingSameServer() {
		// Arrange — a recording guard captures the environment-key part both overloads pass to Run, then
		// unwinds with a sentinel once the key is captured so the destructive insert is never reached.
		List<string> capturedEnvironmentKeys = new();
		ISectionCreateSerializationGuard recordingGuard = Substitute.For<ISectionCreateSerializationGuard>();
		recordingGuard.Run(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<TimeSpan>(),
				Arg.Any<Func<ApplicationSectionCreateService.InsertAttemptResult>>())
			.Returns(callInfo => {
				capturedEnvironmentKeys.Add(callInfo.ArgAt<string>(0));
				throw new NotSupportedException("sentinel: stop before the destructive insert once the guard key is captured");
			});
		ApplicationSectionCreateService sut = CreateSutWithGuard(recordingGuard);
		SetUpCommonReadMocks();
		// The settings-based overload reads application info through the EnvironmentSettings overload.
		_applicationInfoService.GetApplicationInfo(_environmentSettings, null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo());
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest();

		// Act — drive each overload up to the guard; the sentinel unwinds each call after key capture.
		try {
			sut.CreateSection("sandbox", request);
		} catch (NotSupportedException) {
			// expected sentinel from the recording guard
		}

		try {
			sut.CreateSection(_environmentSettings, request);
		} catch (NotSupportedException) {
			// expected sentinel from the recording guard
		}

		// Assert
		capturedEnvironmentKeys.Should().HaveCount(2,
			because: "both overloads must reach the serialization guard for the same application");
		capturedEnvironmentKeys[0].Should().Be(capturedEnvironmentKeys[1],
			because: "a registered-name call and a settings-based passthrough call to the same server must resolve to the SAME guard key so they serialize against each other");
		capturedEnvironmentKeys[0].Should().Be(
			SectionCreateSerializationGuard.BuildEnvironmentKey(_environmentSettings),
			because: "both overloads must key the guard off the canonical normalized environment identity, not the registered name or the raw Uri");
	}

	[Test]
	[Description("ENG-101680: after the section is created the navigation cache is reset through the same client that inserted it, and a successful reset adds no warning.")]
	public void CreateSection_Should_Reset_Navigation_Cache_In_Creating_Session_On_Success() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		_navigationCacheResetter.Received(1).TryReset(_applicationClient, _environmentSettings);
		result.Warnings.Should().BeNull(
			because: "a successful navigation cache reset is not a finding worth reporting");
		result.NextStep.Should().Be(NavigationCacheResetterSubstitute.BrowserSessionNote,
			because: "the caller must learn how to refresh an open browser tab that missed the websocket message");
	}

	[Test]
	[Description("ENG-101680: a failed navigation cache reset becomes a result warning and does not fail the created section.")]
	public void CreateSection_Should_Return_Warning_When_Navigation_Cache_Reset_Fails() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_navigationCacheResetter.TryReset(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
			.Returns("navigation cache reset failed: boom");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Section.Should().NotBeNull(
			because: "the created section must still be returned when only the cache reset failed");
		result.Warnings.Should().ContainSingle(
				because: "the failed reset must reach the caller instead of being swallowed")
			.Which.Should().Be("navigation cache reset failed: boom",
				because: "the warning must carry the resetter's message unchanged");
	}

	[Test]
	[Description("ENG-101680: a section insert that the server rejects changes nothing, so no navigation cache reset is sent.")]
	public void CreateSection_Should_Not_Reset_Navigation_Cache_When_Insert_Fails() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Cannot insert duplicate key row"}}""");
		StubExistingEntitySchema("Contact");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Contacts",
				EntitySchemaName: "Contact"));

		// Assert
		action.Should().Throw<InvalidOperationException>(
			because: "a rejected section insert must still fail the command");
		_navigationCacheResetter.DidNotReceiveWithAnyArgs().TryReset(default!, default!);
		_navigationCacheResetter.DidNotReceiveWithAnyArgs().BuildBrowserSessionNote(default!);
	}

	[Test]
	[Description("Propagates the Creatio server error message and appends an actionable hint when the section insert is rejected for a reused entity.")]
	public void CreateSection_Should_Throw_Actionable_Error_When_Insert_Fails_With_Server_Message() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Cannot insert duplicate key row"}}""");
		StubExistingEntitySchema("Contact");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Contacts",
				EntitySchemaName: "Contact"));

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
			because: "a rejected section insert must surface as a readable failure").Which;
		exception.Message.Should().Contain("Cannot insert duplicate key row",
			because: "the underlying Creatio server error must be propagated instead of swallowed");
		exception.Message.Should().Contain("Contact",
			because: "the failure should name the entity the section was being bound to");
		exception.Message.Should().NotContain("already bound to an existing section",
			because: "Creatio allows several sections per entity, so the failure must not assert the false entity-binding cause");
		exception.Message.Should().Contain("list-app-sections",
			because: "the message should point the user at the recovery command");
		exception.Message.Should().NotContain("did not detail",
			because: "this message is reached only for a DETAILED server rejection, so the tail must not claim the server gave no detail (F6)");
		exception.Message.Should().NotContain("without returning a detailed message",
			because: "the dead detail-less else branch was removed, so its contradictory text must not appear (F6)");
	}

	[Test]
	[Description("Classifies a detail-less reused-entity insert rejection as a retryable contention failure (ENG-93089) rather than a terminal server error, with serialize/retry guidance and section-created=null when the post-failure verification could not run.")]
	public void CreateSection_Should_Classify_DetailLess_Reused_Entity_Rejection_As_Contention() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false}""");
		StubExistingEntitySchema("Contact");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Contacts",
				EntitySchemaName: "Contact"));

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a detail-less rejection is the contention signature and must surface as a classified failure").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "a detail-less 'InsertQuery failed' rejection is contention (retryable), not a terminal server error");
		exception.SectionCreated.Should().BeNull(
			because: "the verification readback was not configured here, so the section state is unknown, not proven absent");
		exception.RetryGuidance.Should().Contain("one at a time",
			because: "contention guidance must tell the agent to create sections sequentially, not in parallel");
		exception.RetryGuidance.Should().Contain("list-app-sections",
			because: "the guidance should point the agent at the verification command before a manual retry");
		exception.RetryGuidance.Should().Contain("server-side",
			because: "a detail-less rejection may be a server-side failure unrelated to concurrency, so the guidance must not claim contention as the only cause (ENG-93089 C4)");
		exception.RetryGuidance.Should().Contain("--code",
			because: "a detail-less rejection can also be a plain code collision, so the guidance must restore the actionable --code recovery hint (F5)");
		exception.RetryGuidance.Should().Contain("may already exist",
			because: "the guidance must tell the agent a section with the generated or explicit code may already exist (F5)");
		exception.Message.Should().NotContain("already bound to an existing section",
			because: "Creatio allows several sections per entity, so the message must not assert the false entity-binding cause");
	}

	[Test]
	[Description("Classifies a detail-less new-object insert rejection as a retryable contention failure (ENG-93089), naming the generated section code and not the (unset) entity binding.")]
	public void CreateSection_Should_Classify_DetailLess_New_Object_Rejection_As_Contention() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders"));

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a detail-less new-object rejection is the contention signature and must surface as a classified failure").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "a detail-less rejection is contention (retryable), not a terminal server error");
		exception.Message.Should().Contain("UsrOrders",
			because: "the message should include the generated section code derived from the caption");
		exception.Message.Should().NotContain("bound to entity",
			because: "no entity-schema-name was provided, so the message must not reference entity binding");
	}

	[Test]
	[Description("Propagates the server error message when a new-object (no entity-schema-name) insert is rejected, without referencing entity binding in the diagnostic hint.")]
	public void CreateSection_Should_Propagate_Server_Message_When_Insert_Fails_For_New_Object() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Duplicate section code violation"}}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders"));

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
			because: "a rejected new-object insert must surface the server message").Which;
		exception.Message.Should().Contain("Duplicate section code violation",
			because: "the server error text must be propagated for new-object failures as well");
		exception.Message.Should().NotContain("bound to entity",
			because: "no entity-schema-name was provided, so entity-binding language must not appear");
	}

	[Test]
	[Description("Appends exactly one period after the server message when the message lacks terminal punctuation.")]
	public void CreateSection_Should_Append_Period_When_Server_Message_Has_No_Terminal_Punctuation() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Access denied"}}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders"));

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
			because: "a rejected insert must surface the server message").Which;
		exception.Message.Should().Contain("Access denied.",
			because: "a single period should be appended when the server message lacks terminal punctuation");
		exception.Message.Should().NotContain("Access denied..",
			because: "exactly one period should be appended, not two");
	}

	[Test]
	[Description("Does not append a period when the server message already ends with a period.")]
	public void CreateSection_Should_Not_Double_Period_When_Server_Message_Ends_With_Period() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Constraint violation."}}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders"));

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
			because: "a rejected insert must surface the server message").Which;
		exception.Message.Should().NotContain("Constraint violation..",
			because: "a period must not be appended when the server message already ends with one");
	}

	[Test]
	[Description("Treats an empty server error message as detail-less and classifies it as a retryable contention failure (ENG-93089) rather than a terminal server error.")]
	public void CreateSection_Should_Classify_Empty_Error_Message_Rejection_As_Contention() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":""}}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders"));

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "an empty error message is detail-less and must be treated as contention").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "an empty errorInfo.message is the same detail-less rejection as a bare 'InsertQuery failed'");
		exception.RetryGuidance.Should().Contain("one at a time",
			because: "contention guidance must steer the agent to sequential section creation");
	}

	[Test]
	[Description("A detailed rejection (a real server message) stays a terminal server-error, not contention, so genuine failures are never masked by the retry path (ENG-93089 AC-02).")]
	public void CreateSection_Should_Keep_Detailed_Rejection_As_ServerError_Not_Contention() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Section with this code already exists"}}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "Orders"));

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a detailed rejection must still surface as a classified failure").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
			because: "a rejection that carries a real server message is a genuine error, not detail-less contention");
		exception.SectionCreated.Should().BeFalse(
			because: "an explicit detailed rejection guarantees the section was not created");
		exception.Message.Should().Contain("Section with this code already exists",
			because: "the detailed server message must be propagated so the agent sees the real cause");
	}

	[Test]
	[Description("On a detail-less contention rejection whose section is nonetheless already committed, verification by the generated id short-circuits to the readback and issues NO second insert — no duplicate (ENG-93089 AC-03).")]
	public void CreateSection_Should_Not_Retry_And_Return_Readback_When_Contention_Section_Is_Visible() {
		// Arrange
		SetUpDetailLessInsertWithReadback(sectionVisibleOnVerify: true);

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "a section that committed despite the aborted response must be returned via readback, not re-created");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("On the contention-prone path (enableContentionRetry:true — the MCP/background path), a detail-less contention rejection with the section verified absent makes clio retry the insert exactly once and return the recovered section (ENG-93089 AC-04, F9).")]
	public void CreateSection_Should_Retry_Once_And_Recover_When_Contention_Section_Is_Absent() {
		// Arrange
		SetUpDetailLessThenSuccessfulInsertWithReadback();

		// Act — enableContentionRetry:true turns on the auto-retry (the MCP/background path); it is an
		// explicit flag now, no longer derived from the insert-timeout override.
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), insertTimeoutMsOverride: 600_000, enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "the retry after a verified-absent contention rejection should recover and return the created section");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("When the single retry after a verified-absent contention rejection also aborts detail-lessly (and the re-verify still shows the section absent), clio stops (bounded to one retry — no unbounded loop) and throws the classified contention failure with section-created=false (ENG-93089 AC-06, F2/F9).")]
	public void CreateSection_Should_Stop_After_One_Retry_When_Contention_Persists() {
		// Arrange
		SetUpDetailLessInsertWithReadback(sectionVisibleOnVerify: false);

		// Act — enableContentionRetry:true turns on the auto-retry path that this test exercises.
		Action action = () => _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), insertTimeoutMsOverride: 600_000, enableContentionRetry: true);

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a persistent detail-less rejection must surface as a classified contention failure").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "a persistent detail-less rejection is still contention, not a terminal server error");
		exception.SectionCreated.Should().BeFalse(
			because: "the section was verified absent before AND after the retry, so it was never created");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("On the bare synchronous CLI path (no insert-timeout override), a first-attempt detail-less rejection that verifies absent throws the classified contention failure immediately and issues NO second insert — one command per process never contends, so the destructive retry is skipped (F9).")]
	public void CreateSection_Should_Not_Retry_On_Cli_Path_When_Contention_Section_Is_Absent() {
		// Arrange
		SetUpDetailLessInsertWithReadback(sectionVisibleOnVerify: false);

		// Act — no override, so contentionRetryEnabled is false and the second insert must be skipped.
		Action action = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a verified-absent detail-less rejection on the CLI path must fail fast as a classified contention failure").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "a detail-less rejection is still contention even when the retry is skipped");
		exception.SectionCreated.Should().BeFalse(
			because: "the section was verified absent, so it was never created");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("FIX B (ENG-93089 #3581998934): when the retry insert throws a TERMINAL detailed ServerError (a duplicate/constraint rejection) but the section is nonetheless visible by its generated id on re-verify — insert #1 committed yet answered detail-less — clio treats it as committed, swallows the ServerError, and returns the section via the outside readback instead of surfacing a terminal failure.")]
	public void CreateSection_Should_Recover_When_Retry_Terminal_ServerError_But_Section_Is_Visible() {
		// Arrange
		SetUpDetailLessThenServerErrorInsertWithVisibleSection();

		// Act — enableContentionRetry:true takes the retry leg; the retry's detailed ServerError is
		// re-verified by id before surfacing.
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "the section committed by insert #1 must be returned via readback rather than surfaced as the retry's terminal ServerError");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("FIX C (ENG-93089 #3581998739): the auto-retry is driven by the explicit enableContentionRetry flag, decoupled from the insert-timeout override — enableContentionRetry:true retries after a verified-absent detail-less rejection even with NO insert-timeout override supplied.")]
	public void CreateSection_Should_Retry_When_ContentionRetry_Enabled_Without_Timeout_Override() {
		// Arrange
		SetUpDetailLessThenSuccessfulInsertWithReadback();

		// Act — no insertTimeoutMsOverride; retry is enabled purely by the explicit flag.
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "the explicit enableContentionRetry flag must enable the retry independently of the insert-timeout override");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("FIX C (ENG-93089 #3581998739): supplying an insert-timeout override alone no longer enables the auto-retry — with enableContentionRetry left at its default false, a verified-absent detail-less rejection fails fast and issues NO second insert even when a generous insert-timeout override is set.")]
	public void CreateSection_Should_Not_Retry_When_Timeout_Override_Set_But_ContentionRetry_Disabled() {
		// Arrange
		SetUpDetailLessInsertWithReadback(sectionVisibleOnVerify: false);

		// Act — a generous override but the retry flag stays default false, so the retry must be skipped.
		Action action = () => _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), insertTimeoutMsOverride: 600_000);

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "the insert-timeout override no longer implies contention retry, so a verified-absent rejection fails fast").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "a verified-absent detail-less rejection is still classified contention when the retry is disabled");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Retry-recovery leg (ENG-93089 #3595964463 leg 1): on the contention-prone path, when the retry insert ALSO aborts detail-lessly but the post-retry re-verify finds the section present, clio recovers via readback (sectionVisibleAfterRetry==true) — it issues exactly 2 inserts (no third) and returns the created section.")]
	public void CreateSection_Should_Recover_When_Retry_Aborts_DetailLess_But_Section_Visible_On_PostRetry_Verify() {
		// Arrange
		SetUpBothInsertsDetailLessThenVisibleOnPostRetryVerify();

		// Act — enableContentionRetry:true takes the retry leg; the retry also aborts detail-lessly, but the
		// post-retry re-verify then finds the section committed.
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "a section that committed on the retry despite a detail-less rejection must be returned via readback, not re-created");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Retry-recovery leg (ENG-93089 #3595964463 leg 2): on the contention-prone path, when the retry insert throws a TERMINAL detailed ServerError and the id re-verify STILL finds the section absent, the ServerError is rethrown unchanged rather than swallowed — the absent/rethrow complement of the section-visible swallow case.")]
	public void CreateSection_Should_Rethrow_Retry_Terminal_ServerError_When_Section_Still_Absent() {
		// Arrange
		SetUpDetailLessThenServerErrorInsertWithAbsentSection();

		// Act — enableContentionRetry:true takes the retry leg; the retry's detailed ServerError is re-verified
		// by id and, because the section is still absent, must surface unchanged.
		Action action = () => _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a genuine terminal ServerError on the retry with the section verified absent must surface, not be swallowed").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
			because: "the retry's detailed rejection is a genuine server error when the section is not visible on re-verify");
		exception.SectionCreated.Should().BeFalse(
			because: "a detailed rejection with the section verified absent guarantees the section was not created");
		exception.Message.Should().Contain("Section with this code already exists",
			because: "the terminal ServerError must be rethrown unchanged, preserving the detailed server message");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Retry-recovery leg (ENG-93089 #3595964463 leg 3): on the contention-prone path, when the retry insert aborts detail-lessly and the post-retry re-verify ITSELF fails (returns null), clio throws the classified contention failure with section-created=null — the final BuildContentionFailure(null) throw path.")]
	public void CreateSection_Should_Throw_Contention_With_Null_State_When_PostRetry_Verify_Fails() {
		// Arrange
		SetUpBothInsertsDetailLessThenNullPostRetryVerify();

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		ApplicationSectionCreateException exception = action.Should().Throw<ApplicationSectionCreateException>(
			because: "a detail-less retry whose re-verify cannot answer must surface as a contention failure with unknown state").Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Contention,
			because: "a persistent detail-less rejection is contention, not a terminal server error");
		exception.SectionCreated.Should().BeNull(
			because: "the post-retry verification could not answer, so the section state is unknown, not proven absent");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Settle-loop purpose (ENG-93089 #3595964463 leg 4): when the first contention verify attempt reports the section absent but a LATER attempt finds it present, clio treats it as committed and recovers via readback with NO retry (exactly 1 insert).")]
	public void CreateSection_Should_Recover_When_Section_Becomes_Visible_On_Later_Settle_Attempt() {
		// Arrange
		SetUpDetailLessInsertVisibleOnSecondSettleAttempt();

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "a section that becomes visible on a later settle attempt must be recovered via readback without a destructive retry");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Regression guard for ENG-93089 #3595964299: a pre-retry verify sequence [absent, absent, error] (false, false, null) must make TryVerifySectionExistsWithSettle return false (retry proceeds), NOT null (which would throw Contention(null) immediately) — so the id-matched auto-retry insert is issued and recovers (2 inserts).")]
	public void CreateSection_Should_Retry_When_Settle_Sequence_Is_Absent_Absent_Error() {
		// Arrange
		SetUpDetailLessThenSuccessWithAbsentAbsentErrorPreRetryVerify();

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "a [false,false,null] settle sequence proves absence, so the PK-safe auto-retry must proceed and recover instead of throwing Contention(null)");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Does not append a period after a server message that ends with '!' or '?'.")]
	[TestCase("Access denied!")]
	[TestCase("Are you authorized?")]
	public void CreateSection_Should_Not_Append_Period_After_Terminal_Punctuation(string serverMessage) {
		// Arrange
		SetUpInsertFailureMocks($$$"""{"success":false,"errorInfo":{"message":"{{{serverMessage}}}"}}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders"));

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
			because: "a rejected insert must surface the server message without modification").Which;
		exception.Message.Should().Contain(serverMessage,
			because: "the server message should appear verbatim in the exception");
		exception.Message.Should().NotContain(serverMessage + ".",
			because: "a period must not be appended after '!' or '?'");
	}

	[Test]
	[Description("Passes the default 90-second budget to the ApplicationSection insert when no override is configured.")]
	public void CreateSection_Should_Pass_Default_Insert_Timeout_When_EnvVar_Not_Set() {
		// Arrange
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, null);
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(90_000,
			because: "the insert budget should default to 90 seconds (below the MCP client request ceiling) when no env override is set");
	}

	[Test]
	[Description("Passes the env-var-overridden budget to the ApplicationSection insert when CLIO_CREATE_SECTION_TIMEOUT_SECONDS is set.")]
	public void CreateSection_Should_Pass_Overridden_Insert_Timeout_When_EnvVar_Set() {
		// Arrange
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, "42");
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(42_000,
			because: "the env-var override is expressed in whole seconds and converted to milliseconds");
	}

	[TestCase("abc")]
	[TestCase("0")]
	[TestCase("-5")]
	[Description("Falls back to the default budget when CLIO_CREATE_SECTION_TIMEOUT_SECONDS is non-numeric or non-positive.")]
	public void CreateSection_Should_Fall_Back_To_Default_Timeout_When_EnvVar_Invalid(string invalidValue) {
		// Arrange
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, invalidValue);
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(90_000,
			because: "invalid override values must not silently disable or corrupt the insert budget");
	}

	[Test]
	[Description("Passes the explicit 600 000 ms override (the MCP background path) to the 3-arg ApplicationSection insert so the section commits server-side after the response deadline returns early.")]
	public void CreateSection_Should_Pass_Explicit_Override_To_Three_Arg_Insert_When_Override_Provided() {
		// Arrange — no env var, so only the explicit override is in play.
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, null);
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest(), insertTimeoutMsOverride: 600_000);
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(600_000,
			because: "the explicit override is the linchpin that lets the background insert outlive the response deadline, so it must reach the 3-arg ExecutePostRequest verbatim");
	}

	[Test]
	[Description("Lets the explicit insert-timeout override win over the CLIO_CREATE_SECTION_TIMEOUT_SECONDS env var so the MCP background path is not capped by an operator's env value.")]
	public void CreateSection_Should_Prefer_Explicit_Override_Over_EnvVar_When_Both_Set() {
		// Arrange — env var set to a small value that the explicit override must beat.
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, "42");
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest(), insertTimeoutMsOverride: 600_000);
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(600_000,
			because: "an explicit override must take precedence over the env var, otherwise the background path could be silently capped");
	}

	[TestCase(0)]
	[TestCase(-1)]
	[Description("Ignores a non-positive insert-timeout override and falls through to the env-var/default budget, never passing a zero or negative timeout to the insert.")]
	public void CreateSection_Should_Ignore_NonPositive_Override_And_Fall_Through(int nonPositiveOverride) {
		// Arrange — no env var, so the fallthrough must land on the 90 s default.
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, null);
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest(), insertTimeoutMsOverride: nonPositiveOverride);
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(90_000,
			because: "a non-positive override (the 'is > 0' guard) must fall through to the default budget, not disable the insert timeout");
	}

	[Test]
	[Description("Bounds each success-path readback HTTP call with the explicit override (the MCP background path) so a readback Creatio accepts but never answers cannot hold a thread + connection after the response deadline returns early (ENG-91316).")]
	public void CreateSection_Should_Bound_Success_Readback_When_Readback_Override_Provided() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		// Act
		_ = _sut.CreateSection("sandbox", CreateReuseEntityRequest(), readbackTimeoutMsOverride: 30_000);
		// Assert
		_capturedReadbackTimeout.Should().Be(30_000,
			because: "the background/MCP path must pass a finite per-request readback budget so a wedged readback cannot park a thread-pool worker for the life of the long-lived server process");
	}

	[Test]
	[Description("Leaves the success-path readback at Timeout.Infinite on the synchronous CLI path (no override), preserving the patient local-user behavior.")]
	public void CreateSection_Should_Use_Infinite_Success_Readback_When_No_Readback_Override() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		// Act
		_ = _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		_capturedReadbackTimeout.Should().Be(System.Threading.Timeout.Infinite,
			because: "the CLI path passes no readback override, so the readback must keep its patient Timeout.Infinite default");
	}

	[TestCase(0)]
	[TestCase(-1)]
	[Description("Ignores a non-positive readback override and keeps Timeout.Infinite, never passing a zero or negative timeout to the readback HTTP calls.")]
	public void CreateSection_Should_Ignore_NonPositive_Readback_Override_And_Keep_Infinite(int nonPositiveOverride) {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		// Act
		_ = _sut.CreateSection("sandbox", CreateReuseEntityRequest(), readbackTimeoutMsOverride: nonPositiveOverride);
		// Assert
		_capturedReadbackTimeout.Should().Be(System.Threading.Timeout.Infinite,
			because: "a non-positive readback override must fall through to the patient default, not disable or corrupt the readback timeout");
	}

	[Test]
	[Description("Classifies a connection-level WebException as a transport failure that never reached Creatio and is safe to retry.")]
	public void CreateSection_Should_Throw_Transport_Classified_Failure_When_Connect_Fails() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("Connection refused", WebExceptionStatus.ConnectFailure));
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "a connect failure is a classified transport failure")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Transport,
			because: "a connect failure means the request never reached the Creatio server");
		exception.SectionCreated.Should().BeFalse(
			because: "no side effect is possible when the request never reached the server");
		exception.RetryGuidance.Should().Contain("retrying is safe",
			because: "transport failures must tell the agent that a retry cannot double-create the section");
	}

	[Test]
	[Description("Classifies a network failure during the preparation reads (before the insert) as a side-effect-free failure that is safe to retry.")]
	public void CreateSection_Should_Throw_Classified_Preparation_Failure_When_AppInfo_Read_Fails() {
		// Arrange
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(_ => throw new WebException("Connection refused", WebExceptionStatus.ConnectFailure));
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "network failures during preparation reads should be classified too")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.Transport,
			because: "the connect failure happened before any request reached the DataService insert route");
		exception.SectionCreated.Should().BeFalse(
			because: "preparation reads run before the insert, so no side effect is possible");
		exception.RetryGuidance.Should().Contain("retrying is safe",
			because: "a failure before the insert is guaranteed side-effect-free");
		exception.Message.Should().Contain("before the section insert was attempted",
			because: "the message must make clear that the destructive step never ran");
	}

	[Test]
	[Description("Recovers and returns the normal success result when the insert response times out but the section created by this call is already visible on verification readback.")]
	public void CreateSection_Should_Return_Result_When_Insert_Times_Out_But_Section_Is_Visible() {
		// Arrange
		SetUpTimedOutInsertWithReadbackMocks();
		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "a timed-out insert whose section is already visible must be treated as a recovered success");
	}

	[Test]
	[Description("Emits the 'loading created section' stage marker on the insert-timeout recovery path before the post-timeout verification readback runs (ENG-93087).")]
	public void CreateSection_Should_Report_LoadingCreatedSection_Marker_On_InsertTimeout_Recovery() {
		// Arrange
		List<string> markers = [];
		SetUpTimedOutInsertWithReadbackMocks();

		// Act
		_ = _sut.CreateSection("sandbox", CreateReuseEntityRequest(), reportStage: markers.Add);

		// Assert
		markers.Should().Contain("loading created section",
			because: "the insert-timeout recovery path must announce the created-section readback stage before reading it back");
	}

	[Test]
	[Description("After a timed-out-but-visible insert, the read-only success readback now runs OUTSIDE the guard on the unified readback budget, so the MCP/background path (readback override) bounds the recovery readback too — a wedged readback cannot park a thread + connection after the response deadline returns early (F1, ENG-91316/ENG-91540).")]
	public void CreateSection_Should_Pass_Bounded_Readback_Timeout_When_Insert_Times_Out_But_Section_Is_Visible() {
		// Arrange
		SetUpTimedOutInsertWithReadbackMocks();
		// Act — the readback override is what bounds the recovery readback now that it runs outside the guard.
		_ = _sut.CreateSection("sandbox", CreateReuseEntityRequest(), readbackTimeoutMsOverride: 30_000);
		// Assert
		_capturedReadbackTimeout.Should().Be(30_000,
			because: "the recovery readback must run under the finite readback override so the full response stays below the MCP client request ceiling after the insert timed out");
	}

	[Test]
	[Description("Does not treat a pre-existing section bound to the same entity as proof of success when the insert times out: verification matches strictly by the generated section id.")]
	public void CreateSection_Should_Not_Recover_When_Readback_Returns_Unrelated_Section_For_Same_Entity() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		SetUpSectionReadbackMock(
			"""{"success":true,"rows":[{"Id":"00000000-aaaa-bbbb-cccc-000000000001","ApplicationId":"app-id","Caption":"Pre-existing","Code":"UsrPreExisting","Description":null,"EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "a pre-existing section bound to the same entity must not be mistaken for the one this call attempted to create")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.CreatioTimeout,
			because: "the insert outcome is still unknown — only an Id match proves this call created the section");
		exception.SectionCreated.Should().BeFalse(
			because: "the generated section id was not found, so this call's section is not visible");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("UpdateQuery", StringComparison.Ordinal)),
			Arg.Any<int>());
	}

	[Test]
	[Description("Classifies a timed-out insert whose verification readback finds no section as creatio-timeout with section-created=false.")]
	public void CreateSection_Should_Throw_CreatioTimeout_Failure_When_Insert_Times_Out_And_Section_Is_Absent() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		SetUpSectionReadbackMock("""{"success":true,"rows":[]}""");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "a timed-out insert without a visible section is a classified creatio-timeout failure")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.CreatioTimeout,
			because: "the request was sent but Creatio produced no response within the budget");
		exception.SectionCreated.Should().BeFalse(
			because: "the post-timeout verification readback did not find the section");
		exception.RetryGuidance.Should().Contain("list-app-sections",
			because: "the agent must verify the section state before deciding to retry");
	}

	[Test]
	[Description("Reports section-created=unknown when the insert times out and the verification readback itself fails.")]
	public void CreateSection_Should_Report_Unknown_Section_State_When_Verification_Readback_Fails() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		SetUpSectionReadbackMock("""{"success":false,"errorInfo":{"message":"Verification failed"}}""");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "a timed-out insert is a classified creatio-timeout failure even when verification fails")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.CreatioTimeout,
			because: "the verification outcome refines but does not change the timeout classification");
		exception.SectionCreated.Should().BeNull(
			because: "a failed verification readback leaves the section state unknown");
		exception.RetryGuidance.Should().Contain("Do not retry blindly",
			because: "an unknown section state makes a blind retry the most dangerous option");
	}

	[Test]
	[Description("ENG-94419: when the insert budget expires but the section commits moments later, the post-timeout verification poll (retry with backoff) finds it on a later attempt and recovers it as a success instead of reporting a spurious failure — the 'succeeded after the budget expired' shape.")]
	public void CreateSection_Should_Recover_When_Insert_Times_Out_And_Section_Becomes_Visible_On_Later_Readback() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		// The first two post-timeout verification reads see nothing (the transaction is still committing);
		// the third — and the subsequent success readback — see the section created by THIS call (matched by id).
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		// Icon-background persistence after recovery (distinct matcher: columnValues + IconBackground + filters).
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "a section that becomes visible on a later post-timeout readback attempt must be recovered as a success, not reported as a spurious timeout failure (ENG-94419)");
	}

	[Test]
	[Description("ENG-94419: the post-timeout verification is retried more than once before the timeout failure is surfaced, so a still-committing section is not prematurely declared absent after a single immediate check.")]
	public void CreateSection_Should_Retry_PostTimeout_Verification_Before_Declaring_Section_Absent() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		int verifyCalls = 0;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(_ => {
				verifyCalls++;
				return """{"success":true,"rows":[]}""";
			});

		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "a section that never becomes visible after the insert timed out is still a classified timeout failure")
			.Which;
		verifyCalls.Should().Be(ApplicationSectionCreateService.TimeoutRecoveryVerifyAttempts,
			because: "on a responsive server (instant verifies) the recovery poll must run the FULL advertised attempt count, not stop early — the budget must strictly exceed the backoff sum (PR #1002 RC-3)");
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.CreatioTimeout,
			because: "an insert whose response timed out is a creatio-timeout, regardless of the recovery poll outcome");
		exception.SectionCreated.Should().BeFalse(
			because: "every verify attempt definitively proved the section absent, so section-created is false (not unknown) (PR #1002 RC-F)");
		exception.InnerException.Should().BeOfType<WebException>(
			because: "the original insert-timeout exception (the TimeoutCause) must be preserved through InsertAttemptResult into the surfaced failure (PR #1002 RC-F)");
	}

	[Test]
	[Description("ENG-94419 / PR #1002 RC-F: the post-timeout poll prefers a definitive verified-absent (false) over unknown (null) — when early verify attempts error (null) but a later attempt proves the section absent (false), the surfaced failure is section-created=false with the retry-safe guidance, not section-created=null.")]
	public void CreateSection_Should_Prefer_Definitive_Absent_Over_Unknown_When_Verify_Interleaves_Null_And_False() {
		// Arrange — first two verify readbacks ERROR (success:false makes the select helper throw -> null); the
		// third onward answer cleanly with no id match (verified absent -> false).
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":false,"errorInfo":{"message":"transient read error"}}""",
				_ => """{"success":false,"errorInfo":{"message":"transient read error"}}""",
				_ => """{"success":true,"rows":[]}""");

		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "the section was proven absent, so the timeout is surfaced as a classified failure")
			.Which;
		exception.SectionCreated.Should().BeFalse(
			because: "a later attempt definitively proved the section absent, which must win over the earlier unknown (null) results (PR #1002 RC-F)");
		exception.RetryGuidance.Should().Contain("list-app-sections",
			because: "the verified-absent guidance (not the unknown-state guidance) must be surfaced when absence was proven");
	}

	[Test]
	[Description("ENG-94419 / PR #1002 RC-1: the post-timeout verification poll is bounded by a hard cumulative wall-clock budget, so when the verify readbacks themselves stall it stops after the budget instead of running all TimeoutRecoveryVerifyAttempts x VerificationTimeoutMs and blowing past the client ceiling.")]
	public void CreateSection_Should_Stop_PostTimeout_Verification_When_Cumulative_Budget_Exceeded() {
		// Arrange — a monotonic clock that jumps an hour on every read, so the first elapsed check (before the
		// second attempt) already exceeds the recovery budget and no further verify is issued.
		long freq = System.Diagnostics.Stopwatch.Frequency;
		int clockReads = 0;
		ApplicationSectionCreateService sut = CreateSutWithRecoveryClock(() => clockReads++ * 3600L * freq);
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		int verifyCalls = 0;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(_ => {
				verifyCalls++;
				return """{"success":true,"rows":[]}""";
			});

		// Act
		Action act = () => sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "an absent section after the insert timed out is still a classified timeout failure");
		verifyCalls.Should().Be(1,
			because: "once the cumulative recovery budget is exceeded the poll must stop issuing verify calls rather than run all TimeoutRecoveryVerifyAttempts (PR #1002 RC-1)");
	}

	[Test]
	[Description("ENG-94419 / PR #1002 RC-3/RC-4: the recovery poll's attempt count and doubling backoff schedule are pinned. With a virtual clock advanced by each backoff sleep (coupled to the recovery timestamp), the always-absent timeout path runs exactly TimeoutRecoveryVerifyAttempts verifies and sleeps the sequence [2s,4s,8s,8s,8s] — catching an attempt-count drop, a broken doubling/cap formula, or a budget that no longer exceeds the backoff sum.")]
	public void CreateSection_Should_Poll_Full_Attempt_Count_With_Doubling_Backoff_On_Timeout() {
		// Arrange — couple ONE virtual clock: each backoff sleep advances 'now' by its real duration, and the
		// recovery timestamp reads the same 'now', so the cumulative-budget vs backoff-sum interaction is
		// exercised with the REAL backoff amounts (the production sleeps), not the no-op delay.
		long freq = System.Diagnostics.Stopwatch.Frequency;
		long nowTicks = 0;
		List<TimeSpan> delays = new();
		ApplicationSectionCreateService sut = CreateSutWithClocks(
			contentionDelay: d => { delays.Add(d); nowTicks += (long)(d.TotalSeconds * freq); },
			recoveryTimestampProvider: () => nowTicks);
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		int verifyCalls = 0;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(_ => {
				verifyCalls++;
				return """{"success":true,"rows":[]}""";
			});

		// Act
		Action act = () => sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "an always-absent section after the insert timed out is still a classified timeout failure");
		verifyCalls.Should().Be(ApplicationSectionCreateService.TimeoutRecoveryVerifyAttempts,
			because: "with the budget (40s) strictly exceeding the backoff sum (30s), a responsive server must run every advertised attempt (PR #1002 RC-3)");
		delays.Should().Equal(
			new[] {
				TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8),
				TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(8)
			},
			because: "the inter-attempt backoff must double from 2s and cap at 8s across the 6 attempts (5 sleeps) (PR #1002 RC-4)");
	}

	[Test]
	[Description("ENG-94419 / PR #1002 RC-2/RC-E: on an insert timeout the recovery poll runs OUTSIDE the guard — the FIRST post-timeout verify readback is issued only after the serialization guard's Run() has returned (lock released), so a concurrent same-app caller is never blocked behind the recovery poll. Pins the guard-release-before-poll ordering so a future refactor cannot silently move the poll back inside the lock.")]
	public void CreateSection_Should_Run_RecoveryPoll_After_Guard_Released_When_Insert_Times_Out() {
		// Arrange — a guard that invokes the work, then flips 'guardReleased' as Run returns (models the guard's
		// finally releasing the per-application lock). The verify stub captures whether the guard had already
		// released when the FIRST post-timeout verify was issued.
		bool guardReleased = false;
		bool? releasedAtFirstVerify = null;
		ISectionCreateSerializationGuard orderingGuard = Substitute.For<ISectionCreateSerializationGuard>();
		orderingGuard.Run(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<TimeSpan>(),
				Arg.Any<Func<ApplicationSectionCreateService.InsertAttemptResult>>())
			.Returns(callInfo => {
				Func<ApplicationSectionCreateService.InsertAttemptResult> work =
					callInfo.ArgAt<Func<ApplicationSectionCreateService.InsertAttemptResult>>(3);
				ApplicationSectionCreateService.InsertAttemptResult attemptResult = work();
				guardReleased = true;
				return attemptResult;
			});
		ApplicationSectionCreateService sut = CreateSutWithGuard(orderingGuard);
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(_ => {
				releasedAtFirstVerify ??= guardReleased;
				return """{"success":true,"rows":[]}""";
			});

		// Act
		Action act = () => sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "an absent section after the insert timed out is still a classified timeout failure");
		releasedAtFirstVerify.Should().BeTrue(
			because: "the recovery poll's first verify must run only AFTER the guard released the lock, so a concurrent same-app caller is not serialized behind the read-only poll (PR #1002 RC-2)");
	}

	private static IEnumerable<TestCaseData> InsertFailureClassificationCases() {
		yield return new TestCaseData(
				new TaskCanceledException("A task was canceled."),
				ApplicationSectionCreateFailureClass.CreatioTimeout)
			.SetName("CreateSection_Should_Classify_TaskCanceledException_As_CreatioTimeout");
		yield return new TestCaseData(
				new OperationCanceledException("The operation was canceled."),
				ApplicationSectionCreateFailureClass.CreatioTimeout)
			.SetName("CreateSection_Should_Classify_OperationCanceledException_As_CreatioTimeout");
		yield return new TestCaseData(
				new TimeoutException("The request timed out."),
				ApplicationSectionCreateFailureClass.CreatioTimeout)
			.SetName("CreateSection_Should_Classify_TimeoutException_As_CreatioTimeout");
		yield return new TestCaseData(
				new HttpRequestException("The connection could not be established."),
				ApplicationSectionCreateFailureClass.Transport)
			.SetName("CreateSection_Should_Classify_Bare_HttpRequestException_As_Transport");
		yield return new TestCaseData(
				new HttpRequestException("Internal server error.", null, HttpStatusCode.InternalServerError),
				ApplicationSectionCreateFailureClass.ServerError)
			.SetName("CreateSection_Should_Classify_HttpRequestException_500_As_ServerError");
		yield return new TestCaseData(
				new HttpRequestException("Service unavailable.", null, HttpStatusCode.ServiceUnavailable),
				ApplicationSectionCreateFailureClass.CreatioTimeout)
			.SetName("CreateSection_Should_Classify_Transient_HttpRequestException_503_As_CreatioTimeout");
		yield return new TestCaseData(
				new InvalidOperationException(
					"Request execution failed.",
					new WebException("The operation has timed out.", WebExceptionStatus.Timeout)),
				ApplicationSectionCreateFailureClass.CreatioTimeout)
			.SetName("CreateSection_Should_Classify_Wrapped_WebException_Timeout_Via_Chain_Walk");
		yield return new TestCaseData(
				new AggregateException(
					new HttpRequestException(
						"Send failed.",
						new SocketException((int)SocketError.ConnectionRefused))),
				ApplicationSectionCreateFailureClass.Transport)
			.SetName("CreateSection_Should_Classify_AggregateException_With_Nested_SocketException_As_Transport");
	}

	[TestCaseSource(nameof(InsertFailureClassificationCases))]
	[Description("Classifies the HttpClient-era and nested network failure shapes (.NET-Core transport) into the documented failure classes via the exception-chain walk.")]
	public void CreateSection_Should_Classify_Insert_Failure_Shapes(
		Exception insertException,
		ApplicationSectionCreateFailureClass expectedClass) {
		// Arrange
		SetUpInsertThrowingMocks(insertException);
		SetUpSectionReadbackMock("""{"success":true,"rows":[]}""");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
				because: "every network-shaped insert failure must surface as a classified failure")
			.Which.FailureClass.Should().Be(expectedClass,
				because: "the agent-facing retry decision depends on the exact failure class");
	}

	[Test]
	[Description("Clamps an env override whose millisecond equivalent exceeds int.MaxValue instead of overflowing.")]
	public void CreateSection_Should_Clamp_Insert_Timeout_When_EnvVar_Exceeds_Int_Range() {
		// Arrange
		Environment.SetEnvironmentVariable(
			ApplicationSectionCreateService.InsertTimeoutEnvironmentVariable, "3000000");
		SetUpInsertTimeoutCaptureMocks();
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		act.Should().Throw<ApplicationSectionCreateException>(
			because: "the rejected insert should surface as a classified failure");
		_capturedInsertTimeout.Should().Be(int.MaxValue,
			because: "3,000,000 seconds in milliseconds exceeds int.MaxValue and must clamp, not overflow");
	}

	[Test]
	[Description("Classifies a JSON-null insert response as a server-error failure with an unknown section state instead of escaping unclassified with a dangling spinner.")]
	public void CreateSection_Should_Classify_Empty_Insert_Response_As_ServerError() {
		// Arrange
		SetUpInsertFailureMocks("null");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateNewEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "an empty insert response is a classified server-error failure")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
			because: "the server replied, but not with the insert acknowledgement contract");
		exception.SectionCreated.Should().BeNull(
			because: "an empty response leaves the actual insert outcome unknown");
		exception.Message.Should().Contain("empty",
			because: "the message must explain that the server returned an empty payload");
	}

	[Test]
	[Description("Classifies an HTTP protocol error from the insert as a server-error failure.")]
	public void CreateSection_Should_Throw_ServerError_Classified_Failure_When_Protocol_Error_Occurs() {
		// Arrange
		SetUpInsertThrowingMocks(new WebException("The remote server returned an error: (500) Internal Server Error.",
			WebExceptionStatus.ProtocolError));
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "an HTTP error response is a classified server-error failure")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
			because: "Creatio replied with an error, so retrying the same arguments will likely fail again");
		exception.SectionCreated.Should().BeFalse(
			because: "an HTTP-level rejection happens before the insert is processed");
	}

	[Test]
	[Description("Classifies a non-JSON (HTML) insert response as a server-error failure with an unknown section state.")]
	public void CreateSection_Should_Throw_ServerError_Classified_Failure_When_Response_Is_Html() {
		// Arrange
		SetUpInsertFailureMocks("<html><body>Server Error</body></html>");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateNewEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "an HTML body instead of the insert acknowledgement is a classified server-error failure")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
			because: "a non-JSON response means the server is misconfigured or in a broken state");
		exception.SectionCreated.Should().BeNull(
			because: "an unexpected response body leaves the actual insert outcome unknown");
		exception.Message.Should().Contain("non-JSON",
			because: "the message must explain that the server returned an unexpected payload");
	}

	[Test]
	[Description("Classifies a rejected insert (success=false) as a server-error failure while preserving the actionable message.")]
	public void CreateSection_Should_Classify_Rejected_Insert_As_ServerError() {
		// Arrange
		SetUpInsertFailureMocks("""{"success":false,"errorInfo":{"message":"Cannot insert duplicate key row"}}""");
		// Act
		Action act = () => _sut.CreateSection("sandbox", CreateNewEntityRequest());
		// Assert
		ApplicationSectionCreateException exception = act.Should().Throw<ApplicationSectionCreateException>(
				because: "a rejected insert is a classified server-error failure")
			.Which;
		exception.FailureClass.Should().Be(ApplicationSectionCreateFailureClass.ServerError,
			because: "Creatio explicitly rejected the insert");
		exception.SectionCreated.Should().BeFalse(
			because: "an explicit rejection guarantees the section was not created");
		exception.RetryGuidance.Should().Contain("list-app-sections",
			because: "the agent should inspect existing sections instead of blind-retrying a rejected insert");
	}

	[Test]
	[Description("Maps the Contention failure class to the kebab-case 'contention' wire value while the other classes keep their existing wire values (ENG-93089 AC-07).")]
	[TestCase(ApplicationSectionCreateFailureClass.Contention, "contention")]
	[TestCase(ApplicationSectionCreateFailureClass.Transport, "transport")]
	[TestCase(ApplicationSectionCreateFailureClass.CreatioTimeout, "creatio-timeout")]
	[TestCase(ApplicationSectionCreateFailureClass.ServerError, "server-error")]
	public void ToWireValue_ShouldReturnKebabCaseWireValue_ForEveryFailureClass(
		ApplicationSectionCreateFailureClass failureClass,
		string expectedWireValue) {
		// Act
		string wireValue = failureClass.ToWireValue();

		// Assert
		wireValue.Should().Be(expectedWireValue,
			because: "each failure class must surface a stable kebab-case error-class on the MCP envelope");
	}

	private int? _capturedInsertTimeout;

	private void ArrangePrediction(AppTargetPackagePrediction prediction) =>
		_appTargetPackageResolver.Predict(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<ISysSettingsManager>(), Arg.Any<string>())
			.Returns(prediction);

	// NSubstitute assertions take no reason; the refusal tests document theirs in the [Description].
	private void AssertNoSectionInsertWasSent() =>
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
				&& body.Contains("\"columnValues\"", StringComparison.Ordinal)),
			Arg.Any<int>());

	[Test]
	[Description("ENG-107381 CAP-01: a package-name that is not the package the platform would use is refused before any insert, and the error names the predicted package and says clio does not switch the current package.")]
	public void CreateSection_ShouldRefuseBeforeInsert_WhenRequestedPackageIsNotPredicted() {
		// Arrange
		SetUpCommonReadMocks();
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.Current, "cur-uid", "UsrEng107381", []));
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "Work" };

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.Where(exception => exception.Message.Contains("'Work'", StringComparison.Ordinal)
					&& exception.Message.Contains("'UsrEng107381'", StringComparison.Ordinal)
					&& exception.Message.Contains("does not change an application's current package", StringComparison.Ordinal),
				because: "the refusal must name the requested package, the package the platform uses, and the Application Hub precondition");
		AssertNoSectionInsertWasSent();
	}

	[Test]
	[Description("Refuses a requested package without sending an insert when the predicted package changes during preparation.")]
	public void CreateSection_ShouldRefuseBeforeInsert_WhenPredictedPackageChangesDuringPreparation() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_appTargetPackageResolver.Predict(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<ISysSettingsManager>(), Arg.Any<string>())
			.Returns(
				new AppTargetPackagePrediction(AppTargetPackageKind.Current, "pkg-uid", "UsrOrdersApp", []),
				new AppTargetPackagePrediction(AppTargetPackageKind.Current, "other-uid", "UsrOther", []));
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "UsrOrdersApp" };

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<InvalidOperationException>(because: "the fresh prediction no longer matches the requested package")
			.WithMessage("*cannot be created in package 'UsrOrdersApp'*would use package 'UsrOther'*",
				because: "the second check must report the same refusal as the first check with the updated package");
		_applicationInfoService.Received(1).GetApplicationInfo("sandbox", null, "UsrOrdersApp",
			new AppPackageReference("pkg-uid", "UsrOrdersApp"));
		AssertNoSectionInsertWasSent();
	}

	[Test]
	[Description("ENG-107381 CAP-01: a package-name is refused before any insert when the platform would create a new package, and the error says so.")]
	public void CreateSection_ShouldRefuseBeforeInsert_WhenPlatformWouldCreateNewPackage() {
		// Arrange
		SetUpCommonReadMocks();
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.NewPackage, null, null, []));
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "Work" };

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*new package would be created*",
				because: "a non-deterministic outcome can never satisfy a named package");
		AssertNoSectionInsertWasSent();
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(
			default(string)!, default, default, default(AppPackageReference)!);
	}

	[Test]
	[Description("ENG-107381 CAP-01: an ambiguous prediction refuses a package-name and lists the candidate packages.")]
	public void CreateSection_ShouldRefuseBeforeInsert_WhenPredictionIsAmbiguous() {
		// Arrange
		SetUpCommonReadMocks();
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.Ambiguous, null, null,
			["UsrAlpha", "UsrBeta"]));
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "UsrAlpha" };

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.Where(exception => exception.Message.Contains("'UsrAlpha', 'UsrBeta'", StringComparison.Ordinal),
				because: "the caller must see every package the platform could pick");
		AssertNoSectionInsertWasSent();
	}

	[Test]
	[Description("ENG-107381: a package-name equal (case-insensitively) to the predicted package is accepted; the insert body carries no PackageId, and the before snapshot is scoped to the predicted package.")]
	public void CreateSection_ShouldCreateWithoutPackageId_WhenRequestedPackageIsPredicted() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		string? insertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
					&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
					&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				insertBody = callInfo.ArgAt<string>(1);
				return """{"success":true}""";
			});
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "usrordersapp" };

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", request);

		// Assert
		insertBody.Should().NotBeNull(because: "a matching package-name must not block the insert");
		insertBody.Should().NotContain("\"PackageId\"",
			because: "the platform ignores PackageId on the insert, so clio no longer pretends to choose the package");
		result.PackageName.Should().Be("UsrOrdersApp", because: "the section landed in the predicted package");
		result.Warnings.Should().BeNullOrEmpty(because: "nothing unexpected happened");
		_applicationInfoService.Received().GetApplicationInfo("sandbox", null, "UsrOrdersApp",
			new AppPackageReference("pkg-uid", "UsrOrdersApp"));
	}

	[Test]
	[Description("ENG-107381 CAP-02: the result reports the package read from the SysModuleEntity_<Code> binding, and the section's package-id is that package's UId, not the empty readback value.")]
	public void CreateSection_ShouldReportLandingPackage_WhenBindingNamesIt() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				"UsrOrders", Arg.Any<string>(), "pkg-uid", Arg.Any<int>())
			.Returns(new AppPackageReference("land-uid", "UsrEng107381"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.PackageUId.Should().Be("land-uid", because: "the binding is the ground truth for where the section landed");
		result.PackageName.Should().Be("UsrEng107381", because: "the binding is the ground truth for where the section landed");
		result.Section.PackageId.Should().Be("land-uid",
			because: "the ApplicationSection readback returns an empty PackageId, so the binding's package is reported instead");
		_applicationInfoService.Received().GetApplicationInfo("sandbox", null, "UsrOrdersApp",
			new AppPackageReference("land-uid", "UsrEng107381"));
	}

	[Test]
	[Description("ENG-107381 CAP-02: an app with no editable package is created against an empty before snapshot, and the result warns that Creatio created a new package.")]
	public void CreateSection_ShouldWarnAboutCreatedPackage_WhenPredictionIsNewPackage() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.NewPackage, null, null, []));
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns(new AppPackageReference("new-uid", "UsrPackagesApp"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.PackageName.Should().Be("UsrPackagesApp", because: "the new package holds the section's bindings");
		result.Warnings.Should().Contain(warning => warning.Contains("created package 'UsrPackagesApp'", StringComparison.Ordinal),
			because: "the caller must learn that the platform created a package as a side effect");
		_applicationInfoService.Received(1).GetApplicationInfo("sandbox", null, "UsrOrdersApp",
			Arg.Any<AppPackageReference>());
	}

	[Test]
	[Description("ENG-107381: when Creatio stores a section code different from the one clio sent (a platform-entity section stores the entity name, ENG-88782), the landing package is found through SysModuleEntity_<stored code>.")]
	public void CreateSection_ShouldFindLandingPackageByStoredCode_WhenStoredCodeDiffersFromSentCode() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"Orders","Code":"Contact","Description":null,"EntitySchemaName":"UsrOrders","PackageId":"00000000-0000-0000-0000-000000000000","SectionSchemaUId":"s","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns((AppPackageReference?)null);
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				"Contact", Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns(new AppPackageReference("stored-uid", "UsrStored"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.PackageName.Should().Be("UsrStored",
			because: "the binding is named after the code Creatio stored, which is read back before the lookup");
		result.Warnings.Should().BeNullOrEmpty(because: "the landing package was confirmed, not guessed");
	}

	[Test]
	[Description("ENG-107381: when the section's binding never appears, the last poll attempt reports the predicted package with a warning instead of failing a committed create.")]
	public void CreateSection_ShouldReportPredictedPackageWithWarning_WhenBindingIsNeverFound() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns((AppPackageReference?)null);
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp").Returns(CreateBeforeInfo());

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.PackageName.Should().Be("UsrOrdersApp", because: "the predicted package is the best available answer");
		result.Warnings.Should().Contain(warning => warning.Contains("could not be confirmed", StringComparison.Ordinal),
			because: "the caller must know the reported package is a prediction, not a readback");
	}

	[Test]
	[Description("A committed section create succeeds with a warning and clears the navigation cache when neither prediction nor the binding identifies a landing package.")]
	public void CreateSection_ShouldSucceedWithoutPackage_WhenPredictionIsAmbiguousAndBindingIsNeverFound() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.Ambiguous, null, null,
			["UsrAlpha", "UsrBeta"]));
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns((AppPackageReference?)null);

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Section.Code.Should().Be("UsrOrders", because: "the committed section is still returned");
		result.PackageUId.Should().BeEmpty(because: "the landing package could not be identified");
		result.PackageName.Should().BeEmpty(because: "no package name could be confirmed or predicted");
		result.Section.PackageId.Should().BeNull(because: "the section readback cannot identify its package either");
		result.Entity.Should().BeNull(because: "the package-scoped entity was not loaded");
		result.Pages.Should().BeEmpty(because: "the package-scoped pages were not loaded");
		result.Warnings.Should().Contain(warning => warning.Contains("Section 'UsrOrders' was created", StringComparison.Ordinal)
				&& warning.Contains("binding 'SysModuleEntity_UsrOrders' was not found", StringComparison.Ordinal)
				&& warning.Contains("could not be confirmed", StringComparison.Ordinal),
			because: "the caller must know the section exists even though its binding and package could not be confirmed");
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(
			default(string)!, default, default, default(AppPackageReference)!);
		_navigationCacheResetter.Received(1).TryReset(_applicationClient, _environmentSettings);
	}

	[Test]
	[Description("ENG-107381: when both the prediction and the post-insert binding lookup fail to read the restricted SysPackage* tables, the committed create succeeds with a warning instead of a readback failure.")]
	public void CreateSection_ShouldSucceedWithWarning_WhenPredictionAndBindingReadbackBothFail() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePredictionFailure(new InvalidOperationException("SelectQuery failed: Access denied to SysPackageInInstalledApp"));
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns<AppPackageReference?>(_ =>
				throw new InvalidOperationException("SelectQuery failed: Access denied to SysPackageInInstalledApp"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Section.Code.Should().Be("UsrOrders", because: "the section is committed, so the create must not fail");
		result.PackageUId.Should().BeEmpty(because: "neither the prediction nor the binding identified a package");
		result.PackageName.Should().BeEmpty(because: "no package name could be confirmed or predicted");
		result.Warnings.Should().Contain(warning => warning.Contains("could not be predicted", StringComparison.Ordinal),
			because: "the failed prediction is still reported");
		result.Warnings.Should().Contain(warning =>
				warning.Contains("binding 'SysModuleEntity_UsrOrders' could not be read", StringComparison.Ordinal)
				&& warning.Contains("Access denied to SysPackageInInstalledApp", StringComparison.Ordinal)
				&& warning.Contains("could not be confirmed", StringComparison.Ordinal),
			because: "the caller must learn the binding read failed and the package is unconfirmed");
		_navigationCacheResetter.Received(1).TryReset(_applicationClient, _environmentSettings);
	}

	[Test]
	[Description("ENG-107381: when the section lands in a package other than the requested package-name (the current package changed between prediction and insert), the committed create succeeds with a warning saying so.")]
	public void CreateSection_ShouldWarn_WhenSectionLandsOutsideRequestedPackage() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns(new AppPackageReference("other-uid", "UsrOther"));
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "UsrOrdersApp" };

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", request);

		// Assert
		result.PackageName.Should().Be("UsrOther", because: "the binding says where the section really is");
		result.Warnings.Should().Contain(warning => warning.Contains("not in the requested package 'UsrOrdersApp'", StringComparison.Ordinal),
			because: "the section exists and cannot be moved, so the mismatch is reported rather than thrown");
	}

	[Test]
	[Description("ENG-107381: the settings-based overload predicts and reads app identity through the settings-based overloads only, never the name-based ones.")]
	public void CreateSection_ShouldUseSettingsBasedReads_WhenCalledWithEnvironmentSettings() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		_applicationInfoService.GetApplicationInfo(_environmentSettings, null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo());

		// Act
		_ = _sut.CreateSection(_environmentSettings, CreateReuseEntityRequest());

		// Assert
		_applicationInfoService.Received(1).FindApplicationId(_environmentSettings, "UsrOrdersApp");
		_applicationInfoService.DidNotReceiveWithAnyArgs().FindApplicationId(default(string)!, default!);
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(
			default(string)!, default, default, default(AppPackageReference)!);
	}

	private void ArrangePredictionFailure(Exception predictionException) =>
		_appTargetPackageResolver.Predict(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<ISysSettingsManager>(), Arg.Any<string>())
			.Returns<AppTargetPackagePrediction>(_ => throw predictionException);

	[Test]
	[Description("ENG-107381: without package-name a failed, non-retryable prediction does not block the create: the section is created against an empty before-snapshot, and the result warns that the package could not be predicted.")]
	public void CreateSection_ShouldCreateWithWarning_WhenPredictionFailsWithoutPackageName() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePredictionFailure(new InvalidOperationException("SelectQuery failed: Access denied to SysPackageInInstalledApp"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Section.Code.Should().Be("UsrOrders", because: "a failed prediction must not block the section create");
		result.PackageName.Should().Be("UsrOrdersApp", because: "the package is reported from the section's data binding");
		result.Warnings.Should().Contain(warning => warning.Contains("could not be predicted", StringComparison.Ordinal)
				&& warning.Contains("Access denied to SysPackageInInstalledApp", StringComparison.Ordinal),
			because: "the caller must learn why the package was not predicted");
		// Only the after-snapshot of the landing package is loaded; the before-snapshot is the empty one.
		_applicationInfoService.Received(1).GetApplicationInfo("sandbox", null, "UsrOrdersApp",
			Arg.Any<AppPackageReference>());
		_applicationInfoService.Received(1).GetApplicationInfo("sandbox", null, "UsrOrdersApp",
			new AppPackageReference("pkg-uid", "UsrOrdersApp"));
	}

	[Test]
	[Description("ENG-107381: with package-name a failed prediction is a refusal before any insert, because the requested package cannot be confirmed.")]
	public void CreateSection_ShouldRefuseBeforeInsert_WhenPredictionFailsWithPackageName() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePredictionFailure(new InvalidOperationException("SelectQuery failed: Access denied to SysPackageInInstalledApp"));
		ApplicationSectionCreateRequest request = CreateReuseEntityRequest() with { PackageName = "UsrOrdersApp" };

		// Act
		Action action = () => _sut.CreateSection("sandbox", request);

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
				because: "a package-name that cannot be checked against the platform's choice must not be inserted")
			.Which;
		exception.Should().NotBeOfType<ApplicationSectionCreateException>(
			because: "the prediction failure itself is rethrown, not wrapped as a retryable preparation failure");
		exception.Message.Should().Contain("Access denied to SysPackageInInstalledApp",
			because: "the caller must see why the requested package could not be checked");
		AssertNoSectionInsertWasSent();
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(
			default(string)!, default, default, default(AppPackageReference)!);
	}

	[Test]
	[Description("ENG-107381: a retryable prediction failure (a timeout) is not downgraded to a warning: it fails as a side-effect-free preparation failure before any insert.")]
	public void CreateSection_ShouldFailAsPreparationFailure_WhenPredictionFailsWithRetryableError() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePredictionFailure(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));

		// Act
		Action action = () => _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		action.Should().Throw<ApplicationSectionCreateException>(
				because: "a transient failure must be retried by the caller, not hidden behind a warning")
			.Where(exception => exception.FailureClass == ApplicationSectionCreateFailureClass.CreatioTimeout
				&& exception.SectionCreated == false
				&& exception.Message.Contains("preparation step failed", StringComparison.Ordinal));
		AssertNoSectionInsertWasSent();
	}

	[Test]
	[Description("ENG-107381: with an ambiguous prediction the before-snapshot is empty, so the result keeps only the section's own <code>_ pages and finds the section entity by the section code, not the first entity of the landing package.")]
	public void CreateSection_ShouldReturnOnlySectionContent_WhenPredictionIsAmbiguousAndBindingIsFound() {
		// Arrange
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.Ambiguous, null, null,
			["UsrAlpha", "UsrBeta"]));
		SetUpNewEntityCreateWithoutEntityReadback();
		AppPackageReference landingPackage = new("land-uid", "UsrAlpha");
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns(landingPackage);
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp", landingPackage)
			.Returns(new ApplicationInfoResult(
				"land-uid", "UsrAlpha",
				[
					new ApplicationEntityInfoResult("existing-entity-uid", "UsrInvoices", "Invoices", []),
					new ApplicationEntityInfoResult("entity-uid", "UsrOrders", "Orders", [])
				],
				[
					new PageListItem { SchemaName = "UsrInvoices_FormPage", UId = "page-existing", PackageName = "UsrAlpha" },
					new PageListItem { SchemaName = "UsrOrders_FormPage", UId = "page-form", PackageName = "UsrAlpha" },
					new PageListItem { SchemaName = "UsrOrders_ListPage", UId = "page-list", PackageName = "UsrAlpha" }
				],
				"app-id", "Orders App", "UsrOrdersApp", "8.3.0"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateNewEntityRequest() with {
			Code = "UsrOrders"
		});

		// Assert
		result.PackageName.Should().Be("UsrAlpha", because: "the binding names the landing package");
		result.Entity.Should().NotBeNull(because: "the section entity is in the landing package");
		result.Entity!.Name.Should().Be("UsrOrders",
			because: "the empty before-snapshot cannot tell entities apart, so the section code names the entity");
		result.Pages.Select(page => page.SchemaName).Should().BeEquivalentTo(
			["UsrOrders_FormPage", "UsrOrders_ListPage"],
			because: "pre-existing pages of the landing package are not the section's pages");
	}

	[Test]
	[Description("ENG-107381: with a NewPackage prediction the empty before-snapshot is exact, so every page of the new package is reported without the <code>_ prefix filter.")]
	public void CreateSection_ShouldReturnAllPagesOfNewPackage_WhenPredictionIsNewPackage() {
		// Arrange
		SetUpSuccessfulCreateWithReadbackCapture();
		ArrangePrediction(new AppTargetPackagePrediction(AppTargetPackageKind.NewPackage, null, null, []));
		AppPackageReference landingPackage = new("new-uid", "UsrPackagesApp");
		_appTargetPackageResolver.FindSectionPackage(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(),
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>())
			.Returns(landingPackage);
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp", landingPackage)
			.Returns(new ApplicationInfoResult(
				"new-uid", "UsrPackagesApp",
				[new ApplicationEntityInfoResult("entity-uid", "UsrOrders", "Orders", [])],
				[
					new PageListItem { SchemaName = "UsrOrders_FormPage", UId = "page-form", PackageName = "UsrPackagesApp" },
					new PageListItem { SchemaName = "UsrPackagesApp_Home", UId = "page-home", PackageName = "UsrPackagesApp" }
				],
				"app-id", "Orders App", "UsrOrdersApp", "8.3.0"));

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection("sandbox", CreateReuseEntityRequest());

		// Assert
		result.Entity!.Name.Should().Be("UsrOrders", because: "the reused entity is named by the request");
		result.Pages.Select(page => page.SchemaName).Should().BeEquivalentTo(
			["UsrOrders_FormPage", "UsrPackagesApp_Home"],
			because: "everything in a package the platform just created was created by this section");
	}

	private void SetUpNewEntityCreateWithoutEntityReadback() {
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
					&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
					&& !body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
		// The readback carries no EntitySchemaName, so the result must find the entity without it.
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
					&& body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":null,"PackageId":"00000000-0000-0000-0000-000000000000","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal)
					&& body.Contains("\"columnValues\"", StringComparison.Ordinal)
					&& body.Contains("\"IconBackground\"", StringComparison.Ordinal)
					&& body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	private static ApplicationSectionCreateRequest CreateReuseEntityRequest() =>
		new(
			"UsrOrdersApp",
			"Orders",
			"Order workspace",
			"UsrOrders",
			WithMobilePages: false);

	private static ApplicationSectionCreateRequest CreateNewEntityRequest() =>
		new(
			"UsrOrdersApp",
			"Orders",
			"Order workspace",
			EntitySchemaName: null,
			WithMobilePages: false);

	private static ApplicationInfoResult CreateBeforeInfo() =>
		new(
			"pkg-uid",
			"UsrOrdersApp",
			[],
			[],
			"app-id",
			"Orders App",
			"UsrOrdersApp",
			"8.3.0");

	private void SetUpCommonReadMocks() {
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		StubExistingEntitySchema("UsrOrders");
	}

	private void SetUpInsertTimeoutCaptureMocks() {
		SetUpCommonReadMocks();
		_capturedInsertTimeout = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedInsertTimeout = callInfo.ArgAt<int>(2);
				return """{"success":false,"errorInfo":{"message":"Rejected"}}""";
			});
	}

	private string? _capturedInsertBody;

	private int? _capturedReadbackTimeout;

	private void SetUpInsertThrowingMocks(Exception insertException) {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedInsertBody = callInfo.ArgAt<string>(1);
				throw insertException;
			});
	}

	private string ExtractGeneratedSectionId() {
		_capturedInsertBody.Should().NotBeNull(
			because: "the insert stub must have captured the insert body before the readback is built");
		using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(_capturedInsertBody!);
		return document.RootElement
			.GetProperty("columnValues")
			.GetProperty("items")
			.GetProperty("Id")
			.GetProperty("parameter")
			.GetProperty("value")
			.GetString()!;
	}

	private void SetUpSectionReadbackMock(string responseJson) {
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(responseJson);
	}

	private void SetUpTimedOutInsertWithReadbackMocks() {
		SetUpInsertThrowingMocks(new WebException("The operation has timed out.", WebExceptionStatus.Timeout));
		// The readback row carries the section id generated inside the service for this call,
		// captured from the insert body, so the Id-based verification can recognize it.
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedReadbackTimeout = callInfo.ArgAt<int>(2);
				return $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""";
			});
		// LoadCreatedSection re-reads the app info and persists the icon background after recovery;
		// the recovery readback runs bounded, so the update stub must accept the explicit timeout.
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	private void SetUpSuccessfulCreateWithReadbackCapture() {
		_capturedReadbackTimeout = null;
		ApplicationEntityInfoResult entity = new("entity-uid", "UsrOrders", "Orders", []);
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ApplicationInfoResult afterInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity],
			[new PageListItem {
				SchemaName = "UsrOrders_FormPage", UId = "page-new", PackageName = "UsrOrdersApp", ParentSchemaName = "BasePageV2"
			}],
			"app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		StubExistingEntitySchema("UsrOrders");
		// Insert succeeds (reuse-entity payload carries EntitySchemaName, no filters).
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"EntitySchemaName\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
		// Success-path readback (SectionSchemaUId select) — capture the timeout that reaches it.
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns(callInfo => {
				_capturedReadbackTimeout = callInfo.ArgAt<int>(2);
				return """{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""";
			});
		// Icon-background UpdateQuery runs on the same readback budget, so it must accept any timeout.
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	private void SetUpInsertFailureMocks(string insertResponseJson) {
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns(insertResponseJson);
	}

	// Insert always returns the detail-less contention rejection; the section readback either shows the
	// section (verified visible → recovered via readback, no retry) or is empty (verified absent → one retry,
	// which also stays detail-less → classified contention). Used by the ENG-93089 AC-03/AC-06 tests.
	private void SetUpDetailLessInsertWithReadback(bool sectionVisibleOnVerify) {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedInsertBody = callInfo.ArgAt<string>(1);
				return """{"success":false}""";
			});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		if (sectionVisibleOnVerify) {
			_applicationClient.ExecutePostRequest(
					Arg.Any<string>(),
					Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
						body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
					Arg.Any<int>())
				.Returns(_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
			_applicationClient.ExecutePostRequest(
					Arg.Any<string>(),
					Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
						body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
						body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
						body.Contains("\"filters\"", StringComparison.Ordinal)),
					Arg.Any<int>())
				.Returns("""{"success":true}""");
		} else {
			_applicationClient.ExecutePostRequest(
					Arg.Any<string>(),
					Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
						body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
					Arg.Any<int>())
				.Returns("""{"success":true,"rows":[]}""");
		}
	}

	// First insert returns the detail-less contention rejection; the bounded settle+poll verify (F4, up to
	// 3 attempts) finds the section absent throughout the pre-retry window, so clio retries once, the second
	// insert succeeds, and the outside readback then returns the created section.
	// Used by the ENG-93089 AC-04 recovery test.
	private void SetUpDetailLessThenSuccessfulInsertWithReadback() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":false}""";
				},
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":true}""";
				});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		// The settle+poll verify makes up to ContentionVerifyAttempts (3) calls before the retry; all must
		// report the section absent. Only the readback that runs AFTER the successful retry (the 4th call
		// onwards, which NSubstitute repeats) returns the created section by its generated id.
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	// First insert returns the detail-less contention rejection; the bounded settle+poll verify (3 attempts)
	// finds the section absent, so clio retries once — but the RETRY insert returns a DETAILED server
	// rejection (a duplicate/constraint error) because insert #1 actually committed and answered detail-less.
	// The section becomes visible on the FIX B re-verify (4th readback onward), so the terminal ServerError is
	// swallowed and the outside readback returns the created section. Used by the ENG-93089 FIX B test.
	private void SetUpDetailLessThenServerErrorInsertWithVisibleSection() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":false}""";
				},
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":false,"errorInfo":{"message":"Section with this code already exists"}}""";
				});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		// The pre-retry settle+poll verify makes up to 3 calls (all absent); the FIX B re-verify after the
		// retry's terminal ServerError (the 4th call onward, which NSubstitute repeats) finds the section by
		// its generated id, and the outside readback then returns it.
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	// A SectionSchemaUId select whose success=false makes SelectQueryHelper.ExecuteSelectQuery fail, so
	// TryVerifySectionExists returns null (verification could not answer) — the "unknown" verify outcome.
	private const string VerifyReadbackFailedJson =
		"""{"success":false,"errorInfo":{"message":"Verification failed"}}""";

	// Both inserts abort detail-lessly; the pre-retry settle (3 calls) sees the section absent, but the
	// post-retry re-verify (4th SectionSchemaUId call onward, which NSubstitute repeats) finds the section by
	// its generated id, so clio recovers via readback with NO third insert. Used by leg-1 (#3595964463).
	private void SetUpBothInsertsDetailLessThenVisibleOnPostRetryVerify() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedInsertBody = callInfo.ArgAt<string>(1);
				return """{"success":false}""";
			});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	// Insert #1 aborts detail-lessly; the retry insert returns a DETAILED ServerError, and every verify (the
	// pre-retry settle AND the post-ServerError re-verify) reports the section absent, so the terminal
	// ServerError is genuine and must be rethrown unchanged. Used by leg-2 (#3595964463).
	private void SetUpDetailLessThenServerErrorInsertWithAbsentSection() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":false}""";
				},
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":false,"errorInfo":{"message":"Section with this code already exists"}}""";
				});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
	}

	// Both inserts abort detail-lessly; the pre-retry settle (3 calls) proves the section absent, but the
	// post-retry re-verify (4th SectionSchemaUId call onward) FAILS (error response → null), so clio throws
	// the classified contention failure with section-created=null. Used by leg-3 (#3595964463).
	private void SetUpBothInsertsDetailLessThenNullPostRetryVerify() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedInsertBody = callInfo.ArgAt<string>(1);
				return """{"success":false}""";
			});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => VerifyReadbackFailedJson);
	}

	// Insert aborts detail-lessly; the FIRST settle attempt reports the section absent, but the SECOND (and
	// later) attempt finds it by its generated id, so the pre-retry settle returns visible and clio recovers
	// with NO retry (exactly 1 insert). Used by leg-4 (#3595964463).
	private void SetUpDetailLessInsertVisibleOnSecondSettleAttempt() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				_capturedInsertBody = callInfo.ArgAt<string>(1);
				return """{"success":false}""";
			});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	// Insert #1 aborts detail-lessly; the pre-retry settle sees [absent, absent, error] = [false, false, null].
	// The #3595964299 fix makes that return false (definitive absence seen), so the retry proceeds; insert #2
	// succeeds and the outside readback (4th SectionSchemaUId call onward) returns the created section.
	private void SetUpDetailLessThenSuccessWithAbsentAbsentErrorPreRetryVerify() {
		SetUpCommonReadMocks();
		_capturedInsertBody = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":false}""";
				},
				callInfo => {
					_capturedInsertBody = callInfo.ArgAt<string>(1);
					return """{"success":true}""";
				});
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(CreateBeforeInfo(), CreateBeforeInfo());
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(
				_ => """{"success":true,"rows":[]}""",
				_ => """{"success":true,"rows":[]}""",
				_ => VerifyReadbackFailedJson,
				_ => $$"""{"success":true,"rows":[{"Id":"{{ExtractGeneratedSectionId()}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
	}

	private void SetUpPrefixTestMocks(string expectedCode) {
		ApplicationEntityInfoResult entity = new("entity-uid", expectedCode, "TestSection", []);
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ApplicationInfoResult afterInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity],
			[new PageListItem { SchemaName = $"{expectedCode}_FormPage", UId = "page-new", PackageName = "UsrOrdersApp", ParentSchemaName = "BasePageV2" }],
			"app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"Code\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)))
			.Returns($$$"""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"TestSection","Code":"{{{expectedCode}}}","Description":"","EntitySchemaName":"{{{expectedCode}}}","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":"195785B4-F55A-4E72-ACE3-6480B54C8FA5"}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");
	}

	[Test]
	[Description("Fails fast with an actionable error pointing at --code when the caption has no Latin characters and no explicit code is supplied, instead of sending an invalid non-ASCII section code that Creatio silently rejects.")]
	public void CreateSection_Should_Throw_Actionable_Error_When_Caption_Has_No_Latin_Characters_And_No_Code() {
		// Arrange
		// A uk-UA profile makes the Cyrillic caption valid, so the code-generation guidance (not the
		// caption-script guard) is what fails when no explicit Latin code can be derived.
		ICaptionCultureResolver ukResolver = Substitute.For<ICaptionCultureResolver>();
		ukResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("uk-UA");
		ApplicationSectionCreateService sut = CreateSutWithResolver(ukResolver);
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo);

		// Act
		Action action = () => sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Контакти"));

		// Assert
		ArgumentException exception = action.Should().Throw<ArgumentException>(
			because: "a non-Latin caption cannot produce a valid section code and must fail with guidance instead of an opaque server rejection").Which;
		exception.Message.Should().Contain("--code",
			because: "the message must tell the caller to provide an explicit code");
		exception.Message.Should().Contain("Контакти",
			because: "the message should name the caption that could not be converted to a code");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Uses the explicit code (with the environment prefix ensured) for the section code when the caption is non-Latin, so the section is created with a valid Latin code while the caption stays localized.")]
	public void CreateSection_Should_Use_Explicit_Code_When_Caption_Is_Non_Latin() {
		// Arrange
		// A uk-UA profile makes the Cyrillic caption valid; this test covers the explicit-code path,
		// not the caption-script guard.
		ICaptionCultureResolver ukResolver = Substitute.For<ICaptionCultureResolver>();
		ukResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("uk-UA");
		ApplicationSectionCreateService sut = CreateSutWithResolver(ukResolver);
		SetUpPrefixTestMocks("UsrContacts");

		// Act
		ApplicationSectionCreateResult result = sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Контакти",
				Code: "Contacts"));

		// Assert
		result.Section.Code.Should().Be("UsrContacts",
			because: "the explicit code must be prefixed with the environment schema-name prefix and used verbatim for the section code");
	}

	[Test]
	[Description("Rejects an explicit code that is not a valid Latin identifier before any remote call, so an invalid override fails clearly instead of being silently rejected by the server.")]
	public void CreateSection_Should_Reject_Invalid_Explicit_Code() {
		// Arrange
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo);

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Contacts",
				Code: "Контакти"));

		// Assert
		ArgumentException exception = action.Should().Throw<ArgumentException>(
			because: "an explicit code that is not a Latin identifier must be rejected with a clear validation error").Which;
		exception.Message.Should().Contain("invalid",
			because: "the message must state that the supplied code is invalid");
		exception.Message.Should().Contain("Latin",
			because: "the message must explain that section codes must be Latin identifiers");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Throws a clear, non-silent error before any insert when --entity-schema-name targets an object that does not exist, instead of letting the section insert fail opaquely.")]
	public void CreateSection_Should_Throw_When_Existing_Entity_Does_Not_Exist() {
		// Arrange
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp")
			.Returns(beforeInfo);
		StubRandomIcon();
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		Action action = () => _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Ghosts",
				EntitySchemaName: "UsrDoesNotExist"));

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>(
			because: "targeting a non-existent existing object must fail with a clear error instead of an opaque insert rejection").Which;
		exception.Message.Should().Contain("does not exist",
			because: "the message must state that the requested object was not found");
		exception.Message.Should().Contain("UsrDoesNotExist",
			because: "the message must name the missing object so the caller can correct the request");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Does not double-prefix an explicit code that already starts with the environment prefix in canonical casing.")]
	public void CreateSection_Should_Not_Double_Prefix_When_Code_Already_Starts_With_Prefix() {
		// Arrange
		SetUpPrefixTestMocks("UsrContacts");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Contacts",
				Code: "UsrContacts"));

		// Assert
		result.Section.Code.Should().Be("UsrContacts",
			because: "a code that already begins with the canonical prefix must not get the prefix prepended again");
	}

	[Test]
	[Description("Re-canonicalizes prefix casing when the explicit code starts with the prefix in a different case, so --code usrContacts with prefix Usr yields UsrContacts.")]
	public void CreateSection_Should_Canonicalize_Prefix_Casing_When_Code_Has_Lowercase_Prefix() {
		// Arrange
		SetUpPrefixTestMocks("UsrContacts");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Contacts",
				Code: "usrContacts"));

		// Assert
		result.Section.Code.Should().Be("UsrContacts",
			because: "when the code starts with the prefix in the wrong case, the canonical casing from SchemaNamePrefix must be applied");
	}

	[Test]
	[Description("Salvages the ASCII digit fragment from a mixed caption (e.g. 'Контакти 2024') to produce a valid code, inserting an underscore after the prefix so the identifier does not start with a digit.")]
	public void CreateSection_Should_Salvage_ASCII_Digit_Fragment_From_Mixed_Caption() {
		// Arrange
		// A uk-UA profile makes the Cyrillic part of the caption valid; this test covers the
		// digit-salvage code-generation path, not the caption-script guard.
		ICaptionCultureResolver ukResolver = Substitute.For<ICaptionCultureResolver>();
		ukResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("uk-UA");
		ApplicationSectionCreateService sut = CreateSutWithResolver(ukResolver);
		SetUpPrefixTestMocks("Usr_2024");

		// Act
		ApplicationSectionCreateResult result = sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Контакти 2024"));

		// Assert
		result.Section.Code.Should().Be("Usr_2024",
			because: "the non-Latin word is dropped and the digit fragment '2024' is salvaged; an underscore is inserted after the prefix because the generated code would otherwise start with a digit");
	}

	[Test]
	[Description("Proceeds with the section insert when the entity existence probe throws unexpectedly, so a permissions or transport failure on the probe does not block creation.")]
	public void CreateSection_Should_Proceed_With_Insert_When_EntityExistenceProbe_Throws() {
		// Arrange
		ApplicationEntityInfoResult existingEntity = new("entity-uid", "UsrTaskStatus", "Task statuses", []);
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [existingEntity], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ApplicationInfoResult afterInfo = new(
			"pkg-uid", "UsrOrdersApp", [existingEntity], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrOrdersApp").Returns(beforeInfo, afterInfo);
		StubRandomIcon();
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)
				&& body.Contains("\"value\":\"UsrTaskStatus\"", StringComparison.Ordinal)))
			.Returns(_ => throw new InvalidOperationException("Simulated transport failure"));
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				!body.Contains("\"filters\"", StringComparison.Ordinal)),
			Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"Task statuses","Code":"UsrTaskStatus","Description":null,"EntitySchemaName":"UsrTaskStatus","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
				body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
				body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
				body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			"sandbox",
			new ApplicationSectionCreateRequest(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Task statuses",
				EntitySchemaName: "UsrTaskStatus"));

		// Assert
		result.Section.Code.Should().Be("UsrTaskStatus",
			because: "a transport failure in the existence probe must not block creation; the probe is best-effort and the insert must proceed");
	}

	[Test]
	[Description("Settings-based overload (ENG-93347 Story 6): rejects a null EnvironmentSettings with ArgumentNullException before any client factory or remote call is attempted.")]
	public void CreateSection_ShouldThrowArgumentNullException_WhenEnvironmentSettingsAreNull() {
		// Arrange
		EnvironmentSettings environmentSettings = null!;
		ApplicationSectionCreateRequest request = new(ApplicationCode: "UsrOrdersApp", Caption: "Orders");

		// Act
		Action action = () => _sut.CreateSection(environmentSettings, request);

		// Assert
		action.Should().Throw<ArgumentNullException>(
			because: "the settings-based overload must fail fast on a null tenant before any factory invocation");
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateEnvironmentClient(default!);
	}

	[Test]
	[Description("Settings-based overload (ENG-93347 Story 6, AC-03..AC-06): creates the section against the supplied settings without ever consulting ISettingsRepository, and routes ALL FOUR nested calls — the readback-culture resolution, the profile-validation culture resolution, the validation application-info read, and the polling application-info read — through the settings-based overloads, never the name-based ones.")]
	public void CreateSection_ShouldUseSettingsBasedNestedCalls_WhenEnvironmentSettingsSupplied() {
		// Arrange
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ApplicationEntityInfoResult entity = new("entity-uid", "UsrOrders", "Orders", []);
		ApplicationInfoResult afterInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity], [], "app-id", "Orders App", "UsrOrdersApp", "8.4.0");
		_applicationInfoService.GetApplicationInfo(_environmentSettings, null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		StubRandomIcon();
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":null,"EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":"#A6DE00","ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)))
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			_environmentSettings,
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "Orders"));

		// Assert
		result.ApplicationVersion.Should().Be("8.4.0",
			because: "the settings-based overload's polling readback must return the post-insert application context");
		_settingsRepository.DidNotReceiveWithAnyArgs().FindEnvironment(default);
		_settingsRepository.DidNotReceiveWithAnyArgs().GetEnvironment(default(EnvironmentOptions)!);
		_captionCultureResolver.Received(2).Resolve(_environmentSettings, null);
		_captionCultureResolver.DidNotReceiveWithAnyArgs().Resolve(default(EnvironmentOptions)!, default);
		_applicationInfoService.Received(2).GetApplicationInfo(_environmentSettings, null, "UsrOrdersApp");
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
	}

	[Test]
	[Description("Settings-based overload (ENG-93347 Story 6, AC-06): when the section insert times out but the section is already visible server-side, the timeout-recovery polling loop reads the application back through the settings-based GetApplicationInfo overload — never through the name-based one. The recovery readback matches the section by the generated request id, captured from the insert payload, so the verification-select genuinely proves the section is visible rather than short-circuiting on a fixed literal.")]
	public void CreateSection_ShouldPollThroughSettingsOverload_WhenInsertTimesOutWithSettingsSupplied() {
		// Arrange
		ApplicationInfoResult beforeInfo = new(
			"pkg-uid", "UsrOrdersApp", [], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ApplicationEntityInfoResult entity = new("entity-uid", "UsrOrders", "Orders", []);
		ApplicationInfoResult afterInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity], [], "app-id", "Orders App", "UsrOrdersApp", "8.4.0");
		_applicationInfoService.GetApplicationInfo(_environmentSettings, null, "UsrOrdersApp")
			.Returns(beforeInfo, afterInfo);
		StubRandomIcon();
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");
		string? capturedSectionId = null;
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					!body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(callInfo => {
				capturedSectionId = ExtractInsertedSectionId(callInfo.ArgAt<string>(1));
				throw new TaskCanceledException("A task was canceled.");
			});
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns(_ => $$"""{"success":true,"rows":[{"Id":"{{capturedSectionId}}","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":null,"EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":"#A6DE00","ClientTypeId":null}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Any<string>(),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal) &&
					body.Contains("\"columnValues\"", StringComparison.Ordinal) &&
					body.Contains("\"IconBackground\"", StringComparison.Ordinal) &&
					body.Contains("\"filters\"", StringComparison.Ordinal)),
				Arg.Any<int>())
			.Returns("""{"success":true}""");

		// Act
		ApplicationSectionCreateResult result = _sut.CreateSection(
			_environmentSettings,
			new ApplicationSectionCreateRequest(ApplicationCode: "UsrOrdersApp", Caption: "Orders"));

		// Assert
		result.ApplicationVersion.Should().Be("8.4.0",
			because: "timeout recovery on the settings-based path should return the created application once the settings-based readback resolves it");
		_applicationInfoService.Received(2).GetApplicationInfo(_environmentSettings, null, "UsrOrdersApp");
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
		_settingsRepository.DidNotReceiveWithAnyArgs().FindEnvironment(default);
	}

	private static string ExtractInsertedSectionId(string insertBody) {
		System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
			insertBody, "\"Id\":\\{\"expressionType\":2,\"parameter\":\\{\"dataValueType\":\\d+,\"value\":\"([^\"]+)\"\\}\\}",
			System.Text.RegularExpressions.RegexOptions.None, RegexTimeout);
		return match.Success ? match.Groups[1].Value : string.Empty;
	}

	private void StubRandomIcon() {
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""");
	}

	private void StubExistingEntitySchema(string entityName) {
		_applicationClient.ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)
				&& body.Contains($"\"value\":\"{entityName}\"", StringComparison.Ordinal)))
			.Returns($$"""{"success":true,"rows":[{"Name":"{{entityName}}"}]}""");
	}

	[Test]
	[Description("Detail-less InsertQuery rejections map to the retryable Contention class: empty/whitespace, the exact server sentinel with or without a trailing period, mixed case, and whitespace-padded all classify as detail-less so the reclassify/verify/retry recovery fires.")]
	[TestCase(null)]
	[TestCase("")]
	[TestCase("   ")]
	[TestCase("InsertQuery failed")]
	[TestCase("InsertQuery failed.")]
	[TestCase("insertquery failed")]
	[TestCase("INSERTQUERY FAILED.")]
	[TestCase("  InsertQuery failed.  ")]
	public void IsDetailLessInsertRejection_ShouldReturnTrue_WhenMessageIsDetailLess(string? serverMessage) {
		// Act
		bool result = ApplicationSectionCreateService.IsDetailLessInsertRejection(serverMessage);

		// Assert
		result.Should().BeTrue(
			because: $"'{serverMessage ?? "<null>"}' carries no distinguishing detail, so it must reclassify as retryable Contention — the load-bearing branch of ENG-93089");
	}

	[Test]
	[Description("A detailed or near-miss InsertQuery rejection stays a terminal ServerError: any message that is not exactly the server sentinel (with optional trailing period) must NOT be treated as detail-less contention, so a server rewording is caught here rather than in production.")]
	[TestCase("InsertQuery failed for schema UsrOrders")]
	[TestCase("InsertQuery failed: duplicate key")]
	[TestCase("Insert failed")]
	[TestCase("InsertQueryfailed")]
	[TestCase("Query failed")]
	[TestCase("Cannot insert duplicate key row")]
	[TestCase("Access denied")]
	[TestCase("Section with this code already exists")]
	public void IsDetailLessInsertRejection_ShouldReturnFalse_WhenMessageIsDetailed(string serverMessage) {
		// Act
		bool result = ApplicationSectionCreateService.IsDetailLessInsertRejection(serverMessage);

		// Assert
		result.Should().BeFalse(
			because: $"'{serverMessage}' carries a distinguishing detail (or is a near-miss of the sentinel), so it must stay a terminal ServerError, not retryable Contention");
	}

	[Test]
	[Description("The detail-less sentinel is the exact server-owned contract string, pinned so a change is a deliberate, reviewed edit.")]
	public void DetailLessInsertRejectionMessage_ShouldBeTheServerSentinel() {
		// Assert
		ApplicationSectionCreateService.DetailLessInsertRejectionMessage.Should().Be("InsertQuery failed",
			because: "this is the server-owned DataService InsertQuery detail-less message that gates the contention recovery");
	}

	[Test]
	[Description("FIX D (#3613524473): the retry-ServerError-but-visible recovery branch RECOVERS — insert #1 " +
		"aborts detail-less → verified absent → the retry insert throws a DETAILED ServerError → the id " +
		"re-verify finds the section VISIBLE → the call returns the successful readback instead of a terminal " +
		"failure. The spinner ends success exactly once: TryCommitAttempt ends it false on the ServerError throw " +
		"and the recovery branch's EndSpinner(true) is a safe no-op on the real ConsoleLogger (EndSpinner " +
		"short-circuits once its CTS is null), so no success line is double-rendered after the failure line.")]
	public void CreateSection_ShouldRecoverAndNotDoubleRenderSpinner_WhenRetryServerErrorButSectionVisible() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		ApplicationSectionCreateService sut = CreateSutWithLogger(logger);
		SetUpDetailLessThenServerErrorInsertWithVisibleSection();

		// Act — enableContentionRetry:true drives insert #1 (detail-less) → verified absent → retry throws a
		// detailed ServerError → id re-verify finds the section visible → recovery via the outside readback.
		ApplicationSectionCreateResult result = sut.CreateSection(
			"sandbox", CreateReuseEntityRequest(), enableContentionRetry: true);

		// Assert
		result.Section.Code.Should().Be("UsrOrders",
			because: "the section committed by insert #1 must be recovered and returned via readback rather than surfaced as the retry's terminal ServerError");
		logger.Received(1).EndSpinner(false);
		logger.Received(1).EndSpinner(true);
	}

	[Test]
	// Spawns real OS threads that hold each other's inserts briefly to prove the per-key guard serializes the
	// destructive commit end-to-end; run it serially so its thread pressure never perturbs timing-sensitive
	// neighbouring fixtures.
	[NonParallelizable]
	[Description("FIX C (#3613524250): drives the REAL ApplicationSectionCreateService.CreateSection under " +
		"GENUINE concurrent execution (dedicated threads, real SectionCreateSerializationGuard) for the SAME " +
		"environment + application-code. A thread-safe recording IApplicationClient tracks how many section-" +
		"insert POSTs are in flight simultaneously: the guard must serialize them so the max concurrent insert " +
		"is exactly 1, each caller inserts exactly once (no spurious contention retry), and all N calls return " +
		"the created section successfully.")]
	public void CreateSection_ShouldSerializeInsertsEndToEnd_WhenConcurrentCallsTargetSameEnvironmentAndApplication() {
		// Arrange
		const int callerCount = 4;
		RecordingConcurrencyApplicationClient recordingClient = new(insertOverlapWindowMs: 40);
		ApplicationEntityInfoResult entity = new("entity-uid", "UsrOrders", "Orders", []);
		ApplicationInfoResult applicationInfo = new(
			"pkg-uid", "UsrOrdersApp", [entity], [], "app-id", "Orders App", "UsrOrdersApp", "8.3.0");
		ConcurrencyCollaborators collaborators = new(recordingClient, applicationInfo);
		ApplicationSectionCreateService sut = new(
			_settingsRepository,
			collaborators,
			collaborators,
			collaborators,
			collaborators,
			_ => _sysSettingsManager,
			new NullLogger(),
			collaborators,
			// The REAL guard drives the full guard → commit path under genuine concurrency.
			new SectionCreateSerializationGuard(new NullLogger()),
			_navigationCacheResetter,
			collaborators,
			// No-op delay seam so the contention backoff/settle loops add no wall-clock time.
			contentionDelay: _ => { });

		ApplicationSectionCreateResult?[] results = new ApplicationSectionCreateResult?[callerCount];
		Exception?[] failures = new Exception?[callerCount];
		Thread[] threads = new Thread[callerCount];
		using Barrier startBarrier = new(callerCount);

		// Act — release all callers together so they contend for the SAME env+app guard key simultaneously.
		for (int i = 0; i < callerCount; i++) {
			int index = i;
			threads[i] = new Thread(() => {
				try {
					startBarrier.SignalAndWait();
					results[index] = sut.CreateSection(
						_environmentSettings,
						CreateReuseEntityRequest(),
						enableContentionRetry: true);
				} catch (Exception exception) {
					failures[index] = exception;
				}
			}) { IsBackground = true };
		}

		foreach (Thread thread in threads) {
			thread.Start();
		}

		foreach (Thread thread in threads) {
			thread.Join(TimeSpan.FromSeconds(30)).Should().BeTrue(
				because: "every concurrent create-app-section caller must complete well within the timeout");
		}

		// Assert
		failures.Should().OnlyContain(failure => failure == null,
			because: "no caller may fail — the guard serializes the same-key inserts so none hits a spurious contention rejection");
		results.Should().OnlyContain(result => result != null && result.Section.Code == "UsrOrders",
			because: "every concurrent caller must return the successfully created section via readback");
		recordingClient.MaxConcurrentInserts.Should().Be(1,
			because: "the SectionCreateSerializationGuard must serialize the destructive insert per env+app so at most one insert POST is ever in flight for the same key");
		recordingClient.InsertCount.Should().Be(callerCount,
			because: "each serialized caller issues exactly one insert with no spurious contention retry when the stubbed client acknowledges success");
	}

	// FIX C (#3613524250): a thread-safe recording IApplicationClient that tracks the number of section-insert
	// POSTs in flight simultaneously, so the service-level concurrency test can prove the guard serializes the
	// destructive commit end-to-end. NSubstitute is not designed for concurrent invocation of one substitute, so
	// the whole SUT dependency graph on the concurrent path is hand-written and thread-safe. Only ExecutePostRequest
	// is exercised on the create-section path; every other member is unused here and throws.
	private sealed class RecordingConcurrencyApplicationClient(int insertOverlapWindowMs) : IOwnedApplicationClient {
		private readonly object _maxLock = new();
		private int _inFlightInserts;
		private int _maxConcurrentInserts;
		private int _insertCount;

		public int MaxConcurrentInserts => Volatile.Read(ref _maxConcurrentInserts);

		public int InsertCount => Volatile.Read(ref _insertCount);

		public event EventHandler<WebSocketState> ConnectionStateChanged { add { } remove { } }

		public event EventHandler<WsMessage> MessageReceived { add { } remove { } }

		public string ExecutePostRequest(string url, string requestData, int requestTimeout = Timeout.Infinite,
			int maxAttempts = 1, int delaySec = 1) {
			if (requestData.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)) {
				return """{"success":true,"rows":[{"Id":"11111111-1111-1111-1111-111111111111"}]}""";
			}

			if (requestData.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)) {
				return """{"success":true,"rows":[{"Name":"UsrOrders"}]}""";
			}

			bool isApplicationSection =
				requestData.Contains("\"rootSchemaName\":\"ApplicationSection\"", StringComparison.Ordinal);
			if (isApplicationSection && requestData.Contains("\"SectionSchemaUId\"", StringComparison.Ordinal)) {
				// Success-path readback select.
				return """{"success":true,"rows":[{"Id":"section-id","ApplicationId":"app-id","Caption":"Orders","Code":"UsrOrders","Description":"Order workspace","EntitySchemaName":"UsrOrders","PackageId":"pkg-uid","SectionSchemaUId":"section-schema-uid","LogoId":"icon-id","IconBackground":null,"ClientTypeId":null}]}""";
			}

			if (isApplicationSection && requestData.Contains("\"columnValues\"", StringComparison.Ordinal)
				&& requestData.Contains("\"filters\"", StringComparison.Ordinal)) {
				// Icon-background UpdateQuery.
				return """{"success":true}""";
			}

			if (isApplicationSection && requestData.Contains("\"columnValues\"", StringComparison.Ordinal)) {
				return RecordInsert();
			}

			return """{"success":true}""";
		}

		private string RecordInsert() {
			int inFlight = Interlocked.Increment(ref _inFlightInserts);
			lock (_maxLock) {
				if (inFlight > _maxConcurrentInserts) {
					_maxConcurrentInserts = inFlight;
				}
			}

			Interlocked.Increment(ref _insertCount);
			// Hold the insert briefly so that, WERE the guard not serializing, a concurrent same-key caller would
			// be observed in flight here and push _maxConcurrentInserts above 1. With the real guard exactly one
			// insert is ever in flight per key, so the max stays 1.
			if (insertOverlapWindowMs > 0) {
				Thread.Sleep(insertOverlapWindowMs);
			}

			Interlocked.Decrement(ref _inFlightInserts);
			return """{"success":true}""";
		}

		public string CallConfigurationService(string serviceName, string serviceMethod, string requestData,
			int requestTimeout = 10000) => throw new NotSupportedException();

		public void DownloadFile(string url, string filePath, string requestData) => throw new NotSupportedException();

		public string ExecuteDeleteRequest(string url, string requestData, int requestTimeout = Timeout.Infinite,
			int maxAttempts = 1, int delaySec = 1) => throw new NotSupportedException();

		public string ExecuteGetRequest(string url, int requestTimeout = Timeout.Infinite, int maxAttempts = 1,
			int delaySec = 1) => throw new NotSupportedException();

		public Task<HttpResponseMessage> ExecuteGetRequestAsync(string url, int requestTimeout = 100_000,
			int maxAttempts = 1, int delaySec = 1,
			CancellationToken cancellationToken = default) => throw new NotSupportedException();

		public Task<HttpResponseMessage> ExecutePostRequestAsync(string url, string requestData,
			int requestTimeout = 100_000, int maxAttempts = 1, int delaySec = 1,
			CancellationToken cancellationToken = default) => throw new NotSupportedException();

		public T ExecutePostRequest<T>(string url, string requestData, int requestTimeout = Timeout.Infinite,
			int maxAttempts = 1, int delaySec = 1) where T : BaseResponse, new() => throw new NotSupportedException();

		public string ExecutePatchRequest(string url, string requestData, int requestTimeout = Timeout.Infinite,
			int maxAttempts = 1, int delaySec = 1) => throw new NotSupportedException();

		public string ExecutePutRequest(string url, string requestData, int requestTimeout = Timeout.Infinite,
			int maxAttempts = 1, int delaySec = 1) => throw new NotSupportedException();

		public void Listen(CancellationToken cancellationToken) => throw new NotSupportedException();

		public void Login() => throw new NotSupportedException();

		public Task<HttpResponseMessage> LoginAsync(int requestTimeout = 100_000,
			CancellationToken cancellationToken = default) => throw new NotSupportedException();

		public IReadOnlyList<CreatioSessionCookie> ExportSessionCookies() => throw new NotSupportedException();

		public void ImportSessionCookies(IEnumerable<CreatioSessionCookie> cookies) => throw new NotSupportedException();

		public string UploadAlmFile(string url, string filePath) => throw new NotSupportedException();

		public string UploadAlmFileByChunk(string url, string filePath) => throw new NotSupportedException();

		public string UploadFile(string url, string filePath) => throw new NotSupportedException();

		public Task<HttpResponseMessage> UploadImageAsync(string url, byte[] data, string fileName,
			string mimeType, int requestTimeout = 100_000,
			CancellationToken cancellationToken = default) => throw new NotSupportedException();

		public void Dispose() { }
	}

	// FIX C (#3613524250): thread-safe hand-written collaborators for the concurrency test. Each per-call
	// dependency returns a constant, so the ONLY behaviour under genuine concurrency is the real service path plus
	// the real SectionCreateSerializationGuard. The settings-based CreateSection overload is used so
	// ISettingsRepository is never consulted.
	private sealed class ConcurrencyCollaborators(IOwnedApplicationClient client, ApplicationInfoResult applicationInfo)
		: IApplicationClientFactory, IServiceUrlBuilderFactory, IServiceUrlBuilder, ICaptionCultureResolver,
			IApplicationInfoService, IAppTargetPackageResolver {
		private AppPackageReference Package => new(applicationInfo.PackageUId, applicationInfo.PackageName);

		public AppTargetPackagePrediction Predict(IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder, ISysSettingsManager sysSettingsManager, string applicationId) =>
			new(AppTargetPackageKind.Primary, Package.UId, Package.Name, []);

		public AppPackageReference? FindEditableCurrentPackage(IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder, ISysSettingsManager sysSettingsManager, string applicationId) =>
			Package;

		public AppPackageReference? FindSectionPackage(IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder, string sectionCode, string applicationId, string? preferredPackageUId,
			int requestTimeout = Timeout.Infinite) => Package;

		public IReadOnlyList<AppPackageReference> ReadApplicationPackages(IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder, string applicationId) => [Package];

		public ApplicationInfoResult GetApplicationInfo(string environmentName, string? id, string? code,
			AppPackageReference package) => applicationInfo;

		public ApplicationInfoResult GetApplicationInfo(EnvironmentSettings environmentSettings, string? id,
			string? code, AppPackageReference package) => applicationInfo;

		public IApplicationClient CreateClient(EnvironmentSettings environment) => client;

		public IApplicationClient CreateEnvironmentClient(EnvironmentSettings environment) => client;

		public IOwnedApplicationClient CreateFormsEnvironmentClient(EnvironmentSettings environment) => client;

		public IOwnedApplicationClient CreateBearerEnvironmentClient(EnvironmentSettings environment,
			string accessToken) => client;

		public IServiceUrlBuilder Create(EnvironmentSettings environmentSettings) => this;

		public string Build(string serviceEndpoint) => "https://example.invalid/route";

		public string Build(ServiceUrlBuilder.KnownRoute knownRoute) => "https://example.invalid/route";

		public string Build(string serviceEndpoint, EnvironmentSettings environmentSettings) =>
			"https://example.invalid/route";

		public string Build(ServiceUrlBuilder.KnownRoute knownRoute, EnvironmentSettings environmentSettings) =>
			"https://example.invalid/route";

		public string Resolve(EnvironmentOptions options, string overrideCulture) => "en-US";

		public string Resolve(EnvironmentSettings settings, string overrideCulture) => "en-US";

		public ApplicationInfoResult GetApplicationInfo(string environmentName, string? id, string? code) =>
			applicationInfo;

		public ApplicationInfoResult GetApplicationInfo(EnvironmentSettings environmentSettings, string? id,
			string? code) => applicationInfo;

		public InstalledAppSummary FindApplicationId(string environmentName, string code) =>
			new(applicationInfo.ApplicationId!, code, applicationInfo.ApplicationName!, applicationInfo.ApplicationVersion);

		public InstalledAppSummary FindApplicationId(EnvironmentSettings environmentSettings, string code) =>
			new(applicationInfo.ApplicationId!, code, applicationInfo.ApplicationName!, applicationInfo.ApplicationVersion);
	}
}

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class CreateAppSectionOptionsTests {

	[Test]
	[Description("Returns true when WithMobilePagesValue is 'true' (case-insensitive)")]
	[TestCase("true")]
	[TestCase("True")]
	[TestCase("TRUE")]
	public void WithMobilePages_WhenValueIsTrue_ReturnsTrue(string value) {
		// Arrange
		CreateAppSectionOptions options = new() { WithMobilePagesValue = value };

		// Act
		bool result = options.WithMobilePages;

		// Assert
		result.Should().BeTrue(because: $"'{value}' is a valid truthy value for --with-mobile-pages");
	}

	[Test]
	[Description("Returns false when WithMobilePagesValue is 'false' (case-insensitive)")]
	[TestCase("false")]
	[TestCase("False")]
	[TestCase("FALSE")]
	public void WithMobilePages_WhenValueIsFalse_ReturnsFalse(string value) {
		// Arrange
		CreateAppSectionOptions options = new() { WithMobilePagesValue = value };

		// Act
		bool result = options.WithMobilePages;

		// Assert
		result.Should().BeFalse(because: $"'{value}' is a valid falsy value for --with-mobile-pages");
	}

	[Test]
	[Description("Returns false for invalid values — validation must be done via ValidateMobilePagesOption, not the getter")]
	[TestCase("0")]
	[TestCase("1")]
	[TestCase("no")]
	[TestCase("yes")]
	[TestCase("enabled")]
	[TestCase("xyz")]
	public void WithMobilePages_WhenValueIsInvalid_ReturnsFalse(string value) {
		// Arrange
		CreateAppSectionOptions options = new() { WithMobilePagesValue = value };

		// Act
		bool result = options.WithMobilePages;

		// Assert
		result.Should().BeFalse(because: $"'{value}' is not 'true', so the getter returns false; validation is separate");
	}

	[Test]
	[Description("Returns true when WithMobilePagesValue is null (default behavior)")]
	public void WithMobilePages_WhenValueIsNull_ReturnsTrue() {
		// Arrange
		CreateAppSectionOptions options = new() { WithMobilePagesValue = null };

		// Act
		bool result = options.WithMobilePages;

		// Assert
		result.Should().BeTrue(because: "null means the option was not provided, defaulting to true");
	}

	[Test]
	[Description("ValidateMobilePagesOption does not throw for null (default value)")]
	public void ValidateMobilePagesOption_WhenValueIsNull_DoesNotThrow() {
		// Arrange / Act
		Action action = () => CreateAppSectionOptions.ValidateMobilePagesOption(null);

		// Assert
		action.Should().NotThrow(because: "null means the CLI option was omitted and should use the default");
	}

	[Test]
	[Description("ValidateMobilePagesOption does not throw for 'true' or 'false' (case-insensitive)")]
	[TestCase("true")]
	[TestCase("True")]
	[TestCase("TRUE")]
	[TestCase("false")]
	[TestCase("False")]
	[TestCase("FALSE")]
	public void ValidateMobilePagesOption_WhenValueIsValid_DoesNotThrow(string value) {
		// Arrange / Act
		Action action = () => CreateAppSectionOptions.ValidateMobilePagesOption(value);

		// Assert
		action.Should().NotThrow(because: $"'{value}' is a valid boolean string for --with-mobile-pages");
	}

	[Test]
	[Description("ValidateMobilePagesOption throws ArgumentException for invalid values like '0', 'no', or typos")]
	[TestCase("0")]
	[TestCase("1")]
	[TestCase("no")]
	[TestCase("yes")]
	[TestCase("enabled")]
	[TestCase("xyz")]
	public void ValidateMobilePagesOption_WhenValueIsInvalid_ThrowsArgumentException(string value) {
		// Arrange / Act
		Action action = () => CreateAppSectionOptions.ValidateMobilePagesOption(value);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage($"*{value}*",
				because: $"'{value}' is not a valid boolean value and must be rejected with a clear error message");
	}
}
