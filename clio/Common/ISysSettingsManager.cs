using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Security.Authentication;
using System.Text.Json.Serialization;
using ATF.Repository;
using ATF.Repository.Providers;
using CreatioModel;
using DocumentFormat.OpenXml.Office2010.Excel;
using Newtonsoft.Json.Linq;
using NewtonsoftJson = Newtonsoft.Json;
using Terrasoft.Core;
using static CreatioModel.SysSettings;
using IAbstractionsFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Common;

/// <summary>
/// Creatio's file-upload security mode (mirrors the platform's FileSecurityMode lookup). <see cref="Unknown"/>
/// is clio-only: the configured value was missing, malformed, or an unrecognized id, so the mode could not be
/// resolved and Binary uploads must fail closed rather than be treated as Disabled.
/// </summary>
public enum FileSecurityMode { Disabled, AllowList, DenyList, Unknown }

/// <summary>
/// The environment's active file-upload security policy, read from sys-settings. Advisory on the
/// sys-setting write path (the platform enforces it only on the multipart file-upload service), but clio
/// applies it client-side so a Binary upload from a file mirrors what the environment would allow.
/// </summary>
public sealed record FileSecurityPolicy(FileSecurityMode Mode, IReadOnlySet<string> Extensions, bool AllowUnknownType)
{
	public static FileSecurityPolicy DisabledPolicy { get; } =
		new(FileSecurityMode.Disabled, new HashSet<string>(), true);

	/// <summary>Policy for an unresolvable mode: enforcement is on and every Binary upload is refused (fail closed).</summary>
	public static FileSecurityPolicy UnknownPolicy { get; } =
		new(FileSecurityMode.Unknown, new HashSet<string>(), false);

	public bool IsActive => Mode != FileSecurityMode.Disabled;
}

public interface ISysSettingsManager
{

	#region Methods: Public

	/// <summary>
	///     Retrieves the value of a system setting by its code.
	/// </summary>
	/// <param name="code">The unique code identifier of the system setting.</param>
	/// <returns>A string representation of the system setting's value.</returns>
	/// <remarks>
	///     Uses GetSysSettingValueByCode endpoint implemented in clio-gate
	/// </remarks>
	string GetSysSettingValueByCode(string code);

	/// <summary>
	///     Retrieves the value of a system setting by its code and converts it to the specified type.
	/// </summary>
	/// <typeparam name="T">The type to which the system setting value should be converted.</typeparam>
	/// <param name="code">The unique code identifier of the system setting.</param>
	/// <returns>The system setting's value, converted to the specified type.</returns>
	/// <exception cref="ArgumentOutOfRangeException">Thrown when the type T is not supported.</exception>
	/// <exception cref="InvalidCastException">Thrown when the value cannot be converted to the specified type.</exception>
	/// <remarks>
	///     This method uses the GetSysSettingValueByCode endpoint implemented in clio-gate.
	///     The type T can be one of the following: string, int, decimal, bool, DateTime.
	///     If the type T is not one of these, an ArgumentOutOfRangeException will be thrown.
	///     If the value cannot be converted to the specified type, an InvalidCastException will be thrown.
	/// </remarks>
	T GetSysSettingValueByCode<T>(string code);

	/// <summary>
	/// Returns the All-Users default value of a sys-setting (never a personal/current-user override),
	/// matching the contract advertised by the MCP get-sys-setting tool.
	/// </summary>
	string GetAllUsersDefaultByCode(string code);

	/// <summary>
	/// Returns the All-Users default value and the resolved value-type-name of a sys-setting in a single
	/// model lookup. Callers that need to apply type-aware policy (for example masking SecureText values
	/// before surfacing them to MCP clients) should prefer this method over <see cref="GetAllUsersDefaultByCode"/>
	/// to avoid a second round-trip. Returns an empty value and a null type name when the setting is unknown.
	/// </summary>
	(string Value, string ValueTypeName) GetAllUsersDefaultWithType(string code);

	/// <summary>
	/// Creates a sys-setting definition on the environment through the DataService
	/// <c>InsertSysSettingRequest</c> endpoint.
	/// </summary>
	/// <param name="name">Display name of the setting.</param>
	/// <param name="code">The unique code identifier of the system setting.</param>
	/// <param name="valueTypeName">Creatio value-type-name (Text, Boolean, Integer, Lookup, ...).</param>
	/// <param name="cached">Whether the platform may cache the value.</param>
	/// <param name="description">Optional description stored with the definition.</param>
	/// <param name="valueForCurrentUser">Whether the setting is personal rather than shared.</param>
	/// <param name="referenceSchemaUId">Reference entity schema for a Lookup setting; ignored otherwise.</param>
	/// <returns>The platform's parsed response, never <see langword="null"/>.</returns>
	/// <exception cref="SessionRejectedException">The response body proves Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">
	/// The endpoint answered with something that is not a usable DataService JSON response - an HTML
	/// login/gateway page, an empty body, or text no parser accepts (issue #1378).
	/// </exception>
	SysSettingsManager.InsertSysSettingResponse InsertSysSetting(string name, string code, string valueTypeName,
		bool cached = true, string description = "", bool valueForCurrentUser = false,
		Guid? referenceSchemaUId = null);

	/// <summary>
	/// Resolves an entity schema name to the UId of its base schema (the <c>SysSchema</c> row with
	/// <c>ExtendParent = false</c>), which is the value the platform stores in a Lookup setting's
	/// <c>ReferenceSchemaUId</c>. Replacing layers of the schema in other packages are ignored.
	/// </summary>
	/// <param name="schemaName">Entity schema name, for example <c>Contact</c>.</param>
	/// <returns>
	/// The base schema UId, or <c>null</c> when the name is blank or no base entity schema with that name exists.
	/// </returns>
	Guid? FindSchemaUIdByName(string schemaName);

	/// <summary>
	/// Resolves a sys-setting's definition metadata by code: its <c>ValueTypeName</c> and, for Lookup
	/// settings, the referenced entity schema name. Returns <c>null</c> when no setting with the given
	/// code exists on the environment. Used by the business-rule engine to type a system-setting
	/// condition operand.
	/// </summary>
	/// <param name="code">The unique code identifier of the system setting.</param>
	(string ValueTypeName, string? ReferenceSchemaName)? GetSysSettingTypeByCode(string code);

	/// <summary>
	/// Writes the All-Users value of a sys-setting through the DataService
	/// <c>PostSysSettingsValues</c> endpoint.
	/// </summary>
	/// <param name="code">The unique code identifier of the system setting.</param>
	/// <param name="value">The value to write; converted according to the resolved value-type-name.</param>
	/// <param name="valueTypeName">
	/// Fallback value-type-name, used only when the setting's own type cannot be resolved.
	/// </param>
	/// <returns>
	/// <see langword="true"/> when the environment acknowledged the write. <see langword="false"/> means
	/// the request was REFUSED - clio rejected the value (an invalid code, an unparseable number or date,
	/// an oversized Binary payload) or the platform answered with an unsuccessful save result. It does NOT
	/// cover a missing or unusable acknowledgement: since issue #1378 that raises
	/// <see cref="NonJsonWriteResponseException"/> instead, because reporting it as a refusal claimed the
	/// setting did not exist or the value did not match its type, which such a body does not support.
	/// </returns>
	/// <exception cref="SessionRejectedException">A response body proves Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">
	/// The write endpoint, or the lookup-value resolution it performs first, answered with something that
	/// is not a usable DataService JSON response.
	/// </exception>
	bool UpdateSysSetting(string code, object value, string valueTypeName = "Text");

	/// <summary>
	/// Validates a Binary sys-setting value (well-formed Base64 within the size cap). Returns false with a
	/// specific <paramref name="error"/> (malformed vs too-large) so callers can surface the real cause
	/// instead of a generic update failure.
	/// </summary>
	bool TryValidateBinaryValue(string value, out string error);

	#endregion

	/// <summary>
	/// Creates the sys-setting <paramref name="code"/> with type <paramref name="optsType"/> when the
	/// environment does not have it yet; an existing setting is left as it is.
	/// </summary>
	/// <param name="optsCode">The display name of the setting to create.</param>
	/// <param name="code">The setting code.</param>
	/// <param name="optsType">The value-type-name of the setting to create.</param>
	/// <returns>
	/// <see langword="true"/> when this call created the setting; <see langword="false"/> when it already
	/// existed, <paramref name="code"/> is not a valid Creatio identifier, or the environment refused the insert.
	/// </returns>
	bool CreateSysSettingIfNotExists(string optsCode, string code, string optsType);
	
	/// <summary>
	/// Returns all sys-settings with their values attached. Binary-type settings are excluded by default
	/// (the manifest/download path cannot serialize a blob value); pass <paramref name="includeBinary"/>
	/// = true for the discovery surface (list-sys-settings), where the metadata is useful even though the
	/// blob value itself is not readable.
	/// </summary>
	public List<SysSettings> GetAllSysSettingsWithValues(bool includeBinary = false);

