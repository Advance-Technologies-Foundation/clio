# sync-schemas

Executes a batch of schema operations in a single MCP call: create lookups, create entities,
seed data, update entities. Reduces MCP round-trips, lock acquisitions, and sleep overhead
compared to calling each operation individually.

> **MCP-only tool** — available through the clio MCP server, not as a standalone CLI command.

## Progress

`sync-schemas` is long-running and streams `notifications/progress` while it works: a per-operation
stage marker (`"<i>/<n>: <op> <schema>"`) is pushed before each operation (and before its seed step),
plus a fixed-cadence keep-alive beat (default 15 s, overridable via
`CLIO_MCP_HEARTBEAT_INTERVAL_SECONDS`). A progress notification is **not** a timeout — do not retry
or fall back on a perceived client timeout.

Each publish takes 25-45 s, and the batch ends with the OData model check (below), so a batch often
runs past the 60 s some MCP clients wait for one call. When the MCP response deadline passes (45 s by
default, `CLIO_MCP_RESPONSE_DEADLINE_SECONDS`), the call answers **in progress** and the batch goes on
in clio under the environment's lock:

```json
{"success": false, "results": [], "in-progress": "IN PROGRESS — sync-schemas on 'dev' is still running: ..."}
```

Until it finishes, every clio call to that environment waits. Wait the time the note names, then
submit the same batch once more, unchanged. It is not applied again: the call waits for the first run
(up to the response deadline, then it answers `in-progress` again) and answers that run's result, with
every operation's result, `odata-model` and any OData warning, and an `earlier-run` note saying so.
Seed rows without a `Name` or an `Id` are therefore inserted once.

```json
{"success": true, "results": [...], "earlier-run": "ALREADY RAN — this same batch already ran (started ... UTC, finished ... UTC); this is its stored result, and this call applied nothing. To apply the same batch again on purpose, send it with run-again: true."}
```

The same batch means the same site and user the environment resolves to, and the same environment name,
package and operations, as clio read them. A changed batch is a new run. clio keeps a run's result for
24 hours, in a file under the clio home folder that only your user can read, so a clio process started
after the one that ran the batch still answers it. The file holds the run's state and result, never
credentials.

clio cannot tell an answer that reached the caller from one that was lost on the way, so the same batch
sent again within those 24 hours answers the stored result, a failure included, even after a caller got
it, and applies nothing. To apply the same batch again on purpose, for example after a failure the
`resume-plan` describes, send it with `"run-again": true`. While the same batch still runs, `run-again`
waits for that run instead of starting a second one.

One part of a stored result is not replayed as stored: the OData model check. When the stored
`odata-model` lists entities in `not-confirmed` or `unreachable`, the repeated call reads OData once
more for those entities, requests one more `RunODataBuild` while the model is still stale, and answers
`odata-model` and `warnings` from that read; `earlier-run` then adds "Its OData model was not
confirmed, so this call read OData once more". This is the recovery the OData warning names (see
[OData model check](#odata-model-check)). When that read cannot answer (it outlives the response
deadline, another call holds the environment for more than 10 s, or the check itself fails), the stored
answer is given as it is. The read is not written back to the record: every repeat within the 24 hours
reads again and answers from its own read, so a later repeat can report an entity `unreachable` that an
earlier repeat confirmed. A stored result whose OData model was confirmed reads nothing again, so
sending the batch again after such an answer changes nothing.

When the clio process that ran the batch stopped before it recorded a result (for example, the MCP
server was restarted), the repeated call applies nothing and answers:

```json
{"success": false, "results": [], "outcome-unknown": "OUTCOME UNKNOWN — the same sync-schemas batch on 'dev' started at ..."}
```

Which operations that run applied is unknown. Read what the batch names, then send what is still
missing, or the same batch with `"run-again": true`; the same batch without it answers this note again.

## OData model check

Publishing a schema change only **queues** the OData rebuild (`RunODataBuild`); OData keeps serving
the old model until that background build finishes, so an `odata-read` or `odata-create` that names a
new column fails meanwhile. So before it answers, `sync-schemas` reads OData for what the batch's
successful operations name — a new schema with its columns, an added or a renamed column:

```
GET odata/<Entity>?$select=Id,<new columns>&$top=0
```

A lookup column is selected as `<Name>Id`; binary columns, virtual entities and DB-view entities are
not probed; a later rename or remove in the same batch replaces or drops the earlier name. The probes
come from the batch itself, so a re-submitted batch checks the same columns; the same batch answered
from its stored result reads what that result left not confirmed or unreachable.

