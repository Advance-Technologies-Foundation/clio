using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool for creating a DB-first package data binding.
/// </summary>
public class CreateDataBindingDbTool(
	CreateDataBindingDbCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<CreateDataBindingDbOptions>(command, logger, commandResolver) {
	internal const string CreateDataBindingDbToolName = "create-data-binding-db";

	[McpServerTool(Name = CreateDataBindingDbToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Creates a DB-first package data binding by saving data directly to the remote Creatio database. "
		+ "A row may carry 'localizations' (culture -> column -> text) to store lookup values in other cultures; "
		+ "re-running it with existing rows adds translations without rewriting the rows. "
		+ "A re-save keeps every column the binding already stores, plus the columns the rows name. A binary column "
		+ "(Binary, File) is bound with a null value and never written; set a printable template with "
		+ "upload-printable-template. Platform warnings of the save are reported. An existing binding of another schema is refused. resolve-only=true writes nothing and answers what the call would do: a snapshot, and for an ambiguous Name the real call may pick another record.")]
	public DataBindingDbExecutionResult CreateDataBindingDb(
		[Description("Parameters: environment-name, package-name, schema-name (all required); binding-name, rows, force-update-columns, refresh, resolve-only (optional)")]
		[Required]
		CreateDataBindingDbArgs args) {
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".",
			CreateDataBindingDbArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return DataBindingDbExecutionResult.FromArgumentError(CommandExecutionResult.FromValidationError(aliasError));
		}
		CreateDataBindingDbOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = args.PackageName,
			SchemaName = args.SchemaName,
			BindingName = args.BindingName,
			RowsJson = args.RowsJson,
			ForceUpdateColumns = ForceUpdateColumnsArgument.ToOption(args.ForceUpdateColumns),
			Refresh = args.Refresh ?? false,
			ResolveOnly = args.ResolveOnly == true
		};
		CreateDataBindingDbCommand? ran = null;
		CommandExecutionResult result = InternalExecute<CreateDataBindingDbCommand>(options, command => ran = command);
		return DataBindingDbExecutionResult.From(result, ran?.Outcome);
	}
}

/// <summary>
/// MCP tool for upserting a single row in a remote DB-first data binding.
/// </summary>
public class UpsertDataBindingRowDbTool(
	UpsertDataBindingRowDbCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<UpsertDataBindingRowDbOptions>(command, logger, commandResolver) {
	internal const string UpsertDataBindingRowDbToolName = "upsert-data-binding-row-db";

	[McpServerTool(Name = UpsertDataBindingRowDbToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Upserts a single row in a remote DB-first data binding. The re-save keeps every column the binding "
		+ "already stores. A binary column (Binary, File) takes only null and is never written.")]
	public DataBindingDbExecutionResult UpsertDataBindingRowDb(
		[Description("Parameters: environment-name, package-name, binding-name, values (all required)")]
		[Required]
		UpsertDataBindingRowDbArgs args) {
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".",
			UpsertDataBindingRowDbArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return DataBindingDbExecutionResult.FromArgumentError(CommandExecutionResult.FromValidationError(aliasError));
		}
		UpsertDataBindingRowDbOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = args.PackageName,
			BindingName = args.BindingName,
			ValuesJson = args.ValuesJson
		};
		UpsertDataBindingRowDbCommand? ran = null;
		CommandExecutionResult result = InternalExecute<UpsertDataBindingRowDbCommand>(options, command => ran = command);
		return DataBindingDbExecutionResult.From(result, ran?.Outcome);
	}
}

/// <summary>
/// MCP tool for removing a row from a remote DB-first data binding.
/// </summary>
public class RemoveDataBindingRowDbTool(
	RemoveDataBindingRowDbCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<RemoveDataBindingRowDbOptions>(command, logger, commandResolver) {
	internal const string RemoveDataBindingRowDbToolName = "remove-data-binding-row-db";

	[McpServerTool(Name = RemoveDataBindingRowDbToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("DELETES THE LIVE RECORD by primary-key value, not just its binding, then drops the package schema data record when no bound rows remain. No confirm argument and no undo, so get the user's agreement first. To stop shipping a value without destroying the row, upsert the binding instead.")]
	public DataBindingDbExecutionResult RemoveDataBindingRowDb(
		[Description("Parameters: environment-name, package-name, binding-name, key-value (all required)")]
		[Required]
		RemoveDataBindingRowDbArgs args) {
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".",
			RemoveDataBindingRowDbArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return DataBindingDbExecutionResult.FromArgumentError(CommandExecutionResult.FromValidationError(aliasError));
		}
		RemoveDataBindingRowDbOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = args.PackageName,
			BindingName = args.BindingName,
			KeyValue = args.KeyValue
		};
		RemoveDataBindingRowDbCommand? ran = null;
		CommandExecutionResult result = InternalExecute<RemoveDataBindingRowDbCommand>(options, command => ran = command);
		return DataBindingDbExecutionResult.From(result, ran?.Outcome);
	}
}

