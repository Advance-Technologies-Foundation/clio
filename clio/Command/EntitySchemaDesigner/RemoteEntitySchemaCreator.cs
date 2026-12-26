using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.Localization;
using Clio.Common;
using Clio.Common.Responses;
using Clio.Package;
using Terrasoft.Core.Entities;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>Creates and publishes entity schemas in a remote package.</summary>
public interface IRemoteEntitySchemaCreator{
	#region Methods: Public

	/// <summary>Creates a new schema, rejecting an existing schema in the target package.</summary>
	/// <param name="options">Schema metadata and target environment/package.</param>
	void Create(CreateEntitySchemaOptions options);

	#endregion
}

internal sealed class RemoteEntitySchemaCreator : IRemoteEntitySchemaCreator{
	#region Fields: Private

	private const string TitleLocalizationsArgumentName = "title-localizations";

	internal const string ODataBuildRequestFailedWarningFragment =
		EntitySchemaPublisher.ODataBuildRequestFailedWarningFragment;

	private const string DefaultMaskingPattern = ".*";
	private const string DefaultMaskingReplacement = "********";
	private readonly IApplicationPackageListProvider _applicationPackageListProvider;
	private readonly IEntitySchemaDefaultValueSourceResolver _defaultValueSourceResolver;
	private readonly IRemoteEntitySchemaDesignerClient _entitySchemaDesignerClient;
	private readonly ILogger _logger;
	private readonly ISysSettingsManager _sysSettingsManager;
	private readonly IEntitySchemaCaptionCultureResolver _captionCultureResolver;
	private readonly IEntitySchemaPublisher _entitySchemaPublisher;
	private readonly FindEntitySchemaCommand _findEntitySchemaCommand;
	private readonly ICultureAvailabilityGuard _cultureAvailabilityGuard;
	private readonly IInheritedLookupOverride _inheritedLookupOverride;
	private readonly IReplacingLayerPermissionSwitches _replacingLayerPermissionSwitches;
	private readonly IMissingReferenceSchemaExplainer _missingReferenceExplainer;

	#endregion

	#region Class: Nested

	private sealed record ParsedColumn(
		string Name,
		string Type,
		string Title,
		IReadOnlyDictionary<string, string>? TitleLocalizations,
		string? ReferenceSchemaName,
		bool? Required,
		string? DefaultValueSource,
		string? DefaultValue,
		EntitySchemaDefaultValueConfig? DefaultValueConfig,
		bool? Masked,
		bool? Cloneable = null,
		bool IsOverride = false){
		public bool IsLookup => EntitySchemaDesignerSupport.IsLookupTypeName(Type);
	}

	private sealed record StructuredColumnSpec(
		[property: JsonPropertyName("name")] string Name,
		[property: JsonPropertyName("type")] string Type,
		[property: JsonPropertyName(TitleLocalizationsArgumentName)] Dictionary<string, string>? TitleLocalizations = null) {
		[property: JsonPropertyName("title")]
		public string? Title { get; init; }

		[property: JsonPropertyName("caption")]
		public string? Caption { get; init; }

		[property: JsonPropertyName("reference-schema-name")]
		public string? ReferenceSchemaName { get; init; }

		[property: JsonPropertyName("required")]
		public bool? Required { get; init; }

		[property: JsonPropertyName("default-value-source")]
		public string? DefaultValueSource { get; init; }

		[property: JsonPropertyName("default-value")]
		public string? DefaultValue { get; init; }

		[property: JsonPropertyName("default-value-config")]
		public EntitySchemaDefaultValueConfig? DefaultValueConfig { get; init; }

		[property: JsonPropertyName("masked")]
		public bool? Masked { get; init; }

		[property: JsonPropertyName("cloneable")]
		public bool? Cloneable { get; init; }

		[property: JsonPropertyName("override")]
		public bool? Override { get; init; }
	}

	#endregion

	#region Constructors: Public

