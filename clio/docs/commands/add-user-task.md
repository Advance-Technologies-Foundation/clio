# add-user-task

## Command Type

    Development commands

## Name

add-user-task - create a process user task with its C# code in a package

## Description

add-user-task creates a new process user task (ProcessUserTask schema) in a
package, stores its C# code and parameters, and then builds the package once in
the target environment.

No workspace is needed. The package must exist in the environment. A workspace
matters only for the parameter directions In and Out, see "Parameter directions".

## Code of the task

Pass the C# code with --body, or with --body-file for a larger body. The body is
one half of a partial class, not a list of statements. It must have:

- the namespace Terrasoft.Core.Process.Configuration
- a partial class with the final name of the task, SchemaNamePrefix included
- an override of InternalExecute

The parameters of the task are properties of this class. A body with another
shape is refused before anything is created, and the message shows the expected
skeleton. The body is also checked with the same C# rules as in update-schema.
Their findings are warnings and do not stop the command.

A code that a C# source-code schema already has is refused: get-schema and
update-schema would read and change that schema instead of the user task.

A task with the Money parameters Amount and Discount:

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

Without a body the task is created, but it does nothing when it runs. Add the code
later with update-schema.

If the command says that the code is not confirmed, the task exists. Do not create
it again: read it with get-schema and store the code with update-schema.

## Build and exit code

The command builds the package once, after everything is saved, and waits up to
10 minutes for the result. The exit code is 0 only when the build succeeded.

When the code does not compile, the command prints the compiler errors with
file, line and column and exits with code 1. The task stays saved. Until its
code compiles or the task is deleted, nobody can build the configuration of this
environment. Do not run the command again: the task exists.
Fix the code and compile again:

```bash
clio update-schema --schema-name <TASK> --body-file <FILE> -e <ENVIRONMENT>
clio compile-package <PACKAGE> --changed-only --wait -e <ENVIRONMENT>
```

When the environment does not report a result in time, the exit code is also 1
and the message says that the result is unknown. Check it with
clio last-compilation-log.

On a Creatio core older than 10.2.261 the environment does not see a saved user
task as a change, so the package build compiles nothing. Run the full compile
there: clio compile-configuration --all.

A .NET environment runs the new code only after an application restart
(clio restart-web-app). The command does not restart it. A .NET Framework
environment reloads itself after the build. If you compile the package with
clio compile-package instead, add --changed-only: without it the reload can come
15 minutes or more after the build. Until then a new task fails with "Could not load type" and a changed one
runs its previous code.

## MCP tools

The MCP tools create-user-task and modify-user-task-parameters do not compile
anything. Their answer names the next call, which is compile-creatio with
package-name and changed-only (without both on a core older than 10.2.261).

## Parameters

Add parameters with --parameter. Separate multiple definitions with |. Add items
to a parameter of type Serializable list of composite values with
--parameter-item.

Supported parameter types are Boolean, Date, DateTime, File, Float, Guid
(or Unique identifier), Integer, Lookup, Money, Serializable list of composite
values, Text, Unlimited text (or MaxSizeText), and Time.

File is accepted only for an item of a Serializable list of composite values,
also when the task needs one file. A File parameter outside a list is refused,
because it breaks the build of the configuration.

A parameter code becomes a property of the generated class: Latin letters, digits
and underscores, not a digit first, not a reserved word of C#, and not the name of
the task. Any other code is refused, because it breaks the build of the
configuration.

Use Unlimited text for a string of unlimited length, such as an ErrorMessage
output. Text and String are the plain text type.

resulting marks the one result of the element. The default is false, and an output
does not need it: every parameter can be mapped and used in a condition. Creatio
accepts one resulting parameter: with two, a process that has a condition after the
task is refused, and the command warns about it. To clear the mark, remove and add
the parameter in one call, then map it again in the processes that use the task.

An [[element:...]] macro in an e-mail body accepts only an output that has this mark
or is stored with the direction Out. For any other output, map it to a process
parameter and use [[param:...]].

## Parameter directions

The default direction is Variable, which maps both ways. In and Out are stored
only when both conditions are true:

- the command runs in a workspace directory that has the package and is linked
  to the environment
- file system development mode (FSM) is on in the environment

Otherwise the task is created with Variable and a warning names the parameters.
This alone does not change the exit code: it stays 0.

