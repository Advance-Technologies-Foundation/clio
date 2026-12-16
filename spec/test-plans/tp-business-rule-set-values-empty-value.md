# Test Plan: Clearing a Lookup (and other nullable attributes) from `set-values` (ENG-106293)

**Feature**: business-rule-set-values-empty-value
**Jira**: ENG-106293
**Spec**: [spec-business-rule-set-values-empty-value.md](../prd/spec-business-rule-set-values-empty-value.md) - CAP-01..CAP-06, C1..C7
**ADR**: none - `/bmad-spec` produced no ADR; the design decision is recorded in the spec (C1, Non-goals). Story 4 may
still produce `spec/adr/adr-business-rule-set-values-empty-value.md` if the stand result makes the type-coverage
decision non-obvious; this plan's slice D rows are then re-read against it.
**Stories**: [1](../stories/story-business-rule-set-values-empty-value-1.md),
[2](../stories/story-business-rule-set-values-empty-value-2.md),
[3](../stories/story-business-rule-set-values-empty-value-3.md),
[4](../stories/story-business-rule-set-values-empty-value-4.md)
**Author**: QA Planner Agent
**Status**: Draft - slices A, B and C are final; slice D's unit rows are parameterised by a stand result that does not
exist yet and are refined when story 4 runs
**Created**: 2026-12-08

---

## Rules

- **Unit rows** live in `clio.tests` with `[Category("Unit")]` (never `UnitTests`), `[Property("Module", "Command")]`
  on the business-rule fixtures and `[Property("Module", "McpServer")]` on the contract-text fixture. AAA structure,
  a `because` on every assertion, a `[Description]` on every test method, names in
  `MethodName_ShouldExpectedBehavior_WhenCondition`, no OS-specific paths. NUnit 4.5.1 + FluentAssertions 7.2.0 +
  NSubstitute 5.3.0.
- **Id classes** follow the repository's existing plans (`tp-eng-105475-soap-web-service.md`,
  `tp-eng-95985-send-email-attachments.md`): `TC-U-*` = `clio.tests` unit, `TC-I-*` = `clio.mcp.e2e` end-to-end,
  `TC-M-*` = manual / live-stand. The slice letter is the story: **A** = story 1, **B** = story 2, **C** = story 3,
  **D** = story 4. Ids are stable; a row that dies is struck, not renumbered.
- **E2E rows** live in `clio.mcp.e2e/EntityBusinessRuleToolE2ETests.cs` and use that project's fixture categories -
  `[Category("McpE2E.NoEnvironment")]` for contract/binding rows that start the real server with no environment, and
  `[Category("McpE2E.Sandbox")]` for rows that write to the stand. Sandbox rows create and remove their own fixture;
  no shipped package, no hand-made record left behind.
