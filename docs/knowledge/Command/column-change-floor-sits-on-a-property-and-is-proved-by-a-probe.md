---
description: modify-dynamic-case's column change carries its own [RequiresPackage] on the IsColumnChange flag, and its number is not evidence - the archive probe is
applies-to:
  - clio/Command/ModifyDynamicCaseCommand.cs
  - clio/Command/DynamicCaseChangeModels.cs
  - clio.tests/Common/BundledProcessBuilderPackageTests.cs
  - clio.tests/Command/ProcessDesignerRequiresPackageAttributeTests.cs
ticket: ENG-106401
date: 2026-12-03
---

**What is true** — the column change of `modify-dynamic-case` (the object mode of `ModifyCase`) has a floor of its
own, `DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion`, declared as a PROPERTY-level
`[RequiresPackage]` on the computed flag `ModifyDynamicCaseOptions.IsColumnChange`. `RequiredPackageChecker` reads
the flag off the options instance, so the floor fires only for a stage or filter column change; a change of a case
keeps the shared case-change floor. It is the first property-level literal against CrtProcessBuilder; the
mechanism itself is not new - `ManageAccessOptions`, `ManageLicenseOptions` and `ManageRoleOptions` already carry
property-level cliogate literals on computed flags.

**Why it is this way** — an older package refuses the four object-mode keys as `unknown-keys`. That refusal names
neither CrtProcessBuilder nor `install-process-builder`, so without the gate the agent reads a package that is
behind as a wrong request. Convergence usually refuses such an environment first; the literal is the fail-closed
backstop for the path on which convergence only warns (an unreadable or suffixed bundled version). A class-level floor would lock every case change behind the column change's archive.

**What breaks if you ignore it** — the version number alone proves nothing here: ENG-106719 cut 1.6.6.245-1.6.6.249
on a branch without the object mode, so a floor of 249 was satisfied by an archive that cannot do the column change,
and convergence saw equal versions and offered no update. 1.6.6.250-1.6.6.252 carry the object mode but leave an `Enabled` user property behind on an undo and refuse an
object with a page-created section row as `settings-conflict`; 1.6.6.253-1.6.6.255 work, but lack the caption names,
the plan before a read-only refusal and the dependency warning that the guidance tells the agent to use, and 1.6.6.256
has them with a dependency check of the object alone and no dotted captions, so the floor
is 1.6.6.257 - the cut the guidance is written against, not merely the first one with the types. `BundledArchive_ShouldCarryTheColumnChange_WhenItMeetsItsFloor`
reads the archive's bytes for the object mode's wire keys on `ModifyCaseRequest` / `ModifyCaseResponse` and its
named types (this branch's own burned 1.6.6.249 carried the types under other keys); keep it when the floor moves, and move the floor
only to a cut that contains the work.