- **A call whose operations changed the OData model** (created, reconciled, or an applied add, remove,
  rename or retype) repeats the read every 5 s for at most 90 s, every request included. Where the
  platform has `IsODataBuildRunning`, the read is skipped while a build is reported running; platforms
  without it (8.3.4 answers 404) rely on the read alone. Once 45 s have passed with the model still
  stale, one more `RunODataBuild` is requested, also between the reads of one long round.
- **A call that changed nothing OData sees** — a re-submit whose operations replay as
  `already-satisfied`, or the same batch answered from its stored result — reads OData once, requests
  one more `RunODataBuild` when the model is still stale, and answers at once: the read and the request
  together take at most 20 s.

An OData error, a 404 or a 5xx counts as stale: while the model is rebuilt it does not have the new
column or entity yet. So does a read that used its whole timeout (a slow site during the build). A read
the site refuses (401/403, a rejected sign-in), a connection fault or any other answer that is not OData
is reported in `unreachable` at once: that is an access or connection problem, not a stale model. When
an error on clio's side stops the check, the entities are in `not-confirmed` and the warning names the
error: it says nothing about the model or about access to the site. A
same-name type or reference change cannot be confirmed by a read (the old model selects the column
too), so it is listed in `unverified` and keeps `confirmed` false. A caption, description, default or
required-flag change does not alter the OData model and is not checked.

The reply reports the check in `odata-model`:

```json
"odata-model": {
  "confirmed": false,
  "checked": ["UsrVehicle"],
  "not-confirmed": [{"entity": "UsrVehicle", "columns": ["UsrRating", "UsrOwnerId"]}],
  "build-status": "unavailable",
  "rebuild-re-requested": true,
  "waited-seconds": 91
}
```

