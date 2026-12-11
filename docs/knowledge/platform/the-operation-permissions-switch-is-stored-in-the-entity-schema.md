---
description: SaveAdministratedObject turns "Use operation permissions" on only in the running application; the stored switch is the entity schema's D15 property, written by the schema designer.
applies-to:
  - clio/Command/ObjectRights/OperationPermissionsSwitchStore.cs
  - clio/Command/ObjectRights/SetObjectRightsCommand.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
ticket: QA-045
date: 2026-12-11
---

**What is true** — The "Use operation permissions" switch is an extra property of the entity schema
(`EntitySchema.AdministratedByOperations`, meta property D15, `ForeignPackageEditMode.Edit`). Its setter only adds the
schema to, or removes it from, the running application's in-memory lists
(`DBSecurityEngine.SetEntitySchemaAdministratedByOperations`; skipped entirely when `UseRightCachesManagementFix` is
on). The lists are rebuilt from the stored property when the schema manager reloads the item
(`EntitySchemaManager.InitializeEntitySchemaRights`, after a publish). The entity schema designer's `SaveSchema` copies
`administratedByOperations` onto the schema (`EntitySchemaDesigner.ApplyChanges` in Terrasoft.Nui.ServiceModel) and
stores it.

**Why it is this way** — Read from the decompiled CreatioSDK 10.0.0.621 (Terrasoft.Core, Terrasoft.Nui.ServiceModel).
On malafieiev-demo on 2026-12-11, `SaveAdministratedObject` with `administratedByOperations: true` answered success; the
SysSchema row of the object was not modified, the package layer (`get-entity-schema-properties --package`) read
false, the merged runtime view read true, and `get-object-rights` read OFF for over 40 minutes. The Freedom designer's
Object permissions page sends the same single `SaveAdministratedObject` request, so it does not store the switch
either.

**What breaks if you ignore it** — A tool that sets the switch through `SaveAdministratedObject` alone reports a
restriction that the stored schema does not hold: it is lost on the next reload and never travels with a package.
set-object-rights stores the switch with the designer save on the schema layer of the package the rows are bound to,
publishes, and fails unless `get-object-rights` reads it back.
