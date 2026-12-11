# Change a system setting's properties

Jira: ENG-108502. Source: the owner-reviewed plan
[sys-settings-gaps-definition.md](https://creatio.ghe.com/engineering/bpms-tools-research/blob/research/sys-settings-gaps/sys-settings-gaps/sys-settings-gaps-definition.md)
§0, §1, §2, §7.

- Problem: `update-sys-setting` changes only the All employees value. Name, description, caching and the personal
  flag are fixed at creation. The name also matters to `create-data-binding-db`, which adopts a row by `Name` first.
- Outcome: a CLI verb and a long-tail MCP tool, both `update-sys-setting-definition`. They change `name`,
  `description`, `is-cacheable` and `is-personal` of an existing setting, found by `code`. They never change its
  value. `get-sys-setting` also returns the definition, so each property can be read back.
- Contract: no property given gives `nothing-to-change`. All given properties equal to the stored ones give
  `no-change`. `dry-run` gives `preview`. Anything else gives `updated`. The result carries `before`, `after`,
  `changed`, `value-unchanged`, facts about value rows, duplicate names and package bindings, and `warnings`.
  Failures use the sys-setting envelope. The CLI prints the same JSON.
- Refused, with nothing written: a different code, value type, Lookup target or portal flag; any value; and caching
  on for Binary, LongText, MaxSizeText, SecureText, Date, Time or DateTime. The caching rule follows the settings
  card. The card allows the other three changes, but:
  - a code change leaves the rights and the references on the old code;
  - the Lookup target and the portal flag are outside the ticket.
- Scope: clio only; the guidance is a clio-knowledge PR. Out of scope: multi-culture names, `description` in
  `list-sys-settings`, rights, folder, follow-ups F1-F3, and Creatio Core changes.
- Acceptance (Jira):
  - each property is changed and read back, and the value stays the same;
  - it works through MCP and the CLI, and tests cover it;
  - `get-guidance name=sys-settings` describes the operation and how to re-create the binding.
- Proof: unit tests; MCP E2E with teardown; stand checks on .NET Framework + MSSQL and .NET 8 + PostgreSQL; Jira
  TC-01..TC-12.
