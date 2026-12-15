using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ObjectRights;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>Options of <c>delete-sys-setting</c>.</summary>
[Verb("delete-sys-setting", Aliases = ["delete-syssetting"],
	HelpText = "Delete a system setting with all its values, after a preview and a confirmation")]
public sealed class DeleteSysSettingOptions : EnvironmentOptions {

	/// <summary>Gets or sets the exact code of the setting to delete.</summary>
	[Option("code", Required = true, HelpText = "Exact code of the system setting (case matters)")]
	public string Code { get; set; }

	/// <summary>Gets or sets whether to print the preview and write nothing.</summary>
	[Option("preview", Required = false, HelpText = "Print what would be deleted, with the plan-checksum, and write nothing")]
	public bool Preview { get; set; }

	/// <summary>Gets or sets whether to delete without a prompt.</summary>
	[Option("confirm", Required = false,
		HelpText = "Delete without a prompt; required in a non-interactive run")]
	public bool Confirm { get; set; }

	/// <summary>Gets or sets the checksum of the preview the user agreed to.</summary>
	[Option("plan-checksum", Required = false,
		HelpText = "With --confirm: the plan-checksum of a preview; the delete is refused when the plan changed since")]
	public string PlanChecksum { get; set; }

	/// <summary>Gets or sets whether editable packages may keep shipping the setting after the delete.</summary>
	[Option("keep-package-bindings", Required = false,
		HelpText = "Delete even though editable packages ship the setting; they keep shipping it and their next install creates it again. Never overrides a package that cannot be edited here")]
	public bool KeepPackageBindings { get; set; }
}

/// <summary>
/// CLI adapter of <see cref="ISysSettingDeletion"/>: the same plan, refusals and result as the MCP tool, printed as
/// JSON, with the console confirmation in place of the user's yes in chat.
/// </summary>
public sealed class DeleteSysSettingCommand(ISysSettingDeletion deletion, IInteractiveConsole console, ILogger logger)
	: Command<DeleteSysSettingOptions> {

	internal const string CommandName = "delete-sys-setting";

	private static readonly JsonSerializerOptions OutputOptions = new() {
		WriteIndented = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>Previews, asks and deletes, and prints the result JSON.</summary>
	/// <returns>0 for <c>deleted</c>, for a preview that could proceed, and for a prompt the user declined; 1
	/// otherwise.</returns>
	public override int Execute(DeleteSysSettingOptions options) {
		bool? keep = options.KeepPackageBindings ? true : null;
		//A preview never deletes, so a run that also asks to delete is refused rather than answering a preview with
		//exit 0, which a script would read as a delete that happened.
		if (options.Preview && (options.Confirm || !string.IsNullOrWhiteSpace(options.PlanChecksum))) {
			Print(new SysSettingDeleteResult(false, SysSettingDeleteStatuses.InvalidRequest, options.Code ?? string.Empty,
				Deleted: false,
				Error: "Refused: --preview writes nothing and cannot be combined with --confirm or --plan-checksum. "
					+ "Nothing was deleted.",
				ErrorCategory: SysSettingErrorCategories.Validation,
				Cause: "--preview was given together with --confirm or --plan-checksum.",
				RecoveryAction: "Run with --preview alone to see the plan, or with --confirm (and --plan-checksum) to "
					+ "delete."));
			return 1;
		}
		if (options.Preview) {
			SysSettingDeleteResult preview = deletion.Delete(new DeleteSysSettingArgs(options.Environment, options.Code,
				KeepPackageBindings: keep));
			Print(preview);
			return preview.Status == SysSettingDeleteStatuses.NeedsUserConfirmation ? 0 : 1;
		}
		//A non-interactive run without --confirm is refused before any request, so nothing is read or written.
		if (!options.Confirm && !console.IsInteractive) {
			ObjectRightsCommandInput.Confirm(false, console, logger, Request(options.Code, null));
			return 1;
		}
		if (options.Confirm && !string.IsNullOrWhiteSpace(options.PlanChecksum)) {
			return Finish(deletion.Delete(new DeleteSysSettingArgs(options.Environment, options.Code, true,
				options.PlanChecksum, keep)));
		}
		SysSettingDeleteResult plan = deletion.Delete(new DeleteSysSettingArgs(options.Environment, options.Code,
			KeepPackageBindings: keep));
		if (plan.Status != SysSettingDeleteStatuses.NeedsUserConfirmation) {
			Print(plan);
			return 1;
		}
		if (!options.Confirm && !ConfirmKeptBindings(plan)) {
			return 0;
		}
		switch (ObjectRightsCommandInput.Confirm(options.Confirm, console, logger, Request(options.Code, plan))) {
			case ConfirmDecision.Cancelled:
				return 0;
			case ConfirmDecision.Refused:
				return 1;
		}
		return Finish(deletion.Delete(new DeleteSysSettingArgs(options.Environment, options.Code, true,
			plan.PlanChecksum, keep)));
	}

	//The kept bindings are a decision of their own, so the user answers it apart from the delete itself.
	private bool ConfirmKeptBindings(SysSettingDeleteResult plan) {
		string[] packages = (plan.Bindings ?? []).Select(binding => binding.Package).Distinct().ToArray();
		if (packages.Length == 0) {
			return true;
		}
		logger.WriteWarning($"Packages {string.Join(", ", packages)} keep shipping '{plan.Code}' after the delete; "
			+ "their next install, here or on another environment, creates it again.");
		if (console.Prompt("Delete it while these packages keep shipping it?")) {
			return true;
		}
		logger.WriteInfo("Sys-setting delete cancelled.");
		return false;
	}

	private static ConfirmRequest Request(string code, SysSettingDeleteResult plan) =>
		new(CommandName, "system settings", $"delete system setting '{code}' with all its values; this cannot be undone.",
			plan is null ? [] : Facts(plan), "Sys-setting delete cancelled.");

	private static IEnumerable<string> Facts(SysSettingDeleteResult plan) {
		if (plan.Setting is { } setting) {
			yield return $"Setting: {setting.Name} ({setting.ValueTypeName}), default value: '{setting.DefaultValue}'.";
		}
		if (plan.Values is { } values) {
			yield return $"Values deleted with it: {values.UserValues} of users, {values.RoleValues} of roles"
				+ (values.AllEmployees ? ", and the All employees default." : ".");
		}
		foreach (SysSettingDeleteBindingView binding in plan.Bindings ?? []) {
			yield return $"Kept binding: {binding.Package}/{binding.Binding} ({binding.Schema}).";
		}
		foreach (SysSettingDeleteWarning warning in plan.Warnings ?? []) {
			yield return $"{warning.Kind}: {warning.Message}";
		}
	}

	private int Finish(SysSettingDeleteResult result) {
		Print(result);
		return result.Success ? 0 : 1;
	}

	private void Print(SysSettingDeleteResult result) =>
		logger.WriteLine(JsonSerializer.Serialize(result, OutputOptions));
}
