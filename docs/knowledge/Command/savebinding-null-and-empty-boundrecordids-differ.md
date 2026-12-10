---
description: SaveSchema keeps a binding's Data when boundRecordIds is null and empties it when boundRecordIds is an empty array; a non-null list re-snapshots the live rows, binary columns included
applies-to:
  - clio/Command/PackageDataBindingWriter.cs
  - clio/Command/DataBindingDbCommand.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** - `SchemaDataDesignerService/SaveSchema` treats `boundRecordIds` three ways (platform source
`SaveSchemaDataCommand.cs:52-54, 128-159` and `PackageElementUtilities.cs:746-778, 1878-1896`):
- null: the stored `Data` is kept as it is;
- an empty array: `Data` is emptied;
- a list of ids: the live rows with those ids are serialized into `Data` again, binary columns included.
A re-save with the bound ids is therefore also a refresh. After a template upload it takes in the new template and
advances `ModifiedOn` (measured on a .NET Framework stand, 2026-12-09). clio refuses an empty list before the save.

**Why it is this way** - null means "columns or marks only", and an explicit list is the new membership.

**What breaks if you ignore it** - sending `[]` for "no change" silently empties the binding: the package then ships
the binding with no rows, and nothing reports it. Sending null after a template change keeps the old template in the
package, and the next install delivers it.
