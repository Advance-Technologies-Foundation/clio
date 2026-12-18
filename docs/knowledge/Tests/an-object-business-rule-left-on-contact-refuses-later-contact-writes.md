---
description: since Creatio 10.3.1265 object business rules run inside OData and DataService saves, so an e2e rule left on Contact ("Name read-only", an Account static filter, a City/Country apply-filter) makes every later Contact odata-create/update fail with the bare "An error has occurred."
applies-to:
  - clio.mcp.e2e/EntityBusinessRuleToolE2ETests.cs
  - clio.mcp.e2e/ODataDeleteExplainE2ETests.cs
  - clio.mcp.e2e/ODataWriteArgumentAliasesE2ETests.cs
  - clio.mcp.e2e/ODataWriteForeignKeyHintE2ETests.cs
ticket: ENG-106108
date: 2026-11-30
---

**What is true** — core commit `915a381ee21` (ENG-106108, merged 2026-11-26) turned the features
`EnforceObjectBusinessRulesPerUserOnOData` and `EnforceObjectBusinessRulesPerUserOnDataService` on by
default. From product build 10.3.1265 on (10.3.1258 is the last build without it), the object business rules
of an entity run inside the entity save of those two channels, so an OData or DataService write that a rule
forbids is refused. OData reports the refusal as HTTP 500 with the headline "An error has occurred." and the
reason in `innererror`; `odata-create` returned only that headline as the row error (measured in TeamCity
build 16384340).

`EntityBusinessRuleToolE2ETests` writes object rules on the out-of-the-box `Contact` entity of the shared
per-build stand: two make `Name` read-only under conditions that hold for Supervisor (`Name` is filled in;
`CurrentUserRoles` contains System Administrators), one restricts `Account` to names starting with "A", and
two add a City-by-Country apply-filter. Each test now deletes its rules in `finally`.

**Why it is this way** — the platform rules are product behaviour, not something clio can opt out of per
call, and the rule tests need real Contact columns (`Owner`, `Account`, `City`, `Country`) that the fixture
entity `AutoTestClioMcp` does not have.

**What breaks if you ignore it** — the rule tests run before the `OData*` fixtures (alphabetical, one
sequential queue), so a leftover rule made six OData e2e tests fail on every trunk build from 2026-11-27:
every Contact create with `Name` came back "An error has occurred.", and the FK-hint test saw that headline
instead of the foreign-key wording. A new sandbox test that writes an object rule on a shared entity must
delete it in `finally`, after capturing the rule name and before any assertion; the cleanup must not throw,
or it masks the test's own failure.
