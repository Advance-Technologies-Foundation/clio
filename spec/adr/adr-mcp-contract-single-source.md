# ADR: mcp-contract-single-source — the tool declares, the readers project

- **Status:** Proposed (prototype in this PR)
- **Date:** 2026-12-10
- **Deciders:** Alex Kravchuk (author), clio maintainers (reviewers of the draft PR)
- **Relates to:** [spec-mcp-tool-facts.md](../prd/spec-mcp-tool-facts.md),
  [adr-mcp-tool-facts.md](adr-mcp-tool-facts.md), PR #2073, knowledge records GH-1185 and ENG-94385
- **Supersedes in part:** [adr-mcp-tool-facts.md](adr-mcp-tool-facts.md)'s choice of a catalog over an attribute
  on each tool method — for `download-package` only; every other tool stays in the catalog

## Context

Every MCP tool's machine-readable declaration is duplicated across four hand-synced places, and the
duplication has broken silently three times (the records above). PR #2073 shows the cost: 23 files and
~2,257 lines for one tool whose logic is 646 lines, including three sibling tools having their shipped
descriptions shortened to pay a byte budget the new tool triggered.

The declarations differ in KIND:

1. **Mechanical facts** — effect, scope, connections, rebuilds-environment, host-paths, passthrough
   posture. Pure data; two copies can only ever be one copy.
2. **Curated prose** — flows, examples, anti-patterns, per-field warnings, deprecation notes. Authored
   value a reflection cannot express; a generator would flatten it.

The current design treats both as "the contract" and maintains copies of both.

## Decision

**D1. One attribute per tool: `[McpToolDeclaration]`.** The mechanical facts move into an attribute on
the tool method, next to `[McpServerTool]` and `[McpToolExecution]`:

```csharp
[McpToolDeclaration(
    Effect = McpToolEffect.Read,
    RebuildsEnvironment = McpToolEnvironmentImpact.None,
    Scope = McpToolScope.Environment,
    Connections = McpToolConnections.None,
    Passthrough = McpToolPassthroughClassification.NotApplicable)]
[McpToolHostPathFact("destination-folder", Kind = McpHostPathKind.Folder, Access = McpHostPathAccess.Write)]
[McpToolNotHostPathFact("file-name",
    "a bare file name clio writes directly inside destination-folder; a directory part is refused")]
```

Each list axis is a REPEATED attribute on the tool method (`AllowMultiple = true`, one attribute per
entry), not a nested array: C# attribute arguments accept only constants, typeof expressions and arrays of
attribute parameter types — never an arbitrary attribute instance — so a repeated nested attribute is the
only shape that carries per-entry values without parallel arrays that can silently misalign.

The attribute is the single source of truth for the mechanical facts. Readers (`McpToolFactsReader`,
`_meta["clio/facts"]` attachment, the passthrough classification test) project from it.

**D2. The JSON catalog becomes a migration shim, then dies.** `McpToolFactsReader.TryGet` resolves in
order: attribute first, catalog entry second, and `McpToolFactsReader.Declared` is that same merged view
for every rule over the facts. While both exist, a coverage test fails and says whether they agree (the
check that a move was exact); the raw catalog is read only by that stale-entry check. An argument entry
that leaves its effect out reads back unspecified in both sources and fails the coverage test.
When the last tool migrates, `mcp-tool-facts.json` is deleted with the PR that migrates it. No constant,
no parallel registry, no "source of truth" ambiguity survives.

**D3. Curated contracts stay curated.** `ToolContractGetTool.Build*()` keeps its prose: flows, examples,
anti-patterns. Its MECHANICAL parts (which error codes exist, which fields the output has) become
derivable from the tool's result record and error-code constants — the `ODataReadErrorContract` precedent
already derives codes from constants; extend that pattern. A generated contract that drops the prose is
worse than none.

**D4. The byte budget stays a test, not a rule.** The tool-index budget keeps counting serialized bytes
(it measures what a host actually pays). What changes: when declarations move into attributes, shortening
a sibling's first sentence to pay a stranger's budget is visible in the declaration's diff, not buried in
a test constant's comment.

**D5. Passthrough classification projects, it does not duplicate.** The attribute's posture takes the
registry's four values with their meanings (`Routed`, `Guarded`, `NotEnvironmentSensitive`,
`NotApplicable`). The guard builds ONE effective classification — the registry rows with each declared
posture laid over them — and every check reads it, so a declared `Routed`/`Guarded` tool still needs its
`RequiredCoverage` entry. The registry keeps rows only for unmigrated tools; a tool that declares a posture and
keeps a row (conflicting or equal) fails; `[McpToolDeclaration]` without `Passthrough` keeps its row by design.

## Scope of this PR and the duplication gate

New tools declare by attribute; existing tools stay in the catalog until their migration batch. The
catalog's names are pinned (`FactsCatalog_ShouldOnlyShrink_SoNewToolsDeclareByAttribute`), so it can only shrink.

This PR moves ONE tool, `download-package`, by design: it carries the mechanism and its guards, not a
migration batch. [adr-mcp-tool-facts.md](adr-mcp-tool-facts.md) chose the catalog over an attribute on each tool
method because its first cut, `[McpToolFacts(...)]` on about 250 methods, measured 15.3% duplication on new code
against the quality gate's 3% limit. This ADR does not claim that repeated attributes avoid that gate: how the
migration batches (phase 2) stay under the 3% new-code duplication gate is measured and decided in the first
batch PR, not here. That ADR is superseded in part: `download-package` declares its facts by attribute; every
other tool stays in the catalog.

## Rejected alternatives

- **Source generator emitting the whole contract (incl. prose).** Rejected: prose is authored value;
  a generator would either drop it or force it into attribute strings as long as the code it replaces.
- **Keeping the JSON catalog and generating attributes FROM it.** Rejected: direction is wrong — the
  facts belong to the tool, and a catalog keyed by string name is exactly how a renamed tool orphans an
  entry (the catalog has no compile-time link to the method).
- **One big registry class for all tools.** Rejected: it is the current design's failure mode; 270
  tools in one file is why the duplication is invisible.
- **Doing nothing.** Rejected by measurement: every tool added after these 270 pays the five-place sync, and the
  drift failures are already recorded, not hypothetical.

## Consequences

- A new tool's mechanical declaration is one attribute; its diff stops growing by facts/passthrough files.
- Migration is incremental and additive — no big-bang PR, no behavior change for unmigrated tools.
- Two sources coexist during migration; the disagreement test is the guard, and the guard dies with the
  catalog (D2), so the guard's cost is temporary.
- `ToolContractGetTool.cs` (8,654 lines) shrinks only as its mechanical parts become derivable — this is
  phase 2+, deliberately not promised here.