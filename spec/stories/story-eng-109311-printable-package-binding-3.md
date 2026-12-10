# Story 3: Template tools and list-printables in the CLI

**Feature**: eng-109311-printable-package-binding

**Jira**: ENG-109311 clio: create the package data binding of an MS Word printable automatically (row, table parts, template file) (Story)

**Spec**: [spec-eng-109311-printable-package-binding.md](../prd/spec-eng-109311-printable-package-binding.md) - R7, R8, R14

**ADR**: [adr-eng-109311-printable-package-binding.md](../adr/adr-eng-109311-printable-package-binding.md) - D8, D9, D10

**Test plan**: [tp-eng-109311-printable-package-binding.md](../test-plans/tp-eng-109311-printable-package-binding.md)

**Status**: review

**Repo**: clio. One clio PR covers the code stories; story 7 adds the clio-knowledge PR.

**Depends on**: none

**Blocks**: [story 5](story-eng-109311-printable-package-binding-5.md), [story 6](story-eng-109311-printable-package-binding-6.md), [story 7](story-eng-109311-printable-package-binding-7.md)

---

## As a

developer or agent who builds and checks MS Word printables

## I want

to upload a .docx into a printable, download a printable's template, and generate one report for one record, all
through files. I also want to find printable ids from the CLI

## So that

I do not write my own HTTP client for binary bodies, and I can check that a delivered printable produces the same
document

---

## Acceptance Criteria

- AC1: four new `KnownRoute`s hold the base paths, and both prefixes are tested (TC-U-14). Ids are validated before they
  are appended: printable and record ids as GUIDs, the report key as `ReportCacheKey_` plus a GUID, URL-escaped.
- AC2: `upload-printable-template --printable-id --file-name` sends the designer's query shape in one request with
  `Content-Range 0-(N-1)/N` (TC-U-15):
  - an environment without forms authentication is refused;
  - the size limit is the smaller of `MaxBinaryValueBytes` and `FileImportMaxFileSize` (in MB; 0 means no limit);
  - the response is classified by `errorInfo.errorCode` in the body and HTTP 411, as in ADR D8;
  - 201, or 200 with `success`, is success.
- AC3: `download-printable-template --printable-id --file-name` (TC-U-16):
  - writes only to a new file in an existing directory;
  - checks the `PK` signature, and refuses an empty template;
  - returns the size and the SHA-256, never the content.
- AC4: `generate-printable --printable-id --record-id --file-name` (TC-U-17):
  - uses one session and never retries `GetReportFile`;
  - passes the printable's `ConvertInPDF`;
  - decides the format by signature: `PK` is .docx, `%PDF` is .pdf, anything else is an error quoting a bounded prefix.
- AC5: `list-printables` is a visible, registered CLI verb with `--entity-name`, docs, a corrected `HelpText` and XML doc.
  Its MCP tool changes only its description (TC-U-18).
- AC6: the MCP flags follow ADR D8, including `Idempotent` and `OpenWorld`:
  - upload is `Destructive=true`;
  - download and generate are `ReadOnly=false, Destructive=false`.
  The line-index budget is paid for by named swaps (TC-U-28, TC-U-29).

## Definition of Done

- [x] TC-U-14 to TC-U-18, the story's part of TC-U-28, and TC-U-29 implemented and green. The bullets without a unit test of their own are listed in the test plan (unit coverage check).
- [x] `ICreatioApplicationClient.ExecuteGetRequestBoundedAsync` is used, with no direct `HttpClient`.
- [x] Docs for the three new verbs and `list-printables`: help, `docs/commands`, `Commands.md`, `WikiAnchors.txt`.
- [x] `clio/Command/McpServer/AGENTS.md` no longer calls `list-printables` an unregistered verb.
- [x] MCP plumbing for every new or changed tool:
  - curated contract and `CanonicalToolNames` entry;
  - facts entry with host paths;
  - `[McpToolExecution]`;
  - extension-data bag with the `BuildLegacyAliasError` check;
  - passthrough classification;
  - redaction;
  - an interface and DI registration for every service (TC-U-28).
- [x] New test classes derive from `BaseCommandTests<TOptions>` or carry the `Unit` category and the `Module` property.
- [x] No new `CLIO*` warnings in the changed files.