	/// <summary>
	/// Reads the environment's file-upload security policy (FileSecurityMode + the active extension list +
	/// AllowFilesWithUnknownType) from sys-settings. Returns <see cref="FileSecurityPolicy.DisabledPolicy"/>
	/// when the mode is Disabled or cannot be resolved.
	/// </summary>
	FileSecurityPolicy GetFileSecurityPolicy();

	/// <summary>
	/// Reads the stored definition of the system setting <paramref name="code"/> and every one of its value rows.
	/// </summary>
	/// <param name="code">The setting code. Matched by the data provider, so the match may ignore case on
	/// MSSQL; the snapshot carries the code as stored.</param>
	/// <returns>The definition, or <see langword="null"/> when no setting has the code.</returns>
	SysSettingDefinitionSnapshot GetSysSettingDefinition(string code);

	/// <summary>
	/// Reads the stored definition of the system setting <paramref name="code"/> without its value rows, for a read
	/// that reports the definition only: a personal setting can hold a value row per user.
	/// </summary>
	/// <param name="code">The setting code, matched as in <see cref="GetSysSettingDefinition"/>.</param>
	/// <returns>The definition with no <see cref="SysSettingDefinitionSnapshot.ValueRows"/>, or
	/// <see langword="null"/> when no setting has the code.</returns>
	SysSettingDefinitionSnapshot GetSysSettingDefinitionWithoutValueRows(string code);

	/// <summary>
	/// Codes of the other system settings whose name equals <paramref name="name"/>, ignoring case.
	/// </summary>
	/// <remarks>
	/// Compared in memory with the same rule <c>create-data-binding-db</c> uses when it adopts a row by name, so
	/// the answer does not depend on the database collation.
	/// </remarks>
	/// <param name="name">The name to look for, in the connected user's culture.</param>
	/// <param name="exceptId">The setting whose own name does not count.</param>
	/// <returns>The codes, ordered; empty when no other setting has the name.</returns>
	IReadOnlyList<string> FindOtherCodesWithName(string name, Guid exceptId);

	/// <summary>
	/// Writes the full definition of an existing system setting through <c>UpdateSysSettingRequest</c>. The value
	/// rows are not touched.
	/// </summary>
	/// <remarks>
	/// The platform writes every definition column from the body, so <paramref name="definition"/> must carry the
	/// stored value of every property the caller does not mean to change.
	/// </remarks>
	/// <param name="definition">The complete definition to store.</param>
	/// <returns>The platform's answer. <c>Success</c> is <see langword="true"/> even when nothing was saved; only
	/// <c>RowsAffected == 1</c> means the row was written.</returns>
	/// <exception cref="SessionRejectedException">Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">The answer is not the expected DataService response.</exception>
	SysSettingsManager.UpdateSysSettingDefinitionResponse UpdateSysSettingDefinition(
		SysSettingDefinitionWrite definition);

	/// <summary>
	/// Lists the package data bindings of <c>SysSettings</c> that ship the definition row of a setting, matched by
	/// the row's <c>Id</c> or by its <c>Code</c>.
	/// </summary>
	/// <remarks>
	/// Code matters as well as Id: a binding made on another environment carries that environment's Id, and the
	/// platform installs <c>SysSettings</c> rows by code.
	/// </remarks>
	/// <param name="id">The setting's Id on this environment.</param>
	/// <param name="code">The setting's stored code.</param>
	/// <returns>The bindings; a binding whose data cannot be parsed is listed as unverified, never dropped.</returns>
	IReadOnlyList<SysSettingDefinitionBinding> FindDefinitionBindings(Guid id, string code);

	/// <summary>
	/// Finds a stored code that equals <paramref name="code"/> when case is ignored but not exactly.
	/// </summary>
	/// <remarks>
	/// Compared in memory over every code, so the answer is the same on a case-insensitive MSSQL collation and on
	/// case-sensitive PostgreSQL.
	/// </remarks>
	/// <param name="code">The code that has no exact match.</param>
	/// <returns>The stored code, or <see langword="null"/> when none differs from it only in case.</returns>
	string FindCodeDifferingInCase(string code);

	/// <summary>
	/// Reads every value row of a system setting with the administration unit it belongs to.
	/// </summary>
	/// <param name="settingId">The setting's Id.</param>
	/// <returns>The value rows, empty when the setting has none, and whether the read hit its row cap.</returns>
	SysSettingValueRows ReadSysSettingValueUnits(Guid settingId);

	/// <summary>Whether the database has the definition row of a system setting.</summary>
	/// <param name="id">The setting's Id.</param>
	bool SysSettingExists(Guid id);

	/// <summary>
	/// Reads the package data bindings of an entity schema with the columns of their packages.
	/// </summary>
	/// <param name="schemaName">The bound entity schema, for example <c>SysSettings</c>.</param>
	/// <returns>The bindings, and whether the read hit its row cap.</returns>
	PackageBindingRows ReadPackageBindingRows(string schemaName);

	/// <summary>
	/// Sends <c>DeleteSysSettingRequest</c> for one setting, once and never replayed.
	/// </summary>
	/// <param name="id">The setting's Id.</param>
	/// <returns>The classified answer; it does not prove the setting is gone.</returns>
	/// <exception cref="SessionRejectedException">Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">The answer is not the expected DataService response.</exception>
	SysSettingDeleteCall DeleteSysSettingById(Guid id);

	/// <summary>
	/// Sends <c>ClearSysSettingsCacheRequest</c> once.
	/// </summary>
	/// <returns><see langword="true"/> only when the environment answered <c>success: true</c>; never throws.</returns>
	bool ClearSysSettingsCache();

}

public partial class SysSettingsManager : ISysSettingsManager
{
	/// <summary>
	/// Cap on the neutralized response excerpt any write-path failure carries on its
	/// <see cref="IServerDetailCarrier.ServerDetail"/> - a rejected session (issue #1333) and, since
	/// issue #1378, an answer that is not the expected DataService response. Both classes answer with a
	/// whole page, so an uncapped excerpt would flood every sink it reaches.
	/// <para>
	/// It bounds DISPLAY only. <see cref="TextUtilities.SanitizeForDisplay"/> may overshoot it by up to
	/// two characters rather than split a surrogate pair, and appends an ellipsis, so a produced excerpt
	/// can be slightly longer than this number. It is never a classification budget - the classifier
	/// bounds its own input, because a marker past this offset must still be recognised.
	/// </para>
	/// </summary>
	private const int MaxRejectedResponseDetailLength = 300;

	/// <summary>
	/// Depth bound for every exception-chain walk in this class, matching the sibling walkers in
	/// <see cref="AuthenticationFailureClassifier"/> and <c>SysSettingsCommand</c>. A self-referencing
	/// chain would otherwise loop forever.
	/// </summary>
	private const int MaxExceptionUnwrapDepth = 16;

	#region Fields: Private

	private readonly IApplicationClient _creatioClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly IDataProvider _dataProvider;
	private readonly IWorkingDirectoriesProvider _workingDirectoriesProvider;
	private readonly IFileSystem _filesystem;
	private readonly IAbstractionsFileSystem _abstractionsFileSystem;
	private readonly ILogger _logger;

	private readonly JsonSerializerOptions _jsonSerializerOptions = new() {
		WriteIndented = false,
		AllowTrailingCommas = false,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase
	};

	private sealed record UpdateSysSettingResponse(
		[property: JsonPropertyName("saveResult")] Dictionary<string, bool> SaveResult,
		[property: JsonPropertyName("rowsAffected")] int RowsAffected,
		[property: JsonPropertyName("success")] bool Success,
		[property: JsonPropertyName("responseStatus")] ResponseStatus ResponseStatus);

	#endregion

	#region Constructors: Public

	public SysSettingsManager(IApplicationClient creatioClient,
		IServiceUrlBuilder serviceUrlBuilder, IDataProvider dataProvider,
		IWorkingDirectoriesProvider workingDirectoriesProvider, IFileSystem filesystem,
		IAbstractionsFileSystem abstractionsFileSystem, ILogger logger){
		_creatioClient = creatioClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_dataProvider = dataProvider;
		_workingDirectoriesProvider = workingDirectoriesProvider;
		_filesystem = filesystem;
		_abstractionsFileSystem = abstractionsFileSystem;
		_logger = logger;
	}

	#endregion

	#region Methods: Private

	private static object ConvertToBool(string value){
		bool isBool = bool.TryParse(value, out bool boolValue);
		return isBool ? (object)boolValue
			: throw new InvalidCastException($"Could not convert {value} to {nameof(Boolean)}");
	}

	private static object ConvertToDateTime(string value){
		bool isDateTime = DateTime.TryParse(value, CultureInfo.InvariantCulture, out DateTime dtValue);
		return isDateTime ? (object)dtValue
			: throw new InvalidCastException($"Could not convert {value} to {nameof(Boolean)}");
	}
	private static object ConvertToDate(string value){
		bool isDateTime = DateTime.TryParse(value, CultureInfo.InvariantCulture, out DateTime dateValue);
		return isDateTime ? (object)dateValue.Date
			: throw new InvalidCastException($"Could not convert {value} to {nameof(Boolean)}");
	}

