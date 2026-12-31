using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Acornima.Ast;
using Clio.Common;
using Clio.UserEnvironment;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
	Justification = "DI composition root: update-page requires eleven constructor-injected collaborators, among "
		+ "them the persisted-resource-key reader that keeps the label-resource rescue to one schema "
		+ "read per (environment, schema) across this tool's gate and the command-level gate, and the documented "
		+ "request catalog the save-time lint reads with the version validation resolves. A parameter "
		+ "object would obscure the tool's injected contract; this mirrors the S107 suppression on PageSyncTool.")]
public sealed class PageUpdateTool(
	PageUpdateCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IMobileComponentInfoCatalog mobileComponentCatalog,
	IComponentInfoCatalog webComponentCatalog,
	IPageBaselineGuard pageBaselineGuard,
	IPersistedResourceKeyReader persistedResourceKeyReader,
	IPageDataSourceReferenceValidator dataSourceValidator,
	IPlatformVersionResolverFactory? resolverFactory = null,
	ISettingsRepository? settingsRepository = null,
	IDocumentedRequestCatalog? documentedRequests = null)
	: BaseTool<PageUpdateOptions>(command, logger, commandResolver) {

	// BaseTool takes these two and exposes neither, so read them from fields: reading the primary-constructor
	// parameters in the body instead makes the compiler capture them again alongside the base's copy (CS9107/CS9124).
	private readonly ILogger _logger = logger;
	private readonly IToolCommandResolver _commandResolver = commandResolver;

	internal const string ToolName = "update-page";

	// Prefix shared by every offline validation-failure response so the wording stays consistent.
	private const string ValidationFailedPrefix = "Validation failed: ";

	/// <summary>
	/// Advisory emitted when <c>validate=false</c> and <c>force=true</c> are combined. The two flags are
	/// ORTHOGONAL - one gates content checks, the other the baseline/conflict guard - so the pair is
	/// allowed: refusing it would dead-end the caller who genuinely has to overwrite an external change on
	/// a page that carries a pre-existing defect, and sync-pages already supports the same combination via
	/// its per-page force flag. The caller is told both guards are down rather than being blocked.
	/// </summary>
	internal const string ForceValidateAdvisory =
		"Both the content-validation chain (validate=false) and the baseline/conflict guard (force=true) are disabled for this save; only the structural floor and the baseline refresh still apply.";

	// The issue behind the escape hatch was discoverability: an agent that trips a content rule on a
	// PRE-EXISTING defect had no way to learn `validate=false` exists short of reading the tool
	// description or the curated contract. Every failure the flag would actually have skipped names it.
	// Only content failures carry the hint - the structural floor (markers, JS syntax, mobile JSON shape)
	// is not bypassable, so advertising the flag there would be a false lead.
	internal static PageUpdateResponse WithEscapeHatchHint(PageUpdateResponse failure) {
		if (failure?.Error == null ||
			failure.Error.Contains(PageUpdateCommand.ValidationEscapeHatchHint, StringComparison.Ordinal) ||
			failure.Error.Contains(PageDataSourceReferenceValidator.NoBypassNote, StringComparison.Ordinal)) {
			return failure;
		}
		failure.Error += PageUpdateCommand.ValidationEscapeHatchHint;
		return failure;
	}

	// Prefix for the up-front append/full-config rejection. Exposed as a shared constant so the unit and
	// e2e tests assert against it instead of a duplicated string literal (ENG-93090 RC-5).
	internal const string AppendFullConfigRejectionPrefix = "Append merge cannot use this body: ";

	// The page-modification guide pointer appended to the append/full-config hint. Kept as one constant
	// so a guide-path rename has a single owner and prefix-only test assertions cannot mask drift (ENG-93090 RC-14).
	private const string AppendFullConfigDocsPointer =
		" See docs://mcp/guides/page-modification for the append diff-form contract.";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	// Issues no client requests: the pre-save LLM semantic review (sampling) was removed in ENG-98526, so a
	// half-duplex relay is sufficient. SharedFileResource is .clio-pages — the IPageBaselineGuard conflict
	// baseline under .clio-pages/{schema}/meta.json, which two clio processes could otherwise race.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.ClioPages)]
	[Description("Update a Freedom UI page schema body. environment-name preferred; uri/login/password fallback only. " +
		PageBodyAstLinter.DesignerSafetySummary +
		"In append mode, SCHEMA_CONVERTERS and SCHEMA_VALIDATORS are merged by type key with incoming entries winning, and the SCHEMA_DEPS/SCHEMA_ARGS imports by module name; the final merged body is rejected if it contains a custom validator reference without a matching SCHEMA_VALIDATORS declaration. " +
		"Set validate=false only as an explicit escape hatch for a pre-existing page defect; it skips client-side content and run-process validation, while JavaScript syntax, AST loadability, replace-mode marker integrity, web parentName resolution against the target hierarchy, the insert/move propertyName-slot check, the mobile JSON-object structure check, the confirmation of new custom mobile components, and the page baseline/conflict guard remain mandatory. It stays combinable with force=true - the two flags are orthogonal (one gates content checks, the other the baseline/conflict guard) - and the response then warns that both are relaxed. " +
		"`package-choice-required`: ask the user which package to change; pass its packageUId as target-package-uid. " +
		"On a successful non-dry-run save it also best-effort notifies active Creatio designers (Designer Presence); the save still succeeds if that notification is skipped (carried as a warning). " +
		"REMOVE RESOURCES: `remove-resources` removes named resource registrations of the page in the same checksum-guarded save (compensation of keys you added). " +
		"PAGE PARAMETERS: `page-parameters` adds parameters a business process passes to the page or reads from it; bind them as `PageParameters.<name>`. " +
		"CONFLICT DETECTION: if get-page stored a checksum baseline for the same environment and the schema changed outside this session, the save is blocked with `conflict: true` + `conflictDetails` — do NOT retry the same body; re-run get-page, re-apply your change, retry, and set force=true only after the user confirms overwriting. `conflictCheck: not-applied` on a successful save means it had no conflict protection — tell the user. Pass require-checksum=true to refuse an unchecked save instead (`checksum-missing` / `checksum-unavailable` conflicts; do not retry those unchanged). " +
		"BEFORE editing the body call get-guidance `page-modification` and follow its pre-edit checklist — it routes visibility/required/value-set and lookup-filter work to business rules (not handlers/validators), display-only transforms to converters, run-process buttons (`crt.RunBusinessProcessRequest`, resolve parameter CODEs with get-process-signature first; a `processRunType=ForTheSelectedPage` button also REQUIRES `recordIdProcessParameterName` — the parameter that receives the current record — or update-page rejects it), and localizable strings to `page-schema-resources`. " +
		SchemaValidationService.CustomCssPolicySummary + " " +
		"WEB AND MOBILE: a binding (`modelConfig.path`, `dataSourceName`, `primaryDataSourceName`) to a data source that neither the body nor the page's inherited modelConfig declares is rejected (`PageParameters` on a web page needs no declaration) — templates never declare `PDS`, so a replace write must keep the page's own model config (`dataSources`, `primaryDataSourceName`) from get-page `raw.body`; mode `append` works only on a page in diff form (get-guidance `page-modification`). " +
		"MOBILE: a viewConfigDiff insert/set must carry its component `type` INSIDE `values` — the differ builds the element from `values` alone, so a type on the operation object is discarded and the save persists an element that never renders; this is rejected. A `merge` whose `values` authors child elements on `Scaffold`'s `actions`/`leading`/`items` is also rejected — every shipped form template populates those slots, so the differ strips the property out of the merge and nothing is created even though the write succeeds; author each child with its own `insert` into a page container. clio cannot see the target (it validates against an empty base), so a bare Scaffold whose slots really are empty is refused too. The same authoring in any other slot only warns, because there the target may legitimately lack the slot and the merge then creates it. A `crt.Button` inserted into `Scaffold`/`actions` is warned about: it saves but does not appear on the mobile designer canvas — place buttons in a page container's `items` with a `layoutConfig`. See get-guidance `mobile-page-modification`. " +
		"INSERTED-FIELD CONTRACT: " + SchemaValidationService.InsertedFieldContractSummary)]
	public async Task<PageUpdateResponse> UpdatePage(
		[Description("schema-name, body (required); resources, dry-run (optional); environment-name preferred; uri/login/password fallback only. " +
			"Optional under credential passthrough — omit environment-name/uri/login/password so the header-supplied tenant is used; supplying any of them together with an active passthrough header is rejected, not silently honored.")]
		[Required] PageUpdateArgs args,
		CancellationToken cancellationToken = default) {
		if (PageToolArguments.DescribeUnknown<PageUpdateArgs>(args.ExtensionData) is { } argumentError) {
			return new PageUpdateResponse { Success = false, Error = argumentError }
				.MarkDryRunFailure(args.DryRun ?? false, args.SchemaName);
		}
		// Before anything else: the name becomes the folder .clio-pages/{schema-name}, which the baseline guard
		// probes, locks and reads BEFORE the save, and the pre-execution gates below already ask Creatio about it.
		if (PageBaselineStore.DescribeSchemaNameRefusal(args.SchemaName) is { } schemaNameRefusal) {
			return new PageUpdateResponse { Success = false, Error = schemaNameRefusal }
				.MarkDryRunFailure(args.DryRun ?? false, args.SchemaName);
		}
		// Opened at the TOP of the entry point so both gates below run inside ONE scope: the value flows
		// DOWN to awaited callees, never back UP to the caller, so a scope opened inside a nested helper
		// would cover that helper and nothing else. One call = one persisted-key cache, so the tool gate
		// and the command-level gate resolve the schema hierarchy once between them.
		using IDisposable persistedResourceKeyScope = persistedResourceKeyReader.BeginRequestScope();
		PageUpdateOptions options = BuildOptions(args);
		// Refused before the validation round trips: the command refuses the same pair, but only after the
		// pre-execution gates below have spent their requests on a call that can never save.
		if (options.RequireChecksum && options.Force) {
			return new PageUpdateResponse { Success = false, Error = PageUpdateCommand.RequireChecksumWithForceError }
				.MarkDryRunFailure(options.DryRun, args.SchemaName);
		}
		(PageUpdateResponse earlyFailure,
			IReadOnlyList<string> validationWarnings,
			IReadOnlyList<string> lintWarnings) = await TryCreatePreExecutionFailureAsync(
				options,
				args,
				cancellationToken);
		if (earlyFailure != null) {
			// In this pre-execution gate the label-resource validators are the ONLY consumer of the
			// persisted-key rescue, so its failure reason is produced on exactly the path that returns here
			// - before the warning merge
			// at the end of this method. Without this the caller sees only the validator's own
			// "resource ... is neither auto-provided nor registered" and never why the rescue was skipped.
			AppendPersistedResourceKeyWarning(earlyFailure, options);
			// These exits never reach PageUpdateCommand.TryUpdatePage, so its stamp cannot cover them. Without
			// this the tool contract's promise that a failed append dry run carries `dryRun: true` was false
			// for the most common case an agent hits - a full-config incoming body, rejected by
			// TryValidateAppendBodyForm above.
			return earlyFailure.MarkDryRunFailure(options.DryRun, options.SchemaName);
		}
		(string metaFilePath, bool refreshBaseline, string baselineWarning) =
			pageBaselineGuard.TryArm(options, args.OutputDirectory);
		PageUpdateResponse response = ExecuteWithCleanLog(options, () => {
			PageUpdateCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<PageUpdateCommand>(options);
			} catch (Exception ex) {
				return new PageUpdateResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			// Read before the save, and only reads: who saved settings for the page and, when somebody did, the page
			// as it is now, so the report can tell which saved columns this save takes off a list.
			SavedListSettingsCheck savedListSettings = options.DryRun
				? null
				: SavedListSettingsProbe.Before(_commandResolver, options, options.SchemaName);
			resolvedCommand.TryUpdatePage(options, out PageUpdateResponse inner);
			if (inner.Success && args.Verify == true)
				TryVerifyPage(args, inner);
			if (inner.Success && !options.DryRun)
				ReportSavedListSettings(options, inner, savedListSettings);
			return inner;
		// One update-page call sends one write, the save: the gates before it and the verification after a
		// successful save only read.
		}, soleWriteCall: true);
		// A save REGISTERS keys, so any cached read of this schema is now stale. One update-page call
		// makes at most one save, so nothing in THIS call reads it again - the drop keeps the rule stated
		// in one place rather than making the two write tools differ on when a cache entry survives.
		// A dry run registers nothing, and a SUCCESSFUL dry run can carry a failed read - its caption check
		// only warns (issue #1740) - so dropping the entry here would erase the reason before
		// AppendPersistedResourceKeyWarning reports it below.
		if (response.Success && !options.DryRun) {
			persistedResourceKeyReader.Invalidate(options);
			// ENG-103023: what the save wrote, so confirming it needs no get-page.
			if (!options.DryRun) {
				response.Digest = PageWriteDigest.TryBuild(options.Body,
					string.Equals(options.Mode, "append", StringComparison.OrdinalIgnoreCase), options.Validate,
					response.AppendProjection, response.NewChecksum);
			}
		}
		// The command layer marks a content-rule failure but does not word the hint - `validate` is
		// MCP-only, so the CLI-reachable command must not tell its users to re-run with a flag their
		// parser does not accept. This is the MCP side of that split.
		if (response.ContentValidationFailure)
			response = WithEscapeHatchHint(response);
		// A failed baseline refresh must never fail a save that already landed on the server, so both the
		// discovery and the refresh diagnostics travel on the response's warning channel (ENG-95262 AC-02).
		// Runs on the hinted response: the hint changes only the error wording, never Success, so it cannot
		// alter whether the refresh is due.
		string refreshWarning = (refreshBaseline || options.ConditionalBaselineApplied)
				&& response.Success && !options.DryRun
			? pageBaselineGuard.RefreshOrDrop(metaFilePath, options, response)
			: null;
		IReadOnlyList<string> mergedWarnings = MergeWarnings(
			MergeWarnings(
				MergeWarnings(validationWarnings, response.Warnings),
				lintWarnings),
			BaselineWarnings(PageBaselineGuard.ForSaveOutcome(baselineWarning, options, response.Success), refreshWarning));
		response.Warnings = mergedWarnings.Count > 0 ? mergedWarnings : null;
		AppendPersistedResourceKeyWarning(response, options);
		// Idempotent for anything TryUpdatePage already stamped; this catches the ResolveCommand failure
		// envelope, which is built here and never passes through the command.
		return response.MarkDryRunFailure(options.DryRun, options.SchemaName);
	}

	// APD-21135: a list column change leaves every owner with a saved layout of that list on the old columns, or
	// broken. The check only reads: it adds saved-list-settings only when it names somebody, and a check that could
	// not run is a warning, never a failed save.
	private void ReportSavedListSettings(PageUpdateOptions options, PageUpdateResponse response,
		SavedListSettingsCheck before) {
		SavedListSettingsOutcome outcome = SavedListSettingsProbe.After(before, _commandResolver, options,
			options.SchemaName);
		response.SavedListSettings = outcome.Report;
		response.Warnings = outcome.AddWarningTo(response.Warnings);
	}

	// Puts a failed persisted-key read on the response's warning channel. A failed read only leaves the
	// stricter verdict standing, so it is never an error - but it must be visible, because the log
	// channel it is also written to does not reach an MCP caller of this typed-response tool. The reason
	// is read back from the scope, so it surfaces whichever gate performed the read.
	private void AppendPersistedResourceKeyWarning(PageUpdateResponse response, PageUpdateOptions options) {
		string failure = persistedResourceKeyReader.GetFailureWarning(options);
		if (response is null || string.IsNullOrWhiteSpace(failure)) {
			return;
		}
		List<string> warnings = response.Warnings?.ToList() ?? [];
		warnings.Add(failure);
		response.Warnings = warnings;
	}

	private async Task<(PageUpdateResponse Failure,
		IReadOnlyList<string> ValidationWarnings,
		IReadOnlyList<string> LintWarnings)> TryCreatePreExecutionFailureAsync(
			PageUpdateOptions options,
			PageUpdateArgs args,
			CancellationToken cancellationToken) {
		(bool bodyLoaded, string bodyLoadError) = PageUpdateBodyLoader.TryLoadBodyFromFile(options);
		if (!bodyLoaded)
			return (new PageUpdateResponse { Success = false, Error = bodyLoadError }, null, null);
		if (string.IsNullOrWhiteSpace(options.Body)) {
			return (new PageUpdateResponse {
				Success = false,
				Error = "Either 'body' or 'body-file' must provide page body content."
			}, null, null);
		}
		PageUpdateResponse appendFormFailure = TryValidateAppendBodyForm(options);
		if (appendFormFailure != null) {
			return (appendFormFailure, null, null);
		}
		PageUpdateResponse syntaxFailure = TryValidateBodySyntax(options, out Script parsedAst);
		if (syntaxFailure != null) {
			return (ResolveSyntaxFailure(options, syntaxFailure, args.Validate ?? true), null, null);
		}
		// Both guards off is allowed but never silent - the caller sees in the response that this save ran
		// with neither the content chain nor the baseline/conflict guard.
		IReadOnlyList<string> validationWarnings =
			args.Validate == false && args.Force == true ? [ForceValidateAdvisory] : null;
		// The lint reuses the version the validation resolves; it never probes on its own, so with validation off
		// the version is unknown and undocumented-platform-api is skipped rather than delaying the save.
		string? requestedVersion = null;
		if (options.Validate) {
			requestedVersion = await ResolvePlatformVersionAsync(options, cancellationToken).ConfigureAwait(false);
			(PageUpdateResponse validationFailure, IReadOnlyList<string> bodyValidationWarnings) = ValidateBody(options, requestedVersion);
			if (validationFailure != null)
				return (WithEscapeHatchHint(validationFailure), null, null);
			(PageUpdateResponse runProcessFailure, IReadOnlyList<string> runProcessWarnings) =
				ValidateRunProcessButtons(options);
			if (runProcessFailure != null)
				return (WithEscapeHatchHint(runProcessFailure), null, null);
			validationWarnings = MergeWarnings(
				validationWarnings, MergeWarnings(bodyValidationWarnings, runProcessWarnings));
		}
		PageLintOptions lintOptions = await SaveLintOptions
			.ForTargetAsync(documentedRequests, requestedVersion, cancellationToken).ConfigureAwait(false);
		(PageUpdateResponse lintFailure, IReadOnlyList<string> lintWarnings) = RunAstLintPass(parsedAst, lintOptions);
		if (lintFailure != null)
			return (lintFailure, null, null);
		return (null, validationWarnings, lintWarnings);
	}

	// Up-front (offline, no server round-trip) guard for append mode. `append` requires the incoming
	// body to be in diff form; a full-config body (web: SCHEMA_VIEW_MODEL_CONFIG / SCHEMA_MODEL_CONFIG,
	// mobile: viewModelConfig / modelConfig) cannot be merged. The merger already refuses such a CURRENT
	// server body after fetching it, but detecting the same shape in the INCOMING body here prevents a
	// wasted fetch+merge attempt and surfaces the precise corrective hint before execution (ENG-93090).
	// Replace mode is unaffected — a full-config body is a legitimate verbatim replacement.
	private static PageUpdateResponse TryValidateAppendBodyForm(PageUpdateOptions options) {
		if (!string.Equals(options.Mode, "append", StringComparison.OrdinalIgnoreCase)) {
			return null;
		}
		if (!PageBodyMerger.UsesUnsupportedFullConfigForm(options.Body, out string message)) {
			return null;
		}
		// `message` (the shared PageBodyMerger constant) already states both corrective actions
		// ("Use 'replace' mode, or convert the body to the diff form ... before append."). Add ONLY
		// what it lacks — the docs pointer — instead of re-stating those actions (ENG-93090 RC-3).
		return new PageUpdateResponse {
			Success = false,
			Error = AppendFullConfigRejectionPrefix + message + AppendFullConfigDocsPointer
		};
	}

	private static PageUpdateResponse TryValidateBodySyntax(PageUpdateOptions options, out Script parsedAst) {
		// Deterministic JavaScript syntax check (ENG-89796). Mobile bodies are
		// JSON and are handled by their own validator below; for web bodies we
		// parse the body with Acornima BEFORE invoking the regex-based content
		// validators. A syntax error means the page would not load in the
		// browser — failing fast surfaces the precise {line, column, message}
		// to the operator without persisting a broken body. The parsed AST is
		// then fed into PageBodyAstLinter further down (AFTER the regex
		// validators ran) so the established regex error messages still win
		// on overlapping detections; lint findings only ADD detections.
		parsedAst = null;
		if (PageSchemaTypeExtensions.FromBody(options.Body) == PageSchemaType.Mobile)
			return null;
		PageBodySyntaxValidationResult syntaxResult =
			PageBodySyntaxValidator.ValidateAndParse(options.Body, out parsedAst);
		if (syntaxResult.IsValid)
			return null;
		return new PageUpdateResponse {
			Success = false,
			Error = PageBodySyntaxValidator.FormatError(syntaxResult)
		};
	}

	// A whole-body JavaScript syntax error is frequently a SIDE EFFECT of a more specific,
	// offline-detectable problem the operator can actually act on: a malformed `resources` /
	// `optional-properties` argument payload, a run-process button missing its required
	// `processName`, a broken JSON SCHEMA_* marker / wrong-shaped converter-validator-handler, or
	// simply an unregistered environment name. The generic "JavaScript syntax error at line X,
	// column Y" message names none of those. Prefer the specific, actionable error when one of the
	// OFFLINE validators pinpoints it — preserving the ENG-89796 fail-fast-on-pure-syntax wording
	// when nothing more specific is found (clean payloads + a genuine JS-only typo).
	//
	// ENG-92049 constraint (honored here): only OFFLINE validators run on this path. No HTTP
	// signature resolution (ValidateRunProcessButtons resolves process signatures over the wire and
	// deliberately stays on the success path); the run-process STRUCTURAL check below is a pure
	// regex over the body. ValidateBody is called with offlineOnly:true for the same reason, which
	// withholds the persisted-resource-key rescue and its GetSchema round-trip (issue #1320). The environment check resolves the command, which is offline up to the
	// EnvironmentResolutionException throw (the unknown-environment / missing-settings guard runs
	// before any network call); the resolved command is discarded, so a body that cannot parse
	// triggers no Creatio I/O even in dry-run.
	internal PageUpdateResponse ResolveSyntaxFailure(PageUpdateOptions options, PageUpdateResponse syntaxFailure, bool validate = true) {
		if (!validate) {
			return syntaxFailure;
		}
		// 1. Argument-payload validation — pure offline, independent of body parsing or markers.
		string argumentError = PageUpdateCommand.ValidateArgumentPayloads(options.Resources, options.OptionalProperties,
			options.PageParameters);
		if (argumentError != null) {
			return new PageUpdateResponse { Success = false, Error = argumentError };
		}
		// 2. Run-process STRUCTURAL check (processName / processRunType required) — pure offline
		//    regex. Runs regardless of marker integrity so a run-process button that omits
		//    processName is surfaced even when the body is otherwise not a recognizable page.
		SchemaValidationResult runProcessStructure =
			SchemaValidationService.ValidateRunProcessButtonStructure(options.Body);
		if (!runProcessStructure.IsValid) {
			return WithEscapeHatchHint(new PageUpdateResponse {
				Success = false,
				Error = ValidationFailedPrefix + string.Join("; ", runProcessStructure.Errors)
			});
		}
		// 3. Offline content chain — only when the body is still a recognizable page (markers present
		//    and paired). If marker integrity fails the body is not a usable page and the generic JS
		//    syntax error is the more honest signal (ENG-89796).
		if (SchemaValidationService.ValidateMarkerIntegrity(options.Body).IsValid) {
			// Offline syntax-failure path: chart validation is version-scoped, but no environment
			// probe runs here, so validate against the 'latest' superset (requestedVersion: null).
			(PageUpdateResponse contentFailure, _) = ValidateBody(options, requestedVersion: null, offlineOnly: true);
			if (contentFailure != null) {
				return contentFailure;
			}
		}
		// 4. Environment resolution — offline up to the unknown-environment guard. Surface a missing
		//    environment over the generic syntax error so the operator fixes the right thing first.
		PageUpdateResponse environmentFailure = TryResolveEnvironmentFailure(options);
		if (environmentFailure != null) {
			return environmentFailure;
		}
		// 5. Genuine JS-only syntax error — nothing more specific was found.
		return syntaxFailure;
	}

	// Attempts to resolve the update-page command purely to detect an unknown-environment /
	// broken-settings argument error WITHOUT making any network call (the resolver's environment
	// guard throws before any HTTP). Returns a structured failure on EnvironmentResolutionException,
	// or null when the environment resolves (or no resolver / environment was supplied). Any other
	// exception is swallowed so this offline probe never masks the original syntax error.
	private PageUpdateResponse TryResolveEnvironmentFailure(PageUpdateOptions options) {
		bool hasEnvironment = !string.IsNullOrWhiteSpace(options.Environment)
			|| !string.IsNullOrWhiteSpace(options.Uri);
		if (!hasEnvironment) {
			return null;
		}
		try {
			ResolveCommand<PageUpdateCommand>(options);
			return null;
		} catch (EnvironmentResolutionException ex) {
			return new PageUpdateResponse { Success = false, Error = ex.Message };
		} catch (Exception) {
			// A DI/bootstrap failure here is unexpected; do not let it mask the syntax error the
			// caller actually needs to fix. Fall back to the generic syntax message.
			return null;
		}
	}

	// AST lint pass runs on the success path of the regex validators so the
	// regex messages — which existing tests and operator habits depend on —
	// remain authoritative for overlapping detections. Lint findings cover
	// only what the regex layer does not. The returned Failure value is
	// non-null when at least one Error-severity finding triggered; the
	// returned Warnings list carries any Warning-severity findings on the
	// success path.
	private static (PageUpdateResponse Failure, IReadOnlyList<string> Warnings) RunAstLintPass(Script parsedAst,
		PageLintOptions lintOptions) {
		if (parsedAst is null) {
			return (null, Array.Empty<string>());
		}
		IReadOnlyList<PageBodyLintFinding> findings = PageBodyAstLinter.Lint(parsedAst, lintOptions);
		IReadOnlyList<PageBodyLintFinding> errors =
			findings.Where(f => f.Severity == LintSeverity.Error).ToArray();
		if (errors.Count > 0) {
			return (new PageUpdateResponse {
				Success = false,
				Error = PageBodyAstLinter.FormatErrors(errors)
			}, Array.Empty<string>());
		}
		string[] warnings = findings
			.Where(f => f.Severity == LintSeverity.Warning)
			.Select(PageBodyAstLinter.FormatFinding)
			.ToArray();
		return (null, warnings);
	}

	// Collects the non-empty baseline diagnostics (discovery + post-save refresh) into the shape the
	// warning merge expects. They are warnings and not errors on purpose: the Creatio save has already
	// succeeded by the time either can fail, so failing the response would misreport a landed write.
	private static IReadOnlyList<string> BaselineWarnings(string discoveryWarning, string refreshWarning) {
		List<string> warnings = [];
		if (!string.IsNullOrWhiteSpace(discoveryWarning)) {
			warnings.Add(discoveryWarning);
		}
		if (!string.IsNullOrWhiteSpace(refreshWarning)) {
			warnings.Add(refreshWarning);
		}
		return warnings;
	}

	private static IReadOnlyList<string> MergeWarnings(IReadOnlyList<string> first, IReadOnlyList<string> second) {
		var combined = new List<string>();
		if (first != null) {
			combined.AddRange(first);
		}
		if (second != null) {
			combined.AddRange(second);
		}
		return combined;
	}

	/// <summary>
	/// Resolves the target environment's platform version so the chart-widget and mobile validation catalogs are
	/// scoped to the component set the environment actually ships (mirroring <c>get-component-info</c>'s
	/// resolution). Fail-soft on any resolution failure or absent resolver dependencies: <see langword="null"/>
	/// maps to the safe <c>latest</c> catalog, so version resolution never blocks a save.
	/// </summary>
	private async Task<string?> ResolvePlatformVersionAsync(PageUpdateOptions options, CancellationToken cancellationToken) {
		if (resolverFactory is null || settingsRepository is null) {
			return null;
		}
		try {
			EnvironmentSettings settings = _commandResolver.Resolve<EnvironmentSettings>(new EnvironmentOptions {
				Environment = options.Environment,
				Uri = options.Uri,
				Login = options.Login,
				Password = options.Password
			});
			if (settings is null) {
				return null;
			}
			using IOwnedPlatformVersionResolver resolver = resolverFactory.CreateOwned(settings);
			PlatformVersionResolution resolution = await resolver.ResolveAsync(cancellationToken).ConfigureAwait(false);
			return resolution?.ResolvedVersion;
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception) {
			// Fail-soft: a bad/unreachable environment must not break a save; the catalog stays on 'latest'.
			return null;
		}
	}

	/// <summary>
	/// Runs the client-side body validation that gates the save. Exposed as an internal seam (same pattern as
	/// <see cref="ValidateRunProcessButtons"/>) so a test can prove a blocking validation error really aborts the
	/// write instead of only proving the validator returns an error.
	/// </summary>
	internal (PageUpdateResponse Failure, IReadOnlyList<string> Warnings) ValidateBody(
		PageUpdateOptions options, string? requestedVersion, bool offlineOnly = false) {
		if (PageSchemaTypeExtensions.FromBody(options.Body) == PageSchemaType.Mobile) {
			// Mobile body validation requires async catalogs (CDN+cache) AND the
			// parsed-resources lookup master added in ENG-89649. PageUpdateTool runs
			// under the McpToolExecutionLock; the MCP server has no SynchronizationContext,
			// so a sync-over-async wait is deadlock-free here. Refactoring the full
			// PageUpdate → ValidateBody chain to async is out of scope for this PR.
			SchemaValidationService.TryParseResources(options.Resources,
				out Dictionary<string, string>? mobileResources, out _);
			// The write mode decides the validation base: replace (default) validates against the base WITHOUT the
			// page's own body (it gets overwritten); append validates against the full merged config (the own body
			// survives the merge). update-page has a logger, so a degraded base resolution leaves a diagnostic trail.
			PageMergedConfigContext baseContext = CreateBaseContext(options);
			PageSyncValidationResult mobileResult = MobilePageValidation
				.RunAsync(options.Body,
					new MobileValidationCatalogs(mobileComponentCatalog, webComponentCatalog, requestedVersion),
					dataSourceValidator, mobileResources,
					resolveTemplateBase: () => PageMergedConfigResolver.ResolveMergedConfig(baseContext))
				.GetAwaiter().GetResult();
			if (!mobileResult.ContentOk) {
				return (new PageUpdateResponse {
					Success = false,
					Error = ValidationFailedPrefix + string.Join("; ", mobileResult.Errors ?? [])
				}, null);
			}
			// The web path runs this inside ValidateWebPageBody; mobile validation does not, so run the
			// run-process structural check (processName required) here too — the signature code check runs
			// afterwards in ValidateRunProcessButtons for both surfaces.
			SchemaValidationResult mobileRunProcess =
				SchemaValidationService.ValidateRunProcessButtonStructure(options.Body);
			if (!mobileRunProcess.IsValid) {
				return (new PageUpdateResponse {
					Success = false,
					Error = ValidationFailedPrefix + string.Join("; ", mobileRunProcess.Errors)
				}, null);
			}
			return (null, mobileResult.Warnings);
		}
		// Field-binding validators suppress label-resource errors for keys supplied via the
		// `resources` parameter, so this pre-resolution gate must see them too — otherwise a page
		// whose label is provided in `resources` is falsely rejected here, before the
		// resource-aware post-resolution validation runs (matches PageUpdateOptions / PageSyncTool / PageValidateTool).
		SchemaValidationService.TryParseResources(options.Resources, out Dictionary<string, string>? explicitResources, out _);
		// offlineOnly is the ResolveSyntaxFailure path: it promises no Creatio I/O for a body that cannot
		// even parse, so the persisted-resource-key rescue (a hierarchy resolution plus GetSchema) must not
		// be offered there. Dropping it only makes that path stricter, and it is already reporting a failure.
		(string bodyError, IReadOnlyList<string> webWarnings) = ValidateWebPageBody(
			options.Body, explicitResources,
			offlineOnly ? null : () => TryGetPersistedResourceKeys(options));
		if (bodyError != null) {
			return (new PageUpdateResponse { Success = false, Error = bodyError }, null);
		}
		// Registry-driven chart-widget validation needs the async, version-scoped component catalog.
		// Sync-over-async is deadlock-free here under the McpToolExecutionLock (no SynchronizationContext),
		// the same pattern the mobile branch above uses. Fail-open inside when the registry is unavailable.
		// requestedVersion scopes the catalog to the target environment's resolved platform version
		// (probed the same way get-component-info resolves it); null validates against 'latest' (fail-soft).
		SchemaValidationResult chartResult = ChartWidgetValidation
			.ValidateAsync(options.Body, webComponentCatalog, requestedVersion, CancellationToken.None)
			.GetAwaiter().GetResult();
		if (!chartResult.IsValid) {
			return (new PageUpdateResponse {
				Success = false,
				Error = "Validation failed: " + string.Join("; ", chartResult.Errors)
			}, null);
		}
		if (offlineOnly) {
			return (null, webWarnings);
		}
		// Replace mode validates against the base without the page's own body (the write overwrites it); append
		// against the full merged config. The read happens only when the body does not settle every binding itself.
		SchemaValidationResult dataSourceResult = dataSourceValidator.Validate(options.Body,
			() => PageMergedConfigResolver.ResolveMergedConfig(CreateBaseContext(options)).ModelConfigJson);
		if (!dataSourceResult.IsValid) {
			return (new PageUpdateResponse {
				Success = false,
				Error = ValidationFailedPrefix + string.Join("; ", dataSourceResult.Errors)
			}, null);
		}
		return (null, [.. webWarnings ?? [], .. dataSourceResult.Warnings]);
	}

	private PageMergedConfigContext CreateBaseContext(PageUpdateOptions options) =>
		new(_commandResolver, options.SchemaName, options.Environment, options.Uri, options.Login, options.Password,
			Mode: options.Mode, Logger: _logger);

	/// <summary>
	/// Maps the MCP tool arguments onto the command options. Internal so the argument-to-option mapping
	/// (notably the caller-supplied conflict <c>checksum</c>) can be asserted directly by unit tests.
	/// </summary>
	internal static PageUpdateOptions BuildOptions(PageUpdateArgs args) =>
		new() {
			SchemaName = args.SchemaName,
			Body = args.Body,
			BodyFile = args.BodyFile,
			DryRun = args.DryRun ?? false,
			Resources = args.Resources,
			OptionalProperties = args.OptionalProperties,
			Mode = args.Mode,
			Validate = args.Validate ?? true,
			TargetPackageUId = args.TargetPackageUId,
			TargetSchemaUId = args.TargetSchemaUId,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password,
			Force = args.Force ?? false,
			// Trimmed: the arming predicate in PageBaselineGuard is whitespace-tolerant
			// (!string.IsNullOrWhiteSpace) while the comparison is a strict Ordinal one, so a padded
			// "  4f3374af  " would arm the check and then fail it, reporting a checksum-mismatch that
			// did not happen. Empty and whitespace-only stay equivalent to "not supplied".
			ExpectedChecksum = args.Checksum?.Trim(),
			RequireChecksum = args.RequireChecksum ?? false,
			// Passed verbatim: a blank value must reach PageReplacingParentRules.ValidateArguments and be refused, never
			// collapse into "not supplied" and turn the guarded create into an unguarded one.
			ParentSchemaUId = args.ParentSchemaUId,
			ParentPackageName = args.ParentPackageName,
			ParentChecksum = args.ParentChecksum,
			RemoveResources = args.RemoveResources,
			PageParameters = args.PageParameters,
			WorkspacePath = args.WorkspacePath,
			ConfirmCustomComponents = args.ConfirmCustomComponents,
			NotifyDesignerPresence = true,
			EnforcePackageChoice = true
		};

	/// <summary>
	/// Validates that every <c>crt.RunBusinessProcessRequest</c> button in the body references real
	/// process parameter CODES, by resolving the live process signature. A code that does
	/// not exist on the process is rejected here because the platform silently drops such values.
	/// When the environment cannot resolve the signature the call is downgraded to a warning rather
	/// than blocking the write.
	/// </summary>
	// internal (not private) so the run-process orchestration — environment gating, signature
	// caching, hard-fail vs. warning routing, and warning aggregation — is unit-testable without
	// driving the full UpdatePage body-validation pipeline. See PageUpdateToolRunProcessTests.
	// TODO ENG-93449: this run-process-specific gate is the plug-in point for the planned generic
	// request-parameter validation driven by the request registry (get-request-info catalog): a
	// generic reader extracts every clicked.request config from the body and validates its params
	// against the cataloged contract (missing required = error, unknown key = warning, fail-open
	// when the registry is unavailable). Until that lands, this method and its
	// RunProcessButtonConfigReader / RunProcessButtonSignatureValidator pair stay as-is — they are
	// the shipped regression baseline the generic mechanism must reproduce.
	internal (PageUpdateResponse Failure, IReadOnlyList<string> Warnings) ValidateRunProcessButtons(
		PageUpdateOptions options) {
		IReadOnlyList<RunProcessButtonConfig> configs = RunProcessButtonConfigReader.Read(options.Body);
		if (configs.Count == 0) {
			return (null, null);
		}
		bool hasEnvironment = !string.IsNullOrWhiteSpace(options.Environment)
			|| !string.IsNullOrWhiteSpace(options.Uri);
		if (!hasEnvironment) {
			return (null, [
				"Run-process button parameter codes were not validated because no environment was provided. "
				+ "Pass environment-name so update-page can verify codes against the process signature."
			]);
		}
		// Resolve signatures WITHOUT holding the global MCP execution lock — the generator makes a
		// retrying HTTP call (up to 3x10s) and must not block the single-lane MCP control plane.
		// The generator writes log warnings to the shared logger; drain them afterwards under the
		// lock (no network inside) so they do not leak into the next tool response.
		(PageUpdateResponse Failure, IReadOnlyList<string> Warnings) result =
			ValidateRunProcessButtonsAgainstSignatures(options, configs);
		return ExecuteWithCleanLog(options, () => result);
	}

	internal (PageUpdateResponse Failure, IReadOnlyList<string> Warnings) ValidateRunProcessButtonsAgainstSignatures(
		PageUpdateOptions options, IReadOnlyList<RunProcessButtonConfig> configs) {
		var warnings = new List<string>();
		var signatures = new Dictionary<string, GetProcessSignatureResponse>(StringComparer.OrdinalIgnoreCase);
		foreach (RunProcessButtonConfig config in configs) {
			(PageUpdateResponse failure, IReadOnlyList<string> buttonWarnings) =
				EvaluateButtonSignature(options, config, signatures);
			if (failure != null) {
				return (failure, null);
			}
			warnings.AddRange(buttonWarnings);
		}
		return (null, warnings.Count > 0 ? warnings : null);
	}

	private (PageUpdateResponse Failure, IReadOnlyList<string> Warnings) EvaluateButtonSignature(
		PageUpdateOptions options, RunProcessButtonConfig config,
		IDictionary<string, GetProcessSignatureResponse> signatures) {
		if (string.IsNullOrWhiteSpace(config.ProcessName)) {
			return (null, []); // structural validation already reported the missing processName
		}
		if (!TryGetCachedSignature(options, config.ProcessName, signatures,
				out GetProcessSignatureResponse signature, out string resolveWarning)) {
			return (null, resolveWarning is null ? [] : [resolveWarning]);
		}
		if (!signature.Success) {
			if (signature.ProcessResolutionFailed) {
				return (ProcessNotResolvedFailure(config, signature), null);
			}
			// Transient/transport failure — do not block the write on a backend hiccup.
			return (null, [TransientValidationWarning(config, signature)]);
		}
		RunProcessButtonSignatureValidator.Result validation =
			RunProcessButtonSignatureValidator.Validate(config, signature.Parameters);
		if (validation.Error != null) {
			return (new PageUpdateResponse { Success = false, Error = validation.Error }, null);
		}
		return (null, validation.Warnings);
	}

	private bool TryGetCachedSignature(PageUpdateOptions options, string processName,
		IDictionary<string, GetProcessSignatureResponse> signatures,
		out GetProcessSignatureResponse signature, out string warning) {
		warning = null;
		if (signatures.TryGetValue(processName, out signature)) {
			return signature is not null;
		}
		if (!TryResolveSignature(options, processName, out signature, out warning)) {
			return false;
		}
		signatures[processName] = signature;
		return signature is not null;
	}

	private static PageUpdateResponse ProcessNotResolvedFailure(
		RunProcessButtonConfig config, GetProcessSignatureResponse signature) =>
		new() {
			Success = false,
			Error = $"Run-process button references process '{config.ProcessName}' which could not be "
				+ $"uniquely resolved on the environment: {signature.Error} "
				+ "Resolve it with get-process-signature and use the returned processCode."
		};

	private static string TransientValidationWarning(
		RunProcessButtonConfig config, GetProcessSignatureResponse signature) =>
		$"Run-process button parameter codes for process '{config.ProcessName}' were not validated: "
		+ signature.Error;

	private bool TryResolveSignature(PageUpdateOptions options, string processName,
		out GetProcessSignatureResponse signature, out string warning) {
		signature = null;
		warning = null;
		GetProcessSignatureOptions signatureOptions = new() {
			ProcessName = processName,
			Environment = options.Environment,
			Uri = options.Uri,
			Login = options.Login,
			Password = options.Password
		};
		GetProcessSignatureCommand signatureCommand;
		try {
			signatureCommand = _commandResolver.Resolve<GetProcessSignatureCommand>(signatureOptions);
		} catch (Exception ex) {
			warning = SensitiveErrorTextRedactor.Redact($"Run-process button parameter codes for process '{processName}' were not validated: {ex.Message}");
			return false;
		}
		try {
			signatureCommand.TryGetSignature(signatureOptions, out signature);
			return true;
		} catch (Exception ex) {
			warning = SensitiveErrorTextRedactor.Redact($"Run-process button parameter codes for process '{processName}' were not validated: {ex.Message}");
			return false;
		}
	}

	/// <summary>
	/// Reads the resource keys already stored on the target schema, resolving the command lazily.
	/// Used only when a label-resource validator has already failed, so the extra round-trips are never
	/// paid by a body that validates cleanly, and never more than once per target for this call's
	/// sequential gates. Shared with <c>sync-pages</c> through <see cref="McpPersistedResourceKeyGate"/>.
	/// </summary>
	private IReadOnlySet<string> TryGetPersistedResourceKeys(PageUpdateOptions options) =>
		McpPersistedResourceKeyGate.ReadKeys(
			persistedResourceKeyReader, _logger, options, () => ResolveCommand<PageUpdateCommand>(options));

	private static (string Error, IReadOnlyList<string> Warnings) ValidateWebPageBody(
		string body,
		IReadOnlyDictionary<string, string>? explicitResources = null,
		Func<IReadOnlySet<string>> persistedResourceKeysProvider = null) {
		var errors = new List<string>();
		Collect(SchemaValidationService.ValidateMarkerContent(body), errors);
		Collect(SchemaValidationService.ValidateLocalizableTextLiterals(body), errors);
		Collect(SchemaValidationService.ValidateValidatorParamResourceBindings(body), errors);
		Collect(SchemaValidationService.ValidateValidatorControlBindings(body), errors);
		Collect(SchemaValidationService.ValidateValidatorBindingPlacement(body), errors);
		Collect(SchemaValidationService.ValidateValidatorBindingShape(body), errors);
		Collect(SchemaValidationService.ValidateStandardValidatorUsage(body), errors);
		Collect(SchemaValidationService.ValidateCustomValidatorParamCompleteness(body), errors);
		Collect(SchemaValidationService.ValidateCustomValidatorFactoryShape(body), errors);
		Collect(SchemaValidationService.ValidateConverterDeclarations(body), errors);
		Collect(SchemaValidationService.ValidateConverterFunctionShape(body), errors);
		Collect(SchemaValidationService.ValidateHandlerStructure(body), errors);
		Collect(SchemaValidationService.ValidateRunProcessButtonStructure(body), errors);
		Collect(SchemaValidationService.ValidateValidatorDeclarations(body), errors);
		(SchemaValidationResult standardFieldResult, SchemaValidationResult insertedFieldResult) =
			SchemaValidationService.ValidateFieldLabelResources(
				body, explicitResources, persistedResourceKeysProvider);
		CollectWithPrefix(standardFieldResult, "invalid form field bindings", errors);
		CollectWithPrefix(insertedFieldResult, "invalid form field bindings", errors);
		var warnings = new List<string>();
		warnings.AddRange(SchemaValidationService.ValidateSchemaDepsCompleteness(body).Warnings);
		warnings.AddRange(SchemaValidationService.ValidateContextAccessAwait(body).Warnings);
		warnings.AddRange(SchemaValidationService.ValidateGridSelectionWriteBack(body).Warnings);
		string error = errors.Count > 0 ? ValidationFailedPrefix + string.Join("; ", errors) : null;
		return (error, warnings.Count > 0 ? warnings : null);
	}

	private static void Collect(SchemaValidationResult result, List<string> errors) {
		if (!result.IsValid) errors.AddRange(result.Errors);
	}

	private static void CollectWithPrefix(SchemaValidationResult result, string prefix, List<string> errors) {
		if (result.IsValid) return;
		foreach (string err in result.Errors)
			errors.Add(prefix + ": " + err);
	}

	private void TryVerifyPage(PageUpdateArgs args, PageUpdateResponse response) {
		try {
			PageGetOptions getOptions = new() {
				SchemaName = args.SchemaName,
				Environment = args.EnvironmentName,
				Uri = args.Uri,
				Login = args.Login,
				Password = args.Password
			};
			PageGetCommand getCommand = _commandResolver.Resolve<PageGetCommand>(getOptions);
			if (getCommand.TryGetPage(getOptions, out PageGetResponse getResponse) && getResponse.Success) {
				response.Page = getResponse.Page.ForResponse(args.IncludeOperations);
				// GH-1752: a read-back that had to skip an operation the platform rejects is not a clean page.
				if (getResponse.Warnings is { Count: > 0 }) {
					response.Warnings = (response.Warnings ?? []).Concat(getResponse.Warnings).ToList();
				}
			}
		} catch {
			// verify is best-effort; failure does not fail the update
		}
	}

}

