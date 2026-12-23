---
description: VwProcessLib.Id is the schema UId, VwSysDcmLib.Id is the SysSchema row Id; join both version views by UId
applies-to:
  - clio/Command/ProcessPageUsages/ProcessPageUsageFinder.cs
ticket: ENG-94586
date: 2026-12-23
---

**What is true** — the two views that say which version is active have the same columns (`UId`, `Version`,
`IsActiveVersion`), but `Id` means different things. In `VwProcessLib` it equals the schema `UId`; in `VwSysDcmLib` it is
the `Id` of the `SysSchema` row. `UId` is the schema UId in both. A view may also have no row for an existing schema.

**Why it is this way** — the views belong to the platform and were written separately. Measured on a .NET Framework site.

**What breaks if you ignore it** — a filter on `Id` that works for processes finds no row for any case, without an error.
Read as "not active", that hides the very version that runs, so a missing row must be reported as unknown.
