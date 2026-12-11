---
description: DataService UpdateSysSettingRequest writes every definition column from the body (an omitted one is reset) and answers success:true with rowsAffected 0 when nothing was saved
applies-to:
  - clio/Common/SysSettingsManager.Definition.cs
  - clio/Command/SysSettingsCommand.Definition.cs
ticket: ENG-108502
date: 2026-12-11
---

**What is true** — `DataService/json/SyncReply/UpdateSysSettingRequest` writes the whole definition of the
setting found by `id` from the request body: `name`, `code`, `description`, `valueTypeName`,
`referenceSchemaUId`, `isPersonal`, `isCacheable`, `isSSPAvailable`. A field left out of the body is not "kept":
it is written as its default, so a missing `referenceSchemaUId` unbinds a Lookup setting from its schema and a
missing `isSSPAvailable` turns the portal flag off. The answer is `success: true` whether or not a row was
saved; only `rowsAffected` tells them apart (1 saved; 0 for an unknown `id` or a save the platform cancelled).
The value rows (`SysSettingsValue`) are not touched. There is no version or modified-on check: the handler
(`BaseSysSettingsService.InternalPost(UpdateSysSettingRequest)`) loads the row, overwrites the eight columns and
saves, so a body built from an older read silently undoes a change made since. `name` and `description` are written in the connected
user's profile culture only.

**Why it is this way** — the request is the one the system settings card sends when it saves, and the card
always posts every field it shows. It is a full-record save, not a patch, and its response is the generic
DataService envelope, which reports that the request ran rather than what it changed.

**What breaks if you ignore it** — a "change only the name" call that sends only `id` and `name` silently
resets the code-adjacent definition (type, Lookup target, caching, personal and portal flags) while the
response says success, and a call against a deleted setting reports success with nothing saved. That is why
`update-sys-setting-definition` reads the stored definition first, sends every field back merged, checks
`rowsAffected`, reads the definition once more just before the write (refusing when it changed), and reads it
again before it answers `updated`.
