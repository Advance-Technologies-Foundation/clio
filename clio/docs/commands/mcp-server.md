# mcp-server

## Command Type

    AI integration commands

## Name

mcp-server, mcp - start MCP server in stdio mode

## Description

Starts a Model Context Protocol (MCP) server that communicates over
standard input/output using JSON-RPC 2.0. This server exposes clio
tools to AI agents and code assistants (Copilot, Claude, Cursor, etc.)
that support the MCP protocol.

The server runs until the stdin stream is closed or the process is
terminated.

Worker processes inherit `DOTNET_ROOT` (including architecture-specific variants) and
`DOTNET_ROLL_FORWARD` from the server process. Configure these in your MCP client's
server environment when using a non-default .NET installation or an explicit runtime
roll-forward policy. Clio preserves that policy; it does not enable major-version
roll-forward automatically.

Available MCP tool categories:
- application     Create, list, and inspect Creatio applications
- entity          Create and update entity schemas (DB-first)
- sync-schemas     Batch entity operations in a single call
- page            Get and update Freedom UI page schemas
- get-component-info  Inspect curated Freedom UI component contracts
- sync-pages       Batch page operations in a single call
- data-binding    Manage data bindings and seed data
- telemetry       Record local product telemetry for app-creation workflows:
  - get-telemetry-consent  Read the locally stored telemetry consent (granted/denied/unknown); never writes
  - send-telemetry         Store one workflow telemetry event as a local OpenTelemetry-shaped event once consent is granted
  - withdraw-telemetry-consent  Withdraw consent: set the stored decision to denied and delete not-yet-uploaded local events; stops all collection and upload

A production OTLP/HTTP collector endpoint ships as the built-in default, so once consent is
granted, stored events are uploaded in the background (on server start and after each stored
event) as OTLP/HTTP JSON and removed locally on success. Override the endpoint with the settings
file "telemetry.endpoint" or the CLIO_TELEMETRY_ENDPOINT / CLIO_TELEMETRY_INGEST_KEY environment
variables (the endpoint must be https, or http only for a loopback host). Disable uploading
entirely — regardless of consent — with CLIO_TELEMETRY_ENABLED=false or "telemetry.enabled": false
in the settings file; the local spool is then only pruned (age and size caps). Nothing is ever
uploaded unless consent is granted.

Local telemetry is stored under &lt;clio-home&gt;/telemetry (relocate with CLIO_TELEMETRY_HOME;
honors CLIO_HOME). Each event carries only product workflow metadata: session_id,
event_name, timestamps, coding_agent, clio_version, platform, an anonymous installation_id,
skill/plugin versions, the workflow, variant and model labels, the LLM token counts an agent
reports, and the number and size of the guidance articles and tool contracts clio served in
the session with the version of clio's own guidance library. It never carries prompts,
secrets, access tokens, customer data, or generated content. Spooled events are pruned after
at most 30 days locally; the collected metrics are retained up to 1 year server-side.

Guidance is discovered from active trusted knowledge libraries rather than a list compiled into Clio.
Call `get-guidance` with `name=list` to receive a compact `name: purpose` catalog, or use MCP `resources/list` to
receive canonical resource URIs together with publisher-owned titles and descriptions. Read a
canonical `docs://knowledge/<library-id>/<item-id>` URI through `resources/read`; publisher-declared
legacy `docs://mcp/guides/...` aliases remain readable during migration.

External knowledge delivery is configured visibly under `knowledge` in Clio's `appsettings.json`.
The section contains `root-path`, a `sources` map, and optional `topic-pins`. Each trusted source
declares a stable `library-id`, `type` (`github-release`, `git`, or `nuget`), credential-free
`location`, `enabled` kill switch, numeric `priority`, and `participation` (`isolated`,
`supplement`, or `authoritative`). GitHub-release sources also declare `repository-owner`,
`repository-name` and an exact `asset-name`, and may optionally declare `trusted-key-id` plus an
absolute local `trusted-public-key-path`. NuGet sources declare `package-id` and require both
signing-trust fields. Git sources use none of those fields; they may follow a branch/tag/commit
and Clio reads content directly from the repository checkout. When no Git reference is supplied, Clio discovers and persists the remote
default branch only after a successful install/update, then records the exact complete resolved
commit for every installed generation. Information and update-availability checks never mutate
source configuration.

