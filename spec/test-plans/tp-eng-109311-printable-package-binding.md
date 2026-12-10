# Test plan: Package data binding of an MS Word printable (ENG-109311), clio side

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md)

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md)

**Scope.** This plan covers clio. The guide's tests (`WordPrintableGuidanceTests`) live in the clio-knowledge PR.

**Test style.**
- Every test uses AAA, a `because` on every assertion, and a `[Description]` with no ticket number.
- New test classes derive from `BaseCommandTests<TOptions>`, or carry the `Unit` category and the `Module` property.
- Classes marked *new* are proposals. Method names are fixed when the tests are written.

## Unit (clio.tests)

**Run.** `clio/Common/ServiceUrlBuilder.cs` and the application client change, so the full unit suite runs:

```shell
dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit"
```

Run it on every target framework of `clio.tests`.

| ID | R | What | Test class |
|---|---|---|---|
| TC-U-01 | R4 | **Runtime type map.** One row per runtime code 0-50, following ADR D3. 23, 24 and 39 are refused with a named reason, and every unsupported code throws. | `SchemaTestFixture` |
| TC-U-02 | R4 | **Value types.** <ul><li>`Resolve` maps Float0, Money0, Money1 and Money3 to plain `decimal`, and `ConvertValue` converts them.</li><li>Binary and File take the dedicated binding-path branch and become a base64 string.</li><li>Binary and File are not string-like (`IsStringLike` is false).</li></ul> | `SchemaTestFixture`, `CreateDataBindingCommandTests` |
| TC-U-03 | R4 | **Template mode** skips an unsupported column with a warning that names it. An explicit `--values` that names an unsupported column still fails. | `CreateDataBindingCommandTests` |
| TC-U-04 | R4 | **Local binary values.** The type UId comes from the designer schema (File, Binary or ImageContent). The value is read from a file inside `--workspace-path` and written as base64. A path outside the workspace, or a missing file, is refused and named. `--from-environment` copies a stored `File` value. | `CreateDataBindingCommandTests`, `CreateDataBindingFromEnvironmentTests` |
| TC-U-05 | R1 | **DB column set.** The projection (`BuildBindingSchemaProjection`) builds the stored set (by UId, ungated), plus the requested set, plus `PlatformRequiredBindingColumns`. `ReadStoredShape` reads `DataValueTypeUId`, and `StoredBindingColumn` carries it. A re-save with no rows and a display read without `File` still sends `File`. A stored column of an unsupported type passes through. A stored column that the schema lost is dropped, with a warning. | `DataBindingDbCommandTests`, `PackageDataBindingWriterReSaveTests` |
| TC-U-06 | R1 | **Existing callers on a binding that holds `File`.** <ul><li>The projection callers (`create-data-binding-db`, upsert and remove row, workplace placement) keep `File` on every re-save. This is asserted in the command or writer tests, not in `WorkplacePlacementServiceTests`, whose fake bypasses the projection.</li><li>The fixed-list callers (`EnvironmentPackageDataBinder`, `ObjectRightsPackageBinder`, `LookupRegistrationService`, branding) keep their lists and surface a platform warning.</li></ul> | `DataBindingDbCommandTests`, `PackageDataBindingWriterReSaveTests`, `EnvironmentPackageDataBinderTests` |
| TC-U-07 | R1, R4 | **DB type UId.** A stored column takes its stored type UId, with no designer read. A new binary column takes the File UId when the designer type is File, else Binary, the map default. | `PackageDataBindingWriterReSaveTests` |
| TC-U-08 | R2 | **Post-save re-read.** A requested column that is missing after the save fails the call with "saved, but column X is not stored". The check runs in the DB-path command, and the writer does not replay the committed save. | `DataBindingDbCommandTests` |
| TC-U-09 | R2 | **Platform warnings.** A response with `Success=true` and `ErrorInfo.Message` produces a warning with that text. | `PackageDataBindingWriterReSaveTests` |
| TC-U-10 | R3 | **`read-data-binding-db`** lists the stored columns. A binary value is shown as `<binary, N bytes>` from the snapshot reader, and no content is printed. | `DataBindingDbCommandTests` |
| TC-U-11 | R3 | **Binary values on the DB path.** <ul><li>`null` for an existing row is accepted, and the column is projected into the binding.</li><li>An upsert of `File: null` sends no `File` item in the UpdateQuery; a create sends none in the Insert.</li><li>A non-null binary value in `--rows` or `--values` is refused, with a pointer to `upload-printable-template`.</li></ul> | `DataBindingDbCommandTests` |
| TC-U-12 | R5 | **`--force-update-columns` on both commands:** <ul><li>sets the marks;</li><li>replaces the stored marks;</li><li>`""` clears all marks;</li><li>each cleared mark produces a warning that lists it;</li><li>a natural-key binding keeps its key columns after `""`;</li><li>a key column in the list is refused;</li><li>listing a column that is not bound after the union with `PlatformRequiredBindingColumns` is an error;</li><li>omitting the option keeps the stored marks. On the local path, the stored marks are read from the existing descriptor.</li></ul> | `DataBindingDbCommandTests`, `CreateDataBindingCommandTests` |
| TC-U-13 | R6 | **`--refresh`** sends the stored shape and the live ids, and accepts `--force-update-columns`. It is refused, with nothing sent, in five cases: <ul><li>the binding is unknown;</li><li>`--rows` is given;</li><li>`--schema` is different;</li><li>the id list is empty;</li><li>no bound row is live.</li></ul> When some bound rows are no longer live, each dropped id produces a warning. | `DataBindingDbCommandTests` |
| TC-U-14 | R7 | **`KnownRoute`s.** The four new routes resolve with the `0/` prefix and with the .NET Core prefix, and their numbers continue the sequence. A non-GUID printable or record id is refused before the request is built. A report key that is not `ReportCacheKey_` plus a GUID is refused, and a valid one is URL-escaped. | `ServiceUrlBuilderCommandTests` (`clio.tests/Common/ServiceUrlBuilder.cs`) |
| TC-U-15 | R7 | **Upload.** <ul><li>One request carries the query parameters of ADR D8 and `Content-Range: bytes 0-(N-1)/N`.</li><li>An environment without forms authentication (OAuth only) is refused before any request.</li><li>The size limit is the smaller of `MaxBinaryValueBytes` and `FileImportMaxFileSize` (in MB; 0 means no limit). A larger file, a non-.docx file or a missing file is refused before any request.</li><li>`errorInfo.errorCode` 406, 404 and 405 in the body of an HTTP 500, and HTTP 411 (with the limit from the message), produce the clio messages of ADR D8.</li><li>HTTP 201, or HTTP 200 with `success`, is success.</li></ul> | *new* `UploadPrintableTemplateCommandTests` |
| TC-U-16 | R7 | **Download.** <ul><li>The file is written to the destination path.</li><li>An existing destination, or a missing directory, is refused before any request.</li><li>A response without the `PK` signature, such as an HTML login page, is refused with a bounded prefix quoted, and leaves no file behind.</li><li>An empty template is an error that names the printable.</li><li>The output holds the size and the SHA-256, never the content.</li></ul> | *new* `DownloadPrintableTemplateCommandTests` |
| TC-U-17 | R7 | **Generate.** <ul><li>`CreateReport`, then `GetReportFile` with its key, in one session.</li><li>`CreateReport` receives the printable's `ConvertInPDF`.</li><li>The report key is validated as `ReportCacheKey_` plus a GUID before `GetReportFile`.</li><li>`GetReportFile` is never retried.</li><li>An empty `templateId` is refused.</li><li>The format is decided by signature: `PK` gives .docx, `%PDF` gives .pdf, and anything else is an error that quotes a bounded prefix.</li><li>The same path rules as download apply.</li></ul> | *new* `GeneratePrintableCommandTests` |
| TC-U-18 | R8 | **`list-printables` in the CLI.** The verb is registered and no longer hidden. `--entity-name` parses and filters the printables. The MCP tool's output is unchanged. | `ListPrintablesCommandTests` |
| TC-U-19 | R10 | **Bindings.** <ul><li>`bind-printable` saves `SysModuleReport_<Entity>`, then `SysModuleReportTable_<Entity>`, with the columns and force marks of ADR D5 and InstallType 0.</li><li>`FileName` and `MacrosList` are bound and force-updated. `CreatedBy` and `ModifiedBy` are never bound.</li><li>`<Entity>` is the `SysEntitySchema` name, else the module entity's; a printable with neither is refused.</li><li>A same-name binding of another schema is refused and named.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-20 | R10 | **Selection.** <ul><li>Entity mode matches `SysEntitySchema` or `SysModule.SysModuleEntity` (Contract shape), MS Word only.</li><li>Entity mode skips a printable bound only in non-editable packages and names it in a warning.</li><li>Zero matches, or every match skipped, is refused, naming the skipped ids.</li><li>`--printable-id` and `--entity-name` are exclusive, and one of them is required.</li><li>`--printable-id` takes a comma-separated list in the CLI and an array of strings in MCP.</li><li>A missing id, a printable of another type, or an empty template refuses the whole call and is named.</li><li>Ids from two entities produce two binding pairs.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-21 | R10 | **Membership.** <ul><li>A re-run sends the stored ids plus the new ones, and a new table part is bound.</li><li>Reuse is decided per schema, the table parts included: a printable already in another binding of the target package is saved through that binding, and so are its table parts.</li><li>Printables split across two existing bindings of one schema are refused, naming both.</li><li>A reused binding is reset to InstallType 0, key `Id` and the D5 marks; the other columns' marks are kept, and each change is a warning.</li><li>Stored ids that no longer exist live are named in a warning.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-22 | R11 | **Collisions.** <ul><li>Editability goes through the shared check (TC-U-31).</li><li>A row in another editable package is refused, naming that package.</li><li>A row only in non-editable packages, named by `--printable-id`, with the dependency in place, is allowed and surfaces the platform warning.</li><li>Without the dependency it is refused, naming the missing packages.</li><li>A non-editable target is refused before any save.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-23 | R12 | **`metaPath` parser.** <ul><li>Plain and dotted segments.</li><li>A prefix of one or two characters (`=`, `>`, `<`, `*`) on a single-segment path; on a multi-segment path it is a named warning.</li><li>Reverse segments before the last segment, with the third UId resolved against the left schema; a reverse segment in the last position is a named warning.</li><li>`subFilters`.</li><li>`MacrosList` when `MacrosSettings` is empty.</li><li>The resolution base per field: the report's macros and `ObjectColumnPath` against the report entity; `ReferenceColumn`, the table-part macros and `FilterSettings` against `ObjectId`.</li><li>Another malformed entry produces a named warning.</li></ul> | *new* `PrintableColumnReferenceReaderTests` |
| TC-U-24 | R12 | **Column check.** <ul><li>A schema or column outside the closure is an error, and no save is sent. This covers the report entity, the `SysModule` entity, the macros, the table-part references, `FilterSettings` and the bound columns.</li><li>A UId that does not resolve is a warning.</li><li>A caption-form `ReferenceColumn` is a warning.</li><li>A binary `Filter` with empty `FilterSettings` is a warning.</li><li>A filter lookup value that no package binds is a warning.</li><li>Designer reads are cached per call.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-25 | R13 | **Pre-checks and dependencies.** <ul><li>A non-null `SysModule` row that is not bound in the target package or its dependency closure is refused before any save, naming the module.</li><li>`AutoAddPackageDependenciesValidateException` is reported as a refusal with its dependency list.</li><li>`SysPackageDependency` is read before and after every save, and the difference is listed in the result.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-26 | R13 | **Failure part-way.** <ul><li>Save 1's own post-save check fails after save 1 created the binding: the binding is deleted.</li><li>The second save fails after the first binding was created: the first binding is deleted.</li><li>The first binding existed before: it is kept, and the message names the state.</li><li>The delete fails too: the message names both failures and `delete-data-binding-db`.</li><li>Each failure lists the dependency difference. "Nothing was changed." appears only when no save ran and the difference is empty.</li><li>A cancellation after save 1 is ignored until save 2 or the cleanup ends.</li></ul> | *new* `BindPrintableCommandTests` |
| TC-U-27 | R13 | **Post-check.** It runs in the command, not in the writer. A missing `File`, an unbound table part or a hash mismatch fails the call, and the mismatch message says "the template changed during the run". The result envelope and the message lead sentences match the message table. | *new* `BindPrintableCommandTests` |
| TC-U-28 | R14 | **MCP surface** of every new and changed tool: <ul><li>contract;</li><li>`CanonicalToolNames`;</li><li>facts entry with its effect and host paths (ADR D8);</li><li>long-tail placement;</li><li>flags: `ReadOnly`, `Destructive`, `Idempotent` and `OpenWorld` as in ADR D5 and D8;</li><li>`[McpToolExecution]`;</li><li>extension-data bag with the `BuildLegacyAliasError` check;</li><li>passthrough classification;</li><li>environment-aware mapping;</li><li>redaction.</li></ul> | `*ToolTests`, `McpToolFactsCoverageTests`, `McpToolFactsSurfaceTests`, `DurableInvocationGateCompletenessTests` |
| TC-U-29 | R14 | **Tool-surface budget.** The object index is re-pinned. The line index stays under its ceiling after the four new tools and the guide trigger lines in their `[Description]`s, with the swaps named in the test comment. | `ToolContractPayloadBudgetTests` |
| TC-U-30 | R4 | **Process-model regression.** <ul><li>`Resolve` is unchanged for Binary and File.</li><li>Float0 resolves to `decimal`.</li><li>`generate-process-model` and `get-process-signature` output for Float0, Money0, Money1 and Money3 parameters is `decimal`, as listed in the ADR Consequences; every other type is unchanged.</li></ul> | `SchemaTestFixture`, `ProcessModelWriterTests`, `GetProcessSignatureToolTests` |
| TC-U-31 | R11 | **Shared editability check.** <ul><li>Editable means a Maintainer equal to the `Maintainer` setting and InstallType 0.</li><li>Maintainer is compared exactly, as the platform does: a value that differs only by case or surrounding spaces is not editable.</li><li>An unset `Maintainer` setting fails the check.</li></ul> | *new* `PackageEditabilityCheckTests` |

