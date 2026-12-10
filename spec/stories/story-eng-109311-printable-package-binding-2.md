# Story 2: Force-update marks and refresh

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R5, R6, R14

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D4

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: review

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: [story 1](story-eng-109311-printable-package-binding-1.md)

**Blocks**: [story 5](story-eng-109311-printable-package-binding-5.md), [story 6](story-eng-109311-printable-package-binding-6.md), [story 7](story-eng-109311-printable-package-binding-7.md)

---

## As a

developer or agent who delivers changed data to environments that already have it

## I want

to set which columns a package overwrites on install, and to refresh a binding after the live data changed

## So that

a re-installed package really replaces the changed values, and a stale snapshot never ships

---

## Acceptance Criteria

- AC1: `--force-update-columns` on `create-data-binding-db` and `create-data-binding` (TC-U-12):
  - the option sets the complete list of marks;
  - `""` clears all marks, and each cleared mark is named in a warning;
  - the stored key columns are kept, and a key column in the list is refused;
  - a column that is not bound after the union with the platform-required columns is an error;
  - when the option is omitted, the stored marks are kept. The local path reads them from the descriptor.
- AC2: `create-data-binding-db --refresh` (MCP `refresh`) re-saves the stored shape with the live bound ids, and accepts
  `--force-update-columns` (TC-U-13).
- AC3: `--refresh` is refused in five cases, and each dropped id is named in a warning (TC-U-13):
  - an unknown binding;
  - together with `--rows`;
  - with a different `--schema`;
  - with empty ids;
  - when no bound row is live.

## Definition of Done

- [x] TC-U-12, TC-U-13 and the story's part of TC-U-28 implemented and green. The bullets without a unit test of their own are listed in the test plan (unit coverage check).
- [x] Contracts, facts, docs and the two data-binding prompts updated.
- [x] Knowledge record `savebinding-replaces-the-stored-column-marks-and-install-type.md` updated.
- [x] New test classes derive from `BaseCommandTests<TOptions>` or carry the `Unit` category and the `Module` property.
- [x] No new `CLIO*` warnings in the changed files.
