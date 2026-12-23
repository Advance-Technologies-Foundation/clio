---
description: get-related-page-addon returns the top add-on layer whatever package is asked; create-related-page-addon into a package below that layer fails with "cyclic dependency chains were found" after the save
applies-to:
  - clio/Command/RelatedPages/RelatedPageAddonService.cs
  - clio/Command/AddonSchemaDesigner/EntityAddonTarget.cs
ticket: ENG-111225
date: 2026-12-23
---

**What is true** — checked on Creatio 10.2.1168 with one object and three packages:

- clio reads the add-on with `useFullHierarchy: true`. The answer holds the configuration of the topmost
  `RelatedPage` layer, also for a package that has its own lower layer or none.
- The first write into a package creates its layer from that answer, so the new layer keeps the preview page of the
  layers below. The server adds the missing dependency on the package of the lower layer by itself.
- A write into a package BELOW the topmost layer changes that lower layer, and then the server reports "The changes
  were saved, but cyclic dependency chains were found". clio returns the error and skips the cache reset and the
  static rebuild. The runtime can show a mix of layers until the next successful write.
- Creatio returns no entry for the object from `GetEntityData` while the page set is empty, so a preview page without
  a bound page is stored but not shown.

**Why it is this way** — the runtime uses only the topmost layer (`RelatedPages.Merge` in core is empty), and a layer
written from a partial view would lose what the lower layers configured.

**What breaks if you ignore it** — a read from a lower package looks like that package's own configuration, and a
write there reports a failure although the layer was changed. Write into the package of the topmost layer.
