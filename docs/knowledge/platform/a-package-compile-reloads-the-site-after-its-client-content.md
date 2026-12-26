---
description: on .NET Framework a package compile (RebuildPackage) reloads the site only after it has rebuilt ALL client content, about 12 minutes after the last CompilationHistory row, so a run right after "compiled" fails with "Could not load type"; BuildPackage (`changed-only`) rebuilds only the changed content and reloads in seconds
applies-to:
  - clio/Package/PackageBuilder.cs
  - clio/Command/CompilePackageCommand.cs
  - clio/Command/McpServer/Tools/CompileCreatioTool.cs
  - clio/Command/UserTaskCompilation.cs
  - clio/Command/RunProcessCommand.cs
  - clio/Command/McpServer/Tools/CompileStatusTool.cs
  - clio/Command/CompileConfigurationCommand.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** - measured on a .NET Framework site (file system mode off) with a new user task in a small package:

| Request | Build row written after | New class runs after |
|---|---|---|
| `RebuildPackage` (`compile-creatio package-name`, `clio compile-package`) | 3 min 15 s | about 16 min |
| `BuildPackage` (the same two with `changed-only`, and the build of `add-user-task` and `modify-user-task-parameters`) | 2 min 26 s | under 3 min |

Between the last build row and the reload nothing is written to `CompilationHistory`. The "Generate static content"
rows are in `ConfActivityLog`, and the reload itself writes no row there. The site did reload by itself both times.

After a compile error and its repair the difference is larger. A failed `RebuildPackage` also regenerates all client
content, about 11 minutes. The repaired code was then built by `RebuildPackage` twice. One run took about 15 minutes to the
new code. In the other the build rows said success, but the site neither generated content nor reloaded, and the new class
was still missing 46 minutes later; the cause is not known. `BuildPackage` in the same situation ran the repaired code in
about 3 minutes.

`compile-creatio package-name` waits 600 s. A rebuild can answer only after its client content is ready, so on such a site
the call can end with "did not finish within 600 s" although `CompilationHistory` says that the build succeeded.

**Why it is this way** - the platform compiles, then generates the static client content, and only then unloads the
application domain (`ConfigurationBuilderFacade.BuildInternal`, with the feature `DetachRestartFromCompilation`, on by
default in `Web.config`). `RebuildPackage` generates the content of the whole configuration, `BuildPackage` only what has
changed. The new assembly is loaded by the reload, not by the build.

`CompileConfigurationCommand.QuietFallback` (5 minutes) rests on a reload two minutes after the last row. On a site like
this one that window ends before the reload; whether a full compile is affected was not measured.

**What breaks if you ignore it** - clio reports the compile as finished when the history has been quiet for a while, so an
agent runs the process, gets `TypeLoadException` or `ArgumentException` ("Could not load type"), takes the code for broken
and restarts the site for every user. One test agent did exactly that. Wait and run again. A test that expects the new
code within a few minutes of a package compile without `changed-only` fails for the same reason.
