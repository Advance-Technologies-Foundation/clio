---
description: ManagerMap.ResolveDataId is the one place that accepts BOTH the camelCase diagram data-ids and the lowercase build tokens; a package-side token with no arm resolves to EventType.Unknown and validate-process-graph rejects a graph the server builds correctly
applies-to:
  - clio/Command/ProcessModel/Schema.cs
  - clio/Command/ProcessModel/ProcessGraphValidator.cs
  - spec/eng-92707-sub-process-element/
  - clio.tests/Command/ProcessModel/ManagerMapResolveDataIdTests.cs
  - clio.tests/Common/BundledProcessBuilderSource.cs
ticket: ENG-92707
date: 2026-12-26
---

**What is true** — `ManagerMap.ResolveDataId` maps `"callactivity"` (the diagram-js data-id) to
`EventType.SubProcess`, and since ENG-92707 it carries `"subprocess"` on the same arm. The
suffix arm it falls through to matches only names ending in `usertask`. Anything unmatched returns
`EventType.Unknown`, and `ProcessGraphValidator.CheckUnknownTypes` turns that into a hard **Error**.

The file records this exact trap for the earlier tokens in its own comment above the arm:
`sendemail`, `approval`, `openeditpage`, `readdata`, `changedata`, `adddata`, `deletedata`,
`changeaccessrights`, `preconfiguredpage` and `performtask` all had to be listed explicitly for the same reason.

ENG-95984 added `"fileprocessing"` and `"processfile"` (the Process file element's build token and its alias) one
release BEFORE any CrtProcessBuilder built them: a clio older than the package that first emits a token cannot be
fixed after the fact, so the arm has to be in the clio release that precedes it. CrtProcessBuilder 1.6.6.103
(ENG-96505, the first archive clio bundles with the element) builds both, and describe emits only `fileprocessing`,
never the alias (`ElementTypes.ProcessFile`, package source). The three data-ids (`ObjectFileProcessingUserTask`,
`ProcessFileProcessingUserTask`, `ReportFileProcessingUserTask`) end in the suffix and need no entry.

ENG-91849 added `"timerstart"`, the Timer start's build token (CrtProcessBuilder 1.6.6.187), to the
`starteventtimer` arm: every start token is an exact match (no prefix or suffix arm covers starts, `signalstart` has
its own entry too), so a start token the table does not list resolves to `Unknown`.

ENG-92720 added `"messagestart"`, the Message start's build token, to the `starteventmessage` arm, ahead of the package
that first reports it. A start has a second trap: `ManagerMap.ResolveRuntimeType` recognises a message start by its
runtime class, but `ProcessParameterBindingWarnings` asks it only when describe gives NO `buildType`. The first package
that reports `buildType: messagestart` therefore switches that fallback off. Without the arm `validate-process-graph`
refuses a graph the server builds, and the binding warnings silently lose the link from a throw to the start. They never
count a message start as one that begins a run.

ENG-108506 added `"callcreatioai"`, the Call Creatio.ai element's build token (CrtProcessBuilder 1.6.6.268), to the
user-task arm beside `"sendchatmessage"`; its data-id `ExecuteIntentUserTask` ends in the suffix and needs no entry.

ENG-92722 added exact arms for the five intermediate kinds the package builds - `"timerwait"`, `"signalwait"`,
`"signalthrow"`, `"messagewait"`, `"messagethrow"` - each beside its canvas data-id (`intermediatecatcheventtimer`,
...), placed BEFORE the two prefix arms `intermediatecatchevent*` / `intermediatethrowevent*`. Those prefix arms
resolve every catch to the catch SIGNAL and every throw to the throw SIGNAL (coarse on purpose: rule R10 needs the
role only), so without the exact arms a catch timer is classified as a catch signal; the tokens would not even reach
a prefix arm, since none starts with `intermediate`. `intermediatethrowevent` (the throw signal's SDK palette id)
deliberately stays on the prefix arm.

**Why it is this way** — two vocabularies meet here. The canvas emits camelCase data-ids; create,
modify and `describe`'s `buildType` use lowercase collapsed tokens. `ResolveDataId` is deliberately
the one place that accepts both, so the validate → build → describe loop round-trips whichever
spelling a surface emits. A token added to `ProcessDesignConstants.ElementTypes` on the package side
is invisible to it until someone adds the arm. `deletedata` stayed missing that way for months: the
tests listed the tokens someone had thought of.

`ResolveDataId_ShouldKnowEveryElementTypeTokenOfTheBundledPackage` now reads the tokens from the bundled
archive, so a rebundle that ships a new one fails until its arm exists. It checks only that the token is
known, not that it maps to the right `EventType`, and a rule that compares the type TEXT (R17 for Add data)
still has to name both spellings itself.

**What breaks if you ignore it** — `validate-process-graph` reports a hard `UNKNOWN` Error on a graph
the server builds correctly, and the prescribed agent flow is validate-then-build. The agent therefore
refuses to build something that would have worked, and the failure names the element type rather than
the missing arm, so it reads as "sub-processes are not supported" — which is exactly the belief the
feature exists to remove. Add the arm **and** a `[TestCase]` in
`clio.tests/Command/ProcessModel/ManagerMapResolveDataIdTests.cs` beside the existing `callActivity`
case, in the same change that introduces the token.

Keep `callActivity` and `eventSubProcessExpanded` separate while you are there: they carry different
UIds and different `EventType` values, and an event sub-process is an embedded region, not a call to
another process.
