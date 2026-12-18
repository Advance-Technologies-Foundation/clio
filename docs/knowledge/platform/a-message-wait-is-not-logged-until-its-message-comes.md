---
description: a branch that reaches an intermediate catch message event only adds it to ActivatedEventElements; the wait gets no SysProcessElementLog row (Running or otherwise) until a throw releases it, so a run parked on a message wait shows no running element
applies-to:
  - clio/Command/RuntimeVerification/ProcessRunMonitor.cs
  - clio/Command/RunProcessCommand.cs
ticket: ENG-92722
date: 2026-12-18
---

**What is true** — a message wait is not an element that executes and then blocks. When a branch reaches
it, the generated process code only registers its name:

```csharp
// Terrasoft.Core/Process/ProcessSchemaGeneratorNew.cs, PrepareNextIntermediateCatchMessageEvent
if (!ActivatedEventElements.Contains("IntermediateCatchMessageEvent1")) {
    ActivatedEventElements.Add("IntermediateCatchMessageEvent1");
}
```

A timer wait or a signal wait is different: `PrepareNextIntermediateCatchTimerEvent` and
`PrepareNextIntermediateCatchSignalEvent` enqueue the element, so it executes and its log row stays
Running while it waits. The message wait is enqueued only by the throw's own `case "<message>":`
branch, and is logged only then. `ActivatedEventElements` is kept only in the run's serialized state
(`Process.WritePropertiesData`), which no DataService select decodes.

**Why it is this way** — a message wait is matched by the throw in the same instance, and the engine
models "armed and waiting for a matching throw" as a set membership, not as a running element.

**What breaks if you ignore it** — a read of the run's Running elements answers "nothing" for a run that is
parked on a message wait, and run-process reported an empty `waitingOn` for such a run (QA D10). clio
therefore reads the process schema's message waits and names a wait when the nearest logged element
before it (walking back through parallel splits only) completed more often than the wait itself has rows.
That count needs the elements before the wait to be logged: a process built by the builder logs every node,
but a hand-drawn element with logging off leaves the wait unnamed, which is the honest answer, not a guess.
