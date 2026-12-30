---
description: ProcessUserTaskSchemaDesignerService has no direction field - a user task parameter keeps its direction (L12) only when the whole loaded schema goes back, parentSchemaUId included; without it SaveSchema answers success and resets every direction to Variable; In/Out can be stored only through the FSM metadata.json, list item directions never
applies-to:
  - clio/Command/UserTaskSchemaWriter.cs
  - clio/Command/ModifyUserTaskParametersCommand.cs
  - clio/Command/UserTaskMetadataDirectionApplier.cs
  - clio/Command/UserTaskDirectionPlan.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** — measured on a .NET Framework stand (core 10.3.0.0, FSM on, 2026-12-26). Neither `GetSchema`
nor `SaveSchema` of the user task designer service carries a parameter direction. The save of an existing task is
a full replacement:

- The whole JSON from `GetSchema` sent back with one parameter added: the directions of the existing parameters
  survive.
- The same request without `parentSchemaUId` on the parameters: `success: true`, and **every direction is
  Variable** (2). An older clio did this, because its typed DTO had no such field.
- The direction of a NEW parameter is always Variable. In (0) and Out (1) can be stored only by writing `L12` into
  the task's `metadata.json` in the workspace and loading the package into the database, which needs file system
  development mode.
- That load works only for files the environment itself wrote. The platform loads a schema only when the file's
  `ModifiedOnUtc` (`descriptor.json`) differs from the one in the database (`PackageStorageComposer`), and the load
  answers `success: true` when it skipped the schema. Measured on the same stand: right after a save the load always
  took the task, a second load with no save between them did not. So clio compares the write time of
  `metadata.json` before and after the save, and does not touch a copy that the save did not write.
- Items of a composite list are built again on every save, so their directions are always lost, whatever is sent.

**Why it is this way** — the platform matches a sent parameter with a stored one by `uId` AND `parentSchemaUId`
(`SchemaParametersDtoApplier.GetDeletedParameters`). A parameter that does not match is deleted and created again
with the default direction. That is why `UserTaskSchemaWriter` changes the loaded JSON and has no typed copy of it.

**What breaks if you ignore it** — an unrelated edit silently turns inputs and outputs into Variable. A run still
works, because Variable maps both ways, but the process designer and `describe-business-process` show other inputs
and outputs. Adding `direction` to the request does not help: the service drops the unknown field and answers
success.
