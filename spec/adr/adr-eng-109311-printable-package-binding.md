# ADR: Package data binding of an MS Word printable (ENG-109311)

**Status**: Accepted. The task owner decided the following on 2026-12-09:
- Q1-Q5, after the source study and the stand spikes (Q6);
- Q7 and Q8;
- Q9-Q17, after the BMAD review;
- Q18 and Q19, after the second review round
  ([review-eng-109311-printable-package-binding-2026-12-09.md](../reviews/review-eng-109311-printable-package-binding-2026-12-09.md)).

The non-editable branch of D6 rests on a premise that story 4 measured on 2026-12-09. The user's values win on a plain
install and on a product re-install; the parallel installer mode is unmeasured.

**Date**: 2026-12-09

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts,
template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md)

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

Sources outside the public repositories are cited by type name, not by path:
- the core platform;
- the configuration packages WordReporting (the printable designer service) and CrtNUI (the report service and the
  generator).

## Context

**What a printable is.** An MS Word printable is a `SysModuleReport` row.
- **Template.** The .docx template is in the binary column `File` (runtime type 13; designer type File
  `ba40cfc5-f554-4c26-8f57-1bb29cf43c4e`). Its file name is in `FileName`.
- **Field list.** It is in `MacrosSettings`. The generator falls back to `MacrosList` when `MacrosSettings` is empty, and
  reads only `MacrosList` when the 7.x filters are off.
- **Field paths.** Each entry's `metaPath` is a dot-separated list of column UIds.
  - A prefix of one or two characters (`=`, `>`, `<`, `*`) is valid only on a single-segment path.
  - A reverse segment `[<schemaUId>:<columnUId>(:<colUId>)]` can appear only before the last segment. Its third UId
    resolves against the schema on its left.
- **Table parts.** These are `SysModuleReportTable` rows, each with its own `MacrosList`, `MacrosSettings`, `Filter`
  (binary) and `FilterSettings`.
- **Entity.** The printable's entity is `SysEntitySchema`, or, for section printables such as Contract, Invoice and
  Quotation, `SysModule.SysModuleEntity`.
- **Template upload.** Uploading a template writes `SysModuleReport.File` and touches no package. Only a data binding
  can ship the printable.

**How a binding is stored.**
- **Database.** `SysPackageSchemaData` holds the serialized snapshot in `Data`. `SysPackageSchemaDataColumn` holds one
  row per column, with `IsKey`, `IsForceUpdate` and `DataValueTypeUId`.
- **Package files.** `descriptor.json`; `data.json`, where a binary value is inline as base64; and `filter.json`.

**How the platform saves a binding** (`SchemaDataDesignerService/SaveSchema`):
- **Columns.** It re-inserts the column rows with the `isForceUpdate` it is sent. It takes each column's type from the
  entity schema, not from the request.
- **Snapshot.** It re-serializes the live rows of `boundRecordIds` into `Data`, binary columns included. A null list
  keeps `Data`, and an empty list empties it.
- **Validation** (`PackageValidator`):
  - A lookup value that no package binds fails the save (`ReferenceSchemaDataValueNotLoaded`); a lookup to a view is
    skipped.
  - A row already bound in another binding of the **same** package fails the save (`RecordAlreadyLoaded`).
  - A row bound in **another** package only warns. The response is then `Success=true` with `ErrorInfo.Message`, and
    clio drops that message today.
- **Rights.** The save checks CanManageSolution, and refuses a target package that is foreign: its Maintainer differs
  from the `Maintainer` setting, or its InstallType is not 0.
- **Automatic dependencies.** With `FeatureAutoAddPackageDependencies` on, the save adds package dependencies itself,
  or throws `AutoAddPackageDependenciesValidateException`. `SaveSchemaDataCommand` adds them **before** it validates,
  so a save that fails can still leave new dependencies behind.

**How the platform installs a binding.**
- A row that already exists takes only the force-update columns.
- A binding whose `ModifiedOnUtc` did not change is not applied.
- Install never deletes a target row that the binding no longer carries.

**The display read hides binary columns.** `GetBoundSchemaData` drops them from its response.

**What clio does today.**
- **Column set.** The DB-first path builds the column set from the request rows plus the columns that the display read
  returns, so `File` falls out of every save and re-save.
- **Marks.** A re-save reuses the stored marks, but there is no option to set them. An explicit
  `DataBindingColumnPolicy` replaces keys and marks together, and a key column that is also forced throws.
- **Type map.** The runtime type map is shifted against the platform enum, and `DataValueTypeMap.Resolve` has no
  Binary or File entry. Float0, Money0, Money1 and Money3 resolve to `object`. `ConvertValue` matches
  `typeof(decimal)` exactly.
