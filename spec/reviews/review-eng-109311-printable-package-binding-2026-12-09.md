# Review: ENG-109311 printable package binding BMAD set (2026-12-09)

**Scope**:
- [spec](../prd/spec-eng-109311-printable-package-binding.md)
- [ADR](../adr/adr-eng-109311-printable-package-binding.md)
- stories 1-6
- [test plan](../test-plans/tp-eng-109311-printable-package-binding.md)
- the `sprint-status.yaml` entries

**Method**: three independent adversarial reviewers ran in parallel, one per lens:
- technical correctness against the clio code, the core platform and the configuration packages;
- completeness and failure modes;
- conformance to the repository's rules and internal consistency.

The reviewers were not given the author's notes. Their findings were merged, duplicates were removed, and the
load-bearing claims were re-checked in the source (see "Re-checked" below).

**Raw verdicts**:
- correctness: 6 High, 10 Medium, 9 Low;
- completeness: 1 Blocker, 10 High, 15 Medium, 7 Low;
- conformance: 5 High, 15 Medium, 9 Low.

**Result**: the design holds, but the set needs revision. Most findings are missing rules, not wrong decisions. Nine
points need the task owner's decision (Q9-Q17). Everything else is a fix without a choice.

## Re-checked in the source

| Claim | Evidence |
|---|---|
| A row already bound in another binding of the **same** package fails the save; in another package it is only a warning | `PackageValidator.cs` (core) `CheckInDbSchemaData…`: `Fail` when `PackageUId == packageUId`, otherwise `Warn` |
| A warning comes back as `Success=true` with `ErrorInfo.Message`, and clio drops it | `SchemaDataDesignerService.svc.cs:84-115`; clio `PackageDataBindingWriter.cs:385` `ThrowIfUnsuccessful` |
| A lookup value that is not bound in any package fails the save (`ReferenceSchemaDataValueNotLoaded`); views are skipped | `PackageValidator.cs:1247-1275`; clio already skips `CreatedBy`/`ModifiedBy` (`DataBindingDbCommand.cs:306-309`) |
| "Editable" means `Maintainer == the Maintainer setting` **and** `InstallType == 0` | `PackageDBProvider.GetIsPackageForeign` (core) |
| The generator falls back to `MacrosList` when `MacrosSettings` is empty, and reads only `MacrosList` with 7.x filters off | CrtNUI `WordReportGenerator.cs:66-72` |
| `DataValueTypeMap.Resolve` has no Binary/File entry | clio `Schema.cs:459-494` |
| A tool with `ReadOnly=true` runs without confirmation and must write no local file; `download-sys-setting-file` is `ReadOnly=false, Destructive=false` | `DurableInvocationGateCompletenessTests.cs:45-56`, `DownloadSysSettingFileTool.cs:17` |
| The line index is 38 bytes under its ceiling, and the next re-pin hits the spill line | `ToolContractPayloadBudgetTests.cs:135-198` |
| `list-printables` is hidden and MCP-only, and matches the entity through `SysEntitySchema` **or** `SysModule.SysModuleEntity` | `ListPrintablesCommand.cs:14-18, 177-185` |

## Decisions needed (task owner)

| Q | Question | Findings |
|---|---|---|
| Q9 | How the binding name is derived, and what a re-run binds (union with the stored ids, or exact replacement). Are `--printable-id` and `--entity-schema-name` exclusive? What happens to a row already in another binding of the target package? | completeness B1, H3; correctness H4, M7; conformance M2 |
| Q10 | A failure between the two saves, or in the post-check: restore or delete the first binding, or leave it and report the exact state | completeness H2 |
| Q11 | What a re-install re-delivers: every non-key table-part column and the report flags, or only `File` + `MacrosSettings` (+ `MacrosList`) as a stated non-goal | completeness H5; correctness H1 |
| Q12 | File paths for the template tools and binary values: `workspace-path` confinement or required absolute paths; overwrite rule | conformance H4; completeness M10 |
| Q13 | Option naming: `--package-name`/`--entity-schema-name`/`--printable-id` versus the family's `--package`/`--schema` and `list-printables`' `templateId`/`entity-name`; and whether `list-printables` becomes a public CLI verb | conformance M12, M13; correctness L7; completeness L4 |
| Q14 | `--force-update-columns` semantics: replace or add the stored marks, how a mark is cleared, whether it is allowed with `--refresh` | conformance M4; completeness M9 |
| Q15 | .NET Core: run the e2e on a Core stand as well, or mark the Core paths unmeasured | completeness H10 |
| Q16 | Measure D6 ("the dependent package's force-updated values win"), including a product re-install and parallel package-data install, as a spike before story 4 | conformance M6; completeness M14 |
| Q17 | If `word-printable` must be split, the knowledge-then-clio merge order flips. Allow a split in this ticket, or rule it out? | conformance M15 |

