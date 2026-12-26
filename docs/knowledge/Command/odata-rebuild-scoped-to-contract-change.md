---
description: OData entities are rebuilt only when a mutation changes the published OData contract (name/EDM type/nullability/navigation properties) - required and every other designer-only flag does not; clio must request the rebuild itself, because a compile-creatio does not reliably restore a stale model
applies-to:
  - clio/Command/EntitySchemaDesigner/ODataContractImpact.cs
  - clio/Command/EntitySchemaDesigner/EntitySchemaPublisher.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
  - clio/Command/McpServer/Tools/SchemaSyncODataModel.cs
  - clio/Common/CreatioResponseError.StructuredDetail.cs
ticket: APD-21902
date: 2026-12-26
---

**What is true** — the OData `$metadata` document Creatio publishes for an entity carries only four
things per property: the property name, its EDM type, its nullability, and navigation properties
(for lookups/references). Measured on a live stand by publishing a mutation with the rebuild
suppressed and diffing `$metadata` before and after: caption, description, default value, mask,
usage type, and the `required` flag are all absent from the document, so a mutation that only
touches one of those leaves `$metadata` byte-for-byte identical. `required` in particular does not
map onto the EDM `Nullable` attribute — the two are tracked separately, so setting `required` is not
a nullability change from OData's point of view. Only adding/removing a column, renaming a column
(`--new-name`, which is literally the property name the document publishes), changing a column's
type, or changing a column's reference schema alters the document, and only those mutations request
the rebuild (`ODataContractImpact.Changed`); everything else takes the `Unchanged` branch and skips
it. After a schema save the model is rebuilt by the server-side background task that
`WorkspaceExplorerService.RunODataBuild` queues, which is what clio asks for from
`EntitySchemaPublisher`; the save and the publish do not queue it.

A full compile is not a substitute for that request. Measured in the retest of APD-20112 with
`RunODataBuild` blocked, so that the model stayed stale: `compile-creatio` restored OData on
.NET Framework (10.2.1167, 1 of 1) and did not on .NET (10.2.1199, 0 of 2, not even after a site
restart). Why it fails on .NET is not known: in the core trunk a non-optimized compile builds the
OData project too (`WorkspaceBuilder.BuildInternalNetStandard`). Requesting `RunODataBuild` again, which
is what the same `sync-schemas` batch sent again does, restored it on both: in about 30 s on .NET
(10.2.1199, 2 of 2) and in about 80 s on .NET Framework (10.3.1577, 2 of 2).

**Why it is this way** — the rebuild is a 90-120s server-side compilation that also holds
`conf\_MetaInfo.json` open for its whole duration, so a publish that starts inside that window fails
on a sharing violation. Requesting it after every mutation, including ones that cannot change what
gets published, buys nothing (the document is identical) while paying the full cost and colliding
with the very next publish.

**What breaks if you ignore it** — treating `required`, or any other designer-only property, as
contract-changing reintroduces a rebuild the diffed `$metadata` proves is a no-op: the caller waits
90-120s and collides with adjacent publishes for zero observable difference in what OData serves. In
the other direction, assuming some other code path (a plain `SaveSchema`, a `compile-creatio` run, an
unrelated command) will pick up the slack and rebuild OData for a genuine contract change is also
wrong: skip the rebuild request here and the new column silently stays unreachable over OData until
something requests `RunODataBuild` again. For the same reason a message about a stale model must not
advise `compile-creatio`: on .NET the caller waits for a long full compile and the model is still stale.
