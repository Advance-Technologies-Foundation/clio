# Story 1: Binary columns, platform warnings and the runtime type map

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R1, R2, R3, R4, R14

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D2, D3

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: review

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: none

**Blocks**: [story 2](story-eng-109311-printable-package-binding-2.md), [story 5](story-eng-109311-printable-package-binding-5.md), [story 6](story-eng-109311-printable-package-binding-6.md), [story 7](story-eng-109311-printable-package-binding-7.md)

---

## As a

developer or agent who keeps a printable, an image or any other binary column in a package data binding

## I want

every save and re-save to keep every column I bound, binary ones included. I want a save to fail when a column I asked
for is not stored, and the platform's warnings shown to me

## So that

a package never ships without its template while clio reports "Done"

---

## Acceptance Criteria

- AC1: on the DB path the projection (`BuildBindingSchemaProjection`) builds the column set as the union of three sets:
  - the stored set, by UId and without type gating;
  - the requested set;
  - `PlatformRequiredBindingColumns`.
  The display read supplies the bound ids only. A stored column that the schema lost is dropped with a warning.
  `ReadStoredShape` reads `DataValueTypeUId`, and `StoredBindingColumn` carries it (TC-U-05, TC-U-07).
- AC2: the callers that use the projection keep a stored `File`: `create-data-binding-db`, the upsert and remove row
  verbs, and `WorkplacePlacementService` (TC-U-06, asserted in the command or writer tests). The fixed-list callers
  keep their lists and gain the warning surfacing: `EnvironmentPackageDataBinder`, `ObjectRightsPackageBinder`,
  `LookupRegistrationService` and branding.
- AC3: the post-save check runs in the DB-path commands, not in the writer (TC-U-08, TC-U-09):
  - a requested column that is missing after the save fails the call with "saved, but column X is not stored";
  - the `ErrorInfo` of a successful save becomes a warning.
- AC4: `read-data-binding-db` shows binary values as `<binary, N bytes>` from the snapshot (TC-U-10).
- AC5: on the DB path a binary column is named with `null` and is projected into the binding only. It is never written:
  `create-data-binding-db` and `upsert-data-binding-row-db` leave it out of the Insert and Update values. A non-null
  value is refused, with a pointer to `upload-printable-template` (TC-U-11).
- AC6: the runtime type map follows ADR D3, pinned by a table-driven test (TC-U-01, TC-U-02):
  - Float0 maps to `decimal`;
  - 39 (CompositeObjectList) is refused;
  - binary columns get a dedicated binding-path branch and are not string-like.
- AC7: `Resolve` is unchanged for binary columns. Process models, `get-process-signature` and `run-process` change only
  where ADR D3 says they do (TC-U-30).
- AC8: on the local path the binary type comes from the designer schema, and the value is read from a workspace file
  (TC-U-04). Template mode skips an unsupported column with a warning (TC-U-03).

## Definition of Done

- [x] TC-U-01 to TC-U-11, TC-U-30 and the story's part of TC-U-28 implemented and green. The bullets without a unit test of their own are listed in the test plan (unit coverage check).
- [x] `TextRuntimeDataValueTypes` comment corrected.
- [x] Contracts and docs of `create-data-binding-db`, `create-data-binding`, `read-data-binding-db`,
  `upsert-data-binding-row-db` and `remove-data-binding-row-db` reviewed and updated.
- [x] `DataBindingDbPrompt.cs` and `DataBindingPrompt.cs` describe the new column rule and binary files.
- [x] MCP plumbing for every new or changed tool:
  - curated contract and `CanonicalToolNames` entry;
  - facts entry with host paths;
  - `[McpToolExecution]`;
  - extension-data bag with the `BuildLegacyAliasError` check;
  - passthrough classification;
  - redaction;
  - an interface and DI registration for every service (TC-U-28).
- [x] New test classes derive from `BaseCommandTests<TOptions>` or carry the `Unit` category and the `Module` property.
- [x] No new `CLIO*` warnings in the changed files.