## Decisions taken (task owner)

- **Q9 (2026-12-09):** names, re-run scope and existing bindings.
  - **Names.** There is one binding pair per entity: `SysModuleReport_<Entity>` and `SysModuleReportTable_<Entity>`,
    as the product does. `<Entity>` is the `SysEntitySchema` name, or the module entity's name. Ids of printables on
    several entities give one pair per entity.
  - **Re-runs only add.** A re-run adds printables to the ids already bound and never drops one silently. Removing a
    printable from the package is an explicit `remove-data-binding-row-db`.
  - **Options.** `--printable-id` and `--entity-schema-name` are mutually exclusive. Giving both, or neither, is a
    validation error.
  - **An existing binding in the target package.** A printable already bound in another `SysModuleReport` binding of the
    target package is written through that binding. When the printables of one call sit in two different existing
    bindings, the call is refused and names both.
- **Q10 (2026-12-09):** a failure part-way through `bind-printable`.
  1. **Checks first.** Every check runs before the first save: collisions, dependency closure, lookup references,
     column UIds and an empty template.
  2. **A binding created by this run.** If the second save or the post-check fails and this run created the first
     binding, that binding is deleted.
  3. **A binding that already existed.** It is kept. It cannot be restored, because `SaveSchema` re-snapshots the live
     rows. The message states the exact state: which binding was saved, which was not, the cause, and "do not export
     before a successful re-run". A re-run is idempotent and repairs it.
  4. **A failed delete.** If that delete fails too, the message names both failures, the binding left behind and the
     `delete-data-binding-db` command that removes it.
- **Q11 (2026-12-09):** a re-install re-delivers everything except the printable's `Caption`.
  - **`SysModuleReport`:** every bound column except `Id` (the key) and `Caption` is force-updated. `Caption` is the one
    legitimate edit on the target; keeping it was measured.
  - **`SysModuleReportTable`:** every bound column except `Id` is force-updated, because the printable owns its table
    parts.
- **Q12 (2026-12-09):** file paths.
  - **The three template verbs** follow `download-sys-setting-file`:
    - the path is given in `--file-name`, and the MCP argument must be an absolute path;
    - `download-printable-template` and `generate-printable` refuse an existing destination or a missing directory,
      so there is no overwrite;
    - `upload-printable-template` requires an existing `.docx`.
  - **The local `create-data-binding`** keeps the workspace confinement for binary values (a path inside
    `--workspace-path`). The rule now covers Binary and File as well as ImageContent.
- **Q13a (2026-12-09):** option names, aligned with the data-binding family and with `list-printables`.

  | Verb | CLI | MCP |
  |---|---|---|
  | `bind-printable` | `--package`, `--printable-id` (repeatable), `--entity-name` | `package-name`, `printable-id`, `entity-name` |
  | `upload-printable-template` | `--printable-id`, `--file-name` | `printable-id`, `file-name` |
  | `download-printable-template` | `--printable-id`, `--file-name` | `printable-id`, `file-name` |
  | `generate-printable` | `--printable-id`, `--record-id`, `--file-name` | `printable-id`, `record-id`, `file-name` |

  - `list-printables` keeps its `templateId` output field, so its contract does not break. The tool descriptions
    state that `templateId` is the `printable-id`.
  - `--force-update-columns` stays as it was named.
