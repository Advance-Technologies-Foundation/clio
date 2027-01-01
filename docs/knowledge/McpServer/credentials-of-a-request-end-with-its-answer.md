---
description: per-request credentials (HttpContext.Items over HTTP, the _meta of the call over stdio) are gone once the call answers, so a step that work past the response deadline resolves later finds none and fails with "clio settings bootstrap is broken"; McpProgressHeartbeat keeps a copy for that work, and any other way to detach work has to do the same
applies-to:
  - clio/Command/McpServer/CredentialContextAccessor.cs
  - clio/Command/McpServer/DetachedWorkCredentials.cs
  - clio/Command/McpServer/CallCredentials.cs
  - clio/Command/McpServer/McpReadResponseDeadline.cs
  - clio/Command/McpServer/Tools/McpProgressHeartbeat.cs
  - clio/Command/McpServer/Tools/ToolCommandResolver.cs
  - clio.tests/Command/McpServer/PassthroughPastDeadlineTests.cs
  - clio.mcp.e2e/McpHttpPastDeadlineCredentialsE2ETests.cs
ticket: ENG-93347
date: 2026-12-31
---

**What is true** - `CredentialContextAccessor` keeps the credentials of a request in `HttpContext.Items`. ASP.NET Core
clears `IHttpContextAccessor.HttpContext` for the whole asynchronous flow when the request ends, also for work the
request left running, and gives the `HttpContext` object to a later request. A tool that answers at the response
deadline ends its request while its work goes on.

Over stdio there is no `HttpContext`: `CallCredentials.Capture` keeps the credentials of a call in a
`DetachedWorkCredentials` of its own and empties it with the answer, so both transports end at the same moment.

So `McpProgressHeartbeat.RunWithProgressAndDeadlineAsync` takes a copy (`DetachedWorkCredentials`) before it starts the
work. Inside the work `ICredentialContextAccessor.Current` answers from that copy, from the first step on, and never
touches `HttpContext`. The copy is found only by the flow of that work. It is dropped when the work ends or when its call
is cancelled; after the answer nothing can cancel the work, so its own limits and the life of the process bound it.

**Why it is this way** - a tool resolves its command when it needs it. `sync-schemas` does so for every operation;
`create-app-section`, `set-object-rights` and `restart-by-environment-name` do so once they hold the tenant lock, which
another call of the same person can keep past the deadline. The copy sits in the one method that detaches such work, so
a tool needs no code for it.

A dropped copy throws `OperationCanceledException` instead of answering `null`: `null` means "the request brought no
credentials", and a lookup without them can answer with an environment registered on the host.

**What breaks if you ignore it** - the caller holds an in-progress answer, and the work fails at its next lookup with
"clio settings bootstrap is broken" (over stdio: that the call has ended). A batch stayed half applied that way. Work started with a plain `Task.Run` gets no
copy: resolve what it needs before it starts. `McpReadResponseDeadline` is meant to be without one, because a read past
its deadline is cancelled and its answer is dropped.
