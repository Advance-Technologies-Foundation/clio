using System;
using System.Collections.Generic;

namespace Clio.Common;

#region Class: ServiceUrlBuilder

public class ServiceUrlBuilder : IServiceUrlBuilder
{

	#region Enum: Public

	public enum KnownRoute
	{

		/// <summary>
		///     DataService Select Query
		/// </summary>
		Select = 1,

		/// <summary>
		///     DataService Insert Query
		/// </summary>
		Insert = 2,

		/// <summary>
		///     DataService Update Query
		/// </summary>
		Update = 3,

		/// <summary>
		///     DataService Delete Query
		/// </summary>
		Delete = 4,
		
		
		GetBusinessRules = 5,

		/// <summary>
		///     Start Business Process
		/// </summary>
		RunProcess = 6,

		/// <summary>
		///     Completes or continues execution of a business process
		/// </summary>
		CompleteExecuting = 7,
		
		/// <summary>
		/// Restores configuration from backup
		/// </summary>
		RestoreFromPackageBackup = 8,
		GetZipPackage = 9,
		BuildPackage = 10,
		RebuildPackage = 11,
		Compile = 12,
		CompileAll = 13,
		DownloadPackageDllFile = 14,
		ClearFeaturesCacheForAllUsers = 15,
		SendEventToUi = 17,
		
		/// <summary>
		/// Gets the schema of the process
		/// </summary>
		ProcessSchemaRequest = 18,
		StartLogBroadcast = 19,
		StopLogBroadcast = 20,
		ClearRedisDb = 21,
		EntitySchemaManagerRequest = 22,
		RuntimeEntitySchemaRequest = 23,
		GetWorkspaceItems = 24,
		DeleteWorkspaceItem = 25,
		GetUserTaskSchema = 26,
		CreateUserTaskSchema = 27,
		SaveUserTaskSchema = 28,
		GetAvailableEntitySchemas = 29,
		ServiceBasePath = 30,
		GetApplicationInfo = 31,
		SchemaDesignerRequest = 32,

		/// <summary>
		///     Saves or creates package data binding schema data via the schema designer service.
		/// </summary>
		SaveSchemaData = 33,

		/// <summary>
		///     Deletes package data binding schema data from the remote DB.
		/// </summary>
		DeletePackageSchemaData = 34,

		/// <summary>
		///     Retrieves bound schema data rows from the remote DB.
		/// </summary>
		GetBoundSchemaData = 35,

		/// <summary>
		///     Unlocks packages via ClioGate (bypasses DataService ESQ permission checks).
		/// </summary>
		UnlockPackages = 36,

		/// <summary>
		///     Locks packages via ClioGate (bypasses DataService ESQ permission checks).
		/// </summary>
		LockPackages = 37,

		/// <summary>
		///     Generates source code for all schemas.
		/// </summary>
		GenerateAllSchemasSources = 38,

		/// <summary>
		///     Generates source code only for modified schemas.
		/// </summary>
		GenerateModifiedSchemasSources = 39,

		/// <summary>
		///     Starts source code generation for all schemas as a background task.
		/// </summary>
		GenerateAllSchemasSourcesInBackground = 40,

		/// <summary>
		///     Generates source code for schemas that require it.
		/// </summary>
		GenerateRequiredSchemasSources = 41,

		/// <summary>
		///     Issues a short-lived signed identity assertion (JWT) for the current authorized user,
		///     used as input for the Identity Service V3 token exchange flow.
		/// </summary>
		IdentityAssertionCurrentUser = 42,

		/// <summary>
		///     Returns the instance public key as a JWK for registration with Identity Service V3.
		/// </summary>
		IdentityAssertionPublicJwk = 43,

		/// <summary>
		///     Regenerates the instance identity-assertion signing key pair (the private key never leaves Creatio).
		/// </summary>
		IdentityAssertionRegenerateSigningKey = 44,

		/// <summary>
		///     Reports whether the environment can use the OAuth authorization code flow.
		/// </summary>
		IdentityServiceInfoCanUseAuthorizationCodeFlow = 45,

		/// <summary>
		///     Reads the designer IdentityService client secret from Creatio.
		/// </summary>
		OAuthConfigGetIdentityServerClientSecret = 46,

		/// <summary>
		///     Creates a technical user for an OAuth client.
		/// </summary>
		OAuthConfigCreateTechnicalUser = 47,

		/// <summary>
		///     Adds an OAuth client through Creatio OAuth configuration service.
		/// </summary>
		OAuthConfigAddClient = 48,

		/// <summary>
		///     Builds a business process from a declarative descriptor via the ProcessDesignService package.
		/// </summary>
		BuildProcess = 49,

		/// <summary>
		///     Lists the user tasks via the ProcessDesignService package: the designer palette, or what a search finds.
		/// </summary>
		ListUserTasks = 50,

		/// <summary>
		///     Reads an existing process as a structured graph via the ProcessDesignService package.
		/// </summary>
		DescribeProcess = 51,

		/// <summary>
		///     Edits an existing business process (add/remove elements, flows, …) via the ProcessDesignService package.
		/// </summary>
		ModifyProcess = 52,

		/// <summary>
		///     Lists the custom themes available on the environment via the native ThemeService.
		/// </summary>
		GetAvailableThemes = 53,

		/// <summary>
		///     Refreshes the Creatio theme catalog cache via the native ThemeService.
		/// </summary>
		ClearThemesCache = 54,

		/// <summary>
		///     Creates a custom theme on the environment via the native ThemeService.
		/// </summary>
		CreateTheme = 55,

		/// <summary>
		///     Updates an existing custom theme via the native ThemeService.
		/// </summary>
		UpdateTheme = 56,

		/// <summary>
		///     Deletes a custom theme via the native ThemeService.
		/// </summary>
		DeleteTheme = 57,

		/// <summary>
		///     Checks whether the current user can execute a named system operation via the native RightsService.
		/// </summary>
		RightsGetCanExecuteOperation = 58,

		/// <summary>
		///     Reads the status of named license operations for the current user via the native LicenseService.
		/// </summary>
		LicenseGetLicOperationStatuses = 59,