- **Q13b (2026-12-09):** `list-printables` becomes a public CLI verb.
  - It is no longer `Hidden` and is registered in the CLI parser.
  - It gets help, `docs/commands`, a `Commands.md` entry and a `WikiAnchors` entry.
  - The MCP tool is unchanged.
- **Q14 (2026-12-09):** `--force-update-columns` semantics.
  - **Without the option**, a re-save keeps the stored marks.
  - **With the option**, the list is the complete set of marks and replaces the stored ones:
    - an empty value (`""`) clears every mark;
    - when marks are cleared, the call warns and lists them.
  - **With `--refresh`**, the option is allowed, because marks are shape, not data.
    - Rows are still refused.
    - `--schema` must equal the stored binding's schema; otherwise the call is refused.
- **Q15 (2026-12-09):** run the e2e (TC-I-01 to TC-I-07) and the manual cases (TC-01 to TC-03) on two stands, one on
  .NET Framework and one on .NET 10. The stand addresses are kept in Jira.
- **Q16 (2026-12-09):** measure the D6 premise in a spike before story 4, on the .NET Framework stand, with the existing
  `create-data-binding-db` and force marks. Three cases:
  1. **A plain install:** a user package that depends on the product package wins.
  2. **A product re-install** after the user package.
  3. **`UseParallelSchemaDataInstallation`:** state the setting's default and measure under it.

  If the user's values do not win, D6 is revised before story 4.
- **Q17 (2026-12-09):** first try to fit the `word-printable` rewrite into its inline budget, by tightening section 5
  and moving overlap to `data-bindings`.
  - **If it fits:** the usual merge order holds (clio, then knowledge before the release).
  - **If it does not fit:** a separate item is split out. Then knowledge merges and releases first, and the clio PR
    re-pins `curated-knowledge-names.json` and adds the routing line. This is recorded as a merge gate.

## Fixes without a choice

### Platform facts the ADR states wrongly or omits
1. D1: the platform does **not** refuse a row bound in another package; it warns, and clio drops the warning. Surface
   `ErrorInfo` from every successful save as a warning. D6 detects collisions itself.
2. D1/D6: "editable" = the `AppTargetPackageResolver` rule (Maintainer and InstallType). Add the `SysPackage` read and
   the Maintainer setting read.
3. D1: `WordReportingDesignService` and `ReportService` belong to the WordReporting and CrtNUI configuration packages,
   not the core.
4. D5: list the columns explicitly. Never bind `CreatedBy` or `ModifiedBy`.
   - `SysModuleReport`: Id, Caption, Type, SysEntitySchema, SysModule, ShowInCard, ShowInSection, ConvertInPDF,
     TypeColumnValue, MacrosList, MacrosSettings, File.
   - `SysModuleReportTable`: Id, SysModuleReport, Name, Caption, ObjectId, ReferenceColumn, ReferenceColumnCaption,
     ObjectColumnPath, ObjectColumnCaption, IsEmptyTableHide, MacrosList, MacrosSettings, Filter, FilterSettings.

   The column set is fixed per binding, not chosen per row.
5. D5: `MacrosList` is bound and handled like `MacrosSettings`. The product bindings bind it.
6. D5: pre-check that a non-null `SysModule` value is bound in some package, and refuse naming the row if it is not.
   `SysEntitySchema` targets a view and is not checked.
7. D5/D6: refuse a printable that is not MS Word, and one with an empty template.
8. Entity mode matches `SysEntitySchema` **or** `SysModule.SysModuleEntity`, as `list-printables` does; otherwise
   Contract, Invoice and Quotation are missed.
