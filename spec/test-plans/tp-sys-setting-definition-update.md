# System setting definition update validation

- Unit, manager:
  - the full body goes to `UpdateSysSettingRequest`, without `referenceSchemaUId` for a non-Lookup;
  - `rowsAffected` is passed through, and `success: true` with 0 rows is not success;
  - session-rejected and HTML bodies;
  - the definition read: null for an unknown code, otherwise complete, with `ModifiedOn`;
  - duplicate names ignore case and exclude the setting itself;
  - bindings match by Id or Code; unreadable data is marked unverified.
- Unit, command:
  - the local refusals come before any request: `nothing-to-change`, `invalid-name`, `invalid-request`,
    `unknown-argument`, `value-not-accepted`;
  - `not-found` comes before any write;
  - fixed-property refusals: an equal value is ignored (`Decimal` on `Float`); a `new-code` that differs only in case
    is refused;
  - the caching rule for all seven types;
  - each property is merged alone, and the stored code, type, reference schema and portal flag are resent;
  - `""` clears the description;
  - no path posts to `PostSysSettingsValues`;
  - `preview`; 0 rows give `not-found` or `failed`; `read-back-mismatch`;
  - value rows are compared as sets by Id;
  - every warning kind;
  - a failed binding scan still succeeds;
  - transport failures are classified, with a correlation id.
- Unit, MCP and CLI:
  - the error envelope when the environment cannot be resolved;
  - annotations: destructive, idempotent, not read-only; the facts narrow `dry-run=true` to read;
  - the contract: inputs, envelope, `resident: false`, an example;
  - `get-sys-setting`: the definition fields; SecureText stays masked; null fields for an unknown code;
  - `update-sys-setting` is still suggested first for a `set-` request;
  - the long-tail pin, facts and classification coverage, the tool-index budget, the prompt;
  - CLI: kebab-case nullable booleans; `--name ""` is refused as `invalid-name`; exit codes; a hidden
    `--value-type-name` behaves as on MCP; one JSON document.
- MCP E2E (`SysSettingDefinitionToolE2ETests`): on the sandbox, destructive tests opt in, and codes `UsrMcpE2EDef…`
  are unique. The teardown deletes every setting created, even after a failure.
  - E1: rename a Text setting and set its description.
  - E2: an Integer setting, caching off, then personal on.
  - E3: rename a Lookup.
  - E4: caching on a Date is refused; a repeated `true` is `no-change`.
  - E5: the type, code and value are refused.
  - E6: `no-change`. E7: dry-run. E8: an unknown code. E9: an unknown key.
  - E10: the CLI gives the same results.
  - E11: discovery, and `confirmation-required`.
- Stand (plan §6.3), on .NET Framework + MSSQL and .NET 8 + PostgreSQL, recorded in the PR, with cleanup proved:
  - SV1: a rename keeps `ModifiedOn`; record the Name column length. SV2: clear the description.
  - SV3: caching with a role row. SV4: personal-flag precedence.
  - SV5: the Lookup display value is kept. SV6: the Date refusal. SV7: the rights are unchanged after refusals.
  - SV8: a non-primary culture. SV9: re-bind, and a duplicate name. SV10: the classic card.
  - SV11: the activity log (optional). SV12: a user without rights.
  - SV13: an open session after caching is turned off. SV14: the code's case.
  - Run SV3 and SV4 again on Redis.
- Traceability (Jira test case: coverage):
  - TC-01: E1, SV1, SV10. TC-02: E2, SV3. TC-03: E3, SV5.
  - TC-04: E6, E10, the CLI unit tests. TC-05: E5, SV7.
  - TC-06: E4, the unit test for `false`. TC-07: E7.
  - TC-08: E8, E9, the unit test for `nothing-to-change`.
  - TC-09: SV4, the personal-precedence unit test.
  - TC-10: SV9, the binding and duplicate-name unit tests.
  - TC-11: `SysSettingsGuidanceTests` in the clio-knowledge PR.
  - TC-12: the `get-sys-setting` unit tests, E1.
- Regression: the full Unit suite, because `Program.cs` and `BindingsModule.cs` change. clio-ring calls no
  sys-setting tool today.
