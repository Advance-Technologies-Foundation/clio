# Change system setting properties with a separate read-merge-write tool

Jira: ENG-108502. Status: accepted at the owner review of 2026-12-04; D15 and D19 are tentative until refinement.
D and O numbers refer to the plan
[sys-settings-gaps-definition.md](https://creatio.ghe.com/engineering/bpms-tools-research/blob/research/sys-settings-gaps/sys-settings-gaps/sys-settings-gaps-definition.md).

Add a long-tail tool `update-sys-setting-definition`, reached through `clio-run`, and a CLI verb of the same name
(D3). Do not add optional arguments to `update-sys-setting` (O1). That tool's contract is the All employees value,
with its own endpoint, success signal and read-back, and one approval would cover two effects. A separate tool
makes "the value is not changed" structural. `get-sys-setting` only gains trailing optional fields (D12); the other
tools keep their contracts.

`UpdateSysSettingRequest` resets the columns it is not sent. On the stand, a partial body cleared a Lookup's target
and its caching flag. So the write is read-merge-write (D5):
1. Read the `SysSettings` row by code, the model `get-sys-setting` uses (not `VwSysSetting`, O9).
2. Merge only the requested properties.
3. Read the definition again just before the write. The handler has no version check, and the scans between the
   first read and the write take seconds, so a definition changed in that window is `failed` with nothing written
   (a deleted one is `not-found`); the full body would otherwise undo the other change.
4. Post one full body that resends the stored code, type, reference schema and portal flag. Send the stored code,
   not the argument, because the code filter may ignore case on MSSQL. A write that throws is `failed`, and its
   recovery says to read the setting first: the change may have been saved.
5. Count success by `rowsAffected == 1`; the platform answers `success: true` even for an unknown id. On 0, read
   again: a missing setting is `not-found`, a present one is `failed`. Any other count is `failed`.
6. Read the definition back. A requested property, or a resent code, type, Lookup target or portal flag, that
   differs gives `read-back-mismatch`; so does a read-back that throws after a confirmed save, with an error that
   says the change was saved.

OData and `UpdateQuery` are refused by the platform (O6), and no cliogate endpoint is needed (O7).

Never post a value (D6). The settings card does, and for a personal setting that creates the admin's own value row
(O8). clio takes a snapshot of every value row before and after the write: Id, unit, typed columns and `ModifiedOn`,
newly mapped. It compares the two as sets by Id. A difference gives `value-unchanged: false` and a warning.

Refused arguments are not advertised (O2). Long-tail arguments drop unknown keys silently (O3), so a
`[JsonExtensionData]` bag refuses them (D4):
- `value-type-name`, `new-code`, `reference-schema-name` and `is-ssp-available` when they differ from the stored
  value; an equal value is ignored;
- `value` and `value-file-path` always;
- any other key, as `unknown-argument`.

Hidden CLI options feed the same record. The platform accepts code and type changes, but clio refuses both (D2).
After a type change the values stay in the old typed column (O4). After a code change the rights stay on the old
code, and references use the code text (O5). The refusal texts are fixed in `SysSettingFailureTexts`.

Caching follows the settings card (D7). The card disables caching for seven types, which Core also does not
preload. For those types `true` over a stored `false` is refused, and `false` is always allowed. A stored `true` is
kept when the request does not touch the flag. A repeated `true` is `no-change`, with the warning `cacheable-type`.

The tool reports facts and never refuses on them (D10, D19):
- the count of user and role value rows;
- when the name changes, the other codes with the new name, compared in memory and ignoring case;
- the package bindings, from one `SysPackageSchemaData` read that matches the Id or the Code cell.
  Bound Ids can differ, and a scan by binding name misses renamed bindings (O11).

`editable` comes from `IPackageEditabilityCheck` (`ReadSystemMaintainer` + `Evaluate`), the rule `bind-printable`
uses: an unset `Maintainer` setting or an unread install type is not editable. (`PackageDeletionPreflight.IsForeign`
answers whether a delete needs confirmation, a different question.) A failed scan gives `null` and
`bindings-not-checked`, and a failed name lookup gives `null` and `duplicate-name-not-checked`, not a failure. Only
environment read failures are tolerated - a transport, authentication, non-JSON or provider failure anywhere in the
exception chain, including inside the `AggregateException` the client's synchronous waits raise, and a SelectQuery
`success:false`, which the scan turns into a provider failure. A defect in clio fails the call before the write. The
guidance re-creates a stale binding only in an editable package; an `editable: false` package is reported, never
changed. `FindDefinitionBindings(Guid, string)` stays stable for ENG-108501's shared
scanner.

The tool is not two-phase (D13, O10). Every change can be reverted with the same tool, and the response carries
`before`. Approval comes from `Destructive=true` and `Idempotent=true`, as for `update-sys-setting`. `dry-run`
previews, and its facts narrow to `read`. `not-found` uses `Validation` until ENG-108501 adds `NotFound` (D14).

There is no Creatio Core change (D18); requests to Core go to F3. Names are written in the connected user's culture
only (D9). The platform points not yet measured are the stand checks SV4, SV8, SV9, SV13 and SV14.
