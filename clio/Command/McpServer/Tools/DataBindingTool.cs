using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool for creating package data bindings from runtime schemas.
/// </summary>
public class CreateDataBindingTool(
	CreateDataBindingCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IDataBindingTemplateCatalog templateCatalog)
	: BaseTool<CreateDataBindingOptions>(command, logger, commandResolver) {
	internal const string CreateDataBindingToolName = "create-data-binding";

	[McpServerTool(Name = CreateDataBindingToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	// Worker even though a built-in offline template can satisfy the call without a round-trip: the other
	// branch resolves the environment (InternalExecute<CreateDataBindingCommand>) and the display-value
	// resolver reads runtime lookup data, so this tool CAN block on Creatio. Its two siblings in this file
	// cannot, and are classified in-process.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Creates or regenerates a package data binding from a built-in template or a runtime entity schema, or with from-environment writes one existing DB binding to disk exactly as the platform package export does. Without values (template mode) a column of a type a binding cannot carry is skipped with a warning; a binary column (Binary, File) takes its type from the designer schema and its value as base64 or a workspace file.")]
	public CommandExecutionResult CreateDataBinding(
		[Description("create-data-binding parameters")]
		[Required]
		CreateDataBindingArgs args) {
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".", CreateDataBindingArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return CommandExecutionResult.FromValidationError(aliasError);
		}
		CreateDataBindingOptions options = new() {
			Environment = args.EnvironmentName,
			PackageName = args.PackageName,
			SchemaName = args.SchemaName ?? string.Empty,
			BindingName = args.BindingName,
			InstallType = args.InstallType ?? 0,
			ValuesJson = args.ValuesJson,
			LocalizationsJson = args.LocalizationsJson,
			FromEnvironment = args.FromEnvironment ?? false,
			ForceUpdateColumns = ForceUpdateColumnsArgument.ToOption(args.ForceUpdateColumns),
			WorkspacePath = DataBindingToolPathValidator.ValidateWorkspacePath(args.WorkspacePath)
		};
		return !options.FromEnvironment && templateCatalog.HasTemplate(options.SchemaName)
			? InternalExecute(options)
			: InternalExecute<CreateDataBindingCommand>(options);
	}
}

/// <summary>
/// MCP tool for adding or replacing a row inside an existing binding.
/// </summary>
public class AddDataBindingRowTool(AddDataBindingRowCommand command, ILogger logger)
	: BaseTool<AddDataBindingRowOptions>(command, logger) {
	internal const string AddDataBindingRowToolName = "add-data-binding-row";

	[McpServerTool(Name = AddDataBindingRowToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	// In-process, correcting the inventory's file-level Worker signal: AddDataBindingRowOptions is NOT an
	// EnvironmentOptions (the tool cannot even accept an environment) and the service builds the row with
	// allowRemoteDisplayValueResolution: false, so no path here can block on Creatio. The Worker signal was
	// inherited from the environment-scoped create-data-binding sibling in this same file.
	[McpToolExecution(
		Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Adds or replaces a row in an existing local package data binding.")]
	public CommandExecutionResult AddDataBindingRow(
		[Description("add-data-binding-row parameters")]
		[Required]
		AddDataBindingRowArgs args) {
		AddDataBindingRowOptions options = new() {
			PackageName = args.PackageName,
			BindingName = args.BindingName,
			ValuesJson = args.ValuesJson,
			LocalizationsJson = args.LocalizationsJson,
			WorkspacePath = DataBindingToolPathValidator.ValidateWorkspacePath(args.WorkspacePath)
		};
		return InternalExecute(options);
	}
}

/// <summary>
/// MCP tool for removing a row from an existing binding.
/// </summary>
public class RemoveDataBindingRowTool(RemoveDataBindingRowCommand command, ILogger logger)
	: BaseTool<RemoveDataBindingRowOptions>(command, logger) {
	internal const string RemoveDataBindingRowToolName = "remove-data-binding-row";

	[McpServerTool(Name = RemoveDataBindingRowToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	// In-process for the same reason as add-data-binding-row: RemoveDataBindingRowOptions is not an
	// EnvironmentOptions and RemoveRow only rewrites local workspace binding files.
	[McpToolExecution(
		Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Removes a row from an existing local package data binding by primary-key value.")]
	public CommandExecutionResult RemoveDataBindingRow(
		[Description("remove-data-binding-row parameters")]
		[Required]
		RemoveDataBindingRowArgs args) {
		RemoveDataBindingRowOptions options = new() {
			PackageName = args.PackageName,
			BindingName = args.BindingName,
			KeyValue = args.KeyValue,
			WorkspacePath = DataBindingToolPathValidator.ValidateWorkspacePath(args.WorkspacePath)
		};
		return InternalExecute(options);
	}
}

internal static class DataBindingToolPathValidator {
	internal static string ValidateWorkspacePath(string workspacePath) {
		if (string.IsNullOrWhiteSpace(workspacePath)) {
			throw new InvalidOperationException("workspace-path is required.");
		}

		if (!Path.IsPathRooted(workspacePath)) {
			throw new InvalidOperationException(
				$"Workspace path must be absolute: {workspacePath}. " +
				"Provide a full path such as C:\\Projects\\MyWorkspace.");
		}

		// Tested on the full path too: Windows also reads "//host/share" and "/\host\share" as a share, and keeps an
		// NT path such as "\??\UNC\host\share" as it is.
		string fullPath = Path.GetFullPath(workspacePath);
		if (workspacePath.StartsWith(@"\\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\", StringComparison.Ordinal)
			|| fullPath.StartsWith(@"\??\", StringComparison.Ordinal)) {
			throw new InvalidOperationException(
				$"Workspace path must be a local absolute path, not a network share: {workspacePath}");
		}

		if (!Directory.Exists(fullPath)) {
			throw new InvalidOperationException(
				$"Workspace path not found: {fullPath}. " +
				"Verify the directory exists and the path is correct.");
		}

		return fullPath;
	}
}

/// <summary>
/// Arguments for the <c>create-data-binding</c> MCP tool.
/// </summary>
public sealed record CreateDataBindingArgs(
	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name inside the workspace; a plain folder name under packages/, without path separators or '..'")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("workspace-path")]
	[property: Description("Absolute workspace root containing .clio/workspaceSettings.json, not the package directory. The package is resolved under packages/<package-name> beneath that root.")]
	[property: Required]
	string WorkspacePath,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name used to build the binding descriptor. The built-in offline template currently includes SysSettings. Required unless from-environment is true; with it, it must match the binding's schema.")]
	string? SchemaName = null,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Optional binding folder name; defaults to <schema>. A plain folder name under the package Data folder, without path separators or '..'")]
	string? BindingName = null,

	[property: JsonPropertyName("install-type")]
	[property: Description("Optional descriptor install type; defaults to 0")]
	int? InstallType = null,

	[property: JsonPropertyName("values")]
	[property: Description("Optional JSON object keyed by column name for the initial row. If the GUID primary key is omitted or null, create-data-binding generates it automatically. For lookup and image-reference columns, pass either a scalar value or an object like {\"value\":\"...\",\"displayValue\":\"...\"}; if displayValue is omitted, create-data-binding resolves it from Creatio when runtime lookup data is available. For image-content and binary (Binary, File) columns, pass either an existing base64 string or a local file path inside the workspace and clio will encode that file; a path outside the workspace, through a symbolic link, or to a missing file is refused.")]
	string? ValuesJson = null,

	[property: JsonPropertyName("localizations")]
	[property: Description("Optional JSON object keyed by culture name (for example en-US) then column name. Columns may appear only here; they are included in the descriptor without inventing base values. Input validation failures preserve existing binding files.")]
	string? LocalizationsJson = null,
	[property: JsonPropertyName("environment-name")]
	[property: Description("Optional Creatio environment name used only when the schema is not covered by a built-in offline template, and required with from-environment")]
	string? EnvironmentName = null,

	[property: JsonPropertyName("from-environment")]
	[property: Description("When true, writes the existing DB binding binding-name of package-name from environment-name to disk exactly as the platform package export does: the DB binding UId, its columns, its stored rows and every culture's Localization file. Replaces only that binding folder, unlike pkg-to-file-system, which exports the whole environment. Cannot be combined with values or localizations.")]
	bool? FromEnvironment = null,

	[property: JsonPropertyName("force-update-columns")]
	[property: Description(ForceUpdateColumnsArgument.Description + " The stored marks are those of the existing "
		+ "descriptor.json. Cannot be combined with from-environment.")]
	IReadOnlyList<string>? ForceUpdateColumns = null
) {
	internal const string ValidArguments = "Valid: package-name, workspace-path, schema-name, binding-name, install-type, "
		+ "values, localizations, environment-name, from-environment, force-update-columns.";

	/// <summary>Arguments the call named that the tool does not declare; refused with a rename hint.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>add-data-binding-row</c> MCP tool.
/// </summary>
public sealed record AddDataBindingRowArgs(
	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name inside the workspace; a plain folder name under packages/, without path separators or '..'")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Binding folder name under package Data; a plain folder name, without path separators or '..'")]
	[property: Required]
	string BindingName,

	[property: JsonPropertyName("workspace-path")]
	[property: Description("Absolute workspace root containing .clio/workspaceSettings.json, not the package directory. The package is resolved under packages/<package-name> beneath that root.")]
	[property: Required]
	string WorkspacePath,

	[property: JsonPropertyName("values")]
	[property: Description("JSON object keyed by column name for the row to add or replace. If the GUID primary key is omitted or null, add-data-binding-row generates it automatically. For non-null lookup and image-reference columns, pass an object like {\"value\":\"...\",\"displayValue\":\"...\"}. For image-content columns, pass either an existing base64 string or a local file path inside the workspace and clio will encode that file; a path outside the workspace or through a symbolic link is refused.")]
	[property: Required]
	string ValuesJson,

	[property: JsonPropertyName("localizations")]
	[property: Description("Optional JSON object keyed by culture name (for example en-US) then column name")]
	string? LocalizationsJson = null
);

/// <summary>
/// Arguments for the <c>remove-data-binding-row</c> MCP tool.
/// </summary>
public sealed record RemoveDataBindingRowArgs(
	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name inside the workspace; a plain folder name under packages/, without path separators or '..'")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("binding-name")]
	[property: Description("Binding folder name under package Data; a plain folder name, without path separators or '..'")]
	[property: Required]
	string BindingName,

	[property: JsonPropertyName("workspace-path")]
	[property: Description("Absolute workspace root containing .clio/workspaceSettings.json, not the package directory. The package is resolved under packages/<package-name> beneath that root.")]
	[property: Required]
	string WorkspacePath,

	[property: JsonPropertyName("key-value")]
	[property: Description("Primary-key value of the row to remove")]
	[property: Required]
	string KeyValue
);
