using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Pre-write field validation for <see cref="ODataUpdateTool"/>. Creatio's OData v4 endpoint
/// accepts a PATCH body that names properties the entity type does not have and answers with
/// an empty 204-like body, writing nothing (GitHub #1212) - so a caller that trusts
/// <c>success:true</c> believes a write happened that never did. To keep the success flag
/// meaningful, the supplied data field NAMES are verified before the PATCH goes out, against the
/// entity's OData type as published by the service's own metadata endpoint
/// (<c>GET odata/$metadata</c> - the service-root resource, the same
/// document the service links from every <c>@odata.context</c> response): one fetch yields
/// both the full set of known property names and the set of lookup reference-ID properties.
/// When the metadata endpoint is unavailable (unsupported, empty, or non-XML body) the
/// validation degrades to probing each field through a single-record GET with
/// <c>$select=Id,<field></c>, reusing the strictness the service applies to
/// <c>odata-read</c> <c>$select</c>.
/// </summary>
internal static class ODataFieldValidation {

	/// <summary>Pre-write request timeout, matching the write requests themselves.</summary>
	internal const int RequestTimeoutMs = 30_000;

	/// <summary>
	/// Attempts for the pre-write requests: the metadata/probe GET is read-only and idempotent, so a
	/// bounded retry absorbs the one flaky-stand outcome a second identical request can improve - an
	/// EMPTY body - without ever re-sending a write. A 5xx is NOT in that class: the transport does not
	/// call <c>EnsureSuccessStatusCode</c>, so an error status arrives here as its error PAGE or
	/// envelope and is classified as a definitive answer, not retried.
	/// </summary>
	/// <remarks>
	/// The retry runs HERE, around the fetch AND its classification, and the transport is called with
	/// ONE attempt - not because a second layer would be redundant, but because the transport has no
	/// retry to delegate to. Decompiling the pinned <c>creatio.client</c> 2.0.2 shows the synchronous
	/// <c>ExecuteGetRequest</c> passing the literal <c>1</c> into its own send loop in place of the
	/// <c>maxAttempts</c> argument, and swallowing <c>HttpRequestException</c> /
	/// <c>TaskCanceledException</c> into <see cref="string.Empty"/>. So the argument never produced a
	/// second request, and a transient transport failure reaches this class as an EMPTY BODY - a
	/// classification outcome, which only a retry above the classification can see.
	/// </remarks>
	internal const int TransientAttempts = 3;

	/// <summary>
	/// Attempts passed to the transport itself: one. See <see cref="TransientAttempts"/> for why the
	/// retry cannot live there.
	/// </summary>
	internal const int TransportAttempts = 1;

	/// <summary>
	/// Attempts left to the $select probe when the metadata leg ALREADY exhausted
	/// <see cref="TransientAttempts"/> on the empty-body outcome: one, then give up.
	/// </summary>
	/// <remarks>
	/// An empty body is how this transport reports "the request did not come back" (see
	/// <see cref="TransientAttempts"/>). Exhausting the metadata retry on that outcome is therefore
	/// evidence the target is not answering at all, and running the probe's own full retry after it
	/// would spend a second 3 x <see cref="RequestTimeoutMs"/> budget on the same dead target: the
	/// pre-write path would take about 184 s before refusing, past the ~180 s ceiling MCP clients
	/// impose, so the caller would see a client-side timeout instead of the tool's own refusal - the
	/// refusal being the whole point of the check. One probe attempt holds the worst case at about
	/// 122 s. When the metadata leg ended with an answer instead (CSDL, a Creatio fault, an HTML error
	/// page, unrelated JSON) the transport is proven alive and the probe keeps the full
	/// <see cref="TransientAttempts"/>.
	/// </remarks>
	internal const int ExhaustedTransportProbeAttempts = 1;

	/// <summary>
	/// Upper bound on the CSDL <c>BaseType</c> chain the inheritance walk follows. The document is
	/// server-authored, so its depth is caller-influenced input: a registered HTTPS target can answer
	/// with a very long ACYCLIC chain, which the cycle guard admits by definition. Creatio's own OData
	/// hierarchy is two or three types deep, so a cap this high cannot be reached by a real service,
	/// and exceeding it is treated as "the type could not be resolved" rather than followed.
	/// </summary>
	private const int MaxInheritanceDepth = 64;

	/// <summary>Delay between <see cref="TransientAttempts"/> pre-write attempts, in seconds.</summary>
	internal const int TransientDelaySec = 1;

	/// <summary>
	/// Cap on the per-field follow-up <c>$select</c> probes of the fallback path. The service
	/// reports only the FIRST unknown <c>$select</c> property, so every remaining field is
	/// re-probed individually; the cap bounds the worst case for a payload that is almost
	/// entirely bad names and the failure text then notes the list may be partial.
	/// </summary>
	private const int MaxFollowUpProbes = 10;

	/// <summary>
	/// Timeout for the per-field follow-up probes only (the initial batch probe keeps
	/// <see cref="RequestTimeoutMs"/>). A probe that has not answered in a few seconds will not answer
	/// usefully, and the follow-ups run sequentially, so a shorter per-probe budget bounds the
	/// worst-case wall time of the capped fan-out well below N x the write timeout.
	/// </summary>
	internal const int FollowUpProbeTimeoutMs = 10_000;

	/// <summary>
	/// Timeout for the OPTIONAL metadata read of <see cref="TryGetPropertyTypes"/>, used with a single
	/// attempt. On that path the CSDL only sharpens the value guard - the write proceeds without it - so
	/// it must not inherit the mandatory pre-write budget (<see cref="RequestTimeoutMs"/> x
	/// <see cref="TransientAttempts"/> = up to 90 s plus delays); a stalled <c>$metadata</c> would
	/// otherwise hold the whole batch before its first POST.
	/// </summary>
	internal const int OptionalMetadataTimeoutMs = 10_000;

	/// <summary>Attempts used for the optional metadata read: one, then degrade.</summary>
	internal const int OptionalMetadataAttempts = 1;

