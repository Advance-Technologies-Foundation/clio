# SPEC: Enable and disable a business process

**Created**: 2026-12-25
**Issue**: https://github.com/Advance-Technologies-Foundation/clio/issues/2062 · **Jira**: ENG-111613
**Size estimate**: S (1 story)
**Recommended next**: /bmad-spec is sufficient

## Why

clio can read whether a business process is enabled (`describe-business-process`, `versions[].enabled`) but cannot
change it. People who review or maintain an environment have to open the Process Library to switch a process on or off.

## Capabilities

| ID | Intent (WHAT) | Success Signal (HOW WE KNOW) |
|----|--------------|------------------------------|
| CAP-01 | Disable a business process by its code or schema UId, from the CLI and MCP | `versions[].enabled` of `describe-business-process` is `false` for the whole family |
| CAP-02 | Enable it again | The same field is `true`, and a timer start is scheduled again |
| CAP-03 | Report the state the environment has after the write | A state that differs from the requested one, or cannot be read, ends with exit code 1 |
| CAP-04 | Change nothing when the process is already in the requested state | Exit code 0, no write request is sent, and the output says so |

## Constraints

- **C1**: Use the operation the Process Library uses: `ProcessEngineService.svc/EnableProcess` and `DisableProcess`
  with `sysSchemaId`. Never write `SysProcessDisabled`: the platform operation also updates the process manager cache
  and the start timer jobs, which a database write leaves unchanged.
- **C2**: `sysSchemaId` is `SysSchema.Id`, not the schema UId that the rest of the process tools use. It is read from
  `VwProcessLib.SysSchemaId`.
- **C3**: The switch belongs to the version family. The platform stores it on the family root, so naming any version
  switches every version. The output and the tool description say so.
- **C4**: No `[RequiresPackage]`: the endpoint and `VwProcessLib` are part of the product.
- **C5**: The service answers HTTP 200 with `success: false` and `errorInfo` when it refuses (for example, a user
  without `CanManageProcessDesign`). The message is relayed, the stack trace is not.
- **C6**: Both directions are ask-first in MCP. Disabling stops manual, signal and timer starts for every user. Enabling lets signals start
  the process and puts its timers back on schedule, so it can run unattended.

## Decision: a separate command, not an operation of `modify-business-process`

The issue allows both. A separate `set-business-process-enabled` command and tool is chosen because:

- `modify-business-process` runs inside CrtProcessBuilder. An operation there needs a package change, a new archive and
  a version floor, and would not work on an environment without the package. The platform endpoint needs none of it.
- `modify-business-process` has no CLI verb, and the issue asks for the CLI too.
- Enabling is not a schema edit. It saves no schema and creates no version, so the write rules of that tool do not apply.

`set-…-enabled` avoids "activate", which in clio means "make a version the actual one"
(`spec/adr/adr-process-versioning.md`).

## What the platform does

| Subject | Disable | Enable |
|---|---|---|
| Manual starts | Refused for every version | Allowed for the actual version |
| Calls as a sub-process | Still run when the calling process is enabled | Run |
| Signal starts | Skipped | Start the process again |
| Start timers | The jobs of the family are removed | The jobs of the actual version are registered |
| Running instances | Not touched: they continue | Not touched |

The Process Library counts the running instances before it disables a process and offers to cancel them. That is a
separate request, so clio does not do it.

Proven on 2026-12-25 on a .NET stand (10.3.1447, PostgreSQL) from the CLI and MCP: every row, including a running
instance that was completed while its process was disabled. The sub-process row was measured on 2026-12-26 on the same
build. The .NET Framework route is covered by unit tests only.

## Non-goals

- Will NOT cancel running instances.
- Will NOT enable or disable a dynamic case (`modify-dynamic-case` has `enabled`).
- Will NOT switch several processes in one call, or accept a caption (captions are not unique).

## Success Signal

`clio set-business-process-enabled --process-name <code> --enabled false -e <env>` exits 0, `describe-business-process`
reports `enabled: false`, and the same command with `--enabled true` restores the state.

## Companion Notes

- The already-in-state check is not only an optimisation: `EnableProcess` registers the timer jobs again even for an
  enabled process, and a timer whose start is in the past may then run at once.
- A failed or unreadable answer to the write does not prove that nothing changed, so the state is read back in that
  case too.
