using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using ErrorOr;
using Clio.UserEnvironment;

namespace Clio.Command;

/// <summary>
/// Options for saving an edited business process as a NEW VERSION via the ProcessDesignService package.
/// Consumed by the MCP <c>modify-business-process-as-new-version</c> tool, which sets these properties directly.
/// </summary>
// The floor is a MISSING OPERATION, not a changed input form — a stricter case than the sibling literals on
// Create/Modify, and the reason this one cannot be presence-only. ModifyProcessAsNewVersion first exists in the
// 1.6.1.0 archive; an environment on any earlier package answers the route with a 404 rather than a contract
// error, so without the literal the caller would see a transport failure instead of "your package is behind".
// The guard fixture asserts the shipped archive satisfies this literal, so clio can never demand a version it
// does not itself carry.
//
// From ENG-95986 the literal is 1.6.2.1, for the SAME reason Create/Modify moved: the operations vocabulary this
// route shares with modify-business-process now advertises `email.messageSource` / `email.template` /
// `email.templateEntity`, and a server below 1.6.2.1 has no such members - its serializer discards them and the
// version is saved with an element in NO message mode, answering success. Create/Modify at least read the
// element back and warn (EmailBlockExpectation); this route runs no read-back at all, so the floor is the only
// thing standing between the caller and a silently wrong version. The lockout argument that kept it at 1.6.1.0
// for one review round (refusing the whole versioning route on a 1.6.1.x environment for a field most
// operations arrays never carry) no longer buys anything: BundledPackageConvergence already refuses every
// environment below the archive clio ships (1.6.2.1 when this was written) on this same
// command, so the raise adds no refusal in
// normal mode and is the one fail-closed refusal left in convergence's degraded warn-and-allow modes.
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
// their texts, to 1.6.6.284 for the uncounted-runs wording, to 1.6.6.287 for the retest fixes, to 1.6.6.288 for the custom-signal narrowing, to 1.6.6.289 for the start-count lower bound, to 1.6.6.290 for the full review round and to 1.6.6.299 for the message start; the rationale is
// on CreateBusinessProcessOptions.
[RequiresPackage(BundledPackages.ProcessBuilderPackageName, "1.6.6.299",
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public sealed class ModifyProcessAsNewVersionOptions : EnvironmentOptions {
	/// <summary>Process code (schema Name) of the SOURCE. Provide exactly one of <see cref="ProcessName"/> or <see cref="ProcessUid"/>.</summary>
	public string ProcessName { get; set; } = string.Empty;

	/// <summary>Process schema UId of the SOURCE. Provide exactly one of <see cref="ProcessName"/> or <see cref="ProcessUid"/>.</summary>
	public string ProcessUid { get; set; } = string.Empty;

	/// <summary>
	/// Package the new version is saved into. Optional — absent lets the platform choose, which is the SOURCE's
	/// package when the caller may edit it and the design package otherwise. An INPUT rather than something
	/// derived, because a version does not inherit the root's package: cross-package families exist.
	/// </summary>
	public string PackageName { get; set; } = string.Empty;

	/// <summary>The SAME inline JSON operations array <c>modify-business-process</c> takes; empty is legal and yields a plain snapshot.</summary>
	public string OperationsJson { get; set; } = string.Empty;

	/// <summary>
	/// Says the user agreed to the signals this write throws. Without it the server refuses a write that adds a
	/// signalThrow or renames one, because a throw reaches every run and signal start on the environment that waits
	/// for that name; nothing is saved and the answer carries <c>errorCode</c> signal-throw-confirmation-required.
	/// </summary>
	public bool ConfirmSignalThrow { get; set; }
}

/// <summary>
/// Saves an edited copy of an existing business process as a new version via the ProcessDesignService package.
/// </summary>
public interface IModifyProcessAsNewVersionService {
	/// <summary>
	/// Applies the given operations to a CLONE of the source process and saves that clone as a new version.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Source identity, optional target package, and the operations JSON.</param>
	/// <returns>Structured result describing the created version.</returns>
	ModifyProcessAsNewVersionResult ModifyAsNewVersion(string environmentName,
		ModifyProcessAsNewVersionRequest request);
}

/// <summary>
/// Default ProcessDesignService-backed implementation of <see cref="IModifyProcessAsNewVersionService"/>.
/// </summary>
public sealed class ModifyProcessAsNewVersionService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	IProcessPageFactsChecker pageFactsChecker,
	ILogger logger)
	: IModifyProcessAsNewVersionService {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <inheritdoc />
	public ModifyProcessAsNewVersionResult ModifyAsNewVersion(string environmentName,
		ModifyProcessAsNewVersionRequest request) {
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.ProcessName) && string.IsNullOrWhiteSpace(request.ProcessUid)) {
			throw new ArgumentException("Either a process name or uid is required.", nameof(request));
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
		if (!string.IsNullOrWhiteSpace(request.PackageName)) {
			requestObject["packageName"] = request.PackageName;
		}
		// An ABSENT operations array is a legal request — a version that is a pure snapshot of the source — so
		// the empty case sends an empty array rather than being refused the way the in-place edit refuses it.
		requestObject["operations"] = ParseOperations(request.OperationsJson);
		// No running-instances consent here: a new version leaves the running instances on the old one.
		ProcessWriteConsent.Apply(requestObject, ProcessWriteConsent.SignalThrowMember, request.ConfirmSignalThrow);
		// ENG-103085: before anything else reads the payload. A CrtProcessBuilder before 1.6.6.136 drops an undeclared
		// key without a word, so a misplaced one (a filter nested in readData) would save a process that ignores it; a
		// current one refuses it (ENG-95244), and this check still answers first, naming where the key belongs.
		ProcessBlockKeyCheck.Enforce(requestObject["operations"]);

		// The SAME pre-check both sibling write paths run, and skipping it here was not a decision anyone made:
		// this path takes the identical operations vocabulary, so an invented button or data-source name survives
		// every server-side check on a version exactly as it does on an in-place edit, and shows itself only at
		// run time as a step that never completes.
		//
		// It matters MORE here, not less. An in-place edit that produces an unfinishable step can be edited
		// again; a version cannot be deleted, so the artifact carrying the bad reference is permanent, and the
		// caller is likely to activate it precisely because it looked like a clean snapshot.
		ProcessPageCheckResult pageCheck =
			pageFactsChecker.CheckPreconfiguredPages(environmentName, requestObject["operations"]);
		if (!string.IsNullOrWhiteSpace(pageCheck?.Error)) {
			throw new InvalidOperationException(pageCheck.Error);
		}
		foreach (string pageWarning in pageCheck?.Warnings ?? []) {
			logger.WriteWarning(pageWarning);
		}

		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.ModifyProcessAsNewVersion, environmentSettings);
		// ProcessDesignService uses BodyStyle=Wrapped: the request is wrapped under a "request" property.
		string requestBody = new JsonObject { ["request"] = requestObject }.ToJsonString();
		string processIdentity = string.IsNullOrWhiteSpace(request.ProcessName) ? request.ProcessUid : request.ProcessName;
		logger.WriteInfo($"Saving a new version of process '{processIdentity}' on '{environmentName}'...");

		// One attempt, as ExecutePostRequest sends it; the status is kept so a refusal before the save can prove no
		// version was created.
		SiteHttpResponse answer = SiteCall.Post(client, url, requestBody, maxAttempts: ModifyAsNewVersionAttempts);
		string responseBody = answer.Body;
		// Parsed inside a try, for the reason the in-place sibling added the same guard after a real incident
		// (ModifyBusinessProcessCommand, "Reported by manual testing on ENG-92713"): a body that is not this
		// envelope makes JsonSerializer throw a message built for a developer - a .NET type name and a byte
		// offset - and this one reaches an agent, which cannot act on it. AGENTS.md records that a wrong
		// ProcessDesignService path returns an HTML error page, so `'<' is an invalid start of a value` is a
		// reachable outcome, not a hypothetical.
		//
		// The stakes are HIGHER here than on the in-place path. There the unexplained artifact is an edit that
		// may or may not have landed; here it may be a VERSION that is already persisted and that the platform
		// offers no way to delete. So the message says that explicitly rather than only "unknown".
		ResponseEnvelope? envelope;
		try {
			envelope = JsonSerializer.Deserialize<ResponseEnvelope>(responseBody, JsonOptions);
		} catch (JsonException exception) {
			string serverText = ProcessDesignServerFault.ReadServerText(responseBody);
			if (ProcessDesignServerFault.IsUnreadableRequest(serverText)) {
				throw new InvalidOperationException(
					"ModifyProcessAsNewVersion could not read the request, so NO version was created and the edit was "
					+ "NOT applied. An operation carries a value of the wrong shape for its key; check each operation "
					+ "against get-tool-contract modify-business-process-as-new-version before retrying."
					+ ProcessDesignServerFault.ServerSaid(serverText), exception);
			}
			throw new InvalidOperationException(
				"ModifyProcessAsNewVersion returned a response clio could not read, so whether a version was "
				+ "created is UNKNOWN - and a version that DID persist cannot be deleted. Re-read the process "
				+ "with describe-business-process mode=versions and check its versions[] before retrying, because a retry "
				+ "would allocate a second version rather than replace the first. The parser detail is on the "
				+ "inner exception; it names a .NET type and a byte offset, which helps a developer reading a "
				+ "stack trace and is noise to the caller reading this."
				+ ProcessDesignServerFault.ServerSaid(serverText),
				exception);
		}

		ResultDto result = (envelope
				?? throw new InvalidOperationException("ModifyProcessAsNewVersion returned an empty response."))
			.Result
			?? throw new InvalidOperationException("ModifyProcessAsNewVersion returned an unexpected response shape.");
		if (!result.Success) {
			if (IsRefusedBeforeWrite(result)) {
				// A question for the user, asked before the version is saved: the tool reports it as applying nothing.
				SiteResponseCapture.RecordRefusalThatLeftNothing(answer, ModifyAsNewVersionAttempts,
					DataWriteDiagnostic.ConfirmationRequiredAdvice);
			}
			throw new InvalidOperationException(BuildFailureMessage(result));
		}

		return new ModifyProcessAsNewVersionResult(result.VersionName, result.VersionSchemaUId, result.Version,
			result.IsActiveVersion, result.VersionRootSchemaUId, result.AppliedOperations, result.Warnings,
			result.LayoutChange?.ElementsClause());
	}

	// ModifyProcessAsNewVersion is sent once and never retried: a retry after a timeout could save a second version.
	private const int ModifyAsNewVersionAttempts = 1;

	// A pre-save question names no version: a refusal that names one, by UId or by name, is read as one that may
	// have left a version behind, whatever its code - the failure message then says the version exists.
	private static bool IsRefusedBeforeWrite(ResultDto result) =>
		ProcessWriteConsent.IsRefusedBeforeWrite(result.ErrorCode, result.VersionSchemaUId)
		&& string.IsNullOrWhiteSpace(result.VersionName);

	private static bool NamesVersion(ResultDto result) =>
		!string.IsNullOrWhiteSpace(result.VersionName) || !string.IsNullOrWhiteSpace(result.VersionSchemaUId);

	// A failure that still names a version is NOT a failed create: the version exists and the platform offers no
	// way to delete one, so dropping the name here would leave the caller unable to address something that is
	// really on their environment. Both cases travel on errorMessage, and only the identity tells them apart.
	//
	// This throw is where a refused version leaves clio, so anything not appended here is discarded. That is why
	// the operation diagnosis is relayed too: the server writes appliedOperations AND failedOperationIndex from
	// one Failure helper precisely so the two tell one story, and the tool's own [Description] points the caller
	// at modify-business-process's description, which promises the index. Dropping them left a 40-operation batch
	// refused at index 17 answering with a bare sentence, and the agent bisecting against a live environment -
	// which is the work splitting the field was meant to remove.
	private static string BuildFailureMessage(ResultDto result) {
		string message = ProcessWriteConsent.WithErrorCode(result.ErrorMessage ?? "ModifyProcessAsNewVersion failed.",
			result.ErrorCode);
		// Only when an operation actually refused. Absent means the failure was not an operation's - an identity
		// that did not resolve, a read-only package, the save itself - and inventing index 0 there would name a
		// descriptor that was never the problem.
		if (result.FailedOperationIndex.HasValue) {
			message += $" The operation at index {result.FailedOperationIndex.Value} is the one that refused.";
		}

		// The count is the recovery route for a caller that gets NO index, including one talking to a server too
		// old to send it, so it is reported whenever the server sent operations at all. It says how far the loop
		// got, nothing more: the server runs the operations on an unregistered in-memory clone and releases it in
		// a finally. Only a refusal from the operation loop or from the check before the save proves the save was
		// never attempted; a failed save names no version either, and the server's own sentence then says what
		// may be left, so the count stays neutral there. "Applied to the version draft" read as if a draft had
		// been left behind.
		if (result.AppliedOperations > 0) {
			message += !NamesVersion(result) && (result.FailedOperationIndex.HasValue || IsRefusedBeforeWrite(result))
				? $" {result.AppliedOperations} operation(s) had run on an in-memory copy of the process before the "
					+ "refusal; that copy was discarded, so nothing was saved and no version exists."
				: $" {result.AppliedOperations} operation(s) had run before the failure.";
		}

		// No layout question is ever asked on this path, so nothing here offers a way to re-send. What the
		// server sends is a DESCRIPTION of the version's diagram, and on a failure that description belongs to
		// a version that may or may not exist - so only the element names travel, beside the sentence the
		// server's own warnings already carry.
		if (result.LayoutChange != null) {
			message += result.LayoutChange.ElementsClause();
		}

		if (NamesVersion(result)) {
			message += $" The version '{result.VersionName}' (UId: {result.VersionSchemaUId}) WAS created and "
				+ "still exists — a version cannot be deleted.";
		}

		// Relayed on the failure path too. warnings[] is a declared response member the package's own fixtures
		// pin as wire contract, and this throw is where a refused create leaves clio - so a warning not appended
		// here is discarded. It matters most on exactly the exits that name a version: the artifact exists, and
		// what the server has to say about it is part of what the caller must act on.
		if (result.Warnings is { Count: > 0 }) {
			message += " " + string.Join(" ", result.Warnings);
		}

		// Last, so the index, the applied count and a created version stay next to the platform's verdict
		// (APD-21134).
		return ProcessFormulaRefusal.WithRemedy(message);
	}

	private static JsonArray ParseOperations(string operationsJson) {
		if (string.IsNullOrWhiteSpace(operationsJson)) {
			return [];
		}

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

	private sealed class ResponseEnvelope {
		[JsonPropertyName("ModifyProcessAsNewVersionResult")]
		public ResultDto? Result { get; set; }
	}

	private sealed class ResultDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorMessage")]
		public string? ErrorMessage { get; set; }

		// Names a refusal that is a question for the user (signal-throw-confirmation-required); absent otherwise.
		[JsonPropertyName("errorCode")]
		public string? ErrorCode { get; set; }

		[JsonPropertyName("versionSchemaUId")]
		public string? VersionSchemaUId { get; set; }

		[JsonPropertyName("versionName")]
		public string? VersionName { get; set; }

		// Nullable so an OMITTED field stays absent instead of arriving as 0 / false. The read half of this
		// feature made three view columns nullable to hold exactly that line — 0 is a real answer there and
		// means "family root" — and the command below turns both of these into affirmative statements about
		// what the environment runs, which silence must not be allowed to make.
		[JsonPropertyName("version")]
		public int? Version { get; set; }

		[JsonPropertyName("isActiveVersion")]
		public bool? IsActiveVersion { get; set; }

		[JsonPropertyName("versionRootSchemaUId")]
		public string? VersionRootSchemaUId { get; set; }

		[JsonPropertyName("appliedOperations")]
		public int AppliedOperations { get; set; }

		// Nullable, and declared for the same reason the two above are: System.Text.Json discards an undeclared
		// member SILENTLY, so leaving this off the DTO dropped the diagnosis the server pays to produce at all
		// eleven of its refusal sites. int? rather than int because ABSENT and "index 0" are different answers -
		// 0 names the first descriptor, and a failure that was not an operation's sends nothing.
		[JsonPropertyName("failedOperationIndex")]
		public int? FailedOperationIndex { get; set; }

		[JsonPropertyName("warnings")]
		public List<string>? Warnings { get; set; }

		// Declared for the reason the two above are: an undeclared member is discarded silently, and this one
		// carries the only actionable part of a layout refusal - which elements to show the user.
		[JsonPropertyName("layoutChange")]
		public LayoutChangeRelay? LayoutChange { get; set; }
	}

	#endregion
}

