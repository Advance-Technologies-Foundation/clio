# System setting delete validation

- Unit, manager (`SysSettingsManagerDeletionTests`):
  - the delete posts the Id once to `DeleteSysSettingRequest` and is never retried;
  - the answer is classified from `rowsAffected` and `success`; a server message is kept; a non-JSON body and a login
    page are failures of their own;
  - `ClearSysSettingsCacheRequest` counts only `success: true`;
  - value units by kind, the existence probe, the case-differing code, the binding read and the value
    read with their 10000-row caps.
- Unit, plan (`SysSettingDeletionPreflightTests`, `SysSettingBindingMatcherTests`, `SysSettingPlanChecksumTests`):
  - rights, not-found and a case-differing code;
  - SecureText masked; every warning kind;
  - prefix rule, and skipped for an empty prefix;
  - bound, kept and foreign bindings; a truncated or unreadable binding read; a truncated value read,
    which gives way to the foreign-package and prefix refusals;
  - matches by code, Id, setting Id and value-row Id, and an older Id found through the code;
  - the checksum changes with every input it covers and with nothing else;
  - the kept-bindings warning names plain package names only.
- Unit, flow (`SysSettingDeletionTests`):
  - unknown argument, invalid code, preview, confirm without a checksum, `plan-changed`;
  - each outcome: `deleted`, `metadata-cache-stale` with its remedies, `delete-call-failed`, `delete-unverified`,
    `forbidden`, `delete-failed`;
  - error texts name plain package names only; the units list is capped at 25.
- Unit, MCP and CLI:
  - the tool's attributes, passthrough and the envelope when the environment cannot be resolved;
  - the contract, facts (`confirm` absent or false is a read), classification and the tool-index budget;
  - CLI (`DeleteSysSettingCommandTests`): preview only; a non-interactive run without `--confirm` refuses with no
    request; `--confirm` previews then deletes; `--confirm` with a checksum is one call; a declined prompt exits 0; a
    refused plan exits 1; kept bindings ask twice.
  - `get-sys-setting`: NotFound for an unknown code, an empty success for a setting without a value.
- MCP E2E (`SysSettingDeleteToolE2ETests`, opt-in for writes, codes `UsrMcpE2E…`, a teardown that removes bindings,
  packages and settings even after a failure):
  - the bare-name gate; `not-found`; `foreign-package` for `Maintainer` (preview only);
  - E-D1 delete and read back; E-D2 `plan-changed`; E-D3 `invalid-request`;
  - E-D4 `bound-in-package`, then delete after unbinding; E-D5 `keep-package-bindings`;
  - E-C1 the CLI preview and confirmed run.
  - `SysSettingsToolE2ETests`: E-G1 get on an unknown code; the five creates now clean up.
  - `SysSettingsDeleteLocalOnlyE2ETests` (LocalOnly, `[Explicit]`): E-D8 a locked package (needs cliogate 2.0.0.48)
    and the sweeper of leftover scratch settings.
- Stand: Jira TC-01..TC-13 and plan §6.4, recorded in the PR.
