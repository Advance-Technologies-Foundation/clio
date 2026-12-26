---
description: resulting (IsResult) marks THE ONE result of a process element; with two, "contains more than one resulting parameter" refuses every process that branches after the user task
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

**Why it is this way** - clio used to set the flag on every parameter. Among the 162 user tasks that ship with Creatio 129
have no such parameter, 33 have one and none has two.

**What breaks if you ignore it** - a task with two flagged outputs saves, compiles and runs in a straight process. A process
with a condition or a gateway after it is refused with `Item "..." contains more than one resulting parameter`, and an
existing element takes the flag over when the task gets the second one. An output needs no flag for a mapping or a condition.
Two places do read it: `describe-business-process` lists an unset output only when it is flagged or stored as `Out`, and a
`[[element:...]]` macro in an e-mail body accepts only such an output.
