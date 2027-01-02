using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ATF.Repository;
using ATF.Repository.Providers;
using Clio.Common;
using Clio.CreatioModel;
using ErrorOr;

namespace Clio.Command.ProcessModel;

/// <summary>Identifies a process by exactly one of code (Name), UId, or caption.</summary>
/// <param name="Code">Process code (schema Name), e.g. <c>UsrProcess_493d4c9</c>.</param>
/// <param name="UId">Process UId (GUID string).</param>
/// <param name="Caption">Process caption (display name).</param>
public sealed record ProcessIdentity(string Code, string UId, string Caption);

/// <summary>
/// Reads an existing process into a structured graph via the server-side <c>ProcessDesignService</c> package.
/// Element typing comes from the real object model (incl. the specific user-task schema name and parameter
/// value sources), so it is universal — no client-side GUID taxonomy. Requires the <c>CrtProcessBuilder</c>
/// package on the target environment.
/// </summary>
public interface IProcessDescriber {
	/// <summary>
	/// Resolves the process by the supplied identity and returns its server-built structured description.
	/// </summary>
	/// <param name="identity">The process identity (exactly one of code/uid/caption populated).</param>
	/// <param name="culture">Optional culture used to resolve localized captions.</param>
	/// <param name="includeVersionFacts">
	/// Whether to overlay the process library's version facts. Opt-OUT rather than opt-in because the
	/// describe command, whose output publishes them, must never be able to lose them by omission; the two
	/// read-back callers that consume <c>elements[]</c> alone pass <c>false</c>, since for them the facts cost
	/// an ATF session plus two DataService round-trips on a WRITE path and are then discarded.
	/// </param>
	/// <param name="bestEffort">
	/// Whether this read is a VERIFICATION of a write that already landed, in which case it gets one
	/// attempt and a short timeout instead of the full retry budget. A verification runs on the SUCCESS
	/// path - the caller treats an error as a caveat, never as a failure, because the write is committed
	/// either way - so spending three attempts at ten seconds stalls the common case to establish
	/// something the caller will report as unverified anyway. The population that pays the whole budget
	/// is the one these guards target: an environment whose DescribeProcess route is failing.
	/// </param>
	/// <returns>The structured description, or an error (not found / unreachable / server failure).</returns>
	ErrorOr<DescribeProcessResult> Describe(ProcessIdentity identity, string culture,
		bool includeVersionFacts = true, bool bestEffort = false);

	/// <summary>
	/// Reads ONLY the version standing of a process - no graph - as a best-effort read within
	/// <see cref="ProcessVersionLibReader.BestEffortReadBudget"/> (ENG-103023). For a write path that needs which
	/// version runs, not what any version does: set-active-process-version reads it before the activation.
	/// </summary>
	/// <param name="identity">The process identity (code or uid; a caption is resolved first).</param>
	/// <returns>
	/// A result carrying the identity and the version facts only (no elements, flows or parameters), or an error
	/// when the facts could not be established.
	/// </returns>
	ErrorOr<DescribeProcessResult> ReadVersionFacts(ProcessIdentity identity);
}

/// <inheritdoc cref="IProcessDescriber" />
public sealed class ServerProcessDescriber(
	IApplicationClient applicationClient,
	IDataProvider dataProvider,
	IServiceUrlBuilder serviceUrlBuilder,
	IProcessVersionLibReader versionLibReader) : IProcessDescriber {

	private const string DescribeErrorCode = "DescribeProcess";

	/// <summary>
	/// Upper bound on the caption candidates fetched for ranking.
	/// </summary>
	/// <remarks>
	/// The same number as <see cref="ProcessVersionLibReader.FamilyCap"/> and for the same stated reason: a
	/// caption belongs to a whole version family, so this read has the same unbounded-response risk on the
	/// same view. Above it the refusal message would also grow with the family, and it is returned into an
	/// MCP response as agent context.
	/// </remarks>
	private const int CaptionCandidateCap = ProcessVersionLibReader.FamilyCap;

	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <summary>
	/// Version facts nobody asked for.
	/// </summary>
	/// <remarks>
	/// Assigned rather than left alone on the opt-out path, so ADR choice 5's invariant survives it: the wire
	/// result deserializes into the same type as the read model, and a newer <c>CrtProcessBuilder</c> that
	/// already returns a <c>version</c> key would otherwise leave a server-supplied value standing while
	/// nothing in clio established it. It carries a warning because the one-directional contract on
	/// <see cref="DescribeProcessResult.VersionReadWarning"/> admits no absent value without one.
	/// </remarks>
	private static readonly ProcessVersionFacts VersionFactsNotRequested = new() {
		Warning = "the version facts were not requested for this read, so they were not established"
	};

	/// <inheritdoc />
	public ErrorOr<DescribeProcessResult> Describe(ProcessIdentity identity, string culture,
		bool includeVersionFacts = true, bool bestEffort = false) {
		ErrorOr<ResolvedIdentity> resolved = BuildIdentityPayload(identity);
		if (resolved.IsError) {
			return resolved.Errors;
		}
		JsonObject requestObject = resolved.Value.Payload;
		if (!string.IsNullOrWhiteSpace(culture)) {
			requestObject["culture"] = culture;
		}
		// This clio reads a condition over several lookup records as `values` (DescribedFilterCondition.Values), so it
		// asks for them. CrtProcessBuilder returns the list only on request: a clio that predates `values` drops the
		// member it does not know and would show a condition with no value, so without the flag the package describes
		// it as before - its first record, marked, with an incomplete decode. An older package ignores the flag.
		requestObject["readsFilterValues"] = true;

		string body = new JsonObject { ["request"] = requestObject }.ToJsonString();
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DescribeProcess);
		string responseBody;
		try {
			// A verification read-back is paid on the success path of EVERY labelled build and every
			// relabelling edit - the common case, since the create tool tells an agent to label every
			// branch. The full budget is three attempts at ten seconds, so a wedged environment stalls a
			// write that already committed for about half a minute and then reports only "could not
			// verify". One attempt at half the timeout is sound HERE and nowhere else: the caller already
			// treats IsError as a caveat rather than a failure.
			(int timeoutMs, int attempts) = bestEffort ? (5_000, 1) : (10_000, 3);
			responseBody = applicationClient.ExecutePostRequest(url, body, timeoutMs, attempts, 1);
		} catch (Exception e) {
			return Error.Failure(DescribeErrorCode, e.Message);
		}
		if (string.IsNullOrWhiteSpace(responseBody)) {
			return Error.Failure(DescribeErrorCode, "empty response from the server");
		}

		DescribeProcessResultEnvelope envelope;
		try {
			envelope = JsonSerializer.Deserialize<DescribeProcessResultEnvelope>(responseBody, JsonOptions);
		} catch (JsonException e) {
			return Error.Failure(DescribeErrorCode, $"could not parse server response: {e.Message}");
		}

		DescribeProcessWireResult result = envelope?.Result;
		if (result is null) {
			return Error.Failure(DescribeErrorCode, "unexpected server response shape");
		}
		if (!result.Success) {
			return Error.Failure(DescribeErrorCode, result.ErrorMessage ?? "describe-business-process failed on the server");
		}
		// Version facts are overlaid only here, after every refusal path: a described graph without them is
		// still a correct answer, but a version warning attached to an error would be noise.
		ApplyVersionFacts(result, includeVersionFacts
			? ReadVersionFacts(resolved.Value.Row, result.SchemaUId, bestEffort)
			: VersionFactsNotRequested);
		return result;
	}

	// A best-effort read (a write's success path) re-reads by UId on the short budget instead of reusing the row:
	// the row reuse below only saves a round trip, the budget is what bounds a stalled process library.
	private ProcessVersionFacts ReadVersionFacts(VwProcessLib resolvedRow, string describedSchemaUId,
		bool bestEffort) =>
		bestEffort
			? versionLibReader.Read(describedSchemaUId, ProcessVersionLibReader.BestEffortReadBudget)
			: ReadVersionFacts(resolvedRow, describedSchemaUId);

	/// <summary>
	/// Reads the version facts, reusing the row the caption arm already fetched when it is the same schema.
	/// </summary>
	/// <remarks>
	/// The caption arm has already read this schema's <c>VwProcessLib</c> row, which carries every field the
	/// facts need about the schema itself, so re-fetching it by UId is a round-trip that establishes nothing.
	/// The UId comparison is the guard that makes the reuse safe: describe was asked by the resolved NAME, so
	/// a server that answered for a different schema than the caption resolved to must not have the old row's
	/// version and active-version flag reported against it.
	/// </remarks>
	private ProcessVersionFacts ReadVersionFacts(VwProcessLib resolvedRow, string describedSchemaUId) =>
		resolvedRow is not null
		&& Guid.TryParse(describedSchemaUId, out Guid describedUId)
		&& resolvedRow.UId == describedUId
			? versionLibReader.Read(resolvedRow)
			: versionLibReader.Read(describedSchemaUId);

	/// <inheritdoc />
	public ErrorOr<DescribeProcessResult> ReadVersionFacts(ProcessIdentity identity) {
		ProcessVersionFacts facts;
		if (!string.IsNullOrWhiteSpace(identity.UId)) {
			facts = versionLibReader.Read(identity.UId.Trim(), ProcessVersionLibReader.BestEffortReadBudget);
		} else if (!string.IsNullOrWhiteSpace(identity.Code)) {
			facts = versionLibReader.ReadByName(identity.Code, ProcessVersionLibReader.BestEffortReadBudget);
		} else {
			ErrorOr<ResolvedIdentity> resolved = BuildIdentityPayload(identity);
			if (resolved.IsError) {
				return resolved.Errors;
			}
			if (resolved.Value.Row is null) {
				return Error.Failure(DescribeErrorCode, "the process identity could not be resolved");
			}
			facts = versionLibReader.Read(resolved.Value.Row.UId.ToString(),
				ProcessVersionLibReader.BestEffortReadBudget);
		}
		if (facts.Version is null && facts.ActiveVersionSchemaUId is null) {
			return Error.Failure(DescribeErrorCode, facts.Warning ?? "the version facts were not established");
		}
		DescribeProcessResult result = new() { Name = identity.Code, SchemaUId = identity.UId };
		ApplyVersionFacts(result, facts);
		return result;
	}

	/// <summary>
	/// Overlays the process library's version facts onto a described graph.
	/// </summary>
	/// <remarks>
	/// Every member is assigned, the failure path included. The wire result deserializes into this same type,
	/// so a newer <c>CrtProcessBuilder</c> that already returns a <c>version</c> key would otherwise bind it
	/// to the property and leave a server-supplied value standing next to a warning that says the facts were
	/// NOT established. The process library is the authority for now (ADR choice 5), and <c>activeVersionSource</c>
	/// says so in the output. The day the server becomes the authority, this method is what has to change —
	/// and <see cref="DescribedProcessVersion"/> then needs an overflow bag, which it does not need while
	/// clio is the only thing that builds those entries.
	/// </remarks>
	private static void ApplyVersionFacts(DescribeProcessResult result, ProcessVersionFacts facts) {
		result.Version = facts.Version;
		result.IsActiveVersion = facts.IsActiveVersion;
		result.ActiveVersionSchemaUId = facts.ActiveVersionSchemaUId;
		result.ActiveVersionName = facts.ActiveVersionName;
		result.VersionRootSchemaUId = facts.VersionRootSchemaUId;
		result.ActiveVersionSource = facts.ActiveVersionSource;
		result.VersionReadWarning = facts.Warning;
		result.Versions = facts.Versions?.Select(ToDescribedVersion).ToList();
		// Reported as the length actually published rather than as the reader's cap, so the number can never
		// disagree with the list it describes.
		result.VersionsTruncatedAt = facts.FamilyTruncated ? result.Versions?.Count : null;
	}

	private static DescribedProcessVersion ToDescribedVersion(ProcessVersionFamilyMember member) =>
		new() {
			SchemaUId = member.SchemaUId,
			Name = member.Name,
			Caption = member.Caption,
			Version = member.Version,
			IsActiveVersion = member.IsActiveVersion,
			IsRoot = member.IsRoot,
			PackageUId = member.PackageUId,
			PackageName = member.PackageName,
			Enabled = member.Enabled,
			ModifiedOn = FormatModifiedOn(member.ModifiedOn)
		};

	// UTC with a Z when the reader knows the zone; a value of unspecified kind is written without one rather than
	// being stamped with a zone nobody established.
	private static string FormatModifiedOn(DateTime? modifiedOn) =>
		modifiedOn switch {
			null => null,
			{ Kind: DateTimeKind.Unspecified } value => value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
			{ } value => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
		};

	/// <summary>The describe request payload, plus the process-library row the caption arm resolved.</summary>
	/// <param name="Payload">The identity payload the server is asked with.</param>
	/// <param name="Row">The resolved row on the caption path; <c>null</c> on the name and uid paths.</param>
	private sealed record ResolvedIdentity(JsonObject Payload, VwProcessLib Row);

	private ErrorOr<ResolvedIdentity> BuildIdentityPayload(ProcessIdentity identity) {
		if (!string.IsNullOrWhiteSpace(identity.UId)) {
			return new ResolvedIdentity(new JsonObject { ["uid"] = identity.UId.Trim() }, null);
		}
		if (!string.IsNullOrWhiteSpace(identity.Code)) {
			return new ResolvedIdentity(new JsonObject { ["name"] = identity.Code.Trim() }, null);
		}
		if (!string.IsNullOrWhiteSpace(identity.Caption)) {
			return ResolveCaption(identity.Caption);
		}
		return Error.Failure("ResolveId", "no process identity provided (code, uid, or caption)");
	}

	/// <summary>
	/// Resolves a display caption to a process code through the shared <see cref="ProcessLibResolver"/>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Describe and <c>generate-process-model</c> deliberately share one selection policy: a caption belongs
	/// to a whole version family, because every version is a separate schema with its own name but the SAME
	/// caption. This path previously took the first row the query returned, which on a versioned process is
	/// an arbitrary family member — frequently version 0, which is exactly the graph nobody runs.
	/// </para>
	/// <para>
	/// The resolver's error vocabulary is translated into this surface's own <c>ResolveId</c> code rather than
	/// forwarded, so the not-found message stays what it has always been. The ambiguity error IS new here and
	/// is the deliberate price of no longer answering for an arbitrary member: two processes that genuinely
	/// share a caption now ask the caller for a code instead of silently picking one.
	/// </para>
	/// </remarks>
	private ErrorOr<ResolvedIdentity> ResolveCaption(string caption) =>
		ProcessLibRead.Guarded<ErrorOr<ResolvedIdentity>>(() => {
			IAppDataContext ctx = AppDataContextFactory.GetAppDataContext(dataProvider);
			// All matches, not the first: the policy needs the candidate set to tell one family from two
			// processes. Cheap because the model no longer declares the metadata blob (ENG-94374 story 1).
			//
			// Bounded for the reason ProcessVersionLibReader.FamilyCap states about the family read — same
			// view, same deadline-bounded surface — and one row over the cap so an overflow can be REFUSED
			// rather than ranked out of a set that is silently partial. Above the cap the resolver cannot
			// honestly prove the candidates are one family, which is the same choice BuildFacts makes when
			// the active member falls outside its own cap.
			List<VwProcessLib> byCaption = ctx.Models<VwProcessLib>()
				.Where(p => p.Caption == caption)
				.Take(CaptionCandidateCap + 1)
				.ToList();
			if (byCaption.Count > CaptionCandidateCap) {
				return Error.Failure("ResolveId",
					$"caption '{caption}' matches more than {CaptionCandidateCap} schemas, which is more "
					+ "candidates than can be ranked into one version family. Re-run with the exact process "
					+ "code.");
			}
			ErrorOr<VwProcessLib> resolved = ProcessLibResolver.Resolve(caption, byName: null, byCaption);
			if (resolved.IsError) {
				return resolved.FirstError.Type == ErrorType.NotFound
					? Error.Failure("ResolveId", $"process not found (caption '{caption}')")
					: Error.Failure("ResolveId", resolved.FirstError.Description);
			}
			return new ResolvedIdentity(new JsonObject { ["name"] = resolved.Value.Name }, resolved.Value);
		}, e => Error.Failure("ResolveId", e.Message));

	/// <summary>WCF <c>BodyStyle=Wrapped</c> response envelope (wire-only).</summary>
	private sealed class DescribeProcessResultEnvelope {
		[JsonPropertyName("DescribeProcessResult")]
		public DescribeProcessWireResult Result { get; set; }
	}

	/// <summary>
	/// Wire shape: the public <see cref="DescribeProcessResult"/> graph plus the server-internal success/error
	/// control fields. They are read here to detect failure and are never re-serialized into the command output
	/// (the command serializes the value as <see cref="DescribeProcessResult"/>, so these are dropped).
	/// </summary>
	private sealed class DescribeProcessWireResult : DescribeProcessResult {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorMessage")]
		public string ErrorMessage { get; set; }
	}
}

#region DTOs (server wire shape — DescribeProcessResult is re-serialized verbatim as the command output)

/// <summary>The structured process description returned by the server-side <c>DescribeProcess</c>.</summary>
public class DescribeProcessResult {
	/// <summary>Process schema name (code).</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Process caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>Process schema UId.</summary>
	[JsonPropertyName("schemaUId")]
	public string SchemaUId { get; set; }

	/// <summary>
	/// This schema's own version number, or absent when the version facts could not be established.
	/// </summary>
	/// <remarks>
	/// 0 is a real answer, and the implication runs ONE way only: 0 means the schema is a family root,
	/// while a root is NOT obliged to be 0. Measured on core 10.1.448.0 (ENG-94374 story 8, 2026-09-03):
	/// two parentless process schemas carry 2 and 1, and no parented schema carries 0 — the number is a
	/// stamped property, not one derived from family membership. So this field never settles whether a
	/// process HAS versions; the length of <see cref="Versions"/> does. Absence is a third answer entirely:
	/// NOT ESTABLISHED, with <see cref="VersionReadWarning"/> naming the fact that was missing.
	/// </remarks>
	[JsonPropertyName("version")]
	public int? Version { get; set; }

	/// <summary>Whether this schema is the version the process library reports as active.</summary>
	[JsonPropertyName("isActiveVersion")]
	public bool? IsActiveVersion { get; set; }

	/// <summary>Schema UId of the version the process library reports as active.</summary>
	[JsonPropertyName("activeVersionSchemaUId")]
	public string ActiveVersionSchemaUId { get; set; }

	/// <summary>Schema name of the active version, so it can be re-described without a second lookup.</summary>
	[JsonPropertyName("activeVersionName")]
	public string ActiveVersionName { get; set; }

	/// <summary>Schema UId of the version-family root, which is the identity the family is keyed on.</summary>
	[JsonPropertyName("versionRootSchemaUId")]
	public string VersionRootSchemaUId { get; set; }

	/// <summary>
	/// Which authority established the active version — <c>process-library-view</c> whenever the facts were
	/// established, and ABSENT alongside <see cref="VersionReadWarning"/> on every answer that established
	/// none, so its presence is itself the signal that an authority answered. Stated rather than implied,
	/// because the runtime consults the schema manager instead of this view and the two can rank a tied
	/// family differently.
	/// </summary>
	[JsonPropertyName("activeVersionSource")]
	public string ActiveVersionSource { get; set; }

	/// <summary>
	/// The version family, ascending by version. Absent, never empty, when it could not be established:
	/// an empty list reads as "checked, and there are no versions", which is a different claim.
	/// </summary>
	[JsonPropertyName("versions")]
	public List<DescribedProcessVersion> Versions { get; set; }

	/// <summary>
	/// How many members <see cref="Versions"/> was cut to, when the family was longer than the reader's
	/// cap. Absent for a complete family, so its presence is what tells a caller the list is partial.
	/// </summary>
	[JsonPropertyName("versionsTruncatedAt")]
	public int? VersionsTruncatedAt { get; set; }

	/// <summary>
	/// Why a version fact is missing. The invariant is one-directional: a missing value ALWAYS comes with
	/// this warning naming the fact that could not be established, while a successful read carries the
	/// schema's own stamped number and no warning — commonly 0, and 0 does NOT mean the family has no
	/// versions, since the root of a family with versions 1-3 reports 0 as well. Family size is answered by
	/// <see cref="Versions"/>, never by the number.
	/// </summary>
	/// <remarks>
	/// It is NOT limited to a read that failed outright. A read can succeed and establish less than
	/// everything — no member flagged active, two flagged, a NULL column — and then this warning arrives
	/// ALONGSIDE the values that were established. A caller that treats its presence as "no version data"
	/// discards facts it has.
	/// </remarks>
	[JsonPropertyName("versionReadWarning")]
	public string VersionReadWarning { get; set; }

