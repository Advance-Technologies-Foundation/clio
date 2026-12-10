---
description: GetBoundSchemaData (the binding display read) drops binary columns such as SysModuleReport.File from its response, so a column set built from it loses File on every save and re-save
applies-to:
  - clio/Command/DataBindingDbCommand.cs
  - clio/Command/PackageDataBindingWriter.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** - `SchemaDataDesignerService/GetBoundSchemaData` returns the bound rows of a binding for display, and
it leaves binary columns out of its response (`Designers\Queries\BoundSchemaDataQuery.cs:166` in the platform source).
The stored binding still has them: `SysPackageSchemaDataColumn` lists the column and `Data` holds the value as base64.
So the display read is a source of bound row ids, never of the binding's columns. The DB-path commands build the column
set from the stored columns (`SysPackageSchemaDataColumn`) plus the requested ones.

**Why it is this way** - the read serves the designer's grid, which cannot show a binary value.

**What breaks if you ignore it** - a column set built from the display read drops `File`. Before this was fixed,
`create-data-binding-db` with no rows on a printable binding printed "Done", removed `File` from the column rows and
from `Data`, and `read-data-binding-db` listed the columns without `File` (reproduced on a .NET Framework stand,
2026-12-09). The package then installed a printable with no template, and nothing failed until someone printed.
