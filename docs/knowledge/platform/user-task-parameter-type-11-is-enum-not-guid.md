---
description: in the user task designer service parameter type 11 is Enum and Guid is 0; a top-level Guid parameter sent as 11 fails with 'Item with name "Enum" not found'
applies-to:
  - clio/Command/CreateUserTaskCommand.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** — the `type` numbers that `ProcessUserTaskSchemaDesignerService` takes are the platform's data value
types: `Guid` is **0** and **11 is `Enum`**. Measured on a stand (core 10.3.0.0, 2026-12-26): a top-level parameter
sent with type 11 is refused with `Item with name "Enum" not found`, and nothing is created.

**Why it is this way** — the service takes a bare number and the platform owns its meaning, so the wrong one looks
right in clio. clio sent 11 for a top-level `Guid` and 0 for a list item, and a unit test pinned 11. The code now
sends 0 in both places.

**What breaks if you ignore it** — every task with a top-level `Guid` parameter fails, with a message that names
neither the parameter nor `Guid`. A green mapping test does not prove a type number: check it on a stand.
