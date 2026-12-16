---
description: restore-configuration of a backup made by CreatePackageBackup (no AppInfos) deletes the installed app's SysInstalledApp record and plugin links for a changed package that carries an app descriptor and saves the packages as a new app without its earlier status (seen live on 9 Dec 2026); only CreateBackup records the app, so every installer asks it first, and its ValidateException (the several-apps refusal) stops the installation unless allow-packages-only-backup is set
applies-to:
  - clio/Package/BasePackageInstaller.cs
  - clio/Package/PackageInstaller.cs
  - clio/Package/ApplicationInstaller.cs
date: 2026-12-09
---

**What is true** - the two backup operations keep different things (Creatio core, `engineering/core`, read
9 Dec 2026):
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
- Seen on a site: on 9 Dec 2026 a reviewer upgraded Customer 360 (`CrtCustomer360App`) on a local stand and ran
  restore-configuration. After a `CreatePackageBackup` backup (push-pkg at 4886efa16ca, install-application at
  0b9bc8fbcd6) the app came back under a new Id, with a `NULL` status, and without its `CrtC360InUiV2` and
  `CrtApolloInC360` links. After a `CreateBackup` backup (push-pkg at 0b9bc8fbcd6) all three were kept.
- `CreateBackup` refuses an archive whose new and changed packages carry the descriptors of two or more apps:
  HTTP 200, `success:false`, `errorCode` `ValidateException`, a localized message. `ValidateException` is a
  general core type (`AppInfoValidator` throws it too), so the code alone does not prove that cause.

**Why it is this way** - push-pkg, install-application and push-workspace upgrade installed apps, so every
installer asks `CreateBackup` first. Its `ValidateException` (2xx or no status, not redirected), the code of the
refusal of an archive `CreateBackup` cannot back up at all, stops the installation by default, and the error
quotes Creatio's reason, because the code alone cannot tell that refusal from another validation failure. Only
with `allow-packages-only-backup` set does clio ask `CreatePackageBackup` instead, with a warning that
restore-configuration cannot put the apps back from it: a packages-only backup is a choice the caller makes, not
one clio makes for them. Any other refusal stops the installation. On master push-pkg ignored the refusal and
installed with no backup, and install-application's `CreatePackageBackup` body never bound.

**What breaks if you ignore it** - an installer that asks `CreatePackageBackup` first, or falls back to it on its
own, still installs and still restores the packages, but restore-configuration after an app upgrade loses the
app's installed-app record, its status and its plugin links, with nothing in clio's output to say so.
