using System.Collections.Generic;
using System;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Unit tests for <see cref="SchemaDesignerHelper"/>:
/// (1) <see cref="SchemaDesignerHelper.ApplySchemaMetadata"/> — the shared caption/description write chokepoint
/// used by create-sql-schema and create-source-code-schema, verifying the ENG-91044 script/culture guard;
/// (2) <see cref="SchemaDesignerHelper.EnumerateSchemaLayers"/> / <see cref="SchemaDesignerHelper.ResolveSchemaUId"/>
/// — deterministic base-&gt;top layer ordering by package hierarchy level (ENG-90577 get-classic-page-sources),
/// so a multi-layer classic schema name resolves to the top layer instead of a DB-order-dependent one;
/// (3) <see cref="SchemaDesignerHelper.LoadSchema"/> — the hardened designer-failure read path that carries the
/// service's own <c>errorInfo.message</c> into the returned error (and stays safe against a JSON <c>errorInfo:null</c>).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SchemaDesignerHelperTests {

	private static IEnumerable<TestCaseData> TransportFailures() {
		yield return new TestCaseData(new AggregateException(new System.Threading.Tasks.TaskCanceledException("late")), true)
			.SetArgDisplayNames("wrapped timeout");
		yield return new TestCaseData(
			new AggregateException(new AggregateException(new System.Net.Http.HttpRequestException("reset"))), true)
			.SetArgDisplayNames("connection reset, wrapped twice");
		yield return new TestCaseData(new System.Net.Sockets.SocketException(), true).SetArgDisplayNames("socket error");
		yield return new TestCaseData(new AggregateException(), false).SetArgDisplayNames("empty aggregate");
		yield return new TestCaseData(
			new AggregateException(new System.Net.Http.HttpRequestException("reset"), new ArgumentException("bug")), false)
			.SetArgDisplayNames("aggregate with a programming error");
	}

	[TestCaseSource(nameof(TransportFailures))]
	[Description("Recognizes a transport failure inside the aggregate that the client throws, and nothing that hides another error.")]
	public void IsTransportFailure_ShouldLookInsideTheAggregate(Exception exception, bool expected) {
		// Act
		bool result = SchemaDesignerHelper.IsTransportFailure(exception);

		// Assert
		result.Should().Be(expected, because: "a lost answer after a write must be reported as unknown, and a bug must not");
	}

	[Test]
	[Description("ApplySchemaMetadata rejects a Cyrillic caption under the Latin-script en-US culture.")]
	public void ApplySchemaMetadata_ShouldThrow_WhenCaptionScriptMismatchesLatinCulture() {
		// Arrange
		JObject schema = new();

		// Act
		Action act = () => SchemaDesignerHelper.ApplySchemaMetadata(schema, "UsrSchema", "Заявка", null, "en-US");

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "a Cyrillic caption must not be stored under the Latin-script en-US culture (ENG-91044)")
			.Which.Message.Should().Contain("en-US",
				because: "the error must name the culture whose value is in the wrong script");
	}

	[Test]
	[Description("ApplySchemaMetadata allows a Cyrillic caption under the Cyrillic-script uk-UA culture.")]
	public void ApplySchemaMetadata_ShouldApply_WhenCaptionMatchesCyrillicCulture() {
		// Arrange
		JObject schema = new();

		// Act
		Action act = () => SchemaDesignerHelper.ApplySchemaMetadata(schema, "UsrSchema", "Заявка", null, "uk-UA");

		// Assert
		act.Should().NotThrow(
			"because a Cyrillic caption is correct under the uk-UA culture and must not be rejected");
	}

	[Test]
	[Description("ApplySchemaMetadata applies an English caption under en-US and writes the localized caption array.")]
	public void ApplySchemaMetadata_ShouldApply_WhenEnglishCaptionUnderEnUs() {
		// Arrange
		JObject schema = new();

		// Act
		SchemaDesignerHelper.ApplySchemaMetadata(schema, "UsrSchema", "Orders", "Order workspace", "en-US");

		// Assert
		schema["caption"].Should().NotBeNull(
			"because a valid English caption under en-US must be applied to the schema payload");
		schema["name"]!.ToString().Should().Be("UsrSchema",
			"because the schema name is applied verbatim alongside the localized caption");
	}

	[Test]
	[Description("EnumerateSchemaLayers orders same-named layers base->top by package hierarchy level, even when the DataService returns them out of order.")]
	public void EnumerateSchemaLayers_ShouldOrderLayersBaseToTop_WhenMultiplePackages() {
		// Arrange — rows returned deliberately out of hierarchy order (top, base, mid)
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(LayersResponse(
			("uid-top", "SalesEnterprise", 438),
			("uid-base", "CrtUIv2", 115),
			("uid-mid", "Case", 365)));

		// Act
		(var layers, string error) = SchemaDesignerHelper.EnumerateSchemaLayers(
			client, urlBuilder, "ContactPageV2", SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a well-formed SelectQuery response is not an error");
		layers.Should().HaveCount(3, because: "every same-named layer must be enumerated, one per package");
		layers[0].PackageName.Should().Be("CrtUIv2",
			because: "the lowest hierarchy level (115) is the base layer and must sort first");
		layers[^1].PackageName.Should().Be("SalesEnterprise",
			because: "the highest hierarchy level (438) is the most-derived top layer and must sort last");
		layers[^1].UId.Should().Be("uid-top",
			because: "the top layer's UId must be preserved through the ordering");
	}

	[Test]
	[Description("ResolveSchemaUId returns the top (most-derived) layer's UId for a multi-layer classic schema name, deterministically.")]
	public void ResolveSchemaUId_ShouldReturnTopLayerUId_WhenMultiplePackages() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(LayersResponse(
			("uid-top", "SalesEnterprise", 438),
			("uid-base", "CrtUIv2", 115),
			("uid-mid", "Case", 365)));

		// Act
		(string uId, string error) = SchemaDesignerHelper.ResolveSchemaUId(
			client, urlBuilder, "ContactPageV2", SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a resolvable schema must not report an error");
		uId.Should().Be("uid-top",
			because: "resolution must return the highest-hierarchy-level layer, not a DB-order-dependent one");
	}

	[Test]
	[Description("ResolveSchemaUId reports a not-found error naming the manager when no layer exists.")]
	public void ResolveSchemaUId_ShouldReturnNotFoundError_WhenNoLayers() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(LayersResponse());

		// Act
		(string uId, string error) = SchemaDesignerHelper.ResolveSchemaUId(
			client, urlBuilder, "MissingPage", SchemaDesignerKind.ClientUnit);

		// Assert
		uId.Should().BeNull(because: "an unresolvable schema must not yield a UId");
		error.Should().Contain("not found",
			because: "the caller needs a clear not-found message");
		error.Should().Contain(SchemaDesignerKind.ClientUnit.ManagerName,
			because: "the error must name the manager it searched so the caller can diagnose the wrong kind");
	}

	[Test]
	[Description("ResolveSchemaUId surfaces a DataService failure envelope (HTTP 200 with success:false, e.g. restricted SysSchema access) as the real error for a non-ClientUnit kind, instead of misreporting it as a not-found empty result.")]
	public void ResolveSchemaUId_ShouldSurfaceFailure_WhenNonClientUnitSelectReturnsFailureEnvelope() {
		// Arrange - the single-row (SqlScript/SourceCode) path must key failure off the same detector the
		// layer path uses; a 200-with-failure body must not be read as "not found".
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(
			"""{"success":false,"errorInfo":{"errorCode":"AccessDenied","message":"Access to SysSchema is denied"}}""");

		// Act
		(string uId, string error) = SchemaDesignerHelper.ResolveSchemaUId(
			client, urlBuilder, "UsrScript", SchemaDesignerKind.SqlScript);

		// Assert
		uId.Should().BeNull(because: "a failure envelope must not yield a UId");
		error.Should().Contain("failed",
			because: "the real DataService failure is surfaced rather than a misleading not-found");
		error.Should().Contain("Access to SysSchema is denied",
			because: "the underlying failure reason is carried so the caller can diagnose the permission problem");
		error.Should().NotContain("not found",
			because: "a permission failure must not be reported as the schema being absent (which would license a duplicate create)");
	}

	[Test]
	[Description("EnumerateSchemaLayers returns exactly one layer for a single-package schema.")]
	public void EnumerateSchemaLayers_ShouldReturnSingleLayer_WhenOnlyOnePackage() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(LayersResponse(
			("uid-only", "UsrCustom", 500)));

		// Act
		(var layers, string error) = SchemaDesignerHelper.EnumerateSchemaLayers(
			client, urlBuilder, "UsrPage", SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a single-layer schema is a valid result");
		layers.Should().ContainSingle(because: "a schema owned by one package has exactly one layer")
			.Which.UId.Should().Be("uid-only", because: "the single layer's UId must be returned");
	}

	[Test]
	[Description("EnumerateSchemaLayers breaks hierarchy-level ties by package name so the order is deterministic.")]
	public void EnumerateSchemaLayers_ShouldTiebreakByPackageName_WhenHierarchyLevelsEqual() {
		// Arrange — two sibling packages at the SAME level, returned in reverse-alphabetical order
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(LayersResponse(
			("uid-z", "ZPackage", 200),
			("uid-a", "APackage", 200)));

		// Act
		(var layers, string error) = SchemaDesignerHelper.EnumerateSchemaLayers(
			client, urlBuilder, "TiePage", SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "equal hierarchy levels are valid, not an error");
		layers[0].PackageName.Should().Be("APackage",
			because: "on a hierarchy-level tie the package name must break it deterministically (ascending)");
		layers[^1].PackageName.Should().Be("ZPackage",
			because: "the alphabetically-last sibling is the deterministic top on a tie");
	}

	[Test]
	[Description("EnumerateSchemaLayers queries SysSchema joined to SysPackage.HierarchyLevel, filtered by the schema name and manager.")]
	public void EnumerateSchemaLayers_ShouldQuerySysPackageHierarchyLevel_WhenComposingTheSelectQuery() {
		// Arrange — capture the outgoing SelectQuery body (arg index 1 of ExecutePostRequest)
		string capturedBody = null;
		var client = Substitute.For<IApplicationClient>();
		var urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://host/0/DataService/json/SyncReply/SelectQuery");
		client.ExecutePostRequest(default, default).ReturnsForAnyArgs(ci => {
			capturedBody = ci.ArgAt<string>(1);
			return LayersResponse(("uid-only", "UsrCustom", 500));
		});

		// Act
		SchemaDesignerHelper.EnumerateSchemaLayers(client, urlBuilder, "ContactPageV2", SchemaDesignerKind.ClientUnit);

		// Assert
		capturedBody.Should().NotBeNull(because: "the helper must POST a SelectQuery body");
		capturedBody.Should().Contain("SysPackage.HierarchyLevel",
			because: "layer ordering is driven by the package hierarchy-level join column");
		capturedBody.Should().Contain("ContactPageV2",
			because: "the query must filter by the requested schema name");
		capturedBody.Should().Contain(SchemaDesignerKind.ClientUnit.ManagerName,
			because: "the query must filter by the schema-kind manager so it targets client-unit schemas");
	}

	[Test]
	[Description("ExtractMergedLocalizableStrings parses name, parentSchemaUId provenance, uId, and per-culture values from a full-hierarchy schema.")]
	public void ExtractMergedLocalizableStrings_ShouldReturnStructuredStrings_WhenSchemaHasLocalizableStrings() {
		// Arrange
		JObject schema = new() {
			["localizableStrings"] = new JArray {
				new JObject {
					["name"] = "GeneralInfoTabCaption",
					["parentSchemaUId"] = "parent-1",
					["uId"] = "uid-1",
					["values"] = new JArray {
						new JObject { ["cultureName"] = "en-US", ["value"] = "General information" },
						new JObject { ["cultureName"] = "uk-UA", ["value"] = "Загальна інформація" }
					}
				},
				new JObject {
					["name"] = "HistoryTabCaption",
					["parentSchemaUId"] = "parent-2",
					["uId"] = "uid-2",
					["values"] = new JArray { new JObject { ["cultureName"] = "en-US", ["value"] = "History" } }
				}
			}
		};

		// Act
		var strings = SchemaDesignerHelper.ExtractMergedLocalizableStrings(schema);

		// Assert
		strings.Should().HaveCount(2, because: "every merged localizable string must be surfaced");
		strings[0].Name.Should().Be("GeneralInfoTabCaption", because: "the string key must be read from 'name'");
		strings[0].ParentSchemaUId.Should().Be("parent-1",
			because: "parentSchemaUId provenance identifies the schema in the hierarchy that contributed the string");
		strings[0].UId.Should().Be("uid-1", because: "the string's own uId must be preserved");
		strings[0].Values.Should().HaveCount(2, because: "all culture values must be captured");
		strings[0].Values[0].CultureName.Should().Be("en-US", because: "the culture name must be read from each value");
		strings[0].Values[0].Value.Should().Be("General information", because: "the localized text must be read from each value");
	}

	[Test]
	[Description("ExtractMergedLocalizableStrings returns an empty list when the schema carries no localizable strings.")]
	public void ExtractMergedLocalizableStrings_ShouldReturnEmpty_WhenSchemaHasNoLocalizableStrings() {
		// Arrange
		JObject schema = new();

		// Act
		var strings = SchemaDesignerHelper.ExtractMergedLocalizableStrings(schema);

		// Assert
		strings.Should().BeEmpty(because: "a schema without localizable strings must yield an empty list, not throw");
	}

	[Test]
	[Description("EnumerateSchemaLayers surfaces a DataService failure (success:false with errorInfo) as an error instead of masking it as an empty not-found result.")]
	public void EnumerateSchemaLayers_ShouldSurfaceError_WhenDataServiceReportsFailure() {
		// Arrange — the DataService returns a permission/error envelope, not rows
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(
			"""{"success": false, "errorInfo": {"message": "Access denied"}}""");

		// Act
		(var layers, string error) = SchemaDesignerHelper.EnumerateSchemaLayers(
			client, urlBuilder, "ContactPageV2", SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().NotBeNull(because: "a DataService failure must be surfaced, not masked as not-found");
		error.Should().Contain("Access denied", because: "the operator needs the underlying failure reason");
		layers.Should().BeEmpty(because: "no layers are returned when the query fails");
	}

	[Test]
	[Description("EnumerateSchemaLayersBatch returns every requested name, mapping a found name to its ordered layers and a missing name to an empty list.")]
	public void EnumerateSchemaLayersBatch_ShouldReturnEmptyListForMissingName_WhenSomeNamesResolve() {
		// Arrange — the response carries layers only for "Found"; "Missing" has no rows at all
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse(
			("uid-found-top", "Found", "SalesEnterprise", 438),
			("uid-found-base", "Found", "CrtUIv2", 115)));

		// Act
		(var layersByName, string error) = SchemaDesignerHelper.EnumerateSchemaLayersBatch(
			client, urlBuilder, new[] { "Found", "Missing" }, SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a well-formed batch response is not an error");
		layersByName.Should().ContainKey("Found",
			because: "a requested name that resolves must be present in the result");
		layersByName.Should().ContainKey("Missing",
			because: "every requested name is pre-seeded so callers can memoize not-found without re-querying");
		layersByName["Found"].Should().HaveCount(2,
			because: "both layers of the found schema must be enumerated, one per package");
		layersByName["Found"][0].UId.Should().Be("uid-found-base",
			because: "the found name's layers must be ordered base->top by hierarchy level");
		layersByName["Found"][^1].UId.Should().Be("uid-found-top",
			because: "the most-derived layer of the found name must sort last");
		layersByName["Missing"].Should().BeEmpty(
			because: "a requested name with no rows must map to an empty list, not be dropped");
	}

	[Test]
	[Description("EnumerateSchemaLayersBatch ignores rows whose Name was not requested, without throwing.")]
	public void EnumerateSchemaLayersBatch_ShouldIgnoreUnrequestedNames_WhenResponseHasExtraRows() {
		// Arrange — the response includes a row for "Unwanted", which was never requested
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse(
			("uid-wanted", "Wanted", "UsrCustom", 500),
			("uid-unwanted", "Unwanted", "UsrOther", 500)));

		// Act
		(var layersByName, string error) = SchemaDesignerHelper.EnumerateSchemaLayersBatch(
			client, urlBuilder, new[] { "Wanted" }, SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a response with extra rows is still a valid batch result");
		layersByName.Should().ContainKey("Wanted",
			because: "the requested name must be present in the result");
		layersByName.Should().NotContainKey("Unwanted",
			because: "a row whose Name was not requested must be filtered out client-side");
		layersByName["Wanted"].Should().ContainSingle(
			because: "only the requested name's single layer must survive the filter")
			.Which.UId.Should().Be("uid-wanted", because: "the requested name's layer UId must be preserved");
	}

	[Test]
	[Description("EnumerateSchemaLayersBatch surfaces a DataService failure while still returning every requested name mapped to an empty list, so a failure is never memoized as a real empty result.")]
	public void EnumerateSchemaLayersBatch_ShouldSurfaceErrorButKeepSeededNames_WhenDataServiceReportsFailure() {
		// Arrange — the DataService returns a failure envelope instead of rows
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(
			"""{"success": false, "errorInfo": {"message": "Access denied"}}""");

		// Act
		(var layersByName, string error) = SchemaDesignerHelper.EnumerateSchemaLayersBatch(
			client, urlBuilder, new[] { "Alpha", "Beta" }, SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().NotBeNull(because: "a batch DataService failure must be surfaced, not masked as all-empty");
		error.Should().Contain("Access denied", because: "the operator needs the underlying failure reason");
		layersByName.Should().ContainKey("Alpha",
			because: "the pre-seeded name must remain so a failed run cannot memoize a bogus not-found");
		layersByName.Should().ContainKey("Beta",
			because: "every requested name must remain present even on failure");
		layersByName["Alpha"].Should().BeEmpty(
			because: "on failure a requested name keeps its pre-seeded empty list rather than a resolved one");
		layersByName["Beta"].Should().BeEmpty(
			because: "on failure a requested name keeps its pre-seeded empty list rather than a resolved one");
	}

	[Test]
	[Description("EnumerateSchemaLayersBatch short-circuits on empty input: no error, empty result, and no DataService round-trip.")]
	public void EnumerateSchemaLayersBatch_ShouldNotQuery_WhenNoNamesRequested() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse());

		// Act
		(var layersByName, string error) = SchemaDesignerHelper.EnumerateSchemaLayersBatch(
			client, urlBuilder, Array.Empty<string>(), SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "an empty request is not an error, just a no-op");
		layersByName.Should().BeEmpty(because: "no requested names means no result entries");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[Test]
	[Description("EnumerateSchemaLayersBatch orders a single name's layers base->top by hierarchy level, breaking equal-level ties by package name, regardless of DB row order.")]
	public void EnumerateSchemaLayersBatch_ShouldOrderLayersBaseToTop_WhenNameHasMultipleLayers() {
		// Arrange — rows returned out of order, including two siblings at the same hierarchy level
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse(
			("uid-top", "MultiPage", "SalesEnterprise", 438),
			("uid-mid-z", "MultiPage", "ZMid", 365),
			("uid-base", "MultiPage", "CrtUIv2", 115),
			("uid-mid-a", "MultiPage", "AMid", 365)));

		// Act
		(var layersByName, string error) = SchemaDesignerHelper.EnumerateSchemaLayersBatch(
			client, urlBuilder, new[] { "MultiPage" }, SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a well-formed multi-layer response is not an error");
		var layers = layersByName["MultiPage"];
		layers.Should().HaveCount(4, because: "every layer of the name must be enumerated");
		layers[0].UId.Should().Be("uid-base",
			because: "the lowest hierarchy level (115) is the base layer and must sort first");
		layers[1].PackageName.Should().Be("AMid",
			because: "on a hierarchy-level tie (365) the package name must break it ascending");
		layers[2].PackageName.Should().Be("ZMid",
			because: "the alphabetically-later sibling at the tied level sorts after");
		layers[^1].UId.Should().Be("uid-top",
			because: "the highest hierarchy level (438) is the most-derived top layer and must sort last");
	}

	[Test]
	[Description("ResolveSchemaUId returns the highest-hierarchy-level layer's UId for a multi-layer ClientUnit schema, not a DB-order-dependent one.")]
	public void ResolveSchemaUId_ShouldReturnHighestHierarchyLayer_WhenClientUnitHasMultipleLayers() {
		// Arrange — the top layer (highest level) is deliberately not the first row returned
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse(
			("uid-mid", "OrderPageV2", "Case", 365),
			("uid-top", "OrderPageV2", "SalesEnterprise", 438),
			("uid-base", "OrderPageV2", "CrtUIv2", 115)));

		// Act
		(string uId, string error) = SchemaDesignerHelper.ResolveSchemaUId(
			client, urlBuilder, "OrderPageV2", SchemaDesignerKind.ClientUnit);

		// Assert
		error.Should().BeNull(because: "a resolvable multi-layer ClientUnit schema must not report an error");
		uId.Should().Be("uid-top",
			because: "ClientUnit resolution must return the highest-hierarchy-level (top) layer deterministically");
	}

	[Test]
	[Description("Package SQL names shared by multiple rows fail closed rather than selecting an arbitrary script.")]
	public void ResolveSchemaUId_ShouldRejectAmbiguousName_WhenKindIsSqlScript() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse(
			("uid-first", "UsrSqlScript", "CrtUIv2", 115),
			("uid-highest", "UsrSqlScript", "SalesEnterprise", 438)));
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns("http://host/0/DataService/json/SyncReply/SelectQuery");
		// Act
		(string uId, string error) = SchemaDesignerHelper.ResolveSchemaUId(
			client, urlBuilder, "UsrSqlScript", SchemaDesignerKind.SqlScript);
		// Assert
		error.Should().Contain("ambiguous", because: "a package or dialect collision must not target an arbitrary script");
		uId.Should().BeNull(because: "an ambiguous lookup must not yield an executable target");
		client.Received(1).ExecutePostRequest("http://host/0/DataService/json/SyncReply/SelectQuery",
			Arg.Is<string>(body => body.Contains("VwSysSqlScriptInPackage") && !body.Contains("ManagerName")));
	}

	[Test]
	[Description("LoadSchema surfaces the designer service's own errorInfo.message (with the schema label and service name) when the response carries no schema payload, instead of masking it with a generic message.")]
	public void LoadSchema_ShouldSurfaceErrorInfoMessage_WhenDesignerReturnsFailure() {
		// Arrange — the designer GetSchema call returns a failure envelope with a reason but no "schema" node
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(
			"""{"schema": null, "errorInfo": {"message": "Access denied"}}""");

		// Act
		(JObject schema, string error) = SchemaDesignerHelper.LoadSchema(
			client, urlBuilder, "layer-uid", SchemaDesignerKind.ClientUnit, "ContactPageV2");

		// Assert
		schema.Should().BeNull(because: "a response without a schema payload is a failed load, not a schema");
		error.Should().NotBeNull(because: "a designer failure must be surfaced, not returned as a null schema with no reason");
		error.Should().Contain("Access denied",
			because: "the designer service's own errorInfo.message must be carried through so the failure is diagnosable");
		error.Should().Contain("ContactPageV2",
			because: "the error must name the schema whose load failed");
		error.Should().Contain(SchemaDesignerKind.ClientUnit.ServiceName,
			because: "the error must name the designer service that reported the failure");
	}

	[Test]
	[Description("LoadSchema returns the generic failure message (without throwing) when the response carries a JSON errorInfo:null, proving the 'as JObject' guard keeps a JValue-null from throwing an opaque indexing error.")]
	public void LoadSchema_ShouldReturnGenericError_WhenErrorInfoIsJsonNull() {
		// Arrange — a success-less envelope whose errorInfo is JSON null (a Newtonsoft JValue of type Null, not C# null)
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(
			"""{"schema": null, "errorInfo": null}""");

		// Act
		(JObject schema, string error) = SchemaDesignerHelper.LoadSchema(
			client, urlBuilder, "layer-uid", SchemaDesignerKind.ClientUnit, "ContactPageV2");

		// Assert
		schema.Should().BeNull(because: "a response without a schema payload is a failed load");
		error.Should().Be($"Failed to load schema 'ContactPageV2' via {SchemaDesignerKind.ClientUnit.ServiceName}",
			because: "a JSON errorInfo:null carries no message, so the generic failure message is used without throwing on the JValue-null");
	}

	[Test]
	[Description("For the ClientUnit designer kind, LoadSchema, SaveSchema and CreateNewSchema post to the URLs the real ServiceUrlBuilder builds from the ClientUnitSchemaDesignerService KnownRoutes, with exactly one 0/ prefix on .NET Framework.")]
	public void ClientUnitDesignerCalls_ShouldPostToKnownRouteUrls() {
		// Arrange — a real builder in .NET Framework mode; every designer call answers with a schema payload.
		IServiceUrlBuilder urlBuilder = new ServiceUrlBuilder(new EnvironmentSettings {
			Uri = "http://host",
			IsNetCore = false
		});
		var client = Substitute.For<IApplicationClient>();
		var postedUrls = new System.Collections.Generic.List<string>();
		client.ExecutePostRequest(default, default).ReturnsForAnyArgs(ci => {
			postedUrls.Add(ci.ArgAt<string>(0));
			return """{"success": true, "schema": {"uId": "layer-uid"}}""";
		});

		// Act
		SchemaDesignerHelper.LoadSchema(client, urlBuilder, "layer-uid", SchemaDesignerKind.ClientUnit, "ContactPageV2");
		SchemaDesignerHelper.SaveSchema(client, urlBuilder, new JObject(), SchemaDesignerKind.ClientUnit, out _);
		SchemaDesignerHelper.CreateNewSchema(client, urlBuilder, "package-uid", SchemaDesignerKind.ClientUnit);

		// Assert
		postedUrls.Should().Equal(
			new[] {
				"http://host/0/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema",
				"http://host/0/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema",
				"http://host/0/ServiceModel/ClientUnitSchemaDesignerService.svc/CreateNewSchema"
			},
			because: "the ClientUnit designer read, save and create must use the registered KnownRoutes, prefixed with 0/ exactly once on .NET Framework");
	}

	[TestCase(false, "http://host/0/")]
	[TestCase(true, "http://host/")]
	[Description("For the UserTask designer kind the read, save and create go to the registered user task routes of the host, and only the save is sent as a request that is never replayed.")]
	public void UserTaskDesignerCalls_ShouldPostToKnownRouteUrls(bool isNetCore, string root) {
		// Arrange
		ServiceUrlBuilder urlBuilder = new(new EnvironmentSettings { Uri = "http://host", IsNetCore = isNetCore });
		IApplicationClient client = Substitute.For<IApplicationClient>();
		System.Collections.Generic.List<string> calls = [];
		client.ExecutePostRequest(default, default).ReturnsForAnyArgs(call => Answer("post", call));
		client.ExecuteNonReplayablePostRequest(default, default).ReturnsForAnyArgs(call => Answer("post once", call));

		// Act
		SchemaDesignerHelper.LoadSchema(client, urlBuilder, "task-uid", SchemaDesignerKind.UserTask, "UsrTask");
		SchemaDesignerHelper.SaveSchema(client, urlBuilder, new JObject(), SchemaDesignerKind.UserTask, out _);
		SchemaDesignerHelper.CreateNewSchema(client, urlBuilder, "package-uid", SchemaDesignerKind.UserTask);

		// Assert
		calls.Should().Equal([
				$"post {root}ServiceModel/ProcessUserTaskSchemaDesignerService.svc/GetSchema",
				$"post once {root}ServiceModel/ProcessUserTaskSchemaDesignerService.svc/SaveSchema",
				$"post {root}ServiceModel/ProcessUserTaskSchemaDesignerService.svc/CreateNewSchema"
			], because: "a replayed save would write a task twice, and a wrong route answers with an HTML page");

		string Answer(string how, NSubstitute.Core.CallInfo call) {
			calls.Add($"{how} {call.ArgAt<string>(0)}");
			return """{"success": true, "schema": {"uId": "task-uid"}}""";
		}
	}

	[Test]
	[Description("CreateNewSchema returns its generic failure when the refusal carries a JSON null errorInfo, instead of throwing on it.")]
	public void CreateNewSchema_ShouldReturnGenericError_WhenErrorInfoIsJsonNull() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient("""{"success": false, "errorInfo": null}""");

		// Act
		(JObject schema, string error) = SchemaDesignerHelper.CreateNewSchema(
			client, urlBuilder, "package-uid", SchemaDesignerKind.SourceCode);

		// Assert
		schema.Should().BeNull(because: "the service refused to create a schema");
		error.Should().Be("CreateNewSchema failed", because: "a refusal without a reason is still a refusal, not a crash");
	}

	[Test]
	[Description("A first lookup without an answer stays an error of the source-code lookup: user tasks are not asked, because a source-code schema of that name may exist.")]
	[TestCase("")]
	[TestCase("""{"success": false, "errorInfo": {"message": "no access to SysSchema"}}""")]
	public void ResolveSourceCodeOrUserTask_ShouldNotFallThrough_WhenFirstLookupIsUnanswered(string firstAnswer) {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(firstAnswer);

		// Act
		(SchemaResolveResult result, _) = SchemaDesignerHelper.ResolveSourceCodeOrUserTask(client, urlBuilder, "UsrTask");

		// Assert
		result.Error.Should().NotBeNullOrEmpty(because: "the question was not answered");
		result.IsNotFound.Should().BeFalse(because: "a failed lookup does not prove that the schema is absent");
		client.ReceivedWithAnyArgs(1).ExecutePostRequest(default, default);
	}

	[Test]
	[Description("A name that neither manager has is reported as not found, and the text names both kinds that were searched.")]
	public void ResolveSourceCodeOrUserTask_ShouldNameBothKinds_WhenNeitherHasTheName() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(LayersResponse());

		// Act
		(SchemaResolveResult result, _) = SchemaDesignerHelper.ResolveSourceCodeOrUserTask(client, urlBuilder, "UsrTask");

		// Assert
		result.IsNotFound.Should().BeTrue(because: "both lookups were answered with no rows");
		result.Error.Should().Contain("UsrTask").And.Contain("source-code schema").And.Contain("user task",
			because: "the caller must see that a user task was looked for too");
	}

	[Test]
	[Description("A user task name that more than one package has is refused instead of picking one of the tasks; the lookup asks for two rows to notice it.")]
	public void ResolveSchemaUId_ShouldRejectAmbiguousName_WhenKindIsUserTask() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(NamedLayersResponse(
			("uid-first", "UsrTask", "UsrPkgA", 1), ("uid-second", "UsrTask", "UsrPkgB", 2)));

		// Act
		SchemaResolveResult result = SchemaDesignerHelper.ResolveSchemaUId(
			client, urlBuilder, "UsrTask", SchemaDesignerKind.UserTask);

		// Assert
		result.UId.Should().BeNull(because: "an arbitrary task must not be overwritten");
		result.Error.Should().Contain("'UsrTask' is ambiguous", because: "the caller has to know why nothing was chosen");
		result.IsNotFound.Should().BeFalse(because: "a caller that reads it as absent would create a third task");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(),
			Arg.Is<string>(query => (int)JObject.Parse(query)["rowCount"] == 2));
	}

	// Builds an IApplicationClient/IServiceUrlBuilder pair whose SelectQuery POST returns the given response JSON,
	// regardless of the URL, body, or optional timeout/retry arguments.
	private static (IApplicationClient client, IServiceUrlBuilder urlBuilder) MakeSelectQueryClient(string responseJson) {
		var client = Substitute.For<IApplicationClient>();
		var urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://host/0/DataService/json/SyncReply/SelectQuery");
		client.ExecutePostRequest(default, default).ReturnsForAnyArgs(responseJson);
		return (client, urlBuilder);
	}

	// Builds a canned DataService SelectQuery response with one row per (UId, package, hierarchy level).
	private static string LayersResponse(params (string uid, string package, int level)[] rows) {
		var array = new JArray();
		foreach ((string uid, string package, int level) in rows) {
			array.Add(new JObject {
				["UId"] = uid,
				["Name"] = "ContactPageV2",
				["PackageName"] = package,
				["HierarchyLevel"] = level
			});
		}
		return new JObject { ["rows"] = array }.ToString();
	}

	// Builds a canned DataService SelectQuery response with one row per (UId, Name, package, hierarchy level),
	// letting a test cover many schema names in a single batch response.
	private static string NamedLayersResponse(params (string uid, string name, string package, int level)[] rows) {
		var array = new JArray();
		foreach ((string uid, string name, string package, int level) in rows) {
			array.Add(new JObject {
				["UId"] = uid,
				["Name"] = name,
				["PackageName"] = package,
				["HierarchyLevel"] = level
			});
		}
		return new JObject { ["rows"] = array }.ToString();
	}

	[Test]
	[Description("EnumerateSchemaLayers reports an empty SelectQuery body as a classified failure labelled SelectQuery instead of the raw Newtonsoft parser message (issue #1322).")]
	public void EnumerateSchemaLayers_ShouldReportClassifiedFailure_WhenSelectQueryBodyIsEmpty() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urlBuilder) = MakeSelectQueryClient(string.Empty);

		// Act
		(System.Collections.Generic.IReadOnlyList<SchemaLayer> layers, string error) =
			SchemaDesignerHelper.EnumerateSchemaLayers(
				client, urlBuilder, "ContactPageV2", SchemaDesignerKind.ClientUnit);

		// Assert
		layers.Should().BeEmpty(because: "an unanswered query yields no layers");
		error.Should().StartWith("SelectQuery",
				because: "the caller must learn which request could not be answered")
			.And.Contain("http://host/0/DataService/json/SyncReply/SelectQuery",
				because: "the endpoint URL is what makes the failed request diagnosable")
			.And.NotContain("Error reading JObject",
				because: "the bare Newtonsoft parser message is exactly what issue #1322 reported as unactionable");
	}
	private static JObject SchemaWithCaptions(params (string Culture, string Value)[] captions) {
		JArray array = new();
		foreach ((string culture, string value) in captions) {
			array.Add(new JObject { ["cultureName"] = culture, ["value"] = value });
		}
		return new JObject { ["caption"] = array };
	}

	[Test]
	[Description("ExtractCaption returns the profile-culture caption even when GetSchema lists another culture first (ENG-103380).")]
	public void ExtractCaption_ShouldReturnProfileCulture_WhenItIsNotFirst() {
		// Arrange
		JObject schema = SchemaWithCaptions(
			("ru-RU", "Страница записи"), ("id-ID", "Halaman tab"), ("en-US", "Form page"), ("it-IT", "Pagina"));

		// Act
		string caption = SchemaDesignerHelper.ExtractCaption(schema, () => "it-IT");

		// Assert
		caption.Should().Be("Pagina",
			because: "the caption must be the connected user's profile culture, not whatever culture GetSchema listed first");
	}

	[Test]
	[Description("ExtractCaption falls back to en-US when the schema has no caption in the profile culture.")]
	public void ExtractCaption_ShouldFallBackToEnUs_WhenProfileCultureIsMissing() {
		// Arrange
		JObject schema = SchemaWithCaptions(("ru-RU", "Страница записи"), ("en-US", "Form page"));

		// Act
		string caption = SchemaDesignerHelper.ExtractCaption(schema, () => "uk-UA");

		// Assert
		caption.Should().Be("Form page", because: "en-US is the fallback the write path also uses");
	}

	[Test]
	[Description("ExtractCaption returns the first non-empty entry when neither the profile culture nor en-US has a caption.")]
	public void ExtractCaption_ShouldReturnFirstNonEmpty_WhenNeitherProfileNorEnUsExists() {
		// Arrange
		JObject schema = SchemaWithCaptions(("ru-RU", ""), ("de-DE", "Seite"), ("fr-FR", "Page"));

		// Act
		string caption = SchemaDesignerHelper.ExtractCaption(schema, () => "uk-UA");

		// Assert
		caption.Should().Be("Seite", because: "with no preferred culture available the first non-empty caption is the last resort");
	}

	[Test]
	[Description("ExtractCaption matches the culture name case-insensitively.")]
	public void ExtractCaption_ShouldMatchCultureCaseInsensitively() {
		// Arrange
		JObject schema = SchemaWithCaptions(
			("ru-RU", "Страница записи"), ("en-US", "Form page"), ("it-it", "Pagina"));

		// Act
		string caption = SchemaDesignerHelper.ExtractCaption(schema, () => "IT-IT");

		// Assert
		caption.Should().Be("Pagina", because: "Creatio and .NET spell culture names with different casing");
	}

	[Test]
	[Description("ExtractCaption falls back to en-US when the profile culture cannot be resolved.")]
	public void ExtractCaption_ShouldFallBackToEnUs_WhenProfileCultureIsBlank() {
		// Arrange
		JObject schema = SchemaWithCaptions(("ru-RU", "Страница записи"), ("en-US", "Form page"));

		// Act
		string nullCulture = SchemaDesignerHelper.ExtractCaption(schema, () => null);
		string blankCulture = SchemaDesignerHelper.ExtractCaption(schema, () => "  ");

		// Assert
		nullCulture.Should().Be("Form page", because: "a missing profile culture must not fall through to the first entry");
		blankCulture.Should().Be("Form page", because: "a blank profile culture is treated as missing");
	}

	[Description("ExtractCaption skips an empty or whitespace-only profile-culture entry and falls back to en-US.")]
	[TestCase("")]
	[TestCase("   ")]
	public void ExtractCaption_ShouldSkipEmptyProfileCultureValue(string profileValue) {
		// Arrange
		JObject schema = SchemaWithCaptions(("it-IT", profileValue), ("ru-RU", "Страница записи"), ("en-US", "Form page"));

		// Act
		string caption = SchemaDesignerHelper.ExtractCaption(schema, () => "it-IT");

		// Assert
		caption.Should().Be("Form page", because: "an empty or whitespace-only value is no caption, so the en-US fallback applies");
	}

	[Test]
	[Description("ExtractCaption does not resolve the profile culture when the schema has a single caption.")]
	public void ExtractCaption_ShouldNotResolveProfileCulture_WhenOnlyOneCaptionExists() {
		// Arrange
		JObject schema = SchemaWithCaptions(("ru-RU", "Страница записи"), ("en-US", ""));
		Func<string> resolver = Substitute.For<Func<string>>();

		// Act
		string caption = SchemaDesignerHelper.ExtractCaption(schema, resolver);

		// Assert
		caption.Should().Be("Страница записи", because: "the only non-empty caption is the only possible answer");
		resolver.DidNotReceive().Invoke();
	}

	[Test]
	[Description("ExtractCaption returns a plain-string caption unchanged and null when the schema has no caption.")]
	public void ExtractCaption_ShouldHandleStringAndMissingCaption() {
		// Arrange
		JObject plain = new() { ["caption"] = "Form page" };
		JObject missing = new();
		JObject empty = new() { ["caption"] = new JArray() };

		// Act
		string plainCaption = SchemaDesignerHelper.ExtractCaption(plain, () => "en-US");
		string missingCaption = SchemaDesignerHelper.ExtractCaption(missing, () => "en-US");
		string emptyCaption = SchemaDesignerHelper.ExtractCaption(empty, () => "en-US");

		// Assert
		plainCaption.Should().Be("Form page", because: "a non-localized caption has nothing to choose from");
		missingCaption.Should().BeNull(because: "a schema without a caption has no caption to return");
		emptyCaption.Should().BeNull(because: "an empty caption array has no caption to return");
	}
}
