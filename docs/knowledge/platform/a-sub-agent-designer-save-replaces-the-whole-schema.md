---
description: CopilotIntentSchemaDesignerService SaveSchema replaces the whole Sub-agent; a missing mode turns it into a chat Sub-agent, missing parameter lists delete every parameter
applies-to:
  - clio/Command/SubAgentDesigner/SubAgentDesigner.cs
ticket: ENG-110188
date: 2026-12-15
---

**What is true** — `SaveSchema` of `CopilotIntentSchemaDesignerService` is a full replace of the Sub-agent, not a
patch. A DTO without `mode` saves the Sub-agent as `Chat` (Prompt agents); a DTO without `inputParameters` or
`outputParameters` deletes every parameter; a parameter without `uId` or `caption` is refused. Errors come back as
HTTP 200 with `{success:false, errorInfo}`.

**Why it is this way** — the Sub-agent page always posts the complete DTO it loaded with `GetSchema`, so the
service never needed merge semantics.

**What breaks if you ignore it** — a "change only the prompt" save that posts a partial DTO silently turns a
Workflows Sub-agent into a chat one and strips its parameters; every Call Creatio.ai element that calls it then
loses it from its list or fails at run time. `modify-sub-agent` therefore reads with `GetSchema`, overlays the
fields sent and always sends `mode = API`.
