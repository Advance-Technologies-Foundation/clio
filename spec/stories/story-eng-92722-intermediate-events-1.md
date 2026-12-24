# Story 1: Build and describe the five intermediate events, with refusals

**Feature**: eng-92722-intermediate-events
**Jira**: ENG-92722 Intermediate events (timer / signal / message)
**Spec**: [spec-eng-92722-intermediate-events.md](../prd/spec-eng-92722-intermediate-events.md) - R1, R2, R4-R8, R10
**ADR**: [adr-eng-92722-intermediate-events.md](../adr/adr-eng-92722-intermediate-events.md) - D1-D3, D5-D10, D12
**Test plan**: [tp-eng-92722-intermediate-events.md](../test-plans/tp-eng-92722-intermediate-events.md)
**Status**: in-progress

---

## As a

coding agent building a business process

## I want

to add a timer wait, a signal wait (custom or record), a signal throw, a message wait and a message throw with
create-business-process, read them back with describe-business-process and validate them with validate-process-graph

## So that

a process can pause, wait for a record change or a named signal, announce a signal, or hand work to a parallel branch,
without the designer

---

## Acceptance Criteria

- AC1: the key check accepts the five blocks on create and `addElement`, refuses an unknown key naming the block's
  accepted keys, and refuses a non-object block or `recordId` before sending (TC-U-02..05).
- AC2: describe reads the five blocks into typed DTOs that keep unknown members; the digest keeps waits out of
  `startSignals` / `startTimers` (TC-U-06, TC-U-07).
- AC3: `ResolveDataId` maps the five tokens and the five canvas data-ids to their exact kind; validate-process-graph
  names them buildable (TC-U-01, TC-U-12).
- AC4: the create and describe contracts and prompts name the types, the blocks, the throw-signal safety sentence and
  the guide pointer; the budgets hold with no ceiling raise (TC-U-08, TC-U-10, TC-U-13).
- AC5: the bundled archive declares the blocks, the drift tests pass and the floor names the cut (TC-U-14..16).

## Definition of Done

- [ ] TC-U-01..08, TC-U-10, TC-U-12..16 implemented and green.
- [ ] e2e TC-I-01, TC-I-02, TC-I-03, TC-I-06, TC-I-07 implemented.
- [ ] e2e TC-I-01, TC-I-02, TC-I-03, TC-I-06, TC-I-07 run green on a stand.
