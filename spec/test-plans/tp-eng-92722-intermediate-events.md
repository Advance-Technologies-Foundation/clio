# Test plan: Intermediate events (timer / signal / message) (ENG-92722), clio side

**Spec**: [spec-eng-92722-intermediate-events.md](../prd/spec-eng-92722-intermediate-events.md)
**ADR**: [adr-eng-92722-intermediate-events.md](../adr/adr-eng-92722-intermediate-events.md)

The package's own unit tests (the five handlers, validation, block guards, describe round trips, designer-capture
parity, flow-kind refusals, the signal-start regression) live in the crt-process-builder PR; this plan covers clio.

## Budgets measured before writing (RK1)

Measured on the branch base `c29daf907` (2026-12-16) by lowering each guard: create-business-process 35029 bytes,
modify-business-process 34842, describe-business-process 34802 against the 35072-byte per-contract ceiling (43, 230
and 270 bytes of headroom); the seven-contract bundle 18765 bytes on the wire against 19000 (235). The final figures
are recorded in the comment of `ToolContractPayloadBudgetTests`.

## Unit (clio.tests)

Run per commit: `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=McpServer|Module=ProcessModel|Module=Command|Module=Common)"`.
Before the PR opens and before it is marked ready: `--filter "TestCategory=Unit"` (the change spans more than three
modules).

