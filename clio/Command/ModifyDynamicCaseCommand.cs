using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// Options for changing an existing dynamic case (DCM) in place through the ProcessDesignService package. Consumed by
/// the MCP <c>modify-dynamic-case</c> tool, which sets these properties directly; there is no CLI verb. One of
/// <see cref="CaseName"/>, <see cref="CaseUId"/> and <see cref="EntitySchemaName"/> names the case. In object mode
/// (<see cref="IsColumnChange"/>) the call changes the object's stage or filter column instead: only
/// <see cref="EntitySchemaName"/>, <see cref="PackageName"/>, <see cref="StageColumnName"/>, <see cref="FilterColumnName"/>,
/// <see cref="DeactivateCases"/> and <see cref="DryRun"/> are set.
/// </summary>
[RequiresPackage(BundledPackages.ProcessBuilderPackageName, DynamicCaseChangeRequirement.MinimumProcessBuilderVersion,
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public sealed class ModifyDynamicCaseOptions : EnvironmentOptions {

	/// <summary>The case's schema name.</summary>
	public string CaseName { get; set; }

	/// <summary>The case's schema UId.</summary>
	public string CaseUId { get; set; }

	/// <summary>The object; the server accepts it only when the object has exactly one case.</summary>
	public string EntitySchemaName { get; set; }

	/// <summary>
	/// The whole desired stage list in order, or <see langword="null"/> to leave the stages as they are. A stored stage
	/// the list leaves out is removed.
	/// </summary>
	public IReadOnlyList<DynamicCaseStageItem> Stages { get; set; }

	/// <summary>The case caption; <see langword="null"/> leaves it.</summary>
	public string Caption { get; set; }

	/// <summary>Disable or enable the case; the server accepts it only with no other change.</summary>
	public bool? Enabled { get; set; }

	/// <summary>The case's new filter; <see langword="null"/> leaves it unless <see cref="RemoveFilter"/>.</summary>
	public DynamicCaseFilterArgument Filter { get; set; }

	/// <summary>Remove the case's filter, so that it starts for every record.</summary>
	public bool RemoveFilter { get; set; }

	/// <summary>The user's yes to changing a case that has running cases.</summary>
	public bool ConfirmRunningInstances { get; set; }

	/// <summary>The user's yes to removing a stage that records hold.</summary>
	public bool ConfirmStageRecords { get; set; }

	/// <summary>The user's yes to renaming a stage's lookup value for every record.</summary>
	public bool ConfirmValueRename { get; set; }

	/// <summary>The user's separate yes to an access-rights step without a filter, which changes every record of its object.</summary>
	public bool ConfirmAllRecords { get; set; }

	/// <summary>Run every check and return the planned change without writing anything.</summary>
	public bool DryRun { get; set; }

	/// <summary>
	/// Column change only, and required there: the editable package the object's settings rows are bound into.
	/// <see langword="null"/> outside a column change; clio refuses a column change without it.
	/// </summary>
	public string PackageName { get; set; }

	/// <summary>Column change only: the object's new stage column; <see langword="null"/> keeps it.</summary>
	public string StageColumnName { get; set; }

	/// <summary>
	/// Column change only: the object's new filter column, <see cref="string.Empty"/> to clear it;
	/// <see langword="null"/> keeps it.
	/// </summary>
	public string FilterColumnName { get; set; }

	/// <summary>Column change only: the user's yes to deactivating the cases the change leaves on the old column.</summary>
	public bool DeactivateCases { get; set; }

	/// <summary>
	/// True when the call changes the object's stage or filter column (the object mode of <c>ModifyCase</c>) rather
	/// than a case: a stage column that is not blank, or any filter column (<see cref="string.Empty"/> clears it). It
	/// carries the column change's own package floor, because an older package refuses the column keys as unknown
	/// instead of naming the install (see <see cref="DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion"/>).
	/// </summary>
	[RequiresPackage(BundledPackages.ProcessBuilderPackageName,
		DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion,
		Hint = BundledPackages.ProcessBuilderInstallHint)]
	public bool IsColumnChange => !string.IsNullOrWhiteSpace(StageColumnName) || FilterColumnName is not null;
}

/// <summary>
/// Changes an existing dynamic case and reports the outcome in two lines: a one-line verdict that also counts the
/// warnings, then the result document, whose <c>notes</c>, <c>warnings</c> and a refusal's <c>errorMessage</c> are the
/// one copy of what to relay. The exit code is 0 for <c>planned</c>, <c>modified</c> and <c>unchanged</c>, and 1 for everything else.
/// </summary>
public class ModifyDynamicCaseCommand(IDynamicCaseService dynamicCaseService, ILogger logger)
	: Command<ModifyDynamicCaseOptions> {

	private const string NothingWritten = " Nothing was written.";

	private static readonly JsonSerializerOptions ResultJsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <inheritdoc />
	public override int Execute(ModifyDynamicCaseOptions options) {
		try {
			ArgumentNullException.ThrowIfNull(options);
			if (string.IsNullOrWhiteSpace(options.Environment)) {
				throw new InvalidOperationException("environment-name is required and cannot be empty.");
			}
			ModifyDynamicCaseResult result = dynamicCaseService.Modify(options);
			Report(result, options.IsColumnChange ? options.EntitySchemaName?.Trim() : null);
			return result.Success ? 0 : 1;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	/// <summary>The one-line verdict of an outcome, the sentence an agent repeats to the user.</summary>
	/// <param name="result">The result document.</param>
	/// <param name="columnChangeObject">The object whose stage or filter column the call changes; <see langword="null"/>
	/// for a change of a case.</param>
	internal static string Verdict(ModifyDynamicCaseResult result, string columnChangeObject = null) {
		if (columnChangeObject is not null) {
			return ColumnChangeVerdict(result, columnChangeObject);
		}
		string name = result.Case?.SchemaName ?? "the case";
		return result.Outcome switch {
			DynamicCaseModifyOutcomes.Planned => $"Dry run: the change to '{name}' is planned as the diff shows."
				+ NothingWritten,
			DynamicCaseModifyOutcomes.Modified => $"Dynamic case '{name}' changed (UId: {result.Case?.SchemaUId}).",
			DynamicCaseModifyOutcomes.Unchanged => $"Dynamic case '{name}' already matches the request; nothing was "
				+ "written.",
			DynamicCaseModifyOutcomes.FailedRestored => $"The change failed [{result.ErrorCode}] and the case was "
				+ $"restored as it was: {result.ErrorMessage}",
			DynamicCaseModifyOutcomes.FailedLeftover => $"The change failed [{result.ErrorCode}] and the case could "
				+ $"not be fully restored: {result.ErrorMessage}{LeftBehind(result)}",
			_ => SharedVerdict(result)
		};
	}

	// A column change has no case block: it names the object, and what it did is in settings and deactivatedCases.
	private static string ColumnChangeVerdict(ModifyDynamicCaseResult result, string entitySchemaName) {
		int deactivated = result.DeactivatedCases?.Count ?? 0;
		return result.Outcome switch {
			DynamicCaseModifyOutcomes.Planned => $"Dry run: the case column change of '{entitySchemaName}' is planned as "
				+ $"settings shows; it would deactivate {deactivated} case(s) (deactivatedCases)." + NothingWritten,
			DynamicCaseModifyOutcomes.Modified => $"The case columns of '{entitySchemaName}' changed as settings shows; "
				+ $"{deactivated} case(s) deactivated (deactivatedCases).",
			DynamicCaseModifyOutcomes.Unchanged => $"The case columns of '{entitySchemaName}' already match the request; "
				+ "nothing was written.",
			DynamicCaseModifyOutcomes.FailedRestored => $"The column change failed [{result.ErrorCode}] and the settings "
				+ $"and the cases were restored as they were: {result.ErrorMessage}",
			DynamicCaseModifyOutcomes.FailedLeftover => $"The column change failed [{result.ErrorCode}] and could not be "
				+ $"fully undone: {result.ErrorMessage}{LeftBehind(result)}",
			_ => SharedVerdict(result)
		};
	}

	// The outcomes whose verdict does not depend on the mode: an unknown write says it all in its errorMessage, and a
	// refusal names its code and points at the errorMessage.
	private static string SharedVerdict(ModifyDynamicCaseResult result) =>
		result.Outcome == DynamicCaseModifyOutcomes.Unknown
			? result.ErrorMessage
			: DynamicCaseRefusalVerdict.For(result.ErrorCode, result.ErrorMessage, NothingWritten);

	private static string LeftBehind(ModifyDynamicCaseResult result) =>
		$" Left behind: {string.Join("; ", result.Leftovers ?? [])}.";

	private void Report(ModifyDynamicCaseResult result, string columnChangeObject) {
		string verdict = Verdict(result, columnChangeObject)
			+ DynamicCaseWarningsHint.For(result.Warnings, beforeAnyWrite: true);
		if (result.Success) {
			logger.WriteInfo(verdict);
		} else {
			logger.WriteError(verdict);
		}
		logger.WriteInfo(JsonSerializer.Serialize(result, ResultJsonOptions));
	}
}
