# PRD: mcp-contract-single-source — one declaration per MCP tool

- **Feature:** mcp-contract-single-source
- **Jira:** none yet — this PRD is the intake; the ADR records the decision
- **Status:** prototype in this PR, migration in follow-ups
- **Date:** 2026-12-10

## The problem, measured

Adding one MCP tool (`download-package`, PR #2073) touched 23 files and ~2,257 lines. The tool itself is
646 lines. The rest is **copies of the same declaration kept in sync by hand**:

Counts measured on master `91dcde6dd` (2026-12-17); a "tool" is one `[McpServerTool(Name = …)]` method,
so a tool class that serves several verbs counts once per verb.

| Declaration lives in | Count today | Duplicates |
|---|---|---|
| `[McpServerTool]` + `[McpToolExecution]` attributes on the tool method | 270 tools on 162 `[McpServerToolType]` classes | — (the primary) |
| `Data/mcp-tool-facts.json` | 270 tool entries (plus 85 by-argument entries inside them) | effect, scope, connections, host-paths — again |
| `ToolContractGetTool.Build*()` | 111 methods, 8,654 lines in ONE file | description, input schema, error codes — again |
| `PassthroughToolClassificationRegistry` (tests) | 270 `Classification` rows | passthrough posture — again |
| `McpCapabilityMap.md` + command docs | per tool | prose restating all of the above |

Drift is silent and has already been paid for three times:

- GH-1185 — `get-page`'s curated contract advertised fields the tool had dropped
  ([curated-tool-contract-drifts-silently](../../docs/knowledge/McpServer/curated-tool-contract-drifts-silently.md)).
- ENG-94385 — a curated contract asserted behaviour the code no longer had, and it is the ONLY description
  non-resident tools ever show
  ([curated-tool-contract-wins-over-the-description-attribute](../../docs/knowledge/McpServer/curated-tool-contract-wins-over-the-description-attribute.md)).
- PR #2073 — the tool-index byte budget forced three SIBLING tools to have their first sentences shortened
  so the new tool could fit; nothing in the code says why.

## Outcome

**One tool, one declaration.** A tool carries its machine-readable facts next to its method, in an attribute.
Every reader (facts `_meta`, `get-tool-contract`, tests) projects FROM that declaration instead of keeping a
parallel copy. The prose a reflection cannot express — flows, examples, anti-patterns, hints — stays curated,
because that is thinking, not duplication.

- A new tool's diff stops growing by five files. The declaration is one attribute on the method.
- Drift becomes impossible for the mechanical parts: there is only one copy.
- Migration is additive and incremental: the JSON catalog stays authoritative for tools that have not moved,
  and a coverage test fails when an attribute and the catalog disagree.

## Acceptance criteria

- AC-1: an attribute shape is specified (ADR) that covers everything `mcp-tool-facts.json` declares
  (effect, rebuilds-environment, scope, connections, by-argument, host-paths, not-host-paths) plus the
  passthrough classification.
- AC-2: a prototype tool (`download-package`) declares its facts in the attribute; the existing readers
  (`_meta["clio/facts"]`, coverage tests) consume them with no behavior change for any other tool.
- AC-3: the JSON catalog keeps working for the 269 unmigrated tools; a catalog entry or a passthrough
  registry row kept beside an attribute fails a test (saying whether the two agree), not production.
- AC-4: an HTML explainer page documents the problem, the mechanism and the migration for reviewers.
- AC-5: a knowledge record states what the code does not: which parts are projected, which stay curated.
- AC-6 (ci-gated): build + targeted unit tests green on the PR head.

## Out of scope

- Migrating the other 269 tools (phase 2; batched PRs after this mechanism is reviewed).
- Replacing `ToolContractGetTool.Build*()` wholesale — its curated prose (flows, examples, deprecations)
  is authored value, not duplication; only its mechanical parts may be projected later.
- The tool-index byte budget's shape (bytes vs sentences) — a separate discussion once declarations move.
- `BindingsModule`'s skip-list comments — working as intended.

## Proof

- Unit: the prototype tool resolves through `McpToolFactsReader` with zero catalog entries for it
  (the existing coverage test passes unchanged; a new test proves the attribute is the source).
- E2E (phase 2, when the first batch migrates): `tools/list` `_meta` unchanged for a migrated tool.

## Design

[adr-mcp-contract-single-source.md](../adr/adr-mcp-contract-single-source.md).
Explainer: [docs/mcp-contract-refactor.html](../../docs/mcp-contract-refactor.html).