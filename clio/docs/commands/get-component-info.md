# get-component-info

## Command Type

    General

## Name

get-component-info - Get curated Freedom UI component metadata by component
type or list the catalog.

## Description

The get-component-info command exposes the same curated Freedom UI component
catalog that the MCP `get-component-info` tool serves to AI clients, but as
a regular CLI verb. It supports two modes:

- **List mode** (default): grouped catalog summary by category, optionally
  filtered with `--search`. The list response also carries a `composites`
  array (see below) and flags composite-only components with `compositeOnly`.
- **Detail mode**: full metadata for a specific component type passed as the
  first positional argument.
- **Composite mode** (`--composite <caption>`): assembly docs for a composite
  Designer element. Mutually exclusive with the positional component-type.

### Composites and `compositeOnly`

Some Designer elements are not standalone components but pre-built combinations
of several components, so they have no `componentType` of their own. They are
surfaced in a top-level `composites` array (`{ caption, description, docs }`) in
list mode — read that array to discover which composites exist for the resolved
version — and fetched by caption with `--composite "<caption>"`, which returns a `mode:"composite"`
response carrying the composite's assembly docs. A `--composite` lookup whose
docs all fail to load sets `documentationUnavailable: true` so a transient docs
fetch failure is distinguishable from a composite that genuinely ships no docs.

Any detail response whose entry declares documentation also carries
`documentationSource` — `local`, `cache`, `cdn`, `mixed` when the declared files
came from different tiers, or `none` — and, while a local-file override is active,
`documentationWarning` naming any declared file missing from the working copy. The
same two fields are emitted by `get-request-info`.

A component with no standalone Designer toolbar presence carries
`compositeOnly: true` (with `compositeOnlyHint` on detail). Composites carry no
machine-readable list of their member components, so the hint encodes a decision
rule rather than naming the owning composite: discover composites in list mode,
confirm membership by reading each candidate's recipe (`--composite "<caption>"`),
build the composite when one assembles this component, and otherwise build the
component directly as a fallback — only when the component's own applicability
(`appliesToCustomEntities` / `entityCouplingNote`) allows it. This CLI verb and the
MCP tool stay in lockstep on composites; both share the same catalog and response
builders.

When a positional `component-type` is not a known component it is resolved by
name and description rather than dead-ending: it first matches components (by
type, description, synonyms, use-cases); if none match it matches composites by
caption/description; only when neither matches does it fall back to the
closest-type shortlist. So passing a composite's caption as the component-type
(e.g. `clio get-component-info "Expanded list"`) returns a not-found response
that routes you to `--composite "Expanded list"` for the assembly recipe — an
agent reaching for the human label still finds the composite instead of
hand-building it. The closest-type shortlist is capped at 8 entries.

The catalog is read from the file cache first, then fetched from the CDN on a
cache miss. Stale cached registries are returned immediately and refreshed in
the background. If the requested version is unavailable, clio tries `latest`
through the same cache/CDN chain. If neither version is available, the lookup
fails; there is no embedded snapshot fallback (see `component-registry-refresh`
for cache control).

For local payload iteration, point `CLIO_COMPONENT_REGISTRY_LOCAL_FILE` at a
`ComponentRegistry.json` on disk — it short-circuits every other tier
(`source=local`) and is re-read on every call. It also covers the long-form
documentation: `references.docs[]` is resolved against that file's directory
(`<dir>/docs/my-widget.component.md`), the published copy is never substituted for
a file you have not generated yet, and the response reports
`documentationSource` (`local` | `cache` | `cdn` | `mixed` | `none`) plus a
`documentationWarning` naming any declared file missing from the working copy —
see `component-registry-refresh` for the full rules. The version to load is
chosen by:

1. `--version <semver>` — explicit override (highest priority).
2. `--environment <name>` or `--uri ...` — probe the environment for its
   core version to pick the matching catalog. The probe uses the standard
   `ApplicationInfoService` (no cliogate required — an authenticated session
   is enough) and falls back to the cliogate `GetSysInfo` endpoint only if
   that yields no version. This means version-accurate results work on
   environments without cliogate installed.
3. Neither — default to `latest`.

`--version` and `--environment` (or `--uri`) are mutually exclusive.

Pass `--schema-type mobile` to query the mobile component registry instead
of the default web one. It uses the same cache/CDN lookup and version-resolution
rules, with a separate mobile cache and `MobileComponentRegistry.json` payload.
Use `CLIO_MOBILE_COMPONENT_REGISTRY_LOCAL_FILE` for a local mobile registry
and its `mobile-docs/` tree.

With `--schema-type mobile` the response also has `customComponents`: the custom
(`usr.*`) components that the `module-manifest.json` files of the local clio workspace
declare, each with `componentType`, `module`, `inputs`, `outputs` and `manifest`. An
absent field means "not known", an empty list means "none". `--workspace-path` (MCP
`workspace-path`) names the workspace; without it the workspace is searched from the
current directory upwards. `customComponentsWarnings` says when no workspace was found
or a manifest is not used. `--search` filters the custom components too, and a declared
`usr.*` type gives a detail response.

Output defaults to JSON (identical to the MCP tool's response shape,
including the long-form `documentation` field built from any
`references.docs[]` markdown files) so the result pipes cleanly into `jq`
and other scripting tools. Pass `--pretty` for a human-readable text
rendering on stdout — the docs block surfaces under a `documentation:`
section.

Over MCP, `get-component-info-to-file` takes the same arguments plus `output-file` and writes the
`documentation` markdown to that file instead of returning it. The response is the
`get-component-info` response with `documentation` replaced by `documentationFile` (the path) and
`documentationSections` (the markdown headings). `get-request-info-to-file` does the same for
`get-request-info`. The file is confined to the workspace or the OS temp directory and must not
exist yet.

