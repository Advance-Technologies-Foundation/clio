---
description: on Windows a detached child holds the caller's stdout pipe, so Node exec, cmd or CI capturing clio output hangs until the child exits - Process.Start inherits every inheritable handle, and cmd leaves an extra pipe copy outside the standard handles
applies-to:
  - clio/Common/WindowsHandleInheritance.cs
  - clio/Common/ProcessExecutor.cs
ticket: ENG-111608
date: 2026-12-28
---

**What is true** — redirecting a child's streams does not let the caller go: `Process.Start` still hands the child
every inheritable handle, our stdout included, and a caller capturing clio's output gets no end of file until the
child exits. Protecting the three standard handles is not enough either. When `cmd` itself pipes or redirects clio's
output (`exec('clio ver 2>&1')` in Node, `$x = cmd /c "clio ver | findstr clio"`), it leaves clio one more
inheritable copy of the outer caller's pipe at a handle value nothing announces. Measured on Windows 11 with the
toolkit update due: 9-10 s with the standard handles protected, about 0.55 s with every handle protected.

**Why it is this way** — `WindowsHandleInheritance` clears the inherit flag on every handle around the start and then
restores it. The alternative, `CreateProcess` with `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, has no process-wide side
effect and exists twice, but neither copy fits as it is: `WindowsPipeSpawn` passes no standard handles, working
directory or environment, and `WindowsJobObjectContainment` ties the child to a kill-on-close job.

**What breaks if you ignore it** — narrowing the scan back to the standard handles brings the wait back only for
callers that go through `cmd`; a terminal check does not show it. The flags are process-wide, so setting
`DiscardOutput` where another thread launches a child at the same moment can cost that child its streams. In that
case generalise `WindowsPipeSpawn` instead of widening the use of this class.
