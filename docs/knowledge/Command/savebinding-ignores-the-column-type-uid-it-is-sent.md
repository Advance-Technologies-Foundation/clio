---
description: SaveSchema takes each binding column's type from the entity schema and ignores the dataValueTypeUId in the request, so a wrong type UId on the DB path is harmless while the local descriptor.json keeps what clio writes
applies-to:
  - clio/Command/BindingBinaryColumnTypeResolver.cs
  - clio/Command/PackageDataBindingWriter.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** - a `SaveSchema` request for `SysModuleReport.File` with the ImageContent type UId (what the old clio
type map produced for runtime type 13) was accepted, and the stored column type was still File
(`ba40cfc5-f554-4c26-8f57-1bb29cf43c4e`; measured on a .NET Framework stand, 2026-12-09). The platform takes the type
from the entity schema, not from the request.

**Why it is this way** - the designer service owns the column metadata; the request names the columns and their
marks.

**What breaks if you ignore it** - a test or a fix that relies on the DB path to prove the type UId proves nothing:
the stored type is right whatever clio sends. Only the local `create-data-binding` writes the UId into
`descriptor.json` unchanged, and a wrong UId there travels with the package. Check the type on the local path, through
the descriptor.
