# Story 7: Docs, knowledge records, guidance and change-summary statements

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R16

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D11, Consequences

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: review

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: [story 1](story-eng-109311-printable-package-binding-1.md), [story 2](story-eng-109311-printable-package-binding-2.md), [story 3](story-eng-109311-printable-package-binding-3.md), [story 5](story-eng-109311-printable-package-binding-5.md), [story 6](story-eng-109311-printable-package-binding-6.md)

**Blocks**: none

---

## As a

maintainer of clio and of the guidance library

## I want

the docs, the capability map, the knowledge base and the guidance to describe the new route, and the PR to carry
the required statements

## So that

agents stop sending people to the Configuration section, and nobody rediscovers the silent traps

---

## Acceptance Criteria

- AC1: docs reviewed for every new and changed verb; `docs/McpCapabilityMap.md` updated (§5, side-effect table); all
  of `clio/tpl/**` reviewed.
- AC2: knowledge records added and updated as listed in the ADR Consequences.
- AC3: the clio PR adds the guide trigger lines to the new tools' `[Description]`s, within the budget (TC-U-29).
- AC4: the clio-knowledge PR:
  - rewrites `word-printable` section 5 and its troubleshooting rows;
  - extends `data-bindings`, including the removal route;
  - updates `WordPrintableGuidanceTests`;
  - bumps `libraryVersion` and `sequence`, and names the clio release.
  If a split is needed, the merge order flips, and the clio PR re-pins `curated-knowledge-names.json` (ADR D11).
- AC5: the PR description states:
  - "ClioRing compatibility reviewed (additive catalog entries)", with the exact commands and results of
    `ClioRing.Tests`, the contract and harness path, and the Windows x64 NativeAOT publish, and the paths inspected;
  - the telemetry vocabulary is unchanged;
  - the MCP review result;
  - the behaviour changes listed in the ADR Consequences.

## Definition of Done

- [x] Docs, capability map, templates and knowledge records done.
- [x] TC-U-29 green after the trigger lines.
- [x] clio-knowledge PR opened: https://github.com/Advance-Technologies-Foundation/clio-knowledge/pull/403.
- [x] PR statements written.
- [x] `make check-knowledge` reviewed (`scripts/check-knowledge-applies-to.py`: every record resolves).
