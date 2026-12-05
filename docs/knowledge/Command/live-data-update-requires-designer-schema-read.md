---
description: RuntimeEntitySchemaRequest omits useLiveEditing, so get-entity-schema-properties needs a package to read Enable live data update
applies-to:
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
  - clio/Command/GetEntitySchemaPropertiesCommand.cs
ticket: ENG-108403
date: 2026-12-04
---

**What is true** — `EntityDesignSchemaDto.UseLiveEditing` carries the Object Designer's
**Enable live data update** setting. On Creatio 10.2.1166, a server-side PATCH left the
open `UsrLiveProbeApp` form stale for 20 seconds with the flag off. With the flag
enabled by the clio setter, the same change appeared on a form opened afterwards within
5 seconds, with no compile or restart. Setting the flag back to false stopped updates.

**Why it is this way** — The designer read reports only the selected package layer's
value. The runtime `EntitySchema` contract in creatio-core
(`TSBpm/Src/Lib/Terrasoft.Nui.ServiceModel/DataContract/DataContract.cs`) omits
`useLiveEditing`, so clio returns `null` for the merged value.

**What breaks if you ignore it** — A page can still live-update when one layer reports
`false`. On the same stand, Account and Contact both reported `false` in `Custom` and
`CrtCoreBase`, yet their open forms refreshed. `CrtCustomer360App` enabled the flag
for both objects. `SalesEnterprise`, `CrtTouchPointInC360`, and `CrtDigitalAdsInC360`
also enabled it for Contact. Verify a write on the layer it edited.
