using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Shared helpers for MCP tools that bind a single <c>args</c> record with kebab-case fields: which
/// parameters the SDK binds from caller arguments, the unknown-argument and legacy-alias refusals over the
/// <c>[JsonExtensionData]</c> overflow bag, the edit-distance ranking behind "did you mean" suggestions, and
/// the reader for JSON-document arguments that accept a value or a string holding it. Keeping them here
/// keeps the behavior (and the SonarCloud duplication budget) in one place; each caller keeps its own
/// canonical alias map and wording via the parameters.
/// </summary>
internal static class McpToolArgumentSupport {
	/// <summary>
	/// True when the SDK binds this parameter from the request's <c>arguments</c> object. Parameters the
	/// SDK injects from the request context (<see cref="RequestContext{T}"/>, <see cref="CancellationToken"/>,
	/// <see cref="IServiceProvider"/>, <c>McpServer</c>, and anything else the MCP SDK owns) are not bound
	/// from caller-supplied arguments, so they are excluded when deciding how many user-supplied
	/// parameters a tool exposes.
	/// </summary>
	/// <remarks>
	/// ENG-95885: this predicate is the SINGLE definition shared by <c>ClioRunTool</c>'s argument mapping
	/// and <c>McpToolErrorFilter</c>'s flat-argument normalizer. Both must agree on "exactly one bindable
	/// non-framework composite parameter" — if they drifted apart, the normalizer could rewrite a
	/// <c>clio-run</c> payload that <c>ClioRunExecutor.RecoverWrappedCall</c> also claims ownership of, and
	/// two mechanisms would fight over the same arguments object.
	/// </remarks>
	public static bool IsBindableToolParameter(ParameterInfo parameter) {
		ArgumentNullException.ThrowIfNull(parameter);
		return !IsFrameworkOwnedType(parameter.ParameterType);
	}

	/// <summary>
	/// True when <paramref name="type"/> belongs to the hosting framework rather than to a tool's own
	/// caller-supplied argument contract. Three independent rules, none of them name-based:
	/// <list type="number">
	/// <item><description>the two BCL context types the SDK injects (<see cref="CancellationToken"/>,
	/// <see cref="IServiceProvider"/>);</description></item>
	/// <item><description>anything declared in the MCP SDK's own assembly — <c>McpServer</c>,
	/// <c>IMcpServer</c>, <see cref="RequestContext{T}"/>, <c>ProgressToken</c> and every future
	/// SDK-injected type, whatever namespace the SDK puts it in;</description></item>
	/// <item><description>anything ASSIGNABLE TO <c>McpServer</c>, which catches a host-defined subclass
	/// declared OUTSIDE the SDK assembly — the one framework shape rule 2 cannot see.</description></item>
	/// </list>
	/// </summary>
	/// <remarks>
	/// The exclusion is keyed on the SDK ASSEMBLY, never on a namespace-name prefix. A prefix match
	/// (<c>type.Namespace.StartsWith("ModelContextProtocol")</c>) silently swallowed any unrelated type
	/// whose namespace merely began with those characters, and silently missed an <c>McpServer</c>
	/// subclass declared elsewhere — both of which would move the "exactly one bindable parameter" count
	/// and hand the normalizer a payload it must not rewrite. Assembly identity plus
	/// <see cref="Type.IsAssignableFrom"/> cannot drift that way at the next SDK upgrade.
	/// Pinned by <c>McpToolArgumentSupportTests</c>.
	/// </remarks>
	public static bool IsFrameworkOwnedType(Type type) {
		ArgumentNullException.ThrowIfNull(type);
		if (type == typeof(CancellationToken) || type == typeof(IServiceProvider)) {
			return true;
		}
		if (type.Assembly == McpSdkAssembly) {
			return true;
		}
		return typeof(ModelContextProtocol.Server.McpServer).IsAssignableFrom(type);
	}

	/// <summary>
	/// The assembly that owns every SDK-injected parameter type. Resolved from a type the tool layer
	/// actually declares, so it follows the SDK package rather than a hardcoded assembly name.
	/// </summary>
	private static readonly Assembly McpSdkAssembly =
		typeof(ModelContextProtocol.Server.McpServer).Assembly;

