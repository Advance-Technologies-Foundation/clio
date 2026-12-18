namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;
using Newtonsoft.Json.Linq;

/// <summary>
/// Merges incoming schema body fragments into an existing schema body so <c>update-page</c>
/// can run in incremental "append" mode. Enables single-shot AI page modifications without
/// forcing the caller to resend the full existing body (which tends to fail with the
/// "Object vs Array" backend error when existing merges are re-applied).
/// </summary>
internal static class PageBodyMerger {

	/// <summary>
	/// The two operation verbs whose APPLY BEHAVIOUR depends on whether the entry carries a
	/// <c>properties</c> array, so for them that array is part of the merge identity.
	/// </summary>
	/// <remarks>
	/// <c>remove</c> splits at grouping time: <see cref="JsonDiffApplier"/> routes a property removal and
	/// an element removal into different groups, applied in different passes.
	/// <para>
	/// <c>set</c> splits INSIDE its own pass, which is easy to miss and was missed once: <c>Set</c> calls
	/// <c>Remove</c>, and <c>Remove</c> either strips the named keys in place (properties form) or detaches
	/// the element and returns its position so the following <c>Insert</c> can restore it (element form).
	/// The two do materially different things, so two <c>set</c> entries for one name that differ only by
	/// <c>properties</c> must not collide — conflating them destroys one, which is the defect class #1132
	/// exists to eliminate.
	/// </para>
	/// Both compared Ordinal, matching the differ's own exact-case switch.
	/// </remarks>
	private const string RemoveOperationName = PageViewConfigDiffVerbs.Remove;

