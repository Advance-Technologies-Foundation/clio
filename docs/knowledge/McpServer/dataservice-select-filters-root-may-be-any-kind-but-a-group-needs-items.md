---
description: DataService SelectQuery filters - a group (filterType 6) without items throws NullReferenceException, a filter without filterType throws NotSupportedException None, but the ROOT may be a plain comparison
applies-to:
  - clio/Command/McpServer/Tools/ExecuteEsqFilterValidator.cs
date: 2026-12-12
---

**What is true** — `Terrasoft.Nui.ServiceModel.Extensions.QueryExtension.CreateFilter` switches on
`filterType`. A missing `filterType` deserializes as `None` and falls to the `default` branch,
`throw new NotSupportedException(filterConfig.FilterType.ToString())` - the caller sees
`NotSupportedException: None`. `CreateFilterGroupFilter` enumerates `filterConfig.Items.Values` with no
null check, so a group (6) without `items` - typically a comparison written straight at the root with
`filterType: 6` - is a `NullReferenceException`. The per-kind members are checked with
`CheckArgumentNull` (compare needs `leftExpression` + `rightExpression`, between the two `right*Expression`s,
in `rightExpressions`, segment `segmentFilterOptions`). The ROOT `filters` object goes through the same
`CreateFilter`, so a root comparison (`filterType: 1`) is VALID and is added as is; a filter with
`isEnabled: false` is skipped before it is built (root: `AddQueryFilters` returns; items:
`Where(v => v.IsEnabled)`). A group is built from `items` ONLY (`IsNot`, `LogicalOperation`, then each
enabled item): `leftExpression` / `rightExpression` sent next to `items` are ignored without an error, so the
query runs without that comparison - the validator warns about it instead of refusing, since the server
does build the group. Read from the TSBpm trunk source on 2026-12-12.

**Why it is this way** — the DataService trusts the Freedom UI client, which always builds these trees
itself; nothing on the server turns a malformed tree into a readable error.

**What breaks if you ignore it** — tightening `ExecuteEsqFilterValidator` to "the root must be a group"
refuses queries the server runs; validating disabled filters refuses page filters that carry a disabled
placeholder. Loosening it back lets agents hit the opaque exceptions again: in the isolated-agent runs
that motivated the check, 7 of 7 agents that queried Sub-agent parameters wrote the root-comparison shape.
