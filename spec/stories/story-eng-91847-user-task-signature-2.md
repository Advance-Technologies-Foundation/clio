# Story 2: Bundle the package that answers

**Feature**: eng-91847-user-task-signature
**Jira**: ENG-91847 User task element (generic + custom): usability + end-to-end scenario
**Spec**: [spec-eng-91847-user-task-signature.md](../prd/spec-eng-91847-user-task-signature.md)
**ADR**: [adr-eng-91847-user-task-signature.md](../adr/adr-eng-91847-user-task-signature.md)
**Test plan**: [tp-eng-91847-user-task-signature.md](../test-plans/tp-eng-91847-user-task-signature.md)
**Status**: done

---

## As a

clio user

## I want

`install-process-builder` to bring the package version that the search and the signature need

## So that

the refusal of an old package can be fixed with one command

---

## Scope

- The archive `clio/CrtProcessBuilder/CrtProcessBuilder.gz` and the pins in `BundledProcessBuilderPackageTests`.

## Acceptance Criteria

- AC1: the bundled version is not lower than any version clio asks for.
- AC2: the pins of the archive (hash, stamps, commit, operation count, authorization gates) match it.

## Definition of Done

- [x] The archive is cut from the committed head of the package pull request, with a version no branch of either repository uses.
- [x] The archive answers with the member names that clio reads (1.6.6.304, the lookup floor).
- [x] No second cut was needed after the package pull request was merged: every file of the archive equals the merged `main`, except the
  version and the stamp in `descriptor.json`. Before any later cut the compile marker of the package is restamped in a commit of its own, see [every-process-builder-cut-restamps-the-compile-marker.md](../../docs/knowledge/Package/every-process-builder-cut-restamps-the-compile-marker.md).
- [x] The package is installed on a .NET Framework environment and answers both operations (1.6.6.300).
- [x] The package is installed on a .NET environment and answers both operations.
