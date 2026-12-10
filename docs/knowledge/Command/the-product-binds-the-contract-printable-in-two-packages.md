---
description: the product's Contract printable is bound as SysModuleReport_Contract in two product packages (CoreContracts as FirstInstall, CrtOrderContractMgmtApp with no force marks), so a product printable can have several owners and none of them re-delivers its template
applies-to:
  - clio/Command/BindPrintableCommand.cs
  - clio/Command/PrintableBindingReader.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** - on a .NET Framework stand with the contract packages (Creatio 10.3), the Contract printable
(`ac39a15e-333b-9e8e-625a-8cae7dcb5304`) is bound as `SysModuleReport_Contract` in both `CoreContracts` and
`CrtOrderContractMgmtApp`:
- the `CoreContracts` binding is `FirstInstall`, which is skipped for a package that is not new;
- the `CrtOrderContractMgmtApp` binding force-updates no column.
The product's other printable bindings (`_Invoice`, `_Quotation` and their table parts) also set no force marks;
`SysModuleReport_Quotation` marks only `SysModule`. In the install-order spike (2026-12-09), a user package that bound
the Contract printable with `File` and `MacrosSettings` force-updated replaced the template, and a later re-install of
the product package left the user's template in place.

**Why it is this way** - the product ships its printables once and expects customers to edit them on the environment.

**What breaks if you ignore it** - code that assumes one owner per printable picks one of the two at random, or
refuses a printable that is legitimately shared. `bind-printable` therefore treats "bound only in non-editable
packages" as one case (ADR D5): in entity mode it skips the printable with a warning; named by `--printable-id`, it
binds it when the target depends, transitively, on every owner.
