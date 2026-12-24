using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Clio.Command.EntitySchemaDesigner;

namespace Clio.Common.EntitySchema;

/// <summary>
/// Reads rich runtime entity schema payloads by schema name through the RuntimeEntitySchemaRequest endpoint.
/// </summary>
public interface IRuntimeEntitySchemaReader {
	/// <summary>
	/// Loads the runtime schema for the requested entity schema name.
	/// </summary>
	/// <param name="schemaName">Creatio entity schema name.</param>
	/// <returns>A rich runtime schema result with schema-level and column-level metadata.</returns>
	RuntimeEntitySchemaResult GetByName(string schemaName);

	/// <summary>Loads the effective schema with an explicit HTTP timeout in milliseconds and no retries.</summary>
	RuntimeEntitySchemaResult GetByName(string schemaName, int requestTimeoutMilliseconds);

	/// <summary>
	/// Loads the effective schema with its captions and descriptions in <paramref name="cultureName"/>, falling back
	/// to <c>en-US</c> and then to any culture that has a value. The other overloads start at <c>en-US</c>.
	/// </summary>
	/// <param name="schemaName">Creatio entity schema name.</param>
	/// <param name="requestTimeoutMilliseconds">HTTP timeout in milliseconds.</param>
	/// <param name="cultureName">Preferred culture, for example <c>uk-UA</c>.</param>
	/// <param name="resolveCopiedTitles">
	/// Whether the schema's own title and description skip a value in <paramref name="cultureName"/> that the site
	/// copied from the parent schema for the <c>en-US</c> one, which can cost one read of the parent; see
	/// <see cref="InheritedSchemaTitle"/>. A caller that uses only column titles turns it off.
	/// </param>
	/// <returns>A rich runtime schema result with schema-level and column-level metadata.</returns>
	RuntimeEntitySchemaResult GetByName(string schemaName, int requestTimeoutMilliseconds, string cultureName,
		bool resolveCopiedTitles = true);

	/// <summary>
	/// Reads the titles and descriptions a schema stores in every culture, by its UId. One request, no retries.
	/// </summary>
	/// <param name="schemaUId">Creatio entity schema UId.</param>
	/// <param name="requestTimeoutMilliseconds">HTTP timeout in milliseconds.</param>
	/// <returns>
	/// The titles, or <c>null</c> when the read fails the way a best-effort read may; an expired session still throws.
	/// </returns>
	RuntimeEntitySchemaTitles? TryGetTitlesByUId(Guid schemaUId, int requestTimeoutMilliseconds);
}

/// <summary>
/// Rich runtime entity schema metadata returned by the shared by-name runtime reader.
/// </summary>
/// <param name="UId">Runtime schema identifier.</param>
/// <param name="Name">Runtime schema name.</param>
/// <param name="PrimaryColumnUId">Primary column identifier.</param>
/// <param name="PrimaryDisplayColumnName">Resolved primary display column name.</param>
/// <param name="PrimaryDisplayColumnUId">Primary display column identifier when exposed by the runtime schema.</param>
/// <param name="Columns">Complete runtime column set without inherited filtering.</param>
/// <param name="Caption">Resolved localized schema caption.</param>
/// <param name="Description">Resolved localized schema description.</param>
/// <param name="ParentUId">Parent schema identifier when the schema extends another schema.</param>
/// <param name="ExtendParent">Whether the schema replaces (extends) its parent schema.</param>
/// <param name="IsDBView">Whether the schema is materialized as a database view.</param>
/// <param name="IsTrackChangesInDB">Whether DB change tracking is enabled for the schema.</param>
/// <param name="IsVirtual">Whether the schema is virtual (not persisted to the database).</param>
/// <param name="ShowInAdvancedMode">Whether the schema is shown only in advanced mode.</param>
/// <param name="AdministratedByOperations">
/// Whether the schema is administered by operations, or <c>null</c> when the runtime payload does not say.
/// </param>
/// <param name="AdministratedByColumns">
/// Whether the schema is administered by columns, or <c>null</c> when the runtime payload does not say.
/// </param>
/// <param name="AdministratedByRecords">
/// Whether the schema is administered by records, or <c>null</c> when the runtime payload does not say.
/// </param>
/// <param name="PrimaryColorColumnName">
/// Resolved color column name (the column Freedom UI colors records from), or <c>null</c> when the schema has none
/// or the runtime payload does not expose it.
/// </param>
public sealed record RuntimeEntitySchemaResult(
	Guid UId,
	string Name,
	Guid PrimaryColumnUId,
	string? PrimaryDisplayColumnName,
	Guid? PrimaryDisplayColumnUId,
	IReadOnlyList<RuntimeEntitySchemaColumnResult> Columns,
	string? Caption = null,
	string? Description = null,
	Guid? ParentUId = null,
	bool ExtendParent = false,
	bool IsDBView = false,
	bool IsTrackChangesInDB = false,
	bool IsVirtual = false,
	bool ShowInAdvancedMode = false,
	bool? AdministratedByOperations = null,
	bool? AdministratedByColumns = null,
	bool? AdministratedByRecords = null,
	string? PrimaryColorColumnName = null
);

