# SPEC: Clearing a Lookup (and other nullable attributes) from `set-values`

**Created**: 2026-12-08
**Jira**: ENG-106293
**Size estimate**: M (3-4 stories)
**Recommended next**: `/bmad-spec` is sufficient — proceed to `story-writer`. See the caveat under Companion Notes.

---

## Why

`create-entity-business-rules` cannot express "clear this field". Every representation of an empty
value is rejected by `BusinessRuleValidator.ValidateSetValueItem`, so the most common paired pattern —
set the lookup when a checkbox is ticked, clear it when it is unticked — can only be delivered half-way.
Agents hit four consecutive rejections and then burn their budget hunting for a workaround: in CAADT run
`run_20261112_053002` the agent spent 1357 s against a 1200 s SLA and still did not produce the clearing
rule.

The capability exists on the platform. `Terrasoft.Core.BusinessRules.Models.Expressions.BusinessRuleEmptyValueExpression`
is a first-class value expression, and clio already emits it today inside a `set-values` action — in the
auto-generated clear child rule of `apply-filter`
([`SimpleToFullBusinessRuleConverter.BuildEmptyLookupExpression`](../../clio/Command/BusinessRules/Converters/SimpleToFullBusinessRuleConverter.cs)),
read back from a live environment by
[`BusinessRuleAddonReadback`](../../clio.mcp.e2e/Support/Creatio/BusinessRuleAddonReadback.cs). The gap is
entirely in clio's own simple-contract surface: validation refuses the input, and the simple→full converter
has no path to that expression for a user-authored item.

## Capabilities

| ID | Intent (WHAT) | Success Signal (HOW WE KNOW) |
|----|--------------|------------------------------|
| CAP-01 | A `set-values` item can assign an empty value to a Lookup attribute | `create-entity-business-rules` accepts an item whose value is `{"type":"Const","value":null}` against a Lookup target and returns success; no validation error is raised |
| CAP-02 | The saved rule carries the platform's empty-value expression | Add-on readback of the created rule shows the item's `value.typeName` equal to `…Expressions.BusinessRuleEmptyValueExpression` and `value.type` equal to `Const` |
| CAP-03 | An all-zeros GUID against a Lookup target means "empty", not a missing record | `{"type":"Const","value":"00000000-0000-0000-0000-000000000000"}` on a Lookup target is accepted, produces the same persisted expression as CAP-02, and issues no lookup-existence ESQ query |
| CAP-04 | A rule containing an empty-value item survives read → update unchanged | `read-entity-business-rules` returns the item as `{"type":"Const","value":null}`, and feeding that payload straight back into `update-entity-business-rules` succeeds and leaves the persisted expression byte-identical |
| CAP-05 | The empty value actually clears the field at runtime | On a live environment, ticking/unticking the Boolean driver on a record page sets, then visibly clears, the Lookup field |
| CAP-06 | An agent finds the empty form on the first attempt | The MCP `value` `[Description]` states the empty form, and the published business-rules guidance article shows a set-then-clear example; the rejection message for a missing `Const` value names the empty form instead of only demanding a value |

## Constraints

- **C1 — Reuse the proven metadata shape, do not invent one.** The emitted expression must match what
  `BuildEmptyLookupExpression` already produces and what the e2e readback already asserts: `typeName` =
  `Terrasoft.Core.BusinessRules.Models.Expressions.BusinessRuleEmptyValueExpression`, `type` = `Const`,
  `dataValueTypeName` = the target attribute's type, `value` = all-zeros GUID for a Lookup. The Freedom UI
  `BusinessRuleExpressionType` enum has no `Empty` member — emptiness is carried by `typeName` only.
- **C2 — The null cannot travel as a serialized null.** `BusinessRuleConstants.JsonOptions` sets
  `DefaultIgnoreCondition = WhenWritingNull`, so a null `Value` is dropped from the outgoing payload. The
  empty marker must be the expression class, never an absent or null `value` field.
- **C3 — Omitted and explicit-null are the same input.** `BusinessRuleExpression.Value` is
  `JsonElement?`, so `{"type":"Const"}` and `{"type":"Const","value":null}` both arrive as C# `null` and
  cannot be told apart. Both must mean "empty", and the contract text must say so rather than implying the
  property is required.
