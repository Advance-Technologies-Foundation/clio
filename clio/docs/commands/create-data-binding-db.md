# create-data-binding-db

## Description

Creates a DB-first package data binding by persisting row data directly to the remote Creatio database.

## Usage

```bash
clio create-data-binding-db -e <ENVIRONMENT_NAME> --package <PACKAGE_NAME> --schema <SCHEMA_NAME>
[--binding-name <BINDING_NAME>] [--rows <JSON_ARRAY>]
[--force-update-columns <COLUMNS>] [--refresh]
```

## Options

```bash
-e, --environment          Creatio environment name (required when --uri is omitted)
--uri                      Creatio application URI (alternative to --environment)
--package                  Target package name (required)
--schema                   Entity schema name (required)
--binding-name             Binding folder name (defaults to <schema>)
--rows                     JSON array of row objects, each with a 'values' key and an
optional 'localizations' key (culture -> column -> text):
[{"values":{"Col":"Value"},"localizations":{"uk-UA":{"Col":"..."}}}]
--force-update-columns     Comma-separated columns an install overwrites on an environment
                           that already has the row: the complete set of "update on
                           install" marks, replacing the stored ones. Key columns are kept
                           and cannot be listed; every listed column must be bound.
                           "" clears every mark. Omitted: a re-save keeps the stored marks
--refresh                  Re-save the existing binding as stored (columns, keys, marks,
                           install type) with the rows that still exist on the environment,
                           so its snapshot takes the live values. Cannot be combined with
                           --rows; --schema must be the binding's schema
-H, --help                 Show this help
```

## Behavior

Resolves the package UId from the remote environment, fetches the entity schema column
list from Creatio, and calls SchemaDataDesignerService.svc/SaveSchema to create or
update the binding schema data record in the DB.
Columns of every save: the columns the binding already stores (matched to the runtime
schema by column UId, then by name, and sent with their stored type, so a stored column
clio could not add itself, for example a File template column, is kept), plus the
primary key and the columns the rows and their translations reference, plus the columns the platform
requires (SysSettings and TextValue of a SysSettingsValue binding). Unrelated
runtime-only columns do not block Account-like schemas. A stored column the schema no
longer has is dropped with a warning naming it. A requested column of an unsupported
runtime type still fails.
When the binding exists and stores records of another schema than `--schema`, or the environment does
not report its schema, the call is refused before anything is written: its stored rows are records of
the other table.
A re-save of an existing binding keeps what it already stores: its install type and, for
the columns it still delivers, its key columns and "update on install" marks (for example
the mark on Name that the case designer or the case tools set on a stage value binding).
Binary and File columns: a row may name one only with null. The column is bound (the
platform snapshots its live value into the package) and never written to the record; a
non-null value is refused before anything is written. To change the .docx template of an
MS Word printable, use upload-printable-template, then bind the column with null. A new
binary column takes the File type when the designer schema says File, otherwise Binary
(with a warning when the designer schema could not be read). A SysModuleReport binding that
does not carry File gets a warning, because the package then ships the printables without their
template; the warning points to bind-printable. Other binary columns left out are not named.
After the save clio reads the stored columns back; when a projected column is missing, the
call fails with "Binding '<binding>' of package '<package>' was saved, but column(s)
'<columns>' are not stored." The save is not repeated. A warning the platform returns with
a successful save is printed as a warning.
A `SysSettingsValue` binding always carries `SysSettings` and `TextValue` as well, even when
the rows omit them: the platform reads both while it saves that binding and fails with
`Value "TextValue" was not found.` without them. Only projected columns ship: name the value
column the setting uses (for example `FloatValue`, `GuidValue`) in the row. A row of a SecureText
setting is refused before anything is written, so its secret never ships; ship only
`SysSettings_<Code>` for such a setting and set the value on each environment.
A requested row that already exists in the table is adopted into the binding instead of
re-inserted — matched by Name when the schema has a Name column, otherwise by its Id. This
lets you bind an existing keyed row (e.g. a `SysSchemaAdminUnitRight` grant) by passing its Id
without creating a duplicate.
A DateTime, Date or Time column takes its value as a JSON string, for example
`"2026-01-31T09:00:00.000"`, `"2026-01-31"` or `"09:00:00"`; `null` clears it. A number or an
object under such a column is refused before anything is written.
Every item of `--rows` carries its columns under `values`. An item without a `values` object (for
example the columns given directly) is refused before anything is written, and so is an item with any
other key than `values` and `localizations` (a column placed next to `values`, a misspelled
`localizations`); the message names the item and the key.

