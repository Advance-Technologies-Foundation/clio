---
description: CrtProcessBuilder 1.6.6.268 compiles against core Creatio.Copilot.dll and Creatio.Copilot.Abstractions.dll (unversioned csproj references); core ships them from 8.2.0, below the package's existing compile floor of about 8.3.2, so the reference adds no new floor
applies-to:
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Command/ModifyBusinessProcessCommand.cs
  - clio/Command/ModifyProcessAsNewVersionCommand.cs
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
ticket: ENG-108506
date: 2026-12-14
---

**What is true** — the PACKAGE dependency on CrtCopilot is optional, the CORE ASSEMBLY one is not: from 1.6.6.268
CrtProcessBuilder compiles against core `Creatio.Copilot.dll` and `Creatio.Copilot.Abstractions.dll`
(`CrtProcessBuilder.csproj` references both from `$(CoreLibPath)`, unconditionally, with `SpecificVersion` false;
`CreatioAi/CopilotIntentReader.cs` uses `Creatio.Copilot` and `Creatio.Copilot.Metadata`). The package is compiled
from source on the target, so a core without those assemblies cannot compile it at all, Call Creatio.ai or not.
That adds no floor:
- Core ships them from **8.2.0**. The assembly and its namespace were renamed from `Terrasoft.Copilot` in RND-61806
  (core commit 79328458f, 2024-10-02; first build `8.2.0.4001`). The members the reader uses
  (`CopilotIntentSchema.Type`, `Status`, `Behavior.SkipForChat`, `InputParameters`/`OutputParameters`,
  `CopilotIntentSchemaParameter.DataValueTypeUId`) are older still, in 8.2.0 builds from 2664 and 2893.
- The package already needs about **8.3.2** and later: since ENG-92710 (1.6.6.152) `WebService/WebServiceApplier.cs`
  sets `element.IsIgnoreErrors` directly, a core member that arrived in 8.3.2.3590 (see
  `spec/adr/adr-eng-92710-call-web-service-element.md`, D6). Every core that compiles 1.6.6.152 or later already
  ships `Creatio.Copilot.dll`.
- The `[RequiresPackage]` floor on create/modify/modify-as-new-version (1.6.6.284 since ENG-92722) does not decide which stands
  are asked to update: convergence already refuses every environment behind the bundled archive, whatever the floor
  says (see `docs/knowledge/Common/a-presence-only-requirespackage-still-takes-a-convergence-refusal.md`).

These versions were read from core source history (`TSBpm` trunk and its build tags), not measured by installing on
an old stand. The package CI compiles against core 8.3.4.

**Why it is this way** — the element reads Sub-agents through `CopilotIntentSchemaManager`, typed against the
`Creatio.Copilot` namespaces those core assemblies carry; a compile-time reference cannot be made optional the way the
by-name lookup of the CrtCopilot user task is.

**What breaks if you ignore it** — a core older than 8.3.2 cannot compile the bundled package, and so loses process
building through clio once it is asked to update; that was true before this reference and stays true. Reading
"CrtProcessBuilder does not depend on CrtCopilot" as "it installs on any core" is the trap. If the package floor is
ever lowered below 8.2.0, this reference becomes the one that blocks it and must move behind a by-name lookup.
