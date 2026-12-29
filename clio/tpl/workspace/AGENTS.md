# AGENTS.md

## Repository structure

This is a repository created by `clio` for `Creatio` CRM development. Use this file as a workspace-level template for any clio-based project.

### /packages

`packages` is the main **server-side** source root. Each Creatio package lives under `./packages/<PACKAGE_NAME>/`.

Typical locations:
- Backend C#: `./packages/<PACKAGE_NAME>/Files/src/cs/` - before writing or delivering it, call `get-guidance name=assembly-package` (how it is compiled, runtime file paths, background jobs).
- A package may build a standalone assembly via `./packages/<PACKAGE_NAME>/Files/<PACKAGE_NAME>.csproj` (output → `Files/Bin/...`).
  In database mode (FSM off) on Creatio 10.0.0.636 or later the environment compiles that project only when the package also has compilable content, such as a C# source-code schema: a package whose C# is only under `Files/src/cs` is skipped (`skipped (no compilable schemas)` in the compile log) and no DLL is built. For source delivery, add one with `clio add-schema <PACKAGE_NAME>Marker -t source-code -p ./packages/<PACKAGE_NAME>` before pushing, and push without a locally built `Files/Bin/<PACKAGE_NAME>.dll` (or `Files/Bin/netstandard/<PACKAGE_NAME>.dll`): when it loads, the install does not compile the package and that DLL runs. If the package ships its built DLL on purpose, ask the user before changing how it is delivered, and remove only the package's own build output.
- Entry-point web services: `./packages/<PACKAGE_NAME>/Files/src/cs/EntryPoints/WebService/` or `./packages/<PACKAGE_NAME>/Files/src/cs/EntryPoints/WebServices/`
- Configuration schemas (entities, pages, processes, source-code units): `./packages/<PACKAGE_NAME>/Schemas/<SCHEMA_NAME>/` (each is `metadata.json` + `properties.json` + optional `<Schema>.cs`).

### /projects (Angular / Freedom UI clients)

