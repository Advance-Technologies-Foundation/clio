using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>Options of <c>update-sys-setting-definition</c>.</summary>
[Verb("update-sys-setting-definition",
	HelpText = "Change the name, description, caching or personal flag of an existing system setting; never its value")]
public sealed class UpdateSysSettingDefinitionOptions : EnvironmentOptions {

	/// <summary>Gets or sets the code of the setting to change.</summary>
	[Option("code", Required = true, HelpText = "Code of an existing system setting")]
	public string Code { get; set; }

	/// <summary>Gets or sets the new display name; <see langword="null"/> keeps it.</summary>
	[Option("name", Required = false,
		HelpText = "New display name, written in the connected user's profile culture. Blank is refused")]
	public string Name { get; set; }

	/// <summary>Gets or sets the new description; <see langword="null"/> keeps it and an empty string clears it.</summary>
	[Option("description", Required = false,
		HelpText = "New description, written in the connected user's profile culture. An empty string clears it")]
	public string Description { get; set; }

	/// <summary>Gets or sets the new caching flag; <see langword="null"/> keeps it.</summary>
	[Option("is-cacheable", Required = false,
		HelpText = "New caching flag: true or false. true is refused for Binary, LongText, MaxSizeText, SecureText, Date, Time and DateTime settings that are not cached now")]
	public bool? IsCacheable { get; set; }

	/// <summary>Gets or sets the new "save value for current user" flag; <see langword="null"/> keeps it.</summary>
	[Option("is-personal", Required = false, HelpText = "New 'save value for current user' flag: true or false")]
	public bool? IsPersonal { get; set; }

	/// <summary>Gets or sets whether to preview the change without writing it.</summary>
	[Option("dry-run", Required = false, HelpText = "Show what would change, and write nothing")]
	public bool DryRun { get; set; }

	/// <summary>
	/// Gets or sets a value type. Hidden: the type is never changed, and a different one is refused exactly as
	/// on MCP.
	/// </summary>
	[Option("value-type-name", Required = false, Hidden = true, HelpText = "Refused when it differs from the stored type")]
	public string ValueTypeName { get; set; }

	/// <summary>Gets or sets a new code. Hidden: the code is never changed, and a different one is refused.</summary>
	[Option("new-code", Required = false, Hidden = true, HelpText = "Refused when it differs from the stored code")]
	public string NewCode { get; set; }

	/// <summary>Gets or sets a Lookup schema. Hidden: it is never changed, and a different one is refused.</summary>
	[Option("reference-schema-name", Required = false, Hidden = true,
		HelpText = "Refused when it differs from the stored Lookup schema")]
	public string ReferenceSchemaName { get; set; }

	/// <summary>Gets or sets the portal flag. Hidden: it is never changed, and a different one is refused.</summary>
	[Option("is-ssp-available", Required = false, Hidden = true,
		HelpText = "Refused when it differs from the stored portal flag")]
	public bool? IsSSPAvailable { get; set; }

	/// <summary>Gets or sets a value. Hidden: always refused, the value goes through set-syssetting.</summary>
	[Option("value", Required = false, Hidden = true, HelpText = "Always refused")]
	public string Value { get; set; }

	/// <summary>Gets or sets a value file. Hidden: always refused, the value goes through set-syssetting.</summary>
	[Option("value-file-path", Required = false, Hidden = true, HelpText = "Always refused")]
	public string ValueFilePath { get; set; }
}

/// <summary>
/// CLI adapter of <see cref="SysSettingsCommand.TryUpdateSysSettingDefinition"/>: the same arguments, refusals and
/// result as the MCP tool, printed as JSON.
/// </summary>
public sealed class UpdateSysSettingDefinitionCommand(SysSettingsCommand sysSettings, ILogger logger)
	: Command<UpdateSysSettingDefinitionOptions> {

	private static readonly JsonSerializerOptions OutputOptions = new() {
		WriteIndented = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>Runs the change and prints the result JSON.</summary>
	/// <returns>0 for <c>updated</c>, <c>no-change</c> and <c>preview</c>; 1 otherwise.</returns>
	public override int Execute(UpdateSysSettingDefinitionOptions options) {
		SysSettingDefinitionUpdateResult result = sysSettings.TryUpdateSysSettingDefinition(BuildArgs(options));
		logger.WriteLine(JsonSerializer.Serialize(result, OutputOptions));
		return result.Success ? 0 : 1;
	}

	/// <summary>
	/// Maps the options to the MCP arguments. The hidden options go into the overflow bag under their MCP keys, so
	/// the command refuses or ignores them by the same rules as an MCP call.
	/// </summary>
	internal static UpdateSysSettingDefinitionArgs BuildArgs(UpdateSysSettingDefinitionOptions options) {
		Dictionary<string, JsonElement> overflow = new();
		AddOverflow(overflow, SysSettingsCommand.ValueTypeNameKey, options.ValueTypeName);
		AddOverflow(overflow, SysSettingsCommand.NewCodeKey, options.NewCode);
		AddOverflow(overflow, SysSettingsCommand.ReferenceSchemaNameKey, options.ReferenceSchemaName);
		AddOverflow(overflow, SysSettingsCommand.SspAvailableKey, options.IsSSPAvailable);
		AddOverflow(overflow, SysSettingsCommand.ValueKey, options.Value);
		AddOverflow(overflow, SysSettingsCommand.ValueFilePathKey, options.ValueFilePath);
		return new UpdateSysSettingDefinitionArgs(options.Environment, options.Code, options.Name,
			options.Description, options.IsCacheable, options.IsPersonal, options.DryRun ? true : null) {
			ExtensionData = overflow.Count == 0 ? null : overflow
		};
	}

	private static void AddOverflow<T>(Dictionary<string, JsonElement> overflow, string key, T value) {
		if (value is not null) {
			overflow[key] = JsonSerializer.SerializeToElement(value);
		}
	}
}
