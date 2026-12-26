using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.UserEnvironment;
using ErrorOr;

namespace Clio.Command;

/// <summary>
/// Options for editing an existing business process via the ProcessDesignService package.
/// Consumed by the MCP <c>modify-business-process</c> tool, which sets these properties directly.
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
//
// AND ONE PATCH LEVEL ABOVE IT, 1.6.0.1, for a preconfiguredPage promise only THIS command makes: a page
// change RECONCILES the element's data sources - the call must declare them, an undeclared one is REMOVED
// and reported, and the removal is REFUSED while another parameter still maps from it. Below 1.6.0.1 the
// same call is ACCEPTED with dataSources omitted, the previous page's DataSource_* parameter is carried
// onto a page that does not declare it, and the started instance never leaves Running: the completing
// button resolves the stored source name against the page the element is now on, finds nothing, and
// abandons the completion with no error - while describe-business-process still answers inSync:true, so
// nothing downstream shows it (ENG-95461, reproduced on a stand). The same "silently discards while
// answering success" shape as the paragraph above, one field over. 1.6.0.1 and not 1.6.0.0 because 1.6.0.0
// was stamped for the Approval delivery BEFORE that fix merged (crt-process-builder#46, restamped by #51),
// so it is the lowest archive carrying it - not because it is what this clio bundles. Create stays at
// 1.6.0.0: it cannot change an element's page, so nothing it advertises depends on this and its
// environments need no upgrade. The rule above is unchanged by the raise - a floor moves when clio starts
// ADVERTISING behaviour the deployed server may not have, and this description now does.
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
// Raised to 1.6.6.109 by ENG-96506 for the Generated report and Process parameter variants of the fileProcessing
// element; the rationale is recorded once, on CreateBusinessProcessOptions, and holds here unchanged.
// Raised to 1.6.6.119 by ENG-103162 for itemProperties on addParameter, and to 1.6.6.127 by ENG-95985 for
// email.attachments on addElement / setElement; the rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.140 by ENG-105549 for the tightened attachment-source walk behind the unscoped-files refusal (a
// security-character change, which takes a literal); the rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.150 by ENG-92710 for the webService element type and block on addElement / setElement; the
// rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.153 by ENG-103990 for mergeFrom on addParameter / setParameter; the rationale is on
// CreateBusinessProcessOptions.
// Raised to 1.6.6.162 by ENG-105557 for `values` on a setFilter / setElement filter condition; the rationale is on
// CreateBusinessProcessOptions.
// Raised to 1.6.6.186 by ENG-96034 for the sendChatMessage element type and its chatMessage block on addElement /
// setElement; the rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.187 by ENG-91849 for the timerStart element type and its timer block on addElement and the setTimer
// operation; the rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.268 by ENG-108506 for the callCreatioAi element type and its creatioAi block on addElement /
// setElement; the rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.274 by ENG-92722 for the five intermediate event element types and their blocks on addElement /
// setElement; the rationale is on CreateBusinessProcessOptions.
// Raised to 1.6.6.275 by ENG-92722 for setElement's elementUpdate.caption, then to 1.6.6.276 for the
// intermediate-event review fixes, to 1.6.6.277 for their review minors, to 1.6.6.278 for the empty timerWait
// read-back, to 1.6.6.279 for the write confirmations, to 1.6.6.280 for their texts, to 1.6.6.281 for the reworded
// refusals, to 1.6.6.282 for the narrowed near matches, to 1.6.6.283 for the required confirmation gates and
// their texts, to 1.6.6.284 for the uncounted-runs wording, to 1.6.6.287 for the retest fixes, to 1.6.6.288 for the custom-signal narrowing, to 1.6.6.289 for the start-count lower bound, to 1.6.6.290 for the full review round and to 1.6.6.297 for the message start; the rationale is
// on CreateBusinessProcessOptions.
[RequiresPackage(BundledPackages.ProcessBuilderPackageName, "1.6.6.297",
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public sealed class ModifyBusinessProcessOptions : EnvironmentOptions {
	/// <summary>Process code (schema Name) to edit. Provide exactly one of <see cref="ProcessName"/> or <see cref="ProcessUid"/>.</summary>
	public string ProcessName { get; set; } = string.Empty;

	/// <summary>Process schema UId to edit. Provide exactly one of <see cref="ProcessName"/> or <see cref="ProcessUid"/>.</summary>
	public string ProcessUid { get; set; } = string.Empty;

	/// <summary>Inline JSON operations array ([{op:addElement|removeElement|addFlow|removeFlow, …}]).</summary>
	public string OperationsJson { get; set; } = string.Empty;

	/// <summary>
	/// Says that re-drawing the diagram is intended. Without it the server REFUSES an edit that would
	/// re-draw the process rather than extend it, and answers with what it would have done instead.
	/// </summary>
	public bool ConfirmLayoutChange { get; set; }

	/// <summary>
	/// Says the user agreed to the signals this write throws. Without it the server refuses a write that adds a
	/// signalThrow or renames one, because a throw reaches every run and signal start on the environment that waits
	/// for that name; nothing is saved and the answer carries <c>errorCode</c> signal-throw-confirmation-required.
	/// </summary>
	public bool ConfirmSignalThrow { get; set; }

	/// <summary>
	/// Says the user agreed to remove a wait while runs of this process version are still running. Without it the
	/// server refuses such an edit, because a run stopped at a removed wait never continues; nothing is saved and
	/// the answer carries <c>errorCode</c> running-instances-confirmation-required.
	/// </summary>
	public bool ConfirmRunningInstances { get; set; }
}

/// <summary>
/// Edits an existing business process on a Creatio environment via the ProcessDesignService package.
/// </summary>
public interface IModifyBusinessProcessService {
	/// <summary>
	/// Applies the given operations to an existing process and saves it.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Modify request (process identity + operations JSON).</param>
	/// <returns>Structured result with the edited schema identity and applied-operation count.</returns>
	ModifyBusinessProcessResult ModifyProcess(string environmentName, ModifyBusinessProcessRequest request);
}

/// <summary>
/// Default ProcessDesignService-backed implementation of <see cref="IModifyBusinessProcessService"/>.
/// </summary>
public sealed class ModifyBusinessProcessService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	IProcessPageFactsChecker pageFactsChecker,
	ILogger logger)
	: IModifyBusinessProcessService {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <inheritdoc />
	public ModifyBusinessProcessResult ModifyProcess(string environmentName, ModifyBusinessProcessRequest request) {
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.ProcessName) && string.IsNullOrWhiteSpace(request.ProcessUid)) {
			throw new ArgumentException("Either a process name or uid is required.", nameof(request));
		}

		if (string.IsNullOrWhiteSpace(request.OperationsJson)) {
			throw new ArgumentException("Operations content is required.", nameof(request));
		}

		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));

		var requestObject = new JsonObject();
		if (!string.IsNullOrWhiteSpace(request.ProcessName)) {
			requestObject["name"] = request.ProcessName;
		}
		if (!string.IsNullOrWhiteSpace(request.ProcessUid)) {
			requestObject["uid"] = request.ProcessUid;
		}
		requestObject["operations"] = ParseOperations(request.OperationsJson);
		// ENG-103085: before anything else reads the payload. A CrtProcessBuilder before 1.6.6.136 drops an undeclared
		// key without a word, so a misplaced one (a filter nested in readData) would save a process that ignores it; a
		// current one refuses it (ENG-95244), and this check still answers first, naming where the key belongs.
		ProcessBlockKeyCheck.Enforce(requestObject["operations"]);
		// ALWAYS sent, true or false, because the server reads its ABSENCE as a third answer. A caller that
		// omits the member is one built before the gate existed and unable to answer a refusal, so the server
		// applies the edit rather than blocking a client that cannot respond; sending false is how this client
		// says it can. Omitting it when the user has not confirmed would therefore switch the gate off for
		// clio - the edit would be applied unasked, which is the one outcome the gate exists to prevent. An
		// older CrtProcessBuilder has no such member and DROPS it silently, which stays harmless: that server
		// never refuses on layout either.
		requestObject["confirmLayoutChange"] = request.ConfirmLayoutChange;
		ProcessWriteConsent.Apply(requestObject, ProcessWriteConsent.SignalThrowMember, request.ConfirmSignalThrow);
		ProcessWriteConsent.Apply(requestObject, ProcessWriteConsent.RunningInstancesMember,
			request.ConfirmRunningInstances);

		// Same reason as the build path: an invented button or data-source name survives every server-side check
		// and only shows itself at run time, as a step that never completes. The retarget path needs it most —
		// moving a step onto a page with fewer data sources is how a working element becomes an unfinishable one.
		ProcessPageCheckResult pageCheck =
			pageFactsChecker.CheckPreconfiguredPages(environmentName, requestObject["operations"]);
		if (!string.IsNullOrWhiteSpace(pageCheck?.Error)) {
			throw new InvalidOperationException(pageCheck.Error);
		}
		foreach (string pageWarning in pageCheck?.Warnings ?? []) {
			logger.WriteWarning(pageWarning);
		}

		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.ModifyProcess, environmentSettings);
		// ProcessDesignService uses BodyStyle=Wrapped: the request is wrapped under a "request" property.
		string requestBody = new JsonObject { ["request"] = requestObject }.ToJsonString();
		string processIdentity = string.IsNullOrWhiteSpace(request.ProcessName) ? request.ProcessUid : request.ProcessName;
		logger.WriteInfo($"Editing process '{processIdentity}' on '{environmentName}'...");

		// One attempt, as ExecutePostRequest sends it; the status is kept so a refusal before the save can prove the
		// edit applied nothing.
		SiteHttpResponse answer = SiteCall.Post(client, url, requestBody, maxAttempts: ModifyProcessAttempts);
		string responseBody = answer.Body;
		// The response is parsed inside a try, for the reason ParseOperations just below parses the REQUEST inside
		// one: a body that is not this envelope makes JsonSerializer throw a message built for a developer — a
		// .NET type name and a byte offset — and this one reaches an agent, which cannot act on it. Worse, it
		// arrives on the one path where the caller most needs to know WHAT HAPPENED: a server-side serialization
		// failure returns a non-envelope body, so the write may or may not have landed and the exception says
		// nothing either way. Every other outcome here is already named (empty body, missing result, success
		// false); this was the one that leaked. Reported by manual testing on ENG-92713, hit by feeding a
		// described approval block back verbatim.
		ModifyProcessResponseEnvelope envelope;
		try {
			envelope = JsonSerializer.Deserialize<ModifyProcessResponseEnvelope>(responseBody, JsonOptions);
		} catch (JsonException exception) {
			string serverText = ProcessDesignServerFault.ReadServerText(responseBody);
			if (ProcessDesignServerFault.IsUnreadableRequest(serverText)) {
				throw new InvalidOperationException(
					"ModifyProcess could not read the request, so the edit was NOT applied. An operation carries a "
					+ "value of the wrong shape for its key; check each operation against get-tool-contract "
					+ "modify-business-process." + ProcessDesignServerFault.ServerSaid(serverText), exception);
			}
			throw new InvalidOperationException(
				"ModifyProcess returned a response clio could not read, so whether the edit was applied is "
				+ "UNKNOWN — re-read the process with describe-business-process before deciding what to do. "
				+ "The parser detail is on the inner exception; it names a .NET type and a byte offset, which "
				+ "helps a developer reading a stack trace and is noise to the caller reading this."
				+ ProcessDesignServerFault.ServerSaid(serverText),
				exception);
		}

		envelope = envelope
			?? throw new InvalidOperationException("ModifyProcess returned an empty response.");
		ModifyProcessResultDto result = envelope.Result
			?? throw new InvalidOperationException("ModifyProcess returned an unexpected response shape.");
		if (!result.Success) {
			if (ProcessWriteConsent.IsRefusedBeforeWrite(result.ErrorCode, result.SchemaUId)) {
				// A question for the user, asked before the save: the tool reports it as applying nothing.
				SiteResponseCapture.RecordRefusalThatLeftNothing(answer, ModifyProcessAttempts,
					DataWriteDiagnostic.ConfirmationRequiredAdvice);
			}
			throw new InvalidOperationException(BuildFailureMessage(result));
		}

		return new ModifyBusinessProcessResult(result.SchemaName, result.SchemaUId, result.AppliedOperations,
			result.Warnings);
	}

	// ModifyProcess is sent once and never retried: a retry after a timeout could apply the edit twice.
	private const int ModifyProcessAttempts = 1;

	// Surfaced HERE or nowhere. The success record cannot carry a failure (it is only built on success), and the throw
	// is the only way a refused operation leaves clio — so discarding the index would leave the caller doing on the
	// client what the server split the field to stop them doing: bisecting the batch against a live environment.
	// Appended rather than woven in because the server's own sentence is the primary message and several guards name
	// neither endpoint.
	private static string BuildFailureMessage(ModifyProcessResultDto result) {
		string message = ProcessWriteConsent.WithErrorCode(result.ErrorMessage ?? "ModifyProcess failed.",
			result.ErrorCode);
		if (result.FailedOperationIndex.HasValue) {
			message += $" The operation at index {result.FailedOperationIndex.Value} is the one that refused.";
		}
		// A failure that still names the schema came AFTER the save: today only a tracing switch that failed behind a
		// saved edit (ENG-102111). The edit exists, so its layout report is a description rather than a question - the
		// re-send offer would invite repeating a batch that is already saved - and its warnings still apply: a compile
		// the saved script change owes must not vanish with the failure.
		bool saved = !string.IsNullOrWhiteSpace(result.SchemaUId);
		if (result.LayoutChange != null) {
			// A layout refusal before the save is not a failure to fix but a question to relay: the elements it is
			// about and the one word that makes it re-sendable. Without the element list a caller has the server's
			// sentence and no way to tell the user WHICH parts of their diagram move.
			message += saved ? result.LayoutChange.ElementsClause() : result.LayoutChange.RelaySentence();
		}
		if (saved && result.Warnings is { Count: > 0 }) {
			message += " " + string.Join(" ", result.Warnings);
		}
		// Last, so the index and the layout question stay next to the platform's verdict (APD-21134).
		return ProcessFormulaRefusal.WithRemedy(message);
	}

	private static JsonArray ParseOperations(string operationsJson) {
		JsonNode? node;
		try {
			node = JsonNode.Parse(operationsJson);
		} catch (JsonException exception) {
			throw new InvalidOperationException(
				$"Operations content is not valid JSON: {exception.Message}", exception);
		}

		return node as JsonArray
			?? throw new InvalidOperationException("Operations content must be a JSON array of operations.");
	}

	#region DTOs (wire shape)

	private sealed class ModifyProcessResponseEnvelope {
		[JsonPropertyName("ModifyProcessResult")]
		public ModifyProcessResultDto? Result { get; set; }
	}

	private sealed class ModifyProcessResultDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("schemaUId")]
		public string? SchemaUId { get; set; }

		[JsonPropertyName("schemaName")]
		public string? SchemaName { get; set; }

		[JsonPropertyName("appliedOperations")]
		public int AppliedOperations { get; set; }

		// Zero-based index of the operation that refused, when a single one did. Declared for the same reason
		// as warnings below — an undeclared member is dropped without a trace — and it matters more here,
		// because this is the only field on a FAILED edit that says which operation to look at. Nullable, and
		// the null carries meaning: the server sends none when the failure came after the operation loop (the
		// pre-save gate judging the whole schema, which is now the common failure), and an older
		// CrtProcessBuilder does not send the field at all. Both cases mean "no operation is to blame", which
		// is exactly why the server stopped overloading appliedOperations to answer this.
		[JsonPropertyName("failedOperationIndex")]
		public int? FailedOperationIndex { get; set; }

		[JsonPropertyName("errorMessage")]
		public string? ErrorMessage { get; set; }

		// Declared for the reason warnings below is: names a refusal that is a question for the user -
		// signal-throw-confirmation-required or running-instances-confirmation-required. Absent otherwise.
		[JsonPropertyName("errorCode")]
		public string? ErrorCode { get; set; }

		// Declared because an UNDECLARED member is dropped without a trace, and what travels here is precisely
		// the class of outcome a caller cannot otherwise see: a connection written to a column with no registry
		// row (invisible in the designer and to every registry-reading feature), and a cleared binding, which
		// vanishes from the read-back so that "cleared" and "never bound" become indistinguishable afterwards.
		// Absent on an older CrtProcessBuilder, which is why it stays nullable rather than defaulting to empty.
		[JsonPropertyName("warnings")]
		public List<string>? Warnings { get; set; }

		// Declared for the same reason as warnings: an undeclared member is dropped without a trace, and this
		// one carries the only actionable part of a layout refusal - which elements the caller has to show the
		// user. Absent on a CrtProcessBuilder that does not gate layout changes, which reads as "no question
		// was asked" and is exactly right there.
		[JsonPropertyName("layoutChange")]
		public LayoutChangeRelay? LayoutChange { get; set; }
	}

	#endregion
}

