---
description: a migrated tool's facts live in its [McpToolDeclaration] attribute next to the method, and McpToolFactsReader resolves declaration FIRST and the JSON catalog second; while both exist the coverage test fails and says whether they agree, and the catalog dies with the last migration
applies-to:
  - clio/Command/McpServer/McpToolDeclaration.cs
  - clio/Command/McpServer/McpToolDeclarationScanner.cs
  - clio/Command/McpServer/McpToolFactsReader.cs
  - clio/Command/McpServer/Data/mcp-tool-facts.json
  - clio.tests/Command/McpServer/Fixtures/mcp-tool-facts-catalog-names.json
  - clio.tests/Command/McpServer/PassthroughToolClassificationGuardTests.cs
ticket: ENG-110437
date: 2026-12-10
---

**What is true** — one tool declares its mechanical facts (effect, scope, connections, rebuilds,
host-paths, passthrough posture) ONCE, in `[McpToolDeclaration]` on its own method. The reader
(`McpToolFactsReader.TryGet`) checks the declaration first and the catalog
(`Data/mcp-tool-facts.json`) only for tools that have not migrated yet. `download-package` is the
prototype: its catalog entry was deleted in the same change that added the attribute — two sources,
one tool.

**Why it is this way** — the five-place duplication (attributes, JSON catalog, `ToolContractGetTool.Build*`,
the passthrough registry, the capability map) is why one 646-line tool cost 2,257 lines in PR #2073, and the
copies drift silently (records GH-1185 and ENG-94385). The attribute makes the drift structurally
impossible for the mechanical parts; the curated prose (flows, examples, anti-patterns) stays in
`ToolContractGetTool` because that is authored value, not duplication.

**What breaks if you ignore it** — a migrated tool that keeps its catalog copy still answers from its
declaration (`McpToolFactsReader.Merge` lays the declaration over the catalog), but the leftover copy can
drift unseen and mislead the next reader of the JSON: `McpToolFactsCoverageTests`' stale-entry check fails
on exactly that (a catalog entry for a tool that declares in code) and says whether the two agree. `PassthroughToolClassificationGuardTests` reads ONE effective classification — the
registry rows with each declared posture laid over them — in every check: a tool with neither fails, a tool
with both fails (delete the row), and a declared `Routed`/`Guarded` tool still needs its `RequiredCoverage`
entry. An argument fact without its own `Effect` reads back unspecified, as in the catalog, and fails the
coverage test. Do not add a new tool to `mcp-tool-facts.json`: new tools declare by
attribute, and `FactsCatalog_ShouldOnlyShrink_SoNewToolsDeclareByAttribute` pins the catalog's names so it
can only shrink. When the last tool migrates, the catalog is deleted in that PR.