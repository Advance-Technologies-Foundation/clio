# Delete a system setting in two calls, refusing what a package would bring back

Jira: ENG-108501. Status: accepted at the owner review of 2026-12-04. D and Q numbers refer to the plan
[sys-settings-gaps-delete.md](https://creatio.ghe.com/engineering/bpms-tools-research/blob/research/sys-settings-gaps/sys-settings-gaps/sys-settings-gaps-delete.md).

Add a long-tail tool `delete-sys-setting`, reached through `clio-run`, and a CLI verb of the same name. The delete is
the platform's `DeleteSysSettingRequest {"primaryColumnValues":[id]}`: it checks `CanManageSysSettings`, removes the
value rows, the rights rows and the cache entry, and is what the System settings section sends. OData `DELETE` and a
generic `DeleteQuery` are refused on these schemas, and no cliogate endpoint is needed.

**Two calls (D1).** The host's approval of a destructive call is not the user's yes: an agent can approve itself. So
the first call writes nothing and returns the plan; the second needs `confirm: true` and the plan's checksum.
The checksum is `sha256` over the environment URL, setting Id, code, value type, the sorted value-row Ids,
`keep-package-bindings`, the sorted binding UIds and the sorted UIds of the bindings that could not be read
(`SysSettingPlanChecksum`). Anything else in the plan, such as
names or warning texts, may change without invalidating the user's yes. A mismatch answers `plan-changed` with the new
plan and its checksum, to show the user again.

**Refusals (D4, D21).** A package that ships the setting would create it again on its next install, here or on
another environment, so a delete that leaves it shipping is not a clean delete:
- `foreign-package`: a binding is in a package this environment cannot edit (`IPackageEditabilityCheck`: install type
  0 and the system `Maintainer`, as `bind-printable` uses). There is no override: the user cannot fix that package.
- `bound-in-package`: every binding is in an editable package. The user removes the bindings, or answers a separate yes
  to `keep-package-bindings: true`, which is part of the checksum.
- `code-without-prefix`: unbound and outside the environment's `SchemaNamePrefix`, so most likely a product setting.
  Skipped when the prefix is empty.

Bindings are found from one read of `SysPackageSchemaData` per schema (`SysSettings`, `SysSettingsValue`), decoded
in memory and matched by code, Id, setting Id or value-row Id. A definition row matched by code adds its Id, so a
value binding of an older copy of the setting is found too. A binding whose data cannot be decoded is reported as
unverified: a warning, not a refusal, because one broken binding in any package would otherwise block every delete on
the environment. The user sees the warning, the checksum covers those bindings, and a setting that no readable binding
ships still meets the prefix rule (skipped when the prefix is empty). A binding named for the code refuses as `unavailable`.
The binding read and the value read are capped at 10000 rows each; a truncated read refuses as `unavailable`.
The value read is judged last: its refusal points the user to the System settings section, so a setting that a package or
the product ships is refused for that reason first.

**Outcome by read-back (D7).** The platform answers `success: true` whatever it removed, so the result comes from a
read of the setting and its value rows afterwards: `deleted` when both are gone; `metadata-cache-stale` (with
`ClearSysSettingsCacheRequest`, then a restart as the remedy) when the rows are gone but `rowsAffected` was 0;
`delete-call-failed` when the call threw but the rows are gone; `delete-unverified` when the read-back failed;
`delete-failed` when the rows are still there. The call is sent once, never retried (`NonReplayablePost`).

**Not checked (D9).** What reads the code - entity column defaults, `[#SysSettings.Code#]` in processes, C# and client
code - is not scanned; every preview and result warns about it.

**S5.** `get-sys-setting` used to answer `success: true` with an empty value for a code that does not exist, which an
agent read as "exists, no value". It now answers `NotFound`; a setting without an All employees value still answers
an empty success. The new `NotFound` category also replaces `Validation` for unknown codes in
`update-sys-setting-definition`.

**Implementation choices that differ from the plan's sketch.** The decision logic sits in `ISysSettingDeletion`, not
in `SysSettingsCommand`, so the tool and the CLI share it without the command's other paths; the plan text calls it
part of the command. Editability uses `IPackageEditabilityCheck` instead of a copy of `PackageDeletionPreflight`'s
rule. The definition is read with the existing `GetSysSettingDefinitionWithoutValueRows`, then the code is compared
ordinally, so a match that differs in case becomes `not-found` with `did-you-mean`.
