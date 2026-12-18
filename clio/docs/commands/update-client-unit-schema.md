# update-client-unit-schema

## Command Type

    Development commands

## Name

update-client-unit-schema - Update the raw body of a client unit schema

**Aliases:** `client-unit-schema-update`

## Description

The update-client-unit-schema command saves the raw JavaScript body of any
client unit schema (classic 7x mixins, utilities, modules, or Freedom UI pages)
through the ClientUnitSchemaDesignerService. Unlike update-page, it bypasses
Freedom UI-specific marker validation, field-binding checks, and bundle merging,
making it suitable for classic 7x schemas and low-level Freedom UI edits.

Pass the new body directly via --body or point to a file via --body-file.
When both are provided, --body-file takes precedence.

When a schema name exists in several packages, the target is resolved
deterministically to the top (most-derived) layer — the same layer
`get-client-unit-schema` reads — so the update never writes to an arbitrary layer.
To write one specific existing layer instead, pass `--target-schema-uid` (the layer's
`schemaUId`, which must be a layer of `--schema-name`) or `--target-package-uid` (the
package whose existing layer is written; the command never creates a new layer).

### Guarded write

Pass the `checksum` that `get-client-unit-schema` returned as `--expected-checksum`
(MCP argument `checksum`). Right before the save, the command reads the server
checksum of the target layer; when it differs, the write is refused with the same
conflict shape `update-page` uses and nothing is written:

```json
{
  "success": false,
  "conflict": true,
  "conflictDetails": {
    "reason": "checksum-mismatch",
    "expectedChecksum": "...",
    "actualChecksum": "...",
    "expectedSchemaUId": "...",
    "actualSchemaUId": "...",
    "modifiedOn": "..."
  },
  "error": "Client unit schema 'UsrMyModule' was modified outside this session ..."
}
```

A blank server checksum is not treated as a conflict (`conflictCheck: not-applied`)
unless `--require-checksum` is set. With `--require-checksum`, a write without a
checksum is refused with reason `checksum-missing`, and a layer with a blank server
checksum with reason `checksum-unavailable`. A dry run performs the same check. Over MCP, an unknown or misspelled argument (for
example the CLI name `expected-checksum`) is refused before any read or write, so a
checksum is never silently dropped. A checksum or target passed blank (empty or
whitespace only) is refused before any request too, and so is an MCP `checksum`,
`target-schema-uid` or `target-package-uid` sent as an explicit JSON `null`: omit the
argument for an unguarded write instead.

The same schema UId can be stored in several packages, each row with its own
checksum. A guarded write (dry run included) therefore loads the layer first and
keeps its package through the whole operation: with `--target-package-uid` the
designer service must load that package's layer, or the write is refused; the
checksum is read for the same UId and package as the loaded layer; and a write
whose loaded layer names no package while the UId is stored in several packages
is refused instead of being compared with another package's checksum.

A guarded write (one that passes a checksum, a target or `--require-checksum`) returns
`schemaUId` and `conflictCheck` (`applied` or `not-applied`). After a real save (not a
dry run) it also returns `packageUId` and `newChecksum`; both are best-effort.
`newChecksum` is read after the save, so a save by another editor that lands in
between is reported as current. It is not a token for the next write: before chaining
another edit, re-read with `get-client-unit-schema` and pass the checksum it returns.
A call without these options sends the
same requests and returns the same fields as before.

The check and the save are two separate service calls (`SaveSchema` has no
conditional form), so a save that lands between them is still overwritten. A save
whose checksum was compared reports `conflictGuarantee: recheck-before-save`, the
same field `update-page` uses.

A body that is a client module (`define("Name", [deps], function(...) { ... })` whose
factory returns no page sections) is linted with the code-quality rules `validate-page`
applies to a module: function length, log-only catches, a bare numeric `comparisonType`,
sequential independent loads and hard-coded record ids. The findings come back in the
response's `warnings` and never block the save; the key is omitted when there are none.

## Synopsis

```bash
clio update-client-unit-schema [options]
```

## Options

```bash
--schema-name                      Client unit schema name (required)

--body                             New raw JavaScript body to save

--body-file                        Absolute path to a file whose contents are used as the
                                   new schema body. Takes precedence over --body

--dry-run                          Validate and resolve the schema without saving

--target-schema-uid                Exact schema UId (layer) to write, bypassing top-layer
                                   resolution. Must be a layer of --schema-name

--target-package-uid               UId of the package whose existing layer of the schema
                                   is written. Never creates a new layer

--expected-checksum                Checksum returned by get-client-unit-schema; the save is
                                   refused with a conflict when the server checksum differs

--require-checksum                 Refuse the write with a conflict when no expected
                                   checksum is passed or the server checksum is blank

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio update-client-unit-schema --schema-name UsrMyModule --body-file ./my-module.js -e dev
save the contents of my-module.js as the schema body in the registered dev environment

clio update-client-unit-schema --schema-name UsrMyModule --body-file ./my-module.js --dry-run -e dev
validate the schema can be resolved without saving it

clio update-client-unit-schema --schema-name UsrMyModule --body "define(..." -e dev
save an inline body for the schema

clio update-client-unit-schema --schema-name UsrMyModule --body-file ./my-module.js --target-schema-uid <schemaUId> --expected-checksum <checksum> --require-checksum -e dev
write that exact layer only if it has not changed since get-client-unit-schema returned the checksum
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#update-client-unit-schema)
