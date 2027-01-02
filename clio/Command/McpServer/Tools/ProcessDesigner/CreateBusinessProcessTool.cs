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
/// MCP tool that builds a business process on a Creatio environment from a declarative JSON descriptor.
/// </summary>
public class CreateBusinessProcessTool(
	CreateBusinessProcessCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) : BaseTool<CreateBusinessProcessOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string CreateBusinessProcessToolName = "create-business-process";

	/// <summary>The canonical field list echoed back when an unknown argument key is refused (ENG-98566).</summary>
	internal const string ValidArgsHint = "Valid: environment-name, package-name, descriptor, resolve-only, confirm-signal-throw.";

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
	/// Builds a business process from an inline JSON descriptor on the specified environment.
	/// </summary>
	/// <param name="args">The tool arguments; see <see cref="CreateBusinessProcessArgs"/>.</param>
	/// <returns>The command execution result with the created schema identity in the log output.</returns>
	[McpServerTool(Name = CreateBusinessProcessToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		 OpenWorld = false),
	 // The FIRST sentence is what the get-tool-contract compact index shows as this tool's one-line
	 // purpose, and that index is the only discovery surface a non-resident tool has. It must therefore
	 // say what the tool DOES; the accessRights warning below is no less binding for standing third,
	 // because an agent reads the full contract before calling. See
	 // docs/knowledge/McpServer/first-sentence-of-a-description-becomes-the-compact-index-purpose.md
	 // The packageName sentence stands second, in the opening a shortened contract keeps; placed inside the
	 // long descriptor sentence it was cut from a default get-tool-contract read.
	 Description("Build a business process on a Creatio environment from a declarative JSON descriptor. "
		 + "Take packageName from get-target-package. "
		 + "A timerStart runs unattended: ask the user to confirm its schedule first. "
		 + "A signalThrow reaches other processes: ask the user first. "
		 + "BEFORE CALLING with an accessRights block: that block changes who can read, edit or delete LIVE records. Show the user the target object, the element record filter that decides WHICH records are affected, and every grantee with its operations and level - calling out level:delegate as onward re-sharing, level:restrict as the platform Deny level, which is DESTRUCTIVE rather than inert: it DOWNGRADES an existing Allow row for that grantee to Deny, and on a fresh insert denies the two operations you did not name, so it deserves the same confirmation as a remove, a remove entry as a revoke, and a supplied add/remove as a REPLACEMENT that drops every entry it does not restate - and get an explicit yes. An ABSENT filter is the WIDE state, not a safe one: the element then applies the change to EVERY record of its object, with record permissions disabled, and nothing warns you. The element has no output parameters, so nothing at run time will report what it did. "
		 + "The descriptor is an object with: name (schema code), caption, packageName, elements[] "
		 + "({name (the element handle/local code), type:startEvent|signalStart|timerStart|messageStart|endEvent|userTask|sendEmail|approval|exclusiveGateway|parallelGateway|formulaTask|"
		 + "openEditPage|preconfiguredPage|subProcess|scriptTask|fileProcessing|webService|sendChatMessage|callCreatioAi|timerWait|signalWait|signalThrow|messageWait|messageThrow (aliases readData/changeData/addData/deleteData/changeAccessRights/performTask), caption, userTaskName?, "
		+ "addData? (addData elements only - CREATES records: {source:<EntityName> (required), mode?:one|selection, selection?:<EntityName> (required in selection mode), values?:[{column, and exactly ONE of value|processParameter|sourceElement+sourceElementParameter(+sourceColumn)|selectionColumn|expression}]} - values may be OMITTED or empty (inserts a row of the target's defaults; a required column left unset WARNS rather than refuses). WHICH selection records qualify is the element's separate filter, over the SELECTION object. ONLY output: the new record's id, on RecordId (NOT listed by describe-business-process - map it by name); get-guidance name=process-add-data owns the block in full), "
		 + "approval? (approval elements only - the designer's Approval element, which requests a visa on a record: "
		 + "{object:<EntityName> (required on a first configuration - the object whose record goes for approval, "
		 + "resolved by NAME server-side), recordId:{exactly ONE of recordId (a fixed record: its GUID, or the "
		 + "[#Lookup...#] macro describe reports, and it MUST be a record of object - a foreign id is refused "
		 + "because the designer renders that field blank and the next human save wipes the element) | "
		 + "processParameter | sourceElement + sourceElementParameter} (required on a first configuration), "
		 + "purpose? (the text shown to the approver; omitting it writes the platform default 'Approval required' ONLY on an element that has none yet - on one that already carries a purpose it is left alone, so a partial update cannot silently replace what the approver reads, which "
		 + "is what the designer itself persists), "
		 + "approver:{type:user|manager|role, employee?:<user name, id or [#SysVariable.CurrentUser#]> (types "
		 + "user and manager only - for manager it names the employee WHOSE manager approves; OMITTING it is "
		 + "a partial update, not a default: user and manager share one stored field, so an element that "
		 + "already names somebody keeps them - which is what makes {type:manager} alone mean 'that person's "
		 + "manager approves instead' - and only an element naming nobody yet falls back to the current user), "
		 + "role?:<role name or id> (type role only)} (required "
		 + "on a first configuration - WHO approves; it is NOT defaulted, because making whoever ran the build the "
		 + "approver routes real approvals to somebody nobody chose) - the user or role is checked to exist, an "
		 + "ambiguous NAME is refused (pass the id), and switching TO or FROM role clears the other branch's "
		 + "field, exactly as the designer does, allowDelegation?:bool, "
		 + "notifyApprover?:{emailTemplate:<TemplateName or id>} (presence switches 'Notify that approval is "
		 + "required' ON - the flag and its template are written together because the runtime gates the send on the "
		 + "flag), notifyAuthor?:{emailTemplate:<TemplateName or id>, recipient:{exactly ONE of value | "
		 + "processParameter}} (presence switches 'Notify about the approval result' ON), ignoreEmailErrors?:bool "
		 + "(already true by default on the platform)}. EITHER notification is REFUSED without an emailTemplate, "
		 + "and notifyAuthor is ALSO refused without a recipient, unless the element already carries one (so {} is "
		 + "how you switch a notification back on using what it already has). Both refusals guard the same silent "
		 + "failure: the runtime checks neither before sending and ignores email errors by default, so either gap "
		 + "yields an element that reports the notification as configured and never sends. On recipient note "
		 + "that AUTHOR is a misnomer from the designer's caption - the runtime does NOT resolve the process or "
		 + "record author; it reads only the address this field writes, and sends nothing when it is empty. THREE parameters are DERIVED from object server-side and never accepted as input - the visa "
		 + "schema, its master column and the section - with the platform's SysApproval fallback when the object has "
		 + "no approval settings. BRANCHING on the outcome needs no gateway and is declared WHERE THE FLOW "
		 + "IS: flows[].kind conditional plus flows[].results with the outcome codes "
		 + "Positive, Negative and Canceled (culture-independent; the localized caption is an alias), NOT Approved/Rejected, "
		 + "which the server does not accept. Do NOT use a formula here: a connector leaving an Approval has no formula field in the designer at all, so a "
		 + "condition set there would RUN while no human could read or edit it - which is why CrtProcessBuilder "
		 + "1.6.2.23+ REFUSES it, the refusal listing the results to pass instead. Use all THREE outcomes: a two-way "
		 + "split drops the canceled case. describe "
		 + "reads the selection back as flows[].results with flows[].resultsActivity naming the deciding "
		 + "element. Formula and system-setting value sources are not offered. get-guidance "
		 + "name=process-approval owns this block's full contract), "
		 + "openEditPage? (openEditPage elements only - the Open edit page element, which shows a record's edit "
		 + "page to a user. It is the DEFAULT choice whenever a user fills in COLUMNS of a record; of the other two "
		 + "page elements, Auto-generated page is NOT buildable here and Pre-configured page IS (see preconfiguredPage "
		 + "below); choosing between them is your decision, not a question for the user (asking which OBJECT or COLUMN is meant is fine): "
		 + "{page:<PageSchemaName> (required at create, e.g. AccountPageV2 or Accounts_FormPage; pageSchemaUId? is "
		 + "the escape hatch when the name is unknown) - the target OBJECT "
		 + "is DERIVED from it. Only a page REGISTERED ON A SECTION is accepted; discover valid ones with "
		 + "list-entity-client-schemas for the object and PREFER a kind:freedom entry where the environment offers "
		 + "one. recordType? is a record type the page is registered for (its typeColumnValue; default: the first); "
		 + "an added Activity is a Task unless defaultValues sets its Type. "
		 + "editMode:add|edit (required at create) - add unlocks defaultValues, edit REQUIRES recordId; supplying "
		 + "the other mode's field is refused. defaultValues? (add mode only): [{column, and exactly ONE of value (a "
		 + "TEXT constant, non-empty) | processParameter | sourceElement + sourceElementParameter (an EARLIER "
		 + "element's output, + sourceColumn) | expression (a raw macro - how a LOOKUP value is set: "
		 + "[#Lookup.{objectSchemaUId}.{recordId}#])}]; an EMPTY array means 'no pre-filled values' and on a modify "
		 + "CLEARS the stored set, which omitting the field never does. recordId? (edit mode only, required there): "
		 + "exactly one of value (a fixed record Id) | processParameter | sourceElement + sourceElementParameter "
		 + "(e.g. a signalStart element's RecordId; + sourceColumn) | expression. recommendation? is the text shown on the opened "
		 + "page - required by the designer, defaults to the element caption, SINGLE line (a line break is refused; "
		 + "for a value from the process use addMapping against the Recommendation parameter). hint? is the extra "
		 + "information behind the page's info button. completion?:{mode:onSave|onConditions} - onSave is the "
		 + "default; onConditions REQUIRES the element's filter in the same request and vice versa, and a filter "
		 + "whose condition group is EMPTY counts as no conditions. performer?:{type:user|manager|role, contact? "
		 + "(user/manager: a contact formula, defaulting to the current user), role? (a SysAdminUnit record id or a "
		 + "role NAME resolved for you; an unknown name is refused), showPage?} is 'Who performs the task?' with "
		 + "'Show page automatically'. Omitting it leaves the step unassigned, which does NOT mean nobody gets it - "
		 + "the platform runs an unassigned step for the CURRENT USER. showPage follows the performer at create (true "
		 + "for user or none, false for manager/role) and an explicit true on manager/role is refused. "
		 + "logActivity?:{enabled? (supplying the block turns it ON unless you pass false; OMITTING it does NOT turn "
		 + "it off - the platform materializes the user-task schema's own default onto a new element, measured ON "
		 + "with a 5-minute duration on a 10.1.628 core, so send enabled:false when the request wants no "
		 + "activity), "
		 + "startIn?/duration?/remindIn? (each {value, unit:minutes|hours|days|weeks|months} - the unit is REQUIRED "
		 + "with a non-zero value and is stored WITH it), showInCalendar?, priority? (an ActivityPriority lookup NAME "
		 + "such as Medium, or its record id; an unknown one is refused)} makes the step create an Activity record "
		 + "and also makes this element's 'Connected to' links effective at run time; scheduling fields with "
		 + "enabled:false are refused. resultsByColumn?:{enabled?, column} is 'Create a list of results by column' - "
		 + "one result per value of a LOOKUP column of the page's object (another kind is refused), column REQUIRED "
		 + "unless enabled:false; branch on its results with flows[].results. "
		 + "get-guidance name=process-modeling carries the reasoning behind each of these rules and what each refusal "
		 + "is protecting}), "
		 + "readData? (readData elements only: {source:<EntityName> (required), mode?:first|collection|count|aggregation "
		 + "(first = the first record of the sorted selection, in ResultEntity; collection = EVERY matching record, in "
		 + "ResultEntityCollection (the raw list) AND ResultCompositeObjectList (the same list shaped one column per "
		 + "selected column) - REQUIRES an explicit columns selection, because with none the runtime reads every column "
		 + "of the object and the shape would follow the whole entity; accepts numberOfRecords (top-N of the sorted "
		 + "selection, positive, omit to read them all); count = how many match, in ResultCount, "
		 + "takes NO columns and NO sort; aggregation = sum|avg|min|max of a column - REQUIRES aggregation:{function, "
		 + "column}, output picked by the column's type: Integer to ResultIntegerFunction, Float/Money to "
		 + "ResultFloatFunction, Date/Date-time/Time (min/max only) to ResultDateTimeFunction; any other column type is "
		 + "refused because the runtime would write NO result; sort and columns are refused for "
		 + "count/aggregation - an EMPTY columns array included, since 'read all columns' is as meaningless there as "
		 + "a selection and the runtime ignores both; numberOfRecords is refused outside collection, where first "
		 + "already reads one record and a function mode reads none; a collection column the platform cannot carry "
		 + "(a Binary one, say) is refused too, because the runtime drops it from the query without a word and the "
		 + "shape would then advertise a value that never arrives), "
		 + "columns?:[<ColumnName>,...] (TOP-LEVEL column names only - omit or pass [] to read ALL columns, in the "
		 + "first-record mode only; a "
		 + "dot-separated path into a linked object like Owner.Name is rejected, read the whole record instead), "
		 + "sort?:{column, direction?:asc|desc}} "
		 + "- configures WHAT the element reads; WHICH records qualify is the element's separate filter block. "
		 + "OUTPUTS: first-record: ResultEntity (the whole record); count/aggregation: its scalar; collection: two "
		 + "lists - mirror ResultCompositeObjectList into a Collection process parameter (parameters[] "
		 + "typeFromElement) for the per-column shape. ONE column of ResultEntity is a source by its code: "
		 + "sourceColumn beside sourceElement + sourceElementParameter (mappings[], values, recordId), "
		 + "elementParameter.column (filters), [#Read.ResultEntity.Column#] (conditions, formula bodies); one "
		 + "column, not a path; a collection or Lookup PARAMETER as the record is refused (get-guidance "
		 + "name=process-data-elements); a Send email body macro drills a column by name too (see body below)), "
		 + "changeData? (changeData elements only: {source:<EntityName> (required), values:[{column, and exactly ONE "
		 + "of value (a plain constant - TEXT columns ONLY and non-empty: the platform stores it as the raw string "
		 + "and the runtime reads every non-text column typed, so a date/lookup/numeric constant is REFUSED at "
		 + "build - assign those via processParameter/sourceElement or an expression macro such as [#DateValue....#] "
		 + "/ [#Lookup....#]) | processParameter | sourceElement + sourceElementParameter (+ sourceColumn) | "
		 + "expression}] (required, "
		 + "one entry per column)} - configures WHAT the element updates; WHICH records is the element's filter block "
		 + "(effectively mandatory - the runtime refuses to update with an empty filter; to target one record, filter "
		 + "on Id against a process parameter, a trigger output such as a signalStart element's RecordId, or a read "
		 + "record's column via elementParameter.column), "
		 + "deleteData? (deleteData elements only: {source:<EntityName> (required)}) - WHICH OBJECT the element "
		 + "deletes records from; WHICH records is the element's filter block, MANDATORY in effect: the runtime "
		 + "throws an empty-filter error and deletes NOTHING without one. DESTRUCTIVE, irreversible, cascades "
		 + "to dependent records, and repeats every run. Before calling this tool with a deleteData element "
		 + "you MUST (1) COUNT what the filter matches - a count-only read on the same object; odata-read refuses "
		 + "top:0 and answers in total-count, so take the exact shape from get-guidance name=process-delete-data "
		 + "rather than guessing - or name why no count is possible, (2) tell the user the OBJECT, NUMBER and "
		 + "consequences in plain prose, and (3) get an explicit yes. NAME THE OBJECT AS THE DESIGNER "
		 + "NAMES IT: the object picker offers the platform's junction tables interleaved with the business "
		 + "objects and looking identical, so a shortened name can hide the step deletes membership rows "
		 + "rather than records; get-guidance name=process-delete-data carries the message template. The server "
		 + "also WARNS when a deleteData element builds unable to run - no target, or no record filter), "
		 + "accessRights? (changeAccessRights elements only - get-guidance name=process-access-rights owns that block in full: the entry shapes, the three grantee kinds, the levels, the record filter and every refusal), "
		 + "fileProcessing? (fileProcessing elements only - the Process file element, whose ONE group is its variant: attachments (Object attachments) | report (Generated report) | files (Process parameter); get-guidance name=process-files owns the block), "
		 + "webService? (webService elements only - a registered REST/SOAP service and its method; get-guidance name=process-web-service owns the block), "
		 + "chatMessage? (sendChatMessage elements only - get-guidance name=process-send-chat-message owns the block), "
		 + "creatioAi? (callCreatioAi elements only - get-guidance name=process-call-creatio-ai owns the block), "
		 + "timerWait?, signalWait?, signalThrow?, messageWait?, messageThrow?, messageStart? (each on its own type only - get-guidance name=process-intermediate-events first), "
		 + "email? (sendEmail elements only - the Send email/EmailTemplateUserTask element, in either of the designer's "
		 + "two message modes: {messageSource?:custom|template (the default custom is an HTML body you write; template "
		 + "sends an EXISTING email template the platform renders - omit it and the mode follows the content: a "
		 + "template selects template, a body selects custom; sent explicitly it must agree with the content, and a "
		 + "template beside a body/bodyFormat is REFUSED - one element, one message), "
		 + "template? (TEMPLATE mode: a template NAME or an EmailTemplate record id, resolved at BUILD against the "
		 + "templates of type 'Email template'; written together with the mode, never one without the other - an "
		 + "element whose mode is unset RUNS as template mode with no template and fails at run), "
		 + "templateEntity? (TEMPLATE mode: the record the template's macros resolve against - one of "
		 + "processParameter | sourceElement+sourceElementParameter | expression; get-guidance "
		 + "name=process-send-email-template owns this mode in full - the refusals, the no-object fact, and the "
		 + "read-before-promising-personalization rule), "
		 + "mode?:auto|manual (how the email is sent; the designer requires a sender for auto), "
		 + "sender? (a MailboxSyncSettings record id, or a sender email address configured on the environment), "
		 + "subject? (plain constant text ONLY - a [#...#] macro here is REFUSED, because this route stores a constant "
		 + "and the runtime would send the macro text verbatim; in TEMPLATE mode it is an OVERRIDE - omit it to send the "
		 + "template's own subject; a subject sent alone never changes the mode (a template element keeps its template), "
		 + "except on an element with no mode yet, where it selects custom as before; for a formula subject use addMapping with an "
		 + "expression source against the element's Subject parameter, NOT a value source, which stores a constant "
		 + "and reproduces exactly what the refusal prevents), "
		 + "body? (the HTML custom message; to insert PROCESS DATA use friendly macros the server resolves BY NAME "
		 + "into the platform's image tokens - no UID needed: [[param:<Name>]] (a process parameter, inserted WHOLE: no column drill), "
		 + "[[element:<ElementName>.<OutputParameter>]] (a whole element output, e.g. a readData element's "
		 + "ResultEntity), [[element:<ElementName>.<OutputParameter>.<Column>]] (ONE direct column of that output "
		 + "record); an unknown parameter/element/column is REJECTED "
		 + "naming what was missing, so do not guess: on a CREATE the exact "
		 + "names come from THIS descriptor's own parameters[]/elements[] you declare here (there is no process to describe yet - describe-business-process is the MODIFY path); a whole raw platform image token, OR a bare [#...#] formula, written by hand passes through unchanged (the escape hatch); {{...}} is NOT clio macro syntax and is emailed as literal text; a "
		 + "server-built body reopens in the designer's Content designer as an editable block; a CrtProcessBuilder that predates this feature does NOT resolve the macros and stores the text verbatim, so clio warns after the build when the read-back shows the body did not land - run install-process-builder after user approval if you see that warning), "
		 + "bodyFormat?:html, to?/cc?/bcc? (recipient arrays; each entry sets EXACTLY ONE of {value (a constant "
		 + "address) | processParameter (the recipient mirrors that parameter's type - a Contact-lookup parameter is "
		 + "resolved to the contact's email at send time) | expression (a raw formula macro; add "
		 + "referenceSchema:<ObjectName> when it references a record, e.g. a fixed Contact)}), "
		 + "importance?:none|normal|high|low (the designer labels normal as \"Medium\"), ignoreErrors?, "
		 + "attachments? (files the email SENDS, one row per entry, each exactly one of processParameter | "
		 + "sourceElement+sourceElementParameter | expression; read get-guidance name=process-send-email-attachments), "
		 + "performer? (manual mode only - who performs the task: "
		 + "{type:user|manager|role, contact? (a formula, [#Param#]/[#Element.Output#] by name; defaults to the current user), role? (a "
		 + "SysAdminUnit role name or record id, required for type:role), showPage?})}), "
		 + "performer? (performTask elements only - WHO PERFORMS the task, the same {type:user|manager|role, "
		 + "contact?, role?, showPage?} block as email.performer but TOP-LEVEL on the element: role is the honest "
		 + "'assign to a team' - the created Activity carries the role in its own OwnerRole column with an EMPTY "
		 + "owner, every user of the role sees and can take it, so never fake a team by writing a role id into the "
		 + "OwnerId parameter. The role is CHECKED TO EXIST whether you pass a name or an id, against the same role "
		 + "set the designer's picker offers - so a typo'd name, an arbitrary Guid and a USER's own SysAdminUnit id "
		 + "are all refused rather than stored as an assignment nobody can see (OwnerRole does not control "
		 + "integrity, so nothing downstream would report it); A role NAME that matches MORE THAN ONE role is "
		 + "refused too - a name cannot say which group performs the task, so pass the id; manager resolves the contact's manager AT RUN TIME "
		 + "(process error when no manager exists); showPage omitted defaults to false for manager/role, mirroring the designer; REFUSED on other "
		 + "element kinds - the retired CallUserTask by name, whose runtime ignores the assignment: model a call "
		 + "as performTask + the Call ActivityCategory), "
		 + "preconfiguredPage? (preconfiguredPage elements only - shows a Freedom UI page to a user and "
		 + "resumes when the user presses a completing button. Built ONLY as type preconfiguredPage - a generic "
		 + "userTask naming PreconfiguredPageUserTask cannot carry the block and is REFUSED. The block: "
		 + "{page:<Freedom UI page schema name> (REQUIRED "
		 + "- the server NEVER creates a page, and both an unknown page and a Classic UI page are refused), "
		 + "buttons:[{name (the buttons view-element name on the page), caption?, event?:clicked, validate?}] "
		 + "(REQUIRED on a build - at least one, and NOT defaulted for you: an element with no completing "
		 + "button saves green and then hangs forever at run time), "
		 + "dataSources?:[{name, entitySchemaName}], "
		 + "performer? ({type:user|manager|role, contact?, role?, showPage?} - omit the whole block and the "
		 + "CURRENT USER is used; omit showPage and the page is STILL shown automatically because that is the "
		 + "task default, so do not send showPage:true to be sure - it is accepted only for type:user anyway), "
		 + "recommendation? (a single line - a line break is rejected)}). "
		 + "The page's buttons and data sources are FACTS, not values you may invent: a page inherits its "
		 + "buttons from its template chain and the server cannot see them, so call get-process-page-facts "
		 + "FIRST and pass its entries through unchanged. Both are CHECKED here and a name the page does not "
		 + "have is refused, because neither one fails visibly: an invented button is never matched, and an "
		 + "invented data source makes the completing button abandon the completion silently - the page stays "
		 + "open with no error and the instance never leaves Running. The page's PARAMETERS are deliberately absent from "
		 + "the descriptor - the server reads them off the page itself and copies them onto the element, so "
		 + "do not declare them. "
		 + "useBackgroundMode? (element-level; omit to keep the kind's default, e.g. a signalStart defaults to true; "
		 + "process-element-catalog owns where it takes effect), signal?, timer?, "
		 + "filter?}), flows[] ({source, target, kind?, condition?, results?, label?} of "
		 + "element names; kind is sequence (default) | conditional | default, and a conditional flow REQUIRES a "
		 + "condition - a boolean formula, validated by the platform at the pre-save gate. REFERENCE A PARAMETER BY "
		 + "NAME here: [#Amount#] for a process parameter, [#ElementName.ParameterName#] for an element's "
		 + "output and [#ElementName.ParameterName.ColumnName#] for one column of its record. This path and a "
		 + "Formula body accept a name, and a condition has to - the platform evaluates a "
		 + "condition through a UId meta-path, and on create those UIds do not exist yet, because the parameters "
		 + "and elements are made by this same call. The server expands the name once everything exists. A name "
		 + "that resolves to nothing is refused up front, naming the flow and listing what does exist. "
		 + "[#SysSettings.Code<Type>#] and [#Lookup.Schema.Record#] are passed through untouched; a meta-path "
		 + "written by hand must be spelled exactly as the platform does (every segment dot-separated, prefix "
		 + "optional), or it is refused. "
		 + "An activity-RESULT branch (approval, performTask, preconfiguredPage, openEditPage resultsByColumn, callCreatioAi) "
		 + "takes flows[].results, no condition. "
		 + "FLOW ORDER IS BRANCH PRECEDENCE - "
		 + "sibling conditions are evaluated in the order you list them and the FIRST true one is taken, and "
		 + "nothing else encodes that. Out of a gateway that CHOOSES (exclusiveGateway) every outgoing flow must "
		 + "be conditional or default, an unconditional one is written as the default branch whenever that gateway "
		 + "has no default YET - in any order you declare them - and a SECOND unconditional one is refused because "
		 + "there is at most one default per element; out of a parallelGateway, which starts every branch, all flows are "
		 + "plain. "
		 + "LABEL EVERY BRANCH. label is the text the designer draws ON the connector, and without it a "
		 + "two-branch decision renders as two identical unlabelled arrows that a reader has to open one by "
		 + "one to tell apart. It is the norm across the shipped 7.8.0 processes, for exactly the flows that "
		 + "need it: 84.9% "
		 + "of conditional flows carry one and 25.5% of default flows do, "
		 + "against 0.7% of plain sequence flows. So label the conditional and default arms "
		 + "and leave an ordinary continuation bare. The default arm is the weaker of the two in the "
		 + "corpus and the recommendation still holds: it is the arm a reader cannot infer, because it "
		 + "carries no condition to open. Name the "
		 + "OUTCOME in the reader's language - Approved, User Not Found, no record found, plain Yes / "
		 + "No - and do NOT repeat the condition, which is already one click away on the flow itself. Needs "
		 + "a CrtProcessBuilder that carries the flow label: one PREDATING it ignores the field and stores "
		 + "nothing, which is why clio "
		 + "reads the flows back after the build and warns when a label you sent did not land), parameters[] ({name, type (a supported scalar, Lookup, Collection, File or FileCollection - other types rejected; a Collection defaults to direction Out, a FileCollection to Variable, unless you set one), "
		 + "referenceSchema? (object name, e.g. City - makes it a Lookup, which needs it; refused on a DECLARED Collection and ignored on a mirror), direction, caption, description?, "
		 + "value? (a literal constant default - not a formula; refused on a Collection or File)}; or "
		 + "mergeFrom (process-multi-start; omit direction: always Internal); or "
		 + "typeFromElement + typeFromElementParameter to copy an element parameter's exact type - mirroring a COLLECTION "
		 + "output (e.g. a readData element's ResultCompositeObjectList) also copies its per-column itemProperties, "
		 + "stamps tag '<element>.<parameter>' and binds the parameter to that output in the same step, exactly as "
		 + "the designer's 'create parameter from element' does; a collection output is REFUSED as a mirror source when it carries NO itemProperties, or when an item carries no column UId in its tag; or itemProperties [{name, type, direction?, caption?, description?, referenceSchema?, itemProperties?}] to declare the columns of a Collection (each Variable unless set; one nested Collection level)), "
		 + "and mappings[] (bind a target to a source; an entry's keys are FLAT, not nested under a target "
		 + "object - the target is either elementName + "
		 + "elementParameter (an element input) or targetProcessParameter (a process parameter: a BINDING, read "
		 + "live, not a flow-time assignment - last per parameter wins (warned); signal starts on one object use "
		 + "mergeFrom, other branches a formulaTask each); "
		 + "source is exactly one of {sourceElement, sourceElementParameter} "
		 + "(another element's output, + sourceColumn for one column of its record), processParameter, value, or "
		 + "expression. An expression is a FORMULA, "
		 + "validated by the PLATFORM at the pre-save gate - so a bad one aborts the whole build with 'Process "
		 + "validation failed' and nothing is created. On CrtProcessBuilder this clio requires 1.6.6.299 (for "
		 + "messageStart, creatioAi, timer, chatMessage, values, mergeFrom, webService, email.attachments, itemProperties, isTracing, the meta-path checks, sourceColumn, scriptTask and subProcess.multiInstanceOptions), which is "
		 + "NOT where that collapse happened: 1.4.0.41 is where the PACKAGE stopped validating formulas a second "
		 + "time and the platform's gate became the only one. "
		 + "The formula itself: ONE line, "
		 + "its result must fit the target's "
		 + "DECLARED type (an Integer target refuses a fractional result), every [#...#] parameter reference must "
		 + "resolve in THIS process, every macro family must be one a converter resolves where you used it, names "
		 + "resolve through a flat case-sensitive registry (Math.Round yes, "
		 + "System.Math.Round no), and a parameter is referenced by its UId meta-path - EXCEPT in a "
		 + "condition or a Formula body, where you write the NAME and the server expands it "
		 + "(see flows[].condition above). Everywhere else - a mapping, a "
		 + "filter - it is the meta-path. A refusal "
		 + "always names the parameter. The character index comes with a PARSE fault only, so do not wait for "
		 + "one on a type mismatch ('Cannot convert type X to Y') or an unknown identifier ('Parameter X not "
		 + "found') - the two commonest faults, and both already name what to fix. When the expression IS "
		 + "quoted, it is quoted as the platform's own converter left it - a parameter reference by "
		 + "the parameter NAME, a fractional literal with an 'm' appended - not as you wrote it. An "
		 + "unresolvable [#...#] parameter reference is not in this family at all: it names the reference "
		 + "and the remedy instead. See "
		 + "modify-business-process for the full mapping vocabulary, including the Lookup value bare-Guid "
		 + "rule, its version floor, and its refusals (get-guidance name=process-parameters owns the contract). "
		 + "To run the process when a record "
		 + "is saved/added/changed, use a "
		 + "signalStart element with signal:{entity:<EntityName>, on:added|modified|deleted (one event), "
		 + "changedColumns?:[<ColumnName>,...]} instead of a page save handler. changedColumns restricts an "
		 + "on:modified trigger to fire ONLY when one of those column values changes (column names on the "
		 + "trigger entity; valid only for on:modified; omit for any-change). To fire that trigger only for "
		 + "matching records, add a filter block to the signalStart element (its right side must be a "
		 + "constant/values/macro/datePart - NOT a process/element parameter, the "
		 + "process instance does not exist yet); get-guidance name=process-data-source-filters owns the condition "
		 + "grammar; any of several lookup records is ONE condition with values. The server serializes the platform filter; never hand-write filter JSON. Read get-guidance "
		 + "name=process-modeling FIRST - the full descriptor contract. The formula and subProcess blocks are "
		 + "owned by get-guidance name=process-element-catalog; an "
		 + "expression mapping source or a conditional-flow condition by name=process-formulas; top-level "
		 + "isTracing:true (process tracing: a traced run logs every parameter value) by name=process-tracing. Use "
		 + "list-user-tasks to discover valid userTaskName values (not for PreconfiguredPageUserTask or "
		 + "OpenEditPageUserTask: build those as preconfiguredPage / openEditPage). Requires "
		 + "CrtProcessBuilder (install-process-builder, after user approval). A process with no scriptTask, methods "
		 + "or user task whose class is not loaded runs as-is, and the result carries the compile-not-required note: do NOT run compile-creatio "
		 + "or infer a need from a raw VwSysProcess read. A scriptTask is C# the platform compiles - "
		 + "scriptTask:{body} holds method STATEMENTS ending in return true; reading and writing parameters ONLY "
		 + "through Get/Set by case-sensitive name, and namespaces beyond the defaults go in top-level "
		 + "usings[]:[{namespace, alias?}]; helpers several of its scripts share go in top-level methods: C# CLASS "
		 + "members as one string (Get/Set work there too). It is the last resort after no-code elements, formulas and a compiled "
		 + "user task (read get-guidance name=process-script-task first); each of the three gives a compile-REQUIRED "
		 + "warning instead of the note, and then, after asking the user, the compile-creatio call it names is owed. Either signal "
		 + "speaks for THIS call only: a compile an earlier save made owed is still owed. Caveats of a SUCCESSFUL build arrive as message-type \"Warning\" entries in "
		 + "execution-log-messages - a Pre-configured page whose "
		 + "referenced page could not be loaded is built and SAVED carrying none of that page's parameters." + McpToolDescriptions.ProcessWriteDigest)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	public CommandExecutionResult CreateBusinessProcess(
		[Description("create-business-process parameters")] [Required] CreateBusinessProcessArgs args
	) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError(NullArgsError);
		}

		// ENG-103025: a descriptor sent under a synonym (process, definition, ...) or spread over the top level
		// (name, caption, elements, flows, ...) runs and says so; an ambiguous combination is refused unbuilt.
		ProcessToolArgumentAliases.CreateResolution aliases = ProcessToolArgumentAliases.ResolveCreate(args);
		if (aliases.Error is not null) {
			return CommandExecutionResult.FromValidationError(aliases.Error);
		}
		args = aliases.Args;

		// The only unknown-key defence this tool has; the helper's docs say why. ENG-98566.
		string argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(
			args.ExtensionData, ValidArgsHint);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return CommandExecutionResult.FromValidationError(argumentError);
		}

		// ENG-103025: an empty call, or one missing the environment or the descriptor, keeps its refusal and exit
		// code and gains the required arguments and a minimal valid call after it.
		List<string> missing = [];
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			missing.Add("environment-name");
		}
		if (McpToolArgumentSupport.IsAbsentJsonDocument(args.Descriptor)) {
			missing.Add("descriptor");
		}
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return ToolMiniContract.Decorate(
				CommandExecutionResult.FromError("environment-name is required and cannot be empty."),
				missing, ToolMiniContract.ForCreateBusinessProcess);
		}

		if (!McpToolArgumentSupport.TryReadJsonDocumentArgument(args.Descriptor, JsonValueKind.Object,
				"descriptor", out string descriptorJson, out CommandExecutionResult? descriptorRefusal)) {
			return ToolMiniContract.Decorate(descriptorRefusal, missing, ToolMiniContract.ForCreateBusinessProcess);
		}

		CreateBusinessProcessOptions options = new() {
			Environment = args.EnvironmentName,
			DescriptorJson = descriptorJson,
			PackageName = args.PackageName ?? string.Empty,
			ResolveOnly = args.ResolveOnly == true,
			ConfirmSignalThrow = args.ConfirmSignalThrow == true
		};
		if (options.ResolveOnly) {
			// No write is sent, so the sole-write proof does not apply, and the "runs as-is" note would describe a
			// process that does not exist.
			return ProcessToolArgumentAliases.WithWarnings(
				InternalExecute<CreateBusinessProcessCommand>(options), aliases.Warnings);
		}
		// A process with no script task is interpreted and runs as-is, and the deterministic post-op note says
		// so - the one reply the caller cannot skip (ENG-95706). A script task and a user task whose class is not loaded are the exceptions: the server
		// then warns that the process cannot run "until the configuration is compiled", and the gate drops the
		// note rather than contradict it (ENG-92711). The gate appends, so a command-set note stays.
		// One create-business-process call sends one write, BuildProcess: the package and page reads come before
		// it, and the describe reads after it run only when it succeeded.
		CommandExecutionResult result = InternalExecute<CreateBusinessProcessCommand>(options, soleWriteCall: true);
		return ProcessToolArgumentAliases.WithWarnings(
			result.ExitCode != 0 ? result : result.WithCompileNotRequiredNote(
				BlockExpectationJson.BringsElementOfType(descriptorJson, "userTask")), aliases.Warnings);
	}
}

