namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/// <summary>
/// Shared parsing for Creatio DataService <c>SelectQuery</c> responses.
/// </summary>
/// <remarks>
/// DataService returns HTTP 200 even for failures — e.g. restricted <c>SysSchema</c> / <c>SysPackage</c>
/// access (called out in AGENTS.md), an invalid path in a filter, or an auth problem — carrying a failure
/// envelope (<c>success:false</c> / <c>errorInfo</c> / <c>responseStatus</c>) instead of <c>rows</c>.
/// Reading the missing <c>rows</c> token as an empty array would silently report that failure as a
/// successful, empty result, so callers would skip every schema/section with no error surfaced. This
/// helper detects the failure envelope and throws so the command reports the real error, and returns the
/// rows only for a genuine success (including a genuinely empty result set).
/// </remarks>
internal static class DataServiceSelectResponse {

	/// <summary>Returns the rows of a successful response.</summary>
	/// <param name="json">The response body.</param>
	/// <param name="optionalColumns">
	/// Aliases (the keys in <c>columns.items</c>) the caller can do without, because some platform versions do not have
	/// the column. The caller has to handle a row without them.
	/// </param>
	/// <returns>The rows, possibly none.</returns>
	/// <exception cref="InvalidOperationException">
	/// The select failed, or the server dropped a selected column that is not in <paramref name="optionalColumns"/>.
	/// </exception>
	public static JArray ReadRows(string json, params string[] optionalColumns) =>
		Rows(JObject.Parse(json), optionalColumns);

	/// <summary>
	/// <see cref="ReadRows"/> with every value kept as the server wrote it. <see cref="JObject.Parse(string)"/> turns
	/// an ISO date string into a <see cref="DateTime"/> whose <c>ToString()</c> is culture-formatted and drops the
	/// milliseconds, so a date read back and sent again as a filter value no longer matches the row it came from.
	/// </summary>
	public static JArray ReadRowsVerbatim(string json, params string[] optionalColumns) {
		using Newtonsoft.Json.JsonTextReader reader = new(new System.IO.StringReader(json)) {
			DateParseHandling = Newtonsoft.Json.DateParseHandling.None
		};
		return Rows(JObject.Load(reader), optionalColumns);
	}

	private static JArray Rows(JObject parsed, IReadOnlyCollection<string> optionalColumns) {
		if (TryGetFailure(parsed, out string message)) {
			throw new InvalidOperationException($"SelectQuery failed: {message}");
		}

		// DataService leaves a column whose path it does not know out of the rows and still answers success:true, so the
		// caller would read the column as an empty value.
		List<string> dropped = (parsed["notFoundColumns"] as JArray ?? [])
			.Select(alias => alias.ToString())
			.Except(optionalColumns, StringComparer.Ordinal)
			.ToList();
		if (dropped.Count > 0) {
			throw new InvalidOperationException("SelectQuery left out the selected column(s) "
				+ string.Join(", ", dropped.Select(alias => $"'{alias}'"))
				+ ": this platform does not have a column at the requested path.");
		}

		return parsed["rows"] as JArray ?? [];
	}

	/// <summary>
	/// Classifies a parsed DataService <c>SelectQuery</c> envelope as a failure. This is the single
	/// authoritative failure-detection policy for the endpoint — <see cref="ReadRows"/> throws on it,
	/// while tuple-returning callers (e.g. the schema-layer enumerators) surface it as an error string —
	/// so every consumer keys failure off the same signals instead of the weaker <c>success</c>-only check:
	/// an explicit <c>success:false</c>, a non-empty <c>errorInfo</c> object, a <c>responseStatus</c> error
	/// code, or — as a backstop — a body carrying no <c>rows</c> token at all.
	/// </summary>
	/// <param name="parsed">The parsed SelectQuery response envelope.</param>
	/// <param name="message">
	/// When the return value is <see langword="true"/>, the human-readable failure reason (the
	/// <c>errorInfo</c>/<c>responseStatus</c> message, or a stable fallback); otherwise <see langword="null"/>.
	/// </param>
	/// <returns><see langword="true"/> when the envelope is a failure; otherwise <see langword="false"/>.</returns>
	/// <remarks>
	/// A JSON <c>"errorInfo": null</c> — a common success shape — parses in Newtonsoft to a JValue of type
	/// Null, which is NOT C# null, so a bare <c>parsed["errorInfo"] != null</c> test misfires on an otherwise
	/// successful envelope (and then throws an opaque JValue-indexing error reading <c>["message"]</c>).
	/// <c>as JObject</c> yields C# null for both the absent and the JSON-null case, so only an actual error
	/// object is a failure signal — and only a NON-EMPTY one, so a success envelope carrying <c>errorInfo:{}</c>
	/// is not misread as a failure. <c>success</c> is read via the nullable <c>Value&lt;bool?&gt;()</c> so a
	/// <c>"success": null</c> token does not throw.
	/// </remarks>
	public static bool TryGetFailure(JObject parsed, out string message) {
		JObject errorInfo = parsed["errorInfo"] as JObject;
		// Require the error object to be non-empty: a success envelope that carries an empty "errorInfo": {} must
		// not be misread as a failure (which would turn a genuine success into a hard error with no message).
		bool hasErrorInfo = errorInfo != null && errorInfo.HasValues;
		if (parsed["success"]?.Value<bool?>() == false
			|| hasErrorInfo
			|| !string.IsNullOrEmpty(parsed["responseStatus"]?["ErrorCode"]?.Value<string>())) {
			message = errorInfo?["message"]?.Value<string>()
				?? parsed["responseStatus"]?["Message"]?.Value<string>()
				?? "Creatio DataService returned a failure response with no rows";
			return true;
		}

		// No explicit failure signal, but also no rows token at all (as opposed to an empty array): a well-formed
		// success always carries "rows". A signal-less, rows-less body (e.g. a truncated/garbled 200, or an
		// atypical failure envelope) must NOT be reported as an empty success — for the migration tools that would
		// read as "nothing to migrate" and silently skip everything. Treat it as a failure instead. A JSON
		// "rows": null parses to a JValue-Null (NOT C# null), so test both the absent token and the null token.
		JToken rows = parsed["rows"];
		if (rows == null || rows.Type == JTokenType.Null) {
			message = "Creatio DataService returned a response with no rows and no explicit success signal";
			return true;
		}

		message = null;
		return false;
	}
}
