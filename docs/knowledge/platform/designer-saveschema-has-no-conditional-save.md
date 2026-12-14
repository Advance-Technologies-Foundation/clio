---
description: Creatio ClientUnitSchemaDesignerService SaveSchema takes no checksum/ModifiedOn precondition, so no update-page check can be atomic with its save; require-checksum only re-reads right before the POST
applies-to:
  - clio/Command/PageUpdateOptions.cs
  - clio/Command/PageModels.cs
  - clio/Command/ClientUnitSchemaCreate.cs
ticket: ENG-108457
date: 2026-12-01
---

**What is true** — the designer save path
(`ClientUnitSchemaDesignerService.SaveSchema` → `SaveSchemaCommand.InternalExecute` →
`SchemaDesigner.SaveDesignItem` → `ClientUnitSchemaManager.SaveSchema(uid, …, SystemUserConnection, …)`)
accepts no expected checksum or `ModifiedOn` and opens no transaction a caller could hold a row lock
in (checked in the creatio-core checkout of 2026-11). The strongest clio-side guarantee is therefore
the `require-checksum` re-read of `SysSchema.Checksum` immediately before the save request
(`conflictGuarantee: recheck-before-save`); an edit that lands inside that last round trip is still
overwritten. A save that creates a new replacing schema re-queries the schema's absence in the target
package at the same point (`absence-checked`), with the same last-round-trip window. `create-client-unit-schema` has the same gap for a name: its name check
is a query before the save, so a second create of that name inside that window is not prevented. The name query
after the save detects it and reports both UIds; nothing is deleted. That save request is
sent non-replayable: an expired-session answer re-authenticates but does not send the save again, because the
replay would reach the server after the last read and widen the window past the reported guarantee.
The re-read compares the row in the package the save writes to (the saved DTO's `package.uId`): a UId can be
stored in several packages, and a UId-only read could compare another package's row while the save overwrites
this one.

**Why it is this way** — the precondition would have to live on the server. A ClioGate endpoint that
locks the `SysSchema` row, compares and then saves was considered and rejected: the schema manager
saves through its own `SystemUserConnection`, outside any transaction the endpoint could open, so the
lock would not cover the write, and it would cost a cliogate rebundle for no real atomicity. A
compare-and-swap `UPDATE` of `SysSchema.Checksum` from clio is wrong too: the designer UI ignores it.

**What breaks if you ignore it** — a post-save read cannot detect a lost update (this save erases the
evidence), so any wording that calls the guarantee "atomic" or "conditional" promises the page
optimizer (ENG-108326) a safety it does not have. If the platform ever gains a conditional save, this
record and the `conflictGuarantee` values are where to switch to it.
