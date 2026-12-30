# ADR: ENG-91847 User task element (generic + custom): usability + end-to-end scenario - delivery 1, user task code

**Status**: Accepted. The task owner chose both deliveries on 2026-12-26; delivery 1 (this ADR) goes first.
**Date**: 2026-12-26
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-code.md](../prd/spec-eng-91847-user-task-code.md)
**Test plan**: [tp-eng-91847-user-task-code.md](../test-plans/tp-eng-91847-user-task-code.md)
**Plan**: https://creatio.ghe.com/engineering/bpms-tools-research/pull/25

Platform code outside this repository is cited by type name, not by path. "Measured" means run on the probe stand
(.NET Framework, MSSQL, core 10.3.0.0, FSM on); "read" means read in the platform source.

## Context

clio already calls the platform's `ProcessUserTaskSchemaDesignerService` (`KnownRoute` 26 get, 27 create, 28 save). Facts
that decide the design:

- `body` of that service holds the whole C# file. The FIRST save of a new task drops it and still answers success; a second
  `GetSchema` + `SaveSchema` keeps it (measured).
- A save never checks the C#. One broken body blocks the configuration build for everybody (measured).
- A save is a full replacement. A parameter sent without its `parentSchemaUId` is created again and loses its direction
  (measured). The service has no direction field; items of a list are rebuilt on every save and are always `Variable` (read).
- The service marks the package as changed, and the package compile takes only marked packages. Cores 10.0 to 10.2.260 do not
  mark a user task, so the package compile builds nothing there (read; not run on such a core).
- A process on a task that was never compiled is saved without a complaint and fails only at run time (measured).

## Decisions

**D1 - clio writes the task through the platform's designer service, in two saves.** Create, save, get, save with the
body, get, compare. A mismatch is an error that says the task exists without its code. `IUserTaskSchemaWriter` /
`UserTaskSchemaWriter` (DI) owns this protocol and the parameter change; it works on the loaded JSON through
`SchemaDesignerHelper`, so nothing that clio does not know is lost. *Rejected*: a new endpoint in our package. It saves one
round trip and could store directions without FSM, but the package stays unmarked, so the designer's Publish and
`compile-creatio package-name` skip the change; it repeats designer logic, and server code that saves a task without
reading its code first erases the code (measured).

**D2 - The MCP tools never build; the CLI verbs do.** `create-user-task` and `modify-user-task-parameters` answer that the
task cannot run "until the configuration is compiled" and name `compile-creatio package-name=<package> changed-only=true`, always with the
sentence "on a core older than 10.2.261 call `compile-creatio` without `package-name` and `changed-only` instead", and on a .NET host the
restart after it. `add-user-task` and the CLI form of `modify-user-task-parameters` build once, after the directions, through
`IPackageBuilder.Build` with a new overload that takes `PackageCompilationWaitOptions`: compiler errors are printed and give a
non-zero exit code, a timeout is "unknown" and also non-zero. The MCP tools always set a new `--skip-build` option.
*Rejected*: a waiting build in the MCP tool (the desktop client drops a call after 60 s and restarts the MCP server); a build
without waiting (its result can be unknown, so errors are lost); a copy of the deadline and polling of `compile-creatio` (a
second owner); `Rebuild` in the CLI verbs (it also rebuilds all static content).

**D2a - `changed-only` is an option of the package compile, not its new default.** `compile-creatio package-name` and
`compile-package` send `RebuildPackage`, which regenerates the client content of the whole configuration before the site
reloads: 11 to 16 minutes on one site, and after a compile error and its repair one of two runs did not reload at all. With
`changed-only` they send `BuildPackage`, and the new code ran in about 3 minutes, also after a compile error. "No changes" is
a warning, because an agent may repeat a build that ended well. *Rejected*: `BuildPackage` for every package compile
(`compile-package` also repairs client content that has not changed, and that would be lost without a word).

**D3 - `get-schema` and `update-schema` gain a user-task fallback.** A fourth `SchemaDesignerKind`, `UserTask`, and one
resolver "source code, else user task". It falls back only when the first lookup answered "not found"; a lookup without an
answer is an error. If both exist the source-code schema wins and there is no second lookup. *Rejected*: new tools for
reading and changing the code (the tool index has under 100 free bytes, and agents already use this pair for C#).

**D4 - Body rules are a shape check before the first request.** `UserTaskBodyRules` (static, no I/O): the namespace is
`Terrasoft.Core.Process.Configuration`; there is a `partial class` with the final name of the task, after the prefix rule; it
overrides `InternalExecute`. `create-user-task` runs them before any write, `update-schema` before the dry-run answer and
before the save. A refusal shows the expected skeleton. They catch the script-task shape; the compiler checks the C#.
*Rejected for now*: the platform's `GetDiagnostics` (new in October 2026, so most sites lack it, and a new task would need a
hand-written copy of the generated half).

**D5 - A direction is stored only when three conditions hold.** FSM is on, a workspace is given, and that workspace holds the
folder of the package. The check runs before the first write. The step patches the metadata file and loads ONLY the package of
the task into the database; `LoadPackagesToDb` takes optional package names and other callers keep the full load. Otherwise,
and when the metadata file is missing after the save, the task is saved with `Variable`, exit code 0, and a warning names the
directions. A modify call that only sets directions which cannot be stored is refused before any write. *Rejected*: failing,
as today (the caller is left with a half-done job); loading every package, as today (it overwrites database-only changes of
other people); a package operation for directions (proven, can be added if QA asks).

**D6 - Existing directions survive because the DTO goes back complete.** `parentSchemaUId` and unknown fields are returned, so
FSM is needed only when the call itself sets a direction. *Rejected*: today's read-and-restore through workspace files.
Directions of list items are lost on every save whatever is sent; this is a platform limit.