- **The MCP e2e suite is advisory and non-blocking.** `.github/workflows/teamcity-mcp-e2e.yml` triggers TeamCity
  `Team_Atf_ClioMcpE2eTests` and posts the result back as an informational commit status: it **cannot fail a merge**,
  it is path-filtered, and its ~45-minute full-Creatio deploy can be superseded by a later push before it reports.
  Every `TC-I-*` row therefore carries a named `TC-U-*` mirror in the [E2E mirror table](#e2e-mirror-table); nothing
  load-bearing rests on an e2e row alone.
- **Targeted regression command** for every story in this feature (AGENTS.md "Smart regression testing policy"; write
  `TestCategory`, never the `Category` alias):
  `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer)" --no-build`
- "Existing" in the **New?** column means the test is already in the tree and is extended, or only re-run as a guard.

---

## Scope

### In scope

- `BusinessRuleValidator.ValidateSetValueItem` / `ResolveSetValueConstantValidator` - accepting the empty form on a
  clearable target and refusing it, with the new wording, on a non-clearable one.
- `BusinessRuleLookupReferenceValidator.TryBuildActionLookupReference` - suppressing the existence probe for the
  all-zeros GUID on a `set-values` item only.
- `SimpleToFullBusinessRuleConverter.BuildSetValueItemValueExpression` / `BuildEmptyLookupExpression` - emitting the
  platform's `BusinessRuleEmptyValueExpression`.
- `FullToSimpleBusinessRuleConverter.ConvertExpression` - mapping that expression back to `{"type":"Const","value":null}`.
- The MCP contract text (`BusinessRuleModels.cs` `[Description]`s, `BusinessRuleTool.cs` tool text) and the rejection
  wording.
- The live-stand proof that the field actually clears, and the per-type clearable decision it gates.

### Out of scope

| Excluded | Reason |
|---|---|
| `PageBusinessRuleValidator` and any new page-rule capability | C5 - `set-values` is not a supported page action. Only a **regression** row (TC-U-A17) asserts page rules are unaffected. |
| The condition side (`rule.condition.conditions[*].rightExpression.value`) | Spec non-goal - `is-filled-in` / `is-not-filled-in` already express emptiness. TC-U-A09 pins that it is **unchanged**. |
| An `Empty` / `Null` token in the `type` vocabulary, a `clear-values` action | Spec non-goals. |
| Making the Freedom UI designer author an empty value | Platform limitation (`BusinessRuleValueDesignExpression.isValid()`); captured as a knowledge record, not tested. |
| The `clio-knowledge` article itself | C7 - it ships from another repository. TC-U-C05 only pins that clio's drift gate stays green. |

---

## Risk Assessment

| # | Risk | Likelihood | Impact | Mitigation (the row that guards it) |
|---|---|---|---|---|
| R1 | **The `Const` branch split in `FullToSimpleBusinessRuleConverter.ConvertExpression` breaks ordinary `Const` reads.** The empty typeName is currently OR-ed into the same branch as `BusinessRuleValueExpressionTypeName` **and** the bare `type == "Const"` fallback. Splitting it can swallow either sibling. | Med | **High** | TC-U-B02, TC-U-B03, TC-U-B04, plus the existing `Read_Should_Convert_Const_Expression_When_Server_Omits_Type_Marker` (the fallback-only fixture) re-run as a guard. |
| R2 | **`apply-filter`'s clear/populate collapse rides the same code path (C4).** The auto-generated `_ClearValue` child rule's value *is* a `BusinessRuleEmptyValueExpression`, and the collapse keys on child-rule names while the child's value travels through the changed branch. | Med | **High** | TC-U-B06 and TC-U-B07 pin the collapse and the child expression by test, not by inspection; TC-U-A16 pins the emitted child shape after story 1's refactor; TC-I-A01's readback reuses the existing `BusinessRuleAddonReadback` empty-value assertion (`clio.mcp.e2e/Support/Creatio/BusinessRuleAddonReadback.cs:521`). |
| R3 | **Page business-rule *reads* share the changed converter.** `BaseBusinessRuleService.ReadRules` -> `BusinessRuleAddonService` -> `FullToSimpleBusinessRuleConverter.Convert` is the single read path for **both** entity and page rules. C5 protects `PageBusinessRuleValidator`, but it does not protect the shared read. | Med | Med | TC-U-B08 (page rule with a `Const` condition operand still reads its value) and TC-U-A17 (page `set-values` refusal message unchanged). |
| R4 | **Over-skipping the lookup existence probe.** `TryBuildActionLookupReference` returning `false` too eagerly would let a genuinely wrong GUID through unverified. | Med | **High** | TC-U-A10 asserts a real GUID still issues exactly one `SelectQuery`; TC-U-A09 asserts the condition side is untouched. |
| R5 | **The empty marker is dropped on the wire.** `BusinessRuleConstants.JsonOptions` sets `DefaultIgnoreCondition = WhenWritingNull` (C2), so a null `Value` silently disappears from the payload and the rule saves as "no value" instead of "empty". | Low | **High** | TC-U-A13 asserts the serialized payload carries the empty `typeName` **and** a non-null `value`. |
| R6 | **The runtime quietly ignores the saved expression.** Nothing in the tree proves a *user-authored* rule clears the field; the `apply-filter` e2e proves storage and re-read only. | Med | **High** | TC-M-D01..TC-M-D05 on a live stand - the only evidence that counts. TC-U-A18 makes an unverified type impossible to admit silently. |
| R7 | **The e2e suite reports nothing in time.** Advisory, path-filtered, ~45 minutes, supersedable. | **High** | Med | Every `TC-I-*` has a `TC-U-*` mirror (table below). Sandbox rows also go on the PR checklist as a manual gate. |
| R8 | **Contract text drifts back.** The whole ticket is a discoverability failure; a later edit can quietly restore "value is required". | Med | Med | TC-U-C01, TC-U-C02, TC-U-C03 assert the `[Description]` text by reflection; TC-U-C04 pins that the misleading Id-hunting hint is gone from the empty-value path. |
| R9 | **Widening past Lookup without a stand result.** Story 4 carries the decision, but stories 1 and 3 can merge while story 4 slips, leaving nothing mechanical between a later contributor and admitting Text "because the metadata allows it". | Med | **High** | TC-U-A18 ships the pin **with story 1**, seeded Lookup-only, so the gap never opens; story 4 edits that pin instead of introducing it. The sprint-status note and story 4's DoD still require a recorded per-type outcome. |
| R10 | MCP tool **signature** change breaking ClioRing | Low | Med | No signature changes - only accepted values and description text. The ClioRing gate is a story DoD item, not a test row; TC-I-C01 pins that the contract output still renders. |

---

## Slice A (story 1) - a `set-values` item can clear a Lookup

Unit rows live in `clio.tests/Command/BusinessRuleValidatorTests.cs` (validation),
`clio.tests/Command/BusinessRuleLookupReferenceValidatorTests.cs` (the existence probe) and
`clio.tests/Command/SimpleToFullBusinessRuleConverterTests.cs` (the emitted expression). The attribute-map fixture
needs a Lookup target with a `ReferenceSchemaName` plus one non-Lookup target per refused type.

| Id | Level | Case | AC | New? |
|---|---|---|---|---|
| TC-U-A01 | unit | `{"type":"Const","value":null}` on a Lookup target passes `ValidateSetValueItem` with no throw | 1 | new |
| TC-U-A02 | unit | `{"type":"Const"}` with the property omitted passes identically - both arrive as C# `null` on `JsonElement? Value` and cannot be told apart (C3); the two inputs are asserted in one parameterised test so they can never diverge | 1 | new |
| TC-U-A03 | unit | `{"type":"Const","value":"00000000-0000-0000-0000-000000000000"}` on a Lookup target passes | 2 | new |
| TC-U-A04 | unit | A non-GUID string (`"not-a-guid"`, `""`, `"   "`) on a Lookup target is **still refused** with the unchanged message `rule.actions[*].items[*].value.value must be a GUID string when the target attribute is a Lookup.` | 2 | new |
| TC-U-A05 | unit | The empty form on a **non-Lookup** target is refused and the message names the empty form and the Lookup-only limitation: `Error: rule.actions[*].items[*].value.value is required when value.type is 'Const'. An empty value (null, omitted, or the all-zeros GUID) clears the target and is currently supported for Lookup targets only.` One `[TestCase]` per type: Text, Integer, Float, Boolean, Date, DateTime, Time. Asserted on both the null and the omitted form | 6 | new |
| TC-U-A06 | unit | A real GUID on a Lookup target is still accepted and does **not** take the empty path (guards against the empty branch swallowing every Lookup constant) | 2 | new |
| TC-U-A07 | unit | With a substituted `IApplicationClient`, a `set-values` item whose Lookup value is the all-zeros GUID issues **zero** `ExecutePostRequest` calls, builds no `SelectQuery`, and raises no `record ... was not found ... Use odata-read or execute-esq` message | 3 | new |
| TC-U-A08 | unit | A `set-values` item whose value is C# `null` still issues no probe - the pre-existing skip, pinned so the new branch does not duplicate or shadow it | 3 | new |
| TC-U-A09 | unit | **Scope guard.** The same all-zeros GUID in `rule.condition.conditions[*].rightExpression.value` **still** issues one `SelectQuery` and, on an empty `rows` response, still throws the not-found message. The skip is scoped to `TryBuildActionLookupReference`; `TryBuildConditionLookupReference` is untouched | 3 | new |
| TC-U-A10 | unit | A real GUID on a `set-values` Lookup item still issues exactly one `SelectQuery` against the target's reference schema (no over-skip) | 3 | existing, extended |
| TC-U-A11 | unit | `SimpleToFullBusinessRuleConverter` emits, for the empty form on a Lookup target, `typeName = Terrasoft.Core.BusinessRules.Models.Expressions.BusinessRuleEmptyValueExpression`, `type = Const`, `dataValueTypeName = Lookup`, `value = 00000000-0000-0000-0000-000000000000` and **no** `referenceSchemaName` (the ordinary `Const` path sets one from the target descriptor; the empty path must not) | 4 | new |
| TC-U-A12 | unit | The user-authored empty item's value expression and the `apply-filter` `_ClearValue` child item's value expression serialize, through `BusinessRuleConstants.JsonOptions`, to the **same** JSON once `uId` is normalised - one assertion, both producers (C1) | 4 | new |
| TC-U-A13 | unit | The outgoing payload for the item contains the empty-value `typeName` **and** a non-null `value` member; nothing travels as a serialized null, because `JsonOptions`' `WhenWritingNull` would have dropped it (C2) | 5 | new |
| TC-U-A14 | unit | The null form, the omitted form and the all-zeros-GUID form produce the **identical** metadata expression (modulo `uId`) | 1, 2 | new |
| TC-U-A15 | unit | A real lookup GUID still produces `BusinessRuleValueExpression` **with** the target's `referenceSchemaName` - the empty branch is keyed on the empty form only | 4 | existing, extended |
| TC-U-A16 | unit | After the refactor, `apply-filter` with `clearValue: true` still generates the `Autogenerated_<uId>_ClearValue` child whose value expression is byte-identical to today's `BuildEmptyLookupExpression()` output (C4) | 7 | existing, extended |
| TC-U-A17 | unit | **C5 guard.** `PageBusinessRuleValidator` still refuses a `set-values` action with the unchanged message `Unsupported rule.actions[*].type 'set-values'. Supported values: hide-element, show-element, make-editable, make-read-only, make-required, make-optional. ...` (`Validate_Should_Reject_Unsupported_Page_Action_Type`, re-run only) | 8 | existing |
| TC-U-A18 | unit | **R9 gate, seeded here.** The clearable-type set is asserted against an explicit pinned collection holding **Lookup only**; a type with no recorded live-stand result is asserted absent. Widening therefore needs a deliberate edit to the pin, which story 4 makes in the same commit that records the result | 10 | new |
| TC-I-A01 | e2e (`McpE2E.Sandbox`) | One `create-entity-business-rules` call creates the paired rule - set the Lookup to a Contact when the Boolean driver is true, set it to `{"type":"Const","value":null}` when false. `BusinessRuleAddonReadback` asserts the second item's `value.typeName` is the empty-value expression, `value.type` is `Const`, `dataValueTypeName` is `Lookup` and no `referenceSchemaName` is present. Fixture created and removed by the test | 9 | new |
| TC-I-A02 | e2e (`McpE2E.NoEnvironment`) | The create tool **binds** a `set-values` payload whose `value` is `{"type":"Const","value":null}` and whose sibling item omits `value` entirely, reaching the invalid-environment report rather than a deserialization/binding error (the existing `..._Should_Bind_SetValues_Payload_And_Report_Invalid_Environment` pattern). Proves an explicit JSON null survives MCP argument binding, with no stand | 1, 9 | new |

---

## Slice B (story 2) - the empty value survives read then update

Unit rows live in `clio.tests/Command/FullToSimpleBusinessRuleConverterTests.cs` (read) and
`clio.tests/Command/SimpleToFullBusinessRuleConverterTests.cs` (round-trip).

| Id | Level | Case | AC | New? |
|---|---|---|---|---|
| TC-U-B01 | unit | A persisted `BusinessRuleEmptyValueExpression` in a `set-values` item reads back as `{"type":"Const","value":null}` - **not** as the all-zeros GUID it is stored with - and the item's and the expression's `uId` are preserved | 1 | new |
| TC-U-B02 | unit | **Negative / R1.** A `BusinessRuleValueExpression` whose stored `value` happens to be the all-zeros GUID still reads back as that GUID **string**. The new branch is keyed on `typeName`, never on the value | 3 | new |
| TC-U-B03 | unit | A `BusinessRuleValueExpression` carrying a real lookup GUID reads back as that string | 3 | existing, extended |
| TC-U-B04 | unit | **Ordering pin.** An expression object carrying the empty `typeName` *and* `type: "Const"` takes the empty branch (`value: null`); an object with **no** `typeName` and `type: "Const"` still takes the fallback and keeps its value (guards `Read_Should_Convert_Const_Expression_When_Server_Omits_Type_Marker`) | 1 | new |
| TC-U-B05 | unit | Converter round-trip without a stand: full -> simple -> full of a `set-values` rule with an empty Lookup item yields a byte-identical expression - same `typeName`, `type`, `dataValueTypeName`, `value` and block `uId`s | 2 | new |
| TC-U-B06 | unit | **C4 regression.** A rule whose children are `Autogenerated_<uId>_ClearValue` / `_PopulateValue` still reads back as a single `apply-filter` action with `clearValue` / `populateValue` true, and the children are still not surfaced as separate rules - asserted on both existing fixtures (`Read_Should_Skip_Child_Rules_And_Fold_ApplyFilter_Flags_Into_Parent_Action` and `Read_Should_Derive_ApplyFilter_Flags_From_Child_Rules_When_Server_Drops_Flags`) | 4 | existing, extended |
| TC-U-B07 | unit | **C4 round-trip.** simple(`apply-filter` with `clearValue: true`) -> full -> simple -> full leaves the generated clear child's value expression byte-identical and the flags intact | 4 | new |
| TC-U-B08 | unit | **R3 guard.** A **page** business rule read through the same `FullToSimpleBusinessRuleConverter` (shared by `BaseBusinessRuleService.ReadRules` for both rule families) still returns its `Const` condition operand's value; the branch split does not null a page rule's constant | 5 | new |
| TC-U-B09 | unit | An update payload that carries the read-back `uId`s resolves block identity from the payload rather than minting fresh GUIDs, so the re-submitted empty item keeps its `uId` | 2 | existing, extended |
| TC-I-B01 | e2e (`McpE2E.Sandbox`) | Extends the TC-I-A01 fixture: `read-entity-business-rules` returns the empty item as `{"type":"Const","value":null}` with its `uId`; the returned payload is fed back unchanged into `update-entity-business-rules`; readback shows `typeName`, `type`, `dataValueTypeName`, `value` and the block `uId`s unchanged | 1, 2, 6 | new |

---

## Slice C (story 3) - an agent finds the empty form on the first attempt

Unit rows live in `clio.tests/Command/McpServer/` (contract text, `Module=McpServer`) and
`clio.tests/Command/BusinessRuleValidatorTests.cs` (message wording).

| Id | Level | Case | AC | New? |
|---|---|---|---|---|
| TC-U-C01 | unit | By reflection over `BusinessRuleExpression.Value`'s `[Description]`: it states that against a Lookup target `null` **or an omitted `value`** clears the field and that the all-zeros GUID means the same thing, and it no longer reads as though `value` is unconditionally required | 1, 7 | new |
| TC-U-C02 | unit | `BusinessRuleSetValueItem.Value`'s `[Description]` names clearing as a supported use of `Const` | 2, 7 | new |
| TC-U-C03 | unit | The entity business-rule tool `[Description]` in `clio/Command/McpServer/Tools/BusinessRuleTool.cs` mentions clearing a Lookup **and** still carries the `get-guidance name=business-rules` trigger line without restating the guide's content | 5 | new |
| TC-U-C04 | unit | **Negative wording.** The non-clearable refusal of TC-U-A05 does **not** contain `Use odata-read or execute-esq to find the lookup record Id`, while `BusinessRuleLookupReferenceValidator`'s genuinely-missing-record message still does | 3 | new |
| TC-U-C05 | unit | `clio.tests/Command/McpServer/WorkspaceTemplateGuidanceDriftTests.cs` stays green; if the guidance generation moved, `Fixtures/curated-knowledge-names.json` is re-pinned in the same clio pull request | 6 | existing |
| TC-I-C01 | e2e (`McpE2E.NoEnvironment`) | `get-tool-contract` for `create-entity-business-rules` renders the `value` description containing the empty form - the text an agent actually receives, not just the attribute | 1, 5 | new |

> The `clio-knowledge` article (story 3, AC 4) is **not testable from this repository** (C7). It is a checklist item on
> the story's DoD and on the PR, verified by the linked pull request carrying the `libraryVersion` + `sequence` bump.

---

## Slice D (story 4) - prove the field clears, then decide which types may clear

**CAP-05 is stand-only.** No unit test can prove the platform runtime clears a field for a *user-authored* rule; the
existing `apply-filter` e2e proves storage and re-read only. TC-M-D01..D05 are the evidence, and TC-U-D01/D02 exist
only for types a TC-M row has already decided. TC-U-D04 is not a new test either: it is the TC-U-A18 pin that shipped
with story 1, edited here in the same commit that records a result.

### Live-stand procedure (`clio-mcp-e2e-live-stand`)

Preconditions, once per run:

1. Register/select the live stand and record its name, Creatio version and runtime (.NET Framework / .NET Core) here.
2. On a disposable section/object, have: a Boolean driver column (`UsrAutoAssignContact`), a Lookup target
   (`UsrContact` -> Contact), a Text target (`UsrNote`), a Date target (`UsrClearOn`), a Boolean target (`UsrFlag`)
   and an Integer target (`UsrCount`). Record which of these the stand actually has.
3. Publish/compile and restart as `get-guidance name=core-rules` requires before observing runtime behaviour.
4. Prefer verification **in the browser** (core-rules); a readback alone does not satisfy TC-M-D01.

| Id | Level | Case - observable steps | AC |
|---|---|---|---|
| TC-M-D01 | manual (live stand) | **Lookup.** One `create-entity-business-rules` call creates both halves (true -> set `UsrContact` to a named Contact; false -> `{"type":"Const","value":null}`) and returns success. Open a record page: (a) tick the driver -> the Contact field fills; (b) untick it -> the Contact field **visibly empties**; (c) save and reopen the record -> the field is still empty. Record stand, date, clio commit and the three observations | 1, 2 |
| TC-M-D02 | manual (live stand) | **Live CAP-04.** `read-entity-business-rules` on the same rule, re-submit the returned payload unchanged through `update-entity-business-rules`, re-read: success, and the value expression and block `uId`s are unchanged. Re-exercise TC-M-D01 (b) after the update to prove the rule still clears | 3 |
| TC-M-D03 | manual (live stand) | **Text.** Same procedure against `UsrNote`. Record clears / does not clear / not testable | 4 |
| TC-M-D04 | manual (live stand) | **Date.** Same procedure against `UsrClearOn`, if the stand allows | 4 |
| TC-M-D05 | manual (live stand) | **Expected exclusions.** Same procedure against the Boolean (`UsrFlag`) and Integer (`UsrCount`) targets. The expectation is "does not clear"; a surprise either way is recorded and decides the type, it is not explained away | 4, 6, 8 |

#### Per-type result table - fill in when story 4 runs; a blank decision means "refused"

| Target type | Stand / date | Rule saved? | Field cleared at runtime? | Decision | Row that enforces it |
|---|---|---|---|---|---|
| Lookup | | | | admitted (story 1 shipped it) | TC-U-A11, TC-U-A18, TC-U-D01 |
| Text | | | | | TC-U-D01 or TC-U-D02 |
| Date | | | | | TC-U-D01 or TC-U-D02 |
| DateTime | | | | | TC-U-D01 or TC-U-D02 |
| Time | | | | | TC-U-D01 or TC-U-D02 |
| Boolean | | | | expected refused | TC-U-D02 |
| Integer / Float | | | | expected refused | TC-U-D02 |

### Unit rows gated by the table above

| Id | Level | Case | AC | New? |
|---|---|---|---|---|
| TC-U-D01 | unit | For **every admitted** type: the empty form is accepted and `SimpleToFullBusinessRuleConverter` emits the empty-value expression with `dataValueTypeName` equal to that target's type. One `[TestCase]` per admitted type; the Lookup case asserts byte-identity with the slice-A output after `BuildEmptyLookupExpression` is generalised | 5 | new |
| TC-U-D02 | unit | For **every refused** type: the empty form is refused with `Error: clearing is not supported for '<type>'`, nothing is emitted, and the command exits non-zero. One `[TestCase]` per refused type, including every type the stand could not test | 6, 8 | new |
| TC-U-D03 | unit | **C4 after generalisation.** The `apply-filter` `_ClearValue` child still emits `dataValueTypeName = Lookup` and JSON byte-identical to the pre-generalisation output (the call site keeps passing Lookup) | 5 | existing, extended |
| TC-U-D04 | unit | **R9 gate, edited not introduced.** The same pinned collection TC-U-A18 shipped with story 1, now edited in the same commit that records a stand result. A type with no recorded result stays asserted absent | 8 | existing, extended |
| TC-I-D01 | e2e (`McpE2E.Sandbox`) | **Only if the clearable set widened.** Creates a rule clearing one newly-admitted non-Lookup target and asserts the readback's `value.typeName` and `dataValueTypeName`. If nothing widened, the row is marked *not applicable - no widening* and that statement goes in the story's Dev Agent Record | 5, 7 | conditional |

---

## E2E mirror table

The MCP e2e suite cannot fail a merge (see Rules). Every e2e row below is therefore an **additional** signal over a
unit row that carries the same assertion.

| E2E row | What only it can show | Unit mirror(s) | What the mirror proves without a stand |
|---|---|---|---|
| TC-I-A01 | The platform accepts and persists the user-authored empty expression | TC-U-A11, TC-U-A12, TC-U-A13 | The exact metadata clio emits, byte-equal to the shape the platform already stores for `apply-filter` |
| TC-I-A02 | An explicit JSON `null` survives real MCP argument binding over stdio | TC-U-A01, TC-U-A02 | Both the null and the omitted form reach the validator as C# `null` and are accepted |
| TC-I-B01 | A real read -> update cycle against the platform leaves the stored expression unchanged | TC-U-B01, TC-U-B05, TC-U-B09 | Converter-level round-trip equality including block `uId`s |
| TC-I-C01 | The description text an agent actually receives from `get-tool-contract` | TC-U-C01, TC-U-C02, TC-U-C03 | The `[Description]` source strings themselves |
| TC-I-D01 | A newly admitted non-Lookup type persists on the platform | TC-U-D01 | clio emits the right `dataValueTypeName` for that type |

**No row has an e2e-only guard.** TC-M-D01..D05 are the single exception by construction (CAP-05 is not automatable);
they are gated by the PR checklist and story 4's Dev Agent Record, not by CI.

---

## Regression Guard

Tests that MUST pass after this feature ships. Run the targeted filter above; these are the files to read first when
it goes red.

| Test file | Test / group | Why at risk |
|---|---|---|
| `clio.tests/Command/FullToSimpleBusinessRuleConverterTests.cs` | `Read_Should_Convert_Const_Expression_When_Server_Omits_Type_Marker` | Story 2 splits the empty typeName out of the shared `Const` branch this test exercises through the bare `type == "Const"` fallback (R1) |
| `clio.tests/Command/FullToSimpleBusinessRuleConverterTests.cs` | `Read_Should_Skip_Child_Rules_And_Fold_ApplyFilter_Flags_Into_Parent_Action`, `Read_Should_Derive_ApplyFilter_Flags_From_Child_Rules_When_Server_Drops_Flags` | The `apply-filter` collapse (C4); the clear child's value travels the changed branch (R2) |
| `clio.tests/Command/FullToSimpleBusinessRuleConverterTests.cs` | `Read_Should_RoundTrip_Converter_Metadata_With_Block_UIds`, `Read_Should_Map_Formula_SetValue_Source_To_Formula_Expression_With_Schema_Text` | Same `ConvertExpression` / set-values item read path |
| `clio.tests/Command/SimpleToFullBusinessRuleConverterTests.cs` | every `set-values` emission test and the `apply-filter` child-rule tests | `BuildSetValueItemValueExpression` gains a branch; `BuildEmptyLookupExpression` may be generalised (stories 1 and 4) |
| `clio.tests/Command/BusinessRuleValidatorTests.cs` | `SetValuesConstantCases` and every `Validate_Should_*_Constant_For_*_Attribute` | `ValidateSetValueItem` / `ResolveSetValueConstantValidator` change shape; the Lookup and Boolean/numeric/text/temporal branches must keep refusing what they refuse today |
| `clio.tests/Command/BusinessRuleLookupReferenceValidatorTests.cs` | `Validate_Should_Check_Lookup_Condition_And_SetValues_Constants`, `Validate_Should_Surface_Server_Failure_As_ArgumentException` | The probe-skip changes which references are enumerated; the first test's `Received(2)` count is directly exposed (R4) |
| `clio.tests/Command/PageBusinessRuleValidatorTests.cs` | `Validate_Should_Reject_Unsupported_Page_Action_Type` | C5 - the page refusal message must not move |
| `clio.tests/Command/PageBusinessRuleServiceTests.cs` | the `Const` condition-operand tests | Page reads share `FullToSimpleBusinessRuleConverter` (R3) |
| `clio.tests/Command/BusinessRuleAddonServiceTests.cs` | read / append paths | Calls `FullToSimpleBusinessRuleConverter.Convert` for both rule families |
| `clio.tests/Command/McpServer/BusinessRuleToolTests.cs`, `BusinessRuleToolApplyStaticFilterTests.cs` | all | Story 3 edits the tool `[Description]` text these fixtures read |
| `clio.tests/Command/McpServer/WorkspaceTemplateGuidanceDriftTests.cs` | all | Guidance/template drift oracle; story 3 touches shipped contract text (C6) |
| `clio.mcp.e2e/Support/Creatio/BusinessRuleAddonReadback.cs` | `AssertEntityApplyFilterRuleFamilyExistsAsync` (the empty-value `typeName` assertion on the clear child) | The same assertion is the C4 anchor on the stand; a change to the emitted shape breaks it |

---

## Coverage Matrix

| Capability | Unit | E2E | Manual / stand |
|---|---|---|---|
| CAP-01 accept the empty value on a Lookup | TC-U-A01, A02, A03, A04, A06 | TC-I-A02 | - |
| CAP-02 persist the platform's empty expression | TC-U-A11, A12, A13, A14, A15 | TC-I-A01 | - |
| CAP-03 all-zeros GUID means empty, no ESQ | TC-U-A03, A07, A08, A09, A10 | TC-I-A01 | - |
| CAP-04 read -> update unchanged | TC-U-B01..B05, B09 | TC-I-B01 | TC-M-D02 |
| CAP-05 the field actually clears | - *(not automatable)* | - | TC-M-D01, D03, D04, D05 |
| CAP-06 discoverable on the first attempt | TC-U-C01..C05 | TC-I-C01 | - |
| C4 `apply-filter` not regressed | TC-U-A16, B06, B07, D03 | TC-I-A01 (readback) | - |
| C5 page rules untouched | TC-U-A17, B08 | - | - |
| Type-coverage decision (story 4) | TC-U-A18 *(pin seeded in story 1)*, D01, D02, D03, D04 | TC-I-D01 *(conditional)* | TC-M-D01, D03, D04, D05 |

### Counts

| Tier | New | Existing, extended / re-run | Total rows |
|---|---|---|---|
| Unit (`TC-U-*`, `clio.tests`, `[Category("Unit")]`) | 28 | 8 | **36** |
| MCP e2e (`TC-I-*`, `clio.mcp.e2e`) | 5 (one conditional) | 0 | **5** |
| Manual / live stand (`TC-M-*`) | 5 | 0 | **5** |
| Regression-guard files | - | - | **12** |

Per slice: A = 18 unit + 2 e2e; B = 9 unit + 1 e2e; C = 5 unit + 1 e2e; D = 4 unit + 1 conditional e2e + 5 manual.

---

## Definition of Done for QA

- [ ] All `TC-U-*` implemented with `[Category("Unit")]` - never `[Category("UnitTests")]` - and the right
      `[Property("Module", ...)]` trait (`Command`, or `McpServer` for slice C's contract-text rows)
- [ ] Test names follow `MethodName_ShouldExpectedBehavior_WhenCondition`; AAA structure; a `because` on every
      assertion; a `[Description]` on every test method; nothing OS-specific
- [ ] All `TC-I-*` implemented in `clio.mcp.e2e/EntityBusinessRuleToolE2ETests.cs` with the project's fixture
      categories (`McpE2E.NoEnvironment` / `McpE2E.Sandbox`); every Sandbox fixture removes what it created
- [ ] Every `TC-I-*` row's named unit mirror exists and is green **independently** of the e2e run (the suite is
      advisory and cannot fail a merge)
- [ ] Regression guard green:
      `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer)" --no-build`,
      command recorded in the PR description
- [ ] C4 proven by TC-U-B06 / TC-U-B07 / TC-U-D03 - **by test, not by inspection**
- [ ] C5 proven by TC-U-A17 and TC-U-B08; no new page-rule capability test added, `PageBusinessRuleValidator` untouched
- [ ] `TC-M-D01..D05` executed on a **named** live stand on a **named** date, results written into the per-type result
      table above **and** into story 4's Dev Agent Record; the PR checklist carries them as a manual gate
- [ ] No attribute type admitted to the clearable set without a recorded stand result (the TC-U-A18 pin, shipped with
      story 1, edited in the same commit as the result)
- [ ] MCP reviewed and the outcome stated explicitly; `clio.mcp.e2e` coverage added (C6)
- [ ] ClioRing compatibility gate run, or explicitly waived with the inspected paths
- [ ] Knowledge records added in the same PRs (story 1's three silent-failure facts; story 4's per-type runtime result)
- [ ] PR includes the changed test files in its changed-files list and references the story file
