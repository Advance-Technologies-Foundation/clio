# Story 1: A set-values item can clear a Lookup

**Feature**: business-rule-set-values-empty-value
**Jira**: ENG-106293
**Spec**: [spec-business-rule-set-values-empty-value.md](../prd/spec-business-rule-set-values-empty-value.md) - CAP-01, CAP-02, CAP-03, C1, C2, C3, C5
**ADR**: none - `/bmad-spec` produced no ADR; the design decision (reuse `BusinessRuleEmptyValueExpression`, keep `type` at `Const`) is recorded in the spec's C1 and Non-goals
**Test plan**: [tp-business-rule-set-values-empty-value.md](../test-plans/tp-business-rule-set-values-empty-value.md) (Phase 4 - written by `qa-planner`, not yet present)
**Status**: done
**Size**: M
**Depends on**: nothing
**Blocks**: stories 2, 3 and 4

---

## As a

coding agent authoring entity business rules through `create-entity-business-rules`

## I want

a `set-values` item to accept an empty value for a Lookup target and to persist it as the platform's empty-value
expression

## So that

I can deliver both halves of the set-when-ticked / clear-when-unticked pattern in one call instead of hitting four
consecutive validation rejections and hunting for a workaround

## Acceptance criteria

1. A `set-values` item whose value is `{"type":"Const","value":null}` against a Lookup target is accepted;
   `{"type":"Const"}` (property omitted) is accepted identically, because both arrive as C# `null` and cannot be told
   apart (C3).
2. `{"type":"Const","value":"00000000-0000-0000-0000-000000000000"}` against a Lookup target is accepted and produces
   the same persisted expression as criterion 1 (CAP-03). `ResolveSetValueConstantValidator`'s Lookup branch no longer
   refuses it, and a non-GUID string is still refused.
3. No lookup-existence ESQ query is issued for an all-zeros GUID on a `set-values` item: with a substituted
   `IApplicationClient`, `BusinessRuleLookupReferenceValidator` makes no `SelectQuery` call for that item, and the
   misleading *"record ... was not found ... Use odata-read or execute-esq to find the lookup record Id"* message is
   not raised. The skip is scoped to the set-values action path
   (`TryBuildActionLookupReference`); `rule.condition.conditions[*].rightExpression.value` keeps its current behaviour,
   because the spec's non-goals keep the condition side unchanged.
4. The persisted value expression for an empty Lookup carries
   `typeName = Terrasoft.Core.BusinessRules.Models.Expressions.BusinessRuleEmptyValueExpression`, `type = Const`,
   `dataValueTypeName = Lookup` and `value = 00000000-0000-0000-0000-000000000000` - byte-identical to what
   `BuildEmptyLookupExpression` already emits for the `apply-filter` clear child rule (CAP-02, C1), including emitting
   **no** `referenceSchemaName`. A test asserts the user-authored item and the `apply-filter` child item serialize to the
   same expression shape.
5. The value never travels as a serialized null: `BusinessRuleConstants.JsonOptions` drops a null `Value`
   (`DefaultIgnoreCondition = WhenWritingNull`), so emptiness is carried by `typeName` only (C2). A test asserts the
   outgoing payload for the item contains the empty-value `typeName` and a non-null `value`.
6. A **non-Lookup** target with the empty form is still refused, and the message names the empty form and the current
   type limitation instead of only demanding a value - for example
   `Error: rule.actions[*].items[*].value.value is required when value.type is 'Const'. An empty value (null, omitted, or the all-zeros GUID) clears the target and is currently supported for Lookup targets only.`
   The command exits non-zero. Widening to other nullable types is story 4 and must not be anticipated here.
7. `apply-filter` does not regress: `BuildEmptyLookupExpression` is reused (generalised at most to take the data value
   type), and the existing clear-child-rule metadata is unchanged (C4).
8. `PageBusinessRuleValidator` is not touched - `set-values` is an entity-rule action only (C5).
9. MCP end-to-end: `clio.mcp.e2e/EntityBusinessRuleToolE2ETests.cs` creates the paired rule (set the Lookup when the
   Boolean is true, clear it when false) and `BusinessRuleAddonReadback` shows the second item's `value.typeName` equal
   to the empty-value expression and `value.type` equal to `Const`.
10. **The clearable-type set is pinned, not implied.** `ValidateSetValueItem` consults an explicit, named collection
    of clearable target types holding **Lookup only**, and a test asserts that collection's exact contents - a type
    with no recorded live-stand result is asserted absent. Widening is then a deliberate edit to the pin, made in
    story 4 in the same commit that records the stand result, so it cannot happen by accident while story 4 is still
    open (test-plan risk R9, row TC-U-A18).

## Tasks

