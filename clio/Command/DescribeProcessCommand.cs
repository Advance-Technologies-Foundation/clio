using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using ErrorOr;

namespace Clio.Command;

// NOTE: process reading is delegated to the server-side ProcessDesignService package (universal element
// typing incl. user-task schema names and parameter value sources). Requires the CrtProcessBuilder package
// on the target environment.

/// <summary>
/// Options for reading an existing Creatio process into a structured graph ("read &amp; explain").
/// Consumed by the MCP <c>describe-business-process</c> tool, which sets these properties directly.
/// </summary>
[RequiresPackage(BundledPackages.ProcessBuilderPackageName,
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public class DescribeProcessOptions : EnvironmentOptions {

	/// <summary>Process code (schema Name) as it appears in the process designer.</summary>
	public string ProcessName { get; set; }

	/// <summary>Process UId (GUID).</summary>
	public string ProcessUid { get; set; }

	/// <summary>Process caption (display name).</summary>
	public string ProcessCaption { get; set; }

	/// <summary>Culture used to resolve localized captions.</summary>
	public string Culture { get; set; } = "en-US";

	/// <summary>
	/// Reply shape: <c>summary</c>, <c>full</c>, <c>process</c>, <c>versions</c> or <c>element</c> (with <see cref="Element"/>).
	/// Empty returns the whole graph when it fits <see cref="ProcessDigest.AutoSummaryThresholdBytes"/> as a serialized
	/// MCP reply and <c>summary</c> when it does not (ENG-103023). An explicit <c>full</c> is always the whole graph:
	/// over the line it is served in parts (<see cref="Part"/>, ENG-108230).
	/// </summary>
	public string Mode { get; set; }

	/// <summary>
	/// Name of the one element to return in full; selects the <c>element</c> reply, with or without
	/// <c>mode=full</c> / <c>mode=element</c>.
	/// </summary>
	public string Element { get; set; }

	/// <summary>
	/// ENG-108230: the part of a reply that is over the inline line, from 1; empty is part 1. A reply that fits has
	/// one part.
	/// </summary>
	public int? Part { get; set; }

	/// <summary>
	/// Bytes of the tool reply that messages added beside the command's own take - the argument-alias warnings - so a
	/// paged reply is cut to fit the inline line together with them. Set by the MCP tool.
	/// </summary>
	internal int ReservedReplyBytes { get; set; }

	/// <summary>
	/// Whether the reply is scrubbed (<see cref="SensitiveErrorTextRedactor.Redact"/>) BEFORE it is paged: on a
	/// credential-passthrough request the MCP boundary scrubs every message on its own, which would otherwise change
	/// a slice after it was cut - its length, and a value lying across two parts. Set by the MCP tool.
	/// </summary>
	internal bool RedactReply { get; set; }
}

/// <summary>
/// Reads an existing process into a structured JSON graph (elements, flows, parameters) so an AI agent can
/// explain in plain language what the process does. The inverse of process generation. Delegates the read to
/// the server-side <c>ProcessDesignService</c> package, which types elements from the real object model
/// (including the specific user-task schema name and parameter value sources).
/// </summary>
public class DescribeProcessCommand(IProcessDescriber describer, ILogger logger)
	: Command<DescribeProcessOptions> {

	/// <summary>
	/// The options this command's JSON output is written with — <c>internal</c> so tests can assert against the
	/// REAL object rather than a copy.
	/// <para>Not a formality: two tests claimed to re-serialize "with the SAME options DescribeProcessCommand
	/// uses" via a hand copy, and deleting <c>DefaultIgnoreCondition</c> here left the whole unit suite green
	/// while every plain flow began shipping <c>"condition": null</c> to the caller — which is precisely what
	/// those tests exist to prevent. A copy of a value cannot pin the value.</para>
	/// <para>COMPACT and with the relaxed encoder on purpose (ENG-99970). The description travels to an agent
	/// as a STRING inside the command result, so it is JSON encoded a second time: indentation, line breaks
	/// and every escaped character are paid twice. Indented, the graph of a ten-element process reached
	/// 53-62 thousand characters of result text - over Claude Code's inline limit, so every describe of the
	/// measured process builds was spilled to a file and grepped back, 14-26 Grep calls per run. Compact
	/// JSON is the same value, and this command has no CLI verb whose human reader it would inconvenience.
	/// The MCP result encoder keeps a non-ASCII caption as its characters instead of a <c>\uXXXX</c> sequence
	/// whose backslash the outer encoding then doubles, and still escapes invisible Format characters.</para>
	/// </summary>
	internal static readonly JsonSerializerOptions OutputOptions = new() {
		WriteIndented = false,
		Encoder = Clio.Command.McpServer.McpResultJsonEncoder.Instance,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	/// <summary>
	/// Reads the identified process and writes its structured description as JSON.
	/// </summary>
	/// <param name="options">Command options identifying the process and environment.</param>
	/// <returns><c>0</c> on success; otherwise <c>1</c>.</returns>
	public override int Execute(DescribeProcessOptions options) {
		int identityCount = 0;
		if (!string.IsNullOrWhiteSpace(options.ProcessName)) { identityCount++; }
		if (!string.IsNullOrWhiteSpace(options.ProcessUid)) { identityCount++; }
		if (!string.IsNullOrWhiteSpace(options.ProcessCaption)) { identityCount++; }
		if (identityCount != 1) {
			logger.WriteError("Error: provide exactly one of --process-name, --process-uid, or --process-caption.");
			return 1;
		}
		string modeRefusal = ValidateMode(options.Mode, options.Element) ?? ValidatePart(options.Part);
		if (modeRefusal is not null) {
			logger.WriteError($"Error: {modeRefusal}");
			return 1;
		}

		ErrorOr<DescribeProcessResult> description = describer.Describe(
			new ProcessIdentity(options.ProcessName, options.ProcessUid, options.ProcessCaption), options.Culture);
		if (description.IsError) {
			logger.WriteError($"Error: {description.FirstError.Description}.");
			return 1;
		}

		DescribeProcessResult process = OmitDecodedFilterPayloads(description.Value);
		DescribeReply reply = BuildPagedReply(process, options.Mode, options.Element, options.Part,
			CallSpelling(options), out string refusal, options.ReservedReplyBytes, options.RedactReply);
		if (reply is null) {
			logger.WriteError($"Error: {refusal}");
			return 1;
		}
		// The marker travels as its own message, right before the slice, so the slice stays the exact reply text.
		if (reply.Marker is not null) {
			logger.WriteInfo(reply.Marker);
		}
		logger.WriteInfo(reply.Body);
		return 0;
	}

	/// <summary>
	/// One describe reply as it is written (ENG-108230): the whole reply when it fits the inline line, otherwise one
	/// part of it with the marker that says which.
	/// </summary>
	/// <param name="Marker">
	/// The message written right before the slice of a paged reply (<see cref="PartMarkerPrefix"/>): part k/N, the
	/// size and checksum of the whole reply and the exact next call. <c>null</c> when the reply is whole.
	/// </param>
	/// <param name="Body">The whole reply, or the slice of it this part carries.</param>
	/// <param name="Part">The part returned, from 1.</param>
	/// <param name="Parts">How many parts the reply has; 1 when it is whole.</param>
	internal sealed record DescribeReply(string Marker, string Body, int Part, int Parts);

	/// <summary>
	/// What the spelled next call ends with when the call named no environment: the connection arguments (URI,
	/// credentials) are not written into the marker, and without them the call as spelled cannot run.
	/// </summary>
	internal const string SameConnectionNote = ", with the same connection arguments as this call";

	/// <summary>What every part marker starts with, followed by <c>k/N</c>.</summary>
	internal const string PartMarkerPrefix = "PART ";

	/// <summary>
	/// The call that returned a reply, as the marker spells the next one: the tool, the environment and the one
	/// identity that was given. A value with whitespace is quoted. With no environment name the marker adds
	/// <see cref="SameConnectionNote"/>.
	/// </summary>
	internal static string CallSpelling(DescribeProcessOptions options) {
		List<string> call = [McpServer.Tools.ProcessDesigner.DescribeProcessTool.ToolName];
		void Add(string name, string value) {
			if (!string.IsNullOrWhiteSpace(value)) {
				call.Add($"{name}={Spelled(value)}");
			}
		}
		Add("environment-name", options.Environment);
		Add("process-name", options.ProcessName);
		Add("process-uid", options.ProcessUid);
		Add("process-caption", options.ProcessCaption);
		if (!string.Equals(options.Culture, "en-US", StringComparison.OrdinalIgnoreCase)) {
			Add("culture", options.Culture);
		}
		return string.Join(" ", call);
	}

	private static string Spelled(string value) {
		string trimmed = value.Trim();
		return trimmed.Any(character => char.IsWhiteSpace(character) || character == '"')
			? $"\"{trimmed.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""
			: trimmed;
	}

	private static string ValidatePart(int? part) =>
		part is < 1 ? $"part {part} is out of range: parts are numbered from 1." : null;

	/// <summary>The reply modes the <c>mode</c> argument accepts.</summary>
	internal static readonly string[] Modes = [
		ProcessDigest.SummaryMode, ProcessDigest.FullMode, ProcessDigest.VersionsMode, ProcessDigest.ElementMode,
		ProcessDigest.ProcessMode
	];

	/// <summary>
	/// Validates the mode/element pair before anything is read, so a malformed request costs no round trip.
	/// </summary>
	/// <returns>The refusal, or <c>null</c> when the pair is usable.</returns>
	internal static string ValidateMode(string mode, string element) {
		string normalized = mode?.Trim();
		bool hasElement = !string.IsNullOrWhiteSpace(element);
		if (!string.IsNullOrEmpty(normalized)
			&& !Modes.Contains(normalized, StringComparer.OrdinalIgnoreCase)) {
			return $"mode '{normalized}' is not supported; use one of {string.Join(", ", Modes)}.";
		}
		if (string.Equals(normalized, ProcessDigest.ElementMode, StringComparison.OrdinalIgnoreCase) && !hasElement) {
			return "mode 'element' needs element=<name>.";
		}
		// element=<name> with mode=full is the element in full (ENG-108230): agents send the pair, and refusing it cost
		// four wasted calls in a measured run.
		if (hasElement && !string.IsNullOrEmpty(normalized)
			&& !string.Equals(normalized, ProcessDigest.ElementMode, StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(normalized, ProcessDigest.FullMode, StringComparison.OrdinalIgnoreCase)) {
			return $"element=<name> selects the element reply; it cannot be combined with mode '{normalized}'.";
		}
		return null;
	}

	/// <summary>
	/// Builds the WHOLE reply text for the requested mode (ENG-103023), before it is paged. An explicit <c>full</c> is
	/// the whole graph with no envelope, whatever its size, as before modes existed - plus the members added since
	/// (<c>versions[].modifiedOn</c>), an additive change; a default that picks full says so in a leading <c>mode</c>
	/// member; every other reply is a <see cref="ProcessDigest"/> view that names its mode and how to get more.
	/// </summary>
	/// <remarks>
	/// What is written is <see cref="BuildPagedReply"/>: this text when it fits the inline line, one part of it
	/// otherwise. Only the DEFAULT changes shape with size - over the line it is the summary.
	/// </remarks>
	/// <param name="process">The described process, raw filters already folded.</param>
	/// <param name="mode">The requested mode, or empty for the size-based default.</param>
	/// <param name="element">The element to return in full, or empty.</param>
	/// <param name="refusal">Why no reply could be built.</param>
	/// <returns>The reply text, or <c>null</c> with <paramref name="refusal"/> set.</returns>
	internal static string BuildReply(DescribeProcessResult process, string mode, string element,
		out string refusal) =>
		BuildReply(process, mode, element,
			new ReplyContext(McpServer.Tools.ProcessDesigner.DescribeProcessTool.ToolName, 0, false), out refusal, out _);

	/// <summary>What shapes a reply besides the request: how the call is spelled, and what the MCP boundary adds.</summary>
	/// <param name="Call">The call so far, as <see cref="CallSpelling"/> writes it.</param>
	/// <param name="ReservedBytes">See <see cref="DescribeProcessOptions.ReservedReplyBytes"/>.</param>
	/// <param name="Redact">See <see cref="DescribeProcessOptions.RedactReply"/>.</param>
	private sealed record ReplyContext(string Call, int ReservedBytes, bool Redact) {

		/// <summary>The reply text as it will be written: scrubbed first when the boundary would scrub it anyway.</summary>
		internal string Written(string text) => Redact ? SensitiveErrorTextRedactor.Redact(text) : text;
	}

	private static string BuildReply(DescribeProcessResult process, string mode, string element, ReplyContext context,
		out string refusal, out string selector) {
		string call = context.Call;
		selector = null;
		refusal = ValidateMode(mode, element);
		if (refusal is not null) {
			return null;
		}
		if (!string.IsNullOrWhiteSpace(element)) {
			JsonObject view = ProcessDigest.BuildElement(process, element, ProcessDigest.Checksum(process));
			if (view.Count == 0) {
				refusal = ElementNotFound(process, element);
				return null;
			}
			selector = $"element={Spelled(element)}";
			return context.Written(ProcessDigest.Write(view));
		}
		string normalized = mode?.Trim().ToLowerInvariant();
		selector = $"mode={normalized}";
		if (normalized == ProcessDigest.VersionsMode) {
			return context.Written(
				ProcessDigest.Write(ProcessDigest.BuildVersions(process, ProcessDigest.Checksum(process))));
		}
		if (normalized == ProcessDigest.ProcessMode) {
			return context.Written(
				ProcessDigest.Write(ProcessDigest.BuildProcess(process, ProcessDigest.Checksum(process))));
		}
		string full = context.Written(JsonSerializer.Serialize(process, OutputOptions));
		if (normalized == ProcessDigest.FullMode) {
			return full;
		}
		if (normalized != ProcessDigest.SummaryMode) {
			// Spliced rather than re-serialized so the default full reply stays the explicit one plus one member.
			string labelled = full.Length > 2 ? "{\"mode\":\"full\"," + full[1..] : full;
			// Measured as the tool reply the agent reads, in bytes, not as graph characters: the graph is an escaped
			// string in that reply, so each of its quotes costs two bytes.
			// The same room is kept as when the reply is paged, so a default reply never needs a second part.
			if (ProcessReplyPager.FitsUnmarked(labelled, context.ReservedBytes)) {
				selector = $"mode={ProcessDigest.FullMode}";
				return labelled;
			}
		}
		selector = $"mode={ProcessDigest.SummaryMode}";
		// The checksum is computed only for the replies that carry it: a full reply would serialize the largest
		// graphs a second time for a value it then discards.
		string fullSelector = $"mode={ProcessDigest.FullMode}";
		string fullChecksum = ReplyChecksum(full);
		int fullParts = ProcessReplyPager.Paginate(full,
			(part, parts) => PartMarker(call, fullSelector, part, parts, full.Length, fullChecksum),
			context.ReservedBytes).Count;
		return context.Written(ProcessDigest.Write(
			ProcessDigest.BuildSummaryReply(process, ProcessDigest.Checksum(process), full.Length, fullParts)));
	}

	/// <summary>
	/// The checksum a part marker carries: 12 hex characters of SHA-256 over the EXACT reply text the parts are cut
	/// from. Not <see cref="ProcessDigest.Checksum"/>, which leaves out layout, captions and identities on purpose: an
	/// element moved between two part calls keeps that checksum while it shifts every cut, and the slices of two
	/// different texts would then be appended as one.
	/// </summary>
	internal static string ReplyChecksum(string reply) =>
		Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(reply)), 0, 6)
			.ToLowerInvariant();

	/// <summary>
	/// Builds the reply as it is written (ENG-108230): <see cref="BuildReply(DescribeProcessResult, string, string, out string)"/>
	/// when it fits <see cref="ProcessDigest.AutoSummaryThresholdBytes"/> as the tool reply, otherwise part
	/// <paramref name="part"/> of it - a consecutive slice of that exact text (<see cref="ProcessReplyPager"/>) behind a
	/// marker. Every mode goes through here, so no describe reply is over the line.
	/// </summary>
	/// <remarks>
	/// Copilot CLI asks for mode=full and writes a reply over ~20 KB to a file that the agent pages back one model
	/// request per 2-4 KB slice (25 KB measured on a CAADT release build). The first design of this ticket answered an
	/// explicit full over the line with the summary instead; that broke every reader that asks for full because it needs
	/// the graph (five stand e2e tests), and reading the graph element by element cost one call per element. Parts keep
	/// "full means the whole graph" and cost one call per ~17 KB.
	/// </remarks>
	/// <param name="process">The described process, raw filters already folded.</param>
	/// <param name="mode">The requested mode, or empty for the size-based default.</param>
	/// <param name="element">The element to return in full, or empty.</param>
	/// <param name="part">The part to return, from 1; <c>null</c> is part 1.</param>
	/// <param name="call">The call so far, as <see cref="CallSpelling"/> writes it; the marker completes it.</param>
	/// <param name="refusal">Why no reply could be built.</param>
	/// <param name="reservedBytes">See <see cref="DescribeProcessOptions.ReservedReplyBytes"/>.</param>
	/// <param name="redact">See <see cref="DescribeProcessOptions.RedactReply"/>.</param>
	/// <returns>The reply, or <c>null</c> with <paramref name="refusal"/> set.</returns>
	internal static DescribeReply BuildPagedReply(DescribeProcessResult process, string mode, string element,
		int? part, string call, out string refusal, int reservedBytes = 0, bool redact = false) {
		refusal = ValidatePart(part);
		if (refusal is not null) {
			return null;
		}
		string whole = BuildReply(process, mode, element, new ReplyContext(call, reservedBytes, redact), out refusal,
			out string selector);
		if (whole is null) {
			return null;
		}
		// The checksum goes into the marker only: a reply that fits is not hashed for it.
		string checksum = ProcessReplyPager.FitsUnmarked(whole, reservedBytes) ? null : ReplyChecksum(whole);
		IReadOnlyList<string> slices = ProcessReplyPager.Paginate(whole,
			(number, count) => PartMarker(call, selector, number, count, whole.Length, checksum), reservedBytes);
		int wanted = part ?? 1;
		if (wanted > slices.Count) {
			refusal = slices.Count == 1
				? $"part {wanted} is out of range: this reply ({selector}) fits one reply, so it has no further parts."
				: $"part {wanted} is out of range: this reply ({selector}) has {slices.Count} parts; pass part from 1 "
					+ $"to {slices.Count}.";
			if (selector == $"mode={ProcessDigest.SummaryMode}") {
				refusal += " part pages the reply of the mode it is sent with: the whole graph is mode=full part=<n>.";
			}
			return null;
		}
		return slices.Count == 1
			? new DescribeReply(null, whole, 1, 1)
			: new DescribeReply(PartMarker(call, selector, wanted, slices.Count, whole.Length, checksum),
				slices[wanted - 1], wanted, slices.Count);
	}

	/// <summary>
	/// The marker of one part: which part of how many, the size and <see cref="ReplyChecksum"/> of the whole reply it
	/// was cut from, and either the exact next call or that this part is the last.
	/// </summary>
	internal static string PartMarker(string call, string selector, int part, int parts, int totalChars,
		string checksum) {
		string head = $"{PartMarkerPrefix}{part}/{parts} of {selector}: the next message is a slice of the reply "
			+ $"({totalChars} chars in all, checksum {checksum}), not the whole of it and not JSON alone. Append "
			+ $"the slices of parts 1..{parts} in order, then parse.";
		string restart = "A different checksum in a later part means the reply changed: start again from part=1.";
		// A call that named no environment reached the stand by the connection arguments of the request itself (a
		// URI and credentials). They are never repeated here, so the spelled call says where they come from.
		string connection = call.StartsWith($"{McpServer.Tools.ProcessDesigner.DescribeProcessTool.ToolName} environment-name=",
			StringComparison.Ordinal) ? string.Empty : SameConnectionNote;
		return part < parts
			? $"{head} Next call: {call} {selector} part={part + 1}{connection}. {restart}"
			: $"{head} This is the last part. {restart}";
	}

	private static string ElementNotFound(DescribeProcessResult process, string element) {
		List<string> names = (process.Elements ?? []).Select(candidate => candidate?.Name)
			.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
		string listed = string.Join(", ", names.Take(ProcessDigest.MaxListedElementNames));
		string more = names.Count > ProcessDigest.MaxListedElementNames
			? $" and {names.Count - ProcessDigest.MaxListedElementNames} more (mode=summary lists them unless it "
				+ "reports omitted elements; mode=full always does)"
			: string.Empty;
		return $"process '{process.Name}' has no element named '{element.Trim()}'. Elements: {listed}{more}.";
	}

	/// <summary>
	/// The note written in place of a raw filter value that <see cref="DescribedElement.Filter"/> reports decoded.
	/// </summary>
	internal const string DecodedFilterNote = "decoded into the element's filter";

	// The data-element parameter whose stored value is the raw platform filter the server decodes into Filter. A
	// signal start's EntityFilters is a design-mode property, not a parameter, so it never reaches this list.
	private const string DataSourceFiltersParameterName = "DataSourceFilters";

	/// <summary>
	/// Leaves out the raw platform filter of every element whose decoded <see cref="DescribedElement.Filter"/> the
	/// server judged COMPLETE (<see cref="DescribedElement.FilterDecodedCompletely"/>), and says so on the parameter
	/// (ENG-99970).
	/// </summary>
	/// <remarks>
	/// The raw value is the platform's serialized FilterGroup, a JSON string nested inside another: about 1 900
	/// characters for one Read data element, 16-27% of a measured describe result, and - when the decode is
	/// complete - a duplicate of the ~300-character <c>filter</c> beside it. No measured agent read it.
	/// <para>A non-null <c>Filter</c> is NOT enough: the server's reader is best-effort and returns a filter while
	/// reading an Exists or Between leaf as <c>equal</c>, keeping one value of a multi-item In that is not all lookup
	/// records (from CrtProcessBuilder 1.6.6.162 a list of lookup records reads back whole, as <c>values</c>, to a
	/// describe that asks for it, as this clio's does), or reading a
	/// disabled condition as active - and the raw value is then the only full record, which an agent resending
	/// <c>filter</c> to <c>setFilter</c> would otherwise overwrite without knowing. So the value is left out only on
	/// the server's <c>true</c>; <c>false</c>, and the absent flag of an older <c>CrtProcessBuilder</c>, keep it, as
	/// does a null <c>Filter</c> (a legacy filter describe cannot decode at all). Changed on the result being
	/// written, which this command owns; the describer returns a fresh model per call and clio's own read-backs
	/// (create, modify, <c>AccessRightsBlockExpectation</c>) run their own describe, so none of them sees it.</para>
	/// </remarks>
	internal static DescribeProcessResult OmitDecodedFilterPayloads(DescribeProcessResult result) {
		IEnumerable<DescribedParameter> rawFilters = (result?.Elements ?? [])
			.Where(element => element?.Filter is not null && element.FilterDecodedCompletely == true
				&& element.Parameters is not null)
			.SelectMany(element => element.Parameters)
			.Where(parameter => parameter is not null
				&& !string.IsNullOrEmpty(parameter.Value)
				&& string.Equals(parameter.Name, DataSourceFiltersParameterName, StringComparison.OrdinalIgnoreCase));
		foreach (DescribedParameter parameter in rawFilters) {
			parameter.Value = null;
			parameter.ValueOmitted = DecodedFilterNote;
		}
		return result;
	}
}
