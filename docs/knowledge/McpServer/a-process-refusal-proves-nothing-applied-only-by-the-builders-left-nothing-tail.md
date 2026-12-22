---
description: create-business-process answers diagnostic side-effect none for a BuildProcess refusal only when CrtProcessBuilder's errorMessage ends "nothing was left behind." or "nothing was saved.", or errorCode is signal-throw- or running-instances-confirmation-required (no schemaUId, sole write sent once); "the draft has been rolled back" stays unknown because an older builder said it before the rollback ran
applies-to:
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Common/SiteResponseCapture.cs
  - clio/Common/DataWriteDiagnostic.cs
  - clio.tests/Common/BundledProcessBuilderPackageTests.cs
ticket: APD-21126
date: 2026-12-20
---

**What is true** — `CreateBusinessProcessService.LeftNothing` reads two things in a failed BuildProcess answer as
the application's own statement that the call left nothing on the site: the `signal-throw-confirmation-required`
and `running-instances-confirmation-required` codes (the gates return before any save; see
[[process-confirmation-refusals-write-nothing]]) and an `errorMessage` ending "nothing was left behind." or, from
CrtProcessBuilder 1.6.6.287, "nothing was saved." (any case). Both tails come from CrtProcessBuilder's
`DescribeRollback` - "nothing was saved." when no save was attempted, "nothing was left behind." after one - said only when `ClassifyLeftover` asked the in-memory
schema manager for the process after the failure and found none (`ProcessSchemaRepository.FindRegisteredSchemaUId`
scans `Manager.GetItems()`; it does not read the database). Only then does `SiteResponseCapture.RecordRefusalThatLeftNothing` mark
the call `side-effect: none`, and only for the declared sole write sent once, not re-sent and not redirected.
`BundledArchive_ShouldSayNothingWasLeftBehind_OnlyWhenItsSiteCheckFoundNoProcess` pins both sentences to that one
place in the bundled archive, and counts every literal that ends with "nothing was saved." in any case.

**Why it is this way** — BuildProcess has no dry run (`BuildProcessRequest` has no `ValidateOnly`), and the
limits it refuses on are checked only on the site. The 2048-character limit applies to a condition after its
`[#Name#]` tokens are expanded, for example. clio cannot repeat those checks, so the builder's own verdict is
the only source. clio does not check which CrtProcessBuilder the site runs. Before ENG-94374 the builder said
"the draft has been rolled back" before the rollback had run, so that tail proves nothing and stays `unknown`.

**What breaks if you ignore it** — if a builder change says "nothing was left behind." anywhere else, or before
its site check, clio tells the AI Accelerator author that nothing was saved while a process exists. A retry then
fails with "already exists", or a human deletes the wrong thing. If the tail is reworded, clio silently falls
back to `unknown`, which is safe, and the author again sees "part of it may already be done" for a clean refusal
(D&M rehearsal PB-32, PB-33). Update `NothingLeftBehindTail`, `NothingSavedTail` and the drift test together.

**Known gap** — this concerns only "nothing was left behind."; "nothing was saved." is said only when no save
was attempted. The builder appends the left-behind tail after a save that was sent and then returned false, or threw
with a failed rollback. Its own comment says a save can throw after its commit. There the in-memory scan can miss
a committed schema, and clio cannot tell that path from the pre-save one by the message. APD-21147 asks the builder
for a structured field (`saveAttempted`, `leftover`) so clio claims `none` only when no save was sent.
