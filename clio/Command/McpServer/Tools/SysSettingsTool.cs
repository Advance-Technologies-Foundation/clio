using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for reading a single Creatio system setting by code.
/// </summary>
[McpServerToolType]
public sealed class SysSettingGetTool(IToolCommandResolver commandResolver,
	ISysSettingFailureClassifier failures) {

	internal const string GetSysSettingToolName = "get-sys-setting";

	[McpServerTool(Name = GetSysSettingToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Reads the value of a Creatio system setting by code. Returns the raw string value for the All Users default, " +
	             "and the setting's definition (id, name, description, value type, Lookup schema and flags) when it exists. " +
	             "Returns an empty value with success:true when the setting exists but has no All Users value. " +
	             "A code that does not exist answers success:false with error-category NotFound; a rejected session answers success:false with an authentication error. Use list-sys-settings to discover available codes.")]
	public SysSettingGetResult GetSysSetting(
		[Description("Parameters: environment-name (required), code (required)")]
		[Required]
		GetSysSettingArgs args) {
		SysSettingsCommand command;
		try {
			command = commandResolver.Resolve<SysSettingsCommand>(
				new EnvironmentOptions { Environment = args.EnvironmentName });
		} catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, "reading sys-setting");
			return new SysSettingGetResult(false, args.Code ?? string.Empty, string.Empty, failure.Error,
				failure.Category, failure.Cause, failure.RecoveryAction, failure.CorrelationId);
		}
		return command.TryGetSysSetting(args);
	}
}

/// <summary>
/// MCP tool surface for listing all Creatio system settings with their default values.
/// </summary>
[McpServerToolType]
public sealed class SysSettingsListTool(IToolCommandResolver commandResolver,
	ISysSettingFailureClassifier failures) {

	internal const string ListSysSettingsToolName = "list-sys-settings";

	[McpServerTool(Name = ListSysSettingsToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Lists Creatio system settings with their All-Users default values. " +
	             "Binary settings (e.g. the logo) are listed with value <binary>; set them via update-sys-setting value-file-path. " +
	             "Useful to discover settings before calling get-sys-setting or update-sys-setting.")]
	public SysSettingsListResult ListSysSettings(
		[Description("Parameters: environment-name (required)")]
		[Required]
		ListSysSettingsArgs args) {
		SysSettingsCommand command;
		try {
			command = commandResolver.Resolve<SysSettingsCommand>(
				new EnvironmentOptions { Environment = args.EnvironmentName });
		} catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, "listing sys-settings");
			return new SysSettingsListResult(false, Array.Empty<SysSettingItem>(), failure.Error,
				failure.Category, failure.Cause, failure.RecoveryAction, failure.CorrelationId);
		}
		return command.TryListSysSettings(args);
	}
}

/// <summary>
/// MCP tool surface for creating a Creatio system setting.
/// </summary>
[McpServerToolType]
public sealed class SysSettingCreateTool(IToolCommandResolver commandResolver,
	ISysSettingFailureClassifier failures) {

	internal const string CreateSysSettingToolName = "create-sys-setting";

	[McpServerTool(Name = CreateSysSettingToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Creates a new Creatio system setting and optionally assigns an initial value. " +
	             "Allowed value-type-name values match Creatio internal names: Text, ShortText (Text 50), " +
	             "MediumText (Text 250), LongText (Text 500), SecureText (Encrypted string), MaxSizeText (Unlimited), " +
	             "Boolean, DateTime, Date, Time, Integer, Money (Currency), Float (Decimal), Lookup, Binary. " +
	             "Aliases accepted: Currency = Money, Decimal = Float. " +
	             "For a Binary setting (e.g. the logo), set the value via update-sys-setting value-file-path; download exact bytes via clio-run command=download-sys-setting-file with a required file-name. " +
	             "For Lookup type, reference-schema-name is required. " +
	             "The setting exists only on the target environment; to ship it with a package, see get-guidance name=sys-settings. " +
	             "The destructive counterpart is delete-sys-setting.")]
	public SysSettingCreateResult CreateSysSetting(
		[Description("Parameters: environment-name, code, name, value-type-name (required); value, description, is-cacheable, is-personal (optional)")]
		[Required]
		CreateSysSettingArgs args) {
		SysSettingsCommand command;
		try {
			command = commandResolver.Resolve<SysSettingsCommand>(
				new EnvironmentOptions { Environment = args.EnvironmentName });
		} catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, "creating sys-setting");
			return new SysSettingCreateResult(false, args.Code ?? string.Empty, args.ValueTypeName ?? string.Empty,
				null, failure.Error, Warning: null, failure.Category, failure.Cause, failure.RecoveryAction,
				failure.CorrelationId);
		}
		return command.TryCreateSysSetting(args);
	}
}