## E2E (clio.mcp.e2e, category `McpE2E.Sandbox`)

**Ownership.** Story 6 owns every TC-I. Stories 1-3 and 5 carry no e2e criteria.

**Stands.**
- Every case runs on two stands: a .NET Framework stand and a .NET 10 stand (addresses in Jira). The
  two-stand run is manual and recorded under Results.
- TeamCity runs the cases on one sandbox stand.
- Prerequisites on every stand: WordReporting and CrtNUI are installed.

**Destructive opt-in.** The cases are destructive, so they need `McpE2E:AllowDestructiveMcpTests=true`, and they run
sequentially, because a template upload clears the platform's temporary upload rows globally.

**Fixtures.**
- The fixture classes are `DataBindingDbToolE2ETests` and `DataBindingToolE2ETests` (extended), plus the new
  `BindPrintableToolE2ETests` and `PrintableTemplateToolE2ETests`.
- Each fixture references the `ToolName` constant of every tool it covers, not a string literal.
- Each case creates its own probe package with `create-package --dependencies` (named per case) and its own probe
  printable on `Contact`.
- The .docx fixture is committed under `clio.mcp.e2e/Assets/`, with an entry in `clio.mcp.e2e/Assets/README.md`
  (provenance and SHA-256) and a `None` item with `CopyToOutputDirectory` in `clio.mcp.e2e.csproj`.

