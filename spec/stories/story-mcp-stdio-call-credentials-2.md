# Story 2: Remove `mcp-http`

**Feature**: mcp-stdio-call-credentials
**Jira**: [ENG-112199](https://creatio.atlassian.net/browse/ENG-112199)
**ADR**: [adr-mcp-stdio-call-credentials.md](../adr/adr-mcp-stdio-call-credentials.md), decision 7
**Status**: review

---

## As a

developer of clio

## I want

one MCP host instead of two

## So that

a tool that works on a site has to be right, tested and documented once

---

## Scope

- The `mcp-http` command with its options, checks, OAuth resource server, container image, documentation and tests.
- The credentials of a call stay, with their parser, the container cache and the refusals that do not depend on HTTP.
- The HTTP e2e fixtures whose subject stays move to stdio.

Out of scope: the texts and names that say "credential passthrough".

## Acceptance Criteria

| # | Criterion | Test |
|---|---|---|
| AC1 | `clio mcp-http` is an unknown command, and no help page, command list or anchor names it. | `HelpArtifactConsistencyTests` |
| AC2 | The list of tools, their schemas and their flags over stdio are the same as before. | the contract tests of the module `McpServer`, `McpStdioTouchedToolsE2ETests` |
| AC3 | A call with its own credentials works as before. | `PassthroughSiteReachTests`, `PassthroughPastDeadlineTests`, `PassthroughPageConflictTests`, the `McpStdio*E2ETests` fixtures |
| AC4 | The start of a command does not get slower. | `clio ver` and the `initialize` of `mcp-server`, measured before and after |

## Definition of Done

- [x] The full unit suite, the passthrough fixtures and the e2e lane without an environment are green.
- [x] Docs, help, `docs/McpCapabilityMap.md`, the knowledge records and the older ADRs are updated.
- [x] No new `CLIO*` diagnostics in the changed files.
