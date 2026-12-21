---
description: A widget's stored In filter (filterType 4) whose rightExpressions is a keyed map saves fine and the metric silently shows 0; DataService SelectQuery fails on the same tree
applies-to:
  - clio/Command/Filters/EsqFilterReader.cs
  - clio/Command/Filters/EsqFilterTree.cs
  - clio/Command/McpServer/Tools/ExecuteEsqFilterValidator.cs
ticket: ENG-110748
date: 2026-12-21
---

**What is true** — Creatio saves a page body without looking at the ESQ filter trees stored in widget
configs. A `crt.IndicatorWidget` whose In leaf (`filterType: 4`) carries `rightExpressions` as a keyed map
(`{"c1": {...}}`, the shape of a group's `items`) renders **0**, with no error in the page, the browser or the
save response. The same filter group sent to DataService `SelectQuery` directly fails with
`ArgumentNullOrEmptyException: Value for argument "RightExpressions" must be specified`; with an array it
returns the real count. So the two consumers of one stored tree disagree, and only the widget path is silent.
clio's `execute-esq` refuses the keyed map before the call (`ExecuteEsqFilterValidator`).

**Why it is this way** — the designer always writes `rightExpressions` as an array: every one of the 87 In
leaves among the 112 real stored filters in `clio.tests/Command/Filters/Fixtures/stored-esq-filters.json`
does, so nothing on the platform guards another shape. Agents that write filters by hand model
`rightExpressions` on the group's `items` map.

**What breaks if you ignore it** — loosening the In rule (`TakesRightExpressions` in `EsqFilterKinds`, checked by
`EsqFilterReader`) or letting the reader skip a leaf without a shape error brings back pages that save with
`success: true` and show 0. Tightening a rule beyond what the designer writes blocks designer-saved
pages: the corpus test `Read_Should_Accept_Every_Stored_Filter_From_Product_Packages` is the guard, keep it green.
