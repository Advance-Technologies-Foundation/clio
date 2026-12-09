---
description: Clearing an attribute from a set-values business rule is carried by the BusinessRuleEmptyValueExpression typeName, never by a null value - JsonOptions drops a null, the platform type vocabulary has no Empty member, and the Freedom UI designer cannot author this value at all
applies-to:
  - clio/Command/BusinessRules/BusinessRuleValidator.cs
  - clio/Command/BusinessRules/BusinessRuleConstants.cs
  - clio/Command/BusinessRules/BusinessRuleHelpers.cs
  - clio/Command/BusinessRules/BusinessRuleLookupReferenceValidator.cs
  - clio/Command/BusinessRules/Converters/SimpleToFullBusinessRuleConverter.cs
  - clio/Command/BusinessRules/Converters/FullToSimpleBusinessRuleConverter.cs
ticket: ENG-106293
date: 2026-12-08
---

**What is true** — a `set-values` item that clears its target is persisted as
`Terrasoft.Core.BusinessRules.Models.Expressions.BusinessRuleEmptyValueExpression` with `type` still
`"Const"`, `dataValueTypeName` the target's type, and `value` the all-zeros GUID. Three facts around
that shape are invisible in the code:

1. The Freedom UI expression vocabulary (`BusinessRuleExpressionType` in the monorepo:
   `Const`, `SysValue`, `SysSetting`, `AttributeValue`, `AttributeProperty`, `Formula`) has **no**
   `Empty` or `Null` member. Emptiness is distinguished by `typeName` alone, which is why the simple
   contract spells it `{"type":"Const","value":null}` and never invents a new `type` token.
2. `BusinessRuleConstants.JsonOptions` sets `DefaultIgnoreCondition = WhenWritingNull`, so a null
   `Value` never reaches the wire - it is silently dropped from the payload.
3. The designer cannot author this value. `BusinessRuleValueDesignExpression.isValid()` requires
   `isGuid(value)` for a Lookup, so "Set values" refuses an empty lookup in the UI; the designer
   produces `BusinessRuleEmptyValueExpression` only for the auto-generated clear child of the
   lookup-filter action. A clio-written clearing rule stays **readable** in the designer but is not
   re-authorable there.

The read path normalises in the other direction: a stored empty expression comes back as a `Const` with no value, never as the all-zeros GUID it is stored with, so a read payload can be re-submitted unchanged. That normalisation is scoped to the value of a set-values item - a condition operand is never cleared and keeps whatever it stores.

An omitted `value` and an explicit JSON `null` are also one input, not two:
`BusinessRuleExpression.Value` is a `JsonElement?`, and `System.Text.Json` binds a JSON null to C#
`null` without calling the converter, so the two spellings are indistinguishable by construction.

**Why it is this way** — the shape is not a clio invention. It is the one clio already emits for the
`apply-filter` clear child and the only one observed surviving a round trip against a live
environment, so it is reused verbatim - including emitting **no** `referenceSchemaName`, which the
ordinary `Const` branch does emit. `ClearableSetValueDataValueTypeNames` holds Lookup only for the
same reason: the expression is not Lookup-specific, but no other type has a recorded runtime result.
Both sides read that set - the validator gates on it and the converter refuses a type outside it - because
the emitter would otherwise stamp the Lookup type onto whatever column the validator had just let
through, and the two live in different classes on different calls.

**What breaks if you ignore it** — every failure here is silent. Carry emptiness as a null `value`
and `WhenWritingNull` deletes it, so the rule saves as "no value" and the field is never cleared.
Add a type to the clearable set without a stand result and, if the runtime declines to clear it, the
rule still saves and still reports success - the field simply never empties, with nothing in clio's
output hinting at it. Add `referenceSchemaName` to the empty expression and it stops matching the
only shape the platform is known to accept. And an all-zeros GUID must never be sent to the lookup
existence probe: no record can carry it, so the probe reports "record was not found" and points the
caller at `odata-read` to find an Id that does not exist - the dead end this ticket was opened for.
The skip is scoped to the set-values action path on purpose; the same Id in a **condition** is still
probed, because there it really is a wrong Id.
