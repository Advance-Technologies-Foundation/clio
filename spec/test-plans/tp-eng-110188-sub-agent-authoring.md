# Test plan: create and change a Creatio.ai Sub-agent (ENG-110188)

**Spec**: [spec-eng-110188-sub-agent-authoring.md](../prd/spec-eng-110188-sub-agent-authoring.md)
**ADR**: [adr-eng-110188-sub-agent-authoring.md](../adr/adr-eng-110188-sub-agent-authoring.md)

## Unit (clio.tests)

Run: `dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=McpServer|Module=Command|Module=Common)"`

| ID | What | Test |
|---|---|---|
| TC-U-01 | Missing package, caption, prompt, description refused together, no designer call | `SubAgentDesignerTests.Create_Should_Refuse_Missing_Fields_Before_Any_Designer_Call` |
| TC-U-02 | Code without the prefix (case-sensitive) refused | `SubAgentDesignerTests.Create_Should_Refuse_Code_Without_The_Prefix` |
| TC-U-03 | Code used by any schema refused, naming it | `SubAgentDesignerTests.Create_Should_Refuse_A_Code_Used_By_Another_Schema` |
| TC-U-04 | Product package refused for a create | `SubAgentDesignerTests.Create_Should_Refuse_A_Package_That_Is_Not_Writable` |
| TC-U-05 | Caption clash in any culture (fallback, trim, case) refused; unlisted Sub-agents ignored; Deactivated skips the check | `SubAgentDesignerTests.Create_Should_Refuse_A_Caption_Another_SubAgent_Shows_In_Any_Culture`, `Create_Should_Allow_A_Caption_Only_Unlisted_SubAgents_Use`, `Create_Should_Skip_The_Caption_Check_For_A_Deactivated_SubAgent` |
| TC-U-06 | Bare Text, collection output, duplicate names refused | `SubAgentDesignerTests.Create_Should_Refuse_Ambiguous_Types_And_Duplicate_Names` |
| TC-U-07 | Create saves a Workflows Skill with the values and answers the read-back | `SubAgentDesignerTests.Create_Should_Save_A_Workflows_SubAgent_And_Answer_The_Read_Back` |
| TC-U-08 | Broken element list reported | `SubAgentDesignerTests.Create_Should_Report_A_Broken_Element_List` |
| TC-U-09 | In development saved with the notice when the operation is absent | `SubAgentDesignerTests.Create_Should_Save_In_Development_With_A_Notice_When_The_Operation_Is_Missing` |
| TC-U-10 | In development notice when the user lacks the operation | `SubAgentDesignerTests.Create_Should_Notice_A_Missing_Develop_Right` |
| TC-U-11 | Bounded read-back retry with fallback | `SubAgentDesignerTests.Create_Should_Retry_The_Read_Back` |
| TC-U-12 | Concurrent create reported, not overwritten | `SubAgentDesignerTests.Create_Should_Name_A_Concurrent_Create_When_The_Save_Fails` |
| TC-U-13 | Modify of a non-Sub-agent / unknown code; nothing to change; Prompt agents refused | `SubAgentDesignerTests.Modify_Should_Refuse_A_Code_That_Is_Not_A_SubAgent`, `Modify_Should_Refuse_Nothing_To_Change`, `Modify_Should_Refuse_A_Prompt_Agents_SubAgent` |
| TC-U-14 | Modify keeps every member not sent; caption overlays one culture | `SubAgentDesignerTests.Modify_Should_Change_Only_The_Fields_Sent`, `Modify_Should_Overlay_The_Caption_In_One_Culture` |
| TC-U-15 | Parameters merged by name; stored Text kept; new parameter needs a type; callers listed | `SubAgentDesignerTests.Modify_Should_Merge_Parameters_By_Name` |
| TC-U-16 | Deactivation lists callers | `SubAgentDesignerTests.Modify_Should_List_Callers_When_Deactivated` |
| TC-U-17 | A writable Sub-agent cannot move package | `SubAgentDesignerTests.Modify_Should_Refuse_Another_Package_For_A_Writable_SubAgent` |
| TC-U-18 | Product Sub-agent needs package-name before GetSchema | `SubAgentDesignerTests.Modify_Should_Require_A_Package_For_A_Product_SubAgent` |
| TC-U-19 | Product change saves a replacement, reports dependency and callers | `SubAgentDesignerTests.Modify_Should_Save_A_Replacement_Of_A_Product_SubAgent` |
| TC-U-20 | Existing replacement updated in place | `SubAgentDesignerTests.Modify_Should_Update_An_Existing_Replacement_In_Place` |
| TC-U-21 | Caller matcher reads the intent constant; fail-closed on unreadable metadata | `SubAgentCallerFinderTests.ReferencesIn_Should_Read_The_Intent_Constant_Of_Each_Element`, `ReferencesIn_Should_Fail_Closed` |
| TC-U-22 | Cache reuse by checksum, per-process reads, version/writable flags | `SubAgentCallerFinderTests.FindCallers_Should_Read_Only_Changed_Processes` |
| TC-U-23 | Full paged scan when many changed; cache round-trip | `SubAgentCallerFinderTests.FindCallers_Should_Scan_All_Pages_When_Many_Changed`, `Cache_Should_Round_Trip_And_Ignore_A_Corrupt_File` |
| TC-U-24 | Shared metadata scan paging, unreadable metadata | `ProcessMetadataScanTests.*` |
| TC-U-25 | Page type resolution and refusals | `SubAgentDataTypesTests.*` |
| TC-U-26 | MCP tools: environment resolution, canonical-argument hints, failure envelope, contracts | `SubAgentToolsTests.*` |
| TC-U-27 | CLI adapters: option and JSON mapping, exit codes | `SubAgentCommandsTests.*` |
| TC-U-28 | Routes on both runtimes; index budget | `ServiceUrlBuilderTests` (CopilotIntent cases), `ToolContractPayloadBudgetTests` |
| TC-U-29 | A culture that is not active refused before any write; culture spelled canonically | `SubAgentDesignerTests.Create_Should_Refuse_A_Culture_That_Is_Not_Active`, `Create_Should_Write_The_Canonical_Culture_Name` |
| TC-U-30 | A step after the save that fails is a notice, never a failed answer; callers unknown, not none | `SubAgentDesignerTests.Create_Should_Keep_Success_When_A_Step_After_The_Save_Fails`, `Modify_Should_Report_Unknown_Callers_When_The_Scan_Fails` |
| TC-U-31 | A lost save answer: stored Sub-agent is a success, otherwise the outcome is unknown | `SubAgentDesignerTests.Create_Should_Accept_A_Lost_Answer_When_The_SubAgent_Is_Stored`, `Create_Should_Report_An_Unknown_Outcome_When_The_Answer_Is_Lost` |
| TC-U-32 | A designer read that opens no new replacement is refused before the save | `SubAgentDesignerTests.Modify_Should_Refuse_A_Replacement_The_Designer_Did_Not_Open` |
| TC-U-33 | An unreadable stored type is not kept as an empty type | `SubAgentDesignerTests.Modify_Should_Refuse_Keeping_A_Type_That_Cannot_Be_Read` |
| TC-U-34 | Replacements in other packages: callers included, notice | `SubAgentDesignerTests.Modify_Should_Include_Replacements_In_Other_Packages` |
| TC-U-35 | A listed process the scan did not return is a possible caller | `SubAgentCallerFinderTests.FindCallers_Should_List_A_Process_The_Read_Did_Not_Return` |
| TC-U-36 | The site default culture is read once for data binding and Sub-agents | `DataBindingDbLocalizerTests.Validate_Should_*Default_Culture*` (through `PrimaryCultureReader`) |
| TC-U-37 | get-sub-agent reads one Sub-agent whole: prompt, description, writable, typed inputs and outputs | `SubAgentReaderTests.Get_Should_Read_One_SubAgent_With_Prompt_And_Parameters` |
| TC-U-38 | A product Sub-agent reads as not writable, with its replacements and the values in effect | `SubAgentReaderTests.Get_Should_Report_A_Product_SubAgent_And_Its_Replacements` |
| TC-U-39 | A code that is another schema, none, or a Prompt agents Sub-agent is refused; a code with a filter is refused before any read | `SubAgentReaderTests.Get_Should_Refuse_A_Code_That_Is_Not_A_Workflows_SubAgent`, `Get_Should_Refuse_A_Code_With_A_Filter` |
| TC-U-40 | The list: Workflows only, sorted, replaced-in packages, no parameter reads; search (any culture), package and status filters; unknown status refused | `SubAgentReaderTests.Get_Should_List_Workflows_SubAgents`, `Get_Should_Filter_The_List`, `Get_Should_Refuse_An_Unknown_Status` |
| TC-U-41 | get-sub-agent CLI and MCP tool: mapping, refusals, redacted failures, curated contract, long tail, read-only baseline | `SubAgentCommandsTests.GetSubAgent_*`, `SubAgentToolsTests.GetSubAgent_*`, `SubAgentToolsTests.ToolContract_Should_Describe_GetSubAgent`, `McpProfileGatingTests`, `DurableInvocationGateCompletenessTests` |
| TC-U-42 | An invalid code (`%`, `_`, over 41 characters) is refused before the LIKE read of `SysSchema` | `SubAgentReaderTests.Get_Should_Refuse_An_Invalid_Code_Before_Reading` |
| TC-U-43 | The CopilotIntent row is matched by `Id` even when the entity drops the filter; a missing row and replacements without a root are refused with what they are; a listed Sub-agent without a root is not writable | `SubAgentReaderTests.Get_Should_Take_The_Row_Of_The_SubAgent_When_The_Id_Filter_Is_Dropped`, `Get_Should_Refuse_When_The_Intent_Row_Is_Missing`, `Get_Should_Name_Replacements_Without_A_Root`, `Get_Should_List_A_SubAgent_Without_A_Root_As_Not_Writable` |
| TC-U-44 | The MCP list is cut to the inline reply budget with a notice; a list that fits and one Sub-agent are not cut | `SubAgentToolsTests.GetSubAgent_Should_Cut_A_List_Over_The_Reply_Budget`, `GetSubAgent_Should_Not_Cut_A_Reply_That_Fits` |

## MCP e2e (clio.mcp.e2e, `McpE2E.Sandbox`)

| ID | What | Test |
|---|---|---|
| TC-E-01 | Refusals through clio-run write nothing (bad prefix, bare Text, product package) | `SubAgentToolE2ETests.CreateSubAgent_Should_Refuse_Before_Writing` |
| TC-E-02 | Create, read-back, element list, modify (prompt, inputs), get-sub-agent by code and by caption search, deactivate; cleanup | `SubAgentToolE2ETests.SubAgent_Should_Be_Created_Changed_And_Deactivated` |
| TC-E-03 | get-sub-agent lists (sorted, status filter) and refuses an unknown code and status; writes nothing | `SubAgentToolE2ETests.GetSubAgent_Should_List_And_Refuse` |

## Manual QA

Jira TC-01..TC-05 on the reference stand (TC-04 step 2 expects the save with the notice).