		/// <summary>
		///     Reads the record-level access rights rows for a single record via the native RightsService.
		/// </summary>
		RightsGetRecordRights = 60,

		/// <summary>
		///     Applies a merged record-level access rights set for a single record via the native RightsService.
		/// </summary>
		RightsApplyChanges = 61,

		/// <summary>
		///     Answers whether the bundled process-builder package's own code is serving — liveness, not
		///     identity: it cannot report WHICH build answered. UNGATED on the package side, deliberately,
		///     because it answers a question about the installation, not about process design.
		/// </summary>
		ProcessBuilderPing = 62,

		/// <summary>
		///     ClioGate route that lists every package layer carrying a schema of a given name. Read-only; it exists
		///     so schema transfer can report an ambiguous name instead of resolving it to an arbitrary layer.
		/// </summary>
		FindSchemaLayers = 63,

		/// <summary>
		///     ClioGate route that exports one schema through the platform schema exporter.
		/// </summary>
		ExportSchema = 64,

		/// <summary>
		///     ClioGate route that imports a previously exported schema payload into a package.
		/// </summary>
		ImportSchema = 65,

		/// <summary>
		///     Uploads a binary image through the native Image API.
		/// </summary>
		ImageApiUpload = 66,

		/// <summary>
		///     Reads one package-scoped entity schema design item.
		/// </summary>
		GetEntitySchemaDesignItem = 67,

		/// <summary>
		///     Saves an edited copy of a business process as a NEW VERSION via the ProcessDesignService package.
		/// </summary>
		ModifyProcessAsNewVersion = 68,

		/// <summary>
		///     Makes one member of a process version family the ACTUAL one via the ProcessDesignService package.
		/// </summary>
		SetActiveProcessVersion = 69,

		/// <summary>Saves a native administration role.</summary>
		AdministrationSaveRole = 70,
		/// <summary>Creates the manager child of an organizational role.</summary>
		AdministrationSaveChiefsRole = 71,
		/// <summary>Creates or updates an administration user.</summary>
		AdministrationSaveUser = 72,
		/// <summary>Deletes a user through native administration checks.</summary>
		AdministrationDeleteUser = 73,
		/// <summary>Reads password and two-factor lockout state.</summary>
		AdministrationGetIsUserBlocked = 74,
		/// <summary>Clears a user's native lockout.</summary>
		AdministrationUnblockUser = 75,
		/// <summary>Adds roles to one user with native second-factor checks.</summary>
		AdministrationAddUserRoles = 76,
		/// <summary>Removes direct role memberships.</summary>
		AdministrationRemoveUsersInRoles = 77,
		/// <summary>Associates functional roles with an organizational role.</summary>
		AdministrationAddFunctionalRoles = 78,
		/// <summary>Recalculates effective administration membership.</summary>
		AdministrationActualize = 79,
		/// <summary>Reads available licenses and their assignment state.</summary>
		AdministrationGetLicenses = 80,
		/// <summary>Updates selected native license assignments.</summary>
		AdministrationUpdateLicenses = 81,
		/// <summary>Deletes administration view records through the native UI service.</summary>
		AdministrationDeleteRecords = 82,
		/// <summary>Delegates one unit's rights to selected users.</summary>
		AdministrationAddDelegation = 83,
		/// <summary>Removes exact delegation records.</summary>
		AdministrationRemoveDelegation = 84,
		/// <summary>Sets native system-operation grantees.</summary>
		RightsSetOperationGrantee = 85,
		/// <summary>Changes native system-operation grant priority.</summary>
		RightsSetOperationPosition = 86,
		/// <summary>Removes native system-operation grants.</summary>
		RightsDeleteOperationGrantee = 87,
		/// <summary>Removes one functional association with explicit administration authorization.</summary>
		AdministrationRemoveFunctionalRole = 88,
		/// <summary>Schedules native license redistribution for one role.</summary>
		AdministrationRedistributeRoleLicenses = 89,
		/// <summary>Invalidates native rights caches after system-operation priority changes.</summary>
		AdministrationInvalidateRightsCache = 90,
		/// <summary>Reads stored or virtual package metadata without materializing the package.</summary>
		GetPackageProperties = 91,

		/// <summary>
		///     Reads the configuration compilation result Creatio persisted for the last build.
		/// </summary>
		/// <remarks>
		///     The verdict source for a configuration build whose HTTP response never arrives: the platform
		///     closes the compile connection while it reloads the runtime, so this is what the build result is
		///     read from afterwards. It carries no timestamp, which is why it is only trusted once the reload
		///     that ends the build has been observed.
		/// </remarks>
		LastCompilationResult = 92,

		/// <summary>
		///     Answers whether the bundled dashboards-migrator package's own code is serving — the same
		///     liveness-only, ungated probe as <see cref="ProcessBuilderPing"/>, for the other bundled package.
		/// </summary>
		DashboardsMigratorPing = 93,
		/// <summary>Native filtered sequence participant enrollment.</summary>
		SequenceParticipantBulkAdd = 94,
		/// <summary>Native DataService batch writes.</summary>
		BatchQuery = 95,
		/// <summary>Read a package SQL script.</summary>
		GetSqlScriptSchema = 96,
		/// <summary>Create or update a package SQL script.</summary>
		SaveSqlScriptSchema = 97,
		/// <summary>Execute selected package SQL scripts.</summary>
		InstallSqlScripts = 98,
		/// <summary>Read the database engine and runtime without ClioGate.</summary>
		GetSystemEnvironmentInfo = 99,
		/// <summary>OpenID Connect discovery document.</summary>
		OpenIdConfiguration = 100,
		/// <summary>Read a Freedom UI / client unit schema DTO from the page designer service.</summary>
		GetClientUnitDesignerSchema = 101,
		/// <summary>Save a Freedom UI / client unit schema DTO through the page designer service.</summary>
		SaveClientUnitDesignerSchema = 102,
		/// <summary>Invalidate the workplace script cache after a client unit schema save.</summary>
		ResetScriptCache = 103,
		/// <summary>Read the per-culture values of an entity's localizable columns (DataService SelectLocalizationQuery).</summary>
		SelectLocalizationQuery = 104,
		/// <summary>Write per-culture values of an entity's localizable columns (DataService UpdateLocalizationQuery).</summary>
		UpdateLocalizationQuery = 105,
		/// <summary>Read a package data binding design item (SchemaDataDesignerService GetSchema).</summary>
		GetSchemaDataDesignItem = 106,
		/// <summary>Create a new client unit schema DTO in a package through the page designer service.</summary>
		CreateNewClientUnitDesignerSchema = 107,
		/// <summary>Read the parent (full hierarchy) schemas of a Freedom UI page from the page designer service.</summary>
		GetClientUnitDesignerParentSchemas = 108,