	/// <summary>
	/// What the server says a caller has to know to read this answer, for example that the process was read from
	/// its generated class and a value can be older than the saved one. <c>null</c> when there is nothing to say,
	/// and on a server that predates the member.
	/// </summary>
	/// <remarks>
	/// Declared although the overflow bag would carry it: the summary and element replies are built member by
	/// member and can only pass on what they can name.
	/// </remarks>
	[JsonPropertyName("warnings")]
	public List<string> Warnings { get; set; }

	/// <summary>Process nodes (events, tasks, gateways) — everything except sequence flows.</summary>
	[JsonPropertyName("elements")]
	public List<DescribedElement> Elements { get; set; }

	/// <summary>Sequence flows between nodes.</summary>
	[JsonPropertyName("flows")]
	public List<DescribedFlow> Flows { get; set; }

	/// <summary>Process-level parameters (inputs / variables).</summary>
	[JsonPropertyName("parameters")]
	public List<DescribedParameter> Parameters { get; set; }

	/// <summary>
	/// The process's own using directives as it stores them (Process properties -> Methods -> Usings), in the shape
	/// a build's <c>usings[]</c> takes - including an entry the platform's code generator emits nothing for (a
	/// default namespace, an alias on an imported namespace, a repeat of an earlier entry), which carries
	/// <see cref="DescribedUsing.Ignored"/> from CrtProcessBuilder 1.6.6.51. The namespaces the generator adds on
	/// its own are not listed.
	/// <c>null</c> on a server that predates CrtProcessBuilder 1.6.6.30.
	/// </summary>
	[JsonPropertyName("usings")]
	public List<DescribedUsing> Usings { get; set; }

	/// <summary>
	/// The process's own C# methods (Process properties -> Methods), verbatim: class members compiled into the
	/// same class as its interpreted script tasks, which call them. <c>null</c> when there are none, and on a
	/// server that predates CrtProcessBuilder 1.6.6.30.
	/// </summary>
	[JsonPropertyName("methods")]
	public string Methods { get; set; }

	/// <summary>
	/// The older compiled variant's methods, reported read-only: they live in the compiled process class and
	/// only compiled-variant script tasks can call them. <c>null</c> when there are none.
	/// </summary>
	[JsonPropertyName("compiledMethods")]
	public string CompiledMethods { get; set; }

	/// <summary>
	/// How many methods the process still keeps in the older per-method list, which has no text form here;
	/// while it holds an interpreted method, <c>setMethods</c> is refused. <c>null</c> when there are none.
	/// </summary>
	[JsonPropertyName("legacyMethodCount")]
	public int? LegacyMethodCount { get; set; }

	/// <summary>
	/// Process tracing, reported by the server ONLY while it is on: an absent block means runs of the process are
	/// not traced - or, rarely, that the server could not read the switch and logged it, or that the environment's
	/// CrtProcessBuilder predates 1.6.6.92 and never reports it (describe keeps a presence-only package requirement).
	/// The switch is a platform user property on the version family's root, so a version reports the root's state.
	/// </summary>
	[JsonPropertyName("tracing")]
	public DescribedProcessTracing Tracing { get; set; }

	/// <summary>
	/// Captures every other field the server returns at the graph root so the description round-trips
	/// losslessly: a newer <c>CrtProcessBuilder</c> reporting something this build does not declare reaches the
	/// command output verbatim instead of being discarded without a trace.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The tracing state of a described process: present only while every run stores its parameter values in the
/// process log (<c>SysPrcElementTraceLog</c>).
/// </summary>
public sealed class DescribedProcessTracing {

	/// <summary>Always <c>true</c>: the server omits the whole block while tracing is off.</summary>
	[JsonPropertyName("enabled")]
	public bool Enabled { get; set; }

	/// <summary>
	/// The last day runs are traced (<c>yyyy-MM-dd</c>), after which the platform switches tracing off by itself.
	/// <c>null</c> in two OPPOSITE cases: the environment's <c>ProcessParameterTracingDisableTimeoutDays</c> is 0, so
	/// it never switches off; or the switch-on date could not be read, so the date is unknown and the platform's next
	/// nightly run may switch it off. The setting tells them apart: 0 is the first case, above 0 the second.
	/// </summary>
	[JsonPropertyName("turnOffDate")]
	public string TurnOffDate { get; set; }
}

/// <summary>One member of the described process's version family.</summary>
/// <remarks>
/// Carries no <c>[JsonExtensionData]</c> bag, unlike the graph types around it, because clio builds every
/// entry itself from the process library — there is no server field here that could be dropped. That stops
/// being true the day the server reports the family: see <c>ApplyVersionFacts</c>.
/// </remarks>
public sealed class DescribedProcessVersion {

	/// <summary>Schema UId of this version.</summary>
	[JsonPropertyName("schemaUId")]
	public string SchemaUId { get; set; }

	/// <summary>Schema name. Every version of a process has a different one.</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Display caption. Every version of a process usually has the SAME one.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>Version number, or absent when the process library could not establish it.</summary>
	[JsonPropertyName("version")]
	public int? Version { get; set; }

	/// <summary>Whether this member is the version the process library reports as active.</summary>
	[JsonPropertyName("isActiveVersion")]
	public bool? IsActiveVersion { get; set; }

	/// <summary>
	/// Whether this member is the family root. The ONLY field that answers that: a root's own version number
	/// is stamped rather than derived, so it is commonly 0 but stock content carries roots numbered 1 and 2,
	/// and <see cref="Version"/> therefore cannot be used to identify one.
	/// </summary>
	[JsonPropertyName("isRoot")]
	public bool IsRoot { get; set; }

	/// <summary>UId of the package this version lives in.</summary>
	[JsonPropertyName("packageUId")]
	public string PackageUId { get; set; }

	/// <summary>
	/// Name of that package, absent when it could not be resolved.
	/// </summary>
	/// <remarks>
	/// Published because a builder asking which package a version lives in is asking for the name — the UId
	/// alone renders as a raw GUID in the answer they read (reported by manual testing on ENG-94374).
	/// <see cref="PackageUId"/> stays the authority and is always present; this is read from
	/// <c>SysPackage</c> beside the family, so absence means the package could not be NAMED, never that the
	/// version has no package.
	/// </remarks>
	[JsonPropertyName("packageName")]
	public string PackageName { get; set; }

	/// <summary>
	/// Whether the process is enabled. This is FAMILY state, not per-version state: the platform keys
	/// enable/disable on the root schema, so every member of a family reports the same value.
	/// </summary>
	[JsonPropertyName("enabled")]
	public bool Enabled { get; set; }

	/// <summary>
	/// When this version was last saved, in UTC (<c>Z</c>) when the zone is known, or absent when the library
	/// reported none (ENG-103023).
	/// </summary>
	[JsonPropertyName("modifiedOn")]
	public string ModifiedOn { get; set; }
}

/// <summary>A process node read back from the schema.</summary>
public sealed class DescribedElement {
	/// <summary>
	/// Element local handle (the schema element <c>Name</c>, a string code) — the value flows
	/// (<c>source</c>/<c>target</c>) and mappings (<c>elementName</c>) reference. Creatio identifies an
	/// element by this <c>Name</c> plus the <c>UId</c> GUID; the platform reserves "Id" for the GUID, so
	/// the handle is <c>name</c>, not <c>id</c>.
	/// </summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Element UId (the schema element's unique identifier).</summary>
	[JsonPropertyName("uid")]
	public string Uid { get; set; }

	/// <summary>Localized caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>Runtime class name (for example <c>ProcessSchemaUserTask</c>, <c>ProcessSchemaStartEvent</c>).</summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary>
	/// The descriptor <c>type</c> token to feed back into <c>create-business-process</c> / <c>modify-business-process</c>
	/// for this element (for example <c>usertask</c>, <c>endevent</c>, <c>signalstart</c>, <c>startevent</c>) — the
	/// round-trippable counterpart of <see cref="Type"/> (which is the non-consumable .NET class name). For a user
	/// task this is the generic <c>usertask</c> token; the specific task is in <see cref="UserTaskName"/>.
	/// <para>Absent (<c>null</c>) for an element the server reports read-only, because no build token produces it - a
	/// message start among them on a server from CrtProcessBuilder 1.6.6.187 on that does not build it yet. A caller that
	/// decides what an element is from this token falls back to <see cref="Type"/> then
	/// (<c>ManagerMap.ResolveRuntimeType</c>).</para>
	/// </summary>
	[JsonPropertyName("buildType")]
	public string BuildType { get; set; }

	/// <summary>For user-task elements: the referenced user-task schema name (for example <c>ReadDataUserTask</c>).</summary>
	[JsonPropertyName("userTaskName")]
	public string UserTaskName { get; set; }

	/// <summary>
	/// The palette item identity the designer uses to pick the element's editor. For a dedicated user-task
	/// element (e.g. "Perform task") this equals the user-task schema UId; the generic "User task" container
	/// uses a fixed shared UId.
	/// </summary>
	[JsonPropertyName("managerItemUId")]
	public string ManagerItemUId { get; set; }

	/// <summary>Diagram position "X;Y" — the shape's TOP-LEFT corner, not its centre.</summary>
	[JsonPropertyName("position")]
	public string Position { get; set; }

