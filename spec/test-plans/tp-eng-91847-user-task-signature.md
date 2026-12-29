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
| A warning about a user task leads to a compile of the wrong package | CU-24, G-5 |
| The shipped archive is older than the version clio asks for | `BundledProcessBuilderPackageTests` |

## Unit (clio.tests)

| ID | Story | What | Test |
|---|---|---|---|
| CU-19 | 1 | `search` reaches the request; without it the request and the lines are as before; blank is no search; an old package is refused only for a search; facts that are absent are left out; a caption is one quoted string; a palette that answers a search is refused; a search is bounded in time; nothing found gives exit code 0 and an advice | `ListUserTasksServiceTests`, `ListUserTasksCommandTests`, `ListUserTasksToolTests`, `ProcessDesignerRequiresPackageAttributeTests` |
| CU-20 | 1 | The route on both hosts; the body; every field of the answer; an absent `compiled`; the guide by element type; an unknown task, an HTML page and an answer without an envelope are errors; the version gate; unknown and missing arguments | `UserTaskSignatureServiceTests`, `GetUserTaskSignatureCommandTests`, `GetUserTaskSignatureToolTests`, `ServiceUrlBuilder` tests |
| CU-24 | 1 | Every `compile-creatio` text that names the trigger also has the user task case; the create, modify and new-version texts name a user task whose class is not loaded and send the agent to the call the warning names | `CompileCreatioToolTests` |
| CU-29 | 1 | The archive has the warning about a user task, with the marker clio looks for and the `package-name` route; `describe-business-process` explains a missing input; clio knows a guide for every element type the archive can name | `BundledProcessBuilderPackageTests`, `DescribeProcessToolTests` |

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

## Not verified

- ES-02, ES-04 and G-5 were not run: no environment had the new package.
- The answers of both operations over HTTP, on .NET Framework and on .NET.
- The refusal of an environment with an older package, over the real MCP path.
- The time and the size of the answer of a search on an environment with many user tasks.
- The archive has not been installed anywhere.
- The hint of `run-process` for a task of an assembly package that was never built.
