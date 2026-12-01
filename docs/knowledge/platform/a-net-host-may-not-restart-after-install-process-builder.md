---
description: on a .NET (Core) Creatio stand the restart install-process-builder asks for after compiling CrtProcessBuilder may not happen; the stand keeps the previous package assembly until app_offline.htm in the site root recycles it
applies-to:
  - clio/Command/InstallBundledPackageCommand.cs
ticket: ENG-106719
date: 2026-12-01
---

**What is true** — after `install-process-builder` compiles the package (`Build.log`: `compiled: 1
[CrtProcessBuilder]`), the application must restart to load it (see
`a-net-host-keeps-the-configuration-assembly-it-loaded-at-startup.md`). On the .NET 10 stands used for
ENG-106719 (10.3, IIS, 2026-11-30 to 2026-12-01) that restart failed on four of five installs, two ways:
- `Common.log` shows `Application_End` and no new `OnStart` until a later request, so the install's package
  Ping fails ("its Ping route ... does not answer");
- `Common.log` shows neither after the compile, the old process keeps serving, the Ping answers from the previous
  assembly and the install ends with `Done`.
What works: write `app_offline.htm` into the site root (`\\<web host>\WebAppRoot\<site folder>`), wait for
`Application_End` in `Logs/<date>/Common.log`, delete the file, request any page, and confirm an
`OnStart - Application started` line later than the compile time in `Build.log`.

**Why it is this way** — the cause was not established; the .NET Framework stands of the same runs restarted
every time. `app_offline.htm` is the ASP.NET Core Module's own recycle switch, so it does not depend on the
platform's restart path.

**What breaks if you ignore it** — the second case is silent: the install reports success and the version check
reads the NEW version from the database, while the stand runs the OLD code. E2E runs and manual QA after it then
test the previous cut and attribute their result to the new one. Check the `Common.log` start time against the
`Build.log` compile time before testing on a .NET stand.
