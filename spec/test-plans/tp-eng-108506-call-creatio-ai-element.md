# Test plan: Call Creatio.ai (Sub-agent) element (ENG-108506), clio side

**Spec**: [spec-eng-108506-call-creatio-ai-element.md](../prd/spec-eng-108506-call-creatio-ai-element.md)
**ADR**: [adr-eng-108506-call-creatio-ai-element.md](../adr/adr-eng-108506-call-creatio-ai-element.md)

The package's own unit tests (resolver, eligibility, parameter sync, retarget guard, status table, files applier,
describe, generic route, designer capture parity) live in the crt-process-builder PR; this plan covers clio.

## Unit (clio.tests)

Run: `dotnet test clio.tests/clio.tests.csproj -f net10.0 --filter "TestCategory=Unit&(Module=McpServer|Module=ProcessModel|Module=Command|Module=Common)"`

| ID | What | Test |
|---|---|---|
| TC-U-01 | `callCreatioAi`, `callcreatioai` and `executeIntentUserTask` resolve to a user task, never UNKNOWN | `ManagerMapResolveDataIdTests.ResolveDataId_ShouldReturnActivityEventType_WhenActivityDataId` |
| TC-U-02 | The block passes the key check on create, addElement and a partial setElement | `ProcessBlockKeyCheckTests.Check_Should_AcceptTheCreatioAiBlock_OnEveryRoute` |
| TC-U-03 | An unknown block key is refused with the path, the accepted keys and the `skill`/`intent`/`attachments`/case pointer | `ProcessBlockKeyCheckTests.Check_Should_RefuseAnUnknownCreatioAiKey_NamingItsPathAndPointer` |
| TC-U-04 | A `files` value that is not a list of entry objects is refused before sending | `ProcessBlockKeyCheckTests.Check_Should_RefuseAWrongCreatioAiFilesShape_BeforeSending` |
| TC-U-05 | A described block replays: the Sub-agent identity, `found`, `selectable`, `inputs`, `outputs`, `results`, `inSync`, `drift`, `foreign` and the files read-backs are tolerated | `ProcessBlockKeyCheckTests.Check_Should_TolerateTheReadBackFields_OfADescribedCreatioAiBlock` |
| TC-U-06 | Describe reads `creatioAi`, keeps unknown members in the bag, leaves it null when absent | `ServerProcessDescriberTests.Describe_ShouldReadTheCreatioAiMember_WhenServerReportsIt`, `Describe_ShouldKeepUnknownCreatioAiMembers_InTheBag`, `Describe_ShouldLeaveTheCreatioAiMemberNull_WhenServerOmitsIt` |
| TC-U-07 | The key sets equal the bundled contracts; read-backs are describe-only members; the create call shape names `creatioAi (callCreatioAi)` | `ProcessBlockKeyCheckTests.KeySets_Should_EqualTheMembersOfTheBundledServerContracts`, `ReadBackFields_Should_BeDescribeOnlyMembers`, `ToolContractShortFormTests.CreateCallShape_Should_NameExactlyTheMembersOfTheBundledServerContract` |
| TC-U-08 | create contract and prompt: type, block, guide pointer, floor clause, status-branch sentence | `CreateBusinessProcessToolTests.CreateBusinessProcessTool_ShouldOfferTheCallCreatioAiElementAndRouteToItsGuide` |
| TC-U-09 | modify contract and prompt: addElement/setElement lists, generic-route refusal, setElement rules, pointer; modify-as-new-version floor | `ModifyBusinessProcessToolTests.ModifyBusinessProcess_Description_ShouldOfferTheCreatioAiBlockAndItsSetElementRules`, `ModifyProcessAsNewVersionToolTests` |
| TC-U-10 | describe contract and prompt: read-back clause and describe-only members | `DescribeProcessToolTests.DescribeProcess_ShouldDocumentTheCreatioAiBlock_WhenToolContractIsRead` |
| TC-U-11 | list-user-tasks contract and prompt refuse the task on the generic route | `ListUserTasksToolTests.ListUserTasks_Description_ShouldRefuseTheExecuteIntentTaskOnTheGenericRoute` |
| TC-U-12 | validate-process-graph names the element as buildable | `ValidateProcessGraphToolTests` |
| TC-U-13 | The guidance pointer names a published, ungated guide | `UngatedMcpTools_ShouldNameOnlyUngatedGuidance_WhenDirectingAgentsToRead` (green after the re-pin) |
| TC-U-14 | Per-contract ceiling and wire bundle hold, no ceiling raise | `ToolContractPayloadBudgetTests` |
| TC-U-15 | Floor literals name the cut on create, modify and modify-as-new-version | `ProcessDesignerRequiresPackageAttributeTests` |
| TC-U-16 | Archive pins (SHA, version, stamps, producing commit, security counts); no CRLF entry | `BundledProcessBuilderPackageTests` |
| TC-U-17 | The bundled archive declares every creatioAi wire name clio sends or reads and the build token | `BundledProcessBuilderPackageTests.BundledArchive_ShouldDeclareTheCallCreatioAiWireNamesClioReads` |
| TC-U-18 | `curated-knowledge-names.json` names `process-call-creatio-ai` at the knowledge generation that publishes it | `WorkspaceTemplateGuidanceDriftTests`, TC-U-13 |

