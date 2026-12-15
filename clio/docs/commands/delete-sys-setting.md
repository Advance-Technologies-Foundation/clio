# delete-sys-setting

Delete a system setting with **every value it has** (the All employees default and each user or
role value) and its access rights. The delete cannot be undone.

```sh
clio delete-sys-setting -e dev --code UsrOrderLimit --preview
clio delete-sys-setting -e dev --code UsrOrderLimit --confirm --plan-checksum sha256:…
```

Alias: `delete-syssetting`.

| Argument | Required | Meaning |
|---|---|---|
| `--code` | Yes | Exact code of the setting. Case matters: a code that differs only in case answers `not-found` with `did-you-mean`. |
| `--preview` | No | Print the plan (setting, values, bindings, warnings) with its `plan-checksum`, and write nothing. Combined with `--confirm` or `--plan-checksum` it is refused as `invalid-request` (exit 1). |
| `--confirm` | No | Delete without a prompt. Required in a non-interactive run. |
| `--plan-checksum` | No | With `--confirm`: the `plan-checksum` of a preview. When the setting, its values or its bindings changed since, the answer is `plan-changed` and nothing is deleted. |
| `--keep-package-bindings` | No | Delete even though data bindings of editable packages ship the setting. Those packages keep shipping it, and their next install creates it again. Never overrides `foreign-package`. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

## How the confirmation works

- `--preview` writes nothing and exits 0 when the plan may proceed.
- Without `--confirm`, an interactive run shows the plan and asks; a non-interactive run is refused
  before any request.
- `--confirm` without `--plan-checksum` previews and deletes in one run. With `--plan-checksum` the
  delete is bound to the preview you saved.
- With `--keep-package-bindings` an interactive run asks about the kept bindings separately.

On MCP the same tool answers the first call with `needs-user-confirmation` and a `plan-checksum`;
the agent shows the plan, asks the user in chat, and only on an explicit yes repeats the call with
`confirm: true` and that checksum.

## What refuses the delete

Nothing is deleted in any of these cases:

| Status | When | Override |
|---|---|---|
| `not-found` | No setting has exactly this code. | — |
| `forbidden` | The user lacks the `CanManageSysSettings` operation (the platform needs it to delete) or `CanManageSolution` (clio needs it to read the values and the bindings). | — |
| `bound-in-package` | A data binding of an editable package ships the setting or one of its values. | `--keep-package-bindings` |
| `foreign-package` | A package that cannot be edited on this environment ships it: its `Maintainer` is not the `Maintainer` system setting, or it was installed from an archive. | none |
| `code-without-prefix` | Nothing ships the setting and its code does not start with the `SchemaNamePrefix` of the environment, so it is treated as a product setting created by product code or an install script. | none |
| `unavailable` | A fact the decision needs (rights, the definition, the values, the bindings, the prefix) could not be read, or the setting has 10,000 or more values, which clio does not read in full. | — |

A binding counts as shipping the setting by the rules package install applies: a `SysSettings` row
with this code (or, without a code cell, this Id), and a `SysSettingsValue` row that points at the
setting or is one of its value rows. Bindings whose data cannot be read are reported in an
`unverified-bindings` warning; one named `SysSettings_<code>` or `SysSettingsValue_<code>` refuses
the delete as `unavailable`, since it almost certainly ships it.

## Outcome

After the delete call clio reads the database back. The read-back, not the platform's
`rowsAffected`, decides the status:

| Status | Meaning |
|---|---|
| `deleted` | Neither the setting nor a value row is left. `success` is `true` only here. |
| `delete-unverified` | The read-back failed. Check with `get-sys-setting` before retrying. |
| `delete-failed` | The setting or a value row is still there. |
| `forbidden` | The environment refused the delete as a rights failure. |

`deleted` may carry `metadata-cache-stale` when the platform answered `rowsAffected: 0` although
the rows are gone (a cache step failed): clio clears the sys-settings cache, and when that fails the
warning's remedy is an application restart. It carries `delete-call-failed` when the call failed but
the rows are gone: do not repeat the delete.

## What clio does not check

What reads the code: entity column defaults taken from the setting, `[#SysSettings.<code>#]` in
process formulas and scripts, C# and client code. The `usages-not-checked` warning is always
present; search the workspace for the code before deleting. Portal-readable settings add a
`portal-readable` warning, and user or role values add `values-of-other-units`.

## Result

The command prints JSON to stdout; a failure's error line, with its correlation ID, goes to stderr.

```json
{
  "success": true,
  "status": "deleted",
  "code": "UsrOrderLimit",
  "deleted": true,
  "setting": {"id": "…", "name": "Order limit", "value-type-name": "Integer", "is-cacheable": true, "is-personal": false, "is-ssp-available": false, "default-value": "100"},
  "values": {"all-employees": true, "user-values": 1, "role-values": 0, "units": [{"name": "Supervisor", "kind": "user"}], "units-truncated": false},
  "bindings": [],
  "keep-package-bindings": false,
  "warnings": [{"kind": "usages-not-checked", "message": "…"}, {"kind": "values-of-other-units", "message": "…"}],
  "rows-affected": 1,
  "values-removed": 2
}
```

Exit code 0 for `deleted`, for `--preview` of a plan that may proceed, and for a declined prompt; 1
otherwise.

## Related

- `get-sys-setting` (MCP) answers `success: false` with error-category `NotFound` for a code that
  does not exist, so it confirms a delete.
- `create-sys-setting` (MCP) and `set-syssetting` create a setting; `update-sys-setting-definition`
  changes its properties.
