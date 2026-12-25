---
description: a new replacing layer gets AdministratedByOperations / Columns / Records from the merged metadata of its package's dependencies, and the rights service can list another package layer's values, so a save that sends either back can turn object permissions on or off; read the running value with RuntimeEntitySchemaRequest
applies-to:
  - clio/Command/EntitySchemaDesigner/ReplacingLayerPermissionSwitches.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaCreator.cs
  - clio/Common/EntitySchema/RuntimeEntitySchemaReader.cs
  - clio/Command/ObjectRights/SetColumnRightsCommand.cs
  - clio/Command/ObjectRights/SetObjectRightsCommand.cs
  - clio/Command/ObjectRights/SetDefaultRecordRightsCommand.cs
  - clio/Command/ObjectRights/ObjectRightsCommandInput.cs
ticket: APD-21535
date: 2026-12-22
---

**What is true** — read from the decompiled Creatio core 10.2.545 and compared with a Sales Enterprise site:

- "Use operation / column / record permissions" (metadata D15 to D17) are extra properties of the schema. Every layer has
  its own `SysSchemaProperty` rows with the full values, and the running site applies the topmost layer's rows, unless
  the object has a user-level copy (next point).
  `useLiveEditing` works differently: a layer holds it only as a difference from its dependencies
  (`docs/knowledge/Command/live-data-update-effective-value-is-full-hierarchy.md`).
- On 10.2.545 `SaveAdministratedObject` does not write the package layers. It stores the three switches in a user-level
  copy of the object (`SysUserLevelSchema`, `SysUserLevelSchemaProperty`), and those values outrank every layer. Seen on
  a local 10.2.545 site: after `set-column-rights --enable-column-permissions` the object's only layer still held
  `AdministratedByColumns=False`, the user-level copy held `True`, and the object ran with column permissions ON. The
  switch and the column rows were the same after a publish of the object and after an application restart. In the
  decompiled code this needs the platform features `UseUserLevelEntitySchemaInAdministration` and `UseUserLevelSchema`.
  Sites with this storage off and older versions were not checked.
- When a package first extends an object, the designer creates a replacing layer and `EntitySchema.AssignParentSchema`
  fills its switches from the metadata merged over the layers that package depends on. Stock layers disagree with each
  other: `Account` has operation permissions OFF in its base layer and ON in its topmost one, and `Activity` has both
  values several times. A new layer therefore gets ON or OFF depending on the package's dependencies.
- `RuntimeEntitySchemaRequest` answers from the lists the access checks use. `RightManagementService` reads
  `VwWorkspaceObjects`, which picks the top layer by its own ordering: on that site it answered OFF for `DayOff` while
  the object was running with operation permissions ON. There the package with the base layer has a higher
  `HierarchyLevel` than the package that extends the object, and the view took the base layer. It was the only one of
  1717 objects whose stored switches differed that way. The running value can also differ from every layer,
  because `SaveAdministratedObject` changed it
  (`the-operation-permissions-switch-is-stored-in-the-entity-schema.md`); a new layer then stores it.
- `UseDenyRecordRights` is not in the `RuntimeEntitySchemaRequest` answer, so clio still saves the designer's value for it.

**Why it is this way** — the designer composes a schema within the package's own dependencies and does not look at the
running object. The Freedom UI designer uses the same call, so it is expected to do the same (not tested).

**What breaks if you ignore it** — sending the designer's values back stores them in a new layer that can become the
topmost one. After the publish the whole object has operation permissions switched on, so users without a rights row
lose access, or switched off, so everyone gains it. The save reports success and nobody asked for the change. A layer
the package already holds is different: its values are its own and must be sent back unchanged.

`SaveAdministratedObject` has the same trap: it carries all three switches and can apply each one it is sent, so a save
that sends the rights service's answer back can switch a permission layer nobody named. `set-object-rights`,
`set-default-record-rights` and `set-column-rights` plan on the running switches, send the running value of every
switch they do not change and compare running values after the save, because a comparison of two rights-service reads
cannot see the change. A plan on the listed switches would report rows as restricting access while the object runs with
that layer off.