**D7 - "No changes" is an error only for the new `Build` overload.** Build result 2 ends the call at once, waited or not.
The two task verbs fail on it, because their save must have marked the package. `Rebuild` and `Build` without options
(`compile-package`, `compile-creatio package-name`, `push-workspace`) write a warning and succeed, because there it also means
"already compiled". *Rejected*: an error for everybody (it would break those commands for unchanged packages).

**D8 - The "not required" note depends on the request.** When the request carries an element with `type` = `userTask` (an element
of `create-business-process`, an added element of `modify-business-process` or `modify-business-process-as-new-version`),
whatever task it names, the note says that the process itself needs no compile, and that a custom user task changed since its last
compile needs `compile-creatio package-name=<its package> changed-only=true`; "if you have, nothing is owed". Any other request keeps today's
note, and a server warning with the marker "until the configuration is compiled" still removes it. *Rejected*: dropping the
note (agents then compile without need); asking for a compile every time (a second compile in the normal order); deciding by
whether the task is compiled (clio cannot see it; delivery 2 brings that notice from the package). An operation that names an
existing element keeps today's note, because clio cannot see its type.

**D9 - A write is never repeated.** The user task save is sent once, like a SQL script save. A lost answer is "unknown: read
the task before you repeat", for both saves of create and for `update-schema`.

**D10 - A task whose code does not compile is not deleted.** The caller needs the code to fix it, and a delete in FSM leaves
files behind. The way out is `update-schema` and another compile.

**D11 - Parameter fixes.** `Guid` is type 0 everywhere, so the separate rule for list items goes away. `File` (type 41) is
allowed only as an item of a composite list: at the top level it breaks the configuration build (measured). `resulting`
defaults to false: Creatio accepts ONE result of an element, so with the old default (true) a process that has
a condition after a task with two outputs was refused (measured). An output needs no flag to be mapped. Several results get a warning. The MCP tool passes typed definitions; the text form stays for the CLI.
Without a workspace the package comes from `PageSchemaMetadataHelper.QueryPackageUId` and the task from
`SchemaDesignerHelper.ResolveSchemaUId`.

## Consequences

- "Saved, not compiled" becomes a normal state, so D2 and D8 ship together.
- The published fact `rebuilds-environment` becomes false for both task tools. `effect` stays `destroy` while a direction can
  load a package into the database. No test notices a wrong value today.
- `get-schema` / `update-schema` for user tasks and `create-user-task body` ship in the same clio release: the guide's gate reads
  only `body`.
- The knowledge PR merges right after the clio PR and before the clio release. The re-pin of `curated-knowledge-names.json` is a
  small clio PR after that, not part of this one.
- The golden tests compile and restart a stand, so they never run in CI. They are a manual gate before the merge.

## Points settled during the implementation

1. **Duplicate names.** A task name that several schemas of the environment have is refused as ambiguous. With a workspace, only
   user tasks of the workspace packages are compared.
2. **The class name in `update-schema`.** The body is compared with the stored name of the task, which is read before the rules run.
3. **"No changes" and `success`.** The platform sets `success` to true for build result 2 unless there are compiler errors
   (`WorkspaceExplorerService`), so result 2 with `success: false` is an error.
4. **FSM state unknown.** It counts as "a direction cannot be stored".
5. **Order of the direction step.** Measured on the .NET Framework stand with FSM on: the save writes `metadata.json` and moves
   `ModifiedOnUtc`, and the load right after it takes the task. The platform skips a file whose `ModifiedOnUtc` is already in the
   database and still answers `success: true`, so clio changes the file only when the save wrote it.
6. **Wait budget.** The CLI build waits 600 s, the default of `compile-package --wait`.
7. **The guide.** A test refuses the name of a guide that is not published. So the tool texts name `process-custom-user-task` only
   since the re-pin of `curated-knowledge-names.json` to 1.15.413, in a pull request after the guide was published.
8. **`body-file` over MCP.** `create-user-task` reads only a local file of at most 4 MiB, named by a full path, and only over
   stdio: over HTTP the path would point at the machine that runs clio. A link is refused only as the last part of the path. The
   tool reads the file once and hands the text to the command. `validate-page` uses the same code (`McpBodyFile`). The older tools
   with `body-file` are not changed here.
9. **A lost answer.** The Creatio client wraps a timeout or a dropped connection in an `AggregateException`.
   `SchemaDesignerHelper.IsTransportFailure` looks inside it; otherwise a lost save answer would look like a plain failure and the
   caller would create the task again.
10. **A direction that cannot be written to the file** is a warning, not an error: the task is saved and still has to be compiled.
    A load whose answer is lost is an error, because the file and the database may differ.
11. **A user task and a source-code schema with one name.** Creatio allows the pair, because it checks a name within one schema
    manager. With D3 every repair of the task's code would then overwrite the source-code schema, so `create-user-task` and
    `create-schema` refuse such a name before the first write, also when the environment does not answer the lookup. For a pair made outside clio
    `get-schema` and `update-schema` return `schemaKind`.
12. **Partial tasks.** With `partial: true` the platform leaves `InternalExecute` out of the body, because the method is in a
    source-code schema with the other half of the class (`ApprovalUserTask` and `ApprovalUserTaskPartial`). `update-schema`
    then refuses a body that declares the method. The flag alone does not decide: a task with its own method keeps it, and when
    the stored code has no method and there is no schema `<task>Partial`, the body is saved with a warning, because the task may
    have lost its code or the other half may have another name.
13. **`run-process` and a task class that is not loaded.** The platform can return no run id for it, although the elements before
    the task ran. The status is `error`, not `not-started`, so that a caller does not repeat the run blindly.
