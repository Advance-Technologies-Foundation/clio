---
description: SaveAdministratedObject does not write "Use operation permissions" to a package layer - that is the entity schema's D15 property, written by the schema designer; 10.2.545 keeps the running value in a user-level property that outranks the layers, an earlier version changed it only in memory
applies-to:
  - clio/Command/ObjectRights/OperationPermissionsSwitchStore.cs
  - clio/Command/ObjectRights/SetObjectRightsCommand.cs
  - clio/Command/EntitySchemaDesigner/EntitySchemaPublisher.cs
ticket: QA-045
date: 2026-12-22
---

**What is true** — The "Use operation permissions" switch is an extra property of the entity schema
(`EntitySchema.AdministratedByOperations`, meta property D15, `ForeignPackageEditMode.Edit`). In 10.0.0.621 its setter
only adds the schema to, or removes it from, the running application's in-memory lists
(`DBSecurityEngine.SetEntitySchemaAdministratedByOperations`; skipped entirely when `UseRightCachesManagementFix` is
on). The lists are rebuilt from the stored property when the schema manager reloads the item
(`EntitySchemaManager.InitializeEntitySchemaRights`, after a publish). The entity schema designer's `SaveSchema` copies
`administratedByOperations` onto the schema (`EntitySchemaDesigner.ApplyChanges` in Terrasoft.Nui.ServiceModel) and
stores it.

10.2.545 keeps the running value as well. `SaveAdministratedObject` writes the three switches to a user-level copy of
the object (`SysUserLevelSchema`, `SysUserLevelSchemaProperty`), and the access checks take that value before the
package layers. On a local 10.2.545 site on 2026-12-22 the column switch, turned on that way, read ON after a publish of
the object and after an application restart, while the package layer still held False. The operation switch follows the
same path in the decompiled code; it was not tried. Sites with this storage off (the platform features
`UseUserLevelEntitySchemaInAdministration` and `UseUserLevelSchema`) and older versions were not checked for it.

**Why it is this way** — Read from the decompiled CreatioSDK 10.0.0.621 (Terrasoft.Core, Terrasoft.Nui.ServiceModel).
On a test site on 2026-12-11, `SaveAdministratedObject` with `administratedByOperations: true` answered success; the
SysSchema row of the object was not modified, the package layer (`get-entity-schema-properties --package`) read
false, the merged runtime view read true, and `get-object-rights` read OFF for over 40 minutes. The Freedom designer's
Object permissions page sends the same single `SaveAdministratedObject` request, so it does not store the switch
either.

**What breaks if you ignore it** — A tool that sets the switch through `SaveAdministratedObject` alone reports a
restriction that the package layer does not hold: it never travels with a package, and without the user-level storage it
is lost on the next reload. set-object-rights stores the switch with the designer save on the schema layer of the
package the rows are bound to, publishes, and fails unless `get-object-rights` reads it back.
