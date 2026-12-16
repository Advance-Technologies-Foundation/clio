---
description: the MCP SDK leaves host-supplied arguments (McpServer, RequestContext, progress, user, DI services) out of a tool schema through a table keyed by ParameterInfo object, which misses under concurrent first reflection - clio filters by type in CreateToolOptions, so never build a tool with the SDK's own options or WithTools(types)
applies-to:
  - clio/Command/McpServer/Tools/McpToolInvokerRegistry.cs
  - clio/Command/McpServer/McpFeatureToggleFilter.cs
  - clio.tests/Command/McpServer/FreshParametersMethod.cs
  - clio.tests/Command/McpServer/McpToolInvokerRegistrySchemaTests.cs
  - clio.tests/Command/McpServer/McpToolsListSchemaTests.cs
ticket: APD-20626
date: 2026-12-15
---

**What is true.** A tool method may take arguments the MCP host fills in itself: `McpServer`,
`RequestContext<CallToolRequestParams>`, `IProgress<ProgressNotificationValue>`, `ClaimsPrincipal`, a
registered service, a `[FromKeyedServices]` service. ModelContextProtocol 2.2.0 marks them "exclude from
schema", and Microsoft.Extensions.AI 10.8.3 (`AIFunctionFactory.ReflectionAIFunctionDescriptor`) records
that answer in a dictionary keyed by the `ParameterInfo` object from one `MethodInfo.GetParameters()`
call. `CreateFunctionJsonSchema` then calls `GetParameters()` again and looks each parameter up. The
runtime fills a method's parameter cache with a non-atomic `??=`. So two threads reading a method's
parameters for the first time together can get different objects, the lookup misses, and the host
arguments land in the input schema as arguments the caller must send.

**What clio does.** Every tool clio builds goes through `McpToolInvokerRegistry.CreateTool` with
`CreateToolOptions`. Those options add `AIJsonSchemaCreateOptions.IncludeParameter`, which excludes the
same arguments by type, and M.E.AI applies it after its own lookup. This holds for both the `clio-run`
registry and the server's `tools/list` (`McpFeatureToggleFilter.WithToolMethods`). Binding is
untouched: the parameter marshallers use the same array as the lookup.

**What breaks if you ignore it.** Building a tool with `new McpServerToolCreateOptions { Services, SerializerOptions }`,
or registering with the SDK's `WithTools(IEnumerable<Type>)`, brings the race back. It fails rarely and
silently: about one test run in ten for `execute-dataservice-batch`'s contract (#2141), and in production
a client that once sees `server` or `requestContext` as arguments. A normal test can't catch it, because
reflection usually returns the same objects. `FreshParametersMethod` makes it deterministic: it returns
new `ParameterInfo` objects on every call. If the SDK adds a new host-supplied type, add it to
`IsSuppliedByHost` and to `HostArgumentsProbeTool`.
