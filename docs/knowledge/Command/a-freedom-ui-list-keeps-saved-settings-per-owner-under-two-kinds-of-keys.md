---
description: Freedom UI keeps each owner's saved list layout in SysProfileData under the list's own key <Page>__<List> (bare design settings, what the browser writes today) and, from earlier versions, under Schema__<Page> (a diff of the page) - read both, because it replaces the list's columns for that owner, so a page save never reaches them - they keep the old columns, or see "Column not found" (DataTable.NotFoundColumn) where the row has no attribute for a saved column's code; only a newer-shape column (_designOptions.designSettings, modelMetadata.path) builds its own row attribute, an older-shape column's path builds none
applies-to:
  - clio/Command/SavedListSettings.cs
  - clio/Command/McpServer/Tools/SavedListSettingsProbe.cs
  - clio/Command/McpServer/Tools/PageUpdateTool.cs
  - clio/Command/McpServer/Tools/PageSyncTool.cs
  - clio.mcp.e2e/PageSyncToolE2ETests.cs
  - spec/adr/adr-saved-list-settings-report.md
ticket: APD-21135
date: 2026-12-24
---

**What is true** — sorting, resizing or picking columns of a Freedom UI list saves a `SysProfileData` row:
`SysUser` is the user, or "All employees" / "All external users" for an administrator's defaults (unit type 0; a
user has type 4 or 5). One owner can have several rows, and two kinds of keys hold layouts at once.
- **The list's own key, `<Page>__<List>`** — what the browser writes since Nov 2025 (creatio-ui RND-79589,
  `DataGridDesignSettingsProfileRepository`). `<List>` is the element name without every character but ASCII
  letters, digits and `_`. After it, `__Folder__<FolderId>` is the layout for one folder, and `__<Object>` the layout
  of a selection window opened for that object. `ObjectData` is the bare design settings, with no `schema` around
  them: `columns[]` with `viewMetadata.code` and `modelMetadata.path` (the primary column has no code), and
  `sorting[]` with `columnCode`.
- **The page's key, `Schema__<Page>`** (`Schema__<Page>__<Object>` for a selection window, whose page is
  `BaseLookupPageTemplate` unless the request names another) — still read and written for the page's other settings,
  and a list layout from an earlier version is still applied from it. Saving the list again moves that owner's
  layout to the list's key. `ObjectData` is a diff of the page, with columns in one of two shapes:
  `viewConfigDiff[name=<list>].values.columns[]` with `code` and `path` (older), or the design settings above in
  `values._designOptions.designSettings` (newer). Older sorting is
  `viewModelConfig.attributes.<Items>Sorting.value[].columnName`; a newer sort without a row attribute is dropped.
- Not every row under `<Page>__` is a layout: the filter panel keeps `<Page>__<View>_State` and
  `<Page>__<View>_Visible` there (creatio-ui `filter-builder-attribute-name.helper.ts`). Match what follows the page
  name with the page's lists, or name people who never set up a list.
- When both kinds exist for a list, the browser shows the one under the list's key, a role's included: after an
  administrator saves the defaults for everyone, a user's older layout under the page's key stays stored but is not
  shown. A selection window has the same order, `<Page>__<List>__<Object>` before `Schema__<Page>__<Object>`
  (creatio-ui `lookup-page-data-grid-design-settings-profile-repository.service.ts`). clio leaves such a layout out.
- .NET can fail on data the browser reads: `JSON.stringify` keeps half of a surrogate pair as `\ud800`, and
  `System.Text.Json` throws when that string is read. Name the row's owner as unchecked, not as unaffected.
- The diff is merged after the page's own parts (creatio-ui `schema-parts.service.ts`, `_setParts`), so the saved
  columns win. For newer columns the browser builds the row attribute from `modelMetadata`
  (`_applyDataGridColumns` in the shell bundle, `Resources/Shell`): that is how a column a user added works, an
  aggregated one on a backward reference (`[Activity:UsrOrder].Id`) included. An older column's `path`
  builds nothing; its row has an attribute only when the page, or the saved diff's own view model
  (`viewModelConfig.attributes.<Items>.viewModelConfig.attributes.<code>`), declares one.
- "Restore default settings" in the list's menu deletes the user's row under the list's key and puts the list in their
  `Schema__<Page>` diff back to what "All employees" has (creatio-ui `data-grid-metadata-transfer.service.ts`), so it
  works for a layout under either key. With a folder selected that has its own layout, it deletes only that one, so a
  person can have to do it twice.
- The browser saves and resets a layout with `POST DataService/json/SyncReply/UserSchemaProfile`
  (`{key, data, sysAdminUnitIds}`, creatio-ui `user-schema-profile.service.ts`); empty `data` deletes the row.
- A selection window's page gets its object and the row attributes of its primary, display and color columns
  only as the window opens (`DataSourcesLookupPagePreprocessor`), so the saved page does not tell which saved
  columns are broken there; what a save took off the list is still known.
- DataService's `StartWith` becomes an unescaped `LIKE`: `_`, which every one of these keys has, matches any
  character, and the case may be ignored. Compare the returned keys again.

**Why it is this way** — the layout is the user's own data and the platform never migrates it when a page
changes. Reading it depends on the site: a netcore stand returns `ObjectData` from a DataService select, a .NET
Framework stand refused it with `NotSupportedException` (ENG-95229), and DataService does not insert it as text.

**What breaks if you ignore it** — a check of `Schema__<Page>` alone finds nobody on a current site: its test passed
because it seeded that key itself, and QA found the gap by saving a layout in the browser. A column fix saves,
`get-page` shows it, and the people who once sorted that list still see the old column, with no error anywhere. A
check that trusts an older column's `path` misses people who see "Column not found"; one that judges only the page's
columns names everybody who added a column. A test that seeds a layout through a DataService insert fails; seed and
reset it through `UserSchemaProfile`. The rules were read from one stand's
bundle on 20-21 Dec 2026. Checked in a browser on 10.2.1119 on 24 Dec 2026: the three list keys (list, folder,
selection window), their shape, the order between the two kinds of keys, and the restore of a layout under a list's
key; the restore of an older one was only read in the code. If a Creatio release changes them, update this record and
`SavedListSettingsAnalyzer` together.
