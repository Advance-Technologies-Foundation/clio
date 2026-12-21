using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.UserEnvironment;
using ErrorOr;

namespace Clio.Command;

/// <summary>
/// Options for building a business process from a declarative descriptor via the ProcessDesignService package.
/// Consumed by the MCP <c>create-business-process</c> tool, which sets these properties directly.
/// </summary>
// The version literal states what THIS command's code needs — the newest operation it sends that an
// older server does not have. Today that is the element-level performer block and the
// reference-existence guard behind it (bare-Guid Lookup values, performer contact/role), shipped in
// the 1.3.1.1 archive: an older server has no performer member and silently discards the block while
// answering success, and a pre-guard server stores a dead id instead of refusing it. Presence alone
// cannot express either — the email block's 1.2.0.1 floor set this precedent and is subsumed by this
// literal. Raised to 1.4.0.37 by ENG-95891: a build's `mappings[]` may carry an `expression` source, and
// the formula validator behind it is a TIGHTENED VALIDATOR — a server older than 1.4.0.0 stores such a
// mapping with no check at all, so the same descriptor that is refused on a current environment silently
// persists a broken formula on an older one, to fail at run time. The article is explicit that a tightened
// validator takes a literal rather than being left to convergence, because convergence only warns.
//
// Raised again to 1.4.0.44, and this time the reason runs the other way. 1.4.0.41 is the version that STOPPED
// validating formulas in the package, because the platform's own pre-save gate was already doing it — for a
// mapped expression AND for a flow condition, measured with both package guards built out and installed
// (spec/eng-95891-formula-expressions/eng-95891-formula-expressions-save-gate-probe.md). What the floor buys
// is therefore the MESSAGE contract these descriptions promise, not the existence of a refusal: below .41 a
// bad formula is still refused, but by the package's own wording and its own reference pre-check, and the
// serialised-error rewrite (PlatformValidationMessage) is not there — so an unresolvable parameter reference
// comes back as `{ErrorType:2,ErrorData:{ParameterUId:"…"}}`.
//
// The floor is above .41 because the review round after .41 corrected the rewrite these descriptions
// promise: every serialised error in one message rather than the first, and an element-scoped reference named
// as such rather than called a process parameter. It is .44 specifically because .44 is the first archive
// carrying BOTH that and the lookup-constant contract the ENG-96325 merge brought in (see below), so it is
// the lowest version that satisfies everything these descriptions say. Do not re-derive it from whatever
// this clio happens to bundle: the bundled archive moves on every rebundle, the fixture only asserts the
// floor is SATISFIABLE by it, and a floor that tracks the bundle demands an upgrade of environments that
// already work.
//
// The floor is NOT lowered back to .37 on the grounds that .37 also refuses. It does, with different text, and
// a description that names what a refusal says is only true from .41. Nor is it a tightened validator any
// more: .41 checks strictly LESS than .37 did, so an environment between the two refuses at least as much.
// The superseded .37 rationale, kept because it is the reason not to go below it either way: each archive on
// the ENG-95891 branch was decompressed and grepped for the marker of every refusal the descriptions promised,
// and the activity-result guard (which SURVIVES the collapse) landed in .32, the platform-grammar element
// segment in .35, the element-retarget refusal in .37.
// The guard fixture asserts the shipped archive satisfies the literal, so clio can never
// demand a version it does not itself carry.
//
// TWO reasons stand behind this floor now, and the merge of ENG-96325 added the second. Its
// lookup-constant contract shipped in the 1.4.0.40 archive: a mappings[] 'value' on a Lookup target
// may carry an already-composed macro, and an older server rejects it outright as "not a bare Guid"
// - the same "server starts accepting an input form an older one refuses" shape that produced the
// 1.3.1.1 literal. The number below satisfies both that and the message contract described above.
//
// The preconfiguredPage block ENG-92705 adds needs 1.4.0.0 for the same reason the others are here: a
// server without it accepts the element through the documented userTask fallback route - a plain user task
// it does recognise - and silently discards the block while answering success, so the process saves
// carrying a step that shows nobody a page. It is SUBSUMED by the literal below, which is higher; it is
// named because the next person to move this floor needs to know it cannot go below 1.4.0.0.
//
// ===== two requirement lines met in the ENG-92713 merge, and NO released archive carries both =====
// Master's line above stops at 1.4.0.44; the ENG-92713 line below stops at 1.4.11.0, which was cut
// BEFORE this branch merged main and therefore predates every formula/branch behaviour master needs.
// The first archive carrying both is the one cut from the merged package source — the literal below.
//
// The version literal states what THIS command needs — the newest server behaviour it depends on that an
// older one does not have. Two independent lines of that requirement met in this merge, and NO released
// version carries both, which is why the floor is the version this clio bundles rather than either of them.
//
// From ENG-96325 (master, first in 1.4.0.40): the lookup-constant input contract. A mappings[] 'value' on a
// Lookup target may carry an already-composed [#Lookup.{objectUId}.{recordId}#], which that server decodes
// to the bare record id while every earlier server rejects it outright as "not a bare Guid". It is NOT a
// security floor: the raw-Select display-name read it replaced with a rights-aware entity read never
// shipped in a released archive.
//
// From ENG-92713 (this branch): four shapes of one silent failure, none visible in the response. 1.4.2.0
// added the approval APPROVER, which an older server discards while answering success, leaving an element
// that saves and runs with nobody assigned. 1.4.3.0 added the refusal of a notification switched on with no
// email template, and 1.4.4.0 the refusal of the AUTHOR notification with no recipient: an older server
// ACCEPTS either and produces an element that reports the notification as configured and never sends,
// because the runtime checks neither before sending, ignores email errors by default, and — despite the
// caption — never resolves an author, reading only the address the recipient field writes. 1.4.7.0
// PRESERVES the stored employee across a user<->manager approver switch; clio's guidance now tells agents
// that {"approver":{"type":"manager"}} is how to say "their manager approves instead", and on an older
// server that request overwrites the named employee with the current user, rerouting a real approval to
// whoever ran the modify, self-consistently on read-back. Advertising a route the deployed server turns
// destructive is precisely what a floor exists to stop.
//
// 1.4.11.0 is the newest of them and the reason the floor sits here: describe now distinguishes a WRITTEN
// ignoreEmailErrors from the schema-level default the platform copies onto every Approval element. An older
// server cannot, so it answers ignoreEmailErrors:true on an element nobody configured — and since one
// reported field is enough to count as configured, it reports a block there at all. clio's describe tool
// tells agents that absence of that field means "not written, never off"; on an older server that promise is
// false, and a caller acting on it writes a value nobody chose. Same rule as the approver above: a floor
// moves when clio starts ADVERTISING behaviour the deployed server may not have.
//
// 1.4.0.40 predates every ENG-92713 behaviour and 1.4.7.0 predates the merge that brought ENG-96325 in, so
// the first archive carrying both is the one cut from the merged package source. Presence alone cannot
// express any of it. The approval block (1.4.1.0), the performer block (1.3.1.1) and the email block
// (1.2.0.1) set the precedent and are subsumed, as do 1.4.5.0, 1.4.6.0, 1.4.8.0 and 1.4.10.0, which no
// released clio ever bundled. The guard fixture asserts the shipped archive SATISFIES the literal — not that
// it equals it: a rebundle that changes only documentation moves the bundle and must not move the floor,
// since a floor tracks behaviour clio depends on rather than the version it happens to ship. 1.4.10.0 was
// exactly such a case — it corrected two contract doc comments and did not move this literal; 1.4.11.0
// changed what the server REPORTS, so it did.
//
// WHY THE LITERAL IS 1.6.0.0 AND NOT 1.4.11.0. Every version named above existed only on the delivering
// branch. Meanwhile a released archive moved to a higher MINOR: 1.5.0.0, the Open edit page delivery, which
// carries no approval support whatsoever — verified by decompressing the shipped archive and finding zero
// occurrences of ApprovalApplier / ApprovalElementHandler / ApprovalUserTask. System.Version ranks the minor
// first, so 1.5.0.0 >= 1.4.11.0 is TRUE, and RequiredPackageChecker.IsCompatible compares exactly that
// (installedVersion >= new PackageVersion(requiredVersion, "")). A floor of 1.4.x was therefore SATISFIED by
// a server that drops the whole approval block silently — precisely the call this gate exists to refuse, and
// the failure it cannot see, since ApprovalDescriptor is an unknown member there and no write contract
// implements IExtensibleDataObject. The behavioural ApprovalBlockExpectation check still catches it after
// the operation, but a gate that never fires is not defence in depth.
//
// So the rule the branch-local numbering hid: a floor is only enforceable while it sits above every RELEASED
// version, and a later minor cut elsewhere can jump the whole space a development line was numbering in.
// State the floor as the version that actually SHIPS the behaviour — here 1.6.0.0, the Approval element's
// minor (crt-process-builder#50) — rather than as the branch stamp the behaviour first appeared under. The
// two rules compose without conflict: this literal still moves only when clio depends on or advertises new
// server behaviour, and it is still asserted as "the shipped archive satisfies it", not "equals it".
// NOTHING IN THIS FLOOR COVERS THE accessRights BLOCK. The Change access rights element is on
// crt-process-builder main (ENG-92717), but no RELEASED archive carries it yet, so this precondition
// PASSES on an environment whose server silently discards the block, and install-process-builder
// installs an archive that satisfies the floor and changes nothing. AccessRightsBlockExpectation's
// post-operation read-back is the ONLY guard for that block until the rebundle carries the element.
// The floor is deliberately NOT raised to 1.6.0.2 for it. This attribute is CLASS-level, so it gates
// every call to this command - raising it would refuse the whole tool on any older environment, for
// every descriptor, including the majority that carry no accessRights block at all. That exact move
// was made for the Approval element and reverted in review (79270adbf): "a lockout for everyone in
// exchange for a block most descriptors never use". changeData and the body-macros restamp left the
// floor alone for the same reason. AccessRightsBlockExpectation is the guard instead - it reads the
// process back after the write and warns when the block did not land, which is the behavioural
// equivalent that does not punish callers who never send one.
//
// ===== A THIRD requirement line, and the same two rules give the same answer =====
// ENG-91853 arrives with its own floor, and everything above about ENG-96325 and ENG-92713 now applies
// to it unchanged. Its line is below; the two rules are applied at the end.
//
// From ENG-91853 (this branch), a CAPABILITY floor rather than a message one, first in 1.4.0.60: below
// that the package refuses `flows[].kind` and `flows[].condition` outright, and refuses the two gateway
// element tokens as unsupported types. Those refusals are honest - an older package tells the caller it
// cannot do this - but the descriptions above now document a declarative branch as the supported route,
// so without the floor an agent following them is refused by the environment instead of by clio, one
// round-trip later and with no hint that the package is what is behind.
//
// It moved twice more before shipping, and neither move was about wording. .59 carries two fixes -
// `setFlow` with an omitted `kind` used to read as 'sequence' and DESTROY a conditional branch while
// reporting success, and the build path accepted an unbounded `condition`. .60 carries the one that
// makes `flows[].condition` worth having: below it a condition can only reference a system setting,
// because a parameter is addressed by a UId that does not exist until this very call creates it. That
// is 88% of the conditions in the shipped product, so below .60 the declarative branch is a contract
// clio documents and the environment cannot honour.
//
// Be exact about WHICH archive buys what, because an earlier draft of this comment was not: `flows[].kind`
// and the two gateway type tokens arrive in .58 and .58/.59 accept them. What .60 adds is the by-name
// condition expansion, and that is the whole reason the floor is not .58. What .60 REACHES is in turn
// narrower than the 88%: 242 of the 487 element-output conditions address a COLUMN of the returned
// record, a third meta-path segment the name form cannot express, so by-name expansion covers 65% and
// the column form still needs the modify path.
//
// WHY THE LITERAL MOVES TO 1.6.0.1. Apply the two rules the sections above established, in order.
//
// Rule 2 first, because it says the CURRENT literal is already broken. ENG-91853 carried "1.4.0.60"
// while a released archive moved to 1.6.0.0 - the Approval element's minor, cut from master's package
// source, which contains none of the gateway work: no FlowKindRules, no gateway element handlers, no
// by-name condition expansion. System.Version ranks the minor first and
// RequiredPackageChecker.IsCompatible is `installed >= new PackageVersion(required, "")`, so
// 1.6.0.0 >= 1.4.0.60 is TRUE. The gate PASSES on a server that then refuses `flows[].kind` at build
// time - the branch-local numbering hid the same jump that ENG-92713 documented one merge earlier, and
// this is the second time a 1.4.x floor was jumped by a minor cut elsewhere.
//
// Rule 1 gives the same answer from the other direction. Two lines meet here and no released archive
// carries both: 1.6.0.0 was cut from master's source and predates every gateway behaviour; 1.4.0.70 was
// cut from this branch's and predates the Approval element, the Open edit page delivery and the
// lookup-constant contract. The first archive carrying both is the one cut from the MERGED package
// source, which is 1.6.0.1.
//
// Both rules still hold afterwards: this literal moves only when clio depends on or advertises new
// server behaviour, and the guard fixture still asserts the shipped archive SATISFIES it rather than
// equals it - so a later documentation-only rebundle moves the bundle and must not move this line.
//
// WHY THE LABEL DID NOT MOVE IT. These descriptions advertise `flows[].label`, so the rule above reads as
// though the literal owes a bump. It does not, and the distinction is the one the sendEmail body macros
// already established: what earns a floor is a capability whose absence the caller cannot be TOLD about.
// A label is an optional field on an optional concern, and its absence is detectable after the fact -
// FlowLabelExpectation reads the flows back and names every label that is not what is drawn.
//
// An earlier version of this comment argued the point differently: that raising the floor would refuse
// every build on an environment one archive behind. That reasoning was wrong and is worth recording as
// wrong, because it reads plausibly - BundledPackageConvergence already imposes exactly that refusal on
// anything below the archive clio ships, so a raised floor would add no refusal that is not already
// there. The conclusion survives its own argument: the floor is for what clio DEPENDS on, a warning is
// for what it merely offers.
// From ENG-95986, 1.6.2.1: the Send email TEMPLATE message mode - `email.messageSource`, `email.template`
// and `email.templateEntity`. The descriptions above now advertise it, and an older server has no such
// members: its serializer DISCARDS them and answers success, leaving an element in the WRONG mode - no
// mode at all (which the platform runs as template mode with no template and fails with "Localizable
// template not found"), or a custom message with no body when a subject travelled with the template.
// EmailBlockExpectation's template-landed read-back still warns behind this floor, but a floor is the gate
// and the read-back is the evidence; the rule stays "moves when clio starts ADVERTISING behaviour the
// deployed server may not have", which is exactly this raise. 1.6.2.1 is the archive cut from the
// producing commit that carries the mode (crt-process-builder fe18ff3); every in-flight branch numbered
// below it at the time of the cut.
// Raised to 1.6.6.14 by ENG-99856: `subProcess.multiInstanceOptions`, the dotted per-item path on
// `elementParameter` / `sourceElementParameter`, and the refusals that go with them. The rule is the one
// that produced the 1.6.2.1 raise - it moves when clio starts ADVERTISING behaviour the deployed server
// may not have - and the failure mode here is the worse of the two shapes this contract knows: a new
// BLOCK riding on a KNOWN type is not refused by an older server, it is DISCARDED by its serializer while
// the call answers success. So a caller on an older package asks for a multi-instance element, is told
// "success", and has an ordinary single-call element with nothing anywhere saying a block was dropped.
// The dotted path fails differently and just as quietly: an older server resolves `elementParameter` flat
// only, finds no parameter of that name and refuses - loudly, but naming a parameter rather than the
// package. 1.6.6.14 is the archive cut from crt-process-builder 13bd2a2.
// Raised to 1.6.6.30 by ENG-92711: the Script task (`type:"scriptTask"` + its `scriptTask` block), the
// process-level `usings[]` and `methods`, and the `addUsing` / `removeUsing` / `setMethods` operations. The
// same silent-discard shape once more: the scriptTask TYPE and the three operations are refused loudly by
// an older server, but a build's top-level `usings[]` and `methods` - and a `scriptTask` block riding a
// setElement beside another field - are dropped by
// its serializer while the call answers success, and the process then fails its compile on a namespace
// nobody knows was lost.
// Raised to 1.6.6.40 by ENG-91844: `sourceColumn` (mappings, changeData/addData/openEditPage values,
// openEditPage recordId), a filter's `elementParameter.column` and the `[#Element.Parameter.Column#]` name in a
// condition or formula body - ONE column of a record another element returned. Same failure shape as the
// multi-instance raise: an older server's serializer DISCARDS both fields and answers success, so the source
// silently widens to the WHOLE record - a mapping is then refused for incompatible types naming a parameter
// rather than the package, and a filter compares its column against the record reference with no refusal at
// all - while the three-segment name is passed through verbatim and fails the platform's gate as "Expression
// expected". 1.6.6.40 is the first archive with sourceColumn.
// Raised to 1.6.6.77 by ENG-102114: a condition written BY NAME on the modify path (`addFlow` / `setFlow` /
// `setFlowCondition`) and the check of every hand-written `[#...#]` meta path - spelled as the platform writes it,
// prefix optional, and a column the read loads. A 1.6.6.40-1.6.6.76 server stores a modify-path `[#Name#]`
// verbatim, which the platform's gate then refuses as "Expression expected", and saves a correctly spelled meta
// path on a column the read does not load green, reading EMPTY at run time - the defect this raise closes.
// Convergence refuses everything below the bundled archive anyway; this floor is the gate in its degraded modes
// (an unreadable archive, a pre-release version). 1.6.6.77 is the first archive with both.
// Raised to 1.6.6.92 by ENG-102111: process tracing - the build's `isTracing` and the `setTracing` operation. An
// older server DISCARDS `isTracing` and answers success, so the process is built untraced and nothing says so, and
// refuses `setTracing` as an unsupported operation, which reads as a clio fault. 1.6.6.92 is the first archive
// with both.
// Raised to 1.6.6.99 by ENG-95984: the File and FileCollection parameter types and the two-level collection binder.
// An older server refuses `type: File` loudly, but it silently binds only the level an `addMapping` names, leaves a
// mirrored collection's items unbound and accepts a dotted mirror source, so a newer clio would describe binding rules
// the server does not apply. 1.6.6.99 is the first archive clio bundles with the types and the binder.
// Raised to 1.6.6.103 by ENG-96505: the fileProcessing element (Object attachments variant) - the
// `type:"fileProcessing"` token with its `fileProcessing` block, and the same block on setElement. An older server
// refuses the unknown TYPE loudly, and a setElement carrying ONLY a `fileProcessing` block loudly too ("specifies no
// field to change"); but beside another field it drops the block in silence and answers success - the same
// silent-discard shape - so that part of the edit is lost while nothing says so. And a generic userTask naming
// ObjectFileProcessingUserTask, which this clio's contract now steers to the new type, builds there an element with
// no file source that saves without error and fails at run time. The element first ships in 1.6.6.100. From 1.6.6.101
// it is written in the classic designer's stored form (a [#Lookup.<object>.<id>#] Script record constant,
// ConnectedObjectId typed Lookup) and describe decodes that formula back to {value, display}, so describing a
// designer-built record and sending it back holds; 1.6.6.103 also refuses moving the source or the target to another
// object while another element reads CreatedObjectFileIds, as the designer does. 1.6.6.100-1.6.6.102 were never
// released.
// Raised to 1.6.6.109 by ENG-96506: the Generated report and Process parameter variants of the fileProcessing
// element - its `report` and `files` groups, and the refusal of the generic userTask route for
// ReportFileProcessingUserTask and ProcessFileProcessingUserTask. A 1.6.6.103-1.6.6.104 server refuses both groups
// loudly ("not supported yet"), but it still takes the generic route for the two tasks and builds an element with no
// printable or no files that saves green and fails at run time, and it describes such an element as a plain userTask -
// so this clio's contract, which names both groups and refuses that route, would describe behaviour the server does
// not have. 1.6.6.105 was the first archive with both variants; 1.6.6.106 added the final-review fixes this contract
// also describes (clearFilter refused on a missing printable, the temporary-files notice for Variable parameters,
// the new describe issues), and 1.6.6.107 the core-reuse fixes (only the designer's text types as the file-name
// column, describe naming two run-time failures) and 1.6.6.109 the review fixes (a collection nested in another collection refused as the Files source, the current-contact macro refused on a report object's Id),
// so 1.6.6.109 was the floor. 1.6.6.104 shipped story-1 follow-ups only.
// Raised to 1.6.6.119 by ENG-103162: parameters[] and addParameter take itemProperties, the declared item shape of a
// Collection. The request contract has no extension-data bag, so a 1.6.6.109-1.6.6.116 server drops the member as an
// unknown key and saves a SHAPELESS collection with success: true - nothing refuses it, and a later mapping to one of
// the declared items fails instead. This clio's contract names the member, so the floor is the first archive that
// reads it (1.6.6.110-1.6.6.116 carried the SysFile storage work and its follow-ups, which this floor also covers; 1.6.6.117
// and 1.6.6.118 were superseded cuts of this work; 1.6.6.118 added that a described FileCollection keeps its item, and
// 1.6.6.119 that setParameter takes a re-sent Float on a parameter an older cut stored as the base Float as a no-op).
// Raised to 1.6.6.127 by ENG-95985: `email.attachments`, the Send email element's attachment rows. The member rides a
// KNOWN block, so a 1.6.6.119-1.6.6.125 server's serializer drops it and answers success: an email block that also
// sets another field saves with no attachment row and nothing says so, and an attachments-only setElement is refused
// as configuring nothing, in a message that does not name attachments. This clio's contract names the member (and its
// replace rule on modify), so the floor is the first archive that reads it. 1.6.6.126 was an experimental cut of this
// work that never left the stand.
// Raised to 1.6.6.140 by ENG-105549, and for a different kind of reason: clio sends no new member, but that archive
// TIGHTENS a refusal. The attachment-source walk behind the unscoped-files refusal now follows a map path the way both
// platform readers do, so an older server lets an email send, unscoped, a file source its walk did not reach, and
// answers success. A server-side change with a security character takes a literal rather than being left to
// convergence, which warns and proceeds when it cannot read the archive. 1.6.6.138 and 1.6.6.139 were cuts of this
// work that were never released.
// Raised to 1.6.6.150 by ENG-92710 for the Call web service element: the `webService` element type and its
// `webService` block (service, method, timeoutSeconds, ignoreErrors). An older server knows neither, so it refuses the
// type and the block as unknown, in a message that does not say the package is behind; the literal turns that into
// the install hint before anything is sent. 1.6.6.146-1.6.6.149 were cuts of this work that were never released.
// Raised to 1.6.6.153 by ENG-103990: `mergeFrom` on a process parameter (build parameters[], addParameter,
// setParameter). Like webService above, and unlike the members before it, it is NOT dropped in silence by any server this clio could otherwise
// reach: from 1.6.6.136 (ENG-95244) the server refuses an undeclared ProcessParameterDescriptor key, so a
// 1.6.6.152 one answers `mergeFrom` with an unknown-key refusal that does not say an update cures it. The raise is
// for the advertisement: this clio's contract names the member, so the floor is the first archive that reads it, and
// an older environment is refused up front with the install hint instead. 1.6.6.141, a second, different
// 1.6.6.146 (ENG-92710 cut its own) and 1.6.6.151 were cuts of this work that were never released.
// Raised to 1.6.6.162 by ENG-105557: `values` on a filter condition (several records of one lookup column, one In
// condition). For the same reason as mergeFrom: a 1.6.6.153 server refuses the undeclared FilterConditionDescriptor
// key in a message that does not say an update cures it, and this clio's contract names it.
// Raised to 1.6.6.186 by ENG-96034 for the Send chat message element: the `sendChatMessage` element type and its
// `chatMessage` block. An older server from 1.6.6.136 refuses both as undeclared keys, in a message that does not say an
// update cures it; the literal turns that into the install hint before anything is sent. 1.6.6.173 is another branch's
// cut (ENG-106378), never this work; 1.6.6.174 to 1.6.6.177 and 1.6.6.180 were cuts of this work that were never
// released, and 1.6.6.178, 1.6.6.179 and 1.6.6.181 to 1.6.6.185 were cut on the dynamic-case branches; this cut
// includes 1.6.6.185 (master bundles it).
// Raised to 1.6.6.187 by ENG-91849 for the Timer start element: the `timerStart` element type, its `timer` block and the
// `setTimer` operation. An older server from 1.6.6.136 refuses all three as undeclared keys, in a message that does not
// say an update cures it; the literal turns that into the install hint before anything is sent. This cut includes
// 1.6.6.186 (master bundles it).
// Raised to 1.6.6.268 by ENG-108506 for the Call Creatio.ai (Sub-agent) element: the `callCreatioAi` element type and its
// `creatioAi` block. An older server refuses both as undeclared keys, in a message that does not say an update cures it;
// the literal turns that into the install hint before anything is sent. This cut includes 1.6.6.264 (master bundles it).
// Raised to 1.6.6.274 by ENG-92722 for the five intermediate events: the timerWait, signalWait, signalThrow,
// messageWait and messageThrow element types and their blocks. An older server refuses them as undeclared keys or
// unsupported types, in a message that does not say an update cures it; the literal turns that into the install hint
// before anything is sent. This cut includes 1.6.6.272 (master bundles it).
// Raised to 1.6.6.275 by ENG-92722 with modify, which advertises setElement's in-place caption: an older server refuses
// elementUpdate.caption as an undeclared key, in a message that does not say an update cures it. Create advertises
// nothing new at 1.6.6.275; it moves so the three process write commands keep one floor and one install hint.
// Raised to 1.6.6.276 by ENG-92722 for the intermediate-event review fixes (a duplicate message name refused across every level, a dropped record-wait filter reported): an older server saves a second messageWait on a message name an
// event sub-process already catches, and drops a record wait's filter without saying so.
// Raised to 1.6.6.277 by ENG-92722 for the review minors: the duplicate message-name refusal counts only the
// elements the generator turns into a case, so a top-level message start no longer blocks a wait of its name (an
// older server refuses that wait), and each flow inside an event sub-process reports branchesOnActivityResult.
// Raised to 1.6.6.278 by ENG-92722 for the timer read-back: a timer with no wait of its own (a stored zero that a
// script assigns) reads back as an empty timerWait block, which create, addElement and setElement accept; an older
// server reads it back as a zero wait and then refuses that wait when it is sent back.
// Raised to 1.6.6.279 by ENG-92722 for the write confirmations: a write that adds or renames a signalThrow, and an
// in-place edit that removes a wait while runs of the version are parked, are refused until the request carries the
// user's yes (confirmSignalThrow / confirmRunningInstances, with errorCode on the refusal). An older server has
// neither member - it saves both writes without asking and refuses the confirmation itself as an undeclared key.
// Raised to 1.6.6.280 by ENG-92722 for the confirmation texts: a wait removal whose running instances cannot be
// counted is refused too, a write missing both confirmations asks both questions in one refusal, and every refusal
// tells an agent whose clio lacks the argument to update clio. An older server saves a wait removal it could not
// count and asks the two questions one call at a time.
// Raised to 1.6.6.281 by ENG-92722 for the reworded refusals: the throw question says the signal reaches the whole
// environment, the combined refusal says what each decline leads to, and a removal on a schema with no SysSchema.Id
// is refused as uncounted. 1.6.6.280 saves that removal without asking.
// Raised to 1.6.6.282 by ENG-92722 for the narrowed near matches of the unknown-type refusal: a customSignalStart or
// startCustomSignal token gets no "did you mean signalstart", and a token naming an unbuildable kind is offered only
// candidates of the same kind; the refusal texts are those of 1.6.6.281.
// ModifyBusinessProcessOptions and ModifyProcessAsNewVersionOptions take the same floor for these same reasons and
// point here instead of repeating them.
// Raised to 1.6.6.283 by ENG-92722 for the final review of the confirmation gates: the signal-throw gate
// and the running-instances reader are required by every write handler, several throws are asked about
// in one question with one grouped waiting count, a declined throw is dropped rather than renamed, the
// running-instances refusal names the runs it would strand, and the timer-unit hint names what
// 'expression' holds.
// Raised to 1.6.6.284 by ENG-92722 for the uncounted-runs wording: the running-instances refusal also says
// when the runs could not be counted, and on MSSQL written signal names that differ only in letter case all
// read the waiting count of the one group the database folds them into.
// Raised to 1.6.6.287 by ENG-92722 for the retest fixes: the throw question also counts the enabled processes
// that start on the signal and words a rename as a rename, the running-instances refusal reminds that a stranded
// run stays Running until someone cancels it, the terminate notice names captions and covers a throw inside its
// own inner parallel join, and a custom-signal start is refused as not buildable.
// Raised to 1.6.6.288 by ENG-92722 for the custom-signal narrowing: only a signal start whose 'signal' block names no
// record is refused as a custom-signal start; a wait, a throw or a record start that carries a signal name gets the
// ordinary key refusal, a wait or throw pointed at its own block. ProcessBlockKeyCheck gives the same answers.
// Raised to 1.6.6.289 by ENG-92722 for the start-count lower bound: when a run check fails for another reason than a
// missing version, the throw question says "at least N" processes start on the signal, or leaves the start count out
// when N is 0, instead of a count that read short; setSignal alone looks its target up by name.
// Raised to 1.6.6.290 by ENG-92722 for the full review round: the throw question also gives that lower bound when a
// name has more versions than the check reads or a missing version could not be confirmed, and a 'signal' block on
// any operation but setSignal and addElement is told that only setSignal reads it.
[RequiresPackage(BundledPackages.ProcessBuilderPackageName, "1.6.6.290",
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public sealed class CreateBusinessProcessOptions : EnvironmentOptions {
	/// <summary>Inline JSON process descriptor (name, caption, packageName, elements[], flows[], parameters[], mappings[], usings[], methods).</summary>
	public string DescriptorJson { get; set; } = string.Empty;

	/// <summary>Overrides the target package from the descriptor (the package the process is created in).</summary>
	public string PackageName { get; set; } = string.Empty;

	/// <summary>
	/// Runs every check the build runs before BuildProcess - the descriptor's keys, the preconfigured pages, the
	/// package floor - and stops there: nothing is written.
	/// </summary>
	public bool ResolveOnly { get; set; }

	/// <summary>
	/// Says the user agreed to the signals this write throws. Without it the server refuses a write that adds a
	/// signalThrow or renames one, because a throw reaches every run and signal start on the environment that waits
	/// for that name; nothing is saved and the answer carries <c>errorCode</c> signal-throw-confirmation-required.
	/// </summary>
	public bool ConfirmSignalThrow { get; set; }
}

/// <summary>
/// Builds a business process on a Creatio environment via the ProcessDesignService package.
/// </summary>
public interface ICreateBusinessProcessService {
	/// <summary>
	/// Builds and saves a business process from a declarative descriptor.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Build request (descriptor JSON content + optional overrides).</param>
	/// <returns>Structured build result with the created schema identity.</returns>
	CreateBusinessProcessResult BuildProcess(string environmentName, CreateBusinessProcessRequest request);

	/// <summary>
	/// Runs the checks <see cref="BuildProcess"/> runs before its one write, and stops there: the descriptor's keys
	/// and the preconfigured pages (site reads only). A refusal is the one the build would give before sending.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Build request (descriptor JSON content + optional overrides).</param>
	/// <returns>The process name and package the build would send.</returns>
	CreateBusinessProcessResolution ResolveProcess(string environmentName, CreateBusinessProcessRequest request);
}

/// <summary>What a resolve-only call checked: the process name and package the build would send.</summary>
/// <param name="Name">The descriptor's process name.</param>
/// <param name="PackageName">The package the process would be created in.</param>
public sealed record CreateBusinessProcessResolution(string Name, string PackageName);

/// <summary>
/// Default ProcessDesignService-backed implementation of <see cref="ICreateBusinessProcessService"/>.
/// </summary>
public sealed class CreateBusinessProcessService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	IProcessPageFactsChecker pageFactsChecker,
	ILogger logger)
	: ICreateBusinessProcessService {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <inheritdoc />
	public CreateBusinessProcessResolution ResolveProcess(string environmentName, CreateBusinessProcessRequest request) {
		JsonObject descriptor = PrepareDescriptor(environmentName, request, out _);
		return new CreateBusinessProcessResolution(ReadText(descriptor, "name"), ReadText(descriptor, "packageName"));
	}

	private static string ReadText(JsonObject descriptor, string key) =>
		descriptor[key] is JsonValue value && value.TryGetValue(out string text) ? text : null;

	// Every step before the one write, shared by the build and resolve-only, so a resolve-only refusal is the build's.
	private JsonObject PrepareDescriptor(string environmentName, CreateBusinessProcessRequest request,
			out EnvironmentSettings environmentSettings) {
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.DescriptorJson)) {
			throw new ArgumentException("Process descriptor content is required.", nameof(request));
		}

		environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		JsonObject descriptor = ParseDescriptor(request.DescriptorJson);
		// ENG-103085: before anything else reads the payload. A CrtProcessBuilder before 1.6.6.136 drops an undeclared
		// key without a word, so a misplaced one (a filter nested in readData) would save a process that ignores it; a
		// current one refuses it (ENG-95244), and this check still answers first, naming where the key belongs.
		ProcessBlockKeyCheck.Enforce(descriptor);
		if (!string.IsNullOrWhiteSpace(request.PackageNameOverride)) {
			descriptor["packageName"] = request.PackageNameOverride;
		}

		// Before the build, not after: a button or a data source the page does not have is accepted by the
		// server, saved, and only fails at run time by waiting forever. clio is the only side that can see the
		// page's merged buttons and data sources.
		ProcessPageCheckResult pageCheck = pageFactsChecker.CheckPreconfiguredPages(environmentName, descriptor);
		if (!string.IsNullOrWhiteSpace(pageCheck?.Error)) {
			throw new InvalidOperationException(pageCheck.Error);
		}
		foreach (string pageWarning in pageCheck?.Warnings ?? []) {
			logger.WriteWarning(pageWarning);
		}

		return descriptor;
	}

	public CreateBusinessProcessResult BuildProcess(string environmentName, CreateBusinessProcessRequest request) {
		JsonObject descriptor = PrepareDescriptor(environmentName, request, out EnvironmentSettings environmentSettings);
		ProcessWriteConsent.Apply(descriptor, ProcessWriteConsent.SignalThrowMember, request.ConfirmSignalThrow);
		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.BuildProcess, environmentSettings);
		// ProcessDesignService uses BodyStyle=Wrapped: the descriptor is wrapped under a "request" property.
		string requestBody = new JsonObject { ["request"] = descriptor }.ToJsonString();
		logger.WriteInfo($"Building process '{descriptor["name"]}' on '{environmentName}'...");

		SiteHttpResponse answer = SiteCall.Post(client, url, requestBody, maxAttempts: BuildProcessAttempts);
		if (answer.IsRefusedWithoutProcessing) {
			// Before the envelope is parsed: such an answer has no envelope (its body is empty, a page or plain text),
			// and a refusal status with no answer of the application proves BuildProcess did not run.
			SiteResponseCapture.RecordRefusalOfSoleWrite(answer, BuildProcessAttempts);
			throw new InvalidOperationException($"The environment refused BuildProcess without processing it (HTTP "
				+ $"{answer.StatusCode}), so the process was NOT created. Check the request's method, size, URL and media type.");
		}
		try {
			return ReadBuildProcessAnswer(answer.Body);
		}
		catch (InvalidOperationException exception) {
			// Every refusal below is this answer failing the call, so it is what the tool reports as the site's.
			if (exception is BuildProcessRefusedException { SaysNothingWasLeft: true } refused) {
				SiteResponseCapture.RecordRefusalThatLeftNothing(answer, BuildProcessAttempts,
					refused.AsksForConfirmation
						? DataWriteDiagnostic.ConfirmationRequiredAdvice
						: DataWriteDiagnostic.ApplicationLeftNothingAdvice);
			} else {
				SiteResponseCapture.RecordRefusal(answer);
			}
			throw;
		}
	}

	// CrtProcessBuilder's DescribeRollback ends a failed build with one of these tails when it asked the in-memory
	// schema manager for the process after the failure and found none (ClassifyLeftover None,
	// FindRegisteredSchemaUId over Manager.GetItems()): "nothing was left behind." after a save attempt, and from
	// 1.6.6.287 "nothing was saved." when the failure came before the save was attempted. Each is said only after
	// that check, so it is the application's statement that the call left nothing behind. After a save that was
	// sent and threw, that scan is weaker than a database read (APD-21147). Matched case-insensitively at the very
	// end: JoinSentences capitalises the tail after a full stop and keeps it lower-case after ';' or ':'.
	private const string NothingLeftBehindTail = "nothing was left behind.";
	private const string NothingSavedTail = "nothing was saved.";

	/// <summary>
	/// Whether a failed BuildProcess answer is the application's own statement that the call left nothing on the
	/// site (APD-21126): a confirmation gate refused before any save (errorCode signal-throw-confirmation-required
	/// or running-instances-confirmation-required), or the builder asked its in-memory schema manager after the
	/// failure and found nothing.
	/// "The draft has been rolled back" does not count: a CrtProcessBuilder before ENG-94374 said it before the
	/// rollback ran, and clio cannot tell which builder the site runs. An answer that names a schema came after a
	/// save, so it never counts.
	/// </summary>
	private static bool LeftNothing(BuildProcessResultDto result, bool asksForConfirmation) {
		if (asksForConfirmation) {
			return true;
		}
		string message = result.ErrorMessage?.TrimEnd();
		return string.IsNullOrWhiteSpace(result.SchemaUId) && message is not null
			&& (message.EndsWith(NothingLeftBehindTail, StringComparison.OrdinalIgnoreCase)
				|| message.EndsWith(NothingSavedTail, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// A BuildProcess answer that refused the build, with whether it says the call left nothing and whether the
	/// refusal is a question for the user.
	/// </summary>
	private sealed class BuildProcessRefusedException(string message, bool leftNothing, bool asksForConfirmation)
		: InvalidOperationException(message) {
		public bool SaysNothingWasLeft { get; } = leftNothing;
		public bool AsksForConfirmation { get; } = asksForConfirmation;
	}

	// BuildProcess is sent once and never retried: a retry after a timeout could create the process twice.
	private const int BuildProcessAttempts = 1;

	private static CreateBusinessProcessResult ReadBuildProcessAnswer(string responseBody) {
		// The response is parsed inside a try, for the reason ParseOperations just below parses the REQUEST inside
		// one: a body that is not this envelope makes JsonSerializer throw a message built for a developer — a
		// .NET type name and a byte offset — and this one reaches an agent, which cannot act on it. Worse, it
		// arrives on the one path where the caller most needs to know WHAT HAPPENED: a server-side serialization
		// failure returns a non-envelope body, so the write may or may not have landed and the exception says
		// nothing either way. Every other outcome here is already named (empty body, missing result, success
		// false); this was the one that leaked. Reported by manual testing on ENG-92713, hit by feeding a
		// described approval block back verbatim.
		BuildProcessResponseEnvelope envelope;
		try {
			envelope = JsonSerializer.Deserialize<BuildProcessResponseEnvelope>(responseBody, JsonOptions);
		} catch (JsonException exception) {
			string serverText = ProcessDesignServerFault.ReadServerText(responseBody);
			if (ProcessDesignServerFault.IsUnreadableRequest(serverText)) {
				throw new InvalidOperationException(
					"BuildProcess could not read the request, so the process was NOT created. A descriptor member "
					+ "carries a value of the wrong shape for its key; check the descriptor against get-tool-contract "
					+ "create-business-process." + ProcessDesignServerFault.ServerSaid(serverText), exception);
			}
			throw new InvalidOperationException(
				"BuildProcess returned a response clio could not read, so whether the process was created is "
				+ "UNKNOWN — re-read it with describe-business-process before deciding what to do. The parser "
				+ "detail is on the inner exception; it names a .NET type and a byte offset, which helps a "
				+ "developer reading a stack trace and is noise to the caller reading this."
				+ ProcessDesignServerFault.ServerSaid(serverText),
				exception);
		}

		envelope = envelope
			?? throw new InvalidOperationException("BuildProcess returned an empty response.");
		BuildProcessResultDto result = envelope.Result
			?? throw new InvalidOperationException("BuildProcess returned an unexpected response shape.");
		if (!result.Success) {
			// A failure that still names the schema came AFTER the save: today only a tracing switch that failed
			// behind a created process (ENG-102111). The process exists, so the build's warnings still apply - a
			// compile its script task owes must not vanish with the failure.
			string warnings = !string.IsNullOrWhiteSpace(result.SchemaUId) && result.Warnings is { Count: > 0 }
				? " " + string.Join(" ", result.Warnings)
				: string.Empty;
			bool asksForConfirmation = ProcessWriteConsent.IsRefusedBeforeWrite(result.ErrorCode, result.SchemaUId);
			throw new BuildProcessRefusedException(
				ProcessFormulaRefusal.WithRemedy(
					ProcessWriteConsent.WithErrorCode(result.ErrorMessage ?? "BuildProcess failed.", result.ErrorCode))
				+ warnings,
				LeftNothing(result, asksForConfirmation),
				asksForConfirmation);
		}

		return new CreateBusinessProcessResult(result.SchemaName, result.SchemaUId, result.Warnings);
	}

	private static JsonObject ParseDescriptor(string descriptorJson) {
		JsonNode? node;
		try {
			node = JsonNode.Parse(descriptorJson);
		} catch (JsonException exception) {
			throw new InvalidOperationException(
				$"Process descriptor is not valid JSON: {exception.Message}", exception);
		}

		return node as JsonObject
			?? throw new InvalidOperationException("Process descriptor must be a JSON object.");
	}

	#region DTOs (wire shape)

	private sealed class BuildProcessResponseEnvelope {
		[JsonPropertyName("BuildProcessResult")]
		public BuildProcessResultDto? Result { get; set; }
	}

	private sealed class BuildProcessResultDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("schemaUId")]
		public string? SchemaUId { get; set; }

		[JsonPropertyName("schemaName")]
		public string? SchemaName { get; set; }

		[JsonPropertyName("errorMessage")]
		public string? ErrorMessage { get; set; }

		// Declared because an undeclared member is dropped without a trace, and this is the one field that says a
		// refusal is a question for the user rather than a fault: signal-throw-confirmation-required. Absent on a
		// CrtProcessBuilder before the confirmation gate, and on every answer that is not such a refusal.
		[JsonPropertyName("errorCode")]
		public string? ErrorCode { get; set; }

		[JsonPropertyName("warnings")]
		public List<string>? Warnings { get; set; }
	}

	#endregion
}

