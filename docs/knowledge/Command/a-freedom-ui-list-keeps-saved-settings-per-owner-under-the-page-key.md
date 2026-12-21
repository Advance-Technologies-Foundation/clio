---
description: Freedom UI keeps each owner's saved list layout in SysProfileData under Schema__<PageSchemaName>; the saved columns replace the list's columns for that owner, a column saved with its own modelMetadata path builds its own row attribute, and a cell says "Column not found" only when the row has no attribute for the column's code. update-page and sync-pages compare the page before and after a save and name the owners left broken or on replaced columns; they change nothing.
applies-to:
  - clio/Command/SavedListSettings.cs
  - clio/Command/McpServer/Tools/SavedListSettingsProbe.cs
  - clio/Command/McpServer/Tools/PageUpdateTool.cs
  - clio/Command/McpServer/Tools/PageSyncTool.cs
ticket: APD-21135
date: 2026-12-21
---

**What is true** — checked on a local netcore Creatio on 20 Dec 2026, in its `SysProfileData` and in its Freedom UI bundle (`Resources/Shell`):
- A Freedom UI page's saved settings are `SysProfileData` rows with `Key = Schema__<PageSchemaName>`. Lookup pages use `Schema__<Template>__<Entity>`.
- `SysUser` names each row's owner. "All employees" and "All external users" (unit type 0) hold an administrator's defaults; a user's own row has type 4. One owner can hold more than one row for a page.
- `ObjectData` is a page diff. A list's columns are `viewConfigDiff[name=<list>].values.columns[]` with `code` and `path`, or `values._designOptions.designSettings.columns[]` with `viewMetadata.code` and `modelMetadata` (`name`, `path`). The newer shape also keeps the primary column as `{"modelMetadata":{"name":"Id","path":"Id"}}`, with no code. Sorting is `viewModelConfig.attributes.<Items>Sorting.value[].columnName` in the older shape, and `designSettings.sorting[]` as `{direction, columnCode}` in the newer one. The browser drops a newer-shape sort whose code has no row attribute (`zw`), so a stale sort there never shows "Column not found", and clio doesn't read it.
- The saved columns replace the list's columns for that owner. For each saved column with `modelMetadata`, the browser builds the row attribute from that path (`_applyDataGridColumns`). That's how a column a user added from the object works. A cell shows "Column not found" (`DataTable.NotFoundColumn`) only when the row has no attribute named after the column's code.

**What clio does** — update-page and sync-pages read the page's rows before the save (sync-pages: before the batch, off the per-tenant lock). Only when somebody saved settings do they read the page before the save and again after it. Then, per owner and list:
- `broken`: a saved column whose code the page no longer declares, and which has no own path, or whose own path no longer starts with a column of the object. In the older shape, a sorted name is broken when it is none of the list's codes, paths or row attributes and the object has no such column. With the object's columns unknown, a column with its own path isn't judged.
- `replaced`: a saved column that was on the list before the save and isn't after it. The owner keeps seeing the old column instead of the new one.
- A column a user added from the object is in neither list: it was never on the list, and the browser builds it. So is an aggregated column a user added, such as "Number of activities". It is saved as `{type: "aggregation", name, path, aggregationConfig}` on a backward reference like `[Activity:UsrTradeRequest].Id`, which is not an object column but which the browser builds.
- When the page before the save can't be read, nothing is reported as replaced, and the note says so.

The reads run in their own site-response capture, so a refused read is never taken for the save's answer. A dry run reads nothing.

**Why it is this way** — in the D&M rehearsal (20 Dec 2026, PB-47) the 0.00 fix replaced `PDS_UsrBestBid` (path `UsrBestBid`) on the request list with a page attribute, `UsrBestBidShown`. The page still declares `PDS_UsrBestBid` as a row attribute, so a layout saved before the fix still shows the old column, not "Column not found" and not the fix. The agent's report said users "may see" "Column not found"; nobody recorded seeing it. A rule that judged only the list's codes would also have named every column a user added. The two lists follow what the browser does instead.

**Watch for**
- The rule is that clio only reads. Ivan chose a report only (option A, 20 Dec 2026). Resetting or migrating someone's saved settings would change other people's data.
- Reading `ObjectData` through DataService depends on the site. The netcore stand returns the JSON. A .NET Framework stand refused it with `NotSupportedException` in August (ENG-95229). There clio asks again without `ObjectData` and names the owners as `unchecked-owners`.
- DataService refuses to insert `ObjectData` as text, so a live test can't seed saved settings that way. The live E2E proves only that the check runs clean on a page nobody saved settings for. The two lists are pinned by unit tests on the shapes read from the stand and the rehearsal's page snapshots.
- The browser rules come from one stand's bundle. If a Creatio release changes how saved columns are applied, the lists can be wrong until this record and the analyzer are updated.
