---
description: ProcessUserTaskSchemaDesignerService SaveSchema of a NEW user task answers success and drops the body (C# code) - load the task with GetSchema and save the body a second time, then read it back; SaveSchema never checks the C#
applies-to:
  - clio/Command/UserTaskSchemaWriter.cs
  - clio/Command/CreateUserTaskCommand.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** — measured on a .NET Framework stand (core 10.3.0.0, 2026-12-26) with three new tasks.
`CreateNewSchema` and then `SaveSchema` with a `body` answers `success: true`, and the code is not there.
`GetSchema`, put the body, `SaveSchema` again stores it. A body that does not compile is saved with
`success: true` too, without errors or warnings.

**Why it is this way** — the platform writes the code only when `HasUserDefinedCode` is set
(`ProcessUserTaskSchema.SaveUserDefinedCode`). `ProcessUserTaskSchemaDesigner.FindDesignItem`, the load of an
existing task, sets the flag. `CreateDesignItem` does not.

**What breaks if you ignore it** — the call reports success and the task does nothing when it runs. No
answer on the way says so. The second save in `UserTaskSchemaWriter` looks
redundant and must stay, together with the read-back that compares the body.