	private static object ConvertToDecimal(string value){
		bool isDecimal = decimal.TryParse(value, CultureInfo.InvariantCulture, out decimal decValue);
		return isDecimal ? (object)decValue
			: throw new InvalidCastException($"Could not convert {value} to {nameof(Decimal)}");
	}

	private static object ConvertToGuid(string value){
		bool isGuid = Guid.TryParse(value, CultureInfo.InvariantCulture, out Guid decValue);
		return isGuid ? (object)decValue
			: throw new InvalidCastException($"Could not convert {value} to {nameof(Guid)}");
	}

	private static object ConvertToInt(string value){
		const NumberStyles style = NumberStyles.Integer | NumberStyles.AllowThousands;
		CultureInfo provider = new("en-US"); //Should probably get culture from creatio
		bool isInt = int.TryParse(value, style, provider, out int intValue);
		return isInt ? (object)intValue
			: throw new InvalidCastException($"Could not convert {value} to to {nameof(Int32)}");
	}

	/// <summary>
	/// Upper bound on a Binary sys-setting payload (decoded bytes). Applies to every write path — a file
	/// read for value-file-path and an inline Base64 value alike — so no route can bypass it. A logo or
	/// background comfortably fits; the cap guards against a mistaken large file exhausting memory.
	/// </summary>
	public const long MaxBinaryValueBytes = 10L * 1024 * 1024;

	internal enum Base64ValidationResult { Valid, Malformed, TooLarge }

	/// <summary>
	/// Validates a Binary sys-setting payload without allocating from unbounded attacker-controlled input.
	/// First rejects on the encoded length (an upper bound on the decoded size) so an oversized value never
	/// gets a full buffer allocated for it; only then allocates to verify Base64 well-formedness and the
	/// exact decoded size. Distinguishes <see cref="Base64ValidationResult.Malformed"/> from
	/// <see cref="Base64ValidationResult.TooLarge"/> so callers can report the real cause.
	/// </summary>
	private static Base64ValidationResult ValidateBinaryBase64(string value, out int decodedByteLength){
		decodedByteLength = 0;
		if (string.IsNullOrWhiteSpace(value)) {
			return Base64ValidationResult.Malformed;
		}
		// Base64 encodes 3 bytes per 4 chars, so decoded <= length/4*3. Reject on this upper bound BEFORE
		// allocating, so a huge inline value cannot force a large allocation just to be rejected afterward.
		long maxPossibleDecoded = (long)value.Length / 4 * 3;
		if (maxPossibleDecoded > MaxBinaryValueBytes) {
			return Base64ValidationResult.TooLarge;
		}
		byte[] buffer = new byte[value.Length];
		if (!Convert.TryFromBase64String(value, buffer, out decodedByteLength)) {
			decodedByteLength = 0;
			return Base64ValidationResult.Malformed;
		}
		return decodedByteLength > MaxBinaryValueBytes
			? Base64ValidationResult.TooLarge
			: Base64ValidationResult.Valid;
	}

	private Guid GetEntityIdByDisplayValue(string entityName, string optsValue){
		string jsonFilePath = _abstractionsFileSystem.Path.Join(
			_workingDirectoriesProvider.TemplateDirectory, "dataservice-requests", "selectIdByDisplayValue.json");

		// Parse the template as a JObject and assign caller-supplied values via property access
		// so Newtonsoft handles JSON escaping. Raw string-replacement of {{diplayvalue}} previously
		// let agent-supplied display names break out of the JSON string literal.
		string jsonContent = _filesystem.ReadAllText(jsonFilePath);
		JObject requestBody = JObject.Parse(jsonContent);
		requestBody["rootSchemaName"] = entityName;
		const string parameterPath = "$.filters.items['8caf69f4-9583-4e77-86c0-716c07ce4ec7'].rightExpression.parameter";
		JToken parameter = requestBody.SelectToken(parameterPath);
		if (parameter is not JObject parameterObj) {
			throw new InvalidOperationException(
				$"selectIdByDisplayValue.json template is malformed: expected JObject at '{parameterPath}'. " +
				"The template structure changed and the caller-supplied display value cannot be assigned safely.");
		}
		parameterObj["value"] = optsValue;

		string selectQueryUrl = _serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery");
		string responseJson = ExecuteWriteRequest(selectQueryUrl,
			requestBody.ToString(NewtonsoftJson.Formatting.None), "resolving a lookup value");
		//Issue #1378: same treatment as the two write endpoints, because this call is REACHED from the
		//write path (a Lookup value given as a display name) and holds the raw body just as they do. The
		//parser here is Newtonsoft, so its failure is a JsonReaderException that does not derive from
		//System.Text.Json.JsonException - it matched no arm of SysSettingFailureClassifier.Categorize and
		//was reported as an uncategorised Unknown with "no cause could be determined".
		JObject json = ParseLookupResponse(responseJson, "resolving a lookup value");
		JArray rows = json["rows"] as JArray;
		if (rows is null || rows.Count == 0) {
			return Guid.Empty;
		}
		if (rows.Count > 1) {
			throw new InvalidOperationException(
				$"Ambiguous lookup display value '{optsValue}' for entity '{entityName}': {rows.Count} rows match. " +
				"Pass the record GUID instead of the display name to disambiguate.");
		}
		string id = (string)rows[0]["Id"];
		bool isGuid = Guid.TryParse(id, out Guid value);
		return isGuid ? value : Guid.Empty;
	}

	private string GetSysSchemaNameByUid(Guid uid){
		SysSchema sysSchema = AppDataContextFactory.GetAppDataContext(_dataProvider)
			.Models<SysSchema>()
			.Where(i => i.UId == uid)
			.ToList().FirstOrDefault();
		return sysSchema?.Name;
	}
	

	private SysSettings GetSysSettingByCode(string code){

		SysSettings sysSetting = AppDataContextFactory.GetAppDataContext(_dataProvider)
													.Models<SysSettings>()
													.Where(i => i.Code == code)
													.ToList().FirstOrDefault();
		return sysSetting;
	}

	private const string LookupTypeName = "Lookup";
	private const string EntitySchemaManagerName = "EntitySchemaManager";

	private static readonly TimeSpan SysSettingCodeRegexTimeout = TimeSpan.FromSeconds(1);

	/// <summary>
	/// Permitted characters in a sys-setting code: must start with a letter and contain
	/// only ASCII letters, digits, or underscore. Mirrors Creatio platform constraints and
	/// blocks malformed codes from reaching the DataService endpoint. The pattern is linear
	/// (no backtracking); the explicit 1-second timeout matches the convention used by other
	/// helpers in this assembly and protects against engine-side regressions and pathological inputs.
	/// It ends with <c>\z</c>, not <c>$</c>: <c>$</c> also matches before a final newline, and the code is echoed into
	/// error and log lines.
	/// </summary>
	internal static readonly System.Text.RegularExpressions.Regex SysSettingCodeRegex
		= new(@"^[A-Za-z][A-Za-z0-9_]*\z",
			System.Text.RegularExpressions.RegexOptions.Compiled,
			SysSettingCodeRegexTimeout);

	private SysSettings GetSysSettingByCodeWithValues(string code){
		SysSettings sysSetting = GetSysSettingByCode(code);
		if (sysSetting is null) {
			return null;
		}
		List<SysSettingsValue> values = AppDataContextFactory.GetAppDataContext(_dataProvider)
			.Models<SysSettingsValue>()
			.Where(v => v.SysSettingsId == sysSetting.Id)
			.ToList();
		sysSetting.SysSettingsValues = values;
		return sysSetting;
	}

	private static string FormatTypedValue(SysSettings sysSetting, SysSettingsValue value){
		return sysSetting.ValueTypeName switch {
			"Boolean" => value.BooleanValue.ToString().ToLowerInvariant(),
			"Integer" => value.IntegerValue.ToString(CultureInfo.InvariantCulture),
			"Float" or "Money" or "Decimal" or "Currency"
				=> value.FloatValue.ToString(CultureInfo.InvariantCulture),
			"Date" => value.DateTimeValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			"Time" => value.DateTimeValue.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
			"DateTime" => value.DateTimeValue.ToString("o", CultureInfo.InvariantCulture),
			LookupTypeName => value.GuidValue.ToString(),
			_ => value.TextValue ?? string.Empty
		};
	}

	#endregion

