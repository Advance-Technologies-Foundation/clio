# ADR: Call Creatio.ai (Sub-agent) element (ENG-108506)

**Status**: Accepted. The task owner decided Q1-Q15 on 2026-12-11 (Q8c the same day, after a designer capture).
**Date**: 2026-12-11
**Jira**: ENG-108506 AI Toolkit: build and change the "Call Creatio.ai" (Sub-agent) process element that calls a Studio agent
**Spec**: [spec-eng-108506-call-creatio-ai-element.md](../prd/spec-eng-108506-call-creatio-ai-element.md)
**Test plan**: [tp-eng-108506-call-creatio-ai-element.md](../test-plans/tp-eng-108506-call-creatio-ai-element.md)

Sources outside the public repositories (the CrtProcessBuilder package, CrtCopilot, CrtProcessDesigner, the core
platform) are cited by type name, not by path.

## Context

`ExecuteIntentUserTask` (CrtCopilot) calls a Sub-agent (an intent schema of type Skill) chosen in the designer. The
designer's client code generates the element's parameters from the Sub-agent: one per Sub-agent parameter, tagged
with the Sub-agent, beside fixed parameters (`IntentSchemaUId`, `ExecutionStatus`, `ExecutionStatusId`,
`ErrorMessage`, `WarningMessage`, `ResponseText`, `CopilotSessionId`, `CopilotRootSessionId`). Status branches are an
activity-result selection over the element's status GUIDs. Measured facts the design relies on: the platform seam
`GetResultParameterAllValues` throws for this task on every core from 8.3.3; a retarget in the designer keeps the old
tag on adopted parameters, so their mappings stay saved and are sent by name; a deleted Sub-agent fails the process
instead of taking an `IntentNotFound` branch; no shipped process maps a Read data collection into a Sub-agent, but two
product processes map collection inputs from sub-process outputs.

## Decisions

**D1 - A dedicated type and block (Q1).** `type: "callCreatioAi"` with a `creatioAi` block, write members `agent`,
`agentUId`, `files`, `resync`. The generic `userTask` route naming the task is refused. *Rejected*: the generic route
with mappings (cannot generate the parameters, check eligibility or write the branches).

**D2 - The package reads Sub-agents through the core `Creatio.Copilot` assembly behind one adapter (Q2) and never
calls CrtCopilot code; CrtProcessBuilder takes no dependency on CrtCopilot.** The element is refused, naming CrtCopilot,
on a stand without it. *Rejected*: a package dependency (would make the builder uninstallable on products without
Creatio.ai).

**D3 - Eligibility is the designer's set (Q3).** Skill, Workflows mode, Active, or In development for a user who may
develop AI skills (with a notice). One refusal names every failing condition and its remedy; a missing Sub-agent lists
eligible candidates (no new list tool, Q14).

**D4 - Status branches use the package's own table of 8 codes, en-US captions as aliases (Q4).** Written as the
designer writes them; describe returns codes. *Rejected*: asking the platform seam (throws).

**D5 - Retarget guards removed parameters only and re-tags adopted ones (Q5, Q5b); stale tagged parameters are
removed (Q6); any touch re-syncs and `resync: true` re-syncs alone (Q7).** Parameters tagged with another Sub-agent
or none are reported as `foreign`, not removed.

**D6 - `files` writes the designer's `Files<N>` slots (Q8, Q8c).** In the Send email attachment vocabulary
(`processParameter` / `sourceElement` + `sourceElementParameter` / `expression`; `value` refused); a file collection
binds the slot, a single File source binds only the slot's item locator. Replace semantics on `setElement`; `[]`
removes every slot; retarget and re-sync never touch slots. clio mirrors the entry key set and refuses a non-list
`files` before sending.

**D7 - Collections are strict by type (Q11).** A `CompositeObjectList` input takes only a `CompositeObjectList`
source; collisions with fixed names are refused (Q10); `CopilotRootSessionId` is auto-bound as the designer does (Q9);
a package outside the dependency closure is a notice (Q12); an unreadable dependency state raises none, so no notice
means only that none was found missing.

**D8 - The contracts name only the type, the block and the guide.** Every rule lives in the clio-knowledge guide
`process-call-creatio-ai`. The contract text is paid by swaps with no ceiling raise.

**D9 - Describe reports the block re-appliably.** Write members read back in the write shape; the Sub-agent identity,
`found`, `selectable`, `inputs`, `outputs` (the five fixed text outputs included), `results`, `inSync`, `drift`,
`foreign` and the `files` read-backs are describe-only, tolerated by clio's key check. When the stored Sub-agent no
longer resolves, `found: false` and `inSync`/`selectable` are null ("unknown").

**D10 - clio floor 1.6.6.268.** Create, modify and modify-as-new-version require the cut that carries the block. The
first tagged cut, 1.6.6.265, is burned: its archive carried two files with CRLF entries. 1.6.6.266 and 1.6.6.267 were
tagged and never released; 1.6.6.268 adds the case-variant resolution by `agentUId` and the core-reuse fixes.

## Consequences

- clio: a key set and a files-entry key set in `ProcessBlockKeyCheck`, the `DescribedCreatioAi` DTO with an overflow
  bag, the `callcreatioai` ManagerMap arm, contract and prompt clauses, the floor, the rebundle and the e2e class.
- The e2e cases need CrtCopilot on the stand and skip without it. They create their own fixture Sub-agents through the
  Creatio.ai skill designer service (and re-save a stand copy in another shape), so no product Sub-agent is needed; the
  run case needs a working AI service, and the designer-parity case a designer-built fixture process. A green
  process-designer lane does not prove they ran.
- Platform defects found on the way are reported to the CrtCopilot owners after this task (Q15), not fixed here.