| ID | What | Test |
|---|---|---|
| TC-U-01 | The five tokens and the five canvas data-ids resolve to their exact kind (`intermediateCatchEventTimer` to the catch timer, `intermediateThrowEvent` still the throw signal), never UNKNOWN | `ManagerMapResolveDataIdTests` |
| TC-U-02 | The five blocks pass the key check on create, `addElement` and a partial `setElement` | `ProcessBlockKeyCheckTests` |
| TC-U-03 | An unknown key in any of the five blocks or in `signalWait.recordId` is refused with its path and accepted keys | `ProcessBlockKeyCheckTests` |
| TC-U-04 | A non-object block (`"timerWait": 120`) or `recordId` (`"recordId": "<guid>"`) is refused before sending, naming the path and the keys the object takes | `ProcessBlockKeyCheckTests` |
| TC-U-05 | The key sets equal the members of the bundled server contracts (drift) | `ProcessBlockKeyCheckTests.KeySets_Should_EqualTheMembersOfTheBundledServerContracts` |
| TC-U-06 | Describe reads the five members, keeps unknown members in each bag, leaves them null when absent | `ServerProcessDescriberTests` |
| TC-U-07 | The digest keeps waits out of `startSignals` / `startTimers`; a wait is not a start for the parameter-binding warnings | `ProcessDigestTests`, `ProcessParameterBindingWarningsTests` |
| TC-U-08 | create contract and prompt: type list, block clauses, safety sentence, guide pointer, floor clause naming the five tokens | `CreateBusinessProcessToolTests` |
| TC-U-09 | modify contract and prompt: `addElement` / `setElement` block lists, safety sentence, `setSignal` / `setTimer` start-only, guide pointer; modify-as-new-version floor | `ModifyBusinessProcessToolTests`, `ModifyProcessAsNewVersionToolTests` |
| TC-U-10 | describe contract and prompt: read-back clause for the five blocks and the pointer | `DescribeProcessToolTests` |
| TC-U-11 | The guide pointer names a published, ungated guide | `WorkspaceTemplateGuidanceDriftTests` (green after the re-pin) |
| TC-U-12 | validate-process-graph names the five kinds buildable; the not-buildable sentence keeps message starts and drops intermediate events | `ValidateProcessGraphToolTests` |
| TC-U-13 | Per-contract ceiling and wire bundle hold, no ceiling raise; the short forms keep the safety sentence; the create call shape names the five blocks | `ToolContractPayloadBudgetTests`, `ToolContractShortFormTests` |
| TC-U-14 | Floor literals name the cut on create, modify and modify-as-new-version | `ProcessDesignerRequiresPackageAttributeTests` |
| TC-U-15 | Archive pins (SHA, version, stamps, producing commit, security counts); no CRLF entry | `BundledProcessBuilderPackageTests` |
| TC-U-16 | The bundled archive declares the five build tokens and every block wire name clio sends or reads | `BundledProcessBuilderPackageTests` |
| TC-U-17 | `curated-knowledge-names.json` names `process-intermediate-events` at the knowledge generation that publishes it | `WorkspaceTemplateGuidanceDriftTests` |
| TC-U-18 | Round 2 (CrtProcessBuilder 1.6.6.275): `caption` passes the key check under `elementUpdate`; another element-level key is still refused, its pointer naming `caption`; a described `eventSubProcess` is a read-back field, reported as ignored | `ProcessBlockKeyCheckTests` |
| TC-U-19 | Round 2: describe reads `eventSubProcess` (nested elements with `message` / `signal`, flows by nested name) and forwards it verbatim; the summary gives an event sub-process a `nested` count | `ServerProcessDescriberTests`, `ProcessDigestTests` |
| TC-U-20 | Round 3 (CrtProcessBuilder 1.6.6.276): a flow inside `eventSubProcess` reads `kind` and, when set, `condition` and `label`; absent ones stay absent on the forwarded block; the bundled archive's `DescribeNestedFlow` carries all three | `ServerProcessDescriberTests`, `BundledProcessBuilderPackageTests` |
| TC-U-21 | Round 4 (CrtProcessBuilder 1.6.6.277): a flow inside `eventSubProcess` reads `branchesOnActivityResult` (true, false, and absent on an older server, which stays absent); the bundled archive's `DescribeNestedFlow` carries it, and the describe prompt names it | `ServerProcessDescriberTests`, `BundledProcessBuilderPackageTests`, `DescribeProcessToolTests` |
| TC-U-22 | Round 5 (CrtProcessBuilder 1.6.6.278): a timer with no wait of its own reads back as an empty `timerWait` `{}` - a block with every member absent, not null - and is forwarded as `{}`; create, `addElement` and `setElement` pass an empty block to the server as an empty object, unrefused and not folded to null; the describe prompt says it replays unchanged | `ServerProcessDescriberTests`, `ProcessBlockKeyCheckTests`, `CreateBusinessProcessServiceTests`, `ModifyBusinessProcessServiceTests`, `DescribeProcessToolTests` |
| TC-U-23 | QA round (D10): run-process names a message wait a running run is parked on in `waitingOn` (typed `ProcessSchemaIntermediateCatchMessageEvent`). The platform logs no row for a message wait, a message throw or the start event (measured on a .NET 8 stand), so the wait is read from the process schema and named when the runs that arrived at it outnumber the runs that went past it: an arrival is a completed row of the nearest logged element before it (walking back through parallel splits and message throws only; the one flow out of an exclusive merge counts, any other flow out of an exclusive, inclusive or event-based gateway does not). Gateways write rows only from platform 8.3.4 and while the UseProcessGatewayLogging feature is on, so a gateway's missing row counts only once some gateway of the process has a row in the run; until then a wait whose deciding way out is a gateway is in the "may be parked" warning, and a join or exclusive merge on a way in is read through its own ways in (a join once every way in arrived, a merge per arrival). A multi-instance element counts one pass per iterator row, or one for a wait reached from the start event; a departure is a row of the nearest logged element after it. A loop that passed once is still parked on its second arrival, a way in with no row that does not start at the start event names nothing, and a failed read keeps the status with a note. A parallel join after the wait counts as a departure: it writes no row until every branch into it has arrived (measured on ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, CrtProcessBuilder 1.6.6.280). With no join row the wait is named only when every other branch into the join has already arrived; while one has not (an open user task, another message wait), the join may be waiting on it, and the wait is named in a warning instead. A next element another flow also reaches and that logs whenever any flow passes it (a plain step, an exclusive or inclusive merge) proves no departure: its rows only bound the departures, so fewer rows than arrivals still name the wait and as many name it in a warning as one the run may be parked on; a process with a message wait under a response deadline ends its wait 6 s earlier (3 s for the last poll's overrun, 3 s for the read; the worst-case last poll still leaves the read about 3 s), and a read skipped for time or at its row cap is said in a warning | `ProcessRunMonitorTests`, `RunProcessToolTests` |
| TC-U-24 | retest round (5d): a process write refused with `signal-throw-confirmation-required` or `running-instances-confirmation-required`, answered 2xx to the one write sent once and naming no saved schema, reports `diagnostic.side-effect: none` with advice to do what the refusal asks, on create, modify and modify-as-new-version; a refusal naming a schema, with another or no code, in an undeclared capture, after a re-send or redirect, or with a non-2xx status is recorded with `unknown`; on modify and as-new-version a refusal with another or no code, or one naming a saved schema or a version, records no site response; a version refused before the save says its operations ran on a discarded in-memory copy, so nothing was saved and no version exists | `SiteResponseCaptureTests`, `CreateBusinessProcessServiceTests`, `ModifyBusinessProcessServiceTests`, `ModifyProcessAsNewVersionServiceTests`, `ModifyBusinessProcessToolTests`, `ModifyProcessAsNewVersionToolTests` |
| TC-U-25 | retest round (custom-signal start): the create prompt says a start on a custom signal (a signal with a name, not a record event) is not buildable and offers a record `signalStart` or a plain start followed by a `signalWait` with that name | `CreateBusinessProcessToolTests` |
| TC-U-26 | 1.6.6.287 retest: a `signal` block (signalStart element or `setSignal`) carrying a custom-signal key (`name`, `signalName`, `customSignal`, `message`, ... in any case) is refused before sending with the package's not-buildable sentence, once per block, not as an unknown key | `ProcessBlockKeyCheckTests.Check_Should_RefuseACustomSignalStart_AsNotBuildable`, `..._RefuseACustomSignalInSetSignal_AsNotBuildable`, `..._RefuseACustomSignalStartOnce_WhenSeveralKeysNameIt` |
| TC-U-27 | 1.6.6.287 retest (7a, 7c): resolve-only with an unconfirmed `signalThrow` says the write will ask for the throw confirmation, and with or without one that the package checks only the real call and can still refuse it; as-new-version says its operations ran on a discarded in-memory copy only when an operation or the pre-save check refused and no version is named, and stays neutral after a failed save | `CreateBusinessProcessCommandTests.Execute_ResolveOnly_ShouldNameTheThrowQuestion_OnlyWhenItIsStillOpen`, `ModifyProcessAsNewVersionServiceTests` applied-count cases, `ProcessWriteConsentTests` |