	/// <summary>
	/// Fails the operation when a RAW write/read response proves Creatio rejected the session.
	/// </summary>
	/// <remarks>
	/// The write path posts through <see cref="IApplicationClient"/> and therefore still HOLDS the response
	/// body - which is more evidence than <see cref="ClassifyingDataProvider"/> can ever have on the read
	/// path, where ATF's provider keeps only the exception text. So a login page here is a DEFINITE
	/// authentication failure (<c>ReauthExecutor.IsSessionExpiredResponse</c> matches the platform's
	/// auth-routing markers in the body), not the ambiguous non-JSON page a message alone describes.
	/// <para>
	/// Without this check, a rejected session on a write reached the caller as
	/// "Failed creating sys-setting." / "... is not updated. Invalid response format.": the login page is
	/// not JSON, so the deserializer threw a <see cref="JsonException"/> that
	/// <c>SysSettingFailureClassifier.Categorize</c> has no arm for. The genuinely-malformed-JSON path below is
	/// unaffected, because it is only reached once this check has passed.
	/// </para>
	/// </remarks>
	/// <param name="rawResponse">The response body exactly as the platform returned it.</param>
	/// <param name="operationLabel">The sys-settings operation, used in the diagnostic.</param>
	/// <exception cref="AuthenticationException">Creatio rejected the credentials.</exception>
	private static void ThrowIfSessionRejected(string rawResponse, string operationLabel) {
		//CLASSIFIED on the RAW body, DISPLAYED from the capped one - two different budgets, deliberately.
		//The runaway-regex concern is real but belongs inside the classifier, and that is where it now
		//lives: IsAuthenticationFailureResponse / DescribeAuthenticationCause bound the text themselves at
		//MaxClassifiedBodyLength before any scan. Pre-capping the input HERE at the DISPLAY cap (300 chars)
		//used that number as a classification budget as well, and Creatio's auth-routing markers (/Login/,
		//NuiLogin, SimpleLogin, ClientUnauthorizedRequest) and an ErrorCode:5 envelope routinely sit past a
		//doctype/meta/script preamble or a proxy interstitial - so a marker beyond 300 bytes made this
		//method return normally, the login page was then parsed as JSON, and the rejected session went
		//undetected.
		if (!AuthenticationFailureClassifier.IsAuthenticationFailureResponse(rawResponse)) {
			return;
		}
		// REDACTED BEFORE THE CAP. SanitizeForDisplay performs no redaction at all - it neutralizes
		// display-hostile characters and caps length - so the excerpt this builds still carried the first
		// bytes of a Creatio login page (anti-forgery/bootstrap markers, internal hostnames, absolute URLs)
		// into ServerDetail and every sink that records it. Redaction has to run FIRST because the redactor
		// matches a token as a whole unit: capping first can split one and leave the visible half in the
		// clear. Same order as ServiceResponseJsonGuard.BuildPreview.
		string cappedResponse = TextUtilities.SanitizeForDisplay(
			UntrustedText.Scrub(rawResponse),
			MaxRejectedResponseDetailLength);
		//Issue #1333: the body is a login page or an ErrorCode:5 envelope - server-authored text that can
		//carry a token, a user's e-mail, bidi controls, or a sentence shaped like an instruction to an
		//agent. It used to be embedded here and therefore reached the CLI output, the log and the MCP
		//envelope. Only a FIXED local sentence goes into the message now; the excerpt rides along on
		//ServerDetail, which a handler writes at debug verbosity beside the correlation ID.
		throw new SessionRejectedException(
			$"Authentication failed while {operationLabel}: "
			+ $"{AuthenticationFailureClassifier.DescribeAuthenticationCause(rawResponse)} "
			+ "Verify the environment credentials (for an expired password, repair the registered profile) "
			+ "and retry.",
			cappedResponse);
	}

	/// <summary>
	/// Reads a RAW write-endpoint body into <typeparamref name="TResponse"/>, turning every answer that is
	/// not the DataService response this operation expects into a diagnosed
	/// <see cref="NonJsonWriteResponseException"/>.
	/// </summary>
	/// <remarks>
	/// Issue #1378. <see cref="ThrowIfSessionRejected"/> fires only when the body PROVES a rejected
	/// session, so a proxy page, a WAF interstitial and a 404 error page all fell straight through to
	/// <see cref="JsonSerializer"/>. The bare <see cref="JsonException"/> that raised names a byte offset
	/// and nothing else - so the write path, which HOLDS the body, reported strictly less than the read
	/// path's <c>NonJsonPage</c> verdict, which has only the provider's error text and still names both
	/// causes and keeps the excerpt.
	/// <para>
	/// SYNTAX IS SEPARATED FROM SHAPE by parsing with <see cref="JsonDocument"/> first.
	/// <see cref="JsonSerializer"/> raises the SAME <see cref="JsonException"/> for a body that is not
	/// JSON and for valid JSON that does not fit the contract (a <c>null</c> where the record needs a
	/// <see cref="Guid"/>, a <c>saveResult</c> that is not a map). Diagnosing the second as "a proxy,
	/// gateway or WAF page" sends the operator to inspect a gateway that is working correctly, so the two
	/// carry different fixed sentences and different <see cref="NonJsonWriteResponseKind"/> values.
	/// </para>
	/// <para>
	/// The <see langword="null"/> document is the write-path counterpart of
	/// <c>ClassifyingDataProvider.EnsureSuccess</c>'s no-response check: a literal <c>null</c> body parses
	/// successfully into <see langword="null"/>, and <c>CreateSysSettingIfNotExists</c>'s switch then
	/// raised a <see cref="System.Runtime.CompilerServices.SwitchExpressionException"/> - every arm
	/// pattern-matches on a property, so none of them matches <see langword="null"/>.
	/// </para>
	/// <para>
	/// NOT <c>Clio.Package.ServiceResponseJsonGuard.Deserialize</c>, which does the same parse: its
	/// message embeds the endpoint URL and a bounded preview of the body, and it has nowhere to put a
	/// <see cref="NonJsonWriteResponseException.ServerDetail"/>. Issue #1333 requires the opposite policy
	/// here - no server-authored text in the message at all, the excerpt on the debug-only channel - so
	/// the two cannot share a composition. What IS shared is the predicate,
	/// <see cref="TextUtilities.LooksLikeMarkup"/>.
	/// </para>
	/// <para>
	/// What the message may say is fixed by issue #1333: a login/proxy/WAF page is text a third party
	/// chose, so NONE of it is embedded - the same rule, and the same
	/// <c>Scrub</c>-then-<c>SanitizeForDisplay</c> order, that <see cref="ThrowIfSessionRejected"/> applies
	/// to its own excerpt. Redaction runs BEFORE the cap because the redactor matches a token as a whole
	/// unit and capping first can split one and leave the visible half in the clear.
	/// </para>
	/// </remarks>
	/// <typeparam name="TResponse">The DataService response contract to read the body into.</typeparam>
	/// <param name="rawResponse">The response body exactly as the platform returned it.</param>
	/// <param name="operationLabel">The sys-settings operation, used in the diagnostic.</param>
	/// <returns>The deserialized response, never <see langword="null"/>.</returns>
	/// <exception cref="SessionRejectedException">The body proves Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">The body is not the expected DataService response.</exception>
	/// <summary>
	/// Runs a DataService POST and converts a JsonException raised INSIDE the client into the same
	/// diagnosed <see cref="NonJsonWriteResponseException"/> the body-parsing path produces.
	/// </summary>
	/// <remarks>
	/// Creatio.Client parses the response itself on some paths and throws <see cref="JsonException"/>
	/// rather than returning the body - which is exactly what an upload or a re-authenticated call
	/// answered with a login page does (<c>SysSettingsCommand</c> keeps its own <c>JsonException</c> arm
	/// for that reason). On master the enclosing <c>catch (JsonException)</c> turned that into
	/// <c>false</c>; once the deserialize half moved to <see cref="NonJsonWriteResponseException"/> the
	/// client-raised one had nothing left to catch it and escaped as a bare <see cref="JsonException"/>,
	/// past callers that now catch only the new type (PR #1488 review). Converting it here keeps ONE exit
	/// shape for "the answer was not a DataService response", whichever layer noticed first.
	/// <para>
	/// The raw body is unavailable in this case - the client consumed it - so the excerpt is empty and
	/// the clause names only what is actually known.
	/// </para>
	/// </remarks>
	/// <param name="url">The DataService endpoint.</param>
	/// <param name="requestBody">The serialized request.</param>
	/// <param name="operationLabel">The sys-settings operation, used in the diagnostic.</param>
	/// <returns>The raw response body.</returns>
	/// <exception cref="NonJsonWriteResponseException">The client could not read the answer as JSON.</exception>
	private string ExecuteWriteRequest(string url, string requestBody, string operationLabel) {
		try {
			return _creatioClient.ExecutePostRequest(url, requestBody);
		} catch (JsonException clientFailure) {
			throw BuildNotJsonFailure(rawResponse: null, operationLabel,
				"a response the client could not read as JSON", clientFailure);
		}
	}

	private TResponse DeserializeWriteResponse<TResponse>(string rawResponse, string operationLabel)
		where TResponse : class {
		ThrowIfSessionRejected(rawResponse, operationLabel);
		if (string.IsNullOrWhiteSpace(rawResponse)) {
			throw BuildNotJsonFailure(rawResponse, operationLabel, EmptyBodyClause, innerException: null);
		}
		try {
			using JsonDocument document = JsonDocument.Parse(rawResponse);
			if (document.RootElement.ValueKind == JsonValueKind.Null) {
				throw BuildNotJsonFailure(rawResponse, operationLabel, NullBodyClause, innerException: null);
			}
		} catch (JsonException syntaxFailure) {
			throw BuildNotJsonFailure(rawResponse, operationLabel, DescribeUnparseableBody(rawResponse),
				syntaxFailure);
		}
		try {
			//Reached only for a document that already parsed, so any JsonException here is a CONTRACT
			//mismatch, not a syntax error.
			return JsonSerializer.Deserialize<TResponse>(rawResponse, _jsonSerializerOptions)
				?? throw BuildNotJsonFailure(rawResponse, operationLabel, NullBodyClause,
					innerException: null);
		} catch (JsonException shapeFailure) {
			throw BuildUnexpectedShapeFailure(rawResponse, operationLabel, shapeFailure);
		}
	}

