using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Command.EntitySchemaDesigner;
using Clio.Package;
using Clio.UserEnvironment;
using Terrasoft.Core.Entities;

namespace Clio.Command;

/// <summary>
/// Provides structured application context reads for installed Creatio applications.
/// </summary>
public interface IApplicationInfoService
{
	/// <summary>
	/// Loads application package and entity metadata for the requested installed application.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="id">Optional installed application identifier.</param>
	/// <param name="code">Optional installed application code.</param>
	/// <returns>Structured application package and entity information.</returns>
	ApplicationInfoResult GetApplicationInfo(string environmentName, string? id, string? code);

	/// <summary>
	/// Loads application package and entity metadata against an already-resolved environment.
	/// Behaves identically to <see cref="GetApplicationInfo(string, string?, string?)"/> except it never
	/// consults <see cref="Clio.UserEnvironment.ISettingsRepository"/> — the caller supplies the settings
	/// directly (e.g. an MCP passthrough tenant resolved from the credentials of the call).
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="id">Optional installed application identifier.</param>
	/// <param name="code">Optional installed application code.</param>
	/// <returns>Structured application package and entity information.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="environmentSettings"/> is <c>null</c>.</exception>
	ApplicationInfoResult GetApplicationInfo(EnvironmentSettings environmentSettings, string? id, string? code);

	/// <summary>
	/// Loads application entity and page metadata scoped to an explicitly named package of the application,
	/// instead of the primary / editable current package <see cref="GetApplicationInfo(string, string?, string?)"/>
	/// picks. <c>create-app-section</c> uses it to snapshot the package a section lands in.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="id">Optional installed application identifier.</param>
	/// <param name="code">Optional installed application code.</param>
	/// <param name="package">The package to scope entities and pages to.</param>
	/// <returns>Structured application information for that package; <c>PackageRole</c> is <see langword="null"/>.</returns>
	ApplicationInfoResult GetApplicationInfo(string environmentName, string? id, string? code,
		AppPackageReference package);

	/// <summary>
	/// Settings-based form of <see cref="GetApplicationInfo(string, string?, string?, AppPackageReference)"/>; never
	/// consults <see cref="Clio.UserEnvironment.ISettingsRepository"/>.
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="id">Optional installed application identifier.</param>
	/// <param name="code">Optional installed application code.</param>
	/// <param name="package">The package to scope entities and pages to.</param>
	/// <returns>Structured application information for that package; <c>PackageRole</c> is <see langword="null"/>.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="environmentSettings"/> is <c>null</c>.</exception>
	ApplicationInfoResult GetApplicationInfo(EnvironmentSettings environmentSettings, string? id, string? code,
		AppPackageReference package);

	/// <summary>
	/// Resolves the minimal application identity (Id, Code, Name, Version) without loading entities or pages.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="code">Installed application code.</param>
	/// <returns>Lightweight application identity record.</returns>
	InstalledAppSummary FindApplicationId(string environmentName, string code);

	/// <summary>
	/// Resolves the minimal application identity against an already-resolved environment.
	/// Behaves identically to <see cref="FindApplicationId(string, string)"/> except it never consults
	/// <see cref="Clio.UserEnvironment.ISettingsRepository"/> — the caller supplies the settings directly
	/// (e.g. an MCP passthrough tenant resolved from the credentials of the call).
	/// </summary>
	/// <param name="environmentSettings">The already-resolved environment settings; must not be <c>null</c>.</param>
	/// <param name="code">Installed application code.</param>
	/// <returns>Lightweight application identity record.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="environmentSettings"/> is <c>null</c>.</exception>
	InstalledAppSummary FindApplicationId(EnvironmentSettings environmentSettings, string code);
}

