---
description: CrtProcessBuilder answers signal-throw-confirmation-required and running-instances-confirmation-required only from a check before the save, so clio reports those process-write refusals as side-effect none; the code list lives in ProcessWriteConsent and must follow the package
applies-to:
  - clio/Command/ProcessModel/ProcessWriteConsent.cs
  - clio/Common/SiteResponseCapture.cs
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Command/ModifyBusinessProcessCommand.cs
  - clio/Command/ModifyProcessAsNewVersionCommand.cs
  - clio/Command/McpServer/Tools/ProcessDesigner/CreateBusinessProcessTool.cs
  - clio/Command/McpServer/Tools/ProcessDesigner/ModifyBusinessProcessTool.cs
  - clio/Command/McpServer/Tools/ProcessDesigner/ModifyProcessAsNewVersionTool.cs
ticket: ENG-92722
date: 2026-12-21
---

**What is true** — In CrtProcessBuilder (from 1.6.6.279) the process handlers set `errorCode` to
`signal-throw-confirmation-required` or `running-instances-confirmation-required` only in a check that runs after
the operations are applied to the in-memory schema and before the save (`ProcessBuildHandler`,
`ProcessModifyHandler`, `ProcessVersionSaveHandler`). Nothing is persisted when either is answered, and the answer
names no saved schema. clio therefore records such an answer through
`SiteResponseCapture.RecordRefusalBeforeWrite`, and the three process write tools report `side-effect: none`. No
other process refusal carries an `errorCode` today, so every other refusal stays `unknown` (create) or carries no
`site-response` (modify, as-new-version).

As of 1.6.6.287 the package owner also lists the codes its OTHER write families (the dynamic-case and stage
writes) answer only before writing - `name-taken`, `case-not-found`, the four other `*-confirmation-required`
codes and so on - and `RefusedBeforeWriteCodes` carries them too, so a code that moves into a process handler
keeps its meaning. Deliberately NOT on the list: `internal-error`, `write-failed`, `settings-conflict`,
`case-exists`, `filter-required`, `filter-overlap`, `unfiltered-case-exists` (raised after a save as well, where
only the outcome - `failed-rolled-back` or `failed-leftover` - says what was left) and `version-number-taken`
(always after the write). The dynamic-case tools do not read this list: they report the package's own outcome.

**Why it is this way** — QA (ENG-92722 retest) found clio saying "side-effect unknown" beside a refusal whose own
text says "Nothing was saved". The proof clio already had (a 405/413/414/415 with no application body) cannot see
an application answer, so the package's contract is the only evidence, and it is a list of codes clio holds by
hand in `ProcessWriteConsent.RefusedBeforeWriteCodes`.

**What breaks if you ignore it** — If the package gives one of these codes to a refusal that comes after the save
(or adds a new pre-save code), clio's list is wrong in silence: it would report `none` for a write that landed, or
keep `unknown` for one that did not. A failure that names a schema UId is never read as pre-save, whatever its
code; keep that guard. Change the list together with the package handler that answers the code.
