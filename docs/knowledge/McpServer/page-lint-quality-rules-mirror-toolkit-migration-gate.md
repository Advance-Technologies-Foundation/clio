---
description: The CAADT toolkit's Classic-to-Freedom migration gate blocks on these page-lint rule ids; its v2 branch reads them from clio lint-page through an advisory policy table, its main still holds an own copy; keep rule ids, data and that policy in step
applies-to:
  - clio/Command/McpServer/Tools/PageBodyAstLinter.Quality.cs
  - clio/Command/McpServer/Tools/PageBodyAstLinter.Runtime.cs
  - clio/Command/McpServer/Tools/PageBodyAstLinter.Config.cs
  - clio/Command/McpServer/Tools/PageBodyAstLinter.FieldChange.cs
  - clio/Command/McpServer/Tools/PageBodyAstLinter.RepeatedBlock.cs
  - clio/Command/LintPageCommand.cs
  - clio/Command/McpServer/Tools/DocumentedRequestCatalog.cs
  - clio/Command/McpServer/Tools/PageValidateTool.cs
  - clio/Command/McpServer/Tools/ComponentRegistryClient.cs
  - clio/Command/McpServer/Tools/PageUpdateTool.cs
ticket: ENG-109943
date: 2026-12-11
---

**What is true** — the twelve code-quality rules of `PageBodyAstLinter.Quality.cs`
(`function-too-long`, `handler-too-many-nested-functions`, `duplicate-function-in-page`,
`catch-log-only`, `catch-discards-error`, `numeric-comparison-type`, `sequential-independent-awaits`,
`guid-literal-data-reference`, `handler-without-next`, `designer-readonly-binding`,
`rights-read-not-batched`, `classic-api-in-freedom-code`) and their thresholds (60 lines, 3 nested
functions, 2 sequential independent awaits) are a BLOCKING `--verify` gate on the pages the
`classic-to-freedom-migration` engine of `creatio-ai-app-development-toolkit` builds; here they are save-time
warnings only. How the toolkit gets them depends on its branch. On `feature/ENG-106456-migration-improvements-v2`
(ENG-108580) the toolkit keeps no copy: `--verify` runs `clio lint-page` on each built page and its modules, and its
policy table (`engine/clio-lint.mjs`, `CLIO_RULES` and `POLICY`) decides per rule id; a rule the table does not mark
advisory blocks, and a rule id it does not know is shown as a noted `clio-rule-not-in-policy`. On the toolkit's `main`,
until v2 merges there, `engine/quality.mjs` still holds its own copy under the same ids and numbers (its numeric
bindings count only a `const`).
Both sides also lint the client modules a page imports (`TryLintClientModule`, reached through
`validate-page` with a module body and on every `update-client-unit-schema` save, which returns the
findings as `warnings`) with the single-node and per-function rules: function length,
log-only catches, catches that drop the error, bare numeric `comparisonType`, sequential independent loads,
rights read in more than one server call, Classic API, and record ids. A record id
held by a module's `const` data declaration (a literal, an object or array literal, `Object.freeze` of one)
is the named constant the rule asks for and is not reported; one used in module code is. The toolkit
reports module record ids too, blocking on one the project's constants module already holds. The three
rules driven by a page's `handlers` section (`handler-too-many-nested-functions`,
`duplicate-function-in-page`, `handler-without-next`) do not run over a module body.
A `define` is a page, not a module, when the object its factory returns (directly or through a `const`)
has a view/model config section, or two or more of `handlers` / `converters` / `validators`; a module that
exports one of those three alone is a shared client module.
`handler-without-next` follows a block handler path by path. It accepts the handler when some `return`
gives the result of `next.handle(request)`, the body never runs off its end, and on every path where that
call may already have run every `return` gives the result. A `return` (or `throw`) reached before the call
runs is a deliberate stop (`if (child) { return openChild(request, child); } return next?.handle(request);`),
whichever branch it is written in; a path that runs off the end is not (a forgotten `else`). A switch case
starts from the switch's entry and from the case that falls into it; `break` leaves the switch or loop;
a loop body is judged from the loop's entry and again from "the call has run" when a pass can call next
and go round, and an endless `while (true)` / `for (;;)` goes on past itself only through `break`. Both sides word the findings the same: no
`return` gives the result, a `return` reached after the call does not give it, and the body can reach its
end without a `return` (before or after the call).
`catch-discards-error` reports a catch that neither rethrows the error, names it, logs it, calls a function
named for showing or reporting it (`showMessage`, `notifyUser`, `logError`, `console.*`; not `logout`) nor
sends a dialog or notification request (`crt.ShowDialogRequest`); a catch that only logs stays
`catch-log-only`. `designer-readonly-binding` reports each `readonly` bound to an attribute in the view config:
here a warning, in the toolkit a manual check after a Designer edit that does not block.
`rights-read-not-batched` counts the server requests for rights one source (a page section or a module) makes:
a direct call is one, a call of a helper of the source as many as the helper makes, and a request in a loop or
an iteration callback twice; it reports two or more. A helper in a module called from page handlers counts
as one read in the module.
`numeric-comparison-type` reports a comparison code that is a number literal, or a name or `table.member`
(`table["member"]`) the same source binds to one: `const EQUAL = 3`, or a local table such as
`const WIRE = { Equal: 3 }` (also through `Object.freeze`), nested to any depth
(`const ESQ = { comparison: { equal: 3 } }`, read as `ESQ.comparison.equal`). An entry that a later same key, spread or computed key
can replace is not read as a number. Scope is not tracked, so only a name declared once in
the source (`const`, `let` or `var`) and never written counts; a name declared twice, assigned, or incremented
(`x++`, `WIRE.Equal++`) is not read as a number. `fixed-wait-before-read` reads a named delay through the same
bindings. `sdk.ComparisonType.Equal` is bound nowhere in the source and passes. `classic-api-in-freedom-code` reports a string or template literal holding a DataService path
(`DataService/` at its start or after a `/`) and a read of the Classic `Terrasoft` global (`Terrasoft.x`,
`globalThis.Terrasoft`, `window.Terrasoft`, `self.Terrasoft`).
Nine more toolkit gate rules were ported in ENG-108577 under the same ids, all warnings here:
`fixed-wait-before-read`, `undocumented-platform-api`, `unchecked-write-result`, `paged-read-loop`
(`PageBodyAstLinter.Runtime.cs`), `widget-filter-pinned-record`, `generated-id-not-unique`,
`request-without-sender` (`.Config.cs`), `field-change-saves-record` (`.FieldChange.cs`) and
`repeated-block-in-module` (`.RepeatedBlock.cs`, the toolkit's near-copy thresholds: 9 steps, 5 own,
order 0.8, size ratio 2.5). clio only DETECTS: every finding carries a `data` object with the facts
(delay, record id, attributes, request name), and the toolkit decides the severity from it, so a
severity change is a toolkit-only change but a detection change is not. `undocumented-platform-api`
reads the request registry plus the `page-schema-handlers-requests` guide and is SKIPPED (never
passed) when either is missing; it runs in `validate-page`, `lint-page` and `update-page` with validation on.
`update-page` reuses the version its validation already resolved and never probes for the lint: a version endpoint
that stalls must not hold up the confirmation of a save. So `update-page` with validation off and
`update-client-unit-schema` (no version is known during that save) skip the rule, as does a probe that fell back to
`latest`, because another version's list would warn on requests the target documents. `sync-pages` skips it too.
Both read the registry from the local cache only, for exactly the version asked (never the CDN, never
`latest` in its place): an advisory rule must not make `validate-page` wait on the network before its
syntax diagnostics, and must not check a page against another version's requests. An uncached version
skips the rule until `clio component-registry-refresh --version <x.y.z>` caches it. The cache-only read skips the
`CLIO_REQUEST_REGISTRY_LOCAL_FILE` override on purpose: it is one file for every version, so it cannot prove the
version the check compares. `lint-page` is also
exempt from the startup autoupdate (`Program.ShouldSkipUpdateCheck`), so a lint never contacts the
publisher or swaps the request guide mid-run. A file that does not parse is a `syntax-error` finding (exit 0), not a
failed run, so the toolkit still gets the other files' findings. `repeated-block-in-module` compares functions of at
most `MaxComparedBlockSteps` steps and stops at `MaxComparedStepPairs` per module, smallest functions first: a huge
module can miss a repeat among its largest functions in validate-page and module saves, by design, to keep them
interactive. `lint-page` (uncapped) applies neither bound, so it stays complete against the toolkit's `nearcopy.mjs`.
The guide half is a regex (`crt.\w+Request`) over the published guide TEXT in clio-knowledge, so
rewording that guide so it stops naming a request makes clio report the request as undocumented.
`request-without-sender` runs only in `lint-page` (`PageLintOptions.Modules` set): `validate-page`
and the save paths do not know the page's modules, which may send the request. `lint-page` prints all findings uncapped for the toolkit to consume; the
save paths keep the per-rule caps. Known divergences: clio follows page-local functions for
`field-change-saves-record`, treats a function declaration as named in `paged-read-loop`, and counts
any string literal of the page or its modules as a sender in `request-without-sender`. `fixed-wait-before-read` skips a
delay that is not finite, at most 0 or over 2147483647 ms: a browser timer runs it at once, and a non-finite number
in a finding's `data` cannot be written as JSON (`lint-page` would lose the whole report).
The conformance corpus `clio.tests/Command/McpServer/Fixtures/lint-conformance/` pins the expected
findings of all 21 page rules (and of the three C# source-schema rules, see
`csharp-schema-lint-mirrors-toolkit-csharp-engine.md`) on synthetic fixtures; port a changed toolkit fixture there.
On the toolkit's `main` nothing is shared: its engine parses the built page with its own vendored acorn. On v2 the
toolkit reads this linter's report, recorded per rule under its `engine-tests/classic-to-freedom/fixtures/clio-lint/`
and checked against a live clio by hand (`clio-lint-conformance.mjs`).

**Why it is this way** — the toolkit first kept its own copy so the gate ran offline with no clio version coupling.
Two copies had to be moved together by hand, so ENG-108580 made clio the one detector: the toolkit decides only
what a finding does to the run. The coupling that brought is handled there: a clio without `lint-page` (older than
its `CLIO_LINT_PAGE_RELEASE`) gives no findings, and the gate rows then block with the update command instead of
passing. The save-time warnings, in turn, reach every flow that writes a page, not only the migration.

**What breaks if you ignore it** — "change both sides" now means: a rule id or the shape of its `data` changed here
must move the toolkit's `CLIO_RULES`, its `POLICY` predicates and its recorded reports in the same step. A renamed id
drops the finding onto the noted `clio-rule-not-in-policy` row, so a page the gate should block passes; a changed
`data` field silently changes what the advisory predicates decide. A detection change here reaches the v2 gate only
with a clio release that has it, so raise the toolkit's `CLIO_LINT_PAGE_RELEASE` when the gate depends on it. Until
v2 merges into the toolkit's `main`, a detection change made here only still disagrees with `main`'s own copy: an
agent sees a warning when it saves a page in clio while that toolkit passes the same page at `--verify` (or the other
way round).
