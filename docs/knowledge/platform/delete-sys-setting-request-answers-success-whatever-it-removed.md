---
description: DeleteSysSettingRequest answers success:true for any id, deleted or not; only rowsAffected and a read-back say what was removed
applies-to:
  - clio/Common/SysSettingsManager.Deletion.cs
  - clio/Command/SysSettingDeletion.cs
ticket: ENG-108501
date: 2026-12-14
---

**What is true** — `DataService/json/SyncReply/DeleteSysSettingRequest {"primaryColumnValues":[id]}`
(`BaseSysSettingsService.InternalPost(DeleteSysSettingRequest)`) answers `success: true` every time it runs. Per id
it fetches the `SysSettings` row and calls `SysSettings.Delete`, which deletes the row, then removes the value rows,
the rights rows and the cache entry; `rowsAffected` counts the ids for which all of that returned true. An unknown id
gives `rowsAffected: 0`; so does a setting whose row was deleted while a later step (values, rights, cache) failed.
Constructing the entity checks `CanManageSysSettings` and throws, which the endpoint returns as an error status, not
`success: false`.

**Why it is this way** — it is the request the System settings section sends when the user deletes a setting, and it
uses the generic DataService envelope, which reports that the request ran rather than what it changed.

**What breaks if you ignore it** — trusting `success` reports a delete that removed nothing, and trusting
`rowsAffected: 0` reports a failure for a setting that is in fact gone but left a stale cache entry. clio therefore
reads the setting and its value rows back after the call: everything gone with 0 rows is `metadata-cache-stale`
(clear the sys-settings cache, then restart), and the call is sent once, never retried, because a retry after a
lost answer cannot tell "deleted" from "never existed".
