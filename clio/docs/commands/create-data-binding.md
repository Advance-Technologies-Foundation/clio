# create-data-binding

## Command Type

    Development commands

## Name

create-data-binding - Create or regenerate a package data binding from a runtime schema

## Synopsis

```bash
clio create-data-binding [OPTIONS]
```

## Description

Creates or updates a data-binding folder under the target package.

When the requested schema has a built-in offline template, clio uses that
template and does not require Creatio access. In v1, SysSettings is the
supported offline template and template metadata always
takes precedence over runtime schema fetches.

For schemas that are not covered by the built-in template catalog, clio
fetches the runtime entity schema from a Creatio environment.

The generated binding lives under:
<workspace>/packages/<package>/Data/<binding-name>

Files created or updated:
- descriptor.json
- data.json
- filter.json
- Localization/data.en-US.json in template mode
- Localization/data.<culture>.json for cultures supplied in --localizations

If --values is omitted, the command creates a single template row with all
schema columns and empty placeholder values.

With --from-environment, the command writes one binding that already exists in
the environment's database (for example one created by create-data-binding-db
in file system mode) exactly as the platform package export writes it: the
descriptor with the DB binding UId, ModifiedOn, install type and columns, the
stored data.json, and Localization/data.<culture>.json for every culture the
binding stores. Only that binding folder is replaced; no other package folder
is touched, unlike pkg-to-file-system, which exports the whole environment.

## Options

```bash
--package              Target package name
--schema               Entity schema name used to fetch template or runtime metadata.
Required unless --from-environment is set; with it, it must
match the binding's schema
--workspace-path       Workspace root containing .clio/workspaceSettings.json,
not the package directory. Defaults to the current workspace
--binding-name         Binding folder name. Defaults to <schema>
--install-type         Descriptor install type. Allowed values: 0, 1, 2, 3.
Default: 0
--values               Optional JSON object keyed by column name for the
initial row. If the GUID primary key column is
omitted or null, it is generated automatically.
For lookup and image-reference columns, pass either
a scalar value or an object with value and
displayValue. When runtime lookup data is available,
create-data-binding resolves a missing displayValue
automatically.
For image-content columns, pass either a base64
string or a local file path inside the workspace and
clio encodes the file
--force-update-columns Comma-separated columns an install overwrites on an
environment that already has the row: the complete set of
"update on install" marks, replacing the ones in the existing
descriptor.json. The key column cannot be listed; every listed
column must be in the binding. "" clears every mark.
Omitted: the marks of the existing descriptor are kept.
Cannot be combined with --from-environment
--localizations        Optional JSON object keyed by culture and column name
--from-environment     Write the existing DB binding --binding-name of --package
from the environment, as the platform package export does.
Requires --environment or --uri; cannot be combined with
--values or --localizations

Environment options are also available:
-e, --Environment      Environment name from the registered configuration
-u, --uri              Application URI
-l, --Login            User login
-p, --Password         User password
```

## Examples

```bash
# Create a SysSettings binding offline from the current workspace
clio create-data-binding --package Custom --schema SysSettings

# Create a non-templated binding in an explicit workspace with initial values
clio create-data-binding -e dev --package Custom --schema UsrCustomEntity --workspace-path C:\Work\MyWorkspace --values '{\"Name\":\"Setting name\"}'

# Create a binding with explicit localizations
clio create-data-binding -e dev --package Custom --schema SysSettings --values "{\"Name\":\"Setting name\"}" --localizations '{\"ru-RU\":{\"Name\":\"Настройка\"}}'

# Create a binding that uses an image-content column from a runtime schema
clio create-data-binding -e dev --package Custom --schema UsrImageBinding --workspace-path C:\Work\MyWorkspace --values "{\"Code\":\"UsrImageBinding\",\"UsrImage\":\"assets\\icon.png\"}"

# Create a binding with explicit lookup display text
clio create-data-binding -e dev --package Custom --schema UsrLookupBinding --values "{\"Code\":\"UsrLookupBinding\",\"UsrStatus\":{\"value\":\"b659d704-3955-e011-981f-00155d043204\",\"displayValue\":\"In Progress\"}}"

# Regenerate a binding and mark Name and Description to be updated on install
clio create-data-binding -e dev --package Custom --schema UsrCustomEntity --force-update-columns Name,Description

# Write the DB binding UsrStatus_Custom of package Custom to disk (file system mode)
clio create-data-binding -e dev --package Custom --binding-name UsrStatus_Custom --from-environment
```

