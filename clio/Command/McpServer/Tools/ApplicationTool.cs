using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for installed-application discovery. Resolves the target environment per request
/// through <see cref="IToolCommandResolver"/> so the tool honors the mcp-http credential-passthrough
/// header (<c>X-Integration-Credentials</c>) as well as registered-environment / stdio targets, and
/// executes under the per-tenant lock and in-flight guard (FR-05, ENG-93347).
/// </summary>
[McpServerToolType]
public sealed class ApplicationGetListTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationListService applicationListService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for listing installed applications.
	/// </summary>
	internal const string ApplicationGetListToolName = "list-apps";

	/// <summary>
	/// Returns installed applications from the requested Creatio environment as structured JSON.
	/// </summary>
	[McpServerTool(Name = ApplicationGetListToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	// RequiresClientRequests = None, not Progress: unlike every other tool in this file this method takes no
	// McpServer / RequestContext parameter and runs no McpProgressHeartbeat, so it has no channel to emit
	// notifications/progress on. (The Stage 0 inventory listed it as progress-streaming; the code does not.)
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	// ENG-95885: listing the applications of the active environment is a natural no-arguments call, so an
	// empty {} payload is accepted (the normalizer synthesizes the empty args wrapper) instead of failing
	// with a missing-parameter error the agent then has to reverse-engineer.
	[McpAcceptsEmptyArguments]
	[Description("Gets list of all applications from Creatio through backend MCP.")]
	public ApplicationListResponse ApplicationGetList(
		[Description("Parameters: environment-name (required unless credential passthrough supplies the tenant)")]
		[Required]
		ApplicationGetListArgs args) {
		EnvironmentOptions options = new() { Environment = args.EnvironmentName };
		// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
		// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
		return ExecuteWithCleanLog(options, () => {
			try {
				EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
				return ApplicationToolHelper.CreateListResponse(
					applicationListService.GetApplications(settings, null, null)
						.Select(application => new ApplicationListItemResult(
							application.Id.ToString(),
							application.Name,
							application.Code,
							application.Version))
						.ToList());
			} catch (Exception ex) {
				return ApplicationToolHelper.CreateListErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
			}
		});
	}
}

/// <summary>
/// MCP tool surface for application context reads. Resolves the target environment per request
/// through <see cref="IToolCommandResolver"/> so the tool honors the mcp-http credential-passthrough
/// header (<c>X-Integration-Credentials</c>) as well as registered-environment / stdio targets, and
/// executes under the per-tenant lock and in-flight guard (FR-05, ENG-93347).
/// </summary>
[McpServerToolType]
public sealed class ApplicationGetInfoTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationInfoService applicationInfoService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for reading structured application info.
	/// </summary>
	internal const string ApplicationGetInfoToolName = "get-app-info";

	/// <summary>
	/// Returns primary package and runtime entity metadata for an installed application.
	/// </summary>
	[McpServerTool(Name = ApplicationGetInfoToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Gets installed app identity, package, and entities from Creatio; each entity includes virtual. "
		+ "Each entity column round-trips into sync-schemas update-entity as-is — send the same column object back and add an 'action' verb (modify/remove); "
		+ "no field renaming needed, and no separate get-tool-contract call is required to learn the write shape. "
		+ "Long-running: streams notifications/progress while working — await completion and do not retry on a perceived timeout.")]
	public async Task<ApplicationContextResponse> ApplicationGetInfo(
		[Description("Parameters: environment-name (required unless passthrough), id or code (exactly one required)")]
		[Required]
		ApplicationGetInfoArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		try {
			bool hasId = !string.IsNullOrWhiteSpace(args.Id);
			bool hasCode = !string.IsNullOrWhiteSpace(args.Code);
			if (hasId == hasCode) {
				throw new ArgumentException("Provide exactly one identifier: id or code.");
			}

			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
			// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
			// It runs INSIDE the heartbeat work delegate so the lock is held on the worker thread for the
			// whole synchronous backend call and never across an await.
			ApplicationInfoResult result = await McpProgressHeartbeat.RunWithProgressAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ApplicationGetInfoToolName,
				() => ExecuteWithCleanLog(options, () => {
					EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
					return applicationInfoService.GetApplicationInfo(settings, args.Id, args.Code);
				}),
				cancellationToken).ConfigureAwait(false);
			return ApplicationToolHelper.CreateContextResponse(ApplicationToolResultMapper.Map(result));
		} catch (Exception ex) {
			return ApplicationToolHelper.CreateContextErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
		}
	}
}

