---
description: CanDevelopAISkills is in no package, so fresh sites lack it; GetCanExecuteOperation answers non-JSON "Access is denied." for a missing operation
applies-to:
  - clio/Command/SubAgentDesigner/SubAgentSaveFollowUp.cs
ticket: ENG-110188
date: 2026-12-15
---

**What is true** — selecting an In development Sub-agent in the Call Creatio.ai element needs the
`CanDevelopAISkills` admin operation, but no package ships the `SysAdminOperation` row, so on a fresh site nobody
has it. A process that already calls the Sub-agent still runs it, unless it runs with the permissions of a user
without the operation, when the call ends with execution status `InactiveIntent`. The save itself does not check
it. For an operation that does not exist, `RightsService.GetCanExecuteOperation` answers a non-JSON
"Access is denied." body instead of `false`.

**Why it is this way** — the operation was renamed in the core in 2024 and its row was never added to a package;
APD-5803 (gate In development runs by it) was closed Won't Fix.

**What breaks if you ignore it** — refusing In development without the operation blocks every user on a fresh
site, and treating the rights call's failure as an error aborts a valid save. clio saves and adds a notice: it asks
the rights service first, which answers every user, and treats a failed rights call as "not granted". Only then it
reads `SysAdminOperation` by code, to tell a missing operation from a missing grant. Reading it first broke the
notice for users who are not administrators: they may not read `SysAdminOperation`, so QA's retest saw "the
CanDevelopAISkills check could not run" where the rights call would have answered. When that read is refused, the
notice says the right is missing.
