using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
	/// <param name="callResult">
	/// The result of a describe-business-process tool call: a reply that fits one inline reply, or the whole reply
	/// <see cref="DescribeAllPartsAsync"/> joined from its parts.
	/// </param>
	/// <returns>The graph as a parsed object.</returns>
	/// <remarks>
	/// ENG-108230: a reply over the 18,000-byte inline line arrives in parts - a <c>PART k/N</c> marker message, then
	/// a slice of the reply text. ONE part is not the graph, so Read fails on it with a pointer to
	/// <see cref="DescribeAllPartsAsync"/>: a fixture whose process grew past the line then fails on the cause, not
	/// on a JSON error or a missing member further down.
	/// </remarks>
	internal static JsonObject Read(CallToolResult callResult) {
		string text = string.Concat(callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));
		JsonNode envelope = JsonNode.Parse(text);
		envelope.Should().NotBeNull(because: "the MCP tool must answer with a parsable envelope");
		string marker = Messages(envelope!).Select(message => message["value"] is JsonValue value
				&& value.TryGetValue(out string line) ? line : null)
			.FirstOrDefault(line => line is not null && PartMarker.IsMatch(line));
		marker.Should().BeNull(
			because: "this is ONE part of a describe-business-process reply that is over the inline line, not the "
				+ "whole reply: call the tool through DescribedProcessGraph.DescribeAllPartsAsync, which reads every "
				+ "part and joins them");
		JsonObject graph = EmbeddedStrings(envelope!)
			.Select(TryParseObject)
			.FirstOrDefault(candidate => candidate is not null && candidate.ContainsKey("schemaUId"));
		graph.Should().NotBeNull(
			because: $"describe-business-process must report a graph carrying schemaUId; the envelope was: {text}");
		return graph!;
	}

	// The marker message of a paged describe reply, written right before its slice: "PART k/N of <selector>: the next
	// message is a slice of the reply (<total> chars in all, checksum <hex>) ...". The selector can hold spaces
	// (element="Read data 1").
	private static readonly Regex PartMarker = new(
		@"^PART (?<part>\d+)/(?<parts>\d+) of .+?: the next message is a slice of the reply \((?<chars>\d+) chars in all, checksum (?<checksum>[0-9a-f]+)\)",
		RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

	/// <summary>Every reply of one describe request, and those replies joined into one.</summary>
	/// <param name="Whole">
	/// The first reply with its marker message removed and its slice replaced by the slices of every part appended in
	/// order: the reply the request would have had with no inline line. The first reply itself when it was not paged.
	/// </param>
	/// <param name="Parts">The replies as they arrived, one per call, in order.</param>
	internal sealed record AllParts(CallToolResult Whole, IReadOnlyList<CallToolResult> Parts);

	/// <summary>
	/// Calls describe-business-process and, when the reply is paged, calls it again with <c>part=2..N</c> the way an
	/// agent does (ENG-108230), returning the whole reply. The ONE place the e2e suite reads a multi-part describe.
	/// </summary>
	/// <param name="session">The MCP session.</param>
	/// <param name="args">The tool's arguments (the content of <c>args</c>), without <c>part</c>.</param>
	/// <param name="cancellationToken">Cancels the calls.</param>
	/// <returns>The whole reply as one tool result; see <see cref="AllParts.Whole"/>.</returns>
	internal static async Task<CallToolResult> DescribeAllPartsAsync(McpServerSession session,
		IReadOnlyDictionary<string, object?> args, CancellationToken cancellationToken) =>
		(await ReadAllPartsAsync(session, args, cancellationToken)).Whole;

	/// <inheritdoc cref="DescribeAllPartsAsync"/>
	/// <returns>The whole reply and the replies it was joined from.</returns>
	internal static async Task<AllParts> ReadAllPartsAsync(McpServerSession session,
		IReadOnlyDictionary<string, object?> args, CancellationToken cancellationToken) =>
		await ReadAllPartsAsync(async part => {
			Dictionary<string, object?> callArgs = new(args);
			if (part is not null) {
				callArgs["part"] = part;
			}
			return await session.CallToolAsync(Clio.Command.McpServer.Tools.ProcessDesigner.DescribeProcessTool.ToolName,
				new Dictionary<string, object?> { ["args"] = callArgs }, cancellationToken);
		});

	/// <summary>
	/// The joining itself, over any source of replies: <paramref name="callAsync"/> returns the reply of the request
	/// without <c>part</c> (<see langword="null"/>) or of one part. Separate from the session so the reading of the
	/// marker format is tested without a stand.
	/// </summary>
	internal static async Task<AllParts> ReadAllPartsAsync(Func<int?, Task<CallToolResult>> callAsync) {
		CallToolResult first = await callAsync(null);
		if (!TryReadPart(first, out JsonNode envelope, out int markerIndex, out Match marker, out string slice)) {
			return new AllParts(first, [first]);
		}
		marker.Groups["part"].Value.Should().Be("1", because: "a describe without part returns the first part");
		int parts = int.Parse(marker.Groups["parts"].Value, System.Globalization.CultureInfo.InvariantCulture);
		List<CallToolResult> replies = [first];
		StringBuilder whole = new(slice);
		for (int part = 2; part <= parts; part++) {
			CallToolResult next = await callAsync(part);
			TryReadPart(next, out _, out _, out Match nextMarker, out string nextSlice).Should().BeTrue(
				because: $"part {part} of {parts} must arrive as a marker message followed by its slice; the reply was: "
					+ string.Concat(next.Content.OfType<TextContentBlock>().Select(block => block.Text)));
			nextMarker.Groups["part"].Value.Should().Be($"{part}", because: "the reply names the part that was asked for");
			nextMarker.Groups["parts"].Value.Should().Be($"{parts}", because: "the part count does not change between parts");
			nextMarker.Groups["checksum"].Value.Should().Be(marker.Groups["checksum"].Value,
				because: "a changed checksum means the reply changed between two parts - the process was edited - and "
					+ "the slices no longer belong to one reply");
			replies.Add(next);
			whole.Append(nextSlice);
		}
		whole.Length.Should().Be(int.Parse(marker.Groups["chars"].Value, System.Globalization.CultureInfo.InvariantCulture),
			because: "the marker states the length of the whole reply, and the slices appended in order are that reply");
		JsonArray messages = (JsonArray)envelope["execution-log-messages"]!;
		messages[markerIndex + 1]!["value"] = whole.ToString();
		messages.RemoveAt(markerIndex);
		CallToolResult joined = new() {
			// Written the way the server writes a result, so text assertions on the joined reply (an alias warning with
			// its apostrophes, a caption in Cyrillic) read it as they read any other reply.
			Content = [new TextContentBlock { Text = envelope.ToJsonString(Clio.BindingsModule.CreateMcpSerializerOptions()) }],
			IsError = first.IsError
		};
		return new AllParts(joined, replies);
	}

	// A paged reply: the marker message and, right after it, the slice. False for a reply that is not paged.
	private static bool TryReadPart(CallToolResult callResult, out JsonNode envelope, out int markerIndex,
		out Match marker, out string slice) {
		envelope = null;
		markerIndex = -1;
		marker = Match.Empty;
		slice = null;
		string text = string.Concat(callResult.Content.OfType<TextContentBlock>().Select(block => block.Text));
		try {
			envelope = JsonNode.Parse(text);
		} catch (JsonException) {
			return false;
		}
		List<JsonObject> messages = [.. Messages(envelope)];
		for (int index = 0; index < messages.Count - 1; index++) {
			if (messages[index]["value"] is JsonValue value && value.TryGetValue(out string line)
				&& PartMarker.Match(line) is { Success: true } match
				&& messages[index + 1]["value"] is JsonValue next && next.TryGetValue(out slice)) {
				markerIndex = index;
				marker = match;
				return true;
			}
		}
		return false;
	}

	private static IEnumerable<JsonObject> Messages(JsonNode envelope) =>
		envelope is JsonObject root && root["execution-log-messages"] is JsonArray messages
			? messages.OfType<JsonObject>()
			: [];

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