		/// <summary>
		///     Compiles the package a business process lives in via the ProcessDesignService package.
		/// </summary>
		CompileProcess = 109,

		/// <summary>Creates a standalone package (PackageService CreatePackage).</summary>
		CreatePackage = 110,

		/// <summary>Creates a package inside an installed application (ApplicationPackagesService CreatePackageInApp).</summary>
		CreatePackageInApp = 111,

		/// <summary>
		///     Reads the configuration data (ConfigurationDataService GetData). Called with <c>forceGet = true</c>
		///     it clears the calling session's cached module structure and workplace/section caches.
		/// </summary>
		GetConfigurationData = 112,

		/// <summary>Read one administrated object's per-role operation/record/column rights by schema UId.</summary>
		GetAdministratedObject = 113,
		/// <summary>Persist an administrated object's per-role operation/record/column rights (read-modify-write).</summary>
		SaveAdministratedObject = 114,

		/// <summary>
		///     Reads whether the site runs in file design mode (file system mode): the platform flag that decides
		///     whether the site reads package content from <c>Terrasoft.Configuration/Pkg</c>.
		/// </summary>
		GetIsFileDesignMode = 115,

		/// <summary>
		///     Starts the process version the request names, never substituting the family's active version - the
		///     route the process designer's Run uses. <see cref="RunProcess"/> runs the active version whatever
		///     version it is given.
		/// </summary>
		RunSpecifiedProcessVersion = 116,

		/// <summary>
		///     Read the authenticated user's profile. Being a session-state service on both runtimes, it is also a
		///     request that starts the server session and therefore receives the web farm <c>StickySession</c> cookie.
		/// </summary>
		GetCurrentUserInfo = 117,

		/// <summary>Anonymous probe that answers 200 only on the design node of a web farm.</summary>
		DesignReady = 118,

		/// <summary>
		///     Cancels running process instances. The body is <c>{"processDataIds":"id1;id2"}</c> - ONE string of
		///     semicolon-separated ids, not a JSON array (an array is accepted with 200 and cancels nothing). The
		///     cancellation is asynchronous: the SysProcessLog status moves to Canceled shortly after the call.
		/// </summary>
		CancelProcessExecution = 119,

		/// <summary>
		///     Reads the effective "Connections" of an object (CrtUIv2 <c>EntityConnectionsService</c>): the
		///     <c>EntityConnection</c> rows merged with the <c>EntityConnections</c> add-on, ordered by position. The body is
		///     <c>{"entitySchemaUId":"&lt;guid&gt;"}</c>; the response carries <c>connections[].columnUId</c> and no names.
		/// </summary>
		GetEntityConnections = 120,

		/// <summary>
		///     Uploads a file into a file entity (for example <c>ContactFile</c>) and links it to its parent record
		///     (<c>FileApiService.UploadFile</c>). With a <c>Content-Range</c> header the service reads
		///     <c>entitySchemaName</c>, <c>columnName</c>, <c>fileId</c>, <c>parentColumnName</c> and
		///     <c>parentColumnValue</c> from the query string; it answers HTTP 200 with
		///     <c>{"success":false,"errorInfo":{...}}</c> on a rejection.
		/// </summary>
		FileApiUploadFile = 121,

		/// <summary>
		///     Reads the runtime appearance settings of a page (<c>AppearanceSettingsService.GetAppearanceSettings</c>):
		///     the <c>AppearanceSettings</c> add-on merged across every package layer, as the window opens. The body is
		///     <c>{"schemaName":"&lt;page&gt;"}</c>; the response is <c>{"value":{"modalSettings":{"size":N}}}</c>.
		/// </summary>
		GetAppearanceSettings = 122,

		/// <summary>
		///     Reads a web service schema the way the Studio web service designer does
		///     (<c>ServiceManagerService</c>, contract <c>ServiceSchemaRequest</c>). The response carries the
		///     service's authentication values, so callers must strip them before returning anything.
		/// </summary>
		ServiceSchemaRead = 123,

		/// <summary>
		///     Creates or replaces a web service schema (<c>ServiceManagerService</c>, contract
		///     <c>ServiceDataContract</c>). The platform validates nothing on this path and finds an existing
		///     schema by name first, so callers check name uniqueness themselves.
		/// </summary>
		ServiceSchemaSave = 124,

		/// <summary>
		///     Checks that no schema of a manager already uses a name, case-insensitively
		///     (<c>EntitySchemaDesignerService.CheckUniqueSchemaName</c>; requires <c>CanManageSolution</c>).
		/// </summary>
		CheckUniqueSchemaName = 125,

		/// <summary>
		///     Sends a test request through a registered web service method
		///     (<c>CallServiceSchemaService.Execute</c> of the ServiceDesigner package; requires
		///     <c>CanManageSolution</c>).
		/// </summary>
		CallServiceSchemaMethod = 126,

		/// <summary>
		///     Builds a minimal dynamic case (DCM) for an object from one of its lookup columns via the
		///     ProcessDesignService package. The body is <c>{"request":{...}}</c> (WCF <c>BodyStyle = Wrapped</c>) and
		///     the answer is wrapped under <c>BuildCaseResult</c>; <c>validateOnly: true</c> plans without writing.
		/// </summary>
		BuildCase = 127,