/// <summary>
/// Default application info reader for MCP application metadata tools.
/// </summary>
public sealed class ApplicationInfoService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilderFactory serviceUrlBuilderFactory,
	Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory,
	IAppTargetPackageResolver appTargetPackageResolver)
	: IApplicationInfoService
{
	private const string BaseObjectCaption = "Base object";

	/// <summary><c>PackageRole</c> value when the application's primary package was read.</summary>
	public const string PrimaryPackageRole = "primary";

	/// <summary><c>PackageRole</c> value when the application has no primary package and its editable current
	/// package was read instead.</summary>
	public const string CurrentPackageRole = "current";

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNameCaseInsensitive = true
	};

	private static readonly IReadOnlyDictionary<int, string> DefaultValueSourceNames =
		new Dictionary<int, string>
		{
			[0] = "None",
			[1] = "Const",
			[2] = "Settings",
			[3] = "SystemValue",
			[4] = "Sequence"
		};

	/// <inheritdoc />
	public ApplicationInfoResult GetApplicationInfo(string environmentName, string? id, string? code)
	{
		if (string.IsNullOrWhiteSpace(environmentName))
		{
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		EnsureApplicationIdentifier(id, code);
		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		return GetApplicationInfoCore(environmentSettings, id, code);
	}

	/// <inheritdoc />
	public ApplicationInfoResult GetApplicationInfo(EnvironmentSettings environmentSettings, string? id, string? code)
	{
		ArgumentNullException.ThrowIfNull(environmentSettings);
		EnsureApplicationIdentifier(id, code);
		return GetApplicationInfoCore(environmentSettings, id, code);
	}

	/// <inheritdoc />
	public ApplicationInfoResult GetApplicationInfo(string environmentName, string? id, string? code,
		AppPackageReference package)
	{
		if (string.IsNullOrWhiteSpace(environmentName))
		{
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		EnsureApplicationIdentifier(id, code);
		EnsurePackage(package);
		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		return GetApplicationInfoCore(environmentSettings, id, code, package);
	}

	/// <inheritdoc />
	public ApplicationInfoResult GetApplicationInfo(EnvironmentSettings environmentSettings, string? id, string? code,
		AppPackageReference package)
	{
		ArgumentNullException.ThrowIfNull(environmentSettings);
		EnsureApplicationIdentifier(id, code);
		EnsurePackage(package);
		return GetApplicationInfoCore(environmentSettings, id, code, package);
	}

	private static void EnsurePackage(AppPackageReference package)
	{
		ArgumentNullException.ThrowIfNull(package);
		if (string.IsNullOrWhiteSpace(package.UId) || string.IsNullOrWhiteSpace(package.Name))
		{
			throw new ArgumentException("Package UId and name are required.", nameof(package));
		}
	}

	private static void EnsureApplicationIdentifier(string? id, string? code)
	{
		if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(code))
		{
			throw new ArgumentException("Either id or code is required.");
		}
	}

	private ApplicationInfoResult GetApplicationInfoCore(EnvironmentSettings environmentSettings, string? id, string? code,
		AppPackageReference? explicitPackage = null)
	{
		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		IServiceUrlBuilder serviceUrlBuilder = serviceUrlBuilderFactory.Create(environmentSettings);
		ISysSettingsManager sysSettingsManager = sysSettingsManagerFactory(environmentSettings);

		InstalledApplicationDto application = ResolveApplication(client, serviceUrlBuilder, id, code);
		(AppPackageReference primaryPackage, string? packageRole) = explicitPackage is null
			? ResolveReadablePackage(client, serviceUrlBuilder, sysSettingsManager, application)
			: (explicitPackage, null);
		IReadOnlyList<ApplicationEntityRecordDto> entityRows =
			GetApplicationEntities(client, serviceUrlBuilder, application.Id, primaryPackage.UId);
		IReadOnlyList<ApplicationEntityInfoResult> entities = entityRows
			.GroupBy(entity => entity.UId, StringComparer.OrdinalIgnoreCase)
			.Select(group => LoadEntityInfo(
				client,
				serviceUrlBuilder,
				primaryPackage.UId,
				primaryPackage.Name,
				application.Name,
				group.First()))
			.OrderBy(entity => entity.Caption, StringComparer.OrdinalIgnoreCase)
			.ThenBy(entity => entity.Name, StringComparer.OrdinalIgnoreCase)
			.ToList();
		IReadOnlyList<PageListItem> pages = GetApplicationPages(client, serviceUrlBuilder, primaryPackage.Name);
		string schemaNamePrefix = ReadSchemaNamePrefix(sysSettingsManager);

		return new ApplicationInfoResult(
			primaryPackage.UId,
			primaryPackage.Name,
			entities,
			pages,
			application.Id,
			application.Name,
			application.Code,
			application.Version,
			schemaNamePrefix,
			PackageRole: packageRole);
	}

	/// <summary>
	/// The package get-app-info reads: the primary package, or, for an application without one, its editable
	/// current package (ENG-107381).
	/// </summary>
	private (AppPackageReference Package, string Role) ResolveReadablePackage(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		ISysSettingsManager sysSettingsManager,
		InstalledApplicationDto application)
	{
		ApplicationPackageDto? primaryPackage = GetPrimaryPackage(client, serviceUrlBuilder, application.Id);
		if (primaryPackage is not null)
		{
			return (new AppPackageReference(primaryPackage.UId, primaryPackage.Name), PrimaryPackageRole);
		}

		AppPackageReference? currentPackage = appTargetPackageResolver.FindEditableCurrentPackage(
			client, serviceUrlBuilder, sysSettingsManager, application.Id);
		if (currentPackage is not null)
		{
			return (currentPackage, CurrentPackageRole);
		}

		string identifier = string.IsNullOrWhiteSpace(application.Code) ? application.Id : application.Code;
		throw new InvalidOperationException(
			$"Application '{identifier}' has neither a primary package nor an editable current package, so there is "
			+ "no package to read its entities and pages from. Make an editable package the application's current "
			+ "package in the Application Hub, then retry.");
	}

	private static string ReadSchemaNamePrefix(ISysSettingsManager sysSettingsManager) =>
		SysSettingCodes.ReadSchemaNamePrefix(sysSettingsManager);

	/// <inheritdoc />
	public InstalledAppSummary FindApplicationId(string environmentName, string code)
	{
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}
		EnsureApplicationCode(code);
		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		return FindApplicationIdCore(environmentSettings, code);
	}

	/// <inheritdoc />
	public InstalledAppSummary FindApplicationId(EnvironmentSettings environmentSettings, string code)
	{
		ArgumentNullException.ThrowIfNull(environmentSettings);
		EnsureApplicationCode(code);
		return FindApplicationIdCore(environmentSettings, code);
	}

	private static void EnsureApplicationCode(string code)
	{
		if (string.IsNullOrWhiteSpace(code)) {
			throw new ArgumentException("Application code is required.", nameof(code));
		}
	}

	private InstalledAppSummary FindApplicationIdCore(EnvironmentSettings environmentSettings, string code)
	{
		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		IServiceUrlBuilder serviceUrlBuilder = serviceUrlBuilderFactory.Create(environmentSettings);
		InstalledApplicationDto application = ResolveApplication(client, serviceUrlBuilder, null, code);
		return new InstalledAppSummary(
			application.Id,
			application.Code,
			application.Name,
			string.IsNullOrWhiteSpace(application.Version) ? null : application.Version);
	}

	private static InstalledApplicationDto ResolveApplication(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		string? id,
		string? code)
	{
		SelectQueryResponseDto response = SelectQueryHelper.ExecuteSelectQuery<SelectQueryResponseDto>(
			client,
			serviceUrlBuilder,
			BuildInstalledApplicationsQuery(id, code));
		InstalledApplicationDto? application = response.Rows.FirstOrDefault();
		if (application is not null)
		{
			return application;
		}

		string identifier = !string.IsNullOrWhiteSpace(id) ? id.Trim() : code?.Trim() ?? "unknown";
		throw new InvalidOperationException($"Application '{identifier}' not found.");
	}

	private static ApplicationPackageDto? GetPrimaryPackage(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		string applicationId)
	{
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetApplicationPackages);
		string responseJson = client.ExecutePostRequest(url, JsonSerializer.Serialize(applicationId));
		ApplicationPackagesResponseDto response = Deserialize<ApplicationPackagesResponseDto>(
			responseJson,
			"GetApplicationPackages",
			url);
		if (!response.Success)
		{
			throw new InvalidOperationException(
				response.ErrorInfo?.Message ?? "Failed to load application packages.");
		}

		return response.Packages.FirstOrDefault(package => package.IsApplicationPrimaryPackage);
	}

	private static IReadOnlyList<ApplicationEntityRecordDto> GetApplicationEntities(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		string appId,
		string packageUId)
	{
		ApplicationEntitySelectQueryResponseDto response = SelectQueryHelper.ExecuteSelectQuery<ApplicationEntitySelectQueryResponseDto>(
			client,
			serviceUrlBuilder,
			BuildApplicationEntitiesQuery(appId, packageUId));
		return response.Rows;
	}

	private static IReadOnlyList<PageListItem> GetApplicationPages(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		string packageName)
	{
		ApplicationPageSelectQueryResponseDto response = SelectQueryHelper.ExecuteSelectQuery<ApplicationPageSelectQueryResponseDto>(
			client,
			serviceUrlBuilder,
			BuildApplicationPagesQuery(packageName));
		return response.Rows
			.Where(page => !string.IsNullOrWhiteSpace(page.SchemaName))
			.Select(page => new PageListItem {
				SchemaName = page.SchemaName!,
				UId = page.UId ?? string.Empty,
				PackageName = page.PackageName ?? string.Empty,
				ParentSchemaName = page.ParentSchemaName ?? string.Empty
			})
			.OrderBy(page => page.SchemaName, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	private static ApplicationEntityInfoResult LoadEntityInfo(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		string packageUId,
		string canonicalMainEntityName,
		string? canonicalMainEntityCaptionFallback,
		ApplicationEntityRecordDto entityRow)
	{
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest);
		string requestBody = JsonSerializer.Serialize(new { uId = entityRow.UId });
		// ENG-102683: a read that lands while Creatio reloads its route table after an OData rebuild is answered
		// success:false ("Collection was modified"); it is a read, so it is re-sent on the shared transient budget.
		(RuntimeSchemaResponseDto response, string responseJson) =
			SelectQueryHelper.SendWithTransientRetry<(RuntimeSchemaResponseDto Response, string Body)>(
				() =>
				{
					string body = client.ExecutePostRequest(url, requestBody);
					return (Deserialize<RuntimeSchemaResponseDto>(
						body,
						$"Runtime entity schema request '{entityRow.UId}'",
						url), body);
				},
				answer => !answer.Response.Success
					&& SelectQueryHelper.IsTransientServerFailure(answer.Response.ErrorInfo?.Message, answer.Body));
		if (!response.Success)
		{
			throw new InvalidOperationException(
				$"Runtime entity schema '{entityRow.UId}' was not returned: "
				+ SelectQueryHelper.DescribeServerFailure(response.ErrorInfo?.Message, responseJson));
		}

		if (response.Schema is null)
		{
			throw new InvalidOperationException($"Runtime entity schema '{entityRow.UId}' was not returned.");
		}

		string entityName = !string.IsNullOrWhiteSpace(response.Schema.Name)
			? response.Schema.Name
			: entityRow.Name ?? throw new InvalidOperationException("Entity name was not returned.");
		DesignSchemaDto? designSchema = TryLoadDesignSchema(client, serviceUrlBuilder, packageUId, entityName);
		IReadOnlyDictionary<string, DesignSchemaColumnDto> designColumns = BuildDesignColumnIndex(designSchema);
		List<ApplicationColumnInfoResult> columns = (response.Schema.Columns?.Items?.Values ??
			Enumerable.Empty<RuntimeSchemaColumnDto>())
			.Where(column => !column.IsInherited)
			.Select(column => MapColumn(column, GetDesignColumn(designColumns, column.Name)))
			.OrderBy(column => column.Name, StringComparer.OrdinalIgnoreCase)
			.ToList();

		return new ApplicationEntityInfoResult(
			entityRow.UId,
			entityName,
			ResolveEntityCaption(
				string.Equals(entityName, canonicalMainEntityName, StringComparison.OrdinalIgnoreCase),
				response.Schema.Caption,
				designSchema?.Caption,
				canonicalMainEntityCaptionFallback,
				entityRow.Caption,
				entityName),
			columns,
			response.Schema.IsVirtual);
	}

	private static ApplicationColumnInfoResult MapColumn(RuntimeSchemaColumnDto column, DesignSchemaColumnDto? designColumn)
	{
		string name = !string.IsNullOrWhiteSpace(column.Name)
			? column.Name
			: throw new InvalidOperationException("Runtime schema column name was not returned.");
		int? sourceType = column.DefaultValue?.ValueSourceType;
		string? defaultValueSource = sourceType.HasValue &&
			DefaultValueSourceNames.TryGetValue(sourceType.Value, out string? sourceName)
				? sourceName
				: null;
		object? defaultValue = GetDefaultValue(column.DefaultValue);
		EntitySchemaDefaultValueConfig? defaultValueConfig = CreateDefaultValueConfig(column.DefaultValue);

		return new ApplicationColumnInfoResult(
			name,
			ResolveLocalizedText(column.Caption, designColumn?.Caption, name),
			// GetDisplayName, NOT GetNameOrOrdinal: this tool ships the platform client-enum spelling
			// (SHORT_TEXT, FLOAT1) and its output must stay byte-identical (ENG-93202).
			CreatioDataValueType.GetDisplayName(column.DataValueType),
			column.ReferenceSchemaName,
			defaultValueSource,
			defaultValue,
			defaultValueConfig,
			column.IsRequired);
	}

	/// <summary>
	/// Builds the typed default-value config from the runtime <c>defValue</c> through the shared designer
	/// mapping, so the read shape carries exactly the fields the sync-schemas write path accepts:
	/// a Const keeps the stable lookup record GUID (or scalar) verbatim, a Sequence keeps its
	/// prefix and char count, a None source reads back as "no default" (null).
	/// </summary>
	/// <param name="defValue">The runtime default-value payload for the column, or <see langword="null"/>.</param>
	/// <returns>The typed config, or <see langword="null"/> when the column has no default.</returns>
	private static EntitySchemaDefaultValueConfig? CreateDefaultValueConfig(DefaultValueDto? defValue)
	{
		if (defValue is null)
		{
			return null;
		}

		return EntitySchemaDesignerSupport.CreateDefaultValueConfig(new EntitySchemaColumnDefValueDto
		{
			ValueSourceType = (EntitySchemaColumnDefSource)defValue.ValueSourceType,
			Value = ConvertJsonElement(defValue.Value),
			ValueSource = ConvertJsonElement(defValue.ValueSource) as string ?? string.Empty,
			SequencePrefix = defValue.SequencePrefix ?? string.Empty,
			SequenceNumberOfChars = defValue.SequenceNumberOfChars
		});
	}

	private static DesignSchemaColumnDto? GetDesignColumn(
		IReadOnlyDictionary<string, DesignSchemaColumnDto> designColumns,
		string? columnName)
	{
		if (string.IsNullOrWhiteSpace(columnName))
		{
			return null;
		}

		return designColumns.TryGetValue(columnName, out DesignSchemaColumnDto? designColumn)
			? designColumn
			: null;
	}

	private static IReadOnlyDictionary<string, DesignSchemaColumnDto> BuildDesignColumnIndex(DesignSchemaDto? designSchema)
	{
		if (designSchema?.Columns is null)
		{
			return new Dictionary<string, DesignSchemaColumnDto>(StringComparer.OrdinalIgnoreCase);
		}

		return designSchema.Columns
			.Where(column => !string.IsNullOrWhiteSpace(column.Name))
			.GroupBy(column => column.Name, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
	}

	private static object? GetDefaultValue(DefaultValueDto? defaultValue)
	{
		if (defaultValue is null)
		{
			return null;
		}

		if (defaultValue.ValueSourceType == 1)
		{
			return ConvertJsonElement(defaultValue.Value);
		}

		return ConvertJsonElement(defaultValue.ValueSource);
	}

	private static string ResolveLocalizedText(
		IReadOnlyDictionary<string, string>? runtimeValues,
		IEnumerable<DesignLocalizableStringDto>? designValues,
		params string?[] fallbacks)
	{
		return GetRuntimeLocalizedText(runtimeValues)
			?? GetDesignLocalizedText(designValues)
			?? GetFallbackText(fallbacks)
			?? string.Empty;
	}

	private static string ResolveEntityCaption(
		bool isCanonicalMainEntity,
		IReadOnlyDictionary<string, string>? runtimeValues,
		IEnumerable<DesignLocalizableStringDto>? designValues,
		params string?[] fallbacks)
	{
		string? runtimeCaption = GetRuntimeLocalizedText(runtimeValues);
		string? designCaption = GetDesignLocalizedText(designValues);
		if (ShouldPreferDesignCaptionForCanonicalMainEntity(isCanonicalMainEntity, runtimeCaption, designCaption))
		{
			return designCaption!;
		}

		if (ShouldPreferFallbackCaptionForCanonicalMainEntity(isCanonicalMainEntity, runtimeCaption, designCaption, fallbacks))
		{
			return fallbacks[0]!.Trim();
		}

		return runtimeCaption
			?? designCaption
			?? GetFallbackText(fallbacks)
			?? string.Empty;
	}

	private static bool ShouldPreferDesignCaptionForCanonicalMainEntity(
		bool isCanonicalMainEntity,
		string? runtimeCaption,
		string? designCaption)
	{
		return isCanonicalMainEntity &&
			string.Equals(runtimeCaption, BaseObjectCaption, StringComparison.OrdinalIgnoreCase) &&
			!string.IsNullOrWhiteSpace(designCaption) &&
			!string.Equals(runtimeCaption, designCaption, StringComparison.OrdinalIgnoreCase);
	}

	private static bool ShouldPreferFallbackCaptionForCanonicalMainEntity(
		bool isCanonicalMainEntity,
		string? runtimeCaption,
		string? designCaption,
		IReadOnlyList<string?> fallbacks)
	{
		return isCanonicalMainEntity &&
			string.Equals(runtimeCaption, BaseObjectCaption, StringComparison.OrdinalIgnoreCase) &&
			string.IsNullOrWhiteSpace(designCaption) &&
			fallbacks.Count > 0 &&
			!string.IsNullOrWhiteSpace(fallbacks[0]) &&
			!string.Equals(fallbacks[0]?.Trim(), BaseObjectCaption, StringComparison.OrdinalIgnoreCase);
	}

	private static string? GetFallbackText(IEnumerable<string?> fallbacks)
	{
		return fallbacks
			.Select(value => value?.Trim())
			.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
	}

	private static string? GetRuntimeLocalizedText(IReadOnlyDictionary<string, string>? localizedValues)
	{
		if (localizedValues == null || localizedValues.Count == 0)
		{
			return null;
		}

		foreach (string cultureName in GetPreferredCultureNames())
		{
			if (localizedValues.TryGetValue(cultureName, out string? value) && !string.IsNullOrWhiteSpace(value))
			{
				return value.Trim();
			}
		}

		return localizedValues.Values
			.Select(value => value?.Trim())
			.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
	}

	private static string? GetDesignLocalizedText(IEnumerable<DesignLocalizableStringDto>? localizedValues)
	{
		List<DesignLocalizableStringDto> values = localizedValues?
			.Where(value => !string.IsNullOrWhiteSpace(value.CultureName) && !string.IsNullOrWhiteSpace(value.Value))
			.ToList() ?? [];
		if (values.Count == 0)
		{
			return null;
		}

		foreach (string cultureName in GetPreferredCultureNames())
		{
			DesignLocalizableStringDto? exactMatch = values.FirstOrDefault(value =>
				string.Equals(value.CultureName, cultureName, StringComparison.OrdinalIgnoreCase));
			if (exactMatch is not null)
			{
				return exactMatch.Value.Trim();
			}
		}

			return values[0].Value.Trim();
	}

	private static IReadOnlyList<string> GetPreferredCultureNames()
	{
		string currentCultureName = EntitySchemaDesignerSupport.GetCurrentCultureName();
		if (string.Equals(currentCultureName, EntitySchemaDesignerSupport.DefaultCultureName, StringComparison.OrdinalIgnoreCase))
		{
			return [EntitySchemaDesignerSupport.DefaultCultureName];
		}

		return [currentCultureName, EntitySchemaDesignerSupport.DefaultCultureName];
	}

	private static DesignSchemaDto? TryLoadDesignSchema(
		IApplicationClient client,
		IServiceUrlBuilder serviceUrlBuilder,
		string packageUId,
		string entityName)
	{
		if (!Guid.TryParse(packageUId, out Guid parsedPackageUId))
		{
			return null;
		}

		try
		{
			string responseJson = client.ExecutePostRequest(
				serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignItem),
				JsonSerializer.Serialize(new
				{
					name = entityName,
					packageUId = parsedPackageUId,
					useFullHierarchy = true,
					cultures = GetPreferredCultureNames()
				}));
			if (string.IsNullOrWhiteSpace(responseJson))
			{
				return null;
			}

			DesignSchemaResponseDto? response = JsonSerializer.Deserialize<DesignSchemaResponseDto>(responseJson, JsonOptions);
			if (response?.Success != true || response.Schema is null)
			{
				return null;
			}

			return response.Schema;
		}
		catch
		{
			return null;
		}
	}

	// ENG-93365: routed through the shared guard so an HTML error/login page or a truncated body surfaces
	// as a typed error naming the endpoint, never as a raw System.Text.Json parser message.
	private static T Deserialize<T>(string responseJson, string operationName, string url) =>
		ServiceResponseJsonGuard.Deserialize<T>(operationName, url, responseJson, JsonOptions);

	private static object BuildInstalledApplicationsQuery(string? appId, string? appCode)
	{
		List<SelectQueryHelper.SelectQueryFilterDefinition> filters = [];
		if (!string.IsNullOrWhiteSpace(appId))
		{
			filters.Add(new SelectQueryHelper.SelectQueryFilterDefinition("Id", appId.Trim(), SelectQueryHelper.GuidDataValueType));
		}

		if (!string.IsNullOrWhiteSpace(appCode))
		{
			filters.Add(new SelectQueryHelper.SelectQueryFilterDefinition("Code", appCode.Trim(), SelectQueryHelper.TextDataValueType));
		}

		return SelectQueryHelper.BuildSelectQuery(
			"SysInstalledApp",
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Code", "Code"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Version", "Version")
			],
			filters);
	}

	private static object BuildApplicationEntitiesQuery(string appId, string packageUId)
	{
		return SelectQueryHelper.BuildSelectQuery(
			"ApplicationEntity",
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
				new SelectQueryHelper.SelectQueryColumnDefinition("Caption", "Caption")
			],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("Application", appId, SelectQueryHelper.GuidDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("Package", packageUId, SelectQueryHelper.GuidDataValueType)
			]);
	}

	private static object BuildApplicationPagesQuery(string packageName)
	{
		return SelectQueryHelper.BuildSelectQuery(
			"SysSchema",
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
				new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId"),
				new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", "PackageName"),
				new SelectQueryHelper.SelectQueryColumnDefinition("[SysSchema:Id:Parent].Name", "ParentSchemaName")
			],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "ClientUnitSchemaManager", SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("SysPackage.Name", packageName, SelectQueryHelper.TextDataValueType)
			]);
	}

	private static object? ConvertJsonElement(JsonElement? element)
	{
		if (!element.HasValue)
		{
			return null;
		}

		return ConvertJsonElement(element.Value);
	}

	private static object? ConvertJsonElement(JsonElement element)
	{
		return element.ValueKind switch
		{
			JsonValueKind.Undefined => null,
			JsonValueKind.Null => null,
			JsonValueKind.String => element.GetString(),
			JsonValueKind.Number when element.TryGetInt64(out long intValue) => intValue,
			JsonValueKind.Number when element.TryGetDecimal(out decimal decimalValue) => decimalValue,
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			_ => element.ToString()
		};
	}

	private sealed class SelectQueryResponseDto : SelectQueryHelper.SelectQueryResponseBaseDto
	{

		[JsonPropertyName("rows")]
		public List<InstalledApplicationDto> Rows { get; set; } = [];
	}

	private sealed class ApplicationEntitySelectQueryResponseDto : SelectQueryHelper.SelectQueryResponseBaseDto
	{
		[JsonPropertyName("rows")]
		public List<ApplicationEntityRecordDto> Rows { get; set; } = [];
	}

	private sealed class ApplicationPageSelectQueryResponseDto : SelectQueryHelper.SelectQueryResponseBaseDto
	{
		[JsonPropertyName("rows")]
		public List<ApplicationPageRecordDto> Rows { get; set; } = [];
	}

	private sealed class ApplicationPackagesResponseDto
	{
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorInfo")]
		public SelectQueryHelper.ErrorInfoDto? ErrorInfo { get; set; }

		[JsonPropertyName("packages")]
		public List<ApplicationPackageDto> Packages { get; set; } = [];
	}

	private sealed class RuntimeSchemaResponseDto
	{
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorInfo")]
		public SelectQueryHelper.ErrorInfoDto? ErrorInfo { get; set; }

		[JsonPropertyName("schema")]
		public RuntimeSchemaDto? Schema { get; set; }
	}

	private sealed class DesignSchemaResponseDto
	{
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("schema")]
		public DesignSchemaDto? Schema { get; set; }
	}

	private sealed class InstalledApplicationDto
	{
		[JsonPropertyName("Id")]
		public string Id { get; set; } = string.Empty;

		[JsonPropertyName("Code")]
		public string Code { get; set; } = string.Empty;

		[JsonPropertyName("Name")]
		public string Name { get; set; } = string.Empty;

		[JsonPropertyName("Version")]
		public string Version { get; set; } = string.Empty;
	}

	private sealed class ApplicationPackageDto
	{
		[JsonPropertyName("uId")]
		public string UId { get; set; } = string.Empty;

		[JsonPropertyName("name")]
		public string Name { get; set; } = string.Empty;

		[JsonPropertyName("isApplicationPrimaryPackage")]
		public bool IsApplicationPrimaryPackage { get; set; }
	}

	private sealed class ApplicationEntityRecordDto
	{
		[JsonPropertyName("UId")]
		public string UId { get; set; } = string.Empty;

		[JsonPropertyName("Name")]
		public string? Name { get; set; }

		[JsonPropertyName("Caption")]
		public string? Caption { get; set; }
	}

	private sealed class ApplicationPageRecordDto
	{
		[JsonPropertyName("Name")]
		public string? SchemaName { get; set; }

		[JsonPropertyName("UId")]
		public string? UId { get; set; }

		[JsonPropertyName("PackageName")]
		public string? PackageName { get; set; }

		[JsonPropertyName("ParentSchemaName")]
		public string? ParentSchemaName { get; set; }
	}

	private sealed class RuntimeSchemaDto
	{
		[JsonPropertyName("uId")]
		public string? UId { get; set; }

		[JsonPropertyName("name")]
		public string? Name { get; set; }

		[JsonPropertyName("caption")]
		public Dictionary<string, string>? Caption { get; set; }

		[JsonPropertyName("isVirtual")]
		public bool IsVirtual { get; set; }

		[JsonPropertyName("columns")]
		public RuntimeSchemaColumnsDto? Columns { get; set; }
	}

	private sealed class RuntimeSchemaColumnsDto
	{
		[JsonPropertyName("Items")]
		public Dictionary<string, RuntimeSchemaColumnDto>? Items { get; set; }
	}

	private sealed class RuntimeSchemaColumnDto
	{
		[JsonPropertyName("name")]
		public string? Name { get; set; }

		[JsonPropertyName("caption")]
		public Dictionary<string, string>? Caption { get; set; }

		[JsonPropertyName("dataValueType")]
		public int DataValueType { get; set; }

		[JsonPropertyName("isRequired")]
		public bool IsRequired { get; set; }

		[JsonPropertyName("isInherited")]
		public bool IsInherited { get; set; }

		[JsonPropertyName("referenceSchemaName")]
		public string? ReferenceSchemaName { get; set; }

		[JsonPropertyName("defValue")]
		public DefaultValueDto? DefaultValue { get; set; }
	}

	private sealed class DesignSchemaDto
	{
		[JsonPropertyName("caption")]
		public List<DesignLocalizableStringDto> Caption { get; set; } = [];

		[JsonPropertyName("columns")]
		public List<DesignSchemaColumnDto> Columns { get; set; } = [];
	}

	private sealed class DesignSchemaColumnDto
	{
		[JsonPropertyName("name")]
		public string? Name { get; set; }

		[JsonPropertyName("caption")]
		public List<DesignLocalizableStringDto> Caption { get; set; } = [];
	}

	private sealed class DesignLocalizableStringDto
	{
		[JsonPropertyName("cultureName")]
		public string? CultureName { get; set; }

		[JsonPropertyName("value")]
		public string? Value { get; set; }
	}

	private sealed class DefaultValueDto
	{
		[JsonPropertyName("valueSourceType")]
		public int ValueSourceType { get; set; }

		[JsonPropertyName("value")]
		public JsonElement? Value { get; set; }

		[JsonPropertyName("valueSource")]
		public JsonElement? ValueSource { get; set; }

		[JsonPropertyName("sequencePrefix")]
		public string? SequencePrefix { get; set; }

		[JsonPropertyName("sequenceNumberOfChars")]
		public int SequenceNumberOfChars { get; set; }
	}
}

