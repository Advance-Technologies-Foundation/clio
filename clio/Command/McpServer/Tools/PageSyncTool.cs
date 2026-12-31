using Clio.Common;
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
using Clio.Command;
using Clio.UserEnvironment;
using ModelContextProtocol.Server;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that batches multiple Freedom UI page updates into a single call,
/// reducing MCP round-trips, lock acquisitions, and sleep overhead.
/// </summary>
[McpServerToolType]
[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
	Justification = "DI composition root: sync-pages requires nine constructor-injected collaborators, including "
		+ "the ILogger added so the batch base-resolution path has the same diagnostic trail as update-page, the "
		+ "interprocess file gate that serialises its .clio-pages writes against other clio processes, and the "
		+ "persisted-resource-key reader that keeps the label-resource rescue to one schema read per page. A "
		+ "parameter object would obscure the tool's injected contract; this mirrors the S107 suppressions on other "
		+ "MCP entry points in this assembly.")]
public sealed class PageSyncTool(
	IToolCommandResolver commandResolver,
	IFileSystem fileSystem,
	IMobileComponentInfoCatalog mobileComponentCatalog,
	IComponentInfoCatalog webComponentCatalog,
	IPageBaselineGuard pageBaselineGuard,
	// Owns the persisted-resource-key read for the whole batch. REQUIRED, not optional-with-null: an
	// absent reader is invisible to every existing test construction, and a null would silently restore
	// the per-gate duplicate hierarchy resolutions this collaborator exists to remove.
	IPersistedResourceKeyReader persistedResourceKeyReader,
	IPageDataSourceReferenceValidator dataSourceValidator,
	IPlatformVersionResolverFactory? resolverFactory = null,
	// Injected by DI (Clio.Common.ILogger is registered in the container) so a failed base pre-resolution
	// during a sync-pages batch leaves the same diagnostic trail update-page has (ENG-94418 review parity).
	// Optional with a null default only so the existing target-typed test instantiations keep compiling; in
	// production the container supplies the real logger.
	Clio.Common.ILogger? logger = null,
	// H-1 (ENG-95262): serialises this tool's own .clio-pages writes — the verify read-back body.js and the
	// post-verify meta.json rewrite — against other clio processes in the same workspace. Optional with a
	// null default for the same test-instantiation reason as the logger above; a null gate degrades to the
	// pre-gate direct write, and the container always supplies the real singleton.
	IInterprocessFileGate? fileGate = null) {

	internal const string ToolName = "sync-pages";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true,
		Idempotent = false, OpenWorld = false)]
	// Issues no client requests: the pre-save LLM semantic review (sampling) was removed in ENG-98526, so a
	// half-duplex relay is sufficient. SharedFileResource is .clio-pages — the verify read-back body.js
	// and the meta.json rewrite, already routed through IInterprocessFileGate above.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.ClioPages)]
	[Description("Updates multiple Freedom UI page schemas in a single call. " +
	             PageBodyAstLinter.DesignerSafetySummary +
	             "For each page: validates body client-side (optional), saves to Creatio, " +
	             "and verifies the update (optional). Continues processing remaining pages on failure. " +
	             "`package-choice-required`: ask the user which package to change, then write that page with update-page target-package-uid. " +
		             "CONFLICT DETECTION: pass the per-page `checksum` — the `editable.checksum` from the get-page that page's edit is based on — on every save that follows a get-page; it becomes the authoritative baseline for that page. Without it the check falls back to the baseline get-page stored in .clio-pages/{schema}/meta.json for the same environment, which is keyed by directory and schema name and can therefore describe a different body than the one you read. A page whose schema was modified outside this session fails with per-page `conflict: true` + `conflict-details` (other pages in the batch are unaffected). On a conflict: do NOT retry with the same body — re-run get-page for that schema, re-apply your change on top of the fresh body, then retry. Re-sending a conflict response's `actualChecksum` as `checksum` is NOT a resolution - it discards the external change exactly like force=true. Inform the user about the external changes and set the per-page `force: true` ONLY after they explicitly confirm overwriting them. A saved page with `conflict-check: not-applied` had no conflict protection — tell the user. Per-page `require-checksum: true` refuses an unchecked save instead (`checksum-missing` / `checksum-unavailable` conflicts; do not retry those unchanged). " +
		             "When verify=true, the read-back body is written to .clio-pages/{schema-name}/body.js, anchored at the workspace root (or the `output-directory` argument); see get-page for the anchoring rules. " +
	             "Client-side validation, when enabled, also enforces VendorPrefix.Name format " +
	             "(SCHEMA_CONVERTERS and SCHEMA_VALIDATORS keys; SCHEMA_HANDLERS entry `request` values). " +
	             "On MOBILE bodies it additionally rejects a viewConfigDiff insert/set whose component `type` sits on the operation object instead of inside `values` (the differ discards it and the element never renders), and a `merge` whose `values` authors child elements on `Scaffold`'s `actions`, `leading` or `items` (every shipped form template populates those, so the differ strips the property and nothing is created; use one `insert` per child into a page container — clio validates against an empty base, so a bare Scaffold whose slots are empty is refused too), warns on the same authoring in any other slot, and warns when a `crt.Button` is inserted into `Scaffold`/`actions` (it saves but does not appear on the mobile designer canvas — use a page container's `items` with a `layoutConfig`). On web and mobile bodies it also rejects a binding to a data source neither the body nor the inherited modelConfig declares (`PageParameters` on a web page needs no declaration) — sync-pages replaces the own body, so keep its model config (`dataSources`, `primaryDataSourceName`) from get-page `raw.body` (get-guidance `page-modification`); mobile rules: get-guidance `mobile-page-modification`. " +
	             "Before editing page bodies or resource payloads, call get-guidance with name `page-modification` and use its pre-edit checklist to select specialized page-authoring guides. " +
	             "For conditional visibility, editability, required state based on field values or conditional set and clear value. Also filtering of lookups, based on condition or valur from other field (e.g. \"when Status=Closed, hide Description\"), use business rules instead of writing handlers or validators in page body \u2014 call get-guidance with name `business-rules` to learn more. " +
	             "Section authoring rules for the body payload: " +
	             "if the body changes SCHEMA_HANDLERS call get-guidance with name `page-schema-handlers` first; " +
	             "if the body changes SCHEMA_VALIDATORS call get-guidance with name `page-schema-validators` first; " +
	             "if the body changes SCHEMA_CONVERTERS call get-guidance with name `page-schema-converters` first; " +
	             "if the body adds or edits `@creatio-devkit/common` usage call get-guidance with name `page-schema-creatio-devkit-common` before editing SCHEMA_DEPS or SDK calls. " +
	             SchemaValidationService.CustomCssPolicySummary)]
	public async Task<PageSyncResponse> SyncPages(
		[Description("Parameters: environment-name (required unless an authorized HTTP credential-passthrough header supplies the target tenant); pages array (required); validate, verify, workspace-path (optional).")]
		[Required] PageSyncArgs args,
		CancellationToken cancellationToken = default) {
		if (PageToolArguments.DescribeUnknown<PageSyncArgs>(
				args.ExtensionData, typeof(PageSyncPageInput), "into the page") is { } argumentError) {
			return RefuseCall(args.Pages, argumentError);
		}
		// Opened at the TOP of the entry point so every gate below runs inside ONE scope: the value flows
		// DOWN to awaited callees, never back UP to the caller, so a scope opened inside a nested helper
		// would cover that helper and nothing else. One batch = one cache, keyed by the target being read,
		// so the three gates that can ask for a page's persisted keys - the deterministic pre-pass, the
		// per-page re-validation inside the lock, and the command-level gate - resolve that page's schema
		// hierarchy ONCE between them.
		using IDisposable persistedResourceKeyScope = persistedResourceKeyReader.BeginRequestScope();
		// Materialise the input list once so every downstream stage can index
		// into a stable snapshot. The MCP contract types `Pages` as
		// IEnumerable; without this snapshot a non-list source would be
		// enumerated multiple times and the pre-pass / sync stages
		// could disagree on positions.
		IReadOnlyList<PageSyncPageInput> pages = args.Pages as IReadOnlyList<PageSyncPageInput> ?? args.Pages.ToArray();
		PageSyncPrePassResults prePass = BuildPrePassResults(pages);
		// Registry-driven chart-widget validation needs the async, version-scoped catalog. Scope it to the
		// target environment's platform version (probed the same way get-component-info resolves it) so the
		// batch validates against the component set the environment actually ships, not the broader 'latest'.
		// Resolve the merged type definitions once here on the async entry, then reuse them across the
		// synchronous per-page deterministic triage in ExecuteSyncBatch. Skip the probe entirely when
		// validation is disabled — the definitions would never be consumed. Null when validation is off or
		// the registry/version is unavailable (fail-open).
		IReadOnlyDictionary<string, System.Text.Json.JsonElement>? chartTypeDefinitions = null;
		string? mobileCatalogVersion = null;
		// A batch in which every page has a refused schema name or argument asks the environment nothing.
		if ((args.Validate ?? true)
			&& pages.Any(page => DescribeInputRefusal(page) is null)) {
			string? platformVersion = await ResolvePlatformVersionAsync(args.EnvironmentName, cancellationToken).ConfigureAwait(false);
			chartTypeDefinitions = await ChartWidgetValidation
				.ResolveTypeDefinitionsAsync(webComponentCatalog, platformVersion, cancellationToken).ConfigureAwait(false);
			mobileCatalogVersion = await ResolveMobileCatalogVersionAsync(pages, platformVersion, cancellationToken)
				.ConfigureAwait(false);
		}
		IReadOnlyDictionary<string, SavedListSettingsCheck> savedListSettings =
			ReadSavedListSettingsBefore(args.EnvironmentName, pages);
		List<PageSyncPageResult> results = ExecuteSyncBatch(args, pages, prePass, chartTypeDefinitions, mobileCatalogVersion);
		ReportSavedListSettings(args.EnvironmentName, results, savedListSettings);
		return new PageSyncResponse {
			Success = results.Count > 0 && results.All(r => r.Success),
			Pages = results
		};
	}

	// The reason a page is refused before anything about it is read, or null.
	private static string? DescribeInputRefusal(PageSyncPageInput page) =>
		PageToolArguments.DescribeUnknown<PageSyncPageInput>(page.ExtensionData, typeof(PageSyncArgs), "next to pages")
			?? PageBaselineStore.DescribeSchemaNameRefusal(page.SchemaName);

	// The response has no error of its own, so every page carries the refusal of the call.
	private static PageSyncResponse RefuseCall(IEnumerable<PageSyncPageInput>? pages, string error) {
		string message = $"{error} Nothing was saved.";
		List<PageSyncPageResult> results = [.. (pages ?? [])
			.Select(page => new PageSyncPageResult { SchemaName = page?.SchemaName, Success = false, Error = message })];
		return new PageSyncResponse {
			Success = false,
			Pages = results.Count > 0 ? results : [new PageSyncPageResult { Success = false, Error = message }]
		};
	}

	// APD-21135: before and after the batch, off the per-tenant lock, so the locked save loop stays free of network
	// reads. Each page the batch may save is read first (who saved settings for it and, when somebody did, the page as
	// it is now); a page whose save landed then gets the owners whose saved layout of its lists it left broken or on
	// old columns. A page listed twice is read once, before the batch.
	private IReadOnlyDictionary<string, SavedListSettingsCheck> ReadSavedListSettingsBefore(string environmentName,
		IReadOnlyList<PageSyncPageInput> pages) {
		var options = new PageUpdateOptions { Environment = environmentName };
		var checks = new Dictionary<string, SavedListSettingsCheck>(StringComparer.OrdinalIgnoreCase);
		foreach (PageSyncPageInput page in pages) {
			if (string.IsNullOrWhiteSpace(page?.SchemaName) || checks.ContainsKey(page.SchemaName)
				|| DescribeInputRefusal(page) is not null) {
				continue;
			}
			checks[page.SchemaName] = SavedListSettingsProbe.Before(commandResolver, options, page.SchemaName);
		}
		return checks;
	}

	private void ReportSavedListSettings(string environmentName, List<PageSyncPageResult> results,
		IReadOnlyDictionary<string, SavedListSettingsCheck> before) {
		var options = new PageUpdateOptions { Environment = environmentName };
		foreach (PageSyncPageResult result in results.Where(result => result is { Success: true })) {
			SavedListSettingsOutcome outcome = SavedListSettingsProbe.After(
				before.GetValueOrDefault(result.SchemaName ?? string.Empty), commandResolver, options,
				result.SchemaName);
			result.SavedListSettings = outcome.Report;
			if (outcome.Warning is not null) {
				result.Validation = AppendCommandWarnings(result.Validation, [outcome.Warning]);
			}
		}
	}

	/// <summary>
	/// Resolves the target environment's platform version so the chart-widget and mobile validation catalogs
	/// are scoped to the component set the environment actually ships (mirroring <c>get-component-info</c>'s
	/// resolution). The guard below only checks for an ABSENT resolver dependency (e.g. a unit test that did not supply
	/// one) — NOT a blank environment name. A blank name is a legitimate, expected shape under authorized
	/// HTTP credential passthrough (the header carries the tenant, not an <c>environment-name</c> argument),
	/// so the probe below must still run and be resolved through the injected
	/// <see cref="IToolCommandResolver"/>: this is what lets the probe reach the header-selected tenant
	/// instead of silently degrading to <c>latest</c> without
	/// ever consulting the credential context (the regression this method previously had). Routing the
	/// settings lookup through <see cref="IToolCommandResolver.Resolve{TCommand}"/> also means a mixed-input
	/// call (header AND an explicit, different <c>environment-name</c>) is rejected by the resolver's
	/// passthrough guard BEFORE any named-tenant settings lookup — the same rejection-first ordering already
	/// enforced for the actual page save later in the batch.
	/// Fail-soft: any probe failure (including the resolver's own rejection, e.g. an unresolvable
	/// environment or a mixed-input rejection) yields <see langword="null"/>, which
	/// <see cref="ChartWidgetValidation"/> maps to the safe <c>latest</c> superset — version resolution
	/// must never block a save.
	/// </summary>
	private async Task<string?> ResolvePlatformVersionAsync(string? environmentName, CancellationToken cancellationToken) {
		if (resolverFactory is null) {
			return null;
		}
		try {
			EnvironmentSettings settings = commandResolver.Resolve<EnvironmentSettings>(new EnvironmentOptions { Environment = environmentName });
			if (settings is null) {
				return null;
			}
			using IOwnedPlatformVersionResolver resolver = resolverFactory.CreateOwned(settings);
			PlatformVersionResolution resolution = await resolver.ResolveAsync(cancellationToken).ConfigureAwait(false);
			return resolution?.ResolvedVersion;
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception) {
			// Fail-soft: a bad/unreachable environment, or the resolver's own passthrough/mixed-input
			// rejection, must not break a save. The catalog stays on 'latest' (ChartWidgetValidation maps
			// null -> latest), matching get-component-info's soft degrade.
			return null;
		}
	}

	// Pre-pass: runs the deterministic syntax + AST-lint gates on every web
	// body BEFORE resolving any environment-bound command. Both gates are pure functions of the input
	// body — they need no environment, no network, no lock — so running them
	// here lets us:
	//   1. Materialise per-page fail-fast results from `ExecuteSyncBatch`
	//      without ever issuing a TryUpdatePage call for the broken body.
	//   2. Surface the deterministic diagnosis (`JavaScript syntax error`,
	//      `Page body lint failed`) regardless of environment validity —
	//      a missing or unreachable environment must not mask the gate's
	//      message (e2e fail-fast contract reported by reviewer 2026-06-11).
	// Per-page entries are keyed by INDEX (not SchemaName) so duplicate
	// schema-name submissions in a single batch do not cross-contaminate
	// (last-write-wins on a Dictionary keyed by SchemaName would lint one
	// page against another page's AST — bug reported by reviewer).
	// Mobile bodies are JSON and skip the JS gates — they are validated by
	// the mobile catalog later, inside the lock block.
	private static PageSyncPrePassResults BuildPrePassResults(IReadOnlyList<PageSyncPageInput> pages) {
		var entries = new List<PageSyncPrePassEntry>(pages.Count);
		foreach (PageSyncPageInput page in pages) {
			entries.Add(BuildPrePassEntry(page));
		}
		return new PageSyncPrePassResults(entries);
	}

	private static PageSyncPrePassEntry BuildPrePassEntry(PageSyncPageInput page) {
		if (PageSchemaTypeExtensions.FromBody(page.Body) == PageSchemaType.Mobile) {
			return PageSyncPrePassEntry.Empty;
		}
		PageBodySyntaxValidationResult syntaxResult =
			PageBodySyntaxValidator.ValidateAndParse(page.Body, out Script ast);
		if (!syntaxResult.IsValid) {
			return new PageSyncPrePassEntry(
				PageBodySyntaxValidator.FormatError(syntaxResult),
				Array.Empty<PageBodyLintFinding>());
		}
		if (ast is null) {
			return PageSyncPrePassEntry.Empty;
		}
		// Lint runs here, ahead of the environment-bound work; the
		// findings themselves are NOT materialised into a failure result yet
		// — regex content validation runs first inside SyncSinglePage so its
		// established error wording wins on overlapping detections, and lint
		// Errors are only surfaced when regex passes them through.
		IReadOnlyList<PageBodyLintFinding> findings = PageBodyAstLinter.Lint(ast);
		return new PageSyncPrePassEntry(null, findings);
	}

	// Loaded once off the lock: the per-page validation under the lock then reads the version that actually
	// resolved, so an unpublished stand version does not repeat the CDN miss and its fallback for every page.
	private async Task<string?> ResolveMobileCatalogVersionAsync(
		IReadOnlyList<PageSyncPageInput> pages, string? platformVersion, CancellationToken cancellationToken) {
		if (!pages.Any(page => PageSchemaTypeExtensions.FromBody(page.Body) == PageSchemaType.Mobile)) {
			return platformVersion;
		}
		try {
			ComponentCatalogState state = await mobileComponentCatalog.LoadAsync(
				ChartWidgetValidation.NormaliseRequestedVersion(platformVersion), cancellationToken).ConfigureAwait(false);
			return state?.ResolvedVersion ?? platformVersion;
		} catch (ComponentRegistryUnavailableException) {
			return platformVersion;
		}
	}

	private List<PageSyncPageResult> ExecuteSyncBatch(
		PageSyncArgs args,
		IReadOnlyList<PageSyncPageInput> pages,
		PageSyncPrePassResults prePass,
		IReadOnlyDictionary<string, System.Text.Json.JsonElement>? chartTypeDefinitions,
		string? mobileCatalogVersion) {
		var results = new List<PageSyncPageResult>(pages.Count);
		var pendingIndices = new List<int>();
		// Step 1: Materialise EVERY deterministic failure (syntax, regex
		// content validation, AST lint Error) into a per-page result FIRST,
		// before any environment-bound command resolution. All three checks
		// are pure functions of the input body — they need no environment,
		// no network, no Creatio lock. Surfacing them ahead of env resolve
		// keeps the deterministic diagnosis visible regardless of environment
		// validity, which is what the new e2e fail-fast contracts assert.
		// Inside the dispatcher:
		//   - syntax failure: short-circuit (no AST, nothing else can run).
		//   - regex content validation runs first when `validate` is true and
		//     the body is a web page; its wording is authoritative on
		//     overlapping detections with the lint pass.
		//   - lint Errors only surface here when regex did not already catch
		//     them — preserves the precedence agreed with reviewers.
		// Mobile validation is async (catalog calls) and stays inside the
		// lock-protected SyncSinglePage path; this stage only triages web
		// pages and bodies whose regex/lint result can be computed offline.
		bool validate = args.Validate ?? true;
		// Which schema names this pre-pass has already walked past. A REPEAT means an earlier page in the
		// same batch writes the same schema, so this page's content verdict is not final here — see
		// TryMaterialiseDeterministicFailure. Ordinal: schema names are identifiers, not display text.
		HashSet<string> schemasSeenEarlier = new(StringComparer.Ordinal);
		for (int i = 0; i < pages.Count; i++) {
			PageSyncPrePassEntry entry = prePass.Entries[i];
			PageSyncPageInput page = pages[i];
			// First, before the gates below read the page's persisted keys from Creatio and long before the
			// baseline guard probes .clio-pages/{schema-name}: the page fails alone, the batch goes on.
			if (DescribeInputRefusal(page) is { } inputRefusal) {
				results.Add(new PageSyncPageResult {
					SchemaName = page.SchemaName,
					Success = false,
					Error = inputRefusal
				});
				continue;
			}
			if (entry.SyntaxFailureMessage is { } syntaxMsg) {
				results.Add(BuildPrePassFailureResult(page, ResolvePrePassSyntaxFailureMessage(page, syntaxMsg, validate)));
				continue;
			}
			PageSyncPageResult deterministicFailure = TryMaterialiseDeterministicFailure(
				page, entry, validate, args.EnvironmentName,
				deferContentVerdict: !schemasSeenEarlier.Add(page.SchemaName ?? string.Empty));
			if (deterministicFailure != null) {
				results.Add(deterministicFailure);
				continue;
			}
			PageSyncPageResult chartFailure = TryMaterialiseChartWidgetFailure(page, validate, chartTypeDefinitions);
			if (chartFailure != null) {
				results.Add(chartFailure);
				continue;
			}
			results.Add(null);
			pendingIndices.Add(i);
		}
		if (pendingIndices.Count == 0) {
			return results;
		}
		// Step 2: Some pages still need to be saved — resolve the environment
		// command and process them under the lock. Any environment-resolution
		// failure replaces only the pending placeholders, leaving already-
		// materialised pre-pass failures untouched.
		bool verify = args.Verify ?? false;
		// FR-05: serialize on the per-tenant lock keyed by the same environment identity the batch's
		// commands resolve under (see TryResolveEnvironmentCommands), so different tenants run concurrently.
		string tenantKey = commandResolver.GetTenantKey(new PageUpdateOptions { Environment = args.EnvironmentName });
		// Pre-resolve the validation bases OUTSIDE the per-tenant lock so the locked save loop performs no network
		// I/O. A mobile page whose path diff needs an external base (MobileDiffApplyValidator.NeedsResolvedBase), or a
		// web or mobile page that binds to a data source it does not declare (IPageDataSourceReferenceValidator),
		// would otherwise trigger a synchronous get-page read INSIDE the lock — serializing N live round trips other
		// same-tenant sync-pages/update-page calls block on, against this tool's lock-time goal. Resolving them here
		// keeps the critical section network-free. Best-effort: a failed resolution is omitted; the oracle falls back
		// to its seeded base and the data-source check passes with a warning.
		(IReadOnlyDictionary<int, (string? Vmc, string? Mc)> preResolvedValidationBases, IReadOnlySet<int> degradedOracleBaseIndices) =
			validate
				? PreResolveValidationBases(pages, pendingIndices, args.EnvironmentName)
				: (new Dictionary<int, (string? Vmc, string? Mc)>(), new HashSet<int>());
		lock (McpToolExecutionLock.GetLock(tenantKey)) {
			McpToolExecutionLock.MarkInUse(tenantKey);
			try {
				if (!TryResolveEnvironmentCommands(args, verify, out PageUpdateCommand updateCommand,
						out PageGetCommand getCommand, out string envError)) {
					FillPendingWithError(results, pendingIndices, pages, envError);
					return results;
				}
				var ctx = new PageSyncBatchContext(
					updateCommand,
					getCommand,
					args.Validate ?? true,
					verify,
					args.OutputDirectory,
					prePass) {
					EnvironmentName = args.EnvironmentName,
					WorkspacePath = args.WorkspacePath,
					MobileCatalogVersion = mobileCatalogVersion,
					PreResolvedValidationBases = preResolvedValidationBases,
					DegradedOracleBaseIndices = degradedOracleBaseIndices
				};
				try {
					foreach (int idx in pendingIndices) {
						results[idx] = ProcessPendingPage(pages[idx], idx, ctx);
					}
				} catch (Exception ex) {
					FillPendingWithError(results, pendingIndices, pages, SensitiveErrorTextRedactor.Redact(ex.Message));
				}
			} finally {
				McpToolExecutionLock.MarkAvailable(tenantKey);
			}
		}
		return results;
	}

	private bool TryResolveEnvironmentCommands(
		PageSyncArgs args,
		bool verify,
		out PageUpdateCommand updateCommand,
		out PageGetCommand getCommand,
		out string error) {
		updateCommand = null;
		getCommand = null;
		error = null;
		try {
			updateCommand = commandResolver.Resolve<PageUpdateCommand>(
				new PageUpdateOptions { Environment = args.EnvironmentName });
			if (verify) {
				getCommand = commandResolver.Resolve<PageGetCommand>(
					new PageGetOptions { Environment = args.EnvironmentName });
			}
			return true;
		} catch (Exception ex) {
			error = SensitiveErrorTextRedactor.Redact(ex.Message);
			return false;
		}
	}

	private static void FillPendingWithError(
		List<PageSyncPageResult> results,
		IEnumerable<int> pendingIndices,
		IReadOnlyList<PageSyncPageInput> pages,
		string errorMessage) {
		foreach (int idx in pendingIndices) {
			if (results[idx] != null) {
				continue;
			}
			results[idx] = new PageSyncPageResult {
				SchemaName = pages[idx].SchemaName,
				Success = false,
				Error = errorMessage
			};
		}
	}

	// Materialise a syntax-gate failure as a per-page result. MarkersOk and
	// ContentOk are set to false (not the previously-fabricated `true`) — a
	// syntactic failure means we never ran the markers or content validators
	// for this body, so the envelope must NOT claim those gates passed. Only
	// JsSyntaxOk has authoritative state at this point.
	// A whole-body JS syntax error is frequently a side effect of a more specific,
	// regex-detectable content problem: broken JSON inside a JSON-backed SCHEMA_*
	// marker (e.g. a stray double comma in SCHEMA_VIEW_CONFIG_DIFF), a converter /
	// validator declared with the wrong key shape, a proxy field binding, etc. The
	// generic Acornima message ("JavaScript syntax error at line X, column Y")
	// cannot name the offending section. The deterministic content chain (ValidateBody)
	// can — and it is regex-based, so it runs even on a body that does not parse as
	// JavaScript. When validation is on and that chain pinpoints a concrete problem,
	// prefer its specific, actionable error over the generic parser message. A genuine
	// JS-only syntax error (clean markers + content) leaves the chain with no errors,
	// so the ENG-89796 generic syntax wording is preserved for that case.
	private static string ResolvePrePassSyntaxFailureMessage(PageSyncPageInput page, string syntaxMessage, bool validate) {
		if (!validate) {
			return syntaxMessage;
		}
		// Only override the generic syntax error when the body is still a recognizable
		// page body — markers present and correctly paired. If marker integrity itself
		// fails (e.g. missing SCHEMA_DEPS / SCHEMA_ARGS), the body is not a usable page
		// at all and the generic JS syntax error is the more honest, actionable signal
		// (ENG-89796). This keeps FailFast-on-pure-syntax-error behaviour intact while
		// still pinpointing a marker/content problem inside an otherwise well-formed page.
		if (!SchemaValidationService.ValidateMarkerIntegrity(page.Body).IsValid) {
			return syntaxMessage;
		}
		PageSyncValidationResult content = ValidateBody(page.Body, page.Resources);
		IReadOnlyList<string> contentErrors = content.Errors ?? Array.Empty<string>();
		return contentErrors.Count == 0
			? syntaxMessage
			: "Client-side validation failed: " + string.Join("; ", contentErrors);
	}

	private static PageSyncPageResult BuildPrePassFailureResult(PageSyncPageInput page, string failureMessage) =>
		new() {
			SchemaName = page.SchemaName,
			Success = false,
			Error = failureMessage,
			Validation = new PageSyncValidationResult {
				MarkersOk = false,
				JsSyntaxOk = false,
				ContentOk = false,
				Errors = [failureMessage]
			}
		};

	// Runs the regex content-validation chain (when `validate` is true) and
	// the AST lint Error check on a single web page WITHOUT touching the
	// environment / network / lock. Returns the materialised failure if any
	// deterministic check failed, otherwise null. Mobile bodies short-circuit
	// here (they are validated inside the lock by MobilePageValidation).
	// Precedence on overlap: regex wins over lint — its wording is what
	// existing tests and operator habits depend on.
	// Registry-driven chart-widget required-field check, materialised into the same per-page failure
	// shape as TryMaterialiseDeterministicFailure. Web-only (mobile bodies carry no chart widgets) and
	// fail-open when the registry was unavailable (chartTypeDefinitions == null). The type definitions
	// are resolved once on the async entry (SyncPages) so this stays a synchronous per-page check.
	private static PageSyncPageResult TryMaterialiseChartWidgetFailure(
		PageSyncPageInput page,
		bool validate,
		IReadOnlyDictionary<string, System.Text.Json.JsonElement>? chartTypeDefinitions) {
		if (!validate || chartTypeDefinitions is null ||
		    PageSchemaTypeExtensions.FromBody(page.Body) == PageSchemaType.Mobile) {
			return null;
		}
		SchemaValidationResult chartResult =
			SchemaValidationService.ValidateChartWidgetConfig(page.Body, chartTypeDefinitions);
		if (chartResult.IsValid) {
			return null;
		}
		return new PageSyncPageResult {
			SchemaName = page.SchemaName,
			Success = false,
			Validation = new PageSyncValidationResult {
				MarkersOk = true,
				JsSyntaxOk = true,
				ContentOk = false,
				Errors = chartResult.Errors
			},
			Error = "Client-side validation failed: " + string.Join("; ", chartResult.Errors)
		};
	}

	private PageSyncPageResult TryMaterialiseDeterministicFailure(
		PageSyncPageInput page,
		PageSyncPrePassEntry entry,
		bool validate,
		string? environmentName,
		bool deferContentVerdict) {
		if (PageSchemaTypeExtensions.FromBody(page.Body) == PageSchemaType.Mobile) {
			return null;
		}
		// This whole pre-pass runs BEFORE any page in the batch is saved, so for a page whose schema an
		// EARLIER page also targets, the content verdict here is computed against a schema state the batch
		// is about to change: the earlier save can register exactly the label resource this page is about
		// to be rejected for. Defer the content half to the in-lock gate, which runs after that save and
		// re-runs the identical chain. The LINT half below still runs, because it is a pure function of
		// the body and the in-lock path materialises lint warnings only (issue #1464 review).
		if (validate && !deferContentVerdict) {
			// THIS is the gate that used to reject the second save of a page whose label key is only
			// persisted: it rejects a body before the command - whose own gate #1320 already fixed - is ever
			// resolved, so the shared fix was unreachable from sync-pages (issue #1464). The provider is
			// lazy: a clean body still pays no round trip.
			PageSyncValidationResult validationResult = ValidateBody(
				page.Body, page.Resources, BuildPersistedResourceKeyProvider(environmentName, page.SchemaName));
			if (!validationResult.MarkersOk || !validationResult.JsSyntaxOk || !validationResult.ContentOk) {
				return new PageSyncPageResult {
					SchemaName = page.SchemaName,
					Success = false,
					Validation = AppendPersistedResourceKeyWarning(
						validationResult, environmentName, page.SchemaName),
					Error = "Client-side validation failed: " +
						string.Join("; ", validationResult.Errors ?? Array.Empty<string>())
				};
			}
		}
		IReadOnlyList<PageBodyLintFinding> lintErrors = entry.LintFindings
			.Where(f => f.Severity == LintSeverity.Error)
			.ToArray();
		if (lintErrors.Count == 0) {
			return null;
		}
		string lintError = PageBodyAstLinter.FormatErrors(lintErrors);
		return new PageSyncPageResult {
			SchemaName = page.SchemaName,
			Success = false,
			Validation = new PageSyncValidationResult {
				// JsSyntaxOk = true because the parser produced an AST (otherwise
				// the syntax pre-pass would have short-circuited before this).
				// MarkersOk reflects whether the regex chain actually ran:
				//   - validate=true → regex ran and passed (we only reach lint
				//     Error materialisation when regex returned a clean result)
				//   - validate=false → regex never ran, so we cannot claim the
				//     markers passed; leave it false rather than fabricate true.
				MarkersOk = validate,
				JsSyntaxOk = true,
				ContentOk = false,
				Errors = [lintError]
			},
			Error = lintError
		};
	}

	// Resolves each pending page's validation base BEFORE the per-tenant lock, so the locked save loop
	// does no network I/O. A page is read only when the mobile apply oracle (a path diff without an inline base) or
	// the data-source check (a binding to a data source the body does not declare, web or mobile) needs the base;
	// other bodies are skipped. Best-effort: a failed resolution is kept as (null, null), so the data-source check
	// reports a base it could not read rather than one it never had. A page whose oracle needed the base is also
	// marked degraded.
	// <para>
	// The reads run SEQUENTIALLY here (one get-page per qualifying page). This is an accepted trade-off,
	// not an oversight: the count is bounded by the batch's pending pages that actually need a base
	// (typically a handful), and — crucially — it runs OFF the per-tenant lock, so it no longer serializes other
	// tenants' work (the lock-contention Major this pre-pass fixed). Parallelizing with a concurrency cap is a
	// possible future optimization, but sequential keeps the get-page reads ordered and simple, and the batch's
	// dominant cost is the locked per-page save loop, not this pre-pass.
	// </para>
	private (IReadOnlyDictionary<int, (string? Vmc, string? Mc)> Bases, IReadOnlySet<int> DegradedIndices) PreResolveValidationBases(
		IReadOnlyList<PageSyncPageInput> pages,
		IReadOnlyList<int> pendingIndices,
		string? environmentName) {
		var bases = new Dictionary<int, (string? Vmc, string? Mc)>();
		var degraded = new HashSet<int>();
		foreach (int index in pendingIndices) {
			PageSyncPageInput page = pages[index];
			bool oracleNeedsBase = PageSchemaTypeExtensions.FromBody(page.Body) == PageSchemaType.Mobile
				&& MobileDiffApplyValidator.NeedsResolvedBase(page.Body);
			if (!oracleNeedsBase && !dataSourceValidator.NeedsResolvedBase(page.Body)) {
				continue;
			}
			// Replace semantics — sync-pages writes the body verbatim, so the base excludes the page's own body.
			// The logger is threaded so a failed resolution leaves a diagnostic trail (parity with update-page).
			(string vmc, string mc) = PageMergedConfigResolver.ResolveMergedConfig(
				new PageMergedConfigContext(
					commandResolver, page.SchemaName, environmentName,
					Uri: null, Login: null, Password: null, Mode: "replace", Logger: logger));
			bases[index] = (vmc, mc);
			if (vmc is null && mc is null && oracleNeedsBase) {
				// The oracle NEEDS an external base but resolution failed (read/auth error). Record it so the page's
				// per-page result carries a warning: without this the body would be validated against the permissive
				// seeded stub and a not-a-container error could pass unnoticed — a degraded validation must not read
				// as a genuine pass. (The log line records WHY; this drives the caller-visible signal.)
				degraded.Add(index);
			}
		}
		return (bases, degraded);
	}

	private PageSyncPageResult ProcessPendingPage(PageSyncPageInput page, int index, PageSyncBatchContext ctx) {
		PageSyncPrePassEntry prePassEntry = ctx.PrePass.Entries[index];
		PageSyncOperationOptions opOptions = new(
			ctx.UpdateCommand,
			ctx.GetCommand,
			ctx.Validate,
			ctx.Verify,
			ctx.OutputDirectory,
			prePassEntry.LintFindings) {
			EnvironmentName = ctx.EnvironmentName,
			WorkspacePath = ctx.WorkspacePath,
			MobileCatalogVersion = ctx.MobileCatalogVersion,
			PreResolvedValidationBase = ctx.PreResolvedValidationBases.TryGetValue(index, out (string? Vmc, string? Mc) validationBase)
				? validationBase
				: null,
			OracleBaseResolutionDegraded = ctx.DegradedOracleBaseIndices.Contains(index)
		};
		return SyncSinglePage(page, opOptions);
	}

	private sealed record PageSyncBatchContext(
		PageUpdateCommand UpdateCommand,
		PageGetCommand GetCommand,
		bool Validate,
		bool Verify,
		string? OutputDirectory,
		PageSyncPrePassResults PrePass) {
		// Environment identity for the conflict-baseline guard. Init-only property (not a
		// positional parameter) to keep the primary constructor under Sonar S107's limit.
		public string? EnvironmentName { get; init; }

		// The clio workspace whose module manifests declare the custom components of the mobile pages.
		public string? WorkspacePath { get; init; }

		// The mobile registry version resolved once per batch off the lock (latest when the stand's has no file).
		public string? MobileCatalogVersion { get; init; }

		// Validation bases pre-resolved OFF the per-tenant lock, keyed by page index; empty when validation is off or
		// no page needs an external base. See ExecuteSyncBatch.
		public IReadOnlyDictionary<int, (string? Vmc, string? Mc)> PreResolvedValidationBases { get; init; }
			= new Dictionary<int, (string? Vmc, string? Mc)>();

		// Page indices whose mobile apply-oracle base was NEEDED but could NOT be resolved (the validation fell back to the
		// permissive seeded stub) — surfaced as a per-page warning so the degraded case is not read as a clean pass.
		public IReadOnlySet<int> DegradedOracleBaseIndices { get; init; } = new HashSet<int>();
	}

	private sealed record PageSyncPrePassResults(IReadOnlyList<PageSyncPrePassEntry> Entries);

	private sealed record PageSyncPrePassEntry(
		string? SyntaxFailureMessage,
		IReadOnlyList<PageBodyLintFinding> LintFindings) {
		public static readonly PageSyncPrePassEntry Empty = new(null, Array.Empty<PageBodyLintFinding>());
	}

	// Per-page execution options for SyncSinglePage. Bundled into a record so
	// the method stays under Sonar S107's 7-parameter limit. The lint pass
	// itself runs once in the pre-pass (see BuildPrePassEntry); the full
	// findings list is carried per-page so that:
	//   - Error-severity findings can be materialised as a fail-fast result
	//     IF the regex content validator did not already reject the same
	//     issue with its own (authoritative) wording.
	//   - Warning-severity findings can be appended to the final validation
	//     result alongside the regex warnings.
	private sealed record PageSyncOperationOptions(
		PageUpdateCommand UpdateCommand,
		PageGetCommand GetCommand,
		bool Validate,
		bool Verify,
		string? OutputDirectory,
		IReadOnlyList<PageBodyLintFinding> LintFindings) {
		// Environment identity for the conflict-baseline guard — see PageSyncBatchContext.
		public string? EnvironmentName { get; init; }

		public string? WorkspacePath { get; init; }

		public string? MobileCatalogVersion { get; init; }

		// The validation base pre-resolved off the lock for this page (null when the page needs none or the read
		// failed). Handed to the mobile oracle and the data-source check as a no-network delegate.
		public (string? Vmc, string? Mc)? PreResolvedValidationBase { get; init; }

		// True when this page's mobile apply oracle NEEDED a base but resolution failed — SyncSinglePage adds a warning so the
		// degraded validation (against the seeded stub) is visible in the per-page result.
		public bool OracleBaseResolutionDegraded { get; init; }
	}

	private PageSyncPageResult TryValidatePage(
		PageSyncPageInput page,
		(string? Vmc, string? Mc)? preResolvedValidationBase,
		string? environmentName,
		string? mobileCatalogVersion,
		out PageSyncValidationResult validationResult) {
		validationResult = null;
		if (PageSchemaTypeExtensions.FromBody(page.Body) == PageSchemaType.Mobile) {
			// PageSyncTool runs synchronously inside a McpToolExecutionLock; the MCP
			// server has no SynchronizationContext, so a sync-over-async wait on the
			// async catalog API is deadlock-free. Master's ENG-89649 also added the
			// `explicitResources` parameter for resource-binding validation, plumbed
			// through here.
			SchemaValidationService.TryParseResources(page.Resources, out Dictionary<string, string>? mobileResources, out _);
			// The apply-oracle base was resolved OFF the lock (ExecuteSyncBatch, replace semantics); hand it to the
			// oracle as a no-network delegate so the locked path issues zero get-page reads. No base means the page
			// needs none; a failed read arrives as (null, null), and the oracle then seeds its own.
			Func<(string ViewModelConfigJson, string ModelConfigJson)>? resolveBase =
				preResolvedValidationBase is { } validationBase ? () => (validationBase.Vmc, validationBase.Mc) : null;
			validationResult = MobilePageValidation
				.RunAsync(page.Body,
					new MobileValidationCatalogs(mobileComponentCatalog, webComponentCatalog, mobileCatalogVersion),
					dataSourceValidator, mobileResources, resolveTemplateBase: resolveBase)
				.GetAwaiter().GetResult();
			if (!validationResult.ContentOk)
				return new PageSyncPageResult {
					SchemaName = page.SchemaName,
					Success = false,
					Validation = validationResult,
					Error = "Mobile page validation failed: " + string.Join("; ", validationResult.Errors ?? [])
				};
		} else {
			// Same provider as the pre-pass gate. A SUCCESSFUL read is cached for the scope, so this second
			// run of the chain normally costs no additional Creatio round trip; a failed one is not cached,
			// so a transient pre-pass failure still gets a fresh attempt here.
			validationResult = ValidateBody(page.Body, page.Resources,
				BuildPersistedResourceKeyProvider(environmentName, page.SchemaName));
			if (!validationResult.MarkersOk || !validationResult.JsSyntaxOk || !validationResult.ContentOk)
				return new PageSyncPageResult {
					SchemaName = page.SchemaName,
					Success = false,
					// Consistent with the pre-pass and command-level rejections: a failed persisted-key read
					// never changes this verdict, but leaving it unexplained is exactly the misleading
					// "resource is neither auto-provided nor registered" issue #1320 opened with.
					Validation = AppendPersistedResourceKeyWarning(
						validationResult, environmentName, page.SchemaName),
					Error = "Client-side validation failed: " +
						string.Join("; ", validationResult.Errors ?? Array.Empty<string>())
				};
			// The base was pre-resolved off the lock; no base means none was needed, a null Mc that the read failed.
			SchemaValidationResult dataSourceResult = dataSourceValidator.Validate(
				page.Body, preResolvedValidationBase is { } webBase ? () => webBase.Mc : null);
			validationResult = AppendCommandWarnings(validationResult, dataSourceResult.Warnings);
			if (!dataSourceResult.IsValid) {
				validationResult = new PageSyncValidationResult {
					MarkersOk = validationResult.MarkersOk,
					JsSyntaxOk = validationResult.JsSyntaxOk,
					ContentOk = false,
					Errors = (validationResult.Errors ?? []).Concat(dataSourceResult.Errors).ToList(),
					Warnings = validationResult.Warnings
				};
				return new PageSyncPageResult {
					SchemaName = page.SchemaName,
					Success = false,
					Validation = validationResult,
					Error = "Client-side validation failed: " + string.Join("; ", dataSourceResult.Errors)
				};
			}
		}
		return null;
	}

	private PageSyncPageResult SyncSinglePage(PageSyncPageInput page, PageSyncOperationOptions opOptions) {
		try {
			// Pages reaching SyncSinglePage already passed every deterministic
			// gate (syntax, regex, lint Errors) via ExecuteSyncBatch /
			// TryMaterialiseDeterministicFailure. The validation work here is
			// the mobile-side async validator, the data-source check for both
			// page types (it needs the base pre-resolved off the lock, so the
			// offline pre-pass cannot run it), plus appending lint Warnings to
			// the final validation envelope.
			//
			// Nit (followup): for the surviving web pages this runs the regex
			// content chain a second time inside TryValidatePage so its
			// Warnings list can be captured into the per-page Validation
			// envelope. The duplicate work is pure-text and fast (~1-5 ms per
			// page), and the alternative — caching the result of the
			// deterministic-pass regex run on PageSyncPrePassEntry — adds a
			// new field that only the warnings path reads. A future cleanup
			// could thread the cached PageSyncValidationResult through
			// PageSyncOperationOptions and skip the second run.
			PageSyncValidationResult validationResult = null;
			if (opOptions.Validate) {
				PageSyncPageResult validationFailure = TryValidatePage(page,
					opOptions.PreResolvedValidationBase, opOptions.EnvironmentName, opOptions.MobileCatalogVersion, out validationResult);
				if (validationFailure != null)
					return validationFailure;
			}
			validationResult = AppendPreSaveWarnings(validationResult, page, opOptions);
			(string metaFilePath, bool refreshBaseline, string baselineWarning, PageUpdateOptions updateOptions) =
				BuildUpdateRequest(page, opOptions);
			PageUpdateResponse updateResponse;
			// A capture of this page's own: the site's answer to one page must not be reported on another. A page
			// gets one write, its save, as in update-page.
			using (SiteResponseCapture.Scope pageSiteResponse = SiteResponseCapture.Begin(soleWriteCall: true)) {
				opOptions.UpdateCommand.TryUpdatePage(updateOptions, out updateResponse);
				(SiteResponse refusal, DataWriteDiagnostic refusalDiagnostic) = pageSiteResponse.LastReport;
				if (refusal is not null && updateResponse is { Success: false, SiteResponse: null }) {
					updateResponse.SiteResponse = refusal;
					updateResponse.Diagnostic = refusalDiagnostic;
				}
			}
			string outcomeBaselineWarning = PageBaselineGuard.ForSaveOutcome(baselineWarning, updateOptions, updateResponse.Success);
			if (outcomeBaselineWarning != null) {
				validationResult = AppendCommandWarnings(validationResult, [outcomeBaselineWarning]);
			}
			if (!updateResponse.Success) {
				// A rejected save can still carry findings for the same body (update-page keeps them beside the
				// error), so they travel in the per-page envelope here too.
				validationResult = AppendCommandWarnings(validationResult, updateResponse.Warnings);
				return new PageSyncPageResult {
					SchemaName = page.SchemaName,
					Success = false,
					// The command-level gate is the path where a failed persisted-key read is most
					// misleading: its rejection reads "resource 'X' is neither auto-provided ... nor
					// registered" with no hint that the rescue could not run.
					Validation = AppendPersistedResourceKeyWarning(
						validationResult, opOptions.EnvironmentName, page.SchemaName),
					Error = updateResponse.Error,
					SiteResponse = updateResponse.SiteResponse,
					Diagnostic = updateResponse.Diagnostic,
					Conflict = updateResponse.Conflict,
					ConflictDetails = updateResponse.ConflictDetails,
					ConflictCheck = updateResponse.ConflictCheck
				};
			}
			validationResult = AppendCommandWarnings(validationResult, updateResponse.Warnings);
			// Appended AFTER the command has run, matching update-page (which appends it after
			// ExecuteWithCleanLog): the COMMAND-level gate can be the first reader of a page's persisted
			// keys - the before-save preprocessing pipeline can change the body between the tool gates and
			// it - and reading the scope earlier would miss the reason that read recorded.
			validationResult = AppendPersistedResourceKeyWarning(
				validationResult, opOptions.EnvironmentName, page.SchemaName);
			// The save REGISTERED keys, so any cached read of this schema is now stale. A second page on
			// the same schema later in this batch would otherwise be validated against the pre-save key set
			// and rejected for a key this save just created.
			persistedResourceKeyReader.Invalidate(updateOptions);
			if (opOptions.Verify && opOptions.GetCommand != null)
				return VerifySavedPage(page, opOptions, updateResponse, validationResult, updateOptions.Body);
			if (refreshBaseline || updateOptions.ConditionalBaselineApplied) {
				// The save already landed on the server, so a failed refresh surfaces as a per-page warning
				// rather than turning this page's result into a failure (ENG-95262 AC-02).
				string refreshWarning = pageBaselineGuard.RefreshOrDrop(metaFilePath, updateOptions, updateResponse);
				if (refreshWarning != null) {
					validationResult = AppendCommandWarnings(validationResult, [refreshWarning]);
				}
			}
			return new PageSyncPageResult {
				SchemaName = page.SchemaName,
				Success = true,
				BodyLength = updateResponse.BodyLength,
				Validation = validationResult,
				ResourcesRegistered = updateResponse.ResourcesRegistered,
				ResourcesUpdated = updateResponse.ResourcesUpdated,
				ConfirmedCustomComponents = updateResponse.ConfirmedCustomComponents,
				ConflictCheck = updateResponse.ConflictCheck,
				ConflictGuarantee = updateResponse.ConflictGuarantee,
				// The body as SAVED - after the before-save preprocessing - which is what update-page digests too.
				Digest = PageWriteDigest.TryBuild(updateOptions.Body ?? page.Body, appendMode: false, opOptions.Validate,
					checksum: updateResponse.NewChecksum)
			};
		} catch (Exception ex) {
			return new PageSyncPageResult {
				SchemaName = page.SchemaName,
				Success = false,
				Error = SensitiveErrorTextRedactor.Redact(ex.Message)
			};
		}
	}

	/// <summary>
	/// Appends the pre-save command-level warnings (lint findings, the force-without-validate advisory and
	/// the degraded apply-oracle-base notice) onto the per-page validation envelope.
	/// </summary>
	/// <param name="validationResult">The envelope built so far; may be <c>null</c>.</param>
	/// <param name="page">The page being saved.</param>
	/// <param name="opOptions">The batch options carrying the lint findings and the degraded-base flag.</param>
	/// <returns>The envelope with every applicable warning appended.</returns>
	private static PageSyncValidationResult AppendPreSaveWarnings(PageSyncValidationResult validationResult,
		PageSyncPageInput page, PageSyncOperationOptions opOptions) {
		validationResult = AppendCommandWarnings(validationResult, GetLintWarningMessages(opOptions.LintFindings));
		// Both guards off is allowed but never silent - update-page emits the same advisory, and the
		// `validate` contract promises it on this path too. sync-pages calls TryUpdatePage directly, so
		// it never passes through PageUpdateTool where update-page emits it.
		if (!opOptions.Validate && page.Force == true) {
			validationResult = AppendCommandWarnings(validationResult, [PageUpdateTool.ForceValidateAdvisory]);
		}
		if (opOptions.OracleBaseResolutionDegraded) {
			// The mobile apply-oracle base could not be pre-resolved, so the body was validated against the permissive seeded
			// stub — surface that in the per-page result so a degraded validation is not read as a clean pass.
			validationResult = AppendCommandWarnings(validationResult, [
				$"Mobile apply-oracle base for '{page.SchemaName}' could not be resolved; the body was validated against "
					+ "a permissive seeded base, so a template-owned-array error may not have been caught. Re-run when "
					+ "the environment/credentials are available to validate against the real base."
			]);
		}
		return validationResult;
	}

	/// <summary>
	/// Builds the lazy persisted-resource-key provider for one page. The delegate is handed to the
	/// content-validation chain and invoked ONLY for an unresolved label-resource rejection or an
	/// unresolved widget-caption binding.
	/// </summary>
	/// <param name="environmentName">The batch's target environment; may be blank under credential passthrough.</param>
	/// <param name="schemaName">The page whose schema is read.</param>
	/// <returns>A provider that yields the persisted keys, or an empty set when the read failed.</returns>
	/// <remarks>
	/// The read runs OFF the per-tenant lock on the pre-pass path, deliberately — the same reason
	/// <c>PreResolveValidationBases</c> resolves there: a network read inside the lock serialises every other
	/// same-tenant page write on this one's latency. Fail-soft in the same shape as
	/// <c>ResolvePlatformVersionAsync</c>: the resolver's own rejection (an unresolvable environment, a
	/// mixed credential-passthrough input) becomes a recorded warning, never an exception that fails a
	/// page whose body may well be valid — and a failed read is not cached, so the in-lock gate that runs
	/// moments later still gets its own attempt.
	/// </remarks>
	private Func<IReadOnlySet<string>> BuildPersistedResourceKeyProvider(string? environmentName, string schemaName) {
		PageUpdateOptions target = BuildPersistedResourceKeyTarget(environmentName, schemaName);
		return McpPersistedResourceKeyGate.BuildProvider(
			persistedResourceKeyReader, logger, target,
			() => commandResolver.Resolve<PageUpdateCommand>(target));
	}

	// The options object is a CACHE KEY as much as a request: it must carry the same environment and
	// schema the per-page save will, or the two gates would address different entries.
	private static PageUpdateOptions BuildPersistedResourceKeyTarget(string? environmentName, string schemaName) =>
		new() { Environment = environmentName, SchemaName = schemaName };

	/// <summary>
	/// Puts a failed persisted-key read for this page on its own validation warning channel. A failed read
	/// only leaves the stricter verdict standing, so it is never an error — but without it the caller sees
	/// only "resource 'X' is neither auto-provided ... nor registered" and never why the rescue was skipped.
	/// </summary>
	private PageSyncValidationResult AppendPersistedResourceKeyWarning(
		PageSyncValidationResult validation, string? environmentName, string schemaName) {
		string warning = persistedResourceKeyReader.GetFailureWarning(
			BuildPersistedResourceKeyTarget(environmentName, schemaName));
		return string.IsNullOrWhiteSpace(warning)
			? validation
			: AppendCommandWarnings(validation, [warning]);
	}

	private (string MetaFilePath, bool RefreshBaseline, string BaselineWarning, PageUpdateOptions UpdateOptions)
		BuildUpdateRequest(
		PageSyncPageInput page,
		PageSyncOperationOptions opOptions) {
		// sync-pages only ever knows the environment name (no per-page URI); set it on the options so
		// the shared guard's environment-identity check compares against EnvironmentName, matching the
		// prior MatchesEnvironment(baseline, opOptions.EnvironmentName, null) call.
		PageUpdateOptions updateOptions = new() {
			SchemaName = page.SchemaName,
			Body = page.Body,
			DryRun = false,
			Resources = page.Resources,
			OptionalProperties = page.OptionalProperties,
			Environment = opOptions.EnvironmentName,
			Force = page.Force ?? false,
			Validate = opOptions.Validate,
			NotifyDesignerPresence = false,
			// sync-pages cannot name a target package, so a page another editable package also customizes is
			// refused here and written through update-page with target-package-uid (ENG-105680).
			EnforcePackageChoice = true,
			// Passed VERBATIM. TryArm is the single normalization chokepoint for a pinned checksum (it
			// trims, and collapses whitespace-only to "not supplied"), so trimming here too would be a
			// second copy of a rule that must not be able to diverge from update-page's.
			ExpectedChecksum = page.Checksum,
			RequireChecksum = page.RequireChecksum ?? false,
			WorkspacePath = opOptions.WorkspacePath,
			ConfirmCustomComponents = page.ConfirmCustomComponents
		};
		(string metaFilePath, bool refreshBaseline, string baselineWarning) =
			pageBaselineGuard.TryArm(updateOptions, opOptions.OutputDirectory);
		return (metaFilePath, refreshBaseline, baselineWarning, updateOptions);
	}

	private PageSyncPageResult VerifySavedPage(
		PageSyncPageInput page,
		PageSyncOperationOptions opOptions,
		PageUpdateResponse updateResponse,
		PageSyncValidationResult validationResult,
		string savedBody) {
		PageGetOptions getOptions = new() { SchemaName = page.SchemaName };
		opOptions.GetCommand.TryGetPage(getOptions, out PageGetResponse getResponse);
		if (!getResponse.Success) {
			return new PageSyncPageResult {
				SchemaName = page.SchemaName,
				Success = false,
				BodyLength = updateResponse.BodyLength,
				Validation = validationResult,
				Error = $"Page saved but verification failed: {getResponse.Error}",
				ConfirmedCustomComponents = updateResponse.ConfirmedCustomComponents,
				ConflictCheck = updateResponse.ConflictCheck,
				ConflictGuarantee = updateResponse.ConflictGuarantee
			};
		}
		// The network read-back is already in hand, so the publication below holds the schema gate over
		// the two local writes and nothing else.
		(string? verifiedBodyFile, string? metaWarning) = PublishVerifiedReadBack(
			page.SchemaName, opOptions.OutputDirectory, opOptions.EnvironmentName, getResponse);
		if (metaWarning != null) {
			validationResult = AppendCommandWarnings(validationResult, [metaWarning]);
		}
		// GH-1752: the read-back may have resolved the page only by skipping an operation the platform rejects
		// (for example one inherited from a parent schema); the save succeeded, but the page does not render.
		validationResult = AppendCommandWarnings(validationResult, getResponse.Warnings);
		return new PageSyncPageResult {
			SchemaName = page.SchemaName,
			Success = true,
			BodyLength = updateResponse.BodyLength,
			Validation = validationResult,
			ResourcesRegistered = updateResponse.ResourcesRegistered,
			ResourcesUpdated = updateResponse.ResourcesUpdated,
			ConfirmedCustomComponents = updateResponse.ConfirmedCustomComponents,
			ConflictCheck = updateResponse.ConflictCheck,
			ConflictGuarantee = updateResponse.ConflictGuarantee,
			Page = getResponse.Page,
			VerifiedBodyFile = verifiedBodyFile,
			Digest = PageWriteDigest.TryBuild(savedBody ?? page.Body, appendMode: false, opOptions.Validate,
				checksum: updateResponse.NewChecksum)
		};
	}

	// Publishes the verified read-back: body.js and the meta.json baseline captured from the SAME read.
	//
	// The two files are written under ONE gate acquisition, because they are one unit of meaning — a
	// baseline describes the body sitting beside it. Taking the gate twice left a window between them,
	// and get-page (worker-routed, stage-6 cohort) publishes by SWAPPING the whole schema directory: a
	// concurrent get-page winning that window replaced the tree, and the meta write then landed a
	// baseline derived from THIS call's read into ANOTHER generation's directory. The result is the
	// state the baseline exists to prevent — a stale or false conflict on the next update-page.
	//
	// The gate covers the two local writes and nothing else. The network read-back is already complete
	// when this is called (see VerifySavedPage); holding an interprocess lock across a Creatio round
	// trip would serialise unrelated callers on network latency, which is exactly what
	// IInterprocessFileGate's remarks forbid.
	private (string? BodyFile, string? MetaWarning) PublishVerifiedReadBack(
		string schemaName, string? outputDirectory, string? environmentName, PageGetResponse getResponse) {
		string body = getResponse.Raw?.Body;
		if (body is null) {
			return (null, null);
		}
		// H1: reading the process-global cwd to anchor output must serialize against the workspace tools
		// that PIN cwd, else a concurrent tenant's cwd pin could place this page under the wrong root.
		// This runs while ExecuteSyncBatch holds the per-tenant lock, so the ordering is per-tenant →
		// CwdLock (never the reverse) — no deadlock. It also stays OUTSIDE the schema gate below, so the
		// lock order is per-tenant → CwdLock → schema gate, matching PageFileWriter; taking CwdLock while
		// holding the schema gate would introduce the opposite order in the same codebase.
		string anchor;
		lock (McpToolExecutionLock.CwdLock) {
			anchor = PageOutputDirectoryResolver.ResolveAnchor(
				fileSystem,
				fileSystem.Directory.GetCurrentDirectory(),
				Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
				ClioRuntimePaths.Home,
				outputDirectory);
		}
		string rootDir = fileSystem.Path.Combine(anchor, ".clio-pages");
		string schemaDir = PageBaselineStore.ResolveSchemaDirectory(fileSystem, rootDir, schemaName);
		string bodyFile = fileSystem.Path.Combine(schemaDir, "body.js");
		string metaFile = fileSystem.Path.Combine(schemaDir, "meta.json");
		// Before the gate, because taking it creates `.locks` and opens the lock file; again under it, right
		// before the writes. A link below the output directory skips the read-back with a WARNING, not a
		// failure: the save already landed on the server, and a failed page invites a second save or a force.
		if (!PageTreeFiles.TryRefuseLinks(fileSystem, anchor, schemaName, out string reason)) {
			return (null, ReadBackNotWritten(reason));
		}
		bool bodyWritten = false;
		// H-1: the verify read-back rewrites files a concurrent clio process may be reading, so the
		// directory-create and both writes run under the schema's interprocess gate.
		string? metaWarning = RunUnderSchemaGate(rootDir, schemaName, () => {
			if (!PageTreeFiles.TryRefuseLinks(fileSystem, anchor, schemaName, out string reasonUnderGate)) {
				return ReadBackNotWritten(reasonUnderGate);
			}
			fileSystem.Directory.CreateDirectory(schemaDir);
			// A failed body write is the page's failure (it propagates out of the gate to SyncSinglePage's
			// catch); a failed meta write is only a warning, because the save it describes already landed.
			PageTreeFiles.WriteFileAtomically(fileSystem, bodyFile, body);
			bodyWritten = true;
			return WriteFreshMeta(metaFile, schemaName, environmentName, getResponse);
		});
		return (bodyWritten ? bodyFile : null, metaWarning);
	}

	private static string ReadBackNotWritten(string reason) =>
		$"The page was saved and verified, but the read-back was not written to .clio-pages: {reason} "
		+ "The conflict baseline was not updated, so the next save of this page may report a conflict that is "
		+ "not real; remove the link or fix the access to the path named above, then re-run get-page.";

	// FR-13: the verify read-back already rewrites body.js; without also rewriting meta.json the
	// stored baseline would keep the PRE-save checksum and the next write would false-conflict.
	// The fresh meta carries the page metadata and the baseline captured by the verify get-page.
	//
	// This is the FOURTH meta.json read-modify-write in clio (after PageBaselineStore's read, refresh and
	// delete) and the one the earlier design notes omitted: the read below feeds the merge that produces
	// the bytes written, so read and write must stay inside one gate acquisition — the caller's, which is
	// already held here. Splitting them would leave exactly the lost-merge window the gate exists to
	// close. The gate admits the nested gated read on the same thread rather than deadlocking on it.
	private string? WriteFreshMeta(
		string metaFile, string schemaName, string? environmentName, PageGetResponse getResponse) {
		try {
			string fetchedAt = DateTime.UtcNow.ToString("o");
			PageBaselineInfo baseline = BuildBaseline(schemaName, environmentName, getResponse.Editable, fetchedAt);
			// Preserve the environment identity (e.g. a URI-mode EnvironmentUri) captured by a prior
			// write so the verify rewrite stays byte-compatible with the update-page baseline and does
			// not silently disarm conflict detection for a later URI-mode update-page.
			baseline = PageBaselineStore.MergeEnvironmentIdentity(
				baseline, PageBaselineStore.TryReadBaseline(fileSystem, fileGate, metaFile, out _));
			PageBaselineStore.WriteMetaAtomically(fileSystem, metaFile, new PageMetaFileModel {
				FetchedAt = fetchedAt,
				Page = getResponse.Page,
				Baseline = baseline
			});
			return null;
		} catch (Exception ex) {
			// The verified save has already landed on the server, so this can only be a warning — but it
			// must be a visible one: the stored baseline now trails the server checksum. Caught INSIDE the
			// gate so the body write that already succeeded stands and the page result stays a success.
			return $"The page was saved and verified, but its conflict baseline '{metaFile}' could not be "
				+ $"rewritten from the verified read-back ({ex.Message}). The next save of this page may report a "
				+ "conflict that is not real; re-run get-page to recapture the baseline.";
		}
	}

	// Runs a .clio-pages disk touch under the schema's interprocess sentinel. A null gate (only in test
	// instantiations that predate it) degrades to the direct, pre-gate write.
	private T RunUnderSchemaGate<T>(string? clioPagesRootDir, string schemaName, Func<T> action) {
		string? lockFilePath = fileGate is null
			? null
			: PageBaselineStore.ResolveSchemaLockFilePath(fileSystem, clioPagesRootDir, schemaName);
		return lockFilePath is null ? action() : fileGate.Enter(lockFilePath, action);
	}

	private void RunUnderSchemaGate(string? clioPagesRootDir, string schemaName, Action action) =>
		RunUnderSchemaGate(clioPagesRootDir, schemaName, () => {
			action();
			return true;
		});

	private static PageBaselineInfo BuildBaseline(
		string schemaName,
		string? environmentName,
		PageEditableSchemaInfo editableSchema,
		string capturedAt) {
		if (editableSchema is null) {
			return null;
		}
		return new PageBaselineInfo {
			SchemaName = schemaName,
			EnvironmentName = string.IsNullOrWhiteSpace(environmentName) ? null : environmentName,
			EditableSchemaExists = editableSchema.EditableSchemaExists,
			EditableSchemaUId = editableSchema.EditableSchemaUId,
			Checksum = editableSchema.Checksum,
			ModifiedOn = editableSchema.ModifiedOn,
			CapturedAt = capturedAt
		};
	}

	private static IReadOnlyList<string> GetLintWarningMessages(IReadOnlyList<PageBodyLintFinding> findings) =>
		findings
			.Where(f => f.Severity == LintSeverity.Warning)
			.Select(PageBodyAstLinter.FormatFinding)
			.ToArray();

	/// <summary>
	/// Runs the deterministic content-validation chain for one page body.
	/// </summary>
	/// <param name="body">The page body being saved.</param>
	/// <param name="resources">The page's <c>resources</c> argument.</param>
	/// <param name="persistedResourceKeysProvider">
	/// Supplies the resource keys already persisted on the target schema. Invoked ONLY for an unresolved
	/// label-resource rejection or an unresolved widget-caption binding — the verdicts a persisted key can
	/// change — so a clean body never pays the round-trip. Pass <see langword="null"/> from a caller that must
	/// stay offline; that only makes the verdict stricter.
	/// </param>
	/// <returns>The per-page validation envelope.</returns>
	private static PageSyncValidationResult ValidateBody(
		string body, string? resources,
		Func<IReadOnlySet<string>>? persistedResourceKeysProvider = null) {
		SchemaValidationResult markerResult = SchemaValidationService.ValidateMarkerIntegrity(body);
		// The legacy brace-counter ValidateJsSyntax is intentionally NOT
		// called here. Every web body reaching this method already parsed
		// through Acornima in BuildPrePassEntry — the deterministic syntax
		// gate is the active source of truth for JS syntax on this path,
		// and the brace counter can no longer fail (its only possible
		// rejections — empty body, unbalanced braces — are caught upstream
		// by the syntax gate or by the markers validator). Same justification
		// as PageValidateTool.Validate (see comment at its post-Acornima
		// branch). JsSyntaxOk is reported true unconditionally in
		// BuildValidationResult below.
		SchemaValidationResult contentResult = GetContentValidationResult(body, markerResult);
		Dictionary<string, string>? explicitResources = TryParseExplicitResources(resources, contentResult);
		// ONE entry point for both label-resource validators, exactly as update-page and the command-level
		// gate use: a key already stored in the schema's localizableStrings resolves at runtime whether or
		// not this call repeats it in `resources`, and validating against `resources` alone rejected the
		// second and every later save of the same page (issues #1320, #1464).
		(SchemaValidationResult fieldResult, SchemaValidationResult insertSelfConsistencyResult) =
			RunFieldLabelResourceValidation(
				contentResult, body, explicitResources, persistedResourceKeysProvider);
		// The same provider resolves widget captions: a key the schema already stores or inherits is not a
		// dangling binding just because this call does not repeat it in `resources` (issue #1740).
		SchemaValidationResult widgetCaptionResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateInsertedWidgetCaptionResources(
				body, explicitResources, persistedResourceKeysProvider));
		SchemaValidationResult localizableTextResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateLocalizableTextLiterals(body));
		SchemaValidationResult handlerResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateHandlerStructure(body));
		SchemaValidationResult validatorBindingResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateValidatorControlBindings(body));
		SchemaValidationResult validatorPlacementResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateValidatorBindingPlacement(body));
		SchemaValidationResult validatorBindingShapeResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateValidatorBindingShape(body));
		SchemaValidationResult validatorParamResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateValidatorParamResourceBindings(body));
		SchemaValidationResult standardValidatorResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateStandardValidatorUsage(body));
		SchemaValidationResult validatorParamCompletenessResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateCustomValidatorParamCompleteness(body));
		SchemaValidationResult validatorFactoryShapeResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateCustomValidatorFactoryShape(body));
		SchemaValidationResult converterDeclResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateConverterDeclarations(body));
		SchemaValidationResult converterFunctionShapeResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateConverterFunctionShape(body));
		SchemaValidationResult validatorDeclResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateValidatorDeclarations(body));
		SchemaValidationResult bindingResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateColumnBindings(body));
		SchemaValidationResult schemaDepsResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateSchemaDepsCompleteness(body));
		SchemaValidationResult contextAwaitResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateContextAccessAwait(body));
		SchemaValidationResult gridSelectionResult = RunContentValidation(
			contentResult, () => SchemaValidationService.ValidateGridSelectionWriteBack(body));
		List<string> errors = CollectErrors(
			markerResult,
			contentResult,
			fieldResult,
			insertSelfConsistencyResult,
			localizableTextResult,
			handlerResult,
			validatorBindingResult,
			validatorPlacementResult,
			validatorBindingShapeResult,
			validatorParamResult,
			standardValidatorResult,
			validatorParamCompletenessResult,
			validatorFactoryShapeResult,
			converterDeclResult,
			converterFunctionShapeResult,
			validatorDeclResult);
		List<string> warnings = CollectWarnings(fieldResult, bindingResult, schemaDepsResult, contextAwaitResult,
			gridSelectionResult);
		// Widget-caption resolvability is a PRE-FLIGHT heuristic here (body, `resources`, and the schema's stored
		// and inherited keys when a provider is given); surface it as a warning. The authoritative hard gate runs
		// at save time via TryUpdatePage.
		if (!widgetCaptionResult.IsValid) {
			warnings.AddRange(widgetCaptionResult.Errors);
		}
		bool contentOk = IsContentValidationSuccessful(
			contentResult,
			fieldResult,
			insertSelfConsistencyResult,
			localizableTextResult,
			handlerResult,
			validatorBindingResult,
			validatorPlacementResult,
			validatorBindingShapeResult,
			validatorParamResult,
			standardValidatorResult,
			validatorParamCompletenessResult,
			validatorFactoryShapeResult,
			converterDeclResult,
			converterFunctionShapeResult,
			validatorDeclResult);
		return BuildValidationResult(markerResult, contentOk, errors, warnings);
	}

	private static SchemaValidationResult GetContentValidationResult(
		string body,
		SchemaValidationResult markerResult) =>
		markerResult.IsValid
			? SchemaValidationService.ValidateMarkerContent(body)
			: new SchemaValidationResult { IsValid = true };

	private static Dictionary<string, string>? TryParseExplicitResources(
		string? resources,
		SchemaValidationResult contentResult) {
		if (!contentResult.IsValid) {
			return null;
		}

		if (SchemaValidationService.TryParseResources(resources, out Dictionary<string, string>? explicitResources, out _)) {
			return explicitResources;
		}

		contentResult.IsValid = false;
		contentResult.Errors.Add("resources must be a valid JSON object string");
		return null;
	}

	/// <summary>
	/// Runs the two label-resource-aware field validators through their shared entry point, honouring the
	/// same "only when the content chain is still clean" gate as every other check in this chain.
	/// </summary>
	private static (SchemaValidationResult StandardFields, SchemaValidationResult InsertedFields)
		RunFieldLabelResourceValidation(
			SchemaValidationResult contentResult,
			string body,
			IReadOnlyDictionary<string, string>? explicitResources,
			Func<IReadOnlySet<string>>? persistedResourceKeysProvider) =>
		contentResult.IsValid
			? SchemaValidationService.ValidateFieldLabelResources(
				body, explicitResources, persistedResourceKeysProvider)
			: (new SchemaValidationResult { IsValid = true }, new SchemaValidationResult { IsValid = true });

	private static SchemaValidationResult RunContentValidation(
		SchemaValidationResult contentResult,
		Func<SchemaValidationResult> validation) =>
		contentResult.IsValid
			? validation()
			: new SchemaValidationResult { IsValid = true };

	private static bool IsContentValidationSuccessful(params SchemaValidationResult[] results) =>
		results.All(result => result.IsValid);

	private static List<string> CollectErrors(params SchemaValidationResult[] results) {
		var errors = new List<string>();
		foreach (SchemaValidationResult result in results) {
			if (!result.IsValid) {
				errors.AddRange(result.Errors);
			}
		}

		return errors;
	}

	private static List<string> CollectWarnings(
		SchemaValidationResult fieldResult,
		SchemaValidationResult bindingResult,
		SchemaValidationResult schemaDepsResult,
		SchemaValidationResult contextAwaitResult,
		SchemaValidationResult gridSelectionResult) {
		var warnings = new List<string>();
		if (fieldResult.Warnings.Count > 0) {
			warnings.AddRange(fieldResult.Warnings);
		}

		if (!bindingResult.IsValid) {
			warnings.AddRange(bindingResult.Errors);
		}

		if (schemaDepsResult.Warnings.Count > 0) {
			warnings.AddRange(schemaDepsResult.Warnings);
		}

		if (contextAwaitResult.Warnings.Count > 0) {
			warnings.AddRange(contextAwaitResult.Warnings);
		}

		warnings.AddRange(gridSelectionResult.Warnings);

		return warnings;
	}

	private static PageSyncValidationResult AppendCommandWarnings(
		PageSyncValidationResult validation, IReadOnlyList<string> commandWarnings) {
		if (commandWarnings == null || commandWarnings.Count == 0) {
			return validation;
		}
		var warnings = new List<string>();
		if (validation?.Warnings != null) {
			warnings.AddRange(validation.Warnings);
		}
		warnings.AddRange(commandWarnings);
		return new PageSyncValidationResult {
			MarkersOk = validation?.MarkersOk ?? true,
			JsSyntaxOk = validation?.JsSyntaxOk ?? true,
			ContentOk = validation?.ContentOk ?? true,
			Errors = validation?.Errors,
			Warnings = warnings
		};
	}

	private static PageSyncValidationResult BuildValidationResult(
		SchemaValidationResult markerResult,
		bool contentOk,
		List<string> errors,
		List<string> warnings) =>
		new() {
			MarkersOk = markerResult.IsValid,
			// Acornima already parsed the body successfully in BuildPrePassEntry
			// before this method runs, so JS syntax is true unconditionally on
			// this path. The dead brace-counter ValidateJsSyntax call was
			// removed (mirrors PageValidateTool.BuildResult).
			JsSyntaxOk = true,
			ContentOk = contentOk,
			Errors = errors.Count > 0 ? errors : null,
			Warnings = warnings.Count > 0 ? warnings : null
		};
}