	// Keep the existing environment-scoped services explicit; a dependency bundle would only hide them.
	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "DI composition requires the existing designer collaborators and package-scoped schema finder.")]
	public RemoteEntitySchemaCreator(
		IApplicationPackageListProvider applicationPackageListProvider,
		IEntitySchemaDefaultValueSourceResolver defaultValueSourceResolver,
		IRemoteEntitySchemaDesignerClient entitySchemaDesignerClient,
		ILogger logger,
		ISysSettingsManager sysSettingsManager,
		IEntitySchemaCaptionCultureResolver captionCultureResolver,
		IEntitySchemaPublisher entitySchemaPublisher,
		FindEntitySchemaCommand findEntitySchemaCommand,
		ICultureAvailabilityGuard cultureAvailabilityGuard,
		IInheritedLookupOverride inheritedLookupOverride,
		IReplacingLayerPermissionSwitches replacingLayerPermissionSwitches,
		IMissingReferenceSchemaExplainer missingReferenceExplainer) {
		_applicationPackageListProvider = applicationPackageListProvider;
		_defaultValueSourceResolver = defaultValueSourceResolver;
		_entitySchemaDesignerClient = entitySchemaDesignerClient;
		_logger = logger;
		_sysSettingsManager = sysSettingsManager;
		_captionCultureResolver = captionCultureResolver;
		_entitySchemaPublisher = entitySchemaPublisher;
		_findEntitySchemaCommand = findEntitySchemaCommand;
		_cultureAvailabilityGuard = cultureAvailabilityGuard;
		_inheritedLookupOverride = inheritedLookupOverride;
		_replacingLayerPermissionSwitches = replacingLayerPermissionSwitches;
		_missingReferenceExplainer = missingReferenceExplainer;
	}

	/// <summary>
	/// Resolves the effective caption culture for a create-entity run via
	/// <see cref="IEntitySchemaCaptionCultureResolver"/>: an explicit <c>--caption-culture</c> override
	/// wins; otherwise the connected user's profile culture; otherwise the <c>en-US</c> fallback.
	/// </summary>
	private string ResolveEffectiveCultureName(CreateEntitySchemaOptions options) {
		return _captionCultureResolver.ResolveEffectiveCulture(options, options.CaptionCulture);
	}

	#endregion

	#region Methods: Private

	private void ApplySchemaMetadata(
		EntityDesignSchemaDto schema,
		CreateEntitySchemaOptions options,
		IReadOnlyCollection<ParsedColumn> parsedColumns,
		PackageInfo package,
		string cultureName) {
		TitleLocalizationNormalizationResult schemaTitleNormalization =
			EntitySchemaDesignerSupport.NormalizeTitleLocalizations(
				options.TitleLocalizations,
				options.Title,
				TitleLocalizationsArgumentName,
				cultureName);
		schema.Name = options.SchemaName;
		schema.Caption = EntitySchemaDesignerSupport.CreateLocalizableStrings(
			schemaTitleNormalization.Localizations,
			schemaTitleNormalization.EffectiveTitle,
			cultureName);
		EntitySchemaDesignerSupport.EnsurePackageAssigned(schema, package);
		schema.Columns ??= [];
		schema.Indexes ??= [];
		schema.InheritedColumns ??= [];
		if (options.IsVirtual) {
			schema.IsVirtual = true;
		}
		if (options.IsDBView.HasValue) {
			schema.IsDBView = options.IsDBView.Value;
		}
		NormalizeAdministrationMetadata(schema);

		EnsureSingleOverridePerColumn(parsedColumns);
		Dictionary<string, ManagerItemDto> referenceSchemas = parsedColumns.Any(c => c.IsLookup || c.IsOverride)
			? GetReferenceSchemas(package.Descriptor.UId, options)
			: new Dictionary<string, ManagerItemDto>(StringComparer.OrdinalIgnoreCase);
		List<EntitySchemaColumnDto> columns = schema.Columns.ToList();
		foreach (ParsedColumn parsedColumn in parsedColumns) {
			if (parsedColumn.IsOverride) {
				ApplyInheritedLookupOverride(schema, parsedColumn, referenceSchemas, cultureName, options);
				continue;
			}
			if (EntitySchemaDesignerSupport.IsInheritedColumn(schema, parsedColumn.Name)) {
				throw new InvalidOperationException(
					EntitySchemaDesignerSupport.BuildInheritedNameConflictMessage(schema, parsedColumn.Name));
			}
			columns.Add(CreateColumn(parsedColumn, referenceSchemas, package, cultureName, options));
		}

		if (!schema.ParentSchema.HasValue() && columns.All(column => !column.IsGuidType())) {
			columns.Insert(0, CreateColumn(
				new ParsedColumn(ResolvePrimaryColumnName(), "guid", "Id", null, null, null, null, null, null, null),
				referenceSchemas,
				package,
				cultureName,
				options));
		}

		schema.Columns = columns;
		if (!schema.ParentSchema.HasValue()) {
			EntitySchemaColumnDto? primaryColumn = columns.FirstOrDefault(column => column.IsGuidType());
			if (primaryColumn is not null) {
				// A copied record needs a key of its own, as in Creatio's own Id column.
				primaryColumn.IsValueCloneable = false;
				schema.PrimaryColumn = primaryColumn;
			}
		}
		schema.PrimaryDisplayColumn ??= columns.FirstOrDefault(column => column.IsTextType());
	}

	private static void EnsureSingleOverridePerColumn(IEnumerable<ParsedColumn> parsedColumns) {
		string? repeatedColumnName = EntitySchemaDesignerSupport.FindRepeatedColumnName(parsedColumns
			.Where(column => column.IsOverride)
			.Select(column => column.Name));
		if (repeatedColumnName != null) {
			throw new InvalidOperationException(
				$"Inherited column '{repeatedColumnName}' is overridden more than once in one request; send one " +
				"override per inherited column.");
		}
	}

	private void ApplyInheritedLookupOverride(
		EntityDesignSchemaDto schema,
		ParsedColumn parsedColumn,
		IReadOnlyDictionary<string, ManagerItemDto> referenceSchemas,
		string cultureName,
		CreateEntitySchemaOptions options) {
		referenceSchemas.TryGetValue(parsedColumn.ReferenceSchemaName, out ManagerItemDto? referenceSchema);
		EntitySchemaColumnDto column = _inheritedLookupOverride.Apply(schema, parsedColumn.Name,
			parsedColumn.ReferenceSchemaName, referenceSchema, options);
		if (parsedColumn.TitleLocalizations == null && string.IsNullOrWhiteSpace(parsedColumn.Title)) {
			return;
		}
		EntitySchemaDesignerSupport.ApplyColumnCaptionAndDescription(column, parsedColumn.Title,
			parsedColumn.TitleLocalizations, null, null, cultureName);
	}

	private static void NormalizeAdministrationMetadata(EntityDesignSchemaDto schema) {
		if (schema.ParentSchema.HasValue()) {
			return;
		}

		schema.AdministratedByOperations = false;
		schema.AdministratedByColumns = false;
		schema.AdministratedByRecords = false;
		schema.UseDenyRecordRights = false;
		schema.RightSchemaName = string.Empty;
	}

	private EntityDesignSchemaDto AssignParentSchema(
		EntityDesignSchemaDto schema,
		string parentSchemaName,
		Guid packageUId,
		CreateEntitySchemaOptions options) {
		AvailableEntitySchemasResponse parentResponse = _entitySchemaDesignerClient.GetAvailableParentSchemas(
			new GetAvailableSchemasRequestDto {
				PackageUId = packageUId,
				UseFullHierarchy = false
			},
			options);
		ManagerItemDto parent = parentResponse.Items?.FirstOrDefault(item =>
			string.Equals(item.Name, parentSchemaName, StringComparison.OrdinalIgnoreCase));
		if (parent == null) {
			throw new InvalidOperationException(
				$"Parent schema '{parentSchemaName}' is not available for package '{schema.Package?.Name ?? packageUId.ToString()}'.");
		}

		DesignerResponse<EntityDesignSchemaDto> response = _entitySchemaDesignerClient.AssignParentSchema(
			new AssignParentSchemaRequestDto<EntityDesignSchemaDto> {
				DesignSchema = schema,
				ParentSchemaUId = parent.UId,
				UseFullHierarchy = false
			},
			options);
		return response.Schema ?? throw new InvalidOperationException("AssignParentSchema returned no schema.");
	}

	private void ApplyDefaultValue(EntitySchemaColumnDto column, ParsedColumn parsedColumn, CreateEntitySchemaOptions options) {
		EntitySchemaDefaultValueConfig? defaultValueConfig = EntitySchemaDesignerSupport.ResolveDefaultValueConfig(
			parsedColumn.DefaultValueConfig,
			parsedColumn.DefaultValueSource,
			parsedColumn.DefaultValue,
			$"Column '{parsedColumn.Name}'");
		if (defaultValueConfig == null) {
			return;
		}
		EntitySchemaColumnDefSource defaultValueSource = EntitySchemaDesignerSupport.ParseDefaultValueSource(
			defaultValueConfig.Source)
			?? throw new InvalidOperationException(
				$"Column '{parsedColumn.Name}' requires default-value-config.source.");
		if (defaultValueSource == EntitySchemaColumnDefSource.None) {
			column.DefValue = null;
			return;
		}
		defaultValueConfig = _defaultValueSourceResolver.Resolve(
			defaultValueConfig,
			column.DataValueType ?? 0,
			$"Column '{parsedColumn.Name}'",
			options,
			column.ReferenceSchema?.Name);
		column.DefValue = EntitySchemaDesignerSupport.CreateDefaultValueDto(defaultValueConfig,
			$"Column '{parsedColumn.Name}'");
	}

	private bool CheckUniqueSchemaName(string schemaName, Guid excludeUId, CreateEntitySchemaOptions options) {
		BoolResponse response = _entitySchemaDesignerClient.CheckUniqueSchemaName(
			EntitySchemaDesignerSupport.EntitySchemaManagerName,
			schemaName,
			excludeUId,
			options);
		return response.Value;
	}

	private EntitySchemaColumnDto CreateColumn(
		ParsedColumn parsedColumn,
		IReadOnlyDictionary<string, ManagerItemDto> referenceSchemas,
		PackageInfo package,
		string cultureName,
		CreateEntitySchemaOptions options) {
		if (!EntitySchemaDesignerSupport.TryResolveDataValueType(parsedColumn.Type, out int dataValueType)) {
			throw new InvalidOperationException(
				$"Column type '{parsedColumn.Type}' is not supported. Supported types: {GetSupportedTypesList()}.");
		}
		ValidateDefaultValue(parsedColumn, dataValueType, options);
		ValidateMaskedOption(parsedColumn, dataValueType);
		TitleLocalizationNormalizationResult titleNormalization =
			EntitySchemaDesignerSupport.NormalizeTitleLocalizations(
				parsedColumn.TitleLocalizations,
				parsedColumn.Title,
				TitleLocalizationsArgumentName,
				cultureName);

		EntitySchemaColumnDto column = new() {
			UId = Guid.NewGuid(),
			Name = parsedColumn.Name,
			DataValueType = dataValueType,
			Caption = EntitySchemaDesignerSupport.CreateLocalizableStrings(
				titleNormalization.Localizations,
				titleNormalization.EffectiveTitle,
				cultureName),
			RequirementType = parsedColumn.Required == true
				? (int)EntitySchemaColumnRequirementType.ApplicationLevel
				: (int)EntitySchemaColumnRequirementType.None,
			Masked = parsedColumn.Masked ?? false,
			ValueMasked = parsedColumn.Masked ?? false
		};
		if (column.ValueMasked) {
			column.ValueMaskingSettings = CreateValueMaskingSettings(options.SchemaName, parsedColumn.Name);
		}
		ApplyDefaultValue(column, parsedColumn, options);
		column.IsValueCloneable =
			EntitySchemaDesignerSupport.ResolveNewColumnCloneable(parsedColumn.Cloneable, column.DefValue);
		if (parsedColumn.IsLookup) {
			if (!referenceSchemas.TryGetValue(parsedColumn.ReferenceSchemaName!, out ManagerItemDto referenceSchema)) {
				throw new InvalidOperationException(_missingReferenceExplainer.Explain(
					new MissingReferenceSchema(parsedColumn.ReferenceSchemaName!, package.Descriptor.UId,
						package.Descriptor.Name, $"for lookup column '{parsedColumn.Name}'",
						$"lookup column '{parsedColumn.Name}' can reference only a non-virtual schema"),
					options));
			}

			column.ReferenceSchema = new EntityDesignSchemaDto {
				UId = referenceSchema.UId,
				Name = referenceSchema.Name,
				Caption = [
					new LocalizableStringDto {
						CultureName = cultureName,
						Value = referenceSchema.Caption
					}
				]
			};
		} else if (EntitySchemaDesignerSupport.IsImageLookupDataValueType(dataValueType)) {
			// ImageLookup ("Image link") is the column type crt.ImageInput binds to. It always references the
			// platform SysImage schema and is indexed; the reference is implicit, never user-supplied.
			column.ReferenceSchema = EntitySchemaDesignerSupport.CreateSysImageReferenceSchema();
			column.Indexed = true;
		}

		return column;
	}

	private static EntitySchemaColumnValueMaskingSettingsDto CreateValueMaskingSettings(
		string schemaName,
		string columnName) {
		return new EntitySchemaColumnValueMaskingSettingsDto {
			Pattern = DefaultMaskingPattern,
			Replacement = DefaultMaskingReplacement,
			AdminOperationCode = $"{schemaName}_{columnName}_UnmaskedValue"
		};
	}

	private void ValidateDefaultValue(ParsedColumn parsedColumn, int dataValueType, CreateEntitySchemaOptions options) {
		if (UsesUnsupportedLegacyBinaryDefaultValue(parsedColumn, dataValueType)) {
			throw new InvalidOperationException(
				$"Column '{parsedColumn.Name}' of type '{EntitySchemaDesignerSupport.GetFriendlyTypeName(dataValueType)}' does not support default-value or default-value-source Const.");
		}
		EntitySchemaDefaultValueConfig? defaultValueConfig = EntitySchemaDesignerSupport.ResolveDefaultValueConfig(
			parsedColumn.DefaultValueConfig,
			parsedColumn.DefaultValueSource,
			parsedColumn.DefaultValue,
			$"Column '{parsedColumn.Name}'");
		if (defaultValueConfig != null) {
			defaultValueConfig = _defaultValueSourceResolver.Resolve(
				defaultValueConfig,
				dataValueType,
				$"Column '{parsedColumn.Name}'",
				options);
		}
		EntitySchemaDesignerSupport.ValidateDefaultValueConfig(defaultValueConfig, dataValueType,
			$"Column '{parsedColumn.Name}'");
	}

	private string ResolvePrimaryColumnName() {
		try {
			string schemaNamePrefix = NormalizeTextSysSettingValue(
				_sysSettingsManager.GetSysSettingValueByCode(SysSettingCodes.SchemaNamePrefix));
			return string.IsNullOrWhiteSpace(schemaNamePrefix)
				? "Id"
				: $"{schemaNamePrefix}Id";
		}
		catch {
			return "Id";
		}
	}

	private static string NormalizeTextSysSettingValue(string? value) {
		return value?.Trim().Trim('"') ?? string.Empty;
	}

	private static bool UsesUnsupportedLegacyBinaryDefaultValue(ParsedColumn parsedColumn, int dataValueType) {
		if (parsedColumn.DefaultValueConfig != null
			|| !EntitySchemaDesignerSupport.IsBinaryLikeDataValueType(dataValueType)) {
			return false;
		}
		EntitySchemaColumnDefSource? defaultValueSource = EntitySchemaDesignerSupport.ParseDefaultValueSource(parsedColumn.DefaultValueSource);
		return parsedColumn.DefaultValue != null || defaultValueSource == EntitySchemaColumnDefSource.Const;
	}

	private static void ValidateMaskedOption(ParsedColumn parsedColumn, int dataValueType) {
		if (!parsedColumn.Masked.HasValue) {
			return;
		}

		bool isTextLikeType = EntitySchemaDesignerSupport.IsTextLikeDataValueType(dataValueType);
		bool isSecureTextType = dataValueType == EntitySchemaDesignerSupport.SupportedDataValueTypes["secureText"];
		if (!isTextLikeType && !isSecureTextType) {
			throw new InvalidOperationException(
				$"Column '{parsedColumn.Name}' can use masked only for Text or SecureText types.");
		}
	}

	private Dictionary<string, ManagerItemDto> GetReferenceSchemas(Guid packageUId, CreateEntitySchemaOptions options) {
		AvailableEntitySchemasResponse response = _entitySchemaDesignerClient.GetAvailableReferenceSchemas(
			new GetAvailableSchemasRequestDto {
				PackageUId = packageUId,
				UseFullHierarchy = false,
				AllowVirtual = false
			},
			options);
		return response.Items?
					   .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
					   .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase)
			   ?? new Dictionary<string, ManagerItemDto>(StringComparer.OrdinalIgnoreCase);
	}

	private IEnumerable<ParsedColumn> ParseColumns(IEnumerable<string> columnSpecs) {
		if (columnSpecs == null) {
			yield break;
		}

		foreach (string columnSpec in columnSpecs.Where(spec => !string.IsNullOrWhiteSpace(spec))) {
			if (columnSpec.TrimStart().StartsWith("[", StringComparison.Ordinal)) {
				StructuredColumnSpec[] structuredColumns = JsonSerializer.Deserialize<StructuredColumnSpec[]>(
					columnSpec, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
				if (structuredColumns.Length == 0) {
					throw new InvalidOperationException("Structured column array must contain at least one column.");
				}
				foreach (StructuredColumnSpec column in structuredColumns) {
					yield return BuildStructuredColumn(column, columnSpec);
				}
			} else {
				yield return ParseColumn(columnSpec);
			}
		}
	}

	private static ParsedColumn ParseStructuredColumn(string columnSpec) {
		StructuredColumnSpec structuredColumn = JsonSerializer.Deserialize<StructuredColumnSpec>(
			columnSpec,
			new JsonSerializerOptions {
				PropertyNameCaseInsensitive = true
			}) ?? throw new InvalidOperationException("Structured column payload is empty.");
		return BuildStructuredColumn(structuredColumn, columnSpec);
	}

	private static ParsedColumn BuildStructuredColumn(StructuredColumnSpec structuredColumn, string columnSpec) {
		if (structuredColumn is null) {
			throw new InvalidOperationException("Structured column array must not contain null entries.");
		}
		if (structuredColumn.Override == true) {
			return BuildOverrideColumn(structuredColumn, columnSpec);
		}
		string name = structuredColumn.Name?.Trim();
		string type = structuredColumn.Type?.Trim();
		ValidateSupportedColumnValues(columnSpec, name, type);
		IReadOnlyDictionary<string, string>? titleLocalizations = structuredColumn.TitleLocalizations == null
			? null
			: EntitySchemaDesignerSupport.NormalizeLocalizationMap(
				structuredColumn.TitleLocalizations,
				TitleLocalizationsArgumentName);
		string title = ResolveTitle(structuredColumn, name);
		string? referenceSchemaName = string.IsNullOrWhiteSpace(structuredColumn.ReferenceSchemaName)
			? null
			: structuredColumn.ReferenceSchemaName.Trim();
		ValidateLookupReferenceSchema(columnSpec, type, referenceSchemaName);
		_ = EntitySchemaDesignerSupport.ParseDefaultValueSource(structuredColumn.DefaultValueSource);

		return new ParsedColumn(
			name,
			type,
			title,
			titleLocalizations,
			referenceSchemaName,
			structuredColumn.Required,
			structuredColumn.DefaultValueSource,
			structuredColumn.DefaultValue,
			structuredColumn.DefaultValueConfig,
			structuredColumn.Masked,
			structuredColumn.Cloneable);
	}

	// An override changes only the reference schema and, optionally, the caption of an inherited lookup; every
	// other column property belongs to the parent schema.
	private static ParsedColumn BuildOverrideColumn(StructuredColumnSpec structuredColumn, string columnSpec) {
		string name = structuredColumn.Name?.Trim();
		if (string.IsNullOrWhiteSpace(name)) {
			throw new InvalidOperationException(
				$"Column '{columnSpec}' is missing its column code. Provide a non-empty column name.");
		}
		string? disallowedProperty = GetDisallowedOverrideProperty(structuredColumn);
		if (disallowedProperty != null) {
			throw new InvalidOperationException(
				$"Override column '{name}' cannot set '{disallowedProperty}'. An override may set only " +
				$"reference-schema-name and title or {TitleLocalizationsArgumentName}; the inherited column keeps " +
				"every other property of the parent schema.");
		}
		if (string.IsNullOrWhiteSpace(structuredColumn.ReferenceSchemaName)) {
			throw new InvalidOperationException(
				EntitySchemaDesignerSupport.BuildOverrideWithoutReferenceMessage(name));
		}
		IReadOnlyDictionary<string, string>? titleLocalizations = structuredColumn.TitleLocalizations == null
			? null
			: EntitySchemaDesignerSupport.NormalizeLocalizationMap(
				structuredColumn.TitleLocalizations,
				TitleLocalizationsArgumentName);
		string? title = !string.IsNullOrWhiteSpace(structuredColumn.Title)
			? structuredColumn.Title.Trim()
			: structuredColumn.Caption?.Trim();
		return new ParsedColumn(name, null, title, titleLocalizations, structuredColumn.ReferenceSchemaName.Trim(),
			null, null, null, null, null, IsOverride: true);
	}

	private static string? GetDisallowedOverrideProperty(StructuredColumnSpec structuredColumn) {
		(bool IsSet, string Name)[] properties = [
			(!string.IsNullOrWhiteSpace(structuredColumn.Type), "type"),
			(structuredColumn.Required.HasValue, "required"),
			(structuredColumn.DefaultValueSource != null, "default-value-source"),
			(structuredColumn.DefaultValue != null, "default-value"),
			(structuredColumn.DefaultValueConfig != null, "default-value-config"),
			(structuredColumn.Masked.HasValue, "masked"),
			(structuredColumn.Cloneable.HasValue, "cloneable")
		];
		return properties.FirstOrDefault(property => property.IsSet).Name;
	}

	private static string GetLookupReferenceSchemaName(string[] parts) {
		return parts.Length == 4 && !string.IsNullOrWhiteSpace(parts[3])
			? parts[3].Trim()
			: null;
	}

	private static string GetSupportedTypesList() {
		return EntitySchemaDesignerSupport.GetSupportedTypesList();
	}

	private static string GetTitle(string[] parts, string name) {
		return parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2])
			? parts[2].Trim()
			: name;
	}

	private static void ValidateColumnFormat(string columnSpec, string[] parts) {
		if (parts.Length is < 2 or > 4) {
			throw new InvalidOperationException(
				$"Column '{columnSpec}' has invalid format. Expected <name>:<type>[:<title>[:<refSchema>]].");
		}
	}

	private static void ValidateLookupReferenceSchema(string columnSpec, string type, string? referenceSchemaName) {
		bool isLookup = EntitySchemaDesignerSupport.IsLookupTypeName(type);
		if (isLookup && string.IsNullOrWhiteSpace(referenceSchemaName)) {
			throw new InvalidOperationException(
				$"Lookup column '{columnSpec}' must specify a reference schema name.");
		}

		if (!isLookup && !string.IsNullOrWhiteSpace(referenceSchemaName)) {
			if (EntitySchemaDesignerSupport.TryResolveDataValueType(type, out int dataValueType)
				&& EntitySchemaDesignerSupport.IsImageLookupDataValueType(dataValueType)) {
				throw new InvalidOperationException(
					$"ImageLookup ('Image link') column '{columnSpec}' references the SysImage schema automatically; " +
					"do not specify a reference schema name.");
			}
			throw new InvalidOperationException(
				$"Column '{columnSpec}' can specify a reference schema name only for lookup columns.");
		}
	}

	// The two failures are reported separately on purpose. Collapsing them into one message that ends with
	// "Supported types: …" made a MISSING COLUMN CODE read as a rejected TYPE: a caller whose column code was
	// dropped upstream spent the debugging effort on the type token instead (issue #947).
	private static void ValidateSupportedColumnValues(string columnSpec, string name, string type) {
		if (string.IsNullOrWhiteSpace(name)) {
			throw new InvalidOperationException(
				$"Column '{columnSpec}' is missing its column code. Provide a non-empty column name.");
		}
		if (!EntitySchemaDesignerSupport.TryResolveDataValueType(type, out _)) {
			throw new InvalidOperationException(
				$"Column '{columnSpec}' has an unsupported type '{type}'. Supported types: {GetSupportedTypesList()}. " +
				"Type names are case-insensitive.");
		}
	}

	private ParsedColumn ParseColumn(string columnSpec) {
		if (columnSpec.TrimStart().StartsWith("{", StringComparison.Ordinal)) {
			return ParseStructuredColumn(columnSpec);
		}

		string[] parts = columnSpec.Split(':');
		ValidateColumnFormat(columnSpec, parts);

		string name = parts[0].Trim();
		string type = parts[1].Trim();
		ValidateSupportedColumnValues(columnSpec, name, type);

		string title = GetTitle(parts, name);
		string? referenceSchemaName = GetLookupReferenceSchemaName(parts);
		ValidateLookupReferenceSchema(columnSpec, type, referenceSchemaName);

		return new ParsedColumn(name, type, title, null, referenceSchemaName, null, null, null, null, null);
	}

	private static string ResolveTitle(StructuredColumnSpec column, string fallbackName) {
		if (column.TitleLocalizations?.Count > 0) {
			return EntitySchemaDesignerSupport.GetRequiredLocalizationValue(
				column.TitleLocalizations,
				TitleLocalizationsArgumentName);
		}
		if (!string.IsNullOrWhiteSpace(column.Title)) {
			return column.Title.Trim();
		}
		if (!string.IsNullOrWhiteSpace(column.Caption)) {
			return column.Caption.Trim();
		}
		return fallbackName;
	}

	private void PublishSchema(CreateEntitySchemaOptions options) {
		// Saving + DDL alone leave the schema invisible to lookup pickers, sys-setting reference lists, and
		// OData until the configuration is built (ENG-90403). A new schema is a new OData entity type, so the
		// entities assembly always has to be rebuilt for it.
		_entitySchemaPublisher.PublishSavedChanges(options, options.SchemaName, "was created and saved",
			ODataContractImpact.Changed);
	}

	private PackageInfo ResolvePackage(string packageName) {
		PackageInfo package = _applicationPackageListProvider
							  .GetPackages()
							  .FirstOrDefault(p =>
								  string.Equals(p.Descriptor.Name, packageName, StringComparison.OrdinalIgnoreCase));
		return package ?? throw new InvalidOperationException($"Package '{packageName}' was not found.");
	}

	private void VerifyReloadedSchema(CreateEntitySchemaOptions options, EntityDesignSchemaDto reloadedSchema,
		IReadOnlyCollection<ParsedColumn> overrideColumns) {
		if (!string.Equals(reloadedSchema.Name, options.SchemaName, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				$"Schema '{options.SchemaName}' was reloaded with unexpected name '{reloadedSchema.Name}'.");
		}
		if (options.IsDBView.HasValue && reloadedSchema.IsDBView != options.IsDBView.Value) {
			throw new InvalidOperationException($"Database-view flag was not persisted for schema '{options.SchemaName}'.");
		}
		foreach (ParsedColumn overrideColumn in overrideColumns) {
			_inheritedLookupOverride.VerifyPersisted(reloadedSchema, overrideColumn.Name,
				overrideColumn.ReferenceSchemaName);
		}
	}

	private void VerifyCreatedSchema(CreateEntitySchemaOptions options, Guid packageUId,
		string effectiveCultureName, Guid schemaUId, IReadOnlyCollection<ParsedColumn> overrideColumns) {
		// No separate runtime-availability probe after the publish. Publishing refreshes the schema manager
		// through SchemaManager.RefreshItems, which clears the changed items and re-initialises them as two
		// steps; a request that lands between them is told the schema does not exist even though it was saved
		// and published. Measured on a stand: only the schema being created is missing, for about nine seconds,
		// while every other schema keeps answering. The design-item reload below is the check that holds.
		DesignerResponse<EntityDesignSchemaDto>? designItemResponse = _entitySchemaDesignerClient.TryGetSchemaDesignItem(
			new GetSchemaDesignItemRequestDto {
				Name = options.SchemaName,
				PackageUId = packageUId,
				UseFullHierarchy = false,
				// Verification-only read (checks the reloaded schema name). Mi-2: this is a
				// schema-level culture ARRAY, not a caption cultureName; use the effective creation
				// culture rather than the host CultureInfo.CurrentCulture.
				Cultures = [effectiveCultureName]
			}, options);
		if (designItemResponse != null) {
			EntityDesignSchemaDto reloadedSchema = designItemResponse.Schema
				?? throw new InvalidOperationException(
					$"Schema '{options.SchemaName}' could not be reloaded after save.");
			VerifyReloadedSchema(options, reloadedSchema, overrideColumns);
		} else {
			// The designer service answered with an HTML error page, so the design-item reload above could not
			// verify anything. Only here is the runtime read worth its risk: it is the sole remaining check,
			// and this branch is already the degraded path.
			RuntimeEntitySchemaResponse runtimeResponse =
				_entitySchemaDesignerClient.GetRuntimeEntitySchema(schemaUId, options);
			if (!runtimeResponse.Success || runtimeResponse.Schema == null) {
				throw new InvalidOperationException(
					$"Schema '{options.SchemaName}' was saved but could not be verified: the designer service " +
					"returned an HTML response and the runtime schema is unavailable.");
			}
			string runtimeName = runtimeResponse.Schema.Name;
			if (options.IsDBView.HasValue) {
				throw new InvalidOperationException(
					$"Schema '{options.SchemaName}' was saved but the database-view flag could not be verified because the designer returned HTML.");
			}
			if (overrideColumns.Count > 0) {
				throw new InvalidOperationException(
					$"Schema '{options.SchemaName}' was saved but the inherited reference override could not be verified because the designer returned HTML.");
			}
			if (!string.Equals(runtimeName, options.SchemaName, StringComparison.OrdinalIgnoreCase)) {
				throw new InvalidOperationException(
					$"Schema '{options.SchemaName}' was created but runtime schema name '{runtimeName}' does not match.");
			}
			_logger.WriteInfo(
				$"Schema '{options.SchemaName}': designer service returned an HTML response during verification; confirmed accessible at runtime.");
		}
	}

	private void EnsureSchemaNameAvailable(CreateEntitySchemaOptions options) {
		bool nameExists = options.ExtendParent
			? _findEntitySchemaCommand.FindSchemas(new FindEntitySchemaOptions { SchemaName = options.SchemaName })
				.Any(item => string.Equals(item.PackageName, options.Package, StringComparison.OrdinalIgnoreCase))
			: !CheckUniqueSchemaName(options.SchemaName, Guid.Empty, options);
		if (nameExists) {
			throw new InvalidOperationException($"Schema '{options.SchemaName}' already exists.");
		}
	}

	#endregion

	#region Methods: Public

	public void Create(CreateEntitySchemaOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		EnsureSchemaNameAvailable(options);
		PackageInfo package = ResolvePackage(options.Package);
		List<ParsedColumn> parsedColumns = ParseColumns(options.Columns).ToList();
		DesignerResponse<EntityDesignSchemaDto> createResponse = _entitySchemaDesignerClient.CreateNewSchema(
			new CreateEntitySchemaRequestDto {
				PackageUId = package.Descriptor.UId,
				ExtendParent = options.ExtendParent
			},
			options);
		EntityDesignSchemaDto schema = createResponse.Schema ??
									   throw new InvalidOperationException("CreateNewSchema returned no schema.");
		EntitySchemaDesignerSupport.EnsurePackageAssigned(schema, package);
		if (!options.ExtendParent && !CheckUniqueSchemaName(options.SchemaName, schema.UId, options)) {
			throw new InvalidOperationException($"Schema '{options.SchemaName}' already exists.");
		}

		if (!string.IsNullOrWhiteSpace(options.ParentSchemaName)) {
			schema = AssignParentSchema(schema, options.ParentSchemaName, package.Descriptor.UId, options);
		}

		string effectiveCultureName = ResolveEffectiveCultureName(options);
		ApplySchemaMetadata(schema, options, parsedColumns, package, effectiveCultureName);
		// After the maps are normalized and before the save: the designer drops a caption in a culture the
		// environment does not have and still answers success. The effective culture is always written (the
		// scalar schema title and every column without a map are anchored to it).
		_cultureAvailabilityGuard.EnsureAvailable(
			(options.TitleLocalizations?.Keys ?? [])
				.Concat(parsedColumns.SelectMany(column => column.TitleLocalizations?.Keys ?? []))
				.Append(effectiveCultureName));
		if (options.ExtendParent) {
			_replacingLayerPermissionSwitches.Apply(schema, options);
		}
		SaveDesignItemDesignerResponse saveResponse = _entitySchemaDesignerClient.SaveSchema(schema, options);
		Guid schemaUId = saveResponse.SchemaUId != Guid.Empty ? saveResponse.SchemaUId : schema.UId;
		if (schemaUId == Guid.Empty) {
			throw new InvalidOperationException(
				$"Schema '{options.SchemaName}' was saved but schema UId is unavailable.");
		}
		_entitySchemaDesignerClient.SaveSchemaDbStructure(schemaUId, options);
		PublishSchema(options);
		VerifyCreatedSchema(options, package.Descriptor.UId, effectiveCultureName, schemaUId,
			parsedColumns.Where(column => column.IsOverride).ToList());
		_logger.WriteInfo($"Entity schema '{options.SchemaName}' created in package '{options.Package}'.");
	}

	#endregion
}
