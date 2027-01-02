using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.Package;
using Clio.UserEnvironment;
using CommandLine;

namespace Clio.Command;
	
/// <summary>
/// CLI options for creating a section inside an existing installed application.
/// </summary>
[Verb("create-app-section", HelpText = "Create a section inside an existing installed application")]
public sealed class CreateAppSectionOptions : EnvironmentOptions {
	[Option("application-code", Required = true, HelpText = "Installed application code")]
	public string ApplicationCode { get; set; } = string.Empty;

	[Option("caption", Required = true, HelpText = "Section caption")]
	public string Caption { get; set; } = string.Empty;

	[Option("description", Required = false, HelpText = "Section description")]
	public string? Description { get; set; }

	[Option("entity-schema-name", Required = false, HelpText = "Existing entity schema name")]
	public string? EntitySchemaName { get; set; }

	[Option("code", Required = false, HelpText = "Explicit section code (Latin identifier). When omitted, the code is generated from the caption; required when the caption has no Latin letters or digits (for example a non-Latin caption such as \"Контакти\").")]
	public string? Code { get; set; }

	[Option("icon-background", Required = false, HelpText = "Icon background color in #RRGGBB format, e.g. #1F5F8B. Defaults to a random color when omitted.")]
	public string? IconBackground { get; set; }

	[Option("with-mobile-pages", Required = false, Default = "true", HelpText = "Create mobile pages in addition to web pages (default: true)")]
	public string? WithMobilePagesValue { get; set; }

	[Option("caption-culture", Required = false, HelpText = "Override the culture used when displaying the created section caption (e.g. en-US, uk-UA). Precedence: this override > the connected user's profile culture > en-US. The stored section caption itself is localized server-side under the connected user's profile.")]
	public string? CaptionCulture { get; set; }

	/// <summary>Gets or sets the optional package that must match the predicted target before section creation.</summary>
	[Option("package-name", Required = false, HelpText = "Package the section must land in. Creatio always creates a section in the application's current package; when that is not this package, or cannot be predicted, the command refuses before any change. clio never changes the application's current package.")]
	public string? PackageName { get; set; }

	public bool WithMobilePages {
		get => string.Equals(WithMobilePagesValue ?? "true", "true", StringComparison.OrdinalIgnoreCase);
		set => WithMobilePagesValue = value ? "true" : "false";
	}

	internal static void ValidateMobilePagesOption(string? value) {
		if (value is null) return;
		if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) {
			throw new ArgumentException($"Invalid value '{value}' for --with-mobile-pages. Allowed values: true, false.");
		}
	}
}

/// <summary>
/// Creates a section inside an existing installed application and returns structured readback data.
/// </summary>
public interface IApplicationSectionCreateService {
	/// <summary>
	/// Creates a section inside an existing installed application in the specified environment.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Section creation request payload.</param>
	/// <param name="insertTimeoutMsOverride">
	/// Optional override (in milliseconds) for the section-insert budget. When the call runs behind
	/// an MCP response deadline that continues the work in the background, the caller passes a
	/// generous budget so the insert is not aborted at the default 90 s and the section actually
	/// commits server-side (ENG-91316). When <see langword="null"/> the budget falls back to
	/// <c>CLIO_CREATE_SECTION_TIMEOUT_SECONDS</c> or the 90 s default.
	/// </param>
	/// <param name="readbackTimeoutMsOverride">
	/// Optional per-request override (in milliseconds) for the post-insert success readback. When the
	/// call runs behind an MCP response deadline that continues the work in the background, the caller
	/// passes a finite budget so a wedged readback (one Creatio accepts but never answers) cannot hold a
	/// thread-pool worker and HTTP connection for the life of the long-lived server process (ENG-91316).
	/// When <see langword="null"/> (the synchronous CLI path) the readback keeps its
	/// <see cref="Timeout.Infinite"/> default; non-positive values fall through to that default too.
	/// </param>
	/// <param name="enableContentionRetry">
	/// When <see langword="true"/> a detail-less <c>InsertQuery failed</c> rejection whose section is
	/// verified absent triggers exactly one automatic retry (after a short backoff). This is the
	/// cross-caller-contention path — the MCP/background tool, where several <c>create-app-section</c>
	/// calls can target the same application in one process. When <see langword="false"/> (the default,
	/// used by the bare synchronous CLI verb, which runs one command per process and never contends
	/// in-process) the retry is skipped and a verified-absent detail-less rejection fails fast.
	/// </param>
	/// <param name="reportStage">
	/// Optional callback invoked with a short human-readable marker at each internal stage boundary
	/// (load application info, create section, load created section). Additive and side-effect-free;
	/// when <see langword="null"/> no markers are emitted, so CLI callers are unaffected.
	/// </param>
	/// <returns>Structured data for the created section, entity, and pages.</returns>
	ApplicationSectionCreateResult CreateSection(string environmentName, ApplicationSectionCreateRequest request,
		int? insertTimeoutMsOverride = null, int? readbackTimeoutMsOverride = null,
		bool enableContentionRetry = false, Action<string>? reportStage = null);

	/// <summary>
	/// Creates a section against an already-resolved environment. Behaves identically to
	/// <see cref="CreateSection(string, ApplicationSectionCreateRequest, int?, int?, bool, Action{string})"/> except it never
	/// consults <see cref="Clio.UserEnvironment.ISettingsRepository"/> — the caller supplies the settings
	/// directly (e.g. an MCP passthrough tenant resolved from the credentials of the call) — and every nested call it
	/// makes (BOTH caption-culture resolutions — the readback-culture and profile-validation sites — and
	/// BOTH application-info reads — the pre-insert validation and the polling readback) uses the
	/// settings-based overloads of <see cref="Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver"/>
	/// and <see cref="IApplicationInfoService"/>, never the name-based ones (ENG-93347, ADR OQ-01 c1 rule).
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="request">Section creation request payload.</param>
	/// <param name="insertTimeoutMsOverride">Optional override (ms) for the section-insert budget; see the name-based overload.</param>
	/// <param name="readbackTimeoutMsOverride">Optional override (ms) for the post-insert readback; see the name-based overload.</param>
	/// <param name="enableContentionRetry">Gates the one-shot cross-caller-contention retry; see the name-based overload (ENG-93089).</param>
	/// <param name="reportStage">
	/// Optional callback invoked with a short human-readable marker at each internal stage boundary; see
	/// the name-based overload for the emitted markers. Additive and side-effect-free; when
	/// <see langword="null"/> no markers are emitted.
	/// </param>
	/// <returns>Structured data for the created section, entity, and pages.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="environmentSettings"/> is <c>null</c>.</exception>
	ApplicationSectionCreateResult CreateSection(EnvironmentSettings environmentSettings,
		ApplicationSectionCreateRequest request,
		int? insertTimeoutMsOverride = null, int? readbackTimeoutMsOverride = null,
		bool enableContentionRetry = false, Action<string>? reportStage = null);

	/// <summary>
	/// Resolves the section code <see cref="CreateSection(EnvironmentSettings, ApplicationSectionCreateRequest, int?, int?, bool, Action{string})"/>
	/// would use for <paramref name="request"/>, without creating anything. Runs the same request validation and the
	/// same culture check and code resolution as the real call, and reads only the <c>SchemaNamePrefix</c> system setting and the profile culture; it does not
	/// look the application up.
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="request">Section creation request payload.</param>
	/// <returns>The resolved section code and the prefix it was resolved with.</returns>
	/// <exception cref="ArgumentException">The request is refused for the same reason the real call would refuse it.</exception>
	ResolvedCreationIdentity ResolveSectionIdentity(EnvironmentSettings environmentSettings,
		ApplicationSectionCreateRequest request);
}

/// <summary>
/// Default ApplicationSection DataService-backed implementation for existing-app section creation.
/// </summary>
[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
	Justification = "Service composes its required collaborators (settings, client factory, URL builders, app info, sys-settings factory, logger, culture resolver, section-create serialization guard) via constructor injection; splitting them would add an artificial parameter object without behavioral benefit.")]
