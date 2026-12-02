using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

public class DeleteSchemaTool(
	DeleteSchemaCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver) : BaseTool<DeleteSchemaOptions>(command, logger, commandResolver) {

	internal const string DeleteSchemaToolName = "delete-schema";
	internal const string SchemaUidArgumentName = "schema-uid";

	/// <summary>
	/// Spellings an agent is likely to use for an argument of this tool, mapped to the wire name. A misspelled guard
	/// would otherwise be dropped at bind time and the delete would run unguarded.
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> LegacyAliases =
		new Dictionary<string, string>(McpToolArgumentSupport.EnvironmentNameAliases, StringComparer.OrdinalIgnoreCase) {
			["expected-checksum"] = "checksum",
			["expectedChecksum"] = "checksum",
			["schemaUId"] = SchemaUidArgumentName,
			["schema-u-id"] = SchemaUidArgumentName,
			["schemaUid"] = SchemaUidArgumentName,
			["target-schema-uid"] = SchemaUidArgumentName,
			["packageName"] = "package-name",
			["package"] = "package-name",
			["schemaName"] = "schema-name",
			["workspacePath"] = "workspace-path"
		};
	[McpServerTool(Name = DeleteSchemaToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Deletes a schema from a Creatio environment.

				 Two modes:
				 - workspace (default): schema must belong to a package listed in the supplied workspace path.
				   Uses WorkspaceExplorerService.svc/GetWorkspaceItems + Delete.
				 - remote (`remote: true`): deletes the schema directly from the target environment by name,
				   bypassing workspace validation. Supply only `schema-name` and `environment-name`.

				 Supports any workspace item type, including entity, client unit, source code, process,
				 DCM, process user task, campaign, service, addon, Copilot intent, localization schemas,
				 as well as SQL scripts, data bindings, and assemblies.

				 File system mode: the platform delete removes database records only. When the environment is in
				 file system mode, the tool also removes the item's folders (`Schemas/<name>/`,
				 `Resources/<name>.*/`, `Data/<name>/`, `SqlScripts/<name>/`, `Assemblies/<name>/`) from the
				 package folder on this machine (`Terrasoft.Configuration/Pkg/<package>` under the environment's
				 registered `EnvironmentPath`; a package linked with `link-from-repository` is changed in the
				 repository). When it cannot reach that folder or read the mode, the result carries a warning that
				 lists the folders left behind; remove them by hand, otherwise the next `pkg-to-db` registers the
				 item again.

				 Deleting an entity schema does not drop its database table, columns or data; the result says so.

				 GUARDED DELETE (compensation of a schema you created): pass `schema-uid`, `package-name` and
				 `checksum` to delete only that exact layer, and only while it is unchanged. Each precondition is
				 checked before anything is deleted; a refusal fails with
				 `Delete refused (conflict: <reason>): ... Nothing was deleted.` where reason is
				 `schema-uid-mismatch`, `package-mismatch`, `ambiguous-target`, `checksum-mismatch` or
				 `checksum-unavailable` (the checksum is never skipped when it cannot be verified). Without these
				 arguments the first layer with the name is deleted, as before.

				 This operation is destructive and cannot be undone.
				 """)]
	public CommandExecutionResult DeleteSchema(
		[Description("Delete schema parameters")] [Required] DeleteSchemaArgs args
	) {
		string? argumentError = McpToolArgumentSupport.BuildLegacyAliasError(args.ExtensionData, LegacyAliases, ".",
			"Valid: schema-name, environment-name, workspace-path, remote, schema-uid, package-name, checksum. Nothing was deleted.");
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return CommandExecutionResult.FromValidationError(argumentError);
		}
		DeleteSchemaOptions options = new() {
			SchemaName = args.SchemaName,
			Environment = args.EnvironmentName,
			WorkspacePath = args.WorkspacePath,
			Remote = args.Remote ?? false,
			SchemaUId = args.SchemaUId,
			PackageName = args.PackageName,
			Checksum = args.Checksum
		};
		return InternalExecute<DeleteSchemaCommand>(options);
	}
}

public record DeleteSchemaArgs(
	[property:JsonPropertyName("schema-name")]
	[Description("Schema name to delete")]
	[Required]
	string SchemaName,

	[property:JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	string EnvironmentName,

	[property:JsonPropertyName("workspace-path")]
	[Description("Absolute path to the local workspace that owns the schema. Required when `remote` is false.")]
	string WorkspacePath,

	[property:JsonPropertyName("remote")]
	[Description("If true, delete the schema directly from the remote environment by name, no workspace required. Default: false")]
	bool? Remote,

	[property:JsonPropertyName("schema-uid")]
	[Description("Optional. UId of the exact schema layer to delete. The delete is refused (`conflict: schema-uid-mismatch`) when no layer named `schema-name` has it.")]
	string? SchemaUId = null,

	[property:JsonPropertyName("package-name")]
	[Description("Optional. Package the schema layer must be stored in. The delete is refused (`conflict: package-mismatch`) when the named schema is not stored there.")]
	string? PackageName = null,

	[property:JsonPropertyName("checksum")]
	[Description("Optional. The SysSchema checksum the schema had when you read or saved it (for a page, `editable.checksum` from get-page). The delete is refused (`conflict: checksum-mismatch`) when the stored checksum differs, and (`conflict: checksum-unavailable`) when it is empty or cannot be read. Never retry with the reported actual checksum without the user's confirmation.")]
	string? Checksum = null
) {
	/// <summary>
	/// Gets the arguments that match no parameter; any of them refuses the call.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