The server bootstraps one built-in source before serving requests: `creatio-curated`
(`com.creatio.clio`) installs the latest stable release of
`Advance-Technologies-Foundation/clio-knowledge` — asset `clio-knowledge-bundle.zip`, discovered
through `https://api.github.com/` — as an authoritative source with priority `100`. **No Git CLI is
used and no branch is read.** An already-published local generation is activated without any remote
call, so a warm MCP start performs no network request at all. A missing generation gets a
five-second startup installation budget before the MCP protocol handshake completes, so mandatory
first-request guidance is available whenever that bounded bootstrap succeeds. Because a warm start
never contacts the publisher, one whose cached activation marker has an installation or last clean
successful publisher check older than **3 days** logs a warning naming that marker's `libraryVersion`
and the `update-knowledge --source creatio-curated` call that checks for a newer release. Startup still
proceeds, so an operator with no network keeps working. A clean successful check renews freshness even
when the published generation has not changed; a rejected publisher candidate does not.

A host that embeds clio can pin the built-in source to a published bundle it serves itself: set
`CLIO_KNOWLEDGE_CURATED_API_BASE_URL` to a loopback `http` or `https` base URL such as
`http://127.0.0.1:<port>/` (a path prefix is kept; user info, a query or a fragment are not accepted;
`https` needs a certificate .NET trusts). Any other value is ignored without a warning and clio uses
`https://api.github.com/`, so the host should check the activated `libraryVersion` itself.

- **Requests.** clio sends `GET repos/Advance-Technologies-Foundation/clio-knowledge/releases/latest`
  (or `releases/tags/<tag>` to repair an installed revision) under that base URL, with
  `Accept: application/vnd.github+json` and `X-GitHub-Api-Version: 2022-11-28`. It then downloads the
  asset with `Accept: application/octet-stream`, only from a loopback URL with the same scheme and
  port, and follows a redirect only if it stays on them.
