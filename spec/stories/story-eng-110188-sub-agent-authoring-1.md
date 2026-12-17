# Story 1: Create and change a Workflows-mode Creatio.ai Sub-agent

**Feature**: eng-110188-sub-agent-authoring
**Jira**: ENG-110188 AI Toolkit: create and configure a Creatio.ai Sub-agent
**Spec**: [spec-eng-110188-sub-agent-authoring.md](../prd/spec-eng-110188-sub-agent-authoring.md) - R1-R11
**ADR**: [adr-eng-110188-sub-agent-authoring.md](../adr/adr-eng-110188-sub-agent-authoring.md) - D1-D7
**Test plan**: [tp-eng-110188-sub-agent-authoring.md](../test-plans/tp-eng-110188-sub-agent-authoring.md)
**Status**: review
**Repo**: clio (this PR), then clio-knowledge (guidance article, separate PR)

---

## As a

developer who builds Creatio processes with an AI agent through clio

## I want

the agent to create a Workflows-mode Sub-agent and change its settings

## So that

a process can call a Sub-agent without anyone building it by hand first

---

## Acceptance Criteria

- AC1: create a Workflows Sub-agent in the given package through the designer service only (TC-U-07, TC-E-02).
- AC2: a created Sub-agent is callable by the Call Creatio.ai element with no manual step (TC-E-02 list check; QA TC-01).
- AC3: a change leaves every field not sent unchanged (TC-U-12, TC-U-13, TC-U-14, TC-E-02).
- AC4: a product Sub-agent is changed through a replacement, updated in place when it exists; the answer names the
  replacement, package, dependency and callers (TC-U-18, TC-U-19, TC-U-20).
- AC5: refusals write nothing: code clash, duplicate caption, package missing/not writable, missing prompt or
  description, duplicate parameter name or type not on the list (TC-U-01..TC-U-06, TC-U-10, TC-E-01).
- AC6: every refusal names the reason and the conflicting item (same tests).
- AC7: In development is saved with the notice when `CanDevelopAISkills` is missing (TC-U-09, TC-U-10).
- AC8: no Prompt agents mode and no Agents (TC-U-11, TC-U-15).
- AC9: callers listed on inputs/outputs change, deactivation and every replacement (TC-U-16, TC-U-17, TC-U-21..TC-U-24).
- AC11: `get-sub-agent` reads a Sub-agent by code (prompt, parameters, writable, replacements) or lists them by
  search, package and status, through DataService only (TC-U-37..TC-U-41, TC-E-02, TC-E-03).
- AC10: CLI help, docs, `Commands.md`, MCP unit and e2e coverage; guidance in clio-knowledge (TC-U-25..TC-U-28,
  TC-E-01, TC-E-02).

## Definition of Done

- [x] Commands, MCP tools, contracts, facts, capability map, docs, help, WikiAnchors
- [x] Unit tests in `clio.tests`
- [x] MCP e2e tests in `clio.mcp.e2e`, run on the reference stand
- [ ] clio-knowledge guidance article merged
