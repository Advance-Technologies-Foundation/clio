# SPEC: ENG-91847 User task element (generic + custom): usability + end-to-end scenario - delivery 1, user task code

**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**ADR**: [adr-eng-91847-user-task-code.md](../adr/adr-eng-91847-user-task-code.md)
**Stories**: [1](../stories/story-eng-91847-user-task-code-1.md) (writer, body rules, create with a body),
[2](../stories/story-eng-91847-user-task-code-2.md) (parameters, directions, optional workspace, CLI build),
[3](../stories/story-eng-91847-user-task-code-3.md) (get-schema and update-schema),
[4](../stories/story-eng-91847-user-task-code-4.md) (compile note, docs, MCP facts, e2e, stand gate)
**Test plan**: [tp-eng-91847-user-task-code.md](../test-plans/tp-eng-91847-user-task-code.md)
**Plan**: https://creatio.ghe.com/engineering/bpms-tools-research/pull/25 (research, stand probes, design)
**Status**: decided. The task owner chose both deliveries on 2026-12-26; this set covers delivery 1, which goes first.

> One clio PR carries this BMAD set together with the code. The guidance article ships in a clio-knowledge PR that
> merges right after the clio PR and before the clio release.

## Problem

A custom user task with C# works on the platform: task, compile, process, mapping and run gave the right result on a
stand. The toolkit cannot drive that chain:

- No tool takes the C# body. `create-user-task` always sends it empty and `update-schema` handles source-code schemas only.
- The task commands start a package build and ignore its answer, so compiler errors are lost.
- A top-level `Guid` parameter cannot be created: clio sends type 11, which is `Enum`.
- `modify-user-task-parameters` resets the directions of all existing parameters and then tries to restore them through files.
- A direction needs file system development mode (FSM). Without it the command fails after the task was created.
- `create-business-process` says "compile-creatio not required" for a process on a task that was never compiled; the run
  then fails.

## Users and use cases

An agent, or a developer at the CLI, who turns a business rule that several processes need into a custom user task.
Golden scenario: "Check a bank account number by its control digits. Several processes will need this check." One text
in, a flag and a reason out. The agent creates the task with C#, compiles it, repairs a compiler error if there is one,
builds a process on it and shows a run.

## Out of scope

- **Delivery 2** (follow-up, CrtProcessBuilder first): search in `list-user-tasks`, `get-user-task-signature`, describe of all
  parameters of a generic task, the notices N1-N4. It covers ENG-92909 "Process element signatures — increment 1:
  user-task parameter discovery".
- The clio-knowledge article (plan item W5a): a separate PR in that repository.
- Palette row, edit page and icons in the same call; waiting tasks; case steps; a C# check before the save; deleting a task
  whose code does not compile.

Not supported by a custom task after this delivery: a top-level file, a single composite object, an entity collection, an
image, encrypted text, a direction without FSM and a linked workspace.

## Requirements

| # | Requirement | Story |
|---|---|---|
| R1 | `create-user-task` and the CLI verb `add-user-task` take `body` / `body-file` with the meaning they have in `update-schema`. The body is stored, read back and compared; a mismatch is an error that says the task exists without its code. | 1 |
| R2 | A body without the namespace `Terrasoft.Core.Process.Configuration`, without `partial class <final name>` or without an `InternalExecute` override is refused before any request, with the expected skeleton. | 1 |
| R3 | A save is sent once. A lost answer is reported as "unknown, read the task before you repeat". | 1, 3 |
| R4 | A parameter change sends back everything it received: `parentSchemaUId`, unknown fields and the body. | 2 |
| R5 | `Guid` is sent as type 0. `File` is accepted as an item of a composite list and refused at the top level with that advice. `resulting` defaults to false for every parameter: Creatio accepts one result of an element, and with two a process that branches after the task cannot be saved (measured). A task with several results gets a warning. A title with `;` or `=` arrives unchanged from the MCP tool. | 2 |
| R6 | A direction is stored only when FSM is on, a workspace is given and it holds the package; only that package is loaded into the database. Otherwise the task is saved, exit code 0, and a warning names the directions. A modify call that only sets directions which cannot be stored is refused before any write. | 2 |
| R7 | `workspace-path` is optional: the package and the task are resolved on the environment. | 2 |
| R8 | The MCP tools `create-user-task` and `modify-user-task-parameters` never build; their answer names `compile-creatio package-name=<package>`. The CLI verbs build, print compiler errors and return an honest exit code. | 2 |
| R9 | The platform's "no changes" build result ends the wait at once: an error for the two task verbs, a warning for every other caller. | 2 |
| R10 | `get-schema` and `update-schema` work on a user task when no source-code schema has that name. `update-schema` runs the body rules, also in dry-run, and names the compile call. | 3 |
| R11 | A process write whose request carries an element with `type` = `userTask` gets the changed compile note instead of "compile-creatio not required". | 4 |
| R12 | The texts of `body` and of `update-schema` ask for the user's consent before server code is added. Help, docs, the prompt, the capability map and the MCP tool facts match the new behavior; no budget ceiling is raised. | 1, 3, 4 |

## Constraints

- **Core floor.** The package compile sees a saved user task from Creatio core 10.2.261. On an older core the full compile is
  needed. clio does not read the core version, so every answer that names the package compile also says this.
- **Compile.** A build reloads the application. On the probe stand it took about 1 minute and the application answered again
  about 4.5 minutes after the start. .NET Framework reloads itself; .NET needs a restart.
- **One broken body blocks the configuration build of the whole environment** until the code is fixed or the task is deleted.

## Acceptance (clio side)

- A task is created with its C#; a dropped body, a bad body and a lost answer are reported as what they are (CU-01..03, CU-23).
- Parameters keep their directions through a change, all supported types are sent right, and no workspace is needed
  (CU-04..07, CU-09, CU-10, CU-13).
- The MCP tools send no build request and name the compile call; the CLI verbs tell the truth about the build
  (CU-11, CU-12, CU-14, CU-22).
- The code of a task is read and repaired with the existing schema tools (CU-15..18, CU-23).
- The compile note is honest for a process on a user task (CU-21).
- The contract, the short form, the prompt and the docs name `body`; the budgets hold (CU-08).
- e2e: EN-01, EN-02, ES-01, ES-03 and ES-05 are green; the manual stand gate G-1, G-2, G-3, G-4 and G-6 is green before the merge.

## Not verified

The plan marks these as not checked; the stand gate has to close the ones it covers.

| Point | Closed by |
|---|---|
| A .NET host: the restart after the compile | G-1 on .NET: passed on 2026-12-30 |
| FSM off (source says that create and save use no files) | G-3 |
| Values of a real file inside a composite list | G-6: passed on 2026-12-30 on .NET, by hand |
| A second code change in an assembly package (only the first load was run) | G-1 for the assembly package: passed on 2026-12-30 on .NET |
| A core before 10.2.261 (read in source, not run); whether the platform fix was ported to a 10.0 or 10.1 line | not covered |
| A page button and the designer view of the task | manual cases TC-07 and TC-02 of the plan |
