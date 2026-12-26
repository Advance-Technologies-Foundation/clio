---
description: Creatio's CreateApp template stores the Name column (UsrName) of the new main object with copying (IsValueCloneable) off, so create-app has to switch it on afterwards; a Copy of a record otherwise comes out with an empty Name
applies-to:
  - clio/Command/CreatedAppColumnCopying.cs
  - clio/Command/ApplicationCreateCommand.cs
  - clio/Command/McpServer/Tools/ApplicationTool.cs
ticket: APD-20255
date: 2026-12-23
---

**What is true** — `AppInstallerService.CreateApp` builds the main object from the template on the server, and the
template's own column `UsrName` is stored with `isValueCloneable: false`. Creatio's default for a column it creates
itself is copying on. clio sends no columns in that call, so it cannot ask for the right value up front; it reads the
new object's own columns after the call and switches copying on through the column manager (`CreatedAppColumnCopying`).
The primary column and an auto-numbered (Sequence) column stay off, and an object named with
`--entity-schema-name` / `useExistingEntitySchema` is left alone.

**Why it is this way** — the flag is part of the template package on the platform side, which clio does not own. QA
read it back on a site where the app was made by clio 8.1.0.177 (APD-20255, comment of 23 Dec 2026): `UsrName`
false, every column added later by `sync-schemas` true.

**What breaks if you ignore it** — removing the step, or running it only on one of the two entry points (the CLI
`CreateAppCommand` and the MCP `ApplicationCreateTool`), brings the bug back without any error: the app is created,
and only a user who copies a record sees an empty Name. If Creatio fixes the template, the step finds nothing to change
and costs only the reads.
