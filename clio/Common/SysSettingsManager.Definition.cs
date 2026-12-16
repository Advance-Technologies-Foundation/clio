using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ATF.Repository;
using Clio.Package;
using CreatioModel;

namespace Clio.Common;

public partial class SysSettingsManager
{

	private const string DefinitionOperationLabel = "updating sys-setting definition";
	private const string SysSettingsSchemaName = "SysSettings";
	private const string BindingPackageAlias = "PackageName";
	private const string BindingMaintainerAlias = "PackageMaintainer";
	private const string BindingInstallTypeAlias = "PackageInstallType";

	/// <summary>
	/// The <c>Code</c> column UId a <c>SysSettings</c> binding carries its code under. Two values are seen: the
	/// first in the bindings on the stands that were measured, the second in the Creatio Core schema.
	/// </summary>
	private static readonly string[] CodeColumnUIds = [
		"13aad544-ec30-4e76-a373-f0cff3202e24",
		"1D97DA59-626D-4908-94B3-473B3EA1E3C6"
	];

	/// <inheritdoc />
	public SysSettingDefinitionSnapshot GetSysSettingDefinition(string code) {
		SysSettings setting = GetSysSettingByCodeWithValues(code);
		return setting is null
			? null
			: ToDefinitionSnapshot(setting, (setting.SysSettingsValues ?? [])
				.Select(row => new SysSettingValueRowSnapshot(row.Id, row.SysAdminUnitId, row.IsDef, row.TextValue,
					row.IntegerValue, row.FloatValue, row.BooleanValue, row.DateTimeValue, row.GuidValue, row.ModifiedOn))
				.ToArray());
	}

	/// <inheritdoc />
	public SysSettingDefinitionSnapshot GetSysSettingDefinitionWithoutValueRows(string code) {
		SysSettings setting = GetSysSettingByCode(code);
		return setting is null ? null : ToDefinitionSnapshot(setting, []);
	}

	private SysSettingDefinitionSnapshot ToDefinitionSnapshot(SysSettings setting,
		IReadOnlyList<SysSettingValueRowSnapshot> rows) {
		string referenceSchemaName = setting.ReferenceSchemaUIdId == Guid.Empty
			? null
			: GetSysSchemaNameByUid(setting.ReferenceSchemaUIdId);
		return new SysSettingDefinitionSnapshot(setting.Id, setting.Code, setting.Name ?? string.Empty,
			setting.Description ?? string.Empty, setting.ValueTypeName, setting.ReferenceSchemaUIdId,
			referenceSchemaName, setting.IsCacheable, setting.IsPersonal, setting.IsSSPAvailable, rows);
	}

	/// <inheritdoc />
	public IReadOnlyList<string> FindOtherCodesWithName(string name, Guid exceptId) {
		if (string.IsNullOrWhiteSpace(name)) {
			return [];
		}
		return AppDataContextFactory.GetAppDataContext(_dataProvider)
			.Models<SysSettings>()
			.ToList()
			.Where(setting => setting.Id != exceptId
				&& string.Equals(setting.Name, name, StringComparison.OrdinalIgnoreCase))
			.Select(setting => setting.Code)
			.Where(code => !string.IsNullOrWhiteSpace(code))
			.OrderBy(code => code, StringComparer.Ordinal)
			.ToArray();
	}

