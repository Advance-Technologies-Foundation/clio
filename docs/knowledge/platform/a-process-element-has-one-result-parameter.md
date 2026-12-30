---
description: resulting (IsResult) marks THE ONE result of a process element; with two, "contains more than one resulting parameter" refuses a process that has a condition after the user task
applies-to:
  - clio/Command/CreateUserTaskCommand.cs
  - clio/Command/ModifyUserTaskParametersCommand.cs
  - clio/Command/McpServer/Tools/UserTaskTool.cs
ticket: ENG-91847
date: 2026-12-26
---

**What is true** - `resulting` of a user task parameter is the platform's `IsResult`. It does not mean "this is an
output": it names the one parameter whose value decides a branch by result. `ProcessSchemaParameterCollection.GetResultParameter()`
and the designer's `getResultParameter()` throw when they find two. clio therefore leaves the flag off unless the caller
asks for it, and warns when a task has more than one.

**Why it is this way** - clio used to set the flag on every parameter. Of the 162 user tasks that ship with Creatio, 129
have no such parameter, 33 have one and none has two.

**What breaks if you ignore it** - a task with two flagged outputs saves, compiles and runs in a straight process. A process
with a condition after it is refused with `Item "..." contains more than one resulting parameter` (measured with
`create-business-process`; the text is the platform's, the caller is `ActivityResultResolver.AvailableResults` of
CrtProcessBuilder, which also checks every flow that an edit touches). The core itself reads the result for a branch by
selected results and in a dynamic case. An output needs no flag for a mapping or a condition.

Tasks made by an older clio carry the flag on every parameter that is not a list. `modify-user-task-parameters` cannot
clear it, and the core does not copy a changed flag to an existing element (`ProcessSchemaActivity.SynchronizeParameter`):
remove and add the parameter in one call, then map it again in the processes, because it gets a new identifier.

Two places do read it: `describe-business-process` lists an unset output only when it is flagged or stored as `Out`, and a
`[[element:...]]` macro in an e-mail body accepts only such an output.
