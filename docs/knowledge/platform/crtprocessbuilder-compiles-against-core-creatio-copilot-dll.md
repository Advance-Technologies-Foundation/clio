---
description: CrtProcessBuilder 1.6.6.268 compiles against core Creatio.Copilot.dll and Creatio.Copilot.Abstractions.dll (unversioned csproj references) - a core without them cannot compile the bundled package, and the minimum core version that ships them is NOT established
applies-to:
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Command/ModifyBusinessProcessCommand.cs
  - clio/Command/ModifyProcessAsNewVersionCommand.cs
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
ticket: ENG-108506
date: 2026-12-12
---

**What is true** — the PACKAGE dependency on CrtCopilot is optional, the CORE ASSEMBLY one is not: from 1.6.6.268
CrtProcessBuilder compiles against core `Creatio.Copilot.dll` and `Creatio.Copilot.Abstractions.dll`
(`CrtProcessBuilder.csproj` references both from `$(CoreLibPath)`, unconditionally, with `SpecificVersion` false;
`CreatioAi/CopilotIntentReader.cs` uses `Creatio.Copilot` and `Creatio.Copilot.Metadata`). The package is compiled
from source on the target, so a core that lacks those assemblies cannot compile the bundled package at all, Call
Creatio.ai or not. The minimum core version that ships them is NOT established: neither the csproj (no version pin)
nor any document in the clio or crt-process-builder repository states it; the package CI compiles against core
8.3.4.1906 (crt-process-builder `.codex/workspace-diary.md`), which is what is known to work, not a floor.

**Why it is this way** — the element reads Sub-agents through `CopilotIntentSchemaManager`, typed against the
`Creatio.Copilot` namespaces those core assemblies carry; a compile-time reference cannot be made optional the way the
by-name lookup of the CrtCopilot user task is.

**What breaks if you ignore it** — reading "CrtProcessBuilder does not depend on CrtCopilot" as "it installs on any
core" is the trap: with the create/modify floor at 1.6.6.268 (the `[RequiresPackage]` on the three commands above), a
target whose core has no `Creatio.Copilot.dll` cannot compile the bundled package and loses process building through
clio altogether. Confirm the oldest supported core ships the assembly before relying on it, and record that version
here once it is measured.
