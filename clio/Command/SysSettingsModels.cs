using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clio.Command;

/// <summary>
/// Request payload for the get-sys-setting MCP tool: identifies the environment and the sys-setting code to read.
/// </summary>
public sealed record GetSysSettingArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,
	[property: JsonPropertyName("code")]
	[property: Description("Sys-setting code (e.g., 'SchemaNamePrefix').")]
	[property: Required]
	string Code);

/// <summary>
/// Structured response of the get-sys-setting MCP tool: echoes the requested code, returns the All-Users
/// default value (empty when the setting is unknown or has no All-Users row), and carries an optional
/// error message on failure.
/// On failure the envelope also carries <c>error-category</c>, <c>cause</c>, <c>recovery-action</c>
/// and <c>correlation-id</c> (issue #1329); <c>error</c> keeps its historic single-line text.
/// A setting that exists also returns its definition (ENG-108502): <c>id</c>, <c>name</c>, <c>description</c>,
/// <c>value-type-name</c>, <c>reference-schema-name</c> and the three flags. They are absent for an unknown code.
/// </summary>
public sealed record SysSettingGetResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("value")] string Value,
	[property: JsonPropertyName("error")] string? Error = null,
	[property: JsonPropertyName("error-category")] string? ErrorCategory = null,
	[property: JsonPropertyName("cause")] string? Cause = null,
	[property: JsonPropertyName("recovery-action")] string? RecoveryAction = null,
	[property: JsonPropertyName("correlation-id")] string? CorrelationId = null,
	[property: JsonPropertyName("id")] Guid? Id = null,
	[property: JsonPropertyName("name")] string? Name = null,
	[property: JsonPropertyName("description")] string? Description = null,
	[property: JsonPropertyName("value-type-name")] string? ValueTypeName = null,
	[property: JsonPropertyName("reference-schema-name")] string? ReferenceSchemaName = null,
	[property: JsonPropertyName("is-cacheable")] bool? IsCacheable = null,
	[property: JsonPropertyName("is-personal")] bool? IsPersonal = null,
	[property: JsonPropertyName("is-ssp-available")] bool? IsSSPAvailable = null);

/// <summary>
/// Request payload for the list-sys-settings MCP tool: identifies the environment whose sys-setting catalog should be returned.
/// </summary>
public sealed record ListSysSettingsArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName);

/// <summary>
/// Structured response of the list-sys-settings MCP tool: catalog of sys-settings filtered to the supported surface
/// (Binary entries are excluded; SecureText values are masked). Carries an optional error message on failure.
/// On failure the envelope also carries <c>error-category</c>, <c>cause</c>, <c>recovery-action</c>
/// and <c>correlation-id</c> (issue #1329); <c>error</c> keeps its historic single-line text.
/// </summary>
public sealed record SysSettingsListResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("settings")] SysSettingItem[] Settings,
	[property: JsonPropertyName("error")] string? Error = null,
	[property: JsonPropertyName("error-category")] string? ErrorCategory = null,
	[property: JsonPropertyName("cause")] string? Cause = null,
	[property: JsonPropertyName("recovery-action")] string? RecoveryAction = null,
	[property: JsonPropertyName("correlation-id")] string? CorrelationId = null);

/// <summary>
/// Per-setting row returned by list-sys-settings. The <c>Value</c> field carries the All-Users default formatted by type;
/// for SecureText settings the value is masked to <c>"***"</c> so the catalog cannot be used to harvest secrets.
/// </summary>
public sealed record SysSettingItem(
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("value-type-name")] string ValueTypeName,
	[property: JsonPropertyName("value")] string Value,
	[property: JsonPropertyName("is-cacheable")] bool IsCacheable,
	[property: JsonPropertyName("is-personal")] bool IsPersonal);

