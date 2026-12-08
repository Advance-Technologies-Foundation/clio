# SPEC: guarded schema delete and removal of page resource registrations

Ticket: ENG-108459 (consumer: the Freedom UI page optimizer of the AI app development toolkit, ENG-108326, plan §0.8)

## Problem

A structural page refactoring creates schemas (a client module) and page resource registrations. When a later step
fails, the agent must remove exactly what it created. clio could not do that safely:

- `delete-schema` resolves the target by name only and deletes the first layer with that name, with no UId,
  package or checksum precondition, so it can delete another package's layer or a schema changed meanwhile;
- a body-only `update-page` restore keeps every stored resource entry (`ResourceStringHelper.CleanAndMerge` copies
  them forward), so resource keys added since stay registered.

## Contract

### `delete-schema` (CLI and MCP; workspace and `--remote` mode)

| Argument | Precondition | Refusal reason |
|---|---|---|
| `schema-uid` | a layer with the name has this UId | `schema-uid-mismatch` |
| `package-name` | a matching layer is stored in this package | `package-mismatch` |
| (any) | exactly one layer remains | `ambiguous-target` |
| `checksum` | the layer's `SysSchema.Checksum` equals it | `checksum-mismatch` |
| `checksum` | the stored checksum is non-empty and readable | `checksum-unavailable` |

All checks run before the Delete request. A refusal fails the command with
`Delete refused (conflict: <reason>): ... Nothing was deleted.` The checksum check fails closed (unlike
`update-page`), because a delete cannot be undone. Without any of the three arguments the behaviour is unchanged.

### `update-page` `remove-resources` (CLI `--remove-resources`)

A JSON array of keys whose entries (every culture) are removed from the editable schema's own
`localizableStrings` in the same save. It requires a checksum (`checksum` / `--expected-checksum`), refuses
`force`, and is refused when the conflict check did not compare the page, when the written body still references a
key, or when `resources` also passes it. Removed keys are returned in `removedResourceKeys`; a key not registered
on the page itself is a warning. A dry run reports what the save would remove. Without the argument the save is
unchanged.

## Acceptance criteria

- AC1: a delete with a stale checksum or another layer's UId is refused and deletes nothing.
- AC2: a resource registration added by an agent can be removed, and a later read shows it gone.
- AC3: existing delete-by-name and page-update calls behave as today.
- AC4: unit and e2e tests cover refusal and success paths.

## Tests

- Unit: `DeleteSchemaGuardTests`, `PageUpdateCommandResourceRemovalTests`, `DeleteSchemaToolTests`,
  `PageUpdateToolRemoveResourcesTests`.
- E2E: `GuardedCompensationE2ETests` (served contracts; sandbox scenario that adds a key, removes it with
  `remove-resources`, and deletes the page with stale, foreign and matching guards).
