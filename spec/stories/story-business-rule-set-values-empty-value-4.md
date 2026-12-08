# Story 4: Prove the field clears at runtime, then decide which types may clear

**Feature**: business-rule-set-values-empty-value
**Jira**: ENG-106293
**Spec**: [spec-business-rule-set-values-empty-value.md](../prd/spec-business-rule-set-values-empty-value.md) - CAP-05, Success Signal, Companion Note "Open question - types other than Lookup"
**ADR**: none - **this story carries the type-coverage decision the spec left open.** If the stand result makes the
decision non-obvious (for example some nullable types clear and others silently do not), stop and write
`spec/adr/adr-business-rule-set-values-empty-value.md` before widening
**Test plan**: [tp-business-rule-set-values-empty-value.md](../test-plans/tp-business-rule-set-values-empty-value.md) (Phase 4 - written by `qa-planner`, not yet present)
**Status**: ready-for-dev
**Size**: M
**Depends on**: stories 1 and 2
**Blocks**: nothing - but it **gates** any widening of the clearable set beyond Lookup

---

## As a

developer accepting ENG-106293

## I want

the clearing rule verified on a live Creatio stand, and the set of clearable attribute types decided by that result
rather than by inference

## So that

we ship a rule that actually clears the field, and we never let a type save an empty value that the runtime quietly
ignores

## Acceptance criteria

1. On a live environment (`clio-mcp-e2e-live-stand`), one `create-entity-business-rules` call creates both halves of
   the pattern - "when `UsrAutoAssignContact` is true set `UsrContact` to a Contact" and "when it is false set
   `UsrContact` to `{"type":"Const","value":null}`". The call returns success (CAP-05).
2. On the record page, ticking the Boolean driver sets the Lookup and unticking it **visibly clears** the field. The
   observation is recorded in this story's Dev Agent Record with the stand name and the date. A unit test cannot
   substitute for this - the existing `apply-filter` e2e proves only that the platform stores and re-reads the
   expression, never that a user-authored rule clears at runtime.
3. Reading the rule back and re-submitting it unchanged succeeds on the same stand (the live half of CAP-04).
4. At least one **non-Lookup nullable** target (Text, and Date if the stand allows) is exercised the same way, and the
   result is recorded the same way.
5. A type that clears at runtime is admitted to the clearable set in
   `BusinessRuleValidator.ValidateSetValueItem` / `ResolveSetValueConstantValidator` and emits the empty-value
   expression with `dataValueTypeName` equal to that target's type (C1 - `BuildEmptyLookupExpression` is generalised,
   the Lookup output stays byte-identical). Unit coverage is added for every admitted type, and the clearable-type
   pin story 1 seeded (its criterion 10, test-plan row TC-U-A18) is edited in the **same commit** that records the
   stand result.
6. A type that does **not** clear is refused explicitly: clio prints
   `Error: clearing is not supported for '<type>'` and exits non-zero. It must never save silently. Boolean and numeric
   targets are the likeliest exclusions and are asserted as refusals unless the stand proves otherwise.
7. If the clearable set widened, a follow-up **clio-knowledge** pull request updates the `business-rules` article that
   story 3 published as Lookup-only, with its own `libraryVersion` + `sequence` bump (C7). If nothing widened, state
   that explicitly so the article stays correct.
8. Nothing widens without a recorded stand result. An unverified type stays refused, and the pin story 1 shipped is
   what makes that mechanical rather than a matter of discipline.

## Tasks

- Stand run: register/select the live stand, create the paired rule through the MCP tool, exercise the record page,
  capture the observation. Prefer verification in the browser per `get-guidance name=core-rules`.
- Repeat for the candidate non-Lookup types; record each result (clears / does not clear / not testable on this stand).
- `clio/Command/BusinessRules/BusinessRuleValidator.cs` - widen or explicitly refuse per the results (criteria 5, 6).
- `clio/Command/BusinessRules/Converters/SimpleToFullBusinessRuleConverter.cs` - generalise
  `BuildEmptyLookupExpression` to take the target `dataValueTypeName` only if a type was admitted; the `apply-filter`
  call site must keep emitting `Lookup` and the identical shape (C4).
- Tests: `clio.tests/Command/BusinessRuleValidatorTests.cs` and
  `clio.tests/Command/SimpleToFullBusinessRuleConverterTests.cs` - one admitted-type case and one refused-type case per
  decided type.
- Knowledge record (AGENTS.md "Knowledge base"): the per-type runtime-clearing result is an external platform fact that
  the code cannot state and whose failure is silent. Add it, or extend the record story 1 wrote, in this PR.
- `spec/sprint-status.yaml`: record the decision outcome as a `note:` on this row when the story closes.

## Definition of Done

- [ ] Criteria 1-4 observed on a named live stand on a named date, recorded in the Dev Agent Record
- [ ] Criteria 5-6 implemented with unit coverage for every decided type; no type admitted without a stand result
- [ ] `apply-filter` output byte-identical after any generalisation of `BuildEmptyLookupExpression` (C4), proven by test
- [ ] `PageBusinessRuleValidator` untouched (C5)
- [ ] Follow-up clio-knowledge PR opened if the clearable set widened, or "no widening" stated (criterion 7)
- [ ] Knowledge record added/extended in this PR
- [ ] Targeted regression run recorded:
      `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer)"`
- [ ] MCP reviewed; `clio.mcp.e2e` updated if a new type became part of the shipped contract
- [ ] ClioRing compatibility gate: run or state `ClioRing compatibility reviewed, no Ring-consumed contract changed`
      with the inspected paths
- [ ] Agentic code review (pre-PR comprehensive, 3-lens) run; Blocker/High findings resolved
- [ ] PR description references this story file

## Dev Agent Record

- Implementation started:
- Implementation completed:
- Tests passing:
- Stand / date of the runtime observation:
- Type-coverage decision (per type, clears / refused / untested):
- Notes:
