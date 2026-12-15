---
description: InsertSysSettingRequest writes an All employees SysSettingsValue row even without a value, so a later value write rewrites that row and never adds one
applies-to:
  - clio/Common/ISysSettingsManager.cs
  - clio/Command/SysSettingDeletionPreflight.cs
  - clio.mcp.e2e/SysSettingDeleteToolE2ETests.cs
ticket: ENG-108501
date: 2026-12-14
---

**What is true** — a setting created through `DataService/json/SyncReply/InsertSysSettingRequest` (clio's
`create-sys-setting`, also without `value`) always has one `SysSettingsValue` row for All employees: the entity's
`SysSettings.InsertToDB` calls `ISysSettingsEngine.SetDefaultSettingsValue(Code, _defValue)` after every insert,
with an empty value when none was given. A later `update-sys-setting` writes into that same row; its Id does not
change. Measured on Zoneless 10.3 (.NET Framework): the delete preview of a setting created without a value reports
`all-employees: true`.

**Why it is this way** — the platform keeps the default value of a setting in `SysSettingsValue` for the All employees
unit rather than in `SysSettings`; the insert creates the place for it at once, whatever the request carried.

**What breaks if you ignore it** — the delete plan checksum covers the value-row Ids, not the values. A test or a
manual case that expects "create without a value, then set a value" to change the plan gets the same checksum, and
the confirmed delete with the old checksum goes through instead of answering `plan-changed`. Changing the set of value
rows needs a user or role value, or the setting deleted and created again under the same code (a new Id and row), as
`DeleteSysSetting_Should_Refuse_Changed_Plan` does.