Custom Freedom UI components are Angular projects under `./projects/<NG_PROJECT>/`. They build into a package's
file content (see each project's `angular.json` `outputPath`, e.g. `../../packages/<PACKAGE_NAME>/Files/src/js/<NG_PROJECT>`).

**Only when an Angular project exists**, it is wired into `MainSolution.slnx` via a `.esproj` (next to its
`package.json`). Because of that, **building the solution also builds the Angular bundle** — prefer:

```bash
dotnet build MainSolution.slnx -c dev-n8     # compiles C# AND runs the Angular (npm) build via the .esproj
```

over running `npm run build` by hand. Run `npm run build` directly only for a fast client-only iteration
when you don't want the whole solution to build. If there is **no** Angular project, there is no `.esproj`
and the solution is C#-only. Setup details (esproj + `global.json` + `<Build/>` in `.slnx`): see
[docs/angular-esproj-solution-integration.md](./docs/angular-esproj-solution-integration.md).

### /tests

Unit tests live under `./tests/<PACKAGE_NAME>/`; integration tests live under `./tests/<PACKAGE_NAME>.IntegrationTests/`.

### /.application

Reference binaries used for local build/test:
- `./.application/net-framework/` for `net472` targets.
- `./.application/net-core/` for `netstandard2.0` / modern targets.

Treat `.application` as read-only dependency input. **Only the frameworks present here are buildable** — if
`net-framework` is missing, `-c dev-nf` will fail and you must build `-c dev-n8` (see "Building locally").

### /.clio

clio configuration: `clioignore` (packaging exclusions), `workspaceSettings.json` (packages list),
`workspaceEnvironmentSettings.json` (environment settings).

---

## ⚠️ Deploying changes to Creatio — PICK THE RIGHT WORKFLOW FIRST

> **The live clio MCP guidance is authoritative over this static section.** This file is frozen at
> workspace-creation time, while tool names and workflows evolve with the installed clio. Before ANY
> deploy/schema operation, read the live channel first:
>
> 1. `get-guidance` with `name=core-rules` and `name=routing` — mandatory on every operation.
> 2. `get-tool-contract` (no args) — the compact index of EVERY tool, one line per tool; a
>    resident tool's line carries `(R)`. Resident tools are called natively by name.
> 3. Non-resident ("long-tail") tools are NOT advertised in `tools/list` — invoke them through the
>    `clio-run` executor: `{"command":"<tool>","args":{…}}`. Never assume a bare long-tail name is
>    callable directly.
>
> The rest of this section captures durable, hard-won FSM facts; the exact tool contracts always come
> from `get-tool-contract`.

### Step 0 — Detect the mode (do this once per environment, every session)

Check FSM mode via `clio-run` (tool `get-fsm-mode`, args `{"environmentName":"<env>"}`). It returns
`mode: "on" | "off"`.

You can also infer FSM by checking whether the local workspace package folder is the **same files** as the
Creatio install (e.g. on Windows a junction: `packages/<PKG>` ↔ `<creatio>/Terrasoft.Configuration/Pkg/<PKG>`
share an inode). In FSM the workspace edits ARE the server's filesystem.

### If FSM is ON (file-system mode)

The running app reads packages from the filesystem. Do **NOT** use `push-workspace` or `compile-creatio`
— do not trust `compile-creatio` here: it rebuilds from the **stale DB copy** and overwrites your good filesystem build.

| You changed… | Do this |
|---|---|
| **C# (`Files/src/cs`)** and/or **Angular (`projects/...`)** | `dotnet build MainSolution.slnx -c dev-n8` (one build covers both — the Angular `.esproj` runs the npm build), **then** restart via `clio-run` (tool `restart-by-environment-name`, which waits for readiness by default). Nothing else. (`npm run build` alone also works for a client-only iteration, but still restart afterwards.) |
| **Schema via clio MCP, except a client schema body (next row)** (schema tools such as `modify-entity-schema-column`, `update-entity-schema` — resolve the current set via `get-tool-contract`) | After the MCP call, flush the DB changes to the filesystem via `clio-run` (tool `pkg-to-file-system`, aka **2fs**) so they land in the workspace and persist. Package data written through MCP (seed rows and lookup registration in `sync-schemas`, `create-data-binding-db`, `upsert-data-binding-row-db`) also reaches the DB only: the schema files can already be on disk while the `Data/` folders are not, and the tool result warns about it. Write such a binding to disk on its own with `create-data-binding` and `from-environment: true` (resolve its contract via `get-tool-contract`); it replaces only that `Data/<binding>/` folder, as **2fs** would write it. **2fs** covers every package: it overwrites resources edited on disk and removes on-disk items the DB lacks (a new schema, for example); only the changed body of an existing client or C# schema stays as it is on disk. So when you have on-disk work: commit it, run **2fs**, review `git diff`, and restore the committed edits that **2fs** reverted or removed, keeping what it brought from the DB. Only then commit the package or run **2db**. |
| **Body of an existing client schema** (Freedom UI page or JavaScript module) saved via `update-page` / `update-client-unit-schema` (through `clio-run`) | Reload the browser tab. The save writes both the DB and the schema on disk (`Schemas/<name>/`, and `Resources/<name>.ClientUnit/` for captions passed in `resources`): no **2fs**, build or restart. |
| **Body (`.js`) of an existing client schema edited directly on the filesystem** | Reload the browser tab with the DevTools Network option "Disable cache" on. A normal or hard reload (Ctrl+Shift+R) keeps showing the old body, because the disk edit does not change the script URL. Without DevTools, run `pkg-to-db` (via `clio-run`) and reload normally. Until `pkg-to-db` runs, the checksum in the DB does not notice the disk edit: read the body again (`get-page`, or `get-client-unit-schema` through `clio-run`) before you save that schema with `update-page` / `update-client-unit-schema`, or a body based on an earlier read overwrites the disk edit without a conflict. Run `pkg-to-db` before you hand over in any case, so the DB matches the disk. It imports **every** package over the DB: bring DB-only work (package data, MCP schema changes) to disk first, following the commit, **2fs**, review and restore order in the row above the client schema rows. |
| **Any other schema/metadata edited directly on the filesystem** (resources, `metadata.json`, `descriptor.json`, a new schema) | Load the filesystem packages into the running database/runtime via `clio-run` (tool `pkg-to-db`, aka **2db**). It imports **every** package too. If DB-only work makes you run **2fs** first, restore your edits before **2db**: **2fs** reverts exactly this kind of edit, and **2db** would then import the old resources and no new schema. |
| **C# code or parameters of a process user task** (tools `create-user-task`, `modify-user-task-parameters`, and `update-schema` on a user task, all via `clio-run`) | The one exception to the `compile-creatio` rule above: these tools save the task and leave the compile to you. After the user confirms, run via `clio-run` the `compile-creatio` call that the answer of the tool names. A .NET Framework site then reloads by itself, so wait and do not restart; only on a .NET host ask the user and then restart (tool `restart-by-environment-name`). That compile rebuilds the package from the DB copy, so tell the user if the package also holds C# of its own (`Files/src/cs`). |
| **Package data (a `Data/` binding folder)** | `pkg-to-db` loads package definitions only; it leaves package data alone, so an edited or hand-made binding folder stays local. Apply the same values on the environment through `clio-run` (tools `create-data-binding-db`, then `upsert-data-binding-row-db`) — read `get-guidance name=data-bindings` first. |

The reload rules for client schema bodies, here and in the quick loop below, were measured on Creatio 10.3 (.NET); they are not verified on .NET Framework.

Key FSM facts learned the hard way:
- The package's compiled assembly comes from your local `dotnet build` (the workspace is the FS the app loads). **Build before you restart.** A restart is what loads the freshly built DLL.
- Client (Angular) bundles are served from the filesystem; after building + restart, **hard-reload the browser (Ctrl+Shift+R)** to bust the cached AMD bundle. This is for Angular bundles only; for schema bodies see the table above.
- DDL-style entity changes via MCP schema tools apply immediately to the DB/runtime; use **2fs** afterwards so they aren't lost from the workspace.

### If FSM is OFF (classic / database mode)

Use the default flow (read each contract via `get-tool-contract` first):
1. `push-workspace` (via `clio-run`) — install local packages into the environment.
2. `compile-creatio` (via `clio-run`) — **only** if C# schemas / source-code / executable process code changed (or the runtime reports "schema missing in runtime"). A full compilation can take minutes; if it returns exit-code 0 with an in-progress note, it has not finished — poll `compile-status` (via `clio-run`) instead of retrying. The same holds when your MCP client gives up first (`Request timed out`): never call `compile-creatio` again to check. If `compile-status` answers not-found, it lists the environment's newest compilation-history rows with the time each finished: only rows that finished after your call (the `started-utc` of compile-creatio's in-progress answer) can be your compile's (other compiles write rows too); it has finished only once its newest row is over seven minutes old, and a restart resting on those rows alone needs the user's confirmation; none yet means it has not finished a project yet or never started, and if none appears within ten minutes (about 20 for a full compile), treat it as not run and ask the user before compiling again - `last-compilation-log` could then only show an earlier compile's verdict. If the compile request stays open past the MCP response deadline, status polling can include the environment's compilation history alongside the same running operation. For a process compile, clio waits up to ten minutes for the compile POST. If it ends without a compile verdict, the operation reports a failed request marked `outcome-unconfirmed: true` and can still include history. Other builds can write those rows, so compare their timestamps with the operation start and ask the user before retrying or restarting.
3. `restart-by-environment-name` (via `clio-run`) — only if server assemblies were rebuilt or Redis was cleared. New C# does **not** load until this restart. It waits for readiness by default (`waitReady=true`), but a restart longer than the MCP response deadline (about 45 s) ends the call with exit-code 0 and an in-progress note: readiness - and, when the note says so, the restart request itself - is not confirmed until `restart-status` (via `clio-run`) reports it; `requestfailed` there means no restart is known to have happened: ask the user, then retry once. Typical warm-up is 1–10 minutes.

**Exception: C# code or parameters of a process user task** (via `clio-run`: `create-user-task`, `modify-user-task-parameters`,
and `update-schema` on a user task). These tools save the task on the environment, so the steps above do not
apply. After the user confirms, run via `clio-run` the `compile-creatio` call that the answer of the tool names. A .NET
Framework site then reloads by itself, so wait and do not restart. Only on a .NET host ask the user and then restart
(via `clio-run`: `restart-by-environment-name`).