**Cleanup.**
- A `finally` block deletes the case's bindings, template rows, printables and packages.
- At fixture start, a sweep deletes leftovers by the `UsrE2EPrintable` prefix, in this order:

  | Object | Prefix field |
  |---|---|
  | Bindings | `SysPackageSchemaData.Name`, or the binding's package is a swept package |
  | `SysReportTemplate` rows | `ReportId` of a swept printable (the table has no name column) |
  | Printables | `SysModuleReport.Caption`; their `SysModuleReportTable` rows go with them |
  | Packages | `SysPackage.Name` |

| ID | R | Fixture | What |
|---|---|---|---|
| TC-I-01 | R1, R3 | `DataBindingDbToolE2ETests` | Bind a probe printable's `File` with `create-data-binding-db` (the row named with `null`), then re-save with no rows. `read-data-binding-db` still lists `File` with a non-zero size. |
| TC-I-02 | R5, R6 | `DataBindingDbToolE2ETests` | Mark `File` with `--force-update-columns` and upload another template, then run `--refresh`. The snapshot hash becomes the new template's, and `ModifiedOn` advances (compared at full precision). `--refresh` on an unknown name is refused. |
| TC-I-03 | R4, R5 | `DataBindingToolE2ETests` | Local `create-data-binding`: force marks and a binary value from a workspace file. `descriptor.json` holds the marks and the File type UId, and `data.json` holds the base64. |
| TC-I-04 | R7 | `PrintableTemplateToolE2ETests` | Upload the fixture .docx, then download it. The download returns exactly the stored bytes: its length and SHA-256 equal the uploaded file's. Downloading to an existing path is refused. |
| TC-I-05 | R7 | `PrintableTemplateToolE2ETests` | Generate a report for one record of a printable with `ConvertInPDF=false`. A non-empty file with the `PK` header is written. |
| TC-I-06 | R10, R13 | `BindPrintableToolE2ETests` | `bind-printable` on a printable with one table part, into a probe package that depends on `CrtBase` and the printable's entity package. Both bindings exist, `File` is stored, the table part is bound and the post-check passes. A second run after adding a table part binds it. |
| TC-I-07 | R11 | `BindPrintableToolE2ETests` | `bind-printable` for a printable already bound in another editable probe package is refused and names that package. Neither package changes. |
| TC-I-08 | R12 | `BindPrintableToolE2ETests` | The probe printable's `MacrosSettings` references a column whose defining package the probe package does not depend on. `bind-printable` fails, names the column and the package, and no binding is created. See the column rule below. |
| TC-I-09 | R1, R3 | `DataBindingDbToolE2ETests` | A binding holds two probe printables with `File`. `upsert-data-binding-row-db` changes a non-binary column of the first: the binding still lists `File` with a non-zero size, and the live template's SHA-256 is unchanged. `remove-data-binding-row-db` on the second keeps `File` for the first, and the second printable's live row is gone, as the tool does. |
| TC-I-10 | R10 | `BindPrintableToolE2ETests` | The Q18 removal route. `bind-printable` binds two probe printables of `Contact`. `delete-data-binding-db` runs on `SysModuleReport_Contact` and `SysModuleReportTable_Contact`, then `bind-printable` runs with the id to keep. Only that printable and its table parts are bound, and the removed printable still exists live. |

