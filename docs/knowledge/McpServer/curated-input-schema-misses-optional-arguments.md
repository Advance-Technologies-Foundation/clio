---
description: a new optional argument on an MCP args record does not reach the curated get-tool-contract input-schema; no registry-wide test compares the property lists
applies-to:
  - clio/Command/McpServer/Tools/ToolContractGetTool.cs
  - clio.tests/Command/McpServer/EmittedSchemaRequiredContractTests.cs
ticket: APD-20112
date: 2026-12-19
---

**What is true** — `CuratedContracts_Should_AgreeWithEmittedSchema_ForEveryCuratedTool` compares only
the REQUIRED sets of the curated `input-schema` and the emitted schema. An OPTIONAL argument added to an
args record is bound by the tool and stays out of `get-tool-contract` until someone adds it by hand.
Only tools with their own pin (a test comparing the curated property names with the args record's
`JsonPropertyName`s: odata-read, odata-read-to-file and its file twins, update-page in
`ToolContractGetToolTests`, and sync-schemas) catch it.

**Why it is this way** — the curated contract is hand-written (see
`curated-tool-contract-drifts-silently.md`), and the registry-wide check was built for the required
set, where a disagreement makes a valid call fail.

**What breaks if you ignore it** — an agent that reads the argument list does not find the argument.
`sync-schemas` bound `run-again` (apply the same batch again instead of answering the stored result)
while its curated contract named it only in description text. When you add an optional argument, add
it to the curated entry, or add a per-tool pin like `SchemaSync_Contract_Input_Should_Match_The_Bound_Args`.
