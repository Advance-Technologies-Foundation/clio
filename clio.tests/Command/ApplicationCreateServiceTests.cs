using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ApplicationCreateServiceTests {
	private ISettingsRepository _settingsRepository = null!;
	private IApplicationClientFactory _applicationClientFactory = null!;
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Structure", "NUnit1032:An IDisposable field/property should be Disposed in a TearDown method",
		Justification = "The system under test owns and disposes the factory-returned substitute.")]
	private IOwnedApplicationClient _applicationClient = null!;
	private IServiceUrlBuilder _serviceUrlBuilder = null!;
	private IApplicationInfoService _applicationInfoService = null!;
	private ISysSettingsManager _sysSettingsManager = null!;
	private ICaptionCultureResolver _captionCultureResolver = null!;
	private IRetryDelay _retryDelay = null!;
	private IODataBuildGate _oDataBuildGate = null!;
	private INavigationCacheResetter _navigationCacheResetter = null!;
	private ILogger _logger = null!;
	private ApplicationCreateService _sut = null!;
	private EnvironmentSettings _environment = null!;
	private ApplicationCreateRequest _fullRequest = null!;

	[SetUp]
	public void SetUp() {
		// Arrange
		_settingsRepository = Substitute.For<ISettingsRepository>();
		_applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		_applicationClient = Substitute.For<IOwnedApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_applicationInfoService = Substitute.For<IApplicationInfoService>();
		_sysSettingsManager = Substitute.For<ISysSettingsManager>();
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Usr");
		_logger = new NullLogger();
		_environment = new EnvironmentSettings {
			Uri = "https://example.invalid",
			Login = "Supervisor",
			Password = "Supervisor",
			IsNetCore = true
		};
		_fullRequest = new ApplicationCreateRequest(
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: "Created by tests",
			TemplateCode: "AppFreedomUI",
			IconId: "11111111-1111-1111-1111-111111111111",
			IconBackground: "#0058EF",
			ClientTypeId: "22222222-2222-2222-2222-222222222222",
			OptionalTemplateData: new ApplicationOptionalTemplateData(
				EntitySchemaName: "UsrCodexEntity",
				UseExistingEntitySchema: true,
				UseAiContentGeneration: false,
				AppSectionDescription: "Section description"));
		_settingsRepository.FindEnvironment("sandbox").Returns(_environment);
		_applicationClientFactory.CreateEnvironmentClient(_environment).Returns(_applicationClient);
		_serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => $"https://example.invalid/{callInfo.ArgAt<string>(0)}");
		_captionCultureResolver = Substitute.For<ICaptionCultureResolver>();
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>()).Returns("en-US");
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentSettings>(), Arg.Any<string?>()).Returns("en-US");
		_retryDelay = Substitute.For<IRetryDelay>();
		_oDataBuildGate = Substitute.For<IODataBuildGate>();
		_navigationCacheResetter = NavigationCacheResetterSubstitute.Succeeding();
		_sut = new ApplicationCreateService(
			_settingsRepository,
			_applicationClientFactory,
			_serviceUrlBuilder,
			_applicationInfoService,
			_ => _sysSettingsManager,
			_logger,
			_captionCultureResolver,
			_retryDelay,
			_oDataBuildGate,
			_navigationCacheResetter);
	}

	[Test]
	[Description("Rejects a Cyrillic application name when the profile culture is the Latin-script en-US, before the CreateApp call.")]
	public void CreateApplication_Should_Throw_WhenNameScriptDoesNotMatchProfileCulture() {
		// Arrange — the fixture resolver returns en-US for the profile; the application name is
		// localized server-side under the profile, so Cyrillic text would render foreign-language labels.
		ApplicationCreateRequest request = new(
			Name: "Замовлення",
			Code: "UsrCyrillicApp",
			Description: null,
			TemplateCode: "AppFreedomUI");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<EntitySchemaDesignerException>(
				because: "a Cyrillic application name must not be stored under the Latin-script en-US profile (ENG-91044)")
			.Which.Message.Should().Contain("en-US",
				because: "the error must name the profile culture so the caller can fix the language");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Creates an application through CreateApp and returns the structured application-info payload when the endpoint returns a valid application id.")]
	public void CreateApplication_Should_Return_ApplicationInfo_On_Success() {
		// Arrange
		ApplicationInfoResult expectedResult = new("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Usr");
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(expectedResult);

		// Act
		ApplicationInfoResult result = _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		result.Should().Be(expectedResult with { NextStep = NavigationCacheResetterSubstitute.BrowserSessionNote },
			because: "successful CreateApp calls should reuse the structured application-info result shape");
		_applicationInfoService.Received(1)
			.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp");
		_retryDelay.DidNotReceiveWithAnyArgs().Wait(default);
	}

	[Test]
	[Description("Waits for an in-flight OData build before sending the CreateApp request.")]
	public void CreateApplication_Should_Wait_For_OData_Build_Before_CreateApp() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		_oDataBuildGate.Received(2).WaitUntilIdle(
			_applicationClient,
			_environment,
			"UsrCodexApp");
	}

	[Test]
	[Description("Emits fine-grained stage markers in execution order on the successful create path when a reportStage callback is supplied.")]
	public void CreateApplication_Should_Report_Stage_Markers_In_Order_When_Callback_Provided() {
		// Arrange
		List<string> markers = [];
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", _fullRequest, markers.Add);

		// Assert
		markers.Should().ContainInOrder(
			["creating application package", "loading application metadata"],
			because: "the happy path must emit the create-package marker before the load-metadata marker");
	}

	[Test]
	[Description("Generates the application code from the provided name when code is omitted.")]
	public void CreateApplication_Should_Generate_Code_From_Name() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			Code = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"code\":\"UsrCodexApp\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Derives a readable application name from the provided code when name is omitted.")]
	public void CreateApplication_Should_Derive_Name_From_Code() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			Name = null,
			Code = "UsrCodexApplication",
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("UsrCodexApplication");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApplication")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"name\":\"Codex Application\"", StringComparison.Ordinal)));
	}

	[TestCase("ab")]
	[TestCase("  ab  ")]
	[TestCase(101)]
	[Description("Refuses an application name outside Creatio's 3-100 character range before the profile culture, the SchemaNamePrefix or CreateApp is asked for, instead of relaying Creatio's refusal after those calls.")]
	public void CreateApplication_Should_Reject_Name_Outside_Creatio_Length_Range_Before_Any_Site_Call(object name) {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			Name = name is int length ? new string('a', length) : (string)name
		};

		// Act
		Action action = () => _sut.CreateApplication(_environment, request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*3 to 100 characters*",
				because: "the refusal must state the range the caller has to meet");
		_captionCultureResolver.DidNotReceiveWithAnyArgs().Resolve(default(EnvironmentSettings)!, default);
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateOwnedEnvironmentClient(default!);
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[TestCase(3)]
	[TestCase(100)]
	[Description("Accepts application names of exactly 3 and exactly 100 characters, the bounds Creatio itself accepts.")]
	public void CreateApplication_Should_Accept_Name_At_Creatio_Length_Bounds(int length) {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with { Name = new string('a', length) };
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Any<string>());
	}

	[TestCase("Usr", "Codex App", "UsrCodexApp", "UsrCodexApp")]
	[TestCase("Usr", "Codex App", "codex app", "UsrCodexApp")]
	[TestCase("Usr", "Orders 2024", null, "UsrOrders2024")]
	[TestCase("", "Codex App", "CodexApp", "CodexApp")]
	[Description("resolve-only answers the exact code CreateApplication then sends for the same request, because both run the same name/code resolution with the same SchemaNamePrefix read; the resolution itself reads only that setting and opens no client.")]
	public void ResolveIdentity_Should_Return_The_Code_CreateApplication_Sends(
		string prefix, string name, string? code, string expectedCode) {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(prefix);
		ApplicationCreateRequest request = _fullRequest with { Name = name, Code = code };
		ConfigureCreateSuccessForCode(expectedCode);
		_applicationInfoService.GetApplicationInfo("sandbox", Arg.Any<string?>(), Arg.Any<string>())
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		ResolvedCreationIdentity identity = _sut.ResolveIdentity(_environment, request);
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateOwnedEnvironmentClient(default!);
		_sut.CreateApplication("sandbox", request);

		// Assert
		identity.Code.Should().Be(expectedCode, because: "the resolved code follows clio's own code rules");
		identity.SchemaNamePrefix.Should().Be(prefix, because: "the answer names the prefix it was resolved with");
		identity.Name.Should().Be(name.Trim(), because: "the resolved name is the one CreateApp is sent");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains($"\"code\":\"{identity.Code}\"", StringComparison.Ordinal)));
	}

	[TestCase("Контакти", null, Description = "name script does not match the en-US profile culture")]
	[TestCase("Codex App", "#123456", Description = "icon background outside the palette")]
	[TestCase("Codex App", "not-a-color", Description = "icon background that is not a color")]
	[Description("resolve-only refuses with the real create call's own exception and message for every pre-write check the real call runs: the profile-culture script guard and the icon-background palette (PR #2082 review).")]
	public void ResolveIdentity_Should_Refuse_With_The_Real_Calls_Exception(string name, string? iconBackground) {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with { Name = name, Code = "UsrCodexApp", IconBackground = iconBackground };

		// Act
		Exception? real = Catch(() => _sut.CreateApplication(_environment, request));
		Exception? resolved = Catch(() => _sut.ResolveIdentity(_environment, request));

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

	[TestCase("!!!", "*contains no valid characters*")]
	[TestCase(null, "*3 to 100 characters*")]
	[Description("resolve-only refuses a request for the same reason the real create call would, and contacts nothing beyond the SchemaNamePrefix read.")]
	public void ResolveIdentity_Should_Refuse_Like_CreateApplication(string? code, string expectedMessage) {
		// Arrange
		ApplicationCreateRequest request = code is null
			? _fullRequest with { Name = "ab", Code = "UsrCodexApp" }
			: _fullRequest with { Code = code };

		// Act
		Action resolve = () => _sut.ResolveIdentity(_environment, request);

		// Assert
		resolve.Should().Throw<ArgumentException>().WithMessage(expectedMessage,
			because: "a resolve-only refusal must be the refusal the create call gives");
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateOwnedEnvironmentClient(default!);
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects create requests that omit both name and code before any remote calls are made.")]
	public void CreateApplication_Should_Reject_Missing_Name_And_Code() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with { Name = null, Code = null };

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*Either name or code is required*",
				because: "the create contract requires at least one identifier to resolve the application name/code pair");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects name-based code generation when the supplied name contains no valid code characters.")]
	public void CreateApplication_Should_Reject_Unusable_Generated_Code() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			Name = "!!!@@@",
			Code = null
		};

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*contains no valid characters*",
				because: "auto-generated codes must fail clearly when the supplied name cannot produce a valid code");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Preserves explicit caller-provided name and code values instead of overriding them with generated defaults.")]
	public void CreateApplication_Should_Preserve_Explicit_Name_And_Code() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrExplicitApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrExplicitApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));
		ApplicationCreateRequest request = _fullRequest with {
			Name = "Explicit App",
			Code = "UsrExplicitApp",
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body =>
				body.Contains("\"name\":\"Explicit App\"", StringComparison.Ordinal) &&
				body.Contains("\"code\":\"UsrExplicitApp\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Assigns a random Freedom UI palette color when the caller omits icon-background.")]
	public void CreateApplication_Should_Assign_Palette_Color_When_IconBackground_Omitted() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			IconBackground = null,
			IconId = "11111111-1111-1111-1111-111111111111"
		};
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => ApplicationSectionColorPalette.Colors.Any(c =>
				body.Contains($"\"iconBackground\":\"{c}\"", StringComparison.Ordinal))));
	}

	[Test]
	[Description("Rejects icon-background values that are not in the Freedom UI palette.")]
	public void CreateApplication_Should_Reject_IconBackground_Outside_Palette() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with { IconBackground = "#1F5F8B" };

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*not a Freedom UI palette color*",
				because: "only the 16 Freedom UI palette swatches are accepted as icon background colors");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Preserves an explicit icon background color instead of replacing it with a generated one.")]
	public void CreateApplication_Should_Preserve_Explicit_Icon_Background() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"iconBackground\":\"#0058EF\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Resolves a random icon from SysAppIcons when the caller omits icon-id.")]
	public void CreateApplication_Should_Resolve_Random_Icon_When_IconId_Is_Omitted() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			IconId = null,
			IconBackground = "#0058EF"
		};
		ConfigureIconQuery("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysAppIcons\"", StringComparison.Ordinal)));
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"iconId\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Treats icon-id='auto' the same as an omitted icon-id and resolves a random SysAppIcons identifier.")]
	public void CreateApplication_Should_Resolve_Random_Icon_When_IconId_Is_Auto() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			IconId = "auto",
			IconBackground = "#0058EF"
		};
		ConfigureIconQuery("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"iconId\":\"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Preserves an explicit icon identifier instead of querying SysAppIcons.")]
	public void CreateApplication_Should_Preserve_Explicit_IconId() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Any<string>());
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"iconId\":\"11111111-1111-1111-1111-111111111111\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Fails cleanly when SysAppIcons returns no rows for auto-generated icon resolution.")]
	public void CreateApplication_Should_Throw_When_SysAppIcons_Is_Empty() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			IconId = null,
			IconBackground = "#0058EF"
		};
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*No icons found in SysAppIcons*",
				because: "missing icons should fail clearly instead of sending an invalid CreateApp request");
	}

	[Test]
	[Description("Includes appSectionDescription in the CreateApp optionalTemplateData payload when provided.")]
	public void CreateApplication_Should_Include_AppSectionDescription_When_Provided() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"appSectionDescription\":\"Section description\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Rejects invalid icon identifiers before any CreateApp request is sent.")]
	public void CreateApplication_Should_Reject_Invalid_IconId() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with { IconId = "not-a-guid" };

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*Icon id must be a valid GUID or 'auto'*",
				because: "explicit invalid icon ids should be rejected before any remote calls happen");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects invalid client type identifiers before any CreateApp request is sent.")]
	public void CreateApplication_Should_Reject_Invalid_ClientTypeId() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with { ClientTypeId = "not-a-guid" };

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*Client type id must be a valid GUID*",
				because: "explicit invalid client type ids should be rejected before any remote calls happen");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects CreateApp success responses that do not contain a valid application identifier before application info is loaded.")]
	public void CreateApplication_Should_Throw_When_CreateApp_Returns_Invalid_AppId() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"value":"not-a-guid"}""");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*invalid application identifier*",
				because: "the create flow must validate the returned app id before reading application info");
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
	}

	[Test]
	[Description("Wraps application-info reload failures with a clear loading error when CreateApp succeeds but the created application's metadata cannot be read.")]
	public void CreateApplication_Should_Throw_Clear_Error_When_ApplicationInfo_Load_Fails() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(_ => throw new InvalidOperationException("Primary package not found."));

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*UsrCodexApp*")
			.WithMessage("*metadata could not be loaded after 15 attempts*")
			.WithMessage("*Primary package not found*",
				because: "successful CreateApp responses should retry eventual-consistency misses and still explain the last metadata load failure");
		_applicationInfoService.Received(15)
			.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp");
		_retryDelay.Received(14).Wait(TimeSpan.FromSeconds(2));
	}

	[Test]
	[Description("Retries the metadata load after a successful CreateApp response and returns the first successful application-info result.")]
	public void CreateApplication_Should_Retry_Metadata_Load_After_Successful_Create() {
		// Arrange
		ApplicationInfoResult expectedResult = new("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Usr");
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(
				_ => throw new InvalidOperationException("Application 'UsrCodexApp' not found."),
				_ => throw new InvalidOperationException("Application 'UsrCodexApp' not found."),
				_ => expectedResult);

		// Act
		ApplicationInfoResult result = _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		result.Should().Be(expectedResult with { NextStep = NavigationCacheResetterSubstitute.BrowserSessionNote },
			because: "CreateApp can complete before the follow-up application-info query becomes consistent in the target environment");
		_applicationInfoService.Received(3)
			.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp");
		_retryDelay.Received(2).Wait(TimeSpan.FromSeconds(2));
	}

	[Test]
	[Description("Maps CreateApp failures to a readable error message when the endpoint returns errorInfo.")]
	public void CreateApplication_Should_Throw_Readable_Error_When_CreateApp_Fails() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":false,"errorInfo":{"message":"Template validation failed."}}""");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*Template validation failed*",
				because: "backend create failures should surface the server-provided message to MCP callers");
	}

	[Test]
	[Description("Handles CreateApp failures where the backend explicitly returns dependenciesErrors as null without throwing a null-reference exception.")]
	public void CreateApplication_Should_Throw_Readable_Error_When_CreateApp_Failure_Has_Null_DependenciesErrors() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":false,"errorInfo":{"message":"Environment with key 'missing-env' not found."},"dependenciesErrors":null}""");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*missing-env*")
			.WithMessage("*not found*",
				because: "backend failure payloads can omit dependency details and should still surface the readable server error");
	}

	[Test]
	[Description("Includes dependency diagnostics in the mapped failure message when CreateApp reports dependency errors.")]
	public void CreateApplication_Should_Include_Dependency_Errors_In_Failure_Message() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":false,"errorInfo":{"message":"Dependency check failed."},"dependenciesErrors":[{"source":"Template","reference":"UsrEntity","package":"PkgA"}]}""");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*Dependency check failed*")
			.WithMessage("*source=Template*")
			.WithMessage("*reference=UsrEntity*")
			.WithMessage("*package=PkgA*",
				because: "dependency diagnostics should remain readable when CreateApp validation fails");
	}

	[Test]
	[Description("Polls get-app-info by application code when the CreateApp request times out and returns the first successful structured result.")]
	public void CreateApplication_Should_Poll_ApplicationInfo_When_CreateApp_Times_Out() {
		// Arrange
		List<string> markers = [];
		ApplicationInfoResult expectedResult = new("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Usr");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException(
				"App Installer CreateApp request failed for https://example.invalid with timeout of 30000ms exceeded."));
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrCodexApp")
			.Returns(
				_ => throw new InvalidOperationException("Application 'UsrCodexApp' not found."),
				_ => throw new InvalidOperationException("Application 'UsrCodexApp' not found."),
				_ => expectedResult);

		// Act
		ApplicationInfoResult result = _sut.CreateApplication("sandbox", _fullRequest, markers.Add);

		// Assert
		result.Should().Be(expectedResult with { NextStep = NavigationCacheResetterSubstitute.BrowserSessionNote },
			because: "timeout recovery should return the created application once get-app-info can resolve it");
		_applicationInfoService.Received(3).GetApplicationInfo("sandbox", null, "UsrCodexApp");
		markers.Should().Contain("waiting for application to be ready",
			because: "the timeout->polling branch must emit the waiting stage marker so the client sees the recovery phase");
	}

	[Test]
	[Description("Fails cleanly when CreateApp times out and the created application never becomes visible through get-app-info polling.")]
	public void CreateApplication_Should_Throw_When_Timeout_Recovery_Does_Not_Find_Application() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException(
				"App Installer CreateApp request failed for https://example.invalid with timeout of 30000ms exceeded."));
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrCodexApp")
			.Returns(_ => throw new InvalidOperationException("Application 'UsrCodexApp' not found."));

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*UsrCodexApp*")
			.WithMessage("*not found*",
				because: "timeout recovery failures should surface the final polling failure when the application never becomes observable");
		_applicationInfoService.Received(15).GetApplicationInfo("sandbox", null, "UsrCodexApp");
	}

	[Test]
	[Description("Rejects unknown environments with the same readable diagnostics used by other environment-sensitive services.")]
	public void CreateApplication_Should_Throw_When_Environment_Is_Not_Found() {
		// Arrange
		_settingsRepository.FindEnvironment("missing").Returns((EnvironmentSettings?)null);

		// Act
		Action action = () => _sut.CreateApplication("missing", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*missing*")
			.WithMessage("*not found*",
				because: "environment-sensitive create flows should fail clearly when the target environment is unknown");
	}

	[Test]
	[Description("Rejects placeholder environment settings returned by the repository for unknown keys before any remote calls are attempted.")]
	public void CreateApplication_Should_Throw_When_Environment_Settings_Are_Empty() {
		// Arrange
		_settingsRepository.FindEnvironment("missing").Returns(new EnvironmentSettings());

		// Act
		Action action = () => _sut.CreateApplication("missing", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*missing*")
			.WithMessage("*not found*",
				because: "settings repositories can materialize empty environment placeholders for unknown keys and the create flow should reject them explicitly");
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateEnvironmentClient(default!);
	}

	[Test]
	[Description("Prepends a non-default prefix when the environment SchemaNamePrefix differs from Usr.")]
	public void CreateApplication_Should_Prepend_NonDefault_Prefix_To_Generated_Code() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Abc");
		ApplicationCreateRequest request = _fullRequest with {
			Name = "Todo List",
			Code = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("AbcTodoList");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "AbcTodoList")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Abc"));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"code\":\"AbcTodoList\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Preserves a code that already carries the non-default prefix without double-prefixing.")]
	public void CreateApplication_Should_Not_Double_Prefix_When_Code_Already_Has_NonDefault_Prefix() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Abc");
		ApplicationCreateRequest request = _fullRequest with {
			Code = "AbcTodoList",
			Name = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("AbcTodoList");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "AbcTodoList")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Abc"));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"code\":\"AbcTodoList\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Generates an unprefixed code when SchemaNamePrefix is empty.")]
	public void CreateApplication_Should_Generate_Unprefixed_Code_When_Prefix_Is_Empty() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		ApplicationCreateRequest request = _fullRequest with {
			Name = "Todo List",
			Code = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("TodoList");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "TodoList")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: string.Empty));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"code\":\"TodoList\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Sanitizes an unprefixed code correctly when SchemaNamePrefix is empty.")]
	public void CreateApplication_Should_Sanitize_Code_Without_Prefix_When_Prefix_Is_Empty() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		ApplicationCreateRequest request = _fullRequest with {
			Code = "TodoList",
			Name = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("TodoList");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "TodoList")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: string.Empty));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"code\":\"TodoList\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Rejects a digit-starting name when SchemaNamePrefix is empty because no prefix can absorb the digit.")]
	public void CreateApplication_Should_Reject_Digit_Starting_Name_When_Prefix_Is_Empty() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		ApplicationCreateRequest request = _fullRequest with {
			Name = "1st Task",
			Code = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*starts with a digit*",
				because: "a digit-starting name cannot produce a valid schema code when no prefix is configured");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects a digit-starting code when SchemaNamePrefix is empty.")]
	public void CreateApplication_Should_Reject_Digit_Starting_Code_When_Prefix_Is_Empty() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		ApplicationCreateRequest request = _fullRequest with {
			Code = "1TodoList",
			Name = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<ArgumentException>()
			.WithMessage("*starts with a digit*",
				because: "a digit-starting code cannot be used as a valid schema name when no prefix is configured");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Propagates the exception when the SchemaNamePrefix setting cannot be read, so the caller receives an explicit failure instead of silently creating schemas with the wrong prefix.")]
	public void CreateApplication_Should_Throw_When_SysSettings_Throws() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix")
			.Returns(_ => throw new InvalidOperationException("SysSettings unavailable."));
		ApplicationCreateRequest request = _fullRequest with {
			Name = "Todo List",
			Code = null,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};

		// Act
		Action action = () => _sut.CreateApplication("sandbox", request);

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*SysSettings unavailable*",
				because: "a read failure must propagate so the caller knows the prefix could not be determined rather than receiving silently wrong schema names");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Pins the web client type so Creatio skips the main entity mobile pages when with-mobile-pages is false and no explicit client type is supplied.")]
	public void CreateApplication_Should_Send_WebClientTypeId_When_WithMobilePages_Is_False() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			ClientTypeId = null,
			WithMobilePages = false,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		// with-mobile-pages=false must send the web client type so the backend creates web pages only
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"clientTypeId\":\"195785B4-F55A-4E72-ACE3-6480B54C8FA5\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Omits the client type entirely when with-mobile-pages is true and no explicit client type is supplied, preserving the default full page set.")]
	public void CreateApplication_Should_Not_Send_ClientTypeId_When_WithMobilePages_Is_True_And_None_Provided() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			ClientTypeId = null,
			WithMobilePages = true,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		// the default with-mobile-pages=true must leave clientTypeId unset so Creatio generates the full five-page set as before
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body => !body.Contains("clientTypeId", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Prefers an explicit client type over the with-mobile-pages=false mapping so callers can target a specific Creatio client type.")]
	public void CreateApplication_Should_Prefer_Explicit_ClientTypeId_Over_WithMobilePages_False() {
		// Arrange
		ApplicationCreateRequest request = _fullRequest with {
			ClientTypeId = "22222222-2222-2222-2222-222222222222",
			WithMobilePages = false,
			IconId = "11111111-1111-1111-1111-111111111111",
			IconBackground = "#0058EF"
		};
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", request);

		// Assert
		// an explicit client-type-id must take precedence over the with-mobile-pages web-client mapping
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
			Arg.Is<string>(body =>
				body.Contains("\"clientTypeId\":\"22222222-2222-2222-2222-222222222222\"", StringComparison.Ordinal) &&
				!body.Contains("195785B4-F55A-4E72-ACE3-6480B54C8FA5", StringComparison.Ordinal)));
	}

	[Test]
	[Description("Settings-based overload (ENG-93347 Story 5): rejects a null EnvironmentSettings with ArgumentNullException before any client factory or remote call is attempted.")]
	public void CreateApplication_ShouldThrowArgumentNullException_WhenEnvironmentSettingsAreNull() {
		// Arrange
		EnvironmentSettings environmentSettings = null!;

		// Act
		Action action = () => _sut.CreateApplication(environmentSettings, _fullRequest);

		// Assert
		action.Should().Throw<ArgumentNullException>(
			because: "the settings-based overload must fail fast on a null tenant before any factory invocation");
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateEnvironmentClient(default!);
	}

	[Test]
	[Description("Settings-based overload (ENG-93347 Story 5, AC-03/AC-04): creates the application against the supplied settings without ever consulting ISettingsRepository, and routes BOTH nested calls — the caption-culture resolution and the application-info readback — through the settings-based overloads, never the name-based ones.")]
	public void CreateApplication_ShouldUseSettingsBasedNestedCalls_WhenEnvironmentSettingsSupplied() {
		// Arrange
		ApplicationInfoResult expectedResult = new("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Usr");
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo(_environment, "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(expectedResult);

		// Act
		ApplicationInfoResult result = _sut.CreateApplication(_environment, _fullRequest);

		// Assert
		result.Should().Be(expectedResult with { NextStep = NavigationCacheResetterSubstitute.BrowserSessionNote },
			because: "the settings-based overload must return the same structured application-info result as the name-based path");
		_settingsRepository.DidNotReceiveWithAnyArgs().FindEnvironment(default);
		_settingsRepository.DidNotReceiveWithAnyArgs().GetEnvironment(default(EnvironmentOptions)!);
		_captionCultureResolver.Received(1).Resolve(_environment, null);
		_captionCultureResolver.DidNotReceiveWithAnyArgs().Resolve(default(EnvironmentOptions)!, default);
		_applicationInfoService.Received(1)
			.GetApplicationInfo(_environment, "33333333-3333-3333-3333-333333333333", "UsrCodexApp");
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
	}

	[Test]
	[Description("Settings-based overload (ENG-93347 Story 5, AC-04): when CreateApp times out, the timeout-recovery polling loop reads the application back through the settings-based GetApplicationInfo overload — never through the name-based one.")]
	public void CreateApplication_ShouldPollThroughSettingsOverload_WhenCreateAppTimesOutWithSettingsSupplied() {
		// Arrange
		ApplicationInfoResult expectedResult = new("pkg-uid", "PrimaryPkg", [], SchemaNamePrefix: "Usr");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException(
				"App Installer CreateApp request failed for https://example.invalid with timeout of 30000ms exceeded."));
		_applicationInfoService.GetApplicationInfo(_environment, null, "UsrCodexApp")
			.Returns(
				_ => throw new InvalidOperationException("Application 'UsrCodexApp' not found."),
				_ => expectedResult);

		// Act
		ApplicationInfoResult result = _sut.CreateApplication(_environment, _fullRequest);

		// Assert
		result.Should().Be(expectedResult with { NextStep = NavigationCacheResetterSubstitute.BrowserSessionNote },
			because: "timeout recovery on the settings-based path should return the created application once the settings-based readback resolves it");
		_applicationInfoService.Received(2).GetApplicationInfo(_environment, null, "UsrCodexApp");
		_applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
		_settingsRepository.DidNotReceiveWithAnyArgs().FindEnvironment(default);
	}

	[Test]
	[Description("ENG-101680: after a successful CreateApp the navigation cache is reset through the same client that sent CreateApp, and a successful reset adds no warning.")]
	public void CreateApplication_Should_Reset_Navigation_Cache_In_Creating_Session_On_Success() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		ApplicationInfoResult result = _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		_navigationCacheResetter.Received(1).TryReset(_applicationClient, _environment);
		result.Warnings.Should().BeNull(
			because: "a successful navigation cache reset is not a finding worth reporting");
		result.NextStep.Should().Be(NavigationCacheResetterSubstitute.BrowserSessionNote,
			because: "the caller must learn how to refresh an open browser tab that missed the websocket message");
	}

	[Test]
	[Description("ENG-101680: a failed navigation cache reset becomes a result warning and does not fail the created application.")]
	public void CreateApplication_Should_Return_Warning_When_Navigation_Cache_Reset_Fails() {
		// Arrange
		ConfigureCreateSuccessForCode("UsrCodexApp");
		_applicationInfoService.GetApplicationInfo("sandbox", "33333333-3333-3333-3333-333333333333", "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", [], ApplicationId: "app-id"));
		_navigationCacheResetter.TryReset(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
			.Returns("navigation cache reset failed: boom");

		// Act
		ApplicationInfoResult result = _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		result.ApplicationId.Should().Be("app-id",
			because: "the created application must still be returned when only the cache reset failed");
		result.Warnings.Should().ContainSingle(
				because: "the failed reset must reach the caller instead of being swallowed")
			.Which.Should().Be("navigation cache reset failed: boom",
				because: "the warning must carry the resetter's message unchanged");
		result.NextStep.Should().Be(NavigationCacheResetterSubstitute.BrowserSessionNote,
			because: "browser tabs are never reached by clio's reset, so the note is returned even when it failed");
	}

	[Test]
	[Description("ENG-101680: a CreateApp that the server rejects changes nothing, so no navigation cache reset is sent.")]
	public void CreateApplication_Should_Not_Reset_Navigation_Cache_When_CreateApp_Fails() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":false,"errorInfo":{"message":"Template validation failed."}}""");

		// Act
		Action action = () => _sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		action.Should().Throw<InvalidOperationException>(
			because: "a rejected CreateApp must still fail the command");
		_navigationCacheResetter.DidNotReceiveWithAnyArgs().TryReset(default!, default!);
		_navigationCacheResetter.DidNotReceiveWithAnyArgs().BuildBrowserSessionNote(default!);
	}

	[Test]
	[Description("ENG-101680: when CreateApp times out but polling finds the application, the navigation cache is still reset, because the application exists.")]
	public void CreateApplication_Should_Reset_Navigation_Cache_After_Timeout_Recovery() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException(
				"App Installer CreateApp request failed for https://example.invalid with timeout of 30000ms exceeded."));
		_applicationInfoService.GetApplicationInfo("sandbox", null, "UsrCodexApp")
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));

		// Act
		_sut.CreateApplication("sandbox", _fullRequest);

		// Assert
		_navigationCacheResetter.Received(1).TryReset(_applicationClient, _environment);
	}

	private void ConfigureCreateSuccessForCode(string appCode = "UsrCodexApp")
    {
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("CreateApp", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"value":"33333333-3333-3333-3333-333333333333"}""");
	}

	private void ConfigureIconQuery(string iconId) {
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns($$"""{"success":true,"rows":[{"Id":"{{iconId}}"}]}""");
	}
}
