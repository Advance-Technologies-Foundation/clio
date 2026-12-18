---
description: the runtime entity schema reports both File and Binary columns as data value type 13, so the File type UId of a binding column has to come from the entity designer (type 25), with Binary as the fallback
applies-to:
  - clio/Command/BindingBinaryColumnTypeResolver.cs
  - clio/Command/DataBindingColumnRules.cs
  - clio/Command/McpServer/Tools/FileColumnTypes.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** - `RuntimeEntitySchemaRequest` reports a File column (for example `SysModuleReport.File`) and a Binary
column with the same data value type, 13. The runtime never reports 25 (File). The entity designer read
(`EntitySchemaDesignerService/GetSchemaDesignItem`) does tell them apart: a File column has `type` 25 there. So clio
declares a new binary binding column as File (`ba40cfc5-f554-4c26-8f57-1bb29cf43c4e`) only when the designer says 25,
and as Binary (`b7342b7a-5dde-40de-aa7c-24d2a57b3202`) otherwise, with a warning when the designer could not be read.
A stored column keeps its stored type UId.

**Why it is this way** - the runtime schema serves data access, where both are a byte stream.

**What breaks if you ignore it** - mapping 13 to a single UId declares every File column as Binary, or the reverse. On
the DB path the platform ignores the sent type UId (see
[`savebinding-ignores-the-column-type-uid-it-is-sent.md`](savebinding-ignores-the-column-type-uid-it-is-sent.md)),
but the local `create-data-binding` writes the UId into `descriptor.json` as is. A comparison of column types on this read
takes a File column for another type, so `sync-schemas` then reads the package for those columns
(`FileColumnTypes`). The designer read itself refuses an
empty package UId (HTTP 400 on a .NET Framework stand); see
[`designer-read-in-a-package-context-is-not-a-closure-view.md`](designer-read-in-a-package-context-is-not-a-closure-view.md).
