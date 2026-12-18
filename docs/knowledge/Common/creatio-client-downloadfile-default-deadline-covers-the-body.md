---
description: creatio.client 2.1.0 DownloadFile has a default requestTimeout of 100000 ms that bounds the send AND every body read, so a large download (dconf CoreBin, Lib) fails after 100 s with "The operation was canceled."; clio passes FileDownloadTimeoutMilliseconds; through MCP the worker budget (120 s, CLIO_MCP_WORKER_BUDGET_SECONDS) still applies
applies-to:
  - clio/Common/CreatioClientAdapter.cs
  - clio/Common/CreatioClientTransport.cs
  - clio/Common/ICreatioClientTransport.cs
  - clio/Program.cs
date: 2026-12-09
---

**What is true** - `CreatioClient.DownloadFile(url, filePath, requestData, int requestTimeout = 100000)` in
creatio.client 2.1.0 builds one deadline per attempt from `requestTimeout` and passes it to the send and to the
copy of the body to disk (`DownloadToFileAsync`). The HttpClient itself has `Timeout = InfiniteTimeSpan`, and
clio sets no retry policy, so there is one attempt and the deadline bounds the whole download, not the time to
the first byte. `ExecuteLegacyWebRequest` reports the cancellation as a `WebException` "The operation was
canceled." - the text a dconf failure shows, inside `Downloader.Download`'s `Parallel.ForEach` as
`One or more errors occurred. (The operation was canceled.)`. `CreatioClientAdapter.DownloadFile` passes
`FileDownloadTimeoutMilliseconds` (30 minutes) through the transport seam; `pull-pkg --async`'s direct call
for the prepared archive uses the same constant.

**Why it is this way** - `DownloadFile` takes no cancellation token, so the deadline is the only thing that
ends a transfer the site stalls: it must stay finite. The client offers no idle (stall) timeout.

**What breaks if you ignore it** - a call without the argument gets the 100-second default, and a large
archive is cut off. The sign-in has its own separate 100-second deadline inside the client
(`EnsureAuthenticatedAsync(100_000, ...)`), which clio does not set. Through MCP,
`download-configuration-by-environment` runs in a worker with the default budget (`ParentKillDefault`): the
parent kills the worker at 120 s unless `CLIO_MCP_WORKER_BUDGET_SECONDS` raises it, so a large download there
still ends at the budget, with a budget error instead.
