# find-entity-schema

Find entity schemas in a Creatio environment by name, substring pattern, or UId.

## Synopsis

```
clio find-entity-schema --search-pattern <pattern> -e <env>
clio find-entity-schema --schema-name <name> -e <env>
clio find-entity-schema --uid <guid> -e <env>
```

## Description

Searches for entity schemas in the remote Creatio environment using DataService queries on `SysSchema`. Returns schema name, owning package, package maintainer, parent schema, and title for every match.

A substring search normally uses one filtered query. If Creatio returns no rows, clio cross-checks once with a broader query and filters schema names locally before reporting that no matching schema exists. If the broader query reaches its 10,000-row safety bound, the command fails instead of returning a potentially incomplete result; use `--schema-name` or `--uid` for an exact lookup.

Exactly one of `--schema-name`, `--search-pattern`, or `--uid` must be provided.

This command does not require knowing the package name upfront and does not require cliogate.

## Options

| Option | Required | Description |
|---|---|---|
| `--schema-name` | one of | Exact entity schema name to find |
| `--search-pattern` | one of | Case-insensitive substring to search in schema names |
| `--uid` | one of | Entity schema UId (Guid) |
| `-e` / `--Environment` | ✅ | Environment name from registered configuration |
| `-u` / `--uri` | | Application URI |
| `-l` / `--Login` | | User login |
| `-p` / `--Password` | | User password |

## Examples

### Search for schemas by substring

```bash
clio find-entity-schema -e dev --search-pattern Task
```

Output:
```
Schema: UsrTask | Package: UsrTaskApp | Maintainer: Advance | Parent: BaseEntity | Title: Task
Schema: UsrTaskStatus | Package: UsrTaskApp | Maintainer: Advance | Title: Task status
```

### Look up a schema by exact name

```bash
clio find-entity-schema -e dev --schema-name UsrVehicle
```

### Look up a schema by UId

```bash
clio find-entity-schema -e dev --uid 117d32f9-aab9-4e3a-b13e-cfce62e15e4b
```

## Output format

Each result line uses the format:

```
Schema: SchemaName | Package: PackageName | Maintainer: PackageMaintainer | Parent: ParentSchemaName | Title: Title
```

The `| Parent: …` segment is omitted when there is no parent, and `| Title: …` when the site stores no title.

## Title

- The title comes from the site's schema index (`SysSchema`), in the connected user's culture, or in the site default culture when the index holds no translation.
- An object returns one result per package layer, each with that layer's own title.
- A missing title is never replaced with the schema name. The platform can itself store the name as the title, so a title equal to the name does not prove that someone set it.
- `get-entity-schema-properties` reads the full schema instead of the index and falls back to `en-US`, so the two titles can differ for a user whose culture is not the site default:
  - the index can lack a translation that the schema has;
  - for an object without a translation, the schema can return the title of its parent, for example the one of `BaseEntity`.

## Notes

- The filtered query is the normal fast path. Only an empty substring result triggers one broader cross-check; no per-package enumeration is used.
- The search does not require cliogate to be installed.
- The CLI output is labeled for easier log and AI parsing. Read the `Package:` segment directly instead of inferring ownership from the maintainer text.
- The MCP tool already returns structured `package-name`, `package-maintainer`, `parent-schema-name`, and `title` fields. MCP callers should use those fields directly instead of parsing CLI-style text.
- Use `get-entity-schema-properties` with the discovered `--package` to read full schema details.

## See also

- [`get-entity-schema-properties`](get-entity-schema-properties.md)
- [`modify-entity-schema-column`](modify-entity-schema-column.md)
