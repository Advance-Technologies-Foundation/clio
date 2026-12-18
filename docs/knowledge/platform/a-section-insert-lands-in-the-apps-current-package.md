---
description: an ApplicationSection insert ignores the PackageId it is sent and lands in the app's current package (GetOrInitAppCurrentPackage); only an editable package (Maintainer setting + InstallType 0) can be current, otherwise the platform picks or creates one; the ApplicationSection readback returns an empty PackageId
applies-to:
  - clio/Command/ApplicationSectionCreateCommand.cs
  - clio/Command/ApplicationInfoService.cs
  - clio/Command/AppTargetPackageResolver.cs
ticket: ENG-107381
date: 2026-12-04
---

**What is true**
- `ApplicationSectionEventListener` (CrtBase) builds `AppSectionInfo` without any package, and
  `AppSectionManager.CreateSection` (core) takes the package from `AppManager.GetOrInitAppCurrentPackage(appId)`.
  A `PackageId` column in the `ApplicationSection` insert is ignored.
- `GetOrInitAppCurrentPackage`: the `BaseApplication` app uses the `CurrentPackageId` setting's package (a UId);
  any other app uses its `Current` link if that package is editable, else the first editable primary package,
  else the first editable package, else it creates a new package. The choice is saved as the app's `Current` link.
- Editable means `SysPackage.Maintainer` equals the `Maintainer` system setting and `InstallType = 0`
  (SourceControl): `PackageDBProvider.GetIsPackageForeign`, used by `AppPackagesRepository.IsPackageEditable`.
  A `Current` link on a non-editable package is ignored.
- `ApplicationPackagesService.svc/GetAppCurrentPackage` calls the same `GetOrInitAppCurrentPackage`, so calling
  it is not a read: it can set or create the current package.
- The `ApplicationSection` readback returns `PackageId = 00000000-…` and the `SysModule` id as `Id`. The package a
  section really landed in is the package of its `SysModuleEntity_<SectionCode>` data binding.
- Measured on `workenu.workbuild.14_16252382_1128` (Work product, 2026-12-04): the `Packages` app has no primary
  package, and every `Work*` package is `Maintainer=Terrasoft`, `InstallType=1` while the system `Maintainer` is
  `Customer`. None is editable, so a section created there would go to a new package, never into `Work`.

**Why it is this way** — the section designer always saves into the app's current package; the virtual
`ApplicationSection` object only feeds `AppSectionManager`, which has no package input.

**What breaks if you ignore it** — sending `PackageId`, or reading it back, gives the impression clio chose the
package. It did not: the section lands elsewhere and the readback says nothing. A preflight that calls
`GetAppCurrentPackage` changes the app before clio has decided whether to refuse. A promise to "create the
section in vendor package X" cannot be kept when X is not editable on that environment.
