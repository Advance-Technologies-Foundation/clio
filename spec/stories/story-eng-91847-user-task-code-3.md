# Story 3: Read and change the code of an existing user task

**Feature**: eng-91847-user-task-code
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-code.md](../prd/spec-eng-91847-user-task-code.md) - R3, R10, R12
**ADR**: [adr-eng-91847-user-task-code.md](../adr/adr-eng-91847-user-task-code.md) - D3, D4, D9, D10
**Test plan**: [tp-eng-91847-user-task-code.md](../test-plans/tp-eng-91847-user-task-code.md)
**Status**: done
**Depends on**: [story 1](story-eng-91847-user-task-code-1.md)

---

## As a

coding agent that got a compiler error, or has to change what a task does

## I want

`get-schema` and `update-schema` to work on a user task by its name

## So that

I repair the code without touching files and without deleting the task

---

## Scope

- One resolver "source code, else user task" in `SchemaDesignerHelper`, used by `SourceCodeSchemaGet.cs` and
  `SourceCodeSchemaUpdate.cs`. No new tool and no new argument.
- The body rules in `update-schema` for a user task; its answer names the compile call.
- Texts of `GetSchemaTool`, `SchemaUpdateTool` and the two verbs: a source-code schema or a custom user task; the code of a user
  task needs a compile and the user's consent.

## Acceptance Criteria

- AC1: `get-schema` returns the body of a user task, and both tool texts name user tasks (CU-15).
- AC2: `update-schema` changes only `body`; every other field of the loaded JSON goes back equal (CU-16).
- AC3: when both kinds have the name, source code wins with ONE lookup request; a first lookup without an answer is an error, not a
  fall-through (CU-17).
- AC4: the answer for a user task names `compile-creatio package-name=<package>` and has the sentence about older cores; the answer
  for a source-code schema gains only `schemaKind` (CU-18).
- AC5: a body without the class is refused with no save, and dry-run gives the same error; a lost answer is "unknown, read the
  task before you repeat" and no second save is sent (CU-23, update part).

## Definition of Done

- [x] CU-15..18 and the update part of CU-23 implemented and green.
- [x] ADR open point 2 answered: the class name is compared with the stored name of the task.
- [x] The existing tests of `get-schema` and `update-schema` for source-code schemas are green without changes to their expectations.
- [x] Ships in the same clio release as story 1: both came to `master` in one pull request.
