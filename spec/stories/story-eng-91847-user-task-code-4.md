# Story 4: Honest compile note, docs, MCP facts, e2e and the stand gate

**Feature**: eng-91847-user-task-code
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-code.md](../prd/spec-eng-91847-user-task-code.md) - R11, R12
**ADR**: [adr-eng-91847-user-task-code.md](../adr/adr-eng-91847-user-task-code.md) - D2, D8
**Test plan**: [tp-eng-91847-user-task-code.md](../test-plans/tp-eng-91847-user-task-code.md)
**Status**: review
**Depends on**: [story 1](story-eng-91847-user-task-code-1.md), [story 2](story-eng-91847-user-task-code-2.md),
[story 3](story-eng-91847-user-task-code-3.md)

---

## As a

coding agent that builds a process on a custom user task

## I want

the answers, the docs and the tool facts to say when a compile is owed, and proof that the whole chain runs

## So that

I do not skip the compile, do not compile twice, and do not promise a result that nobody has seen

---

## Scope

- `CommandExecutionResult.WithCompileNotRequiredNote` and its three business process callers, `CreateBusinessProcessTool`,
  `ModifyBusinessProcessTool` and `ModifyProcessAsNewVersionTool` (in `McpServer/Tools/ProcessDesigner/`). The dynamic case
  tools and the set-active-version tools use the same method and keep today's note.
- `mcp-tool-facts.json`, `UserTaskPrompt.cs`, the capability map, help and docs of the four commands, `Commands.md`,
  `WikiAnchors.txt`.
- `clio.mcp.e2e`: EN-01, EN-02, ES-01, ES-03, ES-05 and the manual fixture `CustomUserTaskGoldenE2ETests`.

## Acceptance Criteria

- AC1: create, modify and modify-as-new-version give the changed note when the request carries an element with
  `type` = `userTask`; any other request keeps today's note; a warning with the marker still removes it (CU-21).
- AC2: the published fact `rebuilds-environment` is false for both task tools, and `body-file` is a host path that is read
  (CU-11, facts part).
- AC3: help and docs name `body`, the new types and the FSM rule; no text still promises a build inside the MCP tools; budgets
  hold (CU-08, docs part).
- AC4: the contract of `body` is served, and a bad body and an unknown argument are refused by the tool (EN-01, EN-02, ES-05).
- AC5: a stock generic task with input and output is saved, described and run; an unknown task name is refused (ES-01, ES-03).
- AC6: the stand gate is green on .NET Framework and .NET: the golden scenario in an ordinary and in an assembly package (G-1), behind a
  record signal (G-2), with FSM off (G-3), with a C# error that is repaired (G-4), and with Lookup, Guid, Money, a composite list
  and a file inside the list, values checked (G-6).

## Definition of Done

- [x] CU-21, the facts part of CU-11 and the docs part of CU-08 implemented and green; `McpToolFactsCoverageTests` green.
- [x] EN-01, EN-02, ES-01, ES-03 and ES-05 implemented and green.
- [x] `CustomUserTaskGoldenE2ETests` implemented: `LocalOnly`, `[Explicit]`, `McpE2E.Sandbox`, `McpE2E.Manual`, `NonParallelizable`.
- [ ] G-1, G-2, G-3, G-4 and G-6 run green; the core version of each stand is recorded in the test plan; one broken expected value
      was seen to fail.
- [x] `UserTaskUnlimitedTextToolE2ETests` no longer relies on a build inside the MCP tools.
- [x] MCP review, docs review and the ClioRing compatibility statement are in the PR description (no user-task tool name was found in
      `clio-ring`; re-check).
- [ ] The probe packages and the probe contact listed in the plan are deleted from the probe stand after the gate.
