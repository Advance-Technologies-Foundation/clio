using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.UserEnvironment;

namespace Clio.Command;

/// <summary>
/// Creates Creatio applications through the AppInstaller CreateApp endpoint and returns their structured metadata.
/// </summary>
public interface IApplicationCreateService
{
	/// <summary>
	/// Creates a new Creatio application in the specified environment and loads its structured metadata.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Application creation request payload.</param>
	/// <param name="reportStage">
	/// Optional callback invoked with a short human-readable marker at each internal stage boundary.
	/// The happy path emits "creating application package" then "loading application metadata"; a
	/// "waiting for application to be ready" marker is emitted only when the create request times out
	/// and polling begins. Additive and side-effect-free; when <see langword="null"/> no markers are
	/// emitted, so CLI callers are unaffected.
	/// </param>
	/// <returns>The created application's structured metadata.</returns>
	ApplicationInfoResult CreateApplication(string environmentName, ApplicationCreateRequest request,
		Action<string>? reportStage = null);

	/// <summary>
	/// Creates a new Creatio application against an already-resolved environment.
	/// Behaves identically to <see cref="CreateApplication(string, ApplicationCreateRequest, Action{string})"/> except it
	/// never consults <see cref="Clio.UserEnvironment.ISettingsRepository"/> — the caller supplies the
	/// settings directly (e.g. an MCP passthrough tenant resolved from the credentials of the call) — and every
	/// nested call it makes (the caption-culture resolution and the application-info polling/readback)
	/// uses the settings-based overloads of <see cref="ICaptionCultureResolver"/> and
	/// <see cref="IApplicationInfoService"/>, never the name-based ones (ENG-93347, ADR OQ-01 c1 rule).
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="request">Application creation request payload.</param>
	/// <param name="reportStage">
	/// Optional callback invoked with a short human-readable marker at each internal stage boundary; see
	/// the name-based overload for the emitted markers. Additive and side-effect-free; when
	/// <see langword="null"/> no markers are emitted.
	/// </param>
	/// <returns>The created application's structured metadata.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="environmentSettings"/> is <c>null</c>.</exception>
	ApplicationInfoResult CreateApplication(EnvironmentSettings environmentSettings, ApplicationCreateRequest request,
		Action<string>? reportStage = null);

	/// <summary>
	/// Resolves the name and code <see cref="CreateApplication(EnvironmentSettings, ApplicationCreateRequest, Action{string})"/>
	/// would send for <paramref name="request"/>, without creating anything. Runs the same request validation and the
	/// same checks and name/code resolution as the real call, and reads only the <c>SchemaNamePrefix</c> system setting and the profile culture.
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="request">Application creation request payload.</param>
	/// <returns>The resolved application name and code, and the prefix they were resolved with.</returns>
	/// <exception cref="ArgumentException">The request is refused for the same reason the real call would refuse it.</exception>
	ResolvedCreationIdentity ResolveIdentity(EnvironmentSettings environmentSettings, ApplicationCreateRequest request);
}

/// <summary>
/// The identity a create call would give a new application or section, resolved without creating it.
/// </summary>
/// <param name="Code">The full code, SchemaNamePrefix included, exactly as the create call would send it.</param>
/// <param name="SchemaNamePrefix">The environment's SchemaNamePrefix the code was resolved with; empty when none is set.</param>
/// <param name="Name">The resolved application name, or <c>null</c> for a section.</param>
public sealed record ResolvedCreationIdentity(string Code, string SchemaNamePrefix, string? Name = null);

