# Test plan: ENG-91847 User task element (generic + custom): usability + end-to-end scenario - delivery 1, user task code (clio side)

**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-code.md](../prd/spec-eng-91847-user-task-code.md)
**ADR**: [adr-eng-91847-user-task-code.md](../adr/adr-eng-91847-user-task-code.md)
**Plan**: https://creatio.ghe.com/engineering/bpms-tools-research/pull/25

The ids are those of the plan and are not renumbered. CU-19, CU-20, CU-24, ES-02, ES-04, G-5 and all PU tests belong to
delivery 2. CU-25 to CU-28 and ES-05 are added here and are not in the plan. The agent scenarios (AS) and the manual cases (TC) of the plan are run from the plan, not from this file.

## Risks

| Risk | Covered by |
|---|---|
| The body is dropped and everybody reports success | CU-01, G-1 |
| A parameter change resets directions or loses unknown fields | CU-04, CU-06 |
| A compiler error is reported as success | CU-11, CU-22, G-4 |
| A repeated write after a lost answer | CU-23 |
| A repair of a task overwrites a source-code schema with the same name | CU-26 |
| "Not required" is said while a compile is owed, or a second compile is asked for | CU-21 |
| "No changes" breaks `compile-package` or `push-workspace` | CU-22 |
| Source-code schemas change behavior in `get-schema` / `update-schema` | CU-17, CU-18, existing tests |

## Unit (clio.tests)

Per commit: `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer|Module=Package)"`.
Before the PR opens and before it is marked ready: `--filter "TestCategory=Unit"` (`BindingsModule.cs` changes).

Test classes marked (new) are proposed names.

