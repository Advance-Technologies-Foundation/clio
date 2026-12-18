---
description: Sandbox business-rule e2e fails on a stand whose *BusinessRule schemas were installed from archives, with a lock message that never mentions business rules
applies-to:
  - clio.mcp.e2e/EntityBusinessRuleToolE2ETests.cs
ticket: ENG-106293
date: 2026-12-10
---

**What is true** — `create-entity-business-rules` edits the target entity's existing
`<Entity>BusinessRule` schema; it does not create a fresh one in the package you name. On a stand
where that schema arrived inside an installed package (third-party publisher or file archive), every
rule for that entity is refused by the platform with

> Unable to save changes for item "ContactBusinessRule". It is either created by third-party publisher or installed from the file archive

The `package-name` argument does not help: the package you pass decides where a *new* schema would
go, and there is no new schema. On a developer stand carrying a lot of installed apps this hits every
stock entity at once — `Contact`, `Account`, `Lead`, `Activity`, `Order` and `Case` were all refused
on the same stand, two of them through a `Usr`-prefixed replacing schema that some earlier
customization had installed.

**Why it is this way** — a package installed from an archive is sealed: the platform refuses writes
to any schema inside it, and a business rule is a schema edit like any other.

**What breaks if you ignore it** — the `McpE2E.Sandbox` business-rule fixtures (`...Create_Contact_Rule_In_Creatio`,
`...Create_Paired_Set_And_Clear_Lookup_Rules_In_Creatio`) fail on such a stand with
`Expected batchResponse.Succeeded to be N ... but found 0`. The per-rule error carries the real cause,
but the assertion that fires first does not print it, so the failure reads as a clio or payload defect
and sends you looking in the wrong place. The cheap control is one plain `make-read-only` rule on the
same entity: if that is refused too, the stand is the problem, not the payload. To verify a rule on
such a stand, target an entity whose `*BusinessRule` schema does not exist yet — a custom entity in an
editable package — rather than unlocking a vendor package, which leaves the rule inside a package you
cannot clean up afterwards.
