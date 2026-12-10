# Story 6: Printable delivery e2e and the manual cases on two stands

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R15

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D12

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: review

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: [story 1](story-eng-109311-printable-package-binding-1.md), [story 2](story-eng-109311-printable-package-binding-2.md), [story 3](story-eng-109311-printable-package-binding-3.md), [story 5](story-eng-109311-printable-package-binding-5.md)

**Blocks**: [story 7](story-eng-109311-printable-package-binding-7.md)

---

## As a

maintainer of clio's MCP surface

## I want

every new and changed tool proven end to end on .NET Framework and .NET 10

## So that

the guidance states only what was observed on both runtimes

---

## Acceptance Criteria

- AC1: TC-I-01 to TC-I-10 are implemented in the named fixtures. Each fixture references the `ToolName` of every tool it
  covers. The cases run with the destructive opt-in, in sequence, with the prefix sweep of the test plan at start
  and cleanup in `finally`.
- AC2: the cases are green on the .NET Framework stand and on the .NET 10 stand. The two-stand run is manual and
  recorded. The stand prerequisites (WordReporting, CrtNUI) are stated.
- AC3: TC-01 to TC-03 run on both platforms and are recorded in the test plan, then copied to Jira. Documents are
  compared by the normalized `word/document.xml`.
- AC4: the stands are cleaned.

## Definition of Done

- [x] TC-I-01 to TC-I-10 green on both stands.
- [x] TC-01 to TC-03 recorded. TC-01 and TC-02 passed in both directions. TC-03 passed across the two platforms,
  .NET 10 -> .NET Framework, with a second .NET 10 stand as source; the .NET Framework -> .NET 10 direction is not run,
  because removing an archive-installed package there needs cliogate (see the test plan).
- [x] The .docx fixture committed under `clio.mcp.e2e/Assets/`, with a README entry (provenance and SHA-256) and a csproj
  item.