9. D3:
   - List every code, including 39 and 33, and mark the undefined ones unsupported.
   - Add the missing UIds: File `ba40cfc5…`, Float0 `60532cfd-8645-4a54-be81-bef507aa2339`,
     Money0 `6cc9cbe3-a486-4ed3-bea6-5c96f36d77ff`, Money1 `8842ed44-069a-4fae-b1a2-ee17384689eb`,
     Money3 `85ff33ce-d57d-4197-9e9b-c2dcb1cfc35e`.
   - Add `Resolve` entries: Binary/File as a base64 string, Float0 and Money* as decimal.
   - Runtime 13 is File or Binary only; ImageContent is 14.
   - Fix the `TextRuntimeDataValueTypes` comment ("26-30").
   - Do not reuse `CreatioDataValueType.cs:102-105`.
10. D3/D2: on the DB path, take the type UId from the stored column row or from the map. A designer read adds a
    failure mode to every caller for a value the platform ignores. The designer type is used on the local path only.
11. D2:
    - Pass the stored columns through by UId, without type gating, so existing bindings that hold unsupported columns
      keep working.
    - A stored column that the schema no longer has is dropped with a warning.
    - "Platform-required columns" = `PlatformRequiredBindingColumns`.
    - Remove "a column the caller did not remove", because there is no remove path.
    - Name the affected callers: upsert/remove row, `WorkplacePlacementService`, `EnvironmentPackageDataBinder`.
12. D2: on the DB path, an existing row names a binary column with `null`. A non-null binary value in `--rows` or
    `--values` is refused, with a pointer to `upload-printable-template`.
13. D4/D5:
    - Refresh and re-bind check that every snapshot id still exists live. Refuse when none do; warn for each id that
      was dropped.
    - The binder refuses a missing `--printable-id`.
    - Add a non-goal: install never deletes target rows.
14. D2/D5: the binary size and the snapshot hash come from `DataBindingSnapshotReader` (`SysPackageSchemaData.Data`),
    because the display read drops binaries.
15. D7: also cover:
    - the report's `SysEntitySchema` and the module's entity;
    - `FilterSettings` and `subFilters`;
    - `MacrosList` when `MacrosSettings` is empty;
    - the `=`, `>`, `<` and `*` prefixes;
    - reverse segments at any position, with the third UId resolved against the left schema;
    - the bound columns against the target's package hierarchy.

    Warn on lookup values in filters that are not bound in the closure. Cache the designer reads per call.
16. D5/D6: describe `FeatureAutoAddPackageDependencies`:
    - when it is off, a column outside the hierarchy throws;
    - when it is on, the save adds dependencies, and clio reports them;
    - `AutoAddPackageDependenciesValidateException` is a refusal.
17. D5: `Caption` survives a re-install only for cultures that have a localization row on the target. Name the culture
    in TC-02.
18. D8, upload:
    - query parameters: `reportId`, `fileId`, `entitySchemaName=SysReportTemplate`, `columnName=File`,
      `parentColumnName=Id`, `parentColumnValue`, `fileName`, `totalFileLength`, plus `Content-Range`, chunked as
      `RecordFileUploader` does;
    - HTTP 201 means success;
    - map error codes 406, 404, 411 (with the limit) and 405 to clio messages, because the platform sends no message
      text;
    - pre-check the size against `FileImportMaxFileSize`;
    - after a chunk, a 404 means a concurrent upload interfered (`ClearTempTemplate`).
19. D8, download and generate:
    - Name the bounded GET members of the extended client.
    - `KnownRoute` holds the base path, and the id is GUID-validated before it is appended.
    - Check the file signature (`PK` or `%PDF`).
    - Never retry `GetReportFile`, which consumes the key.
    - Require a non-empty `templateId`.
    - A `ConvertInPDF` printable returns a PDF.
20. D8: `download-printable-template` and `generate-printable` are `ReadOnly=false, Destructive=false`, because they
    write a local file. The facts entries use `effect: read` plus a host-path write.
21. D5: define the `bind-printable` result envelope and the message table. Each message has a stable lead sentence,
    "Nothing was changed." where nothing was, and the remedy command.
22. Size and time: state a measured template limit and a time budget. Note that MCP hosts stop at 60 s, and that `Data`
    holds every template base64-encoded.

### MCP surface and repository rules
23. Tool-surface budget, as an ADR decision:
    - re-pin the object index;
    - pay for the four new line-index lines with named swaps;
    - add a TC that pins the measurement.