**TC-I-08 column rule.** The column is an own column of `Contact` (the entity designer's per-package read marks it own)
whose defining package is outside the probe package's dependency closure. It is an existing product column, so no
schema publish is needed and the case stays in the Sandbox tier. The fixture reads the column and its package on the
stand, and the values are recorded here:

| Stand | Column | Defining package |
|---|---|---|
| .NET Framework stand | `Completeness` (UId 60367403-6019-4d03-971d-169a5ec27542) | `Completeness` |
| .NET 10 stand | `Completeness` (UId 60367403-6019-4d03-971d-169a5ec27542) | `Completeness` |

## Spike (story 4; on the .NET Framework stand, before story 5)

**Method.**
- The spike sends raw `SaveSchema` payloads through `call-service`, as the Q6 spikes did, so it needs no story 1-2
  code.
- Before the spike, the original Contract template is downloaded, so that it can be restored.
- Each install target is simulated on the .NET Framework stand: export, delete the package, then install a copy with a newer
  `ModifiedOnUtc`.

| ID | What | Expected | Result (2026-12-09) |
|---|---|---|---|
| SP-01 | Bind a product printable (Contract) in a user package that depends on its product package, with `File` and `MacrosSettings` force-updated. Install it on a simulated target. | The target's printable has the user package's template | Pass. Before the install the live template was the product's. After it, the template was the user package's, byte for byte. |
| SP-02 | After SP-01, re-install the product package, with the product binding's `ModifiedOnUtc` bumped in the product archive | Record which template wins | The user package's template wins. The install log shows the product binding installed; the template did not change. |
| SP-03 | `UseParallelSchemaDataInstallation` is a config appSetting, off by default. If the stand's config can be changed, repeat SP-01 with it on. | Record which template wins, or record the case as unmeasured | Unmeasured: the stand's config was not changed. ADR D6 gives the source reasoning. |

The results are recorded in ADR D6 before story 5 starts. If the user's values do not win, D6 is revised and re-agreed
first. Afterwards the probe packages are removed and the printables are restored.

## Manual (Jira; TC-0X blocks go to Jira after approval)

**Setup.**
- Each case runs on a pair of environments of the same product and version: a source A and a target B. It runs on both
  stands' platforms.
- Archives are named after the package code. Every re-install carries a newer `ModifiedOnUtc`.
- A binding is never tested by re-installing it on its own source.
- The record used for generation is created on B with the same field values as on A.
- Documents are compared by the normalized text of `word/document.xml`.

| ID | R | What | Expected |
|---|---|---|---|
| TC-01 | R10, R13 | On A, build a printable with a table part, run `bind-printable` and export. Install on a clean B, then generate for the same record data. | B has the printable with its template and its table part. The documents match. |
| TC-02 | R10 | B's primary culture is en-US, and B has a second active culture. Record the state of the `PackageDataLocalizationManagement` feature on B. On B, change the caption in both cultures. On A, change the template, a field and the table part's object column, re-run `bind-printable` and export. Re-install on B. | B has A's new template, fields and table part. The en-US caption edited on B is kept, because the row exists. The second culture's caption is recorded. |
| TC-03 | R11 | On A, bind the Contract printable into a user package that depends on the product package, naming it by `--printable-id`. Install on B. | B's Contract printable uses the user package's template, as SP-01 measured. |

## Results

The two-stand run and the manual cases are recorded here, then copied to Jira.

| Case | .NET Framework stand | .NET 10 stand |
|---|---|---|
| SP-01 to SP-03 | run on 2026-12-09; see Spike | not part of the spike |
| TC-I-01 to TC-I-10 | green on 2026-12-09 (10 of 10); see below | green on 2026-12-10 (10 of 10); see below |
| TC-01 | passed as source A, with the .NET 10 stand as B (2026-12-10) | passed as source A, with the .NET Framework stand as B (2026-12-10) |
| TC-02 | passed as source A, with the .NET 10 stand as B (2026-12-10) | passed as source A, with the .NET Framework stand as B (2026-12-10) |
| TC-03 | passed as B, with a second .NET 10 stand as source A (2026-12-10) | not run: the first .NET 10 stand has no printables; the reverse direction is not run (see below) |

**E2E run of story 6** (.NET Framework stand, 2026-12-09).
- **Prerequisites.** WordReporting and CrtNUI are installed. The fixtures now check both and skip when either is
  missing.
- **Result.** TC-I-01 to TC-I-10 passed, 10 of 10, in about 15 minutes. Removing a probe package takes about 36 s,
  most of the run.
- **Defect found and fixed.** TC-I-03 failed on the first run: the local `create-data-binding` declared
  `SysModuleReport.File` as Binary, with the warning that the designer type could not be read.
  - Cause: on the local path the File/Binary resolver called the entity designer with an empty package UId, and the
    stand answers that call with HTTP 400.
  - Fix: without a package, the resolver reads the schema in the package of one of its `SysSchema` layers. The designer
    lists every layer's columns in any package context.
  - With the fix, the descriptor holds the File type, and TC-I-03 passes.
- **OData filters.** A lookup is filtered through its navigation path (`SysPackage/Id`, `SysModuleReport/Id`). The raw
  `...Id` property is accepted in select and create only. `SysReportTemplate.ReportId` is a plain Guid column.
- **Cleanup.** The cleanup and the prefix sweep left no `UsrE2EPrintable` package, printable, binding or template row.

**E2E run of story 6** (.NET 10 stand, 2026-12-10).
- **Prerequisites.** WordReporting and CrtNUI 7.8.0 are installed.
- **Runtime.** The stand reports `frameworkKind` Net and `frameworkDescription` .NET 8.0.34, not .NET 10.
- **Result.** TC-I-01 to TC-I-10 passed, 10 of 10, in about 6 minutes. The cleanup and the prefix sweep left nothing.

**Manual cases of story 6** (2026-12-10).
- **The pair departs from the setup.** No two stands of the same product and version were available, so each case ran
  across the two platforms. The .NET Framework stand runs core 10.3.1363 and has the contract packages. The .NET 10
  stand runs core 10.1.38 and has 174 packages, none of them for contracts, and no printable at all.
- **Probe.** Each case used a probe package that depends on `CrtBase`, and a probe printable of `Contact` with one table
  part. The table part lists activities by `Activity.Contact` and is stored with column UIds, as the printable designer
  saves them. Archives came from `pull-pkg` and were installed with `push-pkg`. A re-install moved the descriptor's
  `ModifiedOnUtc` forward by one hour.
- **TC-01, both directions: passed.**
  - B had the printable and its table part after the install.
  - B's template was A's, byte for byte.
  - A document generated on B, for a contact with the same values, had the same `word/document.xml` text as on A.
- **TC-02, both directions: passed.**
  - B, .NET Framework stand: primary culture en-US; active cultures ru-RU, en-US, ar-SA and he-IL.
  - B, .NET 10 stand: primary culture en-US; active cultures ru-RU and en-US.
  - Neither B has a `Feature` row for `PackageDataLocalizationManagement` (the platform default).
  - On B, the caption was changed in en-US and ru-RU. On A, the template, the fields and the table part's object column
    (from `Id` to `Owner`) were changed and `bind-printable` was re-run. Then the package was re-installed on B.
  - B got A's new template, fields and object column. B kept its en-US caption, because the row exists. The ru-RU
    caption was also kept: `edited on B ru-RU`.
- **Cleanup of an installed package.** The platform refuses to delete a package installed from an archive
  ("installed from the file archive"). Only cliogate (`unlock-package`) resets the install type; a direct DataService
  update of `SysPackage` is refused with a SecurityException.
  - The .NET 10 stand had no cliogate, so the first TC-01 run left its probe package there.
  - With the user's approval, cliogate was installed there with `install-gate` (`cliogate_netcore` 2.0.0.54). The
    leftover was unlocked and deleted, TC-02 ran with that stand as B, and cliogate was then unlocked and deleted.
  - Deleting the package does not delete its data. The admin operation `CanUseLoggerDashboard` and its grant to System
    administrators, created by that install, stay on the stand.
- **TC-03: passed (2026-12-10), .NET 10 -> .NET Framework.** The first .NET 10 stand has no Contract printable, so
  source A was a second .NET 10 stand, and B was the .NET Framework stand. clio was built at 5e8fa6cac (Release,
  net10.0).
  - Both stands have the same product data: the Contract printable `ac39a15e-333b-9e8e-625a-8cae7dcb5304`, bound in
    `CoreContracts` and `CrtOrderContractMgmtApp`, with the table part `Product in contract` and the same template
    bytes.
  - A's template could not tell the install apart, so B's template was first replaced with a marker document. A's
    printable was not changed.
  - On A, a disposable package was created with dependencies `CoreContracts` and `CrtOrderContractMgmtApp`.
    `bind-printable --printable-id` exited 0: one printable with one table part, no dependency added. The environment
    warned that the table part is also bound in `CrtOrderContractMgmtApp`.
  - The exported package carried A's template in `SysModuleReport_Contract` (File force-updated, install type 0).
    `push-pkg` on B exited 0.
  - Result: B's Contract printable holds the user package's template, not the marker. B's printable row (apart from
    File and `ModifiedOn`), its table part and the product bindings are unchanged; the install added only the user
    package's two bindings.
  - Cleanup: the package was deleted on both stands, and B's template was restored to its backup (same SHA-256).
  - **Not run: .NET Framework -> .NET 10.** Removing an archive-installed package on a .NET stand needs cliogate, and
    cliogate is not approved for the second .NET 10 stand.

