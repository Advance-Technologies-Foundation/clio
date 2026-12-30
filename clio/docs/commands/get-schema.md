# get-schema

## Command Type

    Development commands

## Name

get-schema - Read the C# body and metadata of a source-code schema or a process user task on a remote Creatio environment

**Aliases:** `schema-get`

## Description

The get-schema command reads the C# body and metadata of an existing source-code schema or
process user task on a remote Creatio environment.

A source-code schema is read via SourceCodeSchemaDesignerService. The schema is resolved by name
(ManagerName=SourceCodeSchemaManager) and the full schema descriptor (UId, name, caption,
package, body, etc.) is returned. No local workspace files are created or modified.
`caption` is in the connected user's profile culture, else `en-US`, else the first culture the
designer service returned.

A name that no source-code schema has is looked up among process user tasks
(ManagerName=ProcessUserTaskSchemaManager, read via ProcessUserTaskSchemaDesignerService). When
both exist, the source-code schema is returned; `schemaKind` in the response says which one it is,
`source-code` or `user-task`. When the first lookup gives no answer, the command
fails and does not try the user tasks. A user task name that more than one package has is refused.
The body of a user task is its whole C# file.

When `--output-file` is set, the schema body is written to the specified file and the body
field is omitted from the response JSON printed to stdout. This keeps the terminal output
small and makes it easy to edit the body locally before piping it back through
`update-schema`. The output path is confined to the workspace or the OS temp directory
(symlinks are resolved; a path resolving outside both, or one that already exists, is rejected before
any write), because this command is MCP-callable and its path can be agent-supplied.

## Synopsis

```bash
clio get-schema [options]
```

## Options

```bash
--schema-name                      Name of the C# source-code schema or process user
                                   task (required)

--output-file                      Optional absolute path. When set, the schema body is
                                   written to this file and the body field is omitted
                                   from the response JSON. Confined to the workspace or
                                   the OS temp directory

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio get-schema --schema-name UsrMyHelper -e dev
# Print body and metadata of UsrMyHelper from the dev environment

clio get-schema --schema-name UsrMyHelper --output-file /tmp/UsrMyHelper.cs -e dev
# Save the body to /tmp/UsrMyHelper.cs; response JSON omits the body

clio get-schema --schema-name UsrCalcDiscount -e dev
# Print the code of the process user task UsrCalcDiscount

clio schema-get --schema-name UsrMyHelper -e dev
# Same as the first example using the alias
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#get-schema)
