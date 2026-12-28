# set-business-process-enabled

## Command Type

    Development commands

## Name

set-business-process-enabled - Enable or disable a business process, with all its versions

## Description

The command switches a business process on or off with the operation of the Process Library, then reads the
state back from the environment. The switch belongs to the whole version family: name any version, and every
version is switched.

| | `--enabled false` | `--enabled true` |
|---|---|---|
| Starts by hand, by a signal or by a timer | None, for any user | Can start again |
| Calls as a sub-process | An enabled process that calls it still runs it | Run it |
| Start timers | Removed from the schedule | Those of the active version are scheduled again |
| Running instances | Not cancelled: they continue | Not affected |

An enabled process can run unattended: signals start it, and a timer whose start is in the past may fire at once.

When the process is already in the requested state, nothing is sent and the command succeeds.

The user of the environment needs the **Can manage process design** permission. No clio package and no
compilation are needed. A dynamic case is not a business process and is not switched by this command.

## Synopsis

```bash
clio set-business-process-enabled [options]
```

## Options

```bash
--process-name                     Process code (schema name) of any version, not the caption.
                                   Give this or --process-uid

--process-uid                      Schema UId of any version. Give this or --process-name

--enabled                          Required. true enables the process, false disables it

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio set-business-process-enabled --process-name UsrOrderApproval --enabled false -e dev
# Disable the process

clio set-business-process-enabled --process-name UsrOrderApproval --enabled true -e dev
# Enable it again
```

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The environment reports the requested state, also when it had it before |
| 1 | The arguments are not valid, the process library could not be read, the process was not found, the platform refused, or the requested state was not confirmed |

A failed or lost answer does not prove that nothing changed, so the state is read back in that case too, and the
message names it or says that it is unknown. After a lost answer the request may still complete, so check the
state again before a retry. A read of the state takes at most 10 seconds and the request
at most 30, so the command answers within 50 seconds.

When the message after an enable says that the start timers may not have been updated, the same call again changes
nothing: disable the process and then enable it. A disable that already shows as disabled needs no repeat, because
a timer that is still in the schedule does not start a disabled process.

## MCP

The MCP `set-business-process-enabled` tool takes `environment-name`, `process-name` or `process-uid`, and
`enabled`. It is marked destructive, and an agent must ask the user before either direction.
`describe-business-process` shows the state in `versions[].enabled`, and the state of a start timer in its
`scheduled` block.

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#set-business-process-enabled)