		/// <summary>
		///     Downloads a WSDL and the schemas it imports by <c>schemaLocation</c>, as Studio's SOAP quick setup does
		///     (<c>DownloadWsdlEndpoint.GetXmlSchemaFilesContent</c> of the ServiceDesigner package; requires
		///     <c>CanManageSolution</c>). The body is the URL array; the response is
		///     <c>{"success","errorInfo":{"message","stackTrace"},"files":[{"Key":url,"Value":[ascii codes]}]}</c>.
		/// </summary>
		DownloadWsdlSchemaFiles = 128,

		/// <summary>
		///     Reads an existing dynamic case (DCM), or every case of an object, via the ProcessDesignService package
		///     without changing anything. The body is <c>{"request":{...}}</c> (WCF <c>BodyStyle = Wrapped</c>) and the
		///     answer is wrapped under <c>DescribeCaseResult</c>.
		/// </summary>
		DescribeCase = 129,

		/// <summary>
		///     Changes an existing dynamic case (DCM) in place via the ProcessDesignService package: its stages, their
		///     groups, captions and colours, its caption, or whether it is enabled. The body is
		///     <c>{"request":{...}}</c> (WCF <c>BodyStyle = Wrapped</c>) and the answer is wrapped under
		///     <c>ModifyCaseResult</c>; <c>validateOnly: true</c> plans without writing.
		/// </summary>
		ModifyCase = 130,

		/// <summary>
		///     Changes a dynamic case (DCM) as a NEW, inactive version of it via the ProcessDesignService package: the
		///     family's active member is copied, the change is applied to the copy, and the copy is saved. The body is
		///     <c>{"request":{...}}</c> (WCF <c>BodyStyle = Wrapped</c>) and the answer is wrapped under
		///     <c>ModifyCaseAsNewVersionResult</c>; <c>validateOnly: true</c> plans without writing.
		/// </summary>
		ModifyCaseAsNewVersion = 131,

		/// <summary>
		///     Makes one member of a dynamic case's version family the active one via the ProcessDesignService package.
		///     The body is <c>{"request":{...}}</c> (WCF <c>BodyStyle = Wrapped</c>) and the answer is wrapped under
		///     <c>SetActiveCaseVersionResult</c>; <c>validateOnly: true</c> plans without writing.
		/// </summary>
		SetActiveCaseVersion = 132,

		/// <summary>
		///     Reads the security-events state of one SSO provider, by code, from the SsoSecurityEvents package
		///     (Creatio 10.2+). Answers with the feature off too (<c>reason</c> <c>FeatureOff</c>).
		/// </summary>
		SsoSecurityEventsGetProviderState = 133,

		/// <summary>
		///     Turns security events on for one SSO provider, by code, as an operation: the site's card then says
		///     the change came from Creatio support. Creates or reconciles the provider's stream.
		/// </summary>
		SsoSecurityEventsEnableEvents = 134,

		/// <summary>
		///     Turns security events off for one SSO provider, by code, as an operation, and disables the site's own
		///     stream at the provider.
		/// </summary>
		SsoSecurityEventsDisableEvents = 135,

		/// <summary>
		///     Asks the provider for a verification event and optionally waits for it on the server (at most 60 s).
		/// </summary>
		SsoSecurityEventsSendTestEvent = 136,

		/// <summary>
		///     Stores a new site address for one SSO provider and optionally moves the site's own stream to it.
		/// </summary>
		SsoSecurityEventsSetSiteAddress = 137,

		/// <summary>
		///     Creates an SSO provider, or updates an existing one in place (same row id), by code.
		/// </summary>
		SsoSecurityEventsUpsertProvider = 138,

		/// <summary>
		///     Removes an SSO provider by code: its own stream at the provider first, unless the call is local only.
		/// </summary>
		SsoSecurityEventsRemoveProvider = 139,

		/// <summary>
		///     Lists the packages of an installed application (ApplicationPackagesService GetApplicationPackages).
		/// </summary>
		GetApplicationPackages = 140,

		/// <summary>
		///     Reads an entity schema by UId as the designer composes it (EntitySchemaDesignerService GetSchema);
		///     with <c>useFullHierarchy</c> it is composed over every installed package, as the runtime sees it.
		/// </summary>
		GetEntitySchemaDesignSchema = 141,

		/// <summary>
		///     Uploads the .docx template of an MS Word printable (WordReporting <c>WordReportingDesignService</c>
		///     <c>UploadReportTemplate</c>). The raw body is the file; with a <c>Content-Range</c> header the service reads
		///     <c>reportId</c> and the file-upload parameters from the query string. Build the URL with
		///     <see cref="PrintableServiceRoutes.BuildUploadTemplateUrl"/>.
		/// </summary>
		UploadPrintableTemplate = 142,

		/// <summary>
		///     Base path of the .docx template download of an MS Word printable (WordReporting
		///     <c>WordReportingDesignService</c> <c>DownloadReportTemplate/{reportId}</c>, a GET). Build the URL with
		///     <see cref="PrintableServiceRoutes.BuildDownloadTemplateUrl"/>.
		/// </summary>
		DownloadPrintableTemplate = 143,

		/// <summary>
		///     Generates a report into the session (CrtNUI <c>ReportService</c> <c>CreateReport</c>, wrapped JSON). The
		///     answer is the report key <c>ReportCacheKey_&lt;guid&gt;</c>, valid only in the same session.
		/// </summary>
		CreatePrintableReport = 144,

		/// <summary>
		///     Base path of the report download (CrtNUI <c>ReportService</c> <c>GetReportFile/{key}</c>, a GET). The read
		///     consumes the key, so it is never retried. Build the URL with
		///     <see cref="PrintableServiceRoutes.BuildGetReportFileUrl"/>.
		/// </summary>
		GetPrintableReportFile = 145,

		/// <summary>
		///     Rewrites the definition of an existing system setting (<c>UpdateSysSettingRequest</c>): name, code,
		///     description, value type, reference schema and the three flags. Every column is written from the body,
		///     so an omitted field is reset; the caller sends the full stored definition. Answers
		///     <c>rowsAffected</c> 1 on success and 0 for an unknown id or a save that did not happen, with
		///     <c>success: true</c> in both cases. Requires <c>CanManageSysSettings</c>.
		/// </summary>
		UpdateSysSettingDefinition = 146,

