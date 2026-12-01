---
description: every named get-tool-contract lookup - default, detail=short AND detail=full - is FITTED to one inline reply (18 432 bytes); large contracts come back SHORT, contracts that do not fit beside the others even short are named in omitted (skip-and-continue, not from the end), and ONE tool with detail=full is never short - a contract larger than one reply arrives as part 1/N and is read whole with part=2..N - so a test or tool that needs full text must read every part, and a duty survives shortening only when its wording carries a SafetyDuty marker
applies-to:
  - clio/Command/McpServer/Tools/ToolContractShortForm.cs
  - clio/Command/McpServer/Tools/ToolContractGetTool.cs
  - clio/Command/McpServer/Tools/McpToolRegistrySchemaContract.cs
  - clio.tests/Command/McpServer/ToolContractPayloadBudgetTests.cs
  - clio.tests/Command/McpServer/ToolContractShortFormTests.cs
  - clio.tests/Command/McpServer/ToolContractCompleteReader.cs
  - clio.mcp.e2e/Support/Mcp/ToolContractPages.cs
  - clio.mcp.e2e/DeleteDataElementContractToolE2ETests.cs
  - clio.mcp.e2e/ToolContractGetToolE2ETests.cs
  - clio.tests/Common/BundledProcessBuilderSource.cs
ticket: ENG-108230
date: 2026-11-30
---

**What is true** — a `get-tool-contract` call WITH `tool-names` never answers with more than
`ToolContractShortForm.InlineReplyBudgetBytes` (18 432 bytes, measured with the default encoder, which
over-counts the wire), whatever the `detail` (ENG-100154 for the default, ENG-108230 for `full` and `short`):

- Default and `detail=full`: every contract in full while the reply fits; otherwise the LARGEST are replaced,
  one at a time, by a short form marked `detail: "short"` and `full-contract-bytes`. A `full` reply that
  had to do this carries a `notice` naming the short ones and how to read each complete. `detail=short`
  shortens everything.
- Still over with every contract short: the reply PACKS (`ToolContractShortForm.Pack`). Contracts are taken
  in request order; one that does not fit beside those already taken is left out and named in `omitted`
  (plus the `notice`), and the ones requested after it are still tried. What was kept is then fitted again,
  and each short contract is tried in full once more (`ReExpand`), so a contract is short only when its full
  form does not fit beside the others, and one is omitted only when even its short form does not. The
  `same-as` pointers are computed on the kept set, so none names an omitted contract. A single contract is
  never omitted. Until 2026-11-30 the reply dropped contracts from the END instead: a seven-tool
  `detail=full` request whose SECOND contract was the large one (`sync-schemas`, 13.4 KB short) came back
  as one short contract in 8 KB of the 18 KB reply (CAADT build 16385358, phone-number-behaviors).
- ONE tool asked for with `detail=full` is never answered with its short form. That first version of
  ENG-108230 did so, and in the same CAADT build one agent spent an extra request on `part=1` and another
  built a process from the short form without noticing. Names that do NOT resolve beside that one tool (a
  typo next to `create-business-process`) do not change it either: part 1 is the same page, the not-found
  entries ride along when they fit, otherwise their names move into `notice`, otherwise the notice ends with
  `ToolContractShortForm.UnresolvedNamesNote`, which every page is packed with room for. Reserving room for
  the names themselves is not an option: the cut would then depend on the request, and `part=2` of a later
  call would continue a different page 1.
- A contract whose reply does not fit even alone (measured 2026-11-30: `create-`, `modify-`,
  `describe-business-process`, ~35 KB each, almost all description; `create-entity-`, `create-page-`,
  `update-entity-business-rules`, mostly input schema and examples) answers `detail=full` on that one tool
  with part 1 of N directly, and `part=2..N` returns the rest: `ToolContractShortForm.Paginate` packs the
  description (cut at sentence ends into runs of at most 400 characters), then each input field, output field
  and example, into pages that each fit; page 1 also carries every member that is not split; each page is
  marked `part: "k/N"` and its reply carries a `notice` spelling the next call
  (`Next call: get-tool-contract tool-names=[<tool>] detail=full part=<k+1>.`), which the page is packed with
  room for. Its short form's note says `detail=full part=1..N has all` instead of `detail=full has all`.
  Every one of them takes two pages; `ToolContractPayloadBudgetTests.MaxFullContractParts` fails a contract
  that needs a third. The runs are 400 characters, not 2 000, because at 2 000 the two pages of
  `create-` and `describe-business-process` left up to 1.9 KB unused each and the notice then cost a third.
