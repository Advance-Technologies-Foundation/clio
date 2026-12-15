---
description: page-smoke reads list or form mode from the ParentSchemaName rows of list-pages, following named parents up to three steps; a same-named override names itself as its parent
applies-to:
  - clio/Command/RuntimeVerification/PageSmokeModes.cs
  - clio/Command/RuntimeVerification/PageSmokeModeResolver.cs
  - clio/Command/McpServer/Tools/PageSmokeTool.cs
ticket: ENG-109327
date: 2026-12-15
---

**What is true** — list-pages returns only the direct parent of each page row, so the list template of a list page can sit behind named parents. The walk follows named parents up to three steps. A row whose parent has its own name is a same-named override in another package: the walk skips it, and the base row of that name decides.

**Why it is this way** — one row answers "what is my direct parent", not "is this a list page". The mode has to be read from the chain.

**What breaks if you ignore it** — a walk that stops at the direct parent sends a list page built on a named base down the form path, which opens it on `#Card/`. Following an override as a real parent makes the walk loop on itself. A chain deeper than three named parents is treated as a form on purpose; a longer chain needs `PageSmokeModeClassifier.MaxParentDepth` raised as well.