	/// <summary>
	/// A data field to validate. Only the name is carried: validation is name-only, so a value
	/// would be plumbed through and never read.
	/// </summary>
	public sealed record DataField(string Name);

	/// <summary>
	/// Verifies the supplied <paramref name="fields"/> against the entity's OData type before a
	/// write: every field name must exist on the type. Values are NOT validated. Returns
	/// <c>null</c> when every field is confirmed, or a failure response when
	/// a field is missing, a value form is unsupported, a field name is malformed, or the
	/// validation itself could not be completed (in which case the update must not be reported as
	/// attempted). No PATCH is sent on any failure path.
	/// </summary>
	/// <param name="client">The environment-scoped application client.</param>
	/// <param name="urlBuilder">The environment-scoped URL builder.</param>
	/// <param name="entity">The OData entity set name (already validated by the caller).</param>
	/// <param name="id">The addressed record GUID (already validated by the caller).</param>
	/// <param name="fields">The data field names to verify.</param>
	/// <param name="propertyTypes">
	/// Receives the entity's property name to Edm type map when the CSDL was parsed, or
	/// <see langword="null"/> when the metadata endpoint could not be resolved. The caller uses it to
	/// decide which supplied values are bound to a date-time column (see <see cref="ODataDateTimeGuard"/>);
	/// a <see langword="null"/> map means the type is unknown, not that no column is temporal.
	/// </param>
	internal static ODataWriteResponse? ValidateDataFields(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		string id,
		IReadOnlyList<DataField> fields,
		out IReadOnlyDictionary<string, string>? propertyTypes) {
		propertyTypes = null;
		// A malformed field name would also corrupt a fallback $select list, so it is rejected
		// locally before any remote call. A PATCH key must be a SIMPLE identifier, not the member
		// path odata-read accepts for filters: `Account/Id` is a read-oriented navigation path, and
		// the $select probe positively confirms it (a nested projection is a valid read), after which
		// the tool PATCHed {"Account/Id": ...} and reported success:true without changing the
		// intended field.
		string? malformed = fields.Select(field => field.Name)
			.FirstOrDefault(key => !ODataKeyFormatter.IsSimpleIdentifier(key));
		if (malformed is not null) {
			return ODataWriteResponse.Failure(
				$"data field '{malformed}' is not a writable OData property name (allowed: letters, digits and underscores; " +
				"a navigation path such as 'Account/Id' is readable but cannot be written - set the foreign-key column, e.g. 'AccountId'). " +
				"No write was performed.");
		}

		List<string> keys = fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).ToList();

		EntityMetadata metadata = FetchMetadata(client, urlBuilder, entity, RequestTimeoutMs, TransientAttempts);
		if (metadata.Resolved) {
			propertyTypes = metadata.PropertyTypes;
			// The service's own type definition is the oracle: every unknown name is known from
			// this single fetch, so no per-field probing is needed on this path.
			List<string> unknown = keys.Where(key => !metadata.Properties.Contains(key)).ToList();
			if (unknown.Count > 0) {
				return ODataWriteResponse.Failure(BuildUnknownFieldsMessage(entity, id, unknown, partial: false, viaProbe: false));
			}
			return null;
		}

		if (metadata.DepthExceeded) {
			// NOT a degrade: the document DOES describe the entity, in a shape the walk refused to follow.
			// Falling back to the $select probe here would answer a hostile or corrupt metadata document
			// with a weaker oracle and could still end in a PATCH, so the call fails unverified instead -
			// the same envelope an unverifiable probe produces, and no write.
			return ODataWriteResponse.Failure(
				$"The pre-write field check for {entity}({id}) returned a response that could not be verified: "
				+ $"{metadata.UnverifiedDetail} No write was performed.");
		}