24. Option tables per verb (CLI long name, MCP argument, required, type), after Q12-Q14.
25. Long-tail plumbing in the DoD:
    - `[McpToolExecution]`;
    - an args record with `[JsonExtensionData]` and `BuildLegacyAliasError`;
    - the passthrough classification;
    - the `Build*` contract and `CanonicalToolNames`;
    - error redaction;
    - an interface and DI registration for every service.
26. `clio.mcp.e2e` case for the changed local `create-data-binding` tool (force marks and a binary file value).
27. `docs/McpCapabilityMap.md`: §5 and the side-effect table.
28. Review all of `clio/tpl/**`, not only `workspace/AGENTS.md`.
29. ClioRing: the tool catalog gains four entries, and Ring reads the catalog. The statement becomes "reviewed
    (additive catalog entries)", and `ClioRing.Tests` runs.
30. Knowledge: update `a-shipped-binding-column-set-cannot-be-repaired-by-reinstalling.md` and
    `spec/data-binding/data-binding.md` (the "always false" rule). Add records for:
    - null versus empty `boundRecordIds`;
    - the ignored type UId;
    - the double product binding.
31. Knowledge PR: bump `libraryVersion` **and** `sequence`, and add the guide trigger lines in the new tools'
    `[Description]`.
32. FSM flow: one sentence on how the bindings reach a workspace package (`create-data-binding --from-environment`
    carries `File`).

### Consistency and test plan
33. Story dependencies:
    - story 1 blocks story 2;
    - story 6 depends on stories 2-5;
    - TC-03's result is recorded in one place;
    - sync `sprint-status.yaml` and add the merge-order note.
34. Test plan:
    - run the full `TestCategory=Unit` suite, because `clio/Common/ServiceUrlBuilder.cs` changes;
    - the class name is `CreateDataBindingCommandTests`;
    - name the e2e fixtures, state the destructive opt-in, and title the section E2E;
    - give each probe package its dependencies, and give TC-I-07 the source and tier of its out-of-closure column;
    - add a cleanup sweep by name prefix, commit the .docx fixture, and clean `SysReportTemplate`;
    - use `convertInPDF=false` in TC-I-04;
    - compare `ModifiedOn` at full precision;
    - for "same document", compare the normalized `word/document.xml`, and state how the record reaches B.
35. Traceability:
    - map R → AC → TC;
    - R3, R10 and R12 have no e2e, so the spec's "every requirement" sentence is corrected;
    - TC-U-20's story column is aligned with R11;
    - TCs are added for the `create-data-binding-db` and `read-data-binding-db` contracts.
36. Wording:
    - account for Q6 in the status lines;
    - "all-columns local mode" is "template mode";
    - the local re-run reads its marks from the existing descriptor;
    - the "same printable under another Id" non-goal;
    - the `Type.Name == "MS Word"` dependency.

## Applied

On 2026-12-09, every decision above and every fix in "Fixes without a choice" was folded into the spec, the ADR
(D1-D12), the stories and the test plan. The stories were renumbered from 1-6 to 1-7 to add the install-order spike as
story 4.

---

# Round 2 (2026-12-09)

**Verdicts**:
- correctness: 2 High, 7 Medium, 5 Low;
- completeness: 1 Blocker, 5 High, 10 Medium, 7 Low;
- conformance: 5 High, 11 Medium, 9 Low.

Most round-1 items are verified as resolved. The new rules break in the places listed below.

**Re-checked in the source**:
- `remove-data-binding-row-db` deletes the live record (`DataBindingDbCommand.cs:50`).
- `upsert-data-binding-row-db` writes every given value through an UpdateQuery before the re-save (`:812-815`).
- An explicit `DataBindingColumnPolicy` replaces keys and marks together, and a key column that is also forced throws
  (`PackageDataBindingWriter.cs:364-372, 676-684`).
