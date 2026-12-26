# Story: Enable or disable a business process from the CLI and MCP

**Feature**: set-business-process-enabled
**SPEC**: `spec/prd/spec-set-business-process-enabled.md`
**Jira**: ENG-111613, GitHub issue 2062
**Status**: review
**Size**: S

## As a / I want / So that

As a developer or an agent, I want to switch a business process off and on from clio, so that I do not have to open the
Process Library for it.

## Acceptance Criteria

- [x] AC-01: `set-business-process-enabled --process-name <code> --enabled false|true` switches the process with the
  platform operation, and MCP has a tool of the same name.
- [x] AC-02: the state is read back, and a mismatch, a refusal or an unreadable state exits 1.
- [x] AC-03: a process already in the requested state is reported as such, and nothing is sent.
- [x] AC-04: the MCP tool is destructive, and its description asks the agent to ask first in both directions.
- [x] AC-05: `describe-business-process` shows the new state and the state of the start timers.

## Tests

| Test | Covers |
|---|---|
| `ProcessEnabledServiceTests` | AC-01, AC-02, AC-03 |
| `SetBusinessProcessEnabledCommandTests` | AC-01, AC-02, AC-03 |
| `SetBusinessProcessEnabledToolTests`, `ToolContractShortFormTests` | AC-04 |
| `SetBusinessProcessEnabledToolE2ETests` (needs an environment with CrtProcessBuilder) | AC-01, AC-03, AC-05 |

## Definition of Done

- [x] Unit and MCP end-to-end tests
- [x] Help, command docs, `Commands.md`, wiki anchors, capability map
- [x] Proven on a stand
- [ ] Merged
