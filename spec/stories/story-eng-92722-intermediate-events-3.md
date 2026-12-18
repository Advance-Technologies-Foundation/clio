# Story 3: Guidance pointer and run-time proof

**Feature**: eng-92722-intermediate-events
**Jira**: ENG-92722 Intermediate events (timer / signal / message)
**Spec**: [spec-eng-92722-intermediate-events.md](../prd/spec-eng-92722-intermediate-events.md) - R9
**ADR**: [adr-eng-92722-intermediate-events.md](../adr/adr-eng-92722-intermediate-events.md) - D10, D11
**Test plan**: [tp-eng-92722-intermediate-events.md](../test-plans/tp-eng-92722-intermediate-events.md)
**Status**: in-progress
**Depends on**: [story 1](story-eng-92722-intermediate-events-1.md)

---

## As a

coding agent asked to build a process that waits

## I want

the tool contracts to point to one guide that owns the rules of the five kinds, and proof that built waits run

## So that

the agent reads the timing, pairing and confirm rules before it builds, and a built wait parks and continues on a
real stand

---

## Acceptance Criteria

- AC1: `curated-knowledge-names.json` names `process-intermediate-events` at the knowledge generation that publishes
  it, and the create, modify and describe contracts point to it (TC-U-11, TC-U-17). The clio PR merges only once the
  knowledge PR is approved.
- AC2: e2e run cases, gated: a 20-second `timerWait` parks and completes; a custom-signal wait continues on a built
  throw; a message pair on parallel branches runs to the end (TC-I-08..10).

## Definition of Done

- [ ] TC-U-11 and TC-U-17 implemented and green.
- [ ] e2e TC-I-08..10 implemented.
- [ ] e2e TC-I-08..10 run green on a stand with the package cut installed.
