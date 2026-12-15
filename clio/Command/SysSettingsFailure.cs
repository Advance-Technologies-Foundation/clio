namespace Clio.Command;

/// <summary>
/// The classified failure of one sys-setting operation, decomposed into the parts a caller can act on.
/// </summary>
/// <remarks>
/// <see cref="Error"/> keeps the exact text the command produced before issue #1329 - the MCP envelope's
/// <c>error</c> field and several tests pin it by equality - so the diagnosis it used to discard now
/// travels beside it instead of replacing it: <see cref="Cause"/> says what happened,
/// <see cref="RecoveryAction"/> says what to do about it, and <see cref="CorrelationId"/> is the token
/// that finds the matching log line.
/// </remarks>
/// <param name="Error">The legacy single-line message, unchanged.</param>
/// <param name="Category">One of <see cref="SysSettingErrorCategories"/>.</param>
/// <param name="Cause">What failed. Fixed local text, except where the cause is already a locally
/// composed diagnostic (a provider failure or an argument rejection).</param>
/// <param name="RecoveryAction">Fixed local text naming the operator's next step.</param>
/// <param name="CorrelationId">The ID shared with the log line written for this failure.</param>
public sealed record SysSettingFailure(
	string Error,
	string Category,
	string Cause,
	string RecoveryAction,
	string CorrelationId);

/// <summary>
/// The <c>error-category</c> values a sys-setting failure envelope can carry. Stable strings: an agent
/// branches on them, so they are part of the tool contract.
/// </summary>
public static class SysSettingErrorCategories {

	/// <summary>The environment rejected the credentials.</summary>
	public const string Authentication = "Authentication";

	/// <summary>The environment could not be reached at all.</summary>
	public const string Network = "Network";

	/// <summary>The data provider reported an unsuccessful response; its message is the diagnosis.</summary>
	public const string ProviderFailure = "ProviderFailure";

	/// <summary>The request was refused by clio before it reached the environment.</summary>
	public const string Validation = "Validation";

	/// <summary>The environment was read and has no such item; nothing was changed.</summary>
	public const string NotFound = "NotFound";

	/// <summary>
	/// The environment was read and clio refused the write because of what it found, or the environment refused it as
	/// a rights failure; nothing was changed.
	/// </summary>
	public const string Refused = "Refused";

	/// <summary>
	/// The environment could not be resolved from local clio configuration - it is not registered, or the
	/// settings file is unusable. Nothing was sent anywhere.
	/// </summary>
	public const string Configuration = "Configuration";

	/// <summary>The failure fits none of the above.</summary>
	public const string Unknown = "Unknown";
}

/// <summary>
/// The fixed local texts a sys-setting failure envelope surfaces.
/// </summary>
/// <remarks>
/// Fixed, and local, on purpose. The cause and the recovery action are read by an operator and by an AI
/// agent, so they must not be composed from server-controlled prose - see issue #1333 for the failure
/// mode that rule exists to close.
/// </remarks>
internal static class SysSettingFailureTexts {

	internal const string AuthenticationCause =
		"The environment rejected the credentials of the registered user.";

	internal const string AuthenticationRecovery =
		"Verify the environment credentials (for an expired password, repair the registered profile) and retry.";

	internal const string NetworkCause =
		"The environment could not be reached.";

	internal const string NetworkRecovery =
		"Check the environment URL, network connectivity and the VPN, then retry.";

	internal const string NonJsonResponseCause =
		"Creatio answered with something that is not JSON - a proxy, gateway or WAF page, or a URL that does "
		+ "not reach Creatio.";

	internal const string NonJsonResponseRecovery =
		"Check that the environment URL points at Creatio itself and that no gateway is intercepting the "
		+ "request, then retry. Rerun with --debug and quote the correlation ID to see the redacted "
		+ "excerpt of what the environment actually answered.";

	//PR review: the --debug advice lives HERE, not in the exception message. Only a handler that mints a
	//correlation ID and writes ServerDetail can honour it, and the manager's write endpoints are also
	//called by UnlockPackageCommand, ApplyEnvironmentManifestCommand, SetBackgroundImageCommand and
	//IdentityServiceDeploymentService, which do neither - the sentence would be false there.
	internal const string UnexpectedResponseShapeCause =
		"Creatio answered with valid JSON that does not match the DataService response the operation "
		+ "expects - the endpoint, the Creatio version, or the service behind the URL may not be the "
		+ "expected one.";

	internal const string UnexpectedResponseShapeRecovery =
		"Confirm the environment URL addresses Creatio itself and that its version supports this "
		+ "operation, then retry. Rerun with --debug and quote the correlation ID to see the redacted "
		+ "excerpt of what the environment actually answered.";

	internal const string ProviderFailureRecovery =
		"Read the cause, correct the reported condition on the environment, and retry.";

	//PR #1373 review: an unresolvable environment and a missing/unsupported credential need OPPOSITE advice.
	//"Register the environment with reg-web-app" is unusable over mcp-http credential passthrough - there is no
	//environment to register and reg-web-app is not reachable on that transport.
	internal const string PassthroughAuthenticationRecovery =
		"Supply the authentication material the message names (a Bearer access token, or a login/password pair) "
		+ "and call the operation again.";

