---
description: EnableProcess / DisableProcess take SysSchema.Id (not the schema UId), switch the whole version family through a SysProcessDisabled row, register or remove its start-timer jobs, and leave running instances alone; an enabled caller still runs a disabled process as a sub-process; a repeated enable registers the timers again
applies-to:
  - clio/Command/ProcessModel/ProcessEnabledService.cs
  - clio.mcp.e2e/SetBusinessProcessEnabledToolE2ETests.cs
ticket: ENG-111613
date: 2026-12-25
---

**What is true** — the Process Library switches a process with `ServiceModel/ProcessEngineService.svc/EnableProcess` or
`DisableProcess`, a POST without a body and with `?sysSchemaId=<SysSchema.Id>`. The state is not schema metadata: a
disabled process has a row in `SysProcessDisabled` for the family ROOT, and `VwProcessLib.Enabled` is false for every
version. The same call removes the family's start-timer jobs, or registers those of the active version again. Measured
2026-12-25 on a .NET stand (10.3.1447, PostgreSQL):
- while disabled, `run-process` is refused with `ProcessSchemaIsNotEnabledException`, a record signal starts nothing
  and leaves no trace of the skipped start in the process log, and the timer reports `processDisabled`, its Quartz trigger row gone;
- instances already parked on a user task stay `Running`, and one completes when its task is completed;
- an enabled process still runs a disabled one as a sub-process (measured 2026-12-26, same build): the caller and the
  called process both reach `Completed` in the process log, while a direct `run-process` of the called one is refused.
  `Process.GetIsProcessSchemaEnabled()` accepts a sub-process when the caller's OR its own schema is enabled;
- after enabling, a manual run, the signal and the timer schedule work again. Signals skipped meanwhile do not run.

Source-read in the platform, not measured: `EnableProcess` registers the timer jobs even when the process is already
enabled, and it stores the state before it touches the jobs. The .NET Framework path (`0/`) was not called either.

**Why it is this way** — the platform models the switch as environment state beside the schema, so a package does not
carry it and no schema save changes it.

**What breaks if you ignore it** — a promise that "no new instance starts" is false while an enabled process calls this
one, and the user agrees to the switch on that text. A schema UId instead of `SysSchema.Id` names no row. Writing `SysProcessDisabled`
directly leaves the platform cache and the timer jobs as they were. Repeating an enable "to be sure" may fire a timer
whose start is in the past, so clio sends nothing when the state already matches. And a failed answer does not mean
that nothing changed: the flag may be stored while the timers are not, so read the state back before a retry.
