---
description: CopilotIntent ignores a Code filter (returns every Sub-agent), CopilotIntentParameter returns no rows without a Sub-agent filter, and both show the values in effect with a replacement applied
applies-to:
  - clio/Command/SubAgentDesigner/SubAgentReader.cs
  - clio/Command/SubAgentDesigner/SubAgentDesigner.cs
  - clio/Command/SubAgentDesigner/SubAgentSchemaRows.cs
ticket: ENG-110188
date: 2026-12-15
---

**What is true** — `CopilotIntent` and `CopilotIntentParameter` are virtual entities served from the
`CopilotIntent` schemas, not tables. Measured on sae-16438225 (.NET Framework, GenAI installed):

- A DataService select of `CopilotIntent` with a filter on `Code` returns every Sub-agent (87 of 87
  rows), with `success: true`. A filter on `Id` works. One row per code: a product Sub-agent and its
  replacements are one row.
- A select of `CopilotIntentParameter` without a filter returns no rows at all. Filtered by
  `[CopilotIntent:Id:Intent].Id` = the Sub-agent's UId it returns that Sub-agent's parameters.
- Both return the values in effect: after `modify-sub-agent` saved a replacement of `SkillAddressSplitter`
  in a disposable package, `CopilotIntent.Prompt` read the replacement's prompt; after the replacement
  was deleted it read the product prompt again.

**Why it is this way** — the platform builds these rows from the runtime schema cache, so a filter the
virtual entity does not implement is dropped instead of refused, and the parameter list is built per
Sub-agent only.

**What breaks if you ignore it** — a read "by code" silently gets the first of all Sub-agents, and a
parameter list read without the Sub-agent filter looks like a Sub-agent with no parameters; an agent
that then sends that empty list to `modify-sub-agent` deletes every parameter. Find a Sub-agent's
`Id` through `SysSchema` (`Name`, `ManagerName = CopilotIntentSchemaManager`, `ExtendParent = false`)
first, as `get-sub-agent` does. The designer's `GetSchema` is no alternative for a read: it writes a
rights row each time (see `a-sub-agent-designer-read-writes-a-rights-row.md`).