- `SaveSchemaDataCommand` adds package dependencies before it validates (`:135-139`).
- `ConvertValue` matches `typeof(decimal)` exactly (`DataBindingCommand.cs:1504`).
- Upload answers 411 with HTTP 411 and the limit in MB. 406, 404 and 405 come back as HTTP 500 with `errorInfo.errorCode`,
  and 201 is sent only on the last chunk.
- The report key is `ReportCacheKey_<guid>`, not a GUID.
- `ListPrintablesOptions.EntityName` has no `[Option]`.
- The CLI parser does not allow a repeated option; clio lists use `Separator = ','`.

## Decisions needed (task owner)

| Q | Question |
|---|---|
| Q18 | How a printable is removed from the package. `remove-data-binding-row-db` (named in Q9) deletes the live printable and leaves its table parts bound. |
| Q19 | Entity mode and printables bound only in non-editable (product) packages: include them, or skip them and name them. |

## Fixes without a choice (round 2)

37. **Story 4 (spike).** The spike runs with raw `SaveSchema` payloads through `call-service`, as the Q6 spikes did, so
    it needs no story 1-2 code.
    - **Target.** Each install target is simulated on the .NET Framework stand: export, delete the package, then install a copy
      with a newer `ModifiedOnUtc`.
    - **SP-02.** Bump the product **binding's** `ModifiedOnUtc` in the product archive.
    - **SP-03.** Record that `UseParallelSchemaDataInstallation` is a config appSetting, off by default. Measure it only
      if the stand's config can be changed; otherwise record it as unmeasured.
    - **Before the spike.** Download the original Contract template so it can be restored.
38. **DB path, binary columns.** A binary column named with `null` is projected into the binding and never written: it
    is excluded from the Insert and Update values in `create-data-binding-db` and `upsert-data-binding-row-db`.
    Add a test case: an upsert of `File: null` sends no `File` item.
39. **D4 marks and keys.** `--force-update-columns` replaces only the marks, and the stored key columns are kept. A key
    column in the list is refused. "Bound" means after the union with `PlatformRequiredBindingColumns`.
    Add a test case: a natural-key binding keeps its keys after `""`.
40. **D5 reuse and naming.**
    - **Reuse.** The reuse and split rules apply to each schema separately, the table parts included. An existing
      binding that holds any selected printable of an entity receives all the selected printables of that entity.
    - **Reused binding settings.** A reused binding is set to InstallType 0 and key `Id`, and the D5 marks are applied
      to the D5 columns. Stored marks of other columns are kept. Each change is reported in a warning.
    - **Naming.** `<Entity>` is the `SysEntitySchema` name, else the `SysModule.SysModuleEntity` schema name. A
      printable with neither is refused. A same-name binding of another schema is refused, and the message names it.
    - **Live ids.** Stored ids that no longer exist live are named in a warning.
41. **D5 failure handling.**
    - **Created binding.** Any failure after save 1 created the binding deletes it, including save 1's own post-save
      check.
    - **Dependencies.** `SysPackageDependency` is read before and after every save. Any difference is listed in every
      result and failure, and "Nothing was changed." is dropped when the difference is not empty.
    - **Cancellation.** After save 1, cancellation is ignored until save 2 or the cleanup ends.
    - **Post-save check placement.** The check runs in the DB-path commands and in `bind-printable`, not in the
      writer, so committed saves are never replayed.
42. **D5 `SysModule`.** The module row must be bound in the target package or in its dependency closure.
43. **D5 entity mode.** Zero matches is a refusal, and one refused printable refuses the call.
44. **D5 columns.** Add `FileName` to `SysModuleReport`, or state that it is not delivered. Note that the product binds
    with no force marks, and that Q11's force-update marks deviate from that on purpose.
45. **D3.**
    - Float0 maps to plain `decimal`.
    - Binary gets a dedicated binding-path branch. `Resolve` is not changed for binary columns, so process codegen,
      `get-process-signature` and `run-process` are unaffected.
    - Binary columns are excluded from `IsStringLike`.
    - 39 (CompositeObjectList) is refused.
    - A new binary column on the DB path takes the File UId when the designer type is File, else Binary. The map
      default is Binary.
    - The Float0 and Money* change to process models is listed under Behaviour changes.
