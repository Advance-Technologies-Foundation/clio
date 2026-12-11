# update-sys-setting-definition

Change the **properties** of an existing system setting: its name, description, caching flag and
"save value for current user" flag. The value is never changed.

```sh
clio update-sys-setting-definition -e dev --code UsrDeliveryMode --name "Default delivery mode" --dry-run
clio update-sys-setting-definition -e dev --code UsrDeliveryMode --name "Default delivery mode"
```

| Argument | Required | Meaning |
|---|---|---|
| `--code` | Yes | Code of an existing system setting. |
| `--name` | No | New display name. A blank name is refused (`invalid-name`). |
| `--description` | No | New description. An empty string (`--description ""`) clears it. |
| `--is-cacheable` | No | `true` or `false`. `true` is refused (`cacheable-not-allowed-for-type`) for Binary, LongText, MaxSizeText, SecureText, Date, Time and DateTime settings that are not cached now. |
| `--is-personal` | No | `true` or `false`: the "save value for current user" flag. |
| `--dry-run` | No | Return the merged definition and the facts below, and write nothing (`preview`, or `no-change` when nothing differs). |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

Pass at least one of `--name`, `--description`, `--is-cacheable`, `--is-personal`; every property
you omit keeps its stored value. With none, the answer is `nothing-to-change`.

## What is never changed

- **The value.** The value rows are not written. Use `set-syssetting` or MCP `update-sys-setting`
  for the value; a value passed here is refused (`value-not-accepted`).
- **The code, the value type, the Lookup schema and the portal flag.** They are read from the
  environment and sent back unchanged. A different code, type, Lookup schema or portal flag is
  refused with its own status; the same one (the type compared after the `Currency`=`Money` and
  `Decimal`=`Float` aliases) is ignored. To change the type, create a new setting with
  `create-sys-setting` and move the readers to it.

## Behaviour to know

- **Culture.** The name and description are written in the connected user's profile culture only;
  other languages keep their text.
- **Caching.** A changed caching flag makes Creatio reload the server value cache for the setting.
  Browser sessions that are already open may keep the old value until the user logs in again.
- **Personal flag.** When the flag changes and user or role values exist, which value wins changes:
  with the flag on, a user's own value wins; with it off, a role value set later can override.
- **Duplicate names.** When the name changes, other settings with the new name are reported in
  `duplicate-name-codes`, not refused. When they cannot be read, `duplicate-name-codes` is missing
  and a `duplicate-name-not-checked` warning says so.
- **Package bindings.** A package that ships this setting still carries the old properties, and
  its next install writes them back. `package-bindings` lists each binding with `editable`: `true`
  when the package can be changed here (not installed from an archive, and its maintainer is the
  `Maintainer` system setting; `false` also when that setting cannot be read). Re-create a binding only
  in an editable package; report a package with `editable: false` instead of changing it.
  `unverified: true` marks a binding whose data could not be read: it may not ship this setting, so
  check it with `read-data-binding-db` before re-creating it. When the bindings cannot be read,
  `package-bindings` is missing and a `bindings-not-checked` warning says so.
- **Rights.** The connected user needs permission to manage system settings; the platform checks it.

## Result

The command prints JSON to stdout; a failure's error line, with its correlation ID, goes to stderr. Exit code 0 for
`updated`, `no-change` and `preview`; 1 otherwise.

```json
{
  "success": true,
  "status": "updated",
  "code": "UsrDeliveryMode",
  "id": "…",
  "changed": ["name"],
  "before": {"name": "Delivery mode", "description": "", "value-type-name": "Lookup", "reference-schema-name": "Contact", "is-cacheable": true, "is-personal": false, "is-ssp-available": false},
  "after": {"name": "Default delivery mode", "description": "", "value-type-name": "Lookup", "reference-schema-name": "Contact", "is-cacheable": true, "is-personal": false, "is-ssp-available": false},
  "value-unchanged": true,
  "user-or-role-value-count": 0,
  "duplicate-name-codes": [],
  "package-bindings": [],
  "warnings": [{"kind": "name-culture", "message": "…"}]
}
```

Just before the write the definition is read again: when someone else changed it during the call,
the answer is `failed` and nothing is written, because every property is sent back and their
change would be undone. After the write the definition is read back. A requested property that
reads back differently is `read-back-mismatch`, and so is a read-back that fails after the save
was confirmed. `rowsAffected` 0 is `not-found` when the setting is gone and `failed` otherwise. A
write request that fails without an answer is `failed`, and its `recovery-action` says to read the
setting first: the change may have been saved. `value-unchanged` is `false`, with a
`value-rows-changed` warning, when a value row was written by someone else during the call.

Statuses: `updated`, `no-change`, `preview`, `nothing-to-change`, `invalid-name`, `invalid-request`,
`unknown-argument`, `value-not-accepted`, `code-change-not-supported`,
`value-type-change-not-supported`, `reference-schema-change-not-supported`, `ssp-flag-not-supported`,
`cacheable-not-allowed-for-type`, `not-found`, `failed`, `read-back-mismatch`. A failure carries
`error`, `error-category`, `cause`, `recovery-action` and `correlation-id`.

Warning kinds: `name-culture`, `cache-reload`, `cacheable-type`, `personal-precedence`, `duplicate-name`,
`duplicate-name-not-checked`, `package-binding-stale`, `bindings-not-checked`, `value-rows-changed`.

## MCP through clio-run

The tool is not resident; read its contract with `get-tool-contract` and call it through `clio-run`.
Read the setting with `get-sys-setting` first: it now returns the definition fields with the value.

```json
{
  "command": "update-sys-setting-definition",
  "args": {
    "environment-name": "dev",
    "code": "UsrDeliveryMode",
    "name": "Default delivery mode",
    "dry-run": true
  }
}
```

The MCP result has the same fields as the CLI JSON.
