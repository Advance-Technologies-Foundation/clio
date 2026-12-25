# Story 2: Rename the message and replace a start

**Feature**: eng-92720-message-start-element
**Jira**: ENG-92720 Message start element
**Spec**: [spec-eng-92720-message-start-element.md](../prd/spec-eng-92720-message-start-element.md) - R2, R4, R8
**ADR**: [adr-eng-92720-message-start-element.md](../adr/adr-eng-92720-message-start-element.md) - D2, D5-D8, D11
**Test plan**: [tp-eng-92720-message-start-element.md](../test-plans/tp-eng-92720-message-start-element.md)
**Status**: in-progress
**Depends on**: [story 1](story-eng-92720-message-start-element-1.md)

---

## As a

coding agent changing a business process

## I want

to rename the message a start waits for, and to replace a simple, signal or timer start by a message start and back

## So that

an existing process is changed in place, and the user hears when the change leaves it with no way to start

---

## Acceptance Criteria

- AC1: the modify contract and prompt name the block for `addElement` and `setElement`, and the prompt carries the
  replacement recipe with its warning about the last manual start (TC-U-08).
- AC2: the parameter-binding warnings never say that a run was started by a message start, and follow a throw to the
  message start of its name (TC-U-06).
- AC3: e2e: a rename keeps the UId and the name; each replacement leaves one start of the new kind with one outgoing
  flow; the package notices reach the caller (TC-I-03..05).

## Definition of Done

- [ ] TC-U-06 and TC-U-08 (modify) implemented and green.
- [ ] e2e TC-I-03, TC-I-04, TC-I-05 implemented.
- [ ] e2e TC-I-03, TC-I-04, TC-I-05 run green on a stand with the package cut installed.
