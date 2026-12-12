# Story 2: Change a Call Creatio.ai element in place (retarget, re-sync, branches)

**Feature**: eng-108506-call-creatio-ai-element
**Jira**: ENG-108506 AI Toolkit: build and change the "Call Creatio.ai" (Sub-agent) process element that calls a Studio agent
**Spec**: [spec-eng-108506-call-creatio-ai-element.md](../prd/spec-eng-108506-call-creatio-ai-element.md) - R4, R5, R8
**ADR**: [adr-eng-108506-call-creatio-ai-element.md](../adr/adr-eng-108506-call-creatio-ai-element.md) - D4, D5, D9
**Test plan**: [tp-eng-108506-call-creatio-ai-element.md](../test-plans/tp-eng-108506-call-creatio-ai-element.md)
**Status**: review
**Depends on**: [story 1](story-eng-108506-call-creatio-ai-element-1.md)

---

## As a

coding agent maintaining a business process

## I want

to switch the element to another Sub-agent, bring it in line after the Sub-agent's parameters changed, change its
mappings and its status branches

## So that

an LLM step stays correct as the Sub-agent evolves, without silently losing a mapping another element reads

---

## Acceptance Criteria

- AC1: `setElement.creatioAi.agent` retargets and re-syncs; the same Sub-agent is a no-op; a retarget that removes a
  parameter another element reads is refused naming the readers and parameters (TC-I-04).
- AC2: `resync: true` re-syncs alone; any other touch re-syncs incidentally and reports drift; describe shows
  `inSync`, `drift` and `foreign` (TC-I-04).
- AC3: `setFlowResults` takes the status codes and aliases; a code outside the 8 is refused listing them (TC-I-06).
- AC4: the modify and modify-as-new-version contracts and the modify prompt state the setElement rules (TC-U-09).

## Definition of Done

- [x] TC-U-09 implemented and green.
- [x] e2e TC-I-04, TC-I-06 and TC-I-11 implemented.
- [ ] e2e TC-I-04, TC-I-06 and TC-I-11 run green on a stand.
