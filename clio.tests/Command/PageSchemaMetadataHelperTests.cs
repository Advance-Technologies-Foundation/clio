namespace Clio.Tests.Command;

using System.Net.Http;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageSchemaMetadataHelperTests
{
	private const string TestBase = "http://test";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string SchemaUId = "11111111-2222-3333-4444-555555555555";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
	}

	[Test]
	[Description("PackageService names a virtual design package without querying a nonexistent SysPackage row.")]
	public void QueryPackageName_ShouldReturnVirtualName_WhenPackageServiceResolvesIt() {
		// Arrange
		const string url = TestBase + "/ServiceModel/PackageService.svc/GetPackageProperties";
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPackageProperties).Returns(url);
		_applicationClient.ExecutePostRequest(url, "\"" + SchemaUId + "\"")
			.Returns("""{"success":true,"package":{"name":"UsrVendor_customer"}}""");

		// Act
		string name = PageSchemaMetadataHelper.QueryPackageName(_applicationClient, _serviceUrlBuilder, SchemaUId);

		// Assert
		name.Should().Be("UsrVendor_customer", because: "virtual packages have names before they have database rows");
		_applicationClient.ReceivedCalls().Should().ContainSingle(because: "a resolved virtual name needs no database lookup");
	}

	[TestCase("{\"success\":false}")]
	[TestCase("{\"success\":false,\"package\":null}")]
	[TestCase("{\"success\":true,\"package\":null}")]
	[TestCase("<html>Unavailable</html>")]
	[TestCase("{\"success\":true,\"package\":{\"name\":null}}")]
	[Description("Unavailable optional package metadata retains the existing stored-package name fallback.")]
	public void QueryPackageName_ShouldUseStoredName_WhenPackageServiceIsUnavailable(string response) {
		// Arrange
		const string url = TestBase + "/ServiceModel/PackageService.svc/GetPackageProperties";
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPackageProperties).Returns(url);
		_applicationClient.ExecutePostRequest(url, Arg.Any<string>()).Returns(response);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success":true,"rows":[{"Name":"StoredCustomer"}]}""");

		// Act
		string name = PageSchemaMetadataHelper.QueryPackageName(_applicationClient, _serviceUrlBuilder, SchemaUId);

		// Assert
		name.Should().Be("StoredCustomer", because: "optional package metadata must retain compatibility with restricted servers");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("PackageService transport failure falls back to stored metadata; failure of both lookups leaves the optional name unknown.")]
	public void QueryPackageName_ShouldDegradeGracefully_WhenTransportThrows(bool storedLookupFails) {
		// Arrange
		const string url = TestBase + "/ServiceModel/PackageService.svc/GetPackageProperties";
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPackageProperties).Returns(url);
		_applicationClient.ExecutePostRequest(url, Arg.Any<string>())
			.Returns(_ => throw new HttpRequestException("Package metadata unavailable"));
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(_ => {
			if (storedLookupFails) {
				throw new HttpRequestException("Stored package metadata unavailable");
			}
			return """{"success":true,"rows":[{"Name":"StoredCustomer"}]}""";
		});

		// Act
		string name = PageSchemaMetadataHelper.QueryPackageName(_applicationClient, _serviceUrlBuilder, SchemaUId);

		// Assert
		name.Should().Be(storedLookupFails ? null : "StoredCustomer",
			because: "optional display metadata must tolerate transport failures without inventing a destination name");
	}

	[Test]
	[Description("QuerySysSchemaRowByUId must filter SysSchema by UId (GUID dataValueType 0) and by ClientUnitSchemaManager, projecting the requested columns.")]
	public void QuerySysSchemaRowByUId_ShouldFilterByUIdAndManager_WhenCalled() {
		// Arrange
		string capturedRequest = null;
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Do<string>(r => capturedRequest = r))
			.Returns("""{"success": true, "rows": [{"Checksum": "abc", "ModifiedOn": "2026-06-12T00:00:00"}]}""");

		// Act
		(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowByUId(
			_applicationClient, _serviceUrlBuilder, SchemaUId, ("Checksum", "Checksum"), ("ModifiedOn", "ModifiedOn"));

		// Assert
		error.Should().BeNull(because: "a successful query with a matching row must not produce an error");
		row["Checksum"]?.ToString().Should().Be("abc", because: "the projected Checksum column must be returned from the first row");
		JObject request = JObject.Parse(capturedRequest);
		request["rootSchemaName"]?.ToString().Should().Be("SysSchema", because: "the query must target the SysSchema root schema");
		JToken byUId = request["filters"]?["items"]?["byUId"];
		byUId["leftExpression"]?["columnPath"]?.ToString().Should().Be("UId", because: "the filter must compare the UId column");
		byUId["rightExpression"]?["parameter"]?["dataValueType"]?.Value<int>().Should().Be(0,
			because: "UId filters must use the GUID data value type (0), mirroring the existing SysPackage.UId filter");
		byUId["rightExpression"]?["parameter"]?["value"]?.ToString().Should().Be(SchemaUId,
			because: "the filter value must be the requested schema UId");
		JToken byManager = request["filters"]?["items"]?["byManager"];
		byManager["rightExpression"]?["parameter"]?["value"]?.ToString().Should().Be("ClientUnitSchemaManager",
			because: "only client unit schemas participate in page conflict detection");
	}

	[Test]
	[Description("QuerySysSchemaRowByUId must return a not-found error when the server responds with zero rows.")]
	public void QuerySysSchemaRowByUId_ShouldReturnError_WhenSchemaNotFound() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");

		// Act
		(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowByUId(
			_applicationClient, _serviceUrlBuilder, SchemaUId, ("Checksum", "Checksum"));

		// Assert
		row.Should().BeNull(because: "no row exists for the requested UId");
		error.Should().Contain(SchemaUId, because: "the error must identify which schema UId was not found");
	}

	[Test]
	[Description("QuerySysSchemaRowByUId must return a query-failure error when the DataService reports success=false.")]
	public void QuerySysSchemaRowByUId_ShouldReturnError_WhenQueryFails() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": false}""");

		// Act
		(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowByUId(
			_applicationClient, _serviceUrlBuilder, SchemaUId, ("Checksum", "Checksum"));

		// Assert
		row.Should().BeNull(because: "a failed query cannot yield a row");
		error.Should().Be("Failed to query schema metadata", because: "the caller needs a stable error message to degrade gracefully");
	}

	[Test]
	[Description("QuerySysSchemaRowByUIdWithStatus must flag notFound when the query succeeds with zero rows, so callers need not match the error text (ENG-108457 review).")]
	public void QuerySysSchemaRowByUIdWithStatus_ShouldFlagNotFound_WhenNoRowMatches() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");

		// Act
		(JToken row, string error, bool notFound) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdWithStatus(
			_applicationClient, _serviceUrlBuilder, SchemaUId, ("Checksum", "Checksum"));

		// Assert
		row.Should().BeNull(because: "no row exists for the requested UId");
		notFound.Should().BeTrue(because: "a successful query with no row means the schema does not exist");
		error.Should().NotBeNullOrWhiteSpace(because: "the error text is kept for callers that report it");
	}

	[Test]
	[Description("QuerySysSchemaRowByUIdWithStatus must not flag notFound when the query itself fails (ENG-108457 review).")]
	public void QuerySysSchemaRowByUIdWithStatus_ShouldNotFlagNotFound_WhenQueryFails() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": false}""");

		// Act
		(JToken row, string error, bool notFound) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdWithStatus(
			_applicationClient, _serviceUrlBuilder, SchemaUId, ("Checksum", "Checksum"));

		// Assert
		row.Should().BeNull(because: "a failed query cannot yield a row");
		notFound.Should().BeFalse(because: "a failed query proves nothing about the schema's existence");
		error.Should().Be("Failed to query schema metadata", because: "the error text must stay the same as before");
	}

	[TestCase("""{"success": true}""")]
	[TestCase("""{"success": true, "rows": null}""")]
	[Description("The strict QuerySysSchemaRowByUIdWithStatus must treat a success without a rows array as a failed query, not as a missing schema, so require-checksum does not report schema-deleted-externally from a malformed response (ENG-108457 review).")]
	public void QuerySysSchemaRowByUIdWithStatus_ShouldNotFlagNotFound_WhenStrictAndTheRowsArrayIsMissing(string response) {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(response);

		// Act
		(JToken row, string error, bool notFound) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdWithStatus(
			_applicationClient, _serviceUrlBuilder, SchemaUId, true, ("Checksum", "Checksum"));

		// Assert
		row.Should().BeNull(because: "a response without rows cannot yield a row");
		notFound.Should().BeFalse(because: "a malformed response proves nothing about the schema's existence");
		error.Should().Contain("without a rows array", because: "the error must name what was wrong with the response");
	}

	[Test]
	[Description("The default QuerySysSchemaRowByUIdWithStatus keeps reading a success without a rows array as no matching row, so callers outside require-checksum are unchanged (ENG-108457 review).")]
	public void QuerySysSchemaRowByUIdWithStatus_ShouldFlagNotFound_WhenNotStrictAndTheRowsArrayIsMissing() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns("""{"success": true}""");

		// Act
		(JToken row, string _, bool notFound) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdWithStatus(
			_applicationClient, _serviceUrlBuilder, SchemaUId, ("Checksum", "Checksum"));

		// Assert
		row.Should().BeNull(because: "a response without rows cannot yield a row");
		notFound.Should().BeTrue(because: "the lenient read keeps its earlier behaviour");
	}

	[Test]
	[Description("QuerySysSchemaRow asks for one row and returns the first one, so get-page and get-page-hierarchy keep reading a single name-lookup row (ENG-106817).")]
	public void QuerySysSchemaRow_ShouldAskForOneRowAndReturnTheFirst_WhenRowsComeBack() {
		// Arrange
		string capturedRequest = null;
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Do<string>(r => capturedRequest = r))
			.Returns("""{"success": true, "rows": [{"UId": "first"}, {"UId": "second"}]}""");

		// Act
		(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRow(
			_applicationClient, _serviceUrlBuilder, "UsrPage", ("UId", "UId"));

		// Assert
		error.Should().BeNull(because: "a query that returns rows must not produce an error");
		row["UId"]?.ToString().Should().Be("first", because: "the single-row lookup returns the first row it gets");
		JObject.Parse(capturedRequest)["rowCount"]?.Value<int>().Should().Be(1,
			because: "the single-row lookup must keep asking the server for one row only");
	}

	[Test]
	[Description("QuerySysSchemaRow returns no row and a not-found error naming the schema when no row comes back.")]
	public void QuerySysSchemaRow_ShouldReturnNotFound_WhenNoRowComesBack() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");

		// Act
		(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRow(
			_applicationClient, _serviceUrlBuilder, "UsrPage", ("UId", "UId"));

		// Assert
		row.Should().BeNull(because: "no row exists for the requested name");
		error.Should().Be("Schema 'UsrPage' not found", because: "the caller reports which page name was not found");
	}

	[Test]
	[Description("Ends the dependency walk on a cycle and still returns every package the cycle reaches.")]
	public void PackageReach_ShouldStop_WhenTheDependenciesFormACycle() {
		// Act
		var reach = PageSchemaMetadataHelper.PackageReach("UsrApp",
			[("UsrApp", "CrtOrder"), ("CrtOrder", "CrtBase"), ("CrtBase", "UsrApp")]);

		// Assert
		reach.Should().BeEquivalentTo(["UsrApp", "CrtOrder", "CrtBase"], because: "a cycle must not loop or drop a package");
	}

	[Test]
	[Description("Matches package names case-insensitively, as Creatio does, and reaches a shared dependency once.")]
	public void PackageReach_ShouldIgnoreCase_AndReachASharedDependencyOnce() {
		// Act
		var reach = PageSchemaMetadataHelper.PackageReach("usrapp",
			[("UsrApp", "CrtOrder"), ("UsrApp", "CrtSales"), ("crtorder", "CrtBase"), ("CrtSales", "crtbase")]);

		// Assert
		reach.Should().HaveCount(4, because: "the diamond's shared base package counts once");
		reach.Should().Contain("CRTBASE", because: "the reach is compared without case");
	}

	[TestCase("""[{"source":"UsrTask","reference":"UsrOrder","package":"UsrPkg"}]""", "UsrTask -> UsrOrder (UsrPkg)",
		TestName = "ParseSaveErrorMessage_ShouldNameSourceReferenceAndPackage_WhenErrorHasNoMessage")]
	[TestCase("""[{"message":"Code is empty","source":"UsrTask"},{"caption":"Bad title"}]""", "Code is empty; Bad title",
		TestName = "ParseSaveErrorMessage_ShouldPreferMessageOrCaption_WhenErrorHasOne")]
	[TestCase("""[{"severity":1}]""", "Save refused",
		TestName = "ParseSaveErrorMessage_ShouldKeepErrorInfo_WhenNoValidationErrorIsReadable")]
	[Description("Validation errors become readable text: the message or caption when there is one, else the broken reference; errors that say nothing do not erase the reason in errorInfo.")]
	public void ParseSaveErrorMessage_ShouldDescribeValidationErrors(string validationErrors, string expected) {
		// Arrange
		JObject answer = JObject.Parse($$"""
			{"success":false,"errorInfo":{"message":"Save refused"},"validationErrors":{{validationErrors}}}
			""");

		// Act
		string error = PageSchemaMetadataHelper.ParseSaveErrorMessage(answer, "Failed to save schema");

		// Assert
		error.Should().Be(expected, because: "an empty or generic text leaves the caller without the cause of the refusal");
	}
}
