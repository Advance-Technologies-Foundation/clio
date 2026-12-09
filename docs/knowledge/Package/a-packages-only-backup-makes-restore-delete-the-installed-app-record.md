---
description: restore-configuration of a backup made by CreatePackageBackup (no AppInfos) deletes the installed app's SysInstalledApp record and plugin links for a changed package that carries an app descriptor and saves the packages as a new app without its earlier status; only CreateBackup records the app, so push-pkg asks it first and falls back to CreatePackageBackup only on its ValidateException, the code of its several-apps refusal
applies-to:
  - clio/Package/BasePackageInstaller.cs
  - clio/Package/PackageInstaller.cs
date: 2026-12-09
---

**What is true** - the two backup operations keep different things (Creatio core, `engineering/core`, read
9 Dec 2026; not yet reproduced on a site):
- `CreateBackup` (`PackageInstallerServiceInternal`, `ZipPackageBackupManager.SaveBackup(..., code)`) looks the
  archive's app up in `SysInstalledApp` - by the app descriptor's code when the archive carries exactly one, else
  by the code clio sends - and, when the app is installed, also stores its `AppInfos` (Id, status) and the
  packages linked to it.
- `CreatePackageBackup` stores the packages only.
- `RestoreFromPackageBackup` (`ZipPackageBackupManager.RestorePackagesFromBackup`) branches on those `AppInfos`.
  Without them, and with the app-descriptor feature on, it deletes the app's `SysPluginPackageInApp`,
  `SysInactivePackageInApp`, `SysAppDependency` and `SysInstalledApp` rows for a changed package that carries a
  descriptor, then saves the packages, which creates the app again with a new Id. With them, it keeps the record
  and restores the status and package links.
- `CreateBackup` refuses an archive whose new and changed packages carry the descriptors of two or more apps:
  HTTP 200, `success:false`, `errorCode` `ValidateException`, a localized message. `ValidateException` is a
  general core type (`AppInfoValidator` throws it too), so the code alone does not prove that cause.

**Why it is this way** - push-pkg upgrades installed apps, so it asks `CreateBackup` first and replaces it with
`CreatePackageBackup` only on a `ValidateException` (2xx or no status, not redirected), the code of the refusal
of an archive `CreateBackup` cannot back up at all; the warning quotes Creatio's reason, because the code alone
cannot tell that refusal from another validation failure. Any other refusal stops the installation. On master
the refusal was ignored and the archive installed with no backup. install-application still asks
`CreatePackageBackup` first; whether it should follow the same order (Creatio's own classic UI uses
`CreateBackup`) is open.

**What breaks if you ignore it** - a push-pkg that asks `CreatePackageBackup` first still installs and still
restores the packages, but restore-configuration after an app upgrade loses the app's installed-app record, its
status and its plugin links, with nothing in clio's output to say so.
