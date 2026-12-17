---
description: a Sub-agent replacement saved in package B while one already exists in package A makes B depend on A, not on the product package
applies-to:
  - clio/Command/SubAgentDesigner/SubAgentDesigner.cs
ticket: ENG-110188
date: 2026-12-17
---

**What is true** — when the designer saves a replacement of a product Sub-agent, it adds a dependency from the
target package on the package of the schema the replacement extends. That is the product package only for the
first replacement. Measured on studio-16445489 (Creatio 10.3, .NET Framework) with `TextTranslation`
(`CrtTranslateProviders`): replacements saved in turn in `UsrRes110188A`, `B` and `C` made A depend on
`CrtTranslateProviders`, B on A, and C on B. An in-place update of an existing replacement added nothing.

**Why it is this way** — the designer extends the top schema of the replacement chain, as the Sub-agent page
does, and the dependency follows the parent schema's package.

**What breaks if you ignore it** — an answer that names the product package as the new dependency is wrong
from the second replacement on: the user removes a dependency that was never added and leaves the real one,
and deleting this replacement brings back the other package's replacement, not the product Sub-agent. clio
therefore reads `SysPackageDependency` before and after the save and reports the difference.