	internal const string RefusedTargetRecovery =
		"The target URL was refused by policy for the reason the cause names; use an allowed environment URL "
		+ "rather than retrying this one.";

	internal const string ConfigurationRecovery =
		"Register the environment with reg-web-app, or pick one from list-environments.";

	//PR #1373 review: the two non-exception refusals had no fixed local cause of their own, so both returned an
	//envelope with all four new fields null - which contradicts the contract's "Null on success" and leaves an
	//agent unable to tell a real refusal from success. The create path was worse: its `error` was composed purely
	//from server-controlled `ResponseStatus.Message`, exactly the prose #1333 says must not be the only failure
	//text.
	internal const string RefusedCreateCause =
		"Creatio refused the sys-setting insert; the request reached the environment and was not applied.";

	internal const string RefusedCreateRecovery =
		"Read the error text for the environment's own reason, check that the code is not already taken and that "
		+ "the value type is one Creatio accepts, then retry.";

	internal const string RefusedUpdateCause =
		"Creatio did not apply the sys-setting write; the setting may not exist, or the value did not match its "
		+ "expected type.";

	internal const string RefusedUpdateRecovery =
		"Confirm the setting exists (list-sys-settings) and that the value matches its type, then retry.";

	internal const string ValidationRecovery =
		"Correct the argument named in the cause and call the operation again.";

	internal const string UnknownCause =
		"The operation failed and no cause could be determined from the failure.";

	internal const string UnknownRecovery =
		"Retry the operation; if it fails again, rerun clio with --debug and quote the correlation ID.";

	internal const string DefinitionNotFoundCause = "No system setting has this code.";

	internal const string DefinitionNotFoundRecovery = "Check the code with list-sys-settings.";

	internal const string DeletePreviewCause = "confirm was not true.";

	internal const string DeletePreviewRecovery =
		"Ask the user in chat; on an explicit yes, repeat the call with confirm: true and the plan-checksum.";

	internal const string DeleteChecksumMissingCause = "confirm was true but plan-checksum is missing.";

	internal const string DeleteChecksumMissingRecovery =
		"Call delete-sys-setting without confirm, show the preview to the user, and on an explicit yes repeat it with "
		+ "confirm: true and its plan-checksum.";

	internal const string DeletePlanChangedCause =
		"The setting, its values or its package bindings changed since the preview the plan-checksum belongs to.";

	internal const string DeletePlanChangedRecovery =
		"Show the new preview in this response to the user and ask again; on an explicit yes, repeat the call with "
		+ "its plan-checksum.";

	internal const string DeleteBoundInPackageCause = "The setting is shipped by a package data binding.";

	internal const string DeleteBoundInPackageRecovery =
		"Tell the user which packages ship it. Either the user removes the setting from those packages first (where "
		+ "the package is developed, or in the Configuration section), then you preview the delete again; or, only if "
		+ "the user explicitly agrees to delete it here while the packages keep shipping it, preview again with "
		+ "keep-package-bindings: true.";

	internal const string DeleteForeignPackageCause =
		"The package was created by a third-party publisher or installed from the file archive (its maintainer differs "
		+ "from this environment's Maintainer setting, or it was installed from a file or a repository). Deleting the "
		+ "setting here would not remove it from that package, and the package's next install or update would create "
		+ "it again.";

	internal const string DeleteForeignPackageRecovery =
		"Do not delete it here. If the package is your own, remove the setting from the package where the package is "
		+ "developed and install the new version, or make the package editable here as the data-bindings guide "
		+ "describes; then preview the delete again.";

	internal const string DeleteCodeWithoutPrefixCause =
		"No package ships the setting and its code lacks this environment's schema name prefix, so it is treated as a "
		+ "product setting created by product code or an install script.";

	internal const string DeleteCodeWithoutPrefixRecovery =
		"Do not delete it through clio. If the user is sure it is their own setting, they can delete it in the System "
		+ "settings section.";

	internal const string DeleteForbiddenCause =
		"The connected user lacks the CanManageSysSettings operation (needed to delete a setting) or "
		+ "CanManageSolution (needed to read its values and package bindings), or the environment restricts system "
		+ "operations.";

	internal const string DeleteForbiddenRecovery =
		"Ask an administrator to grant the operations to the user, or connect as a user who has them; then preview the "
		+ "delete again.";

	internal const string DeleteUnavailableCause =
		"A read the pre-flight needs failed, so clio cannot prove the setting is safe to delete.";

	internal const string DeleteUnavailableRecovery =
		"Retry the preview; if it fails again, rerun clio with --debug and quote the correlation ID.";

	internal const string DeleteTooManyValuesCause =
		"The setting has 10,000 or more value rows. clio does not read them all, so the preview would leave some out.";

	internal const string DeleteTooManyValuesRecovery =
		"A retry gives the same answer. Tell the user; they can delete the setting in the System settings section.";

	internal const string DeleteUnverifiedCause =
		"The delete call completed, but clio could not read back whether the setting is gone.";

