---
description: create-business-process answers diagnostic side-effect none for a failed BuildProcess only when CrtProcessBuilder's outcome is refused or failed-rolled-back, or errorCode is signal-throw- or running-instances-confirmation-required (no schemaUId, sole write sent once); errorMessage endings such as "nothing was left behind." or "nothing was saved." never decide it
applies-to:
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Common/SiteResponseCapture.cs
  - clio/Common/DataWriteDiagnostic.cs
  - clio.tests/Common/BundledProcessBuilderPackageTests.cs
ticket: APD-21387
date: 2026-12-21
---

**What is true** — `CreateBusinessProcessService.LeftNothing` accepts two statements in a failed BuildProcess
answer as proof that the call left nothing on the site: the `signal-throw-confirmation-required` and
`running-instances-confirmation-required` codes (the gates return before any save; see
[[process-confirmation-refusals-write-nothing]]) and an `outcome` of `refused` (no save was attempted) or
`failed-rolled-back` (a save was attempted, failed, and the builder then read the database and found no row of the
draft). `failed-leftover`, `unknown`, `created`, a word clio does not know and an answer without `outcome` stay
`side-effect: unknown`. An answer that names a schema never proves it. Only then does
`SiteResponseCapture.RecordRefusalThatLeftNothing` mark the call `side-effect: none`, and only for the declared sole
write sent once, not re-sent and not redirected.

**Why it is this way** — the platform commits a schema save before it runs its after-save handlers, so a save can
throw with the process already stored, and the in-memory schema manager does not know it. The builder's sentence
"nothing was left behind." came from that manager and could be wrong; `outcome` comes from a database read. clio
cannot check it on its own: BuildProcess has no dry run (`BuildProcessRequest` has no `ValidateOnly`), and the limits
it refuses on are checked only on the site. A site cannot answer with an older package: clio refuses the command
before the call when the site's CrtProcessBuilder is older than the bundled one (`BundledPackageConvergence`).

**What breaks if you ignore it** — reading the message again would tell the AI Accelerator author that nothing was
applied while a process exists: a retry then fails with "already exists", or a person deletes the wrong thing. In
the other direction, dropping `outcome` from the DTO is silent: every clean refusal falls back to `unknown`, and the
author again sees "part of it may already be done" for a build that never reached the save.
