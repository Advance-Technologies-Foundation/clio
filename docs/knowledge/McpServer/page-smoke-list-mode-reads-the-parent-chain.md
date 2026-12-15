---
description: page-smoke decides list or form from ParentSchemaName in list-pages rows; a same-named override in another package has itself as parent
applies-to:
  - clio/Command/RuntimeVerification/PageSmokeModes.cs
  - clio/Command/RuntimeVerification/PageSmokeModeResolver.cs
  - clio/Command/McpServer/Tools/PageSmokeTool.cs
ticket: ENG-109327
date: 2026-12-15
---

**What is true** — list-pages reports only the direct parent of a page (`parentSchemaName`). A Freedom UI list page is a list when its parent, or a named parent up to three steps away, is built on one of `ListPageV3Template`, `ListPageV2Template`, `ListFreedomTemplate` or `BaseGridSectionTemplate`. A page that overrides a page of the same name in another package has itself as parent in its own row, so the base row of that name, in the base package, decides. `BaseMobileListTemplate` is deliberately not a list template: a mobile list is not on the web `#Section/` route. A page the environment does not list is opened as a form, with a warning. A failed lookup of a named parent does not decide the mode while another row of the page still proves a list page; the failure is reported only when no row does. Each schema name is looked up once per decision, so a parent shared by two branches is queried once. The `#Section/` route for a list page is not verified on a live stand yet (AC-1 on `se1031314b` is pending), so the list-route claim stays unverified until that check passes.

**Why it is this way** — one row gives only the direct parent, and the list template can sit further up the chain (seen on stand se1031314b: `ListPageV3Template` for most list pages, `BaseGridSectionTemplate` for `AppFeature_ListPage`, same-named overrides such as `Opportunities_ListPage`). The mode has to be read from the chain, not from the first row.

**What breaks if you ignore it** — a detection that reads only the direct parent sends a list page built on a named base down the form path, which opens it on `#Card/`. That route for a list page is not verified here, so the failure would not name the mode. Treating a same-named override as a real parent makes the walk loop on itself; the walk skips it and reads the base row instead. A chain deeper than three named parents is treated as a form on purpose; a longer chain needs its bound raised here and in `PageSmokeModeClassifier.MaxParentDepth`. A failed parent lookup that ends the walk early hides a sibling row that proves a list, so the fallback warning would name a read failure for a page whose mode was known.