	internal const string DeleteUnverifiedAfterFailedCallCause =
		"The delete call failed, and clio could not read back whether the setting is gone; the environment may have "
		+ "applied the delete before the failure.";

	internal const string DeleteUnverifiedRecovery =
		"Check with get-sys-setting whether the setting still exists before you retry; never repeat the delete blind.";

	internal const string DeleteFailedCause =
		"The environment still has the setting, or values of it, after the delete call.";

	internal const string DeleteFailedRecovery =
		"Read the setting with get-sys-setting and check the environment's log; preview the delete again before any "
		+ "retry.";

	internal const string DefinitionDeletedCause =
		"The setting was deleted after clio read it and before the change was written.";

	internal const string DefinitionDeletedRecovery =
		"Check with list-sys-settings whether the setting still exists, and create it again only if the user "
		+ "asks for it.";

	internal const string InvalidCodeCause =
		"The code is missing or is not a Creatio identifier (a letter, then letters, digits or underscores).";

	internal const string InvalidNameCause = "The name is blank.";

	internal const string InvalidNameRecovery = "Pass a non-blank name, or omit name to keep the current one.";

	internal const string NothingToChangeCause = "None of name, description, is-cacheable and is-personal was given.";

	internal const string NothingToChangeRecovery =
		"Pass at least one of name, description, is-cacheable or is-personal.";

	internal const string ValueNotAcceptedCause = "This tool changes a setting's properties, never its value.";

	internal const string ValueNotAcceptedRecovery =
		"Set the value with update-sys-setting, and call this tool without value or value-file-path.";

	internal const string CodeChangeCause =
		"Access rights to a setting are stored against its code and stay on the old code; cached reads by the new "
		+ "code fail until the cache reloads; processes, column defaults and code refer to the setting by its code.";

	internal const string CodeChangeRecovery =
		"Create a new setting with the new code (create-sys-setting) and move every reader to it; the old setting "
		+ "can stay until it is deleted with the user's confirmation.";

	internal const string ValueTypeChangeCause =
		"Creatio stores a setting's values in one column per type. After a type change the stored values stay in "
		+ "the old column, reads return an empty value, and cached reads keep returning the old one.";

	internal const string ValueTypeChangeRecovery =
		"Create a new setting with the new type (create-sys-setting) and move every reader to its code; the old "
		+ "setting can stay until it is deleted with the user's confirmation.";

	internal const string ReferenceSchemaChangeCause =
		"A Lookup setting's stored values are records of its current entity schema; another schema would leave "
		+ "them pointing at records it does not have.";

	internal const string ReferenceSchemaChangeRecovery =
		"Create a new Lookup setting on the other schema (create-sys-setting) and move every reader to its code.";

	internal const string SspFlagCause =
		"Whether portal users may read a setting is outside what this tool changes.";

	internal const string SspFlagRecovery =
		"Leave is-ssp-available out; change the flag on the setting's card in Creatio if the user asks for it.";

	internal const string CacheableNotAllowedCause =
		"Creatio does not preload Binary, LongText, MaxSizeText, SecureText, Date, Time or DateTime settings into "
		+ "pages, and its system settings card does not allow caching them.";

	internal const string CacheableNotAllowedRecovery = "Leave is-cacheable false for this type.";

	internal const string DefinitionNotSavedCause =
		"Creatio answered that no row was saved although the setting exists; a save handler on the environment "
		+ "may have cancelled the save.";

	internal const string DefinitionUnexpectedRowsCause =
		"Creatio answered with a saved-row count other than one for a single setting.";

	internal const string DefinitionNotSavedRecovery =
		"Read the setting with get-sys-setting; if it is unchanged, check the environment's log for the cancelled "
		+ "save, then retry.";

	internal const string ReadBackMismatchCause =
		"Creatio acknowledged the write, but a requested property reads back differently - a save handler may have "
		+ "changed it, or the text was stored in another culture.";

	internal const string ReadBackMissingCause =
		"Creatio acknowledged the write, but the setting could not be read back by its code.";

	internal const string ReadBackMismatchRecovery =
		"Compare before and after, read the setting with get-sys-setting, and retry only if the difference is "
		+ "not explained.";

	internal const string ReadBackFailedRecovery =
		"Read the setting with get-sys-setting to confirm the change; repeating the same change answers no-change.";

	internal const string DefinitionWriteUnconfirmedRecovery =
		"The environment may have saved the change before the failure: read the setting with get-sys-setting "
		+ "before you repeat it.";

	internal const string DefinitionChangedConcurrentlyCause =
		"Another user or process changed the setting's definition after clio read it; writing now would undo that "
		+ "change, because every property is sent back.";

	internal const string DefinitionChangedConcurrentlyRecovery =
		"Read the setting again with get-sys-setting (after shows the current definition) and repeat the change "
		+ "if it is still wanted.";

	internal const string StoredNameBlankCause =
		"The setting has no name in the connected user's culture, and every write sends the name back.";

	internal const string StoredNameBlankRecovery = "Pass a non-blank name with the change.";
}