- **Row removal.** `remove-data-binding-row-db` deletes the live record, not only its place in the binding.

**Stand spikes** (2026-12-09, .NET Framework, clio built from `master`):
- `SaveSchema` with `File` stores the column and the template. The type UId that clio sent was ignored.
- A re-save after a template change takes in the new template and advances `ModifiedOn`.
- `create-data-binding-db` with no rows dropped `File` and printed "Done".
- A package with force-updated `File` and `MacrosSettings` replaced both on an existing row, and kept a `Caption` that
  had been edited on the target. On a clean environment it inserted the row with its template.

## Decisions

**D1 - No ClioGate.** Every call this work needs is open to a user with CanManageSolution.

| Call | Purpose |
|---|---|
| `SaveSchemaData`, `DeletePackageSchemaData` | Write a binding, remove a binding |
| DataService selects of `SysPackageSchemaData`, `SysPackageSchemaDataColumn`, `SysModuleReport`, `SysModuleReportTable`, `SysModule`, `SysSchema`, `SysPackage` (`Maintainer`, `InstallType`) and `SysPackageDependency` | Read stored bindings, rows, packages and dependencies |
| The `Maintainer` and `FileImportMaxFileSize` system settings | Decide which packages are editable; the upload size limit |
| `RuntimeEntitySchemaRequest` and the entity designer schema read | Column UIds and the defining package |
| WordReporting `WordReportingDesignService` and CrtNUI `ReportService` | Template transfer and report generation |

These services belong to configuration packages: a stand without WordReporting has no MS Word printables at all.

The lookup "which package defines column X" has no single endpoint. clio assembles it from the reads above (D7).

*Rejected*: a ClioGate endpoint for that lookup. It would cost a cliogate rebundle and a `[RequiresPackage]` gate.

**D2 - The binding's column set comes from what is already stored.**
- **Layer.** The union is built in the projection (`BuildBindingSchemaProjection`).
- **Column set.** On the DB path, the column set sent to `SaveSchema` is the union of:
  - the stored column rows, matched by column UId and passed through without type gating, so existing bindings that
    hold columns clio cannot write keep working;
  - the columns the request names;
  - `PlatformRequiredBindingColumns`.
- **Stored type.** `ReadStoredShape` selects `DataValueTypeUId`, and `StoredBindingColumn` carries it.
- **Bound ids.** `GetBoundSchemaData` is the source of the bound row ids only.
- **A stored column the schema no longer has** is dropped with a warning that names it. Otherwise every later save of
  that binding would throw.
- **Post-save check.** After every save, clio re-reads the column rows. A requested column that is not stored fails
  the call with "saved, but column X is not stored". The check runs in the DB-path commands and in `bind-printable`,
  not in the writer, so a committed save is never replayed.
- **Platform warnings.** Every `ErrorInfo.Message` on a successful save is surfaced as a warning.
- **Binary values on the DB path.** An existing row names a binary column with `null`. The column is projected into
  the binding and never written: `create-data-binding-db` and `upsert-data-binding-row-db` leave it out of the Insert
  and Update values, and the platform snapshots the live value. A non-null binary value in `--rows` or `--values` is
  refused, with a pointer to `upload-printable-template`.
- **`read-data-binding-db`.** It lists the stored columns. A binary value is printed as `<binary, N bytes>`, read through
  `DataBindingSnapshotReader` (`SysPackageSchemaData.Data`), never as content.
- **Affected callers.**

  | Caller | Change |
  |---|---|
  | `create-data-binding-db`, `upsert-data-binding-row-db`, `remove-data-binding-row-db`, `WorkplacePlacementService` | They use the projection, so a stored `File` is kept. Each gets a regression test in the command or writer tests. `WorkplacePlacementServiceTests` cannot carry it, because its fake bypasses the projection. |
  | `EnvironmentPackageDataBinder`, `ObjectRightsPackageBinder`, `LookupRegistrationService`, the branding binder | They keep their fixed column lists, and gain only the warning surfacing. |
  | `ApplicationSectionLocalization` | Out of scope. It calls `SaveSchema` directly and drops `ErrorInfo`. |

*Rejected*: keep the display read and special-case binaries. That leaves every other column that the read may hide.

**D3 - The runtime type map follows the platform enum (Q1).**

