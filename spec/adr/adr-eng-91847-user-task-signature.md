# ADR: ENG-91847 User task element (generic + custom): usability + end-to-end scenario - delivery 2, find and read a user task (clio side)

**Status**: Accepted. The task owner chose both deliveries on 2026-12-26.
**Date**: 2026-12-29
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-signature.md](../prd/spec-eng-91847-user-task-signature.md)
**Test plan**: [tp-eng-91847-user-task-signature.md](../test-plans/tp-eng-91847-user-task-signature.md)

## Context

The operations `ListUserTasks` (with `search`) and `GetUserTaskSignature` come from CrtProcessBuilder; their contract is the body
of https://creatio.ghe.com/engineering/crt-process-builder/pull/180. clio exposes them to agents. The MCP contracts of the
process tools are close to their size ceilings: the tool index and the reply with seven contracts have
almost no free bytes.

## Decisions

**D1 - One lookup floor, two ways to apply it.** `UserTaskLookupRequirement.MinimumProcessBuilderVersion` is the only place with
the version. `get-user-task-signature` always needs it. `list-user-tasks` needs it only with a search, because the code of a
palette call works with every package that has the service; the requirement sits on a flag that is true only then. In practice an
environment behind the bundled version is refused earlier, on every process designer command, by the convergence rule
([adr-bundled-package-version-source-of-truth.md](adr-bundled-package-version-source-of-truth.md)). The floor is the backstop for
the two cases in which that rule only warns. *Rejected*: a floor for the whole tool, which states a need the palette does not have.

**D2 - An environment that ignores `search` is an error.** An old package would answer a search with the whole palette, and that
looks like a result. The version gate prevents it, and the answer is checked too: only a search fills `onPalette`, so a search answer
without it is refused. The check is there because two lines of the package are released and a higher version alone does not prove
that a package has the search.

**D3 - `get-user-task-signature` is a CLI verb and an MCP tool; `search` is on the MCP tool only.** `list-user-tasks` has no verb,
see [adr-ENG-90883-backend-process-designer.md](adr-ENG-90883-backend-process-designer.md).

**D4 - The signature is the package's answer with one field added.** `guidance` names the guide for the element type of the task.
clio knows which guides are published and the package does not. An element type clio does not know gives no guide.

**D5 - The floors of create, modify and new version stay.** These commands send nothing that needs the new package.

**D6 - Text is paid for with text.** The new index line and the longer texts are paid for by shorter sentences in the same or a
neighbouring contract. No ceiling moves.

**D7 - The archive is cut from the head of an open package pull request.** clio needs the version to test its own gates. The
merged pull request equals the archive, except the version and the stamp in `descriptor.json`, so it was not cut again. Before any
later cut the compile marker of the package is restamped in a commit of its own; no script or test asks for it.

**D8 - The answers use names that say what a member means.** `classLoaded` (the class of the task is loaded in the running
application, not: the package was compiled), `cannotBuildReason` (present only when the task cannot be built here) and `packageName`,
as in the other operations of the service. The archives 1.6.6.300 to 1.6.6.303 call them `compiled`, `note` and `package`. None of
them was released, so clio has no aliases and the lookup floor is 1.6.6.304. *Rejected*: aliases, which keep names that nobody uses.

## Consequences

- After the rebundle every process designer command refuses an environment with an older package and names
  `install-process-builder`. This is the usual effect of a rebundle, not a new rule.
- The compile advice depends on the warning text of the package: clio repeats the call that the warning names and does not
  parse it.
