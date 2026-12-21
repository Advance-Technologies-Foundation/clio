# ADR: MCP tool facts — each tool says what it does

- **Status:** Accepted
- **Superseded in part by:** [adr-mcp-contract-single-source.md](adr-mcp-contract-single-source.md) (Proposed):
  `download-package` declares its facts by attribute; every other tool stays in the catalog.
- **Date:** 2026-11-14
- **Feature:** `mcp-tool-facts`
- **Spec:** [spec-mcp-tool-facts.md](../prd/spec-mcp-tool-facts.md)
- **Related ADR:** [adr-mcp-worker-execution-boundary.md](adr-mcp-worker-execution-boundary.md) — the
  `[McpToolExecution]` declaration this one is modelled on (rule 7: a routing decision is never inferred from the
  client-facing hints; here the reverse also holds: these facts are not inferred from the hints either).

---

## Context

An MCP host that runs clio for an AI agent decides, call by call, whether to let the call through, to ask the
person, or to refuse it. To decide, it needs to know what the call does. Today clio tells it three things:

- the standard MCP annotations `readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint` on the tools in
  `tools/list` (about 40 resident tools);
- `(R)` and `(D)` on each line of the `get-tool-contract` index, for all ~250 tools; most of them are reached only
  through `clio-run` and never appear in `tools/list`;
- prose in each tool's description.

That is not enough to decide on:

- `(D)` ("may delete or overwrite data") marks `create-app`, `create-lookup`, `create-entity-schema`,
  `sync-schemas` and `sync-pages` exactly like `delete-app` and `execute-sql-script`. A host that asks the person on
  every `(D)` asks on almost every build step.
