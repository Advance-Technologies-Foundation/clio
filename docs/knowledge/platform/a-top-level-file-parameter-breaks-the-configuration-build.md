---
description: a user task parameter of type File (41) at the top level saves with success and then breaks the configuration build with CS0246 IFileLocator in the generated class; File works only as an item of a composite list (type 39)
applies-to:
  - clio/Command/CreateUserTaskCommand.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** — measured on a .NET Framework stand (core 10.3.0.0, 2026-12-26). A user task with a top-level
parameter of type 41 is saved with `success: true`. The next compile fails with CS0246 on `IFileLocator` in the
generated class. The same type as an item of a `Serializable list of composite values` (39) compiles. Passing a
real file through such an item was not checked.

**Why it is this way** — a top-level parameter becomes a typed property of the generated class, and the usings that
`ProcessUserTaskSchemaGenerator.SpecifyCommonUsingCollection` writes do not have the namespace of `IFileLocator`.
The error is in the generated half of the class, so no change of the task's own body removes it.

**What breaks if you ignore it** — one such parameter blocks the configuration build of the whole environment for
everybody, and the save that caused it reported success. That is why clio refuses `File` outside a list before the
first request and advises a list also for one file.