/// <summary>
/// Request payload for the create-sys-setting MCP tool. Requires environment, code, display name, and value-type-name;
/// for <c>Lookup</c> settings <see cref="ReferenceSchemaName"/> is also required. Optional <see cref="Value"/> is applied
/// via the underlying update path after the row is created.
/// </summary>
public sealed record CreateSysSettingArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,
	[property: JsonPropertyName("code")]
	[property: Description("Sys-setting code (unique).")]
	[property: Required]
	string Code,
	[property: JsonPropertyName("name")]
	[property: Description("Display name of the sys-setting.")]
	[property: Required]
	string Name,
	[property: JsonPropertyName("value-type-name")]
	[property: Description("Value type. Creatio internal name: Text, ShortText, MediumText, LongText, SecureText, MaxSizeText, Boolean, DateTime, Date, Time, Integer, Money, Float, Lookup, Binary. Aliases: Currency = Money, Decimal = Float. Binary settings (a value stored as blob data, such as the logo) are write-only through MCP: set the value with update-sys-setting using value-file-path; MCP does not read the blob back (the CLI get-syssetting returns the raw Base64).")]
	[property: Required]
	string ValueTypeName,
	[property: JsonPropertyName("value")]
	[property: Description("Optional initial All-Users default value. When provided, applied via update-sys-setting after creation.")]
	string? Value = null,
	[property: JsonPropertyName("description")]
	[property: Description("Optional description text.")]
	string? Description = null,
	[property: JsonPropertyName("is-cacheable")]
	[property: Description("Whether the setting is cacheable. Defaults to true.")]
	bool? IsCacheable = null,
	[property: JsonPropertyName("is-personal")]
	[property: Description("Whether the setting stores per-user values. Defaults to false.")]
	bool? IsPersonal = null,
	[property: JsonPropertyName("reference-schema-name")]
	[property: Description("Entity schema name for the lookup target. Required when value-type-name is 'Lookup' (e.g., 'Contact', 'UsrPhoneFormat').")]
	string? ReferenceSchemaName = null);

/// <summary>
/// Structured response of the create-sys-setting MCP tool: echoes the resulting code and value-type-name,
/// reports the assigned value, and surfaces an optional error on failure or an optional partial-success
/// warning when the row was created but the initial value could not be applied.
/// On failure the envelope also carries <c>error-category</c>, <c>cause</c>, <c>recovery-action</c>
/// and <c>correlation-id</c> (issue #1329); <c>error</c> keeps its historic single-line text.
/// </summary>
public sealed record SysSettingCreateResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("value-type-name")] string ValueTypeName,
	[property: JsonPropertyName("value")] string? Value = null,
	[property: JsonPropertyName("error")] string? Error = null,
	[property: JsonPropertyName("warning")] string? Warning = null,
	[property: JsonPropertyName("error-category")] string? ErrorCategory = null,
	[property: JsonPropertyName("cause")] string? Cause = null,
	[property: JsonPropertyName("recovery-action")] string? RecoveryAction = null,
	[property: JsonPropertyName("correlation-id")] string? CorrelationId = null);

/// <summary>
/// Request payload for the update-sys-setting MCP tool. <see cref="ValueTypeName"/> is a fallback used only when
/// the setting cannot be located on the target environment so the platform can still receive the value with a typed shape.
/// </summary>
public sealed record UpdateSysSettingArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,
	[property: JsonPropertyName("code")]
	[property: Description("Existing sys-setting code.")]
	[property: Required]
	string Code,
	[property: JsonPropertyName("value")]
	[property: Description("New value. Must match the setting's value-type-name (booleans, decimals, integers, ISO date/time, or a Guid/display-name for Lookup). For a Binary setting this is the raw Base64 payload. Provide either 'value' or 'value-file-path', not both. Optional only because 'value-file-path' is an alternative source.")]
	string? Value = null,
	[property: JsonPropertyName("value-type-name")]
	[property: Description("Optional explicit value-type-name. Used as a fallback when the setting cannot be located on the target environment.")]
	string? ValueTypeName = null,
	[property: JsonPropertyName("value-file-path")]
	[property: Description("Local file path whose bytes clio reads and Base64-encodes into the value. Use this (instead of inline 'value') for Binary settings (blob data, such as the logo) so the blob stays on disk and never travels through the tool-call arguments. Mutually exclusive with 'value'.")]
	string? ValueFilePath = null);

/// <summary>
/// Structured response of the update-sys-setting MCP tool: echoes the requested code and returns the assigned
/// value (read back from the All-Users default after a successful write) or an error message on failure.
/// On failure the envelope also carries <c>error-category</c>, <c>cause</c>, <c>recovery-action</c>
/// and <c>correlation-id</c> (issue #1329); <c>error</c> keeps its historic single-line text.
/// </summary>
public sealed record SysSettingUpdateResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("value")] string? Value = null,
	[property: JsonPropertyName("error")] string? Error = null,
	[property: JsonPropertyName("error-category")] string? ErrorCategory = null,
	[property: JsonPropertyName("cause")] string? Cause = null,
	[property: JsonPropertyName("recovery-action")] string? RecoveryAction = null,
	[property: JsonPropertyName("correlation-id")] string? CorrelationId = null);

