# Check custom components of mobile pages

Status: review
Jira: ENG-110971

Implement the check described in `spec/adr/adr-mobile-custom-components.md`. One clio PR:
- `MobileModuleManifestReader`, `MobileCustomElementScanner` and `MobileCustomComponentChecker`;
- the check in `PageUpdateCommand`, with `workspace-path` and `confirm-custom-components` in the CLI and MCP;
- the custom components in `validate-page` and in the mobile list and detail of `get-component-info`;
- the refusal of arguments that `update-page`, `sync-pages` and `validate-page` cannot bind;
- contract, help, command docs and knowledge records;
- unit tests and MCP E2E.

Done when:
- the refusals and warnings of `spec/prd/spec-mobile-custom-components.md` are covered by tests;
- a refused save writes nothing, also with `validate=false`;
- the PR states the MCP, docs and ClioRing reviews.