**Stand checks of stories 1-3** (.NET Framework stand, 2026-12-09). The branch's own commands, run against the Contract
printable. The original template was restored afterwards.
- **Upload.**
  - The first runs failed: the platform answered `errorCode` 405 for every template, including the product's own.
  - Cause: `parentColumnValue` held the printable id, and `additionalParams` was missing. The fix is in ADR D8.
  - After the fix, the template downloaded back was byte-identical.
  - One request with `Content-Range: bytes 0-(N-1)/N` is accepted, also for a 9.0 MB template.
- **Generate.** The Contract printable gives a .docx in about 3 s.
- **Unknown printable id.**
  - `download-printable-template`: the platform answers with an empty body, and the bounded GET does not expose the
    status. clio therefore reports an empty template, not an unknown printable. This is open.
  - `generate-printable`: reports that the printable does not exist or is not readable.
- **Binary sizes.**
  - On this stand `FileImportMaxFileSize` is 300 MB, so clio's 10 MB cap is the limit that applies.
  - A 9.0 MB template (9,458,141 bytes) took:
    - upload 4.4 s;
    - download 2.9 s;
    - generate 4.4 s;
    - a `SaveSchema` that binds it, 3.1 s;
    - `read-data-binding-db`, 6.1 s, at a peak working set of 264 MB for the clio process.
  - All of these are under the 60 s MCP budget. Templates over 10 MB were not sent: clio refuses them before any
    request.
