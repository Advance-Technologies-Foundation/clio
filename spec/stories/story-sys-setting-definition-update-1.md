# Change a system setting's properties

Status: in-progress
Jira: ENG-108502

Implement the CLI verb and long-tail MCP tool described in `spec/adr/adr-sys-setting-definition-update.md`. One clio
PR covers plan steps P1-P18:
- P1-P4: the manager's reads, the full-body write and the binding scan.
- P5-P7: the records, `TryUpdateSysSettingDefinition`, and the `get-sys-setting` fields.
- P8-P12a: the tool, its contract, prompt, facts and classification, the long-tail pin, and the tool-index budget.
- P13-P14: the CLI verb with hidden options for the refused keys, and its docs.
- P15-P16: unit tests, and MCP E2E with a teardown.
- P17-P18: re-pin the knowledge fixture, and review the MCP surface.

The guidance (K0, K1) is a clio-knowledge PR.

Acceptance (Jira AC, by Jira test case):
- Each property is changed and read back, and the value stays the same:
  - TC-01: a Text setting;
  - TC-02: the flags of an Integer setting;
  - TC-03: a Lookup keeps its target and value;
  - TC-12: `get-sys-setting` returns the definition, and the value is still masked.
- MCP and CLI, TC-04: one JSON document; exit 0 for `updated` and `no-change`; exit 1 for `invalid-name` on
  `--name ""`.
- Refusals and no-write cases:
  - TC-05: code, type and value are refused with a cause and a recovery action, and nothing is written;
  - TC-06: the caching rule for the seven types;
  - TC-07 and TC-08: `dry-run`, `nothing-to-change`, `not-found` and `unknown-argument` write nothing.
- Facts:
  - TC-09: personal-flag precedence, with the value-row count;
  - TC-10: package bindings, a stale binding, and a duplicate name.
- TC-11, the guidance, is verified in the K1 PR after the clio release. This story only re-pins the fixture.
- Done when:
  - CI is green;
  - the opt-in E2E has run on the sandbox;
  - plan §6.3 is recorded on both stands;
  - the PR states the MCP, docs and ClioRing reviews.
