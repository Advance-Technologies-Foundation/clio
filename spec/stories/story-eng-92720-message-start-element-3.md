# Story 3: Guidance and run-time proof

**Feature**: eng-92720-message-start-element
**Jira**: ENG-92720 Message start element
**Spec**: [spec-eng-92720-message-start-element.md](../prd/spec-eng-92720-message-start-element.md) - R9, R11
**ADR**: [adr-eng-92720-message-start-element.md](../adr/adr-eng-92720-message-start-element.md) - D2, D6
**Test plan**: [tp-eng-92720-message-start-element.md](../test-plans/tp-eng-92720-message-start-element.md)
**Status**: review
**Depends on**: [story 1](story-eng-92720-message-start-element-1.md)

---

## As a

coding agent asked to "start the process when a message arrives"

## I want

to learn that a message start does not do this, and which element does

## So that

the user does not get a process that never starts

---

## Acceptance Criteria

- AC1: the `run-process` refusal of a process with automatic starts only says that a message start has no trigger
  outside the run and which starts to add (TC-U-12).
- AC2: the published guide describes the element behind a contract gate, and each of its recipes was run on a stand
  before it is published.
- AC3: e2e run cases, gated: the canonical shape runs the branch behind the message start in the same instance; a throw
  of another name does not; a process with only a message start is not started (TC-I-09..11).

## Definition of Done

- [x] TC-U-12 implemented and green.
- [x] e2e TC-I-09, TC-I-10, TC-I-11 implemented.
- [x] e2e TC-I-09, TC-I-10, TC-I-11 run green on a .NET Framework stand with the package cut installed.
- [ ] The same three run green on a .NET stand.