/// <summary>
/// MCP tool surface for application creation. Resolves the target environment per request
/// through <see cref="IToolCommandResolver"/> so the tool honors the mcp-http credential-passthrough
/// header (<c>X-Integration-Credentials</c>) as well as registered-environment / stdio targets, and
/// executes under the per-tenant lock and in-flight guard (FR-05, ENG-93347). The settings-based
/// <see cref="IApplicationCreateService"/> overload routes the WHOLE nested call graph — including
/// the caption-culture resolution and the timeout/polling readback — to the resolved tenant.
/// </summary>
[McpServerToolType]
public sealed class ApplicationCreateTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationCreateService applicationCreateService,
	IApplicationCreateEnrichmentService enrichmentService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for creating Creatio applications.
	/// </summary>
	internal const string ApplicationCreateToolName = "create-app";

	/// <summary>
	/// Creates a Creatio application and returns the same structured payload as get-app-info.
	/// </summary>
	[McpServerTool(Name = ApplicationCreateToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Creates a new application in Creatio through backend MCP and returns installed application identity plus the created package and entity context. The default template creates a starter section with its entity and pages; for an app that needs neither a section nor a home page pass template-code EmptyApp, and when that is unclear ask the user first. Places the section or home page the template creates in `My applications`, visible to System administrators only — settle placement and audience BEFORE this call; see get-guidance name=workplaces. Long-running: streams notifications/progress while working — await completion and do not retry on a perceived timeout. Then clears the menu cache of clio's own server session; a failed clear is reported in `warnings`, not as a failure. Other sessions keep the old menu: an open browser tab refreshes only if its websocket was connected at the moment of the change, so a success also returns `next-step`, the call to run inside a tab that still shows the old menu after a reload. Never clear Redis for this.")]
	public async Task<ApplicationContextResponse> ApplicationCreate(
		[Description("Parameters: environment-name (required unless passthrough); name, code (required); template-code (optional, defaults to AppFreedomUI; decides what is created, see the field); description, icon-background, icon-id, client-type-id, with-mobile-pages (optional, defaults to true; set false for a web-only app to skip mobile pages)")]
		[Required]
		ApplicationCreateArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		try {
			ValidateCreateArgs(args);
			string effectiveTemplateCode = string.IsNullOrWhiteSpace(args.TemplateCode) ? "AppFreedomUI" : args.TemplateCode.Trim();
			ApplicationOptionalTemplateData? optionalTemplateData = ApplicationToolHelper.ParseOptionalTemplateData(args.OptionalTemplateDataJson);
			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			if (args.ResolveOnly == true) {
				// Same validation as the real call (above and in the service), then the service's own name/code
				// resolution with the site's SchemaNamePrefix. No Data Forge probe and no write.
				ResolvedCreationIdentity identity = ExecuteWithCleanLog(options, () =>
					applicationCreateService.ResolveIdentity(
						_commandResolver.Resolve<EnvironmentSettings>(options),
						new ApplicationCreateRequest(args.Name, args.Code, args.Description, effectiveTemplateCode,
							args.IconId, args.IconBackground, args.ClientTypeId, optionalTemplateData, args.WithMobilePages)));
				return new ApplicationContextResponse(
					true,
					SchemaNamePrefix: identity.SchemaNamePrefix,
					NextStep: ResolveOnlyNextStep,
					ResolvedCode: identity.Code,
					ResolvedName: identity.Name);
			}
			// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
			// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
			// It runs INSIDE the heartbeat work delegate so the lock is held on the worker thread for the
			// whole synchronous backend call and never across an await.
			(ApplicationDataForgeResult dataForge, ApplicationInfoResult result) = await McpProgressHeartbeat.RunWithProgressAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ApplicationCreateToolName,
				reportStage => ExecuteWithCleanLog(options, () => {
					// Resolve the tenant FIRST: mixed header + environment-name input is rejected here by
					// the resolver's transport policy before ANY Creatio-reaching call in the graph (AC-06),
					// including the class-(b) Data Forge enrichment probe below (which routes itself through
					// the resolver and stays unchanged — ENG-93347 AC-05).
					reportStage("enriching application model");
					EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
					ApplicationDataForgeResult forge = enrichmentService.Enrich(
						args,
						optionalTemplateData,
						cancellationToken);
					ApplicationInfoResult created = applicationCreateService.CreateApplication(
						settings,
						new ApplicationCreateRequest(
							args.Name,
							args.Code,
							args.Description,
							effectiveTemplateCode,
							args.IconId,
							args.IconBackground,
							args.ClientTypeId,
							optionalTemplateData,
							args.WithMobilePages),
							reportStage);
					// CreateApp's template stores its Name column with copying off (APD-20255). The column manager
					// is bound to the environment, so it is resolved for this call's tenant like the settings above.
					reportStage("switching on column copying");
					created = SwitchOnColumnCopying(created, optionalTemplateData, options);
					return (forge, created);
				}),
				cancellationToken).ConfigureAwait(false);
			return ApplicationToolHelper.CreateContextResponse(
				ApplicationToolResultMapper.Map(result),
				dataForge);
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			// The shared DataForgeEnrichmentBuilder rethrows only genuine caller-token cancellation (review
			// #1143 follow-up); that must propagate as MCP cancellation instead of being converted into a
			// normal ApplicationContextResponse error by the broad catch below.
			throw;
		} catch (Exception ex) {
			return ApplicationToolHelper.CreateContextErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
		}
	}

	// The application exists by now, so nothing here may turn the answer into a failure: a step that cannot even be
	// resolved is reported the same way as one that fails.
	private ApplicationInfoResult SwitchOnColumnCopying(ApplicationInfoResult created,
		ApplicationOptionalTemplateData? optionalTemplateData, EnvironmentOptions options) {
		try {
			return _commandResolver.Resolve<ICreatedAppColumnCopying>(options)
				.SwitchOnCopying(created, optionalTemplateData, options);
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			string mainEntityName = created.Entities?.FirstOrDefault()?.Name ?? created.ApplicationCode ?? "the main object";
			return created with {
				Warnings = [.. created.Warnings ?? [], CreatedAppColumnCopying.BuildWarning(
					created.PackageName, mainEntityName, exception.Message)]
			};
		}
	}

	internal const string ResolveOnlyNextStep =
		"resolve-only: nothing was created. Send the same call without resolve-only to create it.";

	private static readonly string[] KnownTemplates = [
		"AppFreedomUI", "AppFreedomUIv2", "AppWithHomePage", "EmptyApp"
	];

	private static void ValidateCreateArgs(ApplicationCreateArgs args) {
		// ENG-103025: a probe with {} or without a name or code is answered with the required arguments and a
		// minimal valid call instead of a bare "name is required."
		if (args is null) {
			throw new ArgumentException(ToolMiniContract.ForCreateApp([]));
		}

		List<string> missing = [];
		if (string.IsNullOrWhiteSpace(args.Name)) {
			missing.Add("name");
		}

		if (string.IsNullOrWhiteSpace(args.Code)) {
			missing.Add("code");
		}

		if (missing.Count > 0) {
			// The leading sentence is the refusal create-app always gave; the mini-contract only follows it.
			throw new ArgumentException($"{missing[0]} is required. {ToolMiniContract.ForCreateApp(missing)}");
		}

		ApplicationCreateService.EnsureNameLength(args.Name);

		string effectiveTemplate = string.IsNullOrWhiteSpace(args.TemplateCode) ? "AppFreedomUI" : args.TemplateCode.Trim();
		if (!KnownTemplates.Contains(effectiveTemplate, StringComparer.OrdinalIgnoreCase)) {
			string available = string.Join(", ", KnownTemplates);
			throw new ArgumentException(
				$"Unknown template-code '{args.TemplateCode}'. " +
				$"Use the technical template name, not the display name. " +
				$"Known templates: {available}. Omit template-code to use the default AppFreedomUI.");
		}

		if (!string.IsNullOrWhiteSpace(args.IconBackground)) {
			ApplicationSectionColorPalette.ValidateOrThrow(args.IconBackground.Trim());
		}

		if (args.TitleLocalizations is not null ||
			args.DescriptionLocalizations is not null ||
			args.CaptionLocalizations is not null ||
			args.NameLocalizations is not null) {
			throw new ArgumentException(
				"create-app is scalar-only. Do not send title-localizations, description-localizations, caption-localizations, or name-localizations.");
		}
	}
}