/// <summary>
/// Rich runtime column metadata returned by the shared by-name runtime reader.
/// </summary>
/// <param name="UId">Runtime column identifier.</param>
/// <param name="Name">Runtime column name.</param>
/// <param name="Caption">Resolved localized caption.</param>
/// <param name="Description">Resolved localized description.</param>
/// <param name="DataValueType">Creatio runtime data-value-type identifier.</param>
/// <param name="IsRequired">Whether the runtime column is required.</param>
/// <param name="IsInherited">Whether the runtime column is inherited from a parent schema.</param>
/// <param name="ReferenceSchemaName">Optional lookup reference schema name.</param>
/// <param name="IsIndexed">Whether the runtime column is indexed in the database.</param>
/// <param name="IsValueCloneable">Whether the runtime column value can be cloned.</param>
/// <param name="DefaultValue">Runtime default-value metadata when configured.</param>
/// <param name="IsSimpleLookup">Whether the runtime column is a simple lookup.</param>
/// <param name="IsCascade">Whether the runtime lookup uses cascade deletion.</param>
/// <param name="IsMultilineText">Whether the runtime text column is multiline.</param>
/// <param name="IsAccentInsensitive">Whether text comparisons are accent insensitive.</param>
/// <param name="IsMasked">Whether the runtime column value is masked.</param>
/// <param name="IsFormatValidated">Whether the runtime column validates its format.</param>
/// <param name="UseSeconds">Whether the runtime date/time column includes seconds.</param>
/// <param name="UsageType">Creatio runtime column usage-type identifier.</param>
public sealed record RuntimeEntitySchemaColumnResult(
	Guid UId,
	string Name,
	string? Caption,
	string? Description,
	int DataValueType,
	bool IsRequired,
	bool IsInherited,
	string? ReferenceSchemaName,
	bool IsIndexed = false,
	bool IsValueCloneable = false,
	RuntimeEntitySchemaDefaultValueResult? DefaultValue = null,
	bool IsSimpleLookup = false,
	bool IsCascade = false,
	bool IsMultilineText = false,
	bool IsAccentInsensitive = false,
	bool IsMasked = false,
	bool IsFormatValidated = false,
	bool UseSeconds = false,
	int UsageType = 0
);

/// <summary>
/// Runtime default-value metadata exposed for an entity schema column.
/// </summary>
/// <param name="ValueSourceType">Creatio default-value source identifier.</param>
/// <param name="Value">Scalar default value when the source uses one.</param>
/// <param name="ValueSource">Settings or system-value source identifier.</param>
/// <param name="SequencePrefix">Static prefix for sequence defaults.</param>
/// <param name="SequenceNumberOfChars">Number of numeric characters in a sequence default.</param>
public sealed record RuntimeEntitySchemaDefaultValueResult(
	int ValueSourceType,
	JsonElement Value,
	string? ValueSource,
	string? SequencePrefix,
	int SequenceNumberOfChars);