	/// <summary>
	/// True for a composite ("args record") parameter — a non-string reference type the tool expects to
	/// receive as ONE bound argument object. Scalars (string, bool, numbers, enums, and any other value
	/// type) are bound by name from the arguments object instead, so a single scalar parameter is not a
	/// composite wrapper.
	/// </summary>
	public static bool IsCompositeArgsParameter(Type type) {
		ArgumentNullException.ThrowIfNull(type);
		Type underlying = Nullable.GetUnderlyingType(type) ?? type;
		if (underlying == typeof(string) || underlying.IsValueType) {
			return false;
		}
		return !IsJsonArrayShaped(underlying);
	}

	/// <summary>
	/// True for a type System.Text.Json binds from a JSON ARRAY rather than a JSON object.
	/// </summary>
	/// <remarks>
	/// ENG-95885 review round 7. "Non-string reference type" swept in arrays, <c>List&lt;T&gt;</c> and
	/// every other sequence, none of which arrives as a JSON object — so wrapping a payload for one would
	/// be nonsense. It was latent only because such a type yields no canonical names today, and
	/// <c>List&lt;T&gt;</c> shows why that is thin cover: it exposes a public settable <c>Capacity</c>,
	/// which the canonical-name walk would happily report as a supplyable wire field.
	/// <para>
	/// Dictionaries are deliberately NOT excluded: they bind from a JSON object, they are how
	/// <c>clio-run</c> carries its inner <c>args</c>, and this predicate is shared with
	/// <c>ClioRunTool</c> by construction — excluding them would change what that tool considers a
	/// composite parameter, which is the one thing this seam exists to keep in step.
	/// </para>
	/// </remarks>
	private static bool IsJsonArrayShaped(Type type) {
		if (!typeof(System.Collections.IEnumerable).IsAssignableFrom(type)) {
			return false;
		}
		return !IsDictionaryShaped(type) && !type.GetInterfaces().Any(IsDictionaryShaped);
	}

