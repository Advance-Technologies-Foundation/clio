---
description: OData answers an entity set missing from its model (404) and a read without a session (401) with the same body - an "An error occurred" page on .NET Framework, no body on .NET; only the HTTP status tells a rebuild from an access problem
applies-to:
  - clio/Command/EntitySchemaDesigner/ODataModelFreshnessCheck.cs
  - clio/Common/IStatusPreservingApplicationClient.cs
  - clio/Command/McpServer/Tools/ODataReadStatus.cs
ticket: APD-20112, APD-21747
date: 2026-12-26
---

**What is true** — measured with `GET odata/<Entity>?$select=…&$top=0`:

| Runtime | Entity set not in the model | Read without a session |
|---|---|---|
| .NET Framework 10.2.1212 | 404, `text/html`, a page titled `Creatio` ("An error occurred") | 401, the same page byte for byte |
| .NET 10.2.1119 and 10.3.1314 | 404, no body | 401, no body |

The page title names no status, so `CreatioResponseError.TryClassifyMarkupError` finds none. During a rebuild
.NET Framework also answers 404 with JSON that does name the cause: `{"Message":"No HTTP resource was
found…","MessageDetail":"No type was found that matches the controller named 'X'."}`.

The 404s were captured while a real rebuild ran, on 10.3.1314 for an entity that does not exist. The same two 404s
were measured on 10.3.1119 (.NET, a lookup created moments before) and 10.3.1577 (.NET Framework, an entity that does
not exist).

**Why it is this way** — the platform replaces the error's body, not its status.

**What breaks if you ignore it** — a check that judges the answer by its body reports a model that is being
rebuilt as "check the environment's URL and credentials", or a refused read as a rebuild to wait for. Read
through `SiteCall.Get`, which keeps the HTTP status, as `ODataModelFreshnessCheck` and `odata-read` do.
`odata-read-to-file` still reads the body only: its bounded GET returns bytes without the status.
