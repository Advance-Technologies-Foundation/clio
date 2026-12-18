# bind-printable

Bind **MS Word** printables, their table parts and their templates into a package, so that the
printables install complete on every environment that has the package's dependencies.

```sh
clio bind-printable -e dev --package UsrSales --printable-id 4f41bcc2-7ed0-45e8-a1fd-474918966d15
clio bind-printable -e dev --package UsrSales --entity-name Contact
```

| Argument | Required | Meaning |
|---|---|---|
| `--package` | Yes | Target package. It must be editable: its `Maintainer` equals the `Maintainer` system setting exactly (no trimming, case-sensitive) and its `InstallType` is 0. |
| `--printable-id` | One of the two | Comma-separated printable ids: the `templateId` that [`list-printables`](list-printables.md) prints. |
| `--entity-name` | One of the two | Every MS Word printable of this entity, matched on `SysEntitySchema` or on the module's entity. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

`--printable-id` and `--entity-name` are mutually exclusive.

## What it saves

One pair of bindings per entity. `<Entity>` is the printable's `SysEntitySchema`, else its module's
entity; a printable with neither is refused.

| Binding | Key | Columns | Updated on install |
|---|---|---|---|
| `SysModuleReport_<Entity>` (saved first) | `Id` | Caption, Type, SysEntitySchema, SysModule, ShowInCard, ShowInSection, ConvertInPDF, TypeColumnValue, MacrosList, MacrosSettings, File, FileName | all but `Id` and `Caption` |
| `SysModuleReportTable_<Entity>` (saved second) | `Id` | SysModuleReport, Name, Caption, ObjectId, ReferenceColumn, ReferenceColumnCaption, ObjectColumnPath, ObjectColumnCaption, IsEmptyTableHide, MacrosList, MacrosSettings, Filter, FilterSettings | all but `Id` |

Both bindings use install type 0. `CreatedBy` and `ModifiedBy` are never bound: a contact lookup
fails the platform's reference check on install. `Caption` of the report is not updated on install,
so a caption edited on a target is kept there. When no selected printable has a table part and the
package has no table-part binding of the entity, only the report binding is saved.

## Membership

- **A re-run adds.** The selected ids are added to the ids the binding already holds; none is dropped.
- **Carried printables.** Saving a report binding re-snapshots every printable it holds, not only the
  selected ones, and an install updates all of them. The MS Word printables the binding already held
  pass the same template checks (non-empty, .docx) before the first save, and the receipt lists them
  under `carried-printables` with the SHA-256 of the template the binding now stores. A held printable
  of another type is re-saved as it is, with a warning.
- **Reuse.** A binding of the target package that already holds a selected printable of the entity
  (or a selected table part) is used instead of the default name, separately for each schema. When
  the selected rows of one entity sit in two bindings of one schema, the call is refused and names
  both. When the printables of several entities sit in one binding, every save of that binding sends
  the ids of all of them, so no entity's save drops another's.
- **Reset.** A reused binding is set to install type 0, key `Id` and the marks above; the marks of its
  other columns are kept. Each change is a warning.
- **Gone rows.** Stored ids whose live record no longer exists are named in a warning.
- **Concurrency.** Concurrent runs on one package are last-writer-wins.

## Collisions

| The row is already bound in | Result |
|---|---|
| Another editable package | Refused; the message names that package. clio never moves a row between packages. |
| Non-editable packages only (product or third-party) | `--entity-name` skips the printable with a warning. Named by `--printable-id`, it is bound when the target depends, transitively, on each of those packages; otherwise the call is refused and names the dependencies to add. The environment's "already bound" save warning is passed on. |
| Another binding of the target package | That binding is reused. |

## Checks before the first save

Every check runs before any save, in this order:

1. the target package exists and is editable (when the `Maintainer` system setting cannot be read,
   the refusal says so; the usual cause is a user without system administrator rights);