**Quick loop for one client schema body** (Freedom UI page or JavaScript module) — skip the three steps above:
1. Read the current body and its checksum from the environment (`get-page`, or `get-client-unit-schema` through `clio-run`) and check that `packages/<PKG>/Schemas/<name>/<name>.js` in the workspace matches that body. If it does not, bring the file up to date before you edit it (`restore-workspace`, see step 4): the save replaces the whole body, so a stale file silently drops newer changes.
2. Edit that file and pass it as `"body-file": "<absolute path>"`, with the checksum you just read as `checksum`, to `update-page` (default `replace` mode) or `update-client-unit-schema` (through `clio-run`). Without `checksum`, `update-client-unit-schema` does not check for newer changes at all. The workspace then already holds the saved body. When you add new operations to a page that already has its own, follow the write modes in `get-guidance name=page-modification-overview`: it sends only the new operations with `append`, except for a body in the full `viewModelConfig` / `modelConfig` form, which needs `replace`. After an `append`, step 4 applies.
3. Reload the browser tab. Opening the page again without a reload keeps the old body.
4. The save itself reaches the DB only. If the body came from anywhere else (inline `body`, `append` mode, another file), or the save changed resources (`resources`, or the `Usr*` keys that `update-page` registers itself and lists in `registeredResourceKeys`), capture it before the next `push-workspace` of that package or the next save of that schema from its workspace file: commit your local edits and run `restore-workspace` (via `clio-run`) — otherwise the push or save restores the old body or captions. `restore-workspace` overwrites the local files of **every** package in the workspace: review `git diff` and re-apply the edits that were not on the environment yet before you push.

