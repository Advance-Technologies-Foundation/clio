# get-client-unit-schema

## Command Type

    Development commands

## Name

get-client-unit-schema - Read body and metadata of a client unit (JavaScript) schema on a remote Creatio environment

**Aliases:** `client-unit-schema-get`

## Description

The get-client-unit-schema command reads the body and metadata of an existing client unit
(JavaScript) schema on a remote Creatio environment via ClientUnitSchemaDesignerService.
The schema is resolved by name (ManagerName=ClientUnitSchemaManager) and the full schema
descriptor (UId, name, caption, package, body, etc.) is returned. No local workspace files
are created or modified.

Provide either `--schema-name` (resolved to the top/most-derived layer of a multi-layer classic
schema) or `--schema-uid` (fetches that exact schema UId directly, bypassing name resolution).
`--full-hierarchy` additionally returns the localizable strings merged across the full
inheritance/package hierarchy, each with its `parentSchemaUId` provenance.

The response also carries the returned layer's `schemaUId`, `packageUId` and `checksum`
(`SysSchema.Checksum`). Pass them unchanged to `update-client-unit-schema` as
`--target-schema-uid` and `--expected-checksum` (MCP: `target-schema-uid`, `checksum`) so the
write is refused with a conflict when the layer changed since this read. The checksum is read
before the body, so a save landing between the two reads can only cause a spurious conflict,
never a silent overwrite. `packageUId` and `checksum` are best-effort: they are omitted when the
lookup fails or the server has no checksum, and the read still succeeds. The same schema UId can
be stored in several packages; `checksum` is returned only from the row whose package matches the
package of the returned body, and omitted when no row can be matched to it.

`caption` holds one culture's text: the connected user's profile culture, else `en-US`, else the
first culture the designer service returned. A culture in which the schema has no caption of its own
can carry a caption from another schema in its hierarchy (for example the page template), so read
per-culture texts from the localizable strings rather than from `caption`.

When `--output-file` is set, the schema body is written to the specified file and the body
field is omitted from the response JSON printed to stdout. This keeps the terminal output
small and makes it easy to edit the body locally before piping it back through
`update-client-unit-schema`. Because the command is MCP-callable, the output path can be
supplied by an agent rather than typed at a shell, so it is confined to the workspace anchor
or the OS temp directory — a path escaping both (a `..` traversal, an absolute system path, or a
symlink whose real target escapes) is rejected before any write. The write is additive: an
`--output-file` that already exists is refused rather than overwritten, so the tool cannot clobber
an existing file (remove it or choose a new path to re-run).

## Synopsis

```bash
clio get-client-unit-schema [options]
```

## Options

```bash
--schema-name                      Client unit schema name (required unless --schema-uid
                                   is provided)

--schema-uid                       Fetch this exact schema UId directly, bypassing name
                                   resolution. Use to target a specific layer of a
                                   multi-layer classic schema deterministically

--full-hierarchy                   Also return the localizable strings MERGED across the
                                   full inheritance/package hierarchy (each with its
                                   parentSchemaUId provenance). The body stays this
                                   schema's own top layer. Default false

--output-file                      Optional absolute path. When set, the schema body is
                                   written to this file and the body field is omitted
                                   from the response JSON. Confined to the workspace or
                                   the OS temp directory; an existing file is not overwritten

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio get-client-unit-schema --schema-name UsrMySection -e dev
# Print body and metadata of UsrMySection from the dev environment

clio get-client-unit-schema --schema-name UsrMySection --output-file /tmp/UsrMySection.js -e dev
# Save the body to /tmp/UsrMySection.js; response JSON omits the body

clio get-client-unit-schema --schema-uid 8be946f9-... -e dev
# Fetch an exact schema UId directly, bypassing name resolution

clio get-client-unit-schema --schema-name UsrMySection --full-hierarchy -e dev
# Also return localizable strings merged across the full package hierarchy

clio client-unit-schema-get --schema-name UsrMySection -e dev
# Same as the first example using the alias
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#get-client-unit-schema)
