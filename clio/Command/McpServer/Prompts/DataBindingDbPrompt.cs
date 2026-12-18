using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Clio.Command.McpServer.Tools;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Prompts;

/// <summary>
/// Prompt helpers for DB-first data-binding MCP tools.
/// </summary>
[McpServerPromptType, Description("Prompts for creating and mutating DB-first package data bindings")]
public static class DataBindingDbPrompt {
	/// <summary>
	/// What happens to a DB-first binding change on an environment in file system development mode, where the
	/// package folder on disk, not the database, is what gets committed.
	/// </summary>
	private const string FileSystemModeNote =
		"On an environment in file system development mode the binding change reaches the database only, and the " +
		"result carries a warning. `" + LoadPackagesTool.LoadPackagesToFileSystemToolName + "` (through `" +
		ClioRunTool.ToolName + "`) writes it into the package folder on disk, but it rewrites every package folder " +
		"from the database and removes on-disk items the database does not have, so confirm with the user before " +
		"running it, and run it before committing that folder or running `" + LoadPackagesTool.LoadPackagesToDbToolName + "`.";

	/// <summary>
	/// Builds a prompt for creating a DB-first data binding.
	/// </summary>
	[McpServerPrompt(Name = CreateDataBindingDbTool.CreateDataBindingDbToolName),
	 Description("Prompt to create a DB-first package data binding")]
	public static string CreateDataBindingDb(
		[Required] [Description("Creatio environment name")] string environmentName,
		[Required] [Description("Target package name")] string packageName,
		[Required] [Description("Entity schema name")] string schemaName,
		[Description("Optional binding folder name")] string? bindingName = null,
		[Description("Optional JSON array of row objects")] string? rows = null) =>
		$"""
		 Use clio mcp server `{CreateDataBindingDbTool.CreateDataBindingDbToolName}` to create a DB-first data binding
		 for schema `{schemaName}` in package `{packageName}` on environment `{environmentName}`.
		 For canonical workflow selection, call `{GuidanceGetTool.ToolName}` with `name` set to `data-bindings`
		 before choosing this DB-first path.
		 Prefer `sync-schemas` with inline `seed-rows` as the canonical batched path. Use
		 `{CreateDataBindingDbTool.CreateDataBindingDbToolName}` only for explicit fallback or standalone binding work.
		 When the task is standalone lookup seeding in an MCP workflow, prefer this tool over dropping to direct SQL commands.
		 Pass `environment-name` `{environmentName}` exactly as provided.
		 Use `binding-name` `{bindingName ?? "<default: same as schema>"}` and provide `rows`
		 `{rows ?? "<not provided>"}` as a JSON array of objects each with a `values` key.
		 When the app is multilingual, ask the user for translations and put them in each row's optional
		 `localizations` key, keyed by culture, then column (for example `uk-UA` → `Name` → text); only active cultures and
		 localizable columns are accepted. To translate rows that already exist, call the tool again with the same rows.
		 The saved column set is every column the binding already stores, plus the primary key and the columns the rows reference;
		 a stored column the schema no longer has is dropped with a warning naming it.
		 Unrelated runtime-only columns are not blockers, but explicitly requested unsupported runtime columns still fail.
		 A binary column (Binary or File) may be named in a row only with `null`: it is bound, and the platform stores the
		 live value; write the file itself through its own tool, for example `upload-printable-template` for a printable template.
		 `force-update-columns` is the complete list of columns marked "update on install": it replaces the stored marks, an
		 empty list clears them (each cleared mark is named in a warning), and a key or unbound column is refused.
		 `refresh` re-saves the existing binding as stored with the bound rows that still exist, and names each dropped row.
		 To see first what the call would do, send it with `resolve-only` `true`: nothing is written, and `rows-resolved` says for each
		 row whether it would be created or bound to an existing record. It is a snapshot; the site can change before the real call.
		 A `SysSettingsValue` binding always carries `SysSettings` and `TextValue` too, because the platform reads both while it saves it; a row of a SecureText setting is refused, so its secret never ships.
		 After the remote mutation, read back from Creatio instead of treating the request payload or install log as proof.
		 To sync the result to a local workspace after the DB write, use `restore-workspace` separately.
		 {FileSystemModeNote}
		 """;

