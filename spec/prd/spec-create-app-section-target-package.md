# SPEC: create-app-section in a package that is not the app's primary package (ENG-107381)

Problem: `create-app-section` and `get-app-info` resolve the app's package from `GetApplicationPackages` and
require a *primary* package. An app without one (the `Packages` app in Work products) fails with
`Primary package not found in response.`, and a non-primary target package cannot be named at all. Agents then
register sections by hand and lose the data bindings.

User: an agent or developer creating a Freedom UI section through clio (CLI or MCP).

## Platform facts (verified 2026-12-04)

- The `ApplicationSection` insert ends in `AppSectionManager.CreateSection` (core), which takes the package from
  `AppManager.GetOrInitAppCurrentPackage(appId)`. `ApplicationSectionEventListener` does not pass any `PackageId`
  to it, so the `PackageId` clio sends is ignored.
- `GetOrInitAppCurrentPackage`: for the `BaseApplication` system setting app, the `CurrentPackageId` package; else
  the app's `Current` link if that package is editable; else the first editable primary package; else the first
  editable package; else a new package is created. Choosing one also marks it `Current`.
- Editable = `SysPackage.Maintainer` equals the `Maintainer` system setting AND `InstallType = 0` (SourceControl).
- Stand `workenu.workbuild.14_16252382_1128`: `Packages` has no primary and (before the spike) no current link;
  every `Work*` package is `Maintainer=Terrasoft`, `InstallType=1`, system `Maintainer=Customer`: none editable.
- A real insert into `Packages` with an editable current package `UsrEng107381` put the section, all its pages
  and every binding (`SysModule_*`, `SysModuleEntity_*`, `SysModuleInWorkplace_*`, `SysImage_SectionIcon_*`,
  `SysDetail_*`, `SysWorkplace_MyApps`, ...) into `UsrEng107381`.
- For a reused object the template names `SysModule_*`, `SysImage_SectionIcon_*` and `SysDetail_*` after the
  object, not the section code; `SysModuleEntity_<Code>` and `SysModuleInWorkplace_<Code>` always use the code.
- The `ApplicationSection` readback returns an empty `PackageId` and the `SysModule` id, not the inserted id.

## Capabilities

- CAP-01: `create-app-section --package-name <P>` (MCP `package-name`). clio predicts, read-only, the package the
  platform will use. When `P` is not that package, or the outcome is not deterministic, clio refuses before any
  change and names the predicted package (or says a new package would be created). It never switches the app's
  current package.
- CAP-02: without `--package-name`, the section is created in whatever package the platform picks; apps without a
  primary package work. The result reports the package the section actually landed in, taken from the
  `SysModuleEntity_<Code>` data binding, and says when the platform created a new package.
- CAP-03: `get-app-info` (and every reader built on it) falls back to the app's editable current package when the
  app has no primary package, and reports which one it used. No primary and no usable current package is a clear
  error naming both.
- CAP-04: the `classic-to-freedom-migration` toolkit skill accepts the app's primary or current package as
  `existing-app` (separate PR in creatio-ai-app-development-toolkit).
- CAP-05: the clio-knowledge guidance lists the full binding set for a hand-registered section and says the icon
  is not carried (separate PR in clio-knowledge).

## Constraints

- No side effects before the refusal: the prediction reads `SysPackageInInstalledApp`, `SysPackage` and system
  settings only; it never calls `GetAppCurrentPackage` (that endpoint initializes the current package).
- Kebab-case options; MCP, docs, help and e2e updated with the command.

## Non-goals

- Switching the current package (`SetAppCurrentPackage`) — refused by decision.
- Making vendor packages editable.
- `update-app-section` localization refresh for reused-object binding names (`SysModule_<Entity>`): recorded in
  the knowledge base, not changed here.

## Success

- AC-1 (as agreed 2026-12-04, proven on an editable current package instead of `Work`): in app `Packages`,
  `create-app-section` creates the section in the editable current package, which holds its `SysModule`,
  `SysModuleEntity` and `SysModuleInWorkplace` bindings.
- AC-2: `--package-name Work` on that stand is refused before any insert, naming the package the platform uses.
- AC-3: the migration skill no longer offers `new-app` or manual registration when the target is the app's current
  package.
