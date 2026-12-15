using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clio.Command;

/// <summary>
/// Request payload of delete-sys-setting.
/// </summary>
/// <remarks>
/// A key outside the schema arrives in <see cref="ExtensionData"/>, where the command refuses it before any request.
/// </remarks>
public sealed record DeleteSysSettingArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,
	[property: JsonPropertyName("code")]
	[property: Description("Exact code of the setting to delete (case matters). Letters, digits and underscore, starting with a letter.")]
	[property: Required]
	string Code,
	[property: JsonPropertyName("confirm")]
	[property: Description("false or omitted: preview only, nothing changes. true: delete, only after the user's explicit yes to the preview, with its plan-checksum.")]
	bool? Confirm = null,
	[property: JsonPropertyName("plan-checksum")]
	[property: Description("The plan-checksum of the preview the user agreed to. Required with confirm: true.")]
	string? PlanChecksum = null,
	[property: JsonPropertyName("keep-package-bindings")]
	[property: Description("true only after the user's own separate yes to delete the setting while editable packages keep shipping it. Send the same value on the preview and the confirmed call. Never overrides foreign-package.")]
	bool? KeepPackageBindings = null) {

	/// <summary>Keys outside the schema; the command refuses every one it holds.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>The setting a delete-sys-setting call is about.</summary>
/// <param name="Id">The setting's Id.</param>
/// <param name="Name">The name in the connected user's culture.</param>
/// <param name="ValueTypeName">The value type.</param>
/// <param name="IsCacheable">The caching flag.</param>
/// <param name="IsPersonal">The "save value for current user" flag.</param>
/// <param name="IsSSPAvailable">The "allow reading for portal users" flag.</param>
/// <param name="DefaultValue">The All employees value, masked as list-sys-settings masks it.</param>
public sealed record SysSettingDeleteSettingView(
	[property: JsonPropertyName("id")] Guid Id,
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("value-type-name")] string ValueTypeName,
	[property: JsonPropertyName("is-cacheable")] bool IsCacheable,
	[property: JsonPropertyName("is-personal")] bool IsPersonal,
	[property: JsonPropertyName("is-ssp-available")] bool IsSSPAvailable,
	[property: JsonPropertyName("default-value")] string DefaultValue);

/// <summary>An administration unit that holds a value of the setting.</summary>
/// <param name="Name">The unit's name.</param>
/// <param name="Kind">One of <see cref="Common.SysSettingAdminUnitKind"/>.</param>
public sealed record SysSettingDeleteUnitView(
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("kind")] string Kind);

/// <summary>The value rows the delete removes with the setting.</summary>
/// <param name="AllEmployees">Whether the setting has an All employees (default) value.</param>
/// <param name="UserValues">Values of users and portal users.</param>
/// <param name="RoleValues">Values of roles, All external users included.</param>
/// <param name="Units">The units other than All employees, up to the cap.</param>
/// <param name="UnitsTruncated">Whether more units hold values than <paramref name="Units"/> lists.</param>
public sealed record SysSettingDeleteValuesView(
	[property: JsonPropertyName("all-employees")] bool AllEmployees,
	[property: JsonPropertyName("user-values")] int UserValues,
	[property: JsonPropertyName("role-values")] int RoleValues,
	[property: JsonPropertyName("units")] IReadOnlyList<SysSettingDeleteUnitView> Units,
	[property: JsonPropertyName("units-truncated")] bool UnitsTruncated);

/// <summary>A package data binding that ships the setting or one of its values.</summary>
/// <param name="Package">The package that holds the binding.</param>
/// <param name="PackageEditable">Whether the package can be changed on this environment.</param>
/// <param name="PackageMaintainer">The package's maintainer.</param>
/// <param name="PackageInstallType">The package's install type.</param>
/// <param name="PackageIsLocked">The package's lock flag; reported, not used to decide.</param>
/// <param name="Binding">The binding name.</param>
/// <param name="Schema"><c>SysSettings</c> or <c>SysSettingsValue</c>.</param>
/// <param name="MatchedBy">One of <see cref="SysSettingDeleteMatchKinds"/>.</param>
/// <param name="RowsInBinding">How many rows the binding holds.</param>
/// <param name="MatchedRowIds">The Id cells of the rows that ship this setting.</param>
public sealed record SysSettingDeleteBindingView(
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("package-editable")] bool PackageEditable,
	[property: JsonPropertyName("package-maintainer")] string? PackageMaintainer,
	[property: JsonPropertyName("package-install-type")] int? PackageInstallType,
	[property: JsonPropertyName("package-is-locked")] bool? PackageIsLocked,
	[property: JsonPropertyName("binding")] string Binding,
	[property: JsonPropertyName("schema")] string Schema,
	[property: JsonPropertyName("matched-by")] string MatchedBy,
	[property: JsonPropertyName("rows-in-binding")] int RowsInBinding,
	[property: JsonPropertyName("matched-row-ids")] IReadOnlyList<string> MatchedRowIds);

/// <summary>A note the caller should pass to the user or act on.</summary>
/// <param name="Kind">One of <see cref="SysSettingDeleteWarningKinds"/>.</param>
/// <param name="Message">Fixed clio text, with only identifiers and counts filled in.</param>
/// <param name="Remedy">The next step, for the kinds that have one; one of <see cref="SysSettingDeleteRemedies"/>.</param>
public sealed record SysSettingDeleteWarning(
	[property: JsonPropertyName("kind")] string Kind,
	[property: JsonPropertyName("message")] string Message,
	[property: JsonPropertyName("remedy")] string? Remedy = null);

