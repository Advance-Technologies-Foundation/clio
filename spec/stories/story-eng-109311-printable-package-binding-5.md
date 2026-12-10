# Story 5: bind-printable

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R10, R11, R12, R13, R14

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D5, D6, D7

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: review

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: [story 1](story-eng-109311-printable-package-binding-1.md), [story 2](story-eng-109311-printable-package-binding-2.md), [story 3](story-eng-109311-printable-package-binding-3.md), [story 4](story-eng-109311-printable-package-binding-4.md)

**Blocks**: [story 6](story-eng-109311-printable-package-binding-6.md), [story 7](story-eng-109311-printable-package-binding-7.md)

---

## As a

developer or agent who has built an MS Word printable

## I want

one call that puts the printable, its table parts and its template into my package and keeps them up to date. It
should refuse unsafe collisions, check every column the printable uses, and never leave a half-written package

## So that

the printable installs complete on every environment that has the package's dependencies

---

## Acceptance Criteria

- AC1: `bind-printable --package` takes `--printable-id` or `--entity-name`, which are exclusive (TC-U-20):
  - `--printable-id` is comma-separated in the CLI and an array of strings in MCP;
  - entity mode matches `SysEntitySchema` or the module entity, MS Word only;
  - entity mode skips printables bound only in non-editable packages and names them in a warning;
  - zero matches, or every match skipped, is a refusal;
  - a missing id, a printable of another type, or an empty template refuses the whole call and is named.
- AC2: one binding pair per entity, with the columns, force marks and naming of ADR D5, and InstallType 0. `CreatedBy`
  and `ModifiedBy` are never bound. A same-name binding of another schema is refused (TC-U-19).
- AC3: a re-run adds ids. An existing binding of the target package is reused per schema, the table parts included.
  A reused binding is set to InstallType 0, key `Id` and the D5 marks, and each change is a warning. A selection
  split across two bindings is refused. Stored ids that no longer exist live are named (TC-U-21).
- AC4: editability goes through one shared check that compares Maintainer as the platform does. Collisions follow
  ADR D6 (TC-U-22, TC-U-31).
- AC5: the column check covers every reference in ADR D7, each resolved against its own base (TC-U-23, TC-U-24):
  - a reference outside the closure is an error, and nothing is written;
  - an unresolved UId, a caption-form `ReferenceColumn`, or a binary `Filter` without `FilterSettings` is a warning;
  - a filter lookup value that no package binds is a warning.
- AC6: every pre-check runs before the first save (TC-U-25):
  - the `SysModule` row is bound in the target package or its dependency closure;
  - automatic-dependency refusals are caught;
  - the package dependencies are read before and after every save, and the difference is listed in every result.
- AC7: any failure after save 1 created a binding, including save 1's own post-save check, deletes that binding.
  Otherwise the message names the exact state. After save 1, cancellation is ignored until save 2 or the cleanup
  ends (TC-U-26).
- AC8: the post-check, the result envelope and the message table follow ADR D5 (TC-U-27).
- AC9: long-tail MCP tool, `Destructive=true`, with the flags of ADR D5 (TC-U-28, TC-U-29).
- AC10: the docs give the removal route of ADR D5: `delete-data-binding-db` on both bindings, then `bind-printable`
  with the ids to keep. They state that `remove-data-binding-row-db` deletes the live printable (TC-I-10).

## Definition of Done

- [x] TC-U-19 to TC-U-27, TC-U-31, the story's part of TC-U-28, and TC-U-29 implemented and green. The bullets without a unit test of their own are listed in the test plan (unit coverage check).
- [x] The message table written, the limits measured (the template size, the call time under the 60 s MCP limit), and the
  behaviour past the limit stated.
- [x] Concurrent runs on one package stated as last-writer-wins.
- [x] Docs for the verb: help, `docs/commands`, `Commands.md`, `WikiAnchors.txt`.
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