- **Answers.** The release request is answered with `200` and at most 1 MiB of JSON, never a redirect.
  The JSON has a `MAJOR.MINOR.PATCH` `tag_name`, `draft` and `prerelease` false, `immutable` true
  (without it the update still succeeds, with an advisory that the assets could be replaced), and
  exactly one asset named `clio-knowledge-bundle.zip` with `state` `uploaded`, a `content_type` of
  `application/zip`, `application/x-zip-compressed` or `application/octet-stream`, its `size` (at most
  40 MiB, equal to the download's `Content-Length`), a `digest` of `sha256:` and 64 lower-case hex
  characters, and its download `url`. `CuratedKnowledgeLocationOverrideContractTests` serves this
  minimal release. Discovery (`releases/latest`) does not download a release whose tag is already
  active, so answering `200` every time is enough. An `ETag` is optional: clio keeps a quoted one only
  within one update and sends it as `If-None-Match` only when that update asks for the latest release
  again, where a `304` ends the update.
- **Trust.** The bundle is verified exactly as one from GitHub: the compiled-in signing key, its
  digests and its compatibility ranges.
- **Clio home.** Every `mcp-server` start saves the base URL as the source's location in
  the clio home's `appsettings.json`, and later checks, including the refresh a guidance read starts,
  use the saved location, so keep the server running while the host runs. An `mcp-server`
  started on the same home without the variable points the source back at GitHub, and a
  curated Git override saved in the home takes precedence over the variable. The cache is kept in that
  home too, and its bundle sequence only moves forward: a home that already accepted a newer bundle
  keeps serving it and refuses an older pin at every update check, downloading the asset again each
  time. It warns once per process, and after three days without a completed check it reports the
  source as stale.
  Run clio with the host's own `CLIO_HOME`.

This variable, the values it accepts and these requests are a supported contract.

Startup stays offline, but the cache does not stay frozen: a **guidance read** is what refreshes it.
When the cached generation is due for verification, a `get-guidance` lookup answers immediately from
the active generation and starts the publisher check beside the answer — the same
stale-while-revalidate shape the component registry behind `get-component-info` uses, so no request
ever waits on the network and a host nobody asks for guidance contacts nobody. Whether a refresh may
run at all is the operator's `autoupdate.knowledge` policy (enabled by default, every 60 minutes):
`"knowledge": { "enabled": false }` stops it, `frequency-minutes` sets the cadence, and the persisted
`next-run` is shared with the CLI path so concurrent clio processes cost one update between them. This
closes the gap the MCP verbs had — they are excluded from the CLI startup update check, so an
installation used only through MCP never refreshed at all (ENG-99899).

The refresh is cheap in the ordinary case: the release transport compares the published tag against
the active revision and stops there — one metadata request, no download, no signature
check, no generation switch. The bundle is fetched only when the publisher really moved, and the new
generation activates on the next guidance lookup without a restart.

Every `get-guidance` article additionally carries the served `libraryVersion`, so an agent session can
record or compare the active generation without shelling out to `info-knowledge --json`. An entry left by an
earlier Clio under a different alias, or under the former Git transport, is migrated in place and
keeps an operator's `enabled: false` kill switch. The source cannot be removed;
set `enabled: false` or run `disable-knowledge-source --alias creatio-curated` to opt out. That
disabled state survives future Clio updates and MCP starts. A failed or timed-out first install is
logged as a warning and does not prevent MCP from starting; retry with
`install-knowledge --source creatio-curated` when connectivity returns.

Every configured knowledge source may use the Git transport. For development, an explicit
`creatio-curated` Git source is preserved instead of being reset to the release transport when it uses library ID `com.creatio.clio`, location
`https://github.com/Advance-Technologies-Foundation/clio-knowledge.git`, priority `100`, and
`authoritative` participation. Set its optional `branch`, `tag`, or `commit` to consume unpublished
knowledge directly from that checkout. The configured Git source is synchronized during startup so a
branch change takes effect; omitting this override retains the signed GitHub-release default.

Signing trust is scoped per source so independent publishers can use different keys. The configured
path references public ECDSA P-256 SubjectPublicKeyInfo PEM material; it is not a secret and must
never reference or contain a private signing key. The key authorized to sign the built-in
`com.creatio.clio` library is pinned inside Clio instead and is consulted before any configured
material, so a settings entry naming that library cannot substitute its own signing key.

GitHub-release and NuGet sources require signed version 1 bundles. Git sources instead trust the
configured public repository URL, resolve an exact commit, and validate the catalog contract
directly from the checkout; they do not use bundle-signing keys, and they do require a Git CLI on
the machine. The proof of concept supports credential-free public HTTPS sources only; authenticated
private sources are not supported. Declared
`legacyUris` remain exact aliases for the item that declares them. No implicit version 0
compatibility source is registered; prototype caches must be reinstalled from configured version 1
sources.

The service-index URL must respond directly; redirects are not followed. Its advertised
`PackageBaseAddress/3.0.0` resource must use the same scheme, host, and port as the configured
service-index URL.

Each transport supplies content and immutable provenance. GitHub-release candidates are verified by
release tag, the SHA-256 digest GitHub publishes for the selected asset, bundle signature,
compatibility, identity, monotonic sequence, catalog completeness, paths, and sizes; the tag must
equal the signed bundle's library version, and asset downloads follow redirects only to documented
GitHub hosts over HTTPS. NuGet candidates are verified by package
version, bundle signature, compatibility, identity, monotonic sequence, catalog completeness,
paths, sizes, and digests. Git checkouts are bound to the configured repository and exact resolved
commit, then validated for compatibility, identity, catalog completeness, paths, and sizes before
activation under `knowledge.root-path`. The former top-level
`knowledge-root-path` is migrated once. When no root exists, Clio persists
`<clio-home>/knowledge`. Installed archives and extracted content remain available to users and
coding agents on disk.

Normal guidance lookup, resource reads, and reference-example discovery use only local installed
content and never contact a transport. Explicit lifecycle operations (`install-knowledge` and
`update-knowledge`) and `info-knowledge` with `--check-updates` / `checkUpdates: true` may contact the
configured Git or NuGet transport. These management commands are also non-resident MCP tools
discoverable with `get-tool-contract` and invoked through `clio-run`. An already-running MCP process
compares source activation/configuration on every lookup,
so an update, enable, or disable becomes visible without restarting MCP. A rejected update leaves
the last-known-good generation active for that source.
`info-knowledge` is local-only unless CLI `--check-updates` or MCP `checkUpdates: true` is supplied.
Clio contains the delivery and resolution mechanics only; article text, stable item/topic identities,
titles, descriptions, and legacy URI declarations belong to the knowledge libraries.
Deleting or invalidating the disk cache stops in-memory external serving on the next lookup. With
no verified active bundle, external guide lookups return typed `guidance-unavailable`. An MCP server that serves nothing yet from a Git
source waits for it while another clio process reads or synchronizes that source: up to 10 seconds in all, not per
request. Bundle sources, such as the default one, are read without this wait. Guidance that
is unavailable from active knowledge libraries has no embedded article fallback. CLI help and other
mechanical resources remain available from Clio itself.
Reading a URI no active library resolves is refused with the protocol's resource-not-found code and a
`guidance-not-found` message, the same classification `get-guidance` reports for an unknown name. A
topic whose `requiredFeatures` are not all enabled is refused identically to an identifier nobody
publishes, so a read cannot be used to discover that gated content exists.

### Credentials of a call

A program that starts `clio mcp-server` can send the sign-in of a site with each `tools/call` instead of
registering the site. It adds one member to the `_meta` of the request:

```jsonc
{
  "method": "tools/call",
  "params": {
    "name": "list-pages",
    "arguments": { "args": {} },
    "_meta": { "com.creatio.clio/credentials": "<base64 JSON>" }
  }
}
```

The value is a base64 string of a JSON object:

```jsonc
// login and password; a site on .NET Framework
{ "url": "https://site.example.com", "login": "<login>", "password": "<password>", "isNetCore": false }

// access token; a site on .NET
{ "url": "https://site.example.com", "accessToken": "<access-token>", "isNetCore": true }
```

- `url` is the address of the site, with `http` or `https` and without a user name or a password in it.
- `isNetCore` is a JSON boolean and has no default, because clio does not ask the site. `false` is for a site on .NET
  Framework, whose services are under `/0/`.
- An access token has to be a bearer token. It comes first when the value has a login and a password as well. A session
  cookie is not accepted.

Rules for such a call:

- The call works with the site in `url`, signed in with these credentials. They serve this call only, so send the member
  every time. Calls for different sites and users can run at the same time.
- clio keeps the password or the token in memory only, not in `appsettings.json`, its log or an answer. A worker process
  gets them over its standard input, not as an argument or an environment variable. The agent does not see them either,
  because it writes only the `arguments`. The signed-in client stays in memory after the answer, and only a call with the
  same credentials uses it again. A later call removes it when it was idle for five minutes, or as the least recently
  used one when there are more than 50.
- Work that goes on after an "in progress" answer stays signed in with the credentials of its call until it ends. A call
  that is cancelled before its answer takes them away from its work.
- Tools that open the site in a browser (`get-browser-session`, `page-smoke`) and the message `update-page` sends to an
  open designer keep the cookies of their session, without the password, in an owner-only file in the `sessions` folder
  of clio's home, as they do for a registered environment. Whoever has that file can use the site as this user until the
  session ends, also without clio. `get-browser-session` gives the agent its path, and an agent that runs as the same
  person as clio can read the file after the other two as well.
- Leave out `environment-name` and `uri`/`login`/`password`, also where the input schema lists `environment-name` as
  required: the schema is one for all callers. A call that has them as well is refused.
- Ask `compile-status` and `restart-status`, and send a `sync-schemas` batch again, with the same credentials that
  started the work. A renewed access token counts as another sign-in: the operation is then not found, and the batch
  runs a second time.
- A value that cannot be read ends the call with an error that names the member. Such a call never goes to a
  registered environment.
- A few tools work on a Creatio installation on this computer, such as the `link-from-repository-*` tools. They need a
  registered environment and refuse such a call. The full list is in the
  [capability map](../../../docs/McpCapabilityMap.md#4-credentials-of-a-call).
- `get-page` keeps one copy of a page per output directory, and marks it with a digest of the site's address and the user.
  Programs that work on the same page for several users or chats give each of them an `output-directory` of its own.
- clio trusts the program that started it: it checks neither who calls nor which address the credentials name. An
  `http://` address is accepted, and the TLS certificate of the site is not validated.

A call without the member works with registered environments as before.

## Synopsis

```bash
clio mcp-server
clio mcp
```

## Examples

```bash
clio mcp-server
Start MCP server and wait for JSON-RPC requests on stdin.

clio mcp
Start the same MCP server using the short alias.

Use your MCP client to call get-tool-contract {}.
Discover what tools exist with a compact index - one line per tool, "name (R)(D) [aka old-name]: purpose" with the purpose cut to 48 characters and the markers explained by a legend - without paying for full schemas, then call get-tool-contract with specific tool-names to load only the contracts you need. Pass {"detail":"index-entries"} for the same index as objects with the resident and destructive flags, or {"detail":"full"} to expand every tool's full contract at once (legacy behavior).

Use your MCP client to call get-tool-contract {"detail":"facts"}.
For an MCP host deciding how to treat a call: returns, under facts and by tool name (deprecated aliases included), what each tool does - effect (read, change or destroy), rebuilds-environment, scope (local, environment or machine) and connections (none, read or change) - plus by-argument entries for the argument values that narrow them, such as manage-role with action list, host-paths for the arguments whose value is a file or folder on the machine clio runs on (kind, read / write / read-write access) and not-host-paths for arguments that only read like one. Add tool-names to get only those tools. A resident tool carries the same object in tools/list under _meta "clio/facts".

Use your MCP client to call get-tool-contract {"tool-names":["list-apps","get-app-info","get-page","sync-pages"]}.
Bootstrap an existing-app or page workflow from the authoritative contract before invoking discovery or mutation tools.

Use your MCP client to call get-tool-contract {"tool-names":["get-page","get-component-info","sync-pages"]}.
Bootstrap page inspection/editing and discover whether get-component-info is needed before mutating the page body file get-page writes.

Use your MCP client to call get-tool-contract {"tool-names":["create-business-process"],"detail":"full"}.
A named lookup is fitted to one inline reply by default: every contract comes back in full when the reply fits, and otherwise the largest come back in a SHORT form (marked "detail":"short" with "full-contract-bytes") that keeps the purpose and every sentence carrying a safety marker (a confirmation, an ask/tell/warn-the-user rule, a prohibition or an irreversibility warning, in the description or in a field; other rules may need "detail":"full"), the input schema, the error codes, preconditions and flows, and leaves out the rest of the description and the examples. The short create-business-process and modify-business-process contracts also carry a SHAPE block: the descriptor fields and element blocks, or every operation with its fields. Pass "detail":"full" for the complete contracts, or "detail":"short" for all short. A reply that still does not fit carries repeated error codes once: a later contract's error-contract then names the earlier one in "same-as".

Use your MCP client to call get-tool-contract {"tool-names":["install-process-builder"]}.
The contracts of install-process-builder and install-dashboards-migrator carry "installs": what the call installs, read from the archive clio carries at the time of the lookup - "package", "version", "source":"bundled" and "clio-version", or "version":null with the reason in "version-unreadable" - so a host can name it on an approval card.

Use your MCP client to call get-guidance with name=list, inspect the `catalog`, then call
get-guidance again with the selected name.
    Discover and read the currently installed publisher-owned guidance catalog.
```

## Prerequisites

- clio version 8.0.2.35 or higher
- At least one registered clio environment (clio reg-web-app), or credentials sent with each call
- Target Creatio instance must be running and accessible

## Notes

- The server uses stdio transport (stdin/stdout), not HTTP
- Environment-sensitive tools require an "environment-name", explicit connection args such as "uri", "login", and "password", or credentials sent with the call
- The server ignores a proxy inherited from the environment and connects to Creatio directly. Set `CLIO_MCP_RESPECT_AMBIENT_PROXY` to `true` or `1` to use the proxy
- "get-component-info" is local and read-only, so it does not require environment or connection args
- Start each MCP workflow with "get-tool-contract" so the client reads the authoritative clio MCP contract before the first discovery, inspection, or mutation call
- Preferred existing-app flow starts with get-tool-contract, then list-apps -> get-app-info, then page or schema inspection, then sync-pages / modify-entity-schema-column / sync-schemas as needed
- For Freedom UI page-body handler, validator, or `@creatio-devkit/common` page-schema work, prefer get-guidance instead of relying on client-specific docs:// resource routing
- Use get-guidance or resources/list to discover applicable installed knowledge; keep get-tool-contract authoritative for exact tool field names
- This repository documents the MCP server surface; it does not ship a generic stdio helper client
- If you use an external MCP client wrapper, follow that wrapper's own parsing and transport guarantees
- Boolean parameters must be JSON booleans (true/false), not strings
- Entity tools work DB-first: schemas are created directly in PostgreSQL
- Guidance lookups use the persistent disk cache and hot reload only when its activation marker changes; the publisher is contacted by install-knowledge/update-knowledge and by a read-triggered refresh bounded by the autoupdate.knowledge schedule (hourly by default), never per MCP session or per lookup
- Some tool calls run in a short-lived child worker process the server supervises and can kill. How many such workers may run at once is capped, and `CLIO_MCP_WORKER_CONCURRENCY` raises or lowers that cap. The default is derived from the host's processor count, so on a single-vCPU host it is low: a long operation (`compile-creatio`, `restart-*`) can be refused with `error-class=clio-worker-saturated` until the variable is raised. Nothing is spawned and no request reaches Creatio on that refusal, so it is safe to retry.
- `compile-creatio`, `restart-*`, `create-app-section`, `install-process-builder` and `install-dashboards-migrator` answer "in progress" once the MCP response deadline passes instead of waiting for the operation to end: 45 s by default from when the tool starts, below the 60 s after which Claude Code desktop gives up on a call. `CLIO_MCP_RESPONSE_DEADLINE_SECONDS` (`0 < n <= 600`) changes it for a client that waits longer. `run-process` answers at the same deadline: `not-started` with an error when its launch request had not been sent yet (it then never is, so nothing ran), `still-running` when it had (clio has no verdict; do not re-run it).
- A long operation keeps its worker when your MCP client stops waiting after the call reached it (for example a client-side request timeout): the operation runs to its end, `compile-status` / `restart-status` can still report it, and the worker holds its slot until then. A second operation of the same kind for that environment is refused as already in progress meanwhile. A client that restarts the MCP server after giving up (Claude Code desktop does) takes that record with the server: `compile-status` then answers not-found and lists the environment's newest compilation-history rows with the time each finished; compare them with the `started-utc` that `compile-creatio`'s in-progress answer carries. A compile with no row since the call may never have run: a request still on its way when the server restarted is lost with it. If the compile request stays open past the MCP response deadline, status polling can include the environment's compilation history alongside the same running operation. For a process compile, clio waits up to ten minutes for the compile POST. If it ends without a compile verdict, the operation reports a failed request marked `outcome-unconfirmed: true` and can still include history. Other builds can write those rows, so compare their timestamps with the operation start and ask the user before retrying or restarting.
- `--fail-on-error` and `--fail-on-warning` are not supported. They are accepted (hidden) only so an existing MCP client configuration keeps starting, and are ignored with a startup warning: a package install made through an MCP tool never uses the strict install-log check, whether the call runs in the server or in a worker process.

## Return Values

    0       Server shut down normally
    1       Server failed to start

## Files

| Path | Purpose |
|------|---------|
| `<user-home>/.clio/mcp-hosts/mcp-server.<pid>.lock` | Presence marker written at startup and removed at shutdown (host only, never by an internal `--worker` child). While it exists and names a live process, other clio processes skip the background clio self-update, so this host's binaries and `appsettings.json` are not replaced underneath it. A marker left by a killed host is deleted by the next clio run that sees its process is gone. |

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#mcp-server)