| ID | Story | What | Test |
|---|---|---|---|
| CU-01 | 1 | Create with a body: create, save, get, save with body, get, in this order; the body of the second save is the sent one. The read-back returns another body: an error that says "the task exists without its code" | `UserTaskSchemaWriterTests` (new), `CreateUserTaskCommandTests` |
| CU-02 | 1 | A body without the namespace, without `partial class <final name>` or without `InternalExecute` is refused and NO request was sent. The final name includes the prefix | `UserTaskBodyRulesTests` (new), `CreateUserTaskCommandTests` |
| CU-03 | 1 | Create without a body: requests as today; the answer says that the task does nothing yet | `CreateUserTaskCommandTests` |
| CU-04 | 2 | Modify returns `parentSchemaUId` and an unknown field of every parameter and of the schema unchanged, and the existing body | `ModifyUserTaskParametersCommandTests`, `UserTaskDirectionPreservationTests` |
| CU-05 | 2 | `File` at the top level is refused and the text names the list form; as an item it is sent as 41 | `CreateUserTaskCommandTests` |
| CU-06 | 2 | A direction with FSM off, with FSM on but no workspace, with FSM on and a workspace that is not linked: exit code 0 and a warning with the names. With FSM on and a linked workspace: files are patched and the load request names ONE package. Modify without a direction makes no FSM request; modify with only a direction that cannot be stored is refused before any write | `CreateUserTaskCommandTests`, `ModifyUserTaskParametersCommandTests`, `FileDesignModePackagesTests` |
| CU-07 | 2 | Without `workspace-path` the package UId is read from the environment; an unknown package fails before any write | `CreateUserTaskCommandTests` |
| CU-08 | 1, 4 | Contract, short form, prompt and docs name `body`; its text asks for the user's consent; budgets hold. The guide name comes with the re-pin of `curated-knowledge-names.json` (ADR, settled point 7) | `UserTaskToolTests`, `ToolContractPayloadBudgetTests` |
| CU-09 | 2 | Top-level `Guid` and `Unique identifier` are sent as 0. The existing test that pins 11 is corrected | `CreateUserTaskCommandTests` |
| CU-10 | 2 | `resulting` omitted: false; an explicit value wins; several results of one task give a warning on create and modify | `CreateUserTaskCommandTests`, `ModifyUserTaskParametersCommandTests` |
| CU-11 | 2, 4 | MCP tools: no build request; the answer has the marker "until the configuration is compiled", the compile call with the package, and always the sentence about the full compile on a core older than 10.2.261, with no version request; the published fact "rebuilds the environment" is false for both tools. CLI verbs: compiler errors give a non-zero exit code with file, line and text; no delete request; a build that does not report in time is "unknown" with a non-zero exit code | `CreateUserTaskCommandTests`, `ModifyUserTaskParametersCommandTests`, `UserTaskToolTests` |
| CU-12 | 2 | CLI: a call with body AND direction builds once | `CreateUserTaskCommandTests` |
| CU-13 | 2 | A title with `;` and `=` from the MCP tool arrives unchanged | `UserTaskToolTests` |
| CU-14 | 2 | A .NET environment: the answer asks for the restart; .NET Framework: it does not | `CreateUserTaskCommandTests` |
| CU-15 | 3 | `get-schema` returns the body of a user task; both tool texts name user tasks | `GetSourceCodeSchemaCommandTests`, `GetSchemaToolTests` |
| CU-16 | 3 | `update-schema` changes only `body`; every other field of the loaded JSON goes back equal | `SourceCodeSchemaUpdateCommandTests` |
| CU-17 | 3 | Same name in both managers: source code wins, with ONE lookup request. A first lookup without an answer is an error, not a fall-through | `GetSourceCodeSchemaCommandTests`, `SourceCodeSchemaUpdateCommandTests` |
| CU-18 | 3 | The answer of `update-schema` for a user task names the compile call and has the sentence about older cores; for source code it gains only `schemaKind` | `SourceCodeSchemaUpdateCommandTests` |
| CU-21 | 4 | create, modify and modify as new version: a request that carries an element with `type` = `userTask` gets the changed note ("… if you have, nothing is owed"); any other request keeps the note of today; a warning with the marker still removes it | `CreateBusinessProcessToolTests`, `ModifyBusinessProcessToolTests`, `ModifyProcessAsNewVersionToolTests` |
| CU-22 | 2 | The platform answers "no changes" (build result 2): always at once. The two task verbs: "nothing was compiled", non-zero exit code. `compile-package`, with and without `--wait` and `--changed-only`, and `compile-creatio package-name`: a warning, exit code 0. `push-workspace` with an unchanged standalone package still succeeds | `PackageBuilderVerdictTests`, the `compile-package` and workspace installer tests |
| CU-25 | 2 | `changed-only`: sends the incremental build and keeps the wait; every advice to run it again repeats the option; without a package it is refused and nothing is compiled; without the option the package compile is the rebuild of before | `CompilePackageCommand.Tests.cs`, `CompileCreatioToolTests`, `PackageBuilderVerdictTests` |
| CU-23 | 1, 3 | `update-schema` with a body without the class: refused, no save; dry-run gives the same error. A lost answer to a user task save: "unknown, read the task before you repeat", and no second save; the same for both saves of create | `SourceCodeSchemaUpdateCommandTests`, `UserTaskSchemaWriterTests` (new) |
| CU-26 | 1, 3 | The final name belongs to a C# source-code schema, or the environment does not tell: create is refused before the first write. `create-schema` refuses the name of a user task in the same way. `get-schema` and `update-schema` name the kind they found in `schemaKind`, dry-run included | `CreateUserTaskCommandTests`, `SourceCodeSchemaCreateCommandTests`, `GetSourceCodeSchemaCommandTests`, `SourceCodeSchemaUpdateCommandTests` |
| CU-27 | 3 | `update-schema` on a partial task whose stored code has no `InternalExecute`: with a schema `<task>Partial` a body with the method is refused; without that schema the body is saved with a warning; no answer to the lookup is an error. The skeleton leaves the method out | `UserTaskBodyRulesTests`, `SourceCodeSchemaUpdateCommandTests` |
| CU-28 | 4 | `run-process` without a run id for a task class that is not loaded: status `error` and the hint, not `not-started` | `RunProcessToolTests` |

For CU-22 cover both values of `success` next to build result 2: the plan does not record which one the platform sends.
`push-workspace` builds standalone packages only for a .NET Framework environment from a non-Windows host, so that test has to
set both conditions.