	/// <inheritdoc />
	public UpdateSysSettingDefinitionResponse UpdateSysSettingDefinition(SysSettingDefinitionWrite definition) {
		ArgumentNullException.ThrowIfNull(definition);
		UpdateSysSettingDefinitionRequest request = new(definition.Id, definition.Name, definition.Code,
			definition.Description ?? string.Empty, definition.ValueTypeName,
			definition.ReferenceSchemaUId == Guid.Empty ? null : definition.ReferenceSchemaUId,
			definition.IsPersonal, definition.IsCacheable, definition.IsSSPAvailable);
		string url = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.UpdateSysSettingDefinition);
		string body = JsonSerializer.Serialize(request, _jsonSerializerOptions);
		string response = ExecuteWriteRequest(url, body, DefinitionOperationLabel);
		return DeserializeWriteResponse<UpdateSysSettingDefinitionResponse>(response, DefinitionOperationLabel);
	}

	/// <inheritdoc />
	public IReadOnlyList<SysSettingDefinitionBinding> FindDefinitionBindings(Guid id, string code) {
		BindingRowsResponse response = SelectQueryHelper.ExecuteSelectQuery<BindingRowsResponse>(_creatioClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery("SysPackageSchemaData",
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", BindingPackageAlias),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Maintainer", BindingMaintainerAlias),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.InstallType", BindingInstallTypeAlias),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Data", "Data")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("SysSchema.Name", SysSettingsSchemaName,
						SelectQueryHelper.TextDataValueType)
				]));
		return (response?.Rows ?? [])
			.Select(row => (Row: row, Ships: BindingDataShipsDefinition(ReadCell(row, "Data"), id, code)))
			.Where(match => match.Ships != false)
			.Select(match => new SysSettingDefinitionBinding(ReadCell(match.Row, BindingPackageAlias),
				ReadCell(match.Row, "Name"), ReadCell(match.Row, BindingMaintainerAlias),
				int.TryParse(ReadCell(match.Row, BindingInstallTypeAlias), out int installType) ? installType : null,
				match.Ships is null))
			.Where(binding => !string.IsNullOrWhiteSpace(binding.PackageName)
				&& !string.IsNullOrWhiteSpace(binding.BindingName))
			.Distinct()
			.OrderBy(binding => binding.PackageName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(binding => binding.BindingName, StringComparer.OrdinalIgnoreCase)
			.ToArray();
	}

	/// <summary>
	/// Whether the bound data of a <c>SysSettings</c> binding has a row whose <c>Id</c> cell is
	/// <paramref name="id"/> or whose <c>Code</c> cell is <paramref name="code"/>, ignoring case as the
	/// platform's install does on MSSQL.
	/// </summary>
	/// <returns>Whether a row matches; <see langword="null"/> when the data cannot be parsed.</returns>
	internal static bool? BindingDataShipsDefinition(string data, Guid id, string code) =>
		PackageBindingData.AnyRow(data, cells => cells.Any(cell =>
			PackageBindingData.IsIdCell(cell, id)
			|| CodeColumnUIds.Any(columnUId => PackageBindingData.IsCell(cell, columnUId,
				value => string.Equals(value, code, StringComparison.OrdinalIgnoreCase)))));

	private static string ReadCell(Dictionary<string, JsonElement> row, string key) {
		if (!row.TryGetValue(key, out JsonElement value) || value.ValueKind == JsonValueKind.Null) {
			return null;
		}
		if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("value", out JsonElement inner)) {
			return inner.ValueKind == JsonValueKind.Null ? null : inner.ToString();
		}
		return value.ToString();
	}

	/// <summary>
	/// The body of <c>UpdateSysSettingRequest</c>. Every field is written by the platform; a missing
	/// <c>referenceSchemaUId</c> and an empty one both store no lookup schema.
	/// </summary>
	private sealed record UpdateSysSettingDefinitionRequest(
		[property: JsonPropertyName("id")] Guid Id,
		[property: JsonPropertyName("name")] string Name,
		[property: JsonPropertyName("code")] string Code,
		[property: JsonPropertyName("description")] string Description,
		[property: JsonPropertyName("valueTypeName")] string ValueTypeName,
		[property: JsonPropertyName("referenceSchemaUId")]
		[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		Guid? ReferenceSchemaUId,
		[property: JsonPropertyName("isPersonal")] bool IsPersonal,
		[property: JsonPropertyName("isCacheable")] bool IsCacheable,
		[property: JsonPropertyName("isSSPAvailable")] bool IsSSPAvailable);

	/// <summary>
	/// The answer of <c>UpdateSysSettingRequest</c>.
	/// </summary>
	/// <param name="ResponseStatus">The platform's error report, when there is one.</param>
	/// <param name="RowsAffected">1 when the row was saved; 0 for an unknown Id or a save the platform did not
	/// make.</param>
	/// <param name="Success">Whether the request was processed. Not a save confirmation: it is
	/// <see langword="true"/> with <paramref name="RowsAffected"/> 0 too.</param>
	public sealed record UpdateSysSettingDefinitionResponse(
		[property: JsonPropertyName("responseStatus")] ResponseStatus ResponseStatus,
		[property: JsonPropertyName("rowsAffected")] int RowsAffected,
		[property: JsonPropertyName("success")] bool Success);

	private sealed class BindingRowsResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<Dictionary<string, JsonElement>> Rows { get; init; } = [];
	}
}
