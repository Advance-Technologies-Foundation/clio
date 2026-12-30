# SPEC: ENG-91847 User task element (generic + custom): usability + end-to-end scenario - delivery 2, find and read a user task (clio side)

**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**ADR**: [adr-eng-91847-user-task-signature.md](../adr/adr-eng-91847-user-task-signature.md)
**Stories**: [1](../stories/story-eng-91847-user-task-signature-1.md) (search, signature, texts), [2](../stories/story-eng-91847-user-task-signature-2.md) (bundled package)
**Test plan**: [tp-eng-91847-user-task-signature.md](../test-plans/tp-eng-91847-user-task-signature.md)
**Package half**: https://creatio.ghe.com/engineering/crt-process-builder/pull/180
**Plan**: https://creatio.ghe.com/engineering/bpms-tools-research/pull/25
**Status**: decided. The task owner chose both deliveries on 2026-12-26. Delivery 1 is
[spec-eng-91847-user-task-code.md](spec-eng-91847-user-task-code.md); this set builds on its branch.

## Problem

An agent can create a user task with its code since delivery 1, but it cannot use a task that somebody else wrote:

- `list-user-tasks` returns the designer palette only. A custom task without a palette row is missing, and 70 of the 75 user
  tasks that product packages ship have no such row. The tool text says "including custom ones".
- No tool shows the parameters of a task. The agent guesses names, and the build refuses them one by one.
- A process on a task whose class is not loaded is saved and then fails at run time. The package now warns about it and names
  the compile call, but the `compile-creatio` texts send a process warning to `process-name`, which compiles the wrong package.

## Users and use cases

An agent, or a developer at the CLI, who builds a process on a task that is already on the environment: "Use our invoice task
in this process." The agent finds the task by words, reads its parameters, maps them, and hears before the first run that the
task was never compiled.

## Requirements

| # | Requirement | Story |
|---|---|---|
| R1 | `list-user-tasks` takes an optional `search`. Every word must occur in the name or the caption; a caption is read in the culture of the connection and in the default one. An answer line keeps the name and the UId first and adds the caption as a quoted string, the package and whether the task is on the palette. | 1 |
| R2 | Without `search` the request, the answer and the declared package requirement are the same as before. | 1 |
| R3 | The texts of `list-user-tasks` say that the palette is not the whole set of tasks. | 1 |
| R4 | A new read-only command and MCP tool `get-user-task-signature` returns one task by name or UId: what it is, the element type to use instead, whether its class is loaded, and its parameters. | 1 |
| R5 | An absent `classLoaded` stays absent: "cannot be told" is not shown as `false`. | 1 |
| R6 | An unknown task is an error that names the search. Nothing found by a search is an answer with exit code 0 and an advice. | 1 |
| R7 | When a warning says that the class of a user task is not loaded, `compile-creatio` is described as the call with `package-name` and the package the warning names. Other process warnings keep `process-name`, also the one about the after-save script of a user task, which is C# of the process. The create, modify and new-version texts name a user task whose class is not loaded among the saves that owe a compile, say that only an added or changed element is judged, and send the agent to the call that the warning names. | 1 |
| R8 | The search and the signature need the first CrtProcessBuilder version that answers with the member names clio reads (1.6.6.304). An older one is refused with the way to update. | 1, 2 |
| R9 | clio bundles that version. | 2 |
| R10 | No size ceiling of the MCP contracts is raised. | 1 |
| R11 | The text of `describe-business-process` says that a generic user task lists every parameter and that a missing input of another element does not mean that the input does not exist. | 1 |

## Out of scope

- The notices and the refusal texts themselves: the package half.
- The guide for custom user tasks: a clio-knowledge pull request.
- A CLI verb for `list-user-tasks`: it stays an MCP tool, as decided for the process designer tools.
- Stored values of parameters in the signature. A value can be a credential, and a caller that copies a default freezes it.

## Verification

The search, the signature, the refusal of an old package, the warning about a task that is not compiled and ten business requests to
AI agents were run on a .NET Framework environment. The search, the signature, the warning and two business requests were run on a .NET
host too. The merged package equals the bundled archive, except the version and the stamp in `descriptor.json`, so no second cut was
needed. Before any later cut the compile marker of the package is restamped in a commit of its own, see [every-process-builder-cut-restamps-the-compile-marker.md](../../docs/knowledge/Package/every-process-builder-cut-restamps-the-compile-marker.md). The runs and the full list of what is not verified are in the
[test plan](../test-plans/tp-eng-91847-user-task-signature.md).
