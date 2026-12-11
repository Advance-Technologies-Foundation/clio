---
description: the Call Creatio.ai element (ExecuteIntentUserTask) ships in CrtCopilot, which CrtProcessBuilder deliberately does NOT depend on - a stand without it refuses every callCreatioAi build naming the package, and the e2e cases skip rather than fail there, so a green process-designer lane does not prove they ran
applies-to:
  - clio.mcp.e2e/CallCreatioAiElementToolE2ETests.cs
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
ticket: ENG-108506
date: 2026-12-11
---

**What is true** — the user task `ExecuteIntentUserTask` (the designer's "Call Creatio.ai" / Sub-agent element) lives
in the CrtCopilot package. CrtProcessBuilder's `DependsOn` stays without it: the package finds the task by name at
build time and refuses a `callCreatioAi` element on a stand without it, naming CrtCopilot. `CallCreatioAiElementToolE2ETests`
reads `SysSchema` first and `Assert.Ignore`s every case without the task or without the product Sub-agent
`GenerateCaseResolutionSuggestions`, and the cases that need `TranslateText`, `SkillAddressSplitter` or the designer
fixture skip without them. Only the schema rows are read, not the Sub-agent's mode or status, so a stand where one of
them was deactivated or switched to another mode FAILS the build with the package's refusal instead of skipping. The run
case also needs `McpE2E:AllowDestructiveMcpTests` and an AI service URL; an instance still waiting after the timeout
(no working AI service) is Ignored, not failed.

**Why it is this way** — a dependency on CrtCopilot would make CrtProcessBuilder uninstallable on every product that
does not ship Creatio.ai; the element is optional, the builder is not.

**What breaks if you ignore it** — the TeamCity process-designer lane goes green when these cases are skipped, so a
regression in the element merges unseen if the lane's stand lacks CrtCopilot or the product Sub-agents; confirm the
cases ran in the lane's log rather than from the status. Reading the skips as passes is the trap.