46. **D2 callers and writer changes.**
    - **Layer.** The union is built in the projection (`BuildBindingSchemaProjection`).
    - **Callers that use the projection:** `create-data-binding-db`, `upsert-data-binding-row-db`,
      `remove-data-binding-row-db` and `WorkplacePlacementService`.
    - **Fixed-list callers:** `EnvironmentPackageDataBinder`, `ObjectRightsPackageBinder`, `LookupRegistrationService`
      and branding. They keep their lists and get only the warning surfacing.
    - **`ApplicationSectionLocalization`.** It calls `SaveSchema` directly and drops `ErrorInfo`; it is listed as out
      of scope.
    - **Writer changes.** `ReadStoredShape` selects `DataValueTypeUId`, and `StoredBindingColumn` carries it.
    - **TC-U-06.** It asserts in the writer or command tests, not in `WorkplacePlacementServiceTests`, whose fake
      bypasses the projection.
47. **D7 sources and grammar.**
    - **Scope.** Also scan the binary `Filter`, or warn when `FilterSettings` is empty and `Filter` is not. A
      caption-form `ReferenceColumn` is a warning.
    - **Resolution base.** `ObjectColumnPath` resolves against the report entity. `ReferenceColumn` and the table-part
      macros resolve against `ObjectId`.
    - **Grammar.** The prefix is 1-2 characters and is valid only on a single-segment path. A reverse segment can
      appear only before the last segment.
48. **D6 editability.** One shared editability check is extracted. It compares Maintainer exactly, as the platform
    does, and fails when the setting is unset. `bind-printable` gates through it.
49. **D8 upload.**
    - **Request.** A single request with `Content-Range 0-(N-1)/N`. It requires forms authentication, and an
      OAuth-only environment is refused with a message and a test case.
    - **Size limit.** The smaller of `MaxBinaryValueBytes` (10 MB) and `FileImportMaxFileSize`, whose value is in MB
      and where 0 means no limit.
    - **Responses.** Classify by `errorInfo.errorCode` in the body:
      - 406: not a valid .docx, or a concurrent upload removed the temporary file; run again;
      - 404: unknown printable, or not MS Word;
      - 405: rejected;
      - HTTP 411: too large, with the limit from the message;
      - 201, or 200 with `success`: success.
50. **D8 download and generate.**
    - **Bounded GET.** `ExecuteGetRequestBoundedAsync` returns only the body, so the format is decided by signature:
      `PK` is .docx, `%PDF` is .pdf, anything else is an error that quotes a bounded prefix.
    - **Re-authentication.** The sentence is corrected to say that the transport's own retry applies.
    - **PDF output.** clio passes the printable's `ConvertInPDF`. A PDF comes back only when a PDF converter package
      is installed.
    - **Report key.** It is validated as `ReportCacheKey_` plus a GUID, then URL-escaped.
    - **Flags.** The ADR states the `Idempotent` and `OpenWorld` flags of all four tools, and a flags row for
      `bind-printable`.
51. **`list-printables` in the CLI.**
    - Add `[Option("entity-name")]`.
    - Update the verb's `HelpText`, its XML doc, and `clio/Command/McpServer/AGENTS.md` (lines 516-518, 543-548).
    - Change the tool's description only: no new args bag, because the tool is otherwise unchanged.
    - TC-U-18 asserts that `--entity-name` filters.
52. **`--printable-id`** is comma-separated (`Separator = ','`). Its MCP type is an array of strings.
53. **MCP prompts.** Update `DataBindingDbPrompt.cs` (lines 49-50, 75, 99) and `DataBindingPrompt.cs` (lines 40, 65)
    in stories 1 and 2.
54. **Long-tail plumbing.** Add `BuildLegacyAliasError` wherever the extension-data bag is listed.
55. **Knowledge.** Update `savebinding-replaces-the-stored-column-marks-and-install-type.md`. Drop "and clio used to
    drop it" from the planned record.
