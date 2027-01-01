# How An External AI Sees The clio MCP Server

## Scope

This document describes the current `clio` MCP server from the point of view of an external AI client that discovers the server over MCP and decides what it can do with it.

The document is source-driven. It is based on the current assembly registration and MCP attributes in:

- `clio/BindingsModule.cs`
- `clio/Command/McpServer/Tools`
- `clio/Command/McpServer/Prompts`
- `clio/Command/McpServer/Resources`

Snapshot date: `2026-09-01`

## One-sentence summary

An external AI sees `clio` MCP not as a generic system shell, but as a curated Creatio engineering control plane with strong coverage for page editing, schema work, workspace sync, application lifecycle, deployment preflight, and local environment maintenance.

## Skills over MCP (experimental)

Run `clio experimental --name mcp-skills --enable` and restart the stdio or HTTP server.
A client using MCP 2026-07-28 or later can discover `io.modelcontextprotocol/skills` through
`server/discover`. Try `clio-settings-triage` to explain settings warnings without changing
the configuration. No toolkit installation is required.

Use `skills/list` or call `skills/get` directly with `skill://clio-settings-triage/SKILL.md`.
Read that URI and its `references/decisions.md` sibling through `resources/read` as needed.
Verify size and SHA-256 against the manifest and check frontmatter before loading. Directory
reads are not advertised. Clients without the extension can still use `install-toolkit`.

To turn off publication, run `clio experimental --name mcp-skills --disable` and restart the server.

## Discovery Snapshot

