using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clio.Command.McpServer.Tools.ProcessDesigner;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// ENG-100154: the SHORT form of a named <c>get-tool-contract</c> lookup, and the default rule that fits a
/// named lookup's reply inside one inline tool result.
/// </summary>
/// <remarks>
/// <para>
/// A named lookup used to return every requested contract in full. The process-designer contracts are
/// 31-35 KB each - almost all of it one description - and a single call asking for seven tools answered
/// with well over 100 KB. Agent CLIs do not show a tool result that large inline: they spill it to a file,
/// and the agent then spends several shell turns grepping it back in pieces (measured 3-9 per process run
/// in the CAADT gate, against 0-2 for other teams). One logical read became a dump and a scavenger hunt.
/// </para>
/// <para>
/// The default is therefore FIT, not "always short": the reply is returned in full whenever it fits the
/// budget, and only when it does not are the LARGEST contracts replaced by their short form, one at a
/// time, until it does. A small contract - which is most of them, and where examples earn their place -
/// is never touched.
/// </para>
/// <para>
/// What the short form keeps: the description's lead (the purpose, and for a destructive tool the call-time
/// warning that follows the purpose); every sentence carrying a safety marker, wherever it stands
/// (<see cref="SafetyDuty"/> - a confirmation duty, an ask/tell/warn-the-user rule, a prohibition, an
/// irreversibility warning), and every field description carrying one whole (<see cref="FieldDuty"/>); the
/// input schema with its required list and validators; the error codes, preconditions,
/// aliases, defaults, flows, deprecations and anti-patterns. What it leaves out: the rest of the description
/// (for the process tools, mostly the per-element reference that the process guides own), the examples, and
/// each field description past its first sentence unless that field carries a marker - a cut object or array
/// input field gets one short example of its value back in their place (<see cref="TrimInputFields"/>). A rule worded with no
/// marker ("do NOT run compile-creatio") is left out too - the markers are what fits the budget, see
/// <see cref="ClauseStart"/> - and the note says "safety-marked sentences", not "all rules". It says so in
/// the description, with how to get the rest (<c>detail="full"</c>, page by page with <c>part</c> for a contract too
/// large for one reply - ENG-108230). It does NOT keep everything a caller
/// could want at call time - nested-shape reference text is the price of fitting - which is why the full
/// form stays one argument away.
/// </para>
/// </remarks>
internal static class ToolContractShortForm {

	/// <summary>
	/// The <c>detail</c> value that returns every named contract in full while the reply fits the inline budget, and
	/// with <c>part</c> one page of a contract too large for one reply (ENG-108230).
	/// </summary>
	internal const string FullDetail = "full";

	/// <summary>The <c>detail</c> value that returns every named contract in its short form.</summary>
	internal const string ShortDetail = "short";

	/// <summary>
	/// The argument lists of the two process write tools. Each name must be a wire name of the tool's args
	/// record and every required one must be listed: the drift test compares them.
	/// </summary>
	internal static readonly IReadOnlyList<string> CreateArgsShape = ["environment-name", "descriptor", "package-name?"];

	/// <inheritdoc cref="CreateArgsShape"/>
	internal static readonly IReadOnlyList<string> ModifyArgsShape =
		["environment-name", "process-name | process-uid", "operations"];

	/// <summary>
	/// The <c>create-business-process</c> descriptor fields. Outside parentheses an entry holds wire names only,
	/// and the entries hold every member of the bundled CrtProcessBuilder's build request: the drift test
	/// compares the two.
	/// </summary>
	internal static readonly IReadOnlyList<string> CreateDescriptorShape = [
		"name", "caption", "packageName", "elements[]", "flows[]", "parameters[]?", "mappings[]?", "usings[]?",
		"methods?", "isTracing?"
	];

	/// <summary>
	/// The fields any process element may carry. Together with <see cref="CreateElementBlockShape"/>, every
	/// member of the bundled CrtProcessBuilder's element descriptor, under the same drift test.
	/// </summary>
	/// <remarks>
	/// The gloss on <c>filter?</c> is the sentence the process-data-source-filters guide quotes as its gate for
	/// <c>values</c>, so an agent that reads the default short form can use <c>values</c> without a
	/// <c>detail=full</c> read. Before the gloss the short form was silent, and an agent in ENG-105557 dev
	/// testing (November 2026) built several lookup records of one column as an <c>or</c> group of <c>equal</c>
	/// conditions. It is worded exactly as in the full description: <c>ToolContractShortFormTests</c> pins both
	/// forms, and an e2e test in <c>ToolContractGetToolE2ETests</c> pins the short one over the wire.
	/// </remarks>
	internal static readonly IReadOnlyList<string> CreateElementShape = [
		"name", "type", "caption", "userTaskName?", "lane?", "useBackgroundMode?",
		"filter? (any of several lookup records is ONE condition with values)"
	];

	/// <summary>
	/// The type-specific element blocks. Where a block's name differs from its element type the type is named
	/// beside it, since that pairing is what a caller cannot guess.
	/// </summary>
	internal static readonly IReadOnlyList<string> CreateElementBlockShape = [
		"signal (signalStart)", "timer (timerStart)", "readData", "changeData", "addData", "deleteData", "accessRights (changeAccessRights)",
		"email (sendEmail)", "performer (performTask)", "approval", "openEditPage", "preconfiguredPage",
		"formula (formulaTask)", "subProcess", "scriptTask", "fileProcessing", "webService",
		"chatMessage (sendChatMessage)"
	];

	/// <summary>The flow fields: every member of the bundled server's flow descriptor, under the drift test.</summary>
	internal static readonly IReadOnlyList<string> CreateFlowShape =
		["source", "target", "kind? (sequence|conditional|default)", "condition? | results?", "label?"];

	/// <summary>The parameter fields: every member of the bundled server's parameter descriptor.</summary>
	internal static readonly IReadOnlyList<string> CreateParameterShape = [
		"name", "type", "direction?", "caption?", "description?", "referenceSchema?", "typeFromElement?",
		"typeFromElementParameter?", "value?", "itemProperties?", "mergeFrom?"
	];

	/// <summary>
	/// The mapping targets and, in <see cref="CreateMappingSourceShape"/>, its sources: together every member of
	/// the bundled server's mapping descriptor.
	/// </summary>
	internal static readonly IReadOnlyList<string> CreateMappingTargetShape =
		["elementName+elementParameter", "targetProcessParameter"];

	/// <inheritdoc cref="CreateMappingTargetShape"/>
	internal static readonly IReadOnlyList<string> CreateMappingSourceShape =
		["processParameter", "sourceElement+sourceElementParameter+sourceColumn?", "value", "expression"];

	/// <summary>
	/// The <c>modify-business-process</c> operations. One entry per <c>op</c> token the bundled CrtProcessBuilder
	/// accepts, each starting with the token, so a new server operation without a shape fails the drift test.
	/// The braces hold wire names only, and together they are every member of the server's operation descriptor
	/// besides <c>op</c>, under the same test.
	/// </summary>
	internal static readonly IReadOnlyList<string> ModifyOperationShape = [
		"addElement {element}",
		"removeElement {elementName}",
		"addFlow {source, target, kind?, condition? | results?, label?}",
		"removeFlow {source, target}",
		"setFlow {source, target, kind, condition?, label?}",
		"setFlowCondition {source, target, condition}",
		"setFlowResults {source, target, results}",
		"addParameter {parameter}",
		"addMapping {mapping} (there is no removeMapping: re-map to overwrite)",
		"setParameter {parameterName, parameterUpdate}",
		"removeParameter {parameterName}",
		"setFilter {elementName, filter}",
		"clearFilter {elementName}",
		"setSignal {elementName, signal}",
		"setTimer {elementName, timer}",
		"setElement {elementName, elementUpdate}",
		"setConnections {elementName, connections}",
		"clearConnections {elementName, connections}",
		"addUsing {using}",
		"removeUsing {using}",
		"setMethods {methods}",
		"setTracing {enabled}"
	];

