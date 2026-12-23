using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ATF.Repository.Providers;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.Localization;
using Clio.Command.PackageCommand;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common.DataForge;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;
using Clio.Package;
using Clio.UserEnvironment;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class ApplicationToolTests {
	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for list-apps so callers and tests share the same production identifier.")]
	public void ApplicationGetList_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationGetListTool)
			.GetMethod(nameof(ApplicationGetListTool.ApplicationGetList))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationGetListTool.ApplicationGetListToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the list service without application filters and returns a success envelope that preserves the service order.")]
	public void ApplicationGetList_Should_Call_List_Service_Without_Filters_And_Return_Success_Envelope() {
		// Arrange
		IApplicationListService applicationListService = Substitute.For<IApplicationListService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		Guid betaId = Guid.NewGuid();
		Guid alphaId = Guid.NewGuid();
		IReadOnlyList<InstalledApplicationListItem> installedApplications = [
			new InstalledApplicationListItem(betaId, "Beta", "BETA", "2.0.0", "Beta description"),
			new InstalledApplicationListItem(alphaId, "Alpha", "ALPHA", "1.0.0", "Alpha description")
		];
		applicationListService.GetApplications(resolvedSettings, null, null).Returns([.. installedApplications]);
		ApplicationGetListTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationListService);

		// Act
		ApplicationListResponse result = tool.ApplicationGetList(new ApplicationGetListArgs(
			EnvironmentName: "sandbox"));

		// Assert
		applicationListService.Received(1).GetApplications(resolvedSettings, null, null);
		result.Success.Should().BeTrue(
			because: "a successful list call should be wrapped in a core-style success envelope");
		result.Error.Should().BeNull(
			because: "successful list calls should not include an error payload");
		result.Applications.Should().NotBeNull(
			because: "successful list calls should include the application collection");
		result.Applications!.Select(item => item.Name).Should().Equal(new[] { "Beta", "Alpha" },
			because: "the MCP wrapper should preserve the structured order produced by the application list service");
		result.Applications[0].Id.Should().Be(betaId.ToString(),
			because: "list-apps should preserve the installed application identifier so follow-up MCP tools can target the same app");
		result.Applications[0].Code.Should().Be("BETA",
			because: "the MCP tool should preserve the installed application code");
		result.Applications[0].Version.Should().Be("2.0.0",
			because: "the MCP tool should preserve the installed application version");
		result.Applications[1].Id.Should().Be(alphaId.ToString(),
			because: "every returned application item should preserve its identifier instead of only the first item");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns an empty success envelope when the installed-application query matches no applications.")]
	public void ApplicationGetList_Should_Return_Empty_Success_Envelope_When_No_Applications_Exist() {
		// Arrange
		IApplicationListService applicationListService = Substitute.For<IApplicationListService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationListService.GetApplications(resolvedSettings, null, null).Returns([]);
		ApplicationGetListTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationListService);

		// Act
		ApplicationListResponse result = tool.ApplicationGetList(new ApplicationGetListArgs(
			EnvironmentName: "sandbox"));

		// Assert
		result.Success.Should().BeTrue(
			because: "zero application matches are still a successful list operation");
		result.Applications.Should().BeEmpty(
			because: "the MCP tool should return an empty structured list instead of treating zero matches as an error");
		result.Error.Should().BeNull(
			because: "successful empty list calls should not report an error");
	}

	[Test]
	[Category("Unit")]
	[Description("Wraps environment resolution failures from list-apps in a structured error envelope.")]
	public void ApplicationGetList_Should_Return_Error_Envelope_When_Environment_Resolution_Fails() {
		// Arrange
		IApplicationListService applicationListService = Substitute.For<IApplicationListService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "missing-env"))
			.Returns(_ => throw new EnvironmentResolutionException("Environment with key 'missing-env' not found."));
		ApplicationGetListTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationListService);

		// Act
		ApplicationListResponse result = tool.ApplicationGetList(new ApplicationGetListArgs(
			EnvironmentName: "missing-env"));

		// Assert
		result.Success.Should().BeFalse(
			because: "tool failures should now be expressed as structured error payloads");
		result.Applications.Should().BeNull(
			because: "error envelopes should not include a success result collection");
		result.Error.Should().Match("*missing-env*",
			because: "read-style tool failures should still identify the missing environment");
		result.Error.Should().Match("*not found*",
			because: "read-style tool failures should still include readable diagnostics");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for get-app-info so callers and tests share the same production identifier.")]
	public void ApplicationGetInfo_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationGetInfoTool)
			.GetMethod(nameof(ApplicationGetInfoTool.ApplicationGetInfo))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationGetInfoTool.ApplicationGetInfoToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for create-app so callers and tests share the same production identifier.")]
	public void ApplicationCreate_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationCreateTool)
			.GetMethod(nameof(ApplicationCreateTool.ApplicationCreate))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationCreateTool.ApplicationCreateToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for create-app-section so callers and tests share the same production identifier.")]
	public void ApplicationSectionCreate_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationSectionCreateTool)
			.GetMethod(nameof(ApplicationSectionCreateTool.ApplicationSectionCreate))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for update-app-section so callers and tests share the same production identifier.")]
	public void ApplicationSectionUpdate_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationSectionUpdateTool)
			.GetMethod(nameof(ApplicationSectionUpdateTool.ApplicationSectionUpdate))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for delete-app-section so callers and tests share the same production identifier.")]
	public void ApplicationSectionDelete_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationSectionDeleteTool)
			.GetMethod(nameof(ApplicationSectionDeleteTool.ApplicationSectionDelete))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationSectionDeleteTool.ApplicationSectionDeleteToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for list-app-sections so callers and tests share the same production identifier.")]
	public void ApplicationSectionGetList_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationSectionGetListTool)
			.GetMethod(nameof(ApplicationSectionGetListTool.ApplicationSectionGetList))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationSectionGetListTool.ApplicationSectionGetListToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the application info service with exactly one MCP identifier and returns the expected success envelope.")]
	public void ApplicationGetInfo_Should_Return_Structured_Success_Envelope() {
		// Arrange
		IApplicationInfoService applicationInfoService = Substitute.For<IApplicationInfoService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationInfoService.GetApplicationInfo(resolvedSettings, "app-id", null).Returns(
			new ApplicationInfoResult(
				"pkg-uid",
				"UsrVehicle",
				[
					new ApplicationEntityInfoResult(
						"entity-uid",
						"UsrVehicle",
						"Entity",
						[
							new ApplicationColumnInfoResult(
								"Name",
								"Name",
								"Text",
								null,
								"Const",
								"Default",
								DefaultValueConfig: new EntitySchemaDefaultValueConfig { Source = "Const", Value = "Default" },
								Required: true)
						],
						IsVirtual: true)
				],
				[
					new PageListItem {
						SchemaName = "UsrVehicle_FormPage",
						UId = "page-uid",
						PackageName = "UsrVehicle",
						ParentSchemaName = "BasePage"
					}
				],
				ApplicationId: "app-id",
				ApplicationName: "Vehicle App",
				ApplicationCode: "UsrVehicleApp",
				ApplicationVersion: "8.3.0",
				SchemaNamePrefix: "Usr"));
		ApplicationGetInfoTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationInfoService);

		// Act
		ApplicationContextResponse result = tool.ApplicationGetInfo(new ApplicationGetInfoArgs(
			EnvironmentName: "sandbox",
			Id: "app-id",
			Code: null));

		// Assert
		applicationInfoService.Received(1).GetApplicationInfo(resolvedSettings, "app-id", null);
		result.Success.Should().BeTrue(
			because: "a successful info call should be wrapped in a core-style success envelope");
		result.Error.Should().BeNull(
			because: "successful info calls should not include an error payload");
		result.PackageUId.Should().Be("pkg-uid",
			because: "the MCP tool should preserve the primary package identifier");
		result.PackageName.Should().Be("UsrVehicle",
			because: "the MCP tool should preserve the primary package name");
		result.CanonicalMainEntityName.Should().Be("UsrVehicle",
			because: "the MCP tool should expose the canonical main entity when it matches the primary package");
		result.ApplicationId.Should().Be("app-id",
			because: "the MCP tool should preserve the installed application identifier for follow-up discovery and navigation");
		result.ApplicationName.Should().Be("Vehicle App",
			because: "the MCP tool should preserve the installed application display name");
		result.ApplicationCode.Should().Be("UsrVehicleApp",
			because: "the MCP tool should preserve the installed application code");
		result.ApplicationVersion.Should().Be("8.3.0",
			because: "the MCP tool should preserve the installed application version");
		result.Entities.Should().ContainSingle(
			because: "the MCP tool should surface the entity metadata returned by the backend service");
		result.Entities![0].Virtual.Should().BeTrue(
			because: "get-app-info should expose the runtime virtual-schema flag");
		result.Entities![0].Columns[0].DataValueType.Should().Be("Text",
			because: "the Clio response should preserve application column types");
		result.Entities![0].Columns[0].Type.Should().Be("Text",
			because: "the canonical 'type' field must mirror data-value-type so the read shape round-trips to the write surfaces (ENG-90313)");
		result.Entities![0].Columns[0].Required.Should().BeTrue(
			because: "the runtime required flag must be surfaced so the read shape carries the field the write surfaces accept (ENG-90313)");
		result.Entities![0].Columns[0].DefaultValueConfig.Should().NotBeNull(
			because: "a column default read from the backend service must reach the MCP read shape");
		result.Entities![0].Columns[0].DefaultValueConfig!.Source.Should().Be("Const",
			because: "the typed default-value-config must carry the source so the read shape round-trips to sync-schemas (issue #969)");
		result.Entities![0].Columns[0].DefaultValueConfig!.Value.Should().Be("Default",
			because: "the Const default payload must round-trip verbatim");
		result.Pages.Should().ContainSingle(
			because: "get-app-info should now return the primary-package page summaries");
		result.Pages![0].SchemaName.Should().Be("UsrVehicle_FormPage",
			because: "get-app-info should expose page identities through schema-name");
		result.SchemaNamePrefix.Should().Be("Usr",
			because: "get-app-info should surface the active SchemaNamePrefix so the agent knows the correct prefix for subsequent schema names");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when get-info omits both installed-application identifiers.")]
	public void ApplicationGetInfo_Should_Return_Error_When_Identifiers_Are_Missing() {
		// Arrange
		IApplicationInfoService applicationInfoService = Substitute.For<IApplicationInfoService>();
		ApplicationGetInfoTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationInfoService);

		// Act
		ApplicationContextResponse result = tool.ApplicationGetInfo(new ApplicationGetInfoArgs(
			EnvironmentName: "sandbox",
			Id: null,
			Code: null));

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should now be returned as structured error payloads");
		result.Error.Should().Match("*exactly one*",
			because: "the MCP tool contract should follow the core rule that exactly one identifier is required");
		result.Error.Should().Match("*id*",
			because: "the MCP tool contract should mention the supported identifier names");
		result.Error.Should().Match("*code*",
			because: "the MCP tool contract should mention the supported identifier names");
		applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
		applicationInfoService.DidNotReceiveWithAnyArgs()
			.GetApplicationInfo(default(EnvironmentSettings)!, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the section-create service with the top-level MCP request fields plus both background budgets (insert + readback) and returns the structured section envelope on success.")]
	public void ApplicationSectionCreate_Should_Return_Structured_Success_Envelope() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(new ApplicationSectionCreateResult(
				"pkg-uid",
				"UsrOrdersApp",
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				new ApplicationSectionInfoResult(
					"section-id",
					"UsrOrders",
					"Orders",
					"Order workspace",
					"UsrOrder",
					"pkg-uid",
					"section-schema-uid",
					"icon-id",
					"#A6DE00",
					null),
				new ApplicationEntityInfoResult(
					"entity-uid",
					"UsrOrder",
					"Order",
					[]),
				[
					new PageListItem {
						SchemaName = "UsrOrders_FormPage",
						UId = "page-uid",
						PackageName = "UsrOrdersApp",
						ParentSchemaName = "BasePage"
					}
				]));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Orders",
			EnvironmentName: "sandbox",
			Description: "Order workspace",
			EntitySchemaName: "UsrOrder",
			WithMobilePages: true), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		applicationSectionCreateService.Received(1).CreateSection(
			resolvedSettings,
			Arg.Is<ApplicationSectionCreateRequest>(request =>
				request.ApplicationCode == "UsrOrdersApp" &&
				request.Caption == "Orders" &&
				request.Description == "Order workspace" &&
				request.EntitySchemaName == "UsrOrder" &&
				request.WithMobilePages),
			ApplicationSectionCreateTool.BackgroundInsertTimeoutMs,
			ApplicationSectionCreateTool.BackgroundReadbackTimeoutMs,
			true,
			Arg.Any<Action<string>>());
		result.Success.Should().BeTrue(
			because: "a successful section-create call should be wrapped in a core-style success envelope");
		result.Section.Should().NotBeNull(
			because: "the MCP tool should return the created section metadata");
		result.Section!.Code.Should().Be("UsrOrders",
			because: "the section envelope should preserve the created section code");
		result.Entity!.Name.Should().Be("UsrOrder",
			because: "the entity envelope should preserve the created or targeted entity");
		result.Pages.Should().ContainSingle(
			because: "the create response should include page readback data when available");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-107381: maps the optional MCP package-name argument into the section-create request so the service can refuse a package the platform would not use.")]
	public void ApplicationSectionCreate_ShouldForwardPackageName_WhenPackageNameIsProvided() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>(),
				Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new InvalidOperationException("refused: package 'Work' is not the current package"));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "Packages",
			Caption: "Orders",
			EnvironmentName: "sandbox",
			PackageName: "Work"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		applicationSectionCreateService.Received(1).CreateSection(
			resolvedSettings,
			Arg.Is<ApplicationSectionCreateRequest>(request => request.PackageName == "Work"),
			Arg.Any<int?>(),
			Arg.Any<int?>(),
			Arg.Any<bool>(),
			Arg.Any<Action<string>>());
		result.Success.Should().BeFalse(because: "the service refusal must surface as a failed envelope");
		result.Error.Should().Contain("'Work'", because: "the refusal message is passed through verbatim");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-107381: the get-app-info envelope carries package-role, so a caller can tell a primary package from the current-package fallback.")]
	public void ApplicationToolResultMapper_ShouldMapPackageRole_WhenApplicationInfoHasRole() {
		// Arrange
		ApplicationInfoResult info = new("cur-uid", "UsrCurrent", [], [], "app-id", "Packages", "Packages", "1.0",
			PackageRole: ApplicationInfoService.CurrentPackageRole);

		// Act
		ApplicationContextResponse response = ApplicationToolResultMapper.Map(info);
		string json = System.Text.Json.JsonSerializer.Serialize(response);

		// Assert
		response.PackageRole.Should().Be("current", because: "the role is mapped from the application info result");
		json.Should().Contain("\"package-role\":\"current\"", because: "the MCP field is kebab-case");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-create omits application-code.")]
	public void ApplicationSectionCreate_Should_Return_Error_When_ApplicationCode_Is_Missing() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: null!,
			Caption: "Orders"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should be returned as structured error payloads");
		result.Error.Should().Match("*application-code is required*",
			because: "the tool should explain that application-code is the supported target selector");
		applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(default(string)!, default!);
		applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Maps a classified section-create failure onto the structured error envelope with error-class, section-created, and retry-guidance fields.")]
	public void ApplicationSectionCreate_Should_Return_Classified_Error_Envelope_When_Service_Throws_Typed_Exception() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(Arg.Any<EnvironmentSettings>(), Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new ApplicationSectionCreateException(
				"Creatio did not respond within 90s while creating section 'Orders' (code 'UsrOrders').",
				ApplicationSectionCreateFailureClass.CreatioTimeout,
				sectionCreated: false,
				"Do not retry immediately. Run list-app-sections first."));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Orders",
			EnvironmentName: "sandbox"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "a classified failure is still a failure envelope");
		result.Error.Should().Contain("did not respond within",
			because: "the human-readable message must survive in the error field");
		result.ErrorClass.Should().Be("creatio-timeout",
			because: "the failure class must reach the agent as the kebab-case error-class field");
		result.SectionCreated.Should().Be("false",
			because: "the verified side-effect state must reach the agent as the section-created field");
		result.RetryGuidance.Should().Contain("list-app-sections",
			because: "the agent must receive the actionable next step in the retry-guidance field");
	}

	[Test]
	[TestCase(false, "false")]
	[TestCase(null, "unknown")]
	[Category("Unit")]
	[Description("Maps a contention-classified section-create failure onto the structured error envelope, surfacing error-class=contention, the verified section-created state (false or unknown), and the contention retry-guidance on the externally consumed wire envelope.")]
	public void ApplicationSectionCreate_Should_Return_Contention_Error_Envelope_When_Service_Throws_Contention_Exception(
		bool? sectionCreated, string expectedSectionCreated) {
		// Arrange
		const string contentionRetryGuidance =
			"Do not retry immediately. Run list-app-sections to confirm whether the section was created.";
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>())
			.Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(Arg.Any<EnvironmentSettings>(), Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new ApplicationSectionCreateException(
				"Section insert was rejected without detail while creating section 'Orders' (code 'UsrOrders').",
				ApplicationSectionCreateFailureClass.Contention,
				sectionCreated,
				contentionRetryGuidance));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Orders",
			EnvironmentName: "sandbox"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "a classified contention failure is still a failure envelope");
		result.ErrorClass.Should().Be("contention",
			because: "the contention failure class must reach the agent as the externally consumed kebab-case error-class wire value");
		result.SectionCreated.Should().Be(expectedSectionCreated,
			because: "the verified side-effect state thrown by the service must be surfaced verbatim on the section-created field");
		result.RetryGuidance.Should().Be(contentionRetryGuidance,
			because: "the contention retry-guidance must reach the agent unaltered on the error envelope");
	}

	[Test]
	[Category("Unit")]
	[Description("Builds an in-progress envelope (creatio-timeout / section-created=in-progress / poll guidance) when section creation exceeds the MCP response deadline.")]
	public void CreateSectionInProgressResponse_Should_Return_InProgress_Envelope_With_Poll_Guidance() {
		// Arrange
		const string caption = "Tasks";
		const string code = "UsrTask";

		// Act
		ApplicationSectionContextResponse result = ApplicationToolHelper.CreateSectionInProgressResponse(caption, code);

		// Assert
		result.Success.Should().BeFalse(
			because: "an unfinished creation is not a success envelope even though the work continues");
		result.ErrorClass.Should().Be("creatio-timeout",
			because: "the deadline path reuses the creatio-timeout class so existing client guidance applies");
		result.SectionCreated.Should().Be("in-progress",
			because: "in-progress must be distinct from 'unknown' so the agent knows the section is still being created, not verification-failed");
		result.Error.Should().Contain(caption,
			because: "the human-readable message must name the section being created");
		result.RetryGuidance.Should().Contain("list-app-sections",
			because: "the agent must be told to poll the read tools instead of retrying");
		result.RetryGuidance.Should().Contain("Do NOT retry",
			because: "retrying create-app-section would create a duplicate section, so the guidance must forbid it");
		result.RetryGuidance.Should().Contain("create-page",
			because: "the guidance must explicitly forbid the destructive create-page fallback that the never-green test exposed");
		result.Pages.Should().BeNull(
			because: "no readback is available yet when the deadline elapses mid-creation");
	}

	[Test]
	[Category("Unit")]
	[Description("Drives the real tool's catch(McpResponseDeadlineExceededException) path: when section creation exceeds the MCP response deadline the tool returns the in-progress envelope (success=false, creatio-timeout, section-created=in-progress, poll guidance, and the next-step a completed answer would carry) through the full chain, not only the helper in isolation.")]
	public void ApplicationSectionCreate_Should_Return_InProgress_Envelope_When_Service_Exceeds_Response_Deadline() {
		// Arrange — substitute the service to throw the deadline exception the heartbeat wrapper
		// raises when the work outlives the response budget, exercising the tool's deadline branch.
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		INavigationCacheResetter navigationCacheResetter = Substitute.For<INavigationCacheResetter>();
		navigationCacheResetter.BuildBrowserSessionNote(resolvedSettings).Returns("Run the menu refresh in the open tab.");
		commandResolver.ResolvePair<EnvironmentSettings, INavigationCacheResetter>(Arg.Any<EnvironmentOptions>())
			.Returns((resolvedSettings, navigationCacheResetter));
		applicationSectionCreateService.CreateSection(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new McpResponseDeadlineExceededException(
				ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
				TimeSpan.FromSeconds(45)));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act — server: null mirrors the existing heartbeat-contract tests; the deadline exception
		// short-circuits the heartbeat wrapper and is caught by the tool itself.
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrTasksApp",
			Caption: "Tasks",
			EnvironmentName: "sandbox",
			Code: "UsrTask"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "a deadline-bounded creation that has not finished is not a success envelope");
		result.ErrorClass.Should().Be("creatio-timeout",
			because: "the deadline branch must classify as creatio-timeout so existing client guidance applies");
		result.SectionCreated.Should().Be("in-progress",
			because: "the tool must report in-progress through the real catch path, not verification-failed");
		result.Error.Should().Contain("Tasks",
			because: "the in-progress message must name the section still being created server-side");
		result.RetryGuidance.Should().Contain("list-app-sections",
			because: "the agent must be steered to poll the read tools instead of retrying create-app-section");
		result.NextStep.Should().Be("Run the menu refresh in the open tab.",
			because: "ENG-102333: at the 45 s default most creations answer in-progress, and the browser-tab instruction depends only on the environment, so the in-progress answer must carry it too");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps an unknown side-effect verification outcome onto section-created=unknown in the structured error envelope.")]
	public void ApplicationSectionCreate_Should_Report_Unknown_Section_State_When_Verification_Was_Not_Possible() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new ApplicationSectionCreateException(
				"Creatio did not respond and verification also failed.",
				ApplicationSectionCreateFailureClass.CreatioTimeout,
				sectionCreated: null,
				"Check environment health before any retry."));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Orders",
			EnvironmentName: "sandbox"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.SectionCreated.Should().Be("unknown",
			because: "a null verification outcome must surface as the explicit 'unknown' wire value");
		result.ErrorClass.Should().Be("creatio-timeout",
			because: "the timeout classification is independent of the verification outcome");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the legacy error envelope shape (no classification fields) when the service throws a plain exception.")]
	public void ApplicationSectionCreate_Should_Return_Plain_Error_Envelope_When_Service_Throws_Plain_Exception() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new InvalidOperationException("Application id was not returned by get-app-info."));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrOrdersApp",
			Caption: "Orders",
			EnvironmentName: "sandbox"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "unclassified failures keep the existing error envelope behavior");
		result.Error.Should().Contain("Application id was not returned",
			because: "the original message must be preserved for unclassified failures");
		result.ErrorClass.Should().BeNull(
			because: "unclassified failures must not fabricate an error class");
		result.SectionCreated.Should().BeNull(
			because: "unclassified failures carry no verified side-effect state");
		result.RetryGuidance.Should().BeNull(
			because: "unclassified failures carry no synthesized retry guidance");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-create receives forbidden localization maps.")]
	public void ApplicationSectionCreate_Should_Reject_Localization_Map_Fields() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			EnvironmentName: "sandbox",
			ApplicationCode: "UsrOrdersApp",
			Caption: "Orders",
			TitleLocalizations: new Dictionary<string, string> {
				["en-US"] = "Orders"
			}), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "create-app-section should reject localization maps before any create side effect is attempted");
		result.Error.Should().Match("*scalar-only*",
			because: "the failure should explain that localization maps are forbidden on create-app-section");
		applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(default(string)!, default!);
		applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the section-update service with the top-level MCP request fields and returns structured before-and-after section envelopes on success.")]
	public void ApplicationSectionUpdate_Should_Return_Structured_Success_Envelope() {
		// Arrange
		IApplicationSectionUpdateService applicationSectionUpdateService = Substitute.For<IApplicationSectionUpdateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationSectionUpdateService.UpdateSection(resolvedSettings, Arg.Any<ApplicationSectionUpdateRequest>())
			.Returns(new ApplicationSectionUpdateResult(
				"pkg-uid",
				"UsrOrdersApp",
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				new ApplicationSectionInfoResult(
					"section-id",
					"UsrOrders",
					"{\"en-US\":\"Orders\"}",
					"Old description",
					"UsrOrder",
					"pkg-uid",
					"section-schema-uid",
					"icon-old",
					"#111111",
					null),
				new ApplicationSectionInfoResult(
					"section-id",
					"UsrOrders",
					"Orders",
					"New description",
					"UsrOrder",
					"pkg-uid",
					"section-schema-uid",
					"11111111-1111-1111-1111-111111111111",
					"#A6DE00",
					null)));
		ApplicationSectionUpdateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionUpdateService);

		// Act
		ApplicationSectionUpdateContextResponse result = tool.ApplicationSectionUpdate(new ApplicationSectionUpdateArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: "UsrOrders",
			EnvironmentName: "sandbox",
			Caption: "Orders",
			Description: "New description",
			IconId: "11111111-1111-1111-1111-111111111111",
			IconBackground: "#A6DE00"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		applicationSectionUpdateService.Received(1).UpdateSection(
			resolvedSettings,
			Arg.Is<ApplicationSectionUpdateRequest>(request =>
				request.ApplicationCode == "UsrOrdersApp" &&
				request.SectionCode == "UsrOrders" &&
				request.Caption == "Orders" &&
				request.Description == "New description" &&
				request.IconId == "11111111-1111-1111-1111-111111111111" &&
				request.IconBackground == "#A6DE00"));
		result.Success.Should().BeTrue(
			because: "a successful section-update call should be wrapped in a core-style success envelope");
		result.PreviousSection.Should().NotBeNull(
			because: "the MCP tool should return the section metadata before the update");
		result.Section.Should().NotBeNull(
			because: "the MCP tool should return the section metadata after the update");
		result.PreviousSection!.Caption.Should().Be("{\"en-US\":\"Orders\"}",
			because: "the before-section payload should preserve the original stored caption");
		result.Section!.Caption.Should().Be("Orders",
			because: "the after-section payload should preserve the updated plain-text caption");
	}

	[Test]
	[Category("Unit")]
	[Description("TC-U-49: maps caption-culture into the section-update request for the resolved environment (the service reads SysCulture through its own client of that environment), and returns the caption-culture readback and warnings.")]
	public void ApplicationSectionUpdate_Should_Pass_CaptionCulture_To_ResolvedEnvironment() {
		// Arrange
		IApplicationSectionUpdateService applicationSectionUpdateService = Substitute.For<IApplicationSectionUpdateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		ApplicationSectionInfoResult section = new(
			"section-id", "UsrOrders", "Orders", null, "UsrOrder", "pkg-uid", "section-schema-uid", "icon", "#111111", null);
		const string inactiveWarning = "Culture 'es-ES' exists but is inactive; users cannot select it until it is activated in the Languages section.";
		applicationSectionUpdateService.UpdateSection(resolvedSettings, Arg.Any<ApplicationSectionUpdateRequest>())
			.Returns(new ApplicationSectionUpdateResult(
				"pkg-uid", "UsrOrdersApp", "app-id", "Orders App", "UsrOrdersApp", "8.3.0", section, section,
				CaptionCulture: "es-ES",
				CaptionCultureValue: "Pedidos",
				PreservedCultures: ["de-DE"],
				Warnings: [inactiveWarning]));
		ApplicationSectionUpdateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionUpdateService);

		// Act
		ApplicationSectionUpdateContextResponse result = tool.ApplicationSectionUpdate(new ApplicationSectionUpdateArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: "UsrOrders",
			EnvironmentName: "sandbox",
			Caption: "Pedidos",
			CaptionCulture: "es-ES"), null, CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeTrue(
			because: "a caption written in another culture is a successful section update");
		applicationSectionUpdateService.Received(1).UpdateSection(
			resolvedSettings,
			Arg.Is<ApplicationSectionUpdateRequest>(request =>
				request.Caption == "Pedidos" && request.CaptionCulture == "es-ES"));
		result.CaptionCulture.Should().Be("es-ES",
			because: "the envelope must name the culture the caption was written in");
		result.CaptionCultureValue.Should().Be("Pedidos",
			because: "the envelope must return the stored caption in that culture");
		result.PreservedCultures.Should().Equal(["de-DE"],
			because: "the envelope must list the other languages that were kept");
		result.Warnings.Should().Equal([inactiveWarning],
			because: "the inactive-culture warning must reach the agent");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-update omits section-code.")]
	public void ApplicationSectionUpdate_Should_Return_Error_When_SectionCode_Is_Missing() {
		// Arrange
		IApplicationSectionUpdateService applicationSectionUpdateService = Substitute.For<IApplicationSectionUpdateService>();
		ApplicationSectionUpdateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionUpdateService);

		// Act
		ApplicationSectionUpdateContextResponse result = tool.ApplicationSectionUpdate(new ApplicationSectionUpdateArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: null!,
			EnvironmentName: "sandbox",
			Caption: "Orders"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should be returned as structured error payloads");
		result.Error.Should().Match("*section-code is required*",
			because: "the tool should explain that section-code is required for existing-section updates");
		applicationSectionUpdateService.DidNotReceiveWithAnyArgs().UpdateSection(default(string)!, default!);
		applicationSectionUpdateService.DidNotReceiveWithAnyArgs().UpdateSection(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-update receives no mutable fields.")]
	public void ApplicationSectionUpdate_Should_Return_Error_When_No_Mutable_Fields_Are_Provided() {
		// Arrange
		IApplicationSectionUpdateService applicationSectionUpdateService = Substitute.For<IApplicationSectionUpdateService>();
		ApplicationSectionUpdateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionUpdateService);

		// Act
		ApplicationSectionUpdateContextResponse result = tool.ApplicationSectionUpdate(new ApplicationSectionUpdateArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: "UsrOrders",
			EnvironmentName: "sandbox"), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should stay inside the structured response payload");
		result.Error.Should().Match("*at least one mutable field*",
			because: "the tool should explain that section-update requires at least one field to change");
		applicationSectionUpdateService.DidNotReceiveWithAnyArgs().UpdateSection(default(string)!, default!);
		applicationSectionUpdateService.DidNotReceiveWithAnyArgs().UpdateSection(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-update receives forbidden localization maps.")]
	public void ApplicationSectionUpdate_Should_Reject_Localization_Map_Fields() {
		// Arrange
		IApplicationSectionUpdateService applicationSectionUpdateService = Substitute.For<IApplicationSectionUpdateService>();
		ApplicationSectionUpdateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionUpdateService);

		// Act
		ApplicationSectionUpdateContextResponse result = tool.ApplicationSectionUpdate(new ApplicationSectionUpdateArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: "UsrOrders",
			EnvironmentName: "sandbox",
			Caption: "Orders",
			TitleLocalizations: new Dictionary<string, string> {
				["en-US"] = "Orders"
			}), null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeFalse(
			because: "update-app-section should reject localization maps before any update side effect is attempted");
		result.Error.Should().Match("*scalar-only*",
			because: "the failure should explain that localization maps are forbidden on update-app-section");
		applicationSectionUpdateService.DidNotReceiveWithAnyArgs().UpdateSection(default(string)!, default!);
		applicationSectionUpdateService.DidNotReceiveWithAnyArgs().UpdateSection(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when get-info provides both installed-application identifiers.")]
	public void ApplicationGetInfo_Should_Return_Error_When_Both_Identifiers_Are_Provided() {
		// Arrange
		IApplicationInfoService applicationInfoService = Substitute.For<IApplicationInfoService>();
		ApplicationGetInfoTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationInfoService);

		// Act
		ApplicationContextResponse result = tool.ApplicationGetInfo(new ApplicationGetInfoArgs(
			EnvironmentName: "sandbox",
			Id: "app-id",
			Code: "APP"));

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should now be returned as structured error payloads");
		result.Error.Should().Match("*exactly one*",
			because: "the MCP tool contract should reject ambiguous get-info requests that pass both identifiers");
		applicationInfoService.DidNotReceiveWithAnyArgs().GetApplicationInfo(default(string)!, default, default);
		applicationInfoService.DidNotReceiveWithAnyArgs()
			.GetApplicationInfo(default(EnvironmentSettings)!, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when the backend info lookup fails.")]
	public void ApplicationGetInfo_Should_Return_Error_When_Backend_Fails() {
		// Arrange
		IApplicationInfoService applicationInfoService = Substitute.For<IApplicationInfoService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationInfoService.GetApplicationInfo(resolvedSettings, null, "missing-app")
			.Returns(_ => throw new InvalidOperationException("Application 'missing-app' not found."));
		ApplicationGetInfoTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationInfoService);

		// Act
		ApplicationContextResponse result = tool.ApplicationGetInfo(new ApplicationGetInfoArgs(
			EnvironmentName: "sandbox",
			Id: null,
			Code: "missing-app"));

		// Assert
		result.Success.Should().BeFalse(
			because: "backend failures should now be returned as structured error payloads");
		result.Error.Should().Match("*missing-app*",
			because: "error envelopes should preserve the backend diagnostics");
		result.Error.Should().Match("*not found*",
			because: "error envelopes should remain readable for MCP clients");
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the application create service with the core-aligned required arguments and parsed optional-template-data-json.")]
	public async Task ApplicationCreate_Should_Return_Structured_Success_Envelope() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationCreateService.CreateApplication(
				resolvedSettings,
				Arg.Any<ApplicationCreateRequest>(),
				Arg.Any<Action<string>>())
			.Returns(new ApplicationInfoResult(
				"pkg-uid",
				"UsrCodexApp",
				[
					new ApplicationEntityInfoResult(
						"entity-uid",
						"UsrCodexApp",
						"Entity",
						[
							new ApplicationColumnInfoResult(
								"Name",
								"Name",
								"Text",
								null,
								"Const",
								"Default",
								Required: true)
						])
				],
				[
					new PageListItem {
						SchemaName = "UsrCodexApp_FormPage",
						UId = "page-uid",
						PackageName = "UsrCodexApp",
						ParentSchemaName = "BasePage"
					}
				],
				ApplicationId: "created-app-id",
				ApplicationName: "Codex App",
				ApplicationCode: "UsrCodexApp",
				ApplicationVersion: "1.0.0"));
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), default)
			.Returns(new ApplicationDataForgeResult(
				Used: true,
				Health: new DataForgeHealthResult(true, true, true, true, "corr-id"),
				Status: new DataForgeMaintenanceStatusResult(true, "Ready", null),
				Coverage: new DataForgeCoverage(true, true, true, true, true),
				Warnings: [],
				ContextSummary: new ApplicationDataForgeContextSummary(
					[new SimilarTableResult("Contact", "Contact", null)],
					[new SimilarLookupResult("lookup-id", "ContactType", "Customer", 0.98m)],
					["Contact->Account"],
					[new ApplicationDataForgeColumnHint("Contact", 3, 1, 1)])));
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: "auto",
			IconBackground: "#0058EF",
			ClientTypeId: "22222222-2222-2222-2222-222222222222",
			OptionalTemplateDataJson: """
				{"entitySchemaName":"UsrCodexEntity","useExistingEntitySchema":true,"useAIContentGeneration":false,"appSectionDescription":"Section description"}
				"""));

		// Assert
		applicationCreateService.Received(1).CreateApplication(
			resolvedSettings,
			Arg.Is<ApplicationCreateRequest>(request =>
				request.Name == "Codex App" &&
				request.Code == "UsrCodexApp" &&
				request.Description == null &&
				request.TemplateCode == "AppFreedomUI" &&
				request.IconId == "auto" &&
				request.IconBackground == "#0058EF" &&
				request.ClientTypeId == "22222222-2222-2222-2222-222222222222" &&
				request.OptionalTemplateData != null &&
				request.OptionalTemplateData.EntitySchemaName == "UsrCodexEntity" &&
				request.OptionalTemplateData.UseExistingEntitySchema == true &&
				request.OptionalTemplateData.UseAiContentGeneration == false &&
				request.OptionalTemplateData.AppSectionDescription == "Section description"),
			Arg.Any<Action<string>>());
		enrichmentService.Received(1).Enrich(
			Arg.Is<ApplicationCreateArgs>(request =>
				request.EnvironmentName == "sandbox" &&
				request.Name == "Codex App" &&
				request.Code == "UsrCodexApp"),
			Arg.Is<ApplicationOptionalTemplateData?>(templateData =>
				templateData != null &&
				templateData.EntitySchemaName == "UsrCodexEntity" &&
				templateData.AppSectionDescription == "Section description"),
			default);
		result.Success.Should().BeTrue(
			because: "successful create calls should be wrapped in a core-style success envelope");
		result.Error.Should().BeNull(
			because: "successful create calls should not include an error payload");
		result.PackageUId.Should().Be("pkg-uid",
			because: "the create MCP tool should preserve the primary package identifier from the backend service");
		result.CanonicalMainEntityName.Should().Be("UsrCodexApp",
			because: "the create MCP tool should expose the canonical main entity when the created app returns one");
		result.ApplicationId.Should().Be("created-app-id",
			because: "create-app should return the installed application identifier in the same envelope shape as get-app-info");
		result.ApplicationCode.Should().Be("UsrCodexApp",
			because: "create-app should return the created application code in the structured envelope");
		result.Entities![0].Columns[0].DataValueType.Should().Be("Text",
			because: "the create MCP tool should preserve Clio-style column metadata");
		result.Pages.Should().ContainSingle(
			because: "create-app should return the same primary-package page summaries as get-app-info");
		result.Pages![0].SchemaName.Should().Be("UsrCodexApp_FormPage");
		result.DataForge.Should().NotBeNull(
			because: "create-app should return Data Forge diagnostics together with the created application metadata");
		result.DataForge!.Used.Should().BeTrue(
			because: "create-app should always report that the Data Forge enrichment stage ran");
		result.DataForge.ContextSummary!.ColumnHints.Should().ContainSingle(
			hint => hint.TableName == "Contact" && hint.ColumnCount == 3,
			because: "create-app should expose compact column hints instead of the full Data Forge column payload");
	}

	[Test]
	[Category("Unit")]
	[Description("Forwards a non-null stage reporter into the application create service so a regression that dropped the reportStage wiring (passing null instead of the reporter) fails; the no-op-vs-real distinction requires a live channel and is covered by the Fix 8 E2E marker assertion, not this unit test.")]
	public async Task ApplicationCreate_Should_Forward_NonNull_Reporter_To_Create_Service() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		Action<string>? capturedReporter = null;
		applicationCreateService.CreateApplication(
				Arg.Any<EnvironmentSettings>(),
				Arg.Any<ApplicationCreateRequest>(),
				Arg.Do<Action<string>>(reporter => capturedReporter = reporter))
			.Returns(new ApplicationInfoResult(
				PackageUId: "pkg-uid",
				PackageName: "UsrCodexApp",
				Entities: Array.Empty<ApplicationEntityInfoResult>(),
				ApplicationId: "created-app-id"));
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), Arg.Any<CancellationToken>())
			.Returns(new ApplicationDataForgeResult(
				Used: false, Health: null, Status: null, Coverage: null,
				Warnings: Array.Empty<string>(), ContextSummary: null));
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: null,
			ClientTypeId: null));

		// Assert
		capturedReporter.Should().NotBeNull(
			because: "the tool must forward a real reportStage callback into CreateApplication; a dropped-wiring regression passing null here would break per-phase progress");
		Action invokeReporter = () => capturedReporter!("enriching application model");
		invokeReporter.Should().NotThrow(
			because: "the forwarded reporter must be safely invocable so the tool-level 'enriching application model' marker can be pushed without surfacing from the tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Propagates OperationCanceledException from the shared DataForgeEnrichmentBuilder as MCP cancellation instead of converting it into a normal ApplicationContextResponse error, and confirms CreateApplication is never called once enrichment observes the caller's own cancellation (review #1143 follow-up: the same builder rethrow used by sync-schemas must also be preserved by every other consumer, including create-app).")]
	public async Task ApplicationCreate_Should_Propagate_Cancellation_From_Enrichment_Instead_Of_Creating_Application() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		using CancellationTokenSource cts = new();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		// Configured against the EXACT token (not Arg.Any<CancellationToken>()) so a future regression that
		// forwards CancellationToken.None instead of the caller-supplied token stops matching and fails the
		// assertions below, mirroring the SchemaSyncTool cancellation test this one is modeled on.
		enrichmentService
			.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), cts.Token)
			.Returns(_ => {
				cts.Cancel();
				throw new OperationCanceledException(cts.Token);
			});
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		Func<Task> act = async () => await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: null,
			ClientTypeId: null), cts.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(
			because: "cancellation must propagate as MCP cancellation rather than be converted into a normal ApplicationContextResponse error");
		applicationCreateService.DidNotReceiveWithAnyArgs().CreateApplication(
			default(EnvironmentSettings)!, default!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("APD-20255: after CreateApp, the tool runs the column-copying step on the call's environment with the call's template data, and returns its warning.")]
	public async Task ApplicationCreate_Should_SwitchOnColumnCopying_For_CreatedApplication() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		ApplicationInfoResult created = new("pkg-uid", "UsrCodexApp", [], ApplicationCode: "UsrCodexApp");
		applicationCreateService.CreateApplication(resolvedSettings, Arg.Any<ApplicationCreateRequest>(),
				Arg.Any<Action<string>>())
			.Returns(created);
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), Arg.Any<CancellationToken>())
			.Returns(new ApplicationDataForgeResult(
				Used: false, Health: null, Status: null, Coverage: null,
				Warnings: Array.Empty<string>(), ContextSummary: null));
		ICreatedAppColumnCopying columnCopying = commandResolver.PassCreatedAppThroughColumnCopying();
		columnCopying.SwitchOnCopying(created, Arg.Any<ApplicationOptionalTemplateData>(), Arg.Any<EnvironmentOptions>())
			.Returns(created with { Warnings = ["copying warning"] });
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: null,
			ClientTypeId: null,
			OptionalTemplateDataJson: """{"appSectionDescription":"Loans"}"""));

		// Assert
		columnCopying.Received(1).SwitchOnCopying(created,
			Arg.Is<ApplicationOptionalTemplateData>(data => data != null && data.AppSectionDescription == "Loans"),
			Arg.Is<EnvironmentOptions>(environment => environment.Environment == "sandbox"));
		commandResolver.Received().Resolve<ICreatedAppColumnCopying>(
			Arg.Is<EnvironmentOptions>(environment => environment.Environment == "sandbox"));
		result.Success.Should().BeTrue(because: "the application was created");
		result.Warnings.Should().Contain("copying warning",
			because: "a column the step could not change is reported to the caller");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-20255: when the column-copying step cannot be resolved, create-app still reports the created application, with a warning.")]
	public async Task ApplicationCreate_Should_Warn_When_ColumnCopying_Cannot_Be_Resolved() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		commandResolver.Resolve<ICreatedAppColumnCopying>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new InvalidOperationException("container failed"));
		applicationCreateService.CreateApplication(resolvedSettings, Arg.Any<ApplicationCreateRequest>(),
				Arg.Any<Action<string>>())
			.Returns(new ApplicationInfoResult("pkg-uid", "UsrCodexApp", [], ApplicationCode: "UsrCodexApp"));
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), Arg.Any<CancellationToken>())
			.Returns(new ApplicationDataForgeResult(
				Used: false, Health: null, Status: null, Coverage: null,
				Warnings: Array.Empty<string>(), ContextSummary: null));
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: null,
			ClientTypeId: null));

		// Assert
		result.Success.Should().BeTrue(because: "the application exists, so the answer must not say it failed");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("container failed"),
			because: "the caller is told that copying was not switched on and why");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes the application context response using Clio kebab-case field names.")]
	public void ApplicationContextResponse_Should_Serialize_Using_Clio_Field_Names() {
		// Arrange
		ApplicationContextResponse response = new(
			Success: true,
			PackageUId: "pkg-uid",
			PackageName: "Pkg",
			CanonicalMainEntityName: "UsrEntity",
			ApplicationId: "app-id",
			ApplicationName: "Codex App",
			ApplicationCode: "UsrCodexApp",
			ApplicationVersion: "8.3.0",
			Entities: [
				new ApplicationEntityResult(
					UId: "entity-uid",
					Name: "UsrEntity",
					Caption: "Entity",
					Columns: [
						new ApplicationColumnResult(
							Name: "Name",
							Caption: "Name",
							DataValueType: "Text",
							ReferenceSchema: "Contact",
							DefaultValueConfig: new EntitySchemaDefaultValueConfig { Source = "Const", Value = "Default text" },
							Required: true)
					],
					Virtual: true)
			],
			Pages: [
				new PageListItem {
					SchemaName = "UsrEntity_FormPage",
					UId = "page-uid",
					PackageName = "Pkg",
					ParentSchemaName = "BasePage"
				}
			],
			SchemaNamePrefix: "Usr",
			DataForge: new ApplicationDataForgeResult(
				Used: true,
				Health: new DataForgeHealthResult(true, true, true, true, "corr-id"),
				Status: new DataForgeMaintenanceStatusResult(true, "Ready", null),
				Coverage: new DataForgeCoverage(true, true, false, true, false),
				Warnings: ["tables:Task App:degraded"],
				ContextSummary: new ApplicationDataForgeContextSummary(
					[new SimilarTableResult("Contact", "Contact", null)],
					[],
					["Contact->Account"],
					[new ApplicationDataForgeColumnHint("Contact", 2, 1, 1)])));

		// Act
		string json = JsonSerializer.Serialize(response);

		// Assert
		json.Should().Contain("\"package-u-id\":\"pkg-uid\"",
			because: "application context responses should keep Clio kebab-case payload fields");
		json.Should().Contain("\"package-name\":\"Pkg\"",
			because: "application context responses should keep Clio kebab-case payload fields");
		json.Should().Contain("\"canonical-main-entity-name\":\"UsrEntity\"",
			because: "application context responses should expose the canonical main entity when it is known");
		json.Should().Contain("\"application-id\":\"app-id\"",
			because: "application context responses should preserve the installed application identifier");
		json.Should().Contain("\"application-name\":\"Codex App\"",
			because: "application context responses should preserve the installed application display name");
		json.Should().Contain("\"application-code\":\"UsrCodexApp\"",
			because: "application context responses should preserve the installed application code");
		json.Should().Contain("\"application-version\":\"8.3.0\"",
			because: "application context responses should preserve the installed application version");
		json.Should().Contain("\"pages\"",
			because: "application context responses should now surface primary-package page summaries");
		json.Should().Contain("\"schema-name-prefix\":\"Usr\"",
			because: "application context responses should surface the active SchemaNamePrefix using the standard kebab-case field name");
		json.Should().Contain("\"schema-name\":\"UsrEntity_FormPage\"",
			because: "application page payloads should use schema-name instead of name");
		json.Should().Contain("\"u-id\":\"entity-uid\"",
			because: "entity payloads should keep Clio kebab-case payload fields");
		json.Should().Contain("\"virtual\":true",
			because: "entity payloads should expose the virtual-schema readback flag");
		json.Should().Contain("\"data-value-type\":\"Text\"",
			because: "column payloads should keep the legacy data-value-type field for backward compatibility");
		json.Should().Contain("\"reference-schema\":\"Contact\"",
			because: "lookup payloads should keep the legacy reference-schema field for backward compatibility");
		json.Should().Contain("\"type\":\"Text\"",
			because: "the unified vocabulary adds the canonical 'type' field that mirrors the write surfaces (ENG-90313)");
		json.Should().Contain("\"reference-schema-name\":\"Contact\"",
			because: "the unified vocabulary adds the canonical 'reference-schema-name' field that mirrors the write surfaces (ENG-90313)");
		json.Should().Contain("\"required\":true",
			because: "the unified vocabulary adds the 'required' flag the write surfaces accept (ENG-90313)");
		json.Should().Contain("\"default-value-config\":{\"source\":\"Const\",\"value\":\"Default text\"",
			because: "column payloads must expose the typed default-value-config in the sync-schemas write vocabulary so a defaulted column round-trips (issue #969)");
		json.Should().Contain("\"dataforge\"",
			because: "create-app responses should serialize the optional Data Forge diagnostics block");
		json.Should().Contain("\"context-summary\"",
			because: "the Data Forge diagnostics should use a stable kebab-case context-summary field");
		json.Should().Contain("\"column-hints\"",
			because: "the compact Data Forge summary should expose kebab-case column hint metadata");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes the application list response using the Clio envelope shape.")]
	public void ApplicationListResponse_Should_Serialize_Using_Clio_Field_Names() {
		// Arrange
		ApplicationListResponse response = new(
			Success: true,
			Applications: [
				new ApplicationListItemResult(
					Id: "app-id",
					Name: "Codex App",
					Code: "UsrCodexApp",
					Version: "1.0.0")
			]);

		// Act
		string json = JsonSerializer.Serialize(response);

		// Assert
		json.Should().Contain("\"success\":true",
			because: "list responses should still use the structured success envelope");
		json.Should().Contain("\"applications\"",
			because: "list responses should expose the Clio list collection field");
		json.Should().Contain("\"id\":\"app-id\"",
			because: "application list items should preserve their identifiers in the serialized payload");
	}

	[Test]
	[Category("Unit")]
	[Description("Maps the with-mobile-pages MCP argument onto the create request so a web-only app skips mobile page generation.")]
	public async Task ApplicationCreate_Should_Map_WithMobilePages_Onto_Request() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationCreateService.CreateApplication(Arg.Any<EnvironmentSettings>(), Arg.Any<ApplicationCreateRequest>(), Arg.Any<Action<string>>())
			.Returns(new ApplicationInfoResult(
				PackageUId: "pkg-uid",
				PackageName: "UsrCodexApp",
				Entities: Array.Empty<ApplicationEntityInfoResult>(),
				ApplicationId: "created-app-id"));
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), Arg.Any<CancellationToken>())
			.Returns(new ApplicationDataForgeResult(
				Used: false, Health: null, Status: null, Coverage: null,
				Warnings: Array.Empty<string>(), ContextSummary: null));
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Web Portal",
			Code: "UsrWebPortal",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: null,
			ClientTypeId: null,
			WithMobilePages: false,
			OptionalTemplateDataJson: null));

		// Assert
		// with-mobile-pages=false must be forwarded so the create flow suppresses the main entity mobile pages
		applicationCreateService.Received(1).CreateApplication(
			resolvedSettings,
			Arg.Is<ApplicationCreateRequest>(request => !request.WithMobilePages),
			Arg.Any<Action<string>>());
	}

	[Test]
	[Category("Unit")]
	[Description("Defaults the with-mobile-pages MCP argument to true so existing create-app callers keep the full page set.")]
	public void ApplicationCreateArgs_Should_Default_WithMobilePages_To_True() {
		// Arrange
		ApplicationCreateArgs args = new(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp");

		// Act
		bool withMobilePages = args.WithMobilePages;

		// Assert
		withMobilePages.Should().BeTrue(
			because: "omitting with-mobile-pages must preserve the existing mobile-enabled default");
	}

	[Test]
	[Category("Unit")]
	[Description("Declares the core-aligned required attributes for the create-app fields while keeping description optional.")]
	public void ApplicationCreateArgs_Should_Mark_Core_Required_Fields_As_Required() {
		// Arrange
		Type argsType = typeof(ApplicationCreateArgs);
		string[] requiredProperties = [
			nameof(ApplicationCreateArgs.Name),
			nameof(ApplicationCreateArgs.Code)
		];
		string[] optionalProperties = [
			// environment-name is schema-optional (FR-05a, ENG-93347): passthrough supplies the tenant
			// via the X-Integration-Credentials header; non-passthrough requiredness is enforced by the
			// resolver at runtime.
			nameof(ApplicationCreateArgs.EnvironmentName),
			nameof(ApplicationCreateArgs.TemplateCode),
			nameof(ApplicationCreateArgs.IconBackground),
			nameof(ApplicationCreateArgs.IconId),
			nameof(ApplicationCreateArgs.ClientTypeId),
			nameof(ApplicationCreateArgs.Description),
			nameof(ApplicationCreateArgs.OptionalTemplateDataJson)
		];

		// Act
		string[] propertiesWithoutRequired = requiredProperties
			.Where(propertyName => argsType.GetProperty(propertyName)!
				.GetCustomAttributes(typeof(RequiredAttribute), false)
				.Length == 0)
			.ToArray();
		string[] propertiesStillRequired = optionalProperties
			.Where(propertyName => argsType.GetProperty(propertyName)!
				.GetCustomAttributes(typeof(RequiredAttribute), false)
				.Length > 0)
			.ToArray();

		// Assert
		propertiesWithoutRequired.Should().BeEmpty(
			because: "the MCP server should see the core-required create fields as required");
		propertiesStillRequired.Should().BeEmpty(
			because: "description and optional extension fields should remain optional in the MCP contract");
	}

	[TestCase("ab")]
	[TestCase(101)]
	[Category("Unit")]
	[Description("create-app refuses a name outside Creatio's 3-100 character range before the Data Forge probe and before the create service, so the caller learns the rule without any site call.")]
	public async Task ApplicationCreate_Should_Reject_Name_Outside_Creatio_Length_Range_Before_Any_Site_Call(object name) {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: name is int length ? new string('a', length) : (string)name,
			Code: "UsrCodexApp"));

		// Assert
		result.Success.Should().BeFalse(because: "Creatio refuses such a name, so clio must not send it");
		result.Error.Should().Match("*3 to 100 characters*",
			because: "the refusal must state the range the caller has to meet");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<EnvironmentSettings>(default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("create-app with resolve-only=true answers the code from the create service's own resolution and creates nothing: no Data Forge probe and no CreateApplication call.")]
	public async Task ApplicationCreate_ResolveOnly_Should_Return_The_Resolved_Code_Without_Creating() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationCreateService.ResolveIdentity(resolvedSettings, Arg.Any<ApplicationCreateRequest>())
			.Returns(new ResolvedCreationIdentity("UsrCodexApp", "Usr", "Codex App"));
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox", Name: "Codex App", Code: "codex app", ResolveOnly: true), null!, null!);

		// Assert
		result.Success.Should().BeTrue(because: "a resolvable request answers with its code");
		result.ResolvedCode.Should().Be("UsrCodexApp", because: "the code comes from the service's resolution");
		result.ResolvedName.Should().Be("Codex App", because: "the resolved name is returned with it");
		result.SchemaNamePrefix.Should().Be("Usr", because: "the answer names the prefix it was resolved with");
		result.ApplicationId.Should().BeNull(because: "nothing was created, so there is no application identity");
		result.NextStep.Should().Contain("nothing was created", because: "the answer must not read as a creation");
		applicationCreateService.Received(1).ResolveIdentity(resolvedSettings,
			Arg.Is<ApplicationCreateRequest>(request => request.Name == "Codex App" && request.Code == "codex app"));
		applicationCreateService.DidNotReceiveWithAnyArgs().CreateApplication(default(EnvironmentSettings)!, default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
	}

	[Test]
	[Category("Unit")]
	[Description("create-app with resolve-only=true still runs the real call's pre-site validation, so a name outside 3-100 is refused without resolving anything.")]
	public async Task ApplicationCreate_ResolveOnly_Should_Keep_The_Real_Call_Validation() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationCreateService,
			Substitute.For<IApplicationCreateEnrichmentService>());

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox", Name: "ab", Code: "UsrCodexApp", ResolveOnly: true), null!, null!);

		// Assert
		result.Success.Should().BeFalse(because: "the real call would refuse this name");
		result.Error.Should().Match("*3 to 100 characters*", because: "the refusal is the real call's refusal");
		applicationCreateService.DidNotReceiveWithAnyArgs().ResolveIdentity(default!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("create-app with resolve-only=true answers the service's refusal as a failure envelope carrying its message (PR #2082 review).")]
	public async Task ApplicationCreate_ResolveOnly_Should_Answer_The_Service_Refusal() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>())
			.Returns(new EnvironmentSettings { Uri = "https://sandbox.example.com" });
		applicationCreateService.ResolveIdentity(Arg.Any<EnvironmentSettings>(), Arg.Any<ApplicationCreateRequest>())
			.Returns(_ => throw new ArgumentException("icon-background '#123456' is not a Freedom UI palette color."));
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(Substitute.For<ILogger>(), commandResolver, applicationCreateService,
			Substitute.For<IApplicationCreateEnrichmentService>());

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox", Name: "Codex App", Code: "UsrCodexApp", IconBackground: "#123456",
			ResolveOnly: true), null!, null!);

		// Assert
		result.Success.Should().BeFalse(because: "the service refused the request");
		result.Error.Should().Contain("is not a Freedom UI palette color", because: "the refusal message reaches the caller");
		result.ResolvedCode.Should().BeNull(because: "a refused request has no resolved code");
		applicationCreateService.DidNotReceiveWithAnyArgs().CreateApplication(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("create-app-section with resolve-only=true answers the code from the section service's own resolution and creates nothing.")]
	public void ApplicationSectionCreate_ResolveOnly_Should_Return_The_Resolved_Code_Without_Creating() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationSectionCreateService.ResolveSectionIdentity(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>())
			.Returns(new ResolvedCreationIdentity("UsrOrderItems", "Usr"));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act
		ApplicationSectionContextResponse result = tool.ApplicationSectionCreate(new ApplicationSectionCreateArgs(
			ApplicationCode: "UsrOrdersApp", Caption: "Order items", EnvironmentName: "sandbox", ResolveOnly: true),
			null!, null!, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

		// Assert
		result.Success.Should().BeTrue(because: "a resolvable request answers with its code");
		result.ResolvedCode.Should().Be("UsrOrderItems", because: "the code comes from the service's resolution");
		result.SchemaNamePrefix.Should().Be("Usr", because: "the answer names the prefix it was resolved with");
		result.Section.Should().BeNull(because: "nothing was created");
		applicationSectionCreateService.Received(1).ResolveSectionIdentity(resolvedSettings,
			Arg.Is<ApplicationSectionCreateRequest>(request => request.Caption == "Order items"));
		applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(
			default(EnvironmentSettings)!, default!, default, default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when optional-template-data-json is invalid.")]
	public async Task ApplicationCreate_Should_Return_Error_When_OptionalTemplateDataJson_Is_Invalid() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: "{not-json"));

		// Assert
		result.Success.Should().BeFalse(
			because: "validation failures should now be returned as structured error payloads");
		result.Error.Should().Match("*optional-template-data-json*",
			because: "the create tool should reject malformed template data before calling the backend service");
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(string)!, default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when create-app receives forbidden localization maps.")]
	public async Task ApplicationCreate_Should_Reject_Localization_Map_Fields() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: null,
			TitleLocalizations: new Dictionary<string, string> {
				["en-US"] = "Codex App"
			}));

		// Assert
		result.Success.Should().BeFalse(
			because: "create-app should reject localization maps before any enrichment or create side effect is attempted");
		result.Error.Should().Match("*scalar-only*",
			because: "the failure should explain that localization maps are forbidden on create-app");
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(string)!, default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when optional-template-data-json requests AI content generation.")]
	public async Task ApplicationCreate_Should_Return_Error_When_OptionalTemplateDataJson_Requests_AiContentGeneration() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: JsonSerializer.Serialize(new {
				useAIContentGeneration = true
			})));

		// Assert
		result.Success.Should().BeFalse(
			because: "validation failures should now be returned as structured error payloads");
		result.Error.Should().Match("*useAiContentGeneration=true*",
			because: "the create tool should match the core behavior that rejects AI-generated template content");
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(string)!, default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when entitySchemaName is supplied without useExistingEntitySchema=true, which would cause a server-side NPE.")]
	public async Task ApplicationCreate_Should_Return_Error_When_EntitySchemaName_Provided_Without_UseExistingEntitySchema() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Customer Base",
			Code: "UsrCustomerBase",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: JsonSerializer.Serialize(new {
				entitySchemaName = "UsrCustomerProfile"
			})));

		// Assert
		result.Success.Should().BeFalse(
			because: "passing entitySchemaName without useExistingEntitySchema=true triggers a server-side NullReferenceException and must be blocked in clio");
		result.Error.Should().Match("*useExistingEntitySchema=true*",
			because: "the error message must tell the caller that entitySchemaName is only valid together with useExistingEntitySchema=true");
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(string)!, default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when useExistingEntitySchema=true is supplied without entitySchemaName.")]
	public async Task ApplicationCreate_Should_Return_Error_When_UseExistingEntitySchema_True_But_EntitySchemaName_Is_Empty() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Customer Base",
			Code: "UsrCustomerBase",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: JsonSerializer.Serialize(new {
				useExistingEntitySchema = true
			})));

		// Assert
		result.Success.Should().BeFalse(
			because: "useExistingEntitySchema=true without entitySchemaName is an incomplete and unusable combination");
		result.Error.Should().Match("*entitySchemaName*required*",
			because: "the error message must tell the caller that entitySchemaName is required when useExistingEntitySchema=true");
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
		applicationCreateService.DidNotReceiveWithAnyArgs()
			.CreateApplication(default(string)!, default!);
		enrichmentService.DidNotReceiveWithAnyArgs().Enrich(default!, default!, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when the backend create flow fails.")]
	public async Task ApplicationCreate_Should_Return_Error_When_Backend_Fails() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationCreateService.CreateApplication(resolvedSettings, Arg.Any<ApplicationCreateRequest>(), Arg.Any<Action<string>>())
			.Returns(_ => throw new InvalidOperationException("Template dependency failed."));
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), default)
			.Returns(new ApplicationDataForgeResult(
				Used: true,
				Health: null,
				Status: null,
				Coverage: new DataForgeCoverage(false, false, false, false, false),
				Warnings: ["dataforge:unavailable"],
				ContextSummary: new ApplicationDataForgeContextSummary([], [], [], [])));
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: "AppFreedomUI",
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: null));

		// Assert
		result.Success.Should().BeFalse(
			because: "backend failures should now be returned as structured error payloads");
		result.Error.Should().Match("*Template dependency failed*",
			because: "the create error envelope should preserve the backend diagnostics");
		enrichmentService.Received(1).Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), default);
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the section-list service with the top-level MCP request fields and returns the structured section list envelope on success.")]
	public void ApplicationSectionGetList_Should_Return_Structured_Success_Envelope() {
		// Arrange
		IApplicationSectionGetListService applicationSectionGetListService = Substitute.For<IApplicationSectionGetListService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationSectionGetListService.GetSections(resolvedSettings, Arg.Any<ApplicationSectionGetListRequest>())
			.Returns(new ApplicationSectionGetListResult(
				"pkg-uid",
				"UsrOrdersApp",
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				[
					new ApplicationSectionInfoResult(
						"section-id",
						"UsrOrders",
						"Orders",
						"Order workspace",
						"UsrOrder",
						"pkg-uid",
						"section-schema-uid",
						"icon-id",
						"#A6DE00",
						null)
				]));
		ApplicationSectionGetListTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionGetListService);

		// Act
		ApplicationSectionListContextResponse result = tool.ApplicationSectionGetList(new ApplicationSectionGetListArgs(
			ApplicationCode: "UsrOrdersApp",
			EnvironmentName: "sandbox"));

		// Assert
		applicationSectionGetListService.Received(1).GetSections(
			resolvedSettings,
			Arg.Is<ApplicationSectionGetListRequest>(request =>
				request.ApplicationCode == "UsrOrdersApp"));
		result.Success.Should().BeTrue(
			because: "a successful section-list call should be wrapped in a core-style success envelope");
		result.ApplicationCode.Should().Be("UsrOrdersApp",
			because: "the section-list envelope should preserve the target application code");
		result.Sections.Should().ContainSingle(
			because: "the section-list envelope should surface the section collection returned by the backend service");
		result.Sections![0].Code.Should().Be("UsrOrders",
			because: "the section-list envelope should preserve each section code");
		result.Error.Should().BeNull(
			because: "successful section-list calls should not include an error payload");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-list omits application-code.")]
	public void ApplicationSectionGetList_Should_Return_Error_When_ApplicationCode_Is_Missing() {
		// Arrange
		IApplicationSectionGetListService applicationSectionGetListService = Substitute.For<IApplicationSectionGetListService>();
		ApplicationSectionGetListTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionGetListService);

		// Act
		ApplicationSectionListContextResponse result = tool.ApplicationSectionGetList(new ApplicationSectionGetListArgs(
			ApplicationCode: null!,
			EnvironmentName: "sandbox"));

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should be returned as structured error payloads");
		result.Error.Should().Match("*application-code is required*",
			because: "the tool should explain that application-code is the required selector for section discovery");
		applicationSectionGetListService.DidNotReceiveWithAnyArgs().GetSections(default(string)!, default!);
		applicationSectionGetListService.DidNotReceiveWithAnyArgs().GetSections(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Calls the section-delete service with the top-level MCP request fields and returns the structured deleted-section envelope on success.")]
	public void ApplicationSectionDelete_Should_Return_Structured_Success_Envelope() {
		// Arrange
		IApplicationSectionDeleteService applicationSectionDeleteService = Substitute.For<IApplicationSectionDeleteService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		applicationSectionDeleteService.DeleteSection(resolvedSettings, Arg.Any<ApplicationSectionDeleteRequest>())
			.Returns(new ApplicationSectionDeleteResult(
				null,
				null,
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				new ApplicationSectionInfoResult(
					"section-id",
					"UsrOrders",
					"Orders",
					"Order workspace",
					"UsrOrder",
					"pkg-uid",
					"section-schema-uid",
					"icon-id",
					"#A6DE00",
					null)));
		ApplicationSectionDeleteTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionDeleteService);

		// Act
		ApplicationSectionDeleteContextResponse result = tool.ApplicationSectionDelete(new ApplicationSectionDeleteArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: "UsrOrders",
			EnvironmentName: "sandbox",
			DeleteEntitySchema: false));

		// Assert
		applicationSectionDeleteService.Received(1).DeleteSection(
			resolvedSettings,
			Arg.Is<ApplicationSectionDeleteRequest>(request =>
				request.ApplicationCode == "UsrOrdersApp" &&
				request.SectionCode == "UsrOrders" &&
				request.DeleteEntitySchema == false));
		result.Success.Should().BeTrue(
			because: "a successful section-delete call should be wrapped in a core-style success envelope");
		result.ApplicationCode.Should().Be("UsrOrdersApp",
			because: "the section-delete envelope should preserve the target application code");
		result.DeletedSection.Should().NotBeNull(
			because: "the section-delete envelope should return the deleted section metadata");
		result.DeletedSection!.Code.Should().Be("UsrOrders",
			because: "the deleted-section envelope should preserve the deleted section code");
		result.Error.Should().BeNull(
			because: "successful section-delete calls should not include an error payload");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when section-delete omits section-code.")]
	public void ApplicationSectionDelete_Should_Return_Error_When_SectionCode_Is_Missing() {
		// Arrange
		IApplicationSectionDeleteService applicationSectionDeleteService = Substitute.For<IApplicationSectionDeleteService>();
		ApplicationSectionDeleteTool tool = new(
			Substitute.For<ILogger>(), Substitute.For<IToolCommandResolver>(), applicationSectionDeleteService);

		// Act
		ApplicationSectionDeleteContextResponse result = tool.ApplicationSectionDelete(new ApplicationSectionDeleteArgs(
			ApplicationCode: "UsrOrdersApp",
			SectionCode: " ",
			EnvironmentName: "sandbox",
			DeleteEntitySchema: false));

		// Assert
		result.Success.Should().BeFalse(
			because: "tool validation failures should be returned as structured error payloads");
		result.Error.Should().Match("*section-code is required*",
			because: "the tool should explain that section-code identifies the section to remove");
		applicationSectionDeleteService.DidNotReceiveWithAnyArgs().DeleteSection(default(string)!, default!);
		applicationSectionDeleteService.DidNotReceiveWithAnyArgs().DeleteSection(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the stable MCP tool name for delete-app so callers and tests share the same production identifier.")]
	public void ApplicationDelete_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ApplicationDeleteTool)
			.GetMethod(nameof(ApplicationDeleteTool.DeleteApplication))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Act
		string toolName = attribute.Name;

		// Assert
		toolName.Should().Be(ApplicationDeleteTool.ToolName,
			because: "the MCP tool name must stay centralized on the production tool type");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a structured error envelope when delete-app omits app-name.")]
	public void ApplicationDelete_Should_Return_Error_When_AppName_Is_Missing() {
		// Arrange
		UninstallAppCommand startupCommand = new(
			Substitute.For<IApplicationClient>(),
			new EnvironmentSettings(),
			Substitute.For<IDataProvider>(),
			new ApplicationManager(
				Substitute.For<IWorkingDirectoriesProvider>(),
				Substitute.For<IDataProvider>(),
				Substitute.For<ISettingsRepository>(),
				Substitute.For<IApplicationClientFactory>(),
				Substitute.For<IApplicationInstaller>()));
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		ApplicationDeleteTool tool = new(startupCommand, logger, commandResolver);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(new ApplicationDeleteArgs(
			EnvironmentName: "sandbox",
			AppName: " ",
			Uri: null,
			Login: null,
			Password: null));

		// Assert
		response.Success.Should().BeFalse(
			because: "delete-app should reject calls that do not identify the application to uninstall");
		response.Error.Should().Contain("app-name is required",
			because: "the tool should explain which required MCP argument is missing");
		commandResolver.DidNotReceiveWithAnyArgs().Resolve<UninstallAppCommand>(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves delete-app against the current MCP connection arguments instead of the startup-time command instance.")]
	public void ApplicationDelete_Should_Resolve_Command_From_Current_Mcp_Connection() {
		// Arrange
		IApplicationClient startupApplicationClient = Substitute.For<IApplicationClient>();
		UninstallAppCommand startupCommand = new(
			startupApplicationClient,
			new EnvironmentSettings(),
			Substitute.For<IDataProvider>(),
			new ApplicationManager(
				Substitute.For<IWorkingDirectoriesProvider>(),
				Substitute.For<IDataProvider>(),
				Substitute.For<ISettingsRepository>(),
				Substitute.For<IApplicationClientFactory>(),
				Substitute.For<IApplicationInstaller>()));
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver
			.When(resolver => resolver.Resolve<UninstallAppCommand>(Arg.Is<EnvironmentOptions>(options =>
				options.Environment == null &&
				options.Uri == "https://sandbox" &&
				options.Login == "Supervisor" &&
				options.Password == "Supervisor")))
			.Do(_ => throw new InvalidOperationException("resolved from current MCP call"));
		ApplicationDeleteTool tool = new(startupCommand, logger, commandResolver);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(new ApplicationDeleteArgs(
			EnvironmentName: null,
			AppName: "11111111-1111-1111-1111-111111111111",
			Uri: "https://sandbox",
			Login: "Supervisor",
			Password: "Supervisor"));

		// Assert
		response.Success.Should().BeFalse(
			because: "the resolver exception should be surfaced as a structured MCP failure");
		response.Error.Should().Contain("resolved from current MCP call",
			because: "the tool should resolve the uninstall command from the current MCP request target");
		startupApplicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
		commandResolver.Received(1).Resolve<UninstallAppCommand>(Arg.Is<EnvironmentOptions>(options =>
			options.Environment == null &&
			options.Uri == "https://sandbox" &&
			options.Login == "Supervisor" &&
			options.Password == "Supervisor"));
	}

	[Test]
	[Category("Unit")]
	[Description("Returns readable diagnostics when delete-app cannot resolve a target environment or explicit URI.")]
	public void ApplicationDelete_Should_Return_Readable_Error_When_Target_Resolution_Fails() {
		// Arrange
		UninstallAppCommand startupCommand = new(
			Substitute.For<IApplicationClient>(),
			new EnvironmentSettings(),
			Substitute.For<IDataProvider>(),
			new ApplicationManager(
				Substitute.For<IWorkingDirectoriesProvider>(),
				Substitute.For<IDataProvider>(),
				Substitute.For<ISettingsRepository>(),
				Substitute.For<IApplicationClientFactory>(),
				Substitute.For<IApplicationInstaller>()));
		ILogger logger = Substitute.For<ILogger>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver
			.When(resolver => resolver.Resolve<UninstallAppCommand>(Arg.Any<EnvironmentOptions>()))
			.Do(_ => throw new InvalidOperationException(
				"Either a configured environment name or an explicit URI is required for MCP command execution. Prefer a registered environment name; use explicit URI credentials only as a bootstrap or emergency fallback."));
		ApplicationDeleteTool tool = new(startupCommand, logger, commandResolver);

		// Act
		ApplicationDeleteResponse response = tool.DeleteApplication(new ApplicationDeleteArgs(
			EnvironmentName: null,
			AppName: "11111111-1111-1111-1111-111111111111",
			Uri: null,
			Login: null,
			Password: null));

		// Assert
		response.Success.Should().BeFalse(
			because: "delete-app should return a structured failure when no execution target can be resolved");
		response.Error.Should().Contain("Either a configured environment name or an explicit URI is required for MCP command execution. Prefer a registered environment name; use explicit URI credentials only as a bootstrap or emergency fallback.",
			because: "the error payload should preserve the human-readable resolver diagnostics");
		response.Error.Should().NotContain("ErrorMessage",
			because: "the error payload should contain the log text instead of the log message type name");
	}

	[Test]
	[Category("Unit")]
	[Description("Marks app-name as the only required MCP field for delete-app while keeping environment and credentials optional.")]
	public void ApplicationDeleteArgs_Should_Require_Only_AppName() {
		// Arrange
		Type argsType = typeof(ApplicationDeleteArgs);
		string[] requiredProperties = [
			nameof(ApplicationDeleteArgs.AppName)
		];
		string[] optionalProperties = [
			nameof(ApplicationDeleteArgs.EnvironmentName),
			nameof(ApplicationDeleteArgs.Uri),
			nameof(ApplicationDeleteArgs.Login),
			nameof(ApplicationDeleteArgs.Password)
		];

		// Act
		string[] propertiesWithoutRequired = requiredProperties
			.Where(propertyName => argsType.GetProperty(propertyName)!
				.GetCustomAttributes(typeof(RequiredAttribute), false)
				.Length == 0)
			.ToArray();
		string[] propertiesStillRequired = optionalProperties
			.Where(propertyName => argsType.GetProperty(propertyName)!
				.GetCustomAttributes(typeof(RequiredAttribute), false)
				.Length > 0)
			.ToArray();

		// Assert
		propertiesWithoutRequired.Should().BeEmpty(
			because: "delete-app should keep app-name required in the MCP contract");
		propertiesStillRequired.Should().BeEmpty(
			because: "environment-name and direct connection arguments should remain optional in the MCP contract");
	}

	[Test]
	[Category("Unit")]
	[Description("Prompt guidance for application MCP tools references the production tool names and the normalized kebab-case arguments.")]
	public void ApplicationPrompts_Should_Mention_Tool_Names_And_Kebab_Case_Arguments() {
		// Arrange

		// Act
		string listPrompt = ApplicationPrompt.ApplicationGetList(environmentName: "sandbox");
		string infoPrompt = ApplicationPrompt.ApplicationGetInfo(
			environmentName: "sandbox",
			id: "7f2d7f13-58d7-47d3-b410-03d432558db3",
			code: null);
		string createPrompt = ApplicationPrompt.ApplicationCreate(
			environmentName: "sandbox",
			name: "Codex App",
			code: "UsrCodexApp",
			templateCode: "AppFreedomUI",
			iconBackground: "#0058EF",
			description: null,
			iconId: "11111111-1111-1111-1111-111111111111",
			clientTypeId: "22222222-2222-2222-2222-222222222222",
			optionalTemplateDataJson: "{\"entitySchemaName\":\"UsrCodexEntity\"}");
		string sectionCreatePrompt = ApplicationPrompt.ApplicationSectionCreate(
			environmentName: "sandbox",
			applicationCode: "UsrOrdersApp",
			caption: "Orders",
			description: "Order workspace",
			entitySchemaName: "UsrOrder",
			withMobilePages: true);
		string sectionUpdatePrompt = ApplicationPrompt.ApplicationSectionUpdate(
			environmentName: "sandbox",
			applicationCode: "UsrOrdersApp",
			sectionCode: "UsrOrders",
			caption: "Orders",
			description: "Order workspace",
			iconId: "11111111-1111-1111-1111-111111111111",
			iconBackground: "#A6DE00");

		// Assert
		listPrompt.Should().Contain(ApplicationGetListTool.ApplicationGetListToolName,
			because: "the list prompt should reference the exact production tool name");
		listPrompt.Should().Contain(ToolContractGetTool.ToolName,
			because: "the list prompt should bootstrap the workflow from the authoritative MCP contract before the first application call");
		listPrompt.Should().Contain("`environment-name`",
			because: "the list prompt should keep the normalized environment argument visible");
		listPrompt.Should().Contain("call `reg-web-app` first",
			because: "the list prompt should guide callers toward registering an environment before normal MCP work");
		listPrompt.Should().Contain("emergency recovery flow",
			because: "the list prompt should keep direct connection args in an emergency-only role");
		listPrompt.Should().Contain("Wrap tool arguments under the top-level `args` JSON object",
			because: "the list prompt should explicitly publish the wrapped request shape required by the clio MCP tool schema");
		listPrompt.Should().Contain("places `environment-name` inside the required `args` object",
			because: "the list prompt should call out that environment-name must live inside the wrapped args object");
		listPrompt.Should().NotContain("`app-id`",
			because: "the list prompt should no longer advertise application filters");
		listPrompt.Should().NotContain("`app-code`",
			because: "the list prompt should no longer advertise application filters");
		listPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the list prompt should point existing-app flows to the dedicated guidance tool");
		listPrompt.Should().Contain(ApplicationGetInfoTool.ApplicationGetInfoToolName,
			because: "the list prompt should direct callers to the canonical follow-up application inspection step");
		infoPrompt.Should().Contain(ApplicationGetInfoTool.ApplicationGetInfoToolName,
			because: "the info prompt should reference the exact production tool name");
		infoPrompt.Should().Contain(ToolContractGetTool.ToolName,
			because: "the info prompt should explain how callers bootstrap the workflow when inspection is their first application call");
		infoPrompt.Should().Contain("`environment-name`",
			because: "the info prompt should keep the normalized environment argument visible");
		infoPrompt.Should().Contain("exactly one identifier",
			because: "the info prompt should require the core-aligned identifier rule");
		infoPrompt.Should().Contain("`id`",
			because: "the info prompt should document the canonical installed-application id selector");
		infoPrompt.Should().Contain("`code`",
			because: "the info prompt should document the canonical installed-application code selector");
		infoPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the info prompt should point callers to the dedicated guidance tool for discover and inspect flows");
		createPrompt.Should().Contain(ApplicationCreateTool.ApplicationCreateToolName,
			because: "the create prompt should reference the exact production tool name");
		createPrompt.Should().Contain(ToolContractGetTool.ToolName,
			because: "the create prompt should bootstrap app-modeling workflows from the authoritative MCP contract");
		createPrompt.Should().Contain("Provide `name`, `code`, and `template-code`",
			because: "the create prompt should explain the required input contract");
		createPrompt.Should().Contain("Wrap those fields inside the top-level `args` JSON object",
			because: "the create prompt should explicitly publish the wrapped request shape required by the clio MCP tool schema");
		createPrompt.Should().Contain("`optional-template-data-json`",
			because: "the create prompt should mention the JSON string template-data field");
		createPrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the create prompt should point callers to the MCP-owned modeling guidance through the guidance tool");
		createPrompt.Should().Contain("internal Data Forge enrichment step",
			because: "the create prompt should teach callers that create-app already runs the canonical Data Forge enrichment stage");
		createPrompt.Should().Contain("Do not add a separate mandatory Data Forge preflight",
			because: "the create prompt should prevent orchestration layers from duplicating required Data Forge logic outside create-app");
		createPrompt.Should().Contain("canonical main entity",
			because: "the create prompt should explain how callers should treat the template-created primary entity");
		createPrompt.Should().Contain("scalar app-shell tool",
			because: "the create prompt should state that create-app keeps app shell fields as plain strings");
		createPrompt.Should().Contain("Do not send `title-localizations`",
			because: "the create prompt should prevent callers from mixing create-app with entity-schema localization maps");
		createPrompt.Should().Contain("Known values include `AppFreedomUI`",
			because: "the create prompt should steer callers toward technical template names instead of display labels");
		createPrompt.Should().Contain("Pass `client-type-id` only when a non-default Creatio client type is required.",
			because: "the create prompt signature should stay in parity with the executable create-app contract");
		createPrompt.Should().Contain("follow-up entity-schema tools",
			because: "the create prompt should direct callers to schema tools when localized captions are needed");
		createPrompt.Should().Contain("`with-mobile-pages`",
			because: "the create prompt should keep the mobile-page toggle visible for create-app");
		createPrompt.Should().Contain("web-only",
			because: "the create prompt should tell the agent to proactively disable mobile pages for web-only plans");
		sectionCreatePrompt.Should().Contain(ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
			because: "the section-create prompt should reference the exact production tool name");
		sectionCreatePrompt.Should().Contain(ToolContractGetTool.ToolName,
			because: "the section-create prompt should bootstrap existing-app mutation workflows from the authoritative MCP contract");
		sectionCreatePrompt.Should().Contain("`application-code`",
			because: "the section-create prompt should document the canonical code selector");
		sectionCreatePrompt.Should().Contain("Provide `caption` as a plain scalar string",
			because: "the section-create prompt should explain the scalar field shape explicitly");
		sectionCreatePrompt.Should().Contain("`with-mobile-pages`",
			because: "the section-create prompt should keep the mobile-page toggle visible");
		sectionCreatePrompt.Should().Contain("defaults to `true`",
			because: "the section-create prompt should document the mobile-enabled default explicitly");
		sectionCreatePrompt.Should().Contain("`entity-schema-name` is provided",
			because: "the section-create prompt should explain that the entity field alone triggers entity reuse");
		sectionCreatePrompt.Should().Contain("Do not send `title-localizations`",
			because: "the section-create prompt should reject localization maps on the scalar section tool");
		sectionCreatePrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the section-create prompt should point callers to the existing-app maintenance guide through the guidance tool");
		sectionCreatePrompt.Should().Contain(ApplicationGetInfoTool.ApplicationGetInfoToolName,
			because: "the section-create prompt should point callers to the canonical inspect and verify step");
		sectionUpdatePrompt.Should().Contain(ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName,
			because: "the section-update prompt should reference the exact production tool name");
		sectionUpdatePrompt.Should().Contain(ToolContractGetTool.ToolName,
			because: "the section-update prompt should bootstrap existing-app mutation workflows from the authoritative MCP contract");
		sectionUpdatePrompt.Should().Contain("`application-code`",
			because: "the section-update prompt should document the canonical app selector");
		sectionUpdatePrompt.Should().Contain("`section-code`",
			because: "the section-update prompt should document the canonical section selector");
		sectionUpdatePrompt.Should().Contain("partial update fields",
			because: "the section-update prompt should explain that omitted fields remain unchanged");
		sectionUpdatePrompt.Should().Contain("plain-text `caption`",
			because: "the section-update prompt should explain how callers fix broken JSON-style headings");
		sectionUpdatePrompt.Should().Contain("Do not send `title-localizations`",
			because: "the section-update prompt should reject localization maps on the scalar update tool");
		sectionUpdatePrompt.Should().Contain(GuidanceGetTool.ToolName,
			because: "the section-update prompt should point callers to the existing-app maintenance guide through the guidance tool");
		sectionUpdatePrompt.Should().Contain(ApplicationGetInfoTool.ApplicationGetInfoToolName,
			because: "the section-update prompt should point callers to the canonical inspect step");
	}

	[Test]
	[Category("Unit")]
	[Description("Uses AppFreedomUI as default when template-code is null or empty.")]
	public async Task ApplicationCreate_Should_Use_Default_Template_When_TemplateCode_Is_Empty() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(
				Arg.Is<EnvironmentOptions>(options => options.Environment == "sandbox"))
			.Returns(resolvedSettings);
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);
		applicationCreateService.CreateApplication(Arg.Any<EnvironmentSettings>(), Arg.Any<ApplicationCreateRequest>(), Arg.Any<Action<string>>())
			.Returns(new ApplicationInfoResult(
				PackageUId: Guid.NewGuid().ToString(),
				PackageName: "UsrCodexApp",
				Entities: Array.Empty<ApplicationEntityInfoResult>(),
				ApplicationId: Guid.NewGuid().ToString()));
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), Arg.Any<CancellationToken>())
			.Returns(new ApplicationDataForgeResult(
				Used: false, Health: null, Status: null, Coverage: null,
				Warnings: Array.Empty<string>(), ContextSummary: null));

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			Description: null,
			TemplateCode: string.Empty,
			IconId: null,
			IconBackground: "#0058EF",
			ClientTypeId: null,
			OptionalTemplateDataJson: null));

		// Assert
		result.Success.Should().BeTrue(
			because: "empty template-code should fall back to AppFreedomUI and succeed");
		applicationCreateService.Received(1).CreateApplication(
			resolvedSettings,
			Arg.Is<ApplicationCreateRequest>(r => r.TemplateCode == "AppFreedomUI"),
			Arg.Any<Action<string>>());
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts a missing icon-background and forwards the request to the service, which assigns a random palette color.")]
	public async Task ApplicationCreate_Should_Accept_Missing_IconBackground_And_Forward_To_Service() {
		// Arrange
		IApplicationCreateService applicationCreateService = Substitute.For<IApplicationCreateService>();
		IApplicationCreateEnrichmentService enrichmentService = Substitute.For<IApplicationCreateEnrichmentService>();
		applicationCreateService.CreateApplication(Arg.Any<EnvironmentSettings>(), Arg.Any<ApplicationCreateRequest>(), Arg.Any<Action<string>>())
			.Returns(new ApplicationInfoResult("pkg-uid", "PrimaryPkg", []));
		enrichmentService.Enrich(Arg.Any<ApplicationCreateArgs>(), Arg.Any<ApplicationOptionalTemplateData?>(), Arg.Any<CancellationToken>())
			.Returns(new ApplicationDataForgeResult(Used: false, Health: null, Status: null, Coverage: null,
				Warnings: Array.Empty<string>(), ContextSummary: null));
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.PassCreatedAppThroughColumnCopying();
		ApplicationCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationCreateService, enrichmentService);

		// Act
		ApplicationContextResponse result = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox",
			Name: "Codex App",
			Code: "UsrCodexApp",
			IconBackground: null));

		// Assert
		result.Success.Should().BeTrue(
			because: "omitting icon-background is valid — the service assigns a random Freedom UI palette color");
		applicationCreateService.ReceivedWithAnyArgs()
			.CreateApplication(default(EnvironmentSettings)!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("SectionIconPalette.Colors contains exactly the 16 swatches the Creatio backend accepts for SysModule.IconBackground")]
	public void SectionIconPalette_Should_Expose_Exactly_16_Allowed_Colors() {
		Clio.Command.McpServer.Tools.SectionIconPalette.Colors.Should().HaveCount(16,
			because: "Creatio renders exactly 16 swatches in the designer and the DataBinding enum has 16 values");
		foreach (string color in Clio.Command.McpServer.Tools.SectionIconPalette.Colors) {
			color.Should().MatchRegex(@"^#[0-9A-F]{6}$",
				because: "every palette entry must be an uppercase #RRGGBB hex literal so value round-tripping stays stable");
			Clio.Command.McpServer.Tools.SectionIconPalette.IsAllowed(color).Should().BeTrue(
				because: "the palette entry itself must pass the public validator");
			Clio.Command.McpServer.Tools.SectionIconPalette.IsAllowed(color.ToLowerInvariant()).Should().BeTrue(
				because: "lookup must be case-insensitive so AI callers passing lowercase hex still pass");
		}
		Clio.Command.McpServer.Tools.SectionIconPalette.IsAllowed("#123456").Should().BeFalse(
			because: "arbitrary colors outside the 16 swatches must be rejected to prevent backend failures");
	}

	[Test]
	[Category("Unit")]
	[Description("SectionIconPalette.ResolveAsync throws ArgumentException listing allowed colors when the client does not support elicitation and the caller passed an invalid value")]
	public async System.Threading.Tasks.Task SectionIconPalette_Should_Throw_With_Palette_List_When_Client_Cannot_Elicit() {
		Func<System.Threading.Tasks.Task> act = () => Clio.Command.McpServer.Tools.SectionIconPalette.ResolveAsync(
			server: null,
			requestedColor: "#999999",
			sectionLabel: "Orders",
			cancellationToken: System.Threading.CancellationToken.None);

		ArgumentException thrown = (await act.Should().ThrowAsync<ArgumentException>(
			because: "without an elicitation-capable client the tool must fail fast with a machine-readable error")).Which;
		thrown.Message.Should().Contain("not a recognised color",
			because: "the error must name the rejected value and the rule that was broken");
		thrown.Message.Should().Contain("#A6DE00",
			because: "the error must include the full palette so AI callers can retry with a valid color");
		thrown.Message.Should().Contain("#00BFA5");
		thrown.Message.Should().Contain("color name",
			because: "the error must tell callers they can also pass named colors not only hex");
	}

	[Test]
	[Category("Unit")]
	[Description("SectionIconPalette.TryNormalize maps English, Ukrainian, and Russian color names to canonical palette hex")]
	public void SectionIconPalette_Should_Resolve_Named_Colors_To_Hex() {
		var cases = new (string Input, string ExpectedHex)[] {
			("red", "#FF4013"),
			("червоний", "#FF4013"),
			("красный", "#FF4013"),
			("blue", "#0058EF"),
			("синій", "#0058EF"),
			("синий", "#0058EF"),
			("green", "#20A959"),
			("зелений", "#20A959"),
			("mint", "#00BFA5"),
			("м'ятний", "#00BFA5"),
			("#a6de00", "#A6DE00"),
			("#A6DE00", "#A6DE00")
		};
		foreach ((string input, string expected) in cases) {
			Clio.Command.McpServer.Tools.SectionIconPalette.TryNormalize(input, out string normalized).Should().BeTrue(
				because: $"'{input}' must resolve to a palette hex");
			normalized.Should().Be(expected,
				because: $"'{input}' is canonically {expected}");
		}
		Clio.Command.McpServer.Tools.SectionIconPalette.TryNormalize("banana", out _).Should().BeFalse(
			because: "unrecognised free-form names must not smuggle invalid colors into SaveSchema");
	}

	[Test]
	[Category("Unit")]
	[Description("Invokes list-app-sections through the full MCP heartbeat-enabled signature (the server and request context the SDK injects) and verifies the progress wrapper is transparent: the backend service is called exactly once and the structured success envelope is returned unchanged.")]
	public async Task ApplicationSectionGetList_ShouldReturnStructuredResult_AndCallServiceOnce_WhenInvokedThroughHeartbeatContract() {
		// Arrange
		IApplicationSectionGetListService applicationSectionGetListService = Substitute.For<IApplicationSectionGetListService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		applicationSectionGetListService.GetSections(resolvedSettings, Arg.Any<ApplicationSectionGetListRequest>())
			.Returns(new ApplicationSectionGetListResult(
				"pkg-uid",
				"UsrOrdersApp",
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				[
					new ApplicationSectionInfoResult(
						"section-id", "UsrOrders", "Orders", "Order workspace", "UsrOrder",
						"pkg-uid", "section-schema-uid", "icon-id", "#A6DE00", null)
				]));
		ApplicationSectionGetListTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionGetListService);

		// Act — full signature: a null server means no progress token, so the heartbeat runs the work inline.
		ApplicationSectionListContextResponse result = await tool.ApplicationSectionGetList(
			new ApplicationSectionGetListArgs(ApplicationCode: "UsrOrdersApp", EnvironmentName: "sandbox"),
			server: null,
			requestContext: null,
			cancellationToken: default);

		// Assert
		applicationSectionGetListService.Received(1).GetSections(
			resolvedSettings,
			Arg.Is<ApplicationSectionGetListRequest>(request => request.ApplicationCode == "UsrOrdersApp"));
		result.Success.Should().BeTrue(
			because: "the heartbeat wrapper must be transparent and must not alter a successful section-list response");
		result.Sections.Should().ContainSingle(
			because: "the wrapper must surface the backend section collection unchanged");
		result.Error.Should().BeNull(
			because: "wrapping the call in a heartbeat must not introduce an error payload on success");
	}

	[Test]
	[Category("Unit")]
	[Description("Invokes create-app-section through the full MCP heartbeat-enabled signature and verifies the progress wrapper is transparent: the backend service is called exactly once and the structured section readback is returned unchanged.")]
	public async Task ApplicationSectionCreate_ShouldReturnStructuredResult_AndCallServiceOnce_WhenInvokedThroughHeartbeatContract() {
		// Arrange
		IApplicationSectionCreateService applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings resolvedSettings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(resolvedSettings);
		applicationSectionCreateService.CreateSection(resolvedSettings, Arg.Any<ApplicationSectionCreateRequest>(), Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>(), Arg.Any<Action<string>>())
			.Returns(new ApplicationSectionCreateResult(
				"pkg-uid",
				"UsrOrdersApp",
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				new ApplicationSectionInfoResult(
					"section-id", "UsrOrders", "Orders", "Order workspace", "UsrOrder",
					"pkg-uid", "section-schema-uid", "icon-id", "#A6DE00", null),
				new ApplicationEntityInfoResult("entity-uid", "UsrOrder", "Order", []),
				[
					new PageListItem {
						SchemaName = "UsrOrders_FormPage",
						UId = "page-uid",
						PackageName = "UsrOrdersApp",
						ParentSchemaName = "BasePage"
					}
				]));
		ApplicationSectionCreateTool tool = new(
			Substitute.For<ILogger>(), commandResolver, applicationSectionCreateService);

		// Act — full signature: a null server means no progress token, so the heartbeat runs the work inline.
		ApplicationSectionContextResponse result = await tool.ApplicationSectionCreate(
			new ApplicationSectionCreateArgs(
				ApplicationCode: "UsrOrdersApp",
				Caption: "Orders",
				EnvironmentName: "sandbox"),
			server: null,
			requestContext: null,
			cancellationToken: default);

		// Assert
		applicationSectionCreateService.Received(1).CreateSection(
			resolvedSettings,
			Arg.Is<ApplicationSectionCreateRequest>(request => request.ApplicationCode == "UsrOrdersApp"),
			ApplicationSectionCreateTool.BackgroundInsertTimeoutMs,
			ApplicationSectionCreateTool.BackgroundReadbackTimeoutMs,
			true,
			Arg.Any<Action<string>>());
		result.Success.Should().BeTrue(
			because: "the heartbeat wrapper must be transparent and must not alter a successful section-create response");
		result.Section!.Code.Should().Be("UsrOrders",
			because: "the wrapper must surface the created section readback unchanged");
	}

}