	/// <summary>
	/// The Newtonsoft counterpart of <see cref="DeserializeWriteResponse{TResponse}"/>, for the SelectQuery
	/// body the lookup-value resolution parses as a dynamic <see cref="JObject"/>.
	/// </summary>
	/// <remarks>
	/// A separate method rather than a shared generic, because <c>JObject.Parse</c> raises Newtonsoft's
	/// <c>JsonReaderException</c>, which does NOT derive from <see cref="JsonException"/> - a single
	/// <c>catch (JsonException)</c> would let it escape. It makes the same syntax/shape distinction, and
	/// gives a <c>null</c> document the same verdict as its sibling: parsing to
	/// <c>JTokenType.Null</c> is the <see cref="NullBodyClause"/> case, and a valid array or scalar where
	/// an object is required is the shape case.
	/// </remarks>
	/// <param name="rawResponse">The response body exactly as the platform returned it.</param>
	/// <param name="operationLabel">The sys-settings operation, used in the diagnostic.</param>
	/// <returns>The parsed response object, never <see langword="null"/>.</returns>
	/// <exception cref="SessionRejectedException">The body proves Creatio rejected the session.</exception>
	/// <exception cref="NonJsonWriteResponseException">The body is not the expected DataService response.</exception>
	private static JObject ParseLookupResponse(string rawResponse, string operationLabel) {
		ThrowIfSessionRejected(rawResponse, operationLabel);
		if (string.IsNullOrWhiteSpace(rawResponse)) {
			throw BuildNotJsonFailure(rawResponse, operationLabel, EmptyBodyClause, innerException: null);
		}
		NewtonsoftJson.Linq.JToken token;
		try {
			token = NewtonsoftJson.Linq.JToken.Parse(rawResponse);
		} catch (NewtonsoftJson.JsonException parseException) {
			throw BuildNotJsonFailure(rawResponse, operationLabel, DescribeUnparseableBody(rawResponse),
				parseException);
		}
		if (token.Type == NewtonsoftJson.Linq.JTokenType.Null) {
			throw BuildNotJsonFailure(rawResponse, operationLabel, NullBodyClause, innerException: null);
		}
		return token as JObject
			?? throw BuildUnexpectedShapeFailure(rawResponse, operationLabel, innerException: null);
	}

	/// <summary>The clause naming what the environment answered with, when the body was empty.</summary>
	private const string EmptyBodyClause = "an empty body";

	/// <summary>The clause for a body that parses but carries no response object (a literal <c>null</c>).</summary>
	private const string NullBodyClause = "a JSON document carrying no response object";

	/// <summary>
	/// Names the SHAPE of an unparseable body without quoting it. Markup is called out separately because
	/// it is the diagnosis-bearing case - a login redirect, a proxy page or a gateway error page - while a
	/// truncated or garbage body says only that the answer never was a DataService response.
	/// </summary>
	/// <param name="rawResponse">The raw, non-empty response body.</param>
	private static string DescribeUnparseableBody(string rawResponse) =>
		TextUtilities.LooksLikeMarkup(rawResponse)
			? "an HTML/XML page"
			: "a body that is not valid JSON";

	/// <summary>
	/// Composes the not-JSON diagnostic: a FIXED local sentence naming the operation, what arrived and
	/// BOTH causes it can have, with the neutralized excerpt kept off the message and on
	/// <see cref="NonJsonWriteResponseException.ServerDetail"/>.
	/// </summary>
	/// <remarks>
	/// Names both causes for the same reason <c>ClassifyingDataProvider.NonJsonPageMessage</c> does: the
	/// body did not prove a rejected session, so claiming one would send the operator to repair working
	/// credentials whenever the real problem was a proxy, a gateway or a wrong path.
	/// <para>
	/// It does NOT tell the reader to rerun with <c>--debug</c> for the excerpt (PR review): only a
	/// handler that mints a correlation ID and writes <c>ServerDetail</c> can honour that, and half the
	/// callers of these endpoints - <c>UnlockPackageCommand</c>, <c>ApplyEnvironmentManifestCommand</c>,
	/// <c>SetBackgroundImageCommand</c>, <c>IdentityServiceDeploymentService</c> - do neither, so the
	/// advice would be false there. It lives in <c>SysSettingsFailureTexts.NonJsonResponseRecovery</c>,
	/// on the path where it is true.
	/// </para>
	/// </remarks>
	/// <param name="rawResponse">The response body exactly as the platform returned it.</param>
	/// <param name="operationLabel">The sys-settings operation, used in the diagnostic.</param>
	/// <param name="whatArrivedClause">What the environment answered with, in local prose.</param>
	/// <param name="innerException">The parser failure, when there was one.</param>
	private static NonJsonWriteResponseException BuildNotJsonFailure(string rawResponse,
		string operationLabel, string whatArrivedClause, Exception innerException) =>
		new($"Failed {operationLabel}: the environment answered with {whatArrivedClause} where a "
			+ "DataService JSON response was expected - either the session was rejected (expired password "
			+ "/ login redirect) or the URL does not reach Creatio (proxy, gateway, wrong path).",
			NonJsonWriteResponseKind.NotJson,
			BuildServerDetail(rawResponse),
			innerException);

	/// <summary>
	/// Composes the wrong-shape diagnostic: the body IS valid JSON, so nothing here may suggest a gateway
	/// intercepted the request.
	/// </summary>
	/// <param name="rawResponse">The response body exactly as the platform returned it.</param>
	/// <param name="operationLabel">The sys-settings operation, used in the diagnostic.</param>
	/// <param name="innerException">The deserializer failure, when there was one.</param>
	private static NonJsonWriteResponseException BuildUnexpectedShapeFailure(string rawResponse,
		string operationLabel, Exception innerException) =>
		new($"Failed {operationLabel}: the environment answered with JSON of an unexpected shape - it "
			+ "parsed, but it does not match the DataService response this operation expects. The request "
			+ "reached something that answers JSON; the endpoint, the Creatio version or the service "
			+ "behind the URL may not be the expected one.",
			NonJsonWriteResponseKind.UnexpectedShape,
			BuildServerDetail(rawResponse),
			innerException);

	/// <summary>
	/// The neutralized, capped excerpt that rides on the exception for debug verbosity only - redacted
	/// BEFORE the cap, so a token straddling the boundary cannot be split into a still-visible prefix.
	/// </summary>
	/// <param name="rawResponse">The response body exactly as the platform returned it.</param>
	private static string BuildServerDetail(string rawResponse) =>
		TextUtilities.SanitizeForDisplay(UntrustedText.Scrub(rawResponse), MaxRejectedResponseDetailLength);

	#region Methods: Public

	public string GetSysSettingValueByCode(string code){
		string providerValue = ReadThroughCliogateOrFallBack(code);
		if (!string.IsNullOrEmpty(providerValue)) {
			return providerValue;
		}
		SysSettings sysSetting = GetSysSettingByCodeWithValues(code);
		if (sysSetting?.SysSettingsValues is null || sysSetting.SysSettingsValues.Count == 0) {
			return providerValue ?? string.Empty;
		}
		SysSettingsValue value = sysSetting.SysSettingsValues
			.FirstOrDefault(v => v.SysAdminUnitId == SysAdminUnitIds.AllEmployees);
		return value is null ? string.Empty : FormatTypedValue(sysSetting, value);
	}

	public T GetSysSettingValueByCode<T>(string code){
		string val = GetSysSettingValueByCode(code);
		return typeof(T) switch {
			_ when typeof(T) == typeof(string) => (T)(object)val,
			_ when typeof(T) == typeof(int) => (T)ConvertToInt(val),
			_ when typeof(T) == typeof(decimal) => (T)ConvertToDecimal(val),
			_ when typeof(T) == typeof(bool) => (T)ConvertToBool(val),
			_ when typeof(T) == typeof(DateTime) => (T)ConvertToDateTime(val),
			_ when typeof(T) == typeof(Guid) => (T)ConvertToGuid(val),
			_ => throw new ArgumentOutOfRangeException()
		};
	}

