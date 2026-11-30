using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// Pulls the graph <c>describe-business-process</c> reports out of an MCP tool envelope.
/// </summary>
/// <remarks>
/// <para>
/// Shared by every process-designer fixture that reads a graph back, because the alternative failed: a
/// substring assertion over <c>JsonSerializer.Serialize(callResult)</c> cannot contain a raw quote. The
/// envelope escapes each one as <c>"</c> — which is why the neighbouring exit-code assertions in those
/// same fixtures search for <c>"exit-code":0</c> — so <c>Contain("\"isActiveVersion\": true")</c>
/// searches for a sequence that cannot occur and fails on a correct system. Three assertions were written
/// that way, and each was the entire proof of a load-bearing claim of the feature.
/// </para>
/// <para>
/// The graph is not a field of the envelope: describe writes it through <c>ILogger.WriteInfo</c>, so it
/// arrives as an escaped STRING inside one of the reported log messages. It is located by content rather
/// than by property path, so a rename inside the envelope shape cannot silently turn an assertion into a
/// scan of the wrong text — and parsed rather than substring-matched, because <c>DescribeProcessResult</c>
/// carries a <c>[JsonExtensionData]</c> bag that would let a server-sent key satisfy a naive
/// <c>Contain</c>.
/// </para>
/// </remarks>
internal static class DescribedProcessGraph {

	/// <summary>
	/// Returns the described graph, failing the calling test when the envelope carries none.
	/// </summary>
	/// <param name="callResult">The result of a describe-business-process tool call.</param>
	/// <returns>The graph as a parsed object.</returns>
	/// <remarks>
	/// ENG-108230: an explicit mode=full of a graph over the 18,000-byte inline reply answers with the summary, flagged
	/// <c>fullOverBudget</c>. Read fails on that reply with a pointer to <see cref="ReadWholeAsync"/>, so a fixture
	/// whose process grew past the line fails on the cause instead of on a missing member further down.
	/// </remarks>
	internal static JsonObject Read(CallToolResult callResult) {
		JsonObject graph = ReadAny(callResult);
		(graph["fullOverBudget"]?.GetValue<bool>() ?? false).Should().BeFalse(
			because: "mode=full of this process answered with the summary: its graph is over the inline reply, so read "
				+ "it with DescribedProcessGraph.ReadWholeAsync (mode=process plus element=<name>) instead");
		return graph;
	}