/// <summary>
/// Lightweight application identity resolved by a single select query (no entities or pages loaded).
/// </summary>
/// <param name="Id">Installed application GUID.</param>
/// <param name="Code">Installed application code.</param>
/// <param name="Name">Installed application display name.</param>
/// <param name="Version">Installed application version, or null if not set.</param>
public sealed record InstalledAppSummary(string Id, string Code, string Name, string? Version);

/// <summary>
/// Structured application package and entity information returned by application MCP tools.
/// </summary>
/// <param name="PackageUId">Identifier of the package the entities and pages were read from: the primary package, or
/// the editable current package of an application without one (see <paramref name="PackageRole"/>).</param>
/// <param name="PackageName">Name of that package.</param>
/// <param name="Entities">Application entity details.</param>
/// <param name="ApplicationId">Installed application identifier.</param>
/// <param name="ApplicationName">Installed application display name.</param>
/// <param name="ApplicationCode">Installed application code.</param>
/// <param name="ApplicationVersion">Installed application version.</param>
/// <param name="SchemaNamePrefix">Schema name prefix of the environment, when known.</param>
/// <param name="Warnings">Non-fatal findings of the operation that produced the result, for example a failed
/// navigation cache reset after <c>create-app</c>; <see langword="null"/> when there are none.</param>
/// <param name="NextStep">What the caller does next when an open browser tab does not show the change, set by
/// <c>create-app</c>; <see langword="null"/> for read results.</param>
/// <param name="PackageRole">Which package was read: <c>primary</c>, or <c>current</c> when the application has no
/// primary package; <see langword="null"/> when the caller named the package explicitly.</param>
public sealed record ApplicationInfoResult(
	string PackageUId,
	string PackageName,
	IReadOnlyList<ApplicationEntityInfoResult> Entities,
	IReadOnlyList<PageListItem>? Pages = null,
	string? ApplicationId = null,
	string? ApplicationName = null,
	string? ApplicationCode = null,
	string? ApplicationVersion = null,
	string? SchemaNamePrefix = null,
	IReadOnlyList<string>? Warnings = null,
	string? NextStep = null,
	string? PackageRole = null);