public sealed record PageUpdateArgs(
	[property: JsonPropertyName("schema-name")]
	[property: Description("Freedom UI page schema name, e.g. 'UsrMyApp_FormPage'")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("body")]
	[property: Description("Full JavaScript page body with markers, passed as a RAW STRING (not a JSON object/dict) — the schema source text with its /**MARKER*/ pairs. Pass either `body` (inline string) or `body-file` (path); one is required. WARNING: re-sending the full inherited body from `get-page.files.bodyFile` back verbatim is wrong in BOTH modes, and the two modes fail differently. In `append` a full-config body is rejected UP-FRONT, offline, and the rejection points at replace mode; that mode requires the diff form (SCHEMA_VIEW_MODEL_CONFIG_DIFF / SCHEMA_MODEL_CONFIG_DIFF) and only the new viewConfigDiff/handlers operations plus the required marker envelope. In `replace` the body REACHES THE SERVER and can fail there with 'Object vs Array' when it re-applies merges already inherited from the parent hierarchy — this is the mode the server error actually fires in.")]
	string? Body = null,

	[property: JsonPropertyName("resources")]
	[property: Description(McpToolDescriptions.PageResources + McpToolDescriptions.PageResourcesAdditive)]
	string? Resources = null,

	[property: JsonPropertyName("dry-run")]
	[property: Description("If true, validate without saving. Default: false. With mode=append this resolves the current body and runs the real merge, returning `appendProjection` (what the write would change) and applying the body warnings to the merged body rather than to your fragment; an append the save could not merge fails here too, with dryRun: true.")]
	bool? DryRun = null,

	[property: JsonPropertyName("optional-properties")]
	[property: Description("JSON array of {key, value} objects to merge into schema optionalProperties, e.g. '[{\"key\":\"entitySchemaName\",\"value\":\"UsrMyEntity\"}]'")]
	string? OptionalProperties = null,
	[property: JsonPropertyName("verify")]
	[property: Description("If true, read the page back after saving and return its metadata. Best-effort — verify failure does not fail the update. Default: false")]
	bool? Verify = null,
	[property: JsonPropertyName("body-file")]
	[property: Description("Absolute path to a file containing the page body. Used when `body` is empty. Enables passing large bodies without inline JSON escaping.")]
	string? BodyFile = null,
	[property: JsonPropertyName("mode")]
	[property: Description("Write mode. 'replace' (default) saves the body verbatim. 'append' merges the incoming body fragment with the schema's current body on the server — viewConfigDiff entries are replaced only when BOTH `operation` and `name` match — and, for a `remove` or a `set`, whether it targets `properties` — with incoming winning in place. Every existing operation the fragment does not collide with is preserved, including a second operation on the same component. The one exception: a FURTHER existing entry of an identity the fragment already superseded is dropped rather than re-applied after the replacement. Handlers dedupe by `request`: an incoming handler replaces the current one with the same `request` in place, and a handler for a new `request` is appended. A fragment that is not a valid JavaScript array is appended unchanged at the end. SCHEMA_CONVERTERS and SCHEMA_VALIDATORS entries merge by type key and incoming wins, and the final merged web body is rejected when a custom validator reference has no matching SCHEMA_VALIDATORS declaration. SCHEMA_DEPS and SCHEMA_ARGS merge as a union by module name: a module the page does not import is added with its matching argument, and the append is rejected when one module gets two aliases, one alias names two modules, or the imports cannot be read. Use 'append' when adding a component without clobbering existing customizations. Append requires the diff form; a full-config body (SCHEMA_VIEW_MODEL_CONFIG / SCHEMA_MODEL_CONFIG, or mobile viewModelConfig / modelConfig) is rejected up-front — use 'replace' for those. Separately, at APPLY time (not append-specific — a 'replace' body produces it too): the differ applies whole operation GROUPS in a fixed order (merges, then removes/inserts/moves, `set` last), never in viewConfigDiff array order, so a `merge`, `move`, or element `remove` beside an `insert` for one `name` — or a `move` whose name the same body also element-removes — resolves against a base without that component and is silently dropped. The same holds for any two operations whose groups run in sequence for one name: a `merge` beside an element `remove` or a `set`, and a property `remove` beside an element `remove` or beside a `set`. The response carries an advisory `warnings` entry naming the component; fold the transform's values into the `insert`, or use `set`.")]
	string? Mode = null,
	[property: JsonPropertyName("target-package-uid")]
	[property: Description("Explicit target package UId for the replacing schema. Overrides automatic design-package resolution. Required when get-page `page.packageChoice.required` is true: the packageUId the user chose (the default target's keeps it). Also needed when multiple apps replace the same platform page and automatic resolution would land the edit in the wrong app's design package.")]
	string? TargetPackageUId = null,
	[property: JsonPropertyName("target-schema-uid")]
	[property: Description("Explicit schema UId to save into directly. Bypasses hierarchy resolution entirely. Use when you already know the exact replacing schema you want to modify (obtained via list-pages filter by name) and want to skip the design-package inference.")]
	string? TargetSchemaUId = null,
	[property: JsonPropertyName("force")]
	[property: Description("Skip the external-modification (checksum) conflict check and deliberately overwrite out-of-band changes. Set true ONLY after the user explicitly confirms overwriting changes made outside this session. Default: false")]
	bool? Force = null,
	[property: JsonPropertyName("output-directory")]
	[property: Description("Optional. Directory that anchors the .clio-pages baseline lookup — pass the same value that was passed to get-page when it differs from the auto-detected workspace root. Used only for conflict-baseline discovery; does not change where the page is saved.")]
	string? OutputDirectory = null,
	[property: JsonPropertyName("checksum")]
	[property: Description("Optional. The `editable.checksum` from the get-page this edit is based on. It becomes the authoritative conflict baseline; pass it on every save that follows a get-page. Re-sending a conflict response's `actualChecksum` here is NOT a resolution - it is equivalent to force=true and needs the same explicit user confirmation.")]
	string? Checksum = null,
	[property: JsonPropertyName("require-checksum")]
	[property: Description("Optional, default false. Make the conflict check mandatory: a save with no checksum baseline (no `checksum` and no applicable .clio-pages baseline) or a schema whose server checksum is blank is refused with `conflict: true` (`conflictDetails.reason` `checksum-missing` / `checksum-unavailable`) instead of saving with `conflictCheck: not-applied`, and the checksum is read again immediately before the save request. NOT atomic: Creatio's designer save takes no precondition, so an edit landing in the last round trip before the save is still overwritten. A successful save reports the guarantee it got in `conflictGuarantee` (`recheck-before-save`, or `absence-checked` when it created a new replacing schema). Cannot be combined with force=true.")]
	bool? RequireChecksum = null,
	[property: JsonPropertyName("validate")]
	[property: Description("Run client-side content and run-process validation before saving. Default: true. Set false only as an explicit escape hatch for a pre-existing page defect; JavaScript syntax, AST loadability, replace-mode marker integrity, web parentName resolution against the target hierarchy, the insert/move propertyName-slot check, the mobile JSON-object structure check, the confirmation of new custom mobile components, and the page baseline/conflict guard remain mandatory. It stays combinable with force=true - the two flags are orthogonal (one gates content checks, the other the baseline/conflict guard) - and the response then warns that both are relaxed.")]
	bool? Validate = null,
	[property: JsonPropertyName("include-operations")]
	[property: Description("Optional, default true. Applies only with verify=true: false replaces page.ownBodySummary.viewConfigDiffOps in the read-back with viewConfigDiffOpCounts (count per operation type).")]
	bool? IncludeOperations = null,
	[property: JsonPropertyName("parent-schema-uid")]
	[property: Description("Guarded create (with parent-package-name, parent-checksum, target-package-uid): creates the replacing schema in target-package-uid only while the layer it replaces is this UId, in that package, with that checksum; else `conflict` (`parent-changed`, `parent-checksum-mismatch`, `parent-checksum-unavailable`, `schema-created-externally`), nothing written. Response: `savedSchemaUId`, `savedPackageUId`, `savedPackageName`, `newChecksum`.")]
	string? ParentSchemaUId = null,
	[property: JsonPropertyName("parent-package-name")]
	[property: Description("Guarded create: package of the replaced layer. See parent-schema-uid.")]
	string? ParentPackageName = null,
	[property: JsonPropertyName("parent-checksum")]
	[property: Description("Guarded create: checksum the replaced layer must still have (get-page schema-uid/package-name `editable.checksum`). Blank or unreadable on the server refuses. See parent-schema-uid.")]
	string? ParentChecksum = null,
	[property: JsonPropertyName("remove-resources")]
	[property: Description("Optional. JSON array of resource keys to remove from the page's own localizableStrings (every culture of each entry), e.g. [\"UsrMyButton_caption\"] - to undo resource registrations you added; a body-only restore keeps them. Always requires an explicit `checksum` (the `editable.checksum` of the get-page this change is based on; the .clio-pages baseline does not replace it) and refuses force=true; refused when the checksum could not be compared, when the saved body still references a key, or when `resources` also passes it. Removed keys are listed in `removedResourceKeys`; a key not registered on the page itself (already removed, or inherited) is a warning, not an error. Send the body you want stored (for a rollback, the restored body).")]
	string? RemoveResources = null,
	[property: JsonPropertyName("page-parameters")]
	[property: Description("Optional, web pages only. JSON array of page parameters to add in the same save, e.g. [{\"name\":\"UsrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Contact\",\"caption\":\"Owner\",\"required\":false}]. `type` is a data value type name (Text, Integer, Float2, Boolean, Date, DateTime, Guid, Lookup, ...); entitySchemaName is required for Lookup only. Bind a control's attribute with modelConfig.path `PageParameters.<name>`; that data source needs no declaration. Use it for values a business process passes to the page or reads from it. For an own parameter that exists only caption and required change; another type or object, and a change of an inherited parameter, are refused; parameters not named stay, none is removed. Send the page body too, unchanged if only parameters change. Response: `addedPageParameters`, `updatedPageParameters`. get-page lists them in bundle.parameters.")]
	string? PageParameters = null,
	[property: JsonPropertyName("workspace-path")]
	[property: Description(McpToolDescriptions.MobileWorkspacePath)]
	string? WorkspacePath = null,
	[property: JsonPropertyName("confirm-custom-components")]
	[property: Description(McpToolDescriptions.ConfirmCustomComponents)]
	IReadOnlyList<string>? ConfirmCustomComponents = null
) : ConnectionArgsBase {
	/// <summary>Fields that match no argument; <see cref="PageToolArguments"/> refuses them.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
