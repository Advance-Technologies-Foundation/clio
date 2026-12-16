---
description: non-key data-binding columns ship with IsForceUpdate false and an unchanged package version installs no data at all, so a binding that shipped the wrong column set cannot be corrected by reinstalling on an environment that already holds the row
applies-to:
  - clio/Command/DataBindingCommand.cs
  - clio/Command/DataBindingDbCommand.cs
  - clio/Command/DataBindingForceUpdateMarks.cs
  - spec/data-binding/data-binding.md
ticket: ENG-88474
date: 2026-12-10
---

**What is true** — `clio/help/en/read-data-binding-db.txt` already states the projection rule: a
binding ships only the columns it was created with and install supplies no default for the rest.
For local creation, that includes columns requested only through localizations; this does not invent
a base-row value or change the installer rules below. What
it does not say is that the mistake is one-way by default. A non-key column of a binding clio creates is written
with `"IsForceUpdate": false` unless it is named in `--force-update-columns` (`create-data-binding` and
`create-data-binding-db`, ENG-109311) or `bind-printable` marks it; a re-save keeps the marks a binding already
stores, see [`savebinding-replaces-the-stored-column-marks-and-install-type.md`](savebinding-replaces-the-stored-column-marks-and-install-type.md).
An existing row on the target takes only the force-update columns, and installing a binding whose `ModifiedOnUtc`
has not changed applies no data at all. Correcting the binding and reinstalling therefore changes nothing on an
environment that already received the broken row, unless the corrected columns are force-updated and the binding is
saved again, which moves `ModifiedOnUtc`.

**Why it is this way** — `IsForceUpdate: false` is the platform's "do not overwrite what the customer
edited" contract, and the installer skips data for an unchanged package version as an optimisation.
Both are correct for their purpose and neither knows that the previous install shipped an incomplete
projection.

**What breaks if you ignore it** — a wrong column set is discovered only on the second environment,
where the row arrives with empty values (an empty `SysApplicationClientType` / `Type` / `LoaderId`
makes a transferred workplace fail to render), and every attempt to repair it by fixing the binding
and reinstalling reports success while applying nothing. Prove a binding fix on a freshly provisioned
target where the row does not exist yet. On an environment that already has it, the routes are a force-update mark
on the corrected columns plus a newer `ModifiedOnUtc`, or a live write. The mark also overwrites any edit made to
that column on the target.