| Runtime | Type | Runtime | Type |
|---|---|---|---|
| 0 | Guid | 24 | SecureText: refused |
| 1 | Text | 27-30 | ShortText, MediumText, MaxSizeText, LongText |
| 4 | Integer | 31-34 | Float1, Float2, Float3, Float4 |
| 5 | Float | 39 | CompositeObjectList: refused |
| 6, 7, 8, 9 | Money, DateTime, Date, Time | 40 | Float8 |
| 10 | Lookup | 42, 43, 44, 45 | PhoneText, RichText, WebText, EmailText |
| 12 | Boolean | 47 | Float0 `60532cfd-8645-4a54-be81-bef507aa2339` |
| 13 | Binary or File | 48 | Money0 `6cc9cbe3-a486-4ed3-bea6-5c96f36d77ff` |
| 14 | ImageContent | 49 | Money1 `8842ed44-069a-4fae-b1a2-ee17384689eb` |
| 16 | ImageReference | 50 | Money3 `85ff33ce-d57d-4197-9e9b-c2dcb1cfc35e` |
| 18 | Color | | |
| 23 | HashText: refused | | |

- **Unsupported codes.** Every other code is unsupported: 2, 3 and 37 (not defined), 11 (Enum), 15 (Object), 17
  (ValueList), 19-22, 25 (File, which the runtime never reports), 26 (Mapping), 35, 36, 38 (ObjectList), 41 (FileLocator)
  and 46 (CompositObject). The table matches `Terrasoft.Core.Entities.Filters.DataValueType`, checked on 2026-12-09.
- **Binary type UId.** Runtime 13 cannot tell File from Binary.
  - On the local path, the type UId comes from the designer schema.
  - On the DB path, a stored column keeps its stored type UId, with no designer read. A new binary column takes the
    File UId when the designer type is File, else Binary. The map default is Binary. The platform ignores the value on
    this path.
- **Binary values.** Binary and File get a dedicated branch on the binding path: a base64 string, filled from a
  workspace file on the local path. They are excluded from `IsStringLike`. `DataValueTypeMap.Resolve` is **not**
  changed for binary columns, so process codegen, `get-process-signature` and `run-process` are unaffected by them.
- **Value conversion.** `Resolve` gains Float0, Money0, Money1 and Money3, all as plain `decimal`, because
  `ConvertValue` matches `typeof(decimal)` exactly. They resolved to `object` before, so process models change too
  (Consequences).
- **Template mode.** In the local `create-data-binding` template mode (no `--values`), an unsupported column is skipped
  with a warning instead of failing the call.
- **Comment fix.** The `TextRuntimeDataValueTypes` comment ("26-30") is corrected. `CreatioDataValueType.cs` is not
  reused, because it maps 47-50 to the plain Float and Money UIds.
- A table-driven test pins every code.

*Rejected*: fix only 13. The rest of the map is measurably wrong: `Contact.Photo` (16) cannot be bound, and
`Opportunity.Budget` (32) is written as a string.

*Consequence*: regenerating a local binding with Float or image columns changes its `data.json`.

**D4 - Public force-update marks and refresh (Q2, Q14).**

| Verb | CLI | MCP | Required | Type |
|---|---|---|---|---|
| `create-data-binding-db` | `--force-update-columns` | `force-update-columns` | no | CLI: comma-separated list (`Separator = ','`); MCP: array of strings |
| `create-data-binding-db` | `--refresh` | `refresh` | no | bool |
| `create-data-binding` | `--force-update-columns` | `force-update-columns` | no | CLI: comma-separated list (`Separator = ','`); MCP: array of strings |

The existing options of both verbs are unchanged.

| Situation | Effect |
|---|---|
| Option omitted | A re-save keeps the stored marks. The local path reads them from the existing `descriptor.json`. |
| Option given | The list is the complete set of marks and replaces only the stored marks. The stored key columns are kept. |
| A listed column that is not bound | Validation error. "Bound" means after the union with `PlatformRequiredBindingColumns`. |
| A key column in the list | Refused |
| Option given as `""` (MCP: an empty array) | Every mark is cleared; the keys are kept. |
| Any mark cleared | The call warns and lists the cleared marks. |

An explicit `DataBindingColumnPolicy` replaces keys and marks together, so clio builds it from the stored keys plus the
new marks.

`create-data-binding-db --refresh` (MCP `refresh`) re-saves an existing binding as stored: columns, keys, marks and
InstallType. `boundRecordIds` come from the environment.

| Refresh input | Result |
|---|---|
| `--force-update-columns` | Allowed (marks are shape, not data) |
| A binding that does not exist | Refused (a typo must not create an empty binding) |
| `--rows` | Refused |
| A `--schema` that differs from the stored schema | Refused |
| An empty bound-id list | Refused |
| No bound id still exists live | Refused |
| Some bound ids no longer exist live | Warning that names each dropped id |

*Rejected*:
- a separate refresh verb: it would be a new tool for one mode of an existing command;
- add-only marks: a mark could never be cleared.