	/// <summary>
	/// Reads the setting through the cliogate short-circuit, returning <see cref="string.Empty"/> when
	/// that endpoint cannot answer, so the caller falls through to the DataService read.
	/// </summary>
	/// <remarks>
	/// The cliogate call is an OPTIMIZATION, not the contract: an environment without cliogate installed
	/// answers it with a 404 whose body is not JSON, and ATF's provider does not catch on this method - so
	/// the parser failure (a Newtonsoft <c>JsonReaderException</c>, which no arm of
	/// <c>SysSettingFailureClassifier.Categorize</c> recognises) escaped as an uncategorised Unknown and the
	/// SelectQuery path below never ran. That made every reader of this method - get-schema-name-prefix
	/// above all - report "no cause could be determined" for an environment the DataService path could
	/// have answered, or could have diagnosed properly as a rejected session.
	/// <para>
	/// A PROVEN credential rejection is rethrown rather than swallowed: falling back after one would run
	/// the same rejected session through a second endpoint and report the second failure instead of the
	/// diagnosis already established.
	/// </para>
	/// </remarks>
	private string ReadThroughCliogateOrFallBack(string code) {
		try {
			return _dataProvider.GetSysSettingValue<string>(code);
		} catch (SessionRejectedException) {
			throw;
		} catch (AuthenticationException) {
			throw;
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception exception) when (!IsConnectionLevelFailure(exception)) {
			return string.Empty;
		}
	}

	/// <summary>
	/// True when the request never reached the server at all (refused connection, unresolvable host,
	/// broken TLS handshake) - as opposed to a server that answered with a status or an unparseable body.
	/// </summary>
	/// <remarks>
	/// Only these failures are rethrown from the cliogate short-circuit instead of falling back. The
	/// fallback exists for an environment that ANSWERS the cliogate endpoint badly - a 404 whose body is
	/// not JSON when cliogate is not installed - and for that case the DataService read below is a real
	/// second chance. When the host itself is unreachable, the second read goes to the same dead endpoint
	/// and can only fail again; the cost of trying is that the typed exception is lost. ATF's provider
	/// catches on the DataService path and returns <c>Success == false</c>, so the retry surfaces as a
	/// <see cref="DataProviderFailureException"/> carrying prose and no inner fault - and every consumer
	/// that classifies by exception TYPE (ApplicationSectionCreateCommand's transport/server-error split
	/// above all) then has nothing left to read and reports an unclassified failure. Rethrowing here keeps
	/// the <see cref="SocketException"/> / <see cref="WebException"/> / <see cref="HttpRequestException"/>
	/// those consumers match on. A <see cref="HttpRequestException"/> that DOES carry a status code came
	/// from a server that answered, so it keeps falling back.
	/// <para>
	/// UNWRAPS the way <see cref="AuthenticationFailureClassifier"/> does - fanning out over
	/// <see cref="AggregateException.InnerExceptions"/> as well as following
	/// <see cref="Exception.InnerException"/>, bounded by <see cref="MaxExceptionUnwrapDepth"/>. The
	/// Creatio client reaches transport faults through <c>Task.Result</c>, which wraps them in an
	/// <see cref="AggregateException"/> whose <c>InnerException</c> is only the FIRST inner fault, so a
	/// walk that follows <c>InnerException</c> alone misses the wrapping this repository documents as the
	/// norm. A non-matching <see cref="WebException"/> status must not end the walk either: a reset
	/// connection arrives as <c>ConnectionClosed</c>/<c>ReceiveFailure</c>/<c>SendFailure</c> wrapping the
	/// deciding <see cref="SocketException"/>, so the arm returns <see langword="true"/> on a match and
	/// otherwise keeps unwrapping. The depth bound stops a self-referencing chain from looping forever.
	/// </para>
	/// </remarks>
	private static bool IsConnectionLevelFailure(Exception exception) =>
		IsConnectionLevelFailure(exception, depth: 0);

	private static bool IsConnectionLevelFailure(Exception exception, int depth) {
		if (exception is null || depth >= MaxExceptionUnwrapDepth) {
			return false;
		}
		// An aggregate is a container, not a fault: every fault it holds is examined, because
		// InnerException would surface only the first one.
		if (exception is AggregateException aggregate) {
			return aggregate.InnerExceptions.Any(inner => IsConnectionLevelFailure(inner, depth + 1));
		}
		switch (exception) {
			case SocketException:
				return true;
			case WebException {
				Status: WebExceptionStatus.ConnectFailure
					or WebExceptionStatus.NameResolutionFailure
					or WebExceptionStatus.ProxyNameResolutionFailure
					or WebExceptionStatus.SecureChannelFailure
					or WebExceptionStatus.TrustFailure
			}:
				return true;
			case HttpRequestException { StatusCode: null }:
				return true;
		}
		return IsConnectionLevelFailure(exception.InnerException, depth + 1);
	}

	/// <summary>
	/// Returns the All-Users default value of a sys-setting (never a personal/current-user override).
	/// This is the contract the MCP get-sys-setting tool advertises; legacy
	/// <see cref="GetSysSettingValueByCode(string)"/> short-circuits through the data provider which
	/// can resolve a per-user value via the cliogate endpoint and would contradict that contract.
	/// </summary>
	public string GetAllUsersDefaultByCode(string code) => GetAllUsersDefaultWithType(code).Value;

	/// <inheritdoc cref="ISysSettingsManager.GetAllUsersDefaultWithType" />
	public (string Value, string ValueTypeName) GetAllUsersDefaultWithType(string code) {
		SysSettings sysSetting = GetSysSettingByCodeWithValues(code);
		if (sysSetting is null) {
			return (string.Empty, null);
		}
		if (sysSetting.SysSettingsValues is null || sysSetting.SysSettingsValues.Count == 0) {
			return (string.Empty, sysSetting.ValueTypeName);
		}
		SysSettingsValue value = sysSetting.SysSettingsValues
			.FirstOrDefault(v => v.SysAdminUnitId == SysAdminUnitIds.AllEmployees);
		return value is null
			? (string.Empty, sysSetting.ValueTypeName)
			: (FormatTypedValue(sysSetting, value), sysSetting.ValueTypeName);
	}

	public InsertSysSettingResponse InsertSysSetting(string name, string code, string valueTypeName,
		bool cached = true, string description = "", bool valueForCurrentUser = false,
		Guid? referenceSchemaUId = null){

		CreatioSysSetting sysSetting = valueTypeName switch {
			"Text" => new TextSetting(name, code, null, cached, description, valueForCurrentUser),
			"ShortText" => new ShortText(name, code, null, cached, description, valueForCurrentUser),
			"MediumText" => new MediumText(name, code, null, cached, description, valueForCurrentUser),
			"LongText" => new LongText(name, code, null, cached, description, valueForCurrentUser),
			"SecureText" => new SecureText(name, code, null, cached, description, valueForCurrentUser),
			"MaxSizeText" => new MaxSizeText(name, code, null, cached, description, valueForCurrentUser),
			"Boolean" => new CBoolean(name, code, null, cached, description, valueForCurrentUser),
			"DateTime" => new CDateTime(name, code, null, cached, description, valueForCurrentUser),
			"Date" => new CDate(name, code, null, cached, description, valueForCurrentUser),
			"Time" => new CTime(name, code, null, cached, description, valueForCurrentUser),
			"Integer" => new CInteger(name, code, null, cached, description, valueForCurrentUser),
			"Money" or "Currency" => new CCurrency(name, code, null, cached, description, valueForCurrentUser),
			"Float" or "Decimal" => new CDecimal(name, code, null, cached, description, valueForCurrentUser),
			"Binary" => new CBinary(name, code, null, cached, description, valueForCurrentUser),
			LookupTypeName => new Lookup(name, code, null, cached, description, valueForCurrentUser),
			var _ => throw new ArgumentOutOfRangeException(nameof(valueTypeName), valueTypeName,
				"Unsupported SysSettingType, Allowed values (Text, ShortText, MediumText, LongText, SecureText, " +
				"MaxSizeText, Boolean, DateTime, Date, Time, Integer, Money, Float, Binary, Lookup). " +
				"Aliases: Currency = Money, Decimal = Float.")
		};
		if (referenceSchemaUId.HasValue && referenceSchemaUId.Value != Guid.Empty) {
			sysSetting.ReferenceSchemaUId = referenceSchemaUId.Value;
		}
		string json = sysSetting.ToString();
		const string endpoint = "DataService/json/SyncReply/InsertSysSettingRequest";
		string url = _serviceUrlBuilder.Build(endpoint);
		string response = ExecuteWriteRequest(url, json, "creating sys-setting");
		return DeserializeWriteResponse<InsertSysSettingResponse>(response, "creating sys-setting");
	}

