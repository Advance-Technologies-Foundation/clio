---
description: update-page parent-* guards a replacing-schema create by the environment's top layer plus a target→parent package dependency check, and fails closed; get-page schema-uid/package-name reads one layer and must never write the name-keyed .clio-pages baseline
applies-to:
  - clio/Command/PageReplacingParentGuard.cs
  - clio/Command/PageUpdateOptions.cs
  - clio/Command/PageGetOptions.cs
  - clio/Command/PageBaselineGuard.cs
  - clio/Command/McpServer/Tools/PageGetTool.cs
  - clio/Command/McpServer/Tools/PageUpdateTool.cs
ticket: ENG-109662
date: 2026-12-16
---

**What is true** — the "parent" a guarded create (`update-page` `parent-schema-uid` / `parent-package-name` /
`parent-checksum` with `target-package-uid`) compares is the TOP layer of the page as the designer hierarchy
returns it (`GetParentSchemas(root, targetPackage)[0]`), not the `parent.uId` the replacing DTO carries: that
field always points at the page's root variant, whatever layer the new schema sits on. `GetParentSchemas` sends
`useFullHierarchy: true`, so that top layer is the environment's, not the one the target package can see: with
packages B and D both on A and D holding the top layer, a read from B still returns D's layer. The guard therefore
also requires the target package to depend on the parent's package, directly or transitively
(`SysPackageDependency`); otherwise, or when the target's name or the dependencies cannot be read, it refuses as
`parent-changed` with `targetPackageName` set. Reopen of ENG-109662, 2026-12-15: without it the create succeeded
and the new layer ranked A, B, D — below the parent it claimed to replace — and the save silently added a
dependency on the page's package to the target. The checksum is read by schema UId plus `SysPackage.Name` and fails closed (blank, no row or a failed query
refuse as `parent-checksum-unavailable`), like the guarded `delete-schema`. The guard is create-only: a target
package that already holds a layer is refused as `schema-created-externally`. The parent and the absence are read
again right before `SaveSchema`; the save itself takes no precondition, so it is not atomic.

`get-page` with `schema-uid` / `package-name` reads one layer and writes NO `.clio-pages` files; the MCP tool
returns the body inline as `raw.body`. It merges no bundle: the strict differ can reject an inherited layer, and
that must not cost the caller the checksum it needs for the guarded create. A guarded create suppresses the
"did not run" / "NOT checked" baseline warnings (`PageBaselineGuard`) and the package-choice refusal: its own
parent check governs the save.

**Why it is this way** — the toolkit page optimizer (ENG-108326, PR-F) creates a replacing layer over a read-only
one unattended, from a snapshot it approved; a skipped check would put a change computed against an old parent on
top of a new one. `.clio-pages/{schema}/meta.json` is keyed by schema name and is the baseline the default
`update-page` / `sync-pages` compare against.

**What breaks if you ignore it** — comparing the DTO's `parent.uId` (the root) lets a layer added in between
pass the guard. Dropping the dependency check reports a guarded create whose layer is overridden by the parent. Letting a blank parent checksum through (the `update-page` default for the editable schema)
creates the layer with no comparison while reporting a guarded create. Writing the exact read through
`PageFileWriter` stamps another layer's checksum into the name-keyed baseline, so the next unpinned save of the
page is refused as modified outside the session, or compares the wrong schema.