/// <summary>
/// MCP tool surface for creating a section inside an existing application. Resolves the target
/// environment per request through <see cref="IToolCommandResolver"/> so the tool honors the mcp-http
/// credential-passthrough header (<c>X-Integration-Credentials</c>) as well as registered-environment
/// / stdio targets, and executes under the per-tenant lock and in-flight guard (FR-05, ENG-93347).
/// The settings-based <see cref="IApplicationSectionCreateService"/> overload routes the WHOLE nested
/// call graph — including both caption-culture resolutions and both application-info reads — to the
/// resolved tenant.
/// </summary>
[McpServerToolType]
public sealed class ApplicationSectionCreateTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationSectionCreateService applicationSectionCreateService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for creating sections in existing Creatio applications.
	/// </summary>
	internal const string ApplicationSectionCreateToolName = "create-app-section";

	/// <summary>
	/// Section-insert budget (ms) used when the call runs behind the MCP response deadline. Far
	/// larger than the synchronous-path 90 s default so the backend section generation — which can
	/// exceed the client's hard request ceiling on a cold/large stand (ENG-91316) — completes in the
	/// background after the tool has already returned an "in-progress, poll" envelope.
	/// </summary>
	internal const int BackgroundInsertTimeoutMs = 600_000;

	/// <summary>
	/// Per-request readback budget (ms) for the background/MCP path. Because the continuation runs
	/// detached on <c>Task.Run(work, CancellationToken.None)</c> — designed to outlive both the response
	/// deadline and a client disconnect — a success-path readback that Creatio accepts but never answers
	/// would otherwise hold a thread-pool worker and HTTP connection for the life of the long-lived server
	/// process. Bounding each readback HTTP call (mirrors the 30 s recovery-readback budget) caps that:
	/// a wedged readback is abandoned and the agent verifies via <c>list-app-sections</c> regardless (ENG-91316).
	/// </summary>
	internal const int BackgroundReadbackTimeoutMs = 30_000;

	/// <summary>
	/// Creates a section in an existing Creatio application and returns structured readback data.
	/// </summary>
	[McpServerTool(Name = ApplicationSectionCreateToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	// One of the five long-running starters: minutes-long, streams progress, and returns an in-progress
	// envelope past the response deadline while the work continues. It has NO operation registry (ADR rule 5,
	// OQ-4), so the worker that serves it must survive the response and be reaped by a private completion
	// signal, not by a status poll.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.Sticky,
		OperationFamily = McpToolOperationFamily.AppSectionCreate,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillExtended,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None,
		StartsOperation = true)]
	[Description("Creates a section inside an existing application in Creatio through backend MCP and returns structured section, entity, and page readback data. Long-running: streams notifications/progress while working and, once the MCP response deadline passes (45 s by default, less than one insert takes), answers in-progress as below; do not retry on a perceived timeout. Create sections in one app SEQUENTIALLY — do not fan out parallel create-app-section calls against the same app; each insert takes ~90-100 s and overlapping inserts contend server-side. clio serializes creations per app in-process and auto-retries a detail-less InsertQuery rejection (error-class=contention) once with verification, but you should still create one section at a time. If the response is bounded by a deadline before the work finishes it returns error-class=creatio-timeout with section-created=in-progress: the section is still being created server-side — do NOT retry create-app-section (that would duplicate it) and do NOT fall back to create-page; instead poll list-app-sections / get-app-info until the section and its <Code>_ListPage / <Code>_FormPage appear. On failure the response carries error-class (transport | creatio-timeout | server-error | contention), section-created (true | false | unknown | in-progress), and retry-guidance — follow that guidance instead of blind retries. Then clears the menu cache of clio's own server session; a failed clear is reported in `warnings` of a completed answer, not as a failure (an in-progress answer cannot report it). Other sessions keep the old menu: an open browser tab refreshes only if its websocket was connected at the moment of the change, so a success and an in-progress answer also return `next-step`, the call to run inside a tab that still shows the old menu after a reload. Never clear Redis for this. Creatio chooses the application's current package for the section. Read `warnings` for a new package, a mismatch with the requested package, or an unconfirmed landing package. An unconfirmed package is reported from the prediction when available. Otherwise `package-u-id` / `package-name` are empty and the create still succeeds. Pass optional `package-name` to require a package: clio checks the prediction again before submitting the insert and refuses a mismatch or an uncertain prediction. clio never switches the current package.")]
	public async Task<ApplicationSectionContextResponse> ApplicationSectionCreate(
		[Description("Parameters: environment-name, application-code, caption (required); description, entity-schema-name, code, icon-background, with-mobile-pages (optional). entity-schema-name must reference an existing object (validated before creation); several sections may target the same object, so reuse is allowed. The section code is generated from the caption; a non-Latin caption (for example 'Контакти') cannot produce a valid Latin code, so pass an explicit code such as code='Contacts'. If the object does not exist, creation fails with a 'does not exist' error; a detail-less InsertQuery rejection is classified error-class=contention — the server gives no detail, so it may be parallel creation OR a server-side rejection; clio verifies and auto-retries once, so create sections sequentially, run list-app-sections to confirm absence, and if a single sequential create still fails treat it as a server-side issue (check clio healthcheck / server logs).")]
		[Required]
		ApplicationSectionCreateArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		try {
			ValidateSectionCreateArgs(args);
			string resolvedIconBackground = args.IconBackground;
			// Resolve a supplied color with elicitation disabled (server: null): an unknown value fails
			// fast instead of prompting a client that may advertise elicitation but never answer. A
			// missing color is left for the service to assign a default.
			if (!string.IsNullOrWhiteSpace(resolvedIconBackground)) {
				resolvedIconBackground = await SectionIconPalette.ResolveAsync(
					server: null, args.IconBackground, args.Caption, cancellationToken).ConfigureAwait(false);
			}
			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			if (args.ResolveOnly == true) {
				// Same validation as the real call (above and in the service), then the service's own section-code
				// resolution with the site's SchemaNamePrefix. The application is not looked up and nothing is written.
				ResolvedCreationIdentity identity = ExecuteWithCleanLog(options, () =>
					applicationSectionCreateService.ResolveSectionIdentity(
						_commandResolver.Resolve<EnvironmentSettings>(options),
						new ApplicationSectionCreateRequest(args.ApplicationCode, args.Caption, args.Description,
							args.EntitySchemaName, args.WithMobilePages, resolvedIconBackground, args.CaptionCulture,
							args.Code, args.PackageName)));
				return new ApplicationSectionContextResponse(
					true,
					NextStep: ApplicationCreateTool.ResolveOnlyNextStep,
					ResolvedCode: identity.Code,
					SchemaNamePrefix: identity.SchemaNamePrefix);
			}
			// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
			// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
			// It runs INSIDE the heartbeat work delegate so the lock is held on the worker thread for the
			// whole synchronous backend call and never across an await.
			ApplicationSectionCreateResult result = await McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ApplicationSectionCreateToolName,
				(reportStage, _) => {
					// No completion signal is sent from here. This delegate runs on the detached, past-deadline
					// continuation, so it IS where a create-app-section's work ends — but it is not where the
					// CALL ends, and the argument validation above returns without ever reaching it, which
					// stranded the sticky worker. WorkerOperationCompletionSignal's choke point emits the private
					// signal (ADR rule 5) around every exit, and the heartbeat helper leases this delegate so a
					// past-deadline creation is not read as finished. OQ-4 stays resolved in favour of the signal
					// ALONE: create-app-section gains no operation registry, because a registry with no status
					// tool is unobservable state, and the observation path it would duplicate already exists and
					// is the one the shipped [Description] names (poll list-app-sections / get-app-info).
					return ExecuteWithCleanLog(options, () => {
						// Resolve the tenant FIRST: mixed header + environment-name input is rejected here by
						// the resolver's transport policy before ANY Creatio-reaching call in the graph (AC-07).
						EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
						return applicationSectionCreateService.CreateSection(
							settings,
							new ApplicationSectionCreateRequest(
								args.ApplicationCode,
								args.Caption,
								args.Description,
								args.EntitySchemaName,
								args.WithMobilePages,
								resolvedIconBackground,
								args.CaptionCulture,
								args.Code,
								args.PackageName),
							BackgroundInsertTimeoutMs,
							BackgroundReadbackTimeoutMs,
							enableContentionRetry: true,
							reportStage: reportStage);
					});
				},
				deadline: null,
				cancellationToken: cancellationToken).ConfigureAwait(false);
			return ApplicationToolHelper.CreateSectionContextResponse(ApplicationToolResultMapper.Map(result));
		} catch (McpResponseDeadlineExceededException) {
			return ApplicationToolHelper.CreateSectionInProgressResponse(args.Caption, args.Code,
				TryBuildBrowserSessionNote(args.EnvironmentName));
		} catch (ApplicationSectionCreateException ex) {
			return ApplicationToolHelper.CreateSectionContextErrorResponse(ex);
		} catch (Exception ex) {
			return ApplicationToolHelper.CreateSectionContextErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
		}
	}

	// Since the 45 s response deadline (ENG-102333) most creations answer in-progress, and that answer used to drop
	// the browser-tab instruction only a completed answer carried. The instruction needs nothing from the creation,
	// so it is built here; a failure to build it leaves it out rather than failing a valid in-progress answer.
	private string? TryBuildBrowserSessionNote(string environmentName) {
		try {
			(EnvironmentSettings settings, INavigationCacheResetter resetter) = _commandResolver
				.ResolvePair<EnvironmentSettings, INavigationCacheResetter>(new EnvironmentOptions {
					Environment = environmentName
				});
			return settings is null || resetter is null ? null : resetter.BuildBrowserSessionNote(settings);
		} catch (Exception) {
			return null;
		}
	}

	private static void ValidateSectionCreateArgs(ApplicationSectionCreateArgs args) {
		if (string.IsNullOrWhiteSpace(args.ApplicationCode)) {
			throw new ArgumentException("application-code is required.");
		}

		if (string.IsNullOrWhiteSpace(args.Caption)) {
			throw new ArgumentException("caption is required.");
		}

		if (args.TitleLocalizations is not null ||
			args.DescriptionLocalizations is not null ||
			args.CaptionLocalizations is not null ||
			args.NameLocalizations is not null) {
			throw new ArgumentException(
				"create-app-section is scalar-only. Do not send title-localizations, description-localizations, caption-localizations, or name-localizations.");
		}
	}
}

