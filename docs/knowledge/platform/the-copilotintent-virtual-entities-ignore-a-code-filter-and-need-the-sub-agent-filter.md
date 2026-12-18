---
description: CopilotIntent ignores a Code filter (returns every Sub-agent) and lists Skills only, CopilotIntentParameter returns no rows without a Sub-agent filter and only the first Sub-agent's for an IN or OR filter, both show the values in effect, and a read can be refused while a Sub-agent is saved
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
- An IN filter, or an OR group of `Id` filters, on `CopilotIntentParameter` returns the parameters of the
  first Sub-agent only, with `success: true` (measured on studio-16445489, 2026-12-17). So a list of N
  Sub-agents with parameters costs N reads; 13 took about 10.5 s.
- `CopilotIntent` lists Skills only (Workflows and Prompt agents modes). Agents (`ProductivityAgent`,
  `CreatioAI`, `AnalyticsAgent`) are served by the `CopilotAgent` entity, and system skills and tools
  (`SendMessagesToUser`, `BasicSystemTools`) by neither, although all are `CopilotIntent` schemas in
  `SysSchema`.
- A select of either entity can be refused while another Sub-agent is being saved; the same read
  succeeds a few seconds later.
- Both return the values in effect: after `modify-sub-agent` saved a replacement of `SkillAddressSplitter`
  in a disposable package, `CopilotIntent.Prompt` read the replacement's prompt; after the replacement
  was deleted it read the product prompt again.

**Why it is this way** — the platform builds these rows from the runtime schema cache, so a filter the
virtual entity does not implement is dropped instead of refused, and the parameter list is built per
Sub-agent only.

**What breaks if you ignore it** — a read "by code" silently gets the first of all Sub-agents, a batched
parameter read silently gives every other Sub-agent no parameters, an Agent found in `SysSchema` but not in
`CopilotIntent` reads as a broken record, and a parameter list read without the Sub-agent filter looks like a
Sub-agent with no parameters; an agent
that then sends that empty list to `modify-sub-agent` deletes every parameter. Find a Sub-agent's
`Id` through `SysSchema` (`Name`, `ManagerName = CopilotIntentSchemaManager`, `ExtendParent = false`)
first, as `get-sub-agent` does. The designer's `GetSchema` is no alternative for a read: it writes a
rights row each time (see `a-sub-agent-designer-read-writes-a-rights-row.md`).
