# Story 1: Build, describe and refuse a Call Creatio.ai element through the process builder

**Feature**: eng-108506-call-creatio-ai-element
**Jira**: ENG-108506 AI Toolkit: build and change the "Call Creatio.ai" (Sub-agent) process element that calls a Studio agent
**Spec**: [spec-eng-108506-call-creatio-ai-element.md](../prd/spec-eng-108506-call-creatio-ai-element.md) - R1-R4, R7-R10, R12
**ADR**: [adr-eng-108506-call-creatio-ai-element.md](../adr/adr-eng-108506-call-creatio-ai-element.md) - D1-D4, D7-D10
**Test plan**: [tp-eng-108506-call-creatio-ai-element.md](../test-plans/tp-eng-108506-call-creatio-ai-element.md)
**Status**: review
**Repo**: crt-process-builder, then clio-knowledge, then clio (one PR each). Stories 2 and 3 ship in the same three PRs.
**Blocks**: [story 2](story-eng-108506-call-creatio-ai-element-2.md), [story 3](story-eng-108506-call-creatio-ai-element-3.md)

---

## As a

coding agent building a business process through the clio MCP process tools

## I want

to add a Call Creatio.ai element that calls a Sub-agent I name, bind its inputs and outputs, branch on its status, and
read the element back in the shape I write it

## So that

a process can run an LLM step without the Process Designer, and the stored element is the one the designer would have
saved

---

## Acceptance Criteria

- AC1: create and `addElement` build `type: "callCreatioAi"` with its `creatioAi` block; clio's key check accepts every
  member and refuses any other key with the block's accepted keys and a pointer for `skill`, `intent` and
  `attachments` (TC-U-02, TC-U-03, TC-I-01).
- AC2: a missing, ambiguous or ineligible Sub-agent, a wrong collection mapping and a generic `userTask` naming
  `ExecuteIntentUserTask` are refused and nothing is created (TC-I-02, TC-I-03, TC-I-07).
- AC3: describe reads the block, keeps unknown members, lists the fixed outputs and the status codes; the described
  block replays as a no-op (TC-U-05, TC-U-06, TC-I-01).
- AC4: `flows[].results` takes the status codes and their en-US aliases (TC-I-01, TC-I-06).
- AC5: `validate-process-graph` accepts the described element (TC-U-01, TC-I-05).
- AC6: the contracts name the type, the block, the guide and the generic-route refusal within the budgets, with no
  ceiling raise (TC-U-08 to TC-U-14).
- AC7: the bundled archive declares the block, the drift tests pass and the floor names the cut (TC-U-07, TC-U-15 to
  TC-U-17).

## Definition of Done

- [ ] Package PR merged with the cut; clio rebundled from it; floor raised.
- [ ] clio-knowledge PR merged; `curated-knowledge-names.json` re-pinned to its generation.
- [x] Unit tests TC-U-01 to TC-U-06 and TC-U-08 to TC-U-14 implemented and green.
- [x] TC-U-07, TC-U-15, TC-U-16 and TC-U-17 green on the rebundled archive.
- [x] e2e TC-I-01 to TC-I-07 implemented (skip with a reason without CrtCopilot; the cases create their own fixture
  Sub-agents).
- [ ] e2e run green on a stand with CrtCopilot and the cut installed.
