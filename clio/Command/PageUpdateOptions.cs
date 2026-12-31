namespace Clio.Command {
	using System;
	using System.Collections.Generic;
	using System.Diagnostics.CodeAnalysis;
	using System.Globalization;
	using System.IO;
	using System.Linq;
	using Clio.Command.Filters;
	using Clio.Command.McpServer;
	using Clio.Command.MobileModules;
	using Clio.Common;
	using CommandLine;
	using Newtonsoft.Json;
	using Newtonsoft.Json.Linq;

	/// <summary>
	/// Options for the <c>update-page</c> command.
	/// </summary>
	[Verb("update-page", Aliases = ["page-update"], HelpText = "Update Freedom UI page schema body")]
	public class PageUpdateOptions : EnvironmentOptions
	{
		/// <summary>
		/// Gets or sets the page schema name to update.
		/// </summary>
		[Option("schema-name", Required = true, HelpText = "Page schema name")]
		public string SchemaName { get; set; }

		/// <summary>
		/// Gets or sets the full raw JavaScript body to save.
		/// </summary>
		[Option("body", Required = false, HelpText = "New JSON body content (inline)")]
		public string Body { get; set; }

		/// <summary>
		/// Gets or sets path to a file containing the new body. Alternative to --body.
		/// </summary>
		[Option("body-file", Required = false, HelpText = "Path to a file containing the new body. Alternative to --body.")]
		public string? BodyFile { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the command should validate without saving.
		/// </summary>
		[Option("dry-run", Required = false, HelpText = "Validate only, don't save")]
		public bool DryRun { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the MCP page-body validation chain should run.
		/// </summary>
		/// <remarks>
		/// The MCP adapter owns this escape hatch; the CLI command does not expose it as an option.
		/// JavaScript syntax and AST loadability checks remain mandatory when validation is disabled.
		/// </remarks>
		public bool Validate { get; set; } = true;

		/// <summary>
		/// Gets or sets the explicit resource captions used for <c>#ResourceString(key)#</c> macros.
		/// </summary>
		[Option("resources", Required = false, HelpText = "JSON object of resource key-value pairs for #ResourceString(key)# macros")]
		public string Resources { get; set; }

		/// <summary>
		/// Gets or sets the optional properties to merge into the schema, as a JSON array of {key, value} objects.
		/// </summary>
		[Option("optional-properties", Required = false, HelpText = "JSON array of {key, value} objects to merge into schema optionalProperties")]
		public string? OptionalProperties { get; set; }

		/// <summary>
		/// Gets or sets the resource keys to remove from the editable schema's own <c>localizableStrings</c>, as a
		/// JSON array of key strings. Requires <see cref="ExpectedChecksum"/> and refuses <see cref="Force"/>, so the
		/// removal is always guarded by the page checksum (ENG-108459).
		/// </summary>
		[Option("remove-resources", Required = false, HelpText = "JSON array of resource keys to remove from the page's own localizableStrings; requires --expected-checksum")]
		public string? RemoveResources { get; set; }

		/// <summary>
		/// Gets or sets the parsed <see cref="RemoveResources"/> keys. Set by the input validation of the command.
		/// </summary>
		internal IReadOnlyList<string> RemoveResourceKeys { get; set; } = [];

		/// <summary>
		/// Gets or sets the page parameters to add, or to change the caption or required flag of, as a JSON array of
		/// <c>{name, type, entitySchemaName?, caption?, required?}</c> objects. Parameters it does not name stay as
		/// they are.
		/// </summary>
		[Option("page-parameters", Required = false, HelpText = "JSON array of {name, type, entitySchemaName?, caption?, required?} page parameters to add or update; bind them as PageParameters.<name>")]
		public string? PageParameters { get; set; }

		/// <summary>
		/// Gets or sets the parsed <see cref="PageParameters"/>. Set by the input validation of the command.
		/// </summary>
		internal IReadOnlyList<PageParameterSpec> RequestedPageParameters { get; set; } = [];

		/// <summary>
		/// Gets or sets the write mode. <c>replace</c> (default) saves the provided body verbatim.
		/// <c>append</c> merges the provided body fragment with the current schema body on the server,
		/// including converters and validators by type key with incoming entries winning, and module imports by name.
		/// </summary>
		[Option("mode", Required = false, HelpText = "Write mode: 'replace' (default) or 'append' (merge diffs, handlers, converters, validators, and module imports with the existing body)")]
		public string? Mode { get; set; }

		/// <summary>
		/// Optional explicit design package UId override. When set, bypasses
		/// <c>GetDesignPackageUId</c> and saves the replacing schema into the specified package.
		/// Use this when multiple apps replace the same platform page and the automatic resolution
		/// picks the wrong app.
		/// </summary>
		[Option("target-package-uid", Required = false, HelpText = "Explicit target package UId for the replacing schema (overrides automatic design-package resolution)")]
		public string? TargetPackageUId { get; set; }

		/// <summary>
		/// Optional explicit schema UId to save into directly. When set, bypasses hierarchy resolution
		/// entirely — <c>update-page</c> loads the schema by this UId, applies the body (or appends to
		/// it when <c>mode</c> is <c>append</c>), and saves. Use this when the page name is replaced by
		/// multiple apps and you already know the exact schema UId (for example, obtained via
		/// <c>list-pages</c>) of the replacement you want to modify.
		/// </summary>
		[Option("target-schema-uid", Required = false, HelpText = "Explicit schema UId to save into (bypasses hierarchy resolution)")]
		public string? TargetSchemaUId { get; set; }

		/// <summary>
		/// Gets or sets the baseline <c>SysSchema.Checksum</c> of the editable schema. When set,
		/// the save is blocked with a structured conflict when the server-side checksum differs —
		/// i.e. the schema was modified outside the current session.
		/// </summary>
		[Option("expected-checksum", Required = false, HelpText = "Baseline SysSchema checksum of the editable schema; blocks the save with a conflict when the server value differs")]
		public string? ExpectedChecksum { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the external-modification check is skipped,
		/// deliberately overwriting any out-of-band changes.
		/// </summary>
		[Option("force", Required = false, HelpText = "Skip the external-modification check and deliberately overwrite")]
		public bool Force { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the save must be checked against a checksum. When set, a save
		/// with no baseline (neither an expected checksum nor a recorded "no editable schema yet" baseline) and a
		/// schema whose server-side <c>SysSchema.Checksum</c> is blank are refused with a conflict instead of
		/// being let through unchecked, and the checksum is read again immediately before the save request.
		/// Cannot be combined with <see cref="Force"/>.
		/// </summary>
		/// <remarks>
		/// The Creatio designer save (<c>ClientUnitSchemaDesignerService/SaveSchema</c>) takes no precondition,
		/// so no save is atomic with its check. The re-read narrows the remaining window to the time between
		/// that read and the server applying the save (one request round trip); a save landing inside that window
		/// is still overwritten.
		/// </remarks>
		[Option("require-checksum", Required = false, HelpText = "Refuse the save with a conflict when no checksum baseline is available or the server checksum is blank, and re-check the checksum immediately before saving. Cannot be combined with --force")]
		public bool RequireChecksum { get; set; }

		/// <summary>
		/// Gets or sets the UId of the layer a new replacing schema replaces. Together with
		/// <see cref="ParentPackageName"/>, <see cref="ParentChecksum"/> and <see cref="TargetPackageUId"/> it turns the
		/// write into a guarded create (ENG-109662): the replacing schema is created in the target package only while
		/// the top layer of the page, as seen from that package, is still this layer with this checksum; otherwise the
		/// write is refused and nothing is created. A target package that already holds a layer of the page is refused.
		/// </summary>
		[Option("parent-schema-uid", Required = false, HelpText = "Guarded create: UId of the layer the new replacing schema replaces. Needs --parent-package-name, --parent-checksum and --target-package-uid")]
		public string? ParentSchemaUId { get; set; }

		/// <summary>Gets or sets the package of the replaced layer. See <see cref="ParentSchemaUId"/>.</summary>
		[Option("parent-package-name", Required = false, HelpText = "Guarded create: package that stores the replaced layer")]
		public string? ParentPackageName { get; set; }

		/// <summary>
		/// Gets or sets the <c>SysSchema.Checksum</c> the replaced layer must still have. A blank or unreadable stored
		/// checksum refuses the create. See <see cref="ParentSchemaUId"/>.
		/// </summary>
		[Option("parent-checksum", Required = false, HelpText = "Guarded create: SysSchema checksum the replaced layer must still have; a blank or unreadable checksum refuses the create")]
		public string? ParentChecksum { get; set; }

		/// <summary>
		/// Gets or sets the clio workspace whose module manifests declare the custom (<c>usr.*</c>) elements of a mobile
		/// page. Blank searches from the current directory upwards.
		/// </summary>
		[Option("workspace-path", Required = false, HelpText = "Mobile pages: the clio workspace whose module-manifest.json files declare the custom (usr.*) components. Default: searched from the current directory upwards")]
		public string? WorkspacePath { get; set; }

		/// <summary>
		/// Gets or sets the custom (<c>usr.*</c>) component types that the user agreed to add to the mobile page. A new
		/// type that is not listed refuses the save.
		/// </summary>
		[Option("confirm-custom-components", Required = false, Separator = ',', HelpText = "Mobile pages: comma-separated custom (usr.*) component types that you agree to add to the page. A new type that is not listed is not saved")]
		public IEnumerable<string>? ConfirmCustomComponents { get; set; }

		/// <summary>Gets a value indicating whether the write is a guarded create (<see cref="ParentSchemaUId"/>).</summary>
		internal bool HasParentGuard => ParentSchemaUId is not null || ParentPackageName is not null || ParentChecksum is not null;

		/// <summary>
		/// Gets or sets the editable schema UId recorded in the baseline. MCP-internal: populated
		/// from <c>.clio-pages/{schema}/meta.json</c> by the MCP layer; not exposed as a CLI option
		/// because it only makes sense together with the on-disk baseline.
		/// </summary>
		public string? ExpectedSchemaUId { get; set; }

		/// <summary>
		/// Gets or sets a value indicating that the baseline recorded NO editable schema (a write
		/// was expected to create a new replacing schema). MCP-internal — see
		/// <see cref="ExpectedSchemaUId"/>.
		/// </summary>
		public bool ExpectedSchemaAbsent { get; set; }

		/// <summary>
		/// Gets or sets the design package the <see cref="ExpectedSchemaAbsent"/> marker was recorded for: the
		/// <c>meta.json</c> <c>page.designPackageUId</c> that <c>get-page</c> resolved. MCP-internal.
		/// </summary>
		/// <remarks>
		/// An absence marker says only that THIS package had no editable schema when the agent read the page.
		/// Under <see cref="RequireChecksum"/> a save whose resolved design package differs, or whose recorded
		/// package is unknown, is refused as <c>checksum-missing</c>: the final absence query would prove only
		/// that the other package is empty, not that the agent read the destination it writes into. The
		/// default path does not consult it.
		/// </remarks>
		internal string? ExpectedSchemaAbsentDesignPackageUId { get; set; }

		/// <summary>
		/// Gets or sets the editable schema UId the on-disk baseline was captured for, when a
		/// <c>target-package-uid</c> / <c>target-schema-uid</c> selector is present. MCP-internal.
		/// </summary>
		/// <remarks>
		/// A selector is not by itself a redirect: naming the package that ALREADY owns the schema
		/// resolves to exactly the schema the baseline describes, and dropping the baseline there let a
		/// stale body overwrite a concurrent writer's save with <c>success: true</c>. The baseline
		/// therefore travels as a CONDITIONAL one — it is promoted into
		/// <see cref="ExpectedChecksum"/>/<see cref="ExpectedSchemaUId"/>/<see cref="ExpectedSchemaAbsent"/>
		/// only once the target is resolved and turns out to be this very schema, and is otherwise
		/// discarded exactly as before. Resolution happens after the guard runs, which is why the
		/// decision cannot be taken inside it.
		/// </remarks>
		internal string? ConditionalBaselineSchemaUId { get; set; }

		/// <summary>Gets or sets the conditional baseline's checksum. See <see cref="ConditionalBaselineSchemaUId"/>.</summary>
		internal string? ConditionalBaselineChecksum { get; set; }

		/// <summary>Gets or sets the conditional baseline's "no editable schema existed" marker. See <see cref="ConditionalBaselineSchemaUId"/>.</summary>
		internal bool ConditionalBaselineSchemaAbsent { get; set; }

		/// <summary>
		/// Gets or sets the design package UId the on-disk baseline was captured for, when that baseline
		/// recorded NO editable schema and the save carries <c>target-package-uid</c>. MCP-internal.
		/// </summary>
		/// <remarks>
		/// A baseline that recorded no editable schema has no UId for
		/// <see cref="ConditionalBaselineSchemaUId"/>. The package <c>get-page</c> resolved
		/// (<c>meta.json</c> <c>page.designPackageUId</c>) identifies it instead. A target that resolves
		/// to that same design package is the write the baseline describes. Without this key the baseline
		/// was dropped for every <c>target-package-uid</c>, also for one that named that same package, and
		/// the save lost the <c>schema-created-externally</c> check that the same save without the selector
		/// gets (issue #1741).
		/// </remarks>
		internal string? ConditionalBaselineDesignPackageUId { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the resolved target turned out to be the very schema the
		/// conditional baseline describes. The save must then refresh the on-disk baseline like any other
		/// armed save, or the next unpinned save auto-arms from a superseded checksum.
		/// Set whether or not the baseline was also promoted to govern the conflict check: a caller-pinned
		/// checksum keeps that role, but the target still matched, so the refresh is still due.
		/// </summary>
		internal bool ConditionalBaselineApplied { get; set; }

		/// <summary>
		/// Gets or sets the did-not-run warning that <see cref="IPageBaselineGuard.TryArm"/> added for this save,
		/// or <c>null</c> when it added none.
		/// </summary>
		internal string? DetectionDidNotRunWarning { get; set; }

		/// <summary>
		/// Gets or sets the conditional-baseline warning that <see cref="IPageBaselineGuard.TryArm"/> added for an
		/// unpinned selector save, or <c>null</c> when it added none. <see cref="PageBaselineGuard.ForSaveOutcome"/>
		/// replaces exactly that text with what actually happened once the target is resolved.
		/// </summary>
		internal string? ConditionalBaselineWarning { get; set; }

		/// <summary>
		/// Gets or sets where a save carrying a conditional baseline actually resolved, as a noun phrase, or
		/// <c>null</c> when no conditional baseline was carried or the target was never resolved.
		/// </summary>
		internal string? ResolvedWriteTarget { get; set; }

		/// <summary>
		/// Gets or sets whether the external-modification check compared the resolved target with a baseline:
		/// <c>true</c> when it did, <c>false</c> when the write was let through without a comparison, and
		/// <c>null</c> when the save failed before the target was resolved.
		/// </summary>
		internal bool? ConflictCheckApplied { get; set; }

		/// <summary>
		/// Gets or sets the concurrency guarantee a <see cref="RequireChecksum"/> save got, one of the
		/// <c>PageUpdateResponse.ConflictGuarantee*</c> values, or <c>null</c> when none was established.
		/// </summary>
		internal string? ConflictGuarantee { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the save request was sent and no parsed reply came back, so
		/// the write may have landed.
		/// </summary>
		internal bool SaveOutcomeUnknown { get; set; }

		/// <summary>
		/// Gets or sets a value indicating whether the successful save path should attempt a
		/// best-effort Designer Presence push. Internal orchestration flag; not exposed as a CLI
		/// option and enabled only by the dedicated <c>update-page</c> entry points.
		/// </summary>
		internal bool NotifyDesignerPresence { get; set; }

		/// <summary>
		/// Gets or sets whether a write without <c>target-package-uid</c> / <c>target-schema-uid</c> is refused when
		/// another unlocked (or lock-unknown) package also holds a replacing layer of the page (ENG-105680), so the
		/// change never lands in one of several editable packages without the user choosing it. Internal
		/// orchestration flag, set by the <c>update-page</c> CLI verb and the <c>update-page</c> / <c>sync-pages</c>
		/// MCP tools; composite tools that write a page as one step of a larger operation leave it off.
		/// </summary>
		internal bool EnforcePackageChoice { get; set; }

		// The persisted-resource-key read used to be memoized on THIS type (PersistedResourceKeysRead /
		// Snapshot / Failure). It is not any more: a cache keyed on options-INSTANCE identity cannot serve
		// sync-pages, which builds a fresh options object per page and runs its first validation gate
		// before any options exist. IPersistedResourceKeyReader owns the read and keys it by
		// (environment, schema) instead (issue #1464).
	}

	/// <summary>
	/// Validates and saves a Freedom UI page body through the same pipeline <c>update-page</c> uses. The seam a
	/// caller that writes a page as one step of a larger operation depends on, so it does not have to construct the
	/// command.
	/// </summary>
	public interface IPageBodyWriter
	{
		/// <inheritdoc cref="PageUpdateCommand.TryUpdatePage"/>
		bool TryUpdatePage(PageUpdateOptions options, out PageUpdateResponse response);
	}

	/// <summary>
	/// Validates and saves raw Freedom UI page bodies.
	/// </summary>
	public class PageUpdateCommand : Command<PageUpdateOptions>, IPageBodyWriter
	{
		private const string LocalizableStringsKey = "localizableStrings";
		private const string ChecksumColumnName = "Checksum";
		private const string ModifiedOnColumnName = "ModifiedOn";
		private const string AppendMode = "append";

		/// <summary>
		/// Marker of the refusal of a <c>replace</c> write into a <c>target-package-uid</c> other than the default
		/// design package while the package-choice check is on (ENG-105680).
		/// </summary>
		internal const string PackageChoiceReplaceRefusedMarker = "package-choice-replace-refused";

		/// <summary>The refusal of a save that sets both <c>require-checksum</c> and <c>force</c>.</summary>
		internal const string RequireChecksumWithForceError =
			"require-checksum and force cannot be combined: force skips the checksum check that require-checksum " +
			"demands. Pass only one of them.";

		private readonly IApplicationClient _applicationClient;
		private readonly IServiceUrlBuilder _serviceUrlBuilder;
		private readonly ILogger _logger;
		private readonly IPageDesignerHierarchyClient _hierarchyClient;
		private readonly Func<IJsonDiffApplier> _viewConfigApplierFactory;
		private readonly IPageDesignerPresenceNotifier? _pageDesignerPresenceNotifier;
		private readonly IPageBaselineGuard _pageBaselineGuard;
		private readonly IPersistedResourceKeyReader _persistedResourceKeyReader;
		private readonly IPageUnresolvedMergeDetector? _unresolvedMergeDetector;
		private readonly IPageLayerInspector? _pageLayerInspector;
		private readonly IWidgetFilterValidator? _widgetFilterValidator;
		private readonly IPageReplacingParentGuard? _replacingParentGuard;
		private readonly IMobileCustomComponentChecker? _customComponentChecker;

		/// <summary>
		/// Initializes a new instance of the <see cref="PageUpdateCommand"/> class.
		/// </summary>
		/// <param name="applicationClient">Remote Creatio client.</param>
		/// <param name="serviceUrlBuilder">Service URL builder.</param>
		/// <param name="logger">Logger used for CLI output.</param>
		/// <param name="pageBaselineGuard">Required shared conflict-detection baseline orchestrator. The CLI
		/// entry point auto-discovers the on-disk <c>.clio-pages/{schema}/meta.json</c> baseline
		/// before a save and refreshes it afterwards — so CLI users get the same external-modification
		/// protection as the MCP tools without passing <c>--expected-checksum</c> by hand. Injected as a
		/// required dependency so a broken DI registration fails loudly at resolve time instead of
		/// silently reverting to overwrite-without-checking.</param>
		/// <param name="persistedResourceKeyReader">Required owner of the persisted-resource-key read. It
		/// keys the read by (environment, schema) for the duration of one logical page write, so the three
		/// validation gates that can ask for it resolve the schema hierarchy once between them instead of
		/// once each. Injected as a REQUIRED dependency rather than an optional one: an absent reader is
		/// invisible to every existing test construction, and silently reverting to an uncached read would
		/// restore the duplicate round trips this collaborator exists to remove.</param>
		/// <param name="hierarchyClient">Designer hierarchy client used to resolve replacing schemas.</param>
		/// <param name="viewConfigApplierFactory">Creates the platform diff interpreter for mandatory parent validation.</param>
		/// <param name="pageDesignerPresenceNotifier">Best-effort notifier used by the update-page
		/// entry points to publish Designer Presence save events.</param>
		/// <param name="unresolvedMergeDetector">Check of the viewModelConfigDiff/modelConfigDiff merges against the
		/// parent schemas (GH-1753): a merge the platform differ skips is a warning, a merge it throws on (so the page
		/// fails to build) rejects the save. Optional: without it a save behaves exactly as before.</param>
		/// <param name="pageLayerInspector">Finds the page's replacing layers for the package-choice check
		/// (<see cref="PageUpdateOptions.EnforcePackageChoice"/>). Optional only for hand-built test constructions;
		/// DI always supplies it. Without it the check does not run.</param>
		/// <param name="widgetFilterValidator">Optional: without it the page's stored filters are not checked.</param>
		/// <param name="replacingParentGuard">Checks the replaced layer of a guarded create (ENG-109662). DI always
		/// supplies it; without it a guarded create is refused rather than let through unchecked.</param>
		/// <param name="customComponentChecker">Checks the custom elements of a mobile page. DI always supplies it; without it
		/// a mobile body with custom elements is refused rather than let through unchecked.</param>
		[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
			Justification = "DI constructor: each collaborator owns a separate write concern. The factory creates a fresh stateful diff interpreter per hierarchy; bundling unrelated services would hide dependencies.")]
		public PageUpdateCommand(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			ILogger logger,
			IPageBaselineGuard pageBaselineGuard,
			IPersistedResourceKeyReader persistedResourceKeyReader,
			IPageDesignerHierarchyClient hierarchyClient = null,
			IPageDesignerPresenceNotifier? pageDesignerPresenceNotifier = null,
			Func<IJsonDiffApplier> viewConfigApplierFactory = null,
			IPageUnresolvedMergeDetector? unresolvedMergeDetector = null,
			IPageLayerInspector? pageLayerInspector = null,
			IWidgetFilterValidator? widgetFilterValidator = null,
			IPageReplacingParentGuard? replacingParentGuard = null,
			IMobileCustomComponentChecker? customComponentChecker = null) {
			_applicationClient = applicationClient;
			_serviceUrlBuilder = serviceUrlBuilder;
			_logger = logger;
			_hierarchyClient = hierarchyClient;
			_viewConfigApplierFactory = viewConfigApplierFactory;
			_pageDesignerPresenceNotifier = pageDesignerPresenceNotifier;
			_pageBaselineGuard = pageBaselineGuard;
			_persistedResourceKeyReader = persistedResourceKeyReader;
			_unresolvedMergeDetector = unresolvedMergeDetector;
			_pageLayerInspector = pageLayerInspector;
			_widgetFilterValidator = widgetFilterValidator;
			_replacingParentGuard = replacingParentGuard;
			_customComponentChecker = customComponentChecker;
		}

		/// <summary>
		/// Attempts to validate and save the requested raw page body.
		/// </summary>
		/// <param name="options">Command options.</param>
		/// <param name="response">Structured command response.</param>
		/// <returns><c>true</c> when the page was updated successfully; otherwise <c>false</c>.</returns>
		public bool TryUpdatePage(PageUpdateOptions options, out PageUpdateResponse response) {
			options.ConflictCheckApplied = null;
			options.ConflictGuarantee = null;
			options.ResolvedWriteTarget = null;
			bool succeeded = TryUpdatePageCore(options, out response);
			response?.MarkConflictCheck(options.ConflictCheckApplied);
			// GH-1150: stamped HERE rather than at each failure site, because the failure sites upstream of the
			// dry-run branch outnumber the ones inside it - body-file load, required-field, common-input,
			// context resolution, external-modification and input validation all return before the mode is ever
			// branched on, and TryUpdatePageCore's catch returns a bare envelope. Stamping them individually is
			// a rule someone has to remember at every new exit; stamping the one exit they all funnel through is
			// not. Without it a failed `--dry-run` is byte-identical to a failed real save and the caller cannot
			// tell whether anything was written - the property this ticket exists to establish.
			// The MCP tool has its OWN pre-execution exits that never reach here and stamps them with the same
			// helper; see PageUpdateResponse.MarkDryRunFailure.
			response?.MarkDryRunFailure(options.DryRun, options.SchemaName);
			return succeeded;
		}

		/// <summary>
		/// The body of <see cref="TryUpdatePage"/>. Split out so every failure exit is stamped in one place;
		/// see the comment in that method's body.
		/// </summary>
		private bool TryUpdatePageCore(PageUpdateOptions options, out PageUpdateResponse response) {
			try {
				// Covers the CLI and every caller of this command: no body file is read and no request is
				// sent for a name that is not a plain schema name.
				if (PageBaselineStore.DescribeSchemaNameRefusal(options.SchemaName) is { } schemaNameRefusal) {
					response = new PageUpdateResponse { Success = false, Error = schemaNameRefusal };
					return false;
				}
				if (!TryLoadBodyFromFile(options, out response)) return false;
				// Single chokepoint for update-page, sync-pages, and the CLI: run the registered before-save
				// page-body preprocessors before validating/saving. Fail-safe; a no-op for bodies no preprocessor
				// applies to. See PageBodyBeforeSavePreprocessingPipeline.
				options.Body = PageBodyBeforeSavePreprocessingPipeline.Preprocess(options.Body);
				PageUpdateResponse earlyError = ValidateRequiredFields(options);
				if (earlyError != null) { response = earlyError; return false; }
				PageUpdateResponse commonValidationError = ValidateCommonInput(
					options, out Dictionary<string, string> explicitResources, out JArray parsedOptionalProperties);
				if (commonValidationError != null) { response = commonValidationError; return false; }
				if (!TryResolveContext(options, out EditableSchemaContext context, out response)) return false;
				if (!TryEnforcePackageChoice(options, context, out response)) return false;
				if (!TryCheckForExternalModification(options, context, out response)) return false;
				if (options.RemoveResourceKeys.Count > 0
					&& (options.ConflictCheckApplied != true || context.IsCreateReplacing)) {
					// The removal is only allowed under a checksum comparison that actually ran against an existing
					// editable schema; a schema the save is about to create was never compared.
					response = new PageUpdateResponse { Success = false, Error = PageResourceRemoval.ChecksumNotVerifiedError };
					return false;
				}
				// The context is already in hand here, so the read delegate reuses it and resolves NOTHING.
				// Routing it through the reader is still what makes this gate free when an MCP pre-execution
				// gate already read the same (environment, schema) earlier in the same call — and what makes
				// the reason reachable through GetFailureWarning when this gate is the one that read.
				PageUpdateResponse validationError = ValidateInput(
					options, context.SchemaType, explicitResources,
					() => _persistedResourceKeyReader
						.Read(options, () => ReadPersistedResourceKeys(context)).Keys);
				if (validationError != null) { response = validationError; return false; }
				return options.DryRun
					? TryCompleteDryRun(options, context, explicitResources, parsedOptionalProperties, out response)
					: TrySaveValidatedPage(options, context, explicitResources, parsedOptionalProperties, out response);
			} catch (Exception ex) {
				response = new PageUpdateResponse { Success = false, Error = ex.Message };
				return false;
			}
		}

		/// <summary>
		/// Everything a write needs, resolved once: the schema DTO with the new body and the final
		/// <c>localizableStrings</c> already merged in, the body that would be written, the append
		/// projection, the resource keys the save would register, and the outcome of every body check.
		/// </summary>
		/// <remarks>
		/// A dry run and a save differ only in what they DO with this, which is the point. Before
		/// ENG-96262 they assembled their own validation independently and drifted: the save ran the
		/// authoritative caption gate against the merged body and the final registration set, while the dry
		/// run ran an advisory variant against the caller's fragment and the explicit resources alone. That
		/// disagreed in both directions - a caption bound to a string already registered on the server
		/// warned on the dry run and passed the save, and a caption the save would REJECT was invisible to
		/// the dry run. A preview that can disagree with the commit is the defect this ticket exists to
		/// remove, so there is now one gate, on one body, and severity is the only per-path difference.
		/// </remarks>
		private sealed record PreparedWrite(
			JObject Schema,
			string BodyToWrite,
			PageAppendProjection Projection,
			List<string> RegisteredKeys,
			List<string> UpdatedKeys,
			IReadOnlyList<string> DowngradeWarnings,
			IReadOnlyList<string> InertWarnings,
			PageConfigMergeReport ConfigMergeReport,
			PageUpdateResponse CaptionGateFailure,
			PageWidgetFilterReport WidgetFilterReport,
			PageResourceRemovalResult ResourceRemoval,
			PageParameterMergeResult PageParameters,
			string UndeclaredPageParameterWarning,
			MobileCustomComponentReport CustomComponents);

		/// <summary>
		/// Resolves the write both paths would perform, WITHOUT saving anything. Read-only against the
		/// environment: it fetches the schema and mutates an in-memory DTO; nothing reaches the server until
		/// <see cref="TrySaveSchema"/>, which a dry run never calls.
		/// </summary>
		/// <returns><c>true</c> when the write could be resolved; <c>false</c> with a failure response.</returns>
		private bool TryPrepareWrite(
			PageUpdateOptions options,
			EditableSchemaContext context,
			Dictionary<string, string> explicitResources,
			JArray parsedOptionalProperties,
			out PreparedWrite prepared,
			out PageUpdateResponse response) {
			prepared = null;
			if (!TryLoadSchemaForSave(options.SchemaName, context, out JObject schemaToSave, out response)) return false;
			context.SavedSchemaPackageUId = ReadDtoPackageUId(schemaToSave);
			if (!TryResolveBodyToWrite(schemaToSave, options, context.SchemaType, out string bodyToWrite,
				out PageAppendProjection projection, out response)) return false;
			if (!TryValidatePlacementSlots(bodyToWrite, IsAppendMode(options), out response)) return false;
			if (!TryValidateParents(bodyToWrite, context, out response)) return false;
			// Captured BEFORE UpdateSchemaBody overwrites `body` with the resolved one.
			string? persistedBody = schemaToSave["body"]?.ToString();
			if (!TryCheckCustomComponents(options, context, bodyToWrite, () => persistedBody,
				out MobileCustomComponentReport customComponents, out response)) return false;
			IReadOnlyList<string> downgradeWarnings =
				PageInsertDowngradeDetector.Detect(persistedBody, bodyToWrite);
			IReadOnlyList<string> inertWarnings = PageInertOperationDetector.Detect(bodyToWrite);
			PageConfigMergeReport configMergeReport = DetectUnresolvedConfigMerges(bodyToWrite, context);
			PageWidgetFilterReport widgetFilterReport = ValidateWidgetFilters(
				options, context, bodyToWrite, persistedBody);
			(List<string> registeredKeys, List<string> updatedKeys) = UpdateSchemaBody(
				schemaToSave, bodyToWrite, context.SchemaType, explicitResources, parsedOptionalProperties);
			if (!TryRemoveResources(options, schemaToSave, bodyToWrite, explicitResources,
				out PageResourceRemovalResult resourceRemoval, out response)) return false;
			if (!TryMergePageParameters(options, schemaToSave, context,
				out PageParameterMergeResult pageParameters, out response)) return false;
			PageUpdateResponse captionGateFailure =
				ValidateInsertedWidgetCaptionsResolve(options, schemaToSave, bodyToWrite, context);
			prepared = new PreparedWrite(schemaToSave, bodyToWrite, projection, registeredKeys, updatedKeys,
				downgradeWarnings, inertWarnings, configMergeReport, captionGateFailure, widgetFilterReport,
				resourceRemoval, pageParameters, DescribeUndeclaredPageParameters(bodyToWrite, context, schemaToSave["parameters"] as JArray),
				customComponents);
			return true;
		}

		/// <summary>
		/// Checks the custom (<c>usr.*</c>) elements of a mobile body. A type is new when neither the stored body nor a
		/// layer the page is built from has it.
		/// </summary>
		/// <returns><c>false</c> with a failure response when the check cannot run as asked; findings go to the report.</returns>
		private bool TryCheckCustomComponents(PageUpdateOptions options, EditableSchemaContext context, string body,
				Func<string?> readPersistedBody, out MobileCustomComponentReport report, out PageUpdateResponse response) {
			report = MobileCustomComponentReport.Empty;
			response = null;
			if (PageSchemaTypeExtensions.FromBody(body) != PageSchemaType.Mobile) return true;
			if (_customComponentChecker is null) {
				if (MobileCustomElementScanner.Find(body).Count == 0) return true;
				response = new PageUpdateResponse {
					Success = false, SchemaName = options.SchemaName,
					Error = "The custom components of the page cannot be checked. Nothing was saved."
				};
				return false;
			}
			string? layersWarning = null;
			report = _customComponentChecker.CheckSave(new MobileCustomComponentSave(body, () => {
				return ReadLayersOfPage(context, out layersWarning).Select(schema => schema.Body).Prepend(readPersistedBody());
			}) {
				WorkspacePath = options.WorkspacePath,
				ConfirmedTypes = options.ConfirmCustomComponents?.ToList() ?? [],
				CheckManifests = options.Validate
			});
			if (layersWarning is not null) {
				report = report with { Warnings = [layersWarning, .. report.Warnings] };
			}
			if (report.WorkspaceError is null) return true;
			response = new PageUpdateResponse { Success = false, SchemaName = options.SchemaName, Error = report.WorkspaceError };
			return false;
		}

		private const string LayersNotReadWarning = "The parent layers of the page could not be read, so a custom component "
			+ "that the page inherits counts as new: ";

		// A save by target-schema-uid resolves no hierarchy. When it cannot be read, the types of the parent layers count as new.
		private IReadOnlyList<PageDesignerHierarchySchema> ReadLayersOfPage(EditableSchemaContext context, out string? warning) {
			warning = null;
			if (context.ResolutionHierarchy is not null) return context.ResolutionHierarchy;
			if (_hierarchyClient is null) {
				warning = LayersNotReadWarning + "the page hierarchy is unavailable.";
				return [];
			}
			try {
				return ReadHierarchy(context);
			}
			catch (Exception ex) {
				warning = LayersNotReadWarning + (SensitiveErrorTextRedactor.RedactUntrustedOrNull(ex.Message) ?? ex.GetType().Name);
				return [];
			}
		}

		// A save fails when it cannot read the stored page. A replace dry run goes on, so it has to say why a component the
		// page already has can look new.
		private string? ReadStoredBodyForDryRun(PageUpdateOptions options, EditableSchemaContext context, out string? warning) {
			warning = null;
			if (context.IsCreateReplacing) return null;
			if (TryLoadSchemaForSave(options.SchemaName, context, out JObject stored, out PageUpdateResponse failure)) {
				return stored["body"]?.ToString();
			}
			warning = "The stored body of the page could not be read, so a custom component that it already has can count as new: "
				+ (SensitiveErrorTextRedactor.RedactUntrustedOrNull(failure.Error) ?? "no reason was given");
			return null;
		}

		private static IReadOnlyList<string> CustomComponentWarningsForDryRun(MobileCustomComponentReport report) =>
			[.. report.Errors.Select(error => $"The save would be refused: {error}"), .. report.Warnings];

		/// <summary>
		/// Merges <see cref="PageUpdateOptions.RequestedPageParameters"/> into the schema about to be saved.
		/// </summary>
		/// <returns><c>true</c> when the write may proceed; <c>false</c> with a failure response otherwise.</returns>
		private bool TryMergePageParameters(PageUpdateOptions options, JObject schemaToSave,
				EditableSchemaContext context, out PageParameterMergeResult merge, out PageUpdateResponse response) {
			merge = PageParameterMergeResult.Empty;
			response = null;
			if (options.RequestedPageParameters.Count == 0) return true;
			merge = context.SchemaType == PageSchemaType.Mobile
				? new PageParameterMergeResult([], [], "page-parameters is supported for web pages only. Nothing was saved.")
				: PageParameterMerger.Apply(schemaToSave, options.RequestedPageParameters,
					ReadInheritedPageParameters(context),
					name => PageSchemaMetadataHelper.QueryEntitySchemaUId(_applicationClient, _serviceUrlBuilder, name));
			if (merge.Error is null) return true;
			response = new PageUpdateResponse { Success = false, SchemaName = options.SchemaName, Error = merge.Error };
			return false;
		}

		private List<JObject> ReadInheritedPageParameters(EditableSchemaContext context) =>
			GetInheritedHierarchy(context).SelectMany(schema => schema.Parameters.OfType<JObject>()).ToList();

		// Advisory. A save has the page's own parameters in hand and reads the parents only when those do not settle
		// every binding; a replace dry run (null) has neither and reads the whole hierarchy. A read that fails says so
		// instead of looking like a clean check.
		private string DescribeUndeclaredPageParameters(string body, EditableSchemaContext context, JArray ownParameters) {
			if (context.SchemaType == PageSchemaType.Mobile) return null;
			try {
				IReadOnlyList<string> bound = PageParameterMerger.FindBoundNames(body);
				List<JObject> own = ownParameters?.OfType<JObject>().ToList() ?? [];
				if (PageParameterMerger.DescribeUndeclared(bound, own) is null) return null;
				IEnumerable<JObject> others = ownParameters is null
					? ReadHierarchy(context).SelectMany(schema => schema.Parameters.OfType<JObject>())
					: ReadInheritedPageParameters(context);
				return PageParameterMerger.DescribeUndeclared(bound, own.Concat(others));
			} catch (Exception ex) {
				return "The bindings to page parameters were not checked: "
					+ (SensitiveErrorTextRedactor.RedactUntrustedOrNull(ex.Message) ?? ex.GetType().Name);
			}
		}

		private static void ApplyPageParameterOutcome(PageUpdateResponse response, PageParameterMergeResult merge) {
			response.AddedPageParameters = merge.Added.Count > 0 ? merge.Added.ToList() : null;
			response.UpdatedPageParameters = merge.Updated.Count > 0 ? merge.Updated.ToList() : null;
		}

		private static List<string> UndeclaredPageParameterWarnings(string warning) => warning is null ? [] : [warning];

		/// <summary>
		/// Applies <see cref="PageUpdateOptions.RemoveResources"/> to the merged <c>localizableStrings</c> of the
		/// schema about to be saved (ENG-108459). Refuses a key the written body still references or the call also
		/// passes in <c>resources</c>: the save would register it again or render the raw key.
		/// </summary>
		/// <returns><c>true</c> when the write may proceed; <c>false</c> with a failure response otherwise.</returns>
		private static bool TryRemoveResources(PageUpdateOptions options, JObject schemaToSave, string bodyToWrite,
				Dictionary<string, string> explicitResources, out PageResourceRemovalResult removal,
				out PageUpdateResponse response) {
			removal = null;
			response = null;
			if (options.RemoveResourceKeys.Count == 0) return true;
			string conflict = PageResourceRemoval.FindConflicts(options.RemoveResourceKeys,
				ResourceStringHelper.ExtractKeys(bodyToWrite), explicitResources);
			if (conflict != null) {
				response = new PageUpdateResponse { Success = false, SchemaName = options.SchemaName, Error = conflict };
				return false;
			}
			removal = PageResourceRemoval.Apply(schemaToSave[LocalizableStringsKey] as JArray, options.RemoveResourceKeys);
			schemaToSave[LocalizableStringsKey] = removal.LocalizableStrings;
			return true;
		}

		// ENG-95270: the column check needs the environment, so it runs on the save path; validate-page runs only the
		// shape check. A check that could not run is a warning, never the reason a save is refused.
		private PageWidgetFilterReport ValidateWidgetFilters(
			PageUpdateOptions options, EditableSchemaContext context, string bodyToWrite, string? persistedBody = null) {
			if (!options.Validate || _widgetFilterValidator is null || context.SchemaType == PageSchemaType.Mobile) {
				return PageWidgetFilterReport.Empty;
			}
			Guid? packageUId = Guid.TryParse(context.DesignPackageUId, out Guid designPackageUId) ? designPackageUId : null;
			try {
				return _widgetFilterValidator.Validate(bodyToWrite, packageUId, persistedBody);
			} catch (Exception ex) {
				return new PageWidgetFilterReport([], [$"Stored filters were not checked against the entity schemas: {ex.Message}"]);
			}
		}

		// Replace writes the caller's body as is, so the only input the save has beyond it is the stored body, which
		// can only turn an error into a warning (a filter the page already holds). It is read only when there is an
		// error to turn, so a clean dry run costs no schema read and still gives the save's verdict.
		private PageWidgetFilterReport ValidateWidgetFiltersForReplaceDryRun(
			PageUpdateOptions options, EditableSchemaContext context) {
			PageWidgetFilterReport report = ValidateWidgetFilters(options, context, options.Body);
			if (report.Errors.Count == 0
				|| !TryLoadSchemaForSave(options.SchemaName, context, out JObject stored, out _)) {
				return report;
			}
			return ValidateWidgetFilters(options, context, options.Body, stored["body"]?.ToString());
		}

		private static IReadOnlyList<string> WidgetFilterWarningsForDryRun(PageWidgetFilterReport report) =>
			[
				.. report.Errors.Select(error => $"Stored filter would block the save: {error}"),
				.. report.Warnings
			];

		// GH-1752: body-only and mandatory, so it runs for mobile pages too (the parent check does not) and on
		// update-page, sync-pages and the CLI alike. A placement without a slot saves fine but the page can then
		// neither render nor be read back by get-page.
		private static bool TryValidatePlacementSlots(string body, bool isAppend, out PageUpdateResponse response) {
			response = null;
			SchemaValidationResult slotResult = PagePlacementSlotValidation.Validate(body);
			if (slotResult.IsValid) return true;
			response = new PageUpdateResponse {
				Success = false,
				Error = PlacementSlotFailurePrefix + string.Join("; ", slotResult.Errors)
					+ (isAppend ? PlacementSlotFailureHint : string.Empty)
			};
			return false;
		}

		private bool TryValidateParents(string body, EditableSchemaContext context, out PageUpdateResponse response) {
			response = null;
			if (context.SchemaType == PageSchemaType.Mobile) return true;
			JArray candidate = PageParentNameValidation.ReadDiff(body);
			if (!candidate.OfType<JObject>().Any(x => (x.Value<string>("operation") is "insert" or "move" or "set")
				&& (!string.IsNullOrEmpty(x.Value<string>("parentName")) || !string.IsNullOrEmpty(x.Value<string>("nameTo"))))) return true;
			if (_hierarchyClient is null || _viewConfigApplierFactory is null)
				throw new InvalidOperationException("Page parent validation requires the designer hierarchy and diff applier.");
			IEnumerable<PageDesignerHierarchySchema> inherited = GetInheritedHierarchy(context);
			IJsonDiffApplier applier = _viewConfigApplierFactory();
			JToken view = new JArray();
			foreach (PageDesignerHierarchySchema part in inherited.Reverse().Where(part => !string.IsNullOrWhiteSpace(part.Body))) {
				view = applier.Apply(view, PageParentNameValidation.ReadDiff(part.Body),
					new JsonApplierOperationsOptions { ApplyMoveIfIndirectParentMoved = part.SchemaVersion >= 1 });
			}
			applier.Apply(view, candidate, new JsonApplierOperationsOptions { RejectUnresolvedParents = true });
			return true;
		}

		internal const string UnresolvedMergeCheckSkippedWarning =
			"Could not check whether the viewModelConfigDiff/modelConfigDiff merges resolve against the parent schemas, " +
			"so a merge whose path does not exist would not be reported: {0}";

		/// <summary>
		/// Checks the config <c>merge</c> operations in <paramref name="body"/> against the parent schemas (GH-1753).
		/// A merge the platform differ skips is a warning only, because a page can legitimately carry such an
		/// operation from earlier saves and rejecting it would block unrelated edits. A merge the differ throws on
		/// is an error: the page already fails to build, so the save is rejected.
		/// </summary>
		/// <returns>The findings, empty when every merge resolves or nothing applies; a single "could not check"
		/// warning when the check could not run.</returns>
		private PageConfigMergeReport DetectUnresolvedConfigMerges(string body, EditableSchemaContext context) {
			if (_unresolvedMergeDetector is null || _hierarchyClient is null
				|| context.SchemaType == PageSchemaType.Mobile
				|| PageSchemaTypeExtensions.FromBody(body) == PageSchemaType.Mobile) {
				return PageConfigMergeReport.Empty;
			}
			try {
				// The detector reads the hierarchy only when the body has a merge that can miss its target.
				return _unresolvedMergeDetector.Detect(body, () => GetInheritedHierarchy(context));
			} catch (Exception ex) {
				// Every exception, deliberately: no cancellation token reaches this synchronous path, so even a
				// TaskCanceledException is an HTTP timeout of the hierarchy read, not a caller's cancellation. An
				// advisory check must never fail a save, and a check that did not run must say so - staying silent
				// would look exactly like "every merge resolves". The reason is server-authored text: neutralized
				// and length-capped before it reaches a model.
				return new PageConfigMergeReport([], [string.Format(CultureInfo.InvariantCulture,
					UnresolvedMergeCheckSkippedWarning,
					SensitiveErrorTextRedactor.RedactUntrustedOrNull(ex.Message) ?? ex.GetType().Name)]);
			}
		}

		private IEnumerable<PageDesignerHierarchySchema> GetInheritedHierarchy(EditableSchemaContext context) {
			// Read once per write: the parent check and the merge check both need it, and on the target-schema-uid
			// and create-replacing paths every read is a designer request.
			if (context.InheritedHierarchy is not null) {
				return context.InheritedHierarchy;
			}
			IReadOnlyList<PageDesignerHierarchySchema> hierarchy = ReadHierarchy(context);
			IEnumerable<PageDesignerHierarchySchema> inherited = hierarchy;
			if (!context.IsCreateReplacing) {
				int own = hierarchy.ToList().FindIndex(x => SchemaUIdsMatch(x.UId, context.EditableSchemaUId));
				if (own < 0) throw new InvalidOperationException("Cannot read the page's parent schemas: target schema is missing from the hierarchy.");
				inherited = hierarchy.Skip(own + 1);
			}
			context.InheritedHierarchy = inherited.ToList();
			return context.InheritedHierarchy;
		}

		// The page's chain, its own schema included unless this write creates that schema.
		private IReadOnlyList<PageDesignerHierarchySchema> ReadHierarchy(EditableSchemaContext context) {
			string uid = context.IsCreateReplacing ? context.TemplateSchemaUId : context.EditableSchemaUId;
			string package = context.DesignPackageUId ?? _hierarchyClient.GetDesignPackageUId(uid);
			IReadOnlyList<PageDesignerHierarchySchema> hierarchy = context.ResolvedHierarchy ?? _hierarchyClient.GetParentSchemas(uid, package);
			if (hierarchy is null || hierarchy.Count == 0)
				throw new InvalidOperationException("Cannot read the page's parent schemas: page hierarchy is unavailable.");
			return hierarchy;
		}

		private bool TryCompleteDryRun(
			PageUpdateOptions options,
			EditableSchemaContext context,
			Dictionary<string, string> explicitResources,
			JArray parsedOptionalProperties,
			out PageUpdateResponse response) {
			// A removal needs the stored localizableStrings and page parameters need the stored parameters, so their dry
			// run resolves the write like an append does.
			if (!IsAppendMode(options) && options.RemoveResourceKeys.Count == 0
				&& options.RequestedPageParameters.Count == 0) {
				if (!TryValidatePlacementSlots(options.Body, isAppend: false, out response)) return false;
				if (!TryValidateParents(options.Body, context, out response)) return false;
				string? storedBodyWarning = null;
				if (!TryCheckCustomComponents(options, context, options.Body,
					() => ReadStoredBodyForDryRun(options, context, out storedBodyWarning),
					out MobileCustomComponentReport customComponents, out response)) return false;
				// Parent references require the target hierarchy even during a dry run. No schema is saved.
				// The caption check reads the schema's stored and inherited keys only for a binding the body
				// and `resources` leave unresolved (issue #1740), through the same cached read as ValidateInput.
				response = CreateSuccessResponse(options, dryRun: true, registeredKeys: null, updatedKeys: null);
				response.Warnings = CombineWarnings(
					BuildDryRunWidgetCaptionWarnings(options, context.SchemaType, explicitResources,
						() => _persistedResourceKeyReader.Read(options, () => ReadPersistedResourceKeys(context))?.Keys),
					PageInertOperationDetector.Detect(options.Body),
					ConfigMergeWarningsForDryRun(DetectUnresolvedConfigMerges(options.Body, context)),
					UndeclaredPageParameterWarnings(
						DescribeUndeclaredPageParameters(options.Body, context, ownParameters: null)),
					WidgetFilterWarningsForDryRun(ValidateWidgetFiltersForReplaceDryRun(options, context)),
					storedBodyWarning is null ? null : [storedBodyWarning],
					CustomComponentWarningsForDryRun(customComponents));
				return true;
			}
			// ENG-96262 / GH-1150: append used to return before the merge, so a dry run reported `success`
			// while naming nothing the write would change, and its caption gate read the caller's fragment
			// while the save read the merged body and the final registration set - disagreeing in BOTH
			// directions. Append already fetches the schema, so it now resolves exactly the write the save
			// would perform and runs the save's own gate, with severity the only difference.
			// A failure here needs no stamping: TryUpdatePage marks every dry-run failure on the way out.
			if (!TryPrepareWrite(options, context, explicitResources, parsedOptionalProperties,
				out PreparedWrite prepared, out response)) return false;
			// GitHub #1850: the prepared write already knows which keys the save would register and which
			// values it would change, so the dry run reports them. Replace mode prepares no write, so its
			// dry run keeps both counts at 0.
			response = CreateSuccessResponse(options, dryRun: true, prepared.RegisteredKeys, prepared.UpdatedKeys);
			response.AppendProjection = prepared.Projection;
			ApplyResourceRemovalOutcome(response, prepared.ResourceRemoval);
			ApplyPageParameterOutcome(response, prepared.PageParameters);
			// The same four sources the save reports, against the same body. The caption gate is the one that
			// changes SEVERITY rather than content: blocking on a save, advisory here, because a dry run's job
			// is to tell you what would happen rather than to refuse.
			response.Warnings = CombineWarnings(
				BuildCaptionGateWarnings(prepared.CaptionGateFailure),
				BuildProjectedLossWarnings(prepared.Projection),
				prepared.DowngradeWarnings,
				prepared.InertWarnings,
				WithAppendModeHint(ConfigMergeWarningsForDryRun(prepared.ConfigMergeReport), options,
					prepared.ConfigMergeReport.Errors.Count > 0),
				WidgetFilterWarningsForDryRun(prepared.WidgetFilterReport),
				UndeclaredPageParameterWarnings(prepared.UndeclaredPageParameterWarning),
				RemovalWarnings(prepared.ResourceRemoval),
				CustomComponentWarningsForDryRun(prepared.CustomComponents));
			return true;
		}

		private static void ApplyResourceRemovalOutcome(PageUpdateResponse response, PageResourceRemovalResult removal) {
			if (removal is { Removed.Count: > 0 }) {
				response.RemovedResourceKeys = removal.Removed.ToList();
			}
		}

		private static List<string> RemovalWarnings(PageResourceRemovalResult removal) =>
			PageResourceRemoval.DescribeNotFound(removal?.NotFound ?? []) is { } warning ? [warning] : [];

		private bool TrySaveValidatedPage(
			PageUpdateOptions options,
			EditableSchemaContext context,
			Dictionary<string, string> explicitResources,
			JArray parsedOptionalProperties,
			out PageUpdateResponse response) {
			if (!TryPrepareWrite(options, context, explicitResources, parsedOptionalProperties,
				out PreparedWrite prepared, out response)) return false;
			if (prepared.CustomComponents.Errors.Count > 0) {
				response = new PageUpdateResponse {
					Success = false,
					SchemaName = options.SchemaName,
					Error = "Nothing was saved. " + string.Join(Environment.NewLine, prepared.CustomComponents.Errors),
					Warnings = CombineWarnings(prepared.CustomComponents.Warnings)
				};
				return false;
			}
			if (prepared.CaptionGateFailure != null) { response = prepared.CaptionGateFailure; return false; }
			if (prepared.ConfigMergeReport.Errors.Count > 0) {
				// Nothing is written, but the other findings for this body still hold: keep them beside the error.
				response = new PageUpdateResponse {
					Success = false,
					Error = string.Join(Environment.NewLine, WithAppendModeHint(prepared.ConfigMergeReport.Errors, options)),
					Warnings = CombineWarnings(
						BuildProjectedLossWarnings(prepared.Projection), prepared.DowngradeWarnings, prepared.InertWarnings,
						prepared.ConfigMergeReport.Warnings)
				};
				return false;
			}
			if (prepared.WidgetFilterReport.Errors.Count > 0) {
				response = new PageUpdateResponse {
					Success = false,
					Error = "Stored filter validation failed: " + string.Join(Environment.NewLine, prepared.WidgetFilterReport.Errors),
					Warnings = CombineWarnings(
						BuildProjectedLossWarnings(prepared.Projection), prepared.DowngradeWarnings, prepared.InertWarnings,
						prepared.ConfigMergeReport.Warnings, prepared.WidgetFilterReport.Warnings)
				};
				return false;
			}
			if (!TryRecheckChecksumBeforeSave(options, context, out response)) return false;
			if (!TrySaveSchemaConvergingOnConcurrentCreate(prepared.Schema, options, context, out response,
				out string convergenceWarning)) return false;
			response = CreateSuccessResponse(options, dryRun: false, prepared.RegisteredKeys, prepared.UpdatedKeys);
			response.ConflictGuarantee = options.ConflictGuarantee;
			// The save reports the same projection: a caller who skipped the dry run has no other place to
			// learn what the merge did.
			response.AppendProjection = prepared.Projection;
			ApplyResourceRemovalOutcome(response, prepared.ResourceRemoval);
			ApplyPageParameterOutcome(response, prepared.PageParameters);
			response.Warnings = CombineWarnings(
				BuildProjectedLossWarnings(prepared.Projection), prepared.DowngradeWarnings, prepared.InertWarnings,
				prepared.ConfigMergeReport.Warnings,
				prepared.WidgetFilterReport.Warnings,
				explicitResources?.Count > 0 || prepared.RegisteredKeys?.Count > 0
					|| prepared.ResourceRemoval is { Removed.Count: > 0 }
					|| prepared.PageParameters.Added.Count + prepared.PageParameters.Updated.Count > 0
					? new List<string> { ResourceWorkspaceCaptureWarning } : null,
				UndeclaredPageParameterWarnings(prepared.UndeclaredPageParameterWarning),
				RemovalWarnings(prepared.ResourceRemoval),
				prepared.CustomComponents.Warnings);
			response.ConfirmedCustomComponents = prepared.CustomComponents.ConfirmedTypes is { Count: > 0 } confirmed
				? confirmed.ToList()
				: null;
			PopulatePostSaveChecksum(options, context, response);
			AppendDesignerPresenceWarning(options, response);
			AppendBaselineWarning(response, convergenceWarning);
			return true;
		}

		internal const string ResourceWorkspaceCaptureWarning =
			"Page resources or parameters were saved on the server; update-page does not capture your workspace source. " +
			"A push-workspace from stale metadata/resource XML can revert these changes. Preserve local edits, " +
			"capture the affected package with restore-workspace (pull-workspace), and review its schema metadata " +
			"and culture resource XML before pushing. For linked FSM workspaces, follow the workspace's capture instructions.";

		/// <summary>
		/// Reads the resource keys already persisted on the target schema, resolving the schema hierarchy
		/// itself. The entry point for a caller that has NO resolved schema context of its own — the MCP
		/// pre-execution gates of <c>update-page</c> and <c>sync-pages</c>.
		/// </summary>
		/// <param name="options">The pending write request identifying the schema and environment.</param>
		/// <returns>
		/// The keys, and the reason when the read produced none. Never throws and never <c>null</c>.
		/// </returns>
		/// <remarks>
		/// Best-effort and intended for the FAILURE path only: it costs a hierarchy resolution plus a
		/// <c>GetSchema</c> round-trip, and an empty result simply restores the previous, stricter
		/// behaviour rather than letting an unvalidated body through. Route calls through
		/// <see cref="IPersistedResourceKeyReader"/> so the resolution is paid once per (environment,
		/// schema) across every gate of one logical save.
		/// </remarks>
		internal PersistedResourceKeyRead ReadPersistedResourceKeys(PageUpdateOptions options) {
			try {
				if (!TryResolveContext(options, out EditableSchemaContext context,
					out PageUpdateResponse resolutionFailure)) {
					// A CLEAN resolution failure produced no warning at all before, leaving the caller with the
					// misleading "resource is neither auto-provided nor registered" (issue #1320).
					return LogPersistedResourceKeyFailure(resolutionFailure?.Error);
				}
				return ReadPersistedResourceKeys(context);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				return LogPersistedResourceKeyFailure(ex.Message);
			}
		}

		/// <summary>
		/// Reads the resource keys already persisted on the schema's <c>localizableStrings</c>, for a
		/// caller that has ALREADY resolved the target schema context.
		/// </summary>
		/// <param name="context">The resolved target schema.</param>
		/// <returns>The keys, and the reason when the read produced none.</returns>
		/// <remarks>
		/// Used ONLY on the failure path of the label-resource validators and of the widget-caption
		/// pre-flight, so the extra <c>GetSchema</c>
		/// round-trip is not paid by a body that validates cleanly, and a body that fails on structure
		/// still reports its own error rather than a network error. A key already stored on the schema
		/// resolves at runtime whether or not the current call repeats it in <c>resources</c>; without
		/// this the second and every later save of the same page was rejected unless the caller re-sent
		/// every key it had ever registered (issue #1320). Best-effort: any failure degrades to an empty
		/// set, which restores the previous, stricter behaviour instead of letting the save through.
		/// <para>
		/// The set also carries the keys of the already-resolved designer hierarchy
		/// (<see cref="GetInheritedResourceKeys"/>), at no extra round trip: <c>GetSchema</c> with
		/// <c>useFullHierarchy:false</c> omits inherited keys that come from an ancestor's replacing schema in
		/// another package, and those resolve at runtime too (issue #1740). The widget-caption pre-flight uses
		/// this same read, on its own failure path only.
		/// </para>
		/// <para>
		/// PURE with respect to the request — the memo that used to live on <see cref="PageUpdateOptions"/>
		/// is gone. Caching is <see cref="IPersistedResourceKeyReader"/>'s job, keyed by the thing actually
		/// being read rather than by the identity of one options instance (issue #1464).
		/// </para>
		/// </remarks>
		private PersistedResourceKeyRead ReadPersistedResourceKeys(EditableSchemaContext context) {
			try {
				// A schema this save is about to CREATE has nothing of its own yet, but TemplateSchemaUId then
				// names the schema it replaces, and BuildNewReplacingSchemaDto copies that schema's
				// localizableStrings into the new one - so reading the template answers with exactly the keys
				// the save will carry, and the dry run agrees with the save's caption gate (issue #1740).
				// A CLEAN GetSchema refusal is the third way this read ends with no keys, and it used to be
				// the only silent one: the designer service answers success:false (schema not found, access
				// denied, a redirected target UId), TryGetSchema returns false with the server's own message,
				// and discarding it through `out _` handed the caller back the misleading "resource 'X' is
				// neither auto-provided ... nor registered" that issue #1320 opened with.
				// recordRefusal: false - this read is advisory, and its refusal must not be reported as the
				// site's answer to a later step that fails for another reason.
				if (!TryGetSchema(context.TemplateSchemaUId, out JObject schema, out string schemaError,
						recordRefusal: false)) {
					return LogPersistedResourceKeyFailure(schemaError);
				}
				return PersistedResourceKeyRead.FromKeys(
					CollectResolvableKeys(schema[LocalizableStringsKey] as JArray, context));
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				return LogPersistedResourceKeyFailure(ex.Message);
			}
		}

		/// <summary>
		/// Records why the persisted-resource-key rescue could not read the schema, and returns the failed
		/// result carrying that reason.
		/// </summary>
		/// <remarks>
		/// The verdict deliberately stays unchanged - the caller falls back to the stricter one - but the
		/// reason must not vanish. Without this, a 401, an unreachable environment or a failed hierarchy
		/// resolution reaches the caller as "resource 'X' is neither auto-provided ... nor registered",
		/// i.e. exactly the misleading cause issue #1320 opened with, one layer down. The log line is for
		/// the CLI reader; the returned warning is what reaches an MCP caller's typed response.
		/// </remarks>
		private PersistedResourceKeyRead LogPersistedResourceKeyFailure(string detail) {
			PersistedResourceKeyRead failure = PersistedResourceKeyRead.Failure(detail);
			_logger?.WriteWarning(failure.FailureWarning);
			return failure;
		}

		/// <summary>
		/// The keys a caption or label on the target schema resolves at runtime: the given
		/// <c>localizableStrings</c> entries plus <see cref="GetInheritedResourceKeys"/>. The one definition
		/// shared by the persisted-key read and the caption save gate, so the dry run and the save cannot
		/// drift apart on it.
		/// </summary>
		/// <param name="localizableStrings">The schema's <c>localizableStrings</c> array, or <c>null</c>.</param>
		/// <param name="context">The resolved target schema.</param>
		/// <returns>A new, mutable key set.</returns>
		private static HashSet<string> CollectResolvableKeys(JArray localizableStrings, EditableSchemaContext context) {
			HashSet<string> keys = ResourceStringHelper.GetExistingKeys(localizableStrings);
			keys.UnionWith(GetInheritedResourceKeys(context));
			return keys;
		}

		/// <summary>
		/// Collects the <c>localizableStrings</c> keys of the target schema's level in the already-resolved
		/// designer hierarchy and of every level it inherits from.
		/// </summary>
		/// <param name="context">The resolved target schema.</param>
		/// <returns>The keys; empty when the context carries no hierarchy or the target is not in it.</returns>
		/// <remarks>
		/// Levels ABOVE the target (replacing schemas in packages that depend on the design package) are left
		/// out on purpose: their keys resolve today only because those packages are installed, which this
		/// save cannot rely on. An empty result keeps the stricter, <c>GetSchema</c>-only verdict.
		/// </remarks>
		private static IEnumerable<string> GetInheritedResourceKeys(EditableSchemaContext context) {
			IReadOnlyList<PageDesignerHierarchySchema> hierarchy = context?.ResolvedHierarchy;
			if (hierarchy is null || hierarchy.Count == 0) {
				return [];
			}
			int own = hierarchy.ToList().FindIndex(schema => SchemaUIdsMatch(schema?.UId, context.EditableSchemaUId));
			if (own < 0) {
				return [];
			}
			return hierarchy.Skip(own)
				.SelectMany(schema => ResourceStringHelper.GetExistingKeys(schema?.LocalizableStrings));
		}

		/// <summary>
		/// Validates widget caption resource resolutions for a REPLACE dry run (web pages only), returning
		/// advisory warnings. A replace dry run does not fetch the schema body, so the check first resolves
		/// against the body and the explicitly supplied resources and only then, for what is still
		/// unresolved, against the keys the schema already stores or inherits. An append dry run does not use
		/// this - it already has the schema, so it runs the authoritative gate instead.
		/// </summary>
		/// <param name="options">The request; its body is checked, and <c>validate=false</c> skips the check
		/// exactly as it skips the save's caption gate.</param>
		/// <param name="schemaType">The target page type; mobile pages are not checked.</param>
		/// <param name="explicitResources">The <c>resources</c> argument of the call.</param>
		/// <param name="persistedResourceKeysProvider">Supplies the stored and inherited keys; invoked only when
		/// a binding is still unresolved, so a clean body costs no round trip.</param>
		/// <returns>Warning messages for unresolved captions, or <c>null</c> if none.</returns>
		private static List<string> BuildDryRunWidgetCaptionWarnings(
				PageUpdateOptions options, PageSchemaType schemaType, Dictionary<string, string> explicitResources,
				Func<IReadOnlySet<string>> persistedResourceKeysProvider) {
			// validate=false skips the save's caption gate (ValidateInsertedWidgetCaptionsResolve), so the
			// preview of that save has nothing to warn about - and must not pay the stored-key read for it.
			if (!options.Validate || schemaType == PageSchemaType.Mobile) {
				return null;
			}
			SchemaValidationResult result = SchemaValidationService.ValidateInsertedWidgetCaptionResources(
				options.Body, explicitResources, persistedResourceKeysProvider);
			return result.IsValid ? null : new List<string>(result.Errors);
		}

		/// <summary>
		/// Renders the authoritative caption gate's rejection as an advisory warning for an append dry run,
		/// so the preview states exactly what the save would refuse, in the save's own words.
		/// </summary>
		private static IReadOnlyList<string> BuildCaptionGateWarnings(PageUpdateResponse captionGateFailure) =>
			captionGateFailure is null ? null : [captionGateFailure.Error];

		// Like the caption gate, the config-merge errors that reject a save are advisory on a dry run: its job is to
		// say what would happen. The errors come first, because each of them would stop the save.
		private static IReadOnlyList<string> ConfigMergeWarningsForDryRun(PageConfigMergeReport report) =>
			[.. report.Errors, .. report.Warnings];

		internal const string ConfigMergeAppendModeHint =
			"In append mode the page's stored viewModelConfigDiff/modelConfigDiff operations are kept and the new ones "
			+ "are added after them, so if this merge is already in the stored body, save the page with mode replace to "
			+ "fix or remove it.";

		/// <summary>
		/// Append concatenates the config diffs, so a throwing merge that is already stored rejects every later
		/// append save, and "fix the path" or "remove the operation" can only be done with mode replace.
		/// </summary>
		private static IReadOnlyList<string> WithAppendModeHint(
			IReadOnlyList<string> findings, PageUpdateOptions options, bool hasErrors = true) =>
			hasErrors && findings.Count > 0 && IsAppendMode(options)
				? [.. findings, ConfigMergeAppendModeHint]
				: findings;

		/// <summary>
		/// Whether the caller asked for the incoming body to be merged with the schema's current body
		/// rather than written verbatim. One predicate, because three separate call sites now branch on it -
		/// whether the merge runs, whether marker integrity is validated, and whether a dry run fetches the
		/// server's body at all - and they have to stay in lockstep.
		/// </summary>
		private static bool IsAppendMode(PageUpdateOptions options) =>
			string.Equals(options.Mode, AppendMode, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Turns the losses an append merge can inflict on the <c>viewConfigDiff</c> array into advisory
		/// warnings: the per-identity superseded-drop sentences the merge itself produced, and the case
		/// where the merged array never reaches the written body at all.
		/// </summary>
		/// <remarks>
		/// Two channels warn, a third deliberately does not. A REPLACEMENT is not a loss - the operation
		/// survives carrying the caller's values - and warning on it would fire on most appends. A
		/// COLLAPSED INCOMING entry is a real loss that is still not warned about; that reasoning has one
		/// owner, on <see cref="PageAppendProjection.CollapsedIncomingOperations"/>.
		/// The superseded-drop sentences are built by the merge rather than rebuilt here, so the wording
		/// and the one-per-identity rule live in one place.
		/// </remarks>
		private static IReadOnlyList<string> BuildProjectedLossWarnings(PageAppendProjection projection) {
			if (projection is null) {
				return null;
			}
			List<string> warnings = null;
			if (projection.SupersededDropWarnings is { Count: > 0 }) {
				(warnings ??= []).AddRange(projection.SupersededDropWarnings);
			}
			// Gated on the fragment actually carrying viewConfigDiff operations. A handlers-only fragment
			// against a body with no SCHEMA_VIEW_CONFIG_DIFF pair merges and lands correctly - warning that
			// "EVERY viewConfigDiff operation is discarded" would describe a loss that did not happen and
			// send the caller to --mode replace for a write that succeeded.
			if (!projection.ViewConfigDiffApplied && projection.IncomingOperationCount > 0) {
				(warnings ??= []).Add(
					"The page's current body has no SCHEMA_VIEW_CONFIG_DIFF marker pair, so the merged " +
					"viewConfigDiff array cannot be written back and EVERY viewConfigDiff operation in the " +
					"fragment is discarded - the counts in appendProjection describe an array the write throws " +
					"away. Use --mode replace with a body that carries the marker pair. " +
					"See docs://mcp/guides/page-modification.");
			}
			return warnings;
		}

		/// <summary>
		/// Builds the user-facing conflict guidance shown when an external modification is detected.
		/// </summary>
		private static string BuildConflictErrorMessage(string schemaName) =>
			$"Page schema '{schemaName}' was modified outside this session (external modification detected). " +
			"Do NOT retry with the same body. Re-run get-page for this schema, re-apply your change on top of the fresh body, then retry. " +
			"Re-sending this response's actualChecksum as the checksum argument is NOT a resolution - it discards the external change exactly like force=true and needs the same explicit user confirmation. " +
			"Use force=true ONLY after the user explicitly confirms overwriting the external changes.";

		/// <summary>
		/// Compares two schema UIds by VALUE rather than by spelling. The design package UId of a baseline
		/// that recorded no editable schema is a GUID too and is compared the same way.
		/// </summary>
		/// <remarks>
		/// The two sides reach this comparison from different places and are written by different people.
		/// The left one comes off disk, in whatever form clio recorded; the right one can be the raw
		/// <c>--target-schema-uid</c> / <c>--target-package-uid</c> the caller typed, which
		/// <c>TryResolveContext</c> uses verbatim. GUIDs have several legal spellings, and a braced
		/// <c>{xxxxxxxx-…}</c> selector against a bare recorded UId is the same value written two ways. A plain
		/// string comparison read that as a redirect and silently skipped the post-save refresh — the very
		/// failure issue #1538 is about, reintroduced for one input shape. Only a value that does not parse as
		/// a GUID at all falls back to the string comparison, so nothing that used to match stops matching.
		/// </remarks>
		/// <param name="recordedSchemaUId">The UId carried over from the on-disk baseline.</param>
		/// <param name="resolvedSchemaUId">The UId the write actually resolved to.</param>
		/// <returns><c>true</c> when both name the same schema (or package).</returns>
		private static bool SchemaUIdsMatch(string recordedSchemaUId, string resolvedSchemaUId) {
			if (string.IsNullOrWhiteSpace(recordedSchemaUId) || string.IsNullOrWhiteSpace(resolvedSchemaUId)) {
				return false;
			}
			if (Guid.TryParse(recordedSchemaUId, out Guid recorded) && Guid.TryParse(resolvedSchemaUId, out Guid resolved)) {
				return recorded == resolved;
			}
			return string.Equals(recordedSchemaUId, resolvedSchemaUId, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Arms the baseline that <see cref="PageBaselineGuard"/> could not decide on, once the resolved
		/// target turns out to be the page that baseline describes: the same editable schema, or, for a
		/// baseline that recorded no editable schema, the same design package.
		/// </summary>
		/// <remarks>
		/// The guard runs BEFORE the target is resolved, so a save carrying <c>target-package-uid</c> /
		/// <c>target-schema-uid</c> cannot be told apart there from a genuine redirect. Treating every
		/// selector as a redirect dropped the still-applicable baseline: passing the page's own existing
		/// package as the target made a stale body save with <c>success: true</c> over a concurrent
		/// writer's change, while the same call without the selector correctly reported a conflict.
		/// A caller-pinned checksum still wins — it is the stronger, explicitly supplied witness — and a
		/// target that resolves elsewhere still leaves the baseline dropped, which is the redirect case
		/// the guard exists to handle.
		/// </remarks>
		private static void PromoteConditionalBaselineWhenTargetMatches(
				PageUpdateOptions options, EditableSchemaContext context) {
			// A baseline that recorded an editable schema is matched by that schema's UId. A baseline that
			// recorded none is matched by the design package get-page resolved: a target-package-uid that
			// resolves to that package is the write it describes (issue #1741). DesignPackageUId is empty on
			// the target-schema-uid path, so that path never matches by package.
			bool targetIsTheBaselinePage =
				SchemaUIdsMatch(options.ConditionalBaselineSchemaUId, context.EditableSchemaUId)
				|| SchemaUIdsMatch(options.ConditionalBaselineDesignPackageUId, context.DesignPackageUId);
			if (!targetIsTheBaselinePage) {
				// Recorded so the response can name where an unchecked write went (ENG-103711): without it the
				// caller only had the pre-save condition and could not tell that the save was unchecked.
				if (!string.IsNullOrWhiteSpace(options.ConditionalBaselineSchemaUId)
					|| !string.IsNullOrWhiteSpace(options.ConditionalBaselineDesignPackageUId)) {
					options.ResolvedWriteTarget = DescribeResolvedTarget(context);
				}
				return;
			}
			// The write landed on the very schema the on-disk baseline describes, so that baseline is the
			// one a successful save must rewrite - independently of which witness governed the conflict
			// check. Leaving this false for a pinned save left the baseline holding a superseded checksum,
			// and the caller's next UNPINNED save then conflicted with its own previous one (issue #1538).
			options.ConditionalBaselineApplied = true;
			if (!string.IsNullOrWhiteSpace(options.ExpectedChecksum)) {
				// A caller-pinned checksum is the stronger, explicitly supplied witness: it keeps governing
				// the conflict check, and the match decides only the post-save refresh.
				return;
			}
			options.ExpectedChecksum = options.ConditionalBaselineChecksum;
			options.ExpectedSchemaUId = options.ConditionalBaselineSchemaUId;
			options.ExpectedSchemaAbsent = options.ConditionalBaselineSchemaAbsent;
			// A package-matched absence baseline is bound to that package by the match itself.
			if (options.ConditionalBaselineSchemaAbsent) {
				options.ExpectedSchemaAbsentDesignPackageUId = options.ConditionalBaselineDesignPackageUId;
			}
		}

		private static string DescribeResolvedTarget(EditableSchemaContext context) {
			bool hasPackage = !string.IsNullOrWhiteSpace(context.DesignPackageUId);
			if (context.IsCreateReplacing) {
				return hasPackage
					? $"a new replacing schema in package {context.DesignPackageUId}"
					: "a new replacing schema";
			}
			return hasPackage
				? $"schema {context.EditableSchemaUId} in package {context.DesignPackageUId}"
				: $"schema {context.EditableSchemaUId}";
		}

		/// <summary>
		/// Compares the caller-supplied baseline (expected checksum / schema UId / absence marker)
		/// against the resolved editable schema state and blocks the save with a structured conflict
		/// when the schema was modified outside the current session. Skipped entirely when
		/// <see cref="PageUpdateOptions.Force"/> is set or no baseline information was supplied.
		/// </summary>
		/// <returns><c>true</c> when the write may proceed; <c>false</c> with a conflict response otherwise.</returns>
		private bool TryCheckForExternalModification(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			response = null;
			PromoteConditionalBaselineWhenTargetMatches(options, context);
			options.ConflictCheckApplied = false;
			// A guarded create carries its own baseline (the replaced layer), so it neither needs nor reads the
			// editable-schema baseline below; force is refused for it up front.
			if (options.HasParentGuard) {
				options.ConflictCheckApplied = true;
				PageDesignerHierarchySchema parent = context.IsCreateReplacing
					? context.ResolutionHierarchy?.FirstOrDefault()
					: null;
				return TryCheckReplacingParent(options, context, parent, out response);
			}
			if (options.Force) return true;
			bool hasChecksum = !string.IsNullOrWhiteSpace(options.ExpectedChecksum);
			// A baseline that names an editable schema but recorded a blank checksum (get-page of an unpublished
			// schema) is still a baseline: under require-checksum it runs the server comparison, which reports
			// checksum-unavailable while the server checksum is blank. Refusing it as checksum-missing told the
			// agent to re-run get-page, which returns the same blank checksum - a loop.
			bool blankChecksumBaseline = options.RequireChecksum && !hasChecksum && !options.ExpectedSchemaAbsent
				&& !string.IsNullOrWhiteSpace(options.ExpectedSchemaUId);
			if (!hasChecksum && !options.ExpectedSchemaAbsent && !blankChecksumBaseline) {
				if (!options.RequireChecksum) return true;
				// Checked after the conditional baseline was promoted, so a selector that resolved elsewhere (and
				// therefore discarded the baseline) is refused too. Reported as an applied check: the save was
				// checked and refused, and AC2 requires a conflict rather than conflictCheck: not-applied.
				options.ConflictCheckApplied = true;
				response = CreateChecksumRequirementConflict(options, new PageConflictDetails {
					Reason = PageConflictReasons.ChecksumMissing,
					ActualSchemaUId = context.IsCreateReplacing ? null : context.EditableSchemaUId
				});
				return false;
			}
			options.ConflictCheckApplied = true;
			if (options.ExpectedSchemaAbsent) {
				return TryCheckAbsenceBaseline(options, context, out response);
			}
			if (context.IsCreateReplacing) {
				response = CreateConflictResponse(options, new PageConflictDetails {
					Reason = PageConflictReasons.SchemaDeletedExternally,
					ExpectedChecksum = options.ExpectedChecksum,
					ExpectedSchemaUId = options.ExpectedSchemaUId
				});
				return false;
			}
			if (!string.IsNullOrWhiteSpace(options.ExpectedSchemaUId)
				&& !SchemaUIdsMatch(options.ExpectedSchemaUId, context.EditableSchemaUId)) {
				response = CreateConflictResponse(options, new PageConflictDetails {
					Reason = PageConflictReasons.SchemaUIdMismatch,
					ExpectedChecksum = options.ExpectedChecksum,
					ExpectedSchemaUId = options.ExpectedSchemaUId,
					ActualSchemaUId = context.EditableSchemaUId
				});
				return false;
			}
			return TryCompareWithServerChecksum(options, context, out response);
		}

		/// <summary>
		/// Checks a guarded create (ENG-109662): the target package must hold no layer of the page yet, and
		/// <paramref name="parent"/> - the layer the new schema replaces - must still match the caller's parent
		/// preconditions.
		/// </summary>
		/// <returns><c>true</c> when the create may go on; <c>false</c> with a conflict response otherwise.</returns>
		private bool TryCheckReplacingParent(
				PageUpdateOptions options,
				EditableSchemaContext context,
				PageDesignerHierarchySchema parent,
				out PageUpdateResponse response) {
			response = null;
			PageConflictDetails refusal;
			if (!context.IsCreateReplacing) {
				refusal = new PageConflictDetails {
					Reason = PageConflictReasons.SchemaCreatedExternally,
					ActualSchemaUId = context.EditableSchemaUId
				};
			} else if (_replacingParentGuard is null) {
				response = new PageUpdateResponse {
					Success = false,
					SchemaName = options.SchemaName,
					Error = "The parent-layer check of a guarded create is not available, so nothing was written."
				};
				return false;
			} else {
				refusal = _replacingParentGuard.Check(options, parent);
			}
			if (refusal is null) return true;
			response = CreateConflictResponse(options, refusal);
			response.Error = PageReplacingParentRules.DescribeRefusal(options.SchemaName, refusal);
			return false;
		}

		/// <summary>
		/// For a guarded create, reads the replaced layer from the target package again and re-checks it, then
		/// re-checks that the target package still holds no layer of the page, right before the save request.
		/// </summary>
		/// <returns><c>true</c> when the save may be sent; <c>false</c> with a failure response otherwise.</returns>
		private bool TryRecheckReplacingParentBeforeSave(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			if (!TryGetHierarchy(context.ResolutionHierarchyAnchorUId, context.DesignPackageUId, options.SchemaName,
					out IReadOnlyList<PageDesignerHierarchySchema> hierarchy, out response)) {
				response.Error += " Nothing was written.";
				return false;
			}
			PageDesignerHierarchySchema top = hierarchy[0];
			if (SchemaUIdsMatch(top.PackageUId, context.DesignPackageUId)) {
				response = CreateConflictResponse(options, new PageConflictDetails {
					Reason = PageConflictReasons.SchemaCreatedExternally,
					ActualSchemaUId = top.UId
				});
				response.Error = PageReplacingParentRules.DescribeRefusal(options.SchemaName, response.ConflictDetails);
				return false;
			}
			if (!TryCheckReplacingParent(options, context, top, out response)) return false;
			if (!TryRecheckAbsenceBeforeSave(options, context, out response)) return false;
			options.ConflictGuarantee = PageUpdateResponse.ConflictGuaranteeParentChecked;
			return true;
		}

		/// <summary>
		/// Checks a save whose baseline recorded "no editable schema of the page yet" against the resolved target.
		/// </summary>
		/// <returns><c>true</c> when the save may go on; <c>false</c> with a conflict response otherwise.</returns>
		private static bool TryCheckAbsenceBaseline(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			response = null;
			if (!context.IsCreateReplacing) {
				response = CreateConflictResponse(options, new PageConflictDetails {
					Reason = PageConflictReasons.SchemaCreatedExternally,
					// Echoed so the refusal is diagnosable: it tells the caller which baseline the
					// verdict was formed against instead of leaving "modified outside this session"
					// as the only clue.
					ExpectedChecksum = options.ExpectedChecksum,
					ActualSchemaUId = context.EditableSchemaUId
				});
				return false;
			}
			// Under require-checksum the absence marker counts only for the design package it was
			// recorded for. Accepting it for another package let the final absence query prove that
			// package B is empty while the agent had read package A, and the save reported
			// absence-checked for a destination nobody read.
			if (options.RequireChecksum
				&& !SchemaUIdsMatch(options.ExpectedSchemaAbsentDesignPackageUId, context.DesignPackageUId)) {
				response = CreateChecksumRequirementConflict(options, new PageConflictDetails {
					Reason = PageConflictReasons.ChecksumMissing
				});
				response.Error = BuildAbsenceBaselinePackageMismatchMessage(options, context);
				return false;
			}
			return true;
		}

		/// <summary>
		/// Reads the editable schema's current <c>SysSchema.Checksum</c> and compares it with
		/// <see cref="PageUpdateOptions.ExpectedChecksum"/>.
		/// </summary>
		/// <remarks>
		/// A blank server checksum (for example an unpublished schema) is "checksum unavailable", not proof of an
		/// external edit. Without <see cref="PageUpdateOptions.RequireChecksum"/> the check fails open: reporting a
		/// conflict there is misleading and loops the agent, so the save proceeds as unchecked. With it the save is
		/// refused with <see cref="PageConflictReasons.ChecksumUnavailable"/>, whose message says that a retry
		/// cannot succeed.
		/// </remarks>
		/// <returns><c>true</c> when the write may proceed; <c>false</c> with a conflict response otherwise.</returns>
		private bool TryCompareWithServerChecksum(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			response = null;
			(JToken row, string queryError, bool notFound) = options.RequireChecksum
				? QueryStrictChecksumRow(options, context, out response)
				: PageSchemaMetadataHelper.QuerySysSchemaRowByUIdWithStatus(
					_applicationClient, _serviceUrlBuilder, context.EditableSchemaUId,
					(ChecksumColumnName, ChecksumColumnName), (ModifiedOnColumnName, ModifiedOnColumnName));
			if (response is not null) return false;
			if (row is null && options.RequireChecksum && !notFound) {
				// A failed read - including a success without a rows array, which the strict read treats as
				// failed - proves nothing about the schema. Reporting it as schema-deleted-externally, as the
				// default path still does, would send the agent to re-read a page that was never deleted; under
				// require-checksum it is a plain failure that nothing was written.
				response = new PageUpdateResponse {
					Success = false,
					SchemaName = options.SchemaName,
					Error = $"Could not read the checksum of page schema '{options.SchemaName}' ({queryError}), so " +
						"require-checksum refused the save and nothing was written. Retry the same call."
				};
				return false;
			}
			if (row is null) {
				response = CreateConflictResponse(options, new PageConflictDetails {
					Reason = PageConflictReasons.SchemaDeletedExternally,
					ExpectedChecksum = options.ExpectedChecksum,
					ExpectedSchemaUId = options.ExpectedSchemaUId ?? context.EditableSchemaUId
				});
				return false;
			}
			string actualChecksum = row[ChecksumColumnName]?.ToString();
			if (string.IsNullOrWhiteSpace(actualChecksum)) {
				if (options.RequireChecksum) {
					response = CreateChecksumRequirementConflict(options, new PageConflictDetails {
						Reason = PageConflictReasons.ChecksumUnavailable,
						ExpectedChecksum = options.ExpectedChecksum,
						ExpectedSchemaUId = options.ExpectedSchemaUId ?? context.EditableSchemaUId,
						ActualSchemaUId = context.EditableSchemaUId,
						ModifiedOn = row[ModifiedOnColumnName]?.ToString()
					});
					return false;
				}
				options.ConflictCheckApplied = false;
				return true;
			}
			if (!string.Equals(actualChecksum, options.ExpectedChecksum, StringComparison.Ordinal)) {
				response = CreateConflictResponse(options, new PageConflictDetails {
					Reason = PageConflictReasons.ChecksumMismatch,
					ExpectedChecksum = options.ExpectedChecksum,
					ActualChecksum = actualChecksum,
					ExpectedSchemaUId = options.ExpectedSchemaUId ?? context.EditableSchemaUId,
					ActualSchemaUId = context.EditableSchemaUId,
					ModifiedOn = row[ModifiedOnColumnName]?.ToString()
				});
				return false;
			}
			return true;
		}

		/// <summary>
		/// Reads the <c>SysSchema</c> row a require-checksum save compares: the row of the schema UId in the package
		/// the save writes to. The same UId can be stored in several packages, and a UId-only read returns whichever
		/// row comes first, so an edit to the row being overwritten could leave the compared checksum unchanged.
		/// One row is taken as is; with several, the row in the saved DTO's package (or, before the DTO is loaded,
		/// the design package) is taken, and the save is refused when no single row matches.
		/// </summary>
		/// <returns>
		/// The row; or <c>null</c> with <c>notFound</c> = <c>true</c> when no row exists; or <c>null</c> with an error
		/// when the read failed; or <c>null</c> with <paramref name="response"/> set when the target is ambiguous.
		/// </returns>
		private (JToken row, string error, bool notFound) QueryStrictChecksumRow(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			response = null;
			(JArray rows, string queryError) = PageSchemaMetadataHelper.QuerySysSchemaRowsByUIdStrict(
				_applicationClient, _serviceUrlBuilder, context.EditableSchemaUId,
				(ChecksumColumnName, ChecksumColumnName), (ModifiedOnColumnName, ModifiedOnColumnName));
			if (rows is null) return (null, queryError, false);
			if (rows.Count == 0) return (null, $"Schema '{context.EditableSchemaUId}' not found", true);
			if (rows.Count == 1) return (rows[0], null, false);
			string packageUId = context.SavedSchemaPackageUId ?? context.DesignPackageUId;
			List<JToken> matches = string.IsNullOrWhiteSpace(packageUId)
				? []
				: rows.Where(row => SchemaUIdsMatch(
					row[PageSchemaMetadataHelper.SchemaPackageUIdColumn]?.ToString(), packageUId)).ToList();
			if (matches.Count == 1) return (matches[0], null, false);
			response = new PageUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"Page schema '{options.SchemaName}' (UId {context.EditableSchemaUId}) is stored in " +
					$"{rows.Count} packages, and require-checksum could not tell which of them this save overwrites" +
					(string.IsNullOrWhiteSpace(packageUId) ? string.Empty : $" (target package {packageUId})") +
					", so it refused the save and nothing was written. A retry returns the same refusal."
			};
			return (null, null, false);
		}

		private static string ReadDtoPackageUId(JObject schema) {
			string packageUId = (schema?["package"] as JObject)?["uId"]?.ToString();
			return string.IsNullOrWhiteSpace(packageUId) ? null : packageUId;
		}

		/// <summary>
		/// For a <see cref="PageUpdateOptions.RequireChecksum"/> save, compares the server checksum again right
		/// before the save request, after validation and the write preparation (which for <c>append</c> fetches
		/// the schema) have run, and records the guarantee the save gets.
		/// </summary>
		/// <remarks>
		/// The designer save (<c>ClientUnitSchemaDesignerService/SaveSchema</c>) accepts no precondition and runs
		/// in no transaction a caller can hold, so no clio-side check is atomic with it. This read narrows the
		/// window from "the whole validation and preparation" to one request round trip; a save that lands inside
		/// it is still overwritten, and a post-save read cannot detect that because this save erases the
		/// evidence. A save that creates a new replacing schema has no checksum to re-read: its absence in the
		/// design package is queried again instead (<see cref="TryRecheckAbsenceBeforeSave"/>), with the same
		/// one-round-trip window.
		/// </remarks>
		/// <returns><c>true</c> when the save may be sent; <c>false</c> with a conflict response otherwise.</returns>
		private bool TryRecheckChecksumBeforeSave(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			response = null;
			if (options.HasParentGuard) return TryRecheckReplacingParentBeforeSave(options, context, out response);
			if (!options.RequireChecksum || options.ConflictCheckApplied != true) return true;
			if (context.IsCreateReplacing) {
				if (!TryRecheckAbsenceBeforeSave(options, context, out response)) return false;
				options.ConflictGuarantee = PageUpdateResponse.ConflictGuaranteeAbsenceChecked;
				return true;
			}
			if (!TryCompareWithServerChecksum(options, context, out response)) return false;
			options.ConflictGuarantee = PageUpdateResponse.ConflictGuaranteeRecheckBeforeSave;
			return true;
		}

		/// <summary>
		/// For a <see cref="PageUpdateOptions.RequireChecksum"/> save that creates a new replacing schema, queries
		/// the design package again right before the save request: a schema with the page name created there
		/// since the target was resolved is reported as <see cref="PageConflictReasons.SchemaCreatedExternally"/>,
		/// and a failed query refuses the save rather than passing as "still absent".
		/// </summary>
		/// <returns><c>true</c> when the schema is still absent; <c>false</c> with a failure response otherwise.</returns>
		private bool TryRecheckAbsenceBeforeSave(
				PageUpdateOptions options,
				EditableSchemaContext context,
				out PageUpdateResponse response) {
			response = null;
			(string existingUId, string queryError) = PageSchemaMetadataHelper.QueryExistingSchemaInPackageStrict(
				_applicationClient, _serviceUrlBuilder, context.SchemaName, context.DesignPackageUId);
			if (queryError is not null) {
				response = new PageUpdateResponse {
					Success = false,
					SchemaName = options.SchemaName,
					Error = $"Could not check that page schema '{options.SchemaName}' is still absent from the target " +
						$"package ({queryError}), so require-checksum refused the save and nothing was written. " +
						"Retry the same call."
				};
				return false;
			}
			if (existingUId is null) return true;
			response = CreateConflictResponse(options, new PageConflictDetails {
				Reason = PageConflictReasons.SchemaCreatedExternally,
				ExpectedChecksum = options.ExpectedChecksum,
				ActualSchemaUId = existingUId
			});
			return false;
		}

		/// <summary>
		/// Builds the refusal of a <see cref="PageUpdateOptions.RequireChecksum"/> save that cannot be checked.
		/// Its message differs from the external-modification one on purpose: "re-run get-page and retry" does
		/// not resolve a missing or unavailable checksum, and following it loops the agent.
		/// </summary>
		private static PageUpdateResponse CreateChecksumRequirementConflict(
				PageUpdateOptions options, PageConflictDetails details) {
			PageUpdateResponse response = CreateConflictResponse(options, details);
			response.Error = details.Reason == PageConflictReasons.ChecksumUnavailable
				? $"Page schema '{options.SchemaName}' has no checksum on the server, so require-checksum cannot check " +
					"this save and nothing was written. Retrying returns the same conflict. Save the page once in the " +
					"Freedom UI designer (or compile the configuration) so the server records a checksum, then re-run " +
					"get-page and retry; or, only after the user accepts an unchecked write, retry without require-checksum."
				: $"require-checksum is set but no checksum baseline is available for page schema '{options.SchemaName}', " +
					"so nothing was written. Re-run get-page and pass its editable.checksum as checksum " +
					"(CLI: --expected-checksum), then retry. A target-package-uid / target-schema-uid that resolves to a " +
					"different schema than the one get-page read has no baseline either.";
			return response;
		}

		/// <summary>
		/// Builds the require-checksum refusal for an absence baseline that does not describe the design package
		/// the save resolved to, or does not name any package.
		/// </summary>
		private static string BuildAbsenceBaselinePackageMismatchMessage(
				PageUpdateOptions options, EditableSchemaContext context) {
			string recorded = string.IsNullOrWhiteSpace(options.ExpectedSchemaAbsentDesignPackageUId)
				? "does not name the design package it was captured for"
				: $"was captured for design package {options.ExpectedSchemaAbsentDesignPackageUId}";
			string resolved = string.IsNullOrWhiteSpace(context.DesignPackageUId)
				? "the package this save resolves to"
				: $"design package {context.DesignPackageUId}, where this save would create the replacing schema";
			return $"require-checksum is set, but the recorded \"no editable schema yet\" baseline for page schema " +
				$"'{options.SchemaName}' {recorded}, so it does not cover {resolved}. Nothing was written. Re-run " +
				"get-page for this page so the baseline describes the package being written, then retry.";
		}

		private static PageUpdateResponse CreateConflictResponse(PageUpdateOptions options, PageConflictDetails details) =>
			new() {
				Success = false,
				Conflict = true,
				ConflictDetails = details,
				SchemaName = options.SchemaName,
				Error = BuildConflictErrorMessage(options.SchemaName)
			};

		/// <summary>
		/// Best-effort post-save checksum refresh: queries the fresh <c>SysSchema.Checksum</c> /
		/// <c>ModifiedOn</c> of the schema the save wrote to. Runs only when the caller supplied
		/// baseline information (or <c>force</c>) so the no-baseline path costs zero extra queries.
		/// Query failure leaves the fields <c>null</c> — callers holding an on-disk baseline must
		/// then discard it instead of keeping a stale checksum.
		/// </summary>
		private void PopulatePostSaveChecksum(
				PageUpdateOptions options,
				EditableSchemaContext context,
				PageUpdateResponse response) {
			bool baselineInPlay = options.Force
				|| options.ExpectedSchemaAbsent
				|| options.HasParentGuard
				|| !string.IsNullOrWhiteSpace(options.ExpectedChecksum);
			if (!baselineInPlay) return;
			response.SavedSchemaUId = context.EditableSchemaUId;
			if (options.HasParentGuard) {
				// The created layer is addressed by UId and package from now on (get-page schema-uid / package-name,
				// update-page target-schema-uid, delete-schema), so the response names both.
				response.SavedPackageUId = context.DesignPackageUId;
				response.SavedPackageName = TryQueryPackageName(context.DesignPackageUId);
			}
			try {
				// Under require-checksum the new baseline is read from the row this save wrote, not from
				// whichever row of a UId stored in several packages a UId-only read returns first.
				(JToken row, _) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdInPackage(
					_applicationClient, _serviceUrlBuilder, context.EditableSchemaUId,
					options.RequireChecksum || options.HasParentGuard ? context.SavedSchemaPackageUId : null,
					(ChecksumColumnName, ChecksumColumnName), (ModifiedOnColumnName, ModifiedOnColumnName));
				if (row is null) return;
				response.NewChecksum = row[ChecksumColumnName]?.ToString();
				response.NewModifiedOn = row[ModifiedOnColumnName]?.ToString();
			} catch {
				// best-effort — the save already succeeded; null NewChecksum signals the MCP layer
				// to delete the on-disk baseline rather than keep a stale one.
			}
		}

		private string TryQueryPackageName(string packageUId) {
			try {
				return PageSchemaMetadataHelper.QueryPackageName(_applicationClient, _serviceUrlBuilder, packageUId);
			} catch {
				// best-effort - the save already succeeded and savedPackageUId names the package.
				return null;
			}
		}

		/// <summary>
		/// Refuses a write that names no target while another editable package also customizes the page
		/// (<see cref="PageUpdateOptions.EnforcePackageChoice"/>). The refusal lists the layers, so the caller can ask
		/// the user and repeat the write with the chosen <c>target-package-uid</c>.
		/// </summary>
		private bool TryEnforcePackageChoice(PageUpdateOptions options, EditableSchemaContext context,
			out PageUpdateResponse response) {
			response = null;
			// No inspector only in hand-built test constructions: DI always supplies one
			// (PageUpdateCommandResolutionTests pins that), as it does every other optional collaborator here.
			// A guarded create (ENG-109662) names its target and refuses an existing layer itself.
			if (!options.EnforcePackageChoice
				|| options.HasParentGuard
				|| _pageLayerInspector is null
				|| !string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
				return true;
			}
			if (!string.IsNullOrWhiteSpace(options.TargetPackageUId)) {
				return TryAllowChosenTargetPackage(options, context, out response);
			}
			if (context.ResolutionHierarchy is null) {
				return true;
			}
			IReadOnlyList<PageDesignerHierarchySchema> chain;
			try {
				chain = PageHierarchyChain.ReadFromRootVariant(_hierarchyClient, options.SchemaName,
					context.ResolutionHierarchyAnchorUId, context.DesignPackageUId, context.ResolutionHierarchy);
			} catch (Exception ex) {
				// Fail closed: a chain read from a replacing variant can miss the very layer the check exists for.
				response = new PageUpdateResponse {
					Success = false,
					SchemaName = options.SchemaName,
					Error = PageHierarchyRecoveryHint.Append(
						$"Failed to load hierarchy for '{options.SchemaName}' (package-choice check): {ex.Message}")
				};
				return false;
			}
			PagePackageChoice choice = _pageLayerInspector.Inspect(options.SchemaName, chain, context.DesignPackageUId);
			if (!choice.Required) {
				return true;
			}
			response = new PageUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = DescribePackageChoice(options.SchemaName, choice),
				PackageChoice = choice
			};
			return false;
		}

		/// <summary>
		/// Refuses a <c>replace</c> write into an existing replacing layer outside the default design package,
		/// unless <see cref="PageUpdateOptions.Force"/> is set. <c>get-page</c> returns the default target's body, so
		/// saving it verbatim into another layer would erase that layer's own changes; only <c>append</c> keeps them.
		/// </summary>
		private bool TryAllowChosenTargetPackage(PageUpdateOptions options, EditableSchemaContext context,
			out PageUpdateResponse response) {
			response = null;
			if (IsAppendMode(options) || options.Force || context.IsCreateReplacing) {
				return true;
			}
			string defaultPackageUId;
			try {
				defaultPackageUId = _hierarchyClient.GetDesignPackageUId(context.RawSchemaUId);
			} catch (Exception ex) {
				response = BuildReplaceRefusal(options,
					$"the default design package could not be resolved ({ex.Message}), so the target cannot be "
					+ "confirmed as the default one");
				return false;
			}
			if (SchemaUIdsMatch(defaultPackageUId, options.TargetPackageUId)) {
				return true;
			}
			response = BuildReplaceRefusal(options,
				$"target-package-uid {options.TargetPackageUId} is not the default design package {defaultPackageUId}");
			return false;
		}

		private static PageUpdateResponse BuildReplaceRefusal(PageUpdateOptions options, string reason) =>
			new() {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"{PackageChoiceReplaceRefusedMarker}: page '{options.SchemaName}': {reason}. A replace-mode "
					+ "write saves the body verbatim into that package's layer, and get-page returns the default "
					+ "target's body, so it would erase the layer's own changes. Send only your change with mode "
					+ "append, or set force only after the user confirms replacing that layer's body."
			};

		internal static string DescribePackageChoice(string schemaName, PagePackageChoice choice) {
			IEnumerable<string> layers = choice.Layers.Select(layer => {
				string state = layer.PackageLocked switch {
					true => "locked",
					false => "unlocked",
					null => "lock state unknown"
				};
				string role = layer.IsDefaultTarget ? ", default target" : string.Empty;
				string more = layer.MoreChanges > 0 ? $" and {layer.MoreChanges} more" : string.Empty;
				string changes = layer switch {
					{ ChangesUnreadable: true } => "own changes could not be read",
					{ Changes.Count: 0 } => "no own changes",
					_ => "changes: " + string.Join(", ", layer.Changes) + more
				};
				return $"{layer.PackageName} (packageUId {layer.PackageUId}, level {layer.HierarchyLevel}, {state}{role}; {changes})";
			});
			bool defaultHasLayer = choice.Layers.Any(layer => layer.IsDefaultTarget);
			string defaultTargetName = string.IsNullOrWhiteSpace(choice.DefaultTargetPackageName)
				? choice.DefaultTargetPackageUId
				: $"{choice.DefaultTargetPackageName} (packageUId {choice.DefaultTargetPackageUId})";
			string defaultTarget = defaultHasLayer
				? string.Empty
				: $" The default target {defaultTargetName} holds no replacing layer of the page; keeping it "
					+ "writes there.";
			return $"package-choice-required: page '{schemaName}' is customized in more than one package that can be "
				+ "changed, so the write must name its target package. Ask the user which package to change, then save "
				+ "through update-page with target-package-uid set to the chosen packageUId (the default target's "
				+ "packageUId keeps the default; for another layer send only your change with mode append, replace is "
				+ $"refused there with {PackageChoiceReplaceRefusedMarker}). Do not "
				+ "pick one yourself. Layers, lowest first (for an element several layers change, "
				+ $"the highest wins at runtime): {string.Join("; ", layers)}.{defaultTarget}"
				+ (string.IsNullOrWhiteSpace(choice.Warning) ? string.Empty : " " + choice.Warning);
		}

		private static bool TryLoadBodyFromFile(PageUpdateOptions options, out PageUpdateResponse response) {
			(bool ok, string error) = PageUpdateBodyLoader.TryLoadBodyFromFile(options);
			response = ok ? null : new PageUpdateResponse { Success = false, Error = error };
			return ok;
		}

		private bool TryResolveContext(PageUpdateOptions options, out EditableSchemaContext context, out PageUpdateResponse response) {
			if (string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
				if (!TryResolveEditableSchemaContext(options.SchemaName, options.TargetPackageUId, out context, out response))
					return false;
				if (context.SchemaType == PageSchemaType.Unknown)
					context.SchemaType = PageSchemaTypeExtensions.FromBody(options.Body);
				return true;
			}
			PageSchemaType pageSchemaType = PageSchemaTypeExtensions.FromBody(options.Body);
			context = new EditableSchemaContext {
				SchemaName = options.SchemaName,
				EditableSchemaUId = options.TargetSchemaUId,
				TemplateSchemaUId = options.TargetSchemaUId,
				IsCreateReplacing = false,
				SchemaType = pageSchemaType,
			};
			response = null;
			return true;
		}

		private static bool TryResolveBodyToWrite(JObject schemaToSave, PageUpdateOptions options,
			PageSchemaType schemaType, out string bodyToWrite, out PageAppendProjection projection,
			out PageUpdateResponse response) {
			projection = null;
			bodyToWrite = options.Body;
			response = null;
			if (IsAppendMode(options)) {
				string currentBody = schemaToSave["body"]?.ToString();
				if (string.IsNullOrWhiteSpace(currentBody)) {
					// GH-1839: a schema saved with an empty body (a page create-page makes without an entity) used to skip the
					// merge and save the FRAGMENT verbatim as the whole body - a modelConfigDiff-only fragment
					// replaced the page with one line and no define() wrapper. Merge into the empty page instead.
					currentBody = BuildEmptyReplacingBody(
						schemaToSave["name"]?.ToString() ?? options.SchemaName, schemaType);
				}
				try {
					bodyToWrite = PageBodyMerger.Merge(currentBody, options.Body, out projection);
				} catch (Exception ex) {
					// A full-config rejection (identified by its dedicated exception type, not by re-parsing the
					// message) is already a complete, self-contained sentence — it names the offending body
					// (incoming vs the server's) and points at replace mode — so it needs neither the "Append merge
					// failed:" prefix (which double-states the verb) nor the generic marker-pairs hint (a full-config
					// body HAS valid markers, it is just the wrong form). Keep both only for genuine marker-shape
					// merge failures, and phrase the hint role-agnostically so it never blames the incoming body for
					// a server-side blocker (ENG-94422).
					string error = ex switch {
						PageBodyMerger.FullConfigAppendNotSupportedException =>
							$"{ex.Message} [hint: see docs://mcp/guides/page-modification for the append diff-form contract.]",
						PageModuleImportException => $"Append merge failed: {ex.Message}",
						_ => $"Append merge failed: {ex.Message} [hint: the body must contain valid marker pairs with new viewConfigDiff/handlers operations. See docs://mcp/guides/page-modification.]"
					};
					response = new PageUpdateResponse { Success = false, Error = error };
					return false;
				}
			}
			if (!IsAppendMode(options) ||
				PageSchemaTypeExtensions.FromBody(bodyToWrite) == PageSchemaType.Mobile) {
				return true;
			}
			if (!options.Validate) {
				return true;
			}
			SchemaValidationResult validatorReferences =
				SchemaValidationService.ValidateCustomValidatorReferences(bodyToWrite);
			if (validatorReferences.IsValid) {
				return true;
			}
			response = ContentValidationFailure(
				$"Body contains unresolved custom validator references: {string.Join("; ", validatorReferences.Errors)}");
			return false;
		}

		/// <summary>
		/// Executes the command and writes the structured response to the CLI output.
		/// </summary>
		/// <param name="options">Command options.</param>
		/// <returns>Command exit code.</returns>
		public override int Execute(PageUpdateOptions options) {
			// One CLI invocation is one logical page write, so it gets one persisted-key caching scope. It
			// changes no verdict — with no scope every read simply runs uncached — but it is what makes the
			// failure reason reachable below, on the surface that has no MCP tool above it.
			using IDisposable persistedResourceKeyScope = _persistedResourceKeyReader.BeginRequestScope();
			options.NotifyDesignerPresence = true;
			options.EnforcePackageChoice = true;
			// Mirror the MCP tool: auto-discover the on-disk baseline so a CLI save (e.g. an AI agent
			// running `clio update-page --body-file .clio-pages/<schema>/body.js`) is blocked when the
			// schema was modified out-of-band, instead of silently overwriting the external edit.
			// A name TryUpdatePage refuses is not armed: the refusal is the whole answer, with no baseline warning.
			(string metaFilePath, bool refreshBaseline, string baselineWarning) =
				PageBaselineStore.DescribeSchemaNameRefusal(options.SchemaName) is null
					? _pageBaselineGuard.TryArm(options, outputDirectory: null)
					: (null, false, null);
			bool success = TryUpdatePage(options, out PageUpdateResponse response);
			if ((refreshBaseline || options.ConditionalBaselineApplied) && success && !options.DryRun) {
				// A failed refresh cannot fail a save that already landed on the server, so it surfaces as a
				// warning on the response instead (ENG-95262 AC-02).
				AppendBaselineWarning(response, _pageBaselineGuard.RefreshOrDrop(metaFilePath, options, response));
			}
			AppendBaselineWarning(response, PageBaselineGuard.ForSaveOutcome(baselineWarning, options, success));
			// A failed persisted-key read never changes the verdict, but its reason must reach the caller
			// on the response - not only the log - so a 401 or an unresolved hierarchy is not reported as
			// "resource is neither auto-provided nor registered" (issue #1320).
			AppendBaselineWarning(response, _persistedResourceKeyReader.GetFailureWarning(options));
			_logger.WriteInfo(JsonConvert.SerializeObject(response));
			return success ? 0 : 1;
		}

		// Surfaces a baseline discovery/refresh diagnostic on the response envelope. The baseline path is
		// best-effort by contract, so its failures are warnings, never errors — but they must be visible:
		// a silently lost refresh leaves the stored checksum behind the server and the next save can then
		// report a conflict that never happened.
		private static void AppendBaselineWarning(PageUpdateResponse response, string warning) {
			if (response is null || string.IsNullOrWhiteSpace(warning)) {
				return;
			}
			List<string> warnings = response.Warnings?.ToList() ?? [];
			warnings.Add(warning);
			response.Warnings = warnings;
		}

		/// <summary>
		/// Folds several advisory warning sources into one list, or <c>null</c> when every source is empty.
		/// </summary>
		/// <remarks>
		/// This exists because the success path has more than one warning producer: assigning
		/// <c>response.Warnings</c> per source would let the last one silently discard the others.
		/// <see cref="AppendDesignerPresenceWarning"/> appends afterwards and is unaffected.
		/// <para>
		/// Returns <c>null</c> rather than an empty list on purpose: <c>PageUpdateResponse.Warnings</c> is
		/// serialized with null-omission, so an empty list would emit <c>"warnings":[]</c> on a clean save.
		/// The detectors feeding this return empty-never-null, which is the opposite convention — the
		/// conversion happens here, once, and a consumer of the response must null-guard.
		/// </para>
		/// </remarks>
		private static IReadOnlyList<string> CombineWarnings(params IReadOnlyList<string>[] sources) {
			List<string> combined = null;
			foreach (IReadOnlyList<string> source in sources) {
				if (source is not { Count: > 0 }) {
					continue;
				}
				combined ??= [];
				combined.AddRange(source);
			}
			return combined;
		}

		private void AppendDesignerPresenceWarning(PageUpdateOptions options, PageUpdateResponse response) {
			if (!options.NotifyDesignerPresence || _pageDesignerPresenceNotifier is null) {
				return;
			}
			string? warning = _pageDesignerPresenceNotifier.TryNotifyPageSaved(options.SchemaName, options.SchemaName);
			if (string.IsNullOrWhiteSpace(warning)) {
				return;
			}
			List<string> warnings = response.Warnings?.ToList() ?? [];
			warnings.Add(warning);
			response.Warnings = warnings;
		}

		private string TargetPackageUIdOverride { get; set; }

		private bool TryResolveEditableSchemaContext(string schemaName, string targetPackageUIdOverride, out EditableSchemaContext context, out PageUpdateResponse response) {
			TargetPackageUIdOverride = targetPackageUIdOverride;
			context = null;
			// All variants in one query: the name alone can resolve to any replacing variant, and the root one
			// (ExtendParent = false) is where the chain is read from, so it is read once per write.
			(JArray variants, string queryError) = PageSchemaMetadataHelper.QuerySysSchemaRows(_applicationClient,
				_serviceUrlBuilder, schemaName, PageSchemaMetadataHelper.AllRows, ("UId", "UId"),
				(ClassicEntitySchemaQuery.ExtendParentColumn, ClassicEntitySchemaQuery.ExtendParentColumn));
			if (variants == null) { response = new PageUpdateResponse { Success = false, Error = queryError }; return false; }
			string rawSchemaUId = variants[0]["UId"]?.ToString();
			if (string.IsNullOrWhiteSpace(rawSchemaUId)) { response = new PageUpdateResponse { Success = false, Error = $"Schema '{schemaName}' metadata is missing UId" }; return false; }
			if (_hierarchyClient == null) {
				context = new EditableSchemaContext {
					SchemaName = schemaName,
					EditableSchemaUId = rawSchemaUId,
					TemplateSchemaUId = rawSchemaUId,
					IsCreateReplacing = false,
					SchemaType = PageSchemaType.Unknown
				};
				response = null;
				return true;
			}
			if (!TryGetDesignPackageUId(rawSchemaUId, schemaName, out string designPackageUId, out response)) return false;
			// The design package above stays resolved from the lookup row, as before this change; only the chain
			// read moves to the root. No row marked as the root: read from the lookup row, and the package-choice
			// check re-reads from the root it finds in that chain, as before.
			string hierarchyAnchorUId = PageHierarchyChain.FindRootVariantUId(variants) ?? rawSchemaUId;
			if (!TryGetHierarchy(hierarchyAnchorUId, designPackageUId, schemaName, out IReadOnlyList<PageDesignerHierarchySchema> hierarchy, out response)) return false;
			PageDesignerHierarchySchema head = hierarchy[0];
			PageSchemaType pageSchemaType = PageSchemaTypeExtensions.FromNumericValue(head.SchemaType);
			string rootUId = PageHierarchyChain.FindRootSchemaUId(hierarchy, schemaName);
			PageDesignerHierarchySchema root = !string.IsNullOrWhiteSpace(rootUId)
				? hierarchy.FirstOrDefault(s => string.Equals(s.UId, rootUId, StringComparison.OrdinalIgnoreCase)) ?? head : head;
			(string editableUId, bool isCreateReplacing) = ResolveEditableUId(head, schemaName, designPackageUId);
			// Fail-closed backstop (mobile): if hierarchy resolution would materialize a REPLACING schema in
			// the design package while the base schema (head) is freshly created / body-empty in a different
			// package, the write would leave that empty base behind — and the Creatio Mobile app loads the
			// empty base and CRASHES. Refuse the write with an actionable fix rather than produce the split.
			// (Web pages legitimately use replacing schemas across apps, so this guard is mobile-only; a
			// non-empty head is a real platform page being replaced and is NOT blocked. The target-schema-uid
			// path bypasses this method entirely and stays available as the escape hatch named below.)
			if (isCreateReplacing && pageSchemaType == PageSchemaType.Mobile && string.IsNullOrWhiteSpace(head.Body)) {
				response = new PageUpdateResponse {
					Success = false,
					Error = $"Refusing to write mobile page '{schemaName}': this would create a REPLACING schema in "
						+ $"design package '{designPackageUId}' and leave the empty base schema '{head.UId}' in package "
						+ $"'{head.PackageName}' unrendered — the Creatio Mobile app loads that empty base and crashes. "
						+ $"Pass target-schema-uid={head.UId} to write the body into the base schema, or create the "
						+ "page directly in the design package."
				};
				return false;
			}
			context = new EditableSchemaContext {
				SchemaName = schemaName,
				EditableSchemaUId = editableUId,
				DesignPackageUId = designPackageUId,
				IsCreateReplacing = isCreateReplacing,
				ParentSchemaUId = isCreateReplacing ? root.UId : null,
				ParentSchemaName = root.Name,
				TemplateSchemaUId = isCreateReplacing ? root.UId : editableUId,
				SchemaType = pageSchemaType,
                ResolvedHierarchy = isCreateReplacing ? null : hierarchy,
				ResolutionHierarchy = hierarchy,
				ResolutionHierarchyAnchorUId = hierarchyAnchorUId,
				RawSchemaUId = rawSchemaUId
			};
			response = null;
			return true;
		}

		private bool TryGetDesignPackageUId(string rawSchemaUId, string schemaName, out string designPackageUId, out PageUpdateResponse response) {
			if (!string.IsNullOrWhiteSpace(TargetPackageUIdOverride)) {
				designPackageUId = TargetPackageUIdOverride;
				response = null;
				return true;
			}
			try {
				designPackageUId = _hierarchyClient.GetDesignPackageUId(rawSchemaUId);
			} catch (Exception ex) {
				designPackageUId = null;
				response = new PageUpdateResponse { Success = false, Error = $"Failed to resolve design package for '{schemaName}': {ex.Message}" };
				return false;
			}
			if (!string.IsNullOrWhiteSpace(designPackageUId)) { response = null; return true; }
			response = new PageUpdateResponse { Success = false, Error = $"Failed to resolve design package for '{schemaName}': no package returned" };
			return false;
		}

		private bool TryGetHierarchy(string anchorSchemaUId, string designPackageUId, string schemaName, out IReadOnlyList<PageDesignerHierarchySchema> hierarchy, out PageUpdateResponse response) {
			try {
				hierarchy = _hierarchyClient.GetParentSchemas(anchorSchemaUId, designPackageUId);
			} catch (Exception ex) {
				hierarchy = null;
				response = new PageUpdateResponse { Success = false, Error = PageHierarchyRecoveryHint.Append($"Failed to load hierarchy for '{schemaName}': {ex.Message}") };
				return false;
			}
			if (hierarchy != null && hierarchy.Count > 0) { response = null; return true; }
			// F1 (ENG-94418 review): an empty hierarchy is not a phantom-cache signal (it has non-phantom
			// causes), so it does not get the recovery hint — only the empty-IN() SqlException does.
			response = new PageUpdateResponse { Success = false, Error = $"Schema '{schemaName}' hierarchy is empty" };
			return false;
		}

		private (string editableUId, bool isCreateReplacing) ResolveEditableUId(PageDesignerHierarchySchema head, string schemaName, string designPackageUId) {
			if (string.Equals(head.PackageUId, designPackageUId, StringComparison.OrdinalIgnoreCase))
				return (head.UId, false);
			string existingInPkg = PageSchemaMetadataHelper.FindExistingSchemaInPackage(_applicationClient, _serviceUrlBuilder, schemaName, designPackageUId);
			// Not a random UId: two writers that both reach this branch must create ONE schema (issue #2038); see
			// ReplacingSchemaUId and TrySaveSchemaConvergingOnConcurrentCreate.
			if (!string.IsNullOrWhiteSpace(existingInPkg))
				return (existingInPkg, false);
			string replacedSchemaName = string.IsNullOrWhiteSpace(head.Name) ? schemaName : head.Name;
			return (ReplacingSchemaUId.For(designPackageUId, replacedSchemaName), true);
		}

		internal sealed class EditableSchemaContext {
            public IReadOnlyList<PageDesignerHierarchySchema> ResolvedHierarchy { get; set; }

			/// <summary>
			/// The chain read while resolving the write target, kept even when a replacing schema will be created
			/// (unlike <see cref="ResolvedHierarchy"/>); also present for <c>target-package-uid</c>.
			/// <c>null</c> for <c>target-schema-uid</c> or when no hierarchy client is available.
			/// </summary>
			public IReadOnlyList<PageDesignerHierarchySchema> ResolutionHierarchy { get; set; }

			/// <summary>
			/// The UId the page name resolved to (any variant); the design package is resolved from it.
			/// </summary>
			public string RawSchemaUId { get; set; }

			/// <summary>
			/// The UId <see cref="ResolutionHierarchy"/> was read from: the root variant when the name lookup marked
			/// one, else <see cref="RawSchemaUId"/>.
			/// </summary>
			public string ResolutionHierarchyAnchorUId { get; set; }
			public string SchemaName { get; set; }
			public string EditableSchemaUId { get; set; }
			public string DesignPackageUId { get; set; }
			/// <summary>
			/// The package UId of the schema DTO this write sends to <c>SaveSchema</c> (its <c>package.uId</c>),
			/// once the DTO is loaded; <c>null</c> before that or when the DTO names none. A require-checksum
			/// comparison uses it to pick the row being overwritten when the schema UId is stored in several
			/// packages.
			/// </summary>
			public string SavedSchemaPackageUId { get; set; }
			public bool IsCreateReplacing { get; set; }
			public string ParentSchemaUId { get; set; }
			public string ParentSchemaName { get; set; }
			public string TemplateSchemaUId { get; set; }
			public PageSchemaType SchemaType { get; set; }
			/// <summary>The schemas the written body layers over, nearest parent first; read once per write by
			/// <see cref="GetInheritedHierarchy"/>. Separate from <see cref="ResolvedHierarchy"/>, which stays
			/// <c>null</c> on the create-replacing path.</summary>
			public IReadOnlyList<PageDesignerHierarchySchema> InheritedHierarchy { get; set; }
		}

		private static (List<string> registered, List<string> updated) UpdateSchemaBody(JObject schemaToSave,
				string body, PageSchemaType schemaType,
				Dictionary<string, string> explicitResources, JArray optionalProperties = null) {
			schemaToSave["body"] = body;
			if (optionalProperties != null) {
				MergeOptionalProperties(schemaToSave, optionalProperties);
			}
			HashSet<string> bodyKeys = ResourceStringHelper.ExtractKeys(body);
			Dictionary<string, string> modelPaths = schemaType == PageSchemaType.Mobile
				? SchemaValidationService.CollectMobileViewModelPaths(body)
				: SchemaValidationService.CollectViewModelPaths(body);
			var dsBoundKeys = modelPaths.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
			var existingStrings = schemaToSave[LocalizableStringsKey] as JArray;
			(JArray cleaned, List<string> registered, List<string> updated) =
				ResourceStringHelper.CleanAndMerge(existingStrings, explicitResources, bodyKeys, dsBoundKeys);
			schemaToSave[LocalizableStringsKey] = cleaned;
			return (registered.Count > 0 ? registered : null, updated.Count > 0 ? updated : null);
		}

		/// <summary>
		/// Authoritative widget-caption resolvability gate. After <see cref="UpdateSchemaBody"/>
		/// has produced the final <c>localizableStrings</c>, this rejects the save when a freshly inserted
		/// widget/container caption binds a localizable key that is neither present in that final set,
		/// nor inherited from the resolved designer hierarchy, nor auto-provided by a DS-bound attribute.
		/// </summary>
		/// <returns>A failure response when a saved inserted widget caption would render raw; otherwise <c>null</c>.</returns>
		private static PageUpdateResponse ValidateInsertedWidgetCaptionsResolve(
				PageUpdateOptions options, JObject schemaToSave, string body, EditableSchemaContext context) {
			// validate=false is the explicit escape hatch for a pre-existing page defect: skip the
			// client-side content checks here rather than at the call site, so TryUpdatePage stays flat.
			if (!options.Validate) {
				return null;
			}
			if (context.SchemaType == PageSchemaType.Mobile) {
				return null;
			}
			// GetSchema's own list omits keys an ancestor's replacing schema in another package declares; they
			// render at runtime, so refusing them was a false refusal (issue #1740). Same set the dry run reads.
			HashSet<string> registeredNames =
				CollectResolvableKeys(schemaToSave[LocalizableStringsKey] as JArray, context);
			HashSet<string> dsBoundKeys = SchemaValidationService.CollectViewModelPaths(body).Keys
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
			SchemaValidationResult result = SchemaValidationService.ValidateInsertedWidgetCaptionsRegistered(
				body, registeredNames, dsBoundKeys);
			if (result.IsValid) {
				return null;
			}
			return new PageUpdateResponse {
				Success = false,
				Error = $"Body contains inserted widget captions bound to unregistered localizable strings: {string.Join("; ", result.Errors)}"
			};
		}

		private static void MergeOptionalProperties(JObject schemaToSave, JArray incoming) {
			var existing = schemaToSave["optionalProperties"] as JArray ?? new JArray();
			var merged = new Dictionary<string, JToken>(StringComparer.OrdinalIgnoreCase);
			foreach (JToken item in existing) {
				string key = item["key"]?.ToString();
				if (!string.IsNullOrWhiteSpace(key)) {
					merged[key] = item;
				}
			}
			foreach (JToken item in incoming) {
				string key = item["key"]?.ToString();
				if (!string.IsNullOrWhiteSpace(key)) {
					merged[key] = item;
				}
			}
			schemaToSave["optionalProperties"] = new JArray(merged.Values);
		}

		private bool TryLoadSchemaForSave(
				string schemaName,
				EditableSchemaContext context,
				out JObject schemaToSave,
				out PageUpdateResponse response) {
			if (!TryGetSchema(context.TemplateSchemaUId, out JObject template, out string loadError)) {
				schemaToSave = null;
				response = new PageUpdateResponse {
					Success = false,
					Error = loadError ?? $"Failed to load schema '{schemaName}'"
				};
				return false;
			}
			schemaToSave = context.IsCreateReplacing
				? BuildNewReplacingSchemaDto(template, context)
				: template;
			response = null;
			return true;
		}

		private bool TryGetSchema(string schemaUId, out JObject schema, out string error, bool recordRefusal = true) {
			var request = new JObject {
				["schemaUId"] = schemaUId,
				["useFullHierarchy"] = false
			};
			string url = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema);
			(JObject response, SiteHttpResponse answer) = PageSchemaMetadataHelper.PostDesignerRequest(_applicationClient,
				url, request.ToString(Formatting.None), recordRefusal);
			if (!(response["success"]?.Value<bool>() ?? false) || response["schema"] is not JObject loaded) {
				if (recordRefusal) {
					SiteResponseCapture.RecordRefusal(answer);
				}
				schema = null;
				error = response["errorInfo"]?["message"]?.ToString() ?? $"Failed to load schema '{schemaUId}'";
				return false;
			}
			schema = loaded;
			error = null;
			return true;
		}

		private static JObject BuildNewReplacingSchemaDto(JObject template, EditableSchemaContext context) {
			string originalName = template["name"]?.ToString() ?? context.SchemaName;
			JObject dto = (JObject)template.DeepClone();
			dto["uId"] = context.EditableSchemaUId;
			dto["name"] = originalName;
			dto["isReadOnly"] = false;
			dto["extendParent"] = true;
			dto[LocalizableStringsKey] = template[LocalizableStringsKey]?.DeepClone() ?? new JArray();
			dto["package"] = new JObject {
				["uId"] = context.DesignPackageUId,
				["name"] = string.Empty
			};
			dto["parent"] = new JObject {
				["uId"] = context.ParentSchemaUId,
				["name"] = context.ParentSchemaName ?? originalName
			};
			dto["body"] = BuildEmptyReplacingBody(originalName, context.SchemaType);
			return dto;
		}

		/// <summary>
		/// Builds an empty diff-form page body: all marker pairs present, every section empty.
		/// </summary>
		/// <param name="schemaName">Schema name for the web <c>define</c> call.</param>
		/// <param name="schemaType">Web or mobile body shape.</param>
		/// <returns>The empty body.</returns>
		internal static string BuildEmptyReplacingBody(string schemaName, PageSchemaType schemaType) {
			if (schemaType == PageSchemaType.Mobile) {
				return "{\n\t\"viewConfigDiff\": [],\n\t\"viewModelConfigDiff\": [],\n\t\"modelConfigDiff\": []\n}";
			}
			return "define(\"" + schemaName + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {\n" +
				"\treturn {\n" +
				"\t\tviewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/,\n" +
				"\t\tviewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,\n" +
				"\t\tmodelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/,\n" +
				"\t\thandlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/,\n" +
				"\t\tconverters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/,\n" +
				"\t\tvalidators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/\n" +
				"\t};\n" +
				"});";
		}

		private bool TrySaveSchema(JObject schemaToSave, PageUpdateOptions options, out PageUpdateResponse response,
				bool soleWrite = true) {
			string saveUrl = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema);
			options.SaveOutcomeUnknown = true;
			// The save is the only write an update-page call sends: everything before it reads, the cache reset
			// and the checksum read run only after it succeeded, and a refused save ends the call. So its refusal
			// is recorded as the refusal of the call's sole write - except the convergence retry's
			// (TrySaveSchemaConvergingOnConcurrentCreate), which is the call's second write.
			// A require-checksum save is never replayed after a re-login: the replay would reach the server after
			// the last checksum or absence read, so an edit committed while the session was renewed would be
			// overwritten under the reported guarantee. The expired-session answer fails the call instead.
			(JObject saveResponse, SiteHttpResponse answer) = PageSchemaMetadataHelper.PostDesignerRequest(
				_applicationClient, saveUrl, schemaToSave.ToString(Formatting.None), soleWrite: soleWrite,
				replayAllowed: !options.RequireChecksum);
			options.SaveOutcomeUnknown = false;
			if (saveResponse["success"]?.Value<bool>() ?? false) {
				TryResetScriptCache();
				response = null;
				return true;
			}
			if (soleWrite) {
				SiteResponseCapture.RecordRefusalOfSoleWrite(answer, PageSchemaMetadataHelper.DesignerRequestAttempts);
			} else {
				SiteResponseCapture.RecordRefusal(answer);
			}
			response = new PageUpdateResponse {
				Success = false,
				Error = BuildSaveErrorMessage(saveResponse)
			};
			return false;
		}

		/// <summary>
		/// Saves the schema and, when this save was to CREATE the replacing schema and failed, retries it once if
		/// the schema exists under its UId by then (issue #2038).
		/// </summary>
		/// <param name="schemaToSave">The payload to save.</param>
		/// <param name="options">The write request.</param>
		/// <param name="context">The resolved target.</param>
		/// <param name="response">The refusal or conflict when the method returns <c>false</c>.</param>
		/// <param name="convergenceWarning">Set when the save was sent a second time into an existing schema.</param>
		/// <remarks>
		/// <para>
		/// The replacing schema's UId is derived from the design package and the page name
		/// (<see cref="ReplacingSchemaUId"/>), so two writers that both decided "create" send one UId. When the other
		/// writer's insert committed first, the platform updates that schema. When the two inserts overlapped, the
		/// unique index on (UId, SysPackageId) refuses this one; a fresh lookup then finds the schema under this very
		/// UId, and the same payload, sent again, updates it. The retry keys on that lookup, never on the error text,
		/// so any other refusal is returned unchanged.
		/// </para>
		/// <para>
		/// A caller that saved against the baseline "the design package holds no schema of the page" (conflict check
		/// applied, no <c>force</c>) gets the conflict a sequential save would give instead
		/// (<see cref="PageConflictReasons.SchemaCreatedExternally"/>): the schema is looked up once more right before
		/// the create, and a refused create that finds the schema is not retried. Under <c>require-checksum</c> that
		/// last read is the strict absence query of <see cref="TryRecheckAbsenceBeforeSave"/>, so no further lookup
		/// runs between it and the save. An <c>append</c> without
		/// <c>force</c> is treated the same way, because it merged its fragment into an empty body. Without that
		/// baseline in <c>replace</c> mode, or with <c>force</c>, the later writer wins, as with two such saves of an
		/// existing schema. The one window left is the other writer's insert committing between that last lookup and
		/// this save.
		/// </para>
		/// </remarks>
		private bool TrySaveSchemaConvergingOnConcurrentCreate(JObject schemaToSave, PageUpdateOptions options,
				EditableSchemaContext context, out PageUpdateResponse response, out string convergenceWarning) {
			convergenceWarning = null;
			// An append that took the create branch merged its fragment into an EMPTY body, so it rests on "no schema
			// of the page in the design package" as much as an explicit absence baseline does: saved into a schema
			// another writer created meanwhile, it would replace that writer's operations instead of adding to them.
			bool absenceExpected = context.IsCreateReplacing && !options.Force
				&& (options.ConflictCheckApplied == true || IsAppendMode(options));
			// A require-checksum create already ran the strict absence query (TryRecheckAbsenceBeforeSave), which
			// refuses an inconclusive read. That query stays the last read before SaveSchema: a second, lenient lookup
			// here would widen the window, and its discarded errors would let a failed read pass as "still absent".
			bool strictAbsenceChecked = options.ConflictGuarantee is PageUpdateResponse.ConflictGuaranteeAbsenceChecked
				or PageUpdateResponse.ConflictGuaranteeParentChecked;
			if (absenceExpected && !strictAbsenceChecked
				&& FindReplacingSchemaInDesignPackage(context) is { } createdMeanwhile) {
				response = CreateSchemaCreatedExternallyConflict(options, createdMeanwhile);
				return false;
			}
			if (TrySaveSchema(schemaToSave, options, out response)) return true;
			if (!context.IsCreateReplacing
				|| !SchemaUIdsMatch(FindReplacingSchemaInDesignPackage(context), context.EditableSchemaUId)) {
				return false;
			}
			if (absenceExpected) {
				response = CreateSchemaCreatedExternallyConflict(options, context.EditableSchemaUId);
				response.Error += " " + RefusedCreateFoundSchemaNote;
				return false;
			}
			convergenceWarning = $"The save that was to create the replacing schema {context.EditableSchemaUId} of "
				+ $"'{context.SchemaName}' in package {context.DesignPackageUId} was refused while that schema came into "
				+ "existence (most likely another save of the page created it at the same time, though this very save "
				+ "may have committed it and still reported a failure); the save was sent once more and replaced its "
				+ "content.";
			// The retry is the call's second write, so its refusal never proves the call applied nothing; it
			// replaces the first save's refusal in the capture (the last refusal wins), and a successful retry
			// leaves the capture unread (only a failed result carries it).
			return TrySaveSchema(schemaToSave, options, out response, soleWrite: false);
		}

		// A refused create that then finds its schema cannot tell another writer's insert from its own insert that
		// committed although the site reported a failure; the conflict says so instead of naming another writer.
		private const string RefusedCreateFoundSchemaNote = "The save that was to create this schema was refused, "
			+ "yet the schema exists now: another save of the page most likely created it at the same time, but this "
			+ "very save may also have committed it and still reported a failure. Either way, re-read the page before "
			+ "saving again.";

		private static PageUpdateResponse CreateSchemaCreatedExternallyConflict(PageUpdateOptions options,
				string actualSchemaUId) =>
			CreateConflictResponse(options, new PageConflictDetails {
				Reason = PageConflictReasons.SchemaCreatedExternally,
				ExpectedChecksum = options.ExpectedChecksum,
				ActualSchemaUId = actualSchemaUId
			});

		// The replacing schema of the page in the design package, or null when there is none or the lookup could not
		// tell (QueryExistingSchemaInPackage reports a transport failure as "none"): either way this save keeps the
		// outcome it would have had without the lookup.
		private string FindReplacingSchemaInDesignPackage(EditableSchemaContext context) {
			string existing = PageSchemaMetadataHelper.FindExistingSchemaInPackage(_applicationClient,
				_serviceUrlBuilder, context.SchemaName, context.DesignPackageUId);
			return string.IsNullOrWhiteSpace(existing) ? null : existing;
		}

		/// <summary>
		/// Mirrors the frontend PageDesigner post-save behaviour by invalidating the workplace
		/// script cache via <c>/rest/WorkplaceService/ResetScriptCache</c>. Without this call,
		/// Creatio serves stale bundle JSON after a schema save — runtime pages omit fresh
		/// replacing schemas and the next <c>GetParentSchemas</c> returns the pre-save hierarchy,
		/// which tricks subsequent update-page calls into the CREATE branch and spawns duplicate
		/// replacing schemas in the design package.
		/// </summary>
		private void TryResetScriptCache() {
			try {
				string resetUrl = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.ResetScriptCache);
				_applicationClient.ExecutePostRequest(resetUrl, string.Empty);
			} catch {
				// Cache reset is best-effort; never block a successful save on it.
			}
		}

		private static string BuildSaveErrorMessage(JObject saveResponse) =>
			AppendActionableHint(PageSchemaMetadataHelper.ParseSaveErrorMessage(saveResponse, "Failed to save page schema"));

		private static string AppendActionableHint(string serverError) {
			if (string.IsNullOrEmpty(serverError)) {
				return serverError;
			}
			if (serverError.Contains("requires an element of type 'Object'", StringComparison.OrdinalIgnoreCase) &&
				serverError.Contains("type 'Array'", StringComparison.OrdinalIgnoreCase)) {
				return serverError + " [hint: this typically happens when re-sending the full get-page body verbatim in " +
					"mode='replace' — the mode in which the body reaches the server; " +
					"backend re-applies existing merges that now conflict with parent hierarchy. " +
					"Send only NEW viewConfigDiff/handlers operations (the new component insert + matching handler), " +
					"not the entire inherited body. See docs://mcp/guides/page-modification for the minimal-diff pattern.]";
			}
			if (serverError.Contains("Item with name", StringComparison.OrdinalIgnoreCase) &&
				serverError.Contains("not found", StringComparison.OrdinalIgnoreCase)) {
				return serverError + " [hint: the schema manager cache may be holding a stale phantom replacing schema " +
					"from an earlier failed save. Restart Creatio to clear the cache, or verify the schema UId via list-pages.]";
			}
			if (serverError.Contains("third-party publisher", StringComparison.OrdinalIgnoreCase) ||
				serverError.Contains("installed from the file archive", StringComparison.OrdinalIgnoreCase)) {
				return serverError + " [hint: the schema is owned by a package whose maintainer differs from the " +
					"current workspace maintainer, so Creatio blocks direct in-place edits. " +
					"Fix by saving into a replacing schema in your design package: call update-page with " +
					"mode=append (auto-detects design package and creates a replacement there) or pass " +
					"target-package-uid explicitly to the app's design package. See " +
					"docs://mcp/guides/page-modification section 'multi-app replacements'.]";
			}
			return serverError;
		}

		private static PageUpdateResponse CreateSuccessResponse(
			PageUpdateOptions options,
			bool dryRun,
			List<string> registeredKeys,
			List<string> updatedKeys) {
			return new PageUpdateResponse {
				Success = true,
				SchemaName = options.SchemaName,
				BodyLength = options.Body.Length,
				DryRun = dryRun,
				ResourcesRegistered = registeredKeys?.Count ?? 0,
				RegisteredResourceKeys = registeredKeys,
				ResourcesUpdated = updatedKeys?.Count ?? 0,
				UpdatedResourceKeys = updatedKeys
			};
		}

		private static PageUpdateResponse ValidateRequiredFields(PageUpdateOptions options) {
			if (string.IsNullOrWhiteSpace(options.SchemaName)) {
				return new PageUpdateResponse { Success = false, Error = "schemaName is required" };
			}
			if (options.RequireChecksum && options.Force) {
				return new PageUpdateResponse { Success = false, Error = RequireChecksumWithForceError };
			}
			if (PageReplacingParentRules.ValidateArguments(options) is { } parentGuardError) {
				return new PageUpdateResponse { Success = false, Error = parentGuardError };
			}
			if (string.IsNullOrWhiteSpace(options.Body)) {
				return new PageUpdateResponse {
					Success = false,
					Error = "body is required and must not be empty. Reuse the get-page body (CLI: raw.body; MCP: the contents of the file at files.bodyFile) instead of bundle or viewConfig fragments."
				};
			}
			return null;
		}

		private static PageUpdateResponse ValidateCommonInput(
			PageUpdateOptions options,
			out Dictionary<string, string> explicitResources,
			out JArray parsedOptionalProperties) {
			parsedOptionalProperties = null;
			if (!SchemaValidationService.TryParseResources(options.Resources, out explicitResources, out _)) {
				return new PageUpdateResponse {
					Success = false,
					Error = InvalidResourcesError
				};
			}
			if (!PageOptionalPropertiesHelper.TryParse(
					options.OptionalProperties, out parsedOptionalProperties, out string optionalPropertiesError)) {
				return new PageUpdateResponse {
					Success = false,
					Error = optionalPropertiesError
				};
			}
			if (!PageResourceRemoval.TryParse(options.RemoveResources, out IReadOnlyList<string> removeKeys)) {
				return new PageUpdateResponse { Success = false, Error = PageResourceRemoval.InvalidPayloadError };
			}
			options.RemoveResourceKeys = removeKeys;
			if (!PageParameterMerger.TryParse(options.PageParameters, out IReadOnlyList<PageParameterSpec> pageParameters,
				out string pageParametersError)) {
				return new PageUpdateResponse { Success = false, Error = pageParametersError };
			}
			options.RequestedPageParameters = pageParameters;
			if (removeKeys.Count > 0 && (options.Force || string.IsNullOrWhiteSpace(options.ExpectedChecksum))) {
				return new PageUpdateResponse { Success = false, Error = PageResourceRemoval.ChecksumRequiredError };
			}
			return null;
		}

		/// <summary>The canonical error for a malformed <c>resources</c> payload.</summary>
		internal const string InvalidResourcesError = "resources must be a valid JSON object string";
		internal const string MobileValidationFailedPrefix = "Mobile page validation failed: ";

		/// <summary>Prefix of the mandatory GH-1752 rejection: an insert/move with a parentName but no propertyName.</summary>
		internal const string PlacementSlotFailurePrefix = "Body places an element without a slot: ";

		// The check runs on the body that would be WRITTEN. In append mode that is the stored body merged with
		// the fragment, so the operation (and its index) may come from the page as an older clio saved it.
		private const string PlacementSlotFailureHint =
			" In append mode the index counts the stored body merged with your fragment: an operation already "
			+ "stored on the page is fixed by appending the same operation with its propertyName, or by saving "
			+ "the corrected get-page body in replace mode.";

		/// <summary>
		/// Text appended to every CONTENT-validation failure so the caller learns about the escape hatch at
		/// the point of failure rather than only from the tool description or the curated contract. Only the
		/// skippable half of the chain carries it - a structural-floor failure is not bypassable and must not
		/// advertise a flag that will not help.
		/// </summary>
		internal const string ValidationEscapeHatchHint =
			" If this defect pre-exists on the page and is unrelated to your edit, re-run with validate=false.";

		/// <summary>
		/// Builds a failure for a rule in the SKIPPABLE half of the chain. The hint itself is NOT appended
		/// here: <see cref="PageUpdateCommand"/> is the CLI-reachable command and <c>Validate</c> carries no
		/// <c>[Option]</c>, so a CLI user would be told to re-run with a flag their parser does not accept.
		/// The response is only MARKED, and the MCP adapter appends the hint for the callers that can act on it.
		/// </summary>
		private static PageUpdateResponse ContentValidationFailure(string error) => new() {
			Success = false,
			Error = error,
			ContentValidationFailure = true
		};

		/// <summary>
		/// Validates the <c>resources</c>, <c>optional-properties</c> and <c>page-parameters</c> argument payloads
		/// WITHOUT parsing the page body or touching the network. Returns the canonical, user-facing error
		/// string for the first malformed payload, or <c>null</c> when all are well-formed (or absent).
		/// Used by the MCP <c>update-page</c> tool to surface a specific, actionable argument error over
		/// the generic whole-body JavaScript syntax error when a body fails to parse but a payload
		/// argument is also malformed (ENG-90640 shadowing fix). The wording is shared with
		/// <see cref="ValidateCommonInput"/> so both code paths report identically.
		/// </summary>
		/// <param name="resources">The <c>resources</c> JSON object string argument, or <c>null</c>.</param>
		/// <param name="optionalProperties">The <c>optional-properties</c> JSON array string argument, or <c>null</c>.</param>
		/// <param name="pageParameters">The <c>page-parameters</c> JSON array string argument, or <c>null</c>.</param>
		/// <returns>The canonical error message for the first malformed payload, or <c>null</c> when valid.</returns>
		public static string ValidateArgumentPayloads(string resources, string optionalProperties,
				string pageParameters = null) {
			if (!SchemaValidationService.TryParseResources(resources, out _, out _)) {
				return InvalidResourcesError;
			}
			if (!PageOptionalPropertiesHelper.TryParse(optionalProperties, out _, out string optionalPropertiesError)) {
				return optionalPropertiesError;
			}
			if (!PageParameterMerger.TryParse(pageParameters, out _, out string pageParametersError)) {
				return pageParametersError;
			}
			return null;
		}

		/// <summary>
		/// Runs the input validation chain. The chain has two halves and <c>validate=false</c> only skips
		/// the second one:
		/// <list type="bullet">
		/// <item>the STRUCTURAL floor - marker integrity (replace mode) and JavaScript syntax on web,
		/// JSON-parses-to-an-object on mobile - always runs, because a body that fails it produces a page
		/// the tool itself can no longer read back;</item>
		/// <item>the CONTENT rules - handler structure, field bindings, insert self-consistency, validator
		/// placement, mobile AMD/shape rules - run only when <see cref="Validate"/> is true.</item>
		/// </list>
		/// </summary>
		private static PageUpdateResponse ValidateInput(
			PageUpdateOptions options,
			PageSchemaType schemaType,
			Dictionary<string, string> explicitResources,
			Func<IReadOnlySet<string>> persistedResourceKeysProvider = null) {
			return schemaType == PageSchemaType.Mobile
				? ValidateMobileInput(options)
				: ValidateWebInput(options, explicitResources, persistedResourceKeysProvider);
		}

		private static PageUpdateResponse ValidateMobileInput(PageUpdateOptions options) {
			// Structural floor - runs even behind validate=false. It is the mobile counterpart of the web
			// syntax gate: a body that is not a JSON object is not a page, and nothing downstream re-checks
			// it (UpdateSchemaBody's only parse, CollectMobileViewModelPaths, is fail-soft).
			SchemaValidationResult structureResult = SchemaValidationService.ValidateMobileBodyStructure(options.Body);
			if (!structureResult.IsValid) {
				return new PageUpdateResponse {
					Success = false,
					Error = MobileValidationFailedPrefix + string.Join("; ", structureResult.Errors)
				};
			}
			if (!options.Validate) {
				return null;
			}
			SchemaValidationResult mobileResult = SchemaValidationService.ValidateMobileBody(options.Body);
			if (!mobileResult.IsValid) {
				return ContentValidationFailure(
					MobileValidationFailedPrefix + string.Join("; ", mobileResult.Errors));
			}
			return null;
		}

		private static PageUpdateResponse ValidateWebInput(
			PageUpdateOptions options,
			Dictionary<string, string> explicitResources,
			Func<IReadOnlySet<string>> persistedResourceKeysProvider = null) {
			// Structural floor - marker integrity and JS syntax run even behind validate=false. A markerless
			// body is valid JavaScript, so it would save, after which PageSchemaSectionReader can no longer
			// extract sections and append-merge is dead on that page. ResolveSyntaxFailure already treats
			// markers as the "is this still a recognizable page" test for the same reason.
			bool isAppendMode = IsAppendMode(options);
			if (isAppendMode) {
				// Append relaxes COMPLETENESS, not recognizability. A fragment may omit sections; a body that
				// carries none at all is always a mistake, and accepting it meant reporting success for a merge
				// that discarded the caller's whole fragment. See ValidateAppendFragmentIsRecognizable.
				SchemaValidationResult fragmentResult =
					SchemaValidationService.ValidateAppendFragmentIsRecognizable(options.Body);
				if (!fragmentResult.IsValid) {
					return new PageUpdateResponse {
						Success = false,
						Error = $"Append body carries no recognizable page section: {string.Join("; ", fragmentResult.Errors)}"
					};
				}
			} else {
				SchemaValidationResult integrityResult = SchemaValidationService.ValidateMarkerIntegrity(options.Body);
				if (!integrityResult.IsValid) {
					return new PageUpdateResponse {
						Success = false,
						Error = $"Body is missing required marker pairs: {string.Join("; ", integrityResult.Errors)}"
					};
				}
			}
			SchemaValidationResult syntaxResult = SchemaValidationService.ValidateJsSyntax(options.Body);
			if (!syntaxResult.IsValid) {
				return new PageUpdateResponse {
					Success = false,
					Error = $"Body contains invalid JavaScript syntax: {string.Join("; ", syntaxResult.Errors)}"
				};
			}
			// Content rules - the half the escape hatch skips.
			if (!options.Validate) {
				return null;
			}
			SchemaValidationResult handlerResult = SchemaValidationService.ValidateHandlerStructure(options.Body);
			if (!handlerResult.IsValid) {
				return ContentValidationFailure($"Body contains invalid handlers: {string.Join("; ", handlerResult.Errors)}");
			}
			(SchemaValidationResult semanticResult, SchemaValidationResult insertSelfConsistencyResult) =
				SchemaValidationService.ValidateFieldLabelResources(
					options.Body, explicitResources, persistedResourceKeysProvider);
			if (!semanticResult.IsValid) {
				return ContentValidationFailure($"Body contains invalid form field bindings: {string.Join("; ", semanticResult.Errors)}");
			}
			if (!insertSelfConsistencyResult.IsValid) {
				return ContentValidationFailure($"Body contains inserted field controls without required bindings or resources: {string.Join("; ", insertSelfConsistencyResult.Errors)}");
			}
			SchemaValidationResult validatorPlacementResult = SchemaValidationService.ValidateValidatorBindingPlacement(options.Body);
			if (!validatorPlacementResult.IsValid) {
				return ContentValidationFailure($"Body contains invalid validator bindings: {string.Join("; ", validatorPlacementResult.Errors)}");
			}
			return null;
		}
	}
}