56. **ClioRing.** Add the contract and harness path and the Windows x64 NativeAOT publish, with the exact commands
    and results in the PR.
57. **e2e.**
    - **Ownership.** Story 6 owns every TC-I. The e2e criteria are removed from stories 1-3.
    - **New case.** Add a TC-I for upsert on a binding that holds `File`.
    - **Fixture.** It goes under `clio.mcp.e2e/Assets/`, with a README entry (provenance and SHA-256) and a csproj
      item.
    - **Cleanup sweep.** It lists each object and its prefix field: packages, printables, bindings and
      `SysReportTemplate` rows.
    - **Template fixture tests.** They reference each tool's `ToolName`.
    - **Stands.** The two-stand run is manual and recorded. TeamCity runs one sandbox, and the prerequisites
      (WordReporting, CrtNUI) are stated.
    - **TC-I-08.** It names its column and defining package per stand.
58. **Budget.** TC-U-29 is in the DoD of stories 5 and 7. The guide trigger lines in `[Description]` are clio work.
59. **Traceability.**
    - Spec Acceptance 5 is reworded.
    - The rows for R4 (with TC-U-07) and R14 are fixed.
    - Story 3 AC6-AC7, story 5 AC9 and story 2 AC4 are mapped.
    - Acceptance 1-6 are mapped to TCs.
60. **Small fixes.**
    - **D4.** An option table with MCP names and types.
    - **TC-02.** Name B's primary culture and add a second culture. Record `PackageDataLocalizationManagement`. Reword
      the `Caption` rule to "the row exists".
    - **TC-03's result** is recorded in the test plan, then copied to Jira.
    - **Concurrency.** Concurrent `bind-printable` runs are last-writer-wins.
    - **Hash check.** Assert in TC-I-04 that the download returns exactly the stored bytes.
    - **Message table and limits.** Both are written in story 5, and the timeout behaviour is stated.
    - **New test classes.** They derive from `BaseCommandTests<TOptions>`.
    - **Review file.** An old-to-new numbering map is added.
    - **Spec file name.** It stays `spec-…`: the set was started as a SPEC, and the ADR and stories carry the depth.

## Decisions taken (round 2)

- **Q18.** No new unbind mode. To drop printables from the package, run `delete-data-binding-db` on both
  `SysModuleReport_<Entity>` and `SysModuleReportTable_<Entity>` (it removes only the bindings, never live records),
  then run `bind-printable` with the ids to keep. Install never deletes rows on targets, so removal only stops future
  delivery. The ADR D5 sentence naming `remove-data-binding-row-db` is replaced, the docs state that
  `remove-data-binding-row-db` deletes the live printable, and a test case covers the route.
- **Q19.** Entity mode skips printables bound only in non-editable packages and names them in a warning; such a
  printable is bound only when named by `--printable-id`, under the D6 collision rules. Zero matches, or every match
  skipped, is a refusal that names the skipped ids.

## Applied (round 2)

On 2026-12-09, items 37-60 and Q18-Q19 were folded into the spec, the ADR, the stories and the test plan. Notes:

- **Item 44.** The product's own `SysModuleReport_*` bindings are not uniform. The section printables (Contract,
  Invoice) set no force marks, Quotation marks only `SysModule`, and other product bindings force-update almost every
  column. Every one of them binds `FileName`. The ADR says so.
- **Item 59.** It cited story ACs in the old numbering; the traceability was rebuilt on the current story ACs instead.
- **Item 60.** Command test classes derive from `BaseCommandTests<TOptions>`; other new test classes carry the `Unit`
  category and the `Module` property.
- **Choices made while applying:**
  - the MCP type of `force-update-columns` is an array of strings, and an empty array clears every mark;
  - `bind-printable` and `upload-printable-template` are `Idempotent=true`, download and generate are
    `Idempotent=false` (they refuse an existing file), and all four are `OpenWorld=false`;
  - TC-I-09 also covers `remove-data-binding-row-db`;
  - TC-I-08 states its column-selection rule; the per-stand column is recorded at implementation.