/// <summary>
/// MCP arguments for the <c>create-business-process</c> tool (kebab-case wire keys, repo convention).
/// </summary>
public sealed record CreateBusinessProcessArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string EnvironmentName,

	// JsonElement, not string: the descriptor is passed as the JSON object itself, and a string holding the
	// same JSON keeps working. McpToolArgumentSupport.TryReadJsonDocumentArgument says why (ENG-100153).
	[property: JsonPropertyName("descriptor")]
	[property: Description("A JSON object. Keys: name, caption, packageName, elements[], "
		+ "flows[], parameters[], mappings[], usings[], methods, isTracing. A string holding the same JSON is also "
		+ "accepted.")]
	[property: Required]
	JsonElement Descriptor,

	[property: JsonPropertyName("package-name")]
	[property: Description("Overrides descriptor.packageName.")]
	string? PackageName = null,

	[property: JsonPropertyName("resolve-only")]
	[property: Description(CreateBusinessProcessArgs.ResolveOnlyDescription)]
	bool? ResolveOnly = null,

	[property: JsonPropertyName("confirm-signal-throw")]
	[property: Description(ProcessWriteConsentDescriptions.SignalThrowDescription)]
	bool? ConfirmSignalThrow = null) {

	internal const string ResolveOnlyDescription =
		"true runs only the pre-send checks and writes nothing.";

	/// <summary>
	/// Overflow bag for top-level keys the SDK could not bind to a declared argument (ENG-98566).
	/// Inspected by the tool so a mis-keyed argument is named back to the caller; a bag that is
	/// never read is the failure mode, not the fix.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
