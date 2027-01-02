# Story 1: Accept the site sign-in with each MCP call over stdio

**Feature**: mcp-stdio-call-credentials
**Jira**: [ENG-112176](https://creatio.atlassian.net/browse/ENG-112176)
**ADR**: [adr-mcp-stdio-call-credentials.md](../adr/adr-mcp-stdio-call-credentials.md)
**Status**: review

---

## As a

program that starts `clio mcp-server` for an agent

## I want

to send the sign-in of a Creatio site with each call

## So that

the password is neither in clio's settings nor in the arguments the agent writes

---

## Scope

- `CallCredentials`, the first call filter of the stdio host, and `CallCredentialContextAccessor`.
- Explicit environment arguments next to the credentials are refused on both transports.
- Texts, documentation and tests that knew these credentials only from an HTTP header.

Out of scope: removing `mcp-http` ([story 2](story-mcp-stdio-call-credentials-2.md)).

## Acceptance Criteria

| # | Criterion | Test |
|---|---|---|
| AC1 | With no environment in the settings a call with its own sign-in works with the site it names. | `McpStdioCallCredentialsE2ETests.Call_ShouldReachTheSiteOfItsCredentials`, `PassthroughSiteReachTests` |
| AC2 | Calls that run at the same time for different sites and users do not mix. | `McpStdioCallCredentialsE2ETests.Calls_ShouldNotMix` |
| AC3 | The password is in no settings or other file, log, answer, process argument or environment variable. | `Call_ShouldReachTheSiteOfItsCredentials`, `McpWorkerCallDispatcherTests.DispatchAsync_ShouldKeepCallCredentialsOutOfTheProcessStart` |
| AC4 | A sign-in that cannot be read, or one next to an environment name, is refused and never goes to a registered environment. | `CallCredentialsTests.Capture_ShouldRefuseTheCall_WhenTheCredentialsCannotBeRead`, `TransportArgPolicyTests` |
| AC5 | A call without the member works as before. | `McpStdioCallCredentialsE2ETests`, the existing unit tests |

## Definition of Done

- [x] The tests above and the unit tests of the module `McpServer` are green.
- [x] `mcp-server` docs and help, `docs/McpCapabilityMap.md` and the knowledge records are updated.
- [x] New public types have XML documentation; no new `CLIO*` diagnostics in the changed files.