**D5 - `bind-printable` (Q8-Q11, Q13, Q18, Q19).** A new verb and a long-tail MCP tool.

| CLI | MCP | Required | Type | Meaning |
|---|---|---|---|---|
| `--package` | `package-name` | yes | string | Target package |
| `--printable-id` | `printable-id` | one of the two | CLI: comma-separated list (`Separator = ','`); MCP: array of strings | Printable ids (GUIDs). This is the `templateId` that `list-printables` returns. |
| `--entity-name` | `entity-name` | one of the two | string | Every MS Word printable of that entity |

`--printable-id` and `--entity-name` are mutually exclusive.

| MCP flags | Facts |
|---|---|
| `ReadOnly=false, Destructive=true, Idempotent=true, OpenWorld=false` | `effect: change`, no host paths |

A re-run with the same ids leaves the same bindings, so the tool is idempotent.

**Selection.**
- **Entity mode** matches `SysEntitySchema` **or** `SysModule.SysModuleEntity`, as `list-printables` does, and keeps
  only `Type` MS Word. The type is read by its Id: the worker's display-name filter is not reused.
- **Entity mode and product printables (Q19).** Entity mode skips a printable that is bound only in non-editable
  packages, and names it in a warning. Such a printable is bound only when it is named by `--printable-id`, under the
  D6 rules.
- **Zero matches, or every match skipped**, is a refusal that names the skipped ids.
- **Refused printables.** A missing `--printable-id`, a printable of another type, and a printable with an empty
  template are refused. One refused printable refuses the whole call, and the message names each one.

**Bindings.** There is one pair per entity:
- `SysModuleReport_<Entity>`, saved first;
- `SysModuleReportTable_<Entity>`, saved second.

**Naming.**
- `<Entity>` is the `SysEntitySchema` name, else the `SysModule.SysModuleEntity` schema name. A printable with neither
  is refused.
- A binding of the same name in the target package that belongs to another schema is refused, and the message names
  it.
- Ids from several entities give one pair per entity. Both bindings use InstallType 0.

The column sets are fixed per binding. `CreatedBy` and `ModifiedBy` are never bound, because a contact lookup fails
the platform's reference check.

| Binding | Key | Columns | Force-updated (Q11) |
|---|---|---|---|
| `SysModuleReport_<Entity>` | `Id` | Caption, Type, SysEntitySchema, SysModule, ShowInCard, ShowInSection, ConvertInPDF, TypeColumnValue, MacrosList, MacrosSettings, File, FileName | all but `Id` and `Caption` |
| `SysModuleReportTable_<Entity>` | `Id` | SysModuleReport, Name, Caption, ObjectId, ReferenceColumn, ReferenceColumnCaption, ObjectColumnPath, ObjectColumnCaption, IsEmptyTableHide, MacrosList, MacrosSettings, Filter, FilterSettings | all but `Id` |

- **`FileName`.** It is bound and force-updated. The product bindings bind it; without it a target keeps a stale file
  name next to a new template.
- **Force marks.** The product's own printable bindings (`SysModuleReport_Contract`, `_Invoice`, `_Quotation` and
  their table parts) set no force marks; `SysModuleReport_Quotation` marks only `SysModule`. Q11's marks deviate from
  that on purpose: a re-install must re-deliver the template and the field list.
- **Caption on re-install.** `Caption` is the one legitimate edit on a target, and it is not force-updated. A
  re-install therefore keeps it wherever the row exists on the target; a new row takes the source's text. Whether the
  other cultures' captions are installed depends on the platform feature `PackageDataLocalizationManagement` (off by
  default), which TC-02 records.

**Membership (Q9).**
- **Re-runs add.** A re-run adds the selected ids to the ids already bound, and never drops one silently.
- **Reuse.** The reuse and split rules apply to each schema separately, the table parts included. An existing binding
  of the target package that holds any selected printable of an entity receives all the selected printables of that
  entity; the same holds for their table parts. If the selected printables of one entity sit in two different existing
  bindings of one schema, the call is refused and names both.
- **Reused binding settings.** A reused binding is set to InstallType 0 and key `Id`, and the D5 marks are applied to
  the D5 columns. The stored marks of other columns are kept. Each change is reported in a warning.
- **Live ids.** Stored ids that no longer exist live are named in a warning.
- **Concurrency.** Concurrent `bind-printable` runs on one package are last-writer-wins.

**Removal (Q18).** There is no unbind mode. To drop printables from the package:
1. run `delete-data-binding-db` on both `SysModuleReport_<Entity>` and `SysModuleReportTable_<Entity>`. It removes the
   bindings only, never live records;
2. run `bind-printable` with the ids to keep.

Install never deletes rows on targets, so removal only stops future delivery. `remove-data-binding-row-db` is not a
removal route: it deletes the live printable, and leaves its table parts bound.

