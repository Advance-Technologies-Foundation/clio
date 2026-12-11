---
description: the Call Creatio.ai element (ExecuteIntentUserTask) ships in CrtCopilot, which CrtProcessBuilder deliberately does NOT depend on - a stand without it refuses every callCreatioAi build naming the package; the platform's activity-result seam throws for this task, so the package keeps its own status-code table; the e2e run case skips without a working AI service
applies-to:
  - clio.mcp.e2e/CallCreatioAiElementToolE2ETests.cs
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
  - clio/Command/McpServer/Tools/ProcessDesigner/CreateBusinessProcessTool.cs
ticket: ENG-108506
date: 2026-12-11
---

**What is true** — the user task `ExecuteIntentUserTask` (UId `d5dd65c4-238a-4541-81b2-0445a1fb3f91`, the designer's
"Call Creatio.ai" / Sub-agent element) lives in the CrtCopilot package. CrtProcessBuilder's `DependsOn` stays without
it: the package finds the task by name at build time and refuses a `callCreatioAi` element on a stand without it,
naming CrtCopilot; it reads Sub-agents only through the core assembly `Creatio.Copilot`, from one reader class.
The branch status codes (`ExecutedSuccessfully` ... `InactiveIntent`, eight) come from the package's own table, not
from the platform: the activity-result seam `GetResultParameterAllValues` throws `KeyNotFoundException` for this task
on every core from 8.3.3, so a build path that asked the platform for the task's results would fail on every current
stand. The element calls a large language model at run time; `CallCreatioAiElementToolE2ETests` reads the task's
`SysSchema` row first and `Assert.Ignore`s every case without CrtCopilot or without an Active Workflows-mode Sub-agent,
and its run case additionally needs `McpE2E:AllowDestructiveMcpTests` and a configured AI service - on a stand whose
GenAI does not answer it is skipped, not failed.

**Why it is this way** — a dependency on CrtCopilot would make CrtProcessBuilder uninstallable on every product that
does not ship Creatio.ai; the element is optional, the builder is not. The status table is copied from
`ExecuteIntentUserTask.ResultCopilotStatuses` because the package cannot call CrtCopilot code.

**What breaks if you ignore it** — the TeamCity process-designer lane goes green when these cases are skipped, so a
regression in the element merges unseen if the lane's stand lacks CrtCopilot or a Workflows-mode Sub-agent; confirm
the cases ran in the lane's log rather than from the status. Replacing the package table with a call to the platform
seam, because it "is the designer's source", breaks every `flows[].results` and `setFlowResults` on this element.
