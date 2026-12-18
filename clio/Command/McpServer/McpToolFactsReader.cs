using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Clio.Command.McpServer;

/// <summary>
/// Reads the reviewed tool facts, keyed by tool name. A tool that declares its facts in code
/// (<see cref="McpToolDeclarationAttribute"/>, next to its method) is the SOURCE; the shipped catalog
/// <c>Command/McpServer/Data/mcp-tool-facts.json</c> (an embedded resource) is the migration shim for the
/// tools that have not moved to the attribute yet.
/// </summary>
/// <remarks>
/// The catalog uses the published shape (<see cref="McpToolFacts.ToJson"/>), so the file is also what a host
/// receives. A field it leaves out, or a value it does not know, reads back as <c>Unspecified</c>; the coverage test
/// fails on that rather than this reader guessing.
/// </remarks>
public static class McpToolFactsReader {

	/// <summary>The name of the embedded catalog.</summary>
	internal const string ResourceName = "Clio.Command.McpServer.Data.mcp-tool-facts.json";

	private static readonly Lazy<IReadOnlyDictionary<string, McpToolFacts>> EmbeddedCatalog = new(LoadEmbeddedCatalog);

	// The effective facts: a migrated tool's attribute IS its source of truth (ADR mcp-contract-single-source D1);
	// the catalog answers only for tools that have not migrated yet. Resolved lazily over the served tool methods.
	private static readonly Lazy<IReadOnlyDictionary<string, McpToolFacts>> Effective =
		new(() => Merge(McpToolDeclarationScanner.Scan(), EmbeddedCatalog.Value));

	/// <summary>
	/// The facts of every tool, by tool name (case-insensitive): the tool's own declaration attribute where it has
	/// one, its catalog entry otherwise. This is the view every reader and every rule over the facts uses.
	/// </summary>
	public static IReadOnlyDictionary<string, McpToolFacts> Declared => Effective.Value;

	/// <summary>
	/// The raw catalog entries only — the migration shim, for the check that a migrated tool keeps no stale
	/// catalog copy. Every other reader uses <see cref="Declared"/> or <see cref="TryGet"/>.
	/// </summary>
	internal static IReadOnlyDictionary<string, McpToolFacts> Catalog => EmbeddedCatalog.Value;

	/// <summary>
	/// Looks up the facts of <paramref name="toolName"/>: the tool's own declaration attribute first, the
	/// catalog second.
	/// </summary>
	/// <param name="toolName">The canonical tool name.</param>
	/// <param name="facts">The facts, when the tool declares them or the catalog holds an entry.</param>
	/// <returns><see langword="true"/> when a declaration or a catalog entry exists for the tool.</returns>
	public static bool TryGet(string toolName, out McpToolFacts facts) {
		facts = null;
		return !string.IsNullOrWhiteSpace(toolName) && Effective.Value.TryGetValue(toolName.Trim(), out facts);
	}

	/// <summary>
	/// Lays <paramref name="declarations"/> over <paramref name="catalog"/>: a tool that declares its facts in code
	/// answers from its declaration even when the catalog still holds an entry for it.
	/// </summary>
	/// <param name="declarations">The declared facts by tool name.</param>
	/// <param name="catalog">The catalog facts by tool name.</param>
	/// <returns>The effective facts by tool name (case-insensitive).</returns>
	internal static IReadOnlyDictionary<string, McpToolFacts> Merge(
		IReadOnlyDictionary<string, McpToolFacts> declarations, IReadOnlyDictionary<string, McpToolFacts> catalog) {
		ArgumentNullException.ThrowIfNull(declarations);
		ArgumentNullException.ThrowIfNull(catalog);
		Dictionary<string, McpToolFacts> merged = new(catalog, StringComparer.OrdinalIgnoreCase);
		foreach ((string name, McpToolFacts facts) in declarations) {
			merged[name] = facts;
		}
		return merged;
	}