**Sequence (Q10).** Every check runs before the first save:
- target editable (D6, through the shared editability check);
- collisions (D6);
- dependency closure and column UIds (D7);
- a non-null `SysModule` value bound in the target package or in its dependency closure (otherwise the platform
  refuses the save; the message names the module);
- non-empty templates;
- table parts that exist;
- the target's `SysPackageDependency` rows, read as the baseline.

Then the saves, each followed by the D2 post-save check:
1. `SysModuleReport_<Entity>`;
2. `SysModuleReportTable_<Entity>`;
3. the post-check, in `bind-printable`, not in the writer:
   - `File` is stored;
   - every table part of every selected printable is bound;
   - each snapshot template's SHA-256 equals that of the downloaded live template. A mismatch reads "the template
     changed during the run; run again".

**Failure handling.**
- **A binding created by this run.** Any failure after save 1 created the binding deletes it. This includes save 1's
  own post-save check, save 2, and the post-check.
- **The first binding already existed:** it is kept, because `SaveSchema` re-snapshots and cannot restore it. The
  message names the binding that was saved, the binding that was not saved, the cause, and "do not export the package
  before a successful re-run".
- **The delete fails too:** the message names both failures and the `delete-data-binding-db` command.
- **Cancellation.** After save 1, cancellation is ignored until save 2 or the cleanup ends.
- **Dependencies.** `SysPackageDependency` is read before and after every save. Any difference is listed in every
  result and every failure, because the platform adds dependencies before it validates.
  `AutoAddPackageDependenciesValidateException` is reported as a refusal with its dependency list.

**Result.**
- **Fields.** It reports:
  - per entity, the binding names;
  - the bound printables (id and caption) and the number of table parts;
  - the new `ModifiedOn`;
  - the dependency difference;
  - the warnings (D2 platform warnings, D5 reuse and skip warnings, D7 warnings);
  - in file-system development mode, the existing warning that the save reached the database only.
- **Message style.** Every refusal starts with a stable lead sentence and names the remedy (for example, the dependency
  to add). It says "Nothing was changed." only when no save ran and the dependency difference is empty.
- **Message table.** It is written in story 5, lives in the verb's docs and is pinned by tests.

**Workspace (FSM) flow.** The bindings are written to the database. `create-data-binding --from-environment` brings
them into a workspace package, `File` included (TC-U-04 covers the binary value).

**Limits.** The implementation measures and states:
- the largest template a save and a snapshot read handle;
- the time budget of a call, which must stay under the MCP host's 60 s;
- what happens past each limit, including a timeout.

`Data` holds every bound template base64-encoded, so reads of large bindings are bounded.

*Rejected*:
- one binding per printable: an unreadable name, and a rename makes a duplicate that the platform refuses;
- one binding per package: it departs from the product's `SysModuleReport_<Entity>` convention;
- replace-on-re-run: a forgotten id silently leaves the package;
- an unbind mode (Q18): the `delete-data-binding-db` route does the same with existing tools;
- a generic composite parent-child binder: YAGNI.

**D6 - Collisions are refused, never moved (Q4).**
- **Editable.** A package is editable when its Maintainer equals the `Maintainer` setting and its InstallType is 0.
  This is the platform's rule, and the one `AppTargetPackageResolver` applies, with the difference below.
- **One shared check.** The editability check is extracted into one shared service. It compares `SysPackage.Maintainer`
  with the setting exactly, as the platform does, and fails when the setting is unset. `bind-printable` gates through
  it. `AppTargetPackageResolver` keeps its own comparison, which trims both values, so app creation keeps matching a
  setting with stray spaces, as it did before this feature (restored in story 6). With such a setting the resolver can
  call a package editable that the exact rule calls foreign; that is the existing app-creation behaviour, kept on
  purpose, and it does not reach `bind-printable`.
- **Where the row is already bound:**

  | Bound in | Result |
  |---|---|
  | Another editable package | Refused; the message names that package |
  | Non-editable packages only (product or third-party; for example, `SysModuleReport_Contract` is bound in two product packages) | Entity mode skips the printable (D5). Named by `--printable-id`, it is allowed if the target depends, transitively, on each of those packages; otherwise it is refused, naming the missing dependencies. The platform's "already bound" warning is surfaced (D2). |
  | Another binding of the target package | That binding is used (D5) |
- **A non-editable target package** is refused before any save, with the reason.

**Premise.** "The dependent package installs later, and its force-updated values win" was measured in story 4 on
2026-12-09, before the binder was written.
- **Setup.** The spike used raw `SaveSchema` payloads through `call-service` on the .NET Framework stand. A probe user
  package depending on `CoreContracts` and `CrtOrderContractMgmtApp` bound the Contract printable, with `File` and
  `MacrosSettings` force-updated.