Detail responses additionally carry the producer's **selection-metadata**
when it is published for the component:

- `whenToUse` / `whenNotToUse` — one-line "pick this when…" / "do NOT pick
  this when…" guidance. Use them to choose between visually similar
  components that look alike but differ in behavior.
- `synonyms` / `useCases` — alternate names and concrete scenarios. These are
  also folded into `--search` matching, so an informal term like `table`
  surfaces `crt.DataGrid`.
- `appliesToCustomEntities` — `false` marks an entity-coupled component that
  cannot be built on a custom entity; `entityCouplingNote` explains why.

Each field is omitted when the producer published none; under `--pretty` they
render directly beneath the `description:` line.

The web-catalog response carries `resolvedTargetVersion` and `resolvedFrom`
markers (`"environment"` | `"environment-superset"` | `"latest-fallback"`) so
consumers can tell when the catalog actually matched the requested target
version (`environment`), when the version was known but its exact catalog was
unavailable so `latest` stood in (`environment-superset`, a soft caveat), and
when the version could not be determined at all (`latest-fallback`, the hard
stop).

When `resolvedFrom` is `"latest-fallback"` the response also carries a
`versionWarning` string. `latest` is a superset of every GA version, so a
component listed under fallback (for example a freshly shipped `crt.Switch`)
may not exist in the target environment's actual platform version and a page
built against it can fail to render at runtime. Pass `--version` or
`--environment` (the MCP tool accepts `environment-name`) to scope the
catalog to a real version; the warning is omitted once `resolvedFrom` is
`"environment"`. Under `--pretty` the warning renders on a `WARNING:` line
beneath the header; on `latest-fallback` the machine-readable markers below are
appended to that same line
(`[requiresVersionConfirmation=true; resolvedFromReason=...]`) so the human view
reaches parity with the JSON consumers.

Alongside the prose `versionWarning`, a `latest-fallback` response also sets
two machine-readable markers so a consumer can branch programmatically instead
of parsing text:

- `requiresVersionConfirmation: true` — the hard stop. The version is unknown,
  so the consumer must tell the user and request explicit confirmation before
  proceeding against `latest`; it is emitted only on `latest-fallback` and
  omitted on `"environment"` / `"environment-superset"` (both have a known
  version).
- `resolvedFromReason` — a kebab-case classification of why the version could
  not be determined: `probe-error` (transient — a retry or a reachable
  environment may resolve it), or the stable `no-active-environment` /
  `core-version-missing` / `core-version-unparseable`. Use it to decide whether
  a retry is worthwhile or a clearer input (an explicit `--version`) is needed.

The MCP `get-component-info` tool mirrors this resolution 1:1 and accepts the
same per-call selectors — `environment-name` (preferred), `version`, or
`uri`/`login`/`password` as an emergency fallback. Prefer passing the same
`environment-name` you edit pages on so the catalog matches that
environment's real component set.

## Synopsis

```bash
get-component-info [<component-type>] [--composite <caption>] [--search <keyword>] [--version <semver>] [--environment <name>] [--schema-type <web|mobile>] [--workspace-path <path>] [--pretty]
```

## Aliases

component-info

## Options

```bash
<component-type>                   First positional. Freedom UI component
                                   type (e.g. crt.TabContainer). Omit or
                                   pass 'list' to return the grouped catalog.

--composite                        Composite Designer-element caption (e.g.
                                   'Expanded list'). Returns the composite's
                                   assembly docs. Mutually exclusive with the
                                   positional component-type.

--search                           Keyword filter applied in list mode (filters
                                   components AND composites) and in not-found
                                   suggestions.

--version                          Explicit catalog version to load
                                   (3-part semver, e.g. 8.3.4). Mutually
                                   exclusive with --environment. Default: latest.

-e, --environment                  Registered environment name to probe via
                                   cliogate GetSysInfo for the platform
                                   version.

-u, --uri                          Application URI (alternative to
                                   --environment for ad-hoc probes).

-l, --login                        User login (when probing by --uri).

-p, --password                     User password (when probing by --uri).

--pretty                           Emit a human-readable text block on
                                   stdout instead of JSON.

--schema-type                      Component registry to query: 'web'
                                   (default) or 'mobile'. Both honor
                                   --version/--environment.

--workspace-path                   With --schema-type mobile: the clio
                                   workspace whose module-manifest.json
                                   files declare the custom (usr.*)
                                   components. Default: searched from the
                                   current directory upwards.
```

## Examples

```bash
# Grouped catalog (JSON)
clio get-component-info

# Detail for one component
clio get-component-info crt.TabContainer

# Filtered list
clio get-component-info --search menu

# Explicit version
clio get-component-info crt.Button --version 8.3.4

# Probe the active environment for its platform version
clio get-component-info crt.Input --environment dev

# Pretty text output for humans
clio get-component-info crt.Button --pretty

# Composite Designer element (assembly docs)
clio get-component-info --composite "Expanded list"

# Mobile catalog
clio get-component-info --schema-type mobile
clio get-component-info crt.Toggle --schema-type mobile
clio get-component-info usr.DealSummary --schema-type mobile --workspace-path C:/work/my-app

# Pipe into jq
clio get-component-info | jq '.groups[].items[].componentType'
```

## Exit codes

| Code | Meaning |
|------|---------|
| 0    | List returned successfully, or detail found. |
| 1    | Unknown component type, `--version`/`--environment` conflict, or catalog load failure. |
