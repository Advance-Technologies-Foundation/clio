using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Terrasoft.Core.Entities;

namespace Clio.Command.EntitySchemaDesigner;

internal interface IEntitySchemaDefaultValueSourceResolver
{
	/// <summary>
	/// Normalizes and validates a default-value configuration before it is persisted. <c>SystemValue</c> and
	/// <c>Settings</c> selectors are resolved to canonical identifiers; for a lookup <c>Const</c> default the
	/// referenced record's existence is validated when <paramref name="referenceSchemaName"/> is supplied.
	/// </summary>
	/// <param name="config">Default-value configuration to resolve.</param>
	/// <param name="dataValueType">Creatio runtime data-value-type identifier of the target column.</param>
	/// <param name="context">Human-readable context (e.g. <c>Column 'UsrColor'</c>) for error messages.</param>
	/// <param name="options">Remote command options identifying the target environment.</param>
	/// <param name="referenceSchemaName">
	/// Referenced lookup schema name for a lookup column, enabling <c>Const</c>-GUID existence validation.
	/// Null for non-lookup columns or when the reference is not yet known (validation is skipped).
	/// </param>
	/// <returns>The resolved (and validated) default-value configuration.</returns>
	EntitySchemaDefaultValueConfig Resolve(
		EntitySchemaDefaultValueConfig config,
		int dataValueType,
		string context,
		RemoteCommandOptions options,
		string? referenceSchemaName = null);
}

internal sealed class EntitySchemaDefaultValueSourceResolver : IEntitySchemaDefaultValueSourceResolver
{
	/// <summary>
	/// Creatio stores a decimal setting as <c>Float</c> and a currency setting as <c>Money</c>
	/// in <c>SysSettings.ValueTypeName</c>, whatever the precision of the column is.
	/// </summary>
	private static readonly string[] NumericSettingTypeNames = ["Float", "Money"];