- `clio/Command/BusinessRules/BusinessRuleValidator.cs`
  - `ValidateSetValueItem`: replace the unconditional `item.Value.Value is null` refusal with a check against the
    clearable-target set (Lookup only in this story); on a clearable target fall through to the empty path, otherwise
    throw with the message of criterion 6.
  - Make that clearable-target set an explicit, named collection and pin its contents by test (criterion 10), so
    story 4 widens it by editing the pin rather than by relaxing a condition.
  - `ResolveSetValueConstantValidator`: the Lookup branch accepts the all-zeros GUID as the empty form and keeps
    rejecting every other non-GUID input.
- `clio/Command/BusinessRules/BusinessRuleLookupReferenceValidator.cs`
  - `TryBuildActionLookupReference` returns `false` for `Guid.Empty` so no existence probe is built. A C# `null` value is
    already skipped - do not duplicate that path. Leave `TryBuildConditionLookupReference` alone.
- `clio/Command/BusinessRules/Converters/SimpleToFullBusinessRuleConverter.cs`
  - `BuildSetValueItemValueExpression`: route the empty form (null/omitted/all-zeros GUID on a Lookup target) to the
    existing `BuildEmptyLookupExpression()` helper (generalise its signature only if story 4 will need it; do not change
    what it emits).
- Tests: `clio.tests/Command/BusinessRuleValidatorTests.cs`,
  `clio.tests/Command/BusinessRuleLookupReferenceValidatorTests.cs`,
  `clio.tests/Command/SimpleToFullBusinessRuleConverterTests.cs`.
- E2E: `clio.mcp.e2e/EntityBusinessRuleToolE2ETests.cs` with `clio.mcp.e2e/Support/Creatio/BusinessRuleAddonReadback.cs`.
- Knowledge record (AGENTS.md "Knowledge base", same PR): `docs/knowledge/Command/` - the three facts the code does not
  say and whose failure is silent: the Freedom UI `BusinessRuleExpressionType` enum has no `Empty` member so emptiness
  rides on `typeName` alone; `JsonOptions`' `WhenWritingNull` drops a null `Value` so the marker must be the expression
  class; and the designer's `BusinessRuleValueDesignExpression.isValid()` cannot author this value even though the
  metadata model expresses it, so a clio-written rule stays readable but not re-authorable there. `applies-to` the
  validator and both converters.

## Definition of Done

- [x] Acceptance criteria 1-10 covered by the listed tests, all green
- [x] Compiles with no new `CLIO001`-`CLIO005` warnings in the modified files; no camelCase CLI flags introduced
- [x] Unit tests use `[Category("Unit")]` (never `[Category("UnitTests")]`), AAA, a `because` on every assertion and a
      `[Description]` on every test; names follow `MethodName_ShouldBehavior_WhenCondition`
- [x] Targeted regression run recorded in the PR description:
      `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer)"`
- [x] MCP reviewed: the tool arguments did not change shape, only the accepted values - state the outcome explicitly;
      `clio.mcp.e2e` coverage added (criterion 9) per C6
- [x] ClioRing compatibility gate: inspect `clio-ring/ClioRing.Ipc`, `clio-ring/ClioRing` and
      `clio-ring/ClioRing.Desktop/actions.json` for a `create-entity-business-rules` / `clio-run` consumer and either run
      `dotnet test clio-ring/ClioRing.Tests/ClioRing.Tests.csproj -c Release` plus the Windows x64 NativeAOT publish, or
      state `ClioRing compatibility reviewed, no Ring-consumed contract changed` with the inspected paths
- [x] `PageBusinessRuleValidator` and the page business-rule surface untouched (C5)
- [x] Knowledge record added in this PR
- [x] Agentic code review (pre-PR comprehensive, 3-lens) run; Blocker/High findings resolved
- [x] PR description references this story file

## Dev Agent Record

- Implementation started: 2026-12-08
- Implementation completed: 2026-12-10, merged as `62b0775a` (pull request #2063); first release tag
  containing it is `8.1.0.169`
- Tests passing: `dotnet test clio.tests/clio.tests.csproj --filter
  "TestCategory=Unit&(Module=Command|Module=McpServer)"` - 16627 passed, 0 failed, recorded in the pull
  request description; re-verified on master 2026-12-11, `TestCategory=Unit&FullyQualifiedName~BusinessRule`
  - 636 passed, 0 failed
- Notes: the clearable-target set is pinned by `ClearableSetValueDataValueTypeNames_Should_Contain_Only_Lookup`
  (criterion 10). `PageBusinessRuleValidator` is untouched - confirmed against the merge diff (C5).
  No `CLIO001`-`CLIO005` warning in the modified files: the five `CLIO001` warnings master carries sit in
  `WidgetFilterValidator`, `MobileDiffApplyValidator`, `ClioSecretFileReader` and `ApplicationPing`.
