using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Clio.Command.McpServer.Tools;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Prompts;

/// <summary>
/// Prompt helpers for Creatio system setting MCP tools.
/// </summary>
[McpServerPromptType, Description("Prompts for creating, reading, listing, and updating Creatio system settings and their properties")]
public static class SysSettingPrompt {

	/// <summary>
	/// Builds a prompt that directs the agent to create a Creatio system setting through MCP.
	/// </summary>
	[McpServerPrompt(Name = SysSettingCreateTool.CreateSysSettingToolName),
		Description("Prompt to create a Creatio system setting")]
	public static string CreateSysSetting(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Sys-setting code (unique)")]
		string code,
		[Required]
		[Description("Display name of the sys-setting")]
		string name,
		[Required]
		[Description("Value type. Creatio internal name: Text, ShortText, MediumText, LongText, SecureText, MaxSizeText, Boolean, DateTime, Date, Time, Integer, Money, Float, Lookup. Aliases: Currency=Money, Decimal=Float. Binary stores opaque bytes: upload using update-sys-setting with value-file-path and download using clio-run command=download-sys-setting-file with a required file-name.")]
		string valueTypeName,
		[Description("Optional initial All-Users default value")]
		string value = null,
		[Description("Optional description text")]
		string description = null,
		[Description("Entity schema name for the lookup target. Required when value-type-name is 'Lookup'")]
		string referenceSchemaName = null) =>
		$"""
		 Use clio mcp server `{SysSettingCreateTool.CreateSysSettingToolName}` to create sys-setting `{code}`
		 on environment `{environmentName}` with display name `{name}` and value type `{valueTypeName}`.
		 Pass `environment-name`, `code`, `name`, and `value-type-name` exactly as provided. The `value-type-name`
		 must be a Creatio internal name: `Text`, `ShortText`, `MediumText`, `LongText`, `SecureText`,
		 `MaxSizeText`, `Boolean`, `DateTime`, `Date`, `Time`, `Integer`, `Money`, `Float`, `Lookup`.
		 Aliases `Currency` and `Decimal` map to `Money` and `Float` respectively. `Binary` settings (a value stored
		 as blob data, such as the logo) store opaque bytes: create the setting, then assign the value with
		 `{SysSettingUpdateTool.UpdateSysSettingToolName}` using `value-file-path`. Download exact bytes via `clio-run` command `download-sys-setting-file` with `environment-name`, `code` and a required absolute `file-name`. No MIME type or extension is inferred.
		 For `Lookup` settings, `reference-schema-name` is required and must reference an entity schema that exists
		 on the target environment (e.g. `Contact`, `UsrPhoneFormat`). For non-Lookup settings, omit it.
		 When the caller supplies an initial value, pass it via `value`; clio then invokes
		 `{SysSettingUpdateTool.UpdateSysSettingToolName}` internally to assign the All-Users default. For Lookup,
		 the value can be a GUID or the display name of a lookup record. For DateTime / Date / Time, use ISO 8601.
		 Read back the saved value via `{SysSettingGetTool.GetSysSettingToolName}` when explicit verification is
		 needed. Note that platform-side read can apply local-TZ conversion for Date and Time values on some
		 environments — treat any single-day or single-hour delta on round-trip as a platform quirk rather than
		 a tool error.
		 Current initial value: `{value ?? "<not provided>"}`. Current reference schema:
		 `{referenceSchemaName ?? "<not provided>"}`.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to read a Creatio system setting value through MCP.
	/// </summary>
	[McpServerPrompt(Name = SysSettingGetTool.GetSysSettingToolName),
		Description("Prompt to read a Creatio system setting value by code")]
	public static string GetSysSetting(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Sys-setting code (e.g., 'SchemaNamePrefix')")]
		string code) =>
		$"""
		 Use clio mcp server `{SysSettingGetTool.GetSysSettingToolName}` to read the All-Users default value of
		 sys-setting `{code}` on environment `{environmentName}`. Pass `environment-name` and `code` exactly as
		 provided. The tool returns the raw string value; for Lookup settings the value is the GUID of the
		 selected lookup record. When the setting is not configured, the response contains an empty `value`.
		 Use `{SysSettingsListTool.ListSysSettingsToolName}` first when the exact code is unknown.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to list Creatio system settings through MCP.
	/// </summary>
	[McpServerPrompt(Name = SysSettingsListTool.ListSysSettingsToolName),
		Description("Prompt to list Creatio system settings with their default values")]
	public static string ListSysSettings(
		[Required]
		[Description("Creatio environment name")]
		string environmentName) =>
		$"""
		 Use clio mcp server `{SysSettingsListTool.ListSysSettingsToolName}` to discover sys-settings on
		 environment `{environmentName}`. The response includes code, display name, value-type-name, default
		 value, and the cacheable/personal flags for every setting. Binary-type settings (whose value is stored as blob
		 data, e.g. the logo) are listed too, with their value shown as `<binary>` because MCP does not surface the blob value;
		 write them with `{SysSettingUpdateTool.UpdateSysSettingToolName}` using `value-file-path`; download them via `clio-run` command `download-sys-setting-file` with a required absolute `file-name`.
		 Use this catalog before `{SysSettingGetTool.GetSysSettingToolName}` or
		 `{SysSettingUpdateTool.UpdateSysSettingToolName}` when the exact setting code is unknown.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to update a Creatio system setting through MCP.
	/// </summary>
	[McpServerPrompt(Name = SysSettingUpdateTool.UpdateSysSettingToolName),
		Description("Prompt to update the All-Users default value of a Creatio system setting")]
	public static string UpdateSysSetting(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Existing sys-setting code")]
		string code,
		[Description("New value (provide this OR value-file-path). Must match the setting's value-type-name (booleans, decimals, integers, ISO date/time, a Guid/display-name for Lookup, or raw Base64 for Binary)")]
		string value = null,
		[Description("Optional explicit value-type-name. Used as a fallback when the setting cannot be located on the target environment")]
		string valueTypeName = null,
		[Description("Local file path (provide this OR value). For a Binary setting such as the logo; clio reads the file and Base64-encodes it locally so the blob stays out of the tool-call arguments")]
		string valueFilePath = null) {
		bool hasValue = value is not null;
		bool hasFile = !string.IsNullOrWhiteSpace(valueFilePath);
		string payloadInstruction = (hasValue, hasFile) switch {
			(true, true) => "You supplied BOTH `value` and `value-file-path` — pass exactly ONE, not both.",
			(false, true) => $"Pass `value-file-path` = `{valueFilePath}` (clio reads that file and Base64-encodes it; the target setting must already be Binary).",
			(true, false) => $"Pass `value` = `{value}`.",
			(false, false) => "Provide exactly ONE of `value` or `value-file-path` (neither was supplied)."
		};
		return $"""
		 Use clio mcp server `{SysSettingUpdateTool.UpdateSysSettingToolName}` to set the All-Users default value
		 of sys-setting `{code}` on environment `{environmentName}`. Pass `environment-name` and `code`. {payloadInstruction}
		 The setting must already exist — call `{SysSettingCreateTool.CreateSysSettingToolName}` first when
		 registering a new setting. Pass `value-type-name` only as a fallback when the setting type cannot be
		 resolved from the platform (it is unused otherwise). For a `Binary` setting (blob data, such as the logo),
		 use `value-file-path` (the target must already be Binary); clio reads the file and Base64-encodes it, so the
		 blob never travels through the tool-call arguments. For Lookup settings, `value` may be a GUID or the display
		 name of an existing lookup record; clio resolves display names to GUIDs before save. For DateTime / Date /
		 Time, use ISO 8601. Verify a non-Binary value with `{SysSettingGetTool.GetSysSettingToolName}` when explicit
		 confirmation is needed. For a `Binary` setting use `clio-run` command `download-sys-setting-file` with
		 a required absolute `file-name` to verify the saved bytes. Date and Time values may round-trip with a local-TZ offset on some
		 platform deployments — treat single-day or single-hour deltas as a platform quirk rather than a tool error.
		 """;
	}

	/// <summary>
	/// Builds a prompt that directs the agent to change the properties of a Creatio system setting through MCP.
	/// </summary>
	[McpServerPrompt(Name = SysSettingDefinitionUpdateTool.UpdateSysSettingDefinitionToolName),
		Description("Prompt to change the name, description, caching or personal flag of a Creatio system setting")]
	public static string UpdateSysSettingDefinition(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Existing sys-setting code")]
		string code) =>
		$"""
		 Use clio mcp server `clio-run` with command `{SysSettingDefinitionUpdateTool.UpdateSysSettingDefinitionToolName}`
		 to change the properties of sys-setting `{code}` on environment `{environmentName}`. Read the current
		 definition with `{SysSettingGetTool.GetSysSettingToolName}` first, then pass `environment-name`, `code` and
		 ONLY the properties the user asked to change: `name`, `description` (an empty string clears it),
		 `is-cacheable`, `is-personal`. Pass `dry-run: true` to preview. Never pass `value` or `value-file-path`:
		 this tool never changes the value, use `{SysSettingUpdateTool.UpdateSysSettingToolName}` for that. Do not try
		 to change the code, value type, Lookup schema or portal flag: they are refused, and the refusal names the
		 alternative. Caching cannot be turned on for Binary, LongText, MaxSizeText, SecureText, Date, Time or
		 DateTime settings. The name and description are written in the connected user's profile culture only.
		 Report every warning to the user. A `package-bindings` entry still ships the old properties. Re-create the
		 binding (get-guidance name=sys-settings) only when it has `editable: true`, and for an `unverified: true`
		 entry check it with read-data-binding-db first: it may not ship this setting at all. Report an
		 `editable: false` package to the user; do not change it.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to delete a Creatio system setting through MCP, with the user's
	/// confirmation of the preview.
	/// </summary>
	[McpServerPrompt(Name = SysSettingDeleteTool.DeleteSysSettingToolName),
		Description("Prompt to delete a Creatio system setting after the user confirms the preview")]
	public static string DeleteSysSetting(
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Required]
		[Description("Exact sys-setting code")]
		string code) =>
		$"""
		 Use clio mcp server `clio-run` with command `{SysSettingDeleteTool.DeleteSysSettingToolName}` to delete
		 sys-setting `{code}` on environment `{environmentName}`. Deleting a setting removes every value it has (the
		 All employees default and each user or role value) and its access rights, and cannot be undone. First call
		 it with `environment-name` and `code` only: that preview writes nothing and returns status
		 `needs-user-confirmation` with `setting`, `values`, `bindings`, `warnings` and a `plan-checksum`. Show the
		 user the setting, how many user and role values go with it, and every warning; search the workspace for the
		 code when `usages-not-checked` applies. Ask the user in chat. A host approval prompt is not the user's yes,
		 and the preview is not the clio-run retry. Only on an explicit yes for this setting on this environment,
		 call it again with `confirm: true` and that `plan-checksum`. On `plan-changed`, show the new preview and ask
		 again. On `bound-in-package`, tell the user which packages ship the setting; never set
		 `keep-package-bindings` on your own: ask the user that separate question, naming the packages, and preview
		 again with `keep-package-bindings: true` only on an explicit yes. `foreign-package` and
		 `code-without-prefix` have no override: report them. After `deleted`, `{SysSettingGetTool.GetSysSettingToolName}`
		 answers error-category NotFound; on `delete-unverified`, check with it before any retry.
		 """;
}