		/// <summary>
		///     Deletes system settings by id (<c>DeleteSysSettingRequest</c>, body <c>primaryColumnValues</c>). The
		///     platform removes the definition, every value row and the access rights, and answers
		///     <c>rowsAffected</c> with <c>success: true</c> whatever it deleted; a caller without
		///     <c>CanManageSysSettings</c> gets 403 with <c>responseStatus.ErrorCode</c> <c>SecurityException</c>.
		///     Never replayed: a second send of a delete that was committed answers <c>rowsAffected</c> 0.
		/// </summary>
		DeleteSysSetting = 147,

		/// <summary>
		///     Expires the system setting caches (definitions, values, admin units, rights) without changing data
		///     (<c>ClearSysSettingsCacheRequest</c>, empty body). Requires <c>CanManageSysSettings</c>.
		/// </summary>
		ClearSysSettingsCache = 148,

		/// <summary>
		///     Starts a new Creatio.ai Sub-agent in a package (<c>CopilotIntentSchemaDesignerService.CreateNewSchema</c>):
		///     answers an unsaved design schema with defaults and writes the schema's default operation rights at once,
		///     before anything is saved. Requires <c>CanManageSolution</c>.
		/// </summary>
		CopilotIntentCreateNewSchema = 149,

		/// <summary>
		///     Reads a Creatio.ai Sub-agent as the designer edits it (<c>CopilotIntentSchemaDesignerService.GetSchema</c>).
		///     For a Sub-agent in a foreign package it answers a new, unsaved replacement in the current package and
		///     writes default rights for its UId. Requires <c>CanManageSolution</c>.
		/// </summary>
		CopilotIntentGetSchema = 150,

		/// <summary>
		///     Saves a whole Creatio.ai Sub-agent (<c>CopilotIntentSchemaDesignerService.SaveSchema</c>). Every member is
		///     written from the body, so an omitted one is reset (mode to Chat, parameters removed). Requires
		///     <c>CanManageSolution</c>.
		/// </summary>
		CopilotIntentSaveSchema = 151,

		/// <summary>
		///     The Call Creatio.ai element's Sub-agent list
		///     (<c>CopilotIntentSchemaDesignerService.GetActiveApiCopilotIntentSchemas</c>): Workflows-mode Sub-agents the
		///     user can select, keyed by caption. Fails for every user while two of them share a caption.
		/// </summary>
		CopilotIntentGetActiveApiSchemas = 152,

		/// <summary>
		///     Enables a business process with all its versions and schedules the start timers of the active one
		///     (<c>ProcessEngineService.EnableProcess</c>). POST without a body; the query string carries
		///     <c>sysSchemaId</c>, the <c>SysSchema.Id</c> and not the schema UId. A refusal is HTTP 200 with
		///     <c>success: false</c>. Requires <c>CanManageProcessDesign</c>.
		/// </summary>
		EnableProcess = 153,

		/// <summary>
		///     Disables a business process with all its versions and removes their start timers from the schedule
		///     (<c>ProcessEngineService.DisableProcess</c>). Running instances are not cancelled. Same request, answer
		///     and permission as <see cref="EnableProcess"/>.
		/// </summary>
		DisableProcess = 154,

		/// <summary>
		///     Reads the identity and the parameters of one user task via the ProcessDesignService package.
		/// </summary>
		GetUserTaskSignature = 155

	}

	#endregion

	#region Constants: Private

	private const string WebAppAlias = "0/";

	#endregion

	#region Fields: Private

