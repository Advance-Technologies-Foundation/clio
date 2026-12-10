---
description: Enable live data update (useLiveEditing) is composed per package layer as a metadata diff, so a layer that depends on the package holding true switches it off and one outside that chain cannot; the merged read resolves the effective value with one full-hierarchy GetSchema call and trusts it only with the isFullHierarchyDesignSchema marker
applies-to:
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaDesignerClient.cs
  - clio/Command/EntitySchemaDesigner/EntitySchemaDesignerDtos.cs
  - clio/Command/SetEntitySchemaPropertiesCommand.cs
  - clio/Command/GetEntitySchemaPropertiesCommand.cs
ticket: ENG-108906
date: 2026-12-09
---

**What is true** — `EntityDesignSchemaDto.UseLiveEditing` is the Object Designer's
**Enable live data update**. Measured on Creatio 10.3.1314 (stand se1031314d) on 2026-12-09;
the behaviour it explains was reproduced the same day on 10.2.1166 and 10.3.1314.

- A layer's `SysSchema.MetaData` holds a **diff** against the schema composed from that
  layer's own dependency closure, not a snapshot. On `Account`, with the flag `true` in
  `CrtCustomer360App`, writing `false` produced: `+ MetaData.Schema.D38 true` in
  `CrtCustomer360App`; `- MetaData.Schema.D38` in `UsrAccOverride`, which depends on it; and
  **no** `D38` line at all in `Custom`, which does not.
- So a layer that depends on the package holding `true` records an explicit removal and the
  runtime drops the flag: the merged read then answers `false`. A layer outside that
  dependency chain never saw the `true`, so `false` is already its own composed value and
  nothing is recorded, while the runtime keeps `true`. Neither direction is final on its own.
- Each layer's row of one schema carries its **own** `SysSchema.UId`; the schema is not one
  row shared by the layers.
- The by-name `RuntimeEntitySchemaRequest` omits the flag, and its `packageUId` is empty, so
  it cannot name the final layer either.
- `EntitySchemaDesignerService.svc/GetSchema` with a layer's `uId` and `useFullHierarchy:
  true` composes the schema over the whole package topology (the runtime view) and answers
  `isFullHierarchyDesignSchema: true`. clio's merged read uses that one call (~200 KB answer,
  under a second on the stand).
- A package-scoped `GetSchemaDesignItem` read (`--package`) composes only that package's
  dependency closure: `Custom` reported `false` while the runtime was `true`.

**Why it is this way** — The full-hierarchy branch in creatio-core
(`BaseGetDesignSchemaDtoQuery.GetSchema`) runs only when the app setting
`Feature-AutoAddPackageDependencies` is on. When it is off the site silently answers with
the requested layer alone and `isFullHierarchyDesignSchema: false`. (Not verified by reading
core at this version: taken from the behaviour of the two answers.)

**What breaks if you ignore it** — Trusting either answer from a `GetSchema` without
`isFullHierarchyDesignSchema` reports a value the runtime does not use, in either direction.
That is why the merged read returns a value only with that marker and `null` otherwise.
`set-entity-schema-properties --use-live-editing false` written outside the dependency chain
of the package holding `true` reports success and changes nothing the runtime sees; clio
reads the effective value back after such a write and warns when it is provably still `true`.
