---
description: Enable live data update (useLiveEditing) is OR across package layers; the merged read resolves it with one full-hierarchy GetSchema call, and a single-layer read can show false while the runtime is true
applies-to:
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaDesignerClient.cs
  - clio/Command/EntitySchemaDesigner/EntitySchemaDesignerDtos.cs
  - clio/Command/SetEntitySchemaPropertiesCommand.cs
  - clio/Command/GetEntitySchemaPropertiesCommand.cs
ticket: ENG-108906
date: 2026-12-07
---

**What is true** — `EntityDesignSchemaDto.UseLiveEditing` is the Object Designer's
**Enable live data update**. Verified on Creatio 10.2.1166 (.NET Core, stand se1021166):

- The flag is stored in a layer's `SysSchema.MetaData` (`Schema.D38`) only when it is
  `true`; the writer skips the default `false`. Saving `false` on a layer just removes the
  entry, and a layer without the entry inherits the layer below. So no layer can switch the
  flag off once a lower layer switched it on: the effective value is an OR over the layers.
  The generated classes agree: every `ContactSchema` layer above `CrtCustomer360App` was
  generated with `UseLiveEditing = true`.
- The by-name `RuntimeEntitySchemaRequest` omits the flag, and its `packageUId` is empty,
  so it cannot name the final layer either.
- `EntitySchemaDesignerService.svc/GetSchema` with the runtime `uId` and
  `useFullHierarchy: true` composes the schema over the whole package topology (the runtime
  view) and answers `isFullHierarchyDesignSchema: true`. clio's merged read uses that one
  call (~200 KB answer, under a second on the stand).
- A package-scoped `GetSchemaDesignItem` read (`--package`) composes only that package's
  dependency closure: Contact read through `CrtSequence` reported `false` while the runtime
  was `true`, because `CrtSequence` does not depend on `CrtCustomer360App`.

**Why it is this way** — The full-hierarchy branch in creatio-core
(`BaseGetDesignSchemaDtoQuery.GetSchema`) runs only when the app setting
`Feature-AutoAddPackageDependencies` is on. When it is off the site silently answers with
the requested layer alone and `isFullHierarchyDesignSchema: false`.

**What breaks if you ignore it** — Trusting a `false` from a single layer, or from a
`GetSchema` answer without `isFullHierarchyDesignSchema`, reports live updates as off while
open pages still refresh. That is why the merged read returns `true` from any answer (no
layer can hide a `true`), `false` only with the full-hierarchy marker, and `null` otherwise.
`set-entity-schema-properties --use-live-editing false` on a layer above a `true` layer
reports success but changes nothing the runtime sees.