	/// <inheritdoc cref="RemoveOperationName"/>
	private const string SetOperationName = PageViewConfigDiffVerbs.Set;


	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);

	private static readonly Regex HandlerRequestRegex = new(@"request\s*:\s*[""']([^""']+)[""']",
		RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);

	/// <summary>
	/// Which side of the append merge a body belongs to, so the full-config rejection message can name the
	/// correct actor. The corrective advice differs by role: the caller can convert an <see cref="Incoming"/>
	/// body they authored, but a <see cref="Current"/> (server-side) body is not theirs to convert — for that
	/// one the only path is <c>--mode replace</c> (ENG-94422). Append is not supported against a full-config
	/// current body by design: a <c>*_DIFF</c> is a list of operations relative to a base and cannot be
	/// losslessly derived from an already-resolved full-config body without that base — the same reason
	/// ENG-93090 rejected auto-converting a full-config body on append.
	/// </summary>
	internal enum PageBodyRole {

		/// <summary>The fragment the caller passed to append (authored by the caller, convertible by the caller).</summary>
		Incoming,

		/// <summary>The schema's existing body fetched from the server (not authored by the caller).</summary>
		Current
	}

	/// <summary>
	/// Thrown by <see cref="Merge"/> when an append merge is rejected because one of the two bodies uses the
	/// full-config form rather than the diff form. Carrying a dedicated type (rather than a bare
	/// <see cref="InvalidOperationException"/>) lets a caller that wraps the failure classify it by TYPE instead
	/// of re-parsing <see cref="Exception.Message"/> against the four rejection constants: the CLI wrapper uses
	/// this to suppress the generic "body must contain valid marker pairs" hint, which does not apply to a
	/// full-config body — it HAS valid markers, it is simply the wrong form (ENG-94422). Derives from
	/// <see cref="InvalidOperationException"/> so existing <c>catch (InvalidOperationException)</c> sites are
	/// unaffected. The <see cref="Exception.Message"/> is still one of the four full-config rejection constants.
	/// </summary>
	internal sealed class FullConfigAppendNotSupportedException : InvalidOperationException {

		/// <summary>Creates the exception with one of the four full-config rejection messages.</summary>
		/// <param name="message">The role- and surface-specific full-config rejection message.</param>
		public FullConfigAppendNotSupportedException(string message) : base(message) { }
	}

	/// <summary>
	/// Actionable message emitted when the caller's <em>incoming</em> WEB body uses the full-config form
	/// (<c>SCHEMA_VIEW_MODEL_CONFIG</c> / <c>SCHEMA_MODEL_CONFIG</c> markers) that append merge cannot process.
	/// The caller authored this body, so converting it to the diff form is a valid corrective action.
	/// </summary>
	internal const string WebIncomingFullConfigNotSupportedMessage =
		"Web append merge does not support an incoming body that uses the full 'SCHEMA_VIEW_MODEL_CONFIG' or 'SCHEMA_MODEL_CONFIG' form. " +
		"Use 'replace' mode, or convert the incoming body to the diff form (SCHEMA_VIEW_MODEL_CONFIG_DIFF / SCHEMA_MODEL_CONFIG_DIFF) before append.";

	/// <summary>
	/// Actionable message emitted when the <em>current</em> server-side WEB body uses the full-config form
	/// (<c>SCHEMA_VIEW_MODEL_CONFIG</c> / <c>SCHEMA_MODEL_CONFIG</c> markers) — e.g. every page
	/// <c>create-app-section</c> generates. The caller did not author this body and cannot convert it, so the
	/// message points at <c>--mode replace</c> instead of telling them to convert their own body (ENG-94422).
	/// </summary>
	internal const string WebCurrentFullConfigNotSupportedMessage =
		"Web append merge cannot run because the page on the server is stored in the full 'SCHEMA_VIEW_MODEL_CONFIG' or 'SCHEMA_MODEL_CONFIG' form. " +
		"Use 'replace' mode — the server-side body is not authored by the caller, so it cannot be converted to the diff form (SCHEMA_VIEW_MODEL_CONFIG_DIFF / SCHEMA_MODEL_CONFIG_DIFF) from here.";

	/// <summary>
	/// Actionable message emitted when the caller's <em>incoming</em> MOBILE body uses the full-config form
	/// (<c>viewModelConfig</c> / <c>modelConfig</c>) that append merge cannot process. The caller authored this
	/// body, so converting it to the diff form is a valid corrective action.
	/// </summary>
	internal const string MobileIncomingFullConfigNotSupportedMessage =
		"Mobile append merge does not support an incoming body that uses the full 'viewModelConfig' or 'modelConfig' form. " +
		"Use 'replace' mode, or convert the incoming body to the diff form (viewModelConfigDiff / modelConfigDiff) before append.";

	/// <summary>
	/// Actionable message emitted when the <em>current</em> server-side MOBILE body uses the full-config form
	/// (<c>viewModelConfig</c> / <c>modelConfig</c>). The caller did not author this body and cannot convert it,
	/// so the message points at <c>--mode replace</c> instead of telling them to convert their own body (ENG-94422).
	/// </summary>
	internal const string MobileCurrentFullConfigNotSupportedMessage =
		"Mobile append merge cannot run because the page on the server is stored in the full 'viewModelConfig' or 'modelConfig' form. " +
		"Use 'replace' mode — the server-side body is not authored by the caller, so it cannot be converted to the diff form (viewModelConfigDiff / modelConfigDiff) from here.";

	/// <summary>
	/// Detects whether <paramref name="body"/> uses the full-config form that append merge cannot process
	/// (web: <c>SCHEMA_VIEW_MODEL_CONFIG</c> / <c>SCHEMA_MODEL_CONFIG</c> markers; mobile: top-level
	/// <c>viewModelConfig</c> / <c>modelConfig</c> objects). Enables callers to surface an actionable,
	/// corrective message BEFORE attempting the merge (and, for the tool, before any server round-trip),
	/// rather than discovering the incompatibility only after <see cref="Merge"/> throws.
	/// </summary>
	/// <param name="body">The page body to inspect (incoming fragment or current server body).</param>
	/// <param name="message">
	/// On <see langword="true"/>, the surface-specific corrective message for an <see cref="PageBodyRole.Incoming"/>
	/// body (<see cref="WebIncomingFullConfigNotSupportedMessage"/> or <see cref="MobileIncomingFullConfigNotSupportedMessage"/>);
	/// otherwise <see langword="null"/>.
	/// </param>
	/// <returns>
	/// <see langword="true"/> when the body uses the unsupported full-config form. Fail-open
	/// (<see langword="false"/>) for a null/blank body or an unparseable mobile JSON body — those cases are
	/// left to the downstream <see cref="Merge"/> call, which surfaces the precise parse/empty-body error.
	/// </returns>
	/// <remarks>
	/// This overload assumes the <see cref="PageBodyRole.Incoming"/> role (the body the caller authored), which
	/// is the correct default for the up-front MCP guard that only ever inspects the incoming body. Use the
	/// <see cref="UsesUnsupportedFullConfigForm(string, PageBodyRole, out string)"/> overload to get a message
	/// tailored to a <see cref="PageBodyRole.Current"/> server-side body (ENG-94422).
	/// </remarks>
	public static bool UsesUnsupportedFullConfigForm(string body, out string message) =>
		UsesUnsupportedFullConfigForm(body, PageBodyRole.Incoming, out message);

	/// <summary>
	/// Role-aware overload of <see cref="UsesUnsupportedFullConfigForm(string, out string)"/>: the emitted
	/// message names the correct actor and corrective action for <paramref name="role"/>. An
	/// <see cref="PageBodyRole.Incoming"/> body can be converted by the caller; a <see cref="PageBodyRole.Current"/>
	/// (server-side) body cannot, so its message points at <c>--mode replace</c> rather than telling the caller
	/// to convert a body they did not author (ENG-94422).
	/// </summary>
	/// <param name="body">The page body to inspect.</param>
	/// <param name="role">Whether <paramref name="body"/> is the caller's incoming fragment or the server's current body.</param>
	/// <param name="message">On <see langword="true"/>, the role- and surface-specific corrective message; otherwise <see langword="null"/>.</param>
	/// <returns>Same detection semantics as <see cref="UsesUnsupportedFullConfigForm(string, out string)"/>.</returns>
	public static bool UsesUnsupportedFullConfigForm(string body, PageBodyRole role, out string message) {
		message = null;
		if (string.IsNullOrWhiteSpace(body)) {
			return false;
		}
		// Web full-config markers are unambiguous (an AMD body carrying the SCHEMA_VIEW_MODEL_CONFIG /
		// SCHEMA_MODEL_CONFIG comment markers), so check them first — independent of the leading-brace
		// heuristic — and always label the finding with the web message (ENG-93090 RC-4).
		if (ReadRawSection(body, "SCHEMA_VIEW_MODEL_CONFIG") != null ||
			ReadRawSection(body, "SCHEMA_MODEL_CONFIG") != null) {
			message = role == PageBodyRole.Current
				? WebCurrentFullConfigNotSupportedMessage
				: WebIncomingFullConfigNotSupportedMessage;
			return true;
		}
		if (PageSchemaTypeExtensions.FromBody(body) == PageSchemaType.Mobile) {
			JObject parsed;
			try {
				parsed = JObject.Parse(body);
			} catch (Newtonsoft.Json.JsonException) {
				// Fail-open: an unparseable mobile body is not our concern here — the merge (or the
				// upstream JSON/syntax validators) will surface the precise parse error.
				return false;
			}
			// A diff-form mobile body carries `viewModelConfigDiff` / `modelConfigDiff`; the full-config
			// keys are absent. Flag a top-level `viewModelConfig` / `modelConfig` that is present as
			// ANYTHING other than null — not only a JObject — so a malformed non-object value cannot slip
			// past detection and get silently dropped by the merge (ENG-93090 RC-8).
			if (IsPresentFullConfigToken(parsed["viewModelConfig"]) ||
				IsPresentFullConfigToken(parsed["modelConfig"])) {
				message = role == PageBodyRole.Current
					? MobileCurrentFullConfigNotSupportedMessage
					: MobileIncomingFullConfigNotSupportedMessage;
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// A top-level mobile full-config key counts as "present" when it exists and is not JSON null,
	/// regardless of whether the value is an object, array, or scalar.
	/// </summary>
	private static bool IsPresentFullConfigToken(JToken token) =>
		token is not null && token.Type != JTokenType.Null;

	/// <summary>
	/// Returns a merged body string that combines <paramref name="currentBody"/> (the schema's
	/// existing body on the server) with <paramref name="incomingBody"/> (the new fragment the
	/// caller wants to add). The returned string has the same marker envelope as the current
	/// body. Throws <see cref="InvalidOperationException"/> if either body is missing required
	/// markers that the merger needs.
	/// </summary>
	/// <remarks>
	/// Each section is merged only when its marker pair already exists in <paramref name="currentBody"/>.
	/// Without the pair, content the fragment brings for that section fails the merge; for
	/// <c>SCHEMA_VIEW_CONFIG_DIFF</c> it is discarded and reported by
	/// <see cref="PageAppendProjection.ViewConfigDiffApplied"/>. The module imports (<c>SCHEMA_DEPS</c> and
	/// <c>SCHEMA_ARGS</c>) merge by module name, see <see cref="PageModuleImportMerger"/>.
	/// </remarks>
	/// <param name="currentBody">The schema body currently stored on the server.</param>
	/// <param name="incomingBody">The fragment the caller wants merged into it.</param>
	/// <param name="projection">
	/// What the merge did to the <c>viewConfigDiff</c> array: the counts, the replaced and dropped labels,
	/// the entries the caller's OWN fragment superseded, whether the merged array actually reaches the
	/// returned body, and the ready-made superseded-drop warnings. A by-product of the ONE real merge,
	/// never a second computation — a separate predictor would be free to drift from the identity rules
	/// below, and the point is to report what will actually happen (GitHub #1150). Never
	/// <see langword="null"/> on a successful merge.
	/// </param>
	/// <returns>The merged body.</returns>
	public static string Merge(string currentBody, string incomingBody, out PageAppendProjection projection) {
		var collector = new ProjectionCollector();
		if (string.IsNullOrWhiteSpace(currentBody)) {
			throw new InvalidOperationException("Current body is empty — cannot perform append merge.");
		}
		if (string.IsNullOrWhiteSpace(incomingBody)) {
			throw new InvalidOperationException("Incoming body is empty — pass the new viewConfigDiff/handlers fragment.");
		}
		// Full-config detection for BOTH bodies runs here through the single shared predicate
		// (UsesUnsupportedFullConfigForm), so MergeWeb/MergeMobile no longer re-implement it (ENG-93090
		// RC-10) and incoming + current bodies share one detection path — which also closes the mobile
		// non-object gap on the current body (RC-9).
		//   - INCOMING: a full-config fragment against a diff-form current body would otherwise slip through
		//     (the merge reads only the incoming *_DIFF sections) and its full-config content be SILENTLY
		//     DROPPED — the ENG-90634 failure degraded to silent data loss on the CLI path (RC-1). The MCP
		//     tool also guards the incoming body up front (no fetch); this is the surface-agnostic backstop.
		//   - CURRENT: append merge supports only a diff-form server body; the full-config form cannot be
		//     merged without producing a mixed full-config/*Diff output.
		if (UsesUnsupportedFullConfigForm(incomingBody, PageBodyRole.Incoming, out string incomingFullConfigMessage)) {
			throw new FullConfigAppendNotSupportedException(incomingFullConfigMessage);
		}
		if (UsesUnsupportedFullConfigForm(currentBody, PageBodyRole.Current, out string currentFullConfigMessage)) {
			throw new FullConfigAppendNotSupportedException(currentFullConfigMessage);
		}
		string merged = PageSchemaTypeExtensions.FromBody(currentBody) == PageSchemaType.Mobile
			? MergeMobile(currentBody, incomingBody, collector)
			: MergeWeb(currentBody, incomingBody, collector);
		projection = collector.Build();
		return merged;
	}

	/// <summary>
	/// Merges an incoming page body fragment into the schema's current body, discarding the report of
	/// the one operation class the merge cannot preserve.
	/// </summary>
	/// <remarks>
	/// For callers with no channel to surface a warning. Prefer the overload taking
	/// <c>out <see cref="PageAppendProjection"/></c> wherever the caller CAN report: a dropped superseded
	/// duplicate is exactly the silent loss GH-1132 exists to eliminate, and GH-1150 added two more losses
	/// it reports, so discarding the report should be a deliberate choice rather than the default one.
	/// </remarks>
	public static string Merge(string currentBody, string incomingBody) =>
		Merge(currentBody, incomingBody, out _);

	/// <summary>
	/// Merges two web (AMD) page bodies using marker-based section replacement.
	/// </summary>
	private static string MergeWeb(string currentBody, string incomingBody, ProjectionCollector collector) {
		// Precondition: Merge() has already rejected a full-config current or incoming body via the shared
		// UsesUnsupportedFullConfigForm predicate, so this method only ever sees diff-form bodies.
		JArray incomingViewConfigDiff = ReadJsonArray(incomingBody, "SCHEMA_VIEW_CONFIG_DIFF");
		JArray incomingViewModelConfigDiff = ReadJsonArray(incomingBody, "SCHEMA_VIEW_MODEL_CONFIG_DIFF");
		JArray incomingModelConfigDiff = ReadJsonArray(incomingBody, "SCHEMA_MODEL_CONFIG_DIFF");
		string incomingHandlers = ReadRawSection(incomingBody, "SCHEMA_HANDLERS") ?? "[]";
		string incomingConverters = ReadRawSection(incomingBody, "SCHEMA_CONVERTERS") ?? "{}";
		string incomingValidators = ReadRawSection(incomingBody, "SCHEMA_VALIDATORS") ?? "{}";
		// GH-1839: a fragment whose every section is empty used to merge to the stored body unchanged and
		// still report success, so a caller whose operations sat outside the marker pairs believed they were
		// written.
		if (incomingViewConfigDiff.Count == 0 && incomingViewModelConfigDiff.Count == 0
			&& incomingModelConfigDiff.Count == 0 && IsEmptyRawSection(incomingHandlers)
			&& IsEmptyRawSection(incomingConverters) && IsEmptyRawSection(incomingValidators)) {
			throw new InvalidOperationException(NothingToAppendMessage);
		}
		collector.SetConfigDiffCounts(incomingViewModelConfigDiff.Count, incomingModelConfigDiff.Count);
		JArray mergedViewConfigDiff = MergeViewConfigDiffOperations(
			ReadJsonArray(currentBody, "SCHEMA_VIEW_CONFIG_DIFF"),
			incomingViewConfigDiff,
			collector);
		JArray mergedViewModelConfigDiff = MergeArrayAppend(
			ReadJsonArray(currentBody, "SCHEMA_VIEW_MODEL_CONFIG_DIFF"),
			incomingViewModelConfigDiff);
		JArray mergedModelConfigDiff = MergeArrayAppend(
			ReadJsonArray(currentBody, "SCHEMA_MODEL_CONFIG_DIFF"),
			incomingModelConfigDiff);
		string mergedHandlers = MergeHandlersRaw(
			ReadRawSection(currentBody, "SCHEMA_HANDLERS") ?? "[]",
			incomingHandlers,
			collector);
		string mergedConverters = MergeKeyedObjectRaw(
			ReadRawSection(currentBody, "SCHEMA_CONVERTERS") ?? "{}",
			incomingConverters);
		string mergedValidators = MergeKeyedObjectRaw(
			ReadRawSection(currentBody, "SCHEMA_VALIDATORS") ?? "{}",
			incomingValidators);

		// GH-1150: ReplaceSection is a single-match Regex.Replace over a marker PAIR. With no pair it returns
		// the body UNCHANGED and the merged array is silently discarded - behaviour Merge's own remarks
		// document, and which nothing upstream rejects (marker-integrity validation is skipped in append mode
		// and only ever inspected the incoming fragment). The projection has to be told, or it reports
		// operations the write will not carry: a dry run confidently confirming a write that loses
		// everything, which is worse than the bare success it replaced. Taken from the write-back itself
		// rather than a separate probe, so the flag cannot disagree with the writer that sets it.
		string result = currentBody;
		result = ReplaceSection(result, "SCHEMA_VIEW_CONFIG_DIFF",
			mergedViewConfigDiff.ToString(Newtonsoft.Json.Formatting.Indented), out bool viewConfigDiffApplied);
		collector.SetViewConfigDiffApplied(viewConfigDiffApplied);
		// GH-1839: the other sections had no such flag, so an incoming modelConfigDiff (or handlers, ...)
		// against a stored body without that marker pair vanished behind `success: true`. The fragment's own
		// content for that section is what would be lost, so refuse rather than report.
		result = ReplaceSectionOrThrow(result, "SCHEMA_VIEW_MODEL_CONFIG_DIFF",
			mergedViewModelConfigDiff.ToString(Newtonsoft.Json.Formatting.Indented), incomingViewModelConfigDiff.Count > 0);
		result = ReplaceSectionOrThrow(result, "SCHEMA_MODEL_CONFIG_DIFF",
			mergedModelConfigDiff.ToString(Newtonsoft.Json.Formatting.Indented), incomingModelConfigDiff.Count > 0);
		result = ReplaceSectionOrThrow(result, "SCHEMA_HANDLERS", mergedHandlers, !IsEmptyRawSection(incomingHandlers));
		result = ReplaceSectionOrThrow(result, "SCHEMA_CONVERTERS", mergedConverters, !IsEmptyRawSection(incomingConverters));
		result = ReplaceSectionOrThrow(result, "SCHEMA_VALIDATORS", mergedValidators, !IsEmptyRawSection(incomingValidators));
		return MergeModuleImports(result, incomingBody);
	}

	private static string MergeModuleImports(string body, string incomingBody) {
		string incomingDeps = ReadFragmentImportSection(incomingBody, "SCHEMA_DEPS");
		string incomingArgs = ReadFragmentImportSection(incomingBody, "SCHEMA_ARGS");
		if (incomingArgs is null && !IsEmptyRawSection(incomingDeps)) {
			incomingArgs = ReadFactoryParameters(incomingBody)
				?? throw new PageModuleImportException(UnreadableFactoryParametersMessage);
		}
		if (!PageModuleImportMerger.TryMerge(
				ReadRawSection(body, "SCHEMA_DEPS"), ReadRawSection(body, "SCHEMA_ARGS"),
				incomingDeps, incomingArgs,
				out string mergedDeps, out string mergedArgs)) {
			return body;
		}
		string result = ReplaceImportSection(body, "SCHEMA_DEPS", mergedDeps);
		if (mergedArgs is null) {
			return result;
		}
		result = ReplaceImportSection(result, "SCHEMA_ARGS", mergedArgs);
		EnsureNewArgumentsParse(body, result);
		return result;
	}

	/// <summary>
	/// Refuses a merge whose new factory arguments break a stored body that parsed before, most often because the
	/// factory already declares a variable with an import alias the fragment adds.
	/// </summary>
	private static void EnsureNewArgumentsParse(string bodyBefore, string bodyAfter) {
		if (TryParse(bodyBefore, out _) && !TryParse(bodyAfter, out string error)) {
			throw new PageModuleImportException(
				$"The imports of the append fragment would make the page invalid JavaScript ({error}). "
				+ "Import the module under an alias the page does not already declare.");
		}
	}

	private static bool TryParse(string body, out string error) {
		try {
			new Parser().ParseScript(body);
			error = null;
			return true;
		} catch (SyntaxErrorException exception) {
			error = exception.Description;
			return false;
		}
	}

	private const string UnreadableFactoryParametersMessage =
		"The append fragment imports modules, but clio cannot read the arguments of its define() factory, so they "
		+ "would be lost. Mark them with /**SCHEMA_ARGS*/(...)/**SCHEMA_ARGS*/, or write the factory function inline "
		+ "as the last argument of define().";

	private static string ReadFragmentImportSection(string fragment, string marker) {
		string content = ReadRawSection(fragment, marker);
		if (content is null && fragment.Contains($"/**{marker}*/", StringComparison.Ordinal)) {
			throw new PageModuleImportException(
				$"The append fragment has an incomplete {marker} marker pair, so its imports would be lost. "
				+ $"Put /**{marker}*/ both before and after the {marker} content.");
		}
		return content;
	}

	/// <returns>
	/// The parameter list of the fragment's <c>define()</c> factory, or <see langword="null"/> when the fragment is not a
	/// <c>define()</c> call with a function factory.
	/// </returns>
	private static string ReadFactoryParameters(string fragment) {
		Script script;
		try {
			script = new Parser().ParseScript(fragment);
		} catch (SyntaxErrorException) {
			return null;
		}
		IFunction factory = script.Body
			.OfType<ExpressionStatement>()
			.Select(statement => statement.Expression)
			.OfType<CallExpression>()
			.Where(call => call.Callee is Identifier { Name: "define" } && call.Arguments.Count > 0)
			.Select(call => call.Arguments[^1])
			.OfType<IFunction>()
			.FirstOrDefault();
		return factory is null
			? null
			: "(" + string.Join(", ", factory.Params.Select(parameter => fragment[parameter.Start..parameter.End])) + ")";
	}

	private static string ReplaceImportSection(string body, string marker, string newContent) {
		string result = ReplaceSection(body, marker, newContent, out bool replaced);
		return replaced ? result : throw new PageModuleImportException(MissingMarkerPairMessage(marker));
	}

	/// <summary>
	/// Rejection for an append fragment that contributes nothing to any section (GH-1839).
	/// </summary>
	internal const string NothingToAppendMessage =
		"The append fragment contributes no operation: every section append merges (viewConfigDiff, viewModelConfigDiff, "
		+ "modelConfigDiff, handlers, converters, validators) is empty or missing, so the merge would save the page "
		+ "unchanged. Put the new operations INSIDE their marker pairs, for example "
		+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[ ... ]/**SCHEMA_MODEL_CONFIG_DIFF*/.";

	private static bool IsEmptyRawSection(string raw) {
		string compact = raw is null ? string.Empty : string.Concat(raw.Where(c => !char.IsWhiteSpace(c)));
		return compact.Length == 0 || compact == "[]" || compact == "{}";
	}

	private static string ReplaceSectionOrThrow(string body, string marker, string newContent, bool incomingHasContent) {
		string result = ReplaceSection(body, marker, newContent, out bool replaced);
		if (!replaced && incomingHasContent) {
			throw new InvalidOperationException(MissingMarkerPairMessage(marker));
		}
		return result;
	}

	private static string MissingMarkerPairMessage(string marker) =>
		$"The page's stored body has no /**{marker}*/ marker pair, so the {marker} content of the fragment "
		+ "has nowhere to go and would be silently discarded. Read the body with get-page and save it with "
		+ "mode 'replace', including the new content inside that marker pair.";

	/// <summary>
	/// Merges two mobile page bodies (plain JSON with top-level <c>viewConfigDiff</c>,
	/// <c>viewModelConfigDiff</c>, and <c>modelConfigDiff</c> arrays).
	/// </summary>
	private static string MergeMobile(string currentBody, string incomingBody, ProjectionCollector collector) {
		JObject current;
		JObject incoming;
		try {
			current = JObject.Parse(currentBody);
		} catch (Exception ex) {
			throw new InvalidOperationException(
				$"Current mobile page body is not valid JSON: {ex.Message}", ex);
		}
		try {
			incoming = JObject.Parse(incomingBody);
		} catch (Exception ex) {
			throw new InvalidOperationException(
				$"Incoming mobile page body is not valid JSON: {ex.Message}", ex);
		}

		// Precondition: Merge() has already rejected a full-config current or incoming body via the shared
		// UsesUnsupportedFullConfigForm predicate — including a present-but-non-object viewModelConfig /
		// modelConfig on the current body (ENG-93090 RC-9) — so this method only ever sees diff-form bodies.
		// Mobile assigns the property unconditionally below, creating it when absent, so the merged array
		// always lands - there is no marker-pair precondition to miss as there is on the web path.
		collector.SetViewConfigDiffApplied(true);
		JArray incomingViewConfigDiff = incoming["viewConfigDiff"] as JArray ?? new JArray();
		JArray incomingViewModelConfigDiff = incoming["viewModelConfigDiff"] as JArray ?? new JArray();
		JArray incomingModelConfigDiff = incoming["modelConfigDiff"] as JArray ?? new JArray();
		if (incomingViewConfigDiff.Count == 0 && incomingViewModelConfigDiff.Count == 0
			&& incomingModelConfigDiff.Count == 0) {
			throw new InvalidOperationException(NothingToAppendMessage);
		}
		collector.SetConfigDiffCounts(incomingViewModelConfigDiff.Count, incomingModelConfigDiff.Count);
		JArray mergedViewConfigDiff = MergeViewConfigDiffOperations(
			current["viewConfigDiff"] as JArray ?? new JArray(),
			incomingViewConfigDiff,
			collector);
		JArray mergedViewModelConfigDiff = MergeArrayAppend(
			current["viewModelConfigDiff"] as JArray ?? new JArray(),
			incomingViewModelConfigDiff);
		JArray mergedModelConfigDiff = MergeArrayAppend(
			current["modelConfigDiff"] as JArray ?? new JArray(),
			incomingModelConfigDiff);

		current["viewConfigDiff"] = mergedViewConfigDiff;
		current["viewModelConfigDiff"] = mergedViewModelConfigDiff;
		current["modelConfigDiff"] = mergedModelConfigDiff;

		return current.ToString(Newtonsoft.Json.Formatting.Indented);
	}

	/// <summary>
	/// Merges two JavaScript object strings by key — incoming keys win over current keys
	/// with the same name. Preserves non-JSON function bodies by using raw text extraction rather
	/// than JSON parsing.
	/// </summary>
	private static string MergeKeyedObjectRaw(string current, string incoming) {
		string currentTrim = current.Trim();
		string incomingTrim = incoming.Trim();
		if (currentTrim == "{}" || string.IsNullOrEmpty(currentTrim)) {
			return incomingTrim;
		}
		if (incomingTrim == "{}" || string.IsNullOrEmpty(incomingTrim)) {
			return currentTrim;
		}
		List<(string Key, string Entry)> currentEntries = ParseObjectEntries(currentTrim);
		List<(string Key, string Entry)> incomingEntries = ParseObjectEntries(incomingTrim);
		var incomingKeys = new HashSet<string>(
			incomingEntries.Where(e => e.Key != null).Select(e => e.Key),
			StringComparer.Ordinal);
		var kept = currentEntries
			.Where(e => e.Key == null || !incomingKeys.Contains(e.Key))
			.Select(e => e.Entry)
			.Concat(incomingEntries.Select(e => e.Entry))
			.ToList();
		return kept.Count == 0 ? "{}" : "{" + string.Join(",", kept) + "}";
	}

	/// <summary>
	/// Parses a JavaScript object into top-level key-entry pairs using Acornima source ranges.
	/// Each entry preserves its raw source, including functions, comments, regular expressions,
	/// and template literals.
	/// </summary>
	private static List<(string Key, string Entry)> ParseObjectEntries(string objectSource) {
		var entries = new List<(string Key, string Entry)>();
		string wrappedSource = $"({objectSource})";
		Script script = new Parser().ParseScript(wrappedSource);
		if (script.ChildNodes.FirstOrDefault() is not ExpressionStatement {
			Expression: ObjectExpression objectExpression
		}) {
			throw new InvalidOperationException("Expected a JavaScript object expression.");
		}
		foreach (Node element in objectExpression.Properties) {
			string key = element is Property { Computed: false } property
				? property.Key switch {
					Identifier identifier => identifier.Name,
					Literal { Value: string literalKey } => literalKey,
					_ => null
				}
				: null;
			string entry = wrappedSource.Substring(element.Start, element.End - element.Start).Trim();
			if (!string.IsNullOrWhiteSpace(entry)) {
				entries.Add((key, entry));
			}
		}
		return entries;
	}

	/// <summary>
	/// Merges two <c>viewConfigDiff</c> operation arrays. What collides is an
	/// <see cref="OperationIdentity"/>, not a <c>name</c> alone: every current entry survives at its
	/// original position unless the incoming fragment carries the same identity, which replaces the first
	/// occurrence in place and supersedes any later one. Unmatched incoming entries are appended in the
	/// caller's own order.
	/// </summary>
	/// <remarks>
	/// GitHub #1132: the previous version keyed <c>current.Concat(incoming)</c> by <c>name</c> alone, so a
	/// page carrying both a <c>move</c> and a <c>merge</c> for one component silently lost the <c>move</c>
	/// on any append. Why several operations per name are legitimate, why the identity is shaped the way it
	/// is, and why a transform kept beside an <c>insert</c> is inert (GH-1240), are recorded in
	/// <c>docs/knowledge/Command/viewconfigdiff-carries-multiple-operations-per-component-name.md</c>.
	/// </remarks>
	private static JArray MergeViewConfigDiffOperations(JArray current, JArray incoming, ProjectionCollector collector) {
		Dictionary<OperationIdentity, JToken> incomingByIdentity = IndexIncomingByIdentity(incoming, collector);
		var replaced = new HashSet<OperationIdentity>();
		var merged = new JArray();
		AppendCurrentEntries(current, incomingByIdentity, replaced, merged, collector);
		AppendUnmatchedIncomingEntries(incoming, incomingByIdentity, replaced, merged, collector);
		collector.SetSectionCounts(current.Count, incoming.Count, merged.Count);
		return merged;
	}

	/// <summary>
	/// Indexes the incoming fragment by operation identity. Last spelling wins within one fragment; the
	/// emit pass still places it at the first occurrence's position.
	/// </summary>
	private static Dictionary<OperationIdentity, JToken> IndexIncomingByIdentity(
			JArray incoming, ProjectionCollector collector) {
		var incomingByIdentity = new Dictionary<OperationIdentity, JToken>();
		foreach (JToken item in incoming) {
			if (!TryGetOperationIdentity(item, out OperationIdentity identity)) {
				continue;
			}
			// GH-1150: an overwrite here IS a loss - the earlier spelling never reaches the merged array.
			// Counted, never warned about; see PageAppendProjection.CollapsedIncomingOperations for why.
			if (!incomingByIdentity.TryAdd(identity, item)) {
				collector.RecordCollapsedIncoming(identity);
				incomingByIdentity[identity] = item;
			}
		}
		return incomingByIdentity;
	}

	/// <summary>
	/// Emits the current body in place, substituting the incoming entry wherever an identity collides,
	/// and reporting the one entry the merge cannot preserve.
	/// </summary>
	private static void AppendCurrentEntries(JArray current,
		Dictionary<OperationIdentity, JToken> incomingByIdentity, HashSet<OperationIdentity> replaced,
		JArray merged, ProjectionCollector collector) {
		var warned = new HashSet<OperationIdentity>();
		foreach (JToken item in current) {
			if (!TryGetOperationIdentity(item, out OperationIdentity identity) ||
				!incomingByIdentity.TryGetValue(identity, out JToken replacement)) {
				// The #1132 fix: with no incoming counterpart, a current entry is kept even when an
				// earlier one shares its identity.
				merged.Add(item);
				continue;
			}
			// Only the first occurrence is replaced. A later current entry of the same identity is
			// dropped, because keeping it would re-apply stale values after the replacement — at the cost
			// of losing its keys when the two set disjoint ones.
			if (replaced.Add(identity)) {
				merged.Add(replacement);
				collector.RecordReplaced(identity);
				continue;
			}
			collector.RecordDropped(identity);
			// The one loss the merge cannot avoid, so it is REPORTED rather than silent (#1132 AC4).
			// One warning per IDENTITY, not per dropped entry: three carried occurrences would otherwise
			// emit two byte-identical sentences, and CombineWarnings does not dedupe.
			if (warned.Add(identity)) {
				collector.RecordSupersededDropWarning(BuildSupersededDropMessage(identity));
			}
		}
	}

	/// <summary>
	/// Appends the incoming entries that did not replace anything, in the order the caller gave them, so
	/// an unidentified entry keeps its position.
	/// </summary>
	private static void AppendUnmatchedIncomingEntries(JArray incoming,
		Dictionary<OperationIdentity, JToken> incomingByIdentity, HashSet<OperationIdentity> replaced,
		JArray merged, ProjectionCollector collector) {
		var emitted = new HashSet<OperationIdentity>();
		foreach (JToken item in incoming) {
			if (!TryGetOperationIdentity(item, out OperationIdentity identity)) {
				merged.Add(item);
				continue;
			}
			if (!replaced.Contains(identity) && emitted.Add(identity)) {
				merged.Add(incomingByIdentity[identity]);
				collector.RecordAdded();
			}
		}
	}

	/// <summary>
	/// Identity of one <c>viewConfigDiff</c> operation, mirroring the distinctions the differ itself
	/// makes. A record struct rather than a composed string key: any separator can be smuggled inside a
	/// value — <c>U+0000</c> included, it is a legal JSON escape — which would forge a collision.
	/// </summary>
	/// <param name="Operation">The operation verb, or the empty string when the entry carries none.</param>
	/// <param name="Name">The target component name.</param>
	/// <param name="TargetsProperties">
	/// A <c>remove</c> or <c>set</c> carrying a <c>properties</c> array — the two verbs whose apply
	/// behaviour that array changes (see <see cref="RemoveOperationName"/>). Without this component the
	/// property form and the element form of one verb would share an identity and one would be destroyed.
	/// </param>
	private readonly record struct OperationIdentity(string Operation, string Name, bool TargetsProperties);

	/// <summary>
	/// The verb half of an identity, rendered once for every consumer. An absent verb is NAMED rather than
	/// blanked (it is a real, distinct identity in the merge), and a <c>properties</c>-targeting variant is
	/// marked, because <c>remove X</c> and <c>remove(properties) X</c> are two different identities that
	/// must not render as one repeated line - the per-identity warning dedup depends on them differing.
	/// </summary>
	private static string VerbLabel(OperationIdentity identity) =>
		string.IsNullOrEmpty(identity.Operation)
			? "(no operation)"
			: identity.TargetsProperties
				? $"{identity.Operation}(properties)"
				: identity.Operation;

	/// <summary>
	/// Actionable warning for a current entry dropped because the incoming fragment superseded an identity
	/// the current body carried more than once.
	/// </summary>
	/// <remarks>
	/// Only the FIRST occurrence is replaced; a later one cannot also be kept, because the differ applies a
	/// group in array order and the stale values would then re-apply after the caller's replacement. The
	/// message names what to do about it, since the caller cannot see the server body they just overwrote.
	/// </remarks>
	private static string BuildSupersededDropMessage(OperationIdentity identity) {
		return $"Component '{identity.Name}' carried more than one '{VerbLabel(identity)}' operation in the page's own body, " +
			"and the appended fragment supersedes that operation. Only the first occurrence was replaced; every " +
			"later one was dropped, because keeping it would re-apply its values AFTER your replacement. If they " +
			"set different keys, the dropped entries' keys are gone from the saved page. Re-read the page with " +
			"get-page and re-apply anything missing. See docs://mcp/guides/page-modification.";
	}

	/// <summary>
	/// Whether a <c>properties</c> array changes how the differ applies this verb — true for
	/// <c>remove</c> and <c>set</c>, false for every other verb, where <c>properties</c> is inert and must
	/// therefore not split the identity.
	/// </summary>
	private static bool SplitsOnProperties(string operation) =>
		string.Equals(operation, RemoveOperationName, StringComparison.Ordinal)
		|| string.Equals(operation, SetOperationName, StringComparison.Ordinal);

	/// <summary>
	/// Computes an entry's <see cref="OperationIdentity"/>. Returns <see langword="false"/> for a
	/// non-object element, or one whose <c>name</c> is not a non-empty JSON string — such an entry is
	/// never merged and never reordered, which is the safe direction.
	/// </summary>
	/// <remarks>
	/// <c>operation</c> is ordinal and never case-folded: <see cref="JsonDiffApplier"/> switches on the raw
	/// string with no default case, so a mis-cased <c>"Merge"</c> is discarded at apply time and must not
	/// be allowed to replace a working <c>"merge"</c>. A missing <c>operation</c> is not defaulted either —
	/// guessing one would replace an operation the caller never named.
	/// </remarks>
	private static bool TryGetOperationIdentity(JToken item, out OperationIdentity identity) {
		identity = default;
		if (item is not JObject operationItem) {
			return false;
		}
		if (operationItem["name"] is not JValue { Type: JTokenType.String } nameValue) {
			return false;
		}
		string name = nameValue.Value<string>();
		if (string.IsNullOrEmpty(name)) {
			return false;
		}
		string operation = operationItem["operation"] is JValue { Type: JTokenType.String } operationValue
			? operationValue.Value<string>()
			: string.Empty;
		bool targetsProperties = SplitsOnProperties(operation) && operationItem["properties"] is JArray;
		identity = new OperationIdentity(operation, name, targetsProperties);
		return true;
	}

	private static JArray MergeArrayAppend(JArray current, JArray incoming) {
		var merged = new JArray();
		foreach (JToken item in current) {
			merged.Add(item);
		}
		foreach (JToken item in incoming) {
			merged.Add(item);
		}
		return merged;
	}

	private static string MergeHandlersRaw(string current, string incoming, ProjectionCollector collector) {
		string currentTrim = current.Trim();
		string incomingTrim = incoming.Trim();
		if (currentTrim == "[]" || string.IsNullOrEmpty(currentTrim)) {
			return incomingTrim;
		}
		if (incomingTrim == "[]" || string.IsNullOrEmpty(incomingTrim)) {
			return currentTrim;
		}
		string currentInner = StripArrayBrackets(currentTrim);
		string incomingInner = StripArrayBrackets(incomingTrim);
		if (!TryParseHandlers(currentTrim, out List<HandlerEntry> currentHandlers)) {
			// The saved handlers are not a JavaScript array this merge can read: keep them unchanged rather
			// than cut them at a guessed boundary, which could drop a handler or corrupt the schema body.
			return JoinHandlers(currentInner, incomingInner);
		}
		if (!TryParseHandlers(incomingTrim, out List<HandlerEntry> incomingHandlers)) {
			return AppendHandlersVerbatim(currentInner, currentHandlers, incomingInner, collector);
		}
		Dictionary<string, List<string>> incomingByRequest = incomingHandlers
			.Where(handler => handler.Request is not null)
			.GroupBy(handler => handler.Request, StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => group.Select(handler => handler.Source).ToList(),
				StringComparer.Ordinal);
		// ENG-104715: an incoming handler whose request a current handler already declares takes that
		// handler's place, so a re-saved handler does not move to the end and reorder the schema.
		var replacedRequests = new HashSet<string>(StringComparer.Ordinal);
		var removedRequests = new List<string>();
		var merged = new List<string>();
		foreach (HandlerEntry handler in currentHandlers) {
			if (handler.Request is not null
				&& incomingByRequest.TryGetValue(handler.Request, out List<string> replacement)) {
				removedRequests.Add(handler.Request);
				if (replacedRequests.Add(handler.Request)) {
					merged.AddRange(replacement);
				}
				continue;
			}
			merged.Add(handler.Source);
		}
		if (replacedRequests.Count == 0) {
			return JoinHandlers(currentInner, incomingInner);
		}
		collector.RecordRemovedHandlers(removedRequests);
		merged.AddRange(incomingHandlers
			.Where(handler => handler.Request is null || !replacedRequests.Contains(handler.Request))
			.Select(handler => handler.Source));
		return "[" + string.Join(",", merged) + "]";
	}

	/// <summary>
	/// Pre-ENG-104715 append, used when the incoming fragment is not a JavaScript array this merge can read:
	/// every request named anywhere in the fragment text removes the current handler that declares it, and
	/// the fragment goes to the end unchanged, so no request is saved twice.
	/// </summary>
	private static string AppendHandlersVerbatim(string currentInner, List<HandlerEntry> currentHandlers,
		string incomingInner, ProjectionCollector collector) {
		HashSet<string> incomingRequests = HandlerRequestRegex.Matches(incomingInner)
			.Select(match => match.Groups[1].Value)
			.ToHashSet(StringComparer.Ordinal);
		if (incomingRequests.Count == 0) {
			return JoinHandlers(currentInner, incomingInner);
		}
		var kept = new List<string>();
		var removedRequests = new List<string>();
		foreach (HandlerEntry handler in currentHandlers) {
			string request = handler.Request ?? ReadFirstRequest(handler.Source);
			if (request is not null && incomingRequests.Contains(request)) {
				removedRequests.Add(request);
				continue;
			}
			kept.Add(handler.Source);
		}
		collector.RecordRemovedHandlers(removedRequests);
		return JoinHandlers(string.Join(",", kept), incomingInner);
	}

	private static string ReadFirstRequest(string handlerSource) {
		Match match = HandlerRequestRegex.Match(handlerSource);
		return match.Success ? match.Groups[1].Value : null;
	}

	private static string JoinHandlers(string current, string incoming) {
		string joined;
		if (string.IsNullOrWhiteSpace(current)) {
			joined = incoming;
		} else if (string.IsNullOrWhiteSpace(incoming)) {
			joined = current;
		} else {
			joined = current.TrimEnd(',', ' ', '\t', '\n', '\r') + "," + incoming;
		}
		return "[" + joined + "]";
	}

	private static string StripArrayBrackets(string value) {
		string trimmed = value.Trim();
		if (trimmed.StartsWith('[')) trimmed = trimmed.Substring(1);
		if (trimmed.EndsWith(']')) trimmed = trimmed.Substring(0, trimmed.Length - 1);
		return trimmed.Trim();
	}

	/// <summary>
	/// Reads a <c>SCHEMA_HANDLERS</c> array with Acornima, so braces, commas and <c>request</c> text inside
	/// strings, template literals, regular expressions and comments never split or identify a handler.
	/// Each entry keeps its raw source, together with the comments in front of it.
	/// </summary>
	/// <returns><see langword="true"/> with the handlers in array order; <see langword="false"/> when the text
	/// is not a JavaScript array.</returns>
	private static bool TryParseHandlers(string arraySource, out List<HandlerEntry> handlers) {
		handlers = [];
		string wrappedSource = $"({arraySource})";
		Script script;
		try {
			script = new Parser().ParseScript(wrappedSource);
		} catch (SyntaxErrorException) {
			return false;
		}
		if (script.Body.Count != 1
			|| script.Body[0] is not ExpressionStatement { Expression: ArrayExpression array }) {
			return false;
		}
		int sliceStart = array.Start + 1;
		foreach (Node element in array.Elements) {
			if (element is null) {
				continue;
			}
			string source = wrappedSource.Substring(sliceStart, element.End - sliceStart).Trim().TrimStart(',').Trim();
			handlers.Add(new HandlerEntry(ReadHandlerRequest(element), source));
			sliceStart = SkipElementSeparator(wrappedSource, element.End);
		}
		return true;
	}

	/// <summary>
	/// Returns the position after the comma that follows an array element. The text between two elements
	/// holds only whitespace, comments and that comma, so a scan that skips comments finds it exactly.
	/// </summary>
	private static int SkipElementSeparator(string source, int position) {
		int i = position;
		while (i < source.Length) {
			char ch = source[i];
			if (ch == ',') {
				return i + 1;
			}
			if (char.IsWhiteSpace(ch)) {
				i++;
				continue;
			}
			int afterComment = SkipComment(source, i);
			if (afterComment == i) {
				return i;
			}
			i = afterComment;
		}
		return i;
	}

	/// <summary>
	/// Returns the position after a line or block comment that starts at <paramref name="position"/>,
	/// or <paramref name="position"/> itself when no comment starts there.
	/// </summary>
	private static int SkipComment(string source, int position) {
		if (source[position] != '/' || position + 1 >= source.Length) {
			return position;
		}
		if (source[position + 1] == '/') {
			int lineEnd = source.IndexOf('\n', position);
			return lineEnd < 0 ? source.Length : lineEnd + 1;
		}
		if (source[position + 1] == '*') {
			int commentEnd = source.IndexOf("*/", position + 2, StringComparison.Ordinal);
			return commentEnd < 0 ? source.Length : commentEnd + 2;
		}
		return position;
	}

	/// <summary>
	/// Reads the handler's own <c>request</c>: the string value of the object's top-level <c>request</c>
	/// property, so a request object nested in the handler body is never taken for the handler's identity.
	/// </summary>
	private static string ReadHandlerRequest(Node element) {
		if (element is not ObjectExpression handler) {
			return null;
		}
		foreach (Node member in handler.Properties) {
			if (member is Property { Computed: false } property
				&& property.Key is Identifier { Name: "request" } or Literal { Value: "request" }
				&& property.Value is Literal { Value: string request }) {
				return request;
			}
		}
		return null;
	}

	private sealed record HandlerEntry(string Request, string Source);

	private static JArray ReadJsonArray(string body, string marker) {
		if (!PageSchemaSectionReader.TryRead(body, out string content, marker)) {
			return new JArray();
		}
		string trimmed = content.Trim();
		if (string.IsNullOrEmpty(trimmed) || trimmed == "[]") {
			return new JArray();
		}
		try {
			return JArray.Parse(trimmed);
		} catch (Exception ex) {
			throw new InvalidOperationException(
				$"Section '{marker}' is not valid JSON array: {ex.Message}", ex);
		}
	}

	private static string ReadRawSection(string body, string marker) {
		return PageSchemaSectionReader.TryRead(body, out string content, marker) ? content.Trim() : null;
	}

	/// <summary>
	/// Replaces one marker-pair section, reporting whether the pair was actually there.
	/// </summary>
	/// <param name="replaced">
	/// <c>false</c> when the body carries no such marker PAIR: the regex matches nothing, the body comes
	/// back unchanged, and the caller's content is silently discarded. Callers that report what a write
	/// will do must read this rather than compare strings - a section whose merged content happens to equal
	/// what is already there is still genuinely applied (GH-1150).
	/// </param>
	private static string ReplaceSection(string body, string marker, string newContent, out bool replaced) {
		string pattern = $@"/\*\*{Regex.Escape(marker)}\*/([\s\S]*?)/\*\*{Regex.Escape(marker)}\*/";
		Regex regex = new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);
		string replacement = $"/**{marker}*/{newContent}/**{marker}*/";
		bool matched = false;
		string result = regex.Replace(body, _ => { matched = true; return replacement; }, 1);
		replaced = matched;
		return result;
	}
	/// <summary>
	/// Accumulates a <see cref="PageAppendProjection"/> while the real merge runs. Mutable and single-use;
	/// one instance per <c>Merge</c> call, never shared.
	/// </summary>
	/// <remarks>
	/// <see cref="SetSectionCounts"/> and <see cref="SetViewConfigDiffApplied"/> ASSIGN, where the
	/// <c>Record*</c> methods accumulate. Both are called exactly once per collector, because the collector
	/// describes a single identity-merged section and only one of <c>MergeWeb</c> / <c>MergeMobile</c> runs
	/// per merge. A second identity-merged section added later must not reuse this shape: the counts would
	/// take the last call's values while the label lists accumulated across both.
	/// </remarks>
	private sealed class ProjectionCollector {

		/// <summary>
		/// Ceiling on NAMED entries per list, so a pathological body cannot bury the response. The COUNTS
		/// are always exact and unbounded, so a truncated list never understates the scale — the consumer
		/// reports the remainder from the count.
		/// </summary>
		private const int MaxNamedOperations = 25;

		private readonly List<string> _replaced = [];
		private readonly List<string> _dropped = [];
		private readonly List<string> _collapsedIncoming = [];
		private readonly List<string> _supersededDropWarnings = [];
		private readonly List<PageAppendRemovedHandler> _removedHandlers = [];
		private int _added;
		private int _currentCount;
		private int _incomingCount;
		private int _projectedCount;
		private int _replacedCount;
		private int _droppedCount;
		private int _collapsedIncomingCount;
		private int _incomingViewModelConfigDiffCount;
		private int _incomingModelConfigDiffCount;
		private bool _viewConfigDiffApplied;

		public void RecordReplaced(OperationIdentity identity) {
			_replacedCount++;
			Append(_replaced, identity);
		}

		public void RecordDropped(OperationIdentity identity) {
			_droppedCount++;
			Append(_dropped, identity);
		}

		/// <summary>
		/// One incoming entry superseded an earlier entry of the same identity in the SAME fragment, so the
		/// earlier one never reaches the merged array. Counted, never warned about; the reasoning has one
		/// owner, on <see cref="PageAppendProjection.CollapsedIncomingOperations"/>.
		/// </summary>
		public void RecordCollapsedIncoming(OperationIdentity identity) {
			_collapsedIncomingCount++;
			Append(_collapsedIncoming, identity);
		}

		/// <summary>
		/// One ready-made, actionable sentence per IDENTITY whose further current entries were dropped.
		/// Built by the merge (not from the label lists) so the wording and the one-per-identity rule stay
		/// in one place; <c>CombineWarnings</c> does not dedupe.
		/// </summary>
		/// <summary>
		/// Records one superseded-drop sentence. Deliberately NOT capped, unlike the three named lists.
		/// </summary>
		/// <remarks>
		/// Review has proposed capping this for consistency with <see cref="MaxNamedOperations"/>; do not.
		/// The named lists are display labels and CAN be truncated because
		/// <c>droppedOperationCount</c> still reports the true scale. These sentences are the opposite: each
		/// one names a DIFFERENT component the caller has to go and re-read, and because
		/// <c>droppedOperations</c> is itself capped at 25, they are the ONLY place a component past that cap
		/// is named at all. Capping both would leave the response saying "30 were dropped" while five of those
		/// components appear nowhere in it - an unrecoverable loss of exactly the information this projection
		/// exists to surface. The list is bounded by the distinct identities in the caller's own fragment, so
		/// it is self-inflicted rather than attacker-controlled.
		/// <c>TryUpdatePage_ShouldKeepTheCountExact_WhenAppendDryRunDropsMoreThanTheNamingCap</c> pins this.
		/// </remarks>
		public void RecordSupersededDropWarning(string message) => _supersededDropWarnings.Add(message);

		public void RecordAdded() => _added++;

		/// <summary>
		/// Records the requests of the current handlers the append removed, one entry per removed handler in
		/// current-body order; grouped into one <see cref="PageAppendRemovedHandler"/> per request.
		/// </summary>
		public void RecordRemovedHandlers(IEnumerable<string> removedRequests) {
			foreach (IGrouping<string, string> group in removedRequests.GroupBy(request => request, StringComparer.Ordinal)) {
				_removedHandlers.Add(new PageAppendRemovedHandler(group.Key, group.Count()));
			}
		}

		/// <summary>
		/// Whether the merged <c>viewConfigDiff</c> array actually reaches the returned body. False when the
		/// current web body carries no <c>SCHEMA_VIEW_CONFIG_DIFF</c> marker pair to write it back into.
		/// </summary>
		/// <remarks>
		/// The backing field defaults to FALSE deliberately, so a path that forgets to call this reports
		/// "not applied" and surfaces a spurious warning in the first test, rather than claiming the array
		/// landed. Defaulting the other way would make a missed call look like success - the exact class of
		/// confident lie this projection exists to prevent.
		/// </remarks>
		public void SetViewConfigDiffApplied(bool applied) => _viewConfigDiffApplied = applied;

		public void SetConfigDiffCounts(int incomingViewModelConfigDiffCount, int incomingModelConfigDiffCount) {
			_incomingViewModelConfigDiffCount = incomingViewModelConfigDiffCount;
			_incomingModelConfigDiffCount = incomingModelConfigDiffCount;
		}

		public void SetSectionCounts(int currentCount, int incomingCount, int projectedCount) {
			_currentCount = currentCount;
			_incomingCount = incomingCount;
			_projectedCount = projectedCount;
		}

		public PageAppendProjection Build() =>
			new() {
				CurrentOperationCount = _currentCount,
				IncomingOperationCount = _incomingCount,
				ProjectedOperationCount = _projectedCount,
				AddedOperationCount = _added,
				ReplacedOperations = _replaced,
				ReplacedOperationCount = _replacedCount,
				DroppedOperations = _dropped,
				DroppedOperationCount = _droppedCount,
				CollapsedIncomingOperations = _collapsedIncoming,
				CollapsedIncomingOperationCount = _collapsedIncomingCount,
				ViewConfigDiffApplied = _viewConfigDiffApplied,
				IncomingViewModelConfigDiffOperationCount = _incomingViewModelConfigDiffCount,
				IncomingModelConfigDiffOperationCount = _incomingModelConfigDiffCount,
				SupersededDropWarnings = _supersededDropWarnings,
				RemovedHandlers = _removedHandlers
			};

		private static void Append(List<string> target, OperationIdentity identity) {
			if (target.Count >= MaxNamedOperations) {
				return;
			}
			target.Add(Describe(identity));
		}

		/// <summary>
		/// Renders an identity as a short label: the verb, then the component. Both discriminators are
		/// spelled out by <see cref="VerbLabel"/>, because two entries differing only in
		/// <c>TargetsProperties</c> would otherwise read as one repeated line.
		/// </summary>
		private static string Describe(OperationIdentity identity) => $"{VerbLabel(identity)} {identity.Name}";
	}
}
