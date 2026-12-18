---
description: ClearableSetValueDataValueTypeNames is matched against the column's resolved data value type, so "Text" never matches a text column
applies-to:
  - clio/Command/BusinessRules/BusinessRuleConstants.cs
  - clio/Command/BusinessRules/BusinessRuleValidator.cs
ticket: ENG-106293
date: 2026-12-10
---

**What is true** — the names in `ClearableSetValueDataValueTypeNames` are compared, ordinal and
case-sensitive, against the data value type Creatio reports for the target column — not against the
type alias `create-entity-schema --column` accepts. A column created as `Text250` reports
`MediumText`; the other text sizes report `ShortText`, `LongText` and `MaxSizeText`. `Text` is an
input alias only and is the name of no column anywhere.

**Why it is this way** — the validator resolves the target through the entity schema and gets the
platform's own type name, while the create-side alias list exists to spare callers the size
vocabulary.

**What breaks if you ignore it** — adding `"Text"` to the pin admits nothing, and the failure looks
like the opposite of what it is: the refusal message is built from the pin, so it grows to
*"...supported for Lookup, Text targets only"* while still refusing every text column. Anyone reading
that message concludes the validator is broken rather than that the name does not match. If a text
type is ever admitted, name every size that should be clearable, and assert the refusal against a
column of that size rather than against the word in the pin.
