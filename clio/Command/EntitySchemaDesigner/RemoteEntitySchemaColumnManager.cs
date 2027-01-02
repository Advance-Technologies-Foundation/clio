using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command.Localization;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Package;
using Terrasoft.Core.Entities;

namespace Clio.Command.EntitySchemaDesigner;

public interface IRemoteEntitySchemaColumnManager
{
	/// <summary>
	/// Applies one or more column mutations to the same remote schema and persists the result once.
	/// </summary>
	/// <param name="options">Ordered mutation list that targets the same package, schema, and environment.</param>
	void ModifyColumns(IEnumerable<ModifyEntitySchemaColumnOptions> options);

	/// <summary>
	/// Returns a structured snapshot of schema properties for the requested remote entity schema.
	/// </summary>
	/// <param name="options">Options that identify the package, schema, and remote environment.</param>
	/// <returns>Structured schema properties for MCP and CLI formatting.</returns>
	EntitySchemaPropertiesInfo GetSchemaProperties(GetEntitySchemaPropertiesOptions options);

	/// <summary>
	/// Returns a structured snapshot of column properties for the requested remote entity schema column.
	/// </summary>
	/// <param name="options">Options that identify the package, schema, column, and remote environment.</param>
	/// <returns>Structured column properties for MCP and CLI formatting.</returns>
	EntitySchemaColumnPropertiesInfo GetColumnProperties(GetEntitySchemaColumnPropertiesOptions options);

	/// <summary>
	/// Applies a single column mutation to a remote schema.
	/// </summary>
	/// <param name="options">Mutation details for the target package, schema, and column.</param>
	void ModifyColumn(ModifyEntitySchemaColumnOptions options);

	/// <summary>
	/// Sets schema-level properties (the primary-display column and the schema caption per culture) on a remote entity schema and persists
	/// the result through the shared save/publish pipeline, verifying that the change was applied.
	/// </summary>
	/// <param name="options">Options identifying the package, schema, environment, and the properties to set.</param>
	void SetSchemaProperties(SetEntitySchemaPropertiesOptions options);

	/// <summary>
	/// Prints column properties in CLI-friendly text form.
	/// </summary>
	/// <param name="options">Options that identify the package, schema, column, and remote environment.</param>
	void PrintColumnProperties(GetEntitySchemaColumnPropertiesOptions options);

	/// <summary>
	/// Prints schema properties in CLI-friendly text form.
	/// </summary>
	/// <param name="options">Options that identify the package, schema, and remote environment.</param>
	void PrintSchemaProperties(GetEntitySchemaPropertiesOptions options);
}

internal sealed class RemoteEntitySchemaColumnManager : IRemoteEntitySchemaColumnManager
{
	/// <summary>
	/// Synthetic package label reported by the merged (all-packages) schema read when no package is supplied.
	/// </summary>
	internal const string MergedSchemaPackageName = "(merged: all packages)";
	internal const string InheritedColumnSource = "inherited";

	private readonly IApplicationPackageListProvider _applicationPackageListProvider;
	private readonly IEntitySchemaDefaultValueSourceResolver _defaultValueSourceResolver;
	private readonly IRemoteEntitySchemaDesignerClient _entitySchemaDesignerClient;
	private readonly IRuntimeEntitySchemaReader _runtimeEntitySchemaReader;
	private readonly ILookupDefaultDisplayValueResolver _lookupDefaultDisplayValueResolver;
	private readonly IEntitySchemaCaptionCultureResolver _captionCultureResolver;
	private readonly ICultureAvailabilityGuard _cultureAvailabilityGuard;
	private readonly IEntitySchemaDependencyResolver _dependencyResolver;
	private readonly IEntitySchemaPublisher _entitySchemaPublisher;
	private readonly IInheritedLookupOverride _inheritedLookupOverride;
	private readonly IReplacingLayerPermissionSwitches _replacingLayerPermissionSwitches;
	private readonly IMissingReferenceSchemaExplainer _missingReferenceExplainer;
	private readonly ILogger _logger;

	public RemoteEntitySchemaColumnManager(IApplicationPackageListProvider applicationPackageListProvider,
		EntitySchemaColumnResolvers columnResolvers,
		IRemoteEntitySchemaDesignerClient entitySchemaDesignerClient,
		IRuntimeEntitySchemaReader runtimeEntitySchemaReader,
		IEntitySchemaDependencyResolver dependencyResolver,
		IEntitySchemaPublisher entitySchemaPublisher,
		ILogger logger) {
		_applicationPackageListProvider = applicationPackageListProvider;
		_defaultValueSourceResolver = columnResolvers.DefaultValueSourceResolver;
		_entitySchemaDesignerClient = entitySchemaDesignerClient;
		_runtimeEntitySchemaReader = runtimeEntitySchemaReader;
		_lookupDefaultDisplayValueResolver = columnResolvers.LookupDisplayValueResolver;
		_captionCultureResolver = columnResolvers.CaptionCultureResolver;
		_cultureAvailabilityGuard = columnResolvers.CultureAvailabilityGuard;
		_inheritedLookupOverride = columnResolvers.InheritedLookupOverride;
		_replacingLayerPermissionSwitches = columnResolvers.ReplacingLayerPermissionSwitches;
		_missingReferenceExplainer = columnResolvers.MissingReferenceExplainer;
		_dependencyResolver = dependencyResolver;
		_entitySchemaPublisher = entitySchemaPublisher;
		_logger = logger;
	}

	/// <summary>
	/// Resolves the effective caption culture for a column WRITE batch via
	/// <see cref="IEntitySchemaCaptionCultureResolver"/>: an explicit <c>--caption-culture</c> override
	/// wins; otherwise the connected user's profile culture; otherwise the <c>en-US</c> fallback.
	/// </summary>
	private string ResolveEffectiveCultureName(ModifyEntitySchemaColumnOptions options) {
		return _captionCultureResolver.ResolveEffectiveCulture(options, options.CaptionCulture);
	}

	public void ModifyColumn(ModifyEntitySchemaColumnOptions options) {
		ModifyColumns([options]);
	}

	public void ModifyColumns(IEnumerable<ModifyEntitySchemaColumnOptions> options) {
		ArgumentNullException.ThrowIfNull(options);
		List<ModifyEntitySchemaColumnOptions> operations = options.ToList();
		if (operations.Count == 0) {
			throw new EntitySchemaDesignerException("At least one column mutation is required.");
		}

		ModifyEntitySchemaColumnOptions rootOperation = operations[0];
		PackageInfo package = ResolvePackage(rootOperation.Package);
		EntityDesignSchemaDto schema = LoadSchema(rootOperation.SchemaName, package.Descriptor.UId, package.Descriptor.Name, rootOperation, DependencyDiagnosis.Report);
		EnsureBatchTargetsSingleSchema(operations, rootOperation);
		EnsureSingleInheritedRedirectPerColumn(schema, operations);
		string effectiveCultureName = ResolveEffectiveCultureName(rootOperation);
		// Captured BEFORE the mutation loop: the names this package's layer already had. The loop mutates the
		// design schema in memory and nothing is saved until below, so after the first operation the layer no
		// longer describes what the package contributes — which is the only thing that makes a runtime hit a
		// CROSS-PACKAGE collision rather than this package's own column being removed and re-added.
		CrossPackageNameContext crossPackageNames = CreateCrossPackageNameContext(schema);
		Dictionary<Guid, (string Name, int? Type)> storedColumns = [];
		foreach (EntitySchemaColumnDto column in schema.Columns ?? []) {
			storedColumns.TryAdd(column.UId, (column.Name, column.DataValueType));
		}
		foreach (ModifyEntitySchemaColumnOptions operation in operations) {
			ApplyColumnMutation(schema, package, operation, effectiveCultureName, crossPackageNames);
		}
		EnsureNoLossyTemporalChange(schema, storedColumns);
		// After the per-operation normalization (so its errors keep precedence) and before the save: the
		// designer drops a caption in a culture the environment does not have and still answers success.
		_cultureAvailabilityGuard.EnsureAvailable(GetWrittenCaptionCultures(operations, effectiveCultureName));

		EntityDesignSchemaDto reloadedSchema = SaveAndReloadSchema(
			schema, package, rootOperation, "columns were saved", ResolveODataContractImpact(operations));
		VerifyColumnMutations(reloadedSchema, operations, effectiveCultureName);
		foreach (ModifyEntitySchemaColumnOptions operation in operations) {
			_logger.WriteInfo(
				$"Column '{operation.ColumnName}' action '{operation.Action}' completed for schema '{operation.SchemaName}'.");
		}
	}

	/// <summary>
	/// Persists an in-memory design schema through the full designer pipeline and returns the reloaded schema.
	/// Gives a new replacing layer the object's runtime permission switches
	/// (<see cref="IReplacingLayerPermissionSwitches"/>), then
	/// runs <c>SaveSchema</c> → <c>SaveSchemaDbStructure</c> → publish + OData rebuild → runtime availability
	/// check, then reloads the design item so callers can verify the persisted result. Shared by the column
	/// mutation path (<see cref="ModifyColumns"/>) and the schema-property setter
	/// (<see cref="SetSchemaProperties"/>) so both write paths persist and publish identically.
	/// </summary>
	/// <param name="schema">The mutated design schema to save.</param>
	/// <param name="package">The package that owns the schema (used to reload the design item).</param>
	/// <param name="options">Remote command options identifying the target environment.</param>
	/// <param name="publishReason">Human-readable reason appended to publish progress messages.</param>
	/// <returns>The design schema reloaded after a successful save and publish.</returns>
	private EntityDesignSchemaDto SaveAndReloadSchema(EntityDesignSchemaDto schema, PackageInfo package,
		RemoteCommandOptions options, string publishReason, ODataContractImpact impact) {
		_replacingLayerPermissionSwitches.ApplyWhenNew(schema, package.Descriptor.Name, options);
		SaveDesignItemDesignerResponse saveResponse = _entitySchemaDesignerClient.SaveSchema(schema, options);
		Guid schemaUId = saveResponse.SchemaUId != Guid.Empty ? saveResponse.SchemaUId : schema.UId;
		if (schemaUId == Guid.Empty) {
			throw new EntitySchemaDesignerException(
				$"Schema '{schema.Name}' was saved but schema UId is unavailable.");
		}
		_entitySchemaDesignerClient.SaveSchemaDbStructure(schemaUId, options);
		_entitySchemaPublisher.PublishSavedChanges(options, schema.Name, publishReason, impact);
		// No separate runtime-availability probe here. Publishing refreshes the schema manager through
		// SchemaManager.RefreshItems, which clears the changed items and re-initialises them as two steps; a
		// separate request that lands between them is told the schema does not exist even though the save and
		// the publish both succeeded. Measured on a stand: only the item being changed is missing, for about
		// nine seconds, while every other schema keeps answering. A probe that can fail that way cannot prove
		// availability, and the reload below already proves the save round-trips.
		// DependencyDiagnosis.Skip, unlike the load at the top of the write. SaveSchema, SaveSchemaDbStructure
		// and the publish have all just succeeded into THIS package, so a reload that cannot see the schema is
		// the platform's own refresh window (see the note above) and cannot be a missing dependency. Running
		// the candidate lookup here would produce a message telling the caller to add a dependency for a write
		// that already persisted - the same unevidenced cause this change exists to remove, on the one path
		// where clio positively knows the cause is something else.
		return LoadSchema(schema.Name, package.Descriptor.UId, package.Descriptor.Name, options,
			DependencyDiagnosis.Skip);
	}

	public void SetSchemaProperties(SetEntitySchemaPropertiesOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (!options.HasAnyPropertyToSet) {
			throw new EntitySchemaDesignerException(SetEntitySchemaPropertiesOptions.NoPropertyToSetError);
		}
		PackageInfo package = ResolvePackage(options.Package);
		EntityDesignSchemaDto schema = LoadSchema(options.SchemaName, package.Descriptor.UId,
			package.Descriptor.Name, options, DependencyDiagnosis.Report);
		if (options.IsDBView.HasValue) {
			schema.IsDBView = options.IsDBView.Value;
		}
		if (options.UseLiveEditing.HasValue) {
			schema.UseLiveEditing = options.UseLiveEditing.Value;
		}
		string requestedColumnName = string.IsNullOrWhiteSpace(options.PrimaryDisplayColumn)
			? null
			: options.PrimaryDisplayColumn.Trim();
		if (requestedColumnName != null) {
			// Resolve by name against own then inherited columns (modern server contract: the primary-display
			// column is matched by the column's uId object, NOT a legacy flat primaryDisplayColumnUId).
			(EntitySchemaColumnDto targetColumn, _) = FindColumnForRead(schema, requestedColumnName);
			schema.PrimaryDisplayColumn = targetColumn;
		}
		string requestedColorColumnName = string.IsNullOrWhiteSpace(options.PrimaryColorColumn)
			? null
			: options.PrimaryColorColumn.Trim();
		if (requestedColorColumnName != null) {
			schema.PrimaryColorColumn = ResolveColorColumn(schema, requestedColorColumnName);
		}
		// The culture is resolved LAZILY: only a scalar --title needs a culture to anchor to, and resolving
		// it eagerly would add a profile-culture lookup (a remote call) to the pre-existing
		// primary-display-column-only invocation, which never made one.
		IReadOnlyDictionary<string, string> requestedTitles = ApplySchemaCaption(schema, options,
			() => _captionCultureResolver.ResolveEffectiveCulture(options, options.CaptionCulture));
		// Every culture the caption is written in, scalar --title included; empty (no catalog read) when only
		// non-caption properties change.
		_cultureAvailabilityGuard.EnsureAvailable(requestedTitles.Keys);

		// The primary-display column is a designer-level property; it appears nowhere in the OData contract,
		// so setting it never needs the entities assembly rebuilt.
		EntityDesignSchemaDto reloadedSchema = SaveAndReloadSchema(
			schema, package, options, "schema properties were saved", ODataContractImpact.Unchanged);
		// The server performs no validation and silently no-ops if a target version expects the legacy
		// primaryDisplayColumnUId; verify the readback so that silent no-op becomes a clear failure.
		EnsureColumnReferencePersisted(requestedColumnName, reloadedSchema.PrimaryDisplayColumn,
			"Primary-display column", "primary-display column", schema.Name);
		// Same silent no-op risk as the primary-display column: the designer accepts the payload whether or not
		// the target persists the reference, so only the readback proves the color column changed.
		EnsureColumnReferencePersisted(requestedColorColumnName, reloadedSchema.PrimaryColorColumn,
			"Color column", "color column", schema.Name);
		VerifySchemaCaption(reloadedSchema, requestedTitles, options.SchemaName);
		VerifySchemaFlagPersisted(options.IsDBView, reloadedSchema.IsDBView, "Database-view flag", schema.Name);
		VerifySchemaFlagPersisted(options.UseLiveEditing, reloadedSchema.UseLiveEditing,
			"Enable live data update", schema.Name);
		WarnWhenLiveEditingSwitchOffHasNoEffect(options.UseLiveEditing, reloadedSchema.UId, schema.Name, options);
		if (requestedColumnName != null) {
			_logger.WriteInfo(
				$"Primary-display column set to '{requestedColumnName}' for schema '{options.SchemaName}'.");
		}
		if (requestedColorColumnName != null) {
			_logger.WriteInfo(
				$"Color column set to '{reloadedSchema.PrimaryColorColumn.Name}' for schema '{options.SchemaName}'.");
		}
		// ApplySchemaCaption returns ReadOnlyDictionary.Empty, never null (Sonar S1168), so a null-coalesce
		// here was a dead branch that also allocated on every caption-less save.
		foreach (KeyValuePair<string, string> localization in requestedTitles) {
			_logger.WriteInfo(
				$"Schema caption set to '{localization.Value}' ({localization.Key}) for schema '{options.SchemaName}'.");
		}
	}

