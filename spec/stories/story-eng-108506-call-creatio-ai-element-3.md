# Story 3: Files, guidance and run-time proof for the Call Creatio.ai element

**Feature**: eng-108506-call-creatio-ai-element
**Jira**: ENG-108506 AI Toolkit: build and change the "Call Creatio.ai" (Sub-agent) process element that calls a Studio agent
**Spec**: [spec-eng-108506-call-creatio-ai-element.md](../prd/spec-eng-108506-call-creatio-ai-element.md) - R6, R11
**ADR**: [adr-eng-108506-call-creatio-ai-element.md](../adr/adr-eng-108506-call-creatio-ai-element.md) - D6, D8
**Test plan**: [tp-eng-108506-call-creatio-ai-element.md](../test-plans/tp-eng-108506-call-creatio-ai-element.md)
**Status**: in-progress
**Depends on**: [story 1](story-eng-108506-call-creatio-ai-element-1.md)

---

## As a

coding agent building a document-checking or summarising process

## I want

to hand files to the Sub-agent the way the designer does, to find every rule of the element in one guide, and to see
the element run

## So that

the files reach the Sub-agent row by row, and an agent does not have to rediscover the element's rules

---

## Acceptance Criteria

- AC1: `files` writes the `Files<N>` slots from a file collection or a single File source; `setElement` replaces them,
  `[]` removes every slot; a `value` entry or a non-list `files` is refused (clio refuses the shape before sending)
  (TC-U-04, TC-I-10).
- AC2: the guide `process-call-creatio-ai` is published in clio-knowledge, the routing and element-catalog articles
  point to it, and clio's contracts name only the pointer (TC-U-18).
- AC3: a run case builds and runs the element on a stand and reads its outcome; without a working AI service it is
  skipped with the reason (TC-I-09).
- AC4: a designer-built fixture describes the same as a built one (TC-I-08; skipped where the fixture is absent).

## Definition of Done

- [x] TC-U-04 implemented and green.
- [ ] clio-knowledge PR merged; TC-U-18 green after the re-pin.
- [x] e2e TC-I-08 to TC-I-10 implemented.
- [ ] e2e TC-I-08 to TC-I-10 run on a stand (TC-I-09 needs a working AI service).