`build-status` is `read`, `unavailable` (no usable status method) or `not-read` (a single read, or an
error on clio's side stopped the check).
When an entity is not confirmed, the reply also carries a top-level `warnings` entry for it, starting
with "the OData model of UsrVehicle is not confirmed; OData reads of the new columns may fail until it
is rebuilt"; an unreachable entity gets a warning starting "the OData model of UsrVehicle could not be
checked". `success` still describes the schema operations: they are saved and published, and
replaying them cannot rebuild OData faster. Do not edit the schema again. To rebuild, submit the same
batch again in a minute, unchanged and without `run-again` (its schema operations are not applied
again; since its stored result left the model not confirmed, it reads OData once and requests one more
rebuild while the model is stale), or, with the user's OK, run `compile-creatio`. When clio could not
record the batch, the warning says instead to leave out seed-data rows that have neither a `Name` nor
an `Id`, because a re-submit then runs the batch again.

## When to Use

Use `sync-schemas` instead of sequential calls to `create-lookup`, `create-data-binding-db`,
and `update-entity-schema` when you need to set up multiple related schemas in one step.
A typical scenario is bootstrapping a new application with lookup tables, seed data, and
entity column references.

## Parameters

| Parameter | Required | Description |
|---|---|---|
| `environment-name` | Yes | Creatio environment name |
| `package-name` | Yes | Target package name on the Creatio environment |
| `operations` | Yes | Ordered array of schema operations to execute |

### Operation Types

Column types are case-insensitive. `Date` and `Time` are write-time aliases of `DateTime`
in both `columns` and `update-operations`: Creatio stores the column as `DateTime`, and
`get-entity-schema-properties` reads it back as `DateTime`. Date-only/time-only intent is
not preserved in the schema type. Read the columns back after writing; for a date-only
Freedom UI field, explicitly set `pickerType: "date"` on its `crt.DateTimePicker`.

Each operation in the `operations` array must have a `type` and a non-empty `schema-name`. Additional
fields depend on the operation type.

Requests use `operations[*].type`. Responses also identify each result by `type`. Do not send `operations[*].operation` in requests.

**Field names are validated, not ignored.** A field the tool cannot bind is reported instead of being
dropped: the error names the offending field with a rename hint (for example
`'seed-data' -> 'seed-rows'`, `'name' -> 'schema-name'`, and the camelCase spellings
`seedData`/`schemaName`/`packageName`) plus the list of valid fields. An unbindable **top-level** field
fails the call before any server request, so nothing at all is applied. An unbindable
**`operations[i]`** field fails before that operation's first server call: nothing is applied for it,
but operations earlier in the batch have already run and remain `completed` in `results`. A missing or
blank `schema-name` is rejected the same way, up front.

**Two levels are validated, the levels below them are not.** The guarantee above covers the top-level
arguments and each `operations[i]` object. Keys nested INSIDE `columns[*]`, `update-operations[*]` and
`seed-rows[*]` are deliberately bound loosely and an unknown one there is dropped silently under
`success: true`. That is on purpose: the `get-app-info` column round-trip (see
[get-app-info](get-app-info.md)) sends a column back exactly as it was read, and a strict bind at that
level would reject it. Send only the documented keys inside those three collections (`values` and
`localizations` for `seed-rows[*]`).

#### `create-lookup`

Creates a lookup schema inheriting from `BaseLookup` and automatically registers it in the standard `Lookups` section.

| Field | Required | Description |
|---|---|---|
| `type` | Yes | `"create-lookup"` |
| `schema-name` | Yes | Lookup entity schema name |
| `title-localizations` | Yes | Schema title localizations. Must include `en-US` |
| `columns` | No | Initial columns (same format as `create-entity-schema`) |
| `seed-rows` | No | Rows to insert after creation |

A `create-lookup` result is successful only when both the schema creation and the `Lookups` registration complete successfully.

#### `create-entity`

Creates an entity schema with an optional parent.

| Field | Required | Description |
|---|---|---|
| `type` | Yes | `"create-entity"` |
| `schema-name` | Yes | Entity schema name |
| `title-localizations` | Yes | Schema title localizations. Must include `en-US` |
| `parent-schema-name` | No | Parent schema name |
| `extend-parent` | No | Create a replacement schema (default: false) |
| `is-virtual` | No | Create a virtual entity schema without a physical database table (default: false) |
| `is-db-view` | No | Map to a separately provisioned SQL view without generating a table. Omission preserves metadata. |
| `columns` | No | Initial columns |
| `seed-rows` | No | Rows to insert after creation |

Use `is-virtual: true` only when the entity is backed by a custom data provider rather than a Creatio database table. A virtual `create-entity` operation cannot include `seed-rows` because there is no table to populate. Verify the result through `get-entity-schema-properties` or the entity list returned by `get-app-info`.

A `create-entity` with `is-db-view: true` cannot include `seed-rows`. An existing schema
with a different explicitly requested flag is a collision; use `set-entity-schema-properties`
to change it explicitly. Other operation types reject `is-db-view`. This flag does not
change `is-virtual`, provision SQL, or convert an existing table.

#### `update-entity`

Applies batch column mutations to an existing entity schema.

| Field | Required | Description |
|---|---|---|
| `type` | Yes | `"update-entity"` |
| `schema-name` | Yes | Target entity schema name |
| `update-operations` | Conditionally | Column mutation operations (same format as `update-entity-schema`). Required unless `columns` is supplied. |
| `columns` | Conditionally | Read/create-shape columns (no `action` verbs) treated as an implicit **add** batch. Use this to add columns without writing `update-operations`. |

Supply either `update-operations` (for add/modify/remove) **or** `columns` (add-only shorthand). If both
are present, `update-operations` wins.

A new replacing schema (`create-entity` with `extend-parent`, or `update-entity` on an object the package does
not hold yet) is saved with the operation, column and record permission switches the object has on the site now,
so it does not turn permissions on or off. If they cannot be read, the operation fails and saves nothing.

#### `seed-data`

Inserts `seed-rows` into an existing schema as a standalone operation (as opposed to the inline
`seed-rows` that follow a `create-lookup`/`create-entity` in the same operation). This is primarily
used by the `resume-plan`: when a create succeeds but its inline seeding fails, the resume operation
is a `seed-data` op so resuming seeds the already-created schema without recreating it.

`seed-data` is an operation **type**, never a field. Rows always go in `seed-rows` — an operation that
carries a `seed-data` *field* is rejected with that hint instead of having the rows silently dropped.

| Field | Required | Description |
|---|---|---|
| `type` | Yes | `"seed-data"` |
| `schema-name` | Yes | Target schema to seed |
| `seed-rows` | Yes | Rows to insert (see Seed Rows Format). A `seed-data` operation without rows is rejected. |

### Seed Rows Format

Each seed row must have a `values` key containing column name-value pairs:

```json
[
  {"values": {"Id": "guid-1", "Name": "New"}},
  {"values": {"Id": "guid-2", "Name": "Done"}}
]
```

A seed row may also carry `localizations`: the row's values in other cultures, keyed by culture, then
column, with text values. Only active cultures and localizable columns (for example `Name` and
`Description` of a lookup) are accepted, and a failed check refuses the operation before any write. The
rows go to `create-data-binding-db`, so the rules in
[create-data-binding-db](create-data-binding-db.md#translations) apply.

```json
[
  {"values": {"Name": "New"}, "localizations": {"uk-UA": {"Name": "Нове"}}}
]
```

## Example

```json
{
  "environment-name": "dev",
  "package-name": "UsrTodoList",
  "operations": [
    {
      "type": "create-lookup",
      "schema-name": "UsrTodoStatus",
      "title-localizations": {
        "en-US": "Todo Status",
        "uk-UA": "Статус справи"
      },
      "seed-rows": [
        {"values": {"Name": "New"}},
        {"values": {"Name": "In Progress"}},
        {"values": {"Name": "Done"}}
      ]
    },
    {
      "type": "create-lookup",
      "schema-name": "UsrTodoPriority",
      "title-localizations": {
        "en-US": "Todo Priority"
      },
      "seed-rows": [
        {"values": {"Name": "Low"}},
        {"values": {"Name": "Medium"}},
        {"values": {"Name": "High"}}
      ]
    },
    {
      "type": "update-entity",
      "schema-name": "UsrTodoList",
      "update-operations": [
        {
          "action": "add",
          "column-name": "UsrStatus",
          "type": "Lookup",
          "title-localizations": {
            "en-US": "Status"
          },
          "reference-schema-name": "UsrTodoStatus",
          "required": true
        },
        {
          "action": "add",
          "column-name": "UsrPriority",
          "type": "Lookup",
          "title-localizations": {
            "en-US": "Priority"
          },
          "reference-schema-name": "UsrTodoPriority"
        },
        {
          "action": "add",
          "column-name": "UsrDueDate",
          "type": "Date",
          "title-localizations": {
            "en-US": "Due date"
          }
        }
      ]
    }
  ]
}
```

## Localization Contract

- `create-lookup` and `create-entity` require a schema-level `title-localizations`.
- `title-localizations` is OPTIONAL for a column add (both the `columns` add-batch and `update-operations`
  with `action: "add"`). When it is omitted, the mandatory `en-US` caption is auto-derived using the
  precedence: explicit `title-localizations.en-US` > scalar legacy `title` > scalar legacy `caption` >
  humanized `column-name` (a `Usr` prefix is stripped and PascalCase is space-split, e.g. `UsrDueDate` →
  `Due Date`). A bare `{column-name, type}` add therefore never fails for a missing localization map.
- `update-operations` use `title-localizations` and `description-localizations`.
- When you provide a localization map it must include a non-empty `en-US` value, and the `en-US` value
  must be English (non-English text such as Cyrillic under `en-US` is rejected).
- For an add, the legacy scalar `title`/`caption` are accepted only as an en-US fallback — prefer
  `title-localizations`. The legacy scalar `description` is rejected; use `description-localizations`.

## Column Vocabulary (read-modify-write round trip)

The column field names accepted here are unified with the shape that `get-app-info` returns, so a
column read from `get-app-info` can be sent back without manual field translation. Canonical field
names are accepted, and the legacy read-shape field names are accepted as aliases:

| Concept | Canonical (write) | Read-shape alias (also accepted) |
|---|---|---|
| Column identity | `column-name` (in `update-operations`) / `name` (in `columns`) | `name` in `update-operations`; `column-name` in `columns` |
| Column type | `type` | `data-value-type` |
| Lookup reference | `reference-schema-name` | `reference-schema` |
| Required flag | `required` | `is-required` |
| Caption (add only) | `title-localizations` (OPTIONAL — auto-derived when omitted) | `caption`/`title` (scalar; promoted to the `en-US` localization) |

`get-app-info` returns each column with both the canonical (`name`, `type`, `reference-schema-name`,
`required`) and the legacy (`data-value-type`, `reference-schema`) field names, plus a scalar `caption`.
To modify or remove a column you read, send the same shape back inside an `update-operations` entry and
add the `action` verb (`modify` or `remove`). To add columns, drop the read/create-shape objects into
`columns` (no `action` needed) — the scalar `caption` is promoted to `title-localizations` automatically,
and when no caption is present the `en-US` value is derived from the column name — or send explicit
`update-operations` with `action: "add"`, which follows the same auto-derivation.

## Copying Behavior

- A column that `create-entity`, `create-lookup` or `update-entity` adds is copied when a user copies a record, as in Creatio. `cloneable: false` switches that off.
- A column added with auto-numbering (default source `Sequence`) is not copied unless `cloneable: true` is sent. When you make an existing column auto-numbered, send `cloneable: false` with it: a modify keeps the stored value.
- An existing column keeps its stored value: a different `cloneable` in `columns` doesn't make `create-entity` change the column. To change it, send a `modify` entry in `update-operations`.
- `get-app-info` doesn't report `cloneable`. Read it with [get-entity-schema-column-properties](get-entity-schema-column-properties.md).

## Masking Behavior

- `update-operations` can include `masked` for `Text` and `SecureText` columns.
- `masked` maps to schema-level `isValueMasked`.
- `masked` controls schema-level masking metadata and does not change the storage type.

## Convergent ("ensure") Semantics

`create-lookup` and `update-entity` are **convergent supersets**: each reads the current server
state first and then applies **only the missing delta**, all server-side inside the single batch
call. They are still supersets of the old create/update behavior (they create-if-absent), so the
operation type names are unchanged.

- **`create-lookup` (and the shared `create-entity` create path)** — if the schema is absent it is
  created and its `Lookups` registration is ensured; if it already exists in the target package only
  the missing columns are added (never recreated) and the `Lookups` registration is still ensured
  (idempotent by name). An existing column keeps its type: naming it with another type is a
  [column collision](#collision-failure). An `override` of an inherited lookup is still redirected.
- **`update-entity`** — per-column reconcile: a requested column that is absent is added, one that is
  present but different is modified by an explicit `modify` only, one that is present and identical is a no-op, and a `remove` for
  an already-absent column succeeds as "ensure absent". **Columns you do not name are left
  untouched** — there is no delete-unlisted full reconcile. Type comparison is by canonical
  `DataValueType` ordinal (with a case-insensitive string fallback), so a replay whose read-back
  friendly type name diverges from the request vocabulary (e.g. `phoneNumber`, `text50`, `Float`) is
  still recognized as satisfied.

**Re-run safety.** Because the ops apply only the delta, **re-submitting the identical batch verbatim
is the safe recovery path** after an ambiguous failure (the request may have reached the server but
the response was lost) — **for a schema-only batch**. Already-applied schema operations replay as
`already-satisfied`/`reconciled` with no duplicate mutation. Within 24 hours the identical batch first
answers the stored result of its earlier run; `"run-again": true` applies it again (see
[Progress](#progress)). Do **not** hand-compose a catch-up batch
of only the operations that failed or did not run. When the batch also carries `seed-data` (inline
`seed-rows` or a standalone `seed-data` op), a whole-batch replay is **only** safe when every seed row
carries a `Name` or an `Id` (see [Seed Data Replay Contract](#seed-data-replay-contract)); otherwise
resubmit `resume-plan.operations` instead, because a row with neither is inserted again.

### `outcome` discriminator

Each per-operation result carries an additive `outcome` field (omitted for `seed-data`):

| `outcome` | Meaning |
|---|---|
| `created` | The schema (or column set) did not exist and was created. |
| `reconciled` | The schema already existed; only the missing columns and the explicit changes were applied. |
| `already-satisfied` | The requested shape was already present; no mutation was issued. |
| `collision` | A durable collision — a same-name schema in another package, an incompatible parent/kind, a create carrying another title for an existing schema, or a create or an `update-entity` `add` naming a present column of a different type. The op failed (`success: false`). |

`reconciled` and `already-satisfied` are **successes**, not failures.

### Seeded rows (`rows`)

A `seed-data` result (inline `seed-rows` of a create, or a standalone `seed-data` operation) carries
`rows`: one entry per requested seed row, in request order, so a caller joins each row to its record
without parsing the `Created row: <id> (Name=…)` messages. The messages are unchanged.

```json
"rows": [
  { "index": 0, "id": "5b6c…", "outcome": "created" },
  { "index": 1, "id": "9d0e…", "outcome": "skipped-existing" }
]
```

| Field | Meaning |
|---|---|
| `index` | Zero-based position of the row in the operation's `seed-rows`. |
| `id` | The record id the row created or was bound to; `null` when `outcome` is `failed`. |
| `outcome` | `created` (inserted), `skipped-existing` (its `Name` or `Id` matched an existing record, which the row was bound to without writing it), or `failed`. |

`failed` means the seed failed and did not report that row, so it may or may not be on the site. Read
the table before resubmitting (see [Seed Data Replay Contract](#seed-data-replay-contract)). When a
seed fails only on a translation after inserting its rows, those rows are still `created`. Other
operations carry no `rows`, and neither does an inline seed that was skipped because its schema
already existed: that seed did not run, and the `resume-plan` carries it as a `seed-data` operation.

### Collision failure

A durable collision is detected pre-emptively (before any mutation) and fails that operation with
`success: false`, `outcome: "collision"` and a user-friendly `error` string. A **schema collision** also
carries a `collision-info` object naming the owning package. It is raised when:

- the requested schema name already exists in a **different** package — **except** a `create-entity`
  op with `extend-parent: true`, where a same-name schema in another package is the intended
  replacement target and is classified `created` (not a collision); or
- a same-package schema exists but its parent/kind is **incompatible** with the request (e.g. a
  `BaseEntity`-derived entity vs. the requested `BaseLookup`).
- a same-package schema exists and the `create-lookup` / `create-entity` (without `extend-parent`)
  carries an `en-US` title that differs from the stored `en-US` title (compared after trimming, case
  included). A create converges the columns of an existing schema and never renames it, so the title
  would otherwise be dropped while the operation reports `already-satisfied`. Rename with
  `set-entity-schema-properties`. Other cultures are not compared, because the site can store the
  parent schema's title in them. If the stored title cannot be read, the operation still converges the
  columns and its `messages` carry a warning that the title was not compared.

`create-lookup`, `create-entity` and an `update-entity` `add` also raise a **column collision** when
they name a column that is already present with a **different** type. They are never turned into a
type-changing `modify`, because a changed type can lose what people entered. A genuine replay of your
own request carries the same type and is a no-op, so a type divergence means a *different*,
pre-existing column already owns that name. For `update-entity` this applies to an explicit
`action: "add"` and to every item of a `columns` add-batch alike. The operation fails with
`success: false` and `outcome: "collision"`, its `error` names **every** colliding column with its
existing and requested type, and no mutation is issued (columns that would have been added in the
same batch are not applied either). There is no `collision-info` — that block names a colliding
*schema's* package and does not apply here.

Operations inside one `update-entity` are reconciled **in order**, each against the state its
predecessors leave behind. So an ordered `remove` + `add` of the same column recreates it (the
re-add correctly sees the column as absent), and a remove-then-re-add at a *different* type is a
legitimate recreate rather than a collision.

A `File` column is compared by the type stored in the target package, because the read of the whole
object reports `File` and `Binary` alike. If the package doesn't show the column, clio can't tell its
type and leaves the column alone.

To change a present column's type in place, send an `update-entity` operation with an explicit `modify`:

```json
{"action": "modify", "column-name": "UsrCode", "type": "Text"}
```

A batch that creates a column and then changes its type with a `modify` collides when you submit it
again: the create names the old type. Send the column with its new type instead.

This means a `get-app-info` → edit → `columns` round-trip can add columns and leave matching ones
untouched, but **cannot** change a type — switch that item to an explicit `modify`.

A per-column type/shape mismatch that the backend rejects on an explicit `modify` is a
**modify-conflict**, NOT a collision: it fails with `success: false` + `error`, and carries neither
`collision-info` nor the `collision` outcome.

## Seed Data Replay Contract

Seed-data (`seed-rows`) binds a row to an existing record instead of inserting it again in two cases:
the target schema has a `Name` column and a record with the row's `Name` exists, or the row's `Id` is
already in the table. A row with neither a `Name` nor an `Id` gets a new `Id` and is inserted again
every time it runs, so seed-data is not replay-safe for such rows. Running a batch again (a changed
batch, or the same batch with `"run-again": true`) skips the rows already present by `Name` or `Id`
and creates no duplicates of them.

## File System Development Mode

`create-lookup` (its `Lookups` registration, the `Lookup_<name>` data binding) and seed rows (from
`seed-rows` or a `seed-data` operation) are written as package data bindings. In file system development
mode, or when that mode cannot be read, the platform saves them to the database only, and the package
folder on disk gets no `Data/<binding>` folder. The operation still succeeds, and its `messages` carry a
warning naming `Pkg/<package>/Data/<binding>` and `clio pkg-to-file-system`, which writes them to disk.
That command rewrites every package folder from the database, so commit on-disk work first, and run it
before the next `pkg-to-db`.

## Response

```json
{
  "success": true,
  "results": [
    {"type": "create-lookup", "schema-name": "UsrTodoStatus", "success": true, "status": "completed", "operation-index": 0, "outcome": "created"},
    {"type": "seed-data", "schema-name": "UsrTodoStatus", "success": true, "status": "completed", "operation-index": 0},
    {"type": "create-lookup", "schema-name": "UsrTodoPriority", "success": true, "status": "completed", "operation-index": 1, "outcome": "already-satisfied"},
    {"type": "seed-data", "schema-name": "UsrTodoPriority", "success": true, "status": "completed", "operation-index": 1},
    {"type": "update-entity", "schema-name": "UsrTodoList", "success": true, "status": "completed", "operation-index": 2, "outcome": "reconciled"}
  ]
}
```

Each result carries:

- `type` — the result discriminator: `create-lookup`, `create-entity`, `update-entity`, or `seed-data` (either a standalone seed-data operation or the synthetic follow-up step after a create with inline `seed-rows`).
- `status` — machine-readable `completed` or `failed`.
- `operation-index` — the zero-based index of the originating operation in the request `operations` array.
- `outcome` — additive convergence discriminator (`created` | `reconciled` | `already-satisfied` | `collision`), omitted when null and for `seed-data` — see [Convergent Semantics](#convergent-ensure-semantics).
- `attempts` — present only when the operation was retried for a transient network fault; the number of attempts made.
- `site-response` — present on a failed operation the site answered: the HTTP status, and the site's own message and code when the body carries them.
- `diagnostic` — present beside `site-response`. Its side effect is always unknown, because an operation sends several writes and may be retried: read the schema back before you run the operation again.

Next to `results`, the reply carries `odata-model` and `warnings` after a change OData sees (see
[OData model check](#odata-model-check)), and `in-progress` when the call answered at its response
deadline (see [Progress](#progress)). `earlier-run` marks the stored result of the same batch that already
ran, and `outcome-unknown` a run that stopped without a result (see [Progress](#progress)).

Operations that never ran are **not** included in `results` — they are enumerated in the `resume-plan` (see below).

## Error Handling

Operations execute in order and **stop on the first failure**. Subsequent operations may depend
on earlier ones (e.g., a lookup must exist and be registered before it can be maintained through
`Lookups` or referenced as a column type).

### Invalid field shape (rejected before any server call)

An operation whose JSON carries a field the tool cannot bind — or whose `schema-name` is missing or
blank — is rejected before that operation issues its first server call, including before the
convergence read. The operation result carries `success: false` and an `error` that names the
unbindable fields, the canonical name to rename each one to, and the full list of valid operation
fields. Nothing is applied for that operation, and the batch stops there like any other failure.

Scope matters for recovery: this is a **per-operation** gate, so operations earlier in the batch have
already been applied and are listed in `results` as `completed` — do not resend them. An unbindable
**top-level** field (`environment-name`, `package-name`, `operations`) is caught before the batch
starts at all, so in that case nothing was applied anywhere.

This class of failure is deliberately **not** echoed back verbatim: the failed operation is omitted
from `resume-plan.operations` (see [Resume plan](#resume-plan)), because resubmitting the same payload
would only repeat the rejection.

### Transient network retry

A transient network-level failure (DNS resolution failure, connection reset/refused, timeout, or a
gateway `502`/`503`/`504` response) no longer aborts the batch on the first occurrence. Each operation
is retried up to 3 attempts with a short backoff before it is failed. Durable errors (server-side
validation, compilation, business, or authorization failures) are **not** retried and fail on the
first attempt.

### Resume plan

When the batch aborts before completing, the response carries a `resume-plan` so the caller can
resume from the point of failure without re-running the whole batch:

```json
{
  "success": false,
  "results": [
    {"type": "create-lookup", "schema-name": "UsrTodoStatus", "success": true, "status": "completed", "operation-index": 0},
    {"type": "create-lookup", "schema-name": "UsrGenre", "success": false, "status": "failed", "operation-index": 1, "attempts": 3, "error": "..."}
  ],
  "resume-plan": {
    "instruction": "Batch aborted before completing. Resubmit ONLY the operations in resume-plan.operations ...",
    "failed-operation": {"operation-index": 1, "type": "create-lookup", "schema-name": "UsrGenre", "error": "..."},
    "not-run-operation-indexes": [2, 3],
    "operations": [
      {"type": "create-lookup", "schema-name": "UsrGenre", "title-localizations": {"en-US": "Genre"}},
      {"type": "update-entity", "schema-name": "UsrBooks", "update-operations": [/* ... */]},
      {"type": "update-entity", "schema-name": "UsrReaders", "update-operations": [/* ... */]}
    ]
  }
}
```

`resume-plan.operations` contains the failed operation followed by every not-run operation, echoed in
re-submittable input shape. Resubmit **only** `resume-plan.operations` as a new `sync-schemas` call;
do not resend the operations already marked `completed`. When the plan lists the whole batch you sent (a
batch of one operation, or a failure of the first one), it is the same batch: add `"run-again": true`, or
the call answers the stored failure and applies nothing (see [Progress](#progress)).

**Exception — field-shape rejection.** When the operation failed the field-shape check (an unbindable
field name, a missing `schema-name`, a `type` that binds to no operation, or a virtual `create-entity`
that carries `seed-rows`), it is deliberately **omitted** from `resume-plan.operations`, and
`instruction` says so: correct what `failed-operation.error` reports, then resubmit that operation together with the operations the plan does
list. When that rejected operation was the last (or only) one and nothing was deferred,
`resume-plan.operations` comes back as an **empty array** — the plan is still emitted, because
`failed-operation` and `not-run-operation-indexes` are what a recovering caller reads. An empty
`operations` means "nothing here is resubmittable as sent", not "the plan is missing".

**Presence.** `resume-plan` is present whenever the batch aborted, and also on a fully successful batch
that deferred an inline seed (the deferred `seed-data` operations are carried in `operations`). Its
presence is therefore not a failure signal — read `success` and `results[*].status` for that.

**`operation-index` on a whole-call rejection.** When the arguments are rejected before the
`operations` array is even read (a mis-keyed, missing or empty `operations`, an unbindable top-level field),
the single result in `results` describes the CALL, not an operation, and carries
`"type": "sync-schemas"` and `"operation-index": -1`. A real operation index is zero-based, so `-1` cannot
be mistaken for one. No `resume-plan` is sent: nothing ran, so fix the call and submit it whole.

When a create succeeded but its inline seeding failed, the resume operation for that step is a standalone `seed-data` operation (not another
create), so resuming never recreates the already-created schema.

#### Deferred inline seed (successful batch)

A **fully successful** batch also carries a `resume-plan` in one case: an inline `seed-rows` step was
deliberately skipped because its create converged to `already-satisfied` (the verbatim-replay signal —
inline rows without a `Name`/`Id` are not replay-safe, so re-running them would double-insert). That
plan has **no** `failed-operation`; `not-run-operation-indexes` names the operations whose inline seed
was deferred, and `operations` carries the equivalent standalone `seed-data` ops (which reconcile rows
by key):

```json
{
  "success": true,
  "results": [
    {"type": "create-lookup", "schema-name": "UsrTodoStatus", "success": true, "status": "completed", "outcome": "already-satisfied", "operation-index": 0},
    {"type": "seed-data", "schema-name": "UsrTodoStatus", "success": true, "status": "completed", "outcome": "already-satisfied", "operation-index": 0, "messages": ["... inline seed-rows were SKIPPED ..."]}
  ],
  "resume-plan": {
    "instruction": "Batch completed, but the inline seed-rows of the operations listed in resume-plan.not-run-operation-indexes were SKIPPED ...",
    "not-run-operation-indexes": [0],
    "operations": [
      {"type": "seed-data", "schema-name": "UsrTodoStatus", "seed-rows": [/* ... */]}
    ]
  }
}
```

Resubmit those operations **only if the rows are not yet on the server**. This matters because
`already-satisfied` cannot distinguish "the schema and its rows already existed" from "an earlier retry
attempt of *this* call created the schema but lost its response" — in the second case the rows were
never seeded, so the plan is the recovery affordance. Never resubmit the create ops: they are already
satisfied.

A failed operation carries `success: false` and a user-friendly `error`. A durable collision
additionally carries `outcome: "collision"`, and a schema collision also `collision-info` (owning package). The safe recovery
after an ambiguous failure is to fix the real cause (if any) and **re-submit the identical batch** when
it is schema-only — the convergent ops replay already-applied work as `already-satisfied`/`reconciled`.
If the batch seeds data, resubmit `resume-plan.operations` instead unless every seed row carries a
`Name` or an `Id`, since a row with neither is inserted again.

## See Also

- `create-lookup` — create a single lookup schema
- `create-entity-schema` — create a single entity schema
- `update-entity-schema` — apply batch column mutations
- `create-data-binding-db` — seed data into an entity
