# update-schema

## Command Type

    Development commands

## Name

update-schema - Update the C# body of a source-code schema or a process user task on a remote Creatio environment

**Aliases:** `schema-update`

## Description

The update-schema command replaces the C# body of an existing source-code schema or process user
task on a remote Creatio environment. For a user task see [Process user tasks](#process-user-tasks).

A source-code schema is saved via SourceCodeSchemaDesignerService. It is resolved by name
(ManagerName=SourceCodeSchemaManager) and the body is patched in-place. No local workspace
files are created or modified.

Pass the new body directly via --body or point to a file via --body-file.
When both are provided, --body-file takes precedence.

Use --dry-run to validate and resolve the schema without saving.

Before the save the body is linted with the C# rules of `lint-page --schema`
(`csharp-netframework-api`, `csharp-schema-prefix`, `csharp-in-process-counter`), the prefix
read from the environment's `SchemaNamePrefix` system setting. Findings never stop the save:
they come back in the response's `warnings` list, one line each
(`line <n>, column <n>: <rule> — <message>`; the schema-name finding is at line 0), and the
field is omitted when there are none. When the prefix cannot be read in 15 seconds, fails, or is
empty, `csharp-schema-prefix` is skipped and one more warning says why.
A dry run returns the same warnings, so the body can be checked without saving it.

## Process user tasks

A name that no source-code schema has is looked up among process user tasks
(ManagerName=ProcessUserTaskSchemaManager, saved via
ProcessUserTaskSchemaDesignerService). When both exist, the source-code schema
is updated. The field "schemaKind" of the response, also with --dry-run, says which
one it is: source-code or user-task. The parameters of the task do not change.

The body of a user task is one half of a partial class: the namespace
Terrasoft.Core.Process.Configuration, a partial class with the name of the task,
and an override of InternalExecute. A body with another shape is refused, also
with --dry-run, and the message shows the expected skeleton. The parameters of
the task are properties of the class:

```csharp
namespace Terrasoft.Core.Process.Configuration
{
    using Terrasoft.Core.Process;

    public partial class UsrCalcDiscount
    {
        protected override bool InternalExecute(ProcessExecutingContext context) {
            Discount = Amount * 0.1m;
            return true;
        }
    }
}
```

Some tasks keep InternalExecute in a source-code schema with the other half of the
class, for example ApprovalUserTask in ApprovalUserTaskPartial. The body of such a
task must not declare the method, and a body that does is refused. When a partial
task has no code with the method and no schema "<task>Partial", the body is saved
with a warning.

The save does not check the C# and does not compile. The task runs the new code
only after a compile, and the field "note" of the response names the call:

```bash
clio compile-package <PACKAGE> --changed-only --wait -e <ENVIRONMENT>
```

- Over MCP the call is compile-creatio with package-name and changed-only.
- On a Creatio core older than 10.2.261 the environment does not see a saved user
  task as a change. Run the full compile there: clio compile-configuration --all,
  or compile-creatio without package-name and changed-only.
- A .NET environment also needs an application restart after the compile
  (clio restart-web-app).

While the code of a user task does not compile, nobody can build the
configuration of this environment. Fix the body with update-schema and compile
again.

The save of a user task is sent once. When its answer is lost, the response says
that the outcome is unknown: read the task with get-schema before you try again.

## Synopsis

```bash
clio update-schema [options]
```

## Options

```bash
--schema-name                      Name of the C# source-code schema or process user
                                   task (required)

--body                             New C# body to save

--body-file                        Absolute path to a file whose contents are used as the
                                   new schema body. Takes precedence over --body

--dry-run                          Validate and resolve the schema without saving

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio update-schema --schema-name UsrMyHelper --body-file ./UsrMyHelper.cs -e dev
# Replace the body of UsrMyHelper with the contents of UsrMyHelper.cs

clio update-schema --schema-name UsrMyHelper --body-file ./UsrMyHelper.cs --dry-run -e dev
# Validate that the schema can be resolved without saving

clio update-schema --schema-name UsrMyHelper --body "namespace Terrasoft {...}" -e dev
# Save an inline body for the schema

clio update-schema --schema-name UsrCalcDiscount --body-file ./UsrCalcDiscount.cs -e dev
# Replace the code of the process user task UsrCalcDiscount; compile its package after it
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#update-schema)