/// <summary>
/// MCP tool surface for updating metadata of a section inside an existing application. Resolves the
/// target environment per request through <see cref="IToolCommandResolver"/> so the tool honors the
/// mcp-http credential-passthrough header (<c>X-Integration-Credentials</c>) as well as
/// registered-environment / stdio targets, and executes under the per-tenant lock and in-flight guard
/// (FR-05, ENG-93347). The settings-based <see cref="IApplicationSectionUpdateService"/> overload
/// routes the nested call graph — the profile-culture resolution and the application-info read — to
/// the resolved tenant.
/// </summary>
[McpServerToolType]
public sealed class ApplicationSectionUpdateTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationSectionUpdateService applicationSectionUpdateService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for updating sections in existing Creatio applications.
	/// </summary>
	internal const string ApplicationSectionUpdateToolName = "update-app-section";

	/// <summary>
	/// Updates metadata of a section in an existing Creatio application and returns structured before and after readback data.
	/// </summary>
	[McpServerTool(Name = ApplicationSectionUpdateToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Updates metadata of a section inside an existing application in Creatio through backend MCP and returns structured section readback data before and after the update. To add or change the section title in another language, send caption with caption-culture (for example es-ES); translations in other languages are kept. Long-running: streams notifications/progress while working — await completion and do not retry on a perceived timeout. Then clears the menu cache of clio's own server session; a failed clear is reported in `warnings`, not as a failure. Other sessions keep the old menu: an open browser tab refreshes only if its websocket was connected at the moment of the change, so a success also returns `next-step`, the call to run inside a tab that still shows the old menu after a reload. Never clear Redis for this.")]
	public async Task<ApplicationSectionUpdateContextResponse> ApplicationSectionUpdate(
		[Description("Parameters: environment-name (required unless passthrough), application-code, section-code (required); caption, description, icon-id, icon-background (optional partial update fields); caption-culture (optional, requires caption: the culture the caption is written in)")]
		[Required]
		ApplicationSectionUpdateArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		try {
			ValidateSectionUpdateArgs(args);
			string resolvedIconBackground = args.IconBackground;
			// Resolve a supplied color with elicitation disabled (server: null) so an unknown value
			// fails fast instead of prompting a client that may never answer.
			if (!string.IsNullOrWhiteSpace(resolvedIconBackground)) {
				resolvedIconBackground = await SectionIconPalette.ResolveAsync(
					server: null, args.IconBackground, args.Caption ?? args.SectionCode, cancellationToken).ConfigureAwait(false);
			}
			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
			// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
			// It runs INSIDE the heartbeat work delegate so the lock is held on the worker thread for the
			// whole synchronous backend call and never across an await.
			ApplicationSectionUpdateResult result = await McpProgressHeartbeat.RunWithProgressAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ApplicationSectionUpdateToolName,
				() => ExecuteWithCleanLog(options, () => {
					// Resolve the tenant FIRST: mixed header + environment-name input is rejected here by
					// the resolver's transport policy before ANY Creatio-reaching call (AC-05). The service reads
					// SysCulture for caption-culture through its own client of THIS tenant, so no catalog is resolved here.
					EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
					return applicationSectionUpdateService.UpdateSection(
						settings,
						new ApplicationSectionUpdateRequest(
							args.ApplicationCode,
							args.SectionCode,
							args.Caption,
							args.Description,
							args.IconId,
							resolvedIconBackground,
							args.CaptionCulture));
				}),
				cancellationToken).ConfigureAwait(false);
			return ApplicationToolHelper.CreateSectionUpdateContextResponse(ApplicationToolResultMapper.Map(result));
		} catch (Exception ex) {
			return ApplicationToolHelper.CreateSectionUpdateContextErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
		}
	}

	private static void ValidateSectionUpdateArgs(ApplicationSectionUpdateArgs args) {
		if (string.IsNullOrWhiteSpace(args.ApplicationCode)) {
			throw new ArgumentException("application-code is required.");
		}

		if (string.IsNullOrWhiteSpace(args.SectionCode)) {
			throw new ArgumentException("section-code is required.");
		}

		if (args.TitleLocalizations is not null ||
			args.DescriptionLocalizations is not null ||
			args.CaptionLocalizations is not null ||
			args.NameLocalizations is not null) {
			throw new ArgumentException(
				"update-app-section is scalar-only. Do not send title-localizations, description-localizations, caption-localizations, or name-localizations.");
		}

		bool hasCaption = args.Caption is not null;
		bool hasDescription = args.Description is not null;
		bool hasIconId = args.IconId is not null;
		bool hasIconBackground = args.IconBackground is not null;
		if (!hasCaption && !hasDescription && !hasIconId && !hasIconBackground) {
			throw new ArgumentException("Provide at least one mutable field: caption, description, icon-id, or icon-background.");
		}
	}
}