	public static readonly IReadOnlyDictionary<KnownRoute, string> KnownRoutes = new Dictionary<KnownRoute, string> {
		{KnownRoute.GetSqlScriptSchema, "/ServiceModel/SqlScriptSchemaDesignerService.svc/GetSchema"},
		{KnownRoute.SaveSqlScriptSchema, "/ServiceModel/SqlScriptSchemaDesignerService.svc/SaveSchema"},
		{KnownRoute.InstallSqlScripts, "/ServiceModel/WorkspaceExplorerService.svc/InstallSqlScripts"},
		{KnownRoute.GetSystemEnvironmentInfo, CreatioServicePaths.GetSystemEnvironmentInfo},
		{KnownRoute.OpenIdConfiguration, "/.well-known/openid-configuration"},
		{KnownRoute.GetPackageProperties, "ServiceModel/PackageService.svc/GetPackageProperties"},
		{KnownRoute.AdministrationSaveRole, "/rest/AdministrationService/SaveRole"},
		{KnownRoute.AdministrationSaveChiefsRole, "/rest/AdministrationService/SaveChiefsRole"},
		{KnownRoute.AdministrationSaveUser, "/rest/AdministrationService/UpdateOrCreateUser"},
		{KnownRoute.AdministrationDeleteUser, "/rest/AdministrationService/DeleteUser"},
		{KnownRoute.AdministrationGetIsUserBlocked, "/rest/AdministrationService/GetIsUserBlocked"},
		{KnownRoute.AdministrationUnblockUser, "/rest/AdministrationService/UnblockUser"},
		{KnownRoute.AdministrationAddUserRoles, "/rest/AdministrationService/AddUserRoles"},
		{KnownRoute.AdministrationRemoveUsersInRoles, "/rest/AdministrationService/RemoveUsersInRoles"},
		{KnownRoute.AdministrationAddFunctionalRoles, "/rest/AdministrationService/AddFuncRolesInOrgRole"},
		{KnownRoute.AdministrationActualize, "/rest/AdministrationService/ActualizeAdminUnitInRole"},
		{KnownRoute.AdministrationGetLicenses, "/rest/AdministrationService/GetAvailableLicPackages"},
		{KnownRoute.AdministrationUpdateLicenses, "/rest/AdministrationService/UpdateLicenseInfo"},
		{KnownRoute.AdministrationDeleteRecords, "/rest/GridUtilitiesService/DeleteRecords"},
		{KnownRoute.AdministrationAddDelegation, "/rest/AdministrationService/AddSysAdminUnitGrantedRights"},
		{KnownRoute.AdministrationRemoveDelegation, "/rest/AdministrationService/RemoveSysAdminUnitGrantedRights"},
		{KnownRoute.RightsSetOperationGrantee, "/rest/RightsService/SetAdminOperationGrantee"},
		{KnownRoute.RightsSetOperationPosition, "/rest/RightsService/SetAdminOperationGranteePosition"},
		{KnownRoute.RightsDeleteOperationGrantee, "/rest/RightsService/DeleteAdminOperationGrantee"},
		{KnownRoute.AdministrationRemoveFunctionalRole, "/rest/CreatioApiGateway/RemoveFunctionalRoleAssociation"},
		{KnownRoute.AdministrationRedistributeRoleLicenses, "/rest/CreatioApiGateway/ScheduleRoleLicenseRedistribution"},
		{KnownRoute.AdministrationInvalidateRightsCache, "/rest/CreatioApiGateway/InvalidateAdministrationRightsCache"},
		{KnownRoute.BatchQuery, "DataService/json/SyncReply/BatchQuery"},
		{KnownRoute.Select, "DataService/json/SyncReply/SelectQuery"},
		{KnownRoute.Insert, "DataService/json/SyncReply/InsertQuery"},
		{KnownRoute.Update, "DataService/json/SyncReply/UpdateQuery"},
		{KnownRoute.Delete, "DataService/json/SyncReply/DeleteQuery"},
		{KnownRoute.GetBusinessRules, "ServiceModel/BusinessRulesManagerService.svc/GetBusinessRules"},
		{KnownRoute.RunProcess, "ServiceModel/ProcessEngineService.svc/RunProcess"},
		{KnownRoute.CompleteExecuting, "ServiceModel/ProcessEngineService.svc/CompleteExecuting"},
		{KnownRoute.RestoreFromPackageBackup, "ServiceModel/PackageInstallerService.svc/RestoreFromPackageBackup"},
		{KnownRoute.GetZipPackage, "ServiceModel/PackageInstallerService.svc/GetZipPackages"},
		{KnownRoute.BuildPackage, "ServiceModel/WorkspaceExplorerService.svc/BuildPackage"},
		{KnownRoute.RebuildPackage, "ServiceModel/WorkspaceExplorerService.svc/RebuildPackage"},
		{KnownRoute.Compile, "ServiceModel/WorkspaceExplorerService.svc/Build"},
		{KnownRoute.CompileAll, "ServiceModel/WorkspaceExplorerService.svc/Rebuild"},
		{KnownRoute.DownloadPackageDllFile, "/rest/CreatioApiGateway/DownloadFile"},
		{KnownRoute.ClearFeaturesCacheForAllUsers, "/rest/FeatureService/ClearFeaturesCacheForAllUsers"},
		{KnownRoute.SendEventToUi, "/rest/CreatioApiGateway/SendEventToUI"},
		{KnownRoute.ProcessSchemaRequest, "DataService/json/SyncReply/ProcessSchemaRequest"},
		{KnownRoute.StartLogBroadcast, "/rest/ATFLogService/StartLogBroadcast"},
		{KnownRoute.StopLogBroadcast, "/rest/ATFLogService/ResetConfiguration"},
		{KnownRoute.ClearRedisDb, "ServiceModel/AppInstallerService.svc/ClearRedisDb"},
		{KnownRoute.EntitySchemaManagerRequest, "DataService/json/SyncReply/EntitySchemaManagerRequest"},
		{KnownRoute.RuntimeEntitySchemaRequest, "DataService/json/SyncReply/RuntimeEntitySchemaRequest"},
		{KnownRoute.SequenceParticipantBulkAdd, "rest/SequenceParticipantBulkAddService/AddByFilter"},
		{KnownRoute.GetWorkspaceItems, "ServiceModel/WorkspaceExplorerService.svc/GetWorkspaceItems"},
		{KnownRoute.DeleteWorkspaceItem, "ServiceModel/WorkspaceExplorerService.svc/Delete"},
		{KnownRoute.GetUserTaskSchema, "ServiceModel/ProcessUserTaskSchemaDesignerService.svc/GetSchema"},
		{KnownRoute.CreateUserTaskSchema, "ServiceModel/ProcessUserTaskSchemaDesignerService.svc/CreateNewSchema"},
		{KnownRoute.SaveUserTaskSchema, "ServiceModel/ProcessUserTaskSchemaDesignerService.svc/SaveSchema"},
		{KnownRoute.GetAvailableEntitySchemas, "ServiceModel/SchemaDataDesignerService.svc/GetAvailableEntitySchemas"},
		{KnownRoute.ServiceBasePath, "ServiceModel/EntitySchemaDesignerService.svc"},
		{KnownRoute.GetApplicationInfo, "ServiceModel/ApplicationInfoService.svc/GetApplicationInfo"},
		{KnownRoute.SchemaDesignerRequest, "DataService/json/SyncReply/SchemaDesignerRequest"},
		{KnownRoute.SaveSchemaData, "ServiceModel/SchemaDataDesignerService.svc/SaveSchema"},
		{KnownRoute.DeletePackageSchemaData, "DataService/json/SyncReply/DeletePackageSchemaDataRequest"},
		{KnownRoute.GetBoundSchemaData, "ServiceModel/SchemaDataDesignerService.svc/GetBoundSchemaData"},
		{KnownRoute.UnlockPackages, "/rest/CreatioApiGateway/UnlockPackages"},
		{KnownRoute.LockPackages, "/rest/CreatioApiGateway/LockPackages"},
		{KnownRoute.GenerateAllSchemasSources, "ServiceModel/WorkspaceExplorerService.svc/GenerateAllSchemasSources"},
		{KnownRoute.GenerateModifiedSchemasSources, "ServiceModel/WorkspaceExplorerService.svc/GenerateModifiedSchemasSources"},
		{KnownRoute.GenerateAllSchemasSourcesInBackground, "ServiceModel/WorkspaceExplorerService.svc/GenerateAllSchemasSourcesInBackground"},
		{KnownRoute.GenerateRequiredSchemasSources, "ServiceModel/WorkspaceExplorerService.svc/GenerateRequiredSchemasSources"},
		{KnownRoute.IdentityAssertionCurrentUser, "identityAssertion/currentUser"},
		{KnownRoute.IdentityAssertionPublicJwk, "identityAssertion/publicJwk"},
		{KnownRoute.IdentityAssertionRegenerateSigningKey, "identityAssertion/regenerateSigningKey"},
		{KnownRoute.IdentityServiceInfoCanUseAuthorizationCodeFlow, "identityServiceInfo/canUseAuthorizationCodeFlow"},
		{KnownRoute.OAuthConfigGetIdentityServerClientSecret, "/rest/OAuthConfigService/GetIdentityServerClientSecret"},
		{KnownRoute.OAuthConfigCreateTechnicalUser, "/rest/OAuthConfigService/CreateTechnicalUser"},
		{KnownRoute.OAuthConfigAddClient, "/rest/OAuthConfigService/AddClient"},
		{KnownRoute.BuildProcess, "/rest/ProcessDesignService/BuildProcess"},
		{KnownRoute.ListUserTasks, "/rest/ProcessDesignService/ListUserTasks"},
		{KnownRoute.ProcessBuilderPing, "/rest/ProcessDesignService/Ping"},
		{KnownRoute.DashboardsMigratorPing, "/rest/DashboardsMigratorPingService/Ping"},
		{KnownRoute.FindSchemaLayers, "/rest/CreatioApiGateway/FindSchemaLayers"},
		{KnownRoute.ExportSchema, "/rest/CreatioApiGateway/ExportSchema"},
		{KnownRoute.ImportSchema, "/rest/CreatioApiGateway/ImportSchema"},
		{KnownRoute.DescribeProcess, "/rest/ProcessDesignService/DescribeProcess"},
		{KnownRoute.ModifyProcess, "/rest/ProcessDesignService/ModifyProcess"},
		{KnownRoute.ModifyProcessAsNewVersion, "/rest/ProcessDesignService/ModifyProcessAsNewVersion"},
		{KnownRoute.SetActiveProcessVersion, "/rest/ProcessDesignService/SetActiveProcessVersion"},
		{KnownRoute.CompileProcess, "/rest/ProcessDesignService/CompileProcess"},
		{KnownRoute.BuildCase, "/rest/ProcessDesignService/BuildCase"},
		{KnownRoute.DescribeCase, "/rest/ProcessDesignService/DescribeCase"},
		{KnownRoute.ModifyCase, "/rest/ProcessDesignService/ModifyCase"},
		{KnownRoute.ModifyCaseAsNewVersion, "/rest/ProcessDesignService/ModifyCaseAsNewVersion"},
		{KnownRoute.SetActiveCaseVersion, "/rest/ProcessDesignService/SetActiveCaseVersion"},
		{KnownRoute.SsoSecurityEventsGetProviderState, "/rest/SsoSecurityEventsSettingsService/GetProviderState"},
		{KnownRoute.SsoSecurityEventsEnableEvents, "/rest/SsoSecurityEventsSettingsService/EnableEvents"},
		{KnownRoute.SsoSecurityEventsDisableEvents, "/rest/SsoSecurityEventsSettingsService/DisableEvents"},
		{KnownRoute.SsoSecurityEventsSendTestEvent, "/rest/SsoSecurityEventsSettingsService/SendTestEvent"},
		{KnownRoute.SsoSecurityEventsSetSiteAddress, "/rest/SsoSecurityEventsSettingsService/SetSiteAddress"},
		{KnownRoute.SsoSecurityEventsUpsertProvider, "/rest/SsoSecurityEventsSettingsService/UpsertProvider"},
		{KnownRoute.SsoSecurityEventsRemoveProvider, "/rest/SsoSecurityEventsSettingsService/RemoveProvider"},
		{KnownRoute.CreatePackage, "ServiceModel/PackageService.svc/CreatePackage"},
		{KnownRoute.CreatePackageInApp, "ServiceModel/ApplicationPackagesService.svc/CreatePackageInApp"},
		{KnownRoute.GetApplicationPackages, "ServiceModel/ApplicationPackagesService.svc/GetApplicationPackages"},
		{KnownRoute.GetEntitySchemaDesignSchema, "ServiceModel/EntitySchemaDesignerService.svc/GetSchema"},
		{KnownRoute.GetConfigurationData, "/rest/ConfigurationDataService/GetData"},
		{KnownRoute.LastCompilationResult, "api/ConfigurationStatus/GetLastCompilationResult"},
		{KnownRoute.GetAvailableThemes, "ServiceModel/ThemeService.svc/GetAvailableThemes"},
		{KnownRoute.ClearThemesCache, "ServiceModel/ThemeService.svc/ClearThemesCache"},
		{KnownRoute.CreateTheme, "ServiceModel/ThemeService.svc/CreateTheme"},
		{KnownRoute.UpdateTheme, "ServiceModel/ThemeService.svc/UpdateTheme"},
		{KnownRoute.DeleteTheme, "ServiceModel/ThemeService.svc/DeleteTheme"},
		{KnownRoute.RightsGetCanExecuteOperation, "/rest/RightsService/GetCanExecuteOperation"},
		{KnownRoute.LicenseGetLicOperationStatuses, "ServiceModel/LicenseService.svc/GetLicOperationStatuses"},
		{KnownRoute.RightsGetRecordRights, "/rest/RightsService/GetRecordRights"},
		{KnownRoute.RightsApplyChanges, "/rest/RightsService/ApplyChanges"},
		{KnownRoute.ImageApiUpload, "/ImageAPIService/upload"},
		{KnownRoute.FileApiUploadFile, "/rest/FileApiService/UploadFile"},
		{KnownRoute.GetAppearanceSettings, "/ServiceModel/AppearanceSettingsService.svc/GetAppearanceSettings"},
		{KnownRoute.ServiceSchemaRead, "DataService/json/SyncReply/ServiceSchemaRequest"},
		{KnownRoute.ServiceSchemaSave, "DataService/json/SyncReply/ServiceDataContract"},
		{KnownRoute.CheckUniqueSchemaName, "ServiceModel/EntitySchemaDesignerService.svc/CheckUniqueSchemaName"},
		{KnownRoute.CallServiceSchemaMethod, "rest/CallServiceSchemaService/Execute"},
		{KnownRoute.DownloadWsdlSchemaFiles, "rest/DownloadWsdlEndpoint/GetXmlSchemaFilesContent"},
		{KnownRoute.GetEntitySchemaDesignItem, "ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem"},
		{KnownRoute.GetClientUnitDesignerSchema, "/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema"},
		{KnownRoute.SaveClientUnitDesignerSchema, "/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema"},
		{KnownRoute.ResetScriptCache, "/rest/WorkplaceService/ResetScriptCache"},
		{KnownRoute.SelectLocalizationQuery, "DataService/json/SyncReply/SelectLocalizationQuery"},
		{KnownRoute.UpdateLocalizationQuery, "DataService/json/SyncReply/UpdateLocalizationQuery"},
		{KnownRoute.GetSchemaDataDesignItem, "ServiceModel/SchemaDataDesignerService.svc/GetSchema"},
		{KnownRoute.CreateNewClientUnitDesignerSchema, "/ServiceModel/ClientUnitSchemaDesignerService.svc/CreateNewSchema"},
		{KnownRoute.GetClientUnitDesignerParentSchemas, "/ServiceModel/ClientUnitSchemaDesignerService.svc/GetParentSchemas"},
		{KnownRoute.GetAdministratedObject, "ServiceModel/RightManagementService.svc/GetAdministratedObject"},
		{KnownRoute.SaveAdministratedObject, "ServiceModel/RightManagementService.svc/SaveAdministratedObject"},
		{KnownRoute.GetIsFileDesignMode, "ServiceModel/WorkspaceExplorerService.svc/GetIsFileDesignMode"},
		{KnownRoute.RunSpecifiedProcessVersion, "ServiceModel/ProcessEngineService.svc/RunSpecifiedProcessVersion"},
		{KnownRoute.GetCurrentUserInfo, CreatioServicePaths.GetCurrentUserInfo},
		{KnownRoute.DesignReady, "api/Probes/DesignReady"},
		{KnownRoute.CancelProcessExecution, "ServiceModel/ProcessEngineService.svc/CancelExecution"},
		{KnownRoute.GetEntityConnections, "/rest/EntityConnectionsService/GetConnections"},
		{KnownRoute.UploadPrintableTemplate, "/rest/WordReportingDesignService/UploadReportTemplate"},
		{KnownRoute.DownloadPrintableTemplate, "/rest/WordReportingDesignService/DownloadReportTemplate"},
		{KnownRoute.CreatePrintableReport, "/rest/ReportService/CreateReport"},
		{KnownRoute.GetPrintableReportFile, "/rest/ReportService/GetReportFile"},
		{KnownRoute.UpdateSysSettingDefinition, "DataService/json/SyncReply/UpdateSysSettingRequest"},
		{KnownRoute.DeleteSysSetting, "DataService/json/SyncReply/DeleteSysSettingRequest"},
		{KnownRoute.ClearSysSettingsCache, "DataService/json/SyncReply/ClearSysSettingsCacheRequest"},
		{KnownRoute.CopilotIntentCreateNewSchema, "ServiceModel/CopilotIntentSchemaDesignerService.svc/CreateNewSchema"},
		{KnownRoute.CopilotIntentGetSchema, "ServiceModel/CopilotIntentSchemaDesignerService.svc/GetSchema"},
		{KnownRoute.CopilotIntentSaveSchema, "ServiceModel/CopilotIntentSchemaDesignerService.svc/SaveSchema"},
		{KnownRoute.CopilotIntentGetActiveApiSchemas, "ServiceModel/CopilotIntentSchemaDesignerService.svc/GetActiveApiCopilotIntentSchemas"},
		{KnownRoute.EnableProcess, "ServiceModel/ProcessEngineService.svc/EnableProcess"},
		{KnownRoute.DisableProcess, "ServiceModel/ProcessEngineService.svc/DisableProcess"},
		{KnownRoute.GetUserTaskSignature, "/rest/ProcessDesignService/GetUserTaskSignature"},
	};