/// <summary>
/// Builds a business process from an inline JSON descriptor and prints the structured result.
/// </summary>
public class CreateBusinessProcessCommand(
	ICreateBusinessProcessService createBusinessProcessService,
	IProcessDescriber processDescriber,
	ILogger logger)
	: Command<CreateBusinessProcessOptions> {
	/// <inheritdoc />
	public override int Execute(CreateBusinessProcessOptions options) {
		try {
			ArgumentNullException.ThrowIfNull(options);
			if (string.IsNullOrWhiteSpace(options.Environment)) {
				throw new InvalidOperationException("Environment name is required.");
			}

			if (string.IsNullOrWhiteSpace(options.DescriptorJson)) {
				throw new InvalidOperationException("A process descriptor is required.");
			}

			if (options.ResolveOnly) {
				CreateBusinessProcessResolution resolution = createBusinessProcessService.ResolveProcess(
					options.Environment,
					new CreateBusinessProcessRequest(options.DescriptorJson, options.PackageName,
						options.ConfirmSignalThrow));
				// Resolve-only never reaches the package, so it cannot ask the package's own questions. A throw the
				// user has not confirmed is the one it can foresee: the write is then refused for the user's yes,
				// and "passed every check" beside that would read as a green light.
				logger.WriteInfo(!options.ConfirmSignalThrow && ProcessWriteConsent.AddsSignalThrow(options.DescriptorJson)
					? $"Resolve-only: process '{resolution.Name}' (package '{resolution.PackageName}') passed the checks "
						+ "clio runs before sending, but it adds a signal throw: the write will ask for the user's "
						+ "confirmation (errorCode signal-throw-confirmation-required) and saves nothing until it is sent "
						+ "again with confirm-signal-throw=true after the user said yes. BuildProcess was not called and "
						+ "nothing was written."
					: $"Resolve-only: process '{resolution.Name}' (package '{resolution.PackageName}') "
						+ "passed every check the build runs before sending; BuildProcess was not called and nothing "
						+ "was written.");
				foreach (string warning in ProcessParameterBindingWarnings.ForDescriptor(options.DescriptorJson)) {
					logger.WriteWarning(warning);
				}
				return 0;
			}

			CreateBusinessProcessResult result = createBusinessProcessService.BuildProcess(
				options.Environment,
				new CreateBusinessProcessRequest(options.DescriptorJson, options.PackageName,
					options.ConfirmSignalThrow));
			logger.WriteInfo($"Process '{result.SchemaName}' created (UId: {result.SchemaUId}).");
			// Written as WARNINGS on a SUCCESSFUL build, the same way the modify path reports its own: these are
			// outcomes that applied and are not what a caller would assume, so dropping them would leave the caller
			// believing the formula was checked when it was not.
			foreach (string warning in result.Warnings ?? []) {
				logger.WriteWarning(warning);
			}
			WarnOnParameterBindings(options);
			// Verification runs AFTER the write landed, so it must never change the outcome the caller sees.
			// Inside Execute's blanket catch a throw here would report a succeeded operation as failed, and on a
			// tool that grants and revokes live permissions that invites a retry: a duplicate schema on create, a
			// re-applied replace on modify.
			// The read-back is handed out BEFORE the guards run, so a guard that throws after a successful read still
			// leaves the digest something to report.
			ErrorOr<DescribeProcessResult>? saved = null;
			bool readFailureReported = false;
			try {
				readFailureReported = WarnOnDiscardedConfigurationBlocks(options, result.SchemaName, out saved);
			} catch (Exception verification) {
				logger.WriteWarning(
					$"The process was created, but verifying its configuration failed: {verification.Message}. Re-read it with describe-business-process mode=full before reporting a grant or revoke as applied.");
			}
			// The digest rides the SAME read-back as the guards (ENG-103023), so a create reads the process once.
			if (saved is { } readBack) {
				ProcessWriteDigest.Report(logger, readBack, versionFactsRead: true,
					readFailureReported: readFailureReported);
			} else if (readFailureReported) {
				// A guard already said why nothing could be read back; a second warning would repeat it.
			} else if (string.IsNullOrWhiteSpace(result.SchemaName)) {
				logger.WriteWarning("The process was created, but the environment named no process to summarize. "
					+ "describe-business-process mode=summary confirms the saved state.");
			} else {
				// Neutral on purpose: a guard that threw may have done so before any read was attempted.
				logger.WriteWarning("The process was created, but no summary of it is returned. "
					+ "describe-business-process mode=summary confirms the saved state.");
			}
			return 0;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	// A process-parameter mapping is a binding, not a flow-time assignment, and nothing on the server says when two
	// of them collide or when one points at a branch some start never runs (ENG-103081). It runs after the write
	// landed, so like the guards it must never turn this success into a failure.
	private void WarnOnParameterBindings(CreateBusinessProcessOptions options) {
		try {
			foreach (string warning in ProcessParameterBindingWarnings.ForDescriptor(options.DescriptorJson)) {
				logger.WriteWarning(warning);
			}
		} catch (Exception analysis) {
			logger.WriteWarning($"The process was created, but checking its parameter mappings failed: {analysis.Message}.");
		}
	}

	// A server that predates a block DISCARDS it and still answers success:true, so a build can report a
	// configured element that is in fact empty. Read the saved process back ONCE and check every block the
	// payload carried: two guards issuing byte-identical describes would double the latency and the retry
	// budget of the success path for a payload that configures both. See EmailBlockExpectation /
	// AccessRightsBlockExpectation for why this is behavioural rather than version-based.
	// This used to say "only runs when the descriptor actually carried a block, so the ordinary path pays
	// nothing", and the flow label made that false: ANY descriptor with one labelled flow now performs the
	// round trip, and the guidance says LABEL EVERY BRANCH, so it is the COMMON path rather than the
	// exception. The trade is deliberate - one extra read buys the only signal that a label landed, which
	// is what lets the package floor stay where it is - but it has a visible cost worth stating: a describe
	// that fails for reasons of its own now emits "Could not verify ..." on a build where the caller
	// previously saw a clean success. A descriptor with no blocks AND no labels used to short-circuit here; since
	// ENG-103023 the read-back always runs, because the same read is the post-write summary the caller gets
	// instead of a describe of its own - the guards below still run only when the descriptor asked for them.
	// Hands out the read-back for the digest (null when there was nothing to read back) as soon as it is taken,
	// and returns whether the reply already says why there is no read-back (a guard warned that it failed or could not be taken, or a caller was not read back), so the digest does not say it twice.
	private bool WarnOnDiscardedConfigurationBlocks(CreateBusinessProcessOptions options,
		string? schemaName, out ErrorOr<DescribeProcessResult>? readBack) {
		readBack = null;
		BlockExpectationIntent intent = BlockExpectationIntent.FromDescriptor(options.DescriptorJson);
		// The Approval element has the same silent-drop failure, so master's guard verifies it
		// from the SAME read-back rather than a second one - the describe below is the expensive
		// part. Email needs no separate expectation here: ReportDescribed covers it from intent.
		IReadOnlyList<ApprovalBlockExpectation.ApprovalExpectation> expectedApproval =
			ApprovalBlockExpectation.FromDescriptor(options.DescriptorJson);
		// Flow labels ride the SAME read-back for the same reason: a package that PREDATES the label
		// declares no `label` member on a flow and discards it, silently, on a build that answers success.
		IReadOnlyList<FlowLabelExpectation.FlowLabel> expectedLabels =
			FlowLabelExpectation.FromDescriptor(options.DescriptorJson);
		bool guarded = !(intent.IsEmpty && expectedApproval.Count == 0 && expectedLabels.Count == 0);

		if (string.IsNullOrWhiteSpace(schemaName)) {
			// Nothing to read back against. Silence here would be indistinguishable from a verified success.
			const string noName = "the operation returned no process name to read back";
			bool rightsWarned = BlockExpectationReporter.WarnAccessRightsUnverified(logger, intent, noName);
			bool labelsWarned = BlockExpectationReporter.WarnFlowLabelsUnverified(logger, expectedLabels, noName);
			return rightsWarned || labelsWarned;
		}
		// A read would pin a CALLER to its callees' current parameters (ENG-103165), so a caller is read back only
		// when a guard needs the read, as before ENG-103023. The reply says why there is no summary.
		if (!guarded && ProcessWriteDigest.DescriptorCallsAnotherProcess(options.DescriptorJson)) {
			logger.WriteInfo(ProcessWriteDigest.CallerNotReadBack);
			return true;
		}

		// Version facts ARE read, best-effort on a short budget: the guards consume elements[] only, but the digest
		// tells the caller which version it just wrote and whether that version is the one that runs.
		ErrorOr<DescribeProcessResult> described = ProcessWriteDigest.Read(processDescriber,
			new ProcessIdentity(schemaName, null, null), includeVersionFacts: true);
		readBack = described;
		if (!guarded) {
			return false;
		}
		if (described.IsError) {
			// An unreadable description is not evidence of a drop, so this never fails the command. It is not
			// silence either when access rights were requested: that guard is the only automated check that a
			// grant or revoke actually landed, and reporting "verified" and "could not check" identically would
			// let an unapplied revoke pass as applied.
			bool rights = BlockExpectationReporter.WarnAccessRightsUnverified(logger, intent,
				described.FirstError.Description);
			bool labels = BlockExpectationReporter.WarnFlowLabelsUnverified(logger, expectedLabels,
				described.FirstError.Description);
			return rights || labels;
		}

		BlockExpectationReporter.ReportDescribed(logger, described.Value, intent);

		string? droppedApproval = ApprovalBlockExpectation.BuildWarning(
			ApprovalBlockExpectation.Missing(described.Value, expectedApproval));
		if (droppedApproval is not null) {
			logger.WriteWarning(droppedApproval);
		}

		// A package that predates the body-macro feature stores the [[…]] placeholders verbatim and still answers
		// success, so the read-back is the only place the un-resolved body surfaces — the element reports a body but
		// describe returns none (a healthy build decodes the tokens back into a non-null [[…]] body, so the presence
		// of [[ in the read-back is NOT the signal). Reuses the description already pulled above.
		string? unresolved = EmailBlockExpectation.BuildMacroWarning(
			EmailBlockExpectation.UnresolvedBodyMacros(
				described.Value, EmailBlockExpectation.MacroBodyElements(options.DescriptorJson)));
		if (unresolved is not null) {
			logger.WriteWarning(unresolved);
		}

		BlockExpectationReporter.ReportFlowLabels(logger, described.Value, expectedLabels);
		return false;
	}
}

/// <summary>
/// Request payload for building a business process.
/// </summary>
/// <param name="DescriptorJson">The JSON descriptor content (BuildProcessRequest shape).</param>
/// <param name="PackageNameOverride">Optional package name that overrides the descriptor's <c>packageName</c>.</param>
public sealed record CreateBusinessProcessRequest(string DescriptorJson, string? PackageNameOverride = null,
	bool ConfirmSignalThrow = false);

/// <summary>
/// Structured result of a business-process build.
/// </summary>
/// <param name="SchemaName">Final schema name of the created process.</param>
/// <param name="SchemaUId">UId of the created process schema.</param>
/// <param name="Warnings">
/// Caveats about a build that SUCCEEDED. The two cases this used to name — an unrecognised macro family, and
/// an expression whose macros could not be resolved so its result type went unchecked — are GONE: they were the
/// package's own formula notices and went with its validator, and an unrecognised family is now REFUSED by the
/// platform's pre-save gate rather than warned about. What still arrives here is the connection notices
/// (a column that is not registered, one resolved from a system setting, one CLEARED by a retarget) and the
/// pre-configured-page sync notices. <c>null</c> or empty when there are none, and always <c>null</c> against a
/// server predating the member — which is why the two tests on this member assert the absent case separately.
/// </param>
public sealed record CreateBusinessProcessResult(string? SchemaName, string? SchemaUId,
	IReadOnlyList<string>? Warnings = null);
