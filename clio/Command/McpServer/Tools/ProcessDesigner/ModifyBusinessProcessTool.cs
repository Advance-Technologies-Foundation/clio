using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using ModelContextProtocol.Server;
using System.Collections.Generic;
using System.Text.Json;

namespace Clio.Command.McpServer.Tools.ProcessDesigner;

/// <summary>
/// MCP tool that edits an existing business process on a Creatio environment by applying a list of operations.
/// </summary>
public class ModifyBusinessProcessTool(
	ModifyBusinessProcessCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) : BaseTool<ModifyBusinessProcessOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ModifyBusinessProcessToolName = "modify-business-process";

	/// <summary>The canonical field list echoed back when an unknown argument key is refused (ENG-98566).</summary>
	// Lists confirm-layout-change although it is optional, because this hint is what an agent reads to
	// RECOVER from a rejected argument - and the one call that needs recovering is the re-send after a
	// layout refusal the user has already agreed to. An agent that reaches for the server's own wire
	// spelling (confirmLayoutChange) lands in ExtensionData, is told the argument is unknown, and reads
	// here that the flag it needs does not exist - so the consent the user gave cannot be acted on.
	internal const string ValidArgsHint =
		"Valid: environment-name, process-name, process-uid, operations, confirm-layout-change, confirm-signal-throw, "
		+ "confirm-running-instances.";

	/// <summary>
	/// Refusal for a call whose whole argument object is absent (ENG-98566, Sonar S2259).
	/// </summary>
	/// <remarks>
	/// Stays inline rather than moving into the shared helper: it has to run before any field can be read,
	/// and that is what lets the analyser prove no field read is reached with null (csharpsquid:S2259). See
	/// <see cref="McpToolArgumentSupport.BuildUnknownArgumentError"/>.
	/// </remarks>
	internal const string NullArgsError = "args is required: the call carried no argument object. " + ValidArgsHint;

	/// <summary>
	/// Applies an inline JSON operations array to an existing process (identified by name or uid).
	/// </summary>
	/// <param name="args">The tool arguments; see <see cref="ModifyBusinessProcessArgs"/>.</param>
	/// <returns>The command execution result with the edited schema identity in the log output.</returns>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[McpServerTool(Name = ModifyBusinessProcessToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		 OpenWorld = false),
	 // The FIRST sentence is what the get-tool-contract compact index shows as this tool's one-line
	 // purpose, and that index is the only discovery surface a non-resident tool has. Before ENG-96389
	 // this description and create-business-process's opened with the SAME warning sentence, so the two
	 // tools were byte-identical and indistinguishable there. The warning is no less binding for
	 // standing second — an agent reads the full contract before calling. See
	 // docs/knowledge/McpServer/first-sentence-of-a-description-becomes-the-compact-index-purpose.md
	 Description("Edit an EXISTING business process on a Creatio environment by applying an ordered JSON array of operations. "
		 + "Every overwrite is irreversible; read describe's isActiveVersion first. TRUE: it replaces the running "
		 + "graph, so get an explicit yes (the edit request is not one) and offer modify-business-process-as-new-version. "
		 + "FALSE: do not modify it; re-describe by activeVersionSchemaUId, or report the standing and ask "
		 + "(process-modeling owns both branches). "
		 + "BEFORE CALLING with an accessRights block: that block changes who can read, edit or delete LIVE records. Show the user the target object, the record filter deciding WHICH records are affected, and every grantee with its operations and level - calling out level:delegate as onward re-sharing, level:restrict as the platform Deny level, which is DESTRUCTIVE rather than inert: it DOWNGRADES an existing Allow row to Deny, and a fresh insert denies the two operations you did not name. Call out a remove entry as a revoke, and a supplied add/remove as a REPLACEMENT dropping every entry it does not restate - and get an explicit yes; the element has no output parameters. The SAME confirmation is required for a clearFilter on a Change access rights element even with no accessRights block: it acts on EVERY record with record permissions disabled - name the element and object, and get an explicit yes. "
		 + "A timerStart runs unattended: ask the user to confirm its schedule first. "
		 + "A signalThrow reaches other processes: ask the user first. "
		 + "Identify the process by name (schema code) or uid; each operation is an object with an "
		 + "op: addElement (element:{name (the element handle/local code), type, caption, "
		 + "userTaskName?, useBackgroundMode? (element-level; process-element-catalog owns where it acts), "
		 + "email?, approval?, performer? (who performs the task), openEditPage?, preconfiguredPage?, fileProcessing?, webService?, chatMessage?, creatioAi? (each only on "
		 + "its own element type - sendEmail, approval, performTask, openEditPage, preconfiguredPage, fileProcessing, webService, sendChatMessage, callCreatioAi - and the same "
		 + "block as create-business-process; a generic userTask cannot carry either page block, and one naming "
		 + "PreconfiguredPageUserTask, AutoGeneratedPageUserTask, UserQuestionUserTask, ObjectFileProcessingUserTask, ReportFileProcessingUserTask, ProcessFileProcessingUserTask, WebServiceUserTask, SendChatMessageUserTask or ExecuteIntentUserTask is REFUSED), "
		 + "signal? {entity, on:added|modified|deleted, changedColumns?:[<ColumnName>,...]}, timer?, "
		 + "formula?, scriptTask?, timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart?}), "
		 + "removeElement (with elementName = the element's local name or UId), addFlow "
		 + "(with source and target element names, plus an optional kind - sequence (default) | "
		 + "conditional | default - for a conditional one its condition, and an optional label) / "
		 + "removeFlow (with source and target ONLY - it resolves the flow by that pair, so a kind, "
		 + "condition or label echoed from a describe is REFUSED rather than ignored: on a pair "
		 + "joined by two flows, ignoring a kind would remove one you did not name. Strip them "
		 + "first), setFlow (with "
		 + "source, target, kind, condition if conditional, and an optional label: changes an "
		 + "EXISTING flow's kind IN PLACE, "
		 + "keeping its UId and position, which decides branch precedence"
		 + "), setFlowCondition (with source and "
		 + "target naming an EXISTING flow, plus a non-empty condition - and NOT a kind, which it does "
		 + "not read and REFUSES (an echoed kind would be dropped "
		 + "while the edit landed on whichever flow the pair resolves to) - a boolean "
		 + "formula deciding whether "
		 + "the branch is taken; turns that flow into a CONDITIONAL flow in place, keeping its position, which "
		 + "matters because sibling branches off one element are evaluated in the order the flows were added and "
		 + "the FIRST true one is taken. No gateway is needed or created: the platform synthesizes one for a "
		 + "conditional flow whose source is an activity. The condition is validated by the PLATFORM at the "
		 + "pre-save gate, like a mapped expression and by the same rule - it must be a bool (an int is refused: "
		 + "the interpreted engine does not coerce), it must parse, and its macro family must be one a converter "
		 + "resolves. Name a parameter as on create ([#Amount#], [#Read.ResultEntity.Owner#]) or write its UId meta "
		 + "path exactly as the platform does (every segment dot-separated, prefix optional) - any other spelling, "
		 + "or a column the read does not load, is refused. A refusal aborts the whole edit, writes nothing, and names the flow. An empty condition is "
		 + "refused, because the platform stores one as the literal true and the branch becomes always-taken; "
		 + "to CHANGE a condition call setFlowCondition again - it overwrites in place and keeps the flow's "
		 + "position. Do NOT remove the flow and add a plain one to 'clear' a condition: if it was the last "
		 + "conditional flow leaving that element the platform stops synthesizing the gateway and EVERY "
		 + "outgoing flow is then taken - a parallel split that describe reports as kind:'sequence' on both, "
		 + "reading exactly like a cleared condition. To make a branch unconditional set its condition to "
		 + "true. Refused on a default branch, and refused on a flow whose branch the platform decides from "
		 + "the preceding activity's RESULT - describe marks those branchesOnActivityResult:true, and a "
		 + "condition written onto one is stored and never evaluated. ALSO refused whenever the SOURCE "
		 + "enumerates results at all: the designer offers no formula field there, so a condition would run "
		 + "while the card opened empty. The refusal names the deciding activity and what to pass instead), "
		 + "setFlowResults (with source and target naming an EXISTING flow, plus a "
		 + "non-empty results - the RESULTS selecting this branch, by caption, record id or (Approval, callCreatioAi) outcome code, e.g. "
		 + "['Positive'] on an Approval. This is a conditional flow's OTHER predicate slot, not a spelling of "
		 + "setFlowCondition: which slot a connector takes is decided by its SOURCE, not by you. The two are "
		 + "MUTUALLY EXCLUSIVE, asymmetrically: results CLEARS a stored condition; a condition onto a flow "
		 + "already carrying a selection is REFUSED. Refused on a default branch, on a "
		 + "source that enumerates nothing (use condition there), and on an empty results - a selection "
		 + "cannot be CLEARED, because a conditional flow carrying neither is stored as true and always "
		 + "taken; call it again to change which results select the branch. An unknown name is refused "
		 + "WITH the set the element offers, which is the only way to discover them. Prefer declaring it on "
		 + "the build path with flows[].results. get-guidance name=process-branch-conditions routes to the rule's owner "
		 + "and says what to tell the user first), "
		 + "A FLOW 'label' is the text the designer draws ON the connector, and on setFlow its three states "
		 + "are different: OMIT it to keep the label it has (designer-authored "
		 + "conditional flows usually carry one); pass an EMPTY string to clear it; pass text to replace it. Since 'kind' is mandatory on "
		 + "setFlow, relabelling alone means passing the kind the flow ALREADY has - that is a no-op for the "
		 + "kind and still applies the label. Name the OUTCOME ('Approved', 'User Not Found'), not "
		 + "the condition. describe-business-process reports each flow's 'label', so read before you write: "
		 + "that field is how you learn a designer's label exists at all - but an ABSENT label means either "
		 + "'this flow has none' or 'this environment does not report labels', which are the same bytes, "
		 + "so do not read an unlabelled result as the truth. Needs a CrtProcessBuilder that carries the "
		 + "flow label - one PREDATING it discards the field silently, so clio reads the flows back "
		 + "and warns when a label you sent is not what is drawn), "
		 + "addParameter (with a parameter: name, type "
		 + "one of Text/Long text/Integer/Float/Money/Boolean/Date/Date-time/Time/Guid/Collection/File/FileCollection - plus Lookup, which is "
		 + "requested through referenceSchema rather than through type; anything else is rejected), "
		 + "direction? (a Collection defaults to Out, a FileCollection to Variable, unless you set one), caption?, description?, optional value (a literal constant, not a formula; refused on a Collection or File), or "
		 + "mergeFrom (omit direction: always Internal), or "
		 + "referenceSchema for a Lookup to an object e.g. City (refused on a DECLARED Collection, ignored on a mirror), or typeFromElement + typeFromElementParameter to "
		 + "copy an element parameter's exact type - mirroring a COLLECTION output (e.g. a "
		 + "readData element's ResultCompositeObjectList) also copies its per-column itemProperties, "
		 + "stamps tag '<element>.<parameter>' and binds the parameter to that output in the same step, exactly as the "
		 + "designer's 'create parameter from element' does; a collection output is REFUSED as a mirror source when it carries NO itemProperties, or when an item carries no column UId in its tag; or itemProperties [{name, type, direction?, caption?, description?, referenceSchema?, itemProperties?}] to declare the columns of a Collection (each Variable unless set; one nested Collection level)), "
		 + "addMapping (with a mapping whose keys are FLAT, not "
		 + "nested under a target object: a target of either targetProcessParameter or elementName + "
		 + "elementParameter, and one source of {sourceElement, sourceElementParameter (+ sourceColumn)} "
		 + "| processParameter | value | expression; parameter-to-parameter mappings require compatible types; "
		 + "an expression is a formula the PLATFORM evaluates, not C#: an interpreter over a "
		 + "flat, case-sensitive name registry - no namespace-qualified names (Math.Round yes, System.Math.Round "
		 + "no), no lambdas, no generics, no 'new'. Helpers live on FormulaUtilities and DateTimeUtilities and "
		 + "get-guidance name=process-formulas owns that list - check it before answering that the platform "
		 + "cannot do something. Date helpers take NO Get prefix: StartOfMonth, not GetStartOfMonth. Also "
		 + "unqualified Math "
		 + "and DateTime, the ordinary operators including the ternary and ??, and [#...#] macros: a parameter "
		 + "meta-path, [#SysVariable.Name#], [#SysSettings.Code#], [#Lookup.{schemaUId}.{recordId}#], "
		 + "[#DateValue.dd.MM.yyyy#] / [#DateTimeValue.dd.MM.yyyy HH:mm#] / [#TimeValue.HH:mm#], "
		 + "[#BooleanValue.True#]. An expression is VALIDATED, by the PLATFORM, at the pre-save gate - so a bad "
		 + "one aborts the whole edit with 'Process validation failed' and nothing is saved, rather than being "
		 + "attributed to the one operation that carried it, which is why such a refusal reports NO "
		 + "failedOperationIndex while one caused by a single operation reports its zero-based index (CrtProcessBuilder 1.6.6.299+: this clio requires 1.6.6.299, for caption, "
		 + "messageStart, creatioAi, timer, setTimer, chatMessage, values, mergeFrom, webService, email.attachments, itemProperties, setTracing, the meta-path checks, sourceColumn, scriptTask, addUsing/removeUsing/setMethods and subProcess.multiInstanceOptions; "
		 + "1.4.0.41 is where the PACKAGE stopped validating formulas itself). It must parse, every parameter "
		 + "reference must resolve in THIS process - a UId meta path exactly as the platform does (every segment "
		 + "dot-separated, prefix optional), on a column the read loads - its result must fit the target parameter's DECLARED type (so a "
		 + "fractional formula into an Integer parameter is refused), and every [#...#] macro family must be one a "
		 + "converter resolves where you used it - an invented family and the real [#ColumnValue...#] and "
		 + "[#SamplingColumnValue...#] are all three refused over a mapping onto a plain process parameter. "
		 + "A refusal always names the parametrized element or the parameter. The character index comes with a "
		 + "PARSE fault only - a syntax error, 'Expression expected', 'No applicable method' - so do not wait "
		 + "for one on a type mismatch ('Cannot convert type X to Y') or an unknown identifier ('Parameter X "
		 + "not found'): both already name what to fix. When the expression IS quoted, it is quoted as the platform's own converter left it - NOT "
		 + "as you wrote it, so do not conclude the wrong formula was validated. A newline is refused with 'Expression contains "
		 + "invalid line break symbol' and quotes the expression as EMPTY; an unresolvable [#...#] parameter "
		 + "reference is not in this family at all - it names the reference and the remedy. Must be "
		 + "one line; "
		 + "a Lookup target's 'value' takes a bare non-empty record Guid - describe "
		 + "reports its resolved NAME "
		 + "as valueDisplay beside the unchanged Guid, and an already-composed [#Lookup...#] macro is also accepted "
		 + "and decoded, so a described value re-submits unchanged; a non-Guid value, Guid.Empty, or a Guid of "
		 + "the WRONG entity (e.g. a role id on the Contact-typed OwnerId - use the element-level 'performer' "
		 + "block for a TEAM) is refused naming why; a schema-registry Lookup (Add/Delete data "
		 + "EntitySchemaId, Modify data EntitySchemaUId) holds the schema UId, never a row Id; only setElement sets "
		 + "or changes that object. "
		 + "get-guidance name=process-parameters owns the full contract, "
		 + "including the same rule for a Lookup parameter's DEFAULT. A targetProcessParameter mapping is a BINDING, "
		 + "read live, not a flow-time assignment: re-mapping overwrites (warned; no removeMapping); signal starts "
		 + "on one object use mergeFrom, other branches a formulaTask each), "
		 + "setParameter (with parameterName = the target parameter by name/UId and parameterUpdate = any of "
		 + "caption/description/code/direction/referenceSchema (re-targets an existing Lookup only)/value/mergeFrom "
		 + "([] unbinds)/typeFromElement "
		 + "+ typeFromElementParameter (a Collection only), updated "
		 + "in place - a data-type change is rejected; on a Collection parameter the mirror pair refreshes its itemProperties "
		 + "from the output it was CREATED from - the designer's Regenerate: the pair must equal the parameter's own tag AND "
		 + "the parameter must still be bound to that output, so a DIFFERENT source, a binding since moved elsewhere, or a "
		 + "bare (untagged) Collection is refused and retargeting is removeParameter + addParameter; the tag and the "
		 + "binding are left untouched), removeParameter (with parameterName; blocked when another "
		 + "parameter, an element mapping, an execution-context parameter or a conditional-flow CONDITION still "
		 + "references it - including from inside a sub-process; the refusal names each site), setFilter (elementName + a filter: {object, logicalOperation:and|or, "
		 + "conditions:[{column (may be a lookup dot-path), comparison:equal|notEqual|greater|less|contains|isNull|..., "
		 + "one of value|values (lookup records; equal/notEqual)|processParameter|elementParameter {elementName, parameter, column?}|expression "
		 + "(bare, no [#...#])|macro "
		 + "(+macroArgument), optional datePart}], groups?} - on a signalStart restricts the "
		 + "record trigger (there its right side must be value/values/macro/datePart only, NOT a parameter reference - the "
		 + "server rejects one); server serializes the platform filter), clearFilter (elementName), setSignal "
		 + "(elementName + a signal:{entity?, on?:added|modified|deleted, changedColumns?:[<ColumnName>,...]} - "
		 + "reconfigures an EXISTING signalStart's record trigger and tracked-change columns in place, preserving the "
		 + "element and its flows; partial update: omit on to keep the current change type, omit entity to keep the "
		 + "current one (retargeting it clears any old-entity filter), omit changedColumns to clear column tracking; "
		 + "changedColumns is valid only for on:modified), setTimer (elementName + timer:{...} - changes a timerStart schedule in "
		 + "place; setElement refuses timer), setElement (elementName + an elementUpdate:"
		 + "{caption?, useBackgroundMode?, readData?, changeData?, addData?, deleteData?, accessRights?, email?, approval?, formula?, scriptTask?, performer?, openEditPage?, preconfiguredPage?, subProcess?, fileProcessing?, webService?, chatMessage?, creatioAi?, timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart? (get-guidance name=process-element-catalog owns the formula block, name=process-sub-process the subProcess block, name=process-files the fileProcessing block, name=process-web-service the webService block, name=process-send-chat-message the chatMessage block, name=process-call-creatio-ai the creatioAi block, name=process-intermediate-events(-details) waits, throws, messageStart)} - changes element-level fields IN PLACE, preserving the element and its "
		 + "flows; only the fields you pass change. readData "
		 + "{source?, mode?:first|collection|count|aggregation, columns?, numberOfRecords? (collection only), "
		 + "sort?:{column, direction?:asc|desc}, "
		 + "aggregation?:{function:sum|avg|min|max, column} (aggregation only, required there)} reconfigures a readData "
		 + "element's data configuration: omitted fields keep their stored value, pass columns:[] to reset to ALL "
		 + "columns (first only). Changing the mode is a real conversion, REFUSED while ANY other parameter still "
		 + "maps from the element (each mode produces a different output parameter); a conversion that proceeds "
		 + "clears the previous mode's parameters and moves the output to the new mode's parameter. Retargeting "
		 + "source is refused the same way and, proceeding, clears columns/sort/filter bound to the old entity - "
		 + "re-supply them (and setFilter) in the same batch. get-guidance name=process-read-data owns the full "
		 + "per-mode transition table (collection's columns/numberOfRecords rules, the output-parameter mapping "
		 + "per mode, and the ResultCompositeObjectList shaping rules), "
		 + "preconfiguredPage {page?, buttons?, dataSources?, performer?, recommendation?} reconfigures a "
		 + "Pre-configured page element: every field is optional here, and OMITTING buttons or dataSources "
		 + "means LEAVE THEM ALONE, never the page has none - with TWO exceptions when page changes TO a Freedom "
		 + "UI page: buttons is REQUIRED (the stored buttons name the previous page's buttons), and dataSources "
		 + "is REQUIRED whenever the element carries data sources of the previous page (the refusal names them; "
		 + "pass [] when the new page has none) - re-read get-process-page-facts for the new page first. Changing "
		 + "page to a Classic UI page is refused outright. On a page change the dataSources you pass are the new "
		 + "page's WHOLE set: undeclared data-source parameters are REMOVED and reported in the warnings, a "
		 + "re-declared one keeps the same parameter, and the removal is refused while another parameter still "
		 + "maps from it (named in the refusal). Strict because a data-source parameter naming a source the "
		 + "CURRENT page does not declare stops the step from ever completing - the page stays open with no "
		 + "error and the instance never leaves 'Running' while describe still says inSync:true. Any setElement touching such an element also "
		 + "re-reads the page and reconciles its parameters (added ones appear, values and mappings survive, "
		 + "a rename keeps its value, a data-type change drops the value and is reported in the warnings). "
		 + "An element on a CLASSIC UI page keeps that page and is limited to the fields both page types "
		 + "share - buttons are refused there. "
		 + "addData {source?, mode?, selection?, values?} reconfigures an Add data element IN PLACE: omitted fields keep their stored value (a supplied values array REPLACES the whole set); a retarget is refused while another parameter still maps from the element or a stored selectionColumn would strand, and clears the stored filter unless it already targets the new object - re-issue setFilter in the same batch; get-guidance name=process-add-data owns the full transition table. "
		+ "changeData {source?, values?} reconfigures a changeData element: omit source to keep the current "
		 + "target object, a supplied values array REPLACES the whole assignment set. Retargeting source to a "
		 + "different object REQUIRES values for the new entity in the same update - the server refuses a "
		 + "values-less retarget, because the cleared element would be silently skipped by the runtime; the same "
		 + "refusal covers a values-less update on an element with no stored values yet, and a retarget is "
		 + "refused while another parameter still maps from the element (the refusal names each dependent). On ANY "
		 + "target change (first configuration included) the stored record filter clears unless it already "
		 + "targets the incoming object - re-issue setFilter when it cleared), "
		 + "deleteData {source?} reconfigures a deleteData element: omit source to keep the current target "
		 + "object. Retargeting source is refused while another parameter still maps from the element, and on ANY "
		 + "target change (first configuration included) the stored record filter clears unless it already targets "
		 + "the incoming object - re-issue setFilter when it cleared, because a deleteData element with no filter "
		 + "deletes nothing and fails at run time - the server WARNS in the response when a retarget cleared it, "
		 + "so treat that warning as an unfinished edit. DESTRUCTIVE, and a retarget is the edit that most needs "
		 + "the ceremony, not less of it: it changes WHICH OBJECT is deleted from AND drops the filter that "
		 + "scoped the old one, so consent given for the previous set does NOT carry. Before retargeting, do "
		 + "what create-business-process requires of a new deleteData element - COUNT what the new filter "
		 + "will match or name why no count is possible, tell the user the OBJECT (as the designer names it, "
		 + "unshortened), the NUMBER and the consequences, and get an explicit yes; get-guidance "
		 + "name=process-delete-data carries the message template and the exchange rules), "
		 + "accessRights {object?, considerTimeInFilter?, add?, remove?} reconfigures a Change access rights element in place - get-guidance name=process-access-rights owns that block in full, including what a supplied collection REPLACES, what a read-back cannot see and the configuration that builds green and changes nothing), "
		 + "email "
		 + "(sendEmail elements only, same block as create-business-process) rewrites the fields you pass: mode, "
		 + "sender, subject, body, template, templateEntity, importance, ignoreErrors, performer replace the current value "
		 + "IN PLACE. SWITCHING the message mode clears what the other mode owns, so describe stays re-appliable: "
		 + "to template it clears Body and a constant Subject not re-sent (get-guidance "
		 + "name=process-send-email-template owns switching). "
		 + "to/cc/bcc recipients MATCH-OR-APPEND: an existing entry (same resolved source AND value) is a no-op, a "
		 + "new address is appended (replace one by addMapping onto its slot, e.g. Recipient1: same kind, or a record id/[#Lookup#] to make it Lookup; no removal). "
		 + "attachments REPLACES the list: to add one, send the described list plus the new one; [] removes them "
		 + "all (read get-guidance name=process-send-email-attachments). "
		 + "Switching mode to auto stops describe reporting a performer, though the element keeps the assignment; "
		 + "switch back to manual to see it again), "
		 + "approval reconfigures an Approval element IN PLACE, same block as create-business-process: omit object "
		 + "to keep the current approval object, omit recordId to keep the current record, omit approver to keep "
		 + "the current approver, and each notification block applies only when present. Supplying approver "
		 + "writes the type, and clears the OTHER BRANCH's field: switching to role blanks the employee, "
		 + "switching away from it blanks the role, so no contradictory leftover survives. A user/manager "
		 + "switch is NOT a replacement: those two share one stored field, so {approver:{type:manager}} "
		 + "with no employee keeps the person already named and means 'their manager approves instead', matching "
		 + "the designer. Retargeting object while the element still carries a record id bound "
		 + "to the PREVIOUS object is REFUSED; pass recordId in the same call. There is no way to switch a "
		 + "notification OFF through this block (supplying one turns it on, and a cleared template is "
		 + "indistinguishable from one never set); disable it through addMapping against the flag parameter instead, "
		 + "performer "
		 + "(performTask elements only: {type:user|manager|role, contact? (user/manager: a bare Contact record "
		 + "Guid, or a formula such as [#SysVariable.CurrentUserContact#]; defaults to the current user), "
		 + "role? (role: a role name or record id; required), showPage?}: WHO PERFORMS the task. "
		 + "role is the honest 'assign to a team': the created Activity carries the role in its own OwnerRole "
		 + "column with an EMPTY owner, every user of the role sees and can take it, and whoever completes it is "
		 + "recorded, so never fake a team by writing a role id into OwnerId. The role is CHECKED TO EXIST on "
		 + "BOTH routes (name or id) against the role set the designer itself offers, so an arbitrary Guid or a "
		 + "USER's SysAdminUnit id is refused instead of becoming an assignment nobody can see. A role NAME that matches MORE THAN ONE role is "
		 + "refused too: a name cannot say which group performs the task, so pass the id; manager resolves the contact's "
		 + "manager AT RUN TIME and raises a process error when the contact's employee record has no manager. "
		 + "showPage omitted defaults to false for manager/role (designer parity: there is no single performer "
		 + "to open the page for); re-applying replaces the choice in place. REFUSED on every other element kind, "
		 + "the retired CallUserTask by name: its runtime IGNORES the assignment, so writing it there would "
		 + "assign nobody silently; model a call as performTask + ActivityCategory instead), "
		 + "openEditPage "
		 + "(Open edit page elements only, same block as create-business-process) reconfigures the element IN "
		 + "PLACE: every omitted field keeps its stored value. A supplied defaultValues array REPLACES the whole "
		 + "set, and [] REMOVES every pre-filled value - the one way to empty that block. An object-bound field "
		 + "(defaultValues, recordId, resultsByColumn) needs NO page here: it resolves against the object the "
		 + "element already STORES. Changing the page to one of ANOTHER OBJECT, and changing the editMode, are "
		 + "DESTRUCTIVE and guarded, mirroring the designer. Both REQUIRE the new mode-specific value in the same "
		 + "update (defaultValues "
		 + "for add, recordId for edit); a refused update leaves the element untouched, and a completed switch "
		 + "CLEARS the branch being left. A page change that also changes the OBJECT is refused while "
		 + "object-bound configuration is stored (the completion conditions and the resultsByColumn column), "
		 + "naming the order to use. The completion mode is validated against the element's STORED filter here, "
		 + "since setElement carries no filter field: set the conditions with setFilter in the same batch or "
		 + "earlier, and going BACK to onSave needs clearFilter first in the same ordered batch. A performer block "
		 + "REPLACES the whole assignment (type, contact/role and showPage together), so pass every part you want "
		 + "kept; omitting the block leaves the stored assignment alone. A logActivity block writes only the parts "
		 + "you pass, and each interval you pass writes BOTH its number and its unit. See get-guidance "
		 + "name=process-modeling for what each of these rules is protecting), "
		 + "setConnections (elementName + connections:[{column, and exactly ONE source of recordId (+optional "
		 + "referenceSchema, which is a CHECK not a source) | processParameter | sourceElement + "
		 + "sourceElementParameter | expression}] - binds the 'Connected to' links of the Activity the "
		 + "element creates, i.e. which records that Activity is attached to. UPSERT keyed on column: the columns "
		 + "you list are set or re-set and every column you do NOT list is left alone, so clearing is only ever "
		 + "explicit. recordId needs NO entity-schema UId - the platform macro is synthesised from the target "
		 + "column's own reference entity, which is the one piece of trivia you cannot guess. For the CURRENT USER "
		 + "send expression with exactly one of THREE system variables, picked by the target column's entity: "
		 + "[#SysVariable.CurrentUserContact#] (a Contact column), [#SysVariable.CurrentUserAccount#] (an Account "
		 + "column), [#SysVariable.CurrentUser#] (a SysAdminUnit/user column) - that is the whole set usable as a "
		 + "connection, so do NOT invent a fourth and do NOT try to look one up (system variables are neither an "
		 + "entity nor an entity schema, so odata-read answers 404 and find-entity-schema answers empty - those "
		 + "tools being right, not the variable being absent). Spell them exactly, because what a wrong name costs "
		 + "depends on the environment's CrtProcessBuilder and BOTH outcomes are bad: a current build refuses it "
		 + "here, naming the valid alternatives; an older one stores it unchecked and the process then fails to "
		 + "COMPILE later, with nothing pointing back at the connection. "
		 + "CurrentUserAccount is data-dependent - it writes EMPTY when the running user's contact has no account, "
		 + "where CurrentUserContact raises an error in the same situation. Supported on SIX user "
		 + "tasks only - performTask (ActivityUserTask), EmailTemplateUserTask, UserQuestionUserTask, "
		 + "OpenEditPageUserTask, AutoGeneratedPageUserTask, PreconfiguredPageUserTask; any other user task, "
		 + "including a custom one, is refused and the refusal lists the supported set. Also refused, each with its "
		 + "own reason: a non-user-task element (it creates no record) or one whose user-task schema does not resolve "
		 + "on the environment; a user task whose runtime never writes connections (Call, Email, SendEmail, ReadData); "
		 + "connections that would not take effect on this element (usually CreateActivity left at its false default "
		 + "- then the refusal quotes the exact operation to prepend; when the element has no CreateActivity parameter "
		 + "at all it says so instead, because addMapping could not create one); a column that is never a connection "
		 + "(ActivityCategory, ShowInScheduler - reason points at addMapping); a column this element cannot carry; a "
		 + "column the host entity does not have at all (that one needs a data-model change); an expression that is "
		 + "not a platform macro at all (it must look like [#...#]; a bare value is refused - use recordId) or is a "
		 + "macro family that cannot hold a record reference; referenceSchema sent without recordId (it only checks "
		 + "the fixed-record source); an invalid recordId; and a "
		 + "processParameter/sourceElement of an incompatible type (same type group, and for a lookup the same "
		 + "reference entity). TWO outcomes SUCCEED with a warning rather than failing: a column that exists but "
		 + "carries no connection-registry row IS written at run time yet stays invisible to the record page's "
		 + "connections detail, Next Steps, email auto-relation rules and quick-add - and normally to the designer "
		 + "too, the client-appended Project column being the one it still shows; and an expression in the "
		 + "[#SysSettings...#] family is accepted unchecked, so a setting that does not hold a record id leaves the "
		 + "column empty at run time), "
		 + "clearConnections (elementName + connections:[{column}] - UNBINDS those columns and leaves the "
		 + "element parameters in place; only column is read and a source is rejected. Idempotent, and it reports "
		 + "which bindings it actually cleared, because describe-business-process "
		 + "does not show a cleared connection). "
		 + "addUsing / removeUsing (using:{namespace, alias?}) and setMethods (methods: C# class members as one "
		 + "string, empty clears): the process-level usings and methods of its scriptTask C#. "
		 + "setTracing (enabled:true|false): process tracing, on the version root; a traced run logs every "
		 + "parameter value (get-guidance name=process-tracing). "
		 + "Operations apply in order; any failure aborts the edit (unless its error says WAS saved). A SUCCESSFUL edit may still "
		 + "report caveats: they arrive as entries with message-type \"Warning\" in execution-log-messages (not "
		 + "in the digest's warnings) - outcomes that APPLIED but are not what you would assume. "
		 + "Some are neutral (a column already unbound), not failures. "
		 + "Read the elements/names with describe-business-process first. May remove elements - destructive. "
		 + "Removals are NOT structurally validated (a broken graph is saved); only add/removeElement, "
		 + "add/removeFlow and setFlow re-lay-out the diagram (1.6.6.125+) - read the 'Modifying an existing "
		 + "process' rules in get-guidance name=process-modeling "
		 + "first. For a setFlowCondition operation or an expression mapping source read get-guidance "
			 + "name=process-formulas - it owns the accepted vocabulary, the reference syntax, what each "
			 + "refusal names, and the length bound. "
			 + "Requires the CrtProcessBuilder package (install-process-builder, after user approval). Unless the edit adds a scriptTask (get-guidance name=process-script-task first), replaces its body, changes a using or the methods, adds or changes an element on a user task whose class is not loaded (an untouched one gives no warning: check classLoaded with get-user-task-signature), or edits a process the runtime does not interpret, the result carries the compile-not-required note: do NOT run compile-creatio or infer a need from a raw VwSysProcess read. Such an edit warns compile-REQUIRED: ask the user, then run the compile-creatio call it names. Either signal covers THIS call only; a compile an earlier save owed stays owed." + McpToolDescriptions.ProcessWriteDigest)]
	public CommandExecutionResult ModifyBusinessProcess(
		[Description("modify-business-process parameters")] [Required] ModifyBusinessProcessArgs args
	) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError(NullArgsError);
		}

		// ENG-103025: an unambiguous synonym of the process identity (processName, code, uid, ...) is read as the
		// canonical argument it names - the same rule describe-business-process follows, minus the value-shape
		// reading of name/process, which never drives a write. An ambiguous one is refused before anything runs.
		ProcessToolArgumentAliases.IdentityResolution identity = ProcessToolArgumentAliases.ResolveWriteTarget(
			args.ExtensionData, args.ProcessName, args.ProcessUid);
		if (identity.Error is not null) {
			return CommandExecutionResult.FromValidationError(identity.Error);
		}
		args = args with {
			ProcessName = identity.ProcessName, ProcessUid = identity.ProcessUid, ExtensionData = identity.Remaining
		};

		// ENG-103025: a refusal for a missing environment, process or operations keeps its text and exit code and
		// gains the required arguments and a minimal valid call after it.
		List<string> missing = [];
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			missing.Add("environment-name");
		}
		if (string.IsNullOrWhiteSpace(args.ProcessName) && string.IsNullOrWhiteSpace(args.ProcessUid)) {
			missing.Add("process-name or process-uid");
		}
		if (McpToolArgumentSupport.IsAbsentJsonDocument(args.Operations)) {
			missing.Add("operations");
		}

		CommandExecutionResult targetError = ProcessTargetArguments.Validate(
			args.ExtensionData, ValidArgsHint, IsTargetSiteMissing(args.EnvironmentName), args.ProcessName, args.ProcessUid);
		if (targetError is not null) {
			return ToolMiniContract.Decorate(targetError, missing, ToolMiniContract.ForModifyBusinessProcess);
		}

		if (!McpToolArgumentSupport.TryReadJsonDocumentArgument(args.Operations, JsonValueKind.Array,
				"operations", out string operationsJson, out CommandExecutionResult? operationsRefusal)) {
			return ToolMiniContract.Decorate(operationsRefusal, missing, ToolMiniContract.ForModifyBusinessProcess);
		}

		ModifyBusinessProcessOptions options = new() {
			Environment = args.EnvironmentName,
			ProcessName = args.ProcessName ?? string.Empty,
			ProcessUid = args.ProcessUid ?? string.Empty,
			OperationsJson = operationsJson,
			ConfirmLayoutChange = args.ConfirmLayoutChange ?? false,
			ConfirmSignalThrow = args.ConfirmSignalThrow == true,
			ConfirmRunningInstances = args.ConfirmRunningInstances == true
		};
		// An edit that leaves no new C# behind, on user tasks whose classes are loaded, needs no compile, and the deterministic post-op note says so
		// (ENG-95706). An edit that adds a script task, replaces its body or changes a using does need one, and so
		// does any edit of a process the runtime does not interpret, which runs its generated class (ENG-94586,
		// CrtProcessBuilder 1.6.6.298): the server then warns "until the configuration is compiled", and the gate
		// drops the note rather than contradict it (ENG-92711). The gate appends, so a command-set note stays.
		// One modify-business-process call sends one write, ModifyProcess: the describe and page reads come before it,
		// and the describe read after it runs only when it succeeded.
		CommandExecutionResult result = InternalExecute<ModifyBusinessProcessCommand>(options, soleWriteCall: true);
		return ProcessToolArgumentAliases.WithWarnings(
			result.ExitCode != 0 ? result : result.WithCompileNotRequiredNote(
				BlockExpectationJson.BringsElementOfType(operationsJson, "userTask")), identity.Warnings);
	}
}