- **Row bound in another package.** A `SaveSchema` in a second package for a row that is already bound answers
  `success: true`. Its `errorInfo.message` names the other binding and package, as D2 states.

**Unit coverage check** (2026-12-10). Every TC-U case was checked against the tests on the branch. All of them have
tests. The bullets below have no unit test of their own:
- TC-U-04: an ImageContent column takes its type from runtime type 14, not from the designer; the test asserts the
  ImageContent UId and that no designer read is made.
- TC-U-06: the workplace placement caller has no test of its own for a stored `File`. It saves through
  `IDataBindingDbService.CreateBinding`, the path of `create-data-binding-db`, whose stored-`File` test covers it. `ObjectRightsPackageBinder` and
  `LookupRegistrationService` have no platform-warning test; the warning is read in the shared writer, which is tested
  (TC-U-09).
- TC-U-12: the natural key kept after `""` and the union with the platform-required columns are tested on
  `create-data-binding-db` only.
- TC-U-15: the `Content-Range` header is set inside creatio.client's `UploadImageAsync`, which clio does not wrap, so
  no unit test can see it. The stand check of stories 1-3 shows it accepted, also for a 9.0 MB template.
- TC-U-28: the contract and `CanonicalToolNames` membership of the new tools are covered by the reflective MCP surface
  tests (facts coverage, contract catalog), not by tool-specific tests.
