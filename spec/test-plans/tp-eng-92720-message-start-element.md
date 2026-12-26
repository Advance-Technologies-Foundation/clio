# Test plan: Message start element (ENG-92720), clio side

**Spec**: [spec-eng-92720-message-start-element.md](../prd/spec-eng-92720-message-start-element.md)
**ADR**: [adr-eng-92720-message-start-element.md](../adr/adr-eng-92720-message-start-element.md)

The package's own unit tests (the handler, designer-capture parity, refusals, notices, describe round trips, replacing a
start) live in the crt-process-builder PR; this plan covers clio.

## Unit (clio.tests)

Run per commit: `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=McpServer|Module=ProcessModel|Module=Command|Module=Common)"`.
Before the PR opens and before it is marked ready: `--filter "TestCategory=Unit"` (the change spans more than three
modules).

"Before the archive" marks a case that does not compare clio with the bundled archive. The others land in one commit
with it, because the drift tests are red on either side of the rebundle.

| ID | What | Test | Before the archive |
|---|---|---|---|
| TC-U-01 | `messageStart` and `messagestart` resolve to the message start, role Start; `messageWait` still resolves to the catch message | `ManagerMapResolveDataIdTests` | yes |
| TC-U-02 | The block passes the key check on create, `addElement` and `setElement` | `ProcessBlockKeyCheckTests` | no |
| TC-U-03 | An unknown key, a non-object block and a name sent in `signal` are refused before sending; the last points to the `messageStart` block; `setSignal` stays refused | `ProcessBlockKeyCheckTests` | no |
| TC-U-04 | Describe reads the block, keeps an unknown member in the bag, leaves the member null when absent and forwards the block verbatim; a nested message start keeps a null `buildType` | `ServerProcessDescriberTests` | yes |
| TC-U-05 | The graph validator: message starts only, and message starts beside one simple start, give no R3; a flow into a message start gives R1 | `ProcessGraphValidatorTests` | yes |
| TC-U-06 | A message start, with or without a `buildType`, is NOT a start that begins a run in the parameter-binding warnings; a throw leads to the message start of exactly its name, so a source on either branch of the canonical shape gives no warning, on create and on modify; a wait of the name is reached the same way, and a throw inside an event sub-process counts as sent in every run | `ProcessParameterBindingWarningsTests` | yes |
| TC-U-07 | validate-process-graph names `messageStart` buildable; the not-buildable sentence keeps the inclusive and event-based gateways and boundary events | `ValidateProcessGraphToolTests` | no |
| TC-U-08 | create, modify and describe contracts and prompts: type list, block clauses, floor clause; the prompts say that a message comes from a throw in the same process and starts nothing from outside; the sentence "read-only here" is gone | `CreateBusinessProcessToolTests`, `ModifyBusinessProcessToolTests`, `DescribeProcessToolTests` | no |
| TC-U-09 | Per-contract ceiling and wire bundle hold, no ceiling raise; the create call shape names the block | `ToolContractPayloadBudgetTests`, `ToolContractShortFormTests` | no |
| TC-U-10 | Floor literals name the cut; archive pins (SHA, version, stamps, security counts); the archive declares the token and the block on the element, update and describe contracts | `ProcessDesignerRequiresPackageAttributeTests`, `BundledProcessBuilderPackageTests` | no |
| TC-U-11 | The digest lists a message start in neither `startSignals` nor `startTimers` | `ProcessDigestTests` | yes |
| TC-U-12 | The run refusal of a process with automatic starts only names the message start and says that a message comes only from a throw in the same run; it keeps "automatic" and "has no manual entry point" | `RunProcessToolTests` | yes |

## e2e (clio.mcp.e2e, `MessageStartToolE2ETests`)

Message and start events write no element log row, so the proof of a run is the element AFTER the start.

| ID | Case |
|---|---|
| TC-I-01 | create the canonical shape: start -> `messageThrow "X"` -> step -> join -> end, and `messageStart "X"` -> step -> the same join; describe reads `messagestart`, the block and the flow; the answer carries no notice |
| TC-I-02 | refusals: no block, a blank name, a quoted name, a `signal` block on it, a flow into it; nothing is created |
| TC-I-03 | modify `addElement` + `addFlow` beside the simple start with no throw: the answer says that the start never runs; the old start keeps its UId |
| TC-I-04 | replace a simple, a signal and a timer start by a message start and back: one start of the new kind, one flow; only the first three answers say that no start can begin a run. Also: replace a record signal start whose record id a later element reads |
| TC-I-05 | `setElement` renames the message; a replay of the described block changes nothing; UId and name are kept |
| TC-I-06 | the stored metadata of a built start equals the pinned designer capture |
| TC-I-07 | validate-process-graph accepts `messageStart` |
| TC-I-08 | describe of a designer-drawn event sub-process: its message start has no `buildType` and names its message |
| TC-I-09 | run, gated: the canonical shape completes and the step after the message start has one completed row |
| TC-I-10 | run, gated: a throw of another name; the main step has a row, the step after the message start has none; the run is cancelled and read back as cancelled |
| TC-I-11 | run, gated: a process with only a message start answers `not-started` with "has no manual entry point" |
| TC-I-12 | create a throw that ends before the join, and a parallel gateway right after the message start: each answer carries its notice |

An Ignored case does not count as green.

## Manual QA

The manual cases are posted to Jira after the owner approves them.