/// <summary>
/// MCP arguments for the <c>modify-business-process</c> tool (kebab-case wire keys, repo convention).
/// Provide exactly one of <c>process-name</c> / <c>process-uid</c>.
/// </summary>
public sealed record ModifyBusinessProcessArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,

	// JsonElement, not string: the array itself is the natural call, and a string holding the same JSON keeps
	// working. McpToolArgumentSupport.TryReadJsonDocumentArgument says why (ENG-100153).
	[property: JsonPropertyName("operations")]
	[property: Description("A JSON array of {op, ...}. A string holding the same JSON is also accepted.")]
	[property: Required]
	JsonElement Operations,

	[property: JsonPropertyName("process-name")]
	[property: Description("Process code (schema Name) to edit.")]
	string? ProcessName = null,

	[property: JsonPropertyName("process-uid")]
	[property: Description("Process schema UId to edit, instead of process-name.")]
	string? ProcessUid = null,

	[property: JsonPropertyName("confirm-layout-change")]
	[property: Description("LEAVE IT OUT: an edit that would RE-DRAW the diagram is refused unapplied; offer modify-business-process-as-new-version first.")]
	bool? ConfirmLayoutChange = null,

	[property: JsonPropertyName("confirm-signal-throw")]
	[property: Description(ProcessWriteConsentDescriptions.SignalThrowDescription)]
	bool? ConfirmSignalThrow = null,

	[property: JsonPropertyName("confirm-running-instances")]
	[property: Description(ProcessWriteConsentDescriptions.RunningInstancesDescription)]
	bool? ConfirmRunningInstances = null) {

	/// <summary>
	/// Overflow bag for top-level keys the SDK could not bind to a declared argument (ENG-98566).
	/// Inspected by the tool so a mis-keyed argument is named back to the caller; a bag that is
	/// never read is the failure mode, not the fix.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