public sealed class ApplicationSectionCreateService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	IServiceUrlBuilderFactory serviceUrlBuilderFactory,
	IApplicationInfoService applicationInfoService,
	Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory,
	ILogger logger,
	ICaptionCultureResolver captionCultureResolver,
	ISectionCreateSerializationGuard sectionCreateSerializationGuard,
	INavigationCacheResetter navigationCacheResetter,
	IAppTargetPackageResolver appTargetPackageResolver,
	Action<TimeSpan>? contentionDelay = null,
	Func<long>? recoveryTimestampProvider = null)
	: IApplicationSectionCreateService {
	private const string ApplicationSectionSchemaName = "ApplicationSection";
	private const string ApplicationIdJsonField = "ApplicationId";
	private const string LogoIdField = "LogoId";
	private const string PackageIdField = "PackageId";
	private const string WebClientTypeId = "195785B4-F55A-4E72-ACE3-6480B54C8FA5";
	private const string SelectQueryRoute = "DataService/json/SyncReply/SelectQuery";
	private const int SectionTypeNormal = 0;
	private const int PollAttempts = 15;

	/// <summary>
	/// Environment variable that overrides the ApplicationSection insert budget, in whole seconds.
	/// Non-numeric or non-positive values fall back to the 90-second default (ENG-91540).
	/// </summary>
	internal const string InsertTimeoutEnvironmentVariable = "CLIO_CREATE_SECTION_TIMEOUT_SECONDS";

	// The budget must fire BEFORE the MCP client's hard request ceiling so clio returns its
	// structured creatio-timeout envelope (error-class / section-created / retry-guidance) instead
	// of letting the client abandon the call with an opaque "-32001 Request timed out" (ENG-91540).
	// The progress heartbeat (ENG-91274) does not rescue this: clients such as GitHub Copilot CLI
	// enforce a fixed ~180 s per-request ceiling that progress notifications do not reset (and some
	// clients never send a progressToken, so no beat is emitted at all). These budgets bound the insert
	// call (90 s) and each post-timeout recovery readback HTTP call (30 s). The recovery readback is POLLED with
	// a bounded backoff (~30 s of inter-attempt sleeps) rather than a single immediate check, so a section that
	// commits shortly after the insert budget expired is recovered as a success instead of a spurious failure
	// (ENG-94419). The whole poll is additionally capped by a HARD cumulative wall-clock budget
	// (TimeoutRecoveryTotalBudget) so that even when the verify readbacks themselves stall to their own 30 s HTTP
	// budget, the recovery cannot stretch to attempts x 30 s and blow past the 180 s ceiling on the CLI/no-override
	// path (PR #1002 RC-1); the MCP path passes a large insert override, so it returns its in-progress envelope on
	// the response deadline long before this recovery poll runs. They do NOT bound the end-to-end response: the preparation reads before the insert
	// and the 15-attempt poll loop have no cumulative deadline. The background/MCP path additionally
	// bounds each success-path readback HTTP call (readbackTimeoutMsOverride) so a wedged readback cannot
	// hold a thread + connection for the life of the long-lived server process (ENG-91316); the
	// synchronous CLI path keeps the patient Timeout.Infinite readback default.
	// CLIO_CREATE_SECTION_TIMEOUT_SECONDS still lets patient clients / large stands extend the insert budget.
	private const int DefaultInsertTimeoutMs = 90_000;
	private const int VerificationTimeoutMs = 30_000;

	// Upper bound for how long a queued caller waits for the per-application serialization lock before
	// degrading to best-effort. It was chosen below the MCP response deadline when that was 150 s, so a
	// queued caller issued its insert before the deadline answered. Since ENG-102333 the default deadline
	// is 45 s (McpProgressHeartbeat.DefaultResponseDeadline; ApplicationSectionCreate passes deadline:null),
	// so a caller queued behind a long insert can now answer "in-progress" while it still waits here. That
	// answer stays true: the work is detached, not cancelled, so the wait ends and the insert is issued after
	// the answer, and list-app-sections shows the section. Decoupled from the (up to 600 s) MCP insert budget on purpose:
	// the guard wait runs synchronously on a background thread-pool worker, so tying it to the full insert
	// budget could park a worker for ~10 min under a same-app burst. Because the guarded span is now only
	// the destructive commit (insert + contention-verify + retry), this window reliably serializes about
	// two concurrent same-app callers; any deeper queue degrades to best-effort and its residual contention
	// is recovered by the verify/retry path in CommitSectionWithContentionRecovery. The CLI path never
	// contends (one command per process).
	private const int MaxSerializationWaitMs = 120_000;

	private const string TransportRetryGuidance =
		"The request never reached Creatio, so no section was created and retrying is safe. "
		+ "Verify the environment URL and connectivity first (clio ping -e <env> / clio get-info -e <env>), "
		+ "then retry create-app-section.";

	private const string ServerErrorRetryGuidance =
		"Creatio rejected the operation, so retrying with the same arguments will most likely fail again. "
		+ "Inspect the error, fix the inputs or the server state, and use list-app-sections to inspect "
		+ "existing sections before retrying.";

	private const string TimeoutNotCreatedRetryGuidance =
		"Do not retry immediately: Creatio may still be processing the insert, and a retry can create a "
		+ "duplicate section or fail with an 'already bound' error. Wait a few minutes, then run "
		+ "list-app-sections; if the section appeared, the operation completed despite the timeout. "
		+ "Retry only if the section is still absent and the environment is healthy (clio healthcheck -e <env>). "
		+ "To extend the budget, set the CLIO_CREATE_SECTION_TIMEOUT_SECONDS environment variable.";

	private const string TimeoutUnknownRetryGuidance =
		"Do not retry blindly: the post-timeout verification readback also failed, so the section may or may "
		+ "not have been created. Check environment health (clio healthcheck -e <env>), wait a few minutes, "
		+ "then run list-app-sections to verify the section state before any retry.";

	private const string PreparationRetryGuidance =
		"No section insert was attempted, so no section was created and retrying is safe once the underlying "
		+ "issue is resolved. Verify the environment first (clio ping -e <env> / clio healthcheck -e <env>), "
		+ "then retry create-app-section.";

	private const string ContentionRetryGuidance =
		"Creatio aborted the section insert without a detailed reason. This can happen when sections are "
		+ "created in the same application in parallel, but a detail-less rejection can equally be a "
		+ "server-side failure unrelated to concurrency — or a plain code collision — because the server "
		+ "returned no detail to tell them apart. Do not blindly retry: first run list-app-sections to see "
		+ "the current sections. A section with the generated or explicit code may already exist; if so, "
		+ "change the caption or pass a different --code and try again. If you were creating sections "
		+ "concurrently, create them one at a time (clio serializes and retries once automatically). If a "
		+ "single sequential create with a fresh code still fails, treat it as a server-side issue — check "
		+ "environment health (clio healthcheck -e <env>) and the Creatio server logs before retrying.";

	private static readonly TimeSpan PollDelay = TimeSpan.FromSeconds(2);
	private static readonly Regex CodeWordRegex = new(
		@"[^\p{L}\p{Nd}]+",
		RegexOptions.None,
		TimeSpan.FromSeconds(5));
	private static readonly Regex SectionCodeRegex = new(
		@"^[A-Za-z][A-Za-z0-9_]*$",
		RegexOptions.None,
		TimeSpan.FromSeconds(5));
	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	// Sleep seam: production uses Thread.Sleep; unit tests inject a no-op (via the optional constructor
	// parameter) so the contention backoff, the settle/poll verify loop, and the readback poll run at zero
	// delay — keeping the suite under the smart-regression budget without changing production timing.
	private readonly Action<TimeSpan> _delay = contentionDelay ?? System.Threading.Thread.Sleep;

	// Monotonic timestamp seam (Stopwatch ticks): production uses the real high-resolution timer; unit tests
	// inject a fake that advances a controlled amount per read so the cumulative timeout-recovery budget
	// (TimeoutRecoveryTotalBudget) can be exercised deterministically without real waits. Only the
	// timeout-recovery poll reads it — the contention settle passes an unbounded budget, so its behavior is
	// unchanged (ENG-94419, PR #1002 RC-1).
	private readonly Func<long> _recoveryTimestamp = recoveryTimestampProvider ?? System.Diagnostics.Stopwatch.GetTimestamp;

	/// <inheritdoc />
	public ApplicationSectionCreateResult CreateSection(string environmentName, ApplicationSectionCreateRequest request,
		int? insertTimeoutMsOverride = null, int? readbackTimeoutMsOverride = null,
		bool enableContentionRetry = false, Action<string>? reportStage = null) {
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		ArgumentNullException.ThrowIfNull(request);
		ValidateRequest(request);
		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		if (string.IsNullOrWhiteSpace(environmentSettings.Uri)) {
			throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		}

		// The name-based path keeps its pre-change nested calls byte-for-byte (name-based culture
		// resolution at both call sites and name-based validation/polling application-info reads) so
		// stdio / registered-environment behavior is untouched (ENG-93347 AC-08).
		EnvironmentOptions cultureOptions = new() { Environment = environmentName };
		// Key the serialization guard off the CANONICAL environment identity (normalized Uri), NOT the
		// registered name, so a registered-name call and a settings-based passthrough call to the
		// SAME physical server resolve to the SAME per-application gate and serialize against each other
		// (ENG-93089, #3594140065).
		return CreateSectionCore(
			SectionCreateSerializationGuard.BuildEnvironmentKey(environmentSettings),
			environmentSettings,
			request,
			overrideCulture => captionCultureResolver.Resolve(cultureOptions, overrideCulture),
			code => applicationInfoService.FindApplicationId(environmentName, code),
			(id, code, package) => applicationInfoService.GetApplicationInfo(environmentName, id, code, package),
			insertTimeoutMsOverride,
			readbackTimeoutMsOverride,
			enableContentionRetry,
			reportStage);
	}

	/// <inheritdoc />
	public ApplicationSectionCreateResult CreateSection(EnvironmentSettings environmentSettings,
		ApplicationSectionCreateRequest request,
		int? insertTimeoutMsOverride = null, int? readbackTimeoutMsOverride = null,
		bool enableContentionRetry = false, Action<string>? reportStage = null) {
		ArgumentNullException.ThrowIfNull(environmentSettings);
		ArgumentNullException.ThrowIfNull(request);
		ValidateRequest(request);

		// ADR OQ-01 (c1) rule: a settings-based overload never calls a name-based overload or
		// ISettingsRepository — all FOUR nested calls (the readback-culture and profile-validation
		// caption-culture resolutions, and the validation + polling application-info reads) go through
		// the Story-2 settings-based overloads. The serialization guard is keyed off the CANONICAL
		// environment identity (normalized Uri) plus the application code — the SAME derivation the
		// name-based overload uses — so both overloads serialize against each other for one server
		// (ENG-93089, #3594140065).
		return CreateSectionCore(
			SectionCreateSerializationGuard.BuildEnvironmentKey(environmentSettings),
			environmentSettings,
			request,
			overrideCulture => captionCultureResolver.Resolve(environmentSettings, overrideCulture),
			code => applicationInfoService.FindApplicationId(environmentSettings, code),
			(id, code, package) => applicationInfoService.GetApplicationInfo(environmentSettings, id, code, package),
			insertTimeoutMsOverride,
			readbackTimeoutMsOverride,
			enableContentionRetry,
			reportStage);
	}

	/// <inheritdoc />
	public ResolvedCreationIdentity ResolveSectionIdentity(EnvironmentSettings environmentSettings,
		ApplicationSectionCreateRequest request) {
		ArgumentNullException.ThrowIfNull(environmentSettings);
		ArgumentNullException.ThrowIfNull(request);
		ValidateRequest(request);
		// The real call's checks, in the real call's order: profile culture, prefix, section code.
		EnsureTextMatchesProfileCulture(captionCultureResolver.Resolve(environmentSettings, null), request);
		string schemaNamePrefix = SysSettingCodes.ReadSchemaNamePrefix(sysSettingsManagerFactory(environmentSettings));
		return new ResolvedCreationIdentity(ResolveSectionCode(request, schemaNamePrefix), schemaNamePrefix);
	}

	// ENG-91044: the stored caption is localized under the PROFILE culture (the caption-culture override only picks
	// the readback value), so text whose script does not match it is refused. Shared by create and resolve-only.
	private static void EnsureTextMatchesProfileCulture(string profileCulture, ApplicationSectionCreateRequest request) {
		CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(profileCulture, request.Caption, "caption");
		CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(profileCulture, request.Description, "description");
	}

	private ApplicationSectionCreateResult CreateSectionCore(
		string serializationGuardKey,
		EnvironmentSettings environmentSettings,
		ApplicationSectionCreateRequest request,
		Func<string?, string> resolveCaptionCulture,
		Func<string, InstalledAppSummary> findApplication,
		Func<string?, string?, AppPackageReference, ApplicationInfoResult> loadApplicationInfo,
		int? insertTimeoutMsOverride,
		int? readbackTimeoutMsOverride,
		bool enableContentionRetry,
		Action<string>? reportStage = null) {
		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		// The stored section caption is localized server-side under the connected user's profile.
		// This effective culture only drives which value the readback surfaces (override > profile > en-US).
		string effectiveCultureName = resolveCaptionCulture(request.CaptionCulture);
		// ENG-91044: the stored section caption is localized server-side under the connected user's
		// PROFILE culture — the caption-culture override only selects which value the readback surfaces,
		// not the stored language. Validate the written text against the profile culture (override =
		// null), so a non-matching --caption-culture cannot smuggle the wrong language past the guard
		// (e.g. Cyrillic text stored under an 'en-US' profile).
		EnsureTextMatchesProfileCulture(resolveCaptionCulture(null), request);
		ISysSettingsManager sysSettingsManager = sysSettingsManagerFactory(environmentSettings);
		ApplicationInfoResult beforeInfo;
		ResolvedApplicationSectionCreateRequest resolvedRequest;
		AppTargetPackagePrediction prediction;
		string? predictionWarning = null;
		string requestBody;
		try {
			string schemaNamePrefix = SysSettingCodes.ReadSchemaNamePrefix(sysSettingsManager);
			logger.WriteInfo($"Loading application info for '{request.ApplicationCode}'...");
			reportStage?.Invoke("loading application info");
			InstalledAppSummary application = findApplication(request.ApplicationCode);
			if (string.IsNullOrWhiteSpace(application?.Id)) {
				throw new InvalidOperationException($"Application '{request.ApplicationCode}' not found.");
			}

			string sectionCode = ResolveSectionCode(request, schemaNamePrefix);
			// ENG-107381: Creatio ignores any PackageId on the insert and puts the section into the application's
			// current package (AppManager.GetOrInitAppCurrentPackage). Predict that package read-only, refuse
			// before any change when it is not the requested one, and snapshot it for the entity/page diff.
			try {
				prediction = appTargetPackageResolver.Predict(
					client,
					serviceUrlBuilderFactory.Create(environmentSettings),
					sysSettingsManager,
					application.Id);
			} catch (Exception predictionException) when (string.IsNullOrWhiteSpace(request.PackageName)
				&& ClassifyInsertFailure(predictionException) is null) {
				// Without package-name the prediction only feeds the before-snapshot, so a failed prediction
				// (restricted SysPackageInInstalledApp read, missing CurrentPackageId) must not block creation.
				prediction = new AppTargetPackagePrediction(AppTargetPackageKind.Ambiguous, null, null, []);
				predictionWarning =
					$"The package Creatio would use for section '{sectionCode}' could not be predicted "
					+ $"({RootCauseMessage(predictionException)}); the package is reported from the section's data binding.";
			}

			EnsureRequestedPackageIsPredicted(request, prediction);
			beforeInfo = prediction.IsDeterministic
				? loadApplicationInfo(null, request.ApplicationCode,
					new AppPackageReference(prediction.PackageUId, prediction.PackageName))
				: new ApplicationInfoResult(string.Empty, string.Empty, [], [], application.Id, application.Name,
					application.Code, application.Version);
			resolvedRequest = ResolveRequest(
				request,
				application,
				sectionCode,
				prediction,
				client,
				environmentSettings);
			requestBody = JsonSerializer.Serialize(BuildInsertBody(resolvedRequest), JsonOptions);
			if (string.IsNullOrWhiteSpace(resolvedRequest.EntitySchemaName)) {
				CheckEntitySchemaDoesNotExist(client, environmentSettings, resolvedRequest.SectionCode, request.Caption);
			} else {
				CheckEntitySchemaExists(client, environmentSettings, resolvedRequest.EntitySchemaName, request.Caption);
			}

			if (!string.IsNullOrWhiteSpace(request.PackageName)) {
				// Re-check right before the insert, after the preparation reads. Creatio still picks the package
				// server-side, so a switch after this check is possible; the landing-package warning reports it.
				EnsureRequestedPackageIsPredicted(request, appTargetPackageResolver.Predict(
					client, serviceUrlBuilderFactory.Create(environmentSettings), sysSettingsManager, application.Id));
			}
		} catch (Exception exception) {
			// Preparation reads happen before the destructive insert, so any classified failure here
			// is guaranteed side-effect-free and safe to retry.
			ApplicationSectionCreateFailureClass? preparationFailureClass = ClassifyInsertFailure(exception);
			if (preparationFailureClass is null) {
				throw;
			}

			throw BuildPreparationFailure(request, preparationFailureClass.Value, exception);
		}
		int insertTimeoutMs = ResolveInsertTimeoutMilliseconds(insertTimeoutMsOverride);
		// The CLI path leaves readbackTimeoutMsOverride null and keeps the patient Timeout.Infinite
		// default; the MCP/background path passes a finite per-request budget so a wedged readback
		// cannot hold a thread + HTTP connection for the life of the server process (ENG-91316).
		int readbackTimeoutMs = ResolveReadbackTimeout(readbackTimeoutMsOverride);

		// Serialize ONLY each destructive insert (the ExecutePostRequest that actually writes the section) per
		// environment + application so concurrent create-app-section calls in one process cannot contend
		// server-side into a spurious "InsertQuery failed" (ENG-93089, Option A). Everything else — the
		// detail-less contention-verify, the fixed backoff between the two inserts, the retry-decision
		// orchestration, the success readback, AND the post-timeout recovery poll — runs OUTSIDE the guard: on a
		// Creatio timeout TryCommitAttempt throws the internal timeout signal, the guard's finally releases the
		// lock, and CommitGuardedInsert runs RecoverFromInsertTimeout unserialized (PR #1002 RC-2). All those
		// steps read strictly by the section id generated for THIS call, so they are safe unserialized, and
		// holding them under the guard would inflate the held span past the bounded wait cap and starve a second
		// concurrent same-app caller into timing out and inserting unserialized. The wait is bounded and degrades to best-effort
		// on timeout, so it never introduces a new failure mode — any residual contention (including the
		// cross-process case the in-process guard cannot cover) is recovered by the reclassify/verify/retry
		// path in CommitSectionWithContentionRecovery (Option B). The preparation reads above stay OUTSIDE the
		// guard so invalid inputs still fail fast in parallel. The auto-retry is gated on the explicit
		// enableContentionRetry flag (the MCP/background path, which is also where genuine cross-caller
		// contention arises); the bare synchronous CLI verb never contends, so it skips the second insert and
		// fails fast instead.
		TimeSpan serializationWait = TimeSpan.FromMilliseconds(Math.Min(insertTimeoutMs, MaxSerializationWaitMs));
		reportStage?.Invoke("creating section");
		CommitSectionWithContentionRecovery(
			serializationGuardKey,
			request.ApplicationCode,
			resolvedRequest,
			requestBody,
			client,
			environmentSettings,
			insertTimeoutMs,
			serializationWait,
			contentionRetryEnabled: enableContentionRetry);

		reportStage?.Invoke("loading created section");
		ApplicationSectionCreateResult created = LoadCreatedSection(
			beforeInfo,
			resolvedRequest,
			client,
			environmentSettings,
			effectiveCultureName,
			loadApplicationInfo,
			prediction,
			readbackTimeoutMs);
		if (predictionWarning is not null) {
			created = created with { Warnings = [predictionWarning, .. created.Warnings ?? []] };
		}

		// The section insert clears no server cache, so the session that sent it would keep serving a menu
		// without the new section (ENG-101680).
		string? cacheResetWarning = navigationCacheResetter.TryReset(client, environmentSettings);
		string nextStep = navigationCacheResetter.BuildBrowserSessionNote(environmentSettings);
		return cacheResetWarning is null
			? created with { NextStep = nextStep }
			: created with { Warnings = [.. created.Warnings ?? [], cacheResetWarning], NextStep = nextStep };
	}

	/// <summary>
	/// Ensures the section is committed server-side: runs the destructive insert and, on a detail-less
	/// <c>InsertQuery failed</c> contention rejection, verifies by the generated section id (bounded
	/// settle+poll) and — when <paramref name="contentionRetryEnabled"/> is set — auto-retries at most once
	/// before surfacing the failure. Only each destructive insert (<see cref="TryCommitAttempt"/>) runs under
	/// the per-application serialization guard (acquired separately for insert #1 and the retry); the
	/// read-only verify, the fixed backoff, and the retry-decision orchestration run OUTSIDE the guard so the
	/// held span stays narrow and never starves a concurrent same-app caller (ENG-93089). Returns normally
	/// when the section is committed (insert acknowledged, contention-verified-present, retry acknowledged,
	/// or timeout-recovered-visible), leaving the spinner ended on success; throws a classified
	/// <see cref="ApplicationSectionCreateFailureClass"/> failure otherwise. It never runs the read-only
	/// success readback — that happens outside so queued readbacks overlap.
	/// </summary>
	/// <param name="serializationGuardKey">Canonical per-environment part of the guard key (the normalized environment Uri from <see cref="SectionCreateSerializationGuard.BuildEnvironmentKey"/>) — identical for both overloads so same-server creates serialize (ENG-93089, #3594140065).</param>
	/// <param name="applicationCode">Installed application code (part of the guard key).</param>
	/// <param name="resolvedRequest">Resolved section-create request (carries the generated section id).</param>
	/// <param name="requestBody">Serialized InsertQuery body for the section.</param>
	/// <param name="client">Environment-scoped application client.</param>
	/// <param name="environmentSettings">Resolved environment settings.</param>
	/// <param name="insertTimeoutMs">Per-request budget for each insert HTTP call.</param>
	/// <param name="serializationWait">Bounded wait for the per-application serialization guard per insert.</param>
	/// <param name="contentionRetryEnabled">
	/// When <see langword="true"/> (the MCP/background path where genuine cross-caller contention arises) a
	/// verified-absent detail-less rejection triggers exactly one retry. When <see langword="false"/> (the
	/// bare synchronous CLI verb, which never contends in-process) the retry is skipped: a first-attempt
	/// detail-less rejection that verifies absent fails fast with the classified contention failure — no
	/// backoff, no second insert.
	/// </param>
	private void CommitSectionWithContentionRecovery(
		string serializationGuardKey,
		string applicationCode,
		ResolvedApplicationSectionCreateRequest resolvedRequest,
		string requestBody,
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		int insertTimeoutMs,
		TimeSpan serializationWait,
		bool contentionRetryEnabled) {
		logger.BeginSpinner($"Creating section '{resolvedRequest.Caption}' ({resolvedRequest.SectionCode})...");
		// Insert #1 — the guard wraps ONLY this destructive insert; it is released the moment the insert
		// returns (or throws) so NOTHING read-only runs while the lock is held. In particular, on a Creatio
		// timeout the guard is released FIRST and the bounded read-only recovery poll then runs OUTSIDE it (see
		// CommitGuardedInsert), just like the detail-less contention-verify below — so a timed-out insert never
		// holds the per-application lock during the poll (PR #1002 RC-2).
		bool committed = CommitGuardedInsert(
			serializationGuardKey, applicationCode, resolvedRequest, requestBody, client, environmentSettings,
			insertTimeoutMs, serializationWait);
		if (committed) {
			logger.EndSpinner(true);
			return;
		}

		// Detail-less contention rejection: verify by the id generated for THIS call (bounded settle+poll so
		// a committed-but-not-yet-visible row is not misread as absent) before any retry, so a section that
		// committed despite the aborted response is never duplicated (matches strictly by id). This verify is
		// read-only and runs with the guard NOT held.
		bool? sectionVisible = TryVerifySectionExistsWithSettle(client, environmentSettings, resolvedRequest);
		if (sectionVisible == true) {
			logger.EndSpinner(true);
			logger.WriteInfo(
				$"Section '{resolvedRequest.SectionCode}' committed despite a detail-less rejection — continuing with readback.");
			return;
		}

		if (sectionVisible is null) {
			// Verification itself failed: the section state is unknown, so a blind retry could duplicate it.
			logger.EndSpinner(false);
			throw BuildContentionFailure(resolvedRequest, sectionCreated: null);
		}

		if (!contentionRetryEnabled) {
			// Bare synchronous CLI path: one command per process, so cross-caller contention is not
			// plausible. The section is verified absent, so fail fast with the classified contention failure
			// rather than paying a backoff + second insert that would only mask a real code collision.
			logger.EndSpinner(false);
			throw BuildContentionFailure(resolvedRequest, sectionCreated: false);
		}

		// Verified absent on the contention-prone path → safe to retry exactly once (Jira "once") after a
		// short fixed backoff. The backoff runs with the guard NOT held.
		logger.WriteInfo(
			$"Section insert was aborted without detail (contention); retrying once for section '{resolvedRequest.SectionCode}'...");
		_delay(PollDelay);

		// Retry insert — the guard is re-acquired for just this second destructive insert (and, on a timeout,
		// released again before the recovery poll runs — see CommitGuardedInsert).
		bool retryCommitted;
		try {
			retryCommitted = CommitGuardedInsert(
				serializationGuardKey, applicationCode, resolvedRequest, requestBody, client, environmentSettings,
				insertTimeoutMs, serializationWait);
		} catch (ApplicationSectionCreateException retryException)
			when (retryException.FailureClass == ApplicationSectionCreateFailureClass.ServerError) {
			// The retry surfaced a TERMINAL detailed server rejection (e.g. a duplicate/constraint error).
			// That can happen when insert #1 actually committed but answered detail-less and the settle
			// window false-negatived "absent", so the retry collided with the row insert #1 created. Re-verify
			// by the generated id before surfacing: if the section is now visible, treat it as committed and
			// swallow the ServerError; otherwise the rejection is genuine, so rethrow it unchanged. Only the
			// ServerError class is gated here — transport/timeout classes are never swallowed.
			bool? sectionVisibleAfterServerError =
				TryVerifySectionExistsWithSettle(client, environmentSettings, resolvedRequest);
			if (sectionVisibleAfterServerError == true) {
				// TryCommitAttempt already ended the spinner false on its throw; this EndSpinner(true) is a
				// safe no-op on the real ConsoleLogger (EndSpinner short-circuits once its CTS is null, so it
				// never double-renders a success line after the failure line) and only documents the recovered
				// intent. Locked by CreateSection_ShouldRecoverAndNotDoubleRenderSpinner_WhenRetryServerErrorButSectionVisible.
				logger.EndSpinner(true);
				logger.WriteInfo(
					$"Section '{resolvedRequest.SectionCode}' is visible despite a terminal rejection on the retry — "
					+ "insert #1 committed; continuing with readback.");
				return;
			}

			throw;
		}

		if (retryCommitted) {
			logger.EndSpinner(true);
			return;
		}

		// The single retry also aborted without detail. Re-verify before giving up: the retry may have
		// committed despite its own aborted response (mirror the first-attempt verify branch exactly).
		bool? sectionVisibleAfterRetry = TryVerifySectionExistsWithSettle(client, environmentSettings, resolvedRequest);
		if (sectionVisibleAfterRetry == true) {
			logger.EndSpinner(true);
			logger.WriteInfo(
				$"Section '{resolvedRequest.SectionCode}' committed on the retry despite a detail-less rejection — continuing with readback.");
			return;
		}

		// Bounded to one retry (no unbounded loop): surface the classified contention failure. section-created
		// is false when verified absent, null when the re-verification itself failed.
		logger.EndSpinner(false);
		throw BuildContentionFailure(resolvedRequest, sectionCreated: sectionVisibleAfterRetry);
	}

	/// <summary>
	/// The classified outcome of one destructive insert attempt. Internal (not private) only so the guard-key
	/// unit test can name the <see cref="InsertAttemptResult"/> the guard now returns; it is not a public contract.
	/// </summary>
	internal enum InsertAttemptOutcome {
		/// <summary>
		/// Unset/invalid — the enum's zero value is deliberately NOT a real outcome, so a
		/// <c>default(InsertAttemptResult)</c> (e.g. a partially-configured test double for the
		/// <c>Func&lt;InsertAttemptResult&gt;</c> guard delegate, or a future path that forgets to set the
		/// outcome) fails loudly in <see cref="CommitGuardedInsert"/> instead of silently reading as
		/// <see cref="Committed"/> success (PR #1002 RC-4).
		/// </summary>
		Unspecified = 0,

		/// <summary>The insert was acknowledged as committed.</summary>
		Committed,

		/// <summary>A detail-less <c>InsertQuery failed</c> rejection — the caller verifies/retries (contention).</summary>
		Contention,

		/// <summary>The insert HTTP call hit a Creatio timeout — the caller recovers OUTSIDE the guard.</summary>
		TimedOut
	}

	/// <summary>
	/// Result of <see cref="TryCommitAttempt"/>: the classified outcome plus, for <see cref="InsertAttemptOutcome.TimedOut"/>,
	/// the original timeout exception the recovery path surfaces. A plain value carrier (no behavior), returned
	/// rather than signalled via a bespoke internal exception so the timeout signal never needs a public
	/// exception type (Sonar S3871) while still letting the guard release before recovery runs (PR #1002 RC-2).
	/// </summary>
	internal readonly record struct InsertAttemptResult(InsertAttemptOutcome Outcome, Exception? TimeoutCause);

	/// <summary>
	/// Runs one guarded destructive insert (<see cref="TryCommitAttempt"/>). The serialization guard wraps ONLY
	/// the insert HTTP call: on a Creatio timeout <see cref="TryCommitAttempt"/> RETURNS a
	/// <see cref="InsertAttemptOutcome.TimedOut"/> result, the guard's <c>finally</c> releases the per-application
	/// lock as that return unwinds, and the bounded read-only, id-matched recovery poll
	/// (<see cref="RecoverFromInsertTimeout"/>) then runs OUTSIDE the guard — mirroring how the detail-less
	/// contention-verify already stays unserialized, so a timed-out insert never holds the lock during the poll
	/// (PR #1002 RC-2). Returns <c>true</c> when the section is committed (insert acknowledged, or timed out but
	/// recovered-visible), <c>false</c> on a detail-less contention signal; throws a classified failure otherwise.
	/// The spinner is left running for the caller.
	/// </summary>
	private bool CommitGuardedInsert(
		string serializationGuardKey,
		string applicationCode,
		ResolvedApplicationSectionCreateRequest resolvedRequest,
		string requestBody,
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		int insertTimeoutMs,
		TimeSpan serializationWait) {
		InsertAttemptResult result = sectionCreateSerializationGuard.Run(
			serializationGuardKey,
			applicationCode,
			serializationWait,
			() => TryCommitAttempt(resolvedRequest, requestBody, client, environmentSettings, insertTimeoutMs));
		return result.Outcome switch {
			// Guard already released (its finally ran as TryCommitAttempt returned). The recovery poll reads
			// strictly by the id generated for THIS call, so it is safe unserialized (PR #1002 RC-2).
			InsertAttemptOutcome.TimedOut =>
				RecoverFromInsertTimeout(resolvedRequest, client, environmentSettings, insertTimeoutMs, result.TimeoutCause),
			InsertAttemptOutcome.Committed => true,
			InsertAttemptOutcome.Contention => false,
			// Unspecified is the enum's zero value and never a real outcome: fail loudly rather than let a
			// default/unset InsertAttemptResult silently read as committed success (PR #1002 RC-4).
			_ => throw new InvalidOperationException(
				$"Unclassified section-insert outcome '{result.Outcome}': the serialization guard returned a "
				+ "default or unset InsertAttemptResult, which must never be treated as success.")
		};
	}

	/// <summary>
	/// Performs one destructive section-insert attempt. Returns <see cref="InsertAttemptOutcome.Committed"/> when
	/// the insert is acknowledged, <see cref="InsertAttemptOutcome.Contention"/> for a detail-less rejection the
	/// caller should verify/retry, and <see cref="InsertAttemptOutcome.TimedOut"/> (carrying the timeout cause) on
	/// a Creatio timeout so the caller can recover OUTSIDE the guard; throws a classified failure for
	/// transport/terminal server-error outcomes. On a committed, contention, or timed-out return the spinner is
	/// left running for the caller.
	/// </summary>
	private InsertAttemptResult TryCommitAttempt(
		ResolvedApplicationSectionCreateRequest resolvedRequest,
		string requestBody,
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		int insertTimeoutMs) {
		string responseBody;
		try {
			responseBody = client.ExecutePostRequest(
				serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Insert, environmentSettings),
				requestBody,
				insertTimeoutMs);
		} catch (Exception exception) {
			ApplicationSectionCreateFailureClass? failureClass = ClassifyInsertFailure(exception);
			if (failureClass is null) {
				logger.EndSpinner(false);
				throw;
			}
			if (failureClass == ApplicationSectionCreateFailureClass.CreatioTimeout) {
				// Signal the timeout to the caller so the read-only recovery poll runs OUTSIDE the guard: the
				// guard's finally releases the per-application lock as this return unwinds, and CommitGuardedInsert
				// runs RecoverFromInsertTimeout unserialized (PR #1002 RC-2). The spinner is left running for
				// RecoverFromInsertTimeout to manage.
				return new InsertAttemptResult(InsertAttemptOutcome.TimedOut, exception);
			}
			logger.EndSpinner(false);
			throw failureClass == ApplicationSectionCreateFailureClass.Transport
				? BuildTransportFailure(resolvedRequest, exception)
				: BuildServerErrorFailure(resolvedRequest, exception);
		}

		// A detail-less rejection signals contention to the caller without ending the spinner; a success
		// response signals a committed insert (the caller ends the spinner and runs the readback outside).
		return ClassifyInsertResponse(responseBody, resolvedRequest) == InsertResponseOutcome.Contention
			? new InsertAttemptResult(InsertAttemptOutcome.Contention, null)
			: new InsertAttemptResult(InsertAttemptOutcome.Committed, null);
	}

	private static void ValidateRequest(ApplicationSectionCreateRequest request) {
		if (string.IsNullOrWhiteSpace(request.ApplicationCode)) {
			throw new ArgumentException("application-code is required.");
		}

		if (string.IsNullOrWhiteSpace(request.Caption)) {
			throw new ArgumentException("caption is required.");
		}

		if (request.IconBackground is not null) {
			ApplicationSectionColorPalette.ValidateOrThrow(request.IconBackground);
		}

		if (!string.IsNullOrWhiteSpace(request.Code)) {
			string trimmedCode = request.Code.Trim();
			if (!trimmedCode.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) {
				throw new ArgumentException(
					$"Section code '{trimmedCode}' is invalid. Codes must contain only Latin letters, digits, or underscore.",
					nameof(request));
			}
		}
	}

	/// <summary>
	/// Refuses, before any change, a <c>package-name</c> the platform will not put the section into: Creatio always
	/// uses the application's current package, and clio never switches it (ENG-107381).
	/// </summary>
	/// <param name="request">Section creation request.</param>
	/// <param name="prediction">Read-only prediction of the package the platform will use.</param>
	private static void EnsureRequestedPackageIsPredicted(
		ApplicationSectionCreateRequest request,
		AppTargetPackagePrediction prediction) {
		if (string.IsNullOrWhiteSpace(request.PackageName)) {
			return;
		}

		string requestedPackage = request.PackageName.Trim();
		if (prediction.IsDeterministic
			&& string.Equals(prediction.PackageName, requestedPackage, StringComparison.OrdinalIgnoreCase)) {
			return;
		}

		throw new InvalidOperationException(
			$"Section '{request.Caption}' was not created in application '{request.ApplicationCode}': it cannot be "
			+ $"created in package '{requestedPackage}'. Creatio creates a section in the application's current "
			+ $"package, and for this application the platform would use {prediction.Describe()}. clio does not "
			+ $"change an application's current package: make '{requestedPackage}' the current package of the "
			+ "application in the Application Hub first, then retry, or omit package-name to accept the package "
			+ "the platform uses.");
	}

	private ResolvedApplicationSectionCreateRequest ResolveRequest(
		ApplicationSectionCreateRequest request,
		InstalledAppSummary application,
		string sectionCode,
		AppTargetPackagePrediction prediction,
		IApplicationClient client,
		EnvironmentSettings environmentSettings) {
		string iconBackground = string.IsNullOrWhiteSpace(request.IconBackground)
		? GenerateRandomHexColor()
		: request.IconBackground.Trim();
		logger.WriteInfo("Resolving section icon...");
		string iconId = ResolveRandomIconId(client, environmentSettings);
		return new ResolvedApplicationSectionCreateRequest(
			Guid.NewGuid().ToString(),
			application.Id,
			application.Name ?? string.Empty,
			application.Code ?? string.Empty,
			application.Version,
			prediction.IsDeterministic ? prediction.PackageUId : null,
			prediction.IsDeterministic ? prediction.PackageName : null,
			request.Caption.Trim(),
			sectionCode,
			request.Description?.Trim(),
			request.EntitySchemaName?.Trim(),
			request.WithMobilePages,
			iconId,
			iconBackground,
			request.WithMobilePages ? null : WebClientTypeId,
			string.IsNullOrWhiteSpace(request.PackageName) ? null : request.PackageName.Trim());
	}

	private void CheckEntitySchemaDoesNotExist(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		string schemaName,
		string caption) {
		try {
			SysSchemaExistsResponseDto response = SelectQueryHelper.ExecuteSelectQuery<SysSchemaExistsResponseDto>(
				client,
				serviceUrlBuilderFactory.Create(environmentSettings),
				SelectQueryHelper.BuildSelectQuery(
					"SysSchema",
					[new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")],
					[new SelectQueryHelper.SelectQueryFilterDefinition("Name", schemaName, SelectQueryHelper.TextDataValueType)]));
			if (response.Rows.Count > 0) {
				throw new InvalidOperationException(
					$"Entity schema '{schemaName}' already exists. "
					+ $"To create section '{caption}' reusing the existing entity, add: --entity-schema-name {schemaName}");
			}
		} catch (InvalidOperationException) {
			throw;
		} catch {
			// schema existence check is best-effort; skip unexpected errors to avoid blocking section creation
		}
	}

	/// <summary>
	/// Verifies that an existing entity schema targeted by <c>--entity-schema-name</c> actually exists before the
	/// section insert is attempted, so a missing object fails with a clear message instead of the opaque server
	/// rejection ("InsertQuery failed.") that Creatio returns for a dangling entity reference. The probe is
	/// best-effort: when the readback query cannot be executed the method proceeds and lets the insert run,
	/// mirroring <see cref="CheckEntitySchemaDoesNotExist"/>. Multiple sections may target the same entity, so no
	/// section-binding uniqueness is enforced here.
	/// </summary>
	/// <param name="client">Environment-scoped application client used for the readback query.</param>
	/// <param name="environmentSettings">Resolved environment settings for the target environment.</param>
	/// <param name="entitySchemaName">Existing entity schema name the section will be bound to.</param>
	/// <param name="caption">Requested section caption, surfaced in the diagnostic message.</param>
	private void CheckEntitySchemaExists(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		string entitySchemaName,
		string caption) {
		int matchedSchemaCount;
		try {
			SysSchemaExistsResponseDto response = SelectQueryHelper.ExecuteSelectQuery<SysSchemaExistsResponseDto>(
				client,
				serviceUrlBuilderFactory.Create(environmentSettings),
				SelectQueryHelper.BuildSelectQuery(
					"SysSchema",
					[new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")],
					[new SelectQueryHelper.SelectQueryFilterDefinition("Name", entitySchemaName, SelectQueryHelper.TextDataValueType)]));
			matchedSchemaCount = response.Rows.Count;
		} catch {
			// The existence probe is best-effort: when the readback query fails (permissions, transport,
			// unexpected payloads) proceed and let the section insert surface the server error instead of
			// blocking a potentially valid creation.
			return;
		}

		if (matchedSchemaCount == 0) {
			throw new InvalidOperationException(
				$"Entity schema '{entitySchemaName}' does not exist in this environment, so section '{caption}' cannot be bound to it. "
				+ "Verify the object name (names are case-sensitive), or omit --entity-schema-name to create a new object for the section.");
		}
	}

	/// <summary>
	/// Builds a human-readable failure message for a rejected ApplicationSection insert.
	/// Propagates the server-supplied error when present and appends an actionable next step. The most
	/// common detail-less rejection is a section-code collision; the message does not assert entity-binding
	/// uniqueness because Creatio allows several sections to target the same entity (missing entities and
	/// invalid codes are already caught before the insert by the resolve/validation steps).
	/// </summary>
	/// <param name="request">Resolved section-create request used to surface the caption, code, entity, and application context.</param>
	/// <param name="serverMessage">Optional error message returned by the InsertQuery response.</param>
	/// <returns>A diagnostic message explaining the failure and how to recover from it.</returns>
	private static string BuildSectionInsertFailureMessage(
		ResolvedApplicationSectionCreateRequest request,
		string? serverMessage) {
		StringBuilder builder = new();
		builder.Append("Failed to create section '")
			.Append(request.Caption)
			.Append("' (code '")
			.Append(request.SectionCode)
			.Append("')");
		if (!string.IsNullOrWhiteSpace(request.EntitySchemaName)) {
			builder.Append(" bound to entity '")
				.Append(request.EntitySchemaName)
				.Append('\'');
		}

		if (!string.IsNullOrWhiteSpace(request.ApplicationCode)) {
			builder.Append(" in application '")
				.Append(request.ApplicationCode)
				.Append('\'');
		}

		builder.Append('.');

		// This method is reached only from the DETAILED-rejection branch of ClassifyInsertResponse, so the
		// server message is guaranteed non-empty here (a detail-less rejection becomes contention, not this
		// message). The length guard stays purely defensive; there is no detail-less else branch anymore.
		string trimmedServerMessage = serverMessage?.Trim() ?? string.Empty;
		if (trimmedServerMessage.Length > 0) {
			builder.Append(" Server error: ").Append(trimmedServerMessage);
			char last = trimmedServerMessage[^1];
			if (last is not ('.' or '!' or '?')) {
				builder.Append('.');
			}
		}

		builder.Append(" A section with code '")
			.Append(request.SectionCode)
			.Append("' may already exist. Run 'list-app-sections' to inspect existing sections, then change the caption or pass a different --code to use another section code.");

		return builder.ToString();
	}

	/// <summary>
	/// Outcome of parsing an InsertQuery response: the insert was acknowledged, or it was rejected
	/// detail-lessly (contention — retryable). Terminal non-contract payloads (non-JSON, empty, or a
	/// detailed rejection) do not produce an outcome — they throw a classified server-error failure.
	/// </summary>
	private enum InsertResponseOutcome {
		/// <summary>The InsertQuery response acknowledged the insert (<c>success == true</c>).</summary>
		Success,

		/// <summary>
		/// The InsertQuery response was a detail-less <c>InsertQuery failed</c> rejection — the contention
		/// signature; the caller verifies existence and retries once (ENG-93089).
		/// </summary>
		Contention
	}

	/// <summary>
	/// Parses the InsertQuery response. Returns <see cref="InsertResponseOutcome.Success"/> when the insert
	/// was acknowledged, or <see cref="InsertResponseOutcome.Contention"/> when the server returned a
	/// detail-less <c>InsertQuery failed</c> rejection (retryable — ENG-93089). Every other non-contract
	/// payload — non-JSON, empty, or a DETAILED rejection — throws a classified server-error failure with
	/// the spinner closed (unchanged terminal behavior).
	/// </summary>
	private InsertResponseOutcome ClassifyInsertResponse(
		string responseBody,
		ResolvedApplicationSectionCreateRequest resolvedRequest) {
		InsertQueryResponseDto? response;
		try {
			response = JsonSerializer.Deserialize<InsertQueryResponseDto>(responseBody, JsonOptions);
		} catch (JsonException jsonException) {
			logger.EndSpinner(false);
			throw new ApplicationSectionCreateException(
				$"Failed to create section '{resolvedRequest.Caption}' (code '{resolvedRequest.SectionCode}'): "
				+ "Creatio returned a non-JSON response to the section insert (an HTML error page is the usual "
				+ "cause), so the server is likely misconfigured or in a broken state.",
				ApplicationSectionCreateFailureClass.ServerError,
				sectionCreated: null,
				ServerErrorRetryGuidance,
				jsonException);
		}
		if (response is null) {
			logger.EndSpinner(false);
			throw new ApplicationSectionCreateException(
				$"Failed to create section '{resolvedRequest.Caption}' (code '{resolvedRequest.SectionCode}'): "
				+ "Creatio returned an empty insert response, so the actual insert outcome is unknown.",
				ApplicationSectionCreateFailureClass.ServerError,
				sectionCreated: null,
				ServerErrorRetryGuidance);
		}
		if (response.Success) {
			return InsertResponseOutcome.Success;
		}

		// A detail-less rejection is the contention signature (no section was created) — retryable.
		if (IsDetailLessInsertRejection(response.ErrorInfo?.Message)) {
			return InsertResponseOutcome.Contention;
		}

		// A DETAILED rejection (e.g. "already exists"/"already bound"/a real constraint) is terminal: retrying
		// the same arguments will fail again. Keep the unchanged actionable message and server-error guidance.
		// Emit a single low-noise INFO recording the actual server message so sentinel drift is observable in
		// production: if Creatio ever rewords the detail-less "InsertQuery failed" sentinel, that reworded
		// message stops matching IsDetailLessInsertRejection and surfaces HERE (as a detailed ServerError)
		// instead of being reclassified as contention — this line is where an operator would see it. INFO,
		// not WARNING, because this is already a failure path and genuine detailed rejections are expected.
		logger.WriteInfo(
			"Section insert rejected with a server-detailed message (not classified as contention): "
			+ $"'{response.ErrorInfo?.Message}'");
		logger.EndSpinner(false);
		throw new ApplicationSectionCreateException(
			BuildSectionInsertFailureMessage(resolvedRequest, response.ErrorInfo?.Message),
			ApplicationSectionCreateFailureClass.ServerError,
			sectionCreated: false,
			ServerErrorRetryGuidance);
	}

	/// <summary>
	/// The exact detail-less message Creatio's DataService <c>InsertQuery</c> emits when a section insert
	/// is rejected without any error detail. This is a <b>server-owned contract string</b> and the single
	/// load-bearing sentinel that gates the whole ENG-93089 contention reclassify/verify/retry recovery: the
	/// DataService <c>SyncReply/InsertQuery</c> route returns <c>errorInfo.message == "InsertQuery failed."</c>
	/// for a detail-less abort. If the server ever rewords or localizes it, update this constant AND the
	/// classifier tests (<c>IsDetailLessInsertRejection_Should*</c>) that lock the contract in both directions.
	/// </summary>
	internal const string DetailLessInsertRejectionMessage = "InsertQuery failed";

	/// <summary>
	/// Returns <see langword="true"/> when an <c>InsertQuery</c> <c>success:false</c> body carries no
	/// distinguishing detail — an empty message or exactly <see cref="DetailLessInsertRejectionMessage"/>
	/// (with or without a trailing period, case-insensitive, whitespace-trimmed) — which the caller reclassifies
	/// as a retryable <see cref="ApplicationSectionCreateFailureClass.Contention"/>. Any other non-empty message
	/// is a detailed rejection kept as a terminal <see cref="ApplicationSectionCreateFailureClass.ServerError"/>.
	/// </summary>
	internal static bool IsDetailLessInsertRejection(string? serverMessage) {
		string trimmed = serverMessage?.Trim() ?? string.Empty;
		return trimmed.Length == 0
			|| string.Equals(trimmed, DetailLessInsertRejectionMessage, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, DetailLessInsertRejectionMessage + ".", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Builds the classified <see cref="ApplicationSectionCreateFailureClass.Contention"/> failure surfaced
	/// after a detail-less rejection could not be recovered by verify+retry (ENG-93089).
	/// </summary>
	/// <param name="request">Resolved section-create request used to surface caption/code/application context.</param>
	/// <param name="sectionCreated">
	/// Post-failure verification outcome: <c>false</c> when the section was verified absent,
	/// <c>null</c> when verification itself failed.
	/// </param>
	private static ApplicationSectionCreateException BuildContentionFailure(
		ResolvedApplicationSectionCreateRequest request,
		bool? sectionCreated) {
		StringBuilder builder = new();
		builder.Append("Failed to create section '")
			.Append(request.Caption)
			.Append("' (code '")
			.Append(request.SectionCode)
			.Append("')");
		if (!string.IsNullOrWhiteSpace(request.ApplicationCode)) {
			builder.Append(" in application '")
				.Append(request.ApplicationCode)
				.Append('\'');
		}

		builder.Append(": Creatio aborted the section insert without a detailed reason (InsertQuery failed). "
			+ "This may be contention from creating sections in parallel, or a server-side rejection unrelated "
			+ "to concurrency — the server returned no detail to distinguish them.");
		return new ApplicationSectionCreateException(
			builder.ToString(),
			ApplicationSectionCreateFailureClass.Contention,
			sectionCreated,
			ContentionRetryGuidance);
	}

	private static int ResolveInsertTimeoutMilliseconds(int? insertTimeoutMsOverride = null) {
		// An explicit override (the MCP background path) wins over the env var and the default: the
		// response deadline guards the client, so the insert may run long enough to commit the section.
		if (insertTimeoutMsOverride is > 0) {
			return insertTimeoutMsOverride.Value;
		}

		string? raw = Environment.GetEnvironmentVariable(InsertTimeoutEnvironmentVariable);
		if (int.TryParse(raw, System.Globalization.NumberStyles.Integer,
				System.Globalization.CultureInfo.InvariantCulture, out int seconds) && seconds > 0) {
			return (int)Math.Min(seconds * 1000L, int.MaxValue);
		}

		return DefaultInsertTimeoutMs;
	}

	private static int ResolveReadbackTimeout(int? readbackTimeoutMsOverride) =>
		// A positive override (the MCP background path) bounds each readback HTTP call so a wedged
		// readback cannot park a thread/connection forever; the CLI path passes null and keeps the
		// patient Timeout.Infinite default. The 'is > 0' guard also rejects 0/-1 as a safety net.
		readbackTimeoutMsOverride is > 0 ? readbackTimeoutMsOverride.Value : Timeout.Infinite;

	/// <summary>
	/// Classifies a failed ApplicationSection insert into transport / creatio-timeout / server-error,
	/// or <c>null</c> when the failure is not network-shaped (preserving the original exception).
	/// </summary>
	private static ApplicationSectionCreateFailureClass? ClassifyInsertFailure(Exception exception) {
		bool sawHttpRequestException = false;
		foreach (Exception current in FlattenExceptionChain(exception)) {
			switch (current) {
				case WebException webException when ClassifyWebException(webException) is { } webClass:
					return webClass;
				case SocketException:
					return ApplicationSectionCreateFailureClass.Transport;
				case HttpRequestException { StatusCode: { } statusCode }:
					return ClassifyHttpStatus(statusCode);
				case HttpRequestException:
					// Keep walking the chain: an inner SocketException/TimeoutException is more precise.
					sawHttpRequestException = true;
					break;
				case TimeoutException or TaskCanceledException or OperationCanceledException:
					return ApplicationSectionCreateFailureClass.CreatioTimeout;
			}
		}

		return sawHttpRequestException ? ApplicationSectionCreateFailureClass.Transport : null;
	}

	private static ApplicationSectionCreateFailureClass? ClassifyWebException(WebException exception) =>
		exception.Status switch {
			WebExceptionStatus.ConnectFailure
				or WebExceptionStatus.NameResolutionFailure
				or WebExceptionStatus.ProxyNameResolutionFailure
				or WebExceptionStatus.SecureChannelFailure
				or WebExceptionStatus.TrustFailure => ApplicationSectionCreateFailureClass.Transport,
			WebExceptionStatus.Timeout
				or WebExceptionStatus.RequestCanceled
				or WebExceptionStatus.KeepAliveFailure
				or WebExceptionStatus.ReceiveFailure
				or WebExceptionStatus.ConnectionClosed
				or WebExceptionStatus.PipelineFailure => ApplicationSectionCreateFailureClass.CreatioTimeout,
			WebExceptionStatus.ProtocolError => ClassifyWebProtocolError(exception),
			_ => null
		};

	private static ApplicationSectionCreateFailureClass ClassifyWebProtocolError(WebException exception) =>
		exception.Response is HttpWebResponse httpResponse
			? ClassifyHttpStatus(httpResponse.StatusCode)
			: ApplicationSectionCreateFailureClass.ServerError;

	/// <summary>
	/// Transient statuses from a busy or restarting server (408/429/502/503/504) map to the
	/// retry-after-verification class instead of the non-retryable server-error class.
	/// </summary>
	private static ApplicationSectionCreateFailureClass ClassifyHttpStatus(HttpStatusCode statusCode) =>
		statusCode switch {
			HttpStatusCode.RequestTimeout
				or HttpStatusCode.TooManyRequests
				or HttpStatusCode.BadGateway
				or HttpStatusCode.ServiceUnavailable
				or HttpStatusCode.GatewayTimeout => ApplicationSectionCreateFailureClass.CreatioTimeout,
			_ => ApplicationSectionCreateFailureClass.ServerError
		};

	// Bounds pathological self-referencing exception chains during classification.
	private const int MaxFlattenedExceptions = 32;

	private static IEnumerable<Exception> FlattenExceptionChain(Exception exception) {
		Queue<Exception> pending = new();
		pending.Enqueue(exception);
		int guard = 0;
		while (pending.Count > 0 && guard++ < MaxFlattenedExceptions) {
			Exception current = pending.Dequeue();
			yield return current;
			if (current is AggregateException aggregate) {
				foreach (Exception inner in aggregate.InnerExceptions) {
					pending.Enqueue(inner);
				}
			} else if (current.InnerException is not null) {
				pending.Enqueue(current.InnerException);
			}
		}
	}

	/// <summary>
	/// Handles a timed-out ApplicationSection insert OUTSIDE the guard (the caller, <see cref="CommitGuardedInsert"/>,
	/// has already released the per-application lock on the timeout signal — PR #1002 RC-2): returns <c>true</c>
	/// (committed) when the section created by this call is (or becomes) visible despite the timeout, otherwise
	/// throws the classified timeout failure. It only VERIFIES visibility — the read-only success readback also
	/// runs unserialized.
	/// <para>
	/// When the insert budget expires the section transaction may still be committing server-side, so a single
	/// immediate readback frequently reports the section absent even though it commits moments later. The verify
	/// is therefore POLLED with backoff (<see cref="TimeoutRecoveryVerifyAttempts"/> attempts, a doubling delay
	/// capped at <see cref="TimeoutRecoveryMaxBackoff"/>, and a hard cumulative wall-clock cap of
	/// <see cref="TimeoutRecoveryTotalBudget"/>) before the timeout failure is surfaced, so a section that commits
	/// shortly after the budget expired is recovered as a success instead of a spurious failure (ENG-94419). The
	/// poll matches strictly by the id generated for THIS call, so it can never be recovered by a pre-existing
	/// section, and the cumulative cap keeps the post-timeout wall-clock under the MCP client request ceiling even
	/// when the verify readbacks themselves stall (PR #1002 RC-1). The <see cref="_delay"/> and
	/// <see cref="_recoveryTimestamp"/> seams make the backoff and the cap instant/deterministic under test.
	/// </para>
	/// The spinner is left running on the <c>true</c> return (the caller ends it once) and ended on the throw.
	/// </summary>
	private bool RecoverFromInsertTimeout(
		ResolvedApplicationSectionCreateRequest resolvedRequest,
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		int insertTimeoutMs,
		Exception cause) {
		bool? sectionVisible = TryVerifySectionExistsPolling(
			client,
			environmentSettings,
			resolvedRequest,
			TimeoutRecoveryVerifyAttempts,
			TimeoutRecoveryBackoff,
			TimeoutRecoveryTotalBudget);
		if (sectionVisible == true) {
			logger.WriteInfo(
				$"Insert response timed out after {insertTimeoutMs / 1000}s, but section "
				+ $"'{resolvedRequest.SectionCode}' is now visible — continuing with readback.");
			return true;
		}

		logger.EndSpinner(false);
		throw BuildTimeoutFailure(resolvedRequest, insertTimeoutMs, sectionVisible, cause);
	}

	// Bounded settle+poll for the CONTENTION verify: after a detail-less rejection a committed row may not
	// be visible yet, and a false "absent" would trigger a destructive retry, so retry the id-matched verify
	// a few times (PollDelay between attempts) before concluding absent. Returns true as soon as the section
	// is visible, false if ANY attempt definitively proved the section absent (retry-safe), and null only when
	// NO attempt produced a definitive answer (every attempt errored — genuinely unknown state).
	private const int ContentionVerifyAttempts = 3;

	// Bounded backoff poll for the TIMEOUT-RECOVERY verify (ENG-94419): when the insert budget expires the
	// section transaction may still be committing, so a single immediate readback frequently reports the
	// section absent even though it commits moments later. The id-matched verify is polled with a doubling
	// backoff (2s, 4s, 8s, capped at 8s) across TimeoutRecoveryVerifyAttempts attempts, so a section that
	// commits shortly after the budget expired is recovered as success. The five inter-attempt sleeps sum to
	// 30 s (2+4+8+8+8), so on a responsive server the last verify lands at ~30 s.
	//
	// TimeoutRecoveryTotalBudget is a HARD cumulative wall-clock cap that must STRICTLY EXCEED the backoff sum
	// (40 s > 30 s): otherwise the cap would fire on the responsive path purely from the sleeps and silently
	// drop the final attempt(s) — the exact slow-commit window this poll exists to cover (PR #1002 RC-3/RC-5).
	// With the headroom, a responsive server runs ALL TimeoutRecoveryVerifyAttempts attempts; the cap engages
	// only when the verify readbacks THEMSELVES consume real latency. Each verify is an HTTP select issued with
	// an explicit per-request timeout (VerificationTimeoutMs, 30 s — see TryVerifySectionExists), so a single
	// hung/stalled verify request is ABORTED at 30 s rather than left to run unbounded; the cumulative cap is
	// then re-checked between attempts. That per-request bound is what makes the cumulative cap effective — a
	// STALLED server (verifies each burning the full 30 s) could otherwise stretch recovery to attempts x 30 s +
	// sleeps (~210 s) and blow past the ~180 s client ceiling (PR #1002 RC-1/RC-C); the cap bounds the whole poll
	// to budget + at most one in-flight verify + one backoff (~40 + 30 + 8 = ~78 s worst case, ~168 s with the
	// 90 s insert — under 180 s). This ~168 s is the bound for the WHOLE create call, not per insert: at most ONE
	// recovery poll runs, because insert #1 timing out is mutually exclusive with the contention retry — a
	// TimedOut insert #1 makes CommitGuardedInsert return/throw before the retry is reached, and the retry runs
	// only on a Contention outcome (PR #1002 RC-B). The no-op delay seam +
	// injected timestamp seam make both instant/deterministic under test.
	internal const int TimeoutRecoveryVerifyAttempts = 6;
	private static readonly TimeSpan TimeoutRecoveryInitialBackoff = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan TimeoutRecoveryMaxBackoff = TimeSpan.FromSeconds(8);
	// Must strictly exceed the sum of the backoff delays (30 s) so the cap never drops a nominal attempt on a
	// responsive server; it engages only when verify HTTP latency consumes the headroom (PR #1002 RC-3/RC-5).
	private static readonly TimeSpan TimeoutRecoveryTotalBudget = TimeSpan.FromSeconds(40);

	// Doubling backoff (2s, 4s, 8s, 8s, ...) capped at TimeoutRecoveryMaxBackoff; attempt is 1-based.
	private static TimeSpan TimeoutRecoveryBackoff(int attempt) {
		double seconds = TimeoutRecoveryInitialBackoff.TotalSeconds * Math.Pow(2, attempt - 1);
		return TimeSpan.FromSeconds(Math.Min(seconds, TimeoutRecoveryMaxBackoff.TotalSeconds));
	}

	/// <summary>
	/// Runs the id-matched <see cref="TryVerifySectionExists"/> up to <see cref="ContentionVerifyAttempts"/>
	/// times with a fixed <see cref="PollDelay"/> between attempts, so a committed-but-not-yet-visible section
	/// is not misread as absent before the destructive contention retry. Thin wrapper over
	/// <see cref="TryVerifySectionExistsPolling"/> that fixes the contention-path attempt count and delay; see
	/// that method for the tri-state return contract (ENG-93089 #3595964299).
	/// </summary>
	private bool? TryVerifySectionExistsWithSettle(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		ResolvedApplicationSectionCreateRequest request) =>
		// The contention settle has no cumulative cap (TimeSpan.MaxValue) — only the fixed 3-attempt count and
		// PollDelay bound it — so its behavior is byte-identical to before the ENG-94419 refactor.
		TryVerifySectionExistsPolling(
			client, environmentSettings, request, ContentionVerifyAttempts, static _ => PollDelay, TimeSpan.MaxValue);

	/// <summary>
	/// Polls the id-matched <see cref="TryVerifySectionExists"/> up to <paramref name="attempts"/> times,
	/// sleeping <paramref name="backoffForAttempt"/>(attempt) between attempts, and stopping early once the
	/// cumulative wall-clock elapsed reaches <paramref name="totalBudget"/>. Shared by the contention settle
	/// (fixed delay, unbounded budget) and the timeout-recovery poll (backoff + hard budget, ENG-94419).
	/// </summary>
	/// <param name="client">Environment-scoped application client used for the readback query.</param>
	/// <param name="environmentSettings">Resolved environment settings for the target environment.</param>
	/// <param name="request">Resolved section-create request carrying the generated section id to match by.</param>
	/// <param name="attempts">Maximum number of verify attempts (>= 1).</param>
	/// <param name="backoffForAttempt">Delay to sleep after attempt N (1-based) before attempt N+1.</param>
	/// <param name="totalBudget">
	/// Cumulative wall-clock cap on the whole poll: after the first attempt, no further verify is started once
	/// elapsed reaches this. Bounds the total span even when individual verifies stall to their own
	/// <see cref="VerificationTimeoutMs"/> HTTP budget (PR #1002 RC-1). Pass <see cref="TimeSpan.MaxValue"/> for
	/// no cap (the contention settle, which is bounded by its attempt count alone).
	/// </param>
	/// <returns>
	/// Returns the MOST-INFORMATIVE outcome across all attempts (not merely the last): <c>true</c> as soon as
	/// any attempt finds the section visible; <c>false</c> when ANY attempt definitively proved the section
	/// absent (retry-safe) and none found it visible; <c>null</c> ONLY when no attempt produced a definitive
	/// answer (every attempt errored / returned <c>null</c>, so the section state is genuinely unknown). This
	/// means a sequence such as <c>[false, false, null]</c> returns <c>false</c>, not <c>null</c>, so the
	/// caller's id-matched auto-retry is not suppressed under the heavy same-app load this path exists to
	/// recover from (ENG-93089 #3595964299).
	/// </returns>
	private bool? TryVerifySectionExistsPolling(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		ResolvedApplicationSectionCreateRequest request,
		int attempts,
		Func<int, TimeSpan> backoffForAttempt,
		TimeSpan totalBudget) {
		long startTimestamp = _recoveryTimestamp();
		bool sawDefinitiveAbsent = false;
		for (int attempt = 1; attempt <= attempts; attempt++) {
			bool? sectionVisible = TryVerifySectionExists(client, environmentSettings, request);
			if (sectionVisible == true) {
				return true;
			}

			if (sectionVisible == false) {
				sawDefinitiveAbsent = true;
			}

			if (attempt >= attempts) {
				break;
			}

			// Cumulative cap, checked AFTER each verify and BEFORE its backoff sleep: once the whole poll has run
			// for totalBudget, stop without sleeping and without another verify. Placing the check here (not at the
			// top of the loop) means the final attempt always runs and no trailing backoff is ever slept when no
			// verify follows it; a stalled server (each verify burning VerificationTimeoutMs) can add at most one
			// more in-flight verify past the budget rather than attempts x that HTTP budget (PR #1002 RC-1/RC-5).
			if (System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp, _recoveryTimestamp()) >= totalBudget) {
				break;
			}

			_delay(backoffForAttempt(attempt));
		}

		// Prefer a definitive "absent" over "unknown": if any attempt proved absence, the id-matched retry is
		// PK-safe, so return false. null is reserved for the case where no attempt ever answered.
		return sawDefinitiveAbsent ? false : (bool?)null;
	}

	/// <summary>
	/// Bounded post-timeout side-effect check: returns <c>true</c>/<c>false</c> when the
	/// ApplicationSection readback answered, or <c>null</c> when verification itself failed.
	/// Matches strictly by the section identifier generated for this call, so a pre-existing
	/// section bound to the same entity can never produce a false-positive recovery.
	/// </summary>
	private bool? TryVerifySectionExists(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		ResolvedApplicationSectionCreateRequest request) {
		try {
			// Neutral wording: this verification is shared by the timeout-recovery and the detail-less
			// contention paths, so it must not claim the insert "timed out" (in the contention path the
			// insert was rejected, not timed out).
			logger.WriteInfo(
				$"Verifying whether section '{request.SectionCode}' was created despite the failed insert response...");
			ApplicationSectionSelectQueryResponseDto response =
				SelectQueryHelper.ExecuteSelectQuery<ApplicationSectionSelectQueryResponseDto>(
					client,
					serviceUrlBuilderFactory.Create(environmentSettings),
					BuildSectionSelectQuery(request.ApplicationId),
					VerificationTimeoutMs);
			return response.Rows.Any(row =>
				string.Equals(row.Id, request.Id, StringComparison.OrdinalIgnoreCase));
		} catch (Exception verificationError) {
			// Verification is best-effort by design: its outcome only refines the diagnostic
			// (`section-created: unknown` instead of true/false), so any failure is reported, not thrown.
			logger.WriteInfo($"Post-timeout verification readback failed: {verificationError.Message}");
			return null;
		}
	}

	private static ApplicationSectionCreateException BuildPreparationFailure(
		ApplicationSectionCreateRequest request,
		ApplicationSectionCreateFailureClass failureClass,
		Exception cause) =>
		new(
			$"Failed to create section '{request.Caption}' in application '{request.ApplicationCode}': a "
			+ $"preparation step failed before the section insert was attempted ({RootCauseMessage(cause)}).",
			failureClass,
			sectionCreated: false,
			PreparationRetryGuidance,
			cause);

	private static ApplicationSectionCreateException BuildTransportFailure(
		ResolvedApplicationSectionCreateRequest request,
		Exception cause) =>
		new(
			$"Failed to create section '{request.Caption}' (code '{request.SectionCode}'): the Creatio server "
			+ $"could not be reached ({RootCauseMessage(cause)}). The request never reached the server, so no "
			+ "section was created.",
			ApplicationSectionCreateFailureClass.Transport,
			sectionCreated: false,
			TransportRetryGuidance,
			cause);

	private static ApplicationSectionCreateException BuildTimeoutFailure(
		ResolvedApplicationSectionCreateRequest request,
		int insertTimeoutMs,
		bool? sectionVisible,
		Exception cause) {
		string verificationOutcome = sectionVisible is null
			? "The post-timeout verification readback also failed, so it is unknown whether the section was created."
			: $"A post-timeout check did not find section '{request.SectionCode}' yet — Creatio may still be "
			+ "processing the insert.";
		return new ApplicationSectionCreateException(
			$"Creatio did not respond within {insertTimeoutMs / 1000}s while creating section "
			+ $"'{request.Caption}' (code '{request.SectionCode}'). {verificationOutcome}",
			ApplicationSectionCreateFailureClass.CreatioTimeout,
			sectionVisible,
			sectionVisible is null ? TimeoutUnknownRetryGuidance : TimeoutNotCreatedRetryGuidance,
			cause);
	}

	private static ApplicationSectionCreateException BuildServerErrorFailure(
		ResolvedApplicationSectionCreateRequest request,
		Exception cause) =>
		new(
			$"Failed to create section '{request.Caption}' (code '{request.SectionCode}'): Creatio returned an "
			+ $"error response ({RootCauseMessage(cause)}).",
			ApplicationSectionCreateFailureClass.ServerError,
			sectionCreated: false,
			ServerErrorRetryGuidance,
			cause);

	private static string RootCauseMessage(Exception exception) =>
		exception.GetBaseException().Message;

	private ApplicationSectionCreateResult LoadCreatedSection(
		ApplicationInfoResult beforeInfo,
		ResolvedApplicationSectionCreateRequest request,
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		string effectiveCultureName,
		Func<string?, string?, AppPackageReference, ApplicationInfoResult> loadApplicationInfo,
		AppTargetPackagePrediction prediction,
		int readbackTimeout = Timeout.Infinite) {
		Exception? lastError = null;
		for (int attempt = 1; attempt <= PollAttempts; attempt++) {
			try {
				logger.WriteInfo($"Waiting for section '{request.SectionCode}' to be ready... (attempt {attempt}/{PollAttempts})");
				List<string> warnings = [];
				ApplicationSectionRecord createdSection = GetSectionRecord(
					client,
					environmentSettings,
					request.ApplicationId,
					request.Id,
					request.SectionCode,
					entitySchemaName: request.EntitySchemaName,
					requestTimeout: readbackTimeout);
				AppPackageReference? landingPackage = ResolveLandingPackage(
					client, environmentSettings, request, createdSection.Code, attempt == PollAttempts, warnings,
					readbackTimeout);
				ApplicationInfoResult afterInfo = landingPackage is null
					? beforeInfo
					: loadApplicationInfo(null, request.ApplicationCode, landingPackage);
				SetIconBackground(client, environmentSettings, createdSection, request.IconBackground, readbackTimeout);
				string? entitySchemaName = string.IsNullOrWhiteSpace(createdSection.EntitySchemaName)
					? request.EntitySchemaName
					: createdSection.EntitySchemaName;
				ApplicationEntityInfoResult? entity = null;
				IReadOnlyList<PageListItem> createdPages = [];
				if (landingPackage is not null) {
					(entity, createdPages) = ResolveCreatedContent(beforeInfo, afterInfo, prediction,
						request.SectionCode, createdSection.Code, entitySchemaName);
					AddLandingPackageWarnings(request, prediction, landingPackage, warnings);
				}
				return new ApplicationSectionCreateResult(
					landingPackage?.UId ?? string.Empty,
					landingPackage?.Name ?? string.Empty,
					afterInfo.ApplicationId ?? request.ApplicationId,
					afterInfo.ApplicationName ?? request.ApplicationName,
					afterInfo.ApplicationCode ?? request.ApplicationCode,
					afterInfo.ApplicationVersion ?? request.ApplicationVersion,
					new ApplicationSectionInfoResult(
						createdSection.Id,
						createdSection.Code,
						ResolveLocalizedCaption(createdSection.Caption, request.Caption, effectiveCultureName),
						createdSection.Description,
						entitySchemaName,
						// The ApplicationSection readback returns an empty PackageId (ENG-107381).
						landingPackage?.UId,
						createdSection.SectionSchemaUId,
						createdSection.LogoId,
						request.IconBackground,
						createdSection.ClientTypeId),
					entity,
					createdPages,
					warnings.Count > 0 ? warnings : null);
			} catch (Exception exception) {
				lastError = exception;
				if (attempt < PollAttempts) {
					_delay(PollDelay);
				}
			}
		}

		throw new InvalidOperationException(
			$"Section '{request.SectionCode}' was created but its metadata could not be loaded after {PollAttempts} attempts. Last error: {lastError!.Message}",
			lastError);
	}

	/// <summary>
	/// Resolves the entity and pages the section created in its landing package.
	/// </summary>
	private static (ApplicationEntityInfoResult? Entity, IReadOnlyList<PageListItem> Pages) ResolveCreatedContent(
		ApplicationInfoResult beforeInfo,
		ApplicationInfoResult afterInfo,
		AppTargetPackagePrediction prediction,
		string requestedSectionCode,
		string? storedSectionCode,
		string? entitySchemaName) {
		// Without a deterministic prediction the before-snapshot is empty. That is exact for a new package, but
		// an existing landing package already holds entities and pages, so keep only the section's own ones.
		bool beforeSnapshotIsEmpty = !prediction.IsDeterministic
			&& prediction.Kind != AppTargetPackageKind.NewPackage;
		string? entityName = beforeSnapshotIsEmpty && string.IsNullOrWhiteSpace(entitySchemaName)
			? requestedSectionCode
			: entitySchemaName;
		ApplicationEntityInfoResult? entity = ResolveEntity(afterInfo, beforeInfo, entityName);
		IReadOnlyList<PageListItem> createdPages = ResolveCreatedPages(beforeInfo, afterInfo);
		if (!beforeSnapshotIsEmpty) {
			return (entity, createdPages);
		}
		string[] pagePrefixes = new[] { storedSectionCode, requestedSectionCode }
			.Where(code => !string.IsNullOrWhiteSpace(code))
			.Select(code => code + "_")
			.ToArray();
		return (entity, createdPages
			.Where(page => pagePrefixes.Any(prefix =>
				page.SchemaName?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true))
			.ToList());
	}

	/// <summary>
	/// Finds the package the section landed in from its <c>SysModuleEntity_&lt;Code&gt;</c> data binding. On the
	/// last poll attempt a missing binding produces a warning and returns the predicted package when available,
	/// or <see langword="null"/> when the package is unknown. The section is already committed in either case.
	/// </summary>
	private AppPackageReference? ResolveLandingPackage(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		ResolvedApplicationSectionCreateRequest request,
		string? storedSectionCode,
		bool isLastAttempt,
		List<string> warnings,
		int readbackTimeout) {
		// The stored code can differ from the code sent (for a platform entity Creatio stores the entity name,
		// ENG-88782), so the binding is looked up by the code clio sent first, then by the stored code.
		IServiceUrlBuilder urlBuilder = serviceUrlBuilderFactory.Create(environmentSettings);
		IEnumerable<string> sectionCodes = new[] { request.SectionCode, storedSectionCode }
			.Where(code => !string.IsNullOrWhiteSpace(code))
			.Distinct(StringComparer.OrdinalIgnoreCase);
		string? readFailure = null;
		try {
			foreach (string sectionCode in sectionCodes) {
				AppPackageReference? landingPackage = appTargetPackageResolver.FindSectionPackage(
					client,
					urlBuilder,
					sectionCode,
					request.ApplicationId,
					request.PredictedPackageUId,
					readbackTimeout);
				if (landingPackage is not null) {
					return landingPackage;
				}
			}
		} catch (Exception readException) when (isLastAttempt) {
			// The binding lookup reads the same SysPackage* tables a tolerated prediction failure can come from
			// (restricted SysPackageInInstalledApp). The section is already committed, so on the last attempt a
			// read failure is reported like a missing binding instead of failing the create.
			readFailure = RootCauseMessage(readException);
		}

		string bindingName = AppTargetPackageResolver.SectionEntityBindingPrefix + request.SectionCode;
		if (!isLastAttempt) {
			throw new InvalidOperationException(
				$"Data binding '{bindingName}' of section '{request.SectionCode}' was not found yet.");
		}

		string bindingState = readFailure is null
			? "was not found"
			: $"could not be read ({readFailure})";
		string warning = $"Section '{request.SectionCode}' was created, but its data binding '{bindingName}' {bindingState}, so "
			+ "the package it landed in could not be confirmed";
		if (!string.IsNullOrWhiteSpace(request.PredictedPackageUId)
			&& !string.IsNullOrWhiteSpace(request.PredictedPackageName)) {
			warnings.Add($"{warning}; reporting the predicted package '{request.PredictedPackageName}'.");
			return new AppPackageReference(request.PredictedPackageUId, request.PredictedPackageName);
		}

		warnings.Add($"{warning}.");
		return null;
	}

	private static void AddLandingPackageWarnings(
		ResolvedApplicationSectionCreateRequest request,
		AppTargetPackagePrediction prediction,
		AppPackageReference landingPackage,
		List<string> warnings) {
		if (prediction.Kind == AppTargetPackageKind.NewPackage) {
			warnings.Add(
				$"Application '{request.ApplicationCode}' had no editable package, so Creatio created package "
				+ $"'{landingPackage.Name}' for section '{request.SectionCode}' and made it the application's current package.");
		}

		if (!string.IsNullOrWhiteSpace(request.RequestedPackageName)
			&& !string.Equals(request.RequestedPackageName, landingPackage.Name, StringComparison.OrdinalIgnoreCase)) {
			warnings.Add(
				$"Section '{request.SectionCode}' was created in package '{landingPackage.Name}', not in the requested "
				+ $"package '{request.RequestedPackageName}'. The section exists; clio cannot move it to another package.");
		}
	}

	private void SetIconBackground(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		ApplicationSectionRecord section,
		string iconBackground,
		int requestTimeout = Timeout.Infinite) {
		string body = JsonSerializer.Serialize(BuildIconBackgroundUpdateBody(section, iconBackground), JsonOptions);
		string responseBody = client.ExecutePostRequest(
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Update, environmentSettings),
			body,
			requestTimeout);
		UpdateQueryResponseDto response = JsonSerializer.Deserialize<UpdateQueryResponseDto>(responseBody, JsonOptions)
			?? throw new InvalidOperationException("Icon background UpdateQuery returned an empty response.");
		if (!response.Success) {
			throw new InvalidOperationException(response.ErrorInfo?.Message ?? "Icon background UpdateQuery failed.");
		}
	}

	private static object BuildIconBackgroundUpdateBody(ApplicationSectionRecord section, string iconBackground) {
		Dictionary<string, object> columnItems = new(StringComparer.Ordinal) {
			["Id"] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, section.Id),
			["ApplicationId"] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, section.ApplicationId),
			[LogoIdField] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, section.LogoId ?? string.Empty),
			[PackageIdField] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, section.PackageId ?? string.Empty),
			["IconBackground"] = CreateParameterExpression(SelectQueryHelper.TextDataValueType, iconBackground)
		};
		return new Dictionary<string, object> {
			["__type"] = "Terrasoft.Nui.ServiceModel.DataContract.UpdateQuery",
			["operationType"] = 2,
			["rootSchemaName"] = ApplicationSectionSchemaName,
			["isForceUpdate"] = false,
			["columnValues"] = new {
				items = columnItems
			},
			["filters"] = new {
				filterType = 6,
				isEnabled = true,
				trimDateTimeParameterToDate = false,
				logicalOperation = 0,
				items = new {
					primaryFilter = new {
						filterType = 1,
						comparisonType = 3,
						isEnabled = true,
						trimDateTimeParameterToDate = false,
						leftExpression = new {
							expressionType = 0,
							columnPath = "Id"
						},
						rightExpression = new {
							expressionType = 2,
							parameter = new {
								dataValueType = SelectQueryHelper.TextDataValueType,
								value = section.Id
							}
						}
					}
				}
			}
		};
	}

	private static object BuildSectionSelectQuery(string applicationId) =>
		SelectQueryHelper.BuildSelectQuery(
			ApplicationSectionSchemaName,
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
				new SelectQueryHelper.SelectQueryColumnDefinition(ApplicationIdJsonField, ApplicationIdJsonField),
				new SelectQueryHelper.SelectQueryColumnDefinition("Caption", "Caption"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Code", "Code"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Description", "Description"),
				new SelectQueryHelper.SelectQueryColumnDefinition("EntitySchemaName", "EntitySchemaName"),
				new SelectQueryHelper.SelectQueryColumnDefinition(PackageIdField, PackageIdField),
				new SelectQueryHelper.SelectQueryColumnDefinition("SectionSchemaUId", "SectionSchemaUId"),
				new SelectQueryHelper.SelectQueryColumnDefinition(LogoIdField, LogoIdField),
				new SelectQueryHelper.SelectQueryColumnDefinition("IconBackground", "IconBackground"),
				new SelectQueryHelper.SelectQueryColumnDefinition("ClientTypeId", "ClientTypeId")
			],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition(
					ApplicationIdJsonField,
					applicationId,
					SelectQueryHelper.GuidDataValueType)
			]);

	private ApplicationSectionRecord GetSectionRecord(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		string applicationId,
		string sectionId,
		string sectionCode,
		string? entitySchemaName = null,
		int requestTimeout = Timeout.Infinite) {
		ApplicationSectionSelectQueryResponseDto response = SelectQueryHelper.ExecuteSelectQuery<ApplicationSectionSelectQueryResponseDto>(
			client,
			serviceUrlBuilderFactory.Create(environmentSettings),
			BuildSectionSelectQuery(applicationId),
			requestTimeout);
		string searchDescription = string.IsNullOrWhiteSpace(entitySchemaName)
			? $"'{sectionCode}'"
			: $"'{sectionCode}' or entity schema name '{entitySchemaName}'";
		// Prefer the identifier generated for this call: it can never match a pre-existing
		// section, unlike the code/entity fallback kept for servers that rewrite the section id.
		return response.Rows
				.FirstOrDefault(row => string.Equals(row.Id, sectionId, StringComparison.OrdinalIgnoreCase))
			?? response.Rows
				.FirstOrDefault(row =>
					string.Equals(row.Code, sectionCode, StringComparison.OrdinalIgnoreCase)
					|| (!string.IsNullOrWhiteSpace(entitySchemaName)
						&& string.Equals(row.EntitySchemaName, entitySchemaName, StringComparison.OrdinalIgnoreCase)))
			?? throw new InvalidOperationException(
				$"Section {searchDescription} was not found in application '{applicationId}'.");
	}

	private static ApplicationEntityInfoResult? ResolveEntity(
		ApplicationInfoResult afterInfo,
		ApplicationInfoResult beforeInfo,
		string? entitySchemaName) {
		if (!string.IsNullOrWhiteSpace(entitySchemaName)) {
			return afterInfo.Entities.FirstOrDefault(entity =>
				string.Equals(entity.Name, entitySchemaName, StringComparison.OrdinalIgnoreCase));
		}

		HashSet<string> previousEntities = beforeInfo.Entities
			.Select(entity => entity.Name)
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		return afterInfo.Entities.FirstOrDefault(entity => !previousEntities.Contains(entity.Name));
	}

	private static IReadOnlyList<PageListItem> ResolveCreatedPages(
		ApplicationInfoResult beforeInfo,
		ApplicationInfoResult afterInfo) {
		HashSet<string> previousPageKeys = (beforeInfo.Pages ?? [])
			.Select(CreatePageIdentity)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		return (afterInfo.Pages ?? [])
			.Where(page => !previousPageKeys.Contains(CreatePageIdentity(page)))
			.ToList();
	}

	private static string CreatePageIdentity(PageListItem page) =>
		$"{page.SchemaName}|{page.UId}|{page.PackageName}";

	private static string ResolveLocalizedCaption(string? value, string fallbackCaption, string? effectiveCultureName = null) {
		if (string.IsNullOrWhiteSpace(value)) {
			return fallbackCaption;
		}

		try {
			Dictionary<string, string>? localizedValues = JsonSerializer.Deserialize<Dictionary<string, string>>(
				value,
				new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
			if (localizedValues is null || localizedValues.Count == 0) {
				return value;
			}

			// Show the readback caption in the effective culture when that culture key exists in the
			// returned map. Otherwise prefer the en-US value, then any non-empty value. The host
			// machine locale is never consulted here.
			if (!string.IsNullOrWhiteSpace(effectiveCultureName)
				&& localizedValues.TryGetValue(effectiveCultureName, out string? effectiveCaption)
				&& !string.IsNullOrWhiteSpace(effectiveCaption)) {
				return effectiveCaption;
			}

			if (localizedValues.TryGetValue("en-US", out string? enUsCaption) &&
				!string.IsNullOrWhiteSpace(enUsCaption)) {
				return enUsCaption;
			}

			string? firstValue = localizedValues.Values.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item));
			return string.IsNullOrWhiteSpace(firstValue) ? fallbackCaption : firstValue;
		} catch (JsonException) {
			return value;
		}
	}

	private object BuildInsertBody(ResolvedApplicationSectionCreateRequest request) {
		Dictionary<string, object> items = new(StringComparer.Ordinal) {
			["Id"] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, request.Id),
			["Caption"] = CreateParameterExpression(
				SelectQueryHelper.TextDataValueType,
				request.Caption),
			[ApplicationIdJsonField] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, request.ApplicationId),
			[LogoIdField] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, request.IconId),
			["IconBackground"] = CreateParameterExpression(SelectQueryHelper.TextDataValueType, request.IconBackground),
			["Type"] = CreateParameterExpression(SelectQueryHelper.IntDataValueType, SectionTypeNormal),
			["Code"] = CreateParameterExpression(SelectQueryHelper.TextDataValueType, request.SectionCode)
		};
		if (!string.IsNullOrWhiteSpace(request.Description)) {
			items["Description"] = CreateParameterExpression(SelectQueryHelper.TextDataValueType, request.Description);
		}

		if (!string.IsNullOrWhiteSpace(request.EntitySchemaName)) {
			items["EntitySchemaName"] = CreateParameterExpression(
				SelectQueryHelper.TextDataValueType,
				request.EntitySchemaName);
		}

		if (!string.IsNullOrWhiteSpace(request.ClientTypeId)) {
			items["ClientTypeId"] = CreateParameterExpression(SelectQueryHelper.GuidDataValueType, request.ClientTypeId);
		}

		return new {
			rootSchemaName = ApplicationSectionSchemaName,
			columnValues = new {
				items
			}
		};
	}

	private static object CreateParameterExpression(int dataValueType, object value) =>
		new {
			expressionType = 2,
			parameter = new {
				dataValueType,
				value
			}
		};

	private string ResolveRandomIconId(IApplicationClient client, EnvironmentSettings environmentSettings) {
		string responseBody = client.ExecutePostRequest(
			serviceUrlBuilder.Build(SelectQueryRoute, environmentSettings),
			JsonSerializer.Serialize(BuildRandomIconQuery()));
		IconSelectQueryResponseDto response = JsonSerializer.Deserialize<IconSelectQueryResponseDto>(responseBody, JsonOptions)
			?? throw new InvalidOperationException("SysAppIcons query returned an empty response.");
		if (!response.Success) {
			throw new InvalidOperationException(response.ErrorInfo?.Message ?? "Failed to query SysAppIcons.");
		}

		if (response.Rows.Count == 0) {
			throw new InvalidOperationException("No icons found in SysAppIcons.");
		}

		int index = Random.Shared.Next(response.Rows.Count);
		return response.Rows[index].Id;
	}

	private static object BuildRandomIconQuery() =>
		new {
			rootSchemaName = "SysAppIcons",
			operationType = 0,
			allColumns = false,
			isDistinct = false,
			ignoreDisplayValues = false,
			rowCount = -1,
			rowsOffset = -1,
			isPageable = false,
			conditionalValues = (object?)null,
			isHierarchical = false,
			hierarchicalMaxDepth = 0,
			hierarchicalColumnFiltersValue = new {
				filterType = 6,
				isEnabled = true,
				items = new Dictionary<string, object>(),
				logicalOperation = 0,
				trimDateTimeParameterToDate = false
			},
			hierarchicalColumnName = (string?)null,
			hierarchicalColumnValue = (object?)null,
			hierarchicalFullDataLoad = false,
			useLocalization = false,
			useRecordDeactivation = false,
			columns = new {
				items = new Dictionary<string, object> {
					["Id"] = new {
						expression = new {
							expressionType = 0,
							columnPath = "Id"
						},
						orderDirection = 0,
						orderPosition = -1,
						isVisible = true
					}
				}
			},
			filters = new {
				filterType = 6,
				isEnabled = true,
				logicalOperation = 0,
				trimDateTimeParameterToDate = false,
				items = new Dictionary<string, object>()
			},
			__type = "Terrasoft.Nui.ServiceModel.DataContract.SelectQuery",
			queryKind = 0,
			serverESQCacheParameters = new {
				cacheLevel = 0,
				cacheGroup = string.Empty,
				cacheItemName = string.Empty
			},
			queryOptimize = false,
			useMetrics = false,
			querySource = 0
		};

	/// <summary>
	/// Resolves the section code to insert: uses the explicit caller-supplied code when provided
	/// (ensuring the environment schema-name prefix and validating it is a Latin identifier), otherwise
	/// generates one from the caption.
	/// </summary>
	/// <param name="request">Section creation request carrying the optional explicit code and the caption.</param>
	/// <param name="schemaNamePrefix">Environment schema-name prefix (for example <c>Usr</c>).</param>
	/// <returns>A valid Latin section code.</returns>
	private static string ResolveSectionCode(ApplicationSectionCreateRequest request, string schemaNamePrefix) {
		if (string.IsNullOrWhiteSpace(request.Code)) {
			return GenerateCodeFromCaption(request.Caption, schemaNamePrefix);
		}

		string explicitCode = request.Code.Trim();
		if (!string.IsNullOrEmpty(schemaNamePrefix)) {
			if (explicitCode.StartsWith(schemaNamePrefix, StringComparison.OrdinalIgnoreCase)) {
				// Re-canonicalize casing: --code usrContacts with prefix Usr becomes UsrContacts.
				explicitCode = schemaNamePrefix + explicitCode[schemaNamePrefix.Length..];
			} else {
				explicitCode = schemaNamePrefix + explicitCode;
			}
		}

		if (!SectionCodeRegex.IsMatch(explicitCode)) {
			throw new ArgumentException(
				$"Section code '{explicitCode}' is invalid. Section codes must start with a Latin letter and contain only "
				+ "Latin letters, digits, or underscore.",
				nameof(request));
		}

		return explicitCode;
	}

	private static string GenerateCodeFromCaption(string caption, string schemaNamePrefix) {
		string[] words = CodeWordRegex.Split(caption.Trim())
			.Where(item => !string.IsNullOrWhiteSpace(item))
			.ToArray();
		if (words.Length == 0) {
			throw new ArgumentException(
				$"Caption '{caption}' has no Latin letters or digits to generate a section code. "
				+ "Provide an explicit code via --code (for example --code UsrContacts), or use a Latin caption.",
				nameof(caption));
		}

		StringBuilder builder = new(schemaNamePrefix);
		foreach (string word in words) {
			string normalizedWord = NormalizeWord(word);
			if (!string.IsNullOrWhiteSpace(normalizedWord)) {
				builder.Append(normalizedWord);
			}
		}

		int prefixLength = schemaNamePrefix.Length;
		if (builder.Length == prefixLength) {
			throw new ArgumentException(
				$"Caption '{caption}' has no Latin letters or digits to generate a section code. "
				+ "Provide an explicit code via --code (for example --code UsrContacts), or use a Latin caption.",
				nameof(caption));
		}

		if (prefixLength < builder.Length && char.IsDigit(builder[prefixLength])) {
			builder.Insert(prefixLength, "_");
		}

		return builder.ToString();
	}

	private static string NormalizeWord(string value) {
		// Section codes must be Latin identifiers, so only ASCII letters/digits feed the generated code.
		// Non-Latin captions (for example Cyrillic "Контакти") therefore yield no code and are reported as an
		// actionable error that points the caller at --code, instead of producing an invalid code that the
		// Creatio InsertQuery silently rejects.
		string sanitizedValue = new(value.Where(char.IsAsciiLetterOrDigit).ToArray());
		if (string.IsNullOrWhiteSpace(sanitizedValue)) {
			return string.Empty;
		}

		return sanitizedValue.Length == 1
			? sanitizedValue.ToUpperInvariant()
			: char.ToUpperInvariant(sanitizedValue[0]) + sanitizedValue[1..];
	}

	private static string GenerateRandomHexColor() => ApplicationSectionColorPalette.PickRandom();

	private sealed class InsertQueryResponseDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorInfo")]
		public ErrorInfoDto? ErrorInfo { get; set; }
	}

	private sealed class UpdateQueryResponseDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorInfo")]
		public ErrorInfoDto? ErrorInfo { get; set; }
	}

	private sealed class ErrorInfoDto {
		[JsonPropertyName("message")]
		public string? Message { get; set; }
	}

	private sealed class SysSchemaExistsResponseDto : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<SysSchemaNameRowDto> Rows { get; set; } = [];
	}

	private sealed class SysSchemaNameRowDto {
		[JsonPropertyName("Name")]
		public string? Name { get; set; }
	}

	private sealed class IconSelectQueryResponseDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorInfo")]
		public ErrorInfoDto? ErrorInfo { get; set; }

		[JsonPropertyName("rows")]
		public List<IconRowDto> Rows { get; set; } = [];
	}

	private sealed class IconRowDto {
		[JsonPropertyName("Id")]
		public string Id { get; set; } = string.Empty;
	}

	private sealed class ApplicationSectionSelectQueryResponseDto : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<ApplicationSectionRecord> Rows { get; set; } = [];
	}

	private sealed record ResolvedApplicationSectionCreateRequest(
		string Id,
		string ApplicationId,
		string ApplicationName,
		string ApplicationCode,
		string? ApplicationVersion,
		string? PredictedPackageUId,
		string? PredictedPackageName,
		string Caption,
		string SectionCode,
		string? Description,
		string? EntitySchemaName,
		bool WithMobilePages,
		string IconId,
		string IconBackground,
		string? ClientTypeId,
		string? RequestedPackageName);
}

