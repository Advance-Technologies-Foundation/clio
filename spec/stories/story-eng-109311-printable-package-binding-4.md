# Story 4: Install-order spike for printables bound in two packages

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R9

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D6, D12

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: in-progress

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: none

**Blocks**: [story 5](story-eng-109311-printable-package-binding-5.md)

---

## As a

maintainer who is about to implement the collision rule

## I want

to measure whether a user package that depends on a product package wins when both bind the same printable

## So that

the binder is not built on an unmeasured premise

---

## Acceptance Criteria

- AC1: SP-01 to SP-03 run on the .NET Framework stand with raw `SaveSchema` payloads through `call-service`, as the earlier spikes
  did. Each target is simulated by exporting, deleting the package, then installing a copy with a newer
  `ModifiedOnUtc`:
  - SP-01: a plain install;
  - SP-02: a product re-install, with the product binding's `ModifiedOnUtc` bumped in the product archive;
  - SP-03: `UseParallelSchemaDataInstallation`, a config appSetting that is off by default. It is measured only if
    the stand's config can be changed; otherwise it is recorded as unmeasured.
- AC2: the results are recorded in ADR D6. If the user's values do not win, D6 is revised and re-agreed before story 5.
- AC3: the original Contract template is saved before the spike. Afterwards the stand is cleaned: the probe packages
  are removed and the printables are restored.

## Definition of Done

- [x] SP-01 to SP-03 run and recorded (SP-03 as unmeasured, as AC1 allows).
- [x] ADR D6 updated.
