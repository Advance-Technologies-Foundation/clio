# Story 2: Insert and change an intermediate event in an existing process

**Feature**: eng-92722-intermediate-events
**Jira**: ENG-92722 Intermediate events (timer / signal / message)
**Spec**: [spec-eng-92722-intermediate-events.md](../prd/spec-eng-92722-intermediate-events.md) - R1-R3, R7, R8
**ADR**: [adr-eng-92722-intermediate-events.md](../adr/adr-eng-92722-intermediate-events.md) - D4, D5, D7
**Test plan**: [tp-eng-92722-intermediate-events.md](../test-plans/tp-eng-92722-intermediate-events.md)
**Status**: in-progress
**Depends on**: [story 1](story-eng-92722-intermediate-events-1.md)

---

## As a

coding agent maintaining a business process

## I want

to insert a wait between two existing elements, change a wait's duration or signal in place, switch a signal wait
between custom and record mode, and set or clear a record wait's filter

## So that

an existing process gains or adjusts a pause without losing the element's code, which its parked instances rely on

---

## Acceptance Criteria

- AC1: the key check accepts the five blocks in `setElement.elementUpdate`, partial and whole (TC-U-02).
- AC2: the modify and modify-as-new-version contracts and the modify prompt name the `setElement` blocks, the
  throw-signal safety sentence and the guide pointer; `setSignal` / `setTimer` stay start-only (TC-U-09).
- AC3: e2e: the four-op insertion recipe, an in-place change that keeps the element's UId and name, a signal mode
  switch, and `setFilter` on a record wait (TC-I-04, TC-I-05).

## Definition of Done

- [ ] TC-U-02, TC-U-09 implemented and green.
- [ ] e2e TC-I-04 and TC-I-05 implemented.
- [ ] e2e TC-I-04 and TC-I-05 run green on a stand.
