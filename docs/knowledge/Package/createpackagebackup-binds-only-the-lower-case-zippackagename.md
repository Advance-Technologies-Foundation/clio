---
description: PackageInstallerService.svc/CreatePackageBackup binds only the lower-case "zipPackageName" (DataContractJsonSerializer is case-sensitive); a "ZipPackageName" body leaves the name null, the operation throws before any backup work and answers success:false; CreateBackup takes the InstalledAppInfo keys instead
applies-to:
  - clio/Package/BasePackageInstaller.cs
date: 2026-12-08
---

**What is true** - the two backup operations take different bodies, and both Creatio hosts read them with
`DataContractJsonSerializer`, which ignores a member whose case differs:
- `CreatePackageBackup` (Creatio since mid-2022) takes `CreatePackageBackupRequest`,
  `[DataMember(Name = "zipPackageName")]`, and makes a packages-only backup. With the name unbound it throws
  before any backup work, and the service answers HTTP 200 `{"success":false,...}`.
- `CreateBackup` takes `InstalledAppInfo` (unnamed members: `Name`, `Code`, `ZipPackageName`). It also records
  app info, and refuses an archive with more than one app descriptor (`MultipleContentsOfAppDescriptorFile`).

**Why it is this way** - the contract names the member in camel case, as Creatio's own UI sends it. install-application
asks `CreatePackageBackup` first and `CreateBackup` only after a plain HTTP 404 (no verdict, no redirect), which is
what a Creatio without `CreatePackageBackup` answers. push-pkg asks `CreateBackup` first, because only it records
the installed app for restore-configuration, and asks `CreatePackageBackup` (with this body) only when
`CreateBackup` refuses an archive that carries several apps.

**What breaks if you ignore it** - the backup is silently not made. clio sent `ZipPackageName` to
`CreatePackageBackup` from commit 257182dde12 (6.0.2.18, first tag 6.1.0.15), so on a Creatio with that
operation the `ApplicationInstaller` paths installed without a backup (read from the core source; not yet seen
on a site), and `restore-configuration` had nothing of them to restore. clio now stops when the backup is not
confirmed, so a wrong key stops every installation.