/// <summary>
/// Structured entity information returned as part of application info results.
/// </summary>
/// <param name="UId">Entity identifier.</param>
/// <param name="Name">Entity schema name.</param>
/// <param name="Caption">Entity caption.</param>
/// <param name="Columns">Non-inherited runtime columns.</param>
/// <param name="IsVirtual">Whether the entity schema is virtual and has no physical database table.</param>
public sealed record ApplicationEntityInfoResult(
	string UId,
	string Name,
	string Caption,
	IReadOnlyList<ApplicationColumnInfoResult> Columns,
	bool IsVirtual = false);

/// <summary>
/// Structured column information returned as part of application info results.
/// </summary>
/// <param name="Name">Column name.</param>
/// <param name="Caption">Column caption.</param>
/// <param name="DataValueType">Creatio data-value-type name.</param>
/// <param name="ReferenceSchema">Optional lookup reference schema.</param>
/// <param name="DefaultValueSource">Optional default-value source name.</param>
/// <param name="DefaultValue">Optional default-value payload.</param>
/// <param name="DefaultValueConfig">Typed default-value config in the sync-schemas write vocabulary
/// (source plus value / value-source / sequence fields) when the column has a default; null means no
/// default. Round-trips verbatim into a sync-schemas column.</param>
/// <param name="Required">Whether the runtime column is required.</param>
public sealed record ApplicationColumnInfoResult(
	string Name,
	string Caption,
	string DataValueType,
	string? ReferenceSchema = null,
	object? DefaultValueSource = null,
	object? DefaultValue = null,
	EntitySchemaDefaultValueConfig? DefaultValueConfig = null,
	bool Required = false);
