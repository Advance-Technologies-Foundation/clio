using System;
using System.Collections.Generic;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command;

/// <summary>
/// Orchestrates the conflict-detection baseline around a page write so that every page-modifying
/// entry point — the CLI <c>update-page</c> verb, the MCP <c>update-page</c> tool, and the MCP
/// <c>sync-pages</c> tool — discovers and refreshes the on-disk baseline identically. The baseline
/// itself lives in <c>.clio-pages/{schema}/meta.json</c> and is owned by <see cref="PageBaselineStore"/>;
/// this service is the single chokepoint that arms the in-memory check before a save and persists the
/// fresh checksum afterwards. All operations are best-effort and fail toward "no check" — a missing,
/// legacy, or foreign-environment baseline must never block a write with a false conflict.
/// </summary>
public interface IPageBaselineGuard {

	/// <summary>
	/// Discovers the on-disk baseline for the page targeted by <paramref name="options"/> and, when it
	/// was captured against the same environment, arms the external-modification check by populating
	/// <see cref="PageUpdateOptions.ExpectedChecksum"/>, <see cref="PageUpdateOptions.ExpectedSchemaUId"/>,
	/// and <see cref="PageUpdateOptions.ExpectedSchemaAbsent"/> on <paramref name="options"/>.
	/// </summary>
	/// <param name="options">The pending write request. Mutated in place when a baseline is armed.</param>
	/// <param name="outputDirectory">Optional anchor override (MCP <c>output-directory</c>); <c>null</c> for the CLI.</param>
	/// <returns>
	/// The resolved <c>meta.json</c> path (may be <c>null</c> when resolution itself failed),
	/// <c>RefreshBaseline</c> — whether the on-disk baseline must be moved forward AFTER a successful save,
	/// which is NOT the same question as whether the conflict check runs (it runs whenever
	/// <see cref="PageUpdateOptions.ExpectedChecksum"/> is set, pinned or armed) — and a diagnostic
	/// <c>Warning</c> the caller must surface on its response
	/// envelope (<c>null</c> on the normal path). When a caller already pinned
	/// <see cref="PageUpdateOptions.ExpectedChecksum"/>
	/// explicitly (CLI <c>--expected-checksum</c> or MCP <c>checksum</c>), that manual checksum wins the
	/// comparison and is left untouched, and NEITHER the baseline's schema UId nor its schema-absent marker
	/// is armed from disk — the comparison already runs against the resolved target schema, so a matching
	/// pin proves the caller read that schema and a stale on-disk identity must not veto it — but if a
	/// matching on-disk baseline exists, <c>RefreshBaseline</c> is still <see langword="true"/> so the
	/// post-save refresh moves that baseline forward to the new checksum, instead of leaving it pinned at
	/// the overwritten value (which would raise a false conflict on the next unpinned save).
	/// When <see cref="PageUpdateOptions.TargetPackageUId"/> or <see cref="PageUpdateOptions.TargetSchemaUId"/>
	/// is supplied, nothing is armed directly and the disk-derived identity halves are cleared, because the
	/// target is resolved only after this method returns. An environment-matched baseline is carried as a
	/// CONDITIONAL one instead: keyed by its editable schema UId, or, when it recorded no editable schema
	/// and the selector is <c>target-package-uid</c>, by the design package <c>get-page</c> resolved. The
	/// update command applies it once the resolved target turns out to be the one described. Both selector
	/// kinds KEEP a caller-supplied checksum: the command compares the pin with the resolved schema. This
	/// protects a target-package-uid write when it names the existing package, and fails safe with a
	/// checksum conflict when the pin came from another schema. Either way the method reports
	/// <c>RefreshBaseline: false</c> with a warning.
	/// <para>
	/// The warning exists because "no check" is a legitimate outcome AND a failure mode, and the two used
	/// to be indistinguishable. An unpinned, unforced save with no usable baseline reports that detection
	/// did not run and why; an anchor that could not be resolved reports that detection is disarmed.
	/// It is a warning and never an exception: a discovery failure must not fail a write the caller is entitled to make.
	/// </para>
	/// </returns>
	(string MetaFilePath, bool RefreshBaseline, string Warning) TryArm(PageUpdateOptions options, string outputDirectory);

	/// <summary>
	/// After a successful, non-dry-run save with an armed baseline: persists the fresh post-save
	/// checksum into the existing <c>meta.json</c>, or removes the baseline block when the command
	/// could not obtain fresh metadata — so the next write never compares against a stale checksum.
	/// </summary>
	/// <param name="metaFilePath">The <c>meta.json</c> path returned by <see cref="TryArm"/>.</param>
	/// <param name="options">The write request whose environment identity the refreshed baseline records.</param>
	/// <param name="response">The successful response carrying <c>NewChecksum</c>/<c>NewModifiedOn</c>/<c>SavedSchemaUId</c>.</param>
	/// <returns>
	/// <c>null</c> when the baseline was persisted (or legitimately not present); otherwise a diagnostic
	/// the caller must surface as a response WARNING. Never throws: the save has already landed on the
	/// server, so turning a lost refresh into a failed response would misreport a successful write —
	/// strictly worse than the silent loss it replaces. The warning is what makes the loss visible.
	/// </returns>
	string RefreshOrDrop(string metaFilePath, PageUpdateOptions options, PageUpdateResponse response);