- **Targets.** Each target was simulated: export, delete the package, then install a copy with a newer
  `ModifiedOnUtc`.

| Case | Result |
|---|---|
| Plain install (SP-01) | The user's values win. Before the install the live template was the product's; after it, the user package's, byte for byte. |
| Product re-install after the user's package (SP-02) | The user's values win. `CrtOrderContractMgmtApp` was re-installed with its binding's `ModifiedOnUtc` bumped. The platform installed that binding, and the template stayed the user package's. |
| `UseParallelSchemaDataInstallation` (SP-03) | Unmeasured: the stand's config was not changed. |

Why the measured cases hold, from the platform source:
- **Existing rows.** On an existing row, an `Install` or `Update` binding copies only its force-updated columns.
  - The product's `CrtOrderContractMgmtApp` binding of `SysModuleReport_Contract` force-updates no column, so a product
    re-install leaves the user's `File` and `MacrosSettings` in place.
  - The `CoreContracts` binding is `FirstInstall`, which is skipped for a package that is not new.
- **Order.** The serial and the parallel installers both install dependencies first. The parallel one runs in
  parallel only within a package. SP-03 is therefore expected to behave as SP-01, but this is not measured.

The source also shows one exception. An update run by WorkspaceConsole with `IsForceUpdateAllColumns` treats every
column of every binding as force-updated, so the product's template can then overwrite the user's. clio never runs
that path. The exception is recorded here and not handled.

*Rejected*: moving a row between packages. It silently changes another package's delivery.

**D7 - Column-UId check (Q5).**

*Scope.*
- The report's `SysEntitySchema`, and the entity of its `SysModule`.
- `MacrosSettings`, including `subFilters`, or `MacrosList` when `MacrosSettings` is empty. This applies to the report
  and to each table part.
- The table parts' `ObjectId`, `ReferenceColumn`, `ObjectColumnPath` and `FilterSettings`.
- The table parts' binary `Filter`: when `FilterSettings` is empty and `Filter` is not, the call warns.
- Every bound column, checked against the target's package hierarchy.

*Parser.* It handles every `metaPath` form in the Context. A prefix on a multi-segment path, a reverse segment in the
last position, or another malformed entry is a warning that names it.

*Resolution base.* Each field resolves against its own schema:

| Field | Resolves against |
|---|---|
| The report's macros | The report entity |
| A table part's `ObjectColumnPath` | The report entity |
| A table part's `ReferenceColumn`, macros and `FilterSettings` | The table part's `ObjectId` |

*Resolution.* Each UId is resolved to a schema and a column, then to the package that defines the column. The sources
are:
- the `SysSchema` layers;
- the target's dependency closure;
- the entity designer's per-package read, which marks columns own or inherited.

Designer reads are cached per call.

| Finding | Result |
|---|---|
| A schema or column defined only outside the target's dependency closure | Error, nothing written; names the column, the defining package and the dependency to add |
| A UId that does not resolve on the source | Warning, binding written; names the entry |
| A `ReferenceColumn` in caption form, not a `metaPath` | Warning; names the table part |
| A binary `Filter` with empty `FilterSettings` | Warning; names the table part |
| A lookup value in a filter whose row no package in the closure binds | Warning; names the value |

There is no `--strict` flag. Whether a warned field is used is checked by generating the report (D8).

**D8 - Template tools (Q3, Q12, Q13).**

| Verb and MCP tool | CLI | MCP | Required | Type |
|---|---|---|---|---|
| `upload-printable-template` | `--printable-id` | `printable-id` | yes | GUID string |
| | `--file-name` | `file-name` | yes | path to an existing `.docx` (MCP: absolute) |
| `download-printable-template` | `--printable-id` | `printable-id` | yes | GUID string |
| | `--file-name` | `file-name` | yes | path to a new file in an existing directory (MCP: absolute) |
| `generate-printable` | `--printable-id` | `printable-id` | yes | GUID string |
| | `--record-id` | `record-id` | yes | GUID string |
| | `--file-name` | `file-name` | yes | path to a new file in an existing directory (MCP: absolute) |

Each verb also takes the standard environment options (`-e`, MCP `environment-name`).

| Tool | ReadOnly | Destructive | Idempotent | OpenWorld | Facts effect | Host paths | Platform call |
|---|---|---|---|---|---|---|---|
| `bind-printable` | false | true | true | false | change | none | D5 |
| `upload-printable-template` | false | true | true | false | change | `file-name`, read | WordReporting `UploadReportTemplate` |
| `download-printable-template` | false | false | false | false | read | `file-name`, write | WordReporting `DownloadReportTemplate/{id}` |
| `generate-printable` | false | false | false | false | read | `file-name`, write | CrtNUI `CreateReport` + `GetReportFile/{key}` |

