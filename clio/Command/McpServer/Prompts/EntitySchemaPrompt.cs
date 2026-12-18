using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Clio.Command.McpServer.Tools;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Prompts;

/// <summary>
/// Prompt helpers for entity schema MCP tools.
/// </summary>
[McpServerPromptType, Description("Prompts for creating, reading, and modifying remote entity schemas")]
public static class EntitySchemaPrompt {
	private const string NotProvided = "<not provided>";

	/// <summary>
	/// Builds a prompt that directs the agent to create a remote entity schema through MCP.
	/// </summary>
	[McpServerPrompt(Name = CreateEntitySchemaTool.CreateEntitySchemaToolName),
		Description("Prompt to create a remote entity schema")]
	public static string CreateEntitySchema(
		[Required]
		[Description("Target package name")]
		string packageName,
		[Required]
		[Description("Entity schema name")]
		string schemaName,
		[Required]
		[Description("Entity schema title")]
		string title,
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Description("Optional parent schema name")]
		string parentSchemaName = null,
		[Description("Whether to create a replacement schema")]
		bool extendParent = false) =>
		$"""
		 Use clio mcp server `{CreateEntitySchemaTool.CreateEntitySchemaToolName}` to create entity schema
		 `{schemaName}` in package `{packageName}` for environment `{environmentName}` with title `{title}`.
		 Send schema captions only through `title-localizations`, for example
		 `title-localizations.en-US = <title>`. Do not send legacy scalar `title`.
		 Set `parent-schema-name` only when inheritance or replacement behavior was explicitly requested.
		 Set `extend-parent` to `true` only when the request is specifically for a replacement schema, and only
		 together with `parent-schema-name`.
		 Set `is-db-view` to `true` for a separately provisioned SQL view; no table or view SQL is generated.
		 Set `is-virtual` to `true` only when the entity must not have a physical database table; it defaults to `false`.
		 Include `columns` only when the request explicitly describes initial fields. `title-localizations` is
		 OPTIONAL for a column add; when omitted, `en-US` is auto-derived from a scalar title/caption or the
		 column name. Provide `title-localizations` for a proper caption; the `en-US` value must be English.
		 Supported column types include
		 `Binary`, `Image`, `ImageLookup`, `File`, `SecureText`, `Email`, and `Color` (a hex color string such as
		 `#RRGGBB`; not a text column, so text-only options do not apply). `Blob` can be used as an alias for
		 `Binary`, `ImageLink` for `ImageLookup`, `Encrypted` / `Password` can be used as aliases for `SecureText`,
		 and `EmailAddress` can be used as an alias for `Email`. For an image/photo field shown with the
		 `crt.ImageInput` component, use `ImageLookup` ("Image link"), NOT the binary `Image` type. `ImageLookup` references the `SysImage` schema automatically,
		 so do not pass `reference-schema-name` for it. For `Lookup` columns,
		 provide `reference-schema-name`. A column whose name the parent schema already has is refused unless it
		 sets `override: true`, which redirects that inherited Lookup to `reference-schema-name` instead of adding
		 a column (for example Folder of a BaseItemInFolder child -> the entity's folder schema); send only
		 `name`, `override`, `reference-schema-name` and optionally `title-localizations`. The parent must be
		 virtual, the schema must not replace its parent, and the target must be a non-virtual schema that
		 inherits from the column's reference in the parent schema. Current clio entity-schema tools are part of the canonical clio MCP
		 contract, so keep using `create-entity-schema` instead of frontend-only names like `entity.create`.
		 For broader app-modeling guardrails, call `{GuidanceGetTool.ToolName}` with `name` set to `app-modeling`.
		 When the caller needs richer metadata, each `columns` item can also include `required`,
		 `default-value-config`, legacy shorthand `default-value-source` / `default-value`, and frontend-style
		 type aliases such as `ShortText` or `Date`. Prefer `default-value-config` with `source` set to
		 `None`, `Const`, `Settings`, `SystemValue`, or `Sequence`. Keep legacy `default-value-source` and
		 `default-value` only for shorthand `Const` and `None`. Do not send `default-value` or
		 `default-value-source=Const` for `Binary`, `Image`, or `File` columns, and use
		 `default-value-config` source `Sequence` only for text columns. For `Sequence`, set the static
		 prefix via `sequence-prefix` (e.g. `LN-`) or a `value` mask ending with `{0}` (e.g. `LN-{0}` produces
		 LN-00001), not both; static text after `{0}` is rejected. For `Settings`, `value-source`
		 accepts setting code, display name, or id and clio normalizes it to setting code before save.
		 For `SystemValue`, `value-source` accepts GUID, enum alias, or display caption and clio
		 normalizes it to GUID before save.
		 For a lookup column, a `Const` default is the GUID of a record in the referenced schema — obtain it
		 by inserting/reading that record first (e.g. `odata-create` returns the new record `id`), then set
		 `default-value-config` `source=Const`, `value=<that GUID>`. clio validates the record exists before
		 save and rejects an unknown GUID. On readback, omit `package-name` from
		 `get-entity-schema-column-properties` to discover the column in the merged runtime schema across all
		 packages; supply `package-name` only when package-layer metadata is required. Merged mode reports
		 `track-changes`, `localizable-text`, and `do-not-control-integrity` as null because the runtime endpoint
		 does not expose them, and its `source` means parent-schema inheritance rather than package ownership.
		 The column readback enriches the
		 lookup `Const` default-value-config with `display-value` (and a `record-resolution` marker when it
		 cannot be resolved) so you can verify which record the default points to without a second query.
		 Current parent request: `{parentSchemaName ?? NotProvided}`. Current replacement request:
		 `{extendParent}`.
		 Detect the connected user's profile language ONCE per session via `get-user-culture` and reuse it for the schema and column captions; if it returns `success:false`, ASK the user which language to use — do NOT silently use the host locale or `en-US`. Override per call with `caption-culture`.
		 The detected culture is the LANGUAGE of the caption text, not just the map key: author each localization value in its own language and keep the mandatory `en-US` value in ENGLISH. clio rejects non-English text (e.g. Cyrillic) under `en-US`; put localized text under its own culture key such as `uk-UA`.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to create a remote lookup schema through MCP.
	/// </summary>
[McpServerPrompt(Name = CreateLookupTool.CreateLookupToolName),
		Description("Prompt to create a remote lookup schema")]
	public static string CreateLookup(
		[Required]
		[Description("Target package name")]
		string packageName,
		[Required]
		[Description("Lookup schema name")]
		string schemaName,
		[Required]
		[Description("Lookup schema title")]
		string title,
		[Required]
		[Description("Creatio environment name")]
		string environmentName) =>
		$"""
		 Use clio mcp server `{CreateLookupTool.CreateLookupToolName}` to create lookup schema
		 `{schemaName}` in package `{packageName}` for environment `{environmentName}` with title `{title}`.
		 Send schema captions only through `title-localizations`, for example
		 `title-localizations.en-US = <title>`. Do not send legacy scalar `title`.
		 Use this tool when the caller explicitly requested a lookup entity. The tool always creates the schema
		 with parent `BaseLookup`, so do not pass parent override arguments. Successful execution also registers
		 the lookup in the standard `Lookups` section, so treat the tool result as failed when the schema exists
		 but the lookup is not available in `Lookups`. `BaseLookup` already provides `Name` and `Description`;
		 keep `Name` as the display field and do not add duplicate title-like columns just to mirror the lookup
		 caption. Include `columns` only when the request explicitly
		 describes initial fields. After creation, verify the result with
		 `{GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName}` as the canonical post-create read
		 path. For broader app-modeling guardrails, call `{GuidanceGetTool.ToolName}` with `name` set to `app-modeling`.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to apply batch schema mutations through MCP.
	/// </summary>
	[McpServerPrompt(Name = UpdateEntitySchemaTool.UpdateEntitySchemaToolName),
		Description("Prompt to apply batch entity schema mutations")]
	public static string UpdateEntitySchema(
		[Required]
		[Description("Target package name")]
		string packageName,
		[Required]
		[Description("Entity schema name")]
		string schemaName,
		[Required]
		[Description("Creatio environment name")]
		string environmentName) =>
		$"""
		 Use clio mcp server `{UpdateEntitySchemaTool.UpdateEntitySchemaToolName}` to apply a batch of column
		 mutations to entity schema `{schemaName}` in package `{packageName}` on environment `{environmentName}`.
		 Pass `package-name`, `schema-name`, and `environment-name` exactly as provided. Encode all column
		 changes in the ordered `operations` array. Each operation uses clio-native fields such as `action`,
		 `column-name`, `type`, `title-localizations`, `description-localizations`,
		 `reference-schema-name`, and `default-value-config`; keep legacy `default-value-source` and
		 `default-value` only for shorthand `Const` and `None`. The `get-app-info` read-shape aliases are also
		 accepted so a column read from `get-app-info` can be sent back without translation: `name` for
		 `column-name`, `data-value-type` for `type`, `reference-schema` for `reference-schema-name`, and
		 `is-required` for `required`.
		 Do not send legacy scalar `description`, and do not translate the payload into frontend
		 `entity.update.operationsJson`.
		 A `modify` operation on an INHERITED column may override only its caption/description
		 (`title-localizations` / `description-localizations`), and on an inherited Lookup its
		 `reference-schema-name` when the parent is virtual, the schema does not replace its parent, and the target
		 inherits from the column's reference in the parent schema; changing its name, type, or flags is rejected and
		 stops the batch on that operation.
		 `title-localizations` is OPTIONAL for an `add` operation; when omitted, `en-US` is auto-derived from a
		 scalar title/caption or the column name. Provide `title-localizations` for a proper caption; the `en-US`
		 value must be ENGLISH text — author each localization in its own language (non-English text under
		 `en-US`, e.g. Cyrillic, is rejected; use a key such as `uk-UA`). Supported types include
		 `Binary`, `Image`, `ImageLookup`, `File`, `SecureText`, and `Email`. `Blob` can be used as an alias for
		 `Binary`, `ImageLink` for `ImageLookup`, `Encrypted` / `Password` can be used as aliases for `SecureText`,
		 and `EmailAddress` can be used as an alias for `Email`. For image/photo fields bound to `crt.ImageInput`,
		 add an `ImageLookup` ("Image link") column instead of the binary `Image` type; `ImageLookup` references
		 `SysImage` automatically, so do not pass `reference-schema-name` for it. Prefer `default-value-config`
		 sources `None`, `Const`, `Settings`, `SystemValue`, or `Sequence`. Do not send `default-value` or
		 `default-value-source=Const` for `Binary`, `Image`, or `File` operations, and use
		 `default-value-config` source `Sequence` only for text columns. For `Sequence`, set the static
		 prefix via `sequence-prefix` (e.g. `LN-`) or a `value` mask ending with `{0}` (e.g. `LN-{0}` produces
		 LN-00001), not both; static text after `{0}` is rejected. For `Settings`, `value-source`
		 accepts setting code, display name, or id and clio normalizes it to setting code before save.
		 For `SystemValue`, `value-source` accepts GUID, enum alias, or display caption and clio
		 normalizes it to GUID before save. Each operation may set `usage-type` = `General` (default), `Advanced`,
		 or `None` (case-insensitive, any column type); on `modify` the stored value is left unchanged when omitted.
		 For create + seed + update workflows,
		 prefer `sync-schemas`. Seed rows create data only; model default requirements separately as
		 `schema default` or `ui default`. For existing-app maintenance guidance, call
		 `{GuidanceGetTool.ToolName}` with `name` set to `existing-app-maintenance`.
		 Inspect current schema metadata with `get-entity-schema-properties` first. For one-column changes, prefer `modify-entity-schema-column`. `update-entity-schema` performs internal DataForge enrichment and returns an optional `dataforge` section — inspect `similar-tables` before proceeding with the batch. When adding a Lookup column (`type = Lookup`) via `modify-entity-schema-column` (which does not enrich internally) and the correct `reference-schema-name` is not certain, call `dataforge-find-tables` (Layer 3 pre-flight) first. For the full DataForge orchestration protocol, call `{GuidanceGetTool.ToolName}` with `name` set to `dataforge-orchestration`.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to read structured schema properties through MCP.
	/// </summary>
	[McpServerPrompt(Name = GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName),
		Description("Prompt to read structured remote entity schema properties")]
	public static string GetEntitySchemaProperties(
		[Required]
		[Description("Entity schema name")]
		string schemaName,
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Description("Optional target package name; omit for the merged all-packages view")]
		string packageName = null) =>
		$"""
		 Use clio mcp server `{GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName}` to read structured
		 properties for entity schema `{schemaName}` from environment `{environmentName}`. The result is a schema
		 summary object with a `virtual` flag and a nested `columns` list for machine-readable column inspection.
		 Pass `schema-name` and `environment-name` exactly as provided. Leave `package-name` empty to get the
		 MERGED/EFFECTIVE schema with columns from ALL packages (this is what you want for column discovery,
		 because custom columns are frequently added in a package other than the one that defines the schema).
		 The merged view returns the effective `use-live-editing` (Enable live data update) the runtime uses,
		 or null when the site cannot prove it. Set `package-name` to inspect one package layer; that layer's
		 `use-live-editing` can differ from the effective value in either direction.
		 IMPORTANT: an empty `columns` list (or `own-column-count: 0`) from a single-package read does NOT prove a
		 column is absent. Before concluding a field is missing, re-read without `package-name`, or use
		 `{FindEntitySchemaTool.FindEntitySchemaToolName}` to find the package that customizes the schema.
		 Current package request: `{packageName ?? "<merged: all packages>"}`.
		 For a SystemValue default, verify `default-value-config.value-source` together with its native
		 `display-value` caption. If the caption is absent, inspect `source-resolution`; catalog-unavailable
		 does not mean the stored selector is invalid. The caption identifies the source, not its current evaluated value.
		 For the canonical discover -> inspect -> mutate flow, call `{GuidanceGetTool.ToolName}` with `name` set to `existing-app-maintenance`.
		 Use this read step before `modify-entity-schema-column` or `sync-schemas`, and read the schema again after mutation when explicit verification is needed.
		 """;

	/// <summary>
	/// Builds a package-scoped prompt using the legacy public positional argument order.
	/// </summary>
	/// <param name="packageName">Target package name.</param>
	/// <param name="schemaName">Entity schema name.</param>
	/// <param name="columnName">Column name.</param>
	/// <param name="environmentName">Creatio environment name.</param>
	/// <returns>Agent-facing MCP prompt text.</returns>
	public static string GetEntitySchemaColumnProperties(
		string packageName,
		string schemaName,
		string columnName,
		string environmentName) =>
		GetEntitySchemaColumnPropertiesPrompt(schemaName, columnName, environmentName, packageName);

	/// <summary>
	/// Builds a prompt that directs the agent to read structured column properties through MCP.
	/// </summary>
	[McpServerPrompt(Name = GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName),
		Description("Prompt to read structured remote entity schema column properties")]
	public static string GetEntitySchemaColumnPropertiesPrompt(
		[Required]
		[Description("Entity schema name")]
		string schemaName,
		[Required]
		[Description("Column name")]
		string columnName,
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Description("Optional target package name; omit for the merged effective schema")]
		string? packageName = null) =>
		$"""
		 Use clio mcp server `{GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName}` to read
		 structured properties for column `{columnName}` in entity schema `{schemaName}` on environment `{environmentName}`.
		 Pass `schema-name`, `column-name`, and `environment-name` exactly as provided. Leave `package-name` empty to
		 inspect the MERGED/EFFECTIVE schema across all packages; set it only for an authoritative single-package read.
		 Current package request: `{packageName ?? "<merged: all packages>"}`.
		 In merged mode, `track-changes`, `localizable-text`, and `do-not-control-integrity` are unavailable and return
		 null rather than false. Merged `source` reports runtime inheritance, not the package that owns the column.
		 The result includes `usage-type` as a friendly name (General/Advanced/None) that can be sent back verbatim as a `usage-type` write input.
		 For the canonical discover -> inspect -> mutate flow, call `{GuidanceGetTool.ToolName}` with `name` set to `existing-app-maintenance`.
		 Use this read step before and after `modify-entity-schema-column` when the requested change is scoped to one column.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to mutate a remote entity schema column through MCP.
	/// </summary>
	[McpServerPrompt(Name = ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName),
		Description("Prompt to add, modify, or remove a remote entity schema column")]
	public static string ModifyEntitySchemaColumn(
		[Required]
		[Description("Target package name")]
		string packageName,
		[Required]
		[Description("Entity schema name")]
		string schemaName,
		[Required]
		[Description("Column action: add, modify, or remove")]
		string action,
		[Required]
		[Description("Column name")]
		string columnName,
		[Required]
		[Description("Creatio environment name")]
		string environmentName) =>
		$"""
		 Use clio mcp server `{ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName}` to perform action
		 `{action}` on column `{columnName}` in entity schema `{schemaName}` from package `{packageName}` on
		 environment `{environmentName}`.
		 Pass only the option fields required for the requested action. For `add`, supply `type`;
		 `title-localizations` is OPTIONAL — when omitted, `en-US` is auto-derived from a scalar title/caption or
		 the column name. Provide `title-localizations` for a proper caption (the `en-US` value must be ENGLISH
		 text — author each localization in its own language; non-English text under `en-US` such as Cyrillic is
		 rejected, use a key like `uk-UA`); for `Lookup`, also supply `reference-schema-name`. For
		 `modify`, include only the fields that should change, using `title-localizations` and
		 `description-localizations` instead of legacy scalar `title` or `description`. For an INHERITED column,
		 `modify` may override only its caption/description, and on an inherited Lookup its
		 `reference-schema-name` when the parent is virtual, the schema does not replace its parent, and the target
		 inherits from the column's reference in the parent schema; its name, type, and flags are read-only and it cannot
		 be removed. For `remove`, do not pass property-change options. Use this tool for a single-column mutation. For ordered
		 multi-column updates, prefer `{UpdateEntitySchemaTool.UpdateEntitySchemaToolName}`. The tool accepts
		 frontend-style type aliases such as `ShortText`, `Float`, `Date`, and `Time`. For default values,
		 prefer `default-value-config` with `source` set to `None`, `Const`, `Settings`, `SystemValue`, or
		 `Sequence`. Keep legacy `default-value-source` and `default-value` only for shorthand `Const` and
		 `None`. Supported types include `Binary`, `Image`, `ImageLookup`, `File`, `SecureText`, and `Email`.
		 `Blob` can be used as an alias for `Binary`, `ImageLink` for `ImageLookup`, `Encrypted` / `Password`
		 can be used as aliases for `SecureText`, and `EmailAddress` can be used as an alias for `Email`.
		 `Color` (a hex color string such as `#RRGGBB`) is also supported; it is not a text column, so text-only
		 options do not apply. For image/photo fields bound to `crt.ImageInput`, use `ImageLookup` ("Image link"), not the binary
		 `Image` type; `ImageLookup` references `SysImage` automatically, so do not pass `reference-schema-name`. Do not
		 send `default-value` or `default-value-source=Const` for `Binary`, `Image`, or `File`, and use
		 `default-value-config` source `Sequence` only for text columns. For `Sequence`, set the static
		 prefix via `sequence-prefix` (e.g. `LN-`) or a `value` mask ending with `{0}` (e.g. `LN-{0}` produces
		 LN-00001), not both; static text after `{0}` is rejected. For `Settings`, `value-source`
		 accepts setting code, display name, or id and clio normalizes it to setting code before save.
		 For `SystemValue`, `value-source` accepts GUID, enum alias, or display caption and clio
		 normalizes it to GUID before save.
		 To set the column usage type pass `usage-type` = `General` (default), `Advanced`, or `None` (case-insensitive);
		 it applies to any column type. On `modify` the stored value is left unchanged when `usage-type` is omitted.
		 For the canonical discover -> inspect -> mutate flow, call `{GuidanceGetTool.ToolName}` with `name` set to `existing-app-maintenance`.
		 Prefer reading current metadata with `{GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName}` first and reading it back after the mutation when explicit verification is needed.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to set schema-level properties through MCP.
	/// </summary>
	/// <param name="useLiveEditing">Enable live data update. Omission preserves the current value.</param>
	[McpServerPrompt(Name = SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName),
		Description("Prompt to set schema-level properties (e.g. the primary-display column) on a remote entity schema")]
	public static string SetEntitySchemaProperties(
		[Required]
		[Description("Target package name")]
		string packageName,
		[Required]
		[Description("Entity schema name")]
		string schemaName,
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Description("Column name (own or inherited) to set as the primary-display column")]
		string primaryDisplayColumn = null,
		[Description("Optional database-view flag; omission preserves the current value")]
		bool? isDBView = null,
		[Description("Column name (own or inherited, of type Color) to set as the color column")]
		string primaryColorColumn = null,
		[Description("Enable live data update. Omission preserves the current value.")]
		bool? useLiveEditing = null) =>
		$"""
		 Use clio mcp server `{SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName}` to set schema-level
		 properties on entity schema `{schemaName}` in package `{packageName}` on environment `{environmentName}`.
		 Pass `package-name`, `schema-name`, and `environment-name` exactly as provided. Supply
		 `primary-display-column` with the column (own or inherited) to show as the record's display value in
		 lookups and links — this is the only supported way to change the display column of an EXISTING schema.
		 Requested primary-display column: `{primaryDisplayColumn ?? NotProvided}`.
		 Supply `primary-color-column` with the Color-typed column (own or inherited) Freedom UI colors records
		 from, for example lookup values; a column of any other type is refused.
		 Requested color column: `{primaryColorColumn ?? NotProvided}`.
		 When supplied, set `is-db-view` to `{isDBView?.ToString().ToLowerInvariant() ?? NotProvided}`.
		 The SQL view must be provisioned separately; this flag does not convert existing tables or change `is-virtual`.
		 When supplied, set `use-live-editing` to `{useLiveEditing?.ToString().ToLowerInvariant() ?? NotProvided}`.
		 Enable live data update makes open pages automatically reread the record when it changes.
		 At least one settable property must be supplied. The change is saved and published like other
		 entity-schema tools, then verified on readback. Confirm the result with
		 `{GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName}` and `package-name`. Check
		 the fields you set, such as `primary-display-column-name`, `primary-color-column-name`, or `use-live-editing`.
		 For broader app-modeling guardrails, call `{GuidanceGetTool.ToolName}` with `name` set to `app-modeling`.
		 """;
}
