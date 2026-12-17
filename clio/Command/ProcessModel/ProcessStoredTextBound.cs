using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clio.Command.ProcessModel;

/// <summary>
/// Refuses, before anything is sent, a build descriptor whose formula body, flow condition or mapping expression is
/// longer than the bundled CrtProcessBuilder stores (APD-20811).
/// </summary>
/// <remarks>
/// <para>The server's <c>ProcessFormulaValidator.EnsureStoredTextIsBounded</c> refuses any stored process text over
/// <c>MaxExpressionLength</c> characters. Without this check <c>create-business-process resolve-only</c> passed such a
/// descriptor and the real build then refused it, so a host that checks a call before asking the user to approve it
/// asked for an approval the build could not honour. It runs in <c>PrepareDescriptor</c>, which resolve-only and the
/// build share, so both give the same answer.</para>
/// <para>It measures the three texts of the build descriptor the server bounds as the caller wrote them, the way the
/// server measures them: <c>elements[].formula.body</c> trimmed (<c>ProcessFormulaTaskApplier</c>),
/// <c>flows[].condition</c> and <c>mappings[].expression</c> as sent (<c>ProcessGraphBuilder.AddFlow</c>,
/// <c>ProcessMappingService</c>). It does NOT measure what <see cref="NotCheckedNote"/> names: the server bounds the
/// formula body and the flow condition again after it expands <c>[#Element.Parameter#]</c> names into meta paths,
/// which needs the process clio does not have, and it bounds several texts inside element blocks (change data, Send
/// email, performer, connection, filter, open page, file processing) that this check does not walk.</para>
/// <para><see cref="MaxStoredTextLength"/> is held equal to the bundled package's constant by
/// <c>ProcessStoredTextBoundTests</c>, which reads it from the archive clio ships.</para>
/// </remarks>
internal static class ProcessStoredTextBound {

	/// <summary>
	/// The longest text, in UTF-16 code units, the bundled CrtProcessBuilder stores
	/// (<c>ProcessFormulaValidator.MaxExpressionLength</c>).
	/// </summary>
	internal const int MaxStoredTextLength = 2048;

	/// <summary>
	/// What this check does not measure, for the resolve-only answer: the site still checks these when it builds.
	/// </summary>
	internal const string NotCheckedNote = "Not checked here, the site checks them when it builds: the "
		+ "2048-character limit measured again after the site replaces element and parameter names with ids, and the "
		+ "same limit on the expressions inside element blocks (change data, Send email, performer, connection, filter, "
		+ "open page, file processing).";

	/// <summary>
	/// Returns the refusal for every formula body, flow condition and mapping expression longer than
	/// <see cref="MaxStoredTextLength"/>, or <see langword="null"/> when there is none.
	/// </summary>
	/// <param name="descriptor">The parsed build descriptor. Another shape, or a member of the wrong type, is not
	/// refused here: the key check and the server answer it.</param>
	/// <returns>The refusal naming each text by where it is, its length and the limit, never the text itself.</returns>
	internal static string Check(JsonNode descriptor) {
		if (descriptor is not JsonObject root) {
			return null;
		}
		List<string> overLimit = [];
		foreach (JsonObject element in Objects(root, "elements")) {
			if (element["formula"] is JsonObject formula && Text(formula, "body") is { } body) {
				AddIfOver(overLimit, body.Trim(),
					$"the expression of the formula element '{Text(element, "name")}'");
			}
		}
		foreach (JsonObject flow in Objects(root, "flows")) {
			AddIfOver(overLimit, Text(flow, "condition"),
				$"the condition on the flow from '{Text(flow, "source")}' to '{Text(flow, "target")}'");
		}
		foreach (JsonObject mapping in Objects(root, "mappings")) {
			string target = string.IsNullOrWhiteSpace(Text(mapping, "targetProcessParameter"))
				? $"{Text(mapping, "elementName")}.{Text(mapping, "elementParameter")}"
				: Text(mapping, "targetProcessParameter");
			AddIfOver(overLimit, Text(mapping, "expression"), $"the 'expression' mapping for target '{target}'");
		}
		return overLimit.Count == 0
			? null
			: "Nothing was sent: " + string.Join("; ", overLimit) + $". CrtProcessBuilder stores at most "
				+ $"{MaxStoredTextLength} characters of process text, so BuildProcess would refuse this process. Shorten "
				+ "each text, for example by splitting a long formula across several formula elements.";
	}

	/// <summary>Throws the refusal <see cref="Check"/> returns, if any.</summary>
	/// <exception cref="InvalidOperationException">A text is longer than <see cref="MaxStoredTextLength"/>.</exception>
	internal static void Enforce(JsonNode descriptor) {
		string error = Check(descriptor);
		if (error is not null) {
			throw new InvalidOperationException(error);
		}
	}

	private static void AddIfOver(List<string> overLimit, string text, string where) {
		// Blank text is never stored as a formula, so the server does not bound it either.
		if (!string.IsNullOrWhiteSpace(text) && text.Length > MaxStoredTextLength) {
			overLimit.Add($"{where} is {text.Length} characters long");
		}
	}

	private static IEnumerable<JsonObject> Objects(JsonObject parent, string key) {
		if (parent[key] is not JsonArray items) {
			yield break;
		}
		foreach (JsonNode item in items) {
			if (item is JsonObject value) {
				yield return value;
			}
		}
	}

	private static string Text(JsonObject parent, string key) =>
		parent[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