The download and generate tools write a local file, so neither is `ReadOnly`. A tool marked `ReadOnly` runs without
confirmation and must write nothing. Neither is idempotent, because a second call refuses the existing destination.

*File paths*, as in `download-sys-setting-file`:
- the MCP argument is absolute;
- download and generate refuse an existing destination or a missing directory, so they never overwrite;
- upload requires an existing `.docx` and checks its size before any request.

*Upload request.*
- **Shape.** It sends the query the MS Word designer sends:
  - `reportId` and `fileId` (new);
  - `entitySchemaName=SysReportTemplate`, `columnName=File`, `parentColumnName=Id`;
  - `parentColumnValue`, equal to `fileId`;
  - `mimeType` and `maxFileSizeSysSettingsName=FileImportMaxFileSize`;
  - `additionalParams` set to `{"ReportId":"<printable id>"}`;
  - `fileName` and `totalFileLength`.
- **Why `parentColumnValue` equals `fileId`.** The file service sets the temporary row's `Id` from
  `parentColumnValue`, then reads the row back by `fileId`. In story 4 the platform answered `errorCode` 405 to the
  earlier query, which put the printable id in `parentColumnValue` and sent no `additionalParams`.
- **One request.** The whole file goes in a single request with `Content-Range: bytes 0-(N-1)/N`.
- **Authentication.** The upload requires forms authentication. An OAuth-only environment is refused before any
  request, with a message.
- **Size limit.** The smaller of `MaxBinaryValueBytes` (10 MB) and `FileImportMaxFileSize`, whose value is in MB and
  where 0 means no limit.
