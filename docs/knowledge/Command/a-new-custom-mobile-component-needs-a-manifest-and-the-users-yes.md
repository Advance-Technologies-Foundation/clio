---
description: update-page and sync-pages refuse a new usr.* component on a mobile page without a module manifest entry and without confirm-custom-components; validate=false lifts only the first check, and an unwired checker refuses instead of opening
applies-to:
  - clio/Command/MobileModules/MobileCustomComponentChecker.cs
  - clio/Command/MobileModules/MobileModuleManifestReader.cs
  - clio/Command/MobileModules/MobileCustomElementScanner.cs
  - clio/Command/PageUpdateOptions.cs
  - clio/Command/McpServer/Tools/MobileCustomComponentInfo.cs
  - clio/Command/McpServer/Tools/PageValidateTool.cs
  - clio/Command/McpServer/Tools/PageSyncTool.cs
ticket: ENG-110971
date: 2026-12-30
---

**What is true** — `PageUpdateCommand` is the one place that decides about custom (`usr.*`) components of a mobile
page, so `update-page`, `sync-pages`, the CLI and every other caller of the command share it. "New" means: in the body
to write, but neither in the stored body nor in a layer the page is built from; an unreadable stored body makes every
type new. Two checks run on new types. The module manifests of the workspace must declare the type
(`custom-component-not-declared`), and the caller must list it in `confirm-custom-components`
(`custom-component-confirmation-required`). `validate=false` skips the first check only. The checker is an optional
constructor argument, but a missing one refuses a page with custom components. When a manifest is unusable by version or
content it is left out; when a usable one has no `viewElements`, the elements are not fully known and an undeclared type
gives a warning, not a refusal. Over `mcp-http` no manifest is read, because the folders there belong to the server.

**Why it is this way** — a custom component is code the customer has to build and maintain, so the user decides, not the
agent. clio cannot verify who agreed: the argument only makes the agent state it, and the refusal text tells it to ask.
In the manifest an absent field means "not known", so it can never prove that a type does not exist.

**What breaks if you ignore it** — moving the check to the MCP tools leaves the CLI and the other command callers open.
Letting `validate=false` skip the confirmation gives an agent that hits the refusal a way around the user. Reading
"no `viewElements`" as "no elements" refuses pages whose component exists.
