---
description: the server-sent byte count in ODataReadToFile_Should_Refuse_An_Oversized_Response_And_Keep_The_Session_Usable measures agent load, not clio - "Expected sent to be less than ... but found" is not a transport regression
applies-to:
  - clio.mcp.e2e/ODataFileModeSuccessE2ETests.cs
date: 2026-12-10
---

**What is true** - that test makes two measurements and only one of them is about clio.
`reportedBytes`, the figure clio puts in its own error, is machine-independent: the ceiling is
tested before each write in the transport's copy loop, so the overshoot is at most one 80 KiB read
buffer. `sent`, read back from the stub through `GetODataSentBytesAsync`, is how much the producer
got out before the abandoned read stopped draining the socket - a property of the OS socket buffers
and of how the host schedules producer against consumer. It has grown with load every time it was
measured: ~72 MiB locally, 165 MiB on a CI agent (commit `9903843a8` moved the bound from twice the
ceiling to half the body), 284,098,560 bytes on a loaded TeamCity agent (which moved it to the body
less one ceiling).

**Why it is this way** - the test has to tell a streaming refusal from one applied to an
already-buffered response, and the only end-to-end evidence of that is whether the producer was cut
off or ran the body to its end. The byte count is a proxy for that, and the proxy drifts with load
while the property it stands for does not.

**What breaks if you ignore it** - `Expected sent to be less than <N> because the transfer must be
abandoned rather than drained ... but found <M>` reads like a transport or streaming regression and
is not one: if `reportedBytes` passed in the same run, clio stopped at the ceiling exactly as it
should and the agent was merely loaded. Do not hunt for the regression in the OData tools or the
copy loop, and do not shave another fraction off the body either - the next step is
`< OversizedResponseBytes` (the producer did not finish the body), or a completion flag on the stub
probe in place of a byte count.