	/// <summary>
	/// After a successful save made by a command that does not arm a conflict check (for example
	/// <c>localize-page</c>): when an on-disk <c>.clio-pages/{schema}/meta.json</c> baseline exists for
	/// <paramref name="schemaName"/> in the same environment AND still describes the schema as it was right
	/// before this save, moves its checksum forward (through <see cref="RefreshOrDrop"/>, the single
	/// <c>meta.json</c> writer). Without it the caller's next <c>update-page</c> is refused as "modified outside
	/// this session" for a save it made itself.
	/// </summary>
	/// <remarks>
	/// A baseline whose checksum differs from <paramref name="preSaveChecksum"/> was already stale: somebody
	/// changed the page after the <c>get-page</c> that wrote it. Refreshing it would erase the only local record
	/// of that change and let the next <c>update-page</c> overwrite it silently, so the file is left untouched
	/// and <see cref="StaleBaselineWarningFormat"/> is returned instead. When the pre-save checksum could not be
	/// read the baseline can not be proven current, so it is also left untouched and
	/// <see cref="UnprovenBaselineWarningFormat"/> is returned. When the post-save checksum could not be read the
	/// baseline block is removed and <see cref="DroppedBaselineWarningFormat"/> is returned, so the caller knows to
	/// run <c>get-page</c> again.
	/// </remarks>
	/// <param name="environment">Environment identity of the save, recorded in the refreshed baseline.</param>
	/// <param name="schemaName">Page schema name the baseline is keyed by.</param>
	/// <param name="savedSchemaUId">UId of the schema that was saved.</param>
	/// <param name="outputDirectory">Optional anchor of the <c>.clio-pages</c> tree (the <c>output-directory</c>
	/// passed to <c>get-page</c>); <see langword="null"/> resolves it the way <c>get-page</c> does by default.</param>
	/// <param name="preSaveChecksum"><c>SysSchema.Checksum</c> of the saved schema read immediately before the save;
	/// <see langword="null"/> when that read failed.</param>
	/// <param name="readSavedMetadata">Reads the post-save <c>SysSchema</c> checksum and modification date. Called
	/// only when a matching, current baseline exists, so a page without one costs no extra request. A
	/// <see langword="null"/> checksum removes the baseline block instead of keeping a stale one, and is reported.</param>
	/// <returns><see langword="null"/> when nothing had to be reported; otherwise a diagnostic the caller surfaces as
	/// a response warning. Never throws for a baseline problem.</returns>
	string RefreshAfterSave(
		EnvironmentOptions environment,
		string schemaName,
		string savedSchemaUId,
		string outputDirectory,
		string preSaveChecksum,
		Func<(string Checksum, string ModifiedOn)> readSavedMetadata);
}

/// <inheritdoc />
public sealed class PageBaselineGuard : IPageBaselineGuard {

	/// <summary>
	/// Single source of truth for the advice appended to every uncorroborated / divergent pinned-checksum
	/// warning. The three exits that emit it carried a character-for-character copy each, and the tests
	/// assert on it with <c>Contain(...)</c> against a space-joined string - so rewording one copy would
	/// have gone unnoticed.
	/// </summary>
	internal const string PinnedChecksumMergeAdvice =
		"If it was copied out of a conflict response rather than from a fresh get-page, this save "
		+ "overwrites the change that caused the conflict - re-read the page and merge before saving.";

	/// <summary>
	/// Advice appended to the "did not run" warning when re-running <c>get-page</c> arms the check.
	/// </summary>
	private const string GetPageArmingAdvice =
		"To have it checked, run get-page for this page first (same environment and output-directory), "
		+ "or pass the editable.checksum from that get-page as the checksum (MCP checksum, CLI "
		+ "--expected-checksum).";

	/// <summary>
	/// Warning returned by <see cref="RefreshAfterSave"/> when the on-disk baseline did not describe the page as
	/// it was right before the save. <c>{0}</c> is the schema name.
	/// </summary>
	internal const string StaleBaselineWarningFormat =
		"The .clio-pages baseline of '{0}' was stale (the page changed after the get-page that wrote it), so it was "
		+ "left unchanged; update-page will report the conflict. Re-read the page with get-page and merge before saving.";

	/// <summary>
	/// Warning returned by <see cref="RefreshAfterSave"/> when the checksum read right before the save failed, so the
	/// on-disk baseline could not be compared with the page as it was before the save. <c>{0}</c> is the schema name.
	/// </summary>
	internal const string UnprovenBaselineWarningFormat =
		"The .clio-pages baseline of '{0}' was left unchanged because the page checksum could not be read before the "
		+ "save, so the baseline could not be proven current; update-page may report a conflict for this save. Re-read "
		+ "the page with get-page before update-page.";

	/// <summary>
	/// Warning returned by <see cref="RefreshAfterSave"/> when the baseline was current but the checksum read after
	/// the save failed, so the baseline was removed instead of refreshed. <c>{0}</c> is the schema name.
	/// </summary>
	internal const string DroppedBaselineWarningFormat =
		"The .clio-pages baseline of '{0}' was removed because the saved checksum could not be read; run get-page "
		+ "again before update-page.";

	private readonly IFileSystem _fileSystem;
	private readonly IInterprocessFileGate _fileGate;
	private readonly IPageBaselineRequestIdentity _requestIdentity;

	/// <summary>
	/// Initializes a new instance of the <see cref="PageBaselineGuard"/> class.
	/// </summary>
	/// <param name="fileSystem">File-system abstraction used to read and rewrite <c>meta.json</c>.</param>
	/// <param name="fileGate">
	/// Interprocess gate that serialises every <c>meta.json</c> read-modify-write against other clio
	/// processes working in the same workspace. Optional with a <c>null</c> default only so the existing
	/// target-typed test instantiations across the page-tool fixtures keep compiling; in production the
	/// container always supplies it, and a <c>null</c> gate degrades to the pre-gate direct write.
	/// </param>
	/// <param name="requestIdentity">
	/// Tells whose baseline a call may use when it brought its own credentials; <c>null</c> means that no call does.
	/// </param>
	public PageBaselineGuard(IFileSystem fileSystem, IInterprocessFileGate fileGate = null,
		IPageBaselineRequestIdentity requestIdentity = null) {
		_fileSystem = fileSystem;
		_fileGate = fileGate;
		_requestIdentity = requestIdentity;
	}

	// A design-package UId read from a local file in canonical GUID form, or null when it is not a GUID.
	private static string ToCanonicalPackageUId(string designPackageUId) =>
		Guid.TryParse(designPackageUId, out Guid packageUId) ? packageUId.ToString("D") : null;

