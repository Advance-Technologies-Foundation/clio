---
description: odata-read takes status-code from the transport (SiteCall.Get) and falls back to the error page <title>; the pre-write probe and odata-read-to-file still know only the title, so a page without a status in it yields none there
applies-to:
  - clio/Common/CreatioResponseError.cs
  - clio/Command/McpServer/Tools/ODataReadTool.cs
  - clio/Command/McpServer/Tools/ODataReadStatus.cs
  - clio/Command/McpServer/Tools/ODataFileContract.cs
  - clio/Command/McpServer/Tools/ODataFieldValidation.cs
ticket: GH-1325, APD-21747
date: 2026-12-26
---

**What is true** — the three OData read paths learn the HTTP status differently:

- `odata-read` sends its GET through `SiteCall.Get` (`IStatusPreservingApplicationClient`), which keeps the status and
  the session recovery. A 404, 401 or 403 is decided by that status whatever the body; any other failure status is
  reported next to the class the body gives. The title is used only when the client keeps no status or the site
  answered an error page with HTTP 200.
- `odata-read-to-file` uses `ExecuteGetRequestBoundedAsync`, which returns bytes only, and the pre-write probe of
  `ODataFieldValidation` uses the string GET. Both know a status only when the error page states it in its own title.

The title status is three digits parsed from `<title>404 - File or directory not found.</title>`,
`<title>HTTP Error 500.0 - ...</title>` or `<title>502 Bad Gateway</title>` by
`CreatioResponseError.TryGetMarkupErrorStatusCode`; only 4xx/5xx are accepted. Nothing else from that page reaches the
caller. A page whose title states no status (Creatio's own `<title>Creatio</title>`, an SSO login page) gives those two
paths no status, so neither can name the cause.

Do not switch a read to `ICreatioApplicationClient.ExecuteGetRequestAsync` for the sake of the status: it bypasses
`ExecuteRequest`, the wrapper that retries once after `ReauthExecutor.IsSessionExpiredResponse` recognises an expired
session in the body, so session recovery would be lost silently.

A request that got no answer THROWS from `SiteCall.Get` (an `AggregateException`
around `HttpRequestException` or `TaskCanceledException`), where the string GET returns an empty body. Its sign-in
faults differ too, see the remarks of `CreatioClientAdapter.SendKeepingStatus`.
`ODataReadStatus.ClassifyFault` turns that back into `transport`, and a rejected sign-in into `access-denied`.

`ODataFieldValidation`'s pre-write probe runs its non-JSON body through the same classification, so a
probe against an entity behind an IIS 404 reports the status and the retry hint too.

`Clio.Common` returns the classification only: `CreatioResponseError.TryClassifyMarkupError(body, out
int? statusCode)` answers "is this an error page" and "which status does its title state", and nothing
else. Each caller composes its own wording — `ODataReadTool.DescribeMarkupError` names the entity and
steers a 404 to `execute-esq`, `ODataFieldValidation.DescribeMarkupProbeResponse` produces a clause the
write path finishes with ". No write was performed" and never mentions `execute-esq`. Do not put a
finished message back into `Clio.Common`: the earlier shared builder took an `entityName` (a caller
concern) and returned prose, which forced the probe to trim the punctuation off the read path's sentence
to graft it into its own template.

**Why it is this way** — `core-rules` documents a legitimate 404 window: after
`create-entity-schema`/`create-lookup` the entity's OData model is rebuilt asynchronously (~1-2 min). A caller has to
tell that 404 from a refused read, and Creatio answers both with
[one body](../platform/odata-answers-a-missing-entity-and-a-refused-read-with-one-body.md). Widening
`IApplicationClient` itself to carry the status is a source-breaking change to a public contract with implementations
outside this repository, hence the separate interface with a fallback.

**What breaks if you ignore it** — a client that does not implement `IStatusPreservingApplicationClient` (every plain
`Substitute.For<IApplicationClient>()`) silently takes the fallback, so a unit test on it proves nothing about the
status. Deriving a status from anything but the title - the string "404" anywhere in the page, say - misreports a 405
or a 503 as the retryable case and sends the caller into a wait for an outage that will not clear.