/// <summary>
/// Request payload for the update-sys-setting-definition MCP tool and CLI verb. Only the properties given are
/// changed; the value is never changed.
/// </summary>
/// <remarks>
/// Properties the tool refuses to change (value type, code, Lookup target, portal flag, value) are not in the
/// schema. They arrive in <see cref="ExtensionData"/>, where the command maps each to its own refusal and any
/// other key to the unknown-argument refusal.
/// </remarks>
public sealed record UpdateSysSettingDefinitionArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,
	[property: JsonPropertyName("code")]
	[property: Description("Code of an existing sys-setting. Letters, digits and underscore, starting with a letter.")]
	[property: Required]
	string Code,
	[property: JsonPropertyName("name")]
	[property: Description("New display name, written in the connected user's profile culture. Omit to keep it; blank is refused.")]
	string? Name = null,
	[property: JsonPropertyName("description")]
	[property: Description("New description, written in the connected user's profile culture. Omit to keep it; an empty string clears it.")]
	string? Description = null,
	[property: JsonPropertyName("is-cacheable")]
	[property: Description("New caching flag. Omit to keep it. true is refused for Binary, LongText, MaxSizeText, SecureText, Date, Time and DateTime settings that are not cached now.")]
	bool? IsCacheable = null,
	[property: JsonPropertyName("is-personal")]
	[property: Description("New 'save value for current user' flag. Omit to keep it.")]
	bool? IsPersonal = null,
	[property: JsonPropertyName("dry-run")]
	[property: Description("When true, returns the preview (merged after, changed, facts, warnings) and writes nothing. Default false.")]
	bool? DryRun = null) {

	/// <summary>Keys outside the schema; the command refuses every one it holds.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// A system setting's definition as update-sys-setting-definition reports it.
/// </summary>
/// <param name="Name">The name in the connected user's culture.</param>
/// <param name="Description">The description in the connected user's culture; empty when none.</param>
/// <param name="ValueTypeName">The value type.</param>
/// <param name="ReferenceSchemaName">The Lookup's entity schema; <see langword="null"/> for other types.</param>
/// <param name="IsCacheable">The caching flag.</param>
/// <param name="IsPersonal">The "save value for current user" flag.</param>
/// <param name="IsSSPAvailable">The "allow reading for portal users" flag.</param>
public sealed record SysSettingDefinitionView(
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("description")] string Description,
	[property: JsonPropertyName("value-type-name")] string ValueTypeName,
	[property: JsonPropertyName("reference-schema-name")] string? ReferenceSchemaName,
	[property: JsonPropertyName("is-cacheable")] bool IsCacheable,
	[property: JsonPropertyName("is-personal")] bool IsPersonal,
	[property: JsonPropertyName("is-ssp-available")] bool IsSSPAvailable);

/// <summary>
/// A note on a successful update-sys-setting-definition call that the caller should act on or pass to the user.
/// </summary>
/// <param name="Kind">One of the fixed kinds of <see cref="SysSettingDefinitionWarningKinds"/>.</param>
/// <param name="Message">Fixed clio text, with only identifiers filled in.</param>
public sealed record SysSettingDefinitionWarning(
	[property: JsonPropertyName("kind")] string Kind,
	[property: JsonPropertyName("message")] string Message);

/// <summary>
/// A package data binding that ships the setting's definition row.
/// </summary>
/// <param name="Package">The package that holds the binding.</param>
/// <param name="Binding">The binding name.</param>
/// <param name="Editable">Whether the package can be changed on this environment (installed from source control
/// and maintained by this environment's maintainer).</param>
/// <param name="Unverified">Whether the binding's data could not be read, so it may not ship this setting.</param>
public sealed record SysSettingBindingView(
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("binding")] string Binding,
	[property: JsonPropertyName("editable")] bool Editable,
	[property: JsonPropertyName("unverified")] bool Unverified);

