---
description: no Process Designer copy path leaves a Call Creatio.ai parameter stamped by another process, so describe's drift.restamped has no known producer and the MCP e2e can assert only that it is empty
applies-to:
  - clio/Command/ProcessModel/IProcessDescriber.cs
  - clio.mcp.e2e/CallCreatioAiElementToolE2ETests.cs
ticket: ENG-108506
date: 2026-12-14
---

**What is true** — CrtProcessBuilder 1.6.6.269 reports `drift.restamped` for a Call Creatio.ai element: parameters
whose name the Sub-agent declares but whose `CreatedInSchemaUId` names another process. CrtCopilot sends only the
inputs stamped with the running process, so those inputs are dropped at run time. Measured on a 10.3.1416.0 .NET
stand (2026-12-14), neither designer copy path produces such a parameter:
- an element pasted inside a process keeps that process's own stamp (`ProcessSchemaDesignerCopyMixin.pasteElement`
  copies only within the designer's own items);
- Actions → "Copy Diagram" creates a NEW process and re-stamps every parameter with the new schema UId.

On both, describe returns `restamped: []` and `inSync: true`.

**Why it is this way** — the package detects the case from source (a copy carried across processes by some other
route: metadata edited by hand, an import, an older designer). No reproducible producer was found, so the field is
a guard, not a measured scenario.

**What breaks if you ignore it** — a test or a QA case that tries to build a non-empty `restamped` through the
designer spends a stand session and fails for a reason that has nothing to do with the package. Only a metadata
edit can build one. Until somebody finds a real producer, assert the empty list on a freshly built element and
leave the non-empty case to the package's unit tests.