## Integration (clio.mcp.e2e, category `McpE2E.ProcessDesigner`)

Class `CallCreatioAiElementToolE2ETests`; TC-I-07 in `ListUserTasksToolE2ETests` (hermetic). Every stand case skips
with an explicit reason on a stand without CrtCopilot (`ExecuteIntentUserTask`). The Sub-agents the cases call are
their own fixtures, created through the Creatio.ai designer service on first use and reused afterwards
(`CallCreatioAiSubAgentFixtures`):
`UsrClioE2eSubAgentRecords` (Workflows, Active, a collection and a text input), `UsrClioE2eSubAgentAddress`
(Workflows, Active, with outputs, for TC-I-04), `UsrClioE2eSubAgentChat` (Prompt agents, Deactivated so the chat never
offers it, for TC-I-02), `UsrClioE2eSubAgentOff` (Workflows, Deactivated, for TC-I-02),
`UsrClioE2eSubAgentRecordsTwin` (Workflows, Deactivated, the records fixture's caption, for TC-I-12) and
`UsrClioE2eSubAgentDev` (Workflows, In development, for TC-I-13); no product Sub-agent package is needed. A fixture's
type, Where to use, status, en-US caption and parameters are compared on every run and re-saved when they differ. A failed create or re-save is checked again before the case fails (a concurrent run may have done it), and
a fixture that can be neither created nor re-saved fails the case with the designer method and its answer. Every case
builds its own processes and removes them in `finally`; the fixture Sub-agents are kept. Strictly sequential.

| ID | What |
|---|---|
| TC-I-01 | Read data collection -> callCreatioAi with the collection and a text input mapped -> conditional flow on `ExecutedSuccessfully` to a Formula reading the element's `ResponseText`, and a default flow; describe reads the block and the Formula's reference to the output; replaying the described block changes nothing |
| TC-I-02 | An unknown Sub-agent (candidates listed, the closest names first: `UsrClioE2eNoSuchRecordsAgent` lists the records fixture first), a Prompt-agents skill (refused as "Where to use is Prompt agents (chat only)", among the failing conditions) and a deactivated Workflows-mode Sub-agent (inactive) are refused; nothing created |
| TC-I-03 | Collection mapping refusals; nothing created |
| TC-I-04 | Retarget guard (a reader of a removed parameter; the refusal names only the read output), same-agent no-op, `resync: true`; a retarget whose removed outputs nobody reads reports the switch notice (removed parameters, the lost FullAddress mapping, the new inputs to map); describe round trip |
| TC-I-05 | validate-process-graph accepts the described graph, no UNKNOWN for `callcreatioai` |
| TC-I-06 | `setFlowResults` by code and by en-US alias; describe returns codes; a code outside the 8 is refused |
| TC-I-07 | list-user-tasks description refuses `ExecuteIntentUserTask` on the generic route (hermetic) |
| TC-I-08 | Designer parity on the read-only fixture `UsrCallCreatioAiDesignerFixture` (skipped where absent) |
| TC-I-09 | Run case under `McpE2E:AllowDestructiveMcpTests`: the element completes on a success or a failure branch; skipped when it stays waiting (no AI service) |
| TC-I-10 | `files` from a Process file output and a File process parameter; describe shows `Files1` and `Files2`; re-sync keeps them; a `value` entry is refused |
| TC-I-11 | modify-business-process-as-new-version with a `setElement` that sends the described `creatioAi` block back: the version is saved in Custom and its element describes back with the same block |
| TC-I-12 | A caption shared by the records fixture and its deactivated twin selects the one callable Sub-agent (CrtProcessBuilder 1.6.6.270+), with a notice naming its code (1.6.6.272+) |
| TC-I-13 | The In-development fixture: where the site has no `CanDevelopAISkills` operation (no `SysAdminOperation` row) the build is refused saying so; where it has one, the build is refused saying the user lacks it, or lands with the In-development notice; nothing created on a refusal (1.6.6.270+) |

## Manual QA

TC-01 to TC-13 of the ticket run on an NF stand and a .NET 10 stand with disposable Sub-agents and a disposable
package; they are posted to Jira after the owner approves them.
