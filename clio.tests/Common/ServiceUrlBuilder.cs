using System;
using System.Collections.Generic;
using Clio.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common;

[Author("Kirill Krylov", "k.krylov@creatio.com")]
[Category("Unit")]
[TestFixture]
[Property("Module", "Common")]
internal class ServiceUrlBuilderCommandTests
{

	#region Properties: Public

	public static IEnumerable<TestCaseData> TestCases {
		get {
			yield return new TestCaseData(false, "http://localhost", "somepath1", "http://localhost/0/somepath1");
			yield return new TestCaseData(true, "http://localhost", "somepath1", "http://localhost/somepath1");

			yield return new TestCaseData(false, "http://localhost/", "somepath1", "http://localhost/0/somepath1");
			yield return new TestCaseData(true, "http://localhost/", "somepath1", "http://localhost/somepath1");

			yield return new TestCaseData(false, "http://localhost:81", "somepath1", "http://localhost:81/0/somepath1");
			yield return new TestCaseData(true, "http://localhost:81", "somepath1", "http://localhost:81/somepath1");

			yield return new TestCaseData(false, "http://localhost:81/sub", "somepath1",
				"http://localhost:81/sub/0/somepath1");
			yield return new TestCaseData(true, "http://localhost:81/sub", "somepath1",
				"http://localhost:81/sub/somepath1");

			// cliogate HTTP readiness probe route (ENG-92146): WaitForCliogateHttpHandlersAsync composes the
			// probe URL through ServiceUrlBuilder, so the /0 net-framework alias must be applied to this route
			// the same way as any other — this is what replaces the probe's removed bespoke /0 test.
			yield return new TestCaseData(false, "https://localhost", "rest/CreatioApiGateway/GetApiVersion",
				"https://localhost/0/rest/CreatioApiGateway/GetApiVersion");
			yield return new TestCaseData(true, "https://localhost", "rest/CreatioApiGateway/GetApiVersion",
				"https://localhost/rest/CreatioApiGateway/GetApiVersion");

			yield return new TestCaseData(false, "https://localhost", "somepath1", "https://localhost/0/somepath1");
			yield return new TestCaseData(true, "https://localhost", "somepath1", "https://localhost/somepath1");

			yield return new TestCaseData(false, "https://localhost/", "somepath1", "https://localhost/0/somepath1");
			yield return new TestCaseData(true, "https://localhost/", "somepath1", "https://localhost/somepath1");

			yield return new TestCaseData(false, "https://localhost:81", "somepath1",
				"https://localhost:81/0/somepath1");
			yield return new TestCaseData(true, "https://localhost:81", "somepath1", "https://localhost:81/somepath1");

			yield return new TestCaseData(false, "https://localhost:81/sub", "somepath1",
				"https://localhost:81/sub/0/somepath1");
			yield return new TestCaseData(true, "https://localhost:81/sub", "somepath1",
				"https://localhost:81/sub/somepath1");
		}
	}