### Shared gotcha — clio auth dies after a restart

After a restart (`restart-by-environment-name` via `clio-run`), clio's session to the configuration
service often expires, so schema calls (`modify-entity-schema-column`, `compile-creatio` — `clio-run` targets) start
returning the HTML **login page** (parse error: `'<' is an invalid start of a value`).
The FSM-mode check (`get-fsm-mode` via `clio-run`) keeps working (different endpoint). Plan schema
changes **before** a restart, or re-establish the clio session before retrying schema operations.

---

## Building locally

| Target framework                                       | Command                                    |
|--------------------------------------------------------|--------------------------------------------|
| `netstandard2.0` / modern (default)                    | `dotnet build MainSolution.slnx -c dev-n8` |
| `net472` (only if `.application/net-framework` exists) | `dotnet build MainSolution.slnx -c dev-nf` |

- Add `-v n`/`-v d` only when diagnosing; default minimal verbosity is fine.
- On Windows, pass `MainSolution.slnx` without a leading `.\` — the leading backslash can be mangled by some shells.
- The solution builds the C# package(s) **and** any Angular `.esproj` (so one `dotnet build` produces the client bundle too).

## Data access (Freedom UI clients)

Freedom UI Angular modules MUST read/write data through `@creatio-devkit/common` `Model` + datasources
(`Model.create`, `model.load`/`insert`/`update`). **Never** use OData or raw DataService HTTP calls.
Paging uses `options.pagingConfig { rowsOffset, rowCount }`; sorting uses
`options.sortingConfig.columns[{ columnName, direction }]` where `direction` is the string `'asc'|'desc'|'none'`.

## Non-negotiable rules

- Never throw for expected business/validation flow. Return error-as-value (e.g. `ErrorOr`) where that pattern exists.
- Create/update unit tests for new or changed production code unless explicitly told otherwise.
- Build (and run tests, where they exist) for your changes unless explicitly told otherwise.
- Path-level `AGENTS.md` files override this one for their subtree.

## Agent usage guidance

- For custom configuration web-service implementation or review under `packages/<PKG>/Files/src/cs/EntryPoints/WebService` or `packages/<PKG>/Files/src/cs/EntryPoints/WebServices`, call `get-guidance name=configuration-webservice` before planning or editing.
- For corresponding test work under `tests/<PKG>/EntryPoints/WebService` or `tests/<PKG>/EntryPoints/WebServices`, or whenever the production change includes tests, also call `get-guidance name=configuration-webservice-tests`.
- If a `dbhub` (or equivalent) MCP database tool is configured, use it to **verify** data-layer outcomes directly (row counts, column types, stored content) instead of guessing.

## Workspace diary

Keep a persistent engineering diary to speed up future tasks.

Canonical diary file: `./.codex/workspace-diary.md`

Mandatory behavior:
- Before non-trivial work, read the latest relevant diary entries.
- After non-trivial work, append a new entry (append-only; never rewrite history).
- Keep entries concise, factual, path-referenced. Record key discoveries even for exploratory, no-code tasks.

Entry format:
```markdown
## YYYY-MM-DD - <short title>
Context: <why this work happened>
Decision: <important decision or approach>
Discovery: <important behavior/constraint learned>
Files: <path1>, <path2>
Impact: <how this helps future tasks>
```

## Creating package test projects (required)

Clio is the only approved way to scaffold package unit-test and integration-test projects.
Do not hand-create test `.csproj`, `.sln`, or `.slnx` files, run `dotnet new` test templates,
or invent a separate test harness. Write scenario-specific test cases inside the Clio-generated
projects, using their existing frameworks, base fixtures, and configuration conventions.
This rule concerns package C# tests; retain the existing Angular test tooling for UI tests.

Run these commands from the Clio workspace root (the directory containing `.clio`):

```shell
clio unit-test --package <Package_Name>
clio integration-test --package <Package_Name>
```

For example, for package `UsrOrders`:

```shell
clio unit-test --package UsrOrders
clio integration-test --package UsrOrders --target-framework net8.0
```

Integration tests default to `net10.0`; select `--target-framework` to match the intended test runtime.
Before adding integration scenarios, read `get-guidance name=integration-testing`.
For MCP, discover contracts with `get-tool-contract`, then invoke the existing tools through `clio-run`:

```json
{"command":"new-test-project","args":{"package-name":"UsrOrders","workspace-path":"<absolute-workspace-path>","environment-name":"<registered-environment>"}}
```

```json
{"command":"new-integration-test-project","args":{"package-name":"UsrOrders","workspace-path":"<absolute-workspace-path>","target-framework":"net8.0"}}
```

Use the workspace root even when working inside a nested UI project. Unit-test MCP scaffolding
requires a registered environment name; integration-test scaffolding does not.
Verify the command's exit code and the resulting solution membership before reporting success:

| Scaffold | Generated test project | Test solution | Workspace solution |
|---|---|---|---|
| Unit | `tests/UsrOrders/UsrOrders.Tests.csproj` | `tests/UnitTests.slnx` | `MainSolution.slnx` |
| Integration | `tests/UsrOrders.IntegrationTests/UsrOrders.IntegrationTests.csproj` | `tests/IntegrationTests.slnx` | `MainSolution.slnx` |

Both solutions must contain the generated test project. UnitTests.slnx also contains the package
project under test. Rerunning the unit scaffold repairs missing registrations and preserves existing
project/fixture files. The integration scaffold refuses an existing project directory to protect
customizations. If Clio reports an error, report the diagnostic and fix the Clio workflow; do not
bypass it by inventing another test project. Scaffolding alone does not prove the tests pass.
