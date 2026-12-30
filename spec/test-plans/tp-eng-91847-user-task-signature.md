# Test plan: ENG-91847 User task element (generic + custom): usability + end-to-end scenario - delivery 2, find and read a user task (clio side)

**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-signature.md](../prd/spec-eng-91847-user-task-signature.md)
**ADR**: [adr-eng-91847-user-task-signature.md](../adr/adr-eng-91847-user-task-signature.md)

The ids are those of the plan (https://creatio.ghe.com/engineering/bpms-tools-research/pull/25) and are not renumbered. The PU tests
are in the package repository.

## Risks

| Risk | Covered by |
|---|---|
| A search is ignored by an old package and the palette looks like the result | CU-19 |
| A call without a search changes for existing callers | CU-19 |
| "Cannot be told" is shown as "not compiled" | CU-20 |
| The warning that the class of a user task is not loaded leads to a compile of the wrong package | CU-24, G-5 |
| The shipped archive is older than the version clio asks for | `BundledProcessBuilderPackageTests` |
| clio and the archive name a member of the answer differently, and clio reads it as absent | `BundledProcessBuilderPackageTests`, ES-02, ES-04 |

## Unit (clio.tests)

| ID | Story | What | Test |
|---|---|---|---|
| CU-19 | 1 | `search` reaches the request; without it the request and the lines are as before; blank is no search; an old package is refused only for a search; facts that are absent are left out; a caption is one quoted string; a palette that answers a search is refused; a search is bounded in time; nothing found gives exit code 0 and an advice | `ListUserTasksServiceTests`, `ListUserTasksCommandTests`, `ListUserTasksToolTests`, `ProcessDesignerRequiresPackageAttributeTests` |
| CU-20 | 1 | The route on both hosts; the body; the time limit; every field of the answer; an absent `classLoaded`; the guide by element type; an unknown task, an HTML page and an answer without an envelope are errors; the version gate; unknown and missing arguments | `UserTaskSignatureServiceTests`, `GetUserTaskSignatureCommandTests`, `GetUserTaskSignatureToolTests`, `ServiceUrlBuilder` tests |
| CU-24 | 1 | Every `compile-creatio` text that names the trigger sends the warning that the class of a user task is not loaded to `package-name`, and the after-save script of a user task to `process-name`; the create, modify and new-version texts name a user task whose class is not loaded and send the agent to the call the warning names; the modify and new-version texts say that an untouched element gives no warning | `CompileCreatioToolTests` |
| CU-29 | 1 | The archive has the warning that the class of a user task is not loaded, with the marker clio looks for and the `package-name` route; `describe-business-process` explains a missing input; clio knows a guide for every element type the archive can name | `BundledProcessBuilderPackageTests`, `DescribeProcessToolTests` |

Budgets: `ToolContractPayloadBudgetTests`. Archive: `BundledProcessBuilderPackageTests`.

## e2e (clio.mcp.e2e)

| ID | Story | Lane | What |
|---|---|---|---|
| EN-03 | 1 | no stand | `get-user-task-signature` refuses an unknown argument before the environment is looked up, and is reachable with an empty `Features` map |
| ES-02 | 1 | `McpE2E.ProcessDesigner`, needs an environment, read-only | the palette has `ReadDataUserTask` with its UId; a search finds `CheckCanExecuteOperationUserTask`, which is not on the palette; an empty result is a success |
| ES-04 | 1 | sandbox, `McpE2E.ProcessDesigner`, read-only | the signature of `CheckCanExecuteOperationUserTask`: names and types, by name and by UId; an unknown task is refused |

## Stand gate, by hand

| ID | What |
|---|---|
| G-5 | A task that is saved and not compiled: `create-business-process` and `modify-business-process` warn and name the package, the create answer does not say that nothing is owed, and the run fails with the hint about the missing class. After the compile the class is loaded, the warning is gone and the run finishes. On .NET it takes the restart too. Test: `CustomUserTaskGoldenE2ETests.CustomUserTask_Should_BeReportedAsNotCompiled_UntilItsClassIsLoaded`. Run it with a package that is not an assembly package: for a task of an assembly package that was never built the platform raises another exception, and the hint of `run-process` is not expected to recognise it |

| Date | ID | Host, core, FSM, package type | Result |
|---|---|---|---|
| 2026-12-29 | EN-03 | no stand | passed |
| 2026-12-29 | old package, by hand | .NET Framework, core 10.3.1590.0, FSM off, CrtProcessBuilder 1.6.6.299, clio 3ab0691a4 | passed: `list-user-tasks` with `search`, `get-user-task-signature` and `describe-business-process` each name the installed and the needed version and warn that the update reloads the site |
| 2026-12-29 | ES-02, ES-04 and the `GenericUserTask` class (ES-01, ES-03, ES-05) | .NET Framework, core 10.3.1590.0, FSM off, CrtProcessBuilder 1.6.6.300, clio 3ab0691a4 | passed, 11 of 11, 2.4 min |
| 2026-12-29 | `CustomUserTaskGoldenE2ETests`: G-3 (G-1 with G-4), G-5, G-6 | the same stand and versions | passed, 3 of 3, 22.7 min: repair, compile, run and change 11 min 44 s; not compiled until the class is loaded 5 min 32 s; typed values and a list 5 min 17 s |
| 2026-12-29 | TC-11 to TC-20 of the Jira task: ten business requests, each to an AI agent without memory of earlier work | the same stand and versions | passed, 10 of 10, see the next table |
| 2026-12-29 | install of the bundled archive | .NET Framework, core 10.3.1590.0, FSM off, CrtProcessBuilder 1.6.6.301 over 1.6.6.300, clio 1b3915770 | passed; the first three searches after it took 6.8 to 9.6 s, with the start of clio |
| 2026-12-29 | e2e tests with `GetUserTaskSignature`, `ListUserTasks` or `GenericUserTask` in the name | the same stand, 1.6.6.301, clio 1b3915770 | passed, 16 of 16, 5.4 min |
| 2026-12-29 | G-5 | the same stand, 1.6.6.301, clio 1b3915770 | passed, 7.1 min |
| 2026-12-29 | install of the bundled archive | the same stand, 1.6.6.302 | passed |
| 2026-12-29 | e2e tests with `GetUserTaskSignature`, `ListUserTasks` or `GenericUserTask` in the name | the same stand, 1.6.6.302 | passed, 16 of 16, 4.1 min |
| 2026-12-29 | `CustomUserTaskGoldenE2ETests` | the same stand, 1.6.6.302 | 2 of 3 passed. `CustomUserTask_Should_BeRepairedCompiledRunAndChanged` (G-3) failed: the site was away for three minutes at the first compile, and no compile was recorded. Passed on 1.6.6.303, see below |
| 2026-12-29 | the notice about a required input without a value, by hand | the same stand, 1.6.6.302 | passed: it stays for a process without a value and is gone where a script sets it |
| 2026-12-29 | install of the bundled archive | the same stand, 1.6.6.303, clio faea17165 | passed |
| 2026-12-29 | e2e tests with `GetUserTaskSignature`, `ListUserTasks` or `GenericUserTask` in the name | the same stand and versions | passed, 16 of 16, 3.0 min |
| 2026-12-29 | `CustomUserTaskGoldenE2ETests`: G-3 (G-1 with G-4), G-5, G-6 | the same stand and versions | passed, 3 of 3, 19.1 min |
| 2026-12-29 | the notice about a required input without a value, by hand | the same stand and versions | passed: it stays for a process without a value and is gone where a script sets it |
| 2026-12-29 | `list-user-tasks` with `search` and `get-user-task-signature` against 1.6.6.303 | the same stand, clio 74844c4cc | both refused: they name 1.6.6.304 and warn that the update restarts the site |
| 2026-12-29 | install of the bundled archive | the same stand, 1.6.6.304, clio 74844c4cc | passed |
| 2026-12-29 | `classLoaded`, `cannotBuildReason`, `packageName` in the answer of `get-user-task-signature` | the same stand, 1.6.6.304 | passed on a compiled custom task and on `AutoGeneratedPageUserTask` |
| 2026-12-29 | the notice about a required input that is a Boolean (`Active` of `SynchronizeSubjectRemindingUserTask`) | the same stand | 1.6.6.303 reported it, 1.6.6.304 does not; the six other required inputs are still reported |
| 2026-12-29 | e2e tests with `GetUserTaskSignature`, `ListUserTasks` or `GenericUserTask` in the name | the same stand, 1.6.6.304 | 16 of 16 passed, 3.2 min |
| 2026-12-29 | `CustomUserTaskGoldenE2ETests` | the same stand, 1.6.6.304 | 3 of 3 passed, 20.1 min |

### Agent scenarios

The AS rows of delivery 2 in the plan and the cases of the Jira task that cover them. The TC ids are those of the Jira task, not those
of the plan. Every case ran on 1.6.6.300.

| ID | What | Covered by |
|---|---|---|
| AS-02 | an existing task is reused in a process that a saved record starts | TC-16, with the discount task and a new contact; the bank account request itself is TC-04, run for delivery 1 |
| AS-03 | the agent finds a task by words and reads its parameters before use, and builds no copy | TC-11, TC-13, TC-20 |
| AS-12 | a question about a task is answered and nothing changes | TC-12 |
| no AS row | a task that is saved and not compiled | TC-14 |
| no AS row | a required input without a value is found and repaired | TC-17 |
| no AS row | the named task does not exist; a standard task that is not on the palette; the list of a package's own tasks | TC-15; TC-18; TC-19 |
| 2026-12-30 | install of cliogate and of the bundled archive on a stand that had neither | .NET 10.0.16, core 10.3.1614.0, FSM off, CrtProcessBuilder 1.6.6.304, clio 03561e6d2 | the first install of the archive, started right after cliogate had restarted the site, ended with "not confirmed" and nothing was installed; the second passed |
| 2026-12-30 | `classLoaded` of a new task, by hand | the same stand and versions, ordinary package | passed: `false` after the compile, `true` after the restart |
| 2026-12-30 | e2e tests with `GetUserTaskSignature`, `ListUserTasks` or `GenericUserTask` in the name | the same stand and versions | passed, 16 of 16, 1.9 min |
| 2026-12-30 | `CustomUserTaskGoldenE2ETests`: G-3 (G-1 with G-4), G-5, G-6, each with the restart | the same stand and versions | passed, 3 of 3, 10.8 min |
| 2026-12-30 | two business requests, each to a new AI agent without memory of earlier work | the same stand and versions | passed: one agent found an existing task by `search` and built a process on it without new code; the other wrote, compiled and loaded a task and built a process on it. The answers of both processes were checked by runs |

The other AS rows belong to delivery 1. AS-08, a file inside a list, has no case and was not run.

## Not verified

- The silence of the notice about a required input when the process has code that the scan does not read (new in 1.6.6.303).
- The archive that is cut after the package pull request is merged. Before that cut the compile marker of the package is restamped in
  a commit of its own; no script or test asks for it.
- A search by a caption in the culture of the connection and in the default one.
- A file inside a list parameter.
- An environment with file system mode on.
- A core older than 10.2.261.
- The time and the size of the answer of a search on an environment with many user tasks.
- The hint of `run-process` for a task of an assembly package that was never built.