/// <summary>
/// MCP tool surface for deleting a section from an existing application. Resolves the target
/// environment per request through <see cref="IToolCommandResolver"/> so the tool honors the
/// mcp-http credential-passthrough header (<c>X-Integration-Credentials</c>) as well as
/// registered-environment / stdio targets, and executes under the per-tenant lock and in-flight
/// guard (FR-05, ENG-93347). The settings-based <see cref="IApplicationSectionDeleteService"/>
/// overload routes the nested <c>FindApplicationId</c> call to the resolved tenant.
/// </summary>
[McpServerToolType]
public sealed class ApplicationSectionDeleteTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationSectionDeleteService applicationSectionDeleteService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for deleting sections from existing Creatio applications.
	/// </summary>
	internal const string ApplicationSectionDeleteToolName = "delete-app-section";

	/// <summary>
	/// Deletes a section from an existing Creatio application and returns structured readback of the deleted section.
	/// </summary>
	[McpServerTool(Name = ApplicationSectionDeleteToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Deletes a section from an existing application in Creatio through backend MCP and returns structured deleted-section readback data. Uses declared page UIds, never a name prefix; preserves unowned auxiliary schemas and the entity unless explicitly opted in. Consult get-guidance name=existing-app-maintenance before deletion. Deletes the section ITSELF, from EVERY workplace; to remove it from one workplace only, see get-guidance name=workplaces. Long-running: streams notifications/progress while working — await completion and do not retry on a perceived timeout.")]
	public async Task<ApplicationSectionDeleteContextResponse> ApplicationSectionDelete(
		[Description("Parameters: environment-name (required unless passthrough), application-code, section-code (all required)")]
		[Required]
		ApplicationSectionDeleteArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		try {
			ValidateSectionDeleteArgs(args);
			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
			// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
			// It runs INSIDE the heartbeat work delegate so the lock is held on the worker thread for the
			// whole synchronous backend call and never across an await.
			ApplicationSectionDeleteResult result = await McpProgressHeartbeat.RunWithProgressAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ApplicationSectionDeleteToolName,
				() => ExecuteWithCleanLog(options, () => {
					// Resolve the tenant FIRST: mixed header + environment-name input is rejected here by
					// the resolver's transport policy before ANY Creatio-reaching call (AC-04).
					EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
					return applicationSectionDeleteService.DeleteSection(
						settings,
						new ApplicationSectionDeleteRequest(
							args.ApplicationCode,
							args.SectionCode,
							args.DeleteEntitySchema ?? false));
				}),
				cancellationToken).ConfigureAwait(false);
			return ApplicationToolHelper.CreateSectionDeleteContextResponse(ApplicationToolResultMapper.Map(result));
		} catch (Exception ex) {
			return ApplicationToolHelper.CreateSectionDeleteContextErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
		}
	}

	private static void ValidateSectionDeleteArgs(ApplicationSectionDeleteArgs args) {
		if (string.IsNullOrWhiteSpace(args.ApplicationCode)) {
			throw new ArgumentException("application-code is required.");
		}

		if (string.IsNullOrWhiteSpace(args.SectionCode)) {
			throw new ArgumentException("section-code is required.");
		}
	}
}

