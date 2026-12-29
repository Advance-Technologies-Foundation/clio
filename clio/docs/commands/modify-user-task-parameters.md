# modify-user-task-parameters

## Command Type

    Development commands

## Name

modify-user-task-parameters - add or remove parameters on an existing user task

## Description

modify-user-task-parameters adds parameters to an existing process user task,
removes them, or sets their direction. It saves the task and then builds the
package that owns it once.

The code of the task and everything that the call does not name are kept,
including the directions of the other parameters. To change the code use
get-schema and update-schema.

No workspace is needed, except to set a direction, see "Parameter directions".
When the command does run in a workspace directory, the task must belong to a
package of that workspace.

## Build and exit code

The command builds the package once, after everything is saved, and waits up to
10 minutes for the result. The exit code is 0 only when the build succeeded.

When the code does not compile, the command prints the compiler errors with
file, line and column and exits with code 1. The task stays saved. Until its
code compiles or the task is deleted, nobody can build the configuration of this
environment. Do not run the command again: the change is saved.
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

Add parameters with --add-parameter. Separate multiple definitions with |. Add
items to a parameter of type Serializable list of composite values with
--add-parameter-item.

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

A new parameter is Variable by default, which maps both ways. Setting a direction
with --set-direction, or adding a parameter with direction In or Out, needs both:

- the command runs in a workspace directory that has the package and is linked
  to the environment
- file system development mode (FSM) is on in the environment

Without them:

- a call that also adds or removes something is saved without the directions, a
  warning names the parameters, and the exit code stays 0
- a call that only sets directions stops with exit code 1, and no direction is
  changed

A workspace is linked when the environment writes its schema files there: clio
checks that the save updated the metadata.json of the task.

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
clio modify-user-task-parameters <USER_TASK_NAME>
[--add-parameter <definition>[|<definition>...]]
[--add-parameter-item <definition>[|<definition>...]]
[--remove-parameter <name>[|<name>...]]
[--set-direction <name>=<direction>[|<name>=<direction>...]]
[--culture <CULTURE>]
-e <ENVIRONMENT_NAME>
```

## Options

```bash
UserTaskName (pos. 0)      Existing user task schema name

--add-parameter            Parameter definition in
code=<name>;title=<caption>;type=<type>
format with optional lookup, direction, and
boolean flags: lookup, direction, required,
resulting, serializable, copyValue, lazyLoad,
containsPerformerId. Use lookup only when
type=Lookup. Separate multiple parameter
definitions with |

--add-parameter-item       Composite list item definition in
parent=<listParameterName>;code=<name>;
title=<caption>;type=<type> format with
optional lookup and boolean flags: lookup,
required, resulting, serializable, copyValue,
lazyLoad, containsPerformerId.
The parent parameter must be type=Serializable
list of composite values. Use Unique identifier
for designer-aligned Guid items. Separate
multiple item definitions with |

--remove-parameter         Existing parameter name to remove. Separate
multiple names with |

--set-direction            Update direction on an existing parameter using
<name>=<In|Out|Variable|0|1|2> format.
Separate multiple values with |

--culture                  Culture for added parameter titles.
Default: en-US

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
clio modify-user-task-parameters UsrSendInvoice
--add-parameter "code=IsError;title=Is error;type=Boolean"
-e docker_fix2
add one parameter to an existing user task

clio modify-user-task-parameters UsrSendInvoice
--add-parameter "code=AccountRef;title=Account reference;type=Lookup;lookup=Account"
-e docker_fix2
add a lookup parameter by resolving the Account entity schema in Creatio

clio modify-user-task-parameters UsrSendInvoice
--add-parameter-item "parent=MyList;code=Bool1;title=Bool1;type=Boolean|parent=MyList;code=Text1;title=Text1;type=Text"
-e docker_fix2
add child items to an existing composite serializable list parameter

clio modify-user-task-parameters UsrSendInvoice
--set-direction "IsError=Out|ResultMessage=Variable"
-e docker_fix2
run it in a linked workspace with FSM on: set the direction of existing
parameters and build the owning package

clio modify-user-task-parameters UsrSendInvoice
--add-parameter "code=IsError;title=Is error;type=Boolean|code=ResultMessage;title=Result message;type=Text"
--remove-parameter "ObsoleteFlag|LegacyResult"
-e docker_fix2
add two parameters, remove two parameters, and build the owning package
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#modify-user-task-parameters)
