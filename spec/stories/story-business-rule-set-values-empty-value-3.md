# Story 3: An agent finds the empty form on the first attempt

**Feature**: business-rule-set-values-empty-value
**Jira**: ENG-106293
**Spec**: [spec-business-rule-set-values-empty-value.md](../prd/spec-business-rule-set-values-empty-value.md) - CAP-06, C6, C7
**ADR**: none - decision recorded in the spec (Non-goals: no `Empty` type token, no `clear-values` action)
**Test plan**: [tp-business-rule-set-values-empty-value.md](../test-plans/tp-business-rule-set-values-empty-value.md) (Phase 4 - written by `qa-planner`, not yet present)
**Status**: done
**Size**: M
**Repo**: clio **and** clio-knowledge - two pull requests, see criterion 4
**Depends on**: story 1 (the text must describe shipped behaviour)
**Blocks**: nothing

---

## As a

coding agent reading the `create-entity-business-rules` contract for the first time

## I want

the tool's own argument descriptions, its rejection messages and the published business-rules guidance to state how an
empty value is written

## So that

I write the clearing rule on the first attempt instead of discovering the form by trial and error, which is what burned
1357 s against a 1200 s SLA in CAADT run `run_20261112_053002`

## Acceptance criteria

1. `BusinessRuleExpression.Value`'s `[Description]` in `clio/Command/BusinessRules/BusinessRuleModels.cs` states the
   empty form: against a Lookup target, `null` **or an omitted `value`** clears the field, and the all-zeros GUID is
   accepted as the same thing. It no longer reads as though `value` is unconditionally required (C3).
2. `BusinessRuleSetValueItem.Value`'s `[Description]` names clearing as a supported use of `Const`.
3. No message on any path still sends an agent hunting for an Id in response to an empty value: the story 1 rejection
   wording for a non-clearable target and the `BusinessRuleLookupReferenceValidator` *"Use odata-read or execute-esq to
   find the lookup record Id"* hint are reviewed together, and that hint survives only for a genuinely missing record.
4. The `business-rules` guidance article in the **clio-knowledge** repository gains a set-then-clear example (set the
   Lookup when the Boolean driver is true, clear it when false, in a single call). That is a separate pull request in
   `clio-knowledge` with a `libraryVersion` + `sequence` bump - clio rejects a library whose content changed under a
   reused sequence (C7). The article states that clearing is Lookup-only until story 4 says otherwise.
5. `clio/Command/McpServer/Tools/BusinessRuleTool.cs` tool `[Description]` text for the entity business-rule tools
   mentions clearing a Lookup, and the trigger line still points at `get-guidance name=business-rules` rather than
   restating the guide.
6. `clio.tests/Command/McpServer/WorkspaceTemplateGuidanceDriftTests.cs` stays green; if the guidance generation moved,
   `clio.tests/Command/McpServer/Fixtures/curated-knowledge-names.json` is re-pinned in the same clio pull request (C6).
7. A unit test asserts the `value` description mentions the empty form, so the contract text cannot silently drift back.

## Tasks

- `clio/Command/BusinessRules/BusinessRuleModels.cs` - the two `[Description]` strings (criteria 1, 2).
- `clio/Command/McpServer/Tools/BusinessRuleTool.cs` - tool contract text (criterion 5).
- `clio/Command/BusinessRules/BusinessRuleValidator.cs` and `BusinessRuleLookupReferenceValidator.cs` - message review
  only; no behaviour change beyond story 1 (criterion 3).
- Tests: `clio.tests/Command/McpServer/` description assertion (criterion 7); re-pin
  `Fixtures/curated-knowledge-names.json` if needed.
- **clio-knowledge pull request** (separate repository, own review): edit the `business-rules` article under
  `guidance/`, bump `libraryVersion` and `sequence` in `bundle-source.json`, update the `routing` article if the entry
  point changed. This task does not vanish into the clio PR - link it in both PR descriptions.
- Docs: `create-entity-business-rules` / `update-entity-business-rules` / `read-entity-business-rules` are MCP-surface
  tools; check `clio/help/en`, `clio/docs/commands` and `clio/Commands.md` for a matching CLI page and update it, or
  state "docs reviewed, no update required".

## Definition of Done

- [x] Acceptance criteria 1-7 met; criterion 7's test green
- [x] clio-knowledge pull request **opened and linked** from the clio PR description (not deferred silently); it carries
      the `libraryVersion` + `sequence` bump
- [x] `WorkspaceTemplateGuidanceDriftTests` green; fixture re-pinned if the generation moved
- [x] MCP reviewed: tool/prompt/resource text aligned with the shipped contract; state the outcome explicitly
- [x] ClioRing compatibility gate: tool description text is part of discovery/contract output consumed by Ring - run
      `dotnet test clio-ring/ClioRing.Tests/ClioRing.Tests.csproj -c Release` and the Windows x64 NativeAOT publish, or
      state `ClioRing compatibility reviewed, no Ring-consumed contract changed` with the inspected paths
- [x] Docs reviewed (statement recorded either way)
- [x] Targeted regression run recorded:
      `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer)"`
- [x] Agentic code review run (docs-heavy diff - record the tier chosen and why)
- [x] PR description references this story file

## Dev Agent Record

- Implementation started: 2026-12-08
- Implementation completed: the clio half 2026-12-10 in pull request #2063 (tool `[Description]` text,
  tool-contract validator contexts, trigger line); the clio-knowledge half as
  Advance-Technologies-Foundation/clio-knowledge#399, merged and published 2026-12-11 as guidance
  generation **1.15.326**
- Tests passing: criterion 7 is pinned by
  `BusinessRuleExpression_Value_Description_Should_State_The_Empty_Form`;
  `WorkspaceTemplateGuidanceDriftTests`, `GuidanceGetToolTests` and `ToolContractPayloadBudgetTests`
  re-run against the re-pinned fixture 2026-12-11 - 49 passed, 0 failed
- Notes: criterion 6's re-pin could not be made "in the same clio pull request" as the ADR text asks,
  because the generation moves only when the clio-knowledge pull request merges, and that one was held
  until #2063 was released (it carried the `<CLIO-CLEAR-LOOKUP-TBD>` placeholder for the version number).
  The re-pin is therefore in this follow-up pull request: `curated-knowledge-names.json` moves
  1.15.317 / 1015317000 -> 1.15.326 / 1015326000 and gains the four names the published library serves and
  the pin lacked - `business-rules-details` (this feature's own article split) and the three
  `page-modification-*` guides - each with its `creatio.`-prefixed topic id. Nothing was removed.
  The minimum clio version named inline in the article is `8.1.0.169`, established by tag containment
  rather than by release date.