### Translations

A row may carry `localizations` next to `values`: an object keyed by culture (for example `uk-UA`),
then column name, with text values. Each translation must be a JSON string (create-data-binding
also accepts other JSON values here; this command does not). A translation in the connected user's
own culture must be present in `values` with the same value of the same column, or be left out of
`localizations`.

```json
[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове","Description":"Новий ремонт"}}}]
```

A plain insert writes a localizable column in the connected user's culture only. The other cultures
are written per record through DataService `UpdateLocalizationQuery` before the binding is saved, so
the package carries every culture and an install on another site brings them along.

- Before any write the command refuses the whole call when a culture is not active on the site, a
  column is not localizable, a value is longer than its column (ShortText 50, MediumText 250,
  LongText 500), or a translation in the connected user's culture is missing from `values` or differs
  from the row's value there. The message names every failure.
- When a write fails partway, the error lists the records and cultures already translated.
- After the write it reads each culture back and fails with "saved, but NOT verified" on any difference.
  The rows and the binding are saved even then, so run the same call again to retry the translations.
  The site's default culture (system setting `PrimaryCulture`) is stored in the entity table and is read
  from there; when the default culture cannot be read, a culture with no stored translation row is
  reported as a "written, but not verified" warning (with the reason) instead of an error.
  A required column such as `Name` must carry the connected user's culture in every translation write. So when
  that culture is not the site's default and has no stored translation yet, translating any culture also stores
  the value the user currently sees as that culture's own translation: a later change of the default-culture value
  no longer reaches users of that culture.
- The output prints one `Localized row` line per record and culture.
- To translate records that already exist, run the command again with the same rows. Pass the record's
  `Id` or its exact `Name` in the connected user's culture; a row that matches neither is inserted as a new
  record. A row matched by Name or Id is not rewritten; only its translations are added, and its Id and other column values stay
  as they are. A record bound in another package (for example a base lookup the app extends) stays in
  that package and is also added to this binding, so its translations ship with this package; the other
  package's binding keeps its previous translations until it is saved again.

### Update on install marks