	/// <summary>True for a dictionary contract, which binds from a JSON object and stays composite.</summary>
	private static bool IsDictionaryShaped(Type candidate) =>
		typeof(System.Collections.IDictionary).IsAssignableFrom(candidate)
		|| (candidate.IsGenericType
			&& (candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>)
				|| candidate.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));

	/// <summary>
	/// The shared trigger predicate: true when <paramref name="method"/> exposes EXACTLY ONE bindable
	/// non-framework parameter and that parameter is composite. This is the only shape for which a flat
	/// argument payload is unambiguous — a multi-parameter tool (e.g. <c>clio-run</c>'s
	/// <c>command</c> + <c>args</c>) or a single-scalar tool binds top-level keys by parameter name, so
	/// its payload must never be rewritten.
	/// </summary>
	/// <param name="method">The tool implementation method.</param>
	/// <param name="parameter">The single composite parameter when the predicate holds; otherwise <c>null</c>.</param>
	public static bool TryGetSingleCompositeParameter(
		MethodInfo method,
		[NotNullWhen(true)] out ParameterInfo? parameter) {
		ArgumentNullException.ThrowIfNull(method);
		parameter = null;
		ParameterInfo[] bindable = method.GetParameters().Where(IsBindableToolParameter).ToArray();
		if (bindable.Length != 1 || !IsCompositeArgsParameter(bindable[0].ParameterType)) {
			return false;
		}
		parameter = bindable[0];
		return true;
	}

	/// <summary>
	/// The camelCase / snake_case mis-spellings of <c>environment-name</c> an LLM tends to emit, each mapped to
	/// the canonical kebab-case name so a wrong spelling is rejected with a rename hint instead of silently
	/// binding to nothing. Shared by every environment-scoped tool so the pair is defined once; a tool with extra
	/// fields seeds its own map from this and adds them.
	/// </summary>
	/// <remarks>
	/// ENG-98566 review finding 11: the map is OrdinalIgnoreCase because the JSON binder matches property
	/// names case-insensitively. A capitalised spelling such as <c>EnvironmentName</c> still fails to bind -
	/// the HYPHEN is what it gets wrong - so it lands in the overflow bag, and under an Ordinal comparer it
	/// missed the rename hint and came back as a bare unknown key.
	/// <para>
	/// SCOPE: a tool that copies this map into its own dictionary must carry the comparer over. Several
	/// theming and package tools build <c>new(EnvironmentNameAliases, StringComparer.Ordinal)</c> to add
	/// their own entries, which DISCARDS this comparer - so they still answer a capitalised spelling with a
	/// bare unknown-key list. Not a regression (they were always Ordinal) and out of this ticket's scope,
	/// but do not read this remark as saying the whole surface is covered.
	/// </para>
	/// </remarks>
	public static readonly IReadOnlyDictionary<string, string> EnvironmentNameAliases =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
			["environmentName"] = "environment-name",
			["environment_name"] = "environment-name",
			// ENG-95885: the bare 'environment' spelling was the one missing member of this set — it is
			// what an agent writes when it is thinking about the CLI's -e/--environment flag. Like every
			// other entry it is REJECTION-ONLY: it produces a rename hint, never a silent binding, so the
			// accepted field set stays exactly the canonical kebab-case one.
			["environment"] = "environment-name"
		};

	/// <summary>
	/// The single unknown-argument check for an environment-scoped MCP tool: inspects the args record's
	/// <c>[JsonExtensionData]</c> overflow bag and returns the refusal to hand back, or <see langword="null"/>
	/// when the caller supplied nothing unexpected.
	/// </summary>
	/// <remarks>
	/// <para>
	/// ENG-98566. Why every tool needs this rather than relying on the filter: an args record binds through
	/// <c>BindingsModule.CreateMcpSerializerOptions()</c>, a copy of <c>McpJsonUtilities.DefaultOptions</c>
	/// WITHOUT <c>JsonUnmappedMemberHandling.Disallow</c>, so a key matching no <c>[JsonPropertyName]</c> is
	/// discarded with no error. <c>McpToolErrorFilter</c>'s classifier does not cover it twice over: it runs
	/// from <c>MatchedPrimitive</c>, null for anything outside <c>McpCoreToolProfile.CoreToolTypes</c>, so the
	/// whole long tail is never classified in ANY shape; and even for a RESIDENT tool it inspects only the FLAT
	/// payload, passing an already-wrapped <c>{"args":{...}}</c> call - the shape the published schema asks for
	/// - straight through. The bag plus this check is the only defence, and a bag nobody reads is the failure
	/// mode rather than the fix.
	/// </para>
	/// <para>
	/// The global alternative was considered and REJECTED, and the reasoning is recorded in
	/// <c>docs/knowledge/McpServer/mcp-arg-records-swallow-unbound-fields.md</c>: the loose binding is
	/// deliberate for forward compatibility across MCP SDK versions, and turning <c>Disallow</c> on globally
	/// would reject payloads that older or newer clients legitimately decorate. Do not "simplify" this away.
	/// </para>
	/// <para>
	/// The NULL-<c>args</c> check deliberately does NOT live here. It has to run before the caller can read
	/// the bag to pass in, and keeping it inline at each call site is what lets the analyser prove no field
	/// read is reached with a null argument object - the condition that clears <c>csharpsquid:S2259</c>.
	/// </para>
	/// </remarks>
	/// <param name="extensionData">The args record's overflow bag.</param>
	/// <param name="validArgsHint">The calling tool's canonical field list, echoed on an unknown key.</param>
	public static string? BuildUnknownArgumentError(
			IReadOnlyDictionary<string, JsonElement>? extensionData, string validArgsHint) =>
		BuildLegacyAliasError(extensionData, EnvironmentNameAliases, ".", validArgsHint);

	/// <summary>Most caller-supplied key names echoed back in one message.</summary>
	/// <remarks>
	/// ENG-98566. The single definition of these bounds, shared with
	/// <c>McpToolErrorFilter.DescribeCallerKeys</c>, which acquired them first (ENG-95885 review round 9)
	/// while this path - the one a NON-RESIDENT tool's overflow bag reaches, and the only unknown-key
	/// defence such a tool has - was left unbounded. The two sinks are the same: caller-controlled key
	/// names inside server-authored framing, in a TextContentBlock that reaches the hosting agent's
	/// transcript.
	/// </remarks>
	public const int MaxEchoedKeys = 10;

	/// <summary>Longest single caller-supplied key name echoed back. See <see cref="MaxEchoedKeys"/>.</summary>
	public const int MaxEchoedKeyLength = 120;

	/// <summary>
	/// Renders ONE caller-supplied key name for a message: length-capped and sanitized, so a key carrying
	/// a newline or an ESC sequence cannot forge lines that read as clio's own text.
	/// </summary>
	/// <param name="key">The raw key as the caller spelled it.</param>
	public static string DescribeCallerKey(string key) =>
		// The quote characters are stripped, not escaped: callers render this inside '...' or "..." framing,
		// and a key carrying the closing quote would otherwise terminate it and continue as prose in
		// server-authored text that reaches the hosting agent's transcript. SanitizeForDisplay deliberately
		// leaves prose alone - it stops an invented LINE, not an invented sentence - so the quoting has to be
		// made non-terminable here instead.
		Clio.Common.TextUtilities.SanitizeForDisplay(key ?? string.Empty, MaxEchoedKeyLength)
			.Replace("'", string.Empty)
			.Replace("\"", string.Empty);

	/// <summary>
	/// Lower-cases an argument key and drops <c>-</c> and <c>_</c>, so <c>package-name</c>, <c>package_name</c> and
	/// <c>packageName</c> are one spelling. For matching synonyms only; messages echo the caller's own spelling.
	/// </summary>
	/// <param name="key">The key as the caller spelled it.</param>
	public static string NormalizeArgumentKey(string key) =>
		(key ?? string.Empty).Replace("-", string.Empty, StringComparison.Ordinal)
			.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

	/// <summary>
	/// The warning a tool returns when it accepted a synonym of one of its arguments, so every tool that accepts one
	/// words it the same way.
	/// </summary>
	/// <param name="callerKey">The key as the caller spelled it; sanitized here.</param>
	/// <param name="canonical">The canonical argument name it was accepted as.</param>
	public static string AcceptedSynonymNote(string callerKey, string canonical) =>
		$"Argument '{DescribeCallerKey(callerKey)}' was accepted as '{canonical}'; use '{canonical}' in future calls.";

	/// <summary>
	/// Joins already-rendered caller-key fragments, capped at <see cref="MaxEchoedKeys"/> with an
	/// "and N more" tail. Without the cap a payload of many distinct keys costs a proportional
	/// <c>string.Join</c> and an equally proportional response, for a call that never reaches a tool.
	/// <para>
	/// The cap applies PER LIST, so a message carrying both halves can name up to twice
	/// <see cref="MaxEchoedKeys"/>. That is deliberate: the two lists answer different questions - which
	/// keys to rename and which are unknown - and truncating them against one shared budget would let a
	/// long rename list hide every unknown key, which is the half the caller cannot guess.
	/// </para>
	/// <para>
	/// The redaction cost belongs to the CALLER, not to this method: since ENG-98566 both sinks share this
	/// join, and only the filter's own path runs a redaction pass. The overflow-bag path lands in
	/// <c>CommandExecutionResult.FromValidationError</c> or a typed response's error field, neither of which
	/// is routed through <c>SensitiveErrorTextRedactor</c> - correctly, since its content is caller-authored
	/// key names rather than server-derived text.
	/// </para>
	/// </summary>
	/// <param name="renderedKeys">Fragments produced from <see cref="DescribeCallerKey"/>.</param>
	public static string JoinCallerKeys(IReadOnlyList<string> renderedKeys) {
		string shown = string.Join(", ", renderedKeys.Take(MaxEchoedKeys));
		int hidden = renderedKeys.Count - Math.Min(renderedKeys.Count, MaxEchoedKeys);
		return hidden > 0 ? $"{shown} and {hidden} more" : shown;
	}

	/// <summary>
	/// Builds a single actionable rename hint from the fields an MCP arg record could not bind
	/// (captured in its <c>[JsonExtensionData]</c> bag). Known camelCase/snake_case spellings are
	/// reported as <c>'alias' -&gt; 'canonical'</c> renames; everything else is listed as unknown
	/// with the caller-supplied valid-field hint. Returns <c>null</c> when there is nothing to
	/// flag (no overflow), so a clean call passes straight through.
	/// </summary>
	/// <param name="extensionData">The arg record's overflow bag (unbound JSON fields).</param>
	/// <param name="aliases">Canonical map of known mis-spelling -&gt; canonical kebab-case name.</param>
	/// <param name="renameSuffix">Trailing text appended after the rename list (e.g. <c>"."</c> or a type reminder); use <c>""</c> for none.</param>
	/// <param name="unknownHint">Sentence appended after the unknown-args list, e.g. <c>"Valid: a, b, c."</c>.</param>
	public static string? BuildLegacyAliasError(
		IReadOnlyDictionary<string, JsonElement>? extensionData,
		IReadOnlyDictionary<string, string> aliases,
		string renameSuffix,
		string unknownHint) {
		if (extensionData is null || extensionData.Count == 0) {
			return null;
		}
		List<string> mapped = [];
		List<string> unknown = [];
		foreach (string key in extensionData.Keys) {
			if (aliases.TryGetValue(key, out string? canonical)) {
				// The CANONICAL half is server-declared and therefore trusted and bounded; only the
				// caller's own spelling is sanitized.
				mapped.Add($"'{DescribeCallerKey(key)}' -> '{canonical}'");
			} else {
				unknown.Add($"'{DescribeCallerKey(key)}'");
			}
		}
		List<string> parts = [];
		if (mapped.Count > 0) {
			parts.Add("Rename: " + JoinCallerKeys(mapped) + renameSuffix);
		}
		if (unknown.Count > 0) {
			parts.Add("Unknown args: " + JoinCallerKeys(unknown) + ". " + unknownHint);
		}
		return parts.Count > 0 ? string.Join(" ", parts) : null;
	}

	/// <summary>
	/// Ranks distinct alternative tool names, preferring an exact subject match for set/update synonyms.
	/// </summary>
	/// <param name="requestedName">The unresolved tool name.</param>
	/// <param name="candidates">Tool names available to the calling surface.</param>
	/// <returns>At most three alternatives, excluding the requested name regardless of casing.</returns>
	public static IReadOnlyList<string> SuggestToolNames(string requestedName, IEnumerable<string> candidates) {
		string rankingName = requestedName.Length > 64 ? requestedName[..64] : requestedName;
		string? synonym = null;
		if (rankingName.StartsWith("set-", StringComparison.OrdinalIgnoreCase)) {
			synonym = "update-" + rankingName[4..];
		} else if (rankingName.StartsWith("update-", StringComparison.OrdinalIgnoreCase)) {
			synonym = "set-" + rankingName[7..];
		}
		return candidates
			.Where(name => !string.IsNullOrWhiteSpace(name)
				&& !string.Equals(name, requestedName, StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => string.Equals(name, synonym, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
			.ThenBy(name => LevenshteinDistance(rankingName, name))
			.ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
			.Take(3)
			.ToArray();
	}

	/// <summary>
	/// Case-insensitive Levenshtein edit distance between two identifiers. Drives the "closest
	/// match" ranking for unknown tool names and unknown component types. Equal strings score 0.
	/// </summary>
	public static int LevenshteinDistance(string? source, string? target) {
		string left = (source ?? string.Empty).ToLowerInvariant();
		string right = (target ?? string.Empty).ToLowerInvariant();
		if (left.Length == 0) {
			return right.Length;
		}
		if (right.Length == 0) {
			return left.Length;
		}
		int[,] matrix = new int[left.Length + 1, right.Length + 1];
		for (int i = 0; i <= left.Length; i++) {
			matrix[i, 0] = i;
		}
		for (int j = 0; j <= right.Length; j++) {
			matrix[0, j] = j;
		}
		for (int i = 1; i <= left.Length; i++) {
			for (int j = 1; j <= right.Length; j++) {
				int cost = left[i - 1] == right[j - 1] ? 0 : 1;
				matrix[i, j] = Math.Min(
					Math.Min(matrix[i - 1, j] + 1, matrix[i, j - 1] + 1),
					matrix[i - 1, j - 1] + cost);
			}
		}
		return matrix[left.Length, right.Length];
	}

	/// <summary>
	/// Reads a JSON-document argument that a caller may send EITHER as the JSON value itself or as a string
	/// holding its JSON text, and returns the text the command layer parses.
	/// </summary>
	/// <remarks>
	/// ENG-100153. The process-designer tools used to bind these arguments as <see cref="string"/>, so the
	/// natural call - the descriptor as a JSON object - was refused by the binder before the tool ran, and an
	/// agent had to serialize, escape and re-check the document through a shell to hand over a value it
	/// already held. Binding as <see cref="JsonElement"/> and normalizing here accepts both forms without a
	/// converter: a converter can only reject by throwing into the binder, which answers with a statement
	/// about a .NET type instead of this contract (see
	/// <c>docs/knowledge/McpServer/odata-read-column-lists-bind-loosely-on-purpose.md</c>).
	/// <para>
	/// A string is returned VERBATIM, never parsed here: that keeps the long-standing string form
	/// byte-identical, and leaves "not valid JSON" / "must be a JSON object" to the command, which already
	/// words them. A value of the expected kind is returned as its raw JSON text, so the command sees the
	/// same document the caller sent.
	/// </para>
	/// <para>
	/// Use it ONLY for an argument whose string form already was the contract (today the process-designer
	/// <c>descriptor</c> and <c>operations</c>). An argument declared as an object keeps refusing a JSON
	/// string, as <c>clio/Command/McpServer/AGENTS.md</c> requires; reading it through this helper would
	/// widen that contract for good.
	/// </para>
	/// <para>
	/// The refusal follows the exit-code contract of <see cref="CommandExecutionResult"/>: every refusal here is a
	/// caller error and answers exit code 1 (<see cref="CommandExecutionResult.FromValidationError"/>), the code the
	/// command gives the same mistake in string form. That covers a document of the wrong kind, a string that
	/// cannot be read as text, and a missing document - absent, JSON <c>null</c>, or an empty or whitespace-only
	/// string - which is the same mistake spelled another way. The missing document answered -1 before
	/// ENG-100153; the tools' older environment-name and process-identity checks still do, and ENG-99100 tracks
	/// those.
	/// </para>
	/// </remarks>
	/// <param name="value">The bound argument; <see cref="JsonValueKind.Undefined"/> when the key was absent.</param>
	/// <param name="expectedKind">
	/// The container kind the document must be: <see cref="JsonValueKind.Object"/> or
	/// <see cref="JsonValueKind.Array"/>; any other kind is a programming error and throws.
	/// </param>
	/// <param name="argumentName">The wire name, used in the refusal.</param>
	/// <param name="json">The JSON text to hand to the command, or empty on refusal.</param>
	/// <param name="refusal">
	/// The result to answer the caller with when the argument is refused; <see langword="null"/> when
	/// <paramref name="json"/> is usable.
	/// </param>
	/// <returns><see langword="true"/> when <paramref name="json"/> holds text for the command to parse.</returns>
	public static bool TryReadJsonDocumentArgument(JsonElement value, JsonValueKind expectedKind,
		string argumentName, out string json, [NotNullWhen(false)] out CommandExecutionResult? refusal) {
		if (expectedKind is not (JsonValueKind.Object or JsonValueKind.Array)) {
			throw new ArgumentOutOfRangeException(nameof(expectedKind), expectedKind,
				"A JSON-document argument is an object or an array.");
		}
		json = string.Empty;
		refusal = null;
		if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) {
			refusal = MissingJsonDocument(argumentName);
			return false;
		}
		string expected = expectedKind == JsonValueKind.Array ? "a JSON array" : "a JSON object";
		if (value.ValueKind == JsonValueKind.String) {
			if (!TryGetText(value, out string text)) {
				refusal = CommandExecutionResult.FromValidationError(
					$"{argumentName} must be {expected}, or a string holding one. "
					+ "Received a JSON string that is not valid text.");
				return false;
			}
			if (string.IsNullOrWhiteSpace(text)) {
				refusal = MissingJsonDocument(argumentName);
				return false;
			}
			json = text;
			return true;
		}
		if (value.ValueKind != expectedKind) {
			refusal = CommandExecutionResult.FromValidationError(
				$"{argumentName} must be {expected}, or a string holding one. "
				+ $"Received a JSON {DescribeKind(value.ValueKind)}.");
			return false;
		}
		json = value.GetRawText();
		return true;
	}

	/// <summary>
	/// Whether a JSON-document argument carries nothing: absent, JSON <c>null</c>, or a string that is empty or
	/// whitespace. <see cref="TryReadJsonDocumentArgument"/> refuses such a value as missing; a tool whose
	/// argument is optional tests it first and treats it as "not supplied".
	/// </summary>
	/// <param name="value">The bound argument; <see cref="JsonValueKind.Undefined"/> when the key was absent.</param>
	/// <returns><see langword="true"/> when the argument carries no document.</returns>
	public static bool IsAbsentJsonDocument(JsonElement value) =>
		value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
		|| (value.ValueKind == JsonValueKind.String && TryGetText(value, out string text)
			&& string.IsNullOrWhiteSpace(text));

	private static CommandExecutionResult MissingJsonDocument(string argumentName) =>
		CommandExecutionResult.FromValidationError($"{argumentName} is required and cannot be empty.");

	// GetString throws for a string carrying an unpaired surrogate escape; before ENG-100153 the binder refused
	// such a value, so it is answered here as a refusal rather than escaping the tool as an exception.
	private static bool TryGetText(JsonElement value, out string text) {
		try {
			text = value.GetString() ?? string.Empty;
			return true;
		}
		catch (InvalidOperationException) {
			text = string.Empty;
			return false;
		}
	}

	// The JSON name of a value kind: True and False are both a boolean to the caller who sent it.
	private static string DescribeKind(JsonValueKind kind) =>
		kind switch {
			JsonValueKind.True or JsonValueKind.False => "boolean",
			_ => kind.ToString().ToLowerInvariant()
		};
}
