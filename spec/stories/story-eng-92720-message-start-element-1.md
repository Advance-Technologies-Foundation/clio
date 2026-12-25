# Story 1: Build, describe and validate a message start

**Feature**: eng-92720-message-start-element
**Jira**: ENG-92720 Message start element
**Spec**: [spec-eng-92720-message-start-element.md](../prd/spec-eng-92720-message-start-element.md) - R1, R3, R5-R8, R10
**ADR**: [adr-eng-92720-message-start-element.md](../adr/adr-eng-92720-message-start-element.md) - D1-D4, D8-D10, D12, D13
**Test plan**: [tp-eng-92720-message-start-element.md](../test-plans/tp-eng-92720-message-start-element.md)
**Status**: in-progress

---

## As a

coding agent building a business process

## I want

to add a message start with create-business-process, read it back with describe-business-process and check it with
validate-process-graph

## So that

a process can hold a branch that begins when the same run throws a message, without the designer

---

## Acceptance Criteria

- AC1: `ResolveDataId` maps `messageStart` to the message start in any letter case; validate-process-graph names it
  buildable and accepts several of them (TC-U-01, TC-U-05, TC-U-07).
- AC2: the key check accepts the block on create, `addElement` and `setElement`, and refuses an unknown key, a
  non-object block and a name sent in `signal` before sending (TC-U-02, TC-U-03).
- AC3: describe reads the block into a typed member that keeps unknown members; a nested message start keeps a null
  `buildType`; the digest lists the element in neither start list (TC-U-04, TC-U-11).
- AC4: the create and describe contracts and prompts name the type and the block, and the prompts say what a message
  start is not; the budgets hold with no ceiling raise (TC-U-08, TC-U-09).
- AC5: the bundled archive declares the token and the block, the drift tests pass and the floor names the cut
  (TC-U-10).

## Definition of Done

- [ ] TC-U-01..05, TC-U-07..11 implemented and green.
- [ ] e2e TC-I-01, TC-I-02, TC-I-06, TC-I-07, TC-I-08, TC-I-12 implemented.
- [ ] e2e TC-I-01, TC-I-02, TC-I-06, TC-I-07, TC-I-08, TC-I-12 run green on a stand with the package cut installed; an
  Ignored case is not green.
