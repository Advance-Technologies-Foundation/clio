---
description: creatio.client 2.1.0 DownloadFile has a default requestTimeout of 100000 ms that covers the site preparing the archive AND every body read, so a large download (dconf CoreBin, Lib) is cancelled after 100 s with "The operation was canceled."; clio passes its own FileDownloadTimeoutMilliseconds
applies-to:
  - clio/Common/CreatioClientAdapter.cs
  - clio/Common/CreatioClientTransport.cs
  - clio/Common/ICreatioClientTransport.cs
date: 2026-12-09
---

**What is true** - `CreatioClient.DownloadFile(url, filePath, requestData, int requestTimeout = 100000)` in
creatio.client 2.1.0 builds one deadline from `requestTimeout` and hands it to the send and to the copy of the
body to disk (`DownloadToFileAsync`; the HttpClient itself has `Timeout = InfiniteTimeSpan`). The 100 seconds
therefore bound the whole download, not the time to the first byte. `CreatioClientAdapter.DownloadFile` passes
`FileDownloadTimeoutMilliseconds` (30 minutes) through the transport seam.

**Why it is this way** - the deadline must stay finite: an MCP host is not guaranteed to cancel a stalled call,
and a site that never finishes would otherwise hold the call forever. The NuGet client offers no idle (stall)
timeout, only this overall deadline.

**What breaks if you ignore it** - a call without the argument gets the 100-second default. `clio dconf` asks
the site to zip CoreBin, ConfigurationBin and Lib in parallel; on a real site (9 Dec 2026) CoreBin and Lib
were cancelled after about 100 s with `One or more errors occurred. (The operation was canceled.)` inside
`Downloader.Download`'s `Parallel.ForEach`, and the workspace got no CoreBin. The sign-in has its own separate
100-second deadline inside the client (`EnsureAuthenticatedAsync(100_000, ...)`), which clio does not set.