/// <summary>
/// Structured response of delete-sys-setting.
/// </summary>
/// <remarks>
/// <see cref="Success"/> is <see langword="true"/> only for <c>deleted</c>, after a database read-back found neither
/// the definition nor a value row. Every other status, the preview included, carries the sys-setting failure
/// envelope.
/// </remarks>
public sealed record SysSettingDeleteResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("status")] string Status,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("deleted")] bool? Deleted = null,
	[property: JsonPropertyName("setting")] SysSettingDeleteSettingView? Setting = null,
	[property: JsonPropertyName("values")] SysSettingDeleteValuesView? Values = null,
	[property: JsonPropertyName("bindings")] IReadOnlyList<SysSettingDeleteBindingView>? Bindings = null,
	[property: JsonPropertyName("keep-package-bindings")] bool? KeepPackageBindings = null,
	[property: JsonPropertyName("warnings")] IReadOnlyList<SysSettingDeleteWarning>? Warnings = null,
	[property: JsonPropertyName("plan-checksum")] string? PlanChecksum = null,
	[property: JsonPropertyName("rows-affected")] int? RowsAffected = null,
	[property: JsonPropertyName("values-removed")] int? ValuesRemoved = null,
	[property: JsonPropertyName("did-you-mean")] string? DidYouMean = null,
	[property: JsonPropertyName("error")] string? Error = null,
	[property: JsonPropertyName("error-category")] string? ErrorCategory = null,
	[property: JsonPropertyName("cause")] string? Cause = null,
	[property: JsonPropertyName("recovery-action")] string? RecoveryAction = null,
	[property: JsonPropertyName("correlation-id")] string? CorrelationId = null);

/// <summary>The <c>status</c> values of delete-sys-setting. Stable strings: an agent branches on them.</summary>
public static class SysSettingDeleteStatuses {

	/// <summary>The preview: nothing was written; the plan and its checksum are in the response.</summary>
	public const string NeedsUserConfirmation = "needs-user-confirmation";

	/// <summary>The read-back found neither the definition nor a value row.</summary>
	public const string Deleted = "deleted";

	/// <summary>No setting has this exact code.</summary>
	public const string NotFound = "not-found";

	/// <summary>The user lacks the rights, or the environment refused the delete as a rights failure.</summary>
	public const string Forbidden = "forbidden";

	/// <summary>Bindings in editable packages ship the setting and keep-package-bindings is not true.</summary>
	public const string BoundInPackage = "bound-in-package";

	/// <summary>A binding in a package that cannot be edited here ships the setting.</summary>
	public const string ForeignPackage = "foreign-package";

	/// <summary>No binding ships the setting and its code lacks the environment's prefix.</summary>
	public const string CodeWithoutPrefix = "code-without-prefix";

	/// <summary>The plan-checksum differs from the fresh plan; the new preview is returned.</summary>
	public const string PlanChanged = "plan-changed";

	/// <summary>A bad code, an unknown argument, or confirm without plan-checksum.</summary>
	public const string InvalidRequest = "invalid-request";

	/// <summary>A read the pre-flight needs failed.</summary>
	public const string Unavailable = "unavailable";

	/// <summary>The delete call ran, but the read-back could not.</summary>
	public const string DeleteUnverified = "delete-unverified";

	/// <summary>The read-back still finds the setting or values of it.</summary>
	public const string DeleteFailed = "delete-failed";
}

/// <summary>The <c>kind</c> values of delete-sys-setting warnings. Stable strings: an agent branches on them.</summary>
public static class SysSettingDeleteWarningKinds {

	/// <summary>What reads the code (column defaults, process formulas, code) was not checked.</summary>
	public const string UsagesNotChecked = "usages-not-checked";

	/// <summary>Values of users or roles are deleted with the setting.</summary>
	public const string ValuesOfOtherUnits = "values-of-other-units";

	/// <summary>Portal users can read the setting.</summary>
	public const string PortalReadable = "portal-readable";

	/// <summary>Bindings whose data could not be read, so they were not checked.</summary>
	public const string UnverifiedBindings = "unverified-bindings";

	/// <summary>Editable packages keep shipping the setting after the delete.</summary>
	public const string PackageBindingsKept = "package-bindings-kept";

	/// <summary>The environment answered that it deleted nothing, yet the database has no row of the setting.</summary>
	public const string MetadataCacheStale = "metadata-cache-stale";

	/// <summary>The delete call failed, yet the database has no row of the setting.</summary>
	public const string DeleteCallFailed = "delete-call-failed";
}

/// <summary>The <c>remedy</c> values of delete-sys-setting warnings.</summary>
public static class SysSettingDeleteRemedies {

	/// <summary>Read the setting again with get-sys-setting; it should answer NotFound.</summary>
	public const string GetSysSetting = "get-sys-setting";

	/// <summary>Restart the application after the user agrees, then read the setting with get-sys-setting.</summary>
	public const string RestartApp = "restart-app";
}

/// <summary>The <c>matched-by</c> values of a delete-sys-setting binding.</summary>
public static class SysSettingDeleteMatchKinds {

	/// <summary>A <c>SysSettings</c> row whose Code cell is the code, ignoring case.</summary>
	public const string Code = "code";

	/// <summary>A <c>SysSettings</c> row with no Code cell whose Id cell is the setting's Id.</summary>
	public const string Id = "id";

	/// <summary>A <c>SysSettingsValue</c> row whose SysSettings cell is the setting's Id or a bound Id of its code.</summary>
	public const string SettingId = "setting-id";

	/// <summary>A <c>SysSettingsValue</c> row whose Id cell is one of the setting's value rows.</summary>
	public const string ValueRowId = "value-row-id";
}
