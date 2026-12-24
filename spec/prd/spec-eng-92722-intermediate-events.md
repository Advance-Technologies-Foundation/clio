# SPEC: Intermediate events (timer / signal / message) (ENG-92722)

**Jira**: ENG-92722 Intermediate events (timer / signal / message)
**ADR**: [adr-eng-92722-intermediate-events.md](../adr/adr-eng-92722-intermediate-events.md)
**Stories**: [1](../stories/story-eng-92722-intermediate-events-1.md) (build, describe, refusals),
[2](../stories/story-eng-92722-intermediate-events-2.md) (modify: insert, change in place, record-wait filter),
[3](../stories/story-eng-92722-intermediate-events-3.md) (guidance, e2e and run-time proof)
**Test plan**: [tp-eng-92722-intermediate-events.md](../test-plans/tp-eng-92722-intermediate-events.md)
**Status**: decided. The task owner decided the scope on 2026-12-12 (all five kinds); the other decisions were closed
on evidence the same day. The analysis, the designer captures and the stand probes are kept with the team's research
notes outside this repository; this file and the ADR carry every decision the clio side depends on.

> One clio PR carries this BMAD set together with the code: the story ships in three PRs (package, clio, knowledge).

## Problem

The AI toolkit cannot build or change an intermediate event. The process builder refuses every intermediate kind as an
unknown type ("intermediate events are not buildable yet"), describe lists them generically (no build type, no
configuration block), and `setSignal` / `setTimer` / `setFilter` refuse them. An agent asked to "wait two minutes",
"wait until this account is onboarded", "tell other processes the sync is done" or "hand work to a parallel branch and
wait for it" has no route but the designer.

## Users and use cases

An agent building or changing a business process for a user who needs a pause or a hand-off inside a running
instance: wait a fixed time or a computed number of seconds; wait for one record's change; wait for a named signal;
announce a named signal to every process on the environment; hand work to a parallel branch with a message and wait
for its reply.

Out of scope: message starts (ENG-92720), event sub-processes, boundary and non-interrupting variants, the event-based
gateway (ENG-95889), a custom-signal START mode, write-time notices for long waits.

## Requirements

| # | Requirement | Owner repo |
|---|---|---|
| R1 | Five element types, each with a kind-only block of the same name on create, `addElement` and `setElement`: `timerWait` (`{value, unit}` or `{processParameter}` or `{expression}`, seconds), `signalWait` (custom `{name}` or record `{entity, on, changedColumns, recordId}`), `signalThrow` (`{name}`), `messageWait` (`{name}`), `messageThrow` (`{name}`). | package (+ clio key sets) |
| R2 | Validation before save, each refusal naming the field: one timer source, positive integer value, units seconds..weeks (`months` refused); one signal mode; record mode needs a resolving entity and a `recordId`, `on` is `modified` or `deleted`; names trimmed, non-empty, at most 250 characters, without `"`, `\`, CR or LF; `useBackgroundMode` per kind; a new conditional or default flow out of an intermediate event refused; a `messageWait` with no incoming flow refused. | package |
| R3 | A record-mode `signalWait` takes the element-level `filter` on create and `setFilter` / `clearFilter` in modify. `setSignal` / `setTimer` keep refusing intermediate kinds with a pointer to `setElement`. | package |
| R4 | A `signalThrow` reaches every process on the environment: the write response carries a notice, and the create and modify contracts carry one safety sentence asking the agent to confirm the name with the user. The three process writes refuse a write that adds or renames a throw without `confirm-signal-throw: true` (`errorCode` `signal-throw-confirmation-required`), and an in-place edit that removes a wait runs are parked on without `confirm-running-instances: true` (`running-instances-confirmation-required`, with the counts); activating a version that already holds a throw is not gated (ADR D6). | package + clio |
| R5 | `describe-business-process` reports `buildType` and the block in the write shape, so a described element replays into create; the digest keeps waits out of `startSignals` / `startTimers`. | package + clio DTO |
| R6 | `validate-process-graph` classifies the five build tokens by their exact kind (a catch timer resolves as a timer, not as a signal), never UNKNOWN. | clio |
| R7 | clio refuses an unknown key or a non-object value in any of the five blocks (and in `signalWait.recordId`) before sending, naming the path and the keys the object takes. | clio |
| R8 | The tool contracts name only the types, the blocks, the safety sentence and the guide pointer, paid by swaps with no ceiling raise (35,072 bytes per contract, 19,000 bytes for the seven-contract wire bundle). | clio |
| R9 | The guide `process-intermediate-events` owns every rule of the five kinds. | clio-knowledge |
| R10 | clio refuses a stand whose CrtProcessBuilder predates the five kinds, with the install hint (floor raise to the package cut of this ticket). | clio |

## Acceptance (clio side)

- The key check accepts the five blocks on every route, refuses unknown keys with the block's accepted keys, and
  refuses a non-object block or `recordId` before sending (TC-U-02..05).
- The describe DTOs read the five blocks and keep unknown members; the digest keeps waits out of the start lists
  (TC-U-06, TC-U-07).
- `ResolveDataId` maps every token and every canvas data-id to its exact kind (TC-U-01).
- The descriptions and prompts name the types, the blocks, the safety sentence and the guide (TC-U-08..12); the
  budgets hold (TC-U-13).
- The bundled archive declares the blocks, the drift tests pass, and the floor names the cut (TC-U-14..16).
- The e2e class covers build/describe of every kind, the insertion recipe, the in-place change, the refusals and
  validation; the run cases are gated (TC-I-01..10).