/// <summary>
/// Top-level arguments for the <c>sync-pages</c> MCP tool.
/// </summary>
public sealed record PageSyncArgs(
	// FR-05a: conditionally required — forbidden under authorized HTTP credential passthrough (the header
	// carries the tenant), required/resolvable otherwise via ToolCommandResolver.ResolveSettingsAndKey's
	// existing EnvironmentResolutionException throw. [Required] is intentionally NOT applied here so a
	// header-only passthrough call is not rejected at pre-tool MCP schema binding (mirrors PageUpdateArgs).
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	string? EnvironmentName,

	[property: JsonPropertyName("pages")]
	[property: Description("Pages to update")]
	[property: Required]
	IEnumerable<PageSyncPageInput> Pages,

	[property: JsonPropertyName("validate")]
	[property: Description("Toggle for the content-validation chain (field bindings, validator/converter/handler shape, mobile AMD/shape rules, etc.) on BOTH the tool-level pass and the command-level pass. Default: true. The structural floor ALWAYS runs regardless of this flag — the deterministic JavaScript syntax parser, the AST lint pass, replace-mode marker integrity, and the mobile JSON-object check enforce the page-loadability floor, so an opt-out for those is intentionally not provided. New custom mobile components also need confirm-custom-components regardless of this flag. This flag and force are orthogonal - one gates content checks, the other the baseline/conflict guard - so they can be combined; the response then carries a warning that both are relaxed.")]
	bool? Validate = null,

	[property: JsonPropertyName("verify")]
	[property: Description("Read back each page after saving to confirm the update. Default: false")]
	bool? Verify = null,

	[property: JsonPropertyName("output-directory")]
	[property: Description("Optional. Directory to anchor verified-page .clio-pages output under — typically your project/workspace root. When omitted, the workspace root is auto-detected by walking up for .clio/workspaceSettings.json; if running from the home directory with no workspace found, output falls back to the clio home root rather than $HOME. Only relevant when verify=true.")]
	string? OutputDirectory = null,

	[property: JsonPropertyName("workspace-path")]
	[property: Description(McpToolDescriptions.MobileWorkspacePath)]
	string? WorkspacePath = null
) {
	/// <summary>Fields that match no argument; <see cref="PageToolArguments"/> refuses them.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// A single page input for the <c>sync-pages</c> tool.
/// </summary>
public sealed record PageSyncPageInput(
	[property: JsonPropertyName("schema-name")]
	[property: Description("Freedom UI page schema name")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("body")]
	[property: Description("Full JavaScript page body — read from body.js returned by get-page")]
	[property: Required]
	string Body,

	[property: JsonPropertyName("resources")]
	[property: Description(McpToolDescriptions.PageResources + McpToolDescriptions.PageResourcesAdditive)]
	string? Resources = null,
	[property: JsonPropertyName("optional-properties")]
	[property: Description("JSON array of {key, value} objects to merge into schema optionalProperties")]
	string? OptionalProperties = null,
	[property: JsonPropertyName("force")]
	[property: Description("Skip the external-modification (checksum) conflict check for THIS page and deliberately overwrite out-of-band changes. Set true ONLY after the user explicitly confirms overwriting changes made outside this session. Default: false")]
	bool? Force = null,
	[property: JsonPropertyName("checksum")]
	[property: Description("Optional. The `editable.checksum` from the get-page this page's edit is based on. It becomes the authoritative conflict baseline for THIS page; pass it on every save that follows a get-page. Re-sending a conflict response's `actualChecksum` here is NOT a resolution - it is equivalent to force=true and needs the same explicit user confirmation.")]
	string? Checksum = null,
	[property: JsonPropertyName("require-checksum")]
	[property: Description("Optional, default false. Make the conflict check mandatory: a save with no checksum baseline (no `checksum` and no applicable .clio-pages baseline) or a schema whose server checksum is blank is refused with `conflict: true` (`conflict-details.reason` `checksum-missing` / `checksum-unavailable`) instead of saving with `conflict-check: not-applied`, and the checksum is read again immediately before the save request. NOT atomic: Creatio's designer save takes no precondition, so an edit landing in the last round trip before the save is still overwritten. A saved page reports the guarantee it got in `conflict-guarantee` (`recheck-before-save`, or `absence-checked` when it created a new replacing schema). Cannot be combined with the per-page force=true.")]
	bool? RequireChecksum = null,
	[property: JsonPropertyName("confirm-custom-components")]
	[property: Description(McpToolDescriptions.ConfirmCustomComponents)]
	IReadOnlyList<string>? ConfirmCustomComponents = null
) {
	/// <summary>Fields that match no argument; <see cref="PageToolArguments"/> refuses them.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Response from the <c>sync-pages</c> MCP tool.
/// </summary>
public sealed class PageSyncResponse {

	[JsonPropertyName("success")]
	public bool Success { get; init; }

	[JsonPropertyName("pages")]
	public IReadOnlyList<PageSyncPageResult> Pages { get; init; } = [];
}

/// <summary>
/// Result for a single page in a <c>sync-pages</c> response.
/// </summary>
public sealed class PageSyncPageResult {

	[JsonPropertyName("schema-name")]
	public string SchemaName { get; init; }

	[JsonPropertyName("success")]
	public bool Success { get; init; }

	[JsonPropertyName("body-length")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int BodyLength { get; init; }

	/// <summary>
	/// The page's validation and its warnings. Settable so a check that runs after the batch, such as the saved list
	/// settings check (APD-21135), can add the warning that it could not run.
	/// </summary>
	[JsonPropertyName("validation")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PageSyncValidationResult Validation { get; set; }

	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Error { get; init; }

	/// <summary>What the site itself answered to this page's failed save; see <see cref="Clio.Common.SiteResponse"/>.</summary>
	[JsonPropertyName("site-response")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[System.ComponentModel.Description("What the Creatio site itself answered to this page's failed save: status, and its own message and code when the body carries them. Absent on success and when no HTTP response exists.")]
	public SiteResponse SiteResponse { get; init; }

	/// <summary>Beside <see cref="SiteResponse"/>: whether the refusal proves this page's save applied nothing.</summary>
	[JsonPropertyName("diagnostic")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[System.ComponentModel.Description("Present beside site-response. side-effect is none only when the site refused this page's save without processing it (HTTP 405, 413, 414 or 415 with an empty, page or plain-text body, not re-sent or redirected; never a 401 or 403); the save is the only write for a page, so nothing was applied to it. Otherwise unknown.")]
	public DataWriteDiagnostic Diagnostic { get; init; }

	[JsonPropertyName("resources-registered")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int ResourcesRegistered { get; init; }

	/// <summary>
	/// Number of keys already stored on the schema whose en-US value this save changed; omitted when zero.
	/// </summary>
	[JsonPropertyName("resources-updated")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int ResourcesUpdated { get; init; }

	/// <summary>
	/// After a save that landed: the custom (<c>usr.*</c>) component types that the save added to the mobile page and
	/// <c>confirm-custom-components</c> listed; omitted when none were.
	/// </summary>
	[JsonPropertyName("confirmed-custom-components")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> ConfirmedCustomComponents { get; init; }

	[JsonPropertyName("page")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PageMetadataInfo Page { get; init; }

	[JsonPropertyName("verified-body-file")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string VerifiedBodyFile { get; init; }

	/// <summary>
	/// After a save that landed: the owners whose saved layout of a list on this page the save left broken or on the
	/// columns it replaced (APD-21135). Absent when it names nobody; a check that could not run is a validation warning.
	/// </summary>
	[JsonPropertyName("saved-list-settings")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SavedListSettingsReport SavedListSettings { get; set; }

	/// <summary>
	/// The post-write digest (ENG-103023): the components this page's save wrote and whether content validation
	/// passed. Present on a saved page only.
	/// </summary>
	[JsonPropertyName("digest")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PageWriteDigest Digest { get; init; }

	/// <summary>
	/// <c>true</c> when this page's save was blocked because the schema was modified outside the
	/// current agent session (external-modification conflict). Other pages in the batch are
	/// unaffected.
	/// </summary>
	[JsonPropertyName("conflict")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool Conflict { get; init; }

	/// <summary>
	/// Whether this page's save was checked for changes made outside the current session: <c>applied</c> or
	/// <c>not-applied</c>. Same meaning as <c>update-page</c>'s <c>conflictCheck</c>; omitted when the save
	/// failed before its target was resolved.
	/// </summary>
	[JsonPropertyName("conflict-check")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string ConflictCheck { get; init; }

	/// <summary>
	/// The concurrency guarantee a <c>require-checksum</c> save of this page got. Same meaning as
	/// <c>update-page</c>'s <c>conflictGuarantee</c>; omitted when <c>require-checksum</c> was not set or the
	/// save failed.
	/// </summary>
	[JsonPropertyName("conflict-guarantee")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string ConflictGuarantee { get; init; }

	/// <summary>Conflict details when <see cref="Conflict"/> is <c>true</c>.</summary>
	[JsonPropertyName("conflict-details")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public PageConflictDetails ConflictDetails { get; init; }
}

/// <summary>
/// Client-side validation result for a page body.
/// </summary>
public sealed class PageSyncValidationResult {

	[JsonPropertyName("markers-ok")]
	public bool MarkersOk { get; init; }

	[JsonPropertyName("js-syntax-ok")]
	public bool JsSyntaxOk { get; init; }

	[JsonPropertyName("content-ok")]
	public bool ContentOk { get; init; }

	[JsonPropertyName("errors")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> Errors { get; init; }

	[JsonPropertyName("warnings")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> Warnings { get; init; }
}
