# remove-data-binding-row-db

## Description

Removes a row from a DB-first package data binding. Deletes the binding schema data record when no rows remain.

## Usage

```bash
clio remove-data-binding-row-db -e <ENVIRONMENT_NAME> --package <PACKAGE_NAME>
--binding-name <BINDING_NAME> --key-value <PRIMARY_KEY_VALUE>
```

## Options

```bash
-e, --environment          Creatio environment name (required when --uri is omitted)
--uri                      Creatio application URI (alternative to --environment)
--package                  Target package name (required)
--binding-name             Binding folder name (required)
--key-value                Primary-key value of the row to remove (required)
-H, --help                 Show this help
```

## Behavior

Looks up the entity schema name from the remote SysPackageSchemaData table.
Fetches bound rows via GetBoundSchemaData to locate the target row.
Deletes the entity record via DeleteQuery.
When rows remain, the binding is saved again.
Columns of every save: the columns the binding already stores (matched to the runtime
schema by column UId, then by name, and sent with their stored type, so a stored column
clio could not add itself, for example a File template column, is kept), plus the
primary key and the columns the remaining bound rows reference, plus the columns the platform
requires (SysSettings and TextValue of a SysSettingsValue binding). Unrelated
runtime-only columns do not block Account-like schemas. A stored column the schema no
longer has is dropped with a warning naming it. A requested column of an unsupported
runtime type still fails.
A re-save of an existing binding keeps what it already stores: its install type and, for
the columns it still delivers, its key columns and "update on install" marks (for example
the mark on Name that the case designer or the case tools set on a stage value binding).
Binary and File columns: a row may name one only with null. The column is bound (the
platform snapshots its live value into the package) and never written to the record; a
non-null value is refused before anything is written. To change the .docx template of an
MS Word printable, use upload-printable-template, then bind the column with null. A new
binary column takes the File type when the designer schema says File, otherwise Binary
(with a warning when the designer schema could not be read).
After the save clio reads the stored columns back; when a projected column is missing, the
call fails with "Binding '<binding>' of package '<package>' was saved, but column(s)
'<columns>' are not stored." The save is not repeated. A warning the platform returns with
a successful save is printed as a warning.
On a SysSettingsValue binding, a remaining row of a SecureText setting refuses the
removal before anything is deleted, so its secret never ships.
When no rows remain, deletes the binding schema data record via DeletePackageSchemaDataRequest.
A binding that already has no rows cannot be removed here, because there is no row to
name: delete it with [`delete-data-binding-db`](delete-data-binding-db.md), which also drops
a binding without deleting its records.
After remote mutation, read back from Creatio instead of treating the request payload
or install log as proof.

In file system development mode the platform applies the binding change to the database only, so
the package folder on disk (`Pkg/<package>/Data/<binding>`) does not get the change and a commit
of that folder does not carry it. The command still exits 0 and prints a warning naming the
folder. Run `clio pkg-to-file-system -e <ENVIRONMENT_NAME>` to write it to disk. That command
rewrites every package folder on disk from the database (except client modules and C# source code)
and removes on-disk items the database does not have, so commit on-disk work that is not in the
database yet first, and run it before the next `pkg-to-db`, which makes the database match the
disk.

## Example

```bash
clio remove-data-binding-row-db -e dev --package Custom --binding-name SysSettings \
--key-value 4f41bcc2-7ed0-45e8-a1fd-474918966d15
```

- [Clio Command Reference](../../Commands.md#remove-data-binding-row-db)
