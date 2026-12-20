---
description: Freedom UI keeps each owner's saved list settings in SysProfileData under Schema__<PageSchemaName>, as a diff naming list columns by code and path; a column change leaves those rows pointing at a column the list no longer has, and the user sees "Column not found" until "Restore default settings". update-page and sync-pages name the affected owners after a save and change nothing.
applies-to:
  - clio/Command/SavedListSettings.cs
  - clio/Command/McpServer/Tools/SavedListSettingsProbe.cs
  - clio/Command/McpServer/Tools/PageUpdateTool.cs
  - clio/Command/McpServer/Tools/PageSyncTool.cs
ticket: APD-21135
date: 2026-12-20
---

**What is true** — checked on a local netcore Creatio on 20 Dec 2026:
- A Freedom UI page's saved settings are `SysProfileData` rows with `Key = Schema__<PageSchemaName>`. Lookup pages use `Schema__<Template>__<Entity>`.
- `SysUser` names each row's owner. "All employees" and "All external users" (unit type 0) hold an administrator's defaults; a user's own row has type 4.
- One owner can hold more than one row for a page.
- `ObjectData` is a page diff. A list's columns are `viewConfigDiff[name=<list>].values.columns[]` with `code` and `path`, or `values._designOptions.designSettings.columns[]` with `viewMetadata.code` and `modelMetadata.path`. Sorting is `viewModelConfig.attributes.<Items>Sorting.value[].columnName` or `designSettings.sorting`.

**What clio does** — after update-page or sync-pages saves a page, clio selects that page's rows. Only when there are rows does it read the page back (get-page) and the listed object's columns. A saved reference is stale when its code is not a column of the list and its path is neither a list column nor a column of the object.

A column a user added from the object has a path on the object, so it stays valid: the browser rebuilds it from that path. When the object's columns can't be read, only pathless references are judged. The answer's `saved-list-settings` names each affected owner once per list. It is absent when nobody is affected.

**Watch for**
- The rule is that clio only reads. Ivan chose a report only (option A, 20 Dec 2026). Resetting or migrating someone's saved settings would change other people's data.
- Reading `ObjectData` through DataService depends on the site. The netcore stand returns the JSON. A .NET Framework stand refused it with `NotSupportedException` in August (ENG-95229). There clio asks again without `ObjectData` and names the owners as `unchecked-owners`.
- DataService also refuses to insert `ObjectData` as text, so a live test cannot seed saved settings that way. The live E2E proves only that the check runs clean on a page nobody saved settings for. The stale cases are pinned by unit tests on the shapes read from the stand.
