---
description: server C# that saves an existing user task (ProcessUserTaskSchemaManager TryDesignItem + SaveSchema) erases the task's own C# code unless schema.UserDefinedCode is read before the save
applies-to:
  - clio/Command/UserTaskSchemaWriter.cs
  - clio/Command/UserTaskMetadataDirectionApplier.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** - measured on a .NET Framework stand (core 10.3.0.0, 2026-12-26) with code that ran on the server.
It took an existing user task with `TryDesignItem`, changed a parameter direction and called `SaveSchema`. The
direction was saved, and `GetSchema` then returned `body: null`. The same code with one read of
`schema.UserDefinedCode` before the save kept all 1623 characters.

**Why it is this way** - the code is loaded only when the property is read, and the save writes what is loaded at that
moment. The designer service does not have this problem: its `SaveSchema` takes the body from the request.

**What breaks if you ignore it** - a server endpoint looks like the simple way to store a direction without file
system development mode, because the designer service has no field for it. Such an endpoint deletes the customer's code
and answers success. This is one reason why clio writes the direction to `metadata.json` and loads the package. If an
endpoint is ever written, read `UserDefinedCode` first and compare it after the save.