## e2e (clio.mcp.e2e)

| ID | Story | Lane | What |
|---|---|---|---|
| EN-01 | 4 | no stand | the contract of `body` |
| EN-02 | 4 | no stand | an unknown argument is refused by the tool before the environment is looked up. A bad body needs the name prefix of the environment: ES-05, and CU-02 and CU-23 without a stand |
| ES-01 | 4 | sandbox, `McpE2E.ProcessDesigner`, no compile, runs in CI | a stock generic task with input and output: saved, described, run |
| ES-03 | 4 | sandbox, `McpE2E.ProcessDesigner`, no compile, runs in CI | an unknown task name is refused |
| ES-05 | 4 | sandbox, `McpE2E.ProcessDesigner`, no compile, runs in CI | a custom task keeps its code when its parameters change, gives the new code back after `update-schema`, and code of the wrong shape is refused by create and update. Ignored with FSM on, where the deleted task can leave a `.cs` file that breaks the next build |

## Stand gate, by hand (story 4)

Fixture `CustomUserTaskGoldenE2ETests`: `LocalOnly` + `[Explicit]` + `McpE2E.Sandbox` + `McpE2E.Manual`, `NonParallelizable`, 25
minutes per test on a fast stand and up to 90 where the reload is slow. It compiles and restarts a stand, so it never runs in CI: it is a gate before the merge, not a regression gate.