- Nothing says that a call compiles or restarts the environment, which every user of it feels.
- Nothing says that a call acts on this computer rather than on the environment it names (installing Creatio,
  restoring a local database, updating clio itself, installing the toolkit into an agent's configuration), or that
  it shows or changes clio's registered environments and their credentials.
- A composite tool is one name for a read and a write: `manage-role` with `action: list` only lists roles, and with
  `action: delete` deletes one. A host that treats the tool as a whole asks for a change approval to list roles.

So hosts keep lists of clio tool names: regexes on the verb (`get-|list-|find-…` reads, `compile|restart|delete…`
heavy), a list of machine-wide tools and a list of connection tools. Every clio release that adds or renames a tool
makes such a list wrong, and a tool the list has never seen is either refused or misjudged.

## Decision

### D1. One reviewed catalog declares four facts per tool

`clio/Command/McpServer/Data/mcp-tool-facts.json`, embedded in clio, holds one entry per served tool, in the shape a
host receives (D3):

```json
"manage-role": {"effect": "destroy", "rebuilds-environment": false, "scope": "environment", "connections": "none",
  "by-argument": [{"argument": "action", "value": "list", "effect": "read"}, ...]}
```

`McpToolFactsReader` parses it into enums whose zero value is `Unspecified`, as in `[McpToolExecution]`: a field the
entry leaves out, or a value it misspells, reads back as `Unspecified` and fails the coverage test (D6) instead of
reading back as a plausible default. The facts were declared after reading what each tool's code does, not derived
from its name or hints.

A catalog, not an attribute on each tool method. The first cut put `[McpToolFacts(...)]` on all 250 methods; the
quality gate measured 15.3% duplication on new code (limit 3%), because the declarations sit in tool files that are
already alike, and its duplication engine treats string literals as one token, so no wording separates them. One
file is also one place to review every tool's facts side by side, and its shape is the published one.

| Fact | Values | Meaning |
|---|---|---|
| `effect` | `read`, `change`, `destroy` | `read` changes nothing in any environment, on the machine or in clio's settings. `change` creates something or changes only what the call names; replacing the content of the one thing it names is still a change. `destroy` removes something, overwrites more than the one thing the call names or data the caller did not name one by one (a package, a workspace, a database), or runs code, SQL or a process whose effect clio cannot bound. |
| `rebuilds-environment` | `true`, `false` | The call compiles the configuration, restarts or stops the application, installs packages or the process builder, flushes its cache or switches the file system mode. |
| `scope` | `local`, `environment`, `machine` | The widest place the call reads or changes. `local`: clio itself and the files the call names. `environment`: the Creatio environment the call names. `machine`: this computer beyond the files the call names (installed software and services, local Creatio instances, local databases, clio itself, the agents' configuration, knowledge sources, links between folders). |
| `connections` | `none`, `read`, `change` | Whether the call shows or changes clio's own connections: the registered environments and the credentials clio holds or creates for them. `read` returns them, or hands back a credential derived from one (a signed-in browser session, a token) without storing it; `change` registers, removes or edits one, or creates a lasting credential (an OAuth client) and hands it back. Resolving an environment name to sign in is `none`. |

Two things are deliberately not effects: writing a file or folder the call names in an argument (a
`get-...-to-file` tool that only reads the environment is a `read`), and clio's own caches and working files (page
baselines, the browser-session cache, logs, the telemetry outbox). Which arguments name a file on the host, and
whether clio reads or writes it, is a fact of its own, per argument (D8).

### D2. The tool's facts are the widest; argument entries only narrow them

A tool's entry gives the widest facts the tool has over every argument. A `by-argument` entry gives narrower facts
for one value of one argument: an `action` of a composite tool, or a flag such as `dry-run`. An entry must give its
`effect`; a field it leaves out takes the tool's value, and the published entry carries every field resolved.
`when-absent: true` marks the value a call gets when it leaves the argument out.

Entries count only when the call's arguments are the ones the tool's input schema lists: each spelled exactly like
that, sent once, and where the schema puts it (inside `args` for a tool whose arguments are one args record; for a call
through `clio-run`, directly in `clio-run`'s `args`). With any other name or place, no entry counts, `when-absent` ones
included, and the tool's facts apply. The rule is strict because clio binds such a call in different ways:

- a member of an args record binds in any letter case, and `McpToolErrorFilter` wraps a call that sends no `args`, so
  `odata-delete` with `Confirm: true` deletes;
- a separate parameter binds only by its exact name and anything else is dropped without an error, so
  `link-from-repository-by-environment` with `DryRun: true`, or with `dryRun` inside `args`, links for real.

A host that follows the rule needs to know neither.

An entry matches when the call carries `argument` with `value` (compared case-insensitively; a boolean as
`true`/`false`), or leaves `argument` out and the entry is `when-absent`. When none matches, the tool's facts apply.
When several match and one or more of them is a `read`, the call is a read and only the `read` entries count; otherwise
all of them count. Among the entries that count, the host takes the widest value of each fact.

A `read` entry therefore says more than the others: with this value the call writes nothing, whatever other arguments
of the schema it sends. This is a published promise that later versions keep, so once the names are checked, one
matching `read` entry is enough to clear a call. A value that writes nothing only together with another argument gets
no `read` entry; when a tool changes so that a value can write, its entry goes.
Declare one only where the command returns on the value before any write, or asks the site only to validate
(the dynamic-case tools' `dry-run`). The one exception is `test-web-service-method` without `user-confirmed`: it still
sends a GET to the external service, which the owner accepted (`adr-eng-105475-soap-web-service.md` D14).
`McpToolFactsRuleTests` lists each `read` entry that has a wider entry on another argument beside it, so a new pair is
reviewed. Up to 8.1.0.173 the rule was the widest of all matching entries; that made `set-object-rights` with
`preview: true` a change, because the arguments it leaves out match too.

Because an entry can only narrow, a host that ignores `by-argument` is never less careful than one that reads it.

### D3. Where a host reads them

- **`tools/list`**: each resident tool's `_meta["clio/facts"]`. Written once, as a post-configuration of
  `McpServerOptions`, after the SDK fills the tool collection and before the server serves a request.
- **`get-tool-contract` with `detail=facts`**: under `facts`, by tool name. Without `tool-names` it answers every
  tool the index lists, `get-tool-contract` itself, and each deprecated alias under its own name, so a host can look
  up whatever name a `clio-run` call carries. With `tool-names` it answers those, and a name that is no tool comes
  back in `not-found`. A feature-gated-off tool is absent, as it is from every MCP surface.

The published object:

```json
{
  "effect": "destroy",
  "rebuilds-environment": false,
  "scope": "environment",
  "connections": "none",
  "by-argument": [
    { "argument": "action", "value": "list", "effect": "read", "rebuilds-environment": false,
      "scope": "environment", "connections": "none" }
  ]
}
```

### D4. The agent-facing answers do not change

The line index, the `index-entries` objects and the contracts carry no facts. They are budgeted to the byte
(`ToolContractPayloadBudgetTests`): the object index sits within 256 bytes of its ceiling and ClioRing parses it;
the largest contract has 68 bytes of room. The facts of 250 tools are about 25 KB, which an agent does not need on
every discovery call. A host asks for them once.

### D5. Backward compatible

- `readOnlyHint` / `destructiveHint` keep their values and `(R)` / `(D)` their meaning, except where the review
  found a hint that under-reports. One tool was a `destroy` with `destructiveHint = false` and now says `true`,
  which only adds a `(D)`: `create-user-task`, which loads every file-system package into the database when a
  parameter direction applies. The line index pays for the marker from its legend, not from its ceiling.
  `install-gate` and `install-toolkit` stay non-destructive, as their tests pin: each replaces only the one thing
  it names (cliogate, the toolkit), so both are a `change` (`install-gate` with a rebuild).
- An older clio answers `detail=facts` with the default line index; the absence of `facts` is how a host tells.

### D6. A coverage test keeps it true

`McpToolFactsCoverageTests` fails when an enabled tool:

- has no catalog entry, or an entry that leaves a field out or misspells a value; and the catalog has no entry
  for a tool clio does not serve;
- has `readOnlyHint = true` but an effect other than `read` or a host path it may write, or is a `destroy` with
  `destructiveHint = false`;
- has `readOnlyHint = false` while its facts say it only reads and writes no host path, unless it is one of the
  named tools that hand out or drop a credential (`get-identity-assertion`, `get-browser-session`,
  `clear-browser-session`), each listed with its reason (D9);
- takes `confirm-value-rename` (a confirmed rename of a lookup value every record shares) with `destructiveHint = false`,
  unless it is listed in `ConfirmedLiveOverwrites` with its reason (D9); a listed tool that no longer takes the
  argument, is not a `change` or is marked destructive fails too;
- leaves any of the four MCP hints unset: an absent hint is MCP's default, not a statement clio made. The values of
  `idempotentHint` and `openWorldHint`, and `destructiveHint` on a `change`, are reviewed, not tested (D9);
- is a `read` that rebuilds the environment or changes connections (at tool level or in an entry);
- has an argument entry on an argument it does not take, a duplicate entry, two `when-absent` values for one
  argument, or an entry wider than the tool;
- is a method-level alias whose facts differ from its canonical tool's.

Each check also runs over synthetic tools, so a green result over the catalog is not vacuous.

### D7. The facts were reviewed from the code

All 250 tools were read from their method into the command or service it calls, against written definitions, not
inferred from names. Host-side name lists were used only as a cross-check; where they disagreed, the code won
(`update-client-unit-schema` matched a machine-wide `update-cli` prefix; `compile-status` matched `compile`;
`start-creatio` and `show-passing-infrastructure` reach this machine). Result: 117 `read`, 74 `change`, 59 `destroy`;
35 rebuild the environment; scope 21 `local`, 187 `environment`, 42 `machine`; connections 5 `read`, 8 `change`.
30 tools narrow their facts by an argument value: the `manage-*` composites by `action`, and `dry-run`, `preview`,
`confirm` / `confirmed` flags. A narrowing that needs two arguments, or a member of a nested array
(`sync-schemas` `operations[].type`), is not declared: the tool's widest facts apply.

### D8. Host paths: which arguments name a file or folder on this machine

clio's MCP server runs on the person's machine as that person, outside any sandbox the host keeps its agent in. An
argument such as `output-file` therefore lets the agent write where its sandbox would not. A host closes that by
keeping every such path inside the folder it allows, and to do it the host has to know which arguments are paths.
Hosts guessed from the argument's name (`...path`, `...file`, `...folder`), which is wrong both ways: `set-logo`'s
`logo` is a local image, and `get-package-file`'s `file-path` is a path inside a package on the environment.

So a tool's entry may carry two more lists:

```json
"host-paths": [
  { "argument": "repoPath", "kind": "folder", "access": "read" },
  { "argument": "environmentName", "kind": "folder", "access": "read-write", "or": "name" }
],
"not-host-paths": [
  { "argument": "file-path", "why": "a path inside a package on the environment" }
]
```

- **`host-paths`**: every argument whose value directs clio to a file or folder on this machine, whatever it is
  called. The value is a full path or a path relative to clio's working folder.
  - `kind`: `file`, `folder` (with everything below it) or `file-or-folder`.
  - `access`, the widest clio does there: `read`; `write` (creates or replaces what the path names and reads nothing
    that was there); `read-write` (reads and writes, or deletes there; also a folder clio only stores, for later
    calls to read and write in, as `reg-web-app` does).
  - `list: true`: the value holds several paths, as a JSON array (`read-wsdl` `wsdl-files`) or as one string
    separated by commas (`add-package` `build-zip-path`).
  - `or`: what the value may be instead of a path, which clio tells apart by the value's look: `name` (a registered
    environment, for the `link-from-repository-*` tools) or `url` (`install-toolkit` `repo`). A host that cannot
    tell treats the value as a path.
- **`not-host-paths`**: every argument whose name reads like a path and whose value is not one here, with what it
  is instead. It is published, so a host that still guesses by name has clio's answer for each name it would
  guess on.

Both are published with the other facts (D3), only when the tool has them; a tool with neither publishes exactly
what it published before. Argument names are as the caller writes them: inside `args` for an args-record tool.

What is deliberately not a host path:

- a plain name clio itself validates (no separator, no `..`, not rooted) and joins beneath a declared folder or a
  folder of its own: a package or binding name under `workspace-path`, `manage-user`'s `password-file` under
  clio's secrets folder. The folder it sits under is the declared path, and keeping the name inside it is clio's
  job, not the host's;
- content: a body, a script, a JSON value. One nested case reaches the disk and stays confined by clio: an image
  column's value in a data binding may be a file path, which clio reads only inside `workspace-path`;
- a nested member of an array or object (`rules[].condition...path` is a column path). Only top-level arguments and
  the members of an `args` record are declared.

What these facts do not say, and a host has to know:

- **A folder clio is given is only as confined as the path itself.** clio keeps what it writes below
  `workspace-path`, but it follows the path it was given: the host resolves links in the path and its ancestors
  before deciding the path is inside its folder.
- **An omitted path argument.** Where clio reads or writes when the argument is left out is not declared. Most
  optional paths then touch no file. Some fall back to a place the caller did not name: the workspace root above
  clio's working folder or the working folder itself (`get-page`, `sync-pages`, `update-page`, `export-schema`,
  `export-component-registry`, `get-classic-page-sources`, `generate-process-model`); a folder from clio's settings
  (`create-workspace`, `restore-db-by-credentials`, `restore-db-by-environment`); a folder beside the environment
  (`deploy-identity`). A host that owns clio's working folder covers the first group.
- **Names clio does not confine yet.** The review found arguments that are meant as names and are joined into a
  path without a check, so `..` or a rooted value leaves the folder: `package-name` of `new-test-project` and
  `create-user-task`; `schema-name` of `update-page`, `sync-pages` and `localize-page` (the page baseline folder);
  `packages` and the package names an environment returns in the `link-from-repository-*` tools; the last segment
  of a `repo` URL in `install-toolkit` / `update-toolkit` (cursor); `identitySiteName` and, without `zipFile`,
  `identityArchivePathInBundle` of `deploy-identity`. Each is a defect to fix in clio, not a host path to declare:
  declaring them would make the defect the contract.

The guard (D6) also fails when a tool has an argument whose name reads like a path (`path` or `file` anywhere; a
trailing `dir`, `directory`, `folder`, `destination`, `location` or `zip`) declared in neither list; when a
declaration names an argument the tool does not take, is made twice or both ways; when a host path leaves out or
misspells its `kind` or `access`, or names an alternative other than `name` or `url`; and when a `not-host-paths`
entry gives no `why`. The name pattern only catches a new look-alike. A path under another name (`logo`, `repo`,
`name`) is found by reading the code, as all of them were: 85 host paths on 66 tools, 10 look-alikes.

### D9. The MCP hints follow the facts; the facts are the mark for acting on this machine

clio publishes the standard MCP hints on every tool, and its own facts; a host that runs clio for an agent reads both
from the clio it pins, and keeps any name table of its own only as a cross-check. The MCP specification calls every hint a hint, to be trusted only from a trusted server: a host that
pins clio trusts it.

- **`readOnlyHint`** is MCP's "does not modify its environment": `true` exactly when the facts say `read` and no host
  path may be written. A `get-...-to-file` tool, a `read` that writes the file its call names, is `false`. Three tools
  are `false` though their facts say they only read: each hands out or drops a credential, which the facts do not count
  (clio's own caches are not an effect): `get-identity-assertion` issues a signed assertion, `get-browser-session` signs
  in and keeps the cookies, `clear-browser-session` deletes them. For these three the hint is the only signal: the
  facts carry no credential field.
- **`destructiveHint`** is clio's `(D)`: `true` for every `destroy`, and for a `change` that overwrites or replaces what
  is on the environment (`update-page`, `sync-pages`); `false` for a `change` that only adds there (`odata-create`,
  `create-schema`), and for a tool whose only overwrites are the files its call names or clio's connections
  (`build-theme`, a `read` that rewrites its output folder; `reg-web-app`, a `change` that updates a registered
  environment): those are in `host-paths` and `connections`.
  It cannot tell a create from a delete; `effect` can.
  One named exception: `modify-dynamic-case-as-new-version` adds an inactive case version and stays `false`, although
  a confirmed stage value rename (`confirm-value-rename`) renames a lookup value for every record at once. The hint is
  static, so `true` would put every call behind destructive consent, the dry run and the common add-only write
  included, for an overwrite that the server refuses without the confirmation and that the description and the guide
  say to confirm only after the user's yes (ENG-106400, owner's decision). `modify-business-process-as-new-version`
  follows the same reasoning for a `setTracing` operation beside real edits, which switches tracing for the whole
  family at once. The coverage test (D6) keeps the exception listed and true.
- **`idempotentHint`** and **`openWorldHint`** are stated on every tool. clio reads a Creatio environment as a closed
  domain (`openWorldHint=false`), and a tool that reaches outside clio and its environments as an open one, for example
  a download or a fetch (`install-toolkit`, `update-knowledge`), a font probe (`build-theme`, `create-theme`), a web
  service (`read-wsdl`, `test-web-service-method`), telemetry, and `clio-run`, which runs any tool.
- **Reaching the machine** is in the facts: `scope: machine` for a call that reaches installed software, services,
  local Creatio instances or clio itself (a read included; `effect` says whether it changes anything), and `host-paths` for the arguments that name a file or folder there, with the
  access. A host reads them from `_meta["clio/facts"]` and `get-tool-contract` `detail=facts` (D3); no second mark is
  added, so the two cannot disagree.

## Alternatives considered

- **Derive the facts from the name or the hints.** That is what hosts do today, and it is the problem.
  `readOnlyHint` is `false` for every tool that writes a file the call names, and `destructiveHint` cannot tell a
  create from a delete.
- **Only the standard MCP annotations.** They exist and stay, but they have no scope, no rebuild, nothing about
  connections and nothing per argument value, and `tools/list` holds only the resident tools.
- **Put the facts on every index entry and contract.** Rejected by D4: it moves every byte budget and the shape
  ClioRing parses, for information an agent does not need on every call.
- **One `scope` set (`environment` + `machine` + `connections`).** Two fields read more simply: `scope` is where the
  call acts (the widest), `connections` is whether it touches clio's own connections. `deploy-creatio` is
  `machine` and `connections: change`, and a host can act on either.

## Consequences

- A host can classify any call of any current tool from clio's output alone, and a new clio tool works in a host
  the day it ships.
- Adding a tool now means declaring its facts; the coverage test says so by name.
- Follow-ups, each its own change: confining the names D8 lists as not confined yet; saying where an omitted path
  argument falls back to; a guide in the knowledge library that needs a newer clio than the one serving it saying
  so up front.
