# Story 1: Create a user task with its C# code

**Feature**: eng-91847-user-task-code
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-code.md](../prd/spec-eng-91847-user-task-code.md) - R1-R3, R12
**ADR**: [adr-eng-91847-user-task-code.md](../adr/adr-eng-91847-user-task-code.md) - D1, D4, D9
**Test plan**: [tp-eng-91847-user-task-code.md](../test-plans/tp-eng-91847-user-task-code.md)
**Status**: review

---

## As a

coding agent, or a developer at the CLI

## I want

to pass the C# of a new user task to `create-user-task` / `add-user-task`, inline or from a file

## So that

the task does its work without anybody editing files by hand

---

## Scope

- `SchemaDesignerHelper`: `SchemaDesignerKind.UserTask` with routes 26, 27 and 28; a save that is sent once; an optional
  request timeout on create, load and save, filled from `--timeout`; failure texts that name the right service.
- `IUserTaskSchemaWriter` / `UserTaskSchemaWriter`, registered in `BindingsModule.cs`; `CreateUserTaskCommand` sends no HTTP
  requests of its own for the schema.
- `UserTaskBodyRules`; options `--body`, `--body-file`; arguments `body`, `body-file`; unknown arguments are refused.

The build inside the commands changes in [story 2](story-eng-91847-user-task-code-2.md). All stories ship in one clio PR.

## Acceptance Criteria

- AC1: with a body the requests are create, save, get, save with the body, get, in this order; another body in the read-back is
  an error that says the task exists without its code (CU-01).
- AC2: a body that breaks a body rule is refused with the expected skeleton and no request is sent; the class name is checked
  after the schema prefix is applied (CU-02).
- AC3: without a body the requests are as today and the answer says that the task does nothing yet (CU-03).
- AC4: a lost answer to either save is "unknown, read the task before you repeat", and no second save is sent (CU-23, create part).
- AC5: the contract, the short form and the prompt name `body`; its text asks for the user's consent; the budgets hold with no
  ceiling raise (CU-08; the docs part is in story 4). The guide name comes with the re-pin of `curated-knowledge-names.json`
  (ADR, settled point 7).

## Definition of Done

- [x] CU-01, CU-02, CU-03, the create part of CU-23 and the contract part of CU-08 implemented and green.
- [x] `ICSharpSchemaSaveLint` reviewed for a user task body: its rules do not assume a source-code schema.
- [x] New public types have XML documentation; no new `CLIO*` diagnostics.
- [x] A record in `docs/knowledge/platform/`: the first save drops the body, and a server-side save erases the code unless it
      was read first.
- [x] Targeted tests green: `TestCategory=Unit&(Module=Command|Module=McpServer)`.