- **Responses.** The platform sends 406, 404 and 405 as HTTP 500 with `errorInfo.errorCode` in the body and no message
  text, so clio classifies by that code:

  | Response | clio message |
  |---|---|
  | `errorCode` 406 | Not a valid .docx, or a concurrent upload removed the temporary file (the platform's temporary-row cleanup is global); run again |
  | `errorCode` 404 | Unknown printable, or not an MS Word printable |
  | `errorCode` 405 | Rejected |
  | HTTP 411 | Too large, with the limit from the message (in MB) |
  | HTTP 201, or HTTP 200 with `success` | Success |

*Download and generate.*
- **Bounded GET.** They use `ICreatioApplicationClient.ExecuteGetRequestBoundedAsync`. There is no direct
  `HttpClient`. The member returns only the body, so the format is decided by signature: `PK` is .docx, `%PDF` is
  .pdf, and anything else, such as an HTML login page, is an error that quotes a bounded prefix and leaves no file.
- **Re-authentication.** clio adds no retry of its own; the transport's own session-recovery retry applies.
- **`GetReportFile`** is never retried by clio, because it consumes its key.
- **PDF output.** `generate-printable` passes the printable's `ConvertInPDF`. A PDF comes back only when a PDF converter
  package is installed; otherwise the result is .docx.
- **`templateId`** must be non-empty, otherwise the report service picks another engine.
- **An empty template** is an error that names the printable.

*Output.* It holds the path, the size, the format and the SHA-256, never the content.

*Routes.* Four `KnownRoute`s hold the fixed base paths, numbered after the last value. Printable and record ids are
validated as GUIDs before they are appended. The report key is validated as `ReportCacheKey_` plus a GUID, then
URL-escaped. Both prefixes are tested. `call-service` is not changed.

**D9 - `list-printables` becomes a public CLI verb (Q13).**
- It is no longer `Hidden` and is registered in the parser, so a CLI user can find `--printable-id`.
- `ListPrintablesOptions.EntityName` gains `[Option("entity-name")]`; it has no option attribute today.
- The verb's `HelpText`, its XML doc and `clio/Command/McpServer/AGENTS.md` are corrected.
- Its MCP tool changes only its description, which states that its `templateId` is the `printable-id`. There is no new
  args bag, because the tool is otherwise unchanged.

**D10 - Tool-surface budget.**
- **New tools.** The four new long-tail tools add four entries to the object index and four lines to the line index.
- **Object index.** It is re-pinned.
- **Line index.** It is 38 bytes under its ceiling, and a re-pin past the next step would hit the 19,000-byte spill
  line. So the four lines are paid for by named swaps: short first sentences, and the legend or the purpose cut. The
  swaps are written in the budget test's comment.
- **Trigger lines.** The guide trigger lines in the new tools' `[Description]`s are clio work, within the same budget.
- **Changed contracts** (`create-data-binding-db`, `create-data-binding`) stay within their per-contract ceilings.

**D11 - Guidance and merge order (Q17).** The `word-printable` guide's section 5 changes:
- it drops the "build it in the Configuration section" route;
- it gains `bind-printable`, the refresh rule, the removal route of D5, and D7.

The troubleshooting rows and `WordPrintableGuidanceTests` change too. `data-bindings` gains the binary-column rule,
`--force-update-columns` and the removal route. The knowledge PR bumps `libraryVersion` and `sequence`.

The order depends on whether the rewrite fits the guide's inline budget:
- **It fits:** the usual order. The clio PR merges first, then the knowledge PR, before the clio release.
- **It does not fit:** a separate item is split out. Then the knowledge PR merges and releases first, and the clio PR
  adds the routing line and re-pins `curated-knowledge-names.json`. This is a merge gate.

**D12 - Verification on two stands (Q15, Q16).**
- **Stands.** The e2e and the manual cases run on a .NET Framework stand and a .NET 10 stand. Both need WordReporting and CrtNUI.
- **Why both.** Upload parsing, the report session and binary snapshots have separate .NET Core code paths.
- **How.** The two-stand run is manual and recorded in the test plan. TeamCity runs the e2e on one sandbox stand.
- **Install-order spike.** The D6 premise is measured on the .NET Framework stand before story 5.

## Consequences

**Surface.**
- **New:** `bind-printable`, `upload-printable-template`, `download-printable-template`, `generate-printable`.
- **Changed:**
  - `create-data-binding-db` and `create-data-binding` (D4);
  - `read-data-binding-db`, `upsert-data-binding-row-db` and `remove-data-binding-row-db` (D2);
  - `list-printables`: visible in the CLI, with `--entity-name`; its MCP tool changes only its description (D9).
- **Each new or changed verb gets:**
  - a curated contract and a `CanonicalToolNames` entry;
  - a `mcp-tool-facts.json` entry, with host paths for the file arguments;
  - `[McpToolExecution]`;
  - an args record with a `[JsonExtensionData]` bag and the `BuildLegacyAliasError` check;
  - the passthrough classification;
  - redacted platform errors;
  - an interface and a DI registration for every service;
  - docs: help, `docs/commands`, `Commands.md` and `WikiAnchors.txt`;
  - unit tests and `clio.mcp.e2e` cases.
- **Prompts.** `DataBindingDbPrompt.cs` and `DataBindingPrompt.cs` are updated (stories 1 and 2).
- **Also updated:** `docs/McpCapabilityMap.md` (§5, and the side-effect table) and `clio/Command/McpServer/AGENTS.md`.
  All of `clio/tpl/**` is reviewed.

**ClioRing.** Ring reads the `get-tool-contract` catalog, which gains four additive entries. These run, and the PR
gives their exact commands and results:
- `dotnet test clio-ring/ClioRing.Tests/ClioRing.Tests.csproj -c Release`;
- the Ring contract and harness path;
- the Windows x64 NativeAOT publish:
  `dotnet publish clio-ring/ClioRing.Desktop/ClioRing.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=true`.

The PR states "ClioRing compatibility reviewed (additive catalog entries)" with the paths inspected.

**Telemetry.** The vocabulary is unchanged.

**Knowledge records.**
- New:
  - the display read hides binary columns;
  - runtime 13 does not identify File;
  - null versus empty `boundRecordIds`;
  - the type UId that clio sends is ignored;
  - the platform warns, not fails, on a row bound in another package;
  - the product binds `SysModuleReport_Contract` twice.
- Updated:
  - `a-shipped-binding-column-set-cannot-be-repaired-by-reinstalling.md`;
  - `savebinding-replaces-the-stored-column-marks-and-install-type.md`;
  - the archive-name record (the silent package-data symptom);
  - `spec/data-binding/data-binding.md` ("always false").

**Behaviour changes, stated in the PR.**
- Re-saves keep binary columns.
- Regenerated local bindings with Float or image columns change their `data.json`.
- Process models and `get-process-signature` type Float0, Money0, Money1 and Money3 columns as `decimal`, not
  `object`.
- `create-data-binding-db` can now fail where it printed "Done". The post-save check runs in the DB-path commands, after
  the save is committed, so a failure there means the binding was saved without the column.
- Platform save warnings are now printed.
- `bind-printable` lists the package-dependency difference in every result and failure, including a failed save.

**Non-goals.**
- Removing a printable from targets: install never deletes rows.
- A printable created separately on the target under another Id: it becomes a second printable.
- FastReport and DevExpress printables.
- `call-service` binary bodies.
- `ApplicationSectionLocalization`, which saves bindings without the projection.
