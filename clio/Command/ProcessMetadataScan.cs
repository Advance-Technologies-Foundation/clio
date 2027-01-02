using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// The paged scan of process schema metadata that finds which processes reference something (a web service, a
/// Sub-agent). The platform has no index of what a process element references and <c>SysSchema.MetaData</c> cannot
/// be filtered on the server (it is a binary column), so every process row is read with its metadata, a page at a
/// time, and a caller-supplied matcher decides what each row references.
/// </summary>
/// <remarks>
/// Shared by <c>WebServiceDesigner.FindUsages</c> (Call web service elements), the Sub-agent callers scan (Call
/// Creatio.ai elements) and the page usage scan (elements that open a page, in processes and cases); only the matcher
/// differs. <see cref="TryFindNodes"/> tells metadata that cannot be parsed from metadata without a match, so a matcher
/// can count the former as a possible reference instead of skipping it.
/// </remarks>
internal static class ProcessMetadataScan {

	/// <summary>Rows per page. One row's metadata is about 80 KB on a product stand, so a page is a few MB.</summary>
	internal const int PageSize = 50;

	/// <summary>The schema manager of business processes.</summary>
	internal const string ProcessManagerName = "ProcessSchemaManager";

	/// <summary>The column the metadata comes back in.</summary>
	internal const string MetaDataColumn = DataServiceRowReader.MetaDataColumn;

	private const string OrderColumn = "Id";

	/// <summary>The only property of the root object of a schema's metadata.</summary>
	private const string RootKey = "MetaData";

	/// <summary>
	/// Reads every process schema row, <see cref="PageSize"/> rows at a time ordered by <c>Id</c>, and collects what
	/// <paramref name="matchRow"/> finds in each.
	/// </summary>
	/// <param name="reader">The DataService reader.</param>
	/// <param name="columns">
	/// The <c>SysSchema</c> columns to read; include <see cref="MetaDataColumn"/> for the matcher to see the metadata.
	/// <c>Id</c> is added when missing, because the pages are ordered by it.
	/// </param>
	/// <param name="matchRow">What one row references; an empty sequence for a row that references nothing.</param>
	/// <param name="managerName">The schema manager whose schemas are read; business processes by default.</param>
	/// <param name="startOffset">Rows to skip, for a caller that continues an earlier scan.</param>
	/// <param name="shouldStop">
	/// Asked after every page that is not the last one; <see langword="true"/> ends the scan there. The caller knows
	/// that the scan is partial, because its own answer ended it.
	/// </param>
	/// <param name="deadline">The time all pages together may take; a page still being read then fails.</param>
	/// <param name="pageSize">Rows per page.</param>
	/// <returns>The matches of every row read, in page order.</returns>
	internal static List<T> Scan<T>(IDataServiceRowReader reader, IReadOnlyList<string> columns,
		Func<JsonObject, IEnumerable<T>> matchRow, string managerName = ProcessManagerName, int startOffset = 0,
		Func<bool> shouldStop = null, RequestDeadline deadline = null, int pageSize = PageSize) {
		ArgumentNullException.ThrowIfNull(reader);
		ArgumentNullException.ThrowIfNull(matchRow);
		List<string> selected = [.. columns];
		if (!selected.Contains(OrderColumn)) {
			selected.Insert(0, OrderColumn);
		}
		var filter = new Dictionary<string, string> { ["ManagerName"] = managerName };
		RowReadOptions options = deadline is null ? null : new RowReadOptions(Deadline: deadline);
		var matches = new List<T>();
		int offset = startOffset;
		int pageCount;
		do {
			IReadOnlyList<JsonObject> page = reader.Select("SysSchema", selected, filter, pageSize, offset, OrderColumn,
				options);
			foreach (JsonObject row in page) {
				matches.AddRange(matchRow(row));
			}
			pageCount = page.Count;
			offset += pageSize;
		} while (pageCount == pageSize && shouldStop?.Invoke() != true);
		return matches;
	}

