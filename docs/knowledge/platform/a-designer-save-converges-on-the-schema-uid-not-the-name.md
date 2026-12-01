---
description: Designer SaveSchema finds the schema by UId (FindDesignItem ?? CreateDesignItem) and SysSchema is unique on (UId, SysPackageId), so concurrent first saves of a page converge only when they send one UId; update-page derives it from package + page name
applies-to:
  - clio/Command/ReplacingSchemaUId.cs
  - clio/Command/PageUpdateOptions.cs
  - clio.mcp.e2e/ClioPagesConcurrencyE2ETests.cs
ticket: ENG-108481
date: 2026-12-01
---

**What is true** — `SaveSchemaCommand.InternalExecute` (creatio-core,
`Terrasoft.Core.ServiceModel/Designers/Commands/SaveSchemaCommand.cs`) resolves the design item as
`FindDesignItem(dto.UId) ?? CreateDesignItem(dto.Package.UId, dto.UId)`: a save of a UId that exists updates
that schema, a save of an unknown UId inserts a new one. Nothing checks the NAME, so two saves of one page with
two UIds put two replacing schemas of the page into one package. `SysSchema` carries the unique index
`IUSysSchemaUIdSysPackageId` on `(UId, SysPackageId)` (`Terrasoft.Core/Configuration/SysSchema.cs`), so two
inserts of ONE UId into one package cannot both land: the one that loses the race is refused. `update-page`
therefore creates the replacing schema under `ReplacingSchemaUId.For(designPackageUId, pageName)` and, when that
create is refused while a fresh lookup finds the schema under that very UId, sends the same save once more.

**Why it is this way** — the designer service has no create-if-absent and no precondition on a save
(found in ENG-108457), and a clio-side lock covers one machine only
(`InterprocessFileGate` also forbids network calls under it). A shared UId makes the platform the arbiter on
every machine. Measured on TeamCity: in the red build 16389880 the two saves took ~5 s each and created
`bb5d276a…` (22:01:57.611) and `085b208b…` (22:02:02.411) in one package; green builds of the same test had the
same "no schema before the race" precondition and one row, so the defect is timing, not test order.

**What breaks if you ignore it** — a create with a random UId (the pre-#2038 `Guid.NewGuid()`) brings the
duplicate back: get-page and update-page find the page by name and take one row without an order, so a read and
a write address different schemas. Residual, not closed: (1) a replacing schema an older clio created keeps its
random UId; a writer whose lookup misses it (the same race against that clio) still creates a second schema;
(2) the two concurrent first saves are last-writer-wins with no conflict check between them — the second save
overwrites the first, like two `--force` saves; (3) the platform's answer to the overlapping insert and to
delete-then-recreate under the same UId were not observed on a live stand (no free stand at the time); the
retry keys on the lookup, not on the error text, so any refusal shape is handled the same way.