2. collisions, as above;
3. the column check: every schema and column the printable references must be available in the
   target package or a package it depends on. This covers the printable's entity and its module's
   entity, the field lists (`MacrosSettings` with their `subFilters`, or `MacrosList` when
   `MacrosSettings` is empty), the table parts' `ObjectId`, `ReferenceColumn`, `ObjectColumnPath`
   and `FilterSettings`, and every column a save sends, including the columns a reused binding
   already stores. A reference outside the dependencies is an error that
   names the column and the package that defines it. A column is defined by the schema layers that
   add it; a column that only a package outside the dependencies adds is outside, whatever other
   packages replace the schema;
4. each printable's module (`SysModule` row) is bound in the target or a package it depends on;
5. every template is non-empty and is a .docx document;
6. the target's package dependencies are read as the baseline.

The column check warns, and still binds, for: a UId that does not resolve on the environment, a
`ReferenceColumn` stored as a caption, a binary `Filter` with an empty `FilterSettings`, a malformed
`metaPath`, and a filter lookup value that no package in the target's dependencies binds. Generate the
report on a target to check whether a warned field matters.

## Saves and failures

The report binding is saved, then the table-part binding; each save is read back to check that every
column was stored. Then the snapshot of the report binding is read: every selected printable must be
in it with its template file, and each template's SHA-256 must equal the live template downloaded
during the checks. The table-part snapshot must hold every table part.

- A binding **created** by this call is deleted when a later step fails, the save's own read-back
  included, but only while the package still registers it under the UId its save returned. A binding
  replaced since is named and kept.
- When the save that creates a binding fails and the binding exists afterwards, the save may have
  been committed before its answer was lost: the message names the binding and `delete-data-binding-db`,
  and the binding is kept.
- A binding that **existed** before is kept, because a save re-snapshots it and cannot be undone. The
  message names it and says *do not export the package before a successful re-run*.
- When the delete fails too, the message names both failures and `delete-data-binding-db`.
- The command cannot be cancelled once it runs (see Limits).
- The environment adds package dependencies before it validates a save, so the target's dependencies
  are read before and after the saves and every result and failure lists the difference.

## Messages

| Situation | Message starts with |
|---|---|
| Both or neither of `--printable-id` and `--entity-name` | `Pass printable ids or an entity name` |
| Package not found | `Package '<name>' was not found on the environment.` |
| Package not editable | `Package '<name>' is not editable: <reason>.` |
| Unknown id, another type, or no entity | `Printable(s) refused - not found: ... ; not MS Word printables: ... ; with neither an entity nor a module entity: ...` |
| No MS Word printable of the entity | `No MS Word printable of entity '<entity>' was found.` |
| Every printable of the entity skipped | `Every MS Word printable of entity '<entity>' is bound only in non-editable packages` |
| Row in another editable package | `Printable '<caption>' (<id>) is already bound in package '<package>', which is editable` |
| Row only in non-editable packages, no dependency | `... is bound only in non-editable package(s) '<package>', which '<target>' does not depend on` |
| Same-name binding of another schema | `Package '<target>' already has a binding '<name>' of schema '<schema>'.` |
| Rows split across two bindings | `The selected rows of entity '<entity>' are split across bindings` |
| Reference outside the dependencies | `The printable(s) reference schemas or columns that package '<target>' cannot reach through its dependencies:` |
| Module row not bound | `The module of printable(s) ... is not bound in package '<target>' or in a package it depends on` |
| Empty template | `Printable(s) ... have no template. Upload one with upload-printable-template` |
| Template that is not a .docx | `The template of printable(s) ... starts with "<prefix>" is not a .docx document.` |
| The environment refuses the dependencies a save needs | `The environment refused to add the package dependencies binding '<name>' needs:` |
| A save or a check after a save fails | `Binding '<name>' of package '<target>' failed at <step>: <cause>.` |
| Maintainer system setting cannot be read | `The Maintainer system setting could not be read, so whether package '<target>' is editable cannot be checked:` |
| A printable the binding already holds has no template, or not a .docx one | `Binding(s) '<name>' also hold printables this call did not select.` |
| The template of a printable the binding already holds cannot be read | `The template of printable '<caption>' (<id>), which binding '<name>' already holds and this call would save again, could not be read:` |
| Template changed between the check and the save | `... the template of printable '<caption>' (<id>) changed during the run; run again.` |

