# Story 1: Find a user task and read its parameters

**Feature**: eng-91847-user-task-signature
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-signature.md](../prd/spec-eng-91847-user-task-signature.md)
**ADR**: [adr-eng-91847-user-task-signature.md](../adr/adr-eng-91847-user-task-signature.md)
**Test plan**: [tp-eng-91847-user-task-signature.md](../test-plans/tp-eng-91847-user-task-signature.md)
**Status**: review

---

## As a

coding agent, or a developer at the CLI

## I want

to find a user task by words and read its parameters before I put it into a process

## So that

I map the right names and know before the first run that the task still has to be compiled

---

## Scope

- `list-user-tasks`: `search`, the added facts, the corrected text, the prompt.
- `get-user-task-signature`: command, service, route 155, MCP tool, help, docs, capability map, component owner.
- The compile sentences of `compile-creatio`, `create-business-process`, `modify-business-process` and
  `modify-business-process-as-new-version`.

## Acceptance Criteria

- AC1: a search reaches the request; a call without one sends the same body and gives the same lines as before (CU-19).
- AC2: a search or a signature on an older package is refused with "update"; the floor does not refuse a palette call (CU-19, CU-20).
- AC3: the signature keeps the package's facts and leaves an unknown one out; an unknown task is an error (CU-20).
- AC4: the route is right on both hosts (CU-20).
- AC5: a warning that the class of a user task is not loaded leads to `package-name`, any other process warning to `process-name` (CU-24).
- AC6: all contract budgets hold with their old ceilings.

## Definition of Done

- [x] CU-19, CU-20 and CU-24 implemented and green.
- [x] ES-02, ES-04 and G-5 written; they compile.
- [x] New public types have XML documentation; no new `CLIO*` diagnostics.
- [x] Help, docs, `Commands.md`, `WikiAnchors.txt` and the capability map match the behavior.
- [x] ES-02, ES-04 and G-5 green on a .NET Framework stand (1.6.6.300).
- [ ] The same tests green with the member names of 1.6.6.304.
- [ ] ES-02, ES-04 and G-5 green on a .NET stand.
