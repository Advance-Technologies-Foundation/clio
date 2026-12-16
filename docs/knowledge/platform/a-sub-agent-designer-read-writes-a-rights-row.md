---
description: CreateNewSchema and GetSchema of a product Sub-agent each write a default rights row, so every check must run before the first designer call
applies-to:
  - clio/Command/SubAgentDesigner/SubAgentDesigner.cs
  - clio/Command/SubAgentDesigner/SubAgentDesignerClient.cs
ticket: ENG-110188
date: 2026-12-15
---

**What is true** — `CopilotIntentSchemaDesignerService.CreateNewSchema` writes the new Sub-agent's default rights
row at once, before any save. `GetSchema` of a Sub-agent in a package the user cannot write answers a new, unsaved
replacement in the design package under a NEW UId on every call, and writes a rights row for that UId each time.
A failed or abandoned save leaves those rows behind.

**Why it is this way** — the designer prepares the page's edit session on read; the page never reads without
saving afterwards.

**What breaks if you ignore it** — a refusal after a designer call is not "nothing written": orphan rights rows
accumulate with each retry. clio runs every check (package, prefix, code clash, caption, parameter types) on
DataService reads first; a product change still leaves one row per change (platform defect).
