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
`SiteResponseCapture.RecordRefusalThatLeftNothing` with `DataWriteDiagnostic.ConfirmationRequiredAdvice` (the
same capture call `create-business-process` uses for a "nothing was left behind." / "nothing was saved." tail,
with the left-nothing advice), and the three process write tools report `side-effect: none`. No
other process refusal carries an `errorCode` today. Modify and as-new-version report no `site-response` for any
other refusal; create stays `unknown` unless the builder's own "nothing was left behind." / "nothing was saved."
tail proves it (see [[a-process-refusal-proves-nothing-applied-only-by-the-builders-left-nothing-tail]]).


The package's other write families (dynamic cases, stages) have pre-write codes of their own (`name-taken`,
`case-not-found`, the other `*-confirmation-required` codes and more). They are deliberately NOT on the list: no
process handler sets them, and listing a code a process handler might later raise after the save would turn that
refusal into a false proof. The dynamic-case tools do not read this list; they report the package's own outcome.

**Why it is this way** — QA (ENG-92722 retest) found clio saying "side-effect unknown" beside a refusal whose own
text says "Nothing was saved". The proof clio already had (a 405/413/414/415 with no application body) cannot see
an application answer, so the package's contract is the only evidence, and it is a list of codes clio holds by
hand in `ProcessWriteConsent.RefusedBeforeWriteCodes`.

**What breaks if you ignore it** — If the package gives one of these codes to a refusal that comes after the save
(or adds a new pre-save code), clio's list is wrong in silence: it would report `none` for a write that landed, or
keep `unknown` for one that did not. A failure that names a schema UId is never read as pre-save, whatever its
code; keep that guard. Change the list together with the package handler that answers the code.
