---
description: WidgetFilterLocator finds stored ESQ filter groups two ways - the widget slots (filters.filter, filters, aggregationConfig.filter) take any group with items, everywhere else only a full IFilterGroup (filterType 6, an items map, logicalOperation) counts
applies-to:
  - clio/Command/Filters/WidgetFilterLocator.cs
ticket: ENG-110748
date: 2026-12-22
---

**What is true** — a page body never marks a value as an ESQ filter. In the slots the component catalog types
as `IFilterGroup` (widget and series `filters.filter`, a funnel's `filters`, `aggregationConfig.filter`) the
locator takes any group with `items`. Anywhere else it takes an object only with every required member of
`IFilterGroup`: `filterType` the number 6, an `items` object and `logicalOperation` - so a list's
`_PredefinedFilter.value`, a `recordsFilter` or a quick filter's `customFilter` is checked. A group that names
no schema has only its shape checked.

**Why it is this way** — a group without `logicalOperation` still runs (the server reads it as AND), so a
hand-written widget group may omit it. Outside the slots other components reuse the names: `crt.QuickFilter`
has a string `filterType` input and no `items`. All 112 filters in
`clio.tests/Command/Filters/Fixtures/stored-esq-filters.json` carry the three members.

**What breaks if you ignore it** — narrowing the slots to the full type stops checking hand-written widget
groups, where a keyed `rightExpressions` makes a metric show 0. Loosening the type rule lets a look-alike
config read as a filter and block the save; the caller's only way out is `validate: false`, which also turns
off the other page checks.
