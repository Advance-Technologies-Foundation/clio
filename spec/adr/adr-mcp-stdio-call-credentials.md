# ADR: Credentials of an MCP call travel in its `_meta` over stdio, and `mcp-http` is removed

**Status**: Proposed
**Jira**: [ENG-112176](https://creatio.atlassian.net/browse/ENG-112176) (decisions 1 to 6), [ENG-112199](https://creatio.atlassian.net/browse/ENG-112199) (decision 7)
**Created**: 2027-01-01, decision 7 added 2027-01-02
**Amends**: [adr-mcp-worker-execution-boundary.md](adr-mcp-worker-execution-boundary.md) (§5, OQ-9: what crosses the
parent/child boundary on stdio), [adr-mcp-passthrough-tool-parity.md](adr-mcp-passthrough-tool-parity.md)
**Supersedes**: [adr-mcp-http-credential-passthrough.md](adr-mcp-http-credential-passthrough.md),
[adr-mcp-http-passthrough-runtime-routing.md](adr-mcp-http-passthrough-runtime-routing.md),
[adr-mcp-http-standard-authorization.md](adr-mcp-http-standard-authorization.md)

## Context

A program that starts `clio mcp-server` for an agent may keep the sign-in of a site itself. Today it has to register the
site in clio first, which writes the password to `appsettings.json`, or pass the password as a tool argument, which the
agent writes and therefore sees. `mcp-http` solved this with the `X-Integration-Credentials` header, but for that the
program had to run a web server: a port, a platform key, sessions. On stdio the program already owns the only channel
to clio.

`mcp-http` was a second host of the same tools. It had its own checks of the caller, of the address and of the headers,
its own OAuth resource server, sessions, container image and tests, and every tool that works on a site had to be right
on both. Once a stdio call can bring its credentials, a program on the same computer needs none of this.

## Decision

1. **A `tools/call` may carry its credentials in `params._meta`, member `com.creatio.clio/credentials`.** The value is the
   base64 JSON that the `X-Integration-Credentials` header of `mcp-http` had: `url`, `login` and `password` or
   `accessToken`, and `isNetCore`. `ICredentialPayloadParser` reads it.
2. **The tools do not know how the credentials arrived.** `CallCredentials.Capture`, the first call filter of the host,
   puts them behind `ICredentialContextAccessor`, which every tool asks.
3. **The credentials serve only their call.** They are in memory, in a `DetachedWorkCredentials` that only the
   asynchronous flow of the call finds and that is emptied with the answer. Work that goes on past a response deadline
   takes its own copy. A late read of an emptied holder fails; it does not answer "no credentials". The signed-in client
   built from them stays in the in-memory container cache for reuse. Only a call with the same credentials
   finds it, and a later call removes it after five idle minutes; without a later call it stays until clio ends.
4. **A call never falls back to a registered environment.** Credentials that cannot be read end the call before anything
   runs. Credentials next to `environment-name` or `uri`/`login`/`password` are refused.
5. **A worker process gets them the same way.** The relay passes `_meta` on untouched, so the worker reads the same member
   from its standard input. They are in no process argument and no environment variable.
6. **clio trusts the program that started it.** There is no platform key and no check which site the address names: whoever starts clio
   over stdio runs it as themselves and can register any site. For the same reason such a call may name files of this
   computer, as any other stdio call may.
7. **`mcp-http` is removed**, with its options, its OAuth resource server and its container image. `mcp-server` is the only
   MCP host. What the tools need to work with the credentials of a call stays.

A call without the member works exactly as before.

## What this changes in earlier decisions

- **Worker boundary.** That ADR says that on stdio no secret crosses to the worker, because the worker reads
  `appsettings.json` itself. That stays true for a call that names an environment. A call with its own credentials brings
  them to the worker over its standard input, which only the two processes hold. The gate that kept `mcp-http` off the
  worker path now only keeps off a process that has not declared itself an MCP host.
- **FR-19** of the passthrough ADR. "On stdio, arguments behave as before" stays true for a call without credentials of
  its own. With them, explicit environment arguments are refused.

## Alternatives considered

| Alternative | Why not |
|---|---|
| Arguments of the tool | The agent writes the arguments, so it would see the password, and it would stay in the transcript. |
| Environment variables of the process | One sign-in per process; a program with several sites or users needs one clio each. |
| Once per session, in `initialize` | The same limit, and the worker processes have a handshake of their own. |
| Registration in memory, by a new tool | State between calls: a name to invent, to clean up and to keep apart between users. |
| `mcp-http` on loopback | It worked, at the cost of a port, a platform key and a second transport to support. |
| Keep `mcp-http` only for loopback, without OAuth and the container image | It still is a second host: every tool has to be right on both, for a caller that can use stdio. |
| Keep it as deprecated for some releases | Its checks protect passwords and have to be maintained while it is there. |

## Consequences

- **`clio mcp-http` is gone, which breaks a program that starts it.** The program starts `clio mcp-server` instead and
  sends the same base64 JSON in `_meta`. The platform key, the allowlist and the sessions have no counterpart.
  Neither has the demand for `https`: clio accepts an `http://` address and does not validate the TLS certificate of the
  site, so the program has to choose the address with care.
- **clio has no network endpoint for agents.** A service for several people would have to start clio over stdio itself, and
  to check by itself who calls, which address the credentials name, and which calls it passes on (decision 6).
- The package still references the shared framework `Microsoft.AspNetCore.App`, only because it shortens the start of
  every command. The reason stands in `clio.csproj`.
- The program must send the member with every call.
- The signed-in client, a running compile or restart, the result of a `sync-schemas` batch and the culture of the user are
  kept between calls per credentials. A renewed access token therefore counts as another sign-in. What clio learns about
  the site itself, such as the key types of its OData entities, is kept per site, as for registered environments.
- Tools that open the site in a browser, and the message `update-page` sends to an open designer, sign in with login and
  password and keep the cookies of that session in an owner-only file in the `sessions` folder of clio's home. They do so
  for a registered environment too. The password is not in the file.
- **The password is kept from the agent, a session is not.** An agent runs as the same person as clio and can read that
  file, and `get-browser-session` exists to give it the path. The session works without clio until the site ends it. The
  tool stays available, because browser checks need it, and a program can ask its user before it passes such a call on.
- The member holds a secret, so a program that logs its MCP traffic has to leave it out. clio does not log it.
- Tools that need a Creatio installation on this computer keep refusing such a call, because only a registered
  environment describes the installation.
- `tools/list` and every input schema stay as they are.

## Checks

- `CallCredentialsTests`: taking, refusing and dropping the credentials, and calls at the same time.
- `PassthroughSiteReachTests`: every tool reaches the site of the call under its user, and never the registered active
  environment.
- `PassthroughPastDeadlineTests`: work that outlives its answer.
- `McpStdioCallCredentialsE2ETests`: the real process with its workers, and that the password is in no file, log or answer.
- `McpStdioSiteReachE2ETests`, `McpStdioPastDeadlineCredentialsE2ETests`, `McpStdioInterruptedSchemaSyncE2ETests` and
  `McpStdioPageConflictE2ETests`: the e2e checks `mcp-http` had for these credentials, over stdio.