/// <summary>
/// Saves an edited copy of a business process as a new version and prints the result.
/// </summary>
public class ModifyProcessAsNewVersionCommand(
	IModifyProcessAsNewVersionService modifyProcessAsNewVersionService,
	IProcessDescriber processDescriber,
	ILogger logger)
	: Command<ModifyProcessAsNewVersionOptions> {
	/// <inheritdoc />
	public override int Execute(ModifyProcessAsNewVersionOptions options) {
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

			// The SOURCE, read before the write, is what the digest compares the new version with (ENG-103023).
			ErrorOr<DescribeProcessResult> source = ProcessWriteDigest.Read(processDescriber,
				new ProcessIdentity(hasName ? options.ProcessName : null, hasUid ? options.ProcessUid : null, null));
			ModifyProcessAsNewVersionResult result = modifyProcessAsNewVersionService.ModifyAsNewVersion(
				options.Environment,
				new ModifyProcessAsNewVersionRequest(options.ProcessName, options.ProcessUid, options.PackageName,
					options.OperationsJson, options.ConfirmSignalThrow));
			// The number is printed only when the environment reported one: in this feature's vocabulary 0 means
			// the schema is a family ROOT, so a defaulted 0 standing in for an omitted field would state the
			// opposite of what a new version is.
			string version = result.Version is null ? "A new version" : $"Version {result.Version}";
			logger.WriteInfo(
				$"{version} '{result.VersionName}' created ({result.AppliedOperations} operation(s) "
				+ $"applied; UId: {result.VersionSchemaUId}; family root: {result.VersionRootSchemaUId}).");
			// Said on EVERY success, not only when it is surprising: the caller asked to save a version, and what
			// the environment RUNS is the one thing that did not change. Leaving it implicit is how an agent
			// concludes the edit is live and stops. An UNREPORTED flag gets a neutral sentence rather than the
			// reassuring one, because "the source still runs" is a claim about the environment that nothing
			// established.
			logger.WriteInfo(result.IsActiveVersion switch {
				true => "This version is reported ACTIVE — unexpected for a create; verify with "
					+ "describe-business-process.",
				false => "The version that ran before is still the actual one and keeps running. ASK THE USER to open "
					+ "this version and say whether to make it actual; call "
					+ $"set-active-business-process-version with version-uid {result.VersionSchemaUId} only once "
					+ "they have. Do not chain the two - a "
					+ "version is created inactive precisely so they get to look first.",
				null => "The environment did not report which version is actual — verify with "
					+ "describe-business-process before reporting what runs."
			});
			// Named on the SUCCESS path, where the server has no refusal message to carry them: the warning it
			// sends says the diagram is laid out afresh, and without these the user cannot be told which parts
			// of their picture that is about.
			if (!string.IsNullOrWhiteSpace(result.RedrawnElements)) {
				logger.WriteWarning($"The diagram of this version is laid out afresh.{result.RedrawnElements}");
			}
			foreach (string warning in result.Warnings ?? []) {
				logger.WriteWarning(warning);
			}
			ReportDigest(options, result, source);
			return 0;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	// The new version's summary and what it changed against its source, so the caller need not describe it to
	// confirm the save (ENG-103023). After the write landed, so nothing here may change the exit code.
	private void ReportDigest(ModifyProcessAsNewVersionOptions options, ModifyProcessAsNewVersionResult result,
		ErrorOr<DescribeProcessResult> source) {
		bool hasUid = Guid.TryParse(result.VersionSchemaUId, out _);
		if (!hasUid && string.IsNullOrWhiteSpace(result.VersionName)) {
			logger.WriteWarning("The version was saved, but the environment named no version to summarize. "
				+ "describe-business-process mode=summary confirms the saved state.");
			return;
		}
		ErrorOr<DescribeProcessResult> saved = ProcessWriteDigest.Read(processDescriber,
			new ProcessIdentity(hasUid ? null : result.VersionName, hasUid ? result.VersionSchemaUId : null, null),
			includeVersionFacts: true);
		// The new version has no earlier state of its own: the change list is relative to the version it was cut from.
		string sourceName = source.IsError ? null : source.Value?.Name;
		ProcessWriteDigest.Report(logger, saved, source, versionFactsRead: true,
			changesAgainst: $"the source version '{sourceName ?? options.ProcessName ?? options.ProcessUid}'");
	}
}

/// <summary>
/// Request payload for saving an edited process as a new version.
/// </summary>
/// <param name="ProcessName">Process code (schema Name) of the source.</param>
/// <param name="ProcessUid">Process schema UId of the source.</param>
/// <param name="PackageName">Package the version is saved into; empty lets the platform choose.</param>
/// <param name="OperationsJson">The JSON operations array content; empty yields a plain snapshot.</param>
/// <param name="ConfirmSignalThrow">Says the user agreed to the signals the version throws.</param>
public sealed record ModifyProcessAsNewVersionRequest(string ProcessName, string ProcessUid, string PackageName,
	string OperationsJson, bool ConfirmSignalThrow = false);

/// <summary>
/// Structured result of saving a process as a new version.
/// </summary>
/// <param name="VersionName">Name the PLATFORM composed (root + package + number), not one the caller chose.</param>
/// <param name="VersionSchemaUId">UId of the created version — how the caller addresses it later.</param>
/// <param name="Version">
/// The number the platform allocated (max in the target package + 1), or <c>null</c> when the environment did
/// not report one — never 0, which in this feature means the schema is a family root.
/// </param>
/// <param name="IsActiveVersion">
/// False on a successful create, or <c>null</c> when the environment did not report it. Reported rather than
/// assumed, so a caller can see that creating a version did not change what the environment executes — and
/// absent rather than false when nothing said so.
/// </param>
/// <param name="VersionRootSchemaUId">UId of the family ROOT. The family is FLAT — a version of a version still points at the root.</param>
/// <param name="AppliedOperations">Number of operations applied to the clone.</param>
/// <param name="Warnings">
/// Outcomes that applied but are not what the caller would assume. Never empty from a server that reports the
/// version is not the actual one, which is a caveat every create carries.
/// </param>
/// <param name="RedrawnElements">
/// The elements whose placement in this version is not the source's, as a ready sentence, or <c>null</c> when
/// the diagram came through recognisable. Never a question: this path creates the version either way.
/// </param>
public sealed record ModifyProcessAsNewVersionResult(string? VersionName, string? VersionSchemaUId, int? Version,
	bool? IsActiveVersion, string? VersionRootSchemaUId, int AppliedOperations,
	IReadOnlyList<string>? Warnings = null, string? RedrawnElements = null);