	public bool UpdateSysSetting(string code, object value, string valueTypeName = "Text"){
		if (string.IsNullOrWhiteSpace(code) || !SysSettingCodeRegex.IsMatch(code)) {
			_logger.WriteError(
				$"SysSettings code '{code}' is not a valid Creatio identifier (must start with a letter and contain only letters, digits, or underscore).");
			return false;
		}
		SysSettings sysSetting = GetSysSettingByCode(code);
		string optionsType = sysSetting is not null
			? sysSetting.ValueTypeName : valueTypeName;
		object payloadValue;
		if (optionsType.Contains("Text") || optionsType.Contains("Date") || optionsType.Contains("Time") || optionsType.Contains("Lookup")) {
			string stringValue = value?.ToString() ?? string.Empty;
			if (optionsType == LookupTypeName) {
				bool isGuid = Guid.TryParse(stringValue, out Guid id);
				if (!isGuid) {
					if (sysSetting is null) {
						_logger.WriteError(
							$"SysSettings with code: {code} is not updated. The setting does not exist, so its lookup reference schema cannot be resolved.");
						return false;
					}
					Guid referenceSchemaUIduid = sysSetting.ReferenceSchemaUIdId;
					string entityName = GetSysSchemaNameByUid(referenceSchemaUIduid);
					if (string.IsNullOrEmpty(entityName)) {
						// GetSysSchemaNameByUid returns null when the reference schema cannot be resolved.
						// Fail loudly instead of resolving the display value against a null root schema,
						// which would silently write Guid.Empty and clear the lookup.
						_logger.WriteError(
							$"SysSettings with code: {code} is not updated. Reference schema for the lookup could not be resolved.");
						return false;
					}
					Guid entityId = GetEntityIdByDisplayValue(entityName, stringValue);
					stringValue = entityId.ToString();
				}
				else {
					stringValue = id.ToString();
				}
			}
			if (new[] { "Date", "DateTime", "Time" }.Contains(optionsType)) {
				bool isDate = DateTime.TryParse(stringValue, CultureInfo.InvariantCulture, out DateTime dtValue);
				if (isDate) {
					stringValue = dtValue.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
				}
				else {
					_logger.WriteError($"SysSettings with code: {code} is not updated. Invalid date format.");
					return false;
				}
			}
			payloadValue = stringValue;
		}
		else if (optionsType.Contains("Boolean")) {
			bool isBool = bool.TryParse(value?.ToString(), out bool boolValue);
			if (!isBool) {
				_logger.WriteError($"SysSettings with code: {code} is not updated. Invalid boolean format.");
				return false;
			}
			payloadValue = boolValue;
		}
		else if (optionsType.Contains("Currency") || optionsType.Contains("Decimal")
			|| optionsType.Contains("Money") || optionsType.Contains("Float")) {
			bool isDecimal = decimal.TryParse(value?.ToString(), NumberStyles.Number,
				CultureInfo.InvariantCulture, out decimal decimalValue);
			if (!isDecimal) {
				_logger.WriteError($"SysSettings with code: {code} is not updated. Invalid decimal format.");
				return false;
			}
			payloadValue = decimalValue;
		}
		else if (optionsType.Contains("Integer")) {
			bool isInt = int.TryParse(value?.ToString(), NumberStyles.Integer,
				CultureInfo.InvariantCulture, out int intValue);
			if (!isInt) {
				_logger.WriteError($"SysSettings with code: {code} is not updated. Invalid integer format.");
				return false;
			}
			payloadValue = intValue;
		}
		else if (optionsType.Contains("Binary")) {
			// Binary sys-settings (e.g. LogoImage) are written by sending the payload as a Base64
			// string inside the same sysSettingsValues map used by every other type; the platform's
			// PostSysSettingsValues endpoint accepts it. Callers pass an already-Base64-encoded value
			// (the command layer encodes a file for CLI/MCP callers). Reading the value back is not
			// supported here — see SysSettingsCommand for the write-only rationale.
			// Validate + size-cap here so the limit holds for every write path (inline Base64 as well as a
			// file read upstream), enforced against the decoded byte count without allocating from an
			// unbounded input first.
			string base64Value = value?.ToString() ?? string.Empty;
			switch (ValidateBinaryBase64(base64Value, out int _)) {
				case Base64ValidationResult.Malformed:
					_logger.WriteError(
						$"SysSettings with code: {code} is not updated. Value is not valid Base64 " +
						"(Binary settings expect a Base64-encoded payload).");
					return false;
				case Base64ValidationResult.TooLarge:
					_logger.WriteError(
						$"SysSettings with code: {code} is not updated. Binary value exceeds the " +
						$"{MaxBinaryValueBytes:N0}-byte limit.");
					return false;
			}
			payloadValue = base64Value;
		}
		else {
			_logger.WriteError(
				$"SysSettings with code: {code} is not updated. Unsupported value-type-name '{optionsType}'.");
			return false;
		}
		string requestData = JsonSerializer.Serialize(new Dictionary<string, object> {
			["isPersonal"] = false,
			["sysSettingsValues"] = new Dictionary<string, object> { [code] = payloadValue }
		}, _jsonSerializerOptions);
		string postSysSettingsValuesUrl
			= _serviceUrlBuilder.Build("DataService/json/SyncReply/PostSysSettingsValues");
		string result = ExecuteWriteRequest(postSysSettingsValuesUrl, requestData, "updating sys-setting");
		//Issue #1378: the deserialize is wrapped, and the empty-body check folded in, so every answer
		//that is not a DataService JSON response leaves here as a diagnosed NonJsonWriteResponseException
		//rather than as a bare JsonException or a `false` that says the setting was refused.
		//It ESCAPES rather than being caught and turned into `false`, exactly like the
		//SessionRejectedException raised from the same spot already did: the two command entry points
		//(TryUpdateSysSetting) catch every exception and route it through ISysSettingFailureClassifier.Categorize, which mints
		//the correlation ID and writes ServerDetail at debug verbosity. Returning `false` instead would
		//report RefusedUpdateCause - "the setting may not exist, or the value did not match its type" -
		//for a gateway page, and the excerpt would have no sink at all. The bool contract is unchanged
		//for what it actually describes: a refusal, or a value clio itself rejects.
		UpdateSysSettingResponse response =
			DeserializeWriteResponse<UpdateSysSettingResponse>(result, "updating sys-setting");
		//NOT null-conditional: DeserializeWriteResponse guarantees a non-null response - a body that
		//parses to null is itself one of the answers it diagnoses.
		if (response.SaveResult is not null
			&& response.SaveResult.TryGetValue(code, out bool perCodeOk)
			&& perCodeOk) {
			return true;
		}
		//Issue #1333: ResponseStatus.Message is server-authored prose. It is the platform's own
		//validation text ("Column 'Name' is required"), so it cannot be replaced by a fixed sentence
		//without destroying the diagnosis - but it is scrubbed, flattened and capped before it is
		//printed, so a token, an address or an instruction-shaped sentence cannot ride out on this
		//line.
		//CONSOLE rendering, not the fenced one (PR #1374 review): this is _logger.WriteError for
		//`clio set-syssetting`, so its only reader is a person at a terminal. The fenced form is for
		//a field a model reads; printing "[untrusted-source-text begin] Column 'Name' is required.
		//[untrusted-source-text end]" for an ordinary platform validation failure has no audience
		//here and reads as clio malfunctioning.
		string errMsg = UntrustedText.ForConsole(response.ResponseStatus?.Message);
		_logger.WriteError(
			$"SysSettings with code: {code} is not updated. " +
			(errMsg is null ? "Platform reported a failed update." : errMsg));
		return false;
	}
	
	public bool CreateSysSettingIfNotExists(string optsCode, string code, string optsType){
		//The same identifier check UpdateSysSetting runs: without it an invalid code was inserted first and
		//only its value write was refused, leaving the definition behind.
		if (string.IsNullOrWhiteSpace(code) || !SysSettingCodeRegex.IsMatch(code)) {
			return false;
		}
		SysSettings sysSetting = GetSysSettingByCode(code); 
		if(sysSetting is not null) {
			return false;
		}
		InsertSysSettingResponse result = InsertSysSetting(optsCode, code, optsType);
		string text = result switch {
			{Success: true, Id: var id} when id != Guid.Empty => $"SysSettings with code: {code} created.",
			{Success: false, Id: var id} when id == Guid.Empty => $"SysSettings with code: {code} already exists.",
			{Success: false}  => $"SysSettings with code: {code} already exists.",
			{Success: true}  => $"SysSettings with code: {code} created.",
		};
		_logger.WriteInfo(text);
		return result.Success;
	}

	/// <inheritdoc cref="ISysSettingsManager.FindSchemaUIdByName" />
	public Guid? FindSchemaUIdByName(string schemaName) {
		if (string.IsNullOrWhiteSpace(schemaName)) {
			return null;
		}
		// One SysSchema row per package carries the schema, each with its own UId; only the base row is a
		// valid ReferenceSchemaUId (docs/knowledge/platform/a-sys-setting-lookup-holds-the-root-schema-uid.md).
		SysSchema sysSchema = AppDataContextFactory.GetAppDataContext(_dataProvider)
			.Models<SysSchema>()
			.Where(s => s.Name == schemaName && s.ManagerName == EntitySchemaManagerName)
			.AsEnumerable()
			.FirstOrDefault(s => !s.ExtendParent);
		return sysSchema?.UId;
	}

	/// <inheritdoc cref="ISysSettingsManager.GetSysSettingTypeByCode" />
	public (string ValueTypeName, string? ReferenceSchemaName)? GetSysSettingTypeByCode(string code) {
		if (string.IsNullOrWhiteSpace(code)) {
			return null;
		}
		SysSettings sysSetting = GetSysSettingByCode(code);
		if (sysSetting is null) {
			return null;
		}
		string referenceSchemaName = sysSetting.ReferenceSchemaUIdId != Guid.Empty
			? GetSysSchemaNameByUid(sysSetting.ReferenceSchemaUIdId)
			: null;
		return (sysSetting.ValueTypeName, referenceSchemaName);
	}