	private EnvironmentSettings _environmentSettings;

	#endregion

	#region Constructors: Public

	public ServiceUrlBuilder(EnvironmentSettings environmentSettings){
		environmentSettings.CheckArgumentNull(nameof(environmentSettings));
		_environmentSettings = environmentSettings;
	}

	#endregion

	#region Methods: Private

	private string CreateUrl(string route){
		bool isBase = Uri.TryCreate(_environmentSettings.Uri, UriKind.Absolute, out Uri baseUri);
		if (!isBase) {
			throw new ArgumentException("Misconfigured Url, check settings and try again ", nameof(_environmentSettings.Uri));
		}
		
		return baseUri switch {
			_ when baseUri.ToString().EndsWith('/') && route.StartsWith('/') =>$"{baseUri}{route[1..]}",
			_ when (baseUri.ToString().EndsWith('/') && !route.StartsWith('/')) 
				|| (!baseUri.ToString().EndsWith('/') && route.StartsWith('/')) 
				=> $"{baseUri}{route}",
			_ => $"{baseUri}/{route}"
		};
	}

	#endregion

	#region Methods: Public

	public string Build(string serviceEndpoint){
		return _environmentSettings.IsNetCore switch {
			true => CreateUrl(serviceEndpoint),
			false => CreateUrl(
				$"{WebAppAlias}{(serviceEndpoint.StartsWith('/') ? serviceEndpoint[1..] : serviceEndpoint)}")
		};
	}

	public string Build(KnownRoute knownRoute) => Build(KnownRoutes[knownRoute]);

	public string Build(string serviceEndpoint, EnvironmentSettings environmentSettings){
		_environmentSettings = environmentSettings;
		return _environmentSettings.IsNetCore switch {
			true => CreateUrl(serviceEndpoint),
			false => CreateUrl(
				$"{WebAppAlias}{(serviceEndpoint.StartsWith('/') ? serviceEndpoint[1..] : serviceEndpoint)}")
		};
	}

	public string Build(KnownRoute knownRoute, EnvironmentSettings environmentSettings) =>
		Build(KnownRoutes[knownRoute], environmentSettings);

	#endregion

}

#endregion
