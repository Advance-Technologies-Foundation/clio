---
description: a tool's request token is over once the call answers - disposed for a client that negotiates a protocol older than 2026-07-28 - so work that goes on past the response deadline and uses it fails with ObjectDisposedException on a wait; use the token McpProgressHeartbeat gives the work
applies-to:
  - clio/Command/McpServer/Tools/SchemaSyncTool.cs
  - clio/Command/McpServer/Tools/McpProgressHeartbeat.cs
  - clio/Common/IRetryDelay.cs
  - clio/Command/EntitySchemaDesigner/ODataModelFreshnessCheck.cs
  - clio/Command/McpServer/Tools/ProcessDesigner/RunProcessTool.cs
  - clio/Command/RuntimeVerification/CreatedRecordCleaner.cs
  - clio/Command/ObjectRights/SetObjectRightsCommand.cs
  - clio.mcp.e2e/SchemaSyncPastDeadlineODataE2ETests.cs
  - clio.mcp.e2e/McpStdioPastDeadlineCredentialsE2ETests.cs
  - clio.mcp.e2e/Support/Mcp/McpServerSession.cs
ticket: APD-20112
date: 2026-12-25
---

**What is true** - ModelContextProtocol 2.4.1 creates one linked `CancellationTokenSource` per request
(`McpSessionHandler`, `ProcessMessageAsync`) and disposes it in `finally` once the handler returned. Work that
`McpProgressHeartbeat.RunWithProgressAndDeadlineAsync` leaves running past the response deadline still holds that
token. `IsCancellationRequested` and `ThrowIfCancellationRequested` keep working on it; `WaitHandle`, and so
`ThreadSleepRetryDelay.Wait(delay, token)`, throws `ObjectDisposedException`.
`McpProgressHeartbeat.RunWithProgressAndDeadlineAsync` therefore gives the work a token of its own: a cancel of the
request reaches it until the call is answered, and the end of the request does not.

It depends on the protocol the client negotiated. On `2026-07-28` over a stateful transport the SDK
(`McpServerImpl`, the multi-round-trip path) gives the tool the token of a second linked source that it does not
dispose, so the same work runs to its end. On `2025-11-25` and older the tool gets the disposed one.

**Why it is this way** - the request and its token belong to the SDK, the detached work belongs to clio, and
neither knows how long the other lives.

**What breaks if you ignore it** - the wait fails at once instead of waiting. `sync-schemas` lost its OData wait
that way after every change longer than 45 s and reported the exception as an access problem. No error reaches the
caller of the first call, which already holds its in-progress answer. A test through the default e2e harness client
passes on the broken code, because that client negotiates `2026-07-28`: set `McpE2ESettings.ProtocolVersion` to
`2025-11-25` to see the failure.
