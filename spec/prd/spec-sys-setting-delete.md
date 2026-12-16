# Delete a system setting

Jira: ENG-108501. Source: the owner-reviewed plan
[sys-settings-gaps-delete.md](https://creatio.ghe.com/engineering/bpms-tools-research/blob/research/sys-settings-gaps/sys-settings-gaps/sys-settings-gaps-delete.md)
§1, §2, §11, §13.

- Problem: clio creates system settings but cannot delete one. `SysSettings` and `SysSettingsValue` are
  permission-protected, so the generic data tools refuse to remove them, and a setting created by mistake stays.
- Outcome: a CLI verb and a long-tail MCP tool, both `delete-sys-setting`. They delete one setting by code with every
  value it has, through the platform's `DeleteSysSettingRequest`, the call the System settings section makes.
- Contract: two phases. A call without `confirm` writes nothing and answers `needs-user-confirmation` with the
  setting, its values, the package bindings that ship it, warnings and a `plan-checksum`. Only `confirm: true` with
  that checksum deletes. Without a checksum: `invalid-request`; with one that no longer matches: `plan-changed` with
  the new preview. `deleted` is reported only after a read-back finds neither the setting nor a value row of it.
- Refused, with nothing written: `foreign-package` (a binding in a package this environment cannot edit; no
  override), `bound-in-package` (bindings in editable packages; `keep-package-bindings` after the user's separate
  yes), `code-without-prefix` (unbound and outside the environment prefix), `forbidden`, `not-found`
  (`did-you-mean` for a code that differs only in case).
- Also: `get-sys-setting` on a code that does not exist answers `success: false` with `error-category: NotFound`
  (S5); `update-sys-setting-definition` reports an unknown code with the same category.
- Scope: clio only; the guidance is a clio-knowledge PR. Out of scope: usages of the code (column defaults, process
  formulas, code), which are only warned about; deleting several settings; Creatio Core changes.
- Acceptance (Jira):
  - a setting created through clio can be deleted through clio, and get and list no longer return it;
  - a setting from a package that cannot be edited is not deleted, with a clear reason;
  - it works through MCP and the CLI, and tests cover it;
  - `get-guidance name=sys-settings` describes the operation and the confirmation rule.
- Proof: unit tests; MCP E2E with teardown; stand checks; Jira TC-01..TC-14.