/// <summary>
/// MCP tool surface for listing sections of an existing Creatio application. Resolves the target
/// environment per request through <see cref="IToolCommandResolver"/> so the tool honors the
/// mcp-http credential-passthrough header (<c>X-Integration-Credentials</c>) as well as
/// registered-environment / stdio targets, and executes under the per-tenant lock and in-flight
/// guard (FR-05, ENG-93347). The settings-based <see cref="IApplicationSectionGetListService"/>
/// overload routes the nested <c>FindApplicationId</c> call to the resolved tenant.
/// </summary>
[McpServerToolType]
public sealed class ApplicationSectionGetListTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IApplicationSectionGetListService applicationSectionGetListService)
	: BaseTool<EnvironmentOptions>(null, logger, commandResolver) {

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>
	/// Stable MCP tool name for listing sections of existing Creatio applications.
	/// </summary>
	internal const string ApplicationSectionGetListToolName = "list-app-sections";

	/// <summary>
	/// Returns all sections of an existing Creatio application.
	/// </summary>
	[McpServerTool(Name = ApplicationSectionGetListToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Gets the list of sections inside an existing application in Creatio through backend MCP and returns structured section list data. Long-running: streams notifications/progress while working — await completion and do not retry on a perceived timeout.")]
	public async Task<ApplicationSectionListContextResponse> ApplicationSectionGetList(
		[Description("Parameters: application-code (required); environment-name (required unless passthrough)")]
		[Required]
		ApplicationSectionGetListArgs args,
		global::ModelContextProtocol.Server.McpServer server,
		RequestContext<CallToolRequestParams> requestContext,
		CancellationToken cancellationToken = default) {
		try {
			if (string.IsNullOrWhiteSpace(args.ApplicationCode)) {
				throw new ArgumentException("application-code is required.");
			}

			EnvironmentOptions options = new() { Environment = args.EnvironmentName };
			// ExecuteWithCleanLog(options, ...) — the OPTIONS-AWARE overload — keys the execution lock and
			// the session-container in-flight guard off THIS call's tenant (FR-05), not the shared fallback.
			// It runs INSIDE the heartbeat work delegate so the lock is held on the worker thread for the
			// whole synchronous backend call and never across an await.
			ApplicationSectionGetListResult result = await McpProgressHeartbeat.RunWithProgressAsync(
				server,
				requestContext?.Params?.ProgressToken,
				ApplicationSectionGetListToolName,
				() => ExecuteWithCleanLog(options, () => {
					// Resolve the tenant FIRST: mixed header + environment-name input is rejected here by
					// the resolver's transport policy before ANY Creatio-reaching call (AC-04).
					EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(options);
					return applicationSectionGetListService.GetSections(
						settings,
						new ApplicationSectionGetListRequest(args.ApplicationCode));
				}),
				cancellationToken).ConfigureAwait(false);
			return ApplicationToolHelper.CreateSectionListContextResponse(ApplicationToolResultMapper.Map(result));
		} catch (Exception ex) {
			return ApplicationToolHelper.CreateSectionListContextErrorResponse(SensitiveErrorTextRedactor.Redact(ex.Message));
		}
	}
}
