---
description: delete-schema --checksum refuses on a blank or unreadable SysSchema checksum, while update-page by default skips its check there (require-checksum refuses); update-page remove-resources refuses that fail-open path too
applies-to:
  - clio/Command/DeleteSchemaCommand.cs
  - clio/Command/PageUpdateOptions.cs
  - clio/Command/PageResourceRemoval.cs
  - clio/Command/PageSchemaMetadataHelper.cs
  - clio/Command/McpServer/Tools/DeleteSchemaTool.cs
ticket: ENG-108459
date: 2026-12-01
---

**What is true** — by default, `update-page` treats a present `SysSchema` row with an empty `Checksum` as
"checksum unavailable" and saves without comparing (`ConflictCheckApplied = false`, `conflictCheck: not-applied`).
With `require-checksum` (ENG-108457) it fails closed instead: a blank server checksum (a successful read
whose `Checksum` is empty) refuses the save with `conflict: checksum-unavailable`, a call with neither a
checksum nor a baseline is refused as `checksum-missing`, and nothing is written. A failed or malformed
checksum read is not `checksum-unavailable`: it is a plain failure (`success: false`, no conflict) that says
nothing was written and the same call can be retried. The strict read compares the row in the package the
save writes to; when the UId is stored in several packages and none of them is that package, the save is
refused and a retry returns the same refusal. The guarded `delete-schema` does the opposite: a `checksum` it cannot verify (empty column, no row for that UId
in that package, a failed query) refuses the delete with `conflict: checksum-unavailable`. The
`remove-resources` argument of `update-page` follows the delete, not the save: it is refused unless the
conflict check actually compared the page (`ConflictCheckApplied == true`), and it requires a caller checksum
and refuses `force`. The delete reads the checksum by schema UId plus `SysPackage.Name` without a manager
filter, because the same UId can be stored in several packages and `QuerySysSchemaRowByUId` only finds client
unit schemas. A guard argument passed blank is refused, and the MCP tool refuses unknown argument names
(`expected-checksum` is mapped to `checksum` in the error): either would otherwise turn the guarded delete into
the unguarded first-layer-by-name delete without any sign of it.

**Why it is this way** — these are the compensation operations of the Freedom UI page optimizer (toolkit
ENG-108326): they run unattended after a partial failure, and a delete cannot be undone. A save that skips its
check can be repeated after a fresh read; a delete or a removal that skips it can destroy a change someone else
made meanwhile.

**What breaks if you ignore it** — "aligning" the delete with `update-page` (skip the check on a blank
checksum) lets a compensating delete remove a schema that was changed since the agent created it, and the
caller is told the delete was guarded. Letting `remove-resources` run on the fail-open path removes keys from a
page whose state was never compared.
