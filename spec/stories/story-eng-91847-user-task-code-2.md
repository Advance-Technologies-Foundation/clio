# Story 2: Parameters, directions, optional workspace and an honest build

**Feature**: eng-91847-user-task-code
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-code.md](../prd/spec-eng-91847-user-task-code.md) - R4-R9
**ADR**: [adr-eng-91847-user-task-code.md](../adr/adr-eng-91847-user-task-code.md) - D2, D5-D7, D11
**Test plan**: [tp-eng-91847-user-task-code.md](../test-plans/tp-eng-91847-user-task-code.md)
**Status**: review
**Depends on**: [story 1](story-eng-91847-user-task-code-1.md)

---

## As a

coding agent, or a developer at the CLI, who creates or changes a user task

## I want

every supported parameter type to be stored right, existing directions to survive a change, no local workspace to be needed,
and the build result to be true

## So that

a parameter change breaks nothing that already works, and a compiler error is never reported as success

---

## Scope

- `CreateUserTaskCommand`, `ModifyUserTaskParametersCommand`: requests through the writer; `--skip-build`; one build, after the
  directions; the direction check before the first write.
- `UserTaskTool`: typed parameter definitions instead of `;` text; optional `workspace-path`; no build.
- `PackageBuilder`: `Build` with `PackageCompilationWaitOptions` on `IPackageBuilder`; build result 2.
- `FileDesignModePackages`: `LoadPackagesToDb` takes optional package names.

## Acceptance Criteria

- AC1: modify returns `parentSchemaUId`, every unknown field and the existing body unchanged (CU-04).
- AC2: `File` at the top level is refused and the text names the list form; as a list item it is sent as 41 (CU-05).
- AC3: a direction is stored only with FSM on and a linked workspace that holds the package, and the load request names one
  package; otherwise exit code 0 and a warning with the names; modify without a direction makes no FSM request; modify with only
  a direction that cannot be stored is refused before any write (CU-06).
- AC4: without `workspace-path` the package UId is read from the environment; an unknown package fails before any write (CU-07).
- AC5: `Guid` and `Unique identifier` are sent as 0; the test that pins 11 is corrected (CU-09).
- AC6: `resulting` defaults to false; an explicit value wins; a task with several results gets a warning (CU-10).
- AC7: the MCP tools send no build request; the answer has the marker sentence, the compile call with the package and the sentence
  about older cores. The CLI verbs print compiler errors with file, line and text and exit non-zero; an unreported build is
  "unknown" and exits non-zero; nothing is deleted (CU-11; the published fact is in story 4).
- AC8: a CLI call with a body and a direction builds once (CU-12).
- AC9: a title with `;` and `=` from the MCP tool arrives unchanged (CU-13).
- AC10: the answer asks for a restart on .NET and does not on .NET Framework (CU-14).
- AC11: "no changes" ends the call at once: an error for the two task verbs; a warning and exit code 0 for `compile-package`,
  with and without `--wait`, and for `compile-creatio package-name`; `push-workspace` with an unchanged standalone package still
  succeeds (CU-22).

## Definition of Done

- [x] CU-04..07, CU-09..14 and CU-22 implemented and green.
- [x] `UserTaskDirectionPreservationTests` rewritten: directions survive through the returned DTO, not through workspace files.
- [x] Knowledge records corrected in the same PR: `Command/user-task-save-omits-parameter-direction.md`;
      `platform/fsm-binding-saves-reach-the-database-only.md` (it says that the two task commands load every package);
      `Package/package-rebuild-answers-only-when-it-fails.md` reviewed for the "no changes" answer.
- [x] ADR open points 1, 3, 4, 5 and 6 answered in the PR description.
- [x] `clio/Common/` or `BindingsModule.cs` changed: the full unit suite is green (`TestCategory=Unit`).