/// <summary>
/// Creates a section inside an existing installed application and prints the structured readback payload.
/// </summary>
public sealed class CreateAppSectionCommand(
	IApplicationSectionCreateService applicationSectionCreateService,
	ILogger logger)
	: Command<CreateAppSectionOptions> {
	/// <inheritdoc />
	public override int Execute(CreateAppSectionOptions options) {
		try {
			ArgumentNullException.ThrowIfNull(options);
			if (string.IsNullOrWhiteSpace(options.Environment)) {
				throw new InvalidOperationException("Environment name is required.");
			}
			CreateAppSectionOptions.ValidateMobilePagesOption(options.WithMobilePagesValue);

			ApplicationSectionCreateResult result = applicationSectionCreateService.CreateSection(
				options.Environment,
				new ApplicationSectionCreateRequest(
					options.ApplicationCode,
					options.Caption,
					options.Description,
					options.EntitySchemaName,
					options.WithMobilePages,
					options.IconBackground,
					options.CaptionCulture,
					options.Code,
					options.PackageName));
			foreach (string warning in result.Warnings ?? []) {
				logger.WriteWarning(warning);
			}

			if (!string.IsNullOrWhiteSpace(result.NextStep)) {
				logger.WriteInfo(result.NextStep);
			}

			logger.WriteInfo(JsonSerializer.Serialize(result));
			return 0;
		} catch (ApplicationSectionCreateException exception) {
			logger.WriteError(exception.Message);
			logger.WriteError($"Next step: {exception.RetryGuidance}");
			return 1;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Request payload for existing-app section creation.
/// </summary>
/// <param name="ApplicationCode">Installed application code.</param>
/// <param name="Caption">Section caption.</param>
/// <param name="Description">Optional section description.</param>
/// <param name="EntitySchemaName">Optional existing entity schema name. When provided, the section reuses that entity.</param>
/// <param name="WithMobilePages">Whether to create mobile pages.</param>
/// <param name="IconBackground">Optional icon background color in #RRGGBB format. Defaults to a random color when omitted.</param>
/// <param name="Code">Optional explicit section code (Latin identifier). When omitted, the code is generated from the caption.</param>
/// <param name="PackageName">Optional package the section must land in. When the platform would use another package,
/// or the outcome cannot be predicted, creation is refused before any change; the application's current package is
/// never switched.</param>
public sealed record ApplicationSectionCreateRequest(
	string ApplicationCode,
	string Caption,
	string? Description = null,
	string? EntitySchemaName = null,
	bool WithMobilePages = true,
	string? IconBackground = null,
	string? CaptionCulture = null,
	string? Code = null,
	string? PackageName = null);

/// <summary>
/// Structured result for existing-app section creation.
/// </summary>
/// <param name="PackageUId">Identifier of the landing package from the data binding or prediction. Empty when
/// neither identifies a package.</param>
/// <param name="PackageName">Name of the reported package, or empty when no package could be identified.</param>
/// <param name="ApplicationId">Installed application identifier.</param>
/// <param name="ApplicationName">Installed application display name.</param>
/// <param name="ApplicationCode">Installed application code.</param>
/// <param name="ApplicationVersion">Installed application version.</param>
/// <param name="Section">Created section metadata.</param>
/// <param name="Entity">Created or targeted entity metadata.</param>
/// <param name="Pages">Pages created by the section flow when available.</param>
/// <param name="Warnings">Non-fatal findings, for example a failed navigation cache reset; <see langword="null"/>
/// when there are none.</param>
/// <param name="NextStep">What the caller does next when an open browser tab does not show the new section.</param>
public sealed record ApplicationSectionCreateResult(
	string PackageUId,
	string PackageName,
	string ApplicationId,
	string ApplicationName,
	string ApplicationCode,
	string? ApplicationVersion,
	ApplicationSectionInfoResult Section,
	ApplicationEntityInfoResult? Entity,
	IReadOnlyList<PageListItem> Pages,
	IReadOnlyList<string>? Warnings = null,
	string? NextStep = null);

/// <summary>
/// Structured section metadata returned by existing-app section creation.
/// </summary>
/// <param name="Id">Section identifier.</param>
/// <param name="Code">Section code.</param>
/// <param name="Caption">Section caption.</param>
/// <param name="Description">Optional section description.</param>
/// <param name="EntitySchemaName">Target entity schema name.</param>
/// <param name="PackageId">Identifier (UId) of the reported package, when available.</param>
/// <param name="SectionSchemaUId">Generated section schema identifier when available.</param>
/// <param name="IconId">Resolved icon identifier.</param>
/// <param name="IconBackground">Resolved icon background color.</param>
/// <param name="ClientTypeId">Optional client type selector used for page generation.</param>
public sealed record ApplicationSectionInfoResult(
	string Id,
	string Code,
	string Caption,
	string? Description,
	string? EntitySchemaName,
	string? PackageId,
	string? SectionSchemaUId,
	string? IconId,
	string? IconBackground,
	string? ClientTypeId);

/// <summary>
/// Section readback row from the ApplicationSection virtual object.
/// </summary>
/// <param name="Id">Section identifier.</param>
/// <param name="ApplicationId">Installed application identifier.</param>
/// <param name="Caption">Localized caption payload.</param>
/// <param name="Code">Section code.</param>
/// <param name="Description">Optional section description.</param>
/// <param name="EntitySchemaName">Target entity schema name.</param>
/// <param name="PackageId">Package identifier.</param>
/// <param name="SectionSchemaUId">Section list page schema UId.</param>
/// <param name="LogoId">Icon identifier.</param>
/// <param name="IconBackground">Icon background color.</param>
/// <param name="ClientTypeId">Optional client type selector.</param>
/// <param name="CardSchemaUId">Section form page schema UId.</param>
/// <param name="SysModuleEntityId">Identifier of the associated SysModuleEntity record.</param>
public sealed record ApplicationSectionRecord(
	[property: JsonPropertyName("Id")] string Id,
	[property: JsonPropertyName("ApplicationId")] string ApplicationId,
	[property: JsonPropertyName("Caption")] string? Caption,
	[property: JsonPropertyName("Code")] string Code,
	[property: JsonPropertyName("Description")] string? Description,
	[property: JsonPropertyName("EntitySchemaName")] string? EntitySchemaName,
	[property: JsonPropertyName("PackageId")] string? PackageId,
	[property: JsonPropertyName("SectionSchemaUId")] string? SectionSchemaUId,
	[property: JsonPropertyName("LogoId")] string? LogoId,
	[property: JsonPropertyName("IconBackground")] string? IconBackground,
	[property: JsonPropertyName("ClientTypeId")] string? ClientTypeId,
	[property: JsonPropertyName("CardSchemaUId")] string? CardSchemaUId,
	[property: JsonPropertyName("SysModuleEntityId")] string? SysModuleEntityId);