	private static readonly IReadOnlyDictionary<string, Guid> SystemValueAliasMap =
		new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) {
			["AutoGuid"] = new Guid("{03FAC162-6A98-4F29-8D28-DC2F23AB48DA}"),
			["SequentialGuid"] = new Guid("{4E8109A3-DFD7-45ED-BADD-6E8663EA7994}"),
			["CurrentDateTime"] = new Guid("{D7C295D3-3146-4EE1-AC49-3A7BD0EDC45D}"),
			["CurrentDate"] = new Guid("{91BD3856-9686-4EB2-9E7C-99F1E6CA0F02}"),
			["CurrentTime"] = new Guid("{0EC58691-F653-4C6B-927E-7CD26F7F5511}"),
			["CurrentUser"] = new Guid("{B70AFA32-18C9-4E69-949E-89DDAC35CA98}"),
			["CurrentUserContact"] = new Guid("{4F367CA9-549B-4A1A-B64E-A40123F52AC0}"),
			["CurrentUserAccount"] = new Guid("{C9A1FA4A-0392-4DC0-887C-B6E3D67470B8}"),
			["CurrentUserRoles"] = new Guid("{843FA5CD-D859-4B4E-AE27-9BFE37268785}")
		};

	private readonly IRemoteEntitySchemaDesignerClient _designerClient;
	private readonly Dictionary<Guid, IReadOnlyList<SystemValueLookupValueDto>> _systemValuesCache = new();
	private readonly Dictionary<string, IReadOnlyList<SysSettingsSelectQueryRowDto>> _settingsCache =
		new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, LookupRecordExistence> _recordExistenceCache =
		new(StringComparer.OrdinalIgnoreCase);

	public EntitySchemaDefaultValueSourceResolver(IRemoteEntitySchemaDesignerClient designerClient) {
		_designerClient = designerClient;
	}

	public EntitySchemaDefaultValueConfig Resolve(
		EntitySchemaDefaultValueConfig config,
		int dataValueType,
		string context,
		RemoteCommandOptions options,
		string? referenceSchemaName = null) {
		EntitySchemaColumnDefSource source = EntitySchemaDesignerSupport.ParseDefaultValueSource(config.Source)
			?? throw new EntitySchemaDesignerException($"{context} requires default-value-config.source.");
		return source switch {
			EntitySchemaColumnDefSource.SystemValue => ResolveSystemValue(config, dataValueType, context, options),
			EntitySchemaColumnDefSource.Settings => ResolveSettings(config, dataValueType, context, options),
			EntitySchemaColumnDefSource.Const => ResolveConst(config, referenceSchemaName, context, options),
			_ => config
		};
	}

	/// <summary>
	/// Validates a lookup <c>Const</c> default: when the referenced schema is known and the value is a record
	/// GUID, the referenced record must exist, otherwise the write is rejected. Non-lookup <c>Const</c> defaults
	/// and unverifiable checks pass through unchanged. The check is point-in-time (TOCTOU): a record deleted
	/// between validation and use can still leave a dangling default.
	/// </summary>
	private EntitySchemaDefaultValueConfig ResolveConst(
		EntitySchemaDefaultValueConfig config,
		string? referenceSchemaName,
		string context,
		RemoteCommandOptions options) {
		if (string.IsNullOrWhiteSpace(referenceSchemaName)
			|| !Guid.TryParse(config.Value?.ToString(), out Guid recordId)
			|| recordId == Guid.Empty) {
			return config;
		}
		// Cache per (schema, recordId) for the resolver's lifetime (one command execution) so a multi-column
		// batch that references the same record does not re-probe the environment.
		string cacheKey = $"{referenceSchemaName!.Trim()}|{recordId:D}";
		if (!_recordExistenceCache.TryGetValue(cacheKey, out LookupRecordExistence existence)) {
			existence = _designerClient.CheckRecordExists(referenceSchemaName.Trim(), recordId, options);
			_recordExistenceCache[cacheKey] = existence;
		}
		if (existence == LookupRecordExistence.NotFound) {
			throw new EntitySchemaDesignerException(
				$"{context} default value record '{recordId:D}' was not found in referenced schema '{referenceSchemaName}'.");
		}
		return config;
	}

	private EntitySchemaDefaultValueConfig ResolveSystemValue(
		EntitySchemaDefaultValueConfig config,
		int dataValueType,
		string context,
		RemoteCommandOptions options) {
		string input = RequireInputValueSource(config, context, "SystemValue");
		Guid dataValueTypeUId = EntitySchemaDesignerSupport.GetDataValueTypeUIdForRuntimeType(dataValueType);
		IReadOnlyList<SystemValueLookupValueDto> systemValues = GetSystemValues(dataValueTypeUId, options);
		if (systemValues.Count == 0) {
			throw new EntitySchemaDesignerException(
				$"{context} has no system variables available for dataValueType '{dataValueType}'.");
		}

		Guid resolvedGuid;
		if (Guid.TryParse(input, out Guid explicitGuid)) {
			resolvedGuid = RequireSingleMatch(
				systemValues.Where(item => item.Value == explicitGuid),
				context,
				"SystemValue GUID",
				input,
				candidate => $"{candidate.Value:D} ({candidate.DisplayValue})",
				disambiguation: "Use an exact GUID returned by get-system-values.").Value;
		} else if (TryResolveSystemAlias(input, systemValues, out Guid aliasGuid)) {
			resolvedGuid = aliasGuid;
		} else {
			resolvedGuid = RequireSingleMatch(
				systemValues.Where(item => IsCaptionMatch(input, item.DisplayValue)),
				context,
				"SystemValue caption",
				input,
				candidate => $"{candidate.Value:D} ({candidate.DisplayValue})",
				disambiguation: "Use a GUID or enum alias such as CurrentDateTime.").Value;
		}

		string canonical = resolvedGuid.ToString("D", CultureInfo.InvariantCulture);
		return new EntitySchemaDefaultValueConfig {
			Source = config.Source,
			ValueSource = canonical,
			ResolvedValueSource = canonical
		};
	}

	private EntitySchemaDefaultValueConfig ResolveSettings(
		EntitySchemaDefaultValueConfig config,
		int dataValueType,
		string context,
		RemoteCommandOptions options) {
		string input = RequireInputValueSource(config, context, "Settings");
		string[] acceptedTypeNames = GetSettingsValueTypeCandidates(dataValueType);
		string acceptedTypesHint = $"Accepted setting value type: {string.Join(", ", acceptedTypeNames)}.";
		IReadOnlyList<SysSettingsSelectQueryRowDto> settings = GetSysSettings(acceptedTypeNames, options);
		if (settings.Count == 0) {
			throw new EntitySchemaDesignerException(
				$"{context} has no system settings available for dataValueType '{dataValueType}'. {acceptedTypesHint}");
		}

		SysSettingsSelectQueryRowDto resolved;
		if (Guid.TryParse(input, out Guid inputId)) {
			resolved = RequireSingleMatch(
				settings.Where(item => item.Id == inputId),
				context,
				"setting id",
				input,
				candidate => $"{candidate.Code} ({candidate.Name}, {candidate.Id:D})",
				disambiguation: $"Use an exact setting id or setting code. {acceptedTypesHint}");
		} else {
			List<SysSettingsSelectQueryRowDto> codeMatches = settings
				.Where(item => string.Equals(item.Code, input, StringComparison.OrdinalIgnoreCase))
				.ToList();
			if (codeMatches.Count == 1) {
				resolved = codeMatches[0];
			} else if (codeMatches.Count > 1) {
				string candidates = string.Join(", ", codeMatches.Select(candidate =>
					$"{candidate.Code} ({candidate.Name}, {candidate.Id:D})"));
				throw new EntitySchemaDesignerException(
					$"{context} matched multiple setting code values for '{input}': {candidates}. " +
					"Use an exact setting id.");
			} else {
				resolved = RequireSingleMatch(
					settings.Where(item => string.Equals(item.Name, input, StringComparison.OrdinalIgnoreCase)),
					context,
					"setting name",
					input,
					candidate => $"{candidate.Code} ({candidate.Name}, {candidate.Id:D})",
					disambiguation: $"Use a unique setting code or exact setting id. {acceptedTypesHint}");
			}
		}

		return new EntitySchemaDefaultValueConfig {
			Source = config.Source,
			ValueSource = resolved.Code,
			ResolvedValueSource = resolved.Code
		};
	}

	private static string RequireInputValueSource(EntitySchemaDefaultValueConfig config, string context, string source) {
		string? input = config.ValueSource?.Trim();
		if (string.IsNullOrWhiteSpace(input)) {
			throw new EntitySchemaDesignerException(
				$"{context} requires default-value-config.value-source when source is {source}.");
		}
		return input;
	}

	private IReadOnlyList<SystemValueLookupValueDto> GetSystemValues(Guid dataValueTypeUId, RemoteCommandOptions options) {
		if (_systemValuesCache.TryGetValue(dataValueTypeUId, out IReadOnlyList<SystemValueLookupValueDto>? cachedValues)) {
			return cachedValues;
		}
		IReadOnlyList<SystemValueLookupValueDto> fetchedValues = _designerClient.GetSystemValues(dataValueTypeUId, options);
		_systemValuesCache[dataValueTypeUId] = fetchedValues;
		return fetchedValues;
	}

	private IReadOnlyList<SysSettingsSelectQueryRowDto> GetSysSettings(
		IEnumerable<string> valueTypeNames, RemoteCommandOptions options) {
		List<SysSettingsSelectQueryRowDto> result = [];
		foreach (string valueTypeName in valueTypeNames) {
			if (!_settingsCache.TryGetValue(valueTypeName, out IReadOnlyList<SysSettingsSelectQueryRowDto>? cachedRows)) {
				cachedRows = _designerClient.GetSysSettingsByValueTypeName(valueTypeName, options);
				_settingsCache[valueTypeName] = cachedRows;
			}
			result.AddRange(cachedRows);
		}
		return result
			.GroupBy(item => item.Id)
			.Select(group => group.First())
			.ToList();
	}

	private static string[] GetSettingsValueTypeCandidates(int dataValueType) {
		return dataValueType switch {
			0 => ["Guid"],
			1 => ["Text"],
			4 => ["Integer"],
			5 => NumericSettingTypeNames,
			6 => NumericSettingTypeNames,
			7 => ["DateTime"],
			8 => ["Date"],
			9 => ["Time"],
			10 => ["Lookup"],
			12 => ["Boolean"],
			24 => ["SecureText"],
			27 => ["ShortText", "Text"],
			28 => ["MediumText", "Text"],
			29 => ["MaxSizeText", "Text"],
			30 => ["LongText", "Text"],
			31 => NumericSettingTypeNames,
			32 => NumericSettingTypeNames,
			33 => NumericSettingTypeNames,
			34 => NumericSettingTypeNames,
			40 => NumericSettingTypeNames,
			42 => ["Text"],
			43 => ["Text"],
			44 => ["Text"],
			45 => ["Text"],
			47 => NumericSettingTypeNames,
			48 => NumericSettingTypeNames,
			49 => NumericSettingTypeNames,
			50 => NumericSettingTypeNames,
			_ => throw new EntitySchemaDesignerException(
				$"Unsupported dataValueType '{dataValueType}' for default-value-config source Settings.")
		};
	}

	private static bool TryResolveSystemAlias(
		string input,
		IReadOnlyCollection<SystemValueLookupValueDto> systemValues,
		out Guid resolvedGuid) {
		resolvedGuid = Guid.Empty;
		if (!SystemValueAliasMap.TryGetValue(input, out Guid aliasGuid)) {
			return false;
		}
		SystemValueLookupValueDto? matched = TryResolveSingle(systemValues.Where(item => item.Value == aliasGuid));
		if (matched == null) {
			throw new EntitySchemaDesignerException(
				$"System value alias '{input}' is not available for the selected column type.");
		}
		resolvedGuid = matched.Value;
		return true;
	}

	private static bool IsCaptionMatch(string input, string caption) {
		if (string.Equals(input, caption, StringComparison.OrdinalIgnoreCase)) {
			return true;
		}
		string normalizedInput = NormalizeLookupToken(input);
		string normalizedCaption = NormalizeLookupToken(caption);
		if (normalizedInput == normalizedCaption) {
			return true;
		}
		// Handle common date-time caption variant.
		return normalizedInput == normalizedCaption.Replace("and", string.Empty);
	}

	private static string NormalizeLookupToken(string value) {
		return new string(value
			.Where(char.IsLetterOrDigit)
			.Select(char.ToLowerInvariant)
			.ToArray());
	}

	private static T RequireSingleMatch<T>(
		IEnumerable<T> matches,
		string context,
		string targetKind,
		string targetValue,
		Func<T, string> formatter,
		string disambiguation) {
		List<T> materializedMatches = matches.ToList();
		if (materializedMatches.Count == 1) {
			return materializedMatches[0];
		}
		if (materializedMatches.Count == 0) {
			throw new EntitySchemaDesignerException(
				$"{context} could not resolve {targetKind} '{targetValue}'. {disambiguation}");
		}
		string candidates = string.Join(", ", materializedMatches.Select(formatter));
		throw new EntitySchemaDesignerException(
			$"{context} matched multiple {targetKind} values for '{targetValue}': {candidates}. {disambiguation}");
	}

	private static T? TryResolveSingle<T>(IEnumerable<T> matches)
		where T : class {
		List<T> materializedMatches = matches.ToList();
		return materializedMatches.Count == 1 ? materializedMatches[0] : null;
	}
}
