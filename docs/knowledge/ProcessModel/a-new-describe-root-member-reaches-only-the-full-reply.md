---
description: a root member the server adds to DescribeProcess passes through mode=full by itself (the overflow bag), and is dropped in silence by mode=summary, the size-picked summary, element=<name>, mode=versions and the write digest, because ProcessDigest builds those member by member - warnings is passed on by summary and element since 2026-12-30 and by the write digest since 2026-12-31
applies-to:
  - clio/Command/ProcessModel/IProcessDescriber.cs
  - clio/Command/ProcessModel/ProcessDigest.cs
  - clio/Command/ProcessModel/ProcessWriteDigest.cs
  - clio/Command/DescribeProcessCommand.cs
date: 2026-12-30
---

**What is true** — `DescribeProcessResult` has a `[JsonExtensionData]` bag, so a root member a newer
`CrtProcessBuilder` adds shows up in `mode=full` with no clio change. Every other reply is a `JsonObject` that
`ProcessDigest` fills member by member, so the same member is missing there until someone adds it to
`BuildSummaryReply` and `BuildElement`. `warnings` is added to both, and to the refusal of an element the answer
does not hold (`DescribeProcessCommand.ElementNotFound`): an element added to a compiled process is missing from its
older class. The write digest carries it beside its `summary` (`ProcessWriteDigest.Report`), from the read AFTER the write
only: a notice about the version that `changes` is compared with is not passed on. `mode=versions` leaves it out on
purpose: it answers from the process library, which the notices do not speak about.

In `mode=versions` the `checksum` still comes from the graph that was read, so for a process read from its class it does
not move after an uncompiled edit, and that view says nothing about why.

The checksum is not built member by member: it hashes the whole result except the members it names, so a new root
member changes it until it is added to that list. `warnings` is on the list (`ReadNoticeMembers`): it says how the
process was read, so a reworded notice must not change the checksum of an unchanged process. The summary's 3072-byte
budget does not count `warnings` either, so a notice pushes no element, flow or parameter out.

**Why it is this way** — the compact replies exist to stay small (ENG-103023), so they list what they carry instead
of copying the root.

**What breaks if you ignore it** — a check of the new member with `mode=full` passes, and the caller who needs it
does not see it. That happened to `warnings`: the server said that a compiled process is read from its generated
class and that a saved edit must not be repeated, and `element=<name>`, the reply an agent uses to check its own
edit, showed the old value with no notice.
