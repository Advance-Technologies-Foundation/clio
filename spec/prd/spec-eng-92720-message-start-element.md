# SPEC: Message start element (ENG-92720)

**Jira**: ENG-92720 Message start element
**ADR**: [adr-eng-92720-message-start-element.md](../adr/adr-eng-92720-message-start-element.md)
**Stories**: [1](../stories/story-eng-92720-message-start-element-1.md) (build, describe, validate, refusals),
[2](../stories/story-eng-92720-message-start-element-2.md) (rename, replace a start, notices),
[3](../stories/story-eng-92720-message-start-element-3.md) (guidance, e2e and run-time proof)
**Test plan**: [tp-eng-92720-message-start-element.md](../test-plans/tp-eng-92720-message-start-element.md)
**Status**: decided on 2026-12-25; built on CrtProcessBuilder 1.6.6.297. The
analysis, the designer captures and the stand probes are kept with the team's research notes outside this repository;
this file and the ADR carry every decision the clio side depends on.

> One clio PR carries this BMAD set together with the code: the story ships in three PRs (package, clio, knowledge).

## Problem

The AI toolkit cannot build or change a message start. The process builder refuses the type, describe lists it
generically (no build type, no configuration block), and `validate-process-graph` knows only the canvas id
`startEventMessage`. An agent asked for a branch that begins when the same process throws a message has no route but the
designer.

The name of the element misleads. A message never leaves its process instance: a message start is a second entry point of
a run that some other start launched. It does not start a process when an e-mail, a chat message, a webhook or another
process sends something. The toolkit must build the element and say this.

## Users and use cases

An agent building or changing a business process for a user who wants steps that begin when a `messageThrow` of the same
process is reached, or who asks to replace an existing start by a message start.

Out of scope: event sub-processes (create, change, remove), non-interrupting and boundary variants, a custom-signal START
mode, message starts in processes that run compiled (reported by a notice only), a `startMessages` list in the digest.

## Requirements

| # | Requirement | Owner repo |
|---|---|---|
| R1 | Element type `messageStart` with a required block `messageStart: { name }` on create and `addElement`; `useBackgroundMode` takes both values and is not defaulted on. | package (+ clio key set) |
| R2 | The message is renamed in place with `setElement` (`elementUpdate.messageStart.name`). A start is replaced with `removeElement` + `addElement` + `addFlow` in one modify call. No new operation. | package |
| R3 | Refusals before save: no block, an unusable name, a block of another kind; on create also a flow into the start and a second flow out of it. | package |
| R4 | Notices, never refusals, for a shape that saves and then loses work or hangs. The package owns every text; clio relays them and adds no rule of its own. | package |
| R5 | `describe-business-process` reports `buildType: "messagestart"` and the block in its write shape, so a described element replays into create. A message start inside an event sub-process keeps a null `buildType` and its `message` member. | package + clio DTO |
| R6 | `validate-process-graph` classifies `messageStart` as a message start, never UNKNOWN, and names it buildable. | clio |
| R7 | clio refuses an unknown key or a non-object value in the block before sending, and points a name sent in `signal` to the block. | clio |
| R8 | The tool contracts name the type, the block and the guide; what the element is and is not lives in the prompts. The bytes are paid by a swap, with no ceiling raise. | clio |
| R9 | The `run-process` refusal of a process with automatic starts only says that a message start has no trigger outside the run. | clio |
| R10 | clio refuses a stand whose CrtProcessBuilder predates the element, with the install hint. | clio |
| R11 | The guide owns the rules: what the element is not, the join of both branches, the replacement recipe. It opens with a contract gate for an older clio. | clio-knowledge |

## Acceptance (clio side)

- `ResolveDataId` maps `messageStart` in any letter case to the message start (TC-U-01).
- The key check accepts the block on every route and refuses an unknown key, a non-object block and a name in the
  `signal` block before sending (TC-U-02, TC-U-03).
- Describe reads the block and keeps unknown members; a nested message start keeps a null `buildType` (TC-U-04).
- The graph validator accepts several message starts, alone or beside one simple start (TC-U-05).
- The parameter-binding warnings do not count a message start as a start that begins a run, and follow a throw to the
  message start of its name (TC-U-06). A message start is in neither
  `startSignals` nor `startTimers` (TC-U-11).
- The descriptions and prompts name the type and the block, and the prompts say that a message comes from a throw in
  the same process (TC-U-07, TC-U-08); the budgets hold (TC-U-09).
- The bundled archive declares the token and the block, and the floor names the cut (TC-U-10).
- The run refusal names the message start (TC-U-12).
- The e2e class builds, describes, renames, replaces and runs the element (TC-I-01..12).
