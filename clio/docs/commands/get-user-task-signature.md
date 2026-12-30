# get-user-task-signature

## Command Type

    Development commands

## Name

get-user-task-signature - Read the parameters of a process user task

## Description

The command reads one user task of a Creatio environment, also a custom one that has no documentation, and prints
what a process needs to know before it uses the task: the names, types and directions of the parameters, the package
the task is in, and whether its class is loaded.

To find a task by a word in its name or caption, use the MCP tool `list-user-tasks` with `search`. It reads a caption
only in the language of the connection and in the default one.

The environment needs the CrtProcessBuilder package **1.6.6.304** or newer
([install-process-builder](install-process-builder.md)), and the user needs the **Can manage process design**
permission. The command only reads: it changes and compiles nothing.

## Synopsis

```bash
clio get-user-task-signature [options]
```

## Options

```bash
--user-task-name                   Required. User task code (schema name) or schema UId, not the caption

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio get-user-task-signature --user-task-name UsrRegisterInvoice -e dev
# Read the parameters of a custom user task
```

## Output

One line of JSON. A member that has nothing to say is left out.

| Member | Meaning |
|---|---|
| `name`, `uid`, `caption`, `description` | The identity of the task |
| `packageName` | The package the task is in: the one to compile |
| `onPalette` | Whether the task has an element of its own in the process designer |
| `deprecated` | Whether the platform has retired the task |
| `useInstead` | The element type to build instead of a `userTask` element |
| `cannotBuildReason` | Why the task cannot be built with clio, and what to use. Left out for every other task |
| `classLoaded` | Whether the class of the task is loaded in the running application. `true` does not say that the class is up to date. With `false` a process that uses the task fails when the flow reaches it, see [below](#when-classloaded-is-false). Left out when this cannot be told |
| `guidance` | The clio guide to read before the task is used (`get-guidance`) |
| `parameters` | The parameters in the order of the task |

Each parameter:

| Member | Meaning |
|---|---|
| `name` | The parameter code, used in a mapping |
| `type` | The data value type, for example `Text` or `Lookup` |
| `direction` | `In`, `Out`, `Variable` or `Internal`. `Variable` means that the direction is not declared |
| `isRequired` | The task marks the parameter as required. The platform does not check it when the process runs |
| `isResult` | The stored result flag |
| `caption`, `description` | The texts that the author of the task wrote |
| `referenceSchema` | The object of a lookup parameter |
| `itemProperties` | The items of a list parameter, with the same members |

A stored value is never printed, because a parameter can hold a credential.

### When `classLoaded` is false

- The package was never compiled after the task was created: compile it with
  `clio compile-package <package> --changed-only --wait`. The compile reloads the application for every user. A
  Creatio core older than 10.2.261 needs a full compile instead.
- The package was compiled already: do not compile it again. A .NET application loads the class only after a restart.
  A .NET Framework site reloads by itself, usually within a few minutes.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The task was read |
| 1 | No task was named, the task was not found, the package is missing or too old, or the environment refused |

## MCP

The MCP `get-user-task-signature` tool takes `environment-name` and `user-task-name` and is read-only. Its answer has
the same members.

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#get-user-task-signature)