	/// <inheritdoc />
	public (string MetaFilePath, bool RefreshBaseline, string Warning) TryArm(PageUpdateOptions options, string outputDirectory) {
		// A caller-pinned checksum (CLI --expected-checksum, MCP `checksum`) is honored verbatim: it wins
		// the comparison and is never overwritten from disk. The schema-absent marker is still armed from
		// the on-disk baseline on the unpinned path only, and the baseline's schema UId likewise - see the
		// arming block below for why a pin makes the disk-derived UId the weaker witness (issue #1320).
		// Normalize the pin ONCE, here, at the choke point every caller reaches - not at an individual
		// mapper. The arming predicate below is whitespace-tolerant (IsNullOrWhiteSpace) while the
		// comparison downstream is a strict Ordinal one (PageUpdateOptions.cs:437), so a padded value arms
		// the check and then fails it, reporting a ChecksumMismatch that never happened. The MCP mapper
		// trims its own argument, but the CLI `--expected-checksum` is bound verbatim by CommandLineParser
		// and is never trimmed, so a value passed with a trailing newline - the natural shape when it is
		// piped from a file or from a shell substitution that keeps it - produced exactly the false
		// conflict this change set exists to remove. Whitespace-only collapses
		// to null so it stays equivalent to "not supplied" rather than arming the guard with nothing to
		// compare.
		options.ExpectedChecksum = string.IsNullOrWhiteSpace(options.ExpectedChecksum)
			? null
			: options.ExpectedChecksum.Trim();
		options.DetectionDidNotRunWarning = null;
		options.ConditionalBaselineWarning = null;
		bool callerPinnedChecksum = !string.IsNullOrWhiteSpace(options.ExpectedChecksum);
		// A blank schema name has no baseline folder, and the save fails with the tool's own "schema-name is
		// required". The path builder refuses a blank name by throwing, which the catch below would turn into
		// a second, misleading "DISARMED ... not a plain page schema name" warning next to that error.
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			return (null, false, null);
		}
		// A selector means nothing can be armed HERE: the target is resolved only after this method returns.
		// The baseline is keyed by schema name alone and `get-page` has no redirect option, so both the
		// on-disk baseline and any checksum copied out of a get-page response describe the schema the
		// hierarchy resolver picks automatically - not necessarily the one --target-package-uid /
		// --target-schema-uid sends the write to. Arming from it produced a false schema-uid-mismatch or
		// schema-deleted-externally on a real redirect, and reporting armed let RefreshOrDrop stamp the
		// REDIRECTED schema's identity into the schema-name-keyed baseline, so the next ordinary save was
		// refused too. The selector path therefore only carries the baseline as a conditional one.
		if (!string.IsNullOrWhiteSpace(options.TargetPackageUId)
			|| !string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
			return ArmForSelectorTargetedWrite(options, outputDirectory, callerPinnedChecksum);
		}
		string metaFilePath;
		string resolveWarning;
		try {
			// H1: reading the process-global cwd to resolve the meta.json anchor must serialize against
			// the MCP workspace tools that PIN cwd. In the MCP path this runs under the per-tenant lock
			// (ordering per-tenant → CwdLock); in the single-threaded CLI path CwdLock is uncontended.
			lock (McpToolExecutionLock.CwdLock) {
				metaFilePath = PageBaselineStore.ResolveMetaFilePath(
					_fileSystem,
					_fileSystem.Directory.GetCurrentDirectory(),
					Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
					ClioRuntimePaths.Home,
					outputDirectory,
					options.BodyFile,
					options.SchemaName,
					out resolveWarning);
			}
		} catch (Exception ex) {
			// A malformed anchor/body-file path must not break the write — degrade to no LOCAL check, but say
			// so: silently skipping the check is exactly the invisible failure AC-02 removes. "DISARMED" is
			// only true when nothing governs the comparison. On a pinned save it is affirmatively FALSE:
			// TryCheckForExternalModification gates on ExpectedChecksum alone and never consults the returned flag, so
			// detection runs, driven entirely by a client-supplied baseline that nothing local can
			// corroborate. Telling the caller it is off would be the more dangerous of the two errors.
			// REDACTED: this reaches the MCP response and usually a third-party model, and the message of a
			// path-resolution failure routinely carries an absolute path including the user name. The same
			// redactor is applied to the sibling persisted-resource-key warning in this change set.
			string failureDetail = SensitiveErrorTextRedactor.Redact(ex.Message);
			return (null, false, callerPinnedChecksum
				? $"The checksum pinned for '{options.SchemaName}' governs this save but could not be corroborated "
					+ $"locally: the .clio-pages baseline location could not be resolved ({failureDetail}). "
					+ PinnedChecksumMergeAdvice
				: $"External-modification detection is DISARMED for '{options.SchemaName}': the .clio-pages "
					+ $"baseline location could not be resolved ({failureDetail}).");
		}
		// The whole model is read, not just the baseline block: an absence baseline is bound to the design
		// package get-page resolved, which only the page block records.
		PageMetaFileModel meta = PageBaselineStore.TryReadMetaFile(
			_fileSystem, _fileGate, metaFilePath, out string readWarning);
		PageBaselineInfo baseline = meta?.Baseline;
		// ACCUMULATE, never `??=` into one slot. The discovery warnings and the pinned-save trace describe
		// DIFFERENT facts and co-occur on exactly the path where the pin is least trustworthy:
		// TryReadBaseline sets readWarning only when .clio-pages/meta.json exists but cannot be read or
		// deserialized, and on that path it also returns a null baseline - so a single slot filled by the
		// corrupt-meta warning silently swallowed the trace saying an uncorroborated pin is driving the
		// save. ResolveMetaFilePath's malformed-body-file warning collided the same way.
		List<string> warnings = new();
		AddWarning(warnings, readWarning);
		// The resolve warning embeds the raw body-file path, so it is redacted for the same reason as the
		// failure detail above: it travels to the MCP caller verbatim.
		AddWarning(warnings, SensitiveErrorTextRedactor.Redact(resolveWarning));
		bool baselineMatchesEnvironment =
			PageBaselineStore.MatchesEnvironment(
				baseline, options.Environment, options.Uri, _requestIdentity?.Current);
		if (baseline is null || !baselineMatchesEnvironment) {
			if (callerPinnedChecksum) {
				// The pin still GOVERNS the save on this path: TryCheckForExternalModification gates on
				// ExpectedChecksum alone and never consults the returned flag. So a pinned overwrite used to reach the
				// server with no trace at all whenever no local baseline matched - and the two commonest
				// causes are documented-normal, not exotic: an explicit output-directory anchor, and an
				// --uri/--login invocation that cannot satisfy MatchesEnvironment. "Uncorroborated" is a
				// weaker statement than "divergent", so the wording differs from the block below, but
				// staying silent is exactly the invisible bypass this guard exists to expose.
				AddWarning(warnings,
					$"The checksum pinned for '{options.SchemaName}' governs this save but could not be "
					+ "corroborated locally: no .clio-pages baseline was found for this anchor and environment. "
					+ PinnedChecksumMergeAdvice);
			} else if (!options.Force) {
				// An unpinned save with no applicable baseline reaches the server unchecked. A forced save
				// skips the check by request, so the arming advice does not apply to it.
				AddDetectionDidNotRunWarning(warnings, options,
					DescribeMissingBaseline(metaFilePath, readWarning, baseline, baselineMatchesEnvironment),
					GetPageArmingAdvice);
			}
			return (metaFilePath, false, JoinWarnings(warnings));
		}
		// The schema-identity half of the baseline is armed on the UNPINNED path only. A caller-pinned
		// checksum asserts "an editable schema existed and had this checksum", so a stale on-disk
		// `editableSchemaExists: false` must not veto it - arming it there produced a false
		// schema-created-externally on a save whose pin matched the server, and, when the schema had since
		// been deleted, skipped the checksum comparison altogether (IsCreateReplacing short-circuits before
		// it). The disk-derived schema UId is the weaker witness for the same reason: the comparison runs
		// against the checksum of the RESOLVED target schema, so a matching pin already proves the caller
		// read exactly that schema, while a stale on-disk UId would refuse it as schema-uid-mismatch. A
		// genuine identity change is still refused - the content differs, so the checksum comparison
		// reports checksum-mismatch instead (issue #1320).
		options.ExpectedSchemaAbsent = !baseline.EditableSchemaExists && !callerPinnedChecksum;
		// The absence marker describes one design package. Carried in canonical form (it comes from a local
		// file) so that a require-checksum save can refuse a destination the agent never read.
		options.ExpectedSchemaAbsentDesignPackageUId =
			options.ExpectedSchemaAbsent ? ToCanonicalPackageUId(meta.Page?.DesignPackageUId) : null;
		if (callerPinnedChecksum) {
			// The explicit checksum wins the comparison, so it is left untouched. The matching on-disk
			// baseline must still move forward after the save: report armed so RefreshOrDrop persists the
			// post-save checksum. Otherwise the next unpinned save auto-arms from a now-superseded
			// checksum and raises a false conflict.
			AppendPinnedBaselineDivergenceWarnings(warnings, options, baseline);
			return (metaFilePath, true, JoinWarnings(warnings));
		}
		options.ExpectedChecksum = baseline.Checksum;
		options.ExpectedSchemaUId = baseline.EditableSchemaUId;
		return (metaFilePath, true, JoinWarnings(warnings));
	}

	/// <summary>
	/// Records the machine-readable trace for a pinned save whose pin disagrees with the baseline clio
	/// last recorded for this page, and — on that same path only — the fact that the schema-identity half
	/// is not armed.
	/// </summary>
	/// <remarks>
	/// The bypass this guards against is: a save is refused, the caller copies actualChecksum out of
	/// conflictDetails, resubmits the SAME body with the new pin, and the guard passes - the other
	/// author's edit is gone, the response says success:true / conflict:false, and RefreshOrDrop then
	/// rewrites meta.json to the post-save checksum, erasing the only local record that the pin ever
	/// diverged. Without this, a caller that took the bypass and a caller that made a legitimate
	/// up-to-date save are byte-identical on the wire. Guidance prose is not enough for something only a
	/// machine reads.
	/// <para>
	/// The schema UId is deliberately not armed from disk - a stale on-disk UId refused saves whose pin
	/// matched the server, which is the false positive this change set removes - but SysSchema.Checksum is
	/// CONTENT-derived, so two schemas carrying a verbatim-copied body share it: a matching pin proves the
	/// caller read a schema with this content, not that it read THIS schema. While the pin agrees with the
	/// recorded baseline the local record corroborates both halves and there is nothing to report; once it
	/// diverges, neither half is corroborated any more, and the identity the caller can no longer see is
	/// the one that decides which package the write lands in.
	/// </para>
	/// </remarks>
	private static void AppendPinnedBaselineDivergenceWarnings(
		List<string> warnings, PageUpdateOptions options, PageBaselineInfo baseline) {
		bool pinDivergesFromBaseline = !string.IsNullOrWhiteSpace(baseline.Checksum)
			&& !string.Equals(baseline.Checksum, options.ExpectedChecksum, StringComparison.Ordinal);
		if (!pinDivergesFromBaseline) {
			return;
		}
		AddWarning(warnings,
			$"The checksum pinned for '{options.SchemaName}' differs from the baseline clio last "
			+ "recorded for this page. " + PinnedChecksumMergeAdvice);
		if (string.IsNullOrWhiteSpace(baseline.EditableSchemaUId)) {
			return;
		}
		AddWarning(warnings,
			$"The schema-identity check is not armed for this pinned save of '{options.SchemaName}', "
			+ $"and clio last recorded schema {baseline.EditableSchemaUId} for this page and "
			+ "environment. A checksum is derived from the page content, so a matching pin does not "
			+ "by itself prove the write is landing on that same schema; pass target-schema-uid "
			+ "when the target matters.");
	}

	/// <summary>
	/// Handles a write carrying <c>--target-package-uid</c> / <c>--target-schema-uid</c>: arms nothing
	/// from disk directly, carries the on-disk baseline forward as a CONDITIONAL one, and decides whether
	/// a caller-supplied checksum survives.
	/// </summary>
	/// <remarks>
	/// A selector is not proof of a redirect. Naming the package that ALREADY owns the schema resolves to
	/// exactly the schema the baseline describes, and dropping the baseline there removed the conflict
	/// protection every unpinned caller relies on: the same stale body that was correctly refused without
	/// the selector saved with <c>success: true</c> with it, losing the other writer's change. The target
	/// is resolved after this method returns, so the decision cannot be taken here - the baseline is
	/// instead handed over as <see cref="PageUpdateOptions.ConditionalBaselineSchemaUId"/> and promoted by
	/// the update command only once the resolved schema turns out to be that same one. A baseline that
	/// recorded no editable schema has no UId, so it is handed over as
	/// <see cref="PageUpdateOptions.ConditionalBaselineDesignPackageUId"/> instead and promoted when the
	/// resolved design package is the one <c>get-page</c> resolved (issue #1741). A target that resolves
	/// elsewhere still leaves everything dropped, which is the redirect case this method exists for.
	/// <para>
	/// The "did not run" trace is reserved for the case where nothing on disk can be matched to the target.
	/// It names the cause it finds. It used to say "redirect" on every such path, also when the selector named
	/// the resolved package and the real cause was a missing baseline, which leaves the same save unchecked
	/// without the selector too.
	/// </para>
	/// </remarks>
	private (string MetaFilePath, bool RefreshBaseline, string Warning) ArmForSelectorTargetedWrite(
		PageUpdateOptions options, string outputDirectory, bool callerPinnedChecksum) {
		// A redirect makes the on-disk baseline inapplicable, but it must not make an explicit checksum
		// disappear. The command resolves the target after this method returns; retaining the pin lets
		// TryCheckForExternalModification compare it with the actual resolved schema. That preserves the
		// protection when target-package-uid names the package that already owns the schema, and fails safe
		// with a checksum conflict when the pin came from a different target.
		// The DISK-derived halves are dropped for both kinds - that part is the real fix: the baseline
		// is keyed by schema name alone and get-page has no redirect option, so nothing on disk
		// describes the redirected schema. Arming from it produced a false schema-uid-mismatch or
		// schema-deleted-externally, and reporting armed let RefreshOrDrop stamp the REDIRECTED
		// schema's identity into the schema-name-keyed baseline, refusing the next ordinary save too.
		options.ExpectedSchemaUId = null;
		options.ExpectedSchemaAbsent = false;
		options.ExpectedSchemaAbsentDesignPackageUId = null;
		// Read the on-disk baseline for a PINNED save too. Its checksum must not arm anything - the pin is
		// the stronger, explicitly supplied witness and keeps governing the conflict check - but its schema
		// identity is what tells the command, after the target is resolved, whether this write landed on
		// the very page the baseline describes. Without that the baseline was left untouched by a
		// successful pinned same-target save and the caller's NEXT unpinned save conflicted with its own
		// previous one (issue #1538).
		string metaFilePath = TryResolveMetaFilePath(options, outputDirectory);
		// Best-effort: a baseline that cannot be located or read simply leaves the pre-existing
		// behaviour (nothing armed) rather than failing a save.
		List<string> selectorWarnings = new();
		PageMetaFileModel meta = null;
		string readWarning = null;
		if (metaFilePath is not null) {
			meta = PageBaselineStore.TryReadMetaFile(_fileSystem, _fileGate, metaFilePath, out readWarning);
			// Surfaced for the same reason as on the non-selector path: TryReadMetaFile sets this only
			// when meta.json EXISTS but cannot be read or deserialized, and swallowing it left a pinned
			// selector save unable to explain why no baseline decision was taken.
			AddWarning(selectorWarnings, readWarning);
		}
		PageBaselineInfo baseline = meta?.Baseline;
		bool baselineMatchesEnvironment =
			PageBaselineStore.MatchesEnvironment(
				baseline, options.Environment, options.Uri, _requestIdentity?.Current);
		if (baselineMatchesEnvironment && !string.IsNullOrWhiteSpace(baseline.EditableSchemaUId)) {
			options.ConditionalBaselineSchemaUId = baseline.EditableSchemaUId;
			return CarryConditionalBaseline(options, metaFilePath, baseline, callerPinnedChecksum, selectorWarnings,
				describedTarget: $"schema {baseline.EditableSchemaUId}",
				matchingTarget: $"the schema it describes ({baseline.EditableSchemaUId})");
		}
		// A baseline that recorded NO editable schema (get-page reported willCreateReplacingInDesignPackage)
		// has no schema UId to compare the target with, but it still describes one write: the one that
		// lands in the design package get-page resolved. A target-package-uid naming that package is that
		// write, and dropping the baseline there removed the schema-created-externally check the same save
		// gets without the selector (issue #1741). A target-schema-uid bypasses package resolution
		// altogether, so it can never be matched to a package and keeps the baseline dropped. The recorded
		// value is carried only when it is a GUID, in canonical form: it comes from a local file and ends
		// up both in the comparison and in a warning the caller reads.
		bool baselineRecordedNoEditableSchema = baselineMatchesEnvironment && !baseline.EditableSchemaExists;
		string recordedDesignPackageUId =
			baselineRecordedNoEditableSchema ? ToCanonicalPackageUId(meta.Page?.DesignPackageUId) : null;
		if (recordedDesignPackageUId is not null && string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
			options.ConditionalBaselineDesignPackageUId = recordedDesignPackageUId;
			return CarryConditionalBaseline(options, metaFilePath, baseline, callerPinnedChecksum, selectorWarnings,
				describedTarget: $"design package {recordedDesignPackageUId} (no editable schema recorded yet)",
				matchingTarget: $"the design package it was captured for ({recordedDesignPackageUId}, where it "
					+ "recorded no editable schema yet)");
		}
		// Nothing on disk can be matched to this target. Say WHY: the old wording claimed a redirect on
		// every path that reached here, also when the selector named the resolved package and the real
		// cause was a missing baseline, which leaves the same save unchecked without the selector too.
		string cause = DescribeWhyNoBaselineApplies(
			metaFilePath, readWarning, baseline, baselineMatchesEnvironment, recordedDesignPackageUId);
		if (callerPinnedChecksum) {
			// The pin stays and still governs the save: TryCheckForExternalModification gates on
			// ExpectedChecksum alone. Nothing local corroborates it, which is what the trace says.
			AddWarning(selectorWarnings,
				$"The checksum pinned for '{options.SchemaName}' governs this save but could not be "
				+ $"corroborated locally: {cause}. The pin is still compared with the resolved target; if it "
				+ "came from another schema, the save is refused. " + PinnedChecksumMergeAdvice);
			return (null, false, JoinWarnings(selectorWarnings));
		}
		// A forced save skips the check by request, so it gets no did-not-run warning. A guarded create
		// (ENG-109662) is checked against the replaced layer instead, so it is not unchecked either.
		if (options.Force || options.HasParentGuard) {
			return (metaFilePath, false, JoinWarnings(selectorWarnings));
		}
		// The arming advice depends on the cause. A recorded design package reaches this point only on the
		// target-schema-uid path, and there get-page cannot help: it writes the same absent-schema baseline
		// again, and no editable schema exists to supply an editable.checksum.
		string armingAdvice = recordedDesignPackageUId is not null
			? "To have it checked, save without target-schema-uid, or with target-package-uid set to the "
				+ $"design package {recordedDesignPackageUId} instead."
			: GetPageArmingAdvice;
		AddDetectionDidNotRunWarning(selectorWarnings, options, cause, armingAdvice);
		return (metaFilePath, false, JoinWarnings(selectorWarnings));
	}

	/// <summary>
	/// Builds the warning for an unpinned save that reaches the server without the external-modification check.
	/// </summary>
	/// <param name="schemaName">The page schema being saved.</param>
	/// <param name="cause">Why no baseline applies, as a clause.</param>
	/// <param name="armingAdvice">How the caller arms the check, as one or more sentences.</param>
	private static string DetectionDidNotRunWarning(string schemaName, string cause, string armingAdvice) =>
		$"{DetectionDidNotRunPrefix}'{schemaName}': {cause}. The write proceeds unchecked. " + armingAdvice;

	private const string DetectionDidNotRunPrefix = "External-modification detection did not run for this save of ";

	/// <summary>
	/// Adds the did-not-run warning and records it on <paramref name="options"/>, so
	/// <see cref="ForSaveOutcome"/> can drop exactly that text from a failed save.
	/// </summary>
	private static void AddDetectionDidNotRunWarning(
		List<string> warnings, PageUpdateOptions options, string cause, string armingAdvice) {
		options.DetectionDidNotRunWarning = DetectionDidNotRunWarning(options.SchemaName, cause, armingAdvice);
		warnings.Add(options.DetectionDidNotRunWarning);
	}

	/// <summary>
	/// Returns the <see cref="TryArm"/> warning that applies to a save with the given outcome. A save that
	/// failed before its request was sent, or that the server refused, drops the did-not-run warning and the
	/// conditional-baseline warning, because no write proceeded. Otherwise the conditional-baseline warning is
	/// replaced with what actually happened: the check was applied, or the save was NOT checked and where the
	/// write went (ENG-103711). Every other guard warning is kept.
	/// </summary>
	/// <param name="warning">The warning returned by <see cref="TryArm"/>.</param>
	/// <param name="options">The options passed to <see cref="TryArm"/> and to the save.</param>
	/// <param name="saveSucceeded">Whether the save, or the dry run, succeeded.</param>
	public static string ForSaveOutcome(string warning, PageUpdateOptions options, bool saveSucceeded) {
		bool noWriteProceeded = !saveSucceeded && !options.SaveOutcomeUnknown;
		string kept = noWriteProceeded
			? ReplaceRecordedWarning(warning, options.DetectionDidNotRunWarning, null)
			: warning;
		return ReplaceRecordedWarning(kept, options.ConditionalBaselineWarning,
			noWriteProceeded ? null : DescribeConditionalBaselineOutcome(options));
	}

	/// <summary>
	/// States, after the target was resolved, whether a save that carried a conditional baseline was checked.
	/// Returns the pre-save condition unchanged when the target was never resolved, so nothing is claimed
	/// that clio does not know.
	/// </summary>
	private static string DescribeConditionalBaselineOutcome(PageUpdateOptions options) {
		if (options.ConflictCheckApplied is null) {
			return options.ConditionalBaselineWarning;
		}
		// A guarded create was checked against the layer it replaces (conflictGuarantee parent-checked); a
		// baseline describing another target says nothing about that save, so no outcome is stated for it.
		if (options.HasParentGuard && options.ConflictCheckApplied == true && !options.ConditionalBaselineApplied) {
			return null;
		}
		string baselineTarget = !string.IsNullOrWhiteSpace(options.ConditionalBaselineSchemaUId)
			? $"schema {options.ConditionalBaselineSchemaUId}"
			: $"design package {options.ConditionalBaselineDesignPackageUId}";
		if (options.ConditionalBaselineApplied && options.ConflictCheckApplied == true) {
			return $"The conflict check WAS applied to this save of '{options.SchemaName}': the write resolved to "
				+ $"{baselineTarget}, the page the .clio-pages baseline from get-page describes.";
		}
		string cause = options.ConditionalBaselineApplied
			? $"the write resolved to {baselineTarget}, the page the .clio-pages baseline describes, but no "
				+ "checksum was available to compare with"
			: $"target-package-uid / target-schema-uid sent the write to {options.ResolvedWriteTarget}, while the "
				+ $".clio-pages baseline from get-page describes {baselineTarget}";
		return $"This save of '{options.SchemaName}' was NOT checked for conflicts: {cause}. Changes someone else "
			+ "made to that page since get-page may have been overwritten. Tell the user that this save had no "
			+ "conflict protection.";
	}

	/// <summary>
	/// Replaces <paramref name="recorded"/> inside the joined <paramref name="warning"/> with
	/// <paramref name="replacement"/>, or removes it with the space that joined it when the replacement is
	/// <c>null</c>.
	/// </summary>
	private static string ReplaceRecordedWarning(string warning, string recorded, string replacement) {
		if (warning is null || string.IsNullOrEmpty(recorded)) {
			return warning;
		}
		int start = warning.IndexOf(recorded, StringComparison.Ordinal);
		if (start < 0) {
			return warning;
		}
		if (replacement is not null) {
			return warning.Remove(start, recorded.Length).Insert(start, replacement);
		}
		int end = start + recorded.Length;
		if (start > 0 && warning[start - 1] == ' ') {
			start--;
		} else if (end < warning.Length && warning[end] == ' ') {
			end++;
		}
		string kept = warning.Remove(start, end - start);
		return kept.Length == 0 ? null : kept;
	}

	/// <summary>
	/// Names the reason no on-disk baseline exists for this page and environment, or returns <c>null</c> when
	/// an environment-matched baseline was read.
	/// </summary>
	private string DescribeMissingBaseline(
		string metaFilePath,
		string readWarning,
		PageBaselineInfo baseline,
		bool baselineMatchesEnvironment) {
		if (metaFilePath is null) {
			return "the .clio-pages baseline location could not be resolved";
		}
		if (!string.IsNullOrWhiteSpace(readWarning)) {
			return "the .clio-pages baseline could not be read";
		}
		if (baseline is null) {
			return "no .clio-pages baseline from get-page was found for this page and workspace anchor";
		}
		if (!baselineMatchesEnvironment) {
			return baseline.RequestIdentity is not null || _requestIdentity?.Current is not null
				? "the .clio-pages baseline for this page was captured for another site or by another sign-in"
				: "the .clio-pages baseline for this page was captured for another environment";
		}
		return null;
	}

	/// <summary>
	/// Names the reason no on-disk baseline could be matched to a selector-targeted write, for the
	/// "did not run" / "could not be corroborated" traces.
	/// </summary>
	/// <remarks>
	/// A missing baseline leaves the same save unchecked without the selector as well; the trace says so,
	/// because that is what tells the caller the selector is not the cause.
	/// </remarks>
	private string DescribeWhyNoBaselineApplies(
		string metaFilePath,
		string readWarning,
		PageBaselineInfo baseline,
		bool baselineMatchesEnvironment,
		string recordedDesignPackageUId) {
		string missingBaseline = DescribeMissingBaseline(metaFilePath, readWarning, baseline, baselineMatchesEnvironment);
		if (missingBaseline is not null) {
			return missingBaseline
				+ ", so the same save without target-package-uid / target-schema-uid would not be checked either";
		}
		if (baseline.EditableSchemaExists) {
			return "the .clio-pages baseline does not record which schema it describes";
		}
		if (recordedDesignPackageUId is null) {
			return "the .clio-pages baseline recorded no editable schema and no design package, so the target "
				+ "cannot be matched to it";
		}
		return "the .clio-pages baseline recorded no editable schema, and target-schema-uid bypasses the "
			+ $"design-package resolution that record is matched by (design package {recordedDesignPackageUId}), "
			+ "because get-page always reads the automatically resolved schema and has no redirect of its own";
	}

	/// <summary>
	/// Hands an applicable on-disk baseline over as a CONDITIONAL one, whose identity half the caller has
	/// already set (<see cref="PageUpdateOptions.ConditionalBaselineSchemaUId"/> or
	/// <see cref="PageUpdateOptions.ConditionalBaselineDesignPackageUId"/>), and records the trace.
	/// </summary>
	/// <remarks>
	/// For a pinned save only the refresh decision is carried: the pin keeps governing the conflict check.
	/// For an unpinned save the baseline's checksum and schema-absent marker travel too, and the update
	/// command arms them once the resolved target turns out to be the one described.
	/// </remarks>
	/// <param name="options">The pending write request. Mutated in place.</param>
	/// <param name="metaFilePath">The <c>meta.json</c> the baseline was read from.</param>
	/// <param name="baseline">The environment-matched baseline.</param>
	/// <param name="callerPinnedChecksum">Whether the caller pinned a checksum.</param>
	/// <param name="warnings">The traces accumulated so far.</param>
	/// <param name="describedTarget">What the baseline describes, as a noun phrase for the pinned trace.</param>
	/// <param name="matchingTarget">The target the write must resolve to, as a noun phrase for the unpinned trace.</param>
	/// <returns>The <see cref="TryArm"/> result for this save.</returns>
	private static (string MetaFilePath, bool RefreshBaseline, string Warning) CarryConditionalBaseline(
		PageUpdateOptions options,
		string metaFilePath,
		PageBaselineInfo baseline,
		bool callerPinnedChecksum,
		List<string> warnings,
		string describedTarget,
		string matchingTarget) {
		if (callerPinnedChecksum) {
			// The divergence trace is now due here, and was not before: a pinned selector save used to
			// leave the baseline untouched, so a divergent pin stayed recorded on disk. Since this save
			// can refresh meta.json once the target turns out to be the baseline's own schema, staying
			// silent would let RefreshOrDrop erase the only local record that the pin ever diverged -
			// exactly the bypass AppendPinnedBaselineDivergenceWarnings exists to expose.
			AppendPinnedBaselineDivergenceWarnings(warnings, options, baseline);
			AddWarning(warnings,
				$"The checksum pinned for '{options.SchemaName}' governs this save; the .clio-pages "
				+ $"baseline describes {describedTarget} and is used only to decide "
				+ "whether it is refreshed afterwards, never to arm a second conflict check. The pin is "
				+ "still compared with the resolved target; if it came from another schema, the save is "
				+ "refused. If the write resolves elsewhere, the baseline is left untouched, because "
				+ "get-page always reads the automatically resolved schema and has no redirect of its "
				+ "own. " + PinnedChecksumMergeAdvice);
			return (metaFilePath, false, JoinWarnings(warnings));
		}
		options.ConditionalBaselineChecksum = baseline.Checksum;
		options.ConditionalBaselineSchemaAbsent = !baseline.EditableSchemaExists;
		// A forced save skips the check by request, so it gets no trace about whether the check applies.
		if (!options.Force) {
			// This is the pre-save condition only. ForSaveOutcome replaces it with what actually happened, because
			// an agent passed the condition on as a general note and never told the user the save was unchecked
			// (ENG-103711).
			options.ConditionalBaselineWarning =
				$"target-package-uid / target-schema-uid were supplied for '{options.SchemaName}', so "
				+ $"the .clio-pages baseline is applied only if the write resolves to {matchingTarget}; if it "
				+ "resolves elsewhere, the write proceeds unchecked, because get-page always reads the "
				+ "automatically resolved schema and has no redirect of its own.";
			warnings.Add(options.ConditionalBaselineWarning);
		}
		return (metaFilePath, false, JoinWarnings(warnings));
	}

	/// <summary>
	/// Resolves the <c>meta.json</c> anchor, returning <c>null</c> instead of throwing. Used on the
	/// selector path, where a baseline that cannot be located must simply leave the save unchecked.
	/// </summary>
	private string TryResolveMetaFilePath(PageUpdateOptions options, string outputDirectory) {
		try {
			// Same serialization rationale as the main path: the process-global cwd is read here and the
			// MCP workspace tools pin it.
			lock (McpToolExecutionLock.CwdLock) {
				return PageBaselineStore.ResolveMetaFilePath(
					_fileSystem,
					_fileSystem.Directory.GetCurrentDirectory(),
					Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
					ClioRuntimePaths.Home,
					outputDirectory,
					options.BodyFile,
					options.SchemaName,
					out string _);
			}
		} catch (Exception) {
			return null;
		}
	}

	private static void AddWarning(List<string> warnings, string warning) {
		if (!string.IsNullOrWhiteSpace(warning)) {
			warnings.Add(warning.Trim());
		}
	}

	/// <summary>
	/// Collapses the accumulated traces back into the single string the tuple contract carries. Null when
	/// nothing was recorded, so "no warning" stays distinguishable from "an empty one".
	/// </summary>
	private static string JoinWarnings(List<string> warnings) =>
		warnings.Count == 0 ? null : string.Join(" ", warnings);

	/// <inheritdoc />
	public string RefreshAfterSave(
		EnvironmentOptions environment,
		string schemaName,
		string savedSchemaUId,
		string outputDirectory,
		string preSaveChecksum,
		Func<(string Checksum, string ModifiedOn)> readSavedMetadata) {
		PageUpdateOptions identity = new() {
			SchemaName = schemaName,
			Environment = environment?.Environment,
			Uri = environment?.Uri
		};
		string metaFilePath = TryResolveMetaFilePath(
			identity, string.IsNullOrWhiteSpace(outputDirectory) ? null : outputDirectory);
		if (metaFilePath is null) {
			return null;
		}
		PageBaselineInfo baseline = PageBaselineStore.TryReadBaseline(
			_fileSystem, _fileGate, metaFilePath, out string readWarning);
		if (baseline is null || !PageBaselineStore.MatchesEnvironment(
				baseline, identity.Environment, identity.Uri, _requestIdentity?.Current)) {
			return string.IsNullOrWhiteSpace(readWarning) ? null : readWarning.Trim();
		}
		if (string.IsNullOrWhiteSpace(preSaveChecksum)) {
			return string.Format(UnprovenBaselineWarningFormat, schemaName);
		}
		if (!string.Equals(baseline.Checksum, preSaveChecksum.Trim(), StringComparison.Ordinal)) {
			return string.Format(StaleBaselineWarningFormat, schemaName);
		}
		(string checksum, string modifiedOn) = readSavedMetadata();
		if (string.IsNullOrWhiteSpace(checksum)) {
			string deleteWarning = PageBaselineStore.DeleteBaseline(_fileSystem, _fileGate, metaFilePath);
			return string.IsNullOrWhiteSpace(deleteWarning)
				? string.Format(DroppedBaselineWarningFormat, schemaName)
				: deleteWarning.Trim();
		}
		return RefreshOrDrop(metaFilePath, identity, new PageUpdateResponse {
			NewChecksum = checksum,
			NewModifiedOn = modifiedOn,
			SavedSchemaUId = savedSchemaUId
		});
	}

	/// <inheritdoc />
	public string RefreshOrDrop(string metaFilePath, PageUpdateOptions options, PageUpdateResponse response) {
		if (string.IsNullOrWhiteSpace(response.NewChecksum)) {
			return PageBaselineStore.DeleteBaseline(_fileSystem, _fileGate, metaFilePath);
		}
		return PageBaselineStore.RefreshExistingBaseline(
			_fileSystem,
			_fileGate,
			metaFilePath,
			new PageBaselineInfo {
				SchemaName = options.SchemaName,
				EnvironmentName = string.IsNullOrWhiteSpace(options.Environment) ? null : options.Environment,
				EnvironmentUri = string.IsNullOrWhiteSpace(options.Uri) ? null : options.Uri,
				RequestIdentity = _requestIdentity?.Current,
				EditableSchemaExists = true,
				EditableSchemaUId = response.SavedSchemaUId,
				Checksum = response.NewChecksum,
				ModifiedOn = response.NewModifiedOn,
				CapturedAt = DateTime.UtcNow.ToString("o")
			});
	}
}
