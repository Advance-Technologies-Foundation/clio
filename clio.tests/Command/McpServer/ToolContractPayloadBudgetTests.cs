using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Project.NuGet;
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
	// has a hard upper bound: MaxInlineWireReplyBytes, the inline limit below. It follows the next-256 convention rather than the object index's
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
	// delete-pkg-remote (issue #1784), one more long-tail tool and line: measured 18755 with the purpose
	// "Deletes a package from a Creatio environment.", 67 over. Paid by the legend, as the 73-step note above
	// requires: the clio-run call shape {"command","args"} is gone (discoverable from clio-run's own contract)
	// and "may delete or overwrite data" -> "may delete or overwrite"; the tool's purpose is the short
	// "Deletes a package." (its name already says pkg and remote). The resident sentence the toolkit mirrors
	// and the (D) sentence are unchanged. Both payments together: measured 18650, 38 under; the object index
	// grows by the one new entry, still under its ceiling without a re-pin.
	// upload-printable-template, download-printable-template and generate-printable (ENG-109311), three more lines,
	// measured 18860 (172 over) with the list-printables description change. Paid by purpose lines, not the ceiling:
	// the three new purposes are short ("Uploads a printable template.", "Saves a printable template.", "Generates a
	// printable document."; an apostrophe costs 6 bytes, because the encoder escapes it), and first sentences that the
	// 48-character cut truncated were shortened to fit it, the rest of each old first sentence moved to the next one:
	// the data-binding family the same ticket changes (create-data-binding, create-data-binding-db,
	// add-data-binding-row, remove-data-binding-row, remove-data-binding-row-db, upsert-data-binding-row-db,
	// read-data-binding-db), list-printables, and the file-transfer siblings of the new tools
	// (download-sys-setting-file, upload-file, upload-image, odata-read-to-file, execute-esq-to-file,
	// get-component-info-to-file, get-request-info-to-file, list-entity-client-schemas-to-file). Measured 18686,
	// 2 under; the object index above measured 49357, under its ceiling without a re-pin.
	// bind-printable (ENG-109311 story 5), one more long-tail tool and line with the purpose "Binds printables to a
	// package.": measured 18739, 51 over. Paid by first sentences that said the environment or the product twice, the
	// tool name and the environment-name argument already saying it, with nothing else changed: restart-by-environment-name
	// and restart-by-credentials ("Restarts a Creatio instance by ..." -> "Restarts Creatio by ..."), list-printables
	// (" of an environment" dropped; its second sentence names the environment), create-package ("a new, empty,
	// editable Creatio package" -> "an empty, editable package"), delete-schema ("a Creatio environment" -> "an
	// environment"), generate-process-model ("a C# process model file" -> "a C# model file") and
	// remove-package-dependency ("package dependencies" -> "dependencies"). Measured 18664, 24 under.
	// download-package, one more long-tail tool and line with the purpose "Downloads packages as one zip.": measured
	// 18703, 15 over. Paid by siblings whose first sentences the cut truncated; the rest of each old first sentence is
	// now its second: download-configuration-by-environment -> "Downloads configuration from an environment.",
	// download-configuration-by-build -> "Downloads configuration from a build.", download-sys-setting-file -> "Saves a
	// Binary system setting to a file." Measured 18680, 8 under.
	// Both lines meeting in one tree (ENG-109311 merged with download-package) measured 18704, 16 over. Paid by three
	// ENG-109311 first sentences, nothing else changed: list-printables ("Lists the MS Word printables." -> "Lists Word
	// printables."; its second sentence now says MS Word), generate-printable ("Generates a printable document." ->
	// "Generates a printable."; the next sentence writes the document) and create-data-binding ("a local data binding" ->
	// "a local binding", as its siblings say). Measured 18683, 5 under.
	// resolve-column-types, one more long-tail tool and line with the purpose "Resolves column type texts.": measured
	// 18735, 47 over. Paid by create-entity-schema -> "Creates an entity schema." and create-lookup -> "Creates a
	// BaseLookup schema."; "directly in the target package", which the cut truncated, is now their second sentence.
	// Measured 18686, 2 under.
	// check-operation-rights, one more long-tail tool and line with the purpose "Checks own system operation rights."
	// (own: the caller's rights, not a record's): measured 18748, 60 over. Paid by rights siblings whose first
	// sentences the cut truncated; the rest of each old first sentence is now its second: get-record-rights ->
	// "Reads record permissions.", set-record-rights -> "Changes record permissions.", check-theming-access ->
	// "Checks theme rights and license." Measured 18686, 2 under.
	// update-sys-setting-definition (ENG-108502), one more line: measured 18773, 85 over, its curated first sentence
	// being cut at 48 characters. Paid by the sys-setting family's first sentences, each now a short lead with the old
	// first sentence as the second: get-sys-setting ("Reads a system setting value and definition."), list-sys-settings
	// ("Lists system settings."), create-sys-setting ("Creates a system setting."), update-sys-setting ("Sets a system
	// setting value.") and the new tool ("Changes system setting properties."). Measured 18683, 5 under.
	// delete-sys-setting (ENG-108501), one more line with the purpose "Deletes a setting.": measured 18738, 50 over.
	// Paid by the same family, whose leads said "system setting" next to a tool name that already says sys-setting:
	// "system " dropped from get-, list-, create-, update-sys-setting and update-sys-setting-definition, and
	// download-sys-setting-file -> "Saves a Binary setting to disk.". Measured 18687, 1 under.
	// create-sub-agent and modify-sub-agent, two more lines with the purposes "Creates a Workflows Sub-agent." and
	// "Changes a Workflows Sub-agent.": measured 18796, 108 over. Paid by first sentences the cut truncated, the rest
	// of each old first sentence now its second: link-from-repository-by-environment ("Links repository packages by
	// environment."), link-from-repository-by-env-package-path ("... by path."), link-from-repository-unlocked ("Links
	// unlocked repository packages.") and the update/delete entity/page business rules ("Updates entity business
	// rules." and the like). Measured 18657, 31 under.
	// get-sub-agent, one more line with the purpose "Reads Workflows Sub-agents.": measured 18702, 14 over. Paid by
	// download-configuration-by-environment ("Downloads configuration from an environment." -> "Downloads
	// configuration."), whose second sentence already names the registered environment. Measured 18682, 6 under.
	// find-process-page-usages, one more line: measured 18763 with a purpose the cut truncated, 75 over. Paid by its
	// short first sentence "Finds process steps that open a page." and by three more the cut truncated: update-theme
	// ("Updates a custom theme."), delete-theme ("Deletes a custom theme.") and list-entity-client-schemas ("Resolves
	// the page roles of an entity."). Measured 18589, 99 under.
	// set-business-process-enabled, one more line with the purpose "Enables or disables a process.": measured 18745, 57
	// over. Paid by four first sentences the cut truncated, the rest of each now its second: run-process ("Runs a
	// business process."), trigger-smoke ("Tests a record-triggered process."), get-process-page-facts ("Reads facts
	// for a Pre-configured page.") and get-classic-page-sources ("Writes Classic page sources to a file."). Measured
	// 18685, 3 under.
	// create-user-task with its code, measured together with the line above: 18692, 4 over. Paid by two first sentences
	// the cut truncated: update-schema ("Updates the C# code of a schema or a user task.") and get-schema ("Reads the C#
	// code of a schema or a user task."). Measured 18685, 3 under.
	// get-user-task-signature, one more line with the purpose "Reads the parameters of one user task.": measured 18751,
	// 63 over. Paid by three first sentences the cut truncated, each now a short one:
	// get-process-signature ("Reads process parameters."), create-user-task-page ("Creates a user task page.") and
	// modify-user-task-parameters ("Changes user task parameters."). Measured 18674, 14 under.
	private const int MaxToolIndexSerializedBytes = 73 * 256;

	// Worst-case ceiling for ONE named full contract, measured as the SERIALIZED contract in UTF-8 bytes
	// — the same quantity the index ratchet above measures, and what the agent actually receives.
	// Measuring `description` alone would leave an escape hatch open: argument descriptions are free-form
	// multi-line prose copied into the contract by McpToolRegistrySchemaContract.BuildInputSchema, so the
	// cheapest way to pass a description-only ceiling after the next element block is to move the text
	// into an argument description or an example. The per-fetch cost would be unchanged, the ratchet
	// green, and the budget decision this test exists to force skipped (ENG-96389 review).
	//
	// This is the number ENG-96389 watched double: create-business-process answers a single
	// get-tool-contract call with more than the ENTIRE tools/list budget, for one tool. Pinning the
	// MAXIMUM rather than the sum keeps the guard on what ONE fetch costs, which is what an agent pays.
	// Measured 34748 bytes (create-business-process) after ENG-99856 named subProcess.multiInstanceOptions
	// inline, with modify-business-process at 34712 and create-entity-business-rules third at 32010;
	// 136 * 256 = 34816 per the next-256 convention, re-pinned from 134 when CrtProcessBuilder 1.6.2.18
	// added the activity-result selection: modify-business-process gained the setFlowResults operation and
	// create-business-process the flows[].results field, and the Approval paragraph in the latter had to be
	// rewritten because it instructed the dialect that produces an unmaintainable branch.
	//
	// The failure message asks whether the text belongs in a [Description] at all, and that question was
	// answered rather than waved past: the first cut measured 35674, and roughly a kilobyte of it - the
	// designer mechanics, why a formula there is invisible, what a human sees - moved to the guidance,
	// where it now lives in process-activity-result-branches: that article was split out of
	// process-branch-conditions later, and the text followed the rule rather than the file. What stayed inline is what a caller
	// must decide at CALL time: which of the two predicate slots this connector takes, that they are
	// mutually exclusive, and what each refusal is. That is the split ENG-96389 section 5 identified as the
	// one that pays - cutting depth WITHIN a block, not relocating the block.
	//
	// ENG-99856 spent its 68 bytes on a SWAP rather than an addition, which is the shape that fits here: the
	// version appositive said which archive the floor names - pure provenance, nothing a caller decides at
	// call time - and it was replaced by the member they must actually write,
	// subProcess.multiInstanceOptions {enabled, executionMode, ignoreErrors}. A manual run on a live stand
	// is why: an agent reached for `subProcess.multiInstance`, one word off, because this contract named no
	// member and the guidance that does is published on a separate train. Net +3 bytes on create, -2 on
	// modify.
	//
	// Be honest about what 68 bytes of headroom means rather than claiming a wording fix passes: the
	// default JSON encoder escapes every non-ASCII character and apostrophe as a six-byte unicode
	// escape, and these descriptions are dense with both, so the room is roughly THREE escaped
	// characters — not a clause, not a word. Adding anything at all to create-business-process trips
	// this, and modify-business-process is 10 bytes behind it, so the same is true of both.
	// These numbers are re-measured on every cut that touches either description, by lowering the
	// ceiling and reading the failure message, because a stale figure here overstates the slack and the
	// next author finds a red ratchet where the comment promised room. The ENG-92707 round-3 numbers
	// replaced 34165 / 139 / 33334, which were three cuts old. That tightness is
	// deliberate on the two tools this ticket is about, and the failure message names the largest three
	// so an author who edited a different one is not sent to the wrong file. If it starts firing on
	// edits that are NOT budget decisions, re-pin it deliberately and say so here — never widen it in
	// passing.
	//
	// ENG-92711 (the Script task element) paid for its text the same way, by SWAP: create-business-process
	// dropped the floor-history paragraph about 1.4.0.58/.60 and the 88%/65% condition statistics - provenance,
	// nothing decided at call time - and spent the room on the scriptTask block, usings[], and the compile
	// signal becoming conditional; modify-business-process shortened the same history and lost a
	// parenthetical. The process methods (`methods`, `setMethods`) followed the same way. Re-measured by
	// lowering the ceiling: modify-business-process 34765, create-business-process 34731,
	// describe-business-process 32900 (which gained the scriptTask block, usings[] and methods). Both write
	// tools are within 90 bytes of the ceiling, so the warning above holds for both.
	//
	// Re-pinned DELIBERATELY to 137 * 256 = 35072 when ENG-92711 met ENG-91844 on master (2026-09-30). Each
	// had paid for its text by swap and fit alone; together they measured modify-business-process 34883,
	// create-business-process 34863 and describe-business-process 33148 - up to 67 bytes over. What the two
	// added is what a caller writes (sourceColumn / elementParameter.column, the scriptTask block, usings[],
	// methods, the operations that edit them), and the provenance around them was already swapped out, so the
	// cut would have been a caller-facing fact. 189 bytes of headroom is about thirty escaped characters.
	//
	// Re-measured by lowering the ceiling after ENG-102113 (2026-10-05): modify-business-process 35053,
	// create-business-process 34863, describe-business-process 33148. modify paid for the schema-registry
	// clause - which value a Lookup on Add/Modify/Delete data's object holds, and that only setElement sets or
	// changes the object - by tightening its own wording, not by raising the ceiling; that leaves it 19 bytes,
	// about three escaped characters.
	//
	// ENG-102114 (2026-10-06) changed what a modify condition accepts - [#Name#] forms are expanded as on
	// create, and a hand-written meta path must have every segment dot-separated - and paid for the
	// setFlowCondition rewrite by dropping the refusal-message detail process-formulas already owns:
	// modify-business-process 35047, create-business-process 34656.
	//
	// ENG-102112 (2026-10-08) added the preconfiguredPage and openEditPage blocks to modify's addElement list
	// and the generic-route refusal to both descriptions. Modify paid by merging its four per-block entries,
	// which each repeated "same block as create-business-process" behind an escaped em dash, into one:
	// modify-business-process 35016, create-business-process 34854, describe-business-process 33367.
	//
	// ENG-99970 (the get-target-package routing sentence, "Take packageName from get-target-package.",
	// placed second so a shortened contract keeps it) adds about 42 bytes to create-business-process; under
	// the 137 * 256 ceiling that leaves it well inside, so the sentence needs no swap.
	//
	// ENG-102111 (2026-10-09, process tracing) added the setTracing operation to modify-business-process,
	// isTracing to create-business-process and the tracing block to describe-business-process, each naming
	// get-guidance name=process-tracing for the costs rather than carrying them. Modify paid by SWAP: the
	// sentence saying removeFlow's refusal ships from CrtProcessBuilder 1.6.0.10 and what happens below it was
	// dead once the floor reached 1.6.6.92, since clio refuses such an environment up front. Re-measured by
	// lowering the ceiling: modify-business-process 35048, create-business-process 35027,
	// describe-business-process 33463 - 24 and 45 bytes of headroom.
	//
	// ENG-103081 (2026-10-13, a targetProcessParameter mapping is a binding, not a flow-time assignment) added
	// one sentence to each process-write contract and paid by SWAP again, with version text the 1.6.6.92 floor made
	// dead: create's "From 1.6.6.40 a condition can also name a read record's COLUMN" (the flows[] paragraph
	// already names the column form) and "from 1.6.2.23", modify's "from 1.6.0.11", "from 1.6.2.23" and the
	// "older-than-required environment is refused" clause. Re-measured by lowering the ceiling: modify-business-
	// process 35070, create-business-process 35061 - 2 and 11 bytes of headroom. The next sentence on either
	// contract needs a swap or a move into the process guides.
	//
	// ENG-95984 (2026-10-14, the File and FileCollection process parameter types) named the two types in each
	// write contract's type list, "or File" in its constant clause and "a FileCollection to Variable" beside the
	// Collection direction default, gave describe's rebuild rule its FileCollection exception and widened its
	// decoded-source clause to a whole element output, and moved the floor literal to 1.6.6.99 (same length). It
	// paid by SWAP, per owner decision Q20 (trim, no ceiling raise): both write contracts dropped the mirror
	// refusal's rationale "the mirror would be a bound, tagged, unbindable empty shape", which the package's refusal
	// states itself, and create dropped the member list "{enabled, executionMode, ignoreErrors}" from its floor
	// clause, as modify had already done. Re-measured by lowering the ceiling: modify-business-process 35053,
	// create-business-process 35007, describe-business-process 34195 - 19 and 65 bytes of headroom.
	//
	// ENG-96505 (2026-10-15, the fileProcessing element, Object attachments variant) named the fileProcessing type
	// and the fileProcessing block (routed to process-files) in create's element list, the block in modify's addElement
	// and setElement lists, describe's read-back clause with the describe-only members, and moved the floor literal to
	// 1.6.6.103 - one byte longer in each write contract. It paid by SWAP, per owner decision Q20 (a reviewer-approved
	// trim, no ceiling raise), and the first swap cut RULES, not redundancy: create's "A branch on an activity RESULT is
	// built here too, with flows[].results" (the flows[] clause lists results? but says a conditional flow REQUIRES a
	// condition) and modify's "the two configurations that build green and change nothing" (the hazard
	// docs/knowledge/ProcessModel/change-access-rights-runs-green-and-changes-nothing.md requires every description to
	// keep). The gate review restored both, compactly, and both are now pinned by a unit test. Create paid with
	// redundancy: "The MODIFY path expands names in a condition too." (modify's own contract states its rule), a second
	// "because on create the UIds do not exist yet" in the formula paragraph (the flows[].condition clause it points
	// to gives the same reason) and "accessRights by name=process-access-rights;" in the closing guide list (the
	// accessRights? clause already routes there). Modify paid with headroom, also for naming ObjectFileProcessingUserTask
	// among the tasks a generic userTask is refused for; describe gained "(sent back, they are ignored with a warning)".
	// Re-measured by lowering the ceiling: create-business-process 35051, modify-business-process 35045,
	// describe-business-process 34647 - 21, 27 and 425 bytes of headroom (create leaves its never-emitted processFile
	// alias out). The next sentence on either write contract needs a swap.
	//
	// Owner decisions 2026-10-19 (ENG-96505): create's resultsByColumn clause dropped the retired duty "TELL THE USER
	// before building one: the CONDITIONAL flows that route those results are not buildable here..." for "branch on
	// its results with flows[].results", and modify and describe now say "the configuration that builds green and
	// changes nothing" (through the builder only add and remove both empty builds green). Re-measured by lowering the
	// ceiling: create-business-process 34917, modify-business-process 35042, describe-business-process 34644 - 155, 30
	// and 428 bytes of headroom.
	//
	// ENG-96506 (2026-10-19, the Generated report and Process parameter variants) named the three groups
	// "attachments | report | files" in create's block clause, ReportFileProcessingUserTask and
	// ProcessFileProcessingUserTask among modify's generic-route refusals, describe's three groups with report.recordId
	// and the describe-only report.caption, report.convertToPdf and bindingLevels, the two variants in
	// validate-process-graph's buildable list and list-user-tasks' exceptions, and moved the floor literal to 1.6.6.105
	// (same length; later cuts moved it on to 1.6.6.109, still the same length). Modify went 31 bytes over; it paid by SWAP, owner-approved trim T1 (Q20 = A, no ceiling raise):
	// setFlowCondition dropped "; the character index comes only with the 'Formula value error:' PARSE family" (87
	// bytes), a rule the expression paragraph keeps and process-formulas owns. Re-measured by lowering the ceiling:
	// modify-business-process 35016, create-business-process 34973, describe-business-process 34769 - 56, 99 and 303
	// bytes of headroom.
	//
	// ENG-103162 (2026-10-21, the declared item shape) rewrote the same clause in create's parameters[] and modify's
	// addParameter: "; mirror an output the platform shaped, or declare a bare Collection on purpose; a bare type
	// Collection is an opaque list with no shape" became "or itemProperties [{name, type, direction?, caption?,
	// referenceSchema?, itemProperties?}] to declare the columns of a Collection (each Variable unless set; one nested
	// Collection level)" (+51 bytes each, no apostrophe so no ' escape). Modify went to 35067, 5 bytes of headroom,
	// and paid by SWAP: setParameter's re-mirror clause dropped ", both sides must be collections, and a shapeless
	// source is refused here too" (76 bytes), two refusals the server words loudly and process-parameters states.
	// Re-measured by lowering the ceiling: create-business-process 35024, modify-business-process 34991,
	// describe-business-process 34769 - 48, 81 and 303 bytes of headroom. Gate-1 fixes then moved the create and
	// modify clause inside its parentheses (byte-neutral) and rewrote describe's replay rule by the parameter's own
	// tag (+114 bytes): create 35024, modify 34991, describe 34883 - 48, 81 and 189 bytes of headroom. The cut
	// 1.6.6.117 (then 1.6.6.118 and 1.6.6.119) moved the floor literal (same length) and named itemProperties in create's and modify's floor
	// reasons (+16 bytes each): create 35040, modify 35007, describe 34883 - 32, 65 and 189 bytes of headroom.
	// Gate-3 fixes named the item's description? in both clauses (+14 bytes each) and made describe's replay rule an
	// instruction that also drops a mirror's itemProperties (+35 bytes): create 35054, modify 35021, describe 34918 -
	// 18, 51 and 154 bytes of headroom. The 1.6.6.118 re-cut said that a FileCollection re-sent with its itemProperties keeps
	// its item (describe +56 bytes): create 35054, modify 35021, describe 34974 - 18, 51 and 98 bytes of headroom.
	//
	// ENG-95985 (2026-10-29, Send email attachments) re-measured first by lowering the ceiling: later commits had moved
	// the three to create 35070, modify 35069, describe 34917 - 2, 3 and 155 bytes of headroom. The feature adds
	// email.attachments to create's email shape with its guide (+210 bytes at the final guide name), the replace rule
	// to modify's email clause (+157), the read-back line to describe (+112), and email.attachments to create's and
	// modify's floor reasons (+19 each). Paid by SWAP, no ceiling raise: create dropped the body's whole-parameter
	// rule (a process parameter is inserted WHOLE, no column drill on a bare parameter), restated from
	// process-send-email; modify dropped the switching detail that process-send-email-template "owns in full". The
	// {{...}} caveat came back in a short form, because it fails SILENTLY (the literal text is emailed), paid for by
	// two clauses that fail loudly or carry nothing for an agent: "column names are matched case-sensitively" (an
	// unknown column is REJECTED, naming it) and "verified on a stand". Re-measured by lowering the ceiling with the
	// interim guide name process-send-email: create 35003 before that swap and 34997 after it, modify 34997,
	// describe 35029 - 75, 75 and 43 bytes of headroom. Review fixes then made both pointers an instruction to read
	// the guide rather than a claim that it owns the member (create -3 bytes, modify +5), re-measured by lowering the
	// ceiling: create 34994, modify 35002, describe 35029 - 78, 70 and 43 bytes of headroom. The final review restored
	// two data-loss caveats in a short form: modify's "to template it clears Body and a constant Subject not re-sent"
	// (+55) and create's "a process parameter, inserted WHOLE: no column drill" (+27). Re-measured by lowering the
	// ceiling: create 35021, modify 35057, describe 35029 - 51, 15 and 43 bytes of headroom. Both pointers then moved
	// from process-send-email to the attachments guide, process-send-email-attachments (guidance 1.15.176, +12 bytes
	// each). Re-measured by lowering the ceiling: create 35033, modify 35069, describe 35029 - 39, 3 and 43 bytes of
	// headroom, so anything added to modify-business-process now has to be paid for by a trim.
	//
	// ENG-105549 (2026-11-04) paid by SWAP, no ceiling raise. Modify's recipient clause stopped saying a recipient
	// cannot be replaced - addMapping onto its slot does, which a package test pins - and lost "genuinely" to fit
	// (-8 bytes). Create's email.performer contact names the by-name forms the server
	// now expands and drops "'s contact" (an apostrophe the serializer escapes to six bytes), +23 bytes. The attachments
	// list order rule (kept rows stay, new rows go last) did not fit create's 16 bytes and stays in the guide. Re-measured
	// by lowering the ceiling: modify 35061, create 35056, describe 35029 - 11, 16 and 43 bytes of headroom.
	// Review fixes then made modify's replacement route say the mapping keeps the recipient's kind ("same-kind", +10
	// bytes); the fixed-contact Lookup-expression advice did not fit and is carried by the prompt. Re-measured
	// by lowering the ceiling: modify 35071, create 35056, describe 35029 - 1, 16 and 43 bytes of headroom.
	// PR review then replaced "same-kind" with the record route (a record id or one [#Lookup#] macro makes the
	// recipient Lookup, which is how a designer-retyped recipient is repaired; +46 bytes), paid by turning eleven
	// em dashes of modify's email, approval and performer clauses into ':', ';' or ',' (each escapes to six bytes).
	// Re-measured by lowering the ceiling: modify 35051, create 35056, describe 35029 - 21, 16 and 43 bytes of headroom.
	//
	// ENG-92710 (2026-11-04, the Call web service element) named the webService type and the webService block in
	// create's element list, the block in modify's addElement and setElement lists with WebServiceUserTask among the
	// generic-route refusals, describe's read-back clause, and the element in validate-process-graph's buildable list.
	// Paid by SWAP, per owner decision Q15 (no ceiling raise): create dropped provenance - ", and .44 is simply the
	// first archive carrying that AND the ENG-96325 lookup-constant contract" and "(Shared with
	// modify-business-process.)"; modify dropped the specifics of how a quoted expression differs from what was
	// written (a parameter reference by NAME, an 'm' suffix, a ((decimal)...) wrapper), which process-formulas owns
	// verbatim; describe dropped the parenthesis about an older CrtProcessBuilder reporting ignoreEmailErrors: true on
	// an unconfigured Approval, normally dead since clio refuses a package older than the one it ships. Re-measured by lowering
	// the ceiling: before the change create 35033, modify 35069, describe 35029; as committed create 34999, modify
	// 34979, describe 35006 - 73, 93 and 66 bytes of headroom. Each contract's pointer to process-web-service waits for
	// the knowledge generation that publishes it (curated-knowledge-names.json); with the three pointers in place,
	// measured on the branch, create 35053, modify 35026, describe 35060 - 19, 46 and 12 bytes of headroom.
	// After merging master (ENG-105549 above) and raising the floor to 1.6.6.149 (later 1.6.6.150, the same length) - each of create's and modify's
	// 'this clio requires' clauses now starts its list with 'webService, ' (+12 bytes) - re-measured by lowering the
	// ceiling: create 35034, modify 34973, describe 35006 - 38, 99 and 66 bytes of headroom. With the three pointers
	// applied on top, create 35088, modify 35020, describe 35060: create's pointer no longer fits by 16 bytes, so it has
	// to be paid by a trim when it lands. The pointers landed with clio-knowledge 1.15.189, which publishes
	// process-web-service; create paid by dropping 'usings[], methods' from its floor clause (they shipped with
	// scriptTask, which the clause still names; -19 bytes). Re-measured by lowering the ceiling: create 35069, modify
	// 35020, describe 35060 - 3, 52 and 12 bytes of headroom.
	//
	// ENG-103990 (2026-11-06, mergeFrom; the figures up to the rebase below predate ENG-92710) re-measured first by
	// lowering the ceiling: create 35067, modify 35063, describe
	// 35056 - 5, 9 and 16 bytes of headroom after the first cut named mergeFrom in both write contracts. Review fixes then
	// stated the decision on both (signal starts on one object use mergeFrom, other branches a formulaTask each) and the
	// direction hint (omit direction: a merged parameter is always Internal), and paid by SWAP, no ceiling raise: create
	// dropped "Below .41 a refused formula still fails, with the package's own wording." and modify "(from CrtProcessBuilder
	// 1.3.1.1)" - provenance for servers the 1.6.6.153 floor refuses up front - and modify turned ten em dashes of its
	// parameter, filter and retarget clauses into ' - ' (five bytes each). Re-measured by lowering the ceiling: create
	// 35062, describe 35056, modify 35054 - 10, 16 and 18 bytes of headroom. Rebased onto ENG-92710 (2026-11-10), the two
	// features together measured create 35075, modify 35037 and describe 35087, so create was 3 bytes and describe 15
	// bytes over. Paid by SWAP again, no ceiling raise: two em dashes of create's parameter clauses and four of
	// describe's became ' - ' (five bytes each). Re-measured by lowering the ceiling: create 35065, modify 35037,
	// describe 35067 - 7, 35 and 5 bytes of headroom. Rebased again onto ENG-92710's 1.6.6.152 follow-up (2026-11-11)
	// and moved to the 1.6.6.153 floor (same length): re-measured by lowering the ceiling, create 35065, modify 35037,
	// describe 35069 - 7, 35 and 3 bytes of headroom.
	//
	// ENG-105557 (2026-11-11, filter-condition values; the 1.6.6.162 floor is the same length) named `values` in all three:
	// create's and modify's floor clauses ('values, ', +8 each), create's signal-start right side and one rule line
	// ('any of several lookup records is ONE condition with values'), modify's setFilter condition sources and its
	// signal-start right side, and describe's raw-filter clause ('a lookup value list reads back as values'). Paid by
	// SWAP, no ceiling raise: em dashes became ' - ' (five bytes each) - fourteen in create's approval and openEditPage
	// clauses, six in modify's flow and formula clauses, nine in describe's element clause. Re-measured by lowering the
	// ceiling: describe 35066, create 35065, modify 35062 - 6, 7 and 10 bytes of headroom. Rebased (2026-11-12) onto
	// ENG-106247's approval outcome codes, whose wording added 5 bytes to create and 18 to modify: modify measured 35080,
	// 8 bytes over. Paid by SWAP again: four em dashes in modify's formula and page clauses became ' - '. Re-measured by
	// lowering the ceiling: create 35070, describe 35066, modify 35060 - 2, 6 and 12 bytes of headroom.
	//
	// ENG-96034 (2026-11-13, the Send chat message element) named, per owner decision Q10, only the type, the block and
	// the guide pointer: create's type list ('|sendChatMessage'), its chatMessage? clause with the
	// process-send-chat-message pointer and 'chatMessage, ' in its floor clause; modify's addElement and setElement
	// lists, SendChatMessageUserTask among the generic-route refusals, the floor clause and the setElement pointer;
	// describe's read-back clause with its pointer. Measured before paying: create 35225, describe 35211, modify 35197
	// - 153, 139 and 125 bytes over. Paid by SWAP, no ceiling raise: thirty em dashes each in create and describe and
	// twelve in modify became ' - ' (five bytes each); modify also lost the quotes of 'true' (three times, the
	// literal a cleared condition is stored as) and of the setFlow field list (source, target, kind, condition,
	// label), and create's clause its 'Send chat message; ' gloss. Re-measured by lowering the ceiling: create 35056,
	// describe 35061, modify 35041 - 16, 11 and 31 bytes of headroom.
	//
	// ENG-91849 (2026-11-18, the Timer start element) named, per owner decision Q10, only the type, the block and
	// setTimer - the guide pointer waits for the clio-knowledge release that publishes process-timer-start (a merge
	// gate of the PR, not a follow-up): create's
	// type list ('|timerStart'), 'timer?' among its element fields and 'timer, ' in its floor clause; modify's 'timer?'
	// on addElement, the setTimer clause with the setElement refusal and 'timer, setTimer, ' in its floor clause;
	// describe's read-back clause (storedCron, designerKind, scheduled). Measured before paying: create 35082, modify
	// 35169, describe 35168 - 10, 97 and 96 bytes over. Paid by SWAP, no ceiling raise: five em dashes in create, nine in
	// modify and five in describe became '-' (five bytes each); the ellipses of modify (six) and describe (three) became
	// '...' (three bytes each); modify lost the quotes of 'op', 'element', 'filter', 'signal' and 'elementUpdate' (twelve
	// bytes a pair), and describe those of 'modified', 'unversioned', 'Sequential', 'Parallel', 'X;Y', 'W;H' and
	// 'expression'. A backtick is no cheaper than a quote: the default encoder escapes it too. Re-measured by lowering
	// the ceiling: create 35057, describe 35050, modify 35046 - 15, 22 and 26 bytes of headroom.
	// Gate 1 (same day) added to create and modify one confirm-before-save sentence, "A timerStart runs unattended: ask
	// the user to confirm its schedule first." (74 bytes each, a safety marker so the short form keeps it), and to
	// modify-business-process-as-new-version the failed-save timer clause. Paid by SWAP, no ceiling raise: create's
	// last sixteen em dashes became '-' and its five ellipses '...', and it lost the quotes of 'object' (twice),
	// 'expression' (twice), 'value' (twice), 'target', 'elementName', 'elementParameter' and 'targetProcessParameter';
	// modify lost the quotes of every op-level key in its operation list (elementName, source, target, kind, condition,
	// label, results, parameter, mapping, parameterName, parameterUpdate, connections, column, ...) - which also makes
	// the list's notation consistent - and spells addElement and setTimer as shapes (element:{...}, timer:{...}).
	// Re-measured by lowering the ceiling: describe 35050, create 34916, modify 34704 - 22, 156 and 368 bytes of
	// headroom. RESERVED for the process-timer-start pointer: create's 'timer?' becomes 'timer? (timerStart elements
	// only - get-guidance name=process-timer-start owns the block)', +82 bytes, leaving 74; modify's the same, leaving
	// 286. Describe's pointer (about 35 bytes, 'name=process-timer-start owns it' in its read-back clause) does NOT fit
	// its 22 bytes: it needs a swap of its own when it lands.
	//
	// ENG-108506 (2026-12-11, the Call Creatio.ai element) named, as ENG-96034 did, only the type, the block and the
	// guide pointer: create's type list ('|callCreatioAi'), its creatioAi? clause with the process-call-creatio-ai
	// pointer, 'creatioAi, ' in its floor clause and 'callCreatioAi' in its activity-result sentence; modify's
	// addElement and setElement lists, ExecuteIntentUserTask among the generic-route refusals, the floor clause, the
	// setElement pointer and 'callCreatioAi' in setFlowResults; describe's read-back clause with its pointer. Measured
	// before paying: describe 35311, create 35251 - 239 and 179 bytes over. Paid by SWAP, no ceiling raise: describe's
	// description lost all its backticks (44 pairs, twelve bytes a pair on this encoder - it now names members bare,
	// as the rest of it already did); create's creatioAi? clause lost its 'the Sub-agent called and the files handed to
	// it' gloss, its seven arrows became '->', and it lost the backticks of its eight label examples, the quotes of
	// 'Open edit page', and the apostrophes of 'role' (twice), 'Running', 'Medium', 'user' and 'manager' (in the
	// partial-update sentence). Re-measured by lowering the ceiling: create 35029, modify 34842, describe 34783 - 43,
	// 230 and 289 bytes of headroom.
	//
	// ENG-92722 (2026-12-16, the five intermediate events timerWait, signalWait, signalThrow, messageWait and
	// messageThrow) re-measured the base first by lowering the ceiling: create 35029, modify 34842, describe 34802 -
	// describe had grown 19 bytes since the figure above with no re-measure recorded. It then named the five types and
	// blocks: create's type list, one block clause with the process-intermediate-events pointer and the confirm-before-
	// save sentence "A signalThrow reaches other processes: ask the user to confirm its name first." (owner decision
	// Q3, a safety marker so the short form keeps it); modify's addElement and setElement block lists, the setElement
	// pointer and the same sentence; describe's read-back clause with its pointer. Measured before paying: create 35320,
	// modify 35117, describe 34991 - 248 and 45 bytes over, describe 81 under. Paid by SWAP, no ceiling raise: create's
	// Approval clause lost its provenance ("this is the instruction on this element most likely to be got wrong
	// because it was the advice given until CrtProcessBuilder 1.6.2.23" - the version stays, as the floor the refusal
	// ships from, because ToolContractVersionLiterals needs one CrtProcessBuilder literal here), the corpus counts
	// behind the flow-label percentages, the quotes of conditional, Positive, Negative, Canceled, Approved, Rejected,
	// user, manager (three times), add, edit and recipient, and its readData arrows (' -> ', nine bytes on this encoder,
	// became ' in ', ' to ' or ' - '); modify lost the quotes of expression (three times), object (twice), recordId
	// (twice), approver (twice), role and manager, and 'user' <-> 'manager' became user/manager. Re-measured by
	// lowering the ceiling: describe 34991, create 34970, modify 34947 - 81, 102 and 125 bytes of headroom. The
	// process-timer-start pointer (+82 bytes, owner decision Q15) does not fit beside the floor clause that names the
	// five tokens: it lands separately. The floor rise to 1.6.6.274 then named the five tokens in the create and modify
	// floor clauses; re-measured by lowering the ceiling: create 35033, modify 35010, describe 34991 - 39, 62 and 81
	// bytes of headroom. The wire bundle does not carry the floor clauses and stays at 18991.
	// The 1.6.6.275 cut added caption to the modify elementUpdate list and to its floor clause, and the read-only
	// eventSubProcess block to describe: describe 35053 (19 bytes of headroom), modify 35029 (43), create 35033 (39);
	// the wire bundle still 18991. The 1.6.6.276, 1.6.6.277, 1.6.6.278, 1.6.6.279, 1.6.6.280, 1.6.6.281, 1.6.6.282, 1.6.6.283, 1.6.6.284, 1.6.6.287, 1.6.6.288, 1.6.6.289 and 1.6.6.290 cuts moved only the floor literals, which keep their length.
	// The ENG-92722 QA round (2026-12-18) added the consent arguments confirm-signal-throw (create, modify, as-new-version)
	// and confirm-running-instances (modify): create 35158 and modify 35284 as first worded, 86 and 212 over. Paid by SWAP:
	// the shared field description became "true only after the user's yes." (the refusal names the argument and what
	// the user agrees to); create's descriptor, package-name and resolve-only descriptions lost text the call shape
	// already carries (the key list moved out of the first sentence, "Optional"); modify's operations example became
	// "{op, ...}", and process-name / process-uid on modify and as-new-version state the one-of rule once. Measured:
	// create 35067, modify 35066, describe 35053 - 5, 6 and 19 bytes of headroom.
	// A later pass of the same round made the consent descriptions say what the user agrees to and when ("Only on a
	// resend, after the user accepts the signal reach." / "... accepts stranded runs.") and the confirm-before-save
	// sentence "A signalThrow reaches other processes: ask the user when refused.". Paid by SWAP: create's descriptor
	// and modify's operations descriptions lost their "The process descriptor," / "The operations as" lead-ins, and
	// modify's flow-label clause says "OMIT it to keep the label it has" in fewer words. Measured by lowering the
	// ceiling: create 35052, modify 35033, describe 35053 - 20, 39 and 19 bytes of headroom.
	// The final review of the round found that wording contradicting the prompts and the intermediate-events guide,
	// which ask the user BEFORE the call and send the flag on the first call: the descriptions became "After a user
	// yes to the signal reach, asked before or on refusal; never unasked." / "... stranding parked runs ..." and the
	// sentence "A signalThrow reaches other processes: ask the user first.". Paid by SWAP: modify's formula clause
	// lost "it is an expression" and a trailing "measured", and validate-process-graph's nodes field lost its handle
	// gloss and two of its four example data-ids. Measured: create 35067, modify 35051, describe 35053 - 5, 21 and
	// 19 bytes of headroom; the seven-contract wire bundle 18994 bytes (6 under 19000).
	// The full review that followed shortened confirm-running-instances to "Only after a user yes to the runs a
	// refusal counted; never unasked." (the user must see the counts the refusal gives): modify 35033, the wire
	// bundle 18976. Two asks did not fit and were left out on purpose: restoring "its name" in create's "ask the user
	// first" (create has 5 bytes of headroom), and the throw sentence on modify-business-process-as-new-version (about
	// 58 bytes on the wire, which has 24). That tool takes modify's operations and sends the reader to modify's
	// description for them, its confirm-signal-throw field says when to set the flag, and the server refuses an
	// unconfirmed throw unsaved, so the omission loses no gate.
	//
	// ENG-92720 (2026-12-25, the message start) added messageStart to create's type list and block clause, to modify's
	// two block lists and guide pointer, to describe's read-back clause and to both floor clauses. Paid by SWAP: the
	// floor clauses dropped timerWait, signalWait, signalThrow, messageWait and messageThrow, which each description
	// still names in its block lists. Measured by lowering the ceiling: create 35046, modify 35047, describe 35067 -
	// 26, 25 and 5 bytes of headroom. Merged with describe's page-parameter clause (2026-12-28): 10 bytes over, paid
	// by SWAP - "and never 'off by default' either" became "nor 'off by default'". That leaves create 35042, modify
	// 35045, describe 35069 - 30, 27 and 3 bytes of headroom.
	//
	// The 1.6.6.298 cut made modify's compile clause name an edit of a process the runtime does not interpret: modify
	// 35101 as first worded, 29 over. Paid by SWAP inside the same clause: "do NOT run compile-creatio or infer a need
	// from a raw VwSysProcess read" says the two prohibitions once and drops the quotes, and "instead" went. Measured:
	// modify 35064 - 8 bytes of headroom.
	//
	// The describe warnings change (2026-12-30) named warnings in describe's REPLY SIZE clause, with one sentence on what
	// to do about them. Paid by SWAP: describe lost the quotes of selection, Column from this selection, not written, off,
	// off by default, Log activity, show page automatically, Create a list of results by column, Connected to and the two
	// inSync readings (twelve bytes a pair) and a doubled space. Measured by lowering the ceiling: modify 35070, describe
	// 35061, create 35048 - 2, 11 and 24 bytes of headroom. The review made that sentence conditional ("If the reply has
	// warnings, read them first: ..."): describe 35056 - 16 bytes of headroom.
	private const int MaxToolContractSerializedBytes = 137 * 256;

	// The seven-process-contract bundle is measured as it goes ON THE WIRE - serialized with the MCP result
	// options (McpResultSize: McpResultJsonEncoder, nulls omitted) - against 19 000 bytes, the inline limit the
	// CAADT release gate is budgeted against. Copilot CLI returned results of up to ~19.8 KB inline and spilled
	// ~20.7 KB and over to a file in release build 16156272 and the ENG-99970 A/B on creatio_3 (October 2026); the
	// 21.3 KB that InlineReplyBudgetBytes cites is the smallest spill the earlier ENG-100154 transcripts happened
	// to contain, inside the same bracket. The bundle is NOT held to InlineReplyBudgetBytes: Fit measures with the
	// default encoder, which escapes for HTML and writes every null, so it overstates the wire size - by about
	// 1 KB here - and keeps fitting conservative. ENG-102797 spends that difference: the short create- and
	// modify-business-process contracts carry their call shapes, so Fit's measure of this bundle stays over
	// 18 432 even all short (pinned below) while the reply the agent receives stays inline.
	//
	// ENG-96505 added "fileProcessing" to the create call shape's block list, which is never cut: 17 bytes, taking
	// the bundle from 18986 to 19003 on the wire. Paid by a reviewer-approved trim of kept short-form text (Q20):
	// modify-business-process-as-new-version's permanence sentence, kept by its safety marker, lost its opening
	// "Note that " (10 bytes). The gate-review follow-ups (the activity-result sentence, the access-rights hazard, the
	// fileProcessing entry in validate-process-graph's buildable list, describe's warn-and-ignore clause) carry no
	// safety marker, so no short form keeps them and the bundle did not move. Re-measured by lowering this guard: 18993
	// bytes on the wire at the time - 7 bytes under it. That figure went stale when a later commit retired a marked
	// sentence: re-measured on 2026-10-19 (ENG-96506, whose additions carry no safety marker and leave the bundle
	// where it was), the bundle is 18815 bytes on the wire - 185 bytes under this guard. Re-measured on 2026-10-29
	// (ENG-95985) by lowering this guard: 18832 bytes before the Send email attachments text and 18832 after it - the
	// additions carry no safety marker, so no short form keeps them - 168 bytes under this guard.
	//
	// ENG-92710 (2026-11-04) re-measured by lowering this guard: 18832 bytes with its description text, which carries no
	// safety marker; "webService" in the create call shape's block list landed with the rebundle that declares
	// the block: re-measured then, 18845 bytes - 155 under this guard.
	//
	// ENG-103990 (2026-11-10, rebased onto ENG-92710) re-measured by lowering this guard: "mergeFrom?" in the create
	// call shape's parameter shape, which is never cut, brings the bundle to 18855 bytes - 145 under this guard. Its
	// description text carries no safety marker, so no short form keeps it. Unchanged on the 1.6.6.152 base (2026-11-11).
	//
	// ENG-105557 follow-up (2026-11-16) re-measured by lowering this guard: the gloss on "filter?" in the create call
	// shape's element shape, which is never cut, is the sentence the process-data-source-filters guide's gate quotes
	// ("any of several lookup records is ONE condition with values"). It adds 61 bytes and brings the bundle to 18914
	// bytes - 86 under this guard.
	//
	// ENG-96034 (2026-11-13) re-measured by lowering this guard: "chatMessage (sendChatMessage)" in the create call
	// shape's block list, which is never cut, brings the bundle to 18881 bytes - 119 under this guard. Its description
	// text carries no safety marker, so no short form keeps it. Merged with the ENG-105557 follow-up above
	// (2026-11-17) and re-measured the same way: 18942 bytes - 58 under this guard.
	//
	// ENG-91849 (2026-11-18) re-measured by lowering this guard: "timer (timerStart)" in the create call shape's block
	// list and "setTimer {elementName, timer}" in the modify operation list, both never cut and both required by the
	// short-form drift test, brought the bundle to 18994 bytes; the description swaps above that fall in kept short-form
	// text took it to 18990 - 10 under this guard. The next call-shape entry has to pay for itself here.
	// Gate 1 (same day): the confirm-before-save sentence carries a safety marker, so create's and modify's short forms
	// keep it - 19137 bytes as first worded, 137 over. Paid by SWAP: the sentence was shortened to "A timerStart runs
	// unattended: ask the user to confirm its schedule first."; modify's "Name the OUTCOME ..., never repeat the
	// condition" became "..., not the condition" (a naming hint the 'never' marker kept by accident, not a duty);
	// modify's "Identify the process by name (schema code) or uid." was joined to the next sentence, so it no longer
	// fills the lead (the call shape already names process-name | process-uid); and the em dashes of
	// modify-business-process-as-new-version and set-active-business-process-version became '-' (two bytes each on the
	// wire) - except the one in set-active's FIRST sentence, the compact-index purpose ClioRing reads. Re-measured by
	// lowering this guard: 18996 bytes - 4 under it. The later process-timer-start pointer sits in
	// field text no short form keeps, so it does not move this figure.
	//
	// ENG-108506 (2026-12-11) re-measured by lowering this guard: "creatioAi (callCreatioAi)" in the create call
	// shape's block list, which is never cut, is in; its description text carries no safety marker, so no short form
	// keeps it. 18765 bytes on the wire - 235 under this guard.
	//
	// ENG-92722 (2026-12-16) re-measured by lowering this guard: 18765 bytes on the base. "timerWait", "signalWait",
	// "signalThrow", "messageWait" and "messageThrow" in the create call shape's block list, which is never cut, and
	// the confirm-before-save sentence "A signalThrow reaches other processes: ask the user to confirm its name first."
	// in create and modify, which both short forms keep for its safety marker, bring the bundle to 18991 bytes - 9
	// under this guard. The sentence was worded short for this guard. The rest of its text carries no safety marker,
	// so no short form keeps it. The next kept sentence or call-shape entry has to pay for itself here.
	//
	// ENG-92722 QA round (2026-12-18): the four consent fields above (an input field is never cut) brought the bundle to
	// 19496 bytes with one-sentence descriptions, 496 over. Paid by the same swaps, whose shortened first sentences are
	// what the short forms keep: 18941 bytes on the wire - 59 under this guard. The consent descriptions that then
	// said what the user agrees to and when, with the swaps recorded at MaxToolContractSerializedBytes, measured 18978
	// bytes on the wire - 22 under this guard.
	//
	// ENG-92720 (2026-12-25): "messageStart" in the create call shape's block list (16 bytes) brought the bundle to
	// 19005 bytes, 5 over. Paid by SWAP: set-active-business-process-version states the one-of rule once, on
	// version-name, as modify does. Measured by lowering this guard: 18978 bytes on the wire - 22 under it.
	//
	// ENG-91847 delivery 2 (2026-12-29): the search argument of list-user-tasks (a field is never cut) and the sentence
	// that sends a caller to it brought the bundle to 19284 bytes, 284 over. Paid by SWAP: the details of the search
	// moved behind the lead of list-user-tasks, its lead says the rest in fewer words, and
	// set-active-business-process-version and modify-business-process-as-new-version lost words that said the same
	// twice. Measured by lowering this guard: 18984 bytes on the wire - 16 under it.
	private const int MaxInlineWireReplyBytes = 19_000;

	[Test]
	[Category("Unit")]
	[Description("The compact discovery index returned by a no-arguments get-tool-contract call - one line per tool plus the legend - stays within its byte budget, which sits below the size at which an agent CLI spills a tool result to a file.")]
	public void GetToolContracts_ShouldKeepCompactIndexSerializedSizeWithinBudget_WhenCalledWithoutToolNames() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse response = tool.GetToolContracts();
		int payloadBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(response));

		// Assert
		response.ToolIndex.Should().NotBeNullOrEmpty(
			because: "a no-arguments call is the discovery entry point and must answer with the compact index");
		payloadBytes.Should().BeLessThanOrEqualTo(MaxToolIndexSerializedBytes,
			because: $"the line index is paid on every discovery call, and every session makes one; measured {payloadBytes} bytes against the {MaxToolIndexSerializedBytes}-byte ceiling. Past {MaxInlineWireReplyBytes} bytes it spills to a file in an agent CLI - shorten the purpose cut or the legend before raising this");
		MaxToolIndexSerializedBytes.Should().BeLessThanOrEqualTo(MaxInlineWireReplyBytes,
			because: "a ceiling raised past the spill line would let the index grow back into the read-back it was cut to remove");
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
	[Description("No single tool's FULL contract exceeds the per-fetch byte budget, ratcheting what the complete contract costs an agent that asks for it with detail=full.")]
	public void GetToolContracts_ShouldKeepLargestContractWithinBudget_WhenEveryIndexedToolIsNamed() {
		// Arrange
		// Every tool is resolved BY NAME, one call each, exactly as an agent reaches a long-tail tool, and
		// with detail=full: since ENG-100154 a default named lookup is FITTED to one inline reply, so without
		// it the largest contracts would be measured in their short form and this ratchet would pass while
		// measuring nothing. (A no-names detail=full is not the same request - it answers from
		// CanonicalToolNames, the CURATED catalog only, and would drop every uncurated tool, which is where
		// the unbounded [Description] attributes actually live.)
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] toolNames = (tool.GetToolContracts(new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail)).Index ?? [])
			.Select(entry => entry.Name)
			.ToArray();

		// Act
		(string Name, int Bytes)[] resolved = toolNames
			.Select(name => {
				ToolContractDefinition? contract = tool
					.GetToolContracts(new ToolContractGetArgs([name], ToolContractShortForm.FullDetail))
					.Tools?.SingleOrDefault();
				return (
					Name: name,
					Bytes: contract is null
						? 0
						: Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(contract)));
			})
			.ToArray();
		(string Name, int Bytes) largest = resolved.MaxBy(entry => entry.Bytes);

		// Assert
		toolNames.Should().NotBeEmpty(
			because: "the compact index enumerates every tool the ratchet has to cover");
		// GetToolContracts catches every exception and answers Success:false with Tools left null, so a
		// contract that blows up is measured as 0 characters and silently drops out of the ceiling below.
		// Without this guard the ratchet cannot tell "this tool's description is small" from "this tool
		// stopped being measured", and the headline case it exists for could vanish while the test stays
		// green. (get-tool-contract itself is absent from the index by design and so is not measured here.)
		resolved.Should().OnlyContain(entry => entry.Bytes > 0,
			because: "a name the compact index advertises whose contract does not resolve would be counted as zero and escape the ceiling");
		string leaderboard = string.Join(", ", resolved
			.OrderByDescending(entry => entry.Bytes)
			.Take(3)
			.Select(entry => $"{entry.Name} {entry.Bytes}B"));
		largest.Bytes.Should().BeLessThanOrEqualTo(MaxToolContractSerializedBytes,
			because: $"one get-tool-contract call must stay under {MaxToolContractSerializedBytes} bytes; largest three are {leaderboard}. If you did not edit the tool named first, check yours - this ceiling tracks the MAXIMUM, so any description crossing it fails here. Raising it is the moment to ask whether the text belongs in a [Description] at all");
	}

	[Test]
	[Category("Unit")]
	[Description("A default named lookup of ANY single tool fits one inline reply (ENG-100154), so reading a contract is one turn and never a spill to a file that the agent then greps back in pieces.")]
	public void GetToolContracts_ShouldFitEverySingleToolLookupInline_WhenDetailIsOmitted() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] toolNames = (tool.GetToolContracts(new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail)).Index ?? []).Select(entry => entry.Name).ToArray();

		// Act
		(string Name, int Bytes, string? Detail)[] replies = toolNames
			.Select(name => {
				ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs([name]));
				return (Name: name, Bytes: Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(reply)),
					Detail: reply.Tools?.SingleOrDefault()?.Detail);
			})
			.ToArray();

		// Assert
		toolNames.Should().NotBeEmpty(because: "the compact index enumerates every tool this guard has to cover");
		replies.Where(reply => reply.Bytes > ToolContractShortForm.InlineReplyBudgetBytes)
			.Select(reply => $"{reply.Name} {reply.Bytes}B")
			.Should().BeEmpty(
				because: $"a single default lookup must fit {ToolContractShortForm.InlineReplyBudgetBytes} bytes; a tool "
					+ "listed here does not fit even in its short form, so its short form keeps too much");
		replies.Where(reply => reply.Detail is not null).Should().NotBeEmpty(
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

	// sync-schemas does not fit the budget whole, so its short form is the smallest reply it has: once that
	// outgrows InlineReplyBudgetBytes there is nothing left to cut and the single-lookup guard fails in an
	// unrelated PR.
	private const int SyncSchemasContractHeadroomBytes = 1024;

	[Test]
	[Category("Unit")]
	[Description("A default sync-schemas lookup, already in its short form, leaves at least 1024 bytes under the inline reply budget, so a new field does not push it over in an unrelated change.")]
	public void GetToolContracts_ShouldKeepHeadroomUnderTheInlineBudget_ForSyncSchemas() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName]));
		int bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(reply));

		// Assert
		bytes.Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes - SyncSchemasContractHeadroomBytes,
			because: $"the sync-schemas reply is {bytes} bytes; keep at least {SyncSchemasContractHeadroomBytes} bytes under "
				+ $"the {ToolContractShortForm.InlineReplyBudgetBytes}-byte budget, and shorten a description (the results and "
				+ "resume-plan output fields are kept whole) or move reference text to docs/commands/sync-schemas.md rather "
				+ "than lower this margin");
	}

	[Test]
	[Category("Unit")]
	[Description("The short form of sync-schemas keeps the sentence that only an explicit modify changes a column type; longer sentences before its end push it past the cut.")]
	public void GetToolContracts_ShouldKeepTheColumnTypeRule_InTheShortSyncSchemasContract() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName]));

		// Assert
		reply.Tools!.Single().Description.Should().Contain("only an explicit `modify` changes a type",
			because: "agents get the short form by default and must learn that a create never changes a column's type");
	}

	[Test]
	[Category("Unit")]
	[Description("The request measured in the CAADT transcripts - the seven process-designer contracts in ONE call, 34 KB for one of them in full - fits one inline reply by default, measured as it goes on the wire (ENG-100154, ENG-102797).")]
	public void GetToolContracts_ShouldFitTheSevenProcessDesignerContractsInline_WhenRequestedTogether() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] processTools = [
			"create-business-process", "modify-business-process", "describe-business-process",
			"validate-process-graph", "list-user-tasks", "modify-business-process-as-new-version",
			"set-active-business-process-version"
		];

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs(processTools));
		long replyBytes = McpResultSize.Of(reply);

		// Assert
		reply.Tools.Should().HaveCount(processTools.Length,
			because: "fitting shortens contracts, it never drops one the caller asked for");
		replyBytes.Should().BeLessThanOrEqualTo(MaxInlineWireReplyBytes,
			because: $"this exact request answered with well over 100 KB before ENG-100154 and was grepped back in "
				+ $"pieces through the shell; measured {replyBytes} bytes on the wire");
	}

	[Test]
	[Category("Unit")]
	[Description("The ENG-102797 trade, pinned: the default lookup of the seven process-designer contracts returns every one of them short - the floor, as it did before the call shapes - and, with both process-write shapes, Fit's own measure of that floor is over its budget, so Fit stops for want of anything left to cut rather than because the reply fits. A change that keeps one of the seven whole, or that brings the floor back under Fit's budget, fails here, so the trade is re-decided instead of drifting. The wire size of that reply is the guard above.")]
	public void GetToolContracts_ShouldReturnEverySevenProcessDesignerContractShort_WhenTheCallShapesOutgrowFitsBudget() {
		// Arrange
		ToolContractGetTool tool = BuildToolOverDefaultSurface();
		string[] processTools = [
			"create-business-process", "modify-business-process", "describe-business-process",
			"validate-process-graph", "list-user-tasks", "modify-business-process-as-new-version",
			"set-active-business-process-version"
		];

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs(processTools));
		string[] shortened = [.. reply.Tools!
			.Where(contract => contract.Detail == ToolContractShortForm.ShortDetail)
			.Select(contract => contract.Name)];
		int fitMeasure = ToolContractShortForm.MeasureBytes(reply);

		// Assert
		shortened.Should().BeEquivalentTo(processTools,
			because: "Fit shortens the largest contract first and needs all seven short to get as close to its "
				+ "budget as it can; every short form keeps its safety duties, and a contract kept whole here would "
				+ "be a change in what this bundle costs on the wire");
		fitMeasure.Should().BeGreaterThan(ToolContractShortForm.InlineReplyBudgetBytes,
			because: $"Fit measures the all-short reply at {fitMeasure} bytes with the default encoder: the call "
				+ "shapes spend Fit's margin over the wire size. If this fails the bundle fits Fit's budget again, and "
				+ "the CallShapes remarks, InlineReplyBudgetBytes and the knowledge record about fitting must say so");
	}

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
		return new ToolContractGetTool(registry, bundledPackageCatalog: UnreadableBundledPackageCatalog());
	}

	// The install tools' contracts carry an `installs` field at serve time (ToolContractInstalls). It is measured
	// at its largest: an unreadable archive, whose diagnosis names the full path clio expected it at.
	private static IBundledPackageCatalog UnreadableBundledPackageCatalog() {
		IBundledPackageCatalog catalog = Substitute.For<IBundledPackageCatalog>();
		catalog.IsBundled(Arg.Any<string>()).Returns(true);
		catalog.TryGetVersion(Arg.Any<string>(), out Arg.Any<PackageVersion>(), out Arg.Any<string>())
			.Returns(call => {
				string packageName = call.Arg<string>();
				call[1] = null;
				call[2] = $"This clio installation does not carry the bundled {packageName} archive - it was expected "
					+ $"at '/home/a-fairly-long-user-name/.dotnet/tools/.store/clio/8.1.0.173/clio/8.1.0.173/tools/net10.0/any/{packageName}/{packageName}.gz'. "
					+ "Reinstall or update clio itself.";
				return false;
			});
		return catalog;
	}
}