	/// <summary>
	/// Warns when a request to switch Enable live data update off persisted into the written layer while the value
	/// the runtime uses stayed on.
	/// </summary>
	/// <remarks>
	/// Only a layer that depends on the package holding <see langword="true"/> switches the flag off for the
	/// runtime; writing <see langword="false"/> in a layer outside that dependency chain persists and still
	/// changes nothing the runtime sees (reproduced on Creatio 10.2.1166 and 10.3.1314 on 2026-12-09). The claim
	/// is therefore made only from the effective value read back after the write, never from the written layer
	/// alone: an unknown effective value warns about nothing, and a failure of that read leaves the write
	/// successful.
	/// </remarks>
	private void WarnWhenLiveEditingSwitchOffHasNoEffect(bool? requested, Guid schemaUId, string schemaName,
		RemoteCommandOptions options) {
		if (requested != false
			|| ReadEffectiveUseLiveEditing(schemaUId, options, _ => true) != true) {
			return;
		}
		_logger.WriteWarning(
			$"Enable live data update was saved as false for schema '{schemaName}', but the value the runtime uses "
			+ "is still true: a package layer switches the flag off only when it depends on the package that holds "
			+ "true. Write it from a package that depends on that one, or read the effective value with "
			+ "get-entity-schema-properties without --package.");
	}

	/// <summary>
	/// Verifies that a requested schema-level flag survived the save, then reports it. The designer accepts the
	/// payload whether or not the target persists the flag, so only the readback proves the change.
	/// </summary>
	private void VerifySchemaFlagPersisted(bool? requested, bool persisted, string flagCaption, string schemaName) {
		if (!requested.HasValue) {
			return;
		}
		if (persisted != requested.Value) {
			throw new EntitySchemaDesignerException(
				$"{flagCaption} was not persisted for schema '{schemaName}'.");
		}
		_logger.WriteInfo($"{flagCaption} set to '{requested.Value}' for schema '{schemaName}'.");
	}