/// <summary>
/// MCP tool surface for updating the value of an existing Creatio system setting.
/// </summary>
[McpServerToolType]
public sealed class SysSettingUpdateTool(IToolCommandResolver commandResolver,
	ISysSettingFailureClassifier failures) {

	internal const string UpdateSysSettingToolName = "update-sys-setting";

	[McpServerTool(Name = UpdateSysSettingToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Updates the All-Users default value of an existing Creatio system setting. " +
	             "The setting must already exist; use create-sys-setting to register a new one first. " +
	             "For a Binary setting (e.g. the logo) pass value-file-path instead of value; clio reads and Base64-encodes the file locally.")]
	public SysSettingUpdateResult UpdateSysSetting(
		[Description("Parameters: environment-name, code, and exactly one of value or value-file-path (required); value-type-name (optional, used as a fallback when the setting type cannot be resolved on the environment)")]
		[Required]
		UpdateSysSettingArgs args) {
		SysSettingsCommand command;
		try {
			command = commandResolver.Resolve<SysSettingsCommand>(
				new EnvironmentOptions { Environment = args.EnvironmentName });
		} catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, "updating sys-setting");
			return new SysSettingUpdateResult(false, args.Code ?? string.Empty, null, failure.Error,
				failure.Category, failure.Cause, failure.RecoveryAction, failure.CorrelationId);
		}
		return command.TryUpdateSysSetting(args);
	}
}

/// <summary>
/// MCP tool surface for changing the properties of an existing Creatio system setting: name, description, caching
/// flag and personal flag. Never changes the value.
/// </summary>
[McpServerToolType]
public sealed class SysSettingDefinitionUpdateTool(IToolCommandResolver commandResolver,
	ISysSettingFailureClassifier failures) {

	internal const string UpdateSysSettingDefinitionToolName = "update-sys-setting-definition";

	[McpServerTool(Name = UpdateSysSettingDefinitionToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Changes setting properties. " +
	             "Changes the name, description, caching or personal flag of an existing Creatio system setting by code. " +
	             "Never changes the value (use update-sys-setting). " +
	             "Refuses code, value-type, Lookup target and portal-flag changes, and turning caching on for " +
	             "Binary/LongText/MaxSizeText/SecureText/Date/Time/DateTime. " +
	             "When the setting ships in a package, see get-guidance name=sys-settings.")]
	public SysSettingDefinitionUpdateResult UpdateSysSettingDefinition(
		[Description("Parameters: environment-name, code (required); name, description, is-cacheable, is-personal (at least one); dry-run (optional)")]
		[Required]
		UpdateSysSettingDefinitionArgs args) {
		SysSettingsCommand command;
		try {
			command = commandResolver.Resolve<SysSettingsCommand>(
				new EnvironmentOptions { Environment = args.EnvironmentName });
		} catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, SysSettingsCommand.DefinitionOperationLabel);
			return new SysSettingDefinitionUpdateResult(false, SysSettingDefinitionStatuses.Failed,
				args.Code ?? string.Empty, Error: failure.Error, ErrorCategory: failure.Category,
				Cause: failure.Cause, RecoveryAction: failure.RecoveryAction, CorrelationId: failure.CorrelationId);
		}
		return command.TryUpdateSysSettingDefinition(args);
	}
}

/// <summary>
/// MCP tool surface for deleting a Creatio system setting with every value it has, in two calls: a preview, then the
/// confirmed call with the preview's plan-checksum.
/// </summary>
[McpServerToolType]
public sealed class SysSettingDeleteTool(IToolCommandResolver commandResolver,
	ISysSettingFailureClassifier failures) {

	internal const string DeleteSysSettingToolName = "delete-sys-setting";

	[McpServerTool(Name = DeleteSysSettingToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Deletes a Creatio system setting by code, with every value it has (the All employees default and " +
	             "each user or role value) and its access rights. Irreversible. Without confirm it changes nothing and " +
	             "returns a preview (status needs-user-confirmation) with plan-checksum; show it to the user and repeat " +
	             "with confirm:true and that plan-checksum only after the user's explicit yes in chat. Refuses, and " +
	             "deletes nothing, when any package data binding ships the setting (bound-in-package, or " +
	             "foreign-package when the package cannot be edited on this environment), listing the bindings; " +
	             "keep-package-bindings:true, only after the user's separate explicit yes, deletes it while editable " +
	             "packages keep shipping it. Refuses an unbound setting whose code lacks the environment prefix " +
	             "(code-without-prefix). success is true only when a read-back confirms the setting and its values are " +
	             "gone. See get-guidance name=sys-settings.")]
	public SysSettingDeleteResult DeleteSysSetting(
		[Description("Parameters: environment-name, code (required); confirm, plan-checksum (together, after the user's yes); keep-package-bindings (optional)")]
		[Required]
		DeleteSysSettingArgs args) {
		ISysSettingDeletion deletion;
		try {
			deletion = commandResolver.Resolve<ISysSettingDeletion>(
				new EnvironmentOptions { Environment = args.EnvironmentName });
		} catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, SysSettingDeletion.OperationLabel);
			return new SysSettingDeleteResult(false, SysSettingDeleteStatuses.Unavailable, args.Code ?? string.Empty,
				Deleted: false, Error: failure.Error, ErrorCategory: failure.Category, Cause: failure.Cause,
				RecoveryAction: failure.RecoveryAction, CorrelationId: failure.CorrelationId);
		}
		return deletion.Delete(args);
	}
}
