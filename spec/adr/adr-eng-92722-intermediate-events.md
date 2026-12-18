# ADR: Intermediate events (timer / signal / message) (ENG-92722)

**Status**: Accepted. The task owner decided the scope on 2026-12-12 (all five kinds); the remaining decisions were
closed on evidence, precedent or a recorded team rule the same day.
**Date**: 2026-12-16
**Jira**: ENG-92722 Intermediate events (timer / signal / message)
**Spec**: [spec-eng-92722-intermediate-events.md](../prd/spec-eng-92722-intermediate-events.md)
**Test plan**: [tp-eng-92722-intermediate-events.md](../test-plans/tp-eng-92722-intermediate-events.md)

Sources outside the public repositories (the CrtProcessBuilder package, the process designer, the core platform) are
cited by type name, not by path.

## Context

The core platform has five intermediate element kinds the toolkit can build without an event sub-process or a
message start: the catch timer (`ProcessSchemaIntermediateCatchTimerEvent`), the catch signal
(`ProcessSchemaIntermediateCatchSignalEvent`, custom or record mode), the throw signal
(`ProcessSchemaIntermediateThrowSignalEvent`), the catch message and the throw message. Measured facts the design
relies on: a catch timer stores its delay in a `StartOffset` parameter in seconds; a record-mode catch signal with an
empty or deleted `RecordId` fails the run before any listener is registered; a thrown signal reaches every process on
the environment; a message never leaves its process instance, and a catch message is a same-instance jump target, not
a rendezvous - a same-name throw continues it whether or not its own branch has arrived, and a catch with no incoming
flow fails the instance at launch; renaming a parked element breaks its parked instances. The designer draws only a
sequence flow out of any event.

## Decisions

**D1 - Five short build tokens, each with a kind-only block of the same name.** `timerWait`, `signalWait`,
`signalThrow`, `messageWait`, `messageThrow`, the package's established type = block pattern. The same block shape
is written and described, so a describe result replays into create. *Rejected*: reusing the start elements' `signal`
/ `timer` blocks (per-kind member rules, and the clio digest lists every element with a `Signal` / `Timer` as a start);
the canvas data-ids as tokens (longer in every contract).

**D2 - `timerWait` uses the `{value, unit}` pairing** (`seconds`, `minutes`, `hours`, `days`, `weeks`; `months`
refused: no fixed length), or a `processParameter` / `expression` source meaning seconds. *Rejected*: raw seconds
(agents think in minutes and days), ISO-8601 durations (harder for an agent to get right).

**D3 - `recordId` is required in record mode.** A wait with no record fails the run; the designer marks it required.

**D4 - In-place changes go through `setElement`.** `setSignal` / `setTimer` refuse intermediate kinds with a
pointer; `setFilter` / `clearFilter` serve the record wait's filter. Insertion into an existing flow is the four-op
recipe `removeFlow` / `addElement` / `addFlow` / `addFlow`, stated by the guide. *Rejected*: dispatching `setSignal`
/ `setTimer` by kind, a new `insertBetween` op (contract bytes for a recipe the guide can state).

**D5 - A new conditional or default flow out of an intermediate event is refused** (designer parity); existing ones
are kept and described; clio's R13 stays a warning for shipped content.

**D6 - Throw-signal confirm: the guide states the rule and the create and modify contracts carry one safety sentence**
("A signalThrow reaches every process on the environment: ask the user to confirm its name first.", or a shorter
form of it), kept by the short forms as a safety marker, as the `timerStart` sentence is.