internal sealed class RuntimeEntitySchemaReader(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder)
	: IRuntimeEntitySchemaReader {

	// The schema itself is read by name; a read by UId serves only the parent's titles. It does not replace the
	// by-UId designer path used by RemoteEntitySchemaDesignerClient.
	public RuntimeEntitySchemaResult GetByName(string schemaName) => GetByName(schemaName, System.Threading.Timeout.Infinite);

	public RuntimeEntitySchemaResult GetByName(string schemaName, int requestTimeoutMilliseconds) =>
		Read(applicationClient, serviceUrlBuilder, schemaName, requestTimeoutMilliseconds);

	public RuntimeEntitySchemaResult GetByName(string schemaName, int requestTimeoutMilliseconds, string cultureName,
		bool resolveCopiedTitles = true) {
		RuntimeEntitySchemaPayloadDto schema = ReadByName(applicationClient, serviceUrlBuilder, schemaName,
			requestTimeoutMilliseconds);
		if (!resolveCopiedTitles) {
			return Map(schema, schemaName, cultureName, cultureName, cultureName);
		}
		(string captionCulture, string descriptionCulture) = InheritedSchemaTitle.ResolveCultures(
			ToCultureMap(schema.Caption), ToCultureMap(schema.Description), schema.ExtendParent, schema.ParentUId,
			cultureName, parentUId => TryGetTitlesByUId(parentUId, requestTimeoutMilliseconds));
		return Map(schema, schemaName, cultureName, captionCulture, descriptionCulture);
	}

	// The parent's titles only refine a schema's own, so a failed read must not fail the schema read.
	public RuntimeEntitySchemaTitles? TryGetTitlesByUId(Guid schemaUId, int requestTimeoutMilliseconds) {
		try {
			RuntimeEntitySchemaPayloadDto schema = ReadPayload(applicationClient, serviceUrlBuilder,
				new RuntimeEntitySchemaByUIdRequestDto(schemaUId), schemaUId.ToString(), requestTimeoutMilliseconds);
			return new RuntimeEntitySchemaTitles(ToCultureMap(schema.Caption), ToCultureMap(schema.Description));
		}
		catch (Exception exception) when (BestEffortReadFailure.Is(exception)) {
			return null;
		}
	}

	/// <summary>
	/// The by-name read itself, for a caller that already holds the client and URL builder of its target per call
	/// (the OData write read-back), so it reads the same environment without resolving a second container.
	/// One request, no retries.
	/// </summary>
	/// <exception cref="InvalidOperationException">The name is empty or Creatio did not return the schema.</exception>
	internal static RuntimeEntitySchemaResult Read(IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder, string schemaName, int requestTimeoutMilliseconds) {
		RuntimeEntitySchemaPayloadDto schema = ReadByName(applicationClient, serviceUrlBuilder, schemaName,
			requestTimeoutMilliseconds);
		string english = EntitySchemaDesignerSupport.DefaultCultureName;
		return Map(schema, schemaName, english, english, english);
	}

	private static RuntimeEntitySchemaPayloadDto ReadByName(IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder, string schemaName, int requestTimeoutMilliseconds) {
		if (string.IsNullOrWhiteSpace(schemaName)) {
			throw new InvalidOperationException("Schema name is required.");
		}
		return ReadPayload(applicationClient, serviceUrlBuilder, new RuntimeEntitySchemaRequestDto(schemaName),
			schemaName, requestTimeoutMilliseconds);
	}

	// The name of the exception the service throws when the schema manager does not hold the schema.
	private const string SchemaNotFoundErrorCode = "ItemNotFoundException";

	private static RuntimeEntitySchemaPayloadDto ReadPayload<TRequest>(IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder, TRequest request, string schemaLabel, int requestTimeoutMilliseconds) {
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest);
		string requestBody = JsonSerializer.Serialize(request, RuntimeEntitySchemaJson.RequestOptions);
		string responseJson = applicationClient.ExecutePostRequest(url, requestBody, requestTimeoutMilliseconds, 1, 1);
		RuntimeEntitySchemaResponseDto? response = JsonSerializer.Deserialize<RuntimeEntitySchemaResponseDto>(
			responseJson,
			RuntimeEntitySchemaJson.Options);
		if (response?.Success == true && response.Schema is not null) {
			return response.Schema;
		}
		string message = response?.ErrorInfo?.Message ?? $"Runtime schema '{schemaLabel}' was not returned by Creatio.";
		throw response?.ErrorInfo is null || response.ErrorInfo.ErrorCode == SchemaNotFoundErrorCode
			? new RuntimeEntitySchemaNotFoundException(message)
			: new InvalidOperationException(message);
	}

	/// <summary>
	/// Maps a runtime payload; column titles follow <paramref name="cultureName"/>, the schema's own title and
	/// description the cultures resolved for them.
	/// </summary>
	private static RuntimeEntitySchemaResult Map(RuntimeEntitySchemaPayloadDto schema, string schemaName,
		string cultureName, string captionCultureName, string descriptionCultureName) {
		List<RuntimeEntitySchemaColumnResult> columns = schema.Columns?.Items?.Values
			.Select(column => new RuntimeEntitySchemaColumnResult(
				column.UId,
				column.Name,
				GetLocalizedValue(column.Caption, cultureName),
				GetLocalizedValue(column.Description, cultureName),
				column.DataValueType,
				column.IsRequired,
				column.IsInherited,
				column.ReferenceSchemaName,
				column.IsIndexed,
				column.IsValueCloneable,
				MapDefaultValue(column.DefValue),
				column.IsSimpleLookup,
				column.IsCascade,
				column.IsMultilineText,
				column.IsAccentInsensitive,
				column.IsValueMasked || column.IsMasked,
				column.IsFormatValidated,
				column.UseSeconds,
				column.UsageType))
			.OrderBy(column => column.Name, StringComparer.OrdinalIgnoreCase)
			.ToList() ?? [];

		return new RuntimeEntitySchemaResult(
			schema.UId,
			string.IsNullOrWhiteSpace(schema.Name) ? schemaName.Trim() : schema.Name,
			schema.PrimaryColumnUId,
			ResolvePrimaryDisplayColumnName(schema, columns),
			schema.PrimaryDisplayColumnUId,
			columns,
			Caption: GetLocalizedValue(schema.Caption, captionCultureName),
			Description: GetLocalizedValue(schema.Description, descriptionCultureName),
			ParentUId: schema.ParentUId == Guid.Empty ? null : schema.ParentUId,
			ExtendParent: schema.ExtendParent,
			IsDBView: schema.IsDBView,
			IsTrackChangesInDB: schema.IsTrackChangesInDB,
			IsVirtual: schema.IsVirtual,
			ShowInAdvancedMode: schema.ShowInAdvancedMode,
			AdministratedByOperations: schema.AdministratedByOperations,
			AdministratedByColumns: schema.AdministratedByColumns,
			AdministratedByRecords: schema.AdministratedByRecords,
			PrimaryColorColumnName: ResolveColumnName(
				schema.PrimaryColorColumnName, schema.PrimaryColorColumnUId, columns));
	}

	private static RuntimeEntitySchemaDefaultValueResult? MapDefaultValue(
		RuntimeEntitySchemaDefaultValueDto? defaultValue) {
		return defaultValue is null
			? null
			: new RuntimeEntitySchemaDefaultValueResult(
				defaultValue.ValueSourceType,
				defaultValue.Value,
				defaultValue.ValueSource,
				defaultValue.SequencePrefix,
				defaultValue.SequenceNumberOfChars);
	}

	private static string? ResolvePrimaryDisplayColumnName(
		RuntimeEntitySchemaPayloadDto schema,
		IReadOnlyList<RuntimeEntitySchemaColumnResult> columns) =>
		ResolveColumnName(schema.PrimaryDisplayColumnName, schema.PrimaryDisplayColumnUId, columns);

	/// <summary>
	/// Resolves a schema-level column reference that the runtime payload may expose by name, by UId, or not at all:
	/// the explicit name wins, otherwise the UId is matched against the runtime columns, otherwise <c>null</c>.
	/// </summary>
	private static string? ResolveColumnName(
		string? columnName,
		Guid? columnUId,
		IReadOnlyList<RuntimeEntitySchemaColumnResult> columns) {
		if (!string.IsNullOrWhiteSpace(columnName)) {
			return columnName;
		}

		if (columnUId is not Guid uId || uId == Guid.Empty) {
			return null;
		}

		return columns.FirstOrDefault(column => column.UId == uId)?.Name;
	}

	private static string? GetLocalizedValue(JsonElement localizedValue, string cultureName) {
		if (localizedValue.ValueKind == JsonValueKind.String) {
			return localizedValue.GetString();
		}

		if (localizedValue.ValueKind != JsonValueKind.Object) {
			return null;
		}

		return GetCultureText(localizedValue, cultureName)
			?? GetCultureText(localizedValue, EntitySchemaDesignerSupport.DefaultCultureName)
			?? localizedValue.EnumerateObject().Select(property => GetText(property.Value)).FirstOrDefault(text => text is not null);
	}

	private static IReadOnlyDictionary<string, string> ToCultureMap(JsonElement localizedValue) =>
		InheritedSchemaTitle.ToCultureMap(localizedValue.ValueKind == JsonValueKind.Object
			? localizedValue.EnumerateObject()
				.Select(property => new KeyValuePair<string, string>(property.Name, GetText(property.Value)))
			: []);

	private static string? GetCultureText(JsonElement localizedValue, string cultureName) =>
		TryGetPropertyIgnoreCase(localizedValue, cultureName, out JsonElement value) ? GetText(value) : null;

	private static string? GetText(JsonElement value) =>
		value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

	private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement property) {
		if (element.ValueKind != JsonValueKind.Object) {
			property = default;
			return false;
		}

		foreach (JsonProperty candidate in element.EnumerateObject()) {
			if (string.Equals(candidate.Name, propertyName, StringComparison.OrdinalIgnoreCase)) {
				property = candidate.Value;
				return true;
			}
		}

		property = default;
		return false;
	}

	private static class RuntimeEntitySchemaJson {
		internal static readonly JsonSerializerOptions Options = new() {
			PropertyNameCaseInsensitive = true
		};

		internal static readonly JsonSerializerOptions RequestOptions = new() {
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
		};
	}

	private sealed record RuntimeEntitySchemaResponseDto(
		bool Success,
		RuntimeEntitySchemaPayloadDto? Schema,
		RuntimeEntitySchemaErrorInfoDto? ErrorInfo);

	private sealed record RuntimeEntitySchemaRequestDto(string Name);

	private sealed record RuntimeEntitySchemaByUIdRequestDto(
		[property: System.Text.Json.Serialization.JsonPropertyName("uId")] Guid UId);

	private sealed record RuntimeEntitySchemaErrorInfoDto(string? Message, string? ErrorCode);

	private sealed record RuntimeEntitySchemaPayloadDto(
		RuntimeEntitySchemaColumnsDto? Columns,
		Guid PrimaryColumnUId,
		Guid UId,
		string Name,
		JsonElement Caption,
		JsonElement Description,
		Guid ParentUId,
		bool ExtendParent,
		bool IsDBView,
		bool IsTrackChangesInDB,
		bool IsVirtual,
		bool ShowInAdvancedMode,
		bool? AdministratedByOperations,
		bool? AdministratedByColumns,
		bool? AdministratedByRecords,
		string? PrimaryDisplayColumnName,
		Guid? PrimaryDisplayColumnUId,
		string? PrimaryColorColumnName = null,
		Guid? PrimaryColorColumnUId = null);

	private sealed record RuntimeEntitySchemaColumnsDto(
		Dictionary<string, RuntimeEntitySchemaColumnDto> Items);

	private sealed record RuntimeEntitySchemaColumnDto(
		Guid UId,
		string Name,
		JsonElement Caption,
		JsonElement Description,
		int DataValueType,
		bool IsRequired,
		bool IsInherited,
		bool IsIndexed,
		string? ReferenceSchemaName,
		bool IsValueCloneable = false,
		RuntimeEntitySchemaDefaultValueDto? DefValue = null,
		bool IsSimpleLookup = false,
		bool IsCascade = false,
		bool IsMultilineText = false,
		bool IsAccentInsensitive = false,
		bool IsValueMasked = false,
		bool IsMasked = false,
		bool IsFormatValidated = false,
		bool UseSeconds = false,
		int UsageType = 0);

	private sealed record RuntimeEntitySchemaDefaultValueDto(
		int ValueSourceType,
		JsonElement Value,
		string? ValueSource,
		string? SequencePrefix,
		int SequenceNumberOfChars);
}
