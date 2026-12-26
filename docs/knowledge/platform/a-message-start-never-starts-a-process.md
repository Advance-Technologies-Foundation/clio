---
description: a message start (ProcessSchemaStartMessageEvent, build token messageStart) is a second entry point of a RUNNING instance, not a trigger - nothing outside the run can send it a message, a process with only message starts cannot be launched, and a sub-process call of one hangs the caller
applies-to:
  - clio/Command/RunProcessCommand.cs
  - clio/Command/ProcessModel/Schema.cs
  - clio/Command/McpServer/Prompts/ProcessDesigner/CreateBusinessProcessPrompt.cs
  - clio/Command/McpServer/Prompts/ProcessDesigner/ModifyBusinessProcessPrompt.cs
  - clio/Command/McpServer/Prompts/ProcessDesigner/DescribeProcessPrompt.cs
  - clio.tests/Command/McpServer/RunProcessToolTests.cs
ticket: ENG-92720
date: 2026-12-25
---

**What is true** - measured on a .NET Framework stand (core 10.3.0.0, interpreted processes, CrtProcessBuilder 1.6.6.295),
with the message starts drawn in the designer; what was only read in the core source is marked:

- a `messageThrow` continues every message start and every message wait of its name in the SAME instance, inside or
  outside an event sub-process. Names compare case-sensitively, and an e-mail, a chat, a webhook or another process cannot
  send that message (both source);
- a process whose only start is a message start is refused by a run by hand and by `run-process`
  (`ProcessCannotBeManuallyStartedException`, status `not-started`). Called as a sub-process it creates an instance that
  never moves, and the caller stays Running with it. Two exceptions, read in the source and not measured, because the
  launch check counts ANY element without an incoming flow: beside an event sub-process the run is accepted, does nothing
  and stays Running, and beside an ordinary element without an incoming flow the run starts from that element;
- a throw followed directly by an end loses the message branch: the end terminates the whole run, which still shows
  Completed;
- a parallel gateway directly after a message start never fires and the run stays Running, unless the start has
  `useBackgroundMode: true`;
- a process that runs COMPILED never enters a message start outside an event sub-process: the generator writes no
  `case` for it (source).

**Why it is this way** - the element is the entrance of an event sub-process. All 19 message starts in the shipped
business processes sit inside one; the top-level form is the same runtime element without the frame.

**What breaks if you ignore it** - the name reads as "start the process when a message arrives", so an agent builds it for
an incoming e-mail or for another process, everything saves without an error, and the process never starts. "Cause the
trigger instead" is wrong advice for the same reason, which is why the `run-process` refusal names the message start
separately. The CrtProcessBuilder notices report these shapes on create and modify; clio relays them and adds no rule
of its own, so do not copy one into `ProcessGraphValidator`: it does not see a modify call, and the two texts would drift.