## Notes

- --workspace-path is the workspace root containing .clio/workspaceSettings.json,
not the package directory. Clio resolves packages/{package-name} beneath that root.
- --package and --binding-name (--schema when --binding-name is omitted) must be plain folder names: no path separators, '..', drive or root, characters that are invalid in a file name, or a trailing dot; --package and --schema may not start or end with a space, and --binding-name is trimmed
- --localizations keys must be culture names such as en-US (letters, digits and hyphens); each one becomes the file Localization/data.<culture>.json
- A binding path that passes through a symbolic link or a junction anywhere below the workspace root, the packages folder included, is refused before any file changes
- This command writes LOCAL workspace artifact files (descriptor.json, data.json) under packages/<package>/Data/<binding-name>; it does not persist data to a remote Creatio database. To persist row data directly to the remote database instead, use create-data-binding-db
- For the templated schema SysSettings, --environment and --uri are optional
- For non-templated schemas, the command requires either --environment or --uri
- Unknown columns in --values or --localizations are rejected
- Columns supplied only in --localizations are included in the descriptor; no base-row value is invented
- Input validation finishes before any files change; failed validation creates no partial binding and preserves existing artifacts
- If the primary key column is a Guid and is omitted or null in --values, create-data-binding generates it automatically
- For lookup and image-reference columns, clio writes SchemaColumnUId, Value, and DisplayValue in data.json
- For create-data-binding, lookup and image-reference values may use {"value":"...","displayValue":"..."}; if displayValue is omitted and Creatio runtime lookup data is available, clio resolves it automatically
- For image-content columns, a string value that points to an existing local file inside the workspace is encoded to base64 before writing data.json. A path outside the workspace is refused whether or not the file exists (a valid base64 value is kept as it is), and so is a file reached through a symbolic link or a junction
- If the target binding folder already exists for another schema, the
command fails instead of overwriting it
- filter.json is always created as an empty file
- Runtime column types follow the platform DataValueType codes: Binary and File (13), image content (14), image reference (16), Float1-Float4 (31-34), Float8 (40), and Float0, Money0, Money1 and Money3 (47-50, decimal) are supported. HashText (23), SecureText (24) and CompositeObjectList (39) are refused with a reason; other codes are unsupported
- Without --values (template mode), a column of an unsupported type is skipped with a warning naming it; --values that names an unsupported column still fails
- Binary and File columns: the descriptor type comes from the designer schema (File or Binary; Binary with a warning when the designer schema cannot be read). The value is a base64 string or the path of a file inside --workspace-path, which clio encodes to base64. A path outside the workspace, through a symbolic link or a junction, or to a missing file is refused and named; a valid base64 value is kept as it is
- --from-environment copies a stored File column and its base64 value as stored
- Regenerating a binding that has Float or image columns may change its data.json or descriptor.json, because their column type UIds are now written correctly
- --force-update-columns is the complete set of "update on install" marks and replaces those of the existing descriptor.json; the primary column stays the key and cannot be listed, and every listed column must be a descriptor column. "" clears every mark, and one warning names the cleared columns. Both checks run before any file is written. Without the option, regenerating keeps the marks of the existing descriptor.json (earlier versions reset them to false)
- --from-environment reads the binding's stored registration (SysPackageSchemaData),
its columns (SysPackageSchemaDataColumn) and its culture snapshots (SysPackageDataLcz),
which is what the package export writes. Everything is read before anything is
written, so a failed read leaves the folder on disk as it was. The Localization
folder is written only when the binding stores a culture snapshot with rows, as
in the export

Lookup descriptor compatibility: ReferenceSchemaName is a generator-only hint and is
not written to descriptor.json. Lookup Value and DisplayValue remain in data.json.
For older affected bindings, remove only ReferenceSchemaName and advance ModifiedOnUtc,
preserving existing rows and localizations. Regeneration requires supplying all intended
rows and localizations again. Verify target rows after applying the binding.

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

## See Also

add-data-binding-row, remove-data-binding-row, call-service, create-data-binding-db

- [Clio Command Reference](../../Commands.md#create-data-binding)

Runtime rich-text columns (including sequence step Description and Body) are supported and retain their HTML text in native package bindings.