	/// <summary>
	/// Parses a catalog: an object whose properties are tool names and whose values have the published shape. An
	/// argument entry's fields other than <c>effect</c> may be left out and take the tool's value. <c>host-paths</c>
	/// and <c>not-host-paths</c> may be left out and read back empty.
	/// </summary>
	/// <param name="json">The catalog text.</param>
	/// <returns>The facts by tool name (case-insensitive), argument entries ordered by argument and value.</returns>
	internal static IReadOnlyDictionary<string, McpToolFacts> Parse(string json) {
		using JsonDocument document = JsonDocument.Parse(json);
		Dictionary<string, McpToolFacts> map = new(StringComparer.OrdinalIgnoreCase);
		foreach (JsonProperty tool in document.RootElement.EnumerateObject()) {
			JsonElement value = tool.Value;
			McpToolEffect effect = ReadEffect(value);
			McpToolEnvironmentImpact impact = ReadImpact(value);
			McpToolScope scope = ReadScope(value);
			McpToolConnections connections = ReadConnections(value);
			List<McpToolArgumentFacts> byArgument = [];
			if (value.TryGetProperty("by-argument", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array) {
				foreach (JsonElement entry in entries.EnumerateArray()) {
					McpToolEnvironmentImpact entryImpact = ReadImpact(entry);
					McpToolScope entryScope = ReadScope(entry);
					McpToolConnections entryConnections = ReadConnections(entry);
					byArgument.Add(new McpToolArgumentFacts(
						ReadString(entry, "argument"),
						ReadString(entry, "value"),
						entry.TryGetProperty("when-absent", out JsonElement absent) && absent.ValueKind == JsonValueKind.True,
						ReadEffect(entry),
						entryImpact == McpToolEnvironmentImpact.Unspecified ? impact : entryImpact,
						entryScope == McpToolScope.Unspecified ? scope : entryScope,
						entryConnections == McpToolConnections.Unspecified ? connections : entryConnections));
				}
			}
			map[tool.Name] = new McpToolFacts(effect, impact, scope, connections, [.. byArgument
				.OrderBy(entry => entry.Argument, StringComparer.Ordinal)
				.ThenBy(entry => entry.Value, StringComparer.Ordinal)],
				[.. ReadEntries(value, "host-paths")
					.Select(entry => new McpToolHostPath(
						ReadString(entry, "argument"),
						ReadKind(entry),
						ReadAccess(entry),
						entry.TryGetProperty("list", out JsonElement list) && list.ValueKind == JsonValueKind.True,
						ReadString(entry, "or")))
					.OrderBy(path => path.Argument, StringComparer.Ordinal)],
				[.. ReadEntries(value, "not-host-paths")
					.Select(entry => new McpToolNotHostPath(ReadString(entry, "argument"), ReadString(entry, "why")))
					.OrderBy(path => path.Argument, StringComparer.Ordinal)]);
		}
		return map;
	}

	private static IReadOnlyDictionary<string, McpToolFacts> LoadEmbeddedCatalog() {
		using Stream stream = typeof(McpToolFactsReader).Assembly.GetManifestResourceStream(ResourceName)
			?? throw new InvalidOperationException($"The tool facts catalog '{ResourceName}' is not embedded in clio.");
		using StreamReader reader = new(stream);
		return Parse(reader.ReadToEnd());
	}

	private static IEnumerable<JsonElement> ReadEntries(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement entries) && entries.ValueKind == JsonValueKind.Array
			? entries.EnumerateArray()
			: [];

	private static McpHostPathKind ReadKind(JsonElement element) => ReadString(element, "kind") switch {
		"file" => McpHostPathKind.File,
		"folder" => McpHostPathKind.Folder,
		"file-or-folder" => McpHostPathKind.FileOrFolder,
		_ => McpHostPathKind.Unspecified
	};

	private static McpHostPathAccess ReadAccess(JsonElement element) => ReadString(element, "access") switch {
		"read" => McpHostPathAccess.Read,
		"write" => McpHostPathAccess.Write,
		"read-write" => McpHostPathAccess.ReadWrite,
		_ => McpHostPathAccess.Unspecified
	};

	private static string ReadString(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static McpToolEffect ReadEffect(JsonElement element) => ReadString(element, "effect") switch {
		"read" => McpToolEffect.Read,
		"change" => McpToolEffect.Change,
		"destroy" => McpToolEffect.Destroy,
		_ => McpToolEffect.Unspecified
	};

	private static McpToolEnvironmentImpact ReadImpact(JsonElement element) =>
		!element.TryGetProperty("rebuilds-environment", out JsonElement value) ? McpToolEnvironmentImpact.Unspecified
		: value.ValueKind switch {
			JsonValueKind.True => McpToolEnvironmentImpact.Rebuild,
			JsonValueKind.False => McpToolEnvironmentImpact.None,
			_ => McpToolEnvironmentImpact.Unspecified
		};

	private static McpToolScope ReadScope(JsonElement element) => ReadString(element, "scope") switch {
		"local" => McpToolScope.Local,
		"environment" => McpToolScope.Environment,
		"machine" => McpToolScope.Machine,
		_ => McpToolScope.Unspecified
	};

	private static McpToolConnections ReadConnections(JsonElement element) => ReadString(element, "connections") switch {
		"none" => McpToolConnections.None,
		"read" => McpToolConnections.Read,
		"change" => McpToolConnections.Change,
		_ => McpToolConnections.Unspecified
	};
}