	/// <summary>
	/// Merges the requested schema caption into the design schema's localizable caption, leaving cultures
	/// the caller did not mention untouched. A scalar <c>--title</c> is anchored to the culture produced by
	/// <paramref name="effectiveCultureNameProvider"/>, which is invoked only in that case.
	/// </summary>
	/// <remarks>
	/// The map wins over the scalar here, but the two can no longer arrive together:
	/// <see cref="SetEntitySchemaPropertiesCommand.ValidateOptions"/> rejects that combination, so this
	/// precedence is a defensive fallback rather than a documented behaviour a caller can rely on.
	/// </remarks>
	/// <returns>The culture-to-caption map that must be verified after the save; EMPTY when no caption
	/// change was requested. Empty rather than <see langword="null"/> (Sonar S1168) - the only consumer,
	/// <see cref="VerifySchemaCaption"/>, iterates it, so an empty map already means "verify nothing".</returns>
	private static IReadOnlyDictionary<string, string> ApplySchemaCaption(EntityDesignSchemaDto schema,
		SetEntitySchemaPropertiesOptions options, Func<string> effectiveCultureNameProvider) {
		IReadOnlyDictionary<string, string> localizations =
			options.ParsedTitleLocalizations is { Count: > 0 } ? options.ParsedTitleLocalizations : null;
		if (localizations is null && !string.IsNullOrWhiteSpace(options.Title)) {
			string effectiveCulture = effectiveCultureNameProvider();
			// ENG-91044: the scalar --title is stored under the EFFECTIVE culture, exactly like the map
			// entries, so it needs the same script guard. ValidateOptions normalizes only
			// TitleLocalizations / ParsedTitleLocalizations, so without this line
			// `--title "Мова згадки"` against an en-US profile wrote Cyrillic under en-US on a published,
			// destructive write, while the equivalent `--title-localizations {"en-US":"Мова згадки"}` was
			// correctly rejected. Same guard ClientUnitSchemaCreate, PageCreateOptions, SchemaDesignerHelper
			// and the application-section commands apply to their scalar captions.
			CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(effectiveCulture, options.Title.Trim(), "title");
			localizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				[effectiveCulture] = options.Title.Trim()
			};
		}
		if (localizations is not { Count: > 0 }) {
			return ReadOnlyDictionary<string, string>.Empty;
		}
		schema.Caption ??= [];
		foreach (KeyValuePair<string, string> localization in localizations) {
			// Per-culture merge (not ReplaceLocalizableValues): renaming the English caption must not
			// silently drop the captions the schema already carries for other cultures.
			EntitySchemaDesignerSupport.SetLocalizableValue(schema.Caption, localization.Value, localization.Key);
		}
		return localizations;
	}

	/// <summary>
	/// Confirms the requested caption survived the round-trip, so an environment that silently ignores the
	/// caption fails loudly instead of reporting success on an unchanged schema.
	/// </summary>
	/// <summary>
	/// Fails when a requested schema-level column reference did not survive the save: the designer accepts the
	/// payload whether or not the target persists it, so only the readback proves the change.
	/// </summary>
	private static void EnsureColumnReferencePersisted(string requestedColumnName,
		EntitySchemaColumnDto persistedColumn, string referenceLabel, string referenceNoun, string schemaName) {
		if (requestedColumnName == null || string.Equals(persistedColumn?.Name, requestedColumnName,
			StringComparison.OrdinalIgnoreCase)) {
			return;
		}
		throw new EntitySchemaDesignerException(
			$"{referenceLabel} '{requestedColumnName}' was not persisted for schema '{schemaName}'. " +
			$"The target environment may not support setting the {referenceNoun} through this API.");
	}

	private static void VerifySchemaCaption(EntityDesignSchemaDto reloadedSchema,
		IReadOnlyDictionary<string, string> requestedTitles, string schemaName) {
		if (requestedTitles is not { Count: > 0 }) {
			return;
		}
		foreach (KeyValuePair<string, string> localization in requestedTitles) {
			// Exact culture match, NOT GetLocalizableValue: that helper falls back to en-US and then to the
			// first entry, so a server that persisted only en-US would return the en-US value for a uk-UA
			// lookup and this check would pass on the very per-culture no-op it exists to catch.
			string persisted = reloadedSchema?.Caption?
				.FirstOrDefault(value => string.Equals(
					value.CultureName, localization.Key, StringComparison.OrdinalIgnoreCase))?.Value;
			if (!string.Equals(persisted, localization.Value, StringComparison.Ordinal)) {
				throw new EntitySchemaDesignerException(
					$"Schema caption '{localization.Value}' ({localization.Key}) was not persisted for schema " +
					$"'{schemaName}'. The server returned '{persisted ?? "<none>"}'.");
			}
		}
	}

	private string ResolveProfileCulture(EnvironmentOptions options) =>
		_captionCultureResolver.ResolveEffectiveCulture(options, captionCultureOverride: null);

	public EntitySchemaColumnPropertiesInfo GetColumnProperties(GetEntitySchemaColumnPropertiesOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (string.IsNullOrWhiteSpace(options.Package)) {
			return GetMergedColumnProperties(options);
		}
		PackageInfo package = ResolvePackage(options.Package);
		EntityDesignSchemaDto schema = LoadSchema(options.SchemaName, package.Descriptor.UId, package.Descriptor.Name, options, DependencyDiagnosis.Report);
		(EntitySchemaColumnDto column, string source) = FindColumnForRead(schema, options.ColumnName);
		string cultureName = ResolveProfileCulture(options);
		EntitySchemaDefaultValueConfig? defaultValueConfig = EntitySchemaDesignerSupport.CreateDefaultValueConfig(
			column.DefValue);
		defaultValueConfig = EnrichLookupConstDefaultValue(defaultValueConfig, column, options);
		defaultValueConfig = EnrichSystemValueDefault(defaultValueConfig, column.DataValueType, options);
		return new EntitySchemaColumnPropertiesInfo(
			schema.Name,
			schema.Package?.Name ?? options.Package,
			column.Name,
			source,
			EntitySchemaDesignerSupport.GetLocalizableValue(column.Caption, cultureName),
			EntitySchemaDesignerSupport.GetLocalizableValue(column.Description, cultureName),
			EntitySchemaDesignerSupport.GetFriendlyTypeName(column.DataValueType),
			IsRequired(column.RequirementType),
			column.Indexed,
			column.IsValueCloneable,
			column.IsTrackChangesInDB,
			EntitySchemaDesignerSupport.CreateDefaultValueConfig(column.DefValue)?.Source,
			EntitySchemaDesignerSupport.GetFriendlyDefaultValue(column.DefValue),
			column.ReferenceSchema?.Name,
			column.List,
			column.CascadeConnection,
			column.DoNotControlIntegrity,
			column.MultiLineText,
			column.LocalizableText,
			column.AccentInsensitive,
			column.ValueMasked || column.Masked,
			column.FormatValidated,
			column.UseSeconds,
			defaultValueConfig,
			EntitySchemaDesignerSupport.GetFriendlyUsageType(column.UsageType));
	}

	/// <summary>
	/// Reads one column from the merged runtime schema when no package is supplied. This path deliberately uses
	/// <see cref="IRuntimeEntitySchemaReader"/> and leaves the existing package-scoped designer request untouched.
	/// </summary>
	private EntitySchemaColumnPropertiesInfo GetMergedColumnProperties(
		GetEntitySchemaColumnPropertiesOptions options) {
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			throw new EntitySchemaDesignerException("Schema name is required.");
		}
		if (string.IsNullOrWhiteSpace(options.ColumnName)) {
			throw new EntitySchemaDesignerException("Column name is required.");
		}

		RuntimeEntitySchemaResult schema = ReadMergedRuntimeSchema(options.SchemaName.Trim(),
			cultureName: ResolveProfileCulture(options), resolveCopiedTitles: false);
		RuntimeEntitySchemaColumnResult? runtimeColumn = schema.Columns.FirstOrDefault(column =>
			string.Equals(column.Name, options.ColumnName.Trim(), StringComparison.OrdinalIgnoreCase));
		if (runtimeColumn is null) {
			throw new EntitySchemaDesignerException(
				$"Column '{options.ColumnName}' was not found in merged schema '{schema.Name}'.");
		}

		EntitySchemaColumnDefValueDto? defaultValue = MapRuntimeDefaultValue(runtimeColumn.DefaultValue);
		EntitySchemaColumnDto enrichmentColumn = new() {
			Name = runtimeColumn.Name,
			DefValue = defaultValue,
			ReferenceSchema = string.IsNullOrWhiteSpace(runtimeColumn.ReferenceSchemaName)
				? null
				: new EntityDesignSchemaDto { Name = runtimeColumn.ReferenceSchemaName }
		};
		EntitySchemaDefaultValueConfig? defaultValueConfig =
			EntitySchemaDesignerSupport.CreateDefaultValueConfig(defaultValue);
		defaultValueConfig = EnrichLookupConstDefaultValue(defaultValueConfig, enrichmentColumn, options);
		defaultValueConfig = EnrichSystemValueDefault(defaultValueConfig, runtimeColumn.DataValueType, options);

		return new EntitySchemaColumnPropertiesInfo(
			schema.Name,
			MergedSchemaPackageName,
			runtimeColumn.Name,
			runtimeColumn.IsInherited ? InheritedColumnSource : "own",
			runtimeColumn.Caption,
			runtimeColumn.Description,
			EntitySchemaDesignerSupport.GetFriendlyTypeName(runtimeColumn.DataValueType),
			runtimeColumn.IsRequired,
			runtimeColumn.IsIndexed,
			runtimeColumn.IsValueCloneable,
			TrackChanges: null,
			defaultValueConfig?.Source,
			EntitySchemaDesignerSupport.GetFriendlyDefaultValue(defaultValue),
			runtimeColumn.ReferenceSchemaName,
			runtimeColumn.IsSimpleLookup,
			runtimeColumn.IsCascade,
			DoNotControlIntegrity: null,
			runtimeColumn.IsMultilineText,
			LocalizableText: null,
			runtimeColumn.IsAccentInsensitive,
			runtimeColumn.IsMasked,
			runtimeColumn.IsFormatValidated,
			runtimeColumn.UseSeconds,
			defaultValueConfig,
			EntitySchemaDesignerSupport.GetFriendlyUsageType(runtimeColumn.UsageType));
	}

	private static EntitySchemaColumnDefValueDto? MapRuntimeDefaultValue(
		RuntimeEntitySchemaDefaultValueResult? defaultValue) {
		return defaultValue is null
			? null
			: new EntitySchemaColumnDefValueDto {
				ValueSourceType = (EntitySchemaColumnDefSource)defaultValue.ValueSourceType,
				Value = defaultValue.Value,
				ValueSource = defaultValue.ValueSource,
				SequencePrefix = defaultValue.SequencePrefix,
				SequenceNumberOfChars = defaultValue.SequenceNumberOfChars
			};
	}

	/// <summary>
	/// Enriches a lookup <c>Const</c> default's GUID-only readback with the referenced record's display
	/// value (or an honest record-resolution marker). No-op for any other default source, non-lookup
	/// columns, or a missing/empty GUID. Fail-soft: returns the original config unchanged when enrichment
	/// yields nothing, so the readback never regresses versus the GUID-only behavior it augments.
	/// </summary>
	private EntitySchemaDefaultValueConfig? EnrichLookupConstDefaultValue(
		EntitySchemaDefaultValueConfig? config,
		EntitySchemaColumnDto column,
		GetEntitySchemaColumnPropertiesOptions options) {
		if (config is null
			|| column.DefValue?.ValueSourceType != EntitySchemaColumnDefSource.Const
			|| string.IsNullOrWhiteSpace(column.ReferenceSchema?.Name)
			|| !Guid.TryParse(config.Value?.ToString(), out Guid recordId)
			|| recordId == Guid.Empty) {
			return config;
		}
		LookupDefaultResolution resolution = _lookupDefaultDisplayValueResolver.Resolve(
			column.ReferenceSchema!.Name, recordId, options);
		if (resolution.DisplayValue is null && resolution.RecordResolution is null) {
			return config;
		}
		return config.WithDisplay(resolution.DisplayValue, resolution.RecordResolution);
	}

	private EntitySchemaDefaultValueConfig? EnrichSystemValueDefault(
		EntitySchemaDefaultValueConfig? config, int? dataValueType,
		GetEntitySchemaColumnPropertiesOptions options) {
		if (config?.Source != "SystemValue") {
			return config;
		}
		if (!Guid.TryParse(config.ValueSource, out Guid sourceId) || sourceId == Guid.Empty) {
			return config.WithSourceDisplay(null, "invalid-source");
		}
		// Read the actual platform type even where the write contract does not expose SystemValue defaults.
		Guid? dataValueTypeUId = dataValueType switch {
			8 => new Guid("603d4960-a1a2-45e9-b232-206a54421b01"), // Date
			9 => new Guid("04cc757b-8f06-482c-8a1a-0c0e171d2410"), // Time
			16 => new Guid("b039feb0-ee7c-4884-8aa6-d6d45d84316f"), // ImageLookup
			18 => new Guid("dafb71f9-ee9f-4e0b-a4d7-37aa15987155"), // Color
			int type when EntitySchemaDesignerSupport.RuntimeDataValueTypeUIdMap.TryGetValue(type, out Guid uId) => uId,
			_ => null
		};
		if (dataValueTypeUId is null) {
			return config.WithSourceDisplay(null, "unsupported-type");
		}
		try {
			SystemValueLookupValueDto? value = _entitySchemaDesignerClient.GetSystemValues(dataValueTypeUId.Value, options)
				.SingleOrDefault(item => item.Value == sourceId);
			if (value is null) {
				return config.WithSourceDisplay(null, "not-found-for-type");
			}
			return string.IsNullOrWhiteSpace(value.DisplayValue)
				? config.WithSourceDisplay(null, "caption-unavailable")
				: config.WithSourceDisplay(value.DisplayValue, null);
		} catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException
				or WebException or TaskCanceledException or JsonException or Newtonsoft.Json.JsonException) {
			// Catalog failures say nothing about the stored selector. Preserve the readback and do not
			// expose raw responses (which can contain environment details) through the resolution marker.
			return config.WithSourceDisplay(null, "catalog-unavailable");
		}
	}

	public void PrintColumnProperties(GetEntitySchemaColumnPropertiesOptions options) {
		EntitySchemaColumnPropertiesInfo column = GetColumnProperties(options);
		WriteInfo("Entity schema column properties");
		WriteInfo($"Schema: {column.SchemaName}");
		WriteInfo($"Package: {column.PackageName}");
		WriteInfo($"Column: {column.ColumnName}");
		WriteInfo($"Source: {column.Source}");
		WriteInfo($"Title: {FormatText(column.Title)}");
		WriteInfo($"Description: {FormatText(column.Description)}");
		WriteInfo($"Type: {column.Type}");
		WriteInfo($"Required: {FormatBoolean(column.Required)}");
		WriteInfo($"Indexed: {FormatBoolean(column.Indexed)}");
		WriteInfo($"Cloneable: {FormatBoolean(column.Cloneable)}");
		WriteInfo($"Track changes: {FormatBoolean(column.TrackChanges)}");
		WriteInfo($"Default value source: {FormatText(column.DefaultValueSource)}");
		WriteInfo($"Default value: {FormatText(column.DefaultValue)}");
		WriteInfo($"Reference schema: {FormatText(column.ReferenceSchemaName)}");
		if (column.DefaultValueConfig?.DisplayValue != null) {
			WriteInfo($"Default value display: {column.DefaultValueConfig.DisplayValue}");
		}
		if (column.DefaultValueConfig?.RecordResolution != null) {
			WriteInfo($"Default value record resolution: {column.DefaultValueConfig.RecordResolution}");
		}
		if (column.DefaultValueConfig?.SourceResolution != null) {
			WriteInfo($"Default value source resolution: {column.DefaultValueConfig.SourceResolution}");
		}
		WriteInfo($"Simple lookup: {FormatBoolean(column.SimpleLookup)}");
		WriteInfo($"Cascade: {FormatBoolean(column.Cascade)}");
		WriteInfo($"Do not control integrity: {FormatBoolean(column.DoNotControlIntegrity)}");
		WriteInfo($"Multiline text: {FormatBoolean(column.MultilineText)}");
		WriteInfo($"Localizable text: {FormatBoolean(column.LocalizableText)}");
		WriteInfo($"Accent insensitive: {FormatBoolean(column.AccentInsensitive)}");
		WriteInfo($"Masked: {FormatBoolean(column.Masked)}");
		WriteInfo($"Format validated: {FormatBoolean(column.FormatValidated)}");
		WriteInfo($"Use seconds: {FormatBoolean(column.UseSeconds)}");
		WriteInfo($"Usage type: {column.UsageType}");
	}

	public EntitySchemaPropertiesInfo GetSchemaProperties(GetEntitySchemaPropertiesOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (string.IsNullOrWhiteSpace(options.Package)) {
			return GetMergedSchemaProperties(options);
		}
		PackageInfo package = ResolvePackage(options.Package);
		EntityDesignSchemaDto schema = LoadSchema(options.SchemaName, package.Descriptor.UId, package.Descriptor.Name, options, DependencyDiagnosis.Report);
		string cultureName = options.UseProfileCulture
			? ResolveProfileCulture(options)
			: EntitySchemaDesignerSupport.GetCurrentCultureName();
		List<EntitySchemaColumnDto> ownColumns = schema.Columns?.ToList() ?? [];
		List<EntitySchemaColumnDto> inheritedColumns = schema.InheritedColumns?.ToList() ?? [];
		List<EntitySchemaPropertyColumnInfo> columns = ownColumns
			.Select(column => MapSchemaPropertyColumn(column, "own", cultureName))
			.Concat(inheritedColumns.Select(column => MapSchemaPropertyColumn(column, InheritedColumnSource, cultureName)))
			.ToList();
		(string title, string description) = options.UseProfileCulture
			? ResolveOwnTitles(schema, cultureName,
				options.RuntimeReadTimeoutMilliseconds ?? ParentTitlesReadTimeoutMilliseconds)
			: (EntitySchemaDesignerSupport.GetLocalizableValue(schema.Caption, cultureName),
				EntitySchemaDesignerSupport.GetLocalizableValue(schema.Description, cultureName));
		return new EntitySchemaPropertiesInfo(
			schema.Name,
			title,
			description,
			schema.Package?.Name ?? package.Descriptor.Name,
			schema.ParentSchema?.Name,
			schema.ExtendParent,
			schema.PrimaryColumn?.Name,
			schema.PrimaryDisplayColumn?.Name,
			ownColumns.Count,
			inheritedColumns.Count,
			schema.Indexes?.Count() ?? 0,
			schema.IsTrackChangesInDB,
			schema.IsDBView,
			schema.IsSSPAvailable,
			schema.IsVirtual,
			schema.UseRecordDeactivation,
			schema.ShowInAdvancedMode,
			schema.AdministratedByOperations,
			schema.AdministratedByColumns,
			schema.AdministratedByRecords,
			schema.UseDenyRecordRights,
			schema.UseLiveEditing,
			columns,
			schema.PrimaryColorColumn?.Name) {
			TitleLocalizations = ToCultureMap(schema.Caption)
		};
	}

	/// <summary>
	/// The package layer's title and description in <paramref name="cultureName"/>, skipping a value the site copied
	/// from the parent schema for the layer's English one; see <see cref="InheritedSchemaTitle"/>.
	/// </summary>
	// The parent read only refines the titles, so a slow site must not hold up a read that needed no runtime call.
	private const int ParentTitlesReadTimeoutMilliseconds = 10_000;

	private (string Title, string Description) ResolveOwnTitles(EntityDesignSchemaDto schema, string cultureName,
		int timeoutMilliseconds) {
		(string captionCulture, string descriptionCulture) = InheritedSchemaTitle.ResolveCultures(
			ToCultureMap(schema.Caption), ToCultureMap(schema.Description), schema.ExtendParent,
			schema.ParentSchema?.UId ?? Guid.Empty, cultureName,
			parentUId => _runtimeEntitySchemaReader.TryGetTitlesByUId(parentUId, timeoutMilliseconds));
		return (
			EntitySchemaDesignerSupport.GetLocalizableValue(schema.Caption, captionCulture),
			EntitySchemaDesignerSupport.GetLocalizableValue(schema.Description, descriptionCulture));
	}

	private static IReadOnlyDictionary<string, string> ToCultureMap(IEnumerable<LocalizableStringDto> values) =>
		InheritedSchemaTitle.ToCultureMap((values ?? [])
			.Select(value => new KeyValuePair<string, string>(value.CultureName, value.Value)));

	/// <summary>
	/// Builds the effective (merged) schema properties snapshot that unions columns from every package layer,
	/// including customizations contributed by packages other than the one that originally defines the schema.
	/// </summary>
	/// <param name="options">Options that identify the schema and remote environment. <c>Package</c> is ignored here.</param>
	/// <returns>
	/// Structured schema properties whose <c>columns</c> reflect the full runtime column set. Most schema-level
	/// metadata (title, description, extend-parent, db-view, track-changes, virtual, show-in-advanced-mode and the
	/// administration flags) and the per-column <c>indexed</c> flag are mapped from the runtime payload. A few
	/// fields are not exposed by the by-name runtime endpoint and are therefore reported as <c>null</c> in this
	/// mode so a caller can distinguish "unavailable" from a genuine value: <c>parent-schema-name</c> (only the
	/// parent UId is available), <c>indexes-count</c>, <c>ssp-available</c>, <c>use-record-deactivation</c>,
	/// <c>use-deny-record-rights</c>. Supply a package to read those authoritative schema-level values from a
	/// single package layer. <c>use-live-editing</c> is resolved by one extra full-hierarchy designer read when
	/// <see cref="GetEntitySchemaPropertiesOptions.ResolveEffectiveLiveEditing"/> is set, and is <c>null</c>
	/// otherwise or when that read cannot prove the value.
	/// Note that <c>own-column-count</c>/<c>inherited-column-count</c> and each column's <c>source</c> are derived
	/// here from runtime parent-entity-schema inheritance (the <c>IsInherited</c> flag), whereas the single-package
	/// path splits on package-layer ownership. The two splits are NOT comparable across modes.
	/// </returns>
	private EntitySchemaPropertiesInfo GetMergedSchemaProperties(GetEntitySchemaPropertiesOptions options) {
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			throw new EntitySchemaDesignerException("Schema name is required.");
		}
		RuntimeEntitySchemaResult runtimeSchema = ReadMergedRuntimeSchema(options.SchemaName.Trim(),
			options.RuntimeReadTimeoutMilliseconds, options.UseProfileCulture ? ResolveProfileCulture(options) : null);
		List<EntitySchemaPropertyColumnInfo> columns = runtimeSchema.Columns
			.Select(MapRuntimePropertyColumn)
			.ToList();
		int inheritedColumnCount = runtimeSchema.Columns.Count(column => column.IsInherited);
		int ownColumnCount = runtimeSchema.Columns.Count - inheritedColumnCount;
		string? primaryColumnName = runtimeSchema.Columns
			.FirstOrDefault(column => column.UId == runtimeSchema.PrimaryColumnUId)?.Name;
		return new EntitySchemaPropertiesInfo(
			runtimeSchema.Name,
			Title: runtimeSchema.Caption,
			Description: runtimeSchema.Description,
			PackageName: MergedSchemaPackageName,
			ParentSchemaName: null,
			ExtendParent: runtimeSchema.ExtendParent,
			PrimaryColumnName: primaryColumnName,
			PrimaryDisplayColumnName: runtimeSchema.PrimaryDisplayColumnName,
			OwnColumnCount: ownColumnCount,
			InheritedColumnCount: inheritedColumnCount,
			// The by-name runtime endpoint does not expose these fields; emit null (not a default) so a machine
			// consumer can distinguish "unavailable in merged mode" from a genuine value. Supply a package to read them.
			IndexesCount: null,
			TrackChangesInDb: runtimeSchema.IsTrackChangesInDB,
			DbView: runtimeSchema.IsDBView,
			SspAvailable: null,
			Virtual: runtimeSchema.IsVirtual,
			UseRecordDeactivation: null,
			ShowInAdvancedMode: runtimeSchema.ShowInAdvancedMode,
			AdministratedByOperations: runtimeSchema.AdministratedByOperations ?? false,
			AdministratedByColumns: runtimeSchema.AdministratedByColumns ?? false,
			AdministratedByRecords: runtimeSchema.AdministratedByRecords ?? false,
			UseDenyRecordRights: null,
			UseLiveEditing: options.ResolveEffectiveLiveEditing
				? ResolveEffectiveUseLiveEditing(runtimeSchema.UId, options)
				: null,
			Columns: columns,
			PrimaryColorColumnName: runtimeSchema.PrimaryColorColumnName);
	}

	/// <summary>
	/// Resolves the Enable live data update flag the runtime uses, from one designer read of the schema composed
	/// over the full package hierarchy.
	/// </summary>
	/// <remarks>
	/// A package layer that depends on the package holding <see langword="true"/> turns the flag off for the
	/// runtime; a layer that does not depend on it leaves the flag on whatever it writes. Reproduced on Creatio
	/// 10.2.1166 and 10.3.1314 on 2026-12-09. Neither answer is therefore final on its own, so the value is
	/// trusted only when the site confirms it composed the full hierarchy. A site with
	/// <c>Feature-AutoAddPackageDependencies</c> off answers with the requested layer alone, which can differ
	/// from the runtime value in both directions. Any failure of this extra read returns <see langword="null"/>
	/// ("unknown") so the merged read itself still succeeds; an expired session is not swallowed.
	/// </remarks>
	private bool? ResolveEffectiveUseLiveEditing(Guid schemaUId, RemoteCommandOptions options) =>
		ReadEffectiveUseLiveEditing(schemaUId, options, BestEffortReadFailure.Is);

	/// <summary>
	/// Performs the full-hierarchy read behind <see cref="ResolveEffectiveUseLiveEditing"/>, degrading to
	/// <see langword="null"/> ("unknown") for every failure <paramref name="isRecoverable"/> admits.
	/// </summary>
	/// <param name="isRecoverable">
	/// The caller's policy. A read taken before anything changed admits only the best-effort transport and parse
	/// failures, so an expired session still reaches the caller. A read taken after a write that already persisted
	/// and published admits everything: reporting that write as failed is worse than an unknown effective value.
	/// </param>
	private bool? ReadEffectiveUseLiveEditing(Guid schemaUId, RemoteCommandOptions options,
		Func<Exception, bool> isRecoverable) {
		if (schemaUId == Guid.Empty) {
			return null;
		}
		try {
			EntitySchemaLiveEditingDto? schema =
				_entitySchemaDesignerClient.TryGetFullHierarchyLiveEditing(schemaUId, options)?.Schema;
			if (schema == null) {
				return null;
			}
			return schema.IsFullHierarchyDesignSchema ? schema.UseLiveEditing : null;
		} catch (Exception exception) when (isRecoverable(exception)) {
			_logger.WriteDebug($"Effective Enable live data update could not be read: {exception.Message}");
			return null;
		}
	}

	/// <summary>
	/// Reads the runtime schema for the merged view, translating low-level reader failures into the domain
	/// <see cref="EntitySchemaDesignerException"/> so both read paths surface a uniform exception type.
	/// </summary>
	/// <remarks>
	/// The reader reaches <see cref="IApplicationClient"/> and <c>JsonSerializer</c>, so beyond the
	/// <see cref="InvalidOperationException"/> it raises for an unsuccessful/HTML response it can surface transport
	/// and parse faults (<see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/>,
	/// <see cref="JsonException"/>). The MCP <c>get-entity-schema-properties</c> tool calls this path directly
	/// without the <c>BaseTool</c> catch-all, so all realistic failure types are normalized here.
	/// </remarks>
	private RuntimeEntitySchemaResult ReadMergedRuntimeSchema(string schemaName, int? timeoutMilliseconds = null,
		string? cultureName = null, bool resolveCopiedTitles = true) {
		try {
			if (cultureName is not null) {
				return _runtimeEntitySchemaReader.GetByName(schemaName, timeoutMilliseconds ?? System.Threading.Timeout.Infinite,
					cultureName, resolveCopiedTitles);
			}
			return timeoutMilliseconds.HasValue
				? _runtimeEntitySchemaReader.GetByName(schemaName, timeoutMilliseconds.Value)
				: _runtimeEntitySchemaReader.GetByName(schemaName);
		} catch (Exception exception) when (exception is InvalidOperationException
			or HttpRequestException
			or JsonException
			or TaskCanceledException) {
			throw new EntitySchemaDesignerException(exception.Message, exception);
		}
	}

	private static EntitySchemaPropertyColumnInfo MapRuntimePropertyColumn(RuntimeEntitySchemaColumnResult column) {
		return new EntitySchemaPropertyColumnInfo(
			column.Name,
			column.UId,
			column.IsInherited ? InheritedColumnSource : "own",
			column.Caption,
			column.Description,
			EntitySchemaDesignerSupport.GetFriendlyTypeName(column.DataValueType),
			column.IsRequired,
			column.IsIndexed,
			column.ReferenceSchemaName);
	}

	public void PrintSchemaProperties(GetEntitySchemaPropertiesOptions options) {
		EntitySchemaPropertiesInfo schema = GetSchemaProperties(options);
		WriteInfo("Entity schema properties");
		WriteInfo($"Name: {schema.Name}");
		WriteInfo($"Title: {FormatText(schema.Title)}");
		WriteInfo($"Description: {FormatText(schema.Description)}");
		WriteInfo($"Package: {schema.PackageName}");
		WriteInfo($"Parent schema: {FormatText(schema.ParentSchemaName)}");
		WriteInfo($"Extend parent: {FormatBoolean(schema.ExtendParent)}");
		WriteInfo($"Primary column: {FormatText(schema.PrimaryColumnName)}");
		WriteInfo($"Primary display column: {FormatText(schema.PrimaryDisplayColumnName)}");
		WriteInfo($"Primary color column: {FormatText(schema.PrimaryColorColumnName)}");
		WriteInfo($"Own columns: {schema.OwnColumnCount}");
		WriteInfo($"Inherited columns: {schema.InheritedColumnCount}");
		WriteInfo($"Indexes: {FormatNullableCount(schema.IndexesCount)}");
		WriteInfo($"Track changes in DB: {FormatBoolean(schema.TrackChangesInDb)}");
		WriteInfo($"DB view: {FormatBoolean(schema.DbView)}");
		WriteInfo($"SSP available: {FormatBoolean(schema.SspAvailable)}");
		WriteInfo($"Virtual: {FormatBoolean(schema.Virtual)}");
		WriteInfo($"Use record deactivation: {FormatBoolean(schema.UseRecordDeactivation)}");
		WriteInfo($"Show in advanced mode: {FormatBoolean(schema.ShowInAdvancedMode)}");
		WriteInfo($"Administrated by operations: {FormatBoolean(schema.AdministratedByOperations)}");
		WriteInfo($"Administrated by columns: {FormatBoolean(schema.AdministratedByColumns)}");
		WriteInfo($"Administrated by records: {FormatBoolean(schema.AdministratedByRecords)}");
		WriteInfo($"Use deny record rights: {FormatBoolean(schema.UseDenyRecordRights)}");
		WriteInfo($"Use live editing: {FormatBoolean(schema.UseLiveEditing)}");
	}

	private void AddColumn(EntityDesignSchemaDto schema, PackageInfo package, ModifyEntitySchemaColumnOptions options,
		string effectiveCultureName, CrossPackageNameContext crossPackageNames) {
		EnsureNameIsUnique(schema, options.ColumnName, null);
		int dataValueType = ParseSupportedType(options.Type, "add");
		ValidateOptionsForType(options, dataValueType, isAdd: true);
		// AFTER the local validation on purpose: the cross-package check can cost a network read, and a bad
		// --type must not pay for one to learn it is invalid.
		EnsureNameIsFreeAcrossPackages(package, options.ColumnName, crossPackageNames);
		TitleLocalizationNormalizationResult titleNormalization =
			EntitySchemaDesignerSupport.NormalizeTitleLocalizations(
				options.TitleLocalizations,
				ResolveEffectiveTitle(options.Title, options.ColumnName),
				"title-localizations",
				effectiveCultureName);
		IReadOnlyDictionary<string, string>? descriptionLocalizations = options.DescriptionLocalizations == null
			? null
			: EntitySchemaDesignerSupport.NormalizeLocalizationMap(
				options.DescriptionLocalizations,
				"description-localizations");
		EntitySchemaColumnDto column = new() {
			UId = Guid.NewGuid(),
			Name = options.ColumnName,
			DataValueType = dataValueType,
			Caption = EntitySchemaDesignerSupport.CreateLocalizableStrings(
				titleNormalization.Localizations,
				titleNormalization.EffectiveTitle,
				effectiveCultureName),
			Description = EntitySchemaDesignerSupport.CreateLocalizableStrings(
				descriptionLocalizations,
				options.Description,
				effectiveCultureName),
			RequirementType = MapRequirementType(options.Required),
			Indexed = options.Indexed ?? false,
			IsTrackChangesInDB = options.TrackChanges ?? false,
			MultiLineText = options.MultilineText ?? false,
			LocalizableText = options.LocalizableText ?? false,
			AccentInsensitive = options.AccentInsensitive ?? false,
			Masked = options.Masked ?? false,
			ValueMasked = options.Masked ?? false,
			FormatValidated = options.FormatValidated ?? false,
			UseSeconds = options.UseSeconds ?? false,
			List = options.SimpleLookup ?? false,
			CascadeConnection = options.Cascade ?? false,
			DoNotControlIntegrity = options.DoNotControlIntegrity ?? false
		};
		// Resolve the reference schema BEFORE applying the default. A lookup Const default carries a
		// record GUID that must be validated against the referenced schema (record-existence check in
		// EntitySchemaDefaultValueSourceResolver.ResolveConst); that validation is skipped when the
		// reference schema name is unknown, so it has to be set on the column first. (Previously
		// ApplyDefaultValue ran while column.ReferenceSchema was still null, so an add of a lookup
		// column with a Const default pointing at a missing record was silently accepted.)
		if (dataValueType == EntitySchemaDesignerSupport.SupportedDataValueTypes["lookup"]) {
			ManagerItemDto referenceSchema = ResolveReferenceSchema(package, options);
			column.ReferenceSchema = CreateReferenceSchema(referenceSchema);
		} else if (EntitySchemaDesignerSupport.IsImageLookupDataValueType(dataValueType)) {
			// ImageLookup ("Image link") is the reference type required by crt.ImageInput. It always points at the
			// platform SysImage schema and is indexed, mirroring the server-side EntitySchemaDesigner behavior.
			column.ReferenceSchema = EntitySchemaDesignerSupport.CreateSysImageReferenceSchema();
			column.Indexed = true;
		}

		ApplyDefaultValue(column, options, preserveWhenUnspecified: false, options);
		column.IsValueCloneable = EntitySchemaDesignerSupport.ResolveNewColumnCloneable(options.Cloneable, column.DefValue);
		ApplyUsageType(column, options);

		List<EntitySchemaColumnDto> ownColumns = schema.Columns?.ToList() ?? [];
		ownColumns.Add(column);
		schema.Columns = ownColumns;
		if (schema.PrimaryDisplayColumn == null && column.IsTextType()) {
			schema.PrimaryDisplayColumn = column;
		}
	}

	/// <summary>
	/// Refuses the whole batch when it would save a type change that loses stored data. Compares with the types the
	/// schema was loaded with, because the batch is saved once: a detour through another type loses the same data,
	/// and a column added by this batch has none.
	/// </summary>
	private static void EnsureNoLossyTemporalChange(EntityDesignSchemaDto schema,
		IReadOnlyDictionary<Guid, (string Name, int? Type)> storedColumns) {
		foreach (EntitySchemaColumnDto column in schema.Columns ?? []) {
			if (storedColumns.TryGetValue(column.UId, out (string Name, int? Type) stored)
				&& EntitySchemaDesignerSupport.IsLossyTemporalChange(stored.Type, column.DataValueType)) {
				throw new EntitySchemaDesignerException(
					$"Column '{stored.Name}' of schema '{schema.Name}' is "
					+ $"{EntitySchemaDesignerSupport.GetFriendlyTypeName(stored.Type)} and was requested as "
					+ $"'{EntitySchemaDesignerSupport.GetFriendlyTypeName(column.DataValueType)}'. Nothing was saved: "
					+ EntitySchemaDesignerSupport.LossyTemporalChangeRefusal);
			}
		}
	}

	private void ModifyColumn(EntityDesignSchemaDto schema, PackageInfo package, ModifyEntitySchemaColumnOptions options,
		string effectiveCultureName) {
		(EntitySchemaColumnDto column, bool isInherited) = FindColumnForMutation(schema, options.ColumnName);
		if (isInherited) {
			// An inherited column is owned by the parent schema and is changed in place on its InheritedColumns
			// entry: its caption/description, and for a lookup its reference schema. Its uId, name, and type
			// stay unchanged.
			ApplyInheritedColumnOverride(schema, package, column, options, effectiveCultureName);
			return;
		}
		int effectiveDataValueType = options.Type == null
			? column.DataValueType ?? 0
			: ParseSupportedType(options.Type, "modify");
		ValidateOptionsForType(options, effectiveDataValueType, isAdd: false);
		if (!string.IsNullOrWhiteSpace(options.NewName)) {
			EnsureNameIsUnique(schema, options.NewName, column.UId);
			column.Name = options.NewName.Trim();
		}

		if (options.Type != null) {
			column.DataValueType = effectiveDataValueType;
		}

		ApplyColumnCaptionAndDescription(column, options, effectiveCultureName);
		ApplyColumnScalarOptions(column, options);

		ApplyColumnTypeConfiguration(package, column, options, effectiveDataValueType);
	}

	/// <summary>
	/// Applies an override to an inherited column, in place on the schema's <c>InheritedColumns</c> entry: the
	/// caption/description, and for a lookup the reference schema. Rejects any other property (name, type, or any
	/// flag) and a modify that changes none of the overridable properties.
	/// </summary>
	private void ApplyInheritedColumnOverride(EntityDesignSchemaDto schema, PackageInfo package,
		EntitySchemaColumnDto column, ModifyEntitySchemaColumnOptions options, string effectiveCultureName) {
		if (HasNonOverridableInheritedMutation(options)) {
			throw new EntitySchemaDesignerException(
				$"Column '{options.ColumnName}' is inherited; only its caption, description, and (for a lookup) " +
				"reference-schema-name can be overridden. Its name, type, and flags are read-only.");
		}
		bool redirectsReference = !string.IsNullOrWhiteSpace(options.ReferenceSchemaName);
		if (!redirectsReference && !HasCaptionOrDescriptionChange(options)) {
			throw new EntitySchemaDesignerException(
				$"Column '{options.ColumnName}' is inherited; provide title-localizations (or a description) to override its caption, " +
				"or reference-schema-name to redirect an inherited lookup.");
		}
		if (redirectsReference) {
			string referenceSchemaName = options.ReferenceSchemaName.Trim();
			_inheritedLookupOverride.Apply(schema, column.Name, referenceSchemaName,
				FindReferenceSchema(package.Descriptor.UId, referenceSchemaName, options), options);
		}
		ApplyColumnCaptionAndDescription(column, options, effectiveCultureName);
	}

	/// <summary>Returns whether the modify request changes the column caption and/or description.</summary>
	private static bool HasCaptionOrDescriptionChange(ModifyEntitySchemaColumnOptions options) {
		return !string.IsNullOrWhiteSpace(options.Title)
			|| options.TitleLocalizations?.Count > 0
			|| !string.IsNullOrWhiteSpace(options.Description)
			|| options.DescriptionLocalizations?.Count > 0;
	}

	/// <summary>
	/// Returns whether the modify request touches any property other than caption, description, and reference
	/// schema — the set that is read-only on an inherited column (name, type, and every scalar/flag/default option).
	/// </summary>
	private static bool HasNonOverridableInheritedMutation(ModifyEntitySchemaColumnOptions options) {
		return !string.IsNullOrWhiteSpace(options.NewName)
			|| !string.IsNullOrWhiteSpace(options.Type)
			|| options.Required.HasValue
			|| options.Indexed.HasValue
			|| options.Cloneable.HasValue
			|| options.TrackChanges.HasValue
			|| !string.IsNullOrWhiteSpace(options.DefaultValueSource)
			|| options.DefaultValue != null
			|| options.DefaultValueConfig != null
			|| options.MultilineText.HasValue
			|| options.LocalizableText.HasValue
			|| options.AccentInsensitive.HasValue
			|| options.Masked.HasValue
			|| options.FormatValidated.HasValue
			|| options.UseSeconds.HasValue
			|| options.SimpleLookup.HasValue
			|| options.Cascade.HasValue
			|| options.DoNotControlIntegrity.HasValue
			|| !string.IsNullOrWhiteSpace(options.UsageType);
	}

	/// <summary>
	/// Writes the column caption and description using the effective culture (override &gt; profile &gt; en-US).
	/// </summary>
	private static void ApplyColumnCaptionAndDescription(EntitySchemaColumnDto column,
		ModifyEntitySchemaColumnOptions options, string effectiveCultureName) {
		EntitySchemaDesignerSupport.ApplyColumnCaptionAndDescription(column, options.Title, options.TitleLocalizations,
			options.Description, options.DescriptionLocalizations, effectiveCultureName);
	}

	/// <summary>
	/// Applies the optional scalar column flags and default value left unspecified-as-unchanged.
	/// </summary>
	private void ApplyColumnScalarOptions(EntitySchemaColumnDto column, ModifyEntitySchemaColumnOptions options) {
		if (options.Required.HasValue) {
			column.RequirementType = MapRequirementType(options.Required);
		}
		if (options.Indexed.HasValue) {
			column.Indexed = options.Indexed.Value;
		}
		if (options.Cloneable.HasValue) {
			column.IsValueCloneable = options.Cloneable.Value;
		}
		if (options.TrackChanges.HasValue) {
			column.IsTrackChangesInDB = options.TrackChanges.Value;
		}
		ApplyDefaultValue(column, options, preserveWhenUnspecified: true, options);
		if (options.MultilineText.HasValue) {
			column.MultiLineText = options.MultilineText.Value;
		}
		if (options.LocalizableText.HasValue) {
			column.LocalizableText = options.LocalizableText.Value;
		}
		if (options.AccentInsensitive.HasValue) {
			column.AccentInsensitive = options.AccentInsensitive.Value;
		}
		if (options.Masked.HasValue) {
			column.Masked = options.Masked.Value;
			column.ValueMasked = options.Masked.Value;
		}
		if (options.FormatValidated.HasValue) {
			column.FormatValidated = options.FormatValidated.Value;
		}
		if (options.UseSeconds.HasValue) {
			column.UseSeconds = options.UseSeconds.Value;
		}
		ApplyUsageType(column, options);
	}

	/// <summary>
	/// Applies the optional <c>--usage-type</c> value to the column when supplied, mapping the friendly name
	/// to its backend ordinal. When omitted the column's current UsageType is left unchanged. Throws a
	/// user-friendly <see cref="EntitySchemaDesignerException"/> on an unrecognized value, before any save.
	/// </summary>
	private static void ApplyUsageType(EntitySchemaColumnDto column, ModifyEntitySchemaColumnOptions options) {
		if (string.IsNullOrWhiteSpace(options.UsageType)) {
			return;
		}
		if (!EntitySchemaDesignerSupport.TryParseUsageType(options.UsageType, out int usageType)) {
			throw new EntitySchemaDesignerException("usage-type must be one of: General, Advanced, None.");
		}
		column.UsageType = usageType;
	}

	/// <summary>
	/// Applies lookup / image-lookup reference configuration for the column based on its data value type.
	/// </summary>
	private void ApplyColumnTypeConfiguration(PackageInfo package, EntitySchemaColumnDto column,
		ModifyEntitySchemaColumnOptions options, int effectiveDataValueType) {
		bool isLookupType = effectiveDataValueType == EntitySchemaDesignerSupport.SupportedDataValueTypes["lookup"];
		bool isImageLookupType = EntitySchemaDesignerSupport.IsImageLookupDataValueType(effectiveDataValueType);
		if (isLookupType) {
			if (!string.IsNullOrWhiteSpace(options.ReferenceSchemaName)) {
				ManagerItemDto referenceSchema = ResolveReferenceSchema(package, options);
				column.ReferenceSchema = CreateReferenceSchema(referenceSchema);
			} else if (column.ReferenceSchema == null) {
				throw new EntitySchemaDesignerException(
					$"Lookup column '{options.ColumnName}' must specify --reference-schema.");
			}
			if (options.SimpleLookup.HasValue) {
				column.List = options.SimpleLookup.Value;
			}
			if (options.Cascade.HasValue) {
				column.CascadeConnection = options.Cascade.Value;
			}
			if (options.DoNotControlIntegrity.HasValue) {
				column.DoNotControlIntegrity = options.DoNotControlIntegrity.Value;
			}
		} else if (isImageLookupType) {
			// ImageLookup ("Image link") always references SysImage and is indexed; never a simple lookup.
			column.ReferenceSchema = EntitySchemaDesignerSupport.CreateSysImageReferenceSchema();
			column.Indexed = true;
			column.List = false;
			column.CascadeConnection = false;
			column.DoNotControlIntegrity = false;
		} else {
			column.ReferenceSchema = null;
			column.List = false;
			column.CascadeConnection = false;
			column.DoNotControlIntegrity = false;
		}
	}

	private void RemoveColumn(EntityDesignSchemaDto schema, string columnName) {
		(EntitySchemaColumnDto column, bool isInherited) = FindColumnForMutation(schema, columnName);
		if (isInherited) {
			throw new EntitySchemaDesignerException(
				$"Column '{columnName}' is inherited and cannot be removed.");
		}
		List<EntitySchemaColumnDto> ownColumns = schema.Columns?.ToList() ?? [];
		ownColumns.RemoveAll(item => item.UId == column.UId);
		schema.Columns = ownColumns;
		bool wasPrimaryColumn = schema.PrimaryColumn?.UId == column.UId;
		List<EntitySchemaColumnDto> remainingColumns = GetAllColumns(schema);
		schema.PrimaryColumn = ReplaceReferencedColumn(schema.PrimaryColumn, column,
			remainingColumns.FirstOrDefault(item => item.IsGuidType()), requiredReferenceName: "Primary column");
		EntitySchemaColumnDto newKey = ownColumns.Find(item => item.UId == schema.PrimaryColumn?.UId);
		if (wasPrimaryColumn && newKey != null) {
			// An ordinary column that becomes the key stops being copied, as in an object created with that key.
			newKey.IsValueCloneable = false;
		}
		schema.PrimaryDisplayColumn = ReplaceReferencedColumn(schema.PrimaryDisplayColumn, column,
			remainingColumns.FirstOrDefault(item => item.IsTextType()));
		schema.PrimaryImageColumn = ReplaceReferencedColumn(schema.PrimaryImageColumn, column, null);
		schema.PrimaryColorColumn = ReplaceReferencedColumn(schema.PrimaryColorColumn, column, null);
		schema.PrimaryOrderColumn = ReplaceReferencedColumn(schema.PrimaryOrderColumn, column, null);
		schema.HierarchyColumn = ReplaceReferencedColumn(schema.HierarchyColumn, column, null);
		schema.OwnerColumn = ReplaceReferencedColumn(schema.OwnerColumn, column, null);
		schema.MasterRecordColumn = ReplaceReferencedColumn(schema.MasterRecordColumn, column, null);
		schema.CreatedByColumn = ReplaceReferencedColumn(schema.CreatedByColumn, column, null);
		schema.CreatedOnColumn = ReplaceReferencedColumn(schema.CreatedOnColumn, column, null);
		schema.ModifiedByColumn = ReplaceReferencedColumn(schema.ModifiedByColumn, column, null);
		schema.ModifiedOnColumn = ReplaceReferencedColumn(schema.ModifiedOnColumn, column, null);
	}

	private EntitySchemaColumnDto ReplaceReferencedColumn(EntitySchemaColumnDto currentReference,
		EntitySchemaColumnDto removedColumn, EntitySchemaColumnDto fallbackColumn, string requiredReferenceName = null) {
		if (currentReference?.UId != removedColumn.UId) {
			return currentReference;
		}
		if (!string.IsNullOrWhiteSpace(requiredReferenceName) && fallbackColumn == null) {
			throw new EntitySchemaDesignerException(
				$"Cannot remove column '{removedColumn.Name}' because it is the {requiredReferenceName.ToLowerInvariant()} and no valid fallback exists.");
		}
		return fallbackColumn;
	}

	private void ValidateOptionsForType(ModifyEntitySchemaColumnOptions options, int dataValueType, bool isAdd) {
		bool isLookup = dataValueType == EntitySchemaDesignerSupport.SupportedDataValueTypes["lookup"];
		bool isImageLookup = EntitySchemaDesignerSupport.IsImageLookupDataValueType(dataValueType);
		ValidateLookupOptions(options, isLookup, isImageLookup, isAdd);
		ValidateTextOptions(options, dataValueType);
		ValidateMaskedOption(options, dataValueType);
		ValidateDateTimeOptions(options, dataValueType);
		ValidateDefaultValueOptions(options, dataValueType, options);
	}

	private static void ValidateLookupOptions(
		ModifyEntitySchemaColumnOptions options,
		bool isLookup,
		bool isImageLookup,
		bool isAdd) {
		if (isLookup) {
			if (string.IsNullOrWhiteSpace(options.ReferenceSchemaName) && isAdd) {
				throw new EntitySchemaDesignerException("Lookup columns require --reference-schema.");
			}
			return;
		}
		if (!HasLookupSpecificOptions(options)) {
			return;
		}
		if (isImageLookup) {
			throw new EntitySchemaDesignerException(
				"ImageLookup ('Image link') columns reference the SysImage schema automatically; " +
				"do not pass --reference-schema or other lookup-specific options.");
		}
		throw new EntitySchemaDesignerException(
			"Lookup-specific options can be used only when the effective column type is Lookup.");
	}

	private static bool HasLookupSpecificOptions(ModifyEntitySchemaColumnOptions options) {
		return !string.IsNullOrWhiteSpace(options.ReferenceSchemaName)
			|| options.SimpleLookup.HasValue
			|| options.Cascade.HasValue
			|| options.DoNotControlIntegrity.HasValue;
	}

	private static void ValidateTextOptions(ModifyEntitySchemaColumnOptions options, int dataValueType) {
		if (EntitySchemaDesignerSupport.IsTextLikeDataValueType(dataValueType) || !HasTextSpecificOptions(options)) {
			return;
		}
		throw new EntitySchemaDesignerException(
			"Text-specific options can be used only when the effective column type is Text.");
	}

	private static bool HasTextSpecificOptions(ModifyEntitySchemaColumnOptions options) {
		return options.MultilineText.HasValue
			|| options.LocalizableText.HasValue
			|| options.AccentInsensitive.HasValue
			|| options.FormatValidated.HasValue;
	}

	private static void ValidateMaskedOption(ModifyEntitySchemaColumnOptions options, int dataValueType) {
		if (!options.Masked.HasValue) {
			return;
		}

		bool isTextLikeType = EntitySchemaDesignerSupport.IsTextLikeDataValueType(dataValueType);
		bool isSecureTextType = dataValueType == EntitySchemaDesignerSupport.SupportedDataValueTypes["secureText"];
		if (!isTextLikeType && !isSecureTextType) {
			throw new EntitySchemaDesignerException(
				"Masked option can be used only when the effective column type is Text or SecureText.");
		}
	}

	private static void ValidateDateTimeOptions(ModifyEntitySchemaColumnOptions options, int dataValueType) {
		if (!EntitySchemaDesignerSupport.HasTimeOfDay(dataValueType) && options.UseSeconds.HasValue) {
			throw new EntitySchemaDesignerException(
				"--use-seconds can be used only when the effective column type is DateTime or Time.");
		}
	}

	private void ValidateDefaultValueOptions(
		ModifyEntitySchemaColumnOptions options,
		int dataValueType,
		RemoteCommandOptions remoteOptions) {
		if (UsesUnsupportedLegacyBinaryDefaultValue(options, dataValueType)) {
			throw new EntitySchemaDesignerException(
				$"Type '{EntitySchemaDesignerSupport.GetFriendlyTypeName(dataValueType)}' does not support --default-value or --default-value-source Const.");
		}
		EntitySchemaDefaultValueConfig? defaultValueConfig = EntitySchemaDesignerSupport.ResolveDefaultValueConfig(
			options.DefaultValueConfig,
			options.DefaultValueSource,
			options.DefaultValue,
			$"Column '{options.ColumnName}'");
		if (defaultValueConfig != null) {
			defaultValueConfig = _defaultValueSourceResolver.Resolve(
				defaultValueConfig,
				dataValueType,
				$"Column '{options.ColumnName}'",
				remoteOptions);
		}
		EntitySchemaDesignerSupport.ValidateDefaultValueConfig(defaultValueConfig, dataValueType,
			$"Column '{options.ColumnName}'");
	}

	private static bool UsesUnsupportedLegacyBinaryDefaultValue(
		ModifyEntitySchemaColumnOptions options,
		int dataValueType) {
		if (options.DefaultValueConfig != null
			|| !EntitySchemaDesignerSupport.IsBinaryLikeDataValueType(dataValueType)) {
			return false;
		}
		EntitySchemaColumnDefSource? defaultValueSource =
			EntitySchemaDesignerSupport.ParseDefaultValueSource(options.DefaultValueSource);
		return options.DefaultValue != null || defaultValueSource == EntitySchemaColumnDefSource.Const;
	}

	/// <summary>
	/// Resolves a column to mutate by name, preferring an own column and falling back to an inherited one.
	/// Returns whether the match is inherited so the caller can enforce the caption-only rule for inherited
	/// columns. Throws when the column exists on neither collection.
	/// </summary>
	private static (EntitySchemaColumnDto Column, bool IsInherited) FindColumnForMutation(
		EntityDesignSchemaDto schema, string columnName) {
		EntitySchemaColumnDto ownColumn = (schema.Columns?.ToList() ?? []).FirstOrDefault(column =>
			string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase));
		if (ownColumn != null) {
			return (ownColumn, false);
		}

		EntitySchemaColumnDto inheritedColumn = (schema.InheritedColumns?.ToList() ?? []).FirstOrDefault(column =>
			string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase));
		if (inheritedColumn != null) {
			return (inheritedColumn, true);
		}

		throw new EntitySchemaDesignerException(
			$"Column '{columnName}' was not found in schema '{schema.Name}'.");
	}

	/// <summary>
	/// Resolves the requested color column (own, then inherited) and refuses a column whose type is not
	/// <c>Color</c>. The platform colors records only from a <c>Color</c>-typed column; a text column that merely
	/// holds hex codes (out-of-the-box lookups such as <c>CaseStatus</c> and <c>ActivityCategory</c> have a text
	/// column NAMED <c>Color</c>) would be saved without complaint and color nothing.
	/// </summary>
	private EntitySchemaColumnDto ResolveColorColumn(EntityDesignSchemaDto schema, string columnName) {
		(EntitySchemaColumnDto column, _) = FindColumnForRead(schema, columnName);
		if (column.DataValueType != EntitySchemaDesignerSupport.SupportedDataValueTypes["color"]) {
			throw new EntitySchemaDesignerException(
				$"Column '{column.Name}' of schema '{schema.Name}' is of type " +
				$"'{EntitySchemaDesignerSupport.GetFriendlyTypeName(column.DataValueType)}', not 'Color'. " +
				"The color column must be of type Color; add one with modify-entity-schema-column (type Color) first.");
		}
		return column;
	}

	private (EntitySchemaColumnDto Column, string Source) FindColumnForRead(EntityDesignSchemaDto schema, string columnName) {
		EntitySchemaColumnDto ownColumn = (schema.Columns?.ToList() ?? []).FirstOrDefault(column =>
			string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase));
		if (ownColumn != null) {
			return (ownColumn, "own");
		}

		EntitySchemaColumnDto inheritedColumn = (schema.InheritedColumns?.ToList() ?? []).FirstOrDefault(column =>
			string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase));
		if (inheritedColumn != null) {
			return (inheritedColumn, InheritedColumnSource);
		}

		throw new EntitySchemaDesignerException(
			$"Column '{columnName}' was not found in schema '{schema.Name}'.");
	}

	private static EntitySchemaPropertyColumnInfo MapSchemaPropertyColumn(
		EntitySchemaColumnDto column,
		string source,
		string cultureName) {
		return new EntitySchemaPropertyColumnInfo(
			column.Name,
			column.UId,
			source,
			EntitySchemaDesignerSupport.GetLocalizableValue(column.Caption, cultureName),
			EntitySchemaDesignerSupport.GetLocalizableValue(column.Description, cultureName),
			EntitySchemaDesignerSupport.GetFriendlyTypeName(column.DataValueType),
			IsRequired(column.RequirementType),
			column.Indexed,
			column.ReferenceSchema?.Name);
	}

	private static void EnsureNameIsUnique(EntityDesignSchemaDto schema, string name, Guid? excludeUId) {
		bool hasDuplicate = GetAllColumns(schema)
			.Any(column => column.UId != excludeUId
				&& string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase));
		if (!hasDuplicate) {
			return;
		}
		throw new EntitySchemaDesignerException(EntitySchemaDesignerSupport.IsInheritedColumn(schema, name)
			? EntitySchemaDesignerSupport.BuildInheritedNameConflictMessage(schema, name)
			: $"Column '{name}' already exists in schema '{schema.Name}'.");
	}

	/// <summary>
	/// Names this package's layer already had when the batch started, plus a lazily-read view of the merged
	/// runtime schema's names. Batch-scoped: built once, before any mutation.
	/// </summary>
	/// <remarks>
	/// Two facts force this shape. The mutation loop edits the design schema IN MEMORY and saves nothing until it
	/// finishes, so after the first operation the layer no longer describes what the package contributes — a
	/// remove-then-re-add of one name would otherwise look exactly like a foreign column. And the runtime read is a
	/// network round trip that every add in the batch would otherwise repeat, for a value that cannot change
	/// mid-batch (nothing is published yet), so it is read at most once and only if an add actually asks.
	/// </remarks>
	private sealed record CrossPackageNameContext(
		HashSet<string> PristineLayerNames,
		Lazy<HashSet<string>?> RuntimeNames);

	private CrossPackageNameContext CreateCrossPackageNameContext(EntityDesignSchemaDto schema) {
		HashSet<string> pristine = new(
			GetAllColumns(schema)
				.Select(column => column.Name)
				.Where(name => !string.IsNullOrWhiteSpace(name)),
			StringComparer.OrdinalIgnoreCase);
		string schemaName = schema.Name;
		return new CrossPackageNameContext(pristine,
			new Lazy<HashSet<string>?>(() => ReadRuntimeColumnNames(schemaName)));
	}

	/// <summary>
	/// Reads the merged runtime schema's column names, or <c>null</c> when that view is not available.
	/// </summary>
	/// <remarks>
	/// <c>null</c> means "unknown", never "empty", and every caller must treat it as a reason to SKIP the check
	/// rather than to refuse: a schema with no runtime form yet cannot host a cross-layer collision, and a guard
	/// against breaking an environment must not become the thing that blocks a legitimate first add.
	/// <para>Two failure classes, deliberately reported differently. The reader signals "absent or unsuccessful" by
	/// <see cref="InvalidOperationException"/>, which for a not-yet-compiled schema is expected and silent — a
	/// warning there would print once per add on a perfectly correct batch. Transport faults are worth one warning.
	/// The allow-list and the recursive <see cref="AggregateException"/> unwrap mirror
	/// <c>EntitySchemaPublishHelper.IsExpectedODataBuildFault</c>, because Creatio's client runs via
	/// <c>Task.Result</c> and wraps transport faults — a narrower catch let a DNS or TLS failure abort the whole
	/// command instead of skipping one check.</para>
	/// </remarks>
	private HashSet<string>? ReadRuntimeColumnNames(string schemaName) {
		try {
			RuntimeEntitySchemaResult? runtimeSchema = _runtimeEntitySchemaReader.GetByName(schemaName);
			if (runtimeSchema?.Columns == null) {
				return null;
			}
			return new HashSet<string>(
				runtimeSchema.Columns
					.Select(column => column.Name)
					.Where(name => !string.IsNullOrWhiteSpace(name)),
				StringComparer.OrdinalIgnoreCase);
		} catch (Exception exception) when (IsExpectedRuntimeReadFault(exception)) {
			if (!IsSchemaNotAvailableFault(exception)) {
				_logger.WriteWarning(
					$"Could not read the merged runtime schema for '{schemaName}', so the cross-package column-name "
					+ $"check was skipped: {exception.Message}");
			}
			return null;
		}
	}

	// Mirrors EntitySchemaPublishHelper.IsExpectedODataBuildFault: an allow-list rather than a blanket catch, so a
	// genuine programming error still surfaces, with the recursive unwrap Creatio's Task.Result client requires.
	private static bool IsExpectedRuntimeReadFault(Exception exception) {
		if (exception is AggregateException aggregate) {
			ReadOnlyCollection<Exception> inner = aggregate.Flatten().InnerExceptions;
			return inner.Count > 0 && inner.All(IsExpectedRuntimeReadFault);
		}
		return exception is InvalidOperationException
			or HttpRequestException
			or WebException
			or SocketException
			or IOException
			or OperationCanceledException
			or JsonException
			or Newtonsoft.Json.JsonException
			or EntitySchemaDesignerException;
	}

	// The reader raises RuntimeEntitySchemaNotFoundException, or InvalidOperationException itself, for "no runtime
	// schema came back" — an ordinary state for a schema that has never been compiled, so it must not be announced on
	// every add of an otherwise correct batch.
	//
	// EXACT InvalidOperationException, not `is`: System.Net.WebException DERIVES from it, so an `is` test would
	// classify a DNS, TLS or connection-reset failure as "this schema has no compiled form" and swallow the one
	// warning that would have explained why the check was skipped. (Found by the transport-fault test below, which is
	// why it enumerates WebException explicitly.)
	private static bool IsSchemaNotAvailableFault(Exception exception) {
		if (exception is AggregateException aggregate) {
			ReadOnlyCollection<Exception> inner = aggregate.Flatten().InnerExceptions;
			return inner.Count > 0 && inner.All(IsSchemaNotAvailableFault);
		}
		return exception is RuntimeEntitySchemaNotFoundException
			|| exception.GetType() == typeof(InvalidOperationException);
	}

	/// <summary>
	/// Refuses a name that another PACKAGE already contributes to the same schema — the collision
	/// <see cref="EnsureNameIsUnique"/> structurally cannot see.
	/// </summary>
	/// <remarks>
	/// A base schema extended by several packages has one replacing schema per package, and the design item this
	/// command edits is fetched for ONE package with <c>UseFullHierarchy = false</c>: it carries that package's own
	/// columns plus the parent's inherited ones, and nothing from a SIBLING layer. So two packages can each add
	/// <c>UsrFoo</c> to <c>Activity</c> and both look unique at design time. The result is not a scoped failure — the
	/// duplicate member breaks code generation for that schema with a <c>ValidateException</c>, i.e. it breaks
	/// <c>Activity</c> for the WHOLE environment, including every process and page that touches it.
	/// <para>The PRISTINE layer names are what make this sound. A runtime hit on a name this package's layer already
	/// carried is this package's own column — the ordinary remove-then-re-add and rename-then-re-add batches land
	/// exactly there, and refusing them would break a supported workflow while blaming a package that is not
	/// involved. Only a runtime hit the pristine layer never had can be a foreign contribution.</para>
	/// </remarks>
	// Static: every input arrives as a parameter, deliberately. The runtime read this used to perform itself now
	// sits behind the context's Lazy, so the check reaches no instance state — and keeping it static is what makes
	// that visible at the signature rather than only by reading the body.
	private static void EnsureNameIsFreeAcrossPackages(PackageInfo package, string name,
		CrossPackageNameContext crossPackageNames) {
		if (string.IsNullOrWhiteSpace(name) || crossPackageNames.PristineLayerNames.Contains(name)) {
			return;
		}
		HashSet<string>? runtimeNames = crossPackageNames.RuntimeNames.Value;
		if (runtimeNames == null || !runtimeNames.Contains(name)) {
			return;
		}
		throw new EntitySchemaDesignerException(
			$"Column '{name}' already exists on the compiled schema but not in package "
			+ $"'{package.Descriptor.Name}', so another package contributes it. Adding a second column of that name "
			+ "would break code generation for this schema across the WHOLE environment (a duplicate member raises a "
			+ "ValidateException), not just for this package. Choose a different name — the package prefix is "
			+ "required, so prefix a distinguishing word rather than reusing this one.");
	}

	/// <summary>
	/// What <see cref="LoadSchema"/> may say about the cause when the designer cannot open the schema.
	/// </summary>
	private enum DependencyDiagnosis
	{
		/// <summary>
		/// Run the candidate lookup and report what it found. The default for every load whose outcome is
		/// genuinely unknown.
		/// </summary>
		Report,

		/// <summary>
		/// State no dependency diagnosis at all, because the caller already knows the cause is something
		/// else - the post-save verification reload, where the write into this very package has just
		/// succeeded.
		/// </summary>
		Skip
	}

	private EntityDesignSchemaDto LoadSchema(string schemaName, Guid packageUId, string packageName,
		RemoteCommandOptions options, DependencyDiagnosis diagnosis) {
		GetSchemaDesignItemRequestDto request = new() {
			Name = schemaName,
			PackageUId = packageUId,
			UseFullHierarchy = false
		};
		DesignerResponse<EntityDesignSchemaDto>? response =
			_entitySchemaDesignerClient.TryGetSchemaDesignItem(request, options);
		bool schemaUnavailable = response == null || response.Schema == null;
		EntitySchemaDependencyResolution resolution = EntitySchemaDependencyResolution.None;
		if (schemaUnavailable && diagnosis == DependencyDiagnosis.Report) {
			// Runs on the READ paths too - the lookup never writes anything. Without it the read paths
			// reported the bare transport failure and named no package at all, which is what made
			// `get-entity-schema-properties --package <app>` unactionable for the caller (issue #722).
			// The UId is passed as well as the name: the resolver reads the package's declared dependencies,
			// and the request above already resolved the package, so resolving it again by name would cost an
			// extra full installed-package round-trip on a path that is already failing.
			resolution = _dependencyResolver.Resolve(schemaName, packageUId, packageName);
		}
		if (schemaUnavailable) {
			try {
				response = _entitySchemaDesignerClient.GetSchemaDesignItem(request, options);
			} catch (NonJsonServiceResponseException nonJsonException)
				when (nonJsonException is not SessionExpiredServiceResponseException) {
				// Rethrown as the SAME type, not as EntitySchemaDesignerException: NonJsonServiceResponseException
				// carries IAuthoritativeErrorMessage, and SurfacedExceptionMessage.Resolve stops at the outermost
				// exception that carries it - so the enriched text below is what the MCP boundary surfaces, with
				// the transport failure preserved as the inner exception for diagnostics. A session-expiry response
				// is excluded by the filter: it carries no information about the schema or the package, so
				// attaching a missing-dependency diagnosis to it would be a claim with no evidence behind it.
				throw new NonJsonServiceResponseException(
					BuildSchemaUnavailableMessage(schemaName, packageName, resolution,
						SummariseTransportFailure(nonJsonException), diagnosis),
					nonJsonException) {
					LeavesOutcomeUnknown = nonJsonException.LeavesOutcomeUnknown
				};
			}
		}
		// The same enriched text on the OTHER "unavailable" shape: a well-formed envelope whose schema is null.
		// It reaches here rather than through the catch above, and reporting it bare would throw away the
		// candidate lookup that has already run.
		EntityDesignSchemaDto schema = response!.Schema
			?? throw new EntitySchemaDesignerException(
				BuildSchemaUnavailableMessage(schemaName, packageName, resolution,
					$"GetSchemaDesignItem returned no schema for '{schemaName}'.", diagnosis));
		schema.Columns = schema.Columns?.ToList() ?? [];
		schema.InheritedColumns = schema.InheritedColumns?.ToList() ?? [];
		schema.Indexes = schema.Indexes?.ToList() ?? [];
		return schema;
	}

	/// <summary>Upper bound on the transport-failure summary appended to the schema-unavailable message.</summary>
	private const int MaxTransportSummaryLength = 300;

	/// <summary>
	/// Reduces a classified transport failure to its first sentence, which carries the method and the
	/// endpoint URL.
	/// </summary>
	/// <remarks>
	/// The full text is deliberately NOT appended. It ends with "clio has not established WHY the server
	/// answered this way and states no cause" - correct for the transport layer, which has looked nothing up,
	/// but a direct contradiction of the diagnosis this method builds on top of it. The complete message
	/// stays reachable as the inner exception.
	/// </remarks>
	/// <param name="transportFailure">The classified transport failure.</param>
	/// <returns>The bounded summary to append.</returns>
	private static string SummariseTransportFailure(Exception transportFailure) {
		string message = transportFailure.Message;
		int sentenceEnd = message.IndexOf(". ", StringComparison.Ordinal);
		string summary = sentenceEnd > 0 ? message[..(sentenceEnd + 1)] : message;
		return summary.Length > MaxTransportSummaryLength
			? summary[..MaxTransportSummaryLength] + "…"
			: summary;
	}

	/// <summary>
	/// Builds the caller-facing message for a schema the designer could not open in the target package.
	/// </summary>
	/// <remarks>
	/// The missing-dependency cause is asserted ONLY when candidate packages were actually found, and it
	/// then names them. When nothing was found the message says so instead of inventing a cause - the text
	/// this replaced asserted "a stale database table left by a previously deleted package" as a second
	/// cause on every HTML response, with no check anywhere producing evidence for it (issue #722). A
	/// candidate search that did not complete is reported as such rather than as an empty result, and the
	/// post-save reload gets its own branch that asserts no cause at all.
	/// </remarks>
	/// <param name="schemaName">Entity schema that could not be opened.</param>
	/// <param name="packageName">Package the request was scoped to.</param>
	/// <param name="resolution">Candidates found for that schema, ranked, and how far the lookup got.</param>
	/// <param name="transportSummary">Bounded summary of the underlying failure, kept for diagnostics.</param>
	/// <param name="diagnosis">Whether a dependency diagnosis may be stated on this path at all.</param>
	/// <returns>The error message to surface.</returns>
	private static string BuildSchemaUnavailableMessage(string schemaName, string packageName,
		EntitySchemaDependencyResolution resolution, string transportSummary, DependencyDiagnosis diagnosis) {
		if (diagnosis == DependencyDiagnosis.Skip) {
			// The post-save verification reload. Everything the caller asked for has already persisted, so the
			// only correct report is that the write succeeded and the read-back has not caught up yet. Naming
			// a dependency here would tell the caller to fix a package whose write just worked, and an agent
			// reading a failure would repeat the mutation it has already applied.
			return $"Schema '{schemaName}' was saved and published successfully in package '{packageName}', " +
				"but the verification reload could not read it back yet. Publishing refreshes the schema " +
				"manager in two steps and the schema being changed is briefly missing while that runs - " +
				"measured at about nine seconds on a stand. Nothing needs to be added or repaired: do NOT " +
				"repeat the write and do NOT add a package dependency. Re-read the schema (for example " +
				"get-entity-schema-properties) to confirm the change, and if it is still missing after a " +
				$"minute check the Creatio server log for this endpoint. Underlying failure: {transportSummary}";
		}
		StringBuilder message = new();
		message.Append($"Schema '{schemaName}' could not be opened in package '{packageName}'. ");
		if (!resolution.LookupSucceeded) {
			// Distinct from "found nothing": the search never completed, so there is no finding of fact to
			// report. Reporting the two identically pointed the caller at a wrong schema name when the real
			// condition was that the environment had stopped answering.
			message.Append(
				"clio could not complete the lookup of the packages that contribute " +
				$"'{schemaName}', so it has NO evidence about the cause and states none. The lookup failed " +
				$"with: {resolution.LookupFailureReason}. Retry once the environment answers again, and " +
				"check the Creatio server log for the failed request. ");
		} else if (resolution.Candidates.Count == 0) {
			message.Append(
				$"clio found no other package that contributes '{schemaName}' and that '{packageName}' does " +
				"not already depend on, so it has NO evidence about the cause and states none. Confirm the " +
				"schema name and the target package with find-entity-schema and list-packages, and check the " +
				"Creatio server log for the failed request. ");
		} else {
			AppendCandidateGuidance(message, schemaName, packageName, resolution);
		}
		message.Append(
			"Do NOT write into the owning (managed) package and do NOT fall back to raw SQL/OData/DataService. " +
			$"Underlying failure: {transportSummary}");
		return message.ToString();
	}

	/// <summary>
	/// Appends the missing-dependency diagnosis and the ranked candidate list to
	/// <paramref name="message"/>.
	/// </summary>
	/// <param name="message">Message under construction.</param>
	/// <param name="schemaName">Entity schema that could not be opened.</param>
	/// <param name="packageName">Package the request was scoped to.</param>
	/// <param name="resolution">Candidates found for that schema, ranked, and how far the lookup got.</param>
	private static void AppendCandidateGuidance(StringBuilder message, string schemaName, string packageName,
		EntitySchemaDependencyResolution resolution) {
		string candidates = resolution.FormatCandidates(schemaName);
		message.Append(
			$"The usual cause is that '{packageName}' has no dependency on the package that owns the " +
			$"layer of '{schemaName}' it is trying to extend. These packages contribute '{schemaName}'");
		// Only claim the already-declared dependencies were filtered out when that read actually succeeded.
		// On a failed read the subtraction was a no-op, and the caveat has to travel in THIS text: the
		// warning that carries it goes to the log, which an MCP client never sees.
		message.Append(resolution.DependenciesKnown
			? $" and are not already dependencies of '{packageName}'"
			: string.Empty);
		message.Append(resolution.ApplicationCandidateCount > 0
			? $", installed applications first: {candidates}. "
			: $": {candidates}. ");
		if (!resolution.DependenciesKnown) {
			message.Append(
				$"clio could not read the dependencies '{packageName}' already declares, so this list is " +
				"NOT filtered - some of these may already be dependencies. Adding one that is already " +
				"declared is a no-op, so this costs nothing, but it also fixes nothing: if the package you " +
				"add was already there, the cause lies elsewhere. ");
		}
		message.Append(
			$"Add the owning one with: clio add-package-dependency --package-name {packageName} " +
			"--dependencies <PACKAGE>. ");
		// With a single candidate the "more than one can be valid" sentence contradicts the list the caller
		// is looking at, so it is only stated when the list actually holds a choice.
		message.Append(resolution.Candidates.Count > 1
			? "clio does not choose for you - more than one of these can be a valid dependency and adding " +
				"the wrong one changes the package for real; the order above is a ranking hint, not an " +
				"answer. "
			: "clio does not add it for you - adding a dependency changes the package for real, and this " +
				"failure does not prove a missing dependency is the cause. ");
	}

	private static int ParseSupportedType(string typeName, string actionName) {
		if (string.IsNullOrWhiteSpace(typeName)) {
			throw new EntitySchemaDesignerException($"--type is required for '{actionName}' action.");
		}
		if (!EntitySchemaDesignerSupport.TryResolveDataValueType(typeName, out int dataValueType)) {
			throw new EntitySchemaDesignerException(
				$"Unsupported type '{typeName}'. Supported types: {EntitySchemaDesignerSupport.GetSupportedTypesList()}.");
		}
		return dataValueType;
	}

	private ManagerItemDto ResolveReferenceSchema(PackageInfo package, ModifyEntitySchemaColumnOptions options) {
		string referenceSchemaName = options.ReferenceSchemaName.Trim();
		return FindReferenceSchema(package.Descriptor.UId, referenceSchemaName, options)
			?? throw new EntitySchemaDesignerException(_missingReferenceExplainer.Explain(
				new MissingReferenceSchema(referenceSchemaName, package.Descriptor.UId, package.Descriptor.Name,
					$"for lookup column '{options.ColumnName}'",
					$"lookup column '{options.ColumnName}' can reference only a non-virtual schema"),
				options));
	}

	private ManagerItemDto? FindReferenceSchema(Guid packageUId, string referenceSchemaName,
		RemoteCommandOptions options) {
		AvailableEntitySchemasResponse response = _entitySchemaDesignerClient.GetAvailableReferenceSchemas(
			new GetAvailableSchemasRequestDto {
				PackageUId = packageUId,
				UseFullHierarchy = false,
				AllowVirtual = false
			},
			options);
		return response.Items?.FirstOrDefault(item =>
			string.Equals(item.Name, referenceSchemaName, StringComparison.OrdinalIgnoreCase));
	}

	private static EntityDesignSchemaDto CreateReferenceSchema(ManagerItemDto referenceSchema) {
		return new EntityDesignSchemaDto {
			UId = referenceSchema.UId,
			Name = referenceSchema.Name,
			Caption = [EntitySchemaDesignerSupport.CreateLocalizableString(referenceSchema.Caption)]
		};
	}

	private PackageInfo ResolvePackage(string packageName) {
		PackageInfo package = _applicationPackageListProvider.GetPackages()
			.FirstOrDefault(item =>
				string.Equals(item.Descriptor.Name, packageName, StringComparison.OrdinalIgnoreCase));
		return package ?? throw new EntitySchemaDesignerException($"Package '{packageName}' was not found.");
	}

	private static List<EntitySchemaColumnDto> GetAllColumns(EntityDesignSchemaDto schema) {
		List<EntitySchemaColumnDto> ownColumns = schema.Columns?.ToList() ?? [];
		List<EntitySchemaColumnDto> inheritedColumns = schema.InheritedColumns?.ToList() ?? [];
		return ownColumns.Concat(inheritedColumns).ToList();
	}

	private static EntitySchemaColumnAction NormalizeAction(string action) {
		if (!Enum.TryParse(action, true, out EntitySchemaColumnAction normalizedAction)) {
			throw new EntitySchemaDesignerException(
				$"Unsupported action '{action}'. Supported actions: add, modify, remove.");
		}
		return normalizedAction;
	}

	private static int MapRequirementType(bool? required) {
		return required == true
			? (int)EntitySchemaColumnRequirementType.ApplicationLevel
			: (int)EntitySchemaColumnRequirementType.None;
	}

	private static bool IsRequired(int requirementType) {
		return requirementType != (int)EntitySchemaColumnRequirementType.None;
	}

	private void ApplyDefaultValue(
		EntitySchemaColumnDto column,
		ModifyEntitySchemaColumnOptions options,
		bool preserveWhenUnspecified,
		RemoteCommandOptions remoteOptions) {
		EntitySchemaDefaultValueConfig? defaultValueConfig = EntitySchemaDesignerSupport.ResolveDefaultValueConfig(
			options.DefaultValueConfig,
			options.DefaultValueSource,
			options.DefaultValue,
			$"Column '{options.ColumnName}'");
		if (defaultValueConfig == null) {
			if (!preserveWhenUnspecified) {
				column.DefValue = null;
			}
			return;
		}
		EntitySchemaColumnDefSource defaultValueSource = EntitySchemaDesignerSupport.ParseDefaultValueSource(
			defaultValueConfig.Source)
			?? throw new EntitySchemaDesignerException(
				$"Column '{options.ColumnName}' requires default-value-config.source.");
		if (defaultValueSource == EntitySchemaColumnDefSource.None) {
			column.DefValue = new EntitySchemaColumnDefValueDto { ValueSourceType = EntitySchemaColumnDefSource.None };
			return;
		}
		defaultValueConfig = _defaultValueSourceResolver.Resolve(
			defaultValueConfig,
			column.DataValueType ?? 0,
			$"Column '{options.ColumnName}'",
			remoteOptions,
			column.ReferenceSchema?.Name);
		column.DefValue = EntitySchemaDesignerSupport.CreateDefaultValueDto(defaultValueConfig,
			$"Column '{options.ColumnName}'");
	}

	private void ApplyColumnMutation(EntityDesignSchemaDto schema, PackageInfo package,
		ModifyEntitySchemaColumnOptions options, string effectiveCultureName,
		CrossPackageNameContext crossPackageNames) {
		EntitySchemaColumnAction action = NormalizeAction(options.Action);
		switch (action) {
			case EntitySchemaColumnAction.Add:
				AddColumn(schema, package, options, effectiveCultureName, crossPackageNames);
				return;
			case EntitySchemaColumnAction.Modify:
				ModifyColumn(schema, package, options, effectiveCultureName);
				return;
			case EntitySchemaColumnAction.Remove:
				RemoveColumn(schema, options.ColumnName);
				return;
			default:
				throw new EntitySchemaDesignerException($"Unsupported action '{options.Action}'.");
		}
	}

	/// <summary>
	/// Decides whether a batch of column mutations changes the published OData contract, and therefore
	/// whether the OData entities assembly has to be rebuilt after the publish.
	/// </summary>
	/// <remarks>
	/// Adding or removing a column changes the property list; renaming one changes the property name;
	/// changing a column's type changes its EDM type; changing its reference schema changes a navigation
	/// property. Everything else a modify can touch -
	/// caption, description, default value, mask, usage type, required - is absent from the contract, verified
	/// against a live stand by publishing those mutations with the rebuild suppressed and diffing the
	/// <c>$metadata</c> document, which came back byte-for-byte identical. A type or reference supplied with
	/// the same value it already had still counts as changed: re-reading the column to prove the value is
	/// unchanged would cost a request to save a rebuild that is already the rare case.
	/// </remarks>
	private static ODataContractImpact ResolveODataContractImpact(
		IEnumerable<ModifyEntitySchemaColumnOptions> operations) {
		bool changesContract = operations.Any(operation => {
			EntitySchemaColumnAction action = NormalizeAction(operation.Action);
			return action switch {
				EntitySchemaColumnAction.Add => true,
				EntitySchemaColumnAction.Remove => true,
				_ => !string.IsNullOrWhiteSpace(operation.NewName)
					|| !string.IsNullOrWhiteSpace(operation.Type)
					|| !string.IsNullOrWhiteSpace(operation.ReferenceSchemaName)
			};
		});
		return changesContract ? ODataContractImpact.Changed : ODataContractImpact.Unchanged;
	}

	private static void EnsureBatchTargetsSingleSchema(
		IEnumerable<ModifyEntitySchemaColumnOptions> operations,
		ModifyEntitySchemaColumnOptions rootOperation) {
		bool hasDifferentTarget = operations.Any(operation =>
			!string.Equals(operation.Package, rootOperation.Package, StringComparison.OrdinalIgnoreCase)
			|| !string.Equals(operation.SchemaName, rootOperation.SchemaName, StringComparison.OrdinalIgnoreCase)
			|| !string.Equals(operation.Environment, rootOperation.Environment, StringComparison.Ordinal)
			|| !string.Equals(operation.Uri, rootOperation.Uri, StringComparison.Ordinal)
			|| !string.Equals(operation.Login, rootOperation.Login, StringComparison.Ordinal)
			|| !string.Equals(operation.Password, rootOperation.Password, StringComparison.Ordinal)
			|| !string.Equals(operation.ClientId, rootOperation.ClientId, StringComparison.Ordinal)
			|| !string.Equals(operation.ClientSecret, rootOperation.ClientSecret, StringComparison.Ordinal)
			|| !string.Equals(operation.AuthAppUri, rootOperation.AuthAppUri, StringComparison.Ordinal));
		if (hasDifferentTarget) {
			throw new EntitySchemaDesignerException(
				"All batch column mutations must target the same package, schema, and environment.");
		}
	}

	private static void EnsureSingleInheritedRedirectPerColumn(
		EntityDesignSchemaDto schema,
		IEnumerable<ModifyEntitySchemaColumnOptions> operations) {
		string? repeatedColumnName = EntitySchemaDesignerSupport.FindRepeatedColumnName(operations
			.Where(operation => string.Equals(operation.Action?.Trim(), "modify", StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(operation.ReferenceSchemaName)
				&& !string.IsNullOrWhiteSpace(operation.ColumnName))
			.Select(operation => operation.ColumnName.Trim())
			.Where(columnName => EntitySchemaDesignerSupport.IsInheritedColumn(schema, columnName)
				&& EntitySchemaDesignerSupport.FindOwnColumn(schema, columnName) == null));
		if (repeatedColumnName != null) {
			throw new EntitySchemaDesignerException(
				$"Inherited column '{repeatedColumnName}' is redirected more than once in one request; send one " +
				"reference-schema-name per inherited column.");
		}
	}

	private void VerifyColumnMutations(
		EntityDesignSchemaDto reloadedSchema,
		IEnumerable<ModifyEntitySchemaColumnOptions> operations,
		string effectiveCultureName) {
		HashSet<string> ownColumnNames = (reloadedSchema.Columns?.ToList() ?? [])
			.Select(column => column.Name)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		List<EntitySchemaColumnDto> inheritedColumns = reloadedSchema.InheritedColumns?.ToList() ?? [];

		// Expected OWN-column presence, accounting for renames (old name absent, new name present). An
		// inherited-column caption, description or reference override stays in InheritedColumns (never in
		// Columns), so it is verified via VerifyInheritedColumnOverride and excluded from the own-column presence
		// check to avoid a false "could not be reloaded" failure.
		Dictionary<string, bool> expectedColumnPresence = new(StringComparer.OrdinalIgnoreCase);
		foreach (ModifyEntitySchemaColumnOptions operation in operations) {
			EntitySchemaColumnAction action = NormalizeAction(operation.Action);
			string columnName = operation.ColumnName.Trim();

			if (action == EntitySchemaColumnAction.Modify && string.IsNullOrWhiteSpace(operation.NewName)
				&& !ownColumnNames.Contains(columnName)) {
				EntitySchemaColumnDto inheritedMatch = inheritedColumns.FirstOrDefault(column =>
					string.Equals(column.Name, columnName, StringComparison.OrdinalIgnoreCase));
				if (inheritedMatch != null) {
					VerifyInheritedColumnOverride(reloadedSchema, inheritedMatch, operation, effectiveCultureName);
					continue;
				}
			}

			if (action == EntitySchemaColumnAction.Modify && !string.IsNullOrWhiteSpace(operation.NewName)) {
				expectedColumnPresence[columnName] = false;
				expectedColumnPresence[operation.NewName.Trim()] = true;
				continue;
			}

			expectedColumnPresence[columnName] = action != EntitySchemaColumnAction.Remove;
		}

		foreach ((string columnName, bool shouldExist) in expectedColumnPresence) {
			bool columnExists = ownColumnNames.Contains(columnName);
			if (shouldExist && !columnExists) {
				throw new EntitySchemaDesignerException(
					$"Column '{columnName}' could not be reloaded after save.");
			}
			if (!shouldExist && columnExists) {
				throw new EntitySchemaDesignerException(
					$"Column '{columnName}' is still present after save.");
			}
		}
	}

	/// <summary>
	/// Asserts that the caption and reference changes requested on an inherited column are persisted on the
	/// reloaded schema.
	/// </summary>
	private void VerifyInheritedColumnOverride(
		EntityDesignSchemaDto reloadedSchema,
		EntitySchemaColumnDto inheritedColumn,
		ModifyEntitySchemaColumnOptions operation,
		string effectiveCultureName) {
		VerifyInheritedCaptionOverride(inheritedColumn, operation, effectiveCultureName);
		if (!string.IsNullOrWhiteSpace(operation.ReferenceSchemaName)) {
			_inheritedLookupOverride.VerifyPersisted(reloadedSchema, inheritedColumn.Name,
				operation.ReferenceSchemaName.Trim());
		}
	}

	/// <summary>
	/// Asserts that a caption override requested on an inherited column is reflected on the reloaded column in
	/// the effective culture (en-US fallback). A description-only override supplies no expected caption and is
	/// verified by existence alone.
	/// </summary>
	private static void VerifyInheritedCaptionOverride(
		EntitySchemaColumnDto reloadedColumn,
		ModifyEntitySchemaColumnOptions options,
		string effectiveCultureName) {
		string expectedCaption = ResolveExpectedCaption(options, effectiveCultureName);
		if (expectedCaption == null) {
			return;
		}
		// A stored entry of the written culture is compared even when blank: falling back to en-US would hide a
		// caption that was not saved.
		LocalizableStringDto writtenEntry = EntitySchemaDesignerSupport.FindCulture(reloadedColumn.Caption, effectiveCultureName);
		string actualCaption = writtenEntry is not null
			? writtenEntry.Value
			: EntitySchemaDesignerSupport.GetLocalizableValue(reloadedColumn.Caption, effectiveCultureName);
		if (!string.Equals(actualCaption, expectedCaption, StringComparison.Ordinal)) {
			throw new EntitySchemaDesignerException(
				$"Caption override for inherited column '{options.ColumnName}' was not persisted " +
				$"(expected '{expectedCaption}', got '{actualCaption ?? "<none>"}').");
		}
	}

	/// <summary>
	/// Resolves the caption value a modify request is expected to write in the effective culture: the
	/// effective-culture entry of <c>title-localizations</c> (en-US fallback, then first non-empty), else the
	/// scalar title. Returns <see langword="null"/> when the request changes no caption.
	/// </summary>
	private static string ResolveExpectedCaption(
		ModifyEntitySchemaColumnOptions options,
		string effectiveCultureName) {
		if (options.TitleLocalizations is { Count: > 0 } localizations) {
			// Match culture keys case-insensitively so the expected caption resolves the same way
			// GetLocalizableValue reads the actual caption back (which uses OrdinalIgnoreCase).
			return FindCultureValue(localizations, effectiveCultureName)
				?? FindCultureValue(localizations, EntitySchemaDesignerSupport.DefaultCultureName)
				?? localizations.Values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
		}
		return string.IsNullOrWhiteSpace(options.Title) ? null : options.Title.Trim();
	}

	private static string FindCultureValue(IReadOnlyDictionary<string, string> localizations, string cultureName) {
		return localizations
			.Where(localization => string.Equals(localization.Key, cultureName, StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(localization.Value))
			.Select(localization => localization.Value.Trim())
			.FirstOrDefault();
	}

	private static string FormatBoolean(bool value) {
		return value ? "true" : "false";
	}

	private static string FormatBoolean(bool? value) {
		return value.HasValue ? FormatBoolean(value.Value) : "<unknown>";
	}

	private static string FormatNullableCount(int? value) {
		return value.HasValue ? value.Value.ToString() : "<unknown>";
	}

	private static string FormatText(string? value) {
		return string.IsNullOrWhiteSpace(value) ? "<none>" : value;
	}

	/// <summary>
	/// Lists the cultures a column batch stores caption/description values under: every key of the
	/// localization maps, plus the effective culture wherever a scalar value is anchored to it (an added
	/// column always gets a caption, defaulting to its name; a modify with a scalar title or description).
	/// </summary>
	private static IEnumerable<string> GetWrittenCaptionCultures(
		IEnumerable<ModifyEntitySchemaColumnOptions> operations, string effectiveCultureName) {
		HashSet<string> cultures = new(StringComparer.OrdinalIgnoreCase);
		foreach (ModifyEntitySchemaColumnOptions operation in operations) {
			EntitySchemaColumnAction action = NormalizeAction(operation.Action);
			if (action == EntitySchemaColumnAction.Remove) {
				continue;
			}
			cultures.UnionWith(operation.TitleLocalizations?.Keys ?? []);
			cultures.UnionWith(operation.DescriptionLocalizations?.Keys ?? []);
			bool anchorsScalarTitle = operation.TitleLocalizations is null
				&& (action == EntitySchemaColumnAction.Add || !string.IsNullOrWhiteSpace(operation.Title));
			bool anchorsScalarDescription = operation.DescriptionLocalizations is null
				&& !string.IsNullOrWhiteSpace(operation.Description);
			if (anchorsScalarTitle || anchorsScalarDescription) {
				cultures.Add(effectiveCultureName);
			}
		}
		return cultures;
	}

	private static string ResolveEffectiveTitle(string? title, string columnName) {
		return string.IsNullOrWhiteSpace(title) ? columnName : title.Trim();
	}

	private void WriteInfo(string message) {
		_logger.WriteInfo(message);
	}
}

/// <summary>
/// Groups the services that resolve the metadata <see cref="RemoteEntitySchemaColumnManager"/> writes.
/// </summary>
internal sealed record EntitySchemaColumnResolvers(
	IEntitySchemaDefaultValueSourceResolver DefaultValueSourceResolver,
	ILookupDefaultDisplayValueResolver LookupDisplayValueResolver,
	IEntitySchemaCaptionCultureResolver CaptionCultureResolver,
	ICultureAvailabilityGuard CultureAvailabilityGuard,
	IInheritedLookupOverride InheritedLookupOverride,
	IReplacingLayerPermissionSwitches ReplacingLayerPermissionSwitches,
	IMissingReferenceSchemaExplainer MissingReferenceExplainer);

internal enum EntitySchemaColumnAction
{
	Add,
	Modify,
	Remove
}