/// <summary>
/// MCP tool for deleting a remote DB-first data binding from its package.
/// </summary>
public class DeleteDataBindingDbTool(
	DeleteDataBindingDbCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<DeleteDataBindingDbOptions>(command, logger, commandResolver) {
	internal const string DeleteDataBindingDbToolName = "delete-data-binding-db";

	[McpServerTool(Name = DeleteDataBindingDbToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Deletes a DB-first data binding from the package; the bound records stay in the table. "
		+ "Use it to drop a binding created by mistake or left empty. The next package export ships without it.")]
	public DataBindingDbExecutionResult DeleteDataBindingDb(
		[Description("Parameters: environment-name, package-name, binding-name (all required)")]
		[Required]
		DeleteDataBindingDbArgs args) {
		DeleteDataBindingDbOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = args.PackageName,
			BindingName = args.BindingName
		};
		// One delete-data-binding-db call sends one write, the binding delete; everything before it reads.
		DeleteDataBindingDbCommand? ran = null;
		CommandExecutionResult result = InternalExecute<DeleteDataBindingDbCommand>(options, command => ran = command, soleWriteCall: true);
		return DataBindingDbExecutionResult.From(result, ran?.Outcome);
	}
}

/// <summary>
///     MCP surface for <see cref="ReadDataBindingDbCommand" />: reports which columns a DB-first binding ships.
/// </summary>
public class ReadDataBindingDbTool(
	ReadDataBindingDbCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<ReadDataBindingDbOptions>(command, logger, commandResolver) {

	internal const string ReadDataBindingDbToolName = "read-data-binding-db";

	/// <summary>
	///     Reads a binding's shipped column set from the environment.
	/// </summary>
	[McpServerTool(Name = ReadDataBindingDbToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Reads a DB-first binding and what it ships. It reports the entity schema, row count, the bound column set, and "
		+ "each row's values. Only the columns a binding was created with transfer, so check this rather than the "
		+ "live record. Localizable columns appear inline here but in a Localization folder in a package export. "
		+ "The column set is what the binding stores, binary columns included; a binary value is shown as "
		+ "<binary, N bytes>, never its content. "
		+ "Prints bound values — treat a binding over a settings or credential schema as sensitive output.")]
	public DataBindingDbExecutionResult ReadDataBindingDb(
		[Description("Parameters: environment-name, package-name, binding-name (all required)")]
		[Required]
		ReadDataBindingDbArgs args){
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".",
			ReadDataBindingDbArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return DataBindingDbExecutionResult.FromArgumentError(CommandExecutionResult.FromValidationError(aliasError));
		}
		ReadDataBindingDbOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = args.PackageName,
			BindingName = args.BindingName
		};
		ReadDataBindingDbCommand? ran = null;
		CommandExecutionResult result = InternalExecute<ReadDataBindingDbCommand>(options, command => ran = command);
		return DataBindingDbExecutionResult.From(result, ran?.Outcome);
	}

}