	/// <summary>
	/// Returns whatever describe-business-process reported - the graph, the summary or another view - failing the calling
	/// test only when the envelope carries none.
	/// </summary>
	/// <param name="callResult">The result of a describe-business-process tool call.</param>
	/// <returns>The reply as a parsed object.</returns>
	internal static JsonObject ReadAny(CallToolResult callResult) {
		string text = string.Concat(callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));
		JsonNode envelope = JsonNode.Parse(text);
		envelope.Should().NotBeNull(because: "the MCP tool must answer with a parsable envelope");
		JsonObject graph = EmbeddedStrings(envelope!)
			.Select(TryParseObject)
			.FirstOrDefault(candidate => candidate is not null && candidate.ContainsKey("schemaUId"));
		graph.Should().NotBeNull(
			because: $"describe-business-process must report a graph carrying schemaUId; the envelope was: {text}");
		return graph!;
	}

	/// <summary>
	/// Reads a process's WHOLE graph over the real MCP path, the way an agent does since ENG-108230: mode=full while the
	/// graph fits one inline reply, and otherwise mode=process plus element=&lt;name&gt; for every element the summary
	/// lists, joined into one graph (elements in summary order; flows from each element view's flowsIn and flowsOut,
	/// once each, plus the process view's unattachedFlows).
	/// </summary>
	internal static async Task<JsonObject> ReadWholeAsync(McpServerSession session, string environmentName,
		string processName, CancellationToken cancellationToken) {
		JsonObject full = ReadAny(await DescribeAsync(session, environmentName, processName,
			new Dictionary<string, object?> { ["mode"] = "full" }, cancellationToken));
		if (!(full["fullOverBudget"]?.GetValue<bool>() ?? false)) {
			return full;
		}
		(full["omitted"]?["elements"]?.GetValue<int>() ?? 0).Should().Be(0,
			because: "the summary must name every element for the graph to be read element by element");
		JsonObject graph = ReadAny(await DescribeAsync(session, environmentName, processName,
			new Dictionary<string, object?> { ["mode"] = "process" }, cancellationToken));
		JsonArray unattached = graph["unattachedFlows"] as JsonArray ?? [];
		foreach (string member in new[] { "mode", "checksum", "elementCount", "flowCount", "omitted", "unattachedFlows" }) {
			graph.Remove(member);
		}
		JsonArray elements = [];
		List<JsonNode> flows = [];
		HashSet<string> seen = new(System.StringComparer.Ordinal);
		void AddFlow(JsonNode? flow) {
			if (flow is not null && seen.Add(flow.ToJsonString())) {
				flows.Add(flow.DeepClone());
			}
		}
		foreach (JsonNode? entry in full["elements"]!.AsArray()) {
			string name = entry!["name"]!.GetValue<string>();
			JsonObject view = ReadAny(await DescribeAsync(session, environmentName, processName,
				new Dictionary<string, object?> { ["element"] = name }, cancellationToken));
			elements.Add(view["element"]!.DeepClone());
			foreach (JsonNode? flow in (view["flowsIn"] as JsonArray ?? []).Concat(view["flowsOut"] as JsonArray ?? [])) {
				AddFlow(flow);
			}
		}
		foreach (JsonNode? flow in unattached) {
			AddFlow(flow);
		}
		graph["elements"] = elements;
		graph["flows"] = new JsonArray([.. flows]);
		return graph;
	}

	private static async Task<CallToolResult> DescribeAsync(McpServerSession session, string environmentName,
		string processName, Dictionary<string, object?> view, CancellationToken cancellationToken) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["process-name"] = processName
		};
		foreach (KeyValuePair<string, object?> pair in view) {
			args[pair.Key] = pair.Value;
		}
		return await session.CallToolAsync(Clio.Command.McpServer.Tools.ProcessDesigner.DescribeProcessTool.ToolName,
			new Dictionary<string, object?> { ["args"] = args }, cancellationToken);
	}

	/// <summary>
	/// Returns the post-write digest line <c>{"summary":{...},"changes":{...}}</c> a successful process write
	/// reports (ENG-103023), failing the calling test when the envelope carries none.
	/// </summary>
	/// <param name="callResult">The result of a process-designer write tool call.</param>
	/// <returns>The digest as a parsed object.</returns>
	internal static JsonObject ReadWriteDigest(CallToolResult callResult) {
		string text = string.Concat(callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));
		JsonNode envelope = JsonNode.Parse(text);
		envelope.Should().NotBeNull(because: "the MCP tool must answer with a parsable envelope");
		JsonObject digest = EmbeddedStrings(envelope!)
			.Select(TryParseObject)
			.FirstOrDefault(candidate => candidate is not null && candidate["summary"] is JsonObject);
		digest.Should().NotBeNull(
			because: $"a successful process write must report its digest line; the envelope was: {text}");
		return digest!;
	}

	private static IEnumerable<string> EmbeddedStrings(JsonNode node) {
		switch (node) {
			case JsonObject jsonObject:
				foreach (KeyValuePair<string, JsonNode> property in jsonObject) {
					if (property.Value is null) { continue; }
					foreach (string nested in EmbeddedStrings(property.Value)) { yield return nested; }
				}
				break;
			case JsonArray jsonArray:
				foreach (JsonNode item in jsonArray) {
					if (item is null) { continue; }
					foreach (string nested in EmbeddedStrings(item)) { yield return nested; }
				}
				break;
			case JsonValue jsonValue when jsonValue.TryGetValue(out string value) && value is not null:
				yield return value;
				break;
		}
	}

	private static JsonObject TryParseObject(string candidate) {
		if (!candidate.TrimStart().StartsWith('{')) { return null; }
		try {
			return JsonNode.Parse(candidate) as JsonObject;
		} catch (JsonException) {
			// A log message that merely opens with a brace is not the graph; keep looking.
			return null;
		}
	}
}