	public static IEnumerable<TestCaseDataWithEnvSetting> TestCasesWithEnvSettings {
		get {
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"}, "http://localhost/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost"}, "http://localhost/somepath1");

			
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"}, "http://localhost/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost"}, "http://localhost/somepath1");

			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost/"}, "http://localhost/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost/"}, "http://localhost/somepath1");
			
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost/"}, "http://localhost/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost/"}, "http://localhost/somepath1");
			
			
			

			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost:81/"},
				"http://localhost:81/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost:81/"},
				"http://localhost:81/somepath1");
			
			
			
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost:81/"},
				"http://localhost:81/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost:81/"},
				"http://localhost:81/somepath1");
			
			

			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost:81/sub"},
				"http://localhost:81/sub/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost:81/sub"},
				"http://localhost:81/sub/somepath1");
			
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost:81/sub"},
				"http://localhost:81/sub/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost:81/sub"},
				"http://localhost:81/sub/somepath1");
			
			
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost:81/sub/"},
				"http://localhost:81/sub/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("/somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost:81/sub/"},
				"http://localhost:81/sub/somepath1");
			
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "https://localhost"},
				"https://localhost/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "https://localhost"}, "https://localhost/somepath1");

			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "https://localhost/"},
				"https://localhost/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "https://localhost/"}, "https://localhost/somepath1");

			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "https://localhost:81/"},
				"https://localhost:81/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "https://localhost:81/"},
				"https://localhost:81/somepath1");

			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost:81/sub"},
				"http://localhost:81/sub/0/somepath1");
			yield return new TestCaseDataWithEnvSetting("somepath1",
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost:81/sub"},
				"http://localhost:81/sub/somepath1");
		}
	}

	public static IEnumerable<TestCaseDataWithEnvSettingAndKnownRoutes> TestCasesWithEnvSettingsAndKnownRoutes {
		get {
			yield return new TestCaseDataWithEnvSettingAndKnownRoutes(
				ServiceUrlBuilder.KnownRoute.SequenceParticipantBulkAdd,
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"},
				"http://localhost/0/rest/SequenceParticipantBulkAddService/AddByFilter");
			yield return new TestCaseDataWithEnvSettingAndKnownRoutes(
				ServiceUrlBuilder.KnownRoute.SequenceParticipantBulkAdd,
				new EnvironmentSettings {IsNetCore = true, Uri = "http://localhost"},
				"http://localhost/rest/SequenceParticipantBulkAddService/AddByFilter");
			yield return new TestCaseDataWithEnvSettingAndKnownRoutes(
				ServiceUrlBuilder.KnownRoute.RestoreFromPackageBackup,
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"},
				"http://localhost/0/ServiceModel/PackageInstallerService.svc/RestoreFromPackageBackup");
			yield return new TestCaseDataWithEnvSettingAndKnownRoutes(
				ServiceUrlBuilder.KnownRoute.EntitySchemaManagerRequest,
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"},
				"http://localhost/0/DataService/json/SyncReply/EntitySchemaManagerRequest");
			yield return new TestCaseDataWithEnvSettingAndKnownRoutes(
				ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest,
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"},
				"http://localhost/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
			yield return new TestCaseDataWithEnvSettingAndKnownRoutes(
				ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignItem,
				new EnvironmentSettings {IsNetCore = false, Uri = "http://localhost"},
				"http://localhost/0/ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem");
		}
	}

	public static IEnumerable<TestCaseDataWithKnownRoutes> TestCasesWithKnownRoute {
		get {
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetSqlScriptSchema, "https://localhost/0/ServiceModel/SqlScriptSchemaDesignerService.svc/GetSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetSqlScriptSchema, "https://localhost/ServiceModel/SqlScriptSchemaDesignerService.svc/GetSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.SaveSqlScriptSchema, "https://localhost/0/ServiceModel/SqlScriptSchemaDesignerService.svc/SaveSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.SaveSqlScriptSchema, "https://localhost/ServiceModel/SqlScriptSchemaDesignerService.svc/SaveSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.InstallSqlScripts, "https://localhost/0/ServiceModel/WorkspaceExplorerService.svc/InstallSqlScripts");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.InstallSqlScripts, "https://localhost/ServiceModel/WorkspaceExplorerService.svc/InstallSqlScripts");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetSystemEnvironmentInfo, "https://localhost/0/ServiceModel/ApplicationInfoService.svc/GetSystemEnvironmentInfo");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetSystemEnvironmentInfo, "https://localhost/ServiceModel/ApplicationInfoService.svc/GetSystemEnvironmentInfo");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CompileProcess, "https://localhost/0/rest/ProcessDesignService/CompileProcess");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CompileProcess, "https://localhost/rest/ProcessDesignService/CompileProcess");
			// ENG-101880: run-process launches the named version through the version-pinned route.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.RunSpecifiedProcessVersion, "https://localhost/0/ServiceModel/ProcessEngineService.svc/RunSpecifiedProcessVersion");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.RunSpecifiedProcessVersion, "https://localhost/ServiceModel/ProcessEngineService.svc/RunSpecifiedProcessVersion");
			// ENG-103024: run-process cleanup cancels a parked run before deleting what it created.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CancelProcessExecution, "https://localhost/0/ServiceModel/ProcessEngineService.svc/CancelExecution");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CancelProcessExecution, "https://localhost/ServiceModel/ProcessEngineService.svc/CancelExecution");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.EnableProcess, "https://localhost/0/ServiceModel/ProcessEngineService.svc/EnableProcess");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.EnableProcess, "https://localhost/ServiceModel/ProcessEngineService.svc/EnableProcess");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.DisableProcess, "https://localhost/0/ServiceModel/ProcessEngineService.svc/DisableProcess");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.DisableProcess, "https://localhost/ServiceModel/ProcessEngineService.svc/DisableProcess");
			// ENG-101678: get/update-entity-connections read the effective Connections list of an object.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetEntityConnections, "https://localhost/0/rest/EntityConnectionsService/GetConnections");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetEntityConnections, "https://localhost/rest/EntityConnectionsService/GetConnections");
			// The printable template services: WordReporting designer upload/download and the CrtNUI report service.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.UploadPrintableTemplate, "https://localhost/0/rest/WordReportingDesignService/UploadReportTemplate");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.UploadPrintableTemplate, "https://localhost/rest/WordReportingDesignService/UploadReportTemplate");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.DownloadPrintableTemplate, "https://localhost/0/rest/WordReportingDesignService/DownloadReportTemplate");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.DownloadPrintableTemplate, "https://localhost/rest/WordReportingDesignService/DownloadReportTemplate");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CreatePrintableReport, "https://localhost/0/rest/ReportService/CreateReport");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CreatePrintableReport, "https://localhost/rest/ReportService/CreateReport");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetPrintableReportFile, "https://localhost/0/rest/ReportService/GetReportFile");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetPrintableReportFile, "https://localhost/rest/ReportService/GetReportFile");
			// ENG-108502: the sys-setting definition write.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.UpdateSysSettingDefinition, "https://localhost/0/DataService/json/SyncReply/UpdateSysSettingRequest");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.UpdateSysSettingDefinition, "https://localhost/DataService/json/SyncReply/UpdateSysSettingRequest");
			// ENG-108501: the sys-setting delete and the sys-settings cache clear.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.DeleteSysSetting, "https://localhost/0/DataService/json/SyncReply/DeleteSysSettingRequest");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.DeleteSysSetting, "https://localhost/DataService/json/SyncReply/DeleteSysSettingRequest");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.ClearSysSettingsCache, "https://localhost/0/DataService/json/SyncReply/ClearSysSettingsCacheRequest");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.ClearSysSettingsCache, "https://localhost/DataService/json/SyncReply/ClearSysSettingsCacheRequest");
			// ENG-110188: the Creatio.ai Sub-agent designer.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentCreateNewSchema, "https://localhost/0/ServiceModel/CopilotIntentSchemaDesignerService.svc/CreateNewSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentCreateNewSchema, "https://localhost/ServiceModel/CopilotIntentSchemaDesignerService.svc/CreateNewSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentGetSchema, "https://localhost/0/ServiceModel/CopilotIntentSchemaDesignerService.svc/GetSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentGetSchema, "https://localhost/ServiceModel/CopilotIntentSchemaDesignerService.svc/GetSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentSaveSchema, "https://localhost/0/ServiceModel/CopilotIntentSchemaDesignerService.svc/SaveSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentSaveSchema, "https://localhost/ServiceModel/CopilotIntentSchemaDesignerService.svc/SaveSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentGetActiveApiSchemas, "https://localhost/0/ServiceModel/CopilotIntentSchemaDesignerService.svc/GetActiveApiCopilotIntentSchemas");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CopilotIntentGetActiveApiSchemas, "https://localhost/ServiceModel/CopilotIntentSchemaDesignerService.svc/GetActiveApiCopilotIntentSchemas");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.BatchQuery, "https://localhost/0/DataService/json/SyncReply/BatchQuery");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.BatchQuery, "https://localhost/DataService/json/SyncReply/BatchQuery");
			// ENG-90576 (localize-page): page designer schema read/save and the post-save script-cache reset.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema, "https://localhost/0/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema, "https://localhost/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema, "https://localhost/0/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema, "https://localhost/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.ResetScriptCache, "https://localhost/0/rest/WorkplaceService/ResetScriptCache");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.ResetScriptCache, "https://localhost/rest/WorkplaceService/ResetScriptCache");
			// ENG-90576 story 4 (update-app-section caption-culture): section localization rows and the package binding re-save.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.SelectLocalizationQuery, "https://localhost/0/DataService/json/SyncReply/SelectLocalizationQuery");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.SelectLocalizationQuery, "https://localhost/DataService/json/SyncReply/SelectLocalizationQuery");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.UpdateLocalizationQuery, "https://localhost/0/DataService/json/SyncReply/UpdateLocalizationQuery");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.UpdateLocalizationQuery, "https://localhost/DataService/json/SyncReply/UpdateLocalizationQuery");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetSchemaDataDesignItem, "https://localhost/0/ServiceModel/SchemaDataDesignerService.svc/GetSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetSchemaDataDesignItem, "https://localhost/ServiceModel/SchemaDataDesignerService.svc/GetSchema");
			// Page designer schema creation and parent-schema hierarchy, formerly hardcoded in SchemaDesignerHelper and PageDesignerHierarchyClient.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CreateNewClientUnitDesignerSchema, "https://localhost/0/ServiceModel/ClientUnitSchemaDesignerService.svc/CreateNewSchema");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CreateNewClientUnitDesignerSchema, "https://localhost/ServiceModel/ClientUnitSchemaDesignerService.svc/CreateNewSchema");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerParentSchemas, "https://localhost/0/ServiceModel/ClientUnitSchemaDesignerService.svc/GetParentSchemas");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerParentSchemas, "https://localhost/ServiceModel/ClientUnitSchemaDesignerService.svc/GetParentSchemas");
			// Web service designer: read, save, name check and test call of a REST web service schema.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.ServiceSchemaRead, "https://localhost/0/DataService/json/SyncReply/ServiceSchemaRequest");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.ServiceSchemaRead, "https://localhost/DataService/json/SyncReply/ServiceSchemaRequest");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.ServiceSchemaSave, "https://localhost/0/DataService/json/SyncReply/ServiceDataContract");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.ServiceSchemaSave, "https://localhost/DataService/json/SyncReply/ServiceDataContract");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CheckUniqueSchemaName, "https://localhost/0/ServiceModel/EntitySchemaDesignerService.svc/CheckUniqueSchemaName");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CheckUniqueSchemaName, "https://localhost/ServiceModel/EntitySchemaDesignerService.svc/CheckUniqueSchemaName");
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.CallServiceSchemaMethod, "https://localhost/0/rest/CallServiceSchemaService/Execute");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.CallServiceSchemaMethod, "https://localhost/rest/CallServiceSchemaService/Execute");
			// read-wsdl: the platform's WSDL download (ServiceDesigner DownloadWsdlEndpoint), never a request clio sends itself.
			yield return new(false, "https://localhost", ServiceUrlBuilder.KnownRoute.DownloadWsdlSchemaFiles, "https://localhost/0/rest/DownloadWsdlEndpoint/GetXmlSchemaFilesContent");
			yield return new(true, "https://localhost", ServiceUrlBuilder.KnownRoute.DownloadWsdlSchemaFiles, "https://localhost/rest/DownloadWsdlEndpoint/GetXmlSchemaFilesContent");
			// Registered WITHOUT a leading slash, unlike the /rest/... entries, so both prefix shapes are
			// pinned here rather than left to CreateUrl's normalisation happening to be right.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.LastCompilationResult,
				"http://localhost/0/api/ConfigurationStatus/GetLastCompilationResult");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.LastCompilationResult,
				"http://localhost/api/ConfigurationStatus/GetLastCompilationResult");

			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetPackageProperties,
				"https://localhost/0/ServiceModel/PackageService.svc/GetPackageProperties");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetPackageProperties,
				"https://localhost/ServiceModel/PackageService.svc/GetPackageProperties");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.CreatePackage,
				"https://localhost/0/ServiceModel/PackageService.svc/CreatePackage");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.CreatePackage,
				"https://localhost/ServiceModel/PackageService.svc/CreatePackage");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.CreatePackageInApp,
				"https://localhost/0/ServiceModel/ApplicationPackagesService.svc/CreatePackageInApp");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.CreatePackageInApp,
				"https://localhost/ServiceModel/ApplicationPackagesService.svc/CreatePackageInApp");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetApplicationPackages,
				"https://localhost/0/ServiceModel/ApplicationPackagesService.svc/GetApplicationPackages");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetApplicationPackages,
				"https://localhost/ServiceModel/ApplicationPackagesService.svc/GetApplicationPackages");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignSchema,
				"https://localhost/0/ServiceModel/EntitySchemaDesignerService.svc/GetSchema");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignSchema,
				"https://localhost/ServiceModel/EntitySchemaDesignerService.svc/GetSchema");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetConfigurationData,
				"https://localhost/0/rest/ConfigurationDataService/GetData");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetConfigurationData,
				"https://localhost/rest/ConfigurationDataService/GetData");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetCurrentUserInfo,
				"https://localhost/0/ServiceModel/UserInfoService.svc/GetCurrentUserInfo");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.GetCurrentUserInfo,
				"https://localhost/ServiceModel/UserInfoService.svc/GetCurrentUserInfo");
			yield return new TestCaseDataWithKnownRoutes(false, "https://localhost",
				ServiceUrlBuilder.KnownRoute.DesignReady,
				"https://localhost/0/api/Probes/DesignReady");
			yield return new TestCaseDataWithKnownRoutes(true, "https://localhost",
				ServiceUrlBuilder.KnownRoute.DesignReady,
				"https://localhost/api/Probes/DesignReady");

			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.RestoreFromPackageBackup,
				"http://localhost/0/ServiceModel/PackageInstallerService.svc/RestoreFromPackageBackup");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.RestoreFromPackageBackup,
				"http://localhost/ServiceModel/PackageInstallerService.svc/RestoreFromPackageBackup");

			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost/",
				ServiceUrlBuilder.KnownRoute.RestoreFromPackageBackup,
				"http://localhost/0/ServiceModel/PackageInstallerService.svc/RestoreFromPackageBackup");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost/",
				ServiceUrlBuilder.KnownRoute.RestoreFromPackageBackup,
				"http://localhost/ServiceModel/PackageInstallerService.svc/RestoreFromPackageBackup");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.EntitySchemaManagerRequest,
				"http://localhost/0/DataService/json/SyncReply/EntitySchemaManagerRequest");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.EntitySchemaManagerRequest,
				"http://localhost/DataService/json/SyncReply/EntitySchemaManagerRequest");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest,
				"http://localhost/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest,
				"http://localhost/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignItem,
				"http://localhost/0/ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignItem,
				"http://localhost/ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.DashboardsMigratorPing,
				"http://localhost/0/rest/DashboardsMigratorPingService/Ping");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.DashboardsMigratorPing,
				"http://localhost/rest/DashboardsMigratorPingService/Ping");
			// Pinned because this one route decides install-process-builder's exit code. A typo in the path —
			// CreatioApiGatewayService instead of ProcessDesignService, or Pong for Ping — yields an IIS HTML
			// page, which the verifier correctly reads as "nothing is serving". So the command would return 1
			// on every healthy environment, and nothing else would notice: AllEnumsHaveRoutes only asserts the
			// route is non-blank, the verifier's own fixture stubs Build() to a literal so KnownRoutes is never
			// read, and the install E2E is deliberately stand-free.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ProcessBuilderPing,
				"http://localhost/0/rest/ProcessDesignService/Ping");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ProcessBuilderPing,
				"http://localhost/rest/ProcessDesignService/Ping");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ImageApiUpload,
				"http://localhost/0/ImageAPIService/upload");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ImageApiUpload,
				"http://localhost/ImageAPIService/upload");
			// ENG-104665: upload-file posts into a file entity through the platform file API.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.FileApiUploadFile,
				"http://localhost/0/rest/FileApiService/UploadFile");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.FileApiUploadFile,
				"http://localhost/rest/FileApiService/UploadFile");
			// ENG-105681: get-page-modal-size reads the runtime (merged) modal size of a page.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.GetAppearanceSettings,
				"http://localhost/0/ServiceModel/AppearanceSettingsService.svc/GetAppearanceSettings");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.GetAppearanceSettings,
				"http://localhost/ServiceModel/AppearanceSettingsService.svc/GetAppearanceSettings");
			// create-dynamic-case posts both of its passes here; a wrong path answers 404 and reads as a package
			// that predates the operation.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.BuildCase,
				"http://localhost/0/rest/ProcessDesignService/BuildCase");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.BuildCase,
				"http://localhost/rest/ProcessDesignService/BuildCase");
			// get-user-task-signature posts here.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.GetUserTaskSignature,
				"http://localhost/0/rest/ProcessDesignService/GetUserTaskSignature");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.GetUserTaskSignature,
				"http://localhost/rest/ProcessDesignService/GetUserTaskSignature");
			// describe-dynamic-case and modify-dynamic-case post here; a wrong path answers 404 and reads as a package
			// that predates the operations.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.DescribeCase,
				"http://localhost/0/rest/ProcessDesignService/DescribeCase");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.DescribeCase,
				"http://localhost/rest/ProcessDesignService/DescribeCase");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ModifyCase,
				"http://localhost/0/rest/ProcessDesignService/ModifyCase");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ModifyCase,
				"http://localhost/rest/ProcessDesignService/ModifyCase");
			// modify-dynamic-case-as-new-version and set-active-dynamic-case-version post here; a wrong path answers 404
			// and reads as a package that predates the operations.
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ModifyCaseAsNewVersion,
				"http://localhost/0/rest/ProcessDesignService/ModifyCaseAsNewVersion");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.ModifyCaseAsNewVersion,
				"http://localhost/rest/ProcessDesignService/ModifyCaseAsNewVersion");
			yield return new TestCaseDataWithKnownRoutes(false, "http://localhost",
				ServiceUrlBuilder.KnownRoute.SetActiveCaseVersion,
				"http://localhost/0/rest/ProcessDesignService/SetActiveCaseVersion");
			yield return new TestCaseDataWithKnownRoutes(true, "http://localhost",
				ServiceUrlBuilder.KnownRoute.SetActiveCaseVersion,
				"http://localhost/rest/ProcessDesignService/SetActiveCaseVersion");
		}
	}

	#endregion

	#region Methods: Public

	[TestCaseSource(nameof(TestCases))]
	public void Build_Returns_CorrectUrl(TestCaseData testCaseData){
		//Arrange
		EnvironmentSettings environmentSettingsMock = new() {
			Uri = testCaseData.Uri,
			IsNetCore = testCaseData.IsNetCore
		};
		ServiceUrlBuilder sut = new(environmentSettingsMock);

		//Act
		string actual = sut.Build(testCaseData.Route);

		//Assert
		actual.Should().Be(testCaseData.ExpectedUrl);
	}

	[TestCase("")]
	[TestCase("Fdgbzdf")]
	public void Build_Throws_When_Invalid_Url(string url){
		EnvironmentSettings environmentSettingsMock = new() {
			Uri = url
		};
		ServiceUrlBuilder sut = new(environmentSettingsMock);

		//Act
		Action act = () => sut.Build("");

		//Assert

		act.Should().Throw<ArgumentException>().WithMessage("Misconfigured Url, check settings and try again *");
	}

	[TestCaseSource(nameof(TestCasesWithEnvSettings))]
	public void BuildWithEnvs_Returns_CorrectUrl(TestCaseDataWithEnvSetting testCaseData){
		//Arrange
		EnvironmentSettings environmentSettingsMock = new() {
			Uri = testCaseData.EnvironmentSettings.Uri,
			IsNetCore = testCaseData.EnvironmentSettings.IsNetCore
		};
		ServiceUrlBuilder sut = new(new EnvironmentSettings());

		//Act

		string actual = sut.Build(testCaseData.Route, environmentSettingsMock);

		//Assert
		actual.Should().Be(testCaseData.ExpectedUrl);
	}

	[TestCaseSource(nameof(TestCasesWithEnvSettingsAndKnownRoutes))]
	[Description("Builds known routes against an explicitly supplied environment shape.")]
	public void BuildWithEnvsAndKnownRoute_Returns_CorrectUrl(TestCaseDataWithEnvSettingAndKnownRoutes testCaseData){
		//Arrange
		EnvironmentSettings environmentSettingsMock = new() {
			Uri = testCaseData.EnvironmentSettings.Uri,
			IsNetCore = testCaseData.EnvironmentSettings.IsNetCore
		};
		ServiceUrlBuilder sut = new(new EnvironmentSettings());

		//Act

		string actual = sut.Build(testCaseData.KnownRoute, environmentSettingsMock);

		//Assert
		actual.Should().Be(testCaseData.ExpectedUrl,
			because: "the explicit environment determines both route prefix and application origin");
	}

	[TestCaseSource(nameof(TestCasesWithKnownRoute))]
	[Description("Builds each known route against the builder's configured environment.")]
	public void BuildWithKnownRoute_Returns_CorrectUrl(TestCaseDataWithKnownRoutes testCaseData){
		//Arrange
		EnvironmentSettings environmentSettingsMock = new() {
			Uri = testCaseData.Uri,
			IsNetCore = testCaseData.IsNetCore
		};
		ServiceUrlBuilder sut = new(environmentSettingsMock);

		//Act
		string actual = sut.Build(testCaseData.KnownRoute);

		//Assert
		actual.Should().Be(testCaseData.ExpectedUrl,
			because: "known routes must preserve the runtime-specific workspace prefix");
	}

	
	[Test]
	[Description("The printable routes continue the KnownRoute sequence after GetEntitySchemaDesignSchema.")]
	public void PrintableRoutes_Should_Continue_The_Sequence() {
		// Arrange
		int last = (int)ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignSchema;

		// Act
		int[] printable = [
			(int)ServiceUrlBuilder.KnownRoute.UploadPrintableTemplate,
			(int)ServiceUrlBuilder.KnownRoute.DownloadPrintableTemplate,
			(int)ServiceUrlBuilder.KnownRoute.CreatePrintableReport,
			(int)ServiceUrlBuilder.KnownRoute.GetPrintableReportFile
		];

		// Assert
		printable.Should().Equal([last + 1, last + 2, last + 3, last + 4],
			because: "a new KnownRoute continues the numeric sequence and never reuses a value");
	}

	[Test]
	[Description("The sys-setting definition route continues the KnownRoute sequence after GetPrintableReportFile.")]
	public void UpdateSysSettingDefinitionRoute_Should_Continue_The_Sequence() {
		// Arrange
		int last = (int)ServiceUrlBuilder.KnownRoute.GetPrintableReportFile;

		// Act
		int actual = (int)ServiceUrlBuilder.KnownRoute.UpdateSysSettingDefinition;

		// Assert
		actual.Should().Be(last + 1,
			because: "a new KnownRoute continues the numeric sequence and never reuses a value");
	}

	[Test]
	[Description("The sys-setting delete and cache-clear routes continue the KnownRoute sequence after UpdateSysSettingDefinition.")]
	public void DeleteSysSettingRoutes_Should_Continue_The_Sequence() {
		// Arrange
		int last = (int)ServiceUrlBuilder.KnownRoute.UpdateSysSettingDefinition;

		// Act
		int delete = (int)ServiceUrlBuilder.KnownRoute.DeleteSysSetting;
		int clearCache = (int)ServiceUrlBuilder.KnownRoute.ClearSysSettingsCache;

		// Assert
		delete.Should().Be(last + 1,
			because: "a new KnownRoute continues the numeric sequence and never reuses a value");
		clearCache.Should().Be(last + 2,
			because: "the cache-clear route follows the delete route in the same sequence");
	}

	[Test]
	[Description("The four Sub-agent designer routes continue the KnownRoute sequence after ClearSysSettingsCache.")]
	public void CopilotIntentRoutes_Should_Continue_The_Sequence() {
		// Arrange
		int last = (int)ServiceUrlBuilder.KnownRoute.ClearSysSettingsCache;

		// Act
		int[] routes = [
			(int)ServiceUrlBuilder.KnownRoute.CopilotIntentCreateNewSchema,
			(int)ServiceUrlBuilder.KnownRoute.CopilotIntentGetSchema,
			(int)ServiceUrlBuilder.KnownRoute.CopilotIntentSaveSchema,
			(int)ServiceUrlBuilder.KnownRoute.CopilotIntentGetActiveApiSchemas
		];

		// Assert
		routes.Should().Equal([last + 1, last + 2, last + 3, last + 4],
			because: "a new KnownRoute continues the numeric sequence and never reuses a value");
	}

	[TestCase(false, "https://localhost/0/rest/WordReportingDesignService/DownloadReportTemplate/0a1b2c3d-0000-4000-8000-000000000001")]
	[TestCase(true, "https://localhost/rest/WordReportingDesignService/DownloadReportTemplate/0a1b2c3d-0000-4000-8000-000000000001")]
	[Description("The template download URL appends the parsed printable id to the base path for both runtimes.")]
	public void PrintableDownloadUrl_Should_Append_The_Id(bool isNetCore, string expected) {
		// Arrange
		ServiceUrlBuilder sut = new(new EnvironmentSettings { Uri = "https://localhost", IsNetCore = isNetCore });

		// Act
		string actual = PrintableServiceRoutes.BuildDownloadTemplateUrl(sut, " 0A1B2C3D-0000-4000-8000-000000000001 ");

		// Assert
		actual.Should().Be(expected, because: "the id is validated as a GUID and written in its canonical form");
	}

	[TestCase("not-a-guid")]
	[TestCase("00000000-0000-0000-0000-000000000000")]
	[TestCase("0a1b2c3d-0000-4000-8000-000000000001/../x")]
	[TestCase("")]
	[TestCase(null)]
	[Description("A printable id that is not a non-empty GUID is refused before any URL is built.")]
	public void PrintableUrls_Should_Refuse_A_Non_Guid_Id(string printableId) {
		// Arrange
		ServiceUrlBuilder sut = new(new EnvironmentSettings { Uri = "https://localhost" });

		// Act
		Action download = () => PrintableServiceRoutes.BuildDownloadTemplateUrl(sut, printableId);
		Action upload = () => PrintableServiceRoutes.BuildUploadTemplateUrl(sut, printableId, Guid.NewGuid(), "a.docx", 1);

		// Assert
		download.Should().Throw<ArgumentException>(because: "only a GUID may reach the download path")
			.WithMessage("*printable-id must be a GUID*");
		upload.Should().Throw<ArgumentException>(because: "only a GUID may reach the upload query");
	}

	[Test]
	[Description("The upload URL carries the printable designer's query shape with the file name escaped.")]
	public void PrintableUploadUrl_Should_Carry_The_Designer_Query() {
		// Arrange
		ServiceUrlBuilder sut = new(new EnvironmentSettings { Uri = "https://localhost", IsNetCore = true });
		Guid fileId = Guid.Parse("11111111-2222-4333-8444-555555555555");

		// Act
		string actual = PrintableServiceRoutes.BuildUploadTemplateUrl(sut, "0a1b2c3d-0000-4000-8000-000000000001",
			fileId, "Contact card & co.docx", 1234);

		// Assert
		actual.Should().Be("https://localhost/rest/WordReportingDesignService/UploadReportTemplate"
			+ "?reportId=0a1b2c3d-0000-4000-8000-000000000001&fileId=11111111-2222-4333-8444-555555555555"
			+ "&entitySchemaName=SysReportTemplate&columnName=File&parentColumnName=Id"
			+ "&parentColumnValue=11111111-2222-4333-8444-555555555555"
			+ "&mimeType=application%2Fvnd.openxmlformats-officedocument.wordprocessingml.document"
			+ "&maxFileSizeSysSettingsName=FileImportMaxFileSize"
			+ "&additionalParams=%7B%22ReportId%22%3A%220a1b2c3d-0000-4000-8000-000000000001%22%7D"
			+ "&fileName=Contact%20card%20%26%20co.docx"
			+ "&totalFileLength=1234",
			because: "the service reads the report id and the file-upload parameters from the query, and keys the temporary file row by the file id");
	}

	[Test]
	[Description("A report key of the expected shape is URL-escaped onto the report download path.")]
	public void PrintableReportUrl_Should_Accept_A_Report_Key() {
		// Arrange
		ServiceUrlBuilder sut = new(new EnvironmentSettings { Uri = "https://localhost" });

		// Act
		string actual = PrintableServiceRoutes.BuildGetReportFileUrl(sut,
			"ReportCacheKey_0a1b2c3d-0000-4000-8000-000000000001");

		// Assert
		actual.Should().Be(
			"https://localhost/0/rest/ReportService/GetReportFile/ReportCacheKey_0a1b2c3d-0000-4000-8000-000000000001",
			because: "a valid key is appended to the GetReportFile base path");
	}

	[TestCase("ReportCacheKey_not-a-guid")]
	[TestCase("ReportCacheKey_0a1b2c3d-0000-4000-8000-000000000001/../x")]
	[TestCase("OtherKey_0a1b2c3d-0000-4000-8000-000000000001")]
	[TestCase("<html>")]
	[TestCase("")]
	[TestCase(null)]
	[Description("A report key that is not ReportCacheKey_ plus a GUID is refused before the report URL is built.")]
	public void PrintableReportUrl_Should_Refuse_A_Malformed_Key(string reportKey) {
		// Arrange
		ServiceUrlBuilder sut = new(new EnvironmentSettings { Uri = "https://localhost" });

		// Act
		Action act = () => PrintableServiceRoutes.BuildGetReportFileUrl(sut, reportKey);

		// Assert
		act.Should().Throw<ArgumentException>(because: "only a key of the report service's shape may reach the URL");
	}

	[Test]
	public void AllEnumsHaveRoutes(){
		ServiceUrlBuilder sut = new (new EnvironmentSettings());
		foreach(ServiceUrlBuilder.KnownRoute route in Enum.GetValues<ServiceUrlBuilder.KnownRoute>()) {
			ServiceUrlBuilder.KnownRoutes[route].Should().NotBeNullOrWhiteSpace();
		}
	}
	
	#endregion

	public record TestCaseData(bool IsNetCore, string Uri, string Route, string ExpectedUrl);

	public record TestCaseDataWithKnownRoutes(bool IsNetCore, string Uri, ServiceUrlBuilder.KnownRoute KnownRoute,
		string ExpectedUrl);

	public record TestCaseDataWithEnvSetting(string Route, EnvironmentSettings EnvironmentSettings, string ExpectedUrl);

	public record TestCaseDataWithEnvSettingAndKnownRoutes(ServiceUrlBuilder.KnownRoute KnownRoute,
		EnvironmentSettings EnvironmentSettings, string ExpectedUrl);

}
