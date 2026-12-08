# upsert-data-binding-row-db

## Description

Upserts a single row in a DB-first package data binding.

## Usage

```bash
clio upsert-data-binding-row-db -e <ENVIRONMENT_NAME> --package <PACKAGE_NAME>
--binding-name <BINDING_NAME> --values <JSON>
```

## Options

```bash
-e, --environment          Creatio environment name (required when --uri is omitted)
--uri                      Creatio application URI (alternative to --environment)
--package                  Target package name (required)
--binding-name             Binding folder name (required)
--values                   Row values as JSON object keyed by column name (required)
-H, --help                 Show this help
```

## Behavior

Calls SchemaDataDesignerService.svc/SaveSchema to upsert the given row in the remote DB.
Insert vs update is decided by the row primary key: when a row with that Id already exists
in the table it is UPDATED; a row present in neither the binding nor the table is INSERTED
(so it must carry every required column). The binding must already exist — create it with
create-data-binding-db first.
SaveSchema metadata is rebuilt from the primary key plus the columns present in the
existing bound rows and the requested upsert payload.
A re-save of an existing binding keeps what it already stores: its install type and, for the
columns it still delivers, its key columns and "update on install" marks (for example the mark
on Name that the case designer or the case tools set on a stage value binding).
A DateTime, Date or Time column takes its value as a JSON string, for example
"2026-01-31T09:00:00.000", "2026-01-31" or "09:00:00"; null clears it. A number or an
object under such a column is refused before anything is written.
A SysSettingsValue binding also carries SysSettings and TextValue, and a row of a
SecureText setting is refused before anything is written, so its secret never ships.
After remote mutation, read back from Creatio instead of treating the request payload
or install log as proof.
To sync the result to a local workspace, use restore-workspace separately.

In file system development mode the platform applies the binding change to the database only, so
the package folder on disk (`Pkg/<package>/Data/<binding>`) does not get the change and a commit
of that folder does not carry it. The command still exits 0 and prints a warning naming the
folder. To write only that binding to disk, run
`clio create-data-binding -e <ENVIRONMENT_NAME> --package <package> --binding-name <binding> --from-environment`;
it replaces only that binding folder, as the package export writes it.
`clio pkg-to-file-system -e <ENVIRONMENT_NAME>` writes the whole database state to disk instead. That command
rewrites every package folder on disk from the database (except client modules and C# source code)
and removes on-disk items the database does not have, so commit on-disk work that is not in the
database yet first, and run it before the next `pkg-to-db`, which makes the database match the
disk.

## Example

```bash
clio upsert-data-binding-row-db -e dev --package Custom --binding-name SysSettings \
--values "{\"Name\":\"Updated name\",\"Code\":\"UsrSetting\"}"
```

- [Clio Command Reference](../../Commands.md#upsert-data-binding-row-db)