- TC-U-29: the object index needed no re-pin; it stays under its ceiling. The line-index swaps are recorded in
  `ToolContractPayloadBudgetTests`.

## Traceability

| R | AC (stories) | TC |
|---|---|---|
| R1 | 1: AC1, AC2 | U-05, U-06, U-07, I-01, I-09 |
| R2 | 1: AC3 | U-08, U-09 |
| R3 | 1: AC4, AC5 | U-10, U-11, I-01, I-09 |
| R4 | 1: AC1 (stored type UId), AC6-AC8 | U-01-U-04, U-07, U-30, I-03 |
| R5 | 2: AC1 | U-12, I-02, I-03 |
| R6 | 2: AC2, AC3 | U-13, I-02 |
| R7 | 3: AC1-AC4 | U-14-U-17, I-04, I-05 |
| R8 | 3: AC5 | U-18 |
| R9 | 4: AC1-AC3 | SP-01-SP-03 |
| R10 | 5: AC1-AC3, AC10 | U-19-U-21, I-06, I-10, TC-01, TC-02 |
| R11 | 5: AC4 | U-22, U-31, I-07, TC-03 |
| R12 | 5: AC5 | U-23, U-24, I-08 |
| R13 | 5: AC6-AC8 | U-25-U-27, I-06 |
| R14 | 1, 2: DoD (MCP plumbing, prompts); 3: AC6; 5: AC9; 7: AC3 | U-28, U-29 |
| R15 | 6: AC1-AC4 | I-01-I-10 on both stands, TC-01-TC-03 |
| R16 | 7: AC1, AC2, AC4, AC5 | review of the docs and the PR statements |

| Spec acceptance | TC |
|---|---|
| 1. Clean install | TC-01, I-06 |
| 2. Re-install | TC-02 |
| 3. Stored template | U-04, U-10, I-01, TC-01 |
| 4. Refresh | U-13, I-02, I-06, TC-02 |
| 5. Test coverage | this table and the one above |
| 6. Guidance | `WordPrintableGuidanceTests` (clio-knowledge PR, story 7 AC4) |

## Not covered

- `call-service` binary bodies.
- FastReport and DevExpress printables.
- ClioRing behaviour. `ClioRing.Tests`, the Ring contract and harness path, and the Windows x64 NativeAOT publish run
  once for the additive catalog entries (story 7).
