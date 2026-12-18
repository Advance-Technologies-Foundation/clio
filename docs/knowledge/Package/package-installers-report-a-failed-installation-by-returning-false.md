---
description: IPackageInstaller.Install and IApplicationInstaller.Install report a failed installation OUTCOME by logging "Package installation failed: <reason>" and returning false, so a caller that drops the bool reports success for a failed installation; every caller now checks it and closes with InstallFailureMessages
applies-to:
  - clio/Package/InstallFailureMessages.cs
  - clio/Package/BasePackageInstaller.cs
  - clio/Package/ApplicationInstaller.cs
  - clio/Package/IPackageInstaller.cs
  - clio/Package/IApplicationInstaller.cs
  - clio/Workspace/WorkspaceInstaller.cs
  - clio/Workspace/WorkspaceMerger.cs
  - clio/Command/ApplicationManager.cs
  - clio/Package/NuGet/InstallNugetPackage.cs
  - clio/Command/CloneEnvironmentCommand.cs
date: 2026-12-08
---

**What is true** — the installers return `false` for an installation that failed or was stopped: the service's
response says it failed, the install log lacks the success marker, or Creatio did not confirm the backup
before it. An installation request that got no answer (a timeout, a broken connection) returns `false` too, as
"not confirmed", and that installation sends nothing more to the environment (no unlock, no restart), which may still be
installing. A 5xx without a verdict of the service is treated the same way. Each of these writes `[ERR] - Package installation failed: <reason>` first. A package that is not
found by its path also returns `false`, after a plain `WriteLine`. Failures to reach the environment -
upload, login, the design-node session, an install answer that is not JSON under a 2xx or unknown
status - throw instead. So does an invalid gzip archive on the application-installer path
(`ThrowInvalidGZipArchiveInstallException`); the package installer returns `false` for it. Both return
`false`, after the same `[ERR]` line, for a backup request that fails in transport. Every caller checks the
bool. `push-pkg` and `install-application` close
with `PushPackageCommand.BuildFailureMessage`, `apply-environment-manifest` records the entry as failed, and
`WorkspaceInstaller` (push-workspace), `WorkspaceMerger` (merge-workspaces), `ApplicationManager.Install`
(deploy-app) and `InstallNugetPackage` (install-nuget-pkg) throw an `InvalidOperationException` naming what
was not installed - through `InstallFailureMessages.NotInstalled`, or the application and the destination for
deploy-app - which their commands turn into exit code 1. That line says "may not have been installed": a failure
part-way through a multi-package archive can leave some of its packages installed, and the caller cannot tell which.
`clone-env` checks the exit codes of the pull-pkg and push-pkg it runs and stops on either.

**Why it is this way** — the installer writes the reason, together with the install log, at the moment it
sees it; the caller only adds what failed and decides how to end.

**What breaks if you ignore it** — a call written as a statement, `installer.Install(...);`, compiles,
logs the installer's error, and lets the command report success. Until 2026-11 four callers did that:
push-workspace, merge-workspaces, deploy-app and install-nuget-pkg logged the installer's error and then
Done with exit code 0, so an agent or a CI step that read the exit code went on as if the packages were
installed. Check the bool in any new caller.