- Lossless before lossy: in a reply over the budget, repeated error codes and output contracts are carried
  once (`same-as` naming the first contract carrying them), and a short contract leaves out its EMPTY
  `aliases`, `defaults`, `examples`, `fallback-flow` and `deprecations` (never null in a full contract, so a
  full contract's wire shape is unchanged). Output sharing runs AFTER shortening, so a `same-as` never points
  at an output that was trimmed later.

Which text a short form keeps is decided by word patterns, not structure: a description sentence carrying
a `SafetyDuty` marker ("explicit yes/confirm", "ASK FIRST", "must not", "irreversible", "permanent",
"destructive", "do not retry", "tell/ask/warn the user" at a clause start, "never" + a base-form verb from
a fixed list, ...), a field description matching the wider `FieldDuty` net, the lead (500 characters; 1 500
for a destructive tool whose description opens with its warning), the input schema with its required list
and validators, error codes, preconditions, flows, and for `create-` and `modify-business-process` the
`CallShapes` SHAPE block. Ordinary imperatives without a marker ("do NOT run compile-creatio") are dropped
from short forms by decision; the process guides carry them.

**Why it is this way** — Copilot CLI passes a tool reply whole up to 20 480 bytes and writes a larger one
to a file the agent pages back, one model request per slice. Copilot asks for `detail=full` on every
contract read, so before ENG-108230 that flag bypassed the fitting: release build 16383688 spilled
get-tool-contract replies of 96.5, 47.0, 46.9, 41.7, 33.0 and 20.0 KB, and the analysed run of 2026-11-17
spent 24 paging requests on the one-line 33 KB `create-business-process` contract (ENG-106667). The seven
process contracts the CAADT prompts request together fit only all short, with the lossless steps above, at
about 18.2 KB in Fit's measure - all seven, so the build bundle stays one call. Fitting `create-business-process`
alone in full would mean halving a 32 000-character description that the process guides cite rule by rule;
pages keep every rule and cost two inline replies instead of a spilled file.

**What breaks if you ignore it** — a test that asserts a large contract's description, examples or field
text through any named lookup asserts the SHORT form: it fails on deep text, and worse, it PASSES
VACUOUSLY if it measures size; through a single-tool `detail=full` it asserts PART 1 only. Read complete
contracts part by part: `ToolContractCompleteReader` (`GetCompleteContracts` / `ReadComplete`) in clio.tests,
`ToolContractPages` in clio.mcp.e2e. A test that asserts a multi-tool reply carries every requested contract
must accept `omitted`, and must not assume the omitted ones are the last requested. A new duty worded
outside the markers is silently dropped from a short form; add it to the hand-written
`ShortLookup_Should_KeepTheReviewedDuty` cases. Lengthening a process tool's lead, a marked sentence, a
field description or a call shape spends the seven-contract bundle's headroom - 123 bytes on 2026-11-30, after
describe-business-process gained its `part` argument (detail=full,
whose notice costs more than the default's), and
`GetToolContracts_ShouldFitAllSevenProcessDesignerContractsInline_WhenRequestedTogether` then reports an
omitted contract: pay by a swap - provenance first, then text a process guide already owns - never by
cutting a marked sentence, a refusal the caller acts on, or a consent flag such as `confirm-layout-change`.
Text past the lead with no marker reaches only the full contract and its pages.

A single-tool lookup can go short too: `update-page` sits near 18 KB on its own, so a few more words in one
of its fields make the default lookup short and cut every field to its first sentence;
`GetToolContracts_ShouldKeepHeadroomUnderTheInlineBudget_ForUpdatePage` holds 512 bytes of room.
