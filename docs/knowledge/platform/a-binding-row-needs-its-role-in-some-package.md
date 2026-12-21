---
description: Creatio refuses to save a data binding (SaveSchema "Data is not bound for connected object SysAdminUnit") while a row names a role that no package of the site carries, so a role created on the site keeps every rights row and workplace grant that names it out of the package until the role itself is bound
applies-to:
  - clio/Command/ObjectRights/UnboundRoleFinder.cs
  - clio/Command/ObjectRights/SetObjectRightsCommand.cs
  - clio/Command/WorkplacePlacementService.cs
  - clio/Command/Administration/RolePackageBinder.cs
ticket: APD-20114
date: 2026-12-17
---

**What is true** — SaveSchema of a DB-first binding fails with `Data is not bound for connected object "SysAdminUnit"
by column "SysAdminUnit"` when a row's lookup points at a `SysAdminUnit` record that no package of the site binds. Any
package will do. The record's live row is already on the site, so the site looks right and only the package is missing
the rows. A repeat of the same write fails the same way until the role's own row is bound. The role's row then needs its
parent in a package too, and it ships only the columns the binding names: without `SysAdminUnitTypeValue` and
`ParentRole` the role arrives wrong.

**Why it is this way** — the platform checks the connected records of a binding when it saves it, and the message is
localized text, so clio cannot parse it. clio reads the `SysAdminUnit` bindings of every package instead
(`UnboundRoleFinder`). A role created on the site with `manage-role` is in no package unless `--package` binds it.

**What breaks if you ignore it** — writing first and binding after leaves the access on the site and out of the app:
in the Accelerator's L0 run 5 (11 Dec 2026) six approved calls failed this way before the agent bound the role by hand.
An organizational role does not travel safely even when bound: an install adds the role before it sets its parent, and
the target can refuse an organizational role without one.
