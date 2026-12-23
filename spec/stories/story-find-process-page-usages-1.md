# Find the processes and cases that open a page

Status: review
Jira: ENG-94586

Implement the CLI verb and long-tail MCP tool described in `spec/adr/adr-find-process-page-usages.md`. One clio PR:
- `ProcessMetadataScan`: manager name, start offset, stop condition, `TryFindNodes`;
- `ProcessPageStepReader` (the steps in one document) and `ProcessPageUsageFinder` (the search);
- `FindProcessPageUsagesCommand`, `FindProcessPageUsagesTool`, the docs and the capability map;
- `typeColumnUId` in `list-entity-client-schemas`;
- unit tests and MCP E2E.

Done when:
- the acceptance list of `spec/prd/spec-find-process-page-usages.md` is covered by tests;
- the read-only stand check finds the prepared steps with their page type and active flag, and the full scan time is
  recorded;
- the PR states the MCP, docs and ClioRing reviews.

Open: the scan time on a large customer database.
