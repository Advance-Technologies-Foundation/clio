# SPEC: Package data binding of an MS Word printable (ENG-109311)

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts,
template file) (Story)

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md)

**Review**: [review-eng-109311-printable-package-binding-2026-12-09.md](../reviews/review-eng-109311-printable-package-binding-2026-12-09.md)

**Stories**:
- [1](../stories/story-eng-109311-printable-package-binding-1.md): binary columns, platform warnings and the runtime
  type map;
- [2](../stories/story-eng-109311-printable-package-binding-2.md): force-update marks and refresh;
- [3](../stories/story-eng-109311-printable-package-binding-3.md): template tools and `list-printables` in the CLI;
- [4](../stories/story-eng-109311-printable-package-binding-4.md): the install-order spike;
- [5](../stories/story-eng-109311-printable-package-binding-5.md): `bind-printable`;
- [6](../stories/story-eng-109311-printable-package-binding-6.md): e2e and manual cases on two stands;
- [7](../stories/story-eng-109311-printable-package-binding-7.md): docs, knowledge and change-summary statements.

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: decided.
- **Decisions.** The task owner decided Q1-Q19 on 2026-12-09:
  - Q1-Q5 after a source study of clio, the core platform and the configuration packages;
  - Q6: the three stand spikes;
  - Q7 and Q8;
  - Q9-Q17 after an adversarial review of this set;
  - Q18 and Q19 after the second review round.
- **Open premise.** The D6 premise is measured in story 4.
- **Research notes.** They stay outside this repository. This file, the ADR and the review carry every decision.
- **File name.** The set was started as a SPEC and keeps the `spec-` name; the ADR and the stories carry the depth.

> **Two PRs.**
> - **clio:** stories 1-7.
> - **clio-knowledge:** `word-printable` and `data-bindings`, with their tests.
>
> The usual merge order is the clio PR, then the knowledge PR, before the clio release. If `word-printable` has to be
> split, knowledge goes first (ADR D11). Humans merge.

## Problem

**What a printable is.** A printable is a `SysModuleReport` row plus its `SysModuleReportTable` rows (the table parts).
- The .docx template is in the binary column `File`, and its file name in `FileName`.
- The field list is in `MacrosSettings`, or in `MacrosList` when `MacrosSettings` is empty.

Neither the printable designer nor the template upload adds anything to a package, so a printable can be shipped only
through a package data binding. clio cannot make that binding today. The guidance sends the agent to a person, who
builds it in the Configuration section.

**Measured causes.**
1. **`create-data-binding-db` drops `File` silently.** It builds the column set from the display read, which never
   returns binary columns. Every save and re-save therefore drops `File` and still prints "Done". Reproduced on
   2026-12-09 on a build of `master`.
2. **No public per-column force update.** A target that already has the row takes none of the changes.
3. **No single operation for a printable.** Nothing binds a printable together with its table parts. Nothing handles
   the platform's validation rules:
   - an unbound lookup fails the save;
   - one row in two bindings of the same package fails the save;
   - the platform's warnings are dropped by clio.
4. **No refresh.** A template upload does not change the binding's snapshot.
5. **No dependency check.** The column UIds that the field lists use are not checked against the package's
   dependencies.
6. **Supporting gaps.**
   - No tool uploads or downloads a template, or generates a report.
   - `list-printables`, the only source of printable ids, is hidden from the CLI.
   - The runtime type map is shifted against the platform enum. For example, `Contact.Photo` cannot be bound, and
     `Opportunity.Budget` is written as a string.

## Users and use cases

**Users**: a developer, or an agent acting for one, who builds MS Word printables with clio (MCP or CLI) and ships them
in a package.

**Use cases**:
- the first delivery to a clean environment;
- re-delivery of a changed template, field list or table part to an environment that already has the printable;
- shipping a customized product printable in the developer's own package;
- dropping a printable from the package, so that it is no longer delivered.

