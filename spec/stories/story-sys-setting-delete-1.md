# Delete a system setting

Status: review
Jira: ENG-108501

Implement the CLI verb and long-tail MCP tool described in `spec/adr/adr-sys-setting-delete.md`, and the S5 change
of `get-sys-setting`. One clio PR:
- manager: `DeleteSysSettingById`, `ClearSysSettingsCache`, the definition, value-row and binding reads, routes 147
  and 148;
- `SysSettingDeletionPreflight` (plan and checksum), `SysSettingBindingMatcher`, `SysSettingDeletion` (statuses and
  outcome by read-back);
- the tool, its contract, prompt, facts and classification, the tool-index budget;
- the CLI verb with `--preview`, `--confirm`, `--plan-checksum`, `--keep-package-bindings` and an interactive
  confirmation, and its docs;
- unit tests, MCP E2E with a teardown, and the LocalOnly fixture for a locked package and the sweeper.

The guidance is a clio-knowledge PR: a new details article `sys-settings-delete` owns the delete, and `sys-settings`
and `sys-settings-shipping` point to it.

Acceptance (Jira AC, by Jira test case):
- Delete and read back: TC-01 (Text with a value), TC-04 (user and role values), TC-11 (cached and non-cached types,
  SecureText masked), TC-12 (a name in another profile culture).
- Confirmation: TC-02 (`invalid-request`, `plan-changed`), TC-03 (the setting re-created after the preview).
- Packages: TC-05 (`bound-in-package`, then delete after unbinding), TC-06 (`keep-package-bindings`), TC-07
  (`foreign-package`, no override).
- Refusals: TC-08 (`code-without-prefix`), TC-09 (`not-found`, `did-you-mean`, invalid code), TC-13 (`forbidden`).
- CLI: TC-10.
- TC-14, the guidance, is verified in the clio-knowledge PR after the clio release.
- Done when:
  - CI is green;
  - the opt-in E2E has run on the sandbox;
  - the stand checks are recorded in the PR;
  - the PR states the MCP, docs and ClioRing reviews.
