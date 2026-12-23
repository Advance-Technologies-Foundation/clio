# Process page usages validation

- Unit, scan (`ProcessMetadataScanTests`): the default scan is unchanged; another manager, an offset, a stop; no match
  against unreadable metadata.
- Unit, document (`ProcessPageStepReaderTests`): each element type with its page, object and record type; the task UId
  under either key; process, event sub-process and case stage; formula, unset and zero values; a UId that is only text;
  result branches in every shape of the selection and in a formula; empty, cut, broken and duplicate-key metadata.
- Unit, search (`ProcessPageUsageFinderTests`):
  - versions, package, writable, page type, every layer of a name, OR of the filters, element types, fixed pages;
  - a version missing from the version list; unreadable and missing schemas; the wording of the summary;
  - the time limit and the size limit, each continued to the end without a repeat or a gap;
  - a deadline on every request; a page that fails after others were read; a site too slow for the first page;
  - schemas added and deleted between two calls and during a scan;
  - every refusal, before any metadata is read; a refused read after the scan.
- Unit, CLI and MCP (`FindProcessPageUsagesCommandTests`, `FindProcessPageUsagesToolTests`): options, exit codes, the
  45 second and size limits, an unknown argument, redaction, field names.
- Unit, `typeColumnUId` (`ListEntityClientSchemasCommandTests`): set for a typed object, null otherwise.
- MCP E2E (`FindProcessPageUsagesToolE2ETests`): discovery, binding and refusals without an environment; on a sandbox, a
  search followed to the end and an unknown page.
- Stand, read only: the prepared steps, the active flags, the full scan time, a stopped and continued scan.