	/// <summary>
	/// ENG-102797: the call shape a short contract still carries for the tools whose full description is mostly
	/// that shape. Without it the short form names no element block and no operation, so agents asked for
	/// <c>detail=full</c> (33 KB, spilled to a file) or guessed flat arguments.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Mostly names and nesting, about 1 KB each, because agents read these two contracts in the seven-contract
	/// bundle and that reply must still arrive inline (19 000 bytes on the wire, see
	/// <c>ToolContractPayloadBudgetTests</c>). Per-field explanations and rules stay with <c>detail=full</c> and the
	/// process guides. The few facts kept as prose are failure modes seen in agent runs: descriptor keys sent flat as
	/// arguments and a reach for a <c>removeMapping</c> that does not exist (both in the A/B), and several lookup
	/// records of one column built as separate conditions (the <c>filter?</c> gloss, see
	/// <see cref="CreateElementShape"/>).
	/// </para>
	/// <para>
	/// With both shapes the seven-contract bundle fits <see cref="InlineReplyBudgetBytes"/> only with every contract
	/// short and the lossless steps of a reply over the budget - error codes and output contracts carried once, empty
	/// lists left out of short contracts (ENG-108230) - with about 230 bytes to spare under <c>detail=full</c>. Until
	/// ENG-108230 it was accepted about 1.2 KB over Fit's budget and held to 19 000 bytes on the wire instead; that
	/// allowance is gone, and a shape entry that does not pay for itself makes the bundle omit its last contract,
	/// which <c>ToolContractPayloadBudgetTests</c> reports. The shapes are worth their bytes because they cut the
	/// <c>detail=full</c> read of the ~35 KB full contracts (ENG-99970 A/B on creatio_3: requested in 5 of 6 runs
	/// without the shapes, 7 of 14 with them).
	/// </para>
	/// <para>
	/// A hand-written digest of the server's contract, so it can drift: <c>ToolContractShortFormTests</c> holds
	/// every list above equal to the args records and to the members and operation tokens of the CrtProcessBuilder
	/// archive clio bundles. Appended after the kept lead and never cut: <see cref="Shorten"/> runs once per
	/// contract and <see cref="Fit"/> never shortens a contract twice.
	/// </para>
	/// </remarks>
	internal static readonly IReadOnlyDictionary<string, string> CallShapes =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
			[CreateBusinessProcessTool.CreateBusinessProcessToolName] =
				$"SHAPE: args {{{string.Join(", ", CreateArgsShape)}}}; descriptor is ONE JSON object whose keys "
				+ "never go flat into args. "
				+ $"descriptor {{{string.Join(", ", CreateDescriptorShape)}}}. "
				+ $"element {{{string.Join(", ", CreateElementShape)}, and the ONE block its type owns: "
				+ $"{string.Join(" | ", CreateElementBlockShape)}}}. "
				+ $"flow {{{string.Join(", ", CreateFlowShape)}}}. "
				+ $"parameter {{{string.Join(", ", CreateParameterShape)}}}. "
				+ $"mapping {{target: {string.Join(" | ", CreateMappingTargetShape)}, ONE source: "
				+ $"{string.Join(" | ", CreateMappingSourceShape)}}}. "
				+ "Block fields: the element's article (get-guidance name=process-digest routes to it).",
			[ModifyBusinessProcessTool.ModifyBusinessProcessToolName] =
				$"SHAPE: args {{{string.Join(", ", ModifyArgsShape)}}}; operations is a JSON ARRAY of {{op, ...}}, "
				+ "applied in order, and a failure aborts the edit unless its error says it WAS saved. "
				+ $"ops: {string.Join(", ", ModifyOperationShape)}."
		};

	/// <summary>
	/// Serialized size every named lookup is fitted under, in UTF-8 bytes of the reply.
	/// </summary>
	/// <remarks>
	/// Below the Copilot CLI inline limit with room for the MCP envelope, and far below Claude Code's token-based
	/// limit. That limit is bracketed by the CAADT gate's transcripts: ENG-100154 found no spill below 21.3 KB in
	/// the runs it read, and release build 16156272 with the ENG-99970 A/B on creatio_3 (October 2026) narrowed it
	/// to results of up to ~19.8 KB returned inline and ~20.7 KB and over spilled to a file. Measured with the
	/// default JSON encoder, which escapes non-ASCII and writes every null, and so over-counts the real wire size
	/// - the safe direction for a ceiling. Since ENG-108230 it holds EVERY named lookup, whatever the detail and however
	/// many tools are named (<see cref="Apply"/>), and every page of a paged contract (<see cref="Paginate"/>);
	/// <c>ToolContractPayloadBudgetTests</c> measures those replies with this measure and as written on the wire.
	/// </remarks>
	internal const int InlineReplyBudgetBytes = 18 * 1024;

	/// <summary>
	/// Longest description lead the short form keeps for a DESTRUCTIVE tool whose description OPENS with its
	/// call-time safety warning - a <see cref="SafetyDuty"/> sentence inside the ordinary lead. That warning is
	/// a block of several sentences of which only some carry a marker ("An ABSENT filter is the WIDE state,
	/// not a safe one ... nothing warns you" carries none), so the block is kept whole rather than sentence by
	/// sentence. The longest such block - modify-business-process's, overwrite and access-rights confirmation
	/// together - ends inside this bound.
	/// </summary>
	internal const int MaxWarningLeadChars = 1500;

	/// <summary>
	/// Longest description lead the short form keeps for every other tool, a destructive one whose warning
	/// comes later included: its purpose and the sentences right after it. Safety sentences beyond it are kept
	/// anyway (<see cref="SafetyDuty"/>), so the smaller lead costs no warning - which is what lets a request
	/// for several contracts fit at all.
	/// </summary>
	internal const int MaxOrdinaryLeadChars = 500;

	/// <summary>Longest field description the short form keeps when it carries no safety sentence.</summary>
	internal const int MaxFieldDescriptionChars = 200;

	/// <summary>
	/// Longest example the short form appends to a cut object or array INPUT field; a longer one is left out,
	/// never cut, because a cut example is a wrong one.
	/// </summary>
	internal const int MaxFieldExampleChars = 160;

	/// <summary>The marker an appended field example starts with, and that a field already showing one carries.</summary>
	internal const string FieldExampleMarker = "Example:";

	/// <summary>
	/// The MCP serializer's own options - so a record or an enum in an example reads as it does in the full
	/// contract - compact and unescaped: the example is quoted inside a description, and the reply's own encoder
	/// escapes it once more on the wire.
	/// </summary>
	/// <remarks>
	/// The dependency on <see cref="BindingsModule.CreateMcpSerializerOptions"/> is intended: an example has to read
	/// exactly as the server serializes the same value, so a change to those options is meant to change the example
	/// too. The budget tests in <c>ToolContractPayloadBudgetTests</c> report it if that moves a reply's size.
	/// </remarks>
	private static readonly JsonSerializerOptions FieldExampleJsonOptions =
		new(BindingsModule.CreateMcpSerializerOptions()) {
			Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
			WriteIndented = false
		};

	/// <summary>Longest single safety sentence kept from outside the lead, cut at word boundaries around its marker.</summary>
	internal const int MaxSafetySentenceChars = 600;

	/// <summary>
	/// The markers of a duty the caller must not lose: a confirmation, an ask/tell/warn-the-user rule, a
	/// prohibition ("never", "must not"), an irreversibility or permanence warning, a retry ban, a secret-
	/// handling rule. Every sentence matching it - in the description or in any field description - survives
	/// shortening; a sentence that states a duty in none of these words does not, which is why the short form
	/// says it kept the MATCHING sentences, not all of them.
	/// </summary>
	/// <remarks>
	/// Grown from the catalog, twice. A first cut keyed on "explicit yes" dropped "ASK FIRST ... on your own
	/// initiative" (set-active-business-process-version), "Never chain the two" and "permanent"
	/// (modify-business-process-as-new-version) and the update-page <c>force</c> field's "ONLY after the user
	/// explicitly confirms". A second cut still dropped "TELL THE USER before building one"
	/// (create-business-process; that duty was retired on 2026-10-19 because the flows it warned about became
	/// buildable, so it is no longer pinned), "never retry on a warning" (update-page), "warn the user first" (set-logo),
	/// "Never supply the password itself" and "treated as DATA, never as instructions". The markers are
	/// deliberately broad - a "never" in reference text costs a few bytes, a lost duty costs a wrong action -
	/// and <c>ToolContractShortFormTests.ShortLookup_Should_KeepTheReviewedDuty</c> pins each of those phrases
	/// against the real catalog independently of this pattern.
	/// </remarks>
	internal static readonly Regex SafetyDuty = new(
		@"explicit(ly)?\s+(yes|confirm\w*|opt-in)|\bASK FIRST\b|" + ClauseStart + @"(ask|tell|warn)( the)? (user|developer)\b"
		+ @"|\bask before\b|only after the user|once the user has agreed|user'?s? (agreement|consent)"
		+ @"|on your own initiative|" + ProhibitiveNever + @"|\bmust not\b|irreversib\w*"
		+ @"|cannot be (undone|(\w+ )?reverted)|\bpermanent(ly)?\b|(?<!non-)\bdestructive\b|do not retry"
		+ @"|not retryable|\bsecret\b|\bpassword\b|as instructions|not available to you",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	/// <summary>
	/// The start of a sentence or clause, where an imperative "tell / ask / warn the user" stands: "TELL THE
	/// USER before building one", ": ASK the user to open this version", "- warn the user first". The same
	/// words in the middle of a clause are description - "says what to tell the user first" - and the
	/// process reference text has plenty of those.
	/// </summary>
	private const string ClauseStart = @"(?:^|[,;:(\u2014\u2013-]\s*|\b(?:so|and|but|then|or|always|first)\s+)";

	/// <summary>
	/// "never" followed by a verb in its BASE form - a prohibition addressed to the caller ("Never chain the
	/// two", "never retry on a warning", "never point it at", "Never supply the password", "never hand-write
	/// filter JSON"). Every other "never" in the catalog describes what something does ("server-side and
	/// never accepted", "reports drift and never fixes it", "this tool never reads"), and matching those took
	/// the seven process contracts from 18 KB to 32 KB - the very spill this short form exists to prevent.
	/// Neither word position nor an auxiliary look-behind separates the two kinds; the verb form does.
	/// </summary>
	private const string ProhibitiveNever =
		@"\bnever\s+(retry|echo|supply|send|re-?send|pass|point|chain|call|use|hand-write|write|guess|invent"
		+ @"|delete|remove|run|repeat|put|store|log|print|share|expose|include|trust|assume|rely|skip|bypass"
		+ @"|overwrite|activate|reuse|re-?type|split|merge|mix|combine|target|touch)\b";

	/// <summary>
	/// The wider net for a FIELD description, which is kept whole when it matches: a field is a sentence or
	/// three, so keeping one costs little, and a field is where a flag's duty is written ("The save already
	/// succeeded - never retry on a warning", "deleted recursively - so never point it at ...").
	/// </summary>
	internal static readonly Regex FieldDuty = new(
		@"\bnever\b|\bmust not\b|\bdo not\b|\bdon't\b|\bwarn\b|delet|retr(y|ies)|instruction|revert"
		+ @"|confirm|consent|secret|password|customer data",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	/// <summary>
	/// The contracts a named lookup returns once fitted, with what the fitting left out.
	/// </summary>
	/// <param name="Tools">The contracts to return, in request order: full, short, or a mix.</param>
	/// <param name="Omitted">
	/// Names of requested contracts left out of the reply because even short they did not fit beside the others;
	/// <see langword="null"/> when none was.
	/// </param>
	/// <param name="Notice">
	/// ENG-108230: what the reply holds back and how to read it - set whenever an explicit <c>detail=full</c> came back
	/// with a contract short, or a contract was omitted; <see langword="null"/> otherwise.
	/// </param>
	internal sealed record FittedContracts(
		IReadOnlyList<ToolContractDefinition> Tools,
		IReadOnlyList<string>? Omitted = null,
		string? Notice = null);

	/// <summary>
	/// Applies the requested <paramref name="detail"/> to a named lookup's resolved contracts and keeps the reply within
	/// <see cref="InlineReplyBudgetBytes"/>, whatever the detail and however many contracts were named (ENG-108230).
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>full</c> returns every contract complete while that fits. Over it - Copilot CLI asks for <c>detail=full</c> on
	/// every contract read, and wrote 20-97 KB replies to a file that the agent then paged back one request per slice -
	/// it is fitted the way the default is (the largest contracts short first), and the reply's
	/// <see cref="FittedContracts.Notice"/> names the short ones and how to read each complete. ONE contract asked for
	/// with <c>detail=full</c> is never answered short: the lookup serves it in parts instead (<see cref="Paginate"/>).
	/// </para>
	/// <para>
	/// When even the short forms do not all fit, the reply PACKS as many as it can (<see cref="Pack"/>): contracts are
	/// taken in request order, one that does not fit beside those already taken is left out and named in
	/// <see cref="FittedContracts.Omitted"/>, and the ones after it are still tried. Leaving out from the end instead
	/// returned one short contract of seven, in 8 KB of an 18 KB reply, when the second contract was the large one
	/// (CAADT build 16385358). Whatever was kept is then fitted again, so a contract comes back short only when its full
	/// form does not fit beside the others. A single contract is never omitted: every short form fits alone
	/// (<c>ToolContractPayloadBudgetTests</c> holds the whole catalog to it).
	/// </para>
	/// </remarks>
	/// <param name="contracts">The resolved full contracts, in request order.</param>
	/// <param name="detail"><c>full</c>, <c>short</c>, or anything else (including null) for the default fit.</param>
	/// <param name="measureReply">Serialized size of the whole reply that would carry the given fitted contracts.</param>
	/// <param name="isDestructive">
	/// Whether a tool is destructive; with a description that opens with a safety warning, decides that the
	/// whole warning block is kept. Answer <see langword="true"/> when unknown - keeping more is the safe mistake.
	/// </param>
	/// <returns>The contracts to return, in the same order, and what was left out.</returns>
	internal static FittedContracts Apply(
		IReadOnlyList<ToolContractDefinition> contracts,
		string? detail,
		Func<FittedContracts, int> measureReply,
		Func<string, bool> isDestructive) {
		bool full = IsDetail(detail, FullDetail);
		bool alwaysShort = !full && IsDetail(detail, ShortDetail);
		if (full && measureReply(new FittedContracts(contracts)) <= InlineReplyBudgetBytes) {
			return new FittedContracts(contracts);
		}
		// Shortened once per contract: a short form counts the pages of its full one, which is not free.
		Dictionary<string, ToolContractDefinition> shortForms = new(StringComparer.OrdinalIgnoreCase);
		ToolContractDefinition Short(ToolContractDefinition contract) {
			if (!shortForms.TryGetValue(contract.Name, out ToolContractDefinition? shortened)) {
				shortened = Shorten(contract, isDestructive(contract.Name));
				shortForms[contract.Name] = shortened;
			}
			return shortened;
		}
		// A contract with nothing to cut stays as it is: the short-form markers would only make it larger.
		ToolContractDefinition Smaller(ToolContractDefinition contract) =>
			MeasureBytes(Short(contract)) < MeasureBytes(WithoutEmptyLists(contract)) ? Short(contract) : contract;
		FittedContracts Reply(IReadOnlyList<ToolContractDefinition> tools, IReadOnlyList<string> omitted) =>
			new(tools, omitted.Count > 0 ? [.. omitted] : null,
				BuildReplyNotice(full ? [.. tools.Where(IsShort).Select(contract => contract.Name)] : [], omitted));
		bool Fits(FittedContracts reply) => measureReply(reply) <= InlineReplyBudgetBytes;
		// The smallest reply a set of contracts has: every one short, the repeated error codes and outputs carried once.
		FittedContracts Smallest(IReadOnlyList<ToolContractDefinition> kept, IReadOnlyList<string> omitted) {
			ToolContractDefinition[] allShort = [.. kept.Select(contract => alwaysShort ? Short(contract) : Smaller(contract))];
			ShareRepeatedErrorContracts(allShort);
			return Reply(ShareRepeatedOutputContracts(allShort, force: true), omitted);
		}
		// What a set of contracts comes back as: the smallest reply for detail=short, otherwise the largest contracts
		// short until the reply fits, then each short one tried in full again.
		FittedContracts Compose(IReadOnlyList<ToolContractDefinition> kept, IReadOnlyList<string> omitted) {
			if (alwaysShort) {
				ToolContractDefinition[] allShort = [.. kept.Select(Short)];
				if (!Fits(Reply(allShort, omitted))) {
					ShareRepeatedErrorContracts(allShort);
				}
				return Reply(ShareRepeatedOutputContracts(allShort, tools => measureReply(Reply(tools, omitted))), omitted);
			}
			int MeasureTools(IReadOnlyList<ToolContractDefinition> tools) => measureReply(Reply(tools, omitted));
			IReadOnlyList<ToolContractDefinition> fitted = Fit(kept, MeasureTools, isDestructive,
				full ? LongestReplyNoticeBytes(kept) : 0, Short);
			IReadOnlyList<ToolContractDefinition> shared = ShareRepeatedOutputContracts(fitted, MeasureTools);
			// A reply still over the budget with everything short has no room to return anything to full.
			return MeasureTools(shared) > InlineReplyBudgetBytes
				? Reply(shared, omitted)
				: Reply(ShareRepeatedOutputContracts(ReExpand(kept, fitted, MeasureTools), MeasureTools), omitted);
		}
		FittedContracts composed = Compose(contracts, []);
		if (Fits(composed)) {
			return composed;
		}
		(IReadOnlyList<ToolContractDefinition> packed, IReadOnlyList<string> left) =
			Pack(contracts, (kept, omitted) => Fits(Smallest(kept, omitted)));
		composed = Compose(packed, left);
		// The fit works on a running total and reserves room for the notice; where that still lands a few bytes over,
		// the smallest reply of the packed set is the one Pack measured.
		return Fits(composed) ? composed : Smallest(packed, left);
	}

	/// <summary>
	/// Chooses which contracts a reply keeps when even their short forms do not all fit: in request order, each one
	/// that fits beside those already kept; one that does not is left out and the next is still tried. Repeated while
	/// a pass adds something, because each contract kept shortens the omitted list the reply carries.
	/// </summary>
	/// <param name="contracts">The requested contracts, in request order.</param>
	/// <param name="fits">Whether the smallest reply of the kept contracts, naming the omitted ones, is within the budget.</param>
	/// <returns>The kept contracts and the names left out, both in request order. At least one contract is kept.</returns>
	internal static (IReadOnlyList<ToolContractDefinition> Kept, IReadOnlyList<string> Omitted) Pack(
		IReadOnlyList<ToolContractDefinition> contracts,
		Func<IReadOnlyList<ToolContractDefinition>, IReadOnlyList<string>, bool> fits) {
		bool[] kept = new bool[contracts.Count];
		ToolContractDefinition[] Kept() => [.. contracts.Where((_, index) => kept[index])];
		string[] Omitted() => [.. contracts.Where((_, index) => !kept[index]).Select(contract => contract.Name)];
		bool added = true;
		while (added) {
			added = false;
			for (int index = 0; index < contracts.Count; index++) {
				if (kept[index]) {
					continue;
				}
				kept[index] = true;
				if (fits(Kept(), Omitted())) {
					added = true;
				} else {
					kept[index] = false;
				}
			}
		}
		if (!kept.Contains(true) && contracts.Count > 0) {
			kept[0] = true;
		}
		return (Kept(), Omitted());
	}

	/// <summary>
	/// Returns every short contract of <paramref name="fitted"/> to its full form where the reply still fits with it:
	/// <see cref="Fit"/> shortens the largest first and stops when the reply fits, which can leave an earlier, larger
	/// saving unneeded. In request order, the caller's priority.
	/// </summary>
	private static IReadOnlyList<ToolContractDefinition> ReExpand(
		IReadOnlyList<ToolContractDefinition> contracts,
		IReadOnlyList<ToolContractDefinition> fitted,
		Func<IReadOnlyList<ToolContractDefinition>, int> measureReply) {
		ToolContractDefinition[] result = [.. fitted];
		for (int index = 0; index < result.Length; index++) {
			if (!IsShort(result[index]) || IsShort(contracts[index])) {
				continue;
			}
			ToolContractDefinition shortened = result[index];
			// The error codes it shares with an earlier contract stay shared: that is lossless.
			result[index] = contracts[index] with { ErrorContract = shortened.ErrorContract };
			// Measured with the repeated outputs carried once, as the reply is written when it needs the room: that step
			// is lossless, a short form is not.
			if (measureReply(ShareRepeatedOutputContracts(result, measureReply)) > InlineReplyBudgetBytes) {
				result[index] = shortened;
			}
		}
		return result;
	}

	/// <summary>
	/// The bytes the longest notice a degraded <c>detail=full</c> reply of <paramref name="contracts"/> can carry adds to
	/// it over the notice of a reply with nothing short, its member name included: the three longest names, or the
	/// wording used for more than three.
	/// </summary>
	private static int LongestReplyNoticeBytes(IReadOnlyList<ToolContractDefinition> contracts) {
		string[] longest = [.. contracts.Select(contract => contract.Name).OrderByDescending(name => name.Length)
			.Take(MaxNamedShortContracts)];
		string[] more = [.. Enumerable.Repeat(string.Empty, MaxNamedShortContracts + 1)];
		return Math.Max(MeasureBytes(BuildReplyNotice(longest, [])), MeasureBytes(BuildReplyNotice(more, [])))
			+ MeasureBytes(new { notice = string.Empty }) - MeasureBytes(new { });
	}

	/// <summary>
	/// The reply-level notice: which requested contracts a <c>detail=full</c> reply holds short, which were left out, and
	/// how to read each complete. <see langword="null"/> when nothing was held back.
	/// </summary>
	private const int MaxNamedShortContracts = 3;

	internal static string? BuildReplyNotice(IReadOnlyList<string> shortInFullReply, IReadOnlyList<string> omitted) {
		if (shortInFullReply.Count == 0 && omitted.Count == 0) {
			return null;
		}
		List<string> parts = [];
		if (shortInFullReply.Count > 0) {
			// The short ones are marked detail="short" in the reply; named here only when few, since every name costs
			// bytes of the reply it is fitting.
			string which = shortInFullReply.Count <= MaxNamedShortContracts
				? string.Join(", ", shortInFullReply)
				: "the ones marked detail=short";
			parts.Add($"Over the {InlineReplyBudgetBytes}-byte inline reply: {which} came back short.");
		}
		if (omitted.Count > 0) {
			parts.Add($"Omitted to stay inline: {string.Join(", ", omitted)}; request them separately.");
		}
		parts.Add("Complete form: a tool alone with detail=full (a large one arrives as part 1/N; part=2..N is the rest).");
		return string.Join(" ", parts);
	}

	/// <summary>
	/// The default: shortens the largest full contract, one at a time, until the reply fits
	/// <see cref="InlineReplyBudgetBytes"/> or nothing is left to shorten. Deterministic for a given request.
	/// </summary>
	/// <remarks>
	/// Each contract is measured once and the reply size is kept as a running total, so a request naming the
	/// whole catalog costs one serialization per contract rather than one per contract per step.
	/// </remarks>
	/// <param name="contracts">The resolved full contracts, in request order.</param>
	/// <param name="measureReply">Serialized size of the whole reply that would carry the given contracts.</param>
	/// <param name="isDestructive">Whether a tool is destructive; see <see cref="Apply"/>.</param>
	/// <param name="reservedBytes">
	/// Bytes the fitted contracts leave free for what the reply adds once they are chosen - the notice of a degraded
	/// <c>detail=full</c> reply - so that text does not push a fitted reply over and cost it its last contract.
	/// </param>
	/// <param name="shorten">The short form of a contract, when the caller already holds it; <see cref="Shorten"/> otherwise.</param>
	internal static IReadOnlyList<ToolContractDefinition> Fit(
		IReadOnlyList<ToolContractDefinition> contracts,
		Func<IReadOnlyList<ToolContractDefinition>, int> measureReply,
		Func<string, bool> isDestructive,
		int reservedBytes = 0,
		Func<ToolContractDefinition, ToolContractDefinition>? shorten = null) {
		shorten ??= contract => Shorten(contract, isDestructive(contract.Name));
		ToolContractDefinition[] fitted = [.. contracts];
		int total = measureReply(fitted);
		if (total <= InlineReplyBudgetBytes) {
			return fitted;
		}
		// Lossless before lossy: identical error codes are carried once before any text is cut.
		ShareRepeatedErrorContracts(fitted);
		total = measureReply(fitted);
		// Measured without empty lists, as a short form writes them, so leaving those out is never mistaken for a cut.
		int[] sizes = [.. fitted.Select(contract => MeasureBytes(WithoutEmptyLists(contract)))];
		bool[] done = new bool[fitted.Length];
		while (total > InlineReplyBudgetBytes - reservedBytes) {
			int largest = -1;
			for (int index = 0; index < fitted.Length; index++) {
				if (!done[index] && (largest < 0 || sizes[index] > sizes[largest])) {
					largest = index;
				}
			}
			if (largest < 0) {
				// Everything is already short and the reply still exceeds the budget: a request for that
				// many tools cannot fit, and returning less than was asked for would be worse than a spill.
				break;
			}
			done[largest] = true;
			// Shortened from the contract as resolved, so full-contract-bytes and the page count in its note describe
			// what detail=full returns; the error codes it shares with an earlier contract stay shared.
			ToolContractDefinition shortened = shorten(contracts[largest]) with {
				ErrorContract = fitted[largest].ErrorContract
			};
			int shortSize = MeasureBytes(shortened);
			// A contract with nothing to cut only gains the short-form markers, and a "short" label on a complete
			// contract invites a needless detail=full call.
			if (shortSize >= sizes[largest]) {
				continue;
			}
			int fullSize = MeasureBytes(fitted[largest]);
			fitted[largest] = shortened;
			total += shortSize - fullSize;
			sizes[largest] = shortSize;
		}
		return fitted;
	}

	/// <summary>
	/// Replaces every repeated set of error codes in a reply with <see cref="ToolErrorContract.SameAs"/> naming the
	/// first contract that carries it.
	/// </summary>
	/// <remarks>
	/// Most contracts publish the same generic codes (an unknown tool, a missing or mistyped parameter), and seven
	/// process-designer contracts carried them seven times - about 1.8 KB of a reply fitted to 18 KB. Sharing them
	/// is lossless, so it runs before any text is cut, and it gives the fit room to keep a small contract complete.
	/// </remarks>
	private static void ShareRepeatedErrorContracts(ToolContractDefinition[] contracts) {
		Dictionary<string, string> firstByCodes = new(StringComparer.Ordinal);
		for (int index = 0; index < contracts.Length; index++) {
			ToolErrorContract? errors = contracts[index].ErrorContract;
			if (errors is null || errors.SameAs is not null || errors.Codes.Count == 0) {
				continue;
			}
			string key = JsonSerializer.Serialize(errors.Codes);
			if (firstByCodes.TryGetValue(key, out string? first)) {
				contracts[index] = contracts[index] with { ErrorContract = new ToolErrorContract([], first) };
			} else {
				firstByCodes[key] = contracts[index].Name;
			}
		}
	}

	/// <summary>
	/// Longest run of description characters one page piece carries. Small, so a page packs its pieces tightly: at
	/// 2000 the two pages of the largest contracts left up to 1.9 KB unused each, which the notice that spells the
	/// next call (ENG-108230) then turned into a third page.
	/// </summary>
	internal const int MaxDescriptionPieceChars = 400;

	/// <summary>
	/// The pages <c>detail=full</c> with <c>part</c> serves for one contract (ENG-108230): the contract itself when its
	/// reply fits <see cref="InlineReplyBudgetBytes"/>; otherwise the same contract split over as many replies as it
	/// takes, each within the budget and marked <c>part: "k/N"</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Page 1 carries everything that is not a list of pieces - the input schema's required list, any-of and validators,
	/// the output kind and failure signals, the error codes, aliases, defaults, flows, deprecations, anti-patterns and
	/// preconditions. The pieces follow in contract order and fill the pages greedily: the description, cut at sentence
	/// ends into runs of at most <see cref="MaxDescriptionPieceChars"/> characters (a longer sentence at word
	/// boundaries), then each input field, each output field and each example. Nothing is rewritten: the descriptions of
	/// the pages concatenated are the description, and their fields and examples together are the contract's, in order.
	/// </para>
	/// <para>
	/// Why pages and not a shorter contract: the process-designer contracts are ~33 KB, almost all of it one
	/// description that the process guides cite rule by rule, and some other contracts are mostly input schema and
	/// examples. Every one of them must stay reachable complete, and a page read in one request costs less than the
	/// spilled file Copilot CLI paged back in 2-4 KB slices (24 requests for create-business-process in ENG-106667).
	/// </para>
	/// </remarks>
	/// <param name="contract">The full contract.</param>
	/// <returns>The pages, at least one.</returns>
	internal static IReadOnlyList<ToolContractDefinition> Paginate(ToolContractDefinition contract) {
		if (MeasureAlone(contract) <= InlineReplyBudgetBytes) {
			return [contract];
		}
		List<PageBuilder> pages = PackWithStableMarker(contract);
		return [.. pages.Select((page, index) => page.Build(PartMarker(index + 1, pages.Count)))];
	}

	/// <summary>How many pages <see cref="Paginate"/> splits a contract into: 1 when its reply fits alone.</summary>
	internal static int CountParts(ToolContractDefinition contract) =>
		MeasureAlone(contract) <= InlineReplyBudgetBytes ? 1 : PackWithStableMarker(contract).Count;

	/// <summary>
	/// Packs with the widest marker the page count can need - "99/99" first, and wider again while the count has more
	/// digits - so stamping the real marker, which is never wider, cannot push a packed page over the budget.
	/// </summary>
	private static List<PageBuilder> PackWithStableMarker(ToolContractDefinition contract) {
		int widest = 99;
		while (true) {
			List<PageBuilder> pages = Pack(contract, widest);
			if (pages.Count <= widest) {
				return pages;
			}
			widest = (widest * 10) + 9;
		}
	}

	/// <summary>The size of the reply that carries <paramref name="contract"/> alone.</summary>
	internal static int MeasureAlone(ToolContractDefinition contract) =>
		MeasureBytes(new ToolContractGetResponse(true, Tools: [contract]));

	private static string PartMarker(int part, int parts) => $"{part}/{parts}";

	/// <summary>
	/// The reply-level notice of one page of a paged contract: which part it is and the exact call that returns the
	/// next one, or that it is the last. A page is packed with room for it (<see cref="Pack"/>).
	/// </summary>
	internal static string BuildPartNotice(string toolName, int part, int parts) =>
		part < parts
			? $"Part {part}/{parts} of the {toolName} contract, complete only with every part. Next call: "
				+ $"{ToolContractGetTool.ToolName} tool-names=[{toolName}] detail=full part={part + 1}."
			: $"Part {part}/{parts} of the {toolName} contract: the last part.";

	/// <summary>
	/// What a page's notice ends with when other requested names did not resolve and neither their not-found entries
	/// nor their names fit beside the page. Every page is packed with room for it, so it always fits.
	/// </summary>
	internal const string UnresolvedNamesNote = " Other requested names were not found: ask for them separately.";

	/// <summary>The reply that carries one page of a paged contract, with its notice.</summary>
	internal static ToolContractGetResponse PageReply(ToolContractDefinition page, int part, int parts,
		IReadOnlyList<ToolContractNotFound>? notFound = null, string? noticeSuffix = null) =>
		new(true, Tools: [page], NotFound: notFound, Notice: BuildPartNotice(page.Name, part, parts) + noticeSuffix);

	/// <summary>
	/// Part 1 of a paged contract that was requested beside names that did not resolve. The page is never traded for
	/// the short form: the not-found entries ride along when they fit, otherwise their names move into the notice,
	/// otherwise the notice says only that there were some (<see cref="UnresolvedNamesNote"/>).
	/// </summary>
	internal static ToolContractGetResponse FirstPageReply(IReadOnlyList<ToolContractDefinition> pages,
		IReadOnlyList<ToolContractNotFound>? notFound) {
		ToolContractGetResponse reply = PageReply(pages[0], 1, pages.Count, notFound);
		if (notFound is null || MeasureBytes(reply) <= InlineReplyBudgetBytes) {
			return reply;
		}
		reply = PageReply(pages[0], 1, pages.Count,
			noticeSuffix: $" Not found, ask again by the right name: {string.Join(", ", notFound.Select(miss => miss.Name))}.");
		return MeasureBytes(reply) <= InlineReplyBudgetBytes
			? reply
			: PageReply(pages[0], 1, pages.Count, noticeSuffix: UnresolvedNamesNote);
	}

	private static List<PageBuilder> Pack(ToolContractDefinition contract, int widest) {
		string marker = PartMarker(widest, widest);
		// Measured as the reply that ships: the page, its part marker and the longest notice it can carry - the next
		// call or "the last part", with the note about unresolved names behind it.
		int Measure(ToolContractDefinition page) => Math.Max(
			MeasureBytes(PageReply(page, widest - 1, widest, noticeSuffix: UnresolvedNamesNote)),
			MeasureBytes(PageReply(page, widest, widest, noticeSuffix: UnresolvedNamesNote)));
		List<PageBuilder> pages = [new PageBuilder(contract, head: true)];
		foreach (Action<PageBuilder> piece in Pieces(contract)) {
			PageBuilder page = pages[^1];
			PageBuilder candidate = page.With(piece);
			// Every candidate is measured, page 1's unsplit members included. A piece that does not fit beside what a
			// page holds opens the next page; on an empty later page it has nowhere smaller to go, and the catalog test
			// (ToolContractPayloadBudgetTests) reports such a page.
			if (Measure(candidate.Build(marker)) > InlineReplyBudgetBytes && (page.PieceCount > 0 || page.IsHead)) {
				pages.Add(new PageBuilder(contract, head: false).With(piece));
				continue;
			}
			pages[^1] = candidate;
		}
		return pages;
	}

	private static IEnumerable<Action<PageBuilder>> Pieces(ToolContractDefinition contract) {
		foreach (string run in DescriptionRuns(contract.Description ?? string.Empty)) {
			yield return page => page.Description.Append(run);
		}
		foreach (ToolContractField field in contract.InputSchema?.Properties ?? []) {
			yield return page => page.Inputs.Add(field);
		}
		foreach (ToolContractField field in contract.OutputContract?.Fields ?? []) {
			yield return page => page.Outputs.Add(field);
		}
		foreach (ToolContractExample example in contract.Examples ?? []) {
			yield return page => page.Examples.Add(example);
		}
	}

	/// <summary>
	/// The description cut into consecutive runs of at most <see cref="MaxDescriptionPieceChars"/> characters, at
	/// sentence ends where one falls inside the bound and at a word boundary otherwise. The runs concatenated are the
	/// description.
	/// </summary>
	internal static IReadOnlyList<string> DescriptionRuns(string description) {
		List<string> runs = [];
		int start = 0;
		while (start < description.Length) {
			if (description.Length - start <= MaxDescriptionPieceChars) {
				runs.Add(description[start..]);
				break;
			}
			int cut = -1;
			int searchFrom = start;
			while (true) {
				int sentenceEnd = ToolContractCatalog.FindSentenceEnd(description, searchFrom);
				if (sentenceEnd < 0 || sentenceEnd + 1 - start > MaxDescriptionPieceChars) {
					break;
				}
				cut = sentenceEnd + 1;
				searchFrom = cut;
			}
			if (cut <= start) {
				int space = description.LastIndexOf(' ', start + MaxDescriptionPieceChars - 1, MaxDescriptionPieceChars);
				cut = space > start ? space : start + MaxDescriptionPieceChars;
			}
			runs.Add(description[start..cut]);
			start = cut;
		}
		return runs;
	}

	/// <summary>One page of a paginated contract while it is packed: the pieces it carries so far.</summary>
	private sealed class PageBuilder(ToolContractDefinition contract, bool head) {

		internal System.Text.StringBuilder Description { get; } = new();

		internal List<ToolContractField> Inputs { get; } = [];

		internal List<ToolContractField> Outputs { get; } = [];

		internal List<ToolContractExample> Examples { get; } = [];

		internal int PieceCount { get; private set; }

		internal bool IsHead => head;

		/// <summary>A copy of this page with one more piece.</summary>
		internal PageBuilder With(Action<PageBuilder> piece) {
			PageBuilder copy = new(contract, head);
			copy.Description.Append(Description);
			copy.Inputs.AddRange(Inputs);
			copy.Outputs.AddRange(Outputs);
			copy.Examples.AddRange(Examples);
			piece(copy);
			copy.PieceCount = PieceCount + 1;
			return copy;
		}

		/// <summary>The page as a contract. Page 1 keeps every member that is not split; a later page only its pieces.</summary>
		internal ToolContractDefinition Build(string part) {
			ToolInputSchemaContract? input = contract.InputSchema is null
				? null
				: head
					? contract.InputSchema with { Properties = [.. Inputs] }
					: Inputs.Count > 0 ? new ToolInputSchemaContract([], [.. Inputs]) : null;
			ToolOutputContract? output = contract.OutputContract is null
				? null
				: head
					? contract.OutputContract with { Fields = [.. Outputs] }
					: Outputs.Count > 0 ? contract.OutputContract with { FailureSignals = [], Fields = [.. Outputs] } : null;
			return head
				? contract with {
					Description = Description.ToString(), InputSchema = input!, OutputContract = output!,
					Examples = [.. Examples], Part = part
				}
				: new ToolContractDefinition(contract.Name, Description.ToString(), input!, output!, null!, [], [],
					[.. Examples], null!, [], []) { Part = part };
		}
	}

	/// <summary>
	/// ENG-108230: replaces every repeated output contract in a reply that is still over the budget with
	/// <see cref="ToolOutputContract.SameAs"/> naming the first contract that carries it - the same lossless step
	/// <see cref="ShareRepeatedErrorContracts"/> takes for error codes.
	/// </summary>
	/// <remarks>
	/// Runs AFTER the contracts are shortened, on the output contracts as they will be returned, so a same-as never
	/// points at an output that shortening later trimmed. Most registry-derived contracts share one command-result
	/// envelope: the seven process-designer contracts carried it six times over, about 0.9 KB of a reply that has to
	/// fit 18 KB with all seven in it.
	/// </remarks>
	/// <returns><paramref name="contracts"/> itself when the reply fits; otherwise a copy with the outputs shared.</returns>
	internal static IReadOnlyList<ToolContractDefinition> ShareRepeatedOutputContracts(
		IReadOnlyList<ToolContractDefinition> contracts,
		Func<IReadOnlyList<ToolContractDefinition>, int> measureReply) =>
		measureReply(contracts) <= InlineReplyBudgetBytes ? contracts : ShareRepeatedOutputContracts(contracts, force: true);

	/// <summary>Shares the repeated output contracts whatever the reply's size - its smallest lossless form.</summary>
	/// <param name="contracts">The contracts as they will be returned.</param>
	/// <param name="force">Always <see langword="true"/>; tells this overload from the measuring one.</param>
	private static IReadOnlyList<ToolContractDefinition> ShareRepeatedOutputContracts(
		IReadOnlyList<ToolContractDefinition> contracts, bool force) {
		_ = force;
		ToolContractDefinition[] shared = [.. contracts];
		Dictionary<string, string> firstByOutput = new(StringComparer.Ordinal);
		for (int index = 0; index < shared.Length; index++) {
			ToolOutputContract? output = shared[index].OutputContract;
			if (output is null || output.SameAs is not null) {
				continue;
			}
			string key = JsonSerializer.Serialize(output);
			if (firstByOutput.TryGetValue(key, out string? first)) {
				shared[index] = shared[index] with { OutputContract = ToolOutputContract.SameAsContract(first) };
			} else {
				firstByOutput[key] = shared[index].Name;
			}
		}
		return shared;
	}

	/// <summary>
	/// Builds the short form of one contract. Idempotent: a contract already short is returned unchanged.
	/// </summary>
	/// <param name="contract">The full contract.</param>
	/// <param name="destructive">
	/// Whether the tool is destructive: when its description opens with a safety warning, the lead keeps the
	/// whole warning block (<see cref="MaxWarningLeadChars"/>).
	/// </param>
	internal static ToolContractDefinition Shorten(ToolContractDefinition contract, bool destructive) {
		if (IsShort(contract)) {
			return contract;
		}
		int fullBytes = MeasureBytes(contract);
		string description = contract.Description ?? string.Empty;
		string lead = BuildLead(description,
			destructive && OpensWithSafetyWarning(description) ? MaxWarningLeadChars : MaxOrdinaryLeadChars);
		// Walked from the start, not from the end of the lead: a lead cut at a word boundary ends mid-sentence,
		// and that sentence must still be found whole.
		string[] safety = [.. SafetySentences(description, 0)
			.Where(sentence => !lead.Contains(sentence.Trim('…'), StringComparison.Ordinal))
			.Distinct(StringComparer.Ordinal)];
		string kept = safety.Length == 0 ? lead : lead.TrimEnd() + " Also: " + string.Join(" ", safety);
		if (CallShapes.TryGetValue(contract.Name, out string? shape)) {
			kept = kept.TrimEnd() + " " + shape;
		}
		IReadOnlyList<ToolContractField> inputFields = TrimInputFields(contract);
		IReadOnlyList<ToolContractField> outputFields = TrimFields(contract.OutputContract?.Fields);
		bool fieldsTrimmed = !SameDescriptions(inputFields, contract.InputSchema?.Properties)
			|| !SameDescriptions(outputFields, contract.OutputContract?.Fields);
		int keptOfDescription = lead.Length + safety.Sum(sentence => sentence.Length);
		string note = BuildNote(description.Length, Math.Min(keptOfDescription, description.Length),
			contract.Examples?.Count ?? 0, fieldsTrimmed, CountParts(contract));
		return contract with {
			Description = note.Length == 0 ? kept : (kept.TrimEnd() + " " + note),
			InputSchema = contract.InputSchema is null ? null : contract.InputSchema with { Properties = inputFields },
			OutputContract = contract.OutputContract is null || contract.OutputContract.SameAs is not null
				? contract.OutputContract
				: contract.OutputContract with { Fields = outputFields },
			// Left out rather than written empty: a short contract's examples are always cut (the note says so), and an
			// empty list says nothing a missing member does not.
			Examples = null!,
			Aliases = NullIfEmpty(contract.Aliases),
			Defaults = NullIfEmpty(contract.Defaults),
			FallbackFlow = NullIfEmpty(contract.FallbackFlow),
			Deprecations = NullIfEmpty(contract.Deprecations),
			Detail = ShortDetail,
			FullContractBytes = fullBytes
		};
	}

	/// <summary>
	/// The longest prefix of <paramref name="description"/> that ends on a sentence boundary and is at most
	/// <paramref name="maxChars"/> long; a text already within the bound is returned whole. When even the
	/// first sentence is longer, the text is cut at the last word boundary inside the bound, with an ellipsis.
	/// </summary>
	/// <remarks>
	/// Sentence boundaries follow the compact index's rule (<see cref="ToolContractCatalog.FindSentenceEnd"/>):
	/// a period followed by whitespace, abbreviations such as <c>e.g.</c> excepted.
	/// </remarks>
	internal static string BuildLead(string description, int maxChars) {
		if (string.IsNullOrEmpty(description) || description.Length <= maxChars) {
			return description ?? string.Empty;
		}
		int cut = -1;
		int searchFrom = 0;
		while (true) {
			int sentenceEnd = ToolContractCatalog.FindSentenceEnd(description, searchFrom);
			if (sentenceEnd < 0 || sentenceEnd + 1 > maxChars) {
				break;
			}
			cut = sentenceEnd + 1;
			searchFrom = cut;
		}
		if (cut > 0) {
			return description[..cut];
		}
		return CutAtWord(description, 0, maxChars) + "…";
	}

	/// <summary>
	/// Every sentence of <paramref name="text"/> from <paramref name="startIndex"/> on that matches
	/// <see cref="SafetyDuty"/>, in order. A sentence longer than
	/// <see cref="MaxSafetySentenceChars"/> - the process-designer element reference runs for thousands of
	/// characters between two periods - is cut at word boundaries around its first marker.
	/// </summary>
	internal static IReadOnlyList<string> SafetySentences(string text, int startIndex) {
		List<string> sentences = [];
		if (string.IsNullOrEmpty(text) || startIndex >= text.Length) {
			return sentences;
		}
		int start = Math.Max(0, startIndex);
		while (start < text.Length) {
			int end = ToolContractCatalog.FindSentenceEnd(text, start);
			int stop = end < 0 ? text.Length : end + 1;
			string sentence = text[start..stop].Trim();
			Match marker = SafetyDuty.Match(sentence);
			if (marker.Success) {
				sentences.Add(sentence.Length <= MaxSafetySentenceChars ? sentence : AroundMarker(sentence, marker.Index));
			}
			start = stop;
		}
		return sentences;
	}

	/// <summary>
	/// Whether a <see cref="SafetyDuty"/> sentence STARTS inside the ordinary lead. Starts, not ends: the
	/// create-business-process warning opens after two ordinary sentences and runs past the ordinary lead, and a test on the ordinary
	/// lead's own text would miss it and drop the rest of the block.
	/// </summary>
	internal static bool OpensWithSafetyWarning(string description) {
		int start = 0;
		while (start < description.Length && start < MaxOrdinaryLeadChars) {
			int end = ToolContractCatalog.FindSentenceEnd(description, start);
			int stop = end < 0 ? description.Length : end + 1;
			if (SafetyDuty.IsMatch(description[start..stop])) {
				return true;
			}
			start = stop;
		}
		return false;
	}

	/// <summary>Serialized size of one value, in UTF-8 bytes, measured the way the budget is.</summary>
	internal static int MeasureBytes<T>(T value) =>
		Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(value));

	/// <summary>Whether <paramref name="detail"/> names <paramref name="expected"/>, ignoring case and padding.</summary>
	internal static bool IsDetail(string? detail, string expected) =>
		string.Equals(detail?.Trim(), expected, StringComparison.OrdinalIgnoreCase);

	private static ToolContractDefinition WithoutEmptyLists(ToolContractDefinition contract) => contract with {
		Examples = NullIfEmpty(contract.Examples),
		Aliases = NullIfEmpty(contract.Aliases),
		Defaults = NullIfEmpty(contract.Defaults),
		FallbackFlow = NullIfEmpty(contract.FallbackFlow),
		Deprecations = NullIfEmpty(contract.Deprecations)
	};

	private static IReadOnlyList<T> NullIfEmpty<T>(IReadOnlyList<T>? list) => list is { Count: > 0 } ? list : null!;

	private static bool IsShort(ToolContractDefinition contract) =>
		string.Equals(contract.Detail, ShortDetail, StringComparison.Ordinal);

	private static IReadOnlyList<ToolContractField> TrimFields(IReadOnlyList<ToolContractField>? fields) =>
		fields is null
			? []
			: fields.Select(field => field with { Description = TrimFieldDescription(field.Description) }).ToArray();

	/// <summary>
	/// Trims the input fields like <see cref="TrimFields"/>, and gives each object or array field whose description
	/// was cut one example of its value (<see cref="FindFieldExample"/>).
	/// </summary>
	/// <remarks>
	/// A cut field keeps only its first sentence, and for a structured field that sentence names the field without
	/// its shape: odata-read's <c>filters</c> came back as "Structured filter." while the shape lived only in the
	/// examples the short form drops, so a caller that read the short contract guessed
	/// <c>{"all": [{"column": ..., "operator": ...}]}</c>. One compact example is the shape in the fewest bytes.
	/// A tool with a <see cref="CallShapes"/> entry is skipped - its shape block already describes every nested
	/// field - and a scalar field needs no example: its type says it all.
	/// </remarks>
	private static IReadOnlyList<ToolContractField> TrimInputFields(ToolContractDefinition contract) {
		IReadOnlyList<ToolContractField>? fields = contract.InputSchema?.Properties;
		if (fields is null) {
			return [];
		}
		bool hasCallShape = CallShapes.ContainsKey(contract.Name);
		return fields.Select(field => {
			string trimmed = TrimFieldDescription(field.Description);
			if (hasCallShape || !IsStructuredType(field.Type)
				|| string.Equals(trimmed, field.Description ?? string.Empty, StringComparison.Ordinal)
				|| trimmed.Contains(FieldExampleMarker, StringComparison.Ordinal)
				|| FindFieldExample(field, contract.Examples) is not { } example) {
				return field with { Description = trimmed };
			}
			return field with { Description = $"{trimmed} {FieldExampleMarker} {example}" };
		}).ToArray();
	}

	private static bool IsStructuredType(string? type) =>
		type is not null && (type.StartsWith("object", StringComparison.OrdinalIgnoreCase)
			|| type.StartsWith("array", StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// The JSON value that follows the field description's own <c>Example:</c> marker, as compact JSON, when it
	/// parses and fits within <see cref="MaxFieldExampleChars"/>; otherwise the field's value in the first contract
	/// example that carries one within the bound; otherwise <see langword="null"/>.
	/// </summary>
	/// <remarks>
	/// The field's own example comes first: it was written for the field (odata-read's teaches the Account/Id
	/// navigation path for a lookup), while a contract example is written for a call scenario and its order in the
	/// list is incidental, so reordering the examples must not change the short form. The description's example
	/// is read as ONE JSON value, not up to the next sentence end: a period inside a string value
	/// (<c>{"Name":"Acme Inc. Ltd"}</c>) would otherwise cut it, and an example with no period after it would carry
	/// the following prose along. Text that does not parse as JSON gives no example.
	/// </remarks>
	internal static string? FindFieldExample(ToolContractField field, IReadOnlyList<ToolContractExample>? examples) {
		string description = field.Description ?? string.Empty;
		int marker = description.IndexOf(FieldExampleMarker, StringComparison.Ordinal);
		if (marker >= 0
			&& ReadJsonValue(description[(marker + FieldExampleMarker.Length)..]) is { Length: > 0 and <= MaxFieldExampleChars } own) {
			return own;
		}
		return (examples ?? [])
			.Select(example => example.Arguments)
			.Where(arguments => arguments is not null)
			.Select(arguments => arguments.TryGetValue(field.Name, out object? value) ? value : null)
			.Where(value => value is not null)
			.Select(value => JsonSerializer.Serialize(value, FieldExampleJsonOptions))
			.FirstOrDefault(json => json.Length <= MaxFieldExampleChars);
	}

	/// <summary>
	/// The first JSON value in <paramref name="text"/>, re-serialized compactly, or <see langword="null"/> when the
	/// text does not start with one.
	/// </summary>
	private static string? ReadJsonValue(string text) {
		Utf8JsonReader reader = new(Encoding.UTF8.GetBytes(text.TrimStart()), new JsonReaderOptions {
			CommentHandling = JsonCommentHandling.Skip
		});
		try {
			if (!JsonDocument.TryParseValue(ref reader, out JsonDocument? document)) {
				return null;
			}
			using (document) {
				return JsonSerializer.Serialize(document.RootElement, FieldExampleJsonOptions);
			}
		}
		catch (JsonException) {
			return null;
		}
	}

	/// <summary>
	/// A field description that states a safety duty is kept WHOLE; any other is cut to its first real
	/// sentence - a leading label such as "Optional." or "Optional, default true." (<see cref="LeadingLabel"/>)
	/// does not count as one, since a field cut to its label says nothing about what the field is. The label is
	/// kept in front of that sentence, and the sentence alone is cut to fit, so a long one cannot leave the
	/// label as the whole description.
	/// </summary>
	private static string TrimFieldDescription(string? text) {
		if (string.IsNullOrEmpty(text) || SafetyDuty.IsMatch(text) || FieldDuty.IsMatch(text)) {
			return text ?? string.Empty;
		}
		string label = LeadingLabel.Match(text).Value;
		int end = ToolContractCatalog.FindSentenceEnd(text, label.Length);
		string sentence = end >= 0 ? text[label.Length..(end + 1)] : text[label.Length..];
		return label + BuildLead(sentence, Math.Max(0, MaxFieldDescriptionChars - label.Length));
	}

	/// <summary>
	/// A field description's leading label - "Optional.", "Required." or "Optional, default true." - with the
	/// space after it.
	/// </summary>
	private static readonly Regex LeadingLabel = new(@"^\s*(Optional|Required)(,\s*default\s+[^.\s]+)?\.\s+",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	/// <summary>
	/// The part of a run-on sentence that carries its marker: from a word boundary at most half the cap
	/// before the marker, to the end of the marker's clause - the first <c>;</c> after it - or, when the
	/// clause runs past the cap, the last word boundary inside it. Ellipses mark each cut side.
	/// </summary>
	/// <remarks>
	/// Only a sentence longer than <see cref="MaxSafetySentenceChars"/> gets here, and in the catalog that is
	/// an operation list whose items are separated by semicolons, so the clause end is where the duty ends.
	/// A closing parenthesis is deliberately NOT a clause end: "get an explicit yes (the edit request is not
	/// one)" keeps its qualifier.
	/// </remarks>
	private static string AroundMarker(string sentence, int markerIndex) {
		int from = Math.Max(0, markerIndex - (MaxSafetySentenceChars / 2));
		if (from > 0) {
			int space = sentence.IndexOf(' ', from);
			from = space < 0 || space > markerIndex ? from : space + 1;
		}
		int clauseEnd = sentence.IndexOf(';', markerIndex);
		string window = clauseEnd >= 0 && clauseEnd + 1 - from <= MaxSafetySentenceChars
			? sentence[from..(clauseEnd + 1)]
			: CutAtWord(sentence, from, MaxSafetySentenceChars);
		return (from > 0 ? "…" : string.Empty) + window + (from + window.Length < sentence.Length ? "…" : string.Empty);
	}

	private static string CutAtWord(string text, int from, int maxChars) {
		if (text.Length - from <= maxChars) {
			return text[from..];
		}
		int wordEnd = text.LastIndexOf(' ', from + maxChars - 1, maxChars);
		return (wordEnd > from ? text[from..wordEnd] : text.Substring(from, maxChars - 1)).TrimEnd();
	}

	private static bool SameDescriptions(IReadOnlyList<ToolContractField> trimmed,
		IReadOnlyList<ToolContractField>? original) =>
		original is null || trimmed.Select(field => field.Description)
			.SequenceEqual(original.Select(field => field.Description ?? string.Empty));

	private static string BuildNote(int descriptionChars, int keptChars, int omittedExamples, bool fieldsTrimmed,
		int fullParts) {
		List<string> omitted = [];
		if (keptChars < descriptionChars) {
			omitted.Add($"{descriptionChars - keptChars} description chars");
		}
		if (omittedExamples > 0) {
			omitted.Add(omittedExamples == 1 ? "the example" : $"{omittedExamples} examples");
		}
		if (fieldsTrimmed) {
			omitted.Add("field detail");
		}
		if (omitted.Count == 0) {
			return string.Empty;
		}
		// Every byte here is paid once per short contract in a fitted reply, and the contract's own detail="short"
		// already says it is short; a quoted value also costs twelve bytes more under the escaping encoder.
		// ENG-108230: a contract too large for one reply even alone comes back short from detail=full as well, so its
		// note names the pages that do carry all of it instead of sending the caller round that loop.
		string whole = fullParts > 1 ? $"detail=full part=1..{fullParts}" : "detail=full";
		return $"[Marked sentences kept; cut {string.Join(", ", omitted)}; {whole} has all.]";
	}
}
