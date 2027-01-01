---
description: in sync-schemas an already-satisfied create says nothing about its inline seed-rows, because a batch can be cut off between the create and the last row; the repeat finishes the rows it can look up and answers success:false with not-done for the others
applies-to:
  - clio/Command/McpServer/Tools/SchemaSyncTool.cs
  - clio/Command/DataBindingDbCommand.cs
ticket: ENG-93347
date: 2026-12-31
---

**What is true** — the inline `seed-rows` of a create run after the create, one insert per row, and the package
binding is saved after the last one. A clio process that ends in between leaves a schema with some of its rows,
none of them in the package. The next run finds the schema and reports `already-satisfied`. It then runs the
seed with `CreateDataBindingDbOptions.MayBeRepeated`: a row found by its `Id` or `Name` is kept and bound, a
missing one is inserted, and a row with neither key is not written but named in `RowsLeftOut`.

**Why it is this way** — clio used to skip the rows of an `already-satisfied` create, because a row without a key
gets a new `Id` on every run and would be inserted twice. The skip was reported as `success: true` with the rows
only in `resume-plan`. A caller that reads `success` lost them, although almost every lookup row has a `Name` and
could have been finished. Inserting every row again is no answer either: it doubles the rows without a key.

**What breaks if you ignore it** —

- Skipping the rows again, or reporting left-out rows as a success, loses data without an error.
- A `Name` counts as looked up only when the read of the names was not cut at its limit of 10,000 records. Past the
  limit a missing name proves nothing.
- When this very call created the schema and a retry then finds it `already-satisfied`, its table is new. Those
  rows are all written (`SchemaSyncOperationResult.ChangedSchema`); treating them as repeated would leave out rows
  that cannot be there.
- A plan that resumes a repeated seed carries the create, not a `seed-data` operation. `seed-data` does not get
  `MayBeRepeated` and inserts a row without a key again.
- A row that is already there has to go into the plan with its `Id`. Taken out of the plan, it stays in the table
  but may be missing from the package.