A refusal before any save ends with `Nothing was changed.`, and so does a failed read before the first save (`The printables could not be read: ...`). A failure after a save names the bindings
that were deleted (`created by this call were deleted`), the ones already gone from the package
(`were no longer in the package, so nothing was deleted`), the bindings that were kept (`existed before
and were saved, so they were kept`), the entities that were saved completely, and the dependency
change (`The environment changed the dependencies of '<target>': added ...` or `No package dependency
changed.`).

## Removing printables

There is no unbind mode. To drop printables from the package:

1. run [`delete-data-binding-db`](delete-data-binding-db.md) on `SysModuleReport_<Entity>` and on
   `SysModuleReportTable_<Entity>`. It removes the bindings only, never a live record;
2. run `bind-printable` with the ids to keep.

An install never deletes rows on a target, so removal only stops future delivery.
[`remove-data-binding-row-db`](remove-data-binding-row-db.md) is not a removal route: it deletes the
live printable and leaves its table parts bound.

## Workspace flow

The bindings are written to the database only. In file system development mode the existing warning
says so. `create-data-binding --from-environment` brings them into a workspace package, `File`
included.

## Limits

- Each template is downloaded once during the checks, within 100 s and up to 50 MB.
- Measured on a .NET Framework environment: one printable with one table part took 24-73 s (Contract,
  first run the slowest) and 26 s (Invoice). The column check costs one schema designer read per
  schema layer it has to look at, and only schemas with a layer outside the target's dependencies
  are looked at. A refusal before any save took about 2 s.
- The binding snapshot holds every bound template base64-encoded, and the post-check reads it whole,
  so its read grows with the templates the binding holds.
- The MCP tool runs inside the MCP server process, and clio sets it no time limit: 70 printables in one
  call took 2 min 39 s. A client that only stops waiting does not stop the call. A client that restarts
  the MCP server ends it with the process, possibly between the report save and the table save, and a
  binding the call created is then not deleted: Claude Code desktop gives up on a call after 60 s and
  restarts the server on its next call. After a call the client gave up on, read the bindings with
  `read-data-binding-db`, or run the command again (a re-run adds and never drops), before exporting
  the package.
- A re-run for one printable re-reads the template of every printable the binding already holds.
- The collision check reads the rows of every `SysModuleReport` and `SysModuleReportTable` binding of
  the environment, templates included, and the module and lookup checks read the snapshots of the
  dependencies' bindings of `SysModule` and of each filter's lookup schema.

## Output

The CLI prints a JSON receipt: `package`, `bindings` (per entity: `entity`, `report-binding`,
`table-binding`, `printables` with `id`, `caption`, `table-part-count` and `template-sha256`,
`carried-printables` with `id`, `caption` and `template-sha256`, `bound-printable-count`,
`report-modified-on-utc`, `table-modified-on-utc`), `dependencies-added`,
`dependencies-removed` and `warnings`. `template-sha256` is the SHA-256 (lowercase hex) of the template the
binding stores, which the post-check compared with the printable's live template. The two times are UTC. The warnings include the environment's own save warnings when the MCP tool runs it.

## MCP

The `bind-printable` tool is long-tail (`Destructive=true`, idempotent): read its contract with
`get-tool-contract` and dispatch it through `clio-run` with `environment-name`, `package-name` and
`printable-id` (an array of strings) or `entity-name`. It returns `exit-code`,
`execution-log-messages` and, on success, `result` with the receipt above.

- [Clio Command Reference](../../Commands.md#bind-printable)
