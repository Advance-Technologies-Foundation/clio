using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

public partial class SysSettingsCommand {

	internal const string DefinitionOperationLabel = "updating sys-setting definition";

	/// <summary>The arguments update-sys-setting-definition accepts, as the unknown-argument refusal lists them.</summary>
	internal const string DefinitionValidArguments =
		"environment-name, code, name, description, is-cacheable, is-personal, dry-run";

	internal const string ValueTypeNameKey = "value-type-name";
	internal const string NewCodeKey = "new-code";
	internal const string ReferenceSchemaNameKey = "reference-schema-name";
	internal const string SspAvailableKey = "is-ssp-available";
	internal const string ValueKey = "value";
	internal const string ValueFilePathKey = "value-file-path";
	private const string NameProperty = "name";
	private const string DescriptionProperty = "description";
	private const string CacheableProperty = "is-cacheable";
	private const string PersonalProperty = "is-personal";

	/// <summary>
	/// Keys outside the schema that name a property the tool refuses to change. Each gets its own refusal
	/// instead of the generic unknown-argument one, so the caller learns why and what to do instead.
	/// </summary>
	private static readonly HashSet<string> RefusedDefinitionKeys = new(StringComparer.Ordinal) {
		ValueTypeNameKey, NewCodeKey, ReferenceSchemaNameKey, SspAvailableKey, ValueKey, ValueFilePathKey
	};

	/// <summary>
	/// The types Creatio never preloads into pages (<c>SysSettings._excludeTypeNames</c>) and whose "Cached" box the
	/// system settings card disables. Turning caching on for them is refused.
	/// </summary>
	private static readonly string[] NonCacheableTypeNames = [
		"Binary", "LongText", "MaxSizeText", "SecureText", "Date", "Time", "DateTime"
	];

	/// <summary>
	/// Changes the name, description, caching flag or personal flag of an existing system setting by code, and
	/// never its value.
	/// </summary>
	/// <remarks>
	/// The platform's <c>UpdateSysSettingRequest</c> writes every definition column from the body, so the stored
	/// definition is read first and sent back whole with only the requested properties changed. The code, value
	/// type, Lookup schema and portal flag are always the stored ones; a request to change them is refused before
	/// anything is written. Every result carries the shared sys-setting failure envelope when it is not a success.
	/// </remarks>
	/// <param name="args">The setting code, the properties to change, and the overflow keys to refuse.</param>
	/// <returns>The outcome; never throws.</returns>
	public SysSettingDefinitionUpdateResult TryUpdateSysSettingDefinition(UpdateSysSettingDefinitionArgs args) {
		ArgumentNullException.ThrowIfNull(args);
		SysSettingDefinitionSnapshot before = null;
		try {
			SysSettingDefinitionUpdateResult refusal = RefuseDefinitionArgumentsLocally(args);
			if (refusal is not null) {
				return refusal;
			}
			before = _sysSettingsManager.GetSysSettingDefinition(args.Code);
			if (before is null) {
				return DefinitionFailure(SysSettingDefinitionStatuses.NotFound, args.Code, null,
					$"Sys-setting '{args.Code}' was not found{DescribeEnvironment(args.EnvironmentName)}. Nothing was changed.",
					SysSettingFailureTexts.DefinitionNotFoundCause, SysSettingFailureTexts.DefinitionNotFoundRecovery);
			}
			refusal = RefuseImmutableDefinitionChanges(args, before) ?? RefuseCacheableForType(args, before);
			if (refusal is not null) {
				return refusal;
			}
			return NoDefinitionPropertyGiven(args)
				? RefuseNothingToChange(args.Code, before)
				: ApplyDefinitionChange(args, before);
		} catch (Exception ex) {
			SysSettingFailure failure = ReportFailure(ex, DefinitionOperationLabel);
			return new SysSettingDefinitionUpdateResult(false, SysSettingDefinitionStatuses.Failed,
				before?.Code ?? args.Code ?? string.Empty, before?.Id, Before: ToView(before), Error: failure.Error,
				ErrorCategory: failure.Category, Cause: failure.Cause, RecoveryAction: failure.RecoveryAction,
				CorrelationId: failure.CorrelationId);
		}
	}