/// <summary>
/// Structured response of update-sys-setting-definition.
/// </summary>
/// <remarks>
/// <see cref="Success"/> is <see langword="true"/> for the statuses <c>updated</c>, <c>no-change</c> and
/// <c>preview</c>. Every other status is a refusal or a failure and carries the sys-setting failure envelope
/// (<c>error</c>, <c>error-category</c>, <c>cause</c>, <c>recovery-action</c>, <c>correlation-id</c>).
/// </remarks>
public sealed record SysSettingDefinitionUpdateResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("status")] string Status,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("id")] Guid? Id = null,
	[property: JsonPropertyName("changed")] IReadOnlyList<string>? Changed = null,
	[property: JsonPropertyName("before")] SysSettingDefinitionView? Before = null,
	[property: JsonPropertyName("after")] SysSettingDefinitionView? After = null,
	[property: JsonPropertyName("value-unchanged")] bool? ValueUnchanged = null,
	[property: JsonPropertyName("user-or-role-value-count")] int? UserOrRoleValueCount = null,
	[property: JsonPropertyName("duplicate-name-codes")] IReadOnlyList<string>? DuplicateNameCodes = null,
	[property: JsonPropertyName("package-bindings")] IReadOnlyList<SysSettingBindingView>? PackageBindings = null,
	[property: JsonPropertyName("warnings")] IReadOnlyList<SysSettingDefinitionWarning>? Warnings = null,
	[property: JsonPropertyName("error")] string? Error = null,
	[property: JsonPropertyName("error-category")] string? ErrorCategory = null,
	[property: JsonPropertyName("cause")] string? Cause = null,
	[property: JsonPropertyName("recovery-action")] string? RecoveryAction = null,
	[property: JsonPropertyName("correlation-id")] string? CorrelationId = null);

/// <summary>
/// The <c>status</c> values of update-sys-setting-definition. Stable strings: an agent branches on them.
/// </summary>
public static class SysSettingDefinitionStatuses {

	/// <summary>The definition was written and read back.</summary>
	public const string Updated = "updated";

	/// <summary>Every given property already had the requested value; nothing was written.</summary>
	public const string NoChange = "no-change";

	/// <summary>A dry run: the merged definition and the facts, nothing written.</summary>
	public const string Preview = "preview";

	/// <summary>None of name, description, is-cacheable and is-personal was given.</summary>
	public const string NothingToChange = "nothing-to-change";

	/// <summary>The name is blank.</summary>
	public const string InvalidName = "invalid-name";

	/// <summary>The code is missing or is not a Creatio identifier.</summary>
	public const string InvalidRequest = "invalid-request";

	/// <summary>A key the tool does not know.</summary>
	public const string UnknownArgument = "unknown-argument";

	/// <summary>A value or value file was given; the value goes through update-sys-setting.</summary>
	public const string ValueNotAccepted = "value-not-accepted";

	/// <summary>A different code was asked for.</summary>
	public const string CodeChangeNotSupported = "code-change-not-supported";

	/// <summary>A different value type was asked for.</summary>
	public const string ValueTypeChangeNotSupported = "value-type-change-not-supported";

	/// <summary>A different Lookup entity schema was asked for.</summary>
	public const string ReferenceSchemaChangeNotSupported = "reference-schema-change-not-supported";

	/// <summary>A different portal flag was asked for.</summary>
	public const string SspFlagNotSupported = "ssp-flag-not-supported";

	/// <summary>Caching was asked for on a type Creatio does not cache.</summary>
	public const string CacheableNotAllowedForType = "cacheable-not-allowed-for-type";

	/// <summary>No setting has the code, or it was deleted before the write.</summary>
	public const string NotFound = "not-found";

	/// <summary>The environment did not save the definition.</summary>
	public const string Failed = "failed";

	/// <summary>The write was acknowledged but a requested property reads back differently.</summary>
	public const string ReadBackMismatch = "read-back-mismatch";
}

/// <summary>
/// The <c>kind</c> values of update-sys-setting-definition warnings. Stable strings: an agent branches on them.
/// </summary>
public static class SysSettingDefinitionWarningKinds {

	/// <summary>The name or description was written in one culture only.</summary>
	public const string NameCulture = "name-culture";

	/// <summary>Caching changed, so cached values are reloaded.</summary>
	public const string CacheReload = "cache-reload";

	/// <summary>Caching is on for a type Creatio does not cache.</summary>
	public const string CacheableType = "cacheable-type";

	/// <summary>The personal flag changed while user or role values exist.</summary>
	public const string PersonalPrecedence = "personal-precedence";

	/// <summary>Other settings have the same name.</summary>
	public const string DuplicateName = "duplicate-name";

	/// <summary>The other settings could not be read, so a duplicate name was not checked.</summary>
	public const string DuplicateNameNotChecked = "duplicate-name-not-checked";

	/// <summary>A package binding ships the old definition.</summary>
	public const string PackageBindingStale = "package-binding-stale";

	/// <summary>The package bindings could not be read.</summary>
	public const string BindingsNotChecked = "bindings-not-checked";

	/// <summary>A value row changed during the call, by someone else.</summary>
	public const string ValueRowsChanged = "value-rows-changed";
}
