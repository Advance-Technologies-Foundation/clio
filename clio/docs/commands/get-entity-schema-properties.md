# get-entity-schema-properties

## Command Type

    Development commands

## Name

get-entity-schema-properties - Get properties from a remote Creatio entity schema

## Synopsis

```bash
clio get-entity-schema-properties [OPTIONS]
```

## Description

Loads entity schema properties from the remote Creatio environment and prints a
human-readable schema summary with package, parent schema, primary columns,
column counts, indexes, major schema flags, and grouped own and inherited
column listings.

There are two modes, selected by the presence of `--package`:

- **Merged / effective (no `--package`)** — returns columns from **all** package
  layers, including custom columns added in packages other than the one that
  defines the schema. This is the recommended mode for column discovery and is
  sourced from the runtime schema. Most schema-level metadata (title, extend
  parent, db view, track changes, virtual, show in advanced mode, the
  administration flags) and every column's `indexed` flag are authoritative in
  this mode; a few fields are not exposed by the by-name runtime endpoint and are
  reported as `null` so absence is machine-distinguishable (see Notes).
- **Single package layer (`--package` supplied)** — returns only that package
  layer's slice plus **every** schema-level field (parent schema name, indexes,
  SSP availability, and the other schema flags).

Merged mode reports the effective `use-live-editing` (**Enable live data update**),
the value the runtime uses, at the cost of one extra designer read
(`EntitySchemaDesignerService.svc/GetSchema` with `useFullHierarchy`). A package layer
switches the flag off only when it depends on the package that holds `true`; written
anywhere else, `false` persists in that layer and changes nothing the runtime sees
(measured on Creatio 10.2.1166 and 10.3.1314, 2026-12-09). The merged value is `null`,
displayed as `<unknown: the site did not return the full-hierarchy value>` in the CLI,
when that read fails or the site does not confirm it composed the full package hierarchy
(`Feature-AutoAddPackageDependencies` off) — an answer without that confirmation is
trusted in neither direction.

When you supply `--package`, `use-live-editing` reports the selected layer as its own
dependencies see it, which can differ from the effective value in either direction.

This is the canonical verification path after create-entity-schema.
Structured output includes `virtual`, which is `true` when the schema has no physical database table.

## Options

```bash
--package              Optional target package name. Omit for the merged
                       all-packages view; supply only to inspect a single
                       package layer's slice.
--schema-name          Entity schema name (required)
--required-only        Return only columns marked required (default false)

Environment options are also available:
-e, --Environment      Environment name from the registered configuration
-u, --uri              Application URI
-l, --Login            User login
-p, --Password         User password
```

## Examples

```bash
# Read the merged/effective schema across all packages (recommended for column discovery)
clio get-entity-schema-properties -e dev --schema-name Account

# Read only required columns
clio get-entity-schema-properties -e dev --schema-name Contact --required-only

# Read a single package layer's slice (its own use-live-editing, not the effective value)
clio get-entity-schema-properties -e dev --package Custom --schema-name UsrVehicle
```

## Notes

- `--required-only` filters the column list using the schema metadata `required` flag.
  Own/inherited column counts remain unfiltered totals. This does not evaluate dynamic
  business rules or determine whether a required column already has a default value.
- MCP accepts the boolean `required-only` (default `false`) and rejects unknown arguments
  with a list of valid fields. Use `get-tool-contract` for the current input schema.

- output is human-readable text, not JSON
- titles and descriptions are in the connected user's profile culture, then `en-US`, then any
  culture that has a value; when the profile culture cannot be read, `en-US` is used
- an object that is not translated to the profile culture can store its parent's title in that
  culture (for example the one of `BaseEntity`); such a title, equal to the parent's while the
  object's `en-US` title differs, is skipped for the `en-US` one, at the cost of one read of the
  parent schema
- the report includes own and inherited column counts plus grouped column lists
- structured and MCP consumers should read the nested data.columns collection
from the schema summary object
- nested column entries expose normalized type names such as Binary, Image, File, and ImageLookup
- schema mutations are expected to be readable here immediately after save
- **IMPORTANT:** an empty column list (or `own-column-count: 0`) from a
  single-package read does **not** prove a column is absent. Custom columns are
  frequently added in a package other than the one that defines the schema.
  Re-read without `--package` for the merged view, or use `find-entity-schema`
  to locate the customization package.
- in the merged (no `--package`) view, the `package-name` field reports
  `(merged: all packages)`. Most schema-level metadata and every column's
  `indexed` flag are authoritative, but the following fields are not exposed by
  the by-name runtime endpoint and are emitted as `null` in this mode (so a
  programmatic consumer can distinguish "unavailable" from a genuine value rather
  than reading a misleading `false`/`0`): `parent-schema-name`, `indexes-count`,
  `ssp-available`, `use-record-deactivation`, and `use-deny-record-rights`.
  Supply `--package` to read those authoritative values from a single package layer
  `use-live-editing` is resolved separately (see above).
- the color column (`primary-color-column-name`; CLI: `Primary color column:`) is the
  `Color`-typed column Freedom UI colors records from, for example lookup values; `null`
  when the schema has none. In the merged view it comes from the runtime schema and has not
  yet been verified on a stand, so a `null` there is not proof of absence:
  read it with `--package` for the authoritative value. Set it with
  `set-entity-schema-properties --primary-color-column`.

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

## See Also

get-entity-schema-column-properties, modify-entity-schema-column

- [Clio Command Reference](../../Commands.md#get-entity-schema-properties)
