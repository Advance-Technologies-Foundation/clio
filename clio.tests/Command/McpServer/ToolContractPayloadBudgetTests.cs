using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Byte/character ratchets over the <c>get-tool-contract</c> payloads, the discovery and contract
/// surface for every NON-resident tool.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="McpProfileGatingTests"/> ratchets <c>tools/list</c>, the payload every session pays for.
/// It says nothing about <c>get-tool-contract</c>, which is what a long-tail tool actually costs: the
/// compact index on discovery, then one tool's full contract on demand. That surface had no bound at
/// all, and ENG-96389 measured the consequence — the four ProcessDesigner descriptions grew roughly
/// 2.3x in twelve days with nothing to notice. (A character total is deliberately not quoted here: it
/// moves with every unrelated edit to any of the four and would be stale before the next reader.)
/// </para>
/// <para>
/// These ratchets do not shrink anything. They make growth a decision defended at review — raising a
/// ceiling here is the moment to ask whether the text belongs in a <c>[Description]</c> at all — rather
/// than an accident nobody measures. The ceilings follow the <see cref="McpProfileGatingTests"/>
/// convention when one has to move: re-pin to the MEASURED size rounded up to the next 256 bytes, never
/// to the next whole kilobyte, so the ratchet keeps ratcheting instead of handing the surface silent
/// room. All of them measure the DEFAULT surface (every feature-gated type off, matching a fresh install),
/// for the same reason that fixture does.
/// </para>
/// <para>
/// ONE deliberate deviation, called out here so the two constants below are not silently inconsistent
/// under identical-looking arithmetic: <c>MaxCompactIndexSerializedBytes</c> takes a larger slack than
/// the next-256 step. The convention was written for <c>tools/list</c>, a curated ~20-tool resident set
/// that changes rarely, and it is right there. The compact index instead covers every one of the ~130
/// long-tail tools and grows by TOOL COUNT — at the next-256 step it would have 93 bytes of headroom,
/// so the very next tool anyone adds fails it, and a ratchet that fires on every routine addition stops
/// being read and starts being bumped. It is pinned at roughly three tools of slack instead, which is
/// the smallest amount that still distinguishes sustained catalog growth from one ordinary addition.
/// <c>MaxToolContractDescriptionChars</c> follows the convention unchanged: prose growth is exactly
/// what a tight ceiling should catch.
/// </para>
/// </remarks>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class ToolContractPayloadBudgetTests {

	// Compact-index ceiling. The index is the ONE get-tool-contract payload with a fixed size: every
	// registered tool contributes a name, a <=120-char purpose and its safety/availability flags, whether
	// or not the agent ever calls it, so this ceiling grows by TOOL COUNT (roughly 180-200 bytes each)
	// rather than by description bulk. Measured 43660 bytes on the DEFAULT surface at 14e2dd5a9 plus
	// this branch's round-2 fixes — already 32% above the entire 33024-byte tools/list budget, which is
	// worth knowing but is NOT this ratchet's business to fix: ENG-96389 §3 measured that relocating
	// description content into guidance articles is token-NEGATIVE beyond 1.3 articles, so the index is
	// pinned where it stands.
	// Registration and Classic parameter-page discovery add two independent long-tail tools.
	// The combined default index measures 44986 bytes; round to the next 256-byte step (45056).
	// Re-pinned deliberately for issue #1221: odata-read-to-file is one more long-tail tool, and one more
	// tool is exactly what this ceiling is defined to grow by. Measured 45223 bytes on the default surface
	// with it registered - 237 bytes for its index entry, which is one entry's worth and nothing else: the
	// index carries only the FIRST SENTENCE of a description (BuildPurpose), so the sentences this branch
	// adds to odata-read's own [Description] cost the index nothing. Next 256-byte step is 45312 (177).
	// Re-pinned for ENG-90576: localize-page is one more long-tail tool. Measured 45442 bytes on the
	// default surface with it registered (130 bytes for its index entry); next 256-byte step is 45568 (178).
	// Re-pinned for ENG-101592: execute-esq-to-file, get-component-info-to-file, get-request-info-to-file and
	// list-entity-client-schemas-to-file are four more long-tail tools. Measured 46392 bytes on the default
	// surface with them registered (824 bytes, about 206 per index entry); next 256-byte step is 46592 (182).
	// ENG-101352 adds create-package, one more long-tail tool: measured 46567 bytes (175 for its index
	// entry), still inside the 46592-byte step, so the ceiling does not move.
	// Re-pinned for ENG-94638: get-mobile-page-conversion-guide went GA, so the converter is no longer
	// gated off the default surface and its index entry is now paid by every discovery call. Measured
	// 46788 bytes with it ungated and carrying a curated contract (221 for its index entry, which includes
	// contract-available flipping to true and the curated purpose replacing the reflected one); next
	// 256-byte step is 46848 (183). The tool stays long-tail on purpose - it is NOT in
	// McpCoreToolProfile.CoreToolTypes - so that entry is the whole per-session cost of the un-gate.
	// Re-pinned for ENG-99741: set-object-rights and get-object-rights are two more long-tail tools. Measured 47257
	// bytes on the default surface with them registered as well (469 bytes for the two); next 256-byte step is
	// 47360 (185).
	// Re-pinned for ENG-103017: place-section-in-workplace is one more long-tail tool with a curated contract.
	// Measured 47495 bytes with it registered (238 for its index entry); next 256-byte step is 47616 (186).
	// Re-pinned for ENG-103024: trigger-smoke is one more long-tail tool on top of that (about 190 for its index
	// entry); next 256-byte step is 47872 (187).
	// Re-pinned for ENG-103032: page-smoke is one more long-tail tool with a curated contract. Measured 47786 bytes
	// without it and 47973 with it (186 bytes for its index entry, shorter than trigger-smoke's 223), 101 over the
	// 47872 ceiling; next 256-byte step is 48128 (188). Marking it destructive in review made its object entry one
	// byte shorter ("true" vs "false") and its line-index entry three bytes longer ("(D)"); both ceilings still hold.
	// Serialization uses the default JSON encoder,
	// which escapes non-ASCII (a purpose ellipsis is written as a 6-byte escape), so it over-counts the real
	// UTF-8 wire size — conservative, which is the safe direction for a ceiling.
	// Since ENG-102796 this ceiling covers the OBJECT index, which a no-names call returns only for
	// detail=index-entries (ClioRing asks for it); the default reply is the line index below.
	// Re-pinned for ENG-100406 after merging master: set-default-record-rights and apply-default-record-rights are
	// two more long-tail tools. Measured 48483 bytes with them registered (355 over 48128); next 256-byte step is
	// 48640 (190).
	// Re-pinned for ENG-101678: get-entity-connections and update-entity-connections are two more long-tail tools.
	// Measured 48990 bytes with them registered (350 over 48640); next 256-byte step is 49152 (192).
	// Re-pinned for ENG-104665: upload-file is one more long-tail tool. Measured 49214 bytes with it registered
	// (62 over 49152); next 256-byte step is 49408 (193).
	// Re-pinned for ENG-105681: get-page-modal-size and set-page-modal-size are two more long-tail tools. Measured
	// 49486 bytes with them registered (78 over 49408), after shortening their first sentences so the line index
	// below still fits; next 256-byte step is 49664 (194).
	// Re-pinned for ENG-105475: register-, list-, describe-, modify-web-service and test-web-service-method are five
	// more long-tail tools. Measured 50352 bytes with them registered (944 over 49408); next 256-byte step is 50432 (197).
	// Merged with ENG-105681 on the ENG-105475 branch: with both sets registered and the web service tools'
	// first sentences shortened for the line index, under 50176 (196).
	// Re-pinned for ENG-105556: create-dynamic-case is one more long-tail tool. Measured 50380 bytes with it on top
	// of the web service and page-modal-size tools (204 over 50176); next 256-byte step is 50432 (197).
	// Re-pinned for ENG-105475 slice C: read-wsdl is one more long-tail tool. Measured 50250 bytes with it registered
	// (74 over 50176); next 256-byte step is 50432 (197).
	// Merged with ENG-105556 on the ENG-105475 slice C branch: read-wsdl and create-dynamic-case together measured
	// 50480 bytes (48 over 50432); next 256-byte step is 50688 (198).
	private const int MaxCompactIndexSerializedBytes = 198 * 256;

	// Line-index ceiling (ENG-102796). The default no-names reply renders each index entry as ONE line,
	// "name (R)(D) [aka ...]: purpose" with the purpose cut to 48 characters, plus a legend - because the object
	// index above is ~47 KB and Copilot CLI spills any tool result past ~20 KB to a file the agent then reads
	// back in pieces, which it did 15 times in one CAADT release build. Unlike the object index, this ceiling
	// has a hard upper bound: the inline reply budget (ToolContractShortForm.InlineReplyBudgetBytes). It follows the next-256 convention rather than the object index's
	// three-tools-of-slack deviation: a new tool already re-pins that ceiling, so this one moving with it adds no
	// review, and every re-pin is then a moment to read the distance left to that limit. Measured 17636
	// bytes for 228 tools on the default surface (about 75 bytes a line; 216 of the 228 purposes are cut); next
	// 256-byte step is 17664 (69). The same reply is 16871 bytes on the wire, where the MCP result encoder writes
	// the ellipsis and the legend's quotes unescaped - so the spill line is about 30 tools away for an agent
	// (2129 bytes at ~72 a line) and about 18 for this conservative measure.
	//
	// Re-pinned to 70 * 256 = 17920 before the first release, by a legend sentence rather than a tool: the review
	// found that "(D) = destructive" read as "a line without (D) is read-only", which install-gate and reg-web-app
	// (destructive=false, both write) contradict, so the legend now says a line without (D) can still write.
	// Measured 17675 for the same 228 tools; the reply on the wire stays about 2 KB under the spill line.
	//
	// Re-pinned for ENG-100406: set-default-record-rights and apply-default-record-rights add two lines. Measured
	// 18075 bytes (155 over 17920); next 256-byte step is 18176 (71), still under the 19000-byte spill line.
	//
	// Re-pinned for ENG-101678: get-entity-connections and update-entity-connections add two lines. Measured
	// 18244 bytes (68 over 18176); next 256-byte step is 18432 (72), 568 bytes under the 19000-byte spill line.
	//
	// Re-pinned for ENG-105475: the five web service tools add five lines. Measured 18688 bytes (256 over 18432),
	// exactly the next 256-byte step 18688 (73), 312 bytes under the 19000-byte spill line: the next re-pin past
	// it has to shorten the legend or the purpose cut instead.
	// Merged with ENG-105681 (two more lines): the web service tools' first sentences were shortened to stay
	// within 18688 instead of raising it.
	// ENG-105556 (create-dynamic-case, one more line) measured 18767 (79 over). As the note above asks, the legend
	// paid for it instead of the ceiling: its last sentence, which repeated get-tool-contract's own description,
	// is gone.
	// ENG-105475 slice C (read-wsdl, one more line): measured 18709, 21 over, on a branch where the legend still had the
	// last sentence ENG-105556 later dropped. Paid by the legend then, not by a raise; of that payment only "characters"
	// -> "chars" is still in the legend, and the tool's purpose is the short "Reads a WSDL.".
	// Merged with ENG-105556 on the ENG-105475 slice C branch: both lines together measured 18696, 8 over, after
	// ENG-105556 dropped the legend's last sentence. Paid by the legend again: "One line per tool:" became
	// "Each line:" and "it may delete" became "may delete". The resident sentence is unchanged.
	// read-wsdl's line made findable ("Reads a WSDL." -> "Reads a SOAP WSDL.", +5 bytes; an agent on a stand never
	// reached the tool): paid by the legend's "[aka deprecated names]" -> "[aka old names]".
	// ENG-106378 (describe-dynamic-case and modify-dynamic-case, two more lines) measured 18826 (138 over). Other
	// long-tail tools' purpose lines paid for them, not the ceiling: first sentences that the 48-character cut
	// truncated were shortened to fit it, their qualifier ("on a registered environment", the designer service)
	// left to the environment-name argument or moved to the next sentence - list-themes, clear-themes-cache,
	// delete-theme, create-workspace, create-package, generate-process-model, create-schema,
	// create-client-unit-schema, update-schema, update-sql-schema, remove-package-dependency, unlock-for-hotfix,
	// install-sql-schema, delete-app and enable-knowledge-source. Measured 18686, 2 bytes under this ceiling; the
	// same cut kept the object index above at 50172, under its 50432 without a re-pin. Merged with ENG-105475's
	// read-wsdl line it measured 18695, 7 over: describe-dynamic-case's own first sentence paid, shortened under the
	// 48-character cut ("Reads a dynamic case (DCM), read-only.").
	// mcp-tool-facts: create-user-task gained (D), a destroy whose hint said otherwise (it loads every file-system
	// package into the database). Paid ahead by the legend: "A tool without (R) is called through clio-run" ->
	// "Without (R), call it via clio-run", 12 bytes for the marker's 3.
	// delete-data-binding-db, one more long-tail tool and so one more line: measured 18743 with the purpose
	// "Deletes a binding, keeps its records." (the shortest that still tells it from remove-data-binding-row-db,
	// which deletes the record), 55 over. Paid by the legend, as the 73-step note above requires: "cut to 48 chars"
	// -> "max 48 chars"; "it is in tools/list, call it directly, never through clio-run" -> "call it directly"
	// (the next sentence names clio-run for the other lines); "Without (R), call it via clio-run" -> "No (R): call
	// via clio-run". The resident sentence the toolkit mirrors and the (D) sentence are unchanged.
	// get-column-rights, one more long-tail tool and line: measured 18733 with the purpose "Reads column
	// permissions.", 45 over. Paid by its object-rights siblings, whose first sentences the 48-character cut
	// truncated: get-object-rights -> "Reads object permissions.", set-object-rights -> "Changes object
	// permissions."; the rest of each old first sentence is now their second. Measured 18681, 7 under; the object
	// index above measured 50334, under its ceiling without a re-pin.
	// set-column-rights, one more line with the purpose "Changes column permissions.": measured 18734, 46 over. Paid by
	// its default-record-rights siblings, whose first sentences the cut truncated: set-default-record-rights ->
	// "Changes default record rules.", apply-default-record-rights -> "Applies default record rules."; the rest of each
	// old first sentence is now their second. Measured 18684, 4 under; the object index above measured 50238.
	// modify-dynamic-case-as-new-version and set-active-dynamic-case-version, two more lines, measured 18838 (150
	// over). Paid by the process-designer and dynamic-case lines, whose first sentences the 48-character cut
	// truncated or which could say the same in fewer words; the rest of each old first sentence is now its second:
	// create-dynamic-case, describe-dynamic-case, describe-business-process, list-user-tasks,
	// modify-business-process-as-new-version, set-active-business-process-version and validate-process-graph.
	// Measured 18685, 3 under; the object index above measured 49998, under its ceiling without a re-pin.
	// delete-pkg-remote (issue #1784), one more long-tail tool and line: measured 18755 with the purpose
	// "Deletes a package from a Creatio environment.", 67 over. Paid by the legend, as the 73-step note above
	// requires: the clio-run call shape {"command","args"} is gone (discoverable from clio-run's own contract)
	// and "may delete or overwrite data" -> "may delete or overwrite"; the tool's purpose is the short
	// "Deletes a package." (its name already says pkg and remote). The resident sentence the toolkit mirrors
	// and the (D) sentence are unchanged. Both payments together: measured 18650, 38 under; the object index
	// grows by the one new entry, still under its ceiling without a re-pin.
	// ENG-108230: that ceiling, 73 * 256 = 18 688 with the default encoder, sat above the inline reply budget it is
	// bounded by, so it is now measured as the reply is written (McpResultSize, the size the agent receives): 17 948
	// bytes, re-pinned per the next-256 convention to 71 * 256 = 18 176 - under the 18 432-byte budget.
	private const int MaxToolIndexSerializedBytes = 71 * 256;

	// ENG-108230 retired two ceilings that sat ABOVE the inline reply budget and let a reply through that Copilot CLI
	// writes to a file: MaxToolContractSerializedBytes (137 * 256 = 35 072 bytes for ONE detail=full contract, which the
	// three process-designer contracts filled to within 30 bytes) and MaxInlineWireReplyBytes (19 000 bytes on the wire
	// for the seven-process-contract bundle, the ENG-102797 trade that let Fit stop ~1.2 KB over its own budget). Their
	// histories - which text each ticket swapped out to pay for its own - are in git (ToolContractPayloadBudgetTests.cs
	// before ENG-108230) and in the knowledge record about fitting. Every get-tool-contract named lookup is now held to
	// ToolContractShortForm.InlineReplyBudgetBytes, measured both the way Fit measures it (default encoder) and as it is
	// written on the wire (McpResultSize), whatever the detail and however many tools are named.
	//
	// What still ratchets the size of a FULL contract is its page count: a contract over the budget is served by
	// detail=full with part, page by page (ToolContractShortForm.Paginate), and no contract may need more than this many
	// pages. Measured on 2026-11-30: create-, modify- and describe-business-process and create-entity-, create-page- and
	// update-entity-business-rules take 2 pages each; the largest, create-business-process, has about 1.5 KB of room on
	// its second page. A contract that grows into a third page fails here: shorten it - the order to cut in is in the
	// knowledge record - rather than raise this.
	private const int MaxFullContractParts = 2;

	[Test]
	[Category("Unit")]
	[Description("The compact discovery index returned by a no-arguments get-tool-contract call - one line per tool plus the legend - stays within its byte budget, which sits below the size at which an agent CLI spills a tool result to a file.")]
	public void GetToolContracts_ShouldKeepCompactIndexSerializedSizeWithinBudget_WhenCalledWithoutToolNames() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse response = tool.GetToolContracts();
		long payloadBytes = McpResultSize.Of(response);

		// Assert
		response.ToolIndex.Should().NotBeNullOrEmpty(
			because: "a no-arguments call is the discovery entry point and must answer with the compact index");
		payloadBytes.Should().BeLessThanOrEqualTo(MaxToolIndexSerializedBytes,
			because: $"the line index is paid on every discovery call, and every session makes one; measured {payloadBytes} bytes as written against the {MaxToolIndexSerializedBytes}-byte ceiling. Past {ToolContractShortForm.InlineReplyBudgetBytes} bytes it spills to a file in an agent CLI - shorten the purpose cut or the legend before raising this");
		MaxToolIndexSerializedBytes.Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "a ceiling raised past the inline budget would let the index grow back into the read-back it was cut to remove");
	}

	[Test]
	[Category("Unit")]
	[Description("The object index returned for detail=index-entries - the shape ClioRing parses - stays within its byte budget, ratcheting the per-tool flags it carries.")]
	public void GetToolContracts_ShouldKeepIndexEntriesSerializedSizeWithinBudget_WhenDetailIsIndexEntries() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse response = tool.GetToolContracts(
			new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail));
		int payloadBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(response));

		// Assert
		response.Index.Should().NotBeNullOrEmpty(
			because: "detail=index-entries must answer with the per-tool objects");
		payloadBytes.Should().BeLessThanOrEqualTo(MaxCompactIndexSerializedBytes,
			because: $"the object index grows by tool count like the line index does; measured {payloadBytes} bytes against the {MaxCompactIndexSerializedBytes}-byte ceiling");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: a detail=full lookup of EVERY indexed tool, one call each, fits the inline reply budget - as Fit measures it and as it is written - and is never the short form: either the complete contract, or part 1/N of it with a notice spelling the next call, whose parts each fit, join into the complete contract, and number at most MaxFullContractParts. No tool is exempt.")]
	public void GetToolContracts_ShouldFitEveryFullLookupInline_CompleteOrPaged_WhenEveryIndexedToolIsNamed() {
		// Arrange
		// Every tool is resolved BY NAME, one call each, exactly as an agent reaches a long-tail tool. (A no-names
		// detail=full is not the same request - it answers from CanonicalToolNames, the curated catalog only.)
		// get-tool-contract is absent from the index by design but has a contract of its own, so it is named too.
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] toolNames = [.. (tool.GetToolContracts(new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail)).Index ?? [])
			.Select(entry => entry.Name), ToolContractGetTool.ToolName];

		// Act
		(string Name, ToolContractGetResponse Reply)[] replies = [.. toolNames.Select(name => (name,
			tool.GetToolContracts(new ToolContractGetArgs([name], ToolContractShortForm.FullDetail))))];
		string[] overBudget = [.. replies.Where(entry => !WithinBudget(entry.Reply))
			.Select(entry => $"{entry.Name} {ToolContractShortForm.MeasureBytes(entry.Reply)}B")];
		string[] shortened = [.. replies
			.Where(entry => entry.Reply.Tools?.SingleOrDefault()?.Detail == ToolContractShortForm.ShortDetail)
			.Select(entry => entry.Name)];
		(string Name, ToolContractGetResponse Reply)[] paged = [.. replies
			.Where(entry => entry.Reply.Tools?.SingleOrDefault()?.Part is not null)];
		List<string> badPages = [];
		foreach ((string name, ToolContractGetResponse reply) in paged) {
			string marker = reply.Tools!.Single().Part!;
			int parts = int.Parse(marker.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture);
			if (!marker.StartsWith("1/", StringComparison.Ordinal) || parts < 2 || parts > MaxFullContractParts) {
				badPages.Add($"{name}: detail=full answered part {marker}");
				continue;
			}
			ToolContractGetResponse[] pages = [.. Enumerable.Range(1, parts).Select(part =>
				tool.GetToolContracts(new ToolContractGetArgs([name], ToolContractShortForm.FullDetail, part)))];
			badPages.AddRange(pages.Where(page => !WithinBudget(page))
				.Select(page => $"{name} part {page.Tools?.SingleOrDefault()?.Part}: {ToolContractShortForm.MeasureBytes(page)}B"));
			badPages.AddRange(pages.Select((page, index) => (page, part: index + 1))
				.Where(entry => entry.page.Notice != ToolContractShortForm.BuildPartNotice(name, entry.part, parts))
				.Select(entry => $"{name} part {entry.part}: notice is '{entry.page.Notice}'"));
			ToolContractDefinition joined = ToolContractCompleteReader.Join([.. pages.Select(page => page.Tools!.Single())]);
			ToolContractDefinition shortForm = tool.GetToolContracts(new ToolContractGetArgs([name])).Tools!.Single();
			if (ToolContractShortForm.MeasureBytes(joined) != shortForm.FullContractBytes) {
				badPages.Add($"{name}: parts join to {ToolContractShortForm.MeasureBytes(joined)}B, "
					+ $"the short form's full-contract-bytes says {shortForm.FullContractBytes}B");
			}
			if (PartsNamedBy(shortForm) != parts) {
				badPages.Add($"{name}: the short form's note names {PartsNamedBy(shortForm)} parts, detail=full serves {parts}");
			}
		}

		// Assert
		toolNames.Should().NotBeEmpty(
			because: "the compact index enumerates every tool this guard has to cover");
		// GetToolContracts catches every exception and answers Success:false with Tools left null, so a contract that
		// blows up would drop out of the guard below. (get-tool-contract itself is absent from the index by design.)
		replies.Should().OnlyContain(entry => entry.Reply.Tools != null && entry.Reply.Tools.Count == 1,
			because: "a name the compact index advertises whose contract does not resolve would escape the guard");
		overBudget.Should().BeEmpty(
			because: $"no detail=full reply may exceed {ToolContractShortForm.InlineReplyBudgetBytes} bytes, the size "
				+ "below which Copilot CLI passes a tool reply inline instead of writing it to a file");
		shortened.Should().BeEmpty(
			because: "an explicit detail=full of ONE tool is the full contract - whole or as part 1/N - never its short "
				+ "form: the short form of an explicit full cost one extra request, or went unnoticed (CAADT 16385358)");
		badPages.Should().BeEmpty(
			because: "a contract too large for one reply is served part by part, each part inline with the call that "
				+ $"returns the next, the parts together the whole contract, in at most {MaxFullContractParts} parts - "
				+ "shorten a contract that needs more");
		paged.Should().NotBeEmpty(
			because: "anti-vacuity: the process-designer contracts are ~35 KB in full, so the paged shape is exercised");
	}

	[TestCase(null)]
	[TestCase(ToolContractShortForm.FullDetail)]
	[TestCase(ToolContractShortForm.ShortDetail)]
	[Category("Unit")]
	[Description("ENG-108230: ONE call naming every indexed tool - the largest bundle there is; Copilot asked for up to 96.5 KB of contracts in one call - fits the inline reply budget for every detail, and every name is either returned or listed in omitted, in request order, with a notice; nothing is dropped silently.")]
	public void GetToolContracts_ShouldFitTheWholeCatalogInOneCall_ForEveryDetail(string? detail) {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] toolNames = (tool.GetToolContracts(new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail)).Index ?? [])
			.Select(entry => entry.Name)
			.ToArray();

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs(toolNames, detail));

		// Assert
		WithinBudget(reply).Should().BeTrue(
			because: $"measured {ToolContractShortForm.MeasureBytes(reply)} bytes (Fit) and {McpResultSize.Of(reply)} "
				+ $"bytes as written against {ToolContractShortForm.InlineReplyBudgetBytes}");
		reply.Tools!.Select(contract => contract.Name).Concat(reply.Omitted ?? []).Should().BeEquivalentTo(toolNames,
			because: "a contract that does not fit is named in omitted, never dropped");
		reply.Tools!.Select(contract => contract.Name).Should().Equal(
			toolNames.Where(name => reply.Tools!.Any(contract => contract.Name == name)),
			because: "the returned contracts keep the request order");
		reply.Omitted.Should().Equal(toolNames.Where(name => reply.Omitted!.Contains(name)),
			because: "the omitted names keep the request order too");
		reply.Omitted.Should().NotBeNullOrEmpty(because: "anti-vacuity: the whole catalog does not fit one reply");
		reply.Notice.Should().Contain(reply.Omitted![0], because: "the notice names what was left out and how to get it");
	}

	[TestCase(null)]
	[TestCase(ToolContractShortForm.ShortDetail)]
	[Category("Unit")]
	[Description("A default (or detail=short) named lookup of ANY single tool fits one inline reply (ENG-100154), measured as Fit measures it and as it is written (ENG-108230), so reading a contract is one turn and never a spill to a file that the agent then greps back in pieces. No tool is exempt.")]
	public void GetToolContracts_ShouldFitEverySingleToolLookupInline_WhenDetailIsOmittedOrShort(string? detail) {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] toolNames = (tool.GetToolContracts(new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail)).Index ?? []).Select(entry => entry.Name).ToArray();

		// Act
		(string Name, ToolContractGetResponse Reply)[] replies = [.. toolNames
			.Select(name => (name, tool.GetToolContracts(new ToolContractGetArgs([name], detail))))];

		// Assert
		toolNames.Should().NotBeEmpty(because: "the compact index enumerates every tool this guard has to cover");
		replies.Where(entry => !WithinBudget(entry.Reply))
			.Select(entry => $"{entry.Name} {ToolContractShortForm.MeasureBytes(entry.Reply)}B")
			.Should().BeEmpty(
				because: $"a single lookup must fit {ToolContractShortForm.InlineReplyBudgetBytes} bytes; a tool "
					+ "listed here does not fit even in its short form, so its short form keeps too much");
		replies.Where(entry => entry.Reply.Tools?.SingleOrDefault()?.Detail is not null).Should().NotBeEmpty(
			because: "anti-vacuity: at least the process-designer contracts are far over the budget in full, so a "
				+ "run in which nothing came back short did not exercise the fitting at all");
	}

	// update-page is returned whole only while its reply fits InlineReplyBudgetBytes. Over it, every field
	// description is cut to its first sentence, and update-page tests that read deeper field text (for example
	// ToolContractGet_Should_Declare_Warnings_In_UpdatePage_Output_Envelope) fail in an unrelated PR. GitHub #1880
	// left 67 bytes of margin; this guard keeps at least UpdatePageContractHeadroomBytes, so the next field or
	// wording change has to shorten something on purpose.
	private const int UpdatePageContractHeadroomBytes = 512;

	[Test]
	[Category("Unit")]
	[Description("A default update-page lookup comes back whole with at least 512 bytes under the inline reply budget, so a small contract edit does not silently switch it to the short form (GitHub #1880 review).")]
	public void GetToolContracts_ShouldKeepHeadroomUnderTheInlineBudget_ForUpdatePage() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName]));
		int bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(reply));

		// Assert
		reply.Tools!.Single().Detail.Should().BeNull(
			because: "the update-page contract must come back whole; a short form drops the field text agents rely on");
		bytes.Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes - UpdatePageContractHeadroomBytes,
			because: $"the update-page reply is {bytes} bytes; keep at least {UpdatePageContractHeadroomBytes} bytes under "
				+ $"the {ToolContractShortForm.InlineReplyBudgetBytes}-byte budget, and shorten a description (appendProjection "
				+ "is the largest) rather than lower this margin");
	}

	[TestCase(null)]
	[TestCase(ToolContractShortForm.FullDetail)]
	[TestCase(ToolContractShortForm.ShortDetail)]
	[Category("Unit")]
	[Description("The request measured in the CAADT transcripts - the seven process-designer contracts in ONE call, 34 KB for one of them in full, 96.5 KB with detail=full - returns ALL SEVEN within the inline reply budget for every detail, as Fit measures it and as it is written (ENG-100154, ENG-102797, ENG-108230), each short and carrying its safety duties; with detail=full the notice says they are short and how to read them complete.")]
	public void GetToolContracts_ShouldFitAllSevenProcessDesignerContractsInline_WhenRequestedTogether(string? detail) {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs(SevenProcessTools, detail));

		// Assert
		reply.Tools!.Select(contract => contract.Name).Should().Equal(SevenProcessTools,
			because: "the bundle agents read before a process build must arrive whole, in one call: an omitted contract "
				+ "is a second call - shorten a process short form (its lead, a marked sentence, a call shape) instead");
		reply.Omitted.Should().BeNull(because: "nothing is left out of this bundle");
		reply.Tools!.Should().OnlyContain(contract => contract.Detail == ToolContractShortForm.ShortDetail,
			because: "every one of the seven is short in this bundle - the floor; a change that keeps one whole changes "
				+ "what the bundle costs and must be re-measured here");
		WithinBudget(reply).Should().BeTrue(
			because: $"this exact request answered with well over 100 KB before ENG-100154 and 96.5 KB with detail=full "
				+ $"before ENG-108230; measured {ToolContractShortForm.MeasureBytes(reply)} bytes (Fit) and "
				+ $"{McpResultSize.Of(reply)} bytes as written against {ToolContractShortForm.InlineReplyBudgetBytes}");
		if (detail == ToolContractShortForm.FullDetail) {
			reply.Notice.Should().NotBeNull(because: "a detail=full reply that holds contracts short says so");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: the seven-tool detail=full request recorded in CAADT build 16385358 (phone-number-behaviors, call #40) returned ONE contract, create-app in its short form, in 8 KB of an 18 KB reply, because the large second contract evicted everything after it. It now returns more than one contract, leaves out only what does not fit, uses its budget, and holds no contract short whose full form fits.")]
	public void GetToolContracts_ShouldPackTheRecordedSevenToolFullRequest_InsteadOfReturningOneShortContract() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(
			new ToolContractGetArgs(RecordedSevenToolRequest, ToolContractShortForm.FullDetail));
		int replyBytes = ToolContractShortForm.MeasureBytes(reply);
		Dictionary<string, ToolContractDefinition> shortAlone = RecordedSevenToolRequest.ToDictionary(name => name,
			name => tool.GetToolContracts(new ToolContractGetArgs([name], ToolContractShortForm.ShortDetail)).Tools!.Single());
		string[] shortThoughFullFits = [.. reply.Tools!
			.Where(contract => contract.Detail == ToolContractShortForm.ShortDetail)
			.Where(contract => replyBytes + contract.FullContractBytes!.Value
				- ToolContractShortForm.MeasureBytes(shortAlone[contract.Name]) <= ToolContractShortForm.InlineReplyBudgetBytes)
			.Select(contract => contract.Name)];
		// The smallest an omitted contract can add: its short form with its error codes and output carried by another.
		string[] omittedThoughItFits = [.. (reply.Omitted ?? [])
			.Where(name => replyBytes + ToolContractShortForm.MeasureBytes(shortAlone[name])
				<= ToolContractShortForm.InlineReplyBudgetBytes)];
		TestContext.Out.WriteLine($"{replyBytes} bytes; returned {string.Join(", ", reply.Tools!.Select(contract => $"{contract.Name}:{contract.Detail ?? "full"}"))}; omitted {string.Join(", ", reply.Omitted ?? [])}");

		// Assert
		WithinBudget(reply).Should().BeTrue(
			because: $"measured {replyBytes} bytes (Fit) and {McpResultSize.Of(reply)} bytes as written against "
				+ $"{ToolContractShortForm.InlineReplyBudgetBytes}");
		reply.Tools!.Count.Should().BeGreaterThan(1,
			because: "the recorded reply carried one contract of seven; the agent then spent four single-tool calls and "
				+ "never read three of the contracts");
		reply.Tools!.Select(contract => contract.Name).Concat(reply.Omitted ?? []).Should()
			.BeEquivalentTo(RecordedSevenToolRequest, because: "every name is returned or named in omitted");
		reply.Tools!.Select(contract => contract.Name).Should().Contain("create-sys-setting",
			because: "a contract requested AFTER the one that does not fit is still returned");
		shortThoughFullFits.Should().BeEmpty(
			because: "a contract comes back short only when its full form does not fit beside the others");
		omittedThoughItFits.Should().BeEmpty(
			because: "a contract is omitted only when even its short form does not fit beside the others");
		replyBytes.Should().BeGreaterThan(ToolContractShortForm.InlineReplyBudgetBytes / 2,
			because: "the recorded reply used 7,967 of 18,432 bytes; a packed reply uses its budget");
		reply.Notice.Should().Contain("Omitted to stay inline").And.Contain(reply.Omitted![0],
			because: "what was left out is named with how to read it");
	}

	// phone-number-behaviors call #40 of CAADT build 16385358, in the order the agent sent it.
	private static readonly string[] RecordedSevenToolRequest = [
		"create-app", "sync-schemas", "create-sys-setting", "create-page", "sync-pages", "create-page-business-rules",
		"validate-page"
	];

	[Test]
	[Category("Unit")]
	[Description("describe-environment - the named contract ClioRing reads - comes back from a default lookup byte-identical to its full form, so fitting never changes what Ring receives.")]
	public void GetToolContracts_ShouldReturnDescribeEnvironmentUnchanged_ByDefault() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse byDefault = tool.GetToolContracts(new ToolContractGetArgs(["describe-environment"]));
		ToolContractGetResponse full = tool.GetToolContracts(
			new ToolContractGetArgs(["describe-environment"], ToolContractShortForm.FullDetail));

		// Assert
		byDefault.Tools!.Single().Detail.Should().BeNull(
			because: "ClioRing parses this contract and must never receive a short form of it");
		JsonSerializer.Serialize(byDefault).Should().Be(JsonSerializer.Serialize(full),
			because: "ClioRing compatibility rests on this contract being byte-identical with and without detail=full");
	}

	private static readonly string[] SevenProcessTools = [
		"create-business-process", "modify-business-process", "describe-business-process",
		"validate-process-graph", "list-user-tasks", "modify-business-process-as-new-version",
		"set-active-business-process-version"
	];

	// Within the inline budget both as Fit measures a reply (default encoder, which over-counts) and as it is written.
	private static bool WithinBudget(ToolContractGetResponse reply) =>
		ToolContractShortForm.MeasureBytes(reply) <= ToolContractShortForm.InlineReplyBudgetBytes
		&& McpResultSize.Of(reply) <= ToolContractShortForm.InlineReplyBudgetBytes;

	// The page count a short contract's note names ("detail=full part=1..N has all"); 1 when it names none.
	private static int PartsNamedBy(ToolContractDefinition shortForm) {
		System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
			shortForm.Description ?? string.Empty, @"detail=full part=1\.\.(\d+) has all");
		return match.Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
	}

	// Builds get-tool-contract over the REAL invoker registry so uncurated tools resolve through the same
	// registry-schema path clio-run dispatches against.
	//
	// NAMED for the surface it builds, deliberately. ToolContractGetToolTests declares a
	// BuildToolWithRegistry() in this same namespace whose registry enables EVERY tool type; this one is
	// its inverse. Two same-named helpers measuring opposite tool sets would invite a maintainer to
	// "consolidate the duplication" and silently change what these ratchets measure - folding the all-on
	// version in here blows the headroom below, and folding this one into the sibling fixture drops the
	// gated tools out of the uniqueness guard with nothing turning red.
	//
	// The predicate IS McpProfileGatingTests.DefaultSurfaceEnabled, called rather than re-implemented -
	// every [FeatureToggle] type OFF - so both fixtures measure the surface a FRESH INSTALL serves and
	// cannot drift apart. With every toggle on
	// instead, the five gated tool types (deploy-identity, uninstall-identity, create-oauth-technical-user,
	// watch-compilation, mobile-page-conversion-guide) add roughly 900-1000 bytes to the index: more than
	// the whole headroom above, so an experimental tool that ships disabled would consume budget for a
	// payload no user receives, and promoting one to default-on would not move the number at all.
	private static ToolContractGetTool BuildToolOverDefaultSurface() {
		IServiceProvider provider = Substitute.For<IServiceProvider>();
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>())
			.Returns(call => McpProfileGatingTests.DefaultSurfaceEnabled(call.Arg<Type>()));
		McpToolInvokerRegistry registry = new(
			provider,
			typeof(SchemaSyncTool).Assembly,
			featureToggle,
			JsonSerializerOptions.Default);
		return new ToolContractGetTool(registry);
	}
}