| ID | What |
|---|---|
| G-1 | The bank account check. Scratch package; `create-user-task` with body; `compile-creatio package-name` with `changed-only`, wait by `compile-status`; restart on .NET only; read the code back; create the process, also in another package; describe; run with a valid number: valid; with one wrong digit: not valid and a reason; with an empty text: not valid and another reason; change the code and run again; clean up. Once for an ordinary and once for an assembly package, on both hosts |
| G-2 | The same task behind a record signal. Proof: the element log of the run |
| G-3 | G-1 with FSM off. The environment is prepared by hand; the test only checks the state and is ignored otherwise |
| G-4 | A body with an error: the answer names the file and line; `update-schema` + compile repair it; the run works |
| G-6 | Lookup (a real contact id; the task returns the contact's name), Guid, Money and a composite list in, a list and a total out, the returned list read by a second element of the same task; items mapped one by one; values, not only the number of rows, are checked |

Rules:

- Name the core version, host, package type and FSM state of each run below.
- When the compile result is unknown the artifacts stay and the test names them.
- Break one expected value and see the test fail before trusting it.
- A write is not repeated after a timeout: the application reloads after a compile and the first requests can time out.

| Date | ID | Host, core, FSM, package type | Result |
|---|---|---|---|
| 2026-12-26 | G-1 with G-4 | .NET Framework 4.8, core 10.3.0.0, FSM on, ordinary package, compiled without `changed-only` | passed, 11 min |
| 2026-12-26 | G-6 | the same stand, compiled without `changed-only` | passed, 5 min |
| 2026-12-26 | direction through the CLI | .NET Framework 4.8, core 10.3.0.0, FSM on, linked workspace: `modify-user-task-parameters --set-direction "P1=In\|P2=Out"` | passed: In and Out are in `metadata.json` and in the database, the code is unchanged |
| 2026-12-26 | G-2 | .NET Framework, FSM off, ordinary package | passed: an insert signal on Account starts the process, the task runs, and its output decides whether the notes are written; every element in the log is completed |
| 2026-12-26 | G-1 with G-4 and G-6 | .NET Framework, core 10.3.1560, FSM off, ordinary package, compiled without `changed-only` | both failed: after the compile error and its repair the site did not load the new code within 30 min; in the other test clio stopped waiting after 600 s although the build had succeeded. This is why the fixture compiles with `changed-only` |
| 2026-12-26 | G-3 (G-1 with G-4, FSM off) | the same stand, compiled with `changed-only` | passed, 13 min |
| 2026-12-26 | G-6 | the same stand, compiled with `changed-only` | passed, 6 min |
| 2026-12-26 | ten business requests to AI agents without memory of earlier work | the same stand | passed: the test cases TC-01 to TC-10 of the Jira task. The two requests that need no custom task did not get one. Checked by runs, and the processes with a custom task in the Process Designer |
| 2026-12-27 | ES-01, ES-03, ES-05 | .NET Framework, core 10.3.1560, FSM off, ordinary package | passed, 3 of 3 on the code merged with `master` and with the review fixes. ES-05 is skipped on a stand with FSM on |
| 2026-12-27 | CU-26 and CU-27 by hand through the CLI, no write | the same stand | passed: create with the name of a source-code schema is refused and nothing is created, and so is `create-schema` with the name of a user task; `update-schema --dry-run` on the stock partial task `ApprovalUserTask` refuses a body with `InternalExecute` and accepts one without it |
| 2026-12-29 | ES-01, ES-03 | .NET Framework 4.8, core 10.3.0.0, FSM on, CrtProcessBuilder 1.6.6.299 | passed, 2 of 2 on the code merged with `master` 60d5b83d1. ES-05 was skipped because FSM is on; see the next row |
| 2026-12-29 | ES-01, ES-03, ES-05 | .NET Framework, core 10.3.1590, FSM off, ordinary package, CrtProcessBuilder 1.6.6.299 | passed, 3 of 3 on 0ca23daaf |
| 2026-12-29 | G-3 (G-1 with G-4, FSM off) | the same stand, compiled with `changed-only` | passed, 12 min |
| 2026-12-29 | G-6 | the same stand, compiled with `changed-only` | passed, 5 min |
| 2026-12-29 | the ten business requests again, new AI agents, corrected guide | the same stand | passed, 10 of 10. Checked by runs, by the records the processes wrote and by the page button in a browser; one process with a custom task was opened in the Process Designer |
| 2026-12-30 | ES-01, ES-03, ES-05 | .NET 10.0.16, core 10.3.1614.0, FSM off, ordinary package, CrtProcessBuilder 1.6.6.304 | passed, 3 of 3 on 4fc5fbd4b |
| 2026-12-30 | G-3 (G-1 with G-4, FSM off) | the same stand, compiled with `changed-only`, restarted by the test | passed, 6 min |
| 2026-12-30 | G-6 | the same stand, compiled with `changed-only`, restarted by the test | passed, 3 min |
| 2026-12-30 | a parameter code that cannot name a property, by hand | the same stand | passed: `create-user-task` refuses a code with a dot, a reserved word of C# and the name of the task, `modify-user-task-parameters` refuses a code with a dot, and no task is created |
| 2026-12-30 | the bank account request, a new AI agent without memory of earlier work, clio of the second delivery | the same stand | passed: the agent wrote the task, compiled the package, restarted the site and built the process; a valid number, a wrong control digit and an empty text gave the expected answers |
| 2026-12-30 | G-1 with G-4 | the same .NET stand, **assembly package**, compiled with `changed-only`, restarted by the test | passed, 4 min; the history shows builds of the package's own project. The test changes the code of a task that is already loaded and runs the new code |
| 2026-12-30 | G-6 | the same .NET stand, assembly package | passed, 2 min |
| 2026-12-30 | G-6, a real file inside a list, by hand | the same .NET stand, ordinary package | passed: the Process file element reads two attachments of a contact, the task gets them as a list, reads name and content of both and returns the list, and a second element of the same task reads the same two files; a contact without files gives 0 |
| 2026-12-30 | G-2, by hand | the same .NET stand, ordinary package | passed: an insert signal on Account starts the process; a wrong number writes the reason to the notes, a right number writes nothing; every element in the log is completed |

## Not verified and not covered

- Run on .NET only: an assembly package on the final code (G-1) and a real file inside a list (G-6). On .NET Framework only the first load of a task from an assembly package was run, before the implementation.
- A compile with `changed-only` on a stand with FSM on is not covered: the runs with FSM on compiled without it, and the runs with it had FSM off.
- In G-1 the process was built in the package of the task; a process in another package is not covered.
- A stored direction has no automated stand test: it was checked by hand, see the table.
- A core before 10.2.261 is not covered: the sentence about the full compile rests on the platform source.
- No CI gate exists for the golden chain.