Since the lazy-schema split (ENG-90312, PR #743) `tools/list` advertises only the **resident** profile
(~27 discovery/read tools + the executors); the full catalog (~138 invokable tools) stays reachable but
is discovered through `get-tool-contract`, not `tools/list`:

- `~27` resident tools in `tools/list` (see `McpCoreToolProfile`)
- the full invokable catalog (~230 tools) indexed by `get-tool-contract`: by default one `tool-index` line per
  tool with `(R)` / `(D)` markers and `[aka …]` for a legacy name, and as objects with the `resident`,
  `destructive` and `aliases` fields for `detail: "index-entries"` (ENG-102796); a named lookup is FITTED to one
  inline reply, returning the largest contracts in a short form (`detail: "short"`) unless the caller
  passes `detail: "full"` (ENG-100154, `ToolContractShortForm`)
- what each tool does, for a host deciding how to treat a call (`McpToolFacts`: effect read / change / destroy,
  rebuilds-environment, scope local / environment / machine, connections, the argument values that narrow
  them, and which arguments are a file or folder on this machine with read / write access): in each resident tool's `_meta["clio/facts"]` in `tools/list`, and for every tool and alias through
  `get-tool-contract` with `detail: "facts"` (`spec/adr/adr-mcp-tool-facts.md`)
- `67` prompts
- a small fixed set of CLI-help and mechanical resources
- a dynamic, paginated resource catalog supplied by active trusted knowledge libraries
- generic canonical and publisher-declared legacy resource templates

Important shape of the surface:

- Two transports: **stdio** (`clio mcp` / `mcp-server`) and **Streamable HTTP** (`clio mcp-http`), sharing the same tool surface. The HTTP host additionally offers the credential-passthrough edge (see the targeting-mode note above). The durable unmatched-name handling described below is registered on the stdio transport only.
- Registration goes through `McpFeatureToggleFilter.RegisterEnabledPrimitives` (feature-toggle-aware; `IEnumerable<Type>` into `WithTools`/`WithPrompts`/`WithResources`) — the assembly-wide `*FromAssembly` helpers are no longer used. Discovery returns only the enabled surface: feature-gated tools, prompts, and resources are omitted while their feature flag is off, so the advertised counts reflect the default flag state.
- The tool layer is mixed-generation:
  - newer tools are strongly typed and usually expose `ReadOnly`, `Destructive`, `Idempotent`, and `OpenWorld`
  - older lifecycle tools still expose valid MCP tools, but without the same metadata richness

## Durable Invocation (forgiving unmatched-name handling, ENG-93370)

A `tools/call` naming a tool that is NOT advertised in `tools/list` no longer dead-ends. The stdio
server registers an unmatched-name handler (`McpDurableCallToolHandler` via the SDK's
`WithCallToolHandler`; stdio transport only) that restores the pre-lazy invocation contract:

- **Non-destructive real tool** → executed directly through the same dispatch path `clio-run` uses; the
  result carries a model-visible advisory in `Content` recommending the advertised
  `clio-run {"command":"<tool>","args":{…}}` path, plus a `durable-invocation` audit block in `_meta`.
- **Destructive real tool** → NEVER silently executed. Returns a structured `confirmation-required`
  outcome with a ready-to-retry `clio-run-destructive` call shape — reproducing the per-tool prompt the
  host applied when the tool was still advertised.
- **Renamed/deprecated name** → resolved through `McpToolCompatibilityCatalog` (the MCP analogue of the
  CLI hidden-alias policy; e.g. `restart-by-environmentName` → `restart-by-environment-name`). Catalog
  collisions fail at startup.
- **Unresolvable name** → a structured, machine-readable outcome instead of an opaque error:
  `unknown-tool` (with did-you-mean alternatives from the live tool registry and the `get-tool-contract` discovery hint),
  `feature-disabled`, `cli-verb-not-mcp-tool`, `deprecated-tool-alias`, or `foreign-command` — every
  outcome carrying a `correlation-id`.

The advertised `tools/list` surface is unchanged by this handler (context economy preserved), and
shipped workspace templates are guarded against naming non-resident tools imperatively by
`WorkspaceTemplateGuidanceDriftTests` (resident-or-bridged oracle).

## What This MCP Fundamentally Is

From a third-party AI perspective, this MCP server is optimized for five kinds of work:

1. Operating a registered Creatio environment
2. Editing Creatio artifacts such as Freedom UI pages, entities, lookups, user tasks, and data bindings
3. Managing local workspaces and package source synchronization
4. Running deployment and infrastructure workflows around local Creatio installations
5. Looking up command help and execution guidance inside the same domain

What it is not:

- not a generic file browser MCP
- not a generic shell/terminal MCP
- not a generic HTTP/browser/web-search MCP
- not an open-world integration hub

For an external AI, this means the surface is narrow but deep: fewer raw primitives, more domain-specific actions.

## How Targeting Works

The MCP surface supports three main execution modes.

### 1. Registered environment mode

Many tools accept `environment-name` and resolve a target from local clio settings. This is the default and most consistent path.

Typical examples:

- `get-page`
- `list-apps`
- `push-workspace`
- `compile-creatio`
- `last-compilation-log`
- `restore-db-by-environment`

### 2. Explicit connection mode

Some tools accept direct connection arguments such as `uri`, `login`, and `password`. Older lifecycle tools may also require `userName` and `isNetCore`.

Typical examples:

- `get-page`
- `update-page`
- `delete-app`
- `clear-redis-db-by-credentials`
- `execute-sql-script` — executes explicit SQL through ClioGate; exposes `view`, `destination-path`, and `silent` for result export. Table cells wrap at 40 characters per displayed line. Use JSON file output for complete arbitrary text. SQL can modify data, and output files can be overwritten, so the tool is destructive and non-idempotent.
- `restart-by-credentials`

### 3. Pure local mode

Some tools operate only on the local machine or on local curated data and do not require a target Creatio environment.

Typical examples:

- `component-info`
- `create-workspace`
- `list-environments`
- `find-empty-iis-port`
- `list-knowledge-examples`
- `merge-creatio-artifact`

`merge-creatio-artifact` is a resident, pure in-memory preview tool (`ReadOnly=true`,
`Destructive=false`, `Idempotent=true`, `OpenWorld=false`). It accepts inline Git stage 1/2/3
content and a repository-relative classification path; it never reads or changes a repository.
It is present in MCP discovery by default.
For recognized EntitySchema column type conflicts, `diagnostics` contains the exact question the
agent must ask before selecting a marker side.
Supported now: EntitySchema, ClientUnit, ServiceSchema, supported Addon metadata
(AppearanceSettings, BusinessRule, RelatedPage, TimelineEntity), non-process descriptor/properties JSON,
non-process resource XML, data bindings, and supported ClientUnit JavaScript. ProcessSchema metadata,
descriptor, and resources, plus C# and SQL, return `status: not-implemented` with
`Merge for <artifact-kind> is not implemented yet.` Unknown artifact shapes return
`status: unsupported`. Metadata and data-binding calls also require inline resolved
`descriptor-content`.

### 4. HTTP credential-passthrough edge (multi-tenant) + standard OAuth authorization

The `mcp-http` HTTP host adds a fourth, opt-in targeting mode: **per-request credential
passthrough**. Instead of a pre-registered environment, a gateway supplies the target tenant
URL, credentials, and an explicit `isNetCore` runtime boolean on each request via an
`X-Integration-Credentials: <base64 JSON>` header. `true` selects the root .NET Core/NET 8
routes; `false` selects the .NET Framework layout with exactly one `/0/` segment. The runtime
field is required, is matched case-insensitively by property name, and is header context
rather than an MCP tool argument. Missing or non-boolean values are rejected with HTTP 400
before target validation, client creation, or outbound calls; clio never defaults or probes the
tenant runtime. The runtime is part of the in-memory cache and lock identity.
Most of the registered tool surface then executes against an **ephemeral, in-memory** per-tenant
container (nothing persisted; pooled with idle-TTL / LRU eviction). See "Per-tool passthrough
support (ENG-93347)" immediately below for the tools that refuse it.

`mcp-http` also supports **standard MCP OAuth 2.1 Resource-Server authorization**
(`--auth-authority`; off by default): when configured, EVERY request to the endpoint —
passthrough and pre-registered `-e <env>` access alike — requires a valid bearer JWT, and the
edge serves Protected Resource Metadata (RFC 9728) at `/.well-known/oauth-protected-resource`
for discovery. The legacy `--platform-api-key` gate is retained only as a non-OAuth dev/offline
fallback: with `--auth-authority` configured it is bypassed entirely (the two schemes cannot
share one `Authorization` header); with no OAuth configured (default) it is the sole gate for
the passthrough leg, fail-closed and off by default — with no key configured the credential
header is ignored and `mcp-http` behaves as stdio-parity. The inbound MCP/gateway bearer token
is never forwarded to Creatio; the tenant credential is a separate, distinct plane. See
[`docs/commands/mcp-http.md`](../clio/docs/commands/mcp-http.md) for the full contract (header
shapes, SSRF allowlist, the mode-gated plaintext-arg policy, and the OAuth option reference).

#### Per-tool passthrough support (ENG-93347)

Every tool that works on a Creatio environment is in one of two states under credential passthrough.
`PassthroughSiteReachTests` calls each of them with a request's own credentials and with a registered environment
as a trap, and a new tool fails it until it has a row in `PassthroughSiteReachCatalog`.

**Passthrough-supported** — executes against the header tenant, nested lookups included. This is the state of every
tool that is not listed below. The caller leaves `environment-name` out (`environmentName` for tools with flat
parameters), and `uri`/`login`/`password` where the tool accepts them. Supplying one of them **together** with an
active passthrough header is rejected ("not accepted when credential passthrough is enabled") rather than silently
honored. The input schema is one for all callers, so most schemas still list `environment-name` as required:
required means "from a caller without its own credentials". A few answers differ from a call by name:

- Messages that name the environment name the site's address instead.
- `build-theme` falls back **soft** on mixed input (a header plus an explicit `environment-name`): it builds
  against the newest bundled template, contacts no site, and says so in a `warnings` entry.
- `restart-status` and `compile-status` find an operation by the credentials it was started with, so poll with the
  same ones. The same holds for the stored result of a `sync-schemas` batch.
- Work that goes on after an "in progress" answer stays signed in with the credentials of its request until it ends.

**Passthrough-unsupported** — fails fast with one uniform error naming the tool and the
alternative (register the target environment and use the stdio path, or a non-passthrough
`mcp-http` request), returned **before** any Creatio-reaching call:

- `start-creatio`, `stop-creatio`, `uninstall-creatio`, `restore-db-by-environment`, `add-custom-logging`,
  `set-fsm-mode`, `deploy-identity`, `uninstall-identity` — they work on a Creatio installation on the clio host
  (its folder, service, database or configuration files), which only a registered environment describes. The header
  carries an address and credentials and says nothing about an installation.
- `link-from-repository-by-environment`, `link-from-repository-unlocked`,
  `link-from-repository-by-env-package-path` — the environment name doubles as a local package-directory selector
  with no passthrough equivalent. The last one works with its local-only `skip-preparation=true`, which never
  reaches Creatio.
- `upload-file`, `upload-image`, `set-logo`, `upload-printable-template`, `download-printable-template`,
  `generate-printable`, `download-sys-setting-file`, `download-package` — their work is a file on the clio host. A path
  the caller names would read the files of whoever runs clio, its settings included, or write among them.
  `execute-sql-script` (`file`, `destination-path`), `set-background-image` (`file`) and `page-smoke` (`browser`,
  `browser-path`) serve the request and refuse only these arguments. `mcp-http --allow-host-files` lifts both for a
  caller on the same machine, on a loopback `--host` only. With it such a
  request may also give `body-file` of `validate-page` and `create-user-task` and `wsdl-files` of `read-wsdl`, which
  every other HTTP request is refused.
- `restart-by-credentials`, `clear-redis-db-by-credentials` — they take the site and the credentials as arguments,
  which passthrough does not accept. Use `restart-by-environment-name` and `clear-redis-db-by-environment` without a
  name.

Tools that take no environment at all (telemetry, guidance, knowledge sources, local infrastructure, workspace files,
`list-environments`, `reg-web-app`) behave the same with and without the header. `list-environments` and `reg-web-app`
read and change the host's own registrations.

## What An AI Learns About Execution Semantics

The external AI does not just discover tool names. The source gives it a specific execution model.

### Serialized execution

Most tool execution flows are serialized through a shared lock in `BaseTool` or an equivalent lock path. In practice, the server behaves like a single-lane control plane, not a parallel action bus.

Implication for external AI:

- do not assume safe parallel writes
- batch tools are valuable because they reduce repeated lock acquisition and round trips

### Environment-aware command resolution

Environment-sensitive tools do not simply reuse one startup-time command instance. They resolve per-target command instances through `IToolCommandResolver`.

Implication for external AI:

- repeated calls against the same environment are stable
- session-like reuse exists for cached target containers
- switching target credentials or environment names meaningfully changes execution context

### Mixed response models

The external AI sees two broad response styles.

Structured domain responses:

- `get-page`
- `list-pages`
- `sync-pages`
- `component-info`
- `list-apps`
- `get-app-info`
- `find-app`
- `create-app`
- `delete-app`
- `assert-infrastructure`
- `show-passing-infrastructure`
- `get-entity-schema-properties`
- `get-entity-schema-column-properties`
- `resolve-column-types`
- `set-entity-schema-properties`

Generic command envelopes:

- many local/devops tools return `CommandExecutionResult`
- that shape is mostly `exit-code`, `execution-log-messages`, and optional `log-file-path`

Implication for external AI:

- newer design surfaces are easier to automate semantically
- older execution surfaces require log parsing and success/failure inference from generic output

### MCP tool exit codes

The `exit-code` on a `CommandExecutionResult` envelope follows one contract across every
environment-aware tool (the shared `BaseTool` execution path):

| `exit-code` | Meaning | Examples |
|---|---|---|
| `0` | Success | the command ran and reported success |
| `1` | **Expected, caller-actionable failure** — bad input or an unmet precondition the caller can fix | unknown environment name, missing URI, empty required argument, a required package (e.g. `cliogate`) not installed |
| `-1` | **Unexpected runtime failure** — an exception the caller could not have anticipated | DI/bootstrap/wiring errors, a failed HTTP/verification call, an exception thrown inside the command |

The split lets an external AI distinguish "I sent something wrong, let me correct and retry" (`1`)
from "clio itself failed, retrying the same call won't help" (`-1`). Source of truth:
`CommandExecutionResult.FromValidationError` / `FromResolverError` (code `1`) versus
`FromError` / `FromException` (code `-1`); a deliberate environment failure is raised as
`EnvironmentResolutionException` so it is never conflated with an unexpected `InvalidOperationException`
from the DI container.

#### Version gate (exit 78)

A command declaring `[RequiresCreatioVersion]` adds one more **expected, caller-actionable** outcome
on top of the `0`/`1`/`-1` contract: when the target environment runs an older core version than the
command's floor — or its version is undeterminable (the gate fails closed) — the `BaseTool` path
returns the distinct `exit-code` `78` (`Program.CreatioVersionRequirementExitCode`) with the stable
`CreatioVersionRequirementException.ErrorCode` (`version-too-old` / `version-undeterminable`) embedded
in the message. Typed-response tools (`create-theme`, `list-themes`) carry no
exit code, so they refuse with `{ success: false, error }` where the same stable ErrorCode travels in
the `error` message. `check-theming-access` is **not** gated: it reads only the generic
RightsService/LicenseService endpoints, runs on any Creatio version, and reports the ThemeService
floor back as `themeServiceMinVersion` instead of refusing. The gate is enforced at the shared `ResolveCommand` chokepoint, ordered before
the package gate — the same relative precedence as the CLI dispatch gate (feature-toggle →
creatio-version → package).

The refusal path is unit-proven; at the end-to-end level each gated tool's contract is asserted to
advertise its floor. A live e2e refusal test requires an environment below the floor, which the
harness does not provision — that remains the one documented gap.

### What the site answered (`site-response`)

A failed write tool carries `site-response`: what the Creatio site itself answered to the request that made
the call fail. Every other error text in a result is clio's sentence, sometimes with the site's words inside
it; this field holds only what the site sent, so a caller can show the site's answer verbatim and tell it
apart from clio's wording.

```json
"site-response": { "status": 500, "message": "Column 'UsrFoo' already exists", "code": "SchemaDesignerException", "body": "json" }
```

| Member | Meaning |
|---|---|
| `status` | The HTTP status of that response, always present. A Creatio service often refuses with HTTP 200 and `success:false`; the status then reads 200, because that is what the site sent. |
| `message` | The site's own message, only from a known JSON shape: `errorInfo.message`, OData `error.message` (or `error.message.value`), `responseStatus.Message`, `errorMessage`, or an ASP.NET fault's `Message` / `message` / `ExceptionMessage`; each also inside a WCF `<Method>Result` wrapper. It passes the same sensitive-text redaction as the `error` text beside it (URIs, paths, host:port, emails, credential and connection-string pairs become placeholders) and is capped at 2,000 characters with a trailing "…". Omitted for an HTML page, an empty body, plain text or an unknown JSON shape. |
| `code` | The site's own error code (`errorInfo.errorCode`, OData `error.code`, `responseStatus.ErrorCode`), when present; redacted like `message`. |
| `body` | What KIND of body the site sent: one of the four words `json`, `html`, `text` or `empty`. It never holds the body itself, so no HTML page, stack trace or other unredacted text reaches the result through it. |

Nothing in `site-response` is unredacted site text: `message` and `code` are redacted and capped, `status` is a
number and `body` one of four fixed words. clio never copies `errorInfo.stackTrace`. A host that shows the
text may apply its own redaction on top.

**Absent** on success (except an `odata-create` row clio read back by its sent `Id` and found created, which keeps the failed answer), when no HTTP response exists (timeout, DNS, TLS, connection refused), and when the
failure is clio's own (validation, a refused precondition). The field is optional, so a caller that ignores it
sees the same envelope as before.

**Where it is:**

- top level of the failed result: `create-entity-schema`, `update-entity-schema`,
  `modify-entity-schema-column`, `create-lookup`, `create-page`, `update-page`, `create-data-binding-db`,
  `upsert-data-binding-row-db`, `remove-data-binding-row-db`, `delete-data-binding-db`, `delete-pkg-remote`,
  `odata-update`,
  `odata-delete` (one `id`), `install-application`, `push-workspace`, `install-process-builder`,
  `compile-creatio`, `restart-by-environment-name`, `restart-by-credentials`, `create-business-process`;
- on each failed item of a batch: `odata-create` `results[i]`, `odata-delete` with `ids` `results[i]`,
  `sync-pages` `pages[i]`, `sync-schemas` `results[i]`.

**Status-aware failures.** Because the status is now kept, a failure status fails these writes even when the
body alone would pass them: an empty or unrecognized body on `odata-update` / `odata-delete`, an empty body on
`odata-create`, and an empty body or an error page on the data-binding writes and on `install-application` /
`push-workspace` / `install-process-builder`. How such a failure reads depends on the status:

- **Refused without processing: 405, 413, 414 or 415 with an empty, HTML page or plain-text body,** answering
  the request clio sent and not one the HTTP client sent after following a redirect. These statuses refuse the
  request for its shape: its method, body size, URI length or media type. HTTP
  defines them as the server refusing to process the request (RFC 9110). The result then says that
  request was not applied, and an `odata-create` row reads `record-created: false`. With a JSON or XML body the
  application itself answered, so it reads like any other refusal below.
- **401 or 403: refused, but never proof.**
  - creatio.client signs in again and re-sends after any 401, and after a 403 when the sign-in changed meanwhile.
    It does not show the first answer, so the 401 clio sees answers the second send.
  - ASP.NET writes its 401 `{"Message":"Authentication failed."}` envelope for any redirect during a REST call,
    including one after the handler ran (ScriptModule).
  - A gateway that inspects responses answers 403 after the backend ran. `CompileBusinessProcessCommand` gives
    the same reason.
- **5xx: not confirmed.** A gateway can answer 502/504 after Creatio applied the write or while a long
  installation still runs, so the result says the write "was not confirmed" / "may or may not have been
  applied" / "may still be running" and asks to read back before retrying. An installation log line is not
  taken as proof either way: the log window is bounded by time, not by this run.
- **No answer at all (a timeout or a broken connection).** There is no `site-response`. An installation reads like
  a 5xx: "Package installation failed: not confirmed", with what the installation log shows as a hint.
- **Any other 3xx or 4xx: refused, but not proof.** A 400, 404, 409 or 422 can come from the service's own
  handler after it started, and a 302 or 303 can follow a POST the server did process, so the result says the
  refusal does not prove the write was not applied, and asks to read back before retrying.

A restart (`restart-by-environment-name` / `restart-by-credentials`) answered with a 4xx fails, where it used to
report "Done" with exit code 0 whatever the site answered. It says the application was not restarted only when
that is proven (see below); otherwise it asks to check the application before restarting again. A 5xx answer
to a restart is not a refusal - a restart in progress behind a proxy can produce one - so it is reported as a
warning that the restart is not confirmed, and with the readiness wait, readiness decides.

### Whether anything was applied (`diagnostic.side-effect`)

Beside every `site-response` - on the result, or on the batch item that carries it - is a `diagnostic`, the
same object the odata tools already return: `operation`, `entity`, `item-index`, `write-attempted`,
`transport-outcome`, `side-effect`, `retry-advice`, `message`. Outside the odata tools `operation`, `entity`
and `message` are null: the result's own fields name what failed and why.

`side-effect` is `none` only when clio can prove the call applied nothing on the site. Everything else is
`unknown`; clio never guesses `none`. (One exception the other way: an `odata-create` row that clio read back
by the `Id` it sent and found is a created row, `acknowledged`, though its `site-response` shows the failed
answer.) The proof needs all three of these:

1. **One write.** The tool sends exactly one write per call (or per batch item), with only reads before it, and
   the tool says so in code. A command that some other tool runs inside a longer sequence proves nothing there,
   because that other tool may have written first.
2. **Sent once.** The write went out with a single attempt, and clio did not send it again. With more attempts,
   the client re-sends after a timeout, and the attempt that timed out may have been applied. clio's own re-send
   after a body that looks like an expired session proves nothing either: that reading comes from the body
   (GitHub #1313). The client's own re-send, after a 401, a redirect to the sign-in page or a 403 with a changed
   sign-in, is not visible to clio. That is why only statuses decided by the request's shape count (point 3).
3. **Refused without processing.** The site answered 405, 413, 414 or 415 - a refusal of the request's shape -
   with a body that carries no answer of the application: empty, an HTML page or plain text (a byte-order mark
   and whitespace before it are skipped). The answer must be to the request clio sent. creatio.client follows a
   same-site redirect itself: on 301, 302 or 303 it turns any method other than GET or HEAD into a GET, so an answer to
   another method or address proves nothing; on 300, 307 or 308 it repeats a request that has no body, possibly
   to the same address, so a request sent without a body (a DELETE) never proves anything. The same method, URI and body get the same answer every time, so even a send the HTTP client
   repeated out of sight was refused the same way. 431 is out: a re-send after signing in again carries other
   cookies and headers. Nothing else proves it: not a 401 or a 403 (see
   above), not JSON of any kind, parseable or not, and not markup other than an HTML page, such as an XML or SOAP
   fault.

The three process writes have a second proof, which replaces point 3: CrtProcessBuilder answered, in its own
envelope, with a statement that the call left nothing on the site, and the answer names no saved schema. The
statement is a refusal whose `errorCode` it gives only from a check that runs before the save
(`signal-throw-confirmation-required`, `running-instances-confirmation-required`), or - for
`create-business-process` - an `outcome` of `refused` (no save was attempted) or `failed-rolled-back` (the save
failed and the builder found no row of the process in the database). The text of the message proves nothing. Points
1 and 2 still hold, and the answer must be to the request clio sent (`SiteResponseCapture.RecordRefusalThatLeftNothing`).
`retry-advice` then says to ask the user and resend with the confirmation argument only after their yes, for a
confirmation code, or to fix what the answer names, for the other statements.

| Tool | Its writes, in order | `side-effect` on a refusal |
|---|---|---|
| `update-page`; `sync-pages`, per page | one save (reads before it; cache reset and checksum read only after it succeeds) | `none` when the save is refused without processing |
| `create-page` | one save (template, catalog and hierarchy reads before it) | `none` when the save is refused without processing |
| `odata-update` | one PATCH (`$metadata` reads before it) | `none` when the PATCH is refused without processing |
| `odata-create`, per row | one POST per row, never replayed by clio (with `verify`: `$metadata` read before the first one when a row has no `Id`, its key type is not remembered and no read of it failed in the last five minutes, and a read-back GET by clio's `Id` after an unknown answer) | `none` (`record-created: false`) when the row is refused without processing or rejected while Creatio reads the body |
| `create-business-process` | one BuildProcess (package and page reads before it; describe reads after it, only on success) | `none` when BuildProcess is refused without processing, refused with a confirmation `errorCode`, or answered with the `outcome` `refused` or `failed-rolled-back` |
| `modify-business-process`, `modify-business-process-as-new-version` | one ModifyProcess / ModifyProcessAsNewVersion (describe and page reads before it) | `none` when refused with a confirmation `errorCode`; any other refusal carries no `site-response` |
| `delete-data-binding-db` | one binding delete | `none` when the delete is refused without processing |
| `delete-pkg-remote` | one package delete, after read-only pre-flight reads | `none` when the delete is refused without processing or before the request was sent; `unknown` when no answer came back (timeout) |
| `compile-creatio` | one build request | `none` when the build request is refused without processing |
| `restart-by-environment-name`, `restart-by-credentials` | one restart request, sent with up to 3 attempts | always `unknown` over MCP: a first attempt that timed out may have restarted the instance |
| `create-entity-schema`, `update-entity-schema`, `modify-entity-schema-column`, `create-lookup` | designer state, save, DB structure, publish, OData build, then (create-lookup) the lookup registration; the designer requests go with 3 attempts | always `unknown` |
| `create-data-binding-db`, `upsert-data-binding-row-db`, `remove-data-binding-row-db` | row writes, then the binding save or delete | always `unknown` |
| `install-application`, `push-workspace`, `install-process-builder` | package upload and backup, then the install request | always `unknown`, even when the install request was refused without processing: the text then says the package was not installed, but the upload had already written |
| `odata-delete` | a DELETE per id, sent without a body (so the client can repeat it through a 307 or 308 unseen); with `ids`, a refused id sent again in a later pass; with cascade, owned rows first | always `unknown`, on the call and on each item |
| `sync-schemas`, per operation | the entity-schema and data-binding writes above, with retries for transient faults | always `unknown` |

The MS Word printable tools (`bind-printable`, `upload-printable-template`, `download-printable-template`,
`generate-printable`) return no `site-response` or `diagnostic`. `bind-printable` makes every refusal before its first
save. After a failed save it deletes only the bindings that call created, matched by UId, and its result names the
bindings that remain.

**A write can be sent twice without clio seeing it.** creatio.client, the HTTP client clio uses, sends a request
again after a 401, after a redirect to the sign-in page, and (cookie sessions) after a 403 when the sign-in changed
while the request was in flight. It does so for every verb, signs in first, and shows clio only the second answer;
it has no per-request way to turn this off. Usually the first send was refused before the handler ran, but not
always: a handler that redirects or answers 401 after working, or a gateway that answers 403 after the backend ran,
leaves a write that the second send repeats. This has not been seen on Creatio. What it means per tool:

- `odata-create` (with `verify`, the default) sends its own `Id` with a row that has none, when `$metadata`
  declares the entity's `Id` a GUID. The key type is read in the first batch of an entity with such a row and
  remembered, per site and entity, for the life of the process. A read that failed is tried again after five
  minutes, or sooner by a batch that reads `$metadata` for a date-time literal; a document without the entity is
  read again at the next batch. A second send of that row is expected to be refused as a duplicate key, and a row
  whose result is then unknown is read back by that `Id`: found makes it a created row (`success` and
  `record-created: true`; the failed answer stays in `site-response` when the site answered, and in
  `retry-guidance`); otherwise it stays `null` and adds `sent-id`, and a re-send of the row with that `Id` should
  not create it twice. A row with an `Id` the caller chose, a call with `verify=false`, or an entity keyed on
  another type, is sent as written and keeps the risk. If Creatio answers a created row with another `Id`, the
  later rows of the batch go without one, no row keeps `sent-id`, and the batch's `warnings` say so. That Creatio
  keeps a sent `Id` and refuses a repeated one as a duplicate key has not been measured on a stand yet, so the
  guidance also asks to read the row back by the values sent before a re-send.
- `restart`, `create-business-process` (BuildProcess) and `odata-update` (update-time business processes) can
  run twice; page and schema saves, `odata-delete` and binding deletes end in the same state.

**Not covered:** a compile that outlives the MCP response deadline reports its verdict through
`compile-status`, which carries no `site-response`; and the very first request of a process, when it is one of
these writes and the sign-in endpoint itself answers non-2xx, reports the sign-in error without
`site-response`.

### Workspace path rules

Workspace-oriented tools validate local absolute paths and reject network paths.

Implication for external AI:

- `workspace-path` is not optional sugar (the user task tools are the exception: they need it only to store parameter directions)
- many local development flows are intentionally anchored to a real checked-out workspace on disk

## Capability Map By Domain

### 1. Freedom UI Page Engineering

This is one of the strongest and most AI-friendly parts of the MCP surface.

- `list-pages`
  Discover candidate page schemas by package or schema pattern. The items are client-unit schemas
  (Freedom UI web and mobile pages, and also Classic modules and details) with no type field; confirm a
  Freedom UI page with `get-page` `page.schema-type`. An empty package-filtered
  result is cross-checked once with a broader bounded read before absence is reported; failed
  verification returns a failure rather than a definitive empty result.
- `get-page`
  Read a page as a merged bundle plus raw editable JavaScript body. By default (since ENG-103023) the response
  carries `page.ownBodySummary.viewConfigDiffOpCounts` (operations per type); `include-operations=true` returns
  the `viewConfigDiffOps` list instead. `meta.json` keeps the full list.
- `update-page`
  Write a full page body back to Creatio, optionally in `dry-run` mode; its MCP surface also has an explicit `validate=false` escape hatch for pre-existing content defects while retaining syntax/loadability checks. `include-operations=false` trims the `verify=true` read-back the same way as on `get-page`.
- `validate-page`
  Validate a page body without saving. Unregistered captions of inserted widgets come back as one warning
  that states the rule once and lists every node, property and key. A client-module body (`define(...)`
  without page-schema markers, whose factory returns no view/model config section and at most one of
  `handlers` / `converters` / `validators`) is validated with the code-quality lint only; its first warning
  says so. Each module a page imports is validated with its own call: nothing in clio walks `SCHEMA_DEPS`,
  the CAADT migration gate is what holds a page whose imported modules were not read.
- `sync-pages`
  Save many pages in one call with optional validation and optional read-back verification.
- `component-info`
  Inspect a shipped local catalog of Freedom UI component contracts, grouped by category or returned in detail mode.
- `get-mobile-page-conversion-guide` (read-only, long-tail via `clio-run`; discovered through `get-tool-contract`)
  Detect a source page's type and return an **advisory** guide for converting a Freedom UI **web** page into
  a Freedom UI **mobile** page — recommended template, container correspondence, component suggestions and
  inline mobile contracts. It writes nothing; the caller builds the body with `create-page` / `update-page` /
  `validate-page`. Freedom UI **web** form and list pages only: a Classic UI page must be migrated to Freedom
  UI web first, an already-mobile page is rejected, and mobile manifest and wizard wiring stay manual.
- `get-component-info-to-file`, `get-request-info-to-file`
  The same lookups as `get-component-info` / `get-request-info`, with the documentation markdown written
  to a local file; the response carries the path and the section headings instead of the markdown.
- `execute-esq-to-file`, `list-entity-client-schemas-to-file`
  The same reads as `execute-esq` / `list-entity-client-schemas`, with the rows or the page list written
  to a local file; the response carries the path and the counts. Like `odata-read-to-file`, each is a
  separate long-tail tool, so the inline read tools stay read-only.
- `execute-esq` (read-only, long-tail via `clio-run`)
  Run a raw ESQ SelectQuery and return the rows. Before anything is sent it refuses a `filters` tree the
  DataService cannot build - a filter without `filterType`, an unknown `filterType`, a filter group
  (`filterType` 6) without `items` (typically a comparison placed straight at the root), a filter missing a
  member its kind needs - naming the offending path (`query.filters.items.<key>`) and the working
  group-around-comparison shape, instead of passing on the DataService's `NullReferenceException` /
  `NotSupportedException: None`. Disabled filters (`isEnabled: false`) are skipped, as the DataService skips them.
  A group that carries a comparison (`leftExpression` / `rightExpression`) next to its `items` is buildable, so
  it runs, but the DataService ignores that comparison: the response carries a `warnings` entry naming the path
  and the filter kind to move it into (`filterType` 4 for `rightExpressions`, 3 for
  `rightLessExpression`/`rightGreaterExpression`, otherwise 1). At most five such warnings are listed, then one
  line counting the rest. Warnings found before a refusal or a failure are returned with it, in
  `execute-esq-to-file` too (also when its file write fails).

What an external AI can practically do here:

- discover pages before editing
- read the effective merged page structure
- inspect unfamiliar `crt.*` component types without guessing
- rewrite page bodies directly
- batch page saves to reduce MCP chatter
- get a deterministic web-to-mobile conversion guide instead of guessing the mobile component mapping

What makes this area especially good for AI:

- `get-page` returns both high-level bundle data and raw editable body
- `sync-pages` includes client-side validation and optional verification
- `component-info` is local, deterministic, and does not require a live Creatio target

### 2. Application Lifecycle In Creatio

This area gives the AI a clean application-level view of the platform.

- `list-apps`
  Return installed applications as structured JSON.
- `get-app-info`
  Return application context, packages, and related metadata for a single installed app.
- `find-app`
  Find applications and their sections in a single call by name, code, or substring pattern. Maps an imprecise app name to its real code without an N+1 `list-apps` + per-app `list-app-sections` scan.
- `create-app`
  Create a Creatio application and return its structured context.
- `create-app-section`
  Add a section to an existing installed application; returns the created section, entity, and page readback.
  Serialized per environment + application in-process; a detail-less `InsertQuery failed` is classified `contention` (parallel creation OR a server-side rejection — the server gives no detail to tell them apart) and auto-retried once with verification (create sections sequentially; a persistent single-create failure is server-side — ENG-93089).
- `update-app-section`
  Update metadata (caption, description, icon) of an existing section; returns before/after readback.
  `create-app`, `create-app-section` and `update-app-section` then clear the menu cache of clio's own Creatio session (a failed clear is a `warnings` entry) and return `next-step`: the `ConfigurationDataService/GetData` call to run inside a browser tab that still shows the old menu after a reload, because a tab refreshes only when its websocket was connected at the moment of the change.
- `delete-app-section`
  Remove a section from an existing application; returns the deleted-section readback.
- `list-app-sections`
  List the sections of an existing installed application.
- `delete-app`
  Uninstall an application by name or code.
- `install-application`
  Install an application package into a target environment.
- `place-section-in-workplace`
  Place an app section in a navigation workplace (`SysWorkplace`) and grant roles access (`SysAdminUnitInWorkplace`) in one call, replacing the manual three-table recipe. `mode` chooses `existing`, `new` (refused when the name is taken), `none` (report only) or, omitted, reuse-or-create; by default the section's `My applications` placement is moved rather than duplicated. Every row is written live and bound into the package as a data binding (the workplace with `Type`, `LoaderId` and client type read back), and `section-workplaces` reports where the section is afterwards. `workplace-type` (`general`, `portal`, `self-service`) sets the `Type` of a created workplace — a Portal workplace is what external users reach — and an existing workplace of another type is refused before any write, never retyped; the `workplace` block reports `type`. An existing workplace another package ships is used but not bound. A failure after the first write returns `writes-started` and the `written` rows instead of a bare error. Destructive (it changes navigation and visibility) but idempotent; it never deletes a row.
- `add-custom-logging`
  Configure package-specific NLog file routing in a registered local Net8 or .NET Framework installation. Reads the package's generated `Constants.LoggerName`, validates and rollback-protects both NLog file updates, and restarts Creatio only when explicitly requested.
- `add-package-dependency`
  Add one or more package dependencies to a package via `PackageService.svc`. This is the recovery path when the schema designer or compiler fails for a package that extends objects owned by an app/package missing from its dependency list (symptom: `Schema '<NAME>' could not be opened in package '<PACKAGE>'` on a layered object, which names the ranked candidate packages to add). Idempotent — re-adding an existing dependency is a no-op. See `get-guidance name=package-dependencies`.
- `create-package`
  Create a new, empty, editable package in an environment via `PackageService.svc` (or inside an installed application with `application-code`). Prepends the environment's `SchemaNamePrefix`, sets the requested dependencies with a second request, and returns the readback (`package-uid`, `package-name`, `maintainer`, `dependencies`, `install-type`, `editable`). Destructive and not idempotent: a repeated name is refused and nothing changes; `package-created=true` with `success=false` means the package exists but a later step (dependencies or readback) failed; `package-created=null` means the outcome is unknown after a failed or timed-out create request, and the package may still appear.
- `remove-package-dependency`
  Remove one or more package dependencies from a package via `PackageService.svc` — the symmetric counterpart of `add-package-dependency`, used to roll back a dependency added only to unblock the schema designer. Matched by name (case-insensitive); idempotent — removing an absent dependency is a no-op.
- `delete-pkg-remote`
  Delete an installed package from a registered environment via `AppInstallerService.svc/DeletePackage` — the destructive counterpart of `create-package`. Read-only pre-flight first: it refuses without deleting anything a package that does not exist (`not-found`), a package foreign to the environment (`locked`) — its maintainer differs from the environment's, or it was installed from a repository — or a package other installed packages depend on (`blocked-by-dependents`, the dependents named); an unreadable environment is refused as `unavailable` rather than deleted blind. Before deleting it reports the package's inventory — schemas, data bindings and install-time SQL scripts, as counts with the first names listed — then deletes it and verifies the absence by reading `SysPackage` again: `success=true` only when the read-back confirms the package is gone (`deleted=true`), `delete-unverified` when the delete was sent but the read-back could not run, `delete-failed` when the site refused it (`site-response` then present).
- `download-package`
  Download installed packages from a registered environment as one zip through `PackageInstallerService.svc/GetZipPackages`, the call `pull-pkg` makes, and write the site's answer unchanged. It only reads the site. Every name is checked against the site's package list first (case-sensitive), and an unknown one is refused as `package-not-found` before the download. The zip is written as `file-name` directly inside `destination-folder`: a `file-name` with a directory part is refused (`path-outside-folder`) and an existing file is never overwritten (`destination-exists`). An answer that is not a zip, such as a sign-in page, is discarded (`not-a-zip`). The download is bounded at 600 seconds, as `pull-pkg`'s; a failed call never creates `file-name`. Returns `file-path`, `byte-count` and `sha256`, or `error-code` with the reason.

What an external AI can practically do here:

- enumerate installed apps
- map a fuzzy or partial app name to its real code (and see its sections) in a single call
- inspect one app precisely before modifying or replacing it
- create new apps from a template
- add, update, list, and remove sections inside an existing app
- remove apps
- install packaged apps into an environment
- add missing package dependencies to recover a broken schema designer or compile
- create a new editable package to hold design-time changes
- delete a scratch package again once its contents are moved or discarded, verified gone

The AI sees this as a higher abstraction layer than package-level commands.

**Long-running / progress contract.** `create-app`, `create-app-section`,
`update-app-section`, `delete-app-section`, `list-app-sections`, `get-app-info`, and
`sync-schemas` call the Creatio backend synchronously and can take minutes on a cold or busy
environment. They emit `notifications/progress` so MCP clients reset their inactivity timeout:
a fixed-cadence keep-alive beat (default 15 s, overridable via the
`CLIO_MCP_HEARTBEAT_INTERVAL_SECONDS` environment variable), and — for `sync-schemas` — a
per-operation stage marker (`"<i>/<n>: <op> <schema>"`) pushed before each operation in the
batch so the client can show which operation is running. A progress notification means the
server is still working — the AI must await completion and must not retry or fall back to raw
SQL or manual UI on a perceived client timeout.
`sync-schemas` also answers **in progress** at the MCP response deadline (45 s by default) while the
batch goes on in clio; the same batch sent again within 24 h is not applied again but answers the stored
result (`earlier-run`, saying when it ran), or `outcome-unknown` when that run stopped without one; `run-again: true` applies it again on purpose. Before it answers it checks over OData that the OData model serves the
schemas and columns the batch names: for at most 90 s after a change, with one read on a re-submit
that changed nothing; a stored result reads OData once more only for what it left not confirmed or
unreachable; an entity it cannot confirm or cannot check is named in a top-level `warnings`
entry (see `clio/docs/commands/sync-schemas.md`).

### 3. Entity, Lookup, And Schema Design

This is the second major design-oriented surface after page tools.

- `create-entity-schema`
- `create-lookup`
- `update-entity-schema`
- `modify-entity-schema-column`
- `get-entity-schema-properties`
- `set-entity-schema-properties`
- `get-entity-schema-column-properties`
- `resolve-column-types`
  Read-only, offline, needs no environment: for each text in `types` (at most 500) it returns the column type clio asks the server for, named as the two schema reads above name it, or `supported: false`. It says what a write asks for, not what the server stored. `date` and `time` both answer `DateTime`; `float`, `decimal` and `decimal2` answer `Float`. The returned names are a contract: name a rename in the release notes.
- `sync-schemas`
- `export-schema`
- `import-schema`

What an external AI can practically do here:

- create entities directly in a remote package
- create explicit lookup schemas
- read structured schema metadata before mutating
- move a SINGLE schema of any kind between environments (`export-schema` / `import-schema`), including
  addons that have no other read surface, instead of pushing the whole package. Both delegate to the
  platform schema importer, so an exported bundle keeps the schema's original `UId` and repeated
  transfers stay safe. Neither is annotated read-only: `export-schema` changes nothing on the
  environment but writes a bundle folder on local disk, and `import-schema` offers `dry-run` for a
  REPLACE / CREATE / refused-NEW-LAYER preview before it writes. A schema name that matches more than
  one layer is refused with every candidate listed as `'package' (manager)` rather than resolved to an
  arbitrary one. `export-schema` requires cliogate 2.0.0.46 or newer on the environment and
  `import-schema` 2.0.0.54 or newer.
- mutate one column or a whole schema batch
- create `Color` columns (dataValueType 18; read back as the named `Color` type)
- override the caption/description of an inherited column on a replacing/child schema (name, type, flags stay read-only)
- redirect an inherited lookup to a schema that inherits from its reference in the parent schema, on a child of a virtual parent (for example `Folder` on a `BaseItemInFolder` child): an `override` column in `create-entity-schema` / `sync-schemas` create-entity, or `reference-schema-name` on a `modify-entity-schema-column` / `update-entity-schema` modify
- set a schema's primary-display column (own or inherited) via `set-entity-schema-properties`
- set a schema's color column (own or inherited, of type `Color`; Freedom UI colors records such as lookup values from it) via `set-entity-schema-properties` `primary-color-column`, read back as `primary-color-column-name`
- execute composite schema changes in one call

Why `sync-schemas` matters:

- it reduces round trips
- it batches create/update/seed actions
- it is a better fit for agents that want one atomic plan execution instead of many tiny tool calls

`sync-schemas` is **convergent (re-run-safe)**. `create-lookup`, `create-entity`, and `update-entity`
read current server state first and apply only the missing delta (create-if-absent,
add-only-missing-columns, per-column add/modify/remove; unlisted columns untouched), so re-submitting
the identical batch after an ambiguous failure is safe. Details an external AI relies on:

- **`outcome` discriminator** on each per-operation result: `created` | `reconciled` |
  `already-satisfied` | `collision` (additive; for `seed-data` only on rows of a schema that was already there). `reconciled` and
  `already-satisfied` are successes, not failures.
- **Collision failure** is pre-emptive: a same-name schema in a DIFFERENT package (or a same-package
  schema whose parent/kind is incompatible with the request) fails that op with `success: false`,
  `outcome: "collision"`, and `collision-info` (owning package); the batch stops on first failure.
  Exceptions: a `create-entity` with `extend-parent: true` treats a same-name/other-package schema as
  its replacement target (`created`, not a collision).
- **Column types**: a create, or an `update-entity` `add`, that names an existing column with another
  type also answers `outcome: "collision"`, without `collision-info`, and changes nothing. Only an
  explicit `update-entity` `modify` changes a type.
- **Seed-data replay contract**: a row is bound to the existing record instead of inserted again when
  the target schema has a `Name` column and a record with the row's `Name` exists, or when the row's
  `Id` is already in the table; a row with neither a `Name` nor an `Id` gets a new `Id` and is
  inserted again on every run of a `seed-data` operation.
- **Inline `seed-rows` of a create whose schema was already there** (the batch was cut off and is sent
  again) are finished: missing rows are written, and none twice. A row with neither key is left out; the
  answer is then `success: false` and starts with `not-done`, which names the rows and the next call.

**Per-operation `status`, transient retry, and resume-plan.** Each entry in `results` carries a
machine-readable `status` (`completed` | `failed`), an `operation-index` (zero-based index into the
request `operations`, or the sentinel `-1` on a whole-call rejection where no operation was
examined), and — only when the operation was retried for a transient network fault — an
`attempts` count. Transient network failures (DNS/reset/timeout/gateway) are retried per operation
(up to 3 attempts with short backoff) before the op fails. On a mid-batch abort the response carries
a `resume-plan` (the failed op plus the not-run ops, in re-submittable shape). Because the schema ops
are convergent, re-submitting the whole batch verbatim is safe; resubmitting only
`resume-plan.operations` is the efficient path and is required for `seed-data` (NOT replay-safe),
which the plan converts to a standalone op instead of recreating the schema. A WHOLE-CALL rejection
is different from a mid-batch abort: arguments that fail the top-level field-shape check (or an
omitted/empty `operations` array) put ONE entry in `results` — `type: "sync-schemas"`,
`operation-index: -1` — and emit NO `resume-plan`, because nothing ran and the whole call is
resubmitted after the fix.


### 4. User Task Engineering

This is a focused but meaningful capability: a process user task with its own C# code, from the first save to the
compile. It works against the environment and needs no workspace, except to store parameter directions.

- `create-user-task`
  Create a process user task in a package, with its C# code (`body` or `body-file`) and parameters, in one call. The body is
  a `partial class <final task name>` in namespace `Terrasoft.Core.Process.Configuration` that overrides `InternalExecute`;
  another shape is refused before anything is created, and so is a code that a C# source-code schema already has. `body-file` is read over the local stdio transport, or with request credentials over `mcp-http --allow-host-files`, from a full
  local path. Without a body the task does nothing when it runs.
- `modify-user-task-parameters`
  Add or remove parameters of an existing user task, or set their direction. The code and everything the call does not name
  are kept.
- `get-schema`
  Read the C# body and metadata of a source-code schema or of a process user task. A name that no source-code schema has is
  looked up among user tasks; `schemaKind` in the answer is `source-code` or `user-task`.
- `update-schema`
  Replace the C# body of a source-code schema or of a process user task, found in the same way. For a user task the body rules
  of `create-user-task` apply, `dry-run` included, and `note` names the compile call the task needs. A task that keeps
  `InternalExecute` in the source-code schema `<task>Partial` is the exception: its body must not declare the method. For a partial task without the method and
  without that schema the body is saved with a warning.

What an external AI can practically do here:

- create a new user task with working code as part of solution delivery
- evolve the parameter contract after creation
- read, change and repair the code of an existing user task

Important constraints:

- none of these tools compiles. The next call is `compile-creatio` with `package-name` and `changed-only`; on a core older than 10.2.261 without
  both, because there the environment does not see a saved user task as a change; on a .NET host the application must
  also be restarted after the compile
- the code is server code: agree it with the user before the call. A body that does not compile blocks the build of the
  configuration for everybody until it is fixed with `update-schema` and compiled again
- `workspace-path` is optional. It is needed only to add a parameter with direction In or Out or to change a direction (also to
  Variable), together with file system development mode on the environment. Without them a new parameter is saved as Variable,
  an existing one keeps its direction, both with a warning, and a
  `modify-user-task-parameters` call that only sets directions is refused. Storing a direction loads the package of the task,
  and only it, from the workspace files into the database
- the direction of a list item is never stored
- `File` is accepted only for an item of a composite list; at the top level it is refused
- both user task tools refuse an argument they do not know
- a process that uses a task can be saved before the task is compiled, and only its run fails. When the request itself carries
  a `userTask` element, the compile note of `create-business-process`, `modify-business-process` and
  `modify-business-process-as-new-version` says that a custom user task must have been compiled after its last change

### 5. Data Binding And Seed Data

The surface exposes both local package-first and remote DB-first data binding flows.

Local package binding tools:

- `create-data-binding`
- `add-data-binding-row`
- `remove-data-binding-row`

DB-first binding tools:

- `create-data-binding-db`
- `upsert-data-binding-row-db`
- `remove-data-binding-row-db`
- `delete-data-binding-db`

`create-data-binding-db` with `resolve-only: true` writes nothing: it runs the checks and reads of the real call and answers per
requested row whether it would be created or bound to an existing record (`rows-resolved`), without row values. The tool facts
mark that call as a read (`by-argument`). The real call answers `index` (position in `rows`) on each created and skipped row.

What an external AI can practically do here:

- create seed data artifacts in package form
- edit individual binding rows locally
- create and mutate bindings directly against a remote database-backed workflow

How an AI should interpret this:

- the server supports both source-driven and remote-first data seeding strategies
- the AI can choose between reproducible local artifacts and direct environment mutation

Record file attachments:

- `upload-file`
  Upload a local file into a file entity (for example `ContactFile`, `AccountFile` or
  `KnowledgeBaseFile`), link it to a parent record, and return the created `file-id`. Takes
  `environment-name`, `file`, `entity`, `parent-column` and `parent-id`. Additive only
  (`Destructive=false`): each call creates a new file record. clio reads the stored bytes back and
  compares them before it reports success. Limit: 10 MB. Requires forms-auth credentials
  (login/password) on the environment. On a failure after the file was sent, `file-id` is still set:
  read that record before you upload again. Use it instead of `odata-create` for a file: OData cannot
  write the binary `Data` column, and `odata-create` names such a column and points to `upload-file`.

MS Word printable templates:

- `upload-printable-template`
  Upload a local `.docx` as the template of an MS Word printable. Takes `environment-name`,
  `printable-id` (the `templateId` from `list-printables`) and an absolute `file-name`. Replaces the
  template (`Destructive=true`, idempotent). Requires forms-auth credentials; the file must fit the
  smaller of 10 MB and `FileImportMaxFileSize`.
- `download-printable-template`
  Save the printable's `.docx` template to a new absolute `file-name`; never overwrites.
- `generate-printable`
  Generate the printable for one `record-id` and save the `.docx` or `.pdf` to a new absolute
  `file-name`; the format comes from the document.
- `list-printables`
  List the MS Word printables with their ids, optionally for one entity (`entity-name`).
- `bind-printable`
  Bind MS Word printables, their table parts and templates into `package-name` as
  `SysModuleReport_<Entity>` and `SysModuleReportTable_<Entity>`. Takes `printable-id` (array) or
  `entity-name`. Refuses a non-editable package, a row bound in another editable package and a column
  outside the package's dependencies before any save; a re-run adds ids (`Destructive=true`, idempotent).

All three file tools take a local absolute `file-name`: a network share or a device path is refused. They return
`file-name`, `byte-count`, `format` and `sha256`, never the content.

### 6. Workspace Bootstrap And Local Delivery

This part makes the MCP useful for real development work, not just runtime inspection.

- `create-workspace`
- `add-package`
- `new-test-project`
- `download-configuration-by-environment`
- `download-configuration-by-build`
- `link-from-repository-by-environment`
- `link-from-repository-by-env-package-path`
- `pkg-to-file-system`
- `pkg-to-db`
- `push-workspace`
- `restore-workspace`
- `list-package-files`
- `get-package-file`
- `delete-schema`
- `add-item-model`
- `generate-process-model`

What an external AI can practically do here:

- create an empty local workspace
- add new packages into that workspace
- create a test project for a package
- hydrate `.application` from an environment or build archive
- link repository contents into a live environment package directory
- sync package storage between DB and file system
- push local source to Creatio
- restore local source from Creatio
- inspect files materialized by remote package compilation and read exact source together with the
  generated non-FSM package project
- delete a schema while validating workspace ownership
- generate model code from environment artifacts

This is where the MCP stops being a pure remote API and becomes a source-delivery assistant.

`list-package-files` and `get-package-file` are read-only, environment-sensitive, non-resident tools
reachable through the lazy MCP surface. They require cliogate `2.0.0.47` or newer. The list returns
normalized package-relative paths; the content tool accepts one of those paths and also returns the
generated `<package>.csproj`, so an agent can inspect the actual project Creatio compiled without
assuming file design mode is enabled.

### 7. Environment Registry And Local Configuration

This part is small but important because many other tools depend on it.

- `reg-web-app`
  Register or update a local clio environment definition.
- `list-environments`
  Return registered local environments and settings as structured JSON.
- `get-pkg-list`
  Read remote package inventory from the selected environment.
- `get-user-culture`
  Resolve the logged-in user's profile culture (e.g. `en-US`, `uk-UA`) from
  `ApplicationInfoService.svc/GetApplicationInfo` (no cliogate). Read-only, non-destructive.
  Returns `{ success, culture, resolvedFrom, reason }`. Call once per session before creating
  entities and reuse it for all generated names/labels/captions; on `success:false` ask the user
  which language to use instead of silently defaulting.
- `describe-environment`
  Describe a Creatio environment as ONE source-independent report (read-only). The field set is the
  same with or without cliogate: `coreVersion` plus locale/user/workspace/maintainer metadata is
  ALWAYS reported (`ApplicationInfoService`, session only); `dbEngineType`, `frameworkKind` and
  `frameworkDescription` are added WITHOUT cliogate via the admin-gated
  `GetSystemEnvironmentInfo` (needs `CanManageSolution`); `productName` and `licenseInfo` are added
  only when cliogate `>= 2.0.0.32` is installed. Best-effort: an unavailable source is skipped and
  the call still succeeds. The required base probe returns classified, secret-safe Error logs for
  invalid/unavailable targets, authentication failures, non-Creatio content, and unusable Creatio
  responses. Read `get-guidance name=describe-environment` for the full field catalogue.

What an external AI can practically do here:

- onboard a target environment into clio configuration
- inspect what the local machine already knows about environments
- inspect package inventory before choosing install, page, or schema operations
- detect the profile language to apply to created entity names/labels/captions
- read a target environment's version, database engine, framework, product and license

Important note:

- `list-environments` explicitly returns unmasked settings, which is powerful but sensitive
- dbHub installation and source reconciliation are intentionally CLI-only. `install-dbhub` creates or repairs
  a current-user Scheduled Task, while `sync-dbhub` reads secret-bearing local database configuration and mutates
  a workstation TOML file. Neither operation is exposed as an MCP tool without a concrete authorization model.

### 8. Deployment, Restore, And Infrastructure Preflight

This is the ops-heavy part of the MCP surface.

- `assert-infrastructure`
- `show-passing-infrastructure`
- `find-empty-iis-port`
- `deploy-creatio`
- `restore-db-by-environment`
- `restore-db-by-credentials`
- `restore-db-to-local-server`
- `list-db-templates`
- `prune-db-templates`
- `get-fsm-mode`
- `set-fsm-mode`
- `compile-creatio` (full, one `package-name` - with `changed-only` only what has changed, which a custom user task needs - or one `process-name`: the package a business process is in, compiled by CrtProcessBuilder 1.6.6.33+ - the only non-full route that picks up a script task, process methods or any edit of a process the runtime does not interpret, saved by create/modify-business-process on Creatio 10.x. A warning that the class of a user task is not loaded names the `package-name` to compile instead; the one about the after-save script of a user task stays with `process-name`, because that script is C# of the process)
- `last-compilation-log` (read-only, long-tail via `clio-run`; reads Creatio's persisted result and never starts a compile)
- `uninstall-creatio`

What an external AI can practically do here:

- inspect infra readiness before deployment
- derive recommended deployment choices from passing infra only
- choose a safe local IIS port
- deploy Creatio from an archive
- restore a database in several targeting modes
- inventory clio-managed PostgreSQL templates on a configured local server, then delete only an explicit approved name list
- toggle FSM mode and then compile
- inspect the last persisted compilation errors and warnings without starting another compilation
- fully uninstall a local Creatio instance

How the AI should think about this area:

- this is not just build/deploy
- it is a local-host and target-environment control surface
- destructive power is high, especially for restore and uninstall flows
- `list-db-templates` is read-only; `prune-db-templates` is destructive, rejects empty or implicit-all
  selections, revalidates every name, skips any database with connected sessions, and never force-disconnects

**Typed stage-event progress contract (`deploy-creatio` / `uninstall-creatio`).** Both tools
emit a versioned, typed progress stream over MCP `notifications/progress` in the
`_meta.clioStageEvent` field, so a GUI consumer (the clio-ring guided-deploy UX) can render a
live, GitHub-Actions-style step list instead of parsing log lines. The stream is:

- one `manifest` event up front listing every stage that will run, in order;
- a `stage` event per transition (`running` → `done` / `failed` / `warning` / `skipped`, carrying
  `index` / `total` / `durationMs`);
- one terminal `run-completed` event with `outcome` = `success` / `success-with-warnings` / `failure`.

Deploy stages: `stage-build` (network-source only; otherwise `skipped` `not-applicable`) →
`unzip` → `copy-files` → `restore-db` → `deploy-app` → `configure-conn-strings` →
`register-env` → `wait-ready` → conditional `sync-dbhub-source`. Uninstall stages: `read-config` →
`stop-iis` → `delete-iis` → `drop-db` → `delete-files` → conditional `delete-apppool-profile` →
conditional `remove-dbhub-source` → `unregister` (final).
The profile stage resolves only the registered `IIS APPPOOL\<name>` SID/profile. Missing and
non-Windows profiles are `skipped` `not-applicable`; exhausted deletion retries emit `warning`
with `APPPOOL_PROFILE_DELETE_FAILED`, while the tool keeps exit code 0, returns `IsError=false`,
and terminates with `success-with-warnings`; the warning stage retains the detail.
The target IIS site/application is validated before removal. Pool assignments are rechecked after
target deletion; a pool still used by another application and its Windows profile are preserved,
and the profile stage is `skipped` `not-applicable`.
dbHub lifecycle stages are included only when automatic local synchronization is enabled. TOML
mutation is best effort: offline hot-reload verification emits `warning` and retains the primary
deploy/uninstall success; a failed primary operation never adds/removes the source.
Failure is honest: a stage that fails is emitted `failed`, the remaining stages `skipped`
(`after-failure`), and the run ends `run-completed` `failure` — a non-zero stage result is
never masked as success. The envelope is stamped with `schemaVersion` (currently `1`), is
purely additive (tool arguments, descriptions, and `Destructive` flags are unchanged), and is
forward-compatible: an unknown field or a bumped schema version does not break a mirrored
consumer.

### 9. Runtime Control And Maintenance

These tools are operational rather than design-oriented.

- `start-creatio`
- `stop-creatio`
- `stop-all-creatio`
- `restart-by-environment-name`
- `restart-by-credentials`
- `clear-redis-db-by-environment`
- `clear-redis-db-by-credentials`

What an external AI can practically do here:

- start and stop environments
- restart an instance through a registered environment or explicit credentials
- flush Redis caches
- stop all local Creatio instances

Special behavior:

- `start-creatio` and `stop-creatio` are wired for MCP progress notifications

### 10. Browser Session Handoff

These tools let an external AI obtain an authenticated Creatio browser session so it can verify UI
changes in a real browser without ever seeing the login page.

- `get-browser-session` (`ReadOnly=false`, `Destructive=false`, `Idempotent=false`) — authenticates against a forms-auth environment and returns the absolute path to a Playwright-compatible `storageState` file in `session-file-path`. Args: `environment-name` (required), `force-refresh` (optional).
- `clear-browser-session` (`ReadOnly=false`, `Destructive=true`, `Idempotent=true`) — deletes the cached session so the next call re-authenticates. Args: `environment-name` (required).
- `page-smoke` (`ReadOnly=false`, `Destructive=true`, `Idempotent=false`, **environment-sensitive**, long-tail via `clio-run`, ENG-103032) — opens a Freedom UI form page (`#Card/{page}/edit/{record-id}`, add mode without `record-id`) or a list page (`#Section/{page}`, `mode=list`, which takes no `record-id`; without `mode` the mode is read from the page's parent schema, and a warning says when that could not be read) in a headless Chromium on the machine clio runs on, with the cached session injected over CDP (`Network.setCookie`), waits for the Freedom UI ready signal (`crt-root` up, splash and `crt-mask` hidden, the named elements in `crt-navigation-schema-outlet` unchanged for 1.5 s; `timeout` 5-45 s, default 30), and returns `buttons` (at most 30) and `fields` (at most 40), with `buttonsOmitted`/`fieldsOmitted` counting the rest, and `consoleErrors` (uncaught exceptions, `console.error`, failed requests by path). `click` (opt-in, a WRITE) presses one button by caption or element name and reports `click` {outcome (clicked, not-found, ambiguous, disabled, unknown), url, navigations (first and last 3, `navigationsOmitted` counts the rest), consoleErrors, dialogs, toasts, invalidFields, created}; `watch` diffs up to 5 entities around the click through the run-process created-record watcher, and nothing it lists is deleted. `success=false`: the page did not open, or the click was not made (`click.outcome` says which); with `click.outcome=unknown` the button may have been pressed, so read `click.created` before retrying. Marked destructive (like `trigger-smoke`) because the annotation is per tool and `click` can press Delete or Save; the default read-only call is still reached through plain `clio-run` and is simply confirmed by the host. It is a worker-cohort member (`McpWorkerCohort.BrowserCheckNames`), so the browser runs under the worker's containment and admission, with its stdout/stderr discarded; the page scripts run in an isolated world. The browser is killed (identity-checked) and its owner-only temporary profile deleted on every exit path; the reply stays under 14 KB, correlation-id included. Replaces the hand-written Playwright scripts agents wrote to look at a page; it is meant for a task that needs a UI check, not as a routine step after every page change. **Browser consent (ENG-103287):** page-smoke never picks a browser on its own. `CHROME_PATH`, when it names a file, is used without asking; otherwise the user's remembered answer (clio settings `page-smoke-browser`) applies; otherwise it answers `success=false`, `code=browser-consent-required` and `browserConsent` {why, question, choices}, offering the browsers already on the machine (a headless shell cached by Playwright or Puppeteer first, then installed Chrome/Edge/Chromium/Brave, each with name, version and path), a download of chrome-headless-shell pinned in clio (Chrome for Testing, verified by size and SHA-256, into `~/.clio/browsers/<version>/`, `CLIO_CHROME_FOR_TESTING_MIRROR` for a mirror), and no. The agent relays the question verbatim and calls again with `browser` = existing (+ `browser-path` from the choice), download or none; the call that downloads answers `code=browser-ready` and does not run the check, `none` is remembered as `browser-declined`. The worker inherits `ProgramFiles`, `ProgramFiles(x86)`, `ProgramW6432`, `CHROME_PATH`, the Playwright/Puppeteer cache variables and the mirror, so it sees the same browsers as the host (ENG-103286). The DevTools transport is still `--remote-debugging-port` on loopback; moving to `--remote-debugging-pipe` is a follow-up.

What an external AI can practically do here:

- get a `storageState` file path and feed it to Playwright's `storageState` option to open Creatio already logged in
- force a fresh login or clear a stale session
- check a form or list page at runtime in one call (`page-smoke`) instead of writing a Playwright script: what it shows, what it logs, and what one button click does

Important behavior and safety:

- Cookie values are **never** returned over MCP — only the file path. The session file is written owner-only on disk.
- `output-path` is intentionally CLI-only and not exposed on the MCP surface (an agent cannot redirect the bearer-token file).
- Forms-auth environments only (login + password). OAuth-only environments return `success=false` with an error — there is no OAuth token-to-cookie exchange.
- A Safe-flagged environment in the non-interactive MCP context fails closed with a structured error instead of hanging the stdio server.
- `open-web-app --authenticated` (Mode A — launches a local desktop browser already signed in via CDP cookie injection) is intentionally **CLI-only and not an MCP tool**: it opens a GUI window on the operator's machine, which is meaningless for a headless/remote MCP server. The agent-facing surface for an authenticated session is `get-browser-session` (returns a `storageState` path); Mode A is a human convenience built on the same session machinery.

### 11. Business Process Modeling

These tools help an external AI design Creatio business processes (BPMN). clio makes no LLM call —
an MCP prompt/guidance teaches the agent the intent→BPMN translation; deterministic tools execute.
All tools in this section ship enabled by default (the `process-designer` feature toggle was removed
at go-live, ENG-96132) and require the `CrtProcessBuilder` (ProcessDesignService) package on the
target environment — **with three exceptions, all listed below**: `get-process-signature`, which reads
the built-in DataService and does not need the package; `run-process`, which calls the built-in
ProcessEngineService and does not need it either; and `install-process-builder`, which is not a
consumer of the package, because it is the remedy that INSTALLS it. Implying the remedy needs what it
provides would hide it exactly when the other tools tell a caller to run it.

- `install-process-builder` (`ReadOnly=false`, `Destructive=true`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — installs (or updates) the `CrtProcessBuilder` package into a registered environment, which is the remedy for every "package missing or older than required" refusal above. The package is bundled inside clio (nothing is downloaded) and ships as **source** — the target compiles it during installation, which is why the call is substantially slower than a plain package install — by an amount that depends on the target environment, not on anything clio controls, so no duration should be quoted to a user — and why it works unchanged on both .NET Framework and .NET hosts. A **restart does happen** and you never request it (the platform recycles itself on .NET Framework, the installer issues it on .NET); the tool waits the instance back out before judging the result, so do not follow it with `restart-web-app`. It is `Destructive=true` for that reason — a configuration build plus a restart on a live instance, where recovery from a failed compile is an explicit restore, not a rollback. Its description and curated contract therefore make the user's approval a precondition of EVERY call: a process-designer refusal and its hint mean the install is needed, never that the user approved it (ENG-102116). Its contract carries `installs` (`package`, `version`, `source: bundled`, `clio-version`; `version: null` with `version-unreadable` when the archive cannot be read), read from the bundled archive at each lookup, so a host can name the package and version on its approval card. The tool verifies the **outcome**: it asks the package's own service whether it is serving (`Ping`, ungated) and fails unless it answers. So "installed but never compiled" is reported rather than looking like success — which `list-packages` cannot distinguish, because the recorded version moves when the archive is accepted whether or not anything compiled. The check is **liveness, not identity**: on an UPGRADE a stale assembly that still answers passes, so treat a successful install of a new version as authoritative only once the functionality works. It **installs in every case but two**, both about an environment moving BACKWARDS, both exit 1, and neither retryable: (1) the environment already carries a NEWER version than this clio ships, so the install would move the recorded version backwards for everyone using it — say the fix is to update clio; (2) this clio's OWN bundled version carries a pre-release suffix, which would make case (1) undetectable, so the distribution is refused rather than installed — nothing about the target environment is wrong, say the fix is to reinstall or update clio. There is no already-current skip otherwise, and a sequential re-run that installs is another configuration build and site restart for every connected user, which needs the user's approval like the first run. The override is CLI-only and deliberately absent from this tool. A CONCURRENT re-run is refused outright while a configuration build is in flight on the same environment. If the MCP response deadline is reached first you get an in-progress note, which is **not a verdict** — the install may still fail; wait, then retry the process-designer tool you came from rather than calling this one again.

- `install-dashboards-migrator` (`ReadOnly=false`, `Destructive=true`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — installs (or updates) the bundled `CrtDashboardsMigratorApp` package (the "Dashboards migrator" app, which converts Classic UI 7.x dashboards to Freedom UI) into a registered environment (the package requires Creatio 8.3.1 or later; not checked up front). Not part of the process-designer family — listed here because it shares `install-process-builder`'s whole shape: bundled archive (prebuilt for both runtimes, unlike the source-only process builder), target-side configuration build and restart, the ungated `Ping` outcome check (liveness, not identity), the two backwards-move refusals with a CLI-only override, and the same in-progress note past the response deadline. No gated tool sends a caller here; the need comes from the user's task, and the follow-up is the migration the user runs from System Designer. Like install-process-builder, its description and curated contract make the user's approval a precondition of EVERY call, because every run that installs is a configuration build and a site restart for every connected user (ENG-102116). Its contract carries the same `installs` field, naming `CrtDashboardsMigratorApp`.
- `create-business-process` (`ReadOnly=false`, `Destructive=true`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — builds a NEW process from a declarative JSON descriptor (`name`, `caption`, `packageName`, `elements[]`, `flows[]`, `parameters[]`, `mappings[]`) and saves it server-side in one call; diagram layout is automatic. Several `signalStart`s on one object that share one chain merge their record Ids through a process parameter with `mergeFrom` (`["<Start>.RecordId", ...]`, CrtProcessBuilder 1.6.6.153+, ENG-103990; `direction` omitted, a merged parameter is always Internal): it takes the Id of whichever start fired, `describe-business-process` reports it back as `mergeFrom`, and the server refuses a mapping onto it, `mergeFrom` on a parameter that already takes a value (merge into a NEW one), removing a listed start, or moving one to another object, and warns when a shared element reads only one start's `RecordId`. Branches `mergeFrom` cannot merge - signal starts on different objects, a timer start, gateway branches after one start - each set the parameter with a `formulaTask` whose `formula.resultProcessParameter` names it, which wins over a stored binding (get-guidance name=process-parameters); clio's binding warnings name the same two remedies, `mergeFrom` only when the process has two signal starts on one object. A parameter declared with no `direction` that is not a collection and that an element of the process fills by the end of the request (an element output mapped onto it, a mapping `expression` that reads an element output - by its raw meta path, since that route does not expand element names - or a Formula result) is saved `Internal` from CrtProcessBuilder 1.6.6.172 (ENG-105558), with a warning naming it and the way back to `Out` / `Variable`; a stated direction is never switched, but a `Variable` stated for a parameter the request creates and an element fills gets advice once, and a `FileCollection` keeps `Variable` with no advice (get-guidance name=process-parameters). Element and configuration-block keys are checked BEFORE anything is sent: a key the CrtProcessBuilder request contract does not declare - which a CrtProcessBuilder before 1.6.6.136 drops without a word and a current one refuses, e.g. a `filter` nested inside `readData` instead of beside it - refuses the call naming the key path and where the key belongs, while describe-only read-back fields (`sourceSchemaUId`, `outputs`, `position`, ...) are ignored with a warning; `modify-business-process` and `modify-process-as-new-version` check `addElement`, `setElement`, `setFilter`, `setSignal` and `setTimer` payloads the same way (ENG-103085). A `timerStart` element (the designer's Start timer) takes a `timer` block (`schedule` once / minute / hour / day / week / month / year / cron with the fields that kind uses, an optional `start`/`end` window, `timeZone`, `repeatOnMisfire`; ENG-91849, CrtProcessBuilder 1.6.6.187): the server builds the cron the designer would store, refuses a schedule that never fires and "every N weeks", defaults an omitted `timeZone` to the caller's profile zone, else the `DefaultTimeZone` setting, and reports after the save whether the platform scheduled it. A timer runs the process unattended, so the contract says to save one only after the user confirms its schedule; the full vocabulary and that rule live in the `process-timer-start` guide. A `scriptTask` carries C# in `scriptTask.body` (parameters through `Get<T>("Name")` / `Set("Name", value)`, case-sensitive), its namespaces in the process-level `usings[]` (`{namespace, alias?}`), helpers its scripts share in the process-level `methods` (C# class members as one string, the designer's Methods tab), and is the one element that makes the process need a `compile-creatio` with `process-name` (asked for first; on Creatio 10.x a `package-name` compile does not pick a server-side save up, and a full one takes about 20 minutes) before it runs: the successful result then carries the server's compile-required warning INSTEAD of the compile-not-required note, and either signal speaks for that call only - a compile an earlier save made owed is still owed (from CrtProcessBuilder 1.6.6.30, ENG-92711; `process-script-task` owns when to use one). A `fileProcessing` element (the "Process file" element) takes a `fileProcessing` block whose single group IS the variant - `attachments` (Object attachments: `object`, `recordId` as one value source, `numberOfRecords` - omitted reads 50, not every file - and `sort`, one direct column of the file object), `report` (Generated report: `printable` - a `templateId` from `list-printables` (preferred), the `[#Lookup...#]` macro or a caption; MS Word printables of an object only, FastReport and DevExpress refused, an unknown one refused with the "System Designer -> Report setup" hint - `recordId` compiled as `Id = value` on the report object, `separateReports` written true when omitted, and `fileNameSuffix` or `fileNameSuffixColumn`, a column of the report object of a text type the designer offers - not hashed, secure or color text) or `files` (Process parameter: exactly one of `processParameter`, `sourceElement` + `sourceElementParameter`, or `expression`; a collection binds `Files` and `Files.File`, a single `File` binds `Files.File` only; the variant only saves, so `useInProcess` is refused and `saveTo` required) - with `action` (`useInProcess` | `saveToAttachments`, inferred from `saveTo` when omitted) and `saveTo` (`object`, `recordId`, `linkColumn`); an object with no attachment object of its own is written in SysFile storage (linked by `RecordId`) as the Object source and as every variant's target; `source`, `storage`, `fileObject`, `attachments.linkColumn`, `report.type` and `report.object` are identity checks, never settings, and the element-level `filter` selects the files read or the records a report is generated for. It is not a generic `userTask`: that route is refused for all three task schemas (ENG-96505, ENG-96506; `get-guidance name=process-files` owns the block). A `signalStart` carries its record trigger in `signal` (`entity` + `on` = added|modified|deleted), optionally narrowed two independent ways: a data source `filter` restricts WHICH records fire it, and `signal.changedColumns` (column names, valid only for `on:modified`) restricts WHICH column changes count. A `readData` element takes a `readData` block — `source` (required), `mode` (`first` default, `collection`, `count` or `aggregation`; `process-read-data` owns each mode's outputs and refusals), `columns` (top-level column NAMES; in `first` mode omit or `[]` = all columns, REQUIRED in `collection`, refused in `count`/`aggregation`; dotted linked-object paths rejected), single-column `sort` (`asc` default) — plus the element's separate record `filter`, which unlike a signalStart filter MAY reference process/element parameters. In `first` mode its only output parameter is `ResultEntity` (the whole record); ONE column of it is a source by a column's code - `sourceColumn` beside `sourceElement` + `sourceElementParameter` (mappings, values, `recordId`), `elementParameter.column` in a filter, `[#Read.ResultEntity.Column#]` in a condition or formula body - type-checked, one column not a path, a collection or lookup refused. A `changeData` element takes a `changeData` block — `source` (required) and `values` (one entry per column, each with exactly one of `value`/`processParameter`/`sourceElement`+`sourceElementParameter` (+ `sourceColumn`)/`expression`; `value` is a plain constant for TEXT columns only and non-empty — a non-text constant is refused at build, the runtime would read the raw string typed and fail at run time); WHICH records are updated is the element's record `filter`, effectively mandatory (the runtime refuses an empty one) — target a single record by filtering `Id` against a process parameter or a trigger output. An `addData` element (the "Add data" element, which CREATES records) takes an `addData` block — `source` (required, the object records are added to), `mode` (`one`, the default, adds ONE record; `selection` adds one record PER RECORD of a filtered selection), `selection` (required in `selection` mode and refused in `one`, since it is the parameter the designer's card reads as the mode when none is stored), and `values` with the Modify-data entry shape plus ONE source that exists on no other element: `selectionColumn`, the designer's "Column from this selection", valid only in `selection` mode. Unlike `changeData`, `values` may be omitted or empty — the runtime still inserts a row of the target object's defaults — but a REQUIRED column of the target left unset is reported as a warning rather than refused, because a business rule or the platform may fill it. WHICH selection records qualify is the element's record `filter`, over the SELECTION object. The element's ONLY output is the new record's id on its `RecordId` parameter, mapped by name; `describe-business-process` does not list it (the platform declares it neither `IsResult` nor `Out`), and any OTHER column of the new record needs a following `readData`. An `openEditPage` element (the "Open edit page" element, which shows a record's edit page to a user and waits) takes an `openEditPage` block. `page` decides everything else: the target OBJECT is DERIVED from it, it limits the RECORD TYPE, and only a page REGISTERED ON A SECTION may be used — any other is refused, because the designer resolves the stored page against that same list and would render its page field empty, losing the element's configuration on the next human save. `recordType` is one of the record types the page is registered for (`typeColumnValue` of `list-entity-client-schemas`), and any other is refused; without it a step keeps its type when the page serves it, else gets the first one, with a warning when it was not the only choice (since CrtProcessBuilder 1.6.6.322). `editMode` `add`/`edit` selects the payload: `add` takes `defaultValues` (the Modify-data entry shape; `[]` REMOVES every pre-filled value, the only way to empty that block), `edit` requires `recordId`; the two are mutually exclusive IN STORAGE, so supplying the other mode's field is refused. `recommendation` (required by the designer, defaults to the caption, single line — a line break is refused), `hint`, `performer` (`type` user/manager/role plus `contact` or `role`, and `showPage`, which follows the performer at create - true for a user performer, false for manager/role, since the platform opens the page only for the user it is assigned to; omitted leaves the step unassigned), `logActivity` (the `enabled` gate plus `startIn`/`duration`/`remindIn`, each a `value`+`unit` PAIR because the platform stores number and unit as separate parameters, `showInCalendar` and `priority` — an ActivityPriority lookup name or id), `resultsByColumn` (one result per value of a LOOKUP column of the page's object), and `completion.mode` `onSave`/`onConditions` — the conditions mode REQUIRES the element's `filter` in the same request and vice versa, both directions, since the runtime gates the filter on the mode and a mismatched pair would run green with the condition ignored. The flows that route `resultsByColumn` results are built with `flows[].results` (modify: `setFlowResults`), the result captions as a selection, never a formula - a condition on such a connector is refused - and labelled with `flows[].label` (`process-activity-result-branches`); with the list off, the element enumerates nothing and its flows take a condition instead (`setFlowCondition`). A `deleteData` element takes a `deleteData` block — `source` (required) and nothing else: the platform's Delete data task declares no column values, and its `IsMatchConditions` flag is never read by its runtime, so there is no mode to set. WHICH records are deleted is the element's record `filter`, mandatory in effect — the runtime throws its empty-filter error and deletes nothing without one (ENG-92709). An element kind that offers it may also carry `useBackgroundMode` — an element-level platform flag; omit it to keep that element kind's default (a `signalStart` defaults to background mode). It takes effect on a start event and on an element that waits, and changes nothing on an ordinary activity; `process-element-catalog` owns where to set it. A `performTask` element takes a top-level `performer` block — same contract as the modify bullet below (role = the honest team assignment via the Activity's `OwnerRole`; retired `CallUserTask` refused by name). A `sendChatMessage` element (the "Send chat message" element, `SendChatMessageUserTask`, shipped by OmnichannelMessaging) takes a `chatMessage` block `{from, to, messageSource?, template? | message?, ignoreErrors?, columnValues?}`: `from` the chat channel and `to` ONE contact in the shared value-source shape (a list or a bare string in either is refused by clio before sending, with the one-contact hint), `template` a message template of type "Chat template", `message` plain text (a personalised text is a formula mapped onto `Message`); a generic `userTask` naming `SendChatMessageUserTask` is refused; `get-guidance name=process-send-chat-message` owns the block. A `callCreatioAi` element (the "Call Creatio.ai" element, `ExecuteIntentUserTask`, shipped by CrtCopilot; ENG-108506, CrtProcessBuilder 1.6.6.268) takes a `creatioAi` block `{agent?, agentUId?, files?, resync?}` (`agent` or `agentUId` required on create): `agent` is the Sub-agent's code or caption, only a Sub-agent of type Skill whose "Where to use" is Workflows and that is Active (or In development, for a user who may develop AI skills) can be called (an unknown one is refused with the candidates), the element's parameters are generated from the Sub-agent (inputs bound through `mappings`, outputs and the fixed `ResponseText` / `ExecutionStatus` / `ErrorMessage` read like any element output), `files` hands files to it in `Files<N>` slots, and a branch on its status takes `flows[].results` with the status codes (`ExecutedSuccessfully`, `FailedToExecute`, ...); a generic `userTask` naming `ExecuteIntentUserTask` is refused; `get-guidance name=process-call-creatio-ai` owns the block. The five intermediate events (ENG-92722) each take the block named after their type: `timerWait` `{value, unit}` or ONE source giving seconds (`processParameter`, `sourceElement` + `sourceElementParameter`, `expression`), or an empty `{}` for a timer with no wait of its own (create/addElement store a zero offset with a notice; setElement takes it as no change on such a timer and refuses it on one that has a wait); `signalWait` `{name}` for a custom signal or `{entity, on, changedColumns?, recordId}` for one record (whose filter is the element-level `filter`); `signalThrow`, `messageWait` and `messageThrow` `{name}`. A `messageStart` element takes `messageStart` `{name}`: a second entry of a RUNNING instance, continued by a same-name `messageThrow` of the same run; it never starts a process, and the server warns about shapes that lose work or hang (ENG-92720). A `signalThrow` reaches every process listening for its name on the environment, so the contract has the agent ask the user to confirm the name first; a message never leaves its run; a NEW conditional or default flow off an intermediate event is refused; `get-guidance name=process-intermediate-events` owns the blocks. A `webService` element (the "Call web service" element, `ProcessSchemaWebService`) takes a `webService` block `{service, method, timeoutSeconds?, ignoreErrors?}` naming a service registered in Studio > Web services and one of its methods (`service` by manager-item UId, code or caption, case-insensitive, stored canonically; an unknown or ambiguous service or method is refused with the list to choose from, and a missing service points to registration); `timeoutSeconds` is whole seconds; the element's parameters are generated from the method (`<name>_In` / `<name>_Out` with nested items, then `Success`, `Response`, `StatusCode` and `RequestBody`), request values are set through `mappings[]` on those names in the same request, an object-array response is read into a declared `Collection` with item mappings, and a generic `userTask` naming `WebServiceUserTask` is refused (ENG-92710; `process-web-service` owns the block). A `subProcess` element (the "Sub-process" element, a BPMN call activity that runs ANOTHER process) takes a `subProcess` block - `processName` (the called process's schema name or its display caption; an ambiguous caption is refused with the schema names listed), `processUId` (the same by UId, which is what describe reports), and `resync` on the modify path. Selecting the process is the whole block: the PLATFORM then copies that process's parameters onto the element, and values are mapped into them by name through the ordinary `mappings[]` route. Five refusals cover what the platform accepts silently - a process that does not exist or cannot be read, a process calling itself, a called process with no Simple start event (R16), and a retarget while another element still reads from this one. Running the called process ONCE PER ITEM of a collection is NO LONGER refused - it is expressible through `subProcess.multiInstanceOptions` {`enabled`, `executionMode` as the STRING `Sequential`/`Parallel` (the stored 0/1 is refused, so a number read out of raw metadata cannot silently select the other mode), `ignoreErrors`}. A converted element carries two collections and three iteration counters INSTEAD of the callee's parameters, so the callee's contract moves one level DOWN: bind the collection itself with a plain `addMapping` onto `InputRecordCollection`, and address a per-item value with a DOTTED name (`elementParameter: InputRecordCollection.<Param>`, `sourceElementParameter: ResultCompositeObjectList.<Column>` when the source is a column of a Read data element's collection output - that is the one whose type matches, `ResultEntityCollection` does not). `enabled:false` de-converts and is DESTRUCTIVE; omitting `enabled` on an element that is already multi-instance applies the other fields without re-converting, while any other field on an element that is NOT multi-instance is refused rather than silently converting it; a target inside the OUTPUT collection is refused at any depth, because the platform derives those values and clears them on every synchronization; and a retarget or a pure `resync:true` de-converts, acts and re-converts, which is what the process designer does for the same edit. `get-guidance name=process-sub-process` owns the block. From CrtProcessBuilder 1.6.6.99 a per-item value taken from an ITEM of a collection (`sourceElementParameter: ObjectFiles.File`, `processParameter: Docs.File`) also binds `InputRecordCollection` to that collection, so an item-only mapping no longer runs the callee once; two different collections in one element are refused. Process parameters also take type `File` (one file, read back as `FileLocator`) and `FileCollection` (a collection of one `File` item, direction `Variable` unless set); both refuse `value` and `referenceSchema`. A declared `Lookup`, as a parameter or as a collection item, needs its `referenceSchema` and is refused without one (a bare record id is a `Guid`). A mapping onto a `FileCollection` process parameter or onto the Process file element's `Files` input binds its file item too (a sub-process element's FileCollection input is not paired), and a single `File` target mapped from an item of a collection is refused. `get-guidance name=process-files` owns the binding rules and the refusals. A mapping onto an `Out` or `Internal` parameter is refused naming the direction, because the platform clears it on the next read. `describe-business-process` reports the callee as `subProcess.process` / `processUId` / `processCaption`, with `multiInstance`, an `inSync` flag whose `null` means the called process could not be read, and - on a multi-instance element only - a `multiInstanceOptions` block (`enabled`, `executionMode`, `ignoreErrors`, the five parameter names, and `calleeInSync`). On such an element `inSync` says nothing in EITHER direction - it compares the callee against the element's ROOT parameters, which there are the five service ones, so it is false whenever the callee declares anything and VACUOUSLY TRUE when the callee declares nothing - so read `calleeInSync` instead, the same one-directional test asked one level down where the contract actually lives. Discovery of WHICH processes may be called is `execute-esq` over `VwProcessLib`; `odata-read` does not work on that view. A `preconfiguredPage` element (the "Pre-configured page" element, which opens an EXISTING page and waits for a button on it) takes a `preconfiguredPage` block — `page` (a Freedom UI page by name), `buttons` (the completing buttons, read from `get-process-page-facts` and REQUIRED: an element with none can never finish), `dataSources` (each declares the element parameter that receives the id of the record the page saved), `performer` and `recommendation`. A button or data source the page does not offer is refused rather than stored, since neither resolves at run time and the step would simply never complete. An item of a button menu never completes the step either: naming one next to a button gets a warning, and naming menu items only is refused. Not to be confused with `openEditPage`, which shows a record's edit page; `get-guidance name=process-preconfigured-page` owns this block and `process-open-edit-page` owns the routing between the three page elements. An `approval` element takes an `approval` block — `purpose`, the approval `object` and the `recordId` under it (an OBJECT: one of `recordId` / `processParameter` / `sourceElement`+`sourceElementParameter`), `approver` (`{type: user|manager|role, employee?, role?}` — only the field that type uses; switching to or from `role` clears the other branch, while a user<->manager switch KEEPS the shared employee), `allowDelegation`, and the two notifications (`notifyApprover: {emailTemplate}` / `notifyAuthor: {emailTemplate, recipient: {value | processParameter}}`). The block is REFUSED on any element that is not the Approval user task, and three shapes an older server accepts and silently discards are refused instead of written: an approver the server would drop, a notification switched on with no email template, and an author notification with no recipient. Note this is the WRITE vocabulary; `describe-business-process` reports the same configuration FLAT (`approverType`, `approverEmployee`, a boolean `notifyApprover`), so a described block has to be translated before it is sent back. A `mappings[]` `value` on a **Lookup** parameter accepts a bare non-empty record Guid and stores it as the `ConstValue` the runtime reads; an already-composed `[#Lookup.{objectUId}.{recordId}#]` is DECODED to that bare id and stored the same way (ENG-96325, from CrtProcessBuilder 1.4.0.40), while any other non-Guid lookup `value` is rejected naming the bare-Guid route. The referenced record's NAME is resolved into the parameter's display value, which is what the designer renders, and describe reports it as `valueDisplay` beside the unchanged bare-Guid `value`. The same name resolution applies to a Lookup process parameter's DEFAULT set through `parameters[]` `value`; the macro decode does NOT — that is the mapping route only, and a macro in a `parameters[]` default is refused. A `mappings[]` `value` on a **Lookup** parameter accepts a bare non-empty record Guid and stores it as the `ConstValue` the runtime reads; an already-composed `[#Lookup.{objectUId}.{recordId}#]` is DECODED to that bare id and stored the same way (ENG-96325, from CrtProcessBuilder 1.4.0.40), while any other non-Guid lookup `value` is rejected naming the bare-Guid route. The referenced record's NAME is resolved into the parameter's display value, which is what the designer renders, and describe reports it as `valueDisplay` beside the unchanged bare-Guid `value`. The same name resolution applies to a Lookup process parameter's DEFAULT set through `parameters[]` `value`; the macro decode does NOT — that is the mapping route only, and a macro in a `parameters[]` default is refused. A `changeAccessRights` element takes an `accessRights` block — `object` (required; an object without `AdministratedByRecords` is refused: the element's runtime silently does nothing there and it has NO output parameters to say so), optional `considerTimeInFilter`, and `add`/`remove` permission entries ({operations:[read|edit|delete], level permit|delegate|restrict on add entries only — restrict is the platform Deny level and is DESTRUCTIVE: it downgrades an existing Allow row to Deny and, on a fresh insert, denies the two operations you did not name, grantee role|employee|selectedEmployees — role by name/id/macro checked against the role view, contact by id/macro checked to exist or any other formula verbatim (names deliberately not resolved), selectedEmployees by a Contact-rooted filter the runtime evaluates with record rights DISABLED}); a fourth grantee allRolesAndUsers takes no payload and is writable on a REMOVE entry only, at most one per collection - it strips EVERY rights row for its operations, the lock-a-record shape the shipped approval processes use, and is not interchangeable with a role entry. WHICH records is the element's record `filter`, mandatory in practice — with NO filter the runtime runs UNFILTERED and acts on EVERY record of the object (its query has record permissions disabled, so that is every row in the table, and nothing refuses or warns it); a filter carrying an `object` but NO conditions is the silent no-op instead, and is refused at build; `add`/`remove` both empty is the other no-op. Also carries the sendEmail element's `email` block (a custom-message body OR an existing email `template` with its `templateEntity` macro source, `messageSource`, recipients, mode, options, performer, and `attachments` - the files the email sends, one entry per attachment row, each naming ONE source: a process FileCollection or File parameter, an element's file output, or an `expression`) — same contract as the tool description. The buildable slice is startEvent/signalStart/endEvent/userTask/addData/changeAccessRights plus the exclusiveGateway and parallelGateway ELEMENTS (the dedicated `sendEmail`, `approval`, `openEditPage`, `preconfiguredPage`, `subProcess`, `scriptTask`, `fileProcessing`, `webService`, `sendChatMessage`, `callCreatioAi`, `timerStart` and `messageStart` tokens and the five intermediate event tokens `timerWait`, `signalWait`, `signalThrow`, `messageWait` and `messageThrow` included), joined by any of the three flow kinds; unsupported elements (inclusive and event-based gateways, event sub-processes, boundary events) are rejected with a clear message. A CONDITIONAL branch IS buildable here, declared where the flow is declared: `flows[].kind` = sequence|conditional|default with `flows[].condition` on a conditional one (ENG-91853, from CrtProcessBuilder 1.4.0.60). A condition REFERENCES A PARAMETER BY NAME on this path — `[#Amount#]` for a process parameter, `[#ElementName.ParameterName#]` for an element output — and the server expands each to its UId meta-path once everything exists; it has to, because on create those UIds are made by the same call. An unresolvable name is refused up front naming the flow, while `[#SysSettings.Code<Type>#]` and `[#Lookup.Schema.Record#]` pass through; an already-written meta-path must be spelled as the platform writes it (prefix optional) and name a column the record delivers, or it is refused. From CrtProcessBuilder 1.6.6.77 the MODIFY path expands names in a condition too. Declaration ORDER is branch precedence — sibling conditions are evaluated in the order the flows appear and the first true one wins — so `flows[]` is never re-sorted. No gateway ELEMENT is needed for a branch (the platform synthesizes one); building one is about the diagram reading clearly. A branch on an activity RESULT is built with `flows[].results` (from CrtProcessBuilder 1.6.2.23). Each flow also takes an optional `flows[].label` — the text the designer draws ON the connector (ENG-91853 follow-up; the member first shipped in CrtProcessBuilder 1.6.0.8, which is history, not a floor to quote at a caller - see below). Label the BRANCHES and leave an ordinary continuation bare: across the 1 710 shipped 7.8.0 schemas that contain flows, 84.9% of conditional flows carry a label (1 193 of 1 405) and 25.5% of default flows do (193 of 757), against 0.7% of plain sequence flows (50 of 7 599) - the default arm is the weaker of the two branch kinds and still worth labelling, being the one that carries no condition a reader could open, because without one a two-branch decision renders as two identical unlabelled arrows. Name the OUTCOME, not the condition. The label is NOT in the metadata — a flow's caption is a platform `LocalizableString`, stored in the schema's resources as `BaseElements.<FlowName>.Caption` — and a package that PREDATES the member DISCARDS the field silently, so clio reads the flows back after a successful build and warns about any label that is not what is drawn. That warning names no version, deliberately: convergence refuses any environment below the archive clio ships, so every reader is already above any floor a message could quote, and the reachable cause is a cut from a line that never carried the member rather than an older number. Top-level `isTracing: true` switches process tracing on after the save (CrtProcessBuilder 1.6.6.92; needs `CanManageSolution` on top of process design; get-guidance name=process-tracing owns the costs and the trace). From CrtProcessBuilder 1.6.6.136 the SERVER also refuses a payload carrying a key its contract does not declare (a typo, a wrong case, a key at the wrong level) and saves nothing, naming each key's path and the key meant (or, with no near match, the keys valid there). Fields copied from describe are grouped once per place: one a write takes elsewhere that carries a value (a `setElement` filter -> setFilter, flat approval fields -> `approver.type`, a parameter's or item's `sourceElement` -> a mapping, an element's bound `parameters` -> mappings) is refused with where to write it; a read-only one (`templateDisplay`, `sourceSchemaUId`, ...) is ignored and named in a warning on the saved result. clio's pre-send check above still answers first: on create it warns on element-level describe fields (`uid`, `position`, `size`, `buildType`) and forwards them, so the server ignores them with its own warning, while an element's `parameters` / `connections` and some block fields (`completionMode`, an email's `templateObject` and recipients' described fields, `subProcess.process`, `files.sourceColumn`) are refused before anything is sent; flows and process parameters are not walked by it. Where the server reports the check unavailable, the write goes ahead with a warning saying it was not checked (ENG-95244). A write that adds a `signalThrow` or renames one is refused unsaved with `errorCode` `signal-throw-confirmation-required` (CrtProcessBuilder 1.6.6.279+, ENG-92722): a throw reaches every run and signal start on the environment that waits for that name, so the tool sends `confirm-signal-throw: true` only after the user's yes to that signal's reach, asked before the call or after the refusal, never unasked or on a general go-ahead; a re-save of a process that already throws it, other edits and `messageThrow` need no consent. clio posts the consent member only when it is true and appends the server's `errorCode` to its refusal sentence.
- `modify-business-process` (`ReadOnly=false`, `Destructive=true`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — edits an EXISTING process (by `process-name` or `process-uid`) with an ordered operations array: addElement / removeElement / addFlow / removeFlow / **setFlow** / setFlowCondition / addParameter / addMapping / setParameter / removeParameter / setFilter / clearFilter / setSignal / setTimer / setElement / setConnections / clearConnections / addUsing / removeUsing / setMethods (`addUsing`/`removeUsing` add and remove a process-level using directive, `using: {namespace, alias?}`, and `setMethods` replaces the process methods, `methods` - empty clears; `setSignal` and `setElement` edit an existing element in place, preserving it and its flows: `setSignal` reconfigures a signalStart's record trigger and tracked-change columns, `setTimer` {elementName, timer} changes a timerStart's schedule in place (the schedule group is replaced as a whole when any of it is sent; `start`, `end`, `timeZone` and `repeatOnMisfire` change one by one; `setElement` with `timer` is refused with the pointer to `setTimer`; a kind change clears a window field it does not resend; as on create, save a timer only after the user confirms its schedule), `setElement` changes element-level fields such as `useBackgroundMode` on an element kind that offers it; `setConnections` and `clearConnections` bind and unbind the "Connected to" links of the Activity a user-task element creates — `setConnections` is an UPSERT keyed on `column`, so columns you do not list are left alone, and it is supported on six user tasks only). `setFlowCondition` (`source` + `target` naming an existing flow, plus a non-empty `condition`) turns that flow into a CONDITIONAL flow **in place** — same UId, same position — which matters because sibling branches off one element are evaluated in the order their flows were added and the FIRST true one is taken, and nothing else in the metadata encodes precedence. No gateway is needed or created: the platform synthesizes one for a conditional flow whose source is an activity. The condition is validated before anything is written (bool result required — an int is refused, the interpreted engine does not coerce; every `[#…#]` parameter reference must resolve in that process; from CrtProcessBuilder 1.6.6.77 it may name a parameter as on create - `[#Amount#]`, `[#Read.ResultEntity.Column#]` - and a hand-written UId meta-path must be spelled exactly as the platform writes it, prefix optional, on a column the read loads), an EMPTY condition is refused because the platform stores one as the literal `true`, and a condition on a default branch is refused. The clear-condition operation is `setFlow` with `kind:"sequence"` (off a GATEWAY that becomes `default`, or is refused when the gateway already has one), which re-kinds in place — same UId, same position, and a NAME re-derived from the new kind when the old one was toolkit-generated, so a swapped branch stops being named for the role it no longer has; a designer-authored name is left alone — and REFUSES the one edit that reshapes the process silently: dropping the LAST conditional flow off an element that still has other outgoing flows. `removeFlow` + `addFlow` is guarded by nothing and is NOT a substitute: if it was the last conditional flow off that element the platform stops synthesizing the gateway and EVERY outgoing flow is then taken — a parallel split that `describe` reports as `kind:"sequence"` on both, reading exactly like a cleared condition, and although gateway ELEMENTS are buildable from 1.4.0.58, re-adding one does not put the branch back - the flow's position in the collection is its evaluation order, and a removed-and-re-added flow lands last. The replacement also lands LAST — since precedence is insertion order, a different sibling branch starts running. To CHANGE a condition call `setFlowCondition` again; to make a branch always taken set its condition to `true`. `addFlow` and `setFlow` also take an optional `label`. On `setFlow` its three states differ and the difference is load-bearing: OMITTED keeps the label the flow has — a modify normally lands on a designer-authored process where 84.9% of conditional flows already carry one, so reading an omitted label as "clear" would erase a human's wording in the common case — an EMPTY string clears it, and text replaces it. Since `kind` is mandatory on `setFlow`, relabelling alone means passing the kind the flow ALREADY has: a no-op for the kind that still applies the label. `describe-business-process` reports each flow's `label`, which is the only way to learn a designer's label exists at all. A build's or a modify's `mappings[].expression` is a FORMULA and is validated server-side from `CrtProcessBuilder` 1.4.0.0 (this clio requires 1.6.6.299): one line, result must fit the target's declared type, every `[#…#]` reference must resolve in that process, and a parameter is referenced by UId meta-path, never by name - from 1.6.6.77 spelled exactly as the platform writes it, prefix optional, on a column the read loads. `setFlowCondition` itself also ships from `CrtProcessBuilder` 1.4.0.0, so the floor is not about either feature ARRIVING — it is about the individual refusals these descriptions promise, each measured against the archive it first appears in: 1.4.0.0 and .1 validate against a rule that disagrees with the platform's own pre-save gate and .2 is the first to agree, then the activity-result guard and the unrecognised-family refusal on a new condition arrive in .32 the platform-grammar element segment in .35, and the element-retarget refusal named further down still had a fail-open hole - a failed element walk degraded to a top-level scan and let the retarget proceed - until .37. So the thresholds are per-refusal, not one cliff: below .32 a `setFlowCondition` on a result-driven branch is stored and then ignored at run time rather than refused. The floor moved past .37 twice since: .41 is where the package stopped validating formulas a second time and the platform's own pre-save gate became the only one, .42 corrected the message rewrite that replaced it, and .44 is the first archive carrying that AND the ENG-96325 lookup-constant input contract - and .44 was the lowest version at which every refusal these descriptions promise happens AND says what they say it says. ENG-91853 raised it again to **1.6.0.3**, a CAPABILITY floor rather than a message one, ENG-95986 moved it to **1.6.2.1**, ENG-99856 to **1.6.6.14** for the multi-instance Sub-process block, ENG-92711 to **1.6.6.30** for the Script task and the process-level usings and methods, ENG-91844 to **1.6.6.40** for `sourceColumn` / `elementParameter.column`, ENG-102114 to **1.6.6.77** for modify-path condition names and the hand-written meta-path check (an older server stores a modify-path name verbatim and saves a meta path on an unread column green), ENG-102111 to **1.6.6.92** for process tracing (an older server refuses `setTracing` as an unknown operation, and create's `isTracing` is discarded with success), ENG-95984 to **1.6.6.99** for the `File` / `FileCollection` types and the two-level collection binder (an older server refuses `File` loudly but binds only the level a collection mapping names, with success), ENG-96505 to **1.6.6.103** for the `fileProcessing` element, Object attachments variant (an older server refuses `type: fileProcessing` loudly, and a `setElement` carrying ONLY a `fileProcessing` block loudly too - "specifies no field to change" - but drops the block in silence, with success, beside another field; and a generic `userTask` naming `ObjectFileProcessingUserTask` builds there an element with no file source that saves without error; the element first ships in 1.6.6.100; from 1.6.6.101 it is written in the classic designer's stored form and `describe-business-process` decodes the record's `[#Lookup#]` formula back to `{value, display}`, and 1.6.6.103 also refuses moving the source or the target to another object while `CreatedObjectFileIds` is read), and ENG-96506 to **1.6.6.109** for its Generated report and Process parameter variants (an older server refuses the `report` and `files` groups loudly, but still builds a generic `userTask` naming `ReportFileProcessingUserTask` or `ProcessFileProcessingUserTask` with no printable or files, which saves green and fails at run time, and describes it as a generic user task), ENG-103162 to **1.6.6.119** for `itemProperties`, the declared item shape of a Collection (an older server drops the member as an unknown key and saves a shapeless collection with success), and ENG-95985 to **1.6.6.127** for `email.attachments` (an older server drops the member and saves a Send email element with no attachment row, with success), and ENG-105549 to **1.6.6.140** for a TIGHTENED refusal rather than a new member (the attachment-source walk behind the unscoped-files refusal follows a map path as both platform readers do; a security-character change takes a literal), and ENG-92710 to **1.6.6.150** for the `webService` element type and block (an older server refuses both as unknown, in a message that does not say the package is behind), then ENG-103990 to **1.6.6.153** for `mergeFrom` on `addParameter` / `setParameter` (an older server from 1.6.6.136 refuses it LOUDLY as an undeclared key rather than dropping it, so the raise buys the up-front refusal that names the update), then ENG-105557 to **1.6.6.162** for `values` on a filter condition (the same reason: a 1.6.6.153 server refuses the undeclared key without saying an update cures it), then ENG-96034 to **1.6.6.186** for the `sendChatMessage` element type and `chatMessage` block (the same reason), then ENG-91849 to **1.6.6.187** for the `timerStart` element type, `timer` block and `setTimer` operation (the same reason), then ENG-108506 to **1.6.6.268** for the `callCreatioAi` element type and `creatioAi` block (the same reason), then ENG-92722 to **1.6.6.274** for the five intermediate event element types and blocks (the same reason), to **1.6.6.275** for `setElement`'s `elementUpdate.caption` (the same reason; create moves with it to keep one floor), to **1.6.6.276** for the intermediate-event review fixes (a duplicate message name refused across every level, a dropped record-wait filter reported), to **1.6.6.277** for their review minors (a top-level message start no longer blocks a wait of its name, inner flows report branchesOnActivityResult) to **1.6.6.278** for the empty `timerWait` read-back (a timer with no wait of its own reads back as `{}` and replays, where an older server reads back a zero wait it then refuses) to **1.6.6.279** for the write confirmations (`confirm-signal-throw`, `confirm-running-instances`, `errorCode`), to **1.6.6.280** for their texts (an uncounted removal refused, both questions in one refusal, the update-clio sentence) and to **1.6.6.281** for the reworded refusals (the throw question names the signal's reach, the combined refusal says what each decline leads to, a removal on a schema with no `SysSchema.Id` refused as uncounted) to **1.6.6.282** for the narrowed near matches (no "did you mean signalstart" for a custom-signal start token, and an unbuildable kind is offered only candidates of its own kind), to **1.6.6.283** for the required confirmation gates and their texts (a declined throw is dropped, the stranded runs are named, several throws are asked about together), to **1.6.6.284** for the uncounted-runs wording (the running-instances refusal also says when the runs could not be counted), to **1.6.6.287** for the retest fixes (the throw question counts the processes that start on the signal, the running-instances refusal reminds that a stranded run must be cancelled, the terminate notice also covers a throw inside its own inner join, a custom-signal start is refused as not buildable), to **1.6.6.288** for the custom-signal narrowing (only a signal start whose block names no record is refused as a custom-signal start; a wait, a throw or a record start gets the ordinary key refusal), to **1.6.6.289** for the start-count lower bound (when a run check fails, the throw question says 'at least N' processes start on the signal, or leaves the start count out when N is 0), to **1.6.6.290** for the full review round (the lower bound also when a name has more than 50 versions or a missing version could not be confirmed, and "'signal' is read by setSignal only" on other operations) and to **1.6.6.299** for the message start — the same silent-discard shape for every raise before 1.6.6.140, an older server accepting `subProcess.multiInstanceOptions`, ignoring it and answering success — but be exact about which archive buys what: `flows[].kind` and the two gateway element tokens arrive in **.58**, which accepts them, and what **.60** adds is the by-name condition expansion. Below .60 a build-path `flows[].condition` can only reference a system setting, so an agent following these descriptions is silently limited to 3% of the conditions people write. From 1.6.6.40 the expansion also names a COLUMN of a read record (`[#Read.ResultEntity.Column#]`, the third `[EntityColumn]` segment - the shape of 242 of the 487 element-output conditions in the shipped product). `setElement` also takes `elementUpdate.readData` — a partial in-place update of a readData element (omitted fields keep their values; `columns: []` resets to all columns) with two refusals: a mode change, which is a real conversion and not remove+recreate, is refused while any other parameter still maps from the element, and a `source` retarget is refused while any other parameter still maps from the element (the refusal names each dependent); a retarget that proceeds clears the columns, sort and old-entity filter. `setElement` likewise takes `elementUpdate.changeData` — partial in-place update of a Modify data element (omitted `source` keeps the target; a supplied `values` array replaces the whole assignment set; a source retarget REQUIRES `values` for the new entity in the same update — the server refuses a values-less retarget, the cleared element would be silently skipped by the runtime; the same refusal covers a values-less update on an element with no stored values, and a retarget is refused while another parameter still maps from the element; on ANY target change (first configuration included) the stored filter clears unless it already targets the incoming object). `setElement` likewise takes `elementUpdate.deleteData` — partial in-place update of a Delete data element (omitted `source` keeps the target; a retarget is refused while another parameter still maps from the element; on ANY target change, first configuration included, the stored filter clears unless it already targets the incoming object, and an element left without a filter deletes nothing and fails at run time). Atomic: any failed operation aborts the whole edit (nothing is saved; the one exception is a `setTracing` that fails after the save, whose error says the edit WAS saved) - and the refusal reports `failedOperationIndex`, the zero-based index of the operation to blame, when ONE operation is: a whole-schema refusal (the pre-save gate, now the common failure) reports none, so an absent index means no single operation is at fault rather than operation 0. `appliedOperations` counts completions only and is never an index. Removals are not structurally validated and an edit with addElement / removeElement / addFlow / removeFlow / setFlow re-lays-out the whole diagram (from CrtProcessBuilder 1.6.6.125 no other edit does); re-sending addMapping overwrites a binding in place (there is no removeMapping/clear op). A data element's object is the exception (ENG-102113): Add/Delete data `EntitySchemaId`, Add data `FilterEntitySchemaId` and Modify data `EntitySchemaUId` are schema-registry Lookups holding the object's schema UId (what describe reports), never the registry row Id, and `addMapping` only keeps the object the element already holds - setting or changing it is `setElement.<block>`. An `addMapping` `value` on a **Lookup** parameter accepts a bare non-empty record Guid and stores it as the `ConstValue` the runtime actually reads, and from 1.4.0.40 (ENG-96325) also resolves the referenced record's NAME into the parameter's display value, which is what the DESIGNER renders - so a lookup constant shows a word instead of a raw Guid; nothing about the input contract changed (the route ships from CrtProcessBuilder 1.3.1.1, ENG-91846 — this is how `ActivityCategory` gets a category whose allowed-results list survives; a current clio additionally refuses, up front, any environment below the version it NEEDS — the [RequiresPackage] floor, whose message names that one version — and, when that floor is below what clio bundles, the convergence check refuses the gap instead, naming both, while an older clio surfaces the old package's `[#Lookup…#]`-macro rejection — either refusal signals a stale environment, not an unsettable parameter); a non-Guid lookup `value` is still rejected, with a message that leads with the bare-Guid route and keeps the `[#Lookup…#]` expression form as the named fallback, and `Guid.Empty` is rejected as referencing no record, and a Guid that exists in NO record of the parameter's reference object is rejected naming that object — a role id cannot be stored into the Contact-typed `OwnerId`. `setElement` likewise takes `elementUpdate.performer` and `addElement` a top-level `performer` ({type:user|manager|role, contact?, role?, showPage?}) — WHO performs a Perform task: `role` is the honest team assignment (the created Activity carries the role in its own `OwnerRole` column with an EMPTY owner; every user of the role sees and takes it), `manager` resolves the contact's manager at RUN time (process error when none exists), `showPage` omitted defaults to false for manager/role (designer parity). The role is checked to EXIST on both routes (name or id) against the platform's role view — the set the designer's own picker offers — so an arbitrary Guid or a user's SysAdminUnit id is refused rather than written into `OwnerRole`, which does not control integrity. REFUSED on every other element kind — the retired `CallUserTask` by name (its runtime ignores the assignment options), a Send email element toward its own `email.performer`. Also carries the sendEmail element's `email` block (a custom-message body OR an existing email `template` with its `templateEntity` macro source, `messageSource`, recipients, mode, options, performer, and `attachments`, whose replace rule is: a sent list REPLACES all of the element's attachment rows, keeping a row as stored (same UIds) only when its STORED binding is exactly what one of the list's entries would write - a row the list names in another stored shape, a designer-made one for instance, is rebuilt with new UIds; an omitted `attachments` keeps them; `[]` removes them all) — same contract as the tool description. A build's or a modify's `mappings[].expression` is a FORMULA and is validated server-side from `CrtProcessBuilder` 1.4.0.0 (this clio requires 1.6.6.299): one line, result must fit the target's declared type, every `[#…#]` reference must resolve in that process, and a parameter is referenced by UId meta-path, never by name - from 1.6.6.77 spelled exactly as the platform writes it, prefix optional, on a column the read loads. `setElement` also takes `elementUpdate.openEditPage` — a partial in-place update of an Open edit page element (omitted fields keep their values; `defaultValues: []` empties the pre-filled set), whose object-bound fields resolve against the object the element already STORES, so a partial update needs no `page`. Two refusals guard a destructive change: an `editMode` switch, or a `page` retarget to another OBJECT, requires the new mode's payload in the same update (`defaultValues` for add, `recordId` for edit) because the switch clears the branch being left; and an object-changing retarget is refused while object-bound configuration is stored — a stored `resultsByColumn` column must be replaced in the same update, and stored completion conditions cleared with `clearFilter` first, since `setElement` carries no filter field. `setElement` likewise takes `elementUpdate.approval` and `addElement` a top-level `approval` — the same block and the same three refusals as the create bullet above; an omitted field keeps its stored value, and a supplied approver writes the type and clears the OTHER BRANCH's field, while a user<->manager switch keeps the shared employee. `setElement` likewise takes `elementUpdate.preconfiguredPage` and `addElement` a top-level `preconfiguredPage` — the same block as the create bullet, where every field is optional and an omitted `buttons` or `dataSources` means LEAVE THEM ALONE, never "the page has none". `setElement` likewise takes `elementUpdate.fileProcessing` and `addElement` a top-level `fileProcessing` - the same block, applied in place; the stored variant is fixed, so another group or `source` is refused, as the designer changes the file source only by replacing the element (ENG-96505). Changing `page` to another Freedom UI page REQUIRES `buttons`, and REQUIRES `dataSources` whenever the element carries any: the page change reconciles them, removing and reporting the ones the call does not re-declare and refusing while another parameter still maps from one (from CrtProcessBuilder 1.6.0.1 — an older server carries the previous page's data source onto the new page instead, and the step can then never complete). Changing `page` to a Classic UI page is refused. `setElement` likewise takes `elementUpdate.accessRights` — partial in-place update of a Change access rights element (omitted fields keep their values; a supplied `add`/`remove` REPLACES that whole collection and removes its previous grantee parameters — replace is the only way to remove an entry — `[]` clears it, though clearing BOTH leaves an element that builds and runs green while changing nothing; an omitted `object` keeps the target, required when none is stored, and a present-but-blank one is refused; on ANY object change (first configuration included) the stored record filter clears unless it already targets the incoming object). Atomic: any failed operation aborts the whole edit (nothing is saved; the one exception is a `setTracing` that fails after the save, whose error says the edit WAS saved). An `addMapping` `value` on a **Lookup** parameter accepts a bare non-empty record Guid and stores it as the `ConstValue` the runtime actually reads (the route ships from CrtProcessBuilder 1.3.1.1, ENG-91846 — this is how `ActivityCategory` gets a category whose allowed-results list survives; a current clio additionally refuses any environment older than the version it bundles, up front via the convergence check naming both versions, while an older clio surfaces the old package's `[#Lookup…#]`-macro rejection — either refusal signals a stale environment, not an unsettable parameter); an already-composed `[#Lookup.{objectUId}.{recordId}#]` is DECODED back to that bare record id and stored as the same ConstValue, so a value echoed from describe re-submits unchanged (ENG-96325, from 1.4.0.40) — any OTHER non-Guid lookup `value` is still rejected, with a message that leads with the bare-Guid route and keeps the `[#Lookup…#]` expression form as the named fallback, and `Guid.Empty` is rejected as referencing no record, and a Guid that exists in NO record of the parameter's reference object is rejected naming that object — a role id cannot be stored into the Contact-typed `OwnerId`. From 1.4.0.40 the server also resolves the referenced record's NAME into the parameter's display value, which is what the DESIGNER renders — so a lookup constant shows a word instead of a raw Guid; nothing about the input contract changed. `setTracing` (`enabled`: true|false, required) switches process tracing on the version family's ROOT, after the save, and needs `CanManageSolution` on top of process design; a batch of only `setTracing` opens no design session and saves nothing (get-guidance name=process-tracing). From CrtProcessBuilder 1.6.6.136 the SERVER also refuses a payload carrying a key its contract does not declare (a typo, a wrong case, a key at the wrong level) and saves nothing, naming each key's path and the key meant (or, with no near match, the keys valid there). Fields copied from describe are grouped once per place: one a write takes elsewhere that carries a value (a `setElement` filter -> setFilter, flat approval fields -> `approver.type`, a parameter's or item's `sourceElement` -> a mapping, an element's bound `parameters` -> mappings) is refused with where to write it; a read-only one (`templateDisplay`, `sourceSchemaUId`, ...) is ignored and named in a warning on the saved result. clio's pre-send check above still answers first and is stricter: in a `setElement` it refuses a whole described element's fields (`uid`, `position`, `parameters`, `connections`) and `completionMode` before anything is sent, so only a described readData-family, webService, chatMessage or creatioAi block reaches the server's ignore-with-warning path; email, subProcess, openEditPage and fileProcessing blocks can carry describe fields clio refuses too. `addElement` and `setElement` take the `chatMessage` block of a `sendChatMessage` element (`SendChatMessageUserTask` on a generic `userTask` is refused): on `setElement` an omitted member is kept, `columnValues: []` clears the column values, and a switch to `messageSource: "custom"` must carry the new `message`. `addElement` and `setElement` take the `creatioAi` block of a `callCreatioAi` element (`ExecuteIntentUserTask` on a generic `userTask` is refused): on `setElement` another `agent` retargets the element and re-syncs its parameters (refused while another element reads a parameter the switch removes or retypes); `resync: true`, or the same `agent` sent back on a drifted element, re-syncs with the same Sub-agent under that guard; to avoid that refusal send `files` alone - the incidental re-sync then runs only if nothing reads what it removes or retypes, and is otherwise skipped with a notice. `files` replaces the slots (`[]` removes them all, omitted keeps them); a `files` entry with no source member (an empty slot, or a designer formula on the collection) is refused; to keep such slots omit `files` - a list without that entry removes the slot (refused while something reads that slot - then omit `files`), so tell the user first; `setFlowResults` takes its status codes. `setElement` takes `elementUpdate.caption` (CrtProcessBuilder 1.6.6.275, ENG-92722): the caption is renamed in place in the caller's language, keeping the code name, the UId and parked runs; it is stored trimmed with the characters an XML attribute cannot hold removed, the same caption sent back is no change, and text empty after that filter is refused. Only a top-level element is reachable. `addElement` and `setElement` take the five intermediate event blocks (`timerWait`, `signalWait`, `signalThrow`, `messageWait`, `messageThrow`): `setSignal` and `setTimer` serve the start events only and point a wait at `setElement`, `setFilter` / `clearFilter` set a record `signalWait`'s filter, and a NEW conditional or default flow off an intermediate event is refused (ENG-92722). Both also take the `messageStart` block, and `setElement` renames the message in place (ENG-92720). `addElement` and `setElement` take the `webService` block as well: on `setElement` an omitted member is kept, `method` alone switches to another method of the same service, another `service` without `method` is refused with that service's methods, and `timeoutSeconds: 0` / `ignoreErrors: false` clear the stored value; a described `webService` block re-applies unchanged, its describe-only `serviceUId`, `serviceResolved`, `methodResolved`, `issues` and `parameters` drawing warnings only - except a fractional `timeoutSeconds` (a timeout stored in milliseconds), which clio refuses before sending (leave it out on `setElement` to keep the stored value, or send whole seconds), a block with no `service` (the stored service no longer resolves), which needs a registered service named again, and a block of `service` alone, which the server refuses as changing nothing (ENG-92710). Where the server reports the check unavailable, the write goes ahead with a warning saying it was not checked (ENG-95244). The direction rule of `create-business-process` applies to the parameters this request creates (ENG-105558, CrtProcessBuilder 1.6.6.172); a pre-existing `Variable` parameter the request makes an element fill (a mapping onto it, or a Formula element whose result target the request sets) keeps `Variable`, and its advice is worded as a report that asks for its callers first, since changing the direction clears a calling Sub-process element's mapping on that caller's next synchronization. A write that adds a `signalThrow` or renames one is refused unsaved with `errorCode` `signal-throw-confirmation-required` (CrtProcessBuilder 1.6.6.279+, ENG-92722): a throw reaches every run and signal start on the environment that waits for that name, so the tool sends `confirm-signal-throw: true` only after the user's yes to that signal's reach, asked before the call or after the refusal, never unasked or on a general go-ahead; a re-save of a process that already throws it, other edits and `messageThrow` need no consent. clio posts the consent member only when it is true and appends the server's `errorCode` to its refusal sentence. An in-place edit that removes a timer, signal or message wait (removal, or replacement under a new code) while runs of that version are running is refused unsaved with `errorCode` `running-instances-confirmation-required`: a run stopped at a removed wait never continues, so the tool sends `confirm-running-instances: true` only after the user said yes to the refusal's running-instances question, whether it counted the runs or could not count them (the caller cannot count them, so this is asked on the refusal), never unasked or on a general go-ahead, or the edit goes to `modify-business-process-as-new-version`, which leaves the running instances on the old version and takes no such consent. From 1.6.6.280 a removal whose running instances cannot be counted is refused with the same code; an edit that needs both answers is refused once with both questions and `signal-throw-confirmation-required`; and every such refusal ends with a sentence telling an agent whose clio lacks the argument, or that got the same refusal back after sending it, to update clio.
- `modify-business-process-as-new-version` (`ReadOnly=false`, `Destructive=false`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — applies the SAME operations array as `modify-business-process` to a CLONE of the source (by `process-name` or `process-uid`) and saves that clone as a new version of it. What the product's designer calls “Save new version” (Ctrl+Alt+N), against `modify-business-process`'s “Save current version”. `Destructive=false` is literal: the source version is never opened, saved or activated, and what the environment EXECUTES is unchanged when the call returns. Optional `package-name` chooses the target package — omitted, the version goes to the SOURCE's package, always: there is no design-package fallback, so a source in a package that refuses edits is refused rather than redirected. A version does NOT inherit the root's package, and cross-package families are normal. From CrtProcessBuilder 1.6.6.306 the answer carries a warning when the target package does not depend, at any depth, on the package of the source or of the family root: such a version can save, compile and then fail in a data step, so the user decides about `add-package-dependency` or another package before the version is run or activated. An omitted or empty `operations` array is legal and takes a plain snapshot of the source, which is how an agent takes a restore point before editing in place. Reports the created version's schema UId, the name the PLATFORM composed (root + package + number — not predictable or choosable), the number the platform allocated, `isActiveVersion:false`, the FLAT family root UId (a version of a version still points at the root) and the applied-operation count. The number and the flag are reported only when the environment reported them: an omitted number is ABSENT rather than 0 (0 means family ROOT here), and an omitted flag yields a neutral 'the environment did not report which version is actual' rather than the claim that the source still runs. Atomic: any failed operation aborts the call, and a failure before the save leaves nothing behind. A save that FAILS on a family with timer starts drops the family's timer jobs (they are keyed per family); the package re-registers the ACTIVE version's, so a timer whose start lies in the past may run once right away, and the error says so - `Destructive=false` stays, because that run belongs to a schedule already approved and running. Activation is a separate, explicit gesture (`set-active-business-process-version`) — the product itself asks before making a new version actual, so an agent must not activate on its own initiative. A version can never be DELETED: the platform has no such operation, so every version created is permanent. Requires CrtProcessBuilder 1.6.6.299 or newer — the operation first ships in 1.6.1.0, the floor moved to 1.6.2.1 with ENG-95986, to 1.6.6.14 with ENG-99856, to 1.6.6.30 with ENG-92711, to 1.6.6.40 with ENG-91844, to 1.6.6.77 with ENG-102114, to 1.6.6.92 with ENG-102111, to 1.6.6.99 with ENG-95984, to 1.6.6.103 with ENG-96505, to 1.6.6.109 with ENG-96506, to 1.6.6.119 with ENG-103162 and to 1.6.6.127 with ENG-95985 (and to 1.6.6.140 with ENG-105549, for the tightened unscoped-files refusal, a security-character change, and to 1.6.6.150 with ENG-92710, for the webService block, then to 1.6.6.153 with ENG-103990 for `mergeFrom` and to 1.6.6.162 with ENG-105557 for filter `values`, which an older server from 1.6.6.136 refuses loudly as an undeclared key - the raise names the update up front - and to 1.6.6.186 with ENG-96034 for the `chatMessage` block and to 1.6.6.187 with ENG-91849 for the `timer` block and `setTimer` and to 1.6.6.268 with ENG-108506 for the `creatioAi` block and to 1.6.6.274 with ENG-92722 for the intermediate event blocks, to 1.6.6.275 for `elementUpdate.caption`, to 1.6.6.276 for the intermediate-event review fixes (a duplicate message name refused across every level, a dropped record-wait filter reported), to 1.6.6.277 for their review minors (a top-level message start no longer blocks a wait of its name, inner flows report branchesOnActivityResult) to 1.6.6.278 for the empty `timerWait` read-back, to 1.6.6.279 for the write confirmations, to 1.6.6.280 for their texts and to 1.6.6.281 for the reworded refusals, to 1.6.6.282 for the narrowed near matches, to 1.6.6.283 for the required confirmation gates, to 1.6.6.284 for the uncounted-runs wording, to 1.6.6.287 for the retest fixes, to 1.6.6.288 for the custom-signal narrowing, to 1.6.6.289 for the start-count lower bound, to 1.6.6.290 for the full review round and to 1.6.6.299 for the message start, for the same reasons), each time before that because the operations vocabulary grew a member an older server silently discards while answering success — the Send email template members (`email.messageSource`/`template`/`templateEntity`) then `subProcess.multiInstanceOptions`, then a `scriptTask` block riding a `setElement`, then `sourceColumn` / `elementParameter.column`, then modify-path condition names and the meta-path check, then the `File` types and the two-level collection binder, then a `fileProcessing` block riding a `setElement` beside another field, then that block's `report` and `files` groups (refused loudly by an older server, whose generic route still builds the two tasks unconfigured) — and this route runs no read-back to notice; an older package is refused up front by the package gate rather than answering the route with a 404. A batch made ONLY of `setTracing` is refused and creates nothing (a version for a switch would be permanent); send it to `modify-business-process`. Beside real edits `setTracing` switches tracing for the WHOLE family at once, the running version included - the one live effect of this `Destructive=false` tool, so the caller tells the user first. From CrtProcessBuilder 1.6.6.136 the SERVER also refuses a payload carrying a key its contract does not declare (a typo, a wrong case, a key at the wrong level) and saves nothing, naming each key's path and the key meant (or, with no near match, the keys valid there). Fields copied from describe are grouped once per place: one a write takes elsewhere that carries a value (a `setElement` filter -> setFilter, flat approval fields -> `approver.type`, a parameter's or item's `sourceElement` -> a mapping, an element's bound `parameters` -> mappings) is refused with where to write it; a read-only one (`templateDisplay`, `sourceSchemaUId`, ...) is ignored and named in a warning on the saved result. clio's pre-send check above still answers first and is stricter: in a `setElement` it refuses a whole described element's fields (`uid`, `position`, `parameters`, `connections`) and `completionMode` before anything is sent, so only a described readData-family, webService, chatMessage or creatioAi block reaches the server's ignore-with-warning path; email, subProcess, openEditPage and fileProcessing blocks can carry describe fields clio refuses too. Where the server reports the check unavailable, the write goes ahead with a warning saying it was not checked (ENG-95244). A write that adds a `signalThrow` or renames one is refused unsaved with `errorCode` `signal-throw-confirmation-required` (CrtProcessBuilder 1.6.6.279+, ENG-92722): a throw reaches every run and signal start on the environment that waits for that name, so the tool sends `confirm-signal-throw: true` only after the user's yes to that signal's reach, asked before the call or after the refusal, never unasked or on a general go-ahead; a re-save of a process that already throws it, other edits and `messageThrow` need no consent. clio posts the consent member only when it is true and appends the server's `errorCode` to its refusal sentence.
- `set-active-business-process-version` (`ReadOnly=false`, `Destructive=true`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — makes one member of a process version family the ACTUAL one (by `version-name` or `version-uid`; ANY member is a valid target, the family ROOT included — activating the root is how you go back to the original, and the platform accepts it). The rollback gesture: point the environment at whichever member should run. `Destructive=true` because it changes what the whole environment executes — the highest-blast-radius write in this surface; `Idempotent=true` because activating the same version twice lands in the same state, so a caller that cannot tell whether its first call landed may repeat it. Being destructive it is EXCLUDED from the 120 s read-response deadline by construction (`McpReadDeadlineGate.IsRetrySafe` is `!destructive && …`), which covers reads only and never a server write. **Reaches NEW process instances only**: instances already running stay on the version they started with and finish on it — activation never migrates them, so a long-lived process keeps executing the old graph afterwards and that is correct. **Deletes nothing**: no operation anywhere deletes a version, so rollback means activating an earlier one, never removing the newer one. The result is READ BACK after the write rather than echoed, because the platform logs and SWALLOWS a failure to deactivate a sibling — a plain success could otherwise leave two members flagged active with package order deciding which runs; a mismatch FAILS and names the version the environment really reports as actual, and remaining active siblings are counted in the message. A SUCCESS that still reports siblings active, or that names a different member as actual, comes back as exit 0 with a WARNING rather than a failure — the write took effect, so it must not be retried; read the family back with `describe-business-process` before reporting a rollback as done. A member in a READ-ONLY package keeps its active flag, because the platform does not change a schema of such a package: the call succeeds with a warning that names the version that runs, and is not retried. Activation also re-saves every member of the family in one transaction, reported as a warning. Creating a version and making it actual are separate questions and the product's own designer asks before the second, so an agent must not call this on its own initiative after `modify-business-process-as-new-version`. Requires CrtProcessBuilder 1.6.1.0 or newer — the version the operation first ships in; an older package is refused up front by the package gate rather than answering the route with a 404.
- `set-business-process-enabled` (`ReadOnly=false`, `Destructive=true`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**, CLI verb of the same name) — enables or disables a business process with its whole version family (by `process-name` or `process-uid`, any member; `enabled`), through the platform operation the Process Library uses. ASK FIRST in both directions. Disabling stops starts by hand, by a signal and by a timer and removes the start timers from the schedule; an enabled process that calls it as a sub-process still runs it, and no running instance is cancelled; enabling lets signals and timers start the process unattended. Sends nothing when the state already matches; after a write the state is read back and a mismatch fails. Needs no clio package; needs `CanManageProcessDesign`.
- `create-dynamic-case` (`ReadOnly=false`, `Destructive=true`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — creates a minimal dynamic case (DCM) for an object from one of its lookup columns: one stage per lookup value, every stage reachable from every other, enabled and active, written into `package-name` together with its `SysDcmSettings` and `SysDcmSchemaInSettings` rows and their package-data bindings, and appends the `crt.EntityStageProgressBar` to the object's Freedom UI record page (in that page's design package). Required: `environment-name`, `package-name`, `entity-schema-name`, `stage-column-name`. Optional: `stages` (an array of `{value}` naming 2 to 20 lookup values in order by Id or exact display value - a value left out is not a stage of the case, and the server notes which; bare strings and a JSON string are accepted; an item may add `group` (the parent stage's lookup value, a stage of the list in no group itself) and `successful` (false ends the case unsuccessfully, final group only), any other item key is refused as `unknown-keys`, and a `steps` member too, with a message that sends the agent to `modify-dynamic-case`: a case is built without steps), `filter` (`{column, values}` or `{column, empty: true}`, an object or a JSON string holding one: the case starts only for records whose lookup column `column` holds one of `values` (Ids or exact display values), or is empty; several cases on one object are split by one such column, never share a value (`filter-overlap`) and need the edit right on `SysDcmSettings`, since the first one sets the column on the settings row; an undeclared key is `unknown-keys`, a missing column or neither / both of `values` and `empty` is `invalid-request`), `deactivate-unfiltered` (with `filter` only; disables the object's enabled cases without a filter, as the case designer does, instead of refusing `unfiltered-case-exists` - its description tells the agent to leave it out unless the user agreed: new records then start only the filtered cases, and the disabled case's running cases are cancelled at their record's next status change (measured: the record then starts the filtered case its value fits, or none); the result names the disabled cases in `deactivatedCases`), `order-column`, `name`, `caption`, `add-progress-bar` (default true), `save-on-change` (default false: the bar keeps its own default, a stage click only sets the field and the user saves; true makes a click save the record at once; the result's `page.saveOnChange` names the mode planned, also when the bar could not be written; a value that cannot apply is reported in a note instead: a bar already on the page keeps its own mode, and `add-progress-bar: false` adds no bar), `page-schema-name` (required for an object that opens a page per record type), `add-package-dependencies` (default true; false turns a missing dependency into the server's `dependencies-missing` refusal), `dry-run`. One call runs a validate pass (`ProcessDesignService.BuildCase` with `validateOnly`), resolves the record page (the `RelatedPage` add-on, read in the case package and, while that cannot reach the object yet, in the missing dependency packages; then the `SysModuleEdit` card), checks the merged page and runs an append DRY RUN of the exact fragment, all before any write; only then it adds the missing package dependencies, runs the build pass (dependencies it added are removed again when the build does not create the case, and kept as `kept-for-leftovers` when the server reports leftovers that still need them) and appends the bar. An equivalent enabled case (same stages, groups and filter) answers `already-present` and writes nothing to it, which is what `Idempotent=true` means here; another enabled case without a filter is `case-exists` for a build without one, and the tool's description sends the agent to `modify-dynamic-case` to change it; a build next to filtered cases needs a filter (`filter-required`). The result document carries `outcome` (`planned`, `created`, `created-page-skipped`, `created-page-failed`, `already-present`, `refused`, `failed-rolled-back`, `failed-leftover`, `unknown`), a stable `errorCode` on a refusal, the describe-shaped `case` block with `designerUrl`, `settings`, `dependencies`, `page` (with `fragment`, and the exact `update-page` call in `page.retry` when the bar could not be added and the case was kept) and per-artifact `obligations` (`dcm`, `settings-data`, `page`: no compile, no restart, reload open pages; plus `package-dependencies` with a compile when the dependency save answered `CompilationRequired`, also reported as `dependencies.compilationRequired`). The page write pins the editable schema's checksum read at plan time, so a designer save in between is refused rather than merged over (when a replacing schema exists at plan time; with none, nothing is pinned). Only a 404 to the validate pass is `process-builder-without-build-case`; any other answer that is not the result envelope is `request-failed`. MCP-only, no CLI verb; no prompt (the `process-dynamic-case` guidance article owns the workflow, and the description names it: clio-knowledge 1.15.210 publishes it). Requires the CrtProcessBuilder archive that first carries `BuildCase` (the `CreateDynamicCaseOptions.MinimumProcessBuilderVersion` floor); an older package is refused up front by the package gate.
- `describe-dynamic-case` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — reads an existing dynamic case (DCM), or every case of an object (enabled or not), and changes nothing (`ProcessDesignService.DescribeCase`). Required: `environment-name` and one of `case-name`, `case-uid`, `entity-schema-name`. The result document carries `success`, `errorCode`/`errorMessage` on a refusal (`case-not-found`, `rights-missing`, ...), `cases` (each the describe-shaped case block with `designerUrl`: the stages in order with `group` (the parent stage's lookup value Id), `successful`, `isFinal`, `hasSteps`, `steps` (each with `uId`, `name`, `type`, `caption`, `required`, `after`, `hasConditions`, `conditions` (`{result, nextStage}` by caption; a designer-made formula condition as `formula`), `runningInstances` and, for a Perform task, `performer`, `activity`, `category`, `hint` and `useBackgroundMode`), `transitionType` (`none`, `afterRequired`, `afterAll`), `isConditionTarget`, `runningInstances` and `records` (the records holding the stage's value, finished cases included; for a filtered case only the records it is for), plus `finalStages`, the case's `runningInstances`, `enabled`, `packageReadOnly` and `filter` - `{column, values: [{value, caption}]}`, `{column, empty: true}`, or `{unreadable: true}` for a designer-built shape), the object's case `settings` rows (with `filterColumnName`), `notes` (the filter values no enabled case is for) and `warnings` (two enabled cases that can start for one record; a stage whose stored caption differs from its value's name, which the bar and the designer show instead). Its description tells an agent to call it before answering any question about an existing case and before changing one. A 404 is `process-builder-without-case-change` (the installed package lacks the operation: `install-process-builder` after user approval); any other answer that is not the result envelope is `request-failed`. One server call, one login. MCP-only, no CLI verb; the `process-dynamic-case-change` guidance article owns the workflow, and `process-dynamic-case-versions` owns the version family. Any member of the case's version family is read by `case-name` / `case-uid` (an inactive one with a note naming the active one); by `entity-schema-name`, the object's active cases. Each case carries `versions` (absent for a case with no other version): `name`, `uId`, `version`, `packageName`, `packageReadOnly`, `active` (the platform's pick), `runningInstances`, `hasLinkRow`, `isDelivered` and a `designerUrl` per member that has its own link row (the case designer opens no other). Requires CrtProcessBuilder 1.6.6.230 or later: 1.6.6.194 was the first cut with the case version operations, whose describe lists `versions` and reads any family member, 1.6.6.195 resolves an object named by a unique caption, 1.6.6.196 corrects the notes of a disabled family, 1.6.6.197 refuses an outranked activation without `confirm-package-position`, 1.6.6.198 judges a pinned member by its package rank at creation too, 1.6.6.199 splits the records in a removed stage by whether their case still runs (measured on a stand) and gates disabling on the family's running cases, 1.6.6.204 is the first shipped cut whose describe reports a stage's `steps` and `transitionType`, whose modify takes them, and which takes a step sent back as describe returns it, 1.6.6.206 the first whose describe reports a step's `conditions` and whose modify takes them, 1.6.6.207 leaves the uIds out of a new-version dry run, and 1.6.6.208 carries both: a stage with steps is removed with them, and a new version refuses steps sent with it; 1.6.6.209 also drops what a removed stage's steps leave in the version; 1.6.6.210 carries the versions and the step conditions together and a new version reads back the change-stage tasks its step conditions need, 1.6.6.211 gives a new version's condition-target refusal a remedy that changes the version, 1.6.6.216 adds review round 1 and is numbered above another branch's 1.6.6.212-215, 1.6.6.217 makes a set-active dry run report the planned active member and a new-version dry run preview the binding it adds, 1.6.6.218 carries the other step types (approval, open edit page, sub-process, send email, change access rights, each with its block in describe's write shape), and 1.6.6.220 takes a column of the case's record (`[#Record.<Column>#]`, also a path through its lookups, the designer's "Main record") in every step field the designer offers it for, an activity's time from a column, a Perform task's `subject` and a step's `connections`, and links open-page and email steps to the case's record, 1.6.6.222 checks a value taken from a column in every step field before it is stored, and `confirmAllRecords` together with the versions, 1.6.6.224 lets a step sent back as describe returns it outlive the step it waited for and ignores what only describe reports on a step without a warning, names every blocking step in one `stage-is-condition-target`, and refuses text around a column in an approval purpose or an email subject in the case's words, and 1.6.6.225 keeps a described step waiting for an earlier step the same change renames and refuses a placeholder or a macro an email subject, a recipient's value or an approval author's address would send as written, in the case's words, and 1.6.6.226 warns again about a process read-back key in a step (only DescribeCase's own are quiet) and notes every stage of the final group as one that does not move on by itself, and 1.6.6.227 lets a new version take a stage's `steps` and `transitionType` and no longer refuses a version for an object with several settings rows when the family is linked to one of them, and 1.6.6.228 to 1.6.6.230 take a lone '[#' as text in every text field of a step, as a process does, keep quiet only what DescribeCase reports at that place of a step, and carry the 1.6.6.227 versioning (the `DynamicCaseChangeRequirement.MinimumProcessBuilderVersion` floor, shared with `modify-dynamic-case`, `modify-dynamic-case-as-new-version` and `set-active-dynamic-case-version`); an older package is refused up front by the package gate.
- `modify-dynamic-case` (`ReadOnly=false`, `Destructive=true`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — changes an existing dynamic case in place (`ProcessDesignService.ModifyCase`): same `SysSchema` row, no compile, no restart, open pages need a reload (F5). Required: `environment-name` and one of `case-name`, `case-uid`, `entity-schema-name` (the object only when it has exactly one case, else `case-ambiguous`). Optional: `stages` - the WHOLE desired list in order (objects `{value, caption?, color?, group?, successful?, steps?, transitionType?}`, bare strings and a JSON string accepted; any other key is `unknown-keys`), matched to the stored stages by lookup value: a stored stage left out is removed with its steps (its steps' conditions go too; refused as `stage-in-use` when running cases sit in it, `stage-is-condition-target`, naming every such step, when a step's condition still moves records to it after the change), a new value is added with a new stage UId and `#0C8701`, a stage that stays keeps its UId, and a member left out keeps its stored value; an explicit `"group": null` reaches the server as JSON null and takes the stage out of its group, while an absent `group` stays absent; `successful: false` only on the final group (`stage-group-invalid` otherwise); a stage item's `steps` is the WHOLE ordered step list of that stage, passed to the package as sent (clio only checks it is an array of objects, else `invalid-request`): each step `{uId?, type?, caption, required?, after?}` plus, for `performTask`, `performer`, `activity`, `category`, `hint`, `useBackgroundMode` and `conditions` (the step's whole list of `{result, nextStage}`: a result of its task category by caption or Id, another stage of the case; `[]` removes them, a new `category` without `conditions` clears them); the other step types take their `create-business-process` block: `approval` (required by default; `conditions` on `Positive` / `Negative` only), `openEditPage`, `subProcess` with `inputs` (`[{parameter, value}]`), `sendEmail` with `email`, `changeAccessRights` with `accessRights` and `filter` (which records; `[#Record.Id#]` is the case's record); a stored step is matched by `uId`, else by caption, a stored step left out is removed with its conditions (`step-in-use` while a running case waits in it), and the package refuses every other step rule with the stage and step named (`step-invalid`, `step-after-invalid`, `step-type-not-supported`, `step-value-source-unsupported`, `step-condition-invalid`, `step-condition-target-unknown`, `step-condition-not-supported`, `step-acts-on-all-records`); `transitionType` (`none`, `afterRequired`, `afterAll`) says when the stage moves on by itself; `caption` (the case caption; a stage `caption` renames that stage's lookup value for every record, as the case designer does, because the bar, the designer and every list show the value's name - only with `confirm-value-rename`, else `value-rename-confirmation-required`; a name another value has is `stage-value-ambiguous`); `filter` (the case's new filter, the same shape as `create-dynamic-case`'s, saved in the same in-place save: it decides which NEW records start the case, running cases continue; the object's first filter also sets the filter column on its settings row, reported in `settings`) and `remove-filter` (true removes it; refused `filter-required` while the settings row names a filter column; with `filter` it is `invalid-request`); `enabled` (accepted only alone, else `invalid-request`; re-enabling applies the filter rules against the object's other enabled cases: `case-exists`, `filter-required`, `filter-overlap`; disabling lets the running cases continue only when no other case of the object is enabled - otherwise the platform cancels them at their record's next change of an enabled case's stage or filter column (both measured), the record then starts the enabled case it fits, if any, and the note says so); `confirm-running-instances` (the user's yes to changing a case that has running cases - its description tells the agent to leave it out unless the user said yes; without it such a change is `running-instances-confirmation-required` with the counts); `confirm-stage-records` (the user's yes to removing a stage that records hold, finished cases included; without it `stage-records-confirmation-required` with the counts); `confirm-value-rename` (the user's yes to a stage value rename); `confirm-all-records` (the user's SEPARATE yes to an access-rights step with no filter, which changes the rights on every record of its object each time a record enters the stage; without it `step-acts-on-all-records`); `dry-run` (sent as `validateOnly`: every check runs and nothing is written). Its description routes to `get-guidance name=process-dynamic-case-change` and asks for `describe-dynamic-case`, a dry run, the planned diff shown to the user and a yes before any write. The result document passes the server's answer through: `outcome` (`planned`, `modified`, `unchanged`, `refused`, `failed-restored`, `failed-leftover`, plus clio's `unknown`), `errorCode`, the case block with `designerUrl`, `diff` (`added`, `removed`, `moved`, `recaptioned`, `recolored`, `regrouped`, `successChanged`, `caption`, `enabled`, `filter`, `steps`, `transitionTypes`), `settings` (when a first filter sets the settings row's filter column), `runningInstances` (total and per stage), `obligations`, `leftovers`, `notes`, `warnings`; exit 0 for `planned`, `modified` and `unchanged`. The same call again answers `unchanged`, which is what `Idempotent=true` means here. A 404 is `process-builder-without-case-change`; a request the server could not read is `request-failed` with nothing written; any other unreadable answer to a write is outcome `unknown` with `request-failed`, whose message asks for a `dry-run=true` re-run before deciding. An inactive member named by `case-name` / `case-uid` is changed in place and stays inactive (`case.activeVersion: false`, a note); `enabled` on it is refused `invalid-request` naming the active one; a member without its own link row gets one first (`linkRow`); a `package-read-only` refusal points at `modify-dynamic-case-as-new-version`. COLUMN CHANGE (ENG-106401, the object mode of `ModifyCase`, product parity with the Cases page): `entity-schema-name` and `package-name` (required: the editable package the settings rows are bound into, nothing forced) with `stage-column-name` and/or `filter-column-name` (an empty `filter-column-name` clears the filter column, sent as `""`), optionally `deactivate-cases` (the user's yes; sent as `deactivateCases` only when true) and `dry-run`; the four reach the package as `stageColumnName`, `filterColumnName`, `packageName`, `deactivateCases`. For a column change the description routes to `get-guidance name=process-dynamic-case-filters` instead, with no `describe-dynamic-case` first: its dry run is the first call. clio refuses `invalid-request` before any call when the column change names a case (`case-name` / `case-uid`) or no object, comes with any case argument (`stages`, `caption`, `filter`, `remove-filter`, `enabled`, a `confirm-*`), clears the stage column, or lacks `package-name`; `package-name` or `deactivate-cases=true` without a column is refused too. The package writes the object-form settings row and its portal (SSP) twins and deactivates every active case whose stage or filter column differs from the new ones, except a case linked only to the object's other settings rows (those rows are listed in `otherRows`); no case is rebuilt (a column may be named by its caption, with a note; when no enabled case is left on the new columns the notes name a disabled case already on them, to enable again instead of building a copy; a read-only `package-name` is refused `package-read-only` after the plan, naming an editable package such as `Custom`; a warning offers `add-package-dependency` when that package does not depend on the object's); a dry run answers `planned` with those cases in `deactivatedCases`, and a write without `deactivate-cases` is refused `deactivation-confirmation-required` with the same list. An object without an object-form row is `settings-not-found` (build its first case with `create-dynamic-case`), two such rows `settings-conflict`. The result adds `settings` (`status`: `changed`, `planned` - a dry run, the confirmation refusal and a `package-read-only` refusal - or `unchanged`; `sysDcmSettingsId`, `sspSysDcmSettingsIds`, `previousStageColumnName`, `stageColumnName`, `previousFilterColumnName`, `filterColumnName`, `filterColumnSet`, `bindings`), `deactivatedCases` (`{caseName, caseUId, packageName, readOnly, runningInstances, stageColumnName, filterColumnName}`) and `otherRows` (the object's settings rows left as they are); `case`, `diff` and `runningInstances` are absent, and members the package adds are passed through. The verdict names the object and the number of deactivated cases. The column change has its own package floor, CrtProcessBuilder 1.6.6.257 (`DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion`, a property-level `[RequiresPackage]` on `ModifyDynamicCaseOptions.IsColumnChange`), enforced only when `stage-column-name` or `filter-column-name` is given: an older package refuses the four keys as `unknown-keys`, which names neither the package nor the install. MCP-only, no CLI verb, no prompt. Case changes: same package floor as `describe-dynamic-case`.
- `modify-dynamic-case-as-new-version` (`ReadOnly=false`, `Destructive=false`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — the case designer's "Save new version" (`ProcessDesignService.ModifyCaseAsNewVersion`): copies the family's ACTIVE member, applies the change to the copy and saves it INACTIVE as the next number in the target package, with its own link row bound into that package; the active case stays the one new records its filter fits start while the family is enabled (every record when it has none) and its running cases go on as they are - only a confirmed stage value rename reaches them at once. Required: `environment-name` and one of `case-name`, `case-uid`, `entity-schema-name` (the active member; another member is refused naming it). Optional: `package-name` (left out, the source's package when it accepts changes, else `package-name-required`), `stages`, `caption`, `filter`, `remove-filter` (as on `modify-dynamic-case`, for the version only; the object's first filter column is refused `not-in-version`; a stage item takes the same keys as on `modify-dynamic-case`: `steps` (the whole list of that stage) and `transitionType` work as there and act once the version is active, while a stage sent without `steps` keeps the active case's steps as they are, with their conditions; the package refuses `steps-not-supported` only for a `package-name` other than the case's own package while the active case has steps or the call sends a non-empty `steps` list (the version must stay in that package); a removed stage's steps go with it, their conditions too, named in `diff.steps`; a stage a kept step's condition still moves records to is refused `stage-is-condition-target`, as on `modify-dynamic-case`), `confirm-stage-records`, `confirm-value-rename`, `confirm-all-records` (the user's separate yes to an access-rights step without a filter, refused `step-acts-on-all-records` without it; it acts only once the version is active, so it is not a live effect), `dry-run`. `Destructive=false` with one disclosed live effect: a stage caption renames the stage's lookup value AT ONCE for the active case and every record (only with `confirm-value-rename`). `Idempotent=false`: each write makes one more version; no case tool or Case-library action deletes one (an inactive version goes as a case does, `process-dynamic-case` undo steps 1-2, after the user's yes; never the family root, every version's parent, or a member that runs cases); a saved version runs for no record until it is activated, and a later change to it is made in place with `modify-dynamic-case` by its `case-name`. Never activates; the description routes to `get-guidance name=process-dynamic-case-versions` and asks for the user's check and yes before `set-active-dynamic-case-version`. The result passes the server's answer through: `outcome` (`planned`, `version-created`, `refused`, `failed-rolled-back`, `failed-leftover`, `unknown`), `errorCode`, `version` (`name`, `uId` - absent on a dry run, whose planned copy's UId is minted per call and never saved, so the name is the handle; the case block's `schemaUId` likewise -, `version`, `packageName`, `rootName`, `active`, `designerUrl` once saved), `case` (the version as a case), `sourceName`, `diff`, `settings`, `obligations`, `leftovers`, `notes`, `warnings`; exit 0 for `planned` and `version-created`. An unreadable answer to a write is `unknown`, whose message asks for `describe-dynamic-case` before any retry (a dry run cannot tell, since each plans one more version). MCP-only, no CLI verb, no prompt. Same package floor as `describe-dynamic-case`.
- `set-active-dynamic-case-version` (`ReadOnly=false`, `Destructive=true`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — makes one member of a case's version family the active one (`ProcessDesignService.SetActiveCaseVersion`, the platform's `SetActiveVersionItem`), the root included: in an enabled family the version becomes the case of the records its filter fits (every record when it has none): such a new record starts it, a record with no running case shows it at once (with no current stage when it holds a stage value the version lacks), a running case keeps its version while it runs, and Change case cancels it and starts the enabled case the record fits, if any, writing that case's first stage into the record (from this family, the member active at that moment: the previous one before the switch, the version after it), or, with the family disabled, cancels it and starts only an enabled case the record fits, never this family's version (measured); with the family disabled, a record without a running case shows no bar of it (measured); with the family disabled and another case of the object enabled, a running case is cancelled at its record's next change of an enabled case's stage or filter column, and the record then starts the enabled case it fits, if any (measured); open pages need F5. Consent: a dry run first; the user's request to switch is the yes when the dry run has notes only, a warning (package position) needs its own yes, and a version only created is never activated without asking; enabling a disabled family is the user's own decision, never part of the yes to the switch, and the note gives the user's steps and says whether enabling also needs `confirm-running-instances`. Required: `environment-name` and one of `version-name`, `version-uid`; optional `dry-run`, `confirm-package-position` (the user's yes to a switch a member in a non-editable package may outrank; refused `package-position-confirmation-required` without it). The checks (one settings row, the version's stage column, coexistence with other families) refuse before any write. The result is READ BACK: `outcome` (`planned`, `activated`, `unchanged`, `refused`, `failed-not-restored` with `write-failed` - never undone, the same call can be repeated -, `failed-leftover`, `unknown`), `activeVersion` and `previousActiveVersion` (on a dry run, the member that would be active and the one active now, which the dry-run verdict names as still active; `designerUrl` only on the member the call named, when it has its own link row - the answer carries no link-row fact for any other member, and `describe-dynamic-case` links every member that opens), `siblingsStillFlagged`, `decidedByPackagePosition`, `linkRow` (a link row added for a member that had none), `obligations`, `leftovers`, `notes`, `warnings`; exit 0 for `planned`, `activated` and `unchanged`. As on the other four case tools, a refusal prints an Error verdict with the stable code that points at the result's `errorMessage`, which carries the reason and the remedy once. The description routes to `get-guidance name=process-dynamic-case-versions` and states that one consent rule: a dry run first; the user's request to switch is the yes unless the dry run warns; never a chained call after `modify-dynamic-case-as-new-version` without asking. MCP-only, no CLI verb, no prompt. Same package floor as `describe-dynamic-case`.
- `list-user-tasks` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — returns the environment's user-task palette (name + UId) for `userTaskName` selection when building a process. A custom task is normally not on the palette: the optional `search` (CrtProcessBuilder 1.6.6.304+) looks for all its words in the name or the caption (in the language of the connection and in the default one) of EVERY task and adds `caption`, `package` and `onPalette`; without it the request and the answer are those of the palette. `SendChatMessageUserTask` is refused on the generic `userTask` route too: a Send chat message element is built as type `sendChatMessage` with its `chatMessage` block. So is `ExecuteIntentUserTask`: a Call Creatio.ai element is built as type `callCreatioAi` with its `creatioAi` block. `WebServiceUserTask` is refused on the generic `userTask` route: a Call web service element is built as type `webService` with its `webService` block (ENG-92710).
- `get-user-task-signature` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**, CLI verb of the same name) — reads one user task by `user-task-name` (code or schema UId) and returns JSON: `name`, `uid`, `caption`, `description`, `packageName` (the one to compile), `onPalette`, `deprecated`, `useInstead` (the element type to build instead of a `userTask`), `cannotBuildReason` (only for a task that cannot be built here), `classLoaded` (absent when it cannot be told), `guidance` (the guide to read, mapped by clio) and `parameters[]` with `name`, `type`, `direction` (`Variable` = not declared), `isRequired`, `isResult`, `caption`, `description`, `referenceSchema` and `itemProperties`. Never returns a stored value. Changes and compiles nothing. Needs CrtProcessBuilder 1.6.6.304+.
- `validate-process-graph` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — validates a planned process graph (`nodes` by `data-id`, `edges` by `flow-kind` = sequence|conditional|default plus an optional `condition` — supplied but BLANK is an R13 error, OMITTED is an R13 warning: it is fine for checking a graph's shape, and the build path refuses it, so the check says so without blocking) against the BPMN connection rules R1–R18 (enforced subset: R1–R3, R7–R15, R17–R18; R8 warns when a parallel JOIN waits on two branches that leave one CHOOSING element by different flows — a declared or-gateway, or any element with a conditional outgoing flow, for which the platform synthesizes one — which hangs the instance in Running with no error; R18 is an error, a conditional flow beside TWO unconditional siblings, which the builder refuses; R7/R9's plain-flow half and R13's source-role clause are WARNINGS because the shipped corpus contains both shapes). The graph is validated **in-memory**, but the tool first resolves the target environment (named by `environment-name`) and queries its installed packages to require the `CrtProcessBuilder` package. Returns structured findings (`severity` error/warning, `rule-id`, `message`, `node-name`/`source`/`target`). A validation pass does NOT imply buildability — the rules cover the full BPMN catalog while the builder covers only the slice above.
- `describe-business-process` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — reads an existing process and returns a STRUCTURED graph (`elements` `[{name,uid,caption,type,buildType,userTaskName,position,size,useBackgroundMode,parameters,signal?,filter?,scriptTask? {body, forInterpretedProcess},fileProcessing? {source, action, actionStored, attachments, report, files, bindingLevels, saveTo, outputs, issues},webService? {service, serviceUId, method, timeoutSeconds, ignoreErrors, serviceResolved, methodResolved, parameters, issues},chatMessage? {from, to, messageSource, template, templateName, message, ignoreErrors, columnValues, outputs, issues},creatioAi? {agent, agentUId, agentCaption, agentType, agentMode, agentStatus, found, selectable, inputs, outputs, results, inSync, drift, foreign, files},connections?,deprecated?,writesConnectionsAtRuntime?}]` — where `connections` lists the element's BOUND "Connected to" links with both the raw persisted macro and a decoded source, and `writesConnectionsAtRuntime` is the verdict to read before trusting a binding (`false` and `null` both mean `setConnections` is refused there) — where `signal` carries `entity`/`on` plus `changedColumns` for a column-restricted `modified` trigger — `flows` `[{name,source,target,kind,label,geometry,condition,branchesOnActivityResult}]` — emitted in STORED order, which is the runtime's branch precedence, and `branchesOnActivityResult` marks a flow whose stored condition is never evaluated because the preceding activity's RESULT decides it; `label` is the text drawn ON the connector, and an ABSENT `label` is ambiguous - the key is omitted both when the flow carries none and when the environment’s `CrtProcessBuilder` predates the member and cannot report one. A version NUMBER cannot separate the two - clio already refuses a package older than the one it ships, so a high number is no evidence the member is present - which makes an all-absent read uninformative rather than proof of an unlabelled process; `geometry` is where the connector RUNS - `start`, `points[]` (empty on a straight one and on one the server could not route), `end`, `exitSide`, `entrySide` - and is what a question about the picture is answered from — process `parameters`, the process-level `usings` `[{namespace, alias}]`, and the process `methods` / read-only `compiledMethods`) instead of raw escaped metadata, so the agent can explain what a process does ("read & explain", the inverse of generation). The diagram members - element `position` (the shape's TOP-LEFT corner) and `size`, flow `geometry` - are READ-ONLY: no create/modify argument carries any of them and the server re-derives the whole layout on every structural edit. Read `size` whenever you reason about ROWS: elements of different heights share a row by its CENTRE line, so `position` alone cannot be inverted into one. All three are absent on a `CrtProcessBuilder` that predates them. Identify the process by exactly one of `process-name` / `process-uid` / `process-caption` (+ `environment-name`, optional `culture`). A readData element returns its `readData` block (`source`, `mode`, `columns` as top-level names, `sort`); `mode:'first'` round-trips into create/modify, `collection`/`function` report a designer-made mode, and `sort` is the EFFECTIVE PRIMARY entry (the one the runtime's ORDER BY ranks first) — a designer-made element's active secondary sort entries and linked-object columns are not expressible here, so a described block is not a lossless copy of such an element. A changeData element returns its `changeData` block (`source`, `values` — constants in `value`, parameter and element-output bindings decoded back to `processParameter` / `sourceElement` + `sourceElementParameter` (a decoded `sourceElement` still obeys the create-time earlier-in-`elements[]` rule); a CONSTANT always reads back in `value` — including one the write path would refuse (non-text or empty), so feeding that row back is refused naming the column; a recognized binding that fails the assignment type check reads back as its raw `[#…#]` expression; and a stored source this API cannot re-apply (a disabled row, a legacy or entity mapping, a system value/setting, a missing packed value) reads back as its COLUMN ALONE and is refused if fed back). An addData element returns its `addData` block (`source`, the EFFECTIVE `mode` — an element with no stored mode reads as `selection` when it stores a selection object and `one` otherwise, mirroring the designer card's own inference — the `selection` object in that mode, and `values` under the changeData emission rules plus one of its own: a stored "Column from this selection" decodes back to `selectionColumn` when its UId resolves on that selection object, and stays column-only when it does not). An Approval element returns its `approval` block (`purpose`, the approval `object` as a resubmittable NAME plus the stored `objectUId`, the record, the approver as `approverType` plus ONLY that type's companion field, `allowDelegation`, both notification flags with their templates and the result recipient, `ignoreEmailErrors`, and the DERIVED `approvalSchemaUId` — reported for traceability, never accepted back as input). Unlike the email block it reports what is WRITTEN, not the effective value, so an unconfigured Approval reports no block at all and a CLEARED template is indistinguishable from one never set; the block does NOT re-apply verbatim — every VALUE is one a write accepts, but the flat shape must be translated into the nested write shape. A Perform task additionally returns a top-level `performer` block read back from its performer-assignment options (`type` user/manager/role + the stored contact or role formula + `roleDisplay`), re-appliable through create/modify `performer`; a Send email element reports its manual-mode performer inside its `email` block instead. An openEditPage element returns its `openEditPage` block (page, object, editing mode, the record it opens or the values it pre-fills, recommendation, hint, performer with its show-page flag, the Log activity block with each interval as a value plus the unit decoded from its stored period, the results-by-column block with the column's name resolved from its stored UId, and completion mode) with ONE asymmetry: the read reports pre-filled values AND a record when the schema carries both, because the runtime applies stored values in either mode - drop the one that does not belong to the reported editMode before re-applying. `completionMode` is reported FLAT but written NESTED, so re-apply it as `completion.mode`. Feeding `pageTypeUId` back as `recordType` is OPTIONAL - a step that keeps its page keeps its type (since CrtProcessBuilder 1.6.6.322). A null `logActivity` means the element stores no explicit flag, NOT that it logs nothing: the platform materializes the user-task schema's own default, measured ON on a 10.1.628 core. Each parameter carries `direction` and `isResult` (detect outputs by `isResult`); parameter values carry their `source` (ConstValue/Mapping/Script), their raw `value`, and - for a Lookup ConstValue whose record resolves - a read-only `valueDisplay` holding the record's NAME beside the unchanged bare-Guid `value`, and - for a text constant, or a list, with a text that the caller's culture does not have - a read-only `valueCulture` naming the culture `value` comes from (complete since CrtProcessBuilder 1.6.6.321), and - for a value that IS another element's output or reads ONE column of its record - `sourceElement` / `sourceElementParameter` (+ `sourceColumn`), named only when they re-apply to the identical value — a FORMULA's text arrives in `value` and there is no separate `expression` field on a described parameter; a Collection parameter additionally carries `tag` (its provenance) and `itemProperties` (its per-column shape, one entry per column), and a PROCESS parameter with no tag and exactly one file item reads back as type `FileCollection` (a single file as `FileLocator`; element parameters keep `CompositeObjectList`); values are returned verbatim, not decoded into semantics. Unbound element inputs are omitted, except on a generic `userTask`: from CrtProcessBuilder 1.6.6.300 it lists every parameter of the task, and one not set in this process has no `source` and no `value`. A Change access rights element returns its `accessRights` block (`object`+`objectSchemaUId`, `considerTimeInFilter`, `add`/`remove` entries with operations, level and the grantee decoded into the wire shape — an echoed lookup macro re-applies as written; a legacy `FilterEdit` selected-employees filter and the `allRolesAndUsers` grantee are reported truthfully, the former without its filter, the latter re-appliable on a remove entry). A stored-but-undecodable collection reads back as an EMPTY array, but `addUnreadable`/`removeUnreadable` carry how many entries could NOT be reported (-1 when the collection itself did not decode), so `[]` with a non-zero count means UNKNOWN rather than empty — omit the field on write-back rather than sending `[]`, which would CLEAR permissions that are really stored. A deleteData element returns its `deleteData` block (`source` + `sourceSchemaUId` — `source` is null when the target object is set by a formula/mapping rather than a constant, and retargeting such an element needs an explicit `source`); WHICH records it deletes is reported by the element's own `filter`, not inside the block. A Perform task additionally returns a top-level `performer` block read back from its performer-assignment options (`type` user/manager/role + the stored contact or role formula + `roleDisplay`), re-appliable through create/modify `performer`; a Send email element reports its manual-mode performer inside its `email` block instead. Each parameter carries `direction` and `isResult` (detect outputs by `isResult`); parameter values carry their `source` (ConstValue/Mapping/Script), raw `expression`, and — for a Lookup ConstValue whose record resolves — a read-only `valueDisplay` holding the record's NAME beside the unchanged bare-Guid `value`, and - for a text constant, or a list, with a text that the caller's culture does not have - a read-only `valueCulture` naming the culture `value` comes from (complete since CrtProcessBuilder 1.6.6.321), and - for a value that IS another element's output or reads ONE column of its record - `sourceElement` / `sourceElementParameter` (+ `sourceColumn`), named only when they re-apply to the identical value — expressions are returned verbatim, not decoded into semantics. Also carries the sendEmail element's `email` block (a custom-message body OR an existing email `template` with its `templateEntity` macro source, `messageSource`, recipients, mode, options, performer, and `attachments` - one entry per attachment row in the write shape plus the read-back fields `slot` (the stored row, e.g. `Attachments1`), `bindingLevels` (`both`, `outerOnly`, `itemOnly` or `none`) and `issues` (sentences naming a row that fails or surprises at run time), which a write ignores with a warning) — same contract as the tool description. `tracing` {enabled, turnOffDate} is reported ONLY while process tracing is on (absent = not traced). `warnings` lists what the server says a caller has to know to read the answer, for example that the process was read from its generated class, so a value can be older than the saved one and a saved edit that is missing must not be repeated; the full, summary and `element` replies carry it whole, the refusal of an `element` the answer does not hold ends with it, `mode=versions` does not carry it, and the key is absent when the server gives none or its `CrtProcessBuilder` predates it. A top-level timer start (`buildType` `timerstart`) reports its `timer` block in the write shape plus the read-back `storedCron`, `designerKind` and `scheduled` {state, nextFireTimeUtc, previousFireTimeUtc, activeVersionNextFireTimeUtc, detail} - whether the platform scheduler holds this version's job, or why not; the summary digest lists timer starts in `startTimers[]`, and `scheduled` is left out of the checksum and of a write's change list. A message start outside an event sub-process reports `buildType` `messagestart` and its `messageStart` `{name}` block in the write shape (ENG-92720), and the summary carries the name of a message start, throw or wait as `message`; one inside an event sub-process, and any on a package from CrtProcessBuilder 1.6.6.187 on that does not build it, reports no `buildType` (read-only). From 1.6.6.275 an event sub-process reports its inside as the read-only `eventSubProcess` block (nested `elements` with `name`, `type`, `buildType`, `caption`, `message` or `signal`; `flows` by nested name, from 1.6.6.276 with `kind` and, when set, `condition` and `label` as on a top-level flow, and from 1.6.6.277 with `branchesOnActivityResult` too), its inner flows leave the top-level `flows`, the summary gives each such element a `nested` count, and a described element sent back reports the block as ignored. The five intermediate events report the block named after their type in the write shape (`timerWait`, `signalWait`, `signalThrow`, `messageWait`, `messageThrow`; a timer with no wait of its own - a stored zero a script assigns - reads back as an empty `timerWait` `{}` that replays, from 1.6.6.278; `signalWait.entitySchemaUId` and `signalWait.recordId.display` are describe-only), and a wait is never listed in `startSignals[]` / `startTimers[]` (ENG-92722). `chatMessage` is reported for a Send chat message element in its write shape, so it replays unchanged (`templateName`, `outputs` - `SendStatus` and `SendStatusDetails`, listed even unmapped - and `issues` are describe-only); a constant `from`/`to` reads back as the record id with its name in `display`, `message` is not reported in template mode, and `ignoreErrors` is stated whenever it is a constant (`false`: a failed send stops the process) and absent when it is bound to a parameter or a formula. `creatioAi` is reported for a Call Creatio.ai element: `agent` (the Sub-agent's code, or the raw stored UId when it no longer resolves), `agentUId` and `files` replay unchanged; the Sub-agent's caption, type, mode and status, `found`, `selectable`, the generated `inputs` (each with whether it is bound), `outputs`, the status codes in `results`, `inSync` with its `drift` (`inSync` is null, absent from the output, when the Sub-agent is not found or cannot be read; a tagged parameter the Sub-agent does not declare is in `drift.extra`; `drift.restamped` names declared parameters another process stamped, whose inputs the run time does not send until a re-sync re-stamps them, so `inSync` is false while it is non-empty) and `foreign` (untagged parameters the Sub-agent does not declare; an input among them is still sent at run time) are describe-only. A parameter whose name the Sub-agent declares is in neither: a re-sync adopts it. To resubmit the block, drop the describe-only members (sent back, they are ignored and named in a warning). While `inSync` is absent, resubmitting the block changes only `files` (and binds `CopilotRootSessionId`) and reports that the re-sync was skipped; a block with no `agent` means the element calls no Sub-agent: without `files` its replay is refused ("specifies nothing to change") - select a Sub-agent with `agent`. `webService` is reported for a Call web service element, read from the element and never re-derived: `service` as the name string the write side takes (null when the stored service no longer resolves), the describe-only `serviceUId` (the stored UId), `method`, `timeoutSeconds` (stored milliseconds / 1000, a fraction when not whole seconds), `ignoreErrors`, the describe-only `serviceResolved` / `methodResolved`, `issues`, and `parameters` - every stored parameter, unbound inputs included, with `name`, `tag`, `direction`, `type`, nested `items` and the `required`, `bound` and `result` flags, never a value or a service default (a bound input's value comes back through the generic `parameters`); typed as `DescribedWebService` with an overflow bag at every level (ENG-92710). `fileProcessing` is reported for a Process file element of any of the three variants with EFFECTIVE values: its write members resubmit unchanged, its describe-only `actionStored`, `outputs`, `issues`, `bindingLevels` (which levels of a Process parameter element's `Files` are bound: `both`, `itemOnly`, `outerOnly` or `none`), `report.caption`, `report.convertToPdf` and every value source's `display` are removed before resubmitting (clio warns and ignores them if sent back), a bound or invalid action reports neither `action` nor `saveTo` (an issue says why), and the record scope is reported as `attachments.recordId` or `report.recordId`, not repeated in `filter` (ENG-96505, ENG-96506).
- `get-process-signature` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`, `OpenWorld=false`, **environment-sensitive**) — reads a process's parameter signature (codes, captions, CLR types, direction, lookup reference schema). Shipped and NOT feature-gated: it reads the built-in DataService, not ProcessDesignService, so it works without the `CrtProcessBuilder` package. Primary workflow: authoring crt.RunBusinessProcessRequest via the request catalog (get-request-info).
- `run-process` (`ReadOnly=false`, `Destructive=true`, `Idempotent=false`, `OpenWorld=false`, **environment-sensitive**) — LAUNCHES a business process through the built-in `ServiceModel/ProcessEngineService.svc/RunSpecifiedProcessVersion` (not `RunProcess`; see below). MCP-only. Not the *run-process button* (`crt.RunBusinessProcessRequest`), which `update-page` authors.
  `process-name` is the schema CODE, `parameters` are keyed by parameter CODE, the outcome is `status` and the failure signal is `error`. A CODE names ONE version, and run-process runs EXACTLY that version, active or not (ENG-101880): it launches through the platform's version-pinned `ProcessEngineService.svc/RunSpecifiedProcessVersion`, the route the designer's Run uses, never `RunProcess`, which resolves any code to the family's ACTIVE version. The answer names the launched version in `versionName` with `isActiveVersion` and `activeVersionName`, and a run of a non-active version carries a warning that the platform's own triggers, schedules and sub-process calls start the active one. Consequence: the base name now runs the family ROOT, not the active version - to run what the environment runs, launch the code describe-business-process reports in `activeVersionName`. A queued background run of a non-active version is warned about separately: the platform's background queue re-resolves to the active version (traced in source, not measured). A run that fails inside an element, where the platform answers only "check the process log", names the exception the run logged (`SysProcessLog.ErrorDescription`, fenced), and a `KeyNotFoundException` points to a compile with `process-name`. A caption is still refused, but the refusal now names the ACTIVE version's code. `status` is a platform status lowercased (`completed`/`error`/`cancelled`/`cancelling`/`running`/`inactive`, or `unknown-status-<n>`), or `not-started` (nothing ran: the platform refused the launch, or the MCP response deadline came before the launch request was sent), `queued-background` or `still-running` (launch request sent, no verdict — do not re-run, a second launch duplicates the work). A `String` parameter is passed VERBATIM: double-encoding a serialized ESQ filter yields an EMPTY selection reported as success. See `docs/knowledge/platform/runprocess-*`. Runtime verification (ENG-103024): a launch answered `running` is polled through `SysProcessLog` until it ends or `wait-timeout` (default 20 s, capped by the response deadline) passes, `wait: false` keeps the launch-only answer, and an unfinished run names its parked elements in `waitingOn` - a message wait included, which the platform never logs (nor a message throw or the start event), so it is read from the process schema and named when the runs that arrived at it (completed rows of the logged elements before it, or the run itself for a wait reached from the start event) outnumber the runs that went past it (rows of the logged elements after it). A parallel join after the wait counts as a departure, as it writes no row until every branch into it has arrived; with no join row the wait is named only when every other branch into the join has arrived, and otherwise in a warning as one the run may be parked on; a wait whose only next element another flow also reaches and that logs whenever any flow passes it (a plain step, an exclusive or inclusive merge), and has as many rows as arrivals, is named in a warning as one the run may be parked on, and a message-wait read that was skipped or hit its row cap is said in a warning; gateways log only from platform 8.3.4 (#RND-64267) and while the `UseProcessGatewayLogging` feature is on, so until some gateway of the process has a row in this run a wait whose deciding way out is a gateway is named in that warning too, and a join or exclusive merge on a way in is read through its own ways in (a way into it that is a choice or another unlogged gateway puts the wait in that warning too); a multi-instance element counts one pass per iterator row; a wait reached only through a choice (the one flow out of an exclusive merge is no choice), in a sub-process or an event sub-process, after a signal, timer or message start with nothing logged between, or whose way in passes an element with logging off, is not reported, so an empty `waitingOn` does not prove there is no message wait; with logging off a wait reached from the start is named even after its message came, and of two waits in a row only the first is named; the still-running warning adds that only a message throw in the same run releases a message wait (unless a branch still running throws it or a terminate ends the run, it stays parked until cancelled); whenever the process has a message wait and a response deadline applies, the wait ends 6 s earlier than the deadline alone would end it (3 s for a last poll that runs past the wait's end, 3 s for the read), even when the run completes. `watch` diffs the listed entities before and after the run and returns `created: [{entity, id, title}]` (the platform keeps no list of what a run created - see `docs/knowledge/platform/a-process-run-keeps-no-list-of-the-records-it-created.md`). `cleanup: true` (requires `watch`) cancels a still-running run through `ProcessEngineService.svc/CancelExecution`, then deletes only the created records the caller created AND that are tied to the run (their `ProcessElementId` names an element of the run or of its sub-processes, read before the cancel, or a lookup points at such a record), children first, reporting `cleanup: {deleted, failed, skipped}`; everything else - another session's records, the same login's included - goes to `skipped`, and the answer always warns that `created` is a time-window diff.

What an external AI can practically do here:

- pre-check a planned process graph for invalid connections (start with an incoming flow, default without a sibling conditional, orphan/unreachable nodes, etc.) before building anything
- build or edit the supported slice declaratively and verify the result with a describe read-back
- launch a process and read its verdict (`run-process`), after resolving its parameter codes with `get-process-signature`
- verify a record-triggered (signal-start) process end to end (`trigger-smoke`, ENG-103024): it creates the triggering record, waits for the runs it starts (new `SysProcessLog` rows), returns `processes` with the code of the version that ran, status, error and `waitingOn` - only runs attributable to the call: the caller's own, and with `process` only that process's and its sub-processes', the rest listed in `unrelated` and never counted for `success`; a run whose state could not be read makes `success` false, and a run cleanup cancelled keeps `stateBeforeCancel` - and the records `created` in the `watch` entities, then deletes only what it can tie to the call - the trigger and the caller's new records whose lookup points at it, children first - and cancels a still-running run, with all its sub-processes, only when it or one of them holds one of those records; everything else found by time alone is listed in `cleanup.skipped` and left. run-process cannot fire a signal start.
- pair with the `process-modeling` guidance (`get-guidance name=process-modeling`) for the element catalog + rules

Companion surfaces (see the `process-modeling` guidance):

- `get-guidance name=process-modeling` — the BPMN element catalog, connection rules, and the validate-then-drive recipe.
- `generate-process-model` — reads an existing process into a C# model (existing tool).

### 12. Theming

These tools manage custom themes — one part of branding a Creatio app: build a theme from brand colours and fonts, apply it to an environment, and manage the theme catalog. `advise-theme-palette` runs offline; `build-theme` needs no environment, and both it and `create-theme` in brand mode reach fonts.google.com for a short bounded availability probe per custom font family, because brand mode drives the same build engine (both still work without connectivity: the `@import` is kept and a "could not verify" warning is returned); the rest act on a registered environment (`environment-name`) via the native ThemeService, which requires Creatio 10.0.0 or later — on an older (or version-undeterminable) environment they refuse with the version-gate error (see "Version gate (exit 78)"). `check-theming-access` is the exception: it touches only RightsService/LicenseService, is not version-gated, and reports the ThemeService floor as `themeServiceMinVersion`. All theming tools take a single `args` object with kebab-case fields.

- `build-theme`
  Render a theme's `theme.css` (and, in workspace mode, `theme.json`) from a primary colour, optional secondary/accent/system colours, and fonts, over a bundled version-pinned template. Writes into a workspace package when given `workspace-directory` + `package-name`, otherwise returns the CSS. Never mutates an environment. Each custom font family is checked against Google Fonts: one the catalogue does not publish gets NO `@import` plus a warning (it then renders only where installed locally), and an unverifiable probe keeps the import plus a warning — so the emitted CSS can vary with probe outcomes, which the warnings always disclose.
- `advise-theme-palette`
  Stateless offline advisor that scores brand-colour choices (readability on white, accent similarity) and returns a verdict per operation, so the agent never judges a colour by eye.
- `create-theme`
  Create a theme on the environment from inline `css-content` plus a caption, or — brand mode — from brand colours and fonts (`primary`, plus optional secondary/accent/success/error, fonts, and font weights), with the CSS built server-side in the same call so it never enters the agent context. Exactly one of the two CSS sources per call. There is no `version` argument: the theme is written to a named environment, so the build template always follows that environment's own version, resolved once by the version-floor gate. (`build-theme` keeps `version` — it builds for a target the caller names rather than writes to one.) Brand mode runs the same Google Fonts availability probe as `build-theme`, with the same suppression and warning outcomes, so on that path the tool reaches fonts.google.com as well as the addressed tenant; the inline `css-content` path stays tenant-only.
  Stable error codes travelling in the `error` message, on top of the version-gate codes above:
  `theme-css-source-conflict` (both CSS sources supplied), `theme-css-source-missing` (neither supplied),
  `theme-brand-primary-missing` (brand parameters without `primary`, which is what enables the brand mode),
  and `theme-build-failed: <engine message>` (the server-side build rejected the brand inputs or the build
  phase faulted — raised before any HTTP write, so nothing was created). Non-fatal build advisories travel in
  `warnings` on both the success and the failure paths. `error` is redacted before it leaves the tool;
  advisories travel verbatim, because each is static text or a locally computed value — a font advisory
  carries only a family name the build already validated against the font-family grammar.
  An optional background (`background-image-id` or `background-color`, Creatio 10.2.96+) is written by the same call.
- `update-theme`
  Full overwrite of an existing theme by id (caption, CSS class name, CSS content), or with a background argument (`background-image-id` or `background-color`, Creatio 10.2.96+) a change of the background that keeps the omitted fields; `null` for either removes the theme's own background.
- `delete-theme`
  Delete a theme by id; deleting an unknown id is an error.
- `list-themes`
  List custom themes (id, caption, CSS class name, CSS file path, background). An empty list means no themes or no `CanCustomizeBranding` license.
- `get-theme`
  Read an existing theme's content (`theme.css`) and metadata by id, including its `background` — the returned caption, CSS class name, and CSS content feed `update-theme` verbatim, closing the read → edit → update round-trip. `output-file` writes the CSS to a confined local path instead of returning it (which is why the tool is `ReadOnly=false` while staying non-destructive).
- `clear-themes-cache`
  Refresh the theme catalog cache; needed only when theme files change on the environment outside a clio install.
- `check-theming-access`
  Report whether the caller has the `CanManageThemes` operation and `CanCustomizeBranding` license, to gate authoring on a real permission check. Not version-gated — it reads only the generic RightsService/LicenseService endpoints, so it is safe as the first step of the branding flow on any Creatio version, and it returns `themeServiceMinVersion` so a caller on an older core learns the write-command floor from the answer instead of from a refusal.
- `set-user-theme`
  Apply a theme to the current (authenticated) user's profile — only that account, not everyone (that is the global `DefaultTheme`) — or clear it with `reset`. A confirmed write (`Destructive=true`: it overwrites the profile's current theme, so the MCP host prompts before it runs; on the lazy tool surface it is re-issued through `clio-run-destructive`) — still reversible with `reset`. Requires the `CanCustomizeBranding` license and `CanChangeOwnTheme` operation; the change is visible on the user's next page refresh.

What an external AI can practically do here:

- build a theme without an environment (`build-theme`) with `advise-theme-palette` driving the palette, then commit it to a workspace package and push, or apply it directly with `create-theme`
- apply a freshly created theme to the current user with `set-user-theme` so they only need to refresh the page (the auto-apply step in the theming guidance)
- modify an existing theme without losing manual tweaks: read its current CSS with `get-theme`, edit it, and apply it back with `update-theme`
- restyle, remove, and confirm themes on an environment
- precheck theming permissions before authoring, and set the default via the `DefaultTheme` system setting (see the theming guidance)

Companion surfaces:

- `get-guidance name=theming` — the palette conversation, the build step, and the workspace/dev vs no-code/server delivery flows.
- `get-guidance name=branding` — the rest of the branding surface: product logos, the browser-tab favicon, and the shell background image.

### 13. Branding

These tools brand a Creatio app: the product logos, the browser-tab favicon, and the shell
background image. Each apply tool
also binds the applied branding into a package (data bindings) so it travels with an install.
All act on a registered environment (`environment-name`). Applying branding requires the
`CanCustomizeBranding` license (precheck with `check-theming-access`); the binding side additionally
needs an editable (unlocked) target package and rights to modify package configuration. All tools
take a single `args` object with kebab-case fields.

- `upload-image`
  Upload a local image file to the environment and return the created `image-id`. Additive only
  (`Destructive=false`) — each call stores a new image. Requires forms-auth credentials
  (login/password) on the environment. For a file attached to a record, use `upload-file`
  (see section 5).
- `set-background-image`
  Set an image as the environment's shell background for all users and bind it into a package —
  pass exactly one of `file` (a local image, uploaded and applied in one call) or `image-id` (an
  image already uploaded with `upload-image`); `keep-icon-background=true` leaves the
  `UsePanelIconBackground` feature untouched instead of turning it off. A confirmed write
  (`Destructive=true`: it replaces the currently configured background, so the MCP host prompts
  before it runs; on the lazy tool surface it is re-issued through `clio-run-destructive`).
  Idempotent — re-applying the same image converges to the same state and refreshes the packaged
  snapshot. The `warnings` entries on the result are where delivery gaps (a `SecureText` setting, a
  customized gallery tag, a feature state that is not confirmed off) are surfaced.
- `set-logo`
  Apply the product logos and the browser-tab favicon from local image files and bind them into a
  package. `logo` brands **every** slot from one file; a slot argument gives that slot its own file
  and overrides `logo` for it —
  `login-logo` (login page), `menu-logo` (main menu), `configuration-logo` (configuration page),
  `dark-logo` (the Freedom UI top panel — a dark surface, pass the white/light variant). At least one
  of them is required, and passing `logo` alone brands all four slots, not just the login page.
  The stock splash logo is suppressed automatically. A confirmed write (`Destructive=true`: the
  logos change for all users and cannot be automatically reverted; re-issued through
  `clio-run-destructive` on the lazy surface). Idempotent — re-applying the same files converges.
  Only the images this run applied are bound, so a slot nobody branded stays out of the package. When
  the environment refuses one image and accepts another, the result is `success: false` naming the
  refused image — but the accepted ones are already written and already bound, so read `applied` and
  `bound` before retrying and re-run only what was refused.

  `favicon` is the fifth image argument, never taken from `logo`: it writes `FaviconImage` plus the
  `UseFaviconFromSysSettings` gate, without which the platform keeps the stock icon, and binds both —
  the gate only once it reads as on, since the binding snapshots the value it will force onto the
  install target. A gate that can neither be turned on nor already reads as on fails the run.
  Pass a square icon — clio uploads it as it is, with no resizing or conversion. A refused favicon
  fails the run exactly like a refused logo slot. Unlike the logos, the change needs a sign-out rather
  than a refresh.

  On both tools the `package` field on the result names the resolved delivery target. It is present as
  soon as the run resolved one — including on a failure — and absent only when the run never got that
  far, so its presence does NOT by itself mean anything was bound. What landed is in `bound` — the
  settings or parts the delivery confirmed, omitted when it confirmed none — and the reason for each gap is in
  `warnings`, which names every difference between what was applied and what the package will deliver,
  and a mid-delivery failure names in `error` the parts that were bound before it and stay in the
  package. Re-run only what those name as unfinished.

  On both tools the `package` argument names the binding target. There is no default package: when it is
  omitted the bindings land in the package the environment's `CurrentPackageId` system setting names,
  and when that setting is unset or dangling the tool FAILS with an actionable error rather than
  falling back to a well-known package. The apply runs first and the packaging second by design: an
  unusable target (absent, locked) leaves the branding applied on the environment and fails naming the
  package problem, so the fix is to resolve the package and re-run — not to expect a rollback. Resolve
  the target with `get-target-package` first to stay out of that state.

- **`get-target-package`** (read-only probe, non-resident — reachable via `clio-run`) answers which
  package a run's design-time writes land in, without writing anything: pass `package` to check a name
  the user gave, or omit it to resolve the `CurrentPackageId` package (the setting holds a package UId
  and one All-employees value). Either way it checks that the package exists and is not locked. It returns
  `package-name`, which the agent states to the user and then passes to `create-business-process` (the
  descriptor's `packageName`) or `create-theme` / `set-logo` / `set-background-image`, so one operation
  lands in one package.
  On failure it separates a definitive answer (`resolutionFailed: true` — absent, locked, or no current
  package; ask the user for another one) from an unreachable environment (`resolutionFailed: false` —
  retry; never report that no target package exists). A call refused before the environment was asked
  omits `resolutionFailed`: an argument is missing, blank, unknown or contradictory, or the environment
  cannot be resolved locally (an `environment-name` that is not registered, or an unusable clio settings
  file). Do what the error names before calling again: fix the argument, register the environment, or
  repair the settings file. When the error says a newer clio wrote the settings file, the file is intact:
  restart the resident clio process (the MCP session), then retry the same call. Only an omitted `package`
  resolves the current package; a blank `package` is refused.
  `package-name` - the key the tool returns, and the one `create-business-process` takes - is accepted as
  `package` with a warning in `warnings` (also `packageName` / `package_name`); a blank value, two spellings,
  or one next to `package` is refused.

What an external AI can practically do here:

- apply a shell background in one call: `set-background-image` with the local file (or with the
  `image-id` of an already-uploaded image) — the background data lands in the target package in the
  same call
- apply the product logos in one call: `set-logo` with `logo` for the whole product, plus a slot
  argument wherever a slot needs its own file (typically `dark-logo` with the light variant) — the
  logo data lands in the target package in the same call; the slot list and rules live in the
  `branding` guidance, including the package-notification contract (name the target package to the
  user)
- brand the browser tab in the same call: `set-logo` with `favicon` pointing at a square icon — the
  icon and its gate land in the target package too

Companion surfaces:

- `get-guidance name=branding` — the logo slots, the favicon, the background flow, and the license gate.
- `get-guidance name=theming` — colours, fonts, and custom themes.

### 13. Knowledge And Reference-Example Discovery

Clio keeps trusted knowledge catalogs on disk and exposes their registered reference examples
without cloning the example repositories. The example code itself may be entirely absent from the
local machine: discovery reads only active, locally cached, signed knowledge catalogs.

- `list-knowledge-examples` (`ReadOnly=true`, `Destructive=false`, `Idempotent=true`,
  `OpenWorld=false`, pure local) — returns every matching example with publisher/source provenance,
  use case, supporting capabilities, compatibility and trust metadata, repository entry points,
  and an immutable full commit revision. Optional `source`, `search`, `capability`, and `status`
  filters narrow the result and are combined with `AND`.

What an external AI can practically do here:

- discover all vetted examples known to the active catalogs before downloading any code
- search by primary topic or find different implementations that share a supporting capability
- inspect the repository URL, entry points, compatibility notes, and exact revision
- decide whether a relevant repository should be cloned or otherwise pulled using an external Git
  or workspace mechanism

Important behavior:

- listing never contacts Git, NuGet, or a referenced example repository and never clones code
- example repositories do not need to be installed locally to be discoverable
- the catalog itself must already be cached; use the knowledge lifecycle commands to install or
  update trusted source catalogs
- invalid cached catalog entries are reported as diagnostics rather than silently trusted

### 14. Web Service Registration (ENG-105475)

These tools let an agent register and maintain the REST or SOAP web service a business process calls with the
Call web service element, so a task that names an unregistered API no longer stops at "register it in
Studio first". They call the platform contracts the Studio web service designer itself uses
(`ServiceSchemaRequest`, `ServiceDataContract`, `CheckUniqueSchemaName`, `CallServiceSchemaService`,
`DownloadWsdlEndpoint`), need no package on the target, and are non-resident (discovered through
`get-tool-contract`). Every one except `list-web-services` requires the environment user to hold `CanManageSolution`, which clio checks itself
because the platform's save and read paths do not.

- `register-web-service` (`ReadOnly=false`, `Destructive=true`, **environment-sensitive**) — creates a REST, SOAP 1.1 or SOAP 1.2 service (code with the schema-name prefix, base URI, optional caption and description, methods, request and response parameter trees, authentication; for SOAP `type`, `namespaces`, per method `message-element` and `soap-action`, per parameter `soap-header` and `sequence-element`) in a named package. A SOAP definition the platform would save and then fail every call with (an undeclared prefix, no default namespace, a JSONPath response path, a name the platform cuts) is refused, and a SOAP base URI is stored as given. The platform's save validates nothing and overwrites an existing schema of the same name, so clio enforces Studio's rules, refuses a taken code, and refuses every credential value: basic/digest credentials and cookie, key, token or Authorization defaults are system-setting codes only, and so is a header or soap-header default that looks like a key or sits under a credential-like soap-header parent (a plain one such as `Accept-Language: en-US` is allowed); the setting must exist.
- `list-web-services` (`ReadOnly=true`) — the registered services (code, caption, `REST`, `SOAP 1.1` or `SOAP 1.2`, package, base URI), read from `VwWebServiceV2`; the base URI is taken from the schema metadata with any user information removed and a key kept in its query masked, and nothing else from the metadata is returned. `filter` keeps the services whose code, caption or package contains the text (ignoring case); a list over the inline reply budget (`McpResultSize.InlineReplyBudgetBytes`, 18,000 bytes) is cut, with a notice to narrow it with `filter`.
- `describe-web-service` (`ReadOnly=true`) — one service with its parameter trees, REST, `SOAP 1.1` or `SOAP 1.2`; a SOAP service adds its namespaces (default first), each SOAP method its `message-element` and `soap-action` in place of `uri`, and SOAP parameters `soap-header` and `sequence-element` where they apply. Authentication values and constant defaults of cookie or credential-like parameters, and header or soap-header constants that look like a key, are masked, and so is the value of a key kept in the query of the base URI, a method `uri`, a `soap-action`, a namespace `uri` or a SOAP `message-element` (any value under a credential name, or a 16+ character `sig`, `sas`, `code`, `appid`, `sign` or `hmac`; `&` and `;` separators and a fragment included) as `[masked]`; `list-web-services` masks the base URI the same way. The tools never write such a key: `register-web-service` and `modify-web-service` refuse it (also as a query parameter's constant, as the constant of a path parameter whose `{placeholder}` is a key's whole value, and in a namespace `uri`), read with the same scanner, and a `setMethod`, `setBaseUri` or `setNamespaces` that sends `[masked]` back is refused too. Parameters are listed in stored order, the order a SOAP call writes them. `usages: true` scans process metadata for the service UId and lists the calling processes and Call web service elements; a process that names the service but cannot be parsed is listed as calling every method. `methods` narrows the reply to the named method codes (and their usages); a code the service does not have is refused with the codes it has. A reply over the inline reply budget (18,000 bytes) gives as many methods in full as fit, in priority order and skipping one that no longer fits in the room left (a single method is always returned whole), and lists the rest by code with their parameter counts in `methods-not-shown`, with a notice to read them with `methods`; usages that still do not fit are cut with a notice. `register-web-service` and `modify-web-service` replies are narrowed the same way, `modify-web-service` keeping the methods its operations add or replace in full first. The narrowing is applied by the MCP tool, never inside the designer, so read-wsdl with `service-code` still matches every existing method.
- `modify-web-service` (`ReadOnly=false`, `Destructive=true`) — ordered `addMethod` / `setMethod` / `removeMethod` / `setBaseUri` / `setRetryCount` / `setAuth` (`none` also clears `use-auth` on every method) / `setDescription`, and for a SOAP service `setNamespaces` (a prefix a kept method uses must stay) and `setType` (SOAP 1.1 ↔ 1.2 only); those two and a new base URI count as changing every method, new authentication as changing the methods with `use-auth` (judged by the service before and after the whole call; `setRetryCount` never); existing UIds are kept. A change to a method that a process calls is refused, naming the processes and what changes, unless `acknowledge-usages` repeats them after the user agreed. After a change of the authentication, a notice names the methods with `use-auth` false, which send none.
- `test-web-service-method` (`ReadOnly=false`, `Destructive=true`, `OpenWorld=true`) — one real request through a method (any method but a REST GET - POST, PUT, PATCH, DELETE, an unknown verb and every SOAP method - can change data on the API's side, so such a call is refused with `confirmation-required: true` and nothing is sent until it carries `user-confirmed: true`, which the agent sets only after the user's explicit yes - a request to test is not a confirmation; a GET needs none); returns the status, the body and `response-values` (the response parameters as the platform parsed them), never headers. Values sent from system settings (in a JSON body, an XML or SOAP body and its Header, the URL, headers or cookies), `Authorization`, secret constants and the keys kept in the queries of the stored base URI, method `uri` and `soap-action` are masked in the body, the error and `response-values`, where a response parameter with a setting or secret default, a cookie or a credential-named header is also masked by code (values longer than the body limit are omitted, `response-values-omitted: true`); when such a value cannot be located in what the platform reports as sent, or the body is neither JSON nor XML, only the status comes back. After that masking, a reply over the inline reply budget (18,000 bytes) has its body cut to the longest start that fits (`response-body-truncated: true`) and, when the parsed values alone leave no room, the values omitted. A response parameter of an XML response whose path is a JSONPath reads nothing; describe and the test call name it in `notices`. A REST xml method cannot be test-called (the platform's "Rest:Xml"); the error names the process `RequestBody` route. `parameters` takes a text, number or boolean for a scalar, a JSON array of them for a body array, and a JSON array of objects by field code for an array of objects (arrays inside items alike), sent through the platform's `value` and `nested` members as Studio's Send test request sends them; a path, query, header or cookie value is one text even when marked as an array, and a single Object parameter takes no value. A setting-bound body value, an array item field included, that cannot be found in the JSON body or the SOAP envelope withholds the response as well. A code the method does not have, at any level, a field given twice and a misshapen value are refused before anything is sent.
- `read-wsdl` (`ReadOnly=true`, `OpenWorld=true`, **environment-sensitive**) — turns a SOAP WSDL 1.1 document into ready `register-web-service` arguments the way Studio's SOAP quick setup builds a service, and saves nothing. `wsdl-url` is downloaded by the stand through Studio's own endpoint (`DownloadWsdlEndpoint.GetXmlSchemaFilesContent`, which follows the `schemaLocation`s and turns non-ASCII text into `?`), never by clio; `wsdl-files` reads absolute local paths (the WSDL and the schemas it imports; DTDs, network paths and non-regular files refused, and refused altogether over HTTP). One argument object per SOAP 1.1 and SOAP 1.2 port, `studio-pick` on the one Studio would create (the SOAP 1.2 port when both exist; HTTP ports dropped), codes from the schema-name prefix and the full WSDL names in PascalCase that stay the same on every read (a number only on a collision), and `warnings` for what was not read and for a port the platform may not be able to call as described (SOAP 1.2: the action goes only as a `SOAPAction` header, which WCF ignores; WS-Addressing required: no `wsa:` headers are written; WS-Security message security: not callable), naming a SOAP 1.1 port of the same service, scheme and host to register instead, or one elsewhere with the difference (for a plain SOAP 1.2 port only when WCF wrote the WSDL; elsewhere, an ASMX service among them, as the way out of a failed test call); `code` carries the code the user named for a NEW service into the arguments (prefix checked; not with `service-code`), and a `service-code` that names no service is refused before the WSDL is downloaded, pointing to `code`; with `service-code`, operations that match an existing SOAP service's methods keep their codes (`existing-methods`). The parser is a C# port of Studio's wizard parser, checked against Studio's own output; where the wizard fails or writes a parameter the platform cannot send, it reads on and warns. A result over the inline reply budget (18,000 bytes) narrows in steps: with several ports, the port to register (the SOAP 1.1 port a warning says to register instead, else `studio-pick`) in full and the other ports by operation name; then operation names only (fewer names, then fewer warnings, while it is still over). When the reply does not fit, warnings take at most half the budget, the rest counted in one line, and one port with one operation is returned whole up to 120,000 bytes, since reading again cannot narrow it; `operations` and `port` narrow it.

### 15. Access Rights

What the environment's own user may do. Theme rights are read by `check-theming-access` (see Theming).

- `check-operation-rights`
  Read-only: for 1 to 20 system operation codes (for example `CanManageSolution`, `CanManageProcessDesign`),
  answers `{ success, operations: { <code>: true|false } }` through `RightsService.GetCanExecuteOperation`, so a
  caller learns before a write whether the site would refuse it for want of a right. A site error (an error body,
  a `null` answer) is `success: false` with `error`, never a `false` value. The site answers a code it does not
  know with an error ("Access is denied"), so one misspelled code fails the whole call. Codes are case-sensitive. Malformed codes (a code is a letter followed by 1 to 63 letters, digits or underscores)
  are refused before the site is asked.

### 16. Creatio.ai Sub-agent Authoring (ENG-110188)

The three tools are long-tail (reached through `clio-run`, contract from `get-tool-contract`) and environment-sensitive. `create-sub-agent` and `modify-sub-agent` are `ReadOnly=false`, `Destructive=true`, `Idempotent=false`; `get-sub-agent` is `ReadOnly=true`, `Idempotent=true`. They cover Workflows-mode Sub-agents only, the kind the Call Creatio.ai element calls. `create-sub-agent` and `modify-sub-agent` go through `CopilotIntentSchemaDesignerService`, the service the Sub-agent page uses; `get-sub-agent` reads through DataService only and cuts a list over the inline reply budget with a notice.

- `create-sub-agent` — creates a Sub-agent in an explicit writable `package-name` with code, caption, prompt, description, status (default Active) and typed inputs and outputs (the page's type lists; a collection for inputs only; a bare `Text` refused as ambiguous). Every check runs before `CreateNewSchema`, which already writes default rights: package writable, schema-name prefix (case-sensitive), a code no schema uses in any package and of any type, unique parameter names, and, for Active or In development, a caption that no other Active or In development Workflows Sub-agent shows in any active culture (trimmed, ignoring case), because a duplicate breaks the element's Sub-agent list for every user. After the save the element's list is read once and a break reported; In development without `CanDevelopAISkills` is saved with a notice. Answers the Sub-agent as it reads back (code, UId, package, caption, status, mode, inputs, outputs).
- `modify-sub-agent` — changes a Sub-agent by code: `GetSchema`, merge of the fields sent, full `SaveSchema`, so mode, LLM model and JSON response schema stay. `inputs`/`outputs` are complete lists; a listed parameter without type keeps its stored type (`Text` included). A Sub-agent in a read-only package (Creatio's or another vendor's) is changed through a replacement in an explicit writable `package-name` (an existing one there updated in place), reported with its package and the package dependency the save adds. When inputs or outputs change, the Sub-agent is deactivated or a replacement is saved, `callers` lists every process version that calls it, in all packages (version, active, writable), from a paged metadata scan shared with `describe-web-service` usages and cached per environment by `SysSchema.Checksum`.
- `get-sub-agent` — reads one Sub-agent by code with the values in effect (package, `writable`, caption, status, description, prompt, inputs and outputs with type, caption and description, replacements), or lists Workflows Sub-agents filtered by `search` (code or a caption in any culture), `package-name` and `status`. Reads through DataService only (`CopilotIntent`, `CopilotIntentParameter`, `SysSchema`, `SysLocalizableValue`), never through the designer, whose `GetSchema` writes rights for a product Sub-agent.

### 17. Process And Case Page Usages (ENG-94586)

- `find-process-page-usages` (read-only, long-tail via `clio-run`)
  Finds every process and case version with a step that opens a given page or works with a given object: Open edit page, Pre-configured page, Auto-generated page, User question and Verification action, in the process, an event sub-process or a case stage. Reads the metadata of every process and case through DataService in pages (the paged scan shared with `describe-web-service` usages and the Sub-agent callers). Each version carries its package, `writable`, `active-version` (`unknown` when the version list has no row) and `enabled` (the switch all its versions share); each step its page, `page-ui-type`, object, record type and `has-result-branches`. `step-totals` counts the steps of the reply by page type and active version, so an agent adds the replies up instead of counting. A call scans for at most 45 seconds (plus a few for names and versions) and ends the reply at a schema once it reaches the inline reply budget: `complete=false` with `continue-from`. Schemas that cannot be read are named in `unreadable-schemas`, an unknown page or object is refused before the scan, and `summary` says that nothing was found only when every schema the user can see was read in that call; schemas hidden by record rights on `SysSchema` are missed without a notice. `active-only` reads only the active versions of the processes and cases that are switched on (and schemas without a version row).
- `find-process-page-usages-to-file` (writes a local file only, long-tail via `clio-run`)
  The same search with the whole reply written to `output-file` as JSON; the answer has the totals, `complete`, `continue-from` and the path instead of the usages. For the steps of a whole site: no size limit ends a reply, only the 45 seconds, and the agent joins the files with a script instead of copying replies.

## Prompt Layer: What The AI Gets Beyond Raw Tools

The prompt layer does not add new execution power, but it materially changes how an external AI can reason about the surface.

The prompt layer acts as embedded operating guidance:

- page prompts teach a workflow: `get-tool-contract` -> `list-pages` -> `get-page` -> `component-info` -> `update-page` or `sync-pages`
- deployment prompts teach a workflow: `assert-infrastructure` -> `show-passing-infrastructure` -> `find-empty-iis-port` -> `deploy-creatio`
- FSM prompts encode the operational rule that mode changes should be followed by full compilation
- workspace prompts tell the AI when absolute local paths are required
- help lookup prompt teaches the AI how to read CLI help through resources
- schema and application prompts now point to a shared modeling guide for DB-first app creation, lookup design, defaults, batch-first workflows, and contract bootstrap through `get-tool-contract`

Important observation:

- prompts are workflow-oriented, not purely tool-oriented
- some prompts cover multiple tools in one narrative
- some tool families are guided indirectly rather than with one prompt per tool

## Resource Layer: What The AI Can Read

Clio owns a small fixed mechanics surface. Guidance and supporting reference content are discovered
at runtime from active trusted knowledge libraries, so the total resource count is intentionally dynamic.

- `docs://help/command/{commandName}`
  Generic command help lookup by CLI verb name or alias
- `docs://help/restart`
  Dedicated help resource for the restart command
- `docs://help/flushdb`
  Dedicated help resource for Redis flush help
- `docs://knowledge/{libraryId}/{itemId}`
  Canonical identity for one installed publisher-owned knowledge item
- `docs://mcp/guides/{...}` and `docs://mcp/references/{...}`
  Generic compatibility routes resolved only from legacy URIs declared by the publisher
- `resources/list`
  Paginated discovery for active guidance and supporting references, including publisher-owned title and description metadata

How an external AI should interpret resources:

- fixed Clio resources are command-centric and explain delivery mechanics
- knowledge-library resources carry workflow and domain guidance without requiring a Clio release
- source priority, participation, and topic pins resolve competing providers while namespaced URIs retain exact access

That means prompts and tool descriptions advertise when knowledge is needed, while active external
libraries own the detailed article content and discovery metadata.

## Instruction Ownership: What Should Move Into clio MCP

The most stable guidance candidates for MCP ownership are the instructions that describe the `clio` contract itself rather than one consumer repository's orchestration policy.

Good MCP-level candidates:

- transport and invocation contract such as stdio-only execution, exact discovered tool names, and kebab-case JSON argument naming
- DB-first semantics for schema tools, including the fact that successful schema mutations are immediately usable without a compile step
- batch-first workflow guidance such as preferring `sync-schemas` and `sync-pages` when the plan is already known
- application modeling rules tied directly to tool behavior, especially that `create-app` typically returns the canonical main entity for single-record-type apps
- lookup modeling rules tied directly to `create-lookup`, especially `BaseLookup` inheritance, inherited `Name` / `Description`, and `Name` as the display field
- default-value semantics that are tool-domain specific, such as seed rows not satisfying a `defaults to X` requirement without explicit schema or UI defaults
- page modification workflow guidance tied to MCP tools, for example `get-tool-contract` -> `list-pages` -> `get-page` -> `component-info` -> `update-page` or `sync-pages`

Guidance that should stay outside clio MCP:

- business-analysis flow, approval gates, and required plan document formats
- repository-specific artifact layout such as `output/<AppName>/...`
- consumer-specific evidence rules, sync-pages plan embedding, and final-report formatting
- repository naming policies that are not universally true for clio users, such as enforcing one custom prefix for every package, page, entity, and column
- orchestration-only concerns such as stale workflow state handling, internal script usage, and when the user should or should not see implementation internals

## External-AI Strengths Of This MCP

From an external AI point of view, the strongest aspects are:

- rich domain specificity for Creatio development instead of generic low-level primitives
- high-value read/write page tooling
- strong schema-design surface with both granular and batch operations
- built-in deployment preflight reasoning path
- local curated `component-info` catalog for Freedom UI work
- explicit workspace-aware flows for real source delivery
- broad use of structured responses in the newer tool families

## External-AI Friction Points And Rough Edges

This surface is powerful, but a third-party AI will still notice several inconsistencies.

### 1. ~~Mixed naming styles~~ (Fixed)

All tool names now use strict kebab-case. Previous inconsistencies such as
`restart-by-environmentName`, `StopAllCreatio`, and `show-webApp-list` have been
corrected to `restart-by-environment-name`, `stop-all-creatio`, and
`show-web-app-list` respectively. The tool has since been renamed again to its current
MCP name, `list-environments` (`show-web-app-list`/`show-web-app`/`env`/`envs` remain valid
CLI-only aliases of the `list-environments` verb, per `Commands.md`).

### 2. Mixed argument styles

Newer tools usually accept one structured args object with hyphenated JSON keys.

Older tools may expose flat scalar arguments such as:

- `environmentName`
- `userName`
- `isNetCore`
- `workspaceName`

Implication:

- external AI should inspect each tool schema literally
- argument-name conventions are not globally uniform

#### Accepted call shapes are wider than the published schema (ENG-95885)

For a **resident** tool whose only bindable parameter is a composite `args` record, the server accepts
BOTH shapes at runtime, even though `tools/list` still publishes `required: ["args"]`:

- wrapped — `{"args": {"<field>": "<value>"}}` — unchanged, byte-compatible
- flat — `{"<field>": "<value>"}` — rewritten into the wrapper on arrival, but only when EVERY
  top-level key is a wire property of the record; all of them move inside the wrapper together

The payload is classified, never wrapped blindly, so `tools/call` has three caller-facing error classes
beyond the deserialization diagnostics above:

- **unknown-argument refusal** — at least one top-level key is not a wire property, whether the whole
  payload is unknown or a real field sits beside a typo. Names the offending key(s) and lists the
  canonical fields; nothing runs. A tool that diagnoses unknown keys itself
  (`[McpRecoversUnknownArguments]`, today `get-tool-contract`) receives the payload instead.
- **ambiguous-shape refusal** — an `args` object AND extra top-level keys in the same payload. Refused
  with no silent precedence in either direction.
- **case-collision refusal** — two top-level keys differing only in casing, which therefore name one
  argument (names are matched case-insensitively). Refused for the same reason as the hybrid shape:
  both claim the same field and choosing between them is not the server's call.

An empty `{}` keeps today's missing-parameter error unless the tool declares
`[McpAcceptsEmptyArguments]` (today `list-apps`, `get-request-info`). An argument the tool binds as an
object but which arrives as a JSON string is refused with a shape-naming error and is never parsed.

`clio-run` is multi-parameter and is deliberately excluded from this normalization — it keeps its own
`{"command": …, "args": {…}}` recovery. The durable unmatched-name path is excluded too and stays
wrapped-only.

Authoritative statements: `ToolContractGetTool.AcceptedArgumentShapesHint` (agent-facing) and
[`spec/adr/adr-mcp-flat-argument-normalization.md`](../spec/adr/adr-mcp-flat-argument-normalization.md)
(the design record, including why the widening is a one-way door).

### 3. ~~Mixed metadata richness~~ (Fixed)

All lifecycle tools now declare explicit safety metadata (`ReadOnly`, `Destructive`,
`Idempotent`, `OpenWorld` flags). This includes:

- `start-creatio`
- `stop-creatio`
- `stop-all-creatio`
- `restart-by-environment-name`
- `restart-by-credentials`
- `clear-redis-db-by-environment`
- `clear-redis-db-by-credentials`
- `clear-themes-cache`
- `list-themes`
- `get-theme`
- `create-theme`
- `update-theme`
- `delete-theme`
- `check-theming-access`
- `check-operation-rights`

### 4. Mixed response shapes

Some tools are semantically typed.
Some are execution-log envelopes.

Implication:

- tool-calling planners should classify tools before using them in fully autonomous loops

### 5. Strong local-machine assumptions

Many workflows assume:

- local clio config exists
- absolute local workspace paths exist
- target environments are reachable from the local machine
- the MCP client can spawn a local stdio server

Implication:

- this MCP is ideal for local editor agents
- it is weaker for fully remote hosted agents with no local machine context

## Recommended Mental Model For Third-Party AI Integrations

If you are integrating another AI client with this MCP, the most reliable mental model is:

1. Treat `clio` MCP as a domain-specific Creatio operations API, not as a generic automation substrate.
2. Start with discovery and group tools into page, schema, workspace, application, infra, and runtime buckets.
3. Prefer the structured read tools before mutating anything.
4. Prefer batch tools such as `sync-schemas` and `sync-pages` when the workflow is already known.
5. Use prompts as recipes, not just as help text.
6. Use fixed resources for CLI help and discover current cross-tool guidance through `resources/list` or `get-guidance` from active trusted knowledge libraries.
7. Expect destructive power and local-machine side effects in many tools.

## Most Natural AI Workflows

The current surface is especially well shaped for these workflows:

- Freedom UI editing
  Discover a page, inspect it, inspect unfamiliar component contracts, then save the new raw body.
- Entity and lookup delivery
  Read schema state, apply column updates, or batch multiple schema actions through `sync-schemas`.
- Workspace delivery
  Create a workspace, add a package, hydrate configuration, push changes, and restore when needed.
- Deployment preflight
  Assert infra, filter to passing choices, choose an IIS port, then deploy.
- Operational maintenance
  Start, stop, restart, flush Redis, restore DB, compile, and toggle FSM mode.

## Source Of Truth For Future Updates

If this capability map drifts, the correct places to re-audit are:

- `clio/BindingsModule.cs`
- `clio/Command/McpServer/Tools/*.cs`
- `clio/Command/McpServer/Prompts/*.cs`
- `clio/Command/McpServer/Resources/*.cs`
- `clio.tests/Command/McpServer/*.cs`
- `clio.mcp.e2e/*.cs`

That is the real public surface. Everything else is commentary.
