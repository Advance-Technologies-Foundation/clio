---
description: with remove-from-my-applications, place-section-in-workplace drops the package's bindings to My applications and its role grants once the package places nothing there; the rows stay
applies-to:
  - clio/Command/WorkplacePlacementService.cs
  - clio/Command/WorkplaceRepository.cs
  - clio/Command/PackageDataBindingWriter.cs
ticket: APD-20804
date: 2026-12-16
---

**What is true** — App creation can leave in the app's package a `SysWorkplace` binding for the shared
`My applications` workplace (`SysWorkplace_MyApps`; the server's section insert puts it there, see
`spec/prd/spec-create-app-section-target-package.md`) and a `SysAdminUnitInWorkplace` binding for a role grant
on it. clio's `create-app` writes neither: it calls `AppInstallerService.svc/CreateApp`, and clio writes
`SysAdminUnitInWorkplace` only for grants on the target workplace of `place-section-in-workplace`. A move with `remove-from-my-applications` re-parents the
`SysModuleInWorkplace` row, but before APD-20804 it left both bindings in the package. Since then, once no
`SysModuleInWorkplace` row the package ships points at `My applications`, the move deletes those two bindings
from the package with `DeleteBinding`. The workplace, the grant and every other row stay on the environment.
The bindings are found by their content (the workplace `Id`, the grant's `SysWorkplace`), not by name.

**Why it is this way** — A binding ships its rows to every environment that installs the package. Leaving
them meant an app moved to, say, a Sales workplace still installed the shared `My applications` workplace and
its administrator grant elsewhere. Removing only the binding is the narrowest change that stops that:
`RemoveRow` would also delete the live record, which would hide `My applications` from every other app.

**What breaks if you ignore it** — A binding is kept and named in `source-bindings` with its reason in
three cases: the package still places a section in `My applications`; a placement's workplace cannot be read
from its binding; the binding also ships rows that are not `My applications` or a grant on it. Dropping any of
these would remove rows the package still needs from it. A drop also needs a complete, confirmed read, and every
gap keeps both bindings with the reason named:
- a binding list with a nameless row, or one that fills the select's row limit (`ListBindingNames`; the
  write path's `FindBindingNames` still skips nameless rows);
- a binding that cannot be read;
- a row whose workplace cannot be read;
- package placements that do not show the row this call just placed in the target (the positive proof).

The shared reader fails closed too. A `GetBoundSchemaData` answer whose `items` is not a list of row objects, and
a confirmed select without `rows`, throw instead of reading as "no rows". The confirmed empty shapes stay empty:
no `items` beside a `success` flag, `[]`, `"[]"`, and blank text beside a `success` flag;
blank text without one is refused. No server document defines these shapes: they are what clio's tests pin
(ENG-105290, then 8570048a4). Without the flag nothing is looked at. The drop runs
after the placement's read-back, so a placement that did not land never costs the package its bindings, and a
failed drop is reported in `written` like any other write; a re-run finishes it.
