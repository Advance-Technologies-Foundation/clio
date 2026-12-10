# Story 4: Prove the field clears at runtime, then decide which types may clear

**Feature**: business-rule-set-values-empty-value
**Jira**: ENG-106293
**Spec**: [spec-business-rule-set-values-empty-value.md](../prd/spec-business-rule-set-values-empty-value.md) - CAP-05, Success Signal, Companion Note "Open question - types other than Lookup"
**ADR**: none - **this story carries the type-coverage decision the spec left open.** If the stand result makes the
decision non-obvious (for example some nullable types clear and others silently do not), stop and write
`spec/adr/adr-business-rule-set-values-empty-value.md` before widening
**Test plan**: [tp-business-rule-set-values-empty-value.md](../test-plans/tp-business-rule-set-values-empty-value.md) (Phase 4 - written by `qa-planner`, not yet present)
**Status**: review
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

- [x] Criteria 1-4 observed on a named live stand on a named date, recorded in the Dev Agent Record
- [x] Criteria 5-6 implemented with unit coverage for every decided type; no type admitted without a
      stand result - no type was admitted, so story 1's refusal coverage stands unchanged
- [x] `apply-filter` output byte-identical after any generalisation of `BuildEmptyLookupExpression`
      (C4) - no generalisation was made
- [x] `PageBusinessRuleValidator` untouched (C5)
- [x] Follow-up clio-knowledge PR opened if the clearable set widened, or "no widening" stated
      (criterion 7) - **no widening**
- [x] Knowledge record added/extended in this PR - three records, named in the Dev Agent Record below
- [x] Targeted regression run recorded:
      `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer)"`
- [x] MCP reviewed, no update required - no tool contract changed
- [x] ClioRing compatibility reviewed, no Ring-consumed contract changed: no source file changed in
      this story
- [x] Agentic code review - not applicable, the change is documentation only
- [x] PR description references this story file

## Dev Agent Record

- Implementation started: 2026-12-10
- Implementation completed: 2026-12-10. **No clio source changed** - nothing was admitted to the
  clearable set, which is the outcome, not an omission
- Tests passing: `dotnet test clio.tests/clio.tests.csproj -c Release --filter
  "TestCategory=Unit&(Module=Command|Module=McpServer)"` - 16634 passed, 0 failed, 15 skipped
- Stand / date of the runtime observation: `semse-a`
  (http://o-yermakov-nb.tscrm.com:8081, SEMSE trunk 10.3.1408, .NET Framework, MSSql), 2026-12-10.
  An earlier attempt the same day on `localEnv` reached criteria 1, 3 and 6 but could not reach the
  record page at all; that stand carries a non-stock Shell build on which no Freedom UI card renders,
  the stock Contacts card included.
- Type-coverage decision (per type, clears / refused / untested):
  - **Lookup - clears.** Observed end to end, see below.
  - **MediumText (a `Text250` column) - not admitted.** Exercised with the pin temporarily widened;
    the platform refused to save the rule.
  - **DateTime - not admitted.** Same, and the platform refused the non-empty set half as well.
  - **Boolean, numeric - untested.** They stay refused by the pin.
  - **Nothing widened.** `BusinessRuleValidator`, `SimpleToFullBusinessRuleConverter` and the
    story-1 pin are unchanged, so criterion 7 resolves to "no widening" and the clio-knowledge
    article stays correct as published.

### Criterion 2 - the field clears at runtime

On a throwaway app (`UsrEng106293Probe`) whose entity carries a Boolean driver and a Lookup to
Contact, with both halves created by one `create-entity-business-rules` call:

1. Ticking **Auto assign contact** filled **Contact** with `Supervisor` on the open card.
2. Saving stored it: `UsrContactId = 410006e1-ca4e-4502-a9ec-e54d922d2c00`.
3. Unticking **visibly cleared Contact** on the card.
4. Saving stored the cleared value: `UsrContactId = 00000000-0000-0000-0000-000000000000`.

Steps 2 and 4 are read back over OData, so the observation is not only that the control emptied but
that the empty value reached the database. This is the half the ticket was opened for.

### Criteria 1 and 3

One call created both halves (`succeeded: 2, failed: 0`). The clear rule read back as
`{"type": "Const", "uId": "..."}` with **no `value` member** - the story-2 shape rather than the
all-zeros GUID the platform stores - and that payload was accepted back unchanged by
`update-entity-business-rules`. Both were observed twice, on `localEnv` and again on `semse-a`.

### Criterion 4 - the non-Lookup targets, and why nothing widened

Clearing a non-Lookup target cannot be authored through clio today, so the only way to learn what the
runtime would do was to widen the pin in a local build and try. Two things came out of it, both
recorded as knowledge:

- The pin matches the column's **resolved** data value type. A `Text250` column resolves to
  `MediumText`, so a pin naming `Text` admits nothing while the refusal message grows to claim it
  does - [the-clearable-type-pin-names-resolved-column-types-not-create-aliases.md](../../docs/knowledge/Command/the-clearable-type-pin-names-resolved-column-types-not-create-aliases.md).
- With the pin naming `MediumText` and `DateTime`, clio accepted the payloads and **the platform
  refused to save every one of them** with `String was not recognized as a valid DateTime` - the
  text clear included, and a DateTime *set* carrying a valid `2026-12-31T12:00:00Z` along with it.
  So widening is not the one-line change criterion 5 assumed -
  [widening-the-clearable-set-takes-more-than-the-pin.md](../../docs/knowledge/Command/widening-the-clearable-set-takes-more-than-the-pin.md).

The local pin edit was reverted and the targeted suite re-run green before anything was written down.

### Criterion 6 - a type that does not clear is refused explicitly

Observed on `localEnv`: clearing a text target was refused with
`rule.actions[*].items[*].value.value is required when value.type is 'Const'. An empty value (null,
omitted, or the all-zeros GUID) clears the target and is currently supported for Lookup targets only.`
and nothing was saved.

### Stand hygiene

Both stands were left as found: every rule, the probe record and the whole throwaway app with its
package were deleted, and `list-packages` no longer reports it. The browser session clio issued was
logged out and its cached file removed.

- Notes: the one open thread is **why** the platform rejects a non-Lookup empty value. That is a new
  question, not this story's - this story's job was to decide what may clear, and the answer is
  Lookup only.
