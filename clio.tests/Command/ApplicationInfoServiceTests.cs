using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Package;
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
public sealed class ApplicationInfoServiceTests {
	private ISettingsRepository _settingsRepository = null!;
	private IApplicationClientFactory _applicationClientFactory = null!;
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Structure", "NUnit1032:An IDisposable field/property should be Disposed in a TearDown method",
		Justification = "The system under test owns and disposes the factory-returned substitute.")]
	private IOwnedApplicationClient _applicationClient = null!;
	private IServiceUrlBuilderFactory _serviceUrlBuilderFactory = null!;
	private ISysSettingsManager _sysSettingsManager = null!;
	private IAppTargetPackageResolver _appTargetPackageResolver = null!;
	private ApplicationInfoService _sut = null!;
	private EnvironmentSettings _environment = null!;

	[SetUp]
	public void SetUp() {
		_settingsRepository = Substitute.For<ISettingsRepository>();
		_applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		_applicationClient = Substitute.For<IOwnedApplicationClient>();
		_serviceUrlBuilderFactory = new ServiceUrlBuilderFactory();
		_sysSettingsManager = Substitute.For<ISysSettingsManager>();
		_appTargetPackageResolver = Substitute.For<IAppTargetPackageResolver>();
		_environment = new EnvironmentSettings {
			Uri = "https://example.invalid",
			Login = "Supervisor",
			Password = "Supervisor",
			IsNetCore = true
		};
		_settingsRepository.FindEnvironment("sandbox").Returns(_environment);
		_applicationClientFactory.CreateEnvironmentClient(_environment).Returns(_applicationClient);
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Usr");
		_sut = new ApplicationInfoService(
			_settingsRepository,
			_applicationClientFactory,
			_serviceUrlBuilderFactory,
			_ => _sysSettingsManager,
			_appTargetPackageResolver);
	}

	[Test]
	[Description("Loads application info by code, uses package and entity endpoints, removes inherited columns, and sorts the final payload deterministically.")]
	public void GetApplicationInfo_Should_Load_Aggregate_By_AppCode() {
		// Arrange
		ConfigureHappyPathResponses();

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.PackageUId.Should().Be("pkg-uid",
			because: "the primary package identifier should come from the package service response");
		result.PackageName.Should().Be("PrimaryPkg",
			because: "the primary package name should come from the package service response");
		result.Entities.Select(entity => entity.Caption).Should().Equal(new[] { "Alpha caption", "Beta caption" },
			because: "application entities should be sorted by caption");
		result.Entities[0].Columns.Should().ContainSingle(
			because: "inherited runtime columns should be excluded from the final payload");
		result.Entities[0].IsVirtual.Should().BeTrue(
			because: "application readback should preserve the runtime virtual-schema flag");
		result.Entities[1].IsVirtual.Should().BeFalse(
			because: "schemas without an explicit runtime virtual flag should remain persistent");
		result.Entities[0].Columns[0].DataValueType.Should().Be("Text",
			because: "runtime schema data-value types should be mapped to readable names");
		result.Entities[1].Columns[0].DefaultValueSource.Should().Be("Const",
			because: "default-value source metadata should be preserved for constant defaults");
		result.Entities[1].Columns[0].DefaultValue.Should().Be("Default text",
			because: "constant default values should be preserved in the final payload");
		result.Pages.Should().ContainSingle(
			because: "application info should now surface primary-package page metadata");
		result.Pages[0].SchemaName.Should().Be("UsrAlpha_FormPage",
			because: "page metadata should use schema-name semantics consistently");
		_applicationClient.Received(1).Dispose();
	}

	[Test]
	[Description("Projects the runtime defValue into a typed default-value-config per column for every supported source; None and missing defaults read back as no default.")]
	public void GetApplicationInfo_Should_Project_Typed_Default_Value_Configs_For_All_Sources() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"App","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"pkg-uid","name":"PrimaryPkg","isApplicationPrimaryPackage":true}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationEntity\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"UId":"entity-d","Name":"UsrDelta","Caption":"Delta"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-d\"", StringComparison.Ordinal)))
			.Returns("""
				{"success":true,"schema":{"uId":"entity-d","name":"UsrDelta","caption":{"en-US":"Delta"},"columns":{"Items":{
					"const":{"name":"UsrTextConst","caption":{"en-US":"Text Const"},"dataValueType":1,"isInherited":false,"defValue":{"valueSourceType":1,"value":"hello"}},
					"lookup":{"name":"UsrOwner","caption":{"en-US":"Owner"},"dataValueType":10,"isInherited":false,"referenceSchemaName":"Contact","defValue":{"valueSourceType":1,"value":"11111111-1111-1111-1111-111111111111"}},
					"settings":{"name":"UsrSetting","caption":{"en-US":"Setting"},"dataValueType":1,"isInherited":false,"defValue":{"valueSourceType":2,"valueSource":"MySetting"}},
					"system":{"name":"UsrSystem","caption":{"en-US":"System"},"dataValueType":10,"isInherited":false,"referenceSchemaName":"Contact","defValue":{"valueSourceType":3,"valueSource":"22222222-2222-2222-2222-222222222222"}},
					"sequence":{"name":"UsrNumber","caption":{"en-US":"Number"},"dataValueType":4,"isInherited":false,"defValue":{"valueSourceType":4,"sequencePrefix":"LN-","sequenceNumberOfChars":5}},
					"none":{"name":"UsrNone","caption":{"en-US":"None"},"dataValueType":1,"isInherited":false,"defValue":{"valueSourceType":0}},
					"plain":{"name":"UsrPlain","caption":{"en-US":"Plain"},"dataValueType":1,"isInherited":false}
				}}}}
				""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		Dictionary<string, ApplicationColumnInfoResult> columns = result.Entities[0].Columns
			.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
		EntitySchemaDefaultValueConfig? constConfig = columns["UsrTextConst"].DefaultValueConfig;
		constConfig.Should().NotBeNull(
			because: "a Const default must project into the typed default-value-config the sync-schemas write path accepts");
		constConfig!.Source.Should().Be("Const",
			because: "the typed config source must carry the friendly source name");
		constConfig.Value.Should().Be("hello",
			because: "a scalar Const default must round-trip verbatim");
		columns["UsrOwner"].DefaultValueConfig!.Value.Should().Be("11111111-1111-1111-1111-111111111111",
			because: "a lookup Const default must keep the stable record GUID verbatim so it can be re-applied");
		columns["UsrSetting"].DefaultValueConfig!.Source.Should().Be("Settings",
			because: "a Settings default must project with the Settings source");
		columns["UsrSetting"].DefaultValueConfig!.ValueSource.Should().Be("MySetting",
			because: "the setting code must round-trip verbatim");
		columns["UsrSystem"].DefaultValueConfig!.Source.Should().Be("SystemValue",
			because: "a SystemValue default must project with the SystemValue source");
		columns["UsrSystem"].DefaultValueConfig!.ValueSource.Should().Be("22222222-2222-2222-2222-222222222222",
			because: "the system value identifier must round-trip verbatim");
		columns["UsrNumber"].DefaultValueConfig!.Source.Should().Be("Sequence",
			because: "a Sequence default must project with the Sequence source");
		columns["UsrNumber"].DefaultValueConfig!.SequencePrefix.Should().Be("LN-",
			because: "the sequence prefix must be preserved so the read shape round-trips");
		columns["UsrNumber"].DefaultValueConfig!.SequenceNumberOfChars.Should().Be(5,
			because: "the sequence char count must be preserved so the read shape round-trips");
		columns["UsrNone"].DefaultValueConfig.Should().BeNull(
			because: "a None source means the column has no default — it must read back as absent, not as a None config");
		columns["UsrPlain"].DefaultValueConfig.Should().BeNull(
			because: "a column without a defValue payload must read back as no default");
	}

	[Test]
	[Description("Loads application info by id when the installed-application query is filtered by identifier.")]
	public void GetApplicationInfo_Should_Load_Aggregate_By_AppId() {
		// Arrange
		ConfigureHappyPathResponses();

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", "app-uid", null);

		// Assert
		result.PackageName.Should().Be("PrimaryPkg",
			because: "id lookups should follow the same package resolution flow as code lookups");
		_applicationClient.Received().ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"columnPath\":\"Id\"", StringComparison.Ordinal) &&
				body.Contains("\"value\":\"app-uid\"", StringComparison.Ordinal)));
		result.Pages.Should().ContainSingle(
			because: "id lookups should still include primary-package page metadata");
	}

	[Test]
	[Description("Falls back to design-time entity and column captions when the runtime schema omits localized captions.")]
	public void GetApplicationInfo_Should_Fall_Back_To_Design_Time_Captions_When_Runtime_Captions_Are_Empty() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"App","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"11111111-1111-1111-1111-111111111111","name":"PrimaryPkg","isApplicationPrimaryPackage":true}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationEntity\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"UId":"entity-a","Name":"UsrAlpha","Caption":"Base object"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-a","name":"UsrAlpha","caption":{},"columns":{"Items":{"visible":{"name":"UsrEmail","caption":{},"dataValueType":45,"isInherited":false}}}}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetSchemaDesignItem", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"name\":\"UsrAlpha\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"caption":[{"cultureName":"en-US","value":"Alpha from designer"}],"columns":[{"name":"UsrEmail","caption":[{"cultureName":"en-US","value":"Email from designer"}]}]}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.Entities.Should().ContainSingle(
			because: "the fallback scenario still represents a single resolved application entity");
		result.Entities[0].Caption.Should().Be("Alpha from designer",
			because: "design-time entity captions should win when runtime localized captions are empty");
		result.Entities[0].Columns.Should().ContainSingle(
			because: "the runtime entity still exposes the non-inherited column");
		result.Entities[0].Columns[0].Caption.Should().Be("Email from designer",
			because: "design-time column captions should be used before falling back to the technical column name");
	}

	[Test]
	[Description("Prefers the design-time title for the canonical main entity when the runtime metadata falls back to the generic Base object caption.")]
	public void GetApplicationInfo_Should_Prefer_Design_Time_Caption_For_Canonical_Main_Entity_When_Runtime_Caption_Is_BaseObject() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"App","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"11111111-1111-1111-1111-111111111111","name":"UsrTodo","isApplicationPrimaryPackage":true}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationEntity\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"UId":"entity-a","Name":"UsrTodo","Caption":"Base object"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-a","name":"UsrTodo","caption":{"en-US":"Base object"},"columns":{"Items":{}}}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetSchemaDesignItem", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"name\":\"UsrTodo\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"caption":[{"cultureName":"en-US","value":"Todo"}],"columns":[]}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.Entities.Should().ContainSingle(
			because: "the canonical-main-entity regression scenario still resolves a single application entity");
		result.Entities[0].Caption.Should().Be("Todo",
			because: "the canonical main entity should prefer the design-time title over the generic Base object runtime fallback");
	}

	[Test]
	[Description("Falls back to the installed application name for the canonical main entity when runtime metadata reports Base object and the design caption cannot be read.")]
	public void GetApplicationInfo_Should_Fall_Back_To_Application_Name_For_Canonical_Main_Entity_When_Design_Caption_Is_Unavailable() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"Todo List","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"11111111-1111-1111-1111-111111111111","name":"UsrTodo","isApplicationPrimaryPackage":true}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationEntity\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"UId":"entity-a","Name":"UsrTodo","Caption":"Base object"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-a","name":"UsrTodo","caption":{"en-US":"Base object"},"columns":{"Items":{}}}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetSchemaDesignItem", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"name\":\"UsrTodo\"", StringComparison.Ordinal)))
			.Returns("""{"success":false,"schema":null}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.Entities.Should().ContainSingle(
			because: "the regression scenario still resolves the canonical main entity");
		result.Entities[0].Caption.Should().Be("Todo List",
			because: "the canonical main entity should fall back to the installed application display name instead of leaking the generic Base object caption");
	}

	[Test]
	[Description("Keeps the generic Base object caption for non-canonical entities so the canonical fallback does not bleed into unrelated entity reads.")]
	public void GetApplicationInfo_Should_Not_Use_Application_Name_Fallback_For_NonCanonical_Entities() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"Todo List","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"11111111-1111-1111-1111-111111111111","name":"UsrTodo","isApplicationPrimaryPackage":true}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationEntity\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"UId":"entity-b","Name":"UsrTodoDetail","Caption":"Base object"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-b\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-b","name":"UsrTodoDetail","caption":{"en-US":"Base object"},"columns":{"Items":{}}}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetSchemaDesignItem", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"name\":\"UsrTodoDetail\"", StringComparison.Ordinal)))
			.Returns("""{"success":false,"schema":null}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.Entities.Should().ContainSingle(
			because: "the guard scenario only resolves the related non-canonical entity");
		result.Entities[0].Caption.Should().Be("Base object",
			because: "the application-name fallback must stay limited to the canonical main entity");
	}

	[Test]
	[Description("Returns a readable not-found failure when the installed-application lookup matches no rows.")]
	public void GetApplicationInfo_Should_Throw_When_Application_Is_Not_Found() {
		// Arrange
		_applicationClient.ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Any<string>())
			.Returns("""{"success":true,"rows":[]}""");

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "missing");

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>()
			.Which;
		exception.Message.Should().Match("*missing*",
			"callers should get a clear not-found error when the installed application does not exist");
		exception.Message.Should().Match("*not found*",
			"callers should get a clear not-found error when the installed application does not exist");
	}

	[Test]
	[Description("ENG-107381: fails with an error naming both missing packages when the application has neither a primary package nor an editable current package.")]
	public void GetApplicationInfo_ShouldThrowNamingBothPackages_WhenNoPrimaryAndNoEditableCurrentPackage() {
		// Arrange
		ConfigureApplicationWithoutPrimaryPackage();
		_appTargetPackageResolver.FindEditableCurrentPackage(Arg.Any<IApplicationClient>(),
				Arg.Any<IServiceUrlBuilder>(), Arg.Any<ISysSettingsManager>(), "app-uid")
			.Returns((AppPackageReference?)null);

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*'APP'*neither a primary package nor an editable current package*",
				because: "an application without either package has nothing to read, and the error must say which two were missing");
	}

	[Test]
	[Description("ENG-107381: an application without a primary package is read from its editable current package, and the result reports package-role 'current'.")]
	public void GetApplicationInfo_ShouldReadEditableCurrentPackage_WhenApplicationHasNoPrimaryPackage() {
		// Arrange
		ConfigureApplicationWithoutPrimaryPackage();
		_appTargetPackageResolver.FindEditableCurrentPackage(Arg.Any<IApplicationClient>(),
				Arg.Any<IServiceUrlBuilder>(), Arg.Any<ISysSettingsManager>(), "app-uid")
			.Returns(new AppPackageReference("current-uid", "UsrCurrentPkg"));

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.PackageUId.Should().Be("current-uid",
			because: "the editable current package replaces the missing primary package");
		result.PackageName.Should().Be("UsrCurrentPkg",
			because: "the editable current package replaces the missing primary package");
		result.PackageRole.Should().Be(ApplicationInfoService.CurrentPackageRole,
			because: "the result must say that the current package, not a primary one, was read");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)
				&& body.Contains("UsrCurrentPkg", StringComparison.Ordinal)));
	}

	[Test]
	[Description("ENG-107381: an application with a primary package keeps reading it and reports package-role 'primary' without asking for the current package.")]
	public void GetApplicationInfo_ShouldReportPrimaryRole_WhenApplicationHasPrimaryPackage() {
		// Arrange
		ConfigureHappyPathResponses();

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.PackageRole.Should().Be(ApplicationInfoService.PrimaryPackageRole,
			because: "the primary package is still the first choice");
		_appTargetPackageResolver.DidNotReceiveWithAnyArgs().FindEditableCurrentPackage(
			default!, default!, default!, default!);
	}

	[Test]
	[Description("ENG-107381: the package-scoped overload reads entities and pages of the named package and never asks GetApplicationPackages which package is primary.")]
	public void GetApplicationInfo_ShouldReadNamedPackage_WhenPackageIsExplicit() {
		// Arrange
		ConfigureHappyPathResponses();

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo(_environment, null, "APP",
			new AppPackageReference("named-uid", "UsrNamedPkg"));

		// Assert
		result.PackageName.Should().Be("UsrNamedPkg",
			because: "an explicit package scope overrides the primary-package lookup");
		result.PackageRole.Should().BeNull(
			because: "a caller-named package is neither the primary nor the current role");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
			Arg.Any<string>());
	}

	private void ConfigureApplicationWithoutPrimaryPackage() {
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"rows":[]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"App","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"pkg-uid","name":"WorkPkg","isApplicationPrimaryPackage":false}]}""");
	}

	[Test]
	[Description("Rejects requests that omit both installed-application identifiers before any remote calls are made.")]
	public void GetApplicationInfo_Should_Throw_When_Identifiers_Are_Missing() {
		// Arrange

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, null);

		// Assert
		ArgumentException exception = action.Should().Throw<ArgumentException>()
			.Which;
		exception.Message.Should().Match("*id*",
			"the service requires at least one installed-application identifier");
		exception.Message.Should().Match("*code*",
			"the service requires at least one installed-application identifier");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!);
	}

	[Test]
	[Description("Rejects unknown environments with the same readable diagnostics used by other environment-sensitive services.")]
	public void GetApplicationInfo_Should_Throw_When_Environment_Is_Not_Found() {
		// Arrange
		_settingsRepository.FindEnvironment("missing").Returns((EnvironmentSettings?)null);

		// Act
		Action action = () => _sut.GetApplicationInfo("missing", null, "APP");

		// Assert
		InvalidOperationException exception = action.Should().Throw<InvalidOperationException>()
			.Which;
		exception.Message.Should().Match("*missing*",
			"environment-sensitive reads should fail clearly when the environment key is unknown");
		exception.Message.Should().Match("*not found*",
			"environment-sensitive reads should fail clearly when the environment key is unknown");
	}

	[Test]
	[Description("Reads SchemaNamePrefix system setting and surfaces it in the result so agents working with an existing app always have the active prefix.")]
	public void GetApplicationInfo_Should_Return_SchemaNamePrefix_From_System_Settings() {
		// Arrange
		ConfigureHappyPathResponses();
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Test");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.SchemaNamePrefix.Should().Be("Test",
			because: "the active SchemaNamePrefix must be surfaced in the response so agents use the correct prefix for all new schema codes in the session");
	}

	[Test]
	[Description("Returns empty string when SchemaNamePrefix is configured as empty, meaning no prefix is active for the environment.")]
	public void GetApplicationInfo_Should_Return_Empty_SchemaNamePrefix_When_Setting_Is_Empty() {
		// Arrange
		ConfigureHappyPathResponses();
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.SchemaNamePrefix.Should().BeEmpty(
			because: "an empty SchemaNamePrefix setting means the environment uses no prefix — agents must not add one");
	}

	[Test]
	[Description("Propagates the exception when the SchemaNamePrefix system setting cannot be read, so the caller gets an explicit failure instead of silently incorrect schema names.")]
	public void GetApplicationInfo_Should_Throw_When_SchemaNamePrefix_Read_Fails() {
		// Arrange
		ConfigureHappyPathResponses();
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix")
			.Returns(_ => throw new InvalidOperationException("connection refused"));

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*connection refused*",
				because: "a read failure must propagate so the caller knows the prefix could not be determined rather than receiving silently wrong schema names");
	}

	[Test]
	[Description("The settings-based GetApplicationInfo overload loads the same aggregate as the name-based one without any ISettingsRepository lookup (AC-02).")]
	public void GetApplicationInfo_ShouldLoadAggregateWithoutRepositoryLookup_WhenSettingsProvided() {
		// Arrange
		ConfigureHappyPathResponses();
		_settingsRepository.ClearReceivedCalls();

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo(_environment, null, "APP");

		// Assert
		result.PackageUId.Should().Be("pkg-uid",
			because: "the settings-based overload must resolve the same primary package as the name-based one");
		result.PackageName.Should().Be("PrimaryPkg",
			because: "the settings-based overload must follow the identical package resolution flow");
		result.Entities.Select(entity => entity.Caption).Should().Equal(new[] { "Alpha caption", "Beta caption" },
			because: "the settings-based overload must produce the same deterministic entity ordering");
		_settingsRepository.ReceivedCalls().Should().BeEmpty(
			because: "the settings-based overload must never consult ISettingsRepository — the caller already supplied settings");
	}

	[Test]
	[Description("The settings-based GetApplicationInfo overload rejects a null EnvironmentSettings argument before the client factory is invoked (AC-ERR).")]
	public void GetApplicationInfo_ShouldThrowArgumentNullException_WhenSettingsIsNull() {
		// Arrange

		// Act
		Action action = () => _sut.GetApplicationInfo((EnvironmentSettings)null, null, "APP");

		// Assert
		action.Should().Throw<ArgumentNullException>(
			because: "a null settings argument is a programming error that must fail fast in the guard clause");
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateEnvironmentClient(default);
	}

	[Test]
	[Description("The settings-based FindApplicationId overload resolves the same application identity as the name-based one without any ISettingsRepository lookup (AC-03).")]
	public void FindApplicationId_ShouldResolveIdentityWithoutRepositoryLookup_WhenSettingsProvided() {
		// Arrange
		ConfigureHappyPathResponses();
		_settingsRepository.ClearReceivedCalls();

		// Act
		InstalledAppSummary summary = _sut.FindApplicationId(_environment, "APP");

		// Assert
		summary.Id.Should().Be("app-uid",
			because: "the settings-based overload must resolve the same installed-application identity");
		summary.Code.Should().Be("APP",
			because: "the settings-based overload must return the resolved application code");
		summary.Name.Should().Be("App",
			because: "the settings-based overload must return the resolved application name");
		summary.Version.Should().Be("1.0",
			because: "the settings-based overload must return the resolved application version");
		_settingsRepository.ReceivedCalls().Should().BeEmpty(
			because: "the settings-based overload must never consult ISettingsRepository — the caller already supplied settings");
	}

	[Test]
	[Description("The settings-based FindApplicationId overload rejects a null EnvironmentSettings argument before the client factory is invoked (AC-ERR).")]
	public void FindApplicationId_ShouldThrowArgumentNullException_WhenSettingsIsNull() {
		// Arrange

		// Act
		Action action = () => _sut.FindApplicationId((EnvironmentSettings)null, "APP");

		// Assert
		action.Should().Throw<ArgumentNullException>(
			because: "a null settings argument is a programming error that must fail fast in the guard clause");
		_applicationClientFactory.DidNotReceiveWithAnyArgs().CreateEnvironmentClient(default);
	}

	[Test]
	[Description("Keeps reporting the historical SCREAMING_SNAKE data-value-type spelling after the duplicate type table was folded into the canonical registry.")]
	public void GetApplicationInfo_Should_Preserve_Historical_DataValueType_Spelling() {
		// Arrange — dataValueType 32 is one of the 35 codes whose historical get-app-info spelling (FLOAT2)
		// differs from the canonical name (Float2). Pinning it here is what catches an accidental swap of
		// GetDisplayName for GetNameOrOrdinal, which would silently rewrite this tool's output (ENG-93202).
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-b\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-b","name":"UsrBeta","caption":{"en-US":"Beta caption"},"columns":{"Items":{"amount":{"name":"UsrAmount","caption":{"en-US":"Amount"},"dataValueType":32,"isInherited":false},"hash":{"name":"UsrHash","caption":{"en-US":"Hash"},"dataValueType":23,"isInherited":false},"future":{"name":"UsrFuture","caption":{"en-US":"Future"},"dataValueType":999,"isInherited":false}}}}}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.Entities[1].Columns.Should().BeEquivalentTo(new[] {
			new { Name = "UsrAmount", DataValueType = "FLOAT2" },
			new { Name = "UsrFuture", DataValueType = "999" },
			new { Name = "UsrHash", DataValueType = "HASH_TEXT" }
		}, options => options.ExcludingMissingMembers(),
			because: "get-app-info output must stay byte-identical to what it emitted before the duplicate "
				+ "type table was removed, including its ordinal fallback for an unmodelled code");
	}

	[Test]
	[Description("ENG-102683 T1: re-sends the installed-application SelectQuery when the server answers success:false with 'Collection was modified', and get-app-info succeeds on the retry.")]
	public void GetApplicationInfo_Should_Retry_SelectQuery_On_Transient_Server_Failure() {
		// Arrange
		using IDisposable noRetryWait = SelectQueryHelper.OverrideRetryWait(_ => { });
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns(TransientMessageFailureJson,
				"""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"App","Version":"1.0"}]}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.ApplicationId.Should().Be("app-uid",
			because: "a SelectQuery that hit the route-table reload must be re-sent and its second answer used");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("ENG-102683 T2: re-sends RuntimeEntitySchemaRequest when the server answers success:false with 'Collection was modified' outside errorInfo.message, and get-app-info returns the entity.")]
	public void GetApplicationInfo_Should_Retry_RuntimeEntitySchemaRequest_On_Transient_Server_Failure() {
		// Arrange
		using IDisposable noRetryWait = SelectQueryHelper.OverrideRetryWait(_ => { });
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns(TransientBodyFailureJson,
				"""{"success":true,"schema":{"uId":"entity-a","name":"UsrAlpha","caption":{"en-US":"Alpha caption"},"columns":{"Items":{}}}}""");

		// Act
		ApplicationInfoResult result = _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		result.Entities.Select(entity => entity.Name).Should().Contain("UsrAlpha",
			because: "a runtime schema read that hit the route-table reload must be re-sent and its second answer used");
		_applicationClient.Received(2).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("ENG-102683 T3: a non-transient success:false SelectQuery answer is sent once and get-app-info throws with the platform text.")]
	public void GetApplicationInfo_Should_Not_Retry_NonTransient_SelectQuery_Failure() {
		// Arrange
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns(NonTransientFailureJson);

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*Schema SysInstalledApp not found*",
				because: "a real failure must fail at once and name the platform's own text");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("ENG-102683 T3: a non-transient success:false RuntimeEntitySchemaRequest answer is sent once and get-app-info throws with the platform text.")]
	public void GetApplicationInfo_Should_Not_Retry_NonTransient_RuntimeEntitySchemaRequest_Failure() {
		// Arrange
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns(NonTransientFailureJson);

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*entity-a*Schema SysInstalledApp not found*",
				because: "a real failure must fail at once, name the entity and carry the platform's own text");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("ENG-102683 T4: a persistent transient SelectQuery failure stops after three sends and the error names the platform text.")]
	public void GetApplicationInfo_Should_Stop_SelectQuery_Retry_After_Budget_And_Name_Platform_Text() {
		// Arrange
		using IDisposable noRetryWait = SelectQueryHelper.OverrideRetryWait(_ => { });
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns(TransientMessageFailureJson);

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*Collection was modified*",
				because: "the final error must carry the platform's failure text, not a generic 'Select query failed.'");
		_applicationClient.Received(3).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("ENG-102683 T4: a persistent transient RuntimeEntitySchemaRequest failure stops after three sends and the error falls back to the raw body when errorInfo.message is empty.")]
	public void GetApplicationInfo_Should_Stop_RuntimeEntitySchemaRequest_Retry_After_Budget_And_Name_Raw_Body() {
		// Arrange
		using IDisposable noRetryWait = SelectQueryHelper.OverrideRetryWait(_ => { });
		ConfigureHappyPathResponses();
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns(TransientBodyFailureJson);

		// Act
		Action action = () => _sut.GetApplicationInfo("sandbox", null, "APP");

		// Assert
		action.Should().Throw<InvalidOperationException>()
			.WithMessage("*entity-a*Collection was modified*",
				because: "with an empty errorInfo.message the final error must fall back to the raw response body");
		_applicationClient.Received(3).ExecutePostRequest(
			Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
			Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)));
	}

	private const string TransientMessageFailureJson =
		"""{"success":false,"errorInfo":{"message":"System.InvalidOperationException: Collection was modified; enumeration operation may not execute."}}""";

	private const string TransientBodyFailureJson =
		"""{"success":false,"errorInfo":{"errorCode":"InvalidOperationException","message":"","stackTrace":"Collection was modified; enumeration operation may not execute. at System.Web.Routing.RouteCollection.GetRouteData"}}""";

	private const string NonTransientFailureJson =
		"""{"success":false,"errorInfo":{"message":"Schema SysInstalledApp not found."}}""";

	private void ConfigureHappyPathResponses() {
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysInstalledApp\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Id":"app-uid","Code":"APP","Name":"App","Version":"1.0"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("GetApplicationPackages", StringComparison.Ordinal)),
				Arg.Any<string>())
			.Returns("""{"success":true,"packages":[{"uId":"secondary-pkg","name":"SecondaryPkg","isApplicationPrimaryPackage":false},{"uId":"pkg-uid","name":"PrimaryPkg","isApplicationPrimaryPackage":true}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"ApplicationEntity\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"UId":"entity-b","Name":"UsrBeta","Caption":"Beta caption"},{"UId":"entity-a","Name":"UsrAlpha","Caption":"Alpha caption"},{"UId":"entity-a","Name":"UsrAlpha","Caption":"Alpha caption"}]}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-a\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-a","name":"UsrAlpha","caption":{"en-US":"Alpha caption"},"isVirtual":true,"columns":{"Items":{"visible":{"name":"Name","caption":{"en-US":"Name"},"dataValueType":1,"isInherited":false},"inherited":{"name":"CreatedOn","caption":{"en-US":"Created On"},"dataValueType":7,"isInherited":true}}}}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"uId\":\"entity-b\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"schema":{"uId":"entity-b","name":"UsrBeta","caption":{"en-US":"Beta caption"},"columns":{"Items":{"lookup":{"name":"Owner","caption":{"en-US":"Owner"},"dataValueType":10,"isInherited":false,"referenceSchemaName":"Contact","defValue":{"valueSourceType":1,"value":"Default text"}}}}}}""");
		_applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith("SelectQuery", StringComparison.Ordinal)),
				Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal)))
			.Returns("""{"success":true,"rows":[{"Name":"UsrAlpha_FormPage","UId":"page-uid","PackageName":"PrimaryPkg","ParentSchemaName":"BasePage"}]}""");
	}
}