	/// <summary>
	/// Every JSON object in the metadata that <paramref name="isMatch"/> accepts, breadth first, for a caller that treats
	/// unreadable metadata and metadata without a match alike; <see cref="TryFindNodes"/> tells them apart.
	/// </summary>
	/// <param name="metadata">The process metadata text.</param>
	/// <param name="isMatch">Whether a JSON object is one of the nodes sought.</param>
	/// <returns>
	/// The matching nodes; none when there are none and when the metadata cannot be read (not JSON, or a duplicate
	/// key). Both callers count either case as a process they cannot rule out.
	/// </returns>
	internal static IReadOnlyList<JsonObject> FindNodes(string metadata, Func<JsonObject, bool> isMatch) {
		TryFindNodes(metadata, isMatch, out IReadOnlyList<JsonObject> nodes);
		return nodes;
	}

	/// <summary>
	/// Every JSON object in the metadata that <paramref name="isMatch"/> accepts, breadth first. Metadata saved by
	/// the platform may start with a byte-order mark, which <c>JsonNode.Parse</c> rejects, so it is trimmed.
	/// Sites also hold schemas with a trailing comma or without the last brace; those are read too.
	/// </summary>
	/// <param name="metadata">The schema metadata text.</param>
	/// <param name="isMatch">Whether a JSON object is one of the nodes sought.</param>
	/// <param name="nodes">The matching nodes; empty when there are none and when the metadata cannot be read.</param>
	/// <returns>
	/// <see langword="false"/> when the metadata cannot be read (empty, not JSON, or a duplicate key), so nothing is known
	/// about it; <see langword="true"/> when all of it was read.
	/// </returns>
	internal static bool TryFindNodes(string metadata, Func<JsonObject, bool> isMatch,
		out IReadOnlyList<JsonObject> nodes) {
		ArgumentNullException.ThrowIfNull(isMatch);
		nodes = [];
		if (!TryParse(metadata, out JsonNode root)) {
			return false;
		}
		try {
			var found = new List<JsonObject>();
			var pending = new List<JsonNode> { root };
			for (int i = 0; i < pending.Count; i++) {
				if (pending[i] is JsonObject node && isMatch(node)) {
					found.Add(node);
				}
				pending.AddRange(Children(pending[i]));
			}
			nodes = found;
			return true;
		} catch (Exception e) when (e is ArgumentException or InvalidOperationException) {
			// A duplicate key surfaces only when an object is enumerated.
			return false;
		}
	}

	private static bool TryParse(string metadata, out JsonNode root) {
		string text = (metadata ?? string.Empty).TrimStart('\uFEFF').TrimEnd();
		if (TryParseText(text, out root)) {
			return true;
		}
		// Only the last brace may be missing: everything inside the one root property is then closed, so nothing was cut.
		return text.EndsWith('}') && TryParseText(text + "}", out root) && HasOnlyRootKey(root);
	}

	private static bool HasOnlyRootKey(JsonNode root) {
		try {
			return root is JsonObject { Count: 1 } document && document.ContainsKey(RootKey);
		} catch (ArgumentException) {
			// A duplicate key surfaces only when the object is asked for its properties.
			return false;
		}
	}

	private static bool TryParseText(string text, out JsonNode root) {
		root = null;
		try {
			root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true });
			return true;
		} catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) {
			return false;
		}
	}

	private static IEnumerable<JsonNode> Children(JsonNode node) => node switch {
		JsonObject obj => EnumerateValues(obj),
		JsonArray array => EnumerateItems(array),
		_ => []
	};

	private static IEnumerable<JsonNode> EnumerateValues(JsonObject obj) =>
		obj.Select(child => child.Value).Where(value => value is not null);

	private static IEnumerable<JsonNode> EnumerateItems(JsonArray array) => array.Where(item => item is not null);
}
