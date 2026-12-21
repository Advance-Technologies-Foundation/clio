---
description: Creatio saves a SysAdminUnitInWorkplace row into a package binding only when its SysAdminUnit is bound in that package or a package it depends on; place-section-in-workplace checks this before writing
applies-to:
  - clio/Command/WorkplacePlacementService.cs
  - clio/Command/WorkplaceRepository.cs
ticket: ENG-110358
date: 2026-12-18
---

**What is true** — Saving a `SysAdminUnitInWorkplace` (role grant) row into a package data binding fails
with `Data is not bound for connected object "SysAdminUnit" by column "SysAdminUnit"` when the grant's
`SysAdminUnit` row is not bound in the target package or in a package it depends on. A live-only role (no
package binds it) can never ship as a grant; an organizational role shipped by a product package (for example
`SalesEnterprise`) binds only once that package is a dependency. Reported on Creatio 10.3 (clio#2095,
SR-01576871). `System administrators` binds because `CrtBase` ships it. That a transitive dependency is
enough is assumed from how package hierarchy works, not measured; it is checked by the ticket's manual test.

**Why it is this way** — The live grant row is written before its binding is saved, so the platform's check
fires only after the first writes. `place-section-in-workplace` therefore reads, before any write, which
packages bind the roles (`FindBindingsShippingRows("SysAdminUnit", …)`, one query for every role) and the package
dependencies (`FindPackageDependencies`, one query), and refuses a role outside the target package's reach. When either read
fails it goes on with a warning instead of refusing.

**What breaks if you ignore it** — Removing the pre-write check brings back the half-written state: the
workplace and the live grant exist, `SysAdminUnitInWorkplace_<Workplace>` is created empty, the section is not
placed, and the call returns `writes-started=true`. Making the check refuse on a failed read would block every
placement with roles on a site whose binding or dependency read hiccups.

**Related** — [a-binding-row-needs-its-role-in-some-package](../platform/a-binding-row-needs-its-role-in-some-package.md)
is the narrower rule behind `RefuseUnboundRoles`, which runs first in `Place()` and refuses a role in no package with
its own next step. This check then refuses a role bound only in packages outside the reach; it refuses a role in no
package only when that first check could not be read.