/// <summary>
///     Arguments for the <c>read-data-binding-db</c> MCP tool.
/// </summary>
public sealed record ReadDataBindingDbArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the remote environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Binding folder name, i.e. the SysPackageSchemaData.Name")]
	[property: Required]
	string BindingName
) {
	internal const string ValidArguments = "Valid: environment-name, package-name, binding-name.";

	/// <summary>Arguments the call named that the tool does not declare; refused with a rename hint.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>create-data-binding-db</c> MCP tool.
/// </summary>
public sealed record CreateDataBindingDbArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the remote environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name for the binding")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Optional binding folder name; defaults to <schema>")]
	string? BindingName = null,

	[property: JsonPropertyName("rows")]
	[property: Description("Optional JSON array of row objects, each with a 'values' key containing column name-value pairs "
		+ "and an optional 'localizations' key keyed by culture, then column, with text values, e.g. "
		+ "[{\"values\":{\"Name\":\"New\"},\"localizations\":{\"uk-UA\":{\"Name\":\"Нове\"}}}]. "
		+ "A binary column takes only null: it is bound with the value the record holds and never written.")]
	string? RowsJson = null,

	[property: JsonPropertyName("force-update-columns")]
	[property: Description(ForceUpdateColumnsArgument.Description)]
	IReadOnlyList<string>? ForceUpdateColumns = null,

	[property: JsonPropertyName("refresh")]
	[property: Description("When true, re-saves the existing binding as stored (columns, keys, marks, install type) "
		+ "with the bound rows that still exist, so its snapshot takes the live values; each dropped row is warned about. "
		+ "Refused for an unknown binding, with rows, with a schema-name other than the binding's, for a binding that "
		+ "stores no rows, and when none of its rows exists any more. Accepts force-update-columns.")]
	bool? Refresh = null,

	[property: JsonPropertyName("resolve-only")]
	[property: Description(CreateDataBindingDbArgs.ResolveOnlyDescription)]
	bool? ResolveOnly = null
) {
	internal const string ResolveOnlyDescription =
		"Optional. true writes nothing on the site or in the package: it runs the checks and reads of the real call and "
		+ "answers in rows-resolved what that call would do with each row. A refusal is the one the real call gives. The "
		+ "answer is a snapshot: the site can change before the real call, and when several records carry a Name "
		+ "(name-candidates) the real call may pick another record. Not with refresh.";

	internal const string ValidArguments =
		"Valid: environment-name, package-name, schema-name, binding-name, rows, force-update-columns, refresh, resolve-only.";

	/// <summary>Arguments the call named that the tool does not declare; refused with a rename hint.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>upsert-data-binding-row-db</c> MCP tool.
/// </summary>
public sealed record UpsertDataBindingRowDbArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the remote environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Binding folder name")]
	[property: Required]
	string BindingName,

	[property: JsonPropertyName("values")]
	[property: Description("Row values as JSON object keyed by column name. A binary column takes only null: it is "
		+ "bound with the value the record holds and never written.")]
	[property: Required]
	string ValuesJson
) {
	internal const string ValidArguments = "Valid: environment-name, package-name, binding-name, values.";

	/// <summary>Arguments the call named that the tool does not declare; refused with a rename hint.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>remove-data-binding-row-db</c> MCP tool.
/// </summary>
public sealed record RemoveDataBindingRowDbArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the remote environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Binding folder name")]
	[property: Required]
	string BindingName,

	[property: JsonPropertyName("key-value")]
	[property: Description("Primary-key value of the row to remove")]
	[property: Required]
	string KeyValue
) {
	internal const string ValidArguments = "Valid: environment-name, package-name, binding-name, key-value.";

	/// <summary>Arguments the call named that the tool does not declare; refused with a rename hint.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// The <c>force-update-columns</c> argument of the binding tools: an array of column names in MCP, a comma-separated
/// list on the CLI.
/// </summary>
internal static class ForceUpdateColumnsArgument {
	/// <summary>The argument description, shared by both binding tools.</summary>
	internal const string Description = "Optional array of columns an install overwrites on an environment that already "
		+ "has the row: the complete set of 'update on install' marks, replacing the stored ones. The key columns are kept "
		+ "and cannot be listed; every listed column must be bound. An empty array clears every mark (each cleared mark "
		+ "is warned about). Omit it to keep the stored marks.";

	/// <summary>
	/// Maps the MCP value to the CLI option: <see langword="null"/> stays omitted, and an empty array becomes the
	/// single empty entry the CLI parser gives for <c>""</c>, which clears every mark.
	/// </summary>
	internal static IEnumerable<string>? ToOption(IReadOnlyList<string>? columns) {
		if (columns is null) {
			return null;
		}
		return columns.Count == 0 ? [string.Empty] : columns;
	}
}

/// <summary>
/// Arguments for the <c>delete-data-binding-db</c> MCP tool.
/// </summary>
public sealed record DeleteDataBindingDbArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the remote environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Binding folder name")]
	[property: Required]
	string BindingName
);
