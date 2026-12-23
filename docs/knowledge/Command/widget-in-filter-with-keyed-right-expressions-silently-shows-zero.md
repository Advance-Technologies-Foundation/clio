---
description: A widget's stored In filter (filterType 4) whose rightExpressions is a keyed map saves fine, but the widget sends the stored tree to DataService SelectQuery as is, and the server cannot build it
applies-to:
  - clio/Command/Filters/EsqFilterReader.cs
  - clio/Command/Filters/EsqFilterTree.cs
  - clio/Command/Filters/WidgetFilterLocator.cs
  - clio/Command/McpServer/Tools/ExecuteEsqFilterValidator.cs
ticket: ENG-110748
date: 2026-12-22
---

**What is true** — Creatio saves a page body without looking at the ESQ filter trees stored in widget
configs. At run time the page sends a widget's `providing.filters.filter` to DataService `SelectQuery` as is:
creatio-ui only casts it (`entity-schema-query-utils.ts`, `_createCustomFilter`) and adds it to the query's
root group; devkit `FilterParser` does not read it. So the server's binder and `QueryExtension` decide what
builds, as for clio's `execute-esq`. An In leaf (`filterType: 4`) whose `rightExpressions` is a keyed map
(`{"c1": {...}}`, the shape of a group's `items`) fails there with
`ArgumentNullOrEmptyException: Value for argument "RightExpressions" must be specified`; with an array it
returns the real count. On the page the metric then shows 0; the only signs are a brief generic toast,
"Error occurred during the query execution", which does not name the widget, and a console error (checked on a
10.3 stand). The same stand check showed the server reads members in any case, `isEnabled: "false"` as
disabled, a missing `expressionType` as a schema column, and one written as text (`"0"`) as its number.

**Why it is this way** — the designer always writes `rightExpressions` as an array: every one of the 87 In
leaves among the 112 real stored filters in `clio.tests/Command/Filters/Fixtures/stored-esq-filters.json`
does, so nothing on the platform guards another shape. Agents that write filters by hand model
`rightExpressions` on the group's `items` map.

**What breaks if you ignore it** — loosening the In rule (`TakesRightExpressions` in `EsqFilterKinds`, checked by
`EsqFilterReader`) or letting the reader skip a leaf without a shape error brings back pages that save with
`success: true` and a metric that is wrong. Tightening a rule beyond what the server's binder may read blocks
working pages: the reader reads members as leniently as `execute-esq` does (`EsqFilterMembers.TryGet` and
`IsDisabled`), and the corpus test `Read_Should_Accept_Every_Stored_Filter_From_Product_Packages` guards
designer-saved filters, keep it green. A `merge` in the two model diffs is applied deep, so it may name only part of
an inherited filter (`PageWidgetFilter.IsPartial`): members it leaves out are not reported, not even in a filter the
merge adds as new, because the body alone does not tell the two apart.
