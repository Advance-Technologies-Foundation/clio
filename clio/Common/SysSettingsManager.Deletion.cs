using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Package;

namespace Clio.Common;

public partial class SysSettingsManager
{

	private const string DeleteOperationLabel = "deleting sys-setting";
	private const string SysSettingsValueSchemaName = "SysSettingsValue";
	private const string SecurityExceptionErrorCode = "SecurityException";

	/// <summary>
	/// The row cap of the binding read. A read that returns this many rows may have missed bindings, so the caller
	/// treats it as incomplete.
	/// </summary>
	internal const int PackageBindingRowCap = 10000;

	/// <summary>
	/// The row cap of the value read. A read that returns this many rows may have missed values, so the caller treats
	/// it as incomplete.
	/// </summary>
	internal const int ValueRowCap = 10000;

	/// <inheritdoc />
	public string FindCodeDifferingInCase(string code) {
		if (string.IsNullOrWhiteSpace(code)) {
			return null;
		}
		BindingRowsResponse response = SelectQueryHelper.ExecuteSelectQuery<BindingRowsResponse>(_creatioClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(SysSettingsSchemaName,
				[new SelectQueryHelper.SelectQueryColumnDefinition("Code", "Code")], []));
		return (response?.Rows ?? [])
			.Select(row => ReadCell(row, "Code"))
			.Where(candidate => string.Equals(candidate, code, StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(candidate, code, StringComparison.Ordinal))
			.OrderBy(candidate => candidate, StringComparer.Ordinal)
			.FirstOrDefault();
	}

	/// <inheritdoc />
	public SysSettingValueRows ReadSysSettingValueUnits(Guid settingId) {
		BindingRowsResponse response = SelectQueryHelper.ExecuteSelectQuery<BindingRowsResponse>(_creatioClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(SysSettingsValueSchemaName,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysAdminUnit", "AdminUnit"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysAdminUnit.Name", "AdminUnitName"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysAdminUnit.SysAdminUnitTypeValue",
						"AdminUnitType")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("SysSettings", settingId,
						SelectQueryHelper.GuidDataValueType)
				],
				ValueRowCap));
		List<Dictionary<string, JsonElement>> rows = response?.Rows ?? [];
		SysSettingValueUnit[] units = rows
			.Select(row => {
				Guid.TryParse(ReadCell(row, "Id"), out Guid rowId);
				Guid.TryParse(ReadCell(row, "AdminUnit"), out Guid unitId);
				int? type = int.TryParse(ReadCell(row, "AdminUnitType"), out int parsed) ? parsed : null;
				return new SysSettingValueUnit(rowId, unitId, ReadCell(row, "AdminUnitName") ?? string.Empty,
					SysSettingValueUnit.KindOf(unitId, type));
			})
			.ToArray();
		return new SysSettingValueRows(units, rows.Count >= ValueRowCap);
	}

	/// <inheritdoc />
	public bool SysSettingExists(Guid id) {
		BindingRowsResponse response = SelectQueryHelper.ExecuteSelectQuery<BindingRowsResponse>(_creatioClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(SysSettingsSchemaName,
				[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
				[new SelectQueryHelper.SelectQueryFilterDefinition("Id", id, SelectQueryHelper.GuidDataValueType)]));
		return (response?.Rows ?? []).Count > 0;
	}

	/// <inheritdoc />
	public PackageBindingRows ReadPackageBindingRows(string schemaName) {
		BindingRowsResponse response = SelectQueryHelper.ExecuteSelectQuery<BindingRowsResponse>(_creatioClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery("SysPackageSchemaData",
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Data", "Data"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", BindingPackageAlias),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Maintainer", BindingMaintainerAlias),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.InstallType", BindingInstallTypeAlias),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.IsLocked", "PackageIsLocked")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("SysSchema.Name", schemaName,
						SelectQueryHelper.TextDataValueType)
				],
				PackageBindingRowCap));
		List<Dictionary<string, JsonElement>> rows = response?.Rows ?? [];
		PackageBindingRow[] bindings = rows
			.Select(row => new PackageBindingRow(
				Guid.TryParse(ReadCell(row, "UId"), out Guid uId) ? uId : Guid.Empty,
				ReadCell(row, "Name"),
				ReadCell(row, "Data"),
				ReadCell(row, BindingPackageAlias),
				ReadCell(row, BindingMaintainerAlias),
				int.TryParse(ReadCell(row, BindingInstallTypeAlias), out int installType) ? installType : null,
				bool.TryParse(ReadCell(row, "PackageIsLocked"), out bool isLocked) ? isLocked : null))
			.ToArray();
		return new PackageBindingRows(bindings, rows.Count >= PackageBindingRowCap);
	}

	/// <inheritdoc />
	public SysSettingDeleteCall DeleteSysSettingById(Guid id) {
		string url = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DeleteSysSetting);
		string body = JsonSerializer.Serialize(new DeleteSysSettingRequestBody([id]), _jsonSerializerOptions);
		SiteHttpResponse answer = SiteCall.NonReplayablePost(_creatioClient, url, body, maxAttempts: 1);
		return ClassifyDeleteAnswer(answer);
	}

	/// <inheritdoc />
	public bool ClearSysSettingsCache() {
		try {
			string url = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.ClearSysSettingsCache);
			SiteHttpResponse answer = SiteCall.NonReplayablePost(_creatioClient, url, "{}", maxAttempts: 1);
			if (answer.IsKnownFailureStatus || string.IsNullOrWhiteSpace(answer.Body)) {
				return false;
			}
			using JsonDocument document = JsonDocument.Parse(answer.Body);
			return document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty("success", out JsonElement success)
				&& success.ValueKind == JsonValueKind.True;
		}
		//The clear only decides which remedy the result names, so any failure of it is a false, never an error.
		catch (Exception ex) {
			_logger.WriteDebug($"The sys-settings cache clear failed ({ex.GetType().Name}).");
			return false;
		}
	}

	/// <summary>
	/// Reads the answer of <c>DeleteSysSettingRequest</c>. The status is checked first and the error code second, so
	/// a refusal is recognised whether the client kept the status or not; a negative <c>rowsAffected</c> or
	/// <c>success: false</c> is a failed call, never a count.
	/// </summary>
	/// <param name="answer">The answer, with its status when the client keeps it.</param>
	/// <returns>The classified answer.</returns>
	/// <exception cref="SessionRejectedException">The body proves Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">A body that is not a DataService JSON object.</exception>
	internal static SysSettingDeleteCall ClassifyDeleteAnswer(SiteHttpResponse answer) {
		ArgumentNullException.ThrowIfNull(answer);
		DeleteAnswerBody body = ReadDeleteAnswerBody(answer.Body);
		if (answer.StatusCode == 403
			|| string.Equals(body?.ErrorCode, SecurityExceptionErrorCode, StringComparison.Ordinal)) {
			return new SysSettingDeleteCall(SysSettingDeleteCallKind.Forbidden, null, answer.StatusCode, body?.Message);
		}
		if (answer.IsKnownFailureStatus) {
			return new SysSettingDeleteCall(SysSettingDeleteCallKind.Failed, null, answer.StatusCode, body?.Message);
		}
		ThrowIfSessionRejected(answer.Body, DeleteOperationLabel);
		if (body is null) {
			throw string.IsNullOrWhiteSpace(answer.Body)
				? BuildNotJsonFailure(answer.Body, DeleteOperationLabel, EmptyBodyClause, innerException: null)
				: BuildNotJsonFailure(answer.Body, DeleteOperationLabel, DescribeUnparseableBody(answer.Body),
					innerException: null);
		}
		if (body.RowsAffected is null) {
			throw BuildUnexpectedShapeFailure(answer.Body, DeleteOperationLabel, innerException: null);
		}
		return body.Success == false || body.RowsAffected < 0
			? new SysSettingDeleteCall(SysSettingDeleteCallKind.Failed, null, answer.StatusCode, body.Message)
			: new SysSettingDeleteCall(SysSettingDeleteCallKind.Completed, body.RowsAffected, answer.StatusCode,
				null);
	}

	//The platform nests the error code in responseStatus (SysSettingsController) or puts it at the top level (the
	//generic DataService shape); both are read so neither becomes a count.
	private static DeleteAnswerBody ReadDeleteAnswerBody(string rawBody) {
		if (string.IsNullOrWhiteSpace(rawBody)) {
			return null;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(rawBody);
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) {
				return null;
			}
			string errorCode = ReadString(root, "ErrorCode") ?? ReadString(root, "errorCode");
			string message = ReadString(root, "Message") ?? ReadString(root, "message");
			if (TryGetObject(root, "responseStatus", out JsonElement status)) {
				errorCode = ReadString(status, "ErrorCode") ?? ReadString(status, "errorCode") ?? errorCode;
				message = ReadString(status, "Message") ?? ReadString(status, "message") ?? message;
			}
			int? rowsAffected = root.TryGetProperty("rowsAffected", out JsonElement rows)
				&& rows.ValueKind == JsonValueKind.Number && rows.TryGetInt32(out int count)
					? count
					: null;
			bool? success = root.TryGetProperty("success", out JsonElement flag)
				&& flag.ValueKind is JsonValueKind.True or JsonValueKind.False
					? flag.ValueKind == JsonValueKind.True
					: null;
			return new DeleteAnswerBody(errorCode, message, rowsAffected, success);
		}
		//JsonDocument.Parse(string) throws ArgumentException, not JsonException, on a lone UTF-16 surrogate.
		catch (Exception ex) when (ex is JsonException or ArgumentException) {
			return null;
		}
	}

	private static string ReadString(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static bool TryGetObject(JsonElement element, string name, out JsonElement value) =>
		element.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

	private sealed record DeleteAnswerBody(string ErrorCode, string Message, int? RowsAffected, bool? Success);

	private sealed record DeleteSysSettingRequestBody(
		[property: JsonPropertyName("primaryColumnValues")] IReadOnlyList<Guid> PrimaryColumnValues);
}
