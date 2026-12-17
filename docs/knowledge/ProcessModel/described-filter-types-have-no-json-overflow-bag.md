---
description: this record OWNS which Described* types in IProcessDescriber.cs carry a [JsonExtensionData] overflow bag and which drop an undeclared field in silence - the filter types, DescribedConnection, DescribedSignal, DescribedParameter and DescribedProcessTracing have none, the membership MOVES (DescribedFlow left the bagless set) and this record has been wrong about that twice, so recount it against the file rather than trusting a list; a new filter member that RELEASED clios would drop is returned only on request (readsFilterValues)
applies-to:
  - clio/Command/ProcessModel/IProcessDescriber.cs
ticket: ENG-91842
date: 2026-11-13
---

**What is true** — `describe-business-process` deserializes the server payload into the
`Described*` types and re-serializes them for the caller. The types that model an ELEMENT and its
per-kind configuration blocks each hold a `[JsonExtensionData]` overflow bag, so an unknown field
survives the round trip. **Counted against the file, not remembered** — this membership has now gone
stale TWICE, and both times in a record whose whole point is that the list goes stale - and a third
time between ENG-92707 and ENG-102111, when six bagged types arrived and none was added here.
**Recounted at ENG-96505 (2026-10-15) by `[JsonExtensionData]` attribute lines, not by mentions in
comments: 27 types carry a bag, 9 do not** (21 at ENG-102111; the six new ones are the
`fileProcessing` block's); recounted at ENG-96506 (2026-10-19) the same way: 28 carry a bag, the new one
`DescribedFileProcessingReport` (the `report` group; the `files` group reuses `DescribedFileProcessingValueSource`). Recounted at ENG-95985 (2026-10-29) the same way (attribute lines matching `^\s*\[JsonExtensionData\]`): 29, one more than the 28 the file carried before that change - the new one `DescribedEmailAttachment` (an entry of the email block's `attachments`). Recounted at ENG-92710 (2026-11-04) the same way: 31, two more - `DescribedWebService` and `DescribedWebServiceParameter` (one node of its stored parameter tree, nested `items` included). Recounted at ENG-96034 (2026-11-13) the same way: 32, one more - `DescribedChatMessage` (the Send chat message block; its `from`/`to` reuse `DescribedFileProcessingValueSource`, and its `columnValues` are kept as raw `JsonElement`s, so no new bagless type). Recounted at ENG-91849 (2026-11-18) the same way: 35, three more - `DescribedTimer` (the Timer start's `timer` block), `DescribedTimerWeekday` (its Nth weekday) and `DescribedTimerSchedule` (its `scheduled` scheduler state); no new bagless type. Recounted at ENG-108506 (2026-12-11) the same way: 36, one more - `DescribedCreatioAi` (the Call Creatio.ai block; its `files` reuse `DescribedEmailAttachment`, and its `inputs` and `drift` are kept as raw `JsonElement`s, so no new bagless type). Recounted at ENG-92722 (2026-12-16) the same way: 39, three more - `DescribedTimerWait` (the `timerWait` block), `DescribedSignalWait` (the `signalWait` block; its `recordId` reuses `DescribedFileProcessingValueSource`) and `DescribedIntermediateEventName` (the one-member `{name}` block of `signalThrow`, `messageWait` and `messageThrow`); no new bagless type. Recounted at ENG-92722 round 2 (2026-12-17) the same way: 42, three more - `DescribedEventSubProcess` (the read-only `eventSubProcess` block of an event sub-process element), `DescribedNestedElement` (one element inside it; its `message` and `signal` are plain names) and `DescribedNestedFlow` (one flow inside it); no new bagless type. The 9 exclude `ServerProcessDescriber`, which is the
reader rather than a DTO, and the identity and wire helpers `ProcessIdentity`, `ResolvedIdentity`,
`DescribeProcessResultEnvelope` and `DescribeProcessWireResult`, which this record does not classify.

- **bag, an undeclared field survives:** `DescribeProcessResult` (the graph root),
  `DescribedElement`, `DescribedFlow` (+ `DescribedFlowGeometry`), `DescribedEmail` (+ `DescribedEmailAttachment`),
  `DescribedPerformer`, `DescribedApproval`, `DescribedSubProcess` (+ `DescribedMultiInstanceOptions`),
  `DescribedOpenEditPage` (+ `ResultsByColumn`, `LogActivity`, `ActivityInterval`),
  `DescribedPreconfiguredPage` (+ `Performer`, `DataSource`, `Button`), `DescribedFormula`
  (+ `DescribedFormulaTarget`), `DescribedScriptTask`, `DescribedUsing`, `DescribedFileProcessing`
  (+ `Attachments`, `Report`, `Sort`, `SaveTo`, `ValueSource`, `Output`), `DescribedWebService`
  (+ `Parameter`), `DescribedChatMessage`, `DescribedTimer` (+ `DescribedTimerWeekday`, `DescribedTimerSchedule`), `DescribedCreatioAi`, `DescribedTimerWait`, `DescribedSignalWait`, `DescribedIntermediateEventName`, `DescribedEventSubProcess` (+ `DescribedNestedElement`, `DescribedNestedFlow`)
- **no bag, still dropped in silence:** `DescribedFilter`, `DescribedFilterGroup`,
  `DescribedFilterCondition`, `DescribedFilterElementRef`, `DescribedConnection`,
  `DescribedSignal`, `DescribedParameter`, `DescribedProcessTracing` (the `tracing` block: a field the
  server adds to it beside `enabled` and `turnOffDate` reaches no caller until clio declares it)
- **no bag, and NOT a gap:** `DescribedProcessVersion`. clio builds every family entry itself from
  the process library, so there is no server field to drop. `ServerProcessDescriber.ApplyVersionFacts`
  records that this inverts the day the server starts reporting the family, and that adding the bag
  belongs to that change.

**`DescribedFlow` carries a bag**, and it is worth saying loudly because two successive versions of
this record got it wrong in opposite directions. It LEFT the bagless set with the
`branchesOnActivityResult` nullability fix, and this record's body went on listing it as bagless
afterwards while its own description line said otherwise. The version-readback work then rewrote the
paragraph and put it back among the bagless types. Neither edit was careless — the list simply cannot
be maintained from memory, which is the argument for recounting it against
`IProcessDescriber.cs` every time this paragraph is touched. A configuration block added later is
expected to carry one; a filter type is not.

Every filter field therefore needs a property on both sides: the descriptor in the ProcessBuilder
package *and* a matching `[JsonPropertyName]` property here. `Macro`, `MacroArgument` and `DatePart`
exist for exactly that reason. And a bag is no licence to skip the property where the value is READ
by name — the parameter-delete and element-retarget guards both read `condition` that way, and a bag preserves an undeclared field without making it addressable. See `describe-process-output-is-capped-by-the-described-dtos.md`, which owns that half. The filter types listed above have NEITHER a property nor a bag, which is why this record exists.

**Why it is this way** — the filter DTOs were hand-mirrored from the package's
`FilterConditionDescriptor` when the vocabulary was small, and `System.Text.Json` discards members
it cannot bind. The remark on `DescribedConnection` records the same gap as an accepted one, but it
is attached to the connections surface; nothing near the filter types says it, and a reader working
on filters will not find it.

**What breaks if you ignore it** — the package writes the field, the platform stores it, the
package's own unit tests pass, and `describe-business-process` answers without it. Nothing logs a
dropped member, so the condition simply reads back incomplete — which looks like the encoder failing
to persist it. This already happened live to macro read-back with green unit tests on both sides; the
same property was added pre-emptively for `datePart`. A DTO change also needs clio rebuilt and the
MCP server restarted, or a stale process keeps serving the old shape.

The property here fixes only the clio that carries it. Every RELEASED clio keeps dropping the new member,
and it still talks to a newer package, because convergence refuses a package BEHIND the bundled one, never
one ahead. That is harmless for a member that only adds detail, and harmful for one that changes what a
condition MEANS. ENG-105557's `values` replaced `value` with a list and came with
`filterDecodedCompletely: true`, on which clio leaves out the raw filter. A released clio would have shown
a condition with no value at all, and the raw filter would have been gone. So the package returns `values`
only to a describe that sends `readsFilterValues` (`ServerProcessDescriber` sends it). Any other caller gets
the old read-back: the first record, the multi-value marker and `false`. The next filter member of that
kind needs the same opt-in, not only a property here.