	public List<SysSettings> GetAllSysSettingsWithValues(bool includeBinary = false) {
		var models = AppDataContextFactory.GetAppDataContext(_dataProvider).Models<SysSettings>();
		var sysSettings = includeBinary
			? models.ToList()
			: models.Where(s => s.ValueTypeName != "Binary").ToList();
		var sysSettingsValues = AppDataContextFactory.GetAppDataContext(_dataProvider)
			.Models<SysSettingsValue>()
			.ToList();
		foreach(var sysSetting in sysSettings) {
			var currentSysSettingValue = sysSettingsValues
				.Where(i => i.SysSettingsId == sysSetting.Id)
				.ToList();
			sysSetting.SysSettingsValues = currentSysSettingValue;
		}
		return sysSettings;
	}

	// Platform-fixed FileSecurityMode lookup ids (constants in Terrasoft.Web.FileSecurity.FileSecurityModeProvider).
	private static readonly Guid FileSecurityModeDisabledId = new("9801C625-FAFB-4ED3-9383-C3C942A5C1E3");
	private static readonly Guid FileSecurityModeDenyListId = new("60849C6E-24B4-45DF-9AAD-2F69D419823C");
	private static readonly Guid FileSecurityModeAllowListId = new("C6CA9A2F-3A4A-4D51-B67B-DE36852CB916");

	/// <inheritdoc cref="ISysSettingsManager.TryValidateBinaryValue" />
	public bool TryValidateBinaryValue(string value, out string error) {
		switch (ValidateBinaryBase64(value, out int _)) {
			case Base64ValidationResult.Malformed:
				error = "Value is not valid Base64 (Binary settings expect a Base64-encoded payload).";
				return false;
			case Base64ValidationResult.TooLarge:
				error = $"Binary value exceeds the {MaxBinaryValueBytes:N0}-byte limit.";
				return false;
			default:
				error = null;
				return true;
		}
	}

	/// <inheritdoc cref="ISysSettingsManager.GetFileSecurityPolicy" />
	public FileSecurityPolicy GetFileSecurityPolicy() {
		// Read the authoritative All-Users value and resolve the mode fail-closed: only the explicit
		// Disabled id counts as Disabled. A missing, malformed, or unrecognized id resolves to Unknown so
		// callers refuse the Binary upload rather than silently skipping the only barrier on this path.
		string modeRaw = GetAllUsersDefaultByCode("FileSecurityMode");
		FileSecurityMode mode;
		if (!Guid.TryParse(modeRaw, out Guid modeId)) {
			mode = FileSecurityMode.Unknown;
		} else if (modeId == FileSecurityModeDisabledId) {
			mode = FileSecurityMode.Disabled;
		} else if (modeId == FileSecurityModeAllowListId) {
			mode = FileSecurityMode.AllowList;
		} else if (modeId == FileSecurityModeDenyListId) {
			mode = FileSecurityMode.DenyList;
		} else {
			mode = FileSecurityMode.Unknown;
		}
		if (mode == FileSecurityMode.Disabled) {
			return FileSecurityPolicy.DisabledPolicy;
		}
		if (mode == FileSecurityMode.Unknown) {
			return FileSecurityPolicy.UnknownPolicy;
		}
		string listCode = mode == FileSecurityMode.AllowList ? "FileExtensionsAllowList" : "FileExtensionsDenyList";
		string listRaw = GetAllUsersDefaultByCode(listCode) ?? string.Empty;
		HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase);
		foreach (string entry in listRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			extensions.Add(entry.TrimStart('.'));
		}
		// AllowFilesWithUnknownType: an unset value uses the platform default (true); a present-but-malformed
		// value is treated conservatively (false / do not allow unknown-type files).
		string allowUnknownRaw = GetAllUsersDefaultByCode("AllowFilesWithUnknownType");
		bool allowUnknown = string.IsNullOrWhiteSpace(allowUnknownRaw)
			|| (bool.TryParse(allowUnknownRaw, out bool parsed) && parsed);
		return new FileSecurityPolicy(mode, extensions, allowUnknown);
	}

	#endregion

	internal record GetSettingRequestData(string Code);

	internal record InsertSysSettingRequest(Guid Id, string Name, string Code, string ValueTypeName, bool IsCacheable);

	public record InsertSysSettingResponse([property: JsonPropertyName("responseStatus")]
		ResponseStatus ResponseStatus,
		[property: JsonPropertyName("id")] Guid Id,
		[property: JsonPropertyName("rowsAffected")]
		int RowsAffected,
		[property: JsonPropertyName("nextPrcElReady")]
		bool NextPrcElReady,
		[property: JsonPropertyName("success")]
		bool Success);

	public record ResponseStatus([property: JsonPropertyName("ErrorCode")]
		string ErrorCode,
		[property: JsonPropertyName("Message")]
		string Message,
		[property: JsonPropertyName("Errors")] object[] Errors);

}

public sealed class TextSetting : CreatioSysSetting
{

	#region Constructors: Public

	public TextSetting(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public TextSetting(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Text";

	#endregion

}

public sealed class ShortText : CreatioSysSetting
{

	#region Constructors: Public

	public ShortText(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public ShortText(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "ShortText";

	#endregion

}

public sealed class MediumText : CreatioSysSetting
{

	#region Constructors: Public

	public MediumText(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public MediumText(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "MediumText";

	#endregion

}

public sealed class LongText : CreatioSysSetting
{

	#region Constructors: Public

	public LongText(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public LongText(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "LongText";

	#endregion

}

public sealed class SecureText : CreatioSysSetting
{

	#region Constructors: Public

	public SecureText(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public SecureText(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "SecureText";

	#endregion

}

public sealed class MaxSizeText : CreatioSysSetting
{

	#region Constructors: Public

	public MaxSizeText(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public MaxSizeText(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "MaxSizeText";

	#endregion

}

public sealed class CBoolean : CreatioSysSetting
{

	#region Constructors: Public

	public CBoolean(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CBoolean(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Boolean";

	#endregion

}

public sealed class CDateTime : CreatioSysSetting
{

	#region Constructors: Public

	public CDateTime(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CDateTime(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "DateTime";

	#endregion

}

public sealed class CTime : CreatioSysSetting
{

	#region Constructors: Public

	public CTime(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CTime(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Time";

	#endregion

}

public sealed class CDate : CreatioSysSetting
{

	#region Constructors: Public

	public CDate(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CDate(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Date";

	#endregion

}

public sealed class CInteger : CreatioSysSetting
{

	#region Constructors: Public

	public CInteger(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CInteger(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Integer";

	#endregion

}

public sealed class CCurrency : CreatioSysSetting
{

	#region Constructors: Public

	public CCurrency(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CCurrency(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Money";

	#endregion

}

public sealed class CDecimal : CreatioSysSetting
{

	#region Constructors: Public

	public CDecimal(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CDecimal(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Float";

	#endregion

}

public sealed class Lookup : CreatioSysSetting
{

	#region Constructors: Public

	public Lookup(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public Lookup(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Lookup";

	#endregion

}

public sealed class CBinary : CreatioSysSetting
{

	#region Constructors: Public

	public CBinary(string name, string code, string value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	public CBinary(string name, string code, object value, bool isCacheable, string description, bool isPersonal)
		: base(name, code, value, isCacheable, description, isPersonal){ }

	#endregion

	#region Properties: Public

	public override string ValueTypeName => "Binary";

	#endregion

}

public abstract class CreatioSysSetting
{

	#region Fields: Private

	private static readonly JsonSerializerOptions JsonSerializerOptions = new() {
		WriteIndented = false,
		AllowTrailingCommas = false,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	#endregion

	#region Properties: Public

	[JsonPropertyName("valueTypeName")]
	public abstract string ValueTypeName { get; }

	[JsonPropertyName("code")]
	public string Code { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("isCacheable")]
	public bool IsCacheable { get; set; }

	[JsonPropertyName("isPersonal")]
	public bool IsPersonal { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("value")]
	public string Value { get; set; }

	[JsonPropertyName("referenceSchemaUId")]
	public Guid? ReferenceSchemaUId { get; set; }

	#endregion

	#region Methods: Public

	public override string ToString() => JsonSerializer.Serialize(this, JsonSerializerOptions);

	#endregion

	private protected CreatioSysSetting(string name, string code, string value, bool isCacheable, string description,
		bool isPersonal){
		Name = name;
		Code = code;
		Value = value;
		IsCacheable = isCacheable;
		Description = description;
		IsPersonal = isPersonal;
	}

	private protected CreatioSysSetting(string name, string code, object value, bool isCacheable, string description,
		bool isPersonal){
		Name = name;
		Code = code;
		Value = value.ToString();
		IsCacheable = isCacheable;
		Description = description;
		IsPersonal = isPersonal;
	}

}