With `--force-update-columns` (comma-separated), the list is the complete set of columns
an install overwrites on an environment that already has the row. It replaces the stored
marks; the stored key columns stay as they are. "" clears every mark, and one warning
names the cleared columns ("Binding '<binding>' no longer updates column(s) ... on
install"). A listed key column fails ("... are key columns ..."), and so does a listed
column the binding does not bind ("... are not bound by '<binding>' ..."); SysSettings and
TextValue of a SysSettingsValue binding count as bound. Both checks run before any row is
written. Without the option a re-save keeps the stored marks.

### Refresh

`--refresh` re-saves the existing binding as it is stored (columns, key columns,
marks and install type) with the bound rows that still exist in the entity table, so the
package snapshot takes their live values. No row is written. --force-update-columns may
be combined with it. Nothing is saved when --rows is given, the binding does not exist,
--schema differs from the binding's schema (or the environment does not report it), the
binding stores no rows, or none of its rows exists any more. Each bound row that no
longer exists is dropped and named in a warning. On success it prints "Binding
'<binding>' of package '<package>' refreshed with N row(s)."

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

## MCP answer

The MCP `create-data-binding-db` tool keeps the `Created row` / `Skipped existing row` messages and also answers them as data: `binding-name`, `package-name`, the `schema-name`, `binding-uid` and `columns` of the saved binding (a refresh answers them too), `rows-created` (`id`, `values`, `index`) and `rows-skipped` (`id`, `matched-by`: `name` or `id`, `values`, `index`). `index` is the row's position in the request's `rows`, from 0. A failure carries `error-code`: `translations-failed-binding-saved` or `translations-failed-binding-not-saved` (with `created-row-ids`, the rows this call inserted, and `rows-created` / `rows-skipped` with each row's `index`, since every row was handled before the translation failed), `argument` (for example `rows` of a wrong shape; the site is not contacted), or `failed` for any other reason; a failure still names `binding-name` and `package-name`. `upsert-data-binding-row-db`, `remove-data-binding-row-db` and `delete-data-binding-db` (`bound-row-count`) answer `binding-not-found` when the binding does not exist in the package, plus `argument` and `failed`.

### resolve-only

The MCP tool also accepts `resolve-only: true` (there is no command-line option). It runs every check and read the real call runs before its first write, writes nothing on the site or in the package folder, and answers what the call would do. A refusal is the one the real call gives, with the same message and `error-code`. `refresh: true` together with `resolve-only: true` is refused with `argument` before the site is read.

The answer carries `resolve-only`, `binding-name`, `package-name`, `schema-name`, `columns` (the columns the binding would ship), `binding-exists`, and for an existing binding `binding-uid` and `rows-already-bound`. `names-incomplete: true` means the name read hit its limit of 10000 records, so a match may be missed. It has no `rows-created` or `rows-skipped`. `rows-resolved` has one entry per requested row, in request order:

| Field | Meaning |
|---|---|
| `index` | Position in the request's `rows`, from 0; the same number the real call answers |
| `action` | `create` or `bind-existing` |
| `id` | The record the row ends up with. A match by Id answers the Id as it was sent. `null`: the real call generates the id |
| `matched-by` | `name` or `id`; `bind-existing` only |
| `matched-row` | The row matched this earlier row of the call, not a record of the site. `id` is then the id of that row, or `null` when the real call generates it |
| `requested-id` | The Id the row sent, when its Name matched a different record |
| `name-candidates`, `name-candidate-count` | Two or more records carry the Name: their ids (at most 10, the chosen one first) and how many there are |
| `localized-columns` | The cultures and columns the call would translate, on matched records too |

Rows are matched by Name first (ignoring case), then by Id, as in the real call. No row value or translation is answered or logged, except where a refusal of the real call quotes one. The answer is a snapshot: the site can change before the real call, and when several records carry a Name the real call may pick another of them. A warning about a change of the binding (a dropped column, a cleared mark) says what the real call would do. A write the site refuses (for example for missing rights) shows up only in the real call. When a translation is written for a user whose own culture has none stored, the platform also stores that culture's current value; `localized-columns` lists only the requested cultures.

## Examples

```bash
clio create-data-binding-db -e dev --package Custom --schema SysSettings

clio create-data-binding-db -e dev --package Custom --schema SysSettings \
--binding-name UsrMyBinding \
--rows "[{\"values\":{\"Name\":\"Row\",\"Code\":\"UsrRow\"}}]"

clio create-data-binding-db -e dev --package UsrRepairJob --schema UsrRepairStatus \
--rows "[{\"values\":{\"Name\":\"New\"},\"localizations\":{\"uk-UA\":{\"Name\":\"Нове\"}}}]"

clio create-data-binding-db -e dev --package Custom --schema SysSettings \
--binding-name UsrMyBinding --force-update-columns Name,Description

clio create-data-binding-db -e dev --package Custom --schema SysModuleReport \
--binding-name SysModuleReport_Custom --refresh
```

- [Clio Command Reference](../../Commands.md#create-data-binding-db)
