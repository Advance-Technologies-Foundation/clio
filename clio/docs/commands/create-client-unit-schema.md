# create-client-unit-schema

## Command Type

    Development commands

## Name

create-client-unit-schema - Create a new JavaScript (ClientUnit) schema on a remote Creatio environment

**Aliases:** `client-unit-schema-create`

## Description

The create-client-unit-schema command creates a new JavaScript (ClientUnit) schema on a
remote Creatio environment via ClientUnitSchemaDesignerService. The schema is saved
directly to the server; no local workspace files are created.

The schema-name must start with a letter and contain only letters, digits, or underscores.
The name must be unique within the environment.

On success the response carries the new schema's `schemaUId`, `packageUId` and, when the server
already has one, its `checksum`. The `checksum` is informational only: it is read in a separate
request after the save, so another editor's save in between makes it identify their change, not
the module this command created. Do not use it as the baseline for a guarded write. Before the
first guarded write, read the module with `get-client-unit-schema`, base the edit on that body,
and pass the `schemaUId` and `checksum` from that read to `update-client-unit-schema` as
`--target-schema-uid` and `--expected-checksum`.

The CLI prints the response as JSON with PascalCase keys (`SchemaUId`, `PackageUId`, `Checksum`);
the `create-client-unit-schema` MCP tool returns the same fields camelCase (`schemaUId`,
`packageUId`, `checksum`).

## Synopsis

```bash
clio create-client-unit-schema [options]
```

## Options

```bash
--schema-name                      New schema name (required)

--package-name                     Target package name that will own the new schema (required)

--caption                          Optional display caption; defaults to schema-name

--description                      Optional schema description

--caption-culture                  Override the culture for the generated schema
                                   caption (e.g. en-US, uk-UA). Precedence:
                                   override > the connected user's profile
                                   culture (see get-user-culture) > en-US.

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio create-client-unit-schema --schema-name UsrHelperModule --package-name Custom -e dev
# Create UsrHelperModule in the Custom package on the dev environment

clio create-client-unit-schema --schema-name UsrHelperModule --package-name Custom --caption "Helper Module" -e dev
# Create with a display caption
```

## Notes

- The schema caption is stored under the resolved culture (`--caption-culture` override > the connected user's profile culture > `en-US`). A caption whose script does not match a Latin-script culture (for example Cyrillic under `en-US`) is rejected with an actionable error; pass `--caption-culture` to author the caption in a specific language.

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#create-client-unit-schema)
