---
description: GetSchemaDesignItem in a package's context returns the whole schema (every layer's columns) whatever that package depends on; only the own/inherited split per layer tells which package adds a column
applies-to:
  - clio/Command/PrintableColumnCheck.cs
  - clio/Command/BindingBinaryColumnTypeResolver.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** — `EntitySchemaDesignerService.svc/GetSchemaDesignItem` with `useFullHierarchy=true` and the
`packageUId` of a package that does not depend on a schema's upper layers still returns the schema with every
column of every layer. Measured on a .NET Framework stand: `Contract` read in the context of `Base` listed all 25
columns, including `Amount`, `Currency`, `CurrencyRate` and `PrimaryAmount`, which only `CrtOrderContractMgmtApp`
adds; all 25 came back as `inheritedColumns`. Read in the context of a package that holds a layer of the schema,
`columns` lists exactly what that layer adds (`CrtOrderContractMgmtApp`: those four; the root layer `CrtContract`:
its 14), and `inheritedColumns` holds the parent schema's columns plus every other layer's, outside the package's
dependencies included.

So "which package defines column X" is answered per layer: read the schema's `SysSchema` layers, read the designer in
each layer package's context, and take the layers whose `columns` list X. A column no layer lists comes from the
parent schema.

The parent is cheaper to ask directly (measured on the same stand, 2026-12-10). A layer read returns `parentSchema`
with its `name` (`BaseEntity` for `Contact` and `Contract`) and no columns. A read of the parent in the root layer's
package context lists its columns (`Id`, `CreatedOn`, `CreatedBy`, `ModifiedOn`, `ModifiedBy`, `ProcessListeners`) in
under a second. Per-layer reads are slow: `Contact` has 15 layers, and its first read took 7.5 s.

**Why it is this way** — the designer composes the schema from the configuration the application has loaded, not
from the requesting package's dependency closure. The `SchemaIsNotAvailableException` described in
`designer-html-page-means-a-missing-package-dependency.md` was not raised for these reads.

**What breaks if you ignore it** — a check that reads the designer once in the target package's context and treats
"column listed" as "column available to the target" never finds a missing dependency: `bind-printable` would accept a
printable whose fields use a column the target's dependencies do not install, and the package would fail on another
environment with no error at bind time. `PrintableColumnCheck` therefore reads per layer, and only for schemas that
have a layer outside the closure. It reads the closure's layers first, then the parent, and the outside layers last,
so a parent column such as `CreatedOn` costs two reads instead of one per layer. The reverse holds too: `BindingBinaryColumnTypeResolver`, which needs only a
column's declared type, reads the designer in any one layer package of the schema and finds the column among `columns`
or `inheritedColumns`; the designer refuses an empty `packageUId` (HTTP 400 on a .NET Framework stand), so a local
binding, which has no package on the environment, cannot pass one.
