# set-entity-schema-properties

## Command Type

    Development commands

## Name

set-entity-schema-properties - Set schema-level properties on a remote Creatio entity schema

## Synopsis

```bash
clio set-entity-schema-properties [OPTIONS]
```

## Description

Sets schema-level properties on an existing remote Creatio entity schema through the
Entity Schema Designer service, then publishes the change like the other entity-schema
commands, so the update is effective without a compile. The primary-display and color
columns are designer-level properties; they do not appear in the OData contract, so
setting them never triggers an OData entities rebuild.

The command is an extensible property setter — each settable schema-level property is
its own optional flag, and only the flags you supply are applied.

Supported properties:

- **`--is-db-view`** — explicitly set or clear the native database-view flag.
  SQL view provisioning remains separate; omission preserves the current flag.

- **`--use-live-editing`** sets **Enable live data update** in the Object Designer's
  Behavior group. When enabled, a record change signals every open page for that record.
  Pages opened after the change reread the record automatically. Pass `true` to enable
  or `false` to disable; omission preserves the current value. The setting takes effect
  after saving without a compile or restart. Writes the selected package layer only, and a
  layer switches the flag off for the runtime only when it depends on the package that holds
  `true`; written anywhere else, `false` persists and changes nothing the runtime sees. After
  such a write clio reads the effective value back and warns when it is provably still `true`
  (and says nothing when the site cannot prove it); read that value yourself with
  `get-entity-schema-properties` without `--package`.

- **`--primary-display-column`** — the column shown as the record's display value in
  lookups and links. The target may be an **own** or an **inherited** column and is
  resolved by name to its column UId before saving. clio uses the modern designer
  contract, which matches the primary-display column by its column object (not a raw
  `primaryDisplayColumnUId` GUID field).
- **`--primary-color-column`** — the column Freedom UI colors the schema's records from,
  for example lookup values; it is the Object Designer's "Color" setting. The target may be
  an **own** or an **inherited** column and must be of type **`Color`**. A text column is
  refused before anything is saved, even when it is named `Color` (out-of-the-box lookups
  such as `CaseStatus` and `ActivityCategory` have such a text column), because the platform
  colors nothing from it. Setting the color column does not write any colors: put the
  `#RRGGBB` values into the records separately, for example with `upsert-data-binding-row-db`.
- **`--title` / `--title-localizations`** — the **schema** caption. This is the only
  command that can rename an existing entity schema's caption: `update-entity-schema`
  applies **column** operations, and its `title-localizations` is a per-column property.
  The caption is merged per culture, so cultures you do not list keep the caption they
  already have.
- **Culture must exist in the environment.** Every culture a caption or description is written in (each `title-localizations` / `description-localizations` key and the effective `--caption-culture`) must be a culture of the Languages section (System Designer → Languages). Creatio silently drops a value in a culture it does not have and still reports success, so clio checks the cultures before saving and fails with `Culture '<c>' is not available in this environment. Add it in the Languages section (System Designer → Languages) first. Available: …`. A culture that exists but is inactive is saved, and a warning is printed.

Why the caption matters: a business-process lookup macro
`[#Lookup.<Caption>.<Value>#]` resolves a schema **by its caption**. When two entity
schemas share one caption (for example a custom `labLanguage` alongside the platform's
`SysLanguage`, both captioned `Language`), the macro cannot resolve and the process
refuses to save. Renaming one of the captions is the fix.

After saving, the command reads the schema back and verifies each property was
persisted. If the target environment did not persist it, the command fails with a
clear error rather than reporting a silent success.

## Options

```bash
--package                  Target package name (required; writes are package-scoped)
--schema-name              Entity schema name (required)
--is-db-view <true|false>  Set or clear the database-view flag (optional)
--use-live-editing <true|false>
                           Set or clear Enable live data update (optional)
--primary-display-column   Column name (own or inherited) to set as the
                           primary-display column (optional)
--primary-color-column     Column name (own or inherited, of type Color) to set
                           as the color column (optional)
--title                    New schema caption for the effective caption culture (optional)
--title-localizations      New schema caption per culture as JSON, for example
                           '{"en-US":"Mention language"}' (optional)
--caption-culture          Culture used for a scalar --title (e.g. en-US). Precedence:
                           this override > the connected user's profile culture > en-US

At least one settable property (--primary-display-column, --primary-color-column,
--is-db-view, --use-live-editing, --title or
--title-localizations) is required. --title and --title-localizations are
mutually exclusive: supplying both is rejected, because the write applies the
map only and the scalar would be dropped silently.
```

Environment options are also available:

```bash
-e, --Environment          Environment name from the registered configuration
-u, --uri                  Application URI
-l, --Login                User login
-p, --Password             User password
```

## Examples

```bash
# Set an own text column as the primary-display column
clio set-entity-schema-properties -e dev --package Custom --schema-name UsrVehicle --primary-display-column UsrName

# Set an inherited column as the primary-display column
clio set-entity-schema-properties -e dev --package Custom --schema-name UsrTickets --primary-display-column Subject

# Color the values of a lookup from its Color-typed column
clio set-entity-schema-properties -e dev --package Custom --schema-name UsrTicketStatus --primary-color-column UsrColor

# Enable automatic refresh on open pages for this entity
clio set-entity-schema-properties -e dev --package Custom --schema-name UsrVehicle --use-live-editing true

# Rename the schema caption so a process lookup macro stops colliding with another schema
clio set-entity-schema-properties -e dev --package Custom --schema-name labLanguage --title-localizations '{"en-US":"Mention language"}'
```

## Notes

- Read the set values back with `get-entity-schema-properties` and `--package`.
- The change is published automatically; no compile needed. Neither the primary-display column,
  the color column nor the schema caption changes the OData contract, so setting them does not trigger an OData
  entities rebuild.
- At least one settable property must be supplied, otherwise the command reports an error.
- When the package does not hold the object yet, this command creates a replacing schema of
  it there, with the operation, column and record permission switches the object has on
  the site now, so it does not turn permissions on or off. If they cannot be read, nothing
  is saved. A replacing schema the package already holds keeps its own switches.
- A caption change is merged per culture; captions for cultures you do not list are preserved.
- Naming a column that does not exist on the schema fails with a clear error.
- `get-entity-schema-properties` reports the color column as `primary-color-column-name`
  (`Primary color column:` in the CLI output).

## See Also

- [get-entity-schema-properties](get-entity-schema-properties.md)
- [modify-entity-schema-column](modify-entity-schema-column.md)
- [create-entity-schema](create-entity-schema.md)

## Database views

Use `--is-db-view true` to map an entity to a database view, or `--is-db-view false`
to clear that flag. Omission preserves inherited/current metadata. Creatio skips table
generation for DB-view entities. Provision the SQL view separately (for example with a
package SQL script); this option neither creates a SQL view nor converts or drops an
existing table. `is-virtual` is independent and is not changed.
