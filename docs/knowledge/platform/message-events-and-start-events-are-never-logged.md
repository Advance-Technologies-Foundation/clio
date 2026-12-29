---
description: the platform writes no SysProcessElementLog row for a message wait (not even after its message comes), a message throw or the start event, and keeps no other readable trace of a run parked on a message wait, so a parked run shows no running element and run-process infers the wait from the rows around it
applies-to:
  - clio/Command/RuntimeVerification/ProcessRunMonitor.cs
  - clio/Command/RunProcessCommand.cs
  - clio.mcp.e2e/IntermediateEventsToolE2ETests.cs
ticket: ENG-92722
date: 2026-12-25
---

**What is true** — measured on ifw01-8383 (.NET 8, MSSQL, core 10.1.38.0) with processes built by
CrtProcessBuilder 1.6.6.279, every node created with `IsLogging = true`:

- a run of Start → message wait → End, parked on the wait, has NO `SysProcessElementLog` row at all - not
  for the start event, not for the wait; no `SysProcessElementData` row; and its `SysProcessData` state
  carries an EMPTY `ActivatedEvents` (`HM5`) list. Nothing a select can read names the wait;
- in a split → (throw ; wait → step) → join run, the split, the step, the join and the end are logged and
  completed, while the message throw and the message wait have no row although both ran;
- a parallel join writes NO row until every branch into it has arrived: a run parked on a message wait
  that leads into a join, whose other branch's step completed and reached the join, has no join row
  (measured on ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, CrtProcessBuilder 1.6.6.280).

So start events, message throws and message waits are never logged on this platform, released or not.
A message start outside an event sub-process writes no row either: in two runs that continued one, the step after it has a
completed row and the start has none (.NET Framework stand, core 10.3.0.0, 2026-12-25). Prove such a branch by the
element AFTER the start.
All of the above except the message start was measured on core 10.1.38 only. Gateway rows (splits, joins, merges) exist only from
platform 8.3.4: TSBpm commits b454b6d58 / 032594334, "#RND-64267 Gateway Logging" (September 2025, first tag
builds-linux/8.3.4.252), and only while the `UseProcessGatewayLogging` feature is on (on by default). That an
older platform, or one with the feature off, writes no gateway row is a SOURCE TRACE - it was not measured on such a
stand.
(`ProcessSchemaGeneratorNew.PrepareNextIntermediateCatchMessageEvent`, which registers a reached wait in
`ActivatedEventElements`, is the compiled-process path; this stand's runs did not use it.)

**Why it is this way** — a message is matched by a throw in the same instance; the engine keeps no row for
either side of that hand-over.

**What breaks if you ignore it** — two things, both found only on the stand while every unit test passed:

- run-process reported an empty `waitingOn` for a run parked on a message wait (QA D10). clio therefore
  reads the process schema's message waits and names a wait when the runs that arrived at it outnumber the
  runs that went past it. An arrival is a completed row of the nearest logged element before it (back
  through parallel splits and message throws, never through a choice), or ONE for a way in that reaches the
  start event with no row before it - every run passes the simple start once. That holds for the simple start only: a
  message start is passed once per throw of its name, or never, so a wait reached from it is not reported. A departure is a row of the nearest
  logged element after it (on through message throws). A parallel join after the wait is such an element:
  its row needs the wait's branch too. Its MISSING row proves less: the join also waits for its other
  branches, so a missing row names the wait only when every other branch into the join has already arrived;
  while one has not (a user task still open, a second message wait), the wait is reported in a note as one
  the run MAY be parked on. An element after the wait that another flow also reaches and that logs
  whenever any flow passes it (a plain step, an exclusive or inclusive merge, a shared end) proves no
  departure - its rows may come from the other flow - so its rows only bound the departures: fewer than the arrivals still name the wait, as many or more report it in a
  note as one the run MAY be parked on, never in `waitingOn`. The read happens after
  the wait, so whenever the process has a message wait and a response deadline applies, the wait ends 6 s
  earlier than the deadline alone would end it (3 s for a last poll that runs past the wait's end, 3 s for the
  read), even for a run that then completes and needs no read; a read skipped anyway, or one that
  hits the 500-row cap, is said in a note rather than answered with an empty list. The first version counted the wait's own rows as
  releases and needed the start to be logged, so it named nothing on a real stand;
- where gateways are not logged a gateway has no row even when the run passed it, so a join or a merge would
  read as "not reached". clio therefore trusts a gateway's missing row only once some gateway of the process
  has a row in this run (the gateways far from the waits are asked for one row apart from the capped read, so a
  loop through them cannot fill it). Until then a wait whose deciding way out is a gateway is reported in the
  note as one the run MAY be parked on, never named, and a join or exclusive merge on a way in is read through
  its own ways in (a join passed once every way in arrived, a merge once per arrival); when one of those ways in
  is a choice or another unlogged gateway, the wait is in the note too. A run that has passed no gateway yet - Start -> wait -> exclusive
  decision - therefore gets the note even on a platform that logs gateways. An environment-wide check (any
  gateway row of any run) was rejected: `SysProcessElementLog` is not indexed for it, and a miss scans the table;
- a multi-instance element writes one iterator row per pass (`Type` = `Terrasoft.Core.Process.FlowIteratorGateway`,
  `FlowIterationToken` / `RegisterMultiInstanceElementLogRequest`) and one row per iteration, so N items leave
  N + 1 rows for one pass (source trace). Of an element that has an iterator row, clio counts only those rows;
  the iterator row is written only while the app setting `Feature-WriteMultiInstanceProcessElementLog` is on (on
  by default, `GlobalAppSettings.FeatureWriteMultiInstanceProcessElementLog`, TSBpm `GlobalAppSettings.cs:470`,
  checked in `ProcessComponentSet.HandleQueueItem`); with it off there is no iterator row, and each iteration row
  counts as a pass;
- an e2e test that used the throw's own row as its positive control ("this run's elements are logged")
  failed on a run that behaved correctly. Use a logged element (a split, a join, a task) as the control.

Known limit: a process whose logging is switched off leaves no row before or after any wait. A wait reached
from the start event is then named while the run is running even after its message came, since nothing
after it is logged to show the departure; every other wait is left unnamed.
Two message waits in a row with no logged element between them cannot be told apart from the log: the
first is named, even after its message came and the run moved on to the second.
