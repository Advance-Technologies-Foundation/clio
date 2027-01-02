---
description: get-related-page-addon returns the top add-on layer whatever package is asked; create-related-page-addon into a package below that layer fails with "cyclic dependency chains were found" after the save
applies-to:
  - clio/Command/RelatedPages/RelatedPageAddonService.cs
  - clio/Command/AddonSchemaDesigner/EntityAddonTarget.cs
ticket: ENG-111225
date: 2026-12-23
---

**What is true** — seen on Creatio 10.2.1168 with one custom object without a section and three packages:

- clio reads the add-on with `useFullHierarchy: true`. For the preview page the answer has the value of the topmost
  `RelatedPage` layer, also when that layer has none and a lower one has. It is the same for every package asked,
  with a lower layer of its own or without any.
- The first write into a package creates its layer from that answer, so the new layer keeps the preview page. The
  server adds the missing dependency on the package of the lower layer by itself.
- A write into a package BELOW the topmost layer changes that lower layer, and then the server reports "The changes
  were saved, but cyclic dependency chains were found". clio returns the error and skips the cache reset and the
  static rebuild. It happens with and without a preview argument.
- After such a failed write the page set read from the other packages had the same page twice: the rewritten rows of
  the lower layer were listed beside the rows of the upper one.
- After such a failed write the next successful write, into a new top layer, left the previous preview page of the
  lower layer at runtime. A second identical write corrected it. The cause is not known.
- `GetEntityData` returned no entry for the object while its page set was empty, so its preview page was stored but
  not shown.

**Why it is this way** — not confirmed. Probably clio sends the upper layer's data into the lower package, so the lower
package then refers to the upper one. When this was seen, clio also gave every row a new UId on each write, so the platform
could not match the rows of two layers; since ENG-111606 a row that keeps its role, record type and default flag keeps
its UId. The observations above were not repeated after that change.

**What breaks if you ignore it** — a read from a lower package looks like that package's own configuration, and a
write there reports a failure although the layer was changed. Write into the package of the topmost layer.