**Out of scope**:
- FastReport and DevExpress printables;
- designing the printable;
- a generic composite binder;
- an unbind mode for `bind-printable` (removal uses `delete-data-binding-db`, ADR D5);
- moving a binding between packages;
- removing a printable from targets (install never deletes rows);
- a printable created separately on the target under another Id;
- `call-service` binary bodies;
- `ApplicationSectionLocalization`, which saves bindings without the projection.

## Requirements

| # | Requirement | ADR | Story |
|---|---|---|---|
| R1 | **The DB path keeps every stored column.** The projection builds the column set as the union of the stored columns (by UId, with no type gating, with their stored type UId), the requested columns and the platform-required columns. The display read supplies bound ids only. A stored column that the schema no longer has is dropped, with a warning. The callers that use the projection (`create-data-binding-db`, the upsert and remove row verbs, `WorkplacePlacementService`) keep a stored `File`. The fixed-list callers (`EnvironmentPackageDataBinder`, `ObjectRightsPackageBinder`, `LookupRegistrationService`, branding) keep their lists and gain the warning surfacing. | D2 | 1 |
| R2 | **A requested column that is not stored after the save fails the call.** The check runs in the DB-path commands and in `bind-printable`, not in the writer. The `ErrorInfo` message of a successful save is shown as a warning. | D2 | 1 |
| R3 | **`read-data-binding-db` lists the stored columns.** It shows a binary value as `<binary, N bytes>`, taken from the snapshot. On the DB path, a binary value is `null` for an existing row: the column is projected into the binding and never written, so `create-data-binding-db` and `upsert-data-binding-row-db` leave it out of the Insert and Update values. A non-null value is refused. | D2 | 1 |
| R4 | **The runtime type map follows the platform enum.** 39 is refused. `Resolve` gains Float0, Money0, Money1 and Money3 as `decimal`, and is not changed for binary columns, so process models change only for those four types. Binary columns get a dedicated binding-path branch (base64) and are not string-like. The binary type UId comes from the designer schema on the local path. On the DB path it comes from the stored row; a new column takes File when the designer type is File, else Binary. Local template mode skips an unsupported column with a warning. | D3 | 1 |
| R5 | **`--force-update-columns` on both binding commands.** The list is the complete set of marks and replaces only the marks: the stored key columns are kept, and a key column in the list is refused. A listed column that is not bound after the union with the platform-required columns is an error. `""` clears all marks, and each cleared mark is reported in a warning. Without the option, re-saves keep the stored marks. | D4 | 2 |
| R6 | **`create-data-binding-db --refresh` re-saves the binding as stored, with the live bound ids.** It is refused for an unknown binding, with `--rows`, for a different `--schema`, for empty ids, and when no bound row is live. Each dropped id is reported in a warning. | D4 | 2 |
| R7 | **Three template tools:** `upload-printable-template`, `download-printable-template` and `generate-printable`. In MCP, paths are absolute, and an existing file is never overwritten. Upload sends one request, requires forms authentication, limits the size to the smaller of `MaxBinaryValueBytes` and `FileImportMaxFileSize`, and classifies the response by `errorInfo.errorCode` and HTTP 411. Download and generate use the bounded GET and decide the format by signature. Generate passes `ConvertInPDF`, never retries `GetReportFile`, and validates the report key as `ReportCacheKey_` plus a GUID. Download and generate are not `ReadOnly`. | D8 | 3 |
| R8 | **`list-printables` becomes a public CLI verb with `--entity-name`.** Its MCP tool changes only its description. | D9 | 3 |
| R9 | **The D6 premise is measured before `bind-printable` is written.** The spike uses raw `SaveSchema` payloads through `call-service` on the .NET Framework stand. It covers a plain install, a product re-install, and a parallel package-data install (measured only if the stand's config can be changed). | D6, D12 | 4 |
| R10 | **`bind-printable`** takes `--package` plus `--printable-id` (comma-separated in the CLI, an array in MCP) or `--entity-name`. <ul><li>Entity mode skips printables bound only in non-editable packages and names them. Zero matches, or every match skipped, is a refusal. One refused printable refuses the call.</li><li>It writes one binding pair per entity, named after the `SysEntitySchema` or the module entity, with the fixed columns (`FileName` included) and force marks of D5.</li><li>A re-run adds printables. An existing binding of the target package is reused per schema, the table parts included, and is reset to InstallType 0, key `Id` and the D5 marks, with a warning for each change.</li><li>Removal is `delete-data-binding-db` on both bindings, then `bind-printable` with the ids to keep. The docs state that `remove-data-binding-row-db` deletes the live printable.</li></ul> | D5 | 5 |
| R11 | **Collisions and editability follow the platform's rule** through one shared check, which compares Maintainer exactly and fails when the setting is unset. A row already in another editable package is refused. A row in non-editable packages only is bound when named by `--printable-id`, and needs the target to depend on those packages. | D6 | 5 |
| R12 | **The column-UId check covers every D7 reference,** each resolved against its own base. A reference outside the dependency closure is an error. An unresolved UId, a caption-form `ReferenceColumn`, a binary `Filter` without `FilterSettings`, and an unbound lookup value in a filter are warnings. | D7 | 5 |
| R13 | **Every check runs before the first save,** including a `SysModule` row bound in the target package or its closure. <ul><li>Any failure after save 1 created a binding, save 1's own post-save check included, deletes that binding. Otherwise the message names the exact state. After save 1, cancellation is ignored until save 2 or the cleanup ends.</li><li>The post-check covers `File`, the table parts and the template hashes.</li><li>The package dependencies are read before and after every save, and the difference is listed in every result and failure.</li><li>The result lists the bindings, the printables, the warnings and the dependency difference.</li><li>Concurrent runs are last-writer-wins. The limits are measured and stated.</li></ul> | D5 | 5 |
| R14 | **MCP surface.** The new tools are long-tail tools with contracts, facts entries with host paths, the required plumbing (with the `BuildLegacyAliasError` check), and the flags of D5 and D8, `Idempotent` and `OpenWorld` included. The two data-binding prompts are updated. The tool-surface budget, the guide trigger lines included, is paid for by named swaps. | D5, D8, D10 | 1, 2, 3, 5, 7 |
| R15 | **e2e and manual cases on two stands.** The `clio.mcp.e2e` cases and the manual cases run on .NET Framework and on .NET 10. The two-stand run is manual and recorded; TeamCity runs one sandbox stand. The stands need WordReporting and CrtNUI. | D12 | 6 |
| R16 | **Docs, capability map, template review, knowledge records, guidance PR, ClioRing and telemetry statements.** The ClioRing statement covers `ClioRing.Tests`, the contract and harness path, and the Windows x64 NativeAOT publish. | D11, Consequences | 7 |

## Acceptance (clio side)

1. **Clean install.** A package made by `bind-printable` installs the printable on a clean environment, with its
   template and table parts. A report generated there has the same `word/document.xml` text as on the source. This
   holds on both stands.
2. **Re-install.** On an environment that already has the printable, a re-install after a change to the template, a
   field and a table part replaces all three. A `Caption` edited on the target is kept, because the row exists. The
   archive is named after the package and has a newer `ModifiedOnUtc`.
3. **Stored template.** `read-data-binding-db` lists `File`, and the binding's `data.json` holds the template.
4. **Refresh.** After a template upload, re-running `bind-printable` (or `--refresh`) updates the snapshot, and the
   next install delivers the new template.
5. **Test coverage.** Every requirement except R9, R15 and R16 has unit coverage. R9 is the spike, R15 is the e2e and
   manual run itself, and R16 is checked in the PR review. Every new or changed MCP tool has `clio.mcp.e2e` coverage,
   including `upsert-data-binding-row-db` and `remove-data-binding-row-db`. The test plan maps R, AC and TC, and
   Acceptance 1-6 to TCs.
6. **Guidance.** `get-guidance name=word-printable` describes the new route.