## Integration (clio.mcp.e2e, category `McpE2E.ProcessDesigner`)

Class `IntermediateEventsToolE2ETests`, `[NonParallelizable]`, strictly sequential schema writes. Every case builds
its own `UsrClioBpIev<Case>E2e<guid>` processes and deletes them in `finally`; it skips with an explicit reason when
the stand's CrtProcessBuilder is behind the floor. The run cases compile only through
`ProcessPublishE2ESupport.RunCompilingWhenRequiredAsync`, use short waits, cancel and delete in `finally`, and report
the job state when they time out.

| ID | What |
|---|---|
| TC-I-01 | create start -> `timerWait` 1 hour -> end; describe reports `buildType` and the block |
| TC-I-02 | create start -> `signalWait` record (Contact modified, a tracked column, `recordId` from a parameter) -> end, and a custom-mode wait; describe round trip |
| TC-I-03 | create start -> `signalThrow` (unique name) -> end; describe block; the environment-wide notice is present; from the confirmations round the create sends `confirm-signal-throw`, without which 1.6.6.279 refuses it. Passed in the full run on ifw01-8383, 2026-12-18 |
| TC-I-04 | modify: insert a `timerWait` between two existing elements with the four-op recipe; describe order |
| TC-I-05 | modify: `setElement` changes the wait and switches a signal mode; `setFilter` on the record wait; UId and name kept |
| TC-I-06 | refusals, nothing saved: missing block, `0` seconds, `months`, blank or quoted name, record mode without `recordId`, `useBackgroundMode: false` on `timerWait`, `useBackgroundMode: true` on `signalThrow`, `recordId` sent as a string, a message start without its block (the type is buildable since ENG-92720), a `messageWait` with no incoming flow (on create the build's reachability check refuses it first; the V16 refusal itself is reached by a modify that removes the only flow into a wait) |
| TC-I-07 | validate-process-graph classifies the tokens as intermediate; no UNKNOWN |
| TC-I-08 | run, gated: a 20-second `timerWait` parks and completes after the wait plus scheduler lag |
| TC-I-09 | run, gated: B waits on a custom signal, A throws it; B completes |
| TC-I-10 | run, gated: parallel split -> `messageThrow "X"` on one branch, `messageWait "X"` first on the other -> join -> end; the instance completes, and a lone `messageWait` draws the pairing notice at build |
| TC-I-11 | round 2: `setElement` renames a `timerWait` caption in place (trimmed; name and UId kept); the same caption beside a block change is no change; an empty caption and one made only of unstorable characters are refused with the package texts |
| TC-I-12 | round 2, opt-in (`McpE2E:Sandbox:EventSubProcessProcessCode`): describe of a designer-built process with an event sub-process reports `eventSubProcess` - a message start naming its message, inner flows by nested name, each with its `kind` and `branchesOnActivityResult` - and no top-level flow touches a nested element. Read-only. TC-I-12 run against UsrIevQaEspFixture on ifw01-8383 (2026-12-18, passed) |
| TC-I-13 | round 5: create with an empty `timerWait` builds a timer with no wait of its own and says so in a notice; describe reads it back as `{}`, and replaying that block with `setElement` changes nothing (UId kept); the same empty block on a timer with a wait is refused naming the element, and the wait stays |
| TC-I-14 | QA round, run, gated: the terminate-shaped message hand-over - split -> `messageThrow "X"` -> its own end (a terminate) on one branch, `messageWait "X"` -> a formula step -> end on the other - completes, the split has a completed log row (positive control) and the step after the wait has none: the terminate ends the run first; the build warns about a terminate end before any parallel join that ends the WHOLE run, naming the throw and the wait. Passed on ifw01-8383 (.NET 8, MSSQL), 2026-12-18. The positive control is the split: the platform logs no row for a message throw or wait |
| TC-I-15 | QA round, run, gated: the same hand-over with both branches led into a parallel join completes, and the join (which the throw's branch reaches) and the step after the wait have completed log rows; the build draws no terminate warning. Passed on ifw01-8383 (.NET 8, MSSQL), 2026-12-18 |
| TC-I-16 | QA round (D10), run, gated: a run parked on a lone `messageWait` answers `running` with that wait in `waitingOn`, typed as a message wait. Passed on ifw01-8383 (.NET 8, MSSQL), 2026-12-18 |
| TC-I-17 | QA round (confirmations): a create with a `signalThrow` and no `confirm-signal-throw` is refused with `errorCode` `signal-throw-confirmation-required` and saves nothing; with the flag it builds; a caption edit and a snapshot version need no flag; renaming the signal is refused without it and lands with it, in place and through `modify-business-process-as-new-version` (a refused version saves no version and leaves the source as it was; the version part: Passed on ifw01-8383 (.NET 8.0.34, MSSQL, core 10.1.38.0) with 1.6.6.281 at 240a992ec, 2026-12-18). `messageThrow` needing no flag is TC-I-10. Passed on ifw01-8383 (.NET 8, MSSQL) with 1.6.6.279, 2026-12-18. The full `IntermediateEventsToolE2ETests` run on ifw01-8383 against 35e51ebb5 with CrtProcessBuilder 1.6.6.279: 29 passed, 1 skipped (TC-I-12, no fixture), 0 failed. |
| TC-I-18 | QA round (confirmations), run, gated: removing a `timerWait` a run is parked on is refused with `errorCode` `running-instances-confirmation-required` and saves nothing; with `confirm-running-instances` it lands. Passed on ifw01-8383 (.NET 8, MSSQL) with 1.6.6.279, 2026-12-18 (the refusal named "1 run(s) stopped at it" and "1 run(s) of this process version are still running") |
| TC-I-19 | QA round (D10), run, gated: a run parked on a never-released `messageWait` that leads straight into a parallel join, which the other branch's formula step has reached, answers `running` with the wait in `waitingOn` and no 'may be parked' warning; the step has a completed row (positive control) and the join has none: a parallel join writes no row until every branch into it has arrived (measured on ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, CrtProcessBuilder 1.6.6.280, in the first version of this case, which expected the opposite). The flipped case: Passed on ifw01-8383 (.NET 8.0.34, MSSQL, core 10.1.38.0) with 1.6.6.281 at 240a992ec, 2026-12-18 |
| TC-I-20 | QA round (D10), run, gated: a run parked on a never-released `messageWait` whose way out is a plain formula step the other branch also flows into and has passed (the run is then parked on a one-day `timerWait`) answers `running` without the message wait in `waitingOn`, and a warning names it as one the run may be parked on; the shared step has a completed row (positive control). Passed on ifw01-8383 (.NET 8.0.34, MSSQL, core 10.1.38.0) with 1.6.6.281 at 240a992ec, 2026-12-18 |
| TC-I-21 | final review, run, gated: split -> (`messageWait "X"` -> join) + (`messageThrow "X"` -> join) -> join -> a one-day `timerWait`: the throw releases the wait in the same run, the join has a completed row (positive control), and the run answers `running` with the timer in `waitingOn`, not the wait, and no 'may be parked' warning. TC-I-16, TC-I-18, TC-I-19, TC-I-20 and TC-I-21 cancel the run they leave parked (ProcessEngineService CancelExecution through `call-service`) and assert its SysProcessLog status turns cancelled, instead of relying on the process delete. Passed on ifw01-8383 (.NET 8, MSSQL) with 1.6.6.283 and 1.6.6.284, 2026-12-18 |
| TC-I-22 | retest round (D-A1), run, gated: split -> (`messageWait "X"` -> a formula step -> its own end) + (inner split -> (a formula step) + (`messageThrow "X"`) -> inner join -> end, the formula step's flow first): the build warns that the throw can reach a terminate before the waiting branch's join, naming the throw and the wait, because the inner join is not one the waiting branch reaches; the run completes. The step after the wait is NOT asserted either way: on sae-16456824 (1.6.6.287, .NET Framework, MSSQL, core 10.3.1502.0) it ran with both flow orders out of the inner split (throw first, clio b3d50968c, 3 of 3; inner step first, clio ed092d850), while QA saw it not run on their stand in a shape we do not know - the terminate CAN end the run before the waiting branch's later steps, not always, and the order is not shown to decide it. The inner step's flow is kept first. Ignored on a stand below CrtProcessBuilder 1.6.6.287. TC-I-17 and TC-I-18 now also assert that each confirmation refusal reports a 2xx `site-response` and `diagnostic.side-effect: none` |

**Run with CrtProcessBuilder 1.6.6.284** (ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, archive sha 8f3f32d3,
SysPackage 1.6.6.284, clio bc7cda883, 2026-12-18, with
`McpE2E__Sandbox__EventSubProcessProcessCode=UsrIevQaEspFixture`, no other run on the stand): `IntermediateEventsToolE2ETests`
in full, 33 total, 33 passed, 0 skipped, 0 failed, in 6m46s. This is the current stand evidence for the shipped archive.

**Run with CrtProcessBuilder 1.6.6.283** (ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, archive sha 12613ce8,
SysPackage 1.6.6.283, clio b42731ab7, 2026-12-18, with
`McpE2E__Sandbox__EventSubProcessProcessCode=UsrIevQaEspFixture`): `IntermediateEventsToolE2ETests` in full, 33 total,
33 passed, 0 skipped, 0 failed, in 6m37s, including TC-I-21 and the explicit cancels of parked runs. Superseded by the
1.6.6.284 run.

**Run with CrtProcessBuilder 1.6.6.282** (ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, archive sha c062f7bd,
SysPackage 1.6.6.282, clio 1fc8506af, 2026-12-18, with
`McpE2E__Sandbox__EventSubProcessProcessCode=UsrIevQaEspFixture`): `IntermediateEventsToolE2ETests` in full, 32 total,
32 passed, 0 skipped, 0 failed, in 6m44s. Superseded by the 1.6.6.283 run.

**Run with CrtProcessBuilder 1.6.6.281** (ifw01-8383, .NET 8.0.34, MSSQL, core 10.1.38.0, archive sha 6dd7ea1d,
clio 240a992ec, 2026-12-18, with `McpE2E__Sandbox__EventSubProcessProcessCode=UsrIevQaEspFixture`):
`IntermediateEventsToolE2ETests` in full, 32 total, 32 passed, 0 skipped, 0 failed. That covers the flipped TC-I-19,
TC-I-20, the new-version part of TC-I-17 and TC-I-12.

**Run with CrtProcessBuilder 1.6.6.280** (ifw01-8383, clio 793b83cdc, 2026-12-18): `IntermediateEventsToolE2ETests`
in full, 31 tests: 29 passed, 2 failed. TC-I-19 failed because its first version expected a join row; that run
measured that a parallel join writes no row until every branch into it has arrived, and the case was then flipped.
TC-I-17 failed once on a platform FK error on `dbo.ConfActivityLog` and passed twice when re-run alone: a stand
flake, not a change. TC-I-12 run against UsrIevQaEspFixture on ifw01-8383, and it passed.

## Manual QA

TC-01 to TC-16 of the ticket run on a writable NF stand (and the timer and custom-signal cases on a .NET 10 stand)
with disposable processes; they are posted to Jira after the owner approves them.