	/// <summary>
	/// Builds a prompt for upserting a row in a DB-first data binding.
	/// </summary>
	[McpServerPrompt(Name = UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName),
	 Description("Prompt to upsert a row in a DB-first data binding")]
	public static string UpsertDataBindingRowDb(
		[Required] [Description("Creatio environment name")] string environmentName,
		[Required] [Description("Target package name")] string packageName,
		[Required] [Description("Binding folder name")] string bindingName,
		[Required] [Description("Row values JSON")] string values) =>
		$"""
		 Use clio mcp server `{UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName}` to upsert a row in binding
		 `{bindingName}` under package `{packageName}` on environment `{environmentName}`.
		 For canonical workflow selection and verification discipline, call `{GuidanceGetTool.ToolName}` with `name`
		 set to `data-bindings` when the overall binding path is not already fixed.
		 The binding must already exist. If it does not, call `{CreateDataBindingDbTool.CreateDataBindingDbToolName}`
		 first and then retry the row upsert.
		 Pass `environment-name` `{environmentName}` and `values` `{values}` exactly as provided.
		 The binding keeps every column it stores, plus the primary key and the columns of the upsert payload.
		 After the remote mutation, read back from Creatio instead of treating the request payload or install log as proof.
		 To sync the result to a local workspace after the DB write, use `restore-workspace` separately.
		 {FileSystemModeNote}
		 """;

	/// <summary>
	/// Builds a prompt for removing a row from a DB-first data binding.
	/// </summary>
	[McpServerPrompt(Name = RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName),
	 Description("Prompt to remove a row from a DB-first data binding")]
	public static string RemoveDataBindingRowDb(
		[Required] [Description("Creatio environment name")] string environmentName,
		[Required] [Description("Target package name")] string packageName,
		[Required] [Description("Binding folder name")] string bindingName,
		[Required] [Description("Primary-key value")] string keyValue) =>
		$"""
		 Use clio mcp server `{RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName}` to remove the row with
		 primary key `{keyValue}` from binding `{bindingName}` under package `{packageName}` on environment
		 `{environmentName}`.
		 For canonical workflow selection and verification discipline, call `{GuidanceGetTool.ToolName}` with `name`
		 set to `data-bindings` when the overall binding path is not already fixed.
		 Pass `environment-name` `{environmentName}` exactly as provided.
		 When the last bound row is removed, the tool also deletes the package schema data record from the remote DB.
		 When rows remain, the binding is re-saved with every column it stores.
		 After the remote mutation, read back from Creatio instead of treating the request payload or install log as proof.
		 {FileSystemModeNote}
		 """;

	/// <summary>
	/// Builds a prompt for deleting a DB-first data binding from its package while keeping the bound records.
	/// </summary>
	[McpServerPrompt(Name = DeleteDataBindingDbTool.DeleteDataBindingDbToolName),
	 Description("Prompt to delete a DB-first data binding and keep its records")]
	public static string DeleteDataBindingDb(
		[Required] [Description("Creatio environment name")] string environmentName,
		[Required] [Description("Target package name")] string packageName,
		[Required] [Description("Binding folder name")] string bindingName) =>
		$"""
		 Use clio mcp server `{DeleteDataBindingDbTool.DeleteDataBindingDbToolName}` to delete binding `{bindingName}`
		 from package `{packageName}` on environment `{environmentName}`.
		 For canonical workflow selection and verification discipline, call `{GuidanceGetTool.ToolName}` with `name`
		 set to `data-bindings` when the overall binding path is not already fixed.
		 Pass `environment-name` `{environmentName}` exactly as provided.
		 The tool deletes only the package schema data record: the records the binding held stay in the table, and
		 the next package export ships without the binding. It works for a binding with rows and for an empty one.
		 To delete a live record together with its binding row, use
		 `{RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName}` instead.
		 After the remote mutation, read back from Creatio instead of treating the request payload or install log as proof.
		 {FileSystemModeNote}
		 """;
}