clio writes the direction to the metadata.json of the task in the workspace and
then loads this package, and no other, from the files into the database. The load
overwrites changes of this package that exist only in the database. When the file
is written but the environment does not load the package, the command stops with
exit code 1 before the build. The task is saved, so do not repeat the call: enable
FSM (clio turn-fsm on), set the same directions again from this workspace with
`clio modify-user-task-parameters` --set-direction, and compile the package.

The direction of a list item is never stored. Items are always Variable, and a
warning says so.

## Synopsis

```bash
clio add-user-task <CODE> --package <PACKAGE_NAME> --title <TITLE>
[--body <CODE_TEXT> | --body-file <PATH>]
[--description <DESCRIPTION>] [--culture <CULTURE>]
[--title-localization <culture=value>[;<culture=value>...]]
[--description-localization <culture=value>[;<culture=value>...]]
[--parameter <definition>[|<definition>...]]
[--parameter-item <definition>[|<definition>...]]
-e <ENVIRONMENT_NAME>
```

## Options

```bash
Code (pos. 0)               User task code (schema/class name). clio reads
the environment's SchemaNamePrefix and applies it: it is prepended when missing,
and its casing is canonicalized when already present, so the created schema may
be named differently from this argument. A SchemaNamePrefix that cannot itself
begin a schema code - one starting with a digit or underscore, carrying any
other character, or long enough to fill the 250-character schema-name column -
is refused: no code can satisfy both Creatio and C#, so correct the
environment's system setting

--package                   Name of the package that will own the task

--body                      C# code of the task, see "Code of the task"

--body-file                 Absolute path to a file with the C# code. Takes
precedence over --body

--title                -t  Default localized title

--description          -d  Default localized description

--culture                  Culture for --title, --description, and parameter
titles. Default: en-US

--title-localization       Additional title localization in
<culture>=<value> format

--description-localization Additional description localization in
<culture>=<value> format

--parameter                Parameter definition in
code=<name>;title=<caption>;type=<type>
format with optional lookup, direction, and
boolean flags: lookup, direction, required,
resulting, serializable, copyValue, lazyLoad,
containsPerformerId. Use lookup only when
type=Lookup. Separate multiple parameter
definitions with |

--parameter-item           Composite list item definition in
parent=<listParameterName>;code=<name>;
title=<caption>;type=<type> format with
optional lookup and boolean flags: lookup,
required, resulting, serializable, copyValue,
lazyLoad, containsPerformerId.
The parent parameter must be type=Serializable
list of composite values. Use Unique identifier
for designer-aligned Guid items. Separate
multiple item definitions with |

--Environment         -e   Environment name

--uri                 -u   Application uri

--Password            -p   User password

--Login               -l   User login

--timeout                  Timeout of each request in milliseconds. The
build has its own limit of 10 minutes, and the
package load that stores a direction has none
```

## Example

```bash
clio add-user-task UsrCalcDiscount --package MyPackage --title "Calculate discount"
--parameter
"code=Amount;title=Amount;type=Money|code=Discount;title=Discount;type=Money"
--body-file C:\Work\UsrCalcDiscount.cs -e docker_fix2
create a user task with its code and two parameters, and build MyPackage

clio add-user-task UsrSendInvoice --package MyPackage --title "Send invoice"
--description "Creates and sends invoice" -e docker_fix2
create a user task without code and parameters in package MyPackage

clio add-user-task UsrSendInvoice --package MyPackage --title "Send invoice"
--parameter
"code=IsError;title=Is error;type=Boolean|code=ResultMessage;title=Result message;type=Text;required=true;serializable=false"
-e docker_fix2
create a user task with two parameters and build MyPackage

clio add-user-task UsrSendInvoice --package MyPackage --title "Send invoice"
--parameter "code=AccountRef;title=Account reference;type=Lookup;lookup=Account"
-e docker_fix2
create a user task with a lookup parameter resolved through Creatio

clio add-user-task UsrSendInvoice --package MyPackage --title "Send invoice"
--parameter "code=MyList;title=My list;type=Serializable list of composite values"
--parameter-item "parent=MyList;code=Name;title=Name;type=Text|parent=MyList;code=Attachment;title=Attachment;type=File"
-e docker_fix2
create a user task with a composite serializable list parameter and
two child items

clio add-user-task UsrSendInvoice --package MyPackage --title "Send invoice"
--parameter "code=IsError;title=Is error;type=Boolean;direction=Out"
-e docker_fix2
run it in a linked workspace with FSM on: create a user task, store the
direction Out, and build MyPackage
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#add-user-task)
