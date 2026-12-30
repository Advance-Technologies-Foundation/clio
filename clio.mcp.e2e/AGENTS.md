# clio.mcp.e2e

This project is the end-to-end test suite for the `clio` MCP server.
It uses the official [`ModelContextProtocol`][Official MCP C# SDK documentation] client library to talk to a real `clio mcp-server` child process over stdio.

This suite is intentionally different from `clio.tests` MCP unit tests:
- unit tests validate MCP argument mapping and command-resolution behavior in-process
- `clio.mcp.e2e` validates the real server process, stdio transport, MCP discovery, and tool execution end to end

## Infrastructure tiers (`McpE2E.NoEnvironment` / `McpE2E.Sandbox`)

These two `McpE2E.*` categories are an **infrastructure-tier axis orthogonal to** the
`Unit`/`Integration`/`E2E` test pyramid declared "THREE TIERS ONLY" in `project-context.md`
— every test here is already `E2E`; the `McpE2E.*` tag only says whether it can run with no
Creatio (`NoEnvironment`, a fast deterministic gate) or needs a stood-up sandbox (`Sandbox`).
It is not a fourth pyramid tier and does not violate that rule. See
`spec/mcp-e2e-tiering/` for the classification signals and the `Skipped == 0` acceptance gate.

A test never carries both. A category on a fixture is inherited by its tests, so a Sandbox test
in a `McpE2E.NoEnvironment` fixture has both and checks nothing: GitHub has no site for it, and pull request
runs on TeamCity exclude it. Put the tier on the methods, or move the test to a fixture of its own.
`McpFixturePolicyTests` fails the unit run otherwise.

### Developer-local destructive sub-tier (`LocalOnly` + `[Explicit]`)

A few Sandbox fixtures run a **real destructive lifecycle** (a full uninstall, or deploy+uninstall) that
would tear down the shared stand mid-suite. They stay `McpE2E.Sandbox` (additive-only) but are marked
developer-local so they never run automatically: `[Category("LocalOnly")]` + `[Explicit]` +
`[Category("McpE2E.Manual")]` + a `TeamCityRunGuard.IsRunningUnderTeamCity()` `Assert.Ignore` guard.
Members today: `UninstallCreatioWarningE2ETests`, `DbHubLifecycleWarningE2ETests`,
`DataBindingDbColorSchemaE2ETests`, `DeleteSchemaToolE2ETests`, `ObjectRightsSandboxE2ETests`, and the three compiling fixtures `UserTaskUnlimitedTextToolE2ETests`,
`CustomUserTaskGoldenE2ETests` and `ScriptTaskCompileLifecycleE2ETests` (a compile reloads the runtime for every user), and `SysSettingsDeleteLocalOnlyE2ETests` (it locks a scratch package with cliogate, and a clio session that saw it locked keeps refusing its binding). Their deterministic contract is covered off-stand by unit tests
(`CreatioUninstallerTestFixture`, `AppPoolProfileCleanerTests`, and `SchemaTestFixture` +
`DataBindingDbCommandTests` for the Color mapping); `McpFixturePolicyTests` enforces the attribute
invariant and `TeamCityRunGuardTests` covers the guard's runtime behavior. When adding another
destructive lifecycle fixture, follow the same marking. The one exception is
`ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync`: it compiles a process by name only when a locally built core
refuses its first run as not published, and ignores the test under TeamCity or GitHub Actions instead.

A test never sends a confirmed `delete-sys-setting` (`confirm: true`, or `--confirm` on the CLI) for a product setting: a product setting is only previewed. Scratch settings start with `UsrMcpE2E`, and their teardown goes through `SysSettingScratchCleanup`, which refuses any other code.

Publishing configuration counts as a destructive lifecycle even when nothing is uninstalled.
`create-entity-schema` returns as soon as it has started the **asynchronous, global OData rebuild**, and
every test running against that stand meanwhile - in this suite or in another PR's run - fails with
"Creatio is currently rebuilding the OData library". `[NonParallelizable]` and per-fixture package
cleanup do not bound a rebuild that outlives the command, so a schema-publishing fixture belongs in this
sub-tier rather than in an automatic lane. `DataBindingDbColorSchemaE2ETests` is the worked example.

### Developer-local merge lab

`CreatioArtifactMergeToolE2ETests` and `CreatioArtifactMergeGitLabE2ETests` exercise the incomplete
Creatio artifact merge support. Keep both fixtures `[Explicit]` and
`[Category("McpE2E.Manual")]`, retain their `McpE2E.NoEnvironment` infrastructure classification,
and call `TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions` before starting the MCP
server. They use a fixture-owned temporary `CLIO_HOME`. Do not add these fixtures to a GitHub or
TeamCity automatic lane.

## Pull-request selection (what runs on TeamCity for a PR)

A pull request does not run the whole suite on TeamCity. `.github/workflows/teamcity-mcp-e2e.yml`
runs `.github/scripts/Select-McpE2eTestFilter.ps1`, which maps the changed files to fixtures using
`TestSelection/mcp-e2e-selection.json` and sends the resulting `--filter` to TeamCity as the
`McpE2eTestFilter` build property. A change to `clio/Command/McpServer/Tools/X.cs` runs the fixtures
that reference `X`; a change to any other `clio/**/*.cs` runs the fixtures of every tool that
transitively consumes it and of every CLI verb it reaches that a fixture covers; shared
infrastructure (McpServer root files, `Support/**`, `cliogate/**`, package versions) still runs
everything, because everything can observe it. Master builds run everything except the
`McpE2E.NoEnvironment` tier. That tier runs on GitHub-hosted runners (`build.yml`, job
`mcp-e2e-noenvironment`); pull-request runs on TeamCity skip it too, unless the repository variable
`MCP_E2E_KEEP_NOENVIRONMENT_ON_TEAMCITY` is `true`.

No TeamCity build is queued at all when the diff touches only documentation, only code no fixture
can observe (pinned in `TestSelection/unreachable-product-files.txt`), or only fixtures that are
positively `McpE2E.NoEnvironment`. A fixture with no `McpE2E.*` tier still counts as needing
TeamCity.

The `McpE2E.ProcessDesigner` category runs on a lane of its own,
`TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner` (TeamCity project "CLIO MCP ProcessDesigner" under ATF),
whose stand installs CrtProcessBuilder from the build under test; the existing lane excludes it. The
same rules select for that lane (`pdMode` / `pdFilter`, see `_processDesignerLane` in the manifest): it
runs the selected fixtures that carry a ProcessDesigner test, and the whole category on a full run by a
rule, on a manual dispatch, for a change to the `install-process-builder` command, and for a change to
`clio/CrtProcessBuilder/**`, which runs nothing on the existing lane. A test that
needs the package carries `[Category(McpE2ECategories.ProcessDesigner)]`, and a skip because the package
is missing or too old goes through `ProcessDesignerE2ESupport.IgnoreUnlessProcessBuilderIsRequired`, so
that lane (`McpE2E__RequireProcessBuilder=true`) fails it instead of ignoring it.

What a fixture must satisfy so that it is selected when the code it tests changes
(`clio.tests/McpE2eSelectionCoverageTests.cs` fails the unit lane otherwise):

- Declare it in a top-level `clio.mcp.e2e/*.cs` file (several fixtures per file are fine).
- Reference the tool it exercises by its class (`PageSyncTool.ToolName`) or by the tool-name literal
  (`"sync-pages"`), or name it `<ToolClass>*E2ETests`. A fixture that exercises tool B but only
  names tool A is selected by changes to A - the guard cannot see intent.
- Do not give it a name that is a prefix of another fixture's name; the filter is a substring match.
- A fixture that tests server-level behaviour rather than one tool (startup, shutdown, workers, HTTP
  routing, progress relay) belongs in `fullRunOnlyFixtures` of the manifest: its code lives under
  `fullRunPaths`, so it runs in every full run and no tool file can select it.

A tool with no fixture at all is listed in `toolsWithoutFixtures`. Every change to such a tool runs
the whole suite, because nothing tells the detector which tests would show the regression. Treat an
entry there as a coverage gap to close, not as an exemption.

An MCP resource or prompt with no fixture is listed the same way, in `entryPointsWithoutFixtures`.
It costs a full run for exactly the same reason, and it never appears in
`unreachable-product-files.txt`, so that list is the only place the gap is visible.

See `spec/mcp-e2e-plan-split/` for the rules in full and the measured baseline.

## Default rule

- Every new or updated MCP tool must add or update coverage in this project.
- Do not treat E2E coverage as optional or wait for the user to request it explicitly.
- If the current harness cannot execute the tool safely, extend the harness or add the missing sandbox support in the same change.

## Skill to use

For MCP test work in this project, explicitly use the `test-mcp-tool` skill.

## Decisions

- The server under test must be started as an external process. Do not replace this with in-process invocation.
- Destructive MCP tests require explicit opt-in via `McpE2E:AllowDestructiveMcpTests=true`.
- Destructive tests must target a dedicated sandbox only. Never point them at a developer default environment.
- Configuration comes from `appsettings.json` with environment-variable overrides.
- The sandbox `EnvironmentName` is the source of truth; resolve `EnvironmentPath` from the registered `clio` environment and read `ConnectionStrings.config` to obtain Redis and database connection strings.
- Credentials-based MCP tests should also resolve the registered environment URL, login, password, and `IsNetCore` flag from the real `clio` settings file instead of duplicating secrets in test configuration.
- The first destructive test targets `clear-redis` and must prove the Redis side effect, not only a successful MCP response.
- Reusable harness and infrastructure code belongs in dedicated support folders, not inline in test classes.
- When the sandbox is not configured and destructive opt-in is disabled, tests should be skipped with an explicit reason.
- When destructive opt-in is enabled but required sandbox settings are missing, tests should fail fast with actionable diagnostics.

## Configuration contract

Use the `McpE2E` section with this shape:

- `McpE2E:AllowDestructiveMcpTests`
- `McpE2E:ClioProcessPath` optional override for the `clio` process or `clio.dll`
- `McpE2E:Sandbox:EnvironmentName`
- `McpE2E:Sandbox:SeedKeyPrefix`

Environment variables should use the standard double-underscore form, for example:

- `McpE2E__AllowDestructiveMcpTests`
- `McpE2E__Sandbox__EnvironmentName`

## Test structure

- All tests follow explicit AAA comments: `Arrange`, `Act`, `Assert`.
- Assertions must use `FluentAssertions`, and every assertion must include a `because` explanation.
- Every test method must include `[Description("...")]`.
- Decorate every MCP test with `AllureTag` naming the tool under test plus human-readable `AllureName` and `AllureDescription`.
- Prefer `[AllureFeature("<clio-command-name>")]` when the MCP tool maps directly to a `clio` command, for example `[AllureFeature("clear-redis-db")]`.
- Split long tests into explicit Allure steps for `Arrange`, `Act`, and `Assert` so reports stay readable. Use `await AllureApi.Step("description", async () => { ... })` for async test bodies and helpers; use `[AllureStep]` on extracted **synchronous** step methods. `grep` for `AllureApi.Step` in this project to find live async examples.
- Do not collapse multiple assertions into a single step; expose each important assertion as its own `AllureApi.Step(...)` (or its own `[AllureStep]` sync method) with a clear description.
- Do NOT decorate async methods or async helpers with `[AllureStep]`. The attribute is implemented via AspectInjector AOP, and the wrapper deadlocks on the first `await` — the test hangs with no timeout or error. Convert the helper to use `AllureApi.Step` instead.
- Be cautious with `[AllureNUnit]` at the fixture level. In fixtures whose tests perform many sequential `await` calls, the per-test bookkeeping has been observed to block async continuations and deadlock the test. Fixtures that hit this deadlock pattern omit `[AllureNUnit]` and explain the omission in a top-of-class comment starting with `// [AllureNUnit] is intentionally omitted.` — `grep` for that line to find the live set. If a new long-running async fixture hangs with no timeout, suspect `[AllureNUnit]` first and add the same comment block when you remove it.
- Successful command-path assertions should verify that MCP output includes at least one `Info` log message.
- Failed command-path assertions should verify that MCP output includes at least one `Error` log message when execution output is available.
- Add negative MCP tests for important failure modes such as invalid environment names and assert both failure diagnostics and absence of unintended side effects.
- Cover all meaningful MCP argument combinations, especially optional arguments that are not marked `[Required]`; use unit tests for mapping combinations and E2E tests for the critical real-world paths.
- Invalid-environment MCP calls may surface as a top-level MCP tool invocation error instead of the underlying command text; tests should accept that contract while still asserting human-readable diagnostics and no sandbox mutation.
- For `clear-redis-by-credentials`, an invalid URL is the reliable negative runtime case on the current sandbox; invalid credentials may not fail deterministically in the same way.
- Prefer one feature-focused fixture per MCP tool or workflow.
- Shared process startup, configuration loading, Redis helpers, and MCP client helpers should live in support folders.
- A test that replaces the clio settings gets its own clio home with `IsolatedClioHome`. Setting `HOME` or `LOCALAPPDATA` alone has no effect, because the suite sets `CLIO_HOME` and it wins; `TemporaryClioSettingsOverride` refuses to write into the shared home.
- Keep tests safe by generating unique resource names per run to avoid collisions across repeated executions.
- Raw progress waits must be notification-driven and throw an explicit, secret-safe diagnostic timeout when
  their condition remains unsatisfied. Never return a partial progress snapshot as though it met the condition.
- Scope raw progress waits to the request's explicit progress token, and assert typed event order by the
  protocol sequence rather than concurrent notification-callback completion order.

## Manual execution

- Allure Report 3 must be installed before using the local E2E reporting flow.
- Install Allure 3 globally with `npm install -g allure`.
- Verify the installation with `allure --version`.
- The official Allure 3 install reference is [Allure Report 3 install](https://allurereport.org/docs/v3/install/#install-allure-report-3).
- The repository includes [`run-e2e-tests.ps1`](./run-e2e-tests.ps1) for the common manual workflow.
- From [`clio.mcp.e2e`](.), that script:
  - clears the existing `allure-report` output
  - clears `bin\Debug\net10.0`
  - runs `dotnet test .\clio.mcp.e2e.csproj`
  - runs all tests when no filter argument is provided
  - accepts a shorthand fixture name such as `ClearRedis` and resolves it to the matching `Clio.Mcp.E2E.*ToolE2ETests` `FullyQualifiedName` filter
  - still accepts an explicit `dotnet test --filter` expression when needed
  - runs `allure generate`
  - runs `allure serve`
- Examples:
  - `./run-e2e-tests.ps1`
  - `./run-e2e-tests.ps1 ClearRedis`
  - `./run-e2e-tests.ps1 AssertInfrastructureToolE2ETests`
  - `./run-e2e-tests.ps1 "FullyQualifiedName~ClearRedis"`
- If `allure` is not on `PATH` after global installation, the Allure docs note that the npm global install directory must be added to `PATH`.

This project uses [Allure NUnit] for human-readable reports, but correctness and deterministic diagnostics come first.

[//]: # (## Docs and references)
[Official MCP C# SDK documentation]: https://devblogs.microsoft.com/dotnet/release-v10-of-the-official-mcp-csharp-sdk/
[Demo repository]: https://github.com/mikekistler/mcp-whats-new
[Allure NUnit]: https://allurereport.org/docs/nunit/
