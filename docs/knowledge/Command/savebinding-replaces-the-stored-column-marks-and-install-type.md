---
description: SaveSchema replaces a binding's column marks (isKey, isForceUpdate) and installType; a re-save must send back what the binding stores
applies-to:
  - clio/Command/PackageDataBindingWriter.cs
  - clio/Command/DataBindingDbCommand.cs
  - clio/Command/DataBindingCommand.cs
  - clio/Command/DataBindingForceUpdateMarks.cs
ticket: ENG-106719
date: 2026-12-09
---

**What is true** — `SchemaDataDesignerService.svc/SaveSchema` does not merge: the request's `columns` (with
`isKey` and `isForceUpdate`) and `installType` replace what the binding stored. So every re-save of an existing
binding through `PackageDataBindingWriter.SaveBinding` keeps the stored install type, and, when the caller passes no
`DataBindingColumnPolicy`, the stored key and "update on install" marks. That covers every caller, not only the
three generic binding commands: lookup registration and `PackageDataBinder.BindRow` pass no policy too. The stored
shape is read within the package (registration by UId and package, columns by registration Id) and matched to the
delivered columns by column UId, as the platform does; `ColumnName` can be stale or empty. A stored composite key
that is only partly delivered is replaced by an `Id` key with a warning, because the remaining part would match
more target rows. The generic commands read the stored shape before they change any row.

A `DataBindingColumnPolicy` is never a partial edit: it replaces the keys and the marks together. So
`--force-update-columns` (ENG-109311) builds its policy from the stored keys (`StoredBindingShape.ToColumnPolicy`)
plus exactly the requested marks, and `ResaveBinding` still keeps the stored install type. The local
`create-data-binding` has no environment to read: it keeps the marks of the `descriptor.json` it regenerates, and
used to reset them to `false`.

**Why it is this way** — the case designer and CrtProcessBuilder's case tools bind a renamed DCM stage value into
`<Lookup>_Dcm_Data` with `isForceUpdate` on `Name`; that mark is what makes an install rename the value on an
environment that already has it. clio used to re-save with every `isForceUpdate = false`, `Id` as the key and
`installType = 0`.

**What breaks if you ignore it** — nothing fails: the save succeeds, the rows are right, and only the next install
on another environment shows the damage. A stage rename no longer reaches the customer (found in QA of ENG-106719,
an agent aligned a status name with `upsert-data-binding-row-db`); a natural-key binding (a `SysSettingsValue`
default row) falls back to an `Id` match and inserts a duplicate; an "install only once" binding starts overwriting
the target on every install. Reading the stored shape after the row write instead would leave a changed row behind
a stale binding whenever that read fails.
