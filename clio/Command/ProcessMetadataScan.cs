using System;
using System.Collections.Generic;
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
/// Shared by <c>WebServiceDesigner.FindUsages</c> (Call web service elements) and the Sub-agent callers scan (Call
/// Creatio.ai elements); only the matcher differs. The walk fails closed: metadata that cannot be parsed is reported
/// as <see langword="null"/>, so a matcher can count it as a possible reference instead of skipping it.
/// </remarks>
internal static class ProcessMetadataScan {

	/// <summary>Rows per page. One row's metadata is about 80 KB on a product stand, so a page is a few MB.</summary>
	internal const int PageSize = 50;

	/// <summary>The schema manager of business processes.</summary>
	internal const string ProcessManagerName = "ProcessSchemaManager";

	/// <summary>The column the metadata comes back in.</summary>
	internal const string MetaDataColumn = DataServiceRowReader.MetaDataColumn;

	private const string OrderColumn = "Id";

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
	/// <returns>The matches of every row, in page order.</returns>
	internal static List<T> Scan<T>(IDataServiceRowReader reader, IReadOnlyList<string> columns,
		Func<JsonObject, IEnumerable<T>> matchRow) {
		ArgumentNullException.ThrowIfNull(reader);
		ArgumentNullException.ThrowIfNull(matchRow);
		List<string> selected = [.. columns];
		if (!selected.Contains(OrderColumn)) {
			selected.Insert(0, OrderColumn);
		}
		var filter = new Dictionary<string, string> { ["ManagerName"] = ProcessManagerName };
		var matches = new List<T>();
		int offset = 0;
		int pageCount;
		do {
			IReadOnlyList<JsonObject> page = reader.Select("SysSchema", selected, filter, PageSize, offset, OrderColumn);
			foreach (JsonObject row in page) {
				matches.AddRange(matchRow(row));
			}
			pageCount = page.Count;
			offset += PageSize;
		} while (pageCount == PageSize);
		return matches;
	}

	/// <summary>
	/// Every JSON object in the metadata that <paramref name="isMatch"/> accepts, breadth first. Metadata saved by
	/// the platform may start with a byte-order mark, which <c>JsonNode.Parse</c> rejects, so it is trimmed.
	/// </summary>
	/// <param name="metadata">The process metadata text.</param>
	/// <param name="isMatch">Whether a JSON object is one of the nodes sought.</param>
	/// <returns>
	/// The matching nodes (possibly none), or <see langword="null"/> when the metadata cannot be read: not JSON, or a
	/// duplicate key.
	/// </returns>
	internal static IReadOnlyList<JsonObject> FindNodes(string metadata, Func<JsonObject, bool> isMatch) {
		ArgumentNullException.ThrowIfNull(isMatch);
		JsonNode root;
		try {
			root = JsonNode.Parse((metadata ?? string.Empty).TrimStart('﻿'));
		} catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) {
			return null;
		}
		try {
			var found = new List<JsonObject>();
			var nodes = new List<JsonNode> { root };
			for (int i = 0; i < nodes.Count; i++) {
				if (nodes[i] is JsonObject node && isMatch(node)) {
					found.Add(node);
				}
				nodes.AddRange(Children(nodes[i]));
			}
			return found;
		} catch (Exception e) when (e is ArgumentException or InvalidOperationException) {
			// A duplicate key surfaces only when an object is enumerated.
			return null;
		}
	}

	private static IEnumerable<JsonNode> Children(JsonNode node) => node switch {
		JsonObject obj => EnumerateValues(obj),
		JsonArray array => EnumerateItems(array),
		_ => []
	};

	private static IEnumerable<JsonNode> EnumerateValues(JsonObject obj) {
		foreach (KeyValuePair<string, JsonNode> child in obj) {
			if (child.Value is not null) {
				yield return child.Value;
			}
		}
	}

	private static IEnumerable<JsonNode> EnumerateItems(JsonArray array) {
		foreach (JsonNode item in array) {
			if (item is not null) {
				yield return item;
			}
		}
	}
}