/// <summary>
/// Edits an existing business process from an inline JSON operations array and prints the result.
/// </summary>
public class ModifyBusinessProcessCommand(
	IModifyBusinessProcessService modifyBusinessProcessService,
	IProcessDescriber processDescriber,
	ILogger logger)
	: Command<ModifyBusinessProcessOptions> {
	/// <inheritdoc />
	public override int Execute(ModifyBusinessProcessOptions options) {
		try {
			ArgumentNullException.ThrowIfNull(options);
			if (string.IsNullOrWhiteSpace(options.Environment)) {
				throw new InvalidOperationException("Environment name is required.");
			}

			bool hasName = !string.IsNullOrWhiteSpace(options.ProcessName);
			bool hasUid = !string.IsNullOrWhiteSpace(options.ProcessUid);
			if (hasName == hasUid) {
				throw new InvalidOperationException(hasName
					? "Provide only one of --name or --uid, not both."
					: "One of --name or --uid is required.");
			}

			if (string.IsNullOrWhiteSpace(options.OperationsJson)) {
				throw new InvalidOperationException("An operations array is required.");
			}

			// Read BEFORE the write so the digest can say what the edit changed (ENG-103023). Best-effort: a failed
			// read only costs the change list, never the edit.
			ErrorOr<DescribeProcessResult> before = ProcessWriteDigest.Read(processDescriber,
				new ProcessIdentity(hasName ? options.ProcessName : null, hasUid ? options.ProcessUid : null, null));
			ModifyBusinessProcessResult result = modifyBusinessProcessService.ModifyProcess(
				options.Environment,
				new ModifyBusinessProcessRequest(options.ProcessName, options.ProcessUid, options.OperationsJson,
					options.ConfirmLayoutChange, options.ConfirmSignalThrow, options.ConfirmRunningInstances));
			logger.WriteInfo(
				$"Process '{result.SchemaName}' edited ({result.AppliedOperations} operation(s) applied; UId: {result.SchemaUId}).");
			// Written as WARNINGS on a SUCCESSFUL edit, deliberately. These are outcomes that applied and are not
			// what a caller would assume, so folding them into the success line (or dropping them, which is what
			// happened before) leaves the caller believing something that is not quite true.
			foreach (string warning in result.Warnings ?? []) {
				logger.WriteWarning(warning);
			}
			// Verification runs AFTER the write landed, so it must never change the outcome the caller sees.
			// Inside Execute's blanket catch a throw here would report a succeeded operation as failed, and on a
			// tool that grants and revokes live permissions that invites a retry: a duplicate schema on create, a
			// re-applied replace on modify.
			// The read-back is handed out BEFORE the guards run, so a guard that throws after a successful read still
			// leaves the digest something to report.
			ErrorOr<DescribeProcessResult>? saved = null;
			bool readFailureReported = false;
			try {
				readFailureReported = WarnOnDiscardedConfigurationBlocks(options, result.SchemaName, result.Warnings, before,
					out saved);
			} catch (Exception verification) {
				logger.WriteWarning(
					$"The edit was applied, but verifying its configuration failed: {verification.Message}. Re-read the process with describe-business-process mode=full before reporting a grant or revoke as applied.");
			}
			WarnOnParameterBindings(options, before, saved);
			// The digest rides the SAME read-back as the guards (ENG-103023).
			if (saved is { } readBack) {
				ProcessWriteDigest.Report(logger, readBack, before, versionFactsRead: true,
					readFailureReported: readFailureReported);
			} else if (!readFailureReported) {
				// Neutral on purpose: a guard that threw may have done so before any read was attempted. When a
				// guard already said why nothing could be read back, a second warning would repeat it.
				logger.WriteWarning("The edit was applied, but no summary of it is returned. "
					+ "describe-business-process mode=summary confirms the saved state.");
			}
			return 0;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	// A process-parameter mapping is a binding, not a flow-time assignment (ENG-103081): say when this edit replaced
	// one or bound a parameter to an element some start never reaches. Judged on the reads the command already took,
	// so it costs no round trip, and guarded like them: the edit already landed, so it must never fail the command.
	private void WarnOnParameterBindings(ModifyBusinessProcessOptions options, ErrorOr<DescribeProcessResult> before,
		ErrorOr<DescribeProcessResult>? saved) {
		try {
			foreach (string warning in ProcessParameterBindingWarnings.ForOperations(options.OperationsJson,
				before.IsError ? null : before.Value,
				saved is { IsError: false } savedRead ? savedRead.Value : null)) {
				logger.WriteWarning(warning);
			}
		} catch (Exception analysis) {
			logger.WriteWarning($"The edit was applied, but checking its parameter mappings failed: {analysis.Message}.");
		}
	}

	// Same silent-drop guard as the build path, for every guard an edit can trigger: a server predating a
	// feature DISCARDS its block and still answers success:true, so an edit can report an applied operation
	// whose configuration never landed. Read the saved process back ONCE and check every guard the payload
	// triggered: separate describes would double the latency and the retry budget of the success path. See
	// EmailBlockExpectation / AccessRightsBlockExpectation for why this is behavioural rather than
	// version-based.
	//
	// This used to say "check both" and "only runs when the operations actually carried a block". The flow
	// label made both false: there are three guards now, and the short-circuit below lets ANY operations
	// array carrying one labelled flow through - which the guidance ("LABEL EVERY BRANCH") makes the common
	// path rather than the exception. Its twin on CreateBusinessProcessCommand carries the same correction,
	// including the visible cost: a describe that fails for reasons of its own now emits "Could not verify
	// ..." where the caller previously saw a clean success.
	//
	// Since ENG-103023 the read-back always runs, even for an array with no blocks and no labels, because it is
	// also the post-write summary: the guards below still run only when the operations asked for them. Hands out
	// the read-back for the digest (null when there was no identity to read back by) as soon as it is taken, and
	// returns whether the reply already says why there is no read-back (a guard warned that it failed or could not be taken, or a caller was not read back), so the digest does not say it twice.
	private bool WarnOnDiscardedConfigurationBlocks(ModifyBusinessProcessOptions options,
		string? schemaName, IReadOnlyList<string>? serverWarnings, ErrorOr<DescribeProcessResult> before,
		out ErrorOr<DescribeProcessResult>? readBack) {
		readBack = null;
		BlockExpectationIntent intent = BlockExpectationIntent.FromOperations(options.OperationsJson);
		// The Approval element has the same silent-drop failure, so master's guard verifies it
		// from the SAME read-back rather than a second one - the describe below is the expensive
		// part. Email needs no separate expectation here: ReportDescribed covers it from intent.
		IReadOnlyList<ApprovalBlockExpectation.ApprovalExpectation> expectedApproval =
			ApprovalBlockExpectation.FromOperations(options.OperationsJson);
		// Flow labels ride the SAME read-back, and on THIS path the drop is worse than on the build path:
		// a modify is normally applied to a designer-authored process, where 84.9% of conditional flows
		// already carry a label, so a caller relabelling a branch against a package that PREDATES the label
		// is told the edit succeeded while the old label is still what is drawn.
		IReadOnlyList<FlowLabelExpectation.FlowLabel> expectedLabels =
			FlowLabelExpectation.FromOperations(options.OperationsJson);

		// An accessRights block on addElement is dropped by the server (it applies only email/performer).
		// That is by design, but the outcome the caller lives with is the same unconfigured element as a
		// silent drop, so say so rather than leaving them to discover it at run time.
		// EXCEPT when a setElement in the same array configures that element - which is precisely what the
		// warning tells the caller to do. Warning about it there would assert something false about a payload
		// this code recommends, and a warning that is wrong in the recommended workflow teaches callers to
		// ignore the whole family, including the true ones below.
		string? ignoredOnAdd = AccessRightsBlockExpectation.BuildAddElementWarning(
			[.. AccessRightsBlockExpectation.IgnoredOnAddElement(options.OperationsJson)
				.Except(intent.ConfiguredRights, StringComparer.OrdinalIgnoreCase)]);
		if (ignoredOnAdd is not null) {
			logger.WriteWarning(ignoredOnAdd);
		}
		// A setFilter/clearFilter carries no block, so it used to return here - and clearing the filter on a
		// Change access rights element is the single most dangerous edit this surface offers, because it moves
		// the element from narrowing to acting on EVERY record of its object. Read back for those too.
		bool guarded = !(intent.IsEmpty && expectedApproval.Count == 0 && expectedLabels.Count == 0);

		// The caller identifies the process by name OR uid, and an older CrtProcessBuilder may omit SchemaName
		// from the result, so falling back to the name alone would report "could not verify" for a modify-by-uid
		// that was fully verifiable - the UId was in hand the whole time.
		string code = string.IsNullOrWhiteSpace(schemaName) ? options.ProcessName : schemaName;
		if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(options.ProcessUid)) {
			// Nothing to read back against; silence would be indistinguishable from a verified success.
			const string noIdentity = "the edit returned no process identity to read back";
			bool rightsWarned = BlockExpectationReporter.WarnAccessRightsUnverified(logger, intent, noIdentity);
			bool labelsWarned = BlockExpectationReporter.WarnFlowLabelsUnverified(logger, expectedLabels, noIdentity);
			return rightsWarned || labelsWarned;
		}
		// A read would pin a CALLER to its callees' current parameters (ENG-103165), so a caller is read back only
		// when a guard or the process-parameter binding check needs the read, as before ENG-103023. The read BEFORE
		// the write pins nothing once the edit saves: the save drops the instance it built. When that read failed, whether the process
		// calls another one is unknown, and it is treated as a caller: a lost summary costs less than a pinned
		// caller. The reply says why there is no summary.
		string? notReadBack = guarded ? null : ProcessWriteDigest.WhyAnEditIsNotReadBack(options.OperationsJson, before);
		if (notReadBack is not null) {
			logger.WriteInfo(notReadBack);
			return true;
		}

		// Version facts ARE read, best-effort on a short budget: the guards consume elements[] only, but the digest
		// tells the caller whether the version it just edited is the one that runs.
		ErrorOr<DescribeProcessResult> described = ProcessWriteDigest.Read(processDescriber,
			new ProcessIdentity(string.IsNullOrWhiteSpace(code) ? null : code, options.ProcessUid, null),
			includeVersionFacts: true);
		readBack = described;
		if (!guarded) {
			return false;
		}
		if (described.IsError) {
			bool rights = BlockExpectationReporter.WarnAccessRightsUnverified(logger, intent,
				described.FirstError.Description);
			bool labels = BlockExpectationReporter.WarnFlowLabelsUnverified(logger, expectedLabels,
				described.FirstError.Description);
			return rights || labels;
		}

		BlockExpectationReporter.ReportDescribed(logger, described.Value, intent,
			before.IsError ? null : before.Value, serverWarnings);

		string? approvalWarning = ApprovalBlockExpectation.BuildWarning(
			ApprovalBlockExpectation.Missing(described.Value, expectedApproval));
		if (approvalWarning is not null) {
			logger.WriteWarning(approvalWarning);
		}

		BlockExpectationReporter.ReportFlowLabels(logger, described.Value, expectedLabels);
		return false;
	}
}

/// <summary>
/// Request payload for editing a business process.
/// </summary>
/// <param name="ProcessName">Process code (schema Name) to edit.</param>
/// <param name="ProcessUid">Process schema UId to edit.</param>
/// <param name="OperationsJson">The JSON operations array content.</param>
/// <param name="ConfirmLayoutChange">
/// Says that re-drawing the diagram is intended; without it the server refuses such an edit and reports what
/// it would have changed.
/// </param>
/// <param name="ConfirmSignalThrow">Says the user agreed to the signals the edit throws.</param>
/// <param name="ConfirmRunningInstances">Says the user agreed to remove a wait while runs are running.</param>
public sealed record ModifyBusinessProcessRequest(string ProcessName, string ProcessUid, string OperationsJson,
	bool ConfirmLayoutChange = false, bool ConfirmSignalThrow = false, bool ConfirmRunningInstances = false);

/// <summary>
/// Structured result of a business-process edit.
/// </summary>
/// <param name="SchemaName">Name (code) of the edited process schema.</param>
/// <param name="SchemaUId">UId of the edited process schema.</param>
/// <param name="AppliedOperations">Number of operations applied.</param>
/// <param name="Warnings">
/// Notices the applied operations raised — outcomes that SUCCEEDED but the caller has to know about, so a
/// successful edit is never silently different from what was asked for. <c>null</c> when there are none, or when
/// the target environment carries a package that does not report them.
/// </param>
public sealed record ModifyBusinessProcessResult(string? SchemaName, string? SchemaUId, int AppliedOperations,
	IReadOnlyList<string>? Warnings = null);