The QA round added server gates behind the sentence. `create-business-process`, `modify-business-process` and
`modify-business-process-as-new-version` refuse, saving nothing, a write that adds a `signalThrow` or changes its
signal name unless `confirm-signal-throw: true` is sent; the refusal carries `errorCode`
`signal-throw-confirmation-required` and names the signal, the argument and the update-clio fallback. An edit that
writes no throw name (a caption, a plain new version) needs no flag. `modify-business-process` also refuses, in
place, an edit that removes a wait while runs of the version are parked (QA D2): a run stopped at a removed wait
never continues. That refusal carries `errorCode` `running-instances-confirmation-required` with the counted runs,
and `confirm-running-instances: true` lets it land; the new-version path needs no flag, as running instances stay
on the old version.

The two consent arguments are asked about at different times. `confirm-signal-throw` stays ask-first: the create
and modify prompts and the `process-intermediate-events` guide ask the user about the signal's reach and any loop it
can start BEFORE the call, so the flag goes on the first call after that yes, or after a yes given on the refusal.
`confirm-running-instances` is set only after a yes to the refusal's running-instances question: the caller cannot
count parked runs itself, so the user is shown the counts the server returned, or told that the runs could not be
counted. Both descriptions end "never unasked".
*Rejected*: an agent that always sends `false` (or always `true`) - the gate would then decide nothing, or block
every edit until a resend nobody asked the user about; a description worded "only on a resend, after a refusal"
for both - it contradicted the prompts and the guide, which ask about the throw before the first call.
`modify-business-process-as-new-version` carries the consent argument but not the safety sentence: the sentence
does not fit the seven-contract wire budget (24 bytes left), and that tool sends the reader to
`modify-business-process` for its operations, where the sentence is.
*Remaining gap*: `set-active-business-process-version` has no throw gate. Making a version that holds a throw
active - one saved inactive earlier, or a designer-made one - starts its signal reach without a clio consent; the
gate guards writing a throw name, not activating a version that already holds one.

**D7 - clio mirrors the five key sets and refuses a non-object block before sending.** `ProcessBlockKeyCheck` gains
the five block key sets and a nested `recordId` key set, with `RefusesBlockShape` arms for `timerWait`, `signalWait`,
`signalWait.recordId`, `signalThrow`, `messageWait` and `messageThrow`, so `"recordId": "<guid>"` or `"timerWait":
120` is refused naming the path instead of coming back as an UNKNOWN create. *Rejected*: waiting for a generic shape
check (ENG-106935, To Do; it keeps block-specific messages, so the arms survive it).

**D8 - Exact-kind ManagerMap arms.** The five lowercase tokens and the five lowercase canvas data-ids resolve to their
exact `EventType` before the two coarse prefix arms, so `intermediateCatchEventTimer` resolves to the catch timer;
`intermediateThrowEvent` (the SDK palette id) keeps resolving to the throw signal.

**D9 - Typed describe DTOs with an overflow bag, no new digest list.** `DescribedSignal` and `DescribedTimer` stay
start-only; the waits live in new members, so `startSignals` / `startTimers` stay start-only with no digest change,
pinned by a guard test.

**D10 - The contracts name only the types, the blocks, the safety sentence and the guide pointer.** Every rule lives
in the clio-knowledge guide `process-intermediate-events`. The contract text is paid by swaps with no ceiling raise;
a ceiling raise needs the owner's decision with the byte count.

**D11 - Knowledge order: the clio PR pins ahead to the knowledge branch's `libraryVersion`.** The clio PR merges only
once the knowledge PR is approved, and the knowledge PR merges right after it, before the clio release.

**D12 - The clio floor is the package cut of this ticket.** Create, modify and modify-as-new-version require it; the
floor clause names the five tokens.

## Consequences

- clio: five block key sets and a nested `recordId` key set in `ProcessBlockKeyCheck`, five describe DTOs with
  overflow bags, exact ManagerMap arms, contract and prompt clauses, the floor, the rebundle and the e2e class.
- The run-time e2e cases need a stand with the package cut installed and a working scheduler; they are gated and
  report the job state on a timeout. A green process-designer lane does not prove they ran.
- A built throw signal and a built custom catch pair with each other; message starts and event sub-processes stay
  designer-built.
