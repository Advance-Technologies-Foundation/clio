---
description: the Call Creatio.ai element (ExecuteIntentUserTask) ships in CrtCopilot, which CrtProcessBuilder deliberately does NOT depend on - a stand without it refuses every callCreatioAi build naming the package, and the e2e cases skip rather than fail there, so a green process-designer lane does not prove they ran
applies-to:
  - clio.mcp.e2e/CallCreatioAiElementToolE2ETests.cs
  - clio.mcp.e2e/Support/Mcp/CallCreatioAiSubAgentFixtures.cs
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
ticket: ENG-108506
date: 2026-12-11
---

**What is true** — the user task `ExecuteIntentUserTask` (the designer's "Call Creatio.ai" / Sub-agent element) lives
in the CrtCopilot package. CrtProcessBuilder's `DependsOn` stays without it: the package finds the task by name at
build time and refuses a `callCreatioAi` element on a stand without it, naming CrtCopilot. `CallCreatioAiElementToolE2ETests`
reads `SysSchema` first and `Assert.Ignore`s every case without the task. The Sub-agents the cases call are not
product ones: Studio carries CrtCopilot but not CrtCaseKnowledgeCopilot or CrtCustomer360AI, so cases that called
`GenerateCaseResolutionSuggestions` all skipped there. The cases create their own Sub-agents through
`CopilotIntentSchemaDesignerService` (`CreateNewSchema` with a fixed UId, then `SaveSchema`) and reuse them by code
afterwards; a present fixture is read back through `GetSchema` and re-saved when its type, Where to use, status or
parameters - each by name and `dataValueTypeUId` - differ from the fixture's, so a shape change needs no new code. Only the two fixtures the cases call
successfully are Active: the Prompt-agents (Chat) fixture is Deactivated, because an Active Chat skill left on a
shared stand is one Creatio.ai chat can route real users' prompts to. The parity case
still needs the designer-built fixture process and skips without it. The run case also needs `McpE2E:AllowDestructiveMcpTests` and an AI service URL; an instance still waiting after the timeout
(no working AI service) is Ignored, not failed.

**Why it is this way** — a dependency on CrtCopilot would make CrtProcessBuilder uninstallable on every product that
does not ship Creatio.ai; the element is optional, the builder is not. This is about the CrtCopilot PACKAGE only: the builder still compiles
against core `Creatio.Copilot.dll`, so it does not install on every CORE (see
`crtprocessbuilder-compiles-against-core-creatio-copilot-dll.md`).

**What breaks if you ignore it** — the TeamCity process-designer lane goes green when these cases are skipped, so a
regression in the element merges unseen if the lane's stand lacks CrtCopilot; confirm the
cases ran in the lane's log rather than from the status. Reading the skips as passes is the trap.
