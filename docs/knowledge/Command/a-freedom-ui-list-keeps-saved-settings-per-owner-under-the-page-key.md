---
description: Freedom UI keeps each owner's saved list layout in SysProfileData under Schema__<PageSchemaName>, and it replaces the list's columns for that owner, so a page save never reaches them - they keep the old columns, or see "Column not found" (DataTable.NotFoundColumn) where the row has no attribute for a saved column's code; only a newer-shape column (_designOptions.designSettings, modelMetadata.path) builds its own row attribute, an older-shape column's path builds none
applies-to:
  - clio/Command/SavedListSettings.cs
  - clio/Command/McpServer/Tools/SavedListSettingsProbe.cs
  - clio/Command/McpServer/Tools/PageUpdateTool.cs
  - clio/Command/McpServer/Tools/PageSyncTool.cs
  - clio.mcp.e2e/PageSyncToolE2ETests.cs
  - spec/adr/adr-saved-list-settings-report.md
ticket: APD-21135
date: 2026-12-21
---

**What is true** — sorting, resizing or picking columns of a Freedom UI list saves a page diff as a
`SysProfileData` row: `Key = Schema__<PageSchemaName>`, `SysUser` the user, or "All employees" / "All external
users" for an administrator's defaults (unit type 0; a user has type 4 or 5). One owner can have several rows.
- Columns are in one of two shapes: `viewConfigDiff[name=<list>].values.columns[]` with `code` and `path`
  (older), or `values._designOptions.designSettings.columns[]` with `viewMetadata.code` and
  `modelMetadata.path` (newer; the primary column has no code). Older sorting is
  `viewModelConfig.attributes.<Items>Sorting.value[].columnName`; a newer sort without a row attribute is dropped.
- The diff is merged after the page's own parts (creatio-ui `schema-parts.service.ts`, `_setParts`), so the saved
  columns win. For newer columns the browser builds the row attribute from `modelMetadata`
  (`_applyDataGridColumns` in the shell bundle, `Resources/Shell`): that is how a column a user added works, an
  aggregated one on a backward reference (`[Activity:UsrTradeRequest].Id`) included. An older column's `path`
  builds nothing; its row has an attribute only when the page, or the saved diff's own view model
  (`viewModelConfig.attributes.<Items>.viewModelConfig.attributes.<code>`), declares one.
- The browser saves and resets a layout with `POST DataService/json/SyncReply/UserSchemaProfile`
  (`{key, data, sysAdminUnitIds}`, creatio-ui `user-schema-profile.service.ts`); empty `data` deletes the row.
- Not under this key: a lookup page (`Schema__<Template>__<Entity>`) and some selection windows
  (`<Page>__<Grid>`, no `Schema__`).

**Why it is this way** — the layout is the user's own data and the platform never migrates it when a page
changes. Reading it depends on the site: a netcore stand returns `ObjectData` from a DataService select, a .NET
Framework stand refused it with `NotSupportedException` (ENG-95229), and DataService does not insert it as text.

**What breaks if you ignore it** — a column fix saves, `get-page` shows it, and the people who once sorted that
list still see the old column, with no error anywhere. A check that trusts an older column's `path` misses people
who see "Column not found"; one that judges only the page's columns names everybody who added a column. A test that
seeds a layout through a DataService insert fails; seed and reset it through `UserSchemaProfile`. The rules were
read from one stand's bundle on 20-21 Dec 2026: if a Creatio release changes them, update this record and
`SavedListSettingsAnalyzer` together.
