---
description: IMcpToolInvokerRegistry builds a tool and its input schema on the first TryGetTool for that name - code that needs only a name, hint or description must use ToolNames, IsReadOnly, IsDestructive, IsRetrySafe or TryGetDescription, or every worker process pays about 2 s again on Windows
applies-to:
  - clio/Command/McpServer/Tools/McpToolInvokerRegistry.cs
  - clio/Command/McpServer/Tools/ToolContractGetTool.cs
  - clio/BindingsModule.cs
  - clio.tests/Command/McpServer/McpToolInvokerRegistryTests.cs
  - clio.tests/Command/McpServer/McpHostStartupValidationTests.cs
ticket: ENG-111106
date: 2026-12-22
---

**What is true.** `McpToolInvokerRegistry` reads names, hints and descriptions from the attributes of the
tool methods. It calls `McpServerTool.Create`, which builds the input schema, only on the first `TryGetTool`
for a name. Host startup and the `get-tool-contract` index build no registry tool. The tools in
`tools/list` are separate objects, built at startup by `McpFeatureToggleFilter.WithToolMethods`, in a worker too.

**Why it is this way.** A per-call worker (`clio mcp-server --worker`) is a new process for every call and needs
one tool. Building the schemas of all tools (265 in December 2026) took about half of the call. Measured on
Windows Server 2022 with 4 cores, a Debug net8.0 build and a stub instead of Creatio, start plus one
`odata-read`, median of 7 runs: 4.72 s with all schemas, 2.46 s with one.

**What breaks if you ignore it.** A loop over `ToolNames` that calls `TryGetTool`, on a path that runs at
startup or in a worker, brings the 2 s back. Nothing fails, calls only get slower. `BuiltToolCount` is there for tests
to catch it. A tool method without `Name` in `[McpServerTool]` is also built at startup, because only the
SDK knows the name it derives.

A schema that cannot be built no longer stops the host at startup. Instead every call of that tool fails
until the process restarts, because `Lazy` keeps the exception, and so does every `get-tool-contract` request
that builds the tool's contract, for all the names in that request. The unit tests that build every production tool catch it before release. A duplicate tool name
still stops the host at startup.
