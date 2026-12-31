---
description: SysProcessLog names a sub-process's top run in the lookup Root; RootId is only its database column - DataService drops a selected RootId from the rows with success true (notFoundColumns), and fails a filter by it
applies-to:
  - clio/Command/RuntimeVerification/TriggerSmokeRunner.cs
  - clio/Command/RuntimeVerification/ProcessRunMonitor.cs
  - clio/Command/RuntimeVerification/RunRecordProvenance.cs
  - clio/Command/DataServiceSelectResponse.cs
  - clio.tests/Command/RuntimeVerification/ProcessLogTable.cs
ticket: APD-21431
date: 2026-12-29
---

**What is true** — the row of a run in `SysProcessLog` has a lookup `Root` to the top run of its call chain; a run
nothing called names itself. Through `SelectQuery` the column path is `Root`, returned as
`{ "value": "<run id>", "displayValue": "<that run's caption>" }`. Measured on a 10.3.1314 .NET stand on 2026-12-29:

- `RootId` among the selected columns: `success: true`, the rows come back without it, and it is listed in
  `notFoundColumns`.
- a filter by `RootId`: the whole select fails.
- a filter by `Root`: the root run and all its sub-processes.

Older platforms do not have the lookup, and a select drops it there in the same silent way. By the package store,
`SysProcessLog.Root` is absent in 8.0.0 and present in 8.0.5; `SysProcessData.Root` is absent in 7.18.5 and present in
8.0.0. Both readers therefore mark `Root` as optional and warn when a row comes back without the column.
`DataServiceSelectResponse` turns every other dropped column into an error that names its alias; a select that does not
go through it is still silent.

A failed sub-process on that stand left the same `ErrorDescription` on its own row and on the root's.

**Why it is this way** — an ESQ path names the schema column, and the schema column is the lookup `Root`; `RootId` is
the database column behind it. The platform's own SQL uses `RootId`, so reading `core` suggests the wrong name.

**What breaks if you ignore it** — a select says nothing: trigger-smoke listed the sub-processes of the process under test
in `unrelated`, so their failures did not count. A filter fails: run-process cleanup left the records a sub-process held,
with a warning, and the error text of a failed sub-process was lost where the read swallows its failure. Unit tests
stayed green because their stubs returned a `RootId` no server returns, so a stub for `SysProcessLog` goes through
`ProcessLogTable`, which answers that path as the server does.
