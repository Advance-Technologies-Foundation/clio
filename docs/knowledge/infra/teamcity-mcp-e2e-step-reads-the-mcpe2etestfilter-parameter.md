---
description: the TeamCity step "Run MCP e2e tests (.NET)" of Team_Atf_ClioMcpE2eTests and of TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner runs --filter "%McpE2eTestFilter%"; each parameter default is that lane's full filter and pull-request runs override it with the selection Select-McpE2eTestFilter.ps1 made for that lane, so a subset-green posts the same commit status as a full-green
applies-to:
  - .github/workflows/teamcity-mcp-e2e.yml
  - .github/scripts/queue-teamcity-build.ps1
  - .github/scripts/Select-McpE2eTestFilter.ps1
  - clio.mcp.e2e/TestSelection/mcp-e2e-selection.json
  - clio.tests/McpE2eSelectionCoverageTests.cs
ticket: GH-1570
date: 2026-11-05
---

**What is true** — since 2026-09-16 the `dotnet test` step of `Team_Atf_ClioMcpE2eTests` no longer
carries a literal filter. Its arguments are
`--filter "%McpE2eTestFilter%"`, and the build parameter `McpE2eTestFilter` defaults to
`TestCategory!=McpE2E.NoEnvironment&TestCategory!=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual`
(the first clause since clio#2231, because `build.yml` runs that tier for the same commit). Nothing in this repository defines that default; the job config does.
`clio.mcp.e2e/TestSelection/mcp-e2e-selection.json` mirrors it as `noEnvironmentCategory` plus `baseFilter`, and
`McpE2eSelectionCoverageTests.Manifest_ShouldKeepTheTeamCityBaseFilter_AndBuildWorkflowShouldRunTheNoEnvironmentTier` pins the mirror, not the
original. The process-designer lane `TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner`
(ENG-97005, TeamCity project "CLIO MCP ProcessDesigner" under ATF) has the same step and parameter, defaulting to
`TestCategory=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual`; its mirror is
`processDesignerLane.baseFilter`, pinned by
`Manifest_ShouldSplitTheProcessDesignerCategoryBetweenTheTwoLanes`.

Pull-request builds queued by `.github/workflows/teamcity-mcp-e2e.yml` send the property
`McpE2eTestFilter` with whatever `Select-McpE2eTestFilter.ps1` chose for that lane. The existing lane
gets a list of `FullyQualifiedName~Clio.Mcp.E2E.<Fixture>` terms plus `TestCategory!=McpE2E.NoEnvironment`
plus the base filter (`filter`). The process-designer lane gets the selected fixtures that carry a
ProcessDesigner test plus its own base filter, or that base filter alone on a full run (`pdFilter`).
VCS-triggered master builds send nothing and get the defaults; a `workflow_dispatch` run sends nothing for
the existing lane and the manifest's `processDesignerLane.baseFilter` for the process-designer lane, read by
the select step itself, so the category that lane runs is pinned here on a manual run too. The build
comment says `selection: full` or `selection: subset`; the commit statuses `CLIO MCP e2e tests (ATF)`
and `CLIO MCP e2e process designer (CLIO MCP ProcessDesigner)` do not.

**Why it is this way** — the full suite is ≈ 41 minutes of test time on a ≈ 48-minute build, and
most of it cannot be affected by a one-tool pull request. One parameterized plan per lane was chosen
over several plans because every extra plan is another ≈ 7-minute Creatio deploy on a scarce agent;
ENG-97005 added the second lane only for the category whose package install does not fit the first
(see `mcp-e2e-processdesigner-category-splits-the-suite-between-two-teamcity-lanes.md`), and the
rest of the suite stays on the one plan. The default stays the full filter so trunk keeps the complete
oracle: both lanes plus the GitHub NoEnvironment job.

**What breaks if you ignore it** — renaming the parameter, or changing its default, in TeamCity
without touching `baseFilter` (or `processDesignerLane.baseFilter`) here is silent on both sides: the
guard still passes (it pins the mirror), the queue script still sends the old name, and master builds
start running whatever the new default says — or, if the step reference is broken, `--filter ""`,
i.e. everything including the manual destructive fixtures. And a green `CLIO MCP e2e tests (ATF)` on a pull request is not proof
the whole suite passed: it may have been 5 fixtures, and a pull request whose fixtures are all
NoEnvironment-only gets no status at all. Open the TeamCity build and read the comment.