/// <summary>
/// Default CreateApp-backed implementation for the application MCP tool family.
/// </summary>
public sealed class ApplicationCreateService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	IApplicationInfoService applicationInfoService,
	Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory,
	ILogger logger,
	ICaptionCultureResolver captionCultureResolver,
	IRetryDelay retryDelay,
	IODataBuildGate oDataBuildGate,
	INavigationCacheResetter navigationCacheResetter)
	: IApplicationCreateService
{
	private const string CreateApplicationRoute = "ServiceModel/AppInstallerService.svc/CreateApp";

	// Web-only Creatio client type. Pinning clientTypeId to this value suppresses mobile page
	// generation for the main entity, mirroring the create-app-section flow
	// (ApplicationSectionCreateService.WebClientTypeId / spec/mobile-pages/mobile-pages-reference.md §9).
	private const string WebClientTypeId = "195785B4-F55A-4E72-ACE3-6480B54C8FA5";

	private const string SelectQueryRoute = "DataService/json/SyncReply/SelectQuery";
	private const int PollAttempts = 15;
	private static readonly TimeSpan PollDelay = TimeSpan.FromSeconds(2);
	private static readonly Regex TimeoutRegex = new(
		@"(?is)(App Installer CreateApp request failed.*timeout of \d+ms exceeded|timeout of \d+ms exceeded)",
		RegexOptions.None, TimeSpan.FromSeconds(5));
	private static readonly Regex PascalCaseWordRegex = new(
		@"([A-Z]+(?=$|[A-Z][a-z0-9])|[A-Z]?[a-z0-9]+)",
		RegexOptions.Compiled, TimeSpan.FromSeconds(5));
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <inheritdoc />
	public ApplicationInfoResult CreateApplication(string environmentName, ApplicationCreateRequest request,
		Action<string>? reportStage = null)
	{
		if (string.IsNullOrWhiteSpace(environmentName))
		{
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		ArgumentNullException.ThrowIfNull(request);
		ValidateRequest(request);

		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		if (!IsConfiguredEnvironment(environmentSettings))
		{
			throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		}

		// The name-based path keeps its pre-change nested calls byte-for-byte (name-based culture
		// resolution and name-based polling/readback) so stdio / registered-environment behavior is
		// untouched (ENG-93347 AC-07).
		return CreateApplicationCore(
			environmentSettings,
			request,
			() => captionCultureResolver.Resolve(new EnvironmentOptions { Environment = environmentName }, null),
			(appId, appCode) => applicationInfoService.GetApplicationInfo(environmentName, appId, appCode),
			reportStage);
	}

	/// <inheritdoc />
	public ApplicationInfoResult CreateApplication(EnvironmentSettings environmentSettings, ApplicationCreateRequest request,
		Action<string>? reportStage = null)
	{
		ArgumentNullException.ThrowIfNull(environmentSettings);
		ArgumentNullException.ThrowIfNull(request);
		ValidateRequest(request);

		// ADR OQ-01 (c1) rule: a settings-based overload never calls a name-based overload or
		// ISettingsRepository — both nested calls (caption culture at the guard below, application-info
		// polling/readback in the retry loop) go through the Story-2 settings-based overloads.
		return CreateApplicationCore(
			environmentSettings,
			request,
			() => captionCultureResolver.Resolve(environmentSettings, null),
			(appId, appCode) => applicationInfoService.GetApplicationInfo(environmentSettings, appId, appCode),
			reportStage);
	}

	private ApplicationInfoResult CreateApplicationCore(
		EnvironmentSettings environmentSettings,
		ApplicationCreateRequest request,
		Func<string> resolveProfileCulture,
		Func<string?, string, ApplicationInfoResult> loadApplicationInfo,
		Action<string>? reportStage = null)
	{
		// ENG-91044: the application name/description are localized server-side under the connected
		// user's profile culture (create-app is scalar-only with no caption-culture knob), so reject
		// text whose script does not match the profile culture (e.g. Cyrillic under an en-US profile).
		EnsureTextMatchesProfileCulture(resolveProfileCulture(), request);

		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		ISysSettingsManager sysSettingsManager = sysSettingsManagerFactory(environmentSettings);
		string schemaNamePrefix = ReadSchemaNamePrefix(sysSettingsManager);
		ResolvedApplicationCreateRequest resolvedRequest = ResolveRequest(request, client, environmentSettings, serviceUrlBuilder, logger, schemaNamePrefix);
		string requestUrl = serviceUrlBuilder.Build(CreateApplicationRoute, environmentSettings);
		string requestBody = JsonSerializer.Serialize(CreateRequestDto.From(resolvedRequest), JsonOptions);
		// CreateApp may trigger an asynchronous OData rebuild. Do not start another application mutation
		// while that build still owns the platform configuration metadata file.
		oDataBuildGate.WaitUntilIdle(client, environmentSettings, resolvedRequest.Code);

		logger.BeginSpinner($"Creating application '{resolvedRequest.Name}' ({resolvedRequest.Code})...");
		string responseBody;
		try
		{
			reportStage?.Invoke("creating application package");
			responseBody = client.ExecutePostRequest(requestUrl, requestBody);
		}
		catch (Exception exception) when (IsTimeout(exception))
		{
			logger.EndSpinner(false);
			logger.WriteInfo($"Request timed out, polling for application '{resolvedRequest.Code}'...");
			reportStage?.Invoke("waiting for application to be ready");
			ApplicationInfoResult polled = PollApplicationInfo(
				loadApplicationInfo, resolvedRequest.Code, exception, schemaNamePrefix);
			return WithNavigationCacheReset(polled, client, environmentSettings);
		}
		catch
		{
			logger.EndSpinner(false);
			throw;
		}

		CreateApplicationResponseDto response = DeserializeResponse(responseBody);
		if (!response.Success)
		{
			logger.EndSpinner(false);
			throw new InvalidOperationException(BuildFailureMessage(response));
		}

		if (!Guid.TryParse(response.Value, out _))
		{
			logger.EndSpinner(false);
			throw new InvalidOperationException("CreateApp returned an invalid application identifier.");
		}

		logger.EndSpinner(true);
		reportStage?.Invoke("loading application metadata");
		ApplicationInfoResult result = LoadCreatedApplication(
			loadApplicationInfo, resolvedRequest.Code, response.Value, schemaNamePrefix);
		// CreateApp can queue an asynchronous OData rebuild after returning its application id. Keep the
		// environment barrier held until that background work has settled, so the next Clio mutation does
		// not inherit a rebuild started by this operation.
		oDataBuildGate.WaitUntilIdle(client, environmentSettings, resolvedRequest.Code);
		return WithNavigationCacheReset(result, client, environmentSettings);
	}

	// CreateApp writes SysModule/SysModuleInWorkplace as package data and clears no server cache, so the session
	// that sent it would keep serving a menu without the new section (ENG-101680).
	private ApplicationInfoResult WithNavigationCacheReset(
		ApplicationInfoResult result, IApplicationClient client, EnvironmentSettings environmentSettings)
	{
		string? warning = navigationCacheResetter.TryReset(client, environmentSettings);
		string nextStep = navigationCacheResetter.BuildBrowserSessionNote(environmentSettings);
		return warning is null
			? result with { NextStep = nextStep }
			: result with { Warnings = [.. result.Warnings ?? [], warning], NextStep = nextStep };
	}

	/// <summary>Shortest application name Creatio's CreateApp accepts.</summary>
	internal const int MinNameLength = 3;

	/// <summary>Longest application name Creatio's CreateApp accepts.</summary>
	internal const int MaxNameLength = 100;

	/// <summary>
	/// Refuses a supplied application name outside the 3-100 character range Creatio accepts, before any site
	/// call. Creatio states the range ("The app name can contain between 3 and 100 characters", Academy:
	/// Set up app metadata) and its CreateApp refuses any other length; without this check clio learned it only
	/// from that refusal, after reading the profile culture and SchemaNamePrefix. The name is measured as clio
	/// sends it: trimmed. A blank name is left to the required-field checks.
	/// </summary>
	/// <param name="name">The application name the caller supplied.</param>
	/// <exception cref="ArgumentException">The trimmed name is shorter than 3 or longer than 100 characters.</exception>
	internal static void EnsureNameLength(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return;
		}

		int length = name.Trim().Length;
		if (length is < MinNameLength or > MaxNameLength)
		{
			throw new ArgumentException(
				$"Application name must be {MinNameLength} to {MaxNameLength} characters; the name given has {length}. "
				+ "Creatio refuses any other length, so nothing was sent to the site.", nameof(name));
		}
	}

	private static void ValidateRequest(ApplicationCreateRequest request)
	{
		EnsureRequired(request.TemplateCode, nameof(request.TemplateCode), "Template code is required.");
		if (string.IsNullOrWhiteSpace(request.Name) && string.IsNullOrWhiteSpace(request.Code))
		{
			throw new ArgumentException("Either name or code is required.");
		}

		EnsureNameLength(request.Name);

		if (!string.IsNullOrWhiteSpace(request.ClientTypeId) && !Guid.TryParse(request.ClientTypeId, out _))
		{
			throw new ArgumentException("Client type id must be a valid GUID.", nameof(request));
		}

		if (!string.IsNullOrWhiteSpace(request.IconId) &&
			!string.Equals(request.IconId, "auto", StringComparison.OrdinalIgnoreCase) &&
			!Guid.TryParse(request.IconId, out _))
		{
			throw new ArgumentException("Icon id must be a valid GUID or 'auto'.", nameof(request));
		}
	}

	private static void EnsureRequired(string value, string paramName, string message)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			throw new ArgumentException(message, paramName);
		}
	}

	private static bool IsConfiguredEnvironment(EnvironmentSettings environmentSettings) =>
		!string.IsNullOrWhiteSpace(environmentSettings.Uri);

	private static CreateApplicationResponseDto DeserializeResponse(string responseBody)
	{
		if (string.IsNullOrWhiteSpace(responseBody))
		{
			throw new InvalidOperationException("CreateApp returned an empty response.");
		}

		return JsonSerializer.Deserialize<CreateApplicationResponseDto>(responseBody, JsonOptions)
			?? throw new InvalidOperationException("CreateApp returned an empty response.");
	}

	/// <inheritdoc />
	public ResolvedCreationIdentity ResolveIdentity(EnvironmentSettings environmentSettings, ApplicationCreateRequest request)
	{
		ArgumentNullException.ThrowIfNull(environmentSettings);
		ArgumentNullException.ThrowIfNull(request);
		ValidateRequest(request);
		// The real call's checks, in the real call's order: profile culture, prefix, name/code, icon background.
		EnsureTextMatchesProfileCulture(captionCultureResolver.Resolve(environmentSettings, null), request);
		string schemaNamePrefix = ReadSchemaNamePrefix(sysSettingsManagerFactory(environmentSettings));
		(string name, string code) = ResolveNameAndCode(request, schemaNamePrefix);
		EnsureIconBackgroundInPalette(request);
		return new ResolvedCreationIdentity(code, schemaNamePrefix, name);
	}

	// ENG-91044: the application name/description are localized server-side under the connected user's profile
	// culture (create-app is scalar-only with no caption-culture knob), so text whose script does not match the
	// profile culture (e.g. Cyrillic under an en-US profile) is refused. Shared by the create and resolve-only paths.
	private static void EnsureTextMatchesProfileCulture(string profileCulture, ApplicationCreateRequest request)
	{
		CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(profileCulture, request.Name, "name");
		CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(profileCulture, request.Description, "description");
	}

	private static void EnsureIconBackgroundInPalette(ApplicationCreateRequest request)
	{
		if (!string.IsNullOrWhiteSpace(request.IconBackground)) {
			ApplicationSectionColorPalette.ValidateOrThrow(request.IconBackground.Trim());
		}
	}

	// The one name/code resolution: the real create call (ResolveRequest) and ResolveIdentity both run it, so a
	// resolve-only answer is the code the create call sends.
	private static (string Name, string Code) ResolveNameAndCode(ApplicationCreateRequest request, string schemaNamePrefix)
	{
		string? resolvedCode = string.IsNullOrWhiteSpace(request.Code)
			? null
			: SanitizeCode(request.Code, schemaNamePrefix);
		string resolvedName = string.IsNullOrWhiteSpace(request.Name)
			? DeriveNameFromCode(resolvedCode!, schemaNamePrefix)
			: request.Name.Trim();
		return (resolvedName, resolvedCode ?? GenerateCodeFromName(resolvedName, schemaNamePrefix));
	}

	private static ResolvedApplicationCreateRequest ResolveRequest(
		ApplicationCreateRequest request,
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		IServiceUrlBuilder serviceUrlBuilder,
		ILogger logger,
		string schemaNamePrefix)
	{
		(string resolvedName, string resolvedCode) = ResolveNameAndCode(request, schemaNamePrefix);
		EnsureIconBackgroundInPalette(request);
		string resolvedIconBackground = string.IsNullOrWhiteSpace(request.IconBackground)
			? ApplicationSectionColorPalette.PickRandom()
			: request.IconBackground.Trim();
		bool needsIconResolution = string.IsNullOrWhiteSpace(request.IconId) ||
			string.Equals(request.IconId, "auto", StringComparison.OrdinalIgnoreCase);
		if (needsIconResolution)
		{
			logger.WriteInfo("Resolving application icon...");
		}

		string resolvedIconId = needsIconResolution
			? ResolveRandomIconId(client, environmentSettings, serviceUrlBuilder)
			: Guid.Parse(request.IconId!).ToString();
		string? resolvedClientTypeId = ResolveClientTypeId(request);

		return new ResolvedApplicationCreateRequest(
			resolvedName,
			resolvedCode,
			request.Description?.Trim(),
			request.TemplateCode.Trim(),
			resolvedIconId,
			resolvedIconBackground,
			resolvedClientTypeId,
			request.OptionalTemplateData);
	}

	private static string? ResolveClientTypeId(ApplicationCreateRequest request)
	{
		// An explicit client-type-id always wins. Otherwise with-mobile-pages:false pins the web
		// client type so Creatio skips the main entity mobile pages, while the default (true) leaves
		// clientTypeId null so the full five-page set is generated as before.
		if (!string.IsNullOrWhiteSpace(request.ClientTypeId))
		{
			return Guid.Parse(request.ClientTypeId).ToString();
		}

		return request.WithMobilePages ? null : WebClientTypeId;
	}

	private static string GenerateCodeFromName(string name, string schemaPrefix)
	{
		string[] segments = Regex.Split(name.Trim(), @"[^\p{L}\p{Nd}]+", RegexOptions.None, TimeSpan.FromSeconds(5))
			.Where(segment => !string.IsNullOrWhiteSpace(segment))
			.ToArray();
		StringBuilder builder = new(schemaPrefix);
		foreach (string rawSegment in segments)
		{
			string segment = new(rawSegment.Where(char.IsLetterOrDigit).ToArray());
			if (string.IsNullOrWhiteSpace(segment))
			{
				continue;
			}

			builder.Append(char.ToUpperInvariant(segment[0]));
			if (segment.Length > 1)
			{
				builder.Append(segment[1..]);
			}
		}

		string generatedCode = builder.ToString();
		int prefixLen = schemaPrefix.Length;
		if (generatedCode.Length <= prefixLen)
		{
			throw new ArgumentException(
				$"Application name '{name}' contains no valid characters for code generation.",
				nameof(name));
		}

		if (char.IsDigit(generatedCode[prefixLen]))
		{
			if (prefixLen > 0)
			{
				generatedCode = generatedCode.Insert(prefixLen, "_");
			}
			else
			{
				throw new ArgumentException(
					$"Application name '{name}' produces a code that starts with a digit. " +
					"Prefix the name with a letter or configure SchemaNamePrefix in the environment.",
					nameof(name));
			}
		}

		return generatedCode;
	}

	private static string DeriveNameFromCode(string code, string schemaPrefix)
	{
		string trimmedCode = code.Trim();
		if (!string.IsNullOrEmpty(schemaPrefix)
			&& trimmedCode.StartsWith(schemaPrefix, StringComparison.OrdinalIgnoreCase))
		{
			trimmedCode = trimmedCode[schemaPrefix.Length..];
		}

		if (trimmedCode.StartsWith("_", StringComparison.Ordinal))
		{
			trimmedCode = trimmedCode[1..];
		}

		string[] words = PascalCaseWordRegex.Matches(trimmedCode)
			.Select(match => match.Value)
			.Where(value => !string.IsNullOrWhiteSpace(value))
			.ToArray();
		if (words.Length == 0)
		{
			throw new ArgumentException(
				$"Application code '{code}' cannot be converted into a readable application name.",
				nameof(code));
		}

		return string.Join(" ", words);
	}

	private static string SanitizeCode(string code, string schemaPrefix)
	{
		string trimmedCode = code.Trim();
		if (string.IsNullOrWhiteSpace(trimmedCode))
		{
			throw new ArgumentException("Application code is required.", nameof(code));
		}

		string[] words = Regex.Split(trimmedCode, @"[^\p{L}\p{Nd}]+", RegexOptions.None, TimeSpan.FromSeconds(5))
			.Where(segment => !string.IsNullOrWhiteSpace(segment))
			.ToArray();
		if (words.Length == 0)
		{
			throw new ArgumentException(
				$"Application code '{code}' contains no valid characters.",
				nameof(code));
		}

		string firstWord = NormalizeWord(words[0]);
		if (string.IsNullOrWhiteSpace(firstWord))
		{
			throw new ArgumentException(
				$"Application code '{code}' contains no valid characters.",
				nameof(code));
		}

		StringBuilder builder = new();
		AppendFirstWordWithPrefix(builder, firstWord, schemaPrefix);

		foreach (string word in words.Skip(1))
		{
			string normalizedWord = NormalizeWord(word);
			if (!string.IsNullOrWhiteSpace(normalizedWord))
			{
				builder.Append(normalizedWord);
			}
		}

		string sanitizedCode = builder.ToString();
		int prefixLen = schemaPrefix.Length;
		if (sanitizedCode.Length <= prefixLen)
		{
			throw new ArgumentException(
				$"Application code '{code}' contains no valid characters.",
				nameof(code));
		}

		if (char.IsDigit(sanitizedCode[prefixLen]))
		{
			if (prefixLen > 0)
			{
				sanitizedCode = sanitizedCode.Insert(prefixLen, "_");
			}
			else
			{
				throw new ArgumentException(
					$"Application code '{code}' starts with a digit. " +
					"Prefix the code with a letter or configure SchemaNamePrefix in the environment.",
					nameof(code));
			}
		}

		return sanitizedCode;
	}

	private static void AppendFirstWordWithPrefix(StringBuilder builder, string firstWord, string schemaPrefix)
	{
		if (string.IsNullOrEmpty(schemaPrefix))
		{
			builder.Append(firstWord);
			return;
		}

		if (firstWord.StartsWith(schemaPrefix, StringComparison.OrdinalIgnoreCase))
		{
			builder.Append(schemaPrefix);
			string rest = firstWord[schemaPrefix.Length..];
			if (rest.Length > 0)
			{
				builder.Append(NormalizeWord(rest));
			}
		}
		else
		{
			builder.Append(schemaPrefix);
			builder.Append(firstWord);
		}
	}

	private static string NormalizeWord(string word)
	{
		string sanitizedWord = new(word.Where(char.IsLetterOrDigit).ToArray());
		if (string.IsNullOrWhiteSpace(sanitizedWord))
		{
			return string.Empty;
		}

		if (sanitizedWord.Length == 1)
		{
			return sanitizedWord.ToUpperInvariant();
		}

		return char.ToUpperInvariant(sanitizedWord[0]) + sanitizedWord[1..];
	}


	private static string ResolveRandomIconId(
		IApplicationClient client,
		EnvironmentSettings environmentSettings,
		IServiceUrlBuilder serviceUrlBuilder)
	{
		string responseBody = client.ExecutePostRequest(
			serviceUrlBuilder.Build(SelectQueryRoute, environmentSettings),
			JsonSerializer.Serialize(BuildRandomIconQuery()));
		IconSelectQueryResponseDto response = JsonSerializer.Deserialize<IconSelectQueryResponseDto>(responseBody, JsonOptions)
			?? throw new InvalidOperationException("SysAppIcons query returned an empty response.");
		if (!response.Success)
		{
			throw new InvalidOperationException(response.ErrorInfo?.Message ?? "Failed to query SysAppIcons.");
		}

		if (response.Rows.Count == 0)
		{
			throw new InvalidOperationException("No icons found in SysAppIcons.");
		}

		int index = Random.Shared.Next(response.Rows.Count);
		return response.Rows[index].Id;
	}

	private static string ReadSchemaNamePrefix(ISysSettingsManager sysSettingsManager) =>
		SysSettingCodes.ReadSchemaNamePrefix(sysSettingsManager);

	private ApplicationInfoResult LoadCreatedApplication(
		Func<string?, string, ApplicationInfoResult> loadApplicationInfo, string appCode, string appId,
		string schemaNamePrefix)
	{
		ApplicationInfoResult result = LoadApplicationInfoWithRetry(
			loadApplicationInfo,
			appId,
			appCode,
			$"Application '{appCode}' was created but its metadata could not be loaded");
		return result with { SchemaNamePrefix = schemaNamePrefix };
	}

	private ApplicationInfoResult PollApplicationInfo(
		Func<string?, string, ApplicationInfoResult> loadApplicationInfo,
		string appCode,
		Exception timeoutException,
		string schemaNamePrefix)
	{
		ApplicationInfoResult result = LoadApplicationInfoWithRetry(
			loadApplicationInfo,
			null,
			appCode,
			$"CreateApp request timed out and application '{appCode}' could not be loaded",
			timeoutException);
		return result with { SchemaNamePrefix = schemaNamePrefix };
	}

	private ApplicationInfoResult LoadApplicationInfoWithRetry(
		Func<string?, string, ApplicationInfoResult> loadApplicationInfo,
		string? appId,
		string appCode,
		string failurePrefix,
		Exception? fallbackException = null)
	{
		InvalidOperationException lastLoadException = null!;
		for (int attempt = 1; attempt <= PollAttempts; attempt++)
		{
			try
			{
				logger.WriteInfo($"Waiting for application '{appCode}' to be ready... (attempt {attempt}/{PollAttempts})");
				return loadApplicationInfo(appId, appCode);
			}
			catch (InvalidOperationException exception)
			{
				lastLoadException = exception;
				if (attempt < PollAttempts)
				{
					retryDelay.Wait(PollDelay);
				}
			}
		}

		string failureMessage = $"{failurePrefix} after {PollAttempts} attempts.";
		if (!string.IsNullOrWhiteSpace(lastLoadException.Message))
		{
			failureMessage = $"{failureMessage} Last error: {lastLoadException.Message}";
		}

		throw new InvalidOperationException(
			failureMessage,
			lastLoadException);
	}

	private static bool IsTimeout(Exception exception)
	{
		return TimeoutRegex.IsMatch(exception.Message);
	}

	private static string BuildFailureMessage(CreateApplicationResponseDto response)
	{
		string baseMessage = !string.IsNullOrWhiteSpace(response.ErrorInfo?.Message)
			? response.ErrorInfo.Message
			: "Failed to create application.";
		IReadOnlyList<DependencyErrorDto> dependencyErrors = response.DependenciesErrors ?? [];
		if (dependencyErrors.Count == 0)
		{
			return baseMessage;
		}

		string dependencyMessage = string.Join(
			"; ",
			dependencyErrors.Select(FormatDependencyError));
		return $"{baseMessage} Dependencies: {dependencyMessage}";
	}

	private static string FormatDependencyError(DependencyErrorDto error)
	{
		List<string> parts = [];
		if (!string.IsNullOrWhiteSpace(error.Source))
		{
			parts.Add($"source={error.Source}");
		}

		if (!string.IsNullOrWhiteSpace(error.Reference))
		{
			parts.Add($"reference={error.Reference}");
		}

		if (!string.IsNullOrWhiteSpace(error.Package))
		{
			parts.Add($"package={error.Package}");
		}

		return parts.Count == 0 ? "unknown dependency error" : string.Join(", ", parts);
	}

	private static object BuildRandomIconQuery()
	{
		return new
		{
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
			hierarchicalColumnFiltersValue = new
			{
				filterType = 6,
				isEnabled = true,
				items = new Dictionary<string, object>(),
				logicalOperation = 0,
				trimDateTimeParameterToDate = false
			},
			hierarchicalColumnName = (string?)null,
			hierarchicalColumnValue = (object?)null,
			hierarchicalFullDataLoad = false,
			useLocalization = true,
			useRecordDeactivation = false,
			columns = new
			{
				items = new Dictionary<string, object>
				{
					["Id"] = new
					{
						expression = new
						{
							expressionType = 0,
							columnPath = "Id"
						},
						orderDirection = 0,
						orderPosition = -1,
						isVisible = true
					}
				}
			},
			filters = new
			{
				filterType = 6,
				isEnabled = true,
				trimDateTimeParameterToDate = false,
				logicalOperation = 0,
				items = new Dictionary<string, object>()
			},
			__type = "Terrasoft.Nui.ServiceModel.DataContract.SelectQuery",
			queryKind = 0,
			serverESQCacheParameters = new
			{
				cacheLevel = 0,
				cacheGroup = string.Empty,
				cacheItemName = string.Empty
			},
			queryOptimize = false,
			useMetrics = false,
			querySource = 0
		};
	}

	private sealed class CreateRequestDto
	{
		[JsonPropertyName("name")]
		public string Name { get; init; } = string.Empty;

		[JsonPropertyName("iconBackground")]
		public string IconBackground { get; init; } = string.Empty;

		[JsonPropertyName("description")]
		public string Description { get; init; } = string.Empty;

		[JsonPropertyName("templateCode")]
		public string TemplateCode { get; init; } = string.Empty;

		[JsonPropertyName("iconId")]
		public string IconId { get; init; } = string.Empty;

		[JsonPropertyName("code")]
		public string Code { get; init; } = string.Empty;

		[JsonPropertyName("optionalTemplateData")]
		public OptionalTemplateDataDto OptionalTemplateData { get; init; } = new();

		[JsonPropertyName("clientTypeId")]
		public string? ClientTypeId { get; init; }

		public static CreateRequestDto From(ResolvedApplicationCreateRequest request)
		{
			return new CreateRequestDto
			{
				Name = request.Name,
				IconBackground = request.IconBackground,
				Description = request.Description,
				TemplateCode = request.TemplateCode,
				IconId = request.IconId,
				Code = request.Code,
				ClientTypeId = request.ClientTypeId,
				OptionalTemplateData = OptionalTemplateDataDto.From(request.OptionalTemplateData)
			};
		}
	}

	private sealed class OptionalTemplateDataDto
	{
		[JsonPropertyName("entitySchemaName")]
		public string? EntitySchemaName { get; init; }

		[JsonPropertyName("useExistingEntitySchema")]
		public bool? UseExistingEntitySchema { get; init; }

		[JsonPropertyName("useAIContentGeneration")]
		public bool? UseAiContentGeneration { get; init; }

		[JsonPropertyName("appSectionDescription")]
		public string? AppSectionDescription { get; init; }

		public static OptionalTemplateDataDto From(ApplicationOptionalTemplateData? optionalTemplateData)
		{
			if (optionalTemplateData is null)
			{
				return new OptionalTemplateDataDto();
			}

			return new OptionalTemplateDataDto
			{
				EntitySchemaName = optionalTemplateData.EntitySchemaName,
				UseExistingEntitySchema = optionalTemplateData.UseExistingEntitySchema,
				UseAiContentGeneration = optionalTemplateData.UseAiContentGeneration,
				AppSectionDescription = optionalTemplateData.AppSectionDescription
			};
		}
	}

	private sealed class CreateApplicationResponseDto
	{
		[JsonPropertyName("success")]
		public bool Success { get; init; }

		[JsonPropertyName("errorInfo")]
		public ErrorInfoDto? ErrorInfo { get; init; }

		[JsonPropertyName("value")]
		public string? Value { get; init; }

		[JsonPropertyName("dependenciesErrors")]
		public List<DependencyErrorDto>? DependenciesErrors { get; init; } = [];
	}

	private sealed class ErrorInfoDto
	{
		[JsonPropertyName("message")]
		public string? Message { get; init; }
	}

	private sealed class DependencyErrorDto
	{
		[JsonPropertyName("source")]
		public string? Source { get; init; }

		[JsonPropertyName("reference")]
		public string? Reference { get; init; }

		[JsonPropertyName("package")]
		public string? Package { get; init; }
	}

	private sealed class IconSelectQueryResponseDto
	{
		[JsonPropertyName("success")]
		public bool Success { get; init; }

		[JsonPropertyName("errorInfo")]
		public ErrorInfoDto? ErrorInfo { get; init; }

		[JsonPropertyName("rows")]
		public List<IconRowDto> Rows { get; init; } = [];
	}

	private sealed class IconRowDto
	{
		[JsonPropertyName("Id")]
		public string Id { get; init; } = string.Empty;
	}

	private sealed record ResolvedApplicationCreateRequest(
		string Name,
		string Code,
		string? Description,
		string TemplateCode,
		string IconId,
		string IconBackground,
		string? ClientTypeId,
		ApplicationOptionalTemplateData? OptionalTemplateData);
}

