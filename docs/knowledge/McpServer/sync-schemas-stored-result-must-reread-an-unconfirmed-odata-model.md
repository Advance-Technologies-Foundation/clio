---
description: a sync-schemas batch answered from the batch journal (earlier-run) re-reads OData for the entities its stored odata-model left not-confirmed or unreachable; without that the OData warning's own recovery ("submit the same batch again") answers the same stale warning for 24 h, and tests that build SchemaSyncTool without a journal cannot see it
applies-to:
  - clio/Command/McpServer/Tools/SchemaSyncTool.cs
  - clio/Command/McpServer/Tools/SchemaSyncBatchJournal.cs
  - clio/Command/McpServer/Tools/SchemaSyncODataModel.cs
ticket: APD-20112
date: 2026-12-18
---

**What is true** — the OData warning of `sync-schemas` (and the out-of-date-model hint of the `odata-*`
tools) tells the caller to submit the same batch again: that call reads OData once and requests one more
`RunODataBuild`. Since the batch journal (GH-2118), the same batch sent again within 24 h is not run: it
answers the stored result. `AnswerStoredResult` therefore runs the OData check once more, in a single
round, for the entities the stored `odata-model` lists in `not-confirmed` or `unreachable`, and answers
`odata-model` and `warnings` from that read. Every other field is the stored one.

**Why it is this way** — the OData check (APD-20112, clio#2101) and the journal (clio#2130) landed two days
apart. The journal replayed the stored warning verbatim, so its recovery step read nothing and requested
nothing. The OData unit tests build `SchemaSyncTool` without a journal, where a re-submit still re-runs the
batch, so they stayed green while every production repeat replayed the stale warning.

**What breaks if you ignore it** — an agent whose OData model stays stale (one site stayed stale for more
than ten minutes) follows the warning, gets the same warning back with `earlier-run`, and loops, or reaches
for `run-again`, which inserts seed rows without a `Name` or `Id` a second time. A change to the stored-result
path or to the warning's recovery text needs a test with a journal (`SchemaSyncBatchJournalTests`, or a
substitute `ISchemaSyncBatchJournal` in `SchemaSyncODataModelTests`).