		// The metadata endpoint did not yield a usable type definition (unsupported, empty,
		// non-XML, or a recognized error). Degrade to the $select probe for name validation. The probe
		// inherits the retry budget the metadata leg EARNED: an exhausted empty-body retry means the
		// target answered nothing at all, so the probe gets one attempt rather than a second full
		// budget on the same dead target (see ExhaustedTransportProbeAttempts).
		int probeAttempts = metadata.EmptyBody ? ExhaustedTransportProbeAttempts : TransientAttempts;
		return ValidateBySelectProbe(client, urlBuilder, entity, id, keys, probeAttempts);
	}

	/// <summary>
	/// Reads the entity's property name to Edm type map from the service-root CSDL, for callers that
	/// need the declared types without the name validation (<c>odata-create</c>, which does not verify
	/// field names). Returns <see langword="null"/> when the metadata endpoint could not be resolved -
	/// the caller must treat that as "types unknown" and never as a reason to fail the write.
	/// </summary>
	/// <param name="client">The environment-scoped application client.</param>
	/// <param name="urlBuilder">The environment-scoped URL builder.</param>
	/// <param name="entity">The OData entity set name.</param>
	/// <param name="entityAbsent">
	/// <see langword="true"/> when the CSDL was read and declares entity types, but none for <paramref name="entity"/>:
	/// the site answered, and a schema published later can add it, so the answer is not worth remembering.
	/// </param>
	internal static IReadOnlyDictionary<string, string>? TryGetPropertyTypes(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		out bool entityAbsent) {
		entityAbsent = false;
		try {
			EntityMetadata metadata = FetchMetadata(
				client, urlBuilder, entity, OptionalMetadataTimeoutMs, OptionalMetadataAttempts);
			entityAbsent = metadata.EntityAbsent;
			return metadata.Resolved ? metadata.PropertyTypes : null;
		} catch (Exception) {
			// The type map is an optimization for the value guard, never a precondition of the write:
			// a failed metadata fetch degrades to the conservative textual rule instead of failing.
			return null;
		}
	}

	/// <summary>
	/// Outcome of the metadata fetch. <see cref="Resolved"/> means the CSDL was parsed and the
	/// entity's property sets are populated; otherwise exactly one of
	/// <see cref="ServerError"/> (a recognized Creatio error shape for the entity) or
	/// <see cref="UnverifiedDetail"/> (an empty or non-XML, non-JSON body) describes why - both
	/// already redacted at construction so no unredacted transport detail is ever held.
	/// </summary>
	private sealed record EntityMetadata(
		bool Resolved,
		HashSet<string> Properties,
		Dictionary<string, string> PropertyTypes,
		string? ServerError,
		string? UnverifiedDetail,
		bool DepthExceeded = false,
		bool EmptyBody = false,
		EntityShape? Shape = null,
		bool EntityAbsent = false);

	/// <summary>
	/// GETs the SERVICE-ROOT <c>odata/$metadata</c> document and parses the CSDL for the entity's
	/// properties, following <c>BaseType</c> inheritance. The route is the service root, not
	/// <c>odata/{entity}/$metadata</c>: in OData v4 <c>$metadata</c> is a service-root resource and
	/// ASP.NET Web API OData's MetadataRoutingConvention maps only <c>~/$metadata</c>, so the
	/// per-entity form is not a defined resource path - it would 404 into the routing-error body,
	/// leaving this branch permanently unresolved and every call silently on the degraded probe.
	/// The root document covers all types; <see cref="ParseCSDLEntity"/> selects the one addressed.
	/// See <see cref="EntityMetadata"/> for the outcome encoding.
	/// </summary>
	private static EntityMetadata FetchMetadata(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		int timeoutMs,
		int attempts,
		bool buildShape = false) =>
		RetryWhileTransient(
			attempts,
			() => FetchMetadataOnce(client, urlBuilder, entity, timeoutMs, buildShape),
			metadata => metadata.EmptyBody);

	/// <summary>
	/// The caller-facing text of an empty metadata body - the one outcome a retry can improve. The retry
	/// keys off <see cref="EntityMetadata.EmptyBody"/>, not off this string: a predicate that compared
	/// the surfaced wording would stop retrying the moment the text was reworded, silently.
	/// </summary>
	private const string EmptyMetadataDetail = "the OData metadata response was empty.";

	/// <summary>
	/// Runs <paramref name="fetchAndClassify"/> up to <paramref name="attempts"/> times, stopping at
	/// the first outcome <paramref name="isTransient"/> rejects, and returns the last outcome when the
	/// attempts are exhausted. The predicate reads the CLASSIFIED outcome, not the transport, because
	/// the transport reports a failed pre-write GET as an empty body rather than as an exception (see
	/// <see cref="TransientAttempts"/>); a parsed CSDL, a recognized Creatio error envelope, a JSON
	/// body that is not the addressed record and an HTML error page are all definitive answers that a
	/// second identical request cannot improve, so none of them is retried.
	/// </summary>
	private static TOutcome RetryWhileTransient<TOutcome>(
		int attempts, Func<TOutcome> fetchAndClassify, Func<TOutcome, bool> isTransient) {
		TOutcome outcome = fetchAndClassify();
		for (int attempt = 1; attempt < attempts && isTransient(outcome); attempt++) {
			// The pre-write path is synchronous end to end (IApplicationClient.ExecuteGetRequest is a
			// blocking call), so the pause between attempts is a blocking sleep too. It only ever runs on
			// the already-failed branch.
			Thread.Sleep(TimeSpan.FromSeconds(TransientDelaySec));
			outcome = fetchAndClassify();
		}
		return outcome;
	}

	/// <summary>
	/// One metadata fetch and its classification. See <see cref="FetchMetadata"/> for the route and
	/// the outcome encoding.
	/// </summary>
	private static EntityMetadata FetchMetadataOnce(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		int timeoutMs,
		bool buildShape) {
		string url = urlBuilder.Build("odata/$metadata");
		string body = client.ExecuteGetRequest(url, timeoutMs, TransportAttempts, TransientDelaySec);
		if (string.IsNullOrWhiteSpace(body)) {
			return new EntityMetadata(false, [], [], null, EmptyMetadataDetail, EmptyBody: true);
		}
		if (body.TrimStart().StartsWith("<", StringComparison.Ordinal)) {
			// The metadata endpoint answers with CSDL XML. A parse that yields the entity's type
			// definition resolves the validation; any other parse outcome leaves the fields
			// unverified (the fallback probe then decides what it can).
			try {
				CsdlType? type = ParseCSDLEntity(body, entity, out bool depthExceeded, out Dictionary<string, CsdlType> allTypes);
				if (type is not null) {
					return new EntityMetadata(true, type.Properties, type.PropertyTypes, null, null,
						// Only the read-side check reads the shape; the write paths must not pay for walking
						// every navigation target.
						Shape: buildShape ? BuildShape(type, allTypes) : null);
				}
				if (depthExceeded) {
					return new EntityMetadata(false, [], [], null,
						"the OData metadata declares an inheritance chain for the entity deeper than "
						+ $"{MaxInheritanceDepth} types, which no Creatio type hierarchy has, so the declared "
						+ "properties could not be established.",
						DepthExceeded: true);
				}
				// A document with entity types but not this one is a real CSDL without the entity; an HTML page parses
				// to no types at all.
				return new EntityMetadata(false, [], [], null,
					"the OData metadata response did not contain a type definition for the entity.",
					EntityAbsent: allTypes.Count > 0);
			} catch (Exception) {
				return new EntityMetadata(false, [], [], null,
					SensitiveErrorTextRedactor.Redact(CreatioResponseError.DescribeNonJsonResponse(body)));
			}
		}
		try {
			using JsonDocument doc = JsonDocument.Parse(body);
			return CreatioResponseError.TryDetect(doc.RootElement, CreatioResponseContext.ODataPayload, out string serverError)
				? new EntityMetadata(false, [], [], SensitiveErrorTextRedactor.Redact(serverError), null)
				: new EntityMetadata(false, [], [], null,
					SensitiveErrorTextRedactor.Redact(CreatioResponseError.DescribeNonJsonResponse(body)));
		} catch (JsonException) {
			return new EntityMetadata(false, [], [], null,
				SensitiveErrorTextRedactor.Redact(CreatioResponseError.DescribeNonJsonResponse(body)));
		}
	}

	/// <summary>
	/// One OData <c>EntityType</c> as read from CSDL: its structural property names (the writable set the
	/// write-side validation checks), its navigation properties kept apart in <see cref="Navigations"/>
	/// for the read side only, and its base type name for inheritance resolution.
	/// </summary>
	private sealed record CsdlType(
		string Name,
		string? BaseType,
		HashSet<string> Properties,
		Dictionary<string, string> PropertyTypes) {

		/// <summary>
		/// Navigation property name to the short name of its target type. Kept apart from
		/// <see cref="Properties"/> on purpose: a navigation name is readable (select, expand, filter path)
		/// but not writable, and the write-side validation must keep rejecting it.
		/// </summary>
		public Dictionary<string, string> Navigations { get; } = new(StringComparer.Ordinal);
	}

	/// <summary>
	/// Parses the CSDL document and resolves the <paramref name="entity"/> type following
	/// <c>BaseType</c> inheritance (cycle- and depth-guarded). Returns the resolved type, or
	/// <c>null</c> when the document carries no <c>EntityType</c> matching the entity name or when the
	/// inheritance chain exceeds <see cref="MaxInheritanceDepth"/>.
	/// </summary>
	/// <param name="depthExceeded">
	/// Set when the walk was abandoned on the depth cap. It distinguishes "this document does not
	/// describe the entity" from "this document describes it in a shape that cannot be trusted", which
	/// the caller answers differently: the first degrades to the probe, the second fails the call.
	/// </param>
	private static CsdlType? ParseCSDLEntity(string body, string entity, out bool depthExceeded,
		out Dictionary<string, CsdlType> types) {
		depthExceeded = false;
		types = ParseCSDLTypes(body);
		if (!TryResolveEntity(types, entity, out CsdlType? target)) {
			return null;
		}
		if (!CollectInherited(target, types)) {
			depthExceeded = true;
			return null;
		}
		return target;
	}

	/// <summary>
	/// Reads every <c>EntityType</c> element of the CSDL document into a name-keyed map.
	/// Navigation properties are recorded as legal member names - both are selectable.
	/// </summary>
	private static Dictionary<string, CsdlType> ParseCSDLTypes(string body) {
		Dictionary<string, CsdlType> types = new(StringComparer.Ordinal);
		XmlReaderSettings settings = new() { IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Prohibit };
		string? currentTypeName = null;
		using XmlReader reader = XmlReader.Create(new StringReader(body), settings);
		while (reader.Read()) {
			DispatchNode(reader, types, ref currentTypeName);
		}
		return types;
	}

	/// <summary>
	/// Dispatches one reader node into the <paramref name="types"/> map: an <c>EntityType</c>
	/// opens a new entry, its closing tag ends the current scope, and any other element inside the
	/// current type is a member handled by <see cref="RecordMember"/>.
	/// </summary>
	private static void DispatchNode(XmlReader reader, Dictionary<string, CsdlType> types, ref string? currentTypeName) {
		if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "EntityType") {
			currentTypeName = null;
			return;
		}
		if (reader.NodeType != XmlNodeType.Element) {
			return;
		}
		if (reader.LocalName == "EntityType" && reader.GetAttribute("Name") is string name) {
			currentTypeName = name;
			types[name] = new CsdlType(name, reader.GetAttribute("BaseType"), [], new Dictionary<string, string>(StringComparer.Ordinal));
			return;
		}
		if (currentTypeName is null || !types.TryGetValue(currentTypeName, out CsdlType? type)) {
			return;
		}
		RecordMember(reader, type, ref currentTypeName);
	}

	/// <summary>
	/// Records one element that belongs to the <paramref name="type"/> currently being read: only a
	/// structural <c>Property</c> contributes its name to the writable set (<see cref="CsdlType.Properties"/>),
	/// a <c>NavigationProperty</c> goes to the separate read-only <see cref="CsdlType.Navigations"/> map, and a
	/// <c>ComplexType</c>/<c>EntityContainer</c> ends the entity scope (the nested elements then belong
	/// to another construct).
	/// </summary>
	/// <remarks>
	/// A <c>NavigationProperty</c> must NEVER be added to <see cref="CsdlType.Properties"/>. It used to land in
	/// the same set as the structural properties, so a raw <c>Account</c> in the update payload passed
	/// validation and issued one PATCH - but an OData relationship is written through bind semantics, not by
	/// assigning the navigation name, and the tool contract points callers at the structural
	/// <c>AccountId</c> field instead. Leaving the name out of the writable set keeps it unverified, which is
	/// also what the fallback <c>$select</c> probe can honestly say about it: that probe only proves a field
	/// is READABLE and structural. The name IS recorded in <see cref="CsdlType.Navigations"/>, which only the
	/// read-side check of odata-read reads (select, expand and filter paths); the write-side validation never
	/// looks at it, so merging the two sets would reopen the write-side bug described here.
	/// </remarks>
	private static void RecordMember(XmlReader reader, CsdlType type, ref string? currentTypeName) {
		if (reader.LocalName == "Property" && reader.GetAttribute("Name") is string propName) {
			type.Properties.Add(propName);
			// The declared Edm type is what lets the value-level date-time guard fire on temporal
			// columns only, so a text column holding "2024-01-01T04:00:00" stays writable.
			if (reader.GetAttribute("Type") is string propType) {
				type.PropertyTypes[propName] = propType;
			}
			return;
		}
		if (reader.LocalName == "NavigationProperty") {
			// Recorded for the READ side only (odata-read column validation); never as a writable property.
			if (reader.GetAttribute("Name") is string navName && reader.GetAttribute("Type") is string navType) {
				type.Navigations[navName] = ShortTypeName(UnwrapCollection(navType));
			}
			return;
		}
		if (reader.LocalName is "ComplexType" or "EntityContainer") {
			// Leaves the EntityType scope: nested elements belong to another construct.
			currentTypeName = null;
		}
	}

	/// <summary>
	/// Finds the entity type, tolerating case (the entity set name is what the caller supplied;
	/// the CSDL carries the type's canonical casing) and reporting the single match.
	/// </summary>
	private static bool TryResolveEntity(Dictionary<string, CsdlType> types, string entity,
		[NotNullWhen(true)] out CsdlType? target) {
		target = types.Values.FirstOrDefault(type =>
			string.Equals(type.Name, entity.Trim(), StringComparison.OrdinalIgnoreCase));
		return target is not null;
	}

	/// <summary>
	/// Walks the <c>BaseType</c> chain (cycle- and depth-guarded) accumulating every property name in
	/// <paramref name="type"/>'s resolved set. Returns <see langword="false"/> when the chain is longer
	/// than <see cref="MaxInheritanceDepth"/>, in which case <paramref name="type"/> keeps only its OWN
	/// declared properties (nothing is merged before the chain is known to be complete) and must not be
	/// used as the oracle.
	/// </summary>
	/// <remarks>
	/// Iterative, and that is the point: the walk follows SERVER-AUTHORED <c>BaseType</c> links, so the
	/// chain length is caller-influenced input. The cycle guard alone admits an arbitrarily long acyclic
	/// chain, and a recursive walk over one would exhaust the stack - an uncatchable
	/// <c>StackOverflowException</c> that takes the whole shared MCP process down, not just this call.
	/// The chain is collected first and applied in reverse so a base type's properties still reach every
	/// type below it, exactly as the recursive post-order did.
	/// </remarks>
	private static bool CollectInherited(CsdlType type, Dictionary<string, CsdlType> types) {
		List<CsdlType> chain = [type];
		HashSet<string> visited = new(StringComparer.Ordinal) { type.Name };
		CsdlType current = type;
		// The map is keyed by the EntityType's short Name, but per CSDL 4.0 a BaseType attribute is a
		// FULLY-QUALIFIED type name ("Terrasoft.Configuration.OData.BaseEntity"). Looking the raw value up
		// never matched, so the whole walk was a silent no-op and every field inherited from BaseEntity
		// (Id, CreatedOn, ModifiedOn, CreatedById, ModifiedById, ...) was reported as non-existent.
		while (current.BaseType is not null
			&& types.TryGetValue(ShortTypeName(current.BaseType), out CsdlType? baseType)
			&& visited.Add(baseType.Name)) {
			if (chain.Count >= MaxInheritanceDepth) {
				return false;
			}
			chain.Add(baseType);
			current = baseType;
		}
		for (int i = chain.Count - 1; i > 0; i--) {
			CsdlType derived = chain[i - 1];
			CsdlType baseType = chain[i];
			derived.Properties.UnionWith(baseType.Properties);
			foreach (KeyValuePair<string, string> navigation in baseType.Navigations) {
				derived.Navigations.TryAdd(navigation.Key, navigation.Value);
			}
			foreach (KeyValuePair<string, string> inherited in baseType.PropertyTypes) {
				// A redeclared property on the derived type wins; TryAdd keeps the derived declaration.
				derived.PropertyTypes.TryAdd(inherited.Key, inherited.Value);
			}
		}
		return true;
	}

	/// <summary>Turns <c>Collection(ns.Type)</c> into <c>ns.Type</c>.</summary>
	private static string UnwrapCollection(string typeReference) =>
		typeReference.StartsWith("Collection(", StringComparison.Ordinal) && typeReference.EndsWith(')')
			? typeReference["Collection(".Length..^1]
			: typeReference;

	/// <summary>
	/// Builds the read-side shape of the entity: its own members plus the members of every navigation
	/// target whose inheritance chain could be resolved (so a path such as <c>Account/Name</c> can be
	/// checked one level deep without keeping the whole multi-megabyte document in memory).
	/// </summary>
	private static EntityShape BuildShape(CsdlType type, Dictionary<string, CsdlType> types) {
		// Case-insensitive throughout: the read-side check treats a case-only difference as known.
		Dictionary<string, TypeShape> targets = new(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, string> navigation in type.Navigations) {
			if (types.TryGetValue(navigation.Value, out CsdlType? target) && CollectInherited(target, types)) {
				targets[navigation.Key] = new TypeShape(
					new HashSet<string>(target.Properties, StringComparer.OrdinalIgnoreCase),
					new HashSet<string>(target.Navigations.Keys, StringComparer.OrdinalIgnoreCase));
			}
		}
		return new EntityShape(
			new TypeShape(
				new HashSet<string>(type.Properties, StringComparer.OrdinalIgnoreCase),
				new HashSet<string>(type.Navigations.Keys, StringComparer.OrdinalIgnoreCase)),
			targets);
	}

	/// <summary>
	/// Reads the entity's member names (structural and navigation) for odata-read column validation.
	/// Returns <see langword="null"/> when the metadata cannot be established - the caller must then
	/// send the query as before and never block it because the metadata fetch failed.
	/// </summary>
	/// <param name="client">The environment-scoped application client.</param>
	/// <param name="urlBuilder">The environment-scoped URL builder.</param>
	/// <param name="entity">The OData entity set name.</param>
	/// <param name="timeoutMs">Request timeout; a single attempt is made.</param>
	internal static EntityShape? TryGetEntityShape(
		IApplicationClient client, IServiceUrlBuilder urlBuilder, string entity, int timeoutMs) {
		try {
			EntityMetadata metadata = FetchMetadata(client, urlBuilder, entity, timeoutMs, OptionalMetadataAttempts,
				buildShape: true);
			return metadata.Resolved ? metadata.Shape : null;
		} catch (Exception) {
			return null;
		}
	}

	/// <summary>Member names of one OData type: structural properties and navigation properties.</summary>
	internal sealed record TypeShape(HashSet<string> Properties, HashSet<string> Navigations);

	/// <summary>
	/// Read-side shape of an entity: its own members plus one level of navigation targets, keyed by the
	/// navigation name.
	/// </summary>
	internal sealed record EntityShape(TypeShape Root, Dictionary<string, TypeShape> NavigationTargets);

	/// <summary>Strips the CSDL namespace qualifier from a type reference.</summary>
	private static string ShortTypeName(string qualifiedName) {
		int lastDot = qualifiedName.LastIndexOf('.');
		return lastDot >= 0 ? qualifiedName[(lastDot + 1)..] : qualifiedName;
	}

	/// <summary>
	/// Fallback validation through the service's own <c>$select</c> strictness: a single-record
	/// GET with <c>$select=Id,<fields></c>. The service rejects an unknown property with a
	/// named error ("Could not find a property named 'X' on type 'Y'"), so the offending fields
	/// become a named tool failure instead of a silent no-write. Because the service reports only
	/// the FIRST unknown property, each remaining field is re-probed individually (capped at
	/// <see cref="MaxFollowUpProbes"/>). Any probe body that is not the addressed record carrying the
	/// probed keys leaves the fields UNVERIFIED, which fails the call the same way - "cannot confirm"
	/// must never degrade into "proceed and report success".
	/// </summary>
	private static ODataWriteResponse? ValidateBySelectProbe(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		string id,
		IReadOnlyList<string> keys,
		int attempts) {
		ProbeResult batch = Probe(client, urlBuilder, entity, id, keys, attempts);
		if (batch.Succeeded) {
			return null;
		}
		if (batch.ServerError is null) {
			// The probe returned no proof: an empty or non-JSON body (the request did not reach the
			// OData pipeline intact), or JSON that is not the addressed record with the probed keys.
			// Field existence is UNKNOWN - and unknown must not become "proceed to write".
			// The transport detail (already redacted) names the layer that failed so the caller
			// can triage it the same way as a failed write.
			return ODataWriteResponse.Failure(
				$"The pre-write field probe for {entity}({id}) returned a response that could not be verified: {batch.UnverifiedDetail}. " +
				"No write was performed; check connectivity with odata-read and retry.");
		}

		//An extracted name is trusted ONLY when it is exactly one of the keys the caller asked to
		//write. The name comes out of server-authored fault text, so anything else - a different
		//property, a forged fragment - is not a verdict about this request.
		string? firstUnknown = MatchRequestedKey(ExtractUnknownProperty(batch.ServerError), keys);
		if (firstUnknown is null) {
			// The probe failed for a reason other than a missing property the caller named (record not
			// found, unregistered entity, ...). The server's own wording is NOT surfaced: the redactor
			// removes recognized secrets and URIs, but it neither neutralizes prompt-like text nor
			// removes opaque session tokens, and this text lands in an MCP transcript a model reads as
			// trusted content. Fixed local wording, and no write.
			return ODataWriteResponse.Failure(ProbeRejectedMessage(entity, id));
		}

		List<string> unknown = [firstUnknown];
		bool partial = false;
		List<string> remaining = keys.Where(key => key != firstUnknown).ToList();
		for (int i = 0; i < remaining.Count; i++) {
			string key = remaining[i];
			if (i >= MaxFollowUpProbes) {
				partial = true;
				break;
			}
			ProbeResult single = Probe(client, urlBuilder, entity, id, [key], attempts, FollowUpProbeTimeoutMs);
			if (single.Succeeded) {
				continue;
			}
			if (single.ServerError is null) {
				return ODataWriteResponse.Failure(
					$"The pre-write field probe for '{key}' on {entity}({id}) returned a response that could not be verified: {single.UnverifiedDetail}. " +
					"No write was performed; retry.");
			}
			if (MatchRequestedKey(ExtractUnknownProperty(single.ServerError), [key]) is null) {
				return ODataWriteResponse.Failure(ProbeRejectedMessage(entity, id, key));
			}
			unknown.Add(key);
		}

		return ODataWriteResponse.Failure(BuildUnknownFieldsMessage(entity, id, unknown, partial, viaProbe: true));
	}

	/// <summary>
	/// Outcome of a single-record <c>$select</c> probe. Exactly one of the three signals is set:
	/// <see cref="Succeeded"/> (the body is the addressed record and carries every probed key),
	/// <see cref="ServerError"/> (a recognized Creatio error shape, e.g. the unknown-property
	/// fault), or <see cref="UnverifiedDetail"/> (any body that neither proves the keys nor explains
	/// a failure - empty, non-JSON, or JSON that is not the addressed record). The text signals are
	/// redacted at construction.
	/// </summary>
	private sealed record ProbeResult(
		bool Succeeded, string? ServerError, string? UnverifiedDetail, bool EmptyBody = false);

	/// <summary>
	/// GETs the addressed record with <c>$select=Id,<keys></c> (bounded retry over
	/// <paramref name="attempts"/>: the probe is read-only). Only the addressed record carrying every probed key confirms them; a recognized
	/// error shape is captured (redacted) as <see cref="ProbeResult.ServerError"/>; every other body -
	/// empty, non-JSON, or JSON that is not that record - is captured (redacted) as
	/// <see cref="ProbeResult.UnverifiedDetail"/>.
	/// </summary>
	private static ProbeResult Probe(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		string id,
		IReadOnlyList<string> keys,
		int attempts,
		int timeoutMs = RequestTimeoutMs) =>
		RetryWhileTransient(
			attempts,
			() => ProbeOnce(client, urlBuilder, entity, id, keys, timeoutMs),
			probe => probe.EmptyBody);

	/// <summary>
	/// The caller-facing text of an empty probe body - the one outcome a retry can improve. The retry keys
	/// off <see cref="ProbeResult.EmptyBody"/>, not off this string, for the reason
	/// <see cref="EmptyMetadataDetail"/> states.
	/// </summary>
	private const string EmptyProbeDetail = "the probe response was empty.";

	/// <summary>
	/// One <c>$select</c> probe and its classification. See <see cref="Probe"/> for the outcome
	/// encoding.
	/// </summary>
	private static ProbeResult ProbeOnce(
		IApplicationClient client,
		IServiceUrlBuilder urlBuilder,
		string entity,
		string id,
		IReadOnlyList<string> keys,
		int timeoutMs) {
		// NOT percent-encoded: the comma is $select's own list separator, and encoding it turns a
		// three-field select into a request for one selector literally named "Id%2CCreatedOn%2CName",
		// which a conforming server rejects as an unknown property - failing every probe on this path.
		// The names are already constrained by IsValidMemberPath to letters, digits, underscore and '/',
		// none of which need encoding.
		string selectList = "Id," + string.Join(",", keys);
		string path = $"{ODataKeyFormatter.KeyPath(entity, id)}?$select={selectList}";
		string url = urlBuilder.Build(path);
		string body = client.ExecuteGetRequest(url, timeoutMs, TransportAttempts, TransientDelaySec);
		if (string.IsNullOrWhiteSpace(body)) {
			// An empty body is read as UNVERIFIED here - the opposite of the write path, where
			// ODataKeyedWrite.ValidateWriteResponse treats an empty/whitespace body as success. The
			// readings differ because the operations differ: a keyed read of an existing record must
			// answer with the record's JSON (or an error) and never legitimately returns empty, so an
			// empty GET body means the request did not reach the OData pipeline intact (a proxy page,
			// a session redirect, a gateway that stripped the body) - whereas a PATCH can legitimately
			// answer a body-less 204 ack. Treating an empty probe body as "fields confirmed" would
			// recreate the false success this validation exists to remove; both stay fail-closed after
			// the bounded retry in Probe is exhausted.
			return new ProbeResult(false, null, EmptyProbeDetail, EmptyBody: true);
		}
		try {
			using JsonDocument doc = JsonDocument.Parse(body);
			if (IsAddressedRecordWithKeys(doc.RootElement, id, keys, out string unverifiedReason)) {
				// The positive check runs BEFORE error detection, and that order matters: the probe asked
				// for a specific record with $select, so the caller's own column names sit at the root of a
				// successful body, and CreatioResponseError's ASP.NET branch fires on the mere presence of a
				// root member named ExceptionType/ExceptionMessage/StackTrace - all legal column names on a
				// log-shaped entity. Proof that this is the addressed record therefore outranks any error
				// shape it may resemble.
				return new ProbeResult(true, null, null);
			}
			// Not proof. A recognized error envelope explains why; anything else is UNVERIFIED - never
			// success. The absent-error branch used to return Succeeded: true, so a `{}` body (or any
			// unrelated JSON object) confirmed the fields, sent the PATCH and recreated #1212.
			return CreatioResponseError.TryDetect(doc.RootElement, CreatioResponseContext.ODataPayload, out string serverError)
				? new ProbeResult(false, SensitiveErrorTextRedactor.Redact(serverError), null)
				: new ProbeResult(false, null, SensitiveErrorTextRedactor.Redact(unverifiedReason));
		} catch (JsonException) {
			//The body itself is never quoted: DescribeNonJsonResponse embeds a 500-character preview,
			//and a proxy page or session redirect can put arbitrary remote content in it. The locally
			//authored hint says what the shape means without reproducing any of it.
			//An HTML body goes through the SAME classification the read path uses, so the probe reports
			//the HTTP status the page states and, for a 404, the wait-and-retry hint. Without it the
			//caller was told only "the probe response was not JSON" for an entity whose OData controller
			//simply had not been rebuilt yet - the one case that clears itself in a minute.
			return new ProbeResult(false, null,
				CreatioResponseError.TryClassifyMarkupError(body, out int? markupStatusCode)
					? DescribeMarkupProbeResponse(markupStatusCode)
					: "the probe response was not JSON, which Creatio's OData pipeline never returns by itself - "
					+ "this points to a proxy, IIS, routing or session problem rather than the request's shape. "
					+ "The body is not reproduced here");
		}
	}

	/// <summary>
	/// The pre-write probe's own wording for an HTML error page, composed from the two facts
	/// <see cref="CreatioResponseError.TryClassifyMarkupError"/> returns.
	/// </summary>
	/// <remarks>
	/// The probe needs a different sentence from the read path: it must stay a clause the caller's
	/// template can finish with ". No write was performed", and steering to execute-esq - which the
	/// read path does on a 404 - is meaningless for a write. Composing it here is what removed the
	/// former cross-module coupling, where this method trimmed the punctuation off the read path's
	/// finished prose to graft it into its own template.
	/// The entity is not named here: the caller's template already opens with
	/// "The pre-write field probe for {entity}({id})", so repeating it would say it twice.
	/// </remarks>
	/// <param name="statusCode">The status the page's title states, or null when it states none.</param>
	private static string DescribeMarkupProbeResponse(int? statusCode) {
		string status = statusCode is { } knownStatus
			? $"The server answered with an {CreatioResponseError.MarkupStatusPhrase(knownStatus)}"
			: "The page states no HTTP status";
		string hint = statusCode == (int)HttpStatusCode.NotFound
			//The 404 probe and the 404 read are the same condition, so they share the one hint - the
			//asynchronous OData rebuild that follows create-entity-schema/create-lookup.
			? $". {CreatioResponseError.UnregisteredEntityHint}"
			: string.Empty;
		//The trailing stop is dropped because the caller's template finishes the sentence with
		//". No write was performed".
		return $"the probe response was not JSON but an HTML error page. {status}{hint}".TrimEnd(' ', '.');
	}

	/// <summary>
	/// True only when the body is positive proof that the probed keys exist: it is the record the
	/// probe addressed (an <c>Id</c> equal to <paramref name="id"/>) and it carries every requested
	/// key. The absence of a known error shape is NOT proof - the previous check accepted any object
	/// carrying <c>@odata.context</c> OR any <c>Id</c>, and the caller accepted every other JSON
	/// shape outright, so a <c>{}</c> probe body, an unrelated record or a partial projection all
	/// reported the fields as confirmed, sent the PATCH and recreated #1212. Everything that is not
	/// this shape leaves the fields unverified and the caller fails without writing.
	/// </summary>
	/// <param name="unverifiedReason">
	/// When the method returns <see langword="false"/>, states which part of the proof is missing so
	/// the caller's failure message names it; otherwise empty.
	/// </param>
	private static bool IsAddressedRecordWithKeys(
		JsonElement root, string id, IReadOnlyList<string> keys, out string unverifiedReason) {
		unverifiedReason = string.Empty;
		if (root.ValueKind != JsonValueKind.Object) {
			unverifiedReason = "the probe response was not a JSON object, so it is not the addressed record.";
			return false;
		}
		if (!(root.TryGetProperty("Id", out JsonElement probedId) && IsSameKey(probedId, id))) {
			unverifiedReason =
				"the probe response did not identify itself as the addressed record - it carries no Id equal to the requested key.";
			return false;
		}
		List<string> missing = keys.Where(key => !HasSelectedMember(root, key)).ToList();
		if (missing.Count > 0) {
			unverifiedReason =
				"the probe response is the addressed record but does not carry "
				+ string.Join(", ", missing.Select(key => $"'{key}'"))
				+ ", so those field(s) are not confirmed to exist.";
			return false;
		}
		return true;
	}

	/// <summary>
	/// Compares the probed <c>Id</c> with the addressed key. Almost every Creatio entity keys on a
	/// GUID but some key on a numeric or string column, so all three representations are accepted;
	/// GUIDs are compared parsed rather than textually, because the service may echo a casing or
	/// brace form the caller did not use.
	/// </summary>
	private static bool IsSameKey(JsonElement probedId, string id) {
		switch (probedId.ValueKind) {
			case JsonValueKind.String:
				string? probedText = probedId.GetString();
				return Guid.TryParse(probedText, out Guid probedGuid) && Guid.TryParse(id, out Guid addressedGuid)
					? probedGuid == addressedGuid
					: string.Equals(probedText, id, StringComparison.OrdinalIgnoreCase);
			case JsonValueKind.Number:
				return string.Equals(probedId.GetRawText(), id.Trim(), StringComparison.Ordinal);
			default:
				return false;
		}
	}

	/// <summary>
	/// True when the record carries the selected member. A member path (<c>A/B</c>) counts either as a
	/// literal member name - a flattened projection - or by walking the nested objects the path names,
	/// so neither serialization of a navigation select is mistaken for a missing field. An explicit
	/// <c>null</c> counts as present: the property exists, it just has no value.
	/// </summary>
	private static bool HasSelectedMember(JsonElement root, string key) {
		if (root.TryGetProperty(key, out _)) {
			return true;
		}
		JsonElement current = root;
		foreach (string segment in key.Split('/')) {
			if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out JsonElement next)) {
				return false;
			}
			current = next;
		}
		return true;
	}

	/// <summary>
	/// Matches the OData service's unknown-property fault:
	/// "Could not find a property named 'X' on type 'Y'."
	/// </summary>
	private static readonly Regex UnknownPropertyPattern = new(
		@"Could not find a property named '([^']*)'",
		RegexOptions.Compiled,
		TimeSpan.FromSeconds(1));

	/// <summary>
	/// Returns <paramref name="extracted"/> only when it exactly matches one of
	/// <paramref name="requestedKeys"/>. The name is parsed out of server-authored fault text, so it
	/// is a verdict about this request only when it names a field the caller actually asked to write.
	/// </summary>
	private static string? MatchRequestedKey(string? extracted, IReadOnlyList<string> requestedKeys) =>
		extracted is not null && requestedKeys.Contains(extracted, StringComparer.Ordinal)
			? extracted
			: null;

	/// <summary>
	/// The fixed diagnostic for a probe the service rejected for a reason this tool cannot attribute
	/// to one of the caller's own field names. It carries no server prose - see the call sites.
	/// </summary>
	private static string ProbeRejectedMessage(string entity, string id, string? key = null) {
		string subject = key is null ? $"{entity}({id})" : $"'{key}' on {entity}({id})";
		return $"The pre-write field probe for {subject} was rejected by Creatio for a reason that does not "
			+ "identify one of the requested fields, so the update was not performed. The server's own wording "
			+ "is not reproduced here, because a service or proxy response is not trusted text in an MCP "
			+ "transcript; check the environment's own logs, then verify the record Id, the entity name and the "
			+ "credentials. No write was performed.";
	}

	/// <summary>Extracts the property name from the service's unknown-property fault, if any.</summary>
	private static string? ExtractUnknownProperty(string serverError) {
		Match match = UnknownPropertyPattern.Match(serverError);
		return match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value)
			? match.Groups[1].Value
			: null;
	}

	/// <summary>
	/// Builds the failure text for fields the OData type does not expose. It names the addressed
	/// record, states that nothing was written, why the rejection happens, how the conclusion was
	/// reached (<paramref name="viaProbe"/>: the degraded $select probe, a service rejection rather
	/// than a definitive type check) and whether the list is complete (the fallback probe path may
	/// stop early), and where to go when the column DOES exist but is absent from $metadata
	/// (e.g. a Color column): execute-esq can read it, but odata-update cannot write it.
	/// </summary>
	private static string BuildUnknownFieldsMessage(string entity, string id, IReadOnlyList<string> unknown, bool partial, bool viaProbe) {
		string list = string.Join(", ", unknown.Select(key => $"'{key}'"));
		string note = partial
			? " (the list may be partial: the per-field follow-up probes stop after a limit)"
			: string.Empty;
		string verdict = viaProbe
			? $"could not be verified against the service (the $select probe rejected them as unknown properties) on {entity}({id})"
			: $"do not exist on the OData type of {entity}({id}) (verified against its $metadata)";
		return
			$"odata-update rejected: field(s) {list}{note} {verdict}, so nothing was written. " +
			"Every field in data must exist on the entity's OData type - the same strictness the OData service applies to odata-read $select. " +
			"If a column exists on the entity but is not exposed through OData (for example a Color column), it cannot be written via odata-update: " +
			"verify it with execute-esq and use a supported write path. " +
			$"If a field is a column added moments ago, {CreatioResponseError.DescribeODataModelOutOfDate(entity, string.Join(", ", unknown))} " +
			"Otherwise fix the field names and retry.";
	}

}