- **C4 — Do not regress `apply-filter`.** `FullToSimpleBusinessRuleConverter` already recognises the
  empty-value expression and currently surfaces it as `Const` + all-zeros GUID. Changing that mapping must
  leave the `apply-filter` clear/populate child-rule collapse (`clearValue` / `populateValue` flags) intact.
- **C5 — Entity scope only.** `set-values` is not a supported page business-rule action
  (`BusinessRuleConstants.SupportedPageActionTypeNames` lists only the six field-selection actions), so
  `PageBusinessRuleValidator` is out of scope and must stay untouched.
- **C6 — This is an MCP contract change.** It relaxes validation on a shipped tool surface, so it carries the
  full `AGENTS.md` MCP obligations: `clio.mcp.e2e` coverage, the ClioRing consumer-compatibility gate, and the
  workspace-template guidance drift check.
- **C7 — Guidance ships from another repository.** The business-rules guidance article lives in
  `clio-knowledge`, so CAP-06 needs a companion pull request there with a `libraryVersion` + `sequence` bump;
  it cannot be satisfied inside this repository.

## Non-goals

- Will NOT add an `Empty` (or `Null`) value to the contract's `type` vocabulary — the platform keeps `type`
  at `Const`, and a clio-only type would diverge from both the platform model and the designer enum.
- Will NOT touch page business rules — `set-values` is an entity-rule action only (C5).
- Will NOT change the condition side of a rule; `is-filled-in` / `is-not-filled-in` already express
  emptiness there.
- Will NOT make the Freedom UI business-rule designer able to author an empty value in "Set values". The
  designer's `BusinessRuleValueDesignExpression.isValid()` requires a GUID for a Lookup; that is a platform
  limitation and stays one. clio-written rules remain readable by the designer.
- Will NOT add a dedicated `clear-values` action type.

## Success Signal

On a live Creatio environment, a single `create-entity-business-rules` call creates both halves of the
pattern — "when `UsrAutoAssignContact` is true set `UsrContact` to a Contact" and "when it is false set
`UsrContact` to `{"type":"Const","value":null}`" — the call returns success, add-on readback shows the second
item persisted as `BusinessRuleEmptyValueExpression`, reading the rule back and re-submitting it unchanged
succeeds, and on the record page unticking the checkbox clears the Contact field.

---

## Companion Notes

**Where the four rejections come from.** All three blockers are clio-side, none is a platform refusal:

1. [`BusinessRuleValidator.ValidateSetValueItem`](../../clio/Command/BusinessRules/BusinessRuleValidator.cs) —
   `item.Value.Value is null` → *"value.value is required when value.type is 'Const'"*.
2. `ResolveSetValueConstantValidator` — the Lookup branch demands a GUID string, which rejects `""`.
3. `BusinessRuleLookupReferenceValidator` — an all-zeros GUID is sent to ESQ and reported as a missing record,
   with a hint telling the agent to go find an Id. That hint is what sends agents on the long hunt, so CAP-06
   covers the message as well as the documentation. The validator already skips a C# `null` value, so only
   the all-zeros case needs new handling.

**Open question — types other than Lookup.** ENG-106293 asks for "other nullable types" too.
`BusinessRuleEmptyValueExpression` is not Lookup-specific, and nothing in the metadata model suggests a Text
or Date target would be treated differently, but only the Lookup shape is proven by the existing
`apply-filter` e2e. CAP-05 therefore gates widening: verify at least one non-Lookup nullable type on a stand
before accepting it, and if a type does not clear at runtime, reject it with an explicit "clearing is not
supported for `<type>`" message rather than letting it save silently. Boolean and numeric targets are the
likeliest exclusions.

**Deliberately unverified.** The platform *stores* and *re-reads* this expression inside a `set-values`
action — the `apply-filter` e2e proves both. What no existing test proves is that the runtime clears the
field when the rule is user-authored rather than auto-generated. That is exactly CAP-05 and it needs a live
stand (`clio-mcp-e2e-live-stand`), not a unit test.

**Caveat on pipeline choice.** `/bmad-spec` declines features that change MCP tool signatures. This one does
not change a signature — it widens the accepted values of an existing `value` field and rewrites its
description — so the quick path applies. If story-writer finds the work spilling past four stories (most
likely by widening to non-Lookup types under CAP-05), upgrade to the full `/bmad` pipeline and write an ADR
for the type-coverage decision.
