using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// odata-create sends its own <c>Id</c> with a row that has none, so a second send of the same row cannot create a
/// second record. creatio.client sends a request again after a 401, a sign-in redirect or a 403 while the sign-in
/// changed, without telling clio, so the answer clio sees can be the answer to that second send.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ODataCreateClientIdTests {

	private const string CollectionUrl = "http://creatio/odata/Account";
	private const string MetadataUrl = "http://creatio/odata/$metadata";
	private const string CallerId = "5d1f4ad8-3a4e-4f02-9e1b-7c8a2b3c4d5e";

	// What Creatio answers a POST whose Id already exists: the insert fails on the primary key.
	private const string DuplicateKeyAnswer =
		"{\"error\":{\"code\":\"\",\"message\":\"An error has occured.\",\"innererror\":{\"message\":"
		+ "\"Violation of PRIMARY KEY constraint 'PKAccount'. Cannot insert duplicate key in object 'dbo.Account'.\"}}}";

	private const string NotFoundAnswer =
		"{\"error\":{\"code\":\"\",\"message\":\"Resource not found for the segment 'Account'.\"}}";

	private const string ModelBindingRejection =
		"{\"error\":{\"code\":\"\",\"message\":\"The input was not valid.\"}}";

	private static string Csdl(string idType, bool withData = false, string entityType = "Account") => $"""
		<?xml version="1.0" encoding="utf-8" standalone="no"?>
		<edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
		  <edmx:DataServices>
		    <Schema Namespace="Terrasoft.Configuration.OData" xmlns="http://docs.oasis-open.org/odata/ns/edm">
		      <EntityType Name="{entityType}">
		        <Key><PropertyRef Name="Id" /></Key>
		        <Property Name="Id" Type="{idType}" Nullable="false" />
		        <Property Name="Name" Type="Edm.String" />
		        {(withData ? "<Property Name=\"Data\" Type=\"Edm.Stream\" />" : "")}
		      </EntityType>
		    </Schema>
		  </edmx:DataServices>
		</edmx:Edmx>
		""";

	// A read of one record that finds it: the record, with the Id taken from the URL.
	private static string Found(string url) {
		int open = url.IndexOf('(');
		int close = url.IndexOf(')');
		return $"{{\"@odata.context\":\"http://creatio/odata/$metadata#Account/$entity\",\"Id\":\"{url[(open + 1)..close]}\"}}";
	}

	[Test]
	[Description("A row without Id is sent with a new GUID Id when $metadata declares the entity's Id as Edm.Guid; the row's own fields are kept")]
	public void Create_ShouldSendAGeneratedId_WhenTheRowHasNone() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		response.Created.Should().Be(1, because: "the row was sent and answered as created");
		JsonElement sent = fixture.SentBodies.Should().ContainSingle(because: "one row means one POST").Subject;
		Guid.TryParse(sent.GetProperty("Id").GetString(), out Guid id).Should().BeTrue(
			because: "a second send of the same row must carry the same key, so the site refuses it as a duplicate");
		id.Should().NotBe(Guid.Empty, because: "an empty GUID is no key of this row's own");
		sent.GetProperty("Name").GetString().Should().Be("Acme", because: "adding the Id keeps the row's own fields");
	}

	[Test]
	[Description("Each row of a batch gets its own Id")]
	public void Create_ShouldSendADistinctId_PerRow() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));

		// Act
		fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		fixture.SentBodies.Select(body => body.GetProperty("Id").GetString()).Should().OnlyHaveUniqueItems(
				because: "a shared Id would make the second row a duplicate key")
			.And.HaveCount(2, because: "each row carries its own Id, so a second send of one row cannot be taken for the other");
	}

	[TestCase("[{\"@odata.type\":\"#Terrasoft.Configuration.OData.Account\",\"Name\":\"Acme\"}]",
		TestName = "Create_ShouldAddTheId_AfterALeadingODataType")]
	[TestCase("[{ \"Name\" : \"Acme\",\n  \"Address\": { \"City\": \"Kyiv\" }, \"Tags\": [1, 2] }]",
		TestName = "Create_ShouldAddTheId_ToARowWithWhitespaceAndNestedValues")]
	[TestCase("[{\"Name\":\"Ünïcödé \\u2603\"}]", TestName = "Create_ShouldAddTheId_ToARowWithUnicode")]
	[Description("The Id is added as the row's last member: every member the caller wrote keeps its value and order, so a leading @odata.type stays first")]
	public void Create_ShouldAddTheIdAsTheLastMember(string rows) {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));
		JsonElement written = JsonDocument.Parse(rows).RootElement[0];

		// Act
		fixture.Create(rows);

		// Assert
		JsonProperty[] sent = fixture.SentBodies.Single().EnumerateObject().ToArray();
		sent.Select(property => property.Name).Should().Equal(
			written.EnumerateObject().Select(property => property.Name).Append("Id"),
			because: "the Id goes last, so every member the caller wrote keeps its place and a leading @odata.type stays first");
		sent.SkipLast(1).Select(property => property.Value.GetRawText()).Should().Equal(
			written.EnumerateObject().Select(property => property.Value.GetRawText()),
			because: "every value the caller wrote is sent byte for byte");
	}

	[TestCase("[{\"Id\":\"" + CallerId + "\",\"Name\":\"Acme\"}]", TestName = "Create_ShouldSendTheRowAsGiven_WhenItHasAnId")]
	[TestCase("[{\"id\":\"" + CallerId + "\",\"Name\":\"Acme\"}]",
		TestName = "Create_ShouldSendTheRowAsGiven_WhenItHasAnIdInAnotherCase")]
	[TestCase("[{\"Id\":null,\"Name\":\"Acme\"}]", TestName = "Create_ShouldSendTheRowAsGiven_WhenItSetsIdToNull")]
	[Description("A row that names its own Id, in any case or as null, is sent exactly as the caller wrote it")]
	public void Create_ShouldSendTheRowAsGiven_WhenItNamesItsId(string rows) {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));
		string row = JsonDocument.Parse(rows).RootElement[0].GetRawText();

		// Act
		fixture.Create(rows);

		// Assert
		fixture.SentRaw.Should().Equal([row], because: "a row that names its Id in any form is the caller's to send as written");
	}

	[TestCase("Edm.Int32", TestName = "Create_ShouldSendTheRowAsGiven_WhenTheKeyIsNumeric")]
	[TestCase("Edm.String", TestName = "Create_ShouldSendTheRowAsGiven_WhenTheKeyIsText")]
	[Description("Only an Edm.Guid Id is generated: an entity keyed on another type gets the row as written")]
	public void Create_ShouldSendTheRowAsGiven_WhenTheKeyIsNotAGuid(string idType) {
		// Arrange
		Fixture fixture = new(Csdl(idType));

		// Act
		fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		fixture.SentRaw.Should().Equal(["{\"Name\":\"Acme\"}"], because: "a GUID would make a row with a number or text key fail");
	}

	[Test]
	[Description("When $metadata cannot be read, the key type is unknown and the row is sent as written")]
	public void Create_ShouldSendTheRowAsGiven_WhenTheMetadataIsUnavailable() {
		// Arrange
		Fixture fixture = new("<html>Service unavailable</html>");

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		response.Created.Should().Be(1, because: "an unreadable $metadata never fails the insert");
		fixture.SentRaw.Should().Equal(["{\"Name\":\"Acme\"}"], because: "with the key type unknown, clio adds nothing to the row");
	}

	[Test]
	[Description("A batch of rows without Id reads $metadata once, for the key type, however many rows it sends")]
	public void Create_ShouldReadTheMetadataOnce_ForABatchOfRowsWithoutId() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"},{\"Name\":\"Initech\"}]");

		// Assert
		response.Created.Should().Be(3, because: "every row was answered as created");
		// The CSDL is a multi-megabyte document: one read serves the whole batch.
		fixture.Client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.ReadBackUrls.Should().BeEmpty(because: "a created row needs no read-back by clio's Id");
	}

	[Test]
	[Description("A batch whose rows all carry an Id does not read $metadata: there is nothing to generate")]
	public void Create_ShouldNotReadTheMetadata_WhenEveryRowHasAnId() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));

		// Act
		fixture.Create("[{\"Id\":\"" + CallerId + "\",\"Name\":\"Acme\"}]");

		// Assert
		// No row needs a key, so the key type is never asked for.
		fixture.Client.DidNotReceive().ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.ReadBackUrls.Should().BeEmpty(because: "a created row needs no read-back by an Id");
	}

	[TestCase(null, TestName = "Create_ShouldSendTheRowAsWrittenAndReadNothing_WhenVerifyIsFalseAndTheRowIsCreated")]
	[TestCase(DuplicateKeyAnswer, TestName = "Create_ShouldSendTheRowAsWrittenAndReadNothing_WhenVerifyIsFalseAndTheAnswerIsUnknown")]
	[Description("verify=false sends a row without Id as written and reads nothing: no $metadata for the key type, no read by an Id, no sent-id, as before clio sent its own Id")]
	public void Create_ShouldSendTheRowAsWrittenAndReadNothing_WhenVerifyIsFalse(string postAnswer) {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: postAnswer, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]", verify: false);

		// Assert
		fixture.SentRaw.Should().Equal(["{\"Name\":\"Acme\"}"], because: "verify=false adds no Id of clio's");
		// verify=false sends no GET at all: no $metadata for the key type, no read by an Id.
		fixture.Client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(default, default, default, default);
		JsonSerializer.Serialize(response.Results.Single()).Should().NotContain("sent-id", because: "clio sent no Id of its own");
		response.Warnings.Should().BeNull(because: "nothing about a key clio did not send can be warned about");
		response.Diverged.Should().BeNull(because: "no read-back ran");
	}

	[Test]
	[Description("On an entity's first batch the type map is read up front for the key, so a row without Id that sets a binary column is refused before any POST")]
	public void Create_ShouldRefuseABinaryColumnBeforeThePost_WhenTheKeyCheckLoadedTheTypeMap() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid", withData: true));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"logo.png\",\"Data\":\"iVBORw0KGgo=\"}]");

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeFalse(because: "a binary column cannot be written through OData, so the row is refused before it is sent");
		row.Error.Should().Contain("'Data'", because: "the error names the binary column to drop");
		row.Diagnostic.SideEffect.Should().Be("not-attempted", because: "no request was sent for the row");
		fixture.SentRaw.Should().BeEmpty(because: "the type map read for the key on the entity's first batch already shows the binary column");
	}

	[Test]
	[Description("The hidden second send: the answer clio sees is a duplicate-key error, and the record read back by the Id clio sent exists, so the row is a created row and the counters say so")]
	public void Create_ShouldReportTheRowCreated_WhenAHiddenSecondSendIsRefusedAsADuplicateKey() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		string sentId = fixture.SentBodies.Single().GetProperty("Id").GetString();
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeTrue(because: "the record with the Id only clio's sends of this row carry exists");
		row.Success.Should().BeTrue(because: "the row was inserted, which is what success means");
		row.Id.Should().Be(sentId, because: "the record found is the one created with clio's Id");
		row.Error.Should().BeNull(because: "a created row carries no error; the failed answer stays in site-response");
		row.RetryGuidance.Should().Contain("do NOT re-send", because: "a re-send of a created row would only be refused or duplicate it");
		row.Diagnostic.SideEffect.Should().Be("acknowledged", because: "the write is confirmed by the record read back");
		response.Created.Should().Be(1, because: "the settled row counts as created");
		response.Failed.Should().Be(0, because: "a caller that re-sends failed rows must not re-send this one");
		response.Unverified.Should().Be(0, because: "the row's outcome is known");
		fixture.ReadBackUrls.Should().Equal([$"{CollectionUrl}({sentId})?$select=Id"],
			because: "the row is read once, by the Id clio sent, for its key alone");
		fixture.Client.Received(1).ExecuteGetRequest($"{CollectionUrl}({sentId})?$select=Id",
			Arg.Is<int>(timeout => timeout > 0 && timeout <= ODataCreateTool.ReadBackTimeoutMs), 1, 0);
	}

	[TestCase(NotFoundAnswer, TestName = "Create_ShouldKeepTheRowUnknownWithItsSentId_WhenTheReadBackFindsNothing")]
	[TestCase("<html><body>Sign in</body></html>", TestName = "Create_ShouldKeepTheRowUnknownWithItsSentId_WhenTheReadBackIsAPage")]
	[TestCase("", TestName = "Create_ShouldKeepTheRowUnknownWithItsSentId_WhenTheReadBackIsEmpty")]
	[TestCase("{\"Id\":\"" + CallerId + "\"}", TestName = "Create_ShouldKeepTheRowUnknownWithItsSentId_WhenTheReadBackIsAnotherRecord")]
	[TestCase(null, TestName = "Create_ShouldKeepTheRowUnknownWithItsSentId_WhenTheReadBackThrows")]
	[Description("Only the record itself settles the row: any other read-back answer, or a failed read, keeps record-created null and names the Id the row was sent with, so a re-send with that Id cannot create it twice")]
	public void Create_ShouldKeepTheRowUnknownWithItsSentId_WhenTheReadBackDoesNotReturnTheRecord(string readBackAnswer) {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer,
			readBack: _ => readBackAnswer ?? throw new System.Net.Http.HttpRequestException("The connection was closed."));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		string sentId = fixture.SentBodies.Single().GetProperty("Id").GetString();
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeNull(because: "a write still in progress can land after the read");
		row.Success.Should().BeFalse(because: "nothing shows the row was created");
		row.RetryGuidance.Should().Contain(sentId, because: "a re-send must carry the Id the first send had")
			.And.Contain("duplicate key means the record exists", because: "a refused re-send settles the row");
		response.Unverified.Should().Be(1, because: "the row's outcome is still unknown");
		JsonSerializer.Serialize(row).Should().Contain($"\"sent-id\":\"{sentId}\"", because: "the caller needs the Id to re-send the row safely");
	}

	[Test]
	[Description("A transport failure leaves the row unknown; the record read back by the sent Id settles it")]
	public void Create_ShouldReportTheRowCreated_WhenThePostFailsInTransportButTheRecordExists() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postThrows: true, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeTrue(because: "the record with clio's Id exists, so the row was created before the connection failed");
		row.Success.Should().BeTrue(because: "a created row is a success");
		row.Id.Should().Be(fixture.SentBodies.Single().GetProperty("Id").GetString(), because: "the record found carries clio's Id");
		row.RetryGuidance.Should().Contain("The connection was closed.", because: "the guidance quotes the transport failure the request got");
	}

	[Test]
	[Description("An Id the caller chose may have existed before this call, so its read-back would prove nothing; the row stays unknown and nothing is read")]
	public void Create_ShouldNotReadBack_WhenTheCallerChoseTheId() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Id\":\"" + CallerId + "\",\"Name\":\"Acme\"}]");

		// Assert
		response.Results.Single().RecordCreated.Should().BeNull(because: "a record with the caller's Id may have existed before the call");
		fixture.ReadBackUrls.Should().BeEmpty(because: "reading a caller's Id back would prove nothing");
		JsonSerializer.Serialize(response.Results.Single()).Should().NotContain("sent-id", because: "the Id is the caller's own, not one clio generated");
	}

	[Test]
	[Description("A row Creatio rejected while reading the body is known not created: no read-back, no sent-id")]
	public void Create_ShouldNotReadBack_WhenTheRowIsKnownNotCreated() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: ModelBindingRejection, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		response.Results.Single().RecordCreated.Should().BeFalse(because: "a model-binding rejection writes nothing");
		fixture.ReadBackUrls.Should().BeEmpty(because: "a row known not created has nothing to read back");
	}

	[Test]
	[Description("A site that answers a created row with another Id does not keep a sent Id: the later rows go without one, and the batch warns")]
	public void Create_ShouldStopSendingIds_WhenTheSiteAnswersAnotherId() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswers: [
			"{\"Id\":\"22222222-2222-2222-2222-222222222222\"}", "{\"Id\":\"33333333-3333-3333-3333-333333333333\"}"
		]);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		response.Created.Should().Be(2, because: "both rows were answered as created");
		fixture.SentRaw[1].Should().Be("{\"Name\":\"Globex\"}", because: "a site that does not keep a sent Id would not refuse a repeated one either");
		response.Warnings.Should().ContainSingle(because: "every created row is read back and matches, so only the key note is left")
			.Which.Should().Contain("another Id", because: "the batch says why its later rows went without clio's Id");
	}

	[Test]
	[Description("When a later row shows the site does not keep a sent Id, an earlier unknown row loses its sent-id: a re-send with it would not be refused either")]
	public void Create_ShouldDropTheSentIdOfEarlierRows_WhenALaterRowShowsTheSiteDoesNotKeepIt() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"),
			postAnswers: [DuplicateKeyAnswer, "{\"Id\":\"22222222-2222-2222-2222-222222222222\"}"]);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		ODataRowResult first = response.Results[0];
		first.RecordCreated.Should().BeNull(because: "the read by the sent Id found nothing");
		JsonSerializer.Serialize(first).Should().NotContain("sent-id", because: "a re-send with it would not be refused by this site");
		first.RetryGuidance.Should().Contain("Do NOT retry blindly", because: "the row falls back to the guidance for an unknown row without a sent Id");
		response.Warnings.Should().ContainSingle(because: "the created row is read back and matches, so only the key note is left")
			.Which.Should().Contain("no row of this batch carries sent-id", because: "the batch says why the earlier row lost it");
	}

	[Test]
	[Description("An empty answer to a created row names no Id: the row reports the one clio sent once the record read back by it exists, and the key check does not trip")]
	public void Create_ShouldReportTheSentId_WhenACreatedRowIsAnsweredWithAnEmptyBody() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswers: ["", ""], readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		response.Results.Select(row => row.Id).Should().Equal(
			fixture.SentBodies.Select(body => body.GetProperty("Id").GetString()),
			because: "the read by the sent Id confirmed each record");
		response.Warnings.Should().BeNull(because: "the site kept the Ids and every created row matched");
		fixture.SentBodies.Select(body => body.TryGetProperty("Id", out JsonElement id) && id.ValueKind == JsonValueKind.String)
			.Should().OnlyContain(hasId => hasId, because: "an empty answer is no sign that the site replaced the Id");
	}

	[Test]
	[Description("An empty answer to a created row whose record is not found by the sent Id reports no Id: the site may not keep a sent one")]
	public void Create_ShouldReportNoId_WhenAnEmptyAnswerIsNotConfirmedByTheReadBack() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswers: ["", "{\"Id\":\"22222222-2222-2222-2222-222222222222\"}"]);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		response.Results[0].Success.Should().BeTrue(because: "an empty answer to a POST is still a created row");
		response.Results[0].Id.Should().BeNull(because: "nothing shows the record carries the Id clio sent");
		response.Warnings.Should().HaveCount(2, because: "the key note and the read-back's note on the row with no Id");
		response.Warnings[0].Should().Contain("another Id", because: "the second row's answer shows the site does not keep a sent Id");
		response.Warnings[1].Should().Contain("not checked against the stored values",
			because: "the first row has no Id to be read back by");
	}

	[Test]
	[Description("With verify on (the default), a created row with an empty answer the read-back by clio's Id does not confirm is counted unchecked, and the key warning comes before the read-back's own")]
	public void Create_ShouldCountAnUnconfirmedEmptyAnswerUnchecked_AfterTheKeyWarning_WhenVerifyIsOn() {
		// Arrange
		const string GlobexId = "22222222-2222-2222-2222-222222222222";
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswers: ["", $"{{\"Id\":\"{GlobexId}\"}}"]);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		response.Created.Should().Be(2, because: "both rows were answered as created");
		ODataRowResult acme = response.Results[0];
		fixture.ReadBackUrls[0].Should().Be(
			$"{CollectionUrl}({fixture.SentBodies.First().GetProperty("Id").GetString()})?$select=Id",
			because: "the empty answer is checked by the Id clio sent before the row is reported");
		acme.Id.Should().BeNull(because: "nothing shows the record carries the Id clio sent");
		acme.Verified.Should().BeFalse(because: "a row with no Id cannot be read back and compared");
		acme.VerificationNote.Should().Contain("did not return the created record's Id", because: "the note says why the row was not checked");
		response.Results[1].Verified.Should().BeTrue(because: "the row answered with its Id is read back and matches");
		response.Unchecked.Should().Be(1, because: "only the row without an Id went unchecked");
		response.Diverged.Should().Be(0, because: "the checked row matched");
		response.Warnings.Should().HaveCount(2, because: "the key note and the unchecked note");
		response.Warnings[0].Should().Contain("another Id", because: "the batch's own key note comes first");
		response.Warnings[1].Should().Contain("not checked against the stored values",
			because: "the read-back's note on the unchecked row follows");
	}

	[Test]
	[Description("Through the status-keeping client: a 500 with an empty body is unknown, and when the read-back finds the record the guidance quotes the status without clio's own advice")]
	public void Create_ShouldQuoteOnlyTheSitesAnswer_WhenAnEmpty500RowIsFoundByTheReadBack() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: "", readBack: Found, postStatus: 500);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeTrue(because: "the record with clio's Id was read back");
		row.RetryGuidance.Should().Contain("HTTP 500", because: "the guidance quotes the status the request got")
			.And.NotContain("Read the records", because: "clio's own advice for an unknown row must not be quoted into the guidance of a created one");
	}

	[Test]
	[Description("The synonym warning and the key warning are both reported")]
	public void Create_ShouldReportBothWarnings_WhenRowsComeAsASynonymAndTheSiteDoesNotKeepTheId() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: "{\"Id\":\"22222222-2222-2222-2222-222222222222\"}");

		// Act
		ODataCreateBatchResponse response = fixture.CreateAsPayload("[{\"Name\":\"Acme\"}]");

		// Assert
		response.Warnings.Should().HaveCount(2, because: "the synonym note and the key note are both kept");
		response.Warnings.Should().Contain(warning => warning.Contains("payload"), because: "the synonym the rows came as is named");
		response.Warnings.Should().Contain(warning => warning.Contains("another Id"), because: "the site answered another Id than the one clio sent");
	}

	[Test]
	[Description("Through the status-keeping client the product uses: the POST carries the generated Id, and a 500 duplicate-key answer is settled by the read-back while its site-response stays")]
	public void Create_ShouldSettleADuplicateKeyAnswer_ThroughTheStatusKeepingClient() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer, readBack: Found, postStatus: 500);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeTrue(because: "the record with clio's Id was read back");
		row.SiteResponse.Status.Should().Be(500, because: "the site's own answer is still reported");
		row.RetryGuidance.Should().Contain("HTTP 500, \"An error has occured.\"",
			because: "the guidance quotes what the request got: the site's status and its own message");
		((IStatusPreservingApplicationClient)fixture.Client).Received(1).SendKeepingStatus(SiteRequestVerb.Post,
			CollectionUrl, Arg.Is<string>(body => body.Contains($"\"Id\":\"{row.Id}\"")), Arg.Any<int>(), 1,
			Arg.Any<int>(), false);
	}

	[Test]
	[Description("With verify on (the default), a row settled as created by the read-back by clio's Id is then read back with the batch and compared like any created row")]
	public void Create_ShouldReadARowSettledBySentIdBackAgain_WhenVerifyIsOn() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeTrue(because: "the read-back by the sent Id found the record");
		row.Verified.Should().BeTrue(because: "the comparison read-back after the batch checks a settled row too");
		row.Diverged.Should().BeNull(because: "the stored Name is the one sent");
		response.Diverged.Should().Be(0, because: "no row diverged");
		response.Unchecked.Should().Be(0, because: "the settled row was checked");
		fixture.ReadBackUrls.Should().Equal([$"{CollectionUrl}({row.Id})?$select=Id"],
			because: "the row is settled by its sent Id first, inside the batch");
		fixture.VerifyUrls.Should().ContainSingle(because: "the comparison read-back runs after the batch, on every created row")
			.Which.Should().StartWith($"{CollectionUrl}?$filter=", because: "the comparison reads the created rows by a filter on their Ids");
	}

	[Test]
	[Description("The key type is remembered for the entity: a second batch of rows without Id reads no $metadata and still sends clio's own Id")]
	public void Create_ShouldReadTheKeyTypeOnce_ForTwoBatchesOfTheSameEntity() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));

		// Act
		fixture.Create("[{\"Name\":\"Acme\"}]");
		fixture.Create("[{\"Name\":\"Globex\"}]");

		// Assert
		// The multi-megabyte CSDL is read for the first batch only.
		fixture.Client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.SentBodies.Should().HaveCount(2, because: "each batch sent its row")
			.And.OnlyContain(body => body.EnumerateObject().Any(property => property.Name == "Id"),
				because: "the remembered key type still lets the second row carry clio's Id");
	}

	[Test]
	[Description("An unreadable $metadata is remembered for a few minutes only: a batch in that time reads nothing and sends its row as written, and the first batch after it reads $metadata again")]
	public void Create_ShouldReadAnUnreadableKeyTypeAgain_OnlyAfterTheWait() {
		// Arrange
		Fixture fixture = new("<html>Service unavailable</html>");

		// Act
		fixture.Create("[{\"Name\":\"Acme\"}]");
		fixture.Create("[{\"Name\":\"Globex\"}]");
		int readsWithinTheWait = fixture.Client.ReceivedCalls()
			.Count(call => call.GetArguments().FirstOrDefault() as string == MetadataUrl);
		fixture.Clock.Advance(ODataKeyTypeCache.UnreadableRetryAfter);
		fixture.Create("[{\"Name\":\"Initech\"}]");

		// Assert
		readsWithinTheWait.Should().Be(1,
			because: "a slow or refused $metadata must not cost every batch another read of up to ten seconds");
		fixture.Client.Received(2).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.SentRaw.Should().Equal(["{\"Name\":\"Acme\"}", "{\"Name\":\"Globex\"}", "{\"Name\":\"Initech\"}"],
			because: "with the key type unknown, clio adds nothing to a row");
	}

	[Test]
	[Description("A $metadata that was read but has no type for the entity is not remembered: publishing the schema adds it, so the next batch reads again and sends clio's Id")]
	public void Create_ShouldReadAgain_WhenTheMetadataHadNoTypeForTheEntity() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid", entityType: "Contact"));
		fixture.Create("[{\"Name\":\"Acme\"}]");
		fixture.Metadata = Csdl("Edm.Guid");

		// Act
		fixture.Create("[{\"Name\":\"Globex\"}]");

		// Assert
		fixture.Client.Received(2).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.SentRaw.First().Should().Be("{\"Name\":\"Acme\"}",
			because: "with no type for the entity, its key type is unknown and the row goes as written");
		fixture.SentBodies.Last().TryGetProperty("Id", out _).Should().BeTrue(
			because: "the schema published since then declares a GUID key, so the second row carries clio's Id");
	}

	[Test]
	[Description("While a failed read is remembered, a type map the date guard reads anyway decides the key and is remembered")]
	public void Create_ShouldUseTheDateGuardsTypeMap_WhileAFailedReadIsRemembered() {
		// Arrange
		Fixture fixture = new("<html>Service unavailable</html>");
		fixture.Create("[{\"Name\":\"Acme\"}]");
		fixture.Metadata = Csdl("Edm.Guid");

		// Act
		fixture.Create("[{\"Name\":\"2024-01-01T04:00:00\"}]");
		fixture.Create("[{\"Name\":\"Initech\"}]");

		// Assert
		// One failed read, one for the date guard; the third batch uses the key type the second one remembered.
		fixture.Client.Received(2).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.SentBodies.Skip(1).Should().OnlyContain(body => body.EnumerateObject().Any(property => property.Name == "Id"),
			because: "the type map the date guard read declares a GUID key, though the failed read is still remembered");
	}

	[Test]
	[Description("A remembered GUID key still gives a row clio's Id when the date guard's own read of $metadata fails")]
	public void Create_ShouldUseTheRememberedKeyType_WhenTheDateGuardsReadFails() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));
		fixture.Create("[{\"Name\":\"Acme\"}]");
		fixture.Metadata = "<html>Service unavailable</html>";

		// Act
		fixture.Create("[{\"Name\":\"2024-01-01T04:00:00\"}]");

		// Assert
		// One read for the key type, one for the date guard of the second batch.
		fixture.Client.Received(2).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.SentBodies.Last().TryGetProperty("Id", out _).Should().BeTrue(
			because: "a key type does not change, so the remembered answer stands when a later read fails");
	}

	[Test]
	[Description("Once the key type is remembered, a later batch reads no type map up front: a binary row is POSTed and named after Creatio rejects it, as before clio sent its own Id")]
	public void Create_ShouldPostABinaryRow_WhenTheKeyTypeIsAlreadyRemembered() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid", withData: true), postAnswer: ModelBindingRejection);
		fixture.Create("[{\"Name\":\"Acme\"}]");

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"logo.png\",\"Data\":\"iVBORw0KGgo=\"}]");

		// Assert
		fixture.SentRaw.Should().HaveCount(2, because: "the second batch had no type map to refuse the row before its POST");
		fixture.SentBodies.Last().GetProperty("Data").GetString().Should().Be("iVBORw0KGgo=",
			because: "the binary row itself was sent");
		// One read for the key type in the first batch, one after the rejection in the second.
		fixture.Client.Received(2).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeFalse(because: "a model-binding rejection writes nothing");
		row.Error.Should().Contain("'Data'", because: "the type map read after the rejection names the binary column");
	}

	[Test]
	[Description("The batch clock starts after the up-front $metadata read: a read that takes the whole budget still leaves the rows their time")]
	public void Create_ShouldStartTheBatchClock_AfterTheUpFrontMetadataRead() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), metadataTakes: TimeSpan.FromMilliseconds(ODataCreateTool.MaxBatchDurationMs));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]");

		// Assert
		response.Created.Should().Be(2, because: "the read for the key type does not count against the batch budget");
		fixture.SentRaw.Should().HaveCount(2, because: "no row was left unattempted for lack of time");
		response.Results.Should().OnlyContain(row => row.Verified == true,
			because: "the read-back after the batch has its budget too");
	}

	[Test]
	[Description("With no time left after the POST, an unknown row is not read back: it keeps its sent-id, and the guidance says why")]
	public void Create_ShouldKeepTheSentIdWithoutAReadBack_WhenTheBatchHasNoTimeLeft() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer, readBack: Found,
			postTakes: TimeSpan.FromMilliseconds(ODataCreateTool.MaxBatchDurationMs));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"}]");

		// Assert
		string sentId = fixture.SentBodies.Single().GetProperty("Id").GetString();
		ODataRowResult row = response.Results.Single();
		fixture.ReadBackUrls.Should().BeEmpty(because: "no time is left in the batch for the read");
		row.RecordCreated.Should().BeNull(because: "nothing shows the row was created");
		row.RetryGuidance.Should().Contain("no time left in the batch", because: "the guidance says why the row was not read back")
			.And.Contain(sentId, because: "a re-send must carry the Id the first send had");
		JsonSerializer.Serialize(row).Should().Contain($"\"sent-id\":\"{sentId}\"",
			because: "the caller needs the Id to read the row back and re-send it safely");
	}

	[Test]
	[Description("With stop-on-error, a row the read-back settles as created is a success, so the next row is still sent")]
	public void Create_ShouldSendTheNextRow_WhenStopOnErrorAndARowIsSettledAsCreated() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer, readBack: Found);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]", stopOnError: true);

		// Assert
		fixture.SentRaw.Should().HaveCount(2, because: "the first row was settled as created, which is no failure");
		response.Created.Should().Be(2, because: "both rows were found by their sent Id");
	}

	[Test]
	[Description("With stop-on-error, a row that stays unknown after the read-back stops the batch")]
	public void Create_ShouldStop_WhenStopOnErrorAndARowStaysUnknown() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"), postAnswer: DuplicateKeyAnswer);

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]", stopOnError: true);

		// Assert
		fixture.SentRaw.Should().ContainSingle(because: "the first row failed with an unknown outcome");
		response.Results.Should().ContainSingle(because: "the rows after a failed one are not attempted with stop-on-error")
			.Which.RecordCreated.Should().BeNull(because: "the read by the sent Id found nothing");
	}

	[Test]
	[Description("verify=false keeps master's $metadata read for a date-time literal: read once for the guard, and the row is still sent as written")]
	public void Create_ShouldReadTheMetadataForTheDateGuardOnly_WhenVerifyIsFalse() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid"));

		// Act
		ODataCreateBatchResponse response = fixture.Create("[{\"Name\":\"2024-01-01T04:00:00\"}]", verify: false);

		// Assert
		// The zone-less literal makes the guard read the type map, as on master; Name is a text column, so it passes.
		fixture.Client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		fixture.SentRaw.Should().Equal(["{\"Name\":\"2024-01-01T04:00:00\"}"],
			because: "verify=false adds no Id of clio's even when the type map is loaded");
		response.Created.Should().Be(1, because: "a text value shaped like a date is not refused");
		fixture.ReadBackUrls.Should().BeEmpty(because: "verify=false reads no record back");
	}

	[Test]
	[Description("verify=false sends a row without Id that sets a binary column as master does: POSTed as written, and $metadata read after the rejection to name the column")]
	public void Create_ShouldPostABinaryRowAsWritten_WhenVerifyIsFalse() {
		// Arrange
		Fixture fixture = new(Csdl("Edm.Guid", withData: true), postAnswer: ModelBindingRejection);
		const string Row = "{\"Name\":\"logo.png\",\"Data\":\"iVBORw0KGgo=\"}";

		// Act
		ODataCreateBatchResponse response = fixture.Create($"[{Row}]", verify: false);

		// Assert
		fixture.SentRaw.Should().Equal([Row], because: "nothing is read up front, so the row is sent as written");
		// The type map is read once, after the rejection, to name the binary column.
		fixture.Client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeFalse(because: "a model-binding rejection writes nothing");
		row.Error.Should().Contain("'Data'", because: "the error names the binary column to drop");
	}

	// The Ids a $filter read names, as the verifier writes it: Id eq <guid> or ..., escaped.
	private static IEnumerable<string> FilteredIds(string url) {
		const string FilterParameter = "$filter=";
		string filter = Uri.UnescapeDataString(
			url[(url.IndexOf(FilterParameter, StringComparison.Ordinal) + FilterParameter.Length)..].Split('&')[0]);
		return Regex.Matches(filter, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
			.Select(match => match.Value);
	}

	// The Id a JSON object names, or null when the text is no such object.
	private static string IdOf(string json) {
		try {
			using JsonDocument document = JsonDocument.Parse(json);
			return document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty("Id", out JsonElement id) && id.ValueKind == JsonValueKind.String
					? id.GetString()
					: null;
		} catch (JsonException) {
			return null;
		}
	}

	/// <summary>A clock that moves only when a test moves it, so a batch can run out of time without waiting.</summary>
	private sealed class SteppedClock : TimeProvider {
		private long _ticks;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		public override long GetTimestamp() => _ticks;

		internal void Advance(TimeSpan by) => _ticks += by.Ticks;
	}

	/// <summary>
	/// A client over a fake site: <c>$metadata</c> answers the given CSDL, every POST answers <c>postAnswer</c> (or
	/// throws, or answers a created record with the Id it was sent), and a read of one record answers what
	/// <c>readBack</c> returns for its URL (by default, that it does not exist). The site stores each row as it was
	/// sent, under the Id it was sent with (even when the POST then fails, as a write applied before the failure) and
	/// the Id it answered, and the comparison read-back after the batch (a <c>$filter</c> read) finds those records.
	/// The read of one record does not look at that store: each test sets what it answers, so it can play a record
	/// that exists or one that does not. The batch clock moves by <c>metadataTakes</c> on each <c>$metadata</c> read and by <c>postTakes</c> on each POST.
	/// </summary>
	private sealed class Fixture {
		private readonly ODataCreateTool _tool;

		internal Fixture(string metadata, string postAnswer = null, Func<string, string> readBack = null,
			bool postThrows = false, int? postStatus = null, IReadOnlyList<string> postAnswers = null,
			TimeSpan metadataTakes = default, TimeSpan postTakes = default) {
			Metadata = metadata;
			Client = postStatus is null
				? Substitute.For<IApplicationClient>()
				: Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
			IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
			urls.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
			IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
			resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
				.Returns((Client, urls));
			Dictionary<string, string> stored = new(StringComparer.OrdinalIgnoreCase);
			Client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
				.Returns(call => {
					string url = call.Arg<string>();
					if (url == MetadataUrl) {
						Clock.Advance(metadataTakes);
						return Metadata;
					}
					if (url.Contains("$filter=", StringComparison.Ordinal)) {
						VerifyUrls.Add(url);
						return "{\"value\":[" + string.Join(",", FilteredIds(url).Where(stored.ContainsKey).Select(id => stored[id]))
							+ "]}";
					}
					ReadBackUrls.Add(url);
					return (readBack ?? (_ => NotFoundAnswer))(url);
				});
			string Answer(string body) {
				SentRaw.Add(body);
				Clock.Advance(postTakes);
				JsonObject record = JsonNode.Parse(body).AsObject();
				if (IdOf(body) is { } sentId) {
					stored[sentId] = record.ToJsonString();
				}
				string answer = Respond(body);
				if (IdOf(answer) is { } answeredId) {
					record["Id"] = answeredId;
					stored[answeredId] = record.ToJsonString();
				}
				return answer;
			}
			string Respond(string body) {
				if (postThrows) {
					throw new System.Net.Http.HttpRequestException("The connection was closed.");
				}
				if (postAnswers is not null) {
					return postAnswers[SentRaw.Count - 1];
				}
				if (postAnswer is not null) {
					return postAnswer;
				}
				// Created, as Creatio answers: the record echoes the Id it was sent with, or a server-made one.
				JsonElement row = JsonDocument.Parse(body).RootElement;
				string id = row.TryGetProperty("Id", out JsonElement sentId) && sentId.ValueKind == JsonValueKind.String
					? sentId.GetString()
					: "11111111-1111-1111-1111-111111111111";
				return $"{{\"Id\":\"{id}\"}}";
			}
			if (postStatus is int status) {
				((IStatusPreservingApplicationClient)Client)
					.SendKeepingStatus(default, default, default, default, default, default, default)
					.ReturnsForAnyArgs(call => new SiteHttpResponse(status, Answer(call.ArgAt<string>(2))));
			} else {
				Client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(),
						Arg.Any<int>(), Arg.Any<int>())
					.Returns(call => Answer(call.ArgAt<string>(1)));
			}
			_tool = new ODataCreateTool(resolver, new OperationCorrelationIdProvider(),
				new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(),
					new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())),
				new ODataWriteVerifier(), new ODataKeyTypeCache(Clock), Clock);
		}

		internal IApplicationClient Client { get; }

		// What $metadata answers; a test changes it to play a site whose document changes between batches.
		internal string Metadata { get; set; }

		internal SteppedClock Clock { get; } = new();

		internal List<string> SentRaw { get; } = [];

		internal IEnumerable<JsonElement> SentBodies => SentRaw.Select(body => JsonDocument.Parse(body).RootElement);

		// The reads of one record by its Id: the read-back by clio's own Id.
		internal List<string> ReadBackUrls { get; } = [];

		// The comparison read-back after the batch ($filter reads), which verify turns on.
		internal List<string> VerifyUrls { get; } = [];

		// verify is on unless a test turns it off: clio sends its own Id only with verify.
		internal ODataCreateBatchResponse Create(string rows, bool? verify = null, bool stopOnError = false) =>
			_tool.Create(new ODataCreateArgs {
				EnvironmentName = "dev", Entity = "Account", Rows = JsonDocument.Parse(rows).RootElement.Clone(),
				Verify = verify, StopOnError = stopOnError
			});

		// The rows go as the synonym "payload", which the tool accepts and names in a warning.
		internal ODataCreateBatchResponse CreateAsPayload(string rows) =>
			_tool.Create(new ODataCreateArgs {
				EnvironmentName = "dev", Entity = "Account",
				ExtensionData = new Dictionary<string, JsonElement> {
					["payload"] = JsonDocument.Parse(rows).RootElement.Clone()
				}
			});
	}
}
