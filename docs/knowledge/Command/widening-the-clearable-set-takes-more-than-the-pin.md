---
description: Admitting a non-Lookup type to the clearable set needs more than the pin - the platform rejects the rule clio then emits
applies-to:
  - clio/Command/BusinessRules/BusinessRuleConstants.cs
  - clio/Command/BusinessRules/Converters/SimpleToFullBusinessRuleConverter.cs
ticket: ENG-106293
date: 2026-12-10
---

**What is true** — the clearable-type pin is the only clio-side gate, but it is not the only thing
standing between a caller and a cleared non-Lookup field. With the pin widened to `MediumText` and
`DateTime` on a live stand (SEMSE 10.3.1408, 2026-12-10), clio accepted the payloads and the
*platform* refused to save every one of them with `String was not recognized as a valid DateTime` —
the `MediumText` clear included, and a DateTime set carrying a perfectly valid
`2026-12-31T12:00:00Z` along with it.

**Why it is this way** — not established. The error is a .NET parse failure raised while the business
rule schema is saved, so something in the expression clio emits for these targets is read as a
date by the designer service. What is established is that the pin is a necessary condition, not a
sufficient one.

**What breaks if you ignore it** — a change that widens the pin and ships on the strength of unit
tests alone will advertise a capability the environment rejects at save time. The story-4 gate in
`spec/sprint-status.yaml` exists for this: admit a type only with a recorded live-stand result for
that type, and let the result cover saving the rule, not only clio's validation of it. The Lookup
path does not share the problem - it was observed end to end on the same stand in the same session.