	private SysSettingDefinitionUpdateResult ApplyDefinitionChange(UpdateSysSettingDefinitionArgs args,
		SysSettingDefinitionSnapshot before) {
		SysSettingDefinitionWrite merged = MergeDefinition(before, args);
		string[] changed = DiffDefinition(before, merged);
		int userOrRoleValueCount = before.ValueRows.Count(row => row.SysAdminUnitId != SysAdminUnitIds.AllEmployees);
		List<SysSettingDefinitionWarning> warnings = [];
		if (args.IsCacheable == true && before.IsCacheable && FindNonCacheableType(before.ValueTypeName) is { } type) {
			warnings.Add(new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.CacheableType,
				$"Creatio does not preload {type} settings into pages, so caching has no effect on this one; pass "
				+ "is-cacheable false to match the system settings card."));
		}
		if (changed.Length == 0) {
			return new SysSettingDefinitionUpdateResult(true, SysSettingDefinitionStatuses.NoChange, before.Code,
				before.Id, Changed: changed, Before: ToView(before), After: ToView(before),
				UserOrRoleValueCount: userOrRoleValueCount, Warnings: warnings);
		}
		//Only a write sends the name back, so a blank stored name does not stop a request that changes nothing.
		if (string.IsNullOrWhiteSpace(merged.Name)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.InvalidName, before.Code, before,
				$"Refused to write sys-setting '{Shown(before.Code)}' with a blank name. Nothing was changed.",
				SysSettingFailureTexts.StoredNameBlankCause, SysSettingFailureTexts.StoredNameBlankRecovery);
		}
		//null, not empty, tells the caller a scan could not read the environment: the result and the warnings keep
		//"not checked" apart from "none found".
		IReadOnlyList<string> duplicateNameCodes = [];
		if (changed.Contains(NameProperty) && !TryFindOtherCodesWithName(merged.Name, before, out duplicateNameCodes)) {
			duplicateNameCodes = null;
		}
		IReadOnlyList<SysSettingBindingView> bindings =
			TryFindDefinitionBindings(before, out IReadOnlyList<SysSettingBindingView> found) ? found : null;
		warnings.AddRange(DescribeDefinitionChange(merged, changed, userOrRoleValueCount,
			duplicateNameCodes, bindings));
		if (args.DryRun == true) {
			return new SysSettingDefinitionUpdateResult(true, SysSettingDefinitionStatuses.Preview, before.Code,
				before.Id, changed, ToView(before), ToView(merged, before.ReferenceSchemaName),
				UserOrRoleValueCount: userOrRoleValueCount, DuplicateNameCodes: duplicateNameCodes,
				PackageBindings: bindings, Warnings: warnings);
		}
		return WriteAndVerifyDefinition(args, before, merged,
			new DefinitionFacts(changed, userOrRoleValueCount, duplicateNameCodes, bindings, warnings));
	}

	/// <summary>
	/// The write itself: the concurrency check, the request, the saved-row count and the read-back.
	/// </summary>
	private SysSettingDefinitionUpdateResult WriteAndVerifyDefinition(UpdateSysSettingDefinitionArgs args,
		SysSettingDefinitionSnapshot before, SysSettingDefinitionWrite merged, DefinitionFacts facts) {
		//The scans above take seconds on a large environment, and the write sends every column back, so a change
		//someone made since the first read would be undone without notice.
		SysSettingDefinitionSnapshot current = _sysSettingsManager.GetSysSettingDefinition(before.Code);
		SysSettingDefinitionUpdateResult conflict = DescribeConcurrentChange(before, current);
		if (conflict is not null) {
			return conflict;
		}
		SysSettingsManager.UpdateSysSettingDefinitionResponse response;
		try {
			response = _sysSettingsManager.UpdateSysSettingDefinition(merged);
		} catch (Exception ex) {
			return UnconfirmedDefinitionWrite(before, ex);
		}
		SysSettingDefinitionUpdateResult notSaved = DescribeUnsavedDefinition(before, response);
		if (notSaved is not null) {
			return notSaved;
		}
		SysSettingDefinitionSnapshot after;
		try {
			after = _sysSettingsManager.GetSysSettingDefinition(before.Code);
		} catch (Exception ex) {
			return SavedButNotReadBack(before, ex);
		}
		if (after is null || !WrittenAsRequested(after, merged, args)) {
			return DefinitionProviderFailure(SysSettingDefinitionStatuses.ReadBackMismatch, before,
				$"The definition of sys-setting '{Shown(before.Code)}' reads back differently from what was written.",
				after is null ? SysSettingFailureTexts.ReadBackMissingCause : SysSettingFailureTexts.ReadBackMismatchCause,
				SysSettingFailureTexts.ReadBackMismatchRecovery, after);
		}
		bool valueUnchanged = SameValueRows(current.ValueRows, after.ValueRows);
		if (!valueUnchanged) {
			facts.Warnings.Add(new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.ValueRowsChanged,
				"A value row of this setting changed during the call. clio wrote no value, so another user or process "
				+ "changed it; read the value with get-sys-setting."));
		}
		return new SysSettingDefinitionUpdateResult(true, SysSettingDefinitionStatuses.Updated, after.Code, after.Id,
			facts.Changed, ToView(before), ToView(after), valueUnchanged, facts.UserOrRoleValueCount,
			facts.DuplicateNameCodes, facts.Bindings, facts.Warnings);
	}

	/// <summary>What the checks before the write found, reported with the result.</summary>
	private sealed record DefinitionFacts(string[] Changed, int UserOrRoleValueCount,
		IReadOnlyList<string> DuplicateNameCodes, IReadOnlyList<SysSettingBindingView> Bindings,
		List<SysSettingDefinitionWarning> Warnings);

	/// <summary>
	/// Refuses the write when the setting was deleted or its definition changed since it was first read.
	/// </summary>
	private SysSettingDefinitionUpdateResult DescribeConcurrentChange(SysSettingDefinitionSnapshot before,
		SysSettingDefinitionSnapshot current) {
		if (current is null) {
			return RefuseDeletedDefinition(before);
		}
		return SameDefinition(before, current)
			? null
			: DefinitionProviderFailure(SysSettingDefinitionStatuses.Failed, before,
				$"Sys-setting '{Shown(before.Code)}' was changed by someone else while clio checked it. Nothing was changed.",
				SysSettingFailureTexts.DefinitionChangedConcurrentlyCause,
				SysSettingFailureTexts.DefinitionChangedConcurrentlyRecovery, current);
	}

	private SysSettingDefinitionUpdateResult RefuseDeletedDefinition(SysSettingDefinitionSnapshot before) =>
		DefinitionFailure(SysSettingDefinitionStatuses.NotFound, before.Code, before,
			$"Sys-setting '{Shown(before.Code)}' was deleted before the change was written. Nothing was changed.",
			SysSettingFailureTexts.DefinitionDeletedCause, SysSettingFailureTexts.DefinitionDeletedRecovery);

	/// <summary>
	/// The write request failed without an answer: the environment may have saved the change before the failure.
	/// </summary>
	private SysSettingDefinitionUpdateResult UnconfirmedDefinitionWrite(SysSettingDefinitionSnapshot before,
		Exception ex) {
		SysSettingFailure failure = ReportFailure(ex, DefinitionOperationLabel);
		return new SysSettingDefinitionUpdateResult(false, SysSettingDefinitionStatuses.Failed, before.Code, before.Id,
			Before: ToView(before), Error: failure.Error, ErrorCategory: failure.Category, Cause: failure.Cause,
			RecoveryAction: $"{failure.RecoveryAction} {SysSettingFailureTexts.DefinitionWriteUnconfirmedRecovery}",
			CorrelationId: failure.CorrelationId);
	}

	/// <summary>
	/// The environment confirmed the save, but the read-back failed, so the result must not say the change failed.
	/// </summary>
	private SysSettingDefinitionUpdateResult SavedButNotReadBack(SysSettingDefinitionSnapshot before, Exception ex) {
		SysSettingFailure failure = ReportFailure(ex, DefinitionOperationLabel);
		return new SysSettingDefinitionUpdateResult(false, SysSettingDefinitionStatuses.ReadBackMismatch, before.Code,
			before.Id, Before: ToView(before),
			Error: $"The change to sys-setting '{Shown(before.Code)}' was saved, but reading it back failed: {failure.Error}",
			ErrorCategory: failure.Category, Cause: failure.Cause,
			RecoveryAction: SysSettingFailureTexts.ReadBackFailedRecovery, CorrelationId: failure.CorrelationId);
	}

	/// <summary>
	/// The refusals that need no request: the code, unknown keys, a value, a blank name and an empty request.
	/// </summary>
	private SysSettingDefinitionUpdateResult RefuseDefinitionArgumentsLocally(UpdateSysSettingDefinitionArgs args) {
		if (string.IsNullOrWhiteSpace(args.Code) || !SysSettingsManager.SysSettingCodeRegex.IsMatch(args.Code)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.InvalidRequest, args.Code, null,
				"Refused: the code is missing or is not a valid sys-setting code. Nothing was changed.",
				SysSettingFailureTexts.InvalidCodeCause, SysSettingFailureTexts.ValidationRecovery);
		}
		Dictionary<string, JsonElement> unknown = (args.ExtensionData ?? [])
			.Where(pair => !RefusedDefinitionKeys.Contains(pair.Key))
			.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
		string unknownArgumentError = McpToolArgumentSupport.BuildUnknownArgumentError(unknown,
			$"Valid arguments: {DefinitionValidArguments}.");
		if (!string.IsNullOrWhiteSpace(unknownArgumentError)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.UnknownArgument, args.Code, null,
				$"Refused: {unknownArgumentError} Nothing was changed.", unknownArgumentError,
				SysSettingFailureTexts.ValidationRecovery);
		}
		if (HasOverflowValue(args, ValueKey) || HasOverflowValue(args, ValueFilePathKey)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.ValueNotAccepted, args.Code, null,
				$"Refused to change the value of sys-setting '{args.Code}' with this tool. Nothing was changed.",
				SysSettingFailureTexts.ValueNotAcceptedCause, SysSettingFailureTexts.ValueNotAcceptedRecovery);
		}
		if (args.Name is not null && string.IsNullOrWhiteSpace(args.Name)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.InvalidName, args.Code, null,
				$"Refused to give sys-setting '{args.Code}' a blank name. Nothing was changed.",
				SysSettingFailureTexts.InvalidNameCause, SysSettingFailureTexts.InvalidNameRecovery);
		}
		//A refused key alone still reaches its own refusal after the read: "type changes are refused, create a new
		//setting" tells the caller more than "nothing to change".
		bool refusedKeyGiven = RefusedDefinitionKeys.Any(key => HasOverflowValue(args, key));
		return !refusedKeyGiven && NoDefinitionPropertyGiven(args) ? RefuseNothingToChange(args.Code, null) : null;
	}

	private static bool NoDefinitionPropertyGiven(UpdateSysSettingDefinitionArgs args) =>
		args.Name is null && args.Description is null && args.IsCacheable is null && args.IsPersonal is null;

	private SysSettingDefinitionUpdateResult RefuseNothingToChange(string code, SysSettingDefinitionSnapshot before) =>
		DefinitionFailure(SysSettingDefinitionStatuses.NothingToChange, code, before,
			$"Nothing to change for sys-setting '{Shown(before?.Code ?? code)}'. Nothing was changed.",
			SysSettingFailureTexts.NothingToChangeCause, SysSettingFailureTexts.NothingToChangeRecovery);

	/// <summary>
	/// Refuses a code, value type, Lookup schema or portal flag that differs from the stored one. A value equal to
	/// the stored one is ignored, so a caller that echoes the definition it read is not refused.
	/// </summary>
	private SysSettingDefinitionUpdateResult RefuseImmutableDefinitionChanges(UpdateSysSettingDefinitionArgs args,
		SysSettingDefinitionSnapshot before) {
		if (TryReadOverflowText(args, ValueTypeNameKey, out string valueTypeName)
			&& !string.Equals(NormalizeValueTypeName(valueTypeName), NormalizeValueTypeName(before.ValueTypeName),
				StringComparison.OrdinalIgnoreCase)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.ValueTypeChangeNotSupported, before.Code, before,
				$"Refused to change the value type of sys-setting '{Shown(before.Code)}'. Nothing was changed.",
				SysSettingFailureTexts.ValueTypeChangeCause, SysSettingFailureTexts.ValueTypeChangeRecovery);
		}
		if (TryReadOverflowText(args, NewCodeKey, out string newCode)
			&& !string.Equals(newCode, before.Code, StringComparison.Ordinal)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.CodeChangeNotSupported, before.Code, before,
				$"Refused to change the code of sys-setting '{Shown(before.Code)}'. Nothing was changed.",
				SysSettingFailureTexts.CodeChangeCause, SysSettingFailureTexts.CodeChangeRecovery);
		}
		if (TryReadOverflowText(args, ReferenceSchemaNameKey, out string referenceSchemaName)
			&& !string.Equals(referenceSchemaName, before.ReferenceSchemaName ?? string.Empty,
				StringComparison.OrdinalIgnoreCase)) {
			return DefinitionFailure(SysSettingDefinitionStatuses.ReferenceSchemaChangeNotSupported, before.Code,
				before, $"Refused to change the Lookup entity schema of sys-setting '{Shown(before.Code)}'. Nothing was changed.",
				SysSettingFailureTexts.ReferenceSchemaChangeCause, SysSettingFailureTexts.ReferenceSchemaChangeRecovery);
		}
		if (HasOverflowValue(args, SspAvailableKey)
			&& ReadOverflowBoolean(args.ExtensionData[SspAvailableKey]) != before.IsSSPAvailable) {
			return DefinitionFailure(SysSettingDefinitionStatuses.SspFlagNotSupported, before.Code, before,
				$"Refused to change the portal flag of sys-setting '{Shown(before.Code)}'. Nothing was changed.",
				SysSettingFailureTexts.SspFlagCause, SysSettingFailureTexts.SspFlagRecovery);
		}
		return null;
	}

	/// <summary>
	/// Refuses turning caching on for a type Creatio does not cache. A stored <see langword="true"/> on such a type
	/// is left alone: create-sys-setting stores caching on by default for every type, so refusing it would block
	/// every other change to those settings.
	/// </summary>
	private SysSettingDefinitionUpdateResult RefuseCacheableForType(UpdateSysSettingDefinitionArgs args,
		SysSettingDefinitionSnapshot before) {
		if (args.IsCacheable != true || before.IsCacheable
			|| FindNonCacheableType(before.ValueTypeName) is not { } type) {
			return null;
		}
		return DefinitionFailure(SysSettingDefinitionStatuses.CacheableNotAllowedForType, before.Code, before,
			$"Refused to turn on caching for sys-setting '{Shown(before.Code)}' of type {type}. Nothing was changed.",
			SysSettingFailureTexts.CacheableNotAllowedCause, SysSettingFailureTexts.CacheableNotAllowedRecovery);
	}

	/// <summary>
	/// Turns an answer that did not save exactly one row into a result: <see langword="null"/> when it did.
	/// </summary>
	/// <remarks>
	/// The platform answers <c>rowsAffected</c> 0 both for a setting that is gone and for a save a handler
	/// cancelled, with <c>success: true</c> either way, so the setting is read again to tell them apart.
	/// </remarks>
	private SysSettingDefinitionUpdateResult DescribeUnsavedDefinition(SysSettingDefinitionSnapshot before,
		SysSettingsManager.UpdateSysSettingDefinitionResponse response) {
		if (!response.Success) {
			SysSettingFailure failure = ReportProviderFailure(response.ResponseStatus?.Message, DefinitionOperationLabel);
			return new SysSettingDefinitionUpdateResult(false, SysSettingDefinitionStatuses.Failed, before.Code,
				before.Id, Before: ToView(before), Error: failure.Error, ErrorCategory: failure.Category,
				Cause: failure.Cause, RecoveryAction: failure.RecoveryAction, CorrelationId: failure.CorrelationId);
		}
		if (response.RowsAffected == 1) {
			return null;
		}
		if (response.RowsAffected != 0) {
			return DefinitionProviderFailure(SysSettingDefinitionStatuses.Failed, before,
				$"Failed {DefinitionOperationLabel}: the environment did not confirm the change to sys-setting '{Shown(before.Code)}'.",
				SysSettingFailureTexts.DefinitionUnexpectedRowsCause, SysSettingFailureTexts.DefinitionNotSavedRecovery);
		}
		SysSettingDefinitionSnapshot now = _sysSettingsManager.GetSysSettingDefinition(before.Code);
		return now is null
			? RefuseDeletedDefinition(before)
			: DefinitionProviderFailure(SysSettingDefinitionStatuses.Failed, before,
				$"Failed {DefinitionOperationLabel}: the environment did not save the change to sys-setting '{Shown(before.Code)}'.",
				SysSettingFailureTexts.DefinitionNotSavedCause, SysSettingFailureTexts.DefinitionNotSavedRecovery, now);
	}

	/// <summary>
	/// Lists the package bindings that ship the definition, with whether each package can be changed here.
	/// </summary>
	/// <returns>Whether the bindings could be read; <paramref name="found"/> is empty when they could not. A failed
	/// scan does not fail the change: the binding list is a fact for the caller, not a precondition.</returns>
	private bool TryFindDefinitionBindings(SysSettingDefinitionSnapshot before,
		out IReadOnlyList<SysSettingBindingView> found) {
		found = [];
		try {
			IReadOnlyList<SysSettingDefinitionBinding> bindings =
				_sysSettingsManager.FindDefinitionBindings(before.Id, before.Code);
			if (bindings.Count == 0) {
				return true;
			}
			string systemMaintainer = TryReadSystemMaintainer();
			found = bindings
				.Select(binding => new SysSettingBindingView(binding.PackageName, binding.BindingName,
					_packageEditability.Evaluate(binding.PackageName, binding.Maintainer,
						binding.InstallType ?? PackageEditabilityCheck.UnknownInstallType, systemMaintainer).IsEditable,
					binding.Unverified))
				.ToArray();
			return true;
		} catch (Exception ex) when (IsEnvironmentReadFailure(ex)) {
			_logger.WriteDebug($"The package bindings of sys-setting '{Shown(before.Code)}' could not be read ({ex.GetType().Name}).");
			return false;
		}
	}

	//Editability only decides how a binding is reported, so a failed read of the Maintainer setting keeps the
	//bindings already found and reports none of them as editable.
	private string TryReadSystemMaintainer() {
		try {
			return _packageEditability.ReadSystemMaintainer();
		} catch (Exception ex) when (IsEnvironmentReadFailure(ex)) {
			_logger.WriteDebug($"The {PackageEditabilityCheck.MaintainerSettingCode} system setting could not be read ({ex.GetType().Name}).");
			return null;
		}
	}

	/// <summary>
	/// Lists the codes of other settings with the new name.
	/// </summary>
	/// <returns>Whether the codes could be read; <paramref name="codes"/> is empty when they could not. Like the
	/// binding scan, a failed lookup does not fail the change: a duplicate name is a warning, not a refusal.</returns>
	private bool TryFindOtherCodesWithName(string name, SysSettingDefinitionSnapshot before,
		out IReadOnlyList<string> codes) {
		try {
			codes = _sysSettingsManager.FindOtherCodesWithName(name, before.Id);
			return true;
		} catch (Exception ex) when (IsEnvironmentReadFailure(ex)) {
			_logger.WriteDebug($"The other sys-settings named like '{Shown(before.Code)}' could not be read ({ex.GetType().Name}).");
			codes = [];
			return false;
		}
	}

	/// <summary>
	/// Whether a read from the environment failed: a transport, authentication, non-JSON or provider failure anywhere
	/// in the exception chain, including inside the <see cref="AggregateException"/> the client's synchronous waits
	/// wrap it in, or the server's <c>success: false</c> answer to a SelectQuery. Anything else is a defect in clio and
	/// fails the call.
	/// </summary>
	private static bool IsEnvironmentReadFailure(Exception ex) {
		for (Exception current = ex; current is not null; current = current.InnerException) {
			if (current is AggregateException aggregate) {
				return aggregate.InnerExceptions.Any(IsEnvironmentReadFailure);
			}
			if (current is IServerDetailCarrier or HttpRequestException or WebException or SocketException
				or TaskCanceledException or AuthenticationException or UnauthorizedAccessException or JsonException
				or NonJsonServiceResponseException) {
				return true;
			}
			//Exact type and the helper's own prefix: ObjectDisposedException and System.Text.Json's errors are
			//InvalidOperationExceptions too, and they are clio defects.
			if (current.GetType() == typeof(InvalidOperationException)
				&& current.Message.StartsWith(SelectQueryHelper.FailureMessagePrefix, StringComparison.Ordinal)) {
				return true;
			}
		}
		return false;
	}

	private static IEnumerable<SysSettingDefinitionWarning> DescribeDefinitionChange(
		SysSettingDefinitionWrite merged, string[] changed,
		int userOrRoleValueCount, IReadOnlyList<string> duplicateNameCodes,
		IReadOnlyList<SysSettingBindingView> bindings) {
		if (changed.Contains(NameProperty) || changed.Contains(DescriptionProperty)) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.NameCulture,
				"The name and description are written in the connected user's profile culture only; other languages "
				+ "keep their text.");
		}
		if (changed.Contains(CacheableProperty)) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.CacheReload,
				"Caching changed: Creatio reloads its server value cache for this setting, and browser sessions that "
				+ "are already open may keep the old value until the user logs in again.");
		}
		if (changed.Contains(PersonalProperty) && userOrRoleValueCount > 0) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.PersonalPrecedence,
				merged.IsPersonal
					? $"{userOrRoleValueCount} value(s) set for users or roles are kept. With is-personal true, a "
						+ "user's own value wins over the values of the user's roles."
					: $"{userOrRoleValueCount} value(s) set for users or roles are kept. With is-personal false, the "
						+ "value with the lowest position wins, so a role value set later can override a user's own value.");
		}
		if (duplicateNameCodes is null) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.DuplicateNameNotChecked,
				"The other settings could not be read, so it is unknown whether another setting has this name.");
		} else if (duplicateNameCodes.Count > 0) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.DuplicateName,
				$"{duplicateNameCodes.Count} other setting(s) have this name (duplicate-name-codes). A data binding "
				+ "that matches settings by name can pick the wrong one, so prefer a unique name.");
		}
		if (bindings is null) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.BindingsNotChecked,
				"The package bindings could not be read, so it is unknown whether a package ships this setting's "
				+ "definition.");
			yield break;
		}
		foreach (SysSettingBindingView binding in bindings) {
			yield return new SysSettingDefinitionWarning(SysSettingDefinitionWarningKinds.PackageBindingStale,
				DescribeStaleBinding(binding));
		}
	}

	private static string DescribeStaleBinding(SysSettingBindingView binding) {
		string package = McpToolArgumentSupport.DescribeCallerKey(binding.Package);
		string name = McpToolArgumentSupport.DescribeCallerKey(binding.Binding);
		if (binding.Unverified) {
			string unread = $"Package '{package}' has data binding '{name}' for system settings whose data could not "
				+ "be read, so it may or may not ship this setting; ";
			return binding.Editable
				? unread + "check it with read-data-binding-db before you create it again."
				: unread + "the package is not confirmed as editable on this environment, so report it rather than "
					+ "change it.";
		}
		return binding.Editable
			? $"Package '{package}' ships this setting's definition in data binding '{name}'; the binding ships the "
				+ "old properties until it is created again (get-guidance name=sys-settings)."
			: $"Package '{package}' ships this setting's definition in data binding '{name}' and is not confirmed as "
				+ "editable on this environment, so it keeps shipping the old properties; report it rather than change it.";
	}

	//Every sys-setting tool reports an unknown code with one category, so an agent branches the same way on each.
	private SysSettingDefinitionUpdateResult DefinitionFailure(string status, string code,
		SysSettingDefinitionSnapshot before, string error, string cause, string recovery) =>
		DefinitionFailureResult(status, before?.Code ?? code, before, null,
			new SysSettingFailure(error,
				status == SysSettingDefinitionStatuses.NotFound
					? SysSettingErrorCategories.NotFound
					: SysSettingErrorCategories.Validation,
				cause, recovery, _correlationIds.New()));

	//Reached only after the definition was read, so the code is the stored one and the environment, not the request,
	//is what failed.
	private SysSettingDefinitionUpdateResult DefinitionProviderFailure(string status, SysSettingDefinitionSnapshot before,
		string error, string cause, string recovery, SysSettingDefinitionSnapshot after = null) =>
		DefinitionFailureResult(status, before.Code, before, after,
			new SysSettingFailure(error, SysSettingErrorCategories.ProviderFailure, cause, recovery, _correlationIds.New()));

	private SysSettingDefinitionUpdateResult DefinitionFailureResult(string status, string code,
		SysSettingDefinitionSnapshot before, SysSettingDefinitionSnapshot after, SysSettingFailure failure) {
		_failures.LogFailureLine(failure);
		return new SysSettingDefinitionUpdateResult(false, status, code ?? string.Empty, before?.Id,
			Before: ToView(before), After: ToView(after), Error: failure.Error, ErrorCategory: failure.Category,
			Cause: failure.Cause, RecoveryAction: failure.RecoveryAction, CorrelationId: failure.CorrelationId);
	}

	private static SysSettingDefinitionWrite MergeDefinition(SysSettingDefinitionSnapshot before,
		UpdateSysSettingDefinitionArgs args) =>
		new(before.Id, before.Code, args.Name ?? before.Name, args.Description ?? before.Description ?? string.Empty,
			before.ValueTypeName, before.ReferenceSchemaUId, args.IsCacheable ?? before.IsCacheable,
			args.IsPersonal ?? before.IsPersonal, before.IsSSPAvailable);

	private static string[] DiffDefinition(SysSettingDefinitionSnapshot before, SysSettingDefinitionWrite merged) {
		List<string> changed = [];
		if (!string.Equals(before.Name, merged.Name, StringComparison.Ordinal)) {
			changed.Add(NameProperty);
		}
		if (!string.Equals(before.Description ?? string.Empty, merged.Description, StringComparison.Ordinal)) {
			changed.Add(DescriptionProperty);
		}
		if (before.IsCacheable != merged.IsCacheable) {
			changed.Add(CacheableProperty);
		}
		if (before.IsPersonal != merged.IsPersonal) {
			changed.Add(PersonalProperty);
		}
		return changed.ToArray();
	}

	/// <summary>
	/// Whether the read-back holds every requested property and the four the write preserves. Properties the
	/// caller did not ask for are not compared: a text read in a fallback culture must not fail a flag change.
	/// </summary>
	private static bool WrittenAsRequested(SysSettingDefinitionSnapshot after, SysSettingDefinitionWrite merged,
		UpdateSysSettingDefinitionArgs args) =>
		string.Equals(after.Code, merged.Code, StringComparison.Ordinal)
		&& string.Equals(after.ValueTypeName, merged.ValueTypeName, StringComparison.Ordinal)
		&& after.ReferenceSchemaUId == merged.ReferenceSchemaUId
		&& after.IsSSPAvailable == merged.IsSSPAvailable
		&& (args.Name is null || string.Equals(after.Name, merged.Name, StringComparison.Ordinal))
		&& (args.Description is null
			|| string.Equals(after.Description ?? string.Empty, merged.Description, StringComparison.Ordinal))
		&& (args.IsCacheable is null || after.IsCacheable == merged.IsCacheable)
		&& (args.IsPersonal is null || after.IsPersonal == merged.IsPersonal);

	private static bool SameDefinition(SysSettingDefinitionSnapshot first, SysSettingDefinitionSnapshot second) =>
		first.Id == second.Id
		&& string.Equals(first.Code, second.Code, StringComparison.Ordinal)
		&& string.Equals(first.Name, second.Name, StringComparison.Ordinal)
		&& string.Equals(first.Description ?? string.Empty, second.Description ?? string.Empty, StringComparison.Ordinal)
		&& string.Equals(first.ValueTypeName, second.ValueTypeName, StringComparison.Ordinal)
		&& first.ReferenceSchemaUId == second.ReferenceSchemaUId
		&& first.IsCacheable == second.IsCacheable
		&& first.IsPersonal == second.IsPersonal
		&& first.IsSSPAvailable == second.IsSSPAvailable;

	/// <summary>
	/// Compares the value rows as sets keyed by Id, because the value-row read has no ordering.
	/// </summary>
	private static bool SameValueRows(IReadOnlyList<SysSettingValueRowSnapshot> before,
		IReadOnlyList<SysSettingValueRowSnapshot> after) =>
		before.Count == after.Count && new HashSet<SysSettingValueRowSnapshot>(before).SetEquals(after);

	private static SysSettingDefinitionView ToView(SysSettingDefinitionSnapshot snapshot) =>
		snapshot is null
			? null
			: new SysSettingDefinitionView(snapshot.Name, snapshot.Description ?? string.Empty, snapshot.ValueTypeName,
				snapshot.ReferenceSchemaName, snapshot.IsCacheable, snapshot.IsPersonal, snapshot.IsSSPAvailable);

	private static SysSettingDefinitionView ToView(SysSettingDefinitionWrite write, string referenceSchemaName) =>
		new(write.Name, write.Description, write.ValueTypeName, referenceSchemaName, write.IsCacheable,
			write.IsPersonal, write.IsSSPAvailable);

	private static string FindNonCacheableType(string valueTypeName) =>
		Array.Find(NonCacheableTypeNames,
			type => string.Equals(type, valueTypeName, StringComparison.OrdinalIgnoreCase));

	/// <summary>The value type with the aliases <c>create-sys-setting</c> accepts mapped to the stored names.</summary>
	private static string NormalizeValueTypeName(string valueTypeName) =>
		valueTypeName?.Trim() switch {
			{ } name when string.Equals(name, "Currency", StringComparison.OrdinalIgnoreCase) => "Money",
			{ } name when string.Equals(name, "Decimal", StringComparison.OrdinalIgnoreCase) => "Float",
			var name => name ?? string.Empty
		};

	private static bool HasOverflowValue(UpdateSysSettingDefinitionArgs args, string key) =>
		args.ExtensionData is not null
		&& args.ExtensionData.TryGetValue(key, out JsonElement value)
		&& value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

	/// <summary>
	/// Reads an overflow key as text. A JSON <c>null</c> counts as absent; a non-string keeps its JSON text, which
	/// never equals a stored value and so is refused.
	/// </summary>
	private static bool TryReadOverflowText(UpdateSysSettingDefinitionArgs args, string key, out string text) {
		text = null;
		if (!HasOverflowValue(args, key)) {
			return false;
		}
		JsonElement value = args.ExtensionData[key];
		text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
		return true;
	}

	/// <summary>A JSON boolean or its text; <see langword="null"/> for anything else, which is refused.</summary>
	private static bool? ReadOverflowBoolean(JsonElement value) =>
		value.ValueKind switch {
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			JsonValueKind.String when bool.TryParse(value.GetString(), out bool parsed) => parsed,
			_ => null
		};

	//The stored code is the platform's text, not the validated argument: MSSQL matches it ignoring case and
	//trailing spaces, so it is sanitized like any text the caller did not write.
	private static string Shown(string code) => McpToolArgumentSupport.DescribeCallerKey(code);

	private static string DescribeEnvironment(string environmentName) =>
		string.IsNullOrWhiteSpace(environmentName)
			? string.Empty
			: $" on environment '{McpToolArgumentSupport.DescribeCallerKey(environmentName)}'";
}
