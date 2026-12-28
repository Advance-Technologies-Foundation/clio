# ADR: Message start element (ENG-92720)

**Status**: Accepted. The scope (D1) follows the task owner's decision of 2026-12-25; the other decisions were
closed on source reading, a count over the shipped packages and stand probes.
**Date**: 2026-12-25
**Jira**: ENG-92720 Message start element
**Spec**: [spec-eng-92720-message-start-element.md](../prd/spec-eng-92720-message-start-element.md)
**Test plan**: [tp-eng-92720-message-start-element.md](../test-plans/tp-eng-92720-message-start-element.md)

Sources outside the public repositories (the CrtProcessBuilder package, the process designer, the core platform) are
cited by type name, not by path.

## Context

The core class is `ProcessSchemaStartMessageEvent`. Facts the design relies on, measured on a .NET Framework stand (core
10.3.0.0) unless marked as source:

- An ordinary launch skips a message start. A process with no other start cannot be run by hand or by API, and a process
  that calls it as a sub-process stays Running for ever. Beside an event sub-process the launch is accepted and does
  nothing, and beside an ordinary element without an incoming flow the run starts from that element (source).
- A message throw continues every message start and every message wait of its name in the SAME instance. Names compare
  case-sensitively, and nothing outside the instance can send a message to it (source).
- A throw followed directly by an end loses the message branch: the end terminates the run, which still shows Completed.
- A parallel gateway directly after a message start never fires, unless the start runs in the background.
- A process that runs compiled does not reach a message start outside an event sub-process (source).
- The class has two palette items, one for the top level and one non-interrupting. Of the 19 message starts in shipped
  business processes, all sit inside an event sub-process and 11 of them carry the top-level item, so the palette item
  does not tell a nested start from a top-level one.

## Decisions

**D1 - Scope: the top-level message start.** The acceptance criteria name exactly this. Building an event sub-process
and a custom-signal start are separate work. The task owner put the event sub-process into a ticket of its own on
2026-12-25; the custom-signal start is treated the same way. The package was cut as 1.6.6.297 with this scope, and re-cut as 1.6.6.299 on top of 1.6.6.298.

**D2 - A process whose only start is a message start gets a notice, not a refusal.** The designer saves it, and a
refusal would block "replace the existing start". Silence would hide that nothing can launch the process.

**D3 - A message start inside an event sub-process keeps a null `buildType`.** With `messagestart` an agent that
rebuilds from describe would create a top-level start, which means something else. The clio DTO for nested elements
does not change.

**D4 - A start and a wait of one name are allowed at the top level.** Both continue on one throw.

**D5 - No new operation.** `setElement` renames, as it does for the other message elements; a start is replaced with
`removeElement` + `addElement` + `addFlow` in one call. *Rejected*: a change-type operation. The user gets the same
result, and the operation would cost contract bytes.

**D6 - The package reports shapes that lose work or hang** (a terminate before the join, a parallel gateway right after
the start, a start nothing throws to).

**D7 - Notices cover top-level starts only.** A nested start needs another remedy and is not built here.

**D8 - The package is the only owner of the notice texts.** `ProcessGraphValidator` gets no rule for them. *Rejected*: a
second copy in the validator, which does not see a modify call and would drift.

**D9 - Contract bytes are paid by a swap, no ceiling is raised.** The floor clause of the create and modify contracts
("requires CrtProcessBuilder ... for ...") drops `timerWait`, `signalWait`, `signalThrow`, `messageWait` and
`messageThrow`, which the same contracts name elsewhere, and gains `messageStart`. `subProcess.multiInstanceOptions`
stays: the clause is the only place that names it.

**D10 - No `startMessages` list in the digest.** The element entry already shows the type, and no consumer needs the
list.

**D11 - A process that runs compiled gets a notice.** Create cannot make one, but modify can edit one.

**D12 - The contract types of the intermediate message events are reused.** On the clio side the block is read into
`DescribedIntermediateEventName`, beside `messageWait` and `messageThrow`.

**D13 - What clio can know before the archive ships first.** The `ManagerMap` arm, the describe member and the
`run-process` text do not depend on the archive. The key check, the call shape, the tool texts, the floors and the
wire-name probes are compared with the bundled archive by drift tests, so they land in one commit with it.

**D14 - In the parameter-binding warnings a message start is not a start that begins a run.** This reverses the last
part of ENG-91849 D5. Nothing launches a run through a message start, so "a run started by" it would be a false
warning on the very shape the element is built for. A throw leads to the starts and waits of its name instead. A throw
inside an event sub-process counts as sent in every run, as in the package's own notices: a missed warning is better
than a false one.

## Consequences

- clio: one token on an existing `ManagerMap` arm, one describe member, one key set, contract and prompt clauses, the
  floor, the rebundle and the e2e class.
- The `ManagerMap` arm must precede the archive. `ManagerMap.ResolveRuntimeType` is asked only when describe reports no
  `buildType`, so with a `messagestart` token that `ResolveDataId` does not know, `validate-process-graph` would refuse
  a graph the server builds, and the binding warnings would lose the link from a throw to the start.
- The run-time e2e cases need a stand with the package cut installed; a green process-designer lane does not prove that
  they ran.