	/// <summary>
	/// The shape's size, <c>"W;H"</c>; absent on a <c>CrtProcessBuilder</c> that predates the member.
	/// </summary>
	/// <remarks>
	/// Typed beside <see cref="Position"/> because the position alone cannot be turned back into a diagram row:
	/// elements of different heights share a row by sharing its CENTRE line, so the row is
	/// <c>(Y + ceil(H / 2) - CenterY) / BranchStep</c> and the height is half of that arithmetic. Read-only — no
	/// create or modify argument carries it, so echoing it back changes nothing.
	/// </remarks>
	[JsonPropertyName("size")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Size { get; set; }

	/// <summary>
	/// Whether the element runs in background mode — a platform property of EVERY process element, so it is reported
	/// for all of them and round-trips into a <c>create</c>/<c>modify</c> <c>useBackgroundMode</c>. Omitted (null) when
	/// the server (an older <c>CrtProcessBuilder</c>) does not report it. Effective only while the global
	/// <c>UseBackgroundProcessMode</c> application setting is enabled (it is by default).
	/// </summary>
	[JsonPropertyName("useBackgroundMode")]
	public bool? UseBackgroundMode { get; set; }

	/// <summary>
	/// The element's value-bearing parameters (mapping / constant / formula) and its outputs; for a sub-process every
	/// parameter, for a Pre-configured page every parameter of the page, and for a generic user task every parameter of
	/// the task, set or not. An older CrtProcessBuilder omits the page and task parameters without a value.
	/// </summary>
	[JsonPropertyName("parameters")]
	public List<DescribedParameter> Parameters { get; set; }

	/// <summary>For a signal start element: the record event (entity + change type) or the custom signal's name. Null otherwise.</summary>
	[JsonPropertyName("signal")]
	public DescribedSignal Signal { get; set; }

	/// <summary>
	/// For a top-level timer start (<c>ProcessSchemaStartTimerEvent</c>, <c>buildType</c> <c>timerstart</c>): its
	/// <c>timer</c> block read from the element, with the live scheduler state. <c>null</c> for every other element, a
	/// timer inside an event sub-process included, and on a server that predates the element.
	/// <para>The write members read back in their write shape, so the block is sent back unchanged to
	/// <c>addElement</c> or <c>setTimer</c>; <c>storedCron</c>, <c>designerKind</c> and <c>scheduled</c> are
	/// describe-only and draw a warning there. See <see cref="DescribedTimer"/>.</para>
	/// </summary>
	[JsonPropertyName("timer")]
	public DescribedTimer Timer { get; set; }

	/// <summary>
	/// The element's data source filter (a signal start's <c>EntityFilters</c> or a data-operation element's
	/// <c>DataSourceFilters</c>), decoded server-side into the high-level shape; <c>null</c> when the element
	/// carries no filter. Round-trips into a <c>create</c>/<c>modify</c> <c>filter</c> descriptor.
	/// </summary>
	[JsonPropertyName("filter")]
	public DescribedFilter Filter { get; set; }

	/// <summary>
	/// Whether <see cref="Filter"/> says everything the stored filter says, as the server judged the decode:
	/// <c>true</c> when nothing was left out or approximated, <c>false</c> when the stored filter holds what the
	/// high-level shape cannot carry (an Exists or Between leaf, a disabled condition, a multi-item In that is not
	/// all lookup records, an aggregation, ...). A list of lookup records is carried whole, as
	/// <see cref="DescribedFilterCondition.Values"/>, from CrtProcessBuilder 1.6.6.162, which returns it because this
	/// clio asks (<c>readsFilterValues</c>); an older package reads it as its first record and says <c>false</c>. Null
	/// when there is no filter, and always null from a <c>CrtProcessBuilder</c> older than 1.6.6.39, which does not
	/// judge it (ENG-99970).
	/// </summary>
	[JsonPropertyName("filterDecodedCompletely")]
	public bool? FilterDecodedCompletely { get; set; }

	/// <summary>
	/// For a Send email element (<c>EmailTemplateUserTask</c>): its configuration decoded back into the descriptor
	/// vocabulary. <c>null</c> for other element kinds and when the server (an older <c>CrtProcessBuilder</c>) does
	/// not report it. Round-trips into a <c>create</c>/<c>modify</c> <c>email</c> block with TWO qualifications: a
	/// FORMULA subject is reported for reading only — describe echoes the parameter's stored value whatever its
	/// source, and feeding a <c>[#...#]</c> subject back is refused by the write path's constant guard, so re-enter
	/// it through <c>addMapping</c> with an <c>expression</c> source; and recipients re-enter as MATCH-OR-APPEND
	/// entries (an identical one is a no-op, a new one appends, none can be removed).
	/// <para>The block reports EFFECTIVE values: a field the element inherits untouched from the
	/// <c>EmailTemplateUserTask</c> schema (a platform default such as <c>ignoreErrors</c>) comes back like a
	/// configured one, because it is the value the element will actually use. So the block's PRESENCE is not
	/// evidence that anyone configured this element — do not read "importance is already normal" as a deliberate
	/// choice, and do not use "no block" as the unconfigured signal.</para>
	/// </summary>
	[JsonPropertyName("email")]
	public DescribedEmail Email { get; set; }

	/// <summary>
	/// For an Open edit page element (<c>OpenEditPageUserTask</c>): its configuration decoded back into the
	/// descriptor vocabulary. <c>null</c> for other element kinds, for an element that stores no page (placed but
	/// never configured), and when the server is an older <c>CrtProcessBuilder</c> that does not report it.
	/// Round-trips into a <c>create</c>/<c>modify</c> <c>openEditPage</c> block, with one asymmetry: the write path
	/// refuses pre-filled values together with a record, while this read reports BOTH when the schema carries them —
	/// the runtime applies stored values in either editing mode, so hiding one would hide live configuration. Drop
	/// the one that does not belong to the reported <c>editMode</c> before re-applying. One field is also reshaped
	/// rather than dropped: <c>completionMode</c> is reported FLAT and is written NESTED, so re-apply it as
	/// <c>completion:{mode:…}</c>. Fed back flat, the key is refused by clio before anything is sent
	/// (<see cref="ProcessBlockKeyCheck"/>); a payload that reached the server would have it ignored as a read-only
	/// describe field, leaving the element on its stored mode while its filter stays - the mismatched pair the write
	/// contract warns about.
	/// </summary>
	[JsonPropertyName("openEditPage")]
	public DescribedOpenEditPage OpenEditPage { get; set; }

	/// For a Pre-configured page element (<c>PreconfiguredPageUserTask</c>): the referenced page and the element's
	/// configuration, decoded back into the descriptor vocabulary. <c>null</c> for other element kinds, when the
	/// element references no page yet, and when the server (an older <c>CrtProcessBuilder</c>) does not report it.
	/// <para>The block MUST be declared here even though nothing in clio reads its fields: the describe output is
	/// re-serialized from this model, so a member the model does not declare is dropped on the way to the caller.
	/// That is how the block reached nobody before this property existed.</para>
	/// </summary>
	[JsonPropertyName("preconfiguredPage")]
	public DescribedPreconfiguredPage PreconfiguredPage { get; set; }

	/// <summary>
	/// For a Sub-process element (a BPMN call activity): which process it calls, and whether the element still
	/// mirrors that process's parameters. <c>null</c> for other element kinds and when the server (an older
	/// <c>CrtProcessBuilder</c>) does not report it.
	/// <para>Declared here for the same reason the page block is, and it is the only reason the block reaches a
	/// caller at all: the describe output is re-serialized from this model, so a member the model does not declare
	/// is dropped on the way out. Before this element existed the read-back carried no reference to the called
	/// process whatsoever - the parameters came back, and nothing said whose they were.</para>
	/// </summary>
	[JsonPropertyName("subProcess")]
	public DescribedSubProcess SubProcess { get; set; }

	/// <summary>
	/// The element's BOUND host-entity connections ("Connected to") — which records the Activity it creates is
	/// attached to. <c>null</c> when the element has none, and also when the server is an older
	/// <c>CrtProcessBuilder</c> that does not report them.
	/// </summary>
	[JsonPropertyName("connections")]
	public List<DescribedConnection> Connections { get; set; }

	/// <summary>
	/// For a user-task element: whether the referenced user-task schema is RETIRED by the platform. <c>null</c> when
	/// the element is not a user task (or the server does not report it); <c>false</c> means no retirement marker was
	/// found. Reported, never enforced on a read — a legacy process must stay readable.
	/// </summary>
	[JsonPropertyName("deprecated")]
	public bool? Deprecated { get; set; }

	/// <summary>
	/// For a Perform task element (<c>ActivityUserTask</c>): the performer ("Who performs the task?") read back
	/// from its performer-assignment options — <c>user</c> / <c>manager</c> / <c>role</c> with the stored contact
	/// or role formula. Round-trips into a create/modify <c>performer</c> block. <c>null</c> when the element
	/// carries no assignment, for other element kinds, and when the server (an older <c>CrtProcessBuilder</c>)
	/// does not report it. A Send email element reports its manual-mode performer inside <see cref="Email"/>
	/// instead — one platform mechanism, two report sites matching the two write sites.
	/// </summary>
	[JsonPropertyName("performer")]
	public DescribedPerformer Performer { get; set; }

	/// <summary>
	/// For a user-task element: whether connections on THIS element would be written at run time. <c>false</c> is the
	/// answer that matters — it marks a process whose connections persist, compile and run green while writing
	/// nothing — and it has TWO causes with different fixes: the user task's runtime never writes connections
	/// (change the element kind), or this element's activity-creation gate is shut (set <c>CreateActivity</c> to a
	/// constant true — or, on a Send email element, switch it to manual send, which creates the activity
	/// unconditionally and needs no <c>CreateActivity</c> write). <c>null</c> means NOT ESTABLISHED (not a user task, an unresolvable schema, or a user task
	/// outside the supported set), so it is not a licence either. Both <c>false</c> and <c>null</c> mean
	/// <c>setConnections</c> is refused on that element; only <c>true</c> means it is accepted.
	/// </summary>
	[JsonPropertyName("writesConnectionsAtRuntime")]
	public bool? WritesConnectionsAtRuntime { get; set; }

	/// <summary>
	/// For an Approval element (<c>ApprovalUserTask</c>): its configuration decoded back into the descriptor
	/// vocabulary. <c>null</c> for other element kinds and when the server (an older <c>CrtProcessBuilder</c>) does
	/// not report it.
	/// <para>Unlike <see cref="Email"/> this reports what is WRITTEN, not the effective value, so an unconfigured
	/// Approval reports no block at all. <c>ignoreEmailErrors</c> is the one field where that costs the server real
	/// work: <c>ApprovalUserTask</c> DECLARES a schema-level default of <c>true</c>, the platform copies it onto
	/// every element, and it arrives carrying <c>Source = ConstValue</c> — indistinguishable from a written value
	/// unless the reader also compares which schema last modified it. A server that skips that check reports
	/// <c>ignoreEmailErrors: true</c> on an element nobody configured (and, because one reported field is enough to
	/// count as configured, reports a block for it at all). So on a current server absence means "not written",
	/// never "off" — and the element still USES the platform default at run time, which is why the designer's card
	/// shows the box ticked while this reports nothing. Clearing a notification likewise resets its template to no
	/// source, which makes a CLEARED template indistinguishable from one that was never set.</para>
	/// <para>Every VALUE reported here is one a write accepts — an employee macro, a template's lookup macro, a
	/// record id — but the SHAPE is not the write shape and the block does NOT re-apply verbatim. This reports flat
	/// (<c>approverType</c> + <c>approverEmployee</c>; a boolean <c>notifyApprover</c> with
	/// <c>approverEmailTemplate</c> beside it; <c>recordId</c> as a string), while <c>create</c>/<c>modify</c> take
	/// nested (<c>approver: {type, employee}</c>, <c>notifyApprover: {emailTemplate}</c>, <c>recordId</c> as an
	/// object). Flat-with-<c>Display</c>-companions is the house convention every element follows — <c>sender</c> /
	/// <c>senderDisplay</c> on email is the same — so the shape is right; it just has to be TRANSLATED before it is
	/// sent back. Feeding a described block in unchanged binds nothing:
	/// <c>DataContractJsonSerializer</c> drops the flat members and the operation still answers success, which is
	/// why <c>ApprovalBlockExpectation</c> raises a warning of its own for a describe-shaped request.</para>
	/// <para>The APPROVER is reported as <see cref="DescribedApproval.ApproverType"/> plus only the companion field
	/// that type uses. A stored value belonging to the OTHER branch — which an element the designer never re-saved
	/// can still carry — is deliberately not reported, and an unrecognized type code reports no approver at all
	/// rather than a token a write would refuse. The element's outcome stays in <see cref="Parameters"/> as the
	/// <c>ResultParameter</c> output.</para>
	/// </summary>
	[JsonPropertyName("approval")]
	public DescribedApproval Approval { get; set; }

	/// <summary>
	/// For a Formula element (<c>formulaTask</c>): the expression and the parameter its result is written to.
	/// <c>null</c> for other element kinds and on a server that predates the element.
	/// </summary>
	/// <remarks>
	/// The target is reported back in the NAMES a build takes, so a described formula feeds into a create or a
	/// modify unchanged. <c>unresolved</c> means this package could not decode the stored map path into names —
	/// not that the element writes nowhere, which is a claim neither side can make about a path the platform's own
	/// reader may still accept.
	/// </remarks>
	[JsonPropertyName("formula")]
	public DescribedFormula Formula { get; set; }

	/// <summary>
	/// For a Script task (CrtProcessBuilder 1.6.6.30 and later): its C# body and which of the platform's two
	/// script variants it is. <c>null</c> for other element kinds - a Formula task included, although its class
	/// derives from the script task's - and on a server that predates the element.
	/// </summary>
	[JsonPropertyName("scriptTask")]
	public DescribedScriptTask ScriptTask { get; set; }

	/// <summary>
	/// For a Process file element - Object attachments (<c>attachments</c>), Generated report (<c>report</c>) or
	/// Process parameter (<c>files</c>): its <c>fileProcessing</c> block with EFFECTIVE values - an inherited template
	/// default counts. <c>null</c> for every other element and on a server that predates the block (before
	/// CrtProcessBuilder 1.6.6.109 only Object attachments elements carry it; 1.6.6.105-1.6.6.108 were superseded cuts that
	/// never shipped).
	/// <para>The write members resubmit unchanged into a <c>create</c>/<c>modify</c> <c>fileProcessing</c> block, and
	/// the identity checks (<c>source</c>, <c>storage</c>, <c>fileObject</c>, <c>attachments.linkColumn</c>,
	/// <c>report.type</c>, <c>report.object</c>) are accepted back when equal. The describe-only members -
	/// <c>actionStored</c>, <c>outputs</c>, <c>issues</c>, <c>bindingLevels</c>, <c>report.caption</c>,
	/// <c>report.convertToPdf</c> and every value source's <c>display</c> - are removed before resubmitting; sent
	/// back, they are ignored with a warning (the server's). A member the server could not read is ABSENT, not a value to resubmit: a
	/// bound or invalid action reports neither <c>action</c> nor <c>saveTo</c> (an entry of <c>issues</c> says why).
	/// The record scope is reported as <c>attachments.recordId</c> or <c>report.recordId</c> and NOT repeated in
	/// <see cref="Filter"/>. See <see cref="DescribedFileProcessing"/>.</para>
	/// </summary>
	[JsonPropertyName("fileProcessing")]
	public DescribedFileProcessing FileProcessing { get; set; }

	/// <summary>
	/// For a Call web service element (<c>ProcessSchemaWebService</c>, <c>buildType</c> <c>webservice</c>): its
	/// <c>webService</c> block read from the element, and the element's whole stored parameter tree. <c>null</c> for
	/// every other element and on a server that predates the element.
	/// <para>Every write member keeps its write shape, so the block is sent back unchanged; the describe-only members -
	/// <c>serviceUId</c>, <c>serviceResolved</c>, <c>methodResolved</c>, <c>parameters</c> and <c>issues</c> - draw a
	/// warning there. Exceptions: a fractional <c>timeoutSeconds</c> (a timeout stored in milliseconds) is refused before
	/// sending - leave it out to keep the stored value, or send whole seconds; a block with no <c>service</c> (the stored
	/// service no longer resolves, so it is omitted) needs a registered service named again; and a block of
	/// <c>service</c> alone is refused by the server as changing nothing.
	/// See <see cref="DescribedWebService"/>.</para>
	/// </summary>
	[JsonPropertyName("webService")]
	public DescribedWebService WebService { get; set; }

	/// <summary>
	/// For a Send chat message element (<c>SendChatMessageUserTask</c>, <c>buildType</c> <c>sendchatmessage</c>): its
	/// <c>chatMessage</c> block read from the element. <c>null</c> for every other element and on a server that
	/// predates the element.
	/// <para>Every write member reads back in a form the write side accepts, so the block is sent back unchanged; the
	/// describe-only members - <c>templateName</c>, <c>outputs</c> and <c>issues</c> - draw a warning there. In template
	/// mode <c>message</c> is not reported (the designer copies the template body into it and the run ignores it).
	/// See <see cref="DescribedChatMessage"/>.</para>
	/// </summary>
	[JsonPropertyName("chatMessage")]
	public DescribedChatMessage ChatMessage { get; set; }

	/// <summary>
	/// For a Call Creatio.ai element (<c>ExecuteIntentUserTask</c>, the designer's Sub-agent element, <c>buildType</c>
	/// <c>callcreatioai</c>): its <c>creatioAi</c> block read from the element. <c>null</c> for every other element and
	/// on a server that predates the element.
	/// <para>The write members - <c>agent</c> (the Sub-agent's code), <c>agentUId</c> and <c>files</c> - read back in
	/// their write shape; every other member is describe-only. To resubmit the block, drop the describe-only members
	/// (sent back, they are ignored and named in a warning).</para>
	/// <para>With <c>inSync</c> false, the same <c>agent</c> sent back on a drifted element re-syncs it under the
	/// <c>resync: true</c> reader guard (refused while something reads a parameter the re-sync removes or retypes); to
	/// avoid that refusal send <c>files</c> alone - the incidental re-sync then runs only if nothing reads what it
	/// removes or retypes, and is otherwise skipped with a notice.</para>
	/// <para>A <c>files</c> entry with no source member (an empty slot, or a designer formula on the collection) is
	/// refused; to keep such slots omit <c>files</c> - a list without that entry removes the slot (refused while
	/// something reads that slot - then omit <c>files</c>), so tell the user first.</para>
	/// <para>With <c>inSync</c> null - absent from the output, the Sub-agent not found or unreadable - sending the block
	/// back changes only <c>files</c> (and binds <c>CopilotRootSessionId</c> when the process has
	/// <c>CopilotWorkflowRootSessionId</c>) and reports that the re-sync was skipped; a block with no <c>agent</c> means
	/// the element calls no Sub-agent: without <c>files</c> its replay is refused ("specifies nothing to change") -
	/// select a Sub-agent with <c>agent</c>. See <see cref="DescribedCreatioAi"/>.</para>
	/// </summary>
	[JsonPropertyName("creatioAi")]
	public DescribedCreatioAi CreatioAi { get; set; }

	/// <summary>
	/// For a catch timer (<c>ProcessSchemaIntermediateCatchTimerEvent</c>, <c>buildType</c> <c>timerwait</c>): its
	/// <c>timerWait</c> block, the wait read back in its write shape, so the block is sent back unchanged to
	/// <c>addElement</c> or <c>setElement</c>. <c>null</c> for every other element and on a server that predates the
	/// element, and empty (every member absent) for a timer with no wait of its own. Kept out of <see cref="Timer"/>,
	/// which is the timer START's schedule. See <see cref="DescribedTimerWait"/>.
	/// </summary>
	[JsonPropertyName("timerWait")]
	public DescribedTimerWait TimerWait { get; set; }

	/// <summary>
	/// For a catch signal (<c>ProcessSchemaIntermediateCatchSignalEvent</c>, <c>buildType</c> <c>signalwait</c>): its
	/// <c>signalWait</c> block, in custom mode (<c>name</c>) or record mode (<c>entity</c>, <c>on</c>,
	/// <c>changedColumns</c>, <c>recordId</c>); the record wait's filter is <see cref="Filter"/>. <c>null</c> for every
	/// other element. Kept out of <see cref="Signal"/>, which is the signal START's trigger, so the digest's start
	/// lists stay start-only. See <see cref="DescribedSignalWait"/>.
	/// </summary>
	[JsonPropertyName("signalWait")]
	public DescribedSignalWait SignalWait { get; set; }

	/// <summary>
	/// For a throw signal (<c>buildType</c> <c>signalthrow</c>): its <c>signalThrow</c> block, the signal name, which
	/// reaches every process on the environment. <c>null</c> for every other element.
	/// </summary>
	[JsonPropertyName("signalThrow")]
	public DescribedIntermediateEventName SignalThrow { get; set; }

	/// <summary>
	/// For a catch message (<c>buildType</c> <c>messagewait</c>): its <c>messageWait</c> block, the message name a
	/// same-name throw in the same process instance continues it on. <c>null</c> for every other element.
	/// </summary>
	[JsonPropertyName("messageWait")]
	public DescribedIntermediateEventName MessageWait { get; set; }

	/// <summary>
	/// For a throw message (<c>buildType</c> <c>messagethrow</c>): its <c>messageThrow</c> block, the message name,
	/// matched inside the same process instance only. <c>null</c> for every other element.
	/// </summary>
	[JsonPropertyName("messageThrow")]
	public DescribedIntermediateEventName MessageThrow { get; set; }

	/// <summary>
	/// For a message start outside an event sub-process (<c>buildType</c> <c>messagestart</c>): its <c>messageStart</c>
	/// block, the message name a same-name throw in the same process instance starts its branch on; <c>name</c> is absent
	/// when the element has none. <c>null</c> for every other element and on a server that predates the element. A message
	/// start INSIDE an event sub-process is read as <see cref="DescribedNestedElement.Message"/> instead.
	/// </summary>
	[JsonPropertyName("messageStart")]
	public DescribedIntermediateEventName MessageStart { get; set; }

	/// <summary>
	/// For an event sub-process (<c>ProcessSchemaEventSubProcess</c>): what is drawn inside its frame - the nested
	/// elements and the flows between them, by nested element name. <c>null</c> for every other element and on a server
	/// that predates the member (CrtProcessBuilder 1.6.6.275; inner flow kind, condition and label from 1.6.6.276, branchesOnActivityResult from 1.6.6.277); an older server lists the nested flows in the top-level
	/// <see cref="DescribeProcessResult.Flows"/> with bare UIds as endpoints instead.
	/// <para>Read-only: no build or modify operation writes the inside of an event sub-process, so the member draws a
	/// warning when a described element is sent back. See <see cref="DescribedEventSubProcess"/>.</para>
	/// </summary>
	[JsonPropertyName("eventSubProcess")]
	public DescribedEventSubProcess EventSubProcess { get; set; }

	/// <summary>
	/// Captures every other field the server reports on an element so the description round-trips losslessly:
	/// a newer <c>CrtProcessBuilder</c> reporting a block this build does not declare reaches the command output
	/// verbatim instead of being discarded without a trace.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The configuration of an Approval element, read back from its parameters in the same vocabulary the
/// <c>approval</c> block accepts.
/// </summary>
public sealed class DescribedApproval {
	/// <summary>"Approval purpose" — the text shown to the approver.</summary>
	[JsonPropertyName("purpose")]
	public string Purpose { get; set; }

	/// <summary>"Approval object" — the resolved object NAME, the field to resubmit as <c>object</c>.</summary>
	[JsonPropertyName("object")]
	public string Object { get; set; }

	/// <summary>The approval object's entity schema UId as stored. Reported for traceability only.</summary>
	[JsonPropertyName("objectUId")]
	public string ObjectUId { get; set; }

	/// <summary>
	/// "Record Id" — the stored value as a STRING, which is not the shape the write contract takes: there
	/// <c>recordId</c> is an OBJECT naming one of <c>recordId</c> / <c>processParameter</c> /
	/// <c>sourceElement</c>+<c>sourceElementParameter</c>. A fixed record comes back as its <c>[#Lookup…#]</c>
	/// macro, which that object's own <c>recordId</c> member accepts verbatim; every other source comes back as
	/// its raw macro and has to be translated back into the member it came from.
	/// </summary>
	[JsonPropertyName("recordId")]
	public string RecordId { get; set; }

	/// <summary>The fixed record's display value, when the platform stored one. Read-only.</summary>
	[JsonPropertyName("recordIdDisplay")]
	public string RecordIdDisplay { get; set; }

	/// <summary>"Approver" — <c>user</c>, <c>manager</c> or <c>role</c>; null when the element has no approver.</summary>
	[JsonPropertyName("approverType")]
	public string ApproverType { get; set; }

	/// <summary>The employee, as stored. Reported for the <c>user</c> and <c>manager</c> types only.</summary>
	[JsonPropertyName("approverEmployee")]
	public string ApproverEmployee { get; set; }

	/// <summary>The employee's display value, when the platform stored one. Read-only.</summary>
	[JsonPropertyName("approverEmployeeDisplay")]
	public string ApproverEmployeeDisplay { get; set; }

	/// <summary>The approving role, as stored. Reported for the <c>role</c> type only.</summary>
	[JsonPropertyName("approverRole")]
	public string ApproverRole { get; set; }

	/// <summary>The role's display value, when the platform stored one. Read-only.</summary>
	[JsonPropertyName("approverRoleDisplay")]
	public string ApproverRoleDisplay { get; set; }

	/// <summary>"Approval may be delegated".</summary>
	[JsonPropertyName("allowDelegation")]
	public bool? AllowDelegation { get; set; }

	/// <summary>"Notify that approval is required".</summary>
	[JsonPropertyName("notifyApprover")]
	public bool? NotifyApprover { get; set; }

	/// <summary>The approver notification's "Email template" — the stored lookup macro.</summary>
	[JsonPropertyName("approverEmailTemplate")]
	public string ApproverEmailTemplate { get; set; }

	/// <summary>The approver template's display value, when the platform stored one. Read-only.</summary>
	[JsonPropertyName("approverEmailTemplateDisplay")]
	public string ApproverEmailTemplateDisplay { get; set; }

	/// <summary>"Notify about the approval result".</summary>
	[JsonPropertyName("notifyAuthor")]
	public bool? NotifyAuthor { get; set; }

	/// <summary>The author notification's "Email template" — the stored lookup macro.</summary>
	[JsonPropertyName("authorEmailTemplate")]
	public string AuthorEmailTemplate { get; set; }

	/// <summary>The author template's display value, when the platform stored one. Read-only.</summary>
	[JsonPropertyName("authorEmailTemplateDisplay")]
	public string AuthorEmailTemplateDisplay { get; set; }

	/// <summary>"Recipient" — the result notification's address.</summary>
	[JsonPropertyName("recipient")]
	public string Recipient { get; set; }

	/// <summary>"Ignore errors on sending" — reported only when the element actually carries the value.</summary>
	[JsonPropertyName("ignoreEmailErrors")]
	public bool? IgnoreEmailErrors { get; set; }

	/// <summary>
	/// The visa schema DERIVED for the approval object. Reported for traceability; it is never accepted as input.
	/// The platform's <c>SysApproval</c> fallback appears here when the object has no registered visa.
	/// </summary>
	[JsonPropertyName("approvalSchemaUId")]
	public string ApprovalSchemaUId { get; set; }

	/// <summary>Captures any field a newer server reports that this build does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The configuration of an Open edit page element, read back from its parameters.
/// <para>Declared rather than left to <c>AdditionalData</c> so the block is typed and documented at the tool
/// surface. (The Modify data <c>changeData</c> block is still undeclared and reaches callers through the extension
/// bag — worth aligning, but out of this story's scope.)</para>
/// </summary>
public sealed class DescribedOpenEditPage {
	/// <summary>The page schema NAME the element opens; null when the stored page UId does not resolve here.</summary>
	[JsonPropertyName("page")]
	public string Page { get; set; }

	/// <summary>The page schema UId as stored.</summary>
	[JsonPropertyName("pageSchemaUId")]
	public string PageSchemaUId { get; set; }

	/// <summary>The target object (entity) name, which the designer derives from the page.</summary>
	[JsonPropertyName("object")]
	public string Object { get; set; }

	/// <summary>
	/// The RECORD TYPE the page opens for, when the object is typed (<c>Activity</c> → Task / Call / Email).
	/// <c>null</c> for an untyped object. NOT a Classic-vs-Freedom marker. Feeding it back as <c>recordType</c> is
	/// OPTIONAL: a step keeps its type when it keeps its page or when the new page is registered for the type. A type the
	/// page is not registered for is refused. CrtProcessBuilder before 1.6.6.322 gives the step the first type of the page
	/// instead and refuses any other.
	/// </summary>
	[JsonPropertyName("pageTypeUId")]
	public string PageTypeUId { get; set; }

	/// <summary>Editing mode — <c>add</c> or <c>edit</c>; null on an element that stores no mode.</summary>
	[JsonPropertyName("editMode")]
	public string EditMode { get; set; }

	/// <summary>
	/// The values pre-filled on the new record (<c>add</c> mode), decoded the same way a Modify data element's
	/// assignments are. Reported whenever STORED — see the asymmetry noted on
	/// <see cref="DescribedElement.OpenEditPage"/>.
	/// </summary>
	[JsonPropertyName("defaultValues")]
	public List<JsonElement> DefaultValues { get; set; }

	/// <summary>Which record the page opens (<c>edit</c> mode), decoded back into its named source where provable.</summary>
	[JsonPropertyName("recordId")]
	public JsonElement? RecordId { get; set; }

	/// <summary>The recommendation shown on the opened page, when stored as a constant.</summary>
	[JsonPropertyName("recommendation")]
	public string Recommendation { get; set; }

	/// <summary>The hint shown behind the page's information button, when stored as a constant.</summary>
	[JsonPropertyName("hint")]
	public string Hint { get; set; }

	/// <summary>
	/// "Create a list of results by column" — the step's outcome as one result per value of a lookup column.
	/// <c>null</c> when the element stores none of it.
	/// </summary>
	[JsonPropertyName("resultsByColumn")]
	public DescribedOpenEditPageResultsByColumn ResultsByColumn { get; set; }

	/// <summary>
	/// "Log activity" and its scheduling fields. <c>null</c> when the element stores none of them — which is not the
	/// same as the designer showing them empty: the panel populates every one of these from schema defaults, so
	/// <c>null</c> means "nothing written", never "shown as blank".
	/// </summary>
	[JsonPropertyName("logActivity")]
	public DescribedOpenEditPageLogActivity LogActivity { get; set; }

	/// <summary>
	/// Who performs the step, and whether the page opens automatically. <c>null</c> on an element that carries no
	/// performer assignment — the designer's own initial state, not an error.
	/// <para><c>null</c> does NOT mean the step runs for nobody: the platform resolves an empty performer to the
	/// CURRENT USER's contact at run time, which is why the designer's card shows "User" and the current user for an
	/// element whose schema stores neither. Report it as "not assigned explicitly", not as a gap to fill.</para>
	/// </summary>
	[JsonPropertyName("performer")]
	public DescribedPerformer Performer { get; set; }

	/// <summary>
	/// Completion mode — <c>onSave</c> or <c>onConditions</c>. Derived from the stored flag, never from a designer
	/// caption: the captions for these two options differ between environments behind a platform feature switch.
	/// </summary>
	[JsonPropertyName("completionMode")]
	public string CompletionMode { get; set; }

	/// <summary>Forward-compatibility bag, so a newer server reporting more fields does not lose them.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The "Create a list of results by column" configuration of an Open edit page element.
/// <para>Reading it back is the only way to see the result list a step offers; the flows that branch on those
/// results are built with <c>flows[].results</c> on create and <c>setFlowResults</c> on modify, as for the other
/// activity results.</para>
/// </summary>
public sealed class DescribedOpenEditPageResultsByColumn {
	/// <summary>Whether the results list is generated; <c>null</c> when the flag is not stored on the element.</summary>
	[JsonPropertyName("enabled")]
	public bool? Enabled { get; set; }

	/// <summary>
	/// The chosen column's NAME — what a caller feeds back as <c>column</c>. <c>null</c> when no column is stored, or
	/// when its UId no longer resolves on this environment (check <see cref="ColumnUId"/> to tell those apart).
	/// </summary>
	[JsonPropertyName("column")]
	public string Column { get; set; }

	/// <summary>The column's UId as stored, so an unresolvable one stays visible rather than reading as "no column".</summary>
	[JsonPropertyName("columnUId")]
	public string ColumnUId { get; set; }

	/// <summary>Forward-compatibility bag, so a newer server reporting more fields does not lose them.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The "Log activity" configuration of an Open edit page element: whether the step creates an Activity record, and
/// the scheduling fields the designer reveals under that checkbox.
/// </summary>
public sealed class DescribedOpenEditPageLogActivity {
	/// <summary>
	/// Whether the step logs an activity (<c>CreateActivity</c>). <c>null</c> when the element stores no flag of
	/// its own — which does NOT mean it logs nothing. The platform materializes the user-task schema's own default
	/// onto a new element, and that default is VERSION-DEPENDENT: measured ON (with a 5-minute duration) on a
	/// 10.1.628 core, while the 7.8.0 schema ships it off. So never narrate a <c>null</c> as "this step logs no
	/// activity"; report that the element carries no explicit flag and the environment's schema default decides.
	/// </summary>
	[JsonPropertyName("enabled")]
	public bool? Enabled { get; set; }

	/// <summary>"Start in" — the delay before the activity starts.</summary>
	[JsonPropertyName("startIn")]
	public DescribedActivityInterval StartIn { get; set; }

	/// <summary>"Planned duration".</summary>
	[JsonPropertyName("duration")]
	public DescribedActivityInterval Duration { get; set; }

	/// <summary>"Remind in" — the reminder offset.</summary>
	[JsonPropertyName("remindIn")]
	public DescribedActivityInterval RemindIn { get; set; }

	/// <summary>"Show in calendar" — whether the activity appears in the scheduler.</summary>
	[JsonPropertyName("showInCalendar")]
	public bool? ShowInCalendar { get; set; }

	/// <summary>
	/// "Priority" as its lookup NAME — what a caller feeds back. <c>null</c> when no priority is stored or the
	/// stored id no longer resolves; <see cref="PriorityId"/> tells those two apart.
	/// </summary>
	[JsonPropertyName("priority")]
	public string Priority { get; set; }

	/// <summary>The stored priority record id, so an unresolvable one stays visible.</summary>
	[JsonPropertyName("priorityId")]
	public string PriorityId { get; set; }

	/// <summary>Forward-compatibility bag, so a newer server reporting more fields does not lose them.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// One scheduling interval: the stored number together with the unit its separate period parameter selects.
/// <para>The pair travels as one value on purpose. The platform stores the number and the unit in INDEPENDENT
/// parameters, so a number read without its unit means nothing — 30 is thirty minutes or thirty days depending on a
/// second parameter entirely.</para>
/// </summary>
public sealed class DescribedActivityInterval {
	/// <summary>The stored amount.</summary>
	[JsonPropertyName("value")]
	public int? Value { get; set; }

	/// <summary>
	/// The unit token — <c>minutes</c>, <c>hours</c>, <c>days</c>, <c>weeks</c> or <c>months</c>. <c>null</c> when no
	/// period is stored (the runtime then uses the schema default) or the stored one is outside those five.
	/// </summary>
	[JsonPropertyName("unit")]
	public string Unit { get; set; }

	/// <summary>The raw stored period integer, so an unrecognized value stays visible rather than swallowed.</summary>
	[JsonPropertyName("period")]
	public int? Period { get; set; }

	/// <summary>Forward-compatibility bag.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The email configuration of a Send email element, read back from its parameters.</summary>
public sealed class DescribedEmail {
	/// <summary>Send mode: <c>auto</c> or <c>manual</c>; null when not set on the element.</summary>
	[JsonPropertyName("mode")]
	public string Mode { get; set; }

	/// <summary>The sender formula (<c>[#Lookup.{objectUId}.{mailboxId}#]</c>); null when no sender is set.</summary>
	[JsonPropertyName("sender")]
	public string Sender { get; set; }

	/// <summary>Human-readable sender identity (mailbox name / address) when the schema carries one.</summary>
	[JsonPropertyName("senderDisplay")]
	public string SenderDisplay { get; set; }

	/// <summary>The subject — a plain constant or a formula expression; null when not set.</summary>
	[JsonPropertyName("subject")]
	public string Subject { get; set; }

	/// <summary>
	/// Which message the element sends: <c>custom</c> (<c>BodyTemplateType = "1"</c>) or <c>template</c>
	/// (<c>"0"</c>); null when the element carries no stored mode — which the platform RUNS as template mode, so null
	/// beside a null <see cref="Template"/> is the pre-run signal of the <c>Localizable template not found</c> trap.
	/// Null also from a server that predates template mode (ENG-95986), which reports no such member.
	/// </summary>
	[JsonPropertyName("messageSource")]
	public string MessageSource { get; set; }

	/// <summary>TEMPLATE mode: the stored <c>EmailTemplate</c> record id; null when none is set. Re-appliable through <c>email.template</c>.</summary>
	[JsonPropertyName("template")]
	public string Template { get; set; }

	/// <summary>The template's name as the designer shows it; null when the schema stores no display value.</summary>
	[JsonPropertyName("templateDisplay")]
	public string TemplateDisplay { get; set; }

	/// <summary>
	/// The entity the template's macros resolve against — the macro-source parameter's reference object by name;
	/// null when the element carries none (a template without an object cannot be personalized).
	/// </summary>
	[JsonPropertyName("templateObject")]
	public string TemplateObject { get; set; }

	/// <summary>
	/// TEMPLATE mode: the macro-source record binding (<c>EmailTemplateEntityId</c>) with its source and value,
	/// projected like a recipient; null when unbound. Re-appliable through <c>email.templateEntity</c>.
	/// </summary>
	[JsonPropertyName("templateEntity")]
	public DescribedParameter TemplateEntity { get; set; }

	/// <summary>
	/// True when the element carries a custom-message body. A lightweight presence flag beside <see cref="Body"/>,
	/// for callers that only need to know a body exists without pulling the (possibly large) decoded HTML.
	/// <para>Nullable defensively, NOT because a known server omits it: the flag is a non-nullable <c>bool</c>
	/// DataMember introduced in the same server commit as the email block, so every build that reports the block
	/// reports the flag too. <c>null</c> therefore means the flag was absent, which no shipped server produces —
	/// treat it as unknown rather than <c>false</c> if it ever appears. The degradation that DOES occur is the whole
	/// block arriving null, which is what an older package produces.</para>
	/// </summary>
	[JsonPropertyName("hasBody")]
	public bool? HasBody { get; set; }

	/// <summary>
	/// The custom-message body HTML, with the platform's process-macro image tokens DECODED back into the friendly
	/// authoring placeholders (<c>[[param:Name]]</c> / <c>[[element:Element.Output(.Column)]]</c>) — the round-trip
	/// of <c>email.body</c>, so a caller reads it in the same form it would author and can edit it in place on a
	/// modify — but the decode is NOT a guaranteed inverse of the create/modify resolve: a parameter renamed or
	/// removed since describe read it, or literal <c>[[…]]</c> characters a human typed into the designer's content
	/// editor (which decode echoes untouched), are REJECTED when written back, so a read-modify-write of a body the
	/// caller never semantically changed can still fail the whole operation. <c>null</c> from a server that predates
	/// the body-macro feature (that older package reports only <see cref="HasBody"/>); a macro token whose UIds no
	/// longer resolve is left as the raw <c>&lt;img&gt;</c> token (the server's decode is best-effort). Can be large,
	/// and there is NO opt-out — every <c>describe</c> on a process with email elements carries it — so
	/// <see cref="HasBody"/> stays the cheap presence flag when the HTML itself is not needed.
	/// </summary>
	[JsonPropertyName("body")]
	public string Body { get; set; }

	/// <summary>Importance token (<c>none</c>/<c>normal</c>/<c>high</c>/<c>low</c>); null when not set.</summary>
	[JsonPropertyName("importance")]
	public string Importance { get; set; }

	/// <summary>The ignore-sending-errors flag; null when not set on the element.</summary>
	[JsonPropertyName("ignoreErrors")]
	public bool? IgnoreErrors { get; set; }

	/// <summary>To recipients — the element's dynamic <c>Recipient&lt;N&gt;</c> parameters that carry a value.</summary>
	[JsonPropertyName("to")]
	public List<DescribedParameter> To { get; set; }

	/// <summary>Cc recipients — the dynamic <c>CopyRecipient&lt;N&gt;</c> parameters that carry a value.</summary>
	[JsonPropertyName("cc")]
	public List<DescribedParameter> Cc { get; set; }

	/// <summary>Bcc recipients — the dynamic <c>BlindCopyRecipient&lt;N&gt;</c> parameters that carry a value.</summary>
	[JsonPropertyName("bcc")]
	public List<DescribedParameter> Bcc { get; set; }

	/// <summary>The manual-mode performer; null when the element carries no performer assignment.</summary>
	[JsonPropertyName("performer")]
	public DescribedPerformer Performer { get; set; }

	/// <summary>
	/// The element's attachment rows, one entry per stored <c>Attachments&lt;N&gt;</c> slot, in the element's stored
	/// order - the designer's row order, the order the email attaches them, so slot numbers can have gaps and need not
	/// ascend (CrtProcessBuilder 1.6.6.128; 1.6.6.127 sorted them by slot number) - in the write shape of <c>email.attachments</c> plus the describe-only <see cref="DescribedEmailAttachment.Slot"/>,
	/// <see cref="DescribedEmailAttachment.BindingLevels"/> and <see cref="DescribedEmailAttachment.Issues"/> - so the
	/// list can be edited and sent back (modify REPLACES the element's attachments with the list it is sent).
	/// <c>null</c> when the element carries no attachment slot, and from a server that predates the member.
	/// </summary>
	[JsonPropertyName("attachments")]
	public List<DescribedEmailAttachment> Attachments { get; set; }

	/// <summary>
	/// Captures every other field the server reports inside the email block so the description round-trips
	/// losslessly: a newer <c>CrtProcessBuilder</c> reporting something this build does not declare — a body format,
	/// a further email member — reaches the command output verbatim instead of being
	/// discarded without a trace. This block is where the next email feature lands, so it needs the bag most.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// One attachment row of a Send email element, read back off its <c>Attachments&lt;N&gt;</c> slot. Mirrors the server's
/// <c>DescribeSendEmailAttachment</c>: the source in the write shape of an <c>email.attachments</c> entry (at most one of
/// <see cref="ProcessParameter"/>, <see cref="SourceElement"/> + <see cref="SourceElementParameter"/>,
/// <see cref="Expression"/>), and the describe-only members a write ignores with a warning.
/// </summary>
public sealed class DescribedEmailAttachment {
	/// <summary>The process parameter holding the files (a FileCollection, a File, or a dotted item of a collection).</summary>
	[JsonPropertyName("processParameter")]
	public string ProcessParameter { get; set; }

	/// <summary>The element whose output holds the files; paired with <see cref="SourceElementParameter"/>.</summary>
	[JsonPropertyName("sourceElement")]
	public string SourceElement { get; set; }

	/// <summary>The output of <see cref="SourceElement"/> holding the files, e.g. <c>ObjectFiles</c> or <c>ReportFiles</c>.</summary>
	[JsonPropertyName("sourceElementParameter")]
	public string SourceElementParameter { get; set; }

	/// <summary>A stored formula the decoder could not name as a parameter or an element output, reported as written.</summary>
	[JsonPropertyName("expression")]
	public string Expression { get; set; }

	/// <summary>Declared by the write shape only so a refusal can name it; a file has no constant form, so describe never fills it.</summary>
	[JsonPropertyName("value")]
	public string Value { get; set; }

	/// <summary>Describe-only: the stored attachment parameter, e.g. <c>Attachments1</c>.</summary>
	[JsonPropertyName("slot")]
	public string Slot { get; set; }

	/// <summary>
	/// Describe-only: which levels of the slot are bound - <c>both</c> (the collection and its file item),
	/// <c>outerOnly</c>, <c>itemOnly</c> (a single File) or <c>none</c>.
	/// </summary>
	[JsonPropertyName("bindingLevels")]
	public string BindingLevels { get; set; }

	/// <summary>Describe-only: sentences naming a stored shape that would fail or surprise at run time; <c>null</c> when none.</summary>
	[JsonPropertyName("issues")]
	public List<string> Issues { get; set; }

	/// <summary>Every other member a newer server reports on the entry, kept so the read-back stays lossless.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// Which process a Sub-process element calls, read back off the element. Mirrors the server's
/// <c>DescribeSubProcessInfo</c> field for field.
/// </summary>
public sealed class DescribedSubProcess {
	/// <summary>
	/// The called process's schema NAME, or the raw UId when that process no longer resolves - describe never
	/// fails over a dangling reference, it reports what the element actually stores. <c>null</c> when the element
	/// calls nothing yet, which is a real state rather than a broken one.
	/// </summary>
	[JsonPropertyName("process")]
	public string Process { get; set; }

	/// <summary>The called process's schema UId, exactly as the element stores it.</summary>
	[JsonPropertyName("processUId")]
	public string ProcessUId { get; set; }

	/// <summary>The called process's display caption, as the process library shows it; null when it does not resolve.</summary>
	[JsonPropertyName("processCaption")]
	public string ProcessCaption { get; set; }

	/// <summary>
	/// True when the element runs the called process once per item of a collection: it carries two collections and
	/// three iteration counters instead of the called process's parameters, so the names a mapping would use
	/// address nothing on it.
	/// <para>Such an element IS configurable: see <see cref="MultiInstanceOptions"/>, which carries how it
	/// iterates and round-trips into the write side's <c>multiInstanceOptions</c> block. A RETARGET and a
	/// re-synchronization are both available on it, through the same <c>subProcess</c> block: the element is
	/// de-converted, the ordinary applier does the work against a single-instance element with every guard it
	/// carries, and it is re-converted around the SAME five parameter objects, so their UIds survive the round
	/// trip. That is what the process designer does for the same edit. An unrelated <c>setElement</c> is not
	/// refused either: it is applied, the element's re-synchronization is skipped, and a warning says so.</para>
	/// <para>Nullable defensively, like <see cref="DescribedEmail.HasBody"/> and for the same reason: no shipped
	/// server omits it, but a flag whose absence deserializes to <c>false</c> would read as "plain call activity"
	/// - the wrong side to fail toward on the field that says the element's parameters are not where they look.</para>
	/// </summary>
	[JsonPropertyName("multiInstance")]
	public bool? MultiInstance { get; set; }

	/// <summary>
	/// Whether the element still carries every parameter the called process declares. <c>null</c> means that
	/// process could not be read, which is UNKNOWN and never "out of sync".
	/// <para>THE RECIPE, which is what to do rather than why it works: save the caller, <b>describe it once</b>,
	/// change the callee, then describe again and read this flag. The middle read is what makes the last one
	/// meaningful, and between the callee change and the final read do not run, re-read or compile the caller.
	/// On some processes <c>false</c> arrives without the recipe; it is never harmful to follow anyway.</para>
	/// <para>The MECHANISM is deliberately not restated here. It was wrong in three consecutive releases, each
	/// version consistent with everything a stand could show, because the errors were visible only in platform
	/// source — so it lives in
	/// <c>docs/knowledge/platform/subprocess-insync-depends-on-the-schema-instance.md</c> with its evidence, its
	/// date and its line numbers, where a correction moves one file that is expected to carry uncertainty.</para>
	/// <para>The test is ONE-DIRECTIONAL and a DROPPED parameter is invisible to it. It asks whether every
	/// parameter the CALLEE declares is present on the element, so a callee that ADDS one flips this to
	/// <c>false</c> while a callee that REMOVES one leaves it <c>true</c> — the element merely carries an extra.
	/// Measured. A code RENAME reads as an add plus a remove and does flip it.</para>
	/// <para>It does NOT see a CAPTION. The element keeps its own copy of each parameter's caption, so a callee
	/// that renames only the caption leaves this <c>true</c> while the two texts differ - measured. That is the
	/// right half to be sensitive to, because the runtime binds by CODE and a caption has no effect on delivery;
	/// but <c>true</c> means "the element carries every parameter the callee declares", NOT "the element matches
	/// the callee".</para>
	/// <para>On a MULTI-INSTANCE element this flag carries NO information in either direction, and neither value
	/// is drift. Such an element carries an input collection, an output collection and three iteration counters
	/// INSTEAD of the callee's parameters, so the test reads <c>false</c> whenever the callee declares anything
	/// and VACUOUSLY <c>true</c> against a callee that declares nothing - it asks whether every callee parameter
	/// is present, and that holds over an empty set. Read
	/// <see cref="DescribedMultiInstanceOptions.CalleeInSync"/> instead, which asks the same question one level
	/// down where the contract actually lives, and a re-synchronization IS available on such an element
	/// (<c>subProcess.resync: true</c>). Read this flag together with
	/// <see cref="DescribedSubProcess.MultiInstance"/>, never alone.</para>
	/// </summary>
	[JsonPropertyName("inSync")]
	public bool? InSync { get; set; }

	/// <summary>
	/// How the element iterates, when it does. Absent - and <c>null</c> - on an element that calls the process
	/// once, so the block's PRESENCE is itself the answer.
	/// <para>Mirrored as a TYPED member even though <see cref="AdditionalData"/> would carry it as raw extension
	/// data: the XML doc on a typed member is the agent-facing contract surface, extension data carries none, and
	/// clio's own tests can only assert against typed members.</para>
	/// </summary>
	[JsonPropertyName("multiInstanceOptions")]
	public DescribedMultiInstanceOptions MultiInstanceOptions { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare. Every server-built
	/// configuration block here carries one, and the reason is the failure this whole block exists to close one
	/// level up: the describe output is re-serialized from this model, so a field a later CrtProcessBuilder adds
	/// is dropped on the way to the caller with nothing logged and a read-back that looks complete.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A multi-instance element's iteration configuration. Mirrors the server's
/// <c>DescribeMultiInstanceOptions</c> field for field, and round-trips into the write side's
/// <c>multiInstanceOptions</c> block without translation.
/// <para>The five parameter roles are reported as NAMES, which is what a caller can act on: mappings and
/// describe output work in names, and the UIds are an implementation detail the server mints. A role is
/// <c>null</c> when its stored UId resolves to no parameter on the element - a MALFORMED element, and the only
/// warning a caller gets, because the platform's own load path throws on exactly that state rather than
/// reporting it.</para>
/// </summary>
public sealed class DescribedMultiInstanceOptions {
	/// <summary>
	/// Always <c>true</c> on a block that is present at all - the block is absent on an element that calls the
	/// process once. Present so the read feeds straight back into the write side's <c>enabled</c>.
	/// </summary>
	[JsonPropertyName("enabled")]
	public bool? Enabled { get; set; }

	/// <summary>
	/// <c>Sequential</c> or <c>Parallel</c>, spelled as the write side accepts them.
	/// <para>The EFFECTIVE value, including the default the stored metadata suppresses - a caller cannot act on
	/// "absent". Reported as the string rather than the stored number because the write side REFUSES a number, so
	/// echoing one back would produce a block that does not re-apply.</para>
	/// <para><c>Parallel</c> does not by itself mean concurrent threads: it changes the generated flow topology,
	/// and background mode does NOT buy concurrency either: it moves each iteration onto the background job
	/// queue, whose continuations are consumed under a per-process distributed lock
	/// (<c>ContinueProcessCommandConsumer.TryExecuteWithinLock</c>), so the iterations of one instance are
	/// queued rather than simultaneous: on a stand, three <c>Parallel</c> iterations with background mode did
	/// not overlap.</para>
	/// </summary>
	[JsonPropertyName("executionMode")]
	public string ExecutionMode { get; set; }

	/// <summary>
	/// Whether a failed iteration lets the process continue instead of failing. The EFFECTIVE value, including
	/// the suppressed default of <c>false</c>. It changes only what happens AFTER a failure - the
	/// failed-iteration counter is incremented either way.
	/// </summary>
	[JsonPropertyName("ignoreErrors")]
	public bool? IgnoreErrors { get; set; }

	/// <summary>
	/// The name of the collection parameter the element iterates. Its <c>itemProperties</c> are the called
	/// process's contract, and they are where a per-item value is mapped - the run time binds them BY NAME, and
	/// answers an unmatched name with silence rather than an error.
	/// </summary>
	[JsonPropertyName("inputCollection")]
	public string InputCollection { get; set; }

	/// <summary>
	/// The name of the collection parameter that receives one item per completed iteration. Do NOT write values
	/// into its item properties: the platform derives them and clears them on every synchronization.
	/// </summary>
	[JsonPropertyName("outputCollection")]
	public string OutputCollection { get; set; }

	/// <summary>
	/// The name of the counter the run time writes the completed-iteration count into.
	/// <para>Its mid-run value is not what it looks like: the parallel barrier uses it as an arrival counter and
	/// the End token overwrites it with total minus failed before persisting.</para>
	/// </summary>
	[JsonPropertyName("completedIterationsCount")]
	public string CompletedIterationsCount { get; set; }

	/// <summary>The name of the counter the run time writes the terminated-iteration count into.</summary>
	[JsonPropertyName("terminatedIterationsCount")]
	public string TerminatedIterationsCount { get; set; }

	/// <summary>The name of the counter the run time writes the total-iteration count into.</summary>
	[JsonPropertyName("totalIterationsCount")]
	public string TotalIterationsCount { get; set; }

	/// <summary>
	/// Whether the two collections still carry every parameter the called process declares — the question
	/// <see cref="DescribedSubProcess.InSync"/> asks for a single-instance element, asked one level down where a
	/// multi-instance element's contract actually lives.
	/// <para>Read THIS one on a multi-instance element, not <c>inSync</c>. <c>inSync</c> compares the callee
	/// against the element's ROOT parameters, which here are the five service ones, so it says nothing:
	/// <c>false</c> whenever the callee declares anything, and vacuously <c>true</c> against a callee that
	/// declares nothing. The two are separate fields on purpose: redefining <c>inSync</c> would have
	/// changed what a shipped field means with no wire change at all — same name, same type, same JSON — and no
	/// deserializer, schema check or version negotiation could have seen it.</para>
	/// <para><c>false</c> means a re-synchronization is owed, and there is one to ask for: send
	/// <c>subProcess.resync: true</c>. The element is de-converted, re-synchronized and re-converted around the
	/// same five parameters, which is what the process designer does for the same edit; the five keep their UIds
	/// and the collection-level mapping survives. What does not survive is a per-item mapping onto a parameter
	/// the callee no longer declares — the item goes with the parameter.</para>
	/// <para>ONE-DIRECTIONAL, like <c>inSync</c>: it asks whether everything the callee declares is present, so a
	/// callee that ADDS a parameter flips it to <c>false</c> while one that REMOVES a parameter leaves it
	/// <c>true</c>. <c>null</c> means the called process could not be read — UNKNOWN, never "out of sync".</para>
	/// <para>Absent on a CrtProcessBuilder that predates the field, which deserializes to <c>null</c> and is
	/// therefore indistinguishable from "could not read the callee". Both mean: do not act on it.</para>
	/// </summary>
	[JsonPropertyName("calleeInSync")]
	public bool? CalleeInSync { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare - the same reason every
	/// other server-built block here carries one: the describe output is re-serialized from this model, so a
	/// field a later CrtProcessBuilder adds would otherwise be dropped silently.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The configuration of a Pre-configured page element, read back from its parameters. Mirrors the server's
/// <c>DescribePreconfiguredPageInfo</c> field for field.
/// </summary>
public sealed class DescribedPreconfiguredPage {
	/// <summary>
	/// The referenced page's client-unit schema name, or the raw UId when the page no longer resolves — describe
	/// never fails over a dangling reference, it reports what the element actually stores.
	/// </summary>
	[JsonPropertyName("page")]
	public string Page { get; set; }

	/// <summary>
	/// The page's UI generation: <c>freedom</c> or <c>classic</c>; null when the page could not be read at all.
	/// It decides which fields the element can carry — completing buttons are Freedom-only, the connected-object
	/// pair is Classic-only.
	/// </summary>
	[JsonPropertyName("pageUiType")]
	public string PageUiType { get; set; }

	/// <summary>"Who performs the task?"; null when the element carries no performer.</summary>
	[JsonPropertyName("performer")]
	public DescribedPreconfiguredPagePerformer Performer { get; set; }

	/// <summary>
	/// The completing buttons, in stored order. Read it together with <see cref="PageUiType"/>: on
	/// <c>freedom</c> an EMPTY list means none are selected — an element that can never finish at run time; on
	/// <c>classic</c> the member is <c>null</c> (NOT APPLICABLE — such a page completes through its own
	/// page-designer buttons, whose model this contract does not carry, so do not report it as broken); on a null
	/// page type an empty list means nothing, because the page could not be read.
	/// </summary>
	[JsonPropertyName("buttons")]
	public List<DescribedPreconfiguredPageButton> Buttons { get; set; }

	/// <summary>"Recommendations for filling in the page" — a single line; null when unset.</summary>
	[JsonPropertyName("recommendation")]
	public string Recommendation { get; set; }

	/// <summary>
	/// The page's data sources, each with the ELEMENT PARAMETER holding the id of the record the page saved.
	/// Empty when the element has none; null from a server that does not report them yet.
	/// <para>The parameter named here is the handle a mapping uses to pass the saved record to a later element. The
	/// element's own parameter list may carry it too, but only this member says which data source it belongs to.</para>
	/// </summary>
	[JsonPropertyName("dataSources")]
	public List<DescribedPreconfiguredPageDataSource> DataSources { get; set; }

	/// <summary>
	/// CLASSIC UI pages only: the "Connected object" entity schema name. Null for a Freedom UI page, which carries
	/// its object in its own data sources instead.
	/// </summary>
	[JsonPropertyName("connectedObject")]
	public string ConnectedObject { get; set; }

	/// <summary>CLASSIC UI pages only: the "Record of connected object" value. Null for a Freedom UI page.</summary>
	[JsonPropertyName("connectedObjectRecord")]
	public string ConnectedObjectRecord { get; set; }

	/// <summary>
	/// Whether the element's page parameters still match the referenced page. <c>null</c> means the page could not
	/// be read, which is deliberately NOT the same as <c>false</c>. Read-only: describe reports drift and never
	/// fixes it — any <c>setElement</c> touching the element re-synchronizes it.
	/// </summary>
	[JsonPropertyName("inSync")]
	public bool? InSync { get; set; }

	/// <summary>
	/// Page parameters that are NOT on the element and never will be under that name — the name is already taken
	/// by a parameter the element itself owns. Empty in the ordinary case. <c>null</c> means UNKNOWN, from either
	/// of two causes: the page's parameters could not be read (in which case <see cref="InSync"/> is null too —
	/// they are always null together), or the server is an older CrtProcessBuilder that does not report them.
	/// <para>Read it alongside <see cref="InSync"/>, never instead of it. A shadowed parameter is a stable end
	/// state rather than drift, so <c>inSync</c> stays <c>true</c> — it means "nothing left to synchronize", NOT
	/// "the element carries every page parameter". Mapping to one of these names silently targets the element's
	/// own parameter instead of the page's.</para>
	/// </summary>
	[JsonPropertyName("shadowedPageParameters")]
	public List<string> ShadowedPageParameters { get; set; }

	/// <summary>
	/// Captures every field a newer server reports that this build does not declare, so it reaches the printed
	/// JSON instead of being dropped — the failure mode that silenced this whole block twice before it existed.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }}

/// <summary>The performer of a Pre-configured page element ("Who performs the task?").</summary>
public sealed class DescribedPreconfiguredPagePerformer {
	/// <summary>Performer kind: <c>user</c>, <c>manager</c>, or <c>role</c>.</summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary>For user/manager: the contact formula on the <c>OwnerId</c> parameter; null when unset.</summary>
	[JsonPropertyName("contact")]
	public string Contact { get; set; }

	/// <summary>For role: the role lookup value on the <c>RoleId</c> parameter; null when unset.</summary>
	[JsonPropertyName("role")]
	public string Role { get; set; }

	/// <summary>
	/// "Show page automatically" — reported ONLY for a <c>user</c> performer, because the runtime ignores it when
	/// the task runs for anyone else. Null on a role/manager performer means "not applicable". Null on a
	/// <c>user</c> performer means ENABLED — the task schema's default applies, and a designer-built element
	/// stores no value of its own — so do NOT write <c>showPage: true</c> back to "fix" it.
	/// </summary>
	[JsonPropertyName("showPage")]
	public bool? ShowPage { get; set; }

	/// <summary>
	/// Captures every field a newer server reports that this build does not declare, so it reaches the printed
	/// JSON instead of being dropped — the failure mode that silenced this whole block twice before it existed.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }}

/// <summary>One page data source of a Pre-configured page element, with the parameter carrying its record id.</summary>
public sealed class DescribedPreconfiguredPageDataSource {
	/// <summary>The data source's name on the page (for example <c>PDS</c>).</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>The entity the data source reads and writes; the raw UId when the schema no longer resolves.</summary>
	[JsonPropertyName("entitySchemaName")]
	public string EntitySchemaName { get; set; }

	/// <summary>
	/// The element parameter holding the record id — <c>DataSource_&lt;name&gt;_&lt;primary column&gt;</c>. Use it
	/// as a mapping source to pass the saved record downstream, or set it to pre-open the page on an existing one.
	/// </summary>
	[JsonPropertyName("parameter")]
	public string Parameter { get; set; }

	/// <summary>
	/// Captures every field a newer server reports that this build does not declare, so it reaches the printed
	/// JSON instead of being dropped — the failure mode that silenced this whole block twice before it existed.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }}

/// <summary>One completing button of a Pre-configured page element.</summary>
public sealed class DescribedPreconfiguredPageButton {
	/// <summary>The button's view-element name on the page.</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>The button's caption as stored on the element.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>The page event that completes the step — <c>clicked</c>.</summary>
	[JsonPropertyName("event")]
	public string Event { get; set; }

	/// <summary>Whether pressing it validates the page first. Absent on the element reads as the card default (true).</summary>
	[JsonPropertyName("validate")]
	public bool? Validate { get; set; }

	/// <summary>
	/// Captures every field a newer server reports that this build does not declare, so it reaches the printed
	/// JSON instead of being dropped — the failure mode that silenced this whole block twice before it existed.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }}

/// <summary>
/// The performer of a user-task element ("Who performs the task?"), read back from its performer-assignment
/// options: top-level on a described Perform task, inside the <c>email</c> block on a described Send email element,
/// and inside the <c>openEditPage</c> block on a described Open edit page element.
/// <para>One JSON shape, one type. Rules that differ BETWEEN elements — Send email offers the block only in manual
/// send mode, Open edit page offers it unconditionally — are write-side availability rules and live in the tool
/// descriptions and on each element's own property doc, not here. A second class per element would be two hand-
/// synchronised declarations of the same five fields, which is exactly how they drift.</para>
/// </summary>
public sealed class DescribedPerformer {
	/// <summary>Performer kind: <c>user</c>, <c>manager</c>, or <c>role</c>.</summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary>For user/manager: the contact formula on the <c>OwnerId</c> parameter; null when unset.</summary>
	[JsonPropertyName("contact")]
	public string Contact { get; set; }

	/// <summary>For role: the role formula on the <c>RoleId</c> parameter; null when unset.</summary>
	[JsonPropertyName("role")]
	public string Role { get; set; }

	/// <summary>Human-readable role name when the schema carries one.</summary>
	[JsonPropertyName("roleDisplay")]
	public string RoleDisplay { get; set; }

	/// <summary>The "open the execution page automatically" flag; null when not set on the element.</summary>
	[JsonPropertyName("showPage")]
	public bool? ShowPage { get; set; }
	/// <summary>
	/// Forward-compatibility bag, so a newer server reporting more performer fields does not lose them. Added when
	/// the Open edit page element started reporting through this type: the duplicate it replaced carried one, and
	/// dropping it would have silently narrowed what a newer server can report.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }

}

/// <summary>
/// One BOUND host-entity connection of an element, as the server decoded it.
/// </summary>
/// <remarks>
/// Hybrid by design: <see cref="Value"/> is the raw persisted macro and exactly one of
/// <see cref="RecordId"/>+<see cref="ReferenceSchema"/> / <see cref="ProcessParameter"/> /
/// <see cref="SourceElement"/>+<see cref="SourceElementParameter"/> / <see cref="Expression"/> is the decoded form,
/// in the same shape <c>setConnections</c> accepts. A macro the server does not recognise arrives as
/// <see cref="Expression"/> carrying the original text, so nothing is lost and a future platform macro degrades
/// instead of breaking the read.
/// <para>Every member is declared here on purpose, but that is NOT a substitute for an overflow bag: a field the
/// server reports and this type does not declare is still discarded without a trace, which is the same silent-loss
/// failure the connections feature exists to remove. Unlike <see cref="DescribeProcessResult"/>,
/// <see cref="DescribedElement"/>, <see cref="DescribedEmail"/> and <see cref="DescribedFlow"/>, this type
/// has no <c>[JsonExtensionData]</c> yet — an accepted gap on the connections ticket's own surface, not something these
/// remarks endorse. Add one here when that ticket is next touched.</para>
/// </remarks>
public sealed class DescribedConnection {
	/// <summary>The host-entity column the connection binds (for example <c>Account</c>).</summary>
	[JsonPropertyName("column")]
	public string Column { get; set; }

	/// <summary>
	/// Whether a connection-registry row registers this column. <c>false</c> does NOT mean the value is unwritten —
	/// it is — but the connection is ignored by the record page's connections detail, Next Steps, email
	/// auto-relation rules and quick-add, and is normally absent from the designer's connections block too.
	/// </summary>
	[JsonPropertyName("registered")]
	public bool Registered { get; set; }

	/// <summary>The platform value source (<c>Script</c> for every designer-authored connection).</summary>
	[JsonPropertyName("source")]
	public string Source { get; set; }

	/// <summary>The raw persisted value, verbatim.</summary>
	[JsonPropertyName("value")]
	public string Value { get; set; }

	/// <summary>Decoded fixed record: the bound record's id. Paired with <see cref="ReferenceSchema"/>.</summary>
	[JsonPropertyName("recordId")]
	public string RecordId { get; set; }

	/// <summary>Decoded fixed record: the referenced entity's NAME, resolved from the UId inside the macro.</summary>
	[JsonPropertyName("referenceSchema")]
	public string ReferenceSchema { get; set; }

	/// <summary>Decoded process-parameter source: the process parameter's name.</summary>
	[JsonPropertyName("processParameter")]
	public string ProcessParameter { get; set; }

	/// <summary>Decoded element-output source: the source element's name.</summary>
	[JsonPropertyName("sourceElement")]
	public string SourceElement { get; set; }

	/// <summary>Decoded element-output source: the parameter name on that element.</summary>
	[JsonPropertyName("sourceElementParameter")]
	public string SourceElementParameter { get; set; }

	/// <summary>The raw macro when no dialect decodes it — a system variable, a system setting, or a newer macro.</summary>
	[JsonPropertyName("expression")]
	public string Expression { get; set; }
}

/// <summary>
/// The trigger of a signal start element (what starts the process): a record event, or a custom signal by
/// <see cref="Name"/>.
/// </summary>
public sealed class DescribedSignal {
	/// <summary>
	/// The custom signal the element waits for. Null for a record event and on a server that does not report it.
	/// Read-only: a create or modify <c>signal</c> block that names a custom signal is refused.
	/// </summary>
	[JsonPropertyName("name")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Name { get; set; }

	/// <summary>Triggering entity (object) name.</summary>
	[JsonPropertyName("entity")]
	public string Entity { get; set; }

	/// <summary>Triggering entity schema UId.</summary>
	[JsonPropertyName("entitySchemaUId")]
	public string EntitySchemaUId { get; set; }

	/// <summary>The record change that starts the process: <c>added</c>, <c>modified</c>, or <c>deleted</c> (a single event — the designer has no combined trigger).</summary>
	[JsonPropertyName("on")]
	public string On { get; set; }

	/// <summary>
	/// For an <c>on: modified</c> signal restricted to specific columns: the tracked column names (the process fires
	/// only when one of them changes). <c>null</c> for an any-change signal or a non-modified trigger. Round-trips into
	/// a <c>create-business-process</c>/<c>modify-business-process</c> <c>signal.changedColumns</c>.
	/// </summary>
	[JsonPropertyName("changedColumns")]
	public List<string> ChangedColumns { get; set; }
}

/// <summary>
/// The schedule of a timer start read back in the <c>timer</c> block vocabulary (ENG-91849). Mirrors the server's
/// <c>DescribeTimerInfo</c>: only the members the schedule kind uses are reported, so a described block copied into a
/// build or an <c>addElement</c> rebuilds the same stored properties for a timer whose window is in the future.
/// </summary>
/// <remarks>
/// When the stored cron does not have the shape the designer stores for the stored kind, <see cref="Schedule"/> is
/// <c>cron</c>, <see cref="Cron"/> carries the stored string and <see cref="DesignerKind"/> names the kind the element
/// claims. A designer element never configured is <c>schedule: cron</c> with <see cref="DesignerKind"/> <c>empty</c> and
/// no <see cref="Cron"/>; a once timer that also stores a stray cron is still <c>once</c>. Dates are wall clock in
/// <see cref="TimeZone"/>, <c>yyyy-MM-ddTHH:mm:ss</c>.
/// </remarks>
public sealed class DescribedTimer {

	/// <summary><c>once</c>, <c>minute</c>, <c>hour</c>, <c>day</c>, <c>week</c>, <c>month</c>, <c>year</c> or <c>cron</c>.</summary>
	[JsonPropertyName("schedule")]
	public string Schedule { get; set; }

	/// <summary>The calendar-aligned cron step of a <c>minute</c>, <c>hour</c>, <c>day</c> or <c>month</c> schedule.</summary>
	[JsonPropertyName("every")]
	public int? Every { get; set; }

	/// <summary>The time of day, <c>HH:mm</c>, of a <c>day</c>, <c>week</c>, <c>month</c> or <c>year</c> schedule.</summary>
	[JsonPropertyName("at")]
	public string At { get; set; }

	/// <summary>The first hour of a <c>minute</c> / <c>hour</c> window, inclusive.</summary>
	[JsonPropertyName("fromHour")]
	public int? FromHour { get; set; }

	/// <summary>The last hour of a <c>minute</c> / <c>hour</c> window, inclusive.</summary>
	[JsonPropertyName("toHour")]
	public int? ToHour { get; set; }

	/// <summary>The weekdays of a <c>week</c> schedule (<c>sun</c> ... <c>sat</c>), in week order.</summary>
	[JsonPropertyName("daysOfWeek")]
	public List<string> DaysOfWeek { get; set; }

	/// <summary>The day of the month as a string - <c>"1"</c>..<c>"31"</c>, or <c>"last"</c> for a month schedule.</summary>
	[JsonPropertyName("dayOfMonth")]
	public string DayOfMonth { get; set; }

	/// <summary>The Nth weekday of a <c>month</c> or <c>year</c> schedule.</summary>
	[JsonPropertyName("weekday")]
	public DescribedTimerWeekday Weekday { get; set; }

	/// <summary>The work day of a <c>month</c> schedule: <c>first</c> or <c>last</c>.</summary>
	[JsonPropertyName("workday")]
	public string Workday { get; set; }

	/// <summary>The month (1..12) of a <c>year</c> schedule.</summary>
	[JsonPropertyName("month")]
	public int? Month { get; set; }

	/// <summary>
	/// The Quartz cron of a <c>cron</c> schedule; the other kinds report <see cref="StoredCron"/> only. Absent for a
	/// never-configured designer element (<see cref="DesignerKind"/> <c>empty</c>), although it reads as <c>cron</c>.
	/// </summary>
	[JsonPropertyName("cron")]
	public string Cron { get; set; }

	/// <summary>The once instant, or the start of the validity window; absent when none is stored.</summary>
	[JsonPropertyName("start")]
	public string Start { get; set; }

	/// <summary>The end of the validity window; absent when none is stored.</summary>
	[JsonPropertyName("end")]
	public string End { get; set; }

	/// <summary>The <c>TimeZone</c> lookup Code the timer runs in; <c>UTC</c> when the element stores none.</summary>
	[JsonPropertyName("timeZone")]
	public string TimeZone { get; set; }

	/// <summary>The designer's "Repeat on misfire"; stored and read back, it changes nothing at run time.</summary>
	[JsonPropertyName("repeatOnMisfire")]
	public bool? RepeatOnMisfire { get; set; }

	/// <summary>Describe-only: the cron exactly as stored; absent for a once timer, which stores none.</summary>
	[JsonPropertyName("storedCron")]
	public string StoredCron { get; set; }

	/// <summary>Describe-only: the kind the element stores when its cron does not have that kind's designer shape.</summary>
	[JsonPropertyName("designerKind")]
	public string DesignerKind { get; set; }

	/// <summary>
	/// Describe-only: whether the platform scheduler holds this version's job, and when it fires. Live state, not
	/// content: it is left out of the content checksum and of a write's change list (<c>ProcessDigest</c>).
	/// </summary>
	[JsonPropertyName("scheduled")]
	public DescribedTimerSchedule Scheduled { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The Nth weekday of a timer's <c>month</c> or <c>year</c> schedule.</summary>
public sealed class DescribedTimerWeekday {

	/// <summary><c>first</c> ... <c>fifth</c> (year only), or <c>last</c> (month only).</summary>
	[JsonPropertyName("position")]
	public string Position { get; set; }

	/// <summary><c>sun</c> ... <c>sat</c>.</summary>
	[JsonPropertyName("day")]
	public string Day { get; set; }

	/// <summary>Members a later CrtProcessBuilder adds, kept verbatim.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// What the platform scheduler holds for a described timer start (the server's <c>DescribeTimerScheduleState</c>).
/// Fire times are UTC, <c>yyyy-MM-ddTHH:mm:ssZ</c>.
/// </summary>
public sealed class DescribedTimerSchedule {

	/// <summary>
	/// <c>scheduled</c>, or why not: <c>processDisabled</c>, <c>notActiveVersion</c>, <c>staleTrigger</c> (a job of
	/// another version, a trigger that differs from the stored timer, or one the scheduler does not run - not in the
	/// <c>Normal</c> state or with no next fire ahead; a re-save fixes it), <c>noJob</c> or <c>schedulerUnavailable</c>.
	/// </summary>
	[JsonPropertyName("state")]
	public string State { get; set; }

	/// <summary>The next fire time of the trigger the scheduler holds; absent when none.</summary>
	[JsonPropertyName("nextFireTimeUtc")]
	public string NextFireTimeUtc { get; set; }

	/// <summary>The previous fire time; absent when the trigger never fired.</summary>
	[JsonPropertyName("previousFireTimeUtc")]
	public string PreviousFireTimeUtc { get; set; }

	/// <summary>For <c>notActiveVersion</c>: the next run of the same timer in the active version.</summary>
	[JsonPropertyName("activeVersionNextFireTimeUtc")]
	public string ActiveVersionNextFireTimeUtc { get; set; }

	/// <summary>
	/// One sentence on what differs or failed (<c>staleTrigger</c>, <c>noJob</c>, <c>schedulerUnavailable</c>), or, for
	/// <c>processDisabled</c> on a version that is not the active one, that it must be activated as well; wording, not a
	/// value to parse.
	/// </summary>
	[JsonPropertyName("detail")]
	public string Detail { get; set; }

	/// <summary>Members a later CrtProcessBuilder adds, kept verbatim.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>A data source filter group read back from an element — a recursive AND/OR tree of conditions.</summary>
public class DescribedFilterGroup {
	/// <summary>How the members combine: <c>and</c> or <c>or</c>.</summary>
	[JsonPropertyName("logicalOperation")]
	public string LogicalOperation { get; set; }

	/// <summary>Leaf comparisons at this group level.</summary>
	[JsonPropertyName("conditions")]
	public List<DescribedFilterCondition> Conditions { get; set; }

	/// <summary>Nested sub-groups, each with its own <see cref="LogicalOperation"/>.</summary>
	[JsonPropertyName("groups")]
	public List<DescribedFilterGroup> Groups { get; set; }
}

/// <summary>The root data source filter of an element: the group tree plus the object its columns belong to.</summary>
public sealed class DescribedFilter : DescribedFilterGroup {
	/// <summary>Root object (entity schema) the filter columns belong to (for example <c>Contact</c>).</summary>
	[JsonPropertyName("object")]
	public string Object { get; set; }
}

/// <summary>A single leaf comparison of a described filter: <c>column comparison &lt;right-hand value&gt;</c>.</summary>
public sealed class DescribedFilterCondition {
	/// <summary>Column path (may traverse lookups, for example <c>Account.Code</c>).</summary>
	[JsonPropertyName("column")]
	public string Column { get; set; }

	/// <summary>Comparison token (for example <c>equal</c>, <c>greater</c>, <c>contains</c>, <c>isNull</c>).</summary>
	[JsonPropertyName("comparison")]
	public string Comparison { get; set; }

	/// <summary>Constant value (string form); null for a reference, a null check or a value list.</summary>
	[JsonPropertyName("value")]
	public string Value { get; set; }

	/// <summary>
	/// The records of ONE condition over several records of a lookup column - equal: the record is any of them,
	/// notEqual: it is none of them - in stored order, their captions joined by "; " in <see cref="DisplayValue"/>
	/// (ENG-105557). The designer's multi-select reads back here too. Null for any other condition; sent back with
	/// setFilter as read, it keeps every record. CrtProcessBuilder fills it only for a describe that asks for it
	/// (<c>readsFilterValues</c>, sent by <see cref="ServerProcessDescriber"/>), because a clio without this property
	/// would drop the list; this type has no overflow bag to catch it.
	/// </summary>
	[JsonPropertyName("values")]
	public List<string> Values { get; set; }

	/// <summary>
	/// Human-readable caption of the value on read-back (never sent on write). For a lookup constant this is the
	/// referenced record's display name (for example <c>Approved</c>) so the value is not shown as a bare GUID; for a
	/// process/element parameter reference it is that parameter's caption (making the opaque <see cref="Expression"/>
	/// token readable). Null for a plain scalar, or when the source process predates the resolved-display serialization.
	/// </summary>
	[JsonPropertyName("displayValue")]
	public string DisplayValue { get; set; }

	/// <summary>
	/// RESERVED (forward-compat) — NOT populated by the current server. The decoder surfaces every parameter
	/// reference (process- or element-level) as the raw meta-path <see cref="Expression"/> token only, so a described
	/// reference always arrives in <see cref="Expression"/>, never here. Kept to mirror the write-side descriptor
	/// (which does accept a by-name process parameter) so a symbolic read-back would bind without a DTO change if a
	/// future server emits one. Do not assume references round-trip structurally today.
	/// </summary>
	[JsonPropertyName("processParameter")]
	public string ProcessParameter { get; set; }

	/// <summary>
	/// RESERVED (forward-compat) — NOT populated by the current server; see <see cref="ProcessParameter"/>. An
	/// element-parameter reference is surfaced as the raw <see cref="Expression"/> token, not this structured shape.
	/// </summary>
	[JsonPropertyName("elementParameter")]
	public DescribedFilterElementRef ElementParameter { get; set; }

	/// <summary>
	/// The BARE meta-path token of a parameter reference, never <c>[#...#]</c>-wrapped; a setFilter accepts it
	/// back only in exactly this spelling. The read-back surfaces EVERY parameter reference here (both process- and
	/// element-parameter references), which is why <see cref="ProcessParameter"/> / <see cref="ElementParameter"/>
	/// stay null on a real describe.
	/// </summary>
	[JsonPropertyName("expression")]
	public string Expression { get; set; }

	/// <summary>A relative-date / system macro compared against the column (for example <c>Today</c>, <c>NextNDays</c>).</summary>
	[JsonPropertyName("macro")]
	public string Macro { get; set; }

	/// <summary>The integer argument for an argument macro (for example <c>NextNDays</c> / <c>PreviousNHours</c>).</summary>
	[JsonPropertyName("macroArgument")]
	public int? MacroArgument { get; set; }

	/// <summary>
	/// A calendar/clock part extracted from a Date/DateTime <see cref="Column"/> before comparing (for example
	/// <c>Year</c>, <c>Month</c>, <c>Day</c>, <c>Weekday</c>): the condition reads <c>Year(CreatedOn) = 2026</c>. A
	/// left-hand modifier of the column, not a right-hand source — the integer parts pair with an integer
	/// <see cref="Value"/>, while <c>HourMinute</c> extracts the time-of-day and reads back a <c>HH:mm:ss</c> value.
	/// </summary>
	[JsonPropertyName("datePart")]
	public string DatePart { get; set; }
}

/// <summary>An element-parameter reference used as a filter's right-hand value.</summary>
public sealed class DescribedFilterElementRef {
	/// <summary>Name (local handle) of the element that owns the parameter — the element's <c>Name</c>, not a GUID.</summary>
	[JsonPropertyName("elementName")]
	public string ElementName { get; set; }

	/// <summary>Name of the parameter on that element.</summary>
	[JsonPropertyName("parameter")]
	public string Parameter { get; set; }
}

/// <summary>A sequence flow between two nodes.</summary>
public sealed class DescribedFlow {
	/// <summary>Source node NAME — not its UId, despite what an earlier revision of this comment said.</summary>
	[JsonPropertyName("source")]
	public string Source { get; set; }

	/// <summary>Target node NAME — not its UId, despite what an earlier revision of this comment said.</summary>
	[JsonPropertyName("target")]
	public string Target { get; set; }

	/// <summary>Flow kind: <c>sequence</c>, <c>conditional</c>, or <c>default</c>.</summary>
	[JsonPropertyName("kind")]
	public string Kind { get; set; }

	/// <summary>
	/// The boolean expression deciding whether a branch is taken, exactly as stored.
	/// <para>Reported whenever the flow carries condition TEXT - including on a flow whose <c>kind</c> is NOT
	/// conditional, which an earlier version of this comment denied. Such text is dropped at generation time and
	/// never evaluated, and <c>kind</c> is what says so; it is still reported because the parameter-delete and
	/// element-retarget guards both SCAN it and refuse on it, so hiding it would leave a caller refused over
	/// something no read API shows. <c>null</c> when there is no text, and on a conditional flow whose branch is
	/// chosen by an activity result the text is STILL reported, because the delete guard scans it - read
	/// <c>branchesOnActivityResult</c> to learn that the flow ignores its expression entirely.</para>
	/// </summary>
	/// <remarks>
	/// This field is NOT optional polish, though the original reason for saying so is gone:
	/// <see cref="DescribedFlow"/> had no <c>[JsonExtensionData]</c> overflow bag when this property was
	/// added, so a server field with no property here was dropped silently on clio's re-serialize and the
	/// caller never learned the condition existed. It has one now (added with the
	/// <see cref="BranchesOnActivityResult"/> nullability fix), so an undeclared field survives - but a
	/// TYPED property is still what this needs, because callers and the delete guard read it by name and a
	/// <c>JsonElement</c> in a dictionary is not that. The bagless failure mode still applies to the
	/// described FILTER types, and is recorded in
	/// <c>docs/knowledge/ProcessModel/described-filter-types-have-no-json-overflow-bag.md</c>.
	/// </remarks>
	[JsonPropertyName("condition")]
	public string Condition { get; set; }

	/// <summary>
	/// WHICH results select this branch, by caption, or <c>null</c> when the flow decides on a formula.
	/// <para>Reported from <c>CrtProcessBuilder</c> 1.6.2.23. These are the same captions the write surface
	/// takes - <c>flows[].results</c> on the build path, <c>setFlowResults</c> on the modify path - so a branch
	/// reads back and writes back unchanged. Before this member <see cref="BranchesOnActivityResult"/> said only
	/// THAT a selection exists, which left a selection unverifiable: a caller could write one and had no way to
	/// confirm, diff or preserve it.</para>
	/// <para>A result whose lookup row no longer resolves, or an answer or a button whose described caption is not the
	/// one the platform loaded (its id is the <c>Id</c> of the row in the list of the element), arrives as its raw UId rather than being dropped, so a
	/// stale selection never reads as a SHORTER one. <c>null</c> rather than an empty array on a formula branch,
	/// so the two dialects are distinguishable from the read alone. ABSENT on a package older than 1.6.2.23,
	/// which is the same bytes as a formula branch - so an all-absent read is not evidence of anything.</para>
	/// </summary>
	[JsonPropertyName("results")]
	public string[] Results { get; set; }

	/// <summary>
	/// The element whose results <see cref="Results"/> names, or <c>null</c> when the flow carries no selection.
	/// <para>Usually the flow's own source, and reported anyway because it is NOT always: the designer keys the
	/// selection on the deciding ACTIVITY, which for a connector leaving a gateway is an element UPSTREAM of it.
	/// A caller that assumed the source and wrote the selection back would silently re-key it onto the gateway,
	/// changing which activity's result decides the branch.</para>
	/// </summary>
	[JsonPropertyName("resultsActivity")]
	public string ResultsActivity { get; set; }

	/// <summary>
	/// <c>true</c> when this flow's branch is decided by the RESULT of the preceding activity - which buttons it
	/// was completed with - and NOT by <see cref="Condition"/>.
	/// <para>The two are indistinguishable without it, and the difference is total: the platform reads the result
	/// map FIRST and only falls back to the expression when it is empty, so on such a flow the condition text is
	/// stored, reported, and never evaluated. <c>setFlowCondition</c> refuses to write one; before this field a
	/// caller verifying their change read the OLD text and took it as proof the change landed.</para>
	/// <para>NULLABLE on purpose, and it is the same reassuring-direction argument the field itself exists
	/// for. <c>describe</c> is allowed on an environment whose package predates this field - its
	/// <c>[RequiresPackage]</c> is presence-only, with no version literal - and such a server simply never
	/// sends it. A non-nullable <c>bool</c> would leave <c>default(bool)</c>, which
	/// <c>WhenWritingNull</c> cannot omit, so the payload would assert <c>false</c> for every flow on a
	/// server that said nothing: a caller reading it would conclude the condition IS evaluated. Absent
	/// stays absent instead, and a caller that finds no key knows to check the package version.</para>
	/// </summary>
	[JsonPropertyName("branchesOnActivityResult")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? BranchesOnActivityResult { get; set; }

	/// <summary>
	/// The flow's LABEL on the diagram - the text the designer draws on the connector - or <c>null</c> when
	/// it carries none.
	/// <para>It does not live in the process metadata. The flow's caption is a platform
	/// <c>LocalizableString</c>, so it is stored in the schema's RESOURCES as
	/// <c>BaseElements.&lt;FlowName&gt;.Caption</c> - which is why diffing two processes' <c>metadata.json</c>
	/// says nothing about their labels.</para>
	/// <para>Typed rather than left to <see cref="AdditionalData"/> for the reason <see cref="Condition"/>
	/// gives: the post-write guard reads it BY NAME to tell a caller their label did not land, and a
	/// <c>JsonElement</c> in a dictionary is not that.</para>
	/// <para>ABSENCE DOES NOT SAY WHY, and an earlier revision of this remark claimed it did. Measured on a
	/// 1.6.0.8 stand: the server omits <c>label</c> for a flow that carries none, exactly as a server
	/// predating the field omits it for every flow - so "this flow has no label" and "this environment does
	/// not report labels" are the same bytes. Clio mirrors that omission rather than inventing an explicit
	/// <c>null</c>, which would only move the ambiguity, not resolve it.</para>
	/// <para>The consequence is worth stating because the shipped guidance tells an agent to read this field
	/// before overwriting a human's label: on an environment whose package predates the member, an
	/// all-absent result is NOT evidence that a designer-authored process is unlabelled. Nothing in the
	/// READ distinguishes the two, and the installed version does not either - clio normally refuses a
	/// package older than the one it ships, so a high number is no evidence the member is present. Treat
	/// an all-absent read as uninformative. The write side needs no such check: <see cref="FlowLabelExpectation"/> reads the flows back and
	/// reports a label that did not land, whatever the reason.</para>
	/// </summary>
	[JsonPropertyName("label")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Label { get; set; }

	/// <summary>
	/// Where the connector runs: the point it leaves the source by, the corners between, the point it arrives at
	/// the target by, and the edge of each shape it attaches to. <c>null</c> on a flow the server stored no
	/// geometry for, and on a <c>CrtProcessBuilder</c> that predates the member.
	/// </summary>
	/// <remarks>
	/// Typed rather than left to the overflow bag because it is what an assertion about a diagram is written in
	/// terms of: every criterion about connectors - orthogonal, anchored on a border, distinct exits per branch,
	/// no segment through an unrelated shape - is a statement about this chain, and without it they can only be
	/// checked by a person opening the designer. Read-only, for the same reason as
	/// <see cref="DescribedElement.Size"/>.
	/// </remarks>
	[JsonPropertyName("geometry")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DescribedFlowGeometry Geometry { get; set; }

	/// <summary>
	/// Every other field the server returns on a flow, so a description round-trips losslessly - the same bag
	/// the graph root, nodes and parameters already carry. Added with the nullability fix above: without it a
	/// newer <c>CrtProcessBuilder</c> reporting a new flow field needs a matching clio property AND a clio
	/// release before the caller can see it, and until then it is dropped with no trace. <c>condition</c> and
	/// <c>branchesOnActivityResult</c> keep their typed properties because guards and callers read them by name.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>Where one connector runs on the diagram, as the designer draws it.</summary>
public sealed class DescribedFlowGeometry {
	/// <summary>Where the connector leaves the source shape, as <c>"X;Y"</c> on that shape's border.</summary>
	[JsonPropertyName("start")]
	public string Start { get; set; }

	/// <summary>
	/// The corners between the two ends, each <c>"X;Y"</c>. Empty for a straight connector and for one the server
	/// could not route, where the designer's own router decides the path.
	/// </summary>
	[JsonPropertyName("points")]
	public string[] Points { get; set; }

	/// <summary>Where the connector arrives at the target shape, as <c>"X;Y"</c> on that shape's border.</summary>
	[JsonPropertyName("end")]
	public string End { get; set; }

	/// <summary>Which edge of the source it leaves by: <c>right</c>, <c>left</c>, <c>top</c> or <c>bottom</c>.</summary>
	[JsonPropertyName("exitSide")]
	public string ExitSide { get; set; }

	/// <summary>Which edge of the target it arrives at.</summary>
	[JsonPropertyName("entrySide")]
	public string EntrySide { get; set; }

	/// <summary>Anything else the server reports about a connector's geometry, so a newer one is not dropped.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>A parameter read back from the schema, with its value source decoded.</summary>
public sealed class DescribedParameter {
	/// <summary>Parameter name (code).</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Parameter caption (title); null when unset.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>Parameter description (free-text annotation); null when unset.</summary>
	[JsonPropertyName("description")]
	public string Description { get; set; }

	/// <summary>Parameter UId.</summary>
	[JsonPropertyName("uid")]
	public string UId { get; set; }

	/// <summary>
	/// Data value type name (for example <c>ShortText</c>, <c>Integer</c>, <c>Lookup</c>, or <c>FileLocator</c> for a
	/// single file). A PROCESS parameter that is a collection with no tag and exactly one FileLocator item reads back
	/// as <c>FileCollection</c> (from <c>CrtProcessBuilder</c> 1.6.6.99; an older one reports
	/// <c>CompositeObjectList</c>); an element parameter always keeps <c>CompositeObjectList</c>. Null when unset.
	/// </summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary>
	/// Direction: <c>In</c>, <c>Out</c>, <c>Variable</c>, or <c>Internal</c>, as stored. Not by itself an output
	/// marker — read <see cref="IsOutput"/>. Omitted when the server (an older <c>CrtProcessBuilder</c>) does not
	/// report it.
	/// </summary>
	[JsonPropertyName("direction")]
	public string Direction { get; set; }

	/// <summary>
	/// The stored result flag, as the server reports it. Not by itself an output marker: a Read data element carries
	/// it on <c>ResultEntity</c> in first-record mode only, so its other modes' outputs read back <c>false</c> here —
	/// read <see cref="IsOutput"/>. Omitted when the server (an older <c>CrtProcessBuilder</c>) does not report it.
	/// </summary>
	[JsonPropertyName("isResult")]
	public bool? IsResult { get; set; }

	/// <summary>
	/// True when the server reports the parameter as one of its element's OUTPUTS, usable as a mapping source
	/// (<c>sourceElementParameter</c>). Derived server-side: the generic flag-or-direction rule for most elements,
	/// the element's mode for Read data. Declared here because this type carries no extension-data bag — without the
	/// property the field is dropped on the way to the caller, which is how it went missing (ENG-99967). Omitted when
	/// the server (an older <c>CrtProcessBuilder</c>) does not report it.
	/// </summary>
	[JsonPropertyName("isOutput")]
	public bool? IsOutput { get; set; }

	/// <summary>
	/// True when the parameter's declaration marks it required. Omitted when the server (an older
	/// <c>CrtProcessBuilder</c>) does not report it.
	/// <para>It matters most on a SUB-PROCESS element, where nothing validates it: values cross by parameter NAME
	/// and requiredness is never checked on either side, so a required input left unmapped is refused nowhere and
	/// the called process simply runs without it.</para>
	/// </summary>
	[JsonPropertyName("isRequired")]
	public bool? IsRequired { get; set; }

	/// <summary>For a lookup parameter: the referenced object (entity schema) name (for example <c>City</c>); null otherwise.</summary>
	[JsonPropertyName("referenceSchema")]
	public string ReferenceSchema { get; set; }

	/// <summary>
	/// Value source: <c>None</c>, <c>ConstValue</c>, <c>Mapping</c>, <c>Script</c>, <c>SystemValue</c>, etc. The server
	/// sends null, and the output has no such member, for a parameter of a generic user task that this process does not set.
	/// </summary>
	[JsonPropertyName("source")]
	public string Source { get; set; }

	/// <summary>
	/// The source value/expression (for a formula source this is the <c>[#...#]</c> expression). Null, and absent from the
	/// output, when there is no value.
	/// </summary>
	[JsonPropertyName("value")]
	public string Value { get; set; }

	/// <summary>
	/// Set in place of <see cref="Value"/> when describe-business-process leaves the stored value out, saying where
	/// its content is reported instead - today only the raw platform filter of <c>DataSourceFilters</c>, and only
	/// when <see cref="DescribedElement.FilterDecodedCompletely"/> is <c>true</c> (ENG-99970).
	/// <para>Null otherwise, and always null on the model the describer returns: the value is left out only when
	/// the graph is written for the caller, so clio's own read-backs still see it.</para>
	/// </summary>
	[JsonPropertyName("valueOmitted")]
	public string ValueOmitted { get; set; }

	/// <summary>
	/// The culture <see cref="Value"/> comes from, for example <c>ru-RU</c>, when the constant is a localizable text
	/// with no value in the connection's culture, or a list with such a text in one of its rows - the usual case is the
	/// buttons and fields of an Auto-generated page designed in one language. Read-only. Omitted when the value is the
	/// connection's own. A <c>CrtProcessBuilder</c> before 1.6.6.321 misses some such texts, and can report the text of
	/// another culture without naming it. A block of the element that repeats a text, such as the recommendation of
	/// <c>openEditPage</c>, never has one of another culture since that version.
	/// </summary>
	[JsonPropertyName("valueCulture")]
	public string ValueCulture { get; set; }

	/// <summary>
	/// What the designer SHOWS for <see cref="Value"/> — for a Lookup constant the referenced record's name (for
	/// example <c>Call</c> beside the bare id in <see cref="Value"/>), for a mapping the source parameter's caption.
	/// Read-only: <see cref="Value"/> alone is what round-trips back into <c>addMapping</c> / <c>setParameter</c>,
	/// and the display name is re-derived on every write. Null when the parameter carries no display value — for a
	/// Lookup that means the environment could not name the record, NOT that the value is wrong (the designer then
	/// resolves the name itself). Omitted when the server (an older <c>CrtProcessBuilder</c>) does not report it.
	/// </summary>
	[JsonPropertyName("valueDisplay")]
	public string ValueDisplay { get; set; }

	/// <summary>
	/// For a <see cref="Value"/> that IS another element's output (a single <c>[Element].[Parameter]</c> meta path,
	/// an item of a collection output included), or that reads ONE column of a record another element returned (the
	/// three-segment <c>[Element].[Parameter].[EntityColumn]</c> meta path): the element's name. Reported with
	/// <see cref="SourceElementParameter"/> (and <see cref="SourceColumn"/> for the column form) only when the server
	/// can name them AND those names re-apply to the identical stored value (for the element-output form, also without
	/// changing any other level of the binding), so they feed straight back into <c>addMapping</c>. Null for every other value. The column form needs a
	/// <c>CrtProcessBuilder</c> from 1.6.6.40, the element-output form one from 1.6.6.99; an older one omits them.
	/// </summary>
	[JsonPropertyName("sourceElement")]
	public string SourceElement { get; set; }

	/// <summary>
	/// The output parameter on <see cref="SourceElement"/>, for example <c>ResultEntity</c>; on a collection item it
	/// is the dotted item path, for example <c>ObjectFiles.File</c>.
	/// </summary>
	[JsonPropertyName("sourceElementParameter")]
	public string SourceElementParameter { get; set; }

	/// <summary>The column of that record, by its code, for example <c>Owner</c>; null unless the value reads one column.</summary>
	[JsonPropertyName("sourceColumn")]
	public string SourceColumn { get; set; }

	/// <summary>
	/// Provenance stamp, when the parameter carries one: a collection parameter mirrored from an element output is
	/// tagged <c>&lt;elementName&gt;.&lt;parameterName&gt;</c> — the designer's own "create parameter from element"
	/// stamp — so a caller can re-issue the mirror later (<c>setParameter</c> with the same pair, the designer's
	/// <i>Regenerate</i>). Null when untagged; omitted when the server (an older <c>CrtProcessBuilder</c>)
	/// does not report it.
	/// </summary>
	[JsonPropertyName("tag")]
	public string Tag { get; set; }

	/// <summary>
	/// For a PROCESS parameter that takes the record Id of whichever of several signal starts fired: the starts, as
	/// <c>"&lt;StartName&gt;.RecordId"</c> in the order they appear in the process. <see cref="Source"/> and
	/// <see cref="Value"/> are then null, so the list feeds straight back into <c>addParameter</c> /
	/// <c>setParameter</c>. Declared here because this type carries no extension-data bag - without the property the
	/// field is dropped on the way to the caller. Omitted when the server (a <c>CrtProcessBuilder</c> older than
	/// 1.6.6.153) does not report it; such a server describes the merge as its raw formula.
	/// </summary>
	[JsonPropertyName("mergeFrom")]
	public List<string> MergeFrom { get; set; }

	/// <summary>
	/// The per-item shape of a collection parameter (<c>CompositeObjectList</c>): one entry per member the
	/// collection carries, each a parameter in its own right. This is the DESIGN-TIME contract a consumer binds
	/// against — a collection without it is an opaque list. Null for a scalar and for a bare, shapeless
	/// collection; omitted when the server does not report it.
	/// <para>A <c>tag</c> is NOT part of the shape, and this doc comment used to say it was. It is carried only
	/// where the items are COLUMNS mirrored from an entity — a collection this API built through
	/// <c>addParameter</c>'s <c>typeFromElement</c>, or a Read data element's <c>ResultCompositeObjectList</c>,
	/// where the tag is the column UId the platform keys its own re-synchronization on. Where the items are
	/// PARAMETERS of another process — the two collections of a MULTI-INSTANCE Sub-process element — there is no
	/// column to name and no tag at all: measured, 0 of the 407 item properties in the shipped corpus carry one.
	/// Reading a tag as a required field is how a consumer written against the first case silently rejects every
	/// instance of the second.</para>
	/// <para>Feed a collection back by how it was made, read from the parameter's OWN <see cref="Tag"/>. A tagged one
	/// was MIRRORED: re-create it through <c>addParameter</c>'s <c>typeFromElement</c> naming its source. An untagged
	/// one was DECLARED and has no source to mirror: send it back as described, <c>type</c> + <c>itemProperties</c>,
	/// which the write side reads as the declared shape while ignoring the describe-only members (from
	/// <c>CrtProcessBuilder</c> 1.6.6.119, below this clio's create floor; an older one drops <c>itemProperties</c>). A bound one's
	/// <c>value</c> is its binding: drop it and replay the binding through a mapping. A process parameter described as
	/// <c>FileCollection</c> is declared by that type with its <c>itemProperties</c>, which keep the described item; sent
	/// by the type alone, the rebuild names its one item <c>File</c>.</para>
	/// </summary>
	[JsonPropertyName("itemProperties")]
	public List<DescribedParameter> ItemProperties { get; set; }
}

#endregion

/// <summary>A Formula element read back: the expression, and where its result goes.</summary>
public sealed class DescribedFormula {

	/// <summary>The expression, verbatim as stored (the platform meta-path form).</summary>
	[JsonPropertyName("body")]
	public string Body { get; set; }

	/// <summary>Where the result is written. <c>null</c> when the element has no target yet.</summary>
	[JsonPropertyName("target")]
	public DescribedFormulaTarget Target { get; set; }

	/// <summary>Anything a newer server reports that this build does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>A Script task read back: its C# body and which script variant it is.</summary>
public sealed class DescribedScriptTask {

	/// <summary>The C# body, verbatim as stored.</summary>
	[JsonPropertyName("body")]
	public string Body { get; set; }

	/// <summary>
	/// The designer's "For interpreted process" option. <c>true</c> - every script task clio builds - means the
	/// body reaches parameters through <c>Get&lt;T&gt;("Name")</c> / <c>Set("Name", value)</c>; <c>false</c> is the
	/// older compiled variant, where parameters are plain properties and Get/Set do not compile.
	/// </summary>
	[JsonPropertyName("forInterpretedProcess")]
	public bool ForInterpretedProcess { get; set; }

	/// <summary>Anything a newer server reports that this build does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>One process-level using directive, in the shape a build's <c>usings[]</c> entry takes.</summary>
public sealed class DescribedUsing {

	/// <summary>The imported namespace, or the type when <see cref="Alias"/> is set.</summary>
	[JsonPropertyName("namespace")]
	public string Namespace { get; set; }

	/// <summary>The alias of a <c>using Alias = Namespace;</c> directive; <c>null</c> for a plain one.</summary>
	[JsonPropertyName("alias")]
	public string Alias { get; set; }

	/// <summary>
	/// Why the platform's code generator emits nothing for this entry, or <c>null</c> when it emits it (and on a
	/// server before CrtProcessBuilder 1.6.6.51). An entry that carries it does nothing at compile time; leave it
	/// out when feeding describe back into a build, which refuses some of them.
	/// </summary>
	[JsonPropertyName("ignored")]
	public string Ignored { get; set; }

	/// <summary>Anything a newer server reports that this build does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The parameter a Formula element writes to, in the shape a build takes it.</summary>
public sealed class DescribedFormulaTarget {

	/// <summary>The process parameter receiving the result.</summary>
	[JsonPropertyName("resultProcessParameter")]
	public string ResultProcessParameter { get; set; }

	/// <summary>The element whose parameter receives the result.</summary>
	[JsonPropertyName("elementName")]
	public string ElementName { get; set; }

	/// <summary>The parameter of <see cref="ElementName"/> receiving the result.</summary>
	[JsonPropertyName("elementParameter")]
	public string ElementParameter { get; set; }

	/// <summary>
	/// For a three-part target, the column of that parameter's record, as the stored UId — the process cannot
	/// name it, because the column belongs to an entity.
	/// </summary>
	[JsonPropertyName("entityColumnUId")]
	public string EntityColumnUId { get; set; }

	/// <summary>
	/// The stored map path, reported when the server could not decode it into names. It does NOT assert that the
	/// element writes nowhere.
	/// </summary>
	[JsonPropertyName("unresolved")]
	public string Unresolved { get; set; }

	/// <summary>Anything a newer server reports that this build does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A Process file element read back in the <c>fileProcessing</c> block vocabulary. Mirrors the server's
/// <c>DescribeFileProcessingInfo</c> field for field.
/// </summary>
public sealed class DescribedFileProcessing {

	/// <summary>
	/// Identity check: the variant - <c>attachments</c> (Object attachments), <c>report</c> (Generated report) or
	/// <c>files</c> (Process parameter).
	/// </summary>
	[JsonPropertyName("source")]
	public string Source { get; set; }

	/// <summary>
	/// The EFFECTIVE action, <c>useInProcess</c> or <c>saveToAttachments</c>: an unset stored action runs as a save,
	/// and <see cref="ActionStored"/> then reads <c>false</c>. <c>null</c> - with <see cref="SaveTo"/> <c>null</c>
	/// and <see cref="ActionStored"/> <c>false</c> - when the action is bound to a mapping or a formula, or when the
	/// stored constant is neither 0 nor 1 and the element fails at run time; an entry of <see cref="Issues"/> says
	/// which.
	/// </summary>
	[JsonPropertyName("action")]
	public string Action { get; set; }

	/// <summary>
	/// Describe-only: <c>true</c> only when a valid action constant is stored; <c>false</c> when <see cref="Action"/>
	/// is the run-time default of an unset action, and when the action is bound or invalid (<see cref="Action"/> is
	/// then <c>null</c>). Nullable defensively, so a server that omits it does not read as "not stored".
	/// </summary>
	[JsonPropertyName("actionStored")]
	public bool? ActionStored { get; set; }

	/// <summary>Which object's attachments the element reads, for which record, how many and in what order.</summary>
	[JsonPropertyName("attachments")]
	public DescribedFileProcessingAttachments Attachments { get; set; }

	/// <summary>
	/// Which printable a Generated report element generates, for which record, and how its files are named;
	/// <c>null</c> for the other variants.
	/// </summary>
	[JsonPropertyName("report")]
	public DescribedFileProcessingReport Report { get; set; }

	/// <summary>
	/// The files a Process parameter element copies, as the block names their source; <c>null</c> for the other
	/// variants, and when the binding does not decode to one source (an entry of <see cref="Issues"/> says why).
	/// </summary>
	[JsonPropertyName("files")]
	public DescribedFileProcessingValueSource Files { get; set; }

	/// <summary>
	/// Describe-only: which levels of a Process parameter element's <c>Files</c> input are bound - <c>both</c>,
	/// <c>itemOnly</c> (one file, or a formula), <c>outerOnly</c> (fails at run time) or <c>none</c> (the
	/// process cannot start). <c>null</c> for the other variants.
	/// </summary>
	[JsonPropertyName("bindingLevels")]
	public string BindingLevels { get; set; }

	/// <summary>
	/// Where the files are saved; <c>null</c> for an element that uses its files in the process, or whose action is
	/// bound or invalid (<see cref="Action"/> is then <c>null</c> too).
	/// </summary>
	[JsonPropertyName("saveTo")]
	public DescribedFileProcessingSaveTo SaveTo { get; set; }

	/// <summary>
	/// Describe-only: the output collections and their item, as a mapping names them. Every variant has
	/// <c>CreatedObjectFileIds</c> / <c>Id</c>; the file collection is <c>ObjectFiles</c> / <c>File</c> for Object
	/// attachments, <c>ReportFiles</c> / <c>File</c> for Generated report, and <c>ObjectFiles</c> /
	/// <c>ObjectFile</c> for Process parameter (the copies it saved) - the same collection name as Object
	/// attachments, a different item name.
	/// </summary>
	[JsonPropertyName("outputs")]
	public List<DescribedFileProcessingOutput> Outputs { get; set; }

	/// <summary>
	/// Describe-only: hazards nothing else reports - an inconsistent storage pair, a target with no link column, a
	/// sort or filter column the attachment object lacks, hidden sort entries, an unset, bound or invalid action, a
	/// record scope that does not read back; for a Generated report, a missing or FastReport printable and an MS Word
	/// printable with <c>separateReports</c> <c>false</c>; for a Process parameter, <c>bindingLevels</c>
	/// <c>outerOnly</c> or <c>none</c>, a <c>Files</c> binding that would not resubmit as stored, and a level bound to
	/// a source nested inside another collection. <c>null</c> when there are none.
	/// </summary>
	[JsonPropertyName("issues")]
	public List<string> Issues { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The <c>attachments</c> group of a described Process file element. Mirrors <c>DescribeFileProcessingAttachmentsInfo</c>.</summary>
public sealed class DescribedFileProcessingAttachments {

	/// <summary>
	/// The record object read (for example <c>Account</c>), or the attachment object when no object pairs with it;
	/// <c>null</c> when none is stored or it does not resolve.
	/// </summary>
	[JsonPropertyName("object")]
	public string Object { get; set; }

	/// <summary>
	/// Identity check: <c>dedicated</c>, <c>sysFile</c>, or the inconsistent <c>unpaired</c> / <c>invalid</c>, which
	/// a write repairs; <c>null</c> when nothing is stored.
	/// </summary>
	[JsonPropertyName("storage")]
	public string Storage { get; set; }

	/// <summary>Identity check: the attachment object the element reads (for example <c>AccountFile</c>).</summary>
	[JsonPropertyName("fileObject")]
	public string FileObject { get; set; }

	/// <summary>Identity check: the record-scope column; <c>null</c> when there is none.</summary>
	[JsonPropertyName("linkColumn")]
	public string LinkColumn { get; set; }

	/// <summary>
	/// The record whose attachments are read, lifted out of the stored filter; <c>null</c> when the filter carries no
	/// scope the block can name, which then stays in the element's <c>filter</c>.
	/// </summary>
	[JsonPropertyName("recordId")]
	public DescribedFileProcessingValueSource RecordId { get; set; }

	/// <summary>How many files are read: the stored value, or the inherited template default (50).</summary>
	[JsonPropertyName("numberOfRecords")]
	public int? NumberOfRecords { get; set; }

	/// <summary>
	/// The EFFECTIVE primary sort entry; further stored entries are named in <see cref="DescribedFileProcessing.Issues"/>,
	/// and sending <c>sort</c> replaces them.
	/// </summary>
	[JsonPropertyName("sort")]
	public DescribedFileProcessingSort Sort { get; set; }

	/// <summary>Anything the server reports inside this group that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The <c>report</c> group of a described Generated report element. Mirrors <c>DescribeFileProcessingReportInfo</c>.</summary>
public sealed class DescribedFileProcessingReport {

	/// <summary>The printable's id (<c>ReportId</c>), as list-printables reports it (<c>templateId</c>).</summary>
	[JsonPropertyName("printable")]
	public string Printable { get; set; }

	/// <summary>Describe-only: the printable's caption, in the reader's culture.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>Identity check: the printable's type (<c>MS Word</c>).</summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary>Identity check: the object the report is generated for.</summary>
	[JsonPropertyName("object")]
	public string Object { get; set; }

	/// <summary>
	/// Describe-only: whether the printable asks for PDF, which only works with a converter package installed;
	/// <c>null</c> when the printable does not resolve.
	/// </summary>
	[JsonPropertyName("convertToPdf")]
	public bool? ConvertToPdf { get; set; }

	/// <summary>
	/// The record the report is generated for (<c>Id = value</c> on the report object), lifted out of the stored
	/// filter; <c>null</c> when the filter carries no scope the block can name, which then stays in the element's
	/// <c>filter</c>.
	/// </summary>
	[JsonPropertyName("recordId")]
	public DescribedFileProcessingValueSource RecordId { get; set; }

	/// <summary>The stored <c>IsSeparateReports</c>; <c>null</c> when it is not a constant.</summary>
	[JsonPropertyName("separateReports")]
	public bool? SeparateReports { get; set; }

	/// <summary>The file-name suffix (<c>ReportName</c>); a constant reads back as <c>value</c>. <c>null</c> when none is stored.</summary>
	[JsonPropertyName("fileNameSuffix")]
	public DescribedFileProcessingValueSource FileNameSuffix { get; set; }

	/// <summary>The report object's column whose value suffixes each file name; <c>null</c> when none.</summary>
	[JsonPropertyName("fileNameSuffixColumn")]
	public string FileNameSuffixColumn { get; set; }

	/// <summary>Anything the server reports inside this group that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The primary sort entry of the files a Process file element reads, in the Read data sort shape.</summary>
public sealed class DescribedFileProcessingSort {

	/// <summary>The direct column of the file object the files are ordered by.</summary>
	[JsonPropertyName("column")]
	public string Column { get; set; }

	/// <summary>The sort direction, spelled as the write side accepts it.</summary>
	[JsonPropertyName("direction")]
	public string Direction { get; set; }

	/// <summary>Anything the server reports inside the sort entry that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>The <c>saveTo</c> member of a described Process file element. Mirrors <c>DescribeFileProcessingSaveToInfo</c>.</summary>
public sealed class DescribedFileProcessingSaveTo {

	/// <summary>
	/// The record object receiving the files (for example <c>Contact</c>), or the attachment object when no object
	/// pairs with it; <c>null</c> when it does not resolve.
	/// </summary>
	[JsonPropertyName("object")]
	public string Object { get; set; }

	/// <summary>The record receiving the files; <c>null</c> when unset.</summary>
	[JsonPropertyName("recordId")]
	public DescribedFileProcessingValueSource RecordId { get; set; }

	/// <summary>
	/// A write member: resubmitted, it keeps the column. <c>null</c> when none is stored, which leaves the saved files
	/// linked to no record.
	/// </summary>
	[JsonPropertyName("linkColumn")]
	public string LinkColumn { get; set; }

	/// <summary>Identity check; see <see cref="DescribedFileProcessingAttachments.Storage"/>.</summary>
	[JsonPropertyName("storage")]
	public string Storage { get; set; }

	/// <summary>Identity check: the attachment object the copies are saved to.</summary>
	[JsonPropertyName("fileObject")]
	public string FileObject { get; set; }

	/// <summary>Anything the server reports inside this member that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// One described value of a Process file element, exactly one source set: a single stored token decodes to a
/// parameter or element source, anything else reads back as <see cref="Expression"/>. Mirrors
/// <c>DescribeFileProcessingValueSource</c>.
/// </summary>
public sealed class DescribedFileProcessingValueSource {

	/// <summary>
	/// A constant: a record id for a record scope or a target record, the text of <c>report.fileNameSuffix</c>.
	/// Never set for <c>files</c>, which refuses a constant.
	/// </summary>
	[JsonPropertyName("value")]
	public string Value { get; set; }

	/// <summary>The process parameter the value comes from.</summary>
	[JsonPropertyName("processParameter")]
	public string ProcessParameter { get; set; }

	/// <summary>The element whose output the value comes from.</summary>
	[JsonPropertyName("sourceElement")]
	public string SourceElement { get; set; }

	/// <summary>The output parameter on <see cref="SourceElement"/>, dotted for an item of a collection.</summary>
	[JsonPropertyName("sourceElementParameter")]
	public string SourceElementParameter { get; set; }

	/// <summary>One column of the record <see cref="SourceElementParameter"/> carries.</summary>
	[JsonPropertyName("sourceColumn")]
	public string SourceColumn { get; set; }

	/// <summary>The stored value as it is, when it is not one of the sources above.</summary>
	[JsonPropertyName("expression")]
	public string Expression { get; set; }

	/// <summary>
	/// Describe-only: what the designer shows (a record's name, a parameter's caption); <c>null</c> when nothing is
	/// stored or it would repeat the value.
	/// </summary>
	[JsonPropertyName("display")]
	public string Display { get; set; }

	/// <summary>Anything the server reports inside this value that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>One output collection of a described Process file element and its item. Mirrors <c>DescribeFileProcessingOutput</c>.</summary>
public sealed class DescribedFileProcessingOutput {

	/// <summary>The output collection, as <c>sourceElementParameter</c> names it (for example <c>ObjectFiles</c>).</summary>
	[JsonPropertyName("parameter")]
	public string Parameter { get; set; }

	/// <summary>The item, dotted after the collection in a mapping (<c>ObjectFiles.File</c>).</summary>
	[JsonPropertyName("item")]
	public string Item { get; set; }

	/// <summary>Anything the server reports about an output that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A Call web service element read back in the <c>webService</c> block vocabulary, with the element's stored parameter
/// tree. Mirrors the server's <c>DescribeWebServiceInfo</c> field for field. Read from the element, never re-derived
/// from the service, and never carrying a service parameter default.
/// </summary>
public sealed class DescribedWebService {

	/// <summary>
	/// The called service's code, canonically spelled - the string the write side's <c>service</c> takes. <c>null</c>
	/// when the stored UId resolves to no service (<see cref="ServiceResolved"/> is then <c>false</c>).
	/// </summary>
	[JsonPropertyName("service")]
	public string Service { get; set; }

	/// <summary>Describe-only: the service's manager-item UId as stored on the element, also when it no longer resolves.</summary>
	[JsonPropertyName("serviceUId")]
	public string ServiceUId { get; set; }

	/// <summary>The stored method name, as the write side's <c>method</c> takes it.</summary>
	[JsonPropertyName("method")]
	public string Method { get; set; }

	/// <summary>
	/// The stored timeout in seconds - the stored milliseconds divided by 1000, a fraction when they are not whole
	/// seconds. <c>null</c> when no timeout is stored, so the method's own timeout applies.
	/// </summary>
	[JsonPropertyName("timeoutSeconds")]
	public decimal? TimeoutSeconds { get; set; }

	/// <summary>The stored ignore-errors flag; <c>null</c> when it is off.</summary>
	[JsonPropertyName("ignoreErrors")]
	public bool? IgnoreErrors { get; set; }

	/// <summary>
	/// Describe-only: whether the stored service UId resolves to a registered service - also when that service cannot be
	/// read, which an issue then says.
	/// </summary>
	[JsonPropertyName("serviceResolved")]
	public bool? ServiceResolved { get; set; }

	/// <summary>
	/// Describe-only: whether the stored method name is a method of that service, matched as run time matches it;
	/// <c>false</c> also when the service does not resolve or cannot be read, so with a could-not-be-read issue it
	/// means unchecked, not failing.
	/// </summary>
	[JsonPropertyName("methodResolved")]
	public bool? MethodResolved { get; set; }

	/// <summary>
	/// Describe-only: every parameter of the element as stored, unbound inputs included, in stored order - the request
	/// and response parameters, then <c>Success</c>, <c>Response</c>, <c>StatusCode</c> and <c>RequestBody</c>. The
	/// names are what a mapping addresses. A bound input's value is reported by the element's generic
	/// <c>parameters</c>, not here.
	/// </summary>
	[JsonPropertyName("parameters")]
	public List<DescribedWebServiceParameter> Parameters { get; set; }

	/// <summary>Describe-only: hazards of the stored shape at run time; an empty list when there are none.</summary>
	[JsonPropertyName("issues")]
	public List<string> Issues { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// One stored parameter of a described Call web service element, nested items included. Mirrors
/// <c>DescribeWebServiceParameter</c>; carries no value and no default.
/// </summary>
public sealed class DescribedWebServiceParameter {

	/// <summary>The parameter name a mapping addresses (for example <c>title_In</c>, or <c>Success</c>).</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>The service parameter the element parameter stands for; <c>null</c> for the four result parameters.</summary>
	[JsonPropertyName("tag")]
	public string Tag { get; set; }

	/// <summary><c>in</c>, <c>out</c> or <c>variable</c>.</summary>
	[JsonPropertyName("direction")]
	public string Direction { get; set; }

	/// <summary>The stored data value type name (for example <c>MaxSizeText</c>, <c>CompositeObjectList</c>).</summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary><c>true</c> for a required input; absent otherwise.</summary>
	[JsonPropertyName("required")]
	public bool? Required { get; set; }

	/// <summary>For an input: whether it, or one of its nested items, has a source; absent for an output.</summary>
	[JsonPropertyName("bound")]
	public bool? Bound { get; set; }

	/// <summary><c>true</c> for <c>Success</c>, <c>Response</c>, <c>StatusCode</c> and <c>RequestBody</c>; absent otherwise.</summary>
	[JsonPropertyName("result")]
	public bool? Result { get; set; }

	/// <summary>The nested items of a collection parameter, in stored order; <c>null</c> for a scalar.</summary>
	[JsonPropertyName("items")]
	public List<DescribedWebServiceParameter> Items { get; set; }

	/// <summary>Anything the server reports about a parameter that this model does not declare.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A Send chat message element read back in the <c>chatMessage</c> block vocabulary. Mirrors the server's
/// <c>DescribeSendChatMessageInfo</c>. Every write member reads back in a form the write side accepts, so a described
/// block replays unchanged - a provider (WhatsApp) template id included, which re-applies as a no-op on setElement
/// although a NEW one cannot be written; <see cref="TemplateName"/>, <see cref="Outputs"/> and <see cref="Issues"/> are
/// describe-only.
/// </summary>
public sealed class DescribedChatMessage {

	/// <summary>
	/// The chat channel the message is sent from (the element's <c>Channel</c>), in the shared value-source shape: a
	/// constant channel reads back as its record id in <c>value</c> with its name in the describe-only <c>display</c>, a
	/// system setting as its <c>[#SysSettings.…#]</c> expression.
	/// </summary>
	[JsonPropertyName("from")]
	public DescribedFileProcessingValueSource From { get; set; }

	/// <summary>The ONE contact the message is sent to (the element's <c>Contact</c>), in the same shape as <see cref="From"/>.</summary>
	[JsonPropertyName("to")]
	public DescribedFileProcessingValueSource To { get; set; }

	/// <summary><c>template</c> or <c>custom</c>; an unset message type runs as <c>template</c>.</summary>
	[JsonPropertyName("messageSource")]
	public string MessageSource { get; set; }

	/// <summary>
	/// The chat template as stored: the <c>[#Lookup.…#]</c> macro of a message template of type "Chat template". A
	/// provider (WhatsApp) template picked in the designer is reported as its raw id; re-sent unchanged it is a no-op, but
	/// this tool cannot write a new one. Not reported when the message type is bound to a source other than a constant,
	/// because the mode is then decided at run time.
	/// </summary>
	[JsonPropertyName("template")]
	public string Template { get; set; }

	/// <summary>Describe-only: the template's name.</summary>
	[JsonPropertyName("templateName")]
	public string TemplateName { get; set; }

	/// <summary>The custom message text in the profile culture; not reported in template mode.</summary>
	[JsonPropertyName("message")]
	public string Message { get; set; }

	/// <summary>
	/// The stored ignore-errors flag: <c>false</c> - the designer's untouched box included - means a failed send stops
	/// the process. <c>null</c> when the flag is bound to a process parameter or a formula, so its value is decided at
	/// run time; the element's generic <c>parameters</c> show the binding.
	/// </summary>
	[JsonPropertyName("ignoreErrors")]
	public bool? IgnoreErrors { get; set; }

	/// <summary>
	/// The column values set on the created chat (<c>OmniChat</c>), in the <c>changeData</c> values-entry shape; kept
	/// as raw JSON because clio declares no typed model of that entry.
	/// </summary>
	[JsonPropertyName("columnValues")]
	public List<JsonElement> ColumnValues { get; set; }

	/// <summary>Describe-only: the element's outputs, <c>SendStatus</c> (<c>Sent</c> or <c>Error</c>) and <c>SendStatusDetails</c>, listed even when unmapped.</summary>
	[JsonPropertyName("outputs")]
	public List<string> Outputs { get; set; }

	/// <summary>Describe-only: what is left unconfigured (no channel, no contact, no template, an empty message).</summary>
	[JsonPropertyName("issues")]
	public List<string> Issues { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A Call Creatio.ai element read back in the <c>creatioAi</c> block vocabulary. Mirrors the server's
/// <c>DescribeCallCreatioAiInfo</c>. <see cref="Agent"/>, <see cref="AgentUId"/> and <see cref="Files"/> are the write
/// members and replay unchanged; everything else describes the Sub-agent and the element's parameters against it.
/// </summary>
public sealed class DescribedCreatioAi {

	/// <summary>The Sub-agent's code; the raw stored UId when it no longer resolves.</summary>
	[JsonPropertyName("agent")]
	public string Agent { get; set; }

	/// <summary>The stored Sub-agent UId.</summary>
	[JsonPropertyName("agentUId")]
	public string AgentUId { get; set; }

	/// <summary>Describe-only: the Sub-agent's caption.</summary>
	[JsonPropertyName("agentCaption")]
	public string AgentCaption { get; set; }

	/// <summary>Describe-only: the Sub-agent's type (<c>Skill</c>, <c>Agent</c>, <c>WorkflowAgent</c>, <c>System</c>).</summary>
	[JsonPropertyName("agentType")]
	public string AgentType { get; set; }

	/// <summary>Describe-only: where the Sub-agent is used, <c>Workflows</c> or <c>Chat</c>.</summary>
	[JsonPropertyName("agentMode")]
	public string AgentMode { get; set; }

	/// <summary>Describe-only: <c>Active</c>, <c>InDevelopment</c> or <c>Deactivated</c>.</summary>
	[JsonPropertyName("agentStatus")]
	public string AgentStatus { get; set; }

	/// <summary>Describe-only: whether the stored UId resolves to a Sub-agent.</summary>
	[JsonPropertyName("found")]
	public bool Found { get; set; }

	/// <summary>
	/// Describe-only: whether the reading user could pick the Sub-agent in the designer; <c>null</c> when it is not found
	/// or cannot be read.
	/// </summary>
	[JsonPropertyName("selectable")]
	public bool? Selectable { get; set; }

	/// <summary>
	/// Describe-only: the inputs generated from the Sub-agent, each <c>{name, type, bound}</c>; kept as raw JSON because
	/// a value is bound to them through <c>mappings</c>, never through this block.
	/// </summary>
	[JsonPropertyName("inputs")]
	public List<JsonElement> Inputs { get; set; }

	/// <summary>Describe-only: the outputs a later element may read - the fixed ones, then the Sub-agent's.</summary>
	[JsonPropertyName("outputs")]
	public List<string> Outputs { get; set; }

	/// <summary>Describe-only: the status codes a <c>flows[].results</c> branch from the element takes, in the designer's order.</summary>
	[JsonPropertyName("results")]
	public List<string> Results { get; set; }

	/// <summary>
	/// Describe-only: whether the element's parameters match the Sub-agent's; <c>null</c> when the Sub-agent is not
	/// found or cannot be read (unknown, never "out of sync"); serialized as an absent member then.
	/// </summary>
	[JsonPropertyName("inSync")]
	public bool? InSync { get; set; }

	/// <summary>
	/// Describe-only: what a re-sync would change - <c>missing</c>, <c>extra</c>, <c>retyped</c> and <c>restamped</c>
	/// parameter names; kept as raw JSON. <c>restamped</c> names parameters whose name the Sub-agent declares but which
	/// another process stamped: the run time sends none of those inputs until a re-sync re-stamps them (a
	/// <c>setElement</c> re-syncs unless its reader guard skips it), so <see cref="InSync"/> is <c>false</c> while it
	/// is non-empty. A tagged parameter (for this or another Sub-agent) whose name the Sub-agent does not declare is
	/// in <c>extra</c>; one whose name it declares is otherwise not drift, whatever its tag, since a re-sync adopts it.
	/// Absent when <see cref="InSync"/> is <c>null</c>.
	/// </summary>
	[JsonPropertyName("drift")]
	public JsonElement? Drift { get; set; }

	/// <summary>
	/// Describe-only: the element's parameters created in the process that carry no Sub-agent tag and whose name the
	/// Sub-agent does not declare (every untagged one when the Sub-agent is not found or cannot be read; never a files
	/// slot). An input among them is still sent at run time. A tagged parameter the Sub-agent does not declare is in
	/// <see cref="Drift"/> <c>extra</c> instead.
	/// </summary>
	[JsonPropertyName("foreign")]
	public List<string> Foreign { get; set; }

	/// <summary>
	/// The files slots with their bindings, in the write shape of a <c>files</c> entry plus the describe-only slot,
	/// binding levels and issues of a Send email attachment row.
	/// </summary>
	[JsonPropertyName("files")]
	public List<DescribedEmailAttachment> Files { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A catch timer's wait read back in the <c>timerWait</c> block vocabulary (ENG-92722). Mirrors the server's
/// <c>DescribeTimerWaitInfo</c>: at most one source is set. A constant is reported in seconds (<see cref="Value"/> with
/// <see cref="Unit"/> <c>seconds</c>); a bound source means seconds. A timer with no wait of its own - a stored
/// offset of zero or less, no source, or a blank value; shipped processes store zero and a script assigns the
/// offset - reads back with EVERY member absent (CrtProcessBuilder 1.6.6.278; an older server reported a zero
/// <see cref="Value"/>). That empty block is still a block, not <c>null</c>: it serializes as <c>{}</c> and replays
/// unchanged, since create and <c>addElement</c> accept it (a zero offset, with a notice) and <c>setElement</c> takes
/// it as no change on such a timer.
/// </summary>
public sealed class DescribedTimerWait {

	/// <summary>A constant wait, in <see cref="Unit"/>.</summary>
	[JsonPropertyName("value")]
	public int? Value { get; set; }

	/// <summary><c>seconds</c> beside <see cref="Value"/>; absent with any other source.</summary>
	[JsonPropertyName("unit")]
	public string Unit { get; set; }

	/// <summary>The Integer process parameter the seconds come from.</summary>
	[JsonPropertyName("processParameter")]
	public string ProcessParameter { get; set; }

	/// <summary>The element whose output the seconds come from.</summary>
	[JsonPropertyName("sourceElement")]
	public string SourceElement { get; set; }

	/// <summary>The output parameter on <see cref="SourceElement"/>.</summary>
	[JsonPropertyName("sourceElementParameter")]
	public string SourceElementParameter { get; set; }

	/// <summary>The stored formula, when it is none of the sources above.</summary>
	[JsonPropertyName("expression")]
	public string Expression { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A catch signal read back in the <c>signalWait</c> block vocabulary (ENG-92722). Mirrors the server's
/// <c>DescribeSignalWaitInfo</c>: <see cref="Name"/> in custom mode, or the record members in record mode.
/// <see cref="EntitySchemaUId"/> and the record source's <c>display</c> are describe-only.
/// </summary>
public sealed class DescribedSignalWait {

	/// <summary>Custom mode: the signal name.</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Record mode: the watched object's name.</summary>
	[JsonPropertyName("entity")]
	public string Entity { get; set; }

	/// <summary>Record mode, describe-only: the watched object's schema UId.</summary>
	[JsonPropertyName("entitySchemaUId")]
	public string EntitySchemaUId { get; set; }

	/// <summary>Record mode: <c>modified</c> or <c>deleted</c>.</summary>
	[JsonPropertyName("on")]
	public string On { get; set; }

	/// <summary>Record mode, with <c>on: modified</c>: the tracked columns, when the wait is restricted to some.</summary>
	[JsonPropertyName("changedColumns")]
	public List<string> ChangedColumns { get; set; }

	/// <summary>Record mode: where the Id of the record waited on comes from.</summary>
	[JsonPropertyName("recordId")]
	public DescribedFileProcessingValueSource RecordId { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// A throw signal, catch message or throw message read back in its block vocabulary (ENG-92722): the name. Mirrors the
/// server's <c>DescribeIntermediateEventNameInfo</c>.
/// </summary>
public sealed class DescribedIntermediateEventName {

	/// <summary>The signal or message name as stored.</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>
	/// Anything the server reports inside this block that this model does not declare, so a field a later
	/// CrtProcessBuilder adds reaches the caller instead of being dropped on re-serialization.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>
/// The inside of an event sub-process, read-only (ENG-92722). Mirrors the server's <c>DescribeEventSubProcessInfo</c>.
/// </summary>
public sealed class DescribedEventSubProcess {

	/// <summary>The elements drawn inside the frame: its start event and what follows it.</summary>
	[JsonPropertyName("elements")]
	public List<DescribedNestedElement> Elements { get; set; }

	/// <summary>The flows between nested elements; their endpoints are nested element names.</summary>
	[JsonPropertyName("flows")]
	public List<DescribedNestedFlow> Flows { get; set; }

	/// <summary>Members a later CrtProcessBuilder adds, kept verbatim.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>One element inside an event sub-process, as describe reports it.</summary>
public sealed class DescribedNestedElement {

	/// <summary>The nested element's name, which the nested flows reference.</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Runtime class name (for example <c>ProcessSchemaStartMessageEvent</c>).</summary>
	[JsonPropertyName("type")]
	public string Type { get; set; }

	/// <summary>The build token of the element kind when one exists; absent otherwise.</summary>
	[JsonPropertyName("buildType")]
	public string BuildType { get; set; }

	/// <summary>Localized caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>For a message start, throw or catch: the message name. Absent for other elements.</summary>
	[JsonPropertyName("message")]
	public string Message { get; set; }

	/// <summary>For a custom signal start, throw or catch: the signal name. Absent for other elements.</summary>
	[JsonPropertyName("signal")]
	public string Signal { get; set; }

	/// <summary>Members a later CrtProcessBuilder adds, kept verbatim.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}

/// <summary>One flow inside an event sub-process.</summary>
public sealed class DescribedNestedFlow {

	/// <summary>The flow's name.</summary>
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>The nested element the flow leaves.</summary>
	[JsonPropertyName("source")]
	public string Source { get; set; }

	/// <summary>The nested element the flow enters.</summary>
	[JsonPropertyName("target")]
	public string Target { get; set; }

	/// <summary>
	/// Flow kind: <c>sequence</c>, <c>conditional</c>, or <c>default</c>, read as on a top-level
	/// <see cref="DescribedFlow.Kind"/>. <c>null</c> on a server that predates it (CrtProcessBuilder 1.6.6.276).
	/// </summary>
	[JsonPropertyName("kind")]
	public string Kind { get; set; }

	/// <summary>
	/// The stored condition text, read as on a top-level <see cref="DescribedFlow.Condition"/>; absent when the flow
	/// carries none. Reported because the server's parameter-delete and element-retarget guards scan an inner
	/// condition too, so a refusal over it must be visible in the read.
	/// </summary>
	[JsonPropertyName("condition")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Condition { get; set; }

	/// <summary>
	/// <c>true</c> when the branch is decided by the preceding activity's result and <see cref="Condition"/> is never
	/// evaluated, read as on a top-level <see cref="DescribedFlow.BranchesOnActivityResult"/>. Nullable for the same
	/// reason: a server that predates it (CrtProcessBuilder 1.6.6.277) sends nothing, and absent must stay absent
	/// rather than read as <c>false</c>.
	/// </summary>
	[JsonPropertyName("branchesOnActivityResult")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? BranchesOnActivityResult { get; set; }

	/// <summary>The flow's label on the diagram; absent when it carries none.</summary>
	[JsonPropertyName("label")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Label { get; set; }

	/// <summary>Members a later CrtProcessBuilder adds, kept verbatim.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> AdditionalData { get; set; }
}
