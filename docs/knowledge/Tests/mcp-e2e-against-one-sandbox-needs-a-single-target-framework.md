---
description: dotnet test clio.mcp.e2e against one sandbox without -f net10.0 runs the net8.0 and net10.0 targets in parallel against the same stand, and they corrupt each other's shared seed (DCM cases, stage values, settings rows)
applies-to:
  - clio.mcp.e2e/clio.mcp.e2e.csproj
  - clio.mcp.e2e/CreateDynamicCaseToolE2ETests.cs
ticket: ENG-106719
date: 2026-12-01
---

**What is true** — with SDK 10 or newer, `clio.mcp.e2e/clio.mcp.e2e.csproj` targets `net10.0;net8.0`, and a
plain `dotnet test clio.mcp.e2e/clio.mcp.e2e.csproj --filter ...` runs both test assemblies at the same time.
With `McpE2E__Sandbox__EnvironmentName` set, both runs drive the SAME stand. Run one framework only:
`dotnet test clio.mcp.e2e/clio.mcp.e2e.csproj -f net10.0 --filter ...`.

**Why it is this way** — the multi-targeting exists to test clio's two runtimes, and `dotnet test` parallelizes
across target frameworks by default. The fixtures, though, assume one run per stand: a sandbox fixture arranges
and cleans up shared, named records (for the dynamic-case fixture: one case per seeded object, the object's
settings row, the seeded stage values and their names), and nothing makes those names unique per run.

**What breaks if you ignore it** — the two runs create, rename and delete the same records under each other.
Measured on 2026-11-30 against two stands: tests that pass on their own failed with "the saved case does not
carry the planned stages" and a spurious filter-required refusal, and passed again once re-run with
`-f net10.0`. The failures look like product defects and are not reproducible one at a time.
