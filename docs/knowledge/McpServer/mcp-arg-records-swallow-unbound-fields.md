---
description: an MCP args record without an enforced [JsonExtensionData] check silently drops unbound JSON fields, so a mis-keyed payload returns success and does nothing
applies-to:
  - clio/Command/McpServer/Tools/SchemaSyncTool.cs
  - clio/Command/McpServer/Tools/GenerateSourceCodeTool.cs
  - clio/Command/McpServer/Tools/McpToolArgumentSupport.cs
  - clio/Command/McpServer/Tools/EntitySchemaTool.cs
  - clio/Command/McpServer/Tools/ColumnPayloadFieldContract.cs
  - clio/Command/DataServiceBatchCommand.cs
ticket: GH-1303
date: 2026-09-03
---

**What is true** — MCP argument records bind through `BindingsModule.CreateMcpSerializerOptions()`, a copy of
`McpJsonUtilities.DefaultOptions` that does **not** set `JsonUnmappedMemberHandling.Disallow`. Any JSON field
that does not match a `[JsonPropertyName]` is therefore discarded by System.Text.Json without an error. Adding
`[JsonExtensionData]` to the record only *captures* those fields — it changes nothing on its own. The field is
only reported if the tool explicitly inspects the bag, which is what
`McpToolArgumentSupport.BuildLegacyAliasError` is for. `SchemaSyncOperation` had the bag since before this
change but read exactly one key out of it (`operation`, the legacy spelling of `type`), so every other unknown
field was still dropped.

**Why it is this way** — the loose binding is deliberate for forward compatibility across MCP SDK versions, and
turning `Disallow` on globally would reject payloads that older/newer clients legitimately decorate. The
per-tool overflow-bag check is the chosen middle ground: each tool keeps its own alias table and decides what
counts as unknown, so a genuinely tolerated field can be exempted (`ConsumedOperationExtensionFields` in
`SchemaSyncTool`).

**What breaks if you ignore it** — the caller gets `success: true` for work that never happened, and nothing in
the response hints at it. Concretely (issue #1303): `sync-schemas` `create-lookup` sent with rows under
`seed-data` — a plausible mis-spelling, because `seed-data` is a valid value of `type` — answered
`outcome: "created"` with messages about publishing the schema and registering the lookup, while the lookup was
empty; the reporter did this for 15 lookups and had to backfill every one. The same class of failure hit
`generate-source-code`, whose MCP surface had no `timeout` argument at all: passing one was ignored and the call
ran to the 60-minute ceiling. When you add or edit an MCP args record, add the overflow bag **and** a
`BuildLegacyAliasError` check over it, seeded from `McpToolArgumentSupport.EnvironmentNameAliases`; a bag with
no check is the failure mode, not the fix.

Note the second-order trap: on a rejection, do not echo the offending operation back inside a resume plan that
tells the caller to resubmit it verbatim — `SchemaSyncTool` tracks
`BatchExecutionState.FailedOperationIsResubmittableVerbatim` to keep a field-shape rejection out of
`resume-plan.operations`.

The column payloads are the nested case of the same trap (ENG-102218): `ColumnModificationArgsBase` (behind
`update-entity-schema` operations, `modify-entity-schema-column` and `sync-schemas` `update-operations`) and
`CreateEntitySchemaColumnArgs` (behind `create-entity-schema` / `create-lookup` columns and `sync-schemas`
`columns`) had no bag at all, so `requird: true` added a column that was not required. They now carry a bag
that `ColumnPayloadFieldContract` rejects with the nearest known field. Two placement rules are easy to break:
the check must run before `ColumnIdentityContract.RequireColumnIdentity`, or a lone `colum-name` is reported
as "missing the target column" instead of by name; and in `sync-schemas` it must run in the shape-validation
chain, before the convergence read, because `ReconcileUpdateOperations` drops an already-satisfied entry and
the unknown field would go with it unreported. The suggestion service is constructor-injected, so the refusal
runs before the DataForge lookup and the command and does not depend on the named environment existing.

`execute-dataservice-batch` operations had the same gap (APD-20797): a column put next to `values` was
dropped and the insert still answered `completed`. `DataServiceBatchOperation` now has a bag, and
`DataServiceBatchService.EnsureKnownKeys` refuses the whole batch before the first part is sent. It runs in
the service, so the CLI's operations file is covered, and first thing in the tool, before the environment
is resolved. It does not use `BuildLegacyAliasError`: that check reads an args record's bag and offers renames
of known misspellings, while these keys are mostly columns in the wrong place, so the message says where
columns belong instead of suggesting a rename. Key names match the way each surface binds them: MCP binds
case-insensitively (`Schema-Name` is accepted), and the CLI's operations file binds them exactly.
