---
description: a sync-schemas batch answered from the batch journal (earlier-run) re-reads OData for the entities its stored odata-model left not-confirmed or unreachable; without that the OData warning's own recovery ("submit the same batch again") answers the same stale warning for 24 h, and tests that build SchemaSyncTool without a journal cannot see it
applies-to:
  - clio/Command/McpServer/Tools/SchemaSyncTool.cs
  - clio/Command/McpServer/Tools/SchemaSyncBatchJournal.cs
  - clio/Command/McpServer/Tools/SchemaSyncODataModel.cs
ticket: APD-20112
date: 2026-12-18
---

**What is true** — the OData warning of `sync-schemas` and the `odata-*` out-of-date hint tell the caller to
send the same batch again. The batch journal answers that repeat with the stored result and runs nothing,
so `AnswerStoredResult` runs the one action the recovery depends on: a single-round OData read, with one
more `RunODataBuild`, of the entities the stored `odata-model` lists in `not-confirmed` or `unreachable`.
When that read cannot answer (a fault in the check, the tenant lock held past `StoredResultLockWait`, the
response deadline), the stored result is answered unchanged: on this path `RunODataModelCheck` turns a fault
into null, not into the `not-confirmed` freshness with a `Fault` that the batch's own check uses.

**Why it is this way** — a journal answer must stay free of side effects on the schema (seed rows without a
key would be inserted twice), yet the OData model only catches up through a read and a rebuild request.
The OData unit tests build `SchemaSyncTool` without a journal, where a re-submit still re-runs the batch,
so they cannot tell whether a journal answer reads OData.

**What breaks if you ignore it** — an agent on a site whose OData stays stale follows the warning, gets the
same warning back with `earlier-run` for 24 h, and loops or reaches for `run-again`. A fault reported on
this path would replace what the first run really found (for example "clio waited 90 s") with clio's own error, and
reported as `unreachable` it would send the agent after URL and credentials instead of sending the batch again. Test any change to the
stored-result path or to the recovery wording with a journal (`SchemaSyncBatchJournalTests`, or a
substitute `ISchemaSyncBatchJournal` in `SchemaSyncODataModelTests`).
