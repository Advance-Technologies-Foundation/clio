---
description: the platform answers a cancel of a sub-process's own run like any other and cancels nothing - only the ROOT run of the call chain can be cancelled, and that stops its running sub-processes too
applies-to:
  - clio/Command/RuntimeVerification/TriggerSmokeRunner.cs
  - clio/Command/RuntimeVerification/RunRecordProvenance.cs
  - clio/Command/RuntimeVerification/ProcessRunMonitor.cs
  - clio/Command/RuntimeVerification/RecordDeletionService.cs
ticket: APD-21431
date: 2026-12-29
---

**What is true** — `CancelExecution` with the id of a sub-process's run succeeds, and the run stays Running. With the id
of the root run, the root and its running sub-processes move to Canceled. Both measured on a 10.3.1314 .NET stand on
2026-12-29. The root of the run holding a record comes in one select: `SysProcessElementData` by the record's
`ProcessElementId`, columns `SysProcess` (the run) and `SysProcess.Root` (its root, itself for a run nothing called).

**Why it is this way** — a sub-process's run has an owner, and `ProcessExecutor.CancelProcess` only logs "Could not cancel
process by id ... used as sub process" for it. In the `core` source `SysProcessData.Root` is written for every serialized
run, logged or not, so it should be there even when `SysProcessLog` has no row for the sub-process (read in the source,
not measured).

**What breaks if you ignore it** — a cleanup that cancels the run holding a record waits for a stop that never comes, then
fails to delete the record with "Item cannot be deleted because it is being used in a process.", and the parked runs stay
on the site.
