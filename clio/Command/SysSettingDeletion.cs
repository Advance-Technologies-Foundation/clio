using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clio.Command.McpServer.Tools;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// Deletes a system setting in two calls: a preview that writes nothing, then, after the user's yes, a confirmed call
/// that repeats the pre-flight, checks the plan-checksum, deletes once and reads the database back.
/// </summary>
public interface ISysSettingDeletion {

	/// <summary>Previews or performs the delete.</summary>
	/// <param name="args">The code, the confirmation and its plan-checksum, and the keep-package-bindings flag.</param>
	/// <returns>The outcome; never throws.</returns>
	SysSettingDeleteResult Delete(DeleteSysSettingArgs args);
}

/// <inheritdoc />
internal sealed class SysSettingDeletion(
	ISysSettingsManager sysSettingsManager,
	ISysSettingDeletionPreflight preflight,
	ISysSettingFailureClassifier failures,
	IOperationCorrelationIdProvider correlationIds,
	ILogger logger) : ISysSettingDeletion {

	internal const string OperationLabel = "deleting sys-setting";

	private const string ValidArguments = "environment-name, code, confirm, plan-checksum, keep-package-bindings";

	private static readonly Regex PlainName = SysSettingDeletionPreflight.PlainName;

	private static readonly HashSet<string> KnownArgumentKeys = new(StringComparer.Ordinal) {
		"environment-name", "code", "confirm", "plan-checksum", "keep-package-bindings"
	};

	/// <inheritdoc />
	public SysSettingDeleteResult Delete(DeleteSysSettingArgs args) {
		ArgumentNullException.ThrowIfNull(args);
		string code = args.Code ?? string.Empty;
		try {
			SysSettingDeleteResult refusal = RefuseArgumentsLocally(args);
			if (refusal is not null) {
				return refusal;
			}
			bool keep = args.KeepPackageBindings == true;
			SysSettingDeletionPlan plan = preflight.Assess(code, keep);
			if (plan.Status != SysSettingDeletionPlanStatus.Ready) {
				return RefusePlan(plan);
			}
			if (args.Confirm != true) {
				return Preview(plan);
			}
			if (string.IsNullOrWhiteSpace(args.PlanChecksum)) {
				return Failure(SysSettingDeleteStatuses.InvalidRequest, plan, SysSettingErrorCategories.Validation,
					"confirm: true needs the plan-checksum of the preview the user agreed to; call delete-sys-setting "
					+ "without confirm first. Nothing was deleted.",
					SysSettingFailureTexts.DeleteChecksumMissingCause, SysSettingFailureTexts.DeleteChecksumMissingRecovery);
			}
			if (!string.Equals(args.PlanChecksum.Trim(), plan.Checksum, StringComparison.Ordinal)) {
				return Failure(SysSettingDeleteStatuses.PlanChanged, plan, SysSettingErrorCategories.Refused,
					"Not deleted: the setting or its values changed since the preview the plan-checksum belongs to. "
					+ "Show the new preview (in this response) to the user and ask again.",
					SysSettingFailureTexts.DeletePlanChangedCause, SysSettingFailureTexts.DeletePlanChangedRecovery,
					withChecksum: true);
			}
			return Execute(plan);
		}
		//Reached only by a fault before the write: Execute catches everything after it.
		catch (Exception ex) {
			SysSettingFailure failure = failures.CategorizeAndLog(ex, OperationLabel);
			return new SysSettingDeleteResult(false, SysSettingDeleteStatuses.Unavailable, code, Deleted: false,
				Error: failure.Error, ErrorCategory: failure.Category, Cause: failure.Cause,
				RecoveryAction: failure.RecoveryAction, CorrelationId: failure.CorrelationId);
		}
	}

	private SysSettingDeleteResult RefuseArgumentsLocally(DeleteSysSettingArgs args) {
		Dictionary<string, JsonElement> unknown = (args.ExtensionData ?? [])
			.Where(pair => !KnownArgumentKeys.Contains(pair.Key))
			.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
		string unknownArgumentError = McpToolArgumentSupport.BuildUnknownArgumentError(unknown,
			$"Valid arguments: {ValidArguments}.");
		if (!string.IsNullOrWhiteSpace(unknownArgumentError)) {
			return Failure(SysSettingDeleteStatuses.InvalidRequest, args.Code, SysSettingErrorCategories.Validation,
				$"Refused: {unknownArgumentError} Nothing was deleted.", unknownArgumentError,
				SysSettingFailureTexts.ValidationRecovery);
		}
		return SysSettingCodes.IsValid(args.Code)
			? null
			: Failure(SysSettingDeleteStatuses.InvalidRequest, args.Code, SysSettingErrorCategories.Validation,
				"Refused: the code is missing or is not a valid sys-setting code. Nothing was deleted.",
				SysSettingFailureTexts.InvalidCodeCause, SysSettingFailureTexts.ValidationRecovery);
	}

	private SysSettingDeleteResult RefusePlan(SysSettingDeletionPlan plan) {
		string code = plan.Code;
		switch (plan.Status) {
			case SysSettingDeletionPlanStatus.InvalidRequest:
				return Failure(SysSettingDeleteStatuses.InvalidRequest, code, SysSettingErrorCategories.Validation,
					"Refused: the code is missing or is not a valid sys-setting code. Nothing was deleted.",
					SysSettingFailureTexts.InvalidCodeCause, SysSettingFailureTexts.ValidationRecovery);
			case SysSettingDeletionPlanStatus.NotFound:
				string suggestion = SysSettingCodes.IsValid(plan.DidYouMean) ? plan.DidYouMean : null;
				SysSettingDeleteResult notFound = Failure(SysSettingDeleteStatuses.NotFound, plan,
					SysSettingErrorCategories.NotFound,
					$"No system setting with code '{code}' exists on this environment; nothing was deleted."
					+ (suggestion is null ? string.Empty : $" Did you mean '{suggestion}'?"),
					SysSettingFailureTexts.DefinitionNotFoundCause, SysSettingFailureTexts.DefinitionNotFoundRecovery);
				return notFound with { DidYouMean = suggestion };
			case SysSettingDeletionPlanStatus.Forbidden:
				return Failure(SysSettingDeleteStatuses.Forbidden, plan, SysSettingErrorCategories.Refused,
					"Not deleted: the connected user lacks the 'CanManageSysSettings' operation (needed to delete a "
					+ "setting) or 'CanManageSolution' (needed to read its values and package bindings), or the "
					+ "environment restricts system operations.",
					SysSettingFailureTexts.DeleteForbiddenCause, SysSettingFailureTexts.DeleteForbiddenRecovery);
			case SysSettingDeletionPlanStatus.BoundInPackage:
				return Failure(SysSettingDeleteStatuses.BoundInPackage, plan, SysSettingErrorCategories.Refused,
					$"Not deleted: system setting '{code}' ships in {CountOf(plan.Bindings.Count, "package data binding")} "
					+ $"({SysSettingDeletionPreflight.DescribePackages(plan.Bindings)}; see bindings). Deleting it here would leave those packages "
					+ "shipping it, and their next install would create it again. Nothing was changed.",
					SysSettingFailureTexts.DeleteBoundInPackageCause, SysSettingFailureTexts.DeleteBoundInPackageRecovery);
			case SysSettingDeletionPlanStatus.ForeignPackage:
				SysSettingDeletionBinding[] foreign = plan.Bindings.Where(binding => !binding.PackageEditable).ToArray();
				return Failure(SysSettingDeleteStatuses.ForeignPackage, plan, SysSettingErrorCategories.Refused,
					$"Not deleted: system setting '{code}' ships with {SysSettingDeletionPreflight.DescribePackages(foreign)}, which cannot be "
					+ "edited on this environment. Nothing was changed.",
					SysSettingFailureTexts.DeleteForeignPackageCause, SysSettingFailureTexts.DeleteForeignPackageRecovery);
			case SysSettingDeletionPlanStatus.CodeWithoutPrefix:
				string prefix = PlainName.IsMatch(plan.SchemaNamePrefix ?? string.Empty)
					? $" '{plan.SchemaNamePrefix}'"
					: string.Empty;
				return Failure(SysSettingDeleteStatuses.CodeWithoutPrefix, plan, SysSettingErrorCategories.Refused,
					$"Not deleted: system setting '{code}' is not shipped by any package and its code does not start "
					+ $"with this environment's prefix{prefix}, so it is treated as a product setting (created by "
					+ "product code or an install script). Nothing was changed.",
					SysSettingFailureTexts.DeleteCodeWithoutPrefixCause,
					SysSettingFailureTexts.DeleteCodeWithoutPrefixRecovery);
			default:
				string error = $"Not deleted: clio could not read {plan.UnavailableFact ?? "the facts"}, so it cannot "
					+ "prove the setting is safe to delete.";
				if (plan.UnavailableFact == SysSettingDeletionPreflight.AllValuesFact) {
					return Failure(SysSettingDeleteStatuses.Unavailable, plan, SysSettingErrorCategories.Refused, error,
						SysSettingFailureTexts.DeleteTooManyValuesCause,
						SysSettingFailureTexts.DeleteTooManyValuesRecovery);
				}
				if (plan.Failure is null) {
					return Failure(SysSettingDeleteStatuses.Unavailable, plan, SysSettingErrorCategories.ProviderFailure,
						error, SysSettingFailureTexts.DeleteUnavailableCause, SysSettingFailureTexts.DeleteUnavailableRecovery);
				}
				SysSettingFailure classified = failures.Categorize(plan.Failure, OperationLabel, correlationIds.New());
				return Report(SysSettingDeleteStatuses.Unavailable, plan,
					classified with { Error = error }, withChecksum: false, failures.LogServerDetail, plan.Failure);
		}
	}

	private SysSettingDeleteResult Preview(SysSettingDeletionPlan plan) {
		SysSettingFailure failure = new(
			"Nothing was deleted. This is not the clio-run retry: deleting a system setting cannot be undone, so it "
			+ "needs the user's explicit yes. Show this preview to the user and ask; on a yes for this setting on this "
			+ "environment, call delete-sys-setting again with \"confirm\": true and this plan-checksum.",
			SysSettingErrorCategories.Validation, SysSettingFailureTexts.DeletePreviewCause,
			SysSettingFailureTexts.DeletePreviewRecovery, correlationIds.New());
		//A preview is the expected first call, not a failure, so its correlation ID goes to an info line; off stdout,
		//which carries the JSON result on the CLI.
		logger.WriteInfoToStderr($"delete-sys-setting preview for '{plan.Code}' (correlation-id: {failure.CorrelationId}).");
		return WithPlan(new SysSettingDeleteResult(false, SysSettingDeleteStatuses.NeedsUserConfirmation, plan.Code,
				Deleted: false, PlanChecksum: plan.Checksum, Error: failure.Error, ErrorCategory: failure.Category,
				Cause: failure.Cause, RecoveryAction: failure.RecoveryAction, CorrelationId: failure.CorrelationId),
			plan);
	}

	private SysSettingDeleteResult Execute(SysSettingDeletionPlan plan) {
		Guid id = plan.Definition.Id;
		SysSettingDeleteCall call = null;
		Exception callFailure = null;
		try {
			call = sysSettingsManager.DeleteSysSettingById(id);
		}
		//Whatever the call threw, it may have been applied first, so the database decides below.
		catch (Exception ex) {
			callFailure = ex;
		}
		SysSettingAbsenceProbe probe = preflight.ProbeAbsent(id);
		int valuesRemoved = plan.ValueUnits.Count;
		bool callCompleted = call?.Kind == SysSettingDeleteCallKind.Completed;
		if (probe.ReadFailed) {
			SysSettingFailure unverified = new(
				callCompleted
					? "The delete call completed but clio could not read back whether the setting is gone; check "
						+ "get-sys-setting before retrying."
					: "The delete call failed and clio could not read back whether the setting is gone; the environment "
						+ "may have deleted it. Check get-sys-setting before retrying.",
				SysSettingErrorCategories.Unknown,
				callCompleted
					? SysSettingFailureTexts.DeleteUnverifiedCause
					: SysSettingFailureTexts.DeleteUnverifiedAfterFailedCallCause,
				SysSettingFailureTexts.DeleteUnverifiedRecovery, correlationIds.New());
			return Report(SysSettingDeleteStatuses.DeleteUnverified, plan, unverified, withChecksum: false,
				failures.LogServerDetail, callFailure) with { Deleted = null, RowsAffected = call?.RowsAffected };
		}
		if (probe.Absent) {
			List<SysSettingDeleteWarning> warnings = [.. plan.Warnings];
			if (call is { Kind: SysSettingDeleteCallKind.Completed, RowsAffected: 0 }) {
				bool cleared = sysSettingsManager.ClearSysSettingsCache();
				warnings.Add(DescribeStaleCache(cleared));
			} else if (!callCompleted) {
				warnings.Add(DescribeFailedCallThatDeleted(callFailure));
			}
			return WithPlan(new SysSettingDeleteResult(true, SysSettingDeleteStatuses.Deleted, plan.Code, Deleted: true,
				RowsAffected: call?.RowsAffected, ValuesRemoved: valuesRemoved), plan) with { Warnings = warnings };
		}
		if (call?.Kind == SysSettingDeleteCallKind.Forbidden) {
			return Failure(SysSettingDeleteStatuses.Forbidden, plan, SysSettingErrorCategories.Refused,
				"Not deleted: the environment refused the delete as a rights failure. The connected user lacks the "
				+ "'CanManageSysSettings' operation, or the environment restricts system operations.",
				SysSettingFailureTexts.DeleteForbiddenCause, SysSettingFailureTexts.DeleteForbiddenRecovery);
		}
		const string stillPresent =
			"The environment still has the setting (or its values) after the delete call; nothing was confirmed "
			+ "deleted.";
		if (callFailure is not null) {
			SysSettingFailure classified = failures.Categorize(callFailure, OperationLabel, correlationIds.New());
			return Report(SysSettingDeleteStatuses.DeleteFailed, plan, classified with { Error = stillPresent },
				withChecksum: false, failures.LogServerDetail, callFailure);
		}
		if (!string.IsNullOrWhiteSpace(call?.ServerMessage)) {
			ServerReportedFailureText described = ServerReportedFailureText.Describe(call.ServerMessage);
			return Report(SysSettingDeleteStatuses.DeleteFailed, plan,
				new SysSettingFailure(stillPresent, SysSettingErrorCategories.ProviderFailure, described.Cause,
					SysSettingFailureTexts.DeleteFailedRecovery, correlationIds.New()),
				withChecksum: false);
		}
		return Failure(SysSettingDeleteStatuses.DeleteFailed, plan, SysSettingErrorCategories.ProviderFailure,
			stillPresent, SysSettingFailureTexts.DeleteFailedCause, SysSettingFailureTexts.DeleteFailedRecovery)
			with { RowsAffected = call?.RowsAffected };
	}

	//A success carries no correlation ID, so the warning names the one the call's error is logged under; without it
	//nobody could find that log line.
	private SysSettingDeleteWarning DescribeFailedCallThatDeleted(Exception callFailure) {
		const string text = "The delete call failed, but the database has no row of the setting left: the environment "
			+ "deleted it. Do not repeat the delete.";
		if (callFailure is null) {
			return new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.DeleteCallFailed, text);
		}
		string correlationId = correlationIds.New();
		failures.LogServerDetail(callFailure, correlationId);
		return new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.DeleteCallFailed,
			$"{text} The call's error is logged under correlation-id {correlationId}.");
	}

	private static SysSettingDeleteWarning DescribeStaleCache(bool cleared) =>
		cleared
			? new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.MetadataCacheStale,
				"The environment answered that it deleted nothing, but the database has no row of the setting left, "
				+ "so a cache step of the delete failed. clio cleared the sys-settings cache; read the setting with "
				+ "get-sys-setting, which should answer NotFound. An access rights row of the setting may remain.",
				SysSettingDeleteRemedies.GetSysSetting)
			: new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.MetadataCacheStale,
				"The environment answered that it deleted nothing, but the database has no row of the setting left, "
				+ "so a cache step of the delete failed, and clearing the sys-settings cache failed too. After the "
				+ "user agrees, restart the application (restart-by-environment-name, or restart-web-app in the CLI), "
				+ "then read the setting with get-sys-setting. An access rights row of the setting may remain.",
				SysSettingDeleteRemedies.RestartApp);

	private SysSettingDeleteResult Failure(string status, SysSettingDeletionPlan plan, string category, string error,
		string cause, string recovery, bool withChecksum = false) =>
		Report(status, plan, new SysSettingFailure(error, category, cause, recovery, correlationIds.New()),
			withChecksum);

	private SysSettingDeleteResult Failure(string status, string code, string category, string error, string cause,
		string recovery) {
		SysSettingFailure failure = new(error, category, cause, recovery, correlationIds.New());
		failures.LogFailureLine(failure);
		return new SysSettingDeleteResult(false, status, code ?? string.Empty, Deleted: false, Error: failure.Error,
			ErrorCategory: failure.Category, Cause: failure.Cause, RecoveryAction: failure.RecoveryAction,
			CorrelationId: failure.CorrelationId);
	}

	private SysSettingDeleteResult Report(string status, SysSettingDeletionPlan plan, SysSettingFailure failure,
		bool withChecksum, Action<Exception, string> logDetail = null, Exception detail = null) {
		failures.LogFailureLine(failure);
		if (detail is not null) {
			logDetail?.Invoke(detail, failure.CorrelationId);
		}
		return WithPlan(new SysSettingDeleteResult(false, status, plan.Code, Deleted: false,
				PlanChecksum: withChecksum ? plan.Checksum : null, Error: failure.Error,
				ErrorCategory: failure.Category, Cause: failure.Cause, RecoveryAction: failure.RecoveryAction,
				CorrelationId: failure.CorrelationId),
			plan);
	}

	//The plan's facts travel on every answer that has them, so the user sees the whole picture with a refusal too.
	private static SysSettingDeleteResult WithPlan(SysSettingDeleteResult result, SysSettingDeletionPlan plan) {
		if (plan.Definition is null) {
			return result;
		}
		SysSettingDefinitionSnapshot definition = plan.Definition;
		SysSettingValueUnit[] others = plan.ValueUnits
			.Where(unit => unit.Kind != SysSettingAdminUnitKind.AllEmployees)
			.ToArray();
		return result with {
			Setting = new SysSettingDeleteSettingView(definition.Id, definition.Name, definition.ValueTypeName,
				definition.IsCacheable, definition.IsPersonal, definition.IsSSPAvailable, plan.DefaultValue ?? string.Empty),
			Values = new SysSettingDeleteValuesView(
				plan.ValueUnits.Any(unit => unit.Kind == SysSettingAdminUnitKind.AllEmployees),
				plan.UserValueCount,
				plan.RoleValueCount,
				others.Take(SysSettingDeletionPreflight.MaxListedUnits)
					.Select(unit => new SysSettingDeleteUnitView(unit.AdminUnitName, unit.Kind))
					.ToArray(),
				others.Length > SysSettingDeletionPreflight.MaxListedUnits),
			Bindings = plan.Bindings.Select(ToView).ToArray(),
			KeepPackageBindings = plan.KeepPackageBindings,
			Warnings = plan.Warnings
		};
	}

	private static SysSettingDeleteBindingView ToView(SysSettingDeletionBinding binding) {
		PackageBindingRow row = binding.Match.Binding;
		return new SysSettingDeleteBindingView(row.PackageName, binding.PackageEditable, row.PackageMaintainer,
			row.PackageInstallType, row.PackageIsLocked, row.Name, binding.Match.Schema, binding.Match.MatchedBy,
			binding.Match.RowsInBinding, binding.Match.MatchedRowIds);
	}

	private static string CountOf(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";
}
