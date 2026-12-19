---
description: every MCP tool declares its facts — a new tool with [McpToolDeclaration] on its method (a-tool-declares-its-facts-on-its-own-method.md), an unmigrated one by its entry in Command/McpServer/Data/mcp-tool-facts.json (effect read/change/destroy, rebuilds-environment, scope local/environment/machine, connections none/read/change) plus by-argument entries for argument values that narrow them; a host reads them from tools/list _meta "clio/facts" and from get-tool-contract detail=facts, never from the tool's name; the index, index-entries and contracts deliberately carry none
applies-to:
  - clio/Command/McpServer/McpToolFacts.cs
  - clio/Command/McpServer/McpToolFactsReader.cs
  - clio/Command/McpServer/McpToolFactsListing.cs
  - clio/Command/McpServer/Data/mcp-tool-facts.json
  - clio/Command/McpServer/Tools/ToolContractGetTool.cs
  - clio.tests/Command/McpServer/McpToolFactsCoverageTests.cs
date: 2026-11-14
---

**What is true** — each MCP tool has an entry in the embedded catalog `Command/McpServer/Data/mcp-tool-facts.json`:
what the call does at most (`effect`: read, change, destroy), whether it builds or restarts the environment
(`rebuilds-environment`), the widest place it reaches (`scope`: local, environment, machine) and whether it shows or
changes clio's registered environments and credentials (`connections`). A `by-argument` entry narrows them for one
argument value: `manage-role` with `action=list` is a read. A `read` entry wins over the other entries a call matches,
so declare one only where the command returns on that value before any write. A host reads them in two places: a resident tool's
`_meta["clio/facts"]` in `tools/list`, and `get-tool-contract` with `detail=facts` for every tool, the long tail
behind `clio-run` and the deprecated aliases included. They live in one catalog, not in an attribute on each tool
method, because 250 attributes in tool files that are already alike failed the quality gate's duplication limit.
`spec/adr/adr-mcp-contract-single-source.md` (Proposed) supersedes that in part: `download-package` declares its
facts by attribute (`a-tool-declares-its-facts-on-its-own-method.md`); every other tool stays in the catalog.

**Why it is this way** — a host that runs clio for an agent lets a call through, asks the person or refuses it.
`(D)` and `destructiveHint` could not tell `create-app` from `delete-app`, said nothing about a compile, a
machine-wide install or clio's connections, and a composite tool is one name for a read and a delete. So hosts kept
regexes on clio's verbs and lists of tool names, and each clio release made them wrong (an AI app-building run on
14 Nov 2026 was refused `create-dynamic-case`, and `manage-role list` raised a change approval).

Two exclusions are deliberate. Writing a file the call names is not an effect (a `get-...-to-file` tool is a
`Read`; which arguments name a host file is a separate per-argument fact, `host-paths`), and neither are clio's own caches. And
the facts are not on the line index, the `index-entries` objects or the contracts: those are budgeted to the byte
(`ToolContractPayloadBudgetTests`) and ClioRing parses `index-entries`. A host asks once with `detail=facts`.

**How the MCP hints relate** — every tool states all four MCP hints, and `readOnlyHint` is `true` exactly when the
facts say `read` and no host path may be written; three tools that hand out or drop a credential stay `false` by name
(`get-identity-assertion`, `get-browser-session`, `clear-browser-session`). `destructiveHint` keeps clio's `(D)`
meaning (overwrites or deletes on the environment), which is wider than `effect: destroy`; local file writes and
connection updates are in `host-paths` and `connections` instead. Only `readOnlyHint` is tested both ways. A host that pins clio may trust the hints; the
facts say more, and `scope: machine` with `host-paths` is clio's mark for a call that reaches this machine
(`spec/adr/adr-mcp-tool-facts.md` D9).

**What breaks if you ignore it** — a new tool without a catalog entry or a declaration, with a field left out, with facts its
`ReadOnly` / `Destructive` contradict, or with an argument entry wider than the tool fails
`McpToolFactsCoverageTests`. So does a tool that changes something and takes `resolve-only`, `dry-run` or `preview`
without a `by-argument` entry that says `true` is a read. Declaring the facts from the tool's name instead of its code brings back exactly what
the hosts had: `create-app` and `create-lookup` are a `Change` that rebuilds the environment, `execute-sql-script`
is a `Destroy` even for a SELECT, `get-page` is a `Read` that writes only clio's own baseline, and
`update-client-unit-schema` is not a machine-wide `update-cli`. Moving the facts into the index would move every
payload budget and the shape ClioRing reads. Design: `spec/adr/adr-mcp-tool-facts.md`.
