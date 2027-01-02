# ADR: Credentials of a stdio MCP call travel in its `_meta`

**Status**: Proposed
**Jira**: [ENG-112176](https://creatio.atlassian.net/browse/ENG-112176)
**Created**: 2027-01-01
**Amends**: [adr-mcp-worker-execution-boundary.md](adr-mcp-worker-execution-boundary.md) (§5, OQ-9: what crosses the
parent/child boundary on stdio), [adr-mcp-http-credential-passthrough.md](adr-mcp-http-credential-passthrough.md)
(FR-19: explicit arguments on stdio)

## Context

A program that starts `clio mcp-server` for an agent may keep the sign-in of a site itself. Today it has to register the
site in clio first, which writes the password to `appsettings.json`, or pass the password as a tool argument, which the
agent writes and therefore sees. `mcp-http` solves this with the `X-Integration-Credentials` header, but for that the
program has to run a web server: a port, a platform key, sessions. On stdio the program already owns the only channel
to clio.

## Decision

1. **A `tools/call` may carry its credentials in `params._meta`, member `com.creatio.clio/credentials`.** The value is the
   same base64 JSON as the `X-Integration-Credentials` header: `url`, `login` and `password` or `accessToken`, and
   `isNetCore`. One format and one parser (`ICredentialHeaderParser`) for both transports.
2. **The call then works like an HTTP request with the header.** `CallCredentials.Capture`, the first call filter of the
   stdio host, puts them behind `ICredentialContextAccessor`, which every tool already asks. No tool changes.
3. **The credentials serve only their call.** They are in memory, in a `DetachedWorkCredentials` that only the
   asynchronous flow of the call finds and that is emptied with the answer. Work that goes on past a response deadline
   takes its own copy. A late read of an emptied holder fails; it does not answer "no credentials". The signed-in client
   built from them stays in the in-memory container cache for reuse, as over HTTP. Only a call with the same credentials
   finds it, and a later call removes it after five idle minutes; without a later call it stays until clio ends.
4. **A call never falls back to a registered environment.** Credentials that cannot be read end the call before anything
   runs. Credentials next to `environment-name` or `uri`/`login`/`password` are refused, as over HTTP.
5. **A worker process gets them the same way.** The relay passes `_meta` on untouched, so the worker reads the same member
   from its standard input. They are in no process argument and no environment variable.
6. **The host gate of `mcp-http` does not apply.** There is no platform key and no check which site the address names: whoever
   starts clio over stdio runs it as themselves and can register any site. For the same reason such a call may name files
   of this computer, as any other stdio call may.

A call without the member works exactly as before.

## What this changes in earlier decisions

- **Worker boundary.** That ADR says that on stdio no secret crosses to the worker, because the worker reads
  `appsettings.json` itself. That stays true for a call that names an environment. A call with its own credentials brings
  them to the worker over its standard input, which only the two processes hold. The gate that keeps `mcp-http` off the
  worker path stays: a header is still not handed down.
- **FR-19.** "On stdio, arguments behave as before" stays true for a call without credentials of its own. With them,
  explicit environment arguments are refused on both transports.

## Alternatives considered

| Alternative | Why not |
|---|---|
| Arguments of the tool | The agent writes the arguments, so it would see the password, and it would stay in the transcript. |
| Environment variables of the process | One sign-in per process; a program with several sites or users needs one clio each. |
| Once per session, in `initialize` | The same limit, and the worker processes have a handshake of their own. |
| Registration in memory, by a new tool | State between calls: a name to invent, to clean up and to keep apart between users. |
| `mcp-http` on loopback | Works today, at the cost of a port, a platform key and a second transport to support. |

## Consequences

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
- `PassthroughSiteReachTests` and `PassthroughHostFileTests`, run for both transports: every tool reaches the site of the
  call under its user, and never the registered active environment.
- `PassthroughPastDeadlineTests`, run for both transports: work that outlives its answer.
- `McpStdioCallCredentialsE2ETests`: the real process with its workers, and that the password is in no file, log or answer.