/// <summary>
/// Flat application creation request used by the application MCP tool family.
/// </summary>
/// <param name="Name">Optional human-readable application name.</param>
/// <param name="Code">Optional unique application code.</param>
/// <param name="Description">Optional application description.</param>
/// <param name="TemplateCode">Template code used by CreateApp.</param>
/// <param name="IconId">Optional application icon identifier, or the literal <c>auto</c>.</param>
/// <param name="IconBackground">Optional application icon background color.</param>
/// <param name="ClientTypeId">Optional client type identifier.</param>
/// <param name="OptionalTemplateData">Optional CreateApp template payload.</param>
/// <param name="WithMobilePages">
/// When <c>true</c> (default) Creatio generates the full page set, including the main entity
/// <c>_MobileFormPage</c> and <c>_MobileListPage</c>. When <c>false</c> mobile pages are suppressed
/// (web-only) unless an explicit <paramref name="ClientTypeId"/> is supplied, which always takes precedence.
/// </param>
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "MCP request contract")]
public sealed record ApplicationCreateRequest(
	string? Name,
	string? Code,
	string? Description,
	string TemplateCode,
	string? IconId = null,
	string? IconBackground = null,
	string? ClientTypeId = null,
	ApplicationOptionalTemplateData? OptionalTemplateData = null,
	bool WithMobilePages = true);

/// <summary>
/// Optional template data forwarded to the CreateApp endpoint.
/// </summary>
/// <param name="EntitySchemaName">Optional entity schema name.</param>
/// <param name="UseExistingEntitySchema">Optional flag that reuses an existing entity schema.</param>
/// <param name="UseAiContentGeneration">Optional flag that enables AI content generation.</param>
/// <param name="AppSectionDescription">Optional application section description.</param>
public sealed record ApplicationOptionalTemplateData(
	string? EntitySchemaName = null,
	bool? UseExistingEntitySchema = null,
	bool? UseAiContentGeneration = null,
	string? AppSectionDescription = null);
